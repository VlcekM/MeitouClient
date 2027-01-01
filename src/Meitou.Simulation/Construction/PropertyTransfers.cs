using System.Numerics;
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
/// Giving a property to another human faction (<see cref="PropertyCommand"/>; docs/simulation.md "Property transfer", <b>Engine</b>): a leader of the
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
            case PropertyClaimCommand claim:
                Claim(world, seat, claim);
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
    /// The house of an outpost <paramref name="building"/> is, or stands in, as <paramref name="faction"/> may sell it on the house market when the
    /// faction owns the whole outpost (<see cref="ListingOf"/> gives the outpost then; docs/simulation.md "Eminent domain"); null otherwise.
    /// </summary>
    internal static PropertyListing? SaleListingOf(World world, string? building, int faction)
    {
        if (building is null || world.Players.Factions.Count < 2) return null;
        if (PropertyScope.RefOf(world, building, faction) is not { IsOutpost: true }) return null;
        if (PropertyScope.PlotRefOf(world, building, faction) is not { } plot || world.Players.Locks(plot)) return null;
        if (PropertyScope.Of(world, plot, faction) is not { } scope) return null;

        return new PropertyListing(building, plot, scope.Name, scope.Preview(world));
    }

    /// <summary>
    /// The property <paramref name="building"/> belongs to as <paramref name="faction"/> may give it, with its preview; null for none, and while
    /// the world has no other human faction to give it to.
    /// </summary>
    internal static PropertyListing? ListingOf(World world, string? building, int faction)
    {
        if (building is null || world.Players.Factions.Count < 2) return null;
        if (PropertyScope.RefOf(world, building, faction) is not { } property || world.Players.Locks(property)) return null;
        if (PropertyScope.Of(world, property, faction) is not { } scope) return null;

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
        if (!Leadership.Leads(seat) || world.Players.Locks(command.Property)
            || PropertyScope.Of(world, command.Property, from.Index) is not { } scope)
        {
            world.Post(command, Loc.Tr("Your faction cannot give that away."));
            return;
        }

        if (Recipient(world, from, command.Recipient) is not { } to)
        {
            world.Post(command, Loc.Tr("There is no other player faction to give it to."));
            return;
        }

        long expires = world.Tick + (long)(PropertyOffers.LifeSeconds / world.TickSeconds);
        var offers = world.Players.Offers;
        offers.Add(new PropertyOffer(offers.NextId(), command.Property, scope.Name, from.Index, IdOf(data, from), to.Index, IdOf(data, to), seat.Id,
            expires, scope.Preview(world), scope.Fingerprint));
        world.Post(from, Loc.Tr("Offered {1} to {2}.", scope.Name, ClanMembership.FactionLabel(data, to)));
        world.Post(to, Loc.Tr("{1} offers you {2}. Accept or decline on the Members tab.", ClanMembership.FactionLabel(data, from), scope.Name));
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

    #region Claiming

    /// <summary>
    /// How near a building of an abandoned property a character of the claiming faction must stand, in world units (from the building's place).
    /// </summary>
    public const float ClaimReach = 1000;

    /// <summary>
    /// The abandoned property <paramref name="building"/> belongs to, as <paramref name="faction"/> may claim it, with what it includes; null for none
    /// (a building no dissolved clan owns), and for a faction that is not a started human one.
    /// </summary>
    internal static PropertyListing? ClaimListingOf(World world, string? building, int faction)
    {
        if (building is null || world.Players.Of(faction) is not { Exists: true, Dissolved: false }) return null;
        if (AbandonedOwner(world, building) is not { } owner) return null;
        if (PropertyScope.RefOf(world, building, owner) is not { } property || world.Players.Locks(property)) return null;
        if (PropertyScope.Of(world, property, owner) is not { } scope) return null;

        return new PropertyListing(building, property, scope.Name, scope.Preview(world));
    }

    /// <summary>
    /// Gives the seat's faction an abandoned property when a character of it stands near enough; else posts why not.
    /// </summary>
    static void Claim(World world, PlayerSeat seat, PropertyClaimCommand command)
    {
        if (seat.Faction is not { Exists: true, Dissolved: false } claimer || AbandonedScope(world, command.Property) is not { } scope)
        {
            world.Post(command, Loc.Tr("Nobody can claim that."));
            return;
        }
        if (!Near(world, claimer.Index, scope))
        {
            world.Post(command, Loc.Tr("A character of your faction must be near it to claim it."));
            return;
        }

        if (HouseCap.Refuses(world, scope.Property.Building, claimer.Index, command)) return;

        Give(world, scope, claimer.Index);
        world.Post(claimer, Loc.Tr("{1} claimed {2}.", seat.Name, scope.Name));
        world.Events.Line(world, "relations", $"{seat.Name} claimed {scope.Name} for faction {claimer.Index} from dissolved faction {scope.Owner}");
    }

    /// <summary>
    /// The dissolved clan that owns <paramref name="building"/> (a site's owner, else a town house's), or null.
    /// </summary>
    static int? AbandonedOwner(World world, string building)
    {
        int owner = world.Buildings.Find(building) is { } site ? site.Owner : world.Fixtures.OwnerOf(building);
        return world.Players.Of(owner) is { Dissolved: true } ? owner : null;
    }

    /// <summary>
    /// The scope of <paramref name="property"/> while a dissolved clan owns it; null otherwise.
    /// </summary>
    static PropertyScope? AbandonedScope(World world, PropertyRef property)
    {
        int owner = property.OwnerIn(world);
        if (world.Players.Of(owner) is not { Dissolved: true } || world.Players.Locks(property)) return null;

        return PropertyScope.Of(world, property, owner);
    }

    /// <summary>
    /// Whether a living character of faction <paramref name="faction"/> stands within <see cref="ClaimReach"/> (on the ground plane) of the house or of
    /// a building of <paramref name="scope"/>.
    /// </summary>
    static bool Near(World world, int faction, PropertyScope scope)
    {
        var places = scope.Sites.Select(static s => s.Position).ToList();
        if (scope.Property.IsHouse && world.Fixtures.PropertyPosition(scope.Property.Building) is { } house) places.Add(house);

        var table = world.Characters;
        for (int i = 0; i < table.HighWater; i++)
        {
            if (!table.Next[i].Alive || table.Cold(i) is not { DiedTick: < 0 } cold || cold.Faction != faction) continue;

            var at = table.Next[i].Position;
            if (places.Exists(p => InReach(p, at))) return true;
        }

        return false;
    }

    /// <summary>
    /// Whether <paramref name="at"/> is within <see cref="ClaimReach"/> of <paramref name="place"/> on the ground plane.
    /// </summary>
    static bool InReach(Vector3 place, Vector3 at) => Vector2.DistanceSquared(new(place.X, place.Z), new(at.X, at.Z)) <= ClaimReach * ClaimReach;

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

        if (HouseCap.Refuses(world, offer.Property.Building, offer.To, command)) return;

        offers.Remove(offer.Id);
        if (!Authorized(world, data, offer))
        {
            Tell(world, offer, Loc.Tr("The offer is no longer open."));
            return;
        }

        if (Current(world, offer) is not { } scope)
        {
            Tell(world, offer, Loc.Tr("The offer of {1} is void: the property changed.", offer.Name));
            return;
        }

        Give(world, scope, offer.To);
        Tell(world, offer, Loc.Tr("{1} now belongs to {2}.", offer.Name, ClanMembership.FactionLabel(data, seat.Faction)));
    }

    /// <summary>
    /// Whether the factions are still the ones named and the offering player still leads the giver.
    /// </summary>
    static bool Authorized(World world, PopulationData data, PropertyOffer offer) =>
        world.Players.Of(offer.From) is { } from && IdOf(data, from) == offer.FromId
        && world.Players.Seat(offer.Seat) is { } giver && giver.Faction == from && Leadership.Leads(giver)
        && world.Players.Of(offer.To) is { Exists: true } to && IdOf(data, to) == offer.ToId;

    /// <summary>
    /// The scope of the offer's property while the offering faction still owns it as offered (the same fingerprint) and no reclaim's notice holds
    /// it; null when not.
    /// </summary>
    static PropertyScope? Current(World world, PropertyOffer offer) =>
        PropertyScope.Of(world, offer.Property, offer.From) is { } scope && scope.Fingerprint == offer.Scope
        && !world.Players.Locks(offer.Property)
            ? scope
            : null;

    /// <summary>
    /// Posts <paramref name="text"/> to both factions of the offer.
    /// </summary>
    static void Tell(World world, PropertyOffer offer, string text)
    {
        if (world.Players.Of(offer.From) is { } from) world.Post(from, text);
        if (world.Players.Of(offer.To) is { } to && to.Index != offer.From) world.Post(to, text);
    }

    #endregion

    #region Operator

    /// <summary>
    /// A server operator gives a property to the human faction <paramref name="to"/> at once, whoever owns it (RCON <c>property</c>,
    /// docs/dedicated-server.md "RCON"): <paramref name="target"/> is a building's instance id (the house it is or stands in, else its outpost, else
    /// the outpost building it is), or an outpost's town number or name. Both factions are told as an accepted offer tells them. The property's
    /// name, or null with <paramref name="error"/> saying why not.
    /// </summary>
    internal static string? OperatorGive(World world, PopulationData data, string target, int to, out string error)
    {
        if (world.Players.Of(to) is not { Exists: true, Dissolved: false } recipient)
        {
            error = "the recipient is no started human faction";
            return null;
        }

        if (OperatorScope(world, data, target, out error) is not { } scope) return null;
        if (scope.Owner == to)
        {
            error = $"{scope.Name} already belongs to them";
            return null;
        }

        int from = scope.Owner;
        world.RunOperatorStep(() => Give(world, scope, to));

        string text = Loc.Tr("{1} now belongs to {2}.", scope.Name, ClanMembership.FactionLabel(data, recipient));
        world.Post(recipient, text);
        if (world.Players.Of(from) is { } former) world.Post(former, text);
        world.Events.Line(world, "relations", $"the server gave {scope.Name} from faction {from} to faction {to}");
        return scope.Name;
    }

    /// <summary>
    /// The scope of the property an operator's <paramref name="target"/> names, as its owner holds it; null with <paramref name="error"/> when it
    /// names none, an offer or sale holds it, or it cannot be given.
    /// </summary>
    static PropertyScope? OperatorScope(World world, PopulationData data, string target, out string error)
    {
        if (OperatorRef(world, data, target, out error) is not { } property) return null;
        if (world.Players.Locks(property))
        {
            error = "an offer, sale or reclaim holds it";
            return null;
        }

        if (PropertyScope.Of(world, property, property.OwnerIn(world)) is { } scope) return scope;

        error = "that property cannot be given";
        return null;
    }

    /// <summary>
    /// The property <paramref name="target"/> names: the one a building instance belongs to as its owner holds it, else an outpost by the town
    /// number or name <see cref="Towns.TownReport.Find"/> takes (as <c>towns</c> lists them); null with <paramref name="error"/> otherwise.
    /// </summary>
    static PropertyRef? OperatorRef(World world, PopulationData data, string target, out string error)
    {
        error = "";
        int owner = world.Buildings.Find(target) is { } site ? site.Owner : world.Fixtures.OwnerOf(target);
        if (PropertyScope.RefOf(world, target, owner) is { } held) return held;

        var town = Towns.TownReport.Find(world, data, target, out _);
        if (town?.Outpost is { Twin: false } outpost) return PropertyRef.Outpost(outpost.Number);

        error = town is null ? $"no outpost or building '{target}'" : $"{town.Name} is a placed town, nobody's property";
        return null;
    }

    #endregion

    #region Giving

    /// <summary>
    /// Transfers all outposts, town houses, standalone buildings and claimed rocks owned by <paramref name="from"/> to <paramref name="to"/> (used
    /// when a solo player joins another clan). Locked properties (under active reclaim or lease) are skipped. Returns the number of properties
    /// (outposts and houses) transferred.
    /// </summary>
    internal static int TransferAll(World world, int from, int to)
    {
        if (from == to || from < 0 || to < 0) return 0;

        int transferred = 0;
        foreach (var town in world.Buildings.Towns.ToList())
        {
            if (town.Twin || town.Owner != from) continue;
            if (PropertyScope.Of(world, PropertyRef.Outpost(town.Number), from) is not { } scope) continue;

            Give(world, scope, to);
            transferred++;
        }

        foreach (string house in world.Fixtures.OwnedHouses(from))
        {
            if (world.Players.Locked(house)) continue;
            if (PropertyScope.Of(world, PropertyRef.House(house), from) is not { } scope) continue;

            Give(world, scope, to);
            transferred++;
        }

        bool movedExtras = false;
        var extraIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var site in world.Buildings.All)
        {
            if (site.Owner != from || world.Players.Locked(site.Id)) continue;

            GiveSite(world, site, to);
            extraIds.Add(site.Id);
            movedExtras = true;
        }

        if (movedExtras)
        {
            CloseWindows(world, from, extraIds);
            ForgetHomes(world, extraIds);
            world.Buildings.Changed();
        }

        return transferred;
    }

    /// <summary>
    /// Gives everything <paramref name="scope"/> includes to <paramref name="to"/> in one step: the sites, their fixtures and the rocks change
    /// owner, a house's own fixtures, item slots and any leftover sites standing in or on a house or plot (<see cref="GiveContents"/>), an outpost
    /// keeps its number and drops its save instance; the giver's open windows on them close, a home among them is looked for again, and the other
    /// offers of it are void.
    /// </summary>
    internal static void Give(World world, PropertyScope scope, int to)
    {
        var ids = scope.Ids.ToHashSet(StringComparer.Ordinal);
        CloseWindows(world, scope.Owner, ids);
        bool claimed = world.Players.Of(scope.Owner) is { Dissolved: true };

        foreach (var site in scope.Sites)
        {
            if (claimed)
            {
                site.ExpiryUnixSeconds = 0;
                site.ExpiryGameHours = 0;
            }

            GiveSite(world, site, to);
        }

        foreach (var rock in scope.Rocks) rock.Owner = to;
        if (scope.Property.IsHouse)
        {
            world.Players.Reclaims.ForgetDeed(scope.Property.Building);
            world.Fixtures.GiveHouse(world, scope.Property.Building, to);
        }
        if (scope.Property.IsHouse || scope.Property.IsPlot) GiveContents(world, scope.Property.Building, to);
        scope.Town?.GiveTo(to);

        ForgetHomes(world, ids);
        world.Buildings.Changed();
    }

    /// <summary>
    /// Gives every site standing in or on house or plot <paramref name="building"/> to <paramref name="buyer"/>, whoever owned it: a city or
    /// player transferring a house includes what an earlier owner left in it (docs/simulation.md "Town house purchases", "Property transfer").
    /// </summary>
    internal static void GiveContents(World world, string building, int buyer)
    {
        var sites = PropertyScope.ContentsOf(world, building).Where(s => s.Owner != buyer).ToList();
        if (sites.Count == 0) return;

        var ids = sites.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        foreach (int owner in sites.Select(s => s.Owner).Distinct()) CloseWindows(world, owner, ids);
        foreach (var site in sites) GiveSite(world, site, buyer);

        ForgetHomes(world, ids);
        world.Buildings.Changed();
    }

    /// <summary>
    /// The one way a site given away changes its owner; never set <see cref="BuildSite.Owner"/> alone there: its fixtures go along, and a deed or an
    /// offer of it is void. The caller closes the giver's windows and has the homes looked for again.
    /// </summary>
    static void GiveSite(World world, BuildSite site, int to)
    {
        site.Owner = to;
        world.Players.Reclaims.ForgetDeed(site.Id);
        world.Players.Exchange.ForgetSite(site);
        world.Fixtures.GiveFixtures(site.Id, to);
    }

    /// <summary>
    /// Buildings <paramref name="ids"/> are <paramref name="owner"/>'s no more: its open windows on them close and a home among them is forgotten.
    /// </summary>
    internal static void Leave(World world, int owner, HashSet<string> ids)
    {
        CloseWindows(world, owner, ids);
        ForgetHomes(world, ids);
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
