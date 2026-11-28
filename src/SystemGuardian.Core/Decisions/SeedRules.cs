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
                Risk = RiskLevel.Low,
                Confidence = ConfidenceLevel.Medium,
                Reversibility = Reversibility.Automatic,
                SafeAlternative = "Disable individually via Settings > Apps > Startup, or let System Guardian disable after approval.",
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
            Title = $"Duplicate installation detected: {g.Key}",
            Description = $"{g.Count()} versions of '{g.Key}' are installed.",
            Reason = "Multiple versions of the same application waste storage and can confuse file associations.",
            Evidence = g.Select(x => $"{x.Version} @ {x.InstallLocation}").ToList(),
            ExpectedBenefit = "Reclaims storage and simplifies maintenance.",
            Risk = RiskLevel.Low,
            Confidence = ConfidenceLevel.Medium,
            Reversibility = Reversibility.Manual,
            SafeAlternative = "Keep the newest version; remove older ones via Apps & Features after approval.",
            ProposedAction = new OperationPlan
            {
                OperationKey = "UninstallApplication",
                DisplayName = $"Uninstall older copies of {g.Key}",
                Risk = RiskLevel.Low,
                RequiredPrivilege = PrivilegeRequirement.Elevated,
                SupportsDryRun = true,
                Parameters = new Dictionary<string, string> { ["displayName"] = g.Key }
            }
        }).ToList();
    }
}

/// <summary>Identifies storage waste from old temporary files (preview-only, safe).</summary>
public sealed class StorageWasteRule : IRule
{
    public string Id => "storage-waste";
    public RecommendationCategory Category => RecommendationCategory.Storage;

    public IReadOnlyList<Recommendation> Evaluate(SystemSnapshot s, ProtectionList p)
    {
        // Snapshot metrics do not contain temp size; the platform adapter exposes
        // EstimateTempBytesAsync. This rule demonstrates the contract and only
        // fires when a measured metric is present.
        var temp = s.GetMetric(Models.MetricKind.DiskFreeGB);
        if (temp is null || temp.Confidence != MetricConfidence.Measured) return Array.Empty<Recommendation>();
        // Real temp-size evidence is supplied by the platform layer; placeholder guard.
        return Array.Empty<Recommendation>();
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
            .Where(pr => pr.CpuPercent > 25)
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
                Description = string.Join(", ", hogs.Select(h => $"{h.Name} ({h.CpuPercent:0}%%)")),
                Reason = "Sustained CPU above 25% by a single process can indicate runaway activity.",
                Evidence = hogs.Select(h => $"{h.Name} pid={h.Id} cpu={h.CpuPercent:0}% ram={h.WorkingSetMB}MB").ToList(),
                ExpectedBenefit = "Identifying the cause can improve responsiveness and thermals.",
                Risk = RiskLevel.Low,
                Confidence = ConfidenceLevel.High,
                Reversibility = Reversibility.Manual,
                SafeAlternative = "Investigate before acting; do not terminate protected or system processes.",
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
                Risk = RiskLevel.None,
                Confidence = ConfidenceLevel.Medium,
                Reversibility = Reversibility.None,
                SafeAlternative = "Enable Battery Saver profile to extend runtime."
            });
        }
        return recs;
    }
}
