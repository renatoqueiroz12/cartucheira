namespace CartucheiraVideo.Presentation.ViewModels;

/// <summary>
/// Uma "Tela N" do layout fixo de monitores — Sprint Telas-Layout-Fixo (2026-12-09). Ver
/// <see cref="ScreenLayoutSettingsViewModel"/> pro conceito completo. Imutável depois de criada: um
/// novo Pull (<see cref="ScreenLayoutSettingsViewModel.PullFromWindowsCommand"/>) substitui a coleção
/// inteira, nunca edita uma entrada existente.
/// </summary>
public sealed class ScreenLayoutEntry
{
    public ScreenLayoutEntry(string deviceName, int width, int height, int x, int y)
    {
        DeviceName = deviceName;
        Width = width;
        Height = height;
        X = x;
        Y = y;
    }

    /// <summary>Identificador estável do monitor (<c>System.Windows.Forms.Screen.DeviceName</c>) — é o que de fato casa com a seleção de cada Deck.</summary>
    public string DeviceName { get; }

    public int Width { get; }

    public int Height { get; }

    public int X { get; }

    public int Y { get; }
}
