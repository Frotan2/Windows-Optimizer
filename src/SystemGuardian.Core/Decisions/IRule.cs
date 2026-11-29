using SystemGuardian.Core.Abstractions;
using SystemGuardian.Core.Models;

namespace SystemGuardian.Core.Decisions;

/// <summary>
/// A single decision rule. Rules are small, testable, and produce zero or more
/// recommendations from a snapshot. They never mutate system state.
/// </summary>
public interface IRule
{
    string Id { get; }
    RecommendationCategory Category { get; }
    IReadOnlyList<Recommendation> Evaluate(SystemSnapshot snapshot, ProtectionList protection);
}
