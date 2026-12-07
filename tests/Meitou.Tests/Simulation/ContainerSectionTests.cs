using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Items;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Production;
using SimWorld = Meitou.Simulation.World;
using static Meitou.Tests.Bodies.BodyFixtures;

namespace Meitou.Tests.Simulation;

/// <summary>
/// The sections of mods' containers (docs/modding.md "Container sections"): their rule on every path that moves an item by hand, and a world
/// without them left as it was.
/// </summary>
public class ContainerSectionTests
{
    /// <summary>
    /// Where the rig's character stands and its containers are.
    /// </summary>
    static readonly Vector3 Spot = new(1000, 300, 2000);

    /// <summary>
    /// A container source with one container of one section, whose rule refuses puts or takes on demand and notes what it was asked;
    /// with <see cref="Idle"/> it has no container at all.
    /// </summary>
    sealed class Source : ITickSystem, IContainerSource
    {
        public const string Key = "test:box", Slot = "slot";
        public bool Idle, RefusePut, RefuseTake;
        public readonly Inventory Items = new(0, 0);
        public readonly List<(StorageUse Use, string Record)> Asks = [];

        public Fixture? Container(SimWorld world, string site) => Idle || site != Key ? null : new Fixture
        {
            Id = Key, Building = Key, Kind = FixtureKind.Container, RecordId = "", Owner = world.Player.Faction, Position = Spot, Contents = Items,
        };

        public IReadOnlyList<ContainerSection> Sections(SimWorld world, string site) => !Idle && site == Key ? [new(Slot, 1, 1)] : [];

        public string? Refuses(SimWorld world, in ContainerSectionAsk ask)
        {
            if (ask.Site != Key || ask.Preview) return ask.Refusal;

            Asks.Add((ask.Use, ask.Item.Record));
            return ask.Use == StorageUse.Put && RefusePut ? "no put" : ask.Use == StorageUse.Take && RefuseTake ? "no take" : ask.Refusal;
        }

        public IEnumerable<string> InSlot => Items.Items.Where(i => i.Section == Slot).Select(i => i.Record);
    }

    /// <summary>
    /// One player character on open ground with the player's, movement and production systems, and <paramref name="source"/> when given.
    /// </summary>
    sealed class Rig : IDisposable
    {
        public SimWorld World { get; }
        public CharacterId Who { get; }
        public readonly GameDatabase Db = new();
        readonly OpenGroundWalkability _walk = new(SyntheticTown.Ground);

        public Rig(Source? source, bool publish = false)
        {
            var systems = new List<ITickSystem> { new PlayerSystem(), new MovementSystem(new PathService(_walk, true)),
                    new ProductionSystem(Db, BaseGame, BodyOptions.Default, new ItemFactory(Db, BaseGame), null) };
            if (source is not null) systems.Add(source);
            World = new SimWorld(new WorldSettings { Seed = 7, PublishSnapshots = publish }, _walk, systems);
            World.Player.Faction = 1;

            var race = new RaceData { StringId = "17-c", Name = "Greenlander", StatMultipliers = Human.StatMultipliers, Anatomy = Human.Anatomy };
            var cold = new CharacterCold { Name = "C", Race = race, Stats = new CharacterStats(), Medical = MedicalState.Create(race, 50),
                    Inventory = new Inventory(), IsPlayer = true, Faction = 1 };
            Who = World.Characters.Spawn(new CharacterHot { Position = Spot, MaxSpeed = 40, WalkSpeed = 15 }, cold, 0);
            World.Squads.Add(new Squad { Id = 0, TemplateId = "t", Faction = 1, HomeCentre = new Vector2(Spot.X, Spot.Z), HomeRadius = 100,
                    Members = { Who }, Leader = Who });
        }

        public Inventory Own => World.Characters.Cold(Who.Slot)!.Inventory!;

        /// <summary>
        /// Applies <paramref name="command"/> at this tick and returns the messages posted since the last call.
        /// </summary>
        public IReadOnlyList<string> Do(SimCommand command)
        {
            World.Commands.Enqueue(command with { Tick = World.Tick });
            World.RunTick();
            return World.TakeMessages();
        }

        public IReadOnlyList<string> Lift(ItemOwner from, Inventory grid, ItemInstance item) =>
            Do(new LiftItem(Who, from, Token(grid, item), item.Quantity) { Tick = 0 });

        public IReadOnlyList<string> Place(ItemOwner into, string section, int x = 0, int y = 0) =>
            Do(new PlaceHeld(into, section, x, y) { Tick = 0 });

        public void Dispose() => World.Dispose();
    }

    static ItemInstance Item(string record) =>
        new() { Record = record, Name = record, Width = 1, Height = 1, Quantity = 1, StackLimit = 1, UnitWeight = 1 };

    /// <summary>
    /// The token a window would send for <paramref name="item"/> of <paramref name="grid"/>.
    /// </summary>
    static InventoryItemToken Token(Inventory grid, ItemInstance item) =>
        new(grid.All().ToList().IndexOf(item), item.Record, item.Section, item.X, item.Y, item.Quantity, item.Quality);

    /// <summary>
    /// A source that refuses Put keeps an item out of its section; one that refuses Take keeps it in against a lift and a swap (asked Take for
    /// the item under the dropped one); with neither, the drag, the swap and the lift move the item. Catches a path into or out of a section
    /// that skips the mods' rule, and a refusal that is not posted.
    /// </summary>
    [Fact]
    public void A_sections_rule_is_asked_on_every_move_by_hand_in_and_out()
    {
        var source = new Source { RefusePut = true };
        using var rig = new Rig(source);
        var (own, box) = (ItemOwner.Of(rig.Who), ItemOwner.AtSite(Source.Key));
        var (a, b) = (Item("a"), Item("b"));
        rig.Own.Add(a);
        rig.Own.Add(b);

        // Put refused.
        rig.Lift(own, rig.Own, a);
        Assert.Same(a, rig.World.Player.Held?.Item);
        Assert.Contains("no put", rig.Place(box, Source.Slot));
        Assert.Empty(source.InSlot);
        Assert.Null(rig.World.Player.Held);
        Assert.Equal(["a", "b"], rig.Own.Items.Select(i => i.Record).Order());

        // Put allowed: the drag places it.
        source.RefusePut = false;
        rig.Lift(own, rig.Own, a);
        Assert.Empty(rig.Place(box, Source.Slot));
        Assert.Equal(["a"], source.InSlot);

        // Take refused: a lift, a swap.
        source.RefuseTake = true;
        Assert.Contains("no take", rig.Lift(box, source.Items, a));
        Assert.Null(rig.World.Player.Held);
        source.Asks.Clear();
        rig.Lift(own, rig.Own, b);
        Assert.Contains("no take", rig.Place(box, Source.Slot));
        Assert.Equal([(StorageUse.Put, "b"), (StorageUse.Take, "a")], source.Asks);
        Assert.Equal(["a"], source.InSlot);
        Assert.Null(rig.World.Player.Held);
        Assert.Equal(["b"], rig.Own.Items.Select(i => i.Record));

        // Take allowed: the swap, then a lift out into the inventory.
        source.RefuseTake = false;
        rig.Lift(own, rig.Own, b);
        Assert.Empty(rig.Place(box, Source.Slot));
        Assert.Equal(["b"], source.InSlot);
        Assert.Same(a, rig.World.Player.Held?.Item);
        rig.Do(new ReturnHeld { Tick = 0 });
        Assert.Empty(rig.Lift(box, source.Items, b));
        Assert.Same(b, rig.World.Player.Held?.Item);
        Assert.Empty(rig.Place(own, "main", 4, 4));
        Assert.Empty(source.InSlot);
        Assert.Equal(["a", "b"], rig.Own.Items.Select(i => i.Record).Order());
    }

    /// <summary>
    /// An unowned town chest (a 4 x 4 general storage) at the rig's spot, open for its character; its fixture.
    /// </summary>
    static Fixture OpenChest(Rig rig)
    {
        var file = new FcsFile();
        file.Records.AddRange([new FcsRecord { StringId = "town-t", Flags = 0x10, Name = "Town", RecordType = FcsRecordType.Town },
            new FcsRecord { StringId = "chest-t", Flags = 0x10, Name = "Chest", RecordType = FcsRecordType.Building }]);
        rig.Db.Apply(file, "chest.mod");
        var house = new TownBuilding("house", "chest-t", "Chest", Spot, 0, false, false, [])
        {
            Fixtures = [new TownFixture("chest", "chest-t", false, Spot, 0)
                    { Function = TownBuildings.GeneralStorageFunction, StorageWidth = 4, StorageHeight = 4 }],
        };
        var data = PopulationData.Create(rig.Db, [new TownPlacement("i-town", "town-t", Spot, null)],
                buildings: new Dictionary<string, List<TownBuilding>> { ["i-town"] = [house] });
        rig.World.Fixtures.RegisterSite(rig.World, data, 0);
        var chest = rig.World.Fixtures.OfBuilding(house.Key).Single(f => f.Contents is not null);
        (rig.World.Player.OpenContainer, rig.World.Player.ContainerOpener) = (chest.Id, rig.Who);
        return chest;
    }

    /// <summary>
    /// The game's container moves in a world without sections: a lift and a placement in an open chest's grid, a placement naming a section the
    /// chest does not have (it goes back, as before), a take, and the display-only list of shown containers. Returns the state hash and what
    /// the snapshot shows of the open chest.
    /// </summary>
    static (ulong Hash, string View, int Sections) StockMoves(Rig rig)
    {
        var chest = OpenChest(rig);
        var grid = chest.Contents!;
        var (a, b) = (Item("a"), Item("b"));
        grid.Add(a);
        grid.Add(b);
        var box = ItemOwner.AtSite(chest.Id);

        rig.Lift(box, grid, a);
        Assert.Same(a, rig.World.Player.Held?.Item);
        rig.Place(box, "main", 2, 2);
        Assert.Equal(("main", 2, 2), (a.Section, a.X, a.Y));

        rig.Lift(box, grid, a);
        rig.Place(box, "slot");
        Assert.Null(rig.World.Player.Held);
        Assert.Equal(("main", 2, 2, true), (a.Section, a.X, a.Y, grid.Items.Contains(a)));

        rig.Do(new TakeFromMachine(rig.Who, chest.Id, -1, grid.Items.IndexOf(b)) { Tick = 0 });
        Assert.Contains(b, rig.Own.Items);
        rig.Do(new ShowContainers(["test:box"]) { Tick = 0 });
        rig.World.RunTicks(3);

        var shown = rig.World.Snapshot.Machines.Single(m => m.IsContainer).Storage!;
        string view = string.Join(";", shown.Items.Select(i => $"{i.Index}:{i.Record}:{i.Section}:{i.X},{i.Y}"));
        return (rig.World.StateHash(), view, rig.World.Snapshot.ContainerSections.Count);
    }

    /// <summary>
    /// A world whose containers have no sections: the game's container moves end the same, with the same state hash and the same open-container
    /// view, with no container source and with one that has no container; the view lists every item of the chest in its main grid, and no
    /// sections are published. Catches the section paths changing the stock game's results, hash or container window.
    /// </summary>
    [Fact]
    public void A_world_without_sections_hashes_and_shows_its_open_container_as_without_the_feature()
    {
        using var stock = new Rig(null, publish: true);
        using var idle = new Rig(new Source { Idle = true }, publish: true);

        var plain = StockMoves(stock);
        var withSource = StockMoves(idle);

        Assert.Equal(plain, withSource);
        Assert.Equal(("0:a:main:2,2", 0), (plain.View, plain.Sections));
    }
}
