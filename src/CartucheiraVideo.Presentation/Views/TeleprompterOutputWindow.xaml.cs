using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace CartucheiraVideo.Presentation.Views;

/// <summary>
/// Janela de saída do Teleprompter — Sprint Teleprompter (2026-11-16). Ver comentário completo no
/// XAML sobre a escolha de TextBox (não TextBlock) e o espelhamento. Gerenciada inteiramente pelo
/// <see cref="ViewModels.TeleprompterViewModel"/> (mesmo papel que <c>DeckViewModel</c> tem sobre
/// <see cref="ScreenOutputWindow"/>) — sem ViewModel própria.
///
/// Todo método público aqui assume que está sendo chamado na UI thread — quem chama
/// (<see cref="ViewModels.TeleprompterViewModel"/>) é responsável por já ter marshalado antes,
/// mesmo contrato de sempre deste projeto pra eventos que nascem numa thread de áudio/captura (ver
/// comentário de <c>Engine.TeleprompterVoiceEngine.ScriptPositionChanged</c>).
/// </summary>
public partial class TeleprompterOutputWindow : Window
{
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;

    /// <summary>Onde a "linha de leitura atual" fica fixa na tela, como fração da altura da janela de cima pra baixo — 35% (um pouco acima do centro) é o valor comum em teleprompters comerciais, perto da altura dos olhos de quem está de frente pra câmera logo abaixo da tela.</summary>
    private const double CueLineFraction = 0.35;

    /// <summary>Padding horizontal fixo (esquerda/direita) de <see cref="PromptTextBox"/>/<see cref="HighlightTextBox"/> — nunca muda, só o padding SUPERIOR é dinâmico (ver <see cref="PositionCueLine"/>).</summary>
    private const double HorizontalTextPadding = 60;

    /// <summary>Padding inferior fixo de <see cref="PromptTextBox"/>/<see cref="HighlightTextBox"/> — mesmo valor de sempre (não mexido por esta correção, que só trata do INÍCIO do texto, ver <see cref="PositionCueLine"/>).</summary>
    private const double BottomTextPadding = 40;

    /// <summary>
    /// v1.0.159 — altura de <see cref="ChronometerBar"/>, como fração de <see cref="FrameworkElement.ActualHeight"/>
    /// (mesmo padrão de <see cref="CueLineFraction"/>, resolução-independente). 16% dá um número grande
    /// o bastante pra ler de longe sem comer espaço demais do texto.
    /// </summary>
    private const double ChronometerHeightFraction = 0.16;

    /// <summary>v1.0.159 — true enquanto o cronômetro está sendo exibido (ligado pelo dashboard via <see cref="SetChronometerVisible"/>) — controla tanto a visibilidade de <see cref="ChronometerBar"/> quanto o padding inferior extra das caixas de texto (ver <see cref="PositionCueLine"/>).</summary>
    private bool _chronometerVisible;

    public TeleprompterOutputWindow(string deviceName)
    {
        InitializeComponent();
        DeviceName = deviceName;
        SizeChanged += (_, _) => PositionCueLine();
        Loaded += (_, _) => PositionCueLine();
    }

    /// <summary>Identificador estável do monitor que esta janela ocupa — mesmo papel de <see cref="ScreenOutputWindow.DeviceName"/> (Sprint Telas-ID-Estável, 2026-12-09: <c>MonitorResolver.GetStableId</c>, não mais <c>Screen.DeviceName</c> cru).</summary>
    public string DeviceName { get; }

    /// <summary>Mesmo truque de posicionamento via Win32 <c>SetWindowPos</c> (pixels físicos, sem conversão de unidade) já corrigido/documentado em <see cref="ScreenOutputWindow.PositionOnScreen"/> — ver comentário completo lá (Fix v1.0.58, monitores com DPI diferente).</summary>
    public void PositionOnScreen(System.Windows.Forms.Screen screen)
    {
        WindowState = WindowState.Normal;

        var hwnd = new WindowInteropHelper(this).EnsureHandle();
        ForceSoftwareRendering();
        SetWindowPos(hwnd, IntPtr.Zero, screen.Bounds.X, screen.Bounds.Y, screen.Bounds.Width, screen.Bounds.Height, SWP_NOZORDER | SWP_NOACTIVATE);
        ScheduleCueLineResettle();
    }

    /// <summary>
    /// Correção pós-entrega (v1.0.146, 2026-12-26, "com essa config 150 nao mostra nada na tela
    /// fisica" — confirmado pelo usuário vendo a tela física de verdade pela câmera de segurança,
    /// descartando artefato de visualização remota por TeamViewer). Duas trocas de modo de texto
    /// (v1.0.144 <see cref="TextFormattingMode"/>, v1.0.145 <see cref="TextRenderingMode"/>) só
    /// empurraram o limite mais pra frente (de ~80pt pra 135-140pt com o realce ligado, 140-150pt
    /// sem o realce) — nenhuma eliminou o limite de verdade, e não existe NENHUMA exceção
    /// capturada em <c>crash.log</c> (confirmado pelo usuário: o arquivo nem existe). Ou seja, o
    /// WPF genuinamente não desenha o texto nesses tamanhos, sem lançar erro nenhum — consistente
    /// com um limite de cache/atlas de glifos da renderização acelerada por HARDWARE (GPU), que
    /// historicamente falha silenciosamente (sem exceção) em fontes muito grandes/em negrito em
    /// certas combinações de driver de vídeo.
    ///
    /// <see cref="HwndTarget.RenderMode"/> força renderização por SOFTWARE só NESTA janela — ao
    /// contrário de <see cref="RenderOptions.ProcessRenderMode"/> (que afetaria o PROCESSO INTEIRO,
    /// Decks/vídeo incluídos), este é por <see cref="HwndSource"/>, isolado só à janela do
    /// Teleprompter. Chamado depois de <see cref="WindowInteropHelper.EnsureHandle"/> (aqui e em
    /// <see cref="PositionOffScreen"/>), que garante o HWND — e, portanto, o <see cref="HwndSource"/>
    /// — já existir.
    /// </summary>
    private void ForceSoftwareRendering()
    {
        if (PresentationSource.FromVisual(this) is HwndSource hwndSource)
        {
            hwndSource.CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RedrawWindow(IntPtr hWnd, IntPtr lprcUpdate, IntPtr hrgnUpdate, uint flags);

    private const uint RDW_INVALIDATE = 0x0001;
    private const uint RDW_ERASE = 0x0004;
    private const uint RDW_UPDATENOW = 0x0100;
    private const uint RDW_ALLCHILDREN = 0x0080;

    /// <summary>
    /// Correção pós-entrega (v1.0.148, 2026-12-27, "se faço uma alteração e salvo e ele some a
    /// tela ai preciso apertar salvar novamente para voltar a tela [...] o certo é toda vez que
    /// salvar ele recarregar a tela com a config nova"): depois de salvar Configurações, a tela do
    /// Teleprompter as vezes fica em branco até o usuário salvar de novo (sem mudar nada) — ou seja,
    /// simplesmente CHAMAR os mesmos métodos (<see cref="SetMirror"/>/<see cref="SetZoom"/>/
    /// <see cref="SetFontSize"/>/<see cref="SetHighlightMode"/>) de novo, com os MESMOS valores, já
    /// resolve. Isso aponta pra um problema de REPINTURA, não de lógica — a janela força
    /// renderização por SOFTWARE desde a v1.0.146 (<see cref="ForceSoftwareRendering"/>, pra resolver
    /// o texto sumindo em fontes grandes), e é um comportamento conhecido desse modo no WPF: a
    /// composição por software, numa janela <c>Topmost</c>/sem foco/sem mensagens de UI chegando
    /// sozinha, pode deixar de repintar um quadro depois de mudar uma propriedade visual (Clip,
    /// RenderTransform, Padding, Background...) até QUALQUER OUTRO evento de repintura acontecer —
    /// daí salvar de novo (que muda as MESMAS propriedades pro MESMO valor) "desempacar" sem querer.
    /// Investigação honesta: não achei fonte documentada confirmando o mecanismo exato — mas em vez
    /// de depender do usuário salvar duas vezes por acidente, este método força o MESMO tipo de
    /// repintura, direto pelo Win32 (<c>RedrawWindow</c> com <c>RDW_INVALIDATE | RDW_UPDATENOW</c>,
    /// a chamada padrão pra forçar uma janela a repintar imediatamente, nível abaixo do WPF, que não
    /// depende de nenhuma suposição sobre o motivo exato da composição por software ter pulado um
    /// quadro) — chamado pelo <c>TeleprompterViewModel.RefreshWindow</c> toda vez que Configurações é
    /// salvo, depois de todos os Set* (ver lá), exatamente como o usuário descreveu que já "resolve
    /// na unha" ao salvar de novo.
    /// </summary>
    public void ForceRepaint()
    {
        if (PresentationSource.FromVisual(this) is HwndSource hwndSource)
        {
            RedrawWindow(hwndSource.Handle, IntPtr.Zero, IntPtr.Zero, RDW_INVALIDATE | RDW_ERASE | RDW_UPDATENOW | RDW_ALLCHILDREN);
        }
    }

    /// <summary>
    /// Sprint Teleprompter-NDI (2026-11-17): posiciona a janela fora dos limites de QUALQUER monitor
    /// real combinado (<see cref="SystemParameters.VirtualScreenLeft"/>/<c>VirtualScreenWidth</c> —
    /// a mesma API que o Windows usa pra descrever "todos os monitores juntos") — usado só quando a
    /// saída NDI está ligada e nenhuma tela física foi escolhida pro Teleprompter (ver
    /// <see cref="ViewModels.TeleprompterViewModel.RefreshWindow"/>). A janela continua existindo e
    /// renderizando de verdade (<see cref="RenderToUyvy"/> funciona igual, não importa onde ela
    /// esteja na tela) — só não aparece em nenhum monitor físico, mesmo truque de "janela sempre
    /// quente escondida" já usado por outras janelas deste programa, aplicado aqui pela primeira vez
    /// SEM nenhum monitor real por trás. Canvas fixo 1920x1080 (<see cref="BackgroundArtRenderer.FrameWidth"/>/
    /// <c>FrameHeight</c>, mesmo canvas padrão do resto do projeto) — sem monitor nenhum pra copiar a
    /// resolução.
    /// </summary>
    public void PositionOffScreen()
    {
        WindowState = WindowState.Normal;

        var x = (int)Math.Round(SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth) + 256;
        const int y = 0;

        var hwnd = new WindowInteropHelper(this).EnsureHandle();
        ForceSoftwareRendering();
        SetWindowPos(hwnd, IntPtr.Zero, x, y, BackgroundArtRenderer.FrameWidth, BackgroundArtRenderer.FrameHeight, SWP_NOZORDER | SWP_NOACTIVATE);
        ScheduleCueLineResettle();
    }

    /// <summary>Troca o texto exibido (nova Lauda carregada no Deck fonte) e volta a rolagem pro início — chamado pelo <see cref="ViewModels.TeleprompterViewModel"/> toda vez que o texto muda.</summary>
    public void SetText(string text)
    {
        var value = text ?? string.Empty;

        // Correção pós-entrega (v1.0.142, 2026-12-26): HighlightTextBox precisa sempre do MESMO texto
        // de PromptTextBox, mesmo no modo clássico (coluna escondida, Visibility="Collapsed") — assim
        // ligar "Realçar a linha atual" depois, sem trocar de Lauda no meio, já encontra o texto certo
        // ali, sem precisar de outra chamada.
        PromptTextBox.Text = value;
        HighlightTextBox.Text = value;
        PromptTextBox.ScrollToHome();
        HighlightTextBox.ScrollToHome();

        // Correção pós-entrega (v1.0.152, 2026-12-28, pedido do usuário "fica uma tarja no meio e não
        // é isso, é uma tarja no texto que está sendo lido no momento" — retomando o pedido original,
        // com imagem de referência de um teleprompter de TV, de marcar o TRECHO de leitura, "quebrando
        // em duas linhas" quando precisar, não uma faixa genérica de altura fixa): recalcula os
        // trechos do roteiro (ver <see cref="RebuildReadingSegments"/>) toda vez que o texto muda.
        RebuildReadingSegments(value);
    }

    /// <summary>
    /// Correção pós-entrega (v1.0.144, 2026-12-26, "coloco em 130 tamanho da fonte ele some da
    /// tela"): acima deste tamanho (pontos), a janela troca de <see cref="TextFormattingMode.Display"/>
    /// (ligado no Window inteiro desde a v1.0.103, pra eliminar tremedeira de ClearType durante a
    /// rolagem) pra <see cref="TextFormattingMode.Ideal"/> (o modo padrão do WPF, sem o mesmo
    /// problema). Investigação honesta: não achei nenhuma fonte confirmando por que "Display" falha
    /// em fontes muito grandes (não é um limite documentado que localizei) — mas é a ÚNICA diferença
    /// de configuração entre o texto normal (que sempre funcionou) e o caso relatado reproduzidamente
    /// pelo usuário (full do texto sumindo so a partir de um tamanho grande), e trocar de modo é
    /// reversível/barato (o único efeito colateral é a tremedeira de sub-pixel na rolagem, bem menos
    /// grave que o texto sumir por inteiro). Fonte normal de teleprompter continua em "Display"
    /// (sem tremedeira); só uma fonte deliberadamente enorme (acima do padrão de 54, bem acima do
    /// antigo teto de 200) troca de modo.
    /// </summary>
    private const double DisplayFormattingMaxFontSize = 80;

    /// <summary>
    /// Correção pós-entrega (v1.0.145, 2026-12-26) — a troca de <see cref="TextFormattingMode"/> da
    /// v1.0.144 resolveu até 135pt (usuário confirmou, com print mostrando o realce funcionando), mas
    /// em 140pt o texto voltou a sumir por completo — limite BEM apertado (entre 135 e 140), o que
    /// sugere outro limite de renderização, não mais relacionado a LAYOUT de texto
    /// (TextFormattingMode), e sim ao MOTOR DE ANTI-ALIASING (ClearType). <see cref="TextRenderingMode"/>
    /// é uma propriedade SEPARADA de <see cref="TextFormattingMode"/> (uma controla como o texto é
    /// MEDIDO/posicionado, a outra como cada glifo é DESENHADO/suavizado) — ClearType
    /// (<see cref="TextRenderingMode.ClearType"/>, o padrão) tem, historicamente, limites de tamanho
    /// de glifo em implementações WPF mais antigas/aceleradas por hardware, que não existem no modo
    /// <see cref="TextRenderingMode.Grayscale"/> (suavização comum, sem o hinting de sub-pixel do
    /// ClearType). Mesma lógica da v1.0.144: investigação honesta, sem fonte documentada localizada
    /// confirmando a causa exata, mas é mais uma diferença de configuração plausível e a troca é
    /// reversível/barata (o único efeito colateral é um anti-aliasing levemente diferente em fontes
    /// grandes, não a tremedeira de sub-pixel de <see cref="TextFormattingMode"/> — aquela já está
    /// coberta pelo fix da v1.0.144). Mesmo teto de <see cref="DisplayFormattingMaxFontSize"/> — as
    /// duas trocas andam juntas, uma fonte "normal" de teleprompter nunca aciona nenhuma das duas.
    /// </summary>
    public void SetFontSize(double pointSize)
    {
        PromptTextBox.FontSize = pointSize;
        HighlightTextBox.FontSize = pointSize;

        var isLargeFont = pointSize > DisplayFormattingMaxFontSize;
        var formattingMode = isLargeFont ? TextFormattingMode.Ideal : TextFormattingMode.Display;
        var renderingMode = isLargeFont ? TextRenderingMode.Grayscale : TextRenderingMode.ClearType;
        TextOptions.SetTextFormattingMode(PromptTextBox, formattingMode);
        TextOptions.SetTextFormattingMode(HighlightTextBox, formattingMode);
        TextOptions.SetTextRenderingMode(PromptTextBox, renderingMode);
        TextOptions.SetTextRenderingMode(HighlightTextBox, renderingMode);

        // A faixa de destaque (ver SetHighlightMode) tem a altura de UMA linha, calculada a partir do
        // tamanho de fonte — precisa ser recalculada toda vez que a fonte muda.
        RecomputeHighlightClip();
    }

    /// <summary>Correção pós-entrega (v1.0.142, 2026-12-26) — se o modo "Realçar a linha atual" (ver comentário completo no XAML) está ligado agora.</summary>
    private bool _highlightMode;

    /// <summary>
    /// Correção pós-entrega (v1.0.152, 2026-12-28): cada "trecho de leitura" do roteiro — um
    /// parágrafo da Lauda, separado por quebra de linha no texto ORIGINAL — guardado como o par
    /// (índice do primeiro caractere, índice logo depois do último) dentro da string exibida em
    /// <see cref="PromptTextBox"/>/<see cref="HighlightTextBox"/>. Reconstruído toda vez que o texto
    /// muda (<see cref="RebuildReadingSegments"/>, chamado por <see cref="SetText"/>) e consultado
    /// toda vez que a tarja precisa saber "qual trecho está cruzando a linha de leitura agora"
    /// (<see cref="RecomputeHighlightClip"/>). Um parágrafo em branco (linha vazia só de espaçamento
    /// entre falas) nunca vira trecho — ver <see cref="AddReadingSegmentIfNotBlank"/>.
    /// </summary>
    private readonly List<(int Start, int EndExclusive)> _readingSegments = new();

    /// <summary>
    /// Correção pós-entrega (v1.0.152, 2026-12-28, pedido do usuário "é uma tarja no texto que está
    /// sendo lido no momento" — ver comentário completo em <see cref="RecomputeHighlightClip"/>):
    /// separa <paramref name="text"/> em trechos por quebra de linha (cada parágrafo da Lauda, do
    /// jeito que o roteiro já vem formatado, é tratado como UM trecho de leitura — convenção normal
    /// de roteiro de telejornal, cada parágrafo é uma "deixa" a ser lida de uma vez, podendo quebrar
    /// em 2+ linhas na tela dependendo do tamanho da fonte/zoom, exatamente como no exemplo de
    /// referência mostrado pelo usuário). Não usa <c>string.Split</c> porque os índices resultantes
    /// precisam bater exatamente com a string de verdade armazenada em <see cref="PromptTextBox"/>.Text
    /// (usada depois por <see cref="System.Windows.Controls.TextBox.GetRectFromCharacterIndex"/>), e
    /// <c>Split</c> descartaria/deslocaria os separadores.
    /// </summary>
    private void RebuildReadingSegments(string text)
    {
        _readingSegments.Clear();
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != '\n')
            {
                continue;
            }

            var end = i;
            if (end > start && text[end - 1] == '\r')
            {
                end--; // "\r\n": o trecho não inclui o \r, mas os índices continuam batendo com o texto real.
            }

            AddReadingSegmentIfNotBlank(text, start, end);
            start = i + 1;
        }

        AddReadingSegmentIfNotBlank(text, start, text.Length);
    }

    private void AddReadingSegmentIfNotBlank(string text, int start, int end)
    {
        for (var i = start; i < end; i++)
        {
            if (!char.IsWhiteSpace(text[i]))
            {
                _readingSegments.Add((start, end));
                return;
            }
        }
    }

    /// <summary>
    /// Liga/desliga o visual "Realçar a linha atual" — pedido do usuário mostrando um print de
    /// teleprompter de TV: fundo branco, texto preto, e a linha exatamente na posição de leitura (a
    /// mesma marcada antes só por <see cref="CueLine"/>, uma linha fina) ganha uma tarja preta com
    /// texto branco. Ver comentário completo no XAML sobre como <see cref="HighlightTextBox"/>
    /// (segunda cópia do texto, cores invertidas, recortada só na faixa da linha atual via
    /// <see cref="RecomputeHighlightClip"/>) produz esse efeito sem precisar de RichTextBox/Runs por
    /// linha. Falso (padrão) = visual clássico de sempre (fundo preto, texto branco, linha de
    /// referência fina) — chamado pelo <c>TeleprompterViewModel.RefreshWindow</c> toda vez que a
    /// Configuração é salva, igual a <see cref="SetMirror"/>/<see cref="SetFontSize"/>.
    /// </summary>
    public void SetHighlightMode(bool enabled)
    {
        _highlightMode = enabled;

        RootGrid.Background = enabled ? Brushes.White : Brushes.Black;
        PromptTextBox.Background = enabled ? Brushes.White : Brushes.Black;
        PromptTextBox.Foreground = enabled ? Brushes.Black : Brushes.White;
        HighlightTextBox.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        CueLine.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;

        // Correção pós-entrega (v1.0.158, 2026-12-29, pedido do usuário "o tp ta cortado a imagem" —
        // confirmado por vídeo real da tela física, com manual desligado, Realce já desligado e fonte
        // reduzida de 129 pra 100, sem mudar nada): chama PositionCueLine (que já chama
        // RecomputeHighlightClip no final, então nada deixa de rodar) em vez da chamada direta que
        // havia aqui antes — o padding superior do texto, calculado em PositionCueLine, virou
        // CONDICIONAL ao modo (ver comentário completo lá); sem recalculá-lo aqui, ligar/desligar
        // Realce pela Configuração só atualizaria esse padding na próxima vez que a janela fosse
        // redimensionada, nunca na hora.
        PositionCueLine();
    }

    /// <summary>
    /// v1.0.159 — liga/desliga a faixa do cronômetro (<see cref="ChronometerBar"/>) na parte de baixo
    /// da tela, pedido do usuário ("colocar a função de cronômetro, acionando pelo dashboard"). Chama
    /// <see cref="PositionCueLine"/> (que recalcula a altura da faixa e o padding inferior do texto,
    /// ver comentário lá) na hora, igual a <see cref="SetHighlightMode"/> — sem isso o texto só se
    /// ajustaria no próximo redimensionamento da janela, nunca no instante em que o dashboard liga ou
    /// desliga o cronômetro.
    /// </summary>
    public void SetChronometerVisible(bool visible)
    {
        _chronometerVisible = visible;
        ChronometerBar.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        PositionCueLine();
    }

    /// <summary>
    /// v1.0.159 — atualiza o texto mostrado em <see cref="ChronometerBar"/> (formato HH:MM:SS, já
    /// pronto — a conta de progressivo/regressivo é feita em <c>TeleprompterViewModel</c>, esta janela
    /// só desenha o texto que recebe, mesmo princípio de <see cref="SetText"/>).
    /// </summary>
    public void SetChronometerText(string text)
    {
        ChronometerText.Text = text;
    }

    /// <summary>
    /// Correção pós-entrega (v1.0.152, 2026-12-28, pedido do usuário "fica uma tarja no meio e não é
    /// isso, é uma tarja no texto que está sendo lido no momento, revise isto" — retomando o pedido
    /// original, com imagem de referência de um teleprompter de telejornal, de marcar o TRECHO que
    /// está sendo lido, "quebrando o texto pra caber em duas linhas" quando precisar, e não uma faixa
    /// de altura fixa igual pra qualquer trecho):
    ///
    /// ANTES (v1.0.142 até v1.0.151): a tarja era uma faixa de altura FIXA (uma linha,
    /// <c>FontFamily.LineSpacing</c> vezes o tamanho de fonte), numa posição de tela FIXA
    /// (<see cref="CueLineFraction"/> da altura da janela) — ela só mostrava, recortado, o que quer
    /// que tivesse rolado pra debaixo daquela posição, sem nenhuma noção de "onde começa/termina a
    /// frase". Pra um trecho de leitura mais longo que quebrasse em 2 linhas na tela, a tarja marcava
    /// só MEIO trecho (a parte que caía dentro da faixa fixa) — exatamente o "fica uma tarja no meio"
    /// que o usuário descreveu.
    ///
    /// AGORA: a tarja marca o TRECHO DE LEITURA INTEIRO (ver <see cref="_readingSegments"/>/
    /// <see cref="RebuildReadingSegments"/> — um parágrafo do roteiro, do jeito que já vem formatado
    /// na Lauda) que estiver cruzando a linha de leitura (<see cref="CueLineFraction"/> continua sendo
    /// só o critério pra ESCOLHER qual trecho é "o atual", não mais a altura da tarja). O recorte
    /// passa a ter a altura exata do trecho inteiro — 1 linha se ele for curto, 2+ se quebrar — lida
    /// direto do layout real do texto via <see cref="System.Windows.Controls.TextBox.GetRectFromCharacterIndex"/>
    /// (mesma API já usada por <c>SetScriptPosition</c> pra achar onde um ponto do roteiro está sendo
    /// desenhado na tela; aqui aplicada no início e no fim do trecho, não só num ponto).
    ///
    /// Critério pra "qual trecho é o atual": percorre os trechos NA ORDEM do roteiro e usa o primeiro
    /// cujo fim na tela ainda não passou da linha de leitura — ou seja, o trecho que ainda está
    /// cruzando ou prestes a cruzar aquela posição, right-to-left/top-to-bottom, igual a como o olho
    /// acompanha a rolagem. Continua funcionando igual nos dois modos de rolagem que já existiam
    /// (manual/Play e acompanhamento por voz via <c>TeleprompterVoiceEngine.ScriptPositionChanged</c>)
    /// porque os dois, no final, só mudam a ROLAGEM (<see cref="SyncHighlightScroll"/>) — não precisa
    /// de nenhum dado novo de voz aqui, só de saber que trecho está onde depois que a rolagem já
    /// mudou.
    ///
    /// Chamado sempre que a fonte muda (<see cref="SetFontSize"/>), o modo muda
    /// (<see cref="SetHighlightMode"/>), a janela é redimensionada/carregada
    /// (<see cref="PositionCueLine"/>) — e agora TAMBÉM sempre que a rolagem muda
    /// (<see cref="SyncHighlightScroll"/>), porque "qual trecho está na linha agora" depende da
    /// rolagem atual, diferente da faixa fixa de antes que não precisava saber disso.
    /// </summary>
    private void RecomputeHighlightClip()
    {
        if (!_highlightMode || ActualWidth <= 0 || ActualHeight <= 0 || _readingSegments.Count == 0)
        {
            HighlightTextBox.Clip = null;
            return;
        }

        var bandTop = ActualHeight * CueLineFraction;

        for (var i = 0; i < _readingSegments.Count; i++)
        {
            var (start, end) = _readingSegments[i];
            Rect top, bottom;
            try
            {
                // Mesma API de GetRectFromCharacterIndex usada por SetScriptPosition — devolve a
                // posição em coordenadas da ÁREA VISÍVEL (já considerando a rolagem atual), não do
                // documento inteiro, por isso dá pra usar direto no Clip (que também é nessas mesmas
                // coordenadas), sem nenhuma conta extra de VerticalOffset.
                top = PromptTextBox.GetRectFromCharacterIndex(start);
                bottom = PromptTextBox.GetRectFromCharacterIndex(Math.Max(start, end - 1), true);
            }
            catch (Exception)
            {
                // Layout ainda não calculado pra este trecho (texto acabou de trocar, janela ainda
                // medindo) — tenta o próximo trecho agora; a próxima chamada (fonte/rolagem/resize)
                // recalcula tudo de novo.
                continue;
            }

            var segmentTop = Math.Min(top.Top, bottom.Top);
            var segmentBottom = Math.Max(top.Bottom, bottom.Bottom);

            // "Ainda não passou da linha de leitura" = este é o trecho atual (ou o último trecho do
            // roteiro, se nenhum tiver chegado lá ainda — evita ficar sem tarja nenhuma no fim do texto).
            if (segmentBottom >= bandTop || i == _readingSegments.Count - 1)
            {
                HighlightTextBox.Clip = new RectangleGeometry(new Rect(0, segmentTop, ActualWidth, Math.Max(0, segmentBottom - segmentTop)));
                return;
            }
        }

        HighlightTextBox.Clip = null;
    }

    /// <summary>
    /// Correção pós-entrega (v1.0.142, 2026-12-26; recálculo da tarja adicionado na v1.0.152):
    /// mantém <see cref="HighlightTextBox"/> rolando EXATAMENTE junto com <see cref="PromptTextBox"/>
    /// — chamado depois de toda operação que muda a posição de rolagem (setas/roda do mouse, controle
    /// remoto, acompanhamento por voz). Sem isto, no modo "Realçar a linha atual" o texto visível
    /// dentro da tarja ficaria dessincronizado do texto por baixo, mostrando o trecho ERRADO em
    /// destaque. Desde a v1.0.152 também recalcula QUAL trecho está em destaque
    /// (<see cref="RecomputeHighlightClip"/>), porque isso agora depende da posição de rolagem (antes
    /// a faixa era fixa e não precisava recalcular a cada rolagem). Seguro chamar mesmo no modo
    /// clássico (<see cref="HighlightTextBox"/> escondida, custo irrelevante de manter sua rolagem e
    /// seu recorte em dia).
    /// </summary>
    private void SyncHighlightScroll()
    {
        HighlightTextBox.ScrollToVerticalOffset(PromptTextBox.VerticalOffset);
        RecomputeHighlightClip();
    }

    /// <summary>Sprint Controle-Remoto-TP, parte 3 (2026-11-17, pedido do usuário "o que tiver no tp precisa aparecer ali... com os controles de tp"): guardado separado do próprio <see cref="ScaleTransform"/> porque não dá pra "perguntar" pro <see cref="Transform"/> atual se ele é a identidade ou um espelho sem comparar referência — mais simples ter o bool de verdade. Lido por <see cref="IsMirrored"/>, que o <c>TeleprompterViewModel</c> expõe pro espelho da dashboard web saber se deve espelhar o texto também.</summary>
    private bool _mirrored;

    /// <summary>
    /// Correção pós-entrega (v1.0.147, 2026-12-26) — fator de ampliação (ver <see cref="SetZoom"/>),
    /// guardado pelo mesmo motivo de <see cref="_mirrored"/>: a <see cref="ScaleTransform"/> combina
    /// os dois efeitos (espelho + zoom) num só, então precisa lembrar os dois valores pra recalcular
    /// a transform inteira toda vez que QUALQUER um dos dois muda.
    /// </summary>
    private double _zoomFactor = 1.0;

    /// <summary>Espelha o texto horizontalmente (ver comentário no XAML) — liga/desliga a parte de espelho da <see cref="ScaleTransform"/> combinada do Grid raiz (ver <see cref="ApplyRootTransform"/>).</summary>
    public void SetMirror(bool mirrored)
    {
        _mirrored = mirrored;
        ApplyRootTransform();
    }

    /// <summary>Sprint Controle-Remoto-TP, parte 3 (2026-11-17) — exposto pro <c>TeleprompterViewModel</c> relatar o estado atual pro espelho da dashboard web (ver <see cref="SetMirror"/>).</summary>
    public bool IsMirrored => _mirrored;

    /// <summary>
    /// Correção pós-entrega (v1.0.147, 2026-12-26, pedido do usuário "quero ter opção de trabalhar
    /// com letras maiores... um teste é colocar porcentagem como tem em outros software (word/
    /// excel)... se aumenta a % ele amplia"): depois de uma investigação longa (v1.0.144 a v1.0.146)
    /// ficou confirmado que o WPF tem um limite de verdade pra RENDERIZAR GLIFOS muito grandes
    /// (<see cref="SetFontSize"/> alto) — o texto some silenciosamente acima de um certo tamanho, sem
    /// exceção nenhuma (confirmado: <c>crash.log</c> nem existe), e o limite fica ainda menor com
    /// "Modo invertido"/"Realçar a linha atual" ligados (cada um consome parte do mesmo limite — ver
    /// <c>arquitetura/versao-atual.md</c>, v1.0.144 a v1.0.146, pro histórico completo da
    /// investigação). Em vez de continuar tentando aumentar o FontSize real do WPF (esbarra sempre
    /// no mesmo tipo de limite, só em tamanhos diferentes), este método AMPLIA O RESULTADO JÁ
    /// DESENHADO — exatamente como o zoom do Word/Excel: o texto continua sendo desenhado por dentro
    /// num tamanho de fonte seguro (o valor normal de <see cref="SetFontSize"/>), e esta
    /// <see cref="ScaleTransform"/> amplia os PIXELS já renderizados por cima — nunca pede ao WPF pra
    /// desenhar um glifo gigante, então não tem o menor risco de esbarrar no mesmo limite de novo
    /// (é só escalar uma imagem já pronta, não redesenhar texto maior).
    /// </summary>
    public void SetZoom(double percent)
    {
        _zoomFactor = percent / 100.0;
        ApplyRootTransform();
    }

    /// <summary>
    /// Combina espelho (<see cref="_mirrored"/>) e zoom (<see cref="_zoomFactor"/>) numa ÚNICA
    /// <see cref="ScaleTransform"/> no Grid raiz — RenderTransform (não LayoutTransform): só
    /// transforma os PIXELS já desenhados, sem forçar um novo passo de layout —
    /// <c>RenderTransformOrigin="0.5,0.5"</c> (XAML) garante que espelho/zoom giram em torno do
    /// centro da janela, não do canto, então o conteúdo continua centralizado em vez de "sair" pra
    /// um lado.
    /// </summary>
    private void ApplyRootTransform()
    {
        var scaleX = _mirrored ? -_zoomFactor : _zoomFactor;
        RootGrid.RenderTransform = new ScaleTransform(scaleX, _zoomFactor);
    }

    /// <summary>Sprint Controle-Remoto-TP, parte 3 (2026-11-17) — idem, tamanho de fonte atual (ver <see cref="SetFontSize"/>), pro espelho da dashboard web escalar o texto na mesma proporção.</summary>
    public double CurrentFontSize => PromptTextBox.FontSize;

    /// <summary>
    /// Rola o texto pra trazer o caractere <paramref name="charOffset"/> (deslocamento no MESMO
    /// texto passado a <see cref="SetText"/>) até a "linha de leitura atual" (<see cref="CueLine"/>,
    /// <see cref="CueLineFraction"/> da altura da janela) — chamado pelo acompanhamento automático
    /// por voz a cada palavra casada. Scroll manual (roda do mouse/setas, ver
    /// <see cref="OnPreviewKeyDown"/>) continua funcionando livremente entre uma chamada e outra —
    /// esta chamada só define onde a voz ACHA que a leitura está agora, nunca trava a rolagem lá.
    /// </summary>
    public void SetScriptPosition(int charOffset)
    {
        var text = PromptTextBox.Text;
        if (text.Length == 0)
        {
            return;
        }

        var clampedOffset = Math.Clamp(charOffset, 0, text.Length - 1);
        Rect rect;
        try
        {
            rect = PromptTextBox.GetRectFromCharacterIndex(clampedOffset);
        }
        catch (Exception)
        {
            // GetRectFromCharacterIndex pode falhar antes do layout do TextBox estar pronto (ex.:
            // texto trocado no mesmo instante em que a janela ainda está abrindo) — ignora esta
            // chamada em vez de derrubar o programa; a próxima palavra casada tenta de novo.
            return;
        }

        var targetContentY = PromptTextBox.VerticalOffset + rect.Top;
        var desiredViewportY = PromptTextBox.ViewportHeight * CueLineFraction;
        PromptTextBox.ScrollToVerticalOffset(Math.Max(0, targetContentY - desiredViewportY));
        SyncHighlightScroll();
    }

    /// <summary>Controle manual sempre disponível — setas/Page Up/Down tratadas aqui (a própria janela, não o TextBox — ver comentário no XAML sobre Focusable="False") porque o TextBox nunca recebe foco de teclado. Chama os mesmos wrappers públicos de <see cref="StepScrollUp"/>/<see cref="StepScrollDown"/>/etc. usados pelo controle remoto (Sprint Controle-Remoto-TP, parte 3, 2026-11-17) — local (teclado) e remoto (dashboard web) sempre executam exatamente o mesmo código, nunca duas implementações da mesma ação.</summary>
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Up:
                StepScrollUp();
                e.Handled = true;
                break;
            case Key.Down:
                StepScrollDown();
                e.Handled = true;
                break;
            case Key.PageUp:
                PageScrollUp();
                e.Handled = true;
                break;
            case Key.PageDown:
                PageScrollDown();
                e.Handled = true;
                break;
            case Key.Home:
                ScrollToStart();
                e.Handled = true;
                break;
            case Key.End:
                PromptTextBox.ScrollToEnd();
                SyncHighlightScroll();
                e.Handled = true;
                break;
        }

        base.OnPreviewKeyDown(e);
    }

    /// <summary>Roda do mouse — o TextBox já rolaria sozinho, mas está com <c>Focusable="False"</c> (não recebe o evento) e, de propósito, sem VerticalScrollBarVisibility visível; trata aqui pra ficar consistente com as teclas acima.</summary>
    protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
    {
        const int linesPerNotch = 3;
        var lines = Math.Abs(e.Delta) / 120 * linesPerNotch;
        for (var i = 0; i < Math.Max(1, lines); i++)
        {
            if (e.Delta > 0)
            {
                StepScrollUp();
            }
            else
            {
                StepScrollDown();
            }
        }

        e.Handled = true;
        base.OnPreviewMouseWheel(e);
    }

    /// <summary>
    /// Sprint Controle-Remoto-TP, parte 3 (2026-11-17, pedido do usuário "ter os controles de tp
    /// [...] pesquise sobre software de tp e controles pra colocar nele pra poder controlar
    /// manual") — seis wrappers públicos que fazem exatamente o que as teclas/roda do mouse já
    /// faziam localmente (ver acima), agora também chamáveis pelo <c>TeleprompterViewModel</c> a
    /// partir de uma ação vinda da dashboard web. Nenhuma lógica nova aqui, só expõe o que o
    /// <see cref="PromptTextBox"/> (um <c>TextBox</c> comum) já sabe fazer.
    /// </summary>
    public void StepScrollUp()
    {
        PromptTextBox.LineUp();
        SyncHighlightScroll();
    }

    public void StepScrollDown()
    {
        PromptTextBox.LineDown();
        SyncHighlightScroll();
    }

    public void PageScrollUp()
    {
        PromptTextBox.PageUp();
        SyncHighlightScroll();
    }

    public void PageScrollDown()
    {
        PromptTextBox.PageDown();
        SyncHighlightScroll();
    }

    public void ScrollToStart()
    {
        PromptTextBox.ScrollToHome();
        SyncHighlightScroll();
    }

    /// <summary>
    /// Sprint Controle-Remoto-TP, parte 3 (2026-11-17) — avança (ou recua, se <paramref name="pixels"/>
    /// for negativo) a rolagem em pixels de conteúdo — usado pelo Play automático remoto
    /// (<c>TeleprompterViewModel</c>, um <see cref="System.Windows.Threading.DispatcherTimer"/>
    /// chamando isto a cada tick com um incremento pequeno, calculado a partir da velocidade
    /// escolhida). <see cref="TextBoxBase.ScrollToVerticalOffset"/> já satura sozinho nos limites
    /// (0 e o fim do conteúdo) — não precisa clamping manual aqui.
    /// </summary>
    public void AdvanceScrollByPixels(double pixels)
    {
        PromptTextBox.ScrollToVerticalOffset(PromptTextBox.VerticalOffset + pixels);
        SyncHighlightScroll();
    }

    /// <summary>
    /// Sprint Controle-Remoto-TP, parte 3 (2026-11-17) — posição de rolagem atual como fração 0..1
    /// do total rolável (0 = início, 1 = fim) — pro espelho da dashboard web saber ONDE no texto a
    /// leitura está agora, pra sincronizar sua própria barra/posição visual. Overflow zero (texto
    /// curto, cabe todo na tela) devolve 0 de propósito (nada pra rolar, "está no início" é a
    /// única resposta que faz sentido).
    /// </summary>
    public double GetScrollFraction()
    {
        var overflow = Math.Max(0, PromptTextBox.ExtentHeight - PromptTextBox.ViewportHeight);
        return overflow <= 0 ? 0 : Math.Clamp(PromptTextBox.VerticalOffset / overflow, 0, 1);
    }

    /// <summary>
    /// Sprint Controle-Remoto-TP, parte 3 (2026-11-17) — inverso de <see cref="GetScrollFraction"/>:
    /// pula direto pra uma posição 0..1 do total rolável, usado pela barra arrastável (scrubber) do
    /// controle remoto da dashboard web.
    /// </summary>
    public void SetScrollFraction(double fraction)
    {
        var overflow = Math.Max(0, PromptTextBox.ExtentHeight - PromptTextBox.ViewportHeight);
        PromptTextBox.ScrollToVerticalOffset(Math.Clamp(fraction, 0, 1) * overflow);
        SyncHighlightScroll();
    }

    /// <summary>
    /// Correção pós-entrega (v1.0.149, 2026-12-27, "sobre a tarja ficou pior, o texto ta embaixo" —
    /// depois da v1.0.148 ter feito o padding superior do texto acompanhar a tarja): <see cref="SizeChanged"/>
    /// já dispara <see cref="PositionCueLine"/> de novo depois de <see cref="PositionOnScreen"/>/
    /// <see cref="PositionOffScreen"/> mudarem o tamanho real da janela via <see cref="SetWindowPos"/> —
    /// mas, igual ao mesmo tipo de atraso de repintura investigado em <see cref="ForceRepaint"/>
    /// (renderização por software, ver <see cref="ForceSoftwareRendering"/>, parece precisar de mais
    /// de uma passagem pra assentar de verdade), é possível que o PRIMEIRO cálculo de
    /// <c>ActualHeight</c> (logo depois do <c>Show()</c>, antes da janela ainda estar no tamanho FINAL
    /// do monitor de destino) fique "grudado" visualmente, calculando um <c>bandTop</c> errado (de um
    /// tamanho de janela transitório, não o tamanho final 1920x1080 ou o que for) — o que bateria
    /// exatamente com o texto aparecendo numa posição muito mais baixa do que os 35% esperados.
    /// Reagenda <see cref="PositionCueLine"/> pro Dispatcher (prioridade Background, roda depois que o
    /// layout/resize desta chamada já foi processado) — mesmo princípio do "segundo Salvar automático"
    /// de <see cref="ViewModels.TeleprompterViewModel.RefreshWindow"/>, aplicado aqui no momento em que
    /// a janela é (re)posicionada, pra garantir que o padding do texto seja calculado com o
    /// <c>ActualHeight</c> DE VERDADE, já assentado. Investigação honesta: mais uma tentativa baseada
    /// no mesmo padrão já observado (precisa de uma segunda passagem), não uma causa confirmada.
    /// </summary>
    private void ScheduleCueLineResettle()
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            PositionCueLine();

            // Rehoma a rolagem pro início depois de recalcular o padding acima — só é seguro aqui
            // porque ScheduleCueLineResettle só é chamado por PositionOnScreen/PositionOffScreen
            // (janela sendo criada ou trocando de monitor), nunca no meio de uma leitura ao vivo.
            // Evita que uma rolagem antiga (de um padding diferente, calculado antes deste reajuste)
            // fique mostrando uma posição que não bate mais com o novo padding.
            PromptTextBox.ScrollToHome();
            HighlightTextBox.ScrollToHome();
        }));
    }

    /// <summary>
    /// Correção pós-entrega (v1.0.150, 2026-12-27, diagnóstico): as duas tentativas de correção da
    /// tarja (v1.0.148, v1.0.149) não mudaram NADA que o usuário conseguisse ver ("ficou igual, mudou
    /// nada") — em vez de arriscar mais um ajuste no cálculo sem conseguir testar numa tela de
    /// verdade, esta versão só avisa (via este evento, encaminhado pro painel Logs pelo
    /// <see cref="ViewModels.TeleprompterViewModel"/>) os números DE VERDADE usados em
    /// <see cref="PositionCueLine"/> toda vez que ela roda — <c>ActualHeight</c> da janela, o
    /// <c>bandTop</c> calculado a partir dela, e o padding superior resultante. Com esses números
    /// reais (em vez de adivinhar olhando print de tela) dá pra confirmar se o cálculo está certo ou
    /// errado, e em que momento (janela nova vs. reajuste automático) ele muda.
    /// </summary>
    public event Action<string>? Diagnostics;

    private void PositionCueLine()
    {
        var bandTop = ActualHeight * CueLineFraction;
        CueLine.Margin = new Thickness(0, bandTop, 0, 0);

        Diagnostics?.Invoke($"PositionCueLine — ActualHeight={ActualHeight:0.#} CueLineFraction={CueLineFraction} bandTop={bandTop:0.#} (padding superior do texto vai ser este valor).");

        // Correção pós-entrega (v1.0.148, 2026-12-27, pedido do usuário "a ideia é a tarja sempre
        // estar na frase que vai ser lida, então o texto tem que começar onde ela está e não no
        // topo"): antes, o padding superior das duas caixas de texto era um valor fixo pequeno (40px,
        // igual ao padding inferior) — a primeira linha do texto aparecia bem no topo da tela, longe
        // da tarja/linha de referência (fixa em CueLineFraction = 35% da altura). Pra tarja e texto
        // combinarem desde o primeiro instante (sem o apresentador precisar rolar manualmente até lá),
        // o padding superior passa a ser EXATAMENTE bandTop — a mesma posição vertical da tarja/linha
        // de referência — assim, ao voltar pro início (ScrollToHome, ver SetText/ScrollToStart), a
        // primeira linha do texto já nasce bem onde a tarja está, não no topo.
        //
        // BUG encontrado e corrigido na v1.0.158 (2026-12-29, pedido do usuário "o tp ta cortado a
        // imagem [...] restabeleça o padrão do texto na tela inteira", com vídeo real da tela física):
        // esse padding de bandTop (35% da altura, ~378px numa tela de 1080) era aplicado SEMPRE, sem
        // checar _highlightMode — inclusive no modo CLÁSSICO (padrão, Realce desligado), onde não
        // existe tarja nenhuma pra alinhar. Resultado: mesmo no clássico, a tela sempre nascia com um
        // terço vazio no topo antes do texto aparecer — exatamente o "cortado"/"não preenche a tela
        // inteira" relatado, e por isso nenhum dos três testes do usuário (desligar manual, desligar
        // Realce, reduzir a fonte de 129 pra 100) mudou nada: nenhum dos três afeta este padding.
        // Agora o padding superior só acompanha bandTop quando _highlightMode está ligado (único caso
        // em que esse alinhamento com a tarja faz sentido); no clássico, volta a ser BottomTextPadding
        // (mesmo valor do rodapé, 40px) — o comportamento de sempre, de antes da v1.0.148, com o texto
        // começando perto do topo e usando a tela inteira. CueLine.Margin (a linha de referência fina,
        // só visível no clássico) continua em bandTop de propósito — ela é só uma marca fixa de
        // referência pro apresentador, nunca precisou nascer junto com a primeira linha do texto; só a
        // TARJA (HighlightTextBox) precisa disso, porque é ela (não uma linha fina) que marca a posição
        // de leitura quando o Realce está ligado.
        var topPadding = _highlightMode ? bandTop : BottomTextPadding;

        // v1.0.159 — pedido do usuário "colocar a função de cronômetro [...] ele pega a parte inferior
        // da tela do tp e mostra o tempo, nesse momento fica menos espaço para o texto [...] o texto
        // se ajusta para caber, qd desativa o cronômetro ele volta ao normal": quando o cronômetro está
        // visível, ChronometerBar ocupa uma faixa (ChronometerHeightFraction da altura, ver
        // SetChronometerVisible) na parte de baixo da tela — o padding INFERIOR do texto cresce na
        // mesma medida, pra nenhuma linha de texto ficar desenhada atrás da faixa. Desativado
        // (_chronometerVisible = false), chronometerHeight = 0 e o padding inferior volta a ser
        // exatamente BottomTextPadding, igual a antes desta função existir.
        var chronometerHeight = _chronometerVisible ? ActualHeight * ChronometerHeightFraction : 0;
        ChronometerBar.Height = chronometerHeight;

        // v1.0.159 — FontSize do XAML (padrão, pequeno) não dá conta de um número que precisa ser lido
        // de longe — escala com a altura da própria faixa (55% dela), mesmo princípio resolução-
        // independente do resto desta função, em vez de um valor fixo em pontos.
        if (chronometerHeight > 0)
        {
            ChronometerText.FontSize = chronometerHeight * 0.55;
        }

        var bottomPadding = BottomTextPadding + chronometerHeight;
        var padding = new Thickness(HorizontalTextPadding, topPadding, HorizontalTextPadding, bottomPadding);
        PromptTextBox.Padding = padding;
        HighlightTextBox.Padding = padding;

        // Correção pós-entrega (v1.0.142, 2026-12-26): mesmos dois gatilhos que já reposicionavam
        // CueLine (SizeChanged/Loaded, ver construtor) também precisam recalcular a faixa de destaque
        // — ela depende de ActualHeight, igual à linha de referência fina que substitui.
        RecomputeHighlightClip();
    }

    /// <summary>
    /// Sprint Teleprompter-NDI (2026-11-17): renderiza <see cref="RootGrid"/> (texto, rolagem,
    /// espelho — exatamente o que já está desenhado agora, numa tela física ou escondida, ver
    /// <see cref="PositionOffScreen"/>) pra um quadro UYVY, pronto pra <c>Ndi.NdiSender.SendFrame</c>.
    /// Chamado pelo <see cref="ViewModels.TeleprompterViewModel"/> de dentro de um
    /// <see cref="System.Windows.Threading.DispatcherTimer"/> — PRECISA rodar na UI thread
    /// (<see cref="RenderTargetBitmap.Render"/> é uma operação WPF normal, mesmo contrato de
    /// qualquer acesso à árvore visual). Usa o tamanho ATUAL da janela
    /// (<see cref="FrameworkElement.ActualWidth"/>/<c>ActualHeight</c>) — reflete tanto o canvas fixo
    /// 1920x1080 de <see cref="PositionOffScreen"/> quanto a resolução real de
    /// <see cref="PositionOnScreen"/>, sem precisar saber qual dos dois está em uso.
    ///
    /// Falha honesta: antes do primeiro layout (<see cref="ActualWidth"/>/<c>ActualHeight</c> ainda
    /// zero) ou qualquer problema de renderização (ex.: janela sendo fechada no mesmo instante deste
    /// tick do timer), retorna nulo — quem chama só pula este quadro, nunca derruba o Teleprompter
    /// nem o timer.
    /// </summary>
    public (byte[] Uyvy, int Width, int Height)? RenderToUyvy()
    {
        var width = (int)Math.Round(ActualWidth);
        var height = (int)Math.Round(ActualHeight);

        if (width <= 0 || height <= 0)
        {
            return null;
        }

        try
        {
            var renderTarget = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            renderTarget.Render(RootGrid);

            var strideBytes = width * 4;
            var bgra = new byte[height * strideBytes];
            renderTarget.CopyPixels(bgra, strideBytes, 0);

            var uyvy = UyvyBgraConverter.ConvertFromBgra32(bgra, width, height);
            var evenWidth = width - (width % 2); // mesmo arredondamento de ConvertFromBgra32 — largura REAL do buffer UYVY devolvido.

            return (uyvy, evenWidth, height);
        }
        catch (Exception)
        {
            return null;
        }
    }
}
