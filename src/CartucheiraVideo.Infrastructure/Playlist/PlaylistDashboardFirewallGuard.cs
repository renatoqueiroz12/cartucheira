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
///
/// Correção pós-entrega (v1.0.153, 2026-12-29, pedido do usuário "eu preciso controlar o tp manual e
/// pela pag nao ta rolando, verifica o cod"): além da regra de Firewall acima, a porta do controle
/// remoto ao vivo (Teleprompter/GC) também precisa de uma RESERVA DE URL do Windows
/// (<see cref="ApplyUrlAclReservation"/>, <c>netsh http add urlacl</c>) pra conseguir ABRIR/escutar
/// num prefixo "+:porta" (qualquer interface de rede, não só localhost) rodando como usuário comum —
/// uma permissão TOTALMENTE INDEPENDENTE da regra de Firewall (Firewall decide quem de FORA alcança a
/// porta; URL ACL decide se o PRÓPRIO processo pode abri-la). Essa reserva nunca tinha um mecanismo
/// de autoaplicação — faltando ela, <c>HttpListener.Start()</c> falha com ACCESS_DENIADO
/// (<c>PlaylistDashboardHost.DescribeListenerError</c>, ErrorCode 5) toda vez que a Cartucheira abre,
/// e o servidor inteiro do controle remoto nunca chega a existir — por isso NENHUMA ação da dashboard
/// remota funcionava (manual, rolagem, texto), não só um botão isolado.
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

    /// <summary>
    /// Correção pós-entrega (v1.0.153, 2026-12-29, pedido do usuário "eu preciso controlar o tp
    /// manual e pela pag nao ta rolando, verifica o cod" — ver comentário completo de classe sobre a
    /// causa raiz real): reserva a URL ACL do Windows pra <paramref name="port"/>
    /// (<c>netsh http add urlacl url=http://+:porta/ sddl=D:(A;;GX;;;S-1-1-0)</c>, v1.0.157) — sem
    /// ela, o processo da
    /// Cartucheira (usuário comum, não Administrador) nunca consegue abrir um prefixo "+:porta" no
    /// <c>HttpListener</c>, e o servidor do controle remoto ao vivo (Teleprompter/GC) nunca chega a
    /// existir, por mais que a regra de Firewall (<see cref="ApplyAllowRule"/>) já tenha sido
    /// aplicada — são duas permissões diferentes do Windows, cada uma com seu próprio mecanismo de
    /// autoaplicação agora.
    ///
    /// Sempre roda elevado (<c>Verb=runas</c>, mesmo padrão de <see cref="ApplyAllowRule"/>) — esta
    /// reserva só existe pro processo interativo da Cartucheira (usuário comum); diferente da regra de
    /// Firewall, não existe um equivalente "SystemHost/LocalSystem" aqui porque o controle remoto ao
    /// vivo só roda dentro do processo da própria Cartucheira, nunca do Serviço do Windows. Primeiro
    /// remove qualquer reserva antiga da MESMA porta (<c>netsh http delete urlacl</c>, erro ignorado —
    /// mesmo padrão de "limpa antes de criar" de <see cref="ApplyAllowRule"/>) antes de criar a nova,
    /// pra nunca falhar com "já existe" numa reaplicação (ex.: reinstalação, porta trocada e trocada
    /// de volta). <c>user=Everyone</c> originalmente (em vez de montar "DOMINIO\usuario" do usuário
    /// atual) — mais simples e robusto (não depende de nenhuma montagem de string de domínio/usuário,
    /// nem de detectar o usuário certo numa máquina com múltiplas contas); TROCADO em v1.0.157 por
    /// <c>sddl=D:(A;;GX;;;S-1-1-0)</c> pelo mesmo motivo de simplicidade/robustez, só que resolvido
    /// (ver comentário completo dentro do método). O único efeito prático é permitir ABRIR essa porta
    /// específica NESTA máquina — quem pode ALCANÇAR a porta de fora continua decidido só pela regra
    /// de Firewall, nunca por esta reserva.
    /// </summary>
    public static (bool Ok, string? Error) ApplyUrlAclReservation(int port)
    {
        // Correção pós-entrega (v1.0.156, 2026-12-29, pedido do usuário "o botao pra desabilitar
        // automatico nao funciona" + Logs mostrando "o Windows recusou reservar a URL da porta
        // (código 1)"): até aqui só víamos o EXIT CODE do cmd.exe — nunca o texto que o próprio
        // `netsh` imprime, porque Verb=runas EXIGE UseShellExecute=true pro Windows mostrar a janela
        // de UAC, e UseShellExecute=true não permite redirecionar StandardOutput/StandardError do
        // Process do .NET (limitação de sempre do framework, nada a ver com este projeto). Saída:
        // pedir ao PRÓPRIO cmd.exe elevado pra escrever a saída do netsh num arquivo temporário
        // (redirecionamento de shell, não do Process do .NET) e ler esse arquivo de volta depois do
        // processo terminar.
        //
        // Causa real encontrada (v1.0.157, mesmo dia, usuário mandou o Logs já com a saída do netsh
        // graças à v1.0.156): "Falha ao criar SDDL. Erro: 1332 Parâmetro incorreto." — ERROR_NONE_MAPPED,
        // do Windows tentando resolver a STRING "Everyone" pra um SID (LookupAccountName) e não
        // conseguindo nesta máquina — sintoma clássico de Windows com idioma PT-BR, onde o grupo bem
        // conhecido às vezes só é reconhecido pelo nome localizado ("Todos"), nunca pelo nome em
        // inglês, dependendo da versão/configuração do Windows. (A outra linha do Log, "Falha ao
        // excluir reserva de URL. Erro: 2 — arquivo não encontrado", é só o `netsh http delete urlacl`
        // "falhando" por não existir reserva nenhuma ainda pra apagar — sempre esperado na primeira
        // vez, sempre foi ignorado de propósito, só apareceu no Log porque v1.0.156 capturava TUDO
        // sem filtrar; nunca foi parte do problema.)
        //
        // Fix: trocado `user=Everyone` por `sddl=D:(A;;GX;;;S-1-1-0)` — concede a mesma permissão
        // (GENERIC_EXECUTE, suficiente pra abrir/escutar) pro MESMO grupo (Todos/Everyone), só que
        // pelo SID universal S-1-1-0 direto, sem nenhuma resolução de nome por string — o mesmo SID
        // em QUALQUER idioma/versão do Windows, PT-BR incluso. Evita de vez a dependência de locale
        // que causou o 1332. A saída do `netsh http delete urlacl` voltou a ser descartada
        // (`>nul 2>&1`, como era antes da v1.0.156) em vez de ir pro mesmo arquivo de log do `add` —
        // ela é sempre "erro" na primeira execução (nada pra apagar ainda) e só teria poluído a
        // mensagem de novo; só a saída do `add` (a que importa) continua sendo capturada.
        var logFile = Path.Combine(Path.GetTempPath(), $"cartucheira-urlacl-{port}-{Environment.ProcessId}.log");

        try
        {
            var command = $"netsh http delete urlacl url=http://+:{port}/ >nul 2>&1 & netsh http add urlacl url=http://+:{port}/ sddl=D:(A;;GX;;;S-1-1-0) >\"{logFile}\" 2>&1";

            var startInfo = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c \"{command}\"",
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            };

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return (false, "não consegui iniciar o processo do Windows pra reservar a URL da porta.");
            }

            process.WaitForExit();

            if (process.ExitCode != 0)
            {
                var netshOutput = ReadLogFile(logFile);
                var detalhe = string.IsNullOrWhiteSpace(netshOutput) ? string.Empty : $" Saída do netsh: {netshOutput}";
                return (false, $"o Windows recusou reservar a URL da porta (código {process.ExitCode}).{detalhe}");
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
        finally
        {
            TryDeleteFile(logFile);
        }
    }

    /// <summary>Lê (se existir) a saída que o cmd.exe elevado de <see cref="ApplyUrlAclReservation"/> redirecionou pro arquivo temporário — best-effort: qualquer falha de leitura vira string vazia, nunca lança (chamado só pra enriquecer uma mensagem de erro que já existe, nunca pode quebrar o caminho principal). Não apaga o arquivo (ver <see cref="TryDeleteFile"/>, chamado separadamente no `finally` de <see cref="ApplyUrlAclReservation"/>, pra deletar mesmo quando ESTE método não é chamado, ex.: no caminho de sucesso).</summary>
    private static string ReadLogFile(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return string.Empty;
            }

            var text = File.ReadAllText(path).Trim();
            return text.Length > 500 ? text[..500] + "…" : text;
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception)
        {
            // Best-effort — um arquivo temporário órfão não é um problema que valha a pena reportar.
        }
    }
}
