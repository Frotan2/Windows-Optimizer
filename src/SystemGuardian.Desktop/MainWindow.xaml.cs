using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Extensions.Logging.Abstractions;
using SystemGuardian.Cli;
using SystemGuardian.Core.Configuration;
using SystemGuardian.Core.Diagnostics;
using SystemGuardian.Core.Monitoring;
using SystemGuardian.Core.Decisions;
using SystemGuardian.Core.Models;
using SystemGuardian.Core.Persistence;
using SystemGuardian.Core.Profiles;
using SystemGuardian.Core.Platform.Windows;
using SystemGuardian.Core.Recovery;
using SystemGuardian.Core.Safety;

namespace SystemGuardian.Desktop;

public partial class MainWindow : Window
{
    private readonly WindowsPlatformAdapter _platform = new(NullLogger<WindowsPlatformAdapter>.Instance);
    private readonly SafeTempCleaner _cleaner = new();
    private readonly PowerPlanManager _power = new();
    private readonly StartupManager _startup = new();
    private readonly SqliteStore _store;
    private readonly TransactionJournal _journal;
    private readonly RecoveryEngine _recovery;
    private IReadOnlyList<AppInventoryItem> _apps = Array.Empty<AppInventoryItem>();
    private IReadOnlyDictionary<string, DateTimeOffset> _lastUsed = new Dictionary<string, DateTimeOffset>();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(15) };
    private TempCleanupPreview? _preview;
    private GuardianSettings _settings = new();
    private string _theme = "Light";
    private readonly ProfileManager _profiles = new(NullLogger<ProfileManager>.Instance);
    private CancellationTokenSource? _diskScan;
    private CancellationTokenSource? _dupScan;
    private bool _refreshing, _busy, _closed;
    // Adaptive refresh and lazy panels (spec §8: no needless work while idle).
    private int _tick;
    private bool _memoryAutoShown;
    private NvidiaGpuReport? _lastExplicitGpu;
    private bool _storageOverviewLoaded;
    private bool _guardianStatusLoaded;
    private string? _screenshotDir;
    private DiskReport? _lastDiskReport;
    private long _lastDupReclaimable;
    private bool _syncingNav;
    private static string DataDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SystemGuardian");

    public MainWindow()
    {
        InitializeComponent();
        VersionLabel.Text = "Local maintenance • Personal edition • " + (System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "unknown");
        DiskRoot.Text = Path.GetPathRoot(Environment.SystemDirectory) ?? Environment.SystemDirectory;
        DupRoot.Text = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Hardware.Text = $"{Environment.MachineName}  •  Windows {Environment.OSVersion.Version.Build}  •  {Environment.ProcessorCount} logical processors";
        _store = new SqliteStore(Path.Combine(DataDir, "guardian.db"), NullLogger<SqliteStore>.Instance);
        _journal = new TransactionJournal(Path.Combine(DataDir, "transactions.jsonl"), NullLogger<TransactionJournal>.Instance);
        _recovery = new RecoveryEngine(
            _store,
            _platform,
            NullLogger<RecoveryEngine>.Instance,
            _journal,
            new OperationExecutorRegistry(new IOperationExecutor[]
            {
                new StartupItemExecutor(),
                new PowerPlanExecutor(),
                new ProcessPriorityExecutor(),
                new ScheduledTaskExecutor()
            }),
            new SafetyEngine(NullLogger<SafetyEngine>.Instance));
        Loaded += async (_, _) =>
        {
            try { await _store.InitializeAsync(); }
            catch (Exception ex) { Status.Text = "Recovery store unavailable: " + ex.Message; }
            try { await LoadSettingsUiAsync(); }
            catch (Exception ex) { SettingsStatus.Text = "Settings unavailable: " + ex.Message; }
            try
            {
                // Reconcile anything a previous session left interrupted BEFORE
                // showing the recovery grid, so the list reflects the real state.
                var reconciled = await _recovery.RecoverInterruptedAsync();
                await LoadRecoveryAsync();
                if (reconciled.Count > 0)
                    RecoveryStatus.Text = $"{reconciled.Count} interrupted transaction(s) were reconciled on startup. " + RecoveryStatus.Text;
            }
            catch (Exception ex) { RecoveryStatus.Text = "Recovery check unavailable: " + ex.Message; }
            // Spec §10: --screenshot-dir drives in-process capture of the rendered
            // UI for CI artifacts, then exits. No effect in normal use.
            _screenshotDir = ReadScreenshotArg();
            await RefreshAsync(true);
            if (_screenshotDir is not null)
            {
                try { await CaptureScreenshotsAsync(_screenshotDir); }
                catch (Exception ex) { Status.Text = "Screenshot capture failed: " + ex.Message; }
                Application.Current.Shutdown(0);
                return;
            }
            try { await LoadRecentActivityAsync(); }
            catch (Exception ex) { ApprovedStatus.Text = "Activity unavailable: " + ex.Message; }
            if (!_closed) _timer.Start();
        };
        // Adaptive timer (spec §8): every 15 s a light CPU/RAM tick, a full heavy
        // refresh every fourth tick; the timer stops entirely while minimized.
        _timer.Tick += async (_, _) =>
        {
            _tick++;
            await RefreshAsync(_tick % 4 == 0);
        };
        StateChanged += async (_, _) =>
        {
            if (WindowState == WindowState.Minimized) { _timer.Stop(); return; }
            if (_closed) return;
            _tick = 0;
            _timer.Start();
            await RefreshAsync(true);
        };
        Closing += (_, e) => { if (_busy) { e.Cancel = true; Status.Text = "An operation is in progress. Close after its result is displayed."; } };
        Closed += (_, _) => { _closed = true; _timer.Stop(); };
    }

    private async void Memory_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _busy = true; MemorySummary.Text = "Measuring memory..."; MemoryGrid.ItemsSource = null; MemoryFindings.Text = "";
        try
        {
            var r = await Task.Run(() => MemoryIntelligence.Collect());
            ShowMemory(r, "Current snapshot");
        }
        catch (Exception ex) { MemorySummary.Text = "Diagnosis unavailable: " + ex.Message; }
        finally { _busy = false; }
    }
    private void ShowMemory(MemoryReport r, string label)
    {
            string M(long? value) => value.HasValue ? $"{value.Value:N0} MiB" : "Unavailable";
            MemorySummary.Text = label + "\n" + $"Physical total: {M(r.TotalMiB)} | Available: {M(r.AvailableMiB)}\nCommitted: {M(r.CommitMiB)} / {M(r.CommitLimitMiB)}\nSystem cache: {M(r.SystemCacheMiB)} | Kernel paged: {M(r.KernelPagedMiB)} | Kernel nonpaged: {M(r.KernelNonpagedMiB)}";
            MemoryGrid.ItemsSource = r.Apps; MemoryFindings.Text = string.Join("\n\n", r.Findings);
    }
    private void Pressure_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        try
        {
            var path = Path.Combine(DataDir, "memory-pressure.json");
            if (!File.Exists(path)) { MemorySummary.Text = "No high-memory capture yet. Enable active monitoring in Auto Guardian."; return; }
            if (new FileInfo(path).Length > 262144) throw new InvalidDataException("Report exceeds size limit.");
            var capture = JsonSerializer.Deserialize<MemoryPressureCapture>(File.ReadAllText(path))
                ?? throw new InvalidDataException("Report unavailable.");
            ShowMemory(capture.Report, $"Captured {capture.Timestamp.LocalDateTime:g} — historical, not live");
        }
        catch (Exception ex) { MemorySummary.Text = "Capture unavailable: " + ex.Message; }
    }
    private void PressureHistory_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        try
        {
            var h = PressureHistory.Read(Path.Combine(DataDir, "memory-pressure-history.json"));
            if (h is null || h.Captures.Count == 0) { PressureTrendStatus.Text = "No recorded high-memory history yet. Enable active monitoring in Auto Guardian."; return; }
            PressureTrendStatus.Text = $"{h.Captures.Count} recorded high-memory snapshots, latest {h.Captures[^1].Timestamp.LocalDateTime:g}.\n" +
                (h.RepeatedTopGroups.Count == 0 ? "No group appeared among the top five in three or more recorded snapshots." :
                string.Join("\n", h.RepeatedTopGroups.Select(g => $"{g.Name}: top-five in {g.TopGroupAppearances} snapshots; highest observed private allocation {g.LargestPrivateMiB:N0} MiB."))) +
                "\nRepeated rankings are not proof of a memory leak or unnecessary app. Private allocation is not physical residency.";
        }
        catch (Exception ex) { PressureTrendStatus.Text = "History unavailable: " + ex.Message; }
    }

    private void TaskManager_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "Taskmgr.exe")) { UseShellExecute = true }); }
        catch (Exception ex) { MemorySummary.Text = ex.Message; }
    }
    private async void ScanDrive_Click(object sender, RoutedEventArgs e) => await ScanDiskAsync(Path.GetPathRoot(Environment.SystemDirectory) ?? Environment.SystemDirectory);
    private async void ScanUser_Click(object sender, RoutedEventArgs e) => await ScanDiskAsync(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
    private async void ScanPath_Click(object sender, RoutedEventArgs e) => await ScanDiskAsync(DiskRoot.Text);
    private async void ChooseFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Choose a folder to analyze" };
        if (dialog.ShowDialog(this) == true) await ScanDiskAsync(dialog.FolderName);
    }
    private async void DeepScan_Click(object sender, RoutedEventArgs e) => await ScanDiskAsync(DiskRoot.Text, deep: true);
    private async Task ScanDiskAsync(string root, bool deep = false)
    {
        if (_busy || string.IsNullOrWhiteSpace(root)) return;
        _busy = true; DiskRoot.Text = root; DiskSummary.Text = deep ? "Deep scan (three-minute / one-million-entry budget)..." : "Scanning metadata (40-second / 200,000-entry budget)...";
        FolderGrid.ItemsSource = LargeGrid.ItemsSource = ProjectGrid.ItemsSource = CacheGrid.ItemsSource = null;
        using var ct = new CancellationTokenSource(); _diskScan = ct;
        try
        {
            var r = await Task.Run(() => deep ? DiskIntelligence.DeepScan(root, ct.Token) : DiskIntelligence.Scan(root, ct.Token), ct.Token);
            _lastDiskReport = r;
            string G(long b) => $"{b / 1073741824.0:N2} GiB";
            DiskSummary.Text = $"Drive free: {G(r.DriveAvailableBytes)} / {G(r.DriveTotalBytes)} | Observed logical size: {G(r.ObservedLogicalBytes)}\n{r.EntriesVisited:N0} entries visited; {r.SkippedEntries:N0} skipped. " +
                (r.Complete ? "Observed traversal complete." : "Partial scan: scan individual folders for detail.");
            FolderGrid.ItemsSource = r.Folders; LargeGrid.ItemsSource = r.LargeFiles; ProjectGrid.ItemsSource = r.Projects; CacheGrid.ItemsSource = r.ReviewCandidates;
            if (_storageOverviewLoaded) await LoadStorageOverviewAsync();
        }
        catch (OperationCanceledException) { DiskSummary.Text = "Scan cancelled. No changes made."; }
        catch (Exception ex) { DiskSummary.Text = "Scan unavailable: " + ex.Message; }
        finally { _diskScan = null; _busy = false; }
    }
    private void CancelDisk_Click(object sender, RoutedEventArgs e) => _diskScan?.Cancel();
    private void OpenDiskItem(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is not DataGrid { SelectedItem: DiskItem item }) return;
        try
        {
            var folder = item.Kind == "File" ? Path.GetDirectoryName(item.Path) : item.Path;
            if (folder is null || !Directory.Exists(folder)) throw new InvalidOperationException("Folder no longer exists.");
            var info = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")) { UseShellExecute = false };
            info.ArgumentList.Add(folder); Process.Start(info);
        }
        catch (Exception ex) { DiskSummary.Text = ex.Message; }
    }

    // ---- Unified "Scan & optimize" (spec §4): one scan, four clear states ----
    private sealed record ScanFinding(string Severity, string Area, string Evidence, string NextStep, string? ActionLabel, string? ActionTag);

    private async void SmartReview_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _busy = true;
        ReviewFindings.ItemsSource = null;
        ScanProgress.Visibility = Visibility.Visible;
        try
        {
            ScanPhase.Text = "Scanning (1/3)…";
            Status.Text = "Scan & optimize: measuring metrics, storage, temp and startup…";
            var reviewTask = Task.Run(() => SmartReview.CollectAsync(_platform));
            var memoryTask = Task.Run(() => MemoryIntelligence.Collect());
            var recoveryTask = Task.Run(() => _recovery.GetRollbacksAsync());
            var deferredTask = Task.Run(() => new DeferredCleanup().Status());
            var policyTask = Task.Run(() => new AutomaticTempPolicy().Status());
            var review = await reviewTask;

            ScanPhase.Text = "Analyzing (2/3)…";
            Status.Text = "Scan & optimize: recommendations, memory pressure, pending recovery…";
            var hub = new MonitoringHub(_platform, NullLogger<MonitoringHub>.Instance);
            var snapshot = await Task.Run(() => hub.CollectAsync());
            var engine = new DecisionEngine(DecisionEngine.DefaultRules(), NullLogger<DecisionEngine>.Instance);
            var results = await Task.Run(() => engine.AnalyzeAsync(snapshot, AdvisoryProtection()));
            var memory = await memoryTask;
            ShowMemory(memory, $"Scan snapshot at {DateTime.Now:t}");
            var rollbacks = await recoveryTask;
            var deferred = await deferredTask;
            var policy = await policyTask;

            ScanPhase.Text = "Compiling (3/3)…";
            var findings = review.Findings.Select(f => Classify(f, review)).ToList();
            var ordered = findings
                .OrderByDescending(f => SeverityRank(f.Severity))
                .ThenBy(f => f.Area, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var view = new ListCollectionView(ordered);
            view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(ScanFinding.Severity)));
            ReviewFindings.ItemsSource = view;

            var verified = await ReadCleanupVerifiedTotalsAsync();
            Recommendations.ItemsSource = results;
            var highs = findings.Count(f => f.Severity == "High");
            var mediums = findings.Count(f => f.Severity == "Medium");
            ReviewSummary.Text =
                $"Scanning: complete at {review.Timestamp.LocalDateTime:t} — {findings.Count} finding(s) ({highs} high, {mediums} medium). No system changes made.\n" +
                $"Recommendations: {results.Count} advisory (expand below for evidence and measurable outcomes).\n" +
                $"Approved actions: deferred cleanup = {deferred.State}; low-space temp policy = {policy.State}.\n" +
                $"Verified results: {verified.Runs} cleanup run(s) readback-confirmed ({FormatBytes(verified.Bytes)}); " +
                $"{rollbacks.Count} recovery record(s) on file; memory report has {memory.Findings.Count} finding(s) (read-only).";
            ApprovedStatus.Text =
                $"Deferred cleanup: {deferred.State} — {deferred.Detail}\nTemp policy: {policy.State} — {policy.Detail}\n" +
                $"Readback-confirmed cleanup total: {FormatBytes(verified.Bytes)} across {verified.Runs} run(s) this session's history.";
            await LoadRecentActivityAsync();
            if (_storageOverviewLoaded) await LoadStorageOverviewAsync();
            Status.Text = $"Scan & optimize complete at {DateTime.Now:t}. Findings above are evidence, not actions — nothing ran.";
        }
        catch (Exception ex) { ReviewSummary.Text = "Scan failed: " + ex.Message; Status.Text = "Scan failed: " + ex.Message; }
        finally { ScanProgress.Visibility = Visibility.Collapsed; ScanPhase.Text = DateTime.Now.ToString("t"); _busy = false; }
    }

    /// <summary>Severity derived from the measured value itself — never a fixed label.</summary>
    private static ScanFinding Classify(ReviewFinding f, SmartReviewResult r)
    {
        var (severity, label, tag) = f.Area switch
        {
            "Storage" => (r.SystemDriveFreeGiB < 5 ? "High" : "Medium", "Open storage overview", "overview"),
            "Memory" => (r.RamPercent >= 92 ? "High" : "Medium", "Diagnose memory", "memory"),
            "Processor" => (r.CpuPercent >= 90 ? "High" : "Medium", "View processes", "processes"),
            "Temporary files" => (r.TempLogicalBytes >= 1073741824L ? "Medium" : "Low", "Preview cleanup", "cleanup"),
            "Recovery" => ("Medium", "Open recovery records", "recovery"),
            "Startup" => ("Low", "Review startup", "startup"),
            "Power plan" => ("Low", "Check Auto Guardian", "guardian"),
            _ => ("Info", null, null)
        };
        return new ScanFinding(severity, f.Area, f.Evidence, f.NextStep, label, tag);
    }

    private static int SeverityRank(string severity) => severity switch
    {
        "High" => 3, "Medium" => 2, "Low" => 1, _ => 0
    };

    /// <summary>Direct action buttons on findings: navigate or start a read-only review only.</summary>
    private void FindingAction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag }) return;
        switch (tag)
        {
            case "overview": ShowPanel("storage"); StorageTabs.SelectedIndex = 0; break;
            case "drive": ShowPanel("storage"); StorageTabs.SelectedIndex = 1; ScanDrive_Click(this, new RoutedEventArgs()); break;
            case "cleanup": ShowPanel("storage"); StorageTabs.SelectedIndex = 3; Preview_Click(this, new RoutedEventArgs()); break;
            case "startup": ShowPanel("storage"); StorageTabs.SelectedIndex = 5; StartupScan_Click(this, new RoutedEventArgs()); break;
            case "memory": ShowPanel("performance"); Memory_Click(this, new RoutedEventArgs()); break;
            case "processes": ShowPanel("performance"); break;
            case "recovery": ShowPanel("settings"); RecoveryRefresh_Click(this, new RoutedEventArgs()); break;
            case "guardian": ShowPanel("guardian"); break;
            case "setup-guardian": ShowPanel("guardian"); GuardianSetup_Click(this, new RoutedEventArgs()); break;
        }
    }

    // ---- Sidebar navigation (single-panel routing, lazy loads) --------------
    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (_syncingNav || !IsLoaded || sender is not RadioButton { Tag: string key }) return;
        ShowPanel(key);
    }

    private void ShowPanel(string key)
    {
        PanelDashboard.Visibility = key == "dashboard" ? Visibility.Visible : Visibility.Collapsed;
        PanelPerformance.Visibility = key == "performance" ? Visibility.Visible : Visibility.Collapsed;
        PanelStorage.Visibility = key == "storage" ? Visibility.Visible : Visibility.Collapsed;
        PanelGuardian.Visibility = key == "guardian" ? Visibility.Visible : Visibility.Collapsed;
        PanelSettings.Visibility = key == "settings" ? Visibility.Visible : Visibility.Collapsed;
        _syncingNav = true;
        try
        {
            NavDashboard.IsChecked = key == "dashboard";
            NavPerformance.IsChecked = key == "performance";
            NavStorage.IsChecked = key == "storage";
            NavGuardian.IsChecked = key == "guardian";
            NavSettings.IsChecked = key == "settings";
        }
        finally { _syncingNav = false; }
        if (key == "storage" && !_storageOverviewLoaded)
        {
            _storageOverviewLoaded = true;
            _ = SafeRefreshAsync(LoadStorageOverviewAsync, msg => OverviewActivity.Text = msg);
        }
        if (key == "guardian" && !_guardianStatusLoaded)
        {
            _guardianStatusLoaded = true;
            _ = SafeRefreshAsync(RefreshGuardianStatusesAsync, msg => GuardianAgentStatus.Text = msg);
        }
    }

    private static async Task SafeRefreshAsync(Func<Task> action, Action<string> onError)
    {
        try { await action(); }
        catch (Exception ex) { onError(ex.Message); }
    }

    /// <summary>First open of Auto Guardian: pull scheduled/policy/power/history status once.</summary>
    private async Task RefreshGuardianStatusesAsync()
    {
        History_Click(this, new RoutedEventArgs());
        AutoTempStatus_Click(this, new RoutedEventArgs());
        PowerStatus_Click(this, new RoutedEventArgs());
        await RunAuditCommandAsync("audit-status");
    }

    // ---- Settings & Auto Guardian state --------------------------------
    private async Task LoadSettingsUiAsync()
    {
        _settings = await _store.GetSettingsAsync();
        RefreshGuardianState();
        ProfileCombo.ItemsSource = ProfileDefinition.All;
        ProfileCombo.SelectedItem = ProfileDefinition.For(_settings.ActiveProfile);
        RefreshProtectedApps();
        TempRetentionBox.Text = _settings.TempRetentionDays.ToString();
        TelemetryCheck.IsChecked = _settings.TelemetryEnabled;
        _theme = string.Equals(_settings.Theme, "Dark", StringComparison.OrdinalIgnoreCase) ? "Dark" : "Light";
        ApplyTheme();
        SettingsStatus.Text = "Settings loaded.";
    }

    private void RefreshProtectedApps()
    {
        ProtectedAppsList.ItemsSource = null;
        ProtectedAppsList.ItemsSource = _settings.Protection.AppNames.OrderBy(a => a, StringComparer.OrdinalIgnoreCase).ToList();
    }

    // ---- Duplicate detection (content-verified) ------------------------
    private async void DupScan_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var root = DupRoot.Text?.Trim();
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
        { DupStatus.Text = "Choose an existing folder to scan."; return; }
        _busy = true;
        _dupScan = new CancellationTokenSource();
        DupList.ItemsSource = null;
        DupStatus.Text = "Scanning for duplicates (full SHA-256 verification)...";
        try
        {
            var result = await DuplicateFinder.FindAsync(root, _dupScan.Token);
            DupList.ItemsSource = result.Groups
                .Select(g => $"{FormatBytes(g.FileSize)} \u00d7 {g.Paths.Count}  \u2014  {string.Join("  |  ", g.Paths)}")
                .ToList();
            var reclaimable = result.Groups.Sum(g => g.FileSize * (g.Paths.Count - 1));
            _lastDupReclaimable = reclaimable;
            DupStatus.Text = result.Groups.Count == 0
                ? $"No verified duplicates in {result.FilesScanned} eligible local file(s) scanned.{(result.Truncated ? " Scan excluded the root or reached a scan bound." : "")}"
                : $"{result.Groups.Count} verified group(s), about {FormatBytes(reclaimable)} in extra copies \u2014 {result.FilesScanned} file(s) scanned{(result.Truncated ? "; stopped at the scan bound (partial results above are still verified)" : "")}.";
            if (_storageOverviewLoaded) await LoadStorageOverviewAsync();
        }
        catch (OperationCanceledException) { DupStatus.Text = "Scan cancelled."; }
        catch (Exception ex) { DupStatus.Text = "Scan failed: " + ex.Message; }
        finally { _dupScan?.Dispose(); _dupScan = null; _busy = false; }
    }

    private void DupCancel_Click(object sender, RoutedEventArgs e) => _dupScan?.Cancel();

    private void DupList_Open(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (DupList.SelectedItem is not string line) return;
        // Lines are formatted as "<size> x <count>  -  path | path | ...".
        var match = System.Text.RegularExpressions.Regex.Match(line, "[A-Za-z]:\\\\[^|]+");
        if (!match.Success) return;
        var path = match.Value.Trim();
        try
        {
            if (File.Exists(path))
                Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + path + "\"") { UseShellExecute = true });
            else if (Directory.Exists(path))
                Process.Start(new ProcessStartInfo("explorer.exe", path) { UseShellExecute = true });
        }
        catch { /* explorer unavailable - ignore */ }
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = { "B", "KiB", "MiB", "GiB", "TiB" };
        double v = bytes; var u = 0;
        while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
        return $"{v:0.##} {units[u]}";
    }

    // ---- Uninstall leftovers (advisory) --------------------------------
    private async void Leftovers_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _busy = true; LeftoversStatus.Text = "Scanning Program Files...";
        try
        {
            var apps = await Task.Run(() => _platform.CollectInstalledAppsAsync());
            var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            var roots = new[] { pf, pf86 }.Where(r => !string.IsNullOrEmpty(r)).Distinct().ToArray();
            var hits = await Task.Run(() => UninstallLeftoverScan.Find(apps, roots));
            LeftoverList.ItemsSource = hits.ToList();
            LeftoversStatus.Text = hits.Count == 0
                ? "No unclaimed program folders found."
                : $"{hits.Count} unclaimed folder(s). Review manually — these are hints, not proof of disuse.";
        }
        catch (Exception ex) { LeftoversStatus.Text = "Check failed: " + ex.Message; }
        finally { _busy = false; }
    }

    private async void SelfTest_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _busy = true; Status.Text = "Running system self-test...";
        try
        {
            var hub = new MonitoringHub(_platform, NullLogger<MonitoringHub>.Instance);
            var engine = new DecisionEngine(DecisionEngine.DefaultRules(), NullLogger<DecisionEngine>.Instance);
            var report = await SelfTest.RunAsync(hub, _store, engine, _journal);
            Directory.CreateDirectory(DataDir);
            var path = Path.Combine(DataDir, "selftest-report.json");
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
            var body = string.Join("\n", report.Checks.Select(c => $"[{c.Status.ToUpperInvariant()}] {c.Name}: {c.Detail}"));
            MessageBox.Show(
                body + $"\n\nOwn process: CPU {report.OwnCpuPercent}% \u2022 RAM {report.OwnWorkingSetMB} MB \u2022 {report.LogicalProcessors} logical processors" +
                (report.AllPassed ? "\n\nSELFTEST PASS" : "\n\nSELFTEST FAIL") + $"\n\nReport: {path}",
                "System self-test",
                MessageBoxButton.OK,
                report.AllPassed ? MessageBoxImage.Information : MessageBoxImage.Warning);
            Status.Text = report.AllPassed
                ? "Self-test passed. Report saved to " + path
                : "Self-test reported failures. See the report for details.";
        }
        catch (Exception ex) { Status.Text = "Self-test failed: " + ex.Message; }
        finally { _busy = false; }
    }

    private void ApplyTheme()
    {
        var dict = new ResourceDictionary { Source = new Uri($"Themes/{_theme}.xaml", UriKind.Relative) };
        var merged = Application.Current.Resources.MergedDictionaries;
        if (merged.Count > 0) merged[0] = dict; else merged.Add(dict);
        if (ThemeToggle is not null)
            ThemeToggle.Content = _theme == "Dark" ? "Light mode" : "Dark mode";
    }

    private async void ThemeToggle_Click(object sender, RoutedEventArgs e)
    {
        _theme = _theme == "Dark" ? "Light" : "Dark";
        ApplyTheme();
        try
        {
            _settings.Theme = _theme;
            await _store.SaveSettingsAsync(_settings);
            Status.Text = $"Theme set to {_theme}.";
        }
        catch (Exception ex) { Status.Text = "Theme applied, but saving failed: " + ex.Message; }
    }

    private async void SettingsLoad_Click(object sender, RoutedEventArgs e)
    {
        try { await LoadSettingsUiAsync(); }
        catch (Exception ex) { SettingsStatus.Text = "Reload failed: " + ex.Message; }
    }

    private void RefreshGuardianState()
    {
        try
        {
            var enabled = ScheduledAudit.IsMonitoringEnabled();
            GuardianEnabled.IsChecked = enabled;
            GuardianStatus.Text = enabled
                ? "Auto Guardian: ON — scheduled monitoring enabled."
                : "Auto Guardian: OFF — enable it in the Auto Guardian tab.";
            GuardianAgentStatus.Text = enabled
                ? "Owned Windows task verified. Monitoring runs when signed in on AC; no resident agent."
                : "No enabled owned monitoring task.";
        }
        catch (Exception ex)
        {
            GuardianStatus.Text = "Auto Guardian: UNKNOWN — scheduled task could not be verified.";
            GuardianAgentStatus.Text = ex.Message;
        }
    }

    private async void GuardianSave_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var enable = GuardianEnabled.IsChecked == true;
        if (!enable && MessageBox.Show(this,
            "Disable scheduled monitoring and revoke pending cleanup and temporary-file authorizations?",
            "Disable Auto Guardian", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            RefreshGuardianState();
            return;
        }
        _busy = true;
        try
        {
            if (enable)
            {
                if (!ScheduledAudit.IsMonitoringEnabled()) ScheduledAudit.Enable();
            }
            else ScheduledAudit.Disable();
            await RunAuditCommandAsync("audit-status");
            Status.Text = "Auto Guardian task state verified.";
        }
        catch (Exception ex) { Status.Text = "Auto Guardian change not confirmed: " + ex.Message; }
        finally { RefreshGuardianState(); _busy = false; }
    }

    private void ProtectedAdd_Click(object sender, RoutedEventArgs e)
    {
        var name = ProtectedAppInput.Text?.Trim();
        if (string.IsNullOrEmpty(name)) return;
        _settings.Protection.AppNames.Add(name);
        ProtectedAppInput.Text = string.Empty;
        RefreshProtectedApps();
        SettingsStatus.Text = "Application added. Select Save settings to persist.";
    }

    private void ProtectedRemove_Click(object sender, RoutedEventArgs e)
    {
        if (ProtectedAppsList.SelectedItem is not string name) return;
        _settings.Protection.AppNames.Remove(name);
        RefreshProtectedApps();
        SettingsStatus.Text = "Application removed. Select Save settings to persist.";
    }

    private async void SettingsSave_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (ProfileCombo.SelectedItem is ProfileDefinition def)
            {
                _settings.ActiveProfile = def.Profile;
                await _profiles.SetProfileAsync(def.Profile);
            }
            if (int.TryParse(TempRetentionBox.Text?.Trim(), out var days) && days is >= 1 and <= 365)
                _settings.TempRetentionDays = days;
            else
            { SettingsStatus.Text = "Temp retention must be between 1 and 365 days."; return; }
            _settings.TelemetryEnabled = TelemetryCheck.IsChecked == true;
            _settings.Protection = _settings.Protection with
            {
                AppNames = new HashSet<string>(_settings.Protection.AppNames, StringComparer.OrdinalIgnoreCase)
            };
            await _store.SaveSettingsAsync(_settings);
            SettingsStatus.Text = "Settings saved.";
            Status.Text = "Settings saved.";
        }
        catch (Exception ex) { SettingsStatus.Text = "Save failed: " + ex.Message; }
    }

    /// <summary>
    /// Latest UserAssist run of any executable under the app's install folder.
    /// Pure evidence: an unknown result is shown as —, never estimated.
    /// </summary>
    private string FormatLastUsed(AppInventoryItem a)
    {
        var loc = a.InstallLocation?.Trim().TrimEnd('\\');
        if (string.IsNullOrEmpty(loc) || loc.Length < 5) return "—";
        var prefix = loc + "\\";
        var found = false;
        var best = DateTimeOffset.MinValue;
        foreach (var kv in _lastUsed)
        {
            if (!kv.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            if (!found || kv.Value > best) { best = kv.Value; found = true; }
        }
        return found ? best.ToLocalTime().ToString("d") : "—";
    }

    // ---- Emergency stop (spec §5): halt all automatic maintenance at once ----
    private async void EmergencyStop_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _busy = true;
        Status.Text = "Emergency stop: halting all automatic maintenance...";
        var stopped = new List<string>();
        var issues = new List<string>();
        try
        {
            try
            {
                _settings.BackgroundAgentEnabled = false;
                await _store.SaveSettingsAsync(_settings);
                GuardianEnabled.IsChecked = false;
                GuardianAgentStatus.Text = "Background agent is off (emergency stop).";
                GuardianStatus.Text = "Auto Guardian: OFF — enable it in the Auto Guardian tab.";
                stopped.Add("background agent");
            }
            catch (Exception ex) { issues.Add("background agent: " + ex.Message); }

            try
            {
                // Also cancels pending deferred cleanup and revokes the temp policy.
                ScheduledAudit.Disable();
                AuditStatus.Text = "Scheduled audit disabled and removed by emergency stop.";
                stopped.Add("scheduled audit");
                stopped.Add("pending cleanup authorizations");
                stopped.Add("low-space temp policy");
            }
            catch (Exception ex) { issues.Add("scheduled audit: " + ex.Message); }

            try
            {
                var status = new AutomaticTempPolicy().Disable();
                AutoTempStatus.Text = status.State + ": " + status.Detail;
            }
            catch (Exception ex) { issues.Add("temp policy: " + ex.Message); }

            RefreshGuardianState();
            var msg = (issues.Count == 0 ? "Emergency stop applied. Stopped: " : "Emergency stop incomplete. Confirmed steps: ") + string.Join(", ", stopped) + "." +
                (issues.Count > 0 ? " Not confirmed: " + string.Join("; ", issues) + "." : string.Empty);
            Status.Text = msg;
            MessageBox.Show(msg + "\n\nManual operations and recovery records are unaffected. Re-enable individual items in the Auto Guardian tab when ready.",
                "Emergency stop", MessageBoxButton.OK, issues.Count == 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        finally { _busy = false; }
    }

    private void History_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        try
        {
            var report = AuditHistory.Read(Path.Combine(DataDir, "scheduled-audit.json"));
            if (report is null) { HistorySummary.Text = "No report yet. Enable optional audits in Auto Guardian."; HistoryGrid.ItemsSource = null; return; }
            string P(double? v, string unit) => v.HasValue ? $"{v.Value:0.0}{unit}" : "Unavailable";
            HistoryGrid.ItemsSource = (report.History ?? Array.Empty<LocalAuditSample>()).OrderByDescending(s => s.Timestamp).Take(48)
                .Select(s => new { LocalTime = s.Timestamp.LocalDateTime.ToString("g"), Cpu = P(s.CpuPercent, "%"), Ram = P(s.RamPercent, "%"), Free = P(s.DiskFreeGiB, " GiB") }).ToArray();
            HistorySummary.Text = $"Last audit: {report.Timestamp.LocalDateTime:g}\n" + string.Join("\n", report.Recommendations ?? Array.Empty<string>());
        }
        catch (Exception ex) { HistorySummary.Text = "History unavailable: " + ex.Message; HistoryGrid.ItemsSource = null; }
    }

    private async void Apps_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _busy = true; AppsStatus.Text = "Reading installed entries...";
        try
        {
            _apps = await Task.Run(() => _platform.CollectInstalledAppsAsync());
            _lastUsed = await Task.Run(UserAssist.ReadLastUsed);
            ShowApps();
        }
        catch (Exception ex) { AppsStatus.Text = "Inventory unavailable: " + ex.Message; }
        finally { _busy = false; }
    }

    private void AppFilter_Changed(object sender, TextChangedEventArgs e)
    {
        if (AppsGrid is not null && AppsStatus is not null) ShowApps();
    }

    private void ShowApps()
    {
        var filter = AppFilter.Text.Trim();
        var rows = _apps.Where(a => a.DisplayName.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
            (a.Publisher?.Contains(filter, StringComparison.OrdinalIgnoreCase) ?? false)).OrderBy(a => a.DisplayName).Take(1000)
            .Select(a => new { Name = a.DisplayName, Publisher = a.Publisher ?? "Unknown", Version = a.Version ?? "Unknown",
                Size = a.SizeBytes is >= 0 ? $"{a.SizeBytes.Value / 1048576.0:N1} MiB" : "Unknown",
                LastUsed = FormatLastUsed(a) }).ToArray();
        AppsGrid.ItemsSource = rows;
        AppsStatus.Text = $"{rows.Length} displayed of {_apps.Count} observed entries. Last used comes from Windows UserAssist (executed files under the install folder); — means unknown. Inventory may be incomplete; no removal recommendation is inferred.";
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync(true);

    private async Task RefreshAsync(bool full)
    {
        if (_closed || _refreshing || _busy || WindowState == WindowState.Minimized) return;
        _refreshing = true;
        try
        {
            // Light ticks use only the cheap native sampler; heavy ticks take the
            // full sensor path (GPU PDH counters, thermal, disks, processes).
            var heavy = full || _tick % 4 == 0;
            var metrics = heavy
                ? await Task.Run(() => _platform.CollectMetricsAsync())
                : await Task.Run(() => NativeMetrics.CollectAsync());
            double? Value(MetricKind kind) => metrics.FirstOrDefault(m => m.Kind == kind && m.HasValue)?.Value;
            string Percent(double? value) => value.HasValue ? $"{value:0.0}%" : "Unavailable";
            var cpu = Value(MetricKind.CpuUsagePercent); var ram = Value(MetricKind.RamUsedPercent);
            Cpu.Text = Percent(cpu); Ram.Text = Percent(ram);
            CpuBar.Value = Math.Clamp(cpu ?? 0, 0, 100); RamBar.Value = Math.Clamp(ram ?? 0, 0, 100);
            RamBar.SetResourceReference(Control.ForegroundProperty, ram is >= 92 ? "DangerBrush" : ram is >= 85 ? "WarningBrush" : "Accent");
            CpuBar.SetResourceReference(Control.ForegroundProperty, cpu is >= 90 ? "DangerBrush" : cpu is >= 80 ? "WarningBrush" : "Accent");

            var ramAvail = Value(MetricKind.RamAvailableMB);
            RamAvail.Text = ramAvail is { } mb ? $"{mb / 1024.0:N1} GiB available" : "Available memory: unavailable";

            if (heavy)
            {
                var gpuU = Value(MetricKind.GpuUsagePercent);
                var gpuMem = Value(MetricKind.GpuMemoryMB);
                var gpuTot = Value(MetricKind.GpuMemoryTotalMB);
                if (gpuU is null && gpuMem is null && _lastExplicitGpu is not null)
                    ShowGpuSnapshot(_lastExplicitGpu);
                else
                {
                    GpuMetric.Text = gpuU is null && gpuMem is null
                        ? "Unavailable (no sensor)"
                        : $"{(gpuU.HasValue ? gpuU.Value.ToString("0.#") + "%" : "—")} • {(gpuMem.HasValue ? gpuMem.Value.ToString("N0") : "—")} / {(gpuTot.HasValue ? gpuTot.Value.ToString("N0") : "—")} MiB";
                    GpuDetail.Text = gpuU is null && gpuMem is null ? "Select Inspect GPU for an on-demand driver reading." : $"Local sensor sample at {DateTime.Now:t}";
                }
            }

            // Spec §5: present memory evidence automatically when RAM is high —
            // read-only, once per episode, never a leak claim.
            if (ram is >= 85 && !_memoryAutoShown)
            {
                try
                {
                    var report = await Task.Run(() => MemoryIntelligence.Collect());
                    ShowMemory(report, $"Auto-captured at RAM {ram:0.0}% — evidence only, nothing was changed");
                    _memoryAutoShown = true;
                    DashAlerts.Text = $"RAM at {ram:0.0}% — process evidence is shown in Performance → Why is RAM full?. High memory use is not proof of a leak or an unnecessary app.";
                    DashAlerts.Visibility = Visibility.Visible;
                }
                catch { /* evidence is optional; never block the refresh */ }
            }
            else if (ram is < 80 && _memoryAutoShown)
            {
                _memoryAutoShown = false;
                DashAlerts.Visibility = Visibility.Collapsed;
                DashAlerts.Text = "";
            }

            if (full)
            {
                var battery = await Task.Run(() => _platform.CollectBatteryAsync());
                Battery.Text = battery.Percent is int p ? $"{p}% • {(battery.OnBattery ? "Battery" : "AC")}" : battery.Confidence.ToString();
                var drives = await Task.Run(() => _platform.CollectDisksAsync());
                var root = Path.GetPathRoot(Environment.SystemDirectory)?.TrimEnd('\\');
                var drive = drives.FirstOrDefault(d => string.Equals(d.DeviceId, root, StringComparison.OrdinalIgnoreCase));
                Disk.Text = drive is null ? "Unavailable" : $"{drive.FreeBytes / 1073741824.0:N1} GiB";
                var processes = await Task.Run(() => _platform.CollectProcessesAsync());
                Processes.ItemsSource = processes.OrderByDescending(p => p.CpuPercent ?? -1).ThenByDescending(p => p.WorkingSetMB).Take(20).Select(p => $"{p.Name}   •   CPU {Percent(p.CpuPercent)}   •   {p.WorkingSetMB:N0} MiB").ToArray();
                Status.Text = $"Scan complete at {DateTime.Now:t}. Unknown readings are not treated as zero.";
            }
            ScanPhase.Text = DateTime.Now.ToString("t");
        }
        catch (Exception ex) { Status.Text = "Scan unavailable: " + ex.Message; }
        finally { _refreshing = false; }
    }

    private async void Gpu_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _busy = true; GpuStatus.Text = "Checking NVIDIA driver...";
        try
        {
            var result = await NvidiaGpuInspector.InspectAsync();
            if (result.Gpus.Count > 0) { _lastExplicitGpu = result; ShowGpuSnapshot(result); }
            string Format(double? value, string unit) => value.HasValue ? $"{value.Value:0.#}{unit}" : "Unavailable";
            GpuStatus.Text = result.Message + "\n" + string.Join("\n", result.Gpus.Select(g =>
                $"{g.Name} • GPU {Format(g.UtilizationPercent, "%")} • VRAM {Format(g.UsedMiB, " MiB")} / {Format(g.TotalMiB, " MiB")} • {Format(g.TemperatureC, " °C")} • Driver {g.Driver}"));
        }
        catch (Exception ex) { GpuStatus.Text = "GPU unavailable: " + ex.Message; }
        finally { _busy = false; }
    }

    private void ShowGpuSnapshot(NvidiaGpuReport report)
    {
        var gpu = report.Gpus.FirstOrDefault();
        if (gpu is null) return;
        string N(double? v) => v.HasValue ? v.Value.ToString("N0") : "—";
        GpuMetric.Text = $"{N(gpu.UtilizationPercent)}% • {N(gpu.UsedMiB)} / {N(gpu.TotalMiB)} MiB";
        GpuDetail.Text = $"Driver snapshot at {report.Timestamp.LocalDateTime:t} (not live)";
    }

    private static ProtectionList AdvisoryProtection() => new()
    {
        ProcessNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "ffmpeg", "python", "pythonw", "code", "devenv", "dotnet", "msbuild", "chrome", "msedge",
            "terminal64", "metatrader", "resolve", "blender", "Adobe Premiere Pro", "NVIDIA", "nvcontainer", "System", "Idle"
        },
        AppNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "NVIDIA", "NVIDIA App", "HP Support Assistant", "HP System Event Utility", "Python", "Git", "FFmpeg",
            "Adobe Premiere Pro", "DaVinci Resolve", "MetaTrader 5", "Microsoft Visual Studio", "Microsoft Edge",
            "Google Chrome", "Docker Desktop"
        }
    };

    private async void Analyze_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _busy = true; Status.Text = "Analyzing...";
        try
        {
            var hub = new SystemGuardian.Core.Monitoring.MonitoringHub(_platform, NullLogger<SystemGuardian.Core.Monitoring.MonitoringHub>.Instance);
            var snapshot = await Task.Run(() => hub.CollectAsync());
            var engine = new DecisionEngine(DecisionEngine.DefaultRules(), NullLogger<DecisionEngine>.Instance);
            var results = await engine.AnalyzeAsync(snapshot, AdvisoryProtection());
            Recommendations.ItemsSource = results;
            Status.Text = $"{results.Count} advisory recommendations. Review evidence before making any change.";
        }
        catch (Exception ex) { Status.Text = "Analysis failed: " + ex.Message; }
        finally { _busy = false; }
    }

    private async void Preview_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _busy = true; _preview = null; Files.ItemsSource = null; CleanupStatus.Text = "Checking files...";
        try
        {
            _preview = await Task.Run(() => _cleaner.Preview());
            Files.ItemsSource = _preview.Items;
            CleanupStatus.Text = $"{_preview.Items.Count} eligible files; {_preview.Items.Sum(f => f.SizeBytes) / 1048576.0:N2} MiB logical size. Select individually. Preview expires in five minutes." + (_preview.Limited ? " Scan bounded; more files may exist." : "");
        }
        catch (Exception ex) { CleanupStatus.Text = ex.Message; }
        finally { _busy = false; }
    }

    private async void QueueCleanup_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _preview is null) return;
        var preview = _preview;
        var selected = Files.SelectedItems.OfType<TempCleanupCandidate>().ToArray();
        if (selected.Length is < 1 or > 20) { DeferredStatus.Text = "Select 1–20 files from the current preview."; return; }
        _busy = true;
        try
        {
            if (MessageBox.Show(this, $"Approve permanent deletion of these {selected.Length} exact selected files during a future idle audit within 24 hours?\nNo additional files will be deleted. Enable scheduled audits under Auto Guardian. You may cancel before execution. Deletion cannot be undone.",
                "Confirm one-time deferred cleanup", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            var result = await Task.Run(() => new DeferredCleanup(_cleaner).Queue(preview, selected, true));
            _preview = null; Files.ItemsSource = null;
            DeferredStatus.Text = result.State + ": " + result.Detail;
        }
        catch (Exception ex) { DeferredStatus.Text = ex.Message; }
        finally { _busy = false; }
    }

    private void DeferredStatus_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        try { var result = new DeferredCleanup().Status(); DeferredStatus.Text = result.State + ": " + result.Detail; }
        catch (Exception ex) { DeferredStatus.Text = "Status unavailable: " + ex.Message; }
    }

    private void CancelCleanup_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        try { var result = new DeferredCleanup().Cancel(); DeferredStatus.Text = result.Detail; }
        catch (Exception ex) { DeferredStatus.Text = "Cancellation not confirmed: " + ex.Message; }
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _preview is null) return;
        var preview = _preview;
        var selected = Files.SelectedItems.OfType<TempCleanupCandidate>().ToArray();
        if (selected.Length == 0) { CleanupStatus.Text = "Select files first."; return; }
        _busy = true;
        try
        {
            if (MessageBox.Show(this, $"Permanently delete {selected.Length} selected temporary files? This cannot be undone.", "Confirm cleanup", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            var id = Guid.NewGuid().ToString("N");
            await WriteRecordAsync(id + "-approval.json", new { utc = DateTimeOffset.UtcNow, files = selected.Select(f => new { f.Name, f.SizeBytes, f.LastWriteUtc }) });
            var before = MaintenanceEvidence.SampleTempVolume();
            var result = await Task.Run(() => _cleaner.DeleteSelected(preview, selected, true));
            var evidence = MaintenanceEvidence.Compare(before, MaintenanceEvidence.SampleTempVolume(), result);
            _preview = null; Files.ItemsSource = null;
            CleanupStatus.Text = $"Verified deleted: {result.Deleted}; skipped: {result.Skipped}; unverified: {result.Unverified}. " + MaintenanceEvidence.Describe(evidence);
            try { await WriteRecordAsync(id + "-result.json", new { result, evidence }); } catch (Exception ex) { CleanupStatus.Text += " Log failed: " + ex.Message; }
            try
            {
                await LoadRecentActivityAsync();
                if (_storageOverviewLoaded) await LoadStorageOverviewAsync();
            }
            catch { /* history refresh is best-effort after a successful cleanup */ }
        }
        catch (Exception ex) { CleanupStatus.Text = "Cleanup stopped: " + ex.Message; }
        finally { _busy = false; }
    }

    private static async Task WriteRecordAsync(string name, object value)
    {
        var dir = Path.Combine(DataDir, "cleanup-history"); Directory.CreateDirectory(dir);
        await using var stream = new FileStream(Path.Combine(dir, name), FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await JsonSerializer.SerializeAsync(stream, value); await stream.FlushAsync();
    }

    // ---- Storage overview (spec §6): one page, three evidence distinctions ----
    private async Task LoadStorageOverviewAsync()
    {
        var root = Path.GetPathRoot(Environment.SystemDirectory) ?? Environment.SystemDirectory;
        var drive = new DriveInfo(root);
        string G(long b) => $"{b / 1073741824.0:N2} GiB";
        OverviewTotals.Text =
            $"Local disk totals: {G(drive.TotalSize)} total • {G(drive.AvailableFreeSpace)} available ({100.0 * drive.AvailableFreeSpace / drive.TotalSize:0.0}% free) — Windows-reported, not reclaimable space.";

        var temp = await Task.Run(() => _cleaner.Preview());
        var tempLogical = temp.Items.Sum(f => f.SizeBytes);
        var cacheGiB = _lastDiskReport?.ReviewCandidates.Sum(c => c.LogicalBytes) ?? 0;
        var cachePartial = _lastDiskReport?.ReviewCandidates.Any(c => !c.Complete) ?? false;
        var verified = await ReadCleanupVerifiedTotalsAsync();
        OverviewReclaim.Text =
            $"Potentially reclaimable — review each category yourself, nothing runs automatically:\n" +
            $"  • Estimated (content-verified): {(_lastDupReclaimable > 0 ? FormatBytes(_lastDupReclaimable) : "not yet measured — run a duplicate scan")} in extra copies.\n" +
            $"  • Logical (temp preview): {temp.Items.Count} eligible top-level file(s), {tempLogical / 1048576.0:N2} MiB — candidates, not certified safe-to-delete.\n" +
            $"  • Folder-name hints (unverified): {(_lastDiskReport is null ? "not yet measured — run a drive scan" : $"{G(cacheGiB)} across {_lastDiskReport.ReviewCandidates.Count} candidate(s){(cachePartial ? " (partial coverage)" : "")}")}.\n" +
            $"  • Actually reclaimed (readback-confirmed): {FormatBytes(verified.Bytes)} across {verified.Runs} completed cleanup run(s).";
        OverviewActivity.Text =
            _lastDiskReport is null && _lastDupReclaimable == 0 && temp.Items.Count == 0
                ? "No scan or cleanup in this session yet — figures above will appear as you measure."
                : $"This session: drive scan {( _lastDiskReport is null ? "not run" : $"{_lastDiskReport.EntriesVisited:N0} entries" )}, duplicate scan {(_lastDupReclaimable > 0 ? "complete (content-verified)" : "not run")}, temp preview {temp.Items.Count} candidate(s).";
    }

    private sealed record VerifiedTotals(long Runs, long Bytes);

    /// <summary>Actually-reclaimed evidence: reads bounded result records only (≤64 KiB each).</summary>
    private async Task<VerifiedTotals> ReadCleanupVerifiedTotalsAsync()
    {
        var dir = Path.Combine(DataDir, "cleanup-history");
        if (!Directory.Exists(dir)) return new VerifiedTotals(0, 0);
        long runs = 0, bytes = 0;
        foreach (var file in Directory.EnumerateFiles(dir, "*-result.json").OrderByDescending(File.GetLastWriteTimeUtc).Take(20))
        {
            try
            {
                var info = new FileInfo(file);
                if (info.Length > 65536) continue;
                using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(file));
                if (!doc.RootElement.TryGetProperty("result", out var result)) continue;
                runs++;
                if (result.TryGetProperty("DeletedLogicalBytes", out var b) && b.TryGetInt64(out var deleted)) bytes += deleted;
            }
            catch { /* skip malformed records */ }
        }
        return new VerifiedTotals(runs, bytes);
    }

    /// <summary>Dashboard "recent verified maintenance": completed cleanups with readback evidence.</summary>
    private async Task LoadRecentActivityAsync()
    {
        var dir = Path.Combine(DataDir, "cleanup-history");
        var items = new List<string>();
        if (Directory.Exists(dir))
        {
            foreach (var file in Directory.EnumerateFiles(dir, "*-result.json").OrderByDescending(File.GetLastWriteTimeUtc).Take(10))
            {
                try
                {
                    var info = new FileInfo(file);
                    if (info.Length > 65536) continue;
                    using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(file));
                    var root = doc.RootElement;
                    var when = root.TryGetProperty("utc", out var utc) && utc.TryGetDateTimeOffset(out var at)
                        ? at.LocalDateTime.ToString("g") : info.LastWriteTime.ToString("g");
                    var evidence = root.TryGetProperty("evidence", out var ev) && ev.TryGetProperty("VerifiedLogicalBytes", out var vb) && vb.TryGetInt64(out var verifiedBytes)
                        ? FormatBytes(verifiedBytes) : "unverified";
                    var deleted = root.TryGetProperty("result", out var res) && res.TryGetProperty("Deleted", out var d) && d.TryGetInt32(out var count)
                        ? count : 0;
                    items.Add($"{when} — {deleted} file(s) deleted, {evidence} readback-confirmed");
                }
                catch { /* skip malformed records */ }
            }
        }
        RecentActivity.ItemsSource = items.Count == 0
            ? new[] { "No verified maintenance yet — run a review first." }
            : items;
        var verified = await ReadCleanupVerifiedTotalsAsync();
        ApprovedStatus.Text =
            $"Deferred cleanup: {(string.IsNullOrWhiteSpace(DeferredStatus.Text) ? "no approval pending" : DeferredStatus.Text)}\n" +
            $"Readback-confirmed cleanup total: {FormatBytes(verified.Bytes)} across {verified.Runs} run(s).";
    }

    private async void Audit_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || sender is not Button { Tag: string command } || command is not ("enable-audit" or "enable-active-monitor" or "disable-audit" or "audit-status")) return;
        _busy = true;
        try { await RunAuditCommandAsync(command); }
        catch (Exception ex) { AuditStatus.Text = "Audit command not confirmed: " + ex.Message; }
        finally { RefreshGuardianState(); _busy = false; }
    }

    /// <summary>Shared audit control path (CLI subprocess) used by buttons and setup.</summary>
    private async Task RunAuditCommandAsync(string command)
    {
        var exe = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "cli", "guardian.exe"));
        var info = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        info.ArgumentList.Add(command);
        using var p = Process.Start(info) ?? throw new InvalidOperationException("Could not start audit control.");
        var output = p.StandardOutput.ReadToEndAsync(); var error = p.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await p.WaitForExitAsync(timeout.Token);
        var stdout = (await output).Trim();
        var stderr = (await error).Trim();
        if (p.ExitCode != 0)
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(stderr) ? stdout : stderr);
        AuditStatus.Text = stdout;
        RefreshGuardianState();
    }

    // ---- Simple initial setup for Auto Guardian (spec §7, one confirmed step) ----
    private async void GuardianSetup_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (MessageBox.Show(this,
            "Turn on safe scheduled monitoring now?\n\n• Active monitoring (approximately every 15 minutes, signed in and on AC)\n• No resident agent or automatic application changes.\n\nExisting separately authorized cleanup policies remain in effect. Emergency stop revokes those authorizations and removes monitoring.",
            "Set up safe monitoring", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        _busy = true;
        try
        {
            ScheduledAudit.Enable(activeMonitoring: true);
            await RunAuditCommandAsync("audit-status");
            Status.Text = "Active monitoring verified. Existing cleanup policies are unchanged.";
        }
        catch (Exception ex) { Status.Text = "Setup not confirmed: " + ex.Message; }
        finally { RefreshGuardianState(); _busy = false; }
    }

    private async void AutoTempEnable_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (MessageBox.Show(this, "Authorize limited permanent automatic deletion for 14 days? Only eligible top-level local NTFS Temp .tmp/.temp files created and last written over 60 days ago, up to 10 files and 128 MiB per day, when system space is low and the scheduled worker verifies suitable conditions. Old files can still be valuable; review your Temp folder first. No projects or apps are targeted. Deletion cannot be undone. Enable an audit separately. Choose No to keep manual-only cleanup.", "Authorize temporary-file policy", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        _busy = true;
        try { var status = await Task.Run(() => new AutomaticTempPolicy().Enable(true)); AutoTempStatus.Text = status.State + ": " + status.Detail; }
        catch (Exception ex) { AutoTempStatus.Text = "Authorization not confirmed: " + ex.Message; }
        finally { _busy = false; }
    }

    private void AutoTempDisable_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        try { var status = new AutomaticTempPolicy().Disable(); AutoTempStatus.Text = status.State + ": " + status.Detail; }
        catch (Exception ex) { AutoTempStatus.Text = "Revocation not confirmed: " + ex.Message; }
    }

    private void AutoTempStatus_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        try { var status = new AutomaticTempPolicy().Status(); AutoTempStatus.Text = status.State + ": " + status.Detail; }
        catch (Exception ex) { AutoTempStatus.Text = "Policy unavailable: " + ex.Message; }
    }

    private void PowerStatus_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        try
        {
            var s = _power.Status();
            PowerStatus.Text = $"Active: {s.Name}" + (s.Previous.HasValue ? $" • Saved previous plan: {s.Previous}" : " • No pending change.");
        }
        catch (Exception ex) { PowerStatus.Text = ex.Message; }
    }

    private async void PowerApply_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || sender is not Button { Tag: string tag }) return;
        _busy = true;
        try
        {
            if (tag is not ("balanced" or "high")) return;
            var before = _power.Status();
            if (before.Previous.HasValue)
            {
                PowerStatus.Text = "Resolve the previous power change before applying another.";
                return;
            }
            var records = await _recovery.GetRollbacksAsync();
            var latestPower = records.Where(r => r.OperationKey == "SetPowerPlan").OrderByDescending(r => r.CreatedAt).FirstOrDefault();
            if (latestPower is { State: TransactionState.Applied or TransactionState.Verified })
            {
                PowerStatus.Text = "Undo the previous power change first.";
                return;
            }
            if (tag == "high")
            {
                var battery = await _platform.CollectBatteryAsync();
                if (battery.Confidence != MetricConfidence.Measured || battery.OnBattery)
                    throw new InvalidOperationException("High performance requires verified AC power on this laptop.");
            }
            if (MessageBox.Show(this, $"Switch from {before.Name} to {tag}? Windows power behavior will change. Save your work first; do not switch during critical rendering or trading. Previous plan will be retained.", "Confirm power change", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            if (tag == "high")
            {
                var battery = await _platform.CollectBatteryAsync();
                if (battery.Confidence != MetricConfidence.Measured || battery.OnBattery)
                    throw new InvalidOperationException("AC power is no longer verified. No change made.");
            }
            var plan = new OperationPlan
            {
                OperationKey = "SetPowerPlan",
                DisplayName = $"Switch power plan to {tag}",
                Risk = RiskLevel.Low,
                RequiredPrivilege = PrivilegeRequirement.StandardUser,
                Reversibility = Reversibility.Automatic,
                Parameters = new Dictionary<string, string> { ["plan"] = tag == "high" ? "high performance" : "balanced" }
            };
            var result = await _recovery.ExecuteJournaledAsync(plan, approvalId: null, confirmedByUser: true);
            PowerStatus.Text = result.Message ?? (result.Success ? "Power plan applied." : "Power plan change failed.");
        }
        catch (Exception ex) { PowerStatus.Text = ex.Message; }
        finally { _busy = false; }
    }

    private async void PowerRestore_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _busy = true;
        try
        {
            if (MessageBox.Show(this, "Restore the previously saved power plan?", "Confirm restore", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            var records = await _recovery.GetRollbacksAsync();
            var latestPower = records.Where(r => r.OperationKey == "SetPowerPlan").OrderByDescending(r => r.CreatedAt).FirstOrDefault();
            if (latestPower is not null)
            {
                var result = await _recovery.UndoAsync(latestPower);
                PowerStatus.Text = result.Message ?? (result.Success ? "Power plan restored." : "Power plan restore failed.");
                return;
            }
            PowerStatus.Text = _power.Restore(true);
        }
        catch (Exception ex) { PowerStatus.Text = ex.Message; }
        finally { _busy = false; }
    }

    private void StartupScan_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        try
        {
            StartupEntries.ItemsSource = _startup.List();
            StartupStatus.Text = "Observed current-user Run entries only. No changes made.";
        }
        catch (Exception ex) { StartupStatus.Text = ex.Message; }
    }

    private async void StartupDisable_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || StartupEntries.SelectedItem is not StartupEntry entry) return;
        if (!entry.Eligible || entry.Saved) { StartupStatus.Text = "This entry is review-only or has a pending recovery record."; return; }
        _busy = true;
        try
        {
            if (MessageBox.Show(this, $"Remove only this startup registration?\n{entry.Name}\n{entry.Command}\nThe app stays installed. Its original registration will be saved locally.", "Confirm startup change", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            var plan = new OperationPlan
            {
                OperationKey = "DisableStartupItem",
                DisplayName = $"Disable startup {entry.Name}",
                Risk = RiskLevel.Low,
                RequiredPrivilege = PrivilegeRequirement.StandardUser,
                Reversibility = Reversibility.Automatic,
                Parameters = new Dictionary<string, string> { ["names"] = entry.Name }
            };
            var result = await _recovery.ExecuteJournaledAsync(plan, approvalId: null, confirmedByUser: true);
            StartupStatus.Text = result.Message ?? (result.Success ? "Startup registration removed." : "Startup change failed.");
            StartupEntries.ItemsSource = _startup.List();
        }
        catch (Exception ex) { StartupStatus.Text = ex.Message; }
        finally { _busy = false; }
    }

    private async void StartupRestore_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || StartupEntries.SelectedItem is not StartupEntry entry) return;
        _busy = true;
        try
        {
            var records = await _recovery.GetRollbacksAsync();
            var record = records
                .Where(r => r.OperationKey == "DisableStartupItem"
                    && r.RestoreParameters.GetValueOrDefault("names", "")
                        .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Contains(entry.Name, StringComparer.OrdinalIgnoreCase))
                .OrderByDescending(r => r.CreatedAt)
                .FirstOrDefault();
            if (record is not null)
            {
                if (MessageBox.Show(this, $"Undo the recorded startup change for {entry.Name}?", "Confirm restore", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                var result = await _recovery.UndoAsync(record);
                StartupStatus.Text = result.Message ?? (result.Success ? "Startup registration restored." : "Startup restore failed.");
            }
            else if (entry.Saved)
            {
                if (MessageBox.Show(this, $"Restore the saved startup registration for {entry.Name}?", "Confirm restore", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                StartupStatus.Text = _startup.Restore(entry.Name, true);
            }
            else
            {
                StartupStatus.Text = "No recovery record exists for this entry.";
            }
            StartupEntries.ItemsSource = _startup.List();
        }
        catch (Exception ex) { StartupStatus.Text = ex.Message; }
        finally { _busy = false; }
    }

    private async void RecoveryRefresh_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _busy = true;
        try { await LoadRecoveryAsync(); }
        catch (Exception ex) { RecoveryStatus.Text = "Recovery records unavailable: " + ex.Message; }
        finally { _busy = false; }
    }

    private async void RecoveryUndo_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (RecoveryGrid.SelectedItem is not RollbackRecord record) { RecoveryStatus.Text = "Select a record first."; return; }
        _busy = true;
        try
        {
            if (MessageBox.Show(this, $"Undo {record.OperationKey} ({record.ShortId})?\nRecorded state: {record.State}", "Confirm undo", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            var result = await _recovery.UndoAsync(record);
            RecoveryStatus.Text = result.Message ?? (result.Success ? "Undo complete." : "Undo failed.");
            await LoadRecoveryAsync();
        }
        catch (Exception ex) { RecoveryStatus.Text = ex.Message; }
        finally { _busy = false; }
    }

    private async Task LoadRecoveryAsync()
    {
        var records = await _recovery.GetRollbacksAsync();
        RecoveryGrid.ItemsSource = records.OrderByDescending(r => r.CreatedAt).ToList();
        RecoveryStatus.Text = records.Count == 0
            ? "No recovery records yet."
            : $"{records.Count} record(s). Select one and undo only if you recognize the change.";
    }

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string uri }) return;
        try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); }
        catch (Exception ex) { Status.Text = ex.Message; }
    }

    private void Reports_Click(object sender, RoutedEventArgs e)
    {
        try { Directory.CreateDirectory(DataDir); Process.Start(new ProcessStartInfo(DataDir) { UseShellExecute = true }); }
        catch (Exception ex) { Status.Text = ex.Message; }
    }

    // ---- One-click diagnostic / acceptance report (spec §10, no Terminal) ----
    private async void DiagnosticReport_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _busy = true; Status.Text = "Writing diagnostic report...";
        try
        {
            var version = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "unknown";
            var lines = new List<string>
            {
                "# System Guardian diagnostic report",
                "",
                $"- Generated: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss z}",
                $"- App version: {version}",
                $"- Machine: {Environment.MachineName}, Windows {Environment.OSVersion.Version.Build}, {Environment.ProcessorCount} logical processors",
                $"- Profile: {_settings.ActiveProfile} • Theme: {_theme} • Retention: {_settings.TempRetentionDays} d • Telemetry: {_settings.TelemetryEnabled} • Legacy agent preference (not a running service): {_settings.BackgroundAgentEnabled}",
                "",
                "## Status at capture",
                $"- Dashboard: {GuardianStatus.Text}",
                $"- Last refresh: {ScanPhase.Text} • Scan summary: {ReviewSummary.Text.Replace("\n", " / ")}",
                $"- Audit: {AuditStatus.Text}",
                $"- Temp policy: {AutoTempStatus.Text}",
                $"- Power: {PowerStatus.Text}",
                $"- Recovery: {RecoveryStatus.Text}",
                $"- Cleanup: {CleanupStatus.Text}",
                $"- Duplicates: {DupStatus.Text}",
                $"- Startup: {StartupStatus.Text}",
                "",
                "## Measured self-test (own process + subsystem checks)",
            };
            var hub = new MonitoringHub(_platform, NullLogger<MonitoringHub>.Instance);
            var engine = new DecisionEngine(DecisionEngine.DefaultRules(), NullLogger<DecisionEngine>.Instance);
            var report = await SelfTest.RunAsync(hub, _store, engine, _journal);
            lines.Add($"- Result: {(report.AllPassed ? "PASS" : "FAIL")} • own CPU {report.OwnCpuPercent}% • own RAM {report.OwnWorkingSetMB} MB • {report.LogicalProcessors} logical processors");
            lines.AddRange(report.Checks.Select(c => $"- [{c.Status.ToUpperInvariant()}] {c.Name}: {c.Detail}"));
            lines.Add("");
            lines.Add("All numbers above are measured locally; unknown readings are reported as unavailable, never as zero.");

            Directory.CreateDirectory(DataDir);
            var path = Path.Combine(DataDir, $"diagnostic-report-{DateTime.Now:yyyyMMdd-HHmmss}.md");
            await File.WriteAllTextAsync(path, string.Join("\n", lines));
            Status.Text = "Diagnostic report saved: " + path;
            MessageBox.Show("Diagnostic report written:\n\n" + path + "\n\nShare this file when reporting an issue. It contains only local measurements and status strings.",
                "Diagnostic report", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) { Status.Text = "Diagnostic report failed: " + ex.Message; }
        finally { _busy = false; }
    }

    // ---- CI screenshot capture (spec §10): renders each section off-screen ----
    private static string? ReadScreenshotArg()
    {
        var args = Environment.GetCommandLineArgs();
        for (var i = 0; i < args.Length - 1; i++)
            if (string.Equals(args[i], "--screenshot-dir", StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        return null;
    }

    private async Task CaptureScreenshotsAsync(string dir)
    {
        Directory.CreateDirectory(dir);
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        await Task.Delay(300);
        string[] sections = { "dashboard", "performance", "storage", "guardian", "settings" };
        foreach (var section in sections)
        {
            ShowPanel(section);
            UpdateLayout();
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            await Task.Delay(150);
            RenderShot(Path.Combine(dir, section + ".png"));
        }
        // Second dashboard pass in dark theme for the theme-parity artifact.
        _theme = "Dark";
        ApplyTheme();
        ShowPanel("dashboard");
        UpdateLayout();
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        await Task.Delay(250);
        RenderShot(Path.Combine(dir, "dashboard-dark.png"));
    }

    private void RenderShot(string path)
    {
        var width = Math.Max(1, (int)ActualWidth);
        var height = Math.Max(1, (int)ActualHeight);
        var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(this);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write);
        encoder.Save(stream);
    }
}
