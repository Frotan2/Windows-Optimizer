using System.Security.Cryptography;
using SystemGuardian.Core.Models;

namespace SystemGuardian.Core.Platform.Windows;

/// <summary>Two or more files proven byte-identical by full SHA-256.</summary>
public sealed record DuplicateGroup(long FileSize, IReadOnlyList<string> Paths);

/// <summary>Result of a bounded duplicate scan; never claims unverified data.</summary>
public sealed record DuplicateScanResult(
    IReadOnlyList<DuplicateGroup> Groups,
    int FilesScanned,
    bool Truncated);

/// <summary>
/// Read-only duplicate detection with real content verification: candidates are
/// narrowed by size, then a partial hash, and only groups whose files share a
/// full SHA-256 are reported. Nothing is ever deleted. Scans are bounded by
/// file count and total hashed bytes; hitting a bound is reported honestly.
/// </summary>
public static class DuplicateFinder
{
    private static readonly HashSet<string> SkipDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "Windows", "Program Files", "Program Files (x86)", "ProgramData",
        "$Recycle.Bin", "System Volume Information", "AppData", "node_modules",
        ".git", ".nuget", "OneDrive", "CrossDevice", "Dropbox", "iCloudDrive"
    };

    // Windows FILE_ATTRIBUTE_RECALL_ON_OPEN and RECALL_ON_DATA_ACCESS may
    // appear even without Offline. Treat all placeholders and links as excluded.
    internal static bool IsExcludedAttribute(FileAttributes attrs) =>
        (attrs & (FileAttributes.ReparsePoint | FileAttributes.Offline | (FileAttributes)0x00040000 | (FileAttributes)0x00400000)) != 0;

    private static bool IsCloudDirectory(string name) => name.Equals("OneDrive", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("OneDrive - ", StringComparison.OrdinalIgnoreCase)
        || name.Equals("CrossDevice", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Dropbox", StringComparison.OrdinalIgnoreCase)
        || name.Equals("iCloudDrive", StringComparison.OrdinalIgnoreCase);

    private static bool IsExcludedDirectory(string name) => SkipDirs.Contains(name) || IsCloudDirectory(name);

    private static bool IsLocalPath(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            var root = Path.GetPathRoot(full);
            if (root is null || new DriveInfo(root).DriveType != DriveType.Fixed) return false;
            if (IsExcludedAttribute(File.GetAttributes(full))) return false;
            for (DirectoryInfo? parent = new DirectoryInfo(full).Parent; parent is not null; parent = parent.Parent)
                if (IsCloudDirectory(parent.Name) || IsExcludedAttribute(parent.Attributes)) return false;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
        { return false; }
    }

    public static async Task<DuplicateScanResult> FindAsync(
        string root, CancellationToken ct = default,
        int maxFiles = 100_000, long maxHashBytes = 4L * 1024 * 1024 * 1024)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            return new DuplicateScanResult(Array.Empty<DuplicateGroup>(), 0, false);

        if (!IsLocalPath(root) || IsCloudDirectory(new DirectoryInfo(root).Name))
            return new DuplicateScanResult(Array.Empty<DuplicateGroup>(), 0, true);

        var files = new List<(string Path, long Size)>();
        var truncated = false;
        await Task.Run(() =>
        {
            var stack = new Stack<string>();
            stack.Push(Path.GetFullPath(root));
            while (stack.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var dir = stack.Pop();
                if (!IsLocalPath(dir)) continue;
                IEnumerable<string> dirs, filesEnum;
                try
                {
                    dirs = Directory.EnumerateDirectories(dir);
                    filesEnum = Directory.EnumerateFiles(dir);
                }
                catch { continue; } // access denied — isolated
                foreach (var f in filesEnum)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        var attr = File.GetAttributes(f);
                        if (IsExcludedAttribute(attr)) continue; // never open known placeholders or links
                        var len = new FileInfo(f).Length;
                        if (len <= 0) continue;
                        files.Add((f, len));
                        if (files.Count >= maxFiles) { truncated = true; break; }
                    }
                    catch { /* file vanished mid-scan — skip */ }
                }
                if (truncated) break;
                foreach (var d in dirs)
                {
                    try
                    {
                        if (IsExcludedAttribute(File.GetAttributes(d))) continue;
                        if (IsExcludedDirectory(Path.GetFileName(d))) continue;
                        stack.Push(d);
                    }
                    catch { /* isolated */ }
                }
            }
        }, ct).ConfigureAwait(false);

        // Size candidates: only sizes that occur at least twice matter.
        var bySize = files.GroupBy(f => f.Size).Where(g => g.Count() > 1).ToList();
        var result = new List<DuplicateGroup>();
        long hashed = 0;

        foreach (var sizeGroup in bySize)
        {
            ct.ThrowIfCancellationRequested();
            if (hashed >= maxHashBytes) { truncated = true; break; }

            // Partial hash narrows candidates cheaply (first + last 64 KiB).
            var byPartial = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var (path, _) in sizeGroup)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    if (!IsLocalPath(path)) continue;
                    var partial = PartialSha256(path);
                    if (partial is null) continue;
                    if (!byPartial.TryGetValue(partial, out var list))
                        byPartial[partial] = list = new List<string>();
                    list.Add(path);
                }
                catch { /* vanished/unreadable — isolated */ }
            }

            foreach (var partialGroup in byPartial.Values.Where(v => v.Count > 1))
            {
                ct.ThrowIfCancellationRequested();
                if (hashed >= maxHashBytes) { truncated = true; break; }

                // Full-content verification: every member must share one SHA-256.
                var byFull = new Dictionary<string, List<string>>(StringComparer.Ordinal);
                foreach (var path in partialGroup)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        if (!IsLocalPath(path)) continue;
                        if (sizeGroup.Key > maxHashBytes - hashed) { truncated = true; break; }
                        using var stream = File.OpenRead(path);
                        if (stream.Length != sizeGroup.Key) continue;
                        hashed += stream.Length;
                        var full = Convert.ToHexString(SHA256.HashData(stream));
                        if (!byFull.TryGetValue(full, out var list))
                            byFull[full] = list = new List<string>();
                        list.Add(path);
                    }
                    catch { /* isolated */ }
                }
                foreach (var verified in byFull.Values.Where(v => v.Count > 1))
                    result.Add(new DuplicateGroup(sizeGroup.Key, verified.OrderBy(v => v, StringComparer.OrdinalIgnoreCase).ToList()));
            }
        }

        result.Sort((a, b) => (b.FileSize * (b.Paths.Count - 1)).CompareTo(a.FileSize * (a.Paths.Count - 1)));
        return new DuplicateScanResult(result, files.Count, truncated);
    }

    /// <summary>SHA-256 over the first and last 64 KiB (or whole file if smaller).</summary>
    private static string? PartialSha256(string path)
    {
        using var stream = File.OpenRead(path);
        const int window = 64 * 1024;
        var buf = new byte[Math.Min(window * 2, stream.Length)];
        var readFirst = stream.Read(buf, 0, Math.Min(window, buf.Length));
        if (buf.Length > readFirst)
        {
            stream.Seek(-Math.Min(window, stream.Length - readFirst), SeekOrigin.End);
            var readLast = stream.Read(buf, readFirst, buf.Length - readFirst);
            if (readFirst + readLast != buf.Length) return null; // changed mid-read
        }
        return Convert.ToHexString(SHA256.HashData(buf.AsSpan(0, readFirst + (buf.Length - readFirst))));
    }
}
