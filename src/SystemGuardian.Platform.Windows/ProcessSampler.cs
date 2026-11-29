using System.Diagnostics;
using SystemGuardian.Core.Models;

namespace SystemGuardian.Core.Platform.Windows;

/// <summary>On-demand process CPU delta sampler. PID reuse and inaccessible samples yield unknown CPU.</summary>
internal static class ProcessSampler
{
    private sealed record Sample(int Id, string Name, long MemoryMiB, DateTime? Started, TimeSpan? Cpu, long Tick);
    private static List<Sample> Snapshot(CancellationToken ct)
    {
        var list = new List<Sample>();
        var processes = Process.GetProcesses();
        try
        {
            foreach (var p in processes)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var id = p.Id;
                    var name = p.ProcessName;
                    var memory = Math.Max(0, p.WorkingSet64 / 1048576);
                    DateTime? start = null; TimeSpan? cpu = null;
                    try { start = p.StartTime.ToUniversalTime(); cpu = p.TotalProcessorTime; }
                    catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException) { }
                    list.Add(new(id, name, memory, start, cpu, Stopwatch.GetTimestamp()));
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException) { }
            }
            return list;
        }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    internal static double? Calculate(DateTime? firstStart, DateTime? secondStart, TimeSpan? firstCpu, TimeSpan? secondCpu, double seconds, int processors)
    {
        if (!firstStart.HasValue || firstStart != secondStart || !firstCpu.HasValue || !secondCpu.HasValue ||
            secondCpu.Value < firstCpu.Value || seconds <= 0 || !double.IsFinite(seconds) || processors <= 0) return null;
        return Math.Clamp(100.0 * (secondCpu.Value - firstCpu.Value).TotalSeconds / (seconds * processors), 0, 100);
    }

    internal static async Task<IReadOnlyList<ProcessInfo>> CollectAsync(CancellationToken ct)
    {
        var first = Snapshot(ct).ToDictionary(x => x.Id);
        await Task.Delay(750, ct).ConfigureAwait(false);
        var second = Snapshot(ct);
        return second.Select(s =>
        {
            double? usage = null;
            if (first.TryGetValue(s.Id, out var before))
                usage = Calculate(before.Started, s.Started, before.Cpu, s.Cpu,
                    Stopwatch.GetElapsedTime(before.Tick, s.Tick).TotalSeconds, Environment.ProcessorCount);
            return new ProcessInfo(s.Id, s.Name, s.MemoryMiB, usage, null);
        }).ToArray();
    }
}
