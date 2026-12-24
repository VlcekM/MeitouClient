using System.Numerics;
using Meitou.Localisation;

namespace Meitou.Data.World;

/// <summary>
/// A building of the loaded zones as the level editor's "Fix stuff" sees it: its record, where it stands (absolute height) and what it is in or on.
/// </summary>
/// <param name="Key">Its run-time name (<see cref="BuildingKey"/>).</param>
/// <param name="Record">String id of its BUILDING record.</param>
/// <param name="Inside">Whether it is furniture of a building (Building slot 59 is no null handle).</param>
public sealed record FixBuilding(string Key, string Record, ZoneCoordinate Zone, Vector3 Position, Quaternion Rotation, bool Inside);

/// <summary>
/// A mount node (<c>is node</c>) of a placed building, in the world.
/// </summary>
public readonly record struct FixNode(int Type, Vector3 Position, Quaternion Rotation);

/// <summary>
/// The rules of the level editor's "Fix stuff" (docs/game/level-editor.md "Fix stuff"; <c>FUN_140772c60</c>): lights and turrets beside a mount node
/// take its place, and of two buildings of one record at one place one goes.
/// </summary>
public static class LevelFixes
{
    #region Snapping

    /// <summary>
    /// The <c>function</c> of a turret's BUILDING_FUNCTIONALITY.
    /// </summary>
    public const int TurretFunction = 12;

    /// <summary>
    /// The <c>node type</c> lights and turrets are mounted on (<c>Node Light Mount</c>, <c>Node Turret</c>).
    /// </summary>
    public const int LightNode = 5, TurretNode = 3;

    /// <summary>
    /// How near its node a light or turret stands to be snapped: across the ground, and in height.
    /// </summary>
    public const float SnapReach = 10, SnapHeight = 80;

    /// <summary>
    /// The turn a mounted light has on its node: none. A turret's: a quarter turn back round Y.
    /// </summary>
    static readonly Quaternion LightTurn = Quaternion.Identity, TurretTurn = new(0, 0.70710678f, 0, -0.70710678f);

    /// <summary>
    /// The node type a building of <paramref name="function"/> is mounted on, null when it is no light or turret.
    /// </summary>
    public static int? NodeTypeOf(int? function) => function switch
    {
        WorldLights.LightFunction => LightNode,
        TurretFunction => TurretNode,
        _ => null,
    };

    /// <summary>
    /// Where a light or turret at <paramref name="position"/> belongs: on the nearest node of <paramref name="nodeType"/>, when that one is within
    /// reach and the building does not stand there already; null when nothing needs doing.
    /// </summary>
    public static (Vector3 Position, Quaternion Rotation)? Snap(int nodeType, Vector3 position, Quaternion rotation, IEnumerable<FixNode> nodes)
    {
        FixNode? nearest = null;
        foreach (var node in nodes)
        {
            if (node.Type != nodeType) continue;
            if (nearest is { } best && Vector3.DistanceSquared(node.Position, position) >= Vector3.DistanceSquared(best.Position, position)) continue;

            nearest = node;
        }

        if (nearest is not { } mount || !Near(mount.Position, position, SnapReach * SnapReach, SnapHeight)) return null;

        var turned = Quaternion.Normalize(mount.Rotation * (nodeType == TurretNode ? TurretTurn : LightTurn));
        return Stands(position, rotation, mount.Position, turned) ? null : (mount.Position, turned);
    }

    /// <summary>
    /// How far a building may be from its node, and its turn's |dot| from 1, and still count as on it: the level files keep single floats, and the
    /// node is worked out again from the host's (engine choice; the original compares the values it set itself, exactly).
    /// </summary>
    const float PlaceSlack = 0.05f, TurnSlack = 1e-5f;

    /// <summary>
    /// Whether a building already stands on its node.
    /// </summary>
    static bool Stands(Vector3 position, Quaternion rotation, Vector3 at, Quaternion turned) =>
        Vector3.DistanceSquared(position, at) <= PlaceSlack * PlaceSlack
        && MathF.Abs(Quaternion.Dot(Quaternion.Normalize(rotation), turned)) >= 1 - TurnSlack;

    #endregion

    #region Duplicates

    /// <summary>
    /// How near two buildings of one record stand to be the same building twice: the squared distance across the ground, and the height.
    /// </summary>
    public const float DuplicateReachSquared = 0.01f, DuplicateHeight = 1;

    /// <summary>
    /// The keys of the buildings to delete: of each two of one record in one zone at one place, the later one, or the one inside a building when the
    /// other is not.
    /// </summary>
    public static List<string> Duplicates(IEnumerable<FixBuilding> buildings)
    {
        var gone = new HashSet<string>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var same in buildings.GroupBy(b => (b.Zone, b.Record)))
        {
            var list = same.ToList();
            for (int i = 0; i < list.Count; i++)
            {
                for (int k = i + 1; k < list.Count && !gone.Contains(list[i].Key); k++)
                {
                    if (gone.Contains(list[k].Key) || !Near(list[i].Position, list[k].Position, DuplicateReachSquared, DuplicateHeight)) continue;

                    string drop = list[i].Inside && !list[k].Inside ? list[i].Key : list[k].Key;
                    gone.Add(drop);
                    order.Add(drop);
                }
            }
        }

        return order;
    }

    /// <summary>
    /// Whether two places are within a squared distance across the ground and a height of each other (both exclusive).
    /// </summary>
    static bool Near(Vector3 a, Vector3 b, float acrossSquared, float height)
    {
        float dx = a.X - b.X, dz = a.Z - b.Z;
        return dx * dx + dz * dz < acrossSquared && MathF.Abs(a.Y - b.Y) < height;
    }

    #endregion

    #region Report

    /// <summary>
    /// The message box's text: a line for each kind of fix made, or the original's words for none.
    /// </summary>
    public static string Report(int snapped, int deleted, int states)
    {
        if (snapped == 0 && deleted == 0 && states == 0) return Loc.Tr("Nothing needed fixing. Yay!");

        var lines = new List<string>();
        if (snapped != 0) lines.Add(Loc.Tr("Snapped {1} buildings.", snapped));
        if (deleted != 0) lines.Add(Loc.Tr("Deleted {1} duplicated buildings.", deleted));
        if (states != 0) lines.Add(Loc.Tr("Fixed {1} building states.", states));
        return string.Join('\n', lines);
    }

    #endregion
}
