using CartucheiraVideo.SystemHost;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection;

// Sprint Separação-Sistema-Player (2026-12-07): ponto de entrada do Serviço do Windows novo — ver
// comentário completo no .csproj e em arquitetura/separacao-sistema-roteiro.md. UseWindowsService()
// é a API oficial da Microsoft (Microsoft.Extensions.Hosting.WindowsServices) que faz este mesmo
// executável funcionar tanto instalado como Serviço (iniciado pelo SCM, sem desktop/console
// nenhum — ApplicationName vira o nome do Serviço no `sc create`/Gerenciador de Serviços) quanto
// rodado direto de um console comum (útil pra testar sem precisar instalar/desinstalar o Serviço a
// cada mudança) — nos dois casos quem realmente faz o trabalho é o mesmo SystemHostWorker
// (BackgroundService), registrado abaixo como Hosted Service.
var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddWindowsService(options =>
{
    options.ServiceName = "CartucheiraVideo.SystemHost";
});

builder.Services.AddHostedService<SystemHostWorker>();

// Sprint Separação-Sistema-Player (2026-12-07): logging padrão do Microsoft.Extensions.Hosting já
// inclui um provider de Event Log quando detecta que está rodando como Serviço do Windows (via
// AddWindowsService acima) — suficiente pra esta primeira entrega; nenhum provider de arquivo
// próprio foi escrito (diferente do Logs em memória da Cartucheira desktop, MainViewModel.SetStatus)
// porque não há nenhuma tela pra mostrar isso ao vivo num Serviço sem janela — o LEIA-ME desta
// entrega documenta onde olhar (Visualizador de Eventos do Windows) se o Serviço não subir.
var host = builder.Build();
host.Run();
