using CartucheiraVideo.Configuration;
using CartucheiraVideo.Infrastructure.Playlist;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CartucheiraVideo.SystemHost;

/// <summary>
/// <see cref="BackgroundService"/> único deste Serviço do Windows — Sprint
/// Separação-Sistema-Player (2026-12-07). Dono do ciclo de vida do
/// <see cref="SystemDashboardCoordinator"/> (que por sua vez é dono do
/// <c>PlaylistDashboardHost</c>/porta TCP) e do <c>FileSystemWatcher</c> que observa
/// <c>%ProgramData%\CartucheiraVideo\system-config.json</c> — o arquivo que a Cartucheira desktop
/// exporta toda vez que Configurações → Playlist/Cartucheira/GC é salvo (ver
/// <see cref="SystemHostSettingsStore"/>). Sem esse watcher, qualquer Configuração mudada na
/// Cartucheira só valeria pro SystemHost depois de reiniciar o Serviço manualmente — o pedido
/// original do usuário era justamente o Serviço continuar de pé SEM depender da Cartucheira, então
/// também não faz sentido depender dela pra avisar "mudei algo, reinicie-se".
///
/// <see cref="_currentSettings"/> é a config mais recente já carregada do disco — lida de novo (via
/// <see cref="SystemHostSettingsStore.Load"/>) a cada partida do Serviço e a cada evento do
/// <c>FileSystemWatcher</c>; o <see cref="SystemDashboardCoordinator"/> só enxerga este campo
/// através do callback passado no construtor (<c>() => _currentSettings</c>), nunca guarda sua
/// própria cópia — mesmo princípio de "ler fresco" já documentado na classe dele.
/// </summary>
public sealed class SystemHostWorker : BackgroundService
{
    private readonly ILogger<SystemHostWorker> _logger;
    private readonly object _settingsLock = new();
    private SystemHostSettings _currentSettings = new();
    private SystemDashboardCoordinator? _coordinator;
    private FileSystemWatcher? _watcher;
    private Timer? _debounceTimer;
    private int? _firewallAppliedForPort;

    public SystemHostWorker(ILogger<SystemHostWorker> logger)
    {
        _logger = logger;
    }

    private SystemHostSettings GetCurrentSettings()
    {
        lock (_settingsLock)
        {
            return _currentSettings;
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("CartucheiraVideo.SystemHost iniciando — config compartilhada em {Path}.", SystemHostSettingsStore.DefaultFilePath);

        // Sprint NDI-Receptor (2026-12-20): precisa ser chamado uma vez por PROCESSO antes de
        // qualquer NDIlib_find_*/NDIlib_recv_* — este é um processo separado da Cartucheira desktop
        // (que já chama o equivalente no próprio OnStartup), então o estado de
        // CartucheiraVideo.Ndi.NdiRuntime não é compartilhado entre os dois. Nunca lança (mesma
        // filosofia de "funcionalidade opcional nunca derruba o programa" documentada na própria
        // classe) — sem NDI Runtime instalado nesta máquina, o botão "Buscar fontes NDI" da
        // dashboard simplesmente devolve uma lista vazia, sem erro nenhum pro operador.
        CartucheiraVideo.Ndi.NdiRuntime.Initialize();

        ReloadSettingsFromDisk();

        _coordinator = new SystemDashboardCoordinator(
            status => _logger.LogInformation("{Status}", status),
            GetCurrentSettings);

        ApplyFirewallRuleIfNeeded();
        _coordinator.ApplySettingsIfChanged();

        StartWatchingConfigFile();

        try
        {
            // Sprint Separação-Sistema-Player (2026-12-07): nenhum trabalho periódico de verdade —
            // tudo acontece reagindo ao FileSystemWatcher (ver StartWatchingConfigFile) ou às
            // requisições HTTP em si (PlaylistDashboardHost roda sua própria thread de escuta,
            // iniciada dentro de ApplySettingsIfChanged). Este laço só mantém o BackgroundService
            // "vivo" pro host genérico, igual ao padrão oficial de worker service da Microsoft.
            await Task.Delay(Timeout.Infinite, stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Esperado no shutdown (Serviço parado pelo SCM, ou Ctrl+C rodando como console) — nunca
            // um erro de verdade.
        }
    }

    /// <summary>Lê <c>system-config.json</c> do zero e substitui <see cref="_currentSettings"/> — nunca lança (mesmo contrato de <see cref="SystemHostSettingsStore.Load"/>).</summary>
    private void ReloadSettingsFromDisk()
    {
        var loaded = SystemHostSettingsStore.Load();
        lock (_settingsLock)
        {
            _currentSettings = loaded;
        }
    }

    /// <summary>
    /// Sprint Separação-Sistema-Player (2026-12-07): regra de Firewall pra porta de Programação,
    /// aplicada pelo PRÓPRIO SystemHost (antes era a Cartucheira quem abria essa porta) —
    /// <c>requiresElevation: false</c> porque o Serviço já roda como LocalSystem (ver comentário
    /// completo em <see cref="PlaylistDashboardFirewallGuard"/> sobre por que <c>runas</c>/UAC nunca
    /// funcionaria aqui). Só reaplica quando a porta muda de verdade desde a última aplicação bem
    /// sucedida — mesmo cuidado de não pedir/rodar o <c>netsh</c> de novo à toa que a Cartucheira já
    /// fazia, só que aqui nunca precisa de UAC repetido (LocalSystem sempre pode).
    /// </summary>
    private void ApplyFirewallRuleIfNeeded()
    {
        var settings = GetCurrentSettings();

        if (string.IsNullOrWhiteSpace(settings.PlaylistRootFolder))
        {
            return;
        }

        if (_firewallAppliedForPort == settings.DashboardPort)
        {
            return;
        }

        var (ok, error) = PlaylistDashboardFirewallGuard.ApplyAllowRule(
            settings.DashboardPort,
            PlaylistDashboardFirewallGuard.DashboardInboundAllowRuleName,
            requiresElevation: false);

        if (ok)
        {
            _firewallAppliedForPort = settings.DashboardPort;
            _logger.LogInformation("Firewall: porta {Port} liberada pra rede local (regra \"{Rule}\").", settings.DashboardPort, PlaylistDashboardFirewallGuard.DashboardInboundAllowRuleName);
        }
        else
        {
            _logger.LogWarning("Firewall: não consegui liberar a porta {Port} — {Error}", settings.DashboardPort, error);
        }
    }

    /// <summary>
    /// Observa a PASTA (não o arquivo direto — mais confiável contra editores/processos que
    /// recriam o arquivo em vez de escrever por cima, mesmo cuidado padrão de qualquer uso de
    /// <see cref="FileSystemWatcher"/>) e filtra pelo nome do arquivo. Debounce de 500ms
    /// (<see cref="_debounceTimer"/>): a Cartucheira pode disparar mais de um evento de escrita pro
    /// mesmo Salvar (ex.: truncar+escrever), e ler o arquivo NO MEIO dessa sequência arriscaria um
    /// JSON parcial — <see cref="SystemHostSettingsStore.Load"/> já é defensivo (nunca lança), mas é
    /// melhor simplesmente esperar a poeira baixar antes de ler de novo.
    /// </summary>
    private void StartWatchingConfigFile()
    {
        var path = SystemHostSettingsStore.DefaultFilePath;
        var directory = Path.GetDirectoryName(path);
        var fileName = Path.GetFileName(path);

        if (string.IsNullOrEmpty(directory) || string.IsNullOrEmpty(fileName))
        {
            _logger.LogWarning("Não consegui determinar a pasta de {Path} — mudanças de Configurações na Cartucheira só valerão depois de reiniciar o Serviço manualmente.", path);
            return;
        }

        try
        {
            Directory.CreateDirectory(directory);

            _watcher = new FileSystemWatcher(directory, fileName)
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
                EnableRaisingEvents = true,
            };

            _debounceTimer = new Timer(OnDebouncedConfigChanged, null, Timeout.Infinite, Timeout.Infinite);

            _watcher.Changed += (_, _) => _debounceTimer?.Change(TimeSpan.FromMilliseconds(500), Timeout.InfiniteTimeSpan);
            _watcher.Created += (_, _) => _debounceTimer?.Change(TimeSpan.FromMilliseconds(500), Timeout.InfiniteTimeSpan);
            _watcher.Renamed += (_, _) => _debounceTimer?.Change(TimeSpan.FromMilliseconds(500), Timeout.InfiniteTimeSpan);
            _watcher.Error += (_, e) => _logger.LogWarning(e.GetException(), "FileSystemWatcher de {Path} relatou um erro — recriando.", path);

            _logger.LogInformation("Observando {Path} pra reaplicar Configurações sem precisar reiniciar o Serviço.", path);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Não consegui observar {Path} — mudanças de Configurações na Cartucheira só valerão depois de reiniciar o Serviço manualmente.", path);
        }
    }

    private void OnDebouncedConfigChanged(object? state)
    {
        try
        {
            ReloadSettingsFromDisk();
            ApplyFirewallRuleIfNeeded();
            _coordinator?.ApplySettingsIfChanged();
            _logger.LogInformation("Configurações recarregadas de {Path}.", SystemHostSettingsStore.DefaultFilePath);
        }
        catch (Exception ex)
        {
            // Nunca derruba o Serviço por causa de um recarregamento que falhou — a configuração
            // anterior continua valendo até a próxima mudança bem sucedida.
            _logger.LogError(ex, "Erro recarregando Configurações de {Path}.", SystemHostSettingsStore.DefaultFilePath);
        }
    }

    public override void Dispose()
    {
        _watcher?.Dispose();
        _debounceTimer?.Dispose();
        _coordinator?.Dispose();
        CartucheiraVideo.Ndi.NdiRuntime.Shutdown();
        base.Dispose();
    }
}
