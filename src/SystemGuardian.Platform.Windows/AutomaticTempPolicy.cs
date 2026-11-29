using System.Text.Json;

namespace SystemGuardian.Core.Platform.Windows;

internal sealed record TempPolicyState(DateTimeOffset ApprovedUtc, DateTimeOffset ExpiresUtc, RootIdentity Root,
    DateTimeOffset? LastAttemptUtc, bool InProgress, string LastResult);

/// <summary>Optional, time-limited policy for old, exact-identity local Temp files only. Disabled by default.</summary>
public sealed class AutomaticTempPolicy
{
    private readonly SafeTempCleaner _cleaner;
    private readonly string _directory;
    private string StatePath => Path.Combine(_directory, "policy.json");
    public const int MinimumAgeDays = 60;
    public const int MaxFiles = 10;
    public const long MaxBytes = 128L * 1048576;
    public AutomaticTempPolicy() : this(new SafeTempCleaner(), Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SystemGuardian", "automatic-temp")) { }
    internal AutomaticTempPolicy(SafeTempCleaner cleaner, string directory)
    { _cleaner = cleaner; _directory = directory; }

    private FileStream Lock()
    {
        Directory.CreateDirectory(_directory);
        return new FileStream(Path.Combine(_directory, "policy.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    private TempPolicyState? Read()
    {
        if (!File.Exists(StatePath)) return null;
        if (new FileInfo(StatePath).Length > 16384) throw new InvalidDataException("Policy record exceeds size limit.");
        using var stream = File.OpenRead(StatePath);
        var state = JsonSerializer.Deserialize<TempPolicyState>(stream) ?? throw new InvalidDataException("Invalid policy.");
        if (state.ExpiresUtc != state.ApprovedUtc.AddDays(14) || state.LastResult is null ||
            (state.LastAttemptUtc.HasValue && state.LastAttemptUtc.Value < state.ApprovedUtc))
            throw new InvalidDataException("Invalid policy; no cleanup authorized.");
        return state;
    }

    private void Write(TempPolicyState state)
    {
        var temp = StatePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, state);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, StatePath, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    public DeferredCleanupStatus Enable(bool confirmed)
    {
        if (!confirmed) throw new InvalidOperationException("Explicit category-specific confirmation required.");
        using var gate = Lock();
        if (File.Exists(StatePath)) throw new InvalidOperationException("Disable the prior policy before authorizing a new one.");
        var preview = _cleaner.Preview();
        var now = DateTimeOffset.UtcNow;
        Write(new(now, now.AddDays(14), preview.Root, null, false, "No automatic deletion yet."));
        return new("Enabled", $"Expires {now.AddDays(14).LocalDateTime:g}. Requires low space, AC, idle and workload checks. No project or app removal.");
    }

    public DeferredCleanupStatus Disable()
    {
        using var gate = Lock();
        if (File.Exists(StatePath)) File.Delete(StatePath);
        return new("Disabled", "Future automatic Temp batches are not authorized. Earlier permanent deletions cannot be undone.");
    }

    public DeferredCleanupStatus Status()
    {
        using var gate = Lock();
        var state = Read();
        if (state is null) return new("Disabled", "No recurring cleanup authorization.");
        if (state.InProgress) return new("Interrupted", "Prior attempt was interrupted or is unresolved. No retry; disable the policy and review before re-enabling.");
        var now = DateTimeOffset.UtcNow;
        if (now < state.ApprovedUtc || now >= state.ExpiresUtc || state.LastAttemptUtc > now)
            return new("Expired", "Authorization expired or time is inconsistent; no cleanup authorized.");
        return new("Enabled", $"Expires {state.ExpiresUtc.LocalDateTime:g}. {state.LastResult}");
    }

    public static bool SystemTempVolumeLow()
    {
        try
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(local)) return false;
            var system = Path.GetPathRoot(Environment.SystemDirectory);
            var root = Path.GetPathRoot(local);
            if (string.IsNullOrWhiteSpace(root) || !string.Equals(system, root, StringComparison.OrdinalIgnoreCase)) return false;
            var drive = new DriveInfo(root);
            if (!drive.IsReady || drive.DriveType != DriveType.Fixed || drive.TotalSize <= 0) return false;
            long free = drive.AvailableFreeSpace;
            return free >= 0 && (free < 10L * 1073741824 || free < drive.TotalSize / 10);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    public DeferredCleanupStatus RunWhenReady(Func<bool> guard) =>
        RunWhenReadyCore(guard, SystemTempVolumeLow, DateTimeOffset.UtcNow);

    internal DeferredCleanupStatus RunWhenReadyCore(Func<bool> guard, Func<bool> lowSpace, DateTimeOffset now)
    {
        using var gate = Lock();
        var state = Read();
        if (state is null) return new("Disabled", "No recurring cleanup authorization.");
        if (state.InProgress) return new("Interrupted", "Prior attempt unresolved; no retry.");
        if (now < state.ApprovedUtc || now >= state.ExpiresUtc || state.LastAttemptUtc > now)
            return new("Expired", "Authorization expired or time is inconsistent.");
        if (state.LastAttemptUtc.HasValue && now - state.LastAttemptUtc.Value < TimeSpan.FromDays(1))
            return new("Cooldown", "One attempt per 24 hours.");
        bool Ready() => DateTimeOffset.UtcNow < state.ExpiresUtc && lowSpace() && guard();
        if (!Ready()) return new("Deferred", "Conditions not suitable; nothing deleted.");
        var preview = _cleaner.Preview();
        if (preview.Root != state.Root)
            return new("Rejected", "Temp root identity changed; no deletion.");
        var selected = new List<TempCleanupCandidate>();
        long bytes = 0;
        var cutoff = now.UtcDateTime.AddDays(-MinimumAgeDays);
        foreach (var file in preview.Items.OrderBy(f => f.LastWriteUtc))
        {
            if (file.LastWriteUtc >= cutoff || file.Identity.CreationTime <= 0 ||
                DateTime.FromFileTimeUtc(file.Identity.CreationTime) >= cutoff ||
                file.SizeBytes > MaxBytes - bytes) continue;
            selected.Add(file); bytes += file.SizeBytes;
            if (selected.Count >= MaxFiles) break;
        }
        if (!Ready()) return new("Deferred", "Conditions changed; nothing deleted.");
        // Persist a consumed attempt before any mutation, including empty batches.
        // A crash leaves InProgress=true and requires explicit review, never automatic replay.
        Write(state with { LastAttemptUtc = now, InProgress = true, LastResult = "Attempt started; outcome not yet verified." });
        var before = MaintenanceEvidence.SampleTempVolume();
        var result = selected.Count == 0 ? new TempCleanupResult(Array.Empty<TempCleanupItemResult>())
            : _cleaner.DeleteSelectedCore(preview, selected, true, Ready);
        var evidence = MaintenanceEvidence.Compare(before, MaintenanceEvidence.SampleTempVolume(), result);
        var detail = $"Deleted {result.Deleted}; skipped {result.Skipped}; unverified {result.Unverified}. " + MaintenanceEvidence.Describe(evidence);
        // An unverified outcome prevents all future batches until the owner explicitly reviews.
        Write(state with { LastAttemptUtc = now, InProgress = result.Unverified > 0, LastResult = detail });
        return new(result.Unverified > 0 ? "Interrupted" : "Finished", detail);
    }
}
