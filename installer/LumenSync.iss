; ============================================================================
; LumenSync — Windows 11 Native Dark-Mode Installer (Inno Setup 6.7+)
; Per-user installation (zero UAC required), storage-friendly LZMA2 solid pack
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
#define AppPublisher "LumenSync"
#define AppExeName "LumenSync.exe"
#define AppId "{{6B4E2C91-9A74-4D53-9F0E-1D7B23C84A12}"

#ifndef StagingDir
  #define StagingDir "..\dist\staging"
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
OutputBaseFilename=LumenSync-Setup-{#AppVersion}-x64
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

; Maximum storage-friendly compression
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
WelcomeLabel2=This will install {#AppName} {#AppVersion} — a lightweight native Windows 11 lighting studio for Robobloq USB monitor backlights and ELK-BLEDOM Bluetooth LE strips.%n%nInstalls cleanly for your user account with zero background bloat and automatic Efficiency Mode when no lights are connected.
FinishedHeadingLabel={#AppName} is ready
FinishedLabelNoIcons={#AppName} has been installed on your computer.
FinishedLabel={#AppName} has been installed on your computer. You can launch it from the Start Menu or system tray at any time.

[Tasks]
Name: "desktopicon"; Description: "Create a &Desktop shortcut"; GroupDescription: "Shortcuts:"; Flags: unchecked
Name: "autostart"; Description: "Start {#AppName} automatically with Windows (minimized to tray)"; GroupDescription: "Startup:"

[Files]
; Main WinUI 3 application (excluding PDB debug symbols for compact footprint)
Source: "{#StagingDir}\app\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs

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
begin
  StopRunningLumenSync();
  Result := '';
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
