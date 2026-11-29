using SystemGuardian.Cli;
using SystemGuardian.Core;
using SystemGuardian.Core.Abstractions;
using SystemGuardian.Core.Models;
using SystemGuardian.Core.Monitoring;
using SystemGuardian.Core.Platform.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

var dataDir = Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SystemGuardian");

var services = new ServiceCollection();
services.AddLogging(b => b.AddConsole().SetMinimumLevel(LogLevel.Information));
services.AddSystemGuardianCore(dataDir);
services.AddWindowsPlatform();
await using var sp = services.BuildServiceProvider();
await sp.GetRequiredService<IPersistenceStore>().InitializeAsync();

var argv = args.ToList();
var command = argv.FirstOrDefault() ?? "audit";

try
{
switch (command.ToLowerInvariant())
{
    case "enable-audit":
        ScheduledAudit.Enable();
        break;
    case "disable-audit":
        ScheduledAudit.Disable();
        break;
    case "audit-status":
        ScheduledAudit.Status();
        break;
    case "scheduled-audit":
        await ScheduledAudit.RunAsync(sp.GetRequiredService<IPlatformAdapter>());
        break;
    case "audit":
        await AuditAsync(sp);
        break;
    case "recommend":
        await RecommendAsync(sp);
        break;
    case "cleanup-preview":
        await CleanupPreviewAsync(sp);
        break;
    case "safety-policy":
        ShowSafetyPolicy();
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
    Console.WriteLine($"CPU={snap.Numeric(MetricKind.CpuUsagePercent)}% RAM={snap.Numeric(MetricKind.RamUsedPercent)}% " +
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

static async Task CleanupPreviewAsync(IServiceProvider sp)
{
    var platform = sp.GetRequiredService<IPlatformAdapter>();
    var bytes = await platform.EstimateTempBytesAsync(TimeSpan.FromDays(14));
    Console.WriteLine($"Eligible temporary files (>.tmp/.temp, >14d, writable): {bytes / 1_048_576.0:0.00} MB");
    Console.WriteLine("Preview only. Use Windows Settings > System > Storage for cleanup.");
}

static void ShowSafetyPolicy()
{
    Console.WriteLine("System Guardian never disables: Windows Defender, Firewall, Windows Update,");
    Console.WriteLine("UAC, BitLocker, Secure Boot, recovery services, or essential Windows services.");
}
