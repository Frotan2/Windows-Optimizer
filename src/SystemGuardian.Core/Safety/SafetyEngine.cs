using SystemGuardian.Core.Models;
using Microsoft.Extensions.Logging;

namespace SystemGuardian.Core.Safety;

/// <summary>
/// The single gatekeeper for every mutating operation. No subsystem performs a
/// privileged or destructive change without passing <see cref="Evaluate(OperationPlan, ProtectionList?, bool)"/>.
/// </summary>
public sealed class SafetyEngine
{
    private readonly ILogger<SafetyEngine> _logger;
    private readonly object _lock = new();

    public SafetyEngine(ILogger<SafetyEngine> logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Evaluate an operation plan. Always returns <see cref="SafetyDecision.Denied"/>
    /// for forbidden keys, protected components, or non-reversible critical actions.
    /// </summary>
    public SafetyVerdict Evaluate(OperationPlan plan, ProtectionList? protection = null, bool dryRun = false)
    {
        if (plan is null) throw new ArgumentNullException(nameof(plan));
        var reasons = new List<string>();

        // 1) Categorically forbidden operations.
        if (SafetyPolicy.ForbiddenOperationKeys.Contains(plan.OperationKey))
        {
            reasons.Add($"Operation '{plan.OperationKey}' is prohibited by the safety policy.");
            return Denied(plan, reasons);
        }

        // 2) Protected system components referenced by any parameter. Name-like
        //    values are lists ("A;B,C") — split them so one protected token in a
        //    list cannot slip through an exact-match check on the whole string.
        foreach (var (key, value) in plan.Parameters)
        {
            if (key.Contains("name", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var token in SplitNameList(value))
                {
                    if (SafetyPolicy.IsProtectedComponent(token))
                    {
                        reasons.Add($"Target '{token}' is a protected system component and cannot be modified.");
                        return Denied(plan, reasons);
                    }
                    if (protection is not null && protection.IsProtected(token))
                    {
                        reasons.Add($"Target '{token}' is on the user's protected list.");
                        return Denied(plan, reasons);
                    }
                }
            }

            if (key.Contains("registry", StringComparison.OrdinalIgnoreCase)
                && SafetyPolicy.IsProtectedRegistryPath(value))
            {
                reasons.Add($"Registry path '{value}' is protected by the safety policy.");
                return Denied(plan, reasons);
            }

            if (key.Contains("path", StringComparison.OrdinalIgnoreCase)
                && SafetyPolicy.IsProtectedDirectory(value.TrimEnd('\\', '/')))
            {
                reasons.Add($"Path '{value}' is within a protected user directory.");
                return Denied(plan, reasons);
            }
        }

        // 3) User protection lists for non-name parameters (whole values).
        if (protection is not null)
        {
            foreach (var (key, value) in plan.Parameters)
            {
                if (key.Contains("name", StringComparison.OrdinalIgnoreCase)) continue; // already token-checked above
                if (protection.IsProtected(value))
                {
                    reasons.Add($"Target '{value}' is on the user's protected list.");
                    return Denied(plan, reasons);
                }
            }
        }

        // 4) Dry-run previews are always allowed to be *simulated* (never executed).
        if (dryRun)
        {
            reasons.Add("Dry-run preview: no changes will be made.");
            return new SafetyVerdict(SafetyDecision.Allowed, plan.Risk, reasons, plan.Reversibility == Reversibility.Automatic);
        }

        // 5) Risk-based gating.
        var reversible = plan.Reversibility == Reversibility.Automatic || plan.Reversibility == Reversibility.Manual;
        switch (plan.Risk)
        {
            case RiskLevel.Critical:
                if (!reversible)
                {
                    reasons.Add("Critical and non-reversible operations require explicit owner approval and a verified rollback.");
                    return Denied(plan, reasons);
                }
                reasons.Add("Critical operation requires elevation and explicit approval.");
                return new SafetyVerdict(SafetyDecision.RequiresElevation, plan.Risk, reasons, reversible);

            case RiskLevel.High:
                reasons.Add("High-risk operation requires elevation and explicit approval.");
                return new SafetyVerdict(SafetyDecision.RequiresElevation, plan.Risk, reasons, reversible);

            case RiskLevel.Medium:
                reasons.Add("Medium-risk operation requires explicit approval.");
                return new SafetyVerdict(SafetyDecision.RequiresApproval, plan.Risk, reasons, reversible);

            case RiskLevel.Low:
            case RiskLevel.None:
                if (plan.RequiredPrivilege == PrivilegeRequirement.Elevated)
                {
                    reasons.Add("Elevated operation requires approval.");
                    return new SafetyVerdict(SafetyDecision.RequiresElevation, plan.Risk, reasons, reversible);
                }
                reasons.Add("Low-risk operation permitted.");
                return new SafetyVerdict(SafetyDecision.Allowed, plan.Risk, reasons, reversible);

            default:
                reasons.Add("Unrecognized risk level; defaulting to denied.");
                return Denied(plan, reasons);
        }
    }

    /// <summary>Evaluate a recommendation's proposed action (if any).</summary>
    public SafetyVerdict Evaluate(Recommendation recommendation, ProtectionList? protection = null)
    {
        if (recommendation.ProposedAction is { } plan)
            return Evaluate(plan, protection);
        return new SafetyVerdict(SafetyDecision.Allowed, RiskLevel.None,
            new[] { "Recommendation has no mutating action." }, true);
    }

    /// <summary>True if the scope string references a protected component.</summary>
    public bool TouchesProtectedComponent(string? scope) => SafetyPolicy.IsProtectedComponent(scope);

    private SafetyVerdict Denied(OperationPlan plan, List<string> reasons)
    {
        _logger.LogWarning("Operation {Key} denied by safety engine: {Reasons}", plan.OperationKey, string.Join("; ", reasons));
        return new SafetyVerdict(SafetyDecision.Denied, RiskLevel.Critical, reasons, false);
    }

    /// <summary>Split a name-list parameter on ';' and ',' (trimmed, empty entries dropped).</summary>
    private static IEnumerable<string> SplitNameList(string? value) =>
        (value ?? string.Empty).Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
