using SystemGuardian.Core.Auditing;
using Microsoft.Extensions.Logging;

namespace SystemGuardian.Core.Recovery;

/// <summary>
/// One journaled transaction lifecycle event. Hash-chained like the audit log
/// (actor "recovery", approvalId slot carries the transaction id) so tampering
/// with any line is detectable on read.
/// </summary>
public sealed record TransactionEvent
{
    public long Sequence { get; init; }
    public DateTimeOffset Timestamp { get; init; }
    public string TxId { get; init; } = string.Empty;
    public string OperationKey { get; init; } = string.Empty;
    public string Event { get; init; } = string.Empty;
    public string? Detail { get; init; }
    public string DataJson { get; init; } = "{}";
    public string PreviousHash { get; init; } = string.Empty;
    public string Hash { get; init; } = string.Empty;
}

/// <summary>
/// Append-only JSONL journal of transaction lifecycle events
/// (Registered/Applied/Verified/ApplyFailed/UndoRequested/Reverted/IdempotentUndo/
/// Conflict/Refused), hash-chained via <see cref="HashChain"/>. The file rotates
/// to <c>.prev</c> at <see cref="MaxEvents"/> lines with a chain restart while
/// sequence numbers keep increasing.
/// </summary>
public sealed class TransactionJournal
{
    /// <summary>Events kept in the active file before rotating to .prev.</summary>
    public const int MaxEvents = 10_000;

    private readonly string _path;
    private readonly ILogger<TransactionJournal> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly List<TransactionEvent> _events = new();
    private readonly int _maxEvents;
    private long _nextSequence;
    private bool _loaded;

    public TransactionJournal(string filePath, ILogger<TransactionJournal> logger, int maxEvents = MaxEvents)
    {
        _path = filePath ?? throw new ArgumentNullException(nameof(filePath));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _maxEvents = maxEvents;
        var dir = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
    }

    private async Task EnsureLoadedAsync()
    {
        if (_loaded) return;
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_loaded) return;
            var skipped = 0;
            if (File.Exists(_path))
            {
                foreach (var line in await File.ReadAllLinesAsync(_path).ConfigureAwait(false))
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    TransactionEvent? ev;
                    try { ev = System.Text.Json.JsonSerializer.Deserialize<TransactionEvent>(line); }
                    catch (System.Text.Json.JsonException) { skipped++; continue; } // torn/corrupt line (e.g. crash mid-append)
                    if (ev is null) { skipped++; continue; }
                    _events.Add(ev);
                    _nextSequence = Math.Max(_nextSequence, ev.Sequence + 1);
                }
            }
            // Crash between rotation (move) and the first append of the new file leaves
            // only the archived generation: sequence numbering must continue from it.
            var prevPath = _path + ".prev";
            if (File.Exists(prevPath))
            {
                foreach (var line in await File.ReadAllLinesAsync(prevPath).ConfigureAwait(false))
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    try
                    {
                        var archived = System.Text.Json.JsonSerializer.Deserialize<TransactionEvent>(line);
                        if (archived is not null) _nextSequence = Math.Max(_nextSequence, archived.Sequence + 1);
                    }
                    catch (System.Text.Json.JsonException) { /* archived corruption does not block the active chain */ }
                }
            }
            if (skipped > 0)
                _logger.LogWarning(
                    "Transaction journal {Path}: skipped {Count} unreadable line(s). A corrupt middle line surfaces as a chain break on verify; a torn tail line is equivalent to truncation.",
                    _path, skipped);
            _loaded = true;
        }
        finally { _gate.Release(); }
    }

    /// <summary>Append one lifecycle event and return it (hash-chained).</summary>
    public async Task<TransactionEvent> AppendAsync(string txId, string operationKey, string eventName, string? detail = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(txId)) throw new ArgumentNullException(nameof(txId));
        await EnsureLoadedAsync().ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_events.Count >= _maxEvents)
            {
                // Rotate: keep one archived generation, restart the chain, keep counting.
                File.Move(_path, _path + ".prev", overwrite: true);
                _events.Clear();
                _logger.LogInformation("Transaction journal rotated to {Path}.", _path + ".prev");
            }

            var sequence = _nextSequence++;
            var now = DateTimeOffset.UtcNow;
            var prevHash = _events.Count == 0 ? HashChain.GenesisHash : _events[^1].Hash;
            var dataJson = System.Text.Json.JsonSerializer.Serialize(new { operationKey, detail });
            var hash = HashChain.ComputeHash(sequence, now, "recovery", eventName, txId, dataJson, prevHash);
            var ev = new TransactionEvent
            {
                Sequence = sequence,
                Timestamp = now,
                TxId = txId,
                OperationKey = operationKey,
                Event = eventName,
                Detail = detail,
                DataJson = dataJson,
                PreviousHash = prevHash,
                Hash = hash
            };
            _events.Add(ev);
            await File.AppendAllLinesAsync(_path, new[] { System.Text.Json.JsonSerializer.Serialize(ev) }, cancellationToken).ConfigureAwait(false);
            _logger.LogInformation("Tx[{Seq}] {Tx} {Key} {Event}", sequence, txId, operationKey, eventName);
            return ev;
        }
        finally { _gate.Release(); }
    }

    /// <summary>Events for one transaction (or the whole journal when <paramref name="txId"/> is null), in order.</summary>
    public async Task<IReadOnlyList<TransactionEvent>> GetEventsAsync(string? txId = null, CancellationToken cancellationToken = default)
    {
        await EnsureLoadedAsync().ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            IEnumerable<TransactionEvent> query = _events;
            if (!string.IsNullOrEmpty(txId)) query = query.Where(e => e.TxId == txId);
            return query.ToList();
        }
        finally { _gate.Release(); }
    }

    /// <summary>Verify the hash chain. Returns the first broken event, or null when intact.</summary>
    public async Task<TransactionEvent?> VerifyChainAsync(CancellationToken cancellationToken = default)
    {
        await EnsureLoadedAsync().ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string prev = HashChain.GenesisHash;
            foreach (var ev in _events)
            {
                if (ev.PreviousHash != prev) return ev;
                var expected = HashChain.ComputeHash(ev.Sequence, ev.Timestamp, "recovery", ev.Event, ev.TxId, ev.DataJson, ev.PreviousHash);
                if (!string.Equals(expected, ev.Hash, StringComparison.Ordinal)) return ev;
                prev = ev.Hash;
            }
            return null;
        }
        finally { _gate.Release(); }
    }
}
