#define MyAppName "OpenTuner"
#define MyAppDisplayName "OpenTuner (M0CKE)"
#define MyAppVersion "1.7.10"
#define MyAppDisplayVersion "1.7.10"
#define MyAppPublisher "ZR6TG / M0CKE"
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
DefaultGroupName=Open Tuner (M0CKE)
; Earlier versions used "Open Tuner (ZR6TG)"; do not reuse that folder on upgrade.
UsePreviousGroup=no
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\installer-output
OutputBaseFilename=OpenTuner-M0CKE-1.7.10-Setup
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
VersionInfoVersion=1.7.10.0
VersionInfoCompany={#MyAppPublisher}
VersionInfoDescription={#MyAppDisplayName} V{#MyAppDisplayVersion}
VersionInfoProductName={#MyAppDisplayName}
VersionInfoProductVersion=1.7.10.0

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

[Icons]
Name: "{group}\Open Tuner (M0CKE)"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; IconFilename: "{app}\OpenTunerModern.ico"
Name: "{group}\Uninstall OpenTuner"; Filename: "{uninstallexe}"
Name: "{autodesktop}\Open Tuner (M0CKE)"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; IconFilename: "{app}\OpenTunerModern.ico"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Launch OpenTuner"; Flags: nowait postinstall skipifsilent
