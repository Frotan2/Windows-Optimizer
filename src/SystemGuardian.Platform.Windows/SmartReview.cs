using SystemGuardian.Core.Abstractions;
using SystemGuardian.Core.Models;

namespace SystemGuardian.Core.Platform.Windows;

public sealed record ReviewFinding(string Area, string Evidence, string NextStep);
public sealed record SmartReviewResult(DateTimeOffset Timestamp, double? CpuPercent, double? RamPercent,
    double? SystemDriveFreeGiB, int? TempCandidates, long? TempLogicalBytes, int? StartupEntries,
    int? SupportedStartupEntries, int? PendingStartupRecoveries, string? PowerPlan, bool? PendingPowerRecovery,
    IReadOnlyList<ReviewFinding> Findings);

/// <summary>One on-demand local review. No setting changes, deletion, elevation, network or persisted personal inventory.</summary>
public static class SmartReview
{
    public static async Task<SmartReviewResult> CollectAsync(IPlatformAdapter platform, CancellationToken ct = default)
    {
        var metrics = await platform.CollectMetricsAsync(ct).ConfigureAwait(false);
        double? Value(MetricKind kind) => metrics.FirstOrDefault(m => m.Kind == kind && m.Confidence == MetricConfidence.Measured && m.HasValue)?.Value;
        double? free = null;
        try
        {
            var root = Path.GetPathRoot(Environment.SystemDirectory);
            if (root is not null)
            {
                var drive = new DriveInfo(root);
                if (drive.IsReady) free = drive.AvailableFreeSpace / 1073741824.0;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        ct.ThrowIfCancellationRequested();
        int? count = null; long? bytes = null;
        try
        {
            var preview = new SafeTempCleaner().Preview();
            count = preview.Items.Count; bytes = preview.Items.Sum(f => f.SizeBytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        ct.ThrowIfCancellationRequested();
        int? startup = null, eligible = null, pending = null;
        try
        {
            var entries = new StartupManager().List();
            startup = entries.Count; eligible = entries.Count(e => e.Eligible && !e.Saved); pending = entries.Count(e => e.Saved);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Text.Json.JsonException or System.Security.SecurityException) { }
        string? plan = null; bool? recover = null;
        try { var status = new PowerPlanManager().Status(); plan = status.Name; recover = status.Previous.HasValue; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception or System.Text.Json.JsonException) { }
        return new(DateTimeOffset.UtcNow, Value(MetricKind.CpuUsagePercent), Value(MetricKind.RamUsedPercent), free,
            count, bytes, startup, eligible, pending, plan, recover,
            Explain(Value(MetricKind.CpuUsagePercent), Value(MetricKind.RamUsedPercent), free, count, bytes, eligible, pending, recover));
    }

    internal static IReadOnlyList<ReviewFinding> Explain(double? cpu, double? ram, double? free,
        int? count, long? bytes, int? eligible, int? pending, bool? recover)
    {
        var findings = new List<ReviewFinding>();
        if (pending > 0 || recover == true)
            findings.Add(new("Recovery", $"{pending ?? 0} known startup recovery records; power recovery: {(recover == true ? "pending" : recover == false ? "none" : "unknown")}.",
                "Review saved changes in Startup and Automation before making additional changes."));
        if (ram is >= 85 and <= 100)
            findings.Add(new("Memory", $"Measured RAM usage: {ram:0.0}%.", "Open Memory > Diagnose RAM and review grouped private allocations and available memory. Save work before closing known apps; never flush RAM or terminate unknown processes."));
        if (cpu is >= 80 and <= 100)
            findings.Add(new("Processor", $"Measured CPU sample: {cpu:0.0}%.", "Refresh the process inventory when convenient. A brief sample does not prove a persistent bottleneck."));
        if (free is >= 0 and < 10)
            findings.Add(new("Storage", $"System drive available space: {free:0.0} GiB.", "Open Disk and projects and scan the system drive, then review large user folders. Use Windows Storage settings for supported cleanup; keep project files and recovery data."));
        if (count > 0 && bytes > 0)
            findings.Add(new("Temporary files", $"{count} eligible files in bounded preview; {bytes / 1048576.0:N2} MiB logical size.",
                "Open Storage, refresh the preview and select only files you no longer need. No deletion occurred."));
        if (eligible > 0)
            findings.Add(new("Startup", $"{eligible} supported optional current-user Run registrations.", "Review each registration. Presence is not proof of startup impact or redundancy."));
        if (cpu is null || ram is null || free is null || count is null || eligible is null || pending is null || recover is null)
            findings.Add(new("Coverage", "One or more checks unavailable.", "Unavailable readings are not healthy readings. Review the corresponding section or Windows Settings."));
        if (findings.Count == 0)
            findings.Add(new("Review", "No threshold or supported maintenance candidate identified in this limited review.",
                "Continue normal use. This is not a security, hardware-health or performance certification."));
        return findings.AsReadOnly();
    }
}
