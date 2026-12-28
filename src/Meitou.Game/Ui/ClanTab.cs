using System.Globalization;
using Meitou.Data.Ui;
using Meitou.Simulation;

namespace Meitou.Game.Ui;

/// <summary>
/// The overview's Clan tab in the faithful UI (docs/simulation.md "Players", <b>Engine</b>, Meitou only): a tab after AI that the overview layout
/// gains in code, shown while the session has more than one player (<see cref="ClanSection.Shown"/>). Its left panel holds the clan's lines
/// (<see cref="ClanSection.Lines"/>), its right panel the Leave faction character picker while leaving (<see cref="ClanSection.LeaveLines"/>), each
/// edit box put over its line. The Meitou UI draws the same lines itself (<c>OverviewClanTab</c>); war and peace are on the Faction tab.
/// </summary>
sealed class ClanTab(PlayerInterface player)
{
    #region Tab

    /// <summary>
    /// The Clan tab's index in the overview's tabs: after the original's seven, so theirs keep their numbers while it is hidden.
    /// </summary>
    internal const int Index = 7;

    /// <summary>
    /// The tab's widget name in the overview layout.
    /// </summary>
    const string TabName = "ClanTab";

    /// <summary>
    /// The panels the clan's and the Leave faction picker's lines go on.
    /// </summary>
    const string ClanPanel = "ClanPanel", LeavePanel = "ClanLeavePanel";

    /// <summary>
    /// Whether the overview shows the Clan tab: the session has more than one player.
    /// </summary>
    internal static bool Available(WorldSnapshot snapshot) => ClanSection.Shown(snapshot);

    /// <summary>
    /// Selects the Faction tab when the Clan tab is selected but not shown (the session dropped to one player); both UI styles ask it every frame.
    /// </summary>
    internal static void KeepSelection(PlayerInterface player)
    {
        if (player.FaithfulScreens.GetTab("overview", "TabsMain") != Index || Available(player.Session.CurrentSnapshot)) return;

        player.FaithfulScreens.SetTab("overview", "TabsMain", FactionWindow.FactionTab);
    }

    /// <summary>
    /// The overview's bindings for the tab: the layout gains it when it lacks it, and it is hidden while it is not available.
    /// </summary>
    internal void Bind(UiBindings b)
    {
        AddTab();
        KeepSelection(player);
        if (!Available(player.Session.CurrentSnapshot)) b.Hidden.Add(TabName);
    }

    /// <summary>
    /// Appends the tab to the overview layout's <c>TabsMain</c> when the layout (read again, or replaced) lacks it; its edit boxes are put again.
    /// </summary>
    void AddTab()
    {
        var layout = player.FaithfulScreens.Layout("overview");
        if (layout.Find(TabName) is not null || layout.Find("TabsMain") is null) return;

        // The screen's layout is expanded already (its expansion stops at resolved templates), so the tab's templates are expanded on their own.
        var tab = MyGuiTemplates.Expand(new MyGuiLayout(layout.Version, [TabItem()]), player.UiResources).Roots[0];

        MyGuiWidget Put(MyGuiWidget w) => w.Name == "TabsMain"
            ? w with { Children = [.. w.Children, tab] }
            : w with { Children = [.. w.Children.Select(Put)] };

        player.FaithfulScreens.Replace("overview", layout with { Roots = [.. layout.Roots.Select(Put)] });
        _boxPlace = null;
    }

    /// <summary>
    /// The tab's widget: its siblings' place, caption CLAN, and two framed panels side by side as the Faction tab's information frame.
    /// </summary>
    static MyGuiWidget TabItem()
    {
        // The caption stays English in the layout, as the original tabs' do; the tab button and the window's caption translate it where shown.
        var properties = new Dictionary<string, string> { ["Caption"] = "MEMBERS" };
        var place = new UiRect(0, 0.0501433f, 1, 0.948424f);

        return Widget("TabItem", TabName, "", "Stretch", place, properties, [Frame(ClanPanel, 0), Frame(LeavePanel, 0.51f)]);
    }

    /// <summary>
    /// A <c>Kenshi_GenericTextBoxSkin</c> frame half the tab wide from <paramref name="x"/>, its panel <paramref name="panel"/> inside.
    /// </summary>
    static MyGuiWidget Frame(string panel, float x)
    {
        var inner = Widget("Widget", panel, "PanelEmpty", "Stretch", new(0.02f, 0.0146789f, 0.95f, 0.965138f), new(), []);
        return Widget("Widget", "", "Kenshi_GenericTextBoxSkin", "Stretch", new(x, 0.0120846f, 0.49f, 0.983384f), new(), [inner]);
    }

    /// <summary>
    /// A widget placed by fractions of its parent.
    /// </summary>
    static MyGuiWidget Widget(string type, string name, string skin, string align, UiRect position, Dictionary<string, string> properties,
        IReadOnlyList<MyGuiWidget> children) =>
        new(type, name, skin, "", align, position, true, properties, new Dictionary<string, string>(), children);

    #endregion

    #region Content

    /// <summary>
    /// The tab's content while it is selected: the clan's lines on the left panel, the Leave faction picker's on the right, and the edit boxes over
    /// their lines.
    /// </summary>
    internal void AddContent(List<UiControl> controls)
    {
        var snapshot = player.Session.CurrentSnapshot;
        if (player.FaithfulScreens.GetTab("overview", "TabsMain") != Index || !Available(snapshot)) return;

        var clans = player.FactionWindow.Clans;
        float row = 26 * player.UiScale;
        var clanPanel = AddLines(controls, ClanPanel, clans.Lines(snapshot, out var boxes), row);
        var leavePanel = AddLines(controls, LeavePanel, clans.LeaveLines(snapshot, out int search), row);

        var placed = new List<BoxPlace>();
        if (clanPanel is { } left)
        {
            if (boxes.Name >= 0) placed.Add(new(ClanPanel, left, ClanSection.NameBox, Top(left, row, boxes.Name), NameBoxWidth));
            if (boxes.Search >= 0) placed.Add(new(ClanPanel, left, ClanSection.SearchBox, Top(left, row, boxes.Search), SearchBoxWidth));
        }

        if (leavePanel is { } right && search >= 0)
            placed.Add(new(LeavePanel, right, ClanSection.LeaveSearchBox, Top(right, row, search), SearchBoxWidth));
        PutBoxes(placed, row);
    }

    /// <summary>
    /// Adds <paramref name="lines"/> on panel <paramref name="panel"/> from its rows' top; the panel's bounds, null when it is not laid out.
    /// </summary>
    UiRect? AddLines(List<UiControl> controls, string panel, List<PlayerInterface.HudLine> lines, float row)
    {
        if (controls.FirstOrDefault(c => c.Name == panel) is not { } host || host.Bounds.Width <= 0 || host.Bounds.Height <= 0) return null;

        player.AddLines(controls, panel, lines, row, player.StandardPixels, top: RowsTop(host.Bounds));
        return host.Bounds;
    }

    /// <summary>
    /// Where a panel's rows start, pixels below its top: a DatapanelGUI's rows start 0.03 of its height down (<c>AddDatapanel</c>).
    /// </summary>
    static float RowsTop(UiRect panel) => 0.03f * panel.Height;

    /// <summary>
    /// The top of line <paramref name="line"/> on <paramref name="panel"/>, pixels below the panel's top.
    /// </summary>
    static float Top(UiRect panel, float row, int line) => RowsTop(panel) + line * row;

    #endregion

    #region Edit boxes

    /// <summary>
    /// The width of the name box, a share of the panel: the row less the button and a gap.
    /// </summary>
    const float NameBoxWidth = 0.93f * (1 - ClanSection.ButtonShare) - 0.02f;

    /// <summary>
    /// The width of a search box, a share of the panel: the whole row.
    /// </summary>
    const float SearchBoxWidth = 0.93f;

    /// <summary>
    /// The edit boxes' widget names.
    /// </summary>
    static readonly string[] BoxNames = [ClanSection.NameBox, ClanSection.SearchBox, ClanSection.LeaveSearchBox];

    /// <summary>
    /// Where the edit boxes were put into the overview layout (fractions of their panels); put there again when the panels move them.
    /// </summary>
    string? _boxPlace;

    /// <summary>
    /// An edit box to put on panel <paramref name="Panel"/> (laid out at <paramref name="Bounds"/>), <paramref name="Top"/> pixels below its top and
    /// <paramref name="Width"/> of its width wide.
    /// </summary>
    readonly record struct BoxPlace(string Panel, UiRect Bounds, string Name, float Top, float Width);

    /// <summary>
    /// Puts the edit boxes <paramref name="placed"/>, each <paramref name="row"/> high, into the overview layout, taking out those not placed; the
    /// layout changes only when their places do. The boxes' texts are the screen's, so a move keeps them.
    /// </summary>
    void PutBoxes(List<BoxPlace> placed, float row)
    {
        string place = string.Join(";", placed.Select(b => PlaceText(b, row)));
        if (place == _boxPlace) return;

        _boxPlace = place;
        var layout = player.FaithfulScreens.Layout("overview");
        var widgets = placed.Count == 0 ? [] : MyGuiTemplates.Expand(new MyGuiLayout(layout.Version, [.. placed.Select(b => Box(b, row))]),
            player.UiResources).Roots;

        MyGuiWidget Put(MyGuiWidget w) => w.Name is ClanPanel or LeavePanel
            ? w with { Children = [.. w.Children.Where(c => !BoxNames.Contains(c.Name)), .. PanelBoxes(w.Name, placed, widgets)] }
            : w with { Children = [.. w.Children.Select(Put)] };

        player.FaithfulScreens.Replace("overview", layout with { Roots = [.. layout.Roots.Select(Put)] });
    }

    /// <summary>
    /// The box widgets of <paramref name="widgets"/> (made from <paramref name="placed"/>, in order) that go on panel <paramref name="panel"/>.
    /// </summary>
    static IEnumerable<MyGuiWidget> PanelBoxes(string panel, List<BoxPlace> placed, IReadOnlyList<MyGuiWidget> widgets) =>
        widgets.Where((_, i) => placed[i].Panel == panel);

    /// <summary>
    /// One box's place as the text that says whether it moved: its name, its top and height as fractions of its panel's height.
    /// </summary>
    static string PlaceText(BoxPlace box, float row) =>
        string.Create(CultureInfo.InvariantCulture, $"{box.Name} {box.Top / box.Bounds.Height:0.0000} {row / box.Bounds.Height:0.0000}");

    /// <summary>
    /// The edit box widget of <paramref name="box"/> over its line: from 3 % of the panel's width, its width a share of the panel's.
    /// </summary>
    static MyGuiWidget Box(BoxPlace box, float row)
    {
        var position = new UiRect(0.03f, box.Top / box.Bounds.Height, box.Width, row / box.Bounds.Height);
        string align = box.Name == ClanSection.NameBox ? "Center" : "Left VCenter";

        return new MyGuiWidget("EditBox", box.Name, "Kenshi_EditBox", "", "Left Top", position, true,
            new Dictionary<string, string> { ["TextAlign"] = align }, new Dictionary<string, string>(), []);
    }

    #endregion
}
