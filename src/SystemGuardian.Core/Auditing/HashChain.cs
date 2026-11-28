using System.Security.Cryptography;
using System.Text;

namespace SystemGuardian.Core.Auditing;

/// <summary>
/// Helpers for building and verifying a SHA-256 hash chain over audit records.
/// Tampering with any record invalidates every subsequent record's hash.
/// </summary>
public static class HashChain
{
    /// <summary>Fixed genesis hash for the first record's <see cref="AuditRecord.PreviousHash"/>.</summary>
    public static string GenesisHash { get; } =
        Hex(Encoding.UTF8.GetBytes("SystemGuardian-Audit-Genesis-v1"));

    /// <summary>Canonical, stable string form of a record (used as hash input).</summary>
    public static string Canonical(long sequence, DateTimeOffset timestamp, string actor, string kind, string? approvalId, string dataJson, string previousHash) =>
        $"{sequence}|{timestamp:o}|{actor}|{kind}|{approvalId ?? ""}|{dataJson}|{previousHash}";

    /// <summary>Compute the record hash for the given fields.</summary>
    public static string ComputeHash(long sequence, DateTimeOffset timestamp, string actor, string kind, string? approvalId, string dataJson, string previousHash)
    {
        var canonical = Canonical(sequence, timestamp, actor, kind, approvalId, dataJson, previousHash);
        return Hex(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    private static string Hex(byte[] bytes) => Convert.ToHexString(bytes).ToLowerInvariant();
}
