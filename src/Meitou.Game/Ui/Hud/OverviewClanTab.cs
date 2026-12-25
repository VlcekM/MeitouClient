using Meitou.Data.Ui;
using Meitou.Game.Ui.Kit;
using Meitou.Localisation;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// The Meitou UI's Clan sub-pane inside the Faction tab (<see cref="ClanTab"/> in the faithful window): the clan's lines of
/// <see cref="ClanSection"/> and, while leaving, the Leave faction picker's (<see cref="ClanLeavePanel"/>), each drawn with the kit under its
/// heading in a scrolling well, the buttons as forged buttons pressed through <see cref="ClanSection.Press"/>, the name box as an editable field
/// and the search boxes as live search boxes. Shown while the session has more than one player.
/// </summary>
sealed class OverviewClanTab
{
    /// <summary>
    /// Base widget id for clan controls; distinct from <see cref="OverviewFactionTab"/>'s relations and sub-tab ids.
    /// </summary>
    const uint BaseId = 0x73C0u;

    /// <summary>
    /// The clan name typed into the name box, sent with Found clan.
    /// </summary>
    string _draft = "";

    /// <summary>
    /// A column's search box: the text it shows, where a typed text goes, its empty-box hint and its widget ids.
    /// </summary>
    readonly record struct SearchField(string Text, Action<string> Set, string Hint, ulong BoxId, ulong TextId);

    /// <summary>
    /// A column of lines: the lines, the line the name box stands on and the line the search box does (-1: none), its search box and its ids'
    /// base.
    /// </summary>
    readonly record struct Column(List<PlayerInterface.HudLine> Lines, int NameLine, int SearchLine, SearchField Search, uint Ids);

    /// <summary>
    /// Draws the tab inside <paramref name="r"/>.
    /// </summary>
    public void Draw(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        var snapshot = player.Session.CurrentSnapshot;
        if (!ClanTab.Available(snapshot)) return;

        var clans = player.FactionWindow.Clans;
        var clanLines = clans.Lines(snapshot, out var boxes);
        var clanSearch = new SearchField(clans.Search, t => clans.Search = t, Loc.Tr("Search player or faction..."), KitMotion.Id(BaseId + 0x00u),
            KitMotion.Id(BaseId + 0x01u));
        var clanColumn = new Column(clanLines, boxes.Name, boxes.Search, clanSearch, BaseId + 0x10u);

        var leaveLines = clans.LeaveLines(snapshot, out int leaveSearchLine);
        var leaveSearch = new SearchField(clans.LeaveSearch, t => clans.LeaveSearch = t, Loc.Tr("Search squad or character..."),
            KitMotion.Id(BaseId + 0x02u), KitMotion.Id(BaseId + 0x03u));
        var leaveColumn = new Column(leaveLines, -1, leaveSearchLine, leaveSearch, BaseId + 0x20u);

        if (leaveLines.Count == 0)
        {
            DrawColumn(canvas, clans, clanColumn, r, s);
            return;
        }

        if (r.Width < 750f * s)
        {
            float gap = 10f * s;
            float rowH = 28f * s;
            float wantedTopH = 18f * s + 5f * s + 16f * s + Math.Max(1, clanLines.Count - 1) * rowH;
            float topH = MathF.Round(Math.Clamp(wantedTopH, 160f * s, (r.Height - gap) * 0.46f));
            DrawColumn(canvas, clans, clanColumn, new UiRect(r.X, r.Y, r.Width, topH), s);
            DrawColumn(canvas, clans, leaveColumn, new UiRect(r.X, r.Y + topH + gap, r.Width, MathF.Max(60f, r.Height - topH - gap)), s);
            return;
        }

        float colGap = 14f * s;
        float leftW = MathF.Round((r.Width - colGap) * 0.5f);
        DrawColumn(canvas, clans, clanColumn, new UiRect(r.X, r.Y, leftW, r.Height), s);
        DrawColumn(canvas, clans, leaveColumn, new UiRect(r.X + leftW + colGap, r.Y, r.Width - leftW - colGap, r.Height), s);
    }

    /// <summary>
    /// Draws <paramref name="column"/> in <paramref name="r"/>: its first line as the heading over a well holding the rest.
    /// </summary>
    void DrawColumn(KitCanvas canvas, ClanSection clans, Column column, UiRect r, float s)
    {
        float headH = 18f * s;
        MeitouPanelHelpers.DrawSectionHeader(canvas, Heading(column.Lines[0]), new UiRect(r.X, r.Y, r.Width, headH), s);

        var wellR = new UiRect(r.X, r.Y + headH + 5f * s, r.Width, r.Height - headH - 5f * s);
        DrawRows(canvas, clans, column, wellR, 28f * s, s);
    }

    /// <summary>
    /// The text of heading line <paramref name="line"/> (<c>---Clan---</c>) without its dashes.
    /// </summary>
    static string Heading(PlayerInterface.HudLine line) => line.Label.Trim('-', ' ');

    /// <summary>
    /// Whether <paramref name="line"/> is a heading: dashes around its text and no value.
    /// </summary>
    static bool IsHeading(PlayerInterface.HudLine line) => line.Label.StartsWith("---", StringComparison.Ordinal) && line.Value.Length == 0;

    /// <summary>
    /// Draws the lines of <paramref name="column"/> after its heading in a warm well <paramref name="wellR"/>, scrolled when they do not fit.
    /// </summary>
    void DrawRows(KitCanvas canvas, ClanSection clans, Column column, UiRect wellR, float rowH, float s)
    {
        MeitouPanelHelpers.DrawWarmWell(canvas, wellR, 4f);

        float pad = 8f * s;
        var lines = column.Lines;
        var innerR = new UiRect(wellR.X + pad, wellR.Y + pad, wellR.Width - pad * 2f - 10f * s, wellR.Height - pad * 2f);
        float contentH = (lines.Count - 1) * rowH;
        ulong scrollId = KitMotion.Id(column.Ids + 0x08u);
        float scroll = canvas.Input.Scroll(scrollId, wellR, contentH, viewHeight: innerR.Height, barPadY: 5f * s, barHitW: 14f * s);

        canvas.Renderer.PushClip(innerR);
        for (int i = 1; i < lines.Count; i++)
        {
            var rowR = new UiRect(innerR.X, innerR.Y - scroll + (i - 1) * rowH, innerR.Width, rowH);
            if (rowR.Y + rowR.Height < innerR.Y || rowR.Y > innerR.Y + innerR.Height) continue;

            if (i == column.SearchLine) DrawSearchBox(canvas, column.Search, rowR, s);
            else DrawRow(canvas, clans, lines[i], KitMotion.Id(column.Ids, i), i == column.NameLine, rowR, s);
        }

        canvas.Renderer.PopClip();
        canvas.Scrollbar(scrollId, wellR, contentH, innerR.Height, insetRight: 4f, padY: 5f);
    }

    /// <summary>
    /// Draws a line of the clan's (the name box on <paramref name="nameBox"/>'s) and hands a press of its button to <see cref="ClanSection.Press"/>.
    /// </summary>
    void DrawRow(KitCanvas canvas, ClanSection clans, PlayerInterface.HudLine line, ulong buttonId, bool nameBox, UiRect rowR, float s)
    {
        Action<UiRect>? label = nameBox ? r => DrawNameBox(canvas, r, s) : null;
        if (DrawLine(canvas, line, buttonId, rowR, s, label) && clans.Press(line.Action!, _draft)) _draft = "";
    }

    /// <summary>
    /// Draws a line: a heading, a text line, or a button line (its id <paramref name="buttonId"/>) with its label, or what
    /// <paramref name="label"/> draws in the label's place; true when its button was pressed. The Faction tab's war and peace lines are drawn so too.
    /// </summary>
    internal static bool DrawLine(KitCanvas canvas, PlayerInterface.HudLine line, ulong buttonId, UiRect rowR, float s, Action<UiRect>? label = null)
    {
        if (IsHeading(line))
        {
            MeitouPanelHelpers.DrawSectionHeader(canvas, Heading(line), rowR, s);
            return false;
        }

        if (line.Action is null)
        {
            OfferCountdown.Draw(canvas, rowR, line.OfferRemaining);
            DrawText(canvas, line, rowR, s);
            return false;
        }

        float buttonW = rowR.Width * line.ButtonWidth;
        var buttonR = new UiRect(rowR.X + rowR.Width - buttonW, rowR.Y + 2f * s, buttonW, rowR.Height - 4f * s);
        var labelR = new UiRect(rowR.X, rowR.Y, rowR.Width - buttonW - 8f * s, rowR.Height);
        OfferCountdown.Draw(canvas, labelR, line.OfferRemaining);

        if (label is not null) label(labelR);
        else DrawText(canvas, line with { Value = "" }, labelR, s);

        return canvas.ForgedButton(buttonId, buttonR, line.Value, selected: line.Switched == true, fontSize: 11.5f, uppercase: false,
            tooltip: line.Tooltip);
    }

    /// <summary>
    /// Draws a line's label and value across <paramref name="r"/> in the line's colours, as the information ledger draws its lines.
    /// </summary>
    static void DrawText(KitCanvas canvas, PlayerInterface.HudLine line, UiRect r, float s)
    {
        float px = 12.5f * s;
        float ty = r.Y + (r.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        var labelCol = MeitouPanelHelpers.DarkInkFor(canvas.Tokens, line.LabelColour);
        var valueCol = MeitouPanelHelpers.DarkInkFor(canvas.Tokens, line.ValueColour ?? line.LabelColour);
        MeitouPanelHelpers.DrawLabelValue(canvas, line.Label, line.Value, labelCol, valueCol, r.X, r.Width, ty, px, s);
    }

    /// <summary>
    /// Draws search box <paramref name="search"/> across row <paramref name="rowR"/>, the list filtered as typed.
    /// </summary>
    static void DrawSearchBox(KitCanvas canvas, SearchField search, UiRect rowR, float s)
    {
        var boxR = new UiRect(rowR.X, rowR.Y + 2f * s, rowR.Width, rowR.Height - 4f * s);
        search.Set(MeitouPanelHelpers.DrawSearchBox(canvas, search.BoxId, search.TextId, boxR, search.Text, search.Hint, s));
    }

    /// <summary>
    /// Draws the clan name box in <paramref name="r"/>: a well with the typed name, edited on a click (Enter or a click elsewhere keeps it).
    /// </summary>
    void DrawNameBox(KitCanvas canvas, UiRect r, float s)
    {
        var boxR = new UiRect(r.X, r.Y + 2f * s, r.Width, r.Height - 4f * s);
        canvas.Well(boxR, 3f);

        var editR = new UiRect(boxR.X + 4f * s, boxR.Y, boxR.Width - 8f * s, boxR.Height);
        if (canvas.EditableLabel(KitMotion.Id(BaseId + 0x04u), editR, _draft, canEdit: true, fontSize: 12.5f) is { } typed) _draft = typed;
    }
}
