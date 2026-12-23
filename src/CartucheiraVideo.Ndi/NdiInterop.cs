using System.Runtime.InteropServices;

namespace CartucheiraVideo.Ndi;

/// <summary>
/// Structs/enums/DllImport da NDI SDK 6 (Processing.NDI.Lib.x64.dll), so o subconjunto que este
/// projeto usa. Sinaturas verificadas em 2026-08-09 (video), 2026-08-11 (audio, Sprint NDI-audio) e
/// 2026-08-11 mesmo dia (correcao pos-entrega: audio trocado de intercalado/utilitario pra
/// planar/nativo, ver <see cref="NDIlib_audio_frame_v2_t"/>) por pesquisa direta contra copias
/// espelhadas dos headers oficiais (Processing.NDI.structs.h, Processing.NDI.Send.h,
/// Processing.NDI.Lib.h) E, na correcao, contra um wrapper C#/.NET real de producao
/// (<c>vvvv/VL.IO.NDI</c>) — nao de memoria — por serem o ponto de maior risco do projeto (erro de
/// layout/marshaling nao aparece em tempo de compilacao, so como crash ou imagem/audio corrompido).
///
/// Tudo aqui e <c>internal</c> de proposito: o unico ponto de contato publico deste projeto com o
/// resto da solucao e <see cref="NdiSender"/> (e <see cref="NdiRuntime"/> pro composition root) —
/// ninguem fora deste projeto deveria montar um NDIlib_video_frame_v2_t/NDIlib_audio_frame_v2_t na
/// mao.
/// </summary>
internal static class NdiInterop
{
    /// <summary>Nome da DLL nativa no Windows 64-bit (unico SO alvo desta solucao).</summary>
    internal const string DllName = "Processing.NDI.Lib.x64.dll";
}

/// <summary>
/// FourCC dos formatos de video suportados pelo envio (resolucao fixa 1920x1080, sem negociacao
/// dinamica de formato, decisao da Sprint NDI). BGRA/BGRX existem por historico (BGRA ate a Sprint
/// NDI-video-bgrx, BGRX dessa sprint ate a Sprint NDI-video-uyvy, ambas 2026-09-12); o campo
/// realmente usado por <see cref="NdiSender.SendFrame"/> desde a Sprint NDI-video-uyvy e UYVY, ver
/// comentario proprio abaixo.
/// </summary>
internal enum NDIlib_FourCC_video_type_e
{
    /// <summary>NDI_LIB_FOURCC('B','G','R','A') calculado (little-endian: 'B' | 'G'&lt;&lt;8 | 'R'&lt;&lt;16 | 'A'&lt;&lt;24) = 0x41524742.</summary>
    NDIlib_FourCC_video_type_BGRA = 0x41524742,

    /// <summary>
    /// Sprint NDI-video-bgrx (2026-09-12) — mesmo layout de memoria que BGRA (4 bytes por pixel,
    /// ordem B,G,R,X), mas o 4º byte (X) e ignorado pela NDI SDK em vez de tratado como canal alfa
    /// de verdade. Confirmado contra a documentacao oficial (docs.ndi.video/.../frame-types): "This
    /// is provided as a hint that all alpha channel values are 255, meaning that alpha compositing
    /// may be avoided" — e a pagina de performance (docs.ndi.video/.../performance-and-implementation)
    /// documenta que "Sending BGRA or BGRX video will incur a performance penalty" (banda de memoria/
    /// conversao de cor), mas evitar a composicao de alfa (BGRX vs BGRA) reduz essa penalidade.
    /// Valor calculado (little-endian: 'B' | 'G'&lt;&lt;8 | 'R'&lt;&lt;16 | 'X'&lt;&lt;24) = 0x58524742,
    /// conferido contra uma implementacao real de terceiros (teltek/gst-plugin-ndi, ndisys.rs) que
    /// gera o mesmo FourCC via macro, ja que este projeto nao tem acesso aos headers oficiais da NDI
    /// SDK dentro deste sandbox. Usado por <see cref="NdiSender.SendFrame"/> ate a Sprint
    /// NDI-video-uyvy — mantido no enum so por historico/documentacao, nao mais usado no envio.
    /// </summary>
    NDIlib_FourCC_video_type_BGRX = 0x58524742,

    /// <summary>
    /// Sprint NDI-video-uyvy (2026-09-12) — YCbCr 4:2:2 empacotado (2 bytes/pixel em media: grupo de
    /// 4 bytes cobre 2 pixels, ordem U,Y0,V,Y1 por grupo — confirmado via VideoLAN wiki, wiki.
    /// videolan.org/YUV). Adotada pra fechar o gap de banda de rede observado pelo usuario contra o
    /// OBS (Gerenciador de Tarefas: Cartucheira 120.2 Mbps vs OBS 84.5 Mbps, ambos emitindo NDI na
    /// mesma resolucao/fps) — o addon oficial de NDI do OBS (DistroAV) sempre pede video em YUV pra
    /// saida NDI, nunca RGB, exatamente pra evitar a "performance penalty" de BGRA/BGRX documentada
    /// pela propria NDI (ver comentario de BGRX acima). Valor calculado (little-endian: 'U' | 'Y'
    /// &lt;&lt;8 | 'V'&lt;&lt;16 | 'Y'&lt;&lt;24) = 0x59565955, conferido contra DUAS fontes
    /// independentes de terceiros (mesma pratica ja usada pra BGRX, ja que este sandbox nao tem
    /// acesso aos headers oficiais): o crate publico <c>ndi</c> (docs.rs/ndi, enum
    /// FourCCVideoType::UYVY) e <c>teltek/gst-plugin-ndi</c> (ndisys.rs, make_fourcc de "UYVY") —
    /// ambas concordam exatamente em 0x59565955. Usado por <see cref="NdiSender.SendFrame"/> desde
    /// esta sprint.
    /// </summary>
    NDIlib_FourCC_video_type_UYVY = 0x59565955
}

/// <summary>Formato de quadro (entrelaçado/progressivo) — este projeto so envia progressivo (video de arquivo, sem entrelaçamento).</summary>
internal enum NDIlib_frame_format_type_e
{
    NDIlib_frame_format_type_progressive = 1
}

/// <summary>
/// Parametros de criacao de um emissor NDI. Layout sequencial exato do struct C
/// <c>NDIlib_send_create_t</c>: <c>clock_video</c>/<c>clock_audio</c> sao <c>bool</c> de 1 byte em
/// C++ — <see cref="MarshalAsAttribute"/> com <see cref="UnmanagedType.I1"/> e obrigatorio em cada
/// um, senao o marshaling padrao (BOOL de 4 bytes) desalinha o struct inteiro.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct NDIlib_send_create_t
{
    /// <summary>Nome do canal NDI (UTF-8, terminado em nulo) — marshalado manualmente via Marshal.StringToCoTaskMemUTF8 em NdiSender, nao via [MarshalAs(UnmanagedType.LPStr)] (esse e ANSI, quebraria nomes com acento).</summary>
    public IntPtr p_ndi_name;

    /// <summary>Grupos NDI (opcional) — sempre IntPtr.Zero nesta sprint (sem suporte a grupos ainda).</summary>
    public IntPtr p_groups;

    [MarshalAs(UnmanagedType.I1)]
    public bool clock_video;

    [MarshalAs(UnmanagedType.I1)]
    public bool clock_audio;
}

/// <summary>
/// Um quadro de video a enviar. Layout sequencial exato do struct C <c>NDIlib_video_frame_v2_t</c>
/// (ordem dos campos confirmada contra o header oficial em 2026-08-09) — <c>line_stride_in_bytes</c>
/// ocupa o mesmo offset que a union C <c>{ line_stride_in_bytes; data_size_in_bytes; }</c>; como
/// este projeto so envia video nao-comprimido (UYVY desde a Sprint NDI-video-uyvy, 2026-09-12; BGRX
/// entre as Sprints NDI-video-bgrx e NDI-video-uyvy; BGRA antes disso), so o campo de stride e
/// usado — pra UYVY, <c>line_stride_in_bytes</c> e 2 bytes por pixel (nao 4, ver NdiSender/
/// PlaybackEngine).
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct NDIlib_video_frame_v2_t
{
    public int xres;
    public int yres;
    public NDIlib_FourCC_video_type_e FourCC;
    public int frame_rate_N;
    public int frame_rate_D;
    public float picture_aspect_ratio;
    public NDIlib_frame_format_type_e frame_format_type;
    public long timecode;
    public IntPtr p_data;
    public int line_stride_in_bytes;
    public IntPtr p_metadata;
    public long timestamp;
}

/// <summary>
/// Um bloco de audio PCM float32 PLANAR a enviar — layout sequencial exato do struct C
/// <c>NDIlib_audio_frame_v2_t</c> (Processing.NDI.structs.h, ordem dos campos confirmada contra o
/// header oficial E contra um wrapper C#/.NET real de producao — <c>vvvv/VL.IO.NDI</c>, que usa
/// exatamente esta struct/funcao pra enviar audio, nao a variante utilitaria intercalada).
///
/// Sprint NDI-audio (2026-08-11) — CORRECAO pos-entrega, mesmo dia: a primeira versao desta sprint
/// usava <c>NDIlib_audio_frame_interleaved_32f_t</c> + a funcao utilitaria
/// <c>NDIlib_util_send_send_audio_interleaved_32f</c> (Processing.NDI.utilities.h), que aceitava o
/// buffer intercalado do jeito que o LibVLC ja entrega sem nenhuma desintercalacao manual — em
/// teoria a via mais simples. Na pratica, causou <c>System.AccessViolationException</c> ao vivo (
/// reportado pelo usuario testando no Windows de verdade), confirmado pela pilha de chamadas dentro
/// de <c>NdiSender.SendAudioFrame</c>. Pesquisa pos-crash nao achou NENHUM consumidor C#/.NET real
/// (produtivo, testado) da funcao utilitaria intercalada — inclusive o proprio <c>VL.IO.NDI</c>, que
/// TEM essa funcao portada em seu Pinvoke, usa a funcao "nativa" <c>NDIlib_send_send_audio_v2</c>
/// (PLANAR) no Sender.cs de verdade, nao a utilitaria. Trocado por isso: mais uma prova de que a
/// funcao utilitaria intercalada e pouco testada em bindings gerenciados (P/Invoke), mesmo
/// documentada como export publico da DLL — em vez de continuar arriscando a mesma classe de bug, a
/// desintercalacao agora e feita manualmente aqui em C# (ver <see cref="NdiSender.SendAudioFrame"/>),
/// contra a funcao "nativa" NDIlib_send_send_audio_v2, a mesma que exemplos oficiais/wrappers reais
/// usam ha anos.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct NDIlib_audio_frame_v2_t
{
    public int sample_rate;
    public int no_channels;
    public int no_samples;
    public long timecode;
    public IntPtr p_data;

    /// <summary>Distancia em bytes entre o inicio de um canal e o proximo dentro de <see cref="p_data"/> (layout PLANAR — cada canal e um bloco contiguo de <see cref="no_samples"/> floats). Sempre <c>no_samples * sizeof(float)</c> neste projeto (canais empacotados sem folga).</summary>
    public int channel_stride_in_bytes;

    public IntPtr p_metadata;

    public long timestamp;
}

/// <summary>
/// Sprint Vídeos-Painel/NDI-receptor (2026-12-18, pedido do usuário: "o principal e fonte NDI")
/// — parâmetros de criação de um "finder" (descoberta de fontes NDI na rede). Layout sequencial
/// exato do struct C <c>NDIlib_find_create_t</c> (Processing.NDI.Find.h) — <c>show_local_sources</c>
/// é <c>bool</c> de 1 byte em C++, mesma regra de <c>clock_video</c>/<c>clock_audio</c> em
/// <see cref="NDIlib_send_create_t"/>: <see cref="MarshalAsAttribute"/> com <see cref="UnmanagedType.I1"/>
/// obrigatório, senão o marshaling padrão (BOOL de 4 bytes) desalinha o struct inteiro. Conferido
/// contra wrappers C#/.NET reais de produção (mesma estratégia de verificação já usada pros structs
/// de envio acima, já que este sandbox não tem acesso aos headers oficiais).
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct NDIlib_find_create_t
{
    [MarshalAs(UnmanagedType.I1)]
    public bool show_local_sources;

    /// <summary>Grupos NDI a filtrar (opcional) — sempre IntPtr.Zero nesta sprint (sem suporte a grupos, mesmo escopo mínimo do NdiSender).</summary>
    public IntPtr p_groups;

    /// <summary>IPs extras a sondar além da descoberta automática (opcional) — sempre IntPtr.Zero nesta sprint.</summary>
    public IntPtr p_extra_ips;
}

/// <summary>
/// Uma fonte NDI encontrada na rede. Layout sequencial exato do struct C <c>NDIlib_source_t</c> —
/// o segundo campo é uma UNION C (<c>p_ip_address</c>/<c>p_url_address</c>, mesmo tamanho de
/// ponteiro nas duas variantes da SDK), por isso um único campo <see cref="IntPtr"/> cobre as duas
/// sem precisar de <c>[StructLayout(LayoutKind.Explicit)]</c>. Nome e endereço são UTF-8, terminados
/// em nulo, de memória possuída pela própria SDK (válida só enquanto o finder que a devolveu não for
/// destruído — <see cref="NdiFinder"/> copia os nomes pra <see cref="string"/> gerenciado antes de
/// chamar <see cref="NativeMethods.NDIlib_find_destroy"/>, nunca guarda o ponteiro).
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct NDIlib_source_t
{
    public IntPtr p_ndi_name;
    public IntPtr p_url_address;
}

/// <summary>
/// Sprint NDI-Receptor (2026-12-20, pedido do usuário: "listar fontes e poder selecionar e fazer o
/// motor para que rode como um video") — formato de cor pedido na recepção.
///
/// <para>
/// CORREÇÃO PÓS-ENTREGA (v1.0.126, 2026-12-20): a primeira entrega (v1.0.125) tinha
/// <c>UYVY_BGRA = 0</c> — ERRADO. Valor real, confirmado contra o código-fonte de terceiros
/// <c>teltek/gst-plugin-ndi</c> (arquivo <c>ndisys.rs</c>, que declara
/// <c>pub const NDIlib_recv_color_format_BGRX_BGRA: ... = 0;</c> e
/// <c>pub const NDIlib_recv_color_format_UYVY_BGRA: ... = 1;</c>): esta é uma lista sequencial de
/// constantes (0, 1, 2, 3, ..., 100, 101), não valores calculados por FourCC como
/// <see cref="NDIlib_FourCC_video_type_e"/> — <c>BGRX_BGRA</c> é o PRIMEIRO valor (0),
/// <c>UYVY_BGRA</c> é o segundo (1). Com o valor errado (0), o receptor pedia pra SDK devolver
/// BGRX/BGRA (não UYVY) mas todo o resto do caminho (<see cref="NdiReceiver"/> →
/// <c>DeckViewModel.FeedExternalVideoFrame</c> → <c>ForwardFrameToScreens</c> →
/// <c>UyvyBgraConverter.ConvertToBgra32</c>) continuava assumindo cegamente que o buffer recebido
/// era UYVY e rodava a conversão YUV→RGB em cima de bytes que já eram BGRA — produzindo exatamente
/// o sintoma relatado pelo usuário no primeiro teste real: "o vídeo ficou meio rosado". Reproduzido
/// e corrigido no mesmo dia da primeira entrega, depois de confirmação com fonte de terceiros.
/// </para>
///
/// <c>UYVY_BGRA</c> pede à SDK pra devolver UYVY (o mesmo formato que <see cref="NdiSender"/> já
/// envia — zero conversão nova no caminho de reenvio/Telas) sempre que a fonte não tiver canal
/// alfa, e cai pra BGRA só nos casos raros com alfa — <see cref="NdiReceiver"/> agora CONFERE o
/// <c>FourCC</c> devolvido em cada quadro (adicionado na mesma correção) e descarta silenciosamente
/// um quadro que não seja UYVY, em vez de assumir cegamente (a entrega anterior dizia fazer isso
/// neste mesmo comentário, mas o código ainda não fazia — corrigido agora).
/// </summary>
/// <remarks>
/// CORREÇÃO PÓS-ENTREGA (v1.0.128, 2026-12-21): "casos raros com alfa" acima estava ERRADO — não é
/// raro, é qualquer fonte NDI cuja origem anuncia canal alfa (confirmado contra a documentação
/// oficial, docs.ndi.video/all/developing-with-ndi/sdk/ndi-recv.md: "In general, there are two
/// color formats used in any scenario: one that exists when the source has an alpha channel and
/// another when it does not" — <c>UYVY_BGRA</c> é um formato MISTO por natureza, não um pedido de
/// "sempre UYVY" com uma exceção ocasional). O descarte de quadros não-UYVY que <see cref="NdiReceiver"/>
/// ganhou na v1.0.126 (pra defender contra o enum com valor errado daquela época) acabou descartando
/// SILENCIOSAMENTE todo quadro legítimo com canal alfa pra sempre — exatamente o "mostra, não mostra,
/// trava" relatado pelo usuário testando contra uma fonte real (provavelmente vMix/Resolume, que
/// costumam anunciar alfa mesmo em conteúdo opaco).
///
/// Corrigido trocando o formato pedido pra <c>BGRX_BGRA</c>: <c>BGRX</c> (sem alfa) e <c>BGRA</c>
/// (com alfa) têm o MESMO layout de memória (4 bytes/pixel, ordem B,G,R,X-ou-A) — a ÚNICA diferença é
/// o 4º byte (sempre 255 em BGRX, um alfa de verdade em BGRA), que este projeto IGNORA de propósito
/// (não compõe transparência em lugar nenhum — Telas/NDI-out sempre desenham opaco). Ou seja: pedindo
/// <c>BGRX_BGRA</c>, QUALQUER quadro recebido (tenha ou não alfa) pode ser tratado de forma IDÊNTICA,
/// sem precisar mais verificar/descartar nada por FourCC — elimina de vez esta classe inteira de bug
/// (nenhum quadro legítimo é descartado, não importa se a fonte declara alfa ou não) E a classe de
/// bug da v1.0.125/v1.0.126 (um quadro RGB tratado como UYVY, produzindo tingimento de cor) — nenhuma
/// conversão YUV acontece mais na recepção, <see cref="NdiReceiver"/> sempre entrega BGRA32 puro.
/// </remarks>
internal enum NDIlib_recv_color_format_e
{
    NDIlib_recv_color_format_BGRX_BGRA = 0,
    NDIlib_recv_color_format_UYVY_BGRA = 1
}

/// <summary>
/// Sprint NDI-Receptor (2026-12-20) — qualidade/largura de banda pedida na recepção. Valor conferido
/// contra as mesmas duas fontes de terceiros citadas em <see cref="NDIlib_recv_color_format_e"/>.
/// <c>highest</c> (valor 100) é o padrão recomendado pela documentação oficial da NDI SDK pra quem
/// precisa do quadro cheio (como este projeto, que reenvia/desenha o quadro recebido pra saída de
/// programa/ar) — o modo <c>lowest</c>/"proxy" existe pra quem só precisa de uma prévia pequena.
///
/// Correção pós-entrega (v1.0.137, 2026-12-23): <c>lowest</c> (valor 0, NÃO negativo — conferido
/// contra o header oficial `Processing.NDI.Recv.h` vendorizado em três projetos de terceiros
/// independentes, incluindo bindings Rust gerados de forma independente, já que este sandbox não tem
/// os headers oficiais da SDK) passou a ser usado por um segundo motivo além de "prévia pequena":
/// manter uma conexão "aquecida" em segundo plano com uma fonte NDI, gastando bem menos rede/CPU do
/// que uma conexão de qualidade de programa (<c>highest</c>) — ver <see cref="NdiReceiver"/> e
/// <c>Presentation.ViewModels.VideoBankViewModel</c> (receptores "warm"). Valores do SDK oficial não
/// usados aqui (mantidos de fora de propósito, escopo mínimo): <c>audio_only</c> (10),
/// <c>metadata_only</c> (-10), e as variantes <c>video_only_*</c> da NDI 6.4+.
/// </summary>
internal enum NDIlib_recv_bandwidth_e
{
    NDIlib_recv_bandwidth_lowest = 0,
    NDIlib_recv_bandwidth_highest = 100
}

/// <summary>
/// Sprint NDI-Receptor (2026-12-20) — devolvido por <see cref="NativeMethods.NDIlib_recv_capture_v2"/>
/// indicando o que (se algo) chegou dentro do timeout pedido. Valores conferidos contra as mesmas
/// duas fontes de terceiros citadas acima. Este projeto só trata <c>video</c> e <c>none</c>
/// explicitamente nesta sprint (ver <see cref="NdiReceiver"/>) — áudio/metadata de uma fonte NDI
/// recebida ficam pra uma sprint futura (escopo mínimo: "rodar como um vídeo" pedido pelo usuário é,
/// nesta primeira entrega, só o quadro de vídeo).
/// </summary>
internal enum NDIlib_frame_type_e
{
    NDIlib_frame_type_none = 0,
    NDIlib_frame_type_video = 1,
    NDIlib_frame_type_audio = 2,
    NDIlib_frame_type_metadata = 3,
    NDIlib_frame_type_error = 4,
    NDIlib_frame_type_status_change = 100
}

/// <summary>
/// Sprint NDI-Receptor (2026-12-20) — parâmetros de criação de um receptor (<c>NdiReceiver</c>).
/// Layout sequencial exato do struct C <c>NDIlib_recv_create_v3_t</c> (Processing.NDI.Recv.h),
/// conferido contra as mesmas duas fontes de terceiros já citadas neste arquivo.
/// <see cref="source_to_connect_to"/> com só <see cref="NDIlib_source_t.p_ndi_name"/> preenchido (o
/// resto zero) é suficiente pra conectar por NOME — documentado oficialmente pela NDI SDK como
/// caminho válido sem precisar rodar um Find antes (<see cref="NdiFinder"/> já resolveu o nome uma
/// vez, só pra preencher o combo da dashboard; reconectar por nome de novo aqui evita manter um
/// Find vivo só pra isso).
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct NDIlib_recv_create_v3_t
{
    public NDIlib_source_t source_to_connect_to;
    public NDIlib_recv_color_format_e color_format;
    public NDIlib_recv_bandwidth_e bandwidth;

    [MarshalAs(UnmanagedType.I1)]
    public bool allow_video_fields;

    /// <summary>Nome deste receptor, só pra diagnóstico do lado de quem envia (ex.: aparece no NDI Studio Monitor da fonte) — nunca lido de volta por este projeto.</summary>
    public IntPtr p_ndi_recv_name;
}

internal static class NativeMethods
{
    /// <summary>
    /// Construtor estatico explicito (nao <c>beforefieldinit</c>) — garante que
    /// <see cref="NativeLibrary.SetDllImportResolver"/> ja esteja registrado ANTES de qualquer
    /// metodo <c>extern</c> desta classe ser chamado pela primeira vez, sem depender de nenhum outro
    /// codigo lembrar de chamar isso primeiro.
    ///
    /// Motivo (achado depois da primeira entrega desta sprint, quando a fonte NDI simplesmente nao
    /// aparecia no NDI Studio Monitor, sem nenhum erro visivel): o instalador do NDI Runtime/Tools
    /// NAO garante que a pasta da DLL esteja no PATH do sistema — ele so cria a variavel de ambiente
    /// <c>NDI_RUNTIME_DIR_V6</c> apontando pra ela (ex.: "C:\Program Files\NDI\NDI 6 Runtime\v6\").
    /// A propria documentacao oficial da NDI SDK recomenda exatamente essa variavel como estrategia
    /// primaria de localizacao da DLL, nao assumir PATH
    /// (https://docs.ndi.video/all/developing-with-ndi/sdk/dynamic-loading-of-ndi-libraries). Sem
    /// isso, <c>DllImport("Processing.NDI.Lib.x64.dll")</c> simples falha com
    /// <see cref="DllNotFoundException"/> — capturada silenciosamente por
    /// <see cref="NdiRuntime.Initialize"/> (pra nao derrubar o programa inteiro numa maquina sem NDI
    /// instalado), o que explica "rodou sem erro, mas a fonte nao aparece": a falha era real, so
    /// nunca virava uma excecao visivel.
    /// </summary>
    static NativeMethods()
    {
        NativeLibrary.SetDllImportResolver(typeof(NativeMethods).Assembly, ResolveNdiLibrary);
    }

    private static IntPtr ResolveNdiLibrary(string libraryName, System.Reflection.Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (libraryName != NdiInterop.DllName)
        {
            // Nao e a nossa DLL — devolve Zero pra deixar a resolucao padrao do .NET cuidar (mesmo
            // contrato de "nao resolvido por este resolver" usado abaixo).
            return IntPtr.Zero;
        }

        // 1ª tentativa: variavel de ambiente oficial (ver comentario do construtor estatico acima).
        // Precisa de um processo novo pra existir — se o usuario instalou o NDI Runtime com o Visual
        // Studio ja aberto, essa variavel so aparece depois de reiniciar o Visual Studio (ou a
        // maquina); variavel de ambiente de instalador e lida uma vez, na criacao do processo, nao
        // atualiza processos ja rodando.
        var runtimeDir = Environment.GetEnvironmentVariable("NDI_RUNTIME_DIR_V6");
        if (!string.IsNullOrEmpty(runtimeDir) && TryLoadFrom(runtimeDir, out var handleFromEnv))
        {
            return handleFromEnv;
        }

        // 2ª tentativa: caminhos padrao de instalacao conhecidos (NDI Tools e NDI SDK usam a mesma
        // pasta de Runtime) — rede de seguranca pro caso da variavel de ambiente nao estar visivel
        // por qualquer motivo (instalador antigo, processo iniciado antes da instalacao, etc.).
        string[] fallbackDirs =
        [
            @"C:\Program Files\NDI\NDI 6 Runtime\v6",
            @"C:\Program Files\NDI\NDI 6 SDK\Bin\x64"
        ];

        foreach (var dir in fallbackDirs)
        {
            if (TryLoadFrom(dir, out var handleFromFallback))
            {
                return handleFromFallback;
            }
        }

        // Zero aqui significa "nao resolvi, tenta do jeito padrao" (PATH, pasta do .exe, System32)
        // — cobre o caso de alguem copiar a DLL manualmente pra dentro da pasta de saida do build.
        return IntPtr.Zero;
    }

    private static bool TryLoadFrom(string directory, out IntPtr handle)
    {
        var fullPath = Path.Combine(directory, NdiInterop.DllName);
        if (File.Exists(fullPath) && NativeLibrary.TryLoad(fullPath, out handle))
        {
            return true;
        }

        handle = IntPtr.Zero;
        return false;
    }

    /// <summary>
    /// Precisa ser chamado uma vez por processo antes de qualquer outra funcao NDIlib — feito pelo
    /// composition root (App.xaml.cs) via <see cref="NdiRuntime.Initialize"/>, nao por NdiSender
    /// (que e por-Deck, criado/destruido varias vezes ao longo da vida do processo).
    /// </summary>
    [DllImport(NdiInterop.DllName, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool NDIlib_initialize();

    [DllImport(NdiInterop.DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void NDIlib_destroy();

    [DllImport(NdiInterop.DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr NDIlib_send_create(ref NDIlib_send_create_t p_create_settings);

    [DllImport(NdiInterop.DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void NDIlib_send_destroy(IntPtr p_instance);

    /// <summary>
    /// Variante SINCRONA/bloqueante — mantida so pro caso raro de precisar de garantia de entrega
    /// sequencial (nenhum uso restante neste projeto desde a Sprint NDI-video-async, 2026-09-11).
    ///
    /// CORRECAO (Sprint NDI-video-async, 2026-09-11): o comentario original aqui ("copia o buffer
    /// internamente antes de retornar, complexidade desnecessaria pro MVP") estava ERRADO — pesquisa
    /// contra a documentacao oficial da NDI SDK (docs.ndi.video) confirmou que esta variante faz
    /// conversao de cor, compressao E a transmissao de rede de verdade DENTRO da chamada, bloqueando
    /// a thread chamadora o tempo todo. Era exatamente essa chamada, rodando direto na thread de
    /// decodificacao de video do LibVLC (ver <see cref="NdiSender.SendFrame"/> antigo/
    /// <c>PlaybackEngine.OnFrameLock/OnFrameDisplay</c>), que causava o travamento de video quadro a
    /// quadro reportado pelo usuario testando contra vMix numa rede real (o mesmo cenario com OBS +
    /// DistroAV, que usa a variante _async, ficava limpo) — qualquer lentidao de rede real stalava a
    /// propria decodificacao. Ver <see cref="NDIlib_send_send_video_async_v2"/>, a variante usada
    /// agora por <see cref="NdiSender.SendFrame"/>.
    /// </summary>
    [DllImport(NdiInterop.DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void NDIlib_send_send_video_v2(IntPtr p_instance, ref NDIlib_video_frame_v2_t p_video_data);

    /// <summary>
    /// Variante ASSINCRONA (Sprint NDI-video-async, 2026-09-11) — usada por
    /// <see cref="NdiSender.SendFrame"/> desde esta sprint. Retorna IMEDIATAMENTE, tendo so
    /// AGENDADO o quadro pra ser processado/enviado — conversao de cor, compressao e transmissao de
    /// rede acontecem de forma assincrona, fora desta chamada. Confirmado contra o header oficial
    /// Processing.NDI.Send.h (mesma assinatura usada pelo DistroAV/OBS-NDI,
    /// github.com/obs-ndi/obs-ndi).
    ///
    /// CONTRATO DE LIFETIME DO BUFFER (critico, documentacao oficial NDI —
    /// docs.ndi.video/.../asynchronous-sending-completions): a memoria apontada por
    /// <c>p_video_data.p_data</c> NAO PODE ser reescrita/liberada pelo chamador ate que um "evento
    /// sincronizante" tenha ocorrido — que e UM destes: (a) chamar a variante sincrona
    /// (<see cref="NDIlib_send_send_video_v2"/>), (b) chamar ESTA MESMA funcao de novo (o QUE
    /// sincroniza/libera o buffer da chamada ANTERIOR, nao desta), (c) passar um frame nulo, ou (d)
    /// destruir a instancia (<see cref="NDIlib_send_destroy"/>). Por isso o <c>PlaybackEngine</c>
    /// usa DOIS buffers alternados ("ping-pong") em vez de um so: enquanto o buffer A pode ainda
    /// estar em transito assincrono, o LibVLC ja decodifica o proximo quadro no buffer B — nunca
    /// escreve no mesmo buffer que ainda pode estar em voo.
    /// </summary>
    [DllImport(NdiInterop.DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void NDIlib_send_send_video_async_v2(IntPtr p_instance, ref NDIlib_video_frame_v2_t p_video_data);

    /// <summary>
    /// Sprint NDI-audio (2026-08-11), CORRECAO pos-entrega mesmo dia: funcao "nativa" de envio de
    /// audio da NDI SDK (Processing.NDI.Send.h), a mesma que exemplos oficiais e wrappers C#/.NET
    /// reais de producao usam (confirmado contra <c>vvvv/VL.IO.NDI</c>) — substitui a funcao
    /// utilitaria intercalada (<c>NDIlib_util_send_send_audio_interleaved_32f</c>), que causou
    /// <see cref="System.AccessViolationException"/> ao vivo (ver comentario completo em
    /// <see cref="NDIlib_audio_frame_v2_t"/>). Espera o buffer PLANAR (<see cref="NdiSender.SendAudioFrame"/>
    /// desintercala manualmente antes de chamar isto) — mesmo racional de seguranca de buffer da
    /// variante de video acima: nao tem sufixo <c>_async</c>, entao copia/consome o buffer
    /// internamente antes de retornar.
    /// </summary>
    [DllImport(NdiInterop.DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void NDIlib_send_send_audio_v2(IntPtr p_instance, ref NDIlib_audio_frame_v2_t p_audio_data);

    /// <summary>
    /// Sprint Vídeos-Painel/NDI-receptor (2026-12-18) — cria um "finder" (descoberta de fontes NDI
    /// na rede), ver <see cref="NdiFinder"/>. Mesma regra de <see cref="NDIlib_send_create"/>: só
    /// pode ser chamado depois de <see cref="NdiRuntime.IsAvailable"/> ser verdadeiro.
    /// </summary>
    [DllImport(NdiInterop.DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr NDIlib_find_create_v2(ref NDIlib_find_create_t p_create_settings);

    [DllImport(NdiInterop.DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void NDIlib_find_destroy(IntPtr p_instance);

    /// <summary>
    /// Bloqueia a thread chamadora até <paramref name="timeout_in_ms"/> esperando a lista de fontes
    /// mudar (nova fonte apareceu/sumiu) — <see cref="NdiFinder"/> chama isto ANTES de
    /// <see cref="NDIlib_find_get_current_sources"/> pra dar tempo da sondagem de rede da SDK
    /// terminar, mesmo padrão recomendado pela documentação oficial da NDI SDK (chamar
    /// imediatamente, sem esperar, quase sempre devolve uma lista vazia/incompleta).
    /// </summary>
    [DllImport(NdiInterop.DllName, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool NDIlib_find_wait_for_sources(IntPtr p_instance, uint timeout_in_ms);

    /// <summary>
    /// Devolve um ponteiro pro array de <see cref="NDIlib_source_t"/> atualmente conhecido pelo
    /// finder (memória possuída pela SDK, válida só até a próxima chamada a esta função OU até o
    /// finder ser destruído — <see cref="NdiFinder"/> copia tudo pra <see cref="string"/> gerenciado
    /// antes de devolver o controle pro chamador, nunca guarda o ponteiro).
    /// </summary>
    [DllImport(NdiInterop.DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr NDIlib_find_get_current_sources(IntPtr p_instance, out uint p_no_sources);

    /// <summary>
    /// Sprint NDI-Receptor (2026-12-20) — cria um receptor conectado a <see cref="NDIlib_recv_create_v3_t.source_to_connect_to"/>,
    /// ver <see cref="NdiReceiver"/>. Mesma regra de <see cref="NDIlib_send_create"/>/
    /// <see cref="NDIlib_find_create_v2"/>: só pode ser chamado depois de
    /// <see cref="NdiRuntime.IsAvailable"/> ser verdadeiro.
    /// </summary>
    [DllImport(NdiInterop.DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr NDIlib_recv_create_v3(ref NDIlib_recv_create_v3_t p_create_settings);

    [DllImport(NdiInterop.DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void NDIlib_recv_destroy(IntPtr p_instance);

    /// <summary>
    /// Bloqueia a thread chamadora até <paramref name="timeout_in_ms"/> esperando um quadro (vídeo,
    /// áudio ou metadata) chegar — devolve <see cref="NDIlib_frame_type_e.NDIlib_frame_type_none"/>
    /// se nada chegou dentro do timeout (não é erro, só "nada novo ainda"). <see cref="NdiReceiver"/>
    /// chama isto num laço, numa thread dedicada própria, nunca na UI thread nem na thread de
    /// callback do LibVLC — mesmo cuidado de latência já documentado em
    /// <see cref="NativeMethods.NDIlib_send_send_video_v2"/>.
    /// </summary>
    [DllImport(NdiInterop.DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern NDIlib_frame_type_e NDIlib_recv_capture_v2(
        IntPtr p_instance,
        out NDIlib_video_frame_v2_t p_video_data,
        IntPtr p_audio_data,
        IntPtr p_metadata,
        uint timeout_in_ms);

    /// <summary>
    /// Devolve pra SDK a memória de um quadro de vídeo recebido por
    /// <see cref="NDIlib_recv_capture_v2"/> — OBRIGATÓRIO chamar depois de cada quadro de vídeo
    /// devolvido (mesmo quando <see cref="NdiReceiver"/> decide ignorá-lo), senão a SDK para de
    /// entregar quadros novos depois de esgotar seu pool interno de buffers. <see cref="NdiReceiver"/>
    /// só chama isto DEPOIS do handler de <see cref="NdiReceiver.FrameReady"/> retornar (mesmo
    /// contrato de lifetime documentado em <see cref="NdiReceiverFrameReadyEventArgs"/>).
    /// </summary>
    [DllImport(NdiInterop.DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void NDIlib_recv_free_video_v2(IntPtr p_instance, ref NDIlib_video_frame_v2_t p_video_data);
}
