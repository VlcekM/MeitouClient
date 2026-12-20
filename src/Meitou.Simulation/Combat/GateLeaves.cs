using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation.Locks;

namespace Meitou.Simulation.Combat;

/// <summary>
/// Meitou option "Gates stop shots" (<see cref="CombatSystem.GatesStopShots"/>): where a shot's segment meets a gate's leaf that is not open. The
/// original's line of fire and bolt flight masks leave out door parts, so its shots pass a shut gate (docs/game/combat.md "Line of fire and the hit
/// shape", <b>Verified</b> with the harness); here a leaf whole and less than <see cref="DoorLeaf.NavOpen"/> open stands as a flat upright rectangle
/// at its closed place (<see cref="FixtureRegistry.DoorSpotOf"/>), as the navmesh counts it shut. Safe to call from the partitioned phases.
/// </summary>
static class GateLeaves
{
    /// <summary>
    /// Below this (absolute) the segment runs along a leaf's plane and crosses nothing.
    /// </summary>
    const float MinAlong = 1e-6f;

    /// <summary>
    /// The fraction of <paramref name="seg"/> from <paramref name="from"/> where it first crosses a shut gate's leaf before
    /// <paramref name="limit"/>, -1 when it crosses none.
    /// </summary>
    public static float Hit(FixtureRegistry fixtures, Vector3 from, Vector3 seg, float limit)
    {
        float best = -1;
        var gates = fixtures.GateDoors;
        for (int i = 0; i < gates.Count; i++)
        {
            var door = gates[i];
            if (door.DoorBroken || door.OpenAmount >= DoorLeaf.NavOpen || fixtures.DoorSpotOf(door) is not { HalfHeight: > 0 } leaf) continue;

            float t = Crossing(leaf, from, seg);
            if (t >= 0 && t <= limit && (best < 0 || t < best)) best = t;
        }

        return best;
    }

    /// <summary>
    /// The fraction of the segment where it crosses the leaf's rectangle (its centre's plane across <see cref="DoorSpot.Normal"/>, half its width
    /// along the wall and half its height), -1 when it misses or stays beyond the segment's ends.
    /// </summary>
    static float Crossing(DoorSpot leaf, Vector3 from, Vector3 seg)
    {
        float along = Vector3.Dot(seg, leaf.Normal);
        if (MathF.Abs(along) < MinAlong) return -1;

        float t = Vector3.Dot(leaf.Centre - from, leaf.Normal) / along;
        if (t is < 0 or > 1) return -1;

        var off = from + seg * t - leaf.Centre;
        var wall = new Vector3(-leaf.Normal.Z, 0, leaf.Normal.X);
        bool inside = MathF.Abs(Vector3.Dot(off, wall)) <= leaf.HalfWidth && MathF.Abs(off.Y) <= leaf.HalfHeight;

        return inside ? t : -1;
    }
}
