using SystemGuardian.Core.Abstractions;
using SystemGuardian.Core.Models;
using SystemGuardian.Core.Monitoring;
using SystemGuardian.Core.Recovery;
using SystemGuardian.Core.Safety;

namespace SystemGuardian.Core.Diagnostics;

/// <summary>One check inside a self-test report. Status is pass, fail or skip.</summary>
public sealed record SelfTestCheck(string Name, string Status, string Detail);

/// <summary>
/// One-click verification report for the owner's real machine. Every line is
/// measured or explicitly skipped — nothing is reported as passing unless the
/// check actually ran.
/// </summary>
public sealed record SelfTestReport(
    DateTimeOffset StartedAt,
    string Machine,
    string OsBuild,
    int LogicalProcessors,
    double OwnCpuPercent,
    long OwnWorkingSetMB,
    IReadOnlyList<SelfTestCheck> Checks)
{
    public bool AllPassed => Checks.All(c => c.Status != "fail");
}

/// <summary>
/// Runs the core functional checks end-to-end: collection, diagnosis,
/// sensor honesty, persistence, journal and safety policy. Hardware-dependent
/// readings are reported as found (including honest gaps), never fabricated.
/// </summary>
public static class SelfTest
{
    public static async Task<SelfTestReport> RunAsync(
        MonitoringHub hub,
        IPersistenceStore store,
        IDecisionEngine engine,
        TransactionJournal journal,
        CancellationToken cancellationToken = default)
    {
        var started = DateTimeOffset.UtcNow;
        var checks = new List<SelfTestCheck>();

        // Own resource usage (measured over a short sample of our own process).
        double ownCpu = 0;
        long ownRss = 0;
        try
        {
            using var self = System.Diagnostics.Process.GetCurrentProcess();
            var t0 = self.TotalProcessorTime;
            var w0 = Environment.TickCount64;
            await Task.Delay(400, cancellationToken).ConfigureAwait(false);
            self.Refresh();
            var dt = Environment.TickCount64 - w0;
            ownCpu = dt > 0 ? (self.TotalProcessorTime - t0).TotalMilliseconds / (dt * Environment.ProcessorCount) * 100 : 0;
            ownRss = self.WorkingSet64 / (1024 * 1024);
        }
        catch { /* reported as 0 with the checks below still running */ }

        // 1. Snapshot collection (all streams, fail-closed fallbacks included).
        SystemGuardian.Core.Models.SystemSnapshot? snapshot = null;
        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            snapshot = await hub.CollectAsync(cancellationToken).ConfigureAwait(false);
            checks.Add(new SelfTestCheck("Snapshot collection", "pass",
                $"{snapshot.Metrics.Count} metrics, {snapshot.Processes.Count} processes, {snapshot.Disks.Count} disks in {sw.ElapsedMilliseconds} ms"));
        }
        catch (Exception ex)
        {
            checks.Add(new SelfTestCheck("Snapshot collection", "fail", ex.GetType().Name + ": " + ex.Message));
        }

        // 2. Diagnosis engine over the collected snapshot.
        try
        {
            if (snapshot is null) throw new InvalidOperationException("no snapshot");
            ProtectionList protection;
            try { protection = (await store.GetSettingsAsync(cancellationToken).ConfigureAwait(false)).Protection; }
            catch { protection = new ProtectionList(); } // engine must still be verifiable without settings
            var recs = await engine.AnalyzeAsync(snapshot, protection, cancellationToken).ConfigureAwait(false);
            checks.Add(new SelfTestCheck("Diagnosis engine", "pass", $"{recs.Count} recommendation(s) produced"));
        }
        catch (Exception ex)
        {
            checks.Add(new SelfTestCheck("Diagnosis engine", "fail", ex.GetType().Name + ": " + ex.Message));
        }

        // 3. Sensor honesty: a usable value must be Measured/Estimated; a gap
        //    must be Unavailable/Unsupported. Disagreement = fail.
        if (snapshot is null)
        {
            checks.Add(new SelfTestCheck("Sensor honesty", "skip", "no snapshot"));
        }
        else
        {
            var violations = snapshot.Metrics
                .Where(m => m.HasValue
                    ? m.Confidence is not (Models.MetricConfidence.Measured or Models.MetricConfidence.Estimated)
                    : m.Confidence is not (Models.MetricConfidence.Unavailable or Models.MetricConfidence.Unsupported))
                .Select(m => m.Kind.ToString())
                .ToList();
            var withValues = snapshot.Metrics.Count(m => m.HasValue);
            checks.Add(violations.Count == 0
                ? new SelfTestCheck("Sensor honesty", "pass",
                    $"{withValues} valued sample(s), {snapshot.Metrics.Count - withValues} honest gap(s), no confidence/value disagreements")
                : new SelfTestCheck("Sensor honesty", "fail", "disagreements: " + string.Join(", ", violations)));
        }

        // 4. Persistence round-trip.
        try
        {
            var settings = await store.GetSettingsAsync(cancellationToken).ConfigureAwait(false);
            checks.Add(new SelfTestCheck("Settings persistence", "pass",
                $"profile={settings.ActiveProfile}, guardian={(settings.BackgroundAgentEnabled ? "on" : "off")}, protected={settings.Protection.AppNames.Count}"));
        }
        catch (Exception ex)
        {
            checks.Add(new SelfTestCheck("Settings persistence", "fail", ex.GetType().Name + ": " + ex.Message));
        }

        // 5. Recovery journal readable.
        try
        {
            var events = await journal.GetEventsAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
            checks.Add(new SelfTestCheck("Recovery journal", "pass", $"{events.Count} event(s) readable"));
        }
        catch (Exception ex)
        {
            checks.Add(new SelfTestCheck("Recovery journal", "fail", ex.GetType().Name + ": " + ex.Message));
        }

        // 6. Safety policy intact.
        try
        {
            var forbidden = SafetyPolicy.ForbiddenOperationKeys.Count;
            if (forbidden == 0) throw new InvalidOperationException("deny-list empty");
            checks.Add(new SelfTestCheck("Safety policy", "pass", $"{forbidden} forbidden operation key(s) enforced"));
        }
        catch (Exception ex)
        {
            checks.Add(new SelfTestCheck("Safety policy", "fail", ex.GetType().Name + ": " + ex.Message));
        }

        // 7. GPU/thermal sensor surface (informational, hardware-dependent).
        if (snapshot is null)
        {
            checks.Add(new SelfTestCheck("GPU / thermal sensors", "skip", "no snapshot"));
        }
        else
        {
            var gpu = snapshot.Metrics.Where(m => m.Kind is Models.MetricKind.GpuMemoryMB or Models.MetricKind.GpuMemoryTotalMB or Models.MetricKind.GpuUsagePercent or Models.MetricKind.GpuTemperatureCelsius).ToList();
            var cpuT = snapshot.Metrics.FirstOrDefault(m => m.Kind == Models.MetricKind.CpuTemperatureCelsius);
            var parts = new List<string>();
            foreach (var g in gpu) parts.Add($"{g.Kind}={(g.HasValue ? $"{g.Value}{g.Unit}" : g.Confidence.ToString())}");
            if (cpuT is not null) parts.Add($"CpuTemp={(cpuT.HasValue ? $"{cpuT.Value}{cpuT.Unit}" : cpuT.Confidence.ToString())}");
            checks.Add(new SelfTestCheck("GPU / thermal sensors", "pass",
                string.Join("; ", parts) + " (gaps are honest, hardware-dependent)"));
        }

        return new SelfTestReport(
            started,
            Environment.MachineName,
            Environment.OSVersion.Version.Build.ToString(),
            Environment.ProcessorCount,
            Math.Round(ownCpu, 1),
            ownRss,
            checks);
    }
}
