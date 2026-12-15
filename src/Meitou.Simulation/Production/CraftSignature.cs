using Meitou.Simulation.Factions;
using Meitou.Simulation.Items;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Production;

/// <summary>
/// The signature crafted gear carries (docs/game/ui-screens.md "Item tooltip"): the smith's name, as the original writes it, and in a multiplayer
/// game (Meitou) the smith's clan and its players at the time, so another clan's tooltip names who made it.
/// </summary>
static class CraftSignature
{
    /// <summary>
    /// Signs <paramref name="made"/> with the smith in <paramref name="smith"/>'s slot.
    /// </summary>
    internal static void Sign(World world, ItemInstance made, CharacterId smith)
    {
        made.Crafter = world.Characters.NameOf(smith);
        if (!world.IsMultiplayer || ClanOf(world, smith) is not { } clan) return;

        if (world.SystemOf<PopulationSystem>()?.Data is { } data) made.CrafterClan = ClanMembership.FactionLabel(data, clan);
        made.CrafterPlayers = PlayersOf(world, clan);
    }

    /// <summary>
    /// The human faction of the character in <paramref name="smith"/>'s slot; null for one of no human faction or no longer there.
    /// </summary>
    static PlayerFaction? ClanOf(World world, CharacterId smith)
    {
        var table = world.Characters;
        return table.TryResolveNext(smith, out int slot) && table.Cold(slot) is { } cold ? world.Players.Of(cold.Faction) : null;
    }

    /// <summary>
    /// The names of <paramref name="clan"/>'s seats, joined by commas: every remote seat on it, and the host's seat 0 where the host plays (not on a
    /// dedicated server).
    /// </summary>
    static string PlayersOf(World world, PlayerFaction clan)
    {
        var names = new List<string>();
        foreach (var seat in world.Players.Seats)
        {
            if (seat.Faction != clan || seat.Id == 0 && !ClanMembership.IsPlayed(world, seat)) continue;
            if (!names.Contains(seat.Name)) names.Add(seat.Name);
        }

        return string.Join(", ", names);
    }
}
