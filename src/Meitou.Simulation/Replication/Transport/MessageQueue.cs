using System.Threading.Channels;

namespace Meitou.Simulation.Replication.Transport;

/// <summary>
/// A first-in-first-out queue of messages bounded by the bytes it holds (a slow reader gets a refusal, not an unbounded buffer), with any number
/// of writers and readers (a closing connection discards it while its reader may still be taking). It tracks how long it has held messages
/// without the reader taking one (<see cref="StalledFor"/>).
/// </summary>
public sealed class MessageQueue(int maxBytes)
{
    #region Queue

    /// <summary>
    /// A count limit as well as a byte budget so empty and tiny messages cannot grow the queue indefinitely.
    /// </summary>
    const int MaxMessages = 8192;

    /// <summary>
    /// The messages in order. Writers use TryWrite so a full channel refuses the next message.
    /// </summary>
    readonly Channel<PooledMessage> _channel = Channel.CreateBounded<PooledMessage>(MaxMessages);

    /// <summary>
    /// The bytes of the messages in the queue, and how long they have waited.
    /// </summary>
    readonly ByteBudget _budget = new(maxBytes);

    /// <summary>
    /// The bytes held now.
    /// </summary>
    public int Bytes => _budget.Bytes;

    /// <summary>
    /// How long the queue has been non-empty without the reader taking a message; zero while it is empty.
    /// </summary>
    public TimeSpan StalledFor => _budget.StalledFor;

    /// <summary>
    /// Appends a copy of <paramref name="message"/>; false (nothing queued) when the queue is full or completed. An empty queue takes any size, so a
    /// message larger than the bound can still pass.
    /// </summary>
    public bool TryWrite(ReadOnlySpan<byte> message)
    {
        if (!_budget.Fits(message.Length)) return false;

        var copy = PooledMessage.Copy(message);
        if (TryAdopt(copy)) return true;

        copy.Dispose();
        return false;
    }

    /// <summary>
    /// Appends <paramref name="message"/> itself; false when the queue is full or completed, and then the caller still owns (and disposes) it.
    /// </summary>
    public bool TryAdopt(PooledMessage message)
    {
        if (!_budget.TryAdd(message.Length)) return false;
        var queued = message with { QueuedAt = System.Diagnostics.Stopwatch.GetTimestamp() };
        if (_channel.Writer.TryWrite(queued)) return true;

        _budget.Release(message.Length);
        return false;
    }

    /// <summary>
    /// Notes that the reader got something done (a socket write finished), so the queue is not stalled.
    /// </summary>
    public void MarkProgress() => _budget.MarkProgress();

    /// <summary>
    /// Takes the oldest message; false when there is none. The caller disposes it.
    /// </summary>
    public bool TryRead(out PooledMessage message)
    {
        if (!_channel.Reader.TryRead(out message)) return false;

        _budget.Release(message.Length);
        return true;
    }

    /// <summary>
    /// Completes when a message is waiting (true) or the queue is completed and empty (false).
    /// </summary>
    public ValueTask<bool> WaitToReadAsync(CancellationToken cancel = default) => _channel.Reader.WaitToReadAsync(cancel);

    /// <summary>
    /// Refuses further messages; those queued can still be read.
    /// </summary>
    public void Complete() => _channel.Writer.TryComplete();

    /// <summary>
    /// Completes the queue and gives the buffers of the messages left back.
    /// </summary>
    public void Discard()
    {
        Complete();
        while (TryRead(out var message)) message.Dispose();
    }

    #endregion
}
