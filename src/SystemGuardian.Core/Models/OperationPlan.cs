namespace SystemGuardian.Core.Models;

/// <summary>
/// A typed, parameterized plan for a mutating operation. The privilege broker
/// only ever executes operations described by a catalog entry plus these
/// validated parameters — never a free-form command string.
/// </summary>
public sealed record OperationPlan
{
    /// <summary>Catalog key understood by the privilege broker (allow-listed).</summary>
    public string OperationKey { get; init; } = string.Empty;

    /// <summary>Human label for UI and audit.</summary>
    public string DisplayName { get; init; } = string.Empty;

    /// <summary>Risk of executing this plan.</summary>
    public RiskLevel Risk { get; init; }

    /// <summary>Privilege required to perform the operation.</summary>
    public PrivilegeRequirement RequiredPrivilege { get; init; } = PrivilegeRequirement.StandardUser;

    /// <summary>Validated, non-arbitrary parameters passed to the broker.</summary>
    public IReadOnlyDictionary<string, string> Parameters { get; init; } = new Dictionary<string, string>();

    /// <summary>Whether this plan can be simulated without side effects.</summary>
    public bool SupportsDryRun { get; init; } = true;

    /// <summary>How easily the change can be undone (used by the safety engine).</summary>
    public Reversibility Reversibility { get; init; } = Reversibility.Automatic;
}

/// <summary>Privilege needed to carry out an operation.</summary>
public enum PrivilegeRequirement
{
    StandardUser,
    Elevated
}
