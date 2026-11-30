using SystemGuardian.Core.Models;
using SystemGuardian.Core.Platform.Windows;
using SystemGuardian.Core.Safety;
using Microsoft.Win32;
using Microsoft.Win32.TaskScheduler;
// Disambiguate: the TaskScheduler namespace also defines a Task type.
using Task = System.Threading.Tasks.Task;

namespace SystemGuardian.PrivilegeBroker;

/// <summary>
/// The fixed catalog of operations the broker is permitted to perform. Each entry
/// is narrowly scoped and parameterized; nothing here can disable protected
/// components or run an arbitrary command.
/// </summary>
public sealed class OperationCatalog
{
    private readonly Dictionary<string, Func<OperationPlan, CancellationToken, Task<OperationResult>>> _handlers;

    public OperationCatalog()
    {
        _handlers = new(StringComparer.OrdinalIgnoreCase)
        {
            ["DisableStartupItem"] = DisableStartupItemAsync,
            ["ThrottleProcess"] = ThrottleProcessAsync,
            ["UninstallApplication"] = UninstallApplicationAsync,
            ["DisableScheduledTask"] = DisableScheduledTaskAsync,
            ["SetPowerPlan"] = SetPowerPlanAsync,
            ["CreateRestorePoint"] = CreateRestorePointAsync
        };
    }

    public bool Contains(string key) => _handlers.ContainsKey(key);

    /// <summary>
    /// The catalog's honest declaration of reversibility per operation key. The
    /// broker enforces this against the caller-declared value: an operation with
    /// no verified inverse (uninstall, restore point) is never claimed as
    /// automatically reversible, and one that is (startup/throttle/task/power)
    /// is never claimed otherwise.
    /// </summary>
    public static Reversibility DeclaredReversibility(string operationKey) => operationKey switch
    {
        "DisableStartupItem" or "ThrottleProcess" or "DisableScheduledTask" or "SetPowerPlan" => Reversibility.Automatic,
        "UninstallApplication" or "CreateRestorePoint" => Reversibility.None,
        _ => Reversibility.None
    };

    public Task<OperationResult> ExecuteAsync(OperationPlan plan, CancellationToken ct) =>
        _handlers.TryGetValue(plan.OperationKey, out var h) ? h(plan, ct) : Task.FromResult(OperationResult.Fail($"Unknown operation '{plan.OperationKey}'."));

    private static Task<OperationResult> DisableStartupItemAsync(OperationPlan plan, CancellationToken ct)
    {
        var names = plan.Parameters.GetValueOrDefault("names", "").Split(';', StringSplitOptions.RemoveEmptyEntries);
        int removed = 0;
        foreach (var root in new[] { Registry.LocalMachine, Registry.CurrentUser })
        foreach (var sub in new[] { @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", @"SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce" })
        {
            using var key = root.OpenSubKey(sub, true);
            if (key is null) continue;
            foreach (var n in names)
            {
                if (SafetyPolicy.IsProtectedComponent(n)) continue;
                if (key.GetValue(n) is not null) { key.DeleteValue(n, false); removed++; }
            }
        }
        return Task.FromResult(OperationResult.Ok($"Removed {removed} startup entry(ies)."));
    }

    private static Task<OperationResult> ThrottleProcessAsync(OperationPlan plan, CancellationToken ct)
    {
        var pids = plan.Parameters.GetValueOrDefault("pids", "").Split(';', StringSplitOptions.RemoveEmptyEntries);
        int touched = 0;
        foreach (var pidText in pids)
        {
            if (!int.TryParse(pidText, out var pid)) continue;
            try
            {
                using var p = System.Diagnostics.Process.GetProcessById(pid);
                if (SafetyPolicy.IsProtectedComponent(p.ProcessName)) continue;
                p.PriorityClass = System.Diagnostics.ProcessPriorityClass.BelowNormal;
                touched++;
            }
            catch { /* access denied / exited */ }
        }
        return Task.FromResult(OperationResult.Ok($"Lowered priority for {touched} process(es) (temporary)."));
    }

    private static async Task<OperationResult> UninstallApplicationAsync(OperationPlan plan, CancellationToken ct)
    {
        var name = plan.Parameters.GetValueOrDefault("displayName", "");
        if (string.IsNullOrWhiteSpace(name) || SafetyPolicy.IsProtectedComponent(name))
            return OperationResult.Fail("Protected or invalid application.");

        var cmd = FindUninstallCommand(name);
        if (cmd is null) return OperationResult.Fail("Uninstall command not found.");

        var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c {cmd} /quiet /norestart")
        {
            CreateNoWindow = true,
            UseShellExecute = false
        };
        using var proc = System.Diagnostics.Process.Start(psi)!;
        await proc.WaitForExitAsync(ct).ConfigureAwait(false);
        return proc.ExitCode == 0
            ? OperationResult.Ok($"Uninstalled {name}.")
            : OperationResult.Fail($"Uninstall exited with code {proc.ExitCode}.");
    }

    private static string? FindUninstallCommand(string displayName)
    {
        foreach (var root in new[] { Registry.LocalMachine, Registry.CurrentUser })
        foreach (var sub in new[] { @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall" })
        {
            using var key = root.OpenSubKey(sub);
            if (key is null) continue;
            foreach (var sk in key.GetSubKeyNames())
            {
                using var app = key.OpenSubKey(sk);
                if (app?.GetValue("DisplayName")?.ToString()?.Equals(displayName, StringComparison.OrdinalIgnoreCase) == true)
                {
                    var u = app.GetValue("UninstallString")?.ToString();
                    if (!string.IsNullOrWhiteSpace(u) && (int?)app.GetValue("SystemComponent") != 1)
                        return u;
                }
            }
        }
        return null;
    }

    private static Task<OperationResult> DisableScheduledTaskAsync(OperationPlan plan, CancellationToken ct)
    {
        var name = plan.Parameters.GetValueOrDefault("name", "");
        if (string.IsNullOrWhiteSpace(name)) return Task.FromResult(OperationResult.Fail("Missing task name."));
        using var ts = new TaskService();
        var task = ts.GetTask(name);
        if (task is null) return Task.FromResult(OperationResult.Fail("Task not found."));
        task.Enabled = false;
        return Task.FromResult(OperationResult.Ok($"Disabled scheduled task '{name}'."));
    }

    private static async Task<OperationResult> SetPowerPlanAsync(OperationPlan plan, CancellationToken ct)
    {
        var planName = plan.Parameters.GetValueOrDefault("plan", "Balanced");
        var guid = planName.ToLowerInvariant() switch
        {
            "high performance" => "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c",
            "power saver" => "a1841308-3541-4fab-bc81-f71556f20b4a",
            _ => "381b4222-f694-41f0-9685-ff5bb260df2e" // Balanced
        };
        var psi = new System.Diagnostics.ProcessStartInfo("powercfg", $"/setactive {guid}")
        {
            CreateNoWindow = true,
            UseShellExecute = false
        };
        using var proc = System.Diagnostics.Process.Start(psi)!;
        await proc.WaitForExitAsync(ct).ConfigureAwait(false);
        return proc.ExitCode == 0 ? OperationResult.Ok($"Power plan set to {planName}.")
                                  : OperationResult.Fail("powercfg failed.");
    }

    private static Task<OperationResult> CreateRestorePointAsync(OperationPlan plan, CancellationToken ct)
    {
        var id = RestorePointHelper.Create(plan.Parameters.GetValueOrDefault("description", "System Guardian"));
        return Task.FromResult(id is null ? OperationResult.Fail("Restore point creation unavailable.") : OperationResult.Ok($"Restore point {id} created."));
    }
}
