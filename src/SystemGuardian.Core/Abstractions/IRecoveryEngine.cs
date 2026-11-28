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

    Task<IReadOnlyList<RollbackRecord>> GetRollbacksAsync(CancellationToken cancellationToken = default);
}
