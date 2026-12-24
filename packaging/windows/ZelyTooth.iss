; Installeur Windows de ZelyTooth (Inno Setup 6).
; iscc /DAppVersion=x.y.z /DSourceDir=<publication> /DOutputDir=<sortie> ZelyTooth.iss  (voir scripts/package-windows.ps1)
; Installation pour l'utilisateur courant, sans droits administrateur.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\..\artifacts\publish"
#endif
#ifndef OutputDir
  #define OutputDir "..\..\artifacts"
#endif

#define AppName "ZelyTooth"
#define AppExe "ZelyTooth.exe"
#define AppPublisher "PrimeSyntax"

[Setup]
AppId={{B7D2E5A1-4C3F-4E8A-9B61-2F7A0C9D8E14}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
VersionInfoVersion={#AppVersion}
VersionInfoCompany={#AppPublisher}
VersionInfoProductName={#AppName}
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
DisableDirPage=yes
DisableReadyPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
OutputDir={#OutputDir}
OutputBaseFilename=ZelyTooth-Windows-x64-Setup
SetupIconFile=..\..\assets\zelytooth.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
WizardStyle=modern
Compression=lzma2/ultra64
SolidCompression=yes
CloseApplications=force
RestartApplications=no
UsePreviousTasks=yes
; L'ancien dossier « Relais » (avant le renommage) n'est pas repris.
UsePreviousAppDir=no

[Languages]
Name: "fr"; MessagesFile: "compiler:Languages\French.isl"

[CustomMessages]
fr.TaskAutostart=Lancer ZelyTooth avec Windows
fr.GroupOptions=Options :

[Tasks]
Name: "autostart"; Description: "{cm:TaskAutostart}"; GroupDescription: "{cm:GroupOptions}"
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[InstallDelete]
; Ancien nom du logiciel (Relais 0.1.0) : remplacé par ZelyTooth.
Type: filesandordirs; Name: "{autopf}\Relais"
Type: files; Name: "{autoprograms}\Relais.lnk"
Type: files; Name: "{autodesktop}\Relais.lnk"

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
; Démarrage discret dans la zone de notification. Ensuite, c'est l'interrupteur de l'application qui décide.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "ZelyTooth"; ValueData: """{app}\{#AppExe}"" --tray"; Tasks: autostart

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent
; Mise à jour automatique (installation silencieuse) : ZelyTooth revient tout seul, fenêtre rouverte si elle était ouverte (/SHOW).
Filename: "{app}\{#AppExe}"; Parameters: "--tray"; Flags: nowait; Check: SilentTray
Filename: "{app}\{#AppExe}"; Flags: nowait; Check: SilentShow

[UninstallRun]
Filename: "{sys}\taskkill.exe"; Parameters: "/f /im {#AppExe}"; Flags: runhidden; RunOnceId: "KillApp"

[Code]
function SilentShow: Boolean;
begin
  Result := WizardSilent and (Pos('/SHOW', Uppercase(GetCmdTail)) > 0);
end;

function SilentTray: Boolean;
begin
  Result := WizardSilent and not SilentShow;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
begin
  // Ancienne version (Relais) encore ouverte : on la ferme et on retire son démarrage automatique.
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/f /im Relais.exe', '', SW_HIDE, ewWaitUntilTerminated, Code);
  RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'Relais');
  Result := '';
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  // Sans la tâche « autostart », on retire une ancienne entrée (par exemple celle d'une version de test).
  if (CurStep = ssPostInstall) and (not WizardIsTaskSelected('autostart')) then
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'ZelyTooth');
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'ZelyTooth');
end;
