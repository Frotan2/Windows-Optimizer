using SystemGuardian.Core.Models;

namespace SystemGuardian.PrivilegeBroker;

/// <summary>
/// A signed, allow-listed request envelope sent from the UI/Service to the
/// elevated broker. The broker never executes anything not described here, and it
/// re-validates against <see cref="SystemGuardian.Core.Safety.SafetyEngine"/>.
/// </summary>
public sealed record RequestEnvelope(
    OperationPlan Plan,
    string ApprovalId,
    string Nonce,
    DateTimeOffset Timestamp,
    string Signature)
{
    /// <summary>Canonical string signed by the caller (signature excluded).</summary>
    public string Canonical() =>
        System.Text.Json.JsonSerializer.Serialize(new { Plan, ApprovalId, Nonce, Timestamp });
}
