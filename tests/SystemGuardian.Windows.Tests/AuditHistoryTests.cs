using SystemGuardian.Core.Platform.Windows;
using Xunit;
namespace SystemGuardian.Windows.Tests;
public sealed class AuditHistoryTests
{
    [Fact]
    public void History_is_bounded_and_repeated_pressure_is_advisory()
    {
        LocalAuditReport? report = null;
        var start = DateTimeOffset.UtcNow.AddDays(-3);
        for (int i = 0; i < 60; i++)
            report = AuditHistory.Append(report, new(start.AddHours(i), 20, 90, 5, 8));
        Assert.NotNull(report);
        Assert.Equal(48, report.History.Count);
        Assert.Contains(report.Recommendations, x => x.Contains("High RAM"));
        Assert.Contains(report.Recommendations, x => x.Contains("free space"));
        Assert.DoesNotContain(report.Recommendations, x => x.Contains("High CPU"));
    }
    [Fact]
    public void Unknown_samples_do_not_create_pressure_warnings()
    {
        var report = AuditHistory.Append(null, new(DateTimeOffset.UtcNow, null, null, null, null));
        Assert.Empty(report.Recommendations);
    }
}
