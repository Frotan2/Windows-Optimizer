using SystemGuardian.Core.Models;

namespace SystemGuardian.Core.Abstractions;

/// <summary>
/// A narrow, elevated executor. The desktop app and service talk to this over a
/// secured channel; it only performs allow-listed, parameterized operations.
/// </summary>
public interface IPrivilegeBroker
{
    /// <summary>Validate a plan without executing (dry-run semantics).</summary>
    Task<BrokerValidation> ValidateAsync(OperationPlan plan, CancellationToken cancellationToken = default);

    /// <summary>Execute an approved, validated plan.</summary>
    Task<OperationResult> ExecuteAsync(OperationPlan plan, string approvalId, CancellationToken cancellationToken = default);
}

/// <summary>Result of validating a request against the broker's allow-list.</summary>
public sealed record BrokerValidation(bool Allowed, IReadOnlyList<string> Reasons, RiskLevel Risk);
