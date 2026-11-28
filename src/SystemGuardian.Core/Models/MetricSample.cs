namespace SystemGuardian.Core.Models;

/// <summary>
/// A single, self-describing measurement. Every value produced by the system is
/// wrapped in this type so confidence and provenance travel with the number.
/// </summary>
public sealed record MetricSample(
    MetricKind Kind,
    double? Value,
    string? Unit,
    MetricConfidence Confidence,
    DateTimeOffset Timestamp,
    string Source,
    string? Instance = null)
{
    /// <summary>A value we could not obtain.</summary>
    public static MetricSample Unavailable(MetricKind kind, string source, DateTimeOffset? at = null, string? instance = null) =>
        new(kind, null, null, MetricConfidence.Unavailable, at ?? DateTimeOffset.UtcNow, source, instance);

    /// <summary>A value this platform/hardware cannot provide.</summary>
    public static MetricSample Unsupported(MetricKind kind, string source, DateTimeOffset? at = null, string? instance = null) =>
        new(kind, null, null, MetricConfidence.Unsupported, at ?? DateTimeOffset.UtcNow, source, instance);

    /// <summary>True when a usable numeric value exists.</summary>
    public bool HasValue => Value.HasValue && Confidence is MetricConfidence.Measured or MetricConfidence.Estimated;
}
