using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Navigation;

namespace Meitou.Simulation.Movement.GroupTravel;

/// <summary>
/// Keeps a group on the route it is on when it is planned anew though nothing blocks it: another route is only taken for a real gain, so two about
/// as long don't take turns.
/// </summary>
static class RouteLoyalty
{
    /// <summary>
    /// What another route has to save: this part of the way left, and this many units.
    /// </summary>
    const float LeastGain = 0.05f, LeastUnits = 200;

    /// <summary>
    /// The present route, planned in detail from where the walker is now, or the new one.
    /// </summary>
    public static PathResult Choose(NavmeshWalkability nav, RouteNeeds needs, PathResult current, PathResult found, float radius)
    {
        bool smart = needs.Rules.SmarterRoutes;
        float left = Cost(nav, needs.Water, current.Points, current.RoadWaypoints is not null, smart),
            other = Cost(nav, needs.Water, found.Points, found.RoadWaypoints is not null, smart);
        bool worse = needs.Stopped(found, radius) && !needs.Stopped(current, radius);
        if (!worse && left - other >= MathF.Max(LeastUnits, left * LeastGain)) return found;

        return Kept(nav, needs, current, radius) ?? found;
    }

    /// <summary>
    /// The present route with its next stretch planned again; null: it does not lead on any more.
    /// </summary>
    static PathResult? Kept(NavmeshWalkability nav, RouteNeeds needs, PathResult current, float radius)
    {
        return Kept(nav, needs, current, radius, needs.Water) ?? (needs.MaySwim ? Kept(nav, needs, current, radius, RouteNeeds.FreeWater) : null);
    }

    static PathResult? Kept(NavmeshWalkability nav, RouteNeeds needs, PathResult current, float radius, WaterCost water)
    {
        var agent = NavAdapter.AgentFor(radius, water, 0);
        var world = nav.World;
        var query = new NavQuery(world, nav.Doors);
        List<Vector3> route = [.. current.Points];
        if (!current.IsProvisional)
        {
            // Each leg by itself, so it stays the same way.
            for (int i = 1; i < route.Count; i++)
                if (!Leads(route[i - 1], route[i], Vector3.Distance(route[i - 1], route[i]), out _)) return null;

            return needs.Refine(nav, current, agent);
        }

        int exact = Math.Max(1, current.Exact);
        if (needs.Memory.Crosses(route[(exact - 1)..], radius)) return null;

        var stops = nav.Stops(world, route);
        if (stops.Count == 0) return null;

        var (next, stop) = stops[^1];
        float along = SharedWay.Length(route[..next]) + Vector3.Distance(route[next - 1], stop);
        if (!Leads(route[0], stop, along, out var head)) return null;

        return needs.Refine(nav, nav.HandedOver(world, head.Points, route, next), agent);

        // A way much longer than the route itself goes round something on it.
        bool Leads(Vector3 a, Vector3 b, float length, out PathResult way)
        {
            way = nav.Exact(query, a, b, agent);
            return way.Found && RoutePlan.Meets(way.Points[^1], b) && SharedWay.Length(way.Points) <= length * 1.1f + 50;
        }
    }

    /// <summary>
    /// The length of a way with its water counted as the group's time through it.
    /// </summary>
    /// <param name="closely">Looks closer together, and tells a bridge from a leg that runs high over a valley (<see cref="GroupTravelRules.SmarterRoutes"/>).</param>
    internal static float Cost(NavmeshWalkability nav, WaterCost water, IReadOnlyList<Vector3> points, bool road, bool closely = true)
    {
        float step = closely ? 36 : 60;
        var heights = new List<float>();
        float cost = 0;
        for (int i = 1; i < points.Count; i++)
        {
            var (a, b) = (points[i - 1], points[i]);
            float length = Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));
            if (closely && nav.Coarse.IsDry(a, b))
            {
                cost += length;
                continue;
            }

            int parts = Math.Max(1, (int)(length / step));
            for (int k = 0; k < parts; k++)
            {
                var p = Vector3.Lerp(a, b, (k + 0.5f) / parts);
                float depth = WorldWater.Height - nav.TerrainHeight(p.X, p.Z);
                int state = depth > 0 && !(closely ? OnBridge(p) : p.Y >= WorldWater.Height + 20) ? Speed.WetStateOfDepth(depth) : 0;
                cost += length / parts * (state > 0 ? MathF.Max(1, water[state]) : 1);
            }
        }

        return cost;

        // A leg over a valley from one hill to another runs high above the water it goes through: only a floor above the water keeps out of it.
        bool OnBridge(Vector3 p)
        {
            heights.Clear();
            nav.World.HeightsAt(p.X, p.Z, heights);
            if (heights.Count == 0) return road && p.Y >= WorldWater.Height + 20;

            float nearest = WorldWater.Height;
            foreach (float height in heights)
                if (MathF.Abs(height - p.Y) < MathF.Abs(nearest - p.Y)) nearest = height;

            return nearest > WorldWater.Height + Bodies.Speed.WaterSlack;
        }
    }
}
