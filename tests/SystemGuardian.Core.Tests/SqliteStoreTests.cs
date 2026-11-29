using SystemGuardian.Core.Abstractions;
using SystemGuardian.Core.Configuration;
using SystemGuardian.Core.Models;
using SystemGuardian.Core.Persistence;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace SystemGuardian.Core.Tests;

public class SqliteStoreTests
{
    private static SqliteStore Store(string path) => new(path, NullLogger<SqliteStore>.Instance);

    [Fact]
    public async Task Round_trips_snapshots_and_recommendations()
    {
        var path = Path.GetTempFileName();
        try
        {
            var store = Store(path);
            await store.InitializeAsync();

            var snap = TestData.Snapshot(
                metrics: new[] { TestData.Measured(MetricKind.CpuUsagePercent, 12) },
                processes: new[] { new ProcessInfo(1, "explorer", 50, 1, @"C:\explorer.exe") });
            await store.SaveSnapshotAsync(snap);

            var rec = new Recommendation
            {
                Category = RecommendationCategory.Startup,
                Title = "Disable Spotify on startup",
                Reason = "High impact",
                Evidence = new[] { "HKCU\\Run" },
                ExpectedBenefit = "Faster sign-in",
                Risk = RiskLevel.Low,
                Confidence = ConfidenceLevel.Medium,
                Reversibility = Reversibility.Automatic
            };
            await store.SaveRecommendationAsync(rec);

            var recent = await store.GetRecentSnapshotsAsync();
            Assert.Single(recent);
            Assert.Equal(12, recent[0].Numeric(MetricKind.CpuUsagePercent));

            var active = await store.GetActiveRecommendationsAsync();
            Assert.Single(active);
            Assert.Equal("Disable Spotify on startup", active[0].Title);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Settings_round_trip_preserves_protection_list()
    {
        var path = Path.GetTempFileName();
        try
        {
            var store = Store(path);
            await store.InitializeAsync();

            var settings = new GuardianSettings
            {
                ActiveProfile = PerformanceProfile.BatterySaver,
                Protection = new ProtectionList { AppNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Keynote" } }
            };
            await store.SaveSettingsAsync(settings);

            var loaded = await store.GetSettingsAsync();
            Assert.Equal(PerformanceProfile.BatterySaver, loaded.ActiveProfile);
            Assert.True(loaded.Protection.IsProtected("Keynote"));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Rollbacks_persist_and_load()
    {
        var path = Path.GetTempFileName();
        try
        {
            var store = Store(path);
            await store.InitializeAsync();
            var rec = new RollbackRecord { RecommendationId = "r1", OperationKey = "DisableStartupItem" };
            await store.SaveRollbackAsync(rec);

            var loaded = await store.GetRollbacksAsync();
            Assert.Single(loaded);
            Assert.Equal("r1", loaded[0].RecommendationId);
        }
        finally { File.Delete(path); }
    }
}
