namespace SystemGuardian.Core.Models;

/// <summary>
/// A tamper-evident, recoverable record of a state change. Created before a
/// destructive operation executes so the change can be undone.
/// </summary>
public sealed record RollbackRecord
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string RecommendationId { get; init; } = string.Empty;
    public string OperationKey { get; init; } = string.Empty;
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>Parameters needed to undo the change (e.g. previous value).</summary>
    public IReadOnlyDictionary<string, string> RestoreParameters { get; init; } = new Dictionary<string, string>();

    /// <summary>Whether an OS-level restore point was also created.</summary>
    public bool SystemRestorePointCreated { get; init; }

    public string? SystemRestorePointId { get; init; }
    public bool Applied { get; set; }
    public DateTimeOffset? AppliedAt { get; set; }

    /// <summary>
    /// When an undo was requested. Set is explicit and distinct from <see cref="Applied"/>:
    /// requesting an undo records intent for audit; whether state was actually
    /// reversed is reported by <see cref="State"/> (Reverted only after read-back
    /// verification) and <see cref="Applied"/>.
    /// </summary>
    public DateTimeOffset? UndoRequestedAt { get; set; }

    /// <summary>Transaction lifecycle state. Registered (0) is the default for records written before this field existed.</summary>
    public TransactionState State { get; set; } = TransactionState.Registered;

    /// <summary>Observable state captured immediately before the change (executor-backed records only).</summary>
    public IReadOnlyDictionary<string, string?>? BeforeState { get; set; }

    /// <summary>Observable state captured after the change (verified records only).</summary>
    public IReadOnlyDictionary<string, string?>? AfterState { get; set; }

    /// <summary>Honest, operator-facing detail for Failed/Conflict/Irreversible states.</summary>
    public string? StateDetail { get; set; }

    /// <summary>When post-apply read-back verification passed.</summary>
    public DateTimeOffset? VerifiedAt { get; set; }

    /// <summary>Short display id (first 8 chars). Get-only: STJ serializes it but ignores it on deserialize.</summary>
    public string ShortId => Id.Length > 8 ? Id[..8] : Id;
}
