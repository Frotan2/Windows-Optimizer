using System.Diagnostics;
using System.Security.Principal;
using Microsoft.Win32;
using Microsoft.Win32.TaskScheduler;
using SystemGuardian.Core.Models;
using SystemGuardian.Core.Platform.Windows;
using Xunit;
using Task = System.Threading.Tasks.Task;

namespace SystemGuardian.Windows.Tests;

/// <summary>
/// End-to-end executor transactions: registry startup values (fake store),
/// power plans (fake backend), own-process priority, and a real temp scheduled
/// task in its own folder. Each roundtrip proves capture → apply → read-back →
/// invert → read-back without touching anything the product must not touch.
/// </summary>
public sealed class RecoveryTransactionsTests
{
    private static OperationPlan Plan(string key, Dictionary<string, string> parameters) => new()
    {
        OperationKey = key,
        DisplayName = key,
        Risk = RiskLevel.Low,
        RequiredPrivilege = PrivilegeRequirement.StandardUser,
        Reversibility = Reversibility.Automatic,
        Parameters = parameters
    };

    // ---------- DisableStartupItem ----------

    /// <summary>In-memory <see cref="IStartupRunStore"/> keyed by (hive, subkey, name).</summary>
    private sealed class FakeStartupStore : IStartupRunStore
    {
        public Dictionary<(RegistryHive Hive, string Sub, string Name), StartupRunValue> Values { get; } = new();

        public StartupRunValue? Read(RegistryHive hive, string subKey, string name) =>
            Values.TryGetValue((hive, subKey, name), out var value) ? value : null;

        public void Delete(RegistryHive hive, string subKey, string name) => Values.Remove((hive, subKey, name));

        public void Write(RegistryHive hive, string subKey, string name, RegistryValueKind kind, string data) =>
            Values[(hive, subKey, name)] = new StartupRunValue(kind, data);
    }

    private const string RunKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string RunOnceKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce";

    [Fact]
    public async Task Startup_value_roundtrips_with_exact_kind_and_raw_data()
    {
        var store = new FakeStartupStore();
        store.Values[(RegistryHive.CurrentUser, RunKey, "TestApp")] =
            new StartupRunValue(RegistryValueKind.String, @"C:\Test\app.exe");
        store.Values[(RegistryHive.LocalMachine, RunOnceKey, "TestApp")] =
            new StartupRunValue(RegistryValueKind.ExpandString, @"%APPDATA%\app.exe");
        var exec = new StartupItemExecutor(store);
        var plan = Plan("DisableStartupItem", new() { ["names"] = "TestApp" });

        var before = await exec.CaptureStateAsync(plan);
        Assert.Equal(2, before.Count);
        Assert.Equal(@"String|C:\Test\app.exe", before["HKCU:Run:TestApp"]);
        Assert.Equal(@"ExpandString|%APPDATA%\app.exe", before["HKLM:RunOnce:TestApp"]);

        await exec.ApplyAsync(plan);
        Assert.Empty(store.Values); // deleted from both locations
        var applied = await exec.CaptureStateAsync(plan);
        Assert.True(await exec.IsAppliedAsync(plan, before, applied), "read-back must show the value absent everywhere");

        await exec.InvertAsync(plan, before);
        Assert.Equal(2, store.Values.Count);
        Assert.Equal(RegistryValueKind.String, store.Values[(RegistryHive.CurrentUser, RunKey, "TestApp")].Kind);
        Assert.Equal(RegistryValueKind.ExpandString, store.Values[(RegistryHive.LocalMachine, RunOnceKey, "TestApp")].Kind);
        Assert.Equal(@"%APPDATA%\app.exe", store.Values[(RegistryHive.LocalMachine, RunOnceKey, "TestApp")].Data);
        var restored = await exec.CaptureStateAsync(plan);
        Assert.True(await exec.IsRevertedAsync(plan, before, restored), "state must match the captured snapshot exactly");
    }

    [Fact]
    public async Task Protected_name_throws_before_any_delete()
    {
        var store = new FakeStartupStore();
        store.Values[(RegistryHive.CurrentUser, RunKey, "SafeApp")] =
            new StartupRunValue(RegistryValueKind.String, @"C:\Safe\app.exe");
        store.Values[(RegistryHive.CurrentUser, RunKey, "MsMpEng")] =
            new StartupRunValue(RegistryValueKind.String, @"C:\Defender\MsMpEng.exe");
        var exec = new StartupItemExecutor(store);
        var plan = Plan("DisableStartupItem", new() { ["names"] = "SafeApp;MsMpEng" });

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => exec.ApplyAsync(plan));
        Assert.Contains("protected system component", ex.Message, StringComparison.OrdinalIgnoreCase);
        // Validation runs before phase 2: neither value was deleted.
        Assert.Equal(2, store.Values.Count);
    }

    [Fact]
    public async Task Unsupported_value_kind_throws_before_any_delete()
    {
        var store = new FakeStartupStore();
        store.Values[(RegistryHive.CurrentUser, RunKey, "DwordApp")] =
            new StartupRunValue(RegistryValueKind.DWord, "1");
        store.Values[(RegistryHive.CurrentUser, RunKey, "SafeApp")] =
            new StartupRunValue(RegistryValueKind.String, @"C:\Safe\app.exe");
        var exec = new StartupItemExecutor(store);
        var plan = Plan("DisableStartupItem", new() { ["names"] = "DwordApp;SafeApp" });

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => exec.ApplyAsync(plan));
        Assert.Contains("unsupported kind", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, store.Values.Count); // nothing was changed
    }

    // ---------- SetPowerPlan ----------

    private sealed class FakePlans : IPowerPlans
    {
        public Guid Active = PowerPlanManager.HighPerformance;
        public Guid Current() => Active;
        public string Name(Guid plan) => plan.ToString();
        public void Set(Guid plan) => Active = plan;
    }

    [Fact]
    public async Task Power_plan_roundtrips_between_the_two_standard_plans()
    {
        var plans = new FakePlans();
        var exec = new PowerPlanExecutor(plans);
        var plan = Plan("SetPowerPlan", new() { ["plan"] = "balanced" });

        var before = await exec.CaptureStateAsync(plan);
        Assert.Equal(PowerPlanManager.HighPerformance.ToString(), before["active"]);

        await exec.ApplyAsync(plan);
        Assert.Equal(PowerPlanManager.Balanced, plans.Active);
        var applied = await exec.CaptureStateAsync(plan);
        Assert.True(await exec.IsAppliedAsync(plan, before, applied));

        await exec.InvertAsync(plan, before);
        Assert.Equal(PowerPlanManager.HighPerformance, plans.Active);
        var restored = await exec.CaptureStateAsync(plan);
        Assert.True(await exec.IsRevertedAsync(plan, before, restored));

        // Only the two existing standard plans are selectable.
        var bogus = plan with { Parameters = new Dictionary<string, string> { ["plan"] = "power saver" } };
        await Assert.ThrowsAsync<InvalidOperationException>(() => exec.ApplyAsync(bogus));
    }

    // ---------- ThrottleProcess ----------

    [Fact]
    public async Task Own_process_priority_roundtrips_and_restores_in_finally()
    {
        var exec = new ProcessPriorityExecutor();
        var plan = Plan("ThrottleProcess", new() { ["pids"] = Environment.ProcessId.ToString() });
        ProcessPriorityClass original;
        using (var self = Process.GetCurrentProcess()) original = self.PriorityClass;

        try
        {
            var before = await exec.CaptureStateAsync(plan);
            Assert.Single(before);

            await exec.ApplyAsync(plan);
            using (var self = Process.GetCurrentProcess())
                Assert.Equal(ProcessPriorityClass.BelowNormal, self.PriorityClass);
            var applied = await exec.CaptureStateAsync(plan);
            Assert.True(await exec.IsAppliedAsync(plan, before, applied));

            await exec.InvertAsync(plan, before);
            var restored = await exec.CaptureStateAsync(plan);
            Assert.True(await exec.IsRevertedAsync(plan, before, restored));
        }
        finally
        {
            using var self = Process.GetCurrentProcess();
            self.PriorityClass = original;
        }

        using (var self = Process.GetCurrentProcess())
            Assert.Equal(original, self.PriorityClass);
    }

    // ---------- DisableScheduledTask ----------

    [Fact]
    public async Task Microsoft_task_path_is_refused_before_any_task_service_use()
    {
        var exec = new ScheduledTaskExecutor();
        var plan = Plan("DisableScheduledTask", new() { ["name"] = @"\Microsoft\Windows\WindowsUpdate\Scheduled Start" });

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => exec.ApplyAsync(plan));
        Assert.Contains("cannot be modified", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Scheduled_task_roundtrips_in_own_folder_and_cleans_up()
    {
        using var ts = new TaskService();
        using var id = WindowsIdentity.GetCurrent();
        var folderName = "SgTx-" + Guid.NewGuid().ToString("N")[..8];
        TaskFolder folder;
        var ownFolder = true;
        try
        {
            folder = ts.RootFolder.CreateFolder(folderName, exceptionOnExists: false);
        }
        catch (Exception)
        {
            folder = ts.RootFolder; // no folder-create permission — fall back to a unique root-level task
            ownFolder = false;
        }

        var taskName = "RecoveryTx-" + Guid.NewGuid().ToString("N")[..8];
        var taskPath = folder.Path.EndsWith('\\') ? folder.Path + taskName : folder.Path + "\\" + taskName;
        try
        {
            var td = ts.NewTask();
            td.RegistrationInfo.Description = "SystemGuardian recovery transaction test; safe to delete.";
            td.Principal.UserId = id.Name;
            td.Principal.LogonType = TaskLogonType.InteractiveToken;
            td.Principal.RunLevel = TaskRunLevel.LUA;
            td.Triggers.Add(new TimeTrigger(DateTime.Now.AddDays(30)));
            td.Actions.Add(new ExecAction("cmd.exe", "/c exit 0", null));
            _ = folder.RegisterTaskDefinition(taskName, td);

            var exec = new ScheduledTaskExecutor();
            var plan = Plan("DisableScheduledTask", new() { ["name"] = taskPath });

            var before = await exec.CaptureStateAsync(plan);
            Assert.Equal("enabled", before[taskPath]);

            await exec.ApplyAsync(plan);
            Assert.False(ts.GetTask(taskPath).Enabled); // independent fresh read-back
            var applied = await exec.CaptureStateAsync(plan);
            Assert.True(await exec.IsAppliedAsync(plan, before, applied));

            await exec.InvertAsync(plan, before);
            Assert.True(ts.GetTask(taskPath).Enabled);
            var restored = await exec.CaptureStateAsync(plan);
            Assert.True(await exec.IsRevertedAsync(plan, before, restored));
        }
        finally
        {
            try { folder.DeleteTask(taskName, exceptionOnNotExists: false); }
            catch { /* best effort */ }
            if (ownFolder)
            {
                try { ts.RootFolder.DeleteFolder(folderName, exceptionOnNotExists: false); }
                catch { /* best effort */ }
            }
        }
    }
}
