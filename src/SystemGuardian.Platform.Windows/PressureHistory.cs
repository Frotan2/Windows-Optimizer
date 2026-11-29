using System.Text.Json;

namespace SystemGuardian.Core.Platform.Windows;

public sealed record PressureTrend(string Name, int TopGroupAppearances, long LargestPrivateMiB);
public sealed record PressureHistoryReport(IReadOnlyList<MemoryPressureCapture> Captures, IReadOnlyList<PressureTrend> RepeatedTopGroups);

/// <summary>Bounded local history of high-RAM diagnoses. Rankings describe observations, not leaks or disuse.</summary>
public static class PressureHistory
{
    public static PressureHistoryReport Append(PressureHistoryReport? old, MemoryPressureCapture capture)
    {
        var captures = (old?.Captures ?? Array.Empty<MemoryPressureCapture>())
            .Where(c => c.Timestamp >= capture.Timestamp.AddDays(-7) && c.Timestamp < capture.Timestamp)
            .Append(capture).OrderBy(c => c.Timestamp).TakeLast(16).ToArray();
        var trends = captures.SelectMany(c => c.Report.Apps.Take(5).Select(a => (a.Name, a.PrivateMiB)))
            .GroupBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() >= 3)
            .Select(g => new PressureTrend(g.Key, g.Count(), g.Max(a => a.PrivateMiB)))
            .OrderByDescending(g => g.TopGroupAppearances).ThenByDescending(g => g.LargestPrivateMiB).Take(10).ToArray();
        return new(captures, trends);
    }

    public static PressureHistoryReport? Read(string path)
    {
        if (!File.Exists(path)) return null;
        if (new FileInfo(path).Length > 1048576) throw new InvalidDataException("Pressure history exceeds its size limit.");
        using var stream = File.OpenRead(path);
        return JsonSerializer.Deserialize<PressureHistoryReport>(stream) ?? throw new InvalidDataException("Pressure history unavailable.");
    }

    public static void Record(string path, MemoryPressureCapture capture)
    {
        PressureHistoryReport? previous = null;
        try { previous = Read(path); }
        catch (Exception ex) when (ex is IOException or JsonException) { }
        var next = Append(previous, capture);
        var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, next);
                if (stream.Length > 1048576) throw new InvalidDataException("Pressure history size limit exceeded.");
                stream.Flush(flushToDisk: true);
            }
            File.Move(tmp, path, overwrite: true);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }
}
