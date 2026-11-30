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
    public async Task Undo_records_request_without_claiming_reversal()
    {
        var store = new FakePersistenceStore();
        var platform = new FakePlatformAdapter();
        var engine = new RecoveryEngine(store, platform, NullLogger<RecoveryEngine>.Instance);

        var plan = new OperationPlan { OperationKey = "ThrottleProcess", DisplayName = "Throttle", Risk = RiskLevel.Low, Reversibility = Reversibility.Automatic };
        var record = await engine.RegisterRollbackAsync("rec-2", plan);
        // FakePlatformAdapter simulates a successfully created OS restore point.
        Assert.True(record.SystemRestorePointCreated);
        Assert.Equal("RP-TEST", record.SystemRestorePointId);

        var result = await engine.UndoAsync(record);
        // The undo request is recorded without error...
        Assert.True(result.Success);
        // ...but nothing was actually reversed: the record must NOT be marked Applied
        // (this build has no verified inverse operations, so claiming success would be false).
        Assert.False(store.Rollbacks[0].Applied);
        Assert.Null(store.Rollbacks[0].AppliedAt);
        Assert.NotNull(store.Rollbacks[0].UndoRequestedAt);
        // ...and the message must be honest: it must not claim a reversal occurred, and
        // it must point the operator to the durable OS restore point for recovery.
        Assert.Contains("not available", result.Message);
        Assert.Contains("RP-TEST", result.Message);
    }
}
