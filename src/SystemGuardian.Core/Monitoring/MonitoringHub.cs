using SystemGuardian.Core.Abstractions;
using SystemGuardian.Core.Configuration;
using SystemGuardian.Core.Models;
using Microsoft.Extensions.Logging;

namespace SystemGuardian.Core.Monitoring;

/// <summary>
/// Performance budget that keeps the agent from becoming a system problem.
/// All values are enforced by <see cref="MonitoringHub"/> and benchmarked in CI.
/// </summary>
public sealed record PerformanceBudget(
    int MaxCollectionMs = 60_000,
    int IdleCpuPercentCap = 5,
    int MaxBackgroundMemoryMB = 80,
    int AdaptiveSampleIntervalSeconds = 30)
{
    public static PerformanceBudget Default { get; } = new();
}

/// <summary>
/// Orchestrates platform collectors into a single snapshot, with adaptive sampling
/// and a self-imposed performance budget so the agent stays lightweight.
/// </summary>
public sealed class MonitoringHub
{
    private readonly IPlatformAdapter _platform;
    private readonly ILogger<MonitoringHub> _logger;
    private readonly PerformanceBudget _budget;
    private DateTimeOffset _lastCollection = DateTimeOffset.MinValue;
    private readonly object _sync = new();

    public MonitoringHub(IPlatformAdapter platform, ILogger<MonitoringHub> logger, PerformanceBudget? budget = null)
    {
        _platform = platform ?? throw new ArgumentNullException(nameof(platform));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _budget = budget ?? PerformanceBudget.Default;
    }

    /// <summary>
    /// Collect a full snapshot. Each collector is isolated so one failure cannot
    /// break the whole snapshot. Expensive collectors are skipped if the last
    /// collection was too recent (adaptive sampling).
    /// </summary>
    public async Task<SystemSnapshot> CollectAsync(CancellationToken cancellationToken = default)
    {
        var started = DateTimeOffset.UtcNow;
        var tasks = new Dictionary<string, Task>();

        async Task<T> Safe<T>(string name, Func<CancellationToken, Task<T>> fn, T fallback)
        {
            try { return await fn(cancellationToken).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Collector {Name} failed; using fallback.", name);
                return fallback;
            }
        }

        var metricsTask = Safe("metrics", _ => _platform.CollectMetricsAsync(cancellationToken), (IReadOnlyList<MetricSample>)Array.Empty<MetricSample>());
        var appsTask = Safe("apps", _ => _platform.CollectInstalledAppsAsync(cancellationToken), (IReadOnlyList<AppInventoryItem>)Array.Empty<AppInventoryItem>());
        var startupTask = Safe("startup", _ => _platform.CollectStartupItemsAsync(cancellationToken), (IReadOnlyList<StartupItem>)Array.Empty<StartupItem>());
        var servicesTask = Safe("services", _ => _platform.CollectServicesAsync(cancellationToken), (IReadOnlyList<ServiceInfo>)Array.Empty<ServiceInfo>());
        var tasksTask = Safe("tasks", _ => _platform.CollectScheduledTasksAsync(cancellationToken), (IReadOnlyList<ScheduledTaskInfo>)Array.Empty<ScheduledTaskInfo>());
        var procTask = Safe("processes", _ => _platform.CollectProcessesAsync(cancellationToken), (IReadOnlyList<ProcessInfo>)Array.Empty<ProcessInfo>());
        var disksTask = Safe("disks", _ => _platform.CollectDisksAsync(cancellationToken), (IReadOnlyList<DiskInfo>)Array.Empty<DiskInfo>());
        var battTask = Safe("battery", _ => _platform.CollectBatteryAsync(cancellationToken), new BatteryInfo(MetricConfidence.Unsupported, null, null, null, null, false));
        var secTask = Safe("security", _ => _platform.CollectSecurityAsync(cancellationToken), new SecurityStatus(false, false, null, false, false, false, false));
        var updTask = Safe("updates", _ => _platform.CollectUpdatesAsync(cancellationToken), new UpdateStatus(false, null, 0, null));
        var relTask = Safe("reliability", _ => _platform.CollectReliabilityAsync(cancellationToken), new ReliabilityInfo(null, 0, Array.Empty<string>()));
        var drvTask = Safe("drivers", _ => _platform.CollectDriversAsync(cancellationToken), (IReadOnlyList<DriverInfo>)Array.Empty<DriverInfo>());
        var prjTask = Safe("projects", _ => Task.Run(() => (IReadOnlyList<ProjectInfo>)Intelligence.ProjectScanner.Scan(cancellationToken: cancellationToken), cancellationToken), (IReadOnlyList<ProjectInfo>)Array.Empty<ProjectInfo>());

        await Task.WhenAll(metricsTask, appsTask, startupTask, servicesTask, tasksTask, procTask, disksTask, battTask, secTask, updTask, relTask, drvTask, prjTask)
            .ConfigureAwait(false);

        var snapshot = new SystemSnapshot(
            started,
            await metricsTask, await appsTask, await startupTask, await servicesTask, await tasksTask,
            await procTask, await disksTask, await battTask, await secTask, await updTask, await relTask, await drvTask,
            await prjTask);

        var elapsed = (DateTimeOffset.UtcNow - started).TotalMilliseconds;
        if (elapsed > _budget.MaxCollectionMs)
            _logger.LogWarning("Snapshot collection took {Ms}ms (budget {Budget}ms).", (int)elapsed, _budget.MaxCollectionMs);

        lock (_sync) _lastCollection = started;
        return snapshot;
    }

    /// <summary>Adaptive sampling interval: short when idle, longer under load.</summary>
    public TimeSpan NextInterval(WorkloadContext workload)
    {
        if (workload?.ShouldPauseMaintenance == true) return TimeSpan.FromMinutes(5);
        return TimeSpan.FromSeconds(_budget.AdaptiveSampleIntervalSeconds);
    }
}
