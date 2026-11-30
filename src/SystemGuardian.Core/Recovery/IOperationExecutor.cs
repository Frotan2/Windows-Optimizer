using SystemGuardian.Core.Models;

namespace SystemGuardian.Core.Recovery;

/// <summary>
/// A verified inverse operation for one allow-listed <see cref="OperationPlan.OperationKey"/>.
/// Implementations capture observable state before a change, apply it, invert it,
/// and answer whether the live state matches a captured snapshot. The engine never
/// claims a reversal happened unless these checks pass.
/// </summary>
public interface IOperationExecutor
{
    /// <summary>Catalog key this executor handles (e.g. "SetPowerPlan").</summary>
    string OperationKey { get; }

    /// <summary>Capture the observable state this operation would change.</summary>
    Task<IReadOnlyDictionary<string, string?>> CaptureStateAsync(OperationPlan plan, CancellationToken cancellationToken = default);

    /// <summary>Apply the change. Must throw if the change could not be made and verified.</summary>
    Task ApplyAsync(OperationPlan plan, CancellationToken cancellationToken = default);

    /// <summary>
    /// Restore <paramref name="beforeState"/> exactly. Must throw if the original
    /// state cannot be restored and read back — never report success it cannot verify.
    /// </summary>
    Task InvertAsync(OperationPlan plan, IReadOnlyDictionary<string, string?> beforeState, CancellationToken cancellationToken = default);

    /// <summary>
    /// True when <paramref name="current"/> reflects a successful application of
    /// <paramref name="plan"/> given <paramref name="before"/>. Default: the state
    /// simply differs from the before snapshot (executors with idempotent semantics
    /// override this).
    /// </summary>
    Task<bool> IsAppliedAsync(OperationPlan plan, IReadOnlyDictionary<string, string?> before, IReadOnlyDictionary<string, string?> current, CancellationToken cancellationToken = default) =>
        Task.FromResult(!StatesEqual(before, current));

    /// <summary>
    /// True when <paramref name="current"/> matches the original captured state
    /// (i.e. the change has been reverted). Default: every key in
    /// <paramref name="before"/> is present in <paramref name="current"/> with the
    /// same value (subset equality — extra keys added externally are tolerated).
    /// </summary>
    Task<bool> IsRevertedAsync(OperationPlan plan, IReadOnlyDictionary<string, string?> before, IReadOnlyDictionary<string, string?> current, CancellationToken cancellationToken = default) =>
        Task.FromResult(IsSubsetEqual(before, current));

    /// <summary>Exact key/value equality of two state snapshots.</summary>
    static bool StatesEqual(IReadOnlyDictionary<string, string?>? a, IReadOnlyDictionary<string, string?>? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;
        if (a.Count != b.Count) return false;
        foreach (var (key, value) in a)
        {
            if (!b.TryGetValue(key, out var other) || !string.Equals(value, other, StringComparison.Ordinal))
                return false;
        }
        return true;
    }

    /// <summary>True when every entry of <paramref name="expected"/> appears in <paramref name="actual"/> with the same value.</summary>
    static bool IsSubsetEqual(IReadOnlyDictionary<string, string?> expected, IReadOnlyDictionary<string, string?> actual)
    {
        foreach (var (key, value) in expected)
        {
            if (!actual.TryGetValue(key, out var other) || !string.Equals(value, other, StringComparison.Ordinal))
                return false;
        }
        return true;
    }
}
