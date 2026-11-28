using SystemGuardian.Core.Abstractions;
using SystemGuardian.Core.Models;
using Microsoft.Extensions.Logging;

namespace SystemGuardian.Core.Profiles;

/// <summary>
/// Manages performance profiles and detects the current workload so maintenance
/// can be deferred during sensitive activities (gaming, trading, rendering, etc.).
/// </summary>
public sealed class ProfileManager : IProfileManager
{
    private readonly ILogger<ProfileManager> _logger;
    private readonly object _sync = new();
    private PerformanceProfile _active = PerformanceProfile.SmartAdaptive;

    public ProfileManager(ILogger<ProfileManager> logger, PerformanceProfile initial = PerformanceProfile.SmartAdaptive)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _active = initial;
    }

    public PerformanceProfile ActiveProfile { get { lock (_sync) return _active; } }
    public ProfileDefinition ActiveDefinition => ProfileDefinition.For(ActiveProfile);

    public WorkloadContext DetectWorkload(SystemSnapshot snapshot, WorkloadContext previous)
    {
        if (snapshot is null) throw new ArgumentNullException(nameof(snapshot));

        var procs = snapshot.Processes.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        string Hit(params string[] keys) => keys.FirstOrDefault(k => procs.Any(p => p.Contains(k, StringComparison.OrdinalIgnoreCase))) ?? string.Empty;

        var detected = new List<string>();
        WorkloadKind kind = WorkloadKind.GeneralProductivity;
        double confidence = 0.5;

        if (!string.IsNullOrEmpty(Hit("game", "steam", "epicgames", "battle.net", "xbox")))
        {
            kind = WorkloadKind.Gaming; confidence = 0.8; detected.Add("game-client");
        }
        else if (!string.IsNullOrEmpty(Hit("tws", "trading", "thinkorswim", "metatrader", "cqg", "bloomberg")))
        {
            kind = WorkloadKind.Trading; confidence = 0.85; detected.Add("trading-terminal");
        }
        else if (!string.IsNullOrEmpty(Hit("premiere", "resolve", "blender", "maya", "nuke", "encoder", "aftereffects")))
        {
            kind = WorkloadKind.Rendering; confidence = 0.8; detected.Add("render-tool");
        }
        else if (!string.IsNullOrEmpty(Hit("devenv", "msbuild", "dotnet", "code", "vim", "postgres", "mongod", "sqlservr", "docker")))
        {
            kind = WorkloadKind.Development; confidence = 0.7; detected.Add("dev-tooling");
        }
        else if (!string.IsNullOrEmpty(Hit("teams", "zoom", "webex", "meet")))
        {
            kind = WorkloadKind.Meeting; confidence = 0.7; detected.Add("meeting");
        }

        // Heuristic idle: very few processes and low CPU.
        var cpu = snapshot.Numeric(Models.MetricKind.CpuUsagePercent);
        if (cpu is <= 3 and >= 0 && snapshot.Processes.Count < 60)
        {
            kind = kind == WorkloadKind.GeneralProductivity ? WorkloadKind.Idle : kind;
            confidence = Math.Max(confidence, 0.6);
        }

        var onBattery = snapshot.Battery.OnBattery;
        var batt = snapshot.Battery.Percent ?? 100;
        var throttle = snapshot.Numeric(Models.MetricKind.ThermalThrottling) is 1;

        return new WorkloadContext(kind, confidence, previous.IsFullScreen, onBattery, batt, throttle,
            kind != WorkloadKind.Idle, detected);
    }

    public bool MayRunMaintenance(WorkloadContext workload)
    {
        if (workload is null) throw new ArgumentNullException(nameof(workload));
        var allowed = !workload.ShouldPauseMaintenance;
        if (!allowed)
            _logger.LogInformation("Maintenance deferred: workload {Kind} (fullscreen={Fs}, batt={B}%, throttle={T}).",
                workload.Kind, workload.IsFullScreen, workload.BatteryPercent, workload.ThermalThrottling);
        return allowed;
    }

    public Task SetProfileAsync(PerformanceProfile profile, CancellationToken cancellationToken = default)
    {
        lock (_sync) _active = profile;
        _logger.LogInformation("Active profile set to {Profile}.", profile);
        return Task.CompletedTask;
    }
}
