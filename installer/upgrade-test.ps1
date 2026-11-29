param(
    [Parameter(Mandatory)][string]$PreviousSetup,
    [Parameter(Mandatory)][string]$CurrentSetup
)
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or -not $env:RUNNER_TEMP) { throw 'Disposable GitHub runner required.' }
$PreviousSetup = (Resolve-Path -LiteralPath $PreviousSetup).Path
$CurrentSetup = (Resolve-Path -LiteralPath $CurrentSetup).Path
$dest = Join-Path $env:RUNNER_TEMP ('guardian-upgrade-' + [Guid]::NewGuid().ToString('N'))
$data = Join-Path $env:LOCALAPPDATA 'SystemGuardian'
$report = Join-Path $data 'scheduled-audit.json'
$cli = Join-Path $dest 'cli\guardian.exe'
$worker = Join-Path $dest 'worker\guardian-worker.exe'
$app = Join-Path $dest 'app\SystemGuardian.exe'
$sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$name = "SystemGuardian-Audit-$sid"
function Invoke-Checked($file, $arguments) {
    $proc = Start-Process -FilePath $file -ArgumentList $arguments -Wait -PassThru
    if ($proc.ExitCode -ne 0) { throw "$file exited $($proc.ExitCode)." }
}
function Install($setup) {
    Invoke-Checked $setup @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',('/DIR="' + $dest + '"'))
}
try {
    Install $PreviousSetup
    Invoke-Checked $cli @('enable-audit')
    Invoke-Checked $worker @('scheduled-audit')
    if (-not (Test-Path -LiteralPath $report)) { throw 'Previous version failed to create its report.' }
    $oldHash = (Get-FileHash -LiteralPath $report).Hash
    $oldVersion = (Get-Item -LiteralPath $app).VersionInfo.FileVersion
    $before = Get-ScheduledTask -TaskName $name -ErrorAction Stop
    if ($before.Actions.Execute -ne $worker) { throw 'Previous task has unexpected executable.' }
    Install $CurrentSetup
    $newVersion = (Get-Item -LiteralPath $app).VersionInfo.FileVersion
    if ([version]$newVersion -le [version]$oldVersion) { throw "Expected newer version: $oldVersion -> $newVersion." }
    if ((Get-FileHash -LiteralPath $report).Hash -ne $oldHash) { throw 'Upgrade altered existing report.' }
    $after = Get-ScheduledTask -TaskName $name -ErrorAction Stop
    if ($after.Actions.Execute -ne $worker) { throw 'Upgrade altered owned task executable.' }
    Invoke-Checked $cli @('startup-status')
    Invoke-Checked $cli @('audit-status')
    Invoke-Checked $worker @('scheduled-audit')
    $newReport = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
    if ($newReport.history.Count -lt 2 -or $newReport.history.Count -gt 48) { throw 'New worker did not preserve and append history.' }
    Write-Host "Verified in-place upgrade $oldVersion -> $newVersion; scheduled task and prior report preserved."
} finally {
    $uninstaller = Join-Path $dest 'unins000.exe'
    if (Test-Path -LiteralPath $uninstaller) {
        Invoke-Checked $uninstaller @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART')
        if (Test-Path -LiteralPath $app) { throw 'Uninstall left the application executable.' }
        if (Get-ScheduledTask -TaskName $name -ErrorAction SilentlyContinue) { throw 'Uninstall left the owned scheduled task.' }
        if ($oldHash -and -not (Test-Path -LiteralPath $report)) { throw 'Uninstall removed user report.' }
    }
}
