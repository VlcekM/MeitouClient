using Meitou.Simulation;
using Meitou.Simulation.Production;
using Meitou.Simulation.Replication;

namespace Meitou.Tests.Replication;

/// <summary>
/// Grouped crafting actions retain their size and stale-queue guards when sent by a replica.
/// </summary>
public sealed class CraftingCommandTests
{
    /// <summary>
    /// Both grouped moves and single-copy cancellations keep their revision, and the receiving connection supplies the seat.
    /// </summary>
    [Fact]
    public void Grouped_crafting_commands_preserve_their_guards_on_the_wire()
    {
        var move = new MoveCraft("bench", 2, 0, ["axe", "axe", "sword", "sword", "sword"])
            { Count = 3, ExpectedRevision = 17, Tick = 42 };
        var moved = Assert.IsType<MoveCraft>(RoundTrip(move));
        Assert.Equal((3, 17L, 42L, 2), (moved.Count, moved.ExpectedRevision, moved.Tick, moved.Seat));
        Assert.Equal(move.Expected, moved.Expected);
        Assert.Equal((move.Site, move.From, move.To), (moved.Site, moved.From, moved.To));

        var cancel = new CancelCraft("bench", 4) { ExpectedRevision = 17, Tick = 42 };
        var cancelled = Assert.IsType<CancelCraft>(RoundTrip(cancel));
        Assert.Equal((cancel.Site, cancel.Index, 17L, 42L, 2),
            (cancelled.Site, cancelled.Index, cancelled.ExpectedRevision, cancelled.Tick, cancelled.Seat));
    }

    /// <summary>
    /// Sends a command through the same codec that the network's admission gate reads.
    /// </summary>
    static SimCommand RoundTrip(SimCommand command)
    {
        var wire = new CommandWire();
        using var writer = new WireWriter();
        wire.Encode(writer, command);
        byte[] bytes = writer.ToArray();
        var reader = new WireReader();
        reader.Reset(bytes, 0, bytes.Length);
        Assert.True(wire.TryDecode(reader, 2, out var decoded, out var error), error);
        return Assert.IsAssignableFrom<SimCommand>(decoded);
    }
}
