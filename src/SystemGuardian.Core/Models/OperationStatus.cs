namespace SystemGuardian.Core.Models;

/// <summary>Lifecycle status of a recommendation or operation.</summary>
public enum OperationStatus
{
    Proposed,
    Approved,
    InProgress,
    Completed,
    Failed,
    RolledBack,
    Dismissed,
    Deferred
}
