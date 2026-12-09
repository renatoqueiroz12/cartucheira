namespace CartucheiraVideo.Presentation;

/// <summary>
/// Sprint Telas-ID-Estável (2026-12-09): ponte entre o identificador estável de monitor
/// (<see cref="Infrastructure.Display.MonitorIdentity"/>, amarrado ao monitor físico/porta da placa
/// de vídeo) e os monitores que o Windows reconhece AGORA
/// (<c>System.Windows.Forms.Screen.AllScreens</c> — nome totalmente qualificado de propósito, nunca
/// <c>using System.Windows.Forms;</c> neste projeto por causa da ambiguidade já documentada no
/// .csproj com tipos WPF homônimos como <c>Application</c>). Todo lugar que hoje guarda/compara
/// contra <c>Screen.DeviceName</c> (<c>"\\.\DISPLAYn"</c>) — Deck "Telas"
/// (<see cref="ViewModels.DeckSettingsViewModel"/>/<see cref="ViewModels.DeckViewModel"/>/
/// <see cref="ViewModels.ScreenLayoutSettingsViewModel"/>) e Teleprompter
/// (<see cref="ViewModels.TeleprompterSettingsViewModel"/>/<see cref="ViewModels.TeleprompterViewModel"/>)
/// — passa a usar <see cref="GetStableId"/> pra persistir/comparar, e <see cref="TryFindCurrentScreen"/>
/// só no momento de converter de volta pra um <c>Screen</c> de verdade (pra realmente posicionar uma
/// janela, que exige o tipo concreto).
/// </summary>
public static class MonitorResolver
{
    /// <summary>
    /// Identificador estável de um monitor DETECTADO AGORA — o caminho de interface do dispositivo
    /// (estável entre reconexões/religamentos) quando <see cref="Infrastructure.Display.MonitorIdentity.TryGetStableId"/>
    /// consegue resolver, ou o próprio <c>Screen.DeviceName</c> como último recurso honesto (nunca
    /// deixa um monitor sem identificador nenhum).
    /// </summary>
    public static string GetStableId(System.Windows.Forms.Screen screen) =>
        Infrastructure.Display.MonitorIdentity.TryGetStableId(screen.DeviceName) ?? screen.DeviceName;

    /// <summary>
    /// Acha o monitor ligado AGORA cujo identificador estável bate com <paramref name="storedStableId"/>
    /// — pode ter um <c>Screen.DeviceName</c> (<c>\\.\DISPLAYn</c>) diferente do que tinha quando foi
    /// salvo, já que é justamente esse índice que o Windows pode reatribuir. <c>null</c> = nenhum
    /// monitor ligado agora corresponde (desconectado de verdade, ou nunca existiu).
    /// </summary>
    public static System.Windows.Forms.Screen? TryFindCurrentScreen(string storedStableId)
    {
        foreach (var screen in System.Windows.Forms.Screen.AllScreens)
        {
            if (string.Equals(GetStableId(screen), storedStableId, StringComparison.OrdinalIgnoreCase))
            {
                return screen;
            }
        }

        return null;
    }

    /// <summary>
    /// Número "Tela N" que o PRÓPRIO Windows usa pra este monitor (extraído de <c>Screen.DeviceName</c>)
    /// — pra rótulo da UI bater com o que o operador vê em Configurações → Sistema → Tela do Windows.
    /// <c>null</c> se não for possível extrair (o rótulo cai pro índice de detecção como antes).
    /// </summary>
    public static int? TryGetWindowsDisplayNumber(System.Windows.Forms.Screen screen) =>
        Infrastructure.Display.MonitorIdentity.TryGetWindowsDisplayNumber(screen.DeviceName);
}
