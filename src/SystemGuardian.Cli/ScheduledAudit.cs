using System.IO;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Win32.TaskScheduler;
using SystemGuardian.Core.Abstractions;
using SystemGuardian.Core.Models;
using SystemGuardian.Core.Platform.Windows;

namespace SystemGuardian.Cli;

// A user-owned, least-privilege audit. Separate one-shot or time-limited Temp policy consent is required for cleanup.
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

    private static string InstallRoot
    {
        get
        {
            var exe = Environment.ProcessPath ?? throw new InvalidOperationException("Executable path unavailable.");
            var name = Path.GetFileName(exe);
            if (name is not ("guardian.exe" or "guardian-worker.exe" or "SystemGuardian.exe"))
                throw new InvalidOperationException("Use the installed System Guardian application.");
            var directory = Path.GetDirectoryName(exe) ?? throw new InvalidOperationException("Executable directory unavailable.");
            if (name == "SystemGuardian.exe" && !string.Equals(Path.GetFileName(directory), "app", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Use the installed desktop application.");
            return Path.GetFullPath(Path.Combine(directory, ".."));
        }
    }
    private static string Exe => Path.Combine(InstallRoot, "worker", "guardian-worker.exe");
    private static string LegacyExe => Path.Combine(InstallRoot, "cli", "guardian.exe");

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
            && (string.Equals(action.Path, Exe, StringComparison.OrdinalIgnoreCase) || string.Equals(action.Path, LegacyExe, StringComparison.OrdinalIgnoreCase))
            && string.Equals(action.Arguments, "scheduled-audit", StringComparison.Ordinal);
    }

    internal static void Enable(bool activeMonitoring = false)
    {
        if (!File.Exists(Exe)) throw new InvalidOperationException("Scheduled worker is missing. Repair the installation.");
        using var ts = new TaskService();
        var existing = ts.GetTask(Name);
        if (existing is not null)
        {
            if (!IsOwned(existing)) throw new InvalidOperationException("A conflicting task exists. No changes were made.");
            if (existing.Definition.Settings.RunOnlyIfIdle == activeMonitoring)
            {
                if (existing.State == TaskState.Running) throw new InvalidOperationException("Audit is running. Try again after it finishes.");
                var definition = existing.Definition;
                definition.Settings.Enabled = true;
                definition.Settings.RunOnlyIfIdle = !activeMonitoring;
                definition.Settings.DisallowStartIfOnBatteries = true;
                definition.Settings.StopIfGoingOnBatteries = true;
                definition.Settings.WakeToRun = false;
                definition.Settings.StartWhenAvailable = false;
                definition.Settings.ExecutionTimeLimit = TimeSpan.FromMinutes(2);
                definition.Settings.MultipleInstances = TaskInstancesPolicy.IgnoreNew;
                definition.Triggers.Clear();
                var frequent = new DailyTrigger { StartBoundary = DateTime.Now.AddMinutes(2), DaysInterval = 1 };
                frequent.Repetition.Interval = activeMonitoring ? TimeSpan.FromMinutes(15) : TimeSpan.FromHours(1);
                frequent.Repetition.Duration = TimeSpan.FromDays(1);
                definition.Triggers.Add(frequent);
                using var identity = WindowsIdentity.GetCurrent();
                ts.RootFolder.RegisterTaskDefinition(Name, definition, TaskCreation.Update, identity.Name, null, TaskLogonType.InteractiveToken);
            }
            else existing.Enabled = true;
            if (existing.Definition.Actions[0] is ExecAction action && string.Equals(action.Path, LegacyExe, StringComparison.OrdinalIgnoreCase))
                Console.WriteLine("Legacy audit retained. Disable and enable once to switch to the new windowless worker.");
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
            td.Settings.RunOnlyIfIdle = !activeMonitoring;
            td.Settings.WakeToRun = false;
            td.Settings.StartWhenAvailable = false;
            td.Settings.ExecutionTimeLimit = TimeSpan.FromMinutes(2);
            td.Settings.MultipleInstances = TaskInstancesPolicy.IgnoreNew;
            var trigger = new DailyTrigger { StartBoundary = DateTime.Now.AddMinutes(10), DaysInterval = 1 };
            trigger.Repetition.Interval = activeMonitoring ? TimeSpan.FromMinutes(15) : TimeSpan.FromHours(1);
            trigger.Repetition.Duration = TimeSpan.FromDays(1);
            td.Triggers.Add(trigger);
            td.Actions.Add(new ExecAction(Exe, "scheduled-audit", Path.GetDirectoryName(Exe)));
            ts.RootFolder.RegisterTaskDefinition(Name, td, TaskCreation.Create, id.Name, null, TaskLogonType.InteractiveToken);
        }
        var check = ts.GetTask(Name);
        if (check is null || !IsOwned(check) || !check.Enabled)
            throw new InvalidOperationException("Scheduled audit could not be verified.");
        if (check.Definition.Settings.RunOnlyIfIdle == activeMonitoring) throw new InvalidOperationException("Requested monitoring mode could not be verified.");
        Console.WriteLine(check.Definition.Settings.RunOnlyIfIdle
            ? "Scheduled audit enabled: idle and AC power."
            : "Active monitoring enabled: approximately every 15 minutes while signed in and plugged in. No continuous resident process.");
        Console.WriteLine("Cleanup requires separate one-shot or limited recurring policy consent and idle/workload checks.");
    }

    internal static void Disable()
    {
        // First disable the owned task, then cancel pending work. Never modify a conflicting task.
        using var ts = new TaskService();
        var task = ts.GetTask(Name);
        if (task is null) { _ = new DeferredCleanup().Cancel(); _ = new AutomaticTempPolicy().Disable(); Console.WriteLine("Scheduled audit is off."); return; }
        if (!IsOwned(task)) throw new InvalidOperationException("A conflicting task exists. It was not modified.");
        task.Enabled = false;
        if (task.State == TaskState.Running) task.Stop();
        ts.RootFolder.DeleteTask(Name);
        if (ts.GetTask(Name) is not null) throw new InvalidOperationException("Scheduled audit removal could not be verified.");
        _ = new DeferredCleanup().Cancel();
        _ = new AutomaticTempPolicy().Disable();
        Console.WriteLine("Scheduled audit disabled and removed; cleanup authorizations cancelled. Previous local report retained.");
    }

    // Read the actual owned task, never a configuration flag for an uninstalled service.
    internal static bool IsMonitoringEnabled()
    {
        using var ts = new TaskService();
        var task = ts.GetTask(Name);
        if (task is not null && !IsOwned(task)) throw new InvalidOperationException("Conflicting task detected; no changes made.");
        return task?.Enabled == true;
    }

    internal static void Status()
    {
        using var ts = new TaskService();
        var task = ts.GetTask(Name);
        if (task is not null && !IsOwned(task)) throw new InvalidOperationException("Conflicting task detected; no changes made.");
        Console.WriteLine(task?.Enabled == true ? (task.Definition.Settings.RunOnlyIfIdle ? "Scheduled audit: ON (idle, AC power, signed in)." : "Active monitoring: ON (AC power, signed in).") : "Scheduled audit: OFF.");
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
                if (r.TryGetProperty("diskFreeGiB", out var disk) && disk.ValueKind == JsonValueKind.Number)
                    Console.WriteLine($"System drive free: {disk.GetDouble():N1} GiB");
                if (r.TryGetProperty("history", out var history) && history.ValueKind == JsonValueKind.Array)
                    Console.WriteLine($"Stored samples: {history.GetArrayLength()} (maximum 48)");
                if (r.TryGetProperty("recommendations", out var tips) && tips.ValueKind == JsonValueKind.Array)
                    foreach (var tip in tips.EnumerateArray()) Console.WriteLine("- " + tip.GetString());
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
        double? freeGiB = null, freePercent = null;
        try
        {
            var root = Path.GetPathRoot(Environment.SystemDirectory);
            if (root is not null)
            {
                var drive = new DriveInfo(root);
                if (drive.IsReady && drive.TotalSize > 0)
                {
                    freeGiB = drive.AvailableFreeSpace / 1073741824.0;
                    freePercent = Math.Clamp(100.0 * drive.AvailableFreeSpace / drive.TotalSize, 0, 100);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        Directory.CreateDirectory(Path.GetDirectoryName(ReportPath)!);
        using var gate = new FileStream(ReportPath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var report = AuditHistory.Append(AuditHistory.Read(ReportPath), new LocalAuditSample(DateTimeOffset.UtcNow, cpu, ram, freeGiB, freePercent));
        var payload = JsonSerializer.Serialize(report, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        var tmp = ReportPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(tmp, payload, timeout.Token).ConfigureAwait(false);
            File.Move(tmp, ReportPath, overwrite: true);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
        // Attribute high memory during a normal audit, including during active use.
        // Keep only the most recent pressure capture; never terminate or trim processes.
        if (MemoryIntelligence.ShouldCapture(ram))
        {
            var pressurePath = Path.Combine(Path.GetDirectoryName(ReportPath)!, "memory-pressure.json");
            var pressureTemp = pressurePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                var memory = MemoryIntelligence.Collect(timeout.Token);
                await File.WriteAllTextAsync(pressureTemp,
                    JsonSerializer.Serialize(new MemoryPressureCapture(DateTimeOffset.UtcNow, memory)), timeout.Token).ConfigureAwait(false);
                File.Move(pressureTemp, pressurePath, overwrite: true);
                PressureHistory.Record(Path.Combine(Path.GetDirectoryName(ReportPath)!, "memory-pressure-history.json"), new MemoryPressureCapture(DateTimeOffset.UtcNow, memory));
            }
            finally { if (File.Exists(pressureTemp)) File.Delete(pressureTemp); }
        }
        var deferred = new DeferredCleanup();
        var deferredState = deferred.Status().State;
        var automatic = new AutomaticTempPolicy();
        // Deferred approvals always take priority. Never run a second batch in the same audit.
        if (deferredState == "Pending" || (deferredState is "None" or "Finished" && AutomaticTempPolicy.SystemTempVolumeLow() && automatic.Status().State == "Enabled"))
        {
            // Revalidate the opted-in task, resource limits, power, input and protected workloads.
            bool Guard()
            {
                try
                {
                    if (!MaintenanceConditions.PowerIdle()) return false;
                    using var freshService = new TaskService();
                    var freshTask = freshService.GetTask(Name);
                    if (freshTask is null || !freshTask.Enabled || !IsOwned(freshTask)) return false;
                    var measured = NativeMetrics.CollectAsync(timeout.Token).GetAwaiter().GetResult();
                    var currentCpu = measured.FirstOrDefault(m => m.Kind == MetricKind.CpuUsagePercent && m.HasValue)?.Value;
                    var currentRam = measured.FirstOrDefault(m => m.Kind == MetricKind.RamUsedPercent && m.HasValue)?.Value;
                    return MaintenanceConditions.Ready(currentCpu, currentRam);
                }
                catch { return false; }
            }
            if (deferredState == "Pending") _ = deferred.RunWhenReady(Guard);
            else _ = automatic.RunWhenReady(Guard);
        }
    }
}
