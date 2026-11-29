# Emit-BuildErrors.ps1
# Shared CI helper: emits the structured errors from a build/test log as
# workflow-command annotations so failures are visible in the job page even
# when the raw log is too large to display. Captures compiler errors in any
# format (C# CS, MSBuild MSB, XAML XLS) plus the log tail, so the root-cause
# message is never lost.
param(
    [Parameter(Mandatory = $true)]
    [string]$LogPath
)

$pattern = '(?i)\berror\b|xls[0-9]|xamlcompiler|build failed'
$errs = Select-String -Path $LogPath -Pattern $pattern -ErrorAction SilentlyContinue
if ($errs) {
    $errs | Select-Object -First 25 | ForEach-Object {
        Write-Output "::error::$($_.Line.Trim())"
    }
    Get-Content $LogPath -Tail 25 -ErrorAction SilentlyContinue | ForEach-Object {
        Write-Output "::error::$_"
    }
    return
}

if (Test-Path $LogPath) {
    Get-Content $LogPath -Tail 25 -ErrorAction SilentlyContinue | ForEach-Object {
        Write-Output "::error::$_"
    }
}
