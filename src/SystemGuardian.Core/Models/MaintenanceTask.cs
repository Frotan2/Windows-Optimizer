namespace SystemGuardian.Core.Models;

/// <summary>A scheduled or on-demand maintenance job the agent can run.</summary>
public sealed record MaintenanceTask(
    string Id,
    string Name,
    string Description,
    RiskLevel Risk,
    bool Reversible,
    bool RequiresElevation,
    IReadOnlyList<string> DependsOn,
    Func<CancellationToken, Task<OperationResult>>? Execute)
{
    /// <summary>Execute is not serialized; only metadata travels across the boundary.</summary>
    public MaintenanceTaskDescriptor ToDescriptor() => new(Id, Name, Description, Risk, Reversible, RequiresElevation, DependsOn);
}

/// <summary>Serializable description of a maintenance task (no delegate).</summary>
public sealed record MaintenanceTaskDescriptor(
    string Id, string Name, string Description, RiskLevel Risk, bool Reversible, bool RequiresElevation, IReadOnlyList<string> DependsOn);

/// <summary>Outcome of executing an operation or maintenance task.</summary>
public sealed record OperationResult(
    bool Success,
    string? Message,
    IReadOnlyList<RollbackRecord>? Rollbacks = null,
    IReadOnlyDictionary<string, string>? Metrics = null)
{
    public static OperationResult Ok(string? message = null, IReadOnlyDictionary<string, string>? metrics = null) => new(true, message, null, metrics);
    public static OperationResult Fail(string message) => new(false, message);
}
