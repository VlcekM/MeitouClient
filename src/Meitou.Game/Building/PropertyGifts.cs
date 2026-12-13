using Meitou.Simulation;
using Meitou.Simulation.Construction;

namespace Meitou.Game.Building;

/// <summary>
/// The selected building panel's property line (docs/simulation.md "Property transfer", <b>Engine</b>, Meitou only), in both UI modes: on a building of
/// a property the viewer's faction may give (<see cref="WorldSnapshot.InspectedProperty"/>: a bought house or what stands in it, a building of an
/// outpost the faction built) a Give button, which asks with a preview of what the gift includes and which faction gets it, and sends
/// <see cref="PropertyOfferCommand"/>; while an offer of it is open, Withdraw. On a building a dissolved clan abandoned
/// (<see cref="WorldSnapshot.ClaimableProperty"/>, docs/simulation.md "Dissolved clans") a Claim button, which sends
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
    /// Adds the property line for the building <paramref name="instance"/>: Claim when a dissolved clan abandoned its property, else the gift line when
    /// the viewer's faction may give its property and another human faction plays.
    /// </summary>
    internal void AddLines(string instance, List<PlayerInterface.HudLine> stats)
    {
        var snapshot = player.Session.CurrentSnapshot;
        if (Claimable(snapshot, instance) is { } claimable)
        {
            AddClaimLine(claimable, stats);
            return;
        }

        if (Listing(snapshot, instance) is not { } listing || Recipients(snapshot).Count == 0) return;

        string label = listing.Property.IsOutpost ? Loc.Tr("Give outpost:") : Loc.Tr("Give house:");
        if (OpenOffer(snapshot, listing.Property) is { } offer)
        {
            string tip = Loc.Tr("Offered to {1}. Click to withdraw the offer.", FactionLabel(offer.To));
            stats.Add(new(label, Loc.Tr("Withdraw"), PlayerInterface.MainColour, PlayerInterface.BadBrightColour, tip,
                "meitou:" + WithdrawAction, ButtonWidth: 0.4f));
            return;
        }

        stats.Add(new(label, Loc.Tr("Give"), PlayerInterface.MainColour, PlayerInterface.MainColour, PreviewText(listing.Preview),
            "meitou:" + GiveAction, ButtonWidth: 0.4f));
    }

    /// <summary>
    /// Adds the Claim line for the abandoned property <paramref name="listing"/>, its tooltip saying what it includes.
    /// </summary>
    static void AddClaimLine(PropertyListing listing, List<PlayerInterface.HudLine> stats)
    {
        string tip = Loc.Tr("Abandoned by a clan nobody is left in. Claim it for your faction: a character of yours must be near it.")
            + "\n\n" + PreviewText(listing.Preview);
        stats.Add(new(Loc.Tr("Abandoned:"), Loc.Tr("Claim"), PlayerInterface.MainColour, PlayerInterface.MainColour, tip, "meitou:" + ClaimAction,
            ButtonWidth: 0.4f));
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
    /// What a gift includes, as its preview says it.
    /// </summary>
    internal static string PreviewText(PropertyPreview p) =>
        Loc.Tr("Included: {1} buildings, {2} unfinished, {3} furniture, {4} storages holding {5} items, {6} worked rocks. Characters, squads, research and money stay with their faction.",
            p.Buildings, p.Unfinished, p.Furniture, p.Storages, p.Items, p.Rocks);

    #endregion

    #region Presses

    /// <summary>
    /// A press of the gift line's button on the building <paramref name="instance"/>; false when the action is not the line's.
    /// </summary>
    internal bool Press(string action, string instance)
    {
        if (action == ClaimAction) return PressClaim(instance);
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
