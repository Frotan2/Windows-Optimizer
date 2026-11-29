# Canonical unsigned, maintenance Windows x64 preview package.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Push-Location $root
try {
    $iscc = Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'
    if (-not (Test-Path -LiteralPath $iscc)) {
        $cmd = Get-Command ISCC.exe -ErrorAction SilentlyContinue
        if ($cmd) { $iscc = $cmd.Source }
        else {
            choco install innosetup -y --no-progress --accept-license
            if ($LASTEXITCODE -ne 0) { throw 'Inno Setup installation failed.' }
        }
    }
    if (-not (Test-Path -LiteralPath $iscc)) { throw 'ISCC.exe not found.' }
    foreach ($component in @('app','cli','worker')) {
        $project = if ($component -eq 'app') { 'src/SystemGuardian.Desktop' } elseif ($component -eq 'cli') { 'src/SystemGuardian.Cli' } else { 'src/SystemGuardian.Worker' }
        dotnet publish $project -c Release -r win-x64 --self-contained true -o "installer/publish/$component"
        if ($LASTEXITCODE -ne 0) { throw "Publish failed: $component" }
    }
    foreach ($file in @('installer/publish/app/SystemGuardian.exe','installer/publish/cli/guardian.exe','installer/publish/worker/guardian-worker.exe')) {
        if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing $file" }
    }
    & $iscc installer/SystemGuardian.iss
    if ($LASTEXITCODE -ne 0) { throw 'Inno compilation failed.' }
    $setup = Get-Item installer/dist/SystemGuardian-Setup-x64.exe -ErrorAction Stop
    $hash = (Get-FileHash $setup.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $($setup.Name)" | Set-Content installer/dist/SHA256SUMS.txt -Encoding ascii
} finally { Pop-Location }
