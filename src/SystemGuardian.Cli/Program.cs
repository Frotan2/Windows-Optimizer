using SystemGuardian.Cli;
using SystemGuardian.Core;
using SystemGuardian.Core.Abstractions;
using SystemGuardian.Core.Models;
using SystemGuardian.Core.Monitoring;
using SystemGuardian.Core.Platform.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

var command = (args.FirstOrDefault() ?? "audit").ToLowerInvariant();

try
{
    // Task lifecycle must work even if the settings database is missing/corrupt.
    switch (command)
    {
        case "enable-audit": ScheduledAudit.Enable(); return;
        case "enable-active-monitor": ScheduledAudit.Enable(activeMonitoring: true); return;
        case "disable-audit": ScheduledAudit.Disable(); return;
        case "audit-status": ScheduledAudit.Status(); return;
        case "safety-policy": ShowSafetyPolicy(); return;
        case "automatic-temp-status":
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new AutomaticTempPolicy().Status()));
            return;
        case "deferred-status":
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new DeferredCleanup().Status()));
            return;
        case "memory-review":
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(MemoryIntelligence.Collect()));
            return;
        case "disk-review":
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(DiskIntelligence.Scan(args.Skip(1).FirstOrDefault() ?? Path.GetPathRoot(Environment.SystemDirectory)!)));
            return;
        case "smart-review":
            using (var platform = new WindowsPlatformAdapter(Microsoft.Extensions.Logging.Abstractions.NullLogger<WindowsPlatformAdapter>.Instance))
                Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(await SmartReview.CollectAsync(platform)));
            return;
        case "startup-status":
            foreach (var entry in new StartupManager().List()) Console.WriteLine($"{entry.Name}: {entry.State}");
            return;
        case "power-status":
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new PowerPlanManager().Status()));
            return;
        case "benchmark":
            using (var process = System.Diagnostics.Process.GetCurrentProcess())
            {
                var before = process.TotalProcessorTime;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                for (int i = 0; i < 5; i++) await NativeMetrics.CollectAsync();
                sw.Stop(); process.Refresh();
                var cpuMs = (process.TotalProcessorTime - before).TotalMilliseconds;
                Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new {
                    samples = 5, wallMilliseconds = sw.Elapsed.TotalMilliseconds,
                    cpuMilliseconds = cpuMs, averageMachineCpuPercent = 100 * cpuMs / sw.Elapsed.TotalMilliseconds / Environment.ProcessorCount,
                    workingSetMiB = process.WorkingSet64 / 1048576.0,
                    peakWorkingSetMiB = process.PeakWorkingSet64 / 1048576.0,
                    logicalProcessors = Environment.ProcessorCount
                }));
            }
            return;
        case "cleanup-preview":
            var preview = new SafeTempCleaner().Preview();
            Console.WriteLine($"{preview.Items.Count} eligible files; {preview.Items.Sum(f => f.SizeBytes) / 1048576.0:N2} MiB logical size.");
            Console.WriteLine(preview.Limited ? "Preview was bounded. No files changed." : "No files changed. Use the app to select and confirm.");
            return;
    }

    var dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SystemGuardian");
    var services = new ServiceCollection();
    services.AddLogging(b => b.AddConsole().SetMinimumLevel(LogLevel.Warning));
    services.AddSystemGuardianCore(dataDir);
    services.AddWindowsPlatform();
    await using var sp = services.BuildServiceProvider();
    switch (command)
    {
        case "scheduled-audit":
            await ScheduledAudit.RunAsync(sp.GetRequiredService<IPlatformAdapter>());
            break;
        case "audit":
            await AuditAsync(sp);
            break;
        case "recommend":
            await sp.GetRequiredService<IPersistenceStore>().InitializeAsync();
            await RecommendAsync(sp);
            break;
        case "recovery-list":
            await sp.GetRequiredService<IPersistenceStore>().InitializeAsync();
            await RecoveryListAsync(sp);
            break;
        case "recovery-undo":
            await sp.GetRequiredService<IPersistenceStore>().InitializeAsync();
            await RecoveryUndoAsync(sp, args.Skip(1).FirstOrDefault() ?? string.Empty);
            break;
        case "recovery-verify":
            await RecoveryVerifyAsync(sp);
            break;
        default:
            Console.WriteLine("Usage: guardian <audit|recommend|cleanup-preview|safety-policy|enable-audit|disable-audit|audit-status|recovery-list|recovery-undo <id>|recovery-verify>");
            Environment.ExitCode = 2;
            break;
    }
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex.Message);
    Environment.ExitCode = 1;
}

static async Task AuditAsync(IServiceProvider sp)
{
    var hub = sp.GetRequiredService<MonitoringHub>();
    var snap = await hub.CollectAsync();
    Console.WriteLine($"CPU={Format(snap.Numeric(MetricKind.CpuUsagePercent))} RAM={Format(snap.Numeric(MetricKind.RamUsedPercent))} " +
                      $"Processes={snap.Processes.Count} Startup={snap.StartupItems.Count} Apps={snap.InstalledApps.Count}");
    Console.WriteLine("Security status: open Windows Security for authoritative information; this preview does not certify protection.");
}

static async Task RecommendAsync(IServiceProvider sp)
{
    var hub = sp.GetRequiredService<MonitoringHub>();
    var decisions = sp.GetRequiredService<IDecisionEngine>();
    var store = sp.GetRequiredService<IPersistenceStore>();
    var snap = await hub.CollectAsync();
    var protection = await store.GetProtectionListAsync();
    var recs = await decisions.AnalyzeAsync(snap, protection);
    foreach (var r in recs)
        Console.WriteLine($"[{r.Risk}/{r.Confidence}] {r.Title} — {r.Reason}");
    if (recs.Count == 0) Console.WriteLine("No recommendations at this time.");
}

static async Task RecoveryListAsync(IServiceProvider sp)
{
    var store = sp.GetRequiredService<IPersistenceStore>();
    var records = await store.GetRollbacksAsync();
    foreach (var r in records.OrderByDescending(r => r.CreatedAt))
        Console.WriteLine($"{r.ShortId}  {r.OperationKey}  {r.State}  created={r.CreatedAt:yyyy-MM-dd HH:mm} UTC" +
                          (r.Applied ? $" applied={r.AppliedAt:yyyy-MM-dd HH:mm}" : "") +
                          (r.SystemRestorePointCreated && r.SystemRestorePointId is not null ? $" restorePoint={r.SystemRestorePointId}" : "") +
                          (r.StateDetail is not null ? $" detail={r.StateDetail}" : ""));
    if (records.Count == 0) Console.WriteLine("No recovery records.");
}

static async Task RecoveryUndoAsync(IServiceProvider sp, string idArg)
{
    if (string.IsNullOrWhiteSpace(idArg))
    {
        Console.Error.WriteLine("Usage: guardian recovery-undo <id>");
        Environment.ExitCode = 2;
        return;
    }
    var store = sp.GetRequiredService<IPersistenceStore>();
    var records = await store.GetRollbacksAsync();
    var matches = records.Where(r =>
        r.Id.StartsWith(idArg, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(r.ShortId, idArg, StringComparison.OrdinalIgnoreCase)).ToList();
    if (matches.Count == 0)
    {
        Console.Error.WriteLine($"No recovery record matches '{idArg}'.");
        Environment.ExitCode = 1;
        return;
    }
    if (matches.Count > 1)
    {
        Console.Error.WriteLine($"Id '{idArg}' is ambiguous; use more characters. Candidates: {string.Join(", ", matches.Select(m => m.ShortId))}.");
        Environment.ExitCode = 1;
        return;
    }
    var result = await sp.GetRequiredService<IRecoveryEngine>().UndoAsync(matches[0]);
    Console.WriteLine(result.Success ? $"OK: {result.Message}" : $"FAILED: {result.Message}");
    if (!result.Success) Environment.ExitCode = 1;
}

static async Task RecoveryVerifyAsync(IServiceProvider sp)
{
    var journal = sp.GetRequiredService<SystemGuardian.Core.Recovery.TransactionJournal>();
    var broken = await journal.VerifyChainAsync();
    if (broken is null)
    {
        Console.WriteLine("Transaction journal chain intact.");
        return;
    }
    Console.WriteLine($"Transaction journal chain BROKEN at sequence {broken.Sequence} ({broken.TxId} {broken.Event}).");
    Environment.ExitCode = 1;
}

static string Format(double? value) => value.HasValue ? $"{value.Value:0.0}%" : "Unavailable";

static void ShowSafetyPolicy()
{
    Console.WriteLine("System Guardian never disables: Windows Defender, Firewall, Windows Update,");
    Console.WriteLine("UAC, BitLocker, Secure Boot, recovery services, or essential Windows services.");
}
