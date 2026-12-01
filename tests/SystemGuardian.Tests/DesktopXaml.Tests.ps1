# Pester 5 wiring tests for the desktop shell (spec §3–§10).
# Pure text parsing — no dotnet, no WPF runtime. Run on any OS:
#   Invoke-Pester -Path tests/SystemGuardian.Tests

# Top-level helper (not inside BeforeAll: functions must live in the file scope
# to be visible from every It block).
function Get-WithoutComments([string]$text) {
    [regex]::Replace($text, '<!--.*?-->', '', 'Singleline')
}

BeforeAll {
    $root = Resolve-Path "$PSScriptRoot/../.."
    $xamlPath = Join-Path $root 'src/SystemGuardian.Desktop/MainWindow.xaml'
    $csPath = Join-Path $root 'src/SystemGuardian.Desktop/MainWindow.xaml.cs'
    $stylesPath = Join-Path $root 'src/SystemGuardian.Desktop/Themes/Styles.xaml'
    $lightPath = Join-Path $root 'src/SystemGuardian.Desktop/Themes/Light.xaml'
    $darkPath = Join-Path $root 'src/SystemGuardian.Desktop/Themes/Dark.xaml'
    $appPath = Join-Path $root 'src/SystemGuardian.Desktop/App.xaml'
    $csprojPath = Join-Path $root 'src/SystemGuardian.Desktop/SystemGuardian.Desktop.csproj'

    $script:XamlRaw = Get-Content -Raw $xamlPath
    $script:CsRaw = Get-Content -Raw $csPath
    $script:StylesRaw = Get-Content -Raw $stylesPath
    $script:LightRaw = Get-Content -Raw $lightPath
    $script:DarkRaw = Get-Content -Raw $darkPath
    $script:AppRaw = Get-Content -Raw $appPath
    $script:Xaml = Get-WithoutComments $XamlRaw
    $script:Styles = Get-WithoutComments $StylesRaw

    $script:HandlerNames = [regex]::Matches($Xaml, '(?<![A-Za-z])(?:Click|MouseDoubleClick|TextChanged|Checked)="(\w+)"') |
        ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique
    $script:CsHandlers = [regex]::Matches($CsRaw, 'void\s+(\w+)\s*\(\s*object\s+sender') |
        ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique
    $script:XamlNames = [regex]::Matches($Xaml, 'x:Name="(\w+)"') | ForEach-Object { $_.Groups[1].Value }
    $l = [regex]::Matches((Get-WithoutComments $LightRaw), 'x:Key="([\w.]+)"') | ForEach-Object { $_.Groups[1].Value }
    $d = [regex]::Matches((Get-WithoutComments $DarkRaw), 'x:Key="([\w.]+)"') | ForEach-Object { $_.Groups[1].Value }
    $script:ThemeKeys = @($l) + @($d) | Sort-Object -Unique
    $script:StyleKeys = [regex]::Matches($Styles, 'x:Key="([\w.]+)"') | ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique
}

Describe 'MainWindow.xaml wiring' {
    It 'Is well-formed XML' {
        { [xml]$XamlRaw } | Should -Not -Throw
    }

    It 'Declares unique x:Names' {
        $dupes = $XamlNames | Group-Object | Where-Object Count -GT 1
        $dupes.Name -join ', ' | Should -BeNullOrEmpty -Because 'every x:Name must appear exactly once'
    }

    It 'References every XAML event handler in code-behind' {
        $missing = $HandlerNames | Where-Object { $_ -notin $CsHandlers }
        ($missing -join ', ') | Should -BeNullOrEmpty -Because 'a missing handler is a runtime crash on first click'
    }

    It 'References every code-behind event handler from XAML' {
        $dead = $CsHandlers | Where-Object { $_ -notin $HandlerNames }
        ($dead -join ', ') | Should -BeNullOrEmpty -Because 'unreferenced handlers are dead code that rots'
    }

    It 'Uses the unified Scan & optimize entry point' {
        $Xaml | Should -Match 'AutomationProperties\.AutomationId="RunSmartReview"'
        $Xaml | Should -Match 'Click="SmartReview_Click"'
        $Xaml | Should -Match 'GroupStyle' -Because 'findings must group by severity (spec §4)'
    }

    It 'Keeps the emergency stop on the Auto Guardian panel' {
        $Xaml | Should -Match 'AutomationProperties\.AutomationId="EmergencyStop"'
        $Xaml | Should -Match 'Click="EmergencyStop_Click"'
    }

    It 'Keeps all smoke-test AutomationIds' {
        foreach ($id in @('ThemeToggle', 'RecoveryRefresh', 'RecoveryUndo', 'SettingsSave', 'GuardianSave', 'RunSmartReview', 'ReviewSummary', 'SelfTest', 'DupScan', 'DashboardTab', 'PerformanceTab', 'StorageTab', 'GuardianTab', 'RecoveryTab')) {
            $Xaml | Should -Match ([regex]::Escape("AutomationId=`"$id`"")) -Because "AutomationId $id is part of the public surface"
        }
    }

    It 'Presents dashboard metrics first (spec §3)' {
        $dash = $Xaml -split 'PanelPerformance' | Select-Object -First 1
        foreach ($token in @('x:Name="Cpu"', 'x:Name="Ram"', 'x:Name="RamAvail"', 'x:Name="GpuMetric"', 'x:Name="Disk"', 'x:Name="Battery"', 'x:Name="GuardianStatus"')) {
            $dash | Should -Match ([regex]::Escape($token)) -Because 'dashboard must show CPU, RAM+available, GPU, drive, battery, guardian state'
        }
    }
}

Describe 'Desktop resource wiring' {
    It 'Light and Dark themes define an identical key set' {
        $l = [regex]::Matches((Get-WithoutComments $LightRaw), 'x:Key="([\w.]+)"') | ForEach-Object { $_.Groups[1].Value } | Sort-Object
        $d = [regex]::Matches((Get-WithoutComments $DarkRaw), 'x:Key="([\w.]+)"') | ForEach-Object { $_.Groups[1].Value } | Sort-Object
        ($l -join ',') | Should -Be ($d -join ',') -Because 'theme swaps must never miss a brush'
    }

    It 'Never shadows a theme brush key from Styles.xaml' {
        # Styles.xaml is merged AFTER the theme, so a same-named key there wins
        # the reverse lookup and would replace a brush with a Style at runtime.
        $theme = [regex]::Matches((Get-WithoutComments $LightRaw), 'x:Key="([\w.]+)"') | ForEach-Object { $_.Groups[1].Value }
        $shadowed = $StyleKeys | Where-Object { $_ -in $theme }
        ($shadowed -join ', ') | Should -BeNullOrEmpty -Because 'the Muted style/brush collision broke the WPF markup compile once already'
    }

    It 'Resolves every DynamicResource key used by the shell and styles' {
        $used = [regex]::Matches($Xaml + $Styles, 'DynamicResource\s+([\w.]+)') | ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique
        $missing = $used | Where-Object { $_ -notin $ThemeKeys -and $_ -notin $StyleKeys }
        ($missing -join ', ') | Should -BeNullOrEmpty -Because 'an unresolved DynamicResource renders as a blank/throwing element'
    }

    It 'Defines every StaticResource the shell names explicitly' {
        $used = [regex]::Matches($Xaml, 'StaticResource\s+(?!\{)([\w.]+)') | ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique
        $missing = $used | Where-Object { $_ -notin $StyleKeys }
        ($missing -join ', ') | Should -BeNullOrEmpty
    }

    It 'Merges theme first and styles second (ApplyTheme swaps index 0 only)' {
        $sources = [regex]::Matches($AppRaw, 'Source="([^"]+)"') | ForEach-Object { $_.Groups[1].Value }
        $sources.Count | Should -Be 2 -Because 'exactly theme + styles'
        $sources[0] | Should -Match 'Themes/(Light|Dark)\.xaml'
        $sources[1] | Should -Match 'Themes/Styles\.xaml'
    }

    It 'Contains no forbidden legacy tokens' {
        $Xaml + $Styles | Should -Not -Match 'SelectiveItemsPresenter'
        $Xaml + $Styles | Should -Not -Match 'RowHeaderBackground'
    }

    It 'Embeds the application icon' {
        $csproj = Get-Content -Raw $csprojPath
        $csproj | Should -Match '<ApplicationIcon>app\.ico</ApplicationIcon>'
        Test-Path (Join-Path $root 'src/SystemGuardian.Desktop/app.ico') | Should -BeTrue
    }

    It 'Keeps sidebar navigation keys aligned with panel names' {
        foreach ($key in @('dashboard', 'performance', 'storage', 'guardian', 'settings')) {
            $Xaml | Should -Match ([regex]::Escape("Tag=`"$key`"")) -Because 'nav radio Tag drives ShowPanel routing'
        }
    }
}
