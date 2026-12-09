; Script do Inno Setup para gerar o instalador (Setup.exe) do CartucheiraVideo.
; Compilado automaticamente pelo GitHub Actions (.github/workflows/build-installer.yml)
; a partir da pasta "publish" gerada pelo "dotnet publish".
;
; AJUSTE o nome do .exe principal (MyAppExeName) se o executÃ¡vel gerado tiver outro nome
; (normalmente Ã© "CartucheiraVideo.exe" ou "CartucheiraVideo.exe" â€”
;  confira dentro da pasta "publish" depois do primeiro build).

#define MyAppName "Cartucheira VÃ­deo"
#define MyAppExeName "CartucheiraVideo.exe"
#define MyAppPublisher "Metropolitana"
#define MyPublishDir "publish"

; Sprint Separacao-Sistema-Player (2026-12-07): segundo executavel da solucao, o Servico do Windows
; que hospeda a Programacao (login/usuarios/Playlist de video/Vinhetas/Trilhas) independente da
; Cartucheira estar aberta ou nao - ver arquitetura/separacao-sistema-roteiro.md. Publicado numa
; pasta separada pelo workflow do GitHub Actions (build-installer.yml) e instalado dentro de uma
; subpasta propria ({app}\SystemHost) para nao se misturar com os arquivos do player.
#define MySystemHostExeName "CartucheiraVideo.SystemHost.exe"
#define MySystemHostPublishDir "publish-systemhost"
#define MySystemHostServiceName "CartucheiraVideoSystemHost"

[Setup]
AppName={#MyAppName}
AppVersion=1.0
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\CartucheiraVideo
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
OutputDir=Output
OutputBaseFilename=CartucheiraVideo-Setup
Compression=lzma
SolidCompression=yes
ArchitecturesAllowed=x64
ArchitecturesInstallIn64BitMode=x64
WizardStyle=modern

[Languages]
Name: "brazilianportuguese"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"

[Tasks]
Name: "desktopicon"; Description: "Criar Ã­cone na Ã¡rea de trabalho"; GroupDescription: "Ãcones adicionais:"

[Files]
Source: "{#MyPublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
; Sprint Separacao-Sistema-Player (2026-12-07): publicado pelo workflow do GitHub Actions numa pasta
; de saida separada ("dotnet publish" do CartucheiraVideo.SystemHost.csproj) - ver build-installer.yml.
Source: "{#MySystemHostPublishDir}\*"; DestDir: "{app}\SystemHost"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
; Sprint Separacao-Sistema-Player (2026-12-07): registra o Servico do Windows do SystemHost. O
; primeiro passo (parar/remover uma instalacao anterior do servico) roda dentro de um "cmd /c ... &
; exit /b 0" para nunca falhar a instalacao por conta disso - numa instalacao nova (sem servico
; ainda cadastrado), "sc stop"/"sc delete" sempre devolvem erro, que e esperado e inofensivo aqui.
Filename: "{sys}\cmd.exe"; Parameters: "/c sc.exe stop {#MySystemHostServiceName} >nul 2>&1 & sc.exe delete {#MySystemHostServiceName} >nul 2>&1 & exit /b 0"; Flags: runhidden; StatusMsg: "Removendo versao anterior do servico Sistema (Programacao)..."
Filename: "{sys}\sc.exe"; Parameters: "create {#MySystemHostServiceName} binPath= ""{app}\SystemHost\{#MySystemHostExeName}"" start= auto DisplayName= ""Cartucheira Video - Sistema (Programacao)"""; Flags: runhidden; StatusMsg: "Instalando o servico Sistema (Programacao)..."
Filename: "{sys}\sc.exe"; Parameters: "description {#MySystemHostServiceName} ""Hospeda a dashboard web de Programacao (Playlist/Usuarios/Vinhetas/Trilhas) da Cartucheira Video, independente do player (Cartucheira) estar aberto ou nao."""; Flags: runhidden
Filename: "{sys}\sc.exe"; Parameters: "start {#MySystemHostServiceName}"; Flags: runhidden; StatusMsg: "Iniciando o servico Sistema (Programacao)..."
Filename: "{app}\{#MyAppExeName}"; Description: "Abrir Cartucheira VÃ­deo"; Flags: nowait postinstall skipifsilent

[UninstallRun]
; Sprint Separacao-Sistema-Player (2026-12-07): remove o Servico do Windows na desinstalacao -
; mesmo cuidado do "exit /b 0" do [Run] acima, para a desinstalacao nunca travar por causa disso
; (ex.: servico ja parado/removido manualmente antes).
Filename: "{sys}\cmd.exe"; Parameters: "/c sc.exe stop {#MySystemHostServiceName} >nul 2>&1 & sc.exe delete {#MySystemHostServiceName} >nul 2>&1 & exit /b 0"; Flags: runhidden
