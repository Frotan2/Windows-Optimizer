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

    [ObservableProperty] private int _cpuPercent;
    [ObservableProperty] private int _ramPercent;
    [ObservableProperty] private int _diskFreePercent;
    [ObservableProperty] private string _battery = "Unsupported";
    [ObservableProperty] private DateTimeOffset _lastScan = DateTimeOffset.MinValue;
    [ObservableProperty] private string _statusMessage = "Ready.";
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
        var snap = await _hub.CollectAsync();
        CpuPercent = (int)(snap.Numeric(MetricKind.CpuUsagePercent) ?? 0);
        RamPercent = (int)(snap.Numeric(MetricKind.RamUsedPercent) ?? 0);
        var disk = snap.Disks.FirstOrDefault();
        DiskFreePercent = disk is not null && disk.TotalBytes > 0 ? (int)(100 * disk.FreeBytes / disk.TotalBytes) : 0;
        Battery = snap.Battery.Confidence == MetricConfidence.Unsupported ? "Not a mobile device" : $"{snap.Battery.Percent ?? 0}%";
        LastScan = snap.Timestamp;
        ActiveProfile = _profiles.ActiveDefinition.Name;
        StatusMessage = "Scan complete.";
    }
}
