using System.Text.Json;

namespace CartucheiraVideo.Infrastructure.Playlist;

/// <summary>
/// Um Programa cadastrado, no vocabulário cru desta camada (só strings — quem traduz pro
/// <c>Core.PlaylistProgram</c> é a Presentation). <see cref="DefaultBackgroundArtId"/> — Sprint 3
/// (2026-11-16, pedido do usuário "cada programa vai ter o seu fundo") — é o <c>Id</c> de um
/// <c>BackgroundArtPreset</c> já cadastrado em Configurações → Arte de Fundo (Presentation/
/// Configuration; esta camada nunca conhece esse tipo, só guarda o Id cru) — nulo/vazio quando o
/// Programa não tem um fundo padrão escolhido.
///
/// <see cref="DefaultGcFields"/> — Sprint GC (2026-11-17, pedido do usuário "tem que ter um campo
/// no setup do programa para colocar o GC padrao, que aquele texto que ficara qd nada tiver para
/// ser enviado"): mesmo formato livre nome→valor de <c>Core.PlaylistLauda.GcFields</c>, só que aqui
/// é o conjunto que fica no ar sempre que nenhuma Lauda específica estiver mandando o seu próprio
/// (ver <c>Presentation.ViewModels.GcViewModel</c>) — nunca vazio por engano vira "sem GC nenhum
/// no ar" (a Cartucheira esconde o Título do vMix em vez de mandar campos em branco), decisão
/// deliberada igual à de <c>ActiveBackgroundArtId</c> nulo pra Arte de Fundo.
/// </summary>
public sealed record PlaylistProgramRecord(string Id, string Name, string FolderName, string? DefaultBackgroundArtId, IReadOnlyDictionary<string, string>? DefaultGcFields = null);

/// <summary>Uma Edição (Data) de um Programa, no vocabulário cru desta camada.</summary>
public sealed record PlaylistEditionRecord(string Id, string DateIso, string FolderName, string FolderPath);

/// <summary>
/// Uma Lauda do Espelho de uma Edição, no vocabulário cru desta camada (só strings/listas — quem
/// traduz pro <c>Core.PlaylistLauda</c> é a Presentation) — Sprint Playlist-Dashboard, Sprint 2
/// (2026-11-15). <see cref="Status"/> é o nome cru gravado no disco (ex.: "PendingIngest"/"Ready"),
/// casando com <c>Core.PlaylistLaudaStatus</c>.
/// </summary>
public sealed record PlaylistLaudaRecord(
    string Id,
    int Order,
    string Title,
    string Type,
    string FileName,
    Dictionary<string, string> GcFields,
    string? TpText,
    string? OffText,
    IReadOnlyList<string> ImageFileNames,
    string? DurationPlanned,
    string? Duration,
    string Status,
    string? Notes,
    string? VideoUrl);

/// <summary>Qual dos dois tipos de arquivo que uma Lauda aceita está sendo enviado — Sprint 2 (2026-11-15).</summary>
public enum PlaylistUploadKind
{
    Video,
    Image
}

/// <summary>
/// Leitura/escrita em disco do módulo Playlist — Sprint Playlist-Dashboard (2026-11-14, ver
/// arquitetura/playlist-modulo-roteiro.md). Mesmo princípio de isolamento já usado por todo o
/// projeto entre os 7 projetos fixos (regra em arquitetura-sistema.md §7): este projeto não conhece
/// <c>CartucheiraVideo.Core</c> — fala só em strings/datas cruas (<see cref="PlaylistProgramRecord"/>/
/// <see cref="PlaylistEditionRecord"/>), e é a Presentation (<c>PlaylistDashboardCoordinator</c>) quem
/// traduz isso pros objetos de domínio (<c>Core.PlaylistProgram</c>/<c>PlaylistEdition</c>).
///
/// Estrutura em disco, dentro da pasta raiz configurada em Configurações → Playlist:
/// <list type="bullet">
/// <item><c>{Raiz}\programs.json</c> — índice de todos os Programas (Id/Nome/nome da pasta).</item>
/// <item><c>{Raiz}\{PastaDoPrograma}\editions.json</c> — índice das Edições (Datas) daquele Programa.</item>
/// <item><c>{Raiz}\{PastaDoPrograma}\{PastaDaData}\playlist.json</c> — itens da Playlist daquela
/// Edição (Sprint 1: sempre vazio — nenhum ingest ainda).</item>
/// </list>
///
/// Nomes de pasta são derivados do nome digitado (<see cref="SanitizeFolderName"/>, troca caractere
/// inválido de pasta do Windows por "_") mas a IDENTIDADE real de cada Programa/Edição é sempre o
/// <c>Id</c> (Guid) gravado no índice — uma futura sprint de renomear Programa só precisa atualizar o
/// índice, nunca mover arquivo (mesma regra de "nunca usar string pra identidade" do Core, aplicada
/// aqui do lado de fora dele).
///
/// Nunca lança: toda falha de disco (permissão, caminho inválido, pasta raiz não configurada) vira
/// <c>(false, mensagem)</c> — quem chama decide o que mostrar/logar, mesmo princípio já usado por
/// <c>VMixClient</c>/<c>NdiFirewallGuard</c>.
/// </summary>
public static class PlaylistFileStore
{
    private const string ProgramsIndexFileName = "programs.json";
    private const string EditionsIndexFileName = "editions.json";
    private const string ManifestFileName = "playlist.json";

    /// <summary>Valores crus de <c>Status</c> gravados no disco — precisam casar com os nomes de <c>Core.PlaylistLaudaStatus</c> (esta camada não referencia o enum do Core de propósito, ver comentário de classe).</summary>
    private const string PendingIngestStatus = "PendingIngest";
    private const string ReadyStatus = "Ready";

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static (bool Ok, string? Error, IReadOnlyList<PlaylistProgramRecord> Programs) ListPrograms(string rootFolder)
    {
        if (string.IsNullOrWhiteSpace(rootFolder))
        {
            return (false, "pasta raiz da Playlist não configurada.", Array.Empty<PlaylistProgramRecord>());
        }

        var (ok, error, index) = ReadProgramsIndex(rootFolder);
        return ok
            ? (true, null, index!.Programs.Select(ToProgramRecord).ToList())
            : (false, error, Array.Empty<PlaylistProgramRecord>());
    }

    /// <summary>
    /// <paramref name="defaultBackgroundArtId"/> — Sprint 3 (2026-11-16): opcional, Id de um preset de Arte de Fundo já cadastrado (esta camada não valida se o Id existe de verdade — quem tem a lista de presets é a Presentation; um Id que não bate com nenhum preset mais tarde é só ignorado na hora de usar, nunca vira erro aqui).
    /// <paramref name="defaultGcFields"/> — Sprint GC (2026-11-17): opcional, campos nome→valor do "GC padrão" deste Programa (ver <see cref="PlaylistProgramRecord.DefaultGcFields"/>); nulo/vazio é um Programa sem GC padrão nenhum.
    /// </summary>
    public static (bool Ok, string? Error, PlaylistProgramRecord? Program) CreateProgram(string rootFolder, string name, string? defaultBackgroundArtId = null, Dictionary<string, string>? defaultGcFields = null)
    {
        if (string.IsNullOrWhiteSpace(rootFolder))
        {
            return (false, "pasta raiz da Playlist não configurada.", null);
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            return (false, "nome do Programa não pode ser vazio.", null);
        }

        try
        {
            Directory.CreateDirectory(rootFolder);

            var (ok, error, index) = ReadProgramsIndex(rootFolder);
            if (!ok)
            {
                return (false, error, null);
            }

            var folderName = MakeUniqueFolderName(rootFolder, name.Trim());
            Directory.CreateDirectory(Path.Combine(rootFolder, folderName));

            var entry = new ProgramEntryDto(
                Guid.NewGuid().ToString(),
                name.Trim(),
                folderName,
                string.IsNullOrWhiteSpace(defaultBackgroundArtId) ? null : defaultBackgroundArtId,
                defaultGcFields is { Count: > 0 } ? defaultGcFields : null);
            index!.Programs.Add(entry);

            var writeError = WriteJson(Path.Combine(rootFolder, ProgramsIndexFileName), index);
            if (writeError is not null)
            {
                return (false, writeError, null);
            }

            return (true, null, ToProgramRecord(entry));
        }
        catch (Exception ex)
        {
            return (false, ex.Message, null);
        }
    }

    /// <summary>
    /// Sprint GC-Campos-Fixos (2026-11-17, pedido do usuário "o melhor será ter esses campos na
    /// lauda do GC e aí o produtor só preenche as infos"): até aqui <see cref="DefaultGcFields"/> só
    /// dava pra definir na HORA DE CRIAR o Programa (<see cref="CreateProgram"/>) — pendência "0l"
    /// ("não dá pra editar Programa depois de criado"). Este método resolve especificamente essa
    /// parte (só os campos do GC — nome/fundo padrão continuam sem edição, fora do escopo pedido).
    /// Substitui o dicionário inteiro (não faz merge) — a tela chama isto sempre com o conjunto
    /// completo de campos que devem existir dali pra frente.
    /// </summary>
    public static (bool Ok, string? Error, PlaylistProgramRecord? Program) UpdateProgramDefaultGcFields(string rootFolder, string programId, Dictionary<string, string>? defaultGcFields)
    {
        if (string.IsNullOrWhiteSpace(rootFolder))
        {
            return (false, "pasta raiz da Playlist não configurada.", null);
        }

        if (string.IsNullOrWhiteSpace(programId))
        {
            return (false, "Programa não encontrado.", null);
        }

        try
        {
            var (ok, error, index) = ReadProgramsIndex(rootFolder);
            if (!ok)
            {
                return (false, error, null);
            }

            var entryIndex = index!.Programs.FindIndex(p => string.Equals(p.Id, programId, StringComparison.OrdinalIgnoreCase));
            if (entryIndex < 0)
            {
                return (false, "Programa não encontrado.", null);
            }

            var updatedEntry = index.Programs[entryIndex] with
            {
                DefaultGcFields = defaultGcFields is { Count: > 0 } ? defaultGcFields : null
            };
            index.Programs[entryIndex] = updatedEntry;

            var writeError = WriteJson(Path.Combine(rootFolder, ProgramsIndexFileName), index);
            if (writeError is not null)
            {
                return (false, writeError, null);
            }

            return (true, null, ToProgramRecord(updatedEntry));
        }
        catch (Exception ex)
        {
            return (false, ex.Message, null);
        }
    }

    private static PlaylistProgramRecord ToProgramRecord(ProgramEntryDto dto) =>
        new(dto.Id, dto.Name, dto.FolderName, dto.DefaultBackgroundArtId, dto.DefaultGcFields);

    /// <summary>
    /// Busca um Programa pelo Id — Sprint 3 (2026-11-16): exposto publicamente (até então
    /// <see cref="FindProgram"/> era só uso interno) porque a Presentation precisa ler
    /// <see cref="PlaylistProgramRecord.DefaultBackgroundArtId"/> na hora de "abrir o dia" (carregar
    /// a Playlist real num Deck), pra saber se troca a Arte de Fundo ativa.
    /// </summary>
    public static (bool Ok, string? Error, PlaylistProgramRecord? Program) GetProgram(string rootFolder, string programId) =>
        FindProgram(rootFolder, programId);

    public static (bool Ok, string? Error, IReadOnlyList<PlaylistEditionRecord> Editions) ListEditions(string rootFolder, string programId)
    {
        var (programOk, programError, program) = FindProgram(rootFolder, programId);
        if (!programOk || program is null)
        {
            return (false, programError ?? "Programa não encontrado.", Array.Empty<PlaylistEditionRecord>());
        }

        var (ok, error, index) = ReadEditionsIndex(rootFolder, program.FolderName);
        if (!ok)
        {
            return (false, error, Array.Empty<PlaylistEditionRecord>());
        }

        var programFolder = Path.Combine(rootFolder, program.FolderName);
        var editions = index!.Editions
            .Select(e => new PlaylistEditionRecord(e.Id, e.DateIso, e.FolderName, Path.Combine(programFolder, e.FolderName)))
            .ToList();
        return (true, null, editions);
    }

    public static (bool Ok, string? Error, PlaylistEditionRecord? Edition) CreateEdition(string rootFolder, string programId, DateOnly date)
    {
        var (programOk, programError, program) = FindProgram(rootFolder, programId);
        if (!programOk || program is null)
        {
            return (false, programError ?? "Programa não encontrado.", null);
        }

        try
        {
            var programFolder = Path.Combine(rootFolder, program.FolderName);
            Directory.CreateDirectory(programFolder);

            var (ok, error, index) = ReadEditionsIndex(rootFolder, program.FolderName);
            if (!ok)
            {
                return (false, error, null);
            }

            var dateIso = date.ToString("yyyy-MM-dd");
            if (index!.Editions.Any(e => e.DateIso == dateIso))
            {
                return (false, $"já existe uma Playlist cadastrada para {dateIso} neste Programa.", null);
            }

            var folderName = MakeUniqueFolderName(programFolder, dateIso);
            var editionFolder = Path.Combine(programFolder, folderName);
            Directory.CreateDirectory(editionFolder);

            var entry = new EditionEntryDto(Guid.NewGuid().ToString(), dateIso, folderName);
            index.Editions.Add(entry);

            var writeIndexError = WriteJson(Path.Combine(programFolder, EditionsIndexFileName), index);
            if (writeIndexError is not null)
            {
                return (false, writeIndexError, null);
            }

            var manifestError = WriteJson(Path.Combine(editionFolder, ManifestFileName), new PlaylistManifestDto(new List<PlaylistLaudaDto>()));
            if (manifestError is not null)
            {
                return (false, manifestError, null);
            }

            return (true, null, new PlaylistEditionRecord(entry.Id, entry.DateIso, entry.FolderName, editionFolder));
        }
        catch (Exception ex)
        {
            return (false, ex.Message, null);
        }
    }

    /// <summary>Lista as Laudas do Espelho de uma Edição, já ordenadas por <c>Order</c> — Sprint 2 (2026-11-15).</summary>
    public static (bool Ok, string? Error, IReadOnlyList<PlaylistLaudaRecord> Laudas) ListLaudas(string rootFolder, string programId, string editionId)
    {
        var (resolveOk, resolveError, editionFolder) = ResolveEditionFolder(rootFolder, programId, editionId);
        if (!resolveOk || editionFolder is null)
        {
            return (false, resolveError, Array.Empty<PlaylistLaudaRecord>());
        }

        var (ok, error, manifest) = ReadManifest(editionFolder);
        if (!ok)
        {
            return (false, error, Array.Empty<PlaylistLaudaRecord>());
        }

        var laudas = manifest!.Laudas.OrderBy(l => l.Order).Select(ToRecord).ToList();
        return (true, null, laudas);
    }

    /// <summary>
    /// Cria uma Lauda nova no fim do Espelho (sem reordenação ainda — próxima sprint) — Sprint 2
    /// (2026-11-15). Não recebe VT/Imagens aqui: os dois são enviados depois, já com o Id da Lauda
    /// criada, via <see cref="SaveUploadedFile"/>.
    /// </summary>
    public static (bool Ok, string? Error, PlaylistLaudaRecord? Lauda) CreateLauda(
        string rootFolder,
        string programId,
        string editionId,
        string? title,
        string? type,
        Dictionary<string, string>? gcFields,
        string? tpText,
        string? offText,
        string? durationPlanned,
        string? notes,
        string? videoUrl = null)
    {
        // Pedido do usuário (2026-11-15): nenhum campo da Lauda, inclusive o Título, é obrigatório
        // de verdade pra salvar — qualquer campo em branco (Tipo, GC, TP, OFF, Duração, Observações
        // e, desde esta mudança, também o Título) é um caso válido, não um erro. Uma Lauda sem
        // Título nenhum ainda precisa de algo pra mostrar na lista — "(sem título)" só na exibição,
        // nunca grava um valor inventado no lugar do que o produtor realmente digitou (ou não
        // digitou).
        var resolvedTitle = string.IsNullOrWhiteSpace(title) ? "(sem título)" : title.Trim();

        // Sprint NDI/URL-Lauda (2026-12-18): ver comentário completo de Core.PlaylistLauda.VideoUrl.
        // Validado AQUI (camada que escreve em disco), não no Core (que só guarda dado) — rejeita
        // qualquer coisa que não seja uma URL http/https bem formada, e especificamente qualquer link
        // youtube.com/youtu.be (decisão explícita do usuário: sem extração real de YouTube).
        if (!TryValidateVideoUrl(videoUrl, out var videoUrlError, out var normalizedVideoUrl))
        {
            return (false, videoUrlError, null);
        }

        var (resolveOk, resolveError, editionFolder) = ResolveEditionFolder(rootFolder, programId, editionId);
        if (!resolveOk || editionFolder is null)
        {
            return (false, resolveError, null);
        }

        var (ok, error, manifest) = ReadManifest(editionFolder);
        if (!ok)
        {
            return (false, error, null);
        }

        var nextOrder = manifest!.Laudas.Count == 0 ? 1 : manifest.Laudas.Max(l => l.Order) + 1;
        var entry = new PlaylistLaudaDto(
            Guid.NewGuid().ToString(),
            nextOrder,
            resolvedTitle,
            (type ?? string.Empty).Trim(),
            string.Empty,
            gcFields ?? new Dictionary<string, string>(),
            tpText,
            offText,
            new List<string>(),
            durationPlanned,
            null,
            null,
            null,
            PendingIngestStatus,
            notes,
            normalizedVideoUrl);
        manifest.Laudas.Add(entry);

        var writeError = WriteManifest(editionFolder, manifest);
        return writeError is not null ? (false, writeError, null) : (true, null, ToRecord(entry));
    }

    /// <summary>
    /// Sprint NDI/URL-Lauda (2026-12-18): valida <see cref="Core.PlaylistLauda.VideoUrl"/> antes de
    /// gravar — vazio/nulo é sempre válido (Lauda sem vídeo por URL). Quando preenchido, precisa ser
    /// uma URL absoluta http/https (o LibVLC abre isso como stream de rede, ver
    /// <c>Engine.PlaybackEngine.Load</c>) e, por decisão explícita do usuário neste roteiro, NUNCA um
    /// link youtube.com/youtu.be — ver comentário completo em <c>Core.PlaylistLauda.VideoUrl</c> pro
    /// racional completo (ToS do YouTube + fragilidade de manutenção de uma ferramenta de extração).
    /// </summary>
    private static bool TryValidateVideoUrl(string? videoUrl, out string? error, out string? normalized)
    {
        error = null;
        normalized = null;

        if (string.IsNullOrWhiteSpace(videoUrl))
        {
            return true;
        }

        var trimmed = videoUrl.Trim();

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            error = "URL de vídeo precisa ser um link http/https completo (ex.: https://meuservidor.com/video.mp4).";
            return false;
        }

        var host = uri.Host.ToLowerInvariant();
        if (host.Contains("youtube.com") || host.Contains("youtu.be"))
        {
            error = "Links do YouTube (youtube.com/youtu.be) não são aceitos aqui — a Cartucheira não faz extração de stream do YouTube (violaria os Termos de Serviço do YouTube). Use o link direto de um ARQUIVO de vídeo (ex.: um .mp4 hospedado em outro servidor/CDN ou um link direto do Google Drive).";
            return false;
        }

        normalized = trimmed;
        return true;
    }

    /// <summary>
    /// Atualiza os campos de metadado de uma Lauda já existente — Sprint 3 (2026-11-16, pedido do
    /// usuário "poder abrir cada lauda e poder editar ela e salvar"). Só os campos que o produtor
    /// edita no formulário mudam aqui (mesmo princípio "nenhum campo é obrigatório" da v1.0.84,
    /// vale também editando: título em branco também cai pra "(sem título)"); FileName/
    /// ImageFileNames/Status/Duration/Resolution/Codec (tudo que é preenchido pelo upload de VT/
    /// imagem, não pelo formulário) ficam intocados.
    /// </summary>
    public static (bool Ok, string? Error, PlaylistLaudaRecord? Lauda) UpdateLauda(
        string rootFolder,
        string programId,
        string editionId,
        string laudaId,
        string? title,
        string? type,
        Dictionary<string, string>? gcFields,
        string? tpText,
        string? offText,
        string? durationPlanned,
        string? notes,
        string? videoUrl = null)
    {
        var resolvedTitle = string.IsNullOrWhiteSpace(title) ? "(sem título)" : title.Trim();

        // Sprint NDI/URL-Lauda (2026-12-18): mesma validação de CreateLauda — ver comentário completo
        // de TryValidateVideoUrl.
        if (!TryValidateVideoUrl(videoUrl, out var videoUrlError, out var normalizedVideoUrl))
        {
            return (false, videoUrlError, null);
        }

        var (resolveOk, resolveError, editionFolder) = ResolveEditionFolder(rootFolder, programId, editionId);
        if (!resolveOk || editionFolder is null)
        {
            return (false, resolveError, null);
        }

        var (ok, error, manifest) = ReadManifest(editionFolder);
        if (!ok)
        {
            return (false, error, null);
        }

        var index = manifest!.Laudas.FindIndex(l => string.Equals(l.Id, laudaId, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            return (false, "Lauda não encontrada.", null);
        }

        var current = manifest.Laudas[index];
        var updated = current with
        {
            Title = resolvedTitle,
            Type = (type ?? string.Empty).Trim(),
            GcFields = gcFields ?? new Dictionary<string, string>(),
            TpText = tpText,
            OffText = offText,
            DurationPlanned = durationPlanned,
            Notes = notes,
            VideoUrl = normalizedVideoUrl
        };
        manifest.Laudas[index] = updated;

        var writeError = WriteManifest(editionFolder, manifest);
        return writeError is not null ? (false, writeError, null) : (true, null, ToRecord(updated));
    }

    /// <summary>
    /// Reordena as Laudas do Espelho conforme uma sequência de Ids dada pelo cliente (arrastar e
    /// soltar na dashboard) — Sprint 3 (2026-11-16). Nunca lança: se <paramref name="orderedIds"/>
    /// não bater exatamente com o conjunto de Ids existentes (faltando algum, repetido, ou com Id
    /// desconhecido), rejeita com erro em vez de aplicar uma reordenação parcial/inconsistente.
    /// </summary>
    public static (bool Ok, string? Error, IReadOnlyList<PlaylistLaudaRecord> Laudas) ReorderLaudas(
        string rootFolder,
        string programId,
        string editionId,
        IReadOnlyList<string> orderedIds)
    {
        var (resolveOk, resolveError, editionFolder) = ResolveEditionFolder(rootFolder, programId, editionId);
        if (!resolveOk || editionFolder is null)
        {
            return (false, resolveError, Array.Empty<PlaylistLaudaRecord>());
        }

        var (ok, error, manifest) = ReadManifest(editionFolder);
        if (!ok)
        {
            return (false, error, Array.Empty<PlaylistLaudaRecord>());
        }

        var currentIds = manifest!.Laudas.Select(l => l.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var givenIds = orderedIds.ToList();
        if (givenIds.Count != currentIds.Count || !givenIds.All(id => currentIds.Contains(id)) || givenIds.Distinct(StringComparer.OrdinalIgnoreCase).Count() != givenIds.Count)
        {
            return (false, "a lista de Laudas enviada para reordenar não bate com as Laudas existentes dessa Edição.", Array.Empty<PlaylistLaudaRecord>());
        }

        var byId = manifest.Laudas.ToDictionary(l => l.Id, l => l, StringComparer.OrdinalIgnoreCase);
        var reordered = new List<PlaylistLaudaDto>();
        for (var i = 0; i < givenIds.Count; i++)
        {
            reordered.Add(byId[givenIds[i]] with { Order = i + 1 });
        }
        var updatedManifest = manifest with { Laudas = reordered };

        var writeError = WriteManifest(editionFolder, updatedManifest);
        return writeError is not null
            ? (false, writeError, Array.Empty<PlaylistLaudaRecord>())
            : (true, null, reordered.OrderBy(l => l.Order).Select(ToRecord).ToList());
    }

    /// <summary>
    /// Grava um arquivo recebido da dashboard (VT ou imagem de apoio) no disco e atualiza a Lauda
    /// correspondente no manifesto — Sprint 2 (2026-11-15). Sem validação real de conteúdo ainda
    /// (nenhuma checagem de que é realmente um vídeo/imagem válido — fica pra uma sprint futura,
    /// mesmo princípio já registrado desde a Sprint 1); só grava os bytes recebidos e confia no nome/
    /// extensão informados pelo navegador. VT grava direto na pasta da Edição; imagens vão pra uma
    /// subpasta "imagens" (evita misturar os dois tipos de arquivo na mesma pasta que futuramente o
    /// ingest de VT vai escanear).
    /// </summary>
    public static (bool Ok, string? Error, string? SavedFileName) SaveUploadedFile(
        string rootFolder,
        string programId,
        string editionId,
        string laudaId,
        PlaylistUploadKind kind,
        string requestedFileName,
        Stream content)
    {
        var (resolveOk, resolveError, editionFolder) = ResolveEditionFolder(rootFolder, programId, editionId);
        if (!resolveOk || editionFolder is null)
        {
            return (false, resolveError, null);
        }

        try
        {
            var targetFolder = kind == PlaylistUploadKind.Image ? Path.Combine(editionFolder, "imagens") : editionFolder;
            Directory.CreateDirectory(targetFolder);

            var finalName = MakeUniqueFileName(targetFolder, string.IsNullOrWhiteSpace(requestedFileName) ? "arquivo" : requestedFileName);

            using (var fileStream = File.Create(Path.Combine(targetFolder, finalName)))
            {
                content.CopyTo(fileStream);
            }

            var (ok, error, manifest) = ReadManifest(editionFolder);
            if (!ok)
            {
                return (false, error, null);
            }

            var index = manifest!.Laudas.FindIndex(l => string.Equals(l.Id, laudaId, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                return (false, "Lauda não encontrada.", null);
            }

            var current = manifest.Laudas[index];
            var updated = kind == PlaylistUploadKind.Video
                ? current with { FileName = finalName, Status = ReadyStatus }
                : current with { ImageFileNames = new List<string>(current.ImageFileNames) { finalName } };
            manifest.Laudas[index] = updated;

            var writeError = WriteManifest(editionFolder, manifest);
            return writeError is not null ? (false, writeError, null) : (true, null, finalName);
        }
        catch (Exception ex)
        {
            return (false, ex.Message, null);
        }
    }

    // Mesma cautela do fix em ReadManifest (ver comentário lá): dto.GcFields/dto.ImageFileNames
    // também são listas/dicionários não anuláveis só em tempo de compilação — um manifesto com
    // alguma Lauda sem essas chaves no JSON os deserializaria como null, e os construtores de
    // Dictionary/List lançam ArgumentNullException (não captado em lugar nenhum daqui pra cima)
    // se receberem null. Protegido aqui também, mesmo sem confirmação de que já aconteceu de
    // verdade com algum campo de Lauda (só o Laudas da raiz do manifesto, ver ReadManifest).
    private static PlaylistLaudaRecord ToRecord(PlaylistLaudaDto dto) => new(
        dto.Id,
        dto.Order,
        dto.Title,
        dto.Type,
        dto.FileName,
        new Dictionary<string, string>(dto.GcFields ?? new Dictionary<string, string>()),
        dto.TpText,
        dto.OffText,
        new List<string>(dto.ImageFileNames ?? new List<string>()),
        dto.DurationPlanned,
        dto.Duration,
        dto.Status,
        dto.Notes,
        dto.VideoUrl);

    private static (bool Ok, string? Error, string? EditionFolder) ResolveEditionFolder(string rootFolder, string programId, string editionId)
    {
        var (programOk, programError, program) = FindProgram(rootFolder, programId);
        if (!programOk || program is null)
        {
            return (false, programError ?? "Programa não encontrado.", null);
        }

        var (editionsOk, editionsError, editions) = ListEditions(rootFolder, programId);
        if (!editionsOk)
        {
            return (false, editionsError, null);
        }

        var edition = editions.FirstOrDefault(e => string.Equals(e.Id, editionId, StringComparison.OrdinalIgnoreCase));
        if (edition is null)
        {
            return (false, "Edição não encontrada.", null);
        }

        return (true, null, edition.FolderPath);
    }

    /// <summary>
    /// Causa raiz real do NullReferenceException relatado pelo usuário (2026-11-16, achado via
    /// stack trace completo da v1.0.85 — <c>CreateLauda</c> linha 261, <c>manifest!.Laudas.Count</c>):
    /// pra alguma Edição de teste específica, <c>playlist.json</c> no disco não tinha a chave
    /// "Laudas" (ou tinha ela como <c>null</c>) — o mecanismo exato de como isso aconteceu não foi
    /// confirmado (nenhum lugar deste arquivo grava um manifesto assim de propósito, ver os dois
    /// únicos construtores de <see cref="PlaylistManifestDto"/> acima), mas o <c>record</c> em si
    /// não impede isso em tempo de execução — <c>System.Text.Json</c> não aplica anotação de
    /// nulidade (só é checada em tempo de compilação), então uma chave ausente/nula no JSON vira
    /// silenciosamente uma propriedade <c>null</c> sem lançar exceção nenhuma na hora de ler.
    /// Normalizado aqui, no único lugar que lê o manifesto, em vez de em cada chamador
    /// (<see cref="ListLaudas"/>/<see cref="CreateLauda"/>/<see cref="SaveUploadedFile"/> todos
    /// ficam protegidos de uma vez) — mesmo princípio "nunca lança" já seguido no resto desta
    /// camada: nunca confiar que um dado externo (arquivo em disco) satisfaz uma garantia que só
    /// existe em tempo de compilação.
    /// </summary>
    private static (bool Ok, string? Error, PlaylistManifestDto? Manifest) ReadManifest(string editionFolder)
    {
        var (ok, error, manifest) = ReadJson<PlaylistManifestDto>(Path.Combine(editionFolder, ManifestFileName), new PlaylistManifestDto(new List<PlaylistLaudaDto>()));
        if (ok && manifest is not null && manifest.Laudas is null)
        {
            manifest = manifest with { Laudas = new List<PlaylistLaudaDto>() };
        }

        return (ok, error, manifest);
    }

    private static string? WriteManifest(string editionFolder, PlaylistManifestDto manifest) =>
        WriteJson(Path.Combine(editionFolder, ManifestFileName), manifest);

    private static (bool Ok, string? Error, PlaylistProgramRecord? Program) FindProgram(string rootFolder, string programId)
    {
        var (ok, error, programs) = ListPrograms(rootFolder);
        if (!ok)
        {
            return (false, error, null);
        }

        var match = programs.FirstOrDefault(p => string.Equals(p.Id, programId, StringComparison.OrdinalIgnoreCase));
        return match is null ? (false, "Programa não encontrado.", null) : (true, null, match);
    }

    private static (bool Ok, string? Error, ProgramsIndexDto? Index) ReadProgramsIndex(string rootFolder)
    {
        return ReadJson<ProgramsIndexDto>(Path.Combine(rootFolder, ProgramsIndexFileName), new ProgramsIndexDto(new List<ProgramEntryDto>()));
    }

    private static (bool Ok, string? Error, EditionsIndexDto? Index) ReadEditionsIndex(string rootFolder, string programFolderName)
    {
        return ReadJson<EditionsIndexDto>(Path.Combine(rootFolder, programFolderName, EditionsIndexFileName), new EditionsIndexDto(new List<EditionEntryDto>()));
    }

    private static (bool Ok, string? Error, T? Value) ReadJson<T>(string path, T fallbackWhenMissing) where T : class
    {
        try
        {
            if (!File.Exists(path))
            {
                return (true, null, fallbackWhenMissing);
            }

            var json = File.ReadAllText(path);
            var value = JsonSerializer.Deserialize<T>(json, JsonOptions);
            return (true, null, value ?? fallbackWhenMissing);
        }
        catch (Exception ex)
        {
            return (false, $"erro lendo {Path.GetFileName(path)}: {ex.Message}", null);
        }
    }

    private static string? WriteJson<T>(string path, T value)
    {
        try
        {
            var json = JsonSerializer.Serialize(value, JsonOptions);
            File.WriteAllText(path, json);
            return null;
        }
        catch (Exception ex)
        {
            return $"erro gravando {Path.GetFileName(path)}: {ex.Message}";
        }
    }

    /// <summary>Troca qualquer caractere inválido de nome de pasta do Windows (e separador de caminho) por "_", e usa "sem-nome" se o resultado ficar vazio.</summary>
    private static string SanitizeFolderName(string raw)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = raw.Trim().Select(c => invalid.Contains(c) ? '_' : c).ToArray();
        var sanitized = new string(chars).Trim();
        return string.IsNullOrWhiteSpace(sanitized) ? "sem-nome" : sanitized;
    }

    /// <summary>Sanitiza e, se já existir uma pasta com esse nome dentro de <paramref name="parentFolder"/>, acrescenta " (2)", " (3)" etc. até achar um nome livre — nunca sobrescreve uma pasta de outro Programa/Edição por coincidência de nome.</summary>
    private static string MakeUniqueFolderName(string parentFolder, string rawName)
    {
        var baseName = SanitizeFolderName(rawName);
        var candidate = baseName;
        var suffix = 2;
        while (Directory.Exists(Path.Combine(parentFolder, candidate)))
        {
            candidate = $"{baseName} ({suffix})";
            suffix++;
        }

        return candidate;
    }

    /// <summary>
    /// Mesma ideia de <see cref="MakeUniqueFolderName"/>, mas pra ARQUIVO (checa <c>File.Exists</c>,
    /// não <c>Directory.Exists</c>, e preserva a extensão ao acrescentar o sufixo " (2)") — Sprint 2
    /// (2026-11-15), usada pelo upload de VT/imagens: nunca sobrescreve um arquivo já enviado antes
    /// só porque o produtor subiu outro com o mesmo nome.
    /// </summary>
    private static string MakeUniqueFileName(string targetFolder, string rawFileName)
    {
        var sanitized = SanitizeFolderName(rawFileName);
        var extension = Path.GetExtension(sanitized);
        var nameWithoutExtension = Path.GetFileNameWithoutExtension(sanitized);
        var candidate = sanitized;
        var suffix = 2;
        while (File.Exists(Path.Combine(targetFolder, candidate)))
        {
            candidate = $"{nameWithoutExtension} ({suffix}){extension}";
            suffix++;
        }

        return candidate;
    }

    private sealed record ProgramEntryDto(string Id, string Name, string FolderName, string? DefaultBackgroundArtId = null, Dictionary<string, string>? DefaultGcFields = null);

    private sealed record ProgramsIndexDto(List<ProgramEntryDto> Programs);

    private sealed record EditionEntryDto(string Id, string DateIso, string FolderName);

    private sealed record EditionsIndexDto(List<EditionEntryDto> Editions);

    /// <summary>
    /// Formato de uma Lauda dentro do <c>playlist.json</c> de uma Edição — Sprint 2 (2026-11-15,
    /// renomeado de <c>PlaylistEntryDto</c> e expandido com os campos do Espelho: Título, Tipo, TP,
    /// OFF, Imagens, Duração prevista e Observações). <see cref="Status"/> é texto cru (ver
    /// <see cref="PendingIngestStatus"/>/<see cref="ReadyStatus"/>), nunca o enum do Core.
    /// </summary>
    private sealed record PlaylistLaudaDto(
        string Id,
        int Order,
        string Title,
        string Type,
        string FileName,
        Dictionary<string, string> GcFields,
        string? TpText,
        string? OffText,
        List<string> ImageFileNames,
        string? DurationPlanned,
        string? Duration,
        string? Resolution,
        string? Codec,
        string Status,
        string? Notes,
        string? VideoUrl = null);

    private sealed record PlaylistManifestDto(List<PlaylistLaudaDto> Laudas);
}
