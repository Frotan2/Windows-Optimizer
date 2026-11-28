namespace SystemGuardian.Core.Models;

/// <summary>Confidence the engine places in a recommendation's correctness.</summary>
public enum ConfidenceLevel
{
    /// <summary>Based on direct, measured evidence.</summary>
    High = 3,

    /// <summary>Based on estimated evidence or strong heuristic.</summary>
    Medium = 2,

    /// <summary>Speculative; show but do not auto-act.</summary>
    Low = 1
}
