using SystemGuardian.Core.Platform.Windows;
using Xunit;

namespace SystemGuardian.Windows.Tests;

public sealed class MaintenanceEvidenceTests
{
    [Fact]
    public void Observed_delta_is_separate_from_logical_bytes()
    {
        var time = DateTimeOffset.UtcNow;
        var result = new TempCleanupResult(new[] { new TempCleanupItemResult("fixture.tmp", TempCleanupOutcome.Deleted, 4096, "verified") });
        var e = MaintenanceEvidence.Compare(new("C:\\", 10000, time), new("c:\\", 9000, time.AddSeconds(1)), result);
        Assert.Equal(-1000L, e.ObservedDeltaBytes);
        Assert.Equal(4096L, e.VerifiedLogicalBytes);
        Assert.Contains("Other system activity", MaintenanceEvidence.Describe(e));
    }

    [Fact]
    public void Missing_or_different_volume_is_unknown()
    {
        var time = DateTimeOffset.UtcNow;
        var result = new TempCleanupResult(Array.Empty<TempCleanupItemResult>());
        Assert.Null(MaintenanceEvidence.Compare(null, new("C:\\", 5000, time), result).ObservedDeltaBytes);
        Assert.Null(MaintenanceEvidence.Compare(new("C:\\", 1000, time), new("D:\\", 5000, time), result).ObservedDeltaBytes);
    }
}
