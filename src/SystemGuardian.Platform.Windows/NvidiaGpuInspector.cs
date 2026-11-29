using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace SystemGuardian.Core.Platform.Windows;

public sealed record NvidiaGpuReading(string Name, double? UtilizationPercent, double? UsedMiB, double? TotalMiB, double? TemperatureC, string Driver);
public sealed record NvidiaGpuReport(IReadOnlyList<NvidiaGpuReading> Gpus, string Message, DateTimeOffset Timestamp);

/// <summary>Explicit on-demand, read-only NVIDIA driver query. No shell, PATH search, download, polling or device changes.</summary>
public static class NvidiaGpuInspector
{
    public static async Task<NvidiaGpuReport> InspectAsync(CancellationToken ct = default)
    {
        var candidates = new[] {
            Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NVIDIA Corporation", "NVSMI", "nvidia-smi.exe")
        };
        var exe = candidates.FirstOrDefault(p => Path.IsPathFullyQualified(p) && File.Exists(p));
        if (exe is null) return new(Array.Empty<NvidiaGpuReading>(), "NVIDIA driver query tool not found in supported system locations.", DateTimeOffset.UtcNow);
        using var child = new Process { StartInfo = new ProcessStartInfo(exe) {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(exe)!
        }};
        child.StartInfo.ArgumentList.Add("--query-gpu=name,utilization.gpu,memory.used,memory.total,temperature.gpu,driver_version");
        child.StartInfo.ArgumentList.Add("--format=csv,noheader,nounits");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        if (!child.Start()) throw new InvalidOperationException("NVIDIA query could not start.");
        try
        {
            var stdout = child.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderr = child.StandardError.ReadToEndAsync(timeout.Token);
            await child.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            var output = await stdout.ConfigureAwait(false);
            _ = await stderr.ConfigureAwait(false);
            if (child.ExitCode != 0) return new(Array.Empty<NvidiaGpuReading>(), $"NVIDIA query unavailable (exit {child.ExitCode}).", DateTimeOffset.UtcNow);
            var rows = Parse(output);
            return new(rows, rows.Count == 0 ? "No valid GPU readings returned." : "Read-only driver snapshot; unsupported fields are unavailable.", DateTimeOffset.UtcNow);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new(Array.Empty<NvidiaGpuReading>(), "NVIDIA query timed out.", DateTimeOffset.UtcNow);
        }
        finally
        {
            if (!child.HasExited)
            {
                try { child.Kill(); await child.WaitForExitAsync().ConfigureAwait(false); }
                catch (InvalidOperationException) { }
            }
        }
    }

    internal static IReadOnlyList<NvidiaGpuReading> Parse(string output)
    {
        var list = new List<NvidiaGpuReading>();
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Take(32))
        {
            var fields = Csv(line.TrimEnd('\r'));
            if (fields.Count != 6 || string.IsNullOrWhiteSpace(fields[0])) continue;
            double? Number(int i, double min, double max) => double.TryParse(fields[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var d)
                && double.IsFinite(d) && d >= min && d <= max ? d : null;
            var used = Number(2, 0, 10_000_000); var total = Number(3, 1, 10_000_000);
            if (used > total) used = null;
            list.Add(new(fields[0], Number(1, 0, 100), used, total, Number(4, -50, 150), fields[5]));
        }
        return list.AsReadOnly();
    }

    private static List<string> Csv(string line)
    {
        var fields = new List<string>(); var field = new StringBuilder(); bool quoted = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '"')
            {
                if (quoted && i + 1 < line.Length && line[i+1] == '"') { field.Append('"'); i++; }
                else quoted = !quoted;
            }
            else if (c == ',' && !quoted) { fields.Add(field.ToString().Trim()); field.Clear(); }
            else field.Append(c);
        }
        if (quoted) return new();
        fields.Add(field.ToString().Trim()); return fields;
    }
}
