using System.Windows.Input;
using System.Windows.Threading;
using CartucheiraVideo.Configuration;
using CartucheiraVideo.Presentation.Mvvm;

namespace CartucheiraVideo.Presentation.ViewModels;

/// <summary>
/// ViewModel do <see cref="Views.SettingsWindow"/> — Sprint Config Geral, parte 1 (2026-08-09).
/// Janela não-modal (decisão do usuário: "o menu config abre em outra aba e nao fecha o software"),
/// então diferente do antigo diálogo por Deck (DialogResult=true/false), aqui Salvar aplica E
/// persiste em disco imediatamente, sem fechar a janela — o operador pode continuar ajustando e
/// salvar de novo quantas vezes quiser. Fechar (código-behind da janela) só descarta o que não foi
/// salvo ainda, sem desfazer o que já tiver sido salvo antes.
///
/// Sprint Cartucheira (2026-08-09, parte 2 do item 2 do roteiro): terceira seção na sidebar —
/// Cartucheira (<see cref="CartridgeSettingsViewModel"/>) — ao lado de Deck 1/Deck 2. A navegação
/// de "aba única selecionada" passou de um bool só (IsDeck1Selected/!IsDeck1Selected=IsDeck2Selected)
/// pra um enum interno de 3 valores, já que agora há 3 seções mutuamente exclusivas.
///
/// Sprint Livewire-2 (2026-09-13): quarta seção — "Saídas Livewire"
/// (<see cref="LivewireOutputsSettingsViewModel"/>), enum de <see cref="Section"/> vai pra 4
/// valores. <see cref="LivewireOutputsSettingsViewModel.Outputs"/> é passada por referência pro
/// construtor de <see cref="CartridgeSettingsViewModel"/> — as duas seções compartilham a MESMA
/// lista em memória, então criar/remover uma Saída Livewire aqui já aparece no seletor de
/// dispositivo de Vinhetas/Trilhas sem fechar/reabrir a janela.
///
/// Sprint NDI-Placa-de-Rede (2026-09-13): quinta seção — "Rede NDI"
/// (<see cref="NdiNetworkSettingsViewModel"/>), enum de <see cref="Section"/> vai pra 5 valores. Sem
/// nenhuma lista compartilhada com outra seção (diferente da Livewire acima) — o valor só é lido de
/// volta em <c>MainViewModel.ReapplyNdiNetworkAdapter</c> quando a janela de Configurações fecha.
///
/// Sprint Arte-de-Fundo (2026-11-10): sexta seção — "Arte de Fundo"
/// (<see cref="BackgroundArtSettingsViewModel"/>), enum de <see cref="Section"/> vai pra 6 valores.
/// Mesmo padrão simples de <see cref="NdiNetworkSettings"/> (só o snapshot, sem lista compartilhada
/// com outra seção) — quem decide SE um Deck usa a arte ativa aqui cadastrada é o próprio
/// <see cref="DeckSettingsViewModel.UseBackgroundArt"/> (aba Resolume de cada Deck).
/// </summary>
public sealed class SettingsViewModel : ViewModelBase
{
    private enum Section
    {
        Deck1,
        Deck2,
        Videos,
        Cartridges,
        LivewireOutputs,
        NdiNetwork,
        BackgroundArt,
        Playlist,
        Teleprompter,
        Gc
    }

    private readonly DeckViewModel _deckA;
    private readonly DeckViewModel _deckB;
    private readonly DeckViewModel _videosChannel;
    private readonly SettingsStore _settingsStore;
    private readonly AppSettingsSnapshot _currentSnapshot;
    private readonly Action<string> _onStatus;
    private readonly TeleprompterViewModel _teleprompter;
    private readonly GcViewModel _gc;

    private Section _selectedSection = Section.Deck1;

    public SettingsViewModel(
        DeckViewModel deckA,
        DeckViewModel deckB,
        DeckViewModel videosChannel,
        SettingsStore settingsStore,
        AppSettingsSnapshot currentSnapshot,
        Action<string> onStatus,
        TeleprompterViewModel teleprompter,
        GcViewModel gc)
    {
        _deckA = deckA ?? throw new ArgumentNullException(nameof(deckA));
        _deckB = deckB ?? throw new ArgumentNullException(nameof(deckB));
        _videosChannel = videosChannel ?? throw new ArgumentNullException(nameof(videosChannel));
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        _currentSnapshot = currentSnapshot ?? throw new ArgumentNullException(nameof(currentSnapshot));
        _onStatus = onStatus ?? throw new ArgumentNullException(nameof(onStatus));
        _teleprompter = teleprompter ?? throw new ArgumentNullException(nameof(teleprompter));
        _gc = gc ?? throw new ArgumentNullException(nameof(gc));

        // Correção de bug real em teste (2026-08-13): a porta UDP única tentava alcançar esta
        // ViewModel via RelativeSource AncestorType=Window a partir das telas de Cartucheira/Deck —
        // não resolvia em tempo de execução (campo ficava vazio, edição não ia pra lugar nenhum,
        // TODO disparo externo parava de funcionar). Corrigido injetando a MESMA instância de
        // UdpPortSettingsViewModel nos três painéis (Cartucheira, Deck 1, Deck 2) — cada um expõe
        // um Binding local de dois níveis, sem sair do próprio DataContext.
        SharedUdpPort = new UdpPortSettingsViewModel(currentSnapshot.UdpTriggerPort);

        // Sprint Livewire-2 (2026-09-13)/Livewire-4 (2026-09-14): LivewireOutputsSettings.Outputs é
        // passada por referência tanto pra CartridgeSettingsViewModel quanto (desde a Livewire-4) pros
        // dois DeckSettingsViewModel abaixo — criar/remover uma Saída na aba nova já atualiza a lista
        // de dispositivos de Vinhetas/Trilhas/Deck 1/Deck 2 na hora, sem fechar/reabrir Configurações
        // (ver comentário completo em CartridgeSettingsViewModel.RebuildAudioDevices/
        // DeckSettingsViewModel.RebuildAudioDevices). Precisa ser criada ANTES dos dois
        // DeckSettingsViewModel agora, diferente da ordem original desta sprint anterior.
        LivewireOutputsSettings = new LivewireOutputsSettingsViewModel(currentSnapshot);

        // Sprint Telas-Layout-Fixo (2026-12-09): mesmo padrão de LivewireOutputsSettings.Outputs
        // acima — criada ANTES dos dois DeckSettingsViewModel, injetada por referência nos dois
        // (layout fixo de monitores compartilhado, ver ScreenLayoutSettingsViewModel).
        ScreenLayoutSettings = new ScreenLayoutSettingsViewModel(currentSnapshot);

        Deck1Settings = new DeckSettingsViewModel(deckA, currentSnapshot.DeckA, SharedUdpPort, LivewireOutputsSettings.Outputs, ScreenLayoutSettings);
        Deck2Settings = new DeckSettingsViewModel(deckB, currentSnapshot.DeckB, SharedUdpPort, LivewireOutputsSettings.Outputs, ScreenLayoutSettings);

        // Sprint Vídeos-Botoneira (2026-12-19): terceira aba estilo Deck, "igual o deck" nas palavras
        // do usuário — reaproveita a MESMA DeckSettingsViewModel/DeckSettingsPanel.xaml de Deck 1/
        // Deck 2 (zero XAML novo, ver comentário de classe em VideoBankViewModel), só com o terceiro
        // DeckViewModel (VideosChannel) e o terceiro DeckSettingsSnapshot (DeckVideos) no lugar.
        VideosSettings = new DeckSettingsViewModel(videosChannel, currentSnapshot.DeckVideos, SharedUdpPort, LivewireOutputsSettings.Outputs, ScreenLayoutSettings);

        CartridgeSettings = new CartridgeSettingsViewModel(currentSnapshot.Cartridges, SharedUdpPort, LivewireOutputsSettings.Outputs);

        // Sprint NDI-Placa-de-Rede (2026-09-13): sem lista compartilhada com nenhuma outra seção —
        // só o snapshot, mesmo padrão simples de CartridgeSettings/Deck1Settings/Deck2Settings.
        NdiNetworkSettings = new NdiNetworkSettingsViewModel(currentSnapshot);

        // Sprint Arte-de-Fundo (2026-11-10): mesmo padrão simples de NdiNetworkSettings acima — só
        // precisa do snapshot inteiro (Presets + ActiveBackgroundArtId moram na raiz dele, não
        // dentro de um Deck específico).
        BackgroundArtSettings = new BackgroundArtSettingsViewModel(currentSnapshot);

        // Sprint Playlist-Dashboard (2026-11-14): mesmo padrão simples de NdiNetworkSettings/
        // BackgroundArtSettings acima — só o snapshot, sem lista compartilhada com outra seção.
        PlaylistSettings = new PlaylistSettingsViewModel(currentSnapshot);

        // Sprint Teleprompter (2026-11-16): mesmo padrão simples de PlaylistSettings acima.
        // Sprint Telas-Central-Unica (2026-12-09): agora também recebe ScreenLayoutSettings (MESMA
        // instância dos dois Decks) — ver comentário de classe em TeleprompterSettingsViewModel.
        TeleprompterSettings = new TeleprompterSettingsViewModel(currentSnapshot, ScreenLayoutSettings);

        // Sprint GC (2026-11-17): mesmo padrão simples de TeleprompterSettings acima.
        GcSettings = new GcSettingsViewModel(currentSnapshot);

        SelectDeck1Command = new RelayCommand(_ => SelectedSection = Section.Deck1);
        SelectDeck2Command = new RelayCommand(_ => SelectedSection = Section.Deck2);
        SelectVideosCommand = new RelayCommand(_ => SelectedSection = Section.Videos);
        SelectCartridgesCommand = new RelayCommand(_ => SelectedSection = Section.Cartridges);
        SelectLivewireOutputsCommand = new RelayCommand(_ => SelectedSection = Section.LivewireOutputs);
        SelectNdiNetworkCommand = new RelayCommand(_ => SelectedSection = Section.NdiNetwork);
        SelectBackgroundArtCommand = new RelayCommand(_ => SelectedSection = Section.BackgroundArt);
        SelectPlaylistCommand = new RelayCommand(_ => SelectedSection = Section.Playlist);
        SelectTeleprompterCommand = new RelayCommand(_ => SelectedSection = Section.Teleprompter);
        SelectGcCommand = new RelayCommand(_ => SelectedSection = Section.Gc);

        SaveCommand = new RelayCommand(_ => Save());
    }

    /// <summary>Porta UDP única (Cartucheira + Deck) — ver comentário no construtor e em <see cref="UdpPortSettingsViewModel"/>.</summary>
    public UdpPortSettingsViewModel SharedUdpPort { get; }

    /// <summary>Configurações do Deck 1 (aba Geral/vMix/Resolume/Automação, arquitetura §10) — instância reaproveitada tal e qual da sprint anterior.</summary>
    public DeckSettingsViewModel Deck1Settings { get; }

    /// <summary>Configurações do Deck 2 — ver <see cref="Deck1Settings"/>.</summary>
    public DeckSettingsViewModel Deck2Settings { get; }

    /// <summary>Sprint Vídeos-Botoneira (2026-12-19): configurações do canal de saída do painel "Vídeos" ("Deck 3" conceitual) — mesmo painel completo de Deck 1/Deck 2, ver <see cref="Deck1Settings"/>.</summary>
    public DeckSettingsViewModel VideosSettings { get; }

    /// <summary>Configurações da Cartucheira (Vinhetas/Trilhas) — dispositivo de áudio, pasta de origem, comando externo (Sprint Cartucheira).</summary>
    public CartridgeSettingsViewModel CartridgeSettings { get; }

    /// <summary>Sprint Livewire-2 (2026-09-13): gerenciador das "Saídas Livewire" (nome + canal) e da placa de rede usada pra transmiti-las.</summary>
    public LivewireOutputsSettingsViewModel LivewireOutputsSettings { get; }

    /// <summary>Sprint Telas-Layout-Fixo (2026-12-09): layout fixo de monitores compartilhado pelos dois Decks — ver <see cref="ScreenLayoutSettingsViewModel"/>.</summary>
    public ScreenLayoutSettingsViewModel ScreenLayoutSettings { get; }

    /// <summary>Sprint NDI-Placa-de-Rede (2026-09-13): placa de rede à qual o NDI desta máquina fica restrito.</summary>
    public NdiNetworkSettingsViewModel NdiNetworkSettings { get; }

    /// <summary>Sprint Arte-de-Fundo (2026-11-10): artes de espera cadastradas + qual está ativa agora.</summary>
    public BackgroundArtSettingsViewModel BackgroundArtSettings { get; }

    /// <summary>Sprint Playlist-Dashboard (2026-11-14): pasta raiz + porta da dashboard web pra produtores.</summary>
    public PlaylistSettingsViewModel PlaylistSettings { get; }

    /// <summary>Sprint Teleprompter (2026-11-16): tela de saída, espelhamento, microfone, Deck fonte e acompanhamento automático por voz.</summary>
    public TeleprompterSettingsViewModel TeleprompterSettings { get; }

    /// <summary>Sprint GC (2026-11-17): conexão vMix (Host/Porta/Título/Canal de Overlay), Deck fonte e o mockup configurável do monitoramento remoto.</summary>
    public GcSettingsViewModel GcSettings { get; }

    private Section SelectedSection
    {
        get => _selectedSection;
        set
        {
            if (SetProperty(ref _selectedSection, value))
            {
                OnPropertyChanged(nameof(IsDeck1Selected));
                OnPropertyChanged(nameof(IsDeck2Selected));
                OnPropertyChanged(nameof(IsVideosSelected));
                OnPropertyChanged(nameof(IsCartridgesSelected));
                OnPropertyChanged(nameof(IsLivewireOutputsSelected));
                OnPropertyChanged(nameof(IsNdiNetworkSelected));
                OnPropertyChanged(nameof(IsBackgroundArtSelected));
                OnPropertyChanged(nameof(IsPlaylistSelected));
                OnPropertyChanged(nameof(IsTeleprompterSelected));
                OnPropertyChanged(nameof(IsGcSelected));
            }
        }
    }

    public bool IsDeck1Selected => SelectedSection == Section.Deck1;

    public bool IsDeck2Selected => SelectedSection == Section.Deck2;

    public bool IsVideosSelected => SelectedSection == Section.Videos;

    public bool IsCartridgesSelected => SelectedSection == Section.Cartridges;

    public bool IsLivewireOutputsSelected => SelectedSection == Section.LivewireOutputs;

    public bool IsNdiNetworkSelected => SelectedSection == Section.NdiNetwork;

    public bool IsBackgroundArtSelected => SelectedSection == Section.BackgroundArt;

    public bool IsPlaylistSelected => SelectedSection == Section.Playlist;

    public bool IsTeleprompterSelected => SelectedSection == Section.Teleprompter;

    public bool IsGcSelected => SelectedSection == Section.Gc;

    public ICommand SelectDeck1Command { get; }

    public ICommand SelectDeck2Command { get; }

    public ICommand SelectVideosCommand { get; }

    public ICommand SelectCartridgesCommand { get; }

    public ICommand SelectLivewireOutputsCommand { get; }

    public ICommand SelectNdiNetworkCommand { get; }

    public ICommand SelectBackgroundArtCommand { get; }

    public ICommand SelectPlaylistCommand { get; }

    public ICommand SelectTeleprompterCommand { get; }

    public ICommand SelectGcCommand { get; }

    /// <summary>Aplica os dois painéis de Deck e a Cartucheira nos objetos reais, grava o snapshot inteiro no disco e avisa o operador — sem fechar a janela.</summary>
    public ICommand SaveCommand { get; }

    private void Save()
    {
        Deck1Settings.ApplyTo(_deckA);
        Deck2Settings.ApplyTo(_deckB);
        VideosSettings.ApplyTo(_videosChannel);

        _currentSnapshot.DeckA = SettingsMapper.ToSnapshot(Deck1Settings);
        _currentSnapshot.DeckB = SettingsMapper.ToSnapshot(Deck2Settings);
        _currentSnapshot.DeckVideos = SettingsMapper.ToSnapshot(VideosSettings);
        CartridgeSettings.ApplyTo(_currentSnapshot.Cartridges);
        LivewireOutputsSettings.ApplyTo(_currentSnapshot);
        ScreenLayoutSettings.ApplyTo(_currentSnapshot);
        NdiNetworkSettings.ApplyTo(_currentSnapshot);
        BackgroundArtSettings.ApplyTo(_currentSnapshot);
        PlaylistSettings.ApplyTo(_currentSnapshot);
        TeleprompterSettings.ApplyTo(_currentSnapshot);
        GcSettings.ApplyTo(_currentSnapshot);
        _currentSnapshot.UdpTriggerPort = SharedUdpPort.Port;

        // Sprint Arte-de-Fundo (2026-11-10): a lista de artes/qual está ativa (linha acima) e o
        // toggle "usar arte de fundo" de cada Deck (dentro de Deck1Settings.ApplyTo/Deck2Settings.ApplyTo,
        // já chamados no topo deste método) podem ter mudado — nenhum dos dois passa por
        // DeckViewModel.State, então o gatilho normal nunca dispara sozinho aqui. RefreshBackgroundArt()
        // força os dois Decks a reavaliar agora, sem esperar o próximo Play/Stop.
        // Sprint Telas-Saida-Direta (2026-11-10): RefreshScreenOutputs() ANTES de RefreshBackgroundArt()
        // de propósito — ver comentário completo no mesmo par de chamadas em
        // MainViewModel (construtor): a decisão de mandar a arte de fundo agora também considera se
        // há alguma tela aberta, então as janelas precisam já existir/ter sido fechadas antes dessa
        // avaliação.
        _deckA.RefreshScreenOutputs();
        _deckB.RefreshScreenOutputs();
        _videosChannel.RefreshScreenOutputs();

        _deckA.RefreshBackgroundArt();
        _deckB.RefreshBackgroundArt();
        _videosChannel.RefreshBackgroundArt();

        // Sprint Teleprompter (2026-11-16): mesmo papel de RefreshScreenOutputs/RefreshBackgroundArt
        // acima — abre/fecha/reposiciona a janela de saída e aplica tela/espelho/microfone/voz
        // novos, sem esperar o próximo Lauda carregada ou reinício do programa.
        _teleprompter.ApplySettings(_currentSnapshot.Teleprompter);

        // Sprint GC (2026-11-17): mesmo papel acima, mas sem nenhuma janela/dispositivo pra
        // reabrir — só aplica a configuração nova (Host/Porta/Título/Canal/Deck fonte) na hora.
        _gc.ApplySettings(_currentSnapshot.Gc);

        var saved = _settingsStore.Save(_currentSnapshot);
        _onStatus(saved
            ? "Configurações salvas."
            : "Não foi possível salvar as configurações em disco (verifique permissão/espaço) — os valores continuam aplicados nesta sessão.");
        ShowSaveFeedback(saved);
    }

    /// <summary>
    /// Fix v1.0.81 (2026-11-15): até esta versão, clicar Salvar não dava NENHUM sinal visível na
    /// própria janela de Configurações — só a aba Logs (uma janela separada, o operador precisa abrir
    /// por conta própria) recebia a confirmação/erro. Usuário reportou em teste real ("cliquei em
    /// salvar, isso precisa ser corrigido, pois não dá msg e nem sinal nenhum") depois de configurar
    /// a Playlist e não ter certeza se o Salvar tinha realmente feito efeito. O próprio botão Salvar
    /// agora muda de texto/cor por alguns segundos ("Salvo ✓" verde, ou "Erro ao salvar" vermelho se
    /// `_settingsStore.Save` falhar) e volta sozinho ao normal — sem precisar abrir mais nada.
    /// </summary>
    private void ShowSaveFeedback(bool succeeded)
    {
        SaveButtonLabel = succeeded ? "Salvo ✓" : "Erro ao salvar";
        SaveFeedbackState = succeeded ? "Success" : "Error";

        _saveFeedbackTimer?.Stop();
        _saveFeedbackTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        _saveFeedbackTimer.Tick += (_, _) =>
        {
            _saveFeedbackTimer!.Stop();
            SaveButtonLabel = "Salvar";
            SaveFeedbackState = "Idle";
        };
        _saveFeedbackTimer.Start();
    }

    private string _saveButtonLabel = "Salvar";

    /// <summary>Texto do botão Salvar — "Salvar" em repouso, "Salvo ✓"/"Erro ao salvar" por ~2,5s depois de um clique, ver <see cref="ShowSaveFeedback"/>.</summary>
    public string SaveButtonLabel
    {
        get => _saveButtonLabel;
        private set => SetProperty(ref _saveButtonLabel, value);
    }

    private string _saveFeedbackState = "Idle";

    /// <summary>"Idle"/"Success"/"Error" — liga o `DataTrigger` de cor do botão Salvar no XAML, ver <see cref="ShowSaveFeedback"/>.</summary>
    public string SaveFeedbackState
    {
        get => _saveFeedbackState;
        private set => SetProperty(ref _saveFeedbackState, value);
    }

    private DispatcherTimer? _saveFeedbackTimer;
}
