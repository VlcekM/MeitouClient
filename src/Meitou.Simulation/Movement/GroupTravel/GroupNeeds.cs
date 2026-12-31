using System.Numerics;
using Meitou.Data.World;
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

        IReadOnlySet<string> barred = NoBuildings;
        if (animals.Count > 0) barred = BarredTo(world, group, animals);
        group.Memory.Saves = world.GroupTravel.RemembersDeadEnds;
        group.Memory.LeavesShutRoads = world.GroupTravel.SmarterRoutes;
        return new RouteNeeds(world.GroupTravel, [.. radii.Distinct()], WaterOf(world, group), barred, [.. group.Snags], group.Memory)
        {
            Burns = Burns(world, group),
        };
    }

    /// <summary>
    /// Whether the water between the group and its goal burns one of its members.
    /// </summary>
    static bool Burns(World world, RouteGroup group)
    {
        if (world.Weather is not { } weather) return false;

        Vector3? from = null;
        foreach (var m in group.Members)
            if (GroupRoutes.Active(world, m, out int s) && world.Characters.Cold(s)!.Race?.ImmuneTo(WeatherAffecting.Acid) != true) from = world.Characters.Next[s].Position;

        const int places = 8;
        for (int i = 0; from is { } at && i <= places; i++)
        {
            var p = Vector3.Lerp(at, group.Goal, i / (float)places);
            if (weather.At(p.X, p.Z) is { AcidicWater: > 0 }) return true;
        }

        return false;
    }

    /// <summary>
    /// What a group without animals is kept out of.
    /// </summary>
    static readonly HashSet<string> NoBuildings = [];

    /// <summary>
    /// The buildings that keep the group's animals out: looked up again only when a building came or went, or when other kinds of animals are along.
    /// </summary>
    static IReadOnlySet<string> BarredTo(World world, RouteGroup group, List<CharacterCold> animals)
    {
        // All that a door asks of an animal (AnimalEntry): whether it gets into common buildings, and into cavernous ones.
        bool common = animals.Exists(a => !AnimalEntry.MayEnter(a, cavernous: false));
        bool large = animals.Exists(a => !AnimalEntry.MayEnter(a, cavernous: true));
        var doors = world.Fixtures.DoorsByBuilding;
        if (group.Barred is { } known && ReferenceEquals(known.Doors, doors) && known.Common == common && known.Cavernous == large)
            return known.Buildings;

        var found = Look(world, animals);
        group.Barred = (doors, common, large, found);
        return found;
    }

    /// <summary>
    /// The buildings that keep one of these animals out.
    /// </summary>
    static HashSet<string> Look(World world, List<CharacterCold> animals)
    {
        var barred = new HashSet<string>();
        foreach (var building in world.Fixtures.DoorsByBuilding)
            if (building.FirstOrDefault() is { } door && animals.Exists(a => AnimalEntry.KeptOut(a, door)))
                barred.Add(building.Key);

        return barred;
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
            ref readonly var hot = ref world.Characters.Next[s];
            if (cold.WaterState == 0 || m.LandSpeed <= 0) m.LandSpeed = hot.MaxSpeed;
            // Its speed now is its swimming speed when the order finds it in the water.
            bool smart = world.GroupTravel.SmarterRoutes;
            float top = smart && cold.DrySpeed > 0 ? cold.DrySpeed : m.LandSpeed;
            if (top <= 0) continue;

            // Someone told to walk loses little in the water, however fast it could run.
            float pace = !smart ? top : SpeedMode.Cap(cold.ModeOverride ?? cold.RunSpeed, hot.WalkSpeed);
            land = MathF.Min(land, MathF.Min(pace, top));
            shallow = MathF.Min(shallow, MathF.Min(pace, top / Time(cold.WaterTime.Shallow)));
            waist = MathF.Min(waist, MathF.Min(pace, top / Time(cold.WaterTime.Waist)));
            deep = MathF.Min(deep, MathF.Min(pace, top / Time(cold.WaterTime.Deep)));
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
