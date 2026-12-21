using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.Gameplay.Construction;
using Meitou.Simulation;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Items;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Movement;
using static Meitou.Tests.Bodies.BodyFixtures;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Construction that has not reached its target: failed door repairs release the engineer, and waiting workers play no work clip.
/// </summary>
public class ConstructionWorkTests
{
    /// <summary>
    /// A repair path that fails outright or ends short ignores the door and lets the engineer select another site. A reachable door still repairs.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_engineer_leaves_a_door_its_path_cannot_reach(bool partial)
    {
        using var rig = new Rig(movement: true, blocked: true, partial);
        rig.Start(CharacterTask.Build, door: true);
        for (int i = 0; i < 300 && !rig.Cold.IsUnreachable(rig.Door.Id, rig.World.Tick); i++) rig.World.RunTick();

        Assert.True(rig.Cold.IsUnreachable(rig.Door.Id, rig.World.Tick));
        Assert.Null(rig.Cold.BuildSite);
        Assert.Equal(0.3f, rig.Door.DoorProgress);

        var next = rig.Construction.EngineerWork(rig.World, rig.Builder.Slot);
        Assert.NotNull(next);
        Assert.Equal(rig.Site.Id, next.Value.Id);
        float before = rig.Site.Progress;
        rig.Do(() => rig.Construction.StartBuilding(rig.World, rig.Builder.Slot, next.Value, 0));
        rig.World.RunTicks(300);

        Assert.True(rig.Site.Progress > before);

        using var reachable = new Rig(movement: true);
        reachable.Start(CharacterTask.Build, door: true);
        reachable.World.RunTicks(300);

        Assert.False(reachable.Cold.IsUnreachable(reachable.Door.Id, reachable.World.Tick));
        Assert.True(reachable.Door.DoorProgress > 0.3f);
    }

    /// <summary>
    /// An obedient slave (<c>SlaveState == 1</c> with a valid <c>SlaveOwner</c>) picks its master's incomplete build sites and damaged doors in
    /// <see cref="ConstructionSystem.EngineerWork"/>, while an escaping or freed slave (<c>SlaveState != 1</c>) does not.
    /// </summary>
    [Fact]
    public void Obedient_slave_picks_masters_build_site_in_EngineerWork()
    {
        using var rig = new Rig(movement: false);
        int masterFaction = rig.Site.Owner;
        rig.Cold.Faction = masterFaction + 5;

        // Different faction, not a slave: cannot pick master's site.
        Assert.Null(rig.Construction.EngineerWork(rig.World, rig.Builder.Slot));

        // Obedient slave of masterFaction: picks master's site (or damaged door).
        rig.Cold.SlaveState = 1;
        rig.Cold.SlaveOwner = masterFaction;
        var pick = rig.Construction.EngineerWork(rig.World, rig.Builder.Slot);
        Assert.NotNull(pick);
        Assert.True(pick.Value.Id == rig.Site.Id || pick.Value.Id == rig.Door.Id);

        // Escaping slave (SlaveState 2) or obedient slave with no valid owner (-1) does not build for the master.
        rig.Cold.SlaveState = 2;
        Assert.Null(rig.Construction.EngineerWork(rig.World, rig.Builder.Slot));
        rig.Cold.SlaveState = 1;
        rig.Cold.SlaveOwner = -1;
        Assert.Null(rig.Construction.EngineerWork(rig.World, rig.Builder.Slot));
    }

    /// <summary>
    /// A stationary builder awaiting its path stays idle; arrival plays the work clip, and moving away drops it again. Includes door repairs,
    /// material delivery and dismantling so every construction work path supplies the animation's arrival condition.
    /// </summary>
    [Theory]
    [InlineData(CharacterTask.Build, false, "medic")]
    [InlineData(CharacterTask.Build, true, "medic")]
    [InlineData(CharacterTask.DeliverMaterials, false, "medic")]
    [InlineData(CharacterTask.Dismantle, false, "stonemine")]
    public void Work_clips_wait_until_the_builder_reaches_the_target(CharacterTask task, bool door, string clip)
    {
        using var rig = new Rig(movement: false);
        rig.Start(task, door);
        rig.World.RunTicks(3);

        Assert.NotEqual(rig.Library.IndexOf(clip), rig.Cold.Animation!.HeldIndex);

        var target = door ? rig.Door.Position : rig.Site.Position;
        rig.World.Characters.Place(rig.Builder.Slot, target, 0, task);
        rig.World.RunTicks(3);

        Assert.Equal(rig.Library.IndexOf(clip), rig.Cold.Animation.HeldIndex);

        rig.World.Characters.Place(rig.Builder.Slot, target + new Vector3(-300, 0, 0), 0, task);
        rig.World.RunTicks(3);

        Assert.NotEqual(rig.Library.IndexOf(clip), rig.Cold.Animation.HeldIndex);
    }

    [Fact]
    public void Coalition_mates_and_allies_can_repair_each_others_gates_while_neutrals_cannot()
    {
        using var rig = new Rig(movement: true);
        int ownerFaction = rig.World.Player.Faction;
        var relations = FactionRelations.Build(Enumerable.Range(0, ownerFaction + 1)
            .Select(i => new FactionData { Id = $"f{i}", Name = $"f{i}" }).ToArray());
        relations.PlayerFaction = ownerFaction;
        int otherFaction = relations.AddClan("ally", "Ally");
        rig.World.Players.Relations = relations;
        var allyClan = rig.World.Players.AddFaction(otherFaction);
        var allySeat = rig.World.Players.AddSeat(allyClan);
        var allyBuilder = rig.World.Characters.Spawn(
            new CharacterHot { Position = rig.Door.Position + new Vector3(5, 0, 0), Health = 100, MaxSpeed = 90, WalkSpeed = 90, Mode = SpeedMode.Free },
            new CharacterCold
            {
                Name = "AllyEngineer", Race = Human, Medical = MedicalState.Create(Human, 50),
                Stats = new CharacterStats(), Inventory = new Inventory(), IsPlayer = true, Faction = otherFaction,
            }, 0);

        rig.Door.DoorBroken = true;
        rig.Door.DoorProgress = 0;

        // Neutral human clan is refused.
        rig.World.Commands.Enqueue(new BuildOrder([allyBuilder], rig.Door.Id) { Tick = rig.World.Tick, Seat = allySeat.Id });
        rig.World.RunTicks(5);
        Assert.True(rig.Door.DoorBroken);
        Assert.Equal(0, rig.Door.DoorProgress);
        Assert.Null(rig.Construction.EngineerWork(rig.World, allyBuilder.Slot));

        // Coalition mate can repair the broken gate and Engineer picks it up.
        relations.SetCoalitions(new Dictionary<int, int> { [ownerFaction] = 1, [otherFaction] = 1 });
        Assert.Equal(rig.Door.Id, rig.Construction.EngineerWork(rig.World, allyBuilder.Slot)?.Id);
        rig.World.Commands.Enqueue(new BuildOrder([allyBuilder], rig.Door.Id) { Tick = rig.World.Tick, Seat = allySeat.Id });
        rig.World.RunTicks(20);
        Assert.False(rig.Door.DoorBroken);
        Assert.True(rig.Door.DoorProgress > 0);

        // Leaving coalition and forming a permanent alliance treaty still permits repair.
        relations.ClearCoalitions();
        rig.Door.DoorProgress = 0.4f;
        relations.SetTreaty(ownerFaction, otherFaction, FactionTreaty.Allied);
        rig.World.Commands.Enqueue(new BuildOrder([allyBuilder], rig.Door.Id) { Tick = rig.World.Tick, Seat = allySeat.Id });
        rig.World.RunTicks(20);
        Assert.True(rig.Door.DoorProgress > 0.4f);

        // Ending the alliance drops an in-flight repair order cleanly.
        rig.Door.DoorProgress = 0.2f;
        rig.World.Commands.Enqueue(new BuildOrder([allyBuilder], rig.Door.Id) { Tick = rig.World.Tick, Seat = allySeat.Id });
        rig.World.RunTicks(2);
        relations.SetTreaty(ownerFaction, otherFaction, FactionTreaty.Neutral);
        float before = rig.Door.DoorProgress;
        rig.World.RunTicks(10);
        Assert.Equal(before, rig.Door.DoorProgress);
        Assert.Empty(rig.World.Characters.Cold(allyBuilder.Slot)!.OrderQueue);

        // Damaged complete allied building is picked by Engineer, dropped if alliance ends mid-repair, and skipped while ally is offline/frozen.
        rig.Door.DoorBroken = false;
        rig.Door.DoorProgress = 1f;
        rig.Site.Complete = true;
        rig.Site.Progress = 50;
        rig.Site.Target = 100;
        rig.World.Characters.Place(allyBuilder.Slot, rig.Site.Position + new Vector3(10, 0, 0), 0, CharacterTask.Idle);
        relations.SetTreaty(ownerFaction, otherFaction, FactionTreaty.Allied);
        Assert.Equal(rig.Site.Id, rig.Construction.EngineerWork(rig.World, allyBuilder.Slot)?.Id);

        rig.World.Commands.Enqueue(new BuildOrder([allyBuilder], rig.Site.Id) { Tick = rig.World.Tick, Seat = allySeat.Id });
        rig.World.RunTicks(10);
        float repaired = rig.Site.Progress;
        Assert.True(repaired > 50);

        relations.SetTreaty(ownerFaction, otherFaction, FactionTreaty.Neutral);
        rig.World.RunTicks(10);
        Assert.Equal(repaired, rig.Site.Progress);
        Assert.Empty(rig.World.Characters.Cold(allyBuilder.Slot)!.OrderQueue);

        // An offline/frozen ally is skipped by EngineerPick so the online engineer does not stall on frozen doors or buildings.
        using var frozenRig = new Rig(movement: true, server: new ServerScaling { FreezeOffline = true });
        int frozenOwner = frozenRig.World.Player.Faction;
        var frozenRel = FactionRelations.Build(Enumerable.Range(0, frozenOwner + 1)
            .Select(i => new FactionData { Id = $"f{i}", Name = $"f{i}" }).ToArray());
        frozenRel.PlayerFaction = frozenOwner;
        int frozenAllyFaction = frozenRel.AddClan("ally", "Ally");
        frozenRig.World.Players.Relations = frozenRel;
        var frozenAllyClan = frozenRig.World.Players.AddFaction(frozenAllyFaction);
        frozenRig.World.Players.AddSeat(frozenAllyClan);
        frozenRel.SetTreaty(frozenOwner, frozenAllyFaction, FactionTreaty.Allied);
        var frozenAllyBuilder = frozenRig.World.Characters.Spawn(
            new CharacterHot { Position = frozenRig.Door.Position + new Vector3(10, 0, 0), Health = 100, MaxSpeed = 90, WalkSpeed = 90, Mode = SpeedMode.Free },
            new CharacterCold
            {
                Name = "OnlineEngineer", Race = Human, Medical = MedicalState.Create(Human, 50),
                Stats = new CharacterStats(), Inventory = new Inventory(), IsPlayer = true, Faction = frozenAllyFaction,
            }, 0);
        frozenRig.Door.DoorBroken = true;
        frozenRig.Door.DoorProgress = 0;
        frozenRig.Site.Complete = true;
        frozenRig.Site.Progress = 50;
        frozenRig.Site.Target = 100;
        frozenRig.World.RunTick();
        Assert.Null(frozenRig.Construction.EngineerWork(frozenRig.World, frozenAllyBuilder.Slot));
    }

    /// <summary>
    /// Flat ground whose door goal is either reachable, refused, or answered by a path ending 100 units before it.
    /// </summary>
    sealed class RepairWalk(bool blocked, bool partial) : IWalkability
    {
        /// <summary>
        /// Every point is on the same flat floor.
        /// </summary>
        public float GroundHeight(float x, float z) => 150;

        /// <summary>
        /// The goal itself has a floor even when its path is disconnected.
        /// </summary>
        public bool IsWalkable(float x, float z) => true;

        /// <summary>
        /// Only the door at X 2000 is cut off; the fallback work site at X 1500 remains reachable.
        /// </summary>
        public PathResult FindPath(Vector3 from, Vector3 to) => !blocked || to.X < 1950
            ? new([from, to])
            : partial ? new([from, to with { X = 1900 }]) : PathResult.ShutOff;
    }

    /// <summary>
    /// One engineer, a damaged door and a supplied building site; omitting movement leaves a requested path pending for the animation check.
    /// </summary>
    sealed class Rig : IDisposable, ITickSystem
    {
        /// <summary>
        /// The task start queued for the next tick's input phase.
        /// </summary>
        Action? _input;

        /// <summary>
        /// The simulation under test.
        /// </summary>
        public SimWorld World { get; }

        /// <summary>
        /// The construction task owner and engineer target finder.
        /// </summary>
        public ConstructionSystem Construction { get; }

        /// <summary>
        /// The engineer whose work is inspected.
        /// </summary>
        public CharacterId Builder { get; }

        /// <summary>
        /// The engineer's task and animation state.
        /// </summary>
        public CharacterCold Cold => World.Characters.Cold(Builder.Slot)!;

        /// <summary>
        /// The damaged door of the synthetic town house.
        /// </summary>
        public Fixture Door { get; }

        /// <summary>
        /// A separate site the engineer can work when it gives up the door.
        /// </summary>
        public BuildSite Site { get; }

        /// <summary>
        /// Minimal idle and work clips, independent of installed assets and rendering backend.
        /// </summary>
        public AnimationLibrary Library { get; } = new([Clip("stand 1", idle: true), Clip("medic"), Clip("stonemine")]);

        /// <summary>
        /// A whole-body clip with the same name as its lookup key.
        /// </summary>
        static AnimationDefinition Clip(string name, bool idle = false) => new()
        {
            Id = name, Name = name, Clip = name, Area = AnimationArea.All, PlaySpeed = 1, Loop = true, Idle = idle,
            IdleChance = 100, IdleTimeMin = 10, IdleTimeMax = 40, WeaponRight = 0, WeaponLeft = 0,
        };

        /// <summary>
        /// Registers actual fixtures and construction tasks; the paths run synchronously when movement is present.
        /// </summary>
        public Rig(bool movement, bool blocked = false, bool partial = false, ServerScaling? server = null)
        {
            var material = SyntheticTown.Rec(BuildingBuildData.BuildingMaterialsItem, FcsRecordType.Item, "Building Materials");
            var building = SyntheticTown.Rec("work-site", FcsRecordType.Building, "Work site");
            building.Ints["build materials"] = 100;
            building.Floats["build speed mult"] = 1;
            var door = SyntheticTown.Rec("51-a", FcsRecordType.Building, "Door");
            door.Ints["build materials"] = 100;
            door.Floats["build speed mult"] = 1;
            var data = ArrestTests.Town([material, building, door]);
            var constants = BaseGame with { BuildSpeed = 6 };
            var items = new ItemFactory(data.Db, constants);
            Construction = new ConstructionSystem(data.Db, constants, BodyOptions.Default, items, [], "204-gamedata.base");
            var walk = new RepairWalk(blocked, partial);
            var systems = new List<ITickSystem> { this, Construction, new AnimationSystem(Library, new AnimationLengths()) };
            if (movement) systems.Insert(0, new MovementSystem(new PathService(walk, true)));
            World = new SimWorld(new WorldSettings { Seed = 4, Threads = 1, PublishSnapshots = false, Server = server }, walk, systems);
            World.Player.Faction = data.PlayerFaction;
            World.Fixtures.RegisterSite(World, data, 0);
            Door = World.Fixtures.Find("0.0:house#0")!;
            Door.Owner = data.PlayerFaction;
            Door.DoorProgress = 0.3f;
            World.Buildings.Add(new BuildSite { Id = Door.Building, Record = "52-a", Position = Door.Position,
                Owner = data.PlayerFaction, Complete = true, Materials = [] });
            Site = new BuildSite { Id = "work", Record = building.StringId, Position = new(1500, 150, 2400),
                Owner = data.PlayerFaction, Target = 100, Progress = 10, Rate = 0.1f,
                Materials = [new MaterialSlot(material.StringId, 100) { Delivered = 100 }] };
            World.Buildings.Add(Site);
            var inventory = new Inventory();
            inventory.Add(items.Create(material.StringId, 1)!);
            Builder = World.Characters.Spawn(new CharacterHot { Position = new(1800, 150, 2400), Health = 100,
                MaxSpeed = 90, WalkSpeed = 90, Mode = SpeedMode.Free },
                new CharacterCold { Name = "Engineer", Race = Human, Medical = MedicalState.Create(Human, 50),
                    Stats = new CharacterStats(), Inventory = inventory, IsPlayer = true, Faction = data.PlayerFaction }, 0);
        }

        /// <summary>
        /// Starts a real construction task, giving delivery an outstanding material and dismantling a complete site.
        /// </summary>
        public void Start(CharacterTask task, bool door)
        {
            if (task == CharacterTask.DeliverMaterials) Site.Materials[0].Delivered = 0;
            if (task == CharacterTask.Dismantle) Site.Complete = true;

            var request = new TaskRequest(task, TaskType.Build, TaskSource.Job) { Site = door ? Door.Id : Site.Id };
            Do(() => Assert.Equal(StartResult.Started, TaskStart.Start(World, Builder.Slot, request)));
        }

        /// <summary>
        /// Executes a task start during inputs, after the character table has begun its tick.
        /// </summary>
        public void Do(Action action)
        {
            _input = action;
            World.RunTick();
        }

        /// <summary>
        /// Consumes the queued task start once.
        /// </summary>
        public void Inputs(SimWorld world, IReadOnlyList<SimCommand> commands)
        {
            var action = _input;
            _input = null;
            action?.Invoke();
        }

        /// <summary>
        /// Releases the simulation and its path service.
        /// </summary>
        public void Dispose() => World.Dispose();
    }
}
