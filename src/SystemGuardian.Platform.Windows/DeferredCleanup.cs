using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace SystemGuardian.Core.Platform.Windows;

internal sealed record ApprovedTempFile(string Name, FileIdentity Identity);
internal sealed record DeferredApproval(DateTimeOffset ApprovedUtc, RootIdentity Root, IReadOnlyList<ApprovedTempFile> Files);
public sealed record DeferredCleanupStatus(string State, string Detail);

/// <summary>One-shot execution of precisely selected, previously approved files. No blanket deletion policy.</summary>
public sealed class DeferredCleanup
{
    private readonly SafeTempCleaner _cleaner;
    private readonly string _directory;
    private string Pending => Path.Combine(_directory, "pending.json");
    private string Claimed => Path.Combine(_directory, "claimed.json");
    private string Receipt => Path.Combine(_directory, "last-result.json");

    public DeferredCleanup(SafeTempCleaner? cleaner = null) : this(cleaner ?? new SafeTempCleaner(),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SystemGuardian", "deferred-cleanup")) { }

    internal DeferredCleanup(SafeTempCleaner cleaner, string directory)
    { _cleaner = cleaner; _directory = directory; }

    private FileStream Lock()
    {
        Directory.CreateDirectory(_directory);
        return new FileStream(Path.Combine(_directory, "deferred.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    private DeferredApproval Read()
    {
        if (new FileInfo(Pending).Length > 32768) throw new InvalidDataException("Approval exceeds size limit.");
        using var stream = File.OpenRead(Pending);
        var plan = JsonSerializer.Deserialize<DeferredApproval>(stream) ?? throw new InvalidDataException("Invalid approval.");
        if (plan.Files is null || plan.Files.Count is < 1 or > 20 ||
            plan.Files.Any(f => f is null || string.IsNullOrWhiteSpace(f.Name) || f.Name != Path.GetFileName(f.Name)) ||
            plan.Files.Select(f => f.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != plan.Files.Count)
            throw new InvalidDataException("Invalid approved file list.");
        return plan;
    }

    public DeferredCleanupStatus Queue(TempCleanupPreview preview, IReadOnlyCollection<TempCleanupCandidate> selected, bool confirmed)
    {
        using var gate = Lock();
        if (File.Exists(Pending) || File.Exists(Claimed)) throw new InvalidOperationException("Resolve or cancel the previous approval first.");
        var plan = _cleaner.CaptureApproval(preview, selected, confirmed);
        using var stream = new FileStream(Pending, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(stream, plan);
        stream.Flush(flushToDisk: true);
        return new("Pending", $"{plan.Files.Count} exact files approved until {plan.ApprovedUtc.AddHours(24).LocalDateTime:g}. No deletion yet.");
    }

    public DeferredCleanupStatus Status()
    {
        using var gate = Lock();
        if (File.Exists(Claimed)) return new("Interrupted", "Previous approval consumed; execution may have been interrupted. No retry. Inspect files before clearing the record.");
        if (File.Exists(Pending))
        {
            var plan = Read();
            return new("Pending", $"{plan.Files.Count} exact files; expires {plan.ApprovedUtc.AddHours(24).LocalDateTime:g}. No additional files may be deleted.");
        }
        if (File.Exists(Receipt))
        {
            if (new FileInfo(Receipt).Length > 65536) return new("Unavailable", "Last result exceeds size limit.");
            using var stream = File.OpenRead(Receipt);
            using var doc = JsonDocument.Parse(stream);
            return new("Finished", doc.RootElement.GetProperty("detail").GetString() ?? "Previous operation finished.");
        }
        return new("None", "No approved deferred cleanup.");
    }

    public DeferredCleanupStatus Cancel()
    {
        using var gate = Lock();
        if (File.Exists(Pending)) File.Delete(Pending);
        var interrupted = File.Exists(Claimed);
        if (interrupted) File.Delete(Claimed);
        return new("Cancelled", interrupted ? "Consumed record cleared. Any previously deleted files cannot be restored; no retry." : "Pending approval cancelled. No future execution of this approval.");
    }

    // Only the worker calls this after evaluating current AC/idle/CPU/workload conditions.
    // Tests use isolated temporary fixtures. A false guard leaves a valid approval pending.
    public DeferredCleanupStatus RunWhenReady(Func<bool> guard)
    {
        using var gate = Lock();
        if (File.Exists(Claimed)) return new("Interrupted", "Prior execution consumed; no retry.");
        if (!File.Exists(Pending)) return new("None", "No approved deferred cleanup.");
        var plan = Read();
        var now = DateTimeOffset.UtcNow;
        if (plan.ApprovedUtc > now || now - plan.ApprovedUtc > TimeSpan.FromHours(24))
        {
            File.Delete(Pending);
            return new("Expired", "Approval expired; no deletion.");
        }
        if (!guard()) return new("Deferred", "Conditions not suitable; no deletion.");
        var fresh = _cleaner.Preview();
        if (fresh.Root != plan.Root)
        {
            File.Delete(Pending);
            return new("Rejected", "Temp root identity changed; approval cancelled.");
        }
        var matched = fresh.Items.Where(c => plan.Files.Any(f => string.Equals(f.Name, c.Name, StringComparison.Ordinal) && f.Identity == c.Identity)).ToArray();
        if (!guard()) return new("Deferred", "Conditions changed; no deletion.");
        // Durable consume before any mutation. A process crash never causes automatic replay.
        File.Move(Pending, Claimed);
        var result = matched.Length == 0 ? new TempCleanupResult(Array.Empty<TempCleanupItemResult>())
            : _cleaner.DeleteSelectedCore(fresh, matched, true, guard);
        var unmatched = plan.Files.Where(f => !matched.Any(c => string.Equals(c.Name, f.Name, StringComparison.Ordinal) && c.Identity == f.Identity))
            .Select(f => new TempCleanupItemResult(f.Name, TempCleanupOutcome.Skipped, 0, "Exact approved identity was not present in the fresh eligible preview."));
        result = new TempCleanupResult(result.Items.Concat(unmatched).ToArray());
        var detail = $"Verified deleted: {result.Deleted}; skipped: {result.Skipped}; unverified: {result.Unverified}; logical bytes removed: {result.DeletedLogicalBytes:N0}. No automatic retry.";
        var tmp = Receipt + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, new { utc = DateTimeOffset.UtcNow, detail, approvedCount = plan.Files.Count, result });
                stream.Flush(flushToDisk: true);
            }
            File.Move(tmp, Receipt, overwrite: true);
            File.Delete(Claimed);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
        return new("Finished", detail);
    }
}

public static class MaintenanceConditions
{
    private static readonly string[] Critical = { "ffmpeg", "python", "pythonw", "blender", "resolve", "premiere", "afterfx",
        "terminal64", "metatrader", "devenv", "msbuild", "dotnet", "obs64", "zoom", "teams", "docker", "vmmem" };

    public static bool Ready(double? cpuPercent, double? ramPercent)
    {
        if (cpuPercent is not (>= 0 and < 20) || ramPercent is not (>= 0 and < 85)) return false;
        if (!PowerIdle()) return false;
        var processes = Process.GetProcesses();
        try
        {
            foreach (var process in processes)
            {
                string name;
                try { name = process.ProcessName; }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
                if (Critical.Any(c => name.Contains(c, StringComparison.OrdinalIgnoreCase))) return false;
            }
            return true;
        }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    public static bool PowerIdle()
    {
        if (!GetSystemPowerStatus(out var power) || power.ACLineStatus != 1) return false;
        var input = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
        if (!GetLastInputInfo(ref input)) return false;
        uint elapsed = unchecked((uint)Environment.TickCount - input.Time);
        return elapsed >= 600000 && elapsed <= 86400000;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInput { public uint Size, Time; }
    [StructLayout(LayoutKind.Sequential)]
    private struct PowerStatus { public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag; public uint BatteryLifeTime, BatteryFullLifeTime; }
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLastInputInfo(ref LastInput input);
    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out PowerStatus status);
}
