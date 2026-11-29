using Microsoft.Extensions.Logging.Abstractions;
using SystemGuardian.Cli;
using SystemGuardian.Core.Platform.Windows;

if (args.Length != 1 || args[0] != "scheduled-audit") return 2;
try
{
    using (var self = System.Diagnostics.Process.GetCurrentProcess())
    {
        try { self.PriorityClass = System.Diagnostics.ProcessPriorityClass.BelowNormal; }
        catch (System.ComponentModel.Win32Exception) { }
    }
    using var platform = new WindowsPlatformAdapter(NullLogger<WindowsPlatformAdapter>.Instance);
    await ScheduledAudit.RunAsync(platform);
    return 0;
}
catch { return 1; }
