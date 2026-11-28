; System Guardian installer (Inno Setup 6+). Build with: iscc SystemGuardian.iss
; The application must be published first:
;   dotnet publish src/SystemGuardian.App -c Release -r win-x64 --self-contained false -o publish\app
;   dotnet publish src/SystemGuardian.PrivilegeBroker -c Release -r win-x64 -o publish\broker
;   dotnet publish src/SystemGuardian.Service -c Release -r win-x64 -o publish\service

#define MyAppName "System Guardian"
#define MyAppVersion "1.0.0"
#define MyPublisher "System Guardian contributors"
#define MyUrl "https://github.com/Frotan2/Windows-Optimizer"

[Setup]
AppId={{B9C0A6E1-2F3A-4B1C-9D4E-7A8B6C5D4E3F}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyPublisher}
AppPublisherURL={#MyUrl}
AppSupportURL={#MyUrl}
AppUpdatesURL={#MyUrl}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
OutputBaseFilename=SystemGuardian-Setup-{#MyAppVersion}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin
ArchitecturesInstallIn64BitMode=x64
SetupLogging=yes
; The UI runs as standard user; only the broker/service request elevation.
PrivilegesRequiredOverridesAllowed=commandline

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Files]
Source: "publish\app\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "publish\broker\*"; DestDir: "{app}\Broker"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "publish\service\*"; DestDir: "{app}\Service"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "LICENSE"; DestDir: "{app}"; Flags: ignoreversion

[Registry]
; Opt-in startup of the background agent (user can disable in Settings).
Root: HKLM; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "SystemGuardianAgent"; ValueData: "{app}\Service\SystemGuardian.Agent.exe"; Flags: uninsdeletevalue; Tasks: startup

[Tasks]
Name: startup; Description: "Start maintenance agent with Windows"; GroupDescription: "Startup:"; Flags: unchecked

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\SystemGuardian.exe"
Name: "{group}\Uninstall {#MyAppName}"; Filename: "{uninstallexe}"

[Run]
Filename: "{app}\Service\SystemGuardian.Agent.exe"; Parameters: "--install"; Flags: runhidden; Description: "Register background agent"; StatusMsg: "Registering background agent…"
Filename: "{app}\SystemGuardian.exe"; Description: "Launch {#MyAppName}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{app}\Service\SystemGuardian.Agent.exe"; Parameters: "--uninstall"; Flags: runhidden

[Code]
; NOTE: This installer does NOT ship a verified Authenticode signature.
; Sign all binaries with signtool before release (see installer\sign.ps1).
; Unsigned releases MUST be labeled "UNSIGNED / NOT VERIFIED".
