; Meloberry Installer Script (Inno Setup 6)
; Builds CLI and GUI installers separately via /DVariant=cli or /DVariant=gui
;
; Examples:
;   iscc /DVariant=cli /DAppVersion=0.1.0 scripts\meloberry.iss
;   iscc /DVariant=gui /DAppVersion=0.1.0 scripts\meloberry.iss

#ifndef Variant
  #define Variant "gui"
#endif

#ifndef AppVersion
  #define AppVersion "0.1.0"
#endif

#ifndef OutputDir
  #define OutputDir "..\app\installers"
#endif

#if Variant != "cli" && Variant != "gui"
  #error Variant must be either "cli" or "gui" (pass /DVariant=cli or /DVariant=gui).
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
  #define MyAppExeName "Meloberry.exe"
  #define MyDefaultDir "{autopf}\Meloberry\GUI"
  #define MyOutputBase "Meloberry-GUI-" + AppVersion + "-Setup"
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
#if Variant == "cli"
ChangesEnvironment=yes
#endif
UninstallDisplayIcon={app}\{#MyAppExeName}

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
#if Variant == "cli"
Name: "addtopath"; Description: "Add Meloberry CLI (mby) to PATH"; GroupDescription: "Environment:"
#else
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
#endif

[Files]
#if Variant == "cli"
Source: "..\app\mby-cli-{#AppVersion}.exe"; DestDir: "{app}"; DestName: "mby.exe"; Flags: ignoreversion
Source: "..\docs\cli\*.md"; DestDir: "{app}\docs"; Flags: ignoreversion
#else
Source: "..\app\gui\*"; DestDir: "{app}"; Excludes: "*.pdb,*.xml"; Flags: ignoreversion recursesubdirs createallsubdirs
#endif

[Icons]
#if Variant == "gui"
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon
#endif

[Run]
#if Variant == "gui"
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent
#endif

#if Variant == "cli"
[Code]
procedure ModifyPath(Add: Boolean);
var
  RootKey: Integer;
  SubKey, CurPath, TargetDir, UpperPath, UpperTarget: string;
  P: Integer;
begin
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

  TargetDir := ExpandConstant('{app}');
  UpperPath := ';' + Uppercase(CurPath) + ';';
  UpperTarget := ';' + Uppercase(TargetDir) + ';';

  if Add then
  begin
    if Pos(UpperTarget, UpperPath) = 0 then
    begin
      if (CurPath <> '') and (CurPath[Length(CurPath)] <> ';') then
        CurPath := CurPath + ';';
      CurPath := CurPath + TargetDir;
      RegWriteExpandStringValue(RootKey, SubKey, 'Path', CurPath);
    end;
  end
  else
  begin
    P := Pos(UpperTarget, UpperPath);
    if P > 0 then
    begin
      Delete(CurPath, P, Length(TargetDir) + 1);
      if (Length(CurPath) > 0) and (CurPath[Length(CurPath)] = ';') then
        Delete(CurPath, Length(CurPath), 1);
      RegWriteExpandStringValue(RootKey, SubKey, 'Path', CurPath);
    end;
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if (CurStep = ssPostInstall) and WizardIsTaskSelected('addtopath') then
    ModifyPath(True);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
    ModifyPath(False);
end;
#endif
