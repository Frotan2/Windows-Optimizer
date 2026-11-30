using SystemGuardian.Core.Models;
using SystemGuardian.Core.Recovery;
using SystemGuardian.Core.Safety;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace SystemGuardian.Core.Tests;

/// <summary>
/// Recovery-after-restart: records interrupted in Registered/Applied/UndoRequested
/// are reconciled honestly (never with a false success), and recovery is idempotent.
/// </summary>
public class InterruptedTransactionTests
{
    private static (RecoveryEngine Engine, FakePersistenceStore Store, FakeExecutor Executor, TransactionJournal Journal) Build(FakeExecutor? executor = null)
    {
        var store = new FakePersistenceStore();
        var exec = executor ?? new FakeExecutor();
        var journal = new TransactionJournal(
            Path.Combine(Path.GetTempPath(), "sg-interrupted-" + Guid.NewGuid().ToString("N"), "transactions.jsonl"),
            NullLogger<TransactionJournal>.Instance);
        var registry = new OperationExecutorRegistry(new[] { exec });
        var engine = new RecoveryEngine(store, new FakePlatformAdapter(), NullLogger<RecoveryEngine>.Instance, journal, registry, new SafetyEngine(NullLogger<SafetyEngine>.Instance));
        return (engine, store, exec, journal);
    }

    private static OperationPlan Plan() => new()
    {
        OperationKey = "TestOp",
        DisplayName = "Test operation",
        Risk = RiskLevel.Low,
        RequiredPrivilege = PrivilegeRequirement.StandardUser,
        Reversibility = Reversibility.Automatic,
        Parameters = new Dictionary<string, string> { ["names"] = "TestTarget" }
    };

    [Fact]
    public async Task Registered_but_never_applied_is_marked_interrupted_with_no_change()
    {
        var (engine, store, exec, journal) = Build();
        var record = await engine.RegisterRollbackAsync("rec-1", Plan()); // crash before apply
        Assert.Equal(TransactionState.Registered, record.State);

        var touched = await engine.RecoverInterruptedAsync();
        var recovered = Assert.Single(touched);
        Assert.Equal(TransactionState.Interrupted, recovered.State);
        Assert.Contains("no system change was detected", recovered.StateDetail);
        Assert.Equal(0, exec.ApplyCalls);
        Assert.Equal(0, exec.InvertCalls);
        Assert.Contains((await journal.GetEventsAsync()), e => e.Event == "Recovered");
    }

    [Fact]
    public async Task Partially_applied_registered_record_is_rolled_back_during_recovery()
    {
        var (engine, store, exec, _) = Build();
        var record = await engine.RegisterRollbackAsync("rec-1", Plan());
        exec.State = "partial"; // crash mid-apply: neither original nor applied

        var touched = await engine.RecoverInterruptedAsync();
        var recovered = Assert.Single(touched);
        Assert.Equal(TransactionState.Reverted, recovered.State);
        Assert.True(recovered.Applied);
        Assert.Equal("original", exec.State); // rolled back to the captured original
        Assert.Equal(1, exec.InvertCalls);
    }

    [Fact]
    public async Task Applied_but_unverified_record_completes_verification_after_restart()
    {
        var (engine, store, exec, journal) = Build();
        var record = await engine.RegisterRollbackAsync("rec-1", Plan());
        exec.State = "applied"; // crash after apply, before the Applied-save/verify
        record.State = TransactionState.Registered;

        var touched = await engine.RecoverInterruptedAsync();
        var recovered = Assert.Single(touched);
        Assert.Equal(TransactionState.Verified, recovered.State);
        Assert.NotNull(recovered.VerifiedAt);
        var events = await journal.GetEventsAsync(record.Id);
        Assert.Contains(events, e => e.Event == "Recovered");
        Assert.Contains(events, e => e.Event == "Verified");
    }

    [Fact]
    public async Task Applied_state_resumes_verification_after_restart()
    {
        var (engine, store, exec, _) = Build();
        var applied = await engine.ExecuteJournaledAsync(Plan(), null, true);
        Assert.True(applied.Success);
        var record = store.Rollbacks[0];
        record.State = TransactionState.Applied; // crash before verify finalized
        await store.SaveRollbackAsync(record);

        var touched = await engine.RecoverInterruptedAsync();
        var recovered = Assert.Single(touched);
        Assert.Equal(TransactionState.Verified, recovered.State);
        Assert.Equal(0, exec.InvertCalls); // verification passed; nothing rolled back
    }

    [Fact]
    public async Task Undo_requested_record_completes_the_inverse_after_restart()
    {
        var (engine, store, exec, _) = Build();
        await engine.ExecuteJournaledAsync(Plan(), null, true);
        var record = store.Rollbacks[0];
        record.State = TransactionState.UndoRequested; // crash mid-invert (state still applied)
        await store.SaveRollbackAsync(record);

        var touched = await engine.RecoverInterruptedAsync();
        var recovered = Assert.Single(touched);
        Assert.Equal(TransactionState.Reverted, recovered.State);
        Assert.True(recovered.Applied);
        Assert.Equal("original", exec.State);
        Assert.Equal(1, exec.InvertCalls);
    }

    [Fact]
    public async Task Undo_requested_already_reverted_is_confirmed_without_repeating_the_inverse()
    {
        var (engine, store, exec, _) = Build();
        await engine.ExecuteJournaledAsync(Plan(), null, true);
        exec.State = "original"; // the inverse finished just before the crash
        var record = store.Rollbacks[0];
        record.State = TransactionState.UndoRequested;
        await store.SaveRollbackAsync(record);

        var touched = await engine.RecoverInterruptedAsync();
        var recovered = Assert.Single(touched);
        Assert.Equal(TransactionState.Reverted, recovered.State);
        Assert.Equal(0, exec.InvertCalls); // not repeated
    }

    [Fact]
    public async Task External_change_during_interruption_is_a_conflict_and_is_not_overwritten()
    {
        var (engine, store, exec, _) = Build();
        await engine.ExecuteJournaledAsync(Plan(), null, true);
        exec.State = "external";
        var record = store.Rollbacks[0];
        record.State = TransactionState.UndoRequested;
        await store.SaveRollbackAsync(record);

        var touched = await engine.RecoverInterruptedAsync();
        var recovered = Assert.Single(touched);
        Assert.Equal(TransactionState.Conflict, recovered.State);
        Assert.Equal("external", exec.State); // untouched
        Assert.Equal(0, exec.InvertCalls);
        Assert.Contains("refusing to overwrite", recovered.StateDetail);
    }

    [Fact]
    public async Task Recovery_is_idempotent_and_terminal_states_are_never_touched()
    {
        var (engine, store, exec, _) = Build();
        var record = await engine.RegisterRollbackAsync("rec-1", Plan()); // Registered, never applied

        var first = await engine.RecoverInterruptedAsync();
        Assert.Single(first);
        Assert.Equal(TransactionState.Interrupted, store.Rollbacks[0].State);

        var second = await engine.RecoverInterruptedAsync();
        Assert.Empty(second); // nothing left to reconcile
        Assert.Equal(TransactionState.Interrupted, store.Rollbacks[0].State);
        Assert.Equal(0, exec.ApplyCalls);
    }

    [Fact]
    public async Task Records_without_a_verified_inverse_are_never_claimed_recovered()
    {
        var store = new FakePersistenceStore();
        // Legacy3-arg engine: no executors registered.
        var engine = new RecoveryEngine(store, new FakePlatformAdapter(), NullLogger<RecoveryEngine>.Instance);
        var record = await engine.RegisterRollbackAsync("rec-x", Plan());
        record.State = TransactionState.UndoRequested; // simulate a stuck legacy record
        await store.SaveRollbackAsync(record);

        var touched = await engine.RecoverInterruptedAsync();
        Assert.Empty(touched); // honest: nothing can be recovered without an inverse
        Assert.Equal(TransactionState.UndoRequested, store.Rollbacks[0].State);
        Assert.False(store.Rollbacks[0].Applied); // never a false success
    }

    [Fact]
    public async Task Verification_failure_during_recovery_rolls_back_and_reports_honestly()
    {
        // The apply is detectable at recovery time but fails read-back verification
        // on the resumed check — the engine must roll back and never claim success.
        var exec = new FakeExecutor { FailVerificationAfterFirst = true };
        var (engine, store, _, _) = Build(exec);
        var record = await engine.RegisterRollbackAsync("rec-1", Plan());
        exec.State = "applied"; // crash after apply

        var touched = await engine.RecoverInterruptedAsync();
        var recovered = Assert.Single(touched);
        Assert.Equal(TransactionState.Failed, recovered.State);
        Assert.Contains("verification failed", recovered.StateDetail, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("original", exec.State); // auto-rolled-back
        Assert.Equal(1, exec.InvertCalls);
    }
}
