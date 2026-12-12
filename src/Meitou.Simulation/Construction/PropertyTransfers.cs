using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Construction;

/// <summary>
/// The property a seat's inspected building belongs to, as its faction may give it (<see cref="WorldSnapshot.InspectedProperty"/>).
/// </summary>
/// <param name="Building">The inspected building it was found from.</param>
/// <param name="Property">The property.</param>
/// <param name="Name">Its name.</param>
/// <param name="Preview">What a gift of it includes now.</param>
public sealed record PropertyListing(string Building, PropertyRef Property, string Name, PropertyPreview Preview);

/// <summary>
/// Giving a property to another human faction (<see cref="PropertyCommand"/>; docs/simulation.md "Property transfer", <b>Engine</b>): a seat of the
/// owning faction offers it to another human faction played by a seat, a seat of that faction accepts or declines, a seat of the offering faction
/// may withdraw it, and it lapses. Acceptance checks again that the offering faction owns the property and that what it includes is what was
/// offered, then gives all of it in one step (<see cref="Give"/>) or nothing. Inputs phase, in any mode; a refusal is posted to the seat's faction.
/// </summary>
static class PropertyTransfers
{
    #region Commands

    /// <summary>
    /// Applies <paramref name="command"/> for the seat that gave it.
    /// </summary>
    internal static void Apply(World world, PopulationData data, PropertyCommand command)
    {
        if (world.Players.SeatOf(command) is not { } seat) return;

        switch (command)
        {
            case PropertyOfferCommand offer:
                Offer(world, data, seat, offer);
                break;
            case PropertyAcceptCommand accept:
                Accept(world, data, seat, accept);
                break;
            case PropertyDeclineCommand decline:
                Decline(world, seat, decline);
                break;
            case PropertyCancelCommand cancel:
                Cancel(world, seat, cancel);
                break;
        }
    }

    /// <summary>
    /// Advances the offers: the ones that lapsed close, and once the buildings changed, the ones whose property changed or is no longer the
    /// offering faction's are void.
    /// </summary>
    internal static void Step(World world)
    {
        var offers = world.Players.Offers;
        offers.Expire(world.Tick);
        if (offers.Pending.Count == 0 || offers.CheckedRevision == world.Buildings.Revision) return;

        offers.CheckedRevision = world.Buildings.Revision;
        foreach (var offer in offers.Pending.ToList())
        {
            if (Current(world, offer) is not null) continue;

            offers.Remove(offer.Id);
            Tell(world, offer, Loc.Tr("The offer of {1} is void: the property changed.", offer.Name));
        }
    }

    /// <summary>
    /// The property <paramref name="building"/> belongs to as <paramref name="faction"/> may give it, with its preview; null for none, and while
    /// the world has no other human faction to give it to.
    /// </summary>
    internal static PropertyListing? ListingOf(World world, string? building, int faction)
    {
        if (building is null || world.Players.Factions.Count < 2) return null;
        if (PropertyScope.RefOf(world, building, faction) is not { } property || PropertyScope.Of(world, property, faction) is not { } scope)
            return null;

        return new PropertyListing(building, property, scope.Name, scope.Preview(world));
    }

    #endregion

    #region Offering

    /// <summary>
    /// Offers the property to the recipient faction.
    /// </summary>
    static void Offer(World world, PopulationData data, PlayerSeat seat, PropertyOfferCommand command)
    {
        var from = seat.Faction;
        if (PropertyScope.Of(world, command.Property, from.Index) is not { } scope)
        {
            world.Post(command, Loc.Tr("Your faction cannot give that away."));
            return;
        }

        if (Recipient(world, from, command.Recipient) is not { } to)
        {
            world.Post(command, Loc.Tr("There is no other player faction to give it to."));
            return;
        }

        long expires = world.Tick + (long)(PropertyOffers.LifeSeconds / world.Settings.TickSeconds);
        var offers = world.Players.Offers;
        offers.Add(new PropertyOffer(offers.NextId(), command.Property, scope.Name, from.Index, IdOf(data, from), to.Index, IdOf(data, to), seat.Id,
            expires, scope.Preview(world), scope.Fingerprint));
        world.Post(from, Loc.Tr("Offered {1} to {2}.", scope.Name, ClanMembership.FactionLabel(data, to)));
        world.Post(to, Loc.Tr("{1} offers you {2}. Accept or decline in the faction window.", ClanMembership.FactionLabel(data, from), scope.Name));
    }

    /// <summary>
    /// The human faction at <paramref name="index"/> when it can take a gift from <paramref name="from"/>: another faction than the giver's, started,
    /// and played by a seat; null otherwise.
    /// </summary>
    static PlayerFaction? Recipient(World world, PlayerFaction from, int index)
    {
        if (world.Players.Of(index) is not { Exists: true } to || to == from) return null;

        return world.Players.SeatsOf(to) > 0 ? to : null;
    }

    /// <summary>
    /// The string id of human faction <paramref name="faction"/> (the game data's, or a clan's).
    /// </summary>
    static string IdOf(PopulationData data, PlayerFaction faction) => data.Relations.FactionOf(faction.Index)?.Id ?? "";

    /// <summary>
    /// Withdraws an offer of the seat's faction.
    /// </summary>
    static void Cancel(World world, PlayerSeat seat, PropertyCancelCommand command)
    {
        if (world.Players.Offers.Find(command.Offer) is not { } offer || offer.From != seat.Faction.Index)
        {
            world.Post(command, Loc.Tr("There is no such offer to withdraw."));
            return;
        }

        world.Players.Offers.Remove(offer.Id);
        Tell(world, offer, Loc.Tr("The offer of {1} was withdrawn.", offer.Name));
    }

    #endregion

    #region Answering

    /// <summary>
    /// Turns down an offer made to the seat's faction.
    /// </summary>
    static void Decline(World world, PlayerSeat seat, PropertyDeclineCommand command)
    {
        if (world.Players.Offers.Find(command.Offer) is not { } offer || offer.To != seat.Faction.Index)
        {
            world.Post(command, Loc.Tr("There is no such offer to decline."));
            return;
        }

        world.Players.Offers.Remove(offer.Id);
        Tell(world, offer, Loc.Tr("The offer of {1} was declined.", offer.Name));
    }

    /// <summary>
    /// Takes an offer made to the seat's faction: checks it again and gives the property, or voids the offer.
    /// </summary>
    static void Accept(World world, PopulationData data, PlayerSeat seat, PropertyAcceptCommand command)
    {
        var offers = world.Players.Offers;
        if (offers.Find(command.Offer) is not { } offer || offer.Property != command.Property || offer.To != seat.Faction.Index)
        {
            world.Post(command, Loc.Tr("The offer is no longer open."));
            return;
        }

        offers.Remove(offer.Id);
        if (!SameFactions(world, data, offer) || Current(world, offer) is not { } scope)
        {
            Tell(world, offer, Loc.Tr("The offer of {1} is void: the property changed.", offer.Name));
            return;
        }

        Give(world, scope, offer.To);
        Tell(world, offer, Loc.Tr("{1} now belongs to {2}.", offer.Name, ClanMembership.FactionLabel(data, seat.Faction)));
    }

    /// <summary>
    /// Whether the offer's two factions are still the human factions it named (by index and string id).
    /// </summary>
    static bool SameFactions(World world, PopulationData data, PropertyOffer offer) =>
        world.Players.Of(offer.From) is { } from && IdOf(data, from) == offer.FromId
        && world.Players.Of(offer.To) is { Exists: true } to && IdOf(data, to) == offer.ToId;

    /// <summary>
    /// The scope of the offer's property while the offering faction still owns it as offered (the same fingerprint); null when not.
    /// </summary>
    static PropertyScope? Current(World world, PropertyOffer offer) =>
        PropertyScope.Of(world, offer.Property, offer.From) is { } scope && scope.Fingerprint == offer.Scope ? scope : null;

    /// <summary>
    /// Posts <paramref name="text"/> to both factions of the offer.
    /// </summary>
    static void Tell(World world, PropertyOffer offer, string text)
    {
        if (world.Players.Of(offer.From) is { } from) world.Post(from, text);
        if (world.Players.Of(offer.To) is { } to && to.Index != offer.From) world.Post(to, text);
    }

    #endregion

    #region Giving

    /// <summary>
    /// Gives everything <paramref name="scope"/> includes to <paramref name="to"/> in one step: the sites, their fixtures and the rocks change
    /// owner, a house's own fixtures and item slots, an outpost keeps its number and drops its save instance; the giver's open windows on them close,
    /// a home among them is looked for again, and the other offers of it are void.
    /// </summary>
    internal static void Give(World world, PropertyScope scope, int to)
    {
        var ids = scope.Ids.ToHashSet(StringComparer.Ordinal);
        CloseWindows(world, scope.Owner, ids);

        foreach (var site in scope.Sites)
        {
            site.Owner = to;
            world.Fixtures.GiveFixtures(site.Id, to);
        }

        foreach (var rock in scope.Rocks) rock.Owner = to;
        if (!scope.Property.IsOutpost) world.Fixtures.GiveHouse(world, scope.Property.Building, to);
        scope.Town?.GiveTo(to);

        ForgetHomes(world, ids);
        world.Buildings.Changed();
    }

    /// <summary>
    /// Closes the container and machine windows the seats of <paramref name="owner"/> have open on a building given away.
    /// </summary>
    static void CloseWindows(World world, int owner, HashSet<string> ids)
    {
        foreach (var seat in world.Players.Seats)
        {
            if (seat.Faction.Index == owner && seat.OpenContainer is { } open && ids.Contains(open)) world.CloseInventories(seat);
        }
    }

    /// <summary>
    /// A faction whose home was given away has none until <see cref="Player.PlayerHome"/> finds one again.
    /// </summary>
    static void ForgetHomes(World world, HashSet<string> ids)
    {
        foreach (var faction in world.Players.Factions)
        {
            if (faction.Home is { } home && ids.Contains(home)) faction.Home = null;
        }
    }

    #endregion
}
