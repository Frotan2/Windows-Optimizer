using SystemGuardian.Core.Platform.Windows;
using Xunit;
namespace SystemGuardian.Windows.Tests;
public sealed class IntelligenceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "GuardianIntelligence-" + Guid.NewGuid().ToString("N"));
    public IntelligenceTests() => Directory.CreateDirectory(_root);
    [Fact]
    public void Memory_grouping_combines_browser_processes()
    {
        var apps = MemoryIntelligence.Group(new[] {
            new MemoryIntelligence.Reading("chrome", 104857600, 52428800),
            new MemoryIntelligence.Reading("Chrome", 209715200, 104857600) });
        var group = Assert.Single(apps);
        Assert.Equal(2, group.Count); Assert.Equal(300, group.PrivateMiB); Assert.Equal(150, group.WorkingSetMiB);
    }
    [Theory]
    [InlineData(null, false)]
    [InlineData(84.0, false)]
    [InlineData(85.0, true)]
    [InlineData(100.0, true)]
    [InlineData(101.0, false)]
    public void Pressure_capture_requires_valid_high_sample(double? sample, bool expected)
        => Assert.Equal(expected, MemoryIntelligence.ShouldCapture(sample));

    [Fact]
    public void Native_memory_has_valid_availability()
    {
        var r = MemoryIntelligence.Collect();
        Assert.True(r.TotalMiB > 0); Assert.True(r.AvailableMiB >= 0 && r.AvailableMiB <= r.TotalMiB);
        Assert.True(r.CommitLimitMiB > 0); Assert.NotEmpty(r.Apps); Assert.NotEmpty(r.Findings);
    }
    [Fact]
    public void Project_scan_is_read_only_and_reports_observed_age()
    {
        var p = Directory.CreateDirectory(Path.Combine(_root, "project"));
        var marker = Path.Combine(p.FullName, "pyproject.toml");
        File.WriteAllText(marker, "fixture"); File.SetLastWriteTimeUtc(marker, DateTime.UtcNow.AddDays(-120));
        var data = Path.Combine(p.FullName, "data.bin"); File.WriteAllBytes(data, new byte[123]);
        File.SetLastWriteTimeUtc(data, DateTime.UtcNow.AddDays(-120));
        var r = DiskIntelligence.Scan(_root);
        Assert.True(r.Complete); Assert.Contains("90+ days", Assert.Single(r.Projects).Kind);
        Assert.Equal(130L, r.ObservedLogicalBytes); Assert.True(File.Exists(data));
    }
    [Fact]
    public void Cache_like_names_are_only_review_candidates()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "node_modules"));
        var file = Path.Combine(folder.FullName, "keep.txt");
        File.WriteAllText(file, "user content");
        var report = DiskIntelligence.Scan(_root);
        var candidate = Assert.Single(report.ReviewCandidates);
        Assert.Contains("verify before removal", candidate.Kind);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void Generated_dependencies_are_not_reported_as_independent_projects()
    {
        var child = Directory.CreateDirectory(Path.Combine(_root, "node_modules", "dependency"));
        File.WriteAllText(Path.Combine(child.FullName, "package.json"), "{}");
        var r = DiskIntelligence.Scan(_root);
        Assert.Empty(r.Projects);
        Assert.Single(r.ReviewCandidates);
    }

    [Fact]
    public void Fair_root_budget_visits_siblings_even_when_one_is_large()
    {
        var large = Directory.CreateDirectory(Path.Combine(_root, "A"));
        for (int i = 0; i < 50; i++) File.WriteAllText(Path.Combine(large.FullName, $"{i}.txt"), "x");
        var other = Directory.CreateDirectory(Path.Combine(_root, "B"));
        File.WriteAllText(Path.Combine(other.FullName, "file.txt"), "x");
        var r = DiskIntelligence.Scan(_root, 12, TimeSpan.FromSeconds(10));
        Assert.False(r.Complete);
        Assert.Contains(r.Folders, f => f.Path == other.FullName && f.FileCount == 1);
    }

    [Fact]
    public void Pressure_history_is_bounded_and_does_not_infer_leaks()
    {
        var time = DateTimeOffset.UtcNow.AddDays(-2);
        var report = new MemoryReport(16000, 1000, 18000, 30000, 500, 100, 100, 0,
            new[] { new MemoryApp("chrome", 3, 3000, 1500) }, Array.Empty<string>());
        PressureHistoryReport? h = null;
        for (int i = 0; i < 25; i++) h = PressureHistory.Append(h, new(time.AddHours(i), report));
        Assert.NotNull(h);
        Assert.Equal(16, h.Captures.Count);
        var trend = Assert.Single(h.RepeatedTopGroups);
        Assert.Equal(16, trend.TopGroupAppearances);
        Assert.Equal(3000L, trend.LargestPrivateMiB);
        var path = Path.Combine(_root, "history.json");
        PressureHistory.Record(path, new(time, report));
        Assert.Single(PressureHistory.Read(path)!.Captures);
    }

    [Fact]
    public void Bounded_scan_does_not_claim_complete()
    {
        File.WriteAllText(Path.Combine(_root, "a.txt"), "a"); File.WriteAllText(Path.Combine(_root, "b.txt"), "b");
        Assert.False(DiskIntelligence.Scan(_root, 1, TimeSpan.FromSeconds(10)).Complete);
    }
    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
}
