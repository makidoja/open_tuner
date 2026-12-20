#define MyAppName "OpenTuner"
#define MyAppDisplayName "DATV-OT"
#define MyAppVersion "1.9.10"
#define MyAppDisplayVersion "1.9.10"
#define MyAppPublisher "M0CKE (based on OpenTuner by ZR6TG)"
#define MyAppExeName "opentuner.exe"

[Setup]
AppId={{D97138B4-F2BA-584D-827A-A40489C26C66}
AppName={#MyAppDisplayName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppDisplayName} V{#MyAppDisplayVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL=https://github.com/makidoja/open_tuner
AppSupportURL=https://github.com/makidoja/open_tuner/issues
AppUpdatesURL=https://github.com/makidoja/open_tuner
DefaultDirName={localappdata}\Programs\OpenTuner
DefaultGroupName=DATV-OT
; Earlier versions used "Open Tuner (ZR6TG)"; do not reuse that folder on upgrade.
UsePreviousGroup=no
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\installer-output
OutputBaseFilename=DATV-OT-1.9.10-Setup
SetupIconFile=..\OpenTunerModern.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppDisplayName} V{#MyAppDisplayVersion}
LicenseFile=..\LICENSE
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
ChangesAssociations=no
VersionInfoVersion=1.9.10.0
VersionInfoCompany={#MyAppPublisher}
VersionInfoDescription={#MyAppDisplayName} V{#MyAppDisplayVersion}
VersionInfoProductName={#MyAppDisplayName}
VersionInfoProductVersion=1.9.10.0

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop shortcut"; GroupDescription: "Additional shortcuts:"; Flags: unchecked

[Files]
; Never package user data: settings, logs, snapshots and recordings live next to the exe and
; must survive an update (installing over an older version keeps them).
Source: "..\bin\Release\*"; DestDir: "{app}"; Excludes: "\settings\*,\settings,\logs\*,\logs,\snapshots\*,\snapshots,\Screenshots\*,\Screenshots,\Videos\*,\Videos"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\OpenTunerModern.ico"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\docs\OpenTuner-User-Manual.html"; DestDir: "{app}\Help"; Flags: ignoreversion

[InstallDelete]
; Shortcuts from earlier versions, which were named "Open Tuner (ZR6TG)".
Type: files; Name: "{autodesktop}\Open Tuner (ZR6TG).lnk"
Type: filesandordirs; Name: "{autoprograms}\Open Tuner (ZR6TG)"
; ... and "Open Tuner (M0CKE)" before the DATV-OT name (1.8.0).
Type: files; Name: "{autodesktop}\Open Tuner (M0CKE).lnk"
Type: filesandordirs; Name: "{autoprograms}\Open Tuner (M0CKE)"

[Icons]
Name: "{group}\DATV-OT"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; IconFilename: "{app}\OpenTunerModern.ico"
Name: "{group}\Uninstall DATV-OT"; Filename: "{uninstallexe}"
Name: "{autodesktop}\DATV-OT"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; IconFilename: "{app}\OpenTunerModern.ico"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Launch DATV-OT"; Flags: nowait postinstall skipifsilent
