using SystemGuardian.Core.Models;

namespace SystemGuardian.Core.Safety;

/// <summary>Outcome of a safety evaluation.</summary>
public enum SafetyDecision
{
    Allowed,
    RequiresApproval,
    RequiresElevation,
    Denied
}

/// <summary>A verdict returned by the <see cref="SafetyEngine"/> for a proposed action.</summary>
public sealed record SafetyVerdict(
    SafetyDecision Decision,
    RiskLevel Risk,
    IReadOnlyList<string> Reasons,
    bool Reversible)
{
    public bool IsDenied => Decision == SafetyDecision.Denied;
    public bool RequiresUserConsent => Decision is SafetyDecision.RequiresApproval or SafetyDecision.RequiresElevation or SafetyDecision.Denied;
}

/// <summary>
/// Pure, testable classifier that maps an operation's attributes to a risk level
/// when the caller has not supplied one. Used as a fallback / second opinion.
/// </summary>
public static class RiskClassifier
{
    public static RiskLevel Classify(string operationKey, bool reversible, bool elevated, string? scope)
    {
        if (SafetyPolicy.ForbiddenOperationKeys.Contains(operationKey))
            return RiskLevel.Critical;

        if (SafetyPolicy.IsProtectedComponent(scope))
            return RiskLevel.Critical;

        return (elevated, reversible) switch
        {
            (_, false) when elevated => RiskLevel.High,
            (true, true) => RiskLevel.Medium,
            (false, false) => RiskLevel.Medium,
            _ => RiskLevel.Low
        };
    }
}
