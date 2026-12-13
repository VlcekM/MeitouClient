using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Localisation;
using Meitou.Simulation;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement.Formations;

namespace Meitou.Game.Formations;

/// <summary>
/// The formation controls on each squad box of the overview's Squads tab (docs/game/formations.md "Shapes"; Advanced squad formations): a button
/// drawn as the box's DELETE, between the name box and the size count, shows the squad's shape and opens a list of the shapes under it (one list at
/// a time; a pick or a second click closes it), and a tick box beside it sets whether the leader walks alone ahead. Host thread.
/// </summary>
sealed class SquadShapeControls(PlayerInterface player)
{
    /// <summary>
    /// The actions: the button, a row of the list (<c>squad:shape</c>) and the tick box, each followed by the squad id.
    /// </summary>
    public const string ToggleAction = "squad-shape:", ChooseAction = "squad-shape-pick:", LeadAction = "squad-lead:";

    /// <summary>
    /// The button's skin: the one under the <c>Kenshi_Button1</c> template the box's DELETE names.
    /// </summary>
    const string ButtonSkin = "Kenshi_Button1Skin";
    /// <summary>
    /// The tick box's skin.
    /// </summary>
    const string TickSkin = "Kenshi_TickBoxSkin";
    /// <summary>
    /// The open list's backing: the box's own text-box skin.
    /// </summary>
    internal const string ListSkin = "Kenshi_GenericTextBoxSkin";
    /// <summary>
    /// How long (milliseconds) the list stays open while no squad box is drawn: past it the Squads tab was left and the list closes.
    /// </summary>
    const long ForgetMilliseconds = 500;

    /// <summary>
    /// Where the button sits in a squad box, as shares of its width and height (left, top, width, height): between the name box (to 37%) and the
    /// size count (from 70%), level with DELETE (<c>Kenshi_SquadBox.layout</c>).
    /// </summary>
    static readonly Vector4 ButtonShare = new(0.395f, 0.049f, 0.245f, 0.195f);
    /// <summary>
    /// Where the tick box sits: right of the button, before the size count.
    /// </summary>
    static readonly Vector4 TickShare = new(0.65f, 0.072f, 0.035f, 0.15f);
    /// <summary>
    /// Where the open list sits: under the button, over the portraits, a row a fifth of its height.
    /// </summary>
    static readonly Vector4 ListShare = new(0.395f, 0.25f, 0.29f, 0.72f);

    /// <summary>
    /// The DELETE button's text colours (normal, highlighted, pushed, disabled) and the checked colour the shape the squad has is shown in.
    /// </summary>
    internal static readonly Vector4 TextColour = new(0.4f, 0.380392f, 0.356863f, 1), HoverColour = new(0.505882f, 0.4f, 0.207843f, 1),
        PushedColour = new(0.247059f, 0.211765f, 0.176471f, 1), ChosenColour = new(0.690196f, 0.678431f, 0.596078f, 1);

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
    /// The controls of <paramref name="squad"/>'s box at <paramref name="box"/> (clipped to <paramref name="clip"/>): the button and the tick box,
    /// and its list kept for <see cref="EndBoxes"/> when open. Nothing with Advanced squad formations off.
    /// </summary>
    public void AddBox(List<UiControl> controls, SquadView squad, UiRect box, UiRect clip)
    {
        if (!player.SquadFormations) return;

        string id = squad.Id.ToString(CultureInfo.InvariantCulture);
        controls.Add(Button($"squad-{id}-shape", Part(box, ButtonShare), Caption(squad.Shape), ToggleAction + id, clip,
            Loc.Tr("Formation for a right drag of this squad and while it follows its leader. Click to choose.")));
        controls.Add(Tick($"squad-{id}-lead", Part(box, TickShare), squad.LeaderAhead, LeadAction + id, clip));
        if (_open == squad.Id) AddList(squad, Part(box, ListShare), id, clip);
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
        if (Squad(action, ToggleAction) is { } toggled)
        {
            _open = _open == toggled ? null : toggled;
            return true;
        }

        if (action.StartsWith(ChooseAction, StringComparison.Ordinal))
        {
            Choose(action[ChooseAction.Length..]);
            return true;
        }

        if (Squad(action, LeadAction) is not { } led) return false;

        bool ahead = player.Session.CurrentSnapshot.PlayerSquads.FirstOrDefault(s => s.Id == led)?.LeaderAhead ?? false;
        player.Say(new SquadShapeCommand(led, LeaderAhead: !ahead) { Tick = player.Session.CommandTick });
        return true;
    }

    /// <summary>
    /// A row of the list picked (<c>squad:shape</c>): asks the world for the shape and closes the list.
    /// </summary>
    void Choose(string argument)
    {
        _open = null;
        var parts = argument.Split(':');
        if (parts.Length != 2 || !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int squad)) return;
        if (!int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)) return;

        var shape = (FormationShape)value;
        if (Enum.IsDefined(shape)) player.Say(new SquadShapeCommand(squad, Shape: shape) { Tick = player.Session.CommandTick });
    }

    /// <summary>
    /// The open list of <paramref name="squad"/> at <paramref name="area"/>: a backing and a row per shape, the squad's own in the checked colour.
    /// </summary>
    void AddList(SquadView squad, UiRect area, string id, UiRect clip)
    {
        _list.Add(new($"squad-{id}-shape-list", "Widget", area, "", "", ListSkin, true, new Dictionary<string, string>(), Vector4.Zero,
            Clip: clip));
        var shapes = FormationShapes.All;
        float row = (area.Height - 4) / shapes.Count;
        for (int k = 0; k < shapes.Count; k++)
        {
            var rect = new UiRect(area.X + 2, area.Y + 2 + k * row, area.Width - 4, row);
            string value = ((int)shapes[k]).ToString(CultureInfo.InvariantCulture);
            var colour = shapes[k] == squad.Shape ? ChosenColour : TextColour;
            _list.Add(Button($"squad-{id}-shape-{value}", rect, Name(shapes[k]), $"{ChooseAction}{id}:{value}", clip, "", colour));
        }
    }

    /// <summary>
    /// The button's text for <paramref name="shape"/>, in capitals as the box's DELETE.
    /// </summary>
    internal static string Caption(FormationShape shape) => Loc.Tr("FORMATION: {1}", Name(shape));

    /// <summary>
    /// A shape's name in capitals.
    /// </summary>
    internal static string Name(FormationShape shape) => shape switch
    {
        FormationShape.Box => Loc.Tr("BOX"),
        FormationShape.Circle => Loc.Tr("CIRCLE"),
        FormationShape.Wedge => Loc.Tr("WEDGE"),
        FormationShape.Column => Loc.Tr("COLUMN"),
        _ => Loc.Tr("LINE"),
    };

    /// <summary>
    /// The squad id after <paramref name="prefix"/> in <paramref name="action"/>, null for another action.
    /// </summary>
    internal static int? Squad(string action, string prefix) =>
        action.StartsWith(prefix, StringComparison.Ordinal)
            && int.TryParse(action.AsSpan(prefix.Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out int squad)
            ? squad
            : null;

    /// <summary>
    /// The part of <paramref name="box"/> at <paramref name="share"/> (left, top, width, height as shares of it).
    /// </summary>
    internal static UiRect Part(UiRect box, Vector4 share) =>
        new(box.X + box.Width * share.X, box.Y + box.Height * share.Y, box.Width * share.Z, box.Height * share.W);

    /// <summary>
    /// A button in the DELETE button's look: its skin, painted font, centred text and colours.
    /// </summary>
    internal static UiControl Button(string name, UiRect bounds, string caption, string action, UiRect clip, string tooltip, Vector4? colour = null)
    {
        var properties = new Dictionary<string, string> { ["FontName"] = "Kenshi_PaintedTextFont_Medium", ["TextAlign"] = "Center" };
        if (tooltip.Length > 0) (properties[Ui.UiTooltips.Type], properties[Ui.UiTooltips.Text]) = ("0", tooltip);

        return new(name, "Button", bounds, caption, action, ButtonSkin, true, properties, Vector4.Zero, colour ?? TextColour, HoverColour,
            PushedColour, new Vector4(0, 0, 0, 1), Clip: clip);
    }

    /// <summary>
    /// The leader-ahead tick box, checked when <paramref name="ticked"/>.
    /// </summary>
    static UiControl Tick(string name, UiRect bounds, bool ticked, string action, UiRect clip)
    {
        string state = ticked ? "true" : "false";
        var properties = new Dictionary<string, string>
        {
            ["Checked"] = state,
            ["StateSelected"] = state,
            [Ui.UiTooltips.Type] = "0",
            [Ui.UiTooltips.Text] = Loc.Tr(
                "Leader in front: when the squad follows its leader, the leader walks alone ahead and the formation follows behind."),
        };
        return new(name, "Button", bounds, "", action, TickSkin, true, properties, Vector4.Zero, Clip: clip);
    }
}
