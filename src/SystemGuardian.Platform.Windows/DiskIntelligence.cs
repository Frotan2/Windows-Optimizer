using System.Diagnostics;

namespace SystemGuardian.Core.Platform.Windows;

public sealed record DiskItem(string Path, long LogicalBytes, long FileCount, DateTime? LatestWriteUtc, bool Complete, string Kind)
{
    public string Size => $"{LogicalBytes / 1073741824.0:N2} GiB";
    public string Coverage => Complete ? "Observed tree complete" : "Partial / inaccessible";
    public string LastWrite => LatestWriteUtc?.ToLocalTime().ToString("yyyy-MM-dd") ?? "Unknown";
}
public sealed record DiskReport(string Root, long DriveTotalBytes, long DriveAvailableBytes,
    long ObservedLogicalBytes, long EntriesVisited, long SkippedEntries, bool Complete,
    IReadOnlyList<DiskItem> Folders, IReadOnlyList<DiskItem> LargeFiles, IReadOnlyList<DiskItem> Projects, IReadOnlyList<DiskItem> ReviewCandidates);

public static class DiskIntelligence
{
    private static readonly HashSet<string> Markers = new(StringComparer.OrdinalIgnoreCase)
        { ".git", "package.json", "pyproject.toml", "Cargo.toml", "composer.json", "pom.xml", "go.mod", "requirements.txt" };
    private static readonly HashSet<string> GeneratedNames = new(StringComparer.OrdinalIgnoreCase)
        { "node_modules", ".venv", "venv", "__pycache__", ".pytest_cache", ".mypy_cache", ".next", ".nuget", ".gradle", ".npm", "obj", "Cache", "Code Cache", "GPUCache", "RenderCache", "Media Cache", "Media Cache Files" };
    private static bool Skip(FileAttributes attrs) => (attrs & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0;
    private sealed class Total
    {
        public long Bytes, Files;
        public DateTime? Latest;
        public bool Complete = true;
        public void Add(long bytes, long files, DateTime? last)
        { Bytes += bytes; Files += files; if (last.HasValue && (!Latest.HasValue || last.Value > Latest.Value)) Latest = last; }
    }
    public static DiskReport Scan(string root, CancellationToken ct = default) =>
        Scan(root, 200000, TimeSpan.FromSeconds(40), ct);

    internal static DiskReport Scan(string root, long maxEntries, TimeSpan budget, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(root)) throw new ArgumentException("Select a folder.");
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var volume = Path.GetPathRoot(root) ?? throw new InvalidOperationException("Volume unavailable.");
        var drive = new DriveInfo(volume);
        if (drive.DriveType != DriveType.Fixed || !drive.IsReady) throw new InvalidOperationException("Select an available local fixed drive or folder.");
        for (DirectoryInfo? d = new(root); d is not null; d = d.Parent)
            if (Skip(d.Attributes)) throw new InvalidOperationException("Linked or offline roots are not scanned.");
        var watch = Stopwatch.StartNew();
        long visited = 0, skipped = 0;
        var folders = new PriorityQueue<DiskItem, long>();
        var largest = new PriorityQueue<DiskItem, long>();
        var projects = new PriorityQueue<DiskItem, long>();
        var candidates = new PriorityQueue<DiskItem, long>();
        bool Limit() { ct.ThrowIfCancellationRequested(); return visited >= maxEntries || watch.Elapsed >= budget; }
        static void Keep(PriorityQueue<DiskItem, long> q, DiskItem item)
        { q.Enqueue(item, item.LogicalBytes); if (q.Count > 100) q.Dequeue(); }
        static bool Expected(Exception ex) => ex is IOException or UnauthorizedAccessException or System.Security.SecurityException;
        Total Visit(DirectoryInfo dir, int depth, TimeSpan deadline)
        {
            var result = new Total(); bool marker = false;
            if (depth > 40 || Limit() || watch.Elapsed >= deadline) { result.Complete = false; return result; }
            try
            {
                if (Skip(dir.Attributes)) { skipped++; result.Complete = false; return result; }
                foreach (var entry in dir.EnumerateFileSystemInfos())
                {
                    if (Limit() || watch.Elapsed >= deadline) { result.Complete = false; break; }
                    visited++;
                    try
                    {
                        var attrs = entry.Attributes;
                        if (Skip(attrs)) { skipped++; result.Complete = false; continue; }
                        bool isDir = (attrs & FileAttributes.Directory) != 0;
                        if (Markers.Contains(entry.Name) || (!isDir &&
                            (entry.Extension.Equals(".sln", StringComparison.OrdinalIgnoreCase) ||
                             entry.Extension.Equals(".csproj", StringComparison.OrdinalIgnoreCase)))) marker = true;
                        if (isDir)
                        {
                            var childDeadline = depth == 0 ? TimeSpan.FromTicks(Math.Min(deadline.Ticks, (watch.Elapsed + TimeSpan.FromSeconds(6)).Ticks)) : deadline;
                            var child = Visit(new DirectoryInfo(entry.FullName), depth + 1, childDeadline);
                            result.Add(child.Bytes, child.Files, child.Latest); result.Complete &= child.Complete;
                            if (GeneratedNames.Contains(entry.Name) && child.Bytes > 0)
                                Keep(candidates, new(entry.FullName, child.Bytes, child.Files, child.Latest, child.Complete, "Cache/build-like name; verify before removal"));
                            if (depth <= 1) Keep(folders, new(entry.FullName, child.Bytes, child.Files, child.Latest, child.Complete, "Folder"));
                        }
                        else if (entry is FileInfo file)
                        {
                            long size = file.Length; DateTime last = file.LastWriteTimeUtc;
                            result.Add(size, 1, last);
                            if (size >= 50L * 1048576) Keep(largest, new(file.FullName, size, 1, last, true, "File"));
                        }
                    }
                    catch (Exception ex) when (Expected(ex)) { skipped++; result.Complete = false; }
                }
            }
            catch (Exception ex) when (Expected(ex)) { skipped++; result.Complete = false; }
            if (marker)
            {
                var kind = result.Complete && result.Latest.HasValue && result.Latest.Value < DateTime.UtcNow.AddDays(-90)
                    ? "Project marker; no observed write in 90+ days" : "Project marker; activity not established";
                Keep(projects, new(dir.FullName, result.Bytes, result.Files, result.Latest, result.Complete, kind));
            }
            return result;
        }
        static DiskItem[] Ranked(PriorityQueue<DiskItem,long> q) => q.UnorderedItems.Select(x => x.Element).OrderByDescending(x => x.LogicalBytes).ToArray();
        var all = Visit(new DirectoryInfo(root), 0, budget);
        return new(root, drive.TotalSize, drive.AvailableFreeSpace, all.Bytes, visited, skipped, all.Complete, Ranked(folders), Ranked(largest), Ranked(projects), Ranked(candidates));
    }
}
