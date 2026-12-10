using System.Diagnostics;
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
    /// The messages, in order.
    /// </summary>
    readonly Channel<PooledMessage> _channel = Channel.CreateUnbounded<PooledMessage>(new() { SingleReader = false });

    /// <summary>
    /// The bytes of the messages in the queue.
    /// </summary>
    long _bytes;

    /// <summary>
    /// The stopwatch timestamp at which the queue last became non-empty or the reader last took a message.
    /// </summary>
    long _progress = Stopwatch.GetTimestamp();

    /// <summary>
    /// The bytes held now.
    /// </summary>
    public int Bytes => (int)Volatile.Read(ref _bytes);

    /// <summary>
    /// How long the queue has been non-empty without the reader taking a message; zero while it is empty.
    /// </summary>
    public TimeSpan StalledFor => Bytes == 0 ? TimeSpan.Zero : Stopwatch.GetElapsedTime(Volatile.Read(ref _progress));

    /// <summary>
    /// Appends a copy of <paramref name="message"/>; false (nothing queued) when the queue is full or completed. An empty queue takes any size, so a
    /// message larger than the bound can still pass.
    /// </summary>
    public bool TryWrite(ReadOnlySpan<byte> message)
    {
        if (!Fits(message.Length)) return false;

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
        if (!Fits(message.Length)) return false;

        if (Bytes == 0) Volatile.Write(ref _progress, Stopwatch.GetTimestamp());

        Interlocked.Add(ref _bytes, message.Length);
        if (_channel.Writer.TryWrite(message)) return true;

        Interlocked.Add(ref _bytes, -message.Length);
        return false;
    }

    /// <summary>
    /// Notes that the reader got something done (a socket write finished), so the queue is not stalled.
    /// </summary>
    public void MarkProgress() => Volatile.Write(ref _progress, Stopwatch.GetTimestamp());

    /// <summary>
    /// Whether a message of <paramref name="length"/> bytes is within the bound (an empty queue takes any).
    /// </summary>
    bool Fits(int length)
    {
        int held = Bytes;
        return held == 0 || (long)held + length <= maxBytes;
    }

    /// <summary>
    /// Takes the oldest message; false when there is none. The caller disposes it.
    /// </summary>
    public bool TryRead(out PooledMessage message)
    {
        if (!_channel.Reader.TryRead(out message)) return false;

        Interlocked.Add(ref _bytes, -message.Length);
        Volatile.Write(ref _progress, Stopwatch.GetTimestamp());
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
