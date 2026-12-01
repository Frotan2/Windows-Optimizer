namespace SystemGuardian.Core.Models;

/// <summary>
/// An immutable aggregate of everything the monitors observed at one moment.
/// Confidence is preserved per-metric so the decision engine can weight evidence.
/// </summary>
public sealed record SystemSnapshot(
    DateTimeOffset Timestamp,
    IReadOnlyList<MetricSample> Metrics,
    IReadOnlyList<AppInventoryItem> InstalledApps,
    IReadOnlyList<StartupItem> StartupItems,
    IReadOnlyList<ServiceInfo> Services,
    IReadOnlyList<ScheduledTaskInfo> ScheduledTasks,
    IReadOnlyList<ProcessInfo> Processes,
    IReadOnlyList<DiskInfo> Disks,
    BatteryInfo Battery,
    SecurityStatus Security,
    UpdateStatus Updates,
    ReliabilityInfo Reliability,
    IReadOnlyList<DriverInfo> Drivers,
    IReadOnlyList<ProjectInfo> Projects)
{
    /// <summary>Convenience accessor for a single metric kind (first match).</summary>
    public MetricSample? GetMetric(MetricKind kind) => Metrics.FirstOrDefault(m => m.Kind == kind);

    /// <summary>Typed helper: returns the value or null when not usable.</summary>
    public double? Numeric(MetricKind kind)
    {
        var m = GetMetric(kind);
        return m is { HasValue: true } ? m.Value : null;
    }
}
