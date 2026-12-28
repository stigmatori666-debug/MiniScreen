; Установщик для текущего пользователя, без прав администратора. Темы и настройки лежат в
; %APPDATA%\MiniScreen и при обновлении и удалении не трогаются.
#ifndef Version
  #define Version "0.0.0"
#endif

[Setup]
AppId={{7C1E9B5A-3B0D-4C55-9C7E-6D2B5E0A9F41}
AppName=Мини-PC Монитор
AppVersion={#Version}
DefaultDirName={localappdata}\Programs\MiniScreen
DefaultGroupName=Мини-PC Монитор
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\out
OutputBaseFilename=MiniScreenSetup
SetupIconFile=..\web\favicon.ico
UninstallDisplayIcon={app}\MiniScreen.exe
Compression=lzma2
SolidCompression=yes
CloseApplications=force
RestartApplications=no

[Files]
Source: "..\out\app\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion
; Копия установщика для отката.
Source: "{srcexe}"; DestDir: "{userappdata}\MiniScreen\data\updates"; DestName: "{#Version}.exe"; Flags: external ignoreversion; Check: NotFromStore

[InstallDelete]
Type: filesandordirs; Name: "{app}\web"

[Icons]
Name: "{group}\Мини-PC Монитор"; Filename: "{app}\MiniScreen.exe"
Name: "{userdesktop}\Мини-PC Монитор"; Filename: "{app}\MiniScreen.exe"

[Registry]
; Запись автозапуска создаёт сама программа по галочке; при удалении убираем.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "MiniScreen"; Flags: dontcreatekey uninsdeletevalue

[Run]
Filename: "{app}\MiniScreen.exe"; Parameters: "--tray --restarted"; Flags: nowait; Check: WizardSilent
Filename: "{app}\MiniScreen.exe"; Description: "Запустить"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{app}\MiniScreen.exe"; Parameters: "--claude-disconnect"; Flags: runhidden; RunOnceId: "claude"
Filename: "{sys}\taskkill.exe"; Parameters: "/f /im MiniScreen.exe"; Flags: runhidden; RunOnceId: "stop"

[Code]
{ При откате установщик уже лежит в этой папке: копировать его на себя нельзя. }
function NotFromStore: Boolean;
begin
  Result := CompareText(ExpandConstant('{srcexe}'), ExpandConstant('{userappdata}\MiniScreen\data\updates\{#Version}.exe')) <> 0;
end;
