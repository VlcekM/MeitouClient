using System.Numerics;
using Meitou.Data.Gameplay.Construction;

namespace Meitou.Game.Building;

/// <summary>
/// The building that carries a snap node (<c>is node</c> instance such as <c>Node Light Mount</c>): its placement id, the parent instance id a
/// placed attachment records, whether it is a level building, and the ownership flags <see cref="PlacementRules.MayBuildIn"/> reads.
/// </summary>
public readonly record struct SnapHost(string Id, string Parent, bool IsLevel, bool Owned, bool Destroyed, bool OwnerNotReal);

/// <summary>
/// A building or building snap node of a <c>snaps to</c> ghost's target records, by record, position and turn: what the ghost may take the place of.
/// <see cref="Host"/> is set for an <c>is node</c> attachment point on another building, null for a standalone building target, which carries its
/// world bounding box in <see cref="Box"/> (null without readable mesh bounds).
/// </summary>
public readonly record struct SnapTarget(string Record, Vector3 Position, Quaternion Rotation, SnapHost? Host = null,
    (Vector3 Min, Vector3 Max)? Box = null)
{
    /// <summary>
    /// The holder part's <c>building floor</c> for a building snap node (0 for ground-floor parts or standalone targets).
    /// </summary>
    public int Floor { get; init; }
    /// <summary>
    /// The signature before <c>Host</c> and <c>Box</c>, kept for code mods built against it (docs/modding.md "API compatibility").
    /// </summary>
    public SnapTarget(string record, Vector3 position, Quaternion rotation)
        : this(record, position, rotation, null, null)
    {
    }

    /// <summary>
    /// The signature before <c>Box</c>, kept for code mods built against it (docs/modding.md "API compatibility").
    /// </summary>
    public SnapTarget(string record, Vector3 position, Quaternion rotation, SnapHost? host)
        : this(record, position, rotation, host, null)
    {
    }

    /// <summary>
    /// The signature before <c>Host</c> and <c>Box</c>, kept for code mods built against it (docs/modding.md "API compatibility").
    /// </summary>
    public void Deconstruct(out string record, out Vector3 position, out Quaternion rotation)
    {
        record = Record;
        position = Position;
        rotation = Rotation;
    }

    /// <summary>
    /// The signature before <c>Box</c>, kept for code mods built against it (docs/modding.md "API compatibility").
    /// </summary>
    public void Deconstruct(out string record, out Vector3 position, out Quaternion rotation, out SnapHost? host)
    {
        record = Record;
        position = Position;
        rotation = Rotation;
        host = Host;
    }
}

/// <summary>
/// The snap of a <c>snaps to</c> ghost (docs/game/buildings-production.md "Snapping to a building"): the nearest building or building snap node of
/// one of its target records round the cursor, whose position and turn the ghost takes. A ramp's mesh is laid out in its wall's own space, so in the
/// wall's place it stands against the wall (Wall Ramp beside Concrete Wall's -X face, Defensive Wall Ramp IV at the middle of its wall); a wall
/// light sits on a <c>Node Light Mount</c> instance carried by its host building, a turret on a <c>Node Turret</c> one.
/// </summary>
public static class GhostSnap
{
    /// <summary>
    /// How far from the cursor (the ghost's bounds centre) a standalone target's bounding box may be for the ghost to snap there (<b>Verified</b>,
    /// <c>0x1404ddb43</c>: squared distance 32400 from the point to the box, 0 inside it).
    /// </summary>
    public const float Reach = 180;

    /// <summary>
    /// How far from the cursor (3D) a snap node may stand to snap there (<b>Verified</b>, <c>0x1404dd7e8</c>: the node search of
    /// <c>PreviewBuilding_Snapping</c> takes radius 300).
    /// </summary>
    public const float NodeReach = 300;

    /// <summary>
    /// <see cref="NodeReach"/> for a building with a <c>gun turret</c> (<b>Verified</b>, <c>0x1404dd86d</c>: 60).
    /// </summary>
    public const float TurretNodeReach = 60;

    /// <summary>
    /// Perpendicular distance from the pointer ray within which hovering a blue snap node snaps directly to it, even when the terrain behind the
    /// building wall lies far away (engine choice; blue node spheres have radius 5).
    /// </summary>
    const float NodeRayPickRadius = 14;

    /// <summary>
    /// The record a carrier floor's mount node goes by as a snap target (docs/modding.md "Carriers"): a snap node of no host building, found as
    /// a building's node is.
    /// </summary>
    public const string CarrierNode = "meitou:carrier-mount";

    /// <summary>
    /// The target of <paramref name="candidates"/> that the ghost of <paramref name="building"/> takes for the cursor at <paramref name="cursor"/>:
    /// of the buildings of its <c>snaps to</c> records, the one whose bounding box is nearest the cursor within <see cref="Reach"/> (its origin
    /// without a box); of snap nodes (collected for its node type, carrier floors' mount nodes among them), the nearest within <see cref="NodeReach"/>
    /// (<see cref="TurretNodeReach"/> for a turret) in 3D, direct ray hover preferred when <paramref name="ray"/> is given; null when none does.
    /// </summary>
    public static SnapTarget? Find(BuildingBuildData building, Vector3 cursor, IEnumerable<SnapTarget> candidates,
        (Vector3 Origin, Vector3 Direction)? ray = null)
    {
        SnapTarget? rayBest = null;
        float rayBestPerp = NodeRayPickRadius;
        float rayBestT = float.PositiveInfinity;

        SnapTarget? best = null;
        float nearest = float.PositiveInfinity;

        float nodeReach = building.HasGunTurret ? TurretNodeReach : NodeReach;
        foreach (var target in candidates)
        {
            bool node = target.Host is not null || target.Record == CarrierNode;
            if (!node && !building.SnapsTo.Contains(target.Record)) continue;

            if (node)
            {
                if (ray is { } r)
                {
                    var (perp, t) = FromRay(r, target.Position);
                    if (t > 0 && (perp < rayBestPerp - 0.5f || MathF.Abs(perp - rayBestPerp) <= 0.5f && t < rayBestT))
                        (rayBest, rayBestPerp, rayBestT) = (target, perp, t);
                }

                float distance = Vector3.Distance(target.Position, cursor);
                if (distance < nodeReach && distance < nearest) (best, nearest) = (target, distance);
            }
            else
            {
                float distance = target.Box is { } box ? Vector3.Distance(Vector3.Clamp(cursor, box.Min, box.Max), cursor)
                    : Vector3.Distance(target.Position, cursor);
                if (distance < Reach && distance < nearest) (best, nearest) = (target, distance);
            }
        }

        return rayBest ?? best;
    }

    /// <summary>
    /// How far <paramref name="point"/> is from the line of a view ray, and how far along the ray its nearest point lies (negative behind the origin).
    /// </summary>
    internal static (float Distance, float Along) FromRay((Vector3 Origin, Vector3 Direction) ray, Vector3 point)
    {
        float along = Vector3.Dot(point - ray.Origin, ray.Direction);
        return (Vector3.Distance(point, ray.Origin + ray.Direction * along), along);
    }
}
