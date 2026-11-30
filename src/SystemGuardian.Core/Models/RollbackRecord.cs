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
    /// this build does not implement verified inverse operations, so requesting an undo
    /// records intent for audit but does not by itself reverse system state.
    /// </summary>
    public DateTimeOffset? UndoRequestedAt { get; set; }
}
