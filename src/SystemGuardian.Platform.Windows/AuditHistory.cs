using System.Text.Json;

namespace SystemGuardian.Core.Platform.Windows;

public sealed record LocalAuditSample(DateTimeOffset Timestamp, double? CpuPercent, double? RamPercent, double? DiskFreeGiB, double? DiskFreePercent);
public sealed record LocalAuditReport(DateTimeOffset Timestamp, double? CpuPercent, double? RamPercent, double? DiskFreeGiB, double? DiskFreePercent,
    IReadOnlyList<LocalAuditSample> History, IReadOnlyList<string> Recommendations);

public static class AuditHistory
{
    public static LocalAuditReport Append(LocalAuditReport? previous, LocalAuditSample sample)
    {
        var history = (previous?.History ?? Array.Empty<LocalAuditSample>())
            .Where(x => x.Timestamp <= sample.Timestamp && x.Timestamp >= sample.Timestamp.AddDays(-7))
            .Append(sample).OrderBy(x => x.Timestamp).TakeLast(48).ToArray();
        var tips = new List<string>();
        var highRam = history.Count(x => x.RamPercent is >= 85 and <= 100);
        var highCpu = history.Count(x => x.CpuPercent is >= 80 and <= 100);
        if (highRam >= 3) tips.Add($"High RAM usage observed in {highRam} separate samples; review memory-heavy apps after saving work. This is not proof of continuous pressure.");
        if (highCpu >= 3) tips.Add($"High CPU usage observed in {highCpu} separate samples; review workloads. Do not interrupt active rendering or trading.");
        if (sample.DiskFreeGiB is >= 0 and < 10 || sample.DiskFreePercent is >= 0 and < 10)
            tips.Add("System drive free space is low. Review Windows Storage or individually approved temporary-file cleanup.");
        return new(sample.Timestamp, sample.CpuPercent, sample.RamPercent, sample.DiskFreeGiB, sample.DiskFreePercent, history, tips);
    }

    public static LocalAuditReport? Read(string path)
    {
        if (!File.Exists(path)) return null;
        if (new FileInfo(path).Length > 131072) throw new InvalidDataException("Local audit report exceeds its size limit.");
        using var stream = File.OpenRead(path);
        return JsonSerializer.Deserialize<LocalAuditReport>(stream, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidDataException("Local audit report is unreadable.");
    }
}
