namespace CartucheiraVideo.Configuration;

/// <summary>
/// Sprint Telas-Layout-Fixo (2026-12-09): uma linha do layout fixo de monitores, puxado
/// explicitamente do Windows pelo operador (ver
/// <c>Presentation.ViewModels.ScreenLayoutSettingsViewModel</c>, botão "Puxar configuração do
/// Windows" na aba Telas) e persistido como "default" — nunca mais recalculado sozinho a cada
/// abertura da tela de Configurações.
///
/// Pedido do usuário, verbatim: tem TVs de 100" que desliga fisicamente quando não estão em uso;
/// antes desta sprint, a aba Telas remontava a lista (e a numeração "Tela N") direto do Windows toda
/// vez que a janela abria — religar as TVs podia fazer essa lista reaparecer em ordem/numeração
/// diferente da sessão anterior, dando a impressão de que a configuração "se perdeu", mesmo a seleção
/// de cada Deck (por <see cref="DeviceName"/>, nunca por posição) continuando correta por baixo. A
/// partir de agora, só o botão "Puxar" re-lê o Windows; o resto do tempo esta lista fica parada,
/// mostrando "não detectada agora" pra qualquer entrada que a placa/TV não esteja enxergando no
/// momento, sem jamais reordenar ou renumerar as outras.
/// </summary>
public sealed class ScreenLayoutEntrySnapshot
{
    /// <summary>Identificador estável do monitor (<c>System.Windows.Forms.Screen.DeviceName</c>, ex. <c>"\\.\DISPLAY2"</c>) — é o que de fato casa com a seleção de cada Deck (<c>DeckSettingsSnapshot.ScreenOutputDeviceNames</c>).</summary>
    public string DeviceName { get; set; } = string.Empty;

    /// <summary>Rótulo "Tela N" (1-based) — a ordem em que este monitor estava no momento do Pull (esquerda pra direita, por posição X/Y). Só exibição; nunca usado pra casar seleção.</summary>
    public int SlotIndex { get; set; }

    /// <summary>Resolução/posição no momento do Pull — só informativo, pro rótulo da lista ("Tela 2 — 1920x1080 em (1920,0)"); nunca usado pra reposicionar nada sozinho.</summary>
    public int Width { get; set; }

    public int Height { get; set; }

    public int X { get; set; }

    public int Y { get; set; }
}
