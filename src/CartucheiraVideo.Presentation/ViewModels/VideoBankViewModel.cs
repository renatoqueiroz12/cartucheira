using System;
using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using CartucheiraVideo.Core;
using CartucheiraVideo.Infrastructure.Cartucheira;
using CartucheiraVideo.Ndi;
using CartucheiraVideo.Presentation.Mvvm;
using CartucheiraVideo.Presentation.Views;
using MediaPlayer = LibVLCSharp.Shared.MediaPlayer;

namespace CartucheiraVideo.Presentation.ViewModels;

/// <summary>
/// Sprint Vídeos-Botoneira (2026-12-19): banco de botões da botoneira "Vídeos" — terceira
/// botoneira da Cartucheira (depois de Vinhetas/Trilhas), pedida depois da dashboard web ("cadastro
/// pela dashboard", v1.0.121) já estar pronta e o usuário perguntar diretamente "vc nao fez a
/// botoneira de video ?". Decisão confirmada por pergunta direta ao usuário antes desta sprint:
/// "Sim, saída própria e independente" (não compartilha motor/saída com Deck 1/Deck 2) e "Um canal
/// só, igual Vinhetas/Trilhas hoje" (não é possível tocar dois vídeos simultâneos deste banco).
///
/// Mesmo PAPEL de <see cref="AudioBankViewModel"/> (lista de Programas → abre um Programa → grade
/// de Cartuchos, Renomear/Recarregar/Voltar, cartucho tocando agora com progresso/cronômetro), mas
/// DELIBERADAMENTE mais enxuto — esta classe NÃO reaproveita <see cref="AudioBankViewModel"/> por
/// herança nem composição porque aquela classe carrega bastante coisa específica de ÁUDIO (motor
/// <see cref="Engine.AudioEngine"/> próprio, Saída Livewire, crossfade, fila de seleção numerada pra
/// comando externo, fallback de programas de exemplo do mockup, scan de pasta crua legado,
/// override de cor/loop por Ctrl+clique) que não foi pedida nem faz sentido pro Vídeos nesta
/// sprint. Em vez de um motor de áudio próprio, cada instância recebe de fora (injetado pelo
/// MainViewModel) o <see cref="DeckViewModel"/> que faz o papel de motor de saída deste banco — um
/// "Deck 3" conceitual (<see cref="MainViewModel.VideosChannel"/>), 100% a mesma classe testada em
/// produção que já roda Deck 1/Deck 2 (zero código novo de NDI/vMix/Tela — a decisão de engenharia
/// desta sprint foi reduzir ao máximo o código novo "de risco", já que este projeto tem histórico
/// real de vários crashes justamente em código nativo/interop de vídeo). Este banco só chama os
/// COMANDOS PÚBLICOS do Deck (<see cref="DeckViewModel.Load"/>,
/// <see cref="DeckViewModel.PlayCommand"/>/<see cref="DeckViewModel.StopCommand"/>), exatamente como
/// um botão WPF ligado a esse Deck faria (checando <c>CanExecute</c> antes de <c>Execute</c>) — a UI
/// de transporte do Deck (Preview/Pause/Seek/Loop) nunca é exposta nem usada por este banco.
///
/// A pasta raiz deste banco é SEMPRE gerenciada pela dashboard web (cadastro da v1.0.121,
/// "VideosRootFolder"/"VideosFolderPath") — diferente de Vinhetas/Trilhas (que nasceram antes da
/// dashboard existir e por isso ainda suportam pasta crua/mockup de exemplo), o Vídeos é banco NOVO
/// e nunca precisou de nenhum dos dois: pasta raiz sem índice da dashboard (<c>programs.json</c>)
/// fica honestamente sem programa nenhum (<see cref="HasPrograms"/> falso), nunca inventa um
/// programa de exemplo.
///
/// Revisão "abas dentro de cada card" (2026-12-19, pedido do usuário depois de ver a v1.0.122 rodando
/// com uma faixa própria: "monte um mookup... na aba vinhetas e trilhas coloque no lado de cada um
/// aba de video"): em vez de UMA instância compartilhada, o <see cref="MainViewModel"/> agora cria
/// DUAS (<c>VideosBankVinhetas</c>/<c>VideosBankTrilhas</c>, confirmado por AskUserQuestion: "Bancos
/// independentes por card") — cada uma com sua PRÓPRIA pasta raiz/cadastro (independente, não é o
/// mesmo banco por duas portas), mas as DUAS recebem o MESMO <see cref="_outputChannel"/> ("um canal
/// só" não mudou — só o cadastro/conteúdo virou independente por card). Ver <see cref="SiblingBank"/>
/// pra como as duas instâncias se mantêm sincronizadas ao disputar o mesmo canal.
/// </summary>
public sealed class VideoBankViewModel : ViewModelBase, IDisposable
{
    private readonly Action<string> _onStatus;
    private readonly DeckViewModel _outputChannel;

    /// <summary>
    /// Correção pós-entrega (v1.0.134, 2026-12-22, pedido explícito do usuário — "o Resolume
    /// funciona perfeito... aqui fica bugando, demora um tempo"): antes deste ponto, este banco
    /// mantinha só UM <c>NdiReceiver</c> por vez (<c>_ndiReceiver</c>), criado sob demanda na hora do
    /// clique em <see cref="PlayNdiPad"/> — a conexão por nome na rede acontecia DEPOIS do clique,
    /// explicando o atraso de alguns segundos relatado. Agora cada cartucho de fonte NDI do programa
    /// aberto ganha seu próprio receptor PRÉ-CONECTADO (ver <see cref="PreconnectNdiPads"/>), mantido
    /// vivo em segundo plano mesmo enquanto o cartucho não está no ar — ao clicar, a conexão já
    /// existe, só falta ligar o canal de saída (<see cref="PlayNdiPad"/>). Troca de recurso aceita
    /// deliberadamente (mais uma conexão de rede NDI aberta por cartucho cadastrado no programa,
    /// mesmo fora do ar) em troca de troca instantânea entre fontes — mesma arquitetura que o
    /// Resolume aparenta usar (nunca confirmada contra documentação oficial, mas consistente com como
    /// switchers NDI normalmente operam). <see cref="ConcurrentDictionary{TKey,TValue}"/> porque a
    /// pré-conexão roda em paralelo (uma <see cref="Task.Run(Action)"/> por fonte, nunca bloqueando a
    /// UI thread), podendo inserir/remover concorrentemente com um clique manual na rede de segurança
    /// de <see cref="EnsureNdiReceiverConnected"/>.
    /// </summary>
    private readonly ConcurrentDictionary<VtButtonViewModel, NdiReceiver> _preconnectedNdiReceivers = new();

    private string _name;
    private string? _rootFolderPath;
    private string? _currentProgramPath;
    private string? _currentProgramId;
    private string _currentProgramName = string.Empty;
    private VtButtonViewModel? _nowPlaying;
    private bool _isInsideProgram;
    private bool _hasButtons;
    private bool _hasPrograms;

    /// <summary>
    /// Sprint Vídeos-Botoneira, revisão "abas dentro de cada card" (2026-12-19, confirmado por
    /// AskUserQuestion: "Bancos independentes por card" — cada card ganha seu PRÓPRIO cadastro de
    /// Vídeo, mas o canal de SAÍDA continua único, "um canal só" como antes). Como as duas instâncias
    /// (aba "Vídeo" de Vinhetas e aba "Vídeo" de Trilhas) compartilham o MESMO
    /// <see cref="_outputChannel"/>, um Play nesta instância rouba o canal de qualquer cartucho que
    /// estivesse tocando na instância IRMÃ — sem isto, o botão daquele cartucho na outra aba ficaria
    /// "preso" mostrando tocando (IsPlaying=true) mesmo depois do canal real já ter trocado de
    /// arquivo. Setado de fora (<see cref="MainViewModel"/>) depois que as duas instâncias já
    /// existem — não dá pra injetar no construtor porque cada uma precisa da outra já pronta.
    /// </summary>
    public VideoBankViewModel? SiblingBank { get; set; }

    public VideoBankViewModel(string name, DeckViewModel outputChannel, Action<string> onStatus)
    {
        _name = name;
        _outputChannel = outputChannel ?? throw new ArgumentNullException(nameof(outputChannel));
        _onStatus = onStatus ?? throw new ArgumentNullException(nameof(onStatus));

        Programs.CollectionChanged += (_, _) => OnPropertyChanged(nameof(CountLabel));
        Buttons.CollectionChanged += (_, _) => OnPropertyChanged(nameof(CountLabel));

        // Sprint Vídeos-Motor-Dedicado (2026-12-20): repassa os ticks de posição do motor
        // compartilhado (Progress/CurrentTime/RemainingTime/DurationDisplay, já formatados e
        // atualizados sozinhos pelo próprio DeckViewModel a cada quadro — ver
        // DeckViewModel.OnEnginePositionChanged) pras propriedades equivalentes DESTE banco, única
        // API pública consumida (mesma filosofia documentada na classe: só comandos/propriedades
        // públicas do Deck, nunca o _engine por trás). Como os dois bancos (Vinhetas/Trilhas)
        // compartilham o MESMO _outputChannel, o Progress/DurationDisplay abaixo (ver getters) só
        // refletem valor de verdade enquanto HasNowPlaying for verdadeiro NESTE banco especificamente
        // — o outro banco, nesse instante, já teve seu NowPlaying limpo via SiblingBank.
        _outputChannel.PropertyChanged += OnOutputChannelPropertyChanged;

        RenameCommand = new RelayCommand(_ => Rename());
        ReloadCommand = new RelayCommand(_ => Reload());
        BackCommand = new RelayCommand(_ => Back());
    }

    private void OnOutputChannelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Sprint Vídeos-Motor-Dedicado (2026-12-20): só interessa reagir enquanto ESTE banco é quem
        // tem algo tocando no canal compartilhado — quando não é (HasNowPlaying falso aqui), os
        // getters abaixo já devolvem o valor "parado" fixo (0/"00:00") independente do que o motor
        // estiver reportando pro OUTRO banco. Notificar sempre (em vez de só quando HasNowPlaying for
        // verdadeiro) é barato — só mais um OnPropertyChanged — e evita qualquer condição de corrida
        // sutil entre a troca de NowPlaying e o primeiro tick seguinte.
        switch (e.PropertyName)
        {
            case nameof(DeckViewModel.Progress):
                OnPropertyChanged(nameof(Progress));
                break;
            case nameof(DeckViewModel.CurrentTime):
            case nameof(DeckViewModel.RemainingTime):
            case nameof(DeckViewModel.DurationDisplay):
                OnPropertyChanged(nameof(DurationDisplay));
                break;
        }
    }

    public string Name
    {
        get => _name;
        set
        {
            if (SetProperty(ref _name, value))
            {
                OnPropertyChanged(nameof(HeaderTitle));
            }
        }
    }

    /// <summary>Programas (subpastas diretas da raiz) deste banco — visível quando <see cref="IsInsideProgram"/> é falso.</summary>
    public ObservableCollection<CartucheiraProgramViewModel> Programs { get; } = new();

    /// <summary>Cartuchos de vídeo do programa aberto — visível quando <see cref="IsInsideProgram"/> é verdadeiro.</summary>
    public ObservableCollection<VtButtonViewModel> Buttons { get; } = new();

    /// <summary>Verdadeiro dentro de um programa aberto (mostrando cartuchos); falso na lista de programas.</summary>
    public bool IsInsideProgram
    {
        get => _isInsideProgram;
        private set
        {
            if (SetProperty(ref _isInsideProgram, value))
            {
                OnPropertyChanged(nameof(HeaderTitle));
                OnPropertyChanged(nameof(CountLabel));
            }
        }
    }

    /// <summary>Nome do programa aberto — vazio na lista de programas.</summary>
    public string CurrentProgramName
    {
        get => _currentProgramName;
        private set
        {
            if (SetProperty(ref _currentProgramName, value))
            {
                OnPropertyChanged(nameof(HeaderTitle));
            }
        }
    }

    /// <summary>Título do cabeçalho — só o nome do banco na lista de programas; "Vídeos › Programa" dentro de um programa aberto.</summary>
    public string HeaderTitle => IsInsideProgram ? $"{Name} › {CurrentProgramName}" : Name;

    /// <summary>Contagem exibida no cabeçalho — programas na lista de programas, cartuchos dentro de um programa aberto.</summary>
    public string CountLabel => IsInsideProgram
        ? $"{Buttons.Count} cartucho(s)"
        : $"{Programs.Count} programa(s)";

    /// <summary>Verdadeiro quando o programa aberto tem pelo menos um cartucho de vídeo — controla a mensagem honesta de "pasta vazia" dentro de um programa.</summary>
    public bool HasButtons
    {
        get => _hasButtons;
        private set => SetProperty(ref _hasButtons, value);
    }

    /// <summary>Verdadeiro quando há pelo menos um programa — controla a mensagem honesta de "nenhum programa encontrado" na raiz.</summary>
    public bool HasPrograms
    {
        get => _hasPrograms;
        private set => SetProperty(ref _hasPrograms, value);
    }

    /// <summary>Cartucho de vídeo tocando agora neste banco (só um por vez, "um canal só" — decisão confirmada pelo usuário) — nulo se nada está tocando.</summary>
    public VtButtonViewModel? NowPlaying
    {
        get => _nowPlaying;
        private set
        {
            if (SetProperty(ref _nowPlaying, value))
            {
                OnPropertyChanged(nameof(HasNowPlaying));
                // Sprint Vídeos-Motor-Dedicado (2026-12-20): os três dependem só de HasNowPlaying ter
                // mudado (ver getters) — precisam ser notificados aqui também, não só em
                // OnOutputChannelPropertyChanged, pro instante exato da troca (ex.: a aba irmã ganhando
                // o canal, NowPlaying virando nulo aqui) já refletir na UI sem esperar o próximo tick
                // de posição do motor.
                OnPropertyChanged(nameof(Progress));
                OnPropertyChanged(nameof(DurationDisplay));
                OnPropertyChanged(nameof(ActiveVideoPlayer));
            }
        }
    }

    /// <summary>
    /// Progresso de 0 a 100 do que está tocando AGORA no canal compartilhado — espelha
    /// <see cref="DeckViewModel.Progress"/> do motor de saída (<see cref="_outputChannel"/>), mas só
    /// enquanto <see cref="HasNowPlaying"/> for verdadeiro NESTE banco; caso contrário, 0 fixo (o
    /// motor pode estar tocando algo da aba IRMÃ nesse instante — não é problema deste banco mostrar
    /// esse progresso). Sprint Vídeos-Motor-Dedicado (2026-12-20): antes a barra de execução da aba
    /// "Vídeo" ficava presa em 0% pra sempre — <see cref="VideoBankViewModel"/> nunca tinha chamado
    /// <see cref="VtButtonViewModel.UpdateElapsed"/> no cartucho tocando (diferente de
    /// <see cref="AudioBankViewModel"/>, que atualiza o cartucho a cada tick do próprio motor de
    /// áudio) — em vez de replicar esse mecanismo pad-a-pad, o banco passou a expor o progresso do
    /// MOTOR direto (mais simples, e o motor já fornece tudo formatado/calculado).
    /// </summary>
    public double Progress => HasNowPlaying ? _outputChannel.Progress : 0;

    /// <summary>
    /// Mesma lógica de <see cref="Progress"/>, mas pra contagem regressiva formatada ("mm:ss") —
    /// espelha <see cref="DeckViewModel.DurationDisplay"/> enquanto <see cref="HasNowPlaying"/> for
    /// verdadeiro neste banco; "00:00" fixo caso contrário (mesmo valor "parado" que a tela já
    /// mostrava antes desta sprint).
    /// </summary>
    public string DurationDisplay => HasNowPlaying ? _outputChannel.DurationDisplay : "00:00";

    /// <summary>
    /// Sprint Vídeos-Motor-Dedicado (2026-12-20): <see cref="MediaPlayer"/> de verdade do motor de
    /// saída (<see cref="DeckViewModel.VideoPlayer"/>) só enquanto <see cref="HasNowPlaying"/> for
    /// verdadeiro NESTE banco — nulo caso contrário. Consumido por um <c>VideoView</c> do
    /// LibVLCSharp.WPF na aba "Vídeo" de cada card (MainWindow.xaml), pra mostrar uma miniatura ao
    /// vivo do que está tocando. Devolver nulo (em vez do MediaPlayer sempre, incondicionalmente) é o
    /// que garante que os DOIS VideoView desta tela (um no card de Vinhetas, outro no de Trilhas —
    /// ambos compartilham o MESMO <see cref="_outputChannel"/>, "um canal só") nunca fiquem os dois
    /// ligados ao mesmo MediaPlayer ao mesmo tempo, o que geraria disputa pelo Hwnd de renderização
    /// entre eles. Efeito colateral também corrigido por isto: sem NENHUM VideoView ligado, o LibVLC
    /// abria sua própria janela nativa pra desenhar o vídeo (comportamento padrão dele quando o
    /// MediaPlayer não tem nenhuma "casa" pra renderizar) — reportado pelo usuário como "abre uma
    /// janela grande do VLC".
    /// </summary>
    public MediaPlayer? ActiveVideoPlayer => HasNowPlaying ? _outputChannel.VideoPlayer : null;

    /// <summary>Verdadeiro quando algo está tocando neste banco — controla a visibilidade da barra de execução do topo.</summary>
    public bool HasNowPlaying => NowPlaying is not null;

    public ICommand RenameCommand { get; }

    public ICommand ReloadCommand { get; }

    /// <summary>Volta da lista de cartuchos de um programa pra lista de programas.</summary>
    public ICommand BackCommand { get; }

    /// <summary>
    /// Define a pasta RAIZ deste banco (sempre gerenciada pela dashboard web, "Vídeos" →
    /// <c>CartridgeSettingsSnapshot.VideosFolderPath</c>) e (re)carrega a lista de programas a
    /// partir dela — chamado no startup e de novo sempre que a Configuração é salva, mesmo padrão de
    /// <see cref="AudioBankViewModel.SetRootFolder"/>.
    /// </summary>
    public void SetRootFolder(string? rootFolderPath)
    {
        _rootFolderPath = rootFolderPath;
        Back();
        LoadPrograms();
    }

    /// <summary>Volta pra lista de programas, parando qualquer cartucho tocando — chamado ao trocar de raiz e pelo comando "Voltar".</summary>
    public void Back()
    {
        Stop();

        // Correção pós-entrega (v1.0.134, 2026-12-22): Stop() acima já encerrou/zerou NowPlaying, então
        // nenhum receptor pré-conectado deste banco está mais no ar — seguro descartar todos ao sair
        // do programa (eles pertencem só às fontes NDI deste programa específico; o próximo
        // OpenProgram/LoadCartridgesFromDashboard pré-conecta de novo, do zero, pro programa que for
        // aberto em seguida).
        DisposeAllPreconnectedNdiReceivers();

        _currentProgramPath = null;
        _currentProgramId = null;
        CurrentProgramName = string.Empty;
        IsInsideProgram = false;
        Buttons.Clear();
    }

    /// <summary>
    /// Chamado pelo <c>MainViewModel</c> quando o canal de saída deste banco para por conta própria
    /// (fim natural do vídeo, ou erro) — NUNCA pelo próprio clique no cartucho, que já passa por
    /// <see cref="PlayPad"/>/<see cref="Stop"/> diretamente. Idempotente (sem efeito se nada estiver
    /// tocando, mesmo critério de <see cref="ClearNowPlaying"/>), e de propósito NÃO chama
    /// <see cref="DeckViewModel.StopCommand"/> de novo — o Deck já parou sozinho, isto só sincroniza
    /// a UI deste banco (botão deixa de aparecer "tocando", barra de execução volta pra "Nada
    /// tocando").
    /// </summary>
    public void NotifyChannelStopped() => ClearNowPlaying();

    /// <summary>Recarrega o nível atual: a lista de programas na raiz, ou os cartuchos do programa aberto.</summary>
    private void Reload()
    {
        if (IsInsideProgram)
        {
            if (_currentProgramId is null || _currentProgramPath is null)
            {
                _onStatus($"\"{CurrentProgramName}\" não tem origem na dashboard — nada pra recarregar.");
                return;
            }

            LoadCartridgesFromDashboard(_currentProgramId, _currentProgramPath);
            _onStatus($"Programa \"{CurrentProgramName}\" recarregado — {Buttons.Count} cartucho(s).");
        }
        else
        {
            LoadPrograms();
            _onStatus(string.IsNullOrWhiteSpace(_rootFolderPath)
                ? $"Nenhuma pasta raiz configurada para \"{Name}\" — defina em Configurações → Cartucheira."
                : $"Lista de programas de \"{Name}\" recarregada — {Programs.Count} programa(s).");
        }
    }

    private void LoadPrograms()
    {
        Programs.Clear();

        if (string.IsNullOrWhiteSpace(_rootFolderPath) || !Directory.Exists(_rootFolderPath))
        {
            // Sprint Vídeos-Botoneira (2026-12-19): diferente de AudioBankViewModel.LoadPrograms, sem
            // fallback de "programas de exemplo" — o Vídeos é um banco novo, criado já depois da
            // dashboard existir, então uma raiz vazia/sem configurar fica honestamente sem programa
            // nenhum em vez de inventar cartuchos fictícios.
            HasPrograms = false;
            return;
        }

        if (!CartucheiraFileStore.HasDashboardIndex(_rootFolderPath))
        {
            // Mesmo raciocínio: sem índice da dashboard (programs.json) não há de onde ler
            // título/ordem/cor — diferente de Vinhetas/Trilhas, o Vídeos nunca suportou (nem precisa
            // suportar) scan cru de subpasta.
            HasPrograms = false;
            return;
        }

        var (ok, _, dashboardPrograms) = CartucheiraFileStore.ListPrograms(_rootFolderPath);
        if (ok)
        {
            foreach (var program in dashboardPrograms.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
            {
                var folderPath = Path.Combine(_rootFolderPath, program.FolderName);
                Programs.Add(new CartucheiraProgramViewModel(program.Name, folderPath, program.Id, OpenProgram));
            }
        }

        HasPrograms = Programs.Count > 0;
    }

    private void OpenProgram(CartucheiraProgramViewModel program)
    {
        Stop();
        _currentProgramPath = program.Path;
        _currentProgramId = program.Id;
        CurrentProgramName = program.Name;
        IsInsideProgram = true;

        if (program.Id is not null && program.Path is not null)
        {
            LoadCartridgesFromDashboard(program.Id, program.Path);
        }
        else
        {
            Buttons.Clear();
            HasButtons = false;
        }
    }

    /// <summary>
    /// Mesmo papel de <see cref="AudioBankViewModel.LoadCartridgesFromDashboard"/> — ordem/título/cor
    /// vêm do <c>cartuchos.json</c> (<see cref="CartucheiraFileStore.ListCartridges"/>, já ordenado).
    /// Diferente daquele método: <see cref="MediaType.Video"/> em vez de <see cref="MediaType.Audio"/>,
    /// e SEM override de loop por <c>CartridgeOverride</c> legado persistido em disco (não existe
    /// cadastro de loop por cartucho de Vídeo na dashboard nesta sprint — <see cref="VtButtonViewModel.IsLoopEnabled"/>
    /// aqui é só em memória, reseta a cada recarregar/reiniciar). Sprint Vídeos-Motor-Dedicado
    /// (2026-12-20): o Ctrl+clique direito → Loop do menu de contexto (compartilhado com
    /// Vinhetas/Trilhas, mesmo <see cref="Theme.PadButton"/>) JÁ FUNCIONAVA pra marcar/desmarcar o
    /// selo visualmente — o que faltava era <see cref="OnPadOverrideChanged"/> (antes um no-op) de
    /// verdade repassar esse estado pro motor de saída via <see cref="SyncLoopState"/>, pedido
    /// explícito do usuário ("ter tb as funções de loop igual a cartucheira de áudio"). Seleção
    /// (onSelectionToggle) continua não utilizada por este banco (vazia de propósito).
    /// </summary>
    private void LoadCartridgesFromDashboard(string programId, string programFolderPath)
    {
        // Correção pós-entrega (v1.0.134, 2026-12-22): descarta os receptores pré-conectados do
        // conjunto de cartuchos ANTERIOR antes de reconstruir a lista (cobre tanto abrir um programa
        // diferente quanto o comando Recarregar no mesmo programa) — exceto o pad que estiver NO AR
        // agora mesmo (NowPlaying), se houver: Reload() não para a reprodução antes de chamar este
        // método (diferente de OpenProgram/Back, que já passam por Stop()), então descartar
        // incondicionalmente aqui derrubaria uma fonte NDI tocando no meio de um simples Recarregar.
        // Esse pad "órfão" (fora da lista nova de Buttons) fica preso tocando até o operador parar ou
        // trocar de cartucho manualmente — mesma limitação que esta tela já tinha antes desta versão
        // pra qualquer cartucho (o NowPlaying antigo nunca era re-sincronizado contra a lista
        // recarregada).
        DisposeAllPreconnectedNdiReceivers(exceptPad: NowPlaying);

        Buttons.Clear();

        if (string.IsNullOrWhiteSpace(_rootFolderPath))
        {
            HasButtons = false;
            return;
        }

        var (ok, _, cartridges) = CartucheiraFileStore.ListCartridges(_rootFolderPath, programId);
        if (!ok)
        {
            HasButtons = false;
            return;
        }

        var number = 1;
        foreach (var cartridge in cartridges)
        {
            // Sprint NDI-Receptor (2026-12-20): um cartucho de fonte NDI (criado pela dashboard web
            // via "Criar cartucho desta fonte") guarda o NOME da fonte NDI dentro do mesmo campo
            // FileName — ver CartucheiraCartridgeRecord.Kind no backend pro porquê. Diferente de um
            // cartucho de arquivo normal, NÃO combinamos com programFolderPath (não é um caminho de
            // disco) nem lemos o tamanho do arquivo (não existe arquivo nenhum).
            var isNdi = cartridge.Kind == CartucheiraFileStore.NdiCartridgeKind;
            var mediaItem = isNdi
                ? new MediaItem
                {
                    Name = cartridge.Title,
                    Path = cartridge.FileName,
                    MediaType = MediaType.Ndi,
                    FileSize = 0
                }
                : new MediaItem
                {
                    Name = cartridge.Title,
                    Path = Path.Combine(programFolderPath, cartridge.FileName),
                    MediaType = MediaType.Video,
                    FileSize = SafeFileSize(Path.Combine(programFolderPath, cartridge.FileName))
                };

            var pad = new AudioPad
            {
                Name = cartridge.Title,
                Media = mediaItem,
                Color = string.IsNullOrWhiteSpace(cartridge.Color) ? DefaultPadColor : cartridge.Color,
                Category = CurrentProgramName,
                OutputType = CartridgeOutputType.Video,
                DashboardCartridgeId = cartridge.Id
            };

            var padViewModel = new VtButtonViewModel(number, pad, PlayPad, onOverrideChanged: OnPadOverrideChanged, onSelectionToggle: _ => { });
            Buttons.Add(padViewModel);
            number++;
        }

        HasButtons = Buttons.Count > 0;

        // Correção pós-entrega (v1.0.134, 2026-12-22): pré-conecta cada fonte NDI deste programa em
        // segundo plano agora, bem antes de qualquer clique — ver comentário completo em
        // PreconnectNdiPads.
        PreconnectNdiPads();
    }

    /// <summary>
    /// Toca/para um cartucho de vídeo — mesma semântica de alternância (toggle) de
    /// <see cref="AudioBankViewModel.PlayPad"/>: clicar no que já está tocando para; clicar em outro
    /// troca. "Um canal só" (decisão confirmada pelo usuário) significa que, ao contrário de
    /// Vinhetas/Trilhas, nunca há mistura/crossfade entre dois cartuchos — o cartucho anterior é
    /// sempre interrompido antes do novo começar, porque os dois usam o MESMO <see cref="_outputChannel"/>.
    ///
    /// Chama só a API PÚBLICA do Deck (<see cref="DeckViewModel.Load"/>,
    /// <see cref="DeckViewModel.PlayCommand"/>), checando <c>CanExecute</c> antes de <c>Execute</c> —
    /// exatamente como o botão de um Deck de verdade faria (<see cref="Mvvm.RelayCommand.Execute"/>
    /// não confere <c>CanExecute</c> sozinho).
    /// </summary>
    private void PlayPad(VtButtonViewModel pad)
    {
        if (ReferenceEquals(NowPlaying, pad))
        {
            Stop();
            _onStatus($"\"{pad.Name}\" parado ({Name}).");
            return;
        }

        if (string.IsNullOrWhiteSpace(pad.FilePath))
        {
            _onStatus($"\"{pad.Name}\" não tem arquivo associado.");
            return;
        }

        // Sprint Vídeos-Botoneira, revisão "abas dentro de cada card" (2026-12-19): avisa a instância
        // irmã (outra aba "Vídeo", mesmo _outputChannel) ANTES de tomar o canal — ver comentário
        // completo em SiblingBank. NotifyChannelStopped já é idempotente (sem efeito se a irmã não
        // tinha nada tocando), e de propósito não mexe no _outputChannel de novo (só sincroniza a UI
        // da irmã; o Load/Play abaixo já vai substituir o conteúdo do canal de qualquer forma).
        SiblingBank?.NotifyChannelStopped();

        // Correção pós-entrega (v1.0.126, 2026-12-20): trocar de cartucho precisa encerrar de vez o
        // que estava tocando antes NESTE banco — não só avisar a aba irmã acima. Pra arquivo→arquivo
        // isso já acontecia de graça (Load() troca a mídia do LibVLC sozinho, interrompendo o
        // anterior) — mas qualquer combinação que envolva um cartucho de fonte NDI não tinha essa
        // garantia: um NdiReceiver roda numa thread PRÓPRIA, totalmente fora do conhecimento do
        // _engine/LibVLC, então Load() nunca o interrompe, e BeginExternalFeed() nunca para o
        // _engine. Resultado relatado pelo usuário no primeiro teste real: trocar de arquivo pra uma
        // fonte NDI (ou vice-versa) deixava as DUAS fontes alimentando o mesmo NDI-out/Telas ao
        // mesmo tempo — "fica piscando, tipo querendo mostrar dois ao mesmo tempo" — porque os dois
        // produtores de quadro (a thread de callback do LibVLC do arquivo anterior E a thread de
        // captura do NdiReceiver anterior) escrevem nos MESMOS buffers compartilhados
        // (DeckViewModel._screenOutputUyvyBuffer/_screenOutputBgraBuffer/_screenFrameInFlight) sem
        // nenhuma coordenação entre si, o que também explica o travamento visual reportado.
        //
        // Correção pós-entrega (v1.0.134, 2026-12-22): antes este bloco também DESCARTAVA o
        // NdiReceiver do cartucho anterior (_ndiReceiver is not null). Desde a pré-conexão em segundo
        // plano (ver PreconnectNdiPads), o receptor da fonte anterior deve continuar vivo/conectado
        // mesmo depois de sair do ar — só precisa parar de alimentar o canal de saída. A checagem
        // agora é por NowPlaying?.IsNdiSource (em vez de um campo único _ndiReceiver, que não existe
        // mais) — OnPreconnectedNdiFrameReady já descarta sozinho qualquer quadro de um receptor que
        // não seja mais o que está no ar, então nenhum quadro da fonte antiga vaza pra saída depois
        // daqui.
        if (NowPlaying?.IsNdiSource == true)
        {
            _outputChannel.EndExternalFeed();
        }

        // Sprint NDI-Receptor (2026-12-20): cartucho de fonte NDI ao vivo — motor de RECEPÇÃO
        // (NdiReceiver), nunca o carregamento normal via LibVLC (_outputChannel.Load exige um
        // caminho de arquivo de verdade; pad.FilePath aqui é só o NOME da fonte NDI). Loop também não
        // se aplica (ver comentário de OnPadOverrideChanged) — por isso SyncLoopState não é chamado
        // neste ramo.
        if (pad.IsNdiSource)
        {
            // Correção pós-entrega (v1.0.126, 2026-12-20): a mesma garantia, na direção oposta —
            // se um ARQUIVO estava tocando antes (não uma fonte NDI, já tratado acima), ele precisa
            // ser parado de vez aqui, senão o _engine original continua chamando OnEngineFrameReady
            // sozinho em paralelo com o NdiReceiver novo (mesma colisão descrita acima).
            if (_outputChannel.StopCommand.CanExecute(null))
            {
                _outputChannel.StopCommand.Execute(null);
            }

            PlayNdiPad(pad);
            return;
        }

        // Correção pós-entrega (v1.0.129, 2026-12-21; v1.0.131, 2026-12-22): usuário reportou a arte
        // de fundo "piscando" antes do vídeo aparecer — Load() sempre reseta pro estado Cue primeiro
        // (liga a arte de fundo), que só é desligada de novo um instante depois, quando o Play abaixo
        // realmente começa a tocar (evento assíncrono do LibVLC). Como aqui Load+Play SEMPRE andam
        // juntos, no mesmo clique, avisa o Deck pra pular qualquer religada indevida da arte de fundo
        // até a transição REAL pra Playing acontecer — ver comentário completo em
        // DeckViewModel.SuppressIdleBackgroundArtUntilPlaying (inclui o diagnóstico da v1.0.131: um
        // Stopped nativo tardio, disparado pela própria troca de Media do Engine ao carregar um
        // cartucho novo por cima de um que já estava tocando, podia religar a arte de fundo por um
        // instante entre dois cartuchos — não só no Play isolado já coberto pela v1.0.129).
        _outputChannel.SuppressIdleBackgroundArtUntilPlaying();
        _outputChannel.Load(pad.FilePath);
        SyncLoopState(pad);

        if (!_outputChannel.PlayCommand.CanExecute(null))
        {
            // A supressão acima só teria efeito nenhum visível se o Play abaixo realmente acontecesse
            // — como ele NÃO vai acontecer neste ramo (arquivo recusado/corrompido), a arte de fundo
            // precisa ser reavaliada explicitamente aqui, senão este Deck ficaria "preso" em Cue sem
            // nenhuma arte de fundo aparecendo (desde a v1.0.131 a supressão não é mais de uso único —
            // nunca se desarmaria sozinha neste ramo, já que o Play esperado nunca vai acontecer).
            _outputChannel.CancelIdleBackgroundArtUntilPlayingSuppression();
            _onStatus($"\"{pad.Name}\" não pôde ser carregado no canal de Vídeos ({Name}).");
            return;
        }

        _outputChannel.PlayCommand.Execute(null);

        var previousPad = NowPlaying;
        NowPlaying = pad;
        pad.IsPlaying = true;
        ClearPadUiOnly(previousPad);
    }

    /// <summary>
    /// Sprint NDI-Receptor (2026-12-20); reescrito na correção pós-entrega v1.0.134 (2026-12-22):
    /// liga o canal de saída (<see cref="DeckViewModel.BeginExternalFeed"/>) pra este cartucho de
    /// fonte NDI, SEM passar pelo <see cref="DeckViewModel.Load"/>/<see cref="DeckViewModel.PlayCommand"/>
    /// normais — não existe nenhum arquivo de mídia aqui, só quadros ao vivo recebidos pela rede (ver
    /// <see cref="OnPreconnectedNdiFrameReady"/>, repassado direto pro mesmo caminho de saída
    /// NDI-out/Telas que um vídeo de arquivo normal usaria).
    ///
    /// Antes da v1.0.134, este método CRIAVA o <see cref="NdiReceiver"/> aqui, na hora do clique —
    /// exatamente o atraso de alguns segundos relatado pelo usuário comparando com o Resolume. Agora
    /// o receptor já deveria existir, pré-conectado em segundo plano desde que os cartuchos deste
    /// programa foram carregados (ver <see cref="PreconnectNdiPads"/>) — <see cref="EnsureNdiReceiverConnected"/>
    /// só CRIA de verdade (com o mesmo atraso de antes) se, por algum motivo, a pré-conexão ainda não
    /// tiver rodado ou tiver falhado — rede de segurança, nunca deixa o clique sem efeito nenhum, só
    /// sem o ganho de velocidade de costume nesse caso raro.
    ///
    /// Risco conhecido (sem mudança nesta versão): este é o único caminho desta sprint que toca em
    /// código nativo/interop (P/Invoke da NDI SDK) nunca testado numa máquina real — qualquer exceção
    /// na criação do receptor é capturada e reportada como status, nunca derruba o programa; mas uma
    /// falha DENTRO da thread de captura nativa (ver <c>NdiReceiver.CaptureLoop</c>) está fora do
    /// alcance deste try/catch, por construção (threads separadas não propagam exceção pra quem as
    /// criou).
    /// </summary>
    private void PlayNdiPad(VtButtonViewModel pad)
    {
        if (!EnsureNdiReceiverConnected(pad))
        {
            return;
        }

        _outputChannel.BeginExternalFeed(pad.Name);

        var previousPad = NowPlaying;
        NowPlaying = pad;
        pad.IsPlaying = true;
        ClearPadUiOnly(previousPad);

        _onStatus($"\"{pad.Name}\": exibindo fonte NDI ao vivo ({Name}).");
    }

    /// <summary>
    /// Correção pós-entrega (v1.0.134, 2026-12-22): garante que existe um <see cref="NdiReceiver"/>
    /// conectado e registrado em <see cref="_preconnectedNdiReceivers"/> pra este pad — idempotente
    /// (não faz nada e devolve verdadeiro se já existe uma entrada pra ele). Chamado tanto em segundo
    /// plano, numa <see cref="Task.Run(Action)"/> própria por fonte, assim que os cartuchos de um
    /// programa são carregados (ver <see cref="PreconnectNdiPads"/>), quanto de dentro de
    /// <see cref="PlayNdiPad"/> como rede de segurança síncrona (cobre o cartucho cuja pré-conexão
    /// ainda não terminou, ou cuja primeira tentativa falhou). Pode ser chamado concorrentemente
    /// pelos dois caminhos pro MESMO pad (corrida rara) — <see cref="ConcurrentDictionary{TKey,TValue}.TryAdd"/>
    /// decide quem vence; o perdedor descarta sua própria conexão duplicada em vez de vazar.
    /// </summary>
    private bool EnsureNdiReceiverConnected(VtButtonViewModel pad)
    {
        if (_preconnectedNdiReceivers.ContainsKey(pad))
        {
            return true;
        }

        NdiReceiver receiver;
        try
        {
            receiver = new NdiReceiver(pad.FilePath);
        }
        catch (Exception ex)
        {
            RunOnUiThread(() => _onStatus($"\"{pad.Name}\": falha ao conectar na fonte NDI ({ex.Message})."));
            return false;
        }

        EventHandler<NdiReceiverFrameReadyEventArgs> handler = (_, e) => OnPreconnectedNdiFrameReady(pad, e);
        receiver.FrameReady += handler;

        if (!_preconnectedNdiReceivers.TryAdd(pad, receiver))
        {
            // Corrida rara: o outro caminho (pré-aquecimento em segundo plano vs. clique manual) já
            // conectou este mesmo pad nesse meio tempo — descarta esta conexão duplicada, mantém a
            // que já estava registrada.
            receiver.FrameReady -= handler;
            receiver.Dispose();
        }

        return true;
    }

    /// <summary>
    /// Correção pós-entrega (v1.0.134, 2026-12-22): conecta em segundo plano, em paralelo (uma
    /// <see cref="Task.Run(Action)"/> por fonte — uma conexão lenta/offline nunca atrasa as outras),
    /// um <see cref="NdiReceiver"/> pra CADA cartucho de fonte NDI do programa recém-carregado em
    /// <see cref="Buttons"/>. Chamado no fim de <see cref="LoadCartridgesFromDashboard"/> (abrir um
    /// programa, ou Recarregar). Nunca bloqueia a UI thread — a conexão por nome na SDK NDI pode levar
    /// de alguns quadros a alguns segundos (mesmo aquecimento de SDK da v1.0.129, que só resolve o
    /// custo de inicialização ÚNICA por processo, não a resolução de CADA fonte por nome), e isto
    /// agora acontece bem antes do clique, não mais durante ele.
    /// </summary>
    private void PreconnectNdiPads()
    {
        foreach (var pad in Buttons)
        {
            if (!pad.IsNdiSource || string.IsNullOrWhiteSpace(pad.FilePath))
            {
                continue;
            }

            var capturedPad = pad;
            Task.Run(() => EnsureNdiReceiverConnected(capturedPad));
        }
    }

    /// <summary>
    /// Consumidor único do <see cref="NdiReceiver.FrameReady"/> de QUALQUER receptor pré-conectado
    /// deste banco — chamado na thread de captura dedicada de CADA receptor (uma por fonte NDI
    /// pré-conectada, nunca a UI thread, mesma convenção documentada em
    /// <see cref="DeckViewModel.OnEngineFrameReady"/>). Correção pós-entrega (v1.0.134, 2026-12-22):
    /// como agora pode haver VÁRIOS receptores vivos ao mesmo tempo (um por cartucho pré-conectado, só
    /// um deles no ar), só repassa o quadro pro canal de saída quando este pad específico é o
    /// <see cref="NowPlaying"/> atual — qualquer outro receptor, mesmo recebendo quadros normalmente
    /// em segundo plano, tem os seus silenciosamente descartados aqui (o próprio
    /// <see cref="NdiReceiver.CaptureLoop"/> já libera o buffer nativo de qualquer jeito, no
    /// <c>finally</c>, então nada vaza mesmo descartando).
    /// </summary>
    private void OnPreconnectedNdiFrameReady(VtButtonViewModel pad, NdiReceiverFrameReadyEventArgs e)
    {
        if (!ReferenceEquals(NowPlaying, pad))
        {
            return;
        }

        _outputChannel.FeedExternalVideoFrame(e.Data, e.Width, e.Height, e.StrideBytes);
    }

    /// <summary>Descarta o receptor pré-conectado de um pad específico, se houver — idempotente (sem efeito se não existir entrada pra ele).</summary>
    private void DisposeNdiReceiver(VtButtonViewModel pad)
    {
        if (_preconnectedNdiReceivers.TryRemove(pad, out var receiver))
        {
            receiver.Dispose();
        }
    }

    /// <summary>
    /// Correção pós-entrega (v1.0.134, 2026-12-22): descarta TODOS os receptores pré-conectados deste
    /// banco — chamado ao sair do programa aberto (<see cref="Back"/>), ao recarregar a lista de
    /// cartuchos (<see cref="LoadCartridgesFromDashboard"/>) e ao fechar o programa inteiro
    /// (<see cref="Dispose"/>). <paramref name="exceptPad"/> permite preservar o receptor do pad que
    /// estiver efetivamente no ar agora (usado só por <see cref="LoadCartridgesFromDashboard"/>, onde
    /// um Recarregar não necessariamente para a reprodução primeiro) — nos outros dois chamadores,
    /// NowPlaying já é nulo nesse ponto, então o parâmetro não tem efeito.
    /// </summary>
    private void DisposeAllPreconnectedNdiReceivers(VtButtonViewModel? exceptPad = null)
    {
        foreach (var pad in _preconnectedNdiReceivers.Keys.ToList())
        {
            if (ReferenceEquals(pad, exceptPad))
            {
                continue;
            }

            DisposeNdiReceiver(pad);
        }
    }

    /// <summary>
    /// Handler de evento de um NdiReceiver pré-conectado dispara numa thread de captura dedicada —
    /// todo acesso a algo que possa afetar bindings do WPF (aqui, só o callback de status) precisa ser
    /// marshalado de volta pra UI thread primeiro. Mesmo padrão de <c>DeckViewModel.RunOnUiThread</c>.
    /// </summary>
    private static void RunOnUiThread(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            dispatcher.BeginInvoke(action);
        }
    }

    private void Stop()
    {
        if (NowPlaying is null)
        {
            return;
        }

        // Correção pós-entrega (v1.0.131, 2026-12-22): caso raro, mas possível — operador clica de
        // novo no MESMO cartucho (pra pará-lo) tão rápido que o evento Playing do Play anterior ainda
        // não tinha chegado, com DeckViewModel.SuppressIdleBackgroundArtUntilPlaying ainda ligada (ver
        // comentário completo dela). Sem desarmar aqui, o ResetToCue disparado pelo StopCommand/
        // EndExternalFeed abaixo ficaria com a arte de fundo suprimida por engano bem na hora em que o
        // usuário quer vê-la. Chamado incondicionalmente (nunca atrapalha o caso comum, onde a flag já
        // está desarmada há tempos) — sem efeito visível enquanto o Deck ainda está Playing (o Stop de
        // verdade, abaixo, é quem decide o estado final).
        _outputChannel.CancelIdleBackgroundArtUntilPlayingSuppression();

        // Sprint NDI-Receptor (2026-12-20): um cartucho de fonte NDI nunca passou pelo
        // _outputChannel.Load/PlayCommand normais (ver PlayNdiPad) — StopCommand.CanExecute até
        // poderia retornar verdadeiro (State == Playing), mas executá-lo chamaria _engine.Stop() sem
        // nunca ter havido nada carregado nele. EndExternalFeed é a contraparte correta de
        // BeginExternalFeed, exatamente como StopCommand/Stop() é a contraparte de Load/PlayCommand.
        //
        // Correção pós-entrega (v1.0.134, 2026-12-22): não descarta mais o NdiReceiver aqui — desde a
        // pré-conexão em segundo plano (ver PreconnectNdiPads), parar um cartucho NDI só desliga o
        // canal de saída; o receptor continua vivo/conectado, pronto pra um próximo clique instantâneo
        // nele mesmo. Só é descartado de verdade ao sair do programa, recarregar a lista, ou fechar o
        // programa inteiro (ver DisposeAllPreconnectedNdiReceivers).
        if (NowPlaying.IsNdiSource)
        {
            _outputChannel.EndExternalFeed();
        }
        else if (_outputChannel.StopCommand.CanExecute(null))
        {
            _outputChannel.StopCommand.Execute(null);
        }

        ClearNowPlaying();
    }

    /// <summary>
    /// Sprint Vídeos-Motor-Dedicado (2026-12-20): chamado pelo <see cref="VtButtonViewModel.ToggleLoopCommand"/>
    /// (Ctrl+clique direito → Loop no cartucho, menu de contexto compartilhado com Vinhetas/Trilhas)
    /// — se o cartucho que mudou é o que está tocando AGORA neste banco, aplica a mudança no motor de
    /// saída na hora (sem esperar o próximo Play). Se for outro cartucho (loop marcado/desmarcado
    /// antes de tocar), <see cref="PlayPad"/> já sincroniza no próximo Play via <see cref="SyncLoopState"/>
    /// — nada a fazer aqui além de deixar o estado marcado no próprio <paramref name="pad"/> (já feito
    /// por <see cref="VtButtonViewModel.ToggleLoopCommand"/> antes de chamar este callback).
    /// </summary>
    private void OnPadOverrideChanged(VtButtonViewModel pad)
    {
        // Sprint NDI-Receptor (2026-12-20): loop não faz sentido pra uma fonte ao vivo — o selo de
        // loop continua aparecendo no cartucho (o menu de contexto Ctrl+clique direito é compartilhado
        // com Vinhetas/Trilhas/vídeo de arquivo, não dá pra escondê-lo só pra este tipo de cartucho),
        // mas o estado nunca é repassado pro motor de saída.
        if (pad.IsNdiSource)
        {
            return;
        }

        if (ReferenceEquals(NowPlaying, pad))
        {
            SyncLoopState(pad);
        }
    }

    /// <summary>
    /// Espelha <see cref="VtButtonViewModel.IsLoopEnabled"/> do cartucho pro motor de saída
    /// compartilhado (<see cref="DeckViewModel.LoopEnabled"/>), chamando só a API pública dele
    /// (<see cref="DeckViewModel.ToggleLoopCommand"/>, checando <c>CanExecute</c> antes — mesma
    /// filosofia documentada na classe) — um Deck não tem um setter direto de loop, só um toggle, daí
    /// só mexer quando os dois valores DIVERGEM (nunca um toggle redundante). <see cref="DeckViewModel.ToggleLoopCommand"/>
    /// exige <c>HasVideo</c> verdadeiro (só habilita depois de um <see cref="DeckViewModel.Load"/>
    /// bem-sucedido) — chamado logo depois do <c>Load</c> em <see cref="PlayPad"/>, então já deve
    /// estar habilitado ali; se não estiver (arquivo recusado), simplesmente não há nada pra
    /// sincronizar mesmo (o Play seguinte também vai falhar).
    /// </summary>
    private void SyncLoopState(VtButtonViewModel pad)
    {
        if (_outputChannel.LoopEnabled != pad.IsLoopEnabled && _outputChannel.ToggleLoopCommand.CanExecute(null))
        {
            _outputChannel.ToggleLoopCommand.Execute(null);
        }
    }

    /// <summary>
    /// Desliga o cartucho tocando agora (<see cref="VtButtonViewModel.IsPlaying"/> = falso,
    /// <see cref="NowPlaying"/> = nulo) — sem efeito se nada estiver tocando.
    ///
    /// Correção pós-entrega (v1.0.126, 2026-12-20): passou a também desligar o canal de saída de um
    /// receptor NDI eventualmente no ar DESTE banco, mesmo quando chamado por
    /// <see cref="NotifyChannelStopped"/> (nunca só por <see cref="Stop"/>, que já tratava isso
    /// explicitamente antes). Faltava esta garantia no caminho de "a aba IRMÃ tomou o canal"
    /// (<see cref="PlayPad"/> chama <c>SiblingBank?.NotifyChannelStopped()</c> ANTES de tomar o
    /// canal pra si) — se ESTE banco tinha uma fonte NDI ao vivo tocando quando a aba irmã trocou de
    /// cartucho, o receptor daqui continuava rodando e alimentando o mesmo canal
    /// compartilhado, brigando com o que a irmã acabou de carregar (mesmo sintoma relatado pelo
    /// usuário — "fica piscando, querendo mostrar dois ao mesmo tempo" — só que entre as duas ABAS
    /// de Vídeo em vez de dentro da mesma aba, que <see cref="PlayPad"/> já corrigia separadamente).
    /// Desde a v1.0.134 (pré-conexão em segundo plano), "desligar" aqui nunca mais descarta o
    /// receptor — só para de alimentar o canal (ver <see cref="ClearNowPlaying"/> abaixo).
    /// </summary>
    private void ClearNowPlaying()
    {
        var pad = NowPlaying;
        if (pad is null)
        {
            return;
        }

        // Correção pós-entrega (v1.0.134, 2026-12-22): a checagem de "havia um NdiReceiver ativo"
        // (antes, _ndiReceiver is not null) virou checar o próprio pad — não descarta mais o receptor
        // aqui (ele continua pré-conectado em segundo plano, ver PreconnectNdiPads/Stop), só desliga o
        // canal de saída.
        if (pad.IsNdiSource)
        {
            _outputChannel.EndExternalFeed();
        }

        NowPlaying = null;
        ClearPadUiOnly(pad);
    }

    private void ClearPadUiOnly(VtButtonViewModel? pad)
    {
        if (pad is null)
        {
            return;
        }

        pad.IsPlaying = false;
    }

    /// <summary>Cor padrão pros cartuchos de Vídeos sem cor própria escolhida ainda na dashboard — roxo, diferente do azul de Vinhetas e do vermelho de Trilhas (nenhuma das duas cores já em uso pelo projeto).</summary>
    private const string DefaultPadColor = "#FF8B5CF6";

    private static long SafeFileSize(string path)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch (IOException)
        {
            return 0;
        }
    }

    private void Rename()
    {
        var dialog = new RenameBankWindow(Name)
        {
            Owner = Application.Current?.MainWindow
        };

        if (dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.ResultName))
        {
            Name = dialog.ResultName;
            _onStatus($"Banco renomeado para \"{Name}\".");
        }
    }

    /// <summary>
    /// Sprint NDI-Receptor (2026-12-20); atualizado na v1.0.134 (2026-12-22, pré-conexão em segundo
    /// plano — agora pode haver VÁRIOS receptores vivos, um por fonte NDI do programa aberto, não só
    /// um): descarta TODOS os receptores NDI pré-conectados ao fechar o programa (chamado pelo
    /// <see cref="MainViewModel.Dispose"/>) — sem isto, cada thread de captura de rede dedicada
    /// (<c>NdiReceiver.CaptureLoop</c>) e seu handle nativo da NDI SDK ficariam vazando até o processo
    /// inteiro morrer, em vez de encerrar de forma limpa igual a todo outro canal deste ViewModel
    /// (Deck/motor de áudio).
    /// </summary>
    public void Dispose() => DisposeAllPreconnectedNdiReceivers();
}
