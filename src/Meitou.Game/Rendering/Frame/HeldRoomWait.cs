namespace Meitou.Game.Rendering.Frame;

/// <summary>
/// The wait of a mesh turned away because the video memory held already had no room for one of its buffers (<see cref="VramGuard.FitsHeld"/>): what is
/// evicted meanwhile may have made it, and its file is not decoded in vain each frame. The one way to keep such a wait, for the objects' meshes and
/// the plants'; never keep the buffer's size and a time of asking by hand. A mutable struct: keep it in a field.
/// </summary>
struct HeldRoomWait
{
    /// <summary>
    /// How long a mesh waits before its buffer is asked for again (ms, engine choice).
    /// </summary>
    const long AskEveryMs = 1000;

    /// <summary>
    /// The size of the buffer there was no room for; 0: none.
    /// </summary>
    ulong _bytes;

    /// <summary>
    /// When it is asked for again (<see cref="Environment.TickCount64"/>).
    /// </summary>
    long _askAt;

    /// <summary>
    /// Whether the mesh was turned away and waits.
    /// </summary>
    public readonly bool Waits => _bytes > 0;

    /// <summary>
    /// The mesh is turned away for a buffer of <paramref name="bytes"/>.
    /// </summary>
    public void TurnAway(ulong bytes) => (_bytes, _askAt) = (bytes, Environment.TickCount64 + AskEveryMs);

    /// <summary>
    /// Whether the memory held has room for the buffer now, which ends the wait; asked at most every <see cref="AskEveryMs"/>.
    /// </summary>
    public bool RoomNow(VramGuard guard)
    {
        long now = Environment.TickCount64;
        if (now < _askAt) return false;
        if (!guard.FitsHeld(_bytes))
        {
            _askAt = now + AskEveryMs;
            return false;
        }
        this = default;
        return true;
    }
}
