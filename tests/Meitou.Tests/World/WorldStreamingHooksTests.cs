using System.Buffers.Binary;
using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.Save;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Ground;
using Meitou.Simulation.Items;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Production;
using Meitou.Simulation.Saving;
using Meitou.Tests.Simulation;
using static Meitou.Tests.Gameplay.EconomyTests;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.World;

/// <summary>
/// Covers <see cref="MapKind.Clear"/>, virtual zone origin persistence, <see cref="BuildSite.Hibernated"/>,
/// <see cref="OrderQueue.ShiftPoints"/>, and <see cref="WorldShift.ShiftCoordinates"/>.
/// </summary>
public sealed class WorldStreamingHooksTests
{
    [Fact]
    public void Clear_patches_validate_compose_by_bitwise_or_and_keep_empty_hash_unchanged()
    {
        var baseMaps = new WorldMaps();
        var baseHash = new StateHasher();
        baseMaps.Hash(ref baseHash);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new MapPatch(MapKind.Clear, "bad", 0, 0, 1, 1, [4u]));

        var zone = new ZoneCoordinate(32, 32);
        baseMaps.Take([new SetMapPatch(new MapPatch(MapKind.Clear, "mod_a", 32, 32, 1, 1, [MapPatch.ClearFeatures])) { Tick = 0 }]);
        Assert.True(baseMaps.Patches.ClearsFeatures(zone));
        Assert.False(baseMaps.Patches.ClearsBuildings(zone));

        baseMaps.Take([new SetMapPatch(new MapPatch(MapKind.Clear, "mod_b", 32, 32, 1, 1, [MapPatch.ClearBuildings])) { Tick = 0 }]);
        Assert.Equal(MapPatch.ClearAll, baseMaps.Patches.ClearAt(32, 32));
        Assert.True(baseMaps.Patches.ClearsFeatures(zone));
        Assert.True(baseMaps.Patches.ClearsBuildings(zone));

        baseMaps.Take([new RemoveMapPatch(MapKind.Clear, "mod_a") { Tick = 0 }]);
        Assert.False(baseMaps.Patches.ClearsFeatures(zone));
        Assert.True(baseMaps.Patches.ClearsBuildings(zone));

        baseMaps.Take([new RemoveMapPatch(MapKind.Clear, "mod_b") { Tick = 0 }]);
        Assert.Equal(MapPatch.ClearNone, baseMaps.Patches.ClearAt(32, 32));
        Assert.True(baseMaps.Patches.IsEmpty);

        var restoredHash = new StateHasher();
        baseMaps.Hash(ref restoredHash);
        Assert.Equal(baseHash.Value, restoredHash.Value);
    }

    [Fact]
    public void SaveMapPatches_writes_format_1_without_clear_or_origin_and_format_2_round_trips_both()
    {
        Assert.Null(SaveMapPatches.Write(GroundMaps.Empty));

        var areaOnly = GroundMaps.Empty.With(
            MapPatches.Empty(MapKind.Area).With(new MapPatch(MapKind.Area, "a", 10, 12, 1, 1, [0x001122u])));
        byte[]? v1Bytes = SaveMapPatches.Write(areaOnly);
        Assert.NotNull(v1Bytes);
        Assert.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(v1Bytes.AsSpan(4)));

        var v1Loaded = SaveMapPatches.Read(v1Bytes);
        Assert.NotNull(v1Loaded);
        Assert.False(v1Loaded.HasOrigin);
        Assert.True(v1Loaded.Clear.IsEmpty);

        var v2Maps = areaOnly
            .With(MapPatches.Empty(MapKind.Clear).With(new MapPatch(MapKind.Clear, "c", 31, 33, 2, 1,
                [MapPatch.ClearFeatures, MapPatch.ClearAll])))
            .WithOrigin(-7, 19);
        byte[]? v2Bytes = SaveMapPatches.Write(v2Maps);
        Assert.NotNull(v2Bytes);
        Assert.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(v2Bytes.AsSpan(4)));

        var v2Loaded = SaveMapPatches.Read(v2Bytes);
        Assert.NotNull(v2Loaded);
        Assert.Equal(-7, v2Loaded.OriginZoneX);
        Assert.Equal(19, v2Loaded.OriginZoneZ);
        Assert.True(v2Loaded.ClearsFeatures(new ZoneCoordinate(31, 33)));
        Assert.False(v2Loaded.ClearsBuildings(new ZoneCoordinate(31, 33)));
        Assert.True(v2Loaded.ClearsFeatures(new ZoneCoordinate(32, 33)));
        Assert.True(v2Loaded.ClearsBuildings(new ZoneCoordinate(32, 33)));

        var badOrigin = (byte[])v2Bytes.Clone();
        BinaryPrimitives.WriteInt32LittleEndian(badOrigin.AsSpan(badOrigin.Length - 8), 1_000_001);
        Assert.Null(SaveMapPatches.Read(badOrigin));

        var trailing = new byte[v2Bytes.Length + 1];
        v2Bytes.CopyTo(trailing, 0);
        Assert.Null(SaveMapPatches.Read(trailing));
    }

    [Fact]
    public void Hibernated_buildings_hide_outpost_preserve_id_y_parent_and_storage_and_round_trip_save()
    {
        var db = Db(
            Rec("b-house", FcsRecordType.Building),
            Rec("f-box", FcsRecordType.BuildingFunctionality, r => r.Ints["function"] = 13),
            Rec("b-box", FcsRecordType.Building, r =>
            {
                r.References["functionality"] = [new("f-box", 0, 0, 0)];
                r.Bools["has inventory"] = true;
                r.Ints["storage size width"] = 6;
                r.Ints["storage size height"] = 6;
            }),
            Rec("i-meat", FcsRecordType.Item, r =>
            {
                r.Ints["slot width"] = 1;
                r.Ints["slot height"] = 1;
                r.Ints["stackable"] = 10;
            }));
        var data = PopulationData.Create(db, []);
        var production = new ProductionSystem(data);
        using var world = new SimWorld(new WorldSettings { Seed = 7 }, new OpenGroundWalkability((_, _) => 100f), [production]);

        var town = world.Buildings.AddTown(new Vector3(100, 100, 200), 0);
        var house = new BuildSite
        {
            Id = "10-zone32.32-INGAME",
            Record = "b-house",
            Materials = [],
            Position = new Vector3(100, 123.5f, 200),
            Complete = true,
            Owner = 0,
            Town = town.Number,
        };
        var box = new BuildSite
        {
            Id = "11-zone32.32-INGAME",
            Record = "b-box",
            Materials = [],
            Position = new Vector3(102, 124.25f, 201),
            Complete = true,
            Owner = 0,
            Town = town.Number,
            Parent = house.Id,
        };
        world.Buildings.Add(house);
        world.Buildings.Add(box);
        var machine = production.Ensure(world, box);
        Assert.NotNull(machine?.Storage);
        machine.Storage.Add(new ItemInstance { Record = "i-meat", Quantity = 5 });

        Assert.Single(production.OutpostView(world));

        world.Buildings.SetHibernated(world, house, true);
        Assert.False(world.Buildings.IsTownHibernated(town.Number));
        Assert.False(world.Offline.FrozenSite(world, box.Id));
        Assert.Single(production.OutpostView(world));

        world.Buildings.SetHibernated(world, box, true);
        Assert.True(world.Buildings.IsTownHibernated(town.Number));
        Assert.True(world.Offline.FrozenSite(world, box.Id));
        Assert.Empty(production.OutpostView(world));
        Assert.Single(world.Buildings.Towns);

        var houseState = Rec("state-h", FcsRecordType.GamestateBuilding);
        var boxState = Rec("state-b", FcsRecordType.GamestateBuilding);
        BuildingSave.WriteSiteKeys(houseState, house, "player", Hand.Null, Hand.Null);
        BuildingSave.WriteSiteKeys(boxState, box, "player", Hand.Null, Hand.Null);
        Assert.True(houseState.Bools.GetValueOrDefault(BuildingSave.HibernatedKey));
        Assert.Equal(123.5f, houseState.Floats[BuildingSave.HibernatedYKey]);
        Assert.True(boxState.Bools.GetValueOrDefault(BuildingSave.HibernatedKey));
        Assert.Equal(124.25f, boxState.Floats[BuildingSave.HibernatedYKey]);

        var restoredHouse = BuildingSave.SiteFrom(house.Id, db.Find(house.Record)!, new Vector3(100, 0, 200), house.Rotation, houseState, 0,
            new BuildingSave.SiteLinks(null, null, town.Number, null, false));
        var restoredBox = BuildingSave.SiteFrom(box.Id, db.Find(box.Record)!, new Vector3(102, 0, 201), box.Rotation, boxState, 0,
            new BuildingSave.SiteLinks(house.Id, null, town.Number, null, false));
        Assert.True(restoredHouse.Hibernated);
        Assert.Equal(house.Id, restoredHouse.Id);
        Assert.Equal(123.5f, restoredHouse.Position.Y);
        Assert.True(restoredBox.Hibernated);
        Assert.Equal(box.Id, restoredBox.Id);
        Assert.Equal(124.25f, restoredBox.Position.Y);
        Assert.Equal(house.Id, restoredBox.Parent);

        var wakePos = new Vector3(4708, 123.5f, 200);
        world.Buildings.SetHibernated(world, house, false, wakePos);
        world.Buildings.SetHibernated(world, box, false, new Vector3(4710, 124.25f, 201));
        Assert.False(world.Buildings.IsTownHibernated(town.Number));
        Assert.False(world.Offline.FrozenSite(world, box.Id));
        Assert.Single(production.OutpostView(world));
        Assert.Equal(wakePos, house.Position);
        Assert.Equal(5, machine.Storage.Items.Sum(i => i.Quantity));

        BuildingSave.WriteSiteKeys(houseState, house, "player", Hand.Null, Hand.Null);
        Assert.False(houseState.Bools.ContainsKey(BuildingSave.HibernatedKey));
        Assert.False(houseState.Floats.ContainsKey(BuildingSave.HibernatedYKey));
    }

    [Fact]
    public void WorldShift_shifts_live_entities_paths_orders_and_items_without_moving_hibernated_sites()
    {
        var db = Db(Rec("b-house", FcsRecordType.Building), Rec("i-rock", FcsRecordType.Item));
        var data = PopulationData.Create(db, []);
        using var world = new SimWorld(new WorldSettings { Seed = 3 }, new OpenGroundWalkability((_, _) => 50f), []);

        var activeTown = world.Buildings.AddTown(new Vector3(100, 50, 200), 0);
        var hibTown = world.Buildings.AddTown(new Vector3(900, 50, 800), 0);
        var activeSite = new BuildSite
        {
            Id = "1-zone32.32-INGAME",
            Record = "b-house",
            Materials = [],
            Position = new Vector3(100, 50, 200),
            Complete = true,
            Owner = 0,
            Town = activeTown.Number,
        };
        var hibSite = new BuildSite
        {
            Id = "2-zone32.32-INGAME",
            Record = "b-house",
            Materials = [],
            Position = new Vector3(900, 50, 800),
            Complete = true,
            Owner = 0,
            Town = hibTown.Number,
        };
        world.Buildings.Add(activeSite);
        world.Buildings.Add(hibSite);
        world.Buildings.SetHibernated(world, hibSite, true);

        var squad = new Squad { Id = world.Squads.NextId(), TemplateId = "t", Faction = 0, HomeCentre = new Vector2(10, 20) };
        squad.PatrolPoint = new Vector2(30, 40);
        world.Squads.Add(squad);

        var cold = new CharacterCold
        {
            Name = "runner",
            Faction = 0,
            IsPlayer = true,
            SquadId = squad.Id,
            Path = [new Vector3(150, 50, 250)],
            PathStart = new Vector3(100, 50, 200),
            PathRequest = 12,
            PathApplied = 4,
            SpliceRequest = 15,
            RoadRoute = [new RoadWaypoint(new Vector3(180, 50, 280), 8f)],
            RoadGoal = new Vector2(300, 400),
            PathGoal = new Vector2(290, 390),
            WalkAnchor = new Vector3(110, 50, 210),
            FollowLast = new Vector3(95, 50, 195),
            SaidLocked = (null!, new Vector3(130, 50, 230)),
            MoveRoute = [4, 5, 6],
        };
        cold.OrderQueue.Add(new OrderEntry(TaskType.MoveCusOrdered, new StubOrderOwner())
        {
            Point = new Vector3(300, 50, 400),
            TaskPoint = new Vector3(300, 50, 400),
            ArrivalGroup = 7,
            RunGroup = 9,
            Seat = 2,
            MoveRoute = [1, 2, 3],
        });
        var who = world.Characters.Spawn(new CharacterHot
        {
            Position = new Vector3(100, 50, 200),
            Goal = new Vector2(300, 400),
            Flags = (ushort)(MoveFlags.HasPath | MoveFlags.Pending),
            Health = 100,
        }, cold, 0);
        squad.Members.Add(who);
        squad.Leader = who;

        var prevOnlyCold = new CharacterCold
        {
            Name = "prev-only",
            Faction = 0,
            RoadGoal = new Vector2(10, 20),
            WalkAnchor = new Vector3(10, 50, 20),
        };
        var prevOnly = world.Characters.Spawn(new CharacterHot
        {
            Position = new Vector3(10, 50, 20),
            Health = 100,
        }, prevOnlyCold, 0);
        world.Characters.Next[prevOnly.Slot].Alive = false;

        world.GroundItems.Drop(new ItemInstance { Record = "i-rock", Quantity = 1 }, new Vector3(120, 50, 220), 0f);
        var delta = new Vector2(-4608f, 0f);

        world.Characters.BeginTick();
        world.Characters.Phase = TablePhase.Inputs;
        try
        {
            WorldShift.ShiftCoordinates(world, delta);
            Assert.Equal(-4508f, world.Characters.PreviousX[who.Slot]);
        }
        finally
        {
            world.Characters.Phase = TablePhase.Outside;
            world.Characters.EndTick();
        }

        Assert.Equal(new Vector3(-4508f, 50f, 200f), activeSite.Position);
        Assert.Equal(new Vector3(-4508f, 50f, 200f), activeTown.Position);
        Assert.Equal(new Vector3(900f, 50f, 800f), hibSite.Position);
        Assert.Equal(new Vector3(900f, 50f, 800f), hibTown.Position);

        Assert.Equal(new Vector3(-4508f, 50f, 200f), world.Characters.Previous[who.Slot].Position);
        Assert.Equal(new Vector2(-4308f, 400f), world.Characters.Previous[who.Slot].Goal);
        Assert.True(((MoveFlags)world.Characters.Previous[who.Slot].Flags).HasFlag(MoveFlags.HasPath));
        Assert.False(((MoveFlags)world.Characters.Previous[who.Slot].Flags).HasFlag(MoveFlags.Pending));
        Assert.Equal(new Vector3(-4458f, 50f, 250f), cold.Path[0]);
        Assert.Equal(new Vector3(-4428f, 50f, 280f), cold.RoadRoute![0].Position);
        Assert.Equal(8f, cold.RoadRoute[0].Width);
        Assert.Equal(new Vector2(-4308f, 400f), cold.RoadGoal);
        Assert.Equal(new Vector2(-4318f, 390f), cold.PathGoal);
        Assert.Equal(new Vector3(-4498f, 50f, 210f), cold.WalkAnchor);
        Assert.Equal(new Vector3(-4513f, 50f, 195f), cold.FollowLast);
        Assert.Equal(new Vector3(-4478f, 50f, 230f), cold.SaidLocked!.Value.Where);
        Assert.Null(cold.MoveRoute);
        Assert.Equal(15, cold.PathApplied);
        Assert.Equal(0, cold.PathRequest);
        Assert.Equal(new Vector3(-4308f, 50f, 400f), cold.OrderQueue.Front!.Point);
        Assert.Equal(7, cold.OrderQueue.Front.ArrivalGroup);
        Assert.Equal(9, cold.OrderQueue.Front.RunGroup);
        Assert.Equal(2, cold.OrderQueue.Front.Seat);
        Assert.Null(cold.OrderQueue.Front.MoveRoute);
        Assert.Equal(new Vector3(-4598f, 50f, 20f), world.Characters.Previous[prevOnly.Slot].Position);
        Assert.Equal(new Vector2(-4598f, 20f), prevOnlyCold.RoadGoal);
        Assert.Equal(new Vector3(-4598f, 50f, 20f), prevOnlyCold.WalkAnchor);
        Assert.Equal(new Vector2(-4598f, 20f), squad.HomeCentre);
        Assert.Equal(new Vector2(-4578f, 40f), squad.PatrolPoint);
        Assert.Single(world.GroundItems.All);
        Assert.Equal(new Vector3(-4488f, 50f, 220f), world.GroundItems.All[0].Position);
    }

    [Fact]
    public void PreparePopulation_completes_when_active_town_is_cleared()
    {
        var data = SyntheticTown.Data(SyntheticTown.Database());
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        var parts = StandardParts.Population | StandardParts.Player | StandardParts.Movement | StandardParts.Body;
        var systems = SyntheticTown.Standard(data, walk, parts, new PopulationSettings { CheckEveryTicks = 1, Background = false });
        using var world = new SimWorld(new WorldSettings { Seed = 13, Threads = 1, PublishSnapshots = false }, walk, systems.Systems);
        try
        {
            var zone = WorldLayout.ZoneOf(SyntheticTown.Centre.X, SyntheticTown.Centre.Z);
            var patch = new MapPatch(MapKind.Clear, "clear_town", zone.X, zone.Y, 1, 1, [MapPatch.ClearBuildings]);
            world.Maps.Take([new SetMapPatch(patch) { Tick = 0 }]);
            world.Commands.Enqueue(new FocusCommand(SyntheticTown.Centre) { Tick = world.Tick });

            bool ready = false;
            for (int i = 0; i < 10 && !ready; i++)
                ready = world.PreparePopulation(SyntheticTown.Centre);

            Assert.True(ready);
            Assert.Equal(SiteStatus.Unloaded, systems.Population!.StatusOf(0));
        }
        finally
        {
            foreach (var s in world.Systems) (s as IDisposable)?.Dispose();
        }
    }

    sealed class StubOrderOwner : IOrderOwner
    {
        public OrderCheck CanRun(SimWorld world, int slot, OrderEntry order) => OrderCheck.Run;
        public void Start(SimWorld world, int slot, OrderEntry order) { }
    }
}
