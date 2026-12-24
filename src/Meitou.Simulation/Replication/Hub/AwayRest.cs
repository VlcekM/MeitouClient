using Meitou.Simulation.FirstAid;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Replication.Hub;

/// <summary>
/// A faction nobody plays any more sits down (<b>engine</b>, multiplayer; docs/replication.md "Join and leave"): when the last connected seat of a
/// faction leaves, its living characters are given the Rest order in that seat's name, as if its player had pressed Rest with all of them selected.
/// It waits on the ones that cannot sit yet (<see cref="FirstAidSystem"/>: knocked out, carried and the like). A squad the player does not lead
/// (<see cref="Factions.Squad.Independent"/>) never gets it, as no player could select its members to end it. On the tick thread, between ticks.
/// </summary>
static class AwayRest
{
    /// <summary>
    /// <paramref name="seat"/> left: its faction's characters sit when no other seat that plays the faction is held.
    /// </summary>
    public static void Left(World world, PlayerSeat seat)
    {
        if (!seat.Faction.Exists || StillPlayed(world.Players, seat)) return;

        var members = Members(world, seat);
        if (members.Count == 0) return;

        world.Commands.Enqueue(new RestOrder(members) { Seat = seat.Id, Tick = world.Tick });
    }

    /// <summary>
    /// Whether a seat other than the server's and <paramref name="seat"/> plays <paramref name="seat"/>'s faction and is held.
    /// </summary>
    static bool StillPlayed(PlayerRoster players, PlayerSeat seat) =>
        players.Seats.Any(s => s.Id != 0 && s != seat && !s.Away && s.Faction.Index == seat.Faction.Index);

    /// <summary>
    /// The living player characters of <paramref name="seat"/>'s faction in the squads the player leads, without those carried by a member of a squad
    /// it does not lead: their order would go to that carrier (<see cref="OrderGiver.CarrierOf"/>).
    /// </summary>
    static List<CharacterId> Members(World world, PlayerSeat seat)
    {
        var table = world.Characters;
        var members = new List<CharacterId>();
        for (int i = 0; i < table.HighWater; i++)
        {
            if (!table.Next[i].Alive || table.Cold(i) is not { IsPlayer: true, DiedTick: < 0, Departed: false } c || !seat.Faction.Includes(c))
                continue;
            if (world.Squads.IsIndependent(c.SquadId)) continue;

            var id = new CharacterId(i, table.Next[i].Generation);
            var taker = OrderGiver.CarrierOf(table, id, carrier => seat.MayOrder(table, carrier));
            if (table.Cold(taker.Slot) is { } t && world.Squads.IsIndependent(t.SquadId)) continue;

            members.Add(id);
        }

        return members;
    }
}
