using SystemGuardian.Core.Models;

namespace SystemGuardian.Core.Tests;

/// <summary>Helpers to build realistic snapshots for unit tests.</summary>
internal static class TestData
{
    public static SystemSnapshot Snapshot(
        IReadOnlyList<MetricSample>? metrics = null,
        IReadOnlyList<AppInventoryItem>? apps = null,
        IReadOnlyList<StartupItem>? startup = null,
        IReadOnlyList<ServiceInfo>? services = null,
        IReadOnlyList<ScheduledTaskInfo>? tasks = null,
        IReadOnlyList<ProcessInfo>? processes = null,
        IReadOnlyList<DiskInfo>? disks = null,
        BatteryInfo? battery = null,
        SecurityStatus? security = null,
        UpdateStatus? updates = null,
        ReliabilityInfo? reliability = null,
        IReadOnlyList<DriverInfo>? drivers = null,
        IReadOnlyList<ProjectInfo>? projects = null) =>
        new(
            DateTimeOffset.UtcNow,
            metrics ?? Array.Empty<MetricSample>(),
            apps ?? Array.Empty<AppInventoryItem>(),
            startup ?? Array.Empty<StartupItem>(),
            services ?? Array.Empty<ServiceInfo>(),
            tasks ?? Array.Empty<ScheduledTaskInfo>(),
            processes ?? Array.Empty<ProcessInfo>(),
            disks ?? Array.Empty<DiskInfo>(),
            battery ?? new BatteryInfo(MetricConfidence.Unsupported, null, null, null, null, false),
            security ?? new SecurityStatus(true, true, DateTimeOffset.UtcNow, true, true, false, false),
            updates ?? new UpdateStatus(true, DateTimeOffset.UtcNow, 0, null),
            reliability ?? new ReliabilityInfo(8.0, 0, Array.Empty<string>()),
            drivers ?? Array.Empty<DriverInfo>(),
            projects ?? Array.Empty<ProjectInfo>());

    public static MetricSample Measured(MetricKind kind, double value, string? unit = null) =>
        new(kind, value, unit, MetricConfidence.Measured, DateTimeOffset.UtcNow, "test");
}
