# SystemGuardian.psm1
# Safe, local-only Windows maintenance helpers. Mirrors the C# safety policy so
# scripted callers get exactly the same guarantees: no protected component is
# ever touched, cleanup is preview-first, and every action is auditable.
# Compatible with Windows PowerShell 5.1 and PowerShell 7+.

$script:GuardianForbiddenOperationKeys = @(
    'DisableDefender',
    'DisableRealTimeProtection',
    'DisableFirewall',
    'DisableWindowsUpdate',
    'LowerUac',
    'DisableBitLocker',
    'DisableSecureBoot',
    'DisableSystemRestore',
    'DeletePersonalFiles',
    'MassDisableServices',
    'RunArbitraryCommand',
    'EditSystemRegistryBulk',
    'FlushRam',
    'DebloatAggressive'
)

$script:GuardianProtectedServices = @(
    'WinDefend', 'MsMpSvc', 'SecurityHealthService', 'wscsvc', 'Sense',
    'mpssvc', 'MpsSvc', 'BFE',
    'wuauserv', 'UsoSvc', 'WaaSMedicSvc', 'DoSvc',
    'VSS', 'WinRE', 'WindowsRecoveryEnvironment', 'SDRSVC', 'WerSvc', 'StateRepository',
    'BDESVC',
    'lmhosts', 'Dnscache', 'NlaSvc', 'RpcSs', 'RpcEptMapper', 'DcomLaunch', 'LSM',
    'Power', 'PlugPlay', 'UserManager', 'SamSs', 'EventLog', 'Schedule', 'Theme',
    'CryptSvc', 'Winmgmt', 'TrustedInstaller', 'MMCSS'
)

$script:GuardianProtectedProcesses = @(
    'MsMpEng.exe', 'MpCmdRun.exe', 'SecurityHealthSystray.exe', 'smss.exe', 'csrss.exe',
    'wininit.exe', 'services.exe', 'lsass.exe', 'system', 'System', 'Registry', 'dwm.exe',
    'explorer.exe', 'audiodg.exe', 'fontdrvhost.exe', 'WmiPrvSE.exe'
)

$script:GuardianProtectedRegistryPaths = @(
    'HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System',
    'HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows Defender',
    'HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy',
    'HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate'
)

$script:GuardianProtectedDirectoryNames = @(
    'Documents', 'My Documents', 'Pictures', 'Music', 'Videos', 'Downloads', 'Desktop',
    'Contacts', 'Favorites', 'Links', 'Saved Games', '3D Objects', 'AppData',
    '.git', '.ssh', '.gnupg', 'Passwords', 'Wallets', 'BrowserProfiles'
)

function Get-GuardianSafetyPolicy {
    [CmdletBinding()]
    [OutputType([pscustomobject])]
    param()
    [pscustomobject]@{
        ForbiddenOperationKeys  = $script:GuardianForbiddenOperationKeys
        ProtectedServices       = $script:GuardianProtectedServices
        ProtectedProcesses      = $script:GuardianProtectedProcesses
        ProtectedRegistryPaths  = $script:GuardianProtectedRegistryPaths
        ProtectedDirectoryNames = $script:GuardianProtectedDirectoryNames
    }
}

function Test-GuardianComponent {
    [CmdletBinding()]
    [OutputType([bool])]
    param(
        [Parameter(Mandatory, Position = 0)]
        [string]$Name
    )
    if ([string]::IsNullOrWhiteSpace($Name)) { return $false }
    $n = $Name.Trim()
    if ($script:GuardianProtectedServices -contains $n) { return $true }
    if ($script:GuardianProtectedProcesses -contains $n) { return $true }
    $withExe = $n
    if (-not $n.EndsWith('.exe', [StringComparison]::OrdinalIgnoreCase)) { $withExe = "$n.exe" }
    return ($script:GuardianProtectedProcesses -contains $withExe)
}

function Test-GuardianProtectedRegistryPath {
    [CmdletBinding()]
    [OutputType([bool])]
    param(
        [Parameter(Mandatory, Position = 0)]
        [string]$Path
    )
    if ([string]::IsNullOrWhiteSpace($Path)) { return $false }
    foreach ($p in $script:GuardianProtectedRegistryPaths) {
        if ($Path.ToLowerInvariant().StartsWith($p.ToLowerInvariant())) { return $true }
    }
    return $false
}

function Test-GuardianProtectedDirectory {
    [CmdletBinding()]
    [OutputType([bool])]
    param(
        [Parameter(Mandatory, Position = 0)]
        [string]$Path
    )
    if ([string]::IsNullOrWhiteSpace($Path)) { return $false }
    $segments = $Path.Split([char[]]@('\', '/'), [StringSplitOptions]::RemoveEmptyEntries)
    foreach ($segment in $segments) {
        if ($script:GuardianProtectedDirectoryNames -contains $segment.Trim()) { return $true }
    }
    return $false
}

function Test-GuardianOperation {
    [CmdletBinding()]
    [OutputType([pscustomobject])]
    param(
        [Parameter(Mandatory, Position = 0)]
        [string]$OperationKey,

        [Parameter(Mandatory, Position = 1)]
        [ValidateSet('None', 'Low', 'Medium', 'High', 'Critical')]
        [string]$Risk,

        [hashtable]$Parameters = @{},

        [switch]$DryRun
    )
    $reasons = @()

    # 1) Categorically forbidden operations.
    if ($script:GuardianForbiddenOperationKeys -contains $OperationKey) {
        $reasons += "Operation '$OperationKey' is prohibited by the safety policy."
        return [pscustomobject]@{ Decision = 'Denied'; Reasons = $reasons }
    }

    # 2) Protected targets referenced by any parameter.
    foreach ($key in $Parameters.Keys) {
        $value = [string]$Parameters[$key]
        $kl = $key.ToLowerInvariant()

        if ($kl.Contains('name') -and (Test-GuardianComponent -Name $value)) {
            $reasons += "Target '$value' is a protected system component and cannot be modified."
            return [pscustomobject]@{ Decision = 'Denied'; Reasons = $reasons }
        }
        if ($kl.Contains('registry') -and (Test-GuardianProtectedRegistryPath -Path $value)) {
            $reasons += "Registry path '$value' is protected by the safety policy."
            return [pscustomobject]@{ Decision = 'Denied'; Reasons = $reasons }
        }
        if ($kl.Contains('path') -and (Test-GuardianProtectedDirectory -Path $value)) {
            $reasons += "Path '$value' is within a protected user directory."
            return [pscustomobject]@{ Decision = 'Denied'; Reasons = $reasons }
        }
    }

    # 3) Dry-run previews are simulated only (never executed).
    if ($DryRun) {
        $reasons += 'Dry-run preview: no changes will be made.'
        return [pscustomobject]@{ Decision = 'Allowed'; Reasons = $reasons }
    }

    # 4) Risk-based gating.
    switch ($Risk) {
        'Critical' {
            $reasons += 'Critical operation requires elevation and explicit approval.'
            return [pscustomobject]@{ Decision = 'RequiresElevation'; Reasons = $reasons }
        }
        'High' {
            $reasons += 'High-risk operation requires elevation and explicit approval.'
            return [pscustomobject]@{ Decision = 'RequiresElevation'; Reasons = $reasons }
        }
        'Medium' {
            $reasons += 'Medium-risk operation requires explicit approval.'
            return [pscustomobject]@{ Decision = 'RequiresApproval'; Reasons = $reasons }
        }
        default {
            $reasons += 'Low-risk operation permitted.'
            return [pscustomobject]@{ Decision = 'Allowed'; Reasons = $reasons }
        }
    }
}

function Get-GuardianTempFiles {
    [CmdletBinding()]
    [OutputType([System.IO.FileInfo[]])]
    param(
        [Parameter(Mandatory, Position = 0)]
        [string]$Path,

        [int]$OlderThanDays = 14
    )
    $root = $Path
    if (-not (Test-Path -LiteralPath $root -PathType Container)) { return @() }
    $item = Get-Item -LiteralPath $root -Force
    if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
        throw "Temp root '$root' is a reparse point; refusing to walk it."
    }
    $cut = (Get-Date).AddDays(-$OlderThanDays)
    $result = @()
    foreach ($f in Get-ChildItem -LiteralPath $root -File -Force -ErrorAction SilentlyContinue) {
        $attrs = $f.Attributes
        if (($attrs -band ([IO.FileAttributes]::ReparsePoint -bor [IO.FileAttributes]::System -bor [IO.FileAttributes]::ReadOnly)) -ne 0) { continue }
        if ($f.LastWriteTime -ge $cut) { continue }
        if ($f.Extension -notin @('.tmp', '.temp')) { continue }
        $result += $f
    }
    return $result
}

function Remove-GuardianTempFiles {
    [CmdletBinding(SupportsShouldProcess = $true, ConfirmImpact = 'High')]
    [OutputType([pscustomobject])]
    param(
        [Parameter(Mandatory, Position = 0)]
        [string]$Path,

        [int]$OlderThanDays = 14
    )
    $files = @(Get-GuardianTempFiles -Path $Path -OlderThanDays $OlderThanDays)
    $deleted = 0
    $bytes = 0
    $skipped = 0
    foreach ($f in $files) {
        try {
            $fresh = Get-Item -LiteralPath $f.FullName -Force
            if ($fresh.PSIsContainer -or
                (($fresh.Attributes -band ([IO.FileAttributes]::ReparsePoint -bor [IO.FileAttributes]::System -bor [IO.FileAttributes]::ReadOnly)) -ne 0) -or
                $fresh.LastWriteTime -ge (Get-Date).AddDays(-$OlderThanDays) -or
                $fresh.Extension -notin @('.tmp', '.temp')) {
                $skipped++
                continue
            }
            $size = $fresh.Length
            if ($PSCmdlet.ShouldProcess($fresh.FullName, 'Delete temporary file')) {
                Remove-Item -LiteralPath $fresh.FullName -Force -ErrorAction Stop
                $deleted++
                $bytes += $size
            } else {
                $skipped++
            }
        } catch {
            $skipped++
        }
    }
    [pscustomobject]@{ Deleted = $deleted; Bytes = $bytes; Skipped = $skipped }
}

function Get-GuardianAudit {
    [CmdletBinding()]
    [OutputType([pscustomobject])]
    param()
    $os = Get-CimInstance Win32_OperatingSystem -ErrorAction Stop
    $cpu = @(Get-CimInstance Win32_Processor -ErrorAction Stop)
    $disk = @(Get-CimInstance Win32_LogicalDisk -Filter 'DriveType=3' -ErrorAction Stop)

    $ramUsedPercent = 0.0
    if ($os.TotalVisibleMemorySize -gt 0) {
        $ramUsedPercent = [math]::Round(100 * (1 - [double]$os.FreePhysicalMemory / [double]$os.TotalVisibleMemorySize), 1)
    }

    $disks = @($disk | ForEach-Object {
        [pscustomobject]@{
            DeviceID = $_.DeviceID
            SizeGB   = [math]::Round([double]$_.Size / 1GB, 1)
            FreeGB   = [math]::Round([double]$_.FreeSpace / 1GB, 1)
        }
    })

    [pscustomobject]@{
        Time            = (Get-Date).ToString('o')
        Windows         = $os.Caption
        Build           = $os.BuildNumber
        Cpu             = @($cpu | Select-Object Name, LoadPercentage)
        RamUsedPercent  = $ramUsedPercent
        Disks           = $disks
        ProcessCount    = @(Get-Process).Count
    }
}

Export-ModuleMember -Function @(
    'Get-GuardianSafetyPolicy',
    'Test-GuardianComponent',
    'Test-GuardianOperation',
    'Test-GuardianProtectedRegistryPath',
    'Test-GuardianProtectedDirectory',
    'Get-GuardianTempFiles',
    'Remove-GuardianTempFiles',
    'Get-GuardianAudit'
)
