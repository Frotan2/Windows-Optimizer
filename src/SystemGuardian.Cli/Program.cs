using SystemGuardian.Cli;
using SystemGuardian.Core;
using SystemGuardian.Core.Abstractions;
using SystemGuardian.Core.Diagnostics;
using SystemGuardian.Core.Models;
using SystemGuardian.Core.Monitoring;
using SystemGuardian.Core.Platform.Windows;
using SystemGuardian.PrivilegeBroker;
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
        case "broker-exec":
            await BrokerExecAsync(validateOnly: false, args.Skip(1).ToArray());
            return;
        case "broker-validate":
            await BrokerExecAsync(validateOnly: true, args.Skip(1).ToArray());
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
        case "selftest":
            await sp.GetRequiredService<IPersistenceStore>().InitializeAsync();
            await SelfTestAsync(sp);
            break;
        case "duplicates":
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(
                await DuplicateFinder.FindAsync(args.Skip(1).FirstOrDefault() ?? Path.GetPathRoot(Environment.SystemDirectory)!)));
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
        case "recovery-recover":
            await RecoveryRecoverAsync(sp);
            break;
        default:
            Console.WriteLine("Usage: guardian <selftest|duplicates <path>|audit|recommend|cleanup-preview|safety-policy|enable-audit|disable-audit|audit-status|recovery-list|recovery-undo <id>|recovery-verify|recovery-recover|broker-exec <Key> [k=v...]|broker-validate <Key> [k=v...]>");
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

static async Task RecoveryRecoverAsync(IServiceProvider sp)
{
    await sp.GetRequiredService<IPersistenceStore>().InitializeAsync();
    var engine = sp.GetRequiredService<IRecoveryEngine>();
    var touched = await engine.RecoverInterruptedAsync();
    if (touched.Count == 0)
    {
        Console.WriteLine("No interrupted transactions found; nothing to recover.");
        return;
    }
    foreach (var r in touched)
        Console.WriteLine($"{r.Id}: {r.State} — {r.StateDetail}");
}

/// <summary>
/// Send a signed request through the privilege broker. Reserved parameters:
/// <c>risk=</c> and <c>reversibility=</c> set the caller declaration the broker
/// validates against its own catalog (the broker rejects under-declared risk and
/// dishonest reversibility, and explains the required value).
/// </summary>
static async Task BrokerExecAsync(bool validateOnly, string[] rest)
{
    if (rest.Length == 0)
    {
        Console.Error.WriteLine("Usage: guardian broker-exec|broker-validate <OperationKey> [risk=<Level>] [reversibility=<Mode>] [name=value ...]");
        Environment.ExitCode = 2;
        return;
    }
    var key = rest[0];
    var risk = RiskLevel.High;      // >= every catalog floor; never Denied by safety
    var reversibility = Reversibility.Automatic;
    var parameters = new Dictionary<string, string>();
    foreach (var pair in rest.Skip(1))
    {
        var idx = pair.IndexOf('=');
        if (idx <= 0) { Console.Error.WriteLine($"Invalid parameter '{pair}'; expected name=value."); Environment.ExitCode = 2; return; }
        var name = pair[..idx];
        var value = pair[(idx + 1)..];
        if (name.Equals("risk", StringComparison.OrdinalIgnoreCase))
        {
            if (!Enum.TryParse<RiskLevel>(value, ignoreCase: true, out risk))
            { Console.Error.WriteLine($"Unknown risk '{value}'."); Environment.ExitCode = 2; return; }
        }
        else if (name.Equals("reversibility", StringComparison.OrdinalIgnoreCase))
        {
            if (!Enum.TryParse<Reversibility>(value, ignoreCase: true, out reversibility))
            { Console.Error.WriteLine($"Unknown reversibility '{value}'."); Environment.ExitCode = 2; return; }
        }
        else parameters[name] = value;
    }

    var plan = new OperationPlan
    {
        OperationKey = key,
        DisplayName = (validateOnly ? "Validate " : "Execute ") + key,
        Risk = risk,
        RequiredPrivilege = PrivilegeRequirement.Elevated,
        Reversibility = reversibility,
        Parameters = parameters
    };
    var client = new BrokerClient(); // per-call pipes are disposed inside the client
    if (validateOnly)
    {
        var validation = await client.ValidateAsync(plan);
        var text = string.Join("; ", validation.Reasons);
        Console.WriteLine(validation.Allowed ? $"OK: {text}" : $"REFUSED: {text}");
        if (!validation.Allowed) Environment.ExitCode = 3;
    }
    else
    {
        var result = await client.ExecuteAsync(plan, Guid.NewGuid().ToString("N"));
        Console.WriteLine(result.Success ? $"OK: {result.Message}" : $"REFUSED: {result.Message}");
        if (result.Metrics is not null)
            foreach (var (k, v) in result.Metrics) Console.WriteLine($"  {k}={v}");
        if (!result.Success) Environment.ExitCode = 3;
    }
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
    {
        Console.WriteLine($"[{r.Risk}/{r.Confidence}] {r.Title} — {r.Reason}");
        if (!string.IsNullOrWhiteSpace(r.ActualImpact)) Console.WriteLine($"  Impact: {r.ActualImpact}");
        if (!string.IsNullOrWhiteSpace(r.MeasurableOutcome)) Console.WriteLine($"  Verify: {r.MeasurableOutcome}");
    }
    if (recs.Count == 0) Console.WriteLine("No recommendations at this time.");
}

static async Task SelfTestAsync(IServiceProvider sp)
{
    var hub = sp.GetRequiredService<MonitoringHub>();
    var store = sp.GetRequiredService<IPersistenceStore>();
    var engine = sp.GetRequiredService<IDecisionEngine>();
    var journal = sp.GetRequiredService<SystemGuardian.Core.Recovery.TransactionJournal>();
    var report = await SelfTest.RunAsync(hub, store, engine, journal);
    foreach (var c in report.Checks)
        Console.WriteLine($"[{c.Status.ToUpperInvariant(),4}] {c.Name}: {c.Detail}");
    Console.WriteLine($"Own process: CPU {report.OwnCpuPercent}% \u2022 RAM {report.OwnWorkingSetMB} MB");
    Console.WriteLine($"Machine {report.Machine} \u2022 Windows build {report.OsBuild} \u2022 {report.LogicalProcessors} logical processors");
    Console.WriteLine(report.AllPassed ? "SELFTEST PASS" : "SELFTEST FAIL");
    var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SystemGuardian");
    Directory.CreateDirectory(dir);
    var path = Path.Combine(dir, "selftest-report.json");
    await File.WriteAllTextAsync(path, System.Text.Json.JsonSerializer.Serialize(report, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine("Report: " + path);
    if (!report.AllPassed) Environment.ExitCode = 1;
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
