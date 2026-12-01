using System.Runtime.InteropServices;
using SystemGuardian.Core.Models;
using Microsoft.Win32;

namespace SystemGuardian.Core.Platform.Windows;

/// <summary>
/// Real GPU and thermal sensors, fail-closed. PDH counters and the driver
/// registry provide VRAM/utilization; ACPI thermal zones provide CPU package
/// temperature (estimated grade). Every sample is validated — a counter with a
/// bad status or an out-of-range value becomes honest Unavailable, never a
/// fabricated reading. GPU temperature has no reliable cross-vendor source and
/// stays Unsupported.
/// </summary>
public static class SensorMetrics
{
    public static IReadOnlyList<MetricSample> CollectGpu(CancellationToken ct = default)
    {
        var results = new List<MetricSample>
        {
            MetricSample.Unsupported(MetricKind.GpuTemperatureCelsius, "no reliable cross-vendor GPU temperature source")
        };

        try
        {
            var dedicated = SampleMaxCounter(@"GPU Adapter Memory(*)\Dedicated Usage", ct);
            var usedPct = SampleMaxCounter(@"GPU Engine(*)\Utilization Percentage", ct);
            var totalVram = ReadTotalVramMB();

            results.Add(dedicated is > 0
                ? new MetricSample(MetricKind.GpuMemoryMB, dedicated.Value, "MiB", MetricConfidence.Measured, DateTimeOffset.UtcNow, "pdh:GPU Adapter Memory")
                : MetricSample.Unavailable(MetricKind.GpuMemoryMB, "PDH dedicated-usage counter absent"));
            results.Add(totalVram is > 0
                ? new MetricSample(MetricKind.GpuMemoryTotalMB, totalVram.Value, "MiB", MetricConfidence.Measured, DateTimeOffset.UtcNow, "registry:Video")
                : MetricSample.Unavailable(MetricKind.GpuMemoryTotalMB, "driver registry does not expose total VRAM"));
            results.Add(usedPct is >= 0 and <= 100
                ? new MetricSample(MetricKind.GpuUsagePercent, usedPct.Value, "%", MetricConfidence.Measured, DateTimeOffset.UtcNow, "pdh:GPU Engine")
                : MetricSample.Unavailable(MetricKind.GpuUsagePercent, "PDH GPU-engine counter absent"));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Any failure degrades to honest Unavailable samples.
            return new List<MetricSample>
            {
                results[0],
                MetricSample.Unsupported(MetricKind.GpuMemoryMB, "sensor collection failed: " + ex.GetType().Name),
                MetricSample.Unsupported(MetricKind.GpuMemoryTotalMB, "sensor collection failed: " + ex.GetType().Name),
                MetricSample.Unsupported(MetricKind.GpuUsagePercent, "sensor collection failed: " + ex.GetType().Name)
            };
        }

        return results;
    }

    public static IReadOnlyList<MetricSample> CollectThermal(CancellationToken ct = default)
    {
        try
        {
            using var session = Microsoft.Management.Infrastructure.CimSession.Create(
                Environment.MachineName);
            var zones = session.QueryInstances(@"root\wmi",
                "SELECT InstanceName, CurrentTemperature FROM MSAcpi_ThermalZoneTemperature");
            double? maxC = null;
            string? source = null;
            foreach (var zone in zones)
            {
                ct.ThrowIfCancellationRequested();
                using (zone)
                {
                    var raw = zone.CimInstanceProperties["CurrentTemperature"]?.Value;
                    if (raw is not ushort and not short and not int and not uint and not long)
                        continue; // missing or typed oddly — skip, never guess
                    var c = Convert.ToDouble(raw) / 10.0 - 273.15; // tenths of kelvin
                    if (c is < -50 or > 150) continue;              // range guard
                    if (maxC is null || c > maxC) { maxC = c; source = "MSAcpi_ThermalZoneTemperature"; }
                }
            }
            if (maxC is null)
                return new[] { MetricSample.Unavailable(MetricKind.CpuTemperatureCelsius, "no ACPI thermal zone readable") };
            return new[]
            {
                new MetricSample(MetricKind.CpuTemperatureCelsius, maxC.Value, "°C",
                    MetricConfidence.Estimated, DateTimeOffset.UtcNow, source!)
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new[] { MetricSample.Unsupported(MetricKind.CpuTemperatureCelsius, "thermal query failed: " + ex.GetType().Name) };
        }
    }

    /// <summary>
    /// Samples a PDH counter and returns the max valid instance value.
    /// Fail-closed: PDH errors, bad counter statuses and out-of-range values
    /// return null (→ Unavailable), so bad marshaling can never surface as a
    /// Measured reading.
    /// </summary>
    private static double? SampleMaxCounter(string counterPath, CancellationToken ct)
    {
        var query = IntPtr.Zero;
        try
        {
            if (PdhOpenQuery(IntPtr.Zero, IntPtr.Zero, out query) != 0) return null;
            if (PdhAddEnglishCounter(query, counterPath, IntPtr.Zero, out var counter) != 0) return null;
            if (PdhCollectQueryData(query) != 0) return null;
            Thread.Sleep(120); // baseline + interval for a meaningful delta
            ct.ThrowIfCancellationRequested();
            if (PdhCollectQueryData(query) != 0) return null;

            uint bufferSize = 0, itemCount = 0;
            var status = PdhGetFormattedCounterArray(counter, PDH_FMT_DOUBLE, ref bufferSize, ref itemCount, IntPtr.Zero, IntPtr.Zero);
            if (status != PDH_MORE_DATA && status != 0 || bufferSize == 0) return null;
            var buffer = Marshal.AllocHGlobal((int)bufferSize);
            try
            {
                status = PdhGetFormattedCounterArray(counter, PDH_FMT_DOUBLE, ref bufferSize, ref itemCount, buffer, IntPtr.Zero);
                if (status != 0) return null;

                var stride = Marshal.SizeOf<PdhCounterValueItem>();
                double? max = null;
                for (var i = 0; i < itemCount; i++)
                {
                    var item = Marshal.PtrToStructure<PdhCounterValueItem>(buffer + i * stride);
                    if (item.Value.Cstatus != 0) continue;         // PDH_CSTATUS_VALID
                    var v = item.Value.DoubleValue;
                    if (v is < 0 or > 100_000) continue;           // sanity range
                    if (max is null || v > max) max = v;
                }
                return max;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
        finally
        {
            if (query != IntPtr.Zero) PdhCloseQuery(query);
        }
    }

    /// <summary>Driver-exposed total VRAM (qwMemorySize/MemorySize, MB) from the display adapter registry.</summary>
    private static double? ReadTotalVramMB()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Control\Video");
            if (key is null) return null;
            foreach (var guid in key.GetSubKeyNames())
            {
                using var inst = key.OpenSubKey(Path.Combine(guid, "0000"));
                if (inst is null) continue;
                foreach (var valueName in new[] { "qwMemorySize", "MemorySize" })
                {
                    var raw = inst.GetValue(valueName);
                    if (raw is null) continue;
                    var bytes = raw is long l ? l
                        : raw is int i ? i
                        : long.TryParse(raw.ToString(), out var parsed) ? parsed : 0;
                    if (bytes <= 0) continue;
                    var mb = bytes >= 1 << 20 ? bytes / (1024.0 * 1024.0) : bytes; // bytes vs explicit MB
                    if (mb is > 64 and < 128 * 1024) return Math.Round(mb);
                }
            }
        }
        catch { /* absent on some drivers — honest gap */ }
        return null;
    }

    private const uint PDH_FMT_DOUBLE = 0x00000200;
    private const int PDH_MORE_DATA = -2147481583; // 0x800005D2

    [StructLayout(LayoutKind.Sequential)]
    private struct PdhFmtCounterValue
    {
        public int Cstatus;
        public double DoubleValue;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PdhCounterValueItem
    {
        public IntPtr szName;
        public PdhFmtCounterValue FmtValue;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhOpenQuery(IntPtr userData, IntPtr dataSource, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhAddEnglishCounter(IntPtr query, string counterPath, IntPtr userData, out IntPtr counter);

    [DllImport("pdh.dll")]
    private static extern int PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhGetFormattedCounterArray(IntPtr counter, uint format, ref uint bufferSize,
        ref uint itemCount, IntPtr itemBuffer, IntPtr scale);

    [DllImport("pdh.dll")]
    private static extern int PdhCloseQuery(IntPtr query);
}
