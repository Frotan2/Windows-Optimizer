using SystemGuardian.Core.Models;

namespace SystemGuardian.Core.Decisions;

/// <summary>Seed rules covering the most common, safe-to-surface findings.</summary>
public sealed class StartupImpactRule : IRule
{
    public string Id => "startup-impact";
    public RecommendationCategory Category => RecommendationCategory.Startup;

    public IReadOnlyList<Recommendation> Evaluate(SystemSnapshot s, ProtectionList p)
    {
        // Surface only *enabled* startup items the user is likely able to disable,
        // and never automatically recommend disabling anything protected.
        var noisy = s.StartupItems
            .Where(i => i.Enabled && i.Impact is "High" or "Medium")
            .Where(i => !p.IsProtected(i.Name) && !p.IsProtected(Path.GetFileNameWithoutExtension(i.Command)))
            .Take(8)
            .ToList();

        if (noisy.Count == 0) return Array.Empty<Recommendation>();

        var evidence = noisy.Select(i => $"{i.Name} ({i.Impact}) — {i.Location}").ToList();
        return new[]
        {
            new Recommendation
            {
                Category = Category,
                Title = $"{noisy.Count} startup item(s) may be slowing sign-in",
                Description = "These enabled startup entries have a high or medium impact on boot and sign-in.",
                Reason = "Startup items with high/medium impact increase boot and sign-in time.",
                Evidence = evidence,
                ExpectedBenefit = "Faster sign-in and lower background resource use after boot.",
                ActualImpact = $"Each enabled entry adds work during sign-in: {string.Join(", ", noisy.Select(n => n.Name))}.",
                MeasurableOutcome = "After disabling, the next sign-in shows fewer startup entries in Task Manager and sign-in completes faster.",
                Risk = RiskLevel.Low,
                Confidence = ConfidenceLevel.Medium,
                Reversibility = Reversibility.Automatic,
                SafeAlternative = "Review each entry in Windows Settings > Apps > Startup; the preview cannot disable startup items.",
                ProposedAction = new OperationPlan
                {
                    OperationKey = "DisableStartupItem",
                    DisplayName = "Disable selected startup items",
                    Risk = RiskLevel.Low,
                    RequiredPrivilege = PrivilegeRequirement.StandardUser,
                    SupportsDryRun = true,
                    Parameters = new Dictionary<string, string> { ["names"] = string.Join(";", noisy.Select(n => n.Name)) }
                }
            }
        };
    }
}

/// <summary>Flags redundant/obsolete applications for review (never auto-uninstall).</summary>
public sealed class RedundantAppRule : IRule
{
    public string Id => "redundant-app";
    public RecommendationCategory Category => RecommendationCategory.RedundantSoftware;

    public IReadOnlyList<Recommendation> Evaluate(SystemSnapshot s, ProtectionList p)
    {
        var byName = s.InstalledApps
            .Where(a => !a.SystemComponent)
            .Where(a => !p.IsProtected(a.DisplayName) && !p.IsProtected(Path.GetFileNameWithoutExtension(a.UninstallCommand)))
            .GroupBy(a => a.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Take(5)
            .ToList();

        if (byName.Count == 0) return Array.Empty<Recommendation>();

        return byName.Select(g => new Recommendation
        {
            Category = Category,
            Title = $"Multiple app inventory entries: {g.Key}",
            Description = $"{g.Count()} entries share this display name; they may be legitimate components or versions.",
            Reason = "Matching names alone do not prove redundancy; verify publisher, architecture, version and dependencies.",
            Evidence = g.Select(x => $"{x.Version} @ {x.InstallLocation}").ToList(),
            ExpectedBenefit = "Review may identify a genuinely unnecessary installation. No savings are assumed.",
            ActualImpact = $"{g.Count()} inventory entries named '{g.Key}' compete for disk space and may duplicate shared components.",
            MeasurableOutcome = "After removing a confirmed duplicate, the installed-apps list shows a single entry and free space increases by the measured install size.",
            Risk = RiskLevel.Low,
            Confidence = ConfidenceLevel.Medium,
            Reversibility = Reversibility.Manual,
            SafeAlternative = "Review in Windows Installed Apps; never remove shared runtimes or dependencies based on name alone."
        }).ToList();
    }
}

/// <summary>Surfaces measured disk-space pressure, never claims reclaimable bytes.</summary>
public sealed class StorageWasteRule : IRule
{
    public string Id => "storage-pressure";
    public RecommendationCategory Category => RecommendationCategory.Storage;

    public IReadOnlyList<Recommendation> Evaluate(SystemSnapshot s, ProtectionList p) =>
        s.Disks.Where(d => d.Supported && d.TotalBytes >= 20L * 1024 * 1024 * 1024 &&
            d.FreeBytes >= 0 && d.FreeBytes <= d.TotalBytes &&
            (d.FreeBytes < 10L * 1024 * 1024 * 1024 || d.FreeBytes / (double)d.TotalBytes < .10))
            .Select(d => new Recommendation
            {
                Category = Category,
                Title = $"Low free space on {d.DeviceId}",
                Description = $"{d.FreeBytes / 1073741824.0:N1} GiB free of {d.TotalBytes / 1073741824.0:N1} GiB.",
                Reason = "Limited free space can interfere with updates, rendering and temporary files.",
                Evidence = new[] { $"Free bytes={d.FreeBytes}; total bytes={d.TotalBytes}" },
                ExpectedBenefit = "Review storage usage and reclaim space from files you confirm are unnecessary.",
                ActualImpact = $"Only {d.FreeBytes / 1073741824.0:N1} GiB remains on {d.DeviceId}; updates and temporary files may fail when it runs out.",
                MeasurableOutcome = $"After cleanup, {d.DeviceId} free space measured by Windows Storage settings is above 10% of total.",
                Risk = RiskLevel.None, Confidence = ConfidenceLevel.High, Reversibility = Reversibility.None,
                SafeAlternative = "Open Windows Storage settings or preview eligible temporary files. Never remove project data."
            }).ToList();
}

/// <summary>Reports measured RAM pressure without declaring applications unnecessary.</summary>
public sealed class MemoryPressureRule : IRule
{
    public string Id => "memory-pressure";
    public RecommendationCategory Category => RecommendationCategory.Performance;
    public IReadOnlyList<Recommendation> Evaluate(SystemSnapshot s, ProtectionList p)
    {
        var metric = s.GetMetric(MetricKind.RamUsedPercent);
        if (metric?.Confidence != MetricConfidence.Measured || metric.Value is not (>= 85 and <= 100))
            return Array.Empty<Recommendation>();
        return new[] { new Recommendation
        {
            Category = Category,
            Title = "High memory use observed",
            Description = $"Measured RAM use: {metric.Value:0.0}%.",
            Reason = "A high sample can indicate memory pressure, but rendering and other workloads may legitimately use RAM.",
            Evidence = new[] { $"RAM={metric.Value:0.0}% from {metric.Source}" },
            ExpectedBenefit = "Review memory-heavy applications after saving work; avoid interrupting critical workloads.",
            ActualImpact = $"RAM is {metric.Value:0.0}% used; the system may fall back to the page file and slow down.",
            MeasurableOutcome = "After closing unneeded apps, a resample shows RAM use below 85% without forced memory cleaning.",
            Risk = RiskLevel.None, Confidence = ConfidenceLevel.High, Reversibility = Reversibility.None,
            SafeAlternative = "Use Task Manager and close only applications you recognize and no longer need."
        }};
    }
}

/// <summary>Advisory review of startup inventory whose impact is not measured.</summary>
public sealed class StartupReviewRule : IRule
{
    public string Id => "startup-review";
    public RecommendationCategory Category => RecommendationCategory.Startup;
    public IReadOnlyList<Recommendation> Evaluate(SystemSnapshot s, ProtectionList p)
    {
        var entries = s.StartupItems.Where(x => x.Impact == "Unspecified" &&
            !p.IsProtected(x.Name) && !Safety.SafetyPolicy.IsProtectedComponent(x.Name)).Take(12).ToArray();
        if (entries.Length == 0) return Array.Empty<Recommendation>();
        return new[] { new Recommendation
        {
            Category = Category,
            Title = "Review startup entries",
            Description = $"{entries.Length} observed entries have no measured startup impact.",
            Reason = "The presence of a registry entry does not prove it is enabled, slow or unnecessary.",
            Evidence = entries.Select(x => x.Name).ToArray(),
            ExpectedBenefit = "Review startup applications in Windows and disable only items you recognize and do not need at sign-in.",
            ActualImpact = $"{entries.Length} sign-in entries ({string.Join(", ", entries.Take(4))}{(entries.Length > 4 ? ", …" : "")}) load without measured benefit data.",
            MeasurableOutcome = "After disabling an entry you do not need, Task Manager's Startup list shows it disabled and sign-in behaviour is unchanged or faster.",
            Risk = RiskLevel.None, Confidence = ConfidenceLevel.Medium, Reversibility = Reversibility.None,
            SafeAlternative = "Open Settings > Apps > Startup. Keep hardware, security and work-related applications."
        }};
    }
}

/// <summary>Detects high background CPU from a single process (informational).</summary>
public sealed class ResourceHogRule : IRule
{
    public string Id => "resource-hog";
    public RecommendationCategory Category => RecommendationCategory.ResourceIntensiveProcess;

    public IReadOnlyList<Recommendation> Evaluate(SystemSnapshot s, ProtectionList p)
    {
        var hogs = s.Processes
            .Where(pr => pr.Id > 0 && !Safety.SafetyPolicy.IsProtectedComponent(pr.Name))
            .Where(pr => pr.CpuPercent is > 25)
            .Where(pr => !p.IsProtected(pr.Name) && !p.IsProtected(Path.GetFileNameWithoutExtension(pr.ExecutablePath ?? pr.Name)))
            .OrderByDescending(pr => pr.CpuPercent)
            .Take(3)
            .ToList();

        if (hogs.Count == 0) return Array.Empty<Recommendation>();

        return new[]
        {
            new Recommendation
            {
                Category = Category,
                Title = $"{hogs.Count} process(es) using high CPU right now",
                Description = string.Join(", ", hogs.Select(h => $"{h.Name} ({h.CpuPercent:0}%)")),
                Reason = "A single high CPU sample is not proof of a runaway process; investigate the workload before changing it.",
                Evidence = hogs.Select(h => $"{h.Name} pid={h.Id} cpu={h.CpuPercent:0}% ram={h.WorkingSetMB}MB").ToList(),
                ExpectedBenefit = "Identifying the cause can improve responsiveness and thermals.",
                ActualImpact = string.Join("; ", hogs.Select(h => $"{h.Name} holds {h.CpuPercent:0}% CPU and {h.WorkingSetMB} MB right now")),
                MeasurableOutcome = "After addressing the cause, a resample shows the process below 25% CPU or no longer running.",
                Risk = RiskLevel.Low,
                Confidence = ConfidenceLevel.High,
                Reversibility = Reversibility.Manual,
                SafeAlternative = "Investigate in Task Manager; a high CPU reading can be legitimate. Save your work and avoid interrupting active applications.",
                ProposedAction = new OperationPlan
                {
                    OperationKey = "ThrottleProcess",
                    DisplayName = "Reduce process priority (temporary)",
                    Risk = RiskLevel.Low,
                    RequiredPrivilege = PrivilegeRequirement.StandardUser,
                    SupportsDryRun = true,
                    Parameters = new Dictionary<string, string> { ["pids"] = string.Join(";", hogs.Select(h => h.Id.ToString())) }
                }
            }
        };
    }
}

/// <summary>Detects battery drain risk on mobile systems.</summary>
public sealed class BatteryRule : IRule
{
    public string Id => "battery-health";
    public RecommendationCategory Category => RecommendationCategory.Battery;

    public IReadOnlyList<Recommendation> Evaluate(SystemSnapshot s, ProtectionList p)
    {
        if (s.Battery.Confidence is MetricConfidence.Unsupported or MetricConfidence.Unavailable)
            return Array.Empty<Recommendation>();

        var recs = new List<Recommendation>();
        if (s.Battery.HealthPercent is <= 80 and > 0)
        {
            recs.Add(new Recommendation
            {
                Category = Category,
                Title = "Battery health has declined",
                Description = $"Estimated battery health is {s.Battery.HealthPercent}%.",
                Reason = "Battery capacity below 80% reduces runtime and may indicate wear.",
                Evidence = new[] { $"Health={s.Battery.HealthPercent}%", $"Cycles={s.Battery.ChargeCycles}" },
                ExpectedBenefit = "Awareness enables better power planning; consider Battery Saver profile.",
                ActualImpact = $"Estimated capacity is {s.Battery.HealthPercent}% of design; unplugged runtime is proportionally shorter.",
                MeasurableOutcome = "Battery Saver profile is active on battery (Settings > System > Power) and runtime per charge improves or holds steady.",
                Risk = RiskLevel.None,
                Confidence = ConfidenceLevel.Medium,
                Reversibility = Reversibility.None,
                SafeAlternative = "Enable Battery Saver profile to extend runtime."
            });
        }
        return recs;
    }
}

/// <summary>
/// GPU pressure: dedicated VRAM ≥85% of measured total or GPU core ≥95%.
/// Fail-closed: fires only on validated readings, never on absent sensors.
/// </summary>
public sealed class GpuPressureRule : IRule
{
    public string Id => "gpu-pressure";
    public RecommendationCategory Category => RecommendationCategory.Performance;

    public IReadOnlyList<Recommendation> Evaluate(SystemSnapshot s, ProtectionList p)
    {
        double? usedMiB = s.GetMetric(MetricKind.GpuMemoryMB)?.Value;
        double? totalMiB = s.GetMetric(MetricKind.GpuMemoryTotalMB)?.Value;
        double? usagePct = s.GetMetric(MetricKind.GpuUsagePercent)?.Value;
        var usedSource = s.GetMetric(MetricKind.GpuMemoryMB)?.Source ?? "sensor";
        var usageSource = s.GetMetric(MetricKind.GpuUsagePercent)?.Source ?? "sensor";

        var vramPressure = usedMiB.HasValue && totalMiB is > 0 && usedMiB.Value / totalMiB.Value >= 0.85;
        var corePressure = usagePct is >= 95;
        if (!vramPressure && !corePressure) return Array.Empty<Recommendation>();

        var evidence = new List<string>();
        if (usedMiB.HasValue && totalMiB is > 0)
            evidence.Add($"Dedicated VRAM {usedMiB.Value:0} of {totalMiB.Value:0} MiB ({100.0 * usedMiB.Value / totalMiB.Value:0}%) from {usedSource}");
        if (usagePct.HasValue)
            evidence.Add($"GPU core {usagePct.Value:0}% from {usageSource}");
        if (evidence.Count == 0) return Array.Empty<Recommendation>(); // never emit without measured evidence

        var vramPercent = usedMiB.HasValue && totalMiB is > 0 ? 100.0 * usedMiB.Value / totalMiB.Value : 0;
        return new[] { new Recommendation
        {
            Category = Category,
            Title = vramPressure ? "GPU memory pressure observed" : "GPU utilization saturated",
            Description = vramPressure
                ? $"Dedicated VRAM use is {vramPercent:0}% of available capacity."
                : $"GPU core utilization is {usagePct!.Value:0}%.",
            Reason = vramPressure
                ? "VRAM near capacity forces texture swapping and stutter; core saturation alone can be a legitimate burst."
                : "Sustained GPU core saturation indicates the GPU is the bottleneck right now.",
            Evidence = evidence,
            ExpectedBenefit = "Lower GPU pressure improves frame pacing and application responsiveness.",
            ActualImpact = vramPressure
                ? $"VRAM {usedMiB!.Value:0}/{totalMiB!.Value:0} MiB used; the GPU will page system memory and stutter."
                : $"GPU core at {usagePct!.Value:0}%; other GPU work waits in queue.",
            MeasurableOutcome = vramPressure
                ? "After closing GPU-heavy apps, a resample shows dedicated VRAM below 85% of total."
                : "After the load ends, a resample shows GPU core below 95%.",
            Risk = RiskLevel.None,
            Confidence = ConfidenceLevel.High,
            Reversibility = Reversibility.None,
            SafeAlternative = "Close GPU-heavy applications or reduce in-app quality settings; never force-kill rendering work."
        }};
    }
}

/// <summary>
/// Thermal pressure: CPU ≥90°C or GPU ≥88°C. ACPI thermal zones are Estimated
/// confidence (reported as the sensor's reality, not invented precision).
/// </summary>
public sealed class ThermalRule : IRule
{
    public string Id => "thermal-pressure";
    public RecommendationCategory Category => RecommendationCategory.Thermal;

    private const double CpuThresholdC = 90;
    private const double GpuThresholdC = 88;

    public IReadOnlyList<Recommendation> Evaluate(SystemSnapshot s, ProtectionList p)
    {
        double? cpuC = s.GetMetric(MetricKind.CpuTemperatureCelsius)?.Value;
        double? gpuC = s.GetMetric(MetricKind.GpuTemperatureCelsius)?.Value;
        var cpuSource = s.GetMetric(MetricKind.CpuTemperatureCelsius)?.Source ?? "sensor";
        var gpuSource = s.GetMetric(MetricKind.GpuTemperatureCelsius)?.Source ?? "sensor";
        var hot = new List<string>();
        if (cpuC is >= CpuThresholdC)
            hot.Add($"CPU {cpuC.Value:0}°C ({cpuSource})");
        if (gpuC is >= GpuThresholdC)
            hot.Add($"GPU {gpuC.Value:0}°C ({gpuSource})");
        if (hot.Count == 0) return Array.Empty<Recommendation>();

        return new[] { new Recommendation
        {
            Category = Category,
            Title = "Thermal pressure observed",
            Description = string.Join("; ", hot) + " — above safe operating thresholds.",
            Reason = "Temperatures at these levels cause thermal throttling, reduced performance and long-term wear.",
            Evidence = hot,
            ExpectedBenefit = "Cooling improvements sustain boost clocks and reduce fan noise.",
            ActualImpact = string.Join("; ", hot) + "; the CPU/GPU will throttle to protect hardware.",
            MeasurableOutcome = "Under the same load, a resample shows CPU below 90°C and GPU below 88°C.",
            Risk = RiskLevel.None,
            Confidence = ConfidenceLevel.Medium, // ACPI zones are estimated-grade
            Reversibility = Reversibility.None,
            SafeAlternative = "Improve ventilation, clean dust filters and keep the laptop off soft surfaces; do not disable thermal protection."
        }};
    }
}

/// <summary>
/// Storage pressure near recently-active projects: warns and suggests
/// archiving — never proposes deleting project data.
/// </summary>
public sealed class ProjectActivityRule : IRule
{
    public string Id => "project-activity";
    public RecommendationCategory Category => RecommendationCategory.Storage;

    public IReadOnlyList<Recommendation> Evaluate(SystemSnapshot s, ProtectionList p)
    {
        var pressured = s.Disks.Any(d => d.Supported && d.TotalBytes >= 20L * 1024 * 1024 * 1024 &&
            d.FreeBytes >= 0 && d.FreeBytes <= d.TotalBytes &&
            (d.FreeBytes < 10L * 1024 * 1024 * 1024 || d.FreeBytes / (double)d.TotalBytes < .10));
        var active = (s.Projects ?? Array.Empty<ProjectInfo>()).Where(pr => pr.ActiveRecently).ToList();
        if (!pressured || active.Count == 0) return Array.Empty<Recommendation>();

        return new[] { new Recommendation
        {
            Category = Category,
            Title = $"Storage pressure near {active.Count} recently-active project(s)",
            Description = string.Join(", ", active.Take(4).Select(pr => $"{pr.Name} ({pr.Kind})")) +
                (active.Count > 4 ? " …" : "") + " were modified within the last 7 days while free space is low.",
            Reason = "Active projects need free space for builds, packages and temporary files; running out can break work in progress.",
            Evidence = active.Take(6).Select(pr => $"{pr.Name} @ {pr.Path} — last write {pr.LastWriteUtc:u}").ToList(),
            ExpectedBenefit = "Freeing space elsewhere keeps active work unblocked.",
            ActualImpact = "Low free space risks failed builds and unsaved work for these active projects.",
            MeasurableOutcome = "Free space on the system drive is restored above 10% without touching project folders.",
            Risk = RiskLevel.None,
            Confidence = ConfidenceLevel.Medium,
            Reversibility = Reversibility.None,
            SafeAlternative = "Archive old builds, caches and dependencies outside the project folders; never delete project sources without explicit review."
        }};
    }
}
