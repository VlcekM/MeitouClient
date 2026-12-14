using Meitou.Simulation;
using Meitou.Simulation.Construction;

namespace Meitou.Game.Building;

/// <summary>
/// The selected building panel's eminent domain lines (docs/simulation.md "Eminent domain", <b>Engine</b>, Meitou only), in both UI modes, from the
/// snapshot (<see cref="WorldSnapshot.InspectedReclaim"/>, <see cref="WorldSnapshot.InspectedGateOpens"/>), so they work on a replica as in a
/// world. On a house a human faction holds in another's town: Reclaim for the town's faction (an admin's, for a town no human faction owns),
/// asking with the compensation and the notice, and Call off while the reclaim is under notice; the holder and a tenant see the time left. On a
/// gate of an outpost the viewer's faction holds a building in: Open or Close.
/// </summary>
sealed class HouseReclaimLines(PlayerInterface player)
{
    #region Lines

    /// <summary>
    /// The action of the Reclaim button.
    /// </summary>
    internal const string ReclaimAction = "building-reclaim";

    /// <summary>
    /// The action of the Call off button.
    /// </summary>
    internal const string CancelAction = "building-reclaim-cancel";

    /// <summary>
    /// The action of the held outpost gate's Open or Close button.
    /// </summary>
    internal const string GateAction = "building-held-gate";

    /// <summary>
    /// Adds the lines for the building <paramref name="instance"/>: the gate line on a gate the viewer may open, the eminent domain line on a house
    /// the snapshot has a reclaim view of.
    /// </summary>
    internal void AddLines(string instance, List<PlayerInterface.HudLine> stats)
    {
        var snapshot = player.Session.CurrentSnapshot;
        if (snapshot.InspectedGateOpens) AddGateLine(snapshot, instance, stats);
        if (View(snapshot, instance) is not { } view) return;

        if (view.HoursLeft >= 0) AddPendingLine(snapshot, view, stats);
        else if (MayReclaim(snapshot, view)) AddReclaimLine(view, stats);
    }

    /// <summary>
    /// The gate's Open or Close line, by whether any of its doors is open.
    /// </summary>
    static void AddGateLine(WorldSnapshot snapshot, string instance, List<PlayerInterface.HudLine> stats)
    {
        bool open = snapshot.Doors.Any(d => d.Key.Building == instance && d.Value.Motion == Simulation.Locks.DoorMotion.Open);
        string tip = Loc.Tr("Your faction holds a building in this outpost, so it may open and close its gates.");
        stats.Add(new(Loc.Tr("Gate:"), open ? Loc.Tr("Close") : Loc.Tr("Open"), PlayerInterface.MainColour, PlayerInterface.MainColour, tip,
            "meitou:" + GateAction, ButtonWidth: 0.4f));
    }

    /// <summary>
    /// The line of a reclaim under notice: the holder reads the time left, the reclaiming side may call it off.
    /// </summary>
    void AddPendingLine(WorldSnapshot snapshot, HouseReclaimView view, List<PlayerInterface.HudLine> stats)
    {
        int hours = (int)Math.Ceiling(view.HoursLeft);
        int viewer = snapshot.Viewer.Faction;
        if (viewer == view.Holder || viewer == view.Occupant)
        {
            string tip = viewer == view.Holder
                ? Loc.Tr("Reclaimed by eminent domain in {1,num} hours; your faction is paid c.{2,num}. Empty it before then.", hours, view.Cost)
                : Loc.Tr("Reclaimed by eminent domain in {1,num} hours; the lease ends then and the unused rent is refunded. Empty it before then.",
                    hours);
            stats.Add(new(Loc.Tr("Reclaimed in:"), Loc.Tr("{1,num} h", hours), PlayerInterface.MainColour, PlayerInterface.BadBrightColour, tip));
            return;
        }

        if (!MayReclaim(snapshot, view)) return;

        string pending = Loc.Tr("Reclaiming in {1,num} hours for c.{2,num}. Click to call it off.", hours, view.Cost);
        stats.Add(new(Loc.Tr("Eminent domain:"), Loc.Tr("Call off"), PlayerInterface.MainColour, PlayerInterface.BadBrightColour, pending,
            "meitou:" + CancelAction, ButtonWidth: 0.4f));
    }

    /// <summary>
    /// The Reclaim line, its tooltip giving the compensation.
    /// </summary>
    void AddReclaimLine(HouseReclaimView view, List<PlayerInterface.HudLine> stats)
    {
        string tip = Loc.Tr("Take it back from {1} by eminent domain: c.{2,num} in compensation, after {3,num} hours' notice.", Holder(view),
            view.Cost, view.NoticeHours);
        stats.Add(new(Loc.Tr("Eminent domain:"), Loc.Tr("Reclaim"), PlayerInterface.MainColour, PlayerInterface.BadBrightColour, tip,
            "meitou:" + ReclaimAction, ButtonWidth: 0.4f));
    }

    /// <summary>
    /// Whether the viewer may reclaim the house: the town's faction for a town a human faction owns, an admin for any other; never the holder.
    /// </summary>
    bool MayReclaim(WorldSnapshot snapshot, HouseReclaimView view)
    {
        if (snapshot.Viewer.Faction == view.Holder) return false;

        return view.ByAdmin ? player.Session.MayCheat : snapshot.Viewer.Faction == view.Landlord;
    }

    /// <summary>
    /// The reclaim view of <paramref name="instance"/>, when the snapshot has it for that building.
    /// </summary>
    static HouseReclaimView? View(WorldSnapshot snapshot, string instance) =>
        snapshot.InspectedReclaim is { } view && view.Building == instance ? view : null;

    /// <summary>
    /// The holding faction's name as the interface shows it.
    /// </summary>
    string Holder(HouseReclaimView view) => player.ShownFactionName(view.Holder) ?? "";

    #endregion

    #region Presses

    /// <summary>
    /// A press of one of the lines' buttons on the building <paramref name="instance"/>; false when the action is none of theirs.
    /// </summary>
    internal bool Press(string action, string instance)
    {
        if (action is not (ReclaimAction or CancelAction or GateAction)) return false;

        var snapshot = player.Session.CurrentSnapshot;
        player.InterfaceSounds.Sound("General_Click");
        if (action == GateAction)
        {
            if (snapshot.InspectedGateOpens)
                player.Say(new Simulation.Locks.ToggleDoorsOrder(instance) { Tick = player.Session.CommandTick });
            return true;
        }

        if (View(snapshot, instance) is not { } view) return true;

        if (action == CancelAction)
        {
            player.Say(new HouseReclaimCancelCommand(view.Building) { Tick = player.Session.CommandTick, Admin = view.ByAdmin });
            return true;
        }

        Ask(view);
        return true;
    }

    /// <summary>
    /// Asks whether to reclaim the house, saying who holds it, the compensation, who pays it and the notice.
    /// </summary>
    void Ask(HouseReclaimView view)
    {
        string payer = view.ByAdmin ? Loc.Tr("The town pays it.") : Loc.Tr("Your faction pays it when the notice runs out.");
        string text = Loc.Tr("Reclaim {1} from {2} by eminent domain? They get {3,num} hours' notice and c.{4,num} in compensation.", view.Name,
            Holder(view), view.NoticeHours, view.Cost) + " " + payer;
        player.Confirm(view.Name, text, () => Reclaim(view), yes: Loc.Tr("Reclaim"), cancel: Loc.Tr("Cancel"));
    }

    /// <summary>
    /// Sends the reclaim of the house <paramref name="view"/> shows, at the compensation it quoted.
    /// </summary>
    void Reclaim(HouseReclaimView view)
    {
        player.Say(new HouseReclaimCommand(view.Building, view.Cost) { Tick = player.Session.CommandTick, Admin = view.ByAdmin });
    }

    #endregion
}
