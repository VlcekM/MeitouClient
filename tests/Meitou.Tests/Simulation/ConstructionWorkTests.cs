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

    /// <summary>
    /// A clan of no coalition and no treaty with the owner cannot repair its broken gate, by order or by the Engineer job.
    /// </summary>
    [Fact]
    public void A_neutral_clan_cannot_repair_a_broken_gate()
    {
        using var rig = new Rig(movement: true);
        var ally = new AlliedClan(rig);
        rig.BreakDoor();

        ally.Repair(rig.Door.Id);
        rig.World.RunTicks(5);

        Assert.True(rig.Door.DoorBroken);
        Assert.Equal(0, rig.Door.DoorProgress);
        Assert.Null(ally.EngineerWork());
    }

    /// <summary>
    /// A mate of the owner's coalition repairs its broken gate, and the Engineer job finds it.
    /// </summary>
    [Fact]
    public void A_coalition_mate_repairs_a_broken_gate()
    {
        using var rig = new Rig(movement: true);
        var ally = new AlliedClan(rig);
        rig.BreakDoor();
        ally.Relations.SetCoalitions(new Dictionary<int, int> { [ally.Owner] = 1, [ally.Faction] = 1 });

        Assert.Equal(rig.Door.Id, ally.EngineerWork()?.Id);

        ally.Repair(rig.Door.Id);
        rig.World.RunTicks(20);

        Assert.False(rig.Door.DoorBroken);
        Assert.True(rig.Door.DoorProgress > 0);
    }

    /// <summary>
    /// A clan allied by treaty repairs the owner's damaged gate; the end of the alliance stops the repair under way and drops the order.
    /// </summary>
    [Fact]
    public void An_ally_repairs_a_gate_until_the_alliance_ends()
    {
        using var rig = new Rig(movement: true);
        var ally = new AlliedClan(rig);
        ally.Relations.SetTreaty(ally.Owner, ally.Faction, FactionTreaty.Allied);
        ally.Repair(rig.Door.Id);
        rig.World.RunTicks(10);
        float before = rig.Door.DoorProgress;
        Assert.True(before is > 0.3f and < 1, $"{before}");

        ally.Relations.SetTreaty(ally.Owner, ally.Faction, FactionTreaty.Neutral);
        rig.World.RunTicks(10);

        Assert.Equal(before, rig.Door.DoorProgress);
        Assert.Empty(ally.Cold.OrderQueue);
    }

    /// <summary>
    /// The Engineer job finds an ally's damaged finished building; the end of the alliance stops that repair as well.
    /// </summary>
    [Fact]
    public void An_ally_repairs_a_damaged_building_until_the_alliance_ends()
    {
        using var rig = new Rig(movement: true);
        var ally = new AlliedClan(rig);
        rig.DamageSite();
        rig.World.Characters.Place(ally.Builder.Slot, rig.Site.Position + new Vector3(10, 0, 0), 0, CharacterTask.Idle);
        ally.Relations.SetTreaty(ally.Owner, ally.Faction, FactionTreaty.Allied);

        Assert.Equal(rig.Site.Id, ally.EngineerWork()?.Id);

        ally.Repair(rig.Site.Id);
        rig.World.RunTicks(10);
        float repaired = rig.Site.Progress;
        Assert.True(repaired is > 50 and < 100, $"{repaired}");

        ally.Relations.SetTreaty(ally.Owner, ally.Faction, FactionTreaty.Neutral);
        rig.World.RunTicks(10);

        Assert.Equal(repaired, rig.Site.Progress);
        Assert.Empty(ally.Cold.OrderQueue);
    }

    /// <summary>
    /// The Engineer job passes over what an offline ally owns while the server freezes it, so that the engineer does not stall there.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_engineer_passes_over_a_frozen_allys_gate_and_building(bool freeze)
    {
        using var rig = new Rig(movement: true, server: new ServerScaling { FreezeOffline = freeze });
        var ally = new AlliedClan(rig);
        ally.Relations.SetTreaty(ally.Owner, ally.Faction, FactionTreaty.Allied);
        rig.BreakDoor();
        rig.DamageSite();
        rig.World.RunTick();

        Assert.Equal(freeze, rig.World.Offline.Frozen(ally.Owner));
        Assert.False(rig.World.Offline.Frozen(ally.Faction));
        Assert.Equal(freeze, ally.EngineerWork() is null);
    }

    /// <summary>
    /// Another player's clan with an engineer of its own beside the rig's door; neutral to the rig's owner until a test says otherwise.
    /// </summary>
    sealed class AlliedClan
    {
        /// <summary>
        /// The rig whose door and site the engineer works at.
        /// </summary>
        readonly Rig _rig;

        /// <summary>
        /// The seat the clan's orders come from.
        /// </summary>
        readonly int _seat;

        /// <summary>
        /// The relations of the rig's world, with the clan in them.
        /// </summary>
        public FactionRelations Relations { get; }

        /// <summary>
        /// The faction that owns the door and the site.
        /// </summary>
        public int Owner { get; }

        /// <summary>
        /// The clan's faction.
        /// </summary>
        public int Faction { get; }

        /// <summary>
        /// The clan's engineer.
        /// </summary>
        public CharacterId Builder { get; }

        /// <summary>
        /// The engineer's state.
        /// </summary>
        public CharacterCold Cold => _rig.World.Characters.Cold(Builder.Slot)!;

        /// <summary>
        /// Adds the clan, its seat and its engineer to the rig's world.
        /// </summary>
        public AlliedClan(Rig rig)
        {
            _rig = rig;
            Owner = rig.World.Player.Faction;
            Relations = FactionRelations.Build([.. Enumerable.Range(0, Owner + 1).Select(i => new FactionData { Id = $"f{i}", Name = $"f{i}" })]);
            Relations.PlayerFaction = Owner;
            Faction = Relations.AddClan("ally", "Ally");
            rig.World.Players.Relations = Relations;
            _seat = rig.World.Players.AddSeat(rig.World.Players.AddFaction(Faction)).Id;
            Builder = rig.World.Characters.Spawn(
                new CharacterHot
                {
                    Position = rig.Door.Position + new Vector3(5, 0, 0), Health = 100, MaxSpeed = 90, WalkSpeed = 90, Mode = SpeedMode.Free,
                },
                new CharacterCold
                {
                    Name = "AllyEngineer", Race = Human, Medical = MedicalState.Create(Human, 50), Stats = new CharacterStats(),
                    Inventory = new Inventory(), IsPlayer = true, Faction = Faction,
                }, 0);
        }

        /// <summary>
        /// Orders the engineer to repair the building or door <paramref name="site"/>.
        /// </summary>
        public void Repair(string site) =>
            _rig.World.Commands.Enqueue(new BuildOrder([Builder], site) { Tick = _rig.World.Tick, Seat = _seat });

        /// <summary>
        /// What the Engineer job would have the engineer work at now.
        /// </summary>
        public EngineerTarget? EngineerWork() => _rig.Construction.EngineerWork(_rig.World, Builder.Slot);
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
        /// Breaks the door down.
        /// </summary>
        public void BreakDoor()
        {
            Door.DoorBroken = true;
            Door.DoorProgress = 0;
        }

        /// <summary>
        /// Makes the site a finished building damaged to half.
        /// </summary>
        public void DamageSite()
        {
            Site.Complete = true;
            Site.Progress = 50;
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
