using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using CartucheiraVideo.Configuration;
using CartucheiraVideo.Presentation.Mvvm;
using CartucheiraVideo.Presentation.Views;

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
        IdentifyScreenCommand = new RelayCommand(p => IdentifyScreen(p as string));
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

    /// <summary>
    /// Sprint Telas-Central-Unica (2026-12-09): abre uma janela "Identificar" (texto gigante, alguns
    /// segundos, fecha sozinha — ver <see cref="Views.ScreenIdentifyWindow"/>) em cima do monitor
    /// físico correspondente ao identificador estável recebido como parâmetro (<c>CommandParameter</c>
    /// vindo da XAML — <c>ScreenOptionViewModel.DeviceName</c> numa linha da aba Telas de um Deck, ou
    /// <c>TeleprompterSettingsViewModel.SelectedScreenDeviceName</c>). Depois de três rodadas seguidas
    /// tentando fazer o número "Tela N" bater com o que o Windows mostra, sem confirmação real de
    /// sucesso — este comando é a alternativa definitiva: deixa o PRÓPRIO operador confirmar, com os
    /// olhos, qual linha corresponde a qual monitor físico, independente de qualquer número bater ou
    /// não. Compartilhado pelos dois Decks e pelo Teleprompter (mesma instância injetada, ver
    /// <see cref="SettingsViewModel"/>) — um único botão "Identificar" por linha/seleção em qualquer
    /// uma das três abas.
    /// </summary>
    public ICommand IdentifyScreenCommand { get; }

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

    /// <summary>
    /// Sprint Telas-Central-Unica (2026-12-09): resolve o <c>Screen</c> ao vivo pelo identificador
    /// estável recebido (<see cref="MonitorResolver.TryFindCurrentScreen"/>) e abre a janela
    /// "Identificar" nele — "falha honesta" se o monitor não estiver conectado agora (nulo ou vazio),
    /// avisa em <see cref="LastPullStatus"/> em vez de travar/não fazer nada silenciosamente.
    /// </summary>
    private void IdentifyScreen(string? stableId)
    {
        if (string.IsNullOrEmpty(stableId))
        {
            return;
        }

        var screen = MonitorResolver.TryFindCurrentScreen(stableId);
        if (screen is null)
        {
            LastPullStatus = "Essa tela não está conectada agora — não dá pra identificar. Confira se a placa/cabo/TV estão ligados.";
            return;
        }

        var displayNumber = MonitorResolver.TryGetWindowsDisplayNumber(screen);
        var label = displayNumber is int number ? $"Tela {number}" : "Tela";
        ScreenIdentifyWindow.ShowOn(screen, label);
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

    /// <summary>
    /// Sprint Telas-Central-Unica (2026-12-09): FONTE ÚNICA da lista "quais monitores existem agora,
    /// em que ordem, com qual rótulo Tela N" — antes desta sprint, <c>DeckSettingsViewModel.BuildAvailableScreens</c>
    /// e <c>TeleprompterSettingsViewModel</c> tinham cada um sua PRÓPRIA cópia desta lógica (o Deck
    /// reagia a <see cref="Entries"/>/<see cref="HasPulledLayout"/>; o Teleprompter nem sequer conhecia
    /// esta ViewModel — fazia sua própria consulta a <c>Screen.AllScreens</c> uma única vez, na
    /// construção, nunca mais atualizada). Isso permitia os dois discordarem sobre o que está
    /// conectado/qual é o identificador certo — motivo real, junto com dado antigo não migrado (ver
    /// <see cref="AppSettingsSnapshot.ScreenIdentitySchemaVersion"/>), do usuário relatar "salvo a tela
    /// no teleprompter, ele perde a configuração da tela dos decks": o Teleprompter podia estar
    /// mostrando uma lista completamente desatualizada/divergente da dos Decks, já que não existia
    /// NENHUM elo entre as duas.
    ///
    /// Agora tanto <c>DeckSettingsViewModel</c> quanto <c>TeleprompterSettingsViewModel</c> chamam este
    /// método (e os dois se inscrevem em <see cref="Entries"/>.CollectionChanged pra remontar quando
    /// qualquer Deck clicar em "Puxar") — mesma regra HasPulledLayout-ou-live-direto de sempre, só que
    /// escrita uma vez só.
    /// </summary>
    public IReadOnlyList<ResolvedScreenEntry> ResolveCurrentEntries()
    {
        var liveDeviceNames = new HashSet<string>(System.Windows.Forms.Screen.AllScreens.Select(MonitorResolver.GetStableId));
        var result = new List<ResolvedScreenEntry>();

        if (HasPulledLayout)
        {
            foreach (var entry in Entries)
            {
                var isConnected = liveDeviceNames.Contains(entry.DeviceName);
                var label = entry.WindowsDisplayNumber is int number
                    ? $"Tela {number} — {entry.Width}x{entry.Height} em ({entry.X},{entry.Y})"
                    : $"{entry.Width}x{entry.Height} em ({entry.X},{entry.Y})";
                result.Add(new ResolvedScreenEntry(entry.DeviceName, label, isConnected));
            }
        }
        else
        {
            foreach (var screen in System.Windows.Forms.Screen.AllScreens)
            {
                var stableId = MonitorResolver.GetStableId(screen);
                var displayNumber = MonitorResolver.TryGetWindowsDisplayNumber(screen);
                var label = displayNumber is int number
                    ? $"Tela {number} — {screen.Bounds.Width}x{screen.Bounds.Height} em ({screen.Bounds.X},{screen.Bounds.Y})"
                    : $"{screen.Bounds.Width}x{screen.Bounds.Height} em ({screen.Bounds.X},{screen.Bounds.Y})";
                result.Add(new ResolvedScreenEntry(stableId, label, IsConnected: true));
            }
        }

        return result;
    }
}

/// <summary>
/// Uma linha resolvida de <see cref="ScreenLayoutSettingsViewModel.ResolveCurrentEntries"/> —
/// <paramref name="StableId"/> é sempre <see cref="MonitorResolver.GetStableId"/> (nunca <c>Screen.DeviceName</c>
/// cru), <paramref name="Label"/> já vem pronto pra exibir ("Tela N — WxH em (X,Y)"), <paramref name="IsConnected"/>
/// indica se este monitor está ligado/detectável AGORA (sempre verdadeiro no ramo sem layout fixo —
/// ali a lista JÁ É a consulta ao vivo).
/// </summary>
public sealed record ResolvedScreenEntry(string StableId, string Label, bool IsConnected);
