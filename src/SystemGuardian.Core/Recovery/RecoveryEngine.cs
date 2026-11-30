using SystemGuardian.Core.Abstractions;
using SystemGuardian.Core.Models;
using SystemGuardian.Core.Safety;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace SystemGuardian.Core.Recovery;

/// <summary>
/// Creates rollback records and (where supported) system restore points before a
/// change is applied, and undoes changes afterward. The journaled path
/// (<see cref="ExecuteJournaledAsync"/>) only ever executes operations that have
/// a registered <see cref="IOperationExecutor"/>, verifies the result by
/// read-back, and refuses to overwrite externally changed state on undo.
/// </summary>
public sealed class RecoveryEngine : IRecoveryEngine
{
    private readonly IPersistenceStore _store;
    private readonly IPlatformAdapter _platform;
    private readonly ILogger<RecoveryEngine> _logger;
    private readonly TransactionJournal? _journal;
    private readonly IOperationExecutorRegistry _executors;
    private readonly SafetyEngine _safety;
    private readonly SemaphoreSlim _gate = new(1, 1); // serializes mutating operations (execute/undo/register/recover)

    /// <summary>Legacy constructor: no journal, no executors (undo takes the honest intent-only path).</summary>
    public RecoveryEngine(IPersistenceStore store, IPlatformAdapter platform, ILogger<RecoveryEngine> logger)
        : this(store, platform, logger, null, null, null)
    {
    }

    public RecoveryEngine(
        IPersistenceStore store,
        IPlatformAdapter platform,
        ILogger<RecoveryEngine> logger,
        TransactionJournal? journal,
        IOperationExecutorRegistry? executors,
        SafetyEngine? safety)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _platform = platform ?? throw new ArgumentNullException(nameof(platform));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _journal = journal;
        _executors = executors ?? new OperationExecutorRegistry(Array.Empty<IOperationExecutor>());
        _safety = safety ?? new SafetyEngine(NullLogger<SafetyEngine>.Instance);
    }

    public async Task<RollbackRecord> RegisterRollbackAsync(string recommendationId, OperationPlan plan, CancellationToken cancellationToken = default)
    {
        if (plan is null) throw new ArgumentNullException(nameof(plan));
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { return await RegisterRollbackCoreAsync(recommendationId, plan, cancellationToken).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    private async Task<RollbackRecord> RegisterRollbackCoreAsync(string recommendationId, OperationPlan plan, CancellationToken cancellationToken)
    {
        // Capture the observable before-state when a verified inverse exists for this key;
        // without it the record can only ever take the intent-only undo path.
        IReadOnlyDictionary<string, string?>? before = null;
        string? detail = null;
        var executor = _executors.Resolve(plan.OperationKey);
        if (executor is not null)
        {
            try { before = await executor.CaptureStateAsync(plan, cancellationToken).ConfigureAwait(false); }
            catch (Exception ex)
            {
                detail = $"Before-state capture failed: {ex.Message}";
                _logger.LogWarning(ex, "Before-state capture failed for {Key}; record will be intent-only.", plan.OperationKey);
            }
        }
        else
        {
            detail = "No verified inverse operation is registered for this key in this build.";
        }

        return await RegisterCoreAsync(recommendationId, plan, before, detail, cancellationToken).ConfigureAwait(false);
    }

    public Task<string?> CreateRestorePointAsync(string description, CancellationToken cancellationToken = default) =>
        _platform.CreateRestorePointAsync(description, cancellationToken);

    public async Task<OperationResult> ExecuteJournaledAsync(OperationPlan plan, string? approvalId, bool confirmedByUser, CancellationToken cancellationToken = default)
    {
        if (plan is null) throw new ArgumentNullException(nameof(plan));
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { return await ExecuteJournaledCoreAsync(plan, approvalId, confirmedByUser, cancellationToken).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    private async Task<OperationResult> ExecuteJournaledCoreAsync(OperationPlan plan, string? approvalId, bool confirmedByUser, CancellationToken cancellationToken)
    {
        // 1) Safety gate FIRST. Every refusal returns Fail with no rollback record created.
        var protection = await _store.GetProtectionListAsync(cancellationToken).ConfigureAwait(false);
        var verdict = _safety.Evaluate(plan, protection);
        if (verdict.Decision == SafetyDecision.Denied)
            return await RefuseAsync(plan, approvalId, "Refused by safety policy: " + string.Join("; ", verdict.Reasons), cancellationToken).ConfigureAwait(false);
        if (verdict.Decision == SafetyDecision.RequiresElevation)
            return await RefuseAsync(plan, approvalId, "This operation requires elevation. Route it through the privilege broker.", cancellationToken).ConfigureAwait(false);
        if (verdict.Decision == SafetyDecision.RequiresApproval && !confirmedByUser)
            return await RefuseAsync(plan, approvalId, "This operation requires explicit approval.", cancellationToken).ConfigureAwait(false);
        if (plan.Reversibility == Reversibility.None)
            return await RefuseAsync(plan, approvalId, "This operation is declared non-reversible; journaled execution requires a verified inverse.", cancellationToken).ConfigureAwait(false);

        // 2) A registered verified inverse is mandatory — never run what we cannot recover.
        var executor = _executors.Resolve(plan.OperationKey);
        if (executor is null)
            return await RefuseAsync(plan, approvalId, $"No verified inverse operation is registered for '{plan.OperationKey}' in this build; no change was made.", cancellationToken).ConfigureAwait(false);

        // 3) Capture before-state (no record, no change if this fails).
        IReadOnlyDictionary<string, string?> before;
        try { before = await executor.CaptureStateAsync(plan, cancellationToken).ConfigureAwait(false); }
        catch (Exception ex)
        {
            return await RefuseAsync(plan, approvalId, $"State capture failed; no change was made. {ex.Message}", cancellationToken).ConfigureAwait(false);
        }

        // 4) Register: OS restore point (best effort) + durable record + journal.
        var record = await RegisterCoreAsync(approvalId ?? "direct", plan, before, null, cancellationToken).ConfigureAwait(false);

        // 5) Apply. On failure: best-effort rollback of any partial change, honest Failed detail.
        try { await executor.ApplyAsync(plan, cancellationToken).ConfigureAwait(false); }
        catch (Exception ex)
        {
            string rollbackNote;
            try
            {
                await executor.InvertAsync(plan, before, cancellationToken).ConfigureAwait(false);
                rollbackNote = " The partial change was rolled back to the captured original state.";
            }
            catch (Exception rex)
            {
                rollbackNote = $" Automatic rollback also failed: {rex.Message} — manual attention required.";
            }
            record.State = TransactionState.Failed;
            record.StateDetail = $"Apply failed: {ex.Message}.{rollbackNote}";
            await _store.SaveRollbackAsync(record, cancellationToken).ConfigureAwait(false);
            await JournalAsync(record.Id, plan.OperationKey, "ApplyFailed", record.StateDetail, cancellationToken).ConfigureAwait(false);
            return new OperationResult(false, record.StateDetail, new[] { record }, null);
        }

        record.State = TransactionState.Applied;
        await _store.SaveRollbackAsync(record, cancellationToken).ConfigureAwait(false);
        await JournalAsync(record.Id, plan.OperationKey, "Applied", null, cancellationToken).ConfigureAwait(false);

        // 6) Verify by read-back; on mismatch auto-rollback and report honestly.
        return await VerifyAfterApplyAsync(executor, plan, record, before, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Post-apply read-back verification shared by normal execution and
    /// recovery-after-restart: success finalizes Verified; failure auto-rolls-back
    /// and finalizes Failed with the honest reason.
    /// </summary>
    private async Task<OperationResult> VerifyAfterApplyAsync(IOperationExecutor executor, OperationPlan plan, RollbackRecord record, IReadOnlyDictionary<string, string?> before, CancellationToken cancellationToken)
    {
        string verifyDetail;
        try
        {
            var after = await executor.CaptureStateAsync(plan, cancellationToken).ConfigureAwait(false);
            record.AfterState = after;
            if (await executor.IsAppliedAsync(plan, before, after, cancellationToken).ConfigureAwait(false))
            {
                record.State = TransactionState.Verified;
                record.VerifiedAt = DateTimeOffset.UtcNow;
                await _store.SaveRollbackAsync(record, cancellationToken).ConfigureAwait(false);
                await JournalAsync(record.Id, plan.OperationKey, "Verified", null, cancellationToken).ConfigureAwait(false);
                return new OperationResult(true, $"Applied and verified. Recovery record {record.ShortId} captured the original state.", new[] { record }, null);
            }
            verifyDetail = "Post-apply verification failed (read-back did not match the intended state).";
        }
        catch (Exception ex)
        {
            verifyDetail = $"Post-apply verification could not read state: {ex.Message}";
        }

        string rollbackDetail;
        try
        {
            await executor.InvertAsync(plan, before, cancellationToken).ConfigureAwait(false);
            var check = await executor.CaptureStateAsync(plan, cancellationToken).ConfigureAwait(false);
            rollbackDetail = await executor.IsRevertedAsync(plan, before, check, cancellationToken).ConfigureAwait(false)
                ? " The change was automatically rolled back to the captured original state."
                : " Automatic rollback ran but read-back did not match the original state — manual attention required.";
        }
        catch (Exception rex)
        {
            rollbackDetail = $" Automatic rollback failed: {rex.Message} — manual attention required.";
        }
        record.State = TransactionState.Failed;
        record.StateDetail = verifyDetail + rollbackDetail;
        await _store.SaveRollbackAsync(record, cancellationToken).ConfigureAwait(false);
        await JournalAsync(record.Id, plan.OperationKey, "ApplyFailed", record.StateDetail, cancellationToken).ConfigureAwait(false);
        return new OperationResult(false, record.StateDetail, new[] { record }, null);
    }

    public async Task<OperationResult> UndoAsync(RollbackRecord record, CancellationToken cancellationToken = default)
    {
        if (record is null) throw new ArgumentNullException(nameof(record));
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { return await UndoCoreAsync(record, cancellationToken).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    private async Task<OperationResult> UndoCoreAsync(RollbackRecord record, CancellationToken cancellationToken)
    {
        record.UndoRequestedAt = DateTimeOffset.UtcNow;
        var executor = _executors.Resolve(record.OperationKey);

        // Legacy path: no verified inverse or no captured before-state — record intent only,
        // keep the exact wording operators and tests rely on, never claim a reversal.
        if (executor is null || record.BeforeState is null)
        {
            await _store.SaveRollbackAsync(record, cancellationToken).ConfigureAwait(false);
            await JournalAsync(record.Id, record.OperationKey, "UndoRequested", "No verified inverse available in this build.", cancellationToken).ConfigureAwait(false);

            var restorePoint = record.SystemRestorePointCreated && record.SystemRestorePointId is not null
                ? $" The OS restore point '{record.SystemRestorePointId}' captured at registration remains available for recovery."
                : " No OS restore point was created at registration; manual recovery steps may be required.";

            _logger.LogWarning(
                "Undo requested for rollback {Id} ({Key}); automatic reversal is not available in this build.{RestorePoint}",
                record.Id, record.OperationKey, restorePoint);

            return OperationResult.Ok(
                $"Recovery request recorded. Automatic reversal is not available in this build.{restorePoint}");
        }

        // Rebuild the plan from the record and re-gate it — protection lists may have
        // changed since the change was applied; never weaken safety on undo.
        var plan = RebuildPlan(record);
        var protection = await _store.GetProtectionListAsync(cancellationToken).ConfigureAwait(false);
        var verdict = _safety.Evaluate(plan, protection);
        if (verdict.Decision == SafetyDecision.Denied)
        {
            var denyMsg = "Undo refused by safety policy: " + string.Join("; ", verdict.Reasons);
            await _store.SaveRollbackAsync(record, cancellationToken).ConfigureAwait(false);
            await JournalAsync(record.Id, record.OperationKey, "Refused", denyMsg, cancellationToken).ConfigureAwait(false);
            return OperationResult.Fail(denyMsg);
        }

        IReadOnlyDictionary<string, string?> current;
        try { current = await executor.CaptureStateAsync(plan, cancellationToken).ConfigureAwait(false); }
        catch (Exception ex)
        {
            record.State = TransactionState.UndoRequested;
            record.StateDetail = $"Undo failed: could not read current state: {ex.Message}";
            await _store.SaveRollbackAsync(record, cancellationToken).ConfigureAwait(false);
            await JournalAsync(record.Id, record.OperationKey, "ApplyFailed", record.StateDetail, cancellationToken).ConfigureAwait(false);
            return OperationResult.Fail(record.StateDetail);
        }

        // Already in the original state: idempotent success (nothing to reverse).
        if (await executor.IsRevertedAsync(plan, record.BeforeState, current, cancellationToken).ConfigureAwait(false))
        {
            record.State = TransactionState.Reverted;
            record.Applied = true;
            record.AppliedAt ??= DateTimeOffset.UtcNow;
            record.StateDetail = "State already matched the original captured state; no changes were needed.";
            await _store.SaveRollbackAsync(record, cancellationToken).ConfigureAwait(false);
            await JournalAsync(record.Id, record.OperationKey, "IdempotentUndo", record.StateDetail, cancellationToken).ConfigureAwait(false);
            return OperationResult.Ok("System state already matches the original recorded state; no changes were needed.");
        }

        record.State = TransactionState.UndoRequested;
        await _store.SaveRollbackAsync(record, cancellationToken).ConfigureAwait(false);
        await JournalAsync(record.Id, record.OperationKey, "UndoRequested", null, cancellationToken).ConfigureAwait(false);

        // Conflict detection: only invert when the live state still reflects our change.
        if (!await executor.IsAppliedAsync(plan, record.BeforeState, current, cancellationToken).ConfigureAwait(false))
        {
            record.State = TransactionState.Conflict;
            record.Applied = false;
            record.StateDetail = "External change detected since this operation was applied; refusing to overwrite it. "
                + DescribeDiff(record.BeforeState, current);
            await _store.SaveRollbackAsync(record, cancellationToken).ConfigureAwait(false);
            await JournalAsync(record.Id, record.OperationKey, "Conflict", record.StateDetail, cancellationToken).ConfigureAwait(false);
            return OperationResult.Fail(record.StateDetail);
        }

        // Safe to invert.
        try { await executor.InvertAsync(plan, record.BeforeState, cancellationToken).ConfigureAwait(false); }
        catch (Exception ex)
        {
            // State stays UndoRequested: the request stands, the inverse did not complete.
            record.StateDetail = $"Undo failed: {ex.Message}";
            await _store.SaveRollbackAsync(record, cancellationToken).ConfigureAwait(false);
            await JournalAsync(record.Id, record.OperationKey, "ApplyFailed", record.StateDetail, cancellationToken).ConfigureAwait(false);
            return OperationResult.Fail(record.StateDetail);
        }

        IReadOnlyDictionary<string, string?> afterInvert;
        try { afterInvert = await executor.CaptureStateAsync(plan, cancellationToken).ConfigureAwait(false); }
        catch (Exception ex)
        {
            record.State = TransactionState.Failed;
            record.StateDetail = $"Undo applied but verification could not read state: {ex.Message}";
            await _store.SaveRollbackAsync(record, cancellationToken).ConfigureAwait(false);
            await JournalAsync(record.Id, record.OperationKey, "ApplyFailed", record.StateDetail, cancellationToken).ConfigureAwait(false);
            return OperationResult.Fail(record.StateDetail);
        }

        if (await executor.IsRevertedAsync(plan, record.BeforeState, afterInvert, cancellationToken).ConfigureAwait(false))
        {
            record.State = TransactionState.Reverted;
            record.Applied = true;
            record.AppliedAt ??= DateTimeOffset.UtcNow;
            record.VerifiedAt = DateTimeOffset.UtcNow;
            record.StateDetail = "Inverse applied and read-back verified against the captured original state.";
            await _store.SaveRollbackAsync(record, cancellationToken).ConfigureAwait(false);
            await JournalAsync(record.Id, record.OperationKey, "Reverted", record.StateDetail, cancellationToken).ConfigureAwait(false);
            return OperationResult.Ok("Rollback applied and verified: the original recorded state has been restored.");
        }

        record.State = TransactionState.Failed;
        record.Applied = false;
        record.StateDetail = "Inverse ran but read-back did not match the original state. "
            + "Expected: " + DescribeDiff(record.BeforeState, afterInvert) + ".";
        await _store.SaveRollbackAsync(record, cancellationToken).ConfigureAwait(false);
        await JournalAsync(record.Id, record.OperationKey, "ApplyFailed", record.StateDetail, cancellationToken).ConfigureAwait(false);
        return OperationResult.Fail(record.StateDetail);
    }

    /// <summary>
    /// Reconciles transactions interrupted by a crash or restart. Only records in a
    /// non-terminal state (Registered/Applied/UndoRequested) that have a verified
    /// inverse are touched; every outcome is written back honestly and journaled as
    /// "Recovered". Idempotent: a second run finds nothing left to reconcile, and
    /// records without a verified inverse are never claimed as recovered.
    /// </summary>
    public async Task<IReadOnlyList<RollbackRecord>> RecoverInterruptedAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var touched = new List<RollbackRecord>();
            // Snapshot: stores may return their live collection, and every save below
            // mutates it (upsert) — never enumerate a collection we are writing to.
            var records = (await _store.GetRollbacksAsync(cancellationToken).ConfigureAwait(false)).ToList();
            foreach (var record in records)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (record.State is not (TransactionState.Registered or TransactionState.Applied or TransactionState.UndoRequested))
                    continue;
                var executor = _executors.Resolve(record.OperationKey);
                if (executor is null || record.BeforeState is null)
                    continue; // no verified inverse — never pretend to recover; the record keeps its honest state.

                var plan = RebuildPlan(record);
                IReadOnlyDictionary<string, string?> current;
                try { current = await executor.CaptureStateAsync(plan, cancellationToken).ConfigureAwait(false); }
                catch (Exception ex)
                {
                    record.StateDetail = $"Recovery could not read current state: {ex.Message}";
                    await _store.SaveRollbackAsync(record, cancellationToken).ConfigureAwait(false);
                    await JournalAsync(record.Id, record.OperationKey, "Recovered", record.StateDetail, cancellationToken).ConfigureAwait(false);
                    touched.Add(record);
                    continue;
                }

                if (record.State == TransactionState.Registered)
                {
                    if (await executor.IsRevertedAsync(plan, record.BeforeState, current, cancellationToken).ConfigureAwait(false))
                    {
                        // Crashed before apply: nothing changed.
                        record.State = TransactionState.Interrupted;
                        record.StateDetail = "Operation was interrupted before apply; no system change was detected.";
                        await SaveRecoveredAsync(record, cancellationToken).ConfigureAwait(false);
                        touched.Add(record);
                    }
                    else if (await executor.IsAppliedAsync(plan, record.BeforeState, current, cancellationToken).ConfigureAwait(false))
                    {
                        // Crashed between apply and the Applied-save: complete the transaction.
                        record.State = TransactionState.Applied;
                        await _store.SaveRollbackAsync(record, cancellationToken).ConfigureAwait(false);
                        await JournalAsync(record.Id, record.OperationKey, "Recovered", "Apply detected after restart; resuming verification.", cancellationToken).ConfigureAwait(false);
                        touched.Add(record);
                        _ = await VerifyAfterApplyAsync(executor, plan, record, record.BeforeState, cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        // Partial apply: roll back to the captured original state.
                        await RollBackInterruptedAsync(executor, plan, record, cancellationToken).ConfigureAwait(false);
                        touched.Add(record);
                    }
                }
                else if (record.State == TransactionState.Applied)
                {
                    if (await executor.IsAppliedAsync(plan, record.BeforeState, current, cancellationToken).ConfigureAwait(false))
                    {
                        // Crashed before verification ran: resume it.
                        await JournalAsync(record.Id, record.OperationKey, "Recovered", "Verification interrupted after restart; resuming.", cancellationToken).ConfigureAwait(false);
                        touched.Add(record);
                        _ = await VerifyAfterApplyAsync(executor, plan, record, record.BeforeState, cancellationToken).ConfigureAwait(false);
                    }
                    else if (await executor.IsRevertedAsync(plan, record.BeforeState, current, cancellationToken).ConfigureAwait(false))
                    {
                        record.State = TransactionState.Reverted;
                        record.Applied = true;
                        record.AppliedAt ??= DateTimeOffset.UtcNow;
                        record.StateDetail = "Recovery found the system already back at the original recorded state; nothing needed to be undone.";
                        await SaveRecoveredAsync(record, cancellationToken).ConfigureAwait(false);
                        touched.Add(record);
                    }
                    else
                    {
                        record.State = TransactionState.Conflict;
                        record.Applied = false;
                        record.StateDetail = "External change detected while recovering an interrupted operation; refusing to overwrite it. "
                            + DescribeDiff(record.BeforeState, current);
                        await SaveRecoveredAsync(record, cancellationToken).ConfigureAwait(false);
                        touched.Add(record);
                    }
                }
                else // UndoRequested: the inverse was in flight when the process stopped.
                {
                    if (await executor.IsRevertedAsync(plan, record.BeforeState, current, cancellationToken).ConfigureAwait(false))
                    {
                        record.State = TransactionState.Reverted;
                        record.Applied = true;
                        record.AppliedAt ??= DateTimeOffset.UtcNow;
                        record.VerifiedAt ??= DateTimeOffset.UtcNow;
                        record.StateDetail = "Recovery found the system already back at the original recorded state.";
                        await SaveRecoveredAsync(record, cancellationToken).ConfigureAwait(false);
                        touched.Add(record);
                    }
                    else if (await executor.IsAppliedAsync(plan, record.BeforeState, current, cancellationToken).ConfigureAwait(false))
                    {
                        try { await executor.InvertAsync(plan, record.BeforeState, cancellationToken).ConfigureAwait(false); }
                        catch (Exception ex)
                        {
                            // The request stands; the inverse did not complete (same rule as UndoAsync).
                            record.StateDetail = $"Interrupted undo could not be completed during recovery: {ex.Message}";
                            await SaveRecoveredAsync(record, cancellationToken).ConfigureAwait(false);
                            touched.Add(record);
                            continue;
                        }
                        try
                        {
                            var after = await executor.CaptureStateAsync(plan, cancellationToken).ConfigureAwait(false);
                            if (await executor.IsRevertedAsync(plan, record.BeforeState, after, cancellationToken).ConfigureAwait(false))
                            {
                                record.State = TransactionState.Reverted;
                                record.Applied = true;
                                record.AppliedAt ??= DateTimeOffset.UtcNow;
                                record.VerifiedAt ??= DateTimeOffset.UtcNow;
                                record.StateDetail = "Interrupted undo completed and read-back verified during recovery.";
                            }
                            else
                            {
                                record.State = TransactionState.Failed;
                                record.Applied = false;
                                record.StateDetail = "Interrupted undo ran during recovery but read-back did not match the original state; manual attention required.";
                            }
                        }
                        catch (Exception ex)
                        {
                            record.State = TransactionState.Failed;
                            record.StateDetail = $"Interrupted undo applied during recovery but verification could not read state: {ex.Message}";
                        }
                        await SaveRecoveredAsync(record, cancellationToken).ConfigureAwait(false);
                        touched.Add(record);
                    }
                    else
                    {
                        record.State = TransactionState.Conflict;
                        record.Applied = false;
                        record.StateDetail = "External change detected while recovering an interrupted undo; refusing to overwrite it. "
                            + DescribeDiff(record.BeforeState, current);
                        await SaveRecoveredAsync(record, cancellationToken).ConfigureAwait(false);
                        touched.Add(record);
                    }
                }
            }
            return touched;
        }
        finally { _gate.Release(); }
    }

    private async Task SaveRecoveredAsync(RollbackRecord record, CancellationToken cancellationToken)
    {
        await _store.SaveRollbackAsync(record, cancellationToken).ConfigureAwait(false);
        await JournalAsync(record.Id, record.OperationKey, "Recovered", record.StateDetail, cancellationToken).ConfigureAwait(false);
    }

    private async Task RollBackInterruptedAsync(IOperationExecutor executor, OperationPlan plan, RollbackRecord record, CancellationToken cancellationToken)
    {
        var before = record.BeforeState!; // callers only reach here when BeforeState is present
        try
        {
            await executor.InvertAsync(plan, before, cancellationToken).ConfigureAwait(false);
            var check = await executor.CaptureStateAsync(plan, cancellationToken).ConfigureAwait(false);
            if (await executor.IsRevertedAsync(plan, before, check, cancellationToken).ConfigureAwait(false))
            {
                record.State = TransactionState.Reverted;
                record.Applied = true;
                record.AppliedAt ??= DateTimeOffset.UtcNow;
                record.StateDetail = "Interrupted operation was rolled back to the captured original state during recovery.";
            }
            else
            {
                record.State = TransactionState.Failed;
                record.StateDetail = "Recovery rolled back an interrupted operation but read-back did not match the original state; manual attention required.";
            }
        }
        catch (Exception ex)
        {
            record.State = TransactionState.Failed;
            record.StateDetail = $"Rollback of an interrupted operation failed during recovery: {ex.Message}";
        }
        await SaveRecoveredAsync(record, cancellationToken).ConfigureAwait(false);
    }

    private static OperationPlan RebuildPlan(RollbackRecord record) => new()
    {
        OperationKey = record.OperationKey,
        DisplayName = record.OperationKey,
        Risk = RiskLevel.Low,
        RequiredPrivilege = PrivilegeRequirement.StandardUser,
        Reversibility = Reversibility.Automatic,
        Parameters = record.RestoreParameters
    };

    public Task<IReadOnlyList<RollbackRecord>> GetRollbacksAsync(CancellationToken cancellationToken = default) =>
        _store.GetRollbacksAsync(cancellationToken);

    private async Task<RollbackRecord> RegisterCoreAsync(string recommendationId, OperationPlan plan, IReadOnlyDictionary<string, string?>? before, string? stateDetail, CancellationToken cancellationToken)
    {
        // For reversible operations we also create an OS restore point (best effort).
        string? rpId = null;
        bool rpCreated = false;
        try
        {
            rpId = await _platform.CreateRestorePointAsync($"System Guardian: {plan.DisplayName}", cancellationToken).ConfigureAwait(false);
            rpCreated = rpId is not null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Restore point creation failed; continuing with local rollback only.");
        }

        var record = new RollbackRecord
        {
            RecommendationId = recommendationId,
            OperationKey = plan.OperationKey,
            RestoreParameters = plan.Parameters,
            SystemRestorePointCreated = rpCreated,
            SystemRestorePointId = rpId,
            BeforeState = before,
            State = before is not null ? TransactionState.Registered : TransactionState.Irreversible,
            StateDetail = stateDetail
        };

        await _store.SaveRollbackAsync(record, cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Rollback registered {Id} for {Key} (restorePoint={Rp}, beforeState={Before}).", record.Id, plan.OperationKey, rpId, before is not null);
        await JournalAsync(record.Id, plan.OperationKey, "Registered", stateDetail, cancellationToken).ConfigureAwait(false);
        return record;
    }

    private async Task<OperationResult> RefuseAsync(OperationPlan plan, string? approvalId, string message, CancellationToken cancellationToken)
    {
        await JournalAsync($"refused-{Guid.NewGuid():N}", plan.OperationKey, "Refused", message, cancellationToken).ConfigureAwait(false);
        _logger.LogWarning("Journaled execution refused for {Key}: {Message}", plan.OperationKey, message);
        return OperationResult.Fail(message);
    }

    private async Task JournalAsync(string txId, string operationKey, string eventName, string? detail, CancellationToken cancellationToken)
    {
        if (_journal is null) return;
        try
        {
            await _journal.AppendAsync(txId, operationKey, eventName, detail, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // The durable rollback record is the source of truth; a journal write
            // failure must not corrupt an in-flight operation, but must be loud.
            _logger.LogWarning(ex, "Transaction journal write failed for {Tx} {Event}.", txId, eventName);
        }
    }

    private static string DescribeDiff(IReadOnlyDictionary<string, string?> expected, IReadOnlyDictionary<string, string?> actual)
    {
        var parts = new List<string>();
        foreach (var (key, value) in expected)
        {
            if (!actual.TryGetValue(key, out var found))
                parts.Add($"{key}: was '{value ?? "<absent>"}', now missing");
            else if (!string.Equals(value, found, StringComparison.Ordinal))
                parts.Add($"{key}: was '{value ?? "<absent>"}', now '{found ?? "<absent>"}'");
        }
        foreach (var (key, found) in actual)
        {
            if (!expected.ContainsKey(key))
                parts.Add($"{key}: not in original snapshot, now '{found ?? "<absent>"}'");
        }
        return parts.Count == 0 ? "no observable difference" : string.Join("; ", parts);
    }
}
