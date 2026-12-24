using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Simulation;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

public class PlayerTests
{
    sealed record Game(SimWorld World, PopulationSystem Population, Squad Squad) : IDisposable
    {
        public void Dispose() => World.Dispose();
        public CharacterId Leader => Squad.Leader;
        public Vector3 Where(CharacterId id) => World.Characters.Previous[id.Slot].Position;
    }

    static Game Start(int threads = 1, bool residents = false, ulong seed = 4, bool publishSnapshots = false)
    {
        var db = SyntheticTown.Database();
        var data = SyntheticTown.Data(db);
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        var systems = SyntheticTown.Standard(data, walk, StandardParts.Population | StandardParts.Player | StandardParts.Movement,
                new PopulationSettings { CheckEveryTicks = 1, UnloadGraceSeconds = 5 });
        var population = systems.Population!;
        var world = new SimWorld(new WorldSettings { Seed = seed, Threads = threads, PublishSnapshots = publishSnapshots }, walk, systems.Systems);
        var squad = population.StartPlayer(world, NewGameStart.From(db.Find("40-t")!));
        if (!residents) world.Commands.Enqueue(new FocusCommand(new Vector3(-90000, 0, -90000)) { Tick = 0 });   // no town in reach
        return new Game(world, population, squad);
    }

    /// <summary>
    /// Map pin add, update and remove commands apply through the paused interface step and republish into the snapshot without advancing time
    /// (#3523).
    /// </summary>
    [Fact]
    public void Map_pins_apply_while_paused()
    {
        using var g = Start(publishSnapshots: true);
        var w = g.World;
        w.RunTick();
        long pausedAt = w.Tick;
        Assert.Empty(w.Snapshot.MapPins);

        w.Commands.Enqueue(new AddMapPinCommand("Camp", 100, 200, MapPinScope.Private, 1) { Tick = pausedAt });
        w.ApplyPausedInterfaceCommands();

        Assert.Equal(pausedAt, w.Tick);
        var added = Assert.Single(w.Snapshot.MapPins);
        Assert.Equal("Camp", added.Name);
        Assert.Equal(100, added.X);
        Assert.Equal(200, added.Z);
        Assert.Equal(MapPinScope.Private, added.Scope);
        Assert.Equal(1, added.ColourIndex);

        w.Commands.Enqueue(new UpdateMapPinCommand(added.Id, "Base", MapPinScope.Faction, 2) { Tick = pausedAt });
        w.ApplyPausedInterfaceCommands();

        Assert.Equal(pausedAt, w.Tick);
        var updated = Assert.Single(w.Snapshot.MapPins);
        Assert.Equal(added.Id, updated.Id);
        Assert.Equal("Base", updated.Name);
        Assert.Equal(MapPinScope.Faction, updated.Scope);
        Assert.Equal(2, updated.ColourIndex);

        w.Commands.Enqueue(new RemoveMapPinCommand(added.Id) { Tick = pausedAt });
        w.ApplyPausedInterfaceCommands();

        Assert.Equal(pausedAt, w.Tick);
        Assert.Empty(w.Snapshot.MapPins);
    }

    internal static List<ulong> Scripted(int threads)
    {
        using var g = Start(threads, residents: true, seed: 8);
        var w = g.World;
        var m = g.Squad.Members;
        var at = g.Where(m[0]);
        void Say(SimCommand c) => w.Commands.Enqueue(c);
        Say(new SelectCommand(m) { Tick = 5 });
        Say(new MoveOrder([], new(at.X + 300, 0, at.Z)) { Tick = 6 });
        Say(new MoveOrder([], new(at.X + 300, 0, at.Z + 300)) { Tick = 6, Queued = true });
        Say(new SelectCommand([m[1]]) { Tick = 100 });
        Say(new MoveOrder([], new(at.X - 200, 0, at.Z - 100)) { Tick = 101 });
        Say(new SelectCommand([m[0], m[2]]) { Tick = 150 });
        Say(new StopCommand([]) { Tick = 160 });
        Say(new SelectCommand([m[3]], Additive: true) { Tick = 200 });
        Say(new MoveOrder([], new(at.X, 0, at.Z + 250)) { Tick = 201 });
        var hashes = new List<ulong>();
        int ran = 0;
        foreach (int target in new[] { 5, 50, 120, 180, 300, 700 })
        {
            w.RunTicks(target - ran);
            ran = target;
            hashes.Add(w.StateHash());
        }

        Assert.Equal(6, hashes.Distinct().Count());   // the state moves between every checkpoint

        return hashes;
    }
}
