using SystemGuardian.Core.Platform.Windows;
using Xunit;

namespace SystemGuardian.Windows.Tests;
public sealed class DeferredCleanupTests : IDisposable
{
    private readonly string _base = Path.Combine(Path.GetTempPath(), "GuardianDeferred-" + Guid.NewGuid().ToString("N"));
    private string Files => Path.Combine(_base, "files");
    private string Data => Path.Combine(_base, "data");
    public DeferredCleanupTests() => Directory.CreateDirectory(Files);
    private string Make(string name)
    {
        var path = Path.Combine(Files, name);
        File.WriteAllText(path, "fixture only");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-30));
        return path;
    }

    [Fact]
    public void Exact_approval_survives_restart_and_is_consumed_once()
    {
        var chosen = Make("chosen.tmp"); var other = Make("other.tmp");
        var cleaner = new SafeTempCleaner(Files); var preview = cleaner.Preview();
        new DeferredCleanup(cleaner, Data).Queue(preview, new[] { Assert.Single(preview.Items.Where(x => x.Name == "chosen.tmp")) }, true);
        var worker = new DeferredCleanup(new SafeTempCleaner(Files), Data);
        Assert.Equal("Deferred", worker.RunWhenReady(() => false).State);
        Assert.True(File.Exists(chosen));
        Assert.Equal("Finished", worker.RunWhenReady(() => true).State);
        Assert.False(File.Exists(chosen)); Assert.True(File.Exists(other));
        Assert.Equal("None", worker.RunWhenReady(() => true).State);
        Assert.Equal("Finished", worker.Status().State);
    }

    [Fact]
    public void Changed_or_recreated_file_is_not_deleted()
    {
        var path = Make("changed.tmp");
        var cleaner = new SafeTempCleaner(Files); var p = cleaner.Preview();
        var manager = new DeferredCleanup(cleaner, Data);
        manager.Queue(p, p.Items, true);
        File.AppendAllText(path, "new"); File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-30));
        Assert.Equal("Finished", manager.RunWhenReady(() => true).State);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void Cancel_or_no_approval_never_deletes()
    {
        var path = Make("keep.tmp");
        var cleaner = new SafeTempCleaner(Files); var p = cleaner.Preview();
        var manager = new DeferredCleanup(cleaner, Data);
        Assert.Throws<InvalidOperationException>(() => manager.Queue(p, p.Items, false));
        manager.Queue(p, p.Items, true);
        manager.Cancel();
        Assert.Equal("None", manager.RunWhenReady(() => true).State);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void Guard_is_rechecked_before_each_deletion()
    {
        var path = Make("keep.tmp"); var second = Make("other.tmp");
        var cleaner = new SafeTempCleaner(Files); var p = cleaner.Preview();
        var manager = new DeferredCleanup(cleaner, Data);
        manager.Queue(p, p.Items, true);
        int checks = 0;
        Assert.Equal("Finished", manager.RunWhenReady(() => ++checks != 3).State);
        Assert.Equal(3, checks);
        Assert.True(File.Exists(path)); Assert.True(File.Exists(second));
    }

    [Fact]
    public void Expired_and_interrupted_approvals_never_execute()
    {
        var path = Make("keep.tmp");
        var cleaner = new SafeTempCleaner(Files);
        var manager = new DeferredCleanup(cleaner, Data);
        var preview = cleaner.Preview();
        manager.Queue(preview, preview.Items, true);
        var pending = Path.Combine(Data, "pending.json");
        var plan = System.Text.Json.JsonSerializer.Deserialize<DeferredApproval>(File.ReadAllText(pending))!;
        File.WriteAllText(pending, System.Text.Json.JsonSerializer.Serialize(plan with { ApprovedUtc = DateTimeOffset.UtcNow.AddHours(-25) }));
        Assert.Equal("Expired", manager.RunWhenReady(() => true).State);
        Assert.True(File.Exists(path));
        preview = cleaner.Preview();
        manager.Queue(preview, preview.Items, true);
        File.Move(pending, Path.Combine(Data, "claimed.json"));
        Assert.Equal("Interrupted", manager.RunWhenReady(() => true).State);
        Assert.Equal("Interrupted", manager.Status().State);
        Assert.True(File.Exists(path));
        manager.Cancel();
        Assert.Equal("None", manager.RunWhenReady(() => true).State);
    }

    [Fact]
    public void Unknown_or_high_resource_use_is_never_ready()
    {
        Assert.False(MaintenanceConditions.Ready(null, 40));
        Assert.False(MaintenanceConditions.Ready(5, null));
        Assert.False(MaintenanceConditions.Ready(80, 40));
        Assert.False(MaintenanceConditions.Ready(5, 95));
    }

    public void Dispose() { if (Directory.Exists(_base)) Directory.Delete(_base, true); }
}
