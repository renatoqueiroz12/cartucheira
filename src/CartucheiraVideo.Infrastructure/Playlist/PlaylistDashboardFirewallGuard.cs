using System.ComponentModel;
using System.Diagnostics;

namespace CartucheiraVideo.Infrastructure.Playlist;

/// <summary>
/// Regra de Firewall do Windows que libera, pra OUTROS computadores da rede local, uma porta TCP de
/// um dos dois servidores HTTP da dashboard — Sprint Playlist-Dashboard (2026-11-14). Diferente do
/// <c>LocalTriggerApiHost</c> (só <c>localhost</c>, nunca precisa de regra de Firewall porque nunca
/// aceita conexão de fora da própria máquina), estes servidores SÃO PRA SER alcançados por outro PC
/// da rede (o produtor) — por isso precisam de uma regra de PERMISSÃO de entrada, mesmo princípio já
/// usado pelo <c>CartucheiraVideo.Ndi.NdiFirewallGuard</c> (regras de permissão geral pro processo da
/// Cartucheira), só que aqui é o próprio objetivo da regra, não um efeito colateral a corrigir.
///
/// Sprint Separação-Sistema-Player (2026-12-07): até aqui só existia UM servidor (a dashboard
/// inteira, dentro do processo do Cartucheira) e portanto UMA regra fixa. Agora existem DOIS
/// processos com portas próprias — o `CartucheiraVideo.SystemHost` (Serviço do Windows, Programação)
/// e a própria Cartucheira (Teleprompter/GC ao vivo, <see cref="LiveRemoteInboundAllowRuleName"/>) —
/// cada um precisa da sua PRÓPRIA regra nomeada (duas chamadas a <see cref="ApplyAllowRule"/>, uma
/// por processo, nunca a mesma — senão a segunda chamada apagaria/sobrescreveria a regra da
/// primeira). <paramref name="requiresElevation"/> também é novo: o Cartucheira desktop (processo
/// interativo, usuário comum) continua precisando do <c>runas</c>/UAC de sempre, mas o SystemHost
/// (Serviço do Windows, já roda como LocalSystem — sessão 0, sem desktop interativo nenhum) NÃO pode
/// usar <c>Verb=runas</c> (não existe janela de UAC pra aparecer numa sessão sem desktop) e também
/// não PRECISA dele, já que LocalSystem já tem o direito de mexer no Firewall — por isso o SystemHost
/// chama com <c>requiresElevation: false</c>, rodando o <c>netsh</c> direto, sem elevação.
/// </summary>
public static class PlaylistDashboardFirewallGuard
{
    /// <summary>
    /// Versão do desenho da regra — mesmo princípio do <c>NdiFirewallGuard.RuleSchemaVersion</c>:
    /// incrementar aqui força toda instalação a reaplicar a regra pelo menos uma vez (um novo UAC),
    /// mesmo que a porta configurada não tenha mudado desde a última vez que funcionou.
    /// </summary>
    public const int RuleSchemaVersion = 1;

    /// <summary>Nome da regra pra porta de Programação (SystemHost) — mesmo nome de sempre, mantido pra não deixar uma regra "órfã" da versão anterior em quem já tinha instalado.</summary>
    public const string DashboardInboundAllowRuleName = "CartucheiraVideo - Permite Dashboard de Playlist (TCP entrada)";

    /// <summary>Sprint Separação-Sistema-Player (2026-12-07): regra nova, separada, pra porta de controle remoto ao vivo (Teleprompter/GC) que continua na própria Cartucheira.</summary>
    public const string LiveRemoteInboundAllowRuleName = "CartucheiraVideo - Permite Controle Remoto TP-GC (TCP entrada)";

    /// <summary>
    /// Recria a regra de permissão de entrada <paramref name="ruleName"/> pra <paramref name="port"/>,
    /// no executável ATUAL (<c>Process.GetCurrentProcess()</c> — por isso cada processo chama isto
    /// pra si mesmo, nunca um processo aplicando a regra de outro). Porta antiga da MESMA regra (se
    /// diferente) é sempre removida primeiro, pra nunca deixar uma porta velha aberta à toa depois do
    /// usuário trocar a porta em Configurações. <paramref name="port"/> nulo só remove a regra (módulo
    /// desligado, pasta raiz não configurada — nada pra liberar).
    ///
    /// <paramref name="requiresElevation"/> (padrão <see langword="true"/>, ver comentário de classe):
    /// falso roda o <c>netsh</c> direto, sem <c>Verb=runas</c>/UAC — só faz sentido quando o processo
    /// chamador JÁ tem privilégio suficiente por si só (ex.: Serviço do Windows como LocalSystem).
    /// </summary>
    public static (bool Ok, string? Error) ApplyAllowRule(int? port, string ruleName = DashboardInboundAllowRuleName, bool requiresElevation = true)
    {
        try
        {
            var exePath = Process.GetCurrentProcess().MainModule?.FileName;
            if (string.IsNullOrWhiteSpace(exePath))
            {
                return (false, "não consegui descobrir o caminho do próprio executável.");
            }

            var commandParts = new List<string>
            {
                $"netsh advfirewall firewall delete rule name=\"{ruleName}\" >nul 2>&1",
            };

            if (port is int validPort)
            {
                commandParts.Add($"netsh advfirewall firewall add rule name=\"{ruleName}\" dir=in program=\"{exePath}\" action=allow protocol=TCP localport={validPort}");
            }
            else
            {
                // Comando sempre termina com algo que dá ExitCode confiável (0), mesmo quando só
                // removendo a regra — mesmo cuidado já documentado no NdiFirewallGuard.
                commandParts.Add("netsh advfirewall firewall show currentprofile >nul 2>&1");
            }

            var command = string.Join(" & ", commandParts);

            var startInfo = requiresElevation
                ? new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = $"/c \"{command}\"",
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden,
                }
                : new ProcessStartInfo
                {
                    // Sprint Separação-Sistema-Player (2026-12-07): sem UseShellExecute/Verb=runas —
                    // um Serviço do Windows roda em Sessão 0, sem desktop interativo nenhum pra
                    // mostrar a janela de UAC; LocalSystem já tem o direito de mexer no Firewall de
                    // qualquer forma, então não precisa pedir elevação nenhuma, só rodar o processo
                    // normalmente (UseShellExecute=false, saída redirecionada não importa aqui).
                    FileName = "cmd.exe",
                    Arguments = $"/c \"{command}\"",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return (false, "não consegui iniciar o processo do Windows pra aplicar a regra de Firewall.");
            }

            process.WaitForExit();

            if (process.ExitCode != 0)
            {
                return (false, $"o Windows recusou aplicar a regra de Firewall (código {process.ExitCode}).");
            }

            return (true, null);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return (false, "a permissão de Administrador foi cancelada na janela do Windows.");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }
}
