using SystemGuardian.Core.Models;
using SystemGuardian.Core.Platform.Windows;
using Xunit;

namespace SystemGuardian.Windows.Tests;

/// <summary>
/// Phase 3 sensor honesty: GPU and thermal collectors must report measured
/// values only when real validated readings exist, and honest Unavailable/
/// Unsupported otherwise — never fabricated numbers. CI runners have no GPU or
/// ACPI thermal zones, so the honest-gap path is what executes there; the
/// invariant below holds on real hardware too.
/// </summary>
public sealed class SensorHonestyTests
{
    [Fact]
    public void Gpu_samples_are_present_and_confidence_matches_value()
    {
        var samples = SensorMetrics.CollectGpu();

        Assert.Contains(samples, s => s.Kind == MetricKind.GpuMemoryMB);
        Assert.Contains(samples, s => s.Kind == MetricKind.GpuMemoryTotalMB);
        Assert.Contains(samples, s => s.Kind == MetricKind.GpuUsagePercent);
        Assert.Contains(samples, s => s.Kind == MetricKind.GpuTemperatureCelsius);

        AssertHonest(samples);
        foreach (var s in samples.Where(x => x.Kind == MetricKind.GpuUsagePercent && x.HasValue))
            Assert.InRange(s.Value!.Value, 0, 100);
        foreach (var s in samples.Where(x => x.Kind == MetricKind.GpuMemoryTotalMB && x.HasValue))
            Assert.True(s.Value > 0, "total VRAM must be positive when measured");
        foreach (var s in samples.Where(x => x.Kind == MetricKind.GpuMemoryMB && x.HasValue))
            Assert.True(s.Value >= 0, "used VRAM must be non-negative when measured");
    }

    [Fact]
    public void Thermal_sample_is_present_and_honest()
    {
        var samples = SensorMetrics.CollectThermal();
        var sample = Assert.Single(samples);
        Assert.Equal(MetricKind.CpuTemperatureCelsius, sample.Kind);
        AssertHonest(samples);
        if (sample.HasValue)
            Assert.InRange(sample.Value!.Value, -50, 150);
    }

    /// <summary>
    /// A usable value implies Measured/Estimated; a missing value implies
    /// Unavailable/Unsupported. The two must never disagree.
    /// </summary>
    private static void AssertHonest(IEnumerable<MetricSample> samples)
    {
        Assert.NotEmpty(samples);
        foreach (var s in samples)
        {
            if (s.HasValue)
                Assert.True(s.Confidence is MetricConfidence.Measured or MetricConfidence.Estimated,
                    $"{s.Kind} has a value but confidence {s.Confidence}");
            else
                Assert.True(s.Confidence is MetricConfidence.Unavailable or MetricConfidence.Unsupported,
                    $"{s.Kind} has no value but confidence {s.Confidence}");
        }
    }
}
