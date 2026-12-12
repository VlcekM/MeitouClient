using Meitou.Data.Gameplay;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Factions;

/// <summary>
/// War and peace between human factions (<see cref="DiplomacyCommand"/>; docs/simulation.md "War and peace", <b>Engine</b>): a seat's faction declares
/// war on another alone, but peace takes both: one offers it, the other accepts by offering it back, or declines. Peace makes them neutral and ends the
/// fights between their characters. Inputs phase; a refusal is posted to the seat's faction, the changes to both.
/// </summary>
static class Diplomacy
{
    #region Commands

    /// <summary>
    /// Applies <paramref name="command"/> for the seat that gave it.
    /// </summary>
    internal static void Apply(World world, PopulationData data, DiplomacyCommand command)
    {
        if (world.Players.SeatOf(command)?.Faction is not { Exists: true } own) return;

        if (Other(world, own, command.Faction) is not { } other)
        {
            world.Post(command, Loc.Tr("There is no such player faction."));
            return;
        }

        switch (command)
        {
            case DeclareWarCommand:
                DeclareWar(world, data, own, other);
                break;
            case OfferPeaceCommand:
                OfferPeace(world, data, own, other);
                break;
            case WithdrawPeaceCommand:
                if (world.Players.Peace.Remove(own.Index, other.Index))
                    Tell(world, own, other, Loc.Tr("{1} withdrew its peace offer to {2}.", Label(data, own), Label(data, other)));
                break;
            case DeclinePeaceCommand:
                if (world.Players.Peace.Remove(other.Index, own.Index))
                    Tell(world, own, other, Loc.Tr("{1} declined peace with {2}.", Label(data, own), Label(data, other)));
                break;
        }
    }

    /// <summary>
    /// A successful unprovoked attack between clans declares war once, including when several attackers start together.
    /// </summary>
    internal static void Provoke(World world, CharacterCold attacker, CharacterCold target)
    {
        if (world.Players.Mode != PlayerMode.FreeClans || !attacker.IsPlayer || !target.IsPlayer) return;
        if (world.Players.OfCharacter(attacker) is not { Exists: true } own) return;
        if (Other(world, own, target.Faction) is not { } other) return;
        if (world.SystemOf<PopulationSystem>() is not { Data: var data }) return;

        DeclareWar(world, data, own, other, automatic: true);
    }

    /// <summary>
    /// Closes the peace offers that lapsed, and the ones between factions no longer at war (the host's treaty, a load).
    /// </summary>
    internal static void Step(World world, PopulationData data) =>
        world.Players.Peace.Expire(world.Tick, o => data.Relations.Treaty(o.From, o.To) != FactionTreaty.War);

    /// <summary>
    /// The human faction at <paramref name="index"/> when it is started and not <paramref name="own"/>; null otherwise.
    /// </summary>
    static PlayerFaction? Other(World world, PlayerFaction own, int index) =>
        world.Players.Of(index) is { Exists: true } other && other != own ? other : null;

    #endregion

    #region War and peace

    /// <summary>
    /// <paramref name="own"/> declares war on <paramref name="other"/>: their treaty becomes war and the offers between them close.
    /// </summary>
    static void DeclareWar(World world, PopulationData data, PlayerFaction own, PlayerFaction other, bool automatic = false)
    {
        if (data.Relations.Treaty(own.Index, other.Index) == FactionTreaty.War)
        {
            if (!automatic) world.Post(own, Loc.Tr("You are already at war with {1}.", Label(data, other)));
            return;
        }

        data.Relations.SetTreaty(own.Index, other.Index, FactionTreaty.War);
        world.Players.Peace.RemoveBetween(own.Index, other.Index);
        Tell(world, own, other, Loc.Tr("{1} declared war on {2}.", Label(data, own), Label(data, other)));
    }

    /// <summary>
    /// <paramref name="own"/>, at war with <paramref name="other"/>, offers it peace, or makes peace when <paramref name="other"/> offered it already.
    /// </summary>
    static void OfferPeace(World world, PopulationData data, PlayerFaction own, PlayerFaction other)
    {
        if (data.Relations.Treaty(own.Index, other.Index) != FactionTreaty.War)
        {
            world.Post(own, Loc.Tr("You are not at war with {1}.", Label(data, other)));
            return;
        }

        if (world.Players.Peace.Has(other.Index, own.Index))
        {
            MakePeace(world, data, own, other);
            return;
        }

        long expires = world.Tick + (long)(PeaceOffers.LifeSeconds / world.Settings.TickSeconds);
        world.Players.Peace.Add(new PeaceOffer(own.Index, other.Index, expires));
        world.Post(own, Loc.Tr("Offered peace to {1}.", Label(data, other)));
        world.Post(other, Loc.Tr("{1} offers peace. Accept or decline in the faction window.", Label(data, own)));
    }

    /// <summary>
    /// The two factions are neutral again: the offers between them close and their characters' fights against each other end.
    /// </summary>
    static void MakePeace(World world, PopulationData data, PlayerFaction own, PlayerFaction other)
    {
        data.Relations.SetTreaty(own.Index, other.Index, FactionTreaty.Neutral);
        world.Players.Peace.RemoveBetween(own.Index, other.Index);
        world.SystemOf<Combat.CombatSystem>()?.EndFightsBetween(world, own.Index, other.Index);
        Tell(world, own, other, Loc.Tr("{1} and {2} made peace.", Label(data, own), Label(data, other)));
    }

    #endregion

    #region Messages

    /// <summary>
    /// The name of <paramref name="faction"/> as the messages give it.
    /// </summary>
    static string Label(PopulationData data, PlayerFaction faction) => ClanMembership.FactionLabel(data, faction);

    /// <summary>
    /// Posts <paramref name="text"/> to both factions.
    /// </summary>
    static void Tell(World world, PlayerFaction a, PlayerFaction b, string text)
    {
        world.Post(a, text);
        world.Post(b, text);
    }

    #endregion
}
