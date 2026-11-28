namespace SystemGuardian.Core.Models;

/// <summary>
/// Items the user has explicitly protected from optimization. The safety engine
/// refuses any operation that touches a protected entry.
/// </summary>
public sealed record ProtectionList
{
    public IReadOnlySet<string> AppNames { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    public IReadOnlySet<string> ProcessNames { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    public IReadOnlySet<string> ServiceNames { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    public IReadOnlySet<string> FolderPaths { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    public IReadOnlySet<string> DevEnvironments { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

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
