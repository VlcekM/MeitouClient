using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Simulation;
using Meitou.Simulation.Player;

namespace Meitou.Game.Ui;

/// <summary>
/// A row of the faction tab's relations list (<see cref="FactionWindow"/>; mods arrange them with <c>ModContext.ArrangeFactionList</c>).
/// </summary>
/// <param name="Faction">The faction (a position in the relation table); -1: a heading, its name alone with no number or bar.</param>
/// <param name="Name">The text shown (translated when the catalog has it).</param>
/// <param name="Relation">The player's relation towards the faction, -100 to 100 (the bars stop at 100).</param>
public readonly record struct FactionListRow(int Faction, string Name, float Relation);

/// <summary>
/// The Overview's faction tab (<c>FactionsScreen</c>, docs/game/ui-screens.md "Faction tab"): the player faction's name, a
/// <c>Kenshi_FactionRelationsLine</c> per faction with the relation's number and its bar, and the information panel's two headings.
/// </summary>
sealed class FactionWindow(PlayerInterface player)
{
    /// <summary>
    /// The Faction tab's index in the overview's tabs.
    /// </summary>
    internal const int FactionTab = 1;

    #region Info panel lines

    /// <summary>
    /// A contract or event row in the original's colours: names #492620, details and headings Main, queued campaigns Greyed.
    /// </summary>
    internal static PlayerInterface.HudLine InfoLine(FactionInfoLine l)
    {
        string value = double.IsNaN(l.Hours) ? l.Value : TotalTime(l.Hours);
        string? colour = l.Kind switch
        {
            FactionInfoKind.Name => MyGuiColours.Named("ContractName", "492620"),
            FactionInfoKind.Queued => PlayerInterface.GreyColour,
            FactionInfoKind.Heading or FactionInfoKind.Detail => PlayerInterface.MainColour,
            _ => null,
        };
        string? tint = l.Kind == FactionInfoKind.Name ? colour
            : l.Kind == FactionInfoKind.Queued ? PlayerInterface.GreyColour
            : PlayerInterface.MainColour;
        return new(Loc.Tr(l.Label), value, colour, tint);
    }

    /// <summary>
    /// A time left as <c>TimeOfDay::getTotalTimeString</c> (<c>FUN_1407a6940</c>) prints it: below 0 "Expired", above a day "{d} Days, {h}hrs", above
    /// an hour "{h}hrs", else "{m} mins" (each part floored, the day branch's hours as (uint)h % 24).
    /// </summary>
    internal static string TotalTime(double hours) =>
        hours < 0 ? Loc.Tr("Expired")
        : hours > 24 ? Loc.Tr("{1,num} Days, {2,num}hrs", (int)(hours / 24), (int)(hours % 24))
        : hours > 1 ? Loc.Tr("{1,num}hrs", (int)hours)
        : Loc.Tr("{1,num} mins", (int)(hours * 60));

    #endregion

    #region Relations list

    /// <summary>
    /// The factions the faction tab lists with the player's relation towards each (-100..100); null before a world with game data. The host sets it.
    /// </summary>
    public Func<IReadOnlyList<FactionListRow>>? FactionRelations { get; set; }

    /// <summary>
    /// The mods' arrangement of the list sorted by name: the rows to show, in order (null: as sorted). The host sets it.
    /// </summary>
    public Func<IReadOnlyList<FactionListRow>, IReadOnlyList<FactionListRow>>? ArrangeList { get; set; }

    /// <summary>
    /// The info panel's contract and Upcoming Events rows (docs/game/ui-screens.md "Faction tab").
    /// </summary>
    public Func<(IReadOnlyList<FactionInfoLine> Contracts, IReadOnlyList<FactionInfoLine> Events)>? FactionInfo { get; set; }

    #region Faction colour

    /// <summary>
    /// Current custom uniform dye COLOR_DATA id of the player's faction (null: faction default). Used by the Meitou UI Faction tab only.
    /// </summary>
    public Func<string?>? FactionColour { get; set; }

    /// <summary>
    /// Applies (or clears when null) the player faction's custom uniform dye colour. Used by the Meitou UI Faction tab only.
    /// </summary>
    internal void SubmitFactionColour(string? colourId) =>
        player.Say(new SetFactionColourCommand(colourId) { Tick = player.Session.CommandTick });

    /// <summary>
    /// Requests the live 3D NPC and inventory item dye previews for the current frame (<c>color1</c>, <c>color2</c>, <c>yaw</c>, <c>width</c>,
    /// <c>height</c>). Used by the Meitou UI Faction tab only.
    /// </summary>
    public Action<int, int, float, int, int>? RequestDyePreview { get; set; }

    /// <summary>
    /// Rolls a new random humanoid NPC and colourisable outfit for the Meitou UI Faction tab preview.
    /// </summary>
    public Action? RandomizeDyePreviewNpc { get; set; }

    /// <summary>
    /// Cycles to the next colourisable armour item in the Meitou UI Faction tab inventory preview.
    /// </summary>
    public Action? NextDyePreviewItem { get; set; }

    /// <summary>
    /// Returns the display name and inventory cell footprint (<c>Width</c> x <c>Height</c>) of the item shown in the inventory dye preview.
    /// </summary>
    public Func<(string Name, int Width, int Height)>? DyePreviewItem { get; set; }

    #endregion

    /// <summary>
    /// The relations line layout; null before the UI is read.
    /// </summary>
    internal MyGuiLayout? RelationsLineLayout;

    /// <summary>
    /// How far the relations list is scrolled, pixels.
    /// </summary>
    float _relationsScroll;

    /// <summary>
    /// Vertical offset of the faction information and coalition rosters in pixels.
    /// </summary>
    float _infoScroll;

    /// <summary>
    /// Wheel target for the faction information when its rows overflow.
    /// </summary>
    UiRect _infoView;

    /// <summary>
    /// The overview is open on its Faction tab.
    /// </summary>
    bool FactionShown => player.FaithfulScreens.IsOpen("overview") && player.FaithfulScreens.GetTab("overview", "TabsMain") == FactionTab;

    /// <summary>
    /// The relations list (<c>FUN_140499960</c> / <c>FUN_140499630</c>): the lines sorted by faction name, each the panel's width less the scroll bar
    /// and stacked with 3 px (at 1080 lines) between them; the number in BadBright below -30, Good above 60, else Main; a negative relation fills the
    /// left bar leftwards from the middle, a positive one the right bar rightwards, |relation| % of their width.
    /// </summary>
    internal void AddFactionContent(List<UiControl> controls)
    {
        if (!FactionShown) return;

        Diplomacy.OnOpenDeclareWar = null;
        var scale = player.UiScale;
        if (controls.FirstOrDefault(c => c.Name == "FactionInfoPanel") is { } info) AddFactionInfo(controls, info, scale);
        if (RelationsLineLayout is not { } layout || controls.FirstOrDefault(c => c.Name == "RelationsPanel") is not { } panel) return;

        AddRelationsLines(controls, panel, layout, scale);
    }

    /// <summary>
    /// The faction tab's info panel: the selected player faction's war and peace lines (Meitou), the contracts, then the upcoming events.
    /// </summary>
    void AddFactionInfo(List<UiControl> controls, UiControl info, float scale)
    {
        // The contracts clear the panel before their rows (FUN_1404927f0), so the Active Contracts heading written before them never shows.
        var (contracts, events) = FactionInfo?.Invoke() ?? ([], []);
        var lines = SelectedLines();
        lines.AddRange(Diplomacy.CoalitionAndWarLines(player.Session.CurrentSnapshot));
        lines.AddRange(contracts.Select(InfoLine));
        lines.Add(new(Loc.Tr("---Upcoming Events---"), "", PlayerInterface.GreyColour));
        lines.AddRange(events.Select(InfoLine));
        // A DatapanelGUI's rows start 0.03 of its height down (AddDatapanel).
        float row = 20 * scale;
        float top = 0.03f * info.Bounds.Height;
        float overflow = Math.Max(0, top + lines.Count * row - info.Bounds.Height);
        _infoView = overflow > 0 ? info.Bounds : default;
        _infoScroll = Math.Clamp(_infoScroll, 0, overflow);

        player.AddLines(controls, "FactionInfoPanel", lines, row, player.StandardPixels, top: top - _infoScroll, view: info.Bounds);
    }

    /// <summary>
    /// War and peace with the other player factions, on their rows of the list.
    /// </summary>
    internal DiplomacySection Diplomacy { get; } = new(player);

    /// <summary>
    /// The Clan tab's content: the viewer's faction and players, founding, inviting, accepting and leaving (a session of several players only).
    /// </summary>
    internal ClanSection Clans { get; } = new(player);

    /// <summary>
    /// The faithful overview's Clan tab, which shows <see cref="Clans"/>.
    /// </summary>
    internal ClanTab ClanTab { get; } = new(player);

    /// <summary>
    /// The faithful overview's multiplayer Market tab.
    /// </summary>
    internal MarketTab MarketTab { get; } = new(player);

    /// <summary>
    /// The faithful overview's Plots tab for remote property and rental management.
    /// </summary>
    internal PlotsTab PlotsTab { get; } = new(player);

    /// <summary>
    /// The relations list: a line per faction, by name (or as the mods arrange it), on the scroll view's client; a player faction with war and
    /// peace (<see cref="DiplomacySection.Shown"/>) is a button that selects it.
    /// </summary>
    void AddRelationsLines(List<UiControl> controls, UiControl panel, MyGuiLayout layout, float scale)
    {
        var factions = ListRows();
        // The lines go on the scroll view's client (Kenshi_ScrollView: 10 px inside the frame at the template's scale), not on its frame.
        var client = controls.FirstOrDefault(c => c.Properties.GetValueOrDefault("TemplateOwner") == panel.Name
            && c.Properties.GetValueOrDefault("TemplatePart") == "Client");
        var area = client?.Bounds ?? panel.Bounds;
        var clip = panel.Clip is { } outer ? area.Intersect(outer) : area;
        var root = layout.Roots.FirstOrDefault();
        float lineHeight = root is null ? 24 * scale : root.Position.RelativeTo(new(0, 0, player.Width, player.Height), root.RealPosition).Height;
        float lineWidth = area.Width - SquadPanel.SquadScrollBar * scale;
        float step = lineHeight + 3 * scale;
        _relationsScroll = Math.Clamp(_relationsScroll, 0, Math.Max(0, factions.Count * step - area.Height));
        for (int i = 0; i < factions.Count; i++)
        {
            var line = new UiRect(area.X, area.Y + i * step - _relationsScroll, lineWidth, lineHeight);
            if (line.Intersect(clip).Height <= 0) continue;

            AddRelationsLine(controls, layout, root, factions[i], i, line, clip, scale);
        }
    }

    /// <summary>
    /// The list's rows: the met factions with, in a session of several players, every other player faction (<see cref="WithPlayerFactions"/>), by
    /// name or as the mods arrange them.
    /// </summary>
    IReadOnlyList<FactionListRow> ListRows()
    {
        var snapshot = player.Session.CurrentSnapshot;
        var rows = FactionRelations?.Invoke() ?? [];
        if (Multiplayer(snapshot)) rows = WithPlayerFactions(rows, snapshot, includeOwn: false);

        IReadOnlyList<FactionListRow> sorted = [.. rows.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)];
        return ArrangeList?.Invoke(sorted) ?? sorted;
    }

    /// <summary>
    /// Line <paramref name="i"/> of the list, <paramref name="row"/>, at <paramref name="line"/>: the relations line's widgets and, for a player
    /// faction with war and peace, the button over it that selects it.
    /// </summary>
    void AddRelationsLine(List<UiControl> controls, MyGuiLayout layout, MyGuiWidget? root, FactionListRow row, int i, UiRect line, UiRect clip,
        float scale)
    {
        var b = new UiBindings { TemplateScale = scale };
        if (root is not null) b.Positions[root.Name] = new(0, 0, line.Width, line.Height);
        BindRow(b, layout, row with { Name = LineName(row) }, line.Width, line.Height);
        int shownWidth = (int)MathF.Round(line.Width);
        int shownHeight = (int)MathF.Round(line.Height);
        foreach (var c in MyGuiPresentation.Arrange(layout, shownWidth, shownHeight, b, player.UiResources.Layers))
        {
            var own = c.Clip is { } inner ? (inner with { X = inner.X + line.X, Y = inner.Y + line.Y }).Intersect(clip) : clip;
            controls.Add(c with
            {
                Name = c.Name.Length > 0 ? $"faction-{i}-{c.Name}" : c.Name,
                Bounds = c.Bounds with { X = c.Bounds.X + line.X, Y = c.Bounds.Y + line.Y },
                Clip = own,
                Properties = new Dictionary<string, string>(c.Properties, StringComparer.Ordinal) { ["FactionLine"] = "1" }
            });
        }

        if (row.Faction < 0 || !DiplomacySection.Shown(player.Session.CurrentSnapshot, row.Faction)) return;

        // A button without a face over the line, its tooltip the click's; it keeps the wheel scrolling the list.
        var properties = UiTooltips.TextProperties(Loc.Tr("Click for war and peace with this faction."), "fixed");
        properties["FactionLine"] = "1";
        controls.Add(new($"faction-{i}-select", "Button", line, "", SelectAction + row.Faction.ToString(CultureInfo.InvariantCulture), "", true,
            properties, Vector4.Zero, Pickable: true, Clip: clip));
    }

    /// <summary>
    /// The name a line shows: a selected player faction's marked, and a player faction's tag (<see cref="DiplomacySection.Tag"/>) after it.
    /// </summary>
    string LineName(FactionListRow row)
    {
        if (row.Faction < 0) return row.Name;

        string name = row.Faction == _selected ? "> " + row.Name : row.Name;
        return DiplomacySection.Tag(player.Session.CurrentSnapshot, row.Faction) is { } tag ? name + " | " + tag.Text : name;
    }

    /// <summary>
    /// A line's name, number and bars; a heading (<see cref="FactionListRow.Faction"/> -1) has its name alone, and a relation that is not a number
    /// shows as 0.
    /// </summary>
    static void BindRow(UiBindings b, MyGuiLayout layout, FactionListRow row, float lineWidth, float lineHeight)
    {
        bool heading = row.Faction < 0;
        float relation = heading || !float.IsFinite(row.Relation) ? 0 : row.Relation;
        string valueColour = relation < -30 ? PlayerInterface.BadBrightColour
            : relation > 60 ? PlayerInterface.GoodColour
            : PlayerInterface.MainColour;

        b.Text["FactionName"] = row.Name ?? "";
        b.Text["FactionValue"] = heading ? "" : ((int)relation).ToString(CultureInfo.InvariantCulture);
        b.Properties["FactionValue"] = new Dictionary<string, string> { ["TextColour"] = valueColour };
        SetBarPositions(b, layout, relation, lineWidth, lineHeight);
    }

    /// <summary>
    /// Sizes a relations line's bars: the left one for a negative relation, the right one for a positive.
    /// </summary>
    static void SetBarPositions(UiBindings b, MyGuiLayout layout, float relation, float lineWidth, float lineHeight)
    {
        foreach (var (bar, negative) in new[] { ("LeftBar", true), ("RightBar", false) })
        {
            if (layout.Find(bar) is not { } widget) continue;

            var full = widget.Position.RelativeTo(new(0, 0, lineWidth, lineHeight), widget.RealPosition);
            float share = negative ? Math.Max(0, -relation) / 100 : Math.Max(0, relation) / 100;
            float width = full.Width * Math.Min(share, 1);
            b.Positions[bar] = negative ? full with { X = full.X + full.Width - width, Width = width } : full with { Width = width };
        }
    }

    /// <summary>
    /// Scrolls the faction information or relations list under the pointer.
    /// </summary>
    internal bool FactionWheel(Vector2 p, float steps)
    {
        if (!FactionShown) return false;
        if (player.FaithfulScreens.HitTest(p) is not { Screen: "overview" } hit) return false;
        if (_infoView.Contains(p.X, p.Y))
        {
            _infoScroll -= steps * 44 * player.UiScale;
            return true;
        }

        if (hit.Control.Name != "RelationsPanel" && !hit.Control.Properties.ContainsKey("FactionLine")) return false;

        _relationsScroll -= steps * 44 * player.UiScale;   // clamped when the list is laid out
        return true;
    }

    #endregion

    #region War and peace

    /// <summary>
    /// The prefix of a player faction line's select action; the faction follows.
    /// </summary>
    const string SelectAction = "faction-select:";

    /// <summary>
    /// The player faction selected in the faithful list, whose war and peace lines the info panel shows; -1 for none.
    /// </summary>
    int _selected = -1;

    /// <summary>
    /// Faction to reveal once the native relations list has applied its sorting and mod hooks.
    /// </summary>
    internal int InspectorTarget { get; set; } = -1;

    /// <summary>
    /// Whether the session has several players or player factions: the faction tab then lists every player faction.
    /// </summary>
    internal static bool Multiplayer(WorldSnapshot snapshot) => snapshot.Players.Count >= 2 || snapshot.HumanFactions.Count >= 2;

    /// <summary>
    /// <paramref name="rows"/> with a row added for each player faction they lack (the viewer's own with <paramref name="includeOwn"/>, at 100), so
    /// a player faction not met yet is listed too.
    /// </summary>
    internal List<FactionListRow> WithPlayerFactions(IReadOnlyList<FactionListRow> rows, WorldSnapshot snapshot, bool includeOwn)
    {
        var all = new List<FactionListRow>(rows);
        var present = new HashSet<int>(rows.Select(r => r.Faction));
        int own = snapshot.Viewer.Faction;
        foreach (var human in snapshot.HumanFactions)
        {
            if (present.Contains(human.Index) || !includeOwn && human.Index == own) continue;

            string name = player.ShownFactionName(human.Index) ?? human.Name ?? human.Id;
            float relation = human.Index == own ? 100f : player.StandingTo(human.Index).Value;
            all.Add(new(human.Index, name, relation));
        }

        return all;
    }

    /// <summary>
    /// The info panel's lines of the selected player faction: its name as a heading, then its war and peace lines; none without one.
    /// </summary>
    List<PlayerInterface.HudLine> SelectedLines()
    {
        var snapshot = player.Session.CurrentSnapshot;
        if (!DiplomacySection.Shown(snapshot, _selected))
        {
            _selected = -1;
            return [];
        }

        string heading = "---" + (player.ShownFactionName(_selected) ?? "") + "---";
        var lines = new List<PlayerInterface.HudLine> { new(heading, "", PlayerInterface.GreyColour) };
        lines.AddRange(Diplomacy.Lines(snapshot, _selected));
        return lines;
    }

    /// <summary>
    /// A click on a player faction's line selects it (again: clears the selection); true when <paramref name="e"/> was one.
    /// </summary>
    bool Select(MyGuiEvent e)
    {
        if (!e.Action.StartsWith(SelectAction, StringComparison.Ordinal)) return false;
        if (!int.TryParse(e.Action[SelectAction.Length..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int faction)) return true;

        player.InterfaceSounds.Sound("General_Click");
        _selected = _selected == faction ? -1 : faction;
        return true;
    }

    #endregion

    #region Faction name

    /// <summary>
    /// The faction name edit box.
    /// </summary>
    internal const string FactionNameBox = "FactionNameText";

    /// <summary>
    /// The 3-letter faction tag edit box added beside <see cref="FactionNameBox"/> in the faithful overview layout.
    /// </summary>
    internal const string FactionTagBox = "FactionTagText";

    /// <summary>
    /// What was typed in the name box and is not yet accepted (null: nothing).
    /// </summary>
    string? _factionDraft;

    /// <summary>
    /// What was typed in the tag box and is not yet accepted (null: nothing).
    /// </summary>
    string? _factionTagDraft;

    /// <summary>
    /// Whether another faction already has a name (the host's data); null: the simulation alone decides.
    /// </summary>
    public Func<string, bool>? FactionNameTaken { get; set; }

    /// <summary>
    /// The player faction's name in the tab's name box (the original's text is the player interface's faction name) and its 3-letter tag in the
    /// box beside it. Both boxes take typing; accepting or losing key focus submits (<see cref="UpdateFactionName"/>, <c>FUN_1404923d0</c>), and
    /// an unfocused box shows the faction's current value.
    /// </summary>
    internal void BindFactionTab(UiBindings b)
    {
        EnsureFactionTagWidget();
        string name = player.FactionName?.Invoke(player.Viewer.Faction) ?? "Nameless";
        if (player.FaithfulScreens.Focus is not { Screen: "overview", Widget: FactionNameBox })
            player.FaithfulScreens.SetText("overview", FactionNameBox, name);
        b.Text[FactionNameBox] = name;

        string tag = player.ShownFactionTag(player.Viewer.Faction);
        if (player.FaithfulScreens.Focus is not { Screen: "overview", Widget: FactionTagBox })
            player.FaithfulScreens.SetText("overview", FactionTagBox, tag);
        b.Text[FactionTagBox] = tag;
    }

    /// <summary>
    /// Adds <see cref="FactionTagBox"/> beside <see cref="FactionNameBox"/> in the faithful overview layout when not yet present.
    /// </summary>
    void EnsureFactionTagWidget()
    {
        var layout = player.FaithfulScreens.Layout("overview");
        if (layout.Find(FactionTagBox) is not null || layout.Find(FactionNameBox) is null) return;

        static MyGuiWidget Insert(MyGuiWidget w)
        {
            if (w.Children.Count == 0) return w;

            List<MyGuiWidget>? updated = null;
            for (int i = 0; i < w.Children.Count; i++)
            {
                var child = w.Children[i];
                if (child.Name == FactionNameBox)
                {
                    updated ??= [.. w.Children.Take(i)];
                    var p = child.Position;
                    float gap = p.Width * 0.02f;
                    float tagW = p.Width * 0.22f;
                    float nameW = p.Width - tagW - gap;
                    var tagProps = new Dictionary<string, string>(child.Properties, StringComparer.Ordinal)
                    {
                        ["Caption"] = "",
                    };
                    updated.Add(child with { Position = p with { Width = nameW } });
                    updated.Add(child with
                    {
                        Name = FactionTagBox,
                        Position = new UiRect(p.X + nameW + gap, p.Y, tagW, p.Height),
                        Properties = tagProps,
                        Children = [],
                    });
                    continue;
                }

                var next = Insert(child);
                if (!ReferenceEquals(next, child) && updated is null) updated = [.. w.Children.Take(i)];
                updated?.Add(next);
            }

            return updated is null ? w : w with { Children = updated };
        }

        player.FaithfulScreens.Replace("overview", layout with { Roots = [.. layout.Roots.Select(Insert)] });
    }

    /// <summary>
    /// A text change in the name or tag box is kept as its draft; losing focus (or closing the tab) sends the command for the last draft.
    /// </summary>
    internal void FactionAction(MyGuiEvent e)
    {
        if (e.Widget == FactionNameBox && e.Action == "text") _factionDraft = e.Text;
        else if (e.Widget == FactionTagBox && e.Action == "text") _factionTagDraft = e.Text;
        else if (!Select(e) && !Diplomacy.Press(e.Action) && !MarketTab.Action(e) && !PlotsTab.Action(e)) Clans.Action(e);
    }

    /// <summary>
    /// Submits a faction rename draft immediately, showing the duplicate-name dialog when another faction already uses <paramref name="draft"/>.
    /// </summary>
    internal void SubmitFactionName(string draft)
    {
        if (FactionNameTaken?.Invoke(draft) == true)
        {
            player.MessageBox("Faction Name", "This faction name already exists");
            return;
        }

        player.Say(new RenameFactionCommand(draft) { Tick = player.Session.CommandTick });
    }

    /// <summary>
    /// Submits a 3-letter faction tag draft (blank clears the custom tag back to the first three letters of the faction's name).
    /// </summary>
    internal void SubmitFactionTag(string? draft) =>
        player.Say(new SetFactionTagCommand(PlayerSystem.NormalizeFactionTag(draft)) { Tick = player.Session.CommandTick });

    /// <summary>
    /// Once a frame: a name or tag draft whose box no longer has key focus is submitted; a taken name opens the original's Ok box "Faction Name" /
    /// "This faction name already exists" instead (<c>FUN_1404923d0</c>, button mask 1), and the box shows the old name again.
    /// </summary>
    internal void UpdateFactionName()
    {
        if (_factionDraft is { } draft && player.FaithfulScreens.Focus is not { Screen: "overview", Widget: FactionNameBox })
        {
            _factionDraft = null;
            SubmitFactionName(draft);
        }

        if (_factionTagDraft is { } tagDraft && player.FaithfulScreens.Focus is not { Screen: "overview", Widget: FactionTagBox })
        {
            _factionTagDraft = null;
            SubmitFactionTag(tagDraft);
        }
    }

    #endregion
}