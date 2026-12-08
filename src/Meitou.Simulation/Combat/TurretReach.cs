using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation.Construction;

namespace Meitou.Simulation.Combat;

/// <summary>
/// How near a gunner must stand to man a turret (<c>AI::isWithinChoppingRange</c> <c>FUN_14059c6d0</c>, docs/game/buildings-production.md "Work
/// distance"): one rule for the NPC gunners (<see cref="TurretManning"/>), the player's operators (<c>ProductionSystem.AtSite</c>) and the AI's
/// arrival at a turret (<c>AiSystem.StandsAtTurret</c>).
/// </summary>
public static class TurretReach
{
    /// <summary>
    /// Whether a character at <paramref name="at"/> is within the turret's reach: its X/Z distance to the turret's marker
    /// (<see cref="TurretPost.Marker"/>) below the <c>use range</c>, twice that once it has <paramref name="stopped"/>, and on the turret's floor
    /// (<see cref="OnFloor"/>).
    /// </summary>
    public static bool Within(World world, Vector3 at, in TurretPost post, bool stopped)
    {
        float reach = stopped ? 2 * post.UseRange : post.UseRange;
        var marker = post.Marker;
        float dx = at.X - marker.X;
        float dz = at.Z - marker.Z;

        return dx * dx + dz * dz < reach * reach && OnFloor(world, at, post);
    }

    /// <summary>
    /// The height part of the reach (<b>Verified</b>, decompile): a character whose floor number (<see cref="Perception.SightMap.FloorAt(Vector3)"/>:
    /// 0 on the terrain and on a town wall, a building's storey in or on it) is the turret's (<see cref="TurretPost.Floor"/>) passes whatever its
    /// height, so one on the wall top under an embrasure, or at the wall's foot, mans a wall's turret; on another floor, one within
    /// <see cref="SiteReach.HeightLimit"/> of the marker's height.
    /// </summary>
    public static bool OnFloor(World world, Vector3 at, in TurretPost post) =>
        world.Sight.FloorAt(at) == post.Floor || MathF.Abs(at.Y - post.Marker.Y) < SiteReach.HeightLimit(door: false, post.Contained);
}
