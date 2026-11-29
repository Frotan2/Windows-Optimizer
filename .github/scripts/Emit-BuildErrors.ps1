# Emit-BuildErrors.ps1
# Shared CI helper: emits the structured errors from a build/test log as
# workflow-command annotations so failures are visible in the job page even
# when the raw log is too large to display. Matches real error codes
# (CS/MSB/XLS/error) and the XamlCompiler, and appends the log tail.
param(
    [Parameter(Mandatory = $true)]
    [string]$LogPath
)

$pattern = '(?i)\berror [A-Z]+[0-9]+|xls[0-9]+|xamlcompiler|build failed'
$errs = Select-String -Path $LogPath -Pattern $pattern -ErrorAction SilentlyContinue
if ($errs) {
    $errs | Select-Object -First 25 | ForEach-Object {
        Write-Output "::error::$($_.Line.Trim())"
    }
    Get-Content $LogPath -Tail 15 -ErrorAction SilentlyContinue | ForEach-Object {
        Write-Output "::error::$_"
    }
    return
}

if (Test-Path $LogPath) {
    Get-Content $LogPath -Tail 20 -ErrorAction SilentlyContinue | ForEach-Object {
        Write-Output "::error::$_"
    }
}
