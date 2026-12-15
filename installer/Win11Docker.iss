; Inno Setup script for Win11 Docker. Build it with build-installer.ps1 next to it, which publishes
; the self-contained exe and passes its path and the version in:
;   ISCC.exe /DAppVersion=0.4.0 /DSourceExe=<path to Win11Docker.exe> Win11Docker.iss
;
; Installs for the current user only (no admin prompt), into %LocalAppData%\Programs\Win11 Docker.

#ifndef AppVersion
  #error Pass /DAppVersion=<version>
#endif
#ifndef SourceExe
  #error Pass /DSourceExe=<path to the self-contained Win11Docker.exe>
#endif
#ifndef OutputDir
  #define OutputDir "Output"
#endif

#define AppName "Win11 Docker"
#define AppExe "Win11Docker.exe"
#define AppUrl "https://github.com/morganbanet/win11-docker"

[Setup]
AppId={{918BBB08-E6C4-4747-9273-B1A5C49EDAAC}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppName}
AppPublisherURL={#AppUrl}
AppSupportURL={#AppUrl}/issues
AppUpdatesURL={#AppUrl}/releases
VersionInfoVersion={#AppVersion}
VersionInfoProductName={#AppName}
VersionInfoDescription={#AppName} Setup
PrivilegesRequired=lowest
DefaultDirName={autopf}\{#AppName}
DisableProgramGroupPage=yes
DisableDirPage=auto
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; Windows 11
MinVersion=10.0.22000
WizardStyle=modern
SetupIconFile=..\src\Win11Docker\app.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
Compression=lzma2/max
SolidCompression=yes
OutputDir={#OutputDir}
OutputBaseFilename=Win11Docker-v{#AppVersion}-win-x64-setup
; The running app is asked to quit (and restore the taskbar) in PrepareToInstall below; this is
; only a fallback for anything else holding the files.
CloseApplications=yes
RestartApplications=no

[Tasks]
Name: startup; Description: "Start {#AppName} when I sign in"

[Files]
Source: "{#SourceExe}"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"

[Registry]
; The same value the app's own "Start with Windows" setting writes. Removed on uninstall by the
; code below, only if it still points at this copy.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; \
  ValueName: "Win11Docker"; ValueData: """{app}\{#AppExe}"""; Tasks: startup

[Run]
Filename: "{app}\{#AppExe}"; Description: "Start {#AppName} now"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; Logs and the copies of the appearance component. A copy still loaded in Explorer or the
; notification host cannot be deleted until they restart; it is left behind, switched off.
Type: filesandordirs; Name: "{localappdata}\Win11Docker"

[Code]
const
  EVENT_MODIFY_STATE = $0002;
  SYNCHRONIZE = $00100000;
  WAIT_OBJECT_0 = 0;
  WAIT_ABANDONED = $80;
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  RunValue = 'Win11Docker';

function OpenEvent(Access: Cardinal; Inherit: Integer; Name: String): THandle;
  external 'OpenEventW@kernel32.dll stdcall';
function SetEvent(Handle: THandle): Integer;
  external 'SetEvent@kernel32.dll stdcall';
function OpenMutex(Access: Cardinal; Inherit: Integer; Name: String): THandle;
  external 'OpenMutexW@kernel32.dll stdcall';
function ReleaseMutex(Handle: THandle): Integer;
  external 'ReleaseMutex@kernel32.dll stdcall';
function WaitForSingleObject(Handle: THandle; Milliseconds: Cardinal): Cardinal;
  external 'WaitForSingleObject@kernel32.dll stdcall';
function CloseHandle(Handle: THandle): Integer;
  external 'CloseHandle@kernel32.dll stdcall';

{ Asks a running Win11 Docker (from anywhere) to quit, the same way --restore does. On a clean
  exit it puts the taskbar, notifications and sounds back itself. Waits until it has gone. }
procedure QuitRunningApp();
var
  QuitEvent, Instance: THandle;
  Wait: Cardinal;
  Finished: Boolean;
  ResultCode: Integer;
begin
  QuitEvent := OpenEvent(EVENT_MODIFY_STATE, 0, 'Local\Win11Docker.Quit');
  if QuitEvent <> 0 then
  begin
    SetEvent(QuitEvent);
    CloseHandle(QuitEvent);
  end;

  { Free means no Win11 Docker is running: none ever was, or it has put everything back and let
    go of the instance lock. }
  Finished := True;
  Instance := OpenMutex(SYNCHRONIZE, 0, 'Local\Win11Docker.Instance');
  if Instance <> 0 then
  begin
    Wait := WaitForSingleObject(Instance, 10000);
    if (Wait = WAIT_OBJECT_0) or (Wait = WAIT_ABANDONED) then
      ReleaseMutex(Instance)
    else
      Finished := False;
    CloseHandle(Instance);
  end;
  if not Finished then
    exit;

  { Its crash watchdog (a second copy of the exe) ends right after a clean exit. }
  if QuitEvent <> 0 then
    Sleep(1500);
  { Nothing is left for any copy still there to do. Version 0.4.0 could stay running after
    quitting while parts of Windows it used unloaded, holding on to its exe; end such copies so
    the files can be replaced. (Nothing to end is not an error.) }
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM {#AppExe}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  QuitRunningApp();
  Result := '';
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  ResultCode: Integer;
  Value, Exe: String;
begin
  if CurUninstallStep = usUninstall then
  begin
    { Quits the app if it is running and makes sure nothing is left clipped, hidden or silenced. }
    Exe := ExpandConstant('{app}\{#AppExe}');
    if FileExists(Exe) then
      Exec(Exe, '--restore', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    Sleep(1000);
  end
  else if CurUninstallStep = usPostUninstall then
  begin
    { "Start with Windows", only if it is this copy that starts. }
    Exe := Lowercase(ExpandConstant('{app}\{#AppExe}'));
    if RegQueryStringValue(HKCU, RunKey, RunValue, Value) and (Pos(Exe, Lowercase(Value)) > 0) then
      RegDeleteValue(HKCU, RunKey, RunValue);
  end;
end;
