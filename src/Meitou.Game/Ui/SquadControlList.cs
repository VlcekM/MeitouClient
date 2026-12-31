using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Formations;
using Meitou.Localisation;
using Meitou.Simulation;
using Meitou.Simulation.Factions;

namespace Meitou.Game.Ui;

/// <summary>
/// Who may control each squad, on the squad boxes of the faithful overview's Squads tab (docs/simulation.md "Ownership and leadership"; Meitou
/// only): for the faction's owner and leaders, a CONTROL button in the box's lower right corner opens a list of the faction's controllable players,
/// the viewer first, over the portraits, each row saying whether they may control the squad; a click on a row lets them or stops them
/// (<see cref="SquadControlCommand"/>). One list at a time; a second click on the button closes it. Host thread.
/// </summary>
sealed class SquadControlList(PlayerInterface player)
{
    /// <summary>
    /// The actions: the button and a row of the list (<c>squad:seat</c>), each followed by the squad id.
    /// </summary>
    const string ToggleAction = "squad-control:", PickAction = "squad-control-pick:";

    /// <summary>
    /// How long (milliseconds) the list stays open while no squad box is drawn: past it the Squads tab was left and the list closes.
    /// </summary>
    const long ForgetMilliseconds = 500;

    /// <summary>
    /// Where the button sits in a squad box, as shares of its width and height (left, top, width, height): its lower right corner.
    /// </summary>
    static readonly Vector4 ButtonShare = new(0.79f, 0.79f, 0.19f, 0.17f);

    /// <summary>
    /// Where the open list sits: above the button, over the portraits.
    /// </summary>
    static readonly Vector4 ListShare = new(0.55f, 0.08f, 0.43f, 0.7f);

    /// <summary>
    /// The most players the list shows in one column; more fill two.
    /// </summary>
    const int OneColumn = 5;

    /// <summary>
    /// The squad whose list is open, null for none.
    /// </summary>
    int? _open;

    /// <summary>
    /// When a squad box was last drawn (<see cref="Environment.TickCount64"/>).
    /// </summary>
    long _drawn;

    /// <summary>
    /// The open list's controls, added over every box once the boxes are laid out.
    /// </summary>
    readonly List<UiControl> _list = [];

    /// <summary>
    /// Before the boxes are laid out: forgets a list left open on a tab no longer shown.
    /// </summary>
    public void BeginBoxes()
    {
        long now = Environment.TickCount64;
        if (_open is not null && now - _drawn > ForgetMilliseconds) _open = null;

        _drawn = now;
        _list.Clear();
    }

    /// <summary>
    /// The button of <paramref name="squad"/>'s box at <paramref name="box"/> (clipped to <paramref name="clip"/>) and its list kept for
    /// <see cref="EndBoxes"/> when open. Nothing when the squad has no control ticks (<see cref="ClanSection.ControlMembers"/>).
    /// </summary>
    public void AddBox(List<UiControl> controls, SquadView squad, UiRect box, UiRect clip)
    {
        var snapshot = player.Session.CurrentSnapshot;
        var members = ClanSection.ControlMembers(snapshot, squad);
        if (members.Count == 0 && (!ClanSection.LeadsFaction(snapshot) || squad.OfflineControllers <= 0)) return;

        string id = squad.Id.ToString(CultureInfo.InvariantCulture);
        controls.Add(SquadShapeControls.Button($"squad-{id}-control", SquadShapeControls.Part(box, ButtonShare), Loc.Tr("CONTROL"),
            ToggleAction + id, clip, Loc.Tr("Choose which players of your faction may control this squad.")));
        if (_open == squad.Id) AddList(squad, members, SquadShapeControls.Part(box, ListShare), id, clip);
    }

    /// <summary>
    /// After the boxes: the open list, over them all.
    /// </summary>
    public void EndBoxes(List<UiControl> controls) => controls.AddRange(_list);

    /// <summary>
    /// A Squads tab event: true when it was one of these controls'.
    /// </summary>
    public bool Action(string action)
    {
        if (SquadShapeControls.Squad(action, ToggleAction) is { } toggled)
        {
            _open = _open == toggled ? null : toggled;
            return true;
        }

        if (!action.StartsWith(PickAction, StringComparison.Ordinal)) return false;

        Pick(action[PickAction.Length..]);
        return true;
    }

    /// <summary>
    /// A row of the list clicked (<c>squad:seat</c>): lets that player control the squad, or stops them.
    /// </summary>
    void Pick(string argument)
    {
        var parts = argument.Split(':');
        if (parts.Length != 2 || !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int squad)) return;
        if (!int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int seat)) return;
        var snapshot = player.Session.CurrentSnapshot;
        if (snapshot.PlayerSquads.FirstOrDefault(s => s.Id == squad) is not { } view) return;

        if (seat == SquadControlCommand.OfflineMembers)
        {
            if (view.OfflineControllers > 0)
                player.Say(new SquadControlCommand(squad, SquadControlCommand.OfflineMembers, false) { Tick = player.Session.CommandTick });
            return;
        }

        foreach (var member in snapshot.Players)
        {
            if (member.Seat != seat) continue;

            bool allowed = ClanSection.MemberControls(view, member);
            player.Say(new SquadControlCommand(squad, seat, !allowed) { Tick = player.Session.CommandTick });
            return;
        }
    }

    /// <summary>
    /// The open list of <paramref name="squad"/> at <paramref name="area"/>: a backing and a row per player, the ones who may control it in the
    /// checked colour.
    /// </summary>
    void AddList(SquadView squad, List<SeatListing> members, UiRect area, string id, UiRect clip)
    {
        _list.Add(new($"squad-{id}-control-list", "Widget", area, "", "", SquadShapeControls.ListSkin, true, new Dictionary<string, string>(),
            Vector4.Zero, Clip: clip));

        int total = members.Count + (squad.OfflineControllers > 0 ? 1 : 0);
        int columns = total > OneColumn ? 2 : 1;
        int rows = (total + columns - 1) / columns;
        float row = (area.Height - 4) / Math.Max(rows, 4), column = (area.Width - 4) / columns;
        for (int k = 0; k < members.Count; k++)
        {
            var member = members[k];
            bool allowed = ClanSection.MemberControls(squad, member);
            var rect = new UiRect(area.X + 2 + k / rows * column, area.Y + 2 + k % rows * row, column, row);
            string caption = allowed ? Loc.Tr("{1}: may control", member.Name) : Loc.Tr("{1}: may not control", member.Name);
            string seat = member.Seat.ToString(CultureInfo.InvariantCulture);
            var colour = allowed ? SquadShapeControls.ChosenColour : SquadShapeControls.TextColour;
            _list.Add(SquadShapeControls.Button($"squad-{id}-control-{seat}", rect, caption, $"{PickAction}{id}:{seat}", clip, "", colour));
        }

        if (squad.OfflineControllers <= 0) return;

        int slot = members.Count;
        var offlineRect = new UiRect(area.X + 2 + slot / rows * column, area.Y + 2 + slot % rows * row, column, row);
        string offlineCaption = Loc.Tr("{1}: may control", Loc.Tr("Offline ({1})", squad.OfflineControllers));
        string offlineTip = Loc.Tr("Remove offline players from this squad's control list.");
        _list.Add(SquadShapeControls.Button($"squad-{id}-control-offline", offlineRect, offlineCaption,
            $"{PickAction}{id}:{SquadControlCommand.OfflineMembers}", clip, offlineTip, SquadShapeControls.ChosenColour));
    }
}
