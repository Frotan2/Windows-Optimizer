using SystemGuardian.Core.Recovery;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace SystemGuardian.Core.Tests;

public class TransactionJournalTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sg-journal-" + Guid.NewGuid().ToString("N"));

    private TransactionJournal Journal(int maxEvents = TransactionJournal.MaxEvents) =>
        new(Path.Combine(_dir, "transactions.jsonl"), NullLogger<TransactionJournal>.Instance, maxEvents);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    [Fact]
    public async Task Appended_events_are_retrievable_and_chain_verifies()
    {
        var journal = Journal();
        await journal.AppendAsync("tx-1", "SetPowerPlan", "Registered");
        await journal.AppendAsync("tx-1", "SetPowerPlan", "Applied", "detail here");
        await journal.AppendAsync("tx-2", "DisableStartupItem", "Refused", "denied");

        var tx1 = await journal.GetEventsAsync("tx-1");
        Assert.Equal(2, tx1.Count);
        Assert.Equal(new[] { "Registered", "Applied" }, tx1.Select(e => e.Event).ToArray());
        Assert.Equal("detail here", tx1[1].Detail);

        var all = await journal.GetEventsAsync();
        Assert.Equal(3, all.Count);
        Assert.Null(await journal.VerifyChainAsync());
    }

    [Fact]
    public async Task Events_survive_restart_and_keep_their_hashes()
    {
        await Journal().AppendAsync("tx-1", "Op", "Registered");
        await Journal().AppendAsync("tx-1", "Op", "Applied"); // fresh instance = reload from disk

        var reloaded = Journal();
        var events = await reloaded.GetEventsAsync();
        Assert.Equal(2, events.Count);
        Assert.Equal(0, events[0].Sequence);
        Assert.Equal(1, events[1].Sequence);
        Assert.Equal(events[0].Hash, events[1].PreviousHash);
        Assert.Null(await reloaded.VerifyChainAsync());
    }

    [Fact]
    public async Task Tampered_line_is_detected()
    {
        var journal = Journal();
        await journal.AppendAsync("tx-1", "Op", "Registered");
        await journal.AppendAsync("tx-1", "Op", "Applied", "honest detail");

        var path = Path.Combine(_dir, "transactions.jsonl");
        var lines = File.ReadAllLines(path);
        lines[1] = lines[1].Replace("honest detail", "forged detail");
        File.WriteAllLines(path, lines);

        var broken = await Journal().VerifyChainAsync();
        Assert.NotNull(broken);
        Assert.Equal(1, broken!.Sequence);
    }

    [Fact]
    public async Task Dropped_line_is_detected()
    {
        var journal = Journal();
        await journal.AppendAsync("tx-1", "Op", "Registered");
        await journal.AppendAsync("tx-1", "Op", "Applied");
        await journal.AppendAsync("tx-1", "Op", "Verified");

        var path = Path.Combine(_dir, "transactions.jsonl");
        var lines = File.ReadAllLines(path);
        File.WriteAllLines(path, lines.Take(2).ToArray()); // drop the last line

        var broken = await Journal().VerifyChainAsync();
        // Truncation of the tail cannot be detected from the file alone (the
        // remaining chain is intact) — but a dropped MIDDLE line must be caught.
        Assert.Null(broken);

        // Now drop the middle line instead.
        File.WriteAllLines(path, new[] { lines[0], lines[2] });
        broken = await Journal().VerifyChainAsync();
        Assert.NotNull(broken);
        Assert.Equal(2, broken!.Sequence);
    }

    [Fact]
    public async Task Rotation_keeps_sequence_continuing_and_chain_restart_verifies()
    {
        var journal = Journal(maxEvents: 3);
        for (var i = 0; i < 3; i++) await journal.AppendAsync("tx-1", "Op", "Registered");
        await journal.AppendAsync("tx-1", "Op", "Applied"); // triggers rotation

        Assert.True(File.Exists(Path.Combine(_dir, "transactions.jsonl.prev")));
        var current = await journal.GetEventsAsync();
        var ev = Assert.Single(current);
        Assert.Equal(3, ev.Sequence); // sequence continues across rotation
        Assert.Equal(SystemGuardian.Core.Auditing.HashChain.GenesisHash, ev.PreviousHash); // chain restarts
        Assert.Null(await journal.VerifyChainAsync());
    }
}
