namespace SystemGuardian.Core.Models;

/// <summary>
/// How trustworthy a metric value is. The UI and decision engine treat these
/// differently; we never present an <see cref="Estimated"/> or
/// <see cref="Unavailable"/> value as a hard measurement.
/// </summary>
public enum MetricConfidence
{
    /// <summary>Read directly from a sensor or authoritative API.</summary>
    Measured,

    /// <summary>Derived or interpolated; directionally useful, not exact.</summary>
    Estimated,

    /// <summary>The query failed, the sensor is absent, or the value is unknown.</summary>
    Unavailable,

    /// <summary>The current Windows edition/hardware fundamentally cannot provide it.</summary>
    Unsupported
}
