using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace CartucheiraVideo.Presentation.Views;

/// <summary>
/// Sprint Telas-Central-Unica (2026-12-09): janela "Identificar" — mostra um texto gigante por cima
/// de um monitor físico específico por alguns segundos e fecha sozinha, mesmo princípio do botão
/// "Identificar" que o próprio Windows já tem em Configurações → Sistema → Tela. Pedida depois de
/// três rodadas seguidas (v1.0.116/117/118) tentando fazer o número "Tela N" mostrado pelo software
/// bater com o número que o Windows mostra — sem confirmação real de que isso funciona em todo
/// hardware/driver. Em vez de continuar apostando em replicar um algoritmo de numeração do Windows
/// que não é documentado publicamente, este botão deixa o PRÓPRIO operador confirmar com os olhos
/// qual linha da lista (em qualquer aba — Deck 1, Deck 2 ou Teleprompter) corresponde a qual monitor
/// físico, mesmo que o número mostrado não bata exatamente com o do Windows.
///
/// Usada por <see cref="ViewModels.ScreenLayoutSettingsViewModel.IdentifyScreenCommand"/> — ela
/// resolve o <c>Screen</c> ao vivo a partir do identificador estável salvo
/// (<c>MonitorResolver.TryFindCurrentScreen</c>) e cria/mostra esta janela só quando o monitor está
/// conectado agora (não tem como "identificar" uma tela desligada).
/// </summary>
public partial class ScreenIdentifyWindow : Window
{
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;

    private readonly DispatcherTimer _autoCloseTimer;

    public ScreenIdentifyWindow(string label)
    {
        InitializeComponent();
        LabelText.Text = label;

        // Fecha sozinha — o operador nunca precisa interagir com esta janela, só olhar pra tela
        // física e ver o texto aparecer. 3 segundos é tempo suficiente pra olhar ao redor da sala
        // de TVs sem atrapalhar o fluxo de trabalho.
        _autoCloseTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _autoCloseTimer.Tick += (_, _) =>
        {
            _autoCloseTimer.Stop();
            Close();
        };
    }

    /// <summary>
    /// Mesmo truque de posicionamento de <see cref="ScreenOutputWindow.PositionOnScreen"/> (Fix
    /// v1.0.58, 2026-11-11) — <c>SetWindowPos</c> direto pelo HWND em pixels físicos, nunca
    /// <c>Window.Left</c>/<c>Top</c> do WPF (unidades lógicas, quebra com monitores de DPI
    /// diferentes). Chamar isto ANTES de <see cref="Window.Show"/> evita um flash visível no
    /// monitor errado antes do reposicionamento.
    /// </summary>
    public void PositionOnScreen(System.Windows.Forms.Screen screen)
    {
        WindowState = WindowState.Normal;

        var hwnd = new WindowInteropHelper(this).EnsureHandle();
        SetWindowPos(hwnd, IntPtr.Zero, screen.Bounds.X, screen.Bounds.Y, screen.Bounds.Width, screen.Bounds.Height, SWP_NOZORDER | SWP_NOACTIVATE);
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    /// <summary>Abre já posicionada no monitor certo e com o timer de auto-fechamento rodando — ponto de entrada único usado por <see cref="ViewModels.ScreenLayoutSettingsViewModel"/>.</summary>
    public static void ShowOn(System.Windows.Forms.Screen screen, string label)
    {
        var window = new ScreenIdentifyWindow(label);
        window.PositionOnScreen(screen);
        window.Show();
        window._autoCloseTimer.Start();
    }
}
