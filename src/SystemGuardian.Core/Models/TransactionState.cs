namespace SystemGuardian.Core.Models;

/// <summary>
/// Lifecycle of a journaled transaction. <see cref="Registered"/> is the default
/// (0) so records written before this enum existed deserialize unchanged.
/// </summary>
public enum TransactionState
{
    /// <summary>Rollback record captured; the operation has not been applied yet.</summary>
    Registered,

    /// <summary>The operation was applied (inverse may still be unverified).</summary>
    Applied,

    /// <summary>Post-apply read-back matched the intended state.</summary>
    Verified,

    /// <summary>An undo was requested; the inverse has not completed.</summary>
    UndoRequested,

    /// <summary>The inverse ran and read-back matched the original captured state.</summary>
    Reverted,

    /// <summary>External change detected; automatic rollback refused to avoid overwriting it.</summary>
    Conflict,

    /// <summary>Apply or inverse failed; see StateDetail for the honest reason.</summary>
    Failed,

    /// <summary>No verified inverse is available for this record in this build.</summary>
    Irreversible,

    /// <summary>The process was interrupted before the operation applied; recovery confirmed no system change.</summary>
    Interrupted
}
