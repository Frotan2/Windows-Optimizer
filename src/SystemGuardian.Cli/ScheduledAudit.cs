using System.Security.Principal;
using System.Text.Json;
using Microsoft.Win32.TaskScheduler;
using SystemGuardian.Core.Abstractions;
using SystemGuardian.Core.Models;

namespace SystemGuardian.Cli;

// A user-owned, least-privilege, opt-in scheduled audit. It never applies optimizations.
// The task is identified by SID and exact executable, argument and principal. A conflicting
// task is never replaced or deleted. It runs only in the signed-in user's session.
internal static class ScheduledAudit
{
    internal static string Name
    {
        get
        {
            using var id = WindowsIdentity.GetCurrent();
            return "SystemGuardian-Audit-" + (id.User?.Value ?? throw new InvalidOperationException("Cannot identify current Windows user."));
        }
    }

    private static string Exe
    {
        get
        {
            var exe = Environment.ProcessPath ?? throw new InvalidOperationException("Executable path unavailable.");
            if (!string.Equals(Path.GetFileName(exe), "guardian.exe", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Use the published guardian.exe to manage scheduled audits.");
            return Path.GetFullPath(exe);
        }
    }

    private static string ReportPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SystemGuardian", "scheduled-audit.json");

    private static bool IsOwned(Microsoft.Win32.TaskScheduler.Task task)
    {
        using var id = WindowsIdentity.GetCurrent();
        var principal = task.Definition.Principal;
        var user = principal.UserId;
        var ownUser = string.Equals(user, id.Name, StringComparison.OrdinalIgnoreCase)
            || string.Equals(user, id.User?.Value, StringComparison.OrdinalIgnoreCase);
        if (!ownUser && !string.IsNullOrWhiteSpace(user))
        {
            try { ownUser = new NTAccount(user).Translate(typeof(SecurityIdentifier)).Equals(id.User); }
            catch (IdentityNotMappedException) { }
        }
        return ownUser && principal.LogonType == TaskLogonType.InteractiveToken
            && principal.RunLevel == TaskRunLevel.LUA
            && task.Definition.Actions.Count == 1
            && task.Definition.Actions[0] is ExecAction action
            && string.Equals(action.Path, Exe, StringComparison.OrdinalIgnoreCase)
            && string.Equals(action.Arguments, "scheduled-audit", StringComparison.Ordinal);
    }

    internal static void Enable()
    {
        using var ts = new TaskService();
        var existing = ts.GetTask(Name);
        if (existing is not null)
        {
            if (!IsOwned(existing)) throw new InvalidOperationException("A conflicting task exists. No changes were made.");
            existing.Enabled = true;
        }
        else
        {
            using var id = WindowsIdentity.GetCurrent();
            var td = ts.NewTask();
            td.RegistrationInfo.Description = "System Guardian opt-in local read-only audit. No system changes.";
            td.Principal.UserId = id.Name;
            td.Principal.LogonType = TaskLogonType.InteractiveToken;
            td.Principal.RunLevel = TaskRunLevel.LUA;
            td.Settings.DisallowStartIfOnBatteries = true;
            td.Settings.StopIfGoingOnBatteries = true;
            td.Settings.RunOnlyIfIdle = true;
            td.Settings.WakeToRun = false;
            td.Settings.StartWhenAvailable = false;
            td.Settings.ExecutionTimeLimit = TimeSpan.FromMinutes(2);
            td.Settings.MultipleInstances = TaskInstancesPolicy.IgnoreNew;
            var trigger = new DailyTrigger { StartBoundary = DateTime.Now.AddMinutes(10), DaysInterval = 1 };
            trigger.Repetition.Interval = TimeSpan.FromHours(1);
            trigger.Repetition.Duration = TimeSpan.FromDays(1);
            td.Triggers.Add(trigger);
            td.Actions.Add(new ExecAction(Exe, "scheduled-audit", Path.GetDirectoryName(Exe)));
            ts.RootFolder.RegisterTaskDefinition(Name, td, TaskCreation.Create, id.Name, null, TaskLogonType.InteractiveToken);
        }
        var check = ts.GetTask(Name);
        if (check is null || !IsOwned(check) || !check.Enabled)
            throw new InvalidOperationException("Scheduled audit could not be verified.");
        Console.WriteLine("Scheduled audit enabled. Hourly when signed in, idle and on AC power; no system changes.");
    }

    internal static void Disable()
    {
        using var ts = new TaskService();
        var task = ts.GetTask(Name);
        if (task is null) { Console.WriteLine("Scheduled audit is off."); return; }
        if (!IsOwned(task)) throw new InvalidOperationException("A conflicting task exists. It was not modified.");
        task.Enabled = false;
        if (task.State == TaskState.Running) task.Stop();
        ts.RootFolder.DeleteTask(Name);
        if (ts.GetTask(Name) is not null) throw new InvalidOperationException("Scheduled audit removal could not be verified.");
        Console.WriteLine("Scheduled audit disabled and removed. Previous local report retained.");
    }

    internal static void Status()
    {
        using var ts = new TaskService();
        var task = ts.GetTask(Name);
        if (task is not null && !IsOwned(task)) throw new InvalidOperationException("Conflicting task detected; no changes made.");
        Console.WriteLine(task?.Enabled == true ? "Scheduled audit: ON (idle, AC power, signed in)." : "Scheduled audit: OFF.");
        if (File.Exists(ReportPath))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(ReportPath));
                var r = doc.RootElement;
                string Percent(string key) => r.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number
                    ? value.GetDouble().ToString("0.0") + "%" : "Unavailable";
                Console.WriteLine("Last local audit: " + r.GetProperty("timestamp").GetString());
                Console.WriteLine("CPU: " + Percent("cpuPercent") + " | RAM: " + Percent("ramPercent"));
            }
            catch { Console.WriteLine("Last local report is unavailable or unreadable."); }
        }
    }

    internal static async System.Threading.Tasks.Task RunAsync(IPlatformAdapter platform)
    {
        using var ts = new TaskService();
        var task = ts.GetTask(Name);
        if (task is null || !task.Enabled || !IsOwned(task)) return;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var metrics = await platform.CollectMetricsAsync(timeout.Token).ConfigureAwait(false);
        var cpu = metrics.FirstOrDefault(m => m.Kind == MetricKind.CpuUsagePercent && m.HasValue)?.Value;
        var ram = metrics.FirstOrDefault(m => m.Kind == MetricKind.RamUsedPercent && m.HasValue)?.Value;
        if (cpu is null && ram is null) throw new InvalidOperationException("No usable metrics were collected.");
        // Only the latest aggregate is retained; no process names, telemetry or user file enumeration.
        var payload = JsonSerializer.Serialize(new { timestamp = DateTimeOffset.UtcNow, cpuPercent = cpu, ramPercent = ram });
        Directory.CreateDirectory(Path.GetDirectoryName(ReportPath)!);
        var tmp = ReportPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(tmp, payload, timeout.Token).ConfigureAwait(false);
            File.Move(tmp, ReportPath, overwrite: true);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }
}
