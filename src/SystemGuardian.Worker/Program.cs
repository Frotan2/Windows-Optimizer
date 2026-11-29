using Microsoft.Extensions.Logging.Abstractions;
using SystemGuardian.Cli;
using SystemGuardian.Core.Platform.Windows;

if (args.Length != 1 || args[0] != "scheduled-audit") return 2;
try
{
    var platform = new WindowsPlatformAdapter(NullLogger<WindowsPlatformAdapter>.Instance);
    await ScheduledAudit.RunAsync(platform);
    return 0;
}
catch { return 1; }
