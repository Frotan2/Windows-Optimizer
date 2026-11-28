using SystemGuardian.Core.Models;

namespace SystemGuardian.Core.Abstractions;

/// <summary>
/// Windows-specific data collection and safe operations. Implemented in
/// <c>SystemGuardian.Platform.Windows</c>; the core depends only on this contract.
/// </summary>
public interface IPlatformAdapter
{
    bool IsAvailable { get; }

    Task<IReadOnlyList<MetricSample>> CollectMetricsAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AppInventoryItem>> CollectInstalledAppsAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<StartupItem>> CollectStartupItemsAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ServiceInfo>> CollectServicesAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ScheduledTaskInfo>> CollectScheduledTasksAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ProcessInfo>> CollectProcessesAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DiskInfo>> CollectDisksAsync(CancellationToken cancellationToken = default);
    Task<BatteryInfo> CollectBatteryAsync(CancellationToken cancellationToken = default);
    Task<SecurityStatus> CollectSecurityAsync(CancellationToken cancellationToken = default);
    Task<UpdateStatus> CollectUpdatesAsync(CancellationToken cancellationToken = default);
    Task<ReliabilityInfo> CollectReliabilityAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DriverInfo>> CollectDriversAsync(CancellationToken cancellationToken = default);

    /// <summary>Create a system restore point (no-op/unsupported returns null).</summary>
    Task<string?> CreateRestorePointAsync(string description, CancellationToken cancellationToken = default);

    /// <summary>Estimate storage used by a temp location (safe listing only).</summary>
    Task<long> EstimateTempBytesAsync(TimeSpan olderThan, CancellationToken cancellationToken = default);
}
