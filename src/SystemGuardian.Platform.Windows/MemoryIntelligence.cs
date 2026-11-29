using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SystemGuardian.Core.Platform.Windows;

public sealed record MemoryApp(string Name, int Count, long PrivateMiB, long WorkingSetMiB);
public sealed record MemoryReport(long? TotalMiB, long? AvailableMiB, long? CommitMiB, long? CommitLimitMiB,
    long? SystemCacheMiB, long? KernelPagedMiB, long? KernelNonpagedMiB,
    int UnreadableProcesses, IReadOnlyList<MemoryApp> Apps, IReadOnlyList<string> Findings);

public sealed record MemoryPressureCapture(DateTimeOffset Timestamp, MemoryReport Report);

public static class MemoryIntelligence
{
    public static bool ShouldCapture(double? ramPercent) => ramPercent is >= 85 and <= 100;

    internal sealed record Reading(string Name, long PrivateBytes, long WorkingBytes);
    internal static IReadOnlyList<MemoryApp> Group(IEnumerable<Reading> readings) =>
        readings.GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => new MemoryApp(g.Key, g.Count(), g.Sum(x => x.PrivateBytes) / 1048576,
                g.Sum(x => x.WorkingBytes) / 1048576))
            .OrderByDescending(g => g.PrivateMiB).Take(30).ToArray();

    public static MemoryReport Collect(CancellationToken ct = default)
    {
        var data = new PerformanceInfo { Size = (uint)Marshal.SizeOf<PerformanceInfo>() };
        var valid = GetPerformanceInfo(ref data, data.Size) && data.PageSize > 0;
        long? MiB(nuint pages) => valid ? (long)((double)pages * (double)data.PageSize / 1048576.0) : null;
        var total = MiB(data.PhysicalTotal); var available = MiB(data.PhysicalAvailable);
        var commit = MiB(data.CommitTotal); var limit = MiB(data.CommitLimit);
        var cache = MiB(data.SystemCache); var paged = MiB(data.KernelPaged); var nonpaged = MiB(data.KernelNonpaged);
        var readings = new List<Reading>();
        var processes = Process.GetProcesses();
        int inaccessible = 0;
        try
        {
            foreach (var p in processes)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    if (p.Id == 0) continue;
                    readings.Add(new(p.ProcessName, Math.Max(0, p.PrivateMemorySize64), Math.Max(0, p.WorkingSet64)));
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException) { inaccessible++; }
            }
        }
        finally { foreach (var p in processes) p.Dispose(); }
        var apps = Group(readings);
        var tips = new List<string>();
        if (available is null || total is null || total <= 0) tips.Add("Physical memory availability is unavailable.");
        else if (available < Math.Max(512, total.Value / 10))
            tips.Add("Low available physical RAM. Review the largest private allocations after saving your work. A single snapshot does not establish a leak.");
        else tips.Add("Available physical RAM includes reclaimable standby memory. High used RAM alone does not prove a problem.");
        if (commit.HasValue && limit is > 0 && commit.Value >= limit.Value * .85)
            tips.Add("Committed memory is near its limit. Check application allocations and system-managed page file; do not disable the page file.");
        if (apps.FirstOrDefault() is { } top && top.PrivateMiB >= 512)
            tips.Add($"{top.Name} has the largest observed private allocation ({top.PrivateMiB:N0} MiB across {top.Count} processes). This is not necessarily resident physical RAM.");
        if (nonpaged is > 1024) tips.Add("Nonpaged kernel pool exceeds 1 GiB. Investigate its trend and drivers; do not automatically change drivers.");
        tips.Add("Working sets may share pages and cannot be added to infer physical RAM use. Cache and kernel metrics overlap other accounting categories.");
        if (inaccessible > 0) tips.Add($"{inaccessible} process readings were inaccessible; attribution is incomplete.");
        return new(total, available, commit, limit, cache, paged, nonpaged, inaccessible, apps, tips);
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct PerformanceInfo
    {
        public uint Size;
        public nuint CommitTotal, CommitLimit, CommitPeak, PhysicalTotal, PhysicalAvailable, SystemCache,
            KernelTotal, KernelPaged, KernelNonpaged, PageSize;
        public uint HandleCount, ProcessCount, ThreadCount;
    }
    [DllImport("psapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPerformanceInfo(ref PerformanceInfo info, uint size);
}
