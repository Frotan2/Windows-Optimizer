# Emit-BuildErrors.ps1
# Shared CI helper: emits the structured errors from a build/test log as
# workflow-command annotations so failures are visible in the job page even
# when the raw log is too large to display. Falls back to the log tail.
param(
    [Parameter(Mandatory = $true)]
    [string]$LogPath
)

$errs = Select-String -Path $LogPath -Pattern 'error [A-Z]+[0-9]+|Build FAILED|FAILED' -ErrorAction SilentlyContinue
if ($errs) {
    $errs | Select-Object -First 25 | ForEach-Object {
        Write-Output "::error::$($_.Line.Trim())"
    }
    return
}

if (Test-Path $LogPath) {
    Get-Content $LogPath -Tail 20 -ErrorAction SilentlyContinue | ForEach-Object {
        Write-Output "::error::$_"
    }
}
