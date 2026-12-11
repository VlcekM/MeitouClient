using System.Diagnostics;

namespace Meitou.Simulation.Replication.Transport;

/// <summary>
/// The bytes a link holds for its peer against a bound, and how long they have waited without any being taken: what <see cref="IConnection.QueuedBytes"/>
/// and <see cref="IConnection.StalledFor"/> report. An empty budget takes any single amount, so one message larger than the bound can pass.
/// </summary>
public sealed class ByteBudget(int maxBytes)
{
    #region Budget

    /// <summary>
    /// The bytes held.
    /// </summary>
    long _bytes;

    /// <summary>
    /// The stopwatch timestamp at which the budget last became non-empty or something was last taken.
    /// </summary>
    long _progress = Stopwatch.GetTimestamp();

    /// <summary>
    /// The bytes held now.
    /// </summary>
    public int Bytes => (int)Volatile.Read(ref _bytes);

    /// <summary>
    /// How long bytes have been held without any being taken; zero while none are held.
    /// </summary>
    public TimeSpan StalledFor => Bytes == 0 ? TimeSpan.Zero : Stopwatch.GetElapsedTime(Volatile.Read(ref _progress));

    /// <summary>
    /// Holds <paramref name="length"/> more bytes; false (nothing held) when that goes over the bound.
    /// </summary>
    public bool TryAdd(int length)
    {
        if (!Fits(length)) return false;

        if (Bytes == 0) MarkProgress();

        Interlocked.Add(ref _bytes, length);
        return true;
    }

    /// <summary>
    /// The peer took <paramref name="length"/> bytes: they are no longer held, and the budget is not stalled.
    /// </summary>
    public void Release(int length)
    {
        Interlocked.Add(ref _bytes, -length);
        MarkProgress();
    }

    /// <summary>
    /// Notes that the peer got something done (a socket write finished), so the held bytes are not stalled.
    /// </summary>
    public void MarkProgress() => Volatile.Write(ref _progress, Stopwatch.GetTimestamp());

    /// <summary>
    /// Whether <paramref name="length"/> more bytes are within the bound (an empty budget takes any).
    /// </summary>
    public bool Fits(int length)
    {
        int held = Bytes;
        return held == 0 || (long)held + length <= maxBytes;
    }

    #endregion
}
