using SystemGuardian.Core.Recovery;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace SystemGuardian.Core.Tests;

/// <summary>
/// Crash-consistency for the transaction journal: torn lines, corrupt lines,
/// crash between rotation and first append, and concurrent appends.
/// </summary>
public class TransactionJournalCrashTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sg-journal-crash-" + Guid.NewGuid().ToString("N"));

    private TransactionJournal Journal(int maxEvents = TransactionJournal.MaxEvents) =>
        new(Path.Combine(_dir, "transactions.jsonl"), NullLogger<TransactionJournal>.Instance, maxEvents);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    [Fact]
    public async Task Torn_tail_line_is_skipped_and_the_journal_stays_usable()
    {
        var journal = Journal();
        await journal.AppendAsync("tx-1", "Op", "Registered");
        await journal.AppendAsync("tx-1", "Op", "Applied");
        await journal.AppendAsync("tx-1", "Op", "Verified");

        // Simulate a crash mid-append: a partial JSON line at the tail.
        var path = Path.Combine(_dir, "transactions.jsonl");
        await File.AppendAllLinesAsync(path, new[] { "{\"Sequence\":3,\"TxId\":\"tx-1\"" });

        var reloaded = Journal();
        var events = await reloaded.GetEventsAsync();
        Assert.Equal(3, events.Count); // torn line skipped, valid history intact
        Assert.Null(await reloaded.VerifyChainAsync());

        // Appending continues after the torn tail and the chain still verifies.
        await reloaded.AppendAsync("tx-1", "Op", "UndoRequested");
        var after = await Journal().GetEventsAsync();
        Assert.Equal(4, after.Count);
        Assert.Null(await Journal().VerifyChainAsync());
    }

    [Fact]
    public async Task Corrupt_middle_line_surfaces_as_a_chain_break()
    {
        var journal = Journal();
        await journal.AppendAsync("tx-1", "Op", "Registered");
        await journal.AppendAsync("tx-1", "Op", "Applied");
        await journal.AppendAsync("tx-1", "Op", "Verified");

        var path = Path.Combine(_dir, "transactions.jsonl");
        var lines = File.ReadAllLines(path);
        lines[1] = "not-json-at-all";
        File.WriteAllLines(path, lines);

        var reloaded = Journal();
        var events = await reloaded.GetEventsAsync();
        Assert.Equal(2, events.Count); // corrupt line skipped on load
        // The gap is detectable: the surviving successor's PreviousHash no longer matches.
        var broken = await reloaded.VerifyChainAsync();
        Assert.NotNull(broken);
        Assert.Equal(2, broken!.Sequence);
    }

    [Fact]
    public async Task Crash_between_rotation_and_first_append_continues_the_sequence()
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "transactions.jsonl");

        // First generation, then rotate (move) as the engine would — then crash
        // before the first append of the new file: only .prev exists.
        var first = Journal(maxEvents: 2);
        await first.AppendAsync("tx-1", "Op", "Registered");
        await first.AppendAsync("tx-1", "Op", "Applied");
        File.Move(path, path + ".prev");

        var afterCrash = Journal(maxEvents: 2);
        var resumed = await afterCrash.AppendAsync("tx-1", "Op", "Verified");
        Assert.Equal(2, resumed.Sequence); // continues from the archived generation
        Assert.Equal(SystemGuardian.Core.Auditing.HashChain.GenesisHash, resumed.PreviousHash); // chain restarts (documented rotation behavior)

        // Only the post-crash event lives in the active file; numbering continued
        // from the archived generation instead of restarting at 0.
        var events = await Journal().GetEventsAsync();
        var only = Assert.Single(events);
        Assert.Equal(2, only.Sequence);
        Assert.Null(await Journal().VerifyChainAsync());
    }

    [Fact]
    public async Task Concurrent_appends_are_serialized_and_the_chain_verifies()
    {
        var journal = Journal();
        var workers = Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
        {
            for (var i = 0; i < 25; i++)
                await journal.AppendAsync("tx-parallel", "Op", "Applied");
        })).ToArray();
        await Task.WhenAll(workers);

        var events = await journal.GetEventsAsync();
        Assert.Equal(200, events.Count);
        Assert.Equal(200, events.Select(e => e.Sequence).Distinct().Count()); // no duplicate sequence numbers
        Assert.Null(await journal.VerifyChainAsync());
        Assert.Null(await Journal().VerifyChainAsync()); // and after reload from disk
    }
}
