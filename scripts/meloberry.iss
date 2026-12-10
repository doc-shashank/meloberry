; Meloberry Installer Script (Inno Setup 6)
; Unified Windows installer bundling Meloberry GUI Studio (Meloberry.exe) and Meloberry CLI (mby.exe).
;
; Usage:
;   iscc /DAppVersion=0.4.0 scripts\meloberry.iss

#ifndef AppVersion
  #define AppVersion "0.4.0"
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
; Clean Meloberry-owned files before upgrade/repair without touching {app}\MELOMG
Type: files; Name: "{app}\*.dll"
Type: files; Name: "{app}\*.json"
Type: filesandordirs; Name: "{app}\runtimes"
Type: filesandordirs; Name: "{app}\WebAssets"
Type: filesandordirs; Name: "{app}\docs"

[Files]
Source: "..\LICENSE.txt"; DestDir: "{app}"; Flags: ignoreversion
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
const
  UNIFIED_UNINSTALL_KEY = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{A4F7B2C1-8D3E-4E9B-9C12-7E5A8F3D0101}_is1';
  LEGACY_SUITE_UNINSTALL_KEY = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{3A91C7F4-7B22-4C61-B19E-5F04D829B202}_is1';
  LEGACY_GUI_UNINSTALL_KEY = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{5E2A9B1C-6D44-4F82-A31C-9B7E41D0C404}_is1';
  LEGACY_CLI_UNINSTALL_KEY = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{8C4E5D2B-4E1F-4A9E-9A77-2C8B6E01A101}_is1';
  WEBVIEW2_CLIENT_KEY = 'Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}';
  DOTNET_DOWNLOAD_URL = 'https://dotnet.microsoft.com/en-us/download/dotnet/10.0';
  WEBVIEW2_DOWNLOAD_URL = 'https://developer.microsoft.com/en-us/microsoft-edge/webview2/';
  WM_SETTINGCHANGE = $001A;
  SMTO_ABORTIFHUNG = 2;

type
  TInstallMode = (imFresh, imUpdate, imRepair, imDowngrade);
  TMaintenanceAction = (maNone, maRepair, maUninstall, maExit);
  TLegacyInstall = record
    RootKey: Integer;
    UninstallKey: string;
    DisplayName: string;
    UninstallCmd: string;
  end;

var
  InstallMode: TInstallMode;
  ExistingVersion: string;
  ExistingUninstallCmd: string;
  MaintenancePage: TInputOptionWizardPage;
  MaintenanceAction: TMaintenanceAction;
  SilentExit: Boolean;
  PrereqPage: TWizardPage;
  DotNetStatusLabel: TNewStaticText;
  WebViewStatusLabel: TNewStaticText;
  ManualDownloadBtn: TNewButton;
  RecheckBtn: TNewButton;
  PendingLegacyInstalls: array of TLegacyInstall;
  PendingLegacySummary: string;
  PendingLegacySuiteHadMelomg: Boolean;
  LegacyUninstallConfirmed: Boolean;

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

function HasCmdSwitch(SwitchName: string): Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 1 to ParamCount do
  begin
    if CompareText(ParamStr(I), SwitchName) = 0 then
    begin
      Result := True;
      Exit;
    end;
  end;
end;

function IsStableDotNet10Version(VerName: string): Boolean;
var
  Trimmed: string;
begin
  Trimmed := Trim(VerName);
  Result :=
    (Length(Trimmed) >= 4) and
    (Pos('10.', Trimmed) = 1) and
    (Trimmed[4] >= '0') and (Trimmed[4] <= '9') and
    (Pos('-', Trimmed) = 0);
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
      if IsStableDotNet10Version(Names[I]) then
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
        if ((FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0) and
           IsStableDotNet10Version(FindRec.Name) then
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
  if WebViewStatusLabel <> nil then
  begin
    WebViewStatusLabel.Top := TopPos;
    TopPos := WebViewStatusLabel.Top + WebViewStatusLabel.Height + ScaleY(16);
  end;

  ManualDownloadBtn.Top := TopPos;
  RecheckBtn.Top := TopPos;
end;

procedure RefreshPrereqPage;
var
  HasDotNet, HasWebView, AnyMissing: Boolean;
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

  AnyMissing := (not HasDotNet) or (not HasWebView);
  ManualDownloadBtn.Enabled := AnyMissing;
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

procedure AddPendingLegacy(RootKey: Integer; UninstallKey, DisplayName, UninstallCmd: string);
var
  Idx: Integer;
begin
  Idx := GetArrayLength(PendingLegacyInstalls);
  SetArrayLength(PendingLegacyInstalls, Idx + 1);
  PendingLegacyInstalls[Idx].RootKey := RootKey;
  PendingLegacyInstalls[Idx].UninstallKey := UninstallKey;
  PendingLegacyInstalls[Idx].DisplayName := DisplayName;
  PendingLegacyInstalls[Idx].UninstallCmd := UninstallCmd;
end;

procedure CollectLegacyEntriesForKey(
  UninstallKey, DisplayLabel: string; IncludeVerInSummary, IsLegacySuite: Boolean;
  var SummaryMsg: string; var LegacySuiteHadMelomg: Boolean);
var
  Roots: array[0..1] of Integer;
  ScopeLabels: array[0..1] of string;
  I: Integer;
  Ver, Loc, Unins, Line: string;
begin
  if IsAdminInstallMode then
  begin
    Roots[0] := HKLM; ScopeLabels[0] := 'All Users';
    Roots[1] := HKCU; ScopeLabels[1] := 'Current User';
  end
  else
  begin
    Roots[0] := HKCU; ScopeLabels[0] := 'Current User';
    Roots[1] := HKLM; ScopeLabels[1] := 'All Users';
  end;

  for I := 0 to 1 do
  begin
    if QueryUninstallRoot(Roots[I], UninstallKey, Ver, Loc, Unins) and (Trim(Unins) <> '') then
    begin
      AddPendingLegacy(Roots[I], UninstallKey, DisplayLabel + ' (' + ScopeLabels[I] + ')', Unins);
      Line := '  - ' + DisplayLabel;
      if IncludeVerInSummary and (Ver <> '') then
        Line := Line + ' v' + Ver;
      Line := Line + ' [' + ScopeLabels[I] + ']';
      if Loc <> '' then
        Line := Line + ' at ' + Loc;
      SummaryMsg := SummaryMsg + Line + #13#10;
      if IsLegacySuite and (Loc <> '') and FileExists(AddBackslash(Loc) + 'MELOMG\melomg.exe') then
        LegacySuiteHadMelomg := True;
    end;
  end;
end;

function DetectLegacyInstallations(var SummaryMsg: string; var LegacySuiteHadMelomg: Boolean): Boolean;
begin
  SetArrayLength(PendingLegacyInstalls, 0);
  SummaryMsg := '';
  LegacySuiteHadMelomg := False;

  CollectLegacyEntriesForKey(LEGACY_SUITE_UNINSTALL_KEY, 'Meloberry Complete (legacy)', False, True, SummaryMsg, LegacySuiteHadMelomg);
  CollectLegacyEntriesForKey(LEGACY_GUI_UNINSTALL_KEY, 'Meloberry GUI Studio (legacy standalone)', True, False, SummaryMsg, LegacySuiteHadMelomg);
  CollectLegacyEntriesForKey(LEGACY_CLI_UNINSTALL_KEY, 'Meloberry CLI (legacy standalone)', True, False, SummaryMsg, LegacySuiteHadMelomg);

  Result := GetArrayLength(PendingLegacyInstalls) > 0;
end;

function ConfirmLegacyRemoval: Boolean;
var
  PromptMsg: string;
begin
  Result := True;
  if GetArrayLength(PendingLegacyInstalls) = 0 then
    Exit;

  PromptMsg :=
    'Legacy Meloberry installation(s) were detected:' + #13#10 + #13#10 +
    PendingLegacySummary + #13#10 +
    'Meloberry now bundles GUI Studio and CLI (mby) into a single unified installation. ' +
    'Setup can silently remove these legacy installation(s) before continuing (your AppData settings and workspaces will be preserved).';
  if PendingLegacySuiteHadMelomg then
    PromptMsg := PromptMsg + #13#10 + #13#10 +
      'Note: Your legacy Meloberry Complete installation included MELOMG. After this setup completes, install Meloberry-MELOMG-<ver>-Setup.exe to restore MELOMG (your downloaded ONNX runtime and models in AppData will be preserved).';
  PromptMsg := PromptMsg + #13#10 + #13#10 + 'Proceed and remove legacy installation(s)?';

  if SuppressibleMsgBox(PromptMsg, mbConfirmation, MB_YESNO or MB_DEFBUTTON1, IDYES) = IDNO then
  begin
    LegacyUninstallConfirmed := False;
    Result := False;
  end
  else
    LegacyUninstallConfirmed := True;
end;

function WaitForUninstallCompletion(UninsExe: string; UninsRoot: Integer; UninstallKey: string; TimeoutMs: Integer): Boolean;
var
  Elapsed: Integer;
begin
  Elapsed := 0;
  while (RegKeyExists(UninsRoot, UninstallKey) or FileExists(UninsExe)) and (Elapsed < TimeoutMs) do
  begin
    Sleep(250);
    Elapsed := Elapsed + 250;
  end;
  Result := (not RegKeyExists(UninsRoot, UninstallKey)) and (not FileExists(UninsExe));
end;

function RunLegacyUninstall(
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
        'Please re-run Meloberry Setup as Administrator or uninstall ' + DisplayName + ' first.';
      Result := False;
      Exit;
    end;

    if not ShellExec('runas', UninsExe, '/VERYSILENT /NORESTART', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
    begin
      ErrMsg := 'Failed to launch elevated uninstaller for ' + DisplayName + ' (error ' + IntToStr(ResultCode) + ').';
      Result := False;
      Exit;
    end;

    WaitForUninstallCompletion(UninsExe, UninsRoot, UninstallKey, 30000);
    if RegKeyExists(UninsRoot, UninstallKey) then
    begin
      ErrMsg := DisplayName + ' could not be uninstalled. Please uninstall it manually before installing Meloberry.';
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

    WaitForUninstallCompletion(UninsExe, UninsRoot, UninstallKey, 30000);
    if RegKeyExists(UninsRoot, UninstallKey) then
    begin
      ErrMsg := DisplayName + ' uninstaller did not finish removing its installation entry within 30 seconds. Please uninstall it manually and retry.';
      Result := False;
      Exit;
    end;
  end;
end;

function InitializeSetup: Boolean;
var
  FoundVer, FoundLoc, FoundUnins: string;
  ScopeExisting, ScopeCurrent: string;
  ExpectedRoot, OppositeRoot, Cmp: Integer;
begin
  Result := True;
  InstallMode := imFresh;
  MaintenanceAction := maNone;
  SilentExit := False;
  ExistingVersion := '';
  ExistingUninstallCmd := '';
  SetArrayLength(PendingLegacyInstalls, 0);
  PendingLegacySummary := '';
  PendingLegacySuiteHadMelomg := False;
  LegacyUninstallConfirmed := False;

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

  if QueryUninstallRoot(OppositeRoot, UNIFIED_UNINSTALL_KEY, FoundVer, FoundLoc, FoundUnins) then
  begin
    SuppressibleMsgBox(
      'Meloberry (v' + FoundVer + ') is already installed for ' + ScopeExisting + '.' + #13#10 + #13#10 +
      'You are currently running setup for ' + ScopeCurrent + '. Please re-run this installer using the same installation scope (or uninstall the existing copy first) to avoid duplicate installations.',
      mbError, MB_OK, IDOK);
    Result := False;
    Exit;
  end;

  if QueryUninstallRoot(ExpectedRoot, UNIFIED_UNINSTALL_KEY, FoundVer, FoundLoc, FoundUnins) then
  begin
    ExistingVersion := FoundVer;
    ExistingUninstallCmd := FoundUnins;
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

  if DetectLegacyInstallations(PendingLegacySummary, PendingLegacySuiteHadMelomg) then
  begin
    if InstallMode <> imRepair then
    begin
      if not ConfirmLegacyRemoval then
      begin
        Result := False;
        Exit;
      end;
    end
    else if WizardSilent then
      LegacyUninstallConfirmed := True;
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  I: Integer;
  ErrMsg, MissingList: string;
  NeedDotNet, NeedWebView: Boolean;
begin
  Result := '';

  if WizardSilent and (not AllPrereqsSatisfied) and (not HasCmdSwitch('/SKIPPREREQS')) then
  begin
    NeedDotNet := not HasDotNet10Runtime;
    NeedWebView := not HasWebView2Runtime;

    MissingList := '';
    if NeedDotNet then
      MissingList := '.NET 10 Runtime (x64)';
    if NeedWebView then
    begin
      if MissingList <> '' then
        MissingList := MissingList + ' and ';
      MissingList := MissingList + 'Microsoft Edge WebView2 Runtime';
    end;
    Result :=
      'Missing required prerequisite(s): ' + MissingList + '. ' +
      'Install them manually first, or re-run silent setup with /SKIPPREREQS.';
    Exit;
  end;

  if LegacyUninstallConfirmed then
  begin
    for I := 0 to GetArrayLength(PendingLegacyInstalls) - 1 do
    begin
      if not RunLegacyUninstall(
        PendingLegacyInstalls[I].UninstallCmd,
        PendingLegacyInstalls[I].RootKey,
        PendingLegacyInstalls[I].UninstallKey,
        PendingLegacyInstalls[I].DisplayName,
        ErrMsg) then
      begin
        Result := ErrMsg;
        Exit;
      end;
    end;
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
          'This wizard installs Meloberry (Desktop GUI Studio + mby CLI) v{#AppVersion}.' + #13#10 + #13#10 +
          'Optional PDF figure extraction (MELOMG) can be installed separately via Meloberry-MELOMG-Setup.exe.';
      end;
    imUpdate:
      begin
        WizardForm.WelcomeLabel1.Caption := 'Update Meloberry to {#AppVersion}';
        WizardForm.WelcomeLabel2.Caption :=
          'Setup will update Meloberry (GUI Studio + mby CLI) from v' + ExistingVersion + ' to v{#AppVersion}.' + #13#10 + #13#10 +
          'Your existing settings, study workspaces, AppData, and any installed MELOMG module will be preserved.';
      end;
    imRepair:
      begin
        WizardForm.WelcomeLabel1.Caption := 'Meloberry {#AppVersion} is Already Installed';
        WizardForm.WelcomeLabel2.Caption :=
          'Meloberry v{#AppVersion} is already installed on this computer.' + #13#10 + #13#10 +
          'Click Next to repair the installation, uninstall Meloberry, or exit Setup.';
      end;
    imDowngrade:
      begin
        WizardForm.WelcomeLabel1.Caption := 'Downgrade Meloberry to {#AppVersion}';
        WizardForm.WelcomeLabel2.Caption :=
          'Warning: A newer version (Meloberry v' + ExistingVersion + ') is currently installed.' + #13#10 + #13#10 +
          'Continuing will replace it with v{#AppVersion}. Your settings, workspaces, and MELOMG module will be preserved.';
      end;
  end;

  MaintenancePage := CreateInputOptionPage(
    wpWelcome,
    'Program Maintenance',
    'Repair or remove Meloberry v{#AppVersion}.',
    'Meloberry v{#AppVersion} is already installed on this computer. Choose how you want to proceed:',
    True,
    False);
  MaintenancePage.Add('Repair or reinstall Meloberry v{#AppVersion}');
  MaintenancePage.Add('Uninstall Meloberry');
  MaintenancePage.Add('Exit Setup');
  MaintenancePage.SelectedValueIndex := 0;

  PrereqPage := CreateCustomPage(
    MaintenancePage.ID,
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

  TopPos := WebViewStatusLabel.Top + ScaleY(28);

  ManualDownloadBtn := TNewButton.Create(PrereqPage);
  ManualDownloadBtn.Parent := PrereqPage.Surface;
  ManualDownloadBtn.Left := 0;
  ManualDownloadBtn.Top := TopPos;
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
end;

procedure CancelButtonClick(CurPageID: Integer; var Cancel, Confirm: Boolean);
begin
  if SilentExit then
    Confirm := False;
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := False;
  if (MaintenancePage <> nil) and (PageID = MaintenancePage.ID) then
  begin
    Result := InstallMode <> imRepair;
    Exit;
  end;
  if (InstallMode <> imFresh) and ((PageID = wpLicense) or (PageID = wpSelectDir)) then
  begin
    Result := True;
    Exit;
  end;
  if (PrereqPage <> nil) and (PageID = PrereqPage.ID) then
    Result := AllPrereqsSatisfied;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  UninsExe: string;
  ResultCode: Integer;
begin
  Result := True;
  if (MaintenancePage <> nil) and (CurPageID = MaintenancePage.ID) then
  begin
    case MaintenancePage.SelectedValueIndex of
      0: MaintenanceAction := maRepair;
      1: MaintenanceAction := maUninstall;
      2: MaintenanceAction := maExit;
    end;

    if MaintenanceAction = maRepair then
    begin
      if (GetArrayLength(PendingLegacyInstalls) > 0) and (not LegacyUninstallConfirmed) then
      begin
        if not ConfirmLegacyRemoval then
        begin
          Result := False;
          Exit;
        end;
      end;
    end;

    if MaintenanceAction = maExit then
    begin
      SilentExit := True;
      WizardForm.Close;
      Result := False;
      Exit;
    end;

    if MaintenanceAction = maUninstall then
    begin
      UninsExe := RemoveQuotes(Trim(ExistingUninstallCmd));
      if (UninsExe <> '') and FileExists(UninsExe) then
      begin
        if Exec(UninsExe, '', '', SW_SHOWNORMAL, ewNoWait, ResultCode) then
        begin
          SilentExit := True;
          WizardForm.Close;
        end
        else
        begin
          SuppressibleMsgBox(
            'Failed to launch the uninstaller for Meloberry (error ' + IntToStr(ResultCode) + ').',
            mbError, MB_OK, IDOK);
        end;
      end
      else
      begin
        SuppressibleMsgBox(
          'Could not locate the uninstaller for Meloberry:' + #13#10 + ExistingUninstallCmd,
          mbError, MB_OK, IDOK);
      end;
      Result := False;
      Exit;
    end;
  end;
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
      imDowngrade: WizardForm.NextButton.Caption := '&Downgrade';
    end;
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
  begin
    if UpdatePathEntry(ExpandConstant('{app}'), WizardIsTaskSelected('addtopath')) then
      BroadcastEnvironmentChange;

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

procedure DeleteFileIfExists(FilePath: string);
begin
  if FileExists(FilePath) then
    DeleteFile(FilePath);
end;

function HasMeloberryAppData(AppDataDir: string): Boolean;
begin
  Result :=
    DirExists(AppDataDir + '\webview2') or
    DirExists(AppDataDir + '\presets') or
    DirExists(AppDataDir + '\review_deck_web') or
    FileExists(AppDataDir + '\app_settings.db') or
    FileExists(AppDataDir + '\app_settings.db-wal') or
    FileExists(AppDataDir + '\app_settings.db-shm') or
    FileExists(AppDataDir + '\review_schedule.db') or
    FileExists(AppDataDir + '\review_schedule.db-wal') or
    FileExists(AppDataDir + '\review_schedule.db-shm') or
    FileExists(AppDataDir + '\.mby_id_clock') or
    FileExists(AppDataDir + '\.mby_id_clock.lock');
end;

procedure CleanupMeloberryAppData(AppDataDir: string);
begin
  DelTree(AppDataDir + '\presets', True, True, True);
  DelTree(AppDataDir + '\review_deck_web', True, True, True);
  DeleteFileIfExists(AppDataDir + '\app_settings.db');
  DeleteFileIfExists(AppDataDir + '\app_settings.db-wal');
  DeleteFileIfExists(AppDataDir + '\app_settings.db-shm');
  DeleteFileIfExists(AppDataDir + '\review_schedule.db');
  DeleteFileIfExists(AppDataDir + '\review_schedule.db-wal');
  DeleteFileIfExists(AppDataDir + '\review_schedule.db-shm');
  DeleteFileIfExists(AppDataDir + '\.mby_id_clock');
  DeleteFileIfExists(AppDataDir + '\.mby_id_clock.lock');
end;

function DeleteWebView2Cache(AppDataDir: string): Boolean;
var
  CacheDir: string;
  Attempt: Integer;
begin
  CacheDir := AppDataDir + '\webview2';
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
  AppDataDir, PromptMsg: string;
  WebViewRemoved: Boolean;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    if UpdatePathEntry(ExpandConstant('{app}'), False) then
      BroadcastEnvironmentChange;

    if UninstallSilent then
      Exit;

    AppDataDir := ExpandConstant('{localappdata}\Meloberry');
    if (not DirExists(AppDataDir)) or (not HasMeloberryAppData(AppDataDir)) then
      Exit;

    PromptMsg :=
      'Do you also want to remove Meloberry user data from:' + #13#10 +
      AppDataDir + #13#10 + #13#10 +
      'This will delete:' + #13#10 +
      '  - webview2\ (browser profile cache)' + #13#10 +
      '  - presets\ & review_deck_web\ (custom workflow presets & cached review deck)' + #13#10 +
      '  - app_settings.db, review_schedule.db & .mby_id_clock* (Studio/CLI settings & review schedule)' + #13#10 + #13#10 +
      'Any MELOMG data/models will be preserved. Choose No to keep your settings for future installations.';

    if MsgBox(PromptMsg, mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
    begin
      WebViewRemoved := DeleteWebView2Cache(AppDataDir);
      CleanupMeloberryAppData(AppDataDir);
      RemoveDir(AppDataDir);
      if not WebViewRemoved then
        MsgBox(
          'Some WebView2 cache files in "' + AppDataDir + '\webview2" could not be removed because they are still in use.' + #13#10 + #13#10 +
          'You can safely delete that folder manually after closing any remaining Meloberry or WebView2 processes.',
          mbInformation, MB_OK);
    end;
  end;
end;
