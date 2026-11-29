using System.Text.Json;
using SystemGuardian.Core.Platform.Windows;
using Xunit;

namespace SystemGuardian.Windows.Tests;
public sealed class AutomaticTempPolicyTests : IDisposable
{
    private readonly string _base = Path.Combine(Path.GetTempPath(), "GuardianAuto-" + Guid.NewGuid().ToString("N"));
    private string Files => Path.Combine(_base, "files");
    private string Data => Path.Combine(_base, "data");
    public AutomaticTempPolicyTests() => Directory.CreateDirectory(Files);
    private string Make(string name, int age)
    {
        var p = Path.Combine(Files, name);
        File.WriteAllText(p, "isolated fixture");
        File.SetCreationTimeUtc(p, DateTime.UtcNow.AddDays(-age));
        File.SetLastWriteTimeUtc(p, DateTime.UtcNow.AddDays(-age));
        return p;
    }
    private AutomaticTempPolicy Policy() => new(new SafeTempCleaner(Files), Data);

    [Fact]
    public void Default_denied_and_explicit_consent_required()
    {
        var p = Make("old.tmp", 90); var policy = Policy();
        Assert.Equal("Disabled", policy.RunWhenReadyCore(() => true, () => true, DateTimeOffset.UtcNow).State);
        Assert.Throws<InvalidOperationException>(() => policy.Enable(false));
        Assert.True(File.Exists(p));
    }

    [Fact]
    public void Pressure_idle_age_cap_and_cooldown_are_enforced()
    {
        var fresh = Make("recent.tmp", 30); var document = Make("keep.txt", 90);
        var old = Enumerable.Range(0, 12).Select(i => Make($"{i}.tmp", 90)).ToArray();
        var policy = Policy(); policy.Enable(true);
        Assert.Equal("Deferred", policy.RunWhenReadyCore(() => false, () => true, DateTimeOffset.UtcNow).State);
        Assert.Equal("Deferred", policy.RunWhenReadyCore(() => true, () => false, DateTimeOffset.UtcNow).State);
        Assert.All(old, p => Assert.True(File.Exists(p)));
        Assert.Equal("Finished", policy.RunWhenReadyCore(() => true, () => true, DateTimeOffset.UtcNow).State);
        Assert.Equal(2, old.Count(File.Exists));
        Assert.True(File.Exists(fresh)); Assert.True(File.Exists(document));
        Assert.Equal("Cooldown", Policy().RunWhenReadyCore(() => true, () => true, DateTimeOffset.UtcNow).State);
        policy.Disable();
        Assert.Equal("Disabled", Policy().Status().State);
    }

    [Fact]
    public void Expiry_or_interrupted_claim_blocks_all_mutation()
    {
        var p = Make("keep.tmp", 90); var policy = Policy(); policy.Enable(true);
        Assert.Equal("Expired", policy.RunWhenReadyCore(() => true, () => true, DateTimeOffset.UtcNow.AddDays(15)).State);
        var path = Path.Combine(Data, "policy.json");
        var state = JsonSerializer.Deserialize<TempPolicyState>(File.ReadAllText(path))!;
        File.WriteAllText(path, JsonSerializer.Serialize(state with { InProgress = true }));
        Assert.Equal("Interrupted", policy.RunWhenReadyCore(() => true, () => true, DateTimeOffset.UtcNow).State);
        Assert.True(File.Exists(p));
    }

    [Fact]
    public void Failed_guard_latches_before_first_file()
    {
        var p = Make("keep.tmp", 90); var other = Make("other.tmp", 90);
        var policy = Policy(); policy.Enable(true);
        int checks = 0;
        Assert.Equal("Finished", policy.RunWhenReadyCore(() => ++checks != 3, () => true, DateTimeOffset.UtcNow).State);
        Assert.Equal(3, checks);
        Assert.True(File.Exists(p)); Assert.True(File.Exists(other));
    }

    public void Dispose() { if (Directory.Exists(_base)) Directory.Delete(_base, true); }
}
