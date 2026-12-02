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
    internal static int RootPriority(string name) => name.ToLowerInvariant() switch
    {
        "users" or "appdata" or "documents" or "desktop" or "downloads" => 0,
        "programdata" or "program files" or "program files (x86)" => 1,
        "windows" => 3,
        _ => 2
    };

    private static bool Skip(FileAttributes attrs) => (attrs & (FileAttributes.ReparsePoint | FileAttributes.Offline | (FileAttributes)0x00040000 | (FileAttributes)0x00400000)) != 0;
    private static bool CloudFolder(string name) => name.Equals("CrossDevice", StringComparison.OrdinalIgnoreCase)
        || name.Equals("OneDrive", StringComparison.OrdinalIgnoreCase) || name.StartsWith("OneDrive - ", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Dropbox", StringComparison.OrdinalIgnoreCase) || name.Equals("iCloudDrive", StringComparison.OrdinalIgnoreCase);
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

    public static DiskReport DeepScan(string root, CancellationToken ct = default) =>
        Scan(root, 1000000, TimeSpan.FromMinutes(3), ct);

    internal static DiskReport Scan(string root, long maxEntries, TimeSpan budget, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(root)) throw new ArgumentException("Select a folder.");
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var volume = Path.GetPathRoot(root) ?? throw new InvalidOperationException("Volume unavailable.");
        var drive = new DriveInfo(volume);
        if (drive.DriveType != DriveType.Fixed || !drive.IsReady) throw new InvalidOperationException("Select an available local fixed drive or folder.");
        for (DirectoryInfo? d = new(root); d is not null; d = d.Parent)
            if (Skip(d.Attributes) || CloudFolder(d.Name)) throw new InvalidOperationException("Linked, offline or cloud roots are not scanned.");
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
        // At the selected root, allocate fair shares of remaining time and entry budget
        // to sibling directories so one huge tree cannot starve the entire scan.
        Total Visit(DirectoryInfo dir, int depth, TimeSpan deadline, long entryLimit, bool insideGenerated = false)
        {
            var result = new Total(); bool marker = false;
            if (depth > 40 || Limit() || visited >= entryLimit || watch.Elapsed >= deadline) { result.Complete = false; return result; }
            try
            {
                if (Skip(dir.Attributes) || CloudFolder(dir.Name)) { skipped++; result.Complete = false; return result; }
                // Only materialize the immediate root, capped to keep memory bounded.
                // Descendant enumeration remains streaming.
                FileSystemInfo[]? rootEntries = depth == 0 ? dir.EnumerateFileSystemInfos().Take(10001).ToArray() : null;
                if (rootEntries?.Length > 10000) result.Complete = false;
                var entries = rootEntries is null ? dir.EnumerateFileSystemInfos() : rootEntries.Take(10000)
                    .OrderBy(e => RootPriority(e.Name)).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase);
                int siblingsRemaining = rootEntries is null ? 1 : Math.Min(rootEntries.Length, 10000);
                foreach (var entry in entries)
                {
                    if (Limit() || visited >= entryLimit || watch.Elapsed >= deadline) { result.Complete = false; break; }
                    int share = Math.Max(1, siblingsRemaining--);
                    visited++;
                    try
                    {
                        var attrs = entry.Attributes;
                        if (Skip(attrs)) { skipped++; result.Complete = false; continue; }
                        bool isDir = (attrs & FileAttributes.Directory) != 0;
                        if (!insideGenerated && (Markers.Contains(entry.Name) || (!isDir &&
                            (entry.Extension.Equals(".sln", StringComparison.OrdinalIgnoreCase) ||
                             entry.Extension.Equals(".csproj", StringComparison.OrdinalIgnoreCase))))) marker = true;
                        if (isDir)
                        {
                            var childDeadline = depth == 0 ? watch.Elapsed + TimeSpan.FromTicks(Math.Max(0, (deadline - watch.Elapsed).Ticks / share)) : deadline;
                            var childLimit = depth == 0 ? visited + Math.Max(1, (entryLimit - visited) / share) : entryLimit;
                            var child = Visit(new DirectoryInfo(entry.FullName), depth + 1, childDeadline, Math.Min(entryLimit, childLimit), insideGenerated || GeneratedNames.Contains(entry.Name));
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
        var all = Visit(new DirectoryInfo(root), 0, budget, maxEntries, GeneratedNames.Contains(new DirectoryInfo(root).Name));
        return new(root, drive.TotalSize, drive.AvailableFreeSpace, all.Bytes, visited, skipped, all.Complete, Ranked(folders), Ranked(largest), Ranked(projects), Ranked(candidates));
    }
}
