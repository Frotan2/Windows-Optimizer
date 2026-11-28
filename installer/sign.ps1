<#
    sign.ps1 — Authenticode signing helper for release binaries.
    REQUIRES an EV or standard Authenticode code-signing certificate owned by the
    project owner. This script is provided for the owner to run; it is NOT executed
    by CI by default because the certificate/secret is not in this repository.

    Usage:  .\sign.ps1 -Folder publish -TimestampUrl http://timestamp.digicert.com
#>
[CmdletBinding()]
param(
    [string]$Folder = "publish",
    [string]$CertThumbprint = $env:SIGN_THUMBPRINT,
    [string]$TimestampUrl = "http://timestamp.digicert.com"
)

if (-not $CertThumbprint) { throw "Set -CertThumbprint or SIGN_THUMBPRINT env var to your code-signing cert." }

$files = Get-ChildItem -Path $Folder -Recurse -Include *.exe,*.dll
foreach ($f in $files) {
    Write-Host "Signing $($f.FullName)"
    signtool.exe sign /tr $TimestampUrl /td SHA256 /fd SHA256 /sha1 $CertThumbprint $f.FullName
}

# Generate an integrity manifest so users can verify downloads.
$hashes = $files | ForEach-Object { "$((Get-FileHash $_.FullName -Algorithm SHA256).Hash)  $($_.Name)" }
Set-Content -Path (Join-Path $Folder "integrity.sha256") -Value ($hashes -join "`n")
Write-Host "Wrote integrity.sha256 manifest."
