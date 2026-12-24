using System.Numerics;
using Meitou.Data;
using Meitou.Data.Save;
using Meitou.Data.World;
using Meitou.Game.Building;
using Meitou.Game.Rendering.Objects;

namespace Meitou.Game.Editor;

/// <summary>
/// The level editor's "Fix stuff" (docs/game/level-editor.md "Fix stuff"): in the loaded zones, lights and turrets beside a mount node take its
/// place, buildings standing twice in one place lose one, and the state of a building in or on another gets the floor it stands on and whether it is
/// outside, and so does the furniture of their layouts. The rules are <see cref="LevelFixes"/>'; a repair is an edit like any other (the world, the game save, Save Mod).
/// </summary>
sealed class LevelEditorFixes(GameHost host, LevelEditorHost editor)
{
    #region Running

    /// <summary>
    /// Repairs the loaded zones and returns the message to show.
    /// </summary>
    internal string Run()
    {
        if (host.Scene.Objects is not { } objects || host.Scene.Database is null) return LevelFixes.Report(0, 0, 0);

        editor.LevelEditsFollowWorld();
        int snapped = SnapMounted(objects);
        int deleted = DeleteDuplicates(objects);
        int states = FixStates(objects) + Loaded(objects).Sum(b => editor.Layouts.FixStates(b.Key));
        Console.WriteLine($"level     fix stuff: {snapped} snapped, {deleted} duplicates deleted, {states} states fixed");
        return LevelFixes.Report(snapped, deleted, states);
    }

    /// <summary>
    /// The level data's buildings in the loaded zones, where they stand now.
    /// </summary>
    List<BuildingPlacement> Loaded(WorldObjects objects)
    {
        var active = host.LocalWorld?.LoadedZones ?? [];
        return [.. objects.Levels.Buildings().Where(b => b.Position != Vector3.Zero && active.Contains(b.Zone))];
    }

    /// <summary>
    /// A placement's absolute position.
    /// </summary>
    Vector3 WorldPosition(BuildingPlacement b) =>
        b.Position with { Y = b.WorldY ?? b.Position.Y + host.ActiveGround(b.Position.X, b.Position.Z) };

    #endregion

    #region Snapping and duplicates

    /// <summary>
    /// How far a host's origin may stand from a light or turret for its nodes to be looked at (engine choice: well past the largest building's
    /// reach; the original looks through every node of the loaded zones).
    /// </summary>
    const float HostReach = 1500;

    /// <summary>
    /// Stands every light and turret beside its mount node on it; how many moved.
    /// </summary>
    int SnapMounted(WorldObjects objects)
    {
        var buildings = Loaded(objects);
        var hosts = buildings.Select(b => (At: WorldPosition(b), Nodes: NodesOf(b))).Where(h => h.Nodes.Count > 0).ToList();
        int snapped = 0;
        foreach (var b in buildings)
        {
            if (LevelFixes.NodeTypeOf(FunctionOf(b.BuildingId)) is not { } type) continue;

            var at = WorldPosition(b);
            var near = hosts.Where(h => Vector3.DistanceSquared(h.At, at) < HostReach * HostReach).SelectMany(h => h.Nodes);
            if (LevelFixes.Snap(type, at, b.Rotation, near) is not { } place) continue;
            if (editor.Moves.Move(b.Key, place.Position, place.Rotation) is not null) snapped++;
        }

        return snapped;
    }

    /// <summary>
    /// The mount nodes of a placed building, in the world.
    /// </summary>
    List<FixNode> NodesOf(BuildingPlacement b)
    {
        var nodes = new List<FixNode>();
        if (host.Player.Build.Services?.Placement is not { } placement) return nodes;

        var at = WorldPosition(b);
        var turn = Quaternion.Normalize(b.Rotation);
        foreach (var node in placement.SnapNodesOf(b.BuildingId))
        {
            if (placement.NodeTypeOf(node.Record) is not { } type) continue;

            nodes.Add(new FixNode(type, at + Vector3.Transform(node.Position, turn), Quaternion.Normalize(turn * node.Rotation)));
        }

        return nodes;
    }

    /// <summary>
    /// The <c>function</c> of a BUILDING's functionality, null without one.
    /// </summary>
    int? FunctionOf(string building)
    {
        if (host.Scene.Database is not { } db || db.Find(building)?.GetReferences("functionality") is not { Count: > 0 } functionality) return null;

        return db.Find(functionality[0].TargetStringId)?.GetInt("function");
    }

    /// <summary>
    /// Clears one of each two buildings of one record at one place; how many went.
    /// </summary>
    int DeleteDuplicates(WorldObjects objects)
    {
        var buildings = Loaded(objects)
            .Select(b => new FixBuilding(b.Key, b.BuildingId, b.Zone, WorldPosition(b), b.Rotation, b.ContainerId is not null && IsFurniture(b)));
        return LevelFixes.Duplicates(buildings).Count(key => editor.LevelClear(key));
    }

    /// <summary>
    /// Whether a building's record is interior furniture.
    /// </summary>
    bool IsFurniture(BuildingPlacement b) => host.Scene.Database?.Find(b.BuildingId)?.GetBool("is interior furniture") == true;

    #endregion

    #region States

    /// <summary>
    /// Bit 0 of a state's <c>flags</c>: the building stands outside.
    /// </summary>
    const int OutsideFlag = 1;

    /// <summary>
    /// How far over its foot furniture is looked for in a house: a piece stands on the floor, the edge of the indoor volume (engine choice).
    /// </summary>
    const float FootLift = 1;

    /// <summary>
    /// Gives each building in or on another the floor it stands on and its outside flag, and furniture that names no house the one it stands in; how
    /// many had another. One whose house's interior is not loaded is left as it is.
    /// </summary>
    int FixStates(WorldObjects objects)
    {
        int fixedStates = 0;
        foreach (var b in Loaded(objects))
        {
            if (b.StateId is not { } stateId || b.StateIn(objects.Levels) is not { } state) continue;

            var before = new StateRepair(state.GetInt("floornum"), FlagsOf(state));
            if (b.ContainerId is null && IsFurniture(b))
            {
                if (!GiveHouse(objects, b, stateId, before)) continue;
            }
            else
            {
                if (Repaired(b, state, before) is not { } now || now == before) continue;

                Repair(objects, new FixedState(b.Key, b.Zone, stateId, before, now), b.ContainerId);
            }

            fixedStates++;
        }

        return fixedStates;
    }

    /// <summary>
    /// The floor and flags a building in or on another ought to have: a mounted one (a light, a turret) is outside, its floor kept; furniture stands
    /// on the floor under it, and is outside when nothing of the house is over it. Null for a building on its own, and when the house's interior is
    /// not loaded.
    /// </summary>
    StateRepair? Repaired(BuildingPlacement b, GameRecord state, StateRepair before)
    {
        if (TownBuildingBuilder.NamesBuilding(state, "mounted")) return before with { Flags = before.Flags | OutsideFlag };
        if (b.ContainerId is not { } container || host.ObjectSpace?.InteriorFor(container, ruins: true) is not { KnowsCover: true } room) return null;

        return InRoom(room, WorldPosition(b), host.Scene.Database?.Find(b.BuildingId), before);
    }

    /// <summary>
    /// The floor and flags of furniture at <paramref name="at"/> in <paramref name="room"/>, in place of the ones in <paramref name="before"/>: the
    /// floor a ray from 10 above it meets, from 10 below it for a piece that hangs from the ceiling, its own when the ray meets none. A sign has a
    /// rule of its own (<see cref="OfSign"/>).
    /// </summary>
    internal static StateRepair InRoom(InteriorVolume room, Vector3 at, GameRecord? record, StateRepair before)
    {
        if (record?.GetBool("is sign") == true) return OfSign(room, at, before);

        bool hangs = record?.GetBool("ceiling placement") == true;
        var foot = hangs ? at - new Vector3(0, 2 * FloorSurfaces.RayStart, 0) : at;   // the ray starts RayStart over the foot

        int floor = room.SurfaceUnder(foot)?.Floor ?? before.Floor;
        return new(floor, room.MeetsAbove(at) ? before.Flags & ~OutsideFlag : before.Flags | OutsideFlag);
    }

    /// <summary>
    /// The floor and flags of a sign: it hangs on a wall, so the ray goes down the house's own axis from the sign's height, and a floor over the
    /// first counts one more. It is always outside.
    /// </summary>
    static StateRepair OfSign(InteriorVolume room, Vector3 at, StateRepair before)
    {
        var house = room.Node.Translation;
        var up = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitY, room.Node));
        var start = house + up * Vector3.Dot(at - house, up);

        int floor = before.Floor;
        if (room.SurfaceUnder(start - new Vector3(0, FloorSurfaces.RayStart, 0)) is { } under) floor = under.Floor > 0 ? under.Floor + 1 : under.Floor;

        return new(floor, before.Flags | OutsideFlag);
    }

    /// <summary>
    /// Puts furniture that names no house into the one it stands in: its height counts from that house from now on. False when it stands in none
    /// (or in one whose state has no handle to name it by).
    /// </summary>
    bool GiveHouse(WorldObjects objects, BuildingPlacement b, string stateId, StateRepair before)
    {
        var at = WorldPosition(b);
        if (host.ObjectSpace?.InteriorAt(at + new Vector3(0, FootLift, 0)) is not { KnowsCover: true } room) return false;
        if (editor.LevelBuildingsByKey(objects).GetValueOrDefault(room.PlacementId) is not { } house || house.Zone != b.Zone) return false;
        if (house.StateIn(objects.Levels) is not { } houseState || !houseState.Ints.ContainsKey("handleI")) return false;

        var now = InRoom(room, at, host.Scene.Database?.Find(b.BuildingId), before) with { House = HandleOf(houseState) };
        Repair(objects, new FixedState(b.Key, b.Zone, stateId, before with { House = Hand.Null }, now), house.Key);

        float houseY = WorldPosition(house).Y;
        editor.Moves.StandInHouse(b.Key, houseY, at.Y - houseY);
        return true;
    }

    /// <summary>
    /// The handle a building's state gives itself.
    /// </summary>
    static Hand HandleOf(GameRecord state) => new(state.GetInt("handleTYPE"), state.GetInt("handleC"), state.GetInt("handleCS"),
        state.GetInt("handleI"), state.GetInt("handleS"));

    /// <summary>
    /// A state's <c>flags</c>, with the older <c>is outside</c> read into them when it has none.
    /// </summary>
    static int FlagsOf(GameRecord state) =>
        state.Ints.TryGetValue("flags", out int flags) ? flags : BuildingLayouts.IsOutside(state) ? OutsideFlag : 0;

    /// <summary>
    /// Notes a repair among the edits and puts it into the running world: the level data, and the renderer's laying out of the building.
    /// </summary>
    void Repair(WorldObjects objects, FixedState repair, string? house)
    {
        editor.LevelEdits.FixState(repair);
        PutState(objects, repair, repair.Now, house);
        if (editor.LevelBuildingsByKey(objects).TryGetValue(repair.Key, out var placement)) host.ObjectSpace?.AddRuntime(placement);
    }

    /// <summary>
    /// Puts a state's floor, flags and house into the level data.
    /// </summary>
    static void PutState(WorldObjects objects, FixedState repair, StateRepair state, string? house)
    {
        objects.Levels.ApplyEdit(repair.Zone, LevelEdits.StateFile(repair.StateId, state), LevelEdits.ModName);
        objects.Levels.StandIn(repair.Key, house is null ? null : (house, state.Floor));
    }

    #endregion

    #region World change

    /// <summary>
    /// A world replaced: the repaired states are taken back out of the level data, which outlives the world.
    /// </summary>
    internal void Forget(WorldObjects objects)
    {
        foreach (var repair in editor.LevelEdits.FixedStates.ToList())
        {
            string? house = repair.Before.House is null ? editor.LevelBuildingsByKey(objects).GetValueOrDefault(repair.Key)?.ContainerId : null;
            PutState(objects, repair, repair.Before, house);
        }
    }

    /// <summary>
    /// The states a game save repaired in <paramref name="zone"/>, applied to the world just loaded (its moves are applied already).
    /// </summary>
    internal void Replay(WorldObjects objects, ZoneCoordinate zone, byte[] bytes)
    {
        var states = LevelEdits.ReadFixedStates(bytes);
        if (states.Count == 0) return;

        var buildings = objects.Levels.Buildings().Where(b => b.Zone == zone && b.StateId is not null)
            .GroupBy(b => b.StateId!, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        foreach (var (stateId, now) in states)
        {
            if (!buildings.TryGetValue(stateId, out var b) || b.StateIn(objects.Levels) is not { } state) continue;

            var before = new StateRepair(state.GetInt("floornum"), FlagsOf(state), now.House is null ? null : Hand.Null);
            var house = now.House is { } hand ? buildings.Values.FirstOrDefault(h => h.StateIn(objects.Levels) is { } s && HandleOf(s) == hand) : null;
            Repair(objects, new FixedState(b.Key, zone, stateId, before, now), house?.Key ?? b.ContainerId);
            if (house is not null) editor.Moves.StandInHouse(b.Key, WorldPosition(house).Y, b.Position.Y);
        }
    }

    #endregion
}
