# Pester 5 tests for the System Guardian PowerShell module.
# Run on Windows:  Invoke-Pester -Path tests/SystemGuardian.Tests

BeforeAll {
    $modulePath = Resolve-Path "$PSScriptRoot/../../modules/SystemGuardian/SystemGuardian.psd1"
    Import-Module $modulePath -Force
}

AfterAll {
    Remove-Module SystemGuardian -ErrorAction SilentlyContinue
}

Describe 'Safety policy' {
    It 'Exposes a non-empty forbid list' {
        $p = Get-GuardianSafetyPolicy
        $p.ForbiddenOperationKeys.Count | Should -BeGreaterThan 0
        $p.ProtectedServices -contains 'WinDefend' | Should -BeTrue
    }

    It 'Flags a protected system service name' {
        Test-GuardianComponent -Name 'WinDefend' | Should -BeTrue
        Test-GuardianComponent -Name 'MsMpEng.exe' | Should -BeTrue
        Test-GuardianComponent -Name 'notepad' | Should -BeFalse
    }
}

Describe 'Test-GuardianOperation' {
    It 'Denies a forbidden operation key' {
        $r = Test-GuardianOperation -OperationKey 'DisableDefender' -Risk High
        $r.Decision | Should -Be 'Denied'
    }

    It 'Denies a protected system service target' {
        $r = Test-GuardianOperation -OperationKey 'StopService' -Risk Medium -Parameters @{ name = 'wuauserv' }
        $r.Decision | Should -Be 'Denied'
    }

    It 'Denies a protected registry path' {
        $r = Test-GuardianOperation -OperationKey 'SetRegistry' -Risk Medium -Parameters @{ registryPath = 'HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System' }
        $r.Decision | Should -Be 'Denied'
    }

    It 'Denies a protected user directory' {
        $r = Test-GuardianOperation -OperationKey 'DeletePath' -Risk Medium -Parameters @{ path = 'C:\Users\me\Documents\old' }
        $r.Decision | Should -Be 'Denied'
    }

    It 'Allows a low-risk operation' {
        $r = Test-GuardianOperation -OperationKey 'DisableStartupItem' -Risk Low -Parameters @{ names = 'Spotify' }
        $r.Decision | Should -Be 'Allowed'
    }

    It 'Requires approval for medium risk' {
        $r = Test-GuardianOperation -OperationKey 'ThrottleProcess' -Risk Medium -Parameters @{ pids = '1234' }
        $r.Decision | Should -Be 'RequiresApproval'
    }

    It 'Dry-run preview is allowed for safe operations' {
        $r = Test-GuardianOperation -OperationKey 'DisableStartupItem' -Risk Low -Parameters @{ names = 'Spotify' } -DryRun
        $r.Decision | Should -Be 'Allowed'
    }

    It 'Dry-run cannot whitewash a forbidden operation' {
        $r = Test-GuardianOperation -OperationKey 'DisableFirewall' -Risk Critical -DryRun
        $r.Decision | Should -Be 'Denied'
    }
}

Describe 'Get-GuardianTempFiles (safe enumeration)' {
    BeforeAll {
        $folder = Join-Path $TestDrive 'temp'
        New-Item -ItemType Directory -Path $folder -Force | Out-Null
        $old = Join-Path $folder 'old.tmp'; New-Item -ItemType File -Path $old | Out-Null
        (Get-Item $old).LastWriteTime = (Get-Date).AddDays(-30)
        $recent = Join-Path $folder 'recent.tmp'; New-Item -ItemType File -Path $recent | Out-Null
        $ro = Join-Path $folder 'locked.tmp'; New-Item -ItemType File -Path $ro | Out-Null
        (Get-Item $ro).LastWriteTime = (Get-Date).AddDays(-30)
        Set-ItemProperty -Path $ro -Name IsReadOnly -Value $true
    }

    It 'Refuses deletion until the cleanup engine is verified' {
        { Remove-GuardianTempFiles -Path $folder -Confirm:$false } | Should -Throw
        Test-Path (Join-Path $folder 'old.tmp') | Should -BeTrue
    }

    It 'Returns only old, writable, matching temp files' {
        $files = @(Get-GuardianTempFiles -Path $folder -OlderThanDays 14)
        $files.Count | Should -Be 1
        $files[0].Name | Should -Be 'old.tmp'
    }
}

Describe 'Get-GuardianAudit' {
    It 'Returns an object with RAM usage and disk info' {
        $a = Get-GuardianAudit
        $a | Should -Not -BeNullOrEmpty
        $a.PSObject.Properties.Name -contains 'RamUsedPercent' | Should -BeTrue
        $a.PSObject.Properties.Name -contains 'Disks' | Should -BeTrue
    }
}
