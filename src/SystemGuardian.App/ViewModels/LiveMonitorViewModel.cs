using SystemGuardian.Core.Abstractions;
using SystemGuardian.Core.Models;
using SystemGuardian.Core.Monitoring;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;

namespace SystemGuardian.App.ViewModels;

/// <summary>Live performance monitor. Samples at a calm cadence to stay lightweight.</summary>
public partial class LiveMonitorViewModel : ObservableObject
{
    private readonly IPlatformAdapter _platform;
    private bool _sampling;
    private DispatcherQueueTimer? _timer;

    [ObservableProperty] private double _cpu;
    [ObservableProperty] private double _ram;
    [ObservableProperty] private string _cpuText = "Not measured";
    [ObservableProperty] private string _ramText = "Not measured";
    [ObservableProperty] private string _thermal = "Unavailable";

    public LiveMonitorViewModel(IPlatformAdapter platform) => _platform = platform;

    public void Start(DispatcherQueue dispatcher)
    {
        Stop();
        _timer = dispatcher.CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(15);
        _timer.Tick += async (_, _) => await SampleAsync();
        _ = SampleAsync();
        _timer.Start();
    }

    public void Stop() => _timer?.Stop();

    private async Task SampleAsync()
    {
        if (_sampling) return;
        _sampling = true;
        try
        {
            var metrics = await Task.Run(() => _platform.CollectMetricsAsync());
            var cpu = metrics.FirstOrDefault(m => m.Kind == MetricKind.CpuUsagePercent && m.HasValue)?.Value;
            var ram = metrics.FirstOrDefault(m => m.Kind == MetricKind.RamUsedPercent && m.HasValue)?.Value;
            Cpu = cpu.HasValue ? Math.Clamp(cpu.Value, 0, 100) : 0;
            Ram = ram.HasValue ? Math.Clamp(ram.Value, 0, 100) : 0;
            CpuText = cpu.HasValue ? $"{cpu.Value:0}%" : "Unavailable";
            RamText = ram.HasValue ? $"{ram.Value:0}%" : "Unavailable";
            var thermal = metrics.FirstOrDefault(m => m.Kind == MetricKind.ThermalThrottling && m.HasValue)?.Value;
            Thermal = thermal is null ? "Unavailable" : thermal == 1 ? "Throttling" : "Not throttling";
        }
        catch { Cpu = Ram = 0; CpuText = RamText = Thermal = "Unavailable"; }
        finally { _sampling = false; }
    }
}
