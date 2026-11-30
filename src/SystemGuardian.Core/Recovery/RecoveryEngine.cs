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
        var plan = new OperationPlan
        {
            OperationKey = record.OperationKey,
            DisplayName = record.OperationKey,
            Risk = RiskLevel.Low,
            RequiredPrivilege = PrivilegeRequirement.StandardUser,
            Reversibility = Reversibility.Automatic,
            Parameters = record.RestoreParameters
        };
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
