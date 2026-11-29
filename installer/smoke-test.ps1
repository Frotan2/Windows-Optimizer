# Run only on a disposable Windows CI runner.
$ErrorActionPreference = 'Stop'
$setup = Join-Path $PSScriptRoot 'dist\SystemGuardian-Setup-x64.exe'
$dest = Join-Path $env:RUNNER_TEMP ('guardian-smoke-' + [Guid]::NewGuid().ToString('N'))
if (-not $env:GITHUB_ACTIONS -or -not $env:RUNNER_TEMP) { throw 'CI runner required.' }
function Run-Checked($file, $arguments) {
    $p = Start-Process -FilePath $file -ArgumentList $arguments -Wait -PassThru
    if ($p.ExitCode -ne 0) { throw "$file exited $($p.ExitCode)" }
}
Run-Checked $setup @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',('/DIR="' + $dest + '"'))
try {
    $cli = Join-Path $dest 'cli\guardian.exe'
    $app = Join-Path $dest 'app\SystemGuardian.exe'
    if (-not (Test-Path $app) -or -not (Test-Path $cli)) { throw 'Missing installed application files.' }
    & $cli audit
    if ($LASTEXITCODE -ne 0) { throw 'Installed CLI audit failed.' }
    & $cli recommend
    if ($LASTEXITCODE -ne 0) { throw 'Installed CLI recommendations failed.' }
    & $cli audit-status
    if ($LASTEXITCODE -ne 0) { throw 'Initial schedule status failed.' }
    & $cli enable-audit
    if ($LASTEXITCODE -ne 0) { throw 'Opt-in task registration failed.' }
    & $cli scheduled-audit
    if ($LASTEXITCODE -ne 0) { throw 'Scheduled audit execution failed.' }
    & $cli audit-status
    if ($LASTEXITCODE -ne 0) { throw 'Scheduled audit status failed.' }
    & $cli disable-audit
    if ($LASTEXITCODE -ne 0) { throw 'Task removal failed.' }
    & $cli enable-audit
    if ($LASTEXITCODE -ne 0) { throw 'Task re-registration failed.' }
} finally {
    $uninstaller = Join-Path $dest 'unins000.exe'
    if (-not (Test-Path $uninstaller)) { throw 'Missing uninstaller.' }
    Run-Checked $uninstaller @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART')
    if (Test-Path (Join-Path $dest 'app\SystemGuardian.exe')) { throw 'Application remained after uninstall.' }
    $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    if (Get-ScheduledTask -TaskName "SystemGuardian-Audit-$sid" -ErrorAction SilentlyContinue) { throw 'Audit task remained after uninstall.' }
}
