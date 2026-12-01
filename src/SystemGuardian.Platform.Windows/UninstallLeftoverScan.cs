using SystemGuardian.Core.Models;

namespace SystemGuardian.Core.Platform.Windows;

/// <summary>
/// Advisory detection of program folders that no installed application claims.
/// Purely read-only and heuristic: a hit is a review hint, never proof that a
/// folder is disposable — shared components and manual installs are expected
/// false positives, so results are labelled for manual review only.
/// </summary>
public static class UninstallLeftoverScan
{
    private static readonly HashSet<string> SkipFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Common Files", "Microsoft", "WindowsApps", "Windows Defender",
        "WindowsPowerShell", "dotnet", "InstallShield Installation Information",
        "Uninstall Information", "Reference Assemblies", "Microsoft.NET",
        "modifiableapps", "Windows Mail", "Windows Photo Viewer",
        "Windows Sidebar", "Windows NT", "Microsoft Update Health Tools"
    };

    public static IReadOnlyList<string> Find(IEnumerable<AppInventoryItem> installedApps, params string[] roots)
    {
        var claimed = installedApps
            .Select(a => Normalize(a.DisplayName))
            .Where(n => n.Length >= 3)
            .ToList();

        var hits = new List<string>();
        foreach (var root in roots.Where(Directory.Exists))
        {
            IEnumerable<string> dirs;
            try { dirs = Directory.EnumerateDirectories(root); }
            catch { continue; }
            foreach (var dir in dirs)
            {
                var name = Path.GetFileName(dir);
                if (SkipFolders.Contains(name)) continue;
                var n = Normalize(name);
                if (n.Length < 3) continue;
                if (claimed.Any(c => c.Contains(n, StringComparison.Ordinal) || n.Contains(c, StringComparison.Ordinal)))
                    continue;
                hits.Add(dir);
            }
        }
        hits.Sort(StringComparer.OrdinalIgnoreCase);
        return hits;
    }

    private static string Normalize(string value) =>
        new(value.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
}
