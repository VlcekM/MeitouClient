using System.Numerics;
using Meitou.Simulation;
using Meitou.Simulation.Movement;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// A server's path service (<see cref="PathService"/> with <see cref="ServerScaling"/>, docs/simulation.md "Server scaling", "Path requests"): the
/// per-seat limit per tick as the service applies it, and whose turn a character's request takes (<see cref="MovementSystem"/> attributes it to its
/// seat, or to the NPCs' shared turn). One path thread takes long requests, so the order the searches start in is the queue's order.
/// </summary>
public class ServerPathServiceTests
{
    /// <summary>
    /// A far goal: past <see cref="PathService.NearDistance"/>, so only the one thread that takes any request serves it.
    /// </summary>
    const float FarGoal = 5000;

    /// <summary>
    /// The settings of a server with one path thread (and the one short-only thread beside it) and <paramref name="limit"/> requests a seat a tick.
    /// </summary>
    static ServerScaling OnePathThread(int limit = 16) => new() { PathThreads = 1, PathRequestsPerSeatPerTick = limit };

    /// <summary>
    /// Asks <paramref name="paths"/> for the long path of the character at slot <paramref name="slot"/>, which stands at X 100 times the slot.
    /// </summary>
    static void SubmitFar(PathService paths, int owner, int slot)
    {
        var from = new Vector3(slot * 100, 300, 0);
        paths.Submit(new CharacterId(slot, 0), owner, from, from + new Vector3(0, 0, FarGoal));
    }

    /// <summary>
    /// The searches started so far, as the slots whose paths they are.
    /// </summary>
    static int[] Slots(GatedWalkability walk) => [.. walk.Calls.Select(x => (int)(x / 100))];

    /// <summary>
    /// A seat with a limit of two asks for five paths at once: two are searched, three wait; each tick start (<see cref="PathService.BeginTick"/>)
    /// lets the next two through, until all five are searched, none dropped.
    /// </summary>
    [Fact]
    public void A_seat_over_its_limit_waits_for_later_ticks_and_none_is_lost()
    {
        var walk = new GatedWalkability();
        using var paths = new PathService(walk, synchronous: false);
        paths.BeginTick(OnePathThread(limit: 2));
        SubmitFar(paths, owner: 7, slot: 1);
        walk.WaitUntilBusy();

        for (int slot = 2; slot <= 5; slot++) SubmitFar(paths, owner: 7, slot);
        walk.Release();
        GatedWalkability.WaitFor(() => paths.Pending == 3, "two requests answered");

        Assert.Equal([1, 2], Slots(walk));

        paths.BeginTick(OnePathThread(limit: 2));
        GatedWalkability.WaitFor(() => paths.Pending == 1, "two more answered");

        Assert.Equal([1, 2, 3, 4], Slots(walk));

        paths.BeginTick(OnePathThread(limit: 2));
        GatedWalkability.WaitFor(() => paths.Pending == 0, "the last answered");

        Assert.Equal([1, 2, 3, 4, 5], Slots(walk));
        Assert.Equal(5, paths.Drain().Count);
        Assert.Equal(0, paths.Skipped);
    }

    /// <summary>
    /// On a server two seats (one human faction each) and the NPCs order long walks at once, three characters of the first seat, one of the second
    /// and two NPCs, in this slot order. The searches start in the owners' turns: seat 0, seat 1, the NPCs, seat 0, the NPCs, seat 0, so each
    /// seat's character is queued under its own seat and every NPC under the shared one. A wrong owner (all one owner, or an NPC under a seat)
    /// gives first-in-first-out or another interleaving.
    /// </summary>
    [Fact]
    public void A_character_is_queued_under_its_own_seat_and_an_npc_under_the_shared_turn()
    {
        var walk = new GatedWalkability();
        var settings = new WorldSettings { Seed = 1, Threads = 1, PublishSnapshots = false, Server = OnePathThread() };
        using var world = new SimWorld(settings, walk, [new MovementSystem(new PathService(walk, synchronous: false))]);

        try
        {
            var clan = world.Players.AddFaction(5);
            world.Players.AddSeat(clan);
            world.Player.Faction = 2;
            int[] factions = [2, 2, 2, 5, 9, 9];   // slots 0-2: seat 0's faction, 3: the clan's, 4-5: NPCs (faction 9 no seat plays)
            var ids = factions.Select((faction, slot) => Spawn(world, slot, faction)).ToList();

            world.Commands.Enqueue(new MoveOrder([ids[0], ids[1], ids[2], ids[4], ids[5]], new Vector3(0, 0, FarGoal)) { Tick = 0 });
            world.Commands.Enqueue(new MoveOrder([ids[3]], new Vector3(0, 0, FarGoal)) { Tick = 0, Seat = 1 });
            Assert.True(TestWaits.TickUntil(world, () => walk.Calls.Length > 0), "a path was asked for");
            walk.Release();
            GatedWalkability.WaitFor(() => walk.Calls.Length >= 6, "all six searched");

            Assert.Equal([0, 3, 4, 1, 5, 2], Slots(walk).Take(6));
        }
        finally
        {
            walk.Release();
        }
    }

    /// <summary>
    /// A character of <paramref name="faction"/> at slot <paramref name="slot"/> (X 100 times the slot), alone in a squad of its own.
    /// </summary>
    static CharacterId Spawn(SimWorld world, int slot, int faction)
    {
        var hot = new CharacterHot { Position = new(slot * 100, 300, 0), Health = 100, MaxSpeed = 80, WalkSpeed = 15 };
        var squad = new Meitou.Simulation.Factions.Squad { Id = world.Squads.NextId(), TemplateId = "t" };
        world.Squads.Add(squad);

        var id = world.Characters.Spawn(hot, new CharacterCold { SquadId = squad.Id, Faction = faction }, 0);
        squad.Members.Add(id);
        squad.Leader = id;
        return id;
    }
}
