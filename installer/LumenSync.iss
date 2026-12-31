; ============================================================================
; LumenSync — Windows 11 Native Dark-Mode Installer (Inno Setup 6.7+)
; Supports two variants via /DInstallerVariant=Online|Offline:
;   - Online  (default): Compact per-user setup; installs missing runtimes via WinGet
;   - Offline: Embeds Microsoft .NET 11 Desktop Runtime & Windows App Runtime 1.8
;              redistributables directly for 100% offline installation
; ============================================================================

#define AppName "LumenSync"
#ifndef AppVersion
  ; Read <Version> from the single source of truth (Directory.Build.props) if /DAppVersion was not passed
  #define PropsFilePath AddBackslash(SourcePath) + "..\Directory.Build.props"
  #if !FileExists(PropsFilePath)
    #error "AppVersion was not passed via /DAppVersion and ..\Directory.Build.props was not found."
  #endif
  #define PropsHandle FileOpen(PropsFilePath)
  #define AppVersion ""
  #sub ReadPropsVersionLine
    #define private Line = Trim(FileRead(PropsHandle))
    #define private StartPos = Pos("<Version>", Line)
    #define private EndPos = Pos("</Version>", Line)
    #if StartPos > 0 && EndPos > StartPos
      #define public AppVersion = Trim(Copy(Line, StartPos + 9, EndPos - StartPos - 9))
    #endif
  #endsub
  #for {0; !FileEof(PropsHandle) && AppVersion == ""; 0} ReadPropsVersionLine
  #expr FileClose(PropsHandle)
  #if AppVersion == ""
    #error "Could not read <Version> from ..\Directory.Build.props. Pass /DAppVersion=<version> or build via installer\build-installer.ps1."
  #endif
#endif

#ifndef InstallerVariant
  #define InstallerVariant "Online"
#endif

#if LowerCase(InstallerVariant) == "offline"
  #define IsOfflineInstaller 1
#else
  #define IsOfflineInstaller 0
#endif

#define AppPublisher "LumenSync"
#define AppExeName "LumenSync.exe"
#define AppId "{{6B4E2C91-9A74-4D53-9F0E-1D7B23C84A12}"

#ifndef StagingDir
  #define StagingDir "..\dist\staging"
#endif

#if IsOfflineInstaller
  #ifndef PrereqsDir
    #define PrereqsDir "..\dist\prereqs"
  #endif
  #define DotNetPrereqFile "windowsdesktop-runtime-11-win-x64.exe"
  #define WinAppPrereqFile "WindowsAppRuntimeInstall-1.8-x64.exe"
  #if !FileExists(AddBackslash(PrereqsDir) + DotNetPrereqFile)
    #error "Offline prerequisite missing: " + AddBackslash(PrereqsDir) + DotNetPrereqFile + ". Run installer\build-installer.ps1 -BuildOfflineInstaller."
  #endif
  #if !FileExists(AddBackslash(PrereqsDir) + WinAppPrereqFile)
    #error "Offline prerequisite missing: " + AddBackslash(PrereqsDir) + WinAppPrereqFile + ". Run installer\build-installer.ps1 -BuildOfflineInstaller."
  #endif
#endif

[Setup]
AppId={#AppId}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
DefaultDirName={localappdata}\Programs\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\dist
#if IsOfflineInstaller
OutputBaseFilename=LumenSync-Setup-Offline-{#AppVersion}-x64
#else
OutputBaseFilename=LumenSync-Setup-{#AppVersion}-x64
#endif
SetupIconFile=..\src\LumenSync.App\Assets\lumensync.ico
UninstallDisplayIcon={app}\{#AppExeName}
UninstallDisplayName={#AppName}

; Standard Windows 11 Dark Mode for both Setup and Uninstall
WizardStyle=modern dark
WizardSizePercent=115,115
WizardImageFile=assets\wizard-sidebar.png
WizardSmallImageFile=assets\wizard-small.png
WizardImageStretch=yes
WizardImageBackColor=#1C1C1C

; Maximum storage-friendly compression (offline prereq EXEs are marked nocompression below)
Compression=lzma2/ultra64
SolidCompression=yes
LZMAUseSeparateProcess=yes

; Clean upgrades when LumenSync UI or background Host processes are running in tray
CloseApplications=force
CloseApplicationsFilter=LumenSync.exe,LumenSync.Host.exe
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Messages]
WelcomeLabel1=Welcome to {#AppName}
#if IsOfflineInstaller
WelcomeLabel2=This will install {#AppName} {#AppVersion} (Offline Installer) — a lightweight native Windows 11 lighting studio for Robobloq USB monitor backlights and ELK-BLEDOM Bluetooth LE strips.%n%nIncludes the .NET 11 Desktop Runtime and Windows App Runtime 1.8 built in for offline installation. Missing runtimes are installed automatically with no internet connection required.
#else
WelcomeLabel2=This will install {#AppName} {#AppVersion} — a lightweight native Windows 11 lighting studio for Robobloq USB monitor backlights and ELK-BLEDOM Bluetooth LE strips.%n%nInstalls cleanly for your user account with zero background bloat and automatic Efficiency Mode when no lights are connected. Any missing Windows runtimes will be fetched automatically via WinGet.
#endif
FinishedHeadingLabel={#AppName} is ready
FinishedLabelNoIcons={#AppName} has been installed on your computer.
FinishedLabel={#AppName} has been installed on your computer. You can launch it from the Start Menu or system tray at any time.

[Tasks]
Name: "desktopicon"; Description: "Create a &Desktop shortcut"; GroupDescription: "Shortcuts:"; Flags: unchecked
Name: "autostart"; Description: "Start {#AppName} automatically with Windows (minimized to tray)"; GroupDescription: "Startup:"

[Files]
; Main WinUI 3 application (excluding PDB debug symbols for compact footprint)
Source: "{#StagingDir}\app\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs
#if IsOfflineInstaller
; Official Microsoft offline redistributables (already compressed — skip LZMA2 for fast builds & instant extraction)
Source: "{#PrereqsDir}\{#DotNetPrereqFile}"; DestDir: "{tmp}"; Flags: dontcopy nocompression
Source: "{#PrereqsDir}\{#WinAppPrereqFile}"; DestDir: "{tmp}"; Flags: dontcopy nocompression
#endif

[Icons]
Name: "{userprograms}\{#AppName}"; Filename: "{app}\{#AppExeName}"; IconFilename: "{app}\{#AppExeName}"; Comment: "LumenSync Unified Lighting Studio"
Name: "{userdesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; IconFilename: "{app}\{#AppExeName}"; Comment: "LumenSync Unified Lighting Studio"; Tasks: desktopicon

[Registry]
; Launches the ultra-lightweight headless Supervisor directly on Windows startup (0 WinUI/GPU overhead!)
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "{#AppName}"; ValueData: """{app}\LumenSync.Host.exe"" --supervisor"; Flags: uninsdeletevalue; Tasks: autostart

[Run]
Filename: "{app}\{#AppExeName}"; Description: "Launch {#AppName}"; Flags: nowait postinstall skipifsilent
Filename: "{app}\{#AppExeName}"; Flags: nowait postinstall; Check: IsAutoUpdateRelaunch

[Code]
function IsAutoUpdateRelaunch(): Boolean;
begin
  Result := ExpandConstant('{param:AUTOUPDATE|0}') = '1';
end;

function HasDotNet11ValueInReg(RootKey: Integer; const SubKey: String): Boolean;
var
  Names: TArrayOfString;
  I: Integer;
begin
  Result := False;
  if RegGetValueNames(RootKey, SubKey, Names) then
  begin
    for I := 0 to GetArrayLength(Names) - 1 do
    begin
      if Pos('11.', Names[I]) = 1 then
      begin
        Result := True;
        Exit;
      end;
    end;
  end;
end;

function IsDotNet11DesktopInstalled(): Boolean;
var
  FindRec: TFindRec;
  SearchPath: String;
begin
  Result :=
    HasDotNet11ValueInReg(HKLM32, 'SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.WindowsDesktop.App') or
    HasDotNet11ValueInReg(HKLM64, 'SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.WindowsDesktop.App');
  if Result then
    Exit;

  SearchPath := ExpandConstant('{commonpf64}\dotnet\shared\Microsoft.WindowsDesktop.App\11.*');
  if FindFirst(SearchPath, FindRec) then
  begin
    try
      repeat
        if (FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0 then
        begin
          Result := True;
          Exit;
        end;
      until not FindNext(FindRec);
    finally
      FindClose(FindRec);
    end;
  end;
end;

function HasWinAppRuntime18Subkey(RootKey: Integer; const SubKey: String): Boolean;
var
  Names: TArrayOfString;
  I: Integer;
  LowerName: String;
begin
  Result := False;
  if RegGetSubkeyNames(RootKey, SubKey, Names) then
  begin
    for I := 0 to GetArrayLength(Names) - 1 do
    begin
      LowerName := LowerCase(Names[I]);
      if (Pos('microsoft.windowsappruntime.1.8_', LowerName) = 1) and
         (Pos('_x64__', LowerName) > 0) then
      begin
        Result := True;
        Exit;
      end;
    end;
  end;
end;

function IsWindowsAppRuntime18Installed(): Boolean;
begin
  Result :=
    HasWinAppRuntime18Subkey(HKCU, 'Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages') or
    HasWinAppRuntime18Subkey(HKLM64, 'SOFTWARE\Microsoft\Windows\CurrentVersion\Appx\AppxAllUserStore\Applications');
end;

procedure SetPreparingStatus(const Text: String);
begin
  if (WizardForm <> nil) and (WizardForm.PreparingLabel <> nil) then
  begin
    WizardForm.PreparingLabel.Caption := Text;
    WizardForm.PreparingLabel.Visible := True;
    WizardForm.Update;
  end;
end;

#if IsOfflineInstaller
function InstallBundledPrerequisites(NeedDotNet, NeedWinApp: Boolean; var NeedsRestart: Boolean): String;
var
  TempDir: String;
  DotNetExe: String;
  WinAppExe: String;
  BatchPath: String;
  StatusPath: String;
  Lines: TArrayOfString;
  Idx: Integer;
  ErrorCode: Integer;
  StatusAnsi: AnsiString;
  StatusText: String;
  StillNeedDotNet: Boolean;
  StillNeedWinApp: Boolean;
begin
  Result := '';
  TempDir := ExpandConstant('{tmp}');
  DotNetExe := AddBackslash(TempDir) + '{#DotNetPrereqFile}';
  WinAppExe := AddBackslash(TempDir) + '{#WinAppPrereqFile}';
  BatchPath := AddBackslash(TempDir) + 'lumensync-install-prereqs.cmd';
  StatusPath := AddBackslash(TempDir) + 'lumensync-prereqs-status.txt';

  if NeedDotNet then
  begin
    SetPreparingStatus('Extracting .NET 11 Desktop Runtime (x64) offline installer...');
    ExtractTemporaryFile('{#DotNetPrereqFile}');
  end;

  if NeedWinApp then
  begin
    SetPreparingStatus('Extracting Windows App Runtime 1.8 (x64) offline installer...');
    ExtractTemporaryFile('{#WinAppPrereqFile}');
  end;

  // Run all missing offline redistributables under a single elevated UAC prompt
  SetArrayLength(Lines, 0);
  Idx := 0;

  SetArrayLength(Lines, Idx + 3);
  Lines[Idx] := '@echo off'; Idx := Idx + 1;
  Lines[Idx] := 'setlocal'; Idx := Idx + 1;
  Lines[Idx] := 'set "REBOOT=0"'; Idx := Idx + 1;

  if NeedDotNet then
  begin
    SetArrayLength(Lines, Idx + 4);
    Lines[Idx] := '"' + DotNetExe + '" /install /quiet /norestart'; Idx := Idx + 1;
    Lines[Idx] := 'set "DN_RC=%ERRORLEVEL%"'; Idx := Idx + 1;
    Lines[Idx] := 'if "%DN_RC%"=="3010" set "REBOOT=1"'; Idx := Idx + 1;
    Lines[Idx] := 'if "%DN_RC%"=="1641" set "REBOOT=1"'; Idx := Idx + 1;
  end
  else
  begin
    SetArrayLength(Lines, Idx + 1);
    Lines[Idx] := 'set "DN_RC=0"'; Idx := Idx + 1;
  end;

  if NeedWinApp then
  begin
    SetArrayLength(Lines, Idx + 2);
    Lines[Idx] := '"' + WinAppExe + '" --quiet'; Idx := Idx + 1;
    Lines[Idx] := 'set "WA_RC=%ERRORLEVEL%"'; Idx := Idx + 1;
  end
  else
  begin
    SetArrayLength(Lines, Idx + 1);
    Lines[Idx] := 'set "WA_RC=0"'; Idx := Idx + 1;
  end;

  SetArrayLength(Lines, Idx + 1);
  Lines[Idx] := '> "' + StatusPath + '" echo DN=%DN_RC%;WA=%WA_RC%;REBOOT=%REBOOT%';

  if not SaveStringsToFile(BatchPath, Lines, False) then
  begin
    Result := 'Could not prepare the offline prerequisite installer script in the temporary folder.';
    Exit;
  end;

  if NeedDotNet and NeedWinApp then
    SetPreparingStatus('Installing .NET 11 Desktop Runtime & Windows App Runtime 1.8 offline (this may take a minute)...')
  else if NeedDotNet then
    SetPreparingStatus('Installing .NET 11 Desktop Runtime (x64) offline (this may take a minute)...')
  else
    SetPreparingStatus('Installing Windows App Runtime 1.8 (x64) offline...');

  if not ShellExec('runas', ExpandConstant('{sys}\cmd.exe'), '/C "' + BatchPath + '"', TempDir, SW_HIDE, ewWaitUntilTerminated, ErrorCode) then
  begin
    Result :=
      'Administrator permission is required to install the missing Windows runtime prerequisites (' +
      SysErrorMessage(ErrorCode) + ').' + #13#10 + #13#10 +
      'Please re-run the installer and approve the User Account Control prompt to complete offline installation.';
    Exit;
  end;

  if FileExists(StatusPath) and LoadStringFromFile(StatusPath, StatusAnsi) then
  begin
    StatusText := String(StatusAnsi);
    if Pos('REBOOT=1', StatusText) > 0 then
      NeedsRestart := True;
  end;

  StillNeedDotNet := NeedDotNet and (not IsDotNet11DesktopInstalled());
  StillNeedWinApp := NeedWinApp and (not IsWindowsAppRuntime18Installed());

  if StillNeedDotNet or StillNeedWinApp then
  begin
    Result := 'One or more bundled runtime prerequisites could not be verified after installation:';
    if StillNeedDotNet then
      Result := Result + #13#10 + '  - .NET 11.0 Desktop Runtime (x64)';
    if StillNeedWinApp then
      Result := Result + #13#10 + '  - Windows App Runtime 1.8 (x64)';
    Result := Result + #13#10 + #13#10 + 'Please ensure Windows Installer / AppX deployment services are running and try again.';
  end;
end;
#else
function FindWinGetExe(): String;
var
  LocalPath: String;
  ResultCode: Integer;
begin
  Result := '';
  LocalPath := ExpandConstant('{localappdata}\Microsoft\WindowsApps\winget.exe');
  if FileExists(LocalPath) then
  begin
    Result := LocalPath;
    Exit;
  end;

  if Exec(ExpandConstant('{sys}\cmd.exe'), '/C where winget >nul 2>&1', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) and (ResultCode = 0) then
  begin
    Result := 'winget.exe';
  end;
end;

function InstallPrerequisitesViaWinGet(NeedDotNet, NeedWinApp: Boolean): String;
var
  WinGetExe: String;
  ResultCode: Integer;
  StillNeedDotNet: Boolean;
  StillNeedWinApp: Boolean;
begin
  Result := '';
  WinGetExe := FindWinGetExe();
  if WinGetExe = '' then
  begin
    Result :=
      'LumenSync requires runtime prerequisites that are not installed yet, and Windows Package Manager (winget) was not found on this PC.' + #13#10 + #13#10 +
      'Please download the Offline Installer (LumenSync-Setup-Offline-{#AppVersion}-x64.exe) from GitHub Releases, or install:' + #13#10 +
      '  - .NET 11.0 Desktop Runtime (x64)' + #13#10 +
      '  - Windows App Runtime 1.8 (x64)';
    Exit;
  end;

  if NeedDotNet then
  begin
    SetPreparingStatus('Installing .NET 11 Desktop Runtime (x64) via WinGet...');
    Exec(
      WinGetExe,
      'install --id Microsoft.DotNet.DesktopRuntime.11 --exact --silent --accept-package-agreements --accept-source-agreements',
      '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  end;

  if NeedWinApp then
  begin
    SetPreparingStatus('Installing Windows App Runtime 1.8 (x64) via WinGet...');
    Exec(
      WinGetExe,
      'install --id Microsoft.WindowsAppRuntime.1.8 --exact --silent --accept-package-agreements --accept-source-agreements',
      '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  end;

  StillNeedDotNet := NeedDotNet and (not IsDotNet11DesktopInstalled());
  StillNeedWinApp := NeedWinApp and (not IsWindowsAppRuntime18Installed());

  if StillNeedDotNet or StillNeedWinApp then
  begin
    Result := 'Could not automatically install the following required runtime(s) via WinGet:';
    if StillNeedDotNet then
      Result := Result + #13#10 + '  - .NET 11.0 Desktop Runtime (x64)';
    if StillNeedWinApp then
      Result := Result + #13#10 + '  - Windows App Runtime 1.8 (x64)';
    Result := Result + #13#10 + #13#10 +
      'If this PC is offline or behind a restricted network, please use the Offline Installer (LumenSync-Setup-Offline-{#AppVersion}-x64.exe) instead.';
  end;
end;
#endif

procedure StopRunningLumenSync();
var
  ResultCode: Integer;
begin
  // Gracefully terminate UI and background Host processes so upgrades/uninstall never hit locked files
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/IM LumenSync.exe /F', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/IM LumenSync.Host.exe /F', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Sleep(250);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  NeedDotNet: Boolean;
  NeedWinApp: Boolean;
begin
  StopRunningLumenSync();
  Result := '';

  // Skip prerequisite installation during silent in-app auto-updates (runtimes are already present)
  if IsAutoUpdateRelaunch() then
    Exit;

  NeedDotNet := not IsDotNet11DesktopInstalled();
  NeedWinApp := not IsWindowsAppRuntime18Installed();

  if (not NeedDotNet) and (not NeedWinApp) then
    Exit;

#if IsOfflineInstaller
  Result := InstallBundledPrerequisites(NeedDotNet, NeedWinApp, NeedsRestart);
#else
  Result := InstallPrerequisitesViaWinGet(NeedDotNet, NeedWinApp);
#endif
end;

function InitializeUninstall(): Boolean;
begin
  StopRunningLumenSync();
  Result := True;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: String;
  Answer: Integer;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    DataDir := ExpandConstant('{localappdata}\LumenSync');
    if DirExists(DataDir) then
    begin
      if not UninstallSilent then
      begin
        Answer := MsgBox(
          'Do you also want to remove your saved LumenSync settings, scenes, and device calibrations?' + #13#10 + #13#10 +
          'Choose No if you plan to reinstall or upgrade LumenSync later.',
          mbConfirmation, MB_YESNO or MB_DEFBUTTON2);
        if Answer = IDYES then
        begin
          DelTree(DataDir, True, True, True);
        end;
      end;
    end;
  end;
end;
