; Meloberry Installer Script (Inno Setup 6)
; Builds Meloberry Complete (GUI + CLI + MELOMG), Standalone GUI, or Standalone CLI
;
; Examples:
;   iscc /DVariant=suite /DGuiVersion=0.4.0 /DCliVersion=0.4.0 /DMelomgVersion=2.6.0 scripts\meloberry.iss
;   iscc /DVariant=gui /DGuiVersion=0.4.0 scripts\meloberry.iss
;   iscc /DVariant=cli /DCliVersion=0.4.0 scripts\meloberry.iss

#ifndef Variant
  #define Variant "suite"
#endif

#ifndef GuiVersion
  #ifdef AppVersion
    #define GuiVersion AppVersion
  #else
    #define GuiVersion "0.4.0"
  #endif
#endif

#ifndef CliVersion
  #ifdef AppVersion
    #define CliVersion AppVersion
  #else
    #define CliVersion "0.4.0"
  #endif
#endif

#ifndef AppVersion
  #if Variant == "cli"
    #define AppVersion CliVersion
  #else
    #define AppVersion GuiVersion
  #endif
#endif

#ifndef MelomgVersion
  #define MelomgVersion "3.0.0"
#endif

#ifndef OutputDir
  #define OutputDir "..\app\installers"
#endif

#include "prereq-manifest.iss"

#if Variant != "cli" && Variant != "gui" && Variant != "suite"
  #error Variant must be "cli", "gui", or "suite" (pass /DVariant=cli, /DVariant=gui, or /DVariant=suite).
#endif

#if Variant == "cli"
  #define MyAppId "{{8C4E5D2B-4E1F-4A9E-9A77-2C8B6E01A101}"
  #define MyAppName "Meloberry CLI"
  #define MyAppVerName "Meloberry CLI " + CliVersion
  #define MyAppExeName "mby.exe"
  #define MyDefaultDir "{autopf}\Meloberry\CLI"
  #define MyOutputBase "Meloberry-CLI-" + CliVersion + "-Setup"
  #define MySetupIcon "..\icons\meloberry-cli.ico"
  #define MyWizardImage "..\icons\wizard-banner-cli.bmp"
  #define MyWizardSmallImage "..\icons\wizard-small-cli.bmp"
#elif Variant == "gui"
  #define MyAppId "{{5E2A9B1C-6D44-4F82-A31C-9B7E41D0C404}"
  #define MyAppName "Meloberry GUI Studio"
  #define MyAppVerName "Meloberry GUI Studio " + GuiVersion
  #define MyAppExeName "Meloberry.exe"
  #define MyDefaultDir "{autopf}\Meloberry\GUI"
  #define MyOutputBase "Meloberry-GUI-" + GuiVersion + "-Setup"
  #define MySetupIcon "..\icons\meloberry-gui.ico"
  #define MyWizardImage "..\icons\wizard-banner-gui.bmp"
  #define MyWizardSmallImage "..\icons\wizard-small-gui.bmp"
#else
  #define MyAppId "{{3A91C7F4-7B22-4C61-B19E-5F04D829B202}"
  #define MyAppName "Meloberry Complete"
  #define MyAppVerName "Meloberry Complete (GUI " + GuiVersion + ", CLI " + CliVersion + ", MELOMG " + MelomgVersion + ")"
  #define MyAppExeName "GUI\Meloberry.exe"
  #define MyDefaultDir "{autopf}\Meloberry"
  #define MyOutputBase "Meloberry-Complete-Setup"
  #define MySetupIcon "..\icons\meloberry-complete.ico"
  #define MyWizardImage "..\icons\wizard-banner-complete.bmp"
  #define MyWizardSmallImage "..\icons\wizard-small-complete.bmp"
#endif

[Setup]
AppId={#MyAppId}
AppName={#MyAppName}
#if Variant != "suite"
AppVersion={#AppVersion}
VersionInfoVersion={#AppVersion}.0
VersionInfoProductVersion={#AppVersion}
#endif
AppVerName={#MyAppVerName}
AppPublisher=Quartz Technologies
AppPublisherURL=https://github.com/doc-shashank/meloberry
AppSupportURL=https://github.com/doc-shashank/meloberry/issues
AppUpdatesURL=https://github.com/doc-shashank/meloberry/releases
VersionInfoCompany=Quartz Technologies
VersionInfoProductName={#MyAppName}
VersionInfoDescription={#MyAppName} Setup
VersionInfoCopyright=Copyright (C) 2025-2026 Quartz Technologies
DefaultDirName={#MyDefaultDir}
DefaultGroupName={#MyAppName}
DisableWelcomePage=no
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
Compression=lzma2/ultra64
InternalCompressLevel=ultra64
LZMAUseSeparateProcess=yes
SolidCompression=yes
WizardStyle=modern
WizardImageFile={#MyWizardImage}
WizardSmallImageFile={#MyWizardSmallImage}
LicenseFile=..\LICENSE.txt
SetupIconFile={#MySetupIcon}
OutputDir={#OutputDir}
OutputBaseFilename={#MyOutputBase}
ChangesEnvironment=yes
#if Variant == "suite"
UninstallDisplayIcon={app}\meloberry-complete.ico
#else
UninstallDisplayIcon={app}\{#MyAppExeName}
#endif
CloseApplications=yes
CloseApplicationsFilter=*.exe,*.dll
#if Variant == "suite" || Variant == "gui"
RestartApplications=yes
#endif

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

#if Variant == "suite"
[Components]
Name: "gui"; Description: "Meloberry GUI Studio (v{#GuiVersion})"; Types: full compact custom
Name: "cli"; Description: "Meloberry CLI (mby v{#CliVersion}) — Required for AI Agentic Pipeline"; Types: full custom
Name: "melomg"; Description: "Meloberry MELOMG (v{#MelomgVersion}) — Recommended for low-token PDF figure extraction"; Types: full custom
#endif

[Tasks]
#if Variant == "cli"
Name: "addtopath"; Description: "Add Meloberry CLI (mby) to PATH"; GroupDescription: "Environment (PATH):"
#elif Variant == "gui"
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "contextmenu"; Description: "Add 'Open folder in Meloberry' to Windows Explorer context menu"; GroupDescription: "Shell Integration:"; Flags: unchecked
#else
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Components: gui; Flags: unchecked
Name: "contextmenu"; Description: "Add 'Open folder in Meloberry' to Windows Explorer context menu"; GroupDescription: "Shell Integration:"; Components: gui; Flags: unchecked
Name: "addclitopath"; Description: "Add Meloberry CLI (mby) to PATH"; GroupDescription: "Environment (PATH):"; Components: cli
Name: "addmelomgtopath"; Description: "Add MELOMG (melomg) to PATH"; GroupDescription: "Environment (PATH):"; Components: melomg
#endif

[InstallDelete]
#if Variant == "cli"
Type: files; Name: "{app}\*.dll"
Type: files; Name: "{app}\*.json"
Type: filesandordirs; Name: "{app}\runtimes"
Type: filesandordirs; Name: "{app}\docs"
#elif Variant == "gui"
Type: files; Name: "{app}\*.dll"
Type: files; Name: "{app}\*.json"
Type: filesandordirs; Name: "{app}\runtimes"
Type: filesandordirs; Name: "{app}\WebAssets"
Type: filesandordirs; Name: "{app}\docs"
#else
Type: files; Name: "{app}\GUI\*.dll"; Components: gui
Type: files; Name: "{app}\GUI\*.json"; Components: gui
Type: filesandordirs; Name: "{app}\GUI\runtimes"; Components: gui
Type: filesandordirs; Name: "{app}\GUI\WebAssets"; Components: gui
Type: filesandordirs; Name: "{app}\GUI\docs"; Components: gui
Type: files; Name: "{app}\CLI\*.dll"; Components: cli
Type: files; Name: "{app}\CLI\*.json"; Components: cli
Type: filesandordirs; Name: "{app}\CLI\runtimes"; Components: cli
Type: filesandordirs; Name: "{app}\CLI\docs"; Components: cli
Type: files; Name: "{app}\MELOMG\*.dll"; Components: melomg
Type: files; Name: "{app}\MELOMG\*.json"; Components: melomg
Type: filesandordirs; Name: "{app}\MELOMG\runtimes"; Components: melomg
Type: filesandordirs; Name: "{app}\MELOMG\docs"; Components: melomg
Type: filesandordirs; Name: "{app}\GUI"; Components: not gui
Type: filesandordirs; Name: "{app}\CLI"; Components: not cli
Type: filesandordirs; Name: "{app}\MELOMG"; Components: not melomg
Type: files; Name: "{autoprograms}\{#MyAppName}.lnk"; Components: not gui
Type: files; Name: "{autodesktop}\{#MyAppName}.lnk"; Components: not gui
#endif

[Files]
Source: "..\LICENSE.txt"; DestDir: "{app}"; Flags: ignoreversion
#if Variant == "cli"
Source: "..\app\cli\*"; DestDir: "{app}"; Excludes: "*.pdb,*.xml"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\docs\cli\*.md"; DestDir: "{app}\docs"; Flags: ignoreversion
#elif Variant == "gui"
Source: "..\app\gui\*"; DestDir: "{app}"; Excludes: "*.pdb,*.xml"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\docs\GUI.md"; DestDir: "{app}\docs"; Flags: ignoreversion
#else
Source: "..\icons\meloberry-complete.ico"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\app\gui\*"; DestDir: "{app}\GUI"; Excludes: "*.pdb,*.xml"; Flags: ignoreversion recursesubdirs createallsubdirs; Components: gui
Source: "..\docs\GUI.md"; DestDir: "{app}\GUI\docs"; Flags: ignoreversion; Components: gui
Source: "..\app\cli\*"; DestDir: "{app}\CLI"; Excludes: "*.pdb,*.xml"; Flags: ignoreversion recursesubdirs createallsubdirs; Components: cli
Source: "..\docs\cli\*.md"; DestDir: "{app}\CLI\docs"; Flags: ignoreversion; Components: cli
Source: "..\app\melomg\*"; DestDir: "{app}\MELOMG"; Excludes: "*.pdb,*.xml"; Flags: ignoreversion recursesubdirs createallsubdirs; Components: melomg
Source: "..\modules\melomg\README.md"; DestDir: "{app}\MELOMG"; Flags: ignoreversion; Components: melomg
Source: "..\modules\melomg\docs\*.md"; DestDir: "{app}\MELOMG\docs"; Flags: ignoreversion; Components: melomg
#endif

[Icons]
#if Variant == "gui"
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon
#elif Variant == "suite"
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Components: gui
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon; Components: gui
#endif

#if Variant == "gui"
[Registry]
Root: HKA; Subkey: "Software\Classes\Directory\shell\MeloberryOpen"; ValueType: string; ValueName: ""; ValueData: "Open folder in Meloberry"; Tasks: contextmenu; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\Directory\shell\MeloberryOpen"; ValueType: string; ValueName: "Icon"; ValueData: """{app}\Meloberry.exe"",0"; Tasks: contextmenu
Root: HKA; Subkey: "Software\Classes\Directory\shell\MeloberryOpen\command"; ValueType: string; ValueName: ""; ValueData: """{app}\Meloberry.exe"" --workspace ""%1\."""; Tasks: contextmenu
Root: HKA; Subkey: "Software\Classes\Directory\Background\shell\MeloberryOpen"; ValueType: string; ValueName: ""; ValueData: "Open folder in Meloberry"; Tasks: contextmenu; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\Directory\Background\shell\MeloberryOpen"; ValueType: string; ValueName: "Icon"; ValueData: """{app}\Meloberry.exe"",0"; Tasks: contextmenu
Root: HKA; Subkey: "Software\Classes\Directory\Background\shell\MeloberryOpen\command"; ValueType: string; ValueName: ""; ValueData: """{app}\Meloberry.exe"" --workspace ""%V\."""; Tasks: contextmenu
#elif Variant == "suite"
[Registry]
Root: HKA; Subkey: "Software\Classes\Directory\shell\MeloberryOpen"; ValueType: string; ValueName: ""; ValueData: "Open folder in Meloberry"; Tasks: contextmenu; Components: gui; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\Directory\shell\MeloberryOpen"; ValueType: string; ValueName: "Icon"; ValueData: """{app}\GUI\Meloberry.exe"",0"; Tasks: contextmenu; Components: gui
Root: HKA; Subkey: "Software\Classes\Directory\shell\MeloberryOpen\command"; ValueType: string; ValueName: ""; ValueData: """{app}\GUI\Meloberry.exe"" --workspace ""%1\."""; Tasks: contextmenu; Components: gui
Root: HKA; Subkey: "Software\Classes\Directory\Background\shell\MeloberryOpen"; ValueType: string; ValueName: ""; ValueData: "Open folder in Meloberry"; Tasks: contextmenu; Components: gui; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\Directory\Background\shell\MeloberryOpen"; ValueType: string; ValueName: "Icon"; ValueData: """{app}\GUI\Meloberry.exe"",0"; Tasks: contextmenu; Components: gui
Root: HKA; Subkey: "Software\Classes\Directory\Background\shell\MeloberryOpen\command"; ValueType: string; ValueName: ""; ValueData: """{app}\GUI\Meloberry.exe"" --workspace ""%V\."""; Tasks: contextmenu; Components: gui
Root: HKA; Subkey: "Software\Meloberry\Complete"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Meloberry\Complete"; ValueType: string; ValueName: "GuiVersion"; ValueData: "{#GuiVersion}"; Components: gui
Root: HKA; Subkey: "Software\Meloberry\Complete"; ValueType: string; ValueName: "CliVersion"; ValueData: "{#CliVersion}"; Components: cli
Root: HKA; Subkey: "Software\Meloberry\Complete"; ValueType: string; ValueName: "MelomgVersion"; ValueData: "{#MelomgVersion}"; Components: melomg
#endif

[Run]
#if Variant == "gui"
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent
#elif Variant == "suite"
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent; Components: gui
#endif

[Code]
const
  SUITE_UNINSTALL_KEY = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{3A91C7F4-7B22-4C61-B19E-5F04D829B202}_is1';
  GUI_UNINSTALL_KEY = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{5E2A9B1C-6D44-4F82-A31C-9B7E41D0C404}_is1';
  CLI_UNINSTALL_KEY = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{8C4E5D2B-4E1F-4A9E-9A77-2C8B6E01A101}_is1';
  MELOMG_UNINSTALL_KEY = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{D71F4A92-9E30-4B18-8E55-6A12C489E303}_is1';
  COMPLETE_STATE_KEY = 'Software\Meloberry\Complete';
  WEBVIEW2_CLIENT_KEY = 'Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}';
  DOTNET_RUNTIME_URL = '{#DotNet10RuntimeUrl}';
  DOTNET_RUNTIME_FILE = '{#DotNet10RuntimeFile}';
  DOTNET_RUNTIME_SHA256 = '{#DotNet10RuntimeSha256}';
  DOTNET_RUNTIME_ARGS = '{#DotNet10RuntimeArgs}';
  DOTNET_DOWNLOAD_URL = '{#DotNet10ManualUrl}';
  WEBVIEW2_RUNTIME_URL = '{#WebView2RuntimeUrl}';
  WEBVIEW2_RUNTIME_FILE = '{#WebView2RuntimeFile}';
  WEBVIEW2_RUNTIME_SHA256 = '{#WebView2RuntimeSha256}';
  WEBVIEW2_RUNTIME_ARGS = '{#WebView2RuntimeArgs}';
  WEBVIEW2_DOWNLOAD_URL = '{#WebView2ManualUrl}';
  WM_SETTINGCHANGE = $001A;
  SMTO_ABORTIFHUNG = 2;

type
  TInstallMode = (imFresh, imUpdate, imRepair, imDowngrade);
  TMaintenanceAction = (maNone, maModify, maRepair, maUninstall, maExit);

var
  InstallMode: TInstallMode;
  ExistingVersion: string;
  ExistingLocation: string;
  ExistingUninstallCmd: string;
  MaintenancePage: TInputOptionWizardPage;
  MaintenanceAction: TMaintenanceAction;
  SilentExit: Boolean;
  PrereqPage: TWizardPage;
  DownloadPage: TDownloadWizardPage;
  DotNetStatusLabel: TNewStaticText;
  AutoInstallBtn: TNewButton;
  ManualDownloadBtn: TNewButton;
  RecheckBtn: TNewButton;
#if Variant == "suite" || Variant == "gui"
  WebViewStatusLabel: TNewStaticText;
#endif
#if Variant == "suite"
  SuiteHasGui: Boolean;
  SuiteHasCli: Boolean;
  SuiteHasMelomg: Boolean;
  InstalledGuiVer: string;
  InstalledCliVer: string;
  InstalledMelomgVer: string;
  ComponentDiffSummary: string;
  ComponentsSynced: Boolean;
  PendingRemoveGuiUninstall: string;
  PendingRemoveGuiRoot: Integer;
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
#elif Variant == "gui"
  Result := GUI_UNINSTALL_KEY;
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

#if Variant == "suite" || Variant == "gui"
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

function NeedsWebView2: Boolean;
begin
#if Variant == "gui"
  Result := True;
#elif Variant == "suite"
  Result := WizardIsComponentSelected('gui');
#else
  Result := False;
#endif
end;

function AllPrereqsSatisfied: Boolean;
begin
  Result := HasDotNet10Runtime;
#if Variant == "suite" || Variant == "gui"
  if NeedsWebView2 then
    Result := Result and HasWebView2Runtime;
#endif
end;

function OnDownloadProgress(const Url, FileName: String; const Progress, ProgressMax: Int64): Boolean;
begin
  Result := True;
end;

procedure LayoutPrereqPage;
var
  TopPos: Integer;
begin
  if AutoInstallBtn = nil then
    Exit;

  TopPos := DotNetStatusLabel.Top + DotNetStatusLabel.Height + ScaleY(12);

#if Variant == "suite" || Variant == "gui"
  if WebViewStatusLabel <> nil then
  begin
    WebViewStatusLabel.Top := TopPos;
    TopPos := WebViewStatusLabel.Top + WebViewStatusLabel.Height + ScaleY(16);
  end;
#endif

  AutoInstallBtn.Top := TopPos;
  TopPos := AutoInstallBtn.Top + AutoInstallBtn.Height + ScaleY(10);
  ManualDownloadBtn.Top := TopPos;
  RecheckBtn.Top := TopPos;
end;

procedure RefreshPrereqPage;
var
  HasDotNet, AnyMissing: Boolean;
#if Variant == "suite" || Variant == "gui"
  HasWebView, NeedWebView: Boolean;
#endif
begin
  HasDotNet := HasDotNet10Runtime;
  if HasDotNet then
    DotNetStatusLabel.Caption := '[OK] .NET 10 Runtime (x64) is installed.'
  else
    DotNetStatusLabel.Caption := '[MISSING] .NET 10 Runtime (x64) was not detected. Required to run {#MyAppName}.';

  AnyMissing := not HasDotNet;

#if Variant == "suite" || Variant == "gui"
  NeedWebView := NeedsWebView2;
  HasWebView := HasWebView2Runtime;
  if not NeedWebView then
    WebViewStatusLabel.Caption := '[OPTIONAL] Microsoft Edge WebView2 Runtime (not required for selected components).'
  else if HasWebView then
    WebViewStatusLabel.Caption := '[OK] Microsoft Edge WebView2 Runtime is installed.'
  else
  begin
    WebViewStatusLabel.Caption := '[MISSING] Microsoft Edge WebView2 Runtime was not detected. Required for Meloberry GUI Studio.';
    AnyMissing := True;
  end;
#endif

  AutoInstallBtn.Enabled := AnyMissing;
  ManualDownloadBtn.Enabled := AnyMissing;
  LayoutPrereqPage;
end;

function RunElevatedPrereqInstaller(InstallerPath, Args: string; var ResultCode: Integer): Boolean;
begin
  if IsAdminInstallMode then
    Result := Exec(InstallerPath, Args, '', SW_HIDE, ewWaitUntilTerminated, ResultCode)
  else
    Result := ShellExec('runas', InstallerPath, Args, '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;

procedure AutoInstallPrereqsClick(Sender: TObject);
var
  NeedDotNet, NeedWebView, Ok: Boolean;
  ConfirmMsg, InstallerPath: string;
  ResultCode: Integer;
begin
  NeedDotNet := not HasDotNet10Runtime;
  NeedWebView := False;
#if Variant == "suite" || Variant == "gui"
  NeedWebView := NeedsWebView2 and (not HasWebView2Runtime);
#endif

  if (not NeedDotNet) and (not NeedWebView) then
  begin
    RefreshPrereqPage;
    Exit;
  end;

  ConfirmMsg := 'Setup will download and install the following missing runtime(s) from Microsoft:' + #13#10 + #13#10;
  if NeedDotNet then
    ConfirmMsg := ConfirmMsg + '  - .NET {#DotNet10RuntimeVersion} Runtime (x64) (' + DOTNET_RUNTIME_FILE + ')' + #13#10;
  if NeedWebView then
    ConfirmMsg := ConfirmMsg + '  - Microsoft Edge WebView2 Runtime (' + WEBVIEW2_RUNTIME_FILE + ')' + #13#10;
  ConfirmMsg := ConfirmMsg + #13#10 + 'Administrator approval (UAC) may be requested to install system runtimes. Do you want to proceed?';

  if SuppressibleMsgBox(ConfirmMsg, mbConfirmation, MB_YESNO or MB_DEFBUTTON1, IDYES) <> IDYES then
    Exit;

  DownloadPage.Clear;
  if NeedDotNet then
    DownloadPage.Add(DOTNET_RUNTIME_URL, DOTNET_RUNTIME_FILE, DOTNET_RUNTIME_SHA256);
  if NeedWebView then
    DownloadPage.Add(WEBVIEW2_RUNTIME_URL, WEBVIEW2_RUNTIME_FILE, WEBVIEW2_RUNTIME_SHA256);

  DownloadPage.Show;
  Ok := False;
  try
    try
      DownloadPage.Download;
      Ok := True;
    except
      SuppressibleMsgBox(
        'Failed to download or verify required runtime(s):' + #13#10 + #13#10 +
        GetExceptionMessage + #13#10 + #13#10 +
        'You can retry or click "Manual Download..." to install them from Microsoft directly.',
        mbError, MB_OK, IDOK);
    end;
  finally
    DownloadPage.Hide;
  end;

  if Ok then
  begin
    if NeedDotNet then
    begin
      InstallerPath := ExpandConstant('{tmp}\') + DOTNET_RUNTIME_FILE;
      if RunElevatedPrereqInstaller(InstallerPath, DOTNET_RUNTIME_ARGS, ResultCode) then
      begin
        if IsAdminInstallMode and (ResultCode <> 0) and (ResultCode <> 3010) then
          SuppressibleMsgBox(
            '.NET 10 Runtime installer exited with code ' + IntToStr(ResultCode) + '.',
            mbError, MB_OK, IDOK)
        else if (not IsAdminInstallMode) and (not HasDotNet10Runtime) then
          SuppressibleMsgBox(
            '.NET 10 Runtime was still not detected after running the installer.' + #13#10 + #13#10 +
            'The runtime installer may have failed or been cancelled. You can retry or click "Manual Download..." to install it directly from Microsoft.',
            mbError, MB_OK, IDOK);
      end
      else
        SuppressibleMsgBox(
          'Failed to launch .NET 10 Runtime installer (error ' + IntToStr(ResultCode) + '). If UAC was cancelled, retry or use "Manual Download...".',
          mbError, MB_OK, IDOK);
    end;

#if Variant == "suite" || Variant == "gui"
    if NeedWebView then
    begin
      InstallerPath := ExpandConstant('{tmp}\') + WEBVIEW2_RUNTIME_FILE;
      if RunElevatedPrereqInstaller(InstallerPath, WEBVIEW2_RUNTIME_ARGS, ResultCode) then
      begin
        if IsAdminInstallMode and (ResultCode <> 0) and (ResultCode <> 3010) then
          SuppressibleMsgBox(
            'WebView2 Runtime installer exited with code ' + IntToStr(ResultCode) + '.',
            mbError, MB_OK, IDOK)
        else if (not IsAdminInstallMode) and (not HasWebView2Runtime) then
          SuppressibleMsgBox(
            'Microsoft Edge WebView2 Runtime was still not detected after running the installer.' + #13#10 + #13#10 +
            'The runtime installer may have failed or been cancelled. You can retry or click "Manual Download..." to install it directly from Microsoft.',
            mbError, MB_OK, IDOK);
      end
      else
        SuppressibleMsgBox(
          'Failed to launch WebView2 Runtime installer (error ' + IntToStr(ResultCode) + '). If UAC was cancelled, retry or use "Manual Download...".',
          mbError, MB_OK, IDOK);
    end;
#endif
  end;

  RefreshPrereqPage;
end;

procedure ManualDownloadClick(Sender: TObject);
var
  ErrCode: Integer;
begin
  if not HasDotNet10Runtime then
    ShellExec('open', DOTNET_DOWNLOAD_URL, '', '', SW_SHOWNORMAL, ewNoWait, ErrCode);
#if Variant == "suite" || Variant == "gui"
  if NeedsWebView2 and (not HasWebView2Runtime) then
    ShellExec('open', WEBVIEW2_DOWNLOAD_URL, '', '', SW_SHOWNORMAL, ewNoWait, ErrCode);
#endif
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

#if Variant == "suite"
function StripBuildSegment(Ver: string): string;
var
  S: string;
  Dot1, Dot2, Dot3: Integer;
begin
  S := Trim(Ver);
  Dot1 := Pos('.', S);
  if Dot1 > 0 then
  begin
    Dot2 := Pos('.', Copy(S, Dot1 + 1, Length(S)));
    if Dot2 > 0 then
    begin
      Dot2 := Dot1 + Dot2;
      Dot3 := Pos('.', Copy(S, Dot2 + 1, Length(S)));
      if Dot3 > 0 then
      begin
        Dot3 := Dot2 + Dot3;
        Result := Copy(S, 1, Dot3 - 1);
        Exit;
      end;
    end;
  end;
  Result := S;
end;

function QueryCompleteComponentVer(RootKey: Integer; ValueName, FallbackVer, ExeRelPath: string): string;
var
  Val, FileVer, FullExePath: string;
begin
  Result := '';
  if RegQueryStringValue(RootKey, COMPLETE_STATE_KEY, ValueName, Val) and (Trim(Val) <> '') then
  begin
    Result := StripBuildSegment(Val);
    Exit;
  end;
  if (ExeRelPath <> '') and (ExistingLocation <> '') then
  begin
    FullExePath := AddBackslash(ExistingLocation) + ExeRelPath;
    if FileExists(FullExePath) and GetVersionNumbersString(FullExePath, FileVer) and (Trim(FileVer) <> '') then
    begin
      Result := StripBuildSegment(FileVer);
      Exit;
    end;
  end;
  if FallbackVer <> '' then
    Result := StripBuildSegment(FallbackVer)
  else
    Result := '0.0.0';
end;

function FormatComponentDiffLine(DisplayName, InstalledVer, IncomingVer: string; Cmp: Integer): string;
begin
  if Cmp = 0 then
    Result := '  - ' + DisplayName + ': v' + InstalledVer + ' (unchanged)' + #13#10
  else
    Result := '  - ' + DisplayName + ': v' + InstalledVer + ' -> v' + IncomingVer + #13#10;
end;

function InstalledSuiteSummary: string;
begin
  if ComponentDiffSummary <> '' then
  begin
    Result := ComponentDiffSummary;
    Exit;
  end;
  Result := '';
  if SuiteHasGui then
    Result := Result + '  - Meloberry GUI Studio (v{#GuiVersion})' + #13#10;
  if SuiteHasCli then
    Result := Result + '  - Meloberry CLI (mby v{#CliVersion})' + #13#10;
  if SuiteHasMelomg then
    Result := Result + '  - Meloberry MELOMG (v{#MelomgVersion})' + #13#10;
  if Result = '' then
    Result := '  (No component binaries detected in ' + ExistingLocation + ')' + #13#10;
end;

procedure SyncSuiteComponentsAndLabels(ForceSyncChecked: Boolean);
var
  GuiRoot, CliRoot, MelomgRoot: Integer;
  GuiVer, GuiLoc, GuiUnins: string;
  CliVer, CliLoc, CliUnins: string;
  MelomgVer, MelomgLoc, MelomgUnins: string;
  GuiTag, CliTag, MelomgTag: string;
begin
  if WizardForm.ComponentsList.Items.Count < 3 then
    Exit;

  if ForceSyncChecked or ((InstallMode <> imFresh) and (not ComponentsSynced)) then
  begin
    WizardForm.ComponentsList.Checked[0] := SuiteHasGui;
    WizardForm.ComponentsList.Checked[1] := SuiteHasCli;
    WizardForm.ComponentsList.Checked[2] := SuiteHasMelomg;
    ComponentsSynced := True;
  end;

  GuiTag := '';
  CliTag := '';
  MelomgTag := '';

  if InstallMode <> imFresh then
  begin
    if SuiteHasGui then
      GuiTag := ' [Installed]'
    else if FindInstalledEntry(GUI_UNINSTALL_KEY, GuiRoot, GuiVer, GuiLoc, GuiUnins) then
      GuiTag := ' [Standalone v' + GuiVer + ' installed]'
    else
      GuiTag := ' [Not installed]';

    if SuiteHasCli then
      CliTag := ' [Installed]'
    else if FindInstalledEntry(CLI_UNINSTALL_KEY, CliRoot, CliVer, CliLoc, CliUnins) then
      CliTag := ' [Standalone v' + CliVer + ' installed]'
    else
      CliTag := ' [Not installed]';

    if SuiteHasMelomg then
      MelomgTag := ' [Installed]'
    else if FindInstalledEntry(MELOMG_UNINSTALL_KEY, MelomgRoot, MelomgVer, MelomgLoc, MelomgUnins) then
      MelomgTag := ' [Standalone v' + MelomgVer + ' installed]'
    else
      MelomgTag := ' [Not installed]';
  end;

  WizardForm.ComponentsList.ItemCaption[0] := 'Meloberry GUI Studio (v{#GuiVersion})' + GuiTag;
  WizardForm.ComponentsList.ItemCaption[1] := 'Meloberry CLI (mby v{#CliVersion}) — Required for AI Agentic Pipeline' + CliTag;
  WizardForm.ComponentsList.ItemCaption[2] := 'Meloberry MELOMG (v{#MelomgVersion}) — Recommended for low-token PDF figure extraction' + MelomgTag;
end;
#endif

function InitializeSetup: Boolean;
var
  FoundVer, FoundLoc, FoundUnins: string;
  ScopeExisting, ScopeCurrent: string;
  ExpectedRoot, OppositeRoot, Cmp: Integer;
#if Variant == "suite"
  HasUpgrade, HasDowngrade: Boolean;
#elif Variant == "cli" || Variant == "gui"
  SuiteRoot: Integer;
  SuiteVer, SuiteLoc, SuiteUnins: string;
#endif
begin
  Result := True;
  InstallMode := imFresh;
  MaintenanceAction := maNone;
  SilentExit := False;
  ExistingVersion := '';
  ExistingLocation := '';
  ExistingUninstallCmd := '';
#if Variant == "suite"
  SuiteHasGui := False;
  SuiteHasCli := False;
  SuiteHasMelomg := False;
  InstalledGuiVer := '';
  InstalledCliVer := '';
  InstalledMelomgVer := '';
  ComponentDiffSummary := '';
  ComponentsSynced := False;
#endif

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
      '{#MyAppName} is already installed for ' + ScopeExisting + '.' + #13#10 + #13#10 +
      'You are currently running setup for ' + ScopeCurrent + '. Please re-run this installer using the same installation scope (or uninstall the existing copy first) to avoid duplicate installations.',
      mbError, MB_OK, IDOK);
    Result := False;
    Exit;
  end;

  if QueryUninstallRoot(ExpectedRoot, CurrentVariantUninstallKey, FoundVer, FoundLoc, FoundUnins) then
  begin
    ExistingVersion := FoundVer;
    ExistingLocation := FoundLoc;
    ExistingUninstallCmd := FoundUnins;

#if Variant == "suite"
    if ExistingLocation <> '' then
    begin
      SuiteHasGui := FileExists(AddBackslash(ExistingLocation) + 'GUI\Meloberry.exe');
      SuiteHasCli := FileExists(AddBackslash(ExistingLocation) + 'CLI\mby.exe');
      SuiteHasMelomg := FileExists(AddBackslash(ExistingLocation) + 'MELOMG\melomg.exe');
    end;

    HasUpgrade := False;
    HasDowngrade := False;
    ComponentDiffSummary := '';

    if SuiteHasGui then
    begin
      InstalledGuiVer := QueryCompleteComponentVer(ExpectedRoot, 'GuiVersion', FoundVer, 'GUI\Meloberry.exe');
      if CompareSemVer(InstalledGuiVer, '{#GuiVersion}', Cmp) then
      begin
        if Cmp < 0 then HasUpgrade := True
        else if Cmp > 0 then HasDowngrade := True;
        ComponentDiffSummary := ComponentDiffSummary + FormatComponentDiffLine('Meloberry GUI Studio', InstalledGuiVer, '{#GuiVersion}', Cmp);
      end
      else
        ComponentDiffSummary := ComponentDiffSummary + '  - Meloberry GUI Studio: v' + InstalledGuiVer + ' -> v{#GuiVersion}' + #13#10;
    end;

    if SuiteHasCli then
    begin
      InstalledCliVer := QueryCompleteComponentVer(ExpectedRoot, 'CliVersion', FoundVer, 'CLI\mby.exe');
      if CompareSemVer(InstalledCliVer, '{#CliVersion}', Cmp) then
      begin
        if Cmp < 0 then HasUpgrade := True
        else if Cmp > 0 then HasDowngrade := True;
        ComponentDiffSummary := ComponentDiffSummary + FormatComponentDiffLine('Meloberry CLI (mby)', InstalledCliVer, '{#CliVersion}', Cmp);
      end
      else
        ComponentDiffSummary := ComponentDiffSummary + '  - Meloberry CLI (mby): v' + InstalledCliVer + ' -> v{#CliVersion}' + #13#10;
    end;

    if SuiteHasMelomg then
    begin
      InstalledMelomgVer := QueryCompleteComponentVer(ExpectedRoot, 'MelomgVersion', '', 'MELOMG\melomg.exe');
      if CompareSemVer(InstalledMelomgVer, '{#MelomgVersion}', Cmp) then
      begin
        if Cmp < 0 then HasUpgrade := True
        else if Cmp > 0 then HasDowngrade := True;
        ComponentDiffSummary := ComponentDiffSummary + FormatComponentDiffLine('Meloberry MELOMG', InstalledMelomgVer, '{#MelomgVersion}', Cmp);
      end
      else
        ComponentDiffSummary := ComponentDiffSummary + '  - Meloberry MELOMG: v' + InstalledMelomgVer + ' -> v{#MelomgVersion}' + #13#10;
    end;

    if HasUpgrade then
      InstallMode := imUpdate
    else if HasDowngrade then
      InstallMode := imDowngrade
    else
      InstallMode := imRepair;
#else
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
#endif
  end;

#if Variant == "cli"
  if FindInstalledEntry(SUITE_UNINSTALL_KEY, SuiteRoot, SuiteVer, SuiteLoc, SuiteUnins) then
  begin
    if (SuiteLoc <> '') and FileExists(AddBackslash(SuiteLoc) + 'CLI\mby.exe') then
    begin
      if SuppressibleMsgBox(
        'Meloberry Complete is already installed at:' + #13#10 +
        SuiteLoc + #13#10 + #13#10 +
        'Meloberry Complete already includes mby.exe. Installing Standalone CLI separately may cause PATH conflicts.' + #13#10 + #13#10 +
        'Do you still want to continue with Standalone CLI installation?',
        mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDNO then
      begin
        Result := False;
        Exit;
      end;
    end;
  end;
#elif Variant == "gui"
  if FindInstalledEntry(SUITE_UNINSTALL_KEY, SuiteRoot, SuiteVer, SuiteLoc, SuiteUnins) then
  begin
    if (SuiteLoc <> '') and FileExists(AddBackslash(SuiteLoc) + 'GUI\Meloberry.exe') then
    begin
      if SuppressibleMsgBox(
        'Meloberry Complete is already installed at:' + #13#10 +
        SuiteLoc + #13#10 + #13#10 +
        'Meloberry Complete already includes Meloberry GUI Studio. Installing Standalone GUI separately may create duplicate shortcuts and context menu entries.' + #13#10 + #13#10 +
        'Do you still want to continue with Standalone GUI installation?',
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
  PrereqAfterPageId: Integer;
begin
#if Variant == "suite"
  case InstallMode of
    imFresh:
      begin
        WizardForm.WelcomeLabel1.Caption := 'Welcome to Meloberry Complete Setup';
        WizardForm.WelcomeLabel2.Caption :=
          'This wizard installs Meloberry Complete components:' + #13#10 +
          '  - Meloberry GUI Studio v{#GuiVersion}' + #13#10 +
          '  - Meloberry CLI (mby) v{#CliVersion}' + #13#10 +
          '  - Meloberry MELOMG v{#MelomgVersion}' + #13#10 + #13#10 +
          'You can select any combination of components on the next steps.';
      end;
    imUpdate:
      begin
        WizardForm.WelcomeLabel1.Caption := 'Update Meloberry Complete';
        WizardForm.WelcomeLabel2.Caption :=
          'Setup detected component updates for your Meloberry Complete installation:' + #13#10 +
          InstalledSuiteSummary + #13#10 +
          'Your existing settings, study workspaces, and AppData will be preserved.';
      end;
    imRepair:
      begin
        WizardForm.WelcomeLabel1.Caption := 'Meloberry Complete is Already Installed';
        WizardForm.WelcomeLabel2.Caption :=
          'Meloberry Complete is already installed at:' + #13#10 +
          ExistingLocation + #13#10 + #13#10 +
          'Installed component status:' + #13#10 +
          InstalledSuiteSummary + #13#10 +
          'Click Next to modify components, repair files, uninstall, or exit.';
      end;
    imDowngrade:
      begin
        WizardForm.WelcomeLabel1.Caption := 'Downgrade Meloberry Complete';
        WizardForm.WelcomeLabel2.Caption :=
          'Warning: Newer component version(s) are currently installed:' + #13#10 +
          InstalledSuiteSummary + #13#10 +
          'Continuing will replace them with GUI v{#GuiVersion}, CLI v{#CliVersion}, and MELOMG v{#MelomgVersion}.';
      end;
  end;
#else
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
        WizardForm.WelcomeLabel1.Caption := '{#MyAppName} {#AppVersion} is Already Installed';
        WizardForm.WelcomeLabel2.Caption :=
          '{#MyAppName} v{#AppVersion} is already installed on this computer.' + #13#10 + #13#10 +
          'Click Next to repair the installation, uninstall {#MyAppName}, or exit Setup.';
      end;
    imDowngrade:
      begin
        WizardForm.WelcomeLabel1.Caption := 'Downgrade {#MyAppName} to {#AppVersion}';
        WizardForm.WelcomeLabel2.Caption :=
          'Warning: A newer version ({#MyAppName} v' + ExistingVersion + ') is currently installed.' + #13#10 + #13#10 +
          'Continuing will replace it with v{#AppVersion}. Your settings and workspaces will be preserved.';
      end;
  end;
#endif

#if Variant == "suite"
  MaintenancePage := CreateInputOptionPage(
    wpWelcome,
    'Program Maintenance',
    'Modify, repair, or remove Meloberry Complete.',
    'Meloberry Complete is already installed on this computer. Choose how you want to proceed:',
    True,
    False);
  MaintenancePage.Add('Modify components (add or remove GUI Studio, CLI, and MELOMG)');
  MaintenancePage.Add('Repair or reinstall currently installed components');
  MaintenancePage.Add('Uninstall Meloberry Complete');
  MaintenancePage.Add('Exit Setup');
  MaintenancePage.SelectedValueIndex := 0;
  PrereqAfterPageId := wpSelectComponents;
#else
  MaintenancePage := CreateInputOptionPage(
    wpWelcome,
    'Program Maintenance',
    'Modify, repair, or remove {#MyAppName} v{#AppVersion}.',
    '{#MyAppName} v{#AppVersion} is already installed on this computer. Choose how you want to proceed:',
    True,
    False);
  MaintenancePage.Add('Repair or reinstall {#MyAppName} v{#AppVersion}');
  MaintenancePage.Add('Uninstall {#MyAppName}');
  MaintenancePage.Add('Exit Setup');
  MaintenancePage.SelectedValueIndex := 0;
  PrereqAfterPageId := MaintenancePage.ID;
#endif

  DownloadPage := CreateDownloadPage(SetupMessage(msgWizardPreparing), SetupMessage(msgPreparingDesc), @OnDownloadProgress);

  PrereqPage := CreateCustomPage(
    PrereqAfterPageId,
    'Runtime Prerequisites',
    'Checking required system runtimes before installing {#MyAppName}.');

  InfoLabel := TNewStaticText.Create(PrereqPage);
  InfoLabel.Parent := PrereqPage.Surface;
  InfoLabel.Left := 0;
  InfoLabel.Top := 0;
  InfoLabel.Width := PrereqPage.SurfaceWidth;
  InfoLabel.WordWrap := True;
  InfoLabel.Caption :=
    'One or more required runtimes were not detected. You can download and install them automatically below (with SHA-256 verification), install them manually, or click Next to continue anyway.';

  TopPos := InfoLabel.Top + InfoLabel.Height + ScaleY(16);

  DotNetStatusLabel := TNewStaticText.Create(PrereqPage);
  DotNetStatusLabel.Parent := PrereqPage.Surface;
  DotNetStatusLabel.Left := 0;
  DotNetStatusLabel.Top := TopPos;
  DotNetStatusLabel.Width := PrereqPage.SurfaceWidth;
  DotNetStatusLabel.WordWrap := True;

  TopPos := DotNetStatusLabel.Top + ScaleY(24);

#if Variant == "suite" || Variant == "gui"
  WebViewStatusLabel := TNewStaticText.Create(PrereqPage);
  WebViewStatusLabel.Parent := PrereqPage.Surface;
  WebViewStatusLabel.Left := 0;
  WebViewStatusLabel.Top := TopPos;
  WebViewStatusLabel.Width := PrereqPage.SurfaceWidth;
  WebViewStatusLabel.WordWrap := True;

  TopPos := WebViewStatusLabel.Top + ScaleY(28);
#endif

  AutoInstallBtn := TNewButton.Create(PrereqPage);
  AutoInstallBtn.Parent := PrereqPage.Surface;
  AutoInstallBtn.Left := 0;
  AutoInstallBtn.Top := TopPos;
  AutoInstallBtn.Width := ScaleX(240);
  AutoInstallBtn.Height := ScaleY(28);
  AutoInstallBtn.Caption := 'Download && Install Missing Runtimes...';
  AutoInstallBtn.OnClick := @AutoInstallPrereqsClick;

  ManualDownloadBtn := TNewButton.Create(PrereqPage);
  ManualDownloadBtn.Parent := PrereqPage.Surface;
  ManualDownloadBtn.Left := 0;
  ManualDownloadBtn.Top := AutoInstallBtn.Top + ScaleY(36);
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
#if Variant == "suite"
  if PageID = wpSelectComponents then
  begin
    if (InstallMode = imRepair) and (MaintenanceAction = maRepair) then
    begin
      Result := True;
      Exit;
    end;
  end;
#endif
  if (PrereqPage <> nil) and (PageID = PrereqPage.ID) then
    Result := AllPrereqsSatisfied;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
#if Variant == "suite"
  if CurPageID = wpSelectComponents then
  begin
    SyncSuiteComponentsAndLabels(False);
    if (InstallMode = imRepair) and (MaintenanceAction = maModify) then
      WizardForm.SelectComponentsLabel.Caption :=
        'Check the components you want installed and uncheck any installed components you want removed, then click Next.';
  end;
#endif

  if (PrereqPage <> nil) and (CurPageID = PrereqPage.ID) then
    RefreshPrereqPage;

  if CurPageID = wpReady then
  begin
    case InstallMode of
      imUpdate: WizardForm.NextButton.Caption := '&Update';
      imRepair:
        begin
          if MaintenanceAction = maModify then
            WizardForm.NextButton.Caption := '&Apply'
          else
            WizardForm.NextButton.Caption := '&Repair';
        end;
      imDowngrade: WizardForm.NextButton.Caption := '&Downgrade';
    end;
  end;
end;

#if Variant == "suite"
function DetectStandaloneConflicts(var ConflictMsg: string): Boolean;
var
  GuiRoot, CliRoot, MelomgRoot: Integer;
  GuiVer, GuiLoc, GuiUnins: string;
  CliVer, CliLoc, CliUnins: string;
  MelomgVer, MelomgLoc, MelomgUnins: string;
begin
  PendingRemoveGuiUninstall := '';
  PendingRemoveGuiRoot := 0;
  PendingRemoveCliUninstall := '';
  PendingRemoveCliRoot := 0;
  PendingRemoveMelomgUninstall := '';
  PendingRemoveMelomgRoot := 0;
  ConflictMsg := '';

  if WizardIsComponentSelected('gui') and
     FindInstalledEntry(GUI_UNINSTALL_KEY, GuiRoot, GuiVer, GuiLoc, GuiUnins) and
     (GuiUnins <> '') then
  begin
    PendingRemoveGuiUninstall := GuiUnins;
    PendingRemoveGuiRoot := GuiRoot;
    ConflictMsg := ConflictMsg + '- Meloberry GUI Studio (v' + GuiVer + ') at ' + GuiLoc + #13#10;
  end;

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
#endif

function NextButtonClick(CurPageID: Integer): Boolean;
var
  UninsExe: string;
  ResultCode: Integer;
#if Variant == "suite"
  ConflictMsg: string;
#endif
begin
  Result := True;

  if (MaintenancePage <> nil) and (CurPageID = MaintenancePage.ID) then
  begin
#if Variant == "suite"
    case MaintenancePage.SelectedValueIndex of
      0: MaintenanceAction := maModify;
      1: MaintenanceAction := maRepair;
      2: MaintenanceAction := maUninstall;
      3: MaintenanceAction := maExit;
    end;
#else
    case MaintenancePage.SelectedValueIndex of
      0: MaintenanceAction := maRepair;
      1: MaintenanceAction := maUninstall;
      2: MaintenanceAction := maExit;
    end;
#endif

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
        Exec(UninsExe, '', '', SW_SHOWNORMAL, ewNoWait, ResultCode);
        SilentExit := True;
        WizardForm.Close;
      end
      else
      begin
        SuppressibleMsgBox(
          'Could not locate the uninstaller for {#MyAppName}:' + #13#10 + ExistingUninstallCmd,
          mbError, MB_OK, IDOK);
      end;
      Result := False;
      Exit;
    end;

#if Variant == "suite"
    if MaintenanceAction = maRepair then
    begin
      SyncSuiteComponentsAndLabels(True);
      if (not SuiteHasGui) and (not SuiteHasCli) and (not SuiteHasMelomg) then
      begin
        SuppressibleMsgBox(
          'No installed components were found in ' + ExistingLocation + '. Switching to Modify so you can choose which components to install.',
          mbInformation, MB_OK, IDOK);
        MaintenanceAction := maModify;
      end;
    end;
#endif
    Exit;
  end;

#if Variant == "suite"
  if CurPageID = wpSelectComponents then
  begin
    if (not WizardIsComponentSelected('gui')) and
       (not WizardIsComponentSelected('cli')) and
       (not WizardIsComponentSelected('melomg')) then
    begin
      SuppressibleMsgBox(
        'Please select at least one component to install or keep.' + #13#10 + #13#10 +
        'To remove all Meloberry components, click Back and choose "Uninstall Meloberry Complete".',
        mbInformation, MB_OK, IDOK);
      Result := False;
      Exit;
    end;

    if DetectStandaloneConflicts(ConflictMsg) then
    begin
      if SuppressibleMsgBox(
        'The following standalone Meloberry installations conflict with your selected Meloberry Complete components:' + #13#10 + #13#10 +
        ConflictMsg + #13#10 +
        'Meloberry Complete can silently uninstall these standalone entries before installing (your AppData settings will be preserved).' + #13#10 + #13#10 +
        'Proceed and remove conflicting standalone installations?',
        mbConfirmation, MB_YESNO or MB_DEFBUTTON1, IDYES) = IDNO then
      begin
        PendingRemoveGuiUninstall := '';
        PendingRemoveGuiRoot := 0;
        PendingRemoveCliUninstall := '';
        PendingRemoveCliRoot := 0;
        PendingRemoveMelomgUninstall := '';
        PendingRemoveMelomgRoot := 0;
        Result := False;
      end;
    end;
  end;
#endif
end;

#if Variant == "suite"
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
        'Please re-run Meloberry Complete setup as Administrator or uninstall ' + DisplayName + ' first.';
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
      ErrMsg := DisplayName + ' could not be uninstalled. Please uninstall it manually before installing Meloberry Complete.';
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

  if PendingRemoveGuiUninstall <> '' then
  begin
    if not RunStandaloneUninstall(PendingRemoveGuiUninstall, PendingRemoveGuiRoot, GUI_UNINSTALL_KEY, 'Meloberry GUI Studio', ErrMsg) then
    begin
      Result := ErrMsg;
      Exit;
    end;
  end;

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
#elif Variant == "gui"
    if not WizardIsTaskSelected('contextmenu') then
    begin
      RegDeleteKeyIncludingSubkeys(HKA, 'Software\Classes\Directory\shell\MeloberryOpen');
      RegDeleteKeyIncludingSubkeys(HKA, 'Software\Classes\Directory\Background\shell\MeloberryOpen');
    end;
#else
    if UpdatePathEntry(ExpandConstant('{app}\CLI'), WizardIsComponentSelected('cli') and WizardIsTaskSelected('addclitopath')) then
      PathChanged := True;
    if UpdatePathEntry(ExpandConstant('{app}\MELOMG'), WizardIsComponentSelected('melomg') and WizardIsTaskSelected('addmelomgtopath')) then
      PathChanged := True;

    if (not WizardIsComponentSelected('gui')) or (not WizardIsTaskSelected('contextmenu')) then
    begin
      RegDeleteKeyIncludingSubkeys(HKA, 'Software\Classes\Directory\shell\MeloberryOpen');
      RegDeleteKeyIncludingSubkeys(HKA, 'Software\Classes\Directory\Background\shell\MeloberryOpen');
    end;

    if not WizardIsComponentSelected('gui') then
      RegDeleteValue(HKA, COMPLETE_STATE_KEY, 'GuiVersion');
    if not WizardIsComponentSelected('cli') then
      RegDeleteValue(HKA, COMPLETE_STATE_KEY, 'CliVersion');
    if not WizardIsComponentSelected('melomg') then
      RegDeleteValue(HKA, COMPLETE_STATE_KEY, 'MelomgVersion');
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
  AppDataDir, PromptMsg, DeleteList: string;
  SuiteInstalled, GuiInstalled, CliInstalled, MelomgInstalled, PathChanged, WebViewRemoved: Boolean;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    PathChanged := False;
#if Variant == "cli"
    if UpdatePathEntry(ExpandConstant('{app}'), False) then
      PathChanged := True;
#elif Variant == "suite"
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
    GuiInstalled := IsAppInstalled(GUI_UNINSTALL_KEY);
    CliInstalled := IsAppInstalled(CLI_UNINSTALL_KEY);
    MelomgInstalled := IsAppInstalled(MELOMG_UNINSTALL_KEY);
    DeleteList := '';
    WebViewRemoved := True;

#if Variant == "cli"
    if SuiteInstalled or GuiInstalled then
      Exit;

    PromptMsg :=
      'Do you also want to remove Meloberry CLI user data from:' + #13#10 +
      AppDataDir + #13#10 + #13#10 +
      'This will delete:' + #13#10 +
      '  - app_settings.db & review_schedule.db (layout profiles & review schedule)' + #13#10 +
      '  - .mby_id_clock*' + #13#10 + #13#10 +
      'Choose No to keep your settings for future installations.';

    if MsgBox(PromptMsg, mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
    begin
      CleanupSharedCliAppData(AppDataDir);
      RemoveDir(AppDataDir);
    end;
#elif Variant == "gui"
    if SuiteInstalled then
      Exit;

    PromptMsg :=
      'Do you also want to remove Meloberry GUI Studio user data from:' + #13#10 +
      AppDataDir + #13#10 + #13#10 +
      'This will delete:' + #13#10 +
      '  - webview2\ (browser profile cache)' + #13#10;
    if not CliInstalled then
      PromptMsg := PromptMsg + '  - app_settings.db, review_schedule.db & .mby_id_clock* (CLI/Studio settings & review schedule)' + #13#10;
    PromptMsg := PromptMsg + #13#10 + 'Choose No to keep your settings for future installations.';

    if MsgBox(PromptMsg, mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
    begin
      WebViewRemoved := DeleteWebView2Cache(AppDataDir);
      if not CliInstalled then
        CleanupSharedCliAppData(AppDataDir);
      RemoveDir(AppDataDir);
      if not WebViewRemoved then
        MsgBox(
          'Some WebView2 cache files in "' + AppDataDir + '\webview2" could not be removed because they are still in use.' + #13#10 + #13#10 +
          'You can safely delete that folder manually after closing any remaining Meloberry or WebView2 processes.',
          mbInformation, MB_OK);
    end;
#else
    if not GuiInstalled then
      DeleteList := DeleteList + '  - webview2\ (browser profile cache)' + #13#10;
    if (not GuiInstalled) and (not CliInstalled) then
      DeleteList := DeleteList + '  - app_settings.db, review_schedule.db & .mby_id_clock* (CLI/Studio settings & review schedule)' + #13#10;
    if not MelomgInstalled then
      DeleteList := DeleteList + '  - melomg\, models\, runtime\, melomg_settings.db & .melomg_id_clock* (ONNX runtime & models)' + #13#10;

    if DeleteList = '' then
      Exit;

    PromptMsg :=
      'Do you also want to remove Meloberry user data from:' + #13#10 +
      AppDataDir + #13#10 + #13#10 +
      'This will delete:' + #13#10 +
      DeleteList + #13#10 +
      'Choose No to keep your settings and cached runtimes for future installations.';

    if MsgBox(PromptMsg, mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
    begin
      if not GuiInstalled then
        WebViewRemoved := DeleteWebView2Cache(AppDataDir);
      if (not GuiInstalled) and (not CliInstalled) then
        CleanupSharedCliAppData(AppDataDir);
      if not MelomgInstalled then
        CleanupMelomgAppData(AppDataDir);
      RemoveDir(AppDataDir);
      if not WebViewRemoved then
        MsgBox(
          'Some WebView2 cache files in "' + AppDataDir + '\webview2" could not be removed because they are still in use.' + #13#10 + #13#10 +
          'You can safely delete that folder manually after closing any remaining Meloberry or WebView2 processes.',
          mbInformation, MB_OK);
    end;
#endif
  end;
end;
