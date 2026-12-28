using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CartucheiraVideo.Configuration;
using CartucheiraVideo.Core;
using CartucheiraVideo.Infrastructure;
using CartucheiraVideo.Infrastructure.Livewire;
using CartucheiraVideo.Ndi;
using CartucheiraVideo.Presentation.Mvvm;
using CartucheiraVideo.Presentation.Views;
using Engine = CartucheiraVideo.Engine;
using LibVLC = LibVLCSharp.Shared.LibVLC;
using MediaPlayer = LibVLCSharp.Shared.MediaPlayer;

namespace CartucheiraVideo.Presentation.ViewModels;

/// <summary>
/// ViewModel de um Deck (1 ou 2), totalmente independente do outro. Representa um <see cref="Core.Deck"/>
/// (arquitetura §12) — o estado de reproducao (<see cref="Core.DeckPlaybackState"/>) vem do Core desde
/// a Sprint 6.
///
/// Desde a Sprint Engine (2026-08-08), a reproducao e REAL: este ViewModel envolve um
/// <see cref="Engine.PlaybackEngine"/> (um por Deck, sobre a instancia compartilhada de
/// <see cref="LibVLC"/> injetada no construtor) em vez de simular tempo com um
/// <see cref="System.Windows.Threading.DispatcherTimer"/>. <see cref="DeckPlaybackState"/> agora e
/// dirigido pelos eventos reais do Engine (Playing/Paused/Stopped/Ended/Error), nao mais por um
/// timer de UI — por isso os handlers dos comandos (Play/Pause/Stop) so chamam o Engine; quem
/// muda <see cref="State"/> de fato sao os handlers de evento do Engine, marshalados pra UI thread
/// (os eventos do LibVLCSharp disparam numa thread interna do libvlc).
///
/// Os estados Loading/Ready/Seeking/Buffering/Offline do Core.DeckPlaybackState ainda nao sao
/// produzidos por esta sprint (o Engine nao reporta Loading/Buffering granular ainda, Seek so e
/// exposto como metodo, nao como estado, e Offline e sobre disponibilidade do proprio motor) —
/// continuam existindo no enum e com rotulo/cor definidos aqui, para quando entrarem numa sprint
/// futura.
///
/// Desde a Sprint Config (2026-08-08), <see cref="DomainDeck"/> deixa de ser so uma referencia em
/// comentario e passa a existir de verdade: SendToVMix/SendToResolume agora leem/escrevem direto
/// nos OutputRoute dele (nao mais bools soltos). Desde a Sprint Config Geral, parte 1 (2026-08-09),
/// quem edita NdiChannelName/OutputRoutes/AutomationActions deste objeto e a janela unica de
/// Configuracoes (Views.SettingsWindow, aberta pelo MainViewModel.OpenSettingsCommand, protegida
/// por senha de admin) — o Deck em si nao tem mais engrenagem/OpenSettingsCommand proprios, so
/// existe pela barra superior agora.
///
/// Desde a Sprint NDI (2026-08-09), cada Deck tambem cria seu proprio <see cref="Ndi.NdiSender"/>
/// (canal "sempre quente", nome tirado de <see cref="Core.Deck.NdiChannelName"/> ou, se vazio, do
/// proprio <see cref="Name"/> do Deck) e repassa pra ele, sem nenhum marshaling de thread, todo
/// quadro que o <see cref="Engine.PlaybackEngine.FrameReady"/> do seu Engine emitir. Se a NDI SDK
/// nao estiver instalada/utilizavel nesta maquina, a criacao do NdiSender falha de forma limpa
/// (capturada aqui) — o Deck continua funcionando normalmente pra reproducao local, so sem saida
/// NDI, e um aviso honesto vai pro StatusMessage da MainWindow.
///
/// Sprint Deck-pausa-Cartucheira (2026-08-11, revisada no mesmo dia — v2): o novo callback
/// <c>onMediaEnded</c> do construtor (disparado por <see cref="OnEngineMediaEnded"/>, sempre
/// marshalado pra UI thread) e o que o MainViewModel usa pra saber quando retomar as duas
/// Cartucheiras (Vinhetas/Trilhas) que este Deck tiver pausado — ver
/// <c>MainViewModel.PauseCartucheiraFor</c>/<c>MainViewModel.ResumeCartucheiraFor</c>. Decisao de
/// pausar ou nao (v1 desta sprint: um bool <c>PausesCartucheiraOnPlay</c> proprio, revertido) agora
/// mora inteiramente no <see cref="DomainDeck"/>: uma acao "Ao dar Play" com
/// <c>Destination == OutputRouteType.Cartucheira</c> em <see cref="Core.Deck.AutomationActions"/>
/// (aba Automacao, configurada via <c>DeckSettingsViewModel.OnPlayDestinationOptions</c>) — mesmo
/// vocabulario ja usado pra vMix/Resolume, em vez de um bool novo e paralelo.
///
/// Sprint Livewire-4 (2026-09-14): <see cref="Core.Deck.AudioDeviceId"/> ("Dispositivo de áudio
/// (Play)" em Configurações) passa a aceitar, além de um dispositivo Windows de verdade, uma Saída
/// Livewire NATIVA da Cartucheira (valor prefixado <c>"livewire:{Id}"</c>, mesma convenção já usada
/// por <see cref="AudioBankViewModel.SetOutputDevice"/> pra Vinhetas/Trilhas) — pedido direto do
/// usuário depois que ligar o Firewall (Sprint NDI-Firewall-Livewire-fix-4, v1.0.27) quebrou o
/// caminho antigo (Windows tocando pelo driver WDM da Axia IP-Driver, que o hardware Axia converte
/// em Livewire de verdade por fora do programa). Quando essa opção é escolhida,
/// <see cref="SetAudioOutputDevice"/> NÃO manda o texto prefixado pro LibVLC (que não saberia o que
/// fazer com ele) — em vez disso abre/mantém um <see cref="LivewireSender"/> próprio deste Deck
/// (<see cref="UpdateLivewireSender"/>) e passa a alimentá-lo, a cada bloco de áudio que o Engine já
/// decodifica de forma independente pro NDI (<see cref="Engine.PlaybackEngine.AudioFrameReady"/>,
/// mesmo pipeline NAudio da Sprint NDI-audio — nunca o áudio interno do LibVLC/MediaPlayer, que
/// continua controlando só o monitor local deste computador). Ver
/// <see cref="ForwardAudioToLivewire"/> pro reempacotamento de tamanho de bloco.
///
/// Sprint Arte-de-Fundo (2026-11-10): quando <see cref="Core.Deck.UseBackgroundArt"/> estiver
/// ligado (aba Resolume da Configuração deste Deck) e <see cref="State"/> estiver "parado"
/// (Cue/Stopped/Finished/Error desde a v1.0.132 — ver <see cref="IsBackgroundArtIdleState"/>), a saída NDI deste Deck
/// passa a mandar continuamente a arte de fundo ATIVA (Configurações → Arte de Fundo,
/// <see cref="BackgroundArtRenderer"/>) em vez de simplesmente parar de mandar quadro nenhum
/// (comportamento de sempre antes desta sprint, ainda usado quando o toggle está desligado ou
/// nenhuma arte resolve/carrega). Pedido do usuário: o Deck que vai pro Resolume/telões (hoje, o
/// Deck 2 — o Deck 1 vai pro vMix) deve mostrar uma arte de espera entre um VT e outro, em vez de
/// ficar com o último quadro congelado ou sem sinal. Mecanismo é um <see cref="Timer"/> simples
/// (não <see cref="System.Windows.Threading.DispatcherTimer"/> — mesmo motivo de
/// <see cref="OnEngineFrameReady"/> já não usar a UI thread: <see cref="Ndi.NdiSender.SendFrame"/>
/// já é seguro fora dela) reenviando o MESMO buffer nativo a cada tick — ver
/// <see cref="UpdateBackgroundArtIdleSender"/> pro porquê de um buffer só (sem ping-pong) ser
/// seguro aqui, diferente do vídeo real.
///
/// Sprint Telas-Saida-Direta (2026-11-10): quando <see cref="Core.Deck.SendToScreens"/> estiver
/// ligado (aba Telas da Configuração deste Deck), o vídeo (e, quando ocioso, a MESMA arte de fundo
/// ativa acima) também é desenhado direto numa <see cref="Views.ScreenOutputWindow"/> (sem borda,
/// sempre no topo) por monitor do Windows escolhido em <see cref="Core.Deck.ScreenOutputDeviceNames"/>
/// — pedido do usuário: ele ligou uma placa de vídeo com várias saídas neste PC e quer mandar o
/// Deck 2 direto pros telões conectados nela, sem depender do Resolume. Reaproveita o MESMO buffer
/// UYVY já usado pro NDI (nunca um segundo <see cref="LibVLC"/>/<see cref="MediaPlayer"/>
/// independente) — decisão deliberada pra não repetir a história desta base de bugs sérios de
/// sincronismo entre players independentes (drift, trava de clock de áudio/vídeo, etc.); a única
/// conversão nova é UYVY→BGRA32 (<see cref="UyvyBgraConverter"/>), feita na mesma thread de callback
/// do Engine que já alimenta o NDI (<see cref="ForwardFrameToScreens"/>) — só o <c>WritePixels</c>
/// final do <see cref="System.Windows.Media.Imaging.WriteableBitmap"/> compartilhado precisa da UI
/// thread (afinidade de thread), via <see cref="Dispatcher.BeginInvoke(Delegate)"/> com descarte de
/// quadro se a UI thread estiver ocupada (<see cref="_screenFrameInFlight"/>). Deliberadamente
/// desacoplado da saída NDI estar disponível (<see cref="_ndiSender"/> pode ser nulo) — ver
/// comentário do construtor sobre <c>_engine.FrameReady</c> ter saído do try/catch do NDI.
/// </summary>
public sealed class DeckViewModel : ViewModelBase, IDisposable
{
    private readonly Action<DeckViewModel> _onPlay;
    private readonly Action<DeckViewModel> _onPause;
    private readonly Action<DeckViewModel> _onStop;
    private readonly Action<DeckViewModel> _onMediaEnded;
    private readonly Action<DeckViewModel> _onPreview;
    private readonly Action<DeckViewModel> _onPreviewEnd;
    private readonly Action<DeckViewModel, string> _onError;
    private readonly Action<string> _onStatus;
    private readonly Engine.PlaybackEngine _engine;
    private readonly NdiSender? _ndiSender;
    private readonly Func<string, LivewireOutputSettings?> _resolveLivewireOutput;
    private readonly Func<string?> _getLivewireNetworkInterfaceIp;
    private readonly Func<string?> _getActiveBackgroundArtPath;
    private LivewireSender? _livewireSender;
    private string? _livewireOutputId;
    private string? _livewireNetworkInterfaceIp;

    /// <summary>
    /// Sprint Arte-de-Fundo (2026-11-10): mecanismo de "quadro ocioso" — ver
    /// <see cref="UpdateBackgroundArtIdleSender"/> pra condição completa de quando isto liga.
    /// Buffer nativo ÚNICO (não ping-pong como <see cref="Engine.PlaybackEngine"/> usa pro vídeo
    /// real) — decisão deliberada: o conteúdo nunca muda (é uma imagem estática, sempre os mesmos
    /// bytes a cada envio), então não existe o risco de sobrescrever um buffer que a NDI SDK ainda
    /// esteja lendo de um envio assíncrono anterior (esse risco só existe quando o CONTEÚDO muda
    /// quadro a quadro, caso do vídeo real — ver comentário de <see cref="OnEngineFrameReady"/>).
    /// <see cref="_backgroundArtGate"/> protege só a troca do buffer (<see cref="ReplaceBackgroundArtBuffer"/>/
    /// <see cref="StopBackgroundArtTimer"/>, sempre na UI thread) contra o próprio
    /// <see cref="System.Threading.Timer"/> (thread do ThreadPool) tentando ler o ponteiro no meio
    /// de uma troca.
    /// </summary>
    private readonly object _backgroundArtGate = new();
    private Timer? _backgroundArtTimer;
    private IntPtr _backgroundArtBuffer = IntPtr.Zero;
    private volatile bool _backgroundArtSending;

    /// <summary>
    /// Correção pós-entrega (v1.0.128, 2026-12-21): DOIS buffers nativos alternados ("ping-pong"),
    /// mesmo padrão exato já usado por <see cref="Engine.PlaybackEngine"/> pro vídeo de arquivo (ver
    /// comentário de classe dele) — reaproveitados a cada quadro de uma fonte NDI RECEBIDA
    /// (<see cref="FeedExternalVideoFrame"/>) pra guardar a conversão BGRA→UYVY
    /// (<see cref="UyvyBgraConverter.ConvertFromBgra32"/>) pronta pra reenviar ao <see cref="_ndiSender"/>
    /// (que só fala UYVY, nunca BGRA — ver <see cref="Ndi.NdiSender.SendFrame"/>, variante ASSÍNCRONA).
    ///
    /// DELIBERADAMENTE ping-pong, não um buffer único com <see cref="Ndi.NdiSender.SyncPendingVideoFrame"/>
    /// chamado a cada quadro (como <see cref="_backgroundArtBuffer"/> faz) — ali o conteúdo NUNCA
    /// muda entre chamadas (arte estática), então syncar a cada tick do timer de 200ms é barato; aqui
    /// o conteúdo muda A CADA QUADRO de uma fonte ao vivo (até 60/seg) — sincronizar a cada quadro
    /// bloquearia a THREAD DE CAPTURA do <c>Ndi.NdiReceiver</c> esperando o envio anterior terminar,
    /// exatamente a mesma classe de problema de performance que motivou a troca SÍNCRONO→ASSÍNCRONO
    /// na Sprint NDI-video-async (ver comentário de classe de <see cref="Ndi.NdiSender"/>) — só que
    /// desta vez na thread de captura NDI em vez da de decodificação do LibVLC. Alternando entre dois
    /// buffers, o quadro N só volta a ser escrito na próxima vez que ESTE MESMO índice for usado de
    /// novo (dois quadros depois) — folga suficiente pro envio assíncrono anterior terminar sem
    /// nenhuma sincronização manual no caminho quente, e <see cref="Ndi.NdiSender.SendFrame"/> (se
    /// por acaso ainda não tiver terminado) sincroniza sozinho na chamada seguinte, mesmo raciocínio
    /// já documentado em <see cref="OnEngineFrameReady"/>.
    ///
    /// Redimensionar (resolução nova, só acontece ao trocar de fonte NDI — não no caminho quente) É
    /// uma exceção que PRECISA sincronizar antes de liberar o slot antigo — ver
    /// <see cref="SendExternalBgra32ToNdiOut"/>. <see cref="_externalFeedGate"/> protege os dois
    /// arrays/índice contra uma corrida real: <see cref="FeedExternalVideoFrame"/> roda na thread de
    /// captura própria do <c>Ndi.NdiReceiver</c> dono, mas <see cref="EndExternalFeed"/>/<see cref="Dispose"/>
    /// (que também liberam estes buffers) rodam na UI thread — um operador pode clicar Parar/trocar de
    /// cartucho no EXATO instante em que um quadro está chegando.
    /// </summary>
    private readonly object _externalFeedGate = new();
    private readonly IntPtr[] _externalFeedUyvyBuffers = new IntPtr[2];
    private readonly int[] _externalFeedUyvyBufferCapacitiesBytes = new int[2];
    private int _externalFeedUyvyBufferIndex;

    /// <summary>Buffers gerenciados reaproveitados por <see cref="FeedExternalVideoFrame"/> — <see cref="_externalFeedBgraScratch"/> guarda a cópia "destridada" (tightly packed) do quadro BGRA32 nativo recebido; <see cref="_externalFeedUyvyScratch"/> guarda a conversão BGRA→UYVY (<see cref="UyvyBgraConverter.ConvertFromBgra32"/>) antes de copiar pro buffer nativo acima. Nenhum dos dois precisa de lock — só lidos/escritos pela mesma thread de captura, uma chamada de cada vez, nunca concorrente consigo mesma.</summary>
    private byte[]? _externalFeedBgraScratch;
    private byte[]? _externalFeedUyvyScratch;

    /// <summary>
    /// Correção pós-entrega (v1.0.130, 2026-12-21): usuário reportou que, ao clicar numa fonte NDI, a
    /// saída "não abre" de início — fica mostrando o quadro de algo exibido ANTERIORMENTE (nem a arte
    /// de fundo, nem o NDI) por um tempo, até eventualmente começar a piscar entre a arte de fundo e o
    /// NDI. Causa raiz: <see cref="BeginExternalFeed"/> marcava <see cref="State"/> = Playing na hora,
    /// ANTES de qualquer quadro de verdade ter chegado da rede — isso desligava a arte de fundo
    /// imediatamente (via <see cref="UpdateBackgroundArtIdleSender"/>), mas como nenhum conteúdo novo
    /// ainda existia pra ocupar o lugar dela, a saída ficava sem NENHUM produtor escrevendo nela
    /// durante toda a janela de conexão da fonte NDI (que pode levar de alguns quadros a alguns
    /// segundos, mesmo depois do aquecimento da v1.0.129) — daí o quadro antigo "congelado" na tela.
    ///
    /// Estes dois campos adiam a transição pra Playing até o PRIMEIRO quadro de verdade chegar (ver
    /// <see cref="FeedExternalVideoFrame"/>) — exatamente como um vídeo de arquivo já se comporta hoje
    /// (fica em Cue, mostrando a arte de fundo normalmente, até o LibVLC confirmar que já está
    /// tocando de verdade). <see cref="_externalFeedActive"/> é verdadeiro do início de
    /// <see cref="BeginExternalFeed"/> até <see cref="EndExternalFeed"/> (guarda contra um quadro
    /// atrasado da thread de captura chegando depois do feed já ter sido encerrado/trocado — nunca
    /// deve reviver o Deck pra Playing nesse caso). <see cref="_externalFeedAwaitingFirstFrame"/> é
    /// consumido (volta a falso) na primeira vez que um quadro chega depois de um
    /// <see cref="BeginExternalFeed"/> — nunca dispara a transição de novo até o próximo
    /// Begin/EndExternalFeed.
    /// </summary>
    private bool _externalFeedActive;
    private bool _externalFeedAwaitingFirstFrame;

    /// <summary>
    /// Correção pós-entrega (v1.0.134, 2026-12-22): usuário reportou que uma imagem (PNG) de um
    /// cartucho pisca a arte de fundo e "volta pro png" logo depois de ser parada (clicar de novo no
    /// mesmo cartucho, no painel Vídeos). Causa raiz: <see cref="Stop"/> (o método ligado a
    /// <see cref="StopCommand"/>) chama <see cref="Engine.PlaybackEngine.Stop"/>, que — por nunca
    /// chamar <c>_mediaPlayer.Stop()</c> nativo (fix v1.0.65, histórico de crash já documentado) —
    /// implementa "parar" como <c>_mediaPlayer.Pause()</c> + rebobinar pra 0, e levanta manualmente
    /// <c>StateChanged(Stopped)</c> logo em seguida. Só que esse <c>Pause()</c> interno TAMBÉM aciona o
    /// evento nativo ASSÍNCRONO <c>_mediaPlayer.Paused</c> do próprio LibVLC (mesma classe de atraso já
    /// confirmada várias vezes nesta sprint para Stopped/Error) — que chega DEPOIS do `Stopped`
    /// síncrono já ter ligado a arte de fundo (<see cref="State"/> = Cue), sequestrando
    /// <see cref="State"/> pra <see cref="DeckPlaybackState.Paused"/>. Como Paused NÃO está em
    /// <see cref="IsBackgroundArtIdleState"/> (correto — um Pause de verdade, pelo botão de Pause do
    /// Deck, deve manter o quadro congelado na tela, não reativar a arte de fundo), esse Paused
    /// espúrio desliga a arte de fundo de novo e deixa visível o que quer que o LibVLC ainda estivesse
    /// entregando num player pausado (tipicamente o próprio quadro da imagem) — exatamente o "pisca a
    /// imagem padrão e volta pro png" relatado.
    ///
    /// No painel Vídeos (cartuchos), <see cref="PauseCommand"/> nunca é exposto/clicado (só Deck
    /// 1/Deck 2 têm botão de Pause de verdade — ver "mockup v9 deck buttons" no MainWindow.xaml), então
    /// QUALQUER evento nativo Paused chegando por esse canal é sempre espúrio. Esta flag distingue os
    /// dois casos sem precisar saber de onde veio o clique: só fica <c>true</c> entre uma chamada real
    /// a <see cref="Pause"/> (o método, ligado ao botão de Pause de verdade) e o próximo evento nativo
    /// Paused — <see cref="OnEngineStateChanged"/> só honra a transição pra
    /// <see cref="DeckPlaybackState.Paused"/> quando ela estiver ligada (e aí a consome, voltando a
    /// falso); qualquer Paused chegando com ela desligada (como o eco espúrio do Pause() interno de
    /// Stop()) é ignorado por completo, sem mexer em <see cref="State"/>.
    /// </summary>
    private bool _awaitingGenuinePauseConfirmation;

    /// <summary>
    /// Sprint Telas-Saida-Direta (2026-11-10): uma <see cref="ScreenOutputWindow"/> aberta por
    /// monitor atualmente selecionado em <see cref="Core.Deck.ScreenOutputDeviceNames"/> (só quando
    /// <see cref="Core.Deck.SendToScreens"/> está ligado) — ver <see cref="RefreshScreenOutputs"/>
    /// pra como esta lista é (re)montada. Todas compartilham o MESMO <see cref="_screenOutputBitmap"/>
    /// — escrever nele uma vez atualiza todas as telas ao mesmo tempo, sem laço nenhum aqui.
    /// </summary>
    private readonly List<ScreenOutputWindow> _screenOutputWindows = new();

    /// <summary>
    /// Sprint vMix Controller (2026-11-14, v1.0.77): Input que estava ativo no PGM do vMix no
    /// instante exato ANTES do corte de "Ao dar Play" deste Deck — capturado em
    /// <see cref="TriggerVMixOnPlay"/>, consumido e limpo em <see cref="TriggerVMixOnEnd"/> pra
    /// voltar o vMix pro que estava no ar antes deste VT (pedido explícito do usuário: "quando
    /// terminar o vmix voltar para a ultimo sinal que tava no ar antes de entrar o vt"). <c>null</c>
    /// sempre que não há nada capturado pra restaurar (vMix desligado, consulta ao vMix falhou, ou
    /// já foi restaurado) — <see cref="TriggerVMixOnEnd"/> NUNCA adivinha um Input pra voltar: sem
    /// valor capturado, não manda comando nenhum.
    /// </summary>
    private int? _vMixInputBeforePlay;

    /// <summary>
    /// Bitmap ÚNICO (1920x1080, Bgra32), criado sob demanda na UI thread, compartilhado por todas
    /// as <see cref="_screenOutputWindows"/> deste Deck — mesmo canvas fixo que
    /// <see cref="BackgroundArtRenderer"/> já usa. <see cref="WriteableBitmap"/> tem afinidade de
    /// thread (só pode ser escrito pela thread que o criou); por isso só é criado/escrito dentro de
    /// <see cref="Dispatcher.BeginInvoke(Delegate)"/> (sempre a UI thread), nunca direto na thread do
    /// callback do Engine.
    /// </summary>
    private WriteableBitmap? _screenOutputBitmap;

    /// <summary>
    /// Correção pós-entrega (v1.0.127, 2026-12-21): buffer BGRA32 final, reaproveitado a cada quadro
    /// — compartilhado por <see cref="ForwardFrameToScreens"/> (vídeo real/NDI) e
    /// <see cref="WriteBackgroundArtFrameToScreens"/> (arte de fundo ociosa). SEMPRE alocado com o
    /// tamanho FIXO do canvas (<see cref="BackgroundArtRenderer.FrameWidth"/> x
    /// <see cref="BackgroundArtRenderer.FrameHeight"/> x 4), o MESMO tamanho de
    /// <see cref="_screenOutputBitmap"/> — nunca redimensionado pra um tamanho diferente. A v1.0.126
    /// tinha redimensionado este buffer sob demanda pro tamanho NATIVO de cada quadro recebido (pra
    /// evitar estouro quando uma fonte NDI tem resolução diferente do canvas padrão) — mas como o
    /// campo é compartilhado, uma fonte NDI menor que o canvas deixava este buffer PEQUENO DEMAIS pra
    /// <see cref="WriteBackgroundArtFrameToScreens"/> (que sempre converte no tamanho fixo), quebrando
    /// a arte de fundo (regressão real, relatada pelo usuário logo após o teste do v1.0.126: "a
    /// imagem padrão ... agora não está funcionando"). Corrigido: este buffer volta a ser SEMPRE do
    /// tamanho fixo do canvas; um quadro de origem com resolução DIFERENTE (só pode acontecer com uma
    /// fonte NDI recebida — vídeo de arquivo e arte de fundo sempre usam o tamanho fixo) é convertido
    /// primeiro em <see cref="_screenOutputBgraNativeBuffer"/> (tamanho nativo) e então reamostrado
    /// pra este buffer via <see cref="ResizeBgra32Bilinear"/> (bilinear desde a v1.0.131 — era vizinho
    /// mais próximo antes), garantindo que o canvas inteiro seja sempre reescrito por completo (elimina
    /// também o outro sintoma relatado, pixels antigos "piscando" nas bordas não cobertas por um quadro
    /// NDI menor que o canvas).
    /// </summary>
    private byte[]? _screenOutputBgraBuffer;

    /// <summary>
    /// Correção pós-entrega (v1.0.127, 2026-12-21): buffer BGRA32 de ESCALA NATIVA — só usado como
    /// etapa intermediária em <see cref="ForwardFrameToScreens"/> quando o quadro recebido (só
    /// acontece com uma fonte NDI recebida) tem resolução DIFERENTE do canvas fixo
    /// (<see cref="BackgroundArtRenderer.FrameWidth"/> x <see cref="BackgroundArtRenderer.FrameHeight"/>).
    /// Redimensionado sob demanda pro tamanho exato de cada quadro nativo (mesmo padrão de
    /// <see cref="_screenOutputUyvyBuffer"/>) — nunca compartilhado com <see cref="_screenOutputBgraBuffer"/>,
    /// que agora precisa ficar sempre no tamanho fixo do canvas (ver comentário ali).
    /// </summary>
    private byte[]? _screenOutputBgraNativeBuffer;

    /// <summary>Cópia administrada reaproveitada do buffer nativo (<see cref="Engine.EngineFrameReadyEventArgs.Data"/>, um <see cref="IntPtr"/>) de cada quadro — precisa existir porque <see cref="UyvyBgraConverter.ConvertToBgra32"/> trabalha sobre <c>byte[]</c>, nunca indexando um ponteiro nativo diretamente (lento demais chamado por quadro).</summary>
    private byte[]? _screenOutputUyvyBuffer;

    /// <summary>
    /// Guarda de "descarte de quadro" — verdadeiro enquanto um <see cref="Dispatcher.BeginInvoke(Delegate)"/>
    /// anterior ainda não rodou na UI thread. Se a UI thread estiver ocupada/lenta, o próximo quadro
    /// do callback do Engine simplesmente NÃO despacha (em vez de empilhar despachos sem limite) —
    /// mesmo espírito de "nunca deixar uma fila crescer sem limite" já preocupação documentada deste
    /// projeto (ver pendência histórica "Fila de áudio NDI saturada" em versao-atual.md).
    /// </summary>
    private volatile bool _screenFrameInFlight;

    private string _loadedFileName = "Vazio";
    private string? _loadedFilePath;
    private DeckPlaybackState _state = DeckPlaybackState.Cue;
    private double _progress;
    private string _currentTime = "00:00";

    /// <summary>
    /// Sprint Deck-Seek-Bar-Fix (2026-09-15): verdadeiro enquanto o operador estiver com o botão do
    /// mouse pressionado sobre a barra de execução (<see cref="BeginSeekDrag"/>/
    /// <see cref="EndSeekDrag"/>, chamados pelo code-behind em MainWindow.xaml.cs). Usado só por
    /// <see cref="OnEnginePositionChanged"/> pra CONGELAR Progress/CurrentTime/RemainingTime enquanto
    /// dura o arraste — causa raiz real do bug reportado ("a barra não deixa voltar"): o Value da
    /// barra é ligado (Mode=OneWay) direto em Progress, e um tick real de posição chegando NO MEIO
    /// do arraste sobrescrevia a posição que o operador estava escolhendo com a posição real de
    /// reprodução (que só anda pra frente) — empurrando a barra de volta pra frente e brigando com
    /// qualquer arrasto pra TRÁS especificamente (um arrasto pra frente era mascarado pelo mesmo
    /// empurrão, por isso o sintoma só aparecia indo pra trás).
    /// </summary>
    private bool _isSeekDragging;
    private string _remainingTime = "--:--";

    /// <summary>
    /// Sprint Deck-Seek-Bar (2026-09-12): duracao total conhecida do arquivo carregado — vem do
    /// MESMO <see cref="Engine.EnginePositionChangedEventArgs.Duration"/> que ja alimentava
    /// <see cref="RemainingTime"/>, so que guardada aqui tambem (nao existia como campo antes desta
    /// sprint) pra <see cref="SeekToProgress"/> poder converter um percentual (0-100, vindo do
    /// controle deslizante da Presentation) de volta pra um <see cref="TimeSpan"/> concreto sem
    /// precisar esperar o proximo evento do Engine. Nula enquanto a duracao real nao for conhecida
    /// (arquivo ainda carregando, ou sem duracao valida) — mesmo estado "desconhecido" que
    /// <see cref="RemainingTime"/> ja tratava como "--:--".
    /// </summary>
    private TimeSpan? _duration;

    private string _durationDisplay = "--:--";
    private bool _loopEnabled;
    private bool _isDragOver;

    /// <summary>
    /// Diagnostico pos-crash (2026-08-11, mesmo dia): verdadeiro depois que o primeiro bloco de
    /// audio de um Play chega em <see cref="OnEngineAudioFrameReady"/> — usado so pra mostrar UMA
    /// mensagem de status confirmando que o pipeline de audio-pro-NDI esta sendo executado de
    /// verdade (com os numeros reais recebidos), em vez de descobrir isso as cegas. Resetado a cada
    /// <see cref="Play"/> pra confirmar de novo em toda nova reproducao.
    /// </summary>
    private bool _audioNdiDiagnosticShown;
    private bool _isAutoMode;
    private bool _disposed;

    /// <summary>
    /// Correção pós-entrega (v1.0.129, 2026-12-21): usuário reportou que, ao clicar pra tocar um
    /// vídeo, a arte de fundo (imagem padrão) aparece por um instante ANTES do vídeo de verdade —
    /// "ele tenta mostrar a imagem de fundo antes e depois ir para vídeo". Causa raiz: <see cref="Load"/>
    /// sempre chama <see cref="ResetToCue"/> primeiro (necessário — <see cref="Load"/> também é usado
    /// sozinho, sem Play imediato, pelo carregamento automático do Modo Automático da Playlist, onde
    /// SE QUER mostrar a arte de fundo até o operador apertar Play manualmente), o que liga a arte de
    /// fundo de verdade (escreve nas Telas, religa o timer de reenvio NDI) — só pra ela ser desligada
    /// de novo um instante depois, quando o evento REAL de "tocando" do LibVLC chega (assíncrono, nunca
    /// instantâneo — ver <see cref="OnEngineStateChanged"/>). Esse instante entre os dois é visível
    /// como um "flash" da arte de fundo antes do vídeo aparecer.
    ///
    /// Esta flag deixa <see cref="VideoBankViewModel.PlayPad"/> (o ÚNICO chamador que sempre faz
    /// Load+Play juntos, no mesmo clique, nunca um sem o outro) avisar que nenhum <see cref="ResetToCue"/>
    /// que aconteça daqui até o Play de verdade começar deve mexer na arte de fundo — porque um Play de
    /// verdade já vem a seguir, na mesma chamada. Nunca usada pelo carregamento do Modo Automático (que
    /// nunca chama <see cref="SuppressIdleBackgroundArtUntilPlaying"/>) — esse caminho continua
    /// mostrando a arte de fundo normalmente entre o carregar e o Play manual, sem nenhuma mudança de
    /// comportamento.
    ///
    /// Correção pós-entrega (v1.0.131, 2026-12-22): usuário reportou um flash da arte de fundo também
    /// ao trocar DIRETAMENTE de um cartucho tocando pra outro (não só no Play isolado já coberto pela
    /// v1.0.129) — "dei play em um, qd dou play em outro ele tenta colocar a imagem padrão de fundo e
    /// aí ir pro outro". Causa raiz: até a v1.0.130, esta flag era consumida (volta a falso) na
    /// PRIMEIRA vez que <see cref="UpdateBackgroundArtIdleSender"/> rodasse — exatamente a chamada
    /// SÍNCRONA que o próprio <see cref="Load"/> já faz, dentro do seu <see cref="ResetToCue"/> inicial.
    /// Só que <see cref="Engine.PlaybackEngine.Load"/> reatribui <c>_mediaPlayer.Media</c> enquanto o
    /// player ainda está tocando o cartucho ANTERIOR — e, como já confirmado pela correção do PNG em
    /// loop (v1.0.130), reatribuir <c>Media</c> num player que já está tocando aciona um evento NATIVO
    /// <c>Stopped</c> dentro do próprio LibVLC, disparado numa thread interna, de forma ASSÍNCRONA (sem
    /// horário garantido). Esse <c>Stopped</c> tardio chega em <see cref="OnEngineStateChanged"/> →
    /// <see cref="ResetToCue"/> DEPOIS que a flag (de uso único) já tinha sido consumida pela chamada
    /// síncrona de dentro do próprio <see cref="Load"/> — e, se chegar DEPOIS do evento real
    /// <c>Playing</c> do cartucho novo já ter ligado o Deck, essa segunda chamada (sem supressão
    /// nenhuma mais) religava a arte de fundo de verdade por um instante, exatamente o "pisca entre os
    /// dois" relatado.
    ///
    /// Corrigido trocando o desarme de "consumida no primeiro uso" pra "persiste até a transição REAL
    /// pra Playing acontecer" (ver o setter de <see cref="State"/>, que zera esta flag quando
    /// <c>value == DeckPlaybackState.Playing</c>) — qualquer <see cref="ResetToCue"/> espúrio no meio do
    /// caminho (um ou vários, nunca importa quantos) fica suprimido até lá, sem nenhuma janela de
    /// "primeira consumida, segunda já desprotegida". Isso também exige desarmar a flag explicitamente
    /// nos dois pontos onde a transição real pra Playing NUNCA vai acontecer — senão ela ficaria presa
    /// ligada pra sempre: (a) <see cref="CancelIdleBackgroundArtUntilPlayingSuppression"/>, chamado pelo
    /// próprio <see cref="VideoBankViewModel.PlayPad"/> quando o arquivo é recusado/corrompido (mesma
    /// rede de segurança já existente desde a v1.0.129, só reescrita pra também desarmar esta flag); (b)
    /// o mesmo método, chamado no início de <see cref="VideoBankViewModel.Stop"/> — cobre o caso raro de
    /// o operador clicar de novo no MESMO cartucho (pra pará-lo) tão rápido que o evento <c>Playing</c>
    /// do Play anterior ainda não tenha chegado; sem isso, o Stop ficaria com a arte de fundo suprimida
    /// por engano justo quando o usuário queria vê-la.
    /// </summary>
    private bool _suppressIdleBackgroundArtUntilPlaying;

    /// <summary>
    /// Sprint Preview-Isolado (2026-08-15): verdadeiro enquanto a reprodução em andamento foi
    /// iniciada por <see cref="Preview"/> (não por <see cref="Play"/>) — usado por
    /// <see cref="Stop"/>/<see cref="Clear"/>/<see cref="OnEngineMediaEnded"/> pra saber se devem
    /// notificar o MainViewModel (pausa de Cartucheira, aviso UDP de fim) ou não: uma sessão que
    /// nunca foi "ao vivo" (Preview) também não pode terminar mandando avisos de "ao vivo terminou".
    /// Resetado em <see cref="Load"/> (toda carga nova começa "limpa") e a cada chamada de
    /// <see cref="Play"/>/<see cref="Preview"/> (a mais recente decide).
    /// </summary>
    private bool _isPreviewOnly;

    /// <summary>
    /// Sprint Áudio-Livewire-Duplo-Fix (2026-09-15): guarda o último valor que ESTE ViewModel mandou
    /// pra <see cref="Engine.PlaybackEngine.SetLocalAudioMuted"/>, pra <see cref="SetAudioOutputDevice"/>
    /// e <see cref="Preview"/> só chamarem o Engine de novo quando o valor REALMENTE muda — nunca a
    /// cada Play/Preview redundantemente. Motivo: o usuário reportou que o áudio local do Preview
    /// passou a engasgar (corta e volta, umas 4 vezes) logo no começo depois da correção do mudo
    /// (v1.0.30) — suspeita forte é que chamar <c>MediaPlayer.Mute = false</c> (mesmo quando já era
    /// false, um no-op do ponto de vista do valor) bem no instante em que o LibVLC ainda está
    /// inicializando o "aout" (mesma janela de instabilidade já documentada em
    /// <see cref="Engine.PlaybackEngine.SetAudioOutputDevice"/>, pesquisa externa do issue #1119 do
    /// vlcj) pode empurrar o subsistema de áudio a reconfigurar/reabrir o fluxo, causando esse
    /// engasgo — mesmo sem NENHUMA mudança real de valor. Reduzir as chamadas ao estritamente
    /// necessário (só quando o mudo precisa mesmo mudar) é a correção mais segura e conservadora,
    /// sem tocar em nada mais do mecanismo já existente. Começa em falso (estado real do LibVLC antes
    /// de qualquer Play/Preview desta instância).
    /// </summary>
    private bool _localAudioMuted;

    /// <summary>
    /// Sprint Livewire-4 (2026-09-14): <paramref name="resolveLivewireOutput"/> e
    /// <paramref name="getLivewireNetworkInterfaceIp"/> são novos — o MainViewModel os passa (mesmas
    /// duas funções já injetadas em cada <see cref="AudioBankViewModel"/>) pra este Deck poder
    /// resolver uma Saída Livewire selecionada sem precisar conhecer a lista completa configurada em
    /// Configurações nem a interface de rede escolhida; ver <see cref="UpdateLivewireSender"/>.
    ///
    /// Sprint Arte-de-Fundo (2026-11-10): <paramref name="getActiveBackgroundArtPath"/> é novo,
    /// mesmo padrão dos dois acima (função injetada pelo MainViewModel, lê sempre a configuração
    /// persistida mais recente) — resolve o caminho do arquivo da arte de fundo ATIVA agora
    /// (Configurações → Arte de Fundo), ou nulo se nenhuma estiver ativa. Ver
    /// <see cref="UpdateBackgroundArtIdleSender"/>/<see cref="RefreshBackgroundArt"/>.
    /// </summary>
    public DeckViewModel(
        string name,
        LibVLC libVlc,
        Action<DeckViewModel> onPlay,
        Action<DeckViewModel> onPause,
        Action<DeckViewModel> onStop,
        Action<DeckViewModel> onMediaEnded,
        Action<DeckViewModel, string> onError,
        Action<string> onStatus,
        Func<string, LivewireOutputSettings?> resolveLivewireOutput,
        Func<string?> getLivewireNetworkInterfaceIp,
        Func<string?> getActiveBackgroundArtPath,
        Action<DeckViewModel>? onPreview = null,
        Action<DeckViewModel>? onPreviewEnd = null)
    {
        ArgumentNullException.ThrowIfNull(libVlc);

        Name = name;

        // Sprint Config (2026-08-08): o Deck passa a envolver de fato um Core.Deck (arquitetura
        // §12) em vez de guardar SendToVMix/SendToResolume em bools soltos — os dois OutputRoute
        // abaixo (vMix/Resolume, Enabled=true por padrao, mesmo valor default que os bools tinham
        // antes) sao a fonte de verdade agora, e sao o que a tela de Configuracao (engrenagem)
        // edita de verdade. NdiChannelName/AutomationActions comecam vazios ate o operador
        // preencher na mesma tela.
        DomainDeck = new Deck
        {
            Name = name,
            OutputRoutes =
            {
                new OutputRoute { Destination = "vMix", OutputType = OutputRouteType.VMix, Enabled = true, Priority = 0 },
                new OutputRoute { Destination = "Resolume", OutputType = OutputRouteType.Resolume, Enabled = true, Priority = 1 }
            }
        };

        _onPlay = onPlay ?? throw new ArgumentNullException(nameof(onPlay));
        _onPause = onPause ?? throw new ArgumentNullException(nameof(onPause));
        _onStop = onStop ?? throw new ArgumentNullException(nameof(onStop));
        _onMediaEnded = onMediaEnded ?? throw new ArgumentNullException(nameof(onMediaEnded));
        _onError = onError ?? throw new ArgumentNullException(nameof(onError));
        _onStatus = onStatus ?? throw new ArgumentNullException(nameof(onStatus));

        // Sprint Áudio-Unificado (2026-09-15): onPreview/onPreviewEnd são opcionais (default no-op)
        // pra não quebrar nenhum outro lugar que ainda construa um DeckViewModel sem eles — o
        // MainViewModel de verdade sempre passa os dois (ver construtor), pra mandar os avisos UDP
        // novos de "Preview iniciou"/"Preview terminou" pra mesa/console externa.
        _onPreview = onPreview ?? (_ => { });
        _onPreviewEnd = onPreviewEnd ?? (_ => { });
        _resolveLivewireOutput = resolveLivewireOutput ?? throw new ArgumentNullException(nameof(resolveLivewireOutput));
        _getLivewireNetworkInterfaceIp = getLivewireNetworkInterfaceIp ?? throw new ArgumentNullException(nameof(getLivewireNetworkInterfaceIp));
        _getActiveBackgroundArtPath = getActiveBackgroundArtPath ?? throw new ArgumentNullException(nameof(getActiveBackgroundArtPath));

        _engine = new Engine.PlaybackEngine(libVlc);
        _engine.StateChanged += OnEngineStateChanged;
        _engine.PositionChanged += OnEnginePositionChanged;
        _engine.MediaEnded += OnEngineMediaEnded;
        _engine.ErrorOccurred += OnEngineError;

        // Sprint NDI (2026-08-09): tenta criar o emissor NDI deste Deck agora, pra ele ficar
        // "sempre quente" (pesquisa-ndi-switching.md) assim que o Deck existe, nao so quando o
        // operador der o primeiro Play. Nome do canal ainda nao foi definido pelo operador nesse
        // ponto do construtor (DomainDeck.NdiChannelName comeca nulo) — cai pro nome do Deck
        // ("Deck 1"/"Deck 2") ate a tela de Configuracao ser usada. Limitacao conhecida desta
        // sprint: renomear o canal NDI depois exige reiniciar o programa (o NdiSender ja foi criado
        // com o nome antigo) — sera resolvido numa sprint futura de hardening.
        try
        {
            var ndiName = !string.IsNullOrWhiteSpace(DomainDeck.NdiChannelName) ? DomainDeck.NdiChannelName! : Name;
            _ndiSender = new NdiSender(ndiName);
        }
        catch (Exception ex)
        {
            // Qualquer falha aqui (DLL nativa ausente, NDI Runtime nao instalado, etc.) NAO pode
            // derrubar o Deck inteiro — reproducao local continua funcionando normalmente, so sem
            // saida NDI. Excecao generica de proposito: e a fronteira com codigo nativo (P/Invoke),
            // onde o tipo exato da falha varia com o motivo (DLL ausente, SDK incompativel, etc.).
            _ndiSender = null;
            _onStatus($"{Name}: NDI indisponivel ({ex.Message})");
        }

        // Sprint NDI-audio (2026-08-11): mesmo canal NDI, agora tambem carregando audio — mesma
        // ligacao direta (sem RunOnUiThread) do FrameReady acima, pelo mesmo motivo de latencia.
        //
        // Sprint Livewire-4 (2026-09-14): esta assinatura SAIU do try/catch acima de proposito —
        // AudioFrameReady agora tem DOIS consumidores possiveis dentro de OnEngineAudioFrameReady, o
        // NdiSender (so quando NDI estiver disponivel, ver acima) e o LivewireSender deste Deck (so
        // quando uma Saida Livewire estiver selecionada, ver UpdateLivewireSender) — os dois ja sao
        // null-safe sozinhos ali dentro. Antes desta sprint, uma maquina sem NDI instalado tambem
        // ficava sem Livewire nativo no Deck, sem nenhum aviso honesto sobre o motivo — bug real
        // corrigido junto com esta sprint, nao so uma limpeza cosmetica.
        _engine.AudioFrameReady += OnEngineAudioFrameReady;

        // Sprint Telas-Saida-Direta (2026-11-10): FrameReady (video) SAIU do try/catch de NDI acima
        // de proposito, mesmo motivo exato da correcao do AudioFrameReady na Sprint Livewire-4 (ver
        // comentario acima) — agora OnEngineFrameReady tambem tem DOIS consumidores possiveis
        // (_ndiSender?.SendFrame, so quando NDI estiver disponivel, e ForwardFrameToScreens, so
        // quando este Deck tiver SendToScreens ligado — os dois ja sao null-safe/condicionais
        // sozinhos ali dentro). Sem esta mudanca, uma maquina SEM NDI instalado tambem ficaria sem
        // conseguir mandar video pras Telas — justamente o cenario que o usuario descreveu querer
        // ("nao vou mais mandar pro resolume, vou mandar pra essas telas"), que não deveria depender
        // da NDI SDK estar instalada pra funcionar.
        _engine.FrameReady += OnEngineFrameReady;

        PlayCommand = new RelayCommand(_ => Play(), _ => HasVideo && State != DeckPlaybackState.Playing);
        PauseCommand = new RelayCommand(_ => Pause(), _ => State == DeckPlaybackState.Playing);
        StopCommand = new RelayCommand(_ => Stop(), _ => State != DeckPlaybackState.Cue);

        // Clear (ajustes de Deck, 2026-08-09): esvazia o Deck de vez — diferente do Stop (que
        // mantem a midia carregada pra recomecar do inicio), Clear tira a midia do Engine tambem.
        // Habilitado sempre que houver algo carregado (mesma logica do HasVideo que o Play/Preview
        // ja usam).
        ClearCommand = new RelayCommand(_ => Clear(), _ => HasVideo);

        // Loop (mockup v8, nota #8): virou um botao de toggle na linha de transporte, no lugar do
        // antigo ComboBox "Sem loop"/"Loop do arquivo" — mesmo efeito real sobre o Engine, so a
        // interacao mudou (um clique liga/desliga, sem abrir lista).
        // Correção pós-entrega #12, Sprint Reformulação-Visual-Neon (2026-11-24): até aqui este
        // botão NUNCA tinha CanExecute (sempre habilitado, cor cheia mesmo com o Deck vazio) —
        // usuário reportou de novo que "ainda está o next aceso e o loop aceso" num Deck
        // descarregado, depois de já ter confirmado a correção #10 (onde Play/Pause/Clear/Stop/
        // Preview dimmed vazios) como correta — pediu explicitamente pra ficar "tudo sem estar
        // aceso quando está descarregado". Ganhou a MESMA condição de HasVideo que Clear já usa.
        ToggleLoopCommand = new RelayCommand(_ => ToggleLoop(), _ => HasVideo);

        // Next (mockup v8, nota #17): avanca manualmente pro proximo item da Playlist. So existe
        // de verdade quando houver uma Playlist real pra avancar — isso entra numa sprint futura
        // (roadmap, item "Integracao completa com a UI" / Playlist real). Ate la, clicavel e
        // honesto sobre nao fazer nada ainda, igual ao OpenSettingsCommand.
        // Correção pós-entrega #12 (2026-11-24): mesmo motivo do ToggleLoopCommand acima — ganhou
        // CanExecute tied a HasVideo, mesmo sem o clique ainda fazer nada de fato (continua só
        // avisando "ainda não implementado" quando clicável) — item puramente visual, não muda a
        // lógica (ainda stub) de propósito.
        NextCommand = new RelayCommand(_ => _onStatus($"{Name}: avancar pra proxima midia da Playlist ainda nao implementado."), _ => HasVideo);

        // Preview (mockup v8, notas #8/#10; reescrito na Sprint Preview-Isolado, 2026-08-15, e de
        // novo na Sprint Áudio-Unificado, 2026-09-15): usa a MESMA area de video que ja existe neste
        // card (a que o comentario original chamava de "tela cheia deste Deck") — nao existe janela
        // separada, decisao confirmada com o usuario. O que mudou de verdade e o que acontece por
        // tras: Preview agora e um metodo proprio (ver Preview()), NAO chama mais Play() — nao
        // alimenta o player de captura NDI, nao dispara o callback onPlay (logo, nao pausa a
        // Cartucheira, nao espelha pro Deck 2). Desde a Sprint Áudio-Unificado, Preview usa a MESMA
        // placa de audio do Play (o campo separado PreviewAudioDeviceId foi removido) e manda seu
        // proprio aviso UDP dedicado (onPreview/onPreviewEnd) pra mesa/console externa. E a distincao
        // real "so conferir x ir ao ar" que o comentario antigo dizia so fazer sentido quando o NDI
        // existisse — o NDI existe desde a Sprint NDI, e o Preview continua de fato fora dele.
        PreviewCommand = new RelayCommand(_ => Preview(), _ => HasVideo && State != DeckPlaybackState.Playing);

        // Auto/Manual (mockup v8, nota #13): cada Deck decide se aceita receber o proximo item da
        // Playlist sozinho (Auto) ou so quando o operador carregar manualmente (Manual). Desde a
        // Sprint 4 (2026-11-16, v1.0.89, pedido do usuario apos testar a Playlist de verdade) isto
        // avanca de fato: junto com o "disjuntor geral" da Playlist (PlaylistViewModel.AutoModeEnabled),
        // quando este Deck termina de tocar sozinho (fim natural, nunca Stop/Clear manual) a proxima
        // Lauda da sequencia CARREGA sozinha aqui — nunca aperta Play sozinho, o operador continua
        // decidindo a hora de ir ao ar. Ver MainViewModel.TryAutoAdvancePlaylist.
        SetAutoModeCommand = new RelayCommand(_ => SetAutoMode(true));
        SetManualModeCommand = new RelayCommand(_ => SetAutoMode(false));
    }

    public string Name { get; }

    /// <summary>Estado do botao de loop (mockup v8: toggle, nao mais ComboBox) — espelha <see cref="Engine.PlaybackEngine.LoopEnabled"/>.</summary>
    public bool LoopEnabled
    {
        get => _loopEnabled;
        private set => SetProperty(ref _loopEnabled, value);
    }

    /// <summary>
    /// "Auto" (aceita o proximo item da Playlist sozinho, quando o Modo Automatico geral da
    /// Playlist tambem estiver ligado) ou "Manual" (so por comando do operador) — ver comentario
    /// do construtor sobre o que isto ja faz de verdade desde a Sprint 4.
    /// </summary>
    public bool IsAutoMode
    {
        get => _isAutoMode;
        private set => SetProperty(ref _isAutoMode, value);
    }

    /// <summary>
    /// Objeto de dominio (arquitetura §12) que este ViewModel envolve de verdade desde a Sprint
    /// Config (2026-08-08) — guarda NdiChannelName, os OutputRoute de vMix/Resolume (host/porta/
    /// input/layer em Configuration) e AutomationActions. A janela unica de Configuracoes
    /// (Views.SettingsWindow, aberta pelo MainViewModel.OpenSettingsCommand) le e escreve neste
    /// objeto direto, via DeckSettingsViewModel/DeckSettingsPanel.
    /// </summary>
    public Deck DomainDeck { get; }

    /// <summary>
    /// Exibido como "pill" no cabecalho do Deck (mockup v8, nota #8) — reflete
    /// <see cref="DomainDeck"/>.OutputRoutes (vMix). Desde a Sprint Config, o setter e publico e de
    /// verdade: quem escreve aqui e a tela de Configuracao (engrenagem), nao mais um checkbox no
    /// proprio card do Deck. Desde a v1.0.77 (Sprint vMix Controller), "marcado" JA significa "este
    /// Deck corta o vMix de verdade ao dar Play/terminar" — ver <see cref="TriggerVMixOnPlay"/>/
    /// <see cref="TriggerVMixOnEnd"/>. A cor da pill em si continua so refletindo este bool (nao um
    /// "conectado" de verdade — nao ha handshake persistente com o vMix, so chamadas HTTP pontuais).
    /// </summary>
    public bool SendToVMix
    {
        get => GetOutputRoute(OutputRouteType.VMix).Enabled;
        set
        {
            var route = GetOutputRoute(OutputRouteType.VMix);
            if (route.Enabled == value)
            {
                return;
            }

            route.Enabled = value;
            OnPropertyChanged();
            RaiseOutputDependentPropertiesChanged();
        }
    }

    public bool SendToResolume
    {
        get => GetOutputRoute(OutputRouteType.Resolume).Enabled;
        set
        {
            var route = GetOutputRoute(OutputRouteType.Resolume);
            if (route.Enabled == value)
            {
                return;
            }

            route.Enabled = value;
            OnPropertyChanged();
            RaiseOutputDependentPropertiesChanged();
        }
    }

    /// <summary>
    /// Sprint vMix Controller (2026-11-14, v1.0.77) — primeira chamada de rede de verdade pro vMix
    /// deste projeto (ver <see cref="VMixClient"/> pro porquê de HTTP em vez de TCP). Chamado pelo
    /// <c>MainViewModel.OnDeckPlay</c> assim que este Deck entra em Play. Comportamento: com
    /// <see cref="SendToVMix"/> ligado e Host+Input preenchidos na aba vMix, (1) pergunta ao vMix
    /// qual Input está no PGM AGORA (antes de qualquer corte — é o valor que
    /// <see cref="TriggerVMixOnEnd"/> vai restaurar depois) e guarda em
    /// <see cref="_vMixInputBeforePlay"/>; (2) espera um pré-roll curto (~150ms, arquitetura/
    /// pesquisa-ndi-switching.md §3 — nunca cortar simultâneo ao início do playback, garante frame
    /// NDI real fluindo antes do vMix ver o corte); (3) corta o PGM pro Input configurado deste Deck.
    /// Transição/duração vêm de uma ação "Ao dar Play → vMix" cadastrada na aba Automação deste Deck,
    /// se existir — senão usa Corte seco por padrão (nenhuma ação cadastrada é suficiente pro
    /// disparo funcionar; a aba Automação é só pra customizar, nunca obrigatória). Tudo em
    /// fire-and-forget assíncrono (nunca bloqueia o Play local) — qualquer falha de rede vira só uma
    /// linha no Logs (<see cref="_onStatus"/>), nunca uma exceção.
    /// </summary>
    public void TriggerVMixOnPlay()
    {
        if (!SendToVMix)
        {
            return;
        }

        var route = GetOutputRoute(OutputRouteType.VMix);
        var host = GetRouteConfigValue(route, "Host");
        var input = GetRouteConfigValue(route, "Input");
        if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(input))
        {
            _onStatus($"{Name}: \"Enviar para vMix\" está marcado mas Host/Input não foram preenchidos em Configurações → vMix — nenhum comando foi enviado.");
            return;
        }

        var port = ResolveVMixPort(route);
        var action = DomainDeck.AutomationActions.FirstOrDefault(a => a.Trigger == AutomationTrigger.OnPlay && a.Destination == OutputRouteType.VMix);
        var useFade = action?.Transition == TransitionType.Fade;
        var durationMs = action?.TransitionDurationMs ?? 0;

        _ = RunVMixOnPlayAsync(host, port, input, useFade, durationMs);
    }

    private async Task RunVMixOnPlayAsync(string host, string port, string input, bool useFade, int durationMs)
    {
        var previousInput = await VMixClient.GetActiveInputAsync(host, port).ConfigureAwait(false);
        _vMixInputBeforePlay = previousInput;

        await Task.Delay(150).ConfigureAwait(false);

        var (ok, error) = await VMixClient.CutToInputAsync(host, port, input, useFade, durationMs).ConfigureAwait(false);
        RunOnUiThread(() => _onStatus(ok
            ? $"{Name}: vMix cortado pro Input \"{input}\"{(previousInput is int p ? $" (estava no Input {p})" : " (não foi possível ler o Input anterior — nada será restaurado ao terminar)")}."
            : $"{Name}: falha ao comandar o vMix ao dar Play: {error}."));
    }

    /// <summary>
    /// Sprint vMix Controller (2026-11-14, v1.0.77) — contrapartida de <see cref="TriggerVMixOnPlay"/>.
    /// Chamado pelo <c>MainViewModel</c> de <c>OnDeckStop</c> E <c>OnDeckMediaEnded</c> (mesmo
    /// critério de "terminou" já usado em todo o programa — arquitetura "Comportamento do Stop":
    /// Stop dispara as mesmas ações de Fim, nunca deixa o vMix apontado pro Deck parado/congelado).
    /// Só manda comando se <see cref="_vMixInputBeforePlay"/> tiver um valor capturado de verdade —
    /// de propósito NUNCA inventa um Input pra voltar (vMix desligado, nunca deu Play, ou a consulta
    /// em <see cref="TriggerVMixOnPlay"/> falhou são todos "nada a fazer", silenciosamente corretos).
    /// Transição/duração vêm de uma ação "Ao terminar → vMix" cadastrada na aba Automação, se
    /// existir — senão Corte seco por padrão, mesmo critério de <see cref="TriggerVMixOnPlay"/>.
    /// </summary>
    public void TriggerVMixOnEnd()
    {
        if (!SendToVMix)
        {
            return;
        }

        if (_vMixInputBeforePlay is not int previousInput)
        {
            return;
        }

        _vMixInputBeforePlay = null;

        var route = GetOutputRoute(OutputRouteType.VMix);
        var host = GetRouteConfigValue(route, "Host");
        if (string.IsNullOrWhiteSpace(host))
        {
            return;
        }

        var port = ResolveVMixPort(route);
        var action = DomainDeck.AutomationActions.FirstOrDefault(a => a.Trigger == AutomationTrigger.OnEnd && a.Destination == OutputRouteType.VMix);
        var useFade = action?.Transition == TransitionType.Fade;
        var durationMs = action?.TransitionDurationMs ?? 0;

        _ = RunVMixOnEndAsync(host, port, previousInput, useFade, durationMs);
    }

    private async Task RunVMixOnEndAsync(string host, string port, int previousInput, bool useFade, int durationMs)
    {
        var (ok, error) = await VMixClient.CutToInputAsync(host, port, previousInput.ToString(System.Globalization.CultureInfo.InvariantCulture), useFade, durationMs).ConfigureAwait(false);
        RunOnUiThread(() => _onStatus(ok
            ? $"{Name}: vMix restaurado pro Input {previousInput} (o que estava no ar antes deste VT)."
            : $"{Name}: falha ao comandar o vMix ao terminar: {error}."));
    }

    /// <summary>Lê um valor de <see cref="OutputRoute.Configuration"/>, nunca lança se a chave não existir (dicionário "formato livre", ver comentário de classe de <see cref="OutputRoute"/>).</summary>
    private static string GetRouteConfigValue(OutputRoute route, string key) =>
        route.Configuration.TryGetValue(key, out var value) ? value : string.Empty;

    /// <summary>
    /// Porta configurada na aba vMix, com fallback pra 8088 (porta padrão da API HTTP do vMix — ver
    /// <see cref="VMixClient"/>) quando o campo está vazio. Decks configurados ANTES desta sprint
    /// podem ter "8099" salvo (o rótulo antigo do campo sugeria a porta da TCP API, nunca usada de
    /// verdade até agora) — não sobrescrevemos o valor salvo automaticamente, só avisamos no LEIA-ME
    /// da versão pro usuário conferir/corrigir esse campo pra 8088 em cada Deck que usa vMix.
    /// </summary>
    private static string ResolveVMixPort(OutputRoute route)
    {
        var configured = GetRouteConfigValue(route, "Port");
        return string.IsNullOrWhiteSpace(configured) ? "8088" : configured.Trim();
    }

    public string LoadedFileName
    {
        get => _loadedFileName;
        private set
        {
            if (SetProperty(ref _loadedFileName, value))
            {
                OnPropertyChanged(nameof(HasVideo));
                ((RelayCommand)PlayCommand).RaiseCanExecuteChanged();
                ((RelayCommand)PreviewCommand).RaiseCanExecuteChanged();
                ((RelayCommand)ClearCommand).RaiseCanExecuteChanged();
                // Correção pós-entrega #12 (2026-11-24): Loop/Next ganharam CanExecute tied a
                // HasVideo (ver construtor) — precisam ser avisados junto dos outros quando o Deck
                // carrega/esvazia, senão o botão fica com cor cheia (ou apagada) desatualizada até
                // o próximo RaiseCanExecuteChanged de qualquer outro comando.
                ((RelayCommand)ToggleLoopCommand).RaiseCanExecuteChanged();
                ((RelayCommand)NextCommand).RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>
    /// Caminho completo do arquivo atualmente carregado (nulo se o Deck estiver vazio). Ajustes de
    /// Deck (2026-08-09): exposto publicamente pro MainViewModel ler no espelhamento Deck 1 → Deck 2
    /// (ao dar Play no Deck 1, o MainViewModel le este valor e carrega o mesmo arquivo no Deck 2,
    /// sem tocar).
    /// </summary>
    public string? LoadedFilePath => _loadedFilePath;

    public bool HasVideo => !string.IsNullOrWhiteSpace(LoadedFileName) && LoadedFileName != "Vazio";

    public DeckPlaybackState State
    {
        get => _state;
        private set
        {
            if (SetProperty(ref _state, value))
            {
                // Correção pós-entrega (v1.0.131, 2026-12-22): ver comentário completo de
                // _suppressIdleBackgroundArtUntilPlaying — a supressão persiste através de qualquer
                // ResetToCue espúrio (inclusive um Stopped nativo tardio disparado pela própria troca
                // de Media do Engine.PlaybackEngine.Load) até a transição REAL pra Playing acontecer,
                // que é justamente aqui. A partir deste ponto, qualquer novo Cue/Stopped/Finished (um
                // Stop de verdade, o fim do vídeo) volta a mostrar a arte de fundo normalmente.
                //
                // Correção pós-entrega (v1.0.132, 2026-12-22): faltava cobrir o caso em que o Play
                // de verdade NUNCA chega a acontecer porque o playback falha assincronamente antes
                // disso (ver OnEngineError) — a flag ficava presa em true pra sempre (nenhum Cue/
                // Stopped/Finished reativa a arte de fundo enquanto ela está ligada, e um Error nunca
                // vira Playing). Agora Error também desarma a flag, igual Playing — um erro encerra
                // em definitivo a espera por aquele Play que não vai vir.
                if (value == DeckPlaybackState.Playing || value == DeckPlaybackState.Error)
                {
                    _suppressIdleBackgroundArtUntilPlaying = false;
                }

                OnPropertyChanged(nameof(IsPlaying));
                OnPropertyChanged(nameof(IsPaused));
                OnPropertyChanged(nameof(IsError));
                OnPropertyChanged(nameof(StatusLabel));
                OnPropertyChanged(nameof(StatusColorHex));
                OnPropertyChanged(nameof(ShowStatusOverlay));
                RaiseOutputDependentPropertiesChanged();
                UpdateBackgroundArtIdleSender();
                ((RelayCommand)PlayCommand).RaiseCanExecuteChanged();
                ((RelayCommand)PauseCommand).RaiseCanExecuteChanged();
                ((RelayCommand)StopCommand).RaiseCanExecuteChanged();
                ((RelayCommand)PreviewCommand).RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsPlaying => State == DeckPlaybackState.Playing;

    public bool IsPaused => State == DeckPlaybackState.Paused;

    /// <summary>
    /// Regra definitiva da cor de borda do Deck (arquitetura visual §8, fechada em 2026-08-07):
    /// vermelho de ON AIR é reservado pro que está de fato saindo pra algum destino. vMix/Resolume
    /// ainda não têm integração real (essa vem nas próximas sprints do roadmap, itens 4 e 5) —
    /// usa-se o sinal que já existe e é honesto — os checkboxes "Envia para" — em vez de inventar
    /// um "conectado" falso. Quando a integração real existir, este mesmo sinal evolui de
    /// "marcado" pra "realmente conectado", sem mudar a regra de cor em si.
    /// </summary>
    public bool IsOnAir => State == DeckPlaybackState.Playing && (SendToVMix || SendToResolume);

    /// <summary>Tocando, mas sem nenhuma saída marcada — reproduzindo só localmente (borda azul).</summary>
    public bool IsLocalOnly => State == DeckPlaybackState.Playing && !SendToVMix && !SendToResolume;

    public bool IsError => State == DeckPlaybackState.Error;

    /// <summary>Esconde o selo de status (CUE/PAUSADO/etc.) sobre o vídeo assim que ele começa a tocar — o vídeo real ocupa o espaço.</summary>
    public bool ShowStatusOverlay => State != DeckPlaybackState.Playing;

    /// <summary>Rotulo do selo de status, no vocabulario da v7 ("Estados do Deck").</summary>
    public string StatusLabel => State switch
    {
        DeckPlaybackState.Cue => "CUE",
        DeckPlaybackState.Loading => "CARREGANDO",
        DeckPlaybackState.Ready => "PRONTO",
        DeckPlaybackState.Playing => "EM EXECUÇÃO",
        DeckPlaybackState.Paused => "PAUSADO",
        DeckPlaybackState.Seeking => "SEEKING",
        DeckPlaybackState.Buffering => "BUFFERING",
        DeckPlaybackState.Stopped => "PARADO",
        DeckPlaybackState.Finished => "FINISHED",
        DeckPlaybackState.Error => "ERRO",
        DeckPlaybackState.Offline => "OFFLINE",
        _ => "PRONTO"
    };

    /// <summary>
    /// Cor do texto de status dentro da área de preview — reaproveita o HexColorToBrushConverter já
    /// existente. Nota conhecida (mesmo padrão desde a Sprint 6): estes hex são duplicados dos
    /// valores de Resources/Theme.xaml, porque StatusColorHex é consumido via converter de string,
    /// não de DynamicResource — igual à exceção já documentada do GridLength de coluna na
    /// MainWindow. Mantidos manualmente em sincronia com Brush.Red/Amber/Blue/Green/TextFaint.
    /// Erro usa o mesmo vermelho de Playing aqui (o texto precisa ser legível sobre o fundo escuro
    /// da preview) — a distinção visual entre ON AIR e Erro é feita na borda do card (Brush.ErrorDark),
    /// não neste rótulo.
    /// </summary>
    public string StatusColorHex => State switch
    {
        DeckPlaybackState.Playing => "#FFD84545",
        DeckPlaybackState.Paused => "#FFE3B341",
        DeckPlaybackState.Seeking or DeckPlaybackState.Buffering or DeckPlaybackState.Loading => "#FF2D7DFF",
        DeckPlaybackState.Error => "#FFD84545",
        DeckPlaybackState.Offline => "#FF5C5C5C",
        DeckPlaybackState.Finished => "#FF2DBE60",
        _ => "#FF2DBE60"
    };

    public string CurrentTime
    {
        get => _currentTime;
        private set => SetProperty(ref _currentTime, value);
    }

    public string RemainingTime
    {
        get => _remainingTime;
        private set => SetProperty(ref _remainingTime, value);
    }

    public double Progress
    {
        get => _progress;
        private set => SetProperty(ref _progress, value);
    }

    /// <summary>
    /// Sprint Deck-Seek-Bar (2026-09-12): duracao TOTAL do arquivo carregado, formatada "mm:ss" —
    /// "--:--" enquanto desconhecida (mesmo padrao ja usado por <see cref="CurrentTime"/>/
    /// <see cref="RemainingTime"/>). Usuario pediu explicitamente pra "mostrar tambem o timeframe"
    /// junto com a barra de avanco nova — antes desta sprint so existia tempo decorrido e tempo
    /// restante, nunca a duracao total do arquivo.
    /// </summary>
    public string DurationDisplay
    {
        get => _durationDisplay;
        private set => SetProperty(ref _durationDisplay, value);
    }

    /// <summary>Realce visual "solte aqui" durante um arraste do Explorer sobre este Deck.</summary>
    public bool IsDragOver
    {
        get => _isDragOver;
        set => SetProperty(ref _isDragOver, value);
    }

    /// <summary>
    /// MediaPlayer real do LibVLCSharp, exposto so pra hospedar o render de video na tela (o
    /// VideoView do LibVLCSharp.WPF, em MainWindow.xaml, se liga nele via binding).
    /// </summary>
    public MediaPlayer VideoPlayer => _engine.MediaPlayer;

    public ICommand PlayCommand { get; }

    public ICommand PauseCommand { get; }

    public ICommand StopCommand { get; }

    /// <summary>Esvazia o Deck de vez (ajustes de Deck, 2026-08-09) — ver <see cref="Clear"/>.</summary>
    public ICommand ClearCommand { get; }

    public ICommand ToggleLoopCommand { get; }

    public ICommand NextCommand { get; }

    public ICommand PreviewCommand { get; }

    public ICommand SetAutoModeCommand { get; }

    public ICommand SetManualModeCommand { get; }

    /// <summary>
    /// Associa um novo arquivo ao Deck. Sempre aceita, mesmo se o Deck estiver tocando (a regra
    /// de bloquear drop em Deck tocando fica para uma sprint futura — ver arquitetura §11).
    /// Carregar um arquivo novo sempre volta o Deck pra Cue. <paramref name="filePath"/> precisa
    /// ser o caminho completo — e o que o Engine usa pra abrir o arquivo de verdade.
    /// </summary>
    public void Load(string filePath)
    {
        ResetToCue();
        _isPreviewOnly = false;

        if (string.IsNullOrWhiteSpace(filePath))
        {
            _loadedFilePath = null;
            LoadedFileName = "Vazio";
            return;
        }

        // Fix v1.0.61 (2026-11-12): _engine.Load agora pode RECUSAR o arquivo (arquivo corrompido —
        // ver comentario completo de Engine.PlaybackEngine.TryValidateMediaIsPlayable). Se recusado,
        // este Deck NUNCA deve aparentar ter algo carregado (LoadedFileName/HasVideo precisam voltar
        // a "vazio") — senao o operador veria o nome do arquivo na tela e o botao Play habilitado
        // pra um arquivo que na verdade nunca entrou nos players. OnEngineError (ja disparado
        // SINCRONAMENTE dentro de _engine.Load, antes dele retornar) ja colocou o Deck em
        // DeckPlaybackState.Error e mostrou o aviso — aqui so garante que HasVideo volte a false.
        var loaded = _engine.Load(filePath);
        if (!loaded)
        {
            _loadedFilePath = null;
            LoadedFileName = "Vazio";
            return;
        }

        _loadedFilePath = filePath;
        LoadedFileName = DescribeLoadedSource(filePath);

        // Sprint NDI-Frame-Rate-Real (2026-09-16): repassa o frame rate REAL detectado pelo Engine
        // (ComputeLetterboxSize, mesmo parse ja usado pra resolucao/orientacao) pro NdiSender deste
        // Deck — antes desta sprint, TODO Load mandava pro NDI o metadado fixo 30000/1000 (30,000fps
        // exatos), errado pra qualquer arquivo que nao fosse exatamente isso (a maioria do conteudo
        // de transmissao real e 29,97/59,94fps). Sem efeito se este Deck nao tiver NdiSender (NDI
        // indisponivel nesta maquina, ver construtor).
        var (frameRateNum, frameRateDen) = _engine.VideoFrameRate;
        _ndiSender?.SetFrameRate(frameRateNum, frameRateDen);

        // Correção pós-entrega #17 (2026-11-24): "na hora que carrega o deck, ele precisava aparecer
        // já o tempo. Ele só está aparecendo no tempo depois que dá o play" — até aqui,
        // RemainingTime/DurationDisplay só eram preenchidos dentro de OnEnginePositionChanged, que só
        // dispara de verdade com o player tocando (ResetToCue, chamado no início deste método, já
        // tinha deixado os dois em "--:--"/_duration null). _engine.LastLoadedDuration agora entrega a
        // duração já conhecida no próprio instante do Load — ver comentário completo dessa
        // propriedade em PlaybackEngine.cs (reaproveita um parse que ConfigureFrameFormat já fazia,
        // nenhuma chamada nativa nova). UpdatePositionDisplay com posição zero reproduz exatamente o
        // mesmo cálculo/formatação usado depois por OnEnginePositionChanged (RemainingTime = duração
        // inteira, Progress = 0) — sem duplicar lógica. Falha honesta se o parse não souber a duração
        // (arquivo raro/corrompido-mas-ainda-tocável, ou timeout do parse): fica em "--:--", mesmo
        // estado de antes desta correção, nunca um valor inventado.
        _duration = _engine.LastLoadedDuration;
        if (_duration is { } loadedDuration && loadedDuration > TimeSpan.Zero)
        {
            UpdatePositionDisplay(TimeSpan.Zero, loadedDuration);
        }
    }

    /// <summary>
    /// Sprint NDI/URL-Lauda (2026-12-18): nome exibido em <see cref="LoadedFileName"/> — pra uma URL
    /// de vídeo direta (<c>Core.PlaylistLauda.VideoUrl</c>), <see cref="Path.GetFileName"/> cortaria
    /// no último "/" e misturaria qualquer query string na exibição (ex.: "video.mp4?token=abc") —
    /// mostra a URL inteira em vez disso, pra o operador conferir exatamente o que foi carregado.
    /// Mesmo critério de detecção usado por <see cref="Engine.PlaybackEngine.Load"/> (URI absoluta
    /// http/https) — qualquer caminho local continua mostrando só o nome do arquivo, sem regressão.
    /// </summary>
    private static string DescribeLoadedSource(string source) =>
        Uri.TryCreate(source, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            ? source
            : Path.GetFileName(source);

    /// <summary>
    /// Sprint Áudio-Dispositivo-Deck (2026-08-11): direciona o áudio local/preview deste Deck (o
    /// vídeo tocando na tela) pro dispositivo de áudio do Windows escolhido em Configurações — mesma
    /// ideia já usada pela Cartucheira (<see cref="AudioBankViewModel.SetOutputDevice"/>), aqui só
    /// repassando pro Engine (<see cref="Engine.PlaybackEngine.SetAudioOutputDevice"/>, que também
    /// documenta a limitação honesta de reverter pro padrão do sistema). Nunca afeta o áudio que já
    /// vai pro NDI — caminho totalmente separado.
    ///
    /// Sprint Livewire-4 (2026-09-14): <paramref name="deviceId"/> agora também aceita o valor
    /// prefixado <c>"livewire:{Id}"</c> de uma Saída Livewire nativa (ver comentário de classe) — esse
    /// caso NUNCA chega no LibVLC (<see cref="Engine.PlaybackEngine.SetAudioOutputDevice"/> não sabe
    /// interpretar o prefixo, e mandar pra lá arriscaria um comportamento não documentado da libvlc
    /// com um id de dispositivo inexistente); em vez disso só abre/atualiza
    /// <see cref="_livewireSender"/> via <see cref="UpdateLivewireSender"/>. Trocar de uma Saída
    /// Livewire DE VOLTA pra um dispositivo Windows (ou "Padrão do sistema") tem a mesma limitação
    /// honesta já documentada acima — só some de verdade reiniciando o programa, já que o pedido
    /// Windows anterior (se houver) nunca chegou a ser desfeito no LibVLC.
    /// </summary>
    public void SetAudioOutputDevice(string? deviceId)
    {
        var isLivewire = deviceId is not null && deviceId.StartsWith(Engine.AudioEngine.ExternalOutputPrefix, StringComparison.Ordinal);

        UpdateLivewireSender(isLivewire ? deviceId : null);

        // Sprint Áudio-Livewire-Duplo (2026-09-15): quando a saída escolhida é uma Saída Livewire
        // nativa, o monitor local (alto-falantes/placa da própria máquina) precisa ficar MUDO — sem
        // isto, o operador ouve a MESMA reprodução duas vezes ao mesmo tempo: uma vez pelos
        // alto-falantes locais (o LibVLC nunca fica sabendo que devia ficar quieto, já que um id de
        // Saída Livewire nunca chega até ele, ver bloco abaixo) e outra pela mesa/console via
        // Livewire — o áudio de verdade, que deveria ser o único caminho. Ver
        // Engine.PlaybackEngine.SetLocalAudioMuted pro diagnóstico completo. Voltar pra um
        // dispositivo Windows normal (isLivewire = false) desliga o mudo de novo.
        //
        // Sprint Áudio-Livewire-Duplo-Fix (2026-09-15): SÓ chama o Engine quando o mudo REALMENTE
        // precisa mudar (ver comentário de _localAudioMuted) — evita empurrar
        // MediaPlayer.Mute a cada Play/Preview, mesmo quando o valor já é o mesmo de antes.
        SetLocalAudioMutedIfChanged(isLivewire);

        if (!isLivewire)
        {
            _engine.SetAudioOutputDevice(deviceId);
        }
    }

    /// <summary>
    /// Sprint Áudio-Livewire-Duplo-Fix (2026-09-15): ver comentário de <see cref="_localAudioMuted"/>
    /// pro diagnóstico completo — só repassa pro Engine quando o valor pedido é diferente do último
    /// que este ViewModel já mandou, pra nunca chamar <c>MediaPlayer.Mute</c> redundantemente durante
    /// a janela de inicialização do "aout" do LibVLC (suspeita da causa do engasgo reportado no
    /// Preview logo após a correção do mudo).
    /// </summary>
    private void SetLocalAudioMutedIfChanged(bool muted)
    {
        if (_localAudioMuted == muted)
        {
            return;
        }

        _localAudioMuted = muted;
        _engine.SetLocalAudioMuted(muted);
    }

    /// <summary>
    /// Sprint Livewire-4 (2026-09-14): cria/recria/desliga o <see cref="LivewireSender"/> deste Deck
    /// conforme o dispositivo configurado agora — mesmo padrão (e mesma lógica) já usado por
    /// <see cref="AudioBankViewModel.UpdateLivewireSender"/> pra Vinhetas/Trilhas. Só abre/fecha o
    /// socket; quem decide QUANDO mandar cada bloco é sempre <see cref="ForwardAudioToLivewire"/>,
    /// chamado de dentro de <see cref="OnEngineAudioFrameReady"/>.
    /// </summary>
    private void UpdateLivewireSender(string? livewireDeviceId)
    {
        if (livewireDeviceId is null)
        {
            DisposeLivewireSender();
            return;
        }

        var outputId = livewireDeviceId.Substring(Engine.AudioEngine.ExternalOutputPrefix.Length);
        var output = _resolveLivewireOutput(outputId);

        if (output is null)
        {
            // Saída referenciada não existe mais (apagada em Configurações depois de já selecionada
            // aqui) — fica honestamente sem transmitir nada em vez de adivinhar um canal.
            DisposeLivewireSender();
            _onStatus($"{Name}: a Saída Livewire selecionada não existe mais — nada será transmitido até escolher outra em Configurações.");
            return;
        }

        var networkInterfaceIp = _getLivewireNetworkInterfaceIp();

        if (_livewireSender is not null
            && _livewireOutputId == outputId
            && _livewireSender.Channel == output.Channel
            && _livewireNetworkInterfaceIp == networkInterfaceIp)
        {
            // Nada mudou desde o último Start — não vale a pena derrubar e reabrir o socket à toa
            // (ex.: Configurações salva de novo sem nenhuma edição real neste Deck).
            return;
        }

        DisposeLivewireSender();

        var sender = new LivewireSender(output.Channel);
        if (!sender.Start(networkInterfaceIp))
        {
            _onStatus($"{Name}: não foi possível iniciar a Saída Livewire \"{output.Name}\" (canal {output.Channel}): {sender.LastError}.");
            sender.Dispose();
            return;
        }

        _livewireSender = sender;
        _livewireOutputId = outputId;
        _livewireNetworkInterfaceIp = networkInterfaceIp;
    }

    private void DisposeLivewireSender()
    {
        _livewireSender?.Dispose();
        _livewireSender = null;
        _livewireOutputId = null;
        _livewireNetworkInterfaceIp = null;
    }

    private void Play()
    {
        if (!HasVideo)
        {
            return;
        }

        _isPreviewOnly = false;
        _audioNdiDiagnosticShown = false;
        _engine.Play();

        // Sprint Áudio-Dispositivo-Fix (2026-09-13): chamar SetAudioOutputDevice DEPOIS de Play()
        // (nao antes, como era ate a v1.0.13) foi o primeiro passo — mas o usuario confirmou que
        // resolvia so no PRIMEIRO Play da sessao; um Play seguinte (depois de um Stop) continuava
        // caindo na placa padrao do Windows. Causa real: o LibVLC destroi/recria seu objeto interno
        // de saida de audio ("aout") tambem no Stop, entao a mera ordem das chamadas aqui nunca foi
        // garantia nenhuma, so timing favoravel no primeiro ciclo. Corrigido de forma robusta DENTRO
        // de <see cref="Engine.PlaybackEngine.SetAudioOutputDevice"/> (Sprint Áudio-Dispositivo-Fix-2,
        // mesmo dia): o Engine guarda o pedido e reaplica sozinho a cada vez que a reproducao REALMENTE
        // comeca (evento <c>MediaPlayer.Playing</c>), nao importa quantos Stop/Play acontecerem. A
        // chamada aqui continua reafirmando a placa PRINCIPAL a cada Play — mesma razao de sempre
        // (Sprint Preview-Isolado, 2026-08-15): garantir que um Play real nunca "herda" a placa
        // configurada pro Preview — so que agora a garantia de que ela realmente "pega" vem do Engine,
        // nao da ordem desta chamada.
        //
        // Sprint Livewire-4 (2026-09-14): passou a chamar SetAudioOutputDevice (o wrapper deste
        // ViewModel, de baixo) em vez de _engine.SetAudioOutputDevice direto — precisa passar pelo
        // wrapper pra tambem reabrir/confirmar o LivewireSender a cada novo Play, quando
        // DomainDeck.AudioDeviceId apontar pra uma Saida Livewire nativa (ver UpdateLivewireSender,
        // que ja e barato/idempotente se nada mudou desde o Play anterior).
        SetAudioOutputDevice(DomainDeck.AudioDeviceId);

        _onPlay(this);
    }

    /// <summary>
    /// Sprint Preview-Isolado (2026-08-15), revisada na Sprint Áudio-Unificado (2026-09-15): conferir
    /// um arquivo carregado sem alimentar o NDI — toca SO no player de tela
    /// (<see cref="Engine.PlaybackEngine.PlayPreviewOnly"/>) e NUNCA chama <see cref="_onPlay"/> —
    /// logo nunca pausa a Cartucheira nem espelha pro Deck 2 (isso mora dentro do callback onPlay do
    /// MainViewModel). <see cref="_isPreviewOnly"/> registra que esta sessao foi assim, pra
    /// <see cref="Stop"/>/<see cref="Clear"/>/<see cref="OnEngineMediaEnded"/> saberem que devem
    /// notificar <see cref="_onPreviewEnd"/> (nao <see cref="_onStop"/>/<see cref="_onMediaEnded"/>)
    /// quando ela acabar.
    ///
    /// Sprint Áudio-Unificado (2026-09-15): o campo separado <c>PreviewAudioDeviceId</c> foi REMOVIDO
    /// (ver comentario completo em <see cref="Core.Deck.AudioDeviceId"/>) — Preview agora usa a MESMA
    /// placa configurada pro Play, atraves do MESMO wrapper <see cref="SetAudioOutputDevice"/> que o
    /// Play usa (antes chamava <c>_engine.SetAudioOutputDevice</c> direto, ignorando o wrapper de
    /// proposito). Duas consequencias diretas da decisao do usuario: (1) se a placa unica configurada
    /// for uma Saida Livewire nativa, o Preview agora sai por ela tambem — deixa de ser 100% isolado
    /// do ar nesse caso especifico; (2) some a classe inteira de bugs de "toca nas duas placas ao
    /// mesmo tempo" que motivou o revert de emergencia da v1.0.33 — Play e Preview nunca mais pedem
    /// dispositivos DIFERENTES ao Engine, entao a tarefa de reforco assincrona
    /// (Engine.PlaybackEngine.ReapplyAudioOutputDeviceAsync) nunca mais reaplica um id de dispositivo
    /// "velho" de uma sessao anterior por cima da sessao atual (ela desiste sozinha quando o id pedido
    /// muda — ver o guard <c>_pendingAudioDeviceId != deviceId</c> la dentro). <see cref="_onPreview"/>
    /// (novo) avisa o MainViewModel que um Preview comecou, so pra mandar o aviso UDP dedicado pra
    /// mesa/console externa (nunca pausa Cartucheira, nunca espelha Deck 2, nunca alimenta NDI).
    /// </summary>
    private void Preview()
    {
        if (!HasVideo)
        {
            return;
        }

        _isPreviewOnly = true;
        _audioNdiDiagnosticShown = false;
        _engine.PlayPreviewOnly();

        // Sprint Áudio-Unificado (2026-09-15): passa pelo MESMO wrapper que Play() usa — decide mudo/
        // Livewire/dispositivo Windows a partir da MESMA placa unica configurada (DomainDeck.AudioDeviceId),
        // em vez de chamar _engine.SetAudioOutputDevice direto com uma placa separada de Preview.
        SetAudioOutputDevice(DomainDeck.AudioDeviceId);

        _onStatus($"{Name}: preview de \"{LoadedFileName}\" (local — sem NDI).");
        _onPreview(this);
    }

    private void Pause()
    {
        // Correção pós-entrega (v1.0.134, 2026-12-22): ver comentário completo de
        // _awaitingGenuinePauseConfirmation — marca que o próximo evento nativo Paused é de verdade
        // (veio de um clique real no botão de Pause), não um eco espúrio do Pause() interno de Stop().
        _awaitingGenuinePauseConfirmation = true;
        _engine.Pause();
        _onPause(this);
    }

    private void Stop()
    {
        var wasPreviewOnly = _isPreviewOnly;
        _isPreviewOnly = false;

        _engine.Stop();

        if (wasPreviewOnly)
        {
            // Sprint Preview-Isolado (2026-08-15): uma sessao que nunca foi "ao vivo" (Preview) nao
            // pode terminar mandando avisos de "ao vivo terminou" — ver _onStop em OnDeckStop
            // (MainViewModel), que retoma a Cartucheira e manda o aviso UDP de Fim pra mesa. Sprint
            // Áudio-Unificado (2026-09-15): _onPreviewEnd (novo) manda so o aviso UDP dedicado de
            // "Preview terminou" — nunca retoma Cartucheira, nunca e o mesmo aviso do Play/Fim.
            _onStatus($"{Name}: preview parado.");
            _onPreviewEnd(this);
        }
        else
        {
            _onStop(this);
        }
    }

    /// <summary>
    /// Esvazia o Deck de vez (ajustes de Deck, 2026-08-09) — diferente de <see cref="Stop"/> (que
    /// mantem a midia carregada, so volta a posicao pro inicio), Clear descarrega a midia do Engine
    /// tambem (ver <see cref="Engine.PlaybackEngine.Clear"/>) e volta o Deck ao estado vazio, igual
    /// a como ele comeca antes de qualquer Load.
    ///
    /// Sprint Deck-pausa-Cartucheira (2026-08-11): tambem chama <see cref="_onStop"/> — limpar o
    /// Deck tambem significa "com certeza nao esta mais tocando", entao precisa devolver a
    /// Cartucheira que este Deck estivesse segurando pausada, senao ela ficaria presa pausada pra
    /// sempre (Clear nunca dispara MediaEnded nem Stop do proprio Engine).
    ///
    /// Sprint Preview-Isolado (2026-08-15): mesma ressalva de <see cref="Stop"/> — se a sessao atual
    /// era so um Preview (<see cref="_isPreviewOnly"/>), nunca chegou a pausar a Cartucheira nem
    /// mandar aviso UDP nenhum, entao Clear tambem nao deve chamar <see cref="_onStop"/> nesse caso.
    /// </summary>
    private void Clear()
    {
        var wasPreviewOnly = _isPreviewOnly;

        _engine.Clear();
        _loadedFilePath = null;
        LoadedFileName = "Vazio";
        ResetToCue();
        _isPreviewOnly = false;

        if (!wasPreviewOnly)
        {
            _onStop(this);
        }
        else
        {
            // Sprint Áudio-Unificado (2026-09-15): Clear no meio de um Preview tambem conta como
            // "Preview terminou" pra mesa/console externa — mesma ressalva de Stop acima.
            _onPreviewEnd(this);
        }

        _onStatus($"{Name}: limpo.");
    }

    private void ToggleLoop()
    {
        LoopEnabled = !LoopEnabled;
        _engine.LoopEnabled = LoopEnabled;
    }

    private void SetAutoMode(bool autoMode)
    {
        if (IsAutoMode == autoMode)
        {
            return;
        }

        IsAutoMode = autoMode;
        _onStatus(autoMode
            ? $"{Name} em modo Auto — quando o Modo Automático da Playlist também estiver ligado, a próxima Lauda carrega sozinha neste Deck ao terminar a atual (sem apertar Play sozinho)."
            : $"{Name} em modo Manual.");
    }

    /// <summary>Volta o Deck pro estado Cue e reseta os indicadores de tempo/progresso — usado por Load e pelo evento Stopped do Engine.</summary>
    private void ResetToCue()
    {
        State = DeckPlaybackState.Cue;
        Progress = 0;
        CurrentTime = "00:00";
        RemainingTime = "--:--";

        // Sprint Deck-Seek-Bar (2026-09-12): sem isso, um Deck que ja tocou e voltou pro Cue
        // manteria a duracao do arquivo anterior guardada, permitindo um SeekToProgress "fantasma"
        // (calculando uma posicao dentro de uma duracao que nao é mais a do que esta carregado agora
        // — na pratica so importa entre um Stop e o proximo PositionChanged real, mas honesto reset
        // por completo em vez de deixar estado obsoleto por ai).
        _duration = null;
        DurationDisplay = "--:--";
    }

    /// <summary>Notifica IsOnAir/IsLocalOnly sempre que State, SendToVMix ou SendToResolume mudam — são todos derivados dos três.</summary>
    private void RaiseOutputDependentPropertiesChanged()
    {
        OnPropertyChanged(nameof(IsOnAir));
        OnPropertyChanged(nameof(IsLocalOnly));
    }

    /// <summary>
    /// Acha o OutputRoute de um tipo dentro de DomainDeck.OutputRoutes. O construtor sempre cria
    /// vMix e Resolume (unicos dois tipos consultados hoje — ver SendToVMix/SendToResolume), entao
    /// isto nunca deveria lançar em uso normal; InvalidOperationException aqui seria sinal de bug
    /// de inicializacao, nao de estado esperado do dominio.
    /// </summary>
    private OutputRoute GetOutputRoute(OutputRouteType type) =>
        DomainDeck.OutputRoutes.FirstOrDefault(r => r.OutputType == type)
            ?? throw new InvalidOperationException($"DomainDeck de {Name} nao tem OutputRoute do tipo {type}.");

    /// <summary>
    /// Handlers de evento do Engine disparam numa thread interna do LibVLC — todo acesso a
    /// propriedades observaveis (que os bindings do WPF leem na UI thread) precisa ser marshalado
    /// de volta pra UI thread primeiro.
    /// </summary>
    private static void RunOnUiThread(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            dispatcher.BeginInvoke(action);
        }
    }

    private void OnEngineStateChanged(object? sender, Engine.EngineStateChangedEventArgs e)
    {
        // Correção pós-entrega (v1.0.133, 2026-12-22): ver comentário completo de
        // _externalFeedActive/BeginExternalFeed — enquanto uma fonte NDI está ativa neste Deck, o
        // _engine/_mediaPlayer de ARQUIVO (o mesmo usado antes, no caso comum de trocar de um vídeo de
        // arquivo direto pra um cartucho NDI no mesmo canal) não foi de fato "desligado" de verdade —
        // _engine.Stop() é deliberadamente síncrono (Pause+rewind, nunca Stop nativo, por causa do
        // histórico de crashes já documentado alhures), então eventos nativos assíncronos AINDA
        // pendentes dele (Stopped, Paused, um Error de fim de arquivo, etc.) podem chegar DEPOIS do
        // feed NDI já estar tocando, sequestrando State pra um valor incorreto e brigando com os
        // quadros NDI ao vivo que continuam chegando por FeedExternalVideoFrame (cada um escrito
        // direto nas Telas/NDI-out, sem olhar pra State) — produzindo exatamente o "fica piscando ou
        // conflitando com a imagem de fundo" relatado pelo usuário. Ignorar QUALQUER evento nativo
        // deste tipo enquanto o feed externo estiver ativo é a contraparte que faltava: Begin/
        // EndExternalFeed já isolam o lado de SAÍDA (nunca chamam _engine.Play()/Stop() de verdade),
        // mas a assinatura destes eventos nunca foi suspensa — ela ficava ouvindo o tempo todo.
        if (_externalFeedActive)
        {
            return;
        }

        switch (e.State)
        {
            case Engine.EnginePlaybackState.Playing:
                RunOnUiThread(() => State = DeckPlaybackState.Playing);
                break;
            case Engine.EnginePlaybackState.Paused:
                // Correção pós-entrega (v1.0.134, 2026-12-22): ver comentário completo de
                // _awaitingGenuinePauseConfirmation — um Paused nativo só é honrado se vier de um
                // Pause() de verdade (botão de Pause clicado); qualquer outro é o eco espúrio do
                // Pause() interno de Engine.PlaybackEngine.Stop() e é ignorado por completo.
                if (_awaitingGenuinePauseConfirmation)
                {
                    _awaitingGenuinePauseConfirmation = false;
                    RunOnUiThread(() => State = DeckPlaybackState.Paused);
                }
                break;
            case Engine.EnginePlaybackState.Stopped:
                RunOnUiThread(ResetToCue);
                break;
            case Engine.EnginePlaybackState.Ended:
                // Tratado por OnEngineMediaEnded quando nao ha loop — aqui so cobre o caso de loop
                // ativo, onde o Engine ja reinicia sozinho e volta a disparar Playing em seguida.
                break;
        }
    }

    private void OnEnginePositionChanged(object? sender, Engine.EnginePositionChangedEventArgs e)
    {
        // Correção pós-entrega (v1.0.133, 2026-12-22): mesmo motivo do guard em
        // OnEngineStateChanged — ver comentário completo lá. Sem isto, uma posição/duração tardia do
        // arquivo anterior sobrescreveria os rótulos "AO VIVO" (ver BeginExternalFeed) com um tempo
        // real que não tem nada a ver com a fonte NDI atual.
        if (_externalFeedActive)
        {
            return;
        }

        RunOnUiThread(() =>
        {
            _duration = e.Duration;

            if (_isSeekDragging)
            {
                // Sprint Deck-Seek-Bar-Fix (2026-09-15): ignora a posição real enquanto o operador
                // estiver arrastando a barra — ver comentário de _isSeekDragging. _duration acima
                // continua atualizado normalmente (não muda com o arraste, e SeekToProgress precisa
                // dele pra converter percentual em tempo assim que o arraste terminar).
                return;
            }

            UpdatePositionDisplay(e.Position, e.Duration);
        });
    }

    /// <summary>
    /// Sprint Deck-Seek-Bar-Fix (2026-09-15): chamado pelo code-behind quando o operador PRESSIONA o
    /// botão do mouse sobre a barra de execução — começa a congelar as atualizações reais de posição
    /// (ver <see cref="_isSeekDragging"/>) até <see cref="EndSeekDrag"/>.
    /// </summary>
    public void BeginSeekDrag() => _isSeekDragging = true;

    /// <summary>
    /// Encerra o congelamento iniciado por <see cref="BeginSeekDrag"/>. Chamado pelo code-behind
    /// tanto no caminho normal (depois de <see cref="SeekToProgress"/> já ter aplicado o novo ponto
    /// de forma otimista) quanto como rede de segurança se o arraste for interrompido de forma
    /// anormal (ex.: a janela perde o foco no meio do arraste, <c>LostMouseCapture</c>) — nesse
    /// segundo caso nenhum Seek é aplicado, a barra só volta a refletir a posição real de reprodução,
    /// nunca fica presa congelada pra sempre.
    /// </summary>
    public void EndSeekDrag() => _isSeekDragging = false;

    /// <summary>
    /// Sprint Deck-Seek-Bar (2026-09-12): logica de formatacao/calculo compartilhada entre
    /// <see cref="OnEnginePositionChanged"/> (posicao real, reportada pelo Engine) e
    /// <see cref="SeekToProgress"/> (posicao OTIMISTA, calculada localmente logo apos um Seek — ver
    /// comentario la sobre por que nao esperar o proximo evento do Engine). Sempre chamada na UI
    /// thread (responsabilidade de quem chama).
    /// </summary>
    private void UpdatePositionDisplay(TimeSpan position, TimeSpan? duration)
    {
        CurrentTime = position.ToString(@"mm\:ss");

        if (duration is { } d && d > TimeSpan.Zero)
        {
            var remaining = d - position;
            RemainingTime = (remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero).ToString(@"mm\:ss");
            DurationDisplay = d.ToString(@"mm\:ss");
            Progress = Math.Clamp(position.TotalMilliseconds / d.TotalMilliseconds * 100, 0, 100);
        }
        else
        {
            RemainingTime = "--:--";
            DurationDisplay = "--:--";
        }
    }

    /// <summary>
    /// Sprint Deck-Seek-Bar (2026-09-12): avanca/retrocede a reproducao pra um ponto do arquivo,
    /// dado como PERCENTUAL (0-100) — o controle deslizante novo na Presentation (MainWindow.xaml,
    /// code-behind em MainWindow.xaml.cs) le sua propria posicao apos o usuario clicar/arrastar e
    /// chama este metodo direto (mesmo padrao ja usado por IsDragOver/Load: code-behind chamando a
    /// ViewModel do Deck certo, resolvido via DataContext). Sem efeito honesto se nao houver video
    /// carregado ou a duracao ainda for desconhecida (mesma guarda ja usada por
    /// <see cref="Engine.PlaybackEngine.Seek"/>, reforcada aqui pra nao tentar calcular uma posicao
    /// sem duracao valida pra converter percentual em tempo).
    ///
    /// Atualiza <see cref="Progress"/>/<see cref="CurrentTime"/>/<see cref="RemainingTime"/> de forma
    /// OTIMISTA, na hora, em vez de esperar o proximo <see cref="Engine.PlaybackEngine.PositionChanged"/>
    /// (que so chega no proximo tick do LibVLC, alguns quadros depois) — sem isso, a barra ficaria
    /// visualmente "voltando" pro ponto antigo por um instante ate o Engine confirmar o novo, um
    /// piscar perceptivel que a prioridade #1 do projeto (Latencia, inclusive percebida na UI) pede
    /// pra evitar.
    /// </summary>
    public void SeekToProgress(double percent)
    {
        if (!HasVideo || _duration is not { } duration || duration <= TimeSpan.Zero)
        {
            return;
        }

        var clampedPercent = Math.Clamp(percent, 0, 100);
        var target = TimeSpan.FromMilliseconds(duration.TotalMilliseconds * clampedPercent / 100);

        _engine.Seek(target);
        UpdatePositionDisplay(target, duration);
    }

    private void OnEngineMediaEnded(object? sender, EventArgs e)
    {
        // Correção pós-entrega (v1.0.133, 2026-12-22): mesmo motivo do guard em
        // OnEngineStateChanged — ver comentário completo lá e de _externalFeedActive. Um "fim de
        // arquivo" tardio do _mediaPlayer de arquivo anterior, chegando depois de uma fonte NDI já
        // estar tocando neste Deck, não pode disparar Finished nem os callbacks de fim (_onMediaEnded/
        // _onPreviewEnd) — nada daquilo é real nesse momento.
        if (_externalFeedActive)
        {
            return;
        }

        RunOnUiThread(() =>
        {
            State = DeckPlaybackState.Finished;

            // Sprint Preview-Isolado (2026-08-15): mesma ressalva de Stop/Clear — um Preview que
            // termina sozinho (fim natural do arquivo, sem loop) tambem nao pode retomar a
            // Cartucheira nem mandar aviso UDP de Fim, ja que nunca "entrou no ar" pra comecar.
            var wasPreviewOnly = _isPreviewOnly;
            _isPreviewOnly = false;

            if (wasPreviewOnly)
            {
                // Sprint Áudio-Unificado (2026-09-15): fim natural de um Preview tambem manda o aviso
                // UDP dedicado (_onPreviewEnd) — mesma ressalva de Stop/Clear acima.
                _onStatus($"{Name}: preview terminou.");
                _onPreviewEnd(this);
            }
            else
            {
                _onMediaEnded(this);
            }
        });
    }

    private void OnEngineError(object? sender, string message)
    {
        // Correção pós-entrega (v1.0.133, 2026-12-22): mesmo motivo do guard em
        // OnEngineStateChanged — ver comentário completo lá e de _externalFeedActive. Um erro
        // assíncrono tardio do _mediaPlayer de arquivo anterior, chegando depois de uma fonte NDI já
        // estar tocando neste Deck, não pode marcar este Deck como Error nem avisar o operador de um
        // erro que não é real nesse momento (era do conteúdo anterior, já encerrado).
        if (_externalFeedActive)
        {
            return;
        }

        RunOnUiThread(() =>
        {
            State = DeckPlaybackState.Error;
            _onError(this, message);
        });
    }

    /// <summary>
    /// Sprint NDI-Receptor (2026-12-20): ponto de entrada ADITIVO pro <see cref="VideoBankViewModel"/>
    /// dono ligar este Deck numa fonte NDI ao vivo (recebida por um <c>Ndi.NdiReceiver</c> que o
    /// próprio bank possui — <see cref="DeckViewModel"/> não sabe nada sobre NDI-recepção, só recebe
    /// os quadros já prontos via <see cref="FeedExternalVideoFrame"/>). Deliberadamente NÃO chama
    /// <see cref="_engine"/>.Play() nem o callback <c>_onPlay</c> — não existe nenhum arquivo/mídia
    /// real carregado no LibVLC pra tocar; só queremos que o Deck PAREÇA e SE COMPORTE como se
    /// estivesse tocando (pro operador, pro vMix/Resolume, pro NDI-out e pras Telas, que são todos
    /// downstream de <see cref="State"/>/<see cref="ForwardFrameToScreens"/>, nunca de "quem" está
    /// alimentando os quadros).
    ///
    /// Correção pós-entrega (v1.0.130, 2026-12-21): ATÉ a v1.0.129, <see cref="State"/> virava Playing
    /// bem aqui, na hora — ANTES de qualquer quadro de verdade ter chegado da fonte NDI (a conexão por
    /// nome pode levar de alguns quadros a alguns segundos, mesmo com o aquecimento da v1.0.129). Isso
    /// desligava a arte de fundo imediatamente (ver <see cref="UpdateBackgroundArtIdleSender"/>), mas
    /// como nenhum conteúdo novo ainda existia pra ocupar o lugar dela, a saída ficava sem NENHUM
    /// produtor escrevendo nela durante toda a janela de conexão — o operador via o último quadro
    /// "congelado" de antes (nem a arte de fundo, nem o NDI nem nada novo), exatamente o "não abre, fica
    /// mostrando a frame de algo exibido anteriormente" relatado. Agora <see cref="State"/> só vira
    /// Playing quando o PRIMEIRO quadro de verdade chegar (ver <see cref="_externalFeedAwaitingFirstFrame"/>/
    /// <see cref="FeedExternalVideoFrame"/>) — até lá, o Deck fica no estado em que já estava (Cue, vindo
    /// do Stop() que sempre precede isto em <see cref="VideoBankViewModel.PlayPad"/>), então a arte de
    /// fundo (se configurada) continua cobrindo a saída normalmente durante toda a conexão, exatamente
    /// como <see cref="Load"/>+Play já faz pra um vídeo de arquivo.
    /// </summary>
    public void BeginExternalFeed(string sourceLabel)
    {
        _loadedFilePath = null;
        LoadedFileName = string.IsNullOrWhiteSpace(sourceLabel) ? "Fonte NDI" : sourceLabel;

        // Sprint NDI-Receptor (2026-12-20): sem isto, CurrentTime/RemainingTime/Progress ficariam
        // CONGELADOS no último valor de verdade que este MESMO canal reportou (o _engine nunca dispara
        // PositionChanged pra uma fonte NDI — nada foi carregado nele) — por exemplo, o canal mostraria
        // "02:15"/45% de um vídeo de arquivo tocado antes, agora completamente desatualizado e
        // enganoso. "AO VIVO" é honesto: não existe duração/posição nenhuma pra uma fonte ao vivo.
        _duration = null;
        Progress = 0;
        CurrentTime = "AO VIVO";
        RemainingTime = "AO VIVO";
        DurationDisplay = "AO VIVO";

        // Correção pós-entrega (v1.0.130, 2026-12-21): ver comentário completo acima — NÃO marca
        // Playing aqui mais. _externalFeedAwaitingFirstFrame é quem decide isso agora, no primeiro
        // quadro de verdade (FeedExternalVideoFrame).
        _externalFeedActive = true;
        _externalFeedAwaitingFirstFrame = true;
    }

    /// <summary>
    /// Contraparte de <see cref="BeginExternalFeed"/> — chamado pelo <see cref="VideoBankViewModel"/>
    /// dono ao parar/trocar a fonte NDI (ou ao descartar o <c>NdiReceiver</c>). Deliberadamente NÃO
    /// chama <see cref="_engine"/>.Stop()/Clear() (nunca houve nada carregado ali) nem <c>_onStop</c>
    /// — quem decide se a Cartucheira volta a tocar é o <see cref="VideoBankViewModel"/> dono, exatamente
    /// como já faz hoje pro Stop de um vídeo de arquivo normal.
    /// </summary>
    public void EndExternalFeed()
    {
        _loadedFilePath = null;
        LoadedFileName = "Vazio";

        // Correção pós-entrega (v1.0.130, 2026-12-21): desarma os dois antes do ResetToCue abaixo —
        // garante que nenhum quadro atrasado da thread de captura (chegando bem no instante de um
        // Stop/troca de cartucho) consiga reviver este Deck pra Playing depois do feed já ter sido
        // oficialmente encerrado.
        _externalFeedActive = false;
        _externalFeedAwaitingFirstFrame = false;

        ResetToCue();
        ReleaseExternalFeedUyvyBuffer();
    }

    /// <summary>
    /// Sprint NDI-Receptor (2026-12-20) — recebe um quadro já capturado por um <c>Ndi.NdiReceiver</c>
    /// externo (dono: <see cref="VideoBankViewModel"/>) e o repassa pro NDI-out/Telas deste Deck —
    /// assim vMix/Resolume/Telas continuam consumindo a saída deste Deck sem saber ou se importar que
    /// a origem agora é uma fonte NDI recebida em vez de um arquivo tocado pelo LibVLC. Chamado na
    /// mesma thread de captura do <c>NdiReceiver</c> (nunca a UI thread), mesma convenção de
    /// <see cref="OnEngineFrameReady"/>.
    ///
    /// Correção pós-entrega (v1.0.128, 2026-12-21): <paramref name="data"/> agora chega em BGRA32/
    /// BGRX32 (tightly packed ou com padding, ver <paramref name="strideBytes"/>), NUNCA mais UYVY —
    /// ver comentário completo de <see cref="Ndi.NdiInterop.NDIlib_recv_color_format_e"/> sobre o
    /// motivo da troca (um quadro com canal alfa SEMPRE vinha em BGRA mesmo pedindo UYVY_BGRA, e a
    /// versão anterior descartava esses quadros silenciosamente — causa real do "mostra, não mostra,
    /// trava" relatado pelo usuário). Primeiro passo aqui é SEMPRE "destridar" (remover qualquer
    /// padding de linha) pra um buffer gerenciado tightly packed (<see cref="_externalFeedBgraScratch"/>,
    /// reaproveitado, cresce sob demanda) — usado em seguida tanto pro reenvio NDI quanto pras Telas.
    ///
    /// Correção pós-entrega (v1.0.130, 2026-12-21): ver comentário completo de
    /// <see cref="_externalFeedAwaitingFirstFrame"/>/<see cref="BeginExternalFeed"/> — o PRIMEIRO
    /// quadro recebido depois de um <see cref="BeginExternalFeed"/> agora é quem decide que o Deck
    /// está realmente "tocando" (<see cref="State"/> = Playing), nunca mais a chamada de
    /// <see cref="BeginExternalFeed"/> sozinha. Chamado aqui, não lá, porque é só aqui que sabemos de
    /// verdade que a fonte NDI já está entregando conteúdo.
    /// </summary>
    public void FeedExternalVideoFrame(IntPtr data, int width, int height, int strideBytes)
    {
        if (width <= 0 || height <= 0)
        {
            return;
        }

        if (_externalFeedActive && _externalFeedAwaitingFirstFrame)
        {
            _externalFeedAwaitingFirstFrame = false;
            RunOnUiThread(() => State = DeckPlaybackState.Playing);
        }

        var tightStrideBytes = width * 4;
        var byteCount = height * tightStrideBytes;

        if (_externalFeedBgraScratch is null || _externalFeedBgraScratch.Length < byteCount)
        {
            _externalFeedBgraScratch = new byte[byteCount];
        }

        if (strideBytes == tightStrideBytes)
        {
            Marshal.Copy(data, _externalFeedBgraScratch, 0, byteCount);
        }
        else
        {
            // Quadro com padding de linha (stride > width * 4) — copia linha a linha, nunca o bloco
            // inteiro de uma vez (um Marshal.Copy único assumiria tightStrideBytes == strideBytes).
            for (var row = 0; row < height; row++)
            {
                var srcRowPtr = IntPtr.Add(data, row * strideBytes);
                Marshal.Copy(srcRowPtr, _externalFeedBgraScratch, row * tightStrideBytes, tightStrideBytes);
            }
        }

        SendExternalBgra32ToNdiOut(_externalFeedBgraScratch, width, height);
        ForwardExternalBgra32ToScreens(_externalFeedBgraScratch, width, height);
    }

    /// <summary>
    /// Correção pós-entrega (v1.0.128, 2026-12-21): reenvia um quadro BGRA32 já "destridado" (ver
    /// <see cref="FeedExternalVideoFrame"/>) de uma fonte NDI RECEBIDA pro NDI-out deste Deck —
    /// <see cref="_ndiSender"/> só fala UYVY (<see cref="Ndi.NdiSender.SendFrame"/> declara o FourCC
    /// fixo), então converte primeiro (<see cref="UyvyBgraConverter.ConvertFromBgra32(byte[],int,int,byte[])"/>,
    /// pro buffer gerenciado reaproveitado <see cref="_externalFeedUyvyScratch"/>) antes de copiar pro
    /// slot NATIVO da vez em <see cref="_externalFeedUyvyBuffers"/> (ping-pong, ver comentário
    /// completo do campo) e chamar <see cref="Ndi.NdiSender.SendFrame"/> (variante ASSÍNCRONA, igual
    /// ao resto do projeto) — SEM sincronizar no caminho quente, igual a <see cref="OnEngineFrameReady"/>.
    /// </summary>
    private void SendExternalBgra32ToNdiOut(byte[] bgra, int width, int height)
    {
        if (_ndiSender is null)
        {
            return;
        }

        var evenWidth = width - (width % 2);
        if (evenWidth <= 0)
        {
            return;
        }

        var uyvyStrideBytes = evenWidth * 2;
        var uyvyByteCount = height * uyvyStrideBytes;

        if (_externalFeedUyvyScratch is null || _externalFeedUyvyScratch.Length < uyvyByteCount)
        {
            _externalFeedUyvyScratch = new byte[uyvyByteCount];
        }

        UyvyBgraConverter.ConvertFromBgra32(bgra, width, height, _externalFeedUyvyScratch);

        lock (_externalFeedGate)
        {
            if (_disposed)
            {
                return;
            }

            var index = _externalFeedUyvyBufferIndex;

            if (_externalFeedUyvyBuffers[index] == IntPtr.Zero || _externalFeedUyvyBufferCapacitiesBytes[index] < uyvyByteCount)
            {
                // Redimensionar só acontece ao trocar pra uma fonte NDI de resolução diferente — não
                // no caminho quente (mesmo quadro-a-quadro de uma fonte já conectada nunca muda de
                // tamanho). Diferente do caminho quente abaixo, aqui PRECISA sincronizar antes de
                // liberar este slot especificamente — ele pode ainda estar em voo de um envio
                // assíncrono anterior (o próprio ping-pong só garante folga de "dois quadros", não
                // older que isso) — mesma disciplina de <see cref="_backgroundArtBuffer"/>.
                _ndiSender.SyncPendingVideoFrame();

                if (_externalFeedUyvyBuffers[index] != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(_externalFeedUyvyBuffers[index]);
                }

                _externalFeedUyvyBuffers[index] = Marshal.AllocHGlobal(uyvyByteCount);
                _externalFeedUyvyBufferCapacitiesBytes[index] = uyvyByteCount;
            }

            Marshal.Copy(_externalFeedUyvyScratch, 0, _externalFeedUyvyBuffers[index], uyvyByteCount);
            _ndiSender.SendFrame(_externalFeedUyvyBuffers[index], evenWidth, height, uyvyStrideBytes);

            _externalFeedUyvyBufferIndex = 1 - index;
        }
    }

    /// <summary>
    /// Correção pós-entrega (v1.0.128, 2026-12-21): mesma checagem/descarte de quadro
    /// (<see cref="_screenFrameInFlight"/>) de <see cref="ForwardFrameToScreens"/>, mas pra um quadro
    /// BGRA32 que já chega pronto (fonte NDI recebida, ver <see cref="FeedExternalVideoFrame"/>) —
    /// nunca precisa da conversão UYVY→BGRA32 (só <see cref="DispatchBgra32FrameToScreens"/>).
    /// </summary>
    private void ForwardExternalBgra32ToScreens(byte[] bgra, int width, int height)
    {
        if (!DomainDeck.SendToScreens || _screenOutputWindows.Count == 0 || _screenFrameInFlight)
        {
            return;
        }

        _screenFrameInFlight = true;

        try
        {
            DispatchBgra32FrameToScreens(bgra, width, height);
        }
        catch (Exception)
        {
            _screenFrameInFlight = false;
        }
    }

    /// <summary>
    /// Correção pós-entrega (v1.0.128, 2026-12-21): libera os dois slots de
    /// <see cref="_externalFeedUyvyBuffers"/> (sincronizando UMA vez antes, cobre qualquer que dos
    /// dois ainda esteja em voo) — chamado por <see cref="EndExternalFeed"/> (fonte NDI parada/
    /// trocada) e por <see cref="Dispose"/>. Sem efeito se nada foi alocado ainda (este Deck nunca
    /// recebeu nenhum quadro de uma fonte NDI nesta sessão).
    /// </summary>
    private void ReleaseExternalFeedUyvyBuffer()
    {
        lock (_externalFeedGate)
        {
            if (_externalFeedUyvyBuffers[0] == IntPtr.Zero && _externalFeedUyvyBuffers[1] == IntPtr.Zero)
            {
                return;
            }

            _ndiSender?.SyncPendingVideoFrame();

            for (var i = 0; i < _externalFeedUyvyBuffers.Length; i++)
            {
                if (_externalFeedUyvyBuffers[i] != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(_externalFeedUyvyBuffers[i]);
                    _externalFeedUyvyBuffers[i] = IntPtr.Zero;
                    _externalFeedUyvyBufferCapacitiesBytes[i] = 0;
                }
            }

            _externalFeedUyvyBufferIndex = 0;
        }
    }

    /// <summary>
    /// Repassa o quadro direto pro NdiSender, na MESMA thread do LibVLC que o disparou (SEM
    /// RunOnUiThread) — decisao deliberada: NdiSender.SendFrame nunca toca em estado ligado a
    /// binding do WPF, e marshalar pra UI thread aqui so acrescentaria latencia sem necessidade,
    /// contra a prioridade #1 do projeto.
    ///
    /// Sprint NDI-video-async (2026-09-11): NdiSender.SendFrame agora usa a variante ASSINCRONA da
    /// NDI SDK (NDIlib_send_send_video_async_v2) — ela retorna antes de terminar de processar/enviar
    /// o quadro, entao NAO copia o buffer de forma sincrona como a variante antiga fazia. A
    /// seguranca aqui vem do Engine, nao mais desta chamada: <see cref="Engine.PlaybackEngine"/>
    /// alterna entre dois buffers a cada quadro (ver <see cref="Engine.EngineFrameReadyEventArgs"/>),
    /// entao o buffer que acabou de ser repassado pro NdiSender so volta a ser escrito pelo LibVLC
    /// dois quadros depois — folga suficiente pro envio assincrono terminar (e, mesmo que nao tenha
    /// terminado, a propria NDI SDK sincroniza sozinha na chamada seguinte).
    /// </summary>
    private void OnEngineFrameReady(object? sender, Engine.EngineFrameReadyEventArgs e)
    {
        // Correção pós-entrega (v1.0.133, 2026-12-22): mesmo motivo do guard em
        // OnEngineStateChanged — ver comentário completo lá. Um quadro tardio do _mediaPlayer de
        // arquivo anterior (já "parado" só por Pause+rewind, nunca Stop nativo de verdade — ver
        // Engine.PlaybackEngine.Stop) podia continuar chegando por mais um instante depois de uma
        // fonte NDI já estar tocando neste Deck, escrevendo por cima dos quadros NDI ao vivo direto no
        // NDI-out/Telas — exatamente o "abre o último frame exibido de outra fonte" relatado ao parar
        // a fonte NDI (o último quadro teimoso era literalmente do vídeo de arquivo anterior, não da
        // fonte NDI nem da arte de fundo). Ignorado por completo enquanto o feed externo estiver ativo.
        if (_externalFeedActive)
        {
            return;
        }

        // Correção pós-entrega (v1.0.136, 2026-12-23): até aqui, NENHUM lugar deste método olhava pra
        // State antes de escrever o quadro recebido direto na saída (NDI-out/Telas) — só o guard de
        // _externalFeedActive acima, específico de NDI. A v1.0.134 corrigiu o PNG piscando ao parar
        // supondo que a causa fosse só o evento nativo Paused espúrio (eco do Pause() interno de
        // Engine.PlaybackEngine.Stop) sequestrando State — mas o usuário testou e o piscar continuou.
        // Causa raiz real, mais profunda: Stop() também faz Time = 0 (rebobina) no _mediaPlayer/
        // _framePlayer enquanto pausado — e um SEEK (mesmo pra um player pausado) é um gatilho
        // documentado do próprio LibVLC/VLC pra re-renderizar e emitir UM NOVO QUADRO na posição de
        // destino (comportamento normal de qualquer player de vídeo, usado por exemplo pra mostrar a
        // miniatura certa ao arrastar uma barra de progresso pausada). Esse quadro chega aqui como um
        // OnEngineFrameReady comum — não tem relação nenhuma com o evento Paused da v1.0.134 — e, sem
        // nenhum guard de State, era escrito direto por cima da arte de fundo que o Stop() síncrono
        // várias linhas atrás tinha acabado de ligar — exatamente o "pisca a imagem padrão e volta pro
        // png do cartucho" relatado, mesmo com o fix da v1.0.134 em vigor.
        //
        // Correção: nenhum quadro de vídeo é repassado pra saída enquanto o Deck estiver num dos
        // estados ociosos de IsBackgroundArtIdleState (Cue/Stopped/Finished/Error) — só Playing e
        // Paused legitimamente têm um quadro de vídeo de verdade pra mostrar (Paused inclusive
        // PRECISA continuar recebendo o quadro de um Seek enquanto pausado, senão a barra de progresso
        // arrastada com o vídeo parado nunca atualizaria a imagem). Risco aceito e desprezível: se o
        // primeiríssimo quadro de um Play novo chegar um instante antes do evento nativo Playing (que é
        // quem muda State), esse quadro específico seria descartado — no pior caso, a arte de fundo
        // continua visível por mais um quadro (alguns milissegundos), não um comportamento novo
        // perceptível.
        if (IsBackgroundArtIdleState(State))
        {
            return;
        }

        _ndiSender?.SendFrame(e.Data, e.Width, e.Height, e.StrideBytes);
        ForwardFrameToScreens(e);
    }

    /// <summary>
    /// Sprint Telas-Saida-Direta (2026-11-10): espelha o MESMO quadro UYVY que acabou de ir pro NDI
    /// direto nas telas abertas deste Deck (<see cref="_screenOutputWindows"/>), se
    /// <see cref="Core.Deck.SendToScreens"/> estiver ligado e houver pelo menos uma. Chamado na
    /// MESMA thread de callback do Engine que <see cref="OnEngineFrameReady"/> (nunca a UI thread,
    /// mesmo motivo de latência documentado ali) — a conversão UYVY→BGRA32
    /// (<see cref="UyvyBgraConverter"/>) acontece AQUI, nesta thread, pra deixar o trabalho que de
    /// fato precisa da UI thread (o <c>WritePixels</c> do <see cref="WriteableBitmap"/>, que tem
    /// afinidade de thread) o mais leve possível. <see cref="_screenFrameInFlight"/> garante que, se
    /// a UI thread estiver lenta/ocupada, o próximo quadro simplesmente é descartado em vez de
    /// empilhar despachos sem limite (mesmo "nunca deixar fila crescer" já preocupação documentada
    /// deste projeto).
    /// </summary>
    private void ForwardFrameToScreens(Engine.EngineFrameReadyEventArgs e)
    {
        if (!DomainDeck.SendToScreens || _screenOutputWindows.Count == 0 || _screenFrameInFlight)
        {
            return;
        }

        _screenFrameInFlight = true;

        try
        {
            var width = e.Width;
            var height = e.Height;
            var stride = e.StrideBytes;
            var byteCount = height * stride;

            if (_screenOutputUyvyBuffer is null || _screenOutputUyvyBuffer.Length < byteCount)
            {
                _screenOutputUyvyBuffer = new byte[byteCount];
            }

            Marshal.Copy(e.Data, _screenOutputUyvyBuffer, 0, byteCount);

            // Correção pós-entrega (v1.0.127, 2026-12-21): _screenOutputBgraBuffer volta a ser
            // SEMPRE do tamanho fixo do canvas (ver comentário do campo) — nunca mais redimensionado
            // pro tamanho nativo do quadro recebido (era o que a v1.0.126 fazia, e isso quebrou a
            // arte de fundo, que compartilha este mesmo campo). Caminho rápido (width/height já
            // batem com o canvas — SEMPRE verdade pra vídeo de arquivo, que o Engine já normaliza pro
            // tamanho padrão): converte direto neste buffer fixo, sem nenhuma cópia/redimensionamento
            // extra, mesmo comportamento de antes da v1.0.126 pra este caso.
            const int canvasWidth = BackgroundArtRenderer.FrameWidth;
            const int canvasHeight = BackgroundArtRenderer.FrameHeight;
            var fixedByteCount = canvasWidth * canvasHeight * 4;
            if (_screenOutputBgraBuffer is null || _screenOutputBgraBuffer.Length != fixedByteCount)
            {
                _screenOutputBgraBuffer = new byte[fixedByteCount];
            }

            if (width == canvasWidth && height == canvasHeight)
            {
                UyvyBgraConverter.ConvertToBgra32(_screenOutputUyvyBuffer, width, height, stride, _screenOutputBgraBuffer);
                DispatchBgra32FrameToScreens(_screenOutputBgraBuffer, canvasWidth, canvasHeight);
            }
            else
            {
                // Só acontece com um vídeo de arquivo de resolução não-padrão (nunca deveria, o
                // Engine normaliza pro canvas — mantido só por segurança). Converte primeiro no
                // tamanho NATIVO do quadro (_screenOutputBgraNativeBuffer, redimensionado sob demanda
                // — nunca compartilhado com _screenOutputBgraBuffer) e deixa DispatchBgra32FrameToScreens
                // reamostrar pro canvas fixo.
                var nativeByteCount = width * height * 4;
                if (_screenOutputBgraNativeBuffer is null || _screenOutputBgraNativeBuffer.Length < nativeByteCount)
                {
                    _screenOutputBgraNativeBuffer = new byte[nativeByteCount];
                }

                UyvyBgraConverter.ConvertToBgra32(_screenOutputUyvyBuffer, width, height, stride, _screenOutputBgraNativeBuffer);
                DispatchBgra32FrameToScreens(_screenOutputBgraNativeBuffer, width, height);
            }
        }
        catch (Exception)
        {
            // Falha honesta — qualquer problema aqui (buffer inesperado, etc.) nunca pode derrubar
            // o caminho principal do NDI, que já rodou acima com sucesso.
            _screenFrameInFlight = false;
        }
    }

    /// <summary>
    /// Correção pós-entrega (v1.0.128, 2026-12-21): recebe um quadro BGRA32 já pronto (tightly
    /// packed, passo de linha <c>width * 4</c>) — de QUALQUER origem (UYVY já convertido por
    /// <see cref="ForwardFrameToScreens"/>, ou uma fonte NDI RECEBIDA que já chega em BGRA32/BGRX32,
    /// ver <see cref="FeedExternalVideoFrame"/>) — garante que <see cref="_screenOutputBgraBuffer"/>
    /// esteja no tamanho FIXO do canvas (copiando direto se <paramref name="sourceBgra"/> já for ESSE
    /// mesmo buffer — caminho rápido, vídeo de arquivo — ou reamostrando via
    /// <see cref="ResizeBgra32Bilinear"/> se as dimensões não baterem — fonte NDI de resolução
    /// diferente) e despacha a escrita no <see cref="WriteableBitmap"/> compartilhado pra UI thread,
    /// com o mesmo descarte de quadro (<see cref="_screenFrameInFlight"/>) de sempre. Chamador já deve
    /// ter confirmado <see cref="Core.Deck.SendToScreens"/>/<see cref="_screenOutputWindows"/> e
    /// marcado <see cref="_screenFrameInFlight"/> = true antes de chamar isto.
    /// </summary>
    private void DispatchBgra32FrameToScreens(byte[] sourceBgra, int sourceWidth, int sourceHeight)
    {
        const int canvasWidth = BackgroundArtRenderer.FrameWidth;
        const int canvasHeight = BackgroundArtRenderer.FrameHeight;
        var fixedByteCount = canvasWidth * canvasHeight * 4;

        if (_screenOutputBgraBuffer is null || _screenOutputBgraBuffer.Length != fixedByteCount)
        {
            _screenOutputBgraBuffer = new byte[fixedByteCount];
        }

        if (!ReferenceEquals(sourceBgra, _screenOutputBgraBuffer))
        {
            if (sourceWidth == canvasWidth && sourceHeight == canvasHeight)
            {
                Buffer.BlockCopy(sourceBgra, 0, _screenOutputBgraBuffer, 0, fixedByteCount);
            }
            else
            {
                // Elimina o sintoma "pisca com a imagem/vídeo anterior" (pixels antigos que ficavam
                // visíveis nas bordas não cobertas por um quadro menor que o canvas) — o canvas
                // INTEIRO é sempre reescrito por completo, nunca só um retângulo do tamanho nativo.
                // Correção pós-entrega (v1.0.131, 2026-12-22): ver comentário completo de
                // ResizeBgra32Bilinear — trocado de vizinho mais próximo pra bilinear, pedido explícito
                // do usuário ("o NDI... ta numa qualidade bem ruim de imagem qd vai para as telas").
                ResizeBgra32Bilinear(sourceBgra, sourceWidth, sourceHeight, _screenOutputBgraBuffer, canvasWidth, canvasHeight);
            }
        }

        var bgra = _screenOutputBgraBuffer;
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            try
            {
                // Sempre escreve com as dimensões FIXAS do canvas (nunca as do quadro de origem) —
                // bgra já está sempre no tamanho fixo (ver acima), então isto sempre reescreve o
                // bitmap inteiro.
                WriteScreenOutputBitmap(bgra, canvasWidth, canvasHeight);
            }
            catch (Exception)
            {
                // Mantido por segurança (histórico de crashes em código de vídeo deste projeto),
                // mesmo que agora bgra/width/height sempre batam exatamente com o WriteableBitmap.
            }
            finally
            {
                _screenFrameInFlight = false;
            }
        });
    }

    /// <summary>Escreve um buffer BGRA32 já convertido no <see cref="_screenOutputBitmap"/> compartilhado — SEMPRE na UI thread (afinidade de thread do <see cref="WriteableBitmap"/>).</summary>
    private void WriteScreenOutputBitmap(byte[] bgra, int width, int height)
    {
        if (_screenOutputBitmap is null)
        {
            return;
        }

        _screenOutputBitmap.WritePixels(new Int32Rect(0, 0, width, height), bgra, width * 4, 0);
    }

    /// <summary>
    /// Correção pós-entrega (v1.0.127, 2026-12-21; trocado de vizinho mais próximo pra bilinear na
    /// v1.0.131, 2026-12-22): reamostra <paramref name="src"/> (BGRA32, <paramref name="srcWidth"/> x
    /// <paramref name="srcHeight"/>, passo de linha fixo <c>srcWidth * 4</c>) pra <paramref name="dest"/>
    /// (BGRA32, <paramref name="destWidth"/> x <paramref name="destHeight"/>, mesmo passo de linha fixo
    /// sem padding) — usado por <see cref="DispatchBgra32FrameToScreens"/> quando uma origem (quase
    /// sempre uma fonte NDI recebida) tem resolução NATIVA diferente do canvas fixo deste projeto
    /// (<see cref="BackgroundArtRenderer.FrameWidth"/> x <see cref="BackgroundArtRenderer.FrameHeight"/>).
    ///
    /// Até a v1.0.130, usava vizinho mais próximo — decisão original deliberada por ser o jeito mais
    /// simples e barato de garantir que o canvas INTEIRO fosse sempre completamente reescrito a cada
    /// quadro (o objetivo na v1.0.127 era eliminar pixels antigos de um quadro anterior de tamanho
    /// diferente, não qualidade visual). Usuário testou de verdade e reportou, em 2026-12-22: "o NDI...
    /// ta numa qualidade bem ruim de imagem qd vai para as telas" — causa raiz: vizinho mais próximo
    /// simplesmente REPETE o pixel de origem mais perto pra cada pixel de destino, sem nenhuma
    /// suavização, produzindo um resultado visivelmente em blocos/serrilhado sempre que a fonte NDI
    /// (comum ter resolução diferente de 1920x1080, o canvas fixo deste projeto) precisasse ser
    /// redimensionada — justamente o caminho usado por TODA fonte NDI recebida mostrada nas Telas com
    /// resolução diferente do canvas (o NDI-out/vMix nunca passa por aqui — reenvia sempre a resolução
    /// NATIVA do quadro recebido, sem redimensionar nada, ver <see cref="FeedExternalVideoFrame"/>; só
    /// as Telas, que exigem um <see cref="WriteableBitmap"/> de tamanho fixo, precisam reamostrar).
    ///
    /// Corrigido trocando pra interpolação BILINEAR: cada pixel de destino agora é uma média ponderada
    /// dos QUATRO pixels de origem mais próximos (não só uma cópia do mais próximo), suavizando a
    /// transição entre eles — resultado padrão da indústria pra redimensionar vídeo/imagem em tempo
    /// real, bom equilíbrio entre qualidade visual e custo computacional (ao contrário de
    /// bicúbica/Lanczos, mais caras e sem ganho perceptível pra este caso de uso). As coordenadas de X
    /// são pré-calculadas uma única vez (<paramref name="destWidth"/> entradas, reaproveitadas por
    /// TODAS as linhas) em vez de recalculadas a cada pixel — único cuidado de performance adicionado,
    /// já que isto roda por quadro na thread de captura do NDI. Mantém a MESMA garantia da v1.0.127:
    /// <paramref name="dest"/> é sempre completamente escrito, mesmo quando <paramref name="src"/> é
    /// menor que <paramref name="dest"/> em alguma dimensão — elimina pixels antigos nas bordas.
    /// </summary>
    private static void ResizeBgra32Bilinear(byte[] src, int srcWidth, int srcHeight, byte[] dest, int destWidth, int destHeight)
    {
        var srcStrideBytes = srcWidth * 4;
        var destStrideBytes = destWidth * 4;

        // Pré-calculado uma única vez por eixo X (nunca por pixel) — o eixo X não depende de destY,
        // então os mesmos três valores por coluna de destino servem pra TODAS as linhas.
        var srcX0 = new int[destWidth];
        var srcX1 = new int[destWidth];
        var fracX = new float[destWidth];

        for (var destX = 0; destX < destWidth; destX++)
        {
            var srcXf = ((destX + 0.5f) * srcWidth / destWidth) - 0.5f;
            if (srcXf < 0f)
            {
                srcXf = 0f;
            }

            var x0 = (int)srcXf;
            if (x0 > srcWidth - 1)
            {
                x0 = srcWidth - 1;
            }

            var x1 = x0 + 1;
            if (x1 > srcWidth - 1)
            {
                x1 = srcWidth - 1;
            }

            srcX0[destX] = x0;
            srcX1[destX] = x1;
            fracX[destX] = srcXf - x0;
        }

        for (var destY = 0; destY < destHeight; destY++)
        {
            var srcYf = ((destY + 0.5f) * srcHeight / destHeight) - 0.5f;
            if (srcYf < 0f)
            {
                srcYf = 0f;
            }

            var y0 = (int)srcYf;
            if (y0 > srcHeight - 1)
            {
                y0 = srcHeight - 1;
            }

            var y1 = y0 + 1;
            if (y1 > srcHeight - 1)
            {
                y1 = srcHeight - 1;
            }

            var fracY = srcYf - y0;

            var srcRowOffset0 = y0 * srcStrideBytes;
            var srcRowOffset1 = y1 * srcStrideBytes;
            var destRowOffset = destY * destStrideBytes;

            for (var destX = 0; destX < destWidth; destX++)
            {
                var x0 = srcX0[destX];
                var x1 = srcX1[destX];
                var fx = fracX[destX];

                var offset00 = srcRowOffset0 + (x0 * 4);
                var offset10 = srcRowOffset0 + (x1 * 4);
                var offset01 = srcRowOffset1 + (x0 * 4);
                var offset11 = srcRowOffset1 + (x1 * 4);
                var destOffset = destRowOffset + (destX * 4);

                for (var channel = 0; channel < 4; channel++)
                {
                    var top = src[offset00 + channel] + ((src[offset10 + channel] - src[offset00 + channel]) * fx);
                    var bottom = src[offset01 + channel] + ((src[offset11 + channel] - src[offset01 + channel]) * fx);
                    var value = top + ((bottom - top) * fracY);

                    dest[destOffset + channel] = (byte)(value + 0.5f);
                }
            }
        }
    }

    /// <summary>
    /// Correção pós-entrega (v1.0.132, 2026-12-22): <see cref="DeckPlaybackState.Error"/> passou a
    /// contar como estado "ocioso" pra arte de fundo. Antes, um erro assíncrono de playback (arquivo
    /// corrompido, falha de decodificação no meio do vídeo) deixava o Deck parado no meio do nada —
    /// sem vídeo tocando, mas também sem a arte de fundo entrar — porque <see cref="Error"/> ficava de
    /// fora desta lista. Resultado: o último quadro de vídeo antes do erro (ou, em casos mais graves,
    /// um quadro corrompido/congelado) ficava preso pra sempre nas Telas e na saída NDI, já que nada
    /// nunca mandava a arte de fundo pra substituí-lo. Incluir <see cref="DeckPlaybackState.Error"/>
    /// aqui faz o Deck se comportar, pra fins de saída, exatamente como um Stop/Fim normal quando o
    /// playback falha — a arte de fundo volta a aparecer.
    /// </summary>
    private static bool IsBackgroundArtIdleState(DeckPlaybackState state) =>
        state is DeckPlaybackState.Cue or DeckPlaybackState.Stopped or DeckPlaybackState.Finished or DeckPlaybackState.Error;

    /// <summary>
    /// Sprint Arte-de-Fundo (2026-11-10): decide se a saída NDI deste Deck deve estar mandando a
    /// arte de fundo ativa agora — chamado sempre que <see cref="State"/> muda (ver setter acima) e
    /// por <see cref="RefreshBackgroundArt"/> (Configurações → Salvar, e na inicialização do
    /// programa — ver <c>MainViewModel</c>). Liga só quando TODAS forem verdadeiras: existe pelo
    /// menos UM destino pra mandar a arte (saída NDI disponível, <see cref="_ndiSender"/> não nulo,
    /// OU pelo menos uma tela aberta — <see cref="Core.Deck.SendToScreens"/> ligado e
    /// <see cref="_screenOutputWindows"/> não vazia), <see cref="Core.Deck.UseBackgroundArt"/> deste
    /// Deck, e o Deck estiver numa das três situações de <see cref="IsBackgroundArtIdleState"/>
    /// (Cue/Stopped/Finished). Deliberadamente NÃO inclui Paused — um Deck pausado continua
    /// mostrando o último quadro real do próprio VT (congelado), não a arte de espera, mesmo
    /// comportamento visual de sempre nesse estado.
    ///
    /// Sprint Telas-Saida-Direta (2026-11-10): a condição de destino deixou de exigir só
    /// <see cref="_ndiSender"/> não nulo — antes desta sprint, uma máquina sem NDI instalado também
    /// ficava sem conseguir mostrar a arte de fundo nas Telas (mesmo bug de acoplamento indevido já
    /// corrigido pro áudio na Sprint Livewire-4, ver comentário do construtor), o que quebraria
    /// justamente o cenário que motivou esta sprint (usuário migrando do Resolume pras Telas). Se
    /// NENHUM dos dois destinos existir, nem vale a pena decodificar a imagem — mesma economia de
    /// CPU de antes.
    ///
    /// Qualquer combinação que não bata (toggle desligado, nenhuma arte ativa resolvendo/carregando,
    /// nenhum destino disponível, ou tocando/pausado/erro/etc.) para o timer e libera o buffer
    /// nativo — a saída volta a não mandar quadro nenhum, falha honesta em vez de adivinhar.
    /// </summary>
    private void UpdateBackgroundArtIdleSender()
    {
        // Correção pós-entrega (v1.0.129, 2026-12-21; v1.0.131, 2026-12-22): ver comentário completo
        // de _suppressIdleBackgroundArtUntilPlaying — enquanto ligada E o Deck estiver numa situação
        // que mostraria a arte de fundo, sai sem mexer em nada, deixando a arte de fundo exatamente
        // como estava (tipicamente desligada, vindo do Play anterior). Desde a v1.0.131, NÃO consome
        // mais a flag aqui — pode haver mais de um ResetToCue espúrio nesta janela (um Stopped nativo
        // tardio, disparado pela própria troca de Media do Engine) antes da transição REAL pra Playing
        // finalmente desarmar a flag (ver setter de State). Checa IsBackgroundArtIdleState aqui (não
        // só confia no chamador) porque a flag não deve suprimir um desligamento normal da arte de
        // fundo (Playing de verdade) — só uma religada indevida dela.
        if (_suppressIdleBackgroundArtUntilPlaying && IsBackgroundArtIdleState(State))
        {
            return;
        }

        var hasAnyBackgroundArtDestination = _ndiSender is not null || (DomainDeck.SendToScreens && _screenOutputWindows.Count > 0);
        var shouldSend = hasAnyBackgroundArtDestination && DomainDeck.UseBackgroundArt && IsBackgroundArtIdleState(State);

        if (!shouldSend || !TryRenderActiveBackgroundArt(out var frame))
        {
            StopBackgroundArtTimer();
            return;
        }

        ReplaceBackgroundArtBuffer(frame);
        StartBackgroundArtTimer();
    }

    /// <summary>Resolve (<see cref="_getActiveBackgroundArtPath"/>) e decodifica (<see cref="BackgroundArtRenderer"/>) a arte ativa agora. Falso em qualquer falha honesta — nenhuma arte ativa, arquivo ausente, decodificação falhou.</summary>
    private bool TryRenderActiveBackgroundArt(out byte[] frame)
    {
        var rendered = BackgroundArtRenderer.RenderToUyvy(_getActiveBackgroundArtPath());
        frame = rendered ?? Array.Empty<byte>();
        return rendered is not null;
    }

    private void ReplaceBackgroundArtBuffer(byte[] frame)
    {
        lock (_backgroundArtGate)
        {
            if (_backgroundArtBuffer != IntPtr.Zero)
            {
                // Fix v1.0.72 (2026-11-12): ver comentario completo de
                // Ndi.NdiSender.SyncPendingVideoFrame — NUNCA liberar este buffer sem antes forcar um
                // "evento sincronizante" na NDI SDK; o ultimo SendFrame que usou este ponteiro pode
                // ainda estar em processamento assincrono (conversao de cor/compressao/rede) quando
                // chegamos aqui.
                _ndiSender?.SyncPendingVideoFrame();
                Marshal.FreeHGlobal(_backgroundArtBuffer);
                _backgroundArtBuffer = IntPtr.Zero;
            }

            _backgroundArtBuffer = Marshal.AllocHGlobal(frame.Length);
            Marshal.Copy(frame, 0, _backgroundArtBuffer, frame.Length);
        }

        WriteBackgroundArtFrameToScreens(frame);
    }

    /// <summary>
    /// Sprint Telas-Saida-Direta (2026-11-10): espelha a MESMA arte de fundo que acabou de ser
    /// resolvida pra saída NDI (chamado só de dentro de <see cref="ReplaceBackgroundArtBuffer"/>,
    /// nunca direto) nas telas diretas deste Deck, se alguma estiver aberta — pergunta "Arte
    /// parado" da Sprint Telas-Saida-Direta: o usuário confirmou que quer a mesma arte ativa também
    /// nas telas, não um comportamento diferente. Diferente do vídeo real
    /// (<see cref="ForwardFrameToScreens"/>), o conteúdo aqui NUNCA muda entre chamadas (é sempre a
    /// mesma imagem estática) — por isso basta UMA conversão/escrita por troca de arte, nunca a
    /// cada tick do <see cref="_backgroundArtTimer"/> (200ms) que só reenvia pro NDI. Sempre chamado
    /// na UI thread (mesma thread de quem chama <see cref="ReplaceBackgroundArtBuffer"/> — ver
    /// comentário de <see cref="UpdateBackgroundArtIdleSender"/>), então escreve direto no
    /// <see cref="WriteableBitmap"/> sem precisar de <see cref="Dispatcher.BeginInvoke(Delegate)"/>.
    /// </summary>
    private void WriteBackgroundArtFrameToScreens(byte[] frame)
    {
        if (!DomainDeck.SendToScreens || _screenOutputWindows.Count == 0 || _screenOutputBitmap is null)
        {
            return;
        }

        // Correção pós-entrega (v1.0.127, 2026-12-21): o "??=" abaixo só é seguro porque
        // _screenOutputBgraBuffer agora é SEMPRE mantido neste mesmo tamanho fixo por
        // ForwardFrameToScreens (nunca mais encolhido pro tamanho nativo de um quadro NDI — ver
        // comentário do campo) — era exatamente essa garantia que a v1.0.126 quebrou.
        _screenOutputBgraBuffer ??= new byte[BackgroundArtRenderer.FrameWidth * BackgroundArtRenderer.FrameHeight * 4];
        UyvyBgraConverter.ConvertToBgra32(frame, BackgroundArtRenderer.FrameWidth, BackgroundArtRenderer.FrameHeight, BackgroundArtRenderer.StrideBytes, _screenOutputBgraBuffer);
        WriteScreenOutputBitmap(_screenOutputBgraBuffer, BackgroundArtRenderer.FrameWidth, BackgroundArtRenderer.FrameHeight);
    }

    private void StartBackgroundArtTimer()
    {
        _backgroundArtSending = true;

        // Sprint Arte-de-Fundo (2026-11-10): 5 quadros/s — baixo de propósito (a imagem nunca
        // muda, só reenvia os mesmos bytes), o suficiente pra manter o Resolume/telões "vendo" uma
        // fonte NDI viva em vez de uma fonte sem atualização; sem precedente nenhum nesta base de
        // código pra calibrar contra, então este valor é um palpite honesto, não uma medição real —
        // ajuste aqui se algum receptor precisar de mais.
        const int periodMs = 200;

        if (_backgroundArtTimer is null)
        {
            _backgroundArtTimer = new Timer(_ => SendBackgroundArtFrame(), null, 0, periodMs);
        }
        else
        {
            _backgroundArtTimer.Change(0, periodMs);
        }
    }

    /// <summary>
    /// Fix v1.0.72 (2026-11-12): incidente real — crash de Stop/Play voltou mesmo depois da v1.0.70
    /// (terceiro dump, mesma natureza do segundo: corrupção dentro da própria NDI SDK). Causa real
    /// encontrada: este método libera <see cref="_backgroundArtBuffer"/> (o buffer único, reenviado a
    /// cada 200ms enquanto o Deck está ocioso) toda vez que o Deck sai de
    /// Cue/Stopped/Finished (ex.: Play depois de um Stop) — mas o ÚLTIMO <see cref="Ndi.NdiSender.SendFrame"/>
    /// daquele buffer pode ainda estar em processamento ASSÍNCRONO dentro da NDI SDK (contrato
    /// documentado em <see cref="Ndi.NdiInterop.NativeMethods.NDIlib_send_send_video_async_v2"/> —
    /// a memória só é segura de liberar depois de um "evento sincronizante"). Liberar sem sincronizar
    /// primeiro é corrupção de heap clássica — a SDK fica lendo memória já devolvida ao sistema,
    /// com o crash real podendo aparecer bem depois, em outro lugar (ver comentário completo de
    /// <see cref="Ndi.NdiSender.SyncPendingVideoFrame"/>).
    /// </summary>
    private void StopBackgroundArtTimer()
    {
        _backgroundArtSending = false;
        _backgroundArtTimer?.Change(Timeout.Infinite, Timeout.Infinite);

        lock (_backgroundArtGate)
        {
            if (_backgroundArtBuffer != IntPtr.Zero)
            {
                // CORRIGIDO (v1.0.72): força a NDI SDK a terminar de usar este buffer ANTES de
                // liberá-lo — dentro do mesmo lock que já protege contra um tick do timer ainda em
                // voo (ou ele já terminou seu SendFrame e liberou a trava antes de chegarmos aqui, ou
                // nunca vai mais rodar porque o Change acima já parou o timer).
                _ndiSender?.SyncPendingVideoFrame();
                Marshal.FreeHGlobal(_backgroundArtBuffer);
                _backgroundArtBuffer = IntPtr.Zero;
            }
        }
    }

    private void SendBackgroundArtFrame()
    {
        if (!_backgroundArtSending)
        {
            return;
        }

        lock (_backgroundArtGate)
        {
            if (_backgroundArtBuffer == IntPtr.Zero)
            {
                return;
            }

            _ndiSender?.SendFrame(_backgroundArtBuffer, BackgroundArtRenderer.FrameWidth, BackgroundArtRenderer.FrameHeight, BackgroundArtRenderer.StrideBytes);
        }
    }

    /// <summary>
    /// Sprint Arte-de-Fundo (2026-11-10): reavalia a arte de fundo deste Deck do zero — chamado pelo
    /// <c>MainViewModel</c> na inicialização (depois de <c>SettingsMapper.ApplyToDeck</c> aplicar
    /// <see cref="Core.Deck.UseBackgroundArt"/>) e pelo <see cref="SettingsViewModel"/> ao Salvar (a
    /// lista de artes/qual está ativa podem ter mudado, mesmo sem este Deck ter trocado de Estado —
    /// <see cref="State"/> sozinho não cobre isso). Seguro chamar a qualquer momento, inclusive
    /// enquanto já está mandando uma arte antiga — troca o buffer nativo sem sair do ar (o Resolume
    /// só vê o quadro novo a partir do próximo tick do timer, no máximo 200ms depois).
    /// </summary>
    public void RefreshBackgroundArt() => UpdateBackgroundArtIdleSender();

    /// <summary>
    /// Correção pós-entrega (v1.0.129, 2026-12-21; semântica estendida na v1.0.131, 2026-12-22) — ver
    /// comentário completo de <see cref="_suppressIdleBackgroundArtUntilPlaying"/> pro diagnóstico/
    /// motivo inteiro. Chamado por <see cref="VideoBankViewModel.PlayPad"/> imediatamente ANTES de
    /// <see cref="Load"/>, só quando um Play de verdade vem logo em seguida na MESMA chamada — nunca
    /// pelo carregamento do Modo Automático (que não chama isto, e por isso continua mostrando a arte
    /// de fundo normalmente entre carregar e o Play manual). Desde a v1.0.131, a supressão não é mais
    /// de uso único: persiste através de qualquer <see cref="ResetToCue"/> espúrio até a transição REAL
    /// pra Playing (ver setter de <see cref="State"/>) — por isso quem chama isto também precisa
    /// garantir que, se o Play esperado não acontecer, <see cref="CancelIdleBackgroundArtUntilPlayingSuppression"/>
    /// seja chamado pra desarmar a flag manualmente (senão ela ficaria presa ligada pra sempre).
    /// </summary>
    public void SuppressIdleBackgroundArtUntilPlaying() => _suppressIdleBackgroundArtUntilPlaying = true;

    /// <summary>
    /// Correção pós-entrega (v1.0.131, 2026-12-22): contraparte de
    /// <see cref="SuppressIdleBackgroundArtUntilPlaying"/> pros dois casos em que a transição real pra
    /// Playing NUNCA vai acontecer (e a flag ficaria presa ligada pra sempre se não fosse desarmada
    /// manualmente): (a) <see cref="VideoBankViewModel.PlayPad"/>, quando o arquivo é recusado/
    /// corrompido logo após o Load (mesma rede de segurança da v1.0.129, agora também desarmando esta
    /// flag); (b) <see cref="VideoBankViewModel.Stop"/>, cobrindo o caso raro do operador clicar de novo
    /// no MESMO cartucho pra pará-lo antes do evento Playing do Play anterior ter chegado — sem isto, o
    /// Stop ficaria com a arte de fundo suprimida por engano bem na hora em que o usuário quer vê-la.
    /// Desarma a flag e reavalia a arte de fundo na hora (equivalente a <see cref="RefreshBackgroundArt"/>,
    /// mas garantindo que a flag não bloqueie essa reavaliação).
    /// </summary>
    public void CancelIdleBackgroundArtUntilPlayingSuppression()
    {
        _suppressIdleBackgroundArtUntilPlaying = false;
        UpdateBackgroundArtIdleSender();
    }

    /// <summary>
    /// Sprint Telas-Saida-Direta (2026-11-10): abre/fecha as <see cref="ScreenOutputWindow"/> deste
    /// Deck pra bater com <see cref="Core.Deck.SendToScreens"/>/<see cref="Core.Deck.ScreenOutputDeviceNames"/>
    /// contra os monitores que o Windows reconhece AGORA (<c>System.Windows.Forms.Screen.AllScreens</c>)
    /// — chamado pelo <c>MainViewModel</c> na inicialização (depois de <c>SettingsMapper.ApplyToDeck</c>)
    /// e pelo <see cref="SettingsViewModel"/> ao Salvar, mesmo papel/pontos de chamada de
    /// <see cref="RefreshBackgroundArt"/> pra arte de fundo. Sempre chamado na UI thread (mesmos dois
    /// chamadores) — cria/fecha <see cref="Window"/> de verdade, que só pode acontecer ali. Um
    /// monitor escolhido que não está conectado agora é simplesmente ignorado aqui (não há janela
    /// nenhuma pra abrir sobre um monitor que não existe) — a seleção continua salva, ver
    /// <see cref="ScreenOptionViewModel.IsCurrentlyConnected"/> pra onde isso é mostrado ao operador.
    /// Seguro chamar a qualquer momento: só fecha as janelas que deixaram de fazer sentido e só
    /// abre as que faltam, nunca fecha/reabre tudo à toa.
    ///
    /// Sprint Telas-ID-Estável (2026-12-09): a comparação contra os monitores ao vivo deixou de ser
    /// por <c>Screen.DeviceName</c> cru — agora usa <see cref="MonitorResolver.GetStableId"/> (e
    /// <see cref="ScreenOutputWindow.DeviceName"/> passa a guardar esse mesmo identificador estável,
    /// não mais o <c>\\.\DISPLAYn</c>). Causa raiz corrigida: o usuário relatou que até a tela
    /// PRINCIPAL (nunca desligada) "se perdia inteira" ao desligar outra TV — o Windows pode
    /// reatribuir <c>\\.\DISPLAYn</c> de TODOS os monitores ativos quando o conjunto muda, não só
    /// anexar um índice novo no fim.
    /// </summary>
    public void RefreshScreenOutputs()
    {
        var desiredStableIds = DomainDeck.SendToScreens
            ? new HashSet<string>(DomainDeck.ScreenOutputDeviceNames, StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Incidente real (2026-11-11): o usuário marcou, sem perceber, o MESMO monitor onde roda a
        // janela principal da Cartucheira como uma "Tela" de saída — a ScreenOutputWindow (sem
        // borda, sempre no topo, maximizada) cobriu a tela inteira sem nenhuma forma de fechar
        // (sem botão, sem ícone na barra de tarefas), travando o operador fora do próprio programa
        // até precisar encerrar a sessão do Windows. Corrigido com uma segunda camada de segurança,
        // além de qualquer cuidado na UI de seleção: NUNCA abrir uma ScreenOutputWindow no monitor
        // que hospeda alguma janela de verdade da própria Cartucheira agora (MainWindow,
        // SettingsWindow etc.) — essa checagem roda aqui, no ponto único que de fato abre as
        // janelas, então vale tanto pra seleção feita antes desta sprint existir (configuração
        // antiga/editada à mão) quanto pra qualquer seleção futura.
        var operatorStableIds = GetOperatorScreenDeviceNames();

        var liveScreens = System.Windows.Forms.Screen.AllScreens
            .Select(s => (Screen: s, StableId: MonitorResolver.GetStableId(s)))
            .ToList();

        var targetScreens = liveScreens
            .Where(t => desiredStableIds.Contains(t.StableId) && !operatorStableIds.Contains(t.StableId))
            .Select(t => t.Screen)
            .ToList();
        var targetStableIds = new HashSet<string>(targetScreens.Select(MonitorResolver.GetStableId), StringComparer.OrdinalIgnoreCase);

        var skippedForSafety = desiredStableIds.Intersect(operatorStableIds).Any();
        if (skippedForSafety)
        {
            _onStatus("Aviso: uma tela marcada em \"Telas\" não foi aberta porque é a mesma tela onde a Cartucheira está sendo usada agora — isso evita travar sua tela. Desmarque essa tela em Configurações, ou use-a só em outro monitor.");
        }

        for (var i = _screenOutputWindows.Count - 1; i >= 0; i--)
        {
            var window = _screenOutputWindows[i];
            if (!targetStableIds.Contains(window.DeviceName))
            {
                _screenOutputWindows.RemoveAt(i);
                window.Close();
            }
        }

        if (targetScreens.Count == 0)
        {
            return;
        }

        var bitmap = EnsureScreenOutputBitmap();
        var alreadyOpenStableIds = new HashSet<string>(_screenOutputWindows.Select(w => w.DeviceName), StringComparer.OrdinalIgnoreCase);

        foreach (var screen in targetScreens)
        {
            var stableId = MonitorResolver.GetStableId(screen);
            if (alreadyOpenStableIds.Contains(stableId))
            {
                continue;
            }

            var window = new ScreenOutputWindow(stableId);
            window.SetSource(bitmap);
            window.PositionOnScreen(screen);
            // Fix v1.0.56 (2026-11-11): a antiga rede de segurança daqui (PreviewKeyDown desta
            // janela escutando Ctrl+Shift+Esc) foi REMOVIDA — confirmado pelo usuário testando no
            // Windows real que nunca disparava (Ctrl+Shift+Esc é atalho reservado do próprio
            // Windows pro Gerenciador de Tarefas, interceptado antes de chegar em qualquer janela
            // de aplicativo) e, mesmo se disparasse, dependia desta janela especificamente estar
            // em foco — o que falha exatamente no cenário que mais importa (ela cobrindo tudo sem
            // conseguir receber foco de verdade). Substituída por um atalho GLOBAL de verdade
            // (Ctrl+Alt+Shift+F9, independente de foco) em MainViewModel.
            // RegisterEmergencyCloseScreensHotkey, que fecha todas as Telas dos dois Decks de uma
            // vez via DeckViewModel.CloseAllScreenOutputWindowsForSafety.
            window.Closed += (_, _) => _screenOutputWindows.Remove(window);
            window.Show();
            _screenOutputWindows.Add(window);
        }
    }

    /// <summary>
    /// Fix v1.0.56 (2026-11-11): fecha TODAS as <see cref="ScreenOutputWindow"/> deste Deck na
    /// hora, incondicionalmente — chamado pelo atalho global de emergência (Ctrl+Alt+Shift+F9, ver
    /// <c>MainViewModel.RegisterEmergencyCloseScreensHotkey</c>) quando o operador fica com alguma
    /// Tela cobrindo o monitor onde precisaria acessar Configurações. Motivo de existir: a proteção
    /// de <see cref="RefreshScreenOutputs"/> (nunca abrir uma Tela no monitor do operador) não
    /// cobre todo caso — por exemplo, uma máquina com um monitor só, onde "a tela principal" É o
    /// único monitor que existe (não tem como excluir sem também nunca mostrar nada ali), ou
    /// qualquer outro caso que a detecção de monitor não pegue. Relatado pelo usuário em produção
    /// (2026-11-11): mesmo já com a v1.0.54/v1.0.55 instaladas, selecionar a tela principal travou
    /// de novo o acesso à Configuração.
    ///
    /// Diferente de <see cref="RefreshScreenOutputs"/>: não recalcula nada contra a seleção salva,
    /// só derruba o que estiver aberto AGORA — a seleção em si continua intacta em
    /// <see cref="Core.Deck.ScreenOutputDeviceNames"/>, então a Tela pode voltar a abrir no próximo
    /// <see cref="RefreshScreenOutputs"/> (próxima inicialização, ou próximo Salvar em
    /// Configurações) enquanto o operador não corrigir a seleção de verdade — este método é só o
    /// "pânico, agora", nunca uma correção permanente da configuração.
    /// </summary>
    public void CloseAllScreenOutputWindowsForSafety()
    {
        for (var i = _screenOutputWindows.Count - 1; i >= 0; i--)
        {
            var window = _screenOutputWindows[i];
            _screenOutputWindows.RemoveAt(i);
            window.Close();
        }
    }

    /// <summary>
    /// Fix v1.0.76 (2026-11-13): achado real investigando por que o DECK 1 "não manda pra Tela"
    /// enquanto o DECK 2, com a mesma configuração de Telas, manda normal. Não é bug de
    /// configuração nem de envio de frame — os dois Decks têm, cada um, sua própria
    /// <see cref="_screenOutputWindows"/> (nunca compartilhada entre Decks), e CADA Deck realmente
    /// abre e desenha na sua própria <see cref="ScreenOutputWindow"/> corretamente. O problema é
    /// de EMPILHAMENTO (Z-order) quando os dois Decks têm a MESMA tela física marcada (cenário comum
    /// — só existe uma Tela de saída de verdade na operação) com "Enviar para Telas" ligado: as duas
    /// <see cref="ScreenOutputWindow"/> (uma de cada Deck) são <c>Topmost</c>, sem borda, cobrindo o
    /// mesmo monitor inteiro — e <see cref="MainViewModel"/> sempre chama
    /// <c>DeckA.RefreshScreenOutputs()</c> antes de <c>DeckB.RefreshScreenOutputs()</c> (ver
    /// construtor do <see cref="MainViewModel"/>), então a janela do DECK 2 é sempre criada/mostrada
    /// DEPOIS — e entre duas janelas igualmente Topmost, quem foi mostrada por último fica por cima.
    /// Como essas janelas são criadas uma vez só e reaproveitadas (nunca recriadas enquanto a
    /// seleção não muda, ver <see cref="RefreshScreenOutputs"/>), o DECK 2 fica permanentemente por
    /// cima — o DECK 1 continua desenhando frames de verdade na própria janela (por isso ele "só
    /// manda pra NDI": o NDI não passa por Tela nenhuma, então nunca foi afetado), só que essa janela
    /// nunca é vista, encoberta pela do DECK 2 o tempo todo, mesmo parado só mostrando arte de fundo.
    ///
    /// Corrigido chamando este método em <see cref="MainViewModel.OnDeckPlay"/>: ao dar Play, o Deck
    /// que está realmente ao ar agora traz suas próprias Telas pra frente de qualquer outra Tela
    /// (de outro Deck) que esteja disputando o mesmo monitor — truque padrão WPF/Win32 pra forçar
    /// reordenação dentro do grupo Topmost (desliga e religa <c>Topmost</c>, não existe outra forma
    /// pública de "subir" uma janela já Topmost sem isso). Decks que não compartilham tela com
    /// nenhum outro Deck não sofrem nenhuma mudança visível — chamar isso sempre é seguro.
    /// </summary>
    public void BringScreenOutputsToFront()
    {
        foreach (var window in _screenOutputWindows)
        {
            window.Topmost = false;
            window.Topmost = true;
        }
    }

    /// <summary>
    /// Identificadores ESTÁVEIS (<see cref="MonitorResolver.GetStableId"/>, Sprint Telas-ID-Estável
    /// 2026-12-09 — antes desta sprint era <see cref="System.Windows.Forms.Screen.DeviceName"/> cru)
    /// de todo monitor que hospeda AGORA alguma janela de verdade da própria Cartucheira (MainWindow,
    /// SettingsWindow, diálogos etc.) — nunca as próprias <see cref="ScreenOutputWindow"/>/
    /// <see cref="TeleprompterOutputWindow"/> (seria sempre verdade e anularia a checagem). Falha
    /// honesta: qualquer problema ao resolver a tela de uma janela específica apenas ignora aquela
    /// janela, nunca derruba o <see cref="RefreshScreenOutputs"/> inteiro.
    ///
    /// Fix v1.0.57 (2026-11-11): visibilidade elevada de <c>private</c> pra <c>internal</c> —
    /// incidente real: o usuário confundiu "Tela 1"/"Tela 2" na aba Configurações com a ordem
    /// física dos monitores, não percebeu que "Tela 1" era simplesmente o monitor onde a própria
    /// Cartucheira estava aberta (por isso marcar aquela linha "não mandava imagem pra lugar
    /// nenhum" — bloqueada de propósito por esta mesma checagem) e achou que o app tinha
    /// "entendido errado" os monitores. <see cref="DeckSettingsViewModel.BuildAvailableScreens"/>
    /// agora chama este método pra marcar visualmente, na própria lista, qual linha é o monitor
    /// atual — ver <see cref="ScreenOptionViewModel.IsOperatorScreen"/>.
    ///
    /// Correção pós-entrega (v1.0.151, 2026-12-27, causa raiz real do "precisa salvar duas vezes" do
    /// Teleprompter — finalmente confirmada pelos logs de diagnóstico da v1.0.150, depois de três
    /// tentativas de fix que não mudaram nada: v1.0.148/149 investigaram repintura/timing de
    /// renderização, mas a causa de verdade era aqui, numa checagem de 2026-11-11, de ANTES do
    /// Teleprompter existir (Sprint Teleprompter é de 2026-11-16) — nunca atualizada depois): este
    /// método excluía <see cref="ScreenOutputWindow"/> de propósito (senão a checagem nunca deixaria
    /// abrir NADA, já que toda tela de Deck "conta como" tela da própria Cartucheira), mas ESQUECEU de
    /// excluir <see cref="TeleprompterOutputWindow"/> do mesmo jeito. Resultado: toda vez que
    /// <c>TeleprompterViewModel.RefreshWindow</c> rodava com a janela do TP JÁ aberta e JÁ sentada na
    /// tela certa (ex.: Tela 3), este método enxergava essa MESMA janela do TP como se fosse "uma
    /// janela de operador ocupando a Tela 3" — e a checagem de segurança concluía, errado, que a Tela
    /// 3 "é a mesma tela onde a Cartucheira está sendo usada agora", escondendo a própria janela do TP
    /// dela mesma (ver o aviso "a tela marcada pro Teleprompter não foi aberta..." no log). Na vez
    /// SEGUINTE que Configurações era salvo, a janela do TP já tinha sido fechada/escondida pela
    /// chamada anterior — então desta vez a Tela 3 aparecia livre, a checagem passava, e a janela
    /// voltava a aparecer normal — exatamente o "salvo e some, salvo de novo e volta" relatado. Nada a
    /// ver com repintura/renderização por software (as teorias da v1.0.148/149): era um alvo errado
    /// sendo contado duas vezes nesta checagem de segurança.
    /// </summary>
    internal static HashSet<string> GetOperatorScreenDeviceNames()
    {
        var result = new HashSet<string>();

        if (System.Windows.Application.Current is null)
        {
            return result;
        }

        foreach (Window window in System.Windows.Application.Current.Windows)
        {
            if (window is ScreenOutputWindow || window is TeleprompterOutputWindow || !window.IsVisible)
            {
                continue;
            }

            try
            {
                var handle = new WindowInteropHelper(window).Handle;
                if (handle == IntPtr.Zero)
                {
                    continue;
                }

                var screen = System.Windows.Forms.Screen.FromHandle(handle);
                result.Add(MonitorResolver.GetStableId(screen));
            }
            catch (Exception)
            {
                // Falha honesta — ver comentário de resumo do método.
            }
        }

        return result;
    }

    /// <summary>Cria (uma única vez, sob demanda) o <see cref="WriteableBitmap"/> 1920x1080 compartilhado por todas as telas deste Deck — mesmo canvas fixo que <see cref="BackgroundArtRenderer"/> já usa.</summary>
    private WriteableBitmap EnsureScreenOutputBitmap()
    {
        if (_screenOutputBitmap is null)
        {
            _screenOutputBitmap = new WriteableBitmap(BackgroundArtRenderer.FrameWidth, BackgroundArtRenderer.FrameHeight, 96, 96, PixelFormats.Bgra32, null);
        }

        return _screenOutputBitmap;
    }

    /// <summary>
    /// Sprint NDI-audio (2026-08-11): repassa o bloco de audio direto pro NdiSender, mesma decisao
    /// deliberada de <see cref="OnEngineFrameReady"/> (sem RunOnUiThread — latencia). A funcao nativa
    /// da NDI SDK usada por <c>NdiSender.SendAudioFrame</c> tambem copia o buffer antes de retornar,
    /// entao e seguro este handler retornar assim que a chamada terminar.
    ///
    /// Diagnostico pos-crash (2026-08-11, mesmo dia): a UNICA excecao a "sem RunOnUiThread" acima —
    /// na primeira vez que este handler roda depois de um <see cref="Play"/>, despacha (assincrono,
    /// <see cref="Dispatcher.BeginInvoke(Delegate)"/>, nunca bloqueia esta thread do LibVLC) uma
    /// mensagem de status confirmando que o pipeline chegou ate aqui, com os numeros reais recebidos
    /// — usuario reportou NDI so com video mesmo depois do audio parar de travar o programa; isto
    /// existe pra confirmar (ou descartar) se o bloco de audio esta de fato saindo do Engine, sem
    /// precisar adivinhar. <see cref="_audioNdiDiagnosticShown"/> garante que isso so acontece UMA
    /// vez por Play (nao a cada bloco — dezenas por segundo), entao o custo do despacho assincrono e
    /// desprezivel mesmo rodando no caminho quente.
    /// </summary>
    private void OnEngineAudioFrameReady(object? sender, Engine.EngineAudioFrameReadyEventArgs e)
    {
        // Correção pós-entrega (v1.0.133, 2026-12-22): mesmo motivo do guard em OnEngineFrameReady —
        // ver comentário completo lá. Áudio tardio do arquivo anterior não deve ser enviado por cima
        // de uma fonte NDI ao vivo deste Deck.
        if (_externalFeedActive)
        {
            return;
        }

        if (!_audioNdiDiagnosticShown)
        {
            _audioNdiDiagnosticShown = true;
            var name = Name;
            var channels = e.Channels;
            var sampleRate = e.SampleRate;
            var sampleCount = e.SampleCount;
            Application.Current?.Dispatcher.BeginInvoke(() =>
                _onStatus($"{name}: audio NDI recebido do Engine ({channels}ch, {sampleRate}Hz, bloco de {sampleCount} amostras/canal)."));
        }

        _ndiSender?.SendAudioFrame(e.Data, e.SampleRate, e.Channels, e.SampleCount);
        ForwardAudioToLivewire(e);
    }

    /// <summary>
    /// Sprint Livewire-4 (2026-09-14): reempacota o mesmo bloco de áudio (480 amostras/canal, ver
    /// <c>Engine.NdiAudioCapture.BlockSamplesPerChannel</c>, o mesmo pipeline NAudio independente que
    /// já alimenta <see cref="OnEngineAudioFrameReady"/>) em dois pacotes Livewire de
    /// <see cref="LivewireRtpFraming.FramesPerPacket"/> (240) quadros cada — 480 é exatamente o dobro
    /// de 240, então a divisão é sempre exata, sem sobra pra guardar entre chamadas. Sem efeito
    /// honesto se este Deck não tiver Saída Livewire selecionada agora (<see cref="_livewireSender"/>
    /// nulo) ou se o bloco não vier no formato esperado (estéreo, tamanho par) — nunca deveria
    /// acontecer com o NdiAudioCapture de hoje, mas é melhor ignorar silenciosamente do que montar um
    /// pacote errado. Chamado na MESMA thread do Engine que dispara
    /// <see cref="Engine.PlaybackEngine.AudioFrameReady"/> (nunca a UI thread, mesma razão de latência
    /// já documentada em <see cref="OnEngineFrameReady"/>).
    /// </summary>
    private void ForwardAudioToLivewire(Engine.EngineAudioFrameReadyEventArgs e)
    {
        var sender = _livewireSender;
        if (sender is null || e.Channels != 2 || e.SampleCount <= 0 || e.SampleCount % 2 != 0)
        {
            return;
        }

        var half = e.SampleCount / 2;

        var left1 = new float[half];
        var right1 = new float[half];
        for (var i = 0; i < half; i++)
        {
            left1[i] = e.Data[i * 2];
            right1[i] = e.Data[i * 2 + 1];
        }
        sender.SendFrame(left1, right1);

        var left2 = new float[half];
        var right2 = new float[half];
        for (var i = 0; i < half; i++)
        {
            var srcIndex = (half + i) * 2;
            left2[i] = e.Data[srcIndex];
            right2[i] = e.Data[srcIndex + 1];
        }
        sender.SendFrame(left2, right2);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _engine.StateChanged -= OnEngineStateChanged;
        _engine.PositionChanged -= OnEnginePositionChanged;
        _engine.MediaEnded -= OnEngineMediaEnded;
        _engine.ErrorOccurred -= OnEngineError;

        // Sprint Livewire-4 (2026-09-14): AudioFrameReady agora e assinado sempre (ver comentario no
        // construtor), entao desassina sempre tambem.
        _engine.AudioFrameReady -= OnEngineAudioFrameReady;

        // Sprint Telas-Saida-Direta (2026-11-10): FrameReady (video) agora tambem e assinado sempre
        // (ver comentario no construtor — dois consumidores possiveis, NDI e Telas, cada um
        // null-safe/condicional sozinho), entao desassina sempre tambem, sem condicionar a
        // _ndiSender existir.
        _engine.FrameReady -= OnEngineFrameReady;

        // Sprint Arte-de-Fundo (2026-11-10): para o timer e libera o buffer nativo ANTES de
        // descartar o NdiSender — StopBackgroundArtTimer já zera _backgroundArtSending primeiro
        // (checado por SendBackgroundArtFrame antes de qualquer chamada ao NdiSender), o que reduz
        // bastante a janela de uma tick do timer (thread do ThreadPool) chamar SendFrame num
        // NdiSender já descartado, mas não a elimina por completo — mesmo risco residual, inerente
        // ao próprio design, que _engine.Dispose() abaixo já aceita contra callbacks nativos em voo.
        StopBackgroundArtTimer();
        _backgroundArtTimer?.Dispose();
        _backgroundArtTimer = null;

        // Correção pós-entrega (v1.0.128, 2026-12-21): mesmo cuidado acima, pros buffers nativos de
        // reenvio de uma fonte NDI recebida (ver comentário completo do campo
        // _externalFeedUyvyBuffers) — libera (sincronizando antes) ANTES de descartar o NdiSender.
        ReleaseExternalFeedUyvyBuffer();

        // Sprint Telas-Saida-Direta (2026-11-10): fecha todas as janelas de telão abertas deste
        // Deck — nunca deixar uma janela sem borda/sempre no topo pra trás depois que o Deck (ou o
        // programa inteiro, ao fechar) é descartado.
        foreach (var window in _screenOutputWindows)
        {
            window.Close();
        }

        _screenOutputWindows.Clear();

        _engine.Dispose();
        _ndiSender?.Dispose();
        DisposeLivewireSender();
    }
}
