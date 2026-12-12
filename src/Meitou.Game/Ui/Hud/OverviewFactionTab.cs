using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Ui.Kit;
using Meitou.Localisation;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Overview Tab 1 (FACTION): wider two-column Faction view with scrollable diverging relation bars on the left, and an editable parchment
/// Faction Nameplate, the clan section of a session of several players (<see cref="ClanSection"/>) and a worn-parchment Information ledger (Active
/// Contracts and Upcoming Events) on the right.
/// </summary>
internal sealed class OverviewFactionTab
{
    #region Drawing

    /// <summary>
    /// The clan section of the right pane.
    /// </summary>
    readonly OverviewClanSection _clan = new();

    /// <summary>
    /// Draws the Faction tab inside <paramref name="r"/>.
    /// </summary>
    public void Draw(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        float gap = 14f * s;
        float leftW = MathF.Round((r.Width - gap) * 0.54f);
        var leftR = new UiRect(r.X, r.Y, leftW, r.Height);
        var rightR = new UiRect(r.X + leftW + gap, r.Y, r.Width - leftW - gap, r.Height);

        DrawRelationsPane(canvas, player, leftR, s);
        DrawInfoPane(canvas, player, rightR, s);
    }

    /// <summary>
    /// Draws the left scrollable Relations well with Kenshi's diverging red/green relation bars and numeric standings.
    /// </summary>
    static void DrawRelationsPane(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        float headH = 18f * s;
        MeitouPanelHelpers.DrawSectionHeader(canvas, Loc.Tr("Relations"), new UiRect(r.X, r.Y, r.Width, headH), s);

        var wellR = new UiRect(r.X, r.Y + headH + 5f * s, r.Width, r.Height - headH - 5f * s);
        MeitouPanelHelpers.DrawWarmWell(canvas, wellR, 4f);

        IReadOnlyList<FactionListRow> sorted = [.. (player.FactionWindow.FactionRelations?.Invoke() ?? [])
            .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)];
        var factions = player.FactionWindow.ArrangeList?.Invoke(sorted) ?? sorted;

        float pad = 8f * s;
        var innerR = new UiRect(wellR.X + pad, wellR.Y + pad, wellR.Width - pad * 2f - 10f * s, wellR.Height - pad * 2f);
        float rowH = 28f * s, rowGap = 4f * s;
        float contentH = factions.Count * (rowH + rowGap);
        ulong scrollId = KitMotion.Id(0x7300u);
        float scroll = canvas.Input.Scroll(scrollId, wellR, contentH, viewHeight: innerR.Height, barPadY: 5f * s, barHitW: 14f * s);

        canvas.Renderer.PushClip(innerR);
        if (factions.Count == 0)
        {
            canvas.DrawCenteredText(Loc.Tr("No factions met yet"), innerR, 12.5f * s, canvas.Tokens.GreyedBright);
        }
        else
        {
            float y = innerR.Y - scroll;
            for (int i = 0; i < factions.Count; i++)
            {
                var rowR = new UiRect(innerR.X, y, innerR.Width, rowH);
                if (rowR.Y + rowR.Height >= innerR.Y && rowR.Y <= innerR.Y + innerR.Height)
                    DrawRelationRow(canvas, factions[i], rowR, (i & 1) == 1, s);
                y += rowH + rowGap;
            }
        }

        canvas.Renderer.PopClip();
        canvas.Scrollbar(scrollId, wellR, contentH, innerR.Height, insetRight: 4f, padY: 5f);
    }

    /// <summary>
    /// Draws a single faction relation row (or a mod heading row when <see cref="FactionListRow.Faction"/> &lt; 0).
    /// </summary>
    static void DrawRelationRow(KitCanvas canvas, FactionListRow row, UiRect r, bool alt, float s)
    {
        if (row.Faction < 0)
        {
            MeitouPanelHelpers.DrawSectionHeader(canvas, row.Name ?? "", r, s);
            return;
        }

        float rel = float.IsFinite(row.Relation) ? Math.Clamp(row.Relation, -100f, 100f) : 0f;
        var rowFill = alt ? UiTokens.Rgba(34, 29, 24, 0.80f) : UiTokens.Rgba(26, 22, 19, 0.78f);
        canvas.Renderer.Rect(r, rowFill, 3f * s, canvas.Tokens.PlateRimSoft, 1f);

        float padX = 9f * s;
        float numW = 36f * s;
        float barW = Math.Clamp(r.Width * 0.38f, 110f * s, 210f * s);
        float barH = 11f * s;
        float numX = r.X + r.Width - padX - numW;
        float barX = numX - 10f * s - barW;
        float nameMaxW = MathF.Max(20f, barX - (r.X + padX) - 8f * s);

        float px = 12.5f * s;
        float ty = r.Y + (r.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        string name = canvas.Renderer.FitText(row.Name ?? "", nameMaxW, px);
        canvas.Renderer.DrawText(name, r.X + padX, ty, px, canvas.Tokens.Main);

        // Diverging relation bar: negative grows left from center in red, positive grows right in olive-green.
        var barR = new UiRect(barX, r.Y + (r.Height - barH) * 0.5f, barW, barH);
        canvas.Renderer.Rect(barR, UiTokens.Rgba(12, 10, 9, 0.92f), 2f * s, canvas.Tokens.MetalEdge, 1f);
        float midX = barR.X + barR.Width * 0.5f;
        float halfW = (barR.Width - 2f) * 0.5f;
        var atlas = canvas.Renderer.Atlas;

        if (rel < -0.5f)
        {
            float w = halfW * (-rel / 100f);
            var fillR = new UiRect(midX - w, barR.Y + 1f, w, barR.Height - 2f);
            if (atlas.HasAtlas && atlas.BarHurt.Valid) canvas.Renderer.Sprite(atlas.BarHurt, fillR, Vector4.One);
            else canvas.Renderer.Rect(fillR, canvas.Tokens.BadBright);
        }
        else if (rel > 0.5f)
        {
            float w = halfW * (rel / 100f);
            var fillR = new UiRect(midX, barR.Y + 1f, w, barR.Height - 2f);
            if (atlas.HasAtlas && atlas.BarLife.Valid) canvas.Renderer.Sprite(atlas.BarLife, fillR, Vector4.One);
            else canvas.Renderer.Rect(fillR, canvas.Tokens.Good);
        }

        // Center zero tick mark.
        canvas.Renderer.Rect(new UiRect(midX - 0.5f, barR.Y, 1f, barR.Height), canvas.Tokens.PaperLight with { W = 0.40f });

        var valCol = rel < -30f ? canvas.Tokens.BadBright : rel > 60f ? canvas.Tokens.Good : canvas.Tokens.Main;
        string valText = ((int)rel).ToString(CultureInfo.InvariantCulture);
        canvas.DrawRightText(valText, new UiRect(numX, r.Y, numW, r.Height), px, valCol);
    }

    /// <summary>
    /// Draws the right pane: editable Faction Name card on top, the clan section while it shows, and the worn-parchment Information ledger (Active
    /// Contracts &amp; Upcoming Events) below.
    /// </summary>
    void DrawInfoPane(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        float nameBottom = DrawNameCard(canvas, player, r, s);
        float clanBottom = _clan.Draw(canvas, player, r, nameBottom, s);
        DrawInformation(canvas, player, r, clanBottom, s);
    }

    /// <summary>
    /// Draws the Faction Name header and its editable card at the top of <paramref name="r"/>; returns the card's bottom.
    /// </summary>
    static float DrawNameCard(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        float headH = 18f * s;
        MeitouPanelHelpers.DrawSectionHeader(canvas, Loc.Tr("Faction name"), new UiRect(r.X, r.Y, r.Width, headH), s);

        float nameH = 36f * s;
        var nameCardR = new UiRect(r.X, r.Y + headH + 5f * s, r.Width, nameH);
        canvas.PaperCard(nameCardR, 4f, dropShadow: false);

        string factionName = player.FactionName?.Invoke(player.Viewer.Faction) ?? "Nameless";
        var editR = new UiRect(nameCardR.X + 8f * s, nameCardR.Y + 4f * s, nameCardR.Width - 16f * s, nameCardR.Height - 8f * s);
        ulong nameId = KitMotion.Id(0x7310u);
        if (canvas.EditableLabel(nameId, editR, factionName, canEdit: true, fontSize: 15f, colour: canvas.Tokens.Secondary) is { } renamed)
            player.FactionWindow.SubmitFactionName(renamed);

        return nameCardR.Y + nameCardR.Height;
    }

    /// <summary>
    /// Draws the Information ledger (Active Contracts &amp; Upcoming Events) from <paramref name="top"/> to the bottom of <paramref name="r"/>.
    /// </summary>
    static void DrawInformation(KitCanvas canvas, PlayerInterface player, UiRect r, float top, float s)
    {
        float headH = 18f * s;
        float infoHeadY = top + 12f * s;
        MeitouPanelHelpers.DrawSectionHeader(canvas, Loc.Tr("Information"), new UiRect(r.X, infoHeadY, r.Width, headH), s);

        var infoCardR = new UiRect(r.X, infoHeadY + headH + 5f * s, r.Width, r.Y + r.Height - (infoHeadY + headH + 5f * s));
        MeitouPanelHelpers.DrawWarmWell(canvas, infoCardR, 4f);

        var (contracts, events) = player.FactionWindow.FactionInfo?.Invoke() ?? ([], []);
        var lines = new List<PlayerInterface.HudLine>(contracts.Count + events.Count + 2);
        if (contracts.Count > 0)
        {
            lines.Add(new(Loc.Tr("---Active Contracts---"), "", PlayerInterface.TitleColour));
            for (int i = 0; i < contracts.Count; i++) lines.Add(FactionWindow.InfoLine(contracts[i]));
        }

        lines.Add(new(Loc.Tr("---Upcoming Events---"), "", PlayerInterface.TitleColour));
        if (events.Count == 0)
            lines.Add(new(Loc.Tr("None"), "", PlayerInterface.GreyColour));
        else
            for (int i = 0; i < events.Count; i++) lines.Add(FactionWindow.InfoLine(events[i]));

        MeitouPanelHelpers.DrawPaperHudLines(canvas, KitMotion.Id(0x7320u), infoCardR, lines, fontSize: 12.5f, rowHeight: 22f, s, onPaper: false);
    }

    #endregion
}
