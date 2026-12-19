namespace CartucheiraVideo.Configuration;

/// <summary>
/// Sprint Separação-Sistema-Player (2026-12-07, pedido do usuário "precisaria dividir esse
/// software... ter o sistema rodando independente da cartucheira, e a cartucheira e o acesso web
/// acessam o sistema"): subconjunto das configurações da Cartucheira que o `CartucheiraVideo.
/// SystemHost` (Serviço do Windows novo, hospeda a dashboard de Programação — Playlist/Usuários/
/// Vinhetas/Trilhas) precisa pra funcionar SEM a Cartucheira aberta.
///
/// Decisão confirmada com o usuário (AskUserQuestion, 2026-12-07): a EDIÇÃO continua só pela janela
/// de Configurações do Cartucheira (WPF) — nenhuma tela nova nesta sprint. O que muda é ONDE esse
/// subconjunto é gravado: antes, só dentro de `AppSettingsSnapshot`
/// (`%AppData%\CartucheiraVideo\settings.json`, por USUÁRIO do Windows — errado pra um Serviço, que
/// roda como LocalSystem e não tem acesso garantido ao perfil de um usuário específico). Agora,
/// toda vez que Configurações é salvo, a Presentation grava TAMBÉM este arquivo em
/// `%ProgramData%\CartucheiraVideo\system-config.json` (ver <see cref="SystemHostSettingsStore"/>) —
/// mesmo princípio já usado pelo NDI (`%ProgramData%\NDI\ndi-config.v1.json`, config de MÁQUINA, não
/// de usuário). `AppSettingsSnapshot` continua sendo a fonte da verdade (quem edita é sempre ele);
/// este arquivo é só uma CÓPIA de leitura, exportada a cada Salvar — nunca editado diretamente pelo
/// SystemHost nem por mais ninguém.
/// </summary>
public sealed class SystemHostSettings
{
    /// <summary>Espelho de <see cref="PlaylistSettingsSnapshot.RootFolder"/>.</summary>
    public string? PlaylistRootFolder { get; set; }

    /// <summary>Espelho de <see cref="PlaylistSettingsSnapshot.DashboardPort"/>.</summary>
    public int DashboardPort { get; set; } = 7077;

    /// <summary>Espelho de <see cref="CartridgeSettingsSnapshot.VinhetasFolderPath"/>.</summary>
    public string? VinhetasRootFolder { get; set; }

    /// <summary>Espelho de <see cref="CartridgeSettingsSnapshot.TrilhasFolderPath"/>.</summary>
    public string? TrilhasRootFolder { get; set; }

    /// <summary>
    /// Espelho de <see cref="CartridgeSettingsSnapshot.VideosVinhetasFolderPath"/>. Sprint
    /// Vídeos-Botoneira, revisão "abas dentro de cada card" (2026-12-19) — banco de cartuchos de
    /// vídeo/imagem ligado à aba "Vídeo" do card de Vinhetas, registrado na dashboard com
    /// <c>bankKey="videos-vinhetas"</c> (ver SystemDashboardCoordinator). Era um banco único
    /// (<c>VideosRootFolder</c>, <c>bankKey="videos"</c>, Sprint Vídeos-Painel 2026-12-18) — dividido
    /// em dois a pedido do usuário (conteúdo independente por card; o canal de saída continua único).
    /// </summary>
    public string? VideosVinhetasRootFolder { get; set; }

    /// <summary>Mesma ideia de <see cref="VideosVinhetasRootFolder"/>, pra aba "Vídeo" do card de Trilhas (<c>bankKey="videos-trilhas"</c>).</summary>
    public string? VideosTrilhasRootFolder { get; set; }

    /// <summary>
    /// Espelho de <see cref="GcSettingsSnapshot.FieldLayout"/> — só os NOMES importam pro SystemHost
    /// (usados pra travar quais chaves um Programa/Lauda pode gravar em `DefaultGcFields`/`GcFields`,
    /// ver `FilterGcFieldsToGlobalFieldLayout` no coordinator novo); X/Y/Width/Height/FontSizePt
    /// vêm junto só por serem o mesmo objeto, sem uso nenhum do lado do SystemHost.
    /// </summary>
    public List<GcFieldLayout> GcFieldLayout { get; set; } = new();

    /// <summary>Espelho de <see cref="AppSettingsSnapshot.BackgroundArtPresets"/> — só Id/Name importam (o &lt;select&gt; do formulário "Novo Programa" da dashboard), mas o tipo inteiro é reaproveitado por simplicidade (mesmo já acontecia dentro do processo único).</summary>
    public List<BackgroundArtPreset> BackgroundArtPresets { get; set; } = new();
}
