namespace SystemGuardian.Core.Platform.Windows;

public sealed record FreeSpaceSample(string Volume, long AvailableBytes, DateTimeOffset Timestamp);
public sealed record CleanupEvidence(FreeSpaceSample? Before, FreeSpaceSample? After, long? ObservedDeltaBytes, long VerifiedLogicalBytes, int Deleted, int Skipped, int Unverified);

/// <summary>Measure observed free-space change separately from verified logical bytes removed. Concurrent activity can affect the delta.</summary>
public static class MaintenanceEvidence
{
    public static FreeSpaceSample? SampleTempVolume()
    {
        try
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(local)) return null;
            var root = Path.GetPathRoot(local);
            if (root is null) return null;
            var drive = new DriveInfo(root);
            return drive.IsReady && drive.DriveType == DriveType.Fixed
                ? new FreeSpaceSample(drive.Name, drive.AvailableFreeSpace, DateTimeOffset.UtcNow) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    public static CleanupEvidence Compare(FreeSpaceSample? before, FreeSpaceSample? after, TempCleanupResult result)
    {
        long? delta = before is not null && after is not null && before.AvailableBytes >= 0 && after.AvailableBytes >= 0
            && after.Timestamp >= before.Timestamp && string.Equals(before.Volume, after.Volume, StringComparison.OrdinalIgnoreCase)
            ? after.AvailableBytes - before.AvailableBytes : null;
        return new(before, after, delta, result.DeletedLogicalBytes, result.Deleted, result.Skipped, result.Unverified);
    }

    public static string Describe(CleanupEvidence evidence)
    {
        string delta = evidence.ObservedDeltaBytes is long value
            ? $"{value / 1048576.0:+0.00;-0.00;0.00} MiB observed free-space change on {evidence.After!.Volume}"
            : "Observed free-space change unavailable";
        return $"Verified logical bytes removed: {evidence.VerifiedLogicalBytes:N0}. {delta}. Other system activity can affect this change; it is not proof of reclaimed physical allocation or speedup.";
    }
}
