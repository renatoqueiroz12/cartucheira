using System.Text.Json;
using CartucheiraVideo.Api.PlaylistDashboard;
using CartucheiraVideo.Configuration;
using CartucheiraVideo.Infrastructure.Cartucheira;
using CartucheiraVideo.Infrastructure.Playlist;

namespace CartucheiraVideo.SystemHost;

/// <summary>
/// Liga o <see cref="PlaylistDashboardHost"/> (Api, fala só HTTP puro) à Programação — Sprint
/// Separação-Sistema-Player (2026-12-07, pedido do usuário "precisaria dividir esse software [...]
/// ter o sistema rodando independente da cartucheira"). Metade "Programação" de
/// <c>Presentation.PlaylistDashboardCoordinator</c>, PORTADA aqui praticamente sem mudar lógica
/// nenhuma (mesmos <c>PlaylistFileStore</c>/<c>UserStore</c>/<c>CartucheiraFileStore</c>, mesmos
/// DTOs/validações) — só o CONTEXTO em volta mudou:
///
/// 1. Roda num processo/Serviço do Windows separado da Cartucheira, não dentro do app desktop — por
///    isso NENHUMA referência direta a <c>ViewModels.TeleprompterViewModel</c>/<c>GcViewModel</c>
///    (essas instâncias vivas só existem dentro do processo da Cartucheira, ver comentário de
///    <c>Presentation.PlaylistDashboardCoordinator</c>, que ficou só com essas duas depois desta
///    sprint). Nenhuma rota de Teleprompter/GC existe aqui.
///
///    Correção pós-entrega (v1.0.155, 2026-12-29, pedido do usuário "não está funcionando o controle
///    pelo dashboard"): esta ausência deliberada confundiu o usuário na prática — as duas dashboards
///    (esta e a de <c>Presentation.PlaylistDashboardCoordinator</c>) servem o MESMO HTML/JS, só em
///    portas diferentes, então acessar a tela de Teleprompter/GC NESTA porta (Programação) parece
///    normal até clicar em algo, quando vira um 404/405 "Método não permitido" sem contexto nenhum.
///    Corrigido do lado do CLIENTE (<c>wwwroot/app.js</c>, <c>describeApiError</c>) em vez de aqui —
///    detecta esse 404/405 especificamente pra <c>/api/teleprompter/*</c>/<c>/api/gc/*</c> e explica
///    que o controle remoto ao vivo fica noutra porta, em vez de registrar rotas-espelho aqui (duas
///    tabelas de rotas pra manter sincronizadas seria pior do que uma mensagem de erro melhor).
/// 2. Onde a Cartucheira lia Configurações direto de <c>MainViewModel</c>/<c>AppSettingsSnapshot</c>
///    (callbacks <c>Func</c> pros ViewModels vivos), este coordinator lê sempre de
///    <paramref name="getSettings"/> — que o <c>SystemHostWorker</c> liga a
///    <see cref="SystemHostSettingsStore.Load"/> — porque não há nenhum ViewModel vivo pra ler aqui,
///    só o arquivo compartilhado em <c>%ProgramData%</c> que a Cartucheira exporta a cada
///    Configurações salvo (ver comentário de classe de <see cref="SystemHostSettings"/>).
///
/// Nunca lança: qualquer exceção ao processar uma rota vira resposta HTTP 500 com a mensagem, mesma
/// defesa de sempre neste projeto (herdada do <c>PlaylistDashboardCoordinator</c> original).
/// </summary>
public sealed class SystemDashboardCoordinator : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private readonly Action<string> _onStatus;
    private readonly Func<SystemHostSettings> _getSettings;
    private PlaylistDashboardHost? _host;

    /// <summary>Pasta raiz/porta que o <see cref="_host"/> ATUAL está servindo — usado por <see cref="ApplySettingsIfChanged"/> pra só resobir o servidor HTTP quando um dos dois mudar de verdade (resto das Configurações, ex.: campos de GC/presets de Arte de Fundo/pastas de Vinhetas-Trilhas, é lido fresco a cada requisição, sem precisar derrubar o servidor — ver comentário de classe).</summary>
    private string? _appliedRootFolder;
    private int? _appliedPort;

    /// <summary><paramref name="getSettings"/> — ver comentário de classe: nunca cacheado por este construtor, lido de novo em TODA requisição que precisar de algo das Configurações (mesmo princípio de "ler fresco" já usado pelo <c>PlaylistDashboardCoordinator</c> original pra GC/Arte de Fundo/Vinhetas-Trilhas, agora estendido pra TODA a config porque não há mais nenhum ViewModel vivo em memória aqui).</summary>
    public SystemDashboardCoordinator(Action<string> onStatus, Func<SystemHostSettings> getSettings)
    {
        _onStatus = onStatus ?? throw new ArgumentNullException(nameof(onStatus));
        _getSettings = getSettings ?? throw new ArgumentNullException(nameof(getSettings));
    }

    /// <summary>
    /// Chamado pelo <see cref="SystemHostWorker"/> na inicialização e sempre que o
    /// <c>FileSystemWatcher</c> detectar uma mudança em <c>system-config.json</c>. Só resobe o
    /// <see cref="PlaylistDashboardHost"/> (fecha conexões, reabre a porta) quando a pasta raiz ou a
    /// porta mudaram desde a última vez — qualquer outra mudança (campos de GC, presets de Arte de
    /// Fundo, pastas de Vinhetas/Trilhas) já é refletida sozinha na próxima requisição, sem precisar
    /// disso (ver <see cref="_getSettings"/>, chamado fresco dentro de cada rota).
    /// </summary>
    public void ApplySettingsIfChanged()
    {
        var settings = _getSettings();

        if (_host is not null && string.Equals(_appliedRootFolder, settings.PlaylistRootFolder, StringComparison.Ordinal) && _appliedPort == settings.DashboardPort)
        {
            return;
        }

        ApplySettingsCore(settings);
    }

    private void ApplySettingsCore(SystemHostSettings settings)
    {
        _host?.Dispose();
        _host = null;
        _appliedRootFolder = settings.PlaylistRootFolder;
        _appliedPort = settings.DashboardPort;

        if (string.IsNullOrWhiteSpace(settings.PlaylistRootFolder))
        {
            _onStatus("Programação: pasta raiz não configurada — dashboard desligada (configure em Configurações → Playlist, na Cartucheira).");
            return;
        }

        var rootFolder = settings.PlaylistRootFolder;
        var webRoot = Path.Combine(AppContext.BaseDirectory, "PlaylistDashboardWebRoot");
        var host = new PlaylistDashboardHost(settings.DashboardPort, webRoot);

        host.RegisterLoginRoute("POST", "/api/auth/login", body => HandleLogin(rootFolder, body));
        host.RegisterLogoutRoute("POST", "/api/auth/logout");
        host.RegisterApiRoute("GET", "/api/auth/me", (_, _, user) => HandleMe(user));

        host.RegisterApiRoute("GET", "/api/users", (_, _, user) => HandleListUsers(rootFolder, user));
        host.RegisterApiRoute("POST", "/api/users", (_, body, user) => HandleCreateUser(rootFolder, body, user));
        host.RegisterApiRoute("PUT", "/api/users", (_, body, user) => HandleUpdateUserPermissions(rootFolder, body, user));
        host.RegisterApiRoute("PUT", "/api/users/password", (_, body, user) => HandleResetUserPassword(rootFolder, body, user));
        host.RegisterApiRoute("DELETE", "/api/users", (query, _, user) => HandleDeleteUser(rootFolder, query, user));

        host.RegisterApiRoute("GET", "/api/playlist/programs", (_, _, user) => HandleListPrograms(rootFolder, user));
        host.RegisterApiRoute("POST", "/api/playlist/programs", (_, body, user) => HandleCreateProgram(rootFolder, body, user, _getSettings().GcFieldLayout));
        host.RegisterApiRoute("PUT", "/api/playlist/programs/gc-fields", (_, body, user) => HandleUpdateProgramGcFields(rootFolder, body, user, _getSettings().GcFieldLayout));
        host.RegisterApiRoute("GET", "/api/playlist/editions", (query, _, user) => HandleListEditions(rootFolder, query, user));
        host.RegisterApiRoute("POST", "/api/playlist/editions", (_, body, user) => HandleCreateEdition(rootFolder, body, user));
        host.RegisterApiRoute("GET", "/api/playlist/laudas", (query, _, user) => HandleListLaudas(rootFolder, query, user));
        host.RegisterApiRoute("POST", "/api/playlist/laudas", (_, body, user) => HandleCreateLauda(rootFolder, body, user, _getSettings().GcFieldLayout));
        host.RegisterApiRoute("PUT", "/api/playlist/laudas", (_, body, user) => HandleUpdateLauda(rootFolder, body, user, _getSettings().GcFieldLayout));
        host.RegisterApiRoute("PUT", "/api/playlist/laudas/reorder", (_, body, user) => HandleReorderLaudas(rootFolder, body, user));
        host.RegisterApiRoute("GET", "/api/playlist/background-art-presets", (_, _, _) => HandleListBackgroundArtPresets());

        // Sprint NDI-Receptor (2026-12-20): rota única, fora do laço por banco abaixo — a descoberta
        // de fontes NDI na rede não é específica de Vinhetas/Trilhas/Vídeos, é a mesma lista pra
        // qualquer banco que for criar um cartucho de fonte NDI.
        host.RegisterApiRoute("GET", "/api/cartucheira/ndi-sources", (_, _, _) => HandleListNdiSources());
        host.RegisterUploadRoute("PUT", "/api/playlist/laudas/vt", (query, stream, user) => HandleUploadFile(rootFolder, query, stream, PlaylistUploadKind.Video, user));
        host.RegisterUploadRoute("PUT", "/api/playlist/laudas/imagem", (query, stream, user) => HandleUploadFile(rootFolder, query, stream, PlaylistUploadKind.Image, user));

        // Sprint Cartucheira-Dashboard (2026-11-23), portado sem mudança de lógica — ver comentário
        // completo no laço equivalente do PlaylistDashboardCoordinator original.
        foreach (var (bankKey, getRootFolder) in new (string BankKey, Func<string?> GetRootFolder)[]
                 {
                     ("vinhetas", () => _getSettings().VinhetasRootFolder),
                     ("trilhas", () => _getSettings().TrilhasRootFolder),
                     // Sprint Vídeos-Botoneira, revisão "abas dentro de cada card" (2026-12-19):
                     // banco único "videos" (Sprint Vídeos-Painel, 2026-12-18) dividido em dois,
                     // mesma lógica genérica — cadastro E disparo já funcionam (canal único de
                     // saída, ver MainViewModel.VideosChannel), só o conteúdo/cadastro ficou
                     // independente por card (Vinhetas/Trilhas), a pedido do usuário.
                     ("videos-vinhetas", () => _getSettings().VideosVinhetasRootFolder),
                     ("videos-trilhas", () => _getSettings().VideosTrilhasRootFolder),
                 })
        {
            host.RegisterApiRoute("GET", $"/api/cartucheira/{bankKey}/programs", (_, _, user) => HandleListCartucheiraPrograms(getRootFolder(), user));
            host.RegisterApiRoute("POST", $"/api/cartucheira/{bankKey}/programs", (_, body, user) => HandleCreateCartucheiraProgram(getRootFolder(), body, user));
            host.RegisterApiRoute("GET", $"/api/cartucheira/{bankKey}/cartridges", (query, _, user) => HandleListCartridges(getRootFolder(), query, user));
            host.RegisterApiRoute("POST", $"/api/cartucheira/{bankKey}/cartridges/rename", (_, body, user) => HandleRenameCartridge(getRootFolder(), body, user));
            host.RegisterApiRoute("POST", $"/api/cartucheira/{bankKey}/cartridges/color", (_, body, user) => HandleSetCartridgeColor(getRootFolder(), body, user));
            host.RegisterApiRoute("PUT", $"/api/cartucheira/{bankKey}/cartridges/reorder", (_, body, user) => HandleReorderCartridges(getRootFolder(), body, user));
            host.RegisterApiRoute("DELETE", $"/api/cartucheira/{bankKey}/cartridges", (query, _, user) => HandleDeleteCartridge(getRootFolder(), query, user));
            host.RegisterUploadRoute("PUT", $"/api/cartucheira/{bankKey}/cartridges/upload", (query, stream, user) => HandleUploadCartridge(getRootFolder(), query, stream, user));

            // Sprint NDI-Receptor (2026-12-20): caminho de criação alternativo ao upload acima — um
            // cartucho de FONTE NDI, sem nenhum arquivo em disco (ver CartucheiraFileStore.CreateNdiCartridge).
            // Registrado pros quatro bancos (igual todas as outras rotas deste laço) por simplicidade
            // — a dashboard só mostra a opção "Fonte NDI" nas telas de Vídeo (ver app.js), mas nada
            // no servidor impede tecnicamente um cartucho de Vinhetas/Trilhas também ser uma fonte
            // NDI se uma sprint futura decidir permitir isso.
            host.RegisterApiRoute("POST", $"/api/cartucheira/{bankKey}/cartridges/ndi", (_, body, user) => HandleCreateNdiCartridge(getRootFolder(), body, user));
        }

        var result = host.Start();
        if (result.Succeeded)
        {
            _host = host;
            _onStatus($"Programação: dashboard disponível na rede local na porta {result.Port} (pasta raiz: {rootFolder}).");
        }
        else
        {
            host.Dispose();
            _onStatus($"Programação: não consegui abrir a dashboard — {result.ErrorMessage}");
        }
    }

    private static PlaylistLoginAttemptResult HandleLogin(string rootFolder, string? body)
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

    private static PlaylistDashboardResponse HandleListPrograms(string rootFolder, AuthenticatedDashboardUser user)
    {
        var (ok, error, programs) = PlaylistFileStore.ListPrograms(rootFolder);
        if (!ok)
        {
            return PlaylistDashboardResponse.PlainTextError(500, error ?? "erro desconhecido.");
        }

        var visible = user.IsAdmin ? programs : programs.Where(p => user.AllowedProgramIds.Contains(p.Id, StringComparer.OrdinalIgnoreCase));
        var dtos = visible.Select(p => new ProgramDto(p.Id, p.Name, p.DefaultGcFields)).ToList();
        return PlaylistDashboardResponse.Json(JsonSerializer.Serialize(dtos, JsonOptions));
    }

    private static PlaylistDashboardResponse HandleCreateProgram(string rootFolder, string? body, AuthenticatedDashboardUser user, IReadOnlyList<GcFieldLayout> gcFieldLayout)
    {
        if (!user.IsAdmin)
        {
            return PlaylistDashboardResponse.PlainTextError(403, "só Administradores podem criar Programas novos — peça pra um Admin criar e liberar o acesso pra você.");
        }

        CreateProgramRequest? request;
        try
        {
            request = string.IsNullOrWhiteSpace(body) ? null : JsonSerializer.Deserialize<CreateProgramRequest>(body, JsonOptions);
        }
        catch (JsonException)
        {
            return PlaylistDashboardResponse.PlainTextError(400, "corpo da requisição inválido (esperado JSON com \"name\").");
        }

        if (request is null || string.IsNullOrWhiteSpace(request.Name))
        {
            return PlaylistDashboardResponse.PlainTextError(400, "nome do Programa não pode ser vazio.");
        }

        var filteredDefaultValues = FilterGcFieldsToGlobalFieldLayout(gcFieldLayout, request.DefaultGcFields);
        var (ok, error, program) = PlaylistFileStore.CreateProgram(rootFolder, request.Name, request.DefaultBackgroundArtId, filteredDefaultValues);
        if (!ok || program is null)
        {
            return PlaylistDashboardResponse.PlainTextError(500, error ?? "erro desconhecido.");
        }

        return PlaylistDashboardResponse.Json(JsonSerializer.Serialize(new ProgramDto(program.Id, program.Name, program.DefaultGcFields), JsonOptions), 201);
    }

    private static PlaylistDashboardResponse HandleUpdateProgramGcFields(string rootFolder, string? body, AuthenticatedDashboardUser user, IReadOnlyList<GcFieldLayout> gcFieldLayout)
    {
        if (!user.IsAdmin)
        {
            return PlaylistDashboardResponse.PlainTextError(403, "só Administradores editam o GC padrão de um Programa.");
        }

        UpdateProgramGcFieldsRequest? request;
        try
        {
            request = string.IsNullOrWhiteSpace(body) ? null : JsonSerializer.Deserialize<UpdateProgramGcFieldsRequest>(body, JsonOptions);
        }
        catch (JsonException)
        {
            return PlaylistDashboardResponse.PlainTextError(400, "corpo da requisição inválido (JSON malformado).");
        }

        if (request is null || string.IsNullOrWhiteSpace(request.ProgramId))
        {
            return PlaylistDashboardResponse.PlainTextError(400, "\"programId\" é obrigatório.");
        }

        var filteredDefaultValues = FilterGcFieldsToGlobalFieldLayout(gcFieldLayout, request.DefaultGcFields);

        var (ok, error, program) = PlaylistFileStore.UpdateProgramDefaultGcFields(rootFolder, request.ProgramId, filteredDefaultValues);
        if (!ok || program is null)
        {
            return PlaylistDashboardResponse.PlainTextError(400, error ?? "erro desconhecido.");
        }

        return PlaylistDashboardResponse.Json(JsonSerializer.Serialize(new ProgramDto(program.Id, program.Name, program.DefaultGcFields), JsonOptions));
    }

    private static bool HasAccessToProgram(AuthenticatedDashboardUser user, string? programId) =>
        user.IsAdmin || (programId is not null && user.AllowedProgramIds.Contains(programId, StringComparer.OrdinalIgnoreCase));

    private static Dictionary<string, string> FilterGcFieldsToGlobalFieldLayout(IReadOnlyList<GcFieldLayout> gcFieldLayout, Dictionary<string, string>? submittedFields)
    {
        if (submittedFields is null || submittedFields.Count == 0 || gcFieldLayout is null || gcFieldLayout.Count == 0)
        {
            return new Dictionary<string, string>();
        }

        var allowedNames = new HashSet<string>(gcFieldLayout.Select(f => f.Name), StringComparer.Ordinal);
        return submittedFields
            .Where(kv => allowedNames.Contains(kv.Key))
            .ToDictionary(kv => kv.Key, kv => kv.Value);
    }

    private static PlaylistDashboardResponse HandleListUsers(string rootFolder, AuthenticatedDashboardUser user)
    {
        if (!user.IsAdmin)
        {
            return PlaylistDashboardResponse.PlainTextError(403, "só Administradores veem a lista de usuários.");
        }

        var (ok, error, users) = UserStore.ListUsers(rootFolder);
        if (!ok)
        {
            return PlaylistDashboardResponse.PlainTextError(500, error ?? "erro desconhecido.");
        }

        var dtos = users.Select(ToDashboardUserDto).ToList();
        return PlaylistDashboardResponse.Json(JsonSerializer.Serialize(dtos, JsonOptions));
    }

    private static PlaylistDashboardResponse HandleCreateUser(string rootFolder, string? body, AuthenticatedDashboardUser user)
    {
        if (!user.IsAdmin)
        {
            return PlaylistDashboardResponse.PlainTextError(403, "só Administradores criam usuários novos.");
        }

        CreateUserRequest? request;
        try
        {
            request = string.IsNullOrWhiteSpace(body) ? null : JsonSerializer.Deserialize<CreateUserRequest>(body, JsonOptions);
        }
        catch (JsonException)
        {
            return PlaylistDashboardResponse.PlainTextError(400, "corpo da requisição inválido (JSON malformado).");
        }

        if (request is null || string.IsNullOrWhiteSpace(request.Username) || string.IsNullOrWhiteSpace(request.Password))
        {
            return PlaylistDashboardResponse.PlainTextError(400, "\"username\" e \"password\" são obrigatórios.");
        }

        var (ok, error, created) = UserStore.CreateUser(rootFolder, request.Username, request.Password, request.IsAdmin, request.AllowedProgramIds);
        if (!ok || created is null)
        {
            return PlaylistDashboardResponse.PlainTextError(400, error ?? "erro desconhecido.");
        }

        return PlaylistDashboardResponse.Json(JsonSerializer.Serialize(ToDashboardUserDto(created), JsonOptions), 201);
    }

    private static PlaylistDashboardResponse HandleUpdateUserPermissions(string rootFolder, string? body, AuthenticatedDashboardUser user)
    {
        if (!user.IsAdmin)
        {
            return PlaylistDashboardResponse.PlainTextError(403, "só Administradores editam permissões de usuários.");
        }

        UpdateUserPermissionsRequest? request;
        try
        {
            request = string.IsNullOrWhiteSpace(body) ? null : JsonSerializer.Deserialize<UpdateUserPermissionsRequest>(body, JsonOptions);
        }
        catch (JsonException)
        {
            return PlaylistDashboardResponse.PlainTextError(400, "corpo da requisição inválido (JSON malformado).");
        }

        if (request is null || string.IsNullOrWhiteSpace(request.Id))
        {
            return PlaylistDashboardResponse.PlainTextError(400, "\"id\" é obrigatório.");
        }

        var (ok, error, updated) = UserStore.UpdateUserPermissions(rootFolder, request.Id, request.IsAdmin, request.AllowedProgramIds);
        if (!ok || updated is null)
        {
            return PlaylistDashboardResponse.PlainTextError(400, error ?? "erro desconhecido.");
        }

        return PlaylistDashboardResponse.Json(JsonSerializer.Serialize(ToDashboardUserDto(updated), JsonOptions));
    }

    private static PlaylistDashboardResponse HandleResetUserPassword(string rootFolder, string? body, AuthenticatedDashboardUser user)
    {
        if (!user.IsAdmin)
        {
            return PlaylistDashboardResponse.PlainTextError(403, "só Administradores trocam a senha de outro usuário.");
        }

        ResetPasswordRequest? request;
        try
        {
            request = string.IsNullOrWhiteSpace(body) ? null : JsonSerializer.Deserialize<ResetPasswordRequest>(body, JsonOptions);
        }
        catch (JsonException)
        {
            return PlaylistDashboardResponse.PlainTextError(400, "corpo da requisição inválido (JSON malformado).");
        }

        if (request is null || string.IsNullOrWhiteSpace(request.Id) || string.IsNullOrWhiteSpace(request.NewPassword))
        {
            return PlaylistDashboardResponse.PlainTextError(400, "\"id\" e \"newPassword\" são obrigatórios.");
        }

        var error = UserStore.ResetPassword(rootFolder, request.Id, request.NewPassword);
        return error is not null
            ? PlaylistDashboardResponse.PlainTextError(400, error)
            : PlaylistDashboardResponse.Json("{}");
    }

    private static PlaylistDashboardResponse HandleDeleteUser(string rootFolder, string? queryString, AuthenticatedDashboardUser user)
    {
        if (!user.IsAdmin)
        {
            return PlaylistDashboardResponse.PlainTextError(403, "só Administradores removem usuários.");
        }

        var id = ParseQueryValue(queryString, "id");
        if (string.IsNullOrWhiteSpace(id))
        {
            return PlaylistDashboardResponse.PlainTextError(400, "parâmetro \"id\" é obrigatório.");
        }

        var error = UserStore.DeleteUser(rootFolder, id);
        return error is not null
            ? PlaylistDashboardResponse.PlainTextError(400, error)
            : PlaylistDashboardResponse.Json("{}");
    }

    private static DashboardUserDto ToDashboardUserDto(DashboardUserRecord user) => new(user.Id, user.Username, user.IsAdmin, user.AllowedProgramIds);

    private PlaylistDashboardResponse HandleListBackgroundArtPresets()
    {
        var dtos = _getSettings().BackgroundArtPresets.Select(p => new BackgroundArtPresetDto(p.Id, p.Name)).ToList();
        return PlaylistDashboardResponse.Json(JsonSerializer.Serialize(dtos, JsonOptions));
    }

    private static PlaylistDashboardResponse HandleListEditions(string rootFolder, string? queryString, AuthenticatedDashboardUser user)
    {
        var programId = ParseQueryValue(queryString, "programId");
        if (string.IsNullOrWhiteSpace(programId))
        {
            return PlaylistDashboardResponse.PlainTextError(400, "parâmetro \"programId\" é obrigatório.");
        }

        if (!HasAccessToProgram(user, programId))
        {
            return PlaylistDashboardResponse.PlainTextError(403, "você não tem acesso a este Programa.");
        }

        var (ok, error, editions) = PlaylistFileStore.ListEditions(rootFolder, programId);
        if (!ok)
        {
            return PlaylistDashboardResponse.PlainTextError(500, error ?? "erro desconhecido.");
        }

        var dtos = editions.Select(e => new EditionDto(e.Id, e.DateIso)).ToList();
        return PlaylistDashboardResponse.Json(JsonSerializer.Serialize(dtos, JsonOptions));
    }

    private static PlaylistDashboardResponse HandleCreateEdition(string rootFolder, string? body, AuthenticatedDashboardUser user)
    {
        CreateEditionRequest? request;
        try
        {
            request = string.IsNullOrWhiteSpace(body) ? null : JsonSerializer.Deserialize<CreateEditionRequest>(body, JsonOptions);
        }
        catch (JsonException)
        {
            return PlaylistDashboardResponse.PlainTextError(400, "corpo da requisição inválido (esperado JSON com \"programId\" e \"date\").");
        }

        if (request is null || string.IsNullOrWhiteSpace(request.ProgramId) || string.IsNullOrWhiteSpace(request.Date))
        {
            return PlaylistDashboardResponse.PlainTextError(400, "\"programId\" e \"date\" são obrigatórios.");
        }

        if (!HasAccessToProgram(user, request.ProgramId))
        {
            return PlaylistDashboardResponse.PlainTextError(403, "você não tem acesso a este Programa.");
        }

        if (!DateOnly.TryParse(request.Date, out var date))
        {
            return PlaylistDashboardResponse.PlainTextError(400, $"data inválida: \"{request.Date}\" (esperado AAAA-MM-DD).");
        }

        var (ok, error, edition) = PlaylistFileStore.CreateEdition(rootFolder, request.ProgramId, date);
        if (!ok || edition is null)
        {
            return PlaylistDashboardResponse.PlainTextError(400, error ?? "erro desconhecido.");
        }

        return PlaylistDashboardResponse.Json(JsonSerializer.Serialize(new EditionDto(edition.Id, edition.DateIso), JsonOptions), 201);
    }

    private static PlaylistDashboardResponse HandleListLaudas(string rootFolder, string? queryString, AuthenticatedDashboardUser user)
    {
        var programId = ParseQueryValue(queryString, "programId");
        var editionId = ParseQueryValue(queryString, "editionId");
        if (string.IsNullOrWhiteSpace(programId) || string.IsNullOrWhiteSpace(editionId))
        {
            return PlaylistDashboardResponse.PlainTextError(400, "parâmetros \"programId\" e \"editionId\" são obrigatórios.");
        }

        if (!HasAccessToProgram(user, programId))
        {
            return PlaylistDashboardResponse.PlainTextError(403, "você não tem acesso a este Programa.");
        }

        var (ok, error, laudas) = PlaylistFileStore.ListLaudas(rootFolder, programId, editionId);
        if (!ok)
        {
            return PlaylistDashboardResponse.PlainTextError(500, error ?? "erro desconhecido.");
        }

        var dtos = laudas.Select(ToLaudaDto).ToList();
        return PlaylistDashboardResponse.Json(JsonSerializer.Serialize(dtos, JsonOptions));
    }

    private static PlaylistDashboardResponse HandleCreateLauda(string rootFolder, string? body, AuthenticatedDashboardUser user, IReadOnlyList<GcFieldLayout> gcFieldLayout)
    {
        CreateLaudaRequest? request;
        try
        {
            request = string.IsNullOrWhiteSpace(body) ? null : JsonSerializer.Deserialize<CreateLaudaRequest>(body, JsonOptions);
        }
        catch (JsonException)
        {
            return PlaylistDashboardResponse.PlainTextError(400, "corpo da requisição inválido (JSON malformado).");
        }

        if (request is null || string.IsNullOrWhiteSpace(request.ProgramId) || string.IsNullOrWhiteSpace(request.EditionId))
        {
            return PlaylistDashboardResponse.PlainTextError(400, "\"programId\" e \"editionId\" são obrigatórios.");
        }

        if (!HasAccessToProgram(user, request.ProgramId))
        {
            return PlaylistDashboardResponse.PlainTextError(403, "você não tem acesso a este Programa.");
        }

        var filteredGcFields = FilterGcFieldsToGlobalFieldLayout(gcFieldLayout, request.GcFields);

        var (ok, error, lauda) = PlaylistFileStore.CreateLauda(
            rootFolder,
            request.ProgramId,
            request.EditionId,
            request.Title,
            request.Type,
            filteredGcFields,
            request.TpText,
            request.OffText,
            request.DurationPlanned,
            request.Notes,
            request.VideoUrl);

        if (!ok || lauda is null)
        {
            return PlaylistDashboardResponse.PlainTextError(400, error ?? "erro desconhecido.");
        }

        return PlaylistDashboardResponse.Json(JsonSerializer.Serialize(ToLaudaDto(lauda), JsonOptions), 201);
    }

    private static PlaylistDashboardResponse HandleUpdateLauda(string rootFolder, string? body, AuthenticatedDashboardUser user, IReadOnlyList<GcFieldLayout> gcFieldLayout)
    {
        UpdateLaudaRequest? request;
        try
        {
            request = string.IsNullOrWhiteSpace(body) ? null : JsonSerializer.Deserialize<UpdateLaudaRequest>(body, JsonOptions);
        }
        catch (JsonException)
        {
            return PlaylistDashboardResponse.PlainTextError(400, "corpo da requisição inválido (JSON malformado).");
        }

        if (request is null || string.IsNullOrWhiteSpace(request.LaudaId) || string.IsNullOrWhiteSpace(request.ProgramId) || string.IsNullOrWhiteSpace(request.EditionId))
        {
            return PlaylistDashboardResponse.PlainTextError(400, "\"laudaId\", \"programId\" e \"editionId\" são obrigatórios.");
        }

        if (!HasAccessToProgram(user, request.ProgramId))
        {
            return PlaylistDashboardResponse.PlainTextError(403, "você não tem acesso a este Programa.");
        }

        var filteredGcFields = FilterGcFieldsToGlobalFieldLayout(gcFieldLayout, request.GcFields);

        var (ok, error, lauda) = PlaylistFileStore.UpdateLauda(
            rootFolder,
            request.ProgramId,
            request.EditionId,
            request.LaudaId,
            request.Title,
            request.Type,
            filteredGcFields,
            request.TpText,
            request.OffText,
            request.DurationPlanned,
            request.Notes,
            request.VideoUrl);

        if (!ok || lauda is null)
        {
            return PlaylistDashboardResponse.PlainTextError(400, error ?? "erro desconhecido.");
        }

        return PlaylistDashboardResponse.Json(JsonSerializer.Serialize(ToLaudaDto(lauda), JsonOptions));
    }

    private static PlaylistDashboardResponse HandleReorderLaudas(string rootFolder, string? body, AuthenticatedDashboardUser user)
    {
        ReorderLaudasRequest? request;
        try
        {
            request = string.IsNullOrWhiteSpace(body) ? null : JsonSerializer.Deserialize<ReorderLaudasRequest>(body, JsonOptions);
        }
        catch (JsonException)
        {
            return PlaylistDashboardResponse.PlainTextError(400, "corpo da requisição inválido (JSON malformado).");
        }

        if (request is null || string.IsNullOrWhiteSpace(request.ProgramId) || string.IsNullOrWhiteSpace(request.EditionId) || request.OrderedIds is null)
        {
            return PlaylistDashboardResponse.PlainTextError(400, "\"programId\", \"editionId\" e \"orderedIds\" são obrigatórios.");
        }

        if (!HasAccessToProgram(user, request.ProgramId))
        {
            return PlaylistDashboardResponse.PlainTextError(403, "você não tem acesso a este Programa.");
        }

        var (ok, error, laudas) = PlaylistFileStore.ReorderLaudas(rootFolder, request.ProgramId, request.EditionId, request.OrderedIds);
        if (!ok)
        {
            return PlaylistDashboardResponse.PlainTextError(400, error ?? "erro desconhecido.");
        }

        var dtos = laudas.Select(ToLaudaDto).ToList();
        return PlaylistDashboardResponse.Json(JsonSerializer.Serialize(dtos, JsonOptions));
    }

    private static PlaylistDashboardResponse HandleUploadFile(string rootFolder, string? queryString, Stream requestBodyStream, PlaylistUploadKind kind, AuthenticatedDashboardUser user)
    {
        var programId = ParseQueryValue(queryString, "programId");
        var editionId = ParseQueryValue(queryString, "editionId");
        var laudaId = ParseQueryValue(queryString, "laudaId");
        var fileName = ParseQueryValue(queryString, "filename") ?? "arquivo";

        if (string.IsNullOrWhiteSpace(programId) || string.IsNullOrWhiteSpace(editionId) || string.IsNullOrWhiteSpace(laudaId))
        {
            return PlaylistDashboardResponse.PlainTextError(400, "parâmetros \"programId\", \"editionId\" e \"laudaId\" são obrigatórios.");
        }

        if (!HasAccessToProgram(user, programId))
        {
            return PlaylistDashboardResponse.PlainTextError(403, "você não tem acesso a este Programa.");
        }

        var (ok, error, savedFileName) = PlaylistFileStore.SaveUploadedFile(rootFolder, programId, editionId, laudaId, kind, fileName, requestBodyStream);
        if (!ok || savedFileName is null)
        {
            return PlaylistDashboardResponse.PlainTextError(400, error ?? "erro desconhecido.");
        }

        return PlaylistDashboardResponse.Json(JsonSerializer.Serialize(new UploadResultDto(savedFileName), JsonOptions));
    }

    // ------------------------------------------------------------------------------------------
    // Cartucheira (Vinhetas/Trilhas) — portado sem mudança de lógica, ver comentário completo no
    // laço de registro de rotas (ApplySettingsCore) e na classe CartucheiraFileStore original.
    // ------------------------------------------------------------------------------------------

    private static PlaylistDashboardResponse HandleListCartucheiraPrograms(string? rootFolder, AuthenticatedDashboardUser user)
    {
        if (string.IsNullOrWhiteSpace(rootFolder))
        {
            return PlaylistDashboardResponse.Json(JsonSerializer.Serialize(Array.Empty<CartucheiraProgramDto>(), JsonOptions));
        }

        var (ok, error, programs) = CartucheiraFileStore.ListPrograms(rootFolder);
        if (!ok)
        {
            return PlaylistDashboardResponse.PlainTextError(500, error ?? "erro desconhecido.");
        }

        var dtos = programs.Select(p => new CartucheiraProgramDto(p.Id, p.Name)).ToList();
        return PlaylistDashboardResponse.Json(JsonSerializer.Serialize(dtos, JsonOptions));
    }

    private static PlaylistDashboardResponse HandleCreateCartucheiraProgram(string? rootFolder, string? body, AuthenticatedDashboardUser user)
    {
        if (!user.IsAdmin)
        {
            return PlaylistDashboardResponse.PlainTextError(403, "só Administradores podem criar Programas novos — peça pra um Admin criar e liberar o acesso pra você.");
        }

        if (string.IsNullOrWhiteSpace(rootFolder))
        {
            return PlaylistDashboardResponse.PlainTextError(400, "pasta raiz deste banco ainda não foi configurada em Configurações → Cartucheira, no app da Cartucheira (desktop).");
        }

        CreateCartucheiraProgramRequest? request;
        try
        {
            request = string.IsNullOrWhiteSpace(body) ? null : JsonSerializer.Deserialize<CreateCartucheiraProgramRequest>(body, JsonOptions);
        }
        catch (JsonException)
        {
            return PlaylistDashboardResponse.PlainTextError(400, "corpo da requisição inválido (esperado JSON com \"name\").");
        }

        if (request is null || string.IsNullOrWhiteSpace(request.Name))
        {
            return PlaylistDashboardResponse.PlainTextError(400, "nome do Programa não pode ser vazio.");
        }

        var (ok, error, program) = CartucheiraFileStore.CreateProgram(rootFolder, request.Name);
        if (!ok || program is null)
        {
            return PlaylistDashboardResponse.PlainTextError(500, error ?? "erro desconhecido.");
        }

        return PlaylistDashboardResponse.Json(JsonSerializer.Serialize(new CartucheiraProgramDto(program.Id, program.Name), JsonOptions), 201);
    }

    private static PlaylistDashboardResponse HandleListCartridges(string? rootFolder, string? queryString, AuthenticatedDashboardUser user)
    {
        var programId = ParseQueryValue(queryString, "programId");
        if (string.IsNullOrWhiteSpace(rootFolder) || string.IsNullOrWhiteSpace(programId))
        {
            return PlaylistDashboardResponse.PlainTextError(400, "\"programId\" é obrigatório.");
        }

        var (ok, error, cartridges) = CartucheiraFileStore.ListCartridges(rootFolder, programId);
        if (!ok)
        {
            return PlaylistDashboardResponse.PlainTextError(400, error ?? "erro desconhecido.");
        }

        return PlaylistDashboardResponse.Json(JsonSerializer.Serialize(cartridges.Select(ToCartridgeDto).ToList(), JsonOptions));
    }

    private static PlaylistDashboardResponse HandleRenameCartridge(string? rootFolder, string? body, AuthenticatedDashboardUser user)
    {
        RenameCartridgeRequest? request;
        try
        {
            request = string.IsNullOrWhiteSpace(body) ? null : JsonSerializer.Deserialize<RenameCartridgeRequest>(body, JsonOptions);
        }
        catch (JsonException)
        {
            return PlaylistDashboardResponse.PlainTextError(400, "corpo da requisição inválido (JSON malformado).");
        }

        if (string.IsNullOrWhiteSpace(rootFolder) || request is null || string.IsNullOrWhiteSpace(request.ProgramId) || string.IsNullOrWhiteSpace(request.CartridgeId))
        {
            return PlaylistDashboardResponse.PlainTextError(400, "\"programId\" e \"cartridgeId\" são obrigatórios.");
        }

        var (ok, error, cartridge) = CartucheiraFileStore.RenameCartridge(rootFolder, request.ProgramId, request.CartridgeId, request.Title ?? string.Empty);
        if (!ok || cartridge is null)
        {
            return PlaylistDashboardResponse.PlainTextError(400, error ?? "erro desconhecido.");
        }

        return PlaylistDashboardResponse.Json(JsonSerializer.Serialize(ToCartridgeDto(cartridge), JsonOptions));
    }

    private static PlaylistDashboardResponse HandleSetCartridgeColor(string? rootFolder, string? body, AuthenticatedDashboardUser user)
    {
        SetCartridgeColorRequest? request;
        try
        {
            request = string.IsNullOrWhiteSpace(body) ? null : JsonSerializer.Deserialize<SetCartridgeColorRequest>(body, JsonOptions);
        }
        catch (JsonException)
        {
            return PlaylistDashboardResponse.PlainTextError(400, "corpo da requisição inválido (JSON malformado).");
        }

        if (string.IsNullOrWhiteSpace(rootFolder) || request is null || string.IsNullOrWhiteSpace(request.ProgramId) || string.IsNullOrWhiteSpace(request.CartridgeId))
        {
            return PlaylistDashboardResponse.PlainTextError(400, "\"programId\" e \"cartridgeId\" são obrigatórios.");
        }

        var (ok, error, cartridge) = CartucheiraFileStore.SetCartridgeColor(rootFolder, request.ProgramId, request.CartridgeId, request.Color);
        if (!ok || cartridge is null)
        {
            return PlaylistDashboardResponse.PlainTextError(400, error ?? "erro desconhecido.");
        }

        return PlaylistDashboardResponse.Json(JsonSerializer.Serialize(ToCartridgeDto(cartridge), JsonOptions));
    }

    private static PlaylistDashboardResponse HandleReorderCartridges(string? rootFolder, string? body, AuthenticatedDashboardUser user)
    {
        ReorderCartridgesRequest? request;
        try
        {
            request = string.IsNullOrWhiteSpace(body) ? null : JsonSerializer.Deserialize<ReorderCartridgesRequest>(body, JsonOptions);
        }
        catch (JsonException)
        {
            return PlaylistDashboardResponse.PlainTextError(400, "corpo da requisição inválido (JSON malformado).");
        }

        if (string.IsNullOrWhiteSpace(rootFolder) || request is null || string.IsNullOrWhiteSpace(request.ProgramId) || request.OrderedIds is null)
        {
            return PlaylistDashboardResponse.PlainTextError(400, "\"programId\" e \"orderedIds\" são obrigatórios.");
        }

        var (ok, error, cartridges) = CartucheiraFileStore.ReorderCartridges(rootFolder, request.ProgramId, request.OrderedIds);
        if (!ok)
        {
            return PlaylistDashboardResponse.PlainTextError(400, error ?? "erro desconhecido.");
        }

        return PlaylistDashboardResponse.Json(JsonSerializer.Serialize(cartridges.Select(ToCartridgeDto).ToList(), JsonOptions));
    }

    private static PlaylistDashboardResponse HandleDeleteCartridge(string? rootFolder, string? queryString, AuthenticatedDashboardUser user)
    {
        var programId = ParseQueryValue(queryString, "programId");
        var cartridgeId = ParseQueryValue(queryString, "cartridgeId");
        if (string.IsNullOrWhiteSpace(rootFolder) || string.IsNullOrWhiteSpace(programId) || string.IsNullOrWhiteSpace(cartridgeId))
        {
            return PlaylistDashboardResponse.PlainTextError(400, "\"programId\" e \"cartridgeId\" são obrigatórios.");
        }

        var (ok, error) = CartucheiraFileStore.DeleteCartridge(rootFolder, programId, cartridgeId);
        if (!ok)
        {
            return PlaylistDashboardResponse.PlainTextError(400, error ?? "erro desconhecido.");
        }

        return PlaylistDashboardResponse.Json("{}");
    }

    private static PlaylistDashboardResponse HandleUploadCartridge(string? rootFolder, string? queryString, Stream requestBodyStream, AuthenticatedDashboardUser user)
    {
        var programId = ParseQueryValue(queryString, "programId");
        var fileName = ParseQueryValue(queryString, "filename") ?? "audio";

        if (string.IsNullOrWhiteSpace(rootFolder) || string.IsNullOrWhiteSpace(programId))
        {
            return PlaylistDashboardResponse.PlainTextError(400, "\"programId\" é obrigatório (e a pasta raiz deste banco precisa estar configurada).");
        }

        var (ok, error, cartridge) = CartucheiraFileStore.UploadCartridge(rootFolder, programId, fileName, requestBodyStream);
        if (!ok || cartridge is null)
        {
            return PlaylistDashboardResponse.PlainTextError(400, error ?? "erro desconhecido.");
        }

        return PlaylistDashboardResponse.Json(JsonSerializer.Serialize(ToCartridgeDto(cartridge), JsonOptions));
    }

    private static CartucheiraCartridgeDto ToCartridgeDto(CartucheiraCartridgeRecord cartridge) =>
        new(cartridge.Id, cartridge.Order, cartridge.Title, cartridge.FileName, cartridge.Color, cartridge.Kind);

    /// <summary>Sprint NDI-Receptor (2026-12-20) — "Buscar fontes NDI" da dashboard. Nunca lança (ver <c>NdiFinder.FindSources</c>): sem NDI Runtime nesta máquina, devolve lista vazia.</summary>
    private static PlaylistDashboardResponse HandleListNdiSources()
    {
        var sources = CartucheiraVideo.Ndi.NdiFinder.FindSources();
        return PlaylistDashboardResponse.Json(JsonSerializer.Serialize(sources, JsonOptions));
    }

    private static PlaylistDashboardResponse HandleCreateNdiCartridge(string? rootFolder, string? body, AuthenticatedDashboardUser user)
    {
        if (string.IsNullOrWhiteSpace(rootFolder))
        {
            return PlaylistDashboardResponse.PlainTextError(400, "pasta raiz deste banco ainda não foi configurada em Configurações → Cartucheira, no app da Cartucheira (desktop).");
        }

        CreateNdiCartridgeRequest? request;
        try
        {
            request = string.IsNullOrWhiteSpace(body) ? null : JsonSerializer.Deserialize<CreateNdiCartridgeRequest>(body, JsonOptions);
        }
        catch (JsonException)
        {
            return PlaylistDashboardResponse.PlainTextError(400, "corpo da requisição inválido (esperado JSON com \"programId\" e \"ndiSourceName\").");
        }

        if (request is null || string.IsNullOrWhiteSpace(request.ProgramId) || string.IsNullOrWhiteSpace(request.NdiSourceName))
        {
            return PlaylistDashboardResponse.PlainTextError(400, "\"programId\" e \"ndiSourceName\" são obrigatórios.");
        }

        var (ok, error, cartridge) = CartucheiraFileStore.CreateNdiCartridge(rootFolder, request.ProgramId, request.Title ?? request.NdiSourceName, request.NdiSourceName, request.Color);
        if (!ok || cartridge is null)
        {
            return PlaylistDashboardResponse.PlainTextError(400, error ?? "erro desconhecido.");
        }

        return PlaylistDashboardResponse.Json(JsonSerializer.Serialize(ToCartridgeDto(cartridge), JsonOptions));
    }

    private static LaudaDto ToLaudaDto(PlaylistLaudaRecord lauda) => new(
        lauda.Id,
        lauda.Order,
        lauda.Title,
        lauda.Type,
        lauda.FileName,
        lauda.GcFields,
        lauda.TpText,
        lauda.OffText,
        lauda.ImageFileNames,
        lauda.DurationPlanned,
        lauda.Duration,
        lauda.Status,
        lauda.Notes,
        lauda.VideoUrl);

    private static string? ParseQueryValue(string? queryString, string key)
    {
        if (string.IsNullOrWhiteSpace(queryString))
        {
            return null;
        }

        foreach (var pair in queryString.Split('&'))
        {
            var parts = pair.Split('=', 2);
            if (parts.Length == 2 && string.Equals(Uri.UnescapeDataString(parts[0]), key, StringComparison.OrdinalIgnoreCase))
            {
                return Uri.UnescapeDataString(parts[1]);
            }
        }

        return null;
    }

    public void Dispose()
    {
        _host?.Dispose();
        _host = null;
    }

    private sealed record ProgramDto(string Id, string Name, IReadOnlyDictionary<string, string>? DefaultGcFields);

    private sealed record UpdateProgramGcFieldsRequest(string? ProgramId, Dictionary<string, string>? DefaultGcFields);

    private sealed record EditionDto(string Id, string DateIso);

    private sealed record CreateProgramRequest(string? Name, string? DefaultBackgroundArtId, Dictionary<string, string>? DefaultGcFields);

    private sealed record BackgroundArtPresetDto(string Id, string Name);

    private sealed record UpdateLaudaRequest(
        string? LaudaId,
        string? ProgramId,
        string? EditionId,
        string? Title,
        string? Type,
        Dictionary<string, string>? GcFields,
        string? TpText,
        string? OffText,
        string? DurationPlanned,
        string? Notes,
        string? VideoUrl = null);

    private sealed record ReorderLaudasRequest(string? ProgramId, string? EditionId, List<string>? OrderedIds);

    private sealed record CreateEditionRequest(string? ProgramId, string? Date);

    private sealed record LaudaDto(
        string Id,
        int Order,
        string Title,
        string Type,
        string FileName,
        IReadOnlyDictionary<string, string> GcFields,
        string? TpText,
        string? OffText,
        IReadOnlyList<string> Images,
        string? DurationPlanned,
        string? Duration,
        string Status,
        string? Notes,
        string? VideoUrl);

    private sealed record CreateLaudaRequest(
        string? ProgramId,
        string? EditionId,
        string? Title,
        string? Type,
        Dictionary<string, string>? GcFields,
        string? TpText,
        string? OffText,
        string? DurationPlanned,
        string? Notes,
        string? VideoUrl = null);

    private sealed record UploadResultDto(string FileName);

    private sealed record CartucheiraProgramDto(string Id, string Name);

    private sealed record CreateCartucheiraProgramRequest(string? Name);

    private sealed record CartucheiraCartridgeDto(string Id, int Order, string Title, string FileName, string? Color, string? Kind);

    private sealed record CreateNdiCartridgeRequest(string? ProgramId, string? Title, string? NdiSourceName, string? Color);

    private sealed record RenameCartridgeRequest(string? ProgramId, string? CartridgeId, string? Title);

    private sealed record SetCartridgeColorRequest(string? ProgramId, string? CartridgeId, string? Color);

    private sealed record ReorderCartridgesRequest(string? ProgramId, List<string>? OrderedIds);

    private sealed record LoginRequest(string? Username, string? Password);

    private sealed record AuthUserDto(string Id, string Username, bool IsAdmin, IReadOnlyList<string> AllowedProgramIds);

    private sealed record DashboardUserDto(string Id, string Username, bool IsAdmin, IReadOnlyList<string> AllowedProgramIds);

    private sealed record CreateUserRequest(string? Username, string? Password, bool IsAdmin, List<string>? AllowedProgramIds);

    private sealed record UpdateUserPermissionsRequest(string? Id, bool IsAdmin, List<string>? AllowedProgramIds);

    private sealed record ResetPasswordRequest(string? Id, string? NewPassword);
}
