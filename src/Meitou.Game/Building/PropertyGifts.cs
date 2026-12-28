using System.Globalization;
using Meitou.Game.Ui;
using Meitou.Simulation;
using Meitou.Simulation.Construction;

namespace Meitou.Game.Building;

/// <summary>
/// The selected building panel's property lines (docs/simulation.md "Property transfer", <b>Engine</b>, Meitou only), in both UI modes: on a building
/// of a property the viewer's faction may give (<see cref="WorldSnapshot.InspectedProperty"/>: a bought house or what stands in it, a building of an
/// outpost the faction built) a Give button, which asks with a preview of what the gift includes and which faction gets it, and sends
/// <see cref="PropertyOfferCommand"/>; while an offer of it is open, Withdraw. For owned town houses in multiplayer, Sell / Unlist buttons manage
/// global market listings (<see cref="HouseMarket"/>), with Rent out where the server has landlords (docs/simulation.md "Renting"), and inspecting
/// another faction's listed house shows a Buy or Rent button. On a building a dissolved
/// clan abandoned (<see cref="WorldSnapshot.ClaimableProperty"/>, docs/simulation.md "Dissolved clans") a Claim button, which sends
/// <see cref="PropertyClaimCommand"/>. It reads the snapshot, so it works on a replica as in a world.
/// </summary>
sealed class PropertyGifts(PlayerInterface player)
{
    #region Lines

    /// <summary>
    /// The action of the Give button.
    /// </summary>
    internal const string GiveAction = "building-give";

    /// <summary>
    /// The action of the Withdraw button.
    /// </summary>
    internal const string WithdrawAction = "building-give-withdraw";

    /// <summary>
    /// The action of the Claim button.
    /// </summary>
    internal const string ClaimAction = "building-claim";

    /// <summary>
    /// The action of the Sell button that lists an owned town house on the global market.
    /// </summary>
    internal const string SellAction = "building-sell";

    /// <summary>
    /// The action of the Unlist button that removes an owned town house from the global market.
    /// </summary>
    internal const string UnlistAction = "building-unlist";

    /// <summary>
    /// The action of the Buy button on another faction's listed town house.
    /// </summary>
    internal const string BuyListedAction = "building-buy-listed";

    /// <summary>
    /// The action of the Rent out button that lists an owned house for rent on the global market.
    /// </summary>
    internal const string RentOutAction = "building-rent-out";

    /// <summary>
    /// Adds the property lines for the building <paramref name="instance"/>: Claim when abandoned, Buy when listed by another faction, and Sell /
    /// Unlist / Give when owned by the viewer's faction.
    /// </summary>
    internal void AddLines(string instance, List<PlayerInterface.HudLine> stats)
    {
        var snapshot = player.Session.CurrentSnapshot;
        if (Claimable(snapshot, instance) is { } claimable)
        {
            AddClaimLine(claimable, stats);
            return;
        }

        if (FindHouseListing(snapshot, instance) is { } market && market.SellerFaction != snapshot.Viewer.Faction)
        {
            AddBuyListedLine(market, stats);
            return;
        }

        if (Listing(snapshot, instance) is not { } listing) return;

        if (SaleListing(snapshot, instance) is { } sale && ClanTab.Available(snapshot)) AddMarketLine(snapshot, sale, stats);
        if (Recipients(snapshot).Count == 0) return;

        string label = listing.Property.IsOutpost ? Loc.Tr("Give outpost:") : Loc.Tr("Give house:");
        if (OpenOffer(snapshot, listing.Property) is { } offer)
        {
            string tip = Loc.Tr("Offered to {1}. Click to withdraw the offer.", FactionLabel(offer.To));
            stats.Add(new(label, Loc.Tr("Withdraw"), PlayerInterface.MainColour, PlayerInterface.BadBrightColour, tip,
                "meitou:" + WithdrawAction, ButtonWidth: 0.4f));
            return;
        }

        if (!ClanSection.LeadsFaction(snapshot)) return;

        stats.Add(new(label, Loc.Tr("Give"), PlayerInterface.MainColour, PlayerInterface.MainColour, PreviewText(listing.Preview),
            "meitou:" + GiveAction, ButtonWidth: 0.4f));
    }

    /// <summary>
    /// Adds the Buy (or, for a house listed for rent, Rent) button line for another faction's house listing <paramref name="listing"/> on the
    /// global market.
    /// </summary>
    static void AddBuyListedLine(HouseMarketListing listing, List<PlayerInterface.HudLine> stats)
    {
        string tip = TakeTip(listing) + "\n\n" + PreviewText(listing.Preview);
        string label = listing.Rent ? Loc.Tr("For rent:") : "For sale:";
        stats.Add(new(label, PriceText(listing), PlayerInterface.GoodColour, PlayerInterface.GoodColour, tip, "meitou:" + BuyListedAction,
            ButtonWidth: 0.4f));
    }

    /// <summary>
    /// The tooltip of the button that buys or rents another faction's listed house.
    /// </summary>
    internal static string TakeTip(HouseMarketListing listing) => listing.Rent
        ? Loc.Tr("Listed by {1}. Click to rent this house: the first day is paid now, each later day when it falls due.", listing.SellerName)
        : Loc.Tr("Listed by {1}. Click to buy this house.", listing.SellerName);

    /// <summary>
    /// The listing's price as the market shows it: the asking price, or the rent a day.
    /// </summary>
    internal static string PriceText(HouseMarketListing listing) =>
        listing.Rent ? Loc.Tr("c.{1,num} a day", listing.Price) : Loc.Tr("c.{1,num}", listing.Price);

    /// <summary>
    /// The tooltip of the Unlist button of the viewer's own listing.
    /// </summary>
    internal static string UnlistTip(HouseMarketListing listing) => listing.Rent
        ? Loc.Tr("Listed for rent at c.{1,num} a day. Click to remove from the market.", listing.Price)
        : Loc.Tr("Listed for c.{1,num}. Click to remove from the market.", listing.Price);

    /// <summary>
    /// Adds the Sell or Unlist button line for an owned town house <paramref name="listing"/>.
    /// </summary>
    static void AddMarketLine(WorldSnapshot snapshot, PropertyListing listing, List<PlayerInterface.HudLine> stats)
    {
        if (FindHouseListing(snapshot, listing.Property.Building) is { } own && own.SellerFaction == snapshot.Viewer.Faction)
        {
            stats.Add(new(Loc.Tr("Market listing:"), Loc.Tr("Unlist"), PlayerInterface.MainColour, PlayerInterface.BadBrightColour, UnlistTip(own),
                "meitou:" + UnlistAction, ButtonWidth: 0.4f));
            return;
        }

        if (ClanSection.LeadsFaction(snapshot))
        {
            string sellTip = Loc.Tr("List this house on the global market so any player faction can buy it.") + "\n\n" + PreviewText(listing.Preview);
            stats.Add(new(Loc.Tr("Market:"), Loc.Tr("Sell"), PlayerInterface.MainColour, PlayerInterface.GoodColour, sellTip,
                "meitou:" + SellAction, ButtonWidth: 0.4f));
        }

        if (!snapshot.Rules.Landlords) return;

        string rentTip = Loc.Tr("List this house for rent on the global market: the tenant pays a rent each game day and the house comes back to "
            + "you when the lease ends, with what is in it.");
        stats.Add(new(Loc.Tr("Rent out:"), Loc.Tr("Rent out"), PlayerInterface.MainColour, PlayerInterface.GoodColour, rentTip,
            "meitou:" + RentOutAction, ButtonWidth: 0.4f));
    }

    /// <summary>
    /// Adds the Claim line for the abandoned property <paramref name="listing"/>, its tooltip saying what it includes.
    /// </summary>
    static void AddClaimLine(PropertyListing listing, List<PlayerInterface.HudLine> stats)
    {
        string tip = Loc.Tr("Abandoned by a faction nobody is left in. Claim it for your faction: a character of yours must be near it.")
            + "\n\n" + PreviewText(listing.Preview);
        stats.Add(new(Loc.Tr("Abandoned:"), Loc.Tr("Claim"), PlayerInterface.MainColour, PlayerInterface.MainColour, tip, "meitou:" + ClaimAction,
            ButtonWidth: 0.4f));
    }

    /// <summary>
    /// What the viewer's faction may sell on the house market from <paramref name="instance"/>: the house it holds (a town house, or a house of
    /// another faction's outpost), else, while it owns the whole outpost, the house of it the building is or stands in
    /// (<see cref="WorldSnapshot.InspectedSale"/>); null for none.
    /// </summary>
    static PropertyListing? SaleListing(WorldSnapshot snapshot, string instance)
    {
        if (Listing(snapshot, instance) is { Property.IsOutpost: false } held) return held;

        return snapshot.InspectedSale is { } sale && sale.Building == instance ? sale : null;
    }

    /// <summary>
    /// Finds an active house-market listing for <paramref name="building"/> in <paramref name="snapshot"/>, or null.
    /// </summary>
    static HouseMarketListing? FindHouseListing(WorldSnapshot snapshot, string building)
    {
        foreach (var listing in snapshot.HouseListings)
        {
            if (string.Equals(listing.Building, building, StringComparison.Ordinal)) return listing;
        }

        return null;
    }

    /// <summary>
    /// The abandoned property of <paramref name="instance"/> the viewer's faction may claim, when the snapshot has it for that building.
    /// </summary>
    static PropertyListing? Claimable(WorldSnapshot snapshot, string instance) =>
        snapshot.ClaimableProperty is { } listing && listing.Building == instance ? listing : null;

    /// <summary>
    /// The listing of the property of <paramref name="instance"/>, when the snapshot has it for that building.
    /// </summary>
    static PropertyListing? Listing(WorldSnapshot snapshot, string instance) =>
        snapshot.InspectedProperty is { } listing && listing.Building == instance ? listing : null;

    /// <summary>
    /// The open offer of <paramref name="property"/> the viewer's faction made, or null.
    /// </summary>
    static PropertyOffer? OpenOffer(WorldSnapshot snapshot, PropertyRef property)
    {
        var viewer = snapshot.Viewer;
        foreach (var offer in viewer.PropertyOffers)
        {
            if (offer.Property == property && offer.From == viewer.Faction && offer.Expires > snapshot.Tick) return offer;
        }

        return null;
    }

    /// <summary>
    /// The other human factions a seat plays, in faction order: who can be given a property.
    /// </summary>
    static List<int> Recipients(WorldSnapshot snapshot) =>
        [.. snapshot.Players
            .Select(p => p.Faction)
            .Where(f => f >= 0 && f != snapshot.Viewer.Faction)
            .Distinct()
            .Order()];

    /// <summary>
    /// The name of faction <paramref name="index"/> as the interface shows it.
    /// </summary>
    string FactionLabel(int index) => player.ShownFactionName(index) ?? "";

    /// <summary>
    /// What a gift or house sale includes, as its preview says it.
    /// </summary>
    internal static string PreviewText(PropertyPreview p) =>
        Loc.Tr("Included: {1} buildings, {2} unfinished, {3} furniture, {4} storages holding {5} items, {6} worked rocks. Characters, squads, research and money stay with their faction.",
            p.Buildings, p.Unfinished, p.Furniture, p.Storages, p.Items, p.Rocks);

    #endregion

    #region Presses

    /// <summary>
    /// A press of a property line button on the building <paramref name="instance"/>; false when the action is not handled here.
    /// </summary>
    internal bool Press(string action, string instance)
    {
        if (action == ClaimAction) return PressClaim(instance);
        if (action == SellAction) return PressSell(instance);
        if (action == RentOutAction) return PressRentOut(instance);
        if (action == UnlistAction) return PressUnlist(instance);
        if (action == BuyListedAction) return PressBuyListed(instance);
        if (action is not (GiveAction or WithdrawAction)) return false;

        var snapshot = player.Session.CurrentSnapshot;
        if (Listing(snapshot, instance) is not { } listing) return true;

        player.InterfaceSounds.Sound("General_Click");
        if (action == WithdrawAction)
        {
            if (OpenOffer(snapshot, listing.Property) is { } offer)
                player.Say(new PropertyCancelCommand(offer.Id) { Tick = player.Session.CommandTick });
            return true;
        }

        Ask(listing, 0);
        return true;
    }

    /// <summary>
    /// A press of Claim on the building <paramref name="instance"/>: sends the claim of its abandoned property.
    /// </summary>
    bool PressClaim(string instance)
    {
        if (Claimable(player.Session.CurrentSnapshot, instance) is not { } listing) return true;

        player.InterfaceSounds.Sound("General_Click");
        player.Say(new PropertyClaimCommand(listing.Property) { Tick = player.Session.CommandTick });
        return true;
    }

    /// <summary>
    /// Opens the asking-price prompt to list an owned town house on the global market.
    /// </summary>
    bool PressSell(string instance)
    {
        if (SaleListing(player.Session.CurrentSnapshot, instance) is not { } listing) return true;

        player.InterfaceSounds.Sound("General_Click");
        AskSell(player, listing.Property.Building);
        return true;
    }

    /// <summary>
    /// Opens the rent prompt to list an owned house for rent on the global market.
    /// </summary>
    bool PressRentOut(string instance)
    {
        if (SaleListing(player.Session.CurrentSnapshot, instance) is not { } listing) return true;

        player.InterfaceSounds.Sound("General_Click");
        AskRentOut(player, listing.Property.Building);
        return true;
    }

    /// <summary>
    /// Opens the asking-price prompt to list <paramref name="building"/> for sale on the global house market.
    /// </summary>
    internal static void AskSell(PlayerInterface player, string building) =>
        player.PromptText(Loc.Tr("Sell house"), Loc.Tr("Enter asking price in cats (1 to 1,000,000,000)."),
            Loc.Tr("Price in cats"), "", 12, text => SubmitSell(player, building, text), Loc.Tr("List"), Loc.Tr("Cancel"));

    /// <summary>
    /// Opens the rent prompt to list <paramref name="building"/> for rent on the global house market.
    /// </summary>
    internal static void AskRentOut(PlayerInterface player, string building) =>
        player.PromptText(Loc.Tr("Rent out house"), Loc.Tr("Enter the rent per game day in cats (1 to 1,000,000,000)."), Loc.Tr("Rent in cats"), "",
            12, text => SubmitRentOut(player, building, text), Loc.Tr("List"), Loc.Tr("Cancel"));

    /// <summary>
    /// Validates the entered asking price and sends <see cref="ListHouseForSaleCommand"/>.
    /// </summary>
    static void SubmitSell(PlayerInterface player, string building, string raw)
    {
        if (ParsePrice(player, raw) is not { } price) return;

        player.Say(new ListHouseForSaleCommand(building, price) { Tick = player.Session.CommandTick });
    }

    /// <summary>
    /// Validates the entered rent and sends <see cref="ListHouseForRentCommand"/>.
    /// </summary>
    static void SubmitRentOut(PlayerInterface player, string building, string raw)
    {
        if (ParsePrice(player, raw) is not { } rent) return;

        player.Say(new ListHouseForRentCommand(building, rent) { Tick = player.Session.CommandTick });
    }

    /// <summary>
    /// The price or rent entered as <paramref name="raw"/> (group separators and spaces left out); null, with a notice, when it is no number from 1
    /// to <see cref="HouseMarket.MaxPrice"/>.
    /// </summary>
    static long? ParsePrice(PlayerInterface player, string raw)
    {
        string cleaned = raw.Replace(",", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal).Trim();
        if (long.TryParse(cleaned, NumberStyles.Integer, CultureInfo.InvariantCulture, out long price) && price is >= 1 and <= HouseMarket.MaxPrice)
            return price;

        player.Notice(Loc.Tr("Enter a price between 1 and {1,num} cats.", HouseMarket.MaxPrice));
        return null;
    }

    /// <summary>
    /// Removes the viewer's own listed house from the global market.
    /// </summary>
    bool PressUnlist(string instance)
    {
        if (SaleListing(player.Session.CurrentSnapshot, instance) is not { } listing) return true;

        player.InterfaceSounds.Sound("General_Click");
        UnlistHouse(player, listing.Property.Building);
        return true;
    }

    /// <summary>
    /// Opens the purchase confirmation dialog for another faction's listed house.
    /// </summary>
    bool PressBuyListed(string instance)
    {
        var snapshot = player.Session.CurrentSnapshot;
        if (FindHouseListing(snapshot, instance) is not { } market || market.SellerFaction == snapshot.Viewer.Faction) return true;

        player.InterfaceSounds.Sound("General_Click");
        ConfirmBuyListed(player, market);
        return true;
    }

    /// <summary>
    /// Opens a confirmation dialog to purchase (or rent, <see cref="ConfirmRentListed"/>) a listed town house and sends
    /// <see cref="BuyListedHouseCommand"/> on acceptance.
    /// </summary>
    internal static void ConfirmBuyListed(PlayerInterface player, HouseMarketListing listing)
    {
        if (listing.Rent)
        {
            ConfirmRentListed(player, listing);
            return;
        }

        string text = Loc.Tr("Buy {1} from {2} for c.{3,num}?", Where(listing), listing.SellerName, listing.Price)
            + "\n\n" + PreviewText(listing.Preview);
        player.Confirm(listing.Name, text,
            () => player.Say(new BuyListedHouseCommand(listing.Building, listing.Price) { Tick = player.Session.CommandTick }),
            yes: Loc.Tr("Buy"), cancel: Loc.Tr("Cancel"));
    }

    /// <summary>
    /// Opens a confirmation dialog to rent a house listed for rent and sends <see cref="RentListedHouseCommand"/> on acceptance.
    /// </summary>
    static void ConfirmRentListed(PlayerInterface player, HouseMarketListing listing)
    {
        string text = Loc.Tr("Rent {1} from {2} for c.{3,num} a day? The first day is paid now. If a rent can't be paid for a day after it falls "
            + "due, or the lease ends, the house goes back with what is in it.", Where(listing), listing.SellerName, listing.Price);
        player.Confirm(listing.Name, text,
            () => player.Say(new RentListedHouseCommand(listing.Building, listing.Price) { Tick = player.Session.CommandTick }),
            yes: Loc.Tr("Rent"), cancel: Loc.Tr("Cancel"));
    }

    /// <summary>
    /// The listing's house with its town, as the confirmations name it.
    /// </summary>
    static string Where(HouseMarketListing listing) =>
        listing.TownName.Length > 0 ? listing.Name + " (" + listing.TownName + ")" : listing.Name;

    /// <summary>
    /// Sends a command to remove <paramref name="building"/> from the global house market.
    /// </summary>
    internal static void UnlistHouse(PlayerInterface player, string building) =>
        player.Say(new ListHouseForSaleCommand(building, 0) { Tick = player.Session.CommandTick });

    /// <summary>
    /// Closes the Overview window, selects <paramref name="listing"/>'s house and flies the camera to it when within camera range.
    /// </summary>
    internal static void FocusListedHouse(PlayerInterface player, HouseMarketListing listing)
    {
        if (!player.Session.Camera.InRange(listing.Position)) return;

        player.FaithfulScreens.Close("overview");
        var target = player.BuildingSelection.SelectHouse(listing.Building, listing.Position) ?? listing.Position;
        player.FocusPosition(target);
    }

    /// <summary>
    /// Asks whether to offer the property to the recipient at place <paramref name="place"/> (wrapping), with what the gift includes; the middle
    /// button asks again for the next recipient.
    /// </summary>
    void Ask(PropertyListing listing, int place)
    {
        var recipients = Recipients(player.Session.CurrentSnapshot);
        if (recipients.Count == 0) return;

        int to = recipients[place % recipients.Count];
        string text = Loc.Tr("Give {1} to {2}? A player of that faction has to accept the offer.", listing.Name, FactionLabel(to))
            + "\n\n" + PreviewText(listing.Preview);
        (string, Action)? next = recipients.Count > 1 ? (Loc.Tr("Other faction"), () => Ask(listing, place + 1)) : null;
        player.Confirm(listing.Name, text, () => Offer(listing.Property, to), yes: Loc.Tr("Offer"), middle: next, cancel: Loc.Tr("Cancel"));
    }

    /// <summary>
    /// Sends the offer of <paramref name="property"/> to faction <paramref name="to"/>.
    /// </summary>
    void Offer(PropertyRef property, int to) => player.Say(new PropertyOfferCommand(property, to) { Tick = player.Session.CommandTick });

    #endregion
}
