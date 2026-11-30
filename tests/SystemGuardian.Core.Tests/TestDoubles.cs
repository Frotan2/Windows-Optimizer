using SystemGuardian.Core.Abstractions;
using SystemGuardian.Core.Configuration;
using SystemGuardian.Core.Models;
using SystemGuardian.Core.Recovery;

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

/// <summary>Scriptable executor over a single "item" state key.</summary>
internal sealed class FakeExecutor : IOperationExecutor
{
    public string OperationKey { get; init; } = "TestOp";
    public string State { get; set; } = "original";
    public bool ThrowOnApply { get; set; }
    public bool ThrowOnInvert { get; set; }
    public bool FailVerification { get; set; }
    /// <summary>First IsAppliedAsync succeeds, later calls fail (verify-then-break scenario).</summary>
    public bool FailVerificationAfterFirst { get; set; }
    private int _isAppliedCalls;
    public int ApplyCalls { get; private set; }
    public int InvertCalls { get; private set; }
    public int ApplyDelayMs { get; set; }
    public int MaxConcurrentApply { get; private set; }
    public bool FailCapture { get; set; }
    private int _activeApplies;

    public Task<IReadOnlyDictionary<string, string?>> CaptureStateAsync(OperationPlan plan, CancellationToken ct = default)
    {
        if (FailCapture) throw new InvalidOperationException("capture exploded");
        return Task.FromResult<IReadOnlyDictionary<string, string?>>(new Dictionary<string, string?> { ["item"] = State });
    }

    public Task ApplyAsync(OperationPlan plan, CancellationToken ct = default)
    {
        ApplyCalls++;
        if (ThrowOnApply) throw new InvalidOperationException("apply exploded");
        var active = Interlocked.Increment(ref _activeApplies);
        if (active > MaxConcurrentApply) MaxConcurrentApply = active;
        State = "applied";
        if (ApplyDelayMs <= 0)
        {
            Interlocked.Decrement(ref _activeApplies);
            return Task.CompletedTask;
        }
        return Task.Run(async () =>
        {
            try { await Task.Delay(ApplyDelayMs); }
            finally { Interlocked.Decrement(ref _activeApplies); }
        });
    }

    public Task InvertAsync(OperationPlan plan, IReadOnlyDictionary<string, string?> beforeState, CancellationToken ct = default)
    {
        InvertCalls++;
        if (ThrowOnInvert) throw new InvalidOperationException("invert exploded");
        State = beforeState["item"] ?? "original";
        return Task.CompletedTask;
    }

    // "Applied" means the live state still reflects our applied change —
    // an external mutation must NOT count as applied (that is a conflict).
    public Task<bool> IsAppliedAsync(OperationPlan plan, IReadOnlyDictionary<string, string?> before, IReadOnlyDictionary<string, string?> current, CancellationToken ct = default)
    {
        if (FailVerification) return Task.FromResult(false);
        var call = Interlocked.Increment(ref _isAppliedCalls);
        if (FailVerificationAfterFirst && call > 1) return Task.FromResult(false);
        return Task.FromResult(current.GetValueOrDefault("item") == "applied");
    }

    public Task<bool> IsRevertedAsync(OperationPlan plan, IReadOnlyDictionary<string, string?> before, IReadOnlyDictionary<string, string?> current, CancellationToken ct = default) =>
        Task.FromResult(current.GetValueOrDefault("item") == before.GetValueOrDefault("item"));
}