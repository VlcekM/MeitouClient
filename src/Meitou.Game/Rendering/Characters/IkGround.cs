using System.Numerics;
using Meitou.Data.World;
using Meitou.Game.Rendering.Objects;
using Meitou.Game.Rendering.Terrain;

namespace Meitou.Game.Rendering.Characters;

/// <summary>
/// Per-frame thread-safe ground sampler for procedural character IK (<see cref="CharacterIk"/>): captures an immutable terrain height snapshot and
/// all ready building floors, stairs and map-feature surfaces near the camera once per frame on the render thread so parallel pose workers can query
/// surfaces lock-free.
/// </summary>
internal sealed class IkGround
{
    /// <summary>
    /// Foot-scale finite-difference step (world units, ~15 cm) for terrain normals: filters sharp heightmap creases spatially with zero temporal lag.
    /// </summary>
    const float NormalStep = 1.5f;

    /// <summary>
    /// Ready building and feature floor surfaces overlapping the IK radius around the camera, refreshed on the render thread each frame.
    /// </summary>
    readonly List<(Vector2 Position, float ReachSq, FloorSurfaces Surfaces)> _surfaces = [];

    /// <summary>
    /// Optional extra surface (such as the title screen's staged plateau mesh), checked unconditionally alongside nearby world floors.
    /// </summary>
    FloorSurfaces? _extra;

    /// <summary>
    /// Immutable terrain height snapshot captured at the start of the frame.
    /// </summary>
    HeightSnapshot _terrain;

    /// <summary>
    /// Whether <see cref="_terrain"/> holds a captured terrain snapshot for this frame.
    /// </summary>
    bool _hasTerrain;

    /// <summary>
    /// Whether <see cref="Capture"/> has populated a terrain snapshot or extra surface for this frame.
    /// </summary>
    public bool Ready => _hasTerrain || _extra is not null;

    /// <summary>
    /// Captures the current terrain snapshot and nearby building/feature surfaces on the render thread before parallel character posing begins.
    /// </summary>
    public void Capture(TerrainRenderer? terrain, WorldObjects? objects, Vector3 centre, float radius, FloorSurfaces? extra = null)
    {
        _surfaces.Clear();
        _extra = extra;
        if (terrain is null)
        {
            _hasTerrain = false;
            return;
        }

        _terrain = terrain.Snapshot();
        _hasTerrain = true;

        if (objects is null) return;

        objects.Floors.CollectNear(centre, radius, _surfaces);
        objects.FeatureFloors.CollectNear(centre, radius, _surfaces);
    }

    /// <summary>
    /// Samples the walkable ground surface (terrain, building floor, stairs or map feature) at (<paramref name="x"/>, <paramref name="z"/>) within
    /// [<paramref name="refY"/> - <paramref name="maxDown"/>, <paramref name="refY"/> + <paramref name="maxUp"/>]. Returns false when no surface lies
    /// in that vertical window. Safe to call from parallel pose threads.
    /// </summary>
    public bool Sample(float x, float z, float refY, float maxUp, float maxDown, out float height, out Vector3 normal)
    {
        if (!Ready)
        {
            height = refY;
            normal = Vector3.UnitY;
            return false;
        }

        float top = refY + maxUp;
        float bottom = refY - maxDown;
        float terrainY = _hasTerrain ? _terrain.HeightAt(x, z) : float.NegativeInfinity;
        bool terrainInWindow = _hasTerrain && terrainY >= bottom && terrainY <= top;

        bool hasFloor = TrySampleFloors(x, z, top, bottom, out float floorY, out var floorNormal);
        if (hasFloor && (!terrainInWindow || floorY >= terrainY - 0.15f))
        {
            height = floorY;
            normal = floorNormal;
            return true;
        }

        if (terrainInWindow)
        {
            height = terrainY;
            normal = TerrainNormal(x, z);
            return true;
        }

        height = refY;
        normal = Vector3.UnitY;
        return false;
    }

    /// <summary>
    /// Finds the highest walkable building or feature surface at (<paramref name="x"/>, <paramref name="z"/>) in [<paramref name="bottom"/>,
    /// <paramref name="top"/>].
    /// </summary>
    bool TrySampleFloors(float x, float z, float top, float bottom, out float height, out Vector3 normal)
    {
        float bestY = float.NegativeInfinity;
        var bestNormal = Vector3.UnitY;
        var q = new Vector2(x, z);

        if (_extra?.SurfaceBelow(x, z, top) is { } extraHit && extraHit.Height >= bottom && extraHit.Height > bestY)
        {
            bestY = extraHit.Height;
            bestNormal = extraHit.Normal;
        }

        for (int i = 0; i < _surfaces.Count; i++)
        {
            var (pos, reachSq, surfaces) = _surfaces[i];
            if (Vector2.DistanceSquared(pos, q) > reachSq) continue;

            if (surfaces.SurfaceBelow(x, z, top) is { } hit && hit.Height >= bottom && hit.Height > bestY)
            {
                bestY = hit.Height;
                bestNormal = hit.Normal;
            }
        }

        if (float.IsNegativeInfinity(bestY))
        {
            height = 0;
            normal = Vector3.UnitY;
            return false;
        }

        height = bestY;
        normal = bestNormal;
        return true;
    }

    /// <summary>
    /// Smooth upward unit normal of the terrain at (<paramref name="x"/>, <paramref name="z"/>) via foot-scale central finite differences.
    /// </summary>
    Vector3 TerrainNormal(float x, float z)
    {
        float hL = _terrain.HeightAt(x - NormalStep, z);
        float hR = _terrain.HeightAt(x + NormalStep, z);
        float hD = _terrain.HeightAt(x, z - NormalStep);
        float hU = _terrain.HeightAt(x, z + NormalStep);
        var n = new Vector3(hL - hR, 2 * NormalStep, hD - hU);
        float lenSq = n.LengthSquared();
        return lenSq > 1e-8f ? n / MathF.Sqrt(lenSq) : Vector3.UnitY;
    }
}
