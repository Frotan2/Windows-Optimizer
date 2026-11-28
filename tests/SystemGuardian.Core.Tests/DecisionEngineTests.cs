using SystemGuardian.Core.Decisions;
using SystemGuardian.Core.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace SystemGuardian.Core.Tests;

public class DecisionEngineTests
{
    private static DecisionEngine Engine() =>
        new(DecisionEngine.DefaultRules(), NullLogger<DecisionEngine>.Instance);

    [Fact]
    public async Task Surfaces_high_impact_startup_items()
    {
        var snap = TestData.Snapshot(startup: new[]
        {
            new StartupItem("Spotify", "spotify.exe", "HKCU\\Run", "user", "High", true),
            new StartupItem("OneDrive", "onedrive.exe", "HKCU\\Run", "user", "Low", true)
        });
        var recs = await Engine().AnalyzeAsync(snap, new ProtectionList());
        Assert.Contains(recs, r => r.Category == RecommendationCategory.Startup && r.Title.Contains("startup"));
    }

    [Fact]
    public async Task Never_recommends_protected_startup_items()
    {
        var snap = TestData.Snapshot(startup: new[]
        {
            new StartupItem("Spotify", "spotify.exe", "HKCU\\Run", "user", "High", true)
        });
        var protection = new ProtectionList { AppNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Spotify" } };
        var recs = await Engine().AnalyzeAsync(snap, protection);
        Assert.DoesNotContain(recs, r => r.Category == RecommendationCategory.Startup);
    }

    [Fact]
    public async Task Detects_duplicate_applications()
    {
        var snap = TestData.Snapshot(apps: new[]
        {
            new AppInventoryItem("Foo", "Acme", "1.0", @"C:\Foo1", 100, null, "msiexec /x", false, "ARP"),
            new AppInventoryItem("Foo", "Acme", "2.0", @"C:\Foo2", 120, null, "msiexec /x", false, "ARP")
        });
        var recs = await Engine().AnalyzeAsync(snap, new ProtectionList());
        Assert.Contains(recs, r => r.Category == RecommendationCategory.RedundantSoftware && r.Title.Contains("Foo"));
    }

    [Fact]
    public async Task Flags_resource_hog_processes()
    {
        var snap = TestData.Snapshot(processes: new[]
        {
            new ProcessInfo(10, "chrome", 400, 60, @"C:\chrome.exe"),
            new ProcessInfo(11, "idle", 10, 1, @"C:\idle.exe")
        });
        var recs = await Engine().AnalyzeAsync(snap, new ProtectionList());
        Assert.Contains(recs, r => r.Category == RecommendationCategory.ResourceIntensiveProcess);
    }

    [Fact]
    public async Task Recommendations_carry_required_explanation_fields()
    {
        var snap = TestData.Snapshot(processes: new[]
        {
            new ProcessInfo(10, "chrome", 400, 90, @"C:\chrome.exe")
        });
        var recs = await Engine().AnalyzeAsync(snap, new ProtectionList());
        foreach (var r in recs)
        {
            Assert.False(string.IsNullOrWhiteSpace(r.Reason));
            Assert.False(string.IsNullOrWhiteSpace(r.ExpectedBenefit));
            Assert.True(r.Evidence.Count > 0);
            Assert.NotEqual(Reversibility.None, r.Reversibility);
        }
    }

    [Fact]
    public async Task Battery_health_recommendation_when_below_threshold()
    {
        var snap = TestData.Snapshot(battery: new BatteryInfo(MetricConfidence.Measured, 70, 75, 420, "Balanced", true));
        var recs = await Engine().AnalyzeAsync(snap, new ProtectionList());
        Assert.Contains(recs, r => r.Category == RecommendationCategory.Battery);
    }
}
