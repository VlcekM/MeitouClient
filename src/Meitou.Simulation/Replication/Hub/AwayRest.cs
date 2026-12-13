using Meitou.Simulation.FirstAid;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Replication.Hub;

/// <summary>
/// A faction nobody plays any more sits down (<b>engine</b>, multiplayer; docs/replication.md "Join and leave"): when the last connected seat of a
/// faction leaves, its living characters are given the Rest order in that seat's name, as if its player had pressed Rest with all of them selected.
/// The order refuses the ones that cannot sit (<see cref="FirstAidSystem"/>: knocked out, carried and the like). On the tick thread, between ticks.
/// </summary>
static class AwayRest
{
    /// <summary>
    /// <paramref name="seat"/> left: its faction's characters sit when no other seat that plays the faction is held.
    /// </summary>
    public static void Left(World world, PlayerSeat seat)
    {
        if (!seat.Faction.Exists || StillPlayed(world.Players, seat)) return;

        var members = Members(world.Characters, seat.Faction);
        if (members.Count == 0) return;

        world.Commands.Enqueue(new RestOrder(members) { Seat = seat.Id, Tick = world.Tick });
    }

    /// <summary>
    /// Whether a seat other than the server's and <paramref name="seat"/> plays <paramref name="seat"/>'s faction and is held.
    /// </summary>
    static bool StillPlayed(PlayerRoster players, PlayerSeat seat) =>
        players.Seats.Any(s => s.Id != 0 && s != seat && !s.Away && s.Faction.Index == seat.Faction.Index);

    /// <summary>
    /// The living player characters of <paramref name="faction"/>.
    /// </summary>
    static List<CharacterId> Members(CharacterTable table, PlayerFaction faction)
    {
        var members = new List<CharacterId>();
        for (int i = 0; i < table.HighWater; i++)
        {
            if (table.Next[i].Alive && table.Cold(i) is { IsPlayer: true, DiedTick: < 0 } c && faction.Includes(c))
                members.Add(new CharacterId(i, table.Next[i].Generation));
        }

        return members;
    }
}
