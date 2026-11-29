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
        default:
            Console.WriteLine("Usage: guardian <audit|recommend|cleanup-preview|safety-policy|enable-audit|disable-audit|audit-status>");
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

static string Format(double? value) => value.HasValue ? $"{value.Value:0.0}%" : "Unavailable";

static void ShowSafetyPolicy()
{
    Console.WriteLine("System Guardian never disables: Windows Defender, Firewall, Windows Update,");
    Console.WriteLine("UAC, BitLocker, Secure Boot, recovery services, or essential Windows services.");
}
