using System.Numerics;
using Meitou.Simulation;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// Whether the player's characters would stay in a server's world if its player left now, for the warning of the leave and exit dialogs. Asked when
/// one of them opens, from what this client already shows: the server decides for itself once the player is gone (<see cref="OfflineDepartures"/>),
/// whose rule this follows. An enemy the client was not sent, away from the camera, is not seen here.
/// </summary>
static class LeaveCheck
{
    /// <summary>
    /// Whether a character that only the viewer looks after is in a fight or was within the logout timer, is threatened, carried or imprisoned, or
    /// has an enemy near. <paramref name="foughtTick"/> gives the tick a character was last seen fighting (<see cref="long.MinValue"/>: never).
    /// </summary>
    internal static bool CharactersStay(WorldSnapshot snapshot, Func<CharacterId, long> foughtTick)
    {
        if (snapshot.Viewer is not { SeatId: > 0, Exists: true }) return false;

        var alone = LeftAlone(snapshot);
        if (alone.Count == 0) return false;

        var enemies = snapshot.Characters
            .Where(c => c is { HostileToPlayer: true, Imprisoned: false, CarriedBy.IsNone: true }
                && c.Body is not ({ Unconscious: true } or { Dead: true }))
            .Select(c => c.Position)
            .ToList();
        var byId = snapshot.Characters.ToDictionary(c => c.Id);
        return snapshot.Characters.Any(c => alone.Contains(c.Id) && c.Body is not { Dead: true }
            && (Held(c, alone, byId) || Fighting(snapshot, c, foughtTick(c.Id)) || EnemyNear(c.Position, enemies)));
    }

    /// <summary>
    /// The members of the squads the viewer commands and no other connected player of its faction does; seat 0, which nobody plays on a server, does
    /// not count (<see cref="ClanMembership.IsPlayed"/>).
    /// </summary>
    static HashSet<CharacterId> LeftAlone(WorldSnapshot snapshot)
    {
        var viewer = snapshot.Viewer;
        var present = snapshot.Players.Where(p => p.Seat != 0 && p.Faction == viewer.Faction && !p.Away).ToList();
        return snapshot.PlayerSquads.Concat(snapshot.IndependentSquads)
            .Where(squad => present.Any(p => Commands(squad, p)) && !present.Any(p => p.Seat != viewer.SeatId && Commands(squad, p)))
            .SelectMany(squad => squad.Members)
            .ToHashSet();
    }

    /// <summary>
    /// Whether <paramref name="player"/> commands <paramref name="squad"/> of its faction, as the server's <see cref="ClanMembership.Commands"/>: a
    /// squad delegated to members follows them even without its owner, and its owner too when it is the owner's own; one with no delegate left is its
    /// owner's.
    /// </summary>
    static bool Commands(SquadView squad, SeatListing player)
    {
        if (squad.Controllers is not { } controllers || controllers.Contains(player.Seat)) return true;
        if (player.Role != FactionRole.Owner) return false;

        return squad.OwnersOwn || controllers.Count == 0 && squad.OfflineControllers == 0;
    }

    /// <summary>
    /// Whether the character cannot leave by itself: it is locked up, or carried by someone who is not leaving with it in the same faction and squad
    /// (<see cref="OfflineDepartures.MayLeave"/>, <see cref="OfflineDepartures.CarrierOf"/>).
    /// </summary>
    static bool Held(CharacterSnapshot c, HashSet<CharacterId> alone, Dictionary<CharacterId, CharacterSnapshot> byId)
    {
        if (c.Imprisoned) return true;
        if (c.CarriedBy.IsNone) return false;

        return !alone.Contains(c.CarriedBy)
            || !byId.TryGetValue(c.CarriedBy, out var carrier)
            || carrier.Faction != c.Faction
            || carrier.SquadId != c.SquadId;
    }

    /// <summary>
    /// Whether the character fights, someone fights it, or its last fight (<paramref name="foughtTick"/>) is within the server's logout timer.
    /// </summary>
    static bool Fighting(WorldSnapshot snapshot, CharacterSnapshot c, long foughtTick)
    {
        if (c.InCombat || c.Threatened) return true;
        if (foughtTick == long.MinValue) return false;

        return (snapshot.Tick - foughtTick) * snapshot.Clock.TickSeconds < snapshot.Rules.LogoutSeconds;
    }

    /// <summary>
    /// Whether one of <paramref name="enemies"/> stands within <see cref="OfflineDepartures.DangerRadius"/> of <paramref name="at"/>.
    /// </summary>
    static bool EnemyNear(Vector3 at, List<Vector3> enemies)
    {
        const float reach = OfflineDepartures.DangerRadius * OfflineDepartures.DangerRadius;
        return enemies.Exists(e => Vector3.DistanceSquared(e, at) <= reach);
    }
}
