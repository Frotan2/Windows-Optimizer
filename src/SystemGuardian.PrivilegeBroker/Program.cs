using System.Security.Principal;
using Microsoft.Extensions.Logging;

namespace SystemGuardian.PrivilegeBroker;

/// <summary>
/// Elevated broker entry point. Runs out-of-process so the UI never holds admin
/// privileges; started on demand (by the product binaries only — caller identity
/// is verified per connection, see CallerIdentity.cs) with --elevate when the
/// caller is not already elevated.
/// </summary>
public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (!IsElevated())
        {
            if (args.Contains("--elevate", StringComparer.OrdinalIgnoreCase))
            {
                // Relaunch elevated exactly once (the elevated instance re-enters
                // without --elevate). The relaunched process will fail the caller
                // identity check for its *parent* — identity is validated for the
                // client connection, not the launcher — so this is safe.
                var exe = Environment.ProcessPath
                    ?? throw new InvalidOperationException("Broker executable path unavailable.");
                var psi = new System.Diagnostics.ProcessStartInfo(exe, "--elevate")
                {
                    UseShellExecute = true,
                    Verb = "runas"
                };
                try
                {
                    using var proc = System.Diagnostics.Process.Start(psi);
                    if (proc is null) return 0;
                    return proc.WaitForExit(30_000) ? proc.ExitCode : 0;
                }
                catch (System.ComponentModel.Win32Exception ex)
                {
                    Console.Error.WriteLine("Elevation was declined: " + ex.Message);
                    return 3;
                }
            }
            Console.Error.WriteLine("Broker must run elevated; relaunch with --elevate.");
            return 1;
        }

        using var loggerFactory = LoggerFactory.Create(builder =>
            builder.AddSimpleConsole(o =>
            {
                o.SingleLine = true;
                o.TimestampFormat = "HH:mm:ss ";
            }).SetMinimumLevel(LogLevel.Information));
        var logger = loggerFactory.CreateLogger<BrokerService>();

        await using var service = new BrokerService(logger);
        var lifetime = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; lifetime.Cancel(); };
        await service.RunAsync(lifetime.Token).ConfigureAwait(false);
        return 0;
    }

    public static bool IsElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
}
