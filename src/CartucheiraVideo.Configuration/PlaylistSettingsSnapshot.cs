namespace CartucheiraVideo.Configuration;

/// <summary>
/// Configuração do módulo Playlist (dashboard web pros produtores) — Sprint Playlist-Dashboard
/// (2026-11-14, ver arquitetura/playlist-modulo-roteiro.md). <see cref="RootFolder"/> nulo/vazio
/// significa "módulo desligado" — a Cartucheira só sobe o servidor da dashboard depois do usuário
/// configurar uma pasta raiz real em Configurações → Playlist.
///
/// Sprint Separação-Sistema-Player (2026-12-07, pedido do usuário "precisaria dividir esse
/// software... ter o sistema rodando independente da cartucheira"): <see cref="DashboardPort"/> (e a
/// pasta raiz acima) passaram a valer pro `CartucheiraVideo.SystemHost` — um Serviço do Windows à
/// parte que hospeda a Programação (login/usuários/Playlist/Vinhetas/Trilhas) e continua de pé
/// mesmo com a Cartucheira fechada. <see cref="LiveRemotePort"/> é NOVO: a porta onde a PRÓPRIA
/// Cartucheira continua hospedando só o controle remoto AO VIVO (Teleprompter/GC) — que só faz
/// sentido com o player aberto (não existe show ao vivo sem ele), por isso ficou numa porta
/// separada da Programação em vez de dividir a mesma. Ver
/// <c>CartucheiraVideo.Configuration.SystemHostSettingsStore</c> pro arquivo compartilhado
/// (%ProgramData%) que leva <see cref="RootFolder"/>/<see cref="DashboardPort"/> pro SystemHost.
/// </summary>
public sealed class PlaylistSettingsSnapshot
{
    /// <summary>Pasta raiz onde cada Programa/Data ganha sua própria subpasta de ingest — nula até o usuário configurar (módulo fica desligado até lá).</summary>
    public string? RootFolder { get; set; }

    /// <summary>
    /// Porta TCP onde a dashboard de PROGRAMAÇÃO escuta (hospedada pelo `CartucheiraVideo.SystemHost`,
    /// desde a Sprint Separação-Sistema-Player) — diferente de
    /// <see cref="AppSettingsSnapshot.UdpTriggerPort"/> (UDP, mesa de áudio), da porta fixa 9595 do
    /// <c>LocalTriggerApiHost</c> (só <c>localhost</c>) e de <see cref="LiveRemotePort"/> (abaixo):
    /// esta porta precisa ser alcançável por OUTROS computadores da rede local (os produtores), não
    /// só o próprio PC da Cartucheira — ver
    /// <c>CartucheiraVideo.Api.PlaylistDashboard.PlaylistDashboardHost</c>.
    /// </summary>
    public int DashboardPort { get; set; } = 7077;

    /// <summary>
    /// Sprint Separação-Sistema-Player (2026-12-07): porta TCP nova, só do controle remoto AO VIVO
    /// (Teleprompter/GC) que continua hospedado pela PRÓPRIA Cartucheira (ver
    /// <c>Presentation.PlaylistDashboardCoordinator</c>, reduzido nesta sprint) — diferente de
    /// <see cref="DashboardPort"/> (Programação, agora no SystemHost), porque as duas coisas passaram
    /// a rodar em processos/momentos diferentes (esta só existe com o Cartucheira aberto) e não faz
    /// sentido dividir a mesma porta entre dois servidores HTTP diferentes.
    /// </summary>
    public int LiveRemotePort { get; set; } = 7078;
}
