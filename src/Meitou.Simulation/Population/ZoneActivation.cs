using System.Collections.Concurrent;
using System.Numerics;
using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.World;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Items;

namespace Meitou.Simulation.Population;

/// <summary>
/// The zones the original keeps loaded (docs/game/character-stats.md "Corpses", <b>Verified</b>): the camera's 3 x 3 block and the box round the
/// player's characters.
/// </summary>
public static class ZoneActivation
{
    /// <summary>
    /// Half the side of the box round each player character whose zones are asked for (<c>FUN_140a0f640</c>; its constant is 340.0, <b>Verified</b>).
    /// </summary>
    public const float Box = 340;

    /// <summary>
    /// The camera's distance from the centre zone's middle, per axis, past which the original's loaded block moves (0.9 zones, <c>FUN_140a0f820</c>,
    /// <b>Verified</b>).
    /// </summary>
    public const float RecentreDistance = 4147.2f;

    /// <summary>
    /// Half the side of the square round the camera focus whose four corners the loading pause tests (<c>FUN_140a0f820</c>: the focus minus 600 on
    /// each axis, plus 0 or 1200 on x and z; constants 600.0 and 1200.0, <b>Verified</b> against the disassembly).
    /// </summary>
    public const float LoadingPauseReach = 600;

    /// <summary>
    /// How long a zone of the camera's block stays loaded once nothing asks for it (timer index 0 of <c>FUN_140a0e570</c>, <b>Verified</b>: 4 s).
    /// </summary>
    public const float LoadedLingerSeconds = 4;

    /// <summary>
    /// How long a zone of the player's box stays loaded once nothing asks for it (timer index 1: the table default, 6 s; docs/game/character-stats.md
    /// "Corpses").
    /// </summary>
    public const float BoxLingerSeconds = 6;

    /// <summary>
    /// The activation box's trim at a side facing an inactive zone (<b>Verified</b>, 170 at <c>DAT_1416e2bc0</c>, <c>FUN_1407ebf30</c>).
    /// </summary>
    public const float ActivationTrim = 170;

    /// <summary>
    /// A zone's test box (<c>FUN_140a09770</c>, <b>Verified</b>): its bounds widened by 10 on every side, then each side facing one of its four
    /// neighbours (not diagonals) that exists and is not active moved in by <paramref name="trim"/>.
    /// </summary>
    public static (float MinX, float MinZ, float MaxX, float MaxZ) TrimmedBox(ZoneCoordinate zone, Func<ZoneCoordinate, bool> isActive, float trim) =>
        Trimmed(zone, trim, Inactive(zone, -1, 0, isActive), Inactive(zone, 1, 0, isActive), Inactive(zone, 0, -1, isActive),
            Inactive(zone, 0, 1, isActive));

    /// <summary>
    /// <see cref="TrimmedBox(ZoneCoordinate, Func{ZoneCoordinate, bool}, float)"/> over the set of <paramref name="active"/> zones, with no delegate
    /// made: for callers that run every tick.
    /// </summary>
    public static (float MinX, float MinZ, float MaxX, float MaxZ) TrimmedBox(ZoneCoordinate zone, IReadOnlySet<ZoneCoordinate> active, float trim) =>
        Trimmed(zone, trim, Inactive(zone, -1, 0, active), Inactive(zone, 1, 0, active), Inactive(zone, 0, -1, active), Inactive(zone, 0, 1, active));

    /// <summary>
    /// The box of <see cref="TrimmedBox(ZoneCoordinate, Func{ZoneCoordinate, bool}, float)"/>, given which of the four sides face an inactive zone.
    /// </summary>
    static (float MinX, float MinZ, float MaxX, float MaxZ) Trimmed(ZoneCoordinate zone, float trim, bool west, bool east, bool south, bool north)
    {
        var (x, z) = WorldLayout.ZoneOrigin(zone);
        float minX = (float)x - 10, minZ = (float)z - 10, maxX = (float)x + WorldLayout.ZoneSize + 10, maxZ = (float)z + WorldLayout.ZoneSize + 10;
        if (west) minX += trim;
        if (east) maxX -= trim;
        if (south) minZ += trim;
        if (north) maxZ -= trim;
        return (minX, minZ, maxX, maxZ);
    }

    /// <summary>
    /// Whether the neighbour of <paramref name="zone"/> at the offset exists on the grid and is not active.
    /// </summary>
    static bool Inactive(ZoneCoordinate zone, int dx, int dz, Func<ZoneCoordinate, bool> isActive) =>
        Neighbour(zone, dx, dz) is { IsInsideGrid: true } n && !isActive(n);

    /// <summary>
    /// <see cref="Inactive(ZoneCoordinate, int, int, Func{ZoneCoordinate, bool})"/> over a set of active zones.
    /// </summary>
    static bool Inactive(ZoneCoordinate zone, int dx, int dz, IReadOnlySet<ZoneCoordinate> active) =>
        Neighbour(zone, dx, dz) is { IsInsideGrid: true } n && !active.Contains(n);

    /// <summary>
    /// The zone at an offset from <paramref name="zone"/>.
    /// </summary>
    static ZoneCoordinate Neighbour(ZoneCoordinate zone, int dx, int dz) => new(zone.X + dx, zone.Y + dz);

    /// <summary>
    /// Whether a position is inside the loaded box (<c>FUN_140a09770</c> as used by the relevance test <c>FUN_1404febd0</c>, <b>Verified</b>): the
    /// zone at the position is active and the position lies in that zone's
    /// <see cref="TrimmedBox(ZoneCoordinate, IReadOnlySet{ZoneCoordinate}, float)"/> (trim <see cref="ActivationTrim"/>, inclusive).
    /// </summary>
    public static bool InLoadedBox(float x, float z, HashSet<ZoneCoordinate> active)
    {
        var zone = WorldLayout.ZoneOf(x, z);
        if (zone.X is < 0 or >= WorldLayout.ZoneCount || zone.Y is < 0 or >= WorldLayout.ZoneCount || !active.Contains(zone)) return false;

        var (minX, minZ, maxX, maxZ) = TrimmedBox(zone, active, ActivationTrim);
        return x >= minX && x <= maxX && z >= minZ && z <= maxZ;
    }

    /// <summary>
    /// The middle of a zone, X and Z.
    /// </summary>
    public static Vector2 CentreOf(ZoneCoordinate zone)
    {
        var (x, z) = WorldLayout.ZoneOrigin(zone);
        return new Vector2((float)x + WorldLayout.ZoneSize / 2f, (float)z + WorldLayout.ZoneSize / 2f);
    }

    /// <summary>
    /// Every zone overlapping the box of +-<see cref="Box"/> round <paramref name="p"/>, plus <paramref name="ring"/> more zones on every side (0 or
    /// 1, the <c>Fast zone hopping</c> setting).
    /// </summary>
    public static HashSet<ZoneCoordinate> ZonesAround(Vector3 p, int ring)
    {
        var set = new HashSet<ZoneCoordinate>();
        AddZonesAround(p, ring, set);
        return set;
    }

    /// <summary>
    /// Adds the zones of <see cref="ZonesAround"/> to <paramref name="set"/>, in the same order, without making a set of their own.
    /// </summary>
    public static void AddZonesAround(Vector3 p, int ring, HashSet<ZoneCoordinate> set)
    {
        var (lo, hi) = AreaAround(p);
        AddZones(lo, hi, ring, set);
    }

    /// <summary>
    /// The corner zones of the block <see cref="AddZonesAround"/> adds for <paramref name="p"/> (before its ring): two points with the same area ask for
    /// the same zones.
    /// </summary>
    public static (ZoneCoordinate Lo, ZoneCoordinate Hi) AreaAround(Vector3 p) =>
        (WorldLayout.ZoneOf(p.X - Box, p.Z - Box), WorldLayout.ZoneOf(p.X + Box, p.Z + Box));

    /// <summary>
    /// Adds every zone from <paramref name="lo"/> to <paramref name="hi"/> (an <see cref="AreaAround"/>), plus <paramref name="ring"/> more on each side.
    /// </summary>
    public static void AddZones(ZoneCoordinate lo, ZoneCoordinate hi, int ring, HashSet<ZoneCoordinate> set)
    {
        for (int x = lo.X - ring; x <= hi.X + ring; x++)
        {
            for (int y = lo.Y - ring; y <= hi.Y + ring; y++)
                set.Add(new ZoneCoordinate(x, y));
        }
    }

    /// <summary>
    /// Whether the loaded block moves for a camera at <paramref name="camera"/>: it has no centre zone yet, or the camera is more than
    /// <see cref="RecentreDistance"/> from the centre zone's middle on either axis (<c>FUN_140a0f820</c>, <b>Verified</b>).
    /// </summary>
    public static bool Recentres(ZoneCoordinate? centre, Vector3 camera) =>
        centre is not { } c
            || MathF.Abs(camera.X - CentreOf(c).X) > RecentreDistance
            || MathF.Abs(camera.Z - CentreOf(c).Y) > RecentreDistance;
}
