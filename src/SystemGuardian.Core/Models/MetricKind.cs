namespace SystemGuardian.Core.Models;

/// <summary>Identifies a class of system metric.</summary>
public enum MetricKind
{
    CpuUsagePercent,
    CpuFrequencyMHz,
    CpuTemperatureCelsius,
    GpuUsagePercent,
    GpuMemoryMB,
    GpuTemperatureCelsius,
    RamUsedPercent,
    RamUsedMB,
    RamAvailableMB,
    DiskFreePercent,
    DiskFreeGB,
    DiskLatencyMs,
    DiskSmartHealth,
    BatteryPercent,
    BatteryHealthPercent,
    BatteryChargeCycles,
    NetworkThroughputMbps,
    ProcessCount,
    StartupItemCount,
    ThermalThrottling,
    Unknown,
    GpuMemoryTotalMB
}
