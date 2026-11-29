; System Guardian — Inno Setup 6 installer script
; Produces a single self-contained Setup.exe that installs the WinUI app,
; the elevated privilege broker, the background agent, and the PowerShell
; module, and uninstalls cleanly.
;
; Build (Windows, with Inno Setup 6 on PATH):
;   iscc installer\SystemGuardian.iss
; Requires the components to be published first (see installer\build.ps1):
;   dotnet publish src/SystemGuardian.App            -c Release -r win-x64 --self-contained false -o installer\publish\app
;   dotnet publish src/SystemGuardian.PrivilegeBroker -c Release -r win-x64 --self-contained false -o installer\publish\broker
;   dotnet publish src/SystemGuardian.Service        -c Release -r win-x64 --self-contained false -o installer\publish\service

#define MyAppName       "System Guardian"
#define MyAppVersion   "1.0.0"
#define MyAppPublisher "System Guardian"
#define MyAppExeName   "SystemGuardian.exe"
#define MyBrokerExe    "SystemGuardian.PrivilegeBroker.exe"
#define MyAgentExe     "SystemGuardian.Agent.exe"

[Setup]
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL=https://github.com/Frotan2/Windows-Optimizer
AppSupportURL=https://github.com/Frotan2/Windows-Optimizer/issues
AppUpdatesURL=https://github.com/Frotan2/Windows-Optimizer/releases
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
OutputDir=dist
OutputBaseFilename=SystemGuardian-Setup-{#MyAppVersion}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesInstallIn64BitMode=x64compatible
ArchitecturesAllowed=x64compatible
PrivilegesRequiredOverridesAllowed=dialog
UninstallDisplayIcon={app}\app\{#MyAppExeName}

[Languages]
Name: english; MessagesFile: compiler:Languages\English.isl

[Tasks]
Name: desktopicon; Description: Create a desktop icon; GroupDescription: Icons:
Name: startupicon; Description: Create a shortcut in the startup folder; GroupDescription: Icons:

[Files]
; WinUI 3 desktop application
Source: publish\app\*; DestDir: {app}\app; Flags: ignoreversion recursesubdirs createallsubdirs
; Elevated privilege broker
Source: publish\broker\*; DestDir: {app}\broker; Flags: ignoreversion recursesubdirs createallsubdirs
; Background maintenance agent
Source: publish\service\*; DestDir: {app}\service; Flags: ignoreversion recursesubdirs createallsubdirs
; PowerShell module (safety policy, cleanup, audit)
Source: ..\modules\SystemGuardian\*; DestDir: {app}\modules\SystemGuardian; Flags: ignoreversion recursesubdirs createallsubdirs
; README with runtime prerequisites
Source: README.md; DestDir: {app}; Flags: ignoreversion

[Icons]
Name: {group}\{#MyAppName}; Filename: {app}\app\{#MyAppExeName}; WorkingDir: {app}\app; IconFilename: {app}\app\{#MyAppExeName}
Name: {group}\Privilege Broker (elevated); Filename: {app}\broker\{#MyBrokerExe}; WorkingDir: {app}\broker; Description: Start the elevated, allow-listed operation broker
Name: {group}\Background Agent; Filename: {app}\service\{#MyAgentExe}; WorkingDir: {app}\service; Description: Start the lightweight background maintenance agent
Name: {autodesktop}\{#MyAppName}; Filename: {app}\app\{#MyAppExeName}; WorkingDir: {app}\app; IconFilename: {app}\app\{#MyAppExeName}; Tasks: desktopicon
Name: {userappdata}\microsoft\windows\start menu\programs\startup\{#MyAppName}; Filename: {app}\app\{#MyAppExeName}; WorkingDir: {app}\app; Tasks: startupicon

[Run]
Filename: {app}\app\{#MyAppExeName}; WorkingDir: {app}\app; Description: Launch {#MyAppName}; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; Remove the local data directory created by the app (database + audit log).
Type: filesandordirs; Name: {localappdata}\{#MyAppName}

[Messages]
SetupTitle=%s
SetupTitle2=Safe Windows maintenance
