using System.Numerics;
using Meitou.Game.Rendering.Particles;
using static Meitou.Modding.FiniteVectors;

namespace Meitou.Modding;

/// <summary>
/// Bounded per-frame queue of display-only tracer streaks requested by code mods (<see cref="ModContext.AddTracer"/>), drained on the host thread
/// into <see cref="ParticleRenderer.Tracers"/>. Strictly display-side: zero simulation or <c>World.StateHash</c> impact.
/// </summary>
internal sealed class ModTracers
{
    /// <summary>
    /// The most tracers queued between two frames; further requests are refused.
    /// </summary>
    public const int MaxPerFrame = 256;

    /// <summary>
    /// The narrowest streak accepted (world units).
    /// </summary>
    public const float MinWidth = 0.005f;

    /// <summary>
    /// The widest streak accepted (world units).
    /// </summary>
    public const float MaxWidth = 20f;

    /// <summary>
    /// Guards <see cref="_queued"/>: mods may ask from any thread.
    /// </summary>
    readonly Lock _lock = new();

    /// <summary>
    /// The streaks asked for since the last drain.
    /// </summary>
    readonly List<ParticleRenderer.Tracer> _queued = [];

    /// <summary>
    /// How many streaks wait for the next drain.
    /// </summary>
    public int Count
    {
        get
        {
            lock (_lock) return _queued.Count;
        }
    }

    /// <summary>
    /// Validates and queues a display-side tracer streak for the current frame. Returns false if parameters are invalid or the cap is reached.
    /// </summary>
    public bool Add(Vector3 head, Vector3 tail, float width, Vector4 colour)
    {
        if (!Finite(head) || !Finite(tail) || !Finite(colour)) return false;
        if (!float.IsFinite(width) || width < MinWidth || width > MaxWidth) return false;

        lock (_lock)
        {
            if (_queued.Count >= MaxPerFrame) return false;

            _queued.Add(new ParticleRenderer.Tracer(head, tail, width, colour));
            return true;
        }
    }

    /// <summary>
    /// Drains all queued tracers into <paramref name="target"/> on the host thread.
    /// </summary>
    public int Drain(List<ParticleRenderer.Tracer> target)
    {
        lock (_lock)
        {
            int count = _queued.Count;
            if (count == 0) return 0;

            target.AddRange(_queued);
            _queued.Clear();
            return count;
        }
    }

    /// <summary>
    /// Drops any pending tracers (e.g. on world epoch change).
    /// </summary>
    public void Clear()
    {
        lock (_lock) _queued.Clear();
    }
}
