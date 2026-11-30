using SystemGuardian.Core.Models;
using SystemGuardian.Core.Recovery;

namespace SystemGuardian.Core.Platform.Windows;

/// <summary>
/// Verified inverse for "SetPowerPlan": applies only the two existing standard
/// plans (balanced / high performance) through <see cref="IPowerPlans"/> and
/// verifies by read-back that the active GUID matches the target. State is a
/// single "active" → plan GUID pair; invert switches back to the captured GUID.
/// </summary>
public sealed class PowerPlanExecutor : IOperationExecutor
{
    private readonly IPowerPlans _plans;

    public PowerPlanExecutor() : this(new NativePowerPlans()) { }

    internal PowerPlanExecutor(IPowerPlans plans) =>
        _plans = plans ?? throw new ArgumentNullException(nameof(plans));

    public string OperationKey => "SetPowerPlan";

    public Task<IReadOnlyDictionary<string, string?>> CaptureStateAsync(OperationPlan plan, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyDictionary<string, string?>>(
            new Dictionary<string, string?> { ["active"] = _plans.Current().ToString() });

    public Task ApplyAsync(OperationPlan plan, CancellationToken cancellationToken = default)
    {
        var target = TargetOf(plan);
        _plans.Set(target);
        var actual = _plans.Current();
        if (actual != target)
            throw new InvalidOperationException($"Power plan switch did not verify: expected {target}, active is {actual}.");
        return Task.CompletedTask;
    }

    public Task InvertAsync(OperationPlan plan, IReadOnlyDictionary<string, string?> beforeState, CancellationToken cancellationToken = default)
    {
        if (!beforeState.TryGetValue("active", out var raw) || !Guid.TryParse(raw, out var previous))
            throw new InvalidOperationException("Captured power-plan state is missing or malformed; nothing was changed back.");
        if (_plans.Current() == previous) return Task.CompletedTask;
        _plans.Set(previous);
        var actual = _plans.Current();
        if (actual != previous)
            throw new InvalidOperationException($"Power plan restore did not verify: expected {previous}, active is {actual}.");
        return Task.CompletedTask;
    }

    public Task<bool> IsAppliedAsync(OperationPlan plan, IReadOnlyDictionary<string, string?> before, IReadOnlyDictionary<string, string?> current, CancellationToken cancellationToken = default)
    {
        if (!current.TryGetValue("active", out var raw) || !Guid.TryParse(raw, out var active))
            return Task.FromResult(false);
        return Task.FromResult(active == TargetOf(plan));
    }

    public Task<bool> IsRevertedAsync(OperationPlan plan, IReadOnlyDictionary<string, string?> before, IReadOnlyDictionary<string, string?> current, CancellationToken cancellationToken = default)
    {
        if (!current.TryGetValue("active", out var raw) || !Guid.TryParse(raw, out var active)) return Task.FromResult(false);
        if (!before.TryGetValue("active", out var prevRaw) || !Guid.TryParse(prevRaw, out var prev)) return Task.FromResult(false);
        return Task.FromResult(active == prev);
    }

    private static Guid TargetOf(OperationPlan plan)
    {
        var name = plan.Parameters.GetValueOrDefault("plan", string.Empty).Trim();
        return name.ToLowerInvariant() switch
        {
            "balanced" => PowerPlanManager.Balanced,
            "high performance" => PowerPlanManager.HighPerformance,
            _ => throw new InvalidOperationException($"Unknown power plan '{name}'; only existing standard plans can be selected.")
        };
    }
}
