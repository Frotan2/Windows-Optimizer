using System.IO;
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

    /// <summary>
    /// Policy floor for the caller-declared risk of each operation. Callers may
    /// declare a HIGHER risk (stricter safety verdict) but never a lower one,
    /// so a same-user client cannot talk the safety gate down.
    /// </summary>
    public static RiskLevel MinimumRisk(string operationKey) => operationKey.ToLowerInvariant() switch
    {
        "disablestartupitem" => RiskLevel.Low,
        "throttleprocess" => RiskLevel.Low,
        "setpowerplan" => RiskLevel.Low,
        "disablescheduledtask" => RiskLevel.Medium,
        "createrestorepoint" => RiskLevel.Medium,
        "uninstallapplication" => RiskLevel.High,
        _ => RiskLevel.Critical
    };

    /// <summary>Structural parameter validation; returns a rejection reason or null.</summary>
    public static string? ValidateParameters(OperationPlan plan)
    {
        if (plan.Parameters is null) return "Missing parameters.";
        if (plan.Parameters.Count > 16) return "Too many parameters.";
        foreach (var (key, value) in plan.Parameters)
        {
            if (string.IsNullOrEmpty(key) || key.Length > 64) return "Invalid parameter name.";
            if (value is null || value.Length > 512) return $"Parameter '{key}' is too long.";
            foreach (var c in value)
                if (char.IsControl(c)) return $"Parameter '{key}' contains control characters.";
        }

        switch (plan.OperationKey.ToLowerInvariant())
        {
            case "disablestartupitem":
            {
                var names = SplitList(plan, "names");
                if (names.Length == 0) return "Parameter 'names' is required.";
                if (names.Length > 32) return "Too many startup names.";
                if (names.Any(n => n.Length > 128)) return "Startup name too long.";
                break;
            }
            case "throttleprocess":
            {
                var pids = SplitList(plan, "pids");
                if (pids.Length == 0) return "Parameter 'pids' is required.";
                if (pids.Length > 64) return "Too many pids.";
                foreach (var pid in pids)
                    if (!int.TryParse(pid, out var parsed) || parsed <= 0) return $"Invalid pid '{pid}'.";
                break;
            }
            case "disablescheduledtask":
            {
                var name = plan.Parameters.GetValueOrDefault("name", string.Empty);
                if (string.IsNullOrWhiteSpace(name)) return "Parameter 'name' is required.";
                if (name.Length > 260) return "Task name too long.";
                if (!name.StartsWith("\\", StringComparison.Ordinal)) return "Task name must be a full path starting with '\\'.";
                break;
            }
            case "setpowerplan":
            {
                var planName = plan.Parameters.GetValueOrDefault("plan", string.Empty).ToLowerInvariant();
                if (planName is not ("balanced" or "high performance" or "power saver"))
                    return "Unknown power plan; only 'balanced', 'high performance' and 'power saver' are supported.";
                break;
            }
            case "uninstallapplication":
            {
                var name = plan.Parameters.GetValueOrDefault("displayName", string.Empty);
                if (string.IsNullOrWhiteSpace(name)) return "Parameter 'displayName' is required.";
                if (name.Length > 256) return "Application name too long.";
                break;
            }
            case "createrestorepoint":
            {
                var description = plan.Parameters.GetValueOrDefault("description", string.Empty);
                if (description.Length > 256) return "Description too long.";
                break;
            }
        }
        return null;
    }

    private static string[] SplitList(OperationPlan plan, string key) =>
        plan.Parameters.GetValueOrDefault(key, string.Empty)
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public Task<OperationResult> ExecuteAsync(OperationPlan plan, CancellationToken ct) =>
        _handlers.TryGetValue(plan.OperationKey, out var h) ? h(plan, ct) : Task.FromResult(OperationResult.Fail($"Unknown operation '{plan.OperationKey}'."));

    private static Task<OperationResult> DisableStartupItemAsync(OperationPlan plan, CancellationToken ct)
    {
        var names = plan.Parameters.GetValueOrDefault("names", "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var locations = new[]
        {
            (Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run"),
            (Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run"),
            (Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce"),
            (Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce")
        };
        int removed = 0;
        foreach (var (root, sub) in locations)
        {
            using var key = root.OpenSubKey(sub, true);
            if (key is null) continue;
            foreach (var n in names)
            {
                if (SafetyPolicy.IsProtectedComponent(n)) continue;
                if (key.GetValue(n) is not null) { key.DeleteValue(n, false); removed++; }
            }
        }
        // Read-back verification: never report success for a value that is still present.
        foreach (var (root, sub) in locations)
        using (var key = root.OpenSubKey(sub))
        {
            foreach (var n in names)
            {
                if (key?.GetValue(n) is not null)
                    return Task.FromResult(OperationResult.Fail($"Startup value '{n}' is still present under {sub}; the change could not be verified."));
            }
        }
        return Task.FromResult(OperationResult.Ok($"Removed {removed} startup entry(ies) (verified absent)."));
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
                if (p.PriorityClass == System.Diagnostics.ProcessPriorityClass.BelowNormal) touched++;
            }
            catch { /* access denied / exited */ }
        }
        return Task.FromResult(OperationResult.Ok($"Lowered priority for {touched} process(es) (temporary, read-back verified)."));
    }

    private static async Task<OperationResult> UninstallApplicationAsync(OperationPlan plan, CancellationToken ct)
    {
        var name = plan.Parameters.GetValueOrDefault("displayName", "");
        if (string.IsNullOrWhiteSpace(name) || SafetyPolicy.IsProtectedComponent(name))
            return OperationResult.Fail("Protected or invalid application.");

        var cmd = FindUninstallCommand(name);
        if (cmd is null) return OperationResult.Fail("Uninstall command not found.");

        // Parse the registry uninstall string explicitly and launch the real
        // executable — never cmd.exe /c (uninstall strings live in user-writable
        // registry hives; a shell would let them inject arbitrary commands).
        if (!TryParseUninstaller(cmd, out var exePath, out var arguments))
            return OperationResult.Fail("Uninstall string is not a recognized executable pattern; refusing to execute it.");

        var psi = new System.Diagnostics.ProcessStartInfo(exePath, arguments + " /quiet /norestart")
        {
            CreateNoWindow = true,
            UseShellExecute = false
        };
        int exitCode;
        try
        {
            using var proc = System.Diagnostics.Process.Start(psi)!;
            await proc.WaitForExitAsync(ct).ConfigureAwait(false);
            exitCode = proc.ExitCode;
        }
        catch (Exception ex)
        {
            return OperationResult.Fail("Uninstaller failed to start: " + ex.Message);
        }
        if (exitCode != 0) return OperationResult.Fail($"Uninstall exited with code {exitCode}.");
        // Read-back: the application's uninstall entry must be gone.
        if (FindUninstallCommand(name) is not null)
            return OperationResult.Fail($"Uninstall of {name} ran, but its uninstall entry is still present; the result could not be verified.");
        return OperationResult.Ok($"Uninstalled {name} (entry no longer present).");
    }

    /// <summary>
    /// Explicit uninstall-string parsing: quoted executable, the MSI pattern
    /// (MsiExec.exe, resolved through PATH), or a rooted .exe with optional
    /// arguments. Everything else is refused — no shell interpretation.
    /// </summary>
    private static bool TryParseUninstaller(string uninstallString, out string exePath, out string arguments)
    {
        exePath = string.Empty;
        arguments = string.Empty;
        var raw = uninstallString.Trim();
        if (raw.Length == 0) return false;

        if (raw.StartsWith('"'))
        {
            var end = raw.IndexOf('"', 1);
            if (end <= 1) return false;
            exePath = raw[1..end];
            arguments = raw[(end + 1)..].Trim();
        }
        else
        {
            var firstSpace = raw.IndexOf(' ');
            if (firstSpace < 0) { exePath = raw; arguments = string.Empty; }
            else { exePath = raw[..firstSpace]; arguments = raw[(firstSpace + 1)..].Trim(); }
        }

        if (string.IsNullOrWhiteSpace(exePath)) return false;
        if (exePath.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return false;
        if (Path.GetFileName(exePath).Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase))
            return true; // MSI pattern: resolved through the system PATH.
        return Path.IsPathRooted(exePath)
            && exePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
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
        // Privilege-level guard: only Microsoft system tasks are in scope (the
        // client policy blocks others too; this is the second gate).
        if (!name.StartsWith("\\Microsoft\\", StringComparison.OrdinalIgnoreCase))
            return Task.FromResult(OperationResult.Fail("Only \\Microsoft\\ scheduled tasks may be changed through the broker."));
        using var ts = new TaskService();
        var task = ts.GetTask(name);
        if (task is null) return Task.FromResult(OperationResult.Fail("Task not found."));
        task.Enabled = false;
        // Read-back verification: never report success unless the change stuck.
        var actual = ts.GetTask(name);
        if (actual is null || actual.Enabled)
            return Task.FromResult(OperationResult.Fail($"Task '{name}' could not be disabled (read-back did not confirm)."));
        return Task.FromResult(OperationResult.Ok($"Disabled scheduled task '{name}' (read-back verified)."));
    }

    private static async Task<OperationResult> SetPowerPlanAsync(OperationPlan plan, CancellationToken ct)
    {
        var planName = plan.Parameters.GetValueOrDefault("plan", "Balanced");
        var guid = planName.ToLowerInvariant() switch
        {
            "high performance" => "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c",
            "power saver" => "a1841308-3541-4fab-bc81-f71556f20b4a",
            "balanced" => "381b4222-f694-41f0-9685-ff5bb260df2e",
            _ => null // unknown names must fail loudly (no silent fallback)
        };
        if (guid is null)
            return OperationResult.Fail($"Unknown power plan '{planName}'. Supported: 'balanced', 'high performance', 'power saver'.");
        var psi = new System.Diagnostics.ProcessStartInfo("powercfg", $"/setactive {guid}")
        {
            CreateNoWindow = true,
            UseShellExecute = false
        };
        using var proc = System.Diagnostics.Process.Start(psi)!;
        await proc.WaitForExitAsync(ct).ConfigureAwait(false);
        if (proc.ExitCode != 0) return OperationResult.Fail("powercfg failed.");
        // Read-back verification: the active scheme must be the one we set.
        var verify = new System.Diagnostics.ProcessStartInfo("powercfg", "/getactivescheme")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true
        };
        using var verifyProc = System.Diagnostics.Process.Start(verify)!;
        var active = await verifyProc.StandardOutput.ReadToEndAsync(ct).ConfigureAwait(false);
        await verifyProc.WaitForExitAsync(ct).ConfigureAwait(false);
        if (!active.Contains(guid, StringComparison.OrdinalIgnoreCase))
            return OperationResult.Fail($"Power plan change could not be verified (active scheme: {active.Trim()}).");
        return OperationResult.Ok($"Power plan set to {planName} (verified active).");
    }

    private static Task<OperationResult> CreateRestorePointAsync(OperationPlan plan, CancellationToken ct)
    {
        var id = RestorePointHelper.Create(plan.Parameters.GetValueOrDefault("description", "System Guardian"));
        return Task.FromResult(id is null ? OperationResult.Fail("Restore point creation unavailable.") : OperationResult.Ok($"Restore point {id} created."));
    }
}
