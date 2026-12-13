using Meitou.Data.Gameplay;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Factions;

/// <summary>
/// War and peace between human factions (<see cref="DiplomacyCommand"/>; docs/simulation.md "War and peace", <b>Engine</b>): a seat's faction declares
/// war on another alone (with mutual war, <see cref="PlayerRoster.MutualWar"/>, war takes both as peace does), but peace takes both: one offers it,
/// the other accepts by offering it back, or declines. Peace makes them neutral and ends the fights between their characters. Inputs phase; a
/// refusal is posted to the seat's faction, the changes to both.
/// </summary>
static class Diplomacy
{
    #region Commands

    /// <summary>
    /// Applies <paramref name="command"/> for the seat that gave it.
    /// </summary>
    internal static void Apply(World world, PopulationData data, DiplomacyCommand command)
    {
        if (world.Players.SeatOf(command) is not { Faction: { Exists: true } own } seat) return;
        if (command is DeclareWarCommand && !Leadership.MayDeclareWar(seat))
        {
            world.Post(command, Leadership.WarRefusal());
            return;
        }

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
                Withdraw(world, data, own, other);
                break;
            case DeclinePeaceCommand:
                Decline(world, data, own, other);
                break;
        }
    }

    /// <summary>
    /// The host turns mutual war on or off; every human faction is told, and turning it on ends the fights between factions not at war.
    /// </summary>
    internal static void SetMutualWar(World world, bool on)
    {
        if (world.Players.MutualWar == on) return;

        world.Players.MutualWar = on;
        if (on) ClanShield.EndFights(world);
        world.PostAll(on
            ? Loc.Tr("Mutual war is on: a war starts only when both factions declare it, and factions not at war cannot attack or rob each other.")
            : Loc.Tr("Mutual war is off: a faction may declare war alone."));
    }

    /// <summary>
    /// A successful unprovoked attack between clans declares war once, including when several attackers start together.
    /// </summary>
    internal static void Provoke(World world, CharacterCold attacker, CharacterCold target)
    {
        if (world.Players.Mode != PlayerMode.FreeClans || world.Players.MutualWar || !attacker.IsPlayer || !target.IsPlayer) return;
        if (world.Players.OfCharacter(attacker) is not { Exists: true } own) return;
        if (Other(world, own, target.Faction) is not { } other) return;
        if (world.SystemOf<PopulationSystem>() is not { Data: var data }) return;

        DeclareWar(world, data, own, other, automatic: true);
    }

    /// <summary>
    /// Whether the attack <paramref name="order"/> on <paramref name="target"/> may go ahead: an unprovoked attack that would declare war
    /// (<see cref="Provoke"/>) needs a seat that may declare it (<see cref="Leadership.MayDeclareWar"/>); refused, it is posted to the seat's faction.
    /// </summary>
    internal static bool MayProvoke(World world, SimCommand order, CharacterId target)
    {
        var players = world.Players;
        if (players.Mode != PlayerMode.FreeClans || players.MutualWar) return true;
        if (players.SeatOf(order) is not { } seat || Leadership.MayDeclareWar(seat)) return true;

        var table = world.Characters;
        if (!table.TryResolveNext(target, out int slot) || table.Cold(slot) is not { IsPlayer: true } victim) return true;
        if (Other(world, seat.Faction, victim.Faction) is not { } other) return true;
        if (world.SystemOf<PopulationSystem>() is not { Data: var data }) return true;
        if (data.Relations.Treaty(seat.Faction.Index, other.Index) == FactionTreaty.War) return true;

        world.Post(order, Leadership.WarRefusal());
        return false;
    }

    /// <summary>
    /// Closes the offers that lapsed, the peace offers between factions no longer at war (the host's treaty, a load) and the war offers between
    /// factions at war already, or all of them once mutual war is off.
    /// </summary>
    internal static void Step(World world, PopulationData data) => world.Players.Peace.Expire(world.Tick, o => Void(world, data, o));

    /// <summary>
    /// The human faction at <paramref name="index"/> when it is started and not <paramref name="own"/>; null otherwise.
    /// </summary>
    static PlayerFaction? Other(World world, PlayerFaction own, int index) =>
        world.Players.Of(index) is { Exists: true } other && other != own ? other : null;

    /// <summary>
    /// Whether <paramref name="offer"/> no longer stands: a war offer between factions at war or without mutual war, a peace offer between factions
    /// not at war.
    /// </summary>
    static bool Void(World world, PopulationData data, PeaceOffer offer)
    {
        bool atWar = data.Relations.Treaty(offer.From, offer.To) == FactionTreaty.War;
        return offer.War ? atWar || !world.Players.MutualWar : !atWar;
    }

    #endregion

    #region War and peace

    /// <summary>
    /// <paramref name="own"/> declares war on <paramref name="other"/>: their treaty becomes war and the offers between them close; with mutual war
    /// it offers war instead (<see cref="OfferWar"/>).
    /// </summary>
    static void DeclareWar(World world, PopulationData data, PlayerFaction own, PlayerFaction other, bool automatic = false)
    {
        if (data.Relations.Treaty(own.Index, other.Index) == FactionTreaty.War)
        {
            if (!automatic) world.Post(own, Loc.Tr("You are already at war with {1}.", Label(data, other)));
            return;
        }

        if (world.Players.MutualWar)
        {
            OfferWar(world, data, own, other);
            return;
        }

        StartWar(world, data, own, other, Loc.Tr("{1} declared war on {2}.", Label(data, own), Label(data, other)));
    }

    /// <summary>
    /// With mutual war, <paramref name="own"/> offers <paramref name="other"/> war, or starts it when <paramref name="other"/> offered it already.
    /// </summary>
    static void OfferWar(World world, PopulationData data, PlayerFaction own, PlayerFaction other)
    {
        if (world.Players.Peace.Find(other.Index, own.Index) is { War: true })
        {
            StartWar(world, data, own, other, Loc.Tr("{1} and {2} are now at war.", Label(data, own), Label(data, other)));
            return;
        }

        world.Players.Peace.Add(new PeaceOffer(own.Index, other.Index, Expiry(world)) { War = true });
        world.Post(own, Loc.Tr("Declared war on {1}. It starts when they declare war too.", Label(data, other)));
        world.Post(other, Loc.Tr("{1} declares war on you. Declare war back in the faction window to start it, or decline.", Label(data, own)));
    }

    /// <summary>
    /// The two factions are at war: the offers between them close and <paramref name="text"/> is posted to both.
    /// </summary>
    static void StartWar(World world, PopulationData data, PlayerFaction own, PlayerFaction other, string text)
    {
        data.Relations.SetTreaty(own.Index, other.Index, FactionTreaty.War);
        world.Players.Peace.RemoveBetween(own.Index, other.Index);
        Tell(world, own, other, text);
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

        if (world.Players.Peace.Find(other.Index, own.Index) is { War: false })
        {
            MakePeace(world, data, own, other);
            return;
        }

        world.Players.Peace.Add(new PeaceOffer(own.Index, other.Index, Expiry(world)));
        world.Post(own, Loc.Tr("Offered peace to {1}.", Label(data, other)));
        world.Post(other, Loc.Tr("{1} offers peace. Accept or decline in the faction window.", Label(data, own)));
    }

    /// <summary>
    /// <paramref name="own"/> withdraws its open peace or war offer to <paramref name="other"/>.
    /// </summary>
    static void Withdraw(World world, PopulationData data, PlayerFaction own, PlayerFaction other)
    {
        if (world.Players.Peace.Find(own.Index, other.Index) is not { } offer) return;

        world.Players.Peace.Remove(own.Index, other.Index);
        string text = offer.War
            ? Loc.Tr("{1} withdrew its war declaration on {2}.", Label(data, own), Label(data, other))
            : Loc.Tr("{1} withdrew its peace offer to {2}.", Label(data, own), Label(data, other));
        Tell(world, own, other, text);
    }

    /// <summary>
    /// <paramref name="own"/> turns down the peace or war <paramref name="other"/> offered it.
    /// </summary>
    static void Decline(World world, PopulationData data, PlayerFaction own, PlayerFaction other)
    {
        if (world.Players.Peace.Find(other.Index, own.Index) is not { } offer) return;

        world.Players.Peace.Remove(other.Index, own.Index);
        string text = offer.War
            ? Loc.Tr("{1} declined war with {2}.", Label(data, own), Label(data, other))
            : Loc.Tr("{1} declined peace with {2}.", Label(data, own), Label(data, other));
        Tell(world, own, other, text);
    }

    /// <summary>
    /// The tick an offer made now lapses at (<see cref="PeaceOffers.LifeSeconds"/> on).
    /// </summary>
    static long Expiry(World world) => world.Tick + (long)(PeaceOffers.LifeSeconds / world.Settings.TickSeconds);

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
