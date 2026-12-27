using System.Numerics;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Navigation;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Locks;

namespace Meitou.Simulation.Movement.GroupTravel;

/// <summary>
/// What a group's route has to suit now, and the look whether that has changed since the route was planned.
/// </summary>
static class GroupNeeds
{
    /// <summary>
    /// Seconds between looks at whether the water costs still hold, and how much they may change.
    /// </summary>
    const float WaterSeconds = 2, WaterChange = 0.1f;

    /// <summary>
    /// What a route planned now has to suit.
    /// </summary>
    public static RouteNeeds Of(World world, RouteGroup group)
    {
        var radii = new List<float>();
        var animals = new List<CharacterCold>();
        foreach (var m in group.Members)
        {
            if (!GroupRoutes.Active(world, m, out int s)) continue;

            var cold = world.Characters.Cold(s)!;
            radii.Add(CombatSteering.Radius(cold));
            if (SquadRegistry.IsAnimal(cold)) animals.Add(cold);
        }

        // As for one wide walker (NavAdapter), a route no wide member fits by the map's measure is asked for once more at the squeeze width.
        if (radii.Exists(r => r > NavAgent.SqueezeRadius)) radii.Add(NavAgent.SqueezeRadius);
        radii.Sort((a, b) => b.CompareTo(a));

        var barred = new HashSet<string>();
        if (animals.Count > 0)
            foreach (var building in world.Fixtures.DoorsByBuilding)
                if (building.FirstOrDefault() is { } door && animals.Exists(a => AnimalEntry.KeptOut(a, door)))
                    barred.Add(building.Key);

        group.Memory.Saves = world.GroupTravel.RemembersDeadEnds;
        return new RouteNeeds(world.GroupTravel, [.. radii.Distinct()], WaterOf(world, group), barred, [.. group.Snags], group.Memory);
    }

    /// <summary>
    /// What a unit of water costs the group at each depth: the slowest member's time there over the slowest member's time on land.
    /// </summary>
    static WaterCost WaterOf(World world, RouteGroup group)
    {
        float land = float.MaxValue, shallow = float.MaxValue, waist = float.MaxValue, deep = float.MaxValue;
        foreach (var m in group.Members)
        {
            if (!GroupRoutes.Active(world, m, out int s)) continue;

            var cold = world.Characters.Cold(s)!;
            if (cold.WaterState == 0 || m.LandSpeed <= 0) m.LandSpeed = world.Characters.Next[s].MaxSpeed;
            if (m.LandSpeed <= 0) continue;

            land = MathF.Min(land, m.LandSpeed);
            shallow = MathF.Min(shallow, m.LandSpeed / Time(cold.WaterTime.Shallow));
            waist = MathF.Min(waist, m.LandSpeed / Time(cold.WaterTime.Waist));
            deep = MathF.Min(deep, m.LandSpeed / Time(cold.WaterTime.Deep));
        }

        return land == float.MaxValue ? default : new WaterCost(MathF.Max(1, land / shallow), MathF.Max(1, land / waist), MathF.Max(1, land / deep));

        // Unknown (before the body's first step): the cost for a human.
        static float Time(float time) => time > 0 ? time : 7;
    }

    /// <summary>
    /// Asks for the way again when the group's speed in water, against its speed on land, has changed since the route was planned.
    /// </summary>
    public static void WatchWater(PathService paths, World world, RouteGroup group)
    {
        if (world.Tick < group.WaterTick) return;

        group.WaterTick = world.Tick + (long)(WaterSeconds / world.TickSeconds);
        if (group.Way is null || !group.Water.IsSet || RouteRequests.LeadPending(world, group)) return;
        if (GroupRoutes.Front(world, group) is not { } front || NavmeshWalkability.Of(world.Walkability) is not { } nav) return;

        var now = WaterOf(world, group);
        if (!Changed(now.Shallow, group.Water.Shallow) && !Changed(now.Waist, group.Water.Waist) && !Changed(now.Deep, group.Water.Deep)) return;
        if (!TouchesWater(nav, group.Way))
        {
            group.Water = now;
            return;
        }

        RouteRequests.PlanAgain(paths, world, nav, group, front);

        static bool Changed(float a, float b) => MathF.Abs(a - b) > WaterChange * b;
    }

    /// <summary>
    /// Plans the way again once the map is loaded where saved dead ends were taken for shut unseen: one that is open now may be a shorter way.
    /// </summary>
    public static void WatchDeadEnds(PathService paths, World world, RouteGroup group)
    {
        if (group.Way is null || RouteRequests.LeadPending(world, group) || GroupRoutes.Front(world, group) is not { } front) return;
        if (NavmeshWalkability.Of(world.Walkability) is not { } nav) return;
        if ((world.Characters.Next[front.Id.Slot].Flags & (ushort)(MoveFlags.NeedPath | MoveFlags.Pending)) != 0) return;
        if (group.Memory.Arrived(nav.World)) RouteRequests.PlanAgain(paths, world, nav, group, front);
    }

    /// <summary>
    /// Whether the detailed part of a route goes through water.
    /// </summary>
    static bool TouchesWater(NavmeshWalkability nav, SharedWay shared)
    {
        var world = nav.World;
        int end = Math.Min(shared.Exact, shared.Points.Length);
        for (int i = 1; i < end; i++)
        {
            float length = Vector3.Distance(shared.Points[i - 1], shared.Points[i]);
            for (float d = 0; d < length; d += 40)
                if (world.TryFindPolygon(Vector3.Lerp(shared.Points[i - 1], shared.Points[i], d / length), 5, out var face, out _)
                    && NavArea.WetState(world.Mesh(face.Zone).Areas[face.Polygon]) > 0)
                    return true;
        }

        return false;
    }
}
