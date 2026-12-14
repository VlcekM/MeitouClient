using System.Numerics;

namespace Meitou.Game.Rendering.Gpu;

/// <summary>
/// A two-bucket sliding peak of GPU feedback words (<see cref="FeedbackReadback"/>): each read-back frame raises both buckets, and once a window has
/// passed with at least <see cref="SettleFrames"/> frames the newer bucket replaces the older, so a value is kept for one to two windows.
/// </summary>
sealed class FeedbackPeak(int slots, long windowMs)
{
    /// <summary>
    /// Progressively jittered frames needed for uniform 4×4 coverage of the screen; also the fewest frames a window holds before it rotates.
    /// </summary>
    public const int SettleFrames = 16;

    /// <summary>
    /// The peak per slot over the current window and the one before.
    /// </summary>
    readonly uint[] _peak = new uint[slots];

    /// <summary>
    /// The peak per slot since the current window started; replaces <see cref="_peak"/> when the window rotates.
    /// </summary>
    readonly uint[] _next = new uint[slots];

    /// <summary>
    /// Timestamp (<see cref="Environment.TickCount64"/>) when the current window started (0 before the first frame).
    /// </summary>
    long _windowStart;

    /// <summary>
    /// <see cref="Frames"/> when the current window started.
    /// </summary>
    long _windowFrame;

    /// <summary>
    /// Read-back frames merged in total.
    /// </summary>
    public long Frames { get; private set; }

    /// <summary>
    /// Whether <see cref="SettleFrames"/> frames have been merged, so the peak covers the whole screen.
    /// </summary>
    public bool Settled => Frames >= SettleFrames;

    /// <summary>
    /// The peak of slot <paramref name="slot"/> (0 when unseen or out of range).
    /// </summary>
    public uint this[int slot] => (uint)slot < (uint)_peak.Length ? _peak[slot] : 0u;

    /// <summary>
    /// Merges one read-back frame into both buckets with portable SIMD <see cref="Vector{T}"/> max and rotates the window when due; true on the
    /// frame that makes the peak <see cref="Settled"/>.
    /// </summary>
    public bool Merge(ReadOnlySpan<uint> frameNeed)
    {
        RaiseBuckets(frameNeed);
        Frames++;
        RotateWhenDue();
        return Frames == SettleFrames;
    }

    /// <summary>
    /// Raises both buckets to <paramref name="frameNeed"/>, a vector at a time, then the remainder one by one.
    /// </summary>
    void RaiseBuckets(ReadOnlySpan<uint> frameNeed)
    {
        int count = Math.Min(frameNeed.Length, _peak.Length);
        int i = 0;
        if (Vector.IsHardwareAccelerated && count >= Vector<uint>.Count)
        {
            int width = Vector<uint>.Count;
            for (; i <= count - width; i += width)
            {
                var incoming = new Vector<uint>(frameNeed.Slice(i, width));
                Vector.Max(new Vector<uint>(_peak, i), incoming).CopyTo(_peak, i);
                Vector.Max(new Vector<uint>(_next, i), incoming).CopyTo(_next, i);
            }
        }

        for (; i < count; i++)
        {
            _peak[i] = Math.Max(_peak[i], frameNeed[i]);
            _next[i] = Math.Max(_next[i], frameNeed[i]);
        }
    }

    /// <summary>
    /// Starts the first window, or replaces the older bucket with the newer once a window has passed with <see cref="SettleFrames"/> frames.
    /// </summary>
    void RotateWhenDue()
    {
        long now = Environment.TickCount64;
        if (_windowStart == 0) (_windowStart, _windowFrame) = (now, 0);
        if (now - _windowStart < windowMs || Frames - _windowFrame < SettleFrames) return;

        Array.Copy(_next, _peak, _peak.Length);
        Array.Clear(_next);
        (_windowStart, _windowFrame) = (now, Frames);
    }
}
