using SystemGuardian.Core.Models;

namespace SystemGuardian.Core.Abstractions;

/// <summary>Manages performance profiles and live workload detection.</summary>
public interface IProfileManager
{
    PerformanceProfile ActiveProfile { get; }
    ProfileDefinition ActiveDefinition { get; }

    /// <summary>Detect the current workload from a snapshot (no side effects).</summary>
    WorkloadContext DetectWorkload(SystemSnapshot snapshot, WorkloadContext previous);

    /// <summary>Switch the active profile (persisted).</summary>
    Task SetProfileAsync(PerformanceProfile profile, CancellationToken cancellationToken = default);

    /// <summary>Merge profile + detected workload to decide whether maintenance may run.</summary>
    bool MayRunMaintenance(WorkloadContext workload);
}
