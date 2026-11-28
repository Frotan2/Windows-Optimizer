namespace SystemGuardian.Core.Models;

/// <summary>Category of a recommendation, used for grouping and routing.</summary>
public enum RecommendationCategory
{
    Startup,
    BackgroundActivity,
    RedundantSoftware,
    ResourceIntensiveProcess,
    ScheduledTask,
    Storage,
    Battery,
    Thermal,
    Performance,
    Configuration,
    Security,
    Updates,
    Driver,
    Reliability,
    Other
}
