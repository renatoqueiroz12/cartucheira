namespace CartucheiraVideo.Configuration;

/// <summary>
/// Raiz do arquivo de configuração persistido em disco (<see cref="SettingsStore"/>,
/// <c>%AppData%\CartucheiraVideo\settings.json</c>) — Sprint Config Geral, parte 1 (2026-08-09),
/// primeira vez que qualquer configuração do programa sobrevive a fechar e abrir de novo.
/// </summary>
public sealed class AppSettingsSnapshot
{
    /// <summary>Hash PBKDF2 da senha de admin (Base64) — nulo se nenhuma senha foi definida ainda (primeiro acesso ao menu Configurações).</summary>
    public string? AdminPasswordHash { get; set; }

    /// <summary>Salt aleatório usado no hash acima (Base64) — nulo junto com <see cref="AdminPasswordHash"/>.</summary>
    public string? AdminPasswordSalt { get; set; }

    public DeckSettingsSnapshot DeckA { get; set; } = new();

    public DeckSettingsSnapshot DeckB { get; set; } = new();

    /// <summary>
    /// Sprint Vídeos-Botoneira (2026-12-19): configuração persistida do canal de saída do painel
    /// "Vídeos" (NDI/Tela/vMix próprios — "Deck 3" conceitual, confirmado antes pelo usuário via
    /// pergunta direta: "Sim, saída própria e independente" e "Um canal só, igual Vinhetas/Trilhas
    /// hoje"). Reaproveita o mesmo DTO <see cref="DeckSettingsSnapshot"/> usado por
    /// <see cref="DeckA"/>/<see cref="DeckB"/> — campos de Automação/Resolume/Comando Externo ficam
    /// sem uso nesta sprint (a tela de Configuração do canal de Vídeos expõe o mesmo painel completo
    /// de Deck, "igual o deck" nas palavras do usuário), mas não custam nada guardados vazios.
    /// </summary>
    public DeckSettingsSnapshot DeckVideos { get; set; } = new();

    /// <summary>Configuração da Cartucheira (Vinhetas/Trilhas) — Sprint Cartucheira (2026-08-09).</summary>
    public CartridgeSettingsSnapshot Cartridges { get; set; } = new();

    /// <summary>
    /// Porta UDP (127.0.0.1) usada pelo comando externo da mesa de áudio (projeto
    /// <c>CartucheiraVideo.Api</c>, <c>UdpTriggerListener</c>) — UMA porta só, compartilhada por
    /// TUDO: as duas Cartucheiras (Vinhetas/Trilhas) e os dois Decks. Consolidada aqui (2026-08-13,
    /// extensão da Sprint Comando Externo Decks/Cartucheira) depois de existirem duas portas
    /// separadas (uma pra Cartucheira, fixa em 8888; outra pra Deck, editável, default 8889) terem
    /// causado confusão real de configuração (o operador trocou a porta de um lado sem perceber que
    /// o outro continuava noutra) — quem sempre diferenciou qual elemento (Vinhetas, Trilhas, Deck
    /// 1, Deck 2) e qual ação foi o TEXTO do pacote, nunca a porta, então consolidar numa porta só
    /// não perde nada. Default 8888 (o valor que já estava em uso/configurado na mesa antes desta
    /// consolidação). Editável — troca vale na hora do Salvar em Configurações, sem reiniciar o
    /// programa (<c>MainViewModel.ReapplyUdpListenerPort</c>).
    /// </summary>
    public int UdpTriggerPort { get; set; } = 8888;

    /// <summary>
    /// Saídas Livewire configuradas pelo usuário — Sprint Livewire-2 (2026-09-13). Cada uma pode ser
    /// selecionada no seletor de dispositivo de áudio de Vinhetas/Trilhas (valor prefixado
    /// <c>"livewire:{Id}"</c>) — ver <c>arquitetura/livewire-plano.md</c> no projeto e
    /// <see cref="LivewireOutputSettings"/>.
    /// </summary>
    public List<LivewireOutputSettings> LivewireOutputs { get; set; } = new();

    /// <summary>
    /// IP local (IPv4) da placa de rede usada pra transmitir/anunciar Livewire — Sprint Livewire-2.
    /// Nulo deixa o sistema escolher a interface de saída, o que NÃO é recomendado numa máquina com
    /// mais de uma placa de rede (lição confirmada por teste real na Mesa Console, ver
    /// <c>arquitetura/livewire-plano.md</c>): o Windows pode escolher uma interface que não chega na
    /// rede Livewire, sem erro nenhum — o pacote "sai" e ninguém recebe.
    /// </summary>
    public string? LivewireNetworkInterfaceIp { get; set; }

    /// <summary>
    /// Artes de espera cadastradas (menu Configurações → Arte de Fundo, Sprint Arte-de-Fundo,
    /// 2026-11-10) — "Arte 1", "Arte 2", "Arte 3" etc. no vocabulário do usuário. Ver
    /// <see cref="ActiveBackgroundArtId"/> (qual está em uso agora) e
    /// <see cref="DeckSettingsSnapshot.UseBackgroundArt"/> (quais Decks aplicam isso na própria
    /// saída NDI).
    /// </summary>
    public List<BackgroundArtPreset> BackgroundArtPresets { get; set; } = new();

    /// <summary>
    /// <see cref="BackgroundArtPreset.Id"/> da arte atualmente em uso — nulo/vazio ou um Id que não
    /// bate com nenhuma arte de <see cref="BackgroundArtPresets"/> (ex.: a arte ativa foi removida)
    /// equivalem a "nenhuma arte selecionada": os Decks marcados com
    /// <see cref="DeckSettingsSnapshot.UseBackgroundArt"/> voltam ao comportamento de sempre (param
    /// de mandar quadro nenhum quando não estão tocando), falha honesta em vez de adivinhar.
    /// </summary>
    public string? ActiveBackgroundArtId { get; set; }

    /// <summary>
    /// IP local (IPv4) da placa de rede à qual o NDI desta máquina fica restrito — Sprint
    /// NDI-Placa-de-Rede (2026-09-13), pedida depois de dedicar uma placa só pro Livewire ("o NDI
    /// vai precisar ter o tratamento de qual placa de rede ele vai transmitir, pois agora ele está
    /// transmitindo pela placa do Livewire, e não pode"). Nulo deixa o NDI escolher sozinho (padrão
    /// de fábrica). Diferente de <see cref="LivewireNetworkInterfaceIp"/> em um jeito importante:
    /// este valor não é lido diretamente por nenhum socket da Cartucheira — ele só existe pra
    /// lembrar, entre uma sessão e outra, o que foi escrito em
    /// <c>CartucheiraVideo.Ndi.NdiNetworkAdapterConfig</c> (um arquivo do PRÓPRIO WINDOWS,
    /// <c>%ProgramData%\NDI\ndi-config.v1.json</c>, que vale pra QUALQUER programa NDI da máquina,
    /// não só a Cartucheira — ver comentário de classe lá pro motivo).
    /// </summary>
    public string? NdiNetworkInterfaceIp { get; set; }

    /// <summary>
    /// Sprint NDI-Firewall-Livewire (2026-09-13): último valor de <see cref="LivewireNetworkInterfaceIp"/>
    /// pro qual a regra de Firewall do Windows (<c>CartucheiraVideo.Ndi.NdiFirewallGuard</c>) foi
    /// aplicada COM SUCESSO — pedida depois que o usuário confirmou, com testes reais, que
    /// <see cref="NdiNetworkInterfaceIp"/> sozinho (a config "educada" do próprio NDI) não impediu o
    /// NDI de sair pela placa do Livewire nesta máquina.
    ///
    /// Existe só pra evitar pedir a janela de permissão de Administrador (UAC) toda vez que a
    /// Cartucheira abre: comparando este valor com <see cref="LivewireNetworkInterfaceIp"/> na hora,
    /// só reaplica a regra (e só pede UAC de novo) quando a placa do Livewire realmente mudou desde a
    /// última vez que funcionou. Nulo tanto no primeiro uso quanto sempre que nenhuma placa de
    /// Livewire estiver configurada (nesse caso não tem nada pra proteger — a regra é removida).
    /// </summary>
    public string? NdiFirewallGuardAppliedForLivewireIp { get; set; }

    /// <summary>
    /// Fix pós-entrega da v1.0.24 (v1.0.25, mesmo dia): versão do DESENHO das regras de Firewall
    /// (<see cref="CartucheiraVideo.Ndi.NdiFirewallGuard.RuleSchemaVersion"/>) pra qual
    /// <see cref="NdiFirewallGuardAppliedForLivewireIp"/> foi gravado. Existe porque a comparação
    /// original (só o IP) escondeu um bug real: a v1.0.24 corrigiu o desenho da regra (acrescentou
    /// bloqueio de ENTRADA, que faltava na v1.0.23), mas como o IP da placa do Livewire do usuário não
    /// tinha mudado entre uma versão e outra, o programa nunca chamou
    /// <c>NdiFirewallGuard.ApplyBlockRule</c> de novo — a correção da v1.0.24 nunca chegou a rodar de
    /// verdade na máquina dele, mesmo já instalada ("tudo igual, funcionando pela placa do
    /// livewire"). Agora <c>MainViewModel.ReapplyNdiFirewallGuard</c> só considera a regra "já
    /// aplicada" quando ESTE valor bate com <c>NdiFirewallGuard.RuleSchemaVersion</c> atual, além do
    /// IP baterem — qualquer mudança futura no desenho das regras (e o incremento correspondente da
    /// constante) força uma reaplicação de verdade (um novo UAC), mesmo que a placa não tenha mudado.
    /// Nulo até a primeira aplicação bem-sucedida com esta lógica (força reaplicar em qualquer
    /// instalação vindo de antes da v1.0.25, inclusive quem já tinha <see cref="NdiFirewallGuardAppliedForLivewireIp"/>
    /// preenchido de uma versão anterior).
    /// </summary>
    public int? NdiFirewallGuardAppliedRuleSchemaVersion { get; set; }

    /// <summary>Configuração do módulo Playlist (dashboard web) — Sprint Playlist-Dashboard (2026-11-14). Ver <see cref="PlaylistSettingsSnapshot"/>.</summary>
    public PlaylistSettingsSnapshot Playlist { get; set; } = new();

    /// <summary>
    /// Versão do DESENHO da regra de Firewall do controle remoto ao vivo (Teleprompter/GC) aplicada
    /// pela PRÓPRIA Cartucheira
    /// (<c>CartucheiraVideo.Infrastructure.Playlist.PlaylistDashboardFirewallGuard.RuleSchemaVersion</c>)
    /// pra qual a regra já foi aplicada com sucesso — mesmo princípio de
    /// <see cref="NdiFirewallGuardAppliedRuleSchemaVersion"/> (evita pedir UAC de novo à toa a cada
    /// abertura do programa, só reaplica quando a porta configurada ou o desenho da regra mudarem).
    /// Nulo até a primeira aplicação bem-sucedida.
    ///
    /// Sprint Separação-Sistema-Player (2026-12-07): até aqui rastreava a porta da dashboard de
    /// Programação inteira (<see cref="PlaylistSettingsSnapshot.DashboardPort"/>); agora rastreia só
    /// <see cref="PlaylistSettingsSnapshot.LiveRemotePort"/> — a regra da porta de Programação passou
    /// a ser responsabilidade do `CartucheiraVideo.SystemHost` (Serviço do Windows novo), aplicada
    /// com <c>requiresElevation: false</c> (sem precisar de nenhum rastro aqui, já que o Serviço não
    /// pede UAC nenhum pra reaplicar).
    /// </summary>
    public int? PlaylistDashboardFirewallAppliedRuleSchemaVersion { get; set; }

    /// <summary>Porta pra qual <see cref="PlaylistDashboardFirewallAppliedRuleSchemaVersion"/> foi gravado — junto com ele, decide se a regra precisa ser reaplicada (porta mudou desde a última vez que funcionou). Sprint Separação-Sistema-Player (2026-12-07): agora é sempre <see cref="PlaylistSettingsSnapshot.LiveRemotePort"/> (ou nulo, Cartucheira sem o controle remoto ao vivo nenhum pra liberar — nunca acontece hoje, já que esse módulo não depende de pasta raiz nenhuma configurada, só existe por existir o processo).</summary>
    public int? PlaylistDashboardFirewallAppliedForPort { get; set; }

    /// <summary>
    /// Correção pós-entrega (v1.0.153, 2026-12-29, pedido do usuário "eu preciso controlar o tp
    /// manual e pela pag nao ta rolando"): porta pra qual a RESERVA DE URL do Windows
    /// (<c>netsh http add urlacl</c>, ver
    /// <c>CartucheiraVideo.Infrastructure.Playlist.PlaylistDashboardFirewallGuard.ApplyUrlAclReservation</c>)
    /// já foi aplicada com sucesso — mesmo princípio de <see cref="PlaylistDashboardFirewallAppliedForPort"/>
    /// (evita pedir UAC de novo à toa a cada abertura do programa), só que pra uma permissão
    /// DIFERENTE e até então nunca aplicada automaticamente: Firewall decide quem de FORA pode
    /// alcançar a porta, URL ACL decide se o PRÓPRIO processo (rodando como usuário comum, não
    /// Administrador) tem permissão de ABRIR/escutar nela. Sem essa reserva, <c>HttpListener.Start()</c>
    /// falha com ACCESS_DENIED toda vez que a Cartucheira abre — e TODO o controle remoto ao vivo
    /// (Teleprompter/GC: manual, rolagem, texto) fica inacessível, nunca só um botão isolado. Nulo
    /// até a primeira aplicação bem-sucedida.
    /// </summary>
    public int? PlaylistDashboardUrlAclAppliedForPort { get; set; }

    /// <summary>Configuração do módulo Teleprompter (tela de saída, espelhamento, microfone, Deck fonte) — Sprint Teleprompter (2026-11-16). Ver <see cref="TeleprompterSettingsSnapshot"/>.</summary>
    public TeleprompterSettingsSnapshot Teleprompter { get; set; } = new();

    /// <summary>Configuração do módulo GC (disparo automático pro vMix, GC padrão, monitoramento remoto) — Sprint GC (2026-11-17). Ver <see cref="GcSettingsSnapshot"/>.</summary>
    public GcSettingsSnapshot Gc { get; set; } = new();

    /// <summary>
    /// Sprint Telas-Layout-Fixo (2026-12-09): layout fixo de monitores, puxado explicitamente do
    /// Windows pelo operador (botão "Puxar configuração do Windows" na aba Telas de cada Deck) —
    /// nunca recalculado sozinho a cada abertura da tela de Configurações. Compartilhado pelos dois
    /// Decks (a disposição física dos monitores é uma verdade só; cada Deck continua escolhendo sua
    /// PRÓPRIA seleção dentro deste layout, ver <see cref="DeckSettingsSnapshot.ScreenOutputDeviceNames"/>).
    /// Lista vazia = nenhum Pull feito ainda — comportamento antigo (100% live a cada abertura)
    /// continua valendo nesse caso, ver fallback em
    /// <c>Presentation.ViewModels.DeckSettingsViewModel.BuildAvailableScreens</c>. Ver
    /// <see cref="ScreenLayoutEntrySnapshot"/> pro porquê completo desta sprint.
    /// </summary>
    public List<ScreenLayoutEntrySnapshot> ScreenLayout { get; set; } = new();

    /// <summary>
    /// Sprint Telas-Central-Unica (2026-12-09): versão do ESQUEMA de identificação de monitor usado
    /// pra gravar <see cref="ScreenLayout"/>, <see cref="DeckSettingsSnapshot.ScreenOutputDeviceNames"/>
    /// (DeckA/DeckB) e <see cref="TeleprompterSettingsSnapshot.ScreenOutputDeviceName"/>. 0 (padrão,
    /// inclusive pra qualquer <c>settings.json</c> de antes desta sprint) = esquema antigo, gravado com
    /// <c>Screen.DeviceName</c> cru (<c>\\.\DISPLAYn</c>) — provado INSTÁVEL em teste real (Windows
    /// pode reatribuir o número de TODOS os monitores ativos ao ligar/desligar fisicamente uma TV, não
    /// só acrescentar um novo índice). 1 = esquema novo (<see cref="MonitorResolver.GetStableId"/>,
    /// Sprint Telas-ID-Estável).
    ///
    /// Por que uma versão explícita em vez de tentar adivinhar o formato de cada string salva: uma
    /// string em formato "cru" pode ser HOJE um fallback honesto do esquema novo (quando
    /// <c>MonitorIdentity.TryGetStableId</c> não consegue resolver um monitor específico), não
    /// necessariamente sobra do esquema antigo — não dá pra diferenciar os dois casos só pelo formato
    /// da string. Por isso <c>MainViewModel</c> (logo depois de <c>_settingsStore.Load()</c>) confere
    /// esta versão ANTES de qualquer ViewModel ser construída a partir do snapshot: se for menor que 1,
    /// zera de uma vez só (<see cref="ScreenLayout"/> + as duas listas de Deck + a seleção do
    /// Teleprompter), grava a versão 1 e já persiste no disco na hora — um reset limpo, único, visível
    /// (mensagem de status clara), em vez da tela Telas/Teleprompter mostrar uma mistura confusa de
    /// linhas "não detectada agora" fantasmas (seleção antiga preservada só pra aparentar continuar
    /// marcada, sem bater com nenhum monitor vivo) que o usuário relatou como "continua tudo igual,
    /// perdidaço" depois da primeira tentativa de correção (v1.0.117).
    /// </summary>
    public int ScreenIdentitySchemaVersion { get; set; }
}
