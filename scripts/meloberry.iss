; Meloberry Installer Script (Inno Setup 6)
; Builds Master Suite (GUI + optional CLI + optional MELOMG) or Standalone CLI
;
; Examples:
;   iscc /DVariant=suite /DAppVersion=0.2.0 /DMelomgVersion=2.4.1 scripts\meloberry.iss
;   iscc /DVariant=cli /DAppVersion=0.2.0 scripts\meloberry.iss

#ifndef Variant
  #define Variant "suite"
#endif

#ifndef AppVersion
  #define AppVersion "0.2.0"
#endif

#ifndef MelomgVersion
  #define MelomgVersion "2.4.1"
#endif

#ifndef OutputDir
  #define OutputDir "..\app\installers"
#endif

#if Variant != "cli" && Variant != "suite"
  #error Variant must be either "cli" or "suite" (pass /DVariant=cli or /DVariant=suite).
#endif

#if Variant == "cli"
  #define MyAppId "{{8C4E5D2B-4E1F-4A9E-9A77-2C8B6E01A101}"
  #define MyAppName "Meloberry CLI"
  #define MyAppExeName "mby.exe"
  #define MyDefaultDir "{autopf}\Meloberry\CLI"
  #define MyOutputBase "Meloberry-CLI-" + AppVersion + "-Setup"
#else
  #define MyAppId "{{3A91C7F4-7B22-4C61-B19E-5F04D829B202}"
  #define MyAppName "Meloberry"
  #define MyAppExeName "GUI\Meloberry.exe"
  #define MyDefaultDir "{autopf}\Meloberry"
  #define MyOutputBase "Meloberry-" + AppVersion + "-Setup"
#endif

[Setup]
AppId={#MyAppId}
AppName={#MyAppName}
AppVersion={#AppVersion}
AppVerName={#MyAppName} {#AppVersion}
AppPublisher=Meloberry
AppPublisherURL=https://github.com/doc-shashank/meloberry-cli/
DefaultDirName={#MyDefaultDir}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
OutputDir={#OutputDir}
OutputBaseFilename={#MyOutputBase}
ChangesEnvironment=yes
UninstallDisplayIcon={app}\{#MyAppExeName}
CloseApplications=yes
CloseApplicationsFilter=*.exe,*.dll
#if Variant == "suite"
RestartApplications=yes
#endif

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

#if Variant == "suite"
[Components]
Name: "gui"; Description: "Meloberry GUI Studio"; Types: full compact custom; Flags: fixed
Name: "cli"; Description: "Meloberry CLI (mby) — Required for AI Agentic Pipeline"; Types: full custom
Name: "melomg"; Description: "Meloberry MELOMG — Recommended for low-token PDF figure extraction"; Types: full custom
#endif

[Tasks]
#if Variant == "cli"
Name: "addtopath"; Description: "Add Meloberry CLI (mby) to PATH"; GroupDescription: "Environment (PATH):"
#else
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "contextmenu"; Description: "Add 'Open folder in Meloberry' to Windows Explorer context menu"; GroupDescription: "Shell Integration:"; Components: gui; Flags: unchecked
Name: "addclitopath"; Description: "Add Meloberry CLI (mby) to PATH"; GroupDescription: "Environment (PATH):"; Components: cli
Name: "addmelomgtopath"; Description: "Add MELOMG (melomg) to PATH"; GroupDescription: "Environment (PATH):"; Components: melomg
#endif

[InstallDelete]
#if Variant == "cli"
Type: filesandordirs; Name: "{app}\docs"
#else
Type: filesandordirs; Name: "{app}\GUI\WebAssets"; Components: gui
Type: filesandordirs; Name: "{app}\GUI\docs"; Components: gui
Type: filesandordirs; Name: "{app}\CLI\docs"; Components: cli
Type: filesandordirs; Name: "{app}\CLI"; Components: not cli
Type: filesandordirs; Name: "{app}\MELOMG"; Components: not melomg
#endif

[Files]
#if Variant == "cli"
Source: "..\app\mby-cli-{#AppVersion}.exe"; DestDir: "{app}"; DestName: "mby.exe"; Flags: ignoreversion
Source: "..\docs\cli\*.md"; DestDir: "{app}\docs"; Flags: ignoreversion
#else
Source: "..\app\gui\*"; DestDir: "{app}\GUI"; Excludes: "*.pdb,*.xml"; Flags: ignoreversion recursesubdirs createallsubdirs; Components: gui
Source: "..\docs\GUI.md"; DestDir: "{app}\GUI\docs"; Flags: ignoreversion; Components: gui
Source: "..\app\mby-cli-{#AppVersion}.exe"; DestDir: "{app}\CLI"; DestName: "mby.exe"; Flags: ignoreversion; Components: cli
Source: "..\docs\cli\*.md"; DestDir: "{app}\CLI\docs"; Flags: ignoreversion; Components: cli
Source: "..\app\meloberry-melomg-{#MelomgVersion}.exe"; DestDir: "{app}\MELOMG"; DestName: "melomg.exe"; Flags: ignoreversion; Components: melomg
#endif

[Icons]
#if Variant == "suite"
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon
#endif

#if Variant == "suite"
[Registry]
Root: HKA; Subkey: "Software\Classes\Directory\shell\MeloberryOpen"; ValueType: string; ValueName: ""; ValueData: "Open folder in Meloberry"; Tasks: contextmenu; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\Directory\shell\MeloberryOpen"; ValueType: string; ValueName: "Icon"; ValueData: """{app}\GUI\Meloberry.exe"",0"; Tasks: contextmenu
Root: HKA; Subkey: "Software\Classes\Directory\shell\MeloberryOpen\command"; ValueType: string; ValueName: ""; ValueData: """{app}\GUI\Meloberry.exe"" --workspace ""%1\."""; Tasks: contextmenu
Root: HKA; Subkey: "Software\Classes\Directory\Background\shell\MeloberryOpen"; ValueType: string; ValueName: ""; ValueData: "Open folder in Meloberry"; Tasks: contextmenu; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\Directory\Background\shell\MeloberryOpen"; ValueType: string; ValueName: "Icon"; ValueData: """{app}\GUI\Meloberry.exe"",0"; Tasks: contextmenu
Root: HKA; Subkey: "Software\Classes\Directory\Background\shell\MeloberryOpen\command"; ValueType: string; ValueName: ""; ValueData: """{app}\GUI\Meloberry.exe"" --workspace ""%V\."""; Tasks: contextmenu
#endif

[Run]
#if Variant == "suite"
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent
#endif

[Code]
const
  SUITE_UNINSTALL_KEY = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{3A91C7F4-7B22-4C61-B19E-5F04D829B202}_is1';
  CLI_UNINSTALL_KEY = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{8C4E5D2B-4E1F-4A9E-9A77-2C8B6E01A101}_is1';
  MELOMG_UNINSTALL_KEY = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{D71F4A92-9E30-4B18-8E55-6A12C489E303}_is1';
  WEBVIEW2_CLIENT_KEY = 'Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}';
  DOTNET_DOWNLOAD_URL = 'https://dotnet.microsoft.com/en-us/download/dotnet/10.0';
  WEBVIEW2_DOWNLOAD_URL = 'https://developer.microsoft.com/en-us/microsoft-edge/webview2/';
  WM_SETTINGCHANGE = $001A;
  SMTO_ABORTIFHUNG = 2;

type
  TInstallMode = (imFresh, imUpdate, imRepair, imDowngrade);

var
  InstallMode: TInstallMode;
  ExistingVersion: string;
  PrereqPage: TWizardPage;
  DotNetStatusLabel: TNewStaticText;
  DotNetDownloadBtn: TNewButton;
  RecheckBtn: TNewButton;
#if Variant == "suite"
  WebViewStatusLabel: TNewStaticText;
  WebViewDownloadBtn: TNewButton;
  PendingRemoveCliUninstall: string;
  PendingRemoveCliRoot: Integer;
  PendingRemoveMelomgUninstall: string;
  PendingRemoveMelomgRoot: Integer;
#endif

function SendMessageTimeoutW(
  hWnd: HWND; Msg: Cardinal; wParam: Cardinal; lParam: string;
  fuFlags, uTimeout: Cardinal; var lpdwResult: DWORD): Longint;
  external 'SendMessageTimeoutW@user32.dll stdcall';

procedure BroadcastEnvironmentChange;
var
  MsgResult: DWORD;
begin
  SendMessageTimeoutW(HWND_BROADCAST, WM_SETTINGCHANGE, 0, 'Environment', SMTO_ABORTIFHUNG, 5000, MsgResult);
end;

function NormalizePathSegment(S: string): string;
begin
  Result := Trim(S);
  while (Length(Result) > 0) and (Result[Length(Result)] = '\') do
    Delete(Result, Length(Result), 1);
end;

function UpdatePathEntry(TargetDir: string; Add: Boolean): Boolean;
var
  RootKey: Integer;
  SubKey, CurPath, NewPath, NormTarget, Segment, Remainder: string;
  P: Integer;
  Found, Modified: Boolean;
begin
  Result := False;
  if IsAdminInstallMode then
  begin
    RootKey := HKLM;
    SubKey := 'SYSTEM\CurrentControlSet\Control\Session Manager\Environment';
  end
  else
  begin
    RootKey := HKCU;
    SubKey := 'Environment';
  end;

  if not RegQueryStringValue(RootKey, SubKey, 'Path', CurPath) then
    CurPath := '';

  NormTarget := Uppercase(NormalizePathSegment(TargetDir));
  if NormTarget = '' then
    Exit;

  Remainder := CurPath;
  NewPath := '';
  Found := False;
  Modified := False;

  while Remainder <> '' do
  begin
    P := Pos(';', Remainder);
    if P > 0 then
    begin
      Segment := Copy(Remainder, 1, P - 1);
      Remainder := Copy(Remainder, P + 1, Length(Remainder) - P);
    end
    else
    begin
      Segment := Remainder;
      Remainder := '';
    end;

    Segment := Trim(Segment);
    if Segment = '' then
      Continue;

    if Uppercase(NormalizePathSegment(Segment)) = NormTarget then
    begin
      if Add and (not Found) then
      begin
        Found := True;
        if NewPath <> '' then
          NewPath := NewPath + ';';
        NewPath := NewPath + Segment;
      end
      else
        Modified := True;
    end
    else
    begin
      if NewPath <> '' then
        NewPath := NewPath + ';';
      NewPath := NewPath + Segment;
    end;
  end;

  if Add and (not Found) then
  begin
    if NewPath <> '' then
      NewPath := NewPath + ';';
    NewPath := NewPath + NormalizePathSegment(TargetDir);
    Modified := True;
  end;

  if Modified then
    RegWriteExpandStringValue(RootKey, SubKey, 'Path', NewPath);

  Result := Modified;
end;

function QueryUninstallRoot(RootKey: Integer; SubKey: string;
  var OutVersion, OutLocation, OutUninstall: string): Boolean;
begin
  Result := RegKeyExists(RootKey, SubKey);
  if not Result then
    Exit;

  if not RegQueryStringValue(RootKey, SubKey, 'DisplayVersion', OutVersion) then
    OutVersion := '';
  if not RegQueryStringValue(RootKey, SubKey, 'InstallLocation', OutLocation) then
    OutLocation := '';
  if not RegQueryStringValue(RootKey, SubKey, 'UninstallString', OutUninstall) then
    OutUninstall := '';
end;

function FindInstalledEntry(SubKey: string;
  var FoundRoot: Integer; var FoundVersion, FoundLocation, FoundUninstall: string): Boolean;
begin
  if IsAdminInstallMode then
  begin
    if QueryUninstallRoot(HKLM, SubKey, FoundVersion, FoundLocation, FoundUninstall) then
    begin
      FoundRoot := HKLM;
      Result := True;
      Exit;
    end;
    if QueryUninstallRoot(HKCU, SubKey, FoundVersion, FoundLocation, FoundUninstall) then
    begin
      FoundRoot := HKCU;
      Result := True;
      Exit;
    end;
  end
  else
  begin
    if QueryUninstallRoot(HKCU, SubKey, FoundVersion, FoundLocation, FoundUninstall) then
    begin
      FoundRoot := HKCU;
      Result := True;
      Exit;
    end;
    if QueryUninstallRoot(HKLM, SubKey, FoundVersion, FoundLocation, FoundUninstall) then
    begin
      FoundRoot := HKLM;
      Result := True;
      Exit;
    end;
  end;

  FoundRoot := 0;
  FoundVersion := '';
  FoundLocation := '';
  FoundUninstall := '';
  Result := False;
end;

function IsAppInstalled(SubKey: string): Boolean;
begin
  Result := RegKeyExists(HKCU, SubKey) or RegKeyExists(HKLM, SubKey);
end;

function CurrentVariantUninstallKey: string;
begin
#if Variant == "cli"
  Result := CLI_UNINSTALL_KEY;
#else
  Result := SUITE_UNINSTALL_KEY;
#endif
end;

function HasDotNet10InRegRoot(RootKey: Integer): Boolean;
var
  Names: TArrayOfString;
  I: Integer;
begin
  Result := False;
  if RegGetValueNames(RootKey, 'SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.NETCore.App', Names) then
  begin
    for I := 0 to GetArrayLength(Names) - 1 do
    begin
      if Pos('10.', Names[I]) = 1 then
      begin
        Result := True;
        Exit;
      end;
    end;
  end;
end;

function HasDotNet10Runtime: Boolean;
var
  FindRec: TFindRec;
begin
  Result := False;
  if FindFirst(ExpandConstant('{commonpf64}\dotnet\shared\Microsoft.NETCore.App\10.*'), FindRec) then
  begin
    try
      repeat
        if (FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0 then
        begin
          Result := True;
          Break;
        end;
      until not FindNext(FindRec);
    finally
      FindClose(FindRec);
    end;
  end;

  if Result then
    Exit;

  Result := HasDotNet10InRegRoot(HKLM32) or HasDotNet10InRegRoot(HKLM);
end;

#if Variant == "suite"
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
#endif

function AllPrereqsSatisfied: Boolean;
begin
  Result := HasDotNet10Runtime;
#if Variant == "suite"
  Result := Result and HasWebView2Runtime;
#endif
end;

procedure LayoutPrereqPage;
var
  TopPos: Integer;
begin
  if DotNetDownloadBtn = nil then
    Exit;

  DotNetDownloadBtn.Top := DotNetStatusLabel.Top + DotNetStatusLabel.Height + ScaleY(8);
  TopPos := DotNetDownloadBtn.Top + DotNetDownloadBtn.Height + ScaleY(18);

#if Variant == "suite"
  if WebViewStatusLabel <> nil then
  begin
    WebViewStatusLabel.Top := TopPos;
    WebViewDownloadBtn.Top := WebViewStatusLabel.Top + WebViewStatusLabel.Height + ScaleY(8);
    TopPos := WebViewDownloadBtn.Top + WebViewDownloadBtn.Height + ScaleY(18);
  end;
#endif

  if RecheckBtn <> nil then
    RecheckBtn.Top := TopPos;
end;

procedure RefreshPrereqPage;
var
  HasDotNet: Boolean;
#if Variant == "suite"
  HasWebView: Boolean;
#endif
begin
  HasDotNet := HasDotNet10Runtime;
  if HasDotNet then
    DotNetStatusLabel.Caption := '[OK] .NET 10 Desktop/Core Runtime (x64) is installed.'
  else
    DotNetStatusLabel.Caption := '[MISSING] .NET 10 Runtime (x64) was not detected. Required to run {#MyAppName}.';
  DotNetDownloadBtn.Enabled := not HasDotNet;

#if Variant == "suite"
  HasWebView := HasWebView2Runtime;
  if HasWebView then
    WebViewStatusLabel.Caption := '[OK] Microsoft Edge WebView2 Runtime is installed.'
  else
    WebViewStatusLabel.Caption := '[MISSING] Microsoft Edge WebView2 Runtime was not detected. Required for Meloberry GUI.';
  WebViewDownloadBtn.Enabled := not HasWebView;
#endif

  LayoutPrereqPage;
end;

procedure DotNetDownloadClick(Sender: TObject);
var
  ErrCode: Integer;
begin
  ShellExec('open', DOTNET_DOWNLOAD_URL, '', '', SW_SHOWNORMAL, ewNoWait, ErrCode);
end;

#if Variant == "suite"
procedure WebViewDownloadClick(Sender: TObject);
var
  ErrCode: Integer;
begin
  ShellExec('open', WEBVIEW2_DOWNLOAD_URL, '', '', SW_SHOWNORMAL, ewNoWait, ErrCode);
end;
#endif

procedure RecheckPrereqClick(Sender: TObject);
begin
  RefreshPrereqPage;
end;

procedure SplitSemVer(Ver: string; var Core, Pre: string);
var
  PlusPos, DashPos: Integer;
begin
  Core := Trim(Ver);
  Pre := '';

  PlusPos := Pos('+', Core);
  if PlusPos > 0 then
    Core := Copy(Core, 1, PlusPos - 1);

  DashPos := Pos('-', Core);
  if DashPos > 0 then
  begin
    Pre := Copy(Core, DashPos + 1, Length(Core) - DashPos);
    Core := Copy(Core, 1, DashPos - 1);
  end;
end;

function CompareSemVer(VerA, VerB: string; var Cmp: Integer): Boolean;
var
  CoreA, PreA, CoreB, PreB: string;
  PackedA, PackedB: Int64;
begin
  Result := False;
  Cmp := 0;
  SplitSemVer(VerA, CoreA, PreA);
  SplitSemVer(VerB, CoreB, PreB);

  if not (StrToVersion(CoreA, PackedA) and StrToVersion(CoreB, PackedB)) then
    Exit;

  Result := True;
  Cmp := ComparePackedVersion(PackedA, PackedB);
  if Cmp <> 0 then
    Exit;

  if (PreA = '') and (PreB = '') then
    Cmp := 0
  else if (PreA <> '') and (PreB = '') then
    Cmp := -1
  else if (PreA = '') and (PreB <> '') then
    Cmp := 1
  else
  begin
    Cmp := CompareText(PreA, PreB);
    if Cmp < 0 then
      Cmp := -1
    else if Cmp > 0 then
      Cmp := 1;
  end;
end;

function InitializeSetup: Boolean;
var
  FoundVer, FoundLoc, FoundUnins: string;
  ScopeExisting, ScopeCurrent: string;
  ExpectedRoot, OppositeRoot, Cmp: Integer;
#if Variant == "cli"
  SuiteRoot: Integer;
  SuiteVer, SuiteLoc, SuiteUnins: string;
#endif
begin
  Result := True;
  InstallMode := imFresh;
  ExistingVersion := '';

  if IsAdminInstallMode then
  begin
    ExpectedRoot := HKLM;
    OppositeRoot := HKCU;
    ScopeExisting := 'Current User';
    ScopeCurrent := 'All Users (machine-wide)';
  end
  else
  begin
    ExpectedRoot := HKCU;
    OppositeRoot := HKLM;
    ScopeExisting := 'All Users (machine-wide)';
    ScopeCurrent := 'Current User';
  end;

  if QueryUninstallRoot(OppositeRoot, CurrentVariantUninstallKey, FoundVer, FoundLoc, FoundUnins) then
  begin
    SuppressibleMsgBox(
      '{#MyAppName} (v' + FoundVer + ') is already installed for ' + ScopeExisting + '.' + #13#10 + #13#10 +
      'You are currently running setup for ' + ScopeCurrent + '. Please re-run this installer using the same installation scope (or uninstall the existing copy first) to avoid duplicate installations.',
      mbError, MB_OK, IDOK);
    Result := False;
    Exit;
  end;

  if QueryUninstallRoot(ExpectedRoot, CurrentVariantUninstallKey, FoundVer, FoundLoc, FoundUnins) then
  begin
    ExistingVersion := FoundVer;
    if (FoundVer <> '') and CompareSemVer(FoundVer, '{#AppVersion}', Cmp) then
    begin
      if Cmp < 0 then
        InstallMode := imUpdate
      else if Cmp = 0 then
        InstallMode := imRepair
      else
        InstallMode := imDowngrade;
    end
    else
      InstallMode := imRepair;
  end;

#if Variant == "cli"
  if FindInstalledEntry(SUITE_UNINSTALL_KEY, SuiteRoot, SuiteVer, SuiteLoc, SuiteUnins) then
  begin
    if (SuiteLoc <> '') and FileExists(AddBackslash(SuiteLoc) + 'CLI\mby.exe') then
    begin
      if SuppressibleMsgBox(
        'Meloberry Master Suite (v' + SuiteVer + ') is already installed at:' + #13#10 +
        SuiteLoc + #13#10 + #13#10 +
        'Master Suite already includes mby.exe. Installing Standalone CLI separately may cause PATH conflicts.' + #13#10 + #13#10 +
        'Do you still want to continue with Standalone CLI installation?',
        mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDNO then
      begin
        Result := False;
        Exit;
      end;
    end;
  end;
#endif
end;

procedure InitializeWizard;
var
  InfoLabel: TNewStaticText;
  TopPos: Integer;
begin
  case InstallMode of
    imUpdate:
      begin
        WizardForm.WelcomeLabel1.Caption := 'Update {#MyAppName} to {#AppVersion}';
        WizardForm.WelcomeLabel2.Caption :=
          'Setup will update {#MyAppName} from v' + ExistingVersion + ' to v{#AppVersion}.' + #13#10 + #13#10 +
          'Your existing settings, study workspaces, and AppData will be preserved.';
      end;
    imRepair:
      begin
        WizardForm.WelcomeLabel1.Caption := 'Repair or Reinstall {#MyAppName} {#AppVersion}';
        WizardForm.WelcomeLabel2.Caption :=
          '{#MyAppName} v{#AppVersion} is already installed on this computer.' + #13#10 + #13#10 +
          'Setup will repair or reinstall application files while keeping your settings and workspaces intact.';
      end;
    imDowngrade:
      begin
        WizardForm.WelcomeLabel1.Caption := 'Downgrade {#MyAppName} to {#AppVersion}';
        WizardForm.WelcomeLabel2.Caption :=
          'Warning: A newer version ({#MyAppName} v' + ExistingVersion + ') is currently installed.' + #13#10 + #13#10 +
          'Continuing will replace it with v{#AppVersion}. Your settings and workspaces will be preserved.';
      end;
  end;

  PrereqPage := CreateCustomPage(
    wpWelcome,
    'Runtime Prerequisites',
    'Checking required system runtimes before installing {#MyAppName}.');

  InfoLabel := TNewStaticText.Create(PrereqPage);
  InfoLabel.Parent := PrereqPage.Surface;
  InfoLabel.Left := 0;
  InfoLabel.Top := 0;
  InfoLabel.Width := PrereqPage.SurfaceWidth;
  InfoLabel.WordWrap := True;
  InfoLabel.Caption :=
    'One or more recommended runtimes were not detected. You can install them using the links below and click Re-check, or click Next to continue anyway.';

  TopPos := InfoLabel.Top + InfoLabel.Height + ScaleY(16);

  DotNetStatusLabel := TNewStaticText.Create(PrereqPage);
  DotNetStatusLabel.Parent := PrereqPage.Surface;
  DotNetStatusLabel.Left := 0;
  DotNetStatusLabel.Top := TopPos;
  DotNetStatusLabel.Width := PrereqPage.SurfaceWidth;
  DotNetStatusLabel.WordWrap := True;

  DotNetDownloadBtn := TNewButton.Create(PrereqPage);
  DotNetDownloadBtn.Parent := PrereqPage.Surface;
  DotNetDownloadBtn.Left := 0;
  DotNetDownloadBtn.Top := DotNetStatusLabel.Top + ScaleY(24);
  DotNetDownloadBtn.Width := ScaleX(210);
  DotNetDownloadBtn.Height := ScaleY(26);
  DotNetDownloadBtn.Caption := 'Download .NET 10 Runtime...';
  DotNetDownloadBtn.OnClick := @DotNetDownloadClick;

  TopPos := DotNetDownloadBtn.Top + DotNetDownloadBtn.Height + ScaleY(18);

#if Variant == "suite"
  WebViewStatusLabel := TNewStaticText.Create(PrereqPage);
  WebViewStatusLabel.Parent := PrereqPage.Surface;
  WebViewStatusLabel.Left := 0;
  WebViewStatusLabel.Top := TopPos;
  WebViewStatusLabel.Width := PrereqPage.SurfaceWidth;
  WebViewStatusLabel.WordWrap := True;

  WebViewDownloadBtn := TNewButton.Create(PrereqPage);
  WebViewDownloadBtn.Parent := PrereqPage.Surface;
  WebViewDownloadBtn.Left := 0;
  WebViewDownloadBtn.Top := WebViewStatusLabel.Top + ScaleY(24);
  WebViewDownloadBtn.Width := ScaleX(210);
  WebViewDownloadBtn.Height := ScaleY(26);
  WebViewDownloadBtn.Caption := 'Download WebView2 Runtime...';
  WebViewDownloadBtn.OnClick := @WebViewDownloadClick;

  TopPos := WebViewDownloadBtn.Top + WebViewDownloadBtn.Height + ScaleY(20);
#endif

  RecheckBtn := TNewButton.Create(PrereqPage);
  RecheckBtn.Parent := PrereqPage.Surface;
  RecheckBtn.Left := 0;
  RecheckBtn.Top := TopPos;
  RecheckBtn.Width := ScaleX(120);
  RecheckBtn.Height := ScaleY(26);
  RecheckBtn.Caption := 'Re-check';
  RecheckBtn.OnClick := @RecheckPrereqClick;

  RefreshPrereqPage;
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := False;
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
      imRepair: WizardForm.NextButton.Caption := '&Reinstall';
      imDowngrade: WizardForm.NextButton.Caption := '&Downgrade';
    end;
  end;
end;

#if Variant == "suite"
function DetectStandaloneConflicts(var ConflictMsg: string): Boolean;
var
  CliRoot, MelomgRoot: Integer;
  CliVer, CliLoc, CliUnins: string;
  MelomgVer, MelomgLoc, MelomgUnins: string;
begin
  PendingRemoveCliUninstall := '';
  PendingRemoveCliRoot := 0;
  PendingRemoveMelomgUninstall := '';
  PendingRemoveMelomgRoot := 0;
  ConflictMsg := '';

  if WizardIsComponentSelected('cli') and
     FindInstalledEntry(CLI_UNINSTALL_KEY, CliRoot, CliVer, CliLoc, CliUnins) and
     (CliUnins <> '') then
  begin
    PendingRemoveCliUninstall := CliUnins;
    PendingRemoveCliRoot := CliRoot;
    ConflictMsg := ConflictMsg + '- Meloberry CLI (v' + CliVer + ') at ' + CliLoc + #13#10;
  end;

  if WizardIsComponentSelected('melomg') and
     FindInstalledEntry(MELOMG_UNINSTALL_KEY, MelomgRoot, MelomgVer, MelomgLoc, MelomgUnins) and
     (MelomgUnins <> '') then
  begin
    PendingRemoveMelomgUninstall := MelomgUnins;
    PendingRemoveMelomgRoot := MelomgRoot;
    ConflictMsg := ConflictMsg + '- Meloberry MELOMG (v' + MelomgVer + ') at ' + MelomgLoc + #13#10;
  end;

  Result := ConflictMsg <> '';
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  ConflictMsg: string;
begin
  Result := True;
  if CurPageID = wpSelectComponents then
  begin
    if DetectStandaloneConflicts(ConflictMsg) then
    begin
      if SuppressibleMsgBox(
        'The following standalone Meloberry installations conflict with your selected Master Suite components:' + #13#10 + #13#10 +
        ConflictMsg + #13#10 +
        'Master Suite can silently uninstall these standalone entries before installing (your AppData settings will be preserved).' + #13#10 + #13#10 +
        'Proceed and remove conflicting standalone installations?',
        mbConfirmation, MB_YESNO or MB_DEFBUTTON1, IDYES) = IDNO then
      begin
        PendingRemoveCliUninstall := '';
        PendingRemoveCliRoot := 0;
        PendingRemoveMelomgUninstall := '';
        PendingRemoveMelomgRoot := 0;
        Result := False;
      end;
    end;
  end;
end;

function RunStandaloneUninstall(
  UninsCmd: string; UninsRoot: Integer; UninstallKey, DisplayName: string;
  var ErrMsg: string): Boolean;
var
  UninsExe: string;
  ResultCode: Integer;
begin
  Result := True;
  ErrMsg := '';
  UninsExe := RemoveQuotes(Trim(UninsCmd));
  if (UninsExe = '') or (not FileExists(UninsExe)) then
    Exit;

  if (UninsRoot = HKLM) and (not IsAdminInstallMode) then
  begin
    if WizardSilent then
    begin
      ErrMsg :=
        DisplayName + ' is installed for All Users (machine-wide) and cannot be silently uninstalled from a non-elevated installer. ' +
        'Please re-run Master Suite setup as Administrator or uninstall ' + DisplayName + ' first.';
      Result := False;
      Exit;
    end;

    if not ShellExec('runas', UninsExe, '/VERYSILENT /NORESTART', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
    begin
      ErrMsg := 'Failed to launch elevated uninstaller for ' + DisplayName + ' (error ' + IntToStr(ResultCode) + ').';
      Result := False;
      Exit;
    end;

    if RegKeyExists(UninsRoot, UninstallKey) then
    begin
      ErrMsg := DisplayName + ' could not be uninstalled. Please uninstall it manually before installing Master Suite.';
      Result := False;
      Exit;
    end;
  end
  else
  begin
    if (not Exec(UninsExe, '/VERYSILENT /NORESTART', '', SW_HIDE, ewWaitUntilTerminated, ResultCode)) or (ResultCode <> 0) then
    begin
      ErrMsg := 'Failed to uninstall ' + DisplayName + ' (exit code ' + IntToStr(ResultCode) + ').';
      Result := False;
      Exit;
    end;
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  DummyMsg, ErrMsg: string;
begin
  Result := '';
  if WizardSilent then
    DetectStandaloneConflicts(DummyMsg);

  if PendingRemoveCliUninstall <> '' then
  begin
    if not RunStandaloneUninstall(PendingRemoveCliUninstall, PendingRemoveCliRoot, CLI_UNINSTALL_KEY, 'Meloberry CLI', ErrMsg) then
    begin
      Result := ErrMsg;
      Exit;
    end;
  end;

  if PendingRemoveMelomgUninstall <> '' then
  begin
    if not RunStandaloneUninstall(PendingRemoveMelomgUninstall, PendingRemoveMelomgRoot, MELOMG_UNINSTALL_KEY, 'Meloberry MELOMG', ErrMsg) then
    begin
      Result := ErrMsg;
      Exit;
    end;
  end;
end;
#endif

procedure CurStepChanged(CurStep: TSetupStep);
var
  PathChanged: Boolean;
begin
  if CurStep = ssPostInstall then
  begin
    PathChanged := False;
#if Variant == "cli"
    if UpdatePathEntry(ExpandConstant('{app}'), WizardIsTaskSelected('addtopath')) then
      PathChanged := True;
#else
    if UpdatePathEntry(ExpandConstant('{app}\CLI'), WizardIsComponentSelected('cli') and WizardIsTaskSelected('addclitopath')) then
      PathChanged := True;
    if UpdatePathEntry(ExpandConstant('{app}\MELOMG'), WizardIsComponentSelected('melomg') and WizardIsTaskSelected('addmelomgtopath')) then
      PathChanged := True;

    if not WizardIsTaskSelected('contextmenu') then
    begin
      RegDeleteKeyIncludingSubkeys(HKA, 'Software\Classes\Directory\shell\MeloberryOpen');
      RegDeleteKeyIncludingSubkeys(HKA, 'Software\Classes\Directory\Background\shell\MeloberryOpen');
    end;
#endif
    if PathChanged then
      BroadcastEnvironmentChange;
  end;
end;

procedure DeleteFileIfExists(FilePath: string);
begin
  if FileExists(FilePath) then
    DeleteFile(FilePath);
end;

procedure CleanupSharedCliAppData(AppDataDir: string);
begin
  DeleteFileIfExists(AppDataDir + '\app_settings.db');
  DeleteFileIfExists(AppDataDir + '\app_settings.db-wal');
  DeleteFileIfExists(AppDataDir + '\app_settings.db-shm');
  DeleteFileIfExists(AppDataDir + '\.mby_id_clock');
  DeleteFileIfExists(AppDataDir + '\.mby_id_clock.lock');
end;

procedure CleanupMelomgAppData(AppDataDir: string);
begin
  DelTree(AppDataDir + '\melomg', True, True, True);
  DelTree(AppDataDir + '\models', True, True, True);
  DelTree(AppDataDir + '\runtime', True, True, True);
  DeleteFileIfExists(AppDataDir + '\melomg_settings.db');
  DeleteFileIfExists(AppDataDir + '\melomg_settings.db-wal');
  DeleteFileIfExists(AppDataDir + '\melomg_settings.db-shm');
  DeleteFileIfExists(AppDataDir + '\.melomg_id_clock');
  DeleteFileIfExists(AppDataDir + '\.melomg_id_clock.lock');
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  AppDataDir, PromptMsg: string;
  SuiteInstalled, CliInstalled, MelomgInstalled, PathChanged: Boolean;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    PathChanged := False;
#if Variant == "cli"
    if UpdatePathEntry(ExpandConstant('{app}'), False) then
      PathChanged := True;
#else
    if UpdatePathEntry(ExpandConstant('{app}\CLI'), False) then
      PathChanged := True;
    if UpdatePathEntry(ExpandConstant('{app}\MELOMG'), False) then
      PathChanged := True;
#endif
    if PathChanged then
      BroadcastEnvironmentChange;

    if UninstallSilent then
      Exit;

    AppDataDir := ExpandConstant('{localappdata}\Meloberry');
    if not DirExists(AppDataDir) then
      Exit;

    SuiteInstalled := IsAppInstalled(SUITE_UNINSTALL_KEY);
    CliInstalled := IsAppInstalled(CLI_UNINSTALL_KEY);
    MelomgInstalled := IsAppInstalled(MELOMG_UNINSTALL_KEY);

#if Variant == "cli"
    if SuiteInstalled then
      Exit;

    PromptMsg :=
      'Do you also want to remove Meloberry CLI user data from:' + #13#10 +
      AppDataDir + #13#10 + #13#10 +
      'This will delete:' + #13#10 +
      '  - app_settings.db (global layout profiles)' + #13#10 +
      '  - .mby_id_clock*' + #13#10 + #13#10 +
      'Choose No to keep your settings for future installations.';

    if MsgBox(PromptMsg, mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
    begin
      CleanupSharedCliAppData(AppDataDir);
      RemoveDir(AppDataDir);
    end;
#else
    PromptMsg :=
      'Do you also want to remove Meloberry user data from:' + #13#10 +
      AppDataDir + #13#10 + #13#10 +
      'This will delete:' + #13#10 +
      '  - webview2\ (browser profile cache)' + #13#10;
    if not CliInstalled then
      PromptMsg := PromptMsg + '  - app_settings.db & .mby_id_clock* (CLI/Studio settings)' + #13#10;
    if not MelomgInstalled then
      PromptMsg := PromptMsg + '  - melomg\, models\, runtime\, melomg_settings.db & .melomg_id_clock* (ONNX runtime & models)' + #13#10;
    PromptMsg := PromptMsg + #13#10 + 'Choose No to keep your settings and cached runtimes for future installations.';

    if MsgBox(PromptMsg, mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
    begin
      DelTree(AppDataDir + '\webview2', True, True, True);
      if not CliInstalled then
        CleanupSharedCliAppData(AppDataDir);
      if not MelomgInstalled then
        CleanupMelomgAppData(AppDataDir);
      RemoveDir(AppDataDir);
    end;
#endif
  end;
end;
