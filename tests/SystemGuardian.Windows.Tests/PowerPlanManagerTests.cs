using SystemGuardian.Core.Platform.Windows;
using Xunit;

namespace SystemGuardian.Windows.Tests;
public sealed class PowerPlanManagerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "GuardianPower-" + Guid.NewGuid().ToString("N"));
    private sealed class Fake : IPowerPlans
    {
        public Guid Active = Guid.NewGuid();
        public int Sets;
        public bool Fail;
        public Guid Current() => Active;
        public string Name(Guid id) => id.ToString();
        public void Set(Guid id) { Sets++; if (!Fail) Active = id; }
    }
    [Fact]
    public void Apply_and_restore_are_readback_verified_and_survive_restart()
    {
        var f = new Fake(); var original = f.Active;
        var m = new PowerPlanManager(f, _dir);
        m.Apply(PowerPlanManager.Balanced, original, true);
        Assert.Equal(PowerPlanManager.Balanced, f.Active);
        m = new PowerPlanManager(f, _dir);
        Assert.Equal(original, m.Status().Previous);
        m.Restore(true);
        Assert.Equal(original, f.Active);
        Assert.Null(m.Status().Previous);
    }
    [Fact]
    public void No_consent_or_stale_review_cannot_change_plan()
    {
        var f = new Fake(); var m = new PowerPlanManager(f, _dir);
        Assert.Throws<InvalidOperationException>(() => m.Apply(PowerPlanManager.Balanced, f.Active, false));
        Assert.Throws<InvalidOperationException>(() => m.Apply(PowerPlanManager.Balanced, Guid.NewGuid(), true));
        Assert.Equal(0, f.Sets);
    }
    [Fact]
    public void External_change_is_not_overwritten()
    {
        var f = new Fake(); var m = new PowerPlanManager(f, _dir);
        m.Apply(PowerPlanManager.Balanced, f.Active, true);
        var external = f.Active = Guid.NewGuid();
        Assert.Throws<InvalidOperationException>(() => m.Restore(true));
        Assert.Equal(external, f.Active);
        Assert.NotNull(m.Status().Previous);
        Assert.Equal(1, f.Sets);
    }
    [Fact]
    public void Failed_switch_retains_recovery_record()
    {
        var f = new Fake { Fail = true }; var original = f.Active;
        var m = new PowerPlanManager(f, _dir);
        Assert.Throws<InvalidOperationException>(() => m.Apply(PowerPlanManager.Balanced, original, true));
        Assert.Equal(original, m.Status().Previous);
        m.Restore(true);
        Assert.Null(m.Status().Previous);
    }
    [Fact]
    public void Native_active_plan_can_be_read_without_mutation()
    {
        var backend = new NativePowerPlans();
        var current = backend.Current();
        Assert.NotEqual(Guid.Empty, current);
        Assert.False(string.IsNullOrWhiteSpace(backend.Name(current)));
    }
    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }
}
