using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using CartucheiraVideo.Core;
using CartucheiraVideo.Infrastructure.Cartucheira;
using CartucheiraVideo.Presentation.Mvvm;
using CartucheiraVideo.Presentation.Views;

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
public sealed class VideoBankViewModel : ViewModelBase
{
    private readonly Action<string> _onStatus;
    private readonly DeckViewModel _outputChannel;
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

        RenameCommand = new RelayCommand(_ => Rename());
        ReloadCommand = new RelayCommand(_ => Reload());
        BackCommand = new RelayCommand(_ => Back());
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
            }
        }
    }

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
    /// e SEM override de loop por <c>CartridgeOverride</c> legado (não existe Ctrl+clique de
    /// cor/loop pra cartuchos de Vídeos nesta sprint — <see cref="VtButtonViewModel"/> recebe
    /// callbacks vazios pros parâmetros de override/seleção, que este banco nunca usa).
    /// </summary>
    private void LoadCartridgesFromDashboard(string programId, string programFolderPath)
    {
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
            var filePath = Path.Combine(programFolderPath, cartridge.FileName);
            var mediaItem = new MediaItem
            {
                Name = cartridge.Title,
                Path = filePath,
                MediaType = MediaType.Video,
                FileSize = SafeFileSize(filePath)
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

            var padViewModel = new VtButtonViewModel(number, pad, PlayPad, onOverrideChanged: _ => { }, onSelectionToggle: _ => { });
            Buttons.Add(padViewModel);
            number++;
        }

        HasButtons = Buttons.Count > 0;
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

        _outputChannel.Load(pad.FilePath);

        if (!_outputChannel.PlayCommand.CanExecute(null))
        {
            _onStatus($"\"{pad.Name}\" não pôde ser carregado no canal de Vídeos ({Name}).");
            return;
        }

        _outputChannel.PlayCommand.Execute(null);

        var previousPad = NowPlaying;
        NowPlaying = pad;
        pad.IsPlaying = true;
        ClearPadUiOnly(previousPad);
    }

    private void Stop()
    {
        if (NowPlaying is null)
        {
            return;
        }

        if (_outputChannel.StopCommand.CanExecute(null))
        {
            _outputChannel.StopCommand.Execute(null);
        }

        ClearNowPlaying();
    }

    /// <summary>Desliga o cartucho tocando agora (<see cref="VtButtonViewModel.IsPlaying"/> = falso, <see cref="NowPlaying"/> = nulo) — sem efeito se nada estiver tocando.</summary>
    private void ClearNowPlaying()
    {
        var pad = NowPlaying;
        if (pad is null)
        {
            return;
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
}
