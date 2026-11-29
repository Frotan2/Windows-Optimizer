namespace SystemGuardian.Core.Models;

/// <summary>
/// One append-only audit entry. The <see cref="PreviousHash"/> chains records
/// together so tampering is detectable on read.
/// </summary>
public sealed record AuditRecord
{
    public long Sequence { get; init; }
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;
    public string Actor { get; init; } = "system";
    public string Kind { get; init; } = string.Empty;
    public string? ApprovalId { get; init; }
    public string DataJson { get; init; } = "{}";

    /// <summary>Hash of the prior record (empty for the first record).</summary>
    public string PreviousHash { get; init; } = string.Empty;

    /// <summary>Hash of this record's canonical form.</summary>
    public string Hash { get; init; } = string.Empty;

    public static AuditRecord Create(long sequence, DateTimeOffset timestamp, string kind, object data, string actor, string? approvalId, string previousHash, string hash) =>
        new()
        {
            Sequence = sequence,
            Timestamp = timestamp,
            Kind = kind,
            DataJson = System.Text.Json.JsonSerializer.Serialize(data),
            Actor = actor,
            ApprovalId = approvalId,
            PreviousHash = previousHash,
            Hash = hash
        };
}
