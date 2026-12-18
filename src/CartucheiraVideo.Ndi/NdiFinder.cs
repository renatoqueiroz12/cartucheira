using System.Runtime.InteropServices;

namespace CartucheiraVideo.Ndi;

/// <summary>
/// Descoberta de fontes NDI na rede — Sprint Vídeos-Painel/NDI-receptor (2026-12-18, pedido do
/// usuário: "o principal e fonte NDI", e decisão confirmada por AskUserQuestion numa sprint
/// anterior: o nome da fonte NDI tem que vir de uma lista detectada ao vivo na rede, nunca digitado
/// manualmente). Esta classe é deliberadamente o PRIMEIRO passo da recepção de NDI — só descoberta
/// (lista de nomes), nenhuma captura de quadro de vídeo/áudio ainda (isso é <c>NdiReceiver</c>,
/// planejado mas não construído nesta sprint, ver roteiro do projeto). Escolhida como ponto de
/// partida por ser o pedaço de MENOR risco de toda a superfície de recepção NDI: só cria/destrói um
/// "finder" e lê uma lista de nomes, sem nenhum buffer de quadro nem thread de captura contínua —
/// nenhuma das classes de bug que já causaram os ~10 crashes documentados em NdiSender/
/// PlaybackEngine (lifetime de buffer assíncrono, threads concorrentes escrevendo no mesmo array,
/// etc.) se aplica aqui.
///
/// API de UM MÉTODO SÓ, síncrono, sem estado (cria o finder, espera, lê, destrói, tudo dentro da
/// mesma chamada) — de propósito, em vez de um <c>NdiFinder</c> de vida longa (IDisposable, como
/// <see cref="NdiSender"/>) que o chamador precisaria lembrar de descartar. Descoberta de fontes é
/// uma ação pontual (botão "Buscar fontes NDI" no dashboard/configurações, não um fluxo contínuo
/// como envio/recepção de quadro) — o padrão mais simples aqui é também o mais seguro: não há
/// instância pra vazar se o chamador esquecer de chamar Dispose.
/// </summary>
public static class NdiFinder
{
    /// <summary>
    /// Busca fontes NDI visíveis na rede agora. Nunca lança — qualquer falha (Runtime indisponível,
    /// DLL sem a função de find por ser uma versão antiga da SDK, etc.) devolve uma lista vazia,
    /// mesma filosofia "funcionalidade opcional nunca derruba o programa" de <see cref="NdiRuntime.Initialize"/>.
    /// </summary>
    /// <param name="timeoutMs">
    /// Quanto esperar (em milissegundos) a sondagem de rede da própria SDK antes de ler a lista —
    /// chamar <see cref="NativeMethods.NDIlib_find_get_current_sources"/> sem esperar nada quase
    /// sempre devolve uma lista vazia/incompleta (a sondagem de rede real ainda não terminou),
    /// comportamento documentado da NDI SDK. 2000ms (padrão) é o mesmo valor usado por exemplos
    /// oficiais da SDK para uma primeira sondagem; o chamador pode aumentar numa rede mais lenta.
    /// </param>
    public static IReadOnlyList<string> FindSources(int timeoutMs = 2000)
    {
        if (!NdiRuntime.IsAvailable)
        {
            return Array.Empty<string>();
        }

        var createSettings = new NDIlib_find_create_t
        {
            // Verdadeiro = inclui fontes NDI emitidas pela própria máquina (ex.: os Decks/Vídeos
            // deste mesmo processo) na lista — útil pra teste local, mesmo valor usado pelo NDI
            // Studio Monitor oficial por padrão.
            show_local_sources = true,
            p_groups = IntPtr.Zero,
            p_extra_ips = IntPtr.Zero,
        };

        IntPtr instance;
        try
        {
            instance = NativeMethods.NDIlib_find_create_v2(ref createSettings);
        }
        catch (DllNotFoundException)
        {
            // Mesma defesa de NdiRuntime.Initialize — não deveria acontecer se IsAvailable já é
            // verdadeiro (a DLL já foi carregada com sucesso), mas mantido por segurança.
            return Array.Empty<string>();
        }
        catch (EntryPointNotFoundException)
        {
            // DLL encontrada, mas de uma versão da SDK sem a API de find — improvável, mas seguro
            // (mesma defesa já usada em NdiRuntime.Initialize pra NDIlib_initialize).
            return Array.Empty<string>();
        }

        if (instance == IntPtr.Zero)
        {
            return Array.Empty<string>();
        }

        try
        {
            NativeMethods.NDIlib_find_wait_for_sources(instance, (uint)Math.Max(0, timeoutMs));

            var sourcesPtr = NativeMethods.NDIlib_find_get_current_sources(instance, out var sourceCount);
            if (sourcesPtr == IntPtr.Zero || sourceCount == 0)
            {
                return Array.Empty<string>();
            }

            var structSize = Marshal.SizeOf<NDIlib_source_t>();
            var names = new List<string>((int)sourceCount);

            for (var i = 0; i < sourceCount; i++)
            {
                var current = Marshal.PtrToStructure<NDIlib_source_t>(sourcesPtr + i * structSize);
                var name = current.p_ndi_name == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(current.p_ndi_name);
                if (!string.IsNullOrWhiteSpace(name))
                {
                    names.Add(name);
                }
            }

            return names;
        }
        finally
        {
            // Destruir o finder invalida sourcesPtr/os ponteiros de nome dentro dele — por isso toda
            // cópia pra string gerenciada acontece ANTES deste finally, nunca depois.
            NativeMethods.NDIlib_find_destroy(instance);
        }
    }
}
