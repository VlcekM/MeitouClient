using Meitou.Simulation;
using Meitou.Simulation.Construction;

namespace Meitou.Game.Building;

/// <summary>
/// The selected building panel's lease lines (docs/simulation.md "Renting", <b>Engine</b>, Meitou only), in both UI modes, from the snapshot
/// (<see cref="WorldSnapshot.InspectedLease"/>), so they work on a replica as in a world. On a rented house: the rent and when it is next due, an End
/// lease button (the tenant hands the house back at once, the landlord gives notice once), and while the notice runs, the time left.
/// </summary>
sealed class HouseLeaseLines(PlayerInterface player)
{
    #region Lines

    /// <summary>
    /// The action of the End lease button.
    /// </summary>
    internal const string EndAction = "building-lease-end";

    /// <summary>
    /// Adds the lease lines for the building <paramref name="instance"/> when the snapshot has its lease.
    /// </summary>
    internal void AddLines(string instance, List<PlayerInterface.HudLine> stats)
    {
        if (View(player.Session.CurrentSnapshot, instance) is not { } view) return;

        AddRentLine(view, stats);
        if (view.EndsIn >= 0) AddEndingLine(view, stats);
        if (view.EndsIn < 0 || Tenant(view)) stats.Add(EndLine(view));
    }

    /// <summary>
    /// The rent line: the rent a day, the other side and when the next rent is due (or that it is overdue).
    /// </summary>
    void AddRentLine(HouseLeaseView view, List<PlayerInterface.HudLine> stats)
    {
        bool tenant = Tenant(view);
        string other = player.ShownFactionName(tenant ? view.Landlord : view.Tenant) ?? "";
        int hours = (int)Math.Ceiling(view.HoursToDue);
        string tip = view.HoursToDue > 0
            ? Loc.Tr("Next rent due in {1,num} hours.", hours)
            : Loc.Tr("The rent is overdue; the house goes back to its landlord a day after it fell due unless it is paid.");
        string label = tenant ? Loc.Tr("Rented from {1}:", other) : Loc.Tr("Rented to {1}:", other);
        var colour = view.HoursToDue > 0 ? PlayerInterface.MainColour : PlayerInterface.BadBrightColour;
        stats.Add(new(label, Loc.Tr("c.{1,num} a day", view.Rent), PlayerInterface.MainColour, colour, tip));
    }

    /// <summary>
    /// The line of a lease ending on the landlord's notice: the time left.
    /// </summary>
    static void AddEndingLine(HouseLeaseView view, List<PlayerInterface.HudLine> stats)
    {
        int hours = (int)Math.Ceiling(view.EndsIn);
        string tip = Loc.Tr("The lease of {1} ends in {2,num} hours on its landlord's notice. Empty it before then.", view.Name, hours);
        stats.Add(new(Loc.Tr("Lease ends in:"), Loc.Tr("{1,num} h", hours), PlayerInterface.MainColour, PlayerInterface.BadBrightColour, tip));
    }

    /// <summary>
    /// The End lease line, its tooltip saying what ending it does for the viewer's side.
    /// </summary>
    PlayerInterface.HudLine EndLine(HouseLeaseView view)
    {
        string tip = Tenant(view)
            ? Loc.Tr("Hand the house back to its landlord now, with what is in it. Rent already paid is not refunded.")
            : Loc.Tr("Give the tenant notice: the house comes back after {1,num} hours and the unused part of the day's rent is refunded.",
                view.NoticeHours);
        return new(Loc.Tr("Lease:"), Loc.Tr("End lease"), PlayerInterface.MainColour, PlayerInterface.BadBrightColour, tip, "meitou:" + EndAction,
            ButtonWidth: 0.4f);
    }

    /// <summary>
    /// Whether the viewer's faction is the lease's tenant.
    /// </summary>
    bool Tenant(HouseLeaseView view) => player.Session.CurrentSnapshot.Viewer.Faction == view.Tenant;

    /// <summary>
    /// The lease view of <paramref name="instance"/>, when the snapshot has it for that building.
    /// </summary>
    static HouseLeaseView? View(WorldSnapshot snapshot, string instance) =>
        snapshot.InspectedLease is { } view && view.Building == instance ? view : null;

    #endregion

    #region Presses

    /// <summary>
    /// A press of End lease on the building <paramref name="instance"/>: asks, then sends <see cref="EndLeaseCommand"/>; false when the action is
    /// not this line's.
    /// </summary>
    internal bool Press(string action, string instance)
    {
        if (action != EndAction) return false;
        if (View(player.Session.CurrentSnapshot, instance) is not { } view) return true;

        player.InterfaceSounds.Sound("General_Click");
        string text = Tenant(view)
            ? Loc.Tr("End the lease of {1} and hand it back now, with what is in it? Rent already paid is not refunded.", view.Name)
            : Loc.Tr("Give the tenant of {1} notice to leave?", view.Name);
        player.Confirm(view.Name, text, () => player.Say(new EndLeaseCommand(view.Building) { Tick = player.Session.CommandTick }),
            yes: Loc.Tr("End lease"), cancel: Loc.Tr("Cancel"));
        return true;
    }

    #endregion
}
