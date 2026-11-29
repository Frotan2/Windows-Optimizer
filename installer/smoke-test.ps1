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
    $cli = Join-Path $dest 'cli\SystemGuardian.Cli.exe'
    $app = Join-Path $dest 'app\SystemGuardian.exe'
    if (-not (Test-Path $app) -or -not (Test-Path $cli)) { throw 'Missing installed application files.' }
    & $cli audit
    if ($LASTEXITCODE -ne 0) { throw 'Installed CLI audit failed.' }
    & $cli recommend
    if ($LASTEXITCODE -ne 0) { throw 'Installed CLI recommendations failed.' }
} finally {
    $uninstaller = Join-Path $dest 'unins000.exe'
    if (-not (Test-Path $uninstaller)) { throw 'Missing uninstaller.' }
    Run-Checked $uninstaller @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART')
    if (Test-Path (Join-Path $dest 'app\SystemGuardian.exe')) { throw 'Application remained after uninstall.' }
}
