using SystemGuardian.Core.Platform.Windows;
using System.Text.Json;
using SystemGuardian.App.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;

namespace SystemGuardian.App.Views;

public sealed partial class DashboardPage : Page
{
    public DashboardViewModel ViewModel { get; }

    public DashboardPage()
    {
        InitializeComponent();
        ViewModel = App.Services.GetRequiredService<DashboardViewModel>();
        DataContext = ViewModel;
        Loaded += (_, _) => BindCards();
        ViewModel.PropertyChanged += (_, _) => BindCards();
    }

    public System.Collections.Generic.List<StatCard> Cards { get; private set; } = new();

    private readonly SafeTempCleaner _cleaner = new();
    private TempCleanupPreview? _cleanupPreview;
    private bool _cleanupBusy;
    private bool _auditCommandRunning;

    private async void PreviewCleanup(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (_cleanupBusy) return;
        _cleanupBusy = true;
        _cleanupPreview = null;
        CleanupFiles.ItemsSource = null;
        CleanupStatus.Text = "Checking eligible files...";
        try
        {
            _cleanupPreview = await Task.Run(() => _cleaner.Preview());
            CleanupFiles.ItemsSource = _cleanupPreview.Items;
            var bytes = _cleanupPreview.Items.Sum(x => x.SizeBytes);
            CleanupStatus.Text = $"{_cleanupPreview.Items.Count} eligible files, {bytes / 1048576.0:N2} MiB logical size. " +
                (_cleanupPreview.Limited ? "Scan was bounded; more files may exist. " : "") +
                "Select only files you are willing to permanently delete. Preview expires after 5 minutes.";
        }
        catch (Exception ex) { CleanupStatus.Text = "Cleanup preview unavailable: " + ex.Message; }
        finally { _cleanupBusy = false; }
    }

    private async void DeleteCleanup(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (_cleanupBusy || _cleanupPreview is null) return;
        var preview = _cleanupPreview;
        var selection = CleanupFiles.SelectedItems.OfType<TempCleanupCandidate>().ToArray();
        if (selection.Length == 0) { CleanupStatus.Text = "Select at least one file first."; return; }
        _cleanupBusy = true;
        try
        {
            var bytes = selection.Sum(x => x.SizeBytes);
            var confirmation = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = "Permanently delete selected temporary files?",
                Content = $"You selected {selection.Length} files ({bytes / 1048576.0:N2} MiB logical size). " +
                    "This cannot be undone. Changed, linked or active files will be skipped. No personal folders or system settings will be modified.",
                PrimaryButtonText = "Delete selected",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close
            };
            if (await confirmation.ShowAsync() != ContentDialogResult.Primary) return;
            var operationId = Guid.NewGuid().ToString("N");
            // Record explicit approval before performing any deletion. A logging error
            // aborts the operation; no claimed rollback for irreversible cleanup.
            await WriteCleanupRecordAsync(operationId + "-approval.json", new
            {
                utc = DateTimeOffset.UtcNow, selected = selection.Select(x => new { x.Name, x.SizeBytes, x.LastWriteUtc }).ToArray()
            });
            var result = await Task.Run(() => _cleaner.DeleteSelected(preview, selection, confirmed: true));
            _cleanupPreview = null;
            CleanupFiles.ItemsSource = null;
            CleanupStatus.Text = $"Verified deleted: {result.Deleted}; skipped: {result.Skipped}; unverified: {result.Unverified}. " +
                $"Logical bytes removed: {result.DeletedLogicalBytes:N0}. Actual free-space gain may differ.";
            try { await WriteCleanupRecordAsync(operationId + "-result.json", result); }
            catch (Exception ex) { CleanupStatus.Text += " Result report could not be written: " + ex.Message; }
        }
        catch (Exception ex) { CleanupStatus.Text = "Cleanup stopped: " + ex.Message + " Review status before retrying."; }
        finally { _cleanupBusy = false; }
    }

    private static async Task WriteCleanupRecordAsync(string name, object record)
    {
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SystemGuardian", "cleanup-history");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, name);
        await using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await JsonSerializer.SerializeAsync(stream, record);
        await stream.FlushAsync();
    }


    private async void RunAuditCommand(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (_auditCommandRunning || sender is not Button { Tag: string command }) return;
        if (command is not ("enable-audit" or "disable-audit" or "audit-status")) return;
        _auditCommandRunning = true;
        try
        {
            var executable = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "cli", "guardian.exe"));
            if (!File.Exists(executable)) throw new InvalidOperationException("Install the preview package to use scheduled audits.");
            var info = new System.Diagnostics.ProcessStartInfo(executable)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            info.ArgumentList.Add(command);
            using var child = System.Diagnostics.Process.Start(info) ?? throw new InvalidOperationException("Could not start audit control.");
            var stdout = child.StandardOutput.ReadToEndAsync();
            var stderr = child.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            try { await child.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) { throw new InvalidOperationException("Audit control timed out. Check status before retrying."); }
            var output = (await stdout).Trim();
            var error = (await stderr).Trim();
            AuditStatus.Text = child.ExitCode == 0 ? output : "Audit control failed: " + error;
        }
        catch (Exception ex) { AuditStatus.Text = ex.Message; }
        finally { _auditCommandRunning = false; }
    }

    private async void OpenWindowsSettings(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string uri }) return;
        try
        {
            if (!await Windows.System.Launcher.LaunchUriAsync(new Uri(uri)))
                ViewModel.StatusMessage = "Windows could not open this settings page.";
        }
        catch (Exception ex) { ViewModel.StatusMessage = "Could not open settings: " + ex.Message; }
    }

    private void BindCards()
    {
        Cards = new()
        {
            new("CPU usage", ViewModel.CpuPercent),
            new("RAM usage", ViewModel.RamPercent),
            new("Disk free", ViewModel.DiskFreePercent),
            new("Battery", ViewModel.Battery),
            new("Preferred profile", ViewModel.ActiveProfile),
            new("Last scan", ViewModel.LastScan == DateTimeOffset.MinValue ? "—" : ViewModel.LastScan.ToString("t"))
        };
        Bindings.Update();
    }
}

public sealed class StatCard
{
    public StatCard(string label, string value) { Label = label; Value = value; }
    public string Label { get; }
    public string Value { get; }
}
