namespace SystemGuardian.Core.Models;

/// <summary>
/// A single, fully explained recommendation. The engine never emits a
/// recommendation without the fields required for user trust and safe action.
/// </summary>
public sealed record Recommendation
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public RecommendationCategory Category { get; init; }
    public string Title { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;

    /// <summary>Why this was surfaced (human readable).</summary>
    public string Reason { get; init; } = string.Empty;

    /// <summary>Concrete measured/estimated evidence supporting the claim.</summary>
    public IReadOnlyList<string> Evidence { get; init; } = Array.Empty<string>();

    /// <summary>What the user can expect, expressed honestly (no guarantees).</summary>
    public string ExpectedBenefit { get; init; } = string.Empty;

    /// <summary>Root cause and its actual impact, with live evidence values.</summary>
    public string ActualImpact { get; init; } = string.Empty;

    /// <summary>How the improvement will be verified after the action.</summary>
    public string MeasurableOutcome { get; init; } = string.Empty;

    public RiskLevel Risk { get; init; }
    public ConfidenceLevel Confidence { get; init; }
    public Reversibility Reversibility { get; init; }

    /// <summary>Other items this depends on or that depend on it.</summary>
    public IReadOnlyList<string> Dependencies { get; init; } = Array.Empty<string>();

    /// <summary>The operation the agent would perform if approved.</summary>
    public OperationPlan? ProposedAction { get; init; }

    /// <summary>A safer alternative offered before any destructive step.</summary>
    public string? SafeAlternative { get; init; }

    public OperationStatus Status { get; set; } = OperationStatus.Proposed;
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ResolvedAt { get; set; }

    /// <summary>Items (apps/processes/services) that must be protected from this action.</summary>
    public IReadOnlyList<string> ProtectedScope { get; init; } = Array.Empty<string>();
}
