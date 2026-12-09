using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace CartucheiraVideo.Infrastructure.Display;

/// <summary>
/// Sprint Telas-ID-Estável (2026-12-09): correção da causa raiz de um bug grave relatado pelo
/// usuário em produção, com TVs de 100" que ele desliga fisicamente quando não estão em uso —
/// verbatim: **"o monitor que é para ser dele aparece no Windows, mas a função TP não encontra [...]
/// o que está no Windows de tela e o que aparece no software é diferente [...] quando eu desligo o
/// monitor, também o software se perde inteiro [...] a tela que eu não desligo, que é a tela
/// principal, ele se perde inteiro"**.
///
/// Até esta sprint, TODO o código de telas (Deck "Telas"/Teleprompter) identificava um monitor só
/// por <c>System.Windows.Forms.Screen.DeviceName</c> (o nome GDI, ex. <c>"\\.\DISPLAY2"</c>) — um
/// identificador de POSIÇÃO NA LISTA DE MONITORES ATIVOS AGORA, não do monitor físico em si. Em
/// várias combinações reais de placa de vídeo/driver (confirmado pelo relato do usuário), ligar ou
/// desligar QUALQUER monitor faz o Windows RENUMERAR TODOS os <c>\\.\DISPLAYn</c> dos monitores que
/// permanecem ativos (não só anexar um novo índice no fim) — por isso até a tela PRINCIPAL, que o
/// usuário nunca desliga, "se perdia inteira" só porque outra tela (a TV de 100") mudou de estado.
/// Esse também é o motivo de "o número que aparece no Windows é diferente do que aparece no
/// software": a Sprint Telas-Layout-Fixo (v1.0.116) corrigiu a RENUMERAÇÃO NA UI, mas ainda
/// persistia/comparava pelo mesmo <c>\\.\DISPLAYn</c> instável por baixo.
///
/// <see cref="TryGetStableId"/> busca um identificador amarrado ao MONITOR FÍSICO (e à porta da
/// placa de vídeo onde ele está ligado), não à posição dele na lista de monitores ativos — o
/// "caminho de interface de dispositivo" do monitor (<c>EDD_GET_DEVICE_INTERFACE_NAME</c>, algo como
/// <c>"\\?\DISPLAY#SAM729#5&amp;1234abcd&amp;0&amp;UID4352#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}"</c>),
/// que embute o fabricante/modelo do monitor (via EDID) e a porta física da placa — estável entre
/// reconexões/religamentos na prática, diferente do índice <c>\\.\DISPLAYn</c>. "Falha honesta": se a
/// API não conseguir resolver (monitor sem EDID legível, driver exótico, qualquer erro), devolve
/// <c>null</c> — quem chama (<c>Presentation.MonitorResolver</c>) cai pro próprio
/// <c>Screen.DeviceName</c> como antes, nunca quebra.
///
/// Projeto <c>net8.0</c> puro (não <c>net8.0-windows</c>) — mesmo padrão já usado por
/// <see cref="GlobalHotkeyService"/>: P/Invoke direto contra <c>user32.dll</c>, sem depender de
/// WinForms/WPF (o tipo <c>System.Windows.Forms.Screen</c> não existe aqui de propósito, mantendo a
/// regra de camadas do projeto — Infrastructure não referencia Presentation). Esta classe trabalha
/// só com o nome GDI em texto (<c>"\\.\DISPLAYn"</c>), nunca com o tipo <c>Screen</c> em si.
/// </summary>
public static class MonitorIdentity
{
    private const uint EDD_GET_DEVICE_INTERFACE_NAME = 0x00000001;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICE
    {
        public int cb;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceString;

        public int StateFlags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceID;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceKey;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool EnumDisplayDevices(string? lpDevice, uint iDevNum, ref DISPLAY_DEVICE lpDisplayDevice, uint dwFlags);

    /// <summary>
    /// Identificador estável do monitor FÍSICO ligado agora na porta <paramref name="gdiDeviceName"/>
    /// (ex. <c>"\\.\DISPLAY2"</c>, vindo de <c>Screen.DeviceName</c>) — <c>null</c> se a API não
    /// conseguir resolver (falha honesta, nunca lança). Documentação oficial da Microsoft pra
    /// <c>EnumDisplayDevices</c>: passando <paramref name="gdiDeviceName"/> em <c>lpDevice</c> e
    /// <c>iDevNum</c>=0, a função devolve informação do MONITOR (não do adaptador) anexado àquela
    /// porta — com a flag <c>EDD_GET_DEVICE_INTERFACE_NAME</c>, <c>DeviceID</c> vira o caminho de
    /// interface do dispositivo (amarrado ao monitor/porta física), não o nome genérico do adaptador.
    /// </summary>
    public static string? TryGetStableId(string gdiDeviceName)
    {
        if (string.IsNullOrWhiteSpace(gdiDeviceName))
        {
            return null;
        }

        try
        {
            var monitor = default(DISPLAY_DEVICE);
            monitor.cb = Marshal.SizeOf<DISPLAY_DEVICE>();

            if (EnumDisplayDevices(gdiDeviceName, 0, ref monitor, EDD_GET_DEVICE_INTERFACE_NAME)
                && !string.IsNullOrWhiteSpace(monitor.DeviceID))
            {
                return monitor.DeviceID;
            }
        }
        catch
        {
            // Nunca lança — qualquer falha aqui (driver exótico, chamada indisponível) só devolve
            // null, e quem chama cai pro próprio gdiDeviceName como antes desta sprint.
        }

        return null;
    }

    /// <summary>
    /// Número "Tela N" que o PRÓPRIO Windows usa (extraído de <c>"\\.\DISPLAYn"</c>) — pra numerar a
    /// lista da UI batendo com o número que o operador vê em Configurações → Sistema → Tela do
    /// Windows, em vez de uma renumeração própria por posição (causa do "o número que aparece no
    /// Windows é diferente do que aparece no software"). <c>null</c> se o nome não seguir o padrão
    /// esperado (nunca deveria acontecer pra um <c>Screen.DeviceName</c> de verdade, mas é "falha
    /// honesta" mesmo assim).
    /// </summary>
    public static int? TryGetWindowsDisplayNumber(string gdiDeviceName)
    {
        var match = Regex.Match(gdiDeviceName ?? string.Empty, @"DISPLAY(\d+)$", RegexOptions.IgnoreCase);
        return match.Success && int.TryParse(match.Groups[1].Value, out var number) ? number : null;
    }
}
