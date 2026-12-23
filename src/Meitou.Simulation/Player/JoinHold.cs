using System.Diagnostics;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Player;

/// <summary>
/// Holds a returning player's unattended characters until their first view update. A fight in progress cannot be dodged by reconnecting.
/// </summary>
sealed class JoinHold
{
    /// <summary>
    /// A client sending only keepalives must still rejoin the simulation within two real minutes.
    /// </summary>
    static readonly TimeSpan Limit = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Real time at seating, independent of server speed and pauses.
    /// </summary>
    readonly long _start = Stopwatch.GetTimestamp();

    /// <summary>
    /// Eligible characters at seating. New recruits and characters that become free later cannot enter this hold.
    /// </summary>
    readonly List<CharacterId> _members = [];

    /// <summary>
    /// Capture after the seat wakes its sleepers and returns departed members, before the next simulation tick.
    /// </summary>
    internal JoinHold(World world, PlayerSeat seat)
    {
        var table = world.Characters;
        foreach (var squad in SquadManagement.PlayerSquads(world, seat.Faction))
        {
            if (!ClanMembership.Commands(world, seat, squad.Id)) continue;

            foreach (var id in squad.Members)
            {
                if (!table.IsAlive(id) || table.Cold(id.Slot) is not { IsPlayer: true, DiedTick: < 0 } cold) continue;
                if (!OfflineDepartures.MayLeave(cold)) continue;

                // Suspending only one side breaks the carry. A second player must never be held by the carrier's connection.
                if (table.IsAlive(cold.Carrying) && table.Cold(cold.Carrying.Slot) is { IsPlayer: true }) continue;

                _members.Add(id);
            }
        }

        ExcludeTargets(world);
    }

    /// <summary>
    /// Only keep a character while its squad has no ready controller. Once released it stays in play even if that teammate disconnects.
    /// </summary>
    internal void Hold(World world, PlayerSeat seat, HashSet<CharacterId> held)
    {
        if (!seat.AwaitingRules && Stopwatch.GetElapsedTime(_start) >= Limit)
        {
            seat.LoadingView = null;
            return;
        }

        var table = world.Characters;
        for (int i = _members.Count - 1; i >= 0; i--)
        {
            var id = _members[i];
            if (table.IsAlive(id) && table.Cold(id.Slot) is { } cold && seat.Faction.Includes(cold)
                && ClanMembership.Commands(world, seat, cold.SquadId) && !ClanMembership.Attended(world, cold, readyOnly: true))
            {
                held.Add(id);
            }
            else _members.RemoveAt(i);
        }
    }

    /// <summary>
    /// A character may already be someone else's target before entering combat itself.
    /// </summary>
    void ExcludeTargets(World world)
    {
        if (_members.Count == 0 || world.SystemOf<CombatSystem>() is not { } combat) return;

        var table = world.Characters;
        for (int i = 0; i < table.HighWater; i++)
        {
            if (!table.Previous[i].Alive) continue;

            var (slot, generation) = combat.TargetOf(i, table.Previous[i].Generation);
            if (slot >= 0) _members.Remove(new CharacterId(slot, generation));
        }
    }
}
