using System.Runtime.InteropServices;

namespace CartucheiraVideo.Ndi;

/// <summary>
/// Sprint NDI-Receptor (2026-12-20, pedido do usuário: "listar fontes e poder selecionar e fazer o
/// motor para que rode como um video", depois da descoberta de fontes — <see cref="NdiFinder"/> —
/// já estar pronta desde a Sprint Vídeos-Painel/NDI-Find). Recebe quadros de VÍDEO ao vivo de uma
/// fonte NDI escolhida pelo nome (sem precisar manter um <see cref="NdiFinder"/> vivo — conectar por
/// nome é um caminho oficialmente suportado pela SDK).
///
/// ESCOPO DELIBERADAMENTE MÍNIMO desta primeira entrega: só vídeo. Áudio/metadata de uma fonte NDI
/// recebida ficam pra uma sprint futura (mesmo princípio de incremento pequeno já decidido no
/// roteiro do projeto antes desta sprint — ver <c>arquitetura/roteiro-ndi-receptor-url-lauda.md</c>,
/// "Decisão: a Metade 2 (receptor NDI) fica para uma sprint própria, dedicada, com entregas menores
/// e testáveis uma de cada vez"). Um quadro de vídeo recebido alimenta o MESMO caminho de saída que
/// um vídeo de arquivo já usa hoje (NDI-reenvio pro próprio canal, Telas, miniatura na tela) — quem
/// faz essa ponte é <c>Presentation.ViewModels.VideoBankViewModel</c>/<c>DeckViewModel</c>
/// (<c>FeedExternalVideoFrame</c>), nunca este projeto, que só fala o vocabulário cru da SDK.
///
/// Thread dedicada própria (<see cref="_captureThread"/>), nunca a UI thread nem a thread de
/// callback do LibVLC — mesmo cuidado de latência/thread-safety já documentado em
/// <c>NdiSender</c>/<c>Engine.PlaybackEngine</c>. <see cref="NDIlib_frame_type_e.NDIlib_frame_type_none"/>
/// (timeout sem quadro novo) é tratado só como "tenta de novo", nunca como erro — fonte que para de
/// transmitir (desligada, rede caiu) simplesmente para de gerar <see cref="FrameReady"/>, sem
/// nenhuma exceção.
///
/// IDisposable — diferente de <see cref="NdiFinder"/> (ação pontual, sem estado), este é um recurso
/// de vida longa com thread própria, mesmo padrão de <see cref="NdiSender"/>.
/// </summary>
public sealed class NdiReceiver : IDisposable
{
    private readonly IntPtr _instance;
    private readonly IntPtr _sourceNamePtr;
    private readonly IntPtr _recvNamePtr;
    private readonly Thread _captureThread;
    private volatile bool _stopRequested;
    private volatile bool _disposed;

    /// <summary>
    /// Quanto esperar, por chamada de captura, antes de voltar e conferir se <see cref="Dispose"/>
    /// foi chamado nesse meio tempo — não afeta a taxa de quadros recebidos (a SDK devolve assim que
    /// um quadro chega de verdade, bem antes do timeout, na grande maioria das chamadas); só limita
    /// quanto tempo um <see cref="Dispose"/> pode ficar esperando a thread de captura notar o pedido
    /// de parada.
    /// </summary>
    private const uint CaptureTimeoutMs = 500;

    /// <summary>
    /// Correção pós-entrega (v1.0.137, 2026-12-23): <paramref name="quality"/> é novo, com valor
    /// padrão <see cref="NdiReceiverQuality.Program"/> — todo chamador já existente antes desta
    /// versão continua se comportando EXATAMENTE igual (banda alta, como sempre foi). Ver comentário
    /// completo do porquê em <see cref="NdiReceiverQuality"/>.
    /// </summary>
    public NdiReceiver(string sourceName, NdiReceiverQuality quality = NdiReceiverQuality.Program)
    {
        if (string.IsNullOrWhiteSpace(sourceName))
        {
            throw new ArgumentException("Nome da fonte NDI não pode ser vazio.", nameof(sourceName));
        }

        SourceName = sourceName;
        Quality = quality;

        if (!NdiRuntime.IsAvailable)
        {
            throw new InvalidOperationException(
                $"NDI Runtime indisponível — {NdiRuntime.FailureReason ?? "motivo desconhecido (NdiRuntime.Initialize() nunca foi chamado?)."}");
        }

        _sourceNamePtr = Marshal.StringToCoTaskMemUTF8(sourceName);
        _recvNamePtr = Marshal.StringToCoTaskMemUTF8("CartucheiraVideo");

        var bandwidth = quality == NdiReceiverQuality.Preview
            ? NDIlib_recv_bandwidth_e.NDIlib_recv_bandwidth_lowest
            : NDIlib_recv_bandwidth_e.NDIlib_recv_bandwidth_highest;

        var createSettings = new NDIlib_recv_create_v3_t
        {
            source_to_connect_to = new NDIlib_source_t
            {
                p_ndi_name = _sourceNamePtr,
                p_url_address = IntPtr.Zero,
            },
            // Correção pós-entrega (v1.0.128, 2026-12-21): trocado de UYVY_BGRA pra BGRX_BGRA — ver
            // comentário completo em NDIlib_recv_color_format_e sobre o porquê (BGRX/BGRA têm o
            // MESMO layout de memória, elimina a necessidade de verificar/descartar quadros por
            // FourCC, e elimina de vez a classe de bug "quadro RGB tratado como UYVY").
            color_format = NDIlib_recv_color_format_e.NDIlib_recv_color_format_BGRX_BGRA,
            bandwidth = bandwidth,
            allow_video_fields = false,
            p_ndi_recv_name = _recvNamePtr,
        };

        _instance = NativeMethods.NDIlib_recv_create_v3(ref createSettings);

        if (_instance == IntPtr.Zero)
        {
            Marshal.FreeCoTaskMem(_sourceNamePtr);
            Marshal.FreeCoTaskMem(_recvNamePtr);
            throw new InvalidOperationException($"NDIlib_recv_create_v3 falhou para a fonte \"{sourceName}\".");
        }

        _captureThread = new Thread(CaptureLoop)
        {
            IsBackground = true,
            Name = $"NdiReceiver[{sourceName}:{quality}]",
        };
        _captureThread.Start();
    }

    /// <summary>Nome da fonte NDI que este receptor pediu pra conectar (o mesmo nome escolhido na dashboard) — só pra diagnóstico/exibição.</summary>
    public string SourceName { get; }

    /// <summary>Correção pós-entrega (v1.0.137, 2026-12-23): qualidade pedida na criação deste receptor — ver <see cref="NdiReceiverQuality"/>. Só pra diagnóstico/exibição, nunca muda depois de criado (trocar banda de um receptor já existente exige <c>NDIlib_recv_set_bandwidth</c>, que precisa de Vendor ID da NDI — não implementado).</summary>
    public NdiReceiverQuality Quality { get; }

    /// <summary>
    /// Disparado na THREAD DE CAPTURA (nunca a UI thread) a cada quadro de vídeo recebido — ver
    /// contrato de lifetime completo em <see cref="NdiReceiverFrameReadyEventArgs"/>. Nunca lançar
    /// uma exceção sem tratar de dentro de um handler: <see cref="CaptureLoop"/> já protege a si
    /// mesmo (uma exceção de um handler nunca derruba a thread de captura inteira), mas o quadro
    /// daquela vez específica é perdido.
    /// </summary>
    public event EventHandler<NdiReceiverFrameReadyEventArgs>? FrameReady;

    private void CaptureLoop()
    {
        while (!_stopRequested)
        {
            NDIlib_frame_type_e frameType;
            NDIlib_video_frame_v2_t videoFrame;

            try
            {
                frameType = NativeMethods.NDIlib_recv_capture_v2(_instance, out videoFrame, IntPtr.Zero, IntPtr.Zero, CaptureTimeoutMs);
            }
            catch (Exception)
            {
                // Falha honesta de dentro da própria chamada nativa (não deveria acontecer com
                // _instance válido, mas nunca deve derrubar a thread) — encerra este receptor em vez
                // de girar num laço de erro infinito.
                break;
            }

            if (frameType != NDIlib_frame_type_e.NDIlib_frame_type_video)
            {
                // none (timeout, nada novo), audio, metadata ou status_change — nenhum tratado nesta
                // sprint (ver comentário de classe). Nada a liberar pra estes tipos.
                continue;
            }

            try
            {
                // Correção pós-entrega (v1.0.128, 2026-12-21): desde a troca pra BGRX_BGRA (ver
                // comentário completo em NDIlib_recv_color_format_e), QUALQUER quadro de vídeo
                // devolvido já é BGRX ou BGRA — os dois têm o MESMO layout de memória (4 bytes/pixel,
                // B,G,R,X-ou-A), então os dois são aceitos igual aqui, sem distinção (quem consome
                // este evento sempre trata como BGRA32, ignorando o 4º byte). Só descarta
                // (silenciosamente, como sempre) um FourCC realmente inesperado — não deveria
                // acontecer pedindo BGRX_BGRA, mantido só como segunda camada de defesa (mesmo
                // espírito da v1.0.126, que descartava por engano todo quadro com alfa — exatamente
                // o bug corrigido nesta versão).
                if (videoFrame.FourCC != NDIlib_FourCC_video_type_e.NDIlib_FourCC_video_type_BGRA &&
                    videoFrame.FourCC != NDIlib_FourCC_video_type_e.NDIlib_FourCC_video_type_BGRX)
                {
                    continue;
                }

                FrameReady?.Invoke(this, new NdiReceiverFrameReadyEventArgs(videoFrame.p_data, videoFrame.xres, videoFrame.yres, videoFrame.line_stride_in_bytes));
            }
            catch (Exception)
            {
                // Um handler quebrado nunca pode travar a recepção dos próximos quadros — mesmo
                // princípio de "falha honesta, nunca derruba o programa" do resto do projeto.
            }
            finally
            {
                // OBRIGATÓRIO em todo quadro de vídeo devolvido por NDIlib_recv_capture_v2, mesmo
                // quando o handler acima falhou (inclusive quando descartado pelo "continue" do
                // FourCC acima — o "continue" de dentro de um try com finally ainda executa o
                // finally antes de voltar pro topo do laço) — ver comentário completo em
                // NativeMethods.NDIlib_recv_free_video_v2.
                NativeMethods.NDIlib_recv_free_video_v2(_instance, ref videoFrame);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _stopRequested = true;

        // Espera a thread de captura notar o pedido de parada e sair do laço sozinha — no máximo
        // CaptureTimeoutMs + uma folga, nunca indefinidamente (evita travar quem chamou Dispose se a
        // thread, por algum motivo, nunca sair do laço).
        _captureThread.Join(TimeSpan.FromMilliseconds(CaptureTimeoutMs * 2));

        NativeMethods.NDIlib_recv_destroy(_instance);
        Marshal.FreeCoTaskMem(_sourceNamePtr);
        Marshal.FreeCoTaskMem(_recvNamePtr);
    }
}
