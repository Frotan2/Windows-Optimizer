namespace SystemGuardian.Core.Models;

/// <summary>A detected workload class the agent should adapt to.</summary>
public enum WorkloadKind
{
    Idle,
    GeneralProductivity,
    Development,
    Rendering,
    Gaming,
    Trading,
    Meeting,
    Backup,
    Installation,
    Critical
}

/// <summary>
/// The agent's live understanding of what the machine is doing, used to pause or
/// defer maintenance and to select a profile.
/// </summary>
public sealed record WorkloadContext(
    WorkloadKind Kind,
    double Confidence,
    bool IsFullScreen,
    bool OnBattery,
    double BatteryPercent,
    bool ThermalThrottling,
    bool UserActive,
    IReadOnlyList<string> DetectedProcesses)
{
    /// <summary>True when maintenance should be paused (interruptions unacceptable).</summary>
    public bool ShouldPauseMaintenance =>
        Kind is WorkloadKind.Gaming or WorkloadKind.Trading or WorkloadKind.Rendering
            or WorkloadKind.Meeting or WorkloadKind.Critical or WorkloadKind.Backup or WorkloadKind.Installation
        || IsFullScreen
        || (OnBattery && BatteryPercent < 20)
        || ThermalThrottling;
}
