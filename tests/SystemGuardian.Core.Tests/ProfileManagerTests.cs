using SystemGuardian.Core.Models;
using SystemGuardian.Core.Profiles;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace SystemGuardian.Core.Tests;

public class ProfileManagerTests
{
    private static ProfileManager Manager(PerformanceProfile p = PerformanceProfile.SmartAdaptive) =>
        new(NullLogger<ProfileManager>.Instance, p);

    [Fact]
    public void Detects_gaming_workload_and_blocks_maintenance()
    {
        var snap = TestData.Snapshot(processes: new[] { new ProcessInfo(1, "steam", 200, 5, @"C:\steam.exe") });
        var pm = Manager();
        var w = pm.DetectWorkload(snap, new WorkloadContext(WorkloadKind.Idle, 0, false, false, 100, false, false, Array.Empty<string>()));
        Assert.Equal(WorkloadKind.Gaming, w.Kind);
        Assert.True(w.ShouldPauseMaintenance);
        Assert.False(pm.MayRunMaintenance(w));
    }

    [Fact]
    public void Detects_trading_workload()
    {
        var snap = TestData.Snapshot(processes: new[] { new ProcessInfo(2, "tws", 300, 5, @"C:\tws.exe") });
        var w = Manager().DetectWorkload(snap, new WorkloadContext(WorkloadKind.Idle, 0, false, false, 100, false, false, Array.Empty<string>()));
        Assert.Equal(WorkloadKind.Trading, w.Kind);
    }

    [Fact]
    public void Detects_development_workload()
    {
        var snap = TestData.Snapshot(processes: new[] { new ProcessInfo(3, "devenv", 500, 5, @"C:\devenv.exe") });
        var w = Manager().DetectWorkload(snap, new WorkloadContext(WorkloadKind.Idle, 0, false, false, 100, false, false, Array.Empty<string>()));
        Assert.Equal(WorkloadKind.Development, w.Kind);
    }

    [Fact]
    public void Idle_workload_allows_maintenance()
    {
        var snap = TestData.Snapshot(
            metrics: new[] { TestData.Measured(MetricKind.CpuUsagePercent, 2) },
            processes: new[] { new ProcessInfo(4, "explorer", 50, 0, @"C:\explorer.exe") });
        var pm = Manager();
        var w = pm.DetectWorkload(snap, new WorkloadContext(WorkloadKind.Idle, 0, false, false, 100, false, false, Array.Empty<string>()));
        Assert.Equal(WorkloadKind.Idle, w.Kind);
        Assert.True(pm.MayRunMaintenance(w));
    }

    [Fact]
    public void Low_battery_blocks_maintenance()
    {
        var snap = TestData.Snapshot(battery: new BatteryInfo(MetricConfidence.Measured, 15, 90, 100, "Balanced", true));
        var w = Manager().DetectWorkload(snap, new WorkloadContext(WorkloadKind.Idle, 0, false, false, 100, false, false, Array.Empty<string>()));
        Assert.True(w.ShouldPauseMaintenance);
    }

    [Fact]
    public void Profile_definitions_are_complete_and_valid()
    {
        foreach (var def in ProfileDefinition.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(def.Name));
            Assert.NotNull(def.ProtectedProcesses);
        }
        Assert.Equal(11, ProfileDefinition.All.Count);
    }
}
