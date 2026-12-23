using Meitou.Data.Fcs;
using Meitou.Simulation;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;
using Meitou.Simulation.Saving;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// A faction's owner steps back from a squad (docs/simulation.md "Ownership and leadership"): they neither select nor order it until they take it up
/// again, as the host and as a server's player.
/// </summary>
public class SquadStepBackTests
{
    /// <summary>
    /// The host's seat 0 loses and regains a squad it steps back from, and a selection put back on it (as a load does) is dropped.
    /// </summary>
    [Fact]
    public void The_host_neither_selects_nor_orders_a_squad_they_stepped_back_from()
    {
        var (world, _, _, _) = ServerTown.Started(null, threads: 2);
        using var ended = world;
        world.RunTicks(3);
        var host = world.Players.Seats[0];
        int squad = host.Squad;
        var members = Members(world, squad);
        var mate = world.Players.AddSeat(host.Faction, "mate");
        world.RunTicks(2);

        Give(world, new SelectCommand(members) { Tick = 0 });
        Assert.NotEmpty(host.Selection);

        Give(world, new SquadControlCommand(squad, host.Id, false) { Tick = 0 });
        Assert.True(mate.MayControl(squad));
        AssertStaysOff(world, host, squad, members);

        host.Selection.Add(members[0]);
        world.RunTicks(2);
        Assert.Empty(host.Selection);

        Give(world, new SquadControlCommand(squad, host.Id, true) { Tick = 0 });
        Give(world, new SelectCommand(members) { Tick = 0 });
        Assert.NotEmpty(host.Selection);
    }

    /// <summary>
    /// A server's owner alone can step back; the squad stays attended, its platoon record keeps the choice, and a transfer keeps the former owner off
    /// it until the new one lets them back.
    /// </summary>
    [Fact]
    public void A_servers_owner_stays_off_a_squad_through_a_save_and_a_transfer()
    {
        var (world, _, _, _) = ServerTown.Started(ServerScaling.Default, threads: 2);
        using var ended = world;
        var owner = ServerTown.JoinClan(world);
        world.RunTicks(3);
        int squad = owner.Squad;
        var members = Members(world, squad);
        var mate = world.Players.AddSeat(owner.Faction, "mate");
        world.RunTicks(2);

        Give(world, new SquadControlCommand(squad, owner.Id, false) { Tick = 0, Seat = mate.Id });
        Assert.True(owner.MayControl(squad));

        Give(world, new SelectCommand(members) { Tick = 0, Seat = owner.Id });
        Assert.NotEmpty(owner.Selection);

        Give(world, new SquadControlCommand(squad, owner.Id, false) { Tick = 0, Seat = owner.Id });
        AssertStaysOff(world, owner, squad, members);

        mate.Away = true;
        Assert.True(ClanMembership.Attended(world, world.Characters.Cold(members[0].Slot)!));
        mate.Away = false;

        var platoon = new FcsRecord { Type = default, Id = 0, Name = "p", StringId = "p" };
        SquadControlSave.Write(platoon, world, world.Squads.Find(squad)!);
        Give(world, new SquadControlCommand(squad, owner.Id, true) { Tick = 0, Seat = owner.Id });
        Assert.True(owner.MayControl(squad));
        SquadControlSave.Read(platoon, world, world.Squads.Find(squad)!);
        Assert.False(owner.MayControl(squad));

        Give(world, new TransferOwnershipCommand(mate.Id) { Tick = 0, Seat = owner.Id });
        Assert.False(owner.MayControl(squad));
        Assert.True(mate.MayControl(squad));

        Give(world, new SquadControlCommand(squad, owner.Id, true) { Tick = 0, Seat = mate.Id });
        Assert.True(owner.MayControl(squad));
    }

    /// <summary>
    /// Checks that <paramref name="seat"/> has nobody of the squad selected, cannot select them and gives them no orders.
    /// </summary>
    static void AssertStaysOff(SimWorld world, PlayerSeat seat, int squad, CharacterId[] members)
    {
        Assert.False(seat.MayControl(squad));
        Assert.Empty(seat.Selection);

        Give(world, new SelectCommand(members) { Tick = 0, Seat = seat.Id });
        Assert.Empty(seat.Selection);
        Assert.Empty(world.Ordered(new StopCommand(members) { Tick = 0, Seat = seat.Id }, members));
    }

    /// <summary>
    /// The members of <paramref name="squad"/>.
    /// </summary>
    static CharacterId[] Members(SimWorld world, int squad) => [.. world.Squads.Find(squad)!.Members];

    /// <summary>
    /// Queues <paramref name="command"/> for the next tick and runs it.
    /// </summary>
    static void Give(SimWorld world, SimCommand command)
    {
        world.Commands.Enqueue(command with { Tick = world.Tick });
        world.RunTicks(2);
    }
}
