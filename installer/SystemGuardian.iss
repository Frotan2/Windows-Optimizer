; Unsigned maintenance preview; no elevation, no privileged broker or elevated service.
#define MyAppName "System Guardian"
#define MyAppVersion "0.6.0"
[Setup]
AppId={{B9C0A6E1-2F3A-4B1C-9D4E-7A8B6C5D4E3F}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher=System Guardian
DefaultDirName={localappdata}\Programs\SystemGuardian
DefaultGroupName=System Guardian
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=dist
OutputBaseFilename=SystemGuardian-Setup-x64
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
DisableProgramGroupPage=yes
UninstallDisplayIcon={app}\app\SystemGuardian.exe
[Files]
Source: "publish\app\*"; DestDir: "{app}\app"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "publish\cli\*"; DestDir: "{app}\cli"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "publish\worker\*"; DestDir: "{app}\worker"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion
[Icons]
Name: "{group}\System Guardian"; Filename: "{app}\app\SystemGuardian.exe"; WorkingDir: "{app}\app"
[Run]
Filename: "{app}\app\SystemGuardian.exe"; WorkingDir: "{app}\app"; Description: "Launch System Guardian"; Flags: nowait postinstall skipifsilent unchecked

[Code]
function InitializeUninstall(): Boolean;
var
  GuardianExe: String;
  ExitCode: Integer;
begin
  Result := True;
  GuardianExe := ExpandConstant('{app}\cli\guardian.exe');
  if FileExists(GuardianExe) then
  begin
    if not Exec(GuardianExe, 'disable-audit', ExpandConstant('{app}\cli'), SW_HIDE, ewWaitUntilTerminated, ExitCode) then
    begin
      MsgBox('Could not check the scheduled audit. Disable the System Guardian audit in Task Scheduler and retry.', mbError, MB_OK);
      Result := False;
    end
    else if ExitCode <> 0 then
    begin
      MsgBox('Scheduled audit cleanup failed. No unrelated task was changed. Disable the System Guardian audit in Task Scheduler and retry.', mbError, MB_OK);
      Result := False;
    end;
  end;
end;
