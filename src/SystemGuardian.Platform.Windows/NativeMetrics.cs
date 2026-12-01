using System.Runtime.InteropServices;
using SystemGuardian.Core.Models;

namespace SystemGuardian.Core.Platform.Windows;

/// <summary>Low-overhead aggregate measurements without WMI, process enumeration or performance counter localization.</summary>
public static class NativeMetrics
{
    public static async Task<IReadOnlyList<MetricSample>> CollectAsync(CancellationToken ct = default)
    {
        var first = ReadTimes();
        var now = DateTimeOffset.UtcNow;
        var results = new List<MetricSample>();
        var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        if (GlobalMemoryStatusEx(ref memory) && memory.TotalPhysical > 0 && memory.AvailablePhysical <= memory.TotalPhysical)
        {
            var used = memory.TotalPhysical - memory.AvailablePhysical;
            results.Add(new(MetricKind.RamUsedPercent, 100.0 * used / memory.TotalPhysical, "%", MetricConfidence.Measured, now, "GlobalMemoryStatusEx"));
            results.Add(new(MetricKind.RamUsedMB, used / 1048576.0, "MiB", MetricConfidence.Measured, now, "GlobalMemoryStatusEx"));
            results.Add(new(MetricKind.RamAvailableMB, memory.AvailablePhysical / 1048576.0, "MiB", MetricConfidence.Measured, now, "GlobalMemoryStatusEx"));
        }
        else
        {
            foreach (var k in new[] { MetricKind.RamUsedPercent, MetricKind.RamUsedMB, MetricKind.RamAvailableMB })
                results.Add(MetricSample.Unavailable(k, "GlobalMemoryStatusEx", now));
        }
        await Task.Delay(500, ct).ConfigureAwait(false);
        var second = ReadTimes();
        double? cpu = null;
        if (first is { } a && second is { } b && b.Idle >= a.Idle && b.Kernel >= a.Kernel && b.User >= a.User)
        {
            double total = (double)(b.Kernel - a.Kernel) + (b.User - a.User);
            double idle = b.Idle - a.Idle;
            if (total > 0 && idle <= total) cpu = 100 * (total - idle) / total;
        }
        results.Add(new(MetricKind.CpuUsagePercent, cpu, "%", cpu.HasValue ? MetricConfidence.Measured : MetricConfidence.Unavailable, DateTimeOffset.UtcNow, "GetSystemTimes"));
        // GPU/thermal samples come from SensorMetrics (real sensors or honest
        // Unavailable/Unsupported); only SMART health has no counter here.
        results.Add(MetricSample.Unsupported(MetricKind.DiskSmartHealth, "Sensor unavailable"));
        return results;
    }

    private static (ulong Idle, ulong Kernel, ulong User)? ReadTimes()
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user)) return null;
        return (idle.Value, kernel.Value, user.Value);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime { public uint Low, High; public readonly ulong Value => ((ulong)High << 32) | Low; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile, TotalVirtual, AvailableVirtual, AvailableExtendedVirtual;
    }
    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out FileTime idle, out FileTime kernel, out FileTime user);
    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
}
