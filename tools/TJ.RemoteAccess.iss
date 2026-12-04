; TJ.RemoteAccess 0.5.12-preview compact per-user installer
; Copyright 2026 TJ.RemoteAccess contributors, GPL-2.0-or-later.
; Inno Setup creates a NATIVE single EXE. The only .NET runtime in its
; payload is the Microsoft WindowsDesktop 10 LTS runtime under {app}\Runtime.
; Server/Viewer/Setup use AppHostRelativeDotNet=../Runtime, never global .NET.
#ifndef RepoRoot
  #error RepoRoot must be supplied via ISCC /DRepoRoot=<absolute checkout>
#endif
#define AppVersion "0.5.12-preview"

[Setup]
AppId={{F13E9AC0-7D9A-43EC-9D04-82EADE1DB315}
AppName=TJ.RemoteAccess
AppVerName=TJ.RemoteAccess {#AppVersion} (Compact Preview)
AppVersion={#AppVersion}
AppPublisher=TJ.RemoteAccess contributors
AppPublisherURL=https://github.com/jjj0214/TJ.RemoteAccess
AppSupportURL=https://github.com/jjj0214/TJ.RemoteAccess/issues
AppUpdatesURL=https://github.com/jjj0214/TJ.RemoteAccess/releases
AppCopyright=GPL-2.0-or-later; see LICENSE and GPL-Source
DefaultDirName={localappdata}\Programs\TJ.RemoteAccess
DefaultGroupName=TJ.RemoteAccess
DisableDirPage=yes
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
UsePreviousAppDir=yes
UsePreviousLanguage=yes
; Legacy cleanup requires an explicit choice for each installation.
UsePreviousTasks=no
AllowNoIcons=yes
MinVersion=10.0
ArchitecturesAllowed=x64
ArchitecturesInstallIn64BitMode=x64
WizardStyle=modern
ShowComponentSizes=yes
Compression=lzma2
SolidCompression=yes
InternalCompressLevel=ultra
OutputDir={#RepoRoot}\out\compact-dist
OutputBaseFilename=TJ.RemoteAccess-{#AppVersion}-Compact-Setup-win-x64
SetupLogging=yes
UninstallLogging=yes
; Existing Server creates this mutex for its entire tray-resident lifetime.
AppMutex=Local\TJ.RemoteAccess.Preview.Server.Instance
CloseApplications=yes
RestartApplications=no
UninstallDisplayName=TJ.RemoteAccess {#AppVersion}
UninstallDisplayIcon={app}\Server\TJ.RemoteAccess.Server.exe
LicenseFile={#RepoRoot}\LICENSE
VersionInfoVersion=0.5.12.0
VersionInfoDescription=TJ.RemoteAccess Compact Preview Setup
VersionInfoProductName=TJ.RemoteAccess

[Types]
Name: "both"; Description: "Server + Viewer + Setup (recommended)"
Name: "server"; Description: "Server + Setup"
Name: "viewer"; Description: "Viewer + Setup"
Name: "custom"; Description: "Custom"; Flags: iscustom

[Components]
Name: "runtime"; Description: ".NET 10 Windows Desktop Runtime (shared, offline)"; Types: both server viewer custom; Flags: fixed
Name: "setup"; Description: "Setup / certificate management"; Types: both server viewer custom; Flags: fixed
Name: "server"; Description: "TJ.RemoteAccess Server (tray)"; Types: both server
Name: "viewer"; Description: "TJ.RemoteAccess Viewer"; Types: both viewer

[Files]
; Extract only when the operator selects the optional legacy cleanup.
Source: "{#RepoRoot}\tools\Uninstall-TJRemoteAccess-Lab.ps1"; Flags: dontcopy
; This runtime includes Microsoft.NETCore.App and WindowsDesktop.App exactly once.
; Never copy the runtime into individual Server/Viewer/Setup directories.
Source: "{#RepoRoot}\out\compact-publish\Runtime\*"; DestDir: "{app}\Runtime"; Flags: ignoreversion recursesubdirs createallsubdirs; Components: runtime
Source: "{#RepoRoot}\out\compact-publish\Server\*"; DestDir: "{app}\Server"; Flags: ignoreversion recursesubdirs createallsubdirs; Components: server
Source: "{#RepoRoot}\out\compact-publish\Viewer\*"; DestDir: "{app}\Viewer"; Flags: ignoreversion recursesubdirs createallsubdirs; Components: viewer
Source: "{#RepoRoot}\out\compact-publish\Setup\*"; DestDir: "{app}\Setup"; Flags: ignoreversion recursesubdirs createallsubdirs; Components: setup
Source: "{#RepoRoot}\LICENSE"; DestDir: "{app}\Licenses"; Flags: ignoreversion
Source: "{#RepoRoot}\THIRD_PARTY_NOTICES.md"; DestDir: "{app}\Licenses"; Flags: ignoreversion
Source: "{#RepoRoot}\out\compact-dist\source.zip"; DestDir: "{app}\GPL-Source"; Flags: ignoreversion
Source: "{#RepoRoot}\out\compact-dist\p2p-dependencies.zip"; DestDir: "{app}\GPL-Source"; Flags: ignoreversion
Source: "{#RepoRoot}\out\compact-dist\runtime-provenance.json"; DestDir: "{app}\Licenses"; Flags: ignoreversion

[Icons]
Name: "{group}\TJ.RemoteAccess Server"; Filename: "{app}\Server\TJ.RemoteAccess.Server.exe"; Parameters: "--allow-lan"; Components: server
Name: "{group}\TJ.RemoteAccess Viewer"; Filename: "{app}\Viewer\TJ.RemoteAccess.Viewer.exe"; Components: viewer
Name: "{group}\Uninstall TJ.RemoteAccess"; Filename: "{uninstallexe}"
Name: "{userdesktop}\TJ.RemoteAccess Viewer"; Filename: "{app}\Viewer\TJ.RemoteAccess.Viewer.exe"; Components: viewer; Tasks: desktopicon

[Tasks]
Name: "desktopicon"; Description: "Create a Viewer desktop shortcut"; GroupDescription: "Additional shortcuts:"; Flags: unchecked
Name: "cleanuplab"; Description: "Remove obsolete Lab Server / Viewer / Setup (keep certificates and settings)"; GroupDescription: "Legacy installation:"; Flags: unchecked

[Run]
; First install initializes only the missing current-user Server TLS identity.
; No password is enabled and existing server.json / Viewer profiles are not touched.
Filename: "{app}\Setup\TJ.RemoteAccess.Setup.exe"; Parameters: "init-server"; Flags: runhidden waituntilterminated; Components: server

[Code]
var
  LegacyCleanupFailed: Boolean;

{ Restart Manager alone cannot distinguish a hidden WinForms Server whose
  WM_CLOSE handler deliberately hides instead of exiting. Refuse file
  mutation until the known programs are gone. Do not kill applications or
  stop any services. WMI failure is not evidence that nothing is running. }
function RunningProductError(): String;
var
  Locator, Services, Processes: Variant;
  Count: Integer;
begin
  Result := '';
  try
    Locator := CreateOleObject('WbemScripting.SWbemLocator');
    Services := Locator.ConnectServer('.', 'root\CIMV2');
    Processes := Services.ExecQuery(
      'SELECT ProcessId FROM Win32_Process WHERE ' +
      'Name=''TJ.RemoteAccess.Server.exe'' OR ' +
      'Name=''TJ.RemoteAccess.Viewer.exe'' OR ' +
      'Name=''TJ.RemoteAccess.Setup.exe'' OR ' +
      'Name=''TJ.RemoteAccess.P2p.exe'' OR ' +
      'Name=''TJ.RemoteAccess.M3.Agent.exe'' OR ' +
      'Name=''TJ.RemoteAccess.M3.ControlService.exe''');
    Count := Processes.Count;
    if Count > 0 then
      Result := 'TJ.RemoteAccess processes are still running. Exit Server from the tray ' +
        '(Exit TJ.RemoteAccess, not Stop listening), close Viewer/Setup, and retry. ' +
        'If separately installed Service supervision is active, stop it using its own maintenance procedure.';
  except
    Result := 'Unable to verify running TJ.RemoteAccess processes. No files will be changed. ' +
      GetExceptionMessage;
  end;
  if Result <> '' then Log(Result);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := RunningProductError();
  if Result <> '' then Exit;
  if WizardIsTaskSelected('cleanuplab') and
    (Pos(Uppercase(AddBackslash(ExpandConstant('{localappdata}\Programs\TJ.RemoteAccess.Lab'))),
         Uppercase(AddBackslash(ExpandConstant('{app}')))) = 1) then
    Result := 'Choose an installation directory outside the legacy Lab directory.';
end;

function InitializeUninstall(): Boolean;
var
  ErrorText: String;
begin
  ErrorText := RunningProductError();
  Result := ErrorText = '';
  if not Result then SuppressibleMsgBox(ErrorText, mbError, MB_OK, IDOK);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  ErrorText: String;
begin
  if CurUninstallStep = usAppMutexCheck then begin
    ErrorText := RunningProductError();
    if ErrorText <> '' then begin
      SuppressibleMsgBox(ErrorText, mbError, MB_OK, IDOK);
      Abort;
    end;
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  ExitCode: Integer;
  Started: Boolean;
begin
  if (CurStep <> ssPostInstall) or not WizardIsTaskSelected('cleanuplab') then Exit;
  { Run after the new installation has finished. A failed legacy cleanup
    must not silently report success or remove the newly installed product. }
  LegacyCleanupFailed := True;
  try
    ExtractTemporaryFile('Uninstall-TJRemoteAccess-Lab.ps1');
    Started := ExecAndLogOutput(
      ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
      '-NoProfile -NonInteractive -ExecutionPolicy RemoteSigned -File "' +
      ExpandConstant('{tmp}\Uninstall-TJRemoteAccess-Lab.ps1') + '"',
      ExpandConstant('{tmp}'), SW_SHOWNORMAL, ewWaitUntilTerminated, ExitCode, nil);
    LegacyCleanupFailed := (not Started) or (ExitCode <> 0);
    Log('Legacy Lab cleanup exit/status: ' + IntToStr(ExitCode));
  except
    Log('Legacy Lab cleanup failed: ' + GetExceptionMessage);
  end;
  if LegacyCleanupFailed then
    SuppressibleMsgBox('New TJ.RemoteAccess installation completed, but legacy Lab cleanup did not complete. ' +
      'Review the setup log and exit any Lab processes before retrying cleanup. Settings are preserved.',
      mbError, MB_OK, IDOK);
end;

function GetCustomSetupExitCode(): Integer;
begin
  if LegacyCleanupFailed then Result := 20 else Result := 0;
end;
