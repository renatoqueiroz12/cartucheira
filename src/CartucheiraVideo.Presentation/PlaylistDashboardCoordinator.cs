using System.IO;
using System.Text.Json;
using CartucheiraVideo.Api.PlaylistDashboard;
using CartucheiraVideo.Configuration;
using CartucheiraVideo.Infrastructure.Playlist;

namespace CartucheiraVideo.Presentation;

/// <summary>
/// Liga o <see cref="PlaylistDashboardHost"/> (Api, fala só HTTP puro) ao controle remoto AO VIVO
/// (Teleprompter/GC) — Sprint Playlist-Dashboard (2026-11-14, ver
/// arquitetura/playlist-modulo-roteiro.md) pro histórico completo até a Sprint Separação-Sistema-
/// Player.
///
/// **Sprint Separação-Sistema-Player (2026-12-07, pedido do usuário "precisaria dividir esse
/// software [...] ter o sistema rodando independente da cartucheira")**: até aqui esta classe
/// também hospedava a Programação inteira (login/usuários/Playlist de vídeo/Vinhetas/Trilhas) — a
/// PARTE QUE DEPENDE DE ALGO VIVO SÓ DENTRO DO PROCESSO DA CARTUCHEIRA (<see cref="_teleprompter"/>/
/// <see cref="_gc"/>, instâncias que manipulam rolagem de texto em tempo real e disparo de Título no
/// vMix) é a ÚNICA que continua aqui. A Programação (que só toca em arquivo JSON em disco, sem
/// precisar de nenhum processo vivo) foi PORTADA pro `CartucheiraVideo.SystemHost` (Serviço do
/// Windows novo, ver <c>SystemHost.SystemDashboardCoordinator</c>) — confirmado com o usuário
/// (AskUserQuestion: "Serviço do Windows (Recomendado)") que continua de pé mesmo com a Cartucheira
/// fechada, resolvendo o sintoma relatado ("se fecha o player [...] o sistema que se acessa web
/// fecha").
///
/// Esta classe passou a hospedar seu PRÓPRIO <see cref="PlaylistDashboardHost"/>, numa porta
/// separada (<see cref="PlaylistSettingsSnapshot.LiveRemotePort"/>, diferente de
/// <see cref="PlaylistSettingsSnapshot.DashboardPort"/> — agora responsabilidade do SystemHost) —
/// que SEMPRE sobe junto com a Cartucheira (diferente da Programação, que fica desligada até o
/// Admin configurar uma pasta raiz): não existe show ao vivo sem o player aberto, então não faz
/// sentido condicionar Teleprompter/GC a nenhuma pasta raiz de Playlist configurada ou não.
///
/// **Login próprio, duplicado de propósito**: cada <see cref="PlaylistDashboardHost"/> guarda sua
/// sessão em memória, independente de qualquer outro (ver comentário de classe do Host) — como esta
/// porta é FISICAMENTE outro servidor HTTP, não dá pra reaproveitar a sessão aberta na dashboard de
/// Programação (porta do SystemHost). Por isso esta classe registra seu PRÓPRIO
/// <see cref="HandleLogin"/>/<see cref="HandleMe"/>, lendo o MESMO <c>users.json</c> de sempre (via
/// <c>Infrastructure.Playlist.UserStore</c>, mesma pasta raiz de <see cref="PlaylistSettingsSnapshot.RootFolder"/>)
/// — qualquer usuário cadastrado continua logando com a mesma senha nos dois lugares, só precisa
/// fazer login duas vezes (uma por porta/página) nesta primeira fase. Sem checagem de
/// <c>IsAdmin</c>/Programa nenhuma nas rotas de Teleprompter/GC (ver comentário de cada uma) — só
/// exige ALGUM login válido, mesmo critério de antes desta sprint.
///
/// Nunca lança: qualquer exceção ao processar uma rota vira resposta HTTP 500 com a mensagem, mesma
/// defesa de sempre neste projeto.
/// </summary>
public sealed class PlaylistDashboardCoordinator : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private readonly Action<string> _onStatus;
    private readonly ViewModels.TeleprompterViewModel _teleprompter;

    /// <summary>Sprint GC (2026-11-17) — ver comentário completo em <see cref="ViewModels.GcViewModel"/>; referência direta igual <see cref="_teleprompter"/>, mesmo motivo.</summary>
    private readonly ViewModels.GcViewModel _gc;

    /// <summary>Sprint GC (2026-11-17) — lista de campos do mockup configurável (Configurações → GC), lida de novo a cada requisição, nunca cacheada.</summary>
    private readonly Func<IReadOnlyList<GcFieldLayout>> _getGcFieldLayout;

    private PlaylistDashboardHost? _host;

    /// <summary>Pasta raiz da Playlist (só pra resolver <c>users.json</c> do login deste host — ver comentário de classe) capturada no último <see cref="ApplySettings"/>.</summary>
    private string? _usersRootFolder;

    private PlaylistSseChannel? _teleprompterSseChannel;

    /// <summary>Sprint GC (2026-11-17) — mesmo papel/mesmo motivo de <see cref="_teleprompterSseChannel"/>, canal próprio da rota <c>GET /api/gc/stream</c>.</summary>
    private PlaylistSseChannel? _gcSseChannel;

    /// <summary>
    /// <paramref name="teleprompter"/>/<paramref name="gc"/> — referência DIRETA (não um callback):
    /// as duas instâncias são construídas uma única vez pelo <c>MainViewModel</c> e vivem durante
    /// todo o programa, mesmo princípio de <c>DeckA</c>/<c>DeckB</c> serem passados direto pra
    /// outros construtores desta base. <paramref name="getGcFieldLayout"/> — lido de novo a cada
    /// requisição (nunca cacheado), reflete qualquer edição salva em Configurações → GC sem
    /// precisar reiniciar este servidor.
    /// </summary>
    public PlaylistDashboardCoordinator(
        Action<string> onStatus,
        ViewModels.TeleprompterViewModel teleprompter,
        ViewModels.GcViewModel gc,
        Func<IReadOnlyList<GcFieldLayout>> getGcFieldLayout)
    {
        _onStatus = onStatus ?? throw new ArgumentNullException(nameof(onStatus));
        _teleprompter = teleprompter ?? throw new ArgumentNullException(nameof(teleprompter));
        _gc = gc ?? throw new ArgumentNullException(nameof(gc));
        _getGcFieldLayout = getGcFieldLayout ?? throw new ArgumentNullException(nameof(getGcFieldLayout));

        // Sprint Controle-Remoto-TP, parte 2 (2026-11-17): assinado uma única vez aqui (a instância
        // de _teleprompter nunca troca durante a vida do programa — ver comentário do parâmetro
        // acima) em vez de a cada ApplySettings, que só recria _host/_teleprompterSseChannel.
        _teleprompter.StateChanged += OnTeleprompterStateChanged;

        // Sprint GC (2026-11-17): mesmo princípio acima, pro módulo GC.
        _gc.StateChanged += OnGcStateChanged;
    }

    /// <summary>
    /// Sobe (ou resobe, se já estava rodando numa porta diferente) o servidor do controle remoto ao
    /// vivo com a configuração atual. Chamado uma vez na construção do <c>MainViewModel</c> e de
    /// novo sempre que Configurações → Playlist é salvo. Nunca lança — falha vira só uma linha no
    /// Logs, a Cartucheira continua funcionando normalmente sem o controle remoto.
    ///
    /// Sprint Separação-Sistema-Player (2026-12-07): diferente de antes, SEMPRE sobe (nunca
    /// condicionado a <see cref="PlaylistSettingsSnapshot.RootFolder"/> configurado) — Teleprompter/GC
    /// não precisam de nenhuma pasta raiz de Playlist pra funcionar, só de login válido (ver
    /// comentário de classe sobre <see cref="_usersRootFolder"/>, usado só pelo login).
    /// </summary>
    public void ApplySettings(PlaylistSettingsSnapshot settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        _host?.Dispose();
        _host = null;
        _teleprompterSseChannel = null; // Dispose() do _host acima já fechou as conexões deste canal.
        _gcSseChannel = null; // idem, Sprint GC (2026-11-17).
        _usersRootFolder = settings.RootFolder;

        var webRoot = Path.Combine(AppContext.BaseDirectory, "PlaylistDashboardWebRoot");
        var host = new PlaylistDashboardHost(settings.LiveRemotePort, webRoot);

        host.RegisterLoginRoute("POST", "/api/auth/login", body => HandleLogin(_usersRootFolder, body));
        host.RegisterLogoutRoute("POST", "/api/auth/logout");
        host.RegisterApiRoute("GET", "/api/auth/me", (_, _, user) => HandleMe(user));

        // Sprint Controle-Remoto-TP (2026-11-17): sem checagem de IsAdmin/HasAccessToProgram de
        // propósito — ver comentário de classe completo sobre essa escolha.
        host.RegisterApiRoute("GET", "/api/teleprompter/state", (_, _, _) => HandleGetTeleprompterState());
        host.RegisterApiRoute("POST", "/api/teleprompter/manual", (_, body, _) => HandleSetTeleprompterManual(body));
        host.RegisterApiRoute("POST", "/api/teleprompter/text", (_, body, _) => HandleSetTeleprompterText(body));

        // Sprint Controle-Remoto-TP, parte 3 (2026-11-17) — cinco rotas do espelho de rolagem
        // (texto+posição) e os controles Play/Pause+velocidade/passo/início. Mesmo critério de
        // acesso das três rotas da parte 1 (sem IsAdmin/HasAccessToProgram).
        host.RegisterApiRoute("POST", "/api/teleprompter/scroll-step", (_, body, _) => HandleTeleprompterScrollStep(body));
        host.RegisterApiRoute("POST", "/api/teleprompter/scroll-to", (_, body, _) => HandleTeleprompterScrollTo(body));
        host.RegisterApiRoute("POST", "/api/teleprompter/jump-start", (_, _, _) => HandleTeleprompterJumpStart());
        host.RegisterApiRoute("POST", "/api/teleprompter/autoscroll/play", (_, body, _) => HandleTeleprompterAutoScrollPlay(body));
        host.RegisterApiRoute("POST", "/api/teleprompter/autoscroll/speed", (_, body, _) => HandleTeleprompterAutoScrollSpeed(body));

        // Correção pós-entrega (v1.0.154, 2026-12-29, pedido do usuário "o dashboard precisa
        // controlar até o tamanho da fonte"): nova rota, mesmo critério de acesso das outras.
        host.RegisterApiRoute("POST", "/api/teleprompter/font-size", (_, body, _) => HandleTeleprompterSetFontSize(body));

        // v1.0.159 — pedido do usuário "colocar a função de cronômetro, acionando pelo dashboard [...]
        // tudo igual à referência (inclui Gravar/lap)": sete rotas novas, mesmo critério de acesso de
        // todas as outras desta sprint (sem IsAdmin/HasAccessToProgram) — Ocultar/Exibir, modo
        // progressivo/regressivo, duração do regressivo, e os quatro controles (Play/Stop/Gravar/
        // Reiniciar). Todas devolvem o mesmo TeleprompterStateDto completo das outras rotas, mesmo
        // padrão de sempre (a dashboard nunca precisa dar um GET extra depois de um POST).
        host.RegisterApiRoute("POST", "/api/teleprompter/chronometer/visible", (_, body, _) => HandleTeleprompterChronometerVisible(body));
        host.RegisterApiRoute("POST", "/api/teleprompter/chronometer/mode", (_, body, _) => HandleTeleprompterChronometerMode(body));
        host.RegisterApiRoute("POST", "/api/teleprompter/chronometer/duration", (_, body, _) => HandleTeleprompterChronometerDuration(body));
        host.RegisterApiRoute("POST", "/api/teleprompter/chronometer/play", (_, _, _) => HandleTeleprompterChronometerPlay());
        host.RegisterApiRoute("POST", "/api/teleprompter/chronometer/stop", (_, _, _) => HandleTeleprompterChronometerStop());
        host.RegisterApiRoute("POST", "/api/teleprompter/chronometer/reset", (_, _, _) => HandleTeleprompterChronometerReset());
        host.RegisterApiRoute("POST", "/api/teleprompter/chronometer/lap", (_, _, _) => HandleTeleprompterChronometerLap());

        // Sprint Controle-Remoto-TP, parte 2 (2026-11-17): canal de push em vez da dashboard ter que
        // perguntar de novo e de novo. GET /api/teleprompter/state acima continua existindo — é o
        // que a dashboard usa pra pegar o estado inicial ao abrir a view, antes do EventSource
        // conectar.
        var teleprompterSseChannel = host.RegisterSseRoute("GET", "/api/teleprompter/stream");

        // Sprint GC (2026-11-17) — mesmo critério de acesso (sem IsAdmin/HasAccessToProgram) do
        // Teleprompter: o GC é por estúdio, não por Programa.
        host.RegisterApiRoute("GET", "/api/gc/state", (_, _, _) => HandleGetGcState());
        host.RegisterApiRoute("GET", "/api/gc/layout", (_, _, _) => HandleGetGcLayout());
        host.RegisterApiRoute("POST", "/api/gc/manual", (_, body, _) => HandleSetGcManual(body));
        host.RegisterApiRoute("POST", "/api/gc/fields", (_, body, _) => HandleSetGcFields(body));
        var gcSseChannel = host.RegisterSseRoute("GET", "/api/gc/stream");

        var result = host.Start();
        if (result.Succeeded)
        {
            _host = host;
            _teleprompterSseChannel = teleprompterSseChannel;
            _gcSseChannel = gcSseChannel;
            _onStatus($"Controle remoto ao vivo (Teleprompter/GC): disponível na rede local na porta {result.Port}.");
        }
        else
        {
            host.Dispose();
            _teleprompterSseChannel = null;
            _gcSseChannel = null;
            _onStatus($"Controle remoto ao vivo (Teleprompter/GC): não consegui abrir — {result.ErrorMessage}");
        }
    }

    /// <summary>
    /// Sprint Controle-Remoto-TP, parte 2 (2026-11-17) — assinado em <see cref="_teleprompter"/>.
    /// <c>StateChanged</c> (ver construtor). Nunca toca em nada de WPF (o evento pode disparar numa
    /// thread de requisição HTTP OU na UI thread, dependendo de quem mudou o estado) — só serializa
    /// dois valores primitivos e escreve bytes num socket, seguro de qualquer thread.
    /// </summary>
    private void OnTeleprompterStateChanged()
    {
        _teleprompterSseChannel?.Broadcast("state", JsonSerializer.Serialize(ToTeleprompterStateDto(), JsonOptions));
    }

    /// <summary>Sprint GC (2026-11-17) — mesmo papel de <see cref="OnTeleprompterStateChanged"/>, assinado em <see cref="_gc"/>.<c>StateChanged</c> no construtor.</summary>
    private void OnGcStateChanged()
    {
        _gcSseChannel?.Broadcast("state", JsonSerializer.Serialize(ToGcStateDto(), JsonOptions));
    }

    /// <summary>
    /// Sprint Separação-Sistema-Player (2026-12-07) — login PRÓPRIO desta porta (ver comentário de
    /// classe sobre o porquê de não reaproveitar a sessão da Programação). Mesma lógica/mensagens de
    /// sempre (<c>UserStore.VerifyCredentials</c>); <paramref name="rootFolder"/> nulo/vazio (Playlist
    /// nunca configurada) simplesmente nunca encontra <c>users.json</c> — login sempre falha com a
    /// mesma mensagem genérica de usuário/senha incorretos, nunca uma exceção.
    /// </summary>
    private static PlaylistLoginAttemptResult HandleLogin(string? rootFolder, string? body)
    {
        LoginRequest? request;
        try
        {
            request = string.IsNullOrWhiteSpace(body) ? null : JsonSerializer.Deserialize<LoginRequest>(body, JsonOptions);
        }
        catch (JsonException)
        {
            return PlaylistLoginAttemptResult.Failure(PlaylistDashboardResponse.PlainTextError(400, "corpo da requisição inválido (esperado JSON com \"username\" e \"password\")."));
        }

        if (request is null || string.IsNullOrWhiteSpace(request.Username) || string.IsNullOrWhiteSpace(request.Password))
        {
            return PlaylistLoginAttemptResult.Failure(PlaylistDashboardResponse.PlainTextError(400, "usuário e senha são obrigatórios."));
        }

        if (string.IsNullOrWhiteSpace(rootFolder))
        {
            return PlaylistLoginAttemptResult.Failure(PlaylistDashboardResponse.PlainTextError(401, "usuário ou senha incorretos."));
        }

        var (ok, error, user) = UserStore.VerifyCredentials(rootFolder, request.Username, request.Password);
        if (!ok || user is null)
        {
            return PlaylistLoginAttemptResult.Failure(PlaylistDashboardResponse.PlainTextError(401, error ?? "usuário ou senha incorretos."));
        }

        var authenticated = new AuthenticatedDashboardUser(user.Id, user.Username, user.IsAdmin, user.AllowedProgramIds);
        var response = PlaylistDashboardResponse.Json(JsonSerializer.Serialize(ToAuthUserDto(authenticated), JsonOptions));
        return PlaylistLoginAttemptResult.Success(response, authenticated);
    }

    private static PlaylistDashboardResponse HandleMe(AuthenticatedDashboardUser user) =>
        PlaylistDashboardResponse.Json(JsonSerializer.Serialize(ToAuthUserDto(user), JsonOptions));

    private static AuthUserDto ToAuthUserDto(AuthenticatedDashboardUser user) => new(user.Id, user.Username, user.IsAdmin, user.AllowedProgramIds);

    /// <summary>Sprint Controle-Remoto-TP (2026-11-17) — GET /api/teleprompter/state: pra tela remota saber se o manual está ligado e o que está exibido agora (automático ou manual), tanto ao abrir a página quanto no polling periódico (ver app.js).</summary>
    private PlaylistDashboardResponse HandleGetTeleprompterState() =>
        PlaylistDashboardResponse.Json(JsonSerializer.Serialize(ToTeleprompterStateDto(), JsonOptions));

    private TeleprompterStateDto ToTeleprompterStateDto() => new(
        _teleprompter.IsManualOverride,
        _teleprompter.CurrentText,
        _teleprompter.ScrollFraction,
        _teleprompter.IsAutoScrollPlaying,
        _teleprompter.AutoScrollSpeed,
        _teleprompter.FontSizePt,
        _teleprompter.IsMirrored,
        _teleprompter.IsOutputWindowOpen,
        _teleprompter.IsChronometerVisible,
        _teleprompter.IsChronometerRunning,
        _teleprompter.ChronometerMode,
        _teleprompter.ChronometerDurationSeconds,
        _teleprompter.ChronometerElapsedSeconds,
        _teleprompter.ChronometerLapsSeconds);

    /// <summary>Sprint Controle-Remoto-TP (2026-11-17) — POST /api/teleprompter/manual: liga/desliga o controle manual remoto (ver <see cref="ViewModels.TeleprompterViewModel.SetManualOverride"/> pro efeito completo, incluindo desligar a voz junto ao ligar).</summary>
    private PlaylistDashboardResponse HandleSetTeleprompterManual(string? body)
    {
        SetTeleprompterManualRequest? request;
        try
        {
            request = string.IsNullOrWhiteSpace(body) ? null : JsonSerializer.Deserialize<SetTeleprompterManualRequest>(body, JsonOptions);
        }
        catch (JsonException)
        {
            return PlaylistDashboardResponse.PlainTextError(400, "corpo da requisição inválido (esperado JSON com \"enabled\").");
        }

        if (request is null)
        {
            return PlaylistDashboardResponse.PlainTextError(400, "\"enabled\" é obrigatório (true/false).");
        }

        _teleprompter.SetManualOverride(request.Enabled);
        return PlaylistDashboardResponse.Json(JsonSerializer.Serialize(ToTeleprompterStateDto(), JsonOptions));
    }

    /// <summary>
    /// Sprint Controle-Remoto-TP (2026-11-17) — POST /api/teleprompter/text: define o texto exibido
    /// manualmente. Só tem efeito com o manual já ligado (ver <see cref="ViewModels.TeleprompterViewModel.SetManualText"/>);
    /// aqui devolve 409 nesse caso em vez de aceitar silenciosamente, pra tela remota avisar o
    /// produtor em vez de parecer que salvou e não fez nada.
    /// </summary>
    private PlaylistDashboardResponse HandleSetTeleprompterText(string? body)
    {
        SetTeleprompterTextRequest? request;
        try
        {
            request = string.IsNullOrWhiteSpace(body) ? null : JsonSerializer.Deserialize<SetTeleprompterTextRequest>(body, JsonOptions);
        }
        catch (JsonException)
        {
            return PlaylistDashboardResponse.PlainTextError(400, "corpo da requisição inválido (esperado JSON com \"text\").");
        }

        if (request is null)
        {
            return PlaylistDashboardResponse.PlainTextError(400, "\"text\" é obrigatório (pode ser \"\" pra limpar).");
        }

        if (!_teleprompter.IsManualOverride)
        {
            return PlaylistDashboardResponse.PlainTextError(409, "ligue o controle manual antes de mandar texto (POST /api/teleprompter/manual com \"enabled\": true).");
        }

        _teleprompter.SetManualText(request.Text ?? string.Empty);
        return PlaylistDashboardResponse.Json(JsonSerializer.Serialize(ToTeleprompterStateDto(), JsonOptions));
    }

    /// <summary>
    /// Sprint Controle-Remoto-TP, parte 3 (2026-11-17) — POST /api/teleprompter/scroll-step: passo
    /// manual (seta pra cima/baixo), equivalente remoto da tecla local (ver
    /// <see cref="ViewModels.TeleprompterViewModel.StepScrollUp"/>/<c>StepScrollDown</c>, que já
    /// ignoram silenciosamente fora do manual — esta rota nunca devolve 409 por isso, igual
    /// <see cref="HandleSetTeleprompterManual"/>).
    /// </summary>
    private PlaylistDashboardResponse HandleTeleprompterScrollStep(string? body)
    {
        ScrollStepRequest? request;
        try
        {
            request = string.IsNullOrWhiteSpace(body) ? null : JsonSerializer.Deserialize<ScrollStepRequest>(body, JsonOptions);
        }
        catch (JsonException)
        {
            return PlaylistDashboardResponse.PlainTextError(400, "corpo da requisição inválido (esperado JSON com \"direction\": \"up\"|\"down\").");
        }

        if (request is null || (request.Direction != "up" && request.Direction != "down"))
        {
            return PlaylistDashboardResponse.PlainTextError(400, "\"direction\" é obrigatório (\"up\" ou \"down\").");
        }

        if (request.Direction == "up")
        {
            _teleprompter.StepScrollUp();
        }
        else
        {
            _teleprompter.StepScrollDown();
        }

        return PlaylistDashboardResponse.Json(JsonSerializer.Serialize(ToTeleprompterStateDto(), JsonOptions));
    }

    /// <summary>Sprint Controle-Remoto-TP, parte 3 (2026-11-17) — POST /api/teleprompter/scroll-to: pula direto pra uma fração 0..1 do texto (barra arrastável/scrubber do espelho remoto).</summary>
    private PlaylistDashboardResponse HandleTeleprompterScrollTo(string? body)
    {
        ScrollToRequest? request;
        try
        {
            request = string.IsNullOrWhiteSpace(body) ? null : JsonSerializer.Deserialize<ScrollToRequest>(body, JsonOptions);
        }
        catch (JsonException)
        {
            return PlaylistDashboardResponse.PlainTextError(400, "corpo da requisição inválido (esperado JSON com \"fraction\": número de 0 a 1).");
        }

        if (request is null)
        {
            return PlaylistDashboardResponse.PlainTextError(400, "\"fraction\" é obrigatório (número de 0 a 1).");
        }

        _teleprompter.SetScrollFractionRemote(request.Fraction);
        return PlaylistDashboardResponse.Json(JsonSerializer.Serialize(ToTeleprompterStateDto(), JsonOptions));
    }

    /// <summary>Sprint Controle-Remoto-TP, parte 3 (2026-11-17) — POST /api/teleprompter/jump-start (sem corpo): volta pro início do texto, equivalente remoto da tecla Home local.</summary>
    private PlaylistDashboardResponse HandleTeleprompterJumpStart()
    {
        _teleprompter.JumpToStart();
        return PlaylistDashboardResponse.Json(JsonSerializer.Serialize(ToTeleprompterStateDto(), JsonOptions));
    }

    /// <summary>
    /// Sprint Controle-Remoto-TP, parte 3 (2026-11-17) — POST /api/teleprompter/autoscroll/play:
    /// liga/desliga a rolagem automática por tempo (ver
    /// <see cref="ViewModels.TeleprompterViewModel.SetAutoScrollPlaying"/>).
    /// </summary>
    private PlaylistDashboardResponse HandleTeleprompterAutoScrollPlay(string? body)
    {
        AutoScrollPlayRequest? request;
        try
        {
            request = string.IsNullOrWhiteSpace(body) ? null : JsonSerializer.Deserialize<AutoScrollPlayRequest>(body, JsonOptions);
        }
        catch (JsonException)
        {
            return PlaylistDashboardResponse.PlainTextError(400, "corpo da requisição inválido (esperado JSON com \"playing\").");
        }

        if (request is null)
        {
            return PlaylistDashboardResponse.PlainTextError(400, "\"playing\" é obrigatório (true/false).");
        }

        _teleprompter.SetAutoScrollPlaying(request.Playing);
        return PlaylistDashboardResponse.Json(JsonSerializer.Serialize(ToTeleprompterStateDto(), JsonOptions));
    }

    /// <summary>Sprint Controle-Remoto-TP, parte 3 (2026-11-17) — POST /api/teleprompter/autoscroll/speed: troca a velocidade (escala 1-10, ver comentário de <c>TeleprompterViewModel._autoScrollSpeed</c> sobre a escolha dessa escala em vez de palavras-por-minuto).</summary>
    private PlaylistDashboardResponse HandleTeleprompterAutoScrollSpeed(string? body)
    {
        AutoScrollSpeedRequest? request;
        try
        {
            request = string.IsNullOrWhiteSpace(body) ? null : JsonSerializer.Deserialize<AutoScrollSpeedRequest>(body, JsonOptions);
        }
        catch (JsonException)
        {
            return PlaylistDashboardResponse.PlainTextError(400, "corpo da requisição inválido (esperado JSON com \"speed\": número de 1 a 10).");
        }

        if (request is null)
        {
            return PlaylistDashboardResponse.PlainTextError(400, "\"speed\" é obrigatório (número de 1 a 10).");
        }

        _teleprompter.SetAutoScrollSpeed(request.Speed);
        return PlaylistDashboardResponse.Json(JsonSerializer.Serialize(ToTeleprompterStateDto(), JsonOptions));
    }

    /// <summary>
    /// Correção pós-entrega (v1.0.154, 2026-12-29, pedido do usuário "o dashboard precisa controlar
    /// até o tamanho da fonte"): POST /api/teleprompter/font-size — ajusta o tamanho de fonte da
    /// janela de saída em tempo real (ver <see cref="ViewModels.TeleprompterViewModel.SetFontSizeRemote"/>
    /// pro clamp/gate completos). Nunca devolve 409 fora do manual, mesmo critério das outras rotas de
    /// controle desta sprint — ver <see cref="HandleSetTeleprompterManual"/>.
    /// </summary>
    private PlaylistDashboardResponse HandleTeleprompterSetFontSize(string? body)
    {
        SetFontSizeRequest? request;
        try
        {
            request = string.IsNullOrWhiteSpace(body) ? null : JsonSerializer.Deserialize<SetFontSizeRequest>(body, JsonOptions);
        }
        catch (JsonException)
        {
            return PlaylistDashboardResponse.PlainTextError(400, "corpo da requisição inválido (esperado JSON com \"pointSize\": número).");
        }

        if (request is null)
        {
            return PlaylistDashboardResponse.PlainTextError(400, "\"pointSize\" é obrigatório (número).");
        }

        _teleprompter.SetFontSizeRemote(request.PointSize);
        return PlaylistDashboardResponse.Json(JsonSerializer.Serialize(ToTeleprompterStateDto(), JsonOptions));
    }

    /// <summary>v1.0.159 — POST /api/teleprompter/chronometer/visible: liga/desliga a faixa do cronômetro na tela do TP (o "Ocultar/Exibir" da referência). Ver <see cref="ViewModels.TeleprompterViewModel.SetChronometerVisible"/>.</summary>
    private PlaylistDashboardResponse HandleTeleprompterChronometerVisible(string? body)
    {
        SetChronometerVisibleRequest? request;
        try
        {
            request = string.IsNullOrWhiteSpace(body) ? null : JsonSerializer.Deserialize<SetChronometerVisibleRequest>(body, JsonOptions);
        }
        catch (JsonException)
        {
            return PlaylistDashboardResponse.PlainTextError(400, "corpo da requisição inválido (esperado JSON com \"visible\": true/false).");
        }

        if (request is null)
        {
            return PlaylistDashboardResponse.PlainTextError(400, "\"visible\" é obrigatório (true/false).");
        }

        _teleprompter.SetChronometerVisible(request.Visible);
        return PlaylistDashboardResponse.Json(JsonSerializer.Serialize(ToTeleprompterStateDto(), JsonOptions));
    }

    /// <summary>v1.0.159 — POST /api/teleprompter/chronometer/mode: troca entre progressivo (<c>countDown: false</c>) e regressivo (<c>countDown: true</c>), escolhido "na hora" pelo dashboard. Ver <see cref="ViewModels.TeleprompterViewModel.SetChronometerMode"/>.</summary>
    private PlaylistDashboardResponse HandleTeleprompterChronometerMode(string? body)
    {
        SetChronometerModeRequest? request;
        try
        {
            request = string.IsNullOrWhiteSpace(body) ? null : JsonSerializer.Deserialize<SetChronometerModeRequest>(body, JsonOptions);
        }
        catch (JsonException)
        {
            return PlaylistDashboardResponse.PlainTextError(400, "corpo da requisição inválido (esperado JSON com \"countDown\": true/false).");
        }

        if (request is null)
        {
            return PlaylistDashboardResponse.PlainTextError(400, "\"countDown\" é obrigatório (true = regressivo, false = progressivo).");
        }

        _teleprompter.SetChronometerMode(request.CountDown);
        return PlaylistDashboardResponse.Json(JsonSerializer.Serialize(ToTeleprompterStateDto(), JsonOptions));
    }

    /// <summary>v1.0.159 — POST /api/teleprompter/chronometer/duration: define a duração do regressivo, em segundos. Ver <see cref="ViewModels.TeleprompterViewModel.SetChronometerDuration"/>.</summary>
    private PlaylistDashboardResponse HandleTeleprompterChronometerDuration(string? body)
    {
        SetChronometerDurationRequest? request;
        try
        {
            request = string.IsNullOrWhiteSpace(body) ? null : JsonSerializer.Deserialize<SetChronometerDurationRequest>(body, JsonOptions);
        }
        catch (JsonException)
        {
            return PlaylistDashboardResponse.PlainTextError(400, "corpo da requisição inválido (esperado JSON com \"seconds\": número).");
        }

        if (request is null)
        {
            return PlaylistDashboardResponse.PlainTextError(400, "\"seconds\" é obrigatório (número, duração do regressivo em segundos).");
        }

        _teleprompter.SetChronometerDuration(request.Seconds);
        return PlaylistDashboardResponse.Json(JsonSerializer.Serialize(ToTeleprompterStateDto(), JsonOptions));
    }

    /// <summary>v1.0.159 — POST /api/teleprompter/chronometer/play (sem corpo): "Play" da referência — ver <see cref="ViewModels.TeleprompterViewModel.ChronometerPlay"/>.</summary>
    private PlaylistDashboardResponse HandleTeleprompterChronometerPlay()
    {
        _teleprompter.ChronometerPlay();
        return PlaylistDashboardResponse.Json(JsonSerializer.Serialize(ToTeleprompterStateDto(), JsonOptions));
    }

    /// <summary>v1.0.159 — POST /api/teleprompter/chronometer/stop (sem corpo): "Stop" da referência (pausa, não zera) — ver <see cref="ViewModels.TeleprompterViewModel.ChronometerStop"/>.</summary>
    private PlaylistDashboardResponse HandleTeleprompterChronometerStop()
    {
        _teleprompter.ChronometerStop();
        return PlaylistDashboardResponse.Json(JsonSerializer.Serialize(ToTeleprompterStateDto(), JsonOptions));
    }

    /// <summary>v1.0.159 — POST /api/teleprompter/chronometer/reset (sem corpo): "Reiniciar" da referência (zera tempo e voltas) — ver <see cref="ViewModels.TeleprompterViewModel.ChronometerReset"/>.</summary>
    private PlaylistDashboardResponse HandleTeleprompterChronometerReset()
    {
        _teleprompter.ChronometerReset();
        return PlaylistDashboardResponse.Json(JsonSerializer.Serialize(ToTeleprompterStateDto(), JsonOptions));
    }

    /// <summary>v1.0.159 — POST /api/teleprompter/chronometer/lap (sem corpo): "Gravar" da referência (marca uma volta sem parar a contagem) — ver <see cref="ViewModels.TeleprompterViewModel.ChronometerLap"/>.</summary>
    private PlaylistDashboardResponse HandleTeleprompterChronometerLap()
    {
        _teleprompter.ChronometerLap();
        return PlaylistDashboardResponse.Json(JsonSerializer.Serialize(ToTeleprompterStateDto(), JsonOptions));
    }

    /// <summary>Sprint GC (2026-11-17) — GET /api/gc/state: estado atual (manual ou automático, campos no ar, se é o GC padrão) pro controle remoto da dashboard, tanto ao abrir a view quanto no estado inicial antes do EventSource conectar.</summary>
    private PlaylistDashboardResponse HandleGetGcState() =>
        PlaylistDashboardResponse.Json(JsonSerializer.Serialize(ToGcStateDto(), JsonOptions));

    private GcStateDto ToGcStateDto() => new(
        _gc.IsManualOverride,
        _gc.CurrentFields,
        _gc.IsShowingDefault,
        _gc.IsOnAir);

    /// <summary>Sprint GC (2026-11-17) — GET /api/gc/layout: o mockup configurável (Configurações → GC) pra dashboard desenhar o monitoramento remoto nas posições certas. Lista vazia = a dashboard cai pra uma lista simples nome/valor (ver comentário de <c>GcFieldLayout</c>).</summary>
    private PlaylistDashboardResponse HandleGetGcLayout()
    {
        var dtos = _getGcFieldLayout().Select(f => new GcFieldLayoutDto(f.Name, f.X, f.Y, f.Width, f.Height, f.FontSizePt)).ToList();
        return PlaylistDashboardResponse.Json(JsonSerializer.Serialize(dtos, JsonOptions));
    }

    /// <summary>Sprint GC (2026-11-17) — POST /api/gc/manual: liga/desliga o controle manual remoto (ver <see cref="ViewModels.GcViewModel.SetManualOverride"/> pro efeito completo, incluindo voltar pro GC padrão ao desligar).</summary>
    private PlaylistDashboardResponse HandleSetGcManual(string? body)
    {
        SetGcManualRequest? request;
        try
        {
            request = string.IsNullOrWhiteSpace(body) ? null : JsonSerializer.Deserialize<SetGcManualRequest>(body, JsonOptions);
        }
        catch (JsonException)
        {
            return PlaylistDashboardResponse.PlainTextError(400, "corpo da requisição inválido (esperado JSON com \"enabled\").");
        }

        if (request is null)
        {
            return PlaylistDashboardResponse.PlainTextError(400, "\"enabled\" é obrigatório (true/false).");
        }

        _gc.SetManualOverride(request.Enabled);
        return PlaylistDashboardResponse.Json(JsonSerializer.Serialize(ToGcStateDto(), JsonOptions));
    }

    /// <summary>
    /// Sprint GC (2026-11-17) — POST /api/gc/fields: manda um GC manual agora (ou esconde, se
    /// "fields" vier vazio — botão "Tirar do ar" da dashboard). Só tem efeito com o manual já ligado
    /// (<see cref="ViewModels.GcViewModel.SetManualFields"/>); devolve 409 nesse caso em vez de
    /// aceitar silenciosamente, mesmo critério de <see cref="HandleSetTeleprompterText"/>.
    /// </summary>
    private PlaylistDashboardResponse HandleSetGcFields(string? body)
    {
        SetGcFieldsRequest? request;
        try
        {
            request = string.IsNullOrWhiteSpace(body) ? null : JsonSerializer.Deserialize<SetGcFieldsRequest>(body, JsonOptions);
        }
        catch (JsonException)
        {
            return PlaylistDashboardResponse.PlainTextError(400, "corpo da requisição inválido (esperado JSON com \"fields\": objeto nome→valor, pode ser {} pra esconder).");
        }

        if (request is null)
        {
            return PlaylistDashboardResponse.PlainTextError(400, "\"fields\" é obrigatório (pode ser {} pra esconder).");
        }

        if (!_gc.IsManualOverride)
        {
            return PlaylistDashboardResponse.PlainTextError(409, "ligue o controle manual antes de mandar GC (POST /api/gc/manual com \"enabled\": true).");
        }

        _gc.SetManualFields(request.Fields ?? new Dictionary<string, string>());
        return PlaylistDashboardResponse.Json(JsonSerializer.Serialize(ToGcStateDto(), JsonOptions));
    }

    public void Dispose()
    {
        _teleprompter.StateChanged -= OnTeleprompterStateChanged;
        _gc.StateChanged -= OnGcStateChanged;
        _host?.Dispose();
        _host = null;
        _teleprompterSseChannel = null;
        _gcSseChannel = null;
    }

    private sealed record LoginRequest(string? Username, string? Password);

    private sealed record AuthUserDto(string Id, string Username, bool IsAdmin, IReadOnlyList<string> AllowedProgramIds);

    /// <summary>Sprint GC (2026-11-17) — devolvido por GET /api/gc/state. <c>isShowingDefault</c> é só pra legenda ("Padrão"/"Lauda") — nunca muda o comportamento de envio pro vMix.</summary>
    private sealed record GcStateDto(bool ManualOverride, IReadOnlyDictionary<string, string> Fields, bool IsShowingDefault, bool IsOnAir);

    private sealed record GcFieldLayoutDto(string Name, double X, double Y, double Width, double Height, double FontSizePt);

    private sealed record SetGcManualRequest(bool Enabled);

    private sealed record SetGcFieldsRequest(Dictionary<string, string>? Fields);

    /// <summary>
    /// Sprint Controle-Remoto-TP (2026-11-17) — devolvido por GET /api/teleprompter/state E depois
    /// de toda rota POST /api/teleprompter/* (pra tela remota atualizar sem precisar de uma segunda
    /// chamada). Expandido na parte 3 (2026-11-17) com os campos do espelho de rolagem/autoscroll —
    /// <see cref="ScrollFraction"/> (0..1, posição de leitura atual, ver
    /// <c>TeleprompterViewModel.ScrollFraction</c>), <see cref="AutoScrollPlaying"/>/
    /// <see cref="AutoScrollSpeed"/> (estado do Play remoto), <see cref="FontSizePt"/>/
    /// <see cref="Mirrored"/> (só pra dashboard desenhar o espelho fiel ao tamanho de fonte/
    /// orientação reais da janela local, sem ter que duplicar essa configuração).
    ///
    /// Correção pós-entrega (v1.0.154, 2026-12-29, pedido do usuário "não está funcionando o
    /// controle pelo dashboard"): <see cref="WindowOpen"/> novo — até aqui, qualquer comando remoto
    /// (rolagem/manual/fonte) com a janela de saída do Teleprompter FECHADA (nenhuma tela/NDI
    /// configurada agora) simplesmente não tinha efeito nenhum, sem nenhum aviso — o operador via o
    /// botão "funcionar" (resposta 200 OK) sem nada mudar na saída de vídeo, parecendo um bug. Exposto
    /// aqui pra dashboard avisar isso claramente (ver <c>app.js</c>) em vez de deixar o operador
    /// adivinhando por que os controles não fazem nada.
    /// </summary>
    private sealed record TeleprompterStateDto(
        bool ManualOverride,
        string CurrentText,
        double ScrollFraction,
        bool AutoScrollPlaying,
        double AutoScrollSpeed,
        double FontSizePt,
        bool Mirrored,
        bool WindowOpen,
        bool ChronometerVisible,
        bool ChronometerRunning,
        string ChronometerMode,
        double ChronometerDurationSeconds,
        double ChronometerElapsedSeconds,
        IReadOnlyList<double> ChronometerLapsSeconds);

    private sealed record SetTeleprompterManualRequest(bool Enabled);

    private sealed record SetTeleprompterTextRequest(string? Text);

    private sealed record ScrollStepRequest(string? Direction);

    private sealed record ScrollToRequest(double Fraction);

    private sealed record SetFontSizeRequest(double PointSize);

    private sealed record AutoScrollPlayRequest(bool Playing);

    /// <summary>Fix v1.0.102 (2026-11-17, pedido do usuário "de 1 em 1 esta com muita diferença") — <c>Speed</c> passou de <c>int</c> pra <c>double</c>: mesma faixa 1-10, resolução 10x mais fina (slider de 0.1 em 0.1, ver app.js).</summary>
    private sealed record AutoScrollSpeedRequest(double Speed);

    private sealed record SetChronometerVisibleRequest(bool Visible);

    private sealed record SetChronometerModeRequest(bool CountDown);

    private sealed record SetChronometerDurationRequest(double Seconds);
}
