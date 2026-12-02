# Pester 5 wiring tests for the desktop shell (spec §3–§10).
# Pure text parsing — no dotnet, no WPF runtime. Run on any OS:
#   Invoke-Pester -Path tests/SystemGuardian.Tests
#
# Structure: ONE Describe with its BeforeAll inside it — the Pester 5
# documented pattern for making setup variables visible to every It. The
# comment-stripping regex is inlined (no helper-function scope questions).

Describe 'Desktop shell wiring' {
    BeforeAll {
        try {
            $root = Resolve-Path "$PSScriptRoot/../.."
            $xamlPath = Join-Path $root 'src/SystemGuardian.Desktop/MainWindow.xaml'
            $csPath = Join-Path $root 'src/SystemGuardian.Desktop/MainWindow.xaml.cs'
            $stylesPath = Join-Path $root 'src/SystemGuardian.Desktop/Themes/Styles.xaml'
            $lightPath = Join-Path $root 'src/SystemGuardian.Desktop/Themes/Light.xaml'
            $darkPath = Join-Path $root 'src/SystemGuardian.Desktop/Themes/Dark.xaml'
            $appPath = Join-Path $root 'src/SystemGuardian.Desktop/App.xaml'
            $csprojPath = Join-Path $root 'src/SystemGuardian.Desktop/SystemGuardian.Desktop.csproj'

            $xamlRaw = Get-Content -Raw -LiteralPath $xamlPath
            $csRaw = Get-Content -Raw -LiteralPath $csPath
            $stylesRaw = Get-Content -Raw -LiteralPath $stylesPath
            $lightRaw = Get-Content -Raw -LiteralPath $lightPath
            $darkRaw = Get-Content -Raw -LiteralPath $darkPath
            $appRaw = Get-Content -Raw -LiteralPath $appPath

            $xaml = [regex]::Replace($xamlRaw, '<!--.*?-->', '', 'Singleline')
            $styles = [regex]::Replace($stylesRaw, '<!--.*?-->', '', 'Singleline')
            $light = [regex]::Replace($lightRaw, '<!--.*?-->', '', 'Singleline')
            $dark = [regex]::Replace($darkRaw, '<!--.*?-->', '', 'Singleline')

            $handlerNames = @([regex]::Matches($xaml, '(?<![A-Za-z])(?:Click|MouseDoubleClick|TextChanged|Checked)="(\w+)"') |
                ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique)
            $csHandlers = @([regex]::Matches($csRaw, 'void\s+(\w+)\s*\(\s*object\s+sender') |
                ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique)
            $xamlNames = @([regex]::Matches($xaml, 'x:Name="(\w+)"') | ForEach-Object { $_.Groups[1].Value })
            $lightKeys = @([regex]::Matches($light, 'x:Key="([\w.]+)"') | ForEach-Object { $_.Groups[1].Value })
            $darkKeys = @([regex]::Matches($dark, 'x:Key="([\w.]+)"') | ForEach-Object { $_.Groups[1].Value })
            $themeKeys = @($lightKeys + $darkKeys | Sort-Object -Unique)
            $styleKeys = @([regex]::Matches($styles, 'x:Key="([\w.]+)"') | ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique)
        }
        catch {
            Write-Output ("::error::DesktopXaml BeforeAll failed: " + (($_ | Out-String) -replace '\r?\n', ' | '))
            throw
        }
    }

    Context 'MainWindow.xaml wiring' {
        It 'Is well-formed XML' {
            { [xml]$xamlRaw } | Should -Not -Throw
        }

        It 'Declares unique x:Names' {
            $dupes = $xamlNames | Group-Object | Where-Object Count -GT 1
            ($dupes.Name -join ', ') | Should -BeNullOrEmpty -Because 'every x:Name must appear exactly once'
        }

        It 'References every XAML event handler in code-behind' {
            $missing = $handlerNames | Where-Object { $_ -notin $csHandlers }
            ($missing -join ', ') | Should -BeNullOrEmpty -Because 'a missing handler is a runtime crash on first click'
        }

        It 'References every code-behind event handler from XAML' {
            $dead = $csHandlers | Where-Object { $_ -notin $handlerNames }
            ($dead -join ', ') | Should -BeNullOrEmpty -Because 'unreferenced handlers are dead code that rots'
        }

        It 'Uses the unified Scan and optimize entry point' {
            $xaml | Should -Match 'AutomationProperties\.AutomationId="RunSmartReview"'
            $xaml | Should -Match 'Click="SmartReview_Click"'
            $xaml | Should -Match 'GroupStyle' -Because 'findings must group by severity'
        }

        It 'Uses the owned Windows task as the installed Guardian state' {
            $audit = Get-Content -Raw -LiteralPath (Join-Path $root 'src/SystemGuardian.Cli/ScheduledAudit.cs')
            $audit | Should -Match 'or "SystemGuardian\.exe"'
            $audit | Should -Match 'internal static bool IsMonitoringEnabled\('
            $csRaw | Should -Match 'var enabled = ScheduledAudit\.IsMonitoringEnabled\(\)'
            $csRaw | Should -Match 'if \(!ScheduledAudit\.IsMonitoringEnabled\(\)\) ScheduledAudit\.Enable\(\)'
            $csRaw | Should -Match 'else ScheduledAudit\.Disable\(\)'
            $csRaw | Should -Not -Match 'GuardianEnabled\.IsChecked = _settings\.BackgroundAgentEnabled'
            $xaml | Should -Match 'Enable scheduled monitoring'
        }

        It 'Displays the assembly version rather than stale literal text' {
            $xaml | Should -Match 'x:Name="VersionLabel"'
            $csRaw | Should -Match 'VersionLabel\.Text = .*GetExecutingAssembly'
        }

        It 'Inherits foreground and renders profile names rather than record dumps' {
            $styles | Should -Not -Match '<Style TargetType="TextBlock">\s*<Setter Property="Foreground"'
            $xaml | Should -Match '<ComboBox\.ItemTemplate><DataTemplate><TextBlock Text="\{Binding Name\}"'
        }

        It 'Keeps the emergency stop on the Auto Guardian panel' {
            $xaml | Should -Match 'AutomationProperties\.AutomationId="EmergencyStop"'
            $xaml | Should -Match 'Click="EmergencyStop_Click"'
        }

        It 'Keeps all smoke-test AutomationIds' {
            foreach ($id in @('ThemeToggle', 'RecoveryRefresh', 'RecoveryUndo', 'SettingsSave', 'GuardianSave', 'RunSmartReview', 'ReviewSummary', 'SelfTest', 'DupScan', 'DashboardTab', 'PerformanceTab', 'StorageTab', 'GuardianTab', 'RecoveryTab')) {
                $xaml | Should -Match ([regex]::Escape('AutomationId="' + $id + '"')) -Because "AutomationId $id is part of the public surface"
            }
        }

        It 'Presents dashboard metrics first' {
            $dash = ($xaml -split 'PanelPerformance')[0]
            foreach ($token in @('x:Name="Cpu"', 'x:Name="Ram"', 'x:Name="RamAvail"', 'x:Name="GpuMetric"', 'x:Name="Disk"', 'x:Name="Battery"', 'x:Name="GuardianStatus"')) {
                $dash | Should -Match ([regex]::Escape($token)) -Because 'dashboard must show CPU, RAM+available, GPU, drive, battery, guardian state'
            }
        }
    }

    Context 'Desktop resource wiring' {
        It 'Light and Dark themes define an identical key set' {
            ($lightKeys -join ',') | Should -Be ($darkKeys -join ',') -Because 'theme swaps must never miss a brush'
        }

        It 'Never shadows a theme brush key from Styles.xaml' {
            # Styles.xaml is merged AFTER the theme, so a same-named key there wins
            # the reverse lookup and would replace a brush with a Style at runtime.
            $shadowed = $styleKeys | Where-Object { $_ -in $lightKeys }
            ($shadowed -join ', ') | Should -BeNullOrEmpty -Because 'the Muted style/brush collision broke the WPF markup compile once already'
        }

        It 'Resolves every DynamicResource key used by the shell and styles' {
            $used = @([regex]::Matches($xaml + $styles, 'DynamicResource\s+([\w.]+)') | ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique)
            $missing = $used | Where-Object { $_ -notin $themeKeys -and $_ -notin $styleKeys }
            ($missing -join ', ') | Should -BeNullOrEmpty -Because 'an unresolved DynamicResource renders as a blank/throwing element'
        }

        It 'Defines every StaticResource the shell names explicitly' {
            $used = @([regex]::Matches($xaml, 'StaticResource\s+(?!\{)([\w.]+)') | ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique)
            $missing = $used | Where-Object { $_ -notin $styleKeys }
            ($missing -join ', ') | Should -BeNullOrEmpty
        }

        It 'Merges theme first and styles second' {
            $sources = @([regex]::Matches($appRaw, 'Source="([^"]+)"') | ForEach-Object { $_.Groups[1].Value })
            $sources.Count | Should -Be 2 -Because 'exactly theme + styles'
            $sources[0] | Should -Match 'Themes/(Light|Dark)\.xaml'
            $sources[1] | Should -Match 'Themes/Styles\.xaml'
        }

        It 'Contains no forbidden legacy tokens' {
            ($xaml + $styles) | Should -Not -Match 'SelectiveItemsPresenter'
            ($xaml + $styles) | Should -Not -Match 'RowHeaderBackground'
        }

        It 'Embeds the application icon' {
            $csproj = Get-Content -Raw -LiteralPath $csprojPath
            $csproj | Should -Match '<ApplicationIcon>app\.ico</ApplicationIcon>'
            (Test-Path -LiteralPath (Join-Path $root 'src/SystemGuardian.Desktop/app.ico')) | Should -BeTrue
        }

        It 'Keeps sidebar navigation keys aligned with panel names' {
            foreach ($key in @('dashboard', 'performance', 'storage', 'guardian', 'settings')) {
                $xaml | Should -Match ([regex]::Escape('Tag="' + $key + '"')) -Because 'nav radio Tag drives ShowPanel routing'
            }
        }
    }
}
