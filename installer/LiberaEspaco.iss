; Instalador do LiberaEspaço (Inno Setup 6).
; Compilar: ..\build-release.ps1 (publica o exe, compila este script e gera o zip portable)
;           ou ISCC.exe LiberaEspaco.iss /DMyAppVersion=1.0.0
; Instala por usuário (sem UAC) em %LOCALAPPDATA%\Programs\LiberaEspaco; o usuário pode escolher "para todos" no diálogo.
; O próprio aplicativo pede elevação ao abrir (precisa de administrador para remover chaves HKLM, serviços etc.).

#ifndef MyAppVersion
  #define MyAppVersion "1.0.0"
#endif
#define MyAppName "LiberaEspaço"
#define MyAppExeName "LiberaEspaco.exe"
#define MyAppPublisher "MrKitanoX"
#define MyAppURL "https://github.com/MrKitanoX/libera-espaco"
#define SourceDir "..\publish"

[Setup]
AppId={{B7E3C2A4-6F1D-4E8B-9A5C-3D2F7E1A9C44}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppSupportURL={#MyAppURL}
AppUpdatesURL={#MyAppURL}
VersionInfoVersion={#MyAppVersion}
VersionInfoCompany={#MyAppPublisher}
VersionInfoCopyright=© 2026 {#MyAppPublisher}
AppCopyright=© 2026 {#MyAppPublisher}
DefaultDirName={autopf}\LiberaEspaco
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
OutputDir=output
OutputBaseFilename=LiberaEspaco-Setup-{#MyAppVersion}
SetupIconFile=..\app.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
Compression=lzma2/ultra64
SolidCompression=yes
LZMAUseSeparateProcess=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
WizardStyle=modern
ShowLanguageDialog=no
CloseApplications=yes
RestartApplications=no
MinVersion=10.0

[Languages]
; o idioma segue o do Windows: português no Windows em português; nos demais, o primeiro da lista (inglês)
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "brazilianportuguese"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"

[CustomMessages]
brazilianportuguese.DesktopIcon=Criar atalho na área de trabalho
brazilianportuguese.LaunchNow=Abrir o {#MyAppName} agora
brazilianportuguese.Options=Opções:
brazilianportuguese.RemoveData=Remover também os logs e os backups de registro (%LOCALAPPDATA%\LiberaEspaco)?%n%nOs backups .reg permitem restaurar chaves apagadas pelo programa.
english.DesktopIcon=Create a desktop shortcut
english.LaunchNow=Open {#MyAppName} now
english.Options=Options:
english.RemoveData=Also remove the logs and registry backups (%LOCALAPPDATA%\LiberaEspaco)?%n%nThe .reg backups let you restore keys deleted by the program.

[Tasks]
Name: "desktopicon"; Description: "{cm:DesktopIcon}"; GroupDescription: "{cm:Options}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\{#MyAppExeName}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchNow}"; Flags: nowait postinstall skipifsilent shellexec

; tarefas do Windows criadas pelo programa: sem ele, só dariam erro
[UninstallRun]
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /TN ""\LiberaEspaco\Limpeza automatica"" /F"; Flags: runhidden; RunOnceId: "DelCleanTask"
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /TN ""\LiberaEspaco\Conferir discos"" /F"; Flags: runhidden; RunOnceId: "DelDiskTask"

[UninstallDelete]
Type: filesandordirs; Name: "{app}"

[Code]
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: string;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    DataDir := ExpandConstant('{localappdata}\LiberaEspaco');
    if DirExists(DataDir) then
    begin
      if UninstallSilent or (MsgBox(CustomMessage('RemoveData'), mbConfirmation, MB_YESNO) = IDYES) then
        DelTree(DataDir, True, True, True);
    end;
  end;
end;
