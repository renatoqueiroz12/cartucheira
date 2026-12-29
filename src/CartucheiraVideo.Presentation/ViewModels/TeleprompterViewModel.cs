using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using CartucheiraVideo.Configuration;
using CartucheiraVideo.Engine;
using CartucheiraVideo.Ndi;
using CartucheiraVideo.Presentation.Views;

namespace CartucheiraVideo.Presentation.ViewModels;

/// <summary>
/// Orquestrador do módulo Teleprompter — Sprint Teleprompter (2026-11-16). Papel equivalente ao que
/// <see cref="DeckViewModel.RefreshScreenOutputs"/> tem sobre <see cref="ScreenOutputWindow"/>, só
/// que pra uma única janela (<see cref="TeleprompterOutputWindow"/>) e com um motor de voz
/// (<see cref="TeleprompterVoiceEngine"/>) por cima. Três responsabilidades:
///
/// 1. <see cref="ApplySettings"/> — abre/fecha/reposiciona a janela de saída e liga/desliga/
///    reconfigura o motor de voz, a partir do <see cref="TeleprompterSettingsSnapshot"/> salvo.
///    Chamado pelo <c>MainViewModel</c> na inicialização e por <see cref="SettingsViewModel.Save"/>
///    — mesmos dois pontos de chamada de <see cref="DeckViewModel.RefreshScreenOutputs"/>/
///    <see cref="DeckViewModel.RefreshBackgroundArt"/>.
/// 2. <see cref="NotifyDeckLoaded"/> — chamado pelo <c>MainViewModel</c> nos MESMOS pontos que já
///    chamam <c>PlaylistViewModel.MarkLoadedInDeck</c> (carga manual por duplo clique E avanço
///    automático): se o Deck que acabou de carregar uma Lauda for o Deck fonte configurado
///    (<see cref="TeleprompterSettingsSnapshot.SourceDeckSetting"/>), troca o texto exibido pro TP
///    (<c>Core.PlaylistLauda.TpText</c>) daquela Lauda. Deliberadamente NÃO reage a Play/Stop/Pause
///    do Deck — só a "carregar uma Lauda nova", pedido literal do usuário ("quando ela estiver
///    carregada ao deck, no teleprompter já aparece aquele texto").
/// 3. Ponte entre <see cref="TeleprompterVoiceEngine.ScriptPositionChanged"/> (nasce na thread de
///    captura do NAudio) e <see cref="TeleprompterOutputWindow.SetScriptPosition"/> (precisa rodar
///    na UI thread) — marshala com <see cref="System.Windows.Threading.Dispatcher.BeginInvoke(System.Delegate)"/>,
///    mesmo contrato de sempre deste projeto pra eventos de thread de áudio (ver
///    <c>Engine.AudioEngine</c>, "quem ouve precisa marshalar pra UI thread sozinho").
/// 4. <see cref="RefreshNdi"/> (Sprint Teleprompter-NDI, 2026-11-17) — liga/desliga/renomeia uma
///    fonte NDI própria do Teleprompter, pra quem não tem mais saída de monitor livre na placa de
///    vídeo ("ainda preciso colocar placa de vídeo com mais saídas [...] vamos colocar para o
///    teleprompter gerar tb em ndi"). Reaproveita a MESMA janela de saída (<see cref="RefreshWindow"/>
///    agora também a mantém viva, escondida fora de qualquer monitor real, só por causa do NDI) e
///    um <see cref="System.Windows.Threading.DispatcherTimer"/> pra renderizá-la periodicamente
///    (<see cref="TeleprompterOutputWindow.RenderToUyvy"/>) e mandar pro <c>Ndi.NdiSender</c> deste
///    módulo.
/// 5. <see cref="SetManualOverride"/>/<see cref="SetManualText"/> (Sprint Controle-Remoto-TP,
///    2026-11-17, pedido do usuário "controle manual do tp para caso necessario desabiliiatr a
///    funcçao auto [...] e controle de voz [...] isso precisa ser feito de outro pc, nao onde esta
///    a cartucheira, para issso um outro software ou url que va controlando"): chamados pelo
///    <c>PlaylistDashboardCoordinator</c> a partir das rotas <c>POST /api/teleprompter/manual</c>/
///    <c>POST /api/teleprompter/text</c> da dashboard web — NUNCA por nenhuma tela da própria
///    Cartucheira desktop, de propósito (o pedido explícito foi controlar de OUTRO computador, não
///    local). Estado é só de runtime (<see cref="_isManualOverride"/> nunca é persistido em
///    settings.json, mesmo princípio do "disjuntor" <c>PlaylistViewModel.AutoModeEnabled</c>/
///    <c>DeckViewModel.IsAutoMode</c>): sempre volta a desligado (automático) ao reiniciar o
///    programa. Decisão confirmada com o usuário: ligar o manual desliga a voz junto, sem chave
///    separada — ver <see cref="RefreshVoiceEngine"/>. <see cref="StateChanged"/> (parte 2,
///    2026-11-17, pedido "2 segundos e muito, precisamos pensar outra alternativa" ao polling da
///    dashboard web) dispara sempre que o estado muda de verdade, pro <c>PlaylistDashboardCoordinator</c>
///    empurrar via Server-Sent Events em vez da dashboard ficar perguntando de novo e de novo —
///    mesma sprint que corrigiu <see cref="SetManualOverride"/>/<see cref="SetManualText"/> pra
///    marshalar pra UI thread (<c>Dispatcher.Invoke</c>), porque só nessa parte 2 ficou claro que
///    os dois são chamados de uma thread de requisição HTTP em segundo plano, nunca da UI thread.
/// </summary>
/// <summary>v1.0.159 — os dois modos de cronômetro que o usuário pediu, escolhidos "na hora" pelo dashboard (ver <see cref="TeleprompterViewModel.SetChronometerMode"/>).</summary>
public enum TeleprompterChronometerMode
{
    /// <summary>Progressivo — sobe de 00:00:00, sem limite (cronômetro normal/stopwatch).</summary>
    CountUp,

    /// <summary>Regressivo — desce a partir de uma duração definida (<see cref="TeleprompterViewModel.SetChronometerDuration"/>) até 00:00:00, onde fica parado.</summary>
    CountDown,
}

public sealed class TeleprompterViewModel : IDisposable
{
    private readonly DeckViewModel _deckA;
    private readonly DeckViewModel _deckB;
    private readonly Action<string> _onStatus;
    private readonly TeleprompterVoiceEngine _voiceEngine = new();

    private TeleprompterOutputWindow? _window;
    private string _currentScriptText = string.Empty;
    private TeleprompterSourceDeck _sourceDeckSetting = TeleprompterSourceDeck.DeckA;
    private bool _disposed;

    /// <summary>
    /// Sprint Teleprompter-NDI (2026-11-17): <see cref="TeleprompterOutputWindow.DeviceName"/>
    /// "artificial" usado quando a janela existe só pra alimentar o NDI, sem nenhuma tela física
    /// escolhida/conectada (ver <see cref="RefreshWindow"/>) — nunca colide com um
    /// <c>System.Windows.Forms.Screen.DeviceName</c> real (todos começam com <c>"\\.\DISPLAY"</c>).
    /// </summary>
    private const string OffScreenDeviceMarker = "(ndi-sem-tela)";

    /// <summary>
    /// Sprint Teleprompter-NDI (2026-11-17): 10 quadros/s — bem abaixo de vídeo real (não há
    /// nenhuma animação contínua aqui, só rolagem de texto por evento: palavra casada pela voz,
    /// seta/roda do mouse), mas suficiente pra uma rolagem de texto parecer fluida num
    /// vMix/OBS recebendo o canal. Sem precedente nesta base pra calibrar contra (primeira fonte
    /// NDI deste projeto que renderiza UI em vez de decodificar vídeo/imagem estática) — palpite
    /// honesto, ajustável aqui se o usuário testar e achar pouco.
    /// </summary>
    private static readonly TimeSpan NdiFrameInterval = TimeSpan.FromMilliseconds(100);

    private NdiSender? _ndiSender;
    private string? _ndiChannelName;
    private DispatcherTimer? _ndiTimer;

    /// <summary>
    /// Sprint Controle-Remoto-TP (2026-11-17): liga/desliga por <see cref="SetManualOverride"/>, só
    /// de runtime (nunca persistido — ver comentário de classe). Enquanto ligado, <see cref="NotifyDeckLoaded"/>
    /// deixa de empurrar texto pra janela/voz automaticamente (só atualiza <see cref="_autoScriptText"/>
    /// por baixo, pra ter o que restaurar quando desligar) e <see cref="RefreshVoiceEngine"/> nunca
    /// liga o motor de voz, mesmo que a configuração salva peça.
    /// </summary>
    private bool _isManualOverride;

    /// <summary>
    /// Sprint Controle-Remoto-TP (2026-11-17): último texto recebido pelo caminho automático
    /// (<see cref="NotifyDeckLoaded"/>, Playlist/Lauda) — guardado SEPARADO de <see cref="_currentScriptText"/>
    /// (o que está exibido agora, que pode ser texto manual) justamente pra poder restaurar o texto
    /// automático mais recente quando o controle manual for desligado, mesmo que a Playlist tenha
    /// avançado pra outra Lauda enquanto o manual estava ligado.
    /// </summary>
    private string _autoScriptText = string.Empty;

    /// <summary>
    /// Sprint Controle-Remoto-TP (2026-11-17): última configuração aplicada por <see cref="ApplySettings"/>
    /// — guardada pra <see cref="SetManualOverride"/> poder religar a voz (se a configuração salva
    /// pedir) ao desligar o manual, sem precisar que o <c>MainViewModel</c> chame <see cref="ApplySettings"/>
    /// de novo só pra isso.
    /// </summary>
    private TeleprompterSettingsSnapshot? _lastSettings;

    /// <summary>
    /// Sprint Controle-Remoto-TP, parte 3 (2026-11-17, pedido do usuário "ter os controles de tp
    /// [...] pesquise sobre software de tp e controles pra colocar nele pra poder controlar
    /// manual"): true enquanto o Play remoto estiver rolando o texto automaticamente por TEMPO (ver
    /// <see cref="SetAutoScrollPlaying"/>) — só de runtime, mesmo princípio de
    /// <see cref="_isManualOverride"/> (nunca persistido, sempre volta a pausado ao reiniciar o
    /// programa). Só tem efeito com o manual ligado — não existe "Play automático" fora do controle
    /// manual, porque no automático é a Playlist/voz que decide a rolagem.
    /// </summary>
    private bool _autoScrollPlaying;

    /// <summary>
    /// Sprint Controle-Remoto-TP, parte 3 (2026-11-17): escala simples 1-10 (decisão confirmada com
    /// o usuário, em vez de palavras-por-minuto — "mais rápido de ajustar sob pressão no ar"), 5 é o
    /// padrão. Convertido pra pixels/segundo em <see cref="PixelsPerSecondForSpeed"/> — palpite
    /// honesto sem nenhum precedente nesta base pra calibrar contra (primeira rolagem automática por
    /// TEMPO deste projeto; a existente, por voz, rola por PALAVRA CASADA, não por tempo), ajustável
    /// se o usuário testar e achar rápido/lento demais.
    /// <para><b>Fix v1.0.102 (2026-11-17)</b>: trocado de <c>int</c> pra <c>double</c> — usuário
    /// reportou "de 1 em 1 esta com muita diferença" (cada passo do slider, 1 de 10 possíveis, pulava
    /// 15px/s de uma vez, 10% da faixa inteira). Mesma faixa 1-10, resolução 10x mais fina (slider de
    /// 0.1 em 0.1 no app.js, 91 posições em vez de 10) — nenhuma mudança na FÓRMULA
    /// (<see cref="PixelsPerSecondForSpeed"/>), só na granularidade do número que entra nela.</para>
    /// </summary>
    private double _autoScrollSpeed = 5;

    /// <summary>
    /// Fix v1.0.100 (2026-11-17, "a tela do tp esta tremida qd começa a executar" — rolagem automática
    /// engasgada/instável na tela REAL de saída, reportado pelo usuário comparando com outro
    /// teleprompter que não faz isso). Causa: o tick original era um <see cref="DispatcherTimer"/> de
    /// intervalo FIXO (50ms, <c>DispatcherPriority.Background</c>) avançando um número FIXO de pixels
    /// por tick — mas <c>DispatcherPriority.Background</c> não tem hora certa pra rodar, só roda
    /// quando a fila do Dispatcher não tem nada de prioridade mais alta (e compete com o timer do NDI,
    /// também <c>Background</c>, ligado ao mesmo tempo) — então os ticks vinham em rajadas irregulares
    /// (dois ticks quase juntos, depois um atraso) em vez de 20 vezes por segundo de verdade, e cada
    /// tick sempre avançava o MESMO tanto de pixels independente de quanto tempo realmente passou
    /// desde o tick anterior — resultado: movimento visualmente engasgado.
    ///
    /// Corrigido trocando o <see cref="DispatcherTimer"/> por <see cref="CompositionTarget.Rendering"/>
    /// (dispara uma vez por quadro renderizado de verdade, direto do motor de composição do WPF — não
    /// é uma prioridade do Dispatcher, não compete pela mesma fila que o timer do NDI) combinado com
    /// um <see cref="Stopwatch"/> que mede o tempo REAL decorrido entre um quadro e o próximo
    /// (<see cref="OnAutoScrollRenderingTick"/>) — o avanço em pixels agora é proporcional a esse
    /// tempo real, não a uma contagem de ticks, então a rolagem acompanha a taxa de quadro de verdade
    /// do monitor (tipicamente 60Hz) em vez de um passo fixo a 20Hz — o mesmo princípio que qualquer
    /// animação suave de UI usa (velocidade em unidades/segundo, nunca em unidades/tick).
    /// </summary>
    private Stopwatch? _autoScrollStopwatch;

    private EventHandler? _autoScrollRenderingHandler;

    /// <summary>
    /// Sprint Controle-Remoto-TP, parte 3 (2026-11-17): tick mais espaçado (~7Hz) que só CHECA se a
    /// posição de rolagem mudou desde a última vez (por QUALQUER motivo — voz, teclado/roda do mouse
    /// local, Play automático remoto, passo/arrasto remoto) e dispara <see cref="RaiseStateChanged"/>
    /// só quando mudou de verdade — garante que o espelho da dashboard web acompanha a rolagem mesmo
    /// quando ela vem de um caminho que não chama <c>RaiseStateChanged</c> diretamente (ex.:
    /// <see cref="OnScriptPositionChanged"/>, a rolagem por voz, ou as teclas/roda do mouse na
    /// própria janela local). Vive enquanto <see cref="_window"/> existir (ver <see cref="RefreshWindow"/>),
    /// não precisa do NDI ligado — mesmo <see cref="DispatcherTimer"/> do NDI, mas mais barato (só lê
    /// um double, nunca renderiza nada) e seguro de deixar sempre rodando.
    /// </summary>
    private static readonly TimeSpan ScrollSyncInterval = TimeSpan.FromMilliseconds(150);

    private DispatcherTimer? _scrollSyncTimer;
    private double _lastKnownScrollFraction;

    /// <summary>
    /// v1.0.159 — estado do cronômetro (pedido do usuário "colocar a função de cronômetro, acionando
    /// pelo dashboard, ele pega a parte inferior da tela do tp e mostra o tempo [...] qd desativa o
    /// cronômetro ele volta ao normal"). Independente do controle manual
    /// (<see cref="_isManualOverride"/>) de propósito — é um gráfico à parte, sobreposto à tela do TP,
    /// não um jeito de mostrar o texto; faz sentido ligado tanto no automático quanto no manual.
    ///
    /// Dois modos escolhidos pelo usuário ao ser perguntado ("Os dois (escolher na hora)"):
    /// progressivo (cronômetro normal, sobe de 00:00:00) e regressivo (contagem regressiva a partir de
    /// <see cref="_chronometerDuration"/>, nunca passa de 00:00:00 pra negativo — fica parado em zero).
    ///
    /// Tempo acumulado guardado em duas partes, mesmo princípio de qualquer cronômetro de verdade:
    /// <see cref="_chronometerAccumulated"/> (soma de todos os trechos já tocados antes do Stop/Pausa
    /// mais recente) + <see cref="_chronometerStopwatch"/> (tempo decorrido desde o Play mais recente,
    /// null enquanto pausado) — <see cref="CurrentChronometerElapsed"/> soma os dois. Controles
    /// escolhidos pelo usuário ao ser perguntado ("Tudo igual à referência, inclui Gravar/lap"): os 5
    /// da referência TPNews — Ocultar/Exibir (<see cref="SetChronometerVisible"/>), Play
    /// (<see cref="ChronometerPlay"/>), Stop/Pausa (<see cref="ChronometerStop"/>), Gravar/lap
    /// (<see cref="ChronometerLap"/>, marca o tempo atual numa lista sem parar a contagem) e Reiniciar
    /// (<see cref="ChronometerReset"/>, zera tempo acumulado e a lista de voltas, mas NÃO para se
    /// estiver tocando — mesmo comportamento de qualquer cronômetro físico).
    /// </summary>
    private bool _chronometerVisible;

    private bool _chronometerRunning;
    private TeleprompterChronometerMode _chronometerMode = TeleprompterChronometerMode.CountUp;
    private TimeSpan _chronometerDuration = TimeSpan.FromMinutes(2);
    private TimeSpan _chronometerAccumulated = TimeSpan.Zero;
    private Stopwatch? _chronometerStopwatch;
    private readonly List<TimeSpan> _chronometerLaps = new();

    /// <summary>
    /// v1.0.159 — intervalo do tick que atualiza o texto na tela E empurra o estado pra dashboard
    /// (<see cref="RaiseStateChanged"/>) enquanto o cronômetro está tocando. 200ms (5x/s) é suave o
    /// bastante pra um cronômetro de segundos sem gerar tráfego SSE excessivo — mais rápido que
    /// <see cref="ScrollSyncInterval"/> de propósito, porque aqui o número muda sozinho o tempo todo
    /// (não só quando algo externo mexe nele), então herdar os 150ms do scroll-sync faria o cronômetro
    /// "pular" de 200 em 200ms em vez de parecer contar liso.
    /// </summary>
    private static readonly TimeSpan ChronometerTickInterval = TimeSpan.FromMilliseconds(200);

    private DispatcherTimer? _chronometerTimer;

    /// <summary>Sprint Controle-Remoto-TP (2026-11-17) — exposto pro <c>PlaylistDashboardCoordinator</c> relatar o estado atual (GET /api/teleprompter/state).</summary>
    public bool IsManualOverride => _isManualOverride;

    /// <summary>Sprint Controle-Remoto-TP (2026-11-17) — texto exibido agora (automático ou manual), idem.</summary>
    public string CurrentText => _currentScriptText;

    /// <summary>Sprint Controle-Remoto-TP, parte 3 (2026-11-17) — idem, se o Play automático remoto está rolando agora.</summary>
    public bool IsAutoScrollPlaying => _autoScrollPlaying;

    /// <summary>Sprint Controle-Remoto-TP, parte 3 (2026-11-17) — idem, velocidade atual (1-10) do Play automático remoto. Fix v1.0.102: <c>double</c>, não mais <c>int</c> (ver comentário de <see cref="_autoScrollSpeed"/>).</summary>
    public double AutoScrollSpeed => _autoScrollSpeed;

    /// <summary>Sprint Controle-Remoto-TP, parte 3 (2026-11-17) — posição de rolagem atual (0..1), lida direto da janela de saída (ver <see cref="TeleprompterOutputWindow.GetScrollFraction"/>) — zero se não houver janela nenhuma aberta agora.
    /// <para><b>Fix v1.0.99 (2026-11-17)</b>: esta leitura toca a janela WPF (<see cref="_window"/>), um objeto com dono de thread — e este getter é chamado pela thread da requisição HTTP sempre que a dashboard pede <c>GET /api/teleprompter/state</c> (ver <see cref="PlaylistDashboardCoordinator.HandleGetTeleprompterState"/>), não pela UI thread. Sem o <see cref="RunOnUiThread{T}"/> abaixo, isso lançava "O thread de chamada não pode acessar este objeto porque ele pertence a um thread diferente" — mesma família de bug já corrigida nos MÉTODOS (<see cref="SetManualOverride"/>/<see cref="SetManualText"/>, Sprint Controle-Remoto-TP parte 2) mas que passou batido nestas três PROPRIEDADES, criadas só na parte 3 e nunca eu havia a reparado de verdade pela dashboard com o DevTools aberto até agora.</para></summary>
    public double ScrollFraction => RunOnUiThread(() => _window?.GetScrollFraction() ?? 0);

    /// <summary>Sprint Controle-Remoto-TP, parte 3 (2026-11-17) — tamanho de fonte ATUAL da janela de saída, pro espelho da dashboard web escalar o texto na mesma proporção (ver <see cref="TeleprompterOutputWindow.CurrentFontSize"/>). Zero se não houver janela nenhuma aberta agora. Fix v1.0.99: mesmo motivo de <see cref="ScrollFraction"/>.</summary>
    public double FontSizePt => RunOnUiThread(() => _window?.CurrentFontSize ?? 0);

    /// <summary>Sprint Controle-Remoto-TP, parte 3 (2026-11-17) — espelhamento ATUAL da janela de saída, idem (ver <see cref="TeleprompterOutputWindow.IsMirrored"/>). Fix v1.0.99: mesmo motivo de <see cref="ScrollFraction"/>.</summary>
    public bool IsMirrored => RunOnUiThread(() => _window?.IsMirrored ?? false);

    /// <summary>
    /// Correção pós-entrega (v1.0.154, 2026-12-29, pedido do usuário "não está funcionando o
    /// controle pelo dashboard"): até aqui, TODO comando remoto de rolagem/manual
    /// (<see cref="StepScroll"/>/<see cref="JumpToStart"/>/<see cref="SetScrollFractionRemote"/>/
    /// <see cref="SetFontSizeRemote"/>) simplesmente IGNORA silenciosamente qualquer chamada quando
    /// <c>_window</c> é nulo (nenhuma tela de saída do Teleprompter aberta agora) — a requisição HTTP
    /// volta 200 OK do mesmo jeito (ver <see cref="PlaylistDashboardCoordinator"/>), porque não é bem
    /// um "erro", só não tem janela nenhuma pra aplicar o comando. Isso faz o controle remoto parecer
    /// quebrado (clica, nada acontece, nenhum erro aparece) quando na verdade a causa é mais simples:
    /// a tela do Teleprompter não está aberta nesse momento (ex.: nenhum monitor/NDI configurado em
    /// Configurações pro Teleprompter, ou o Deck fonte não tem texto carregado ainda). Exposto aqui
    /// pra dashboard poder MOSTRAR esse estado em vez de deixar o operador adivinhando (ver
    /// <c>PlaylistDashboardCoordinator.ToTeleprompterStateDto</c>/<c>app.js</c>).
    /// </summary>
    public bool IsOutputWindowOpen => RunOnUiThread(() => _window is not null);

    /// <summary>v1.0.159 — cronômetro visível na tela agora (ver <see cref="SetChronometerVisible"/>), pro dashboard refletir o estado de Ocultar/Exibir mesmo depois de um F5/reabrir a página.</summary>
    public bool IsChronometerVisible => _chronometerVisible;

    /// <summary>v1.0.159 — cronômetro tocando (true) ou pausado (false) agora.</summary>
    public bool IsChronometerRunning => _chronometerRunning;

    /// <summary>v1.0.159 — modo atual como string ("up"/"down") pra serializar fácil no DTO JSON, sem expor o enum C# direto na API.</summary>
    public string ChronometerMode => _chronometerMode == TeleprompterChronometerMode.CountDown ? "down" : "up";

    /// <summary>v1.0.159 — duração configurada do regressivo, em segundos (irrelevante no progressivo, mas sempre mandado pro dashboard conseguir mostrar/editar o campo mesmo trocando de modo).</summary>
    public double ChronometerDurationSeconds => _chronometerDuration.TotalSeconds;

    /// <summary>v1.0.159 — tempo decorrido desde o último Reiniciar, em segundos, sempre contando PRA CIMA independente do modo (ver <see cref="CurrentChronometerElapsed"/>) — o dashboard calcula o que mostrar (decorrido direto, ou duração-decorrido no regressivo) com os mesmos dois números que a própria janela de saída usa.</summary>
    public double ChronometerElapsedSeconds => RunOnUiThread(() => CurrentChronometerElapsed().TotalSeconds);

    /// <summary>v1.0.159 — tempos marcados por "Gravar" (lap), em segundos, na ordem em que foram gravados — lista zerada por <see cref="ChronometerReset"/>.</summary>
    public IReadOnlyList<double> ChronometerLapsSeconds => _chronometerLaps.Select(l => l.TotalSeconds).ToList();

    /// <summary>
    /// Fix v1.0.99 (2026-11-17) — marshala uma LEITURA (função com retorno) pra UI thread quando quem
    /// chama não é ela, e executa direto (sem Dispatcher nenhum) quando quem chama já É a UI thread —
    /// evita um <c>Dispatcher.Invoke</c> redundante nas chamadas de dentro da própria janela/ViewModel
    /// (ex.: o timer de sincronismo em <see cref="SyncMirrorStateIfChanged"/>, que já roda na UI
    /// thread). Mesmo princípio dos vários <c>Application.Current?.Dispatcher.Invoke</c> já usados
    /// neste arquivo pros MÉTODOS (que não precisam de valor de volta) — este é o equivalente pra
    /// PROPRIEDADES somente-leitura.
    /// </summary>
    private static T RunOnUiThread<T>(Func<T> read)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            return read();
        }

        return dispatcher.Invoke(read);
    }

    /// <summary>
    /// Sprint Controle-Remoto-TP, parte 2 (2026-11-17, pedido do usuário "2 segundos e muito,
    /// precisamos pensar outra alternativa" ao polling de 2s da dashboard web): disparado sempre que
    /// <see cref="IsManualOverride"/> ou <see cref="CurrentText"/> muda de verdade (nunca em chamadas
    /// que acabam sendo um no-op, ex.: <see cref="SetManualOverride"/> repetindo o mesmo estado) — o
    /// <c>PlaylistDashboardCoordinator</c> assina este evento uma única vez (construtor) e manda pro
    /// <c>PlaylistSseChannel</c> da rota <c>/api/teleprompter/stream</c>, pra dashboard ficar sabendo
    /// na hora, sem precisar perguntar de novo e de novo. Pode disparar em qualquer thread (ver
    /// <see cref="SetManualOverride"/>/<see cref="SetManualText"/>, chamados de uma thread de
    /// requisição HTTP, dentro de um <c>Dispatcher.Invoke</c> — então este evento também dispara na
    /// UI thread nesses casos); quem assina nunca deve tocar em nada de WPF aqui dentro, só
    /// serializar/mandar pela rede (ver <c>PlaylistDashboardCoordinator.OnTeleprompterStateChanged</c>).
    /// </summary>
    public event Action? StateChanged;

    private void RaiseStateChanged() => StateChanged?.Invoke();

    public TeleprompterViewModel(DeckViewModel deckA, DeckViewModel deckB, Action<string> onStatus)
    {
        _deckA = deckA ?? throw new ArgumentNullException(nameof(deckA));
        _deckB = deckB ?? throw new ArgumentNullException(nameof(deckB));
        _onStatus = onStatus ?? throw new ArgumentNullException(nameof(onStatus));

        _voiceEngine.ScriptPositionChanged += OnScriptPositionChanged;
        _voiceEngine.StatusChanged += OnVoiceStatusChanged;
    }

    /// <summary>
    /// Abre/fecha/reposiciona a janela de saída e liga/desliga/reconfigura o motor de voz — seguro
    /// chamar a qualquer momento (idempotente, mesmo princípio de <see cref="DeckViewModel.RefreshScreenOutputs"/>):
    /// só faz o trabalho pesado (religar microfone, reposicionar janela) quando algo relevante
    /// realmente mudou desde a última chamada.
    /// </summary>
    public void ApplySettings(TeleprompterSettingsSnapshot settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        _lastSettings = settings;
        _sourceDeckSetting = settings.SourceDeckSetting;

        RefreshWindow(settings);
        RefreshNdi(settings);
        RefreshVoiceEngine(settings);
    }

    /// <summary>
    /// Chamado pelo <c>MainViewModel</c> toda vez que uma Lauda é carregada num Deck (manual ou
    /// avanço automático, mesmos pontos que chamam <c>PlaylistViewModel.MarkLoadedInDeck</c>) — só
    /// tem efeito se <paramref name="deck"/> for o Deck fonte configurado (<see cref="ApplySettings"/>);
    /// carga no outro Deck é ignorada de propósito (decisão confirmada com o usuário: Deck fonte
    /// sempre fixo, nunca segue automaticamente "quem está no ar agora").
    /// </summary>
    public void NotifyDeckLoaded(DeckViewModel deck, string? tpText)
    {
        if (!ReferenceEquals(deck, ResolveSourceDeck()))
        {
            return;
        }

        _autoScriptText = tpText ?? string.Empty;

        if (_isManualOverride)
        {
            // Sprint Controle-Remoto-TP (2026-11-17): enquanto o controle manual estiver ligado (de
            // outro PC, via dashboard), o texto automático da Playlist/Lauda só fica guardado em
            // _autoScriptText pra quando o manual for desligado (ver SetManualOverride) — nunca
            // sobrescreve o que o produtor está controlando manualmente agora, mesmo que outra Lauda
            // seja carregada nesse meio tempo.
            return;
        }

        _currentScriptText = _autoScriptText;
        _window?.SetText(_currentScriptText);
        _voiceEngine.UpdateScript(_currentScriptText);
        RaiseStateChanged();
    }

    /// <summary>
    /// Sprint Controle-Remoto-TP (2026-11-17) — liga/desliga o controle manual remoto, chamado pelo
    /// <c>PlaylistDashboardCoordinator</c> (POST /api/teleprompter/manual da dashboard web), nunca
    /// por nenhuma tela da própria Cartucheira desktop (pedido explícito do usuário: controle de
    /// OUTRO computador). Idempotente (repetir o mesmo estado não faz nada). Decisão confirmada com
    /// o usuário: ligar o manual desliga o acompanhamento por voz junto, automaticamente, sem chave
    /// separada; desligar o manual restaura o texto automático mais recente (<see cref="_autoScriptText"/>)
    /// e religa a voz se a configuração salva pedir (<see cref="RefreshVoiceEngine"/>).
    ///
    /// <see cref="Application.Current"/>?.<c>Dispatcher.Invoke</c> envolvendo o corpo inteiro —
    /// achado AO IMPLEMENTAR a parte 2 desta sprint (canal SSE, 2026-11-17): este método é chamado
    /// pelo <c>PlaylistDashboardCoordinator</c> direto de uma thread de requisição HTTP em segundo
    /// plano (ver <c>PlaylistDashboardHost.ListenLoopAsync</c>/<c>Task.Run</c>), nunca da UI thread —
    /// mas toca em <see cref="_window"/> (<c>TeleprompterOutputWindow.SetText</c>, um objeto WPF só
    /// pode ser tocado pela thread que o criou) e, indiretamente, em <c>_onStatus</c> (atualiza uma
    /// propriedade vinculada por binding). Mesmo contrato de sempre deste projeto pra chamadas que
    /// chegam de fora da UI thread (ver <see cref="OnScriptPositionChanged"/>/
    /// <see cref="OnVoiceStatusChanged"/>) — <c>Invoke</c> (não <c>BeginInvoke</c>) de propósito:
    /// bloqueia a thread HTTP até a UI thread terminar, porque o chamador (<c>HandleSetTeleprompterManual</c>)
    /// precisa ler <see cref="IsManualOverride"/>/<see cref="CurrentText"/> JÁ atualizados pra montar
    /// a resposta HTTP.
    /// </summary>
    public void SetManualOverride(bool enabled)
    {
        Application.Current?.Dispatcher.Invoke(() =>
        {
            if (_isManualOverride == enabled)
            {
                return;
            }

            _isManualOverride = enabled;

            if (enabled)
            {
                _voiceEngine.Stop();
                _onStatus("Teleprompter: controle manual ligado (remoto) — acompanhamento automático da Playlist e por voz desligados até desligar o manual.");
            }
            else
            {
                _currentScriptText = _autoScriptText;
                _window?.SetText(_currentScriptText);
                _voiceEngine.UpdateScript(_currentScriptText);

                if (_lastSettings is not null)
                {
                    RefreshVoiceEngine(_lastSettings);
                }

                _onStatus("Teleprompter: controle manual desligado — voltou ao automático (Playlist/Lauda e voz, conforme Configurações).");
            }

            RaiseStateChanged();
        });
    }

    /// <summary>
    /// Sprint Controle-Remoto-TP (2026-11-17) — define o texto exibido manualmente, chamado pelo
    /// <c>PlaylistDashboardCoordinator</c> (POST /api/teleprompter/text). Só tem efeito se o
    /// controle manual estiver ligado (<see cref="SetManualOverride"/>) — ignorado de propósito fora
    /// desse estado, pra uma requisição atrasada/fora de ordem nunca sobrescrever o texto automático
    /// por engano. Mesmo <c>Dispatcher.Invoke</c> de <see cref="SetManualOverride"/> e pelo mesmo
    /// motivo — chamado de uma thread de requisição HTTP, toca em <see cref="_window"/>.
    /// </summary>
    public void SetManualText(string text)
    {
        Application.Current?.Dispatcher.Invoke(() =>
        {
            if (!_isManualOverride)
            {
                return;
            }

            _currentScriptText = text ?? string.Empty;
            _window?.SetText(_currentScriptText);
            RaiseStateChanged();
        });
    }

    /// <summary>
    /// Sprint Controle-Remoto-TP, parte 3 (2026-11-17, pedido do usuário "pesquise sobre software de
    /// tp e controles pra colocar nele pra poder controlar manual" — pesquisa confirmou Play/Pause
    /// com velocidade como o controle mais básico/universal de qualquer teleprompter remoto,
    /// RemoteCue/PromptSmart Pro/TeleCuePro) — liga/desliga a rolagem automática por TEMPO (não por
    /// voz nem Lauda), controlada pela dashboard web. Só tem efeito com o manual ligado (mesmo
    /// motivo de <see cref="SetManualText"/>: fora do manual é a Playlist/voz que decide a rolagem,
    /// nunca isto) — ignorado silenciosamente fora desse estado. Desligar o manual
    /// (<see cref="SetManualOverride"/>) também para isto automaticamente (via <see cref="StopAutoScrollTimer"/>
    /// chamado de dentro de <see cref="RefreshWindow"/>/<see cref="Dispose"/>), pra nunca ficar um
    /// Play rolando sozinho depois que o automático volta — ver <see cref="OnAutoScrollTick"/> pro
    /// auto-pause ao chegar no fim do texto.
    /// </summary>
    public void SetAutoScrollPlaying(bool playing)
    {
        Application.Current?.Dispatcher.Invoke(() =>
        {
            if (!_isManualOverride || _autoScrollPlaying == playing)
            {
                return;
            }

            _autoScrollPlaying = playing;

            if (playing)
            {
                StartAutoScrollTimer();
            }
            else
            {
                StopAutoScrollTimer();
            }

            RaiseStateChanged();
        });
    }

    /// <summary>Sprint Controle-Remoto-TP, parte 3 (2026-11-17) — troca a velocidade (1-10, ver <see cref="_autoScrollSpeed"/>); tem efeito mesmo com o Play pausado (só aplica no próximo tick, se/quando o Play for ligado) — sem gate de manual, trocar um número guardado não tem nenhum efeito colateral por si só. Fix v1.0.102: <paramref name="speed"/> é <c>double</c> agora (resolução 10x mais fina); comparação de "já é esse valor" usa uma tolerância pequena em vez de igualdade exata de double (double vindo de JSON/slider nunca bate byte a byte com o double guardado, mesmo representando "o mesmo número").</summary>
    public void SetAutoScrollSpeed(double speed)
    {
        Application.Current?.Dispatcher.Invoke(() =>
        {
            var clamped = Math.Clamp(speed, 1, 10);
            if (Math.Abs(_autoScrollSpeed - clamped) < 0.001)
            {
                return;
            }

            _autoScrollSpeed = clamped;
            RaiseStateChanged();
        });
    }

    /// <summary>Sprint Controle-Remoto-TP, parte 3 (2026-11-17) — passo manual pra cima (mesma ação da seta/roda do mouse locais, ver <see cref="TeleprompterOutputWindow.StepScrollUp"/>), só com o manual ligado.</summary>
    public void StepScrollUp() => StepScroll(up: true);

    /// <summary>Idem, passo manual pra baixo.</summary>
    public void StepScrollDown() => StepScroll(up: false);

    private void StepScroll(bool up)
    {
        Application.Current?.Dispatcher.Invoke(() =>
        {
            if (!_isManualOverride || _window is null)
            {
                return;
            }

            if (up)
            {
                _window.StepScrollUp();
            }
            else
            {
                _window.StepScrollDown();
            }

            RaiseStateChanged();
        });
    }

    /// <summary>Sprint Controle-Remoto-TP, parte 3 (2026-11-17) — volta pro início do texto (mesma ação da tecla Home local), só com o manual ligado.</summary>
    public void JumpToStart()
    {
        Application.Current?.Dispatcher.Invoke(() =>
        {
            if (!_isManualOverride || _window is null)
            {
                return;
            }

            _window.ScrollToStart();
            RaiseStateChanged();
        });
    }

    /// <summary>Sprint Controle-Remoto-TP, parte 3 (2026-11-17) — pula direto pra uma posição 0..1 do texto, usado pela barra arrastável (scrubber) do controle remoto, só com o manual ligado.</summary>
    public void SetScrollFractionRemote(double fraction)
    {
        Application.Current?.Dispatcher.Invoke(() =>
        {
            if (!_isManualOverride || _window is null)
            {
                return;
            }

            _window.SetScrollFraction(fraction);
            RaiseStateChanged();
        });
    }

    /// <summary>
    /// Correção pós-entrega (v1.0.154, 2026-12-29, pedido do usuário "o dashboard precisa controlar
    /// até o tamanho da fonte"): ajusta o tamanho de fonte da janela de saída direto pela dashboard
    /// web, POST /api/teleprompter/font-size — mesmo gate de sempre (só com o manual ligado e a
    /// janela já aberta, ver <see cref="IsOutputWindowOpen"/> pro operador saber por que não teve
    /// efeito quando não há janela). Mesmo clamp (12-500) de
    /// <see cref="TeleprompterSettingsViewModel.FontSizePt"/> — valor aplicado aqui é só EM TEMPO
    /// REAL na janela já aberta, nunca gravado em Configurações (trocar a fonte pela dashboard durante
    /// uma transmissão não deve mudar o padrão salvo, só o que está na tela agora).
    /// </summary>
    public void SetFontSizeRemote(double pointSize)
    {
        Application.Current?.Dispatcher.Invoke(() =>
        {
            if (!_isManualOverride || _window is null)
            {
                return;
            }

            _window.SetFontSize(Math.Clamp(pointSize, 12, 500));
            RaiseStateChanged();
        });
    }

    /// <summary>
    /// Sprint Controle-Remoto-TP, parte 3 (2026-11-17) — 1-10 pra pixels/segundo, linear (10px/s na
    /// velocidade 1, 145px/s na velocidade 10) — palpite honesto, sem nenhum precedente nesta base
    /// pra calibrar contra (ver comentário de <see cref="_autoScrollSpeed"/>).
    /// </summary>
    private static double PixelsPerSecondForSpeed(double speed) => 10 + ((speed - 1) * 15);

    /// <summary>Fix v1.0.100 (2026-11-17) — ver comentário completo em <see cref="_autoScrollStopwatch"/> sobre a troca do <see cref="DispatcherTimer"/> de intervalo fixo por <see cref="CompositionTarget.Rendering"/> + tempo real decorrido.</summary>
    private void StartAutoScrollTimer()
    {
        if (_autoScrollRenderingHandler is not null)
        {
            return;
        }

        _autoScrollStopwatch = Stopwatch.StartNew();
        _autoScrollRenderingHandler = (_, _) => OnAutoScrollRenderingTick();
        CompositionTarget.Rendering += _autoScrollRenderingHandler;
    }

    private void StopAutoScrollTimer()
    {
        if (_autoScrollRenderingHandler is null)
        {
            return;
        }

        CompositionTarget.Rendering -= _autoScrollRenderingHandler;
        _autoScrollRenderingHandler = null;
        _autoScrollStopwatch = null;
    }

    /// <summary>
    /// Chamado a cada quadro renderizado (<see cref="CompositionTarget.Rendering"/>) enquanto o Play
    /// automático remoto estiver ligado — avança a rolagem proporcionalmente ao tempo REAL decorrido
    /// desde o quadro anterior (<see cref="_autoScrollStopwatch"/>, ver comentário completo lá sobre o
    /// porquê desta troca, Fix v1.0.100), não mais um valor fixo por tick. Continua pausando
    /// automaticamente ao chegar no fim do texto (<see cref="TeleprompterOutputWindow.GetScrollFraction"/>
    /// em 1.0) — sem isso a rolagem ficaria "pendurada" no evento de Rendering pra sempre sem nenhum
    /// efeito visível depois do fim, e o Play remoto continuaria mostrando "tocando" mesmo parado de
    /// verdade. Chamar <see cref="SetAutoScrollPlaying"/> daqui dentro é seguro (sem deadlock):
    /// <see cref="CompositionTarget.Rendering"/> já dispara na UI thread, e <c>Dispatcher.Invoke</c>
    /// chamado da própria thread do Dispatcher executa imediatamente, sem bloquear nem esperar nada.
    /// </summary>
    private void OnAutoScrollRenderingTick()
    {
        if (_window is null || _autoScrollStopwatch is null)
        {
            return;
        }

        var elapsedSeconds = _autoScrollStopwatch.Elapsed.TotalSeconds;
        _autoScrollStopwatch.Restart();

        // Primeiro quadro depois de retomar de uma pausa longa (ex.: janela minimizada, debugger
        // parado) pode acumular um Elapsed grande demais — saturado em 250ms pra nunca dar um "salto"
        // visível grande no texto; perde-se no máximo um quadro de suavidade, nunca a posição real.
        var cappedSeconds = Math.Min(elapsedSeconds, 0.25);

        var pixelsThisFrame = PixelsPerSecondForSpeed(_autoScrollSpeed) * cappedSeconds;
        _window.AdvanceScrollByPixels(pixelsThisFrame);

        if (_window.GetScrollFraction() >= 1.0)
        {
            SetAutoScrollPlaying(false);
        }
    }

    /// <summary>
    /// v1.0.159 — mostra/esconde a faixa do cronômetro na tela do TP (<see cref="TeleprompterOutputWindow.SetChronometerVisible"/>),
    /// o "Ocultar/Exibir" da referência TPNews. Chamado pelo <c>PlaylistDashboardCoordinator</c>
    /// (POST /api/teleprompter/chronometer/visible). Não depende de <see cref="_isManualOverride"/> de
    /// propósito (ver comentário completo em <see cref="_chronometerVisible"/>). Empurra o texto atual
    /// pra janela ao exibir (senão ela mostraria "00:00:00" por um instante até o próximo tick do
    /// timer, se já havia tempo decorrido de antes).
    /// </summary>
    public void SetChronometerVisible(bool visible)
    {
        Application.Current?.Dispatcher.Invoke(() =>
        {
            if (_chronometerVisible == visible)
            {
                return;
            }

            _chronometerVisible = visible;
            _window?.SetChronometerVisible(visible);
            UpdateChronometerDisplay();
            RaiseStateChanged();
        });
    }

    /// <summary>v1.0.159 — troca entre progressivo/regressivo (ver <see cref="TeleprompterChronometerMode"/>), escolhido "na hora" pelo dashboard. Não reinicia nem pausa a contagem — só muda o que é MOSTRADO (decorrido direto, ou duração-decorrido), mesmo princípio de trocar o mostrador de um cronômetro físico sem resetar o mecanismo por dentro.</summary>
    public void SetChronometerMode(bool countDown)
    {
        Application.Current?.Dispatcher.Invoke(() =>
        {
            var mode = countDown ? TeleprompterChronometerMode.CountDown : TeleprompterChronometerMode.CountUp;
            if (_chronometerMode == mode)
            {
                return;
            }

            _chronometerMode = mode;
            UpdateChronometerDisplay();
            RaiseStateChanged();
        });
    }

    /// <summary>v1.0.159 — define a duração do regressivo, em segundos (campo da dashboard, ex.: "2:00" → 120). Limitado a 24h (86400s) só pra evitar um valor absurdo digitado errado — nenhum pedido do usuário por um teto específico.</summary>
    public void SetChronometerDuration(double seconds)
    {
        Application.Current?.Dispatcher.Invoke(() =>
        {
            _chronometerDuration = TimeSpan.FromSeconds(Math.Clamp(seconds, 0, 86_400));
            UpdateChronometerDisplay();
            RaiseStateChanged();
        });
    }

    /// <summary>v1.0.159 — "Play" da referência: retoma a contagem de onde parou (ou do zero, se nunca tocou/acabou de ser reiniciado). Idempotente (Play enquanto já toca não faz nada).</summary>
    public void ChronometerPlay()
    {
        Application.Current?.Dispatcher.Invoke(() =>
        {
            if (_chronometerRunning)
            {
                return;
            }

            _chronometerRunning = true;
            _chronometerStopwatch = Stopwatch.StartNew();
            StartChronometerTimer();
            RaiseStateChanged();
        });
    }

    /// <summary>v1.0.159 — "Stop" da referência: na prática uma PAUSA (guarda o tempo decorrido em <see cref="_chronometerAccumulated"/>, "Reiniciar" é quem zera de verdade) — mesmo comportamento de qualquer cronômetro de mão, inclusive o da própria referência TPNews (Stop não apaga o tempo mostrado, só para de contar).</summary>
    public void ChronometerStop()
    {
        Application.Current?.Dispatcher.Invoke(() =>
        {
            if (!_chronometerRunning)
            {
                return;
            }

            _chronometerAccumulated = CurrentChronometerElapsed();
            _chronometerStopwatch = null;
            _chronometerRunning = false;
            StopChronometerTimer();
            RaiseStateChanged();
        });
    }

    /// <summary>v1.0.159 — "Reiniciar" da referência: zera tempo acumulado e a lista de voltas. Continua tocando se já estava tocando (reinicia a contagem de novo do zero, sem precisar dar Play de novo) — mesmo comportamento de um cronômetro físico, cujo botão de reset não pausa sozinho.</summary>
    public void ChronometerReset()
    {
        Application.Current?.Dispatcher.Invoke(() =>
        {
            _chronometerAccumulated = TimeSpan.Zero;
            _chronometerStopwatch = _chronometerRunning ? Stopwatch.StartNew() : null;
            _chronometerLaps.Clear();
            UpdateChronometerDisplay();
            RaiseStateChanged();
        });
    }

    /// <summary>v1.0.159 — "Gravar" da referência (lap): marca o tempo decorrido AGORA numa lista, sem parar nem alterar a contagem — útil pro apresentador marcar quanto tempo um bloco específico levou sem perder a contagem total.</summary>
    public void ChronometerLap()
    {
        Application.Current?.Dispatcher.Invoke(() =>
        {
            _chronometerLaps.Add(CurrentChronometerElapsed());
            RaiseStateChanged();
        });
    }

    private TimeSpan CurrentChronometerElapsed() => _chronometerAccumulated + (_chronometerStopwatch?.Elapsed ?? TimeSpan.Zero);

    private static TimeSpan ChronometerMaxZero(TimeSpan value) => value < TimeSpan.Zero ? TimeSpan.Zero : value;

    /// <summary>v1.0.159 — formato HH:MM:SS sempre com as 3 partes (igual à referência "00:00:00"), usando <see cref="TimeSpan.TotalHours"/> truncado em vez de <see cref="TimeSpan.Hours"/> (que é só o COMPONENTE 0-23) — evita a hora "zerar" de volta sozinha se algum dia passar de 24h decorridas.</summary>
    private static string FormatChronometer(TimeSpan value)
    {
        var totalHours = (int)value.TotalHours;
        return $"{totalHours:00}:{value.Minutes:00}:{value.Seconds:00}";
    }

    /// <summary>v1.0.159 — recalcula o texto a mostrar (decorrido direto no progressivo, duração-decorrido travado em zero no regressivo) e manda pra janela de saída, se existir uma aberta agora.</summary>
    private void UpdateChronometerDisplay()
    {
        var elapsed = CurrentChronometerElapsed();
        var display = _chronometerMode == TeleprompterChronometerMode.CountDown
            ? ChronometerMaxZero(_chronometerDuration - elapsed)
            : elapsed;

        _window?.SetChronometerText(FormatChronometer(display));
    }

    /// <summary>v1.0.159 — timer próprio do cronômetro (não reaproveita <see cref="_scrollSyncTimer"/>: aquele só CHECA se algo mudou a cada 150ms; este precisa ATUALIZAR o número sozinho, sem nada externo mudar nada, então faz mais sentido como um timer dedicado, só vivo enquanto <see cref="_chronometerRunning"/> — ver <see cref="ChronometerPlay"/>/<see cref="ChronometerStop"/>).</summary>
    private void StartChronometerTimer()
    {
        if (_chronometerTimer is not null)
        {
            return;
        }

        _chronometerTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = ChronometerTickInterval };
        _chronometerTimer.Tick += (_, _) => OnChronometerTick();
        _chronometerTimer.Start();
    }

    private void StopChronometerTimer()
    {
        if (_chronometerTimer is null)
        {
            return;
        }

        _chronometerTimer.Stop();
        _chronometerTimer = null;
    }

    private void OnChronometerTick()
    {
        UpdateChronometerDisplay();
        RaiseStateChanged();
    }

    /// <summary>
    /// Sprint Controle-Remoto-TP, parte 3 (2026-11-17): liga junto com <see cref="_window"/> (ver
    /// <see cref="RefreshWindow"/>) — barato o bastante (só lê um double, nunca renderiza nada) pra
    /// ficar sempre rodando enquanto existir uma janela, independente do NDI/controle manual estarem
    /// ligados — é o que garante que o espelho da dashboard web acompanha QUALQUER rolagem (voz,
    /// teclado local, Play remoto, passo/arrasto remoto), não só as que já chamam
    /// <see cref="RaiseStateChanged"/> diretamente.
    /// </summary>
    private void StartScrollSyncTimer()
    {
        if (_scrollSyncTimer is not null)
        {
            return;
        }

        _lastKnownScrollFraction = _window?.GetScrollFraction() ?? 0;
        _scrollSyncTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = ScrollSyncInterval };
        _scrollSyncTimer.Tick += (_, _) => OnScrollSyncTick();
        _scrollSyncTimer.Start();
    }

    private void StopScrollSyncTimer()
    {
        if (_scrollSyncTimer is null)
        {
            return;
        }

        _scrollSyncTimer.Stop();
        _scrollSyncTimer = null;
    }

    private void OnScrollSyncTick()
    {
        var fraction = _window?.GetScrollFraction() ?? 0;
        if (Math.Abs(fraction - _lastKnownScrollFraction) <= 0.0005)
        {
            return;
        }

        _lastKnownScrollFraction = fraction;
        RaiseStateChanged();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _voiceEngine.ScriptPositionChanged -= OnScriptPositionChanged;
        _voiceEngine.StatusChanged -= OnVoiceStatusChanged;
        _voiceEngine.Dispose();

        StopNdi();
        StopAutoScrollTimer();
        StopScrollSyncTimer();
        StopChronometerTimer();

        _window?.Close();
        _window = null;
    }

    private DeckViewModel ResolveSourceDeck() => _sourceDeckSetting == TeleprompterSourceDeck.DeckA ? _deckA : _deckB;

    /// <summary>
    /// Mesma proteção de sempre (ver <see cref="DeckViewModel.RefreshScreenOutputs"/>): nunca abre
    /// a janela de Teleprompter no monitor onde roda alguma janela de verdade da própria Cartucheira
    /// agora (MainWindow, SettingsWindow etc.) — reaproveita
    /// <see cref="DeckViewModel.GetOperatorScreenDeviceNames"/>, mesma checagem, sem duplicar a
    /// lógica. Diferente de lá (vários monitores possíveis por Deck), aqui é no máximo UM monitor —
    /// só abre/fecha/reposiciona essa única janela.
    ///
    /// Sprint Teleprompter-NDI (2026-11-17): a janela deixou de existir só por causa de uma tela
    /// física escolhida — agora também existe (escondida, fora de qualquer monitor real, ver
    /// <see cref="TeleprompterOutputWindow.PositionOffScreen"/>) quando <see cref="TeleprompterSettingsSnapshot.NdiEnabled"/>
    /// está ligado, mesmo sem nenhuma tela escolhida/conectada — é exatamente o cenário que motivou
    /// o pedido ("ainda preciso colocar placa de vídeo com mais saídas [...] vamos colocar para o
    /// teleprompter gerar tb em ndi"): sem monitor físico sobrando, o NDI vira o único destino.
    /// Quando tela física E NDI estão ligados ao mesmo tempo, é a MESMA janela alimentando os dois —
    /// <see cref="RefreshNdi"/> (chamado depois deste método, ver <see cref="ApplySettings"/>) só
    /// lê o que já está desenhado aqui, nunca cria uma segunda janela.
    /// </summary>
    /// <summary>
    /// Sprint Telas-ID-Estável (2026-12-09): <paramref name="settings"/>.ScreenOutputDeviceName agora
    /// guarda <see cref="MonitorResolver.GetStableId"/> (não mais <c>Screen.DeviceName</c> cru), e a
    /// resolução pro monitor AO VIVO usa <see cref="MonitorResolver.TryFindCurrentScreen"/> em vez de
    /// comparar <c>Screen.DeviceName</c> direto — correção do "o monitor que é pra ser dele aparece
    /// no Windows, mas a função TP não encontra" relatado pelo usuário (o <c>\\.\DISPLAYn</c> salvo
    /// deixava de bater com o monitor físico certo depois de desligar/religar outra tela).
    /// </summary>
    private void RefreshWindow(TeleprompterSettingsSnapshot settings)
    {
        var operatorDeviceNames = DeckViewModel.GetOperatorScreenDeviceNames();
        var wantedDeviceName = settings.ScreenOutputDeviceName;

        if (wantedDeviceName is not null && operatorDeviceNames.Contains(wantedDeviceName))
        {
            _onStatus("Aviso: a tela marcada pro Teleprompter não foi aberta porque é a mesma tela onde a Cartucheira está sendo usada agora — isso evita travar sua tela. Escolha outra tela em Configurações → Teleprompter.");
            wantedDeviceName = null;
        }

        var targetScreen = wantedDeviceName is null
            ? null
            : MonitorResolver.TryFindCurrentScreen(wantedDeviceName);

        var needsWindow = targetScreen is not null || settings.NdiEnabled;

        if (!needsWindow)
        {
            // Nenhuma tela escolhida/conectada E NDI desligado — mesma "falha honesta" de sempre: a
            // seleção de tela continua salva, só não existe janela nenhuma aberta enquanto isso.
            // Sprint Controle-Remoto-TP, parte 3 (2026-11-17): sem janela não tem o que rolar nem o
            // que sincronizar — para os dois timers novos (autoscroll e scroll-sync) e reseta o
            // estado de "tocando", senão a dashboard remota ficaria mostrando Play ligado pra sempre
            // apontando pra uma janela que não existe mais.
            StopAutoScrollTimer();
            StopScrollSyncTimer();
            _autoScrollPlaying = false;
            _window?.Close();
            _window = null;
            return;
        }

        var wantedDeviceIdentity = targetScreen is not null ? MonitorResolver.GetStableId(targetScreen) : OffScreenDeviceMarker;

        // Correção pós-entrega (v1.0.150, 2026-12-27, diagnóstico — "ficou igual, mudou nada" nas
        // duas tentativas anteriores, v1.0.148 e v1.0.149, pro "preciso salvar duas vezes" E pra
        // tarja): em vez de arriscar mais uma correção às cegas sem conseguir testar numa tela de
        // verdade, esta versão só ACRESCENTA logs (aparecem no painel Logs do programa, mesmo painel
        // já usado na investigação do sumiço de fonte grande) pra descobrir o que está acontecendo de
        // verdade. Primeira hipótese testável: será que SALVAR Configurações está, por engano,
        // FECHANDO E CRIANDO UMA JANELA NOVA toda vez (em vez de só atualizar a mesma), o que
        // explicaria tanto a tela ficar em branco um instante (janela nova sempre começa "fria")
        // quanto nenhuma das correções de repintura/reaplicação ter feito diferença (elas mexem na
        // janela ATUAL, mas se uma janela SEMPRE NOVA é criada em seguida, não importa).
        _onStatus(_window is null
            ? $"Teleprompter [diagnóstico]: criando janela nova (nenhuma existia) — DeviceId alvo = \"{wantedDeviceIdentity}\"."
            : _window.DeviceName != wantedDeviceIdentity
                ? $"Teleprompter [diagnóstico]: RECRIANDO a janela — DeviceId da janela atual = \"{_window.DeviceName}\", DeviceId alvo = \"{wantedDeviceIdentity}\" (diferentes)."
                : $"Teleprompter [diagnóstico]: reaproveitando a mesma janela — DeviceId = \"{wantedDeviceIdentity}\" (igual em ambos).");

        if (_window is null || _window.DeviceName != wantedDeviceIdentity)
        {
            _window?.Close();
            _window = new TeleprompterOutputWindow(wantedDeviceIdentity);
            _window.Closed += (_, _) => _window = null;

            // Correção pós-entrega (v1.0.150, 2026-12-27, diagnóstico): encaminha os logs internos da
            // janela (ver TeleprompterOutputWindow.Diagnostics/PositionCueLine) pro mesmo painel Logs
            // do programa — sem isso o usuário não teria como ver esses números.
            _window.Diagnostics += message => _onStatus($"Teleprompter [diagnóstico]: {message}");

            _window.SetText(_currentScriptText);
            _window.Show();

            if (targetScreen is not null)
            {
                _window.PositionOnScreen(targetScreen);
            }
            else
            {
                _window.PositionOffScreen();
            }

            // Sprint Controle-Remoto-TP, parte 3 (2026-11-17): janela nova = start do timer de
            // sincronismo de rolagem (ver comentário de <see cref="_scrollSyncTimer"/>) — sem isso o
            // espelho da dashboard nunca saberia que a posição de leitura mudou.
            StartScrollSyncTimer();
        }

        ApplyWindowVisualSettings(settings, "1/2 síncrona");

        // Correção pós-entrega (v1.0.149, 2026-12-27, "ficou igual, tem que salvar duas vezes"): o
        // fix da v1.0.148 (ForceRepaint via RedrawWindow, nível Win32) NÃO resolveu: usuário testou e
        // confirmou que continua precisando salvar de novo. Pista importante, já percebida pelo
        // próprio usuário antes: "salvar de novo" já resolvia sozinho — ou seja, o que falta não é
        // "pedir ao Windows pra repintar a janela" (isso o RedrawWindow já fazia), é literalmente
        // chamar os MESMOS Set* de novo. A diferença entre isso funcionar numa segunda chamada e não
        // funcionar na primeira é que a segunda chamada (um segundo clique em Salvar) acontece num
        // ciclo SEPARADO do Dispatcher, depois que a primeira passagem de renderização (por software,
        // forçada desde a v1.0.146) já teve chance de rodar — ou seja, cada vez que o estado muda, o
        // WPF parece precisar de duas passagens de renderização pra aplicar de verdade em modo
        // SoftwareOnly, não só uma. Em vez de depender de um segundo clique acidental do usuário, agora
        // a MESMA aplicação de configurações é reagendada automaticamente pro Dispatcher (prioridade
        // Background — roda só depois que a passagem atual de layout/renderização já foi processada,
        // simulando exatamente um "segundo Salvar" automático, sem o usuário precisar perceber/fazer
        // nada). Investigação honesta: não achei fonte documentada confirmando esse comportamento
        // exato do WPF em SoftwareOnly — mas é a forma mais fiel de reproduzir automaticamente o que o
        // próprio usuário descobriu, na prática, que resolve.
        var windowForRetry = _window;
        windowForRetry.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (ReferenceEquals(_window, windowForRetry))
            {
                ApplyWindowVisualSettings(settings, "2/2 reagendada (Dispatcher)");
            }
            else
            {
                _onStatus("Teleprompter [diagnóstico]: passagem 2/2 cancelada — a janela mudou entre a 1ª e a 2ª passagem.");
            }
        }));
    }

    /// <summary>
    /// Aplica mirror/zoom/fonte/realce (ver <see cref="RefreshWindow"/>) e força a repintura — extraído
    /// num método próprio porque a v1.0.149 precisa chamar esta MESMA sequência duas vezes (uma
    /// síncrona, outra reagendada pro Dispatcher) pra contornar o "preciso salvar de novo" (ver
    /// comentário completo em <see cref="RefreshWindow"/>).
    /// </summary>
    /// <param name="passLabel">
    /// Correção pós-entrega (v1.0.150, 2026-12-27, diagnóstico — "ficou igual, mudou nada"): tanto o
    /// fix da v1.0.148 (ForceRepaint) quanto o da v1.0.149 (reaplicação automática) não mudaram nada
    /// no que o usuário via. Duas tentativas seguidas sem efeito nenhum sugerem que a hipótese de
    /// "precisa de uma segunda passagem de renderização" pode estar simplesmente ERRADA — mais uma correção às
    /// cegas sem conseguir testar numa tela de verdade arrisca continuar girando em círculo. Em vez
    /// disso, esta versão só ACRESCENTA um log (painel Logs do programa) com os valores de verdade
    /// aplicados em cada passagem (qual <paramref name="passLabel"/>, FontSize, Zoom, Mirror,
    /// Highlight) — se as DUAS passagens realmente rodarem com os MESMOS valores da Configuração atual
    /// e mesmo assim a tela continuar em branco, isso descarta de vez a teoria de "falta reaplicar",
    /// e aponta pra outra causa (ver também o log de criar/reaproveitar janela em
    /// <see cref="RefreshWindow"/>).
    /// </param>
    private void ApplyWindowVisualSettings(TeleprompterSettingsSnapshot settings, string passLabel)
    {
        if (_window is null)
        {
            _onStatus($"Teleprompter [diagnóstico]: passagem {passLabel} abortada — _window é nulo.");
            return;
        }

        _onStatus($"Teleprompter [diagnóstico]: passagem {passLabel} — FontSize={settings.FontSizePt} Zoom={settings.ZoomPercent}% Mirror={settings.MirrorMode} Highlight={settings.HighlightCurrentLine}.");

        _window.SetMirror(settings.MirrorMode);

        // Correção pós-entrega (v1.0.147, 2026-12-26): "Ampliação (%)" — ver comentário completo em
        // TeleprompterSettingsSnapshot.ZoomPercent e TeleprompterOutputWindow.SetZoom/ApplyRootTransform
        // (combina com SetMirror numa única ScaleTransform — a ordem entre as duas chamadas não
        // importa, cada uma recalcula a transform inteira usando os dois valores guardados).
        _window.SetZoom(settings.ZoomPercent);

        _window.SetFontSize(settings.FontSizePt);

        // Correção pós-entrega (v1.0.142, 2026-12-26): "Realçar a linha atual" — ver comentário
        // completo em TeleprompterSettingsSnapshot.HighlightCurrentLine e
        // TeleprompterOutputWindow.SetHighlightMode. Chamado DEPOIS de SetFontSize de propósito: a
        // faixa de destaque recalculada por SetHighlightMode depende do tamanho de fonte já aplicado.
        _window.SetHighlightMode(settings.HighlightCurrentLine);

        // v1.0.159 — pedido do usuário "colocar a função de cronômetro": sem isto, uma janela NOVA (ou
        // recriada — mudou de monitor, por exemplo, ver RefreshWindow) sempre nasceria com o cronômetro
        // escondido, mesmo que ele estivesse ligado no momento em que a janela antiga foi fechada —
        // reaplica o estado atual (_chronometerVisible/texto) do jeito igual a Mirror/Zoom/Fonte/Realce
        // acima, pra uma janela nova já nascer coerente com o que o dashboard mostra.
        _window.SetChronometerVisible(_chronometerVisible);
        UpdateChronometerDisplay();

        // Correção pós-entrega (v1.0.148, 2026-12-27): ver comentário completo em
        // TeleprompterOutputWindow.ForceRepaint — força a tela a repintar de verdade toda vez que
        // Configurações é salvo. Chamado por ÚLTIMO, depois de todos os Set* acima já terem sido
        // aplicados.
        _window.ForceRepaint();
    }

    /// <summary>
    /// Sprint Teleprompter-NDI (2026-11-17): liga/desliga/renomeia a fonte NDI do Teleprompter e o
    /// timer que a alimenta — chamado depois de <see cref="RefreshWindow"/> (ver
    /// <see cref="ApplySettings"/>), porque depende da janela já existir/estar no tamanho certo
    /// quando o primeiro quadro for renderizado. Diferente do <c>NdiSender</c> de cada Deck (criado
    /// uma única vez no construtor, "sempre quente" — ver comentário de
    /// <see cref="DeckViewModel"/>, limitação documentada de exigir reiniciar o programa pra
    /// renomear o canal), este é recriado dinamicamente aqui sempre que o nome mudar — este módulo é
    /// opt-in (o operador liga/desliga quando quiser), não existe desde a inicialização do programa
    /// como o de cada Deck.
    /// </summary>
    private void RefreshNdi(TeleprompterSettingsSnapshot settings)
    {
        if (!settings.NdiEnabled)
        {
            StopNdi();
            return;
        }

        var wantedName = ResolveNdiChannelName(settings.NdiChannelName);

        if (_ndiSender is null || _ndiChannelName != wantedName)
        {
            StopNdi();

            try
            {
                _ndiSender = new NdiSender(wantedName);
                _ndiChannelName = wantedName;
            }
            catch (Exception ex)
            {
                // Mesma falha honesta de sempre (ver construtor de DeckViewModel): DLL nativa
                // ausente/NDI Runtime não instalado não pode derrubar o Teleprompter — ele continua
                // funcionando normalmente (tela física, se houver, controle manual/voz), só sem
                // saída NDI.
                _ndiSender = null;
                _ndiChannelName = null;
                _onStatus($"Teleprompter: NDI indisponível ({ex.Message})");
                return;
            }
        }

        StartNdiTimer();
    }

    private static string ResolveNdiChannelName(string? configured) =>
        string.IsNullOrWhiteSpace(configured) ? "Teleprompter" : configured.Trim();

    private void StartNdiTimer()
    {
        if (_ndiTimer is not null)
        {
            return;
        }

        // DispatcherTimer (não System.Threading.Timer, diferente do timer de Arte de Fundo do
        // Deck) de propósito: cada tick precisa chamar TeleprompterOutputWindow.RenderToUyvy, que
        // usa RenderTargetBitmap.Render — operação WPF normal, só funciona na UI thread da própria
        // janela. DispatcherPriority.Background: não compete com entrada de teclado/mouse/pintura
        // da UI do operador, só roda quando a UI thread está livre.
        _ndiTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = NdiFrameInterval };
        _ndiTimer.Tick += (_, _) => SendNdiFrame();
        _ndiTimer.Start();
    }

    private void StopNdi()
    {
        if (_ndiTimer is not null)
        {
            _ndiTimer.Stop();
            _ndiTimer = null;
        }

        _ndiSender?.Dispose();
        _ndiSender = null;
        _ndiChannelName = null;
    }

    /// <summary>
    /// Chamado a cada tick do <see cref="_ndiTimer"/> (ver <see cref="StartNdiTimer"/>) — renderiza
    /// o quadro atual da janela e manda pro <see cref="_ndiSender"/>. Falha honesta em qualquer
    /// etapa (janela ainda sem layout, sendo fechada no mesmo instante etc.): só pula este quadro,
    /// nunca derruba o timer nem o Teleprompter.
    ///
    /// Buffer nativo NOVO a cada chamada (nunca reusado) — mesmo princípio já usado em
    /// <see cref="Ndi.NdiSender.SendAudioFrame"/> (ver comentário de classe completo de
    /// <c>Ndi.NdiSender</c> sobre os sete crashes reais que motivaram essa escolha do lado do
    /// áudio, e os dois dumps nativos reais — v1.0.70/v1.0.72 — do lado do vídeo quando um buffer
    /// ÚNICO reusado foi liberado sem sincronizar primeiro). <see cref="Ndi.NdiSender.SyncPendingVideoFrame"/>
    /// logo depois do <see cref="Ndi.NdiSender.SendFrame"/> força a SDK a terminar de ler ESTE
    /// ponteiro antes deste método liberar a memória no <c>finally</c> — sacrifica parte do ganho de
    /// performance da variante assíncrona (bloqueia brevemente aqui dentro), aceitável porque este
    /// tick roda só ~10x/s (<see cref="NdiFrameInterval"/>), não é um caminho quente como o vídeo
    /// real do Engine (até 60x/s) que motivou a variante assíncrona originalmente.
    /// </summary>
    private void SendNdiFrame()
    {
        if (_ndiSender is null)
        {
            return;
        }

        var frame = _window?.RenderToUyvy();
        if (frame is null)
        {
            return;
        }

        var (uyvy, width, height) = frame.Value;
        var strideBytes = width * 2;

        var nativeBuffer = Marshal.AllocHGlobal(uyvy.Length);
        try
        {
            Marshal.Copy(uyvy, 0, nativeBuffer, uyvy.Length);
            _ndiSender.SendFrame(nativeBuffer, width, height, strideBytes);
            _ndiSender.SyncPendingVideoFrame();
        }
        finally
        {
            Marshal.FreeHGlobal(nativeBuffer);
        }
    }

    /// <summary>
    /// Sprint Controle-Remoto-TP (2026-11-17): <see cref="_isManualOverride"/> checado ANTES de
    /// <see cref="TeleprompterSettingsSnapshot.VoiceTrackingEnabled"/> — garante a decisão
    /// confirmada com o usuário ("manual desliga a voz junto") nos dois pontos que chamam este
    /// método (<see cref="ApplySettings"/>, quando a Configuração é salva enquanto o manual já está
    /// ligado; e <see cref="SetManualOverride"/>, ao desligar o manual), sem duplicar a checagem.
    /// </summary>
    private void RefreshVoiceEngine(TeleprompterSettingsSnapshot settings)
    {
        _voiceEngine.Stop();

        if (_isManualOverride || !settings.VoiceTrackingEnabled)
        {
            return;
        }

        var (ok, error) = _voiceEngine.Start(settings.AudioInputDeviceId, _currentScriptText);
        if (!ok && error is not null)
        {
            _onStatus($"Teleprompter: {error}");
        }
    }

    /// <summary>Nasce na thread de captura do NAudio (ver <see cref="TeleprompterVoiceEngine.ScriptPositionChanged"/>) — marshala pra UI thread antes de tocar na janela, mesmo padrão de sempre deste projeto (ver <c>MainViewModel</c>, vários pontos com <c>Application.Current?.Dispatcher.Invoke</c>).</summary>
    private void OnScriptPositionChanged(object? sender, int charOffset)
    {
        Application.Current?.Dispatcher.Invoke(() => _window?.SetScriptPosition(charOffset));
    }

    /// <summary>Idem — status textual do motor de voz vira mensagem na barra de status de sempre do programa.</summary>
    private void OnVoiceStatusChanged(object? sender, string status)
    {
        Application.Current?.Dispatcher.Invoke(() => _onStatus($"Teleprompter: {status}"));
    }
}
