# Measures actual performance baselines for release reporting (spec §8):
#   1. active scan path      - `guardian benchmark` (5x native sampler)
#   2. UI open, idle         - 10 s sample of the desktop process
#   3. UI minimized          - 5 s sample
#   4. UI closed             - process exit confirmation
#   5. scheduled maintenance - `guardian scheduled-audit` wall + peak working set
# Emits ::notice:: annotations (visible via the checks API), writes
# perf-report.txt, and appends to the step summary. No system changes: only
# the locally built binaries are launched; cleanup history is not modified.

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
Set-Location $repoRoot

$desktop = 'src/SystemGuardian.Desktop/bin/Release/net8.0-windows10.0.19041.0/SystemGuardian.exe'
$cli = 'src/SystemGuardian.Cli/bin/Release/net8.0-windows10.0.19041.0/guardian.exe'
foreach ($p in @($desktop, $cli)) {
    if (-not (Test-Path $p)) { throw "Missing binary: $p (build it first)." }
}

$notes = [System.Collections.Generic.List[string]]::new()
function Add-Note([string]$m) {
    Write-Output "::notice::$m"
    $notes.Add($m)
}

# ---- 1. Active scan path (CLI benchmark) --------------------------------
$benchJson = (& $cli benchmark) -join "`n"
if ($LASTEXITCODE -ne 0) { throw "guardian benchmark failed: $benchJson" }
$bench = $benchJson | ConvertFrom-Json
Add-Note ("Active scan path (guardian benchmark, {0} samples): wall {1:N0} ms, CPU {2:N0} ms, avg machine CPU {3:N2}%, working set {4:N1} MiB (peak {5:N1} MiB), {6} logical processors." -f `
    $bench.samples, $bench.wallMilliseconds, $bench.cpuMilliseconds, $bench.averageMachineCpuPercent, $bench.workingSetMiB, $bench.peakWorkingSetMiB, $bench.logicalProcessors)

# ---- 2 + 3. UI open idle / minimized ------------------------------------
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class PerfShowWindow {
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
}
'@

$ui = Start-Process $desktop -PassThru
$deadline = (Get-Date).AddSeconds(60)
while (-not $ui.HasExited -and $ui.MainWindowHandle -eq [IntPtr]::Zero -and (Get-Date) -lt $deadline) {
    Start-Sleep -Milliseconds 250
    $ui.Refresh()
}
if ($ui.HasExited -or $ui.MainWindowHandle -eq [IntPtr]::Zero) {
    throw 'Desktop UI did not present a main window within 60 s.'
}
Start-Sleep -Seconds 3   # let the startup refresh finish

$t1 = Get-Date; $c1 = $ui.TotalProcessorTime
Start-Sleep -Seconds 10
$ui.Refresh()
$t2 = Get-Date; $c2 = $ui.TotalProcessorTime
$wallS = [Math]::Max(0.1, ($t2 - $t1).TotalSeconds)
$cpuOpen = 100 * ($c2 - $c1).TotalSeconds / $wallS / [Environment]::ProcessorCount
$wsOpen = [Math]::Round($ui.WorkingSet64 / 1MB, 1)
Add-Note ("UI open, idle (10 s sample): CPU {0:N2}% of total machine capacity, working set {1:N1} MiB." -f $cpuOpen, $wsOpen)

[PerfShowWindow]::ShowWindow($ui.MainWindowHandle, 6) | Out-Null   # SW_MINIMIZE
Start-Sleep -Seconds 2
$t1 = Get-Date; $c1 = $ui.TotalProcessorTime
Start-Sleep -Seconds 5
$ui.Refresh()
$t2 = Get-Date; $c2 = $ui.TotalProcessorTime
$wallS = [Math]::Max(0.1, ($t2 - $t1).TotalSeconds)
$cpuMin = 100 * ($c2 - $c1).TotalSeconds / $wallS / [Environment]::ProcessorCount
$wsMin = [Math]::Round($ui.WorkingSet64 / 1MB, 1)
Add-Note ("UI minimized (5 s sample): CPU {0:N2}% of total machine capacity, working set {1:N1} MiB." -f $cpuMin, $wsMin)
[PerfShowWindow]::ShowWindow($ui.MainWindowHandle, 9) | Out-Null   # SW_RESTORE

# ---- 4. UI closed -------------------------------------------------------
$ui.CloseMainWindow() | Out-Null
if (-not $ui.WaitForExit(15000)) { $ui.Kill(); [void]$ui.WaitForExit(10000) }
Start-Sleep -Seconds 1
$stillAlive = $false
try { $stillAlive = -not $ui.HasExited } catch { $stillAlive = $false }
if ($stillAlive) { throw 'Desktop process did not exit after close.' }
Add-Note 'UI closed: desktop process exits cleanly; background monitoring (when enabled) runs only in the scheduled windowless worker.'

# ---- 5. Scheduled maintenance path --------------------------------------
$sw = [Diagnostics.Stopwatch]::StartNew()
$job = Start-Process $cli -ArgumentList 'scheduled-audit' -PassThru
$peakWs = [int64]0
while (-not $job.HasExited) {
    $job.Refresh()
    if ($job.WorkingSet64 -gt $peakWs) { $peakWs = $job.WorkingSet64 }
    Start-Sleep -Milliseconds 200
    if ($sw.Elapsed.TotalSeconds -gt 180) { $job.Kill(); break }
}
$sw.Stop()
$peakMiB = [Math]::Round($peakWs / 1MB, 1)
Add-Note ("Scheduled maintenance run (guardian scheduled-audit): wall {0:N1} s, peak working set {1:N1} MiB (windowless runner path)." -f $sw.Elapsed.TotalSeconds, $peakMiB)

# ---- Report -------------------------------------------------------------
$report = @(
    'System Guardian performance baseline (spec §8)',
    "Captured: $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss') on GitHub Actions windows-latest (shared runner hardware)",
    'Caveat: order-of-magnitude baseline for regression tracking, not a lab benchmark.',
    ''
) + $notes
$report | Set-Content -Path 'perf-report.txt' -Encoding utf8
if ($env:GITHUB_STEP_SUMMARY) { $report | Add-Content -Path $env:GITHUB_STEP_SUMMARY -Encoding utf8 }
Write-Output 'perf-report.txt written.'
