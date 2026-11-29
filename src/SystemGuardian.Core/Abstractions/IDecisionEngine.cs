using SystemGuardian.Core.Models;

namespace SystemGuardian.Core.Abstractions;

/// <summary>Turns a system snapshot into explained, safe recommendations.</summary>
public interface IDecisionEngine
{
    Task<IReadOnlyList<Recommendation>> AnalyzeAsync(SystemSnapshot snapshot, ProtectionList protection, CancellationToken cancellationToken = default);
}
