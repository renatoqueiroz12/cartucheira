using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using CartucheiraVideo.Configuration;
using CartucheiraVideo.Presentation.Mvvm;

namespace CartucheiraVideo.Presentation.ViewModels;

/// <summary>
/// Sprint Telas-Layout-Fixo (2026-12-09): pedido direto do usuário depois de testar a Sprint
/// Telas-Saída-Direta na máquina de produção real, com TVs de 100" que ele desliga fisicamente
/// quando não estão em uso — verbatim: "o software ele está pegando uma configuração e está se
/// perdendo conforme acontece qualquer ajuste [...] quando eu estou ligando elas de novo, o software
/// tenta se reorganizar e se perde inteiro".
///
/// Causa raiz: até esta sprint, a aba "Telas" de cada Deck
/// (<see cref="DeckSettingsViewModel.AvailableScreens"/>) montava a lista de monitores (rótulos
/// "Tela 1"/"Tela 2"/posição/resolução) direto de <c>System.Windows.Forms.Screen.AllScreens</c> toda
/// vez que a janela de Configurações era construída — ou seja, o programa sempre "tentava reconhecer
/// pelo Windows" de novo. A SELEÇÃO de cada Deck já era estável (chaveada por
/// <c>Screen.DeviceName</c>, nunca por posição/índice — ver <see cref="ScreenOptionViewModel"/>), mas
/// a ORDEM/numeração "Tela N" podia sair diferente a cada detecção (a ordem de
/// <c>Screen.AllScreens</c> não é garantida estável entre uma detecção e outra, especialmente
/// desligando/religando monitores), dando a impressão de que a configuração "se perdeu inteira",
/// mesmo a seleção de cada Deck continuando tecnicamente correta por baixo.
///
/// Esta ViewModel é o "layout fixo" compartilhado pelos dois Decks (a disposição física dos
/// monitores é uma verdade só, independente de qual Deck manda vídeo pra qual tela — cada Deck
/// continua escolhendo sua PRÓPRIA seleção dentro deste layout, ver <see cref="DeckSettingsViewModel"/>
/// e <see cref="SettingsViewModel"/>, que injeta a MESMA instância nos dois painéis de Deck, mesmo
/// padrão já usado por <see cref="UdpPortSettingsViewModel"/>/<see cref="LivewireOutputsSettingsViewModel"/>).
///
/// Em vez de reconsultar o Windows toda vez que a janela abre, <see cref="Entries"/> só muda quando o
/// operador clica explicitamente em "Puxar configuração do Windows" (<see cref="PullFromWindowsCommand"/>)
/// — ela lê <c>Screen.AllScreens</c> NAQUELE instante, ordena da esquerda pra direita (<c>Bounds.X</c>
/// crescente, mesmo critério visual da tela Configurações → Sistema → Tela do próprio Windows) e
/// substitui a coleção inteira. O Salvar normal da janela de Configurações
/// (<see cref="SettingsViewModel.Save"/>, via <see cref="ApplyTo"/>) persiste esse layout junto com
/// tudo o mais — a partir daí ele vira o "default" (<see cref="AppSettingsSnapshot.ScreenLayout"/>), e
/// as abas Telas dos dois Decks passam a montar a lista A PARTIR DELE, não de uma nova consulta ao
/// Windows. Desligar uma tela não dispara mais nenhuma tentativa de reorganização — ela só aparece
/// marcada como "não detectada agora" (mesmo aviso que já existia), sem jamais mexer na ordem/rótulo
/// de nenhuma outra linha.
///
/// Compatibilidade: enquanto nenhum Pull for feito (<see cref="HasPulledLayout"/> falso — instalação
/// nova, ou <c>settings.json</c> de antes desta sprint), o comportamento permanece EXATAMENTE o
/// antigo (consulta live a cada abertura) — ver fallback em
/// <c>DeckSettingsViewModel.BuildAvailableScreens</c>. Nada muda pra quem nunca clicar no botão novo.
/// </summary>
public sealed class ScreenLayoutSettingsViewModel : ViewModelBase
{
    private string? _lastPullStatus;

    public ScreenLayoutSettingsViewModel(AppSettingsSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        Entries = new ObservableCollection<ScreenLayoutEntry>(
            snapshot.ScreenLayout
                .OrderBy(e => e.SlotIndex)
                .Select(e => new ScreenLayoutEntry(e.DeviceName, e.Width, e.Height, e.X, e.Y, e.SlotIndex)));

        PullFromWindowsCommand = new RelayCommand(_ => PullFromWindows());
    }

    /// <summary>
    /// Layout fixo atual — vazio = nenhum Pull feito ainda nesta instalação (ver
    /// <see cref="HasPulledLayout"/>). Substituída inteira a cada clique em
    /// <see cref="PullFromWindowsCommand"/>; só persiste de verdade no disco quando o operador clica
    /// no Salvar global da janela de Configurações (<see cref="ApplyTo"/>).
    /// </summary>
    public ObservableCollection<ScreenLayoutEntry> Entries { get; }

    /// <summary>Verdadeiro = já existe um layout fixo (puxado nesta sessão ou carregado do disco) — decide se as abas Telas usam este layout parado ou a consulta live antiga (ver comentário da classe).</summary>
    public bool HasPulledLayout => Entries.Count > 0;

    /// <summary>Re-lê <c>Screen.AllScreens</c> agora e substitui <see cref="Entries"/> — único jeito de mudar o layout fixo (nunca acontece sozinho). Só aplicado/persistido de verdade quando o operador clicar em Salvar depois.</summary>
    public ICommand PullFromWindowsCommand { get; }

    /// <summary>Mensagem de feedback mostrada ao lado do botão logo depois de puxar — estado só de UI, não persistido, some ao reabrir a janela de Configurações.</summary>
    public string? LastPullStatus
    {
        get => _lastPullStatus;
        private set => SetProperty(ref _lastPullStatus, value);
    }

    /// <summary>
    /// Sprint Telas-ID-Estável (2026-12-09): <see cref="ScreenLayoutEntry.DeviceName"/> passou a
    /// guardar <see cref="MonitorResolver.GetStableId"/> (não mais o <c>Screen.DeviceName</c> cru) —
    /// é o que sobrevive a um religamento de monitor. A ordem/numeração exibida agora usa o número
    /// "Tela N" que o PRÓPRIO Windows atribui (<see cref="MonitorResolver.TryGetWindowsDisplayNumber"/>),
    /// não mais uma reordenação por posição X — corrige o "número que aparece no Windows é diferente
    /// do que aparece no software" relatado pelo usuário (os números numa tela de Display Settings do
    /// Windows não são necessariamente da esquerda pra direita).
    /// </summary>
    private void PullFromWindows()
    {
        var detected = System.Windows.Forms.Screen.AllScreens
            .Select(s => new
            {
                Screen = s,
                StableId = MonitorResolver.GetStableId(s),
                WindowsNumber = MonitorResolver.TryGetWindowsDisplayNumber(s)
            })
            .OrderBy(t => t.WindowsNumber ?? int.MaxValue)
            .ThenBy(t => t.Screen.Bounds.X)
            .ToList();

        Entries.Clear();
        foreach (var item in detected)
        {
            Entries.Add(new ScreenLayoutEntry(item.StableId, item.Screen.Bounds.Width, item.Screen.Bounds.Height, item.Screen.Bounds.X, item.Screen.Bounds.Y, item.WindowsNumber));
        }

        LastPullStatus = Entries.Count switch
        {
            0 => "Nenhum monitor detectado agora — confira as conexões e tente puxar de novo.",
            1 => "1 tela puxada do Windows agora. Clique em Salvar para fixar esta configuração como padrão.",
            _ => $"{Entries.Count} telas puxadas do Windows agora. Clique em Salvar para fixar esta configuração como padrão."
        };
    }

    /// <summary>Grava o layout atual (puxado nesta sessão, ou herdado do disco se nenhum Pull foi feito) de volta no snapshot — chamado pelo Salvar global, mesmo padrão simples de <c>NdiNetworkSettingsViewModel.ApplyTo</c>/<c>BackgroundArtSettingsViewModel.ApplyTo</c>.</summary>
    public void ApplyTo(AppSettingsSnapshot snapshot)
    {
        snapshot.ScreenLayout = Entries
            .Select((entry, index) => new ScreenLayoutEntrySnapshot
            {
                DeviceName = entry.DeviceName,
                SlotIndex = entry.WindowsDisplayNumber ?? (index + 1),
                Width = entry.Width,
                Height = entry.Height,
                X = entry.X,
                Y = entry.Y
            })
            .ToList();
    }
}
