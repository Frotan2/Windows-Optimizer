using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace SystemGuardian.Core.Platform.Windows;

public sealed class TempCleanupCandidate
{
    internal TempCleanupCandidate(string name, FileIdentity identity)
    {
        Name = name;
        Identity = identity;
    }
    public string Name { get; }
    public long SizeBytes => Identity.Size;
    public DateTime LastWriteUtc => DateTime.FromFileTimeUtc(Identity.WriteTime);
    public string Display => $"{Name}  •  {SizeBytes / 1024.0:N1} KiB  •  {LastWriteUtc.ToLocalTime():yyyy-MM-dd}";
    internal FileIdentity Identity { get; }
}

public sealed class TempCleanupPreview
{
    internal TempCleanupPreview(IReadOnlyList<TempCleanupCandidate> items, RootIdentity root, bool limited)
    {
        Items = Array.AsReadOnly(items.ToArray());
        Root = root;
        Limited = limited;
    }
    public IReadOnlyList<TempCleanupCandidate> Items { get; }
    public bool Limited { get; }
    public DateTime CreatedUtc { get; } = DateTime.UtcNow;
    internal RootIdentity Root { get; }
}

public enum TempCleanupOutcome { Deleted, Skipped, Unverified }
public sealed record TempCleanupItemResult(string Name, TempCleanupOutcome Outcome, long LogicalBytes, string Reason);
public sealed record TempCleanupResult(IReadOnlyList<TempCleanupItemResult> Items)
{
    public int Deleted => Items.Count(x => x.Outcome == TempCleanupOutcome.Deleted);
    public int Skipped => Items.Count(x => x.Outcome == TempCleanupOutcome.Skipped);
    public int Unverified => Items.Count(x => x.Outcome == TempCleanupOutcome.Unverified);
    public long DeletedLogicalBytes => Items.Where(x => x.Outcome == TempCleanupOutcome.Deleted).Sum(x => x.LogicalBytes);
}

internal readonly record struct RootIdentity(uint Volume, ulong Index);
internal readonly record struct FileIdentity(uint Volume, ulong Index, long CreationTime, long WriteTime, long Size, uint Attributes);

/// <summary>
/// Narrow, explicit-consent deletion of selected, old top-level .tmp/.temp files
/// in the current user's local Temp directory. No recursion or elevation.
/// Deferred execution requires exact individually approved identities. The exact file handle is revalidated and used for deletion.
/// </summary>
public sealed class SafeTempCleaner
{
    public const int RetentionDays = 14;
    public const int MaxCandidates = 100;
    private readonly string _root;
    private readonly object _gate = new();
    private TempCleanupPreview? _last;

    public SafeTempCleaner() : this(DefaultRoot()) { }

    // Accessible only to the isolated Windows test assembly; no arbitrary root in the product API.
    internal SafeTempCleaner(string root)
    {
        _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
    }

    private static string DefaultRoot()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(local)) throw new InvalidOperationException("Local application data path unavailable.");
        return Path.Combine(local, "Temp");
    }

    public TempCleanupPreview Preview()
    {
        lock (_gate)
        {
            _last = null;
            using var root = OpenRoot(out var signature);
            var files = new List<TempCleanupCandidate>();
            var timer = Stopwatch.StartNew();
            int visited = 0;
            bool limited = false;
            foreach (var path in Directory.EnumerateFiles(_root, "*", SearchOption.TopDirectoryOnly))
            {
                if (++visited > 10000 || timer.Elapsed > TimeSpan.FromSeconds(12) || files.Count >= MaxCandidates)
                {
                    limited = true;
                    break;
                }
                var name = Path.GetFileName(path);
                using var handle = OpenEligible(name, signature, out var identity);
                if (handle is not null) files.Add(new TempCleanupCandidate(name, identity));
            }
            _last = new TempCleanupPreview(files.OrderByDescending(f => f.SizeBytes).ToArray(), signature, limited);
            return _last;
        }
    }

    internal DeferredApproval CaptureApproval(TempCleanupPreview preview, IReadOnlyCollection<TempCleanupCandidate> selected, bool confirmed)
    {
        lock (_gate)
        {
            if (!confirmed || !ReferenceEquals(preview, _last) || DateTime.UtcNow - preview.CreatedUtc > TimeSpan.FromMinutes(5))
                throw new InvalidOperationException("Current preview and explicit confirmation required.");
            if (selected.Count is < 1 or > 20 || selected.Distinct().Count() != selected.Count || selected.Any(c => !preview.Items.Contains(c)))
                throw new InvalidOperationException("Select 1–20 distinct files from the current preview.");
            _last = null;
            return new DeferredApproval(DateTimeOffset.UtcNow, preview.Root,
                selected.Select(c => new ApprovedTempFile(c.Name, c.Identity)).ToArray());
        }
    }

    public TempCleanupResult DeleteSelected(TempCleanupPreview preview, IReadOnlyCollection<TempCleanupCandidate> selected, bool confirmed)
        => DeleteSelectedCore(preview, selected, confirmed, null);

    internal TempCleanupResult DeleteSelectedCore(TempCleanupPreview preview, IReadOnlyCollection<TempCleanupCandidate> selected, bool confirmed, Func<bool>? continueCheck)
    {
        lock (_gate)
        {
            if (!confirmed) throw new InvalidOperationException("Explicit confirmation is required.");
            if (!ReferenceEquals(preview, _last) || DateTime.UtcNow - preview.CreatedUtc > TimeSpan.FromMinutes(5))
                throw new InvalidOperationException("Preview is stale. Scan again.");
            if (selected.Count is < 1 or > MaxCandidates || selected.Distinct().Count() != selected.Count
                || selected.Any(c => !preview.Items.Contains(c)))
                throw new InvalidOperationException("Select files from the current preview only.");
            _last = null; // An approval cannot be replayed, even after partial failure.
            using var root = OpenRoot(out var signature);
            if (signature != preview.Root) throw new InvalidOperationException("Temp directory identity changed. Nothing was deleted.");
            var results = new List<TempCleanupItemResult>();
            bool stopped = false;
            foreach (var candidate in selected)
            {
                bool requested = false;
                try
                {
                    if (stopped || (continueCheck is not null && !continueCheck()))
                    {
                        stopped = true;
                        results.Add(Skip(candidate, "Maintenance conditions no longer met; remaining batch stopped."));
                        continue;
                    }
                    using (var handle = OpenEligible(candidate.Name, signature, out var current))
                    {
                        if (handle is null || current != candidate.Identity)
                        {
                            results.Add(Skip(candidate, "Missing, changed, linked, protected, or in use."));
                            continue;
                        }
                        // FILE_DISPOSITION_INFO is one BOOLEAN. Only the opened,
                        // validated object is marked for deletion, not a later path lookup.
                        byte deleteFile = 1;
                        if (!Native.SetFileInformationByHandle(handle, 4, ref deleteFile, 1))
                        {
                            results.Add(Skip(candidate, "Windows refused deletion: " + Marshal.GetLastWin32Error()));
                            continue;
                        }
                        requested = true;
                    }
                    // FileDispositionInfo removes the file when the handle closes.
                    // Report success only when Windows confirms absence under the same root.
                    var rootStillMatches = string.Equals(FinalPath(root), Extended(_root), StringComparison.OrdinalIgnoreCase);
                    uint attrs = Native.GetFileAttributesW(Extended(Path.Combine(_root, candidate.Name)));
                    int error = Marshal.GetLastWin32Error();
                    if (rootStillMatches && attrs == uint.MaxValue && error == 2)
                        results.Add(new(candidate.Name, TempCleanupOutcome.Deleted, candidate.SizeBytes, "Verified absent after handle closed."));
                    else
                        results.Add(new(candidate.Name, TempCleanupOutcome.Unverified, 0, "Deletion requested; absence could not be verified. No retry."));
                }
                catch (Exception ex)
                {
                    results.Add(new(candidate.Name, requested ? TempCleanupOutcome.Unverified : TempCleanupOutcome.Skipped, 0, ex.Message));
                }
            }
            return new TempCleanupResult(results.AsReadOnly());
        }
    }

    private static TempCleanupItemResult Skip(TempCleanupCandidate c, string reason)
        => new(c.Name, TempCleanupOutcome.Skipped, 0, reason);

    private SafeFileHandle OpenRoot(out RootIdentity identity)
    {
        var volumeRoot = Path.GetPathRoot(_root);
        if (string.IsNullOrWhiteSpace(volumeRoot) || volumeRoot.StartsWith(@"\\", StringComparison.Ordinal))
            throw new InvalidOperationException("Only local NTFS Temp directories are supported.");
        var drive = new DriveInfo(volumeRoot);
        if (drive.DriveType != DriveType.Fixed || !string.Equals(drive.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Only fixed NTFS volumes are supported.");
        // Reject redirected roots and ancestor reparse points; the directory handle
        // remains open without FILE_SHARE_DELETE during the preview or operation.
        for (DirectoryInfo? dir = new DirectoryInfo(_root); dir is not null; dir = dir.Parent)
            if ((dir.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("Redirected or reparse-point Temp directories are unsupported.");
        var handle = Native.CreateFileW(Extended(_root), Native.ReadAttributes, 3, IntPtr.Zero, 3,
            Native.OpenReparse | Native.BackupSemantics, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new Win32Exception(error, "Cannot open Temp directory safely.");
        }
        try
        {
            var info = Info(handle);
            if ((info.Attributes & (uint)FileAttributes.Directory) == 0
                || (info.Attributes & (uint)FileAttributes.ReparsePoint) != 0
                || !string.Equals(FinalPath(handle), Extended(_root), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Temp directory path cannot be verified.");
            identity = new RootIdentity(info.Volume, Combine(info.IndexHigh, info.IndexLow));
            return handle;
        }
        catch { handle.Dispose(); throw; }
    }

    private SafeFileHandle? OpenEligible(string name, RootIdentity root, out FileIdentity identity)
    {
        identity = default;
        if (!SafeName(name)) return null;
        var path = Path.Combine(_root, name);
        // Zero sharing rejects open/active files and keeps this exact file stable.
        var handle = Native.CreateFileW(Extended(path), Native.ReadAttributes | Native.DeleteAccess,
            0, IntPtr.Zero, 3, Native.OpenReparse, IntPtr.Zero);
        if (handle.IsInvalid) { handle.Dispose(); return null; }
        try
        {
            var info = Info(handle);
            const uint permitted = (uint)(FileAttributes.Normal | FileAttributes.Archive | FileAttributes.Temporary | FileAttributes.NotContentIndexed);
            var size = checked((long)Combine(info.SizeHigh, info.SizeLow));
            var written = checked((long)Combine(info.Write.High, info.Write.Low));
            var created = checked((long)Combine(info.Creation.High, info.Creation.Low));
            if ((info.Attributes & ~permitted) != 0 || info.Links != 1 || info.Volume != root.Volume
                || size <= 0 || written <= 0 || written >= DateTime.UtcNow.AddDays(-RetentionDays).ToFileTimeUtc()
                || !string.Equals(FinalPath(handle), Extended(path), StringComparison.OrdinalIgnoreCase))
            {
                handle.Dispose();
                return null;
            }
            identity = new FileIdentity(info.Volume, Combine(info.IndexHigh, info.IndexLow), created, written, size, info.Attributes);
            return handle;
        }
        catch { handle.Dispose(); return null; }
    }

    private static bool SafeName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.EndsWith('.') || name.EndsWith(' ')
            || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || Path.GetFileName(name) != name) return false;
        var ext = Path.GetExtension(name);
        return ext.Equals(".tmp", StringComparison.OrdinalIgnoreCase) || ext.Equals(".temp", StringComparison.OrdinalIgnoreCase);
    }

    private static ulong Combine(uint high, uint low) => ((ulong)high << 32) | low;
    private static string Extended(string path) => @"\\?\" + path;

    private static Native.HandleInformation Info(SafeFileHandle handle)
    {
        if (!Native.GetFileInformationByHandle(handle, out var info))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "File identity unavailable.");
        return info;
    }

    private static string FinalPath(SafeFileHandle handle)
    {
        var buffer = new StringBuilder(32768);
        var length = Native.GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
        if (length == 0 || length >= buffer.Capacity)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Canonical file path unavailable.");
        return buffer.ToString();
    }

    private static class Native
    {
        internal const uint ReadAttributes = 0x80;
        internal const uint DeleteAccess = 0x10000;
        internal const uint OpenReparse = 0x00200000;
        internal const uint BackupSemantics = 0x02000000;

        [StructLayout(LayoutKind.Sequential)]
        internal struct NativeTime { internal uint Low; internal uint High; }

        [StructLayout(LayoutKind.Sequential)]
        internal struct HandleInformation
        {
            internal uint Attributes;
            internal NativeTime Creation, Access, Write;
            internal uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        internal static extern SafeFileHandle CreateFileW(string name, uint access, uint share,
            IntPtr security, uint creation, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetFileInformationByHandle(SafeFileHandle file, out HandleInformation information);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        internal static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder path, uint length, uint flags);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool SetFileInformationByHandle(SafeFileHandle file, int infoClass, ref byte info, uint size);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        internal static extern uint GetFileAttributesW(string name);
    }
}
