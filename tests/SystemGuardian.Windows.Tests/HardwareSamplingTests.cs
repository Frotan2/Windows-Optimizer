using SystemGuardian.Core.Platform.Windows;
using Xunit;

namespace SystemGuardian.Windows.Tests;
public sealed class HardwareSamplingTests
{
    [Fact]
    public void Cpu_delta_is_normalized_and_pid_reuse_is_unknown()
    {
        var start = DateTime.UtcNow;
        Assert.Equal(25.0, ProcessSampler.Calculate(start, start, TimeSpan.Zero, TimeSpan.FromSeconds(1), 1, 4));
        Assert.Null(ProcessSampler.Calculate(start, start.AddSeconds(1), TimeSpan.Zero, TimeSpan.FromSeconds(1), 1, 4));
        Assert.Null(ProcessSampler.Calculate(start, start, null, TimeSpan.FromSeconds(1), 1, 4));
        Assert.Null(ProcessSampler.Calculate(start, start, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(1), 1, 4));
    }

    [Fact]
    public async Task Process_snapshot_has_only_valid_cpu_values()
    {
        var list = await ProcessSampler.CollectAsync(CancellationToken.None);
        Assert.NotEmpty(list);
        Assert.Contains(list, p => p.Id == Environment.ProcessId && p.CpuPercent.HasValue);
        Assert.All(list, p => { if (p.CpuPercent.HasValue) Assert.InRange(p.CpuPercent.Value, 0, 100); });
    }

    [Fact]
    public void Nvidia_csv_preserves_unknown_fields_and_quoted_names()
    {
        var rows = NvidiaGpuInspector.Parse("\"NVIDIA GPU, test\", 42, 1200, 8192, 63, 555.00\nNVIDIA Other, N/A, 9999, 8000, [Not Supported], 555.00\nbroken");
        Assert.Equal(2, rows.Count);
        Assert.Equal("NVIDIA GPU, test", rows[0].Name);
        Assert.Equal(42.0, rows[0].UtilizationPercent);
        Assert.Equal(63.0, rows[0].TemperatureC);
        Assert.Null(rows[1].UtilizationPercent);
        Assert.Null(rows[1].UsedMiB);
        Assert.Null(rows[1].TemperatureC);
    }
}
