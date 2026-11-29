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
    # Verify the installed desktop process creates a responsive main window.
    $started = Get-Date
    $ui = Start-Process -FilePath $app -WorkingDirectory (Split-Path $app) -PassThru
    try {
        $deadline = (Get-Date).AddSeconds(35)
        $ready = $false
        do {
            Start-Sleep -Milliseconds 500
            $ui.Refresh()
            if ($ui.HasExited) { throw "Installed UI exited with code $($ui.ExitCode)." }
            if ($ui.MainWindowHandle -ne [IntPtr]::Zero -and $ui.Responding) { $ready = $true; break }
        } while ((Get-Date) -lt $deadline)
        if (-not $ready) { throw 'Installed UI did not expose a responsive main window.' }
        Write-Host "Installed desktop main window verified: $($ui.MainWindowTitle)"
    } catch {
        Get-WinEvent -FilterHashtable @{ LogName='Application'; StartTime=$started } -ErrorAction SilentlyContinue |
            Where-Object { $_.Message -match 'SystemGuardian|Microsoft.UI.Xaml|WindowsAppRuntime' } |
            Select-Object -First 6 TimeCreated,Id,Message | Format-List | Out-String | Write-Host
        throw
    } finally {
        $ui.Refresh()
        if (-not $ui.HasExited) {
            [void]$ui.CloseMainWindow()
            if (-not $ui.WaitForExit(10000)) { $ui.Kill(); $ui.WaitForExit(); throw 'Installed UI did not close cleanly.' }
        }
        $ui.Dispose()
    }
    $policy = (& $cli automatic-temp-status) | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0 -or $policy.State -ne 'Disabled') { throw 'Recurring cleanup must be disabled by default.' }
    $deferred = (& $cli deferred-status) | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0 -or $deferred.State -ne 'None') { throw 'Unexpected default deferred approval.' }
    $review = (& $cli smart-review) | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0 -or $null -eq $review.Timestamp -or $review.Findings.Count -lt 1) { throw 'Installed smart review failed.' }
    Write-Host "Installed smart review produced $($review.Findings.Count) evidence-based findings."
    $memory = (& $cli memory-review) | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0 -or $memory.TotalMiB -le 0 -or $memory.Apps.Count -lt 1) { throw 'Installed memory diagnosis failed.' }
    $fixture = Join-Path $env:RUNNER_TEMP ('guardian-disk-fixture-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $fixture | Out-Null
    Set-Content (Join-Path $fixture 'pyproject.toml') 'fixture'
    $diskReview = (& $cli disk-review $fixture) | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0 -or $diskReview.Projects.Count -ne 1 -or -not $diskReview.Complete) { throw 'Installed disk diagnosis failed.' }
    Write-Host "Installed memory and disk diagnostics verified."
    & $cli startup-status
    if ($LASTEXITCODE -ne 0) { throw 'Startup inventory failed.' }
    & $cli power-status
    if ($LASTEXITCODE -ne 0) { throw 'Native power status failed.' }
    & $cli benchmark
    if ($LASTEXITCODE -ne 0) { throw 'Native sampling benchmark failed.' }
    & $cli audit
    if ($LASTEXITCODE -ne 0) { throw 'Installed CLI audit failed.' }
    & $cli recommend
    if ($LASTEXITCODE -ne 0) { throw 'Installed CLI recommendations failed.' }
    & $cli audit-status
    if ($LASTEXITCODE -ne 0) { throw 'Initial schedule status failed.' }
    & $cli enable-audit
    if ($LASTEXITCODE -ne 0) { throw 'Opt-in task registration failed.' }
    $worker = Join-Path $dest 'worker\guardian-worker.exe'
    $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $task = Get-ScheduledTask -TaskName "SystemGuardian-Audit-$sid"
    if ($task.Actions.Execute -ne $worker) { throw 'Task does not target windowless worker.' }
    Run-Checked $worker @('scheduled-audit')
    $reportData = Get-Content (Join-Path $env:LOCALAPPDATA 'SystemGuardian\scheduled-audit.json') -Raw | ConvertFrom-Json
    if ($reportData.history.Count -lt 1 -or $reportData.history.Count -gt 48) { throw 'Audit history invalid.' }
    Write-Host "Installed windowless worker produced bounded audit history: $($reportData.history.Count) samples."
    & $cli audit-status
    if ($LASTEXITCODE -ne 0) { throw 'Scheduled audit status failed.' }
    & $cli enable-active-monitor
    if ($LASTEXITCODE -ne 0) { throw 'Active monitor configuration failed.' }
    $activeTask = Get-ScheduledTask -TaskName "SystemGuardian-Audit-$sid"
    if ($activeTask.Settings.RunOnlyIfIdle -or -not $activeTask.Settings.DisallowStartIfOnBatteries) { throw 'Active monitor policy invalid.' }
    Write-Host 'Active monitoring policy verified; deferred cleanup still requires idle guard.'
    & $cli enable-audit
    if ($LASTEXITCODE -ne 0) { throw 'Switch back to idle audit failed.' }
    $idleTask = Get-ScheduledTask -TaskName "SystemGuardian-Audit-$sid"
    if (-not $idleTask.Settings.RunOnlyIfIdle -or -not $idleTask.Settings.DisallowStartIfOnBatteries) { throw 'Idle mode was not restored.' }
    Write-Host 'Active-to-idle mode switch verified without removing the task.'
    & $cli disable-audit
    if ($LASTEXITCODE -ne 0) { throw 'Task removal failed.' }
    & $cli enable-audit
    if ($LASTEXITCODE -ne 0) { throw 'Task re-registration failed.' }
    $report = Join-Path $env:LOCALAPPDATA 'SystemGuardian\scheduled-audit.json'
    if (-not (Test-Path -LiteralPath $report)) { throw 'Scheduled audit report missing.' }
    $reportHash = (Get-FileHash -LiteralPath $report).Hash
} finally {
    $uninstaller = Join-Path $dest 'unins000.exe'
    if (-not (Test-Path $uninstaller)) { throw 'Missing uninstaller.' }
    Run-Checked $uninstaller @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART')
    if (Test-Path (Join-Path $dest 'app\SystemGuardian.exe')) { throw 'Application remained after uninstall.' }
    if ($reportHash -and ((Get-FileHash -LiteralPath $report -ErrorAction Stop).Hash -ne $reportHash)) {
        throw 'Uninstall altered the local audit report.'
    }
    $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    if (Get-ScheduledTask -TaskName "SystemGuardian-Audit-$sid" -ErrorAction SilentlyContinue) { throw 'Audit task remained after uninstall.' }
}
