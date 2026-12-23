namespace CartucheiraVideo.Ndi;

/// <summary>
/// Correção pós-entrega (v1.0.137, 2026-12-23): qualidade de recepção pedida a um
/// <see cref="NdiReceiver"/> — vocabulário PÚBLICO e genérico, deliberadamente SEM expor o enum cru
/// da SDK (<c>NDIlib_recv_bandwidth_e</c>, <c>internal</c> a este projeto) pra fora — mesmo princípio
/// já seguido por <see cref="NdiReceiverFrameReadyEventArgs"/> (só campos primitivos) e documentado na
/// classe <see cref="NdiReceiver"/>: quem está do lado de fora (<c>Presentation</c>) nunca precisa
/// falar o vocabulário cru da SDK.
///
/// Motivação: depois de pesquisar a documentação oficial da NDI SDK sobre como acelerar a conexão a
/// uma fonte NDI (resposta a uma queixa real do usuário comparando com o Resolume), ficou confirmado
/// que <c>NDIlib_recv_set_bandwidth</c> — a forma "certa", de trocar a banda de um receptor JÁ
/// conectado sem recriar nada — exige um Vendor ID especial da própria NDI/Vizrt (processo externo,
/// de negócio, fora do alcance de só escrever código). Sem esse Vendor ID, a alternativa oficial
/// documentada (válida desde antes da NDI 6.1, sem exigir cadastro nenhum) é manter DOIS receptores
/// separados pra mesma fonte: um em banda baixa (<see cref="Preview"/>), mantido conectado o tempo
/// todo só pra deixar a fonte "conhecida"/"aquecida" pro processo, e outro em banda alta
/// (<see cref="Program"/>), criado só na hora de ir ao ar de verdade. Gasta mais rede/CPU que uma
/// única conexão dinâmica teria gasto, mas MUITO menos do que manter a fonte inteira em banda alta o
/// tempo todo (tentativa anterior, v1.0.135, revertida na v1.0.136 por não ajudar e correlacionar com
/// uma regressão real na descoberta de fontes da dashboard).
///
/// IMPORTANTE, honestidade registrada: a documentação oficial da NDI SDK NÃO confirma que manter uma
/// conexão em <see cref="Preview"/> torna a conexão SEGUINTE em <see cref="Program"/> pra MESMA fonte
/// mais rápida — não existe nenhum mecanismo de cache documentado entre duas conexões separadas,
/// mesmo pra mesma fonte. Esta é uma aposta razoável (a fonte já estar "conhecida" pelo processo, a
/// rota de rede já resolvida, etc.) mas NÃO confirmada — tratada como experimento, não solução
/// garantida.
/// </summary>
public enum NdiReceiverQuality
{
    /// <summary>Qualidade de programa/saída de verdade — quadro completo, usado pra alimentar o canal de saída (NDI-out/Telas). Único modo usado por este projeto até a v1.0.136.</summary>
    Program,

    /// <summary>Qualidade de pré-visualização/banda baixa — usado só pra manter uma conexão "aquecida" com uma fonte em segundo plano (ver <see cref="NdiReceiverQuality"/>), nunca pra alimentar a saída de verdade.</summary>
    Preview
}
