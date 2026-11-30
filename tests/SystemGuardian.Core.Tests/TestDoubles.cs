using SystemGuardian.Core.Abstractions;
using SystemGuardian.Core.Configuration;
using SystemGuardian.Core.Models;

namespace SystemGuardian.Core.Tests;

/// <summary>In-memory persistence double for tests.</summary>
internal sealed class FakePersistenceStore : IPersistenceStore
{
    public List<SystemSnapshot> Snapshots { get; } = new();
    public List<Recommendation> Recommendations { get; } = new();
    public List<RollbackRecord> Rollbacks { get; } = new();
    public GuardianSettings Settings { get; set; } = new();

    public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
    public Task SaveSnapshotAsync(SystemSnapshot s, CancellationToken ct = default) { Snapshots.Add(s); return Task.CompletedTask; }
    public Task<IReadOnlyList<SystemSnapshot>> GetRecentSnapshotsAsync(int limit = 100, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<SystemSnapshot>>(Snapshots.TakeLast(limit).ToList());
    public Task SaveRecommendationAsync(Recommendation r, CancellationToken ct = default) { Recommendations.Add(r); return Task.CompletedTask; }
    public Task<IReadOnlyList<Recommendation>> GetActiveRecommendationsAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<Recommendation>>(Recommendations);
    public Task SaveRollbackAsync(RollbackRecord r, CancellationToken ct = default)
    {
        // Upsert by Id, mirroring SqliteStore's full-record upsert.
        var i = Rollbacks.FindIndex(x => x.Id == r.Id);
        if (i >= 0) Rollbacks[i] = r; else Rollbacks.Add(r);
        return Task.CompletedTask;
    }
    public Task<IReadOnlyList<RollbackRecord>> GetRollbacksAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<RollbackRecord>>(Rollbacks);
    public Task<ProtectionList> GetProtectionListAsync(CancellationToken ct = default) => Task.FromResult(Settings.Protection);
    public Task SaveProtectionListAsync(ProtectionList p, CancellationToken ct = default) { Settings = Settings with { Protection = p }; return Task.CompletedTask; }
    public Task<GuardianSettings> GetSettingsAsync(CancellationToken ct = default) => Task.FromResult(Settings);
    public Task SaveSettingsAsync(GuardianSettings s, CancellationToken ct = default) { Settings = s; return Task.CompletedTask; }
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>Fake platform adapter for tests; returns safe canned data.</summary>
internal sealed class FakePlatformAdapter : IPlatformAdapter
{
    public bool IsAvailable => true;
    public Task<IReadOnlyList<MetricSample>> CollectMetricsAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<MetricSample>>(Array.Empty<MetricSample>());
    public Task<IReadOnlyList<AppInventoryItem>> CollectInstalledAppsAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<AppInventoryItem>>(Array.Empty<AppInventoryItem>());
    public Task<IReadOnlyList<StartupItem>> CollectStartupItemsAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<StartupItem>>(Array.Empty<StartupItem>());
    public Task<IReadOnlyList<ServiceInfo>> CollectServicesAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<ServiceInfo>>(Array.Empty<ServiceInfo>());
    public Task<IReadOnlyList<ScheduledTaskInfo>> CollectScheduledTasksAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<ScheduledTaskInfo>>(Array.Empty<ScheduledTaskInfo>());
    public Task<IReadOnlyList<ProcessInfo>> CollectProcessesAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<ProcessInfo>>(Array.Empty<ProcessInfo>());
    public Task<IReadOnlyList<DiskInfo>> CollectDisksAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<DiskInfo>>(Array.Empty<DiskInfo>());
    public Task<BatteryInfo> CollectBatteryAsync(CancellationToken ct = default) =>
        Task.FromResult(new BatteryInfo(MetricConfidence.Unsupported, null, null, null, null, false));
    public Task<SecurityStatus> CollectSecurityAsync(CancellationToken ct = default) =>
        Task.FromResult(new SecurityStatus(true, true, DateTimeOffset.UtcNow, true, true, false, false));
    public Task<UpdateStatus> CollectUpdatesAsync(CancellationToken ct = default) =>
        Task.FromResult(new UpdateStatus(true, DateTimeOffset.UtcNow, 0, null));
    public Task<ReliabilityInfo> CollectReliabilityAsync(CancellationToken ct = default) =>
        Task.FromResult(new ReliabilityInfo(8, 0, Array.Empty<string>()));
    public Task<IReadOnlyList<DriverInfo>> CollectDriversAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<DriverInfo>>(Array.Empty<DriverInfo>());
    public Task<string?> CreateRestorePointAsync(string description, CancellationToken ct = default) => Task.FromResult<string?>("RP-TEST");
    public Task<long> EstimateTempBytesAsync(TimeSpan olderThan, CancellationToken ct = default) => Task.FromResult(0L);
}
