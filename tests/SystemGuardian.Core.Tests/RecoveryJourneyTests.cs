using SystemGuardian.Core.Models;
using SystemGuardian.Core.Recovery;
using SystemGuardian.Core.Safety;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace SystemGuardian.Core.Tests;

/// <summary>
/// End-to-end journeys through RecoveryEngine.ExecuteJournaledAsync with an
/// explicit fake executor: happy path, apply failure, verification failure,
/// conflict, idempotent undo, safety refusals and the legacy intent-only path.
/// </summary>
public class RecoveryJourneyTests
{
    /// <summary>Scriptable executor over a single "item" state key.</summary>
    private sealed class FakeExecutor : IOperationExecutor
    {
        public string OperationKey { get; init; } = "TestOp";
        public string State { get; set; } = "original";
        public bool ThrowOnApply { get; set; }
        public bool ThrowOnInvert { get; set; }
        public bool FailVerification { get; set; }
        public int ApplyCalls { get; private set; }
        public int InvertCalls { get; private set; }

        public Task<IReadOnlyDictionary<string, string?>> CaptureStateAsync(OperationPlan plan, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<string, string?>>(new Dictionary<string, string?> { ["item"] = State });

        public Task ApplyAsync(OperationPlan plan, CancellationToken ct = default)
        {
            ApplyCalls++;
            if (ThrowOnApply) throw new InvalidOperationException("apply exploded");
            State = "applied";
            return Task.CompletedTask;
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
            return Task.FromResult(current.GetValueOrDefault("item") == "applied");
        }

        public Task<bool> IsRevertedAsync(OperationPlan plan, IReadOnlyDictionary<string, string?> before, IReadOnlyDictionary<string, string?> current, CancellationToken ct = default) =>
            Task.FromResult(current.GetValueOrDefault("item") == before.GetValueOrDefault("item"));
    }

    private static OperationPlan Plan(string key = "TestOp") => new()
    {
        OperationKey = key,
        DisplayName = "Test operation",
        Risk = RiskLevel.Low,
        RequiredPrivilege = PrivilegeRequirement.StandardUser,
        Reversibility = Reversibility.Automatic,
        Parameters = new Dictionary<string, string> { ["names"] = "TestTarget" }
    };

    private static (RecoveryEngine Engine, FakePersistenceStore Store, FakeExecutor Executor, TransactionJournal Journal) Build(FakeExecutor? executor = null)
    {
        var store = new FakePersistenceStore();
        var exec = executor ?? new FakeExecutor();
        var journal = new TransactionJournal(Path.Combine(Path.GetTempPath(), "sg-test-" + Guid.NewGuid().ToString("N"), "transactions.jsonl"), NullLogger<TransactionJournal>.Instance);
        var registry = new OperationExecutorRegistry(new[] { exec });
        var engine = new RecoveryEngine(store, new FakePlatformAdapter(), NullLogger<RecoveryEngine>.Instance, journal, registry, new SafetyEngine(NullLogger<SafetyEngine>.Instance));
        return (engine, store, exec, journal);
    }

    [Fact]
    public async Task Happy_path_registers_applies_verifies_then_undo_reverts()
    {
        var (engine, store, exec, journal) = Build();

        var result = await engine.ExecuteJournaledAsync(Plan(), approvalId: null, confirmedByUser: true);
        Assert.True(result.Success, result.Message);
        var record = Assert.Single(store.Rollbacks);
        Assert.Equal(TransactionState.Verified, record.State);
        Assert.NotNull(record.VerifiedAt);
        Assert.Equal("original", record.BeforeState!["item"]);
        Assert.Equal("applied", record.AfterState!["item"]);

        var events = await journal.GetEventsAsync(record.Id);
        Assert.Equal(new[] { "Registered", "Applied", "Verified" }, events.Select(e => e.Event).ToArray());

        var undo = await engine.UndoAsync(record);
        Assert.True(undo.Success, undo.Message);
        Assert.Equal("original", exec.State);
        Assert.Equal(TransactionState.Reverted, store.Rollbacks[0].State);
        Assert.True(store.Rollbacks[0].Applied);
        Assert.NotNull(store.Rollbacks[0].AppliedAt);

        var undoEvents = await journal.GetEventsAsync(record.Id);
        Assert.Equal(new[] { "Registered", "Applied", "Verified", "UndoRequested", "Reverted" }, undoEvents.Select(e => e.Event).ToArray());
        Assert.Null(await journal.VerifyChainAsync());
    }

    [Fact]
    public async Task Apply_failure_rolls_back_partial_change_and_records_failed()
    {
        var (engine, store, exec, journal) = Build(new FakeExecutor { ThrowOnApply = true });

        var result = await engine.ExecuteJournaledAsync(Plan(), null, true);
        Assert.False(result.Success);
        Assert.Contains("Apply failed", result.Message);
        var record = Assert.Single(store.Rollbacks);
        Assert.Equal(TransactionState.Failed, record.State);
        Assert.Equal("original", exec.State); // best-effort invert restored the captured state
        Assert.Equal(1, exec.InvertCalls);
        var events = await journal.GetEventsAsync(record.Id);
        Assert.Equal(new[] { "Registered", "ApplyFailed" }, events.Select(e => e.Event).ToArray());
    }

    [Fact]
    public async Task Verification_failure_auto_rolls_back_and_reports_honestly()
    {
        var (engine, store, exec, _) = Build(new FakeExecutor { FailVerification = true });

        var result = await engine.ExecuteJournaledAsync(Plan(), null, true);
        Assert.False(result.Success);
        Assert.Contains("verification failed", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("rolled back", result.Message, StringComparison.OrdinalIgnoreCase);
        var record = Assert.Single(store.Rollbacks);
        Assert.Equal(TransactionState.Failed, record.State);
        Assert.Equal("original", exec.State);
    }

    [Fact]
    public async Task Verification_failure_with_broken_rollback_says_so()
    {
        var (engine, store, exec, _) = Build(new FakeExecutor { FailVerification = true, ThrowOnInvert = true });

        var result = await engine.ExecuteJournaledAsync(Plan(), null, true);
        Assert.False(result.Success);
        Assert.Contains("manual attention", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(TransactionState.Failed, Assert.Single(store.Rollbacks).State);
        Assert.Equal("applied", exec.State); // invert threw — state NOT restored, and we say so
    }

    [Fact]
    public async Task External_change_causes_conflict_and_never_overwrites()
    {
        var (engine, store, exec, _) = Build();

        var applied = await engine.ExecuteJournaledAsync(Plan(), null, true);
        Assert.True(applied.Success);

        exec.State = "external"; // another actor changed the system after our apply
        var undo = await engine.UndoAsync(store.Rollbacks[0]);
        Assert.False(undo.Success);
        Assert.Contains("External change", undo.Message);
        Assert.Equal(TransactionState.Conflict, store.Rollbacks[0].State);
        Assert.False(store.Rollbacks[0].Applied);
        Assert.Equal("external", exec.State); // untouched
        Assert.Equal(0, exec.InvertCalls);
    }

    [Fact]
    public async Task Second_undo_is_idempotent_and_says_so()
    {
        var (engine, store, exec, journal) = Build();
        await engine.ExecuteJournaledAsync(Plan(), null, true);
        var first = await engine.UndoAsync(store.Rollbacks[0]);
        Assert.True(first.Success);

        var second = await engine.UndoAsync(store.Rollbacks[0]);
        Assert.True(second.Success);
        Assert.Contains("already matches", second.Message);
        Assert.Equal("original", exec.State);
        Assert.Equal(TransactionState.Reverted, store.Rollbacks[0].State);
        var events = await journal.GetEventsAsync(store.Rollbacks[0].Id);
        Assert.Contains(events, e => e.Event == "IdempotentUndo");
    }

    [Fact]
    public async Task Safety_deny_creates_no_record_and_never_applies_even_with_executor_registered()
    {
        var exec = new FakeExecutor { OperationKey = "DisableDefender" };
        var (engine, store, _, journal) = Build(exec);

        var result = await engine.ExecuteJournaledAsync(Plan("DisableDefender"), null, true);
        Assert.False(result.Success);
        Assert.Contains("safety policy", result.Message);
        Assert.Empty(store.Rollbacks);
        Assert.Equal(0, exec.ApplyCalls);
        var refused = (await journal.GetEventsAsync()).Where(e => e.Event == "Refused").ToList();
        Assert.Single(refused);
    }

    [Fact]
    public async Task Missing_executor_refuses_without_record_or_change()
    {
        var (engine, store, exec, journal) = Build();

        var result = await engine.ExecuteJournaledAsync(Plan("UnregisteredOp"), null, true);
        Assert.False(result.Success);
        Assert.Contains("no verified inverse operation is registered", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(store.Rollbacks);
        Assert.Equal(0, exec.ApplyCalls);
        Assert.Contains((await journal.GetEventsAsync()), e => e.Event == "Refused");
    }

    [Fact]
    public async Task Requires_approval_without_confirmation_refuses()
    {
        var (engine, store, exec, _) = Build();
        var plan = Plan();
        plan = plan with { Risk = RiskLevel.Medium };

        var refused = await engine.ExecuteJournaledAsync(plan, null, confirmedByUser: false);
        Assert.False(refused.Success);
        Assert.Contains("approval", refused.Message);
        Assert.Empty(store.Rollbacks);
        Assert.Equal(0, exec.ApplyCalls);

        var confirmed = await engine.ExecuteJournaledAsync(plan, null, confirmedByUser: true);
        Assert.True(confirmed.Success, confirmed.Message);
        Assert.Single(store.Rollbacks);
    }

    [Fact]
    public async Task Non_reversible_plan_refuses_even_when_executor_exists()
    {
        var (engine, store, exec, _) = Build();
        var plan = Plan() with { Reversibility = Reversibility.None };

        var result = await engine.ExecuteJournaledAsync(plan, null, true);
        Assert.False(result.Success);
        Assert.Contains("non-reversible", result.Message);
        Assert.Empty(store.Rollbacks);
        Assert.Equal(0, exec.ApplyCalls);
    }

    [Fact]
    public async Task Record_without_before_state_takes_legacy_intent_only_path()
    {
        // Register with no executor available → BeforeState is null → legacy path forever.
        var store = new FakePersistenceStore();
        var engine = new RecoveryEngine(store, new FakePlatformAdapter(), NullLogger<RecoveryEngine>.Instance);
        var record = await engine.RegisterRollbackAsync("rec-x", Plan("SomeOp"));
        Assert.Null(record.BeforeState);
        Assert.Equal(TransactionState.Irreversible, record.State);

        var result = await engine.UndoAsync(record);
        Assert.True(result.Success);
        Assert.Contains("not available", result.Message);
        Assert.False(store.Rollbacks[0].Applied);
        Assert.NotNull(store.Rollbacks[0].UndoRequestedAt);
    }

    [Fact]
    public async Task Requires_elevation_refuses_and_points_at_the_broker()
    {
        var (engine, store, exec, _) = Build();
        var plan = Plan() with { Risk = RiskLevel.High };

        var result = await engine.ExecuteJournaledAsync(plan, null, true);
        Assert.False(result.Success);
        Assert.Contains("privilege broker", result.Message);
        Assert.Empty(store.Rollbacks);
        Assert.Equal(0, exec.ApplyCalls);
    }
}
