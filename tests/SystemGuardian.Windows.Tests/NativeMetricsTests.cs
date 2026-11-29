using System.Diagnostics;
using SystemGuardian.Core.Models;
using SystemGuardian.Core.Platform.Windows;
using Xunit;

namespace SystemGuardian.Windows.Tests;
public sealed class NativeMetricsTests
{
    [Fact]
    public async Task Native_cpu_and_memory_have_valid_measured_ranges()
    {
        var elapsed = Stopwatch.StartNew();
        var metrics = await NativeMetrics.CollectAsync();
        foreach (var kind in new[] { MetricKind.CpuUsagePercent, MetricKind.RamUsedPercent })
        {
            var m = Assert.Single(metrics.Where(x => x.Kind == kind));
            Assert.Equal(MetricConfidence.Measured, m.Confidence);
            Assert.NotNull(m.Value);
            Assert.InRange(m.Value.Value, 0, 100);
        }
        Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(15));
    }

    [Fact]
    public async Task Cancelled_collection_does_not_continue()
    {
        using var source = new CancellationTokenSource();
        source.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => NativeMetrics.CollectAsync(source.Token));
    }
}
