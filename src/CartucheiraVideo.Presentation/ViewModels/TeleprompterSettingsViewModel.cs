using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Linq;
using CartucheiraVideo.Configuration;
using CartucheiraVideo.Engine;
using CartucheiraVideo.Presentation.Mvvm;

namespace CartucheiraVideo.Presentation.ViewModels;

/// <summary>
/// ViewModel da oitava seção da janela de Configurações — "Teleprompter" (Sprint Teleprompter,
/// 2026-11-16, pedido literal do usuário: "você cria uma abinha teleprompter, saída de vídeo, e
/// modo invertido ou não [...] vai ter uma configuração lá para input de áudio"). Mesmo padrão
/// simples de <see cref="BackgroundArtSettingsViewModel"/>/<see cref="PlaylistSettingsViewModel"/> —
/// só o <see cref="AppSettingsSnapshot"/>, sem lista compartilhada com outra seção.
///
/// Diferente da aba "Telas" de cada Deck (<see cref="DeckSettingsViewModel.AvailableScreens"/>, uma
/// lista de checkboxes — vários monitores ao mesmo tempo): aqui <see cref="SelectedScreenDeviceName"/>
/// é SELEÇÃO ÚNICA, porque só existe UMA janela de saída do Teleprompter (ver
/// <see cref="TeleprompterViewModel"/>). Mesmo princípio de "falha honesta" de
/// <see cref="DeckSettingsViewModel.BuildAvailableScreens"/> pra um monitor salvo que não está mais
/// conectado — a seleção continua lá, só marcada como "não detectada agora".
///
/// Sprint Telas-Central-Unica (2026-12-09): até esta sprint, <see cref="ScreenOptions"/> era montada
/// UMA VEZ (no construtor) direto de <c>Screen.AllScreens</c>, sem NENHUM elo com o layout fixo
/// compartilhado dos Decks (<see cref="ScreenLayoutSettingsViewModel"/>) — nem reagia a um clique em
/// "Puxar configuração do Windows", nem usava o mesmo identificador "congelado". Na prática, o
/// Teleprompter podia mostrar uma lista de telas completamente desatualizada/divergente da dos Decks
/// (só se atualizava ao fechar/reabrir a janela de Configurações, e mesmo assim sempre fazia consulta
/// live, nunca honrando o layout fixo) — causa real, junto com dado antigo não migrado, do usuário
/// relatar "salvo a tela no teleprompter, ele perde a configuração da tela dos decks" e "o TP não está
/// encontrando um monitor, está meio perdido". Agora esta ViewModel recebe a MESMA instância de
/// <see cref="ScreenLayoutSettingsViewModel"/> injetada nos dois Decks (ver <see cref="SettingsViewModel"/>)
/// e se inscreve no mesmo <c>Entries.CollectionChanged</c> — Deck e Teleprompter nunca mais podem
/// discordar sobre o que está conectado ou qual é o identificador certo de cada monitor.
/// </summary>
public sealed class TeleprompterSettingsViewModel : ViewModelBase
{
    private readonly ScreenLayoutSettingsViewModel _screenLayout;
    private string? _selectedScreenDeviceName;
    private bool _mirrorMode;
    private string? _selectedAudioInputDeviceId;
    private bool _voiceTrackingEnabled;
    private TeleprompterSourceDeck _sourceDeckSetting;
    private double _fontSizePt;
    private double _zoomPercent;
    private bool _highlightCurrentLine;
    private bool _ndiEnabled;
    private string _ndiChannelName;

    public TeleprompterSettingsViewModel(AppSettingsSnapshot snapshot, ScreenLayoutSettingsViewModel screenLayout)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(screenLayout);

        _screenLayout = screenLayout;

        var teleprompter = snapshot.Teleprompter;

        _selectedScreenDeviceName = teleprompter.ScreenOutputDeviceName;
        ScreenOptions = new ObservableCollection<ComboOption<string?>>();
        RebuildScreenOptions();

        // Sprint Telas-Central-Unica (2026-12-09): mesmo padrão de DeckSettingsViewModel — quando o
        // layout fixo compartilhado muda (operador clicou em "Puxar configuração do Windows", possivelmente
        // na aba Telas de um Deck, com a janela de Configurações já aberta na aba Teleprompter), a lista
        // de telas daqui remonta na hora, sem precisar fechar/reabrir a janela de Configurações.
        _screenLayout.Entries.CollectionChanged += OnScreenLayoutEntriesChanged;

        AudioInputOptions = BuildAudioInputOptions();
        _selectedAudioInputDeviceId = teleprompter.AudioInputDeviceId;

        _mirrorMode = teleprompter.MirrorMode;
        _voiceTrackingEnabled = teleprompter.VoiceTrackingEnabled;
        _sourceDeckSetting = teleprompter.SourceDeckSetting;
        _fontSizePt = teleprompter.FontSizePt;
        _zoomPercent = teleprompter.ZoomPercent;
        _highlightCurrentLine = teleprompter.HighlightCurrentLine;
        _ndiEnabled = teleprompter.NdiEnabled;
        _ndiChannelName = teleprompter.NdiChannelName ?? string.Empty;
    }

    /// <summary>Opções do combo "Tela de saída" — "Nenhuma" (Value nulo, fica sem janela de Teleprompter nenhuma) no topo + uma por monitor detectado agora, mesmo padrão de combo "Nenhuma"/escolha explícita já usado por <see cref="BackgroundArtSettingsViewModel.ActiveOptions"/>. Reage a mudanças no layout fixo compartilhado — ver comentário de classe.</summary>
    public ObservableCollection<ComboOption<string?>> ScreenOptions { get; }

    /// <summary>
    /// Sprint Telas-Central-Unica (2026-12-09): layout fixo compartilhado — MESMA instância injetada
    /// nos dois Decks. A XAML de <see cref="Views.TeleprompterSettingsPanel"/> usa isto só pra expor
    /// o botão "Identificar" (<c>ScreenLayout.IdentifyScreenCommand</c>) ao lado do combo de tela —
    /// mesmo padrão de <see cref="DeckSettingsViewModel.ScreenLayout"/>.
    /// </summary>
    public ScreenLayoutSettingsViewModel ScreenLayout => _screenLayout;

    /// <summary><c>MonitorResolver.GetStableId</c> (Sprint Telas-ID-Estável, 2026-12-09 — antes era <c>Screen.DeviceName</c> cru) da tela escolhida pro Teleprompter, ou nulo = nenhuma (sem janela de saída).</summary>
    public string? SelectedScreenDeviceName
    {
        get => _selectedScreenDeviceName;
        set => SetProperty(ref _selectedScreenDeviceName, value);
    }

    /// <summary>"Modo invertido" — espelha o texto horizontalmente, só faz sentido com vidro/espelho de 45° (beam splitter) na frente da câmera. Ver comentário completo em <see cref="TeleprompterSettingsSnapshot.MirrorMode"/>.</summary>
    public bool MirrorMode
    {
        get => _mirrorMode;
        set => SetProperty(ref _mirrorMode, value);
    }

    /// <summary>Opções do combo "Entrada de áudio" — "Padrão do sistema" (Value nulo) no topo + um microfone por dispositivo WASAPI de captura detectado agora, mesmo padrão de <see cref="DeckSettingsViewModel.AudioDevices"/> (lá são saídas; aqui é a única entrada deste projeto).</summary>
    public IReadOnlyList<ComboOption<string?>> AudioInputOptions { get; }

    /// <summary>Id do microfone (WASAPI) usado pro acompanhamento automático por voz — nulo = padrão do sistema.</summary>
    public string? SelectedAudioInputDeviceId
    {
        get => _selectedAudioInputDeviceId;
        set => SetProperty(ref _selectedAudioInputDeviceId, value);
    }

    /// <summary>Liga/desliga o acompanhamento automático por voz — o controle manual (seta/roda do mouse na janela de saída) continua disponível nos dois estados, nunca só isto. Ver comentário completo em <see cref="TeleprompterSettingsSnapshot.VoiceTrackingEnabled"/>.</summary>
    public bool VoiceTrackingEnabled
    {
        get => _voiceTrackingEnabled;
        set => SetProperty(ref _voiceTrackingEnabled, value);
    }

    /// <summary>Opções do combo "Deck fonte" — "Deck 1"/"Deck 2", mesmo vocabulário já usado pelo resto da Configuração (<c>Deck1Settings</c>/<c>Deck2Settings</c>).</summary>
    public IReadOnlyList<ComboOption<TeleprompterSourceDeck>> SourceDeckOptions { get; } = new[]
    {
        new ComboOption<TeleprompterSourceDeck> { Value = TeleprompterSourceDeck.DeckA, Label = "Deck 1" },
        new ComboOption<TeleprompterSourceDeck> { Value = TeleprompterSourceDeck.DeckB, Label = "Deck 2" }
    };

    /// <summary>Qual Deck é "o apresentador" — sempre fixo (decisão confirmada com o usuário: nunca troca sozinho qual Deck o Teleprompter segue, mesmo com os dois Decks tocando ao mesmo tempo).</summary>
    public TeleprompterSourceDeck SourceDeckSetting
    {
        get => _sourceDeckSetting;
        set => SetProperty(ref _sourceDeckSetting, value);
    }

    /// <summary>
    /// Tamanho da fonte (pontos) do texto na janela de saída — clamp defensivo, mesmo padrão já usado
    /// por outras portas/campos numéricos deste programa.
    ///
    /// Teto subido 200 → 500 na v1.0.143 (2026-12-26, pedido do usuário "o 120 esta pequeno ainda,
    /// precisamos arrumar uma solução" — numa tela 1920x1080 normal, 120pt ainda fica pequeno demais
    /// pra ler de longe/num teleprompter físico; o teto antigo de 200 não era o problema em si — o
    /// usuário só nunca tinha testado um valor maior porque 120 já parecia "grande" sem ter como
    /// comparar — mas corrigir só a explicação não resolve: subir bem o teto dá espaço de sobra pra
    /// ele achar o tamanho real que funciona pro olho/distância dele, sem precisar pedir de novo a
    /// cada tentativa). Nenhum outro código depende deste número ser pequeno — a rolagem
    /// (TextBox.ScrollToVerticalOffset/GetRectFromCharacterIndex) e a faixa de destaque
    /// (TeleprompterOutputWindow.RecomputeHighlightClip, Sprint realce-linha) são só aritmética
    /// proporcional ao FontSize atual, continuam corretas em qualquer tamanho.
    /// </summary>
    public double FontSizePt
    {
        get => _fontSizePt;
        set => SetProperty(ref _fontSizePt, Math.Clamp(value, 12, 500));
    }

    /// <summary>
    /// Ampliação (%, zoom estilo Word/Excel) — ver comentário completo em
    /// <see cref="TeleprompterSettingsSnapshot.ZoomPercent"/>. Clamp defensivo 50-400: abaixo de 50%
    /// o texto ficaria pequeno demais pra fazer sentido como "zoom" (o operador usaria
    /// <see cref="FontSizePt"/> pra isso), acima de 400% o texto já sairia muito da tela mesmo num
    /// tamanho de fonte pequeno — mesmo cuidado de <see cref="FontSizePt"/>: o setter clampa a CADA
    /// mudança de valor, então o binding do campo (ver <c>TeleprompterSettingsPanel.xaml</c>) precisa
    /// ser <c>UpdateSourceTrigger=LostFocus</c>, nunca <c>PropertyChanged</c> (mesmo bug já corrigido
    /// pro campo de fonte na v1.0.142 — ver comentário lá).
    /// </summary>
    public double ZoomPercent
    {
        get => _zoomPercent;
        set => SetProperty(ref _zoomPercent, Math.Clamp(value, 50, 400));
    }

    /// <summary>"Realçar a linha atual" — ver comentário completo em <see cref="TeleprompterSettingsSnapshot.HighlightCurrentLine"/>.</summary>
    public bool HighlightCurrentLine
    {
        get => _highlightCurrentLine;
        set => SetProperty(ref _highlightCurrentLine, value);
    }

    /// <summary>
    /// Sprint Teleprompter-NDI (2026-11-17) — liga/desliga a saída NDI do Teleprompter,
    /// independente da <see cref="SelectedScreenDeviceName"/> (ver comentário completo em
    /// <see cref="TeleprompterSettingsSnapshot.NdiEnabled"/>). Pensado pra quem não tem mais saída
    /// de monitor livre na placa de vídeo.
    /// </summary>
    public bool NdiEnabled
    {
        get => _ndiEnabled;
        set => SetProperty(ref _ndiEnabled, value);
    }

    /// <summary>Nome do canal NDI — vazio usa o padrão "Teleprompter" (ver <see cref="TeleprompterSettingsSnapshot.NdiChannelName"/>).</summary>
    public string NdiChannelName
    {
        get => _ndiChannelName;
        set => SetProperty(ref _ndiChannelName, value);
    }

    /// <summary>Escreve os valores editados de volta no snapshot real — chamado só quando o Salvar global do SettingsWindow é clicado, mesmo padrão de <see cref="BackgroundArtSettingsViewModel.ApplyTo"/>.</summary>
    public void ApplyTo(AppSettingsSnapshot snapshot)
    {
        var teleprompter = snapshot.Teleprompter;
        teleprompter.ScreenOutputDeviceName = SelectedScreenDeviceName;
        teleprompter.MirrorMode = MirrorMode;
        teleprompter.AudioInputDeviceId = SelectedAudioInputDeviceId;
        teleprompter.VoiceTrackingEnabled = VoiceTrackingEnabled;
        teleprompter.SourceDeckSetting = SourceDeckSetting;
        teleprompter.FontSizePt = FontSizePt;
        teleprompter.ZoomPercent = ZoomPercent;
        teleprompter.HighlightCurrentLine = HighlightCurrentLine;
        teleprompter.NdiEnabled = NdiEnabled;
        teleprompter.NdiChannelName = string.IsNullOrWhiteSpace(NdiChannelName) ? null : NdiChannelName.Trim();
    }

    /// <summary>
    /// Sprint Telas-Central-Unica (2026-12-09): <see cref="_screenLayout"/>.Entries mudou (operador
    /// clicou em "Puxar configuração do Windows" em algum Deck, instância compartilhada) — remonta
    /// <see cref="ScreenOptions"/> na hora. Mesmo papel de <c>DeckSettingsViewModel.OnScreenLayoutEntriesChanged</c>.
    /// </summary>
    private void OnScreenLayoutEntriesChanged(object? sender, NotifyCollectionChangedEventArgs e) => RebuildScreenOptions();

    /// <summary>
    /// Sprint Telas-ID-Estável (2026-12-09): <c>Value</c> passou a ser <see cref="MonitorResolver.GetStableId"/>
    /// (não mais <c>Screen.DeviceName</c> cru) — mesma causa raiz/correção de
    /// <c>DeckSettingsViewModel.BuildAvailableScreens</c>: o usuário relatou que o Teleprompter "não
    /// encontra" o monitor configurado depois de desligar/religar uma TV, porque o <c>\\.\DISPLAYn</c>
    /// salvo deixava de bater com o monitor físico certo. O rótulo "Tela N" também passou a usar o
    /// número que o PRÓPRIO Windows atribui (<see cref="MonitorResolver.TryGetWindowsDisplayNumber"/>),
    /// não mais o índice de detecção.
    ///
    /// Sprint Telas-Central-Unica (2026-12-09): a lista de monitores em si (quais existem, rótulo,
    /// conectado ou não) deixou de vir de uma consulta própria a <c>Screen.AllScreens</c> — agora vem
    /// de <see cref="ScreenLayoutSettingsViewModel.ResolveCurrentEntries"/>, a MESMA fonte que
    /// <c>DeckSettingsViewModel.BuildAvailableScreens</c> usa (honra o layout fixo compartilhado quando
    /// existe um, igual aos Decks). Preserva <see cref="SelectedScreenDeviceName"/> atual como linha
    /// "não detectada agora" se ele não estiver entre as detectadas — mesmo princípio de "falha
    /// honesta" de sempre, agora reaplicado a cada remontagem (não só na construção).
    /// </summary>
    private void RebuildScreenOptions()
    {
        var resolved = _screenLayout.ResolveCurrentEntries();
        var detectedNames = new HashSet<string>(resolved.Select(e => e.StableId));

        ScreenOptions.Clear();
        ScreenOptions.Add(new ComboOption<string?> { Value = null, Label = "Nenhuma (sem janela de Teleprompter)" });
        foreach (var entry in resolved)
        {
            ScreenOptions.Add(new ComboOption<string?> { Value = entry.StableId, Label = entry.Label });
        }

        var selected = SelectedScreenDeviceName;
        if (!string.IsNullOrEmpty(selected) && !detectedNames.Contains(selected))
        {
            ScreenOptions.Add(new ComboOption<string?> { Value = selected, Label = $"{selected} (não detectada agora)" });
        }
    }

    private static List<ComboOption<string?>> BuildAudioInputOptions()
    {
        var options = new List<ComboOption<string?>>
        {
            new() { Value = null, Label = "Padrão do sistema" }
        };

        options.AddRange(AudioEngine.EnumerateInputDevices().Select(device => new ComboOption<string?> { Value = device.DeviceId, Label = device.Description }));

        return options;
    }
}
