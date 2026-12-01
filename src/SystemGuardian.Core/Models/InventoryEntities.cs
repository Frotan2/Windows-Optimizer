namespace SystemGuardian.Core.Models;

/// <summary>An installed application discovered from ARP / MSIX / Store.</summary>
public sealed record AppInventoryItem(
    string DisplayName,
    string? Publisher,
    string? Version,
    string InstallLocation,
    long? SizeBytes,
    DateTimeOffset? InstallDate,
    string UninstallCommand,
    bool SystemComponent,
    string Source);

/// <summary>A startup entry (registry / scheduled task / shell).</summary>
public sealed record StartupItem(
    string Name,
    string Command,
    string Location,
    string User,
    string? Impact,            // Low / Medium / High / Unspecified
    bool Enabled);

/// <summary>A Windows service snapshot.</summary>
public sealed record ServiceInfo(
    string Name,
    string DisplayName,
    string StartupType,        // Automatic / Manual / Disabled / Delayed
    string Status,             // Running / Stopped / ...
    bool IsEssential,
    bool IsProtected);

/// <summary>A scheduled task snapshot.</summary>
public sealed record ScheduledTaskInfo(
    string Name,
    string Folder,
    string State,              // Ready / Disabled / Running
    string? LastResult,
    DateTimeOffset? LastRunTime,
    string Author,
    string Action);

/// <summary>A running process snapshot (no PII beyond what Task Manager shows).</summary>
public sealed record ProcessInfo(
    int Id,
    string Name,
    long WorkingSetMB,
    double? CpuPercent,
    string? ExecutablePath);

/// <summary>A logical disk snapshot.</summary>
public sealed record DiskInfo(
    string DeviceId,
    long TotalBytes,
    long FreeBytes,
    double? AverageLatencyMs,
    string? SmartHealth,       // Healthy / Warning / Unknown
    bool Supported);

/// <summary>Battery / power snapshot (desktops report Unsupported).</summary>
public sealed record BatteryInfo(
    MetricConfidence Confidence,
    int? Percent,
    int? HealthPercent,
    int? ChargeCycles,
    string? PowerPlan,
    bool OnBattery);

/// <summary>Security subsystem snapshot (read-only, never mutated).</summary>
public sealed record SecurityStatus(
    bool DefenderEnabled,
    bool RealTimeProtection,
    DateTimeOffset? SignatureUpdated,
    bool FirewallOn,
    bool UacEnabled,
    bool BitLockerActive,
    bool SecureBoot);

/// <summary>Windows Update snapshot.</summary>
public sealed record UpdateStatus(
    bool AutoUpdateEnabled,
    DateTimeOffset? LastSuccess,
    int PendingCount,
    string? PendingTitles);

/// <summary>Reliability / crash snapshot.</summary>
public sealed record ReliabilityInfo(
    double? StabilityIndex,
    int SystemCrashesLastWeek,
    IReadOnlyList<string> TopCrashModules);

/// <summary>Driver / hardware snapshot.</summary>
/// <summary>A user project discovered by the bounded ProjectScanner.</summary>
public sealed record ProjectInfo(
    string Name,
    string Path,
    string Kind,
    DateTimeOffset LastWriteUtc,
    bool ActiveRecently);

public sealed record DriverInfo(
    string DeviceName,
    string DriverVersion,
    string Provider,
    DateTimeOffset? DriverDate,
    bool Signed,
    bool Problem);
