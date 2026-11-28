using SystemGuardian.Core.Models;
using SystemGuardian.Core.Recovery;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace SystemGuardian.Core.Tests;

public class RecoveryEngineTests
{
    [Fact]
    public async Task RegisterRollback_creates_restore_point_and_persists()
    {
        var store = new FakePersistenceStore();
        var platform = new FakePlatformAdapter();
        var engine = new RecoveryEngine(store, platform, NullLogger<RecoveryEngine>.Instance);

        var plan = new OperationPlan
        {
            OperationKey = "DisableStartupItem",
            DisplayName = "Disable startup",
            Risk = RiskLevel.Low,
            Reversibility = Reversibility.Automatic,
            Parameters = new Dictionary<string, string> { ["names"] = "Spotify" }
        };

        var record = await engine.RegisterRollbackAsync("rec-1", plan);
        Assert.True(record.SystemRestorePointCreated);
        Assert.Equal("RP-TEST", record.SystemRestorePointId);
        Assert.Single(store.Rollbacks);
        Assert.Equal("rec-1", store.Rollbacks[0].RecommendationId);
    }

    [Fact]
    public async Task Undo_marks_record_applied()
    {
        var store = new FakePersistenceStore();
        var platform = new FakePlatformAdapter();
        var engine = new RecoveryEngine(store, platform, NullLogger<RecoveryEngine>.Instance);

        var plan = new OperationPlan { OperationKey = "ThrottleProcess", DisplayName = "Throttle", Risk = RiskLevel.Low, Reversibility = Reversibility.Automatic };
        var record = await engine.RegisterRollbackAsync("rec-2", plan);

        var result = await engine.UndoAsync(record);
        Assert.True(result.Success);
        Assert.True(store.Rollbacks[0].Applied);
        Assert.NotNull(store.Rollbacks[0].AppliedAt);
    }
}
