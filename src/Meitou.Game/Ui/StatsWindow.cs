using System.Globalization;
using System.Numerics;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Ui;
using Meitou.Simulation.Bodies;

namespace Meitou.Game.Ui;

/// <summary>
/// The character's stats window (docs/game/ui-screens.md): the skills by category with their levels and the next level's progress.
/// </summary>
sealed class StatsWindow(PlayerInterface player)
{
    /// <summary>
    /// The stats' help texts (the catalog's lines).
    /// </summary>
    internal StatHelpCatalog StatHelp = new();

    /// <summary>
    /// The stat whose description shows, by its number as text (none at first).
    /// </summary>
    internal string SelectedStat = "";

    /// <summary>
    /// The race XP bonus paragraph the last description ended with; empty for none.
    /// </summary>
    string _raceBonusLine = "";

    /// <summary>
    /// What the window keeps to itself, for its extensions (<see cref="UiScreenContext.State"/>): the selected stat and the race bonus paragraph of
    /// the content laid out last.
    /// </summary>
    internal IReadOnlyDictionary<string, string> ScreenState() =>
        new Dictionary<string, string>(StringComparer.Ordinal) { ["selected"] = SelectedStat, ["race-bonus-line"] = _raceBonusLine };

    /// <summary>
    /// Whether the window was open at the last <see cref="PollStatHover"/>.
    /// </summary>
    bool _statsOpen;

    /// <summary>
    /// The description panels' scroll views (<see cref="ScrollBars.DatapanelView"/> ids, and their bars' prefixes): the original makes both
    /// panels DatapanelGUIs with the scroll flag (<c>FUN_1408ba700</c>).
    /// </summary>
    const string AffectsView = "stats-description-1", BodyView = "stats-description-2";

    /// <summary>
    /// The stat the description panels were last filled for: the original fills them anew only when the stat pointed at changes
    /// (<c>FUN_1408b9270</c>), and a panel filled anew shows its top.
    /// </summary>
    string _describedStat = "";

    /// <summary>
    /// The category titles are the catalog's own words in dashes ("-Weapons-"): the layout has no text for them (docs/native-ui.md). Each column's
    /// headings: the row they come before and the caption.
    /// </summary>
    internal static readonly (int Before, string Caption)[][] StatHeadings =
    [
        [], [(0, "Weapons")], [(0, "Combat"), (4, "Ranged")],
        [(0, "Thievery"), (4, "Athletics")], [(0, "Sciences"), (4, "Trades")],
    ];

    /// <summary>
    /// The attributes and four skill columns, ordered as observed in the supplied original-game screenshot.
    /// </summary>
    internal static readonly StatsEnumerated[][] StatPanels =
    [
        [StatsEnumerated.Strength, StatsEnumerated.Toughness, StatsEnumerated.Dexterity, StatsEnumerated.Perception],
        [
            StatsEnumerated.Katanas, StatsEnumerated.Sabres, StatsEnumerated.Hackers, StatsEnumerated.HeavyWeapons, StatsEnumerated.Blunt,
            StatsEnumerated.Polearms,
        ],
        [StatsEnumerated.MeleeAttack, StatsEnumerated.MeleeDefence, StatsEnumerated.Dodge, StatsEnumerated.MartialArts,
            StatsEnumerated.Turrets, StatsEnumerated.Crossbows, StatsEnumerated.FriendlyFire],
        [StatsEnumerated.Stealth, StatsEnumerated.Lockpicking, StatsEnumerated.Thieving, StatsEnumerated.Assassination, StatsEnumerated.Athletics,
            StatsEnumerated.Swimming],
        [StatsEnumerated.Medic, StatsEnumerated.Engineering, StatsEnumerated.Robotics, StatsEnumerated.Science,
            StatsEnumerated.SmithingWeapon, StatsEnumerated.SmithingArmour, StatsEnumerated.SmithingBow, StatsEnumerated.Labouring,
            StatsEnumerated.Farming,
            StatsEnumerated.Cooking],
    ];

    /// <summary>
    /// Each column's first line shown (0 unless it scrolls) and the lines its panel cannot show, as laid out last.
    /// </summary>
    readonly int[] _firstLine = new int[StatPanels.Length], _hiddenLines = new int[StatPanels.Length];

    /// <summary>
    /// Each column's panel as laid out last; null while the window is shut or the column fits.
    /// </summary>
    readonly UiRect?[] _scrolledPanels = new UiRect?[StatPanels.Length];

    /// <summary>
    /// The prefix of a code mod's skill in <see cref="SelectedStat"/> and its rows' actions, before its index in <see cref="ModSkills.All"/>.
    /// </summary>
    internal const string ModSkillPrefix = "mod:";

    /// <summary>
    /// The stats window's geometry: 980 x 650 at the inventory scale, the attributes and skills titles placed, the derived stats hidden.
    /// </summary>
    internal void BindStatsGeometry(MyGuiLayout layout, UiBindings bindings)
    {
        bindings.TemplateScale = player.UiScale;
        bindings.Positions["Root"] = new(0, 0, 980 * player.UiScale, 650 * player.UiScale);
        bindings.Hidden.Add("lbDerivedStats");

        // The installed layout includes an unused derived-statistics column. The runtime screen
        // gives that space to skills and description (observed in the original-game reference).
        foreach (var widget in layout.Widgets)
        {
            if (widget.Children.Any(c => c.Name == "StatisticsPanel")) bindings.HiddenWidgets.Add(widget);
            if (widget.Children.Any(c => c.Name == "Skills1Panel"))
                bindings.RelativePositions[widget] = new(0.272f, 0.0409836f, 0.723f, 0.508197f);
            if (widget.Children.Any(c => c.Name == "Description1Panel"))
                bindings.RelativePositions[widget] = new(0.0039557f, 0.555738f, 0.991f, 0.427869f);
            if (widget.Children.Any(c => c.Name == "AttributesPanel"))
                bindings.RelativePositions[widget] = new(0.00791139f, 0.0409836f, 0.25f, 0.295082f);
        }

        if (layout.Find("lbAttributes") is { } attributes)
            bindings.RelativePositions[attributes] = new(0.00791139f, 0.0163934f, 0.25f, 0.0327869f);
        if (layout.Find("lbSkills") is { } skills)
            bindings.RelativePositions[skills] = new(0.272f, 0.0163934f, 0.723f, 0.0327869f);
    }

    /// <summary>
    /// The wheel over a skill column with more lines than it shows: a line a step (up shows earlier lines); over a description panel whose bar
    /// shows, 50 pixels a step, as MyGUI's ScrollView (docs/formats/mygui.md "ScrollView"); false elsewhere, and always while the column or the
    /// panel fits.
    /// </summary>
    internal bool StatsWheel(Vector2 p, float steps)
    {
        if (steps == 0 || !player.FaithfulScreens.IsOpen("stats")) return false;

        var bars = player.ScrollBars;
        float wheelStep = 50 * player.UiScale;
        if (bars.ViewWheel(AffectsView, p, steps, wheelStep) || bars.ViewWheel(BodyView, p, steps, wheelStep)) return true;

        for (int column = 0; column < StatPanels.Length; column++)
        {
            if (_scrolledPanels[column] is not { } rect || !rect.Contains(p.X, p.Y)) continue;

            _firstLine[column] = Math.Clamp(_firstLine[column] - Math.Sign(steps), 0, _hiddenLines[column]);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Once a frame: the description shows the stat whose row is under the pointer and keeps the last one once the pointer leaves the rows; the
    /// window opens with none (docs/game/ui-screens.md).
    /// </summary>
    internal void PollStatHover()
    {
        bool open = player.FaithfulScreens.IsOpen("stats");
        if (open && !_statsOpen) SelectedStat = "";
        _statsOpen = open;

        if (open && player.FaithfulScreens.HitTest(player.Mouse) is { Screen: "stats", Control.Action: var action }
            && action.StartsWith("stat:", StringComparison.Ordinal))
        {
            SelectedStat = action[5..];
        }
    }

    /// <summary>
    /// The stat rows of the first selected character: each column's headings, labels and values (pointing at a row or clicking it shows the
    /// stat's description).
    /// </summary>
    internal void AddStatsContent(List<UiControl> controls)
    {
        var lead = player.Selected().FirstOrDefault();
        _raceBonusLine = "";

        // The skill columns sit in Kenshi_GenericTextBoxSkin frames; the attributes column's frame has no text colour, so its painted labels
        // keep the painted-text template's.
        string statInk = MyGuiColours.TemplateInk(player.UiResources, "Kenshi_GenericTextBoxSkin");
        string attributeInk = player.StatLabelColour;
        for (int column = 0; column < StatPanels.Length; column++)
        {
            string name = column == 0 ? "AttributesPanel" : $"Skills{column}Panel";
            if (controls.FirstOrDefault(c => c.Name == name) is not { } panel) continue;
            float rowHeight = RowHeight(column, panel);
            Scroll(column, panel, rowHeight);
            var rows = new StatColumn(controls, panel, name, player.UiScale, rowHeight, attributeInk, _firstLine[column]);
            rows.Add(column, lead, statInk, stat => WrapsLabel(column, stat, panel));
            rows.AddArrows(_hiddenLines[column]);
        }

        AddStatDescription(controls);
        if (lead is not null && player.ModStats is { Any: true } modStats) modStats.Contribute(lead.Id, controls);
    }

    /// <summary>
    /// A column's row height (<see cref="ColumnScroll.RowHeight"/>); a column of more lines than it shows scrolls (<see cref="StatsWheel"/>).
    /// </summary>
    float RowHeight(int column, UiControl panel) => ColumnScroll.RowHeight(Lines(column, panel), panel.Bounds.Height, player.UiScale);

    /// <summary>
    /// A column's lines: the game's rows and headings, then the code mods' skills and group headings.
    /// </summary>
    int Lines(int column, UiControl panel) =>
        column == 0 ? VanillaLines(0, panel) : VanillaLines(column, panel) + ModSkills.Lines(ModSkills.All, (SkillColumn)column);

    /// <summary>
    /// How far <paramref name="column"/> may scroll at <paramref name="rowHeight"/>: the lines the panel cannot show, its first line kept within
    /// them, and the panel the wheel scrolls it over.
    /// </summary>
    void Scroll(int column, UiControl panel, float rowHeight)
    {
        int shown = ColumnScroll.Shown(panel.Bounds.Height, rowHeight);
        _hiddenLines[column] = column == 0 ? 0 : Math.Max(0, Lines(column, panel) - shown);
        _firstLine[column] = Math.Clamp(_firstLine[column], 0, _hiddenLines[column]);
        _scrolledPanels[column] = _hiddenLines[column] > 0 ? panel.Bounds : null;
    }

    /// <summary>
    /// The lines the game's rows of <paramref name="column"/> take: its stats, the two-line ones once more, and its headings.
    /// </summary>
    int VanillaLines(int column, UiControl panel) =>
        StatPanels[column].Length + StatPanels[column].Count(stat => WrapsLabel(column, stat, panel)) + StatHeadings[column].Length;

    /// <summary>
    /// Whether a skill's label is wider than its place beside the value in <paramref name="panel"/>, so it takes two lines; the attributes' never
    /// do. Measured in the label's font, so a label that fits stays one line in every language and scale ("Crossbow smith" stood alone in a
    /// two-line row, #2091).
    /// </summary>
    bool WrapsLabel(int column, StatsEnumerated stat, UiControl panel)
    {
        if (column == 0 || !player.CanMeasureUiText) return false;

        float width = StatColumn.LabelWidth(panel.Bounds.Width, player.UiScale);
        return player.MeasureUiText(StatColumn.SkillFont, StatLabel(stat), 0, player.StandardPixels)!.Value.Width > width;
    }

    /// <summary>
    /// One column's rows as they are laid down from the panel's top: the game's stats under their headings, then the code mods' skills of the
    /// column, grouped ones under their own headings (<see cref="ModSkills.Listed"/>). <paramref name="attributeInk"/> colours the attributes
    /// column's game stats.
    /// </summary>
    sealed class StatColumn(List<UiControl> controls, UiControl panel, string name, float scale, float rowHeight, string attributeInk,
        int firstLine)
    {
        /// <summary>
        /// The skill rows' font.
        /// </summary>
        public const string SkillFont = "Kenshi_StandardFont_Medium";

        /// <summary>
        /// The clip of every row: the panel within its own clip.
        /// </summary>
        readonly UiRect _clip = panel.Bounds.Intersect(panel.Clip ?? panel.Bounds);

        /// <summary>
        /// The next row's top: the panel's, less the lines scrolled past.
        /// </summary>
        float _y = panel.Bounds.Y - firstLine * rowHeight;

        /// <summary>
        /// Adds the column's rows for <paramref name="lead"/>.
        /// </summary>
        public void Add(int column, Simulation.CharacterSnapshot? lead, string statInk, Func<StatsEnumerated, bool> wraps)
        {
            for (int i = 0; i < StatPanels[column].Length; i++)
            {
                foreach (var heading in StatHeadings[column].Where(h => h.Before == i)) AddHeading($"{name}-heading-{i}", heading.Caption);
                AddStat(column, i, lead, statInk, wraps(StatPanels[column][i]));
            }

            foreach (var (index, heading) in ModSkills.Listed(ModSkills.All, (SkillColumn)column))
            {
                if (heading is not null) AddHeading($"{name}-mod-heading-{index}", heading);
                AddModSkill(index, lead, statInk);
            }
        }

        /// <summary>
        /// <c>^</c> at the top right while lines are scrolled past above and <c>v</c> at the bottom right while <paramref name="hidden"/> lines
        /// are not all scrolled into view, left of the values.
        /// </summary>
        public void AddArrows(int hidden)
        {
            if (hidden == 0) return;

            float shown = ColumnScroll.Shown(panel.Bounds.Height, rowHeight);
            if (firstLine > 0) Arrow($"{name}-scroll-up", "^", panel.Bounds.Y);
            if (firstLine < hidden) Arrow($"{name}-scroll-down", "v", panel.Bounds.Y + (shown - 1) * rowHeight);
        }

        /// <summary>
        /// A scroll arrow on the row at <paramref name="top"/>.
        /// </summary>
        void Arrow(string controlName, string caption, float top)
        {
            var properties = new Dictionary<string, string>
            {
                ["FontName"] = "Kenshi_StandardFont_Medium", ["TextColour"] = PlayerInterface.TitleColour, ["TextAlign"] = "Center VCenter",
            };
            var bounds = new UiRect(panel.Bounds.X + panel.Bounds.Width - 46 * scale, top, 12 * scale, rowHeight);
            controls.Add(new(controlName, "TextBox", bounds, caption, "", "", true, properties, Vector4.Zero, Pickable: false, Clip: _clip));
        }

        /// <summary>
        /// A category title in dashes.
        /// </summary>
        void AddHeading(string controlName, string caption)
        {
            string title = "-" + Loc.Tr(caption) + "-";
            Text(controlName, title, "Kenshi_StandardFont_Large", PlayerInterface.TitleColour, "Left VCenter", "", heading: true);
            _y += rowHeight;
        }

        /// <summary>
        /// The game's stat <paramref name="i"/> of the column: its label and whole level.
        /// </summary>
        void AddStat(int column, int i, Simulation.CharacterSnapshot? lead, string statInk, bool wrapLabel)
        {
            var stat = StatPanels[column][i];
            string id = ((int)stat).ToString(CultureInfo.InvariantCulture), action = "stat:" + id;
            string label = column == 0 ? StatLabel(stat).ToUpperInvariant() : StatLabel(stat);
            string font = column == 0 ? "Kenshi_PaintedTextFont_Medium" : SkillFont;
            string colour = column == 0 ? attributeInk : statInk;
            Text($"{name}-label-{i}", label, font, colour, "Left VCenter", action, wrap: wrapLabel);

            // The whole level, truncated like the next-level bar's split (rounding showed 12.5 as 13 with the bar at 50 %, #514).
            float level = MathF.Floor(lead?.AllSkills.ElementAtOrDefault((int)stat) ?? 0);
            Text($"{name}-value-{i}", level.ToString("0", CultureInfo.InvariantCulture), font, colour, "Right VCenter", action);
            _y += column == 0 ? 20 * scale : rowHeight * (wrapLabel ? 2 : 1);
        }

        /// <summary>
        /// Code mod skill <paramref name="index"/> of <see cref="ModSkills.All"/>: its label and whole level, on one line.
        /// </summary>
        void AddModSkill(int index, Simulation.CharacterSnapshot? lead, string statInk)
        {
            string action = "stat:" + ModSkillPrefix + index.ToString(CultureInfo.InvariantCulture);
            string level = MathF.Floor(lead?.ModSkills.ElementAtOrDefault(index) ?? 0).ToString("0", CultureInfo.InvariantCulture);
            Text($"{name}-mod-label-{index}", Loc.Tr(ModSkills.All[index].Label), SkillFont, statInk, "Left VCenter", action);
            Text($"{name}-mod-value-{index}", level, SkillFont, statInk, "Right VCenter", action);
            _y += rowHeight;
        }

        /// <summary>
        /// One text of the row at the current top: a heading across the panel, a value at its right, else a label beside the value.
        /// </summary>
        void Text(string controlName, string caption, string font, string colour, string align, string action, bool heading = false,
            bool wrap = false)
        {
            // A row scrolled out of the panel is left out, so it can't be pointed at over the description below.
            float height = rowHeight * (wrap ? 2 : 1);
            if (_y < panel.Bounds.Y - 0.5f || _y + height > panel.Bounds.Y + panel.Bounds.Height + 0.5f) return;

            var properties = new Dictionary<string, string> { ["FontName"] = font, ["TextColour"] = colour, ["TextAlign"] = align };
            if (wrap) properties["WordWrap"] = "true";

            // Runtime category titles are larger than the surrounding standard text.
            if (heading) properties["FontPixels"] = Math.Max(8, (int)MathF.Round(18 * scale)).ToString(CultureInfo.InvariantCulture);
            bool value = align.StartsWith("Right", StringComparison.Ordinal);
            float valueWidth = ValueWidth(scale);
            controls.Add(new(controlName, action.Length > 0 ? "Button" : "TextBox",
                new(panel.Bounds.X + (heading ? 5 * scale : value ? panel.Bounds.Width - valueWidth : 0), _y - (heading ? 2 * scale : 0),
                    heading ? panel.Bounds.Width - 5 * scale : value ? valueWidth : LabelWidth(panel.Bounds.Width, scale),
                    heading ? 24 * scale : rowHeight * (wrap ? 2 : 1)), caption, action, "", true,
                properties,
                Vector4.Zero, Pickable: action.Length > 0, Clip: _clip));
        }

        /// <summary>
        /// A row's value width at the right of the panel.
        /// </summary>
        static float ValueWidth(float scale) => 32 * scale;

        /// <summary>
        /// A row's label width in a panel <paramref name="panelWidth"/> wide: left of the value, with a gap.
        /// </summary>
        public static float LabelWidth(float panelWidth, float scale) => Math.Max(0, panelWidth - ValueWidth(scale) - 4 * scale);
    }

    /// <summary>
    /// The selected stat's description panels: the left one lists what the stat affects (with the lead's numbers) and how it trains, the right
    /// one shows the progress to the next level, the description and the lead's XP multiplier; each scrolls once its lines pass its bottom.
    /// Nothing when no stat is selected or the panels are missing.
    /// </summary>
    void AddStatDescription(List<UiControl> controls)
    {
        if (SelectedStat != _describedStat) ForgetDescriptionScroll();
        _describedStat = SelectedStat;

        if (controls.FirstOrDefault(c => c.Name == "Description1Panel") is not { } left
            || controls.FirstOrDefault(c => c.Name == "Description2Panel") is not { } right)
        {
            ForgetDescriptionScroll();
            return;
        }

        var lead = player.Selected().FirstOrDefault();
        if (SelectedModSkill() is { } index)
        {
            AddModSkillDescription(controls, left, right, lead, index);
            return;
        }
        if (!int.TryParse(SelectedStat, out int selected) || selected <= 0 || selected >= StatsInfo.Count)
        {
            ForgetDescriptionScroll();
            return;
        }

        var stat = (StatsEnumerated)selected;
        var readouts = lead?.Hud?.StatReadouts?.GetValueOrDefault(stat) ?? [];
        float value = lead?.AllSkills.ElementAtOrDefault(selected) ?? 0;
        float multiplier = lead?.SkillXpMultipliers.ElementAtOrDefault(selected) ?? 0;
        AddDescriptionPanels(controls, left, right, StatLabel(stat), StatHelp.For(stat), readouts, value, multiplier);
    }

    /// <summary>
    /// The index in <see cref="ModSkills.All"/> of the selected code mod's skill; null when a game stat (or none) is selected.
    /// </summary>
    internal int? SelectedModSkill() =>
        SelectedStat.StartsWith(ModSkillPrefix, StringComparison.Ordinal)
        && int.TryParse(SelectedStat.AsSpan(ModSkillPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int index)
        && index < ModSkills.All.Count
            ? index
            : null;

    /// <summary>
    /// Formats a signed race XP bonus percentage (e.g. <c>+20%</c>, <c>-20%</c>) when <paramref name="multiplier"/> differs from 1; null otherwise.
    /// </summary>
    internal static string? FormatRaceBonus(float multiplier) =>
        multiplier > 0 && Math.Abs(multiplier - 1) > 0.001f
            ? ((multiplier - 1) * 100).ToString("+0;-0;0", CultureInfo.InvariantCulture) + "%"
            : null;

    /// <summary>
    /// Builds the full description body (placeholders stripped, optional physical effect, optional race XP bonus paragraph) and records
    /// <see cref="_raceBonusLine"/> for screen state extensions.
    /// </summary>
    internal string FormatDescriptionBody(StatHelpCatalog.Help help, float multiplier)
    {
        _raceBonusLine = "";
        string description = System.Text.RegularExpressions.Regex.Replace(help.Description, @"\{[12]\}", "");
        if (help.PhysicalEffect.Length > 0) description += "\n\n" + help.PhysicalEffect;
        if (FormatRaceBonus(multiplier) is { } bonus)
        {
            _raceBonusLine = StatHelp.TextAt(451) + " " + bonus;
            description += "\n\n" + _raceBonusLine;
        }

        return description;
    }

    /// <summary>
    /// A code mod's skill's description panels: its name, the mod's Affects and Training lines, the lead's progress and the mod's description.
    /// </summary>
    void AddModSkillDescription(List<UiControl> controls, UiControl left, UiControl right, Simulation.CharacterSnapshot? lead, int index)
    {
        var skill = ModSkills.All[index];
        var help = new StatHelpCatalog.Help(skill.Description, skill.Affects, skill.Training, "");
        float value = lead?.ModSkills.ElementAtOrDefault(index) ?? 0;
        AddDescriptionPanels(controls, left, right, Loc.Tr(skill.Label), help, [], value, 0);
    }

    /// <summary>
    /// Both description panels for a stat titled <paramref name="title"/> at <paramref name="value"/>.
    /// </summary>
    void AddDescriptionPanels(List<UiControl> controls, UiControl left, UiControl right, string title, StatHelpCatalog.Help help,
        IReadOnlyList<Simulation.StatReadout> readouts, float value, float multiplier)
    {
        string statInk = MyGuiColours.TemplateInk(player.UiResources, "Kenshi_GenericTextBoxSkin");
        float scale = player.UiScale;

        // The left panel's lines stand at its DatapanelGUI's pitch: the constructor's 55 lines a screen (FUN_1408ba700 gives the right one 80).
        float row = DatapanelRows.For(left.Bounds.Height, DatapanelRows.DefaultPerScreen, 1080 * scale).Pitch;
        int lines = 3 + help.Affected.Count + help.Training.Count;
        var leftCanvas = DescriptionCanvas(controls, AffectsView, left, 4 * scale + lines * row);
        AddStatHelpRows(controls, leftCanvas, CanvasClip(left), title, readouts, help, statInk, scale, row);

        string description = FormatDescriptionBody(help, multiplier);
        float bodyHeight = BodyHeight(description, BarWidth(CanvasWidth(right), scale) - 20 * scale, scale);
        var rightCanvas = DescriptionCanvas(controls, BodyView, right, 36 * scale + bodyHeight);
        var bar = AddNextLevelBar(controls, rightCanvas, value, scale, row, CanvasClip(right));
        AddStatDescriptionBody(controls, bar, description, Math.Max(bodyHeight, right.Bounds.Height - 36 * scale), statInk, scale, row,
            CanvasClip(right));
    }

    /// <summary>
    /// Forgets both description panels' scroll views (no stat described, or another one: the panels show their tops).
    /// </summary>
    void ForgetDescriptionScroll()
    {
        player.ScrollBars.ForgetView(AffectsView);
        player.ScrollBars.ForgetView(BodyView);
    }

    /// <summary>
    /// Where a description panel's lines, <paramref name="content"/> pixels high together, are laid out: the panel less its bar's width whether
    /// the bar shows or not (the scroll flag's canvas, <c>FUN_1406fb740</c>), moved up by the panel's scroll; adds the bar once the lines pass the
    /// panel's bottom (<see cref="ScrollBars.DatapanelView"/>, the arrows 16 pixels a step).
    /// </summary>
    UiRect DescriptionCanvas(List<UiControl> controls, string view, UiControl panel, float content)
    {
        var area = panel.Bounds;
        float scroll = player.ScrollBars.DatapanelView(view, view, controls, ref area, content, 16 * player.UiScale, PanelClip(panel));
        return panel.Bounds with { Y = panel.Bounds.Y - scroll, Width = CanvasWidth(panel) };
    }

    /// <summary>
    /// A description panel's canvas width: the panel's less its bar's.
    /// </summary>
    float CanvasWidth(UiControl panel) => Math.Max(0, panel.Bounds.Width - player.ScrollBars.DatapanelBarWidth);

    /// <summary>
    /// A panel's rectangle within its own clip.
    /// </summary>
    static UiRect PanelClip(UiControl panel) => panel.Bounds.Intersect(panel.Clip ?? panel.Bounds);

    /// <summary>
    /// A description panel's lines' clip: the panel within its own clip, left of its bar.
    /// </summary>
    UiRect CanvasClip(UiControl panel) => PanelClip(panel).Intersect(panel.Bounds with { Width = CanvasWidth(panel) });

    /// <summary>
    /// The height of the description body wrapped to <paramref name="width"/>, as the painter draws it (its <c>FontPixels</c> no smaller than the
    /// standard text's); 0 without a painter.
    /// </summary>
    float BodyHeight(string description, float width, float scale)
    {
        if (!player.CanMeasureUiText) return 0;

        int pixels = Math.Max(DescriptionPixels(14, scale), (int)MathF.Round(player.StandardPixels));
        return player.MeasureUiPixelText(description, width, pixels, scale)!.Value.Height;
    }

    /// <summary>
    /// The left description panel, laid out on <paramref name="canvas"/>: the stat's title, what it affects (each with the lead's number
    /// right-aligned when it has one) and how it trains.
    /// </summary>
    void AddStatHelpRows(List<UiControl> controls, UiRect canvas, UiRect clip, string title, IReadOnlyList<Simulation.StatReadout> readouts,
        StatHelpCatalog.Help help, string statInk, float scale, float row)
    {
        float y = canvas.Y + 4 * scale;

        void Line(string name, string text, string colour, int pixels = 14)
        {
            DescriptionText(controls, scale, name, new(canvas.X + 19 * scale, y, canvas.Width - 27 * scale, pixels == 18 ? 24 * scale : row),
                text, colour, pixels, clip);
            y += row;
        }

        Line("stat-description-title", title, PlayerInterface.TitleColour, 18);
        // A stat the original lists nothing for (FUN_1408b1250 has no branch) has no headings either.
        if (help.Affected.Count == 0 && help.Training.Count == 0) return;

        Line("stat-affected-heading", StatHelp.TextAt(681), PlayerInterface.MainColour);

        // The rows' numbers (FUN_1408b1250, HudView.StatReadouts), matched to the catalog's rows by their label, right-aligned on the row.
        for (int i = 0; i < help.Affected.Count; i++)
        {
            var readout = readouts.FirstOrDefault(r => Loc.Tr(r.Label) == help.Affected[i]);
            string ink = readout.Main ? PlayerInterface.MainColour : statInk;
            var valueBox = new UiRect(canvas.X + 19 * scale, y, canvas.Width - 27 * scale, row);
            if (readout.Value is { Length: > 0 } number)
                DescriptionText(controls, scale, $"stat-affected-value-{i}", valueBox, number, ink, 14, clip, "Right Top");
            Line($"stat-affected-{i}", "-" + help.Affected[i].TrimEnd(':'), ink);
        }

        Line("stat-training-heading", StatHelp.TextAt(684), PlayerInterface.MainColour);
        for (int i = 0; i < help.Training.Count; i++)
            Line($"stat-training-{i}", "-" + help.Training[i], statInk);
    }

    /// <summary>
    /// The width of the right panel's next-level bar on a canvas <paramref name="canvasWidth"/> wide.
    /// </summary>
    static float BarWidth(float canvasWidth, float scale) => Math.Max(0, canvasWidth - 30 * scale);

    /// <summary>
    /// The right panel's next-level bar on <paramref name="canvas"/> (track, fill by the fraction of <paramref name="value"/> past its whole
    /// level, frame) with its label and percent; returns the bar's rectangle.
    /// </summary>
    UiRect AddNextLevelBar(List<UiControl> controls, UiRect canvas, float value, float scale, float row, UiRect clip)
    {
        float progress = float.IsFinite(value) ? value - MathF.Floor(value) : 0;
        var bar = new UiRect(canvas.X + 17 * scale, canvas.Y + 8 * scale, BarWidth(canvas.Width, scale), 12 * scale);
        controls.Add(new("stat-next-level-track", "Widget", bar, "", "", "Kenshi_ProgressBarEmptySkin", true,
            new Dictionary<string, string>(), Vector4.Zero, Pickable: false, Clip: clip));
        if (progress > 0)
        {
            controls.Add(new("stat-next-level-fill", "Widget", bar with { Width = bar.Width * progress }, "", "", "Kenshi_ProgressBarFilledSkin", true,
                new Dictionary<string, string>(), Vector4.Zero, Pickable: false, Clip: clip));
        }

        controls.Add(new("stat-next-level-frame", "Widget", bar, "", "", "Kenshi_ProgressBarSkin", true,
            new Dictionary<string, string>(), Vector4.Zero, Pickable: false, Clip: clip));
        var barText = new UiRect(bar.X + 10 * scale, bar.Y - 4 * scale, bar.Width - 20 * scale, row);
        DescriptionText(controls, scale, "stat-next-level-label", barText, StatHelp.TextAt(220), PlayerInterface.MainColour, 14, clip);
        string percent = ((int)(progress * 100)).ToString(CultureInfo.InvariantCulture) + "%";
        DescriptionText(controls, scale, "stat-next-level-percent", barText, percent, PlayerInterface.MainColour, 14, clip, "Right Top");
        return bar;
    }

    /// <summary>
    /// The right panel's description under the bar: <paramref name="description"/> (<see cref="FormatDescriptionBody"/>) in a box
    /// <paramref name="height"/> high.
    /// </summary>
    void AddStatDescriptionBody(List<UiControl> controls, UiRect bar, string description, float height, string statInk, float scale, float row,
        UiRect clip)
    {
        DescriptionText(controls, scale, "stat-description-heading", new(bar.X + 10 * scale, bar.Y + 12 * scale, bar.Width - 20 * scale, row),
            StatHelp.TextAt(440), PlayerInterface.MainColour, 14, clip);

        var body = new UiRect(bar.X + 10 * scale, bar.Y + 28 * scale, bar.Width - 20 * scale, Math.Max(0, height));
        DescriptionText(controls, scale, "stat-description-body", body, description, statInk, 14, clip, wrap: true);
    }

    /// <summary>
    /// One unpickable text box of the description panels; <paramref name="pixels"/> is the font size at 1080p (<see cref="DescriptionPixels"/>).
    /// </summary>
    static void DescriptionText(List<UiControl> controls, float scale, string name, UiRect bounds, string caption, string colour, int pixels,
        UiRect clip, string align = "Left Top", bool wrap = false)
    {
        controls.Add(new(name, "TextBox", bounds, caption, "", "", true,
            new Dictionary<string, string>
            {
                ["FontPixels"] = DescriptionPixels(pixels, scale).ToString(CultureInfo.InvariantCulture),
                ["TextColour"] = colour,
                ["TextAlign"] = align,
                ["WordWrap"] = wrap ? "true" : "false"
            },
            Vector4.Zero, Pickable: false, Clip: clip));
    }

    /// <summary>
    /// A description text's <c>FontPixels</c>: <paramref name="pixels"/> at 1080p scaled by <paramref name="scale"/>, 8 at least.
    /// </summary>
    static int DescriptionPixels(int pixels, float scale) => Math.Max(8, (int)MathF.Round(pixels * scale));

    /// <summary>
    /// A stat's label, translated.
    /// </summary>
    internal static string StatLabel(StatsEnumerated stat) => Loc.Tr(StatLabelEnglish(stat));

    /// <summary>
    /// A stat's English label (the catalog's words where they differ from the enum's).
    /// </summary>
    static string StatLabelEnglish(StatsEnumerated stat) => stat switch
    {
        StatsEnumerated.Thieving => "Thievery",
        StatsEnumerated.HeavyWeapons => "Heavy weapons",
        StatsEnumerated.MeleeAttack => "Melee attack",
        StatsEnumerated.MeleeDefence => "Melee defence",
        StatsEnumerated.SmithingWeapon => "Weapon smith",
        StatsEnumerated.SmithingArmour => "Armour smith",
        StatsEnumerated.SmithingBow => "Crossbow smith",
        StatsEnumerated.FriendlyFire => "Precision shooting",
        StatsEnumerated.MartialArts => "Martial arts",
        StatsEnumerated.Medic => "Field medic",
        StatsEnumerated.Engineering => "Engineer",
        _ => stat.ToString(),
    };
}