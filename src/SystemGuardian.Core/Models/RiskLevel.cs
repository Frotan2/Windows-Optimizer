namespace SystemGuardian.Core.Models;

/// <summary>Risk classification for an operation or recommendation.</summary>
public enum RiskLevel
{
    None = 0,
    Low = 1,
    Medium = 2,
    High = 3,
    Critical = 4
}
