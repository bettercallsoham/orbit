; Orbit per-user installer. The application remains portable when launched directly.
#define AppName "Orbit"
#define AppPublisher "Orbit"
#ifndef AppVersion
#define AppVersion "1.0.0"
#endif
#define AppExeName "Orbit.exe"
#define PublishDir "..\artifacts\installer-publish"
#define OutputDir "..\artifacts\installer"

[Setup]
AppId={{B6D1B0A9-6E1D-4DAA-9D0B-8C27A5AB6D37}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#AppPublisher}
DefaultDirName={localappdata}\Programs\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir={#OutputDir}
OutputBaseFilename=Orbit-Setup
SetupIconFile=..\resources\Brand\orbit.ico
UninstallDisplayIcon={app}\{#AppExeName}
LicenseFile=..\LICENSE
CloseApplications=yes
RestartApplications=no
Compression=lzma2
SolidCompression=yes
WizardStyle=modern dark includetitlebar
Uninstallable=yes
VersionInfoDescription=Orbit installer
VersionInfoProductName=Orbit
VersionInfoProductVersion={#AppVersion}

[Tasks]
Name: "startmenuicon"; Description: "Add Orbit to the Start menu"; GroupDescription: "Shortcuts:"
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Shortcuts:"; Flags: unchecked

[Files]
Source: "{#PublishDir}\{#AppExeName}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\COPYRIGHT"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\THIRD-PARTY-NOTICES.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\resources\Fonts\OFL.txt"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExeName}"; WorkingDir: "{app}"; IconFilename: "{app}\{#AppExeName}"; Comment: "Drag a file, tap a key, convert"; Tasks: startmenuicon
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; WorkingDir: "{app}"; IconFilename: "{app}\{#AppExeName}"; Comment: "Drag a file, tap a key, convert"; Tasks: desktopicon

[InstallDelete]
; Earlier installers always created this shortcut. Clear it before applying the selected task on upgrades.
Type: files; Name: "{autoprograms}\{#AppName}.lnk"

[Run]
Filename: "{app}\{#AppExeName}"; Description: "Launch Orbit"; WorkingDir: "{app}"; Flags: nowait postinstall skipifsilent

[Registry]
; First installs start quietly at login. Upgrades preserve a user's existing startup choice.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "Orbit"; ValueData: """{app}\{#AppExeName}"" --background"; Check: IsFirstInstall

[UninstallDelete]
Type: filesandordirs; Name: "{app}"

[Code]
var HadExistingInstall: Boolean;

function InitializeSetup: Boolean;
begin
  HadExistingInstall := FileExists(ExpandConstant('{localappdata}\Programs\Orbit\unins000.exe'));
  Result := True;
end;

function IsFirstInstall: Boolean;
begin
  Result := not HadExistingInstall;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var StartupCommand: String;
begin
  if CurUninstallStep = usUninstall then
    if RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'Orbit', StartupCommand) then
      if Pos(Lowercase(ExpandConstant('{app}\{#AppExeName}')), Lowercase(StartupCommand)) > 0 then
        RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'Orbit');
end;
