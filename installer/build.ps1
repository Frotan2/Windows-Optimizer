<#
    build.ps1 — publish all components and (optionally) build the installer.
    Run on Windows with the .NET 8 SDK and the Windows App SDK installed.
#>
param(
    [ValidateSet('app','broker','service','all')] [string]$What = 'all',
    [string]$Runtime = 'win-x64',
    [string]$Config = 'Release',
    [switch]$Inno,
    [switch]$Wix
)

$ErrorActionPreference = 'Stop'
$root = Resolve-Path "$PSScriptRoot/.."
$out = Join-Path $PSScriptRoot 'publish'

function Publish([string]$project, [string]$sub) {
    $dest = Join-Path $out $sub
    Write-Host "Publishing $project -> $dest"
    dotnet publish (Join-Path $root $project) -c $Config -r $Runtime --self-contained false -o $dest
}

switch ($What) {
    'app'     { Publish 'src/SystemGuardian.App' 'app' }
    'broker'  { Publish 'src/SystemGuardian.PrivilegeBroker' 'broker' }
    'service' { Publish 'src/SystemGuardian.Service' 'service' }
    'all'     { Publish 'src/SystemGuardian.App' 'app'; Publish 'src/SystemGuardian.PrivilegeBroker' 'broker'; Publish 'src/SystemGuardian.Service' 'service' }
}

if ($Inno) { iscc.exe (Join-Path $PSScriptRoot 'SystemGuardian.iss') }
if ($Wix)  { candle.exe (Join-Path $PSScriptRoot 'Product.wxs') -out (Join-Path $PSScriptRoot 'Product.wixobj'); light.exe -ext WixUIExtension (Join-Path $PSScriptRoot 'Product.wixobj') -out (Join-Path $PSScriptRoot 'SystemGuardian.msi') }

Write-Host "Publish complete. Review unsigned binaries before signing (installer/sign.ps1)."
