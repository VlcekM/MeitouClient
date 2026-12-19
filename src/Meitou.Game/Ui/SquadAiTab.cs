using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;

namespace Meitou.Game.Ui;

/// <summary>
/// The overview's AI tab (docs/game/ai-tasks.md "Squad AI options"): a tick button per squad AI option in <c>AIOptions</c>, the hovered one's
/// tooltip (a static tooltip, PlayerInterface.TooltipRuntime.AddHoverLabel) in <c>AIToolTip</c> (captions and tooltips are the original's,
/// <c>FUN_140005e11</c>; the row order follows their order in the exe, <b>Observed</b>), the mods' tick buttons after them, and the Follow
/// Formation combo, then (Meitou's, while the world has more than one human faction) the Haul to storage line. The changes are
/// <see cref="SquadAiCommand"/>s, <see cref="SquadFormationCommand"/>s and <see cref="HaulReachCommand"/>s, and the mods' own commands.
/// </summary>
sealed class SquadAiTab(PlayerInterface player)
{
    /// <summary>
    /// The AI tab's index in the overview's <c>TabsMain</c>.
    /// </summary>
    internal const int AiTab = 6;

    /// <summary>
    /// The tick buttons in order: the option each toggles, its caption and its tooltip.
    /// </summary>
    internal static readonly (SquadAi Option, string Caption, string Tip)[] AiOptionRows =
    [
        (SquadAi.Ditch, "Ditch items", "If they have nothing else to do, characters will automatically put any excess materials they are carrying "
            + "into storage.  This can help to un-block the base AI when things grind to a halt from over-filled inventories."),
        (SquadAi.Sleep, "Sleep when injured", "Characters will automatically go to bed if they are injured and have nothing else to do"),
        (SquadAi.Sit, "Sit when idle", "Idle characters at home will sit down on chairs and benches, if you have any"),
        (SquadAi.Heal, "Heal Allies", "Characters with the medic job will also heal characters of allied factions"),
        (SquadAi.Help, "Help Allies", "Characters will help out characters from other allied factions if they are under attack"),
        (SquadAi.Rescue, "Rescue Allies", "Characters with the rescue job will also rescue allied characters from other factions"),
        (SquadAi.Share, "Share Food", "Characters in a squad will automatically share any of their food that is in a backpack (if in range)."),
        (SquadAi.Feed, "Feed Animals", "If food is running low, you can elect not to feed your animals."),
        (SquadAi.ShootFirst, "Shoot first, ask later", "Your turret gunners will shoot at any potentially dangerous but neutral targets, such as "
            + "wild animals or bandits, without waiting for them to attack the base first."),
        // Meitou-only lines (not in the original's tab).
        (SquadAi.HealNeutrals, "Heal Neutrals", "Characters with the medic job will also heal downed characters of factions that are not hostile"),
        (SquadAi.HealAll, "Heal All", "Characters with the medic job will heal any downed character, enemies included"),
        (SquadAi.HealPlayers, "Heal Players", "Characters with the medic job will also heal downed characters of other players' factions that "
            + "are not hostile"),
        (SquadAi.SkipCarried, "Heal Carried", "Characters with the medic job will also heal non-allied characters that your characters are carrying"),
    ];

    /// <summary>
    /// The options whose line reads ticked while the option is off (Heal Carried, the original's behaviour, is <see cref="SquadAi.SkipCarried"/> clear).
    /// </summary>
    internal const SquadAi InvertedOptions = SquadAi.SkipCarried;

    /// <summary>
    /// The Follow Formation items in the original's order (<c>FUN_140494ce0</c>: Random 0, Military 2, Caravan 1).
    /// </summary>
    internal static readonly (SquadFormation Formation, string Caption)[] FormationItems =
        [(SquadFormation.Random, "Random"), (SquadFormation.Military, "Military"), (SquadFormation.Caravan, "Caravan")];

    /// <summary>
    /// The Haul to storage choices in their order on both UI styles (<see cref="HaulReach"/>).
    /// </summary>
    internal static readonly (HaulReach Reach, string Caption)[] HaulReachItems =
        [(HaulReach.Private, "Private"), (HaulReach.Ally, "Ally"), (HaulReach.Coalition, "Coalition"), (HaulReach.Public, "Public")];

    /// <summary>
    /// The Haul to storage line's tooltip.
    /// </summary>
    internal static string HaulReachTip => Loc.Tr("Which storage your characters pick on their own to put away or fetch items. Private: only your "
        + "faction's. Ally: permanent allies' shared storage. Coalition: allies' and coalition mates' shared storage. Public: any public storage.");

    /// <summary>
    /// Whether the AI tab shows Haul to storage: the world has more than one human faction (with one, nobody else's storage is there to tell apart).
    /// </summary>
    internal static bool ShowsHaulReach(Meitou.Simulation.WorldSnapshot snapshot) => snapshot.HumanFactions.Count >= 2;

    /// <summary>
    /// The localised caption of <paramref name="reach"/>.
    /// </summary>
    internal static string HaulReachCaption(HaulReach reach) => reach switch
    {
        HaulReach.Ally => Loc.Tr("Ally"),
        HaulReach.Coalition => Loc.Tr("Coalition"),
        HaulReach.Public => Loc.Tr("Public"),
        _ => Loc.Tr("Private"),
    };

    /// <summary>
    /// The next <see cref="HaulReach"/> choice in cycle order (<c>Private</c> -> <c>Ally</c> -> <c>Public</c> -> <c>Private</c>).
    /// </summary>
    internal static HaulReach NextHaulReach(HaulReach current) =>
        HaulReachItems[(Math.Max(0, Array.FindIndex(HaulReachItems, h => h.Reach == current)) + 1) % HaulReachItems.Length].Reach;

    /// <summary>
    /// Tooltip for a per-job Haul to storage cycle button showing its effective <paramref name="reach"/>.
    /// </summary>
    internal static string JobHaulReachTip(HaulReach reach) =>
        Loc.Tr("Haul to storage: {1}. Click to cycle Private, Ally, Coalition, Public.", HaulReachCaption(reach));

    /// <summary>
    /// The press action of the faithful Haul to storage button: the next choice.
    /// </summary>
    const string HaulReachAction = "ai-haul-reach";

    /// <summary>
    /// The formation combo box's widget name in the overview layout.
    /// </summary>
    const string FormationCombo = "FormationCombo";

    /// <summary>
    /// Where the formation combo box was put into the overview layout (fractions of <c>AIOptions</c>); it is put there again when the panel's size
    /// moves it.
    /// </summary>
    string? _formationComboPlace;

    /// <summary>
    /// The press action prefix of the mods' tick buttons (then the button's index in <see cref="_modOptions"/>).
    /// </summary>
    const string ModOptionAction = "ai-mod-option:";

    /// <summary>
    /// The tick buttons the mods' interface extensions added when the tab was last laid out; a press runs the one shown.
    /// </summary>
    IReadOnlyList<UiSquadAiOption> _modOptions = [];

    /// <summary>
    /// The AI tab's content while it is the overview's open tab: a tick button per option (ticked when the player faction has it on), then the
    /// mods' tick buttons (<see cref="PlayerInterface.ModSquadAiOptions"/>), then the formation line.
    /// </summary>
    internal void AddAiContent(List<UiControl> controls)
    {
        if (player.FaithfulScreens.GetTab("overview", "TabsMain") != AiTab || controls.FirstOrDefault(c => c.Name == "AIOptions") is not { } panel)
        {
            _modOptions = [];
            return;
        }

        var snapshot = player.Session.CurrentSnapshot;
        var on = snapshot.SquadAi;
        _modOptions = player.ModSquadAiOptions(snapshot);
        int rows = AiOptionRows.Length + _modOptions.Count;

        // The original's panel is sized for its nine lines and the formation; lines shrink when the Meitou-only and the mods' ones do not fit.
        bool haul = ShowsHaulReach(snapshot);
        float line = MathF.Min(MathF.Max(22, 30 * player.UiScale), panel.Bounds.Height / (rows + (haul ? 2 : 1)));

        for (int i = 0; i < AiOptionRows.Length; i++)
        {
            var (option, caption, tip) = AiOptionRows[i];
            string action = "ai-option:" + i.ToString(CultureInfo.InvariantCulture);
            bool ticked = (on & option) != 0 != ((InvertedOptions & option) != 0);
            controls.Add(OptionButton($"ai-option-{i}", Loc.Tr(caption), action, tip, ticked, panel.Bounds, i, line));
        }

        for (int k = 0; k < _modOptions.Count; k++)
        {
            var mod = _modOptions[k];
            string action = ModOptionAction + k.ToString(CultureInfo.InvariantCulture);
            int row = AiOptionRows.Length + k;
            controls.Add(OptionButton($"ai-mod-option-{k}", mod.Caption, action, mod.Tooltip, mod.Ticked, panel.Bounds, row, line));
        }

        AddFormationRow(controls, panel.Bounds, rows * line, line - 4);
        if (haul) AddHaulReachRow(controls, panel.Bounds, snapshot.HaulReach, (rows + 1) * line, line - 4);
    }

    /// <summary>
    /// The Haul to storage line under the formation's: its caption on the left and, where the formation's combo stands, a button naming the
    /// faction's choice that moves to the next one (Private, Ally, Public, then Private again); the tooltip in <c>AIToolTip</c>.
    /// </summary>
    static void AddHaulReachRow(List<UiControl> controls, UiRect panel, HaulReach current, float top, float height)
    {
        const float width = 0.35f;
        var tip = UiTooltips.TextProperties(HaulReachTip, "static:AIToolTip");
        var labelBounds = new UiRect(panel.X + 6, panel.Y + top, panel.Width * (0.97f - width) - 6, height);
        controls.Add(new("ai-haul-reach-label", "TextBox", labelBounds, Loc.Tr("Haul to storage"), "", "Kenshi_TextboxStandardText", true,
            new Dictionary<string, string>(tip) { ["TextAlign"] = "Left VCenter" }, Vector4.Zero, Pickable: true, Clip: panel));

        int i = Math.Max(0, Array.FindIndex(HaulReachItems, h => h.Reach == current));
        var buttonBounds = new UiRect(panel.X + panel.Width * (0.97f - width), panel.Y + top, panel.Width * width, height);
        var properties = new Dictionary<string, string>(tip)
        {
            ["FontName"] = "Kenshi_PaintedTextFont_Medium",
            ["TextAlign"] = "Center",
        };
        controls.Add(new("ai-haul-reach", "Button", buttonBounds, Loc.Tr(HaulReachItems[i].Caption), HaulReachAction, "Kenshi_Button1Skin", true,
            properties, Vector4.Zero, Pickable: true, Clip: panel));
    }

    /// <summary>
    /// A tick button in row <paramref name="row"/> of the panel, its tooltip shown in <c>AIToolTip</c>.
    /// </summary>
    static UiControl OptionButton(string name, string caption, string action, string tip, bool ticked, UiRect panel, int row, float line)
    {
        var bounds = new UiRect(panel.X + 6, panel.Y + row * line, panel.Width - 12, line - 4);
        var properties = new Dictionary<string, string>(UiTooltips.TextProperties(tip, "static:AIToolTip"))
        {
            ["Checked"] = ticked ? "true" : "false",
            ["StateSelected"] = ticked ? "true" : "false",
            ["FontName"] = "Kenshi_PaintedTextFont_Medium",
            ["TextAlign"] = "Center",
        };
        return new(name, "Button", bounds, caption, action, "Kenshi_TickButton1Skin", true, properties, Vector4.Zero, Pickable: true, Clip: panel);
    }

    /// <summary>
    /// The AI tab's last line (<c>FUN_140494ce0</c>, a <c>DataPanelLine_DropBox</c>): "Follow Formation" with a <c>Kenshi_ComboBox</c> right-aligned
    /// at 0.97 of the panel's width, its tooltip "Formation used when squad members are following a leader" in <c>AIToolTip</c>. The combo is a
    /// widget of the overview layout (the screen runs its popup); its width, 0.35 of the panel, is an engine choice (the original's size is
    /// <b>Unknown</b>).
    /// </summary>
    void AddFormationRow(List<UiControl> controls, UiRect panel, float top, float height)
    {
        if (panel.Height <= 0 || panel.Width <= 0) return;

        const float width = 0.35f;
        float y = top / panel.Height, h = height / panel.Height;
        var labelBounds = new UiRect(panel.X + 6, panel.Y + top, panel.Width * (0.97f - width) - 6, height);
        var labelTip = UiTooltips.TextProperties("Formation used when squad members are following a leader", "static:AIToolTip");
        controls.Add(new("ai-formation-label", "TextBox", labelBounds, Loc.Tr("Follow Formation"), "", "Kenshi_TextboxStandardText", true,
            new Dictionary<string, string>(labelTip) { ["TextAlign"] = "Left VCenter" }, Vector4.Zero, Pickable: true, Clip: panel));
        string place = string.Create(CultureInfo.InvariantCulture, $"{y:0.0000} {h:0.0000}");
        if (place == _formationComboPlace) return;

        _formationComboPlace = place;
        var layout = player.FaithfulScreens.Layout("overview");

        // The screen's layout is expanded already (its expansion stops at resolved templates), so the combo's template is expanded on its own first.
        var widget = new MyGuiWidget("ComboBox", FormationCombo, "Kenshi_ComboBox", "", "Left Top", new(0.97f - width, y, width, h), true,
            new Dictionary<string, string> { ["ReadOnly"] = "true" }, new Dictionary<string, string>(), []);
        var combo = MyGuiTemplates.Expand(new MyGuiLayout(layout.Version, [widget]), player.UiResources).Roots[0];

        MyGuiWidget Put(MyGuiWidget w) => w.Name == "AIOptions"
            ? w with { Children = [.. w.Children.Where(c => c.Name != FormationCombo), combo] }
            : w with { Children = [.. w.Children.Select(Put)] };

        player.FaithfulScreens.Replace("overview", layout with { Roots = [.. layout.Roots.Select(Put)] });
    }

    /// <summary>
    /// The combo's items and the player faction's formation (<see cref="Meitou.Simulation.WorldSnapshot.FactionFormation"/>), once the combo is in the layout.
    /// </summary>
    internal void BindFormation(UiBindings b)
    {
        if (_formationComboPlace is null) return;

        int current = player.Session.CurrentSnapshot.FactionFormation;
        b.Lists[FormationCombo] =
            [.. FormationItems.Select(f => new UiListItem(((int)f.Formation).ToString(CultureInfo.InvariantCulture), Loc.Tr(f.Caption)))];
        b.SelectedItems[FormationCombo] = Array.FindIndex(FormationItems, f => (int)f.Formation == current);
    }

    /// <summary>
    /// An overview event for the AI tab: a formation picked in the combo, a tick button pressed (the option flips) or a mod's tick button pressed
    /// (its press runs).
    /// </summary>
    internal void AiAction(MyGuiEvent e)
    {
        if (e.Widget == FormationCombo && e.Action == "select")
        {
            if (int.TryParse(e.Text, CultureInfo.InvariantCulture, out int formation) && Enum.IsDefined((SquadFormation)formation))
                player.Say(new SquadFormationCommand((SquadFormation)formation) { Tick = player.Session.CommandTick });

            return;
        }

        if (e.Action == HaulReachAction)
        {
            var current = player.Session.CurrentSnapshot.HaulReach;
            int next = (Math.Max(0, Array.FindIndex(HaulReachItems, h => h.Reach == current)) + 1) % HaulReachItems.Length;
            player.Say(new HaulReachCommand(HaulReachItems[next].Reach) { Tick = player.Session.CommandTick });
            return;
        }

        if (e.Action.StartsWith(ModOptionAction, StringComparison.Ordinal))
        {
            if (int.TryParse(e.Action.AsSpan(ModOptionAction.Length), CultureInfo.InvariantCulture, out int k) && (uint)k < (uint)_modOptions.Count)
                _modOptions[k].Press();

            return;
        }

        if (!e.Action.StartsWith("ai-option:", StringComparison.Ordinal)
            || !int.TryParse(e.Action.AsSpan(10), CultureInfo.InvariantCulture, out int i) || (uint)i >= (uint)AiOptionRows.Length)
        {
            return;
        }

        var option = AiOptionRows[i].Option;
        player.Say(new SquadAiCommand(option, (player.Session.CurrentSnapshot.SquadAi & option) == 0) { Tick = player.Session.CommandTick });
    }
}
