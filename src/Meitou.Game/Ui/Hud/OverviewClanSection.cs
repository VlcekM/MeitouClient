using Meitou.Data.Ui;
using Meitou.Game.Ui.Kit;
using Meitou.Localisation;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// The Meitou UI's clan section of the Faction tab (<see cref="OverviewFactionTab"/>): the lines of <see cref="ClanSection"/>, the faithful window's
/// section, drawn with the kit under their heading in a scrolling well, their buttons as forged buttons pressed through <see cref="ClanSection.Press"/>,
/// the name box as an editable field and the invite search box as a live search box. Shown while the session has more than one player.
/// </summary>
sealed class OverviewClanSection
{
    /// <summary>
    /// The clan name typed into the name box, sent with Found clan.
    /// </summary>
    string _draft = "";

    /// <summary>
    /// Draws the section from <paramref name="top"/> in the pane <paramref name="r"/>, taking at most a little over half of the height left; returns
    /// its bottom (<paramref name="top"/> when it is not shown).
    /// </summary>
    public float Draw(KitCanvas canvas, PlayerInterface player, UiRect r, float top, float s)
    {
        var snapshot = player.Session.CurrentSnapshot;
        if (!ClanSection.Shown(snapshot)) return top;

        var clans = player.FactionWindow.Clans;
        var lines = clans.Lines(snapshot, out var boxes);
        float headH = 18f * s, headY = top + 12f * s;
        MeitouPanelHelpers.DrawSectionHeader(canvas, Heading(lines[0]), new UiRect(r.X, headY, r.Width, headH), s);

        float wellTop = headY + headH + 5f * s;
        float rowH = 28f * s, pad = 8f * s;
        float wellH = MathF.Min((lines.Count - 1) * rowH + pad * 2f, (r.Y + r.Height - wellTop) * 0.55f);
        var wellR = new UiRect(r.X, wellTop, r.Width, wellH);
        DrawRows(canvas, clans, lines, boxes, wellR, rowH, s);

        return wellR.Y + wellR.Height;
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
    /// Draws the lines after the section's heading in a warm well <paramref name="wellR"/>, scrolled when they do not fit.
    /// </summary>
    void DrawRows(KitCanvas canvas, ClanSection clans, List<PlayerInterface.HudLine> lines, ClanSection.BoxLines boxes, UiRect wellR, float rowH,
        float s)
    {
        MeitouPanelHelpers.DrawWarmWell(canvas, wellR, 4f);

        float pad = 8f * s;
        var innerR = new UiRect(wellR.X + pad, wellR.Y + pad, wellR.Width - pad * 2f - 10f * s, wellR.Height - pad * 2f);
        float contentH = (lines.Count - 1) * rowH;
        ulong scrollId = KitMotion.Id(0x7350u);
        float scroll = canvas.Input.Scroll(scrollId, wellR, contentH, viewHeight: innerR.Height, barPadY: 5f * s, barHitW: 14f * s);

        canvas.Renderer.PushClip(innerR);
        for (int i = 1; i < lines.Count; i++)
        {
            var rowR = new UiRect(innerR.X, innerR.Y - scroll + (i - 1) * rowH, innerR.Width, rowH);
            if (rowR.Y + rowR.Height < innerR.Y || rowR.Y > innerR.Y + innerR.Height) continue;

            if (i == boxes.Search) DrawSearchBox(canvas, clans, rowR, s);
            else DrawRow(canvas, clans, lines[i], i, i == boxes.Name, rowR, s);
        }

        canvas.Renderer.PopClip();
        canvas.Scrollbar(scrollId, wellR, contentH, innerR.Height, insetRight: 4f, padY: 5f);
    }

    /// <summary>
    /// Draws line <paramref name="index"/>: a heading, a text line, or a button line with its label (the name box on <paramref name="nameBox"/>'s).
    /// </summary>
    void DrawRow(KitCanvas canvas, ClanSection clans, PlayerInterface.HudLine line, int index, bool nameBox, UiRect rowR, float s)
    {
        if (IsHeading(line))
        {
            MeitouPanelHelpers.DrawSectionHeader(canvas, Heading(line), rowR, s);
            return;
        }

        if (line.Action is not { } action)
        {
            DrawText(canvas, line, rowR, s);
            return;
        }

        float buttonW = rowR.Width * line.ButtonWidth;
        var buttonR = new UiRect(rowR.X + rowR.Width - buttonW, rowR.Y + 2f * s, buttonW, rowR.Height - 4f * s);
        var labelR = new UiRect(rowR.X, rowR.Y, rowR.Width - buttonW - 8f * s, rowR.Height);
        if (nameBox) DrawNameBox(canvas, labelR, s);
        else DrawText(canvas, line with { Value = "" }, labelR, s);

        bool pressed = canvas.ForgedButton(KitMotion.Id(0x7330u, index), buttonR, line.Value, selected: line.Switched == true, fontSize: 11.5f,
            uppercase: false, tooltip: line.Tooltip);
        if (pressed && clans.Press(action, _draft)) _draft = "";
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
    /// Draws the invite search box across row <paramref name="rowR"/>, its text the section's <see cref="ClanSection.Search"/>, filtered as typed.
    /// </summary>
    static void DrawSearchBox(KitCanvas canvas, ClanSection clans, UiRect rowR, float s)
    {
        var boxR = new UiRect(rowR.X, rowR.Y + 2f * s, rowR.Width, rowR.Height - 4f * s);
        clans.Search = MeitouPanelHelpers.DrawSearchBox(canvas, KitMotion.Id(0x7360u), KitMotion.Id(0x7361u), boxR, clans.Search,
            Loc.Tr("Search player or faction..."), s);
    }

    /// <summary>
    /// Draws the clan name box in <paramref name="r"/>: a well with the typed name, edited on a click (Enter or a click elsewhere keeps it).
    /// </summary>
    void DrawNameBox(KitCanvas canvas, UiRect r, float s)
    {
        var boxR = new UiRect(r.X, r.Y + 2f * s, r.Width, r.Height - 4f * s);
        canvas.Well(boxR, 3f);

        var editR = new UiRect(boxR.X + 4f * s, boxR.Y, boxR.Width - 8f * s, boxR.Height);
        if (canvas.EditableLabel(KitMotion.Id(0x7340u), editR, _draft, canEdit: true, fontSize: 12.5f) is { } typed) _draft = typed;
    }
}
