using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Factions;

/// <summary>
/// Clans: human factions beyond the game data's (docs/simulation.md "Players"; <b>Engine</b>). One founded here is in the relation table
/// (<see cref="Meitou.Data.Gameplay.FactionRelations.AddClan"/>) and in the roster (<see cref="PlayerRoster.AddFaction"/>) at once, so the two always
/// agree. The relation table drops its clans on a new game or a load, so a clan is founded once a game has started.
/// </summary>
static class Clans
{
    /// <summary>
    /// Founds the clan of <paramref name="found"/> (only in <see cref="PlayerMode.FreeClans"/>; <see cref="Add"/>) and moves the named characters
    /// of <paramref name="seat"/>'s faction into a new squad of it; nothing when none of them can move. Inputs phase.
    /// </summary>
    internal static void Found(World world, PopulationData data, PlayerSeat seat, FoundClanCommand found)
    {
        if (world.Players.Mode != PlayerMode.FreeClans) return;

        var table = world.Characters;
        var movers = world.Ordered(found, found.Characters).Where(id => CanTake(table, seat, id)).ToList();
        if (movers.Count == 0) return;   // a clan with nobody comes only of a seat join (SessionCommands)
        if (Add(world, data, found.Id, found.Name) is not { } clan) return;

        Settle(world, data, seat.Faction, clan, movers);
    }

    /// <summary>
    /// The new clan inherits the founding faction's knowledge. Returns the founders' new squad.
    /// </summary>
    internal static Squad Settle(World world, PopulationData data, PlayerFaction from, PlayerFaction clan, List<CharacterId> movers)
    {
        clan.InheritKnowledge(data, from);

        return Join(world, data, clan, movers);
    }

    /// <summary>
    /// Adds the clan <paramref name="id"/> named <paramref name="name"/> to the relation table and the roster; null (nothing added) while the game
    /// has no player faction, for an empty id or name, or for an id a faction already has.
    /// </summary>
    internal static PlayerFaction? Add(World world, PopulationData data, string? id, string? name)
    {
        var relations = data.Relations;
        if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(name)) return null;
        if (!relations.Contains(relations.PlayerFaction) || relations.IndexOf(id) >= 0) return null;

        int index = relations.AddClan(id, name);
        return world.Players.AddFaction(index);
    }

    /// <summary>
    /// Moves <paramref name="movers"/> (living characters of the founding seat's faction, <see cref="Movable"/>) into a new squad of
    /// <paramref name="clan"/> named after the first one (<see cref="NameAfterLeaders"/>), at their place; they leave every seat's selection, and
    /// the squads they leave empty are removed (<see cref="SquadManagement.DiscardVacated"/>); at the clan's squad limit an empty squad of its own
    /// makes way for theirs (<see cref="SquadManagement.MakeWay"/>). The squad.
    /// </summary>
    internal static Squad Join(World world, PopulationData data, PlayerFaction clan, List<CharacterId> movers)
    {
        var table = world.Characters;
        var at = table.Next[movers[0].Slot].Position;
        var squad = SquadManagement.NewSquad(world, clan, data.Db, at, ClanMembership.FactionLabel(data, clan));
        var left = new List<Squad>();
        foreach (var id in movers)
        {
            if (Leave(world, id) is { } old && !left.Contains(old)) left.Add(old);
            squad.Members.Add(id);
            SquadManagement.Join(table, id, squad);
            var cold = table.Cold(id.Slot)!;
            cold.JoinedWith = null;
            cold.Faction = clan.Index;
            world.GroundItems.OwnerMoved(cold);
            cold.RoadPreference = data.RoadPreferenceOf(clan.Index);
        }
        SquadManagement.ResetRoles(table, squad, 0, squad.Members.Count - 1);
        SquadManagement.Relead(table, squad);
        NameAfterLeaders(world, [squad]);
        SquadManagement.MakeWay(world, data, clan);
        foreach (var old in left)
        {
            if (world.Players.Of(old.Faction) is { } from) SquadManagement.DiscardVacated(world, from, old);
        }

        return squad;
    }

    /// <summary>
    /// Names each of <paramref name="squads"/>, a clan's, after its first member (<b>Engine</b>: in a multiplayer game a player's squad goes by
    /// its character's name, where a single-player squad goes by its faction's, "Nameless_0"); a squad without a named member keeps its name.
    /// </summary>
    internal static void NameAfterLeaders(World world, IEnumerable<Squad> squads)
    {
        foreach (var squad in squads)
        {
            if (squad.Members.Count > 0 && NameOf(world.Characters, squad.Members[0]) is { } name) squad.Name = name;
        }
    }

    /// <summary>
    /// The squad of <paramref name="cold"/>, a clan's starter just renamed from <paramref name="before"/> in the character editor, follows the new name
    /// while it still went by the old one (<see cref="NameAfterLeaders"/>); a squad its players renamed keeps theirs.
    /// </summary>
    internal static void FollowRename(World world, CharacterCold cold, string before)
    {
        if (cold.Name == before || world.Squads.Find(cold.SquadId) is not { } squad) return;
        if (squad.Name == before) squad.Name = cold.Name;
    }

    /// <summary>
    /// The name of the character <paramref name="id"/>; null when it has none or is gone.
    /// </summary>
    static string? NameOf(CharacterTable table, CharacterId id) =>
        table.TryResolveNext(id, out int slot) && table.Cold(slot) is { Name.Length: > 0 } cold ? cold.Name : null;

    /// <summary>
    /// A tagged member suspended for logout still returns to the player. Ordinary transfers still require an active character.
    /// </summary>
    internal static bool AvailableForSplit(CharacterTable table, PlayerSeat seat, CharacterId id) =>
        Movable(table, seat, id) || table.TryResolveKept(id, out int slot)
            && table.Cold(slot) is { IsPlayer: true, DiedTick: < 0 } cold && seat.Faction.Includes(cold) && cold.JoinedWith == seat.MemberKey;

    /// <summary>
    /// The member whose <paramref name="cold"/> is (<see cref="CharacterCold.JoinedWith"/>), null when nobody's. The owner's characters in a squad only
    /// one other member controls are given to that member, so they are nobody's while it stays so. The one way to read whose a character is for
    /// taking, trading or dismissing it; never test the mark alone.
    /// </summary>
    internal static string? ClaimOf(PlayerFaction faction, CharacterCold cold)
    {
        if (cold.JoinedWith is not { } member || member != faction.Roles.Owner) return cold.JoinedWith;

        return faction.Roles.ControllersOf(cold.SquadId) is { Count: 1 } only && only[0] != member ? null : member;
    }

    /// <summary>
    /// A character who joined with a member can leave with that member even after reassignment. Others follow normal squad control.
    /// </summary>
    internal static bool CanTake(CharacterTable table, PlayerSeat seat, CharacterId id)
    {
        if (!AvailableForSplit(table, seat, id)) return false;

        var cold = table.Cold(id.Slot)!;
        return ClaimOf(seat.Faction, cold) is { } member ? member == seat.MemberKey : seat.MayControl(cold.SquadId);
    }

    /// <summary>
    /// Whether <paramref name="id"/> is a living player character of <paramref name="seat"/>'s faction.
    /// </summary>
    internal static bool Movable(CharacterTable table, PlayerSeat seat, CharacterId id) =>
        table.TryResolveNext(id, out int slot) && table.Cold(slot) is { IsPlayer: true, DiedTick: < 0 } cold && seat.Faction.Includes(cold);

    /// <summary>
    /// Takes <paramref name="id"/> out of its squad (a new leader leads it) and out of every seat's selection. The squad it left, null when it was
    /// in none.
    /// </summary>
    static Squad? Leave(World world, CharacterId id)
    {
        var table = world.Characters;
        var old = world.Squads.Find(table.Cold(id.Slot)!.SquadId);
        if (old is not null)
        {
            old.Members.Remove(id);
            SquadManagement.Relead(table, old);
        }
        foreach (var seat in world.Players.Seats)
        {
            seat.Selection.Remove(id);
        }

        return old;
    }
}
