; Meloberry Installer Script (Inno Setup 6)
; Unified Windows installer bundling Meloberry GUI Studio (Meloberry.exe) and Meloberry CLI (mby.exe).
;
; Usage (typically invoked via scripts\build-installers.ps1):
;   iscc /DAppVersion=0.4.0 scripts\meloberry.iss

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif

#ifndef OutputDir
  #define OutputDir "..\app\installers"
#endif

#if !FileExists(AddBackslash(SourcePath) + "..\app\meloberry\Meloberry.exe")
  #error "Missing ..\app\meloberry\Meloberry.exe. Run scripts\publish-all.ps1 -Configuration Release before compiling meloberry.iss."
#endif
#if !FileExists(AddBackslash(SourcePath) + "..\app\meloberry\mby.exe")
  #error "Missing ..\app\meloberry\mby.exe. Run scripts\publish-all.ps1 -Configuration Release before compiling meloberry.iss."
#endif

[Setup]
AppId={{A4F7B2C1-8D3E-4E9B-9C12-7E5A8F3D0101}
AppName=Meloberry
AppVersion={#AppVersion}
AppVerName=Meloberry {#AppVersion}
AppPublisher=Quartz Technologies
AppPublisherURL=https://github.com/doc-shashank/meloberry
AppSupportURL=https://github.com/doc-shashank/meloberry/issues
AppUpdatesURL=https://github.com/doc-shashank/meloberry/releases
VersionInfoVersion={#AppVersion}.0
VersionInfoCompany=Quartz Technologies
VersionInfoProductName=Meloberry
VersionInfoProductVersion={#AppVersion}
VersionInfoDescription=Meloberry Setup
VersionInfoCopyright=Copyright (C) 2025-2026 Quartz Technologies
DefaultDirName={autopf}\Meloberry
DefaultGroupName=Meloberry
DisableWelcomePage=no
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog commandline
Compression=lzma2/ultra64
InternalCompressLevel=ultra64
LZMAUseSeparateProcess=yes
SolidCompression=yes
WizardStyle=modern
WizardImageFile=..\icons\wizard-banner-meloberry.bmp
WizardSmallImageFile=..\icons\wizard-small-meloberry.bmp
LicenseFile=..\LICENSE.txt
SetupIconFile=..\icons\meloberry-gui.ico
OutputDir={#OutputDir}
OutputBaseFilename=Meloberry-{#AppVersion}-Setup
ChangesEnvironment=yes
UninstallDisplayIcon={app}\Meloberry.exe
CloseApplications=yes
CloseApplicationsFilter=*.exe,*.dll
RestartApplications=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "addtopath"; Description: "Add Meloberry CLI (mby) to PATH"; GroupDescription: "Environment (PATH):"
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "contextmenu"; Description: "Add 'Open folder in Meloberry' to Windows Explorer context menu"; GroupDescription: "Shell Integration:"; Flags: unchecked

[InstallDelete]
; Clean Meloberry-owned files before upgrade/repair
Type: files; Name: "{app}\*.dll"
Type: files; Name: "{app}\*.json"
Type: filesandordirs; Name: "{app}\runtimes"
Type: filesandordirs; Name: "{app}\WebAssets"
Type: filesandordirs; Name: "{app}\docs"

[Files]
Source: "..\LICENSE.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\NOTICE.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\app\meloberry\*"; DestDir: "{app}"; Excludes: "*.pdb,*.xml"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\docs\GUI.md"; DestDir: "{app}\docs"; Flags: ignoreversion
Source: "..\docs\cli\*.md"; DestDir: "{app}\docs\cli"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\Meloberry"; Filename: "{app}\Meloberry.exe"
Name: "{autodesktop}\Meloberry"; Filename: "{app}\Meloberry.exe"; Tasks: desktopicon

[Registry]
Root: HKA; Subkey: "Software\Quartz Technologies\Meloberry"; ValueType: string; ValueName: "InstallDir"; ValueData: "{app}"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Quartz Technologies\Meloberry"; ValueType: string; ValueName: "Version"; ValueData: "{#AppVersion}"
Root: HKA; Subkey: "Software\Classes\Directory\shell\MeloberryOpen"; ValueType: string; ValueName: ""; ValueData: "Open folder in Meloberry"; Tasks: contextmenu; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\Directory\shell\MeloberryOpen"; ValueType: string; ValueName: "Icon"; ValueData: """{app}\Meloberry.exe"",0"; Tasks: contextmenu
Root: HKA; Subkey: "Software\Classes\Directory\shell\MeloberryOpen\command"; ValueType: string; ValueName: ""; ValueData: """{app}\Meloberry.exe"" --workspace ""%1\."""; Tasks: contextmenu
Root: HKA; Subkey: "Software\Classes\Directory\Background\shell\MeloberryOpen"; ValueType: string; ValueName: ""; ValueData: "Open folder in Meloberry"; Tasks: contextmenu; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\Directory\Background\shell\MeloberryOpen"; ValueType: string; ValueName: "Icon"; ValueData: """{app}\Meloberry.exe"",0"; Tasks: contextmenu
Root: HKA; Subkey: "Software\Classes\Directory\Background\shell\MeloberryOpen\command"; ValueType: string; ValueName: ""; ValueData: """{app}\Meloberry.exe"" --workspace ""%V\."""; Tasks: contextmenu

[Run]
Filename: "{app}\Meloberry.exe"; Description: "{cm:LaunchProgram,Meloberry}"; Flags: nowait postinstall skipifsilent; Check: AllPrereqsSatisfied

[Code]
#include "common\installer-common.inc.iss"

const
  UNIFIED_UNINSTALL_KEY = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{A4F7B2C1-8D3E-4E9B-9C12-7E5A8F3D0101}_is1';
  WEBVIEW2_CLIENT_KEY = 'Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}';
  WEBVIEW2_DOWNLOAD_URL = 'https://developer.microsoft.com/en-us/microsoft-edge/webview2/';

var
  InstallMode: TInstallMode;
  ExistingVersion: string;
  PrereqPage: TWizardPage;
  DotNetStatusLabel: TNewStaticText;
  WebViewStatusLabel: TNewStaticText;
  ManualDownloadBtn: TNewButton;
  RecheckBtn: TNewButton;

function CheckWebView2Key(RootKey: Integer; SubKey: string): Boolean;
var
  Pv: string;
begin
  Result := RegQueryStringValue(RootKey, SubKey, 'pv', Pv) and (Trim(Pv) <> '') and (Trim(Pv) <> '0.0.0.0');
end;

function HasWebView2Runtime: Boolean;
begin
  Result :=
    CheckWebView2Key(HKLM, 'SOFTWARE\WOW6432Node\' + WEBVIEW2_CLIENT_KEY) or
    CheckWebView2Key(HKLM, 'SOFTWARE\' + WEBVIEW2_CLIENT_KEY) or
    CheckWebView2Key(HKCU, 'Software\' + WEBVIEW2_CLIENT_KEY);
end;

function AllPrereqsSatisfied: Boolean;
begin
  Result := HasDotNet10Runtime and HasWebView2Runtime;
end;

procedure LayoutPrereqPage;
var
  TopPos: Integer;
begin
  if ManualDownloadBtn = nil then
    Exit;

  TopPos := DotNetStatusLabel.Top + DotNetStatusLabel.Height + ScaleY(12);
  WebViewStatusLabel.Top := TopPos;
  TopPos := WebViewStatusLabel.Top + WebViewStatusLabel.Height + ScaleY(16);

  ManualDownloadBtn.Top := TopPos;
  RecheckBtn.Top := TopPos;
end;

procedure RefreshPrereqPage;
var
  HasDotNet, HasWebView: Boolean;
begin
  HasDotNet := HasDotNet10Runtime;
  if HasDotNet then
    DotNetStatusLabel.Caption := '[OK] .NET 10 Runtime (x64) is installed.'
  else
    DotNetStatusLabel.Caption := '[MISSING] .NET 10 Runtime (x64) was not detected. Required to run Meloberry.';

  HasWebView := HasWebView2Runtime;
  if HasWebView then
    WebViewStatusLabel.Caption := '[OK] Microsoft Edge WebView2 Runtime is installed.'
  else
    WebViewStatusLabel.Caption := '[MISSING] Microsoft Edge WebView2 Runtime was not detected. Required for Meloberry GUI Studio.';

  ManualDownloadBtn.Enabled := (not HasDotNet) or (not HasWebView);
  LayoutPrereqPage;
end;

procedure ManualDownloadClick(Sender: TObject);
var
  ErrCode: Integer;
begin
  if not HasDotNet10Runtime then
    ShellExec('open', DOTNET_DOWNLOAD_URL, '', '', SW_SHOWNORMAL, ewNoWait, ErrCode);
  if not HasWebView2Runtime then
    ShellExec('open', WEBVIEW2_DOWNLOAD_URL, '', '', SW_SHOWNORMAL, ewNoWait, ErrCode);
end;

procedure RecheckPrereqClick(Sender: TObject);
begin
  RefreshPrereqPage;
end;

function InitializeSetup: Boolean;
begin
  Result := DetectInstallMode(UNIFIED_UNINSTALL_KEY, 'Meloberry', '{#AppVersion}', InstallMode, ExistingVersion);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  MissingList: string;
begin
  Result := '';
  if WizardSilent and (not AllPrereqsSatisfied) and (not HasCmdSwitch('/SKIPPREREQS')) then
  begin
    MissingList := '';
    if not HasDotNet10Runtime then
      MissingList := '.NET 10 Runtime (x64)';
    if not HasWebView2Runtime then
    begin
      if MissingList <> '' then
        MissingList := MissingList + ' and ';
      MissingList := MissingList + 'Microsoft Edge WebView2 Runtime';
    end;
    Result :=
      'Missing required prerequisite(s): ' + MissingList + '. ' +
      'Install them manually first, or re-run silent setup with /SKIPPREREQS.';
  end;
end;

procedure InitializeWizard;
var
  InfoLabel: TNewStaticText;
  TopPos: Integer;
begin
  case InstallMode of
    imFresh:
      begin
        WizardForm.WelcomeLabel1.Caption := 'Welcome to Meloberry {#AppVersion} Setup';
        WizardForm.WelcomeLabel2.Caption :=
          'This wizard installs Meloberry (Desktop GUI Studio, mby CLI, and integrated PDF figure extraction engine) v{#AppVersion}.';
      end;
    imUpdate:
      begin
        WizardForm.WelcomeLabel1.Caption := 'Update Meloberry to {#AppVersion}';
        WizardForm.WelcomeLabel2.Caption :=
          'Setup will update Meloberry (GUI Studio + mby CLI) from v' + ExistingVersion + ' to v{#AppVersion}.' + #13#10 + #13#10 +
          'Your study workspaces, AppData (%LOCALAPPDATA%\Meloberry\studio), and downloaded ONNX models/runtime will be preserved.';
      end;
    imRepair:
      begin
        WizardForm.WelcomeLabel1.Caption := 'Repair Meloberry {#AppVersion}';
        WizardForm.WelcomeLabel2.Caption :=
          'Meloberry v{#AppVersion} is already installed on this computer.' + #13#10 + #13#10 +
          'Click Next to repair or reinstall the application files, or use Windows Settings -> Apps to uninstall Meloberry.';
      end;
  end;

  PrereqPage := CreateCustomPage(
    wpWelcome,
    'Runtime Prerequisites',
    'Checking required system runtimes before installing Meloberry.');

  InfoLabel := TNewStaticText.Create(PrereqPage);
  InfoLabel.Parent := PrereqPage.Surface;
  InfoLabel.Left := 0;
  InfoLabel.Top := 0;
  InfoLabel.Width := PrereqPage.SurfaceWidth;
  InfoLabel.WordWrap := True;
  InfoLabel.Caption :=
    'One or more required runtimes were not detected. Click "Manual Download..." to open Microsoft''s download page(s), install the missing runtime(s), and click "Re-check", or click Next to continue anyway.';

  TopPos := InfoLabel.Top + InfoLabel.Height + ScaleY(16);

  DotNetStatusLabel := TNewStaticText.Create(PrereqPage);
  DotNetStatusLabel.Parent := PrereqPage.Surface;
  DotNetStatusLabel.Left := 0;
  DotNetStatusLabel.Top := TopPos;
  DotNetStatusLabel.Width := PrereqPage.SurfaceWidth;
  DotNetStatusLabel.WordWrap := True;

  TopPos := DotNetStatusLabel.Top + ScaleY(24);

  WebViewStatusLabel := TNewStaticText.Create(PrereqPage);
  WebViewStatusLabel.Parent := PrereqPage.Surface;
  WebViewStatusLabel.Left := 0;
  WebViewStatusLabel.Top := TopPos;
  WebViewStatusLabel.Width := PrereqPage.SurfaceWidth;
  WebViewStatusLabel.WordWrap := True;

  ManualDownloadBtn := TNewButton.Create(PrereqPage);
  ManualDownloadBtn.Parent := PrereqPage.Surface;
  ManualDownloadBtn.Left := 0;
  ManualDownloadBtn.Top := WebViewStatusLabel.Top + ScaleY(28);
  ManualDownloadBtn.Width := ScaleX(170);
  ManualDownloadBtn.Height := ScaleY(26);
  ManualDownloadBtn.Caption := 'Manual Download...';
  ManualDownloadBtn.OnClick := @ManualDownloadClick;

  RecheckBtn := TNewButton.Create(PrereqPage);
  RecheckBtn.Parent := PrereqPage.Surface;
  RecheckBtn.Left := ManualDownloadBtn.Left + ManualDownloadBtn.Width + ScaleX(10);
  RecheckBtn.Top := ManualDownloadBtn.Top;
  RecheckBtn.Width := ScaleX(110);
  RecheckBtn.Height := ScaleY(26);
  RecheckBtn.Caption := 'Re-check';
  RecheckBtn.OnClick := @RecheckPrereqClick;

  RefreshPrereqPage;
  AddFinishedGitHubLinks;
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := False;
  if (InstallMode <> imFresh) and ((PageID = wpLicense) or (PageID = wpSelectDir)) then
  begin
    Result := True;
    Exit;
  end;
  if (PrereqPage <> nil) and (PageID = PrereqPage.ID) then
    Result := AllPrereqsSatisfied;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if (PrereqPage <> nil) and (CurPageID = PrereqPage.ID) then
    RefreshPrereqPage;

  if CurPageID = wpReady then
  begin
    case InstallMode of
      imUpdate: WizardForm.NextButton.Caption := '&Update';
      imRepair: WizardForm.NextButton.Caption := '&Repair';
    end;
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
  begin
    UpdatePathEntry(ExpandConstant('{app}'), WizardIsTaskSelected('addtopath'));

    if not WizardIsTaskSelected('desktopicon') then
    begin
      if FileExists(ExpandConstant('{autodesktop}\Meloberry.lnk')) then
        DeleteFile(ExpandConstant('{autodesktop}\Meloberry.lnk'));
    end;

    if not WizardIsTaskSelected('contextmenu') then
    begin
      RegDeleteKeyIncludingSubkeys(HKA, 'Software\Classes\Directory\shell\MeloberryOpen');
      RegDeleteKeyIncludingSubkeys(HKA, 'Software\Classes\Directory\Background\shell\MeloberryOpen');
    end;
  end;
end;

function DeleteWebView2Cache(StudioDir: string): Boolean;
var
  CacheDir: string;
  Attempt: Integer;
begin
  CacheDir := StudioDir + '\webview2';
  if not DirExists(CacheDir) then
  begin
    Result := True;
    Exit;
  end;

  for Attempt := 1 to 5 do
  begin
    if DelTree(CacheDir, True, True, True) or (not DirExists(CacheDir)) then
    begin
      Result := True;
      Exit;
    end;
    Sleep(400);
  end;

  Result := not DirExists(CacheDir);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  AppDataRoot, StudioDir, OnnxDir, PromptMsg: string;
  WebViewRemoved, KeepOnnx: Boolean;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    UpdatePathEntry(ExpandConstant('{app}'), False);

    if UninstallSilent then
      Exit;

    AppDataRoot := ExpandConstant('{localappdata}\Meloberry');
    StudioDir := AppDataRoot + '\studio';
    if not DirExists(StudioDir) then
      Exit;

    OnnxDir := StudioDir + '\onnx';
    PromptMsg :=
      'Do you also want to remove Meloberry user data from:' + #13#10 +
      StudioDir + #13#10 + #13#10 +
      'This deletes Studio/CLI settings, presets, review schedules, PDF cache, and browser cache.' + #13#10 + #13#10 +
      'Choose No to keep your settings for future installations.';

    if MsgBox(PromptMsg, mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
    begin
      KeepOnnx := False;
      if DirExists(OnnxDir) then
      begin
        KeepOnnx :=
          MsgBox(
            'Do you want to keep your downloaded ONNX runtime and PDF layout models in:' + #13#10 +
            OnnxDir + #13#10 + #13#10 +
            'Keeping them avoids re-downloading the neural runtime and weights if you reinstall Meloberry.',
            mbConfirmation, MB_YESNO or MB_DEFBUTTON1) = IDYES;
      end;

      WebViewRemoved := DeleteWebView2Cache(StudioDir);
      if KeepOnnx then
      begin
        DeleteFile(StudioDir + '\app_settings.db');
        DeleteFile(StudioDir + '\app_settings.db-wal');
        DeleteFile(StudioDir + '\app_settings.db-shm');
        DeleteFile(StudioDir + '\pdf_cache\index.db');
        DeleteFile(StudioDir + '\pdf_cache\index.db-wal');
        DeleteFile(StudioDir + '\pdf_cache\index.db-shm');
        DeleteFile(StudioDir + '\review_schedule.db');
        DeleteFile(StudioDir + '\review_schedule.db-wal');
        DeleteFile(StudioDir + '\review_schedule.db-shm');
        DelTree(StudioDir + '\pdf_cache', True, True, True);
        DelTree(StudioDir + '\uploads', True, True, True);
        DelTree(StudioDir + '\sessions', True, True, True);
      end
      else
      begin
        DelTree(StudioDir, True, True, True);
        RemoveDir(AppDataRoot);
      end;

      if not WebViewRemoved then
        MsgBox(
          'Some WebView2 cache files in "' + StudioDir + '\webview2" could not be removed because they are still in use.' + #13#10 + #13#10 +
          'You can safely delete that folder manually after closing any remaining Meloberry or WebView2 processes.',
          mbInformation, MB_OK);
    end;
  end;
end;
