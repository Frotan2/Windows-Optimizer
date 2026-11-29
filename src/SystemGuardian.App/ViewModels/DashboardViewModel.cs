using SystemGuardian.Core.Abstractions;
using SystemGuardian.Core.Models;
using SystemGuardian.Core.Monitoring;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace SystemGuardian.App.ViewModels;

public partial class DashboardViewModel : ObservableObject
{
    private readonly MonitoringHub _hub;
    private readonly IProfileManager _profiles;

    [ObservableProperty] private string _cpuPercent = "Not measured";
    [ObservableProperty] private string _ramPercent = "Not measured";
    [ObservableProperty] private string _diskFreePercent = "Not measured";
    [ObservableProperty] private string _battery = "Not measured";
    [ObservableProperty] private DateTimeOffset _lastScan = DateTimeOffset.MinValue;
    [ObservableProperty] private string _statusMessage = "Ready.";
    [ObservableProperty] private string _inventorySummary = "Scan to inspect startup entries and memory usage.";
    [ObservableProperty] private string _activeProfile = "Smart Adaptive";

    public DashboardViewModel(MonitoringHub hub, IProfileManager profiles)
    {
        _hub = hub;
        _profiles = profiles;
        _ = RefreshCommand.ExecuteAsync(null);
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        StatusMessage = "Scanning…";
        try
        {
            var snap = await Task.Run(() => _hub.CollectAsync());
            CpuPercent = FormatPercent(snap.Numeric(MetricKind.CpuUsagePercent));
            RamPercent = FormatPercent(snap.Numeric(MetricKind.RamUsedPercent));
            var systemDrive = Path.GetPathRoot(Environment.SystemDirectory)?.TrimEnd('\\');
            var disk = snap.Disks.FirstOrDefault(d => string.Equals(d.DeviceId, systemDrive, StringComparison.OrdinalIgnoreCase));
            DiskFreePercent = disk is not null && disk.TotalBytes > 0
                ? FormatPercent(100.0 * disk.FreeBytes / disk.TotalBytes) : "Unavailable";
            Battery = snap.Battery.Confidence is MetricConfidence.Measured or MetricConfidence.Estimated && snap.Battery.Percent.HasValue
                ? FormatPercent(snap.Battery.Percent.Value) : snap.Battery.Confidence.ToString();
            var top = snap.Processes.OrderByDescending(p => p.WorkingSetMB).Take(8)
                .Select(p => $"• {p.Name}: {p.WorkingSetMB:N0} MiB");
            var startup = snap.StartupItems.Take(12).Select(p => $"• {p.Name}");
            InventorySummary = $"Installed app entries: {snap.InstalledApps.Count} (may be incomplete)\n" +
                $"Registry startup entries: {snap.StartupItems.Count} (impact not measured)\n" +
                string.Join("\n", startup) + "\n\nLargest observed process working sets:\n" +
                string.Join("\n", top) + "\nHigh memory use alone does not mean an app is unnecessary.";
            LastScan = snap.Timestamp;
            ActiveProfile = _profiles.ActiveDefinition.Name;
            StatusMessage = "Scan finished. Unavailable readings are not treated as zero.";
        }
        catch (Exception ex) { StatusMessage = "Scan failed: " + ex.Message; }
    }
    private static string FormatPercent(double? value) => value.HasValue && double.IsFinite(value.Value) ? $"{value.Value:0}%" : "Unavailable";
}
