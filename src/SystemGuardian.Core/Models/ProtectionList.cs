namespace SystemGuardian.Core.Models;

/// <summary>
/// Items the user has explicitly protected from optimization. The safety engine
/// refuses any operation that touches a protected entry.
/// </summary>
public sealed record ProtectionList
{
    // HashSet<string> (not IReadOnlySet<string>): System.Text.Json on .NET 8
    // cannot deserialize into IReadOnlySet<T>, and these lists round-trip
    // through the SQLite settings store.
    public HashSet<string> AppNames { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> ProcessNames { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> ServiceNames { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> FolderPaths { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> DevEnvironments { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Returns true if the given identifier is protected in any dimension.</summary>
    public bool IsProtected(string? value, StringComparison comparison = StringComparison.OrdinalIgnoreCase)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        return AppNames.Any(x => x.Equals(value, comparison))
            || ProcessNames.Any(x => x.Equals(value, comparison))
            || ServiceNames.Any(x => x.Equals(value, comparison))
            || DevEnvironments.Any(x => x.Equals(value, comparison));
    }
}
