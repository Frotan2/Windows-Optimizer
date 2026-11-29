using SystemGuardian.Core.Auditing;
using SystemGuardian.Core.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace SystemGuardian.Core.Tests;

public class HashChainAndAuditTests
{
    [Fact]
    public void Hash_is_deterministic()
    {
        var a = HashChain.ComputeHash(1, DateTimeOffset.UnixEpoch, "system", "scan", null, "{}", HashChain.GenesisHash);
        var b = HashChain.ComputeHash(1, DateTimeOffset.UnixEpoch, "system", "scan", null, "{}", HashChain.GenesisHash);
        Assert.Equal(a, b);
        Assert.NotEqual(a, HashChain.GenesisHash);
    }

    [Fact]
    public async Task Chain_verifies_when_untampered()
    {
        var path = Path.GetTempFileName();
        try
        {
            var logger = NullLogger<AuditLogger>.Instance;
            var log = new AuditLogger(path, logger);
            await log.RecordAsync("scan", new { ram = 50 });
            await log.RecordAsync("recommend", new { id = "x" }, actor: "user", approvalId: "a1");
            await log.RecordAsync("cleanup", new { deleted = 3 });

            var broken = await log.VerifyChainAsync();
            Assert.Null(broken);
            var records = await log.GetRecordsAsync();
            Assert.Equal(3, records.Count);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Tampered_record_is_detected()
    {
        var path = Path.GetTempFileName();
        try
        {
            var log = new AuditLogger(path, NullLogger<AuditLogger>.Instance);
            await log.RecordAsync("scan", new { ram = 50 });
            await log.RecordAsync("recommend", new { id = "x" });
            await log.DisposeAsync();

            // Corrupt the second line's data without re-hashing.
            var lines = File.ReadAllLines(path);
            var obj = System.Text.Json.JsonSerializer.Deserialize<AuditRecord>(lines[1])!;
            var tampered = obj with { DataJson = "{\"id\":\"HACKED\"}" };
            lines[1] = System.Text.Json.JsonSerializer.Serialize(tampered);
            File.WriteAllLines(path, lines);

            var reloaded = new AuditLogger(path, NullLogger<AuditLogger>.Instance);
            var broken = await reloaded.VerifyChainAsync();
            Assert.NotNull(broken);
            Assert.Equal(1, broken!.Sequence);
        }
        finally { File.Delete(path); }
    }
}
