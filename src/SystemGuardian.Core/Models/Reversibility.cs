namespace SystemGuardian.Core.Models;

/// <summary>How easily a change can be undone.</summary>
public enum Reversibility
{
    /// <summary>Fully automatic rollback available.</summary>
    Automatic,

    /// <summary>Manual steps exist and are documented.</summary>
    Manual,

    /// <summary>Partial; some state cannot be restored.</summary>
    Partial,

    /// <summary>Irreversible (e.g. deleted data without quarantine).</summary>
    None
}
