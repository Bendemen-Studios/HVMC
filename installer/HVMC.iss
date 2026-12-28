#define MyAppName "HVMC School Launcher"
#define MyAppPublisher "Bendemen Studios"
#define MyAppExeName "HVMC.exe"

#ifndef AppVersion
  #define AppVersion "0.0"
#endif

[Setup]
AppId={{B8D7F3B7-3E67-4A62-A3A7-0D8F0F5B7E31}
AppName={#MyAppName}
AppVersion={#AppVersion}
AppVerName={#MyAppName} {#AppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={localappdata}\Bendemen\HVMC\App
DefaultGroupName={#MyAppName}
OutputDir=..\artifacts\HVMC
OutputBaseFilename=HVMC-Setup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesInstallIn64BitMode=x64
ArchitecturesAllowed=x64
PrivilegesRequired=lowest
DisableProgramGroupPage=yes
UninstallDisplayIcon={app}\{#MyAppExeName}
SetupIconFile=..\launcher\hvmc.ico
CloseApplications=force
CloseApplicationsFilter=HVMC.exe,HVMC.UpdateAgent.exe
RestartApplications=no
; Do not queue replacements at Windows restart: a queued stale binary can undo a newer update.
; The installer must be able to update HVMC.exe even when the previous launcher
; instance is still running. Restart Manager force-closes the old instance first.

[Files]
Source: "..\artifacts\HVMCLauncher\HVMC.exe"; DestDir: "{app}"
Source: "..\artifacts\UpdateAgent\HVMC.UpdateAgent.exe"; DestDir: "{app}"

[Registry]
; Per-user background updater, started automatically at Windows logon.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "HVMC Update Agent"; ValueData: """{app}\HVMC.UpdateAgent.exe"" --target ""{app}\HVMC.exe"""; Flags: uninsdeletevalue

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; Tasks: desktopicon

[Tasks]
Name: "desktopicon"; Description: "Maak een snelkoppeling op het bureaublad"; GroupDescription: "Snelkoppelingen:"; Flags: unchecked

[Run]
Filename: "{app}\HVMC.UpdateAgent.exe"; Parameters: "--target ""{app}\HVMC.exe"""; Flags: runhidden nowait
Filename: "{app}\{#MyAppExeName}"; Description: "HVMC School Launcher starten"; Flags: nowait postinstall skipifsilent


[Code]
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
begin
  Result := '';

  { Stop the old background agent first so it cannot change the launcher
    during installation or keep its own executable locked. }
  Exec(
    ExpandConstant('{sys}\taskkill.exe'),
    '/F /IM "HVMC.UpdateAgent.exe"',
    '',
    SW_HIDE,
    ewWaitUntilTerminated,
    ResultCode
  );

  { Explicitly close an already-running HVMC launcher before the executable
    is replaced. This prevents ERROR_SHARING_VIOLATION / code 5 on machines
    where Windows Restart Manager cannot close the WPF process. }
  Exec(
    ExpandConstant('{sys}\taskkill.exe'),
    '/F /T /IM "HVMC.exe"',
    '',
    SW_HIDE,
    ewWaitUntilTerminated,
    ResultCode
  );

  { Give Windows/antivirus a moment to release the executable handle. }
  Sleep(750);
end;

