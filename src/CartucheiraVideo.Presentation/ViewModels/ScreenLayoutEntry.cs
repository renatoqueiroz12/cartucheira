namespace CartucheiraVideo.Presentation.ViewModels;

/// <summary>
/// Uma "Tela N" do layout fixo de monitores — Sprint Telas-Layout-Fixo (2026-12-09). Ver
/// <see cref="ScreenLayoutSettingsViewModel"/> pro conceito completo. Imutável depois de criada: um
/// novo Pull (<see cref="ScreenLayoutSettingsViewModel.PullFromWindowsCommand"/>) substitui a coleção
/// inteira, nunca edita uma entrada existente.
/// </summary>
public sealed class ScreenLayoutEntry
{
    public ScreenLayoutEntry(string deviceName, int width, int height, int x, int y, int? windowsDisplayNumber)
    {
        DeviceName = deviceName;
        Width = width;
        Height = height;
        X = x;
        Y = y;
        WindowsDisplayNumber = windowsDisplayNumber;
    }

    /// <summary>
    /// Sprint Telas-ID-Estável (2026-12-09): identificador ESTÁVEL do monitor físico
    /// (<see cref="MonitorResolver.GetStableId"/> — o caminho de interface do dispositivo quando a
    /// API consegue resolver, ou o <c>Screen.DeviceName</c> como último recurso) — é o que de fato
    /// casa com a seleção de cada Deck. Antes desta sprint guardava direto o
    /// <c>Screen.DeviceName</c> (<c>\\.\DISPLAYn</c>), que o Windows pode reatribuir INTEIRO (não só
    /// anexar) quando o conjunto de monitores ativos muda — causa raiz do "a tela que eu não
    /// desligo, que é a tela principal, se perde inteiro" relatado pelo usuário.
    /// </summary>
    public string DeviceName { get; }

    public int Width { get; }

    public int Height { get; }

    public int X { get; }

    public int Y { get; }

    /// <summary>
    /// Sprint Telas-ID-Estável (2026-12-09): o número "Tela N" que o PRÓPRIO Windows usa pra este
    /// monitor (<see cref="MonitorResolver.TryGetWindowsDisplayNumber"/>) — usado no rótulo da lista
    /// pra bater com o que o operador vê em Configurações → Sistema → Tela do Windows, em vez de uma
    /// renumeração própria por posição (causa do "o número que aparece no Windows é diferente do
    /// que aparece no software"). Nulo = não foi possível extrair no momento do Pull (rótulo cai só
    /// pra resolução/posição, sem número).
    /// </summary>
    public int? WindowsDisplayNumber { get; }
}
