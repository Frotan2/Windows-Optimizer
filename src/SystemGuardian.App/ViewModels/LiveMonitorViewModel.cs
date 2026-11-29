using SystemGuardian.Core.Abstractions;
using SystemGuardian.Core.Models;
using SystemGuardian.Core.Monitoring;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;

namespace SystemGuardian.App.ViewModels;

/// <summary>Live performance monitor. Samples at a calm cadence to stay lightweight.</summary>
public partial class LiveMonitorViewModel : ObservableObject
{
    private readonly MonitoringHub _hub;
    private DispatcherQueueTimer? _timer;

    [ObservableProperty] private double _cpu;
    [ObservableProperty] private double _ram;
    [ObservableProperty] private string _cpuText = "0%";
    [ObservableProperty] private string _ramText = "0%";
    [ObservableProperty] private string _thermal = "Nominal";

    public LiveMonitorViewModel(MonitoringHub hub) => _hub = hub;

    public void Start(DispatcherQueue dispatcher)
    {
        _timer = dispatcher.CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(2);
        _timer.Tick += async (_, _) => await SampleAsync();
        _ = SampleAsync();
        _timer.Start();
    }

    public void Stop() => _timer?.Stop();

    private async Task SampleAsync()
    {
        var snap = await _hub.CollectAsync();
        Cpu = snap.Numeric(MetricKind.CpuUsagePercent) ?? 0;
        Ram = snap.Numeric(MetricKind.RamUsedPercent) ?? 0;
        CpuText = $"{Cpu:0}%";
        RamText = $"{Ram:0}%";
        Thermal = snap.Numeric(MetricKind.ThermalThrottling) is 1 ? "Throttling" : "Nominal";
    }
}
