using SystemGuardian.Core.Models;

namespace SystemGuardian.Core.Abstractions;

/// <summary>Creates rollback records and (where supported) system restore points.</summary>
public interface IRecoveryEngine
{
    /// <summary>Register a rollback plan before executing a change.</summary>
    Task<RollbackRecord> RegisterRollbackAsync(string recommendationId, OperationPlan plan, CancellationToken cancellationToken = default);

    /// <summary>Create a system restore point (no-op where unsupported).</summary>
    Task<string?> CreateRestorePointAsync(string description, CancellationToken cancellationToken = default);

    /// <summary>Undo a previously registered rollback.</summary>
    Task<OperationResult> UndoAsync(RollbackRecord record, CancellationToken cancellationToken = default);

    /// <summary>
    /// Safety-gated, journaled execution: refuses anything without a registered
    /// verified inverse, captures before/after state, applies, verifies by
    /// read-back, and auto-rolls-back when verification fails.
    /// </summary>
    Task<OperationResult> ExecuteJournaledAsync(OperationPlan plan, string? approvalId, bool confirmedByUser, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reconcile transactions interrupted by a crash or restart (idempotent).
    /// Returns the records whose state was updated; records without a verified
    /// inverse are never claimed as recovered.
    /// </summary>
    Task<IReadOnlyList<RollbackRecord>> RecoverInterruptedAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<RollbackRecord>> GetRollbacksAsync(CancellationToken cancellationToken = default);
}
