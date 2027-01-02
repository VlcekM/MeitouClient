using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Ground;
using Meitou.Simulation.Navigation;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Progression;

/// <summary>
/// Sites the Hub's houses on their rotated collision hulls, including the entrance stairs. One masked terrain layer supports the occupied lots.
/// </summary>
sealed class HubFoundations(World world, TownSite site, TownSwaps swaps, BuildingFootprints? footprints, int tier)
{
    /// <summary>
    /// Ignore the previous grading when choosing elevations on promotion, demotion or load.
    /// </summary>
    internal const string PatchId = HubDistrict.Prefix + "foundations";

    /// <summary>
    /// Grade shared by the roadbeds, walls and houses.
    /// </summary>
    internal readonly HubTerraces Terraces = new(world, swaps, site.Position, tier);

    /// <summary>
    /// Active lots with their actual floor heights, including retained deeds.
    /// </summary>
    readonly List<Lot> _lots = [];

    /// <summary>
    /// Axis-aligned bounds include the graded shoulder. The hull itself includes the stairs.
    /// </summary>
    readonly record struct Lot(Vector3 At, Vector2[] Hull, Vector2 Min, Vector2 Max, float Bank);

    /// <summary>
    /// Nearby lots for each strip of terrain, so grading skips distant polygons.
    /// </summary>
    readonly Dictionary<int, List<Lot>> _strips = [];

    /// <summary>
    /// The shortest base extends about 59 units below the floor. Leave room for interpolation and a visible bottom step.
    /// </summary>
    const float Shallow = 8, Deep = 44, Depth = (Shallow + Deep) / 2;

    /// <summary>
    /// The low end of a gate foot extends down to this height. Start descending beyond it.
    /// </summary>
    internal static float Landing(float gate) => gate - Deep;

    /// <summary>
    /// Keep a sample beyond the hull and blend the shoulder into the street.
    /// </summary>
    const float Rim = WorldLayout.SampleSpacing, Shoulder = 90;

    /// <summary>
    /// Read the world's own patches even during load, before the shared terrain layer switches worlds.
    /// </summary>
    internal float Ground(float x, float z) => Terraces.Ground(x, z);

    /// <summary>
    /// Balance excavation and fill. Preserve the existing exclusion distances on maps with extra structures or missing collision.
    /// </summary>
    internal PlannedBuilding? Plan(string model, Vector3 at, Quaternion rotation)
    {
        if (footprints?.Wait(model) is not { } shape) return null;
        var hull = shape.Place(at, rotation);
        if (_lots.Any(lot => BuildingFootprint.Overlap(hull, lot.Hull))) return null;

        foreach (var b in site.Buildings)
        {
            if (HubDistrict.IsPublic(b)) continue;
            if (ConstructionSystem.DistanceXz(b.Position, at) < (b.IsWall ? 125 : 200)) return null;
            if (b.Resolved is { } part && Meets(b.BuildingId, b.Position, part.Placement.Rotation)) return null;
        }

        foreach (var b in world.Buildings.All)
        {
            if (b.Parent is not null) continue;
            if (ConstructionSystem.DistanceXz(b.Position, at) < 160 || Meets(b.Record, b.Position, b.Rotation)) return null;
        }

        at.Y = Floor(at, hull);
        return new(model, at, rotation);

        bool Meets(string record, Vector3 point, Quaternion turn)
        {
            if (ConstructionSystem.DistanceXz(point, at) > shape.Reach + 500) return false;

            return footprints.Wait(record) is { } other && BuildingFootprint.Overlap(hull, other.Place(point, turn));
        }
    }

    /// <summary>
    /// Regrade vacant lots only where the new streets change their elevation. Purchased and furnished homes keep their own pad.
    /// </summary>
    internal bool Regrade(BuildSite home)
    {
        var at = home.Position;
        return Terraces.Level(at) is { } level && Math.Abs(FloorOnLevel(level) - at.Y) > 1;
    }

    /// <summary>
    /// A deep cut can erode the upper lane behind a retained lot.
    /// </summary>
    internal bool Recessed(BuildSite home) =>
        Terraces.Level(home.Position) is { } level && FloorOnLevel(level) - home.Position.Y > Shoulder;

    /// <summary>
    /// Centre the depth of a level foundation in its permitted range.
    /// </summary>
    static float FloorOnLevel(float ground) => ground + Depth;

    /// <summary>
    /// Balance excavation and fill over the building and its steps.
    /// </summary>
    float Floor(Vector3 at, Vector2[] hull)
    {
        if (Terraces.Level(at) is { } level) return FloorOnLevel(level);

        float low = Terraces.Original(at.X, at.Z), high = low;
        foreach (var p in hull)
        {
            float height = Terraces.Original(p.X, p.Y);
            low = Math.Min(low, height);
            high = Math.Max(high, height);
        }

        return FloorOnLevel((low + high) / 2);
    }

    /// <summary>
    /// The two outermost hull vertices on the door side span the bottom step.
    /// </summary>
    internal void KeepSteps(BuildSite home, bool alongX, Vector2? lane)
    {
        if (footprints?.Wait(home.Record) is not { Hull.Length: > 0 } shape) return;

        var axis = alongX ? Vector2.UnitX : Vector2.UnitY;
        float edge = shape.Hull.Max(p => Vector2.Dot(p, axis));
        var across = shape.Hull.Where(p => Vector2.Dot(p, axis) >= edge - 2).ToArray();
        var foot = (across.Aggregate(Vector2.Min) + across.Aggregate(Vector2.Max)) / 2;
        var step = home.Position + Vector3.Transform(new Vector3(foot.X, 0, foot.Y), home.Rotation);

        if (lane is not { } road)
        {
            Terraces.KeepSteps(new(step.X, step.Z), step.Y - Depth);
            return;
        }

        // Start the slope beyond the level shoulder of the landing.
        var outwards = Vector3.Transform(new Vector3(axis.X, 0, axis.Y), home.Rotation);
        var landing = step - site.Position + outwards * 55;
        Terraces.Ramps.Add((new(landing.X, landing.Z), road, step.Y));
    }

    /// <summary>
    /// Include only buildings which were actually erected.
    /// </summary>
    internal void Include(string model, Vector3 at, Quaternion rotation, bool steep = false)
    {
        if (footprints?.Wait(model) is not { } shape) return;

        var hull = shape.Place(at, rotation);

        // A retained lot cut into a higher street needs a narrower bank so the upper lane can pass behind the house.
        float bank = steep ? Shoulder / 2 : Shoulder;
        var margin = new Vector2(bank);
        var lot = new Lot(at, hull, hull.Aggregate(Vector2.Min) - margin, hull.Aggregate(Vector2.Max) + margin, bank);
        _lots.Add(lot);

        for (int strip = Strip(lot.Min.Y); strip <= Strip(lot.Max.Y); strip++)
        {
            if (!_strips.TryGetValue(strip, out var row)) _strips[strip] = row = [];
            row.Add(lot);
        }
    }

    /// <summary>
    /// Keep street furniture out of homes and public buildings. Some lamps have no collision shape.
    /// </summary>
    internal bool Blocked(string model, Vector3 at, Quaternion rotation)
    {
        var prop = footprints?.Wait(model)?.Place(at, rotation);
        foreach (var lot in _lots)
        {
            if (ConstructionSystem.DistanceXz(lot.At, at) > 500) continue;

            var hull = lot.Hull;
            if (NavGeometry.DistanceOutsideConvex(hull, new(at.X, at.Z)) < Rim) return true;
            if (prop is not null && BuildingFootprint.Overlap(prop, hull)) return true;
        }

        return false;
    }

    /// <summary>
    /// Group nearby heightmap rows for the narrow phase.
    /// </summary>
    static int Strip(float z) => (int)MathF.Floor(z / (WorldLayout.SampleSpacing * 8));

    /// <summary>
    /// Apply after road grading so the shoulder of a newly opened road cannot cut through a building.
    /// </summary>
    internal void Apply()
    {
        if (_lots.Count == 0)
        {
            HubGround.Close(world, PatchId);
            return;
        }

        var ground = new HubGround(world, swaps, PatchId);
        var min = _lots.Select(lot => lot.Min).Aggregate(Vector2.Min);
        var max = _lots.Select(lot => lot.Max).Aggregate(Vector2.Max);
        var patch = ground.Grade(min, max, at => Sample(ground, at));
        var patches = world.Terrain.Patches;
        if (patches.Find(PatchId)?.Hash == patch.Hash && !patches.All.SkipWhile(p => p.Id != PatchId).Any(p => p.Id == HubPaving.PatchId))
            return;

        // Put the foundations above the new roads in one change, so characters standing on the ground move only once.
        world.TakeTerrain([new RemoveTerrainPatch(PatchId) { Tick = world.Tick }, new SetTerrainPatch(patch) { Tick = world.Tick }]);
    }

    /// <summary>
    /// The nearest base owns its footprint. Blend adjacent banks where they run into one another.
    /// </summary>
    float? Sample(HubGround ground, Vector2 at)
    {
        if (!_strips.TryGetValue(Strip(at.Y), out var row)) return null;

        float nearest = Shoulder, second = Shoulder, floor = 0, neighbour = 0, bank = Shoulder;
        foreach (var lot in row)
        {
            if (at.X < lot.Min.X || at.X > lot.Max.X || at.Y < lot.Min.Y || at.Y > lot.Max.Y) continue;

            float gap = NavGeometry.DistanceOutsideConvex(lot.Hull, at);
            if (gap >= second || gap >= lot.Bank) continue;
            if (gap < nearest)
            {
                second = nearest;
                neighbour = floor;
                nearest = gap;
                bank = lot.Bank;
                floor = lot.At.Y;
            }
            else
            {
                second = gap;
                neighbour = lot.At.Y;
            }
        }

        if (nearest >= bank) return null;

        float before = ground.Height(at);
        float after = Math.Clamp(before, floor - Deep, floor - Shallow);

        // Blend the shoulders between two lots without softening either footprint.
        if (second < Shoulder && nearest > Rim)
        {
            float other = Math.Clamp(before, neighbour - Deep, neighbour - Shallow);
            float share = (nearest - Rim) / (nearest + second - 2 * Rim);
            after = float.Lerp(after, other, HubGround.Ease(share));
        }

        if (before == after) return null;

        float weight = HubGround.Ease((bank - nearest) / (bank - Rim));
        return float.Lerp(before, after, weight);
    }
}
