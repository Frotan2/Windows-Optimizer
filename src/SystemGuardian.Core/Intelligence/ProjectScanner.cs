using SystemGuardian.Core.Models;

namespace SystemGuardian.Core.Intelligence;

/// <summary>
/// Lightweight, bounded, read-only detector of user projects. Feeds
/// <c>SystemSnapshot.Projects</c> so decisions can weigh storage pressure
/// against recently-active work without ever touching project contents.
/// Deep on-demand analysis lives in DiskIntelligence (Platform.Windows).
/// </summary>
public static class ProjectScanner
{
    private static readonly string[] Roots =
    {
        "Desktop", "Documents", "source", "repos", "GitHub", "projects", "dev", "code", "src"
    };

    private static readonly HashSet<string> SkipDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", "bin", "obj", ".vs", ".idea", ".cache", ".npm", ".nuget",
        "AppData", "Downloads", "Music", "Pictures", "Videos", "OneDrive", "CrossDevice", "Dropbox", "iCloudDrive"
    };

    private static readonly string[] Markers = { ".git", ".sln", ".csproj", "package.json", "pyproject.toml", "Cargo.toml" };

    private const int MaxDepth = 3;
    private const int MaxProjects = 64;
    private static readonly TimeSpan ActivityWindow = TimeSpan.FromDays(7);

    /// <summary>
    /// Scans the known project roots under <paramref name="userProfileRoot"/>
    /// (defaults to the current user's profile). Read-only; per-project failures
    /// are isolated; bounded by depth and project count.
    /// </summary>
    public static IReadOnlyList<ProjectInfo> Scan(
        string? userProfileRoot = null,
        DateTimeOffset? now = null,
        CancellationToken cancellationToken = default)
    {
        var root = userProfileRoot ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            return Array.Empty<ProjectInfo>();

        var stamp = now ?? DateTimeOffset.UtcNow;
        var results = new List<ProjectInfo>();

        foreach (var name in Roots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var start = Path.Combine(root, name);
            if (!Directory.Exists(start)) continue;
            Walk(start, 1, stamp, results, cancellationToken);
            if (results.Count >= MaxProjects) break;
        }

        return results;
    }

    private static void Walk(string dir, int depth, DateTimeOffset stamp,
        List<ProjectInfo> results, CancellationToken ct)
    {
        if (depth > MaxDepth || results.Count >= MaxProjects) return;
        ct.ThrowIfCancellationRequested();

        try
        {
            var attrs = File.GetAttributes(dir);
            if ((attrs & (FileAttributes.ReparsePoint | FileAttributes.Offline | (FileAttributes)0x00040000 | (FileAttributes)0x00400000)) != 0) return;
            if (Path.GetFileName(dir).StartsWith("OneDrive - ", StringComparison.OrdinalIgnoreCase)) return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return; }

        var kind = DetectKind(dir);
        if (kind is not null)
        {
            var lastWrite = SafeLastWrite(dir);
            results.Add(new ProjectInfo(
                Path.GetFileName(Path.TrimEndingDirectorySeparator(dir)) is { Length: > 0 } n ? n : dir,
                dir,
                kind,
                lastWrite,
                ActiveRecently: stamp - lastWrite <= ActivityWindow));
            return; // a project root is not descended into
        }

        IEnumerable<string> children;
        try { children = Directory.EnumerateDirectories(dir); }
        catch { return; } // access denied etc. — isolated

        foreach (var child in children)
        {
            ct.ThrowIfCancellationRequested();
            if (SkipDirs.Contains(Path.GetFileName(child))) continue;
            Walk(child, depth + 1, stamp, results, ct);
            if (results.Count >= MaxProjects) return;
        }
    }

    private static string? DetectKind(string dir)
    {
        try
        {
            if (Directory.Exists(Path.Combine(dir, ".git"))) return "git";
            foreach (var m in Markers)
                if (File.Exists(Path.Combine(dir, m))) return m switch
                {
                    ".sln" => "sln",
                    ".csproj" => "csproj",
                    "package.json" => "node",
                    "pyproject.toml" => "python",
                    "Cargo.toml" => "rust",
                    _ => "project"
                };
        }
        catch { /* isolated: unreadable dirs are simply not projects */ }
        return null;
    }

    private static DateTimeOffset SafeLastWrite(string dir)
    {
        try { return new DateTimeOffset(Directory.GetLastWriteTimeUtc(dir), TimeSpan.Zero); }
        catch { return DateTimeOffset.MinValue; }
    }
}
