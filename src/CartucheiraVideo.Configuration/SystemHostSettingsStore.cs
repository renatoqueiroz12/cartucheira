using System.Text.Json;

namespace CartucheiraVideo.Configuration;

/// <summary>
/// Persistência de <see cref="SystemHostSettings"/> em
/// <c>%ProgramData%\CartucheiraVideo\system-config.json</c> — Sprint Separação-Sistema-Player
/// (2026-12-07). Mesmo princípio de <see cref="SettingsStore"/> (nunca lança; arquivo ausente ou
/// corrompido cai num <see cref="SystemHostSettings"/> vazio em vez de travar quem chama), só que
/// %ProgramData% em vez de %AppData%: este arquivo precisa ser lido pelo `CartucheiraVideo.
/// SystemHost` (Serviço do Windows, roda como LocalSystem — sem perfil de usuário garantido) e
/// escrito pela Cartucheira desktop (processo interativo, perfil do operador logado) — %ProgramData%
/// é a única pasta que os dois conseguem alcançar de forma confiável, independente de qual conta
/// está rodando cada processo (mesma pasta já usada pelo NDI,
/// <c>CartucheiraVideo.Ndi.NdiNetworkAdapterConfig</c>, pelo mesmo motivo).
///
/// <see cref="Load"/> é pensado pra ser chamado de novo a cada uso (nunca cacheado pelo chamador) —
/// o SystemHost observa este arquivo com <c>FileSystemWatcher</c> (ver `SystemHost.Program`) e
/// chama <see cref="Load"/> de novo sempre que ele mudar, pra refletir uma Configuração salva na
/// Cartucheira sem precisar reiniciar o Serviço.
/// </summary>
public static class SystemHostSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    /// <summary>Caminho padrão do arquivo — único em toda a máquina (config compartilhada, não por usuário).</summary>
    public static string DefaultFilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "CartucheiraVideo",
        "system-config.json");

    public static SystemHostSettings Load(string? filePath = null)
    {
        var path = filePath ?? DefaultFilePath;

        try
        {
            if (!File.Exists(path))
            {
                return new SystemHostSettings();
            }

            var json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<SystemHostSettings>(json) ?? new SystemHostSettings();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Mesmo criterio honesto de SettingsStore.Load: arquivo corrompido/sem permissao de
            // leitura cai num padrao vazio em vez de derrubar o SystemHost inteiro.
            return new SystemHostSettings();
        }
    }

    /// <summary>Grava o snapshot no disco. Devolve <see langword="false"/> (sem lançar) se não conseguir — chamador (Presentation) decide como avisar o operador, mesmo contrato de <see cref="SettingsStore.Save"/>.</summary>
    public static bool Save(SystemHostSettings snapshot, string? filePath = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var path = filePath ?? DefaultFilePath;

        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var json = JsonSerializer.Serialize(snapshot, JsonOptions);
            File.WriteAllText(path, json);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
