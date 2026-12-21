namespace CartucheiraVideo.Ndi;

/// <summary>
/// Sprint NDI-Receptor (2026-12-20) — um quadro de vídeo recebido ao vivo de uma fonte NDI externa,
/// pronto pra ser consumido. Mesmo formato/filosofia de <c>Engine.EngineFrameReadyEventArgs</c>
/// (disparado pelo <see cref="NdiSender"/>/<c>PlaybackEngine</c> do lado de ENVIO) — só não é o
/// mesmo tipo porque <c>CartucheiraVideo.Ndi</c> não referencia <c>CartucheiraVideo.Engine</c> de
/// propósito (ver comentário do .csproj deste projeto). Quem traduz um pro outro é a Presentation
/// (<c>DeckViewModel.FeedExternalVideoFrame</c>), que já referencia os dois.
///
/// CONTRATO DE LIFETIME (crítico, igual ao do lado de envio): <see cref="Data"/> só é válido
/// DURANTE o handler deste evento — <see cref="NdiReceiver"/> só chama
/// <c>NDIlib_recv_free_video_v2</c> (devolvendo a memória pra SDK) depois do handler retornar, mas
/// quem ouve este evento nunca deve guardar o ponteiro além do próprio handler.
/// </summary>
public sealed class NdiReceiverFrameReadyEventArgs : EventArgs
{
    public NdiReceiverFrameReadyEventArgs(IntPtr data, int width, int height, int strideBytes)
    {
        Data = data;
        Width = width;
        Height = height;
        StrideBytes = strideBytes;
    }

    /// <summary>
    /// Ponteiro pro buffer de vídeo recebido — formato BGRA32/BGRX32 (4 bytes/pixel, ordem
    /// B,G,R,X-ou-A; ver <see cref="NDIlib_recv_color_format_e"/>, correção pós-entrega v1.0.128),
    /// NUNCA UYVY, válido só durante o handler deste evento.
    /// </summary>
    public IntPtr Data { get; }

    public int Width { get; }

    public int Height { get; }

    /// <summary>Bytes por linha, devolvido pela própria SDK pra cada quadro (pode variar entre quadros de fontes que mudam de resolução — diferente do lado de envio, que é sempre 1920x1080 fixo).</summary>
    public int StrideBytes { get; }
}
