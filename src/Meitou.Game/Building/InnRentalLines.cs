using System.Globalization;
using Meitou.Simulation;
using Meitou.Simulation.Construction;

namespace Meitou.Game.Building;

/// <summary>
/// The selected building panel's inn rental lines (docs/simulation.md "Inn rentals", <b>Engine</b>, Meitou only), in both UI modes, from the
/// snapshot (<see cref="WorldSnapshot.InspectedInnRental"/>), so they work on a replica as in a world. Supports setting daily rent, linking chests
/// to beds in the same building, renting a bed/chest/combo, and ending an active lease.
/// </summary>
sealed class InnRentalLines(PlayerInterface player)
{
    #region Actions

    /// <summary>
    /// Action of the Set rent / change rent button.
    /// </summary>
    internal const string SetRentAction = "building-inn-rent";

    /// <summary>
    /// Action prefix for linking a chest to a bed (<c>building-inn-link:&lt;bedSite&gt;</c>).
    /// </summary>
    internal const string LinkPrefix = "building-inn-link:";

    /// <summary>
    /// Action of the Unlink chest button.
    /// </summary>
    internal const string UnlinkAction = "building-inn-unlink";

    /// <summary>
    /// Action of the Rent button for prospective tenants.
    /// </summary>
    internal const string RentAction = "building-inn-take";

    /// <summary>
    /// Action of the End lease button for landlord or tenant.
    /// </summary>
    internal const string EndAction = "building-inn-end";

    #endregion

    #region Lines

    /// <summary>
    /// Adds the inn rental lines for <paramref name="instance"/> when the snapshot has a view for it.
    /// </summary>
    internal void AddLines(string instance, List<PlayerInterface.HudLine> stats)
    {
        if (View(player.Session.CurrentSnapshot, instance) is not { } view) return;

        int viewer = player.Session.CurrentSnapshot.Viewer.Faction;
        if (view.Tenant >= 0)
        {
            AddLeasedLines(view, viewer, stats);
            return;
        }

        if (viewer == view.Landlord) AddOwnerLines(view, stats);
        else if (view.Rent > 0) AddGuestLines(view, stats);
    }

    /// <summary>
    /// Lines shown to the owner of an unleased bed or storage chest.
    /// </summary>
    static void AddOwnerLines(InnRentalView view, List<PlayerInterface.HudLine> stats)
    {
        if (view.IsLinkedChest)
        {
            string tip = Loc.Tr("Linked to {1}. Unlink to rent or use this chest on its own.", view.LinkedBedName ?? view.Name);
            stats.Add(new(Loc.Tr("Inn combo:"), Loc.Tr("Unlink"), PlayerInterface.MainColour, PlayerInterface.BadBrightColour, tip,
                "meitou:" + UnlinkAction, ButtonWidth: 0.4f));
            if (view.Rent > 0)
                stats.Add(new(Loc.Tr("Inn rent:"), Loc.Tr("c.{1,num} a day", view.Rent), PlayerInterface.MainColour, PlayerInterface.MainColour));
            return;
        }

        string label = view.Rent > 0 ? Loc.Tr("c.{1,num} a day", view.Rent) : Loc.Tr("Set rent");
        string rentTip = Loc.Tr("Set the daily inn rent in cats (enter 0 to unlist).");
        stats.Add(new(Loc.Tr("Inn rent:"), label, PlayerInterface.MainColour, PlayerInterface.MainColour, rentTip, "meitou:" + SetRentAction,
            ButtonWidth: 0.45f));

        if (view.IsBed && view.LinkedChests > 0)
            stats.Add(new(Loc.Tr("Linked chests:"), view.LinkedChests.ToString(CultureInfo.InvariantCulture), PlayerInterface.MainColour,
                PlayerInterface.MainColour));

        if (!view.IsBed && view.LinkableBeds.Count > 0)
        {
            foreach (var bed in view.LinkableBeds)
            {
                string linkLabel = view.LinkableBeds.Count == 1 ? Loc.Tr("Link to bed") : Loc.Tr("Link: {1}", bed.Name);
                string linkTip = Loc.Tr("Link this chest to {1} so both rent together as one inn combo.", bed.Name);
                stats.Add(new(Loc.Tr("Inn combo:"), linkLabel, PlayerInterface.MainColour, PlayerInterface.MainColour, linkTip,
                    "meitou:" + LinkPrefix + bed.Site, ButtonWidth: 0.45f));
            }
        }
    }

    /// <summary>
    /// Lines shown to another human faction inspecting a listed, unleased bed or chest.
    /// </summary>
    static void AddGuestLines(InnRentalView view, List<PlayerInterface.HudLine> stats)
    {
        string tip = view.LinkedChests > 0
            ? Loc.Tr("Includes {1,num} linked storage chest(s). Auto-renews every 24 game hours.", view.LinkedChests)
            : Loc.Tr("Auto-renews every 24 game hours. Accessible even while the owner is offline or the door is locked.");
        stats.Add(new(Loc.Tr("Inn rent:"), Loc.Tr("c.{1,num} a day", view.Rent), PlayerInterface.MainColour, PlayerInterface.MainColour, tip));
        stats.Add(new(Loc.Tr("Inn:"), Loc.Tr("Rent"), PlayerInterface.MainColour, PlayerInterface.MainColour, tip, "meitou:" + RentAction,
            ButtonWidth: 0.4f));
    }

    /// <summary>
    /// Lines shown on an actively leased bed or chest.
    /// </summary>
    void AddLeasedLines(InnRentalView view, int viewer, List<PlayerInterface.HudLine> stats)
    {
        if (viewer != view.Landlord && viewer != view.Tenant)
        {
            stats.Add(new(Loc.Tr("Inn:"), Loc.Tr("Rented"), PlayerInterface.MainColour, PlayerInterface.BadBrightColour));
            return;
        }

        bool tenant = viewer == view.Tenant;
        string other = player.ShownFactionName(tenant ? view.Landlord : view.Tenant) ?? "";
        int hours = (int)Math.Ceiling(view.HoursToDue);
        string tip = view.HoursToDue > 0
            ? Loc.Tr("Next rent due in {1,num} hours.", hours)
            : Loc.Tr("The rent is overdue; the lease ends a day after it fell due unless it is paid.");
        string label = tenant ? Loc.Tr("Rented from {1}:", other) : Loc.Tr("Rented to {1}:", other);
        var colour = view.HoursToDue > 0 ? PlayerInterface.MainColour : PlayerInterface.BadBrightColour;
        stats.Add(new(label, Loc.Tr("c.{1,num} a day", view.Rent), PlayerInterface.MainColour, colour, tip));

        if (view.LinkedChests > 0)
            stats.Add(new(Loc.Tr("Linked chests:"), view.LinkedChests.ToString(CultureInfo.InvariantCulture), PlayerInterface.MainColour,
                PlayerInterface.MainColour));

        if (view.EndsIn >= 0)
        {
            int left = (int)Math.Ceiling(view.EndsIn);
            string endTip = Loc.Tr("The lease of {1} ends in {2,num} hours on its landlord's notice. Empty it before then.", view.Name, left);
            stats.Add(new(Loc.Tr("Lease ends in:"), Loc.Tr("{1,num} h", left), PlayerInterface.MainColour, PlayerInterface.BadBrightColour, endTip));
        }

        if (view.EndsIn < 0 || tenant)
        {
            string endTip = tenant
                ? Loc.Tr("End this inn lease now. Rent already paid is not refunded, and items left behind revert to the owner.")
                : Loc.Tr("Give the tenant notice: the lease ends after {1,num} hours and the unused part of the day's rent is refunded.",
                    view.NoticeHours);
            stats.Add(new(Loc.Tr("Lease:"), Loc.Tr("End lease"), PlayerInterface.MainColour, PlayerInterface.BadBrightColour, endTip,
                "meitou:" + EndAction, ButtonWidth: 0.4f));
        }
    }

    /// <summary>
    /// The inn rental view of <paramref name="instance"/>, when the snapshot has it for that site.
    /// </summary>
    static InnRentalView? View(WorldSnapshot snapshot, string instance) =>
        snapshot.InspectedInnRental is { } view && view.Site == instance ? view : null;

    #endregion

    #region Presses

    /// <summary>
    /// Handles a button press on the building <paramref name="instance"/>; false when the action is not this panel's.
    /// </summary>
    internal bool Press(string action, string instance)
    {
        if (action != SetRentAction && action != UnlinkAction && action != RentAction && action != EndAction
            && !action.StartsWith(LinkPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        if (View(player.Session.CurrentSnapshot, instance) is not { } view) return true;

        player.InterfaceSounds.Sound("General_Click");
        if (action == SetRentAction) AskSetRent(view);
        else if (action == UnlinkAction)
            player.Say(new LinkInnChestCommand(view.Site, null) { Tick = player.Session.CommandTick });
        else if (action.StartsWith(LinkPrefix, StringComparison.Ordinal))
            player.Say(new LinkInnChestCommand(view.Site, action[LinkPrefix.Length..]) { Tick = player.Session.CommandTick });
        else if (action == RentAction) AskRent(view);
        else if (action == EndAction) AskEnd(view);
        return true;
    }

    /// <summary>
    /// Prompts the owner for a daily inn rent (0 to unlist).
    /// </summary>
    void AskSetRent(InnRentalView view)
    {
        string initial = view.Rent > 0 ? view.Rent.ToString(CultureInfo.InvariantCulture) : "";
        player.PromptText(Loc.Tr("Inn rent"), Loc.Tr("Enter the rent per game day in cats (0 to unlist, up to 1,000,000,000)."),
            Loc.Tr("Rent in cats"), initial, 12, text => SubmitSetRent(view.Site, text), Loc.Tr("Save"), Loc.Tr("Cancel"));
    }

    /// <summary>
    /// Parses the entered rent and sends <see cref="SetInnRentCommand"/>.
    /// </summary>
    void SubmitSetRent(string site, string raw)
    {
        string cleaned = raw.Replace(",", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal).Trim();
        if (!long.TryParse(cleaned, NumberStyles.None, CultureInfo.InvariantCulture, out long rent) || rent > HouseMarket.MaxPrice)
        {
            player.Notice(Loc.Tr("Enter a whole number from 0 to 1,000,000,000."));
            return;
        }

        player.Say(new SetInnRentCommand(site, rent) { Tick = player.Session.CommandTick });
    }

    /// <summary>
    /// Confirms and sends <see cref="RentInnUnitCommand"/>.
    /// </summary>
    void AskRent(InnRentalView view)
    {
        string text = view.LinkedChests > 0
            ? Loc.Tr("Rent {1} (with {2,num} linked chest(s)) for c.{3,num} a day?", view.Name, view.LinkedChests, view.Rent)
            : Loc.Tr("Rent {1} for c.{2,num} a day?", view.Name, view.Rent);
        player.Confirm(view.Name, text,
            () => player.Say(new RentInnUnitCommand(view.PrimarySite, view.Rent) { Tick = player.Session.CommandTick }),
            yes: Loc.Tr("Rent"), cancel: Loc.Tr("Cancel"));
    }

    /// <summary>
    /// Confirms and sends <see cref="EndInnLeaseCommand"/>.
    /// </summary>
    void AskEnd(InnRentalView view)
    {
        bool tenant = player.Session.CurrentSnapshot.Viewer.Faction == view.Tenant;
        string text = tenant
            ? Loc.Tr("End the inn lease of {1} now? Rent already paid is not refunded, and items left behind revert to the owner.", view.Name)
            : Loc.Tr("Give the tenant of {1} notice to leave?", view.Name);
        player.Confirm(view.Name, text,
            () => player.Say(new EndInnLeaseCommand(view.PrimarySite) { Tick = player.Session.CommandTick }),
            yes: Loc.Tr("End lease"), cancel: Loc.Tr("Cancel"));
    }

    #endregion
}
