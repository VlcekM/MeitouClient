namespace Meitou.Simulation.Replication;

/// <summary>
/// Groups the requests of a capture by slot in first-request order. The tick thread builds the index and
/// does not change it until all fills return.
/// </summary>
internal sealed class SeatFillIndex
{
    /// <summary>
    /// An encoder compares seat and detail units with the prior send's copies only within the trusted gap. Keep those copies as long
    /// as the current capture's public characters survive in the world ring, even if the worker runs behind.
    /// </summary>
    readonly SeatSnapshotBuffer?[] _buffers = new SeatSnapshotBuffer?[World.SnapshotSets + ReplicationSend.TrustedPublishGap];

    /// <summary>
    /// One-based job number per slot. Zero means no seat has asked about the slot in this batch.
    /// </summary>
    int[] _jobs = [];

    /// <summary>
    /// The touched slots in job order. Resetting just these entries keeps small captures independent of world size.
    /// </summary>
    readonly List<int> _slots = [];

    /// <summary>
    /// The seats and their destination indices by job, reused across batches.
    /// </summary>
    readonly List<List<(int Seat, int Place)>> _requests = [];

    /// <summary>
    /// Number of jobs in this batch.
    /// </summary>
    internal int Count => _slots.Count;

    /// <summary>
    /// All viewers of one character, in request order.
    /// </summary>
    internal List<(int Seat, int Place)> this[int job] => _requests[job];

    /// <summary>
    /// The current publish's destinations, selected before the parallel fills start.
    /// </summary>
    internal SeatSnapshotBuffer Destinations(long publish)
    {
        var buffer = _buffers[publish % _buffers.Length] ??= new SeatSnapshotBuffer();
        buffer.Begin(publish);
        return buffer;
    }

    /// <summary>
    /// Starts a new batch for the published slot table.
    /// </summary>
    internal void Begin(int capacity)
    {
        if (_jobs.Length < capacity) _jobs = new int[capacity];
        else
        {
            foreach (int slot in _slots) _jobs[slot] = 0;
        }

        _slots.Clear();
    }

    /// <summary>
    /// Gives each slot a single job even when several seats ask for it.
    /// </summary>
    internal void Add(int slot, int seat, int place)
    {
        int job = _jobs[slot];
        if (job == 0)
        {
            _slots.Add(slot);
            job = _jobs[slot] = _slots.Count;
            if (job > _requests.Count) _requests.Add([]);
            else _requests[job - 1].Clear();
        }

        _requests[job - 1].Add((seat, place));
    }
}
