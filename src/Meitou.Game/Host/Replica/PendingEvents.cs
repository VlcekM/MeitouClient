using Meitou.Simulation.Replication;

namespace Meitou.Game.Host.Replica;

/// <summary>
/// One ordered presentation stream, bounded by count for effects and by encoded bytes for events carrying text.
/// The owning session serializes access.
/// </summary>
sealed class PendingEvents
{
    /// <summary>
    /// The newest events retained while playback lags.
    /// </summary>
    const int MaxCount = 4096;

    /// <summary>
    /// Maximum total encoded payload in this stream.
    /// </summary>
    const int MaxBytes = 2 * 1024 * 1024;

    /// <summary>
    /// Events awaiting playback in arrival order.
    /// </summary>
    readonly Queue<WorldEvent> _queue = new();

    /// <summary>
    /// Encoded bytes still waiting.
    /// </summary>
    int _bytes;

    /// <summary>
    /// Makes room by retiring the oldest events. An oversized event cannot evict the queue.
    /// </summary>
    public void Enqueue(WorldEvent item)
    {
        if (item.WireBytes > MaxBytes) return;

        while (_queue.Count >= MaxCount || _bytes + item.WireBytes > MaxBytes) Take();

        _queue.Enqueue(item);
        _bytes += item.WireBytes;
    }

    /// <summary>
    /// Takes the first event if its tick has arrived.
    /// </summary>
    public WorldEvent? Release(long tick) => _queue.TryPeek(out var head) && head.Tick <= tick ? Take() : null;

    /// <summary>
    /// Discards the stream when the session resets.
    /// </summary>
    public void Clear()
    {
        _queue.Clear();
        _bytes = 0;
    }

    /// <summary>
    /// Removes the oldest event and releases its budget.
    /// </summary>
    WorldEvent Take()
    {
        var item = _queue.Dequeue();
        _bytes -= item.WireBytes;

        return item;
    }
}
