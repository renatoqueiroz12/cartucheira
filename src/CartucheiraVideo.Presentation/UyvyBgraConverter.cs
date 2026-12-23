namespace CartucheiraVideo.Presentation;

/// <summary>
/// Sprint Telas-Saida-Direta (2026-11-10): converte um quadro UYVY 4:2:2 (o MESMO formato que já
/// circula por todo o pipeline deste Deck — entrada de <c>Ndi.NdiSender.SendFrame</c>, saída de
/// <see cref="BackgroundArtRenderer.RenderToUyvy"/>) pra BGRA32, formato que o
/// <c>System.Windows.Media.Imaging.WriteableBitmap</c> das janelas de telão (<c>Views.ScreenOutputWindow</c>)
/// precisa pra exibir o vídeo direto numa tela do Windows. É a ÚNICA conversão UYVY→BGRA32 desta
/// base — fica aqui (Presentation) porque só a Presentation precisa falar a língua do WPF; o resto
/// do pipeline (Engine/Ndi) continua falando só UYVY entre si, mesmo princípio de "cada camada fala
/// seu próprio vocabulário" já seguido no resto do projeto.
///
/// Correção pós-entrega (v1.0.140, 2026-12-23): fórmula BT.709, faixa limitada (16-235 luma,
/// 16-240 croma) — trocada da BT.601 original (ver histórico abaixo) depois do usuário reportar
/// perda de qualidade/legibilidade nas Telas "para todo tipo de fonte" e confirmar que os monitores
/// são 1920x1080 (descartando o teto de resolução do canvas fixo como causa, ver
/// arquitetura/sprint-2026-12-20-ndi-receptor.md). BT.601 é a matriz de cor do vídeo SD clássico
/// (480i/576i) — praticamente todo conteúdo HD real (qualquer arquivo 1080p, que é o único tipo de
/// conteúdo que passa por este canvas 1920x1080) é codificado em BT.709 pelo próprio LibVLC ao
/// decodificar. Usar BT.601 pra interpretar amostras Y/Cb/Cr que na origem são BT.709 é um erro de
/// colorimetria bem documentado (coeficientes de matriz errados) — produz uma imagem com cor
/// visivelmente deslocada/"lavada" comparada ao original, exatamente o tipo de diferença que uma
/// comparação lado a lado ("executando o vídeo direto numa tela" vs. "pela saída do nosso
/// software", relatada já na v1.0.132) deixaria evidente, mesmo sem nenhuma perda de resolução
/// envolvida. Coeficientes verificados contra duas fontes independentes (documentação de
/// colorspaces do kernel Linux/v4l2, e o código-fonte do libyuv do Chromium) antes de trocar — mesmo
/// rigor de verificação já exigido neste projeto pra qualquer valor numérico de conversão (ver
/// histórico do bug de enum da v1.0.126).
///
/// Histórico: fórmula inversa da ORIGINALMENTE usada por <see cref="BackgroundArtRenderer"/>
/// (também corrigida nesta versão, pra manter o ciclo arte-de-fundo→Telas consistente — ver
/// comentário completo lá). Escreve direto num buffer BGRA32 fornecido por quem chama (nunca aloca
/// um buffer novo por quadro) — pensado pra ser chamado a cada quadro recebido do Engine (callback
/// de alta frequência, mesmo caminho que já alimenta o NDI), então alocação por quadro seria
/// desperdício real.
/// </summary>
public static class UyvyBgraConverter
{
    /// <summary>
    /// Converte <paramref name="uyvy"/> (largura <paramref name="width"/>, altura
    /// <paramref name="height"/>, passo de linha <paramref name="srcStrideBytes"/>) pra
    /// <paramref name="destBgra"/>, que precisa ter pelo menos <c>width * height * 4</c> bytes
    /// (passo de linha fixo <c>width * 4</c>, sem padding — é o que <c>WriteableBitmap.WritePixels</c>
    /// espera quando a região coberta é a largura inteira). Não valida tamanhos por performance (é
    /// chamado por quadro) — quem chama (<c>ViewModels.DeckViewModel</c>) já conhece as dimensões
    /// fixas do canvas (1920x1080, mesmo canvas de sempre) e aloca os buffers uma única vez.
    /// </summary>
    public static void ConvertToBgra32(byte[] uyvy, int width, int height, int srcStrideBytes, byte[] destBgra)
    {
        var destStrideBytes = width * 4;

        for (var row = 0; row < height; row++)
        {
            var srcRowOffset = row * srcStrideBytes;
            var destRowOffset = row * destStrideBytes;

            for (var x = 0; x < width; x += 2)
            {
                var srcOffset = srcRowOffset + (x * 2);
                var u = uyvy[srcOffset + 0];
                var y0 = uyvy[srcOffset + 1];
                var v = uyvy[srcOffset + 2];
                var y1 = uyvy[srcOffset + 3];

                var (r0, g0, b0) = YuvToRgb(y0, u, v);
                WriteBgra(destBgra, destRowOffset + (x * 4), r0, g0, b0);

                if (x + 1 < width)
                {
                    var (r1, g1, b1) = YuvToRgb(y1, u, v);
                    WriteBgra(destBgra, destRowOffset + ((x + 1) * 4), r1, g1, b1);
                }
            }
        }
    }

    /// <summary>
    /// Sprint Teleprompter-NDI (2026-11-17): direção INVERSA de <see cref="ConvertToBgra32"/> — pra
    /// alimentar <c>Ndi.NdiSender.SendFrame</c> (que só fala UYVY) a partir de um quadro RENDERIZADO
    /// pelo WPF (<c>Views.TeleprompterOutputWindow.RenderToUyvy</c>, via
    /// <c>System.Windows.Media.Imaging.RenderTargetBitmap</c>, que só entrega Bgra32/Pbgra32) — é a
    /// primeira vez neste projeto que um conteúdo gerado pela própria UI (não um vídeo
    /// decodificado/uma imagem estática) precisa virar quadro NDI, então esta direção não existia
    /// até agora. Mesma fórmula BT.601 faixa limitada já usada por
    /// <c>BackgroundArtRenderer.RgbToYuv</c> — duplicada aqui de propósito, mesmo princípio de "cada
    /// classe fala seu próprio vocabulário" já seguido entre as outras conversões deste arquivo/
    /// <c>BackgroundArtRenderer</c> (ver comentário de classe).
    ///
    /// <paramref name="width"/> ÍMPAR é arredondado pra baixo (sempre par) antes de converter — um
    /// grupo UYVY de 2 pixels/4 bytes nunca pode ser cortado ao meio (mesma regra de
    /// <c>BackgroundArtRenderer.ComputeLetterboxSize</c>); a última coluna de uma largura ímpar
    /// simplesmente não entra no quadro NDI (perda de 1px, imperceptível, nunca acontece na prática —
    /// resoluções de monitor e o canvas fixo 1920x1080 off-screen são sempre pares).
    /// </summary>
    /// <param name="bgra">Buffer de origem Bgra32 (<paramref name="width"/> * <paramref name="height"/> * 4 bytes, passo de linha fixo width*4, sem padding — o que <c>RenderTargetBitmap.CopyPixels</c> entrega pedindo esse stride).</param>
    /// <param name="width">Largura em pixels (arredondada pra baixo pra um valor par antes de converter).</param>
    /// <param name="height">Altura em pixels.</param>
    /// <returns>Buffer UYVY novo, largura efetiva (par) x <paramref name="height"/>, passo de linha = largura efetiva * 2.</returns>
    public static byte[] ConvertFromBgra32(byte[] bgra, int width, int height)
    {
        var evenWidth = width - (width % 2);
        var dest = new byte[height * evenWidth * 2];
        ConvertFromBgra32(bgra, width, height, dest);
        return dest;
    }

    /// <summary>
    /// Correção pós-entrega (v1.0.128, 2026-12-21, Sprint NDI-Receptor): mesma conversão de
    /// <see cref="ConvertFromBgra32(byte[],int,int)"/>, mas escrevendo em
    /// <paramref name="destUyvy"/> (precisa ter pelo menos <c>height * (width - width % 2) * 2</c>
    /// bytes) em vez de alocar um buffer novo — pensado pra um caminho QUENTE chamado a cada quadro
    /// (<c>ViewModels.DeckViewModel.FeedExternalVideoFrame</c>, reenviando uma fonte NDI RECEBIDA com
    /// canal alfa pro NDI-out, que só fala UYVY), onde alocar um buffer novo por quadro seria
    /// desperdício real — mesmo racional já documentado na classe pra <see cref="ConvertToBgra32"/>.
    /// </summary>
    public static void ConvertFromBgra32(byte[] bgra, int width, int height, byte[] destUyvy)
    {
        var evenWidth = width - (width % 2);
        var srcStrideBytes = width * 4;
        var destStrideBytes = evenWidth * 2;

        for (var row = 0; row < height; row++)
        {
            var srcRowOffset = row * srcStrideBytes;
            var destRowOffset = row * destStrideBytes;

            for (var x = 0; x < evenWidth; x += 2)
            {
                var i0 = srcRowOffset + (x * 4);
                var i1 = srcRowOffset + ((x + 1) * 4);

                // Bgra32: B,G,R,A nesta ordem em memória.
                var (y0, u0, v0) = RgbToYuv(bgra[i0 + 2], bgra[i0 + 1], bgra[i0 + 0]);
                var (y1, u1, v1) = RgbToYuv(bgra[i1 + 2], bgra[i1 + 1], bgra[i1 + 0]);

                var u = (byte)((u0 + u1) / 2);
                var v = (byte)((v0 + v1) / 2);

                var o = destRowOffset + (x * 2);
                destUyvy[o + 0] = u;
                destUyvy[o + 1] = y0;
                destUyvy[o + 2] = v;
                destUyvy[o + 3] = y1;
            }
        }
    }

    /// <summary>BT.709, faixa limitada (16-235 luma, 16-240 croma) — trocada de BT.601 na v1.0.140 (ver comentário de classe). Mesma convenção de <c>BackgroundArtRenderer.RgbToYuv</c>, duplicada aqui de propósito (ver comentário de <see cref="ConvertFromBgra32"/>).</summary>
    private static (byte Y, byte U, byte V) RgbToYuv(byte r, byte g, byte b)
    {
        var y = 16.0 + ((0.183 * r) + (0.614 * g) + (0.062 * b));
        var u = 128.0 + ((-0.101 * r) - (0.338 * g) + (0.439 * b));
        var v = 128.0 + ((0.439 * r) - (0.399 * g) - (0.040 * b));

        return ((byte)Clamp(y), (byte)Clamp(u), (byte)Clamp(v));
    }

    private static void WriteBgra(byte[] dest, int offset, byte r, byte g, byte b)
    {
        dest[offset + 0] = b;
        dest[offset + 1] = g;
        dest[offset + 2] = r;
        dest[offset + 3] = 255; // A — sempre opaco, este quadro nunca tem transparência.
    }

    /// <summary>Inversa de <c>BackgroundArtRenderer.RgbToYuv</c> — BT.709, faixa limitada (trocada de BT.601 na v1.0.140, ver comentário de classe). O multiplicador de luma (1.164 = 255/219) é o MESMO em BT.601 e BT.709 — vem só do intervalo de faixa limitada (16-235), independente da matriz Kr/Kb; só os coeficientes de croma mudam.</summary>
    private static (byte R, byte G, byte B) YuvToRgb(byte y, byte u, byte v)
    {
        var yF = y - 16.0;
        var uF = u - 128.0;
        var vF = v - 128.0;

        var r = (1.164 * yF) + (1.793 * vF);
        var g = (1.164 * yF) - (0.533 * vF) - (0.213 * uF);
        var b = (1.164 * yF) + (2.112 * uF);

        return ((byte)Clamp(r), (byte)Clamp(g), (byte)Clamp(b));
    }

    private static double Clamp(double value) => Math.Clamp(value, 0, 255);
}
