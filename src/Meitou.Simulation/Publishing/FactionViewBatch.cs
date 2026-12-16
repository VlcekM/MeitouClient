namespace Meitou.Simulation.Publishing;

/// <summary>
/// The batch of faction views a send's capture makes (<see cref="Replication.ReplicationParts.PrepareFactions"/>, docs/replication.md "Snapshot
/// members"). While a batch is open the world does not change, so what the views of several factions are made from alike (the standing crafting
/// stations, the market's settlements) is made once for the batch and each faction's view picked out of it. Outside a batch every call makes its
/// own, as a single faction's publish does. Opened and closed on the thread that ticks the world.
/// </summary>
internal sealed class FactionViewBatch
{
    /// <summary>
    /// How many batches were opened.
    /// </summary>
    long _opened;

    /// <summary>
    /// The number of the open batch (0: none is open).
    /// </summary>
    public long Current { get; private set; }

    /// <summary>
    /// Opens a batch, with a number no batch had before.
    /// </summary>
    public void Open() => Current = ++_opened;

    /// <summary>
    /// Closes the open batch: what was made for it is made again at the next call.
    /// </summary>
    public void Close() => Current = 0;

    /// <summary>
    /// Whether what was made in batch <paramref name="made"/> is still good: that batch is the open one.
    /// </summary>
    public bool Holds(long made) => Current != 0 && Current == made;
}
