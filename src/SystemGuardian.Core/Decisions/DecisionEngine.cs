using SystemGuardian.Core.Abstractions;
using SystemGuardian.Core.Models;
using Microsoft.Extensions.Logging;

namespace SystemGuardian.Core.Decisions;

/// <summary>
/// Context-aware recommendation engine. It runs a catalog of rules against a
/// snapshot and returns fully explained, de-duplicated recommendations. It never
/// mutates system state.
/// </summary>
public sealed class DecisionEngine : IDecisionEngine
{
    private readonly IEnumerable<IRule> _rules;
    private readonly ILogger<DecisionEngine> _logger;

    public DecisionEngine(IEnumerable<IRule> rules, ILogger<DecisionEngine> logger)
    {
        _rules = rules ?? throw new ArgumentNullException(nameof(rules));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public Task<IReadOnlyList<Recommendation>> AnalyzeAsync(SystemSnapshot snapshot, ProtectionList protection, CancellationToken cancellationToken = default)
    {
        if (snapshot is null) throw new ArgumentNullException(nameof(snapshot));
        protection ??= new ProtectionList();

        var results = new List<Recommendation>();
        foreach (var rule in _rules)
        {
            try
            {
                var recs = rule.Evaluate(snapshot, protection);
                if (recs is { Count: > 0 })
                {
                    results.AddRange(recs);
                    _logger.LogDebug("Rule {Rule} produced {Count} recommendation(s).", rule.Id, recs.Count);
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                // A faulty rule must never break the whole analysis.
                _logger.LogWarning(ex, "Rule {Rule} failed; skipped.", rule.Id);
            }
        }

        // De-duplicate by title to avoid duplicate cards in the UI.
        var deduped = results
            .GroupBy(r => r.Title, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(r => r.Confidence).First())
            .OrderByDescending(r => r.Risk)
            .ThenBy(r => r.Category.ToString())
            .ToList();

        _logger.LogInformation("Analysis produced {Count} recommendation(s) from {Rules} rules.", deduped.Count, _rules.Count());
        return Task.FromResult<IReadOnlyList<Recommendation>>(deduped);
    }

    /// <summary>The built-in rule catalog used when no DI rules are supplied.</summary>
    public static IReadOnlyList<IRule> DefaultRules() => new IRule[]
    {
        new StartupImpactRule(),
        new RedundantAppRule(),
        new StorageWasteRule(),
        new MemoryPressureRule(),
        new StartupReviewRule(),
        new ResourceHogRule(),
        new BatteryRule(),
        new GpuPressureRule(),
        new ThermalRule(),
        new ProjectActivityRule()
    };
}
