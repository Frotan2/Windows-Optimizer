using SystemGuardian.Core.Platform.Windows;
using Xunit;

namespace SystemGuardian.Windows.Tests;

public sealed class SmartReviewTests
{
    [Fact]
    public void Unknown_values_never_claim_health()
    {
        var r = SmartReview.Explain(null, null, null, null, null, null, null, null);
        Assert.Single(r);
        Assert.Equal("Coverage", r[0].Area);
    }

    [Fact]
    public void Measured_pressure_and_pending_recovery_are_prioritized()
    {
        var r = SmartReview.Explain(92, 93, 4, 8, 8388608, 1, 2, true);
        Assert.Equal("Recovery", r[0].Area);
        Assert.Contains(r, x => x.Area == "Memory");
        Assert.Contains(r, x => x.Area == "Processor");
        Assert.Contains(r, x => x.Area == "Storage");
        Assert.Contains(r, x => x.Area == "Temporary files");
        Assert.Contains(r, x => x.Area == "Startup");
    }

    [Fact]
    public void No_threshold_is_not_a_health_certificate()
    {
        var r = SmartReview.Explain(20, 40, 100, 0, 0, 0, 0, false);
        Assert.Single(r);
        Assert.Equal("Review", r[0].Area);
        Assert.Contains("not a security", r[0].NextStep);
    }
}
