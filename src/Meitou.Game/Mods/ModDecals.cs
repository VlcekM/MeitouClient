using System.Numerics;
using Meitou.Data.World;

namespace Meitou.Modding;

/// <summary>
/// A display-only terrain decal queued by a code mod (<see cref="ModContext.AddTerrainDecal"/>).
/// </summary>
internal readonly record struct ModTerrainDecalRequest(TerrainDecalType Type, Vector3 Position, Vector2 Direction, float Size, uint Colour,
    float LifeSeconds);

/// <summary>
/// Bounded per-frame queue of display-only terrain decals requested by code mods (<see cref="ModContext.AddTerrainDecal"/>), drained on the host
/// thread into <see cref="TerrainDecalStore"/>. Strictly display-side: zero simulation or <c>World.StateHash</c> impact.
/// </summary>
internal sealed class ModDecals
{
    public const int MaxPerFrame = 64;
    public const float MinSize = 0.05f, MaxSize = 200f;
    public const float MinLifeSeconds = 0.5f, MaxLifeSeconds = 600f;

    readonly object _lock = new();
    readonly List<ModTerrainDecalRequest> _queued = [];
    readonly Random _random = new(0x5A17_0EC4);

    public int Count
    {
        get { lock (_lock) return _queued.Count; }
    }

    /// <summary>
    /// Validates and queues a display-side terrain decal. Returns false if parameters are invalid or the per-frame cap is reached.
    /// </summary>
    public bool Add(TerrainDecalType type, Vector3 position, Vector2 direction, float size, uint colour, float lifeSeconds)
    {
        if (!IsFinite(position) || !IsFinite(direction)) return false;
        if (!float.IsFinite(size) || size < MinSize || size > MaxSize) return false;
        if (!float.IsFinite(lifeSeconds) || lifeSeconds < MinLifeSeconds || lifeSeconds > MaxLifeSeconds) return false;

        Vector2 dir = direction.LengthSquared() > 1e-8f ? Vector2.Normalize(direction) : Vector2.UnitY;
        lock (_lock)
        {
            if (_queued.Count >= MaxPerFrame) return false;
            _queued.Add(new ModTerrainDecalRequest(type, position, dir, size, colour, lifeSeconds));
            return true;
        }
    }

    /// <summary>
    /// Drains all queued decals into <paramref name="store"/> on the host thread.
    /// </summary>
    public int Drain(TerrainDecalStore store)
    {
        ModTerrainDecalRequest[] batch;
        lock (_lock)
        {
            if (_queued.Count == 0) return 0;
            batch = [.. _queued];
            _queued.Clear();
        }
        for (int i = 0; i < batch.Length; i++)
        {
            ref readonly var d = ref batch[i];
            store.Add(d.Type, d.Position, d.Direction, d.Size, d.Colour, d.LifeSeconds, _random);
        }
        return batch.Length;
    }

    /// <summary>
    /// Drops any pending decals (e.g. on world epoch change).
    /// </summary>
    public void Clear()
    {
        lock (_lock) _queued.Clear();
    }

    static bool IsFinite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
    static bool IsFinite(Vector2 v) => float.IsFinite(v.X) && float.IsFinite(v.Y);
}
