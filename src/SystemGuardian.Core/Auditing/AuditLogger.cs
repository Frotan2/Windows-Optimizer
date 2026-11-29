using SystemGuardian.Core.Models;
using Microsoft.Extensions.Logging;

namespace SystemGuardian.Core.Auditing;

/// <summary>
/// Append-only, tamper-evident audit logger. Every audit-worthy event (scan,
/// recommendation, approval, operation, rollback, emergency stop) is recorded
/// through a SHA-256 hash chain so tampering is detectable on read.
/// </summary>
public sealed class AuditLogger : IAsyncDisposable
{
    private readonly string _path;
    private readonly ILogger<AuditLogger> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly List<AuditRecord> _records = new();
    private long _nextSequence;
    private bool _loaded;

    public AuditLogger(string filePath, ILogger<AuditLogger> logger)
    {
        _path = filePath ?? throw new ArgumentNullException(nameof(filePath));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
    }

    private async Task EnsureLoadedAsync()
    {
        if (_loaded) return;
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_loaded) return;
            if (File.Exists(_path))
            {
                foreach (var line in await File.ReadAllLinesAsync(_path).ConfigureAwait(false))
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    var rec = System.Text.Json.JsonSerializer.Deserialize<AuditRecord>(line);
                    if (rec is not null) { _records.Add(rec); _nextSequence = Math.Max(_nextSequence, rec.Sequence + 1); }
                }
            }
            _loaded = true;
        }
        finally { _gate.Release(); }
    }

    /// <summary>Record an arbitrary audit event with a structured payload.</summary>
    public async Task<AuditRecord> RecordAsync(string kind, object data, string? actor = null, string? approvalId = null)
    {
        await EnsureLoadedAsync().ConfigureAwait(false);
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var sequence = _nextSequence++;
            var now = DateTimeOffset.UtcNow;
            var prevHash = _records.Count == 0 ? HashChain.GenesisHash : _records[^1].Hash;
            var dataJson = System.Text.Json.JsonSerializer.Serialize(data);
            var hash = HashChain.ComputeHash(sequence, now, actor ?? "system", kind, approvalId, dataJson, prevHash);
            var record = AuditRecord.Create(sequence, now, kind, data, actor ?? "system", approvalId, prevHash, hash);
            _records.Add(record);
            await File.AppendAllLinesAsync(_path, new[] { System.Text.Json.JsonSerializer.Serialize(record) }).ConfigureAwait(false);
            _logger.LogInformation("Audit[{Seq}] {Kind} actor={Actor}", sequence, kind, actor);
            return record;
        }
        finally { _gate.Release(); }
    }

    /// <summary>Verify the integrity of the entire chain. Returns the first broken record or null.</summary>
    public async Task<AuditRecord?> VerifyChainAsync()
    {
        await EnsureLoadedAsync().ConfigureAwait(false);
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            string prev = HashChain.GenesisHash;
            foreach (var rec in _records)
            {
                if (rec.PreviousHash != prev)
                    return rec;
                var computed = HashChain.ComputeHash(rec.Sequence, rec.Timestamp, rec.Actor, rec.Kind, rec.ApprovalId, rec.DataJson, rec.PreviousHash);
                if (computed != rec.Hash)
                    return rec;
                prev = rec.Hash;
            }
            return null;
        }
        finally { _gate.Release(); }
    }

    public async Task<IReadOnlyList<AuditRecord>> GetRecordsAsync(int limit = 1000)
    {
        await EnsureLoadedAsync().ConfigureAwait(false);
        await _gate.WaitAsync().ConfigureAwait(false);
        try { return _records.TakeLast(limit).ToArray(); }
        finally { _gate.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        if (File.Exists(_path)) { /* flushed line-by-line; nothing to do */ }
        _gate.Dispose();
        await Task.CompletedTask;
    }
}
