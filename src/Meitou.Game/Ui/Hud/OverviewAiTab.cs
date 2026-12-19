using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Ui.Kit;
using Meitou.Localisation;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Overview Tab 6 (AI): spacious two-column Squad AI options grid using classic Kenshi tickboxes, mod-registered AI options, the Follow Formation
/// selector, the Haul to storage selector (only while the world has more than one human faction), and a worn-parchment description card along the
/// bottom.
/// </summary>
internal sealed class OverviewAiTab
{
    #region Fields

    /// <summary>
    /// Last hovered or selected AI option description displayed in the bottom parchment card.
    /// </summary>
    string _activeTip = "";

    #endregion

    #region Drawing

    /// <summary>
    /// Draws the Squad AI tab inside <paramref name="r"/>.
    /// </summary>
    public void Draw(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        float tipH = 112f * s;
        float formH = 44f * s;
        float gap = 10f * s;
        bool haul = SquadAiTab.ShowsHaulReach(player.Session.CurrentSnapshot);
        float haulH = haul ? formH + gap : 0f;

        var optionsWellR = new UiRect(r.X, r.Y, r.Width, MathF.Max(120f, r.Height - tipH - formH - haulH - gap * 2f));
        var formR = new UiRect(r.X, optionsWellR.Y + optionsWellR.Height + gap, r.Width, formH);
        var haulR = new UiRect(r.X, formR.Y + formR.Height + gap, r.Width, formH);
        var tipR = new UiRect(r.X, formR.Y + formR.Height + haulH + gap, r.Width, tipH);

        DrawOptionsGrid(canvas, player, optionsWellR, s);
        DrawFormationBar(canvas, player, formR, s);
        if (haul) DrawHaulReachBar(canvas, player, haulR, s);
        DrawTooltipCard(canvas, tipR, s);
    }

    /// <summary>
    /// Draws all vanilla, Meitou, and mod-registered Squad AI tickbox rows in a comfortable two-column scrollable well.
    /// </summary>
    void DrawOptionsGrid(KitCanvas canvas, PlayerInterface player, UiRect wellR, float s)
    {
        MeitouPanelHelpers.DrawWarmWell(canvas, wellR, 4f);

        var snapshot = player.Session.CurrentSnapshot;
        var flags = snapshot.SquadAi;
        var modOptions = player.ModSquadAiOptions(snapshot);
        int totalCount = SquadAiTab.AiOptionRows.Length + modOptions.Count;

        float pad = 12f * s;
        var innerR = new UiRect(wellR.X + pad, wellR.Y + pad, wellR.Width - pad * 2f - 8f * s, wellR.Height - pad * 2f);
        float colGap = 12f * s;
        float colW = (innerR.Width - colGap) * 0.5f;
        float rowH = 38f * s, rowGap = 7f * s;
        int rowsPerCol = (totalCount + 1) / 2;
        float contentH = rowsPerCol * (rowH + rowGap);

        ulong scrollId = KitMotion.Id(0x7700u);
        float scroll = canvas.Input.Scroll(scrollId, wellR, contentH, viewHeight: innerR.Height, barPadY: 5f * s, barHitW: 14f * s);

        canvas.Renderer.PushClip(innerR);
        for (int i = 0; i < totalCount; i++)
        {
            int col = i >= rowsPerCol ? 1 : 0;
            int row = col == 0 ? i : i - rowsPerCol;
            var rowR = new UiRect(innerR.X + col * (colW + colGap), innerR.Y + row * (rowH + rowGap) - scroll, colW, rowH);
            if (rowR.Y + rowR.Height < innerR.Y || rowR.Y > innerR.Y + innerR.Height) continue;

            if (i < SquadAiTab.AiOptionRows.Length)
            {
                var (option, caption, tip) = SquadAiTab.AiOptionRows[i];
                bool ticked = ((flags & option) != 0) != ((SquadAiTab.InvertedOptions & option) != 0);
                if (DrawAiRow(canvas, KitMotion.Id(0x7710u, i), rowR, innerR, Loc.Tr(caption), Loc.Tr(tip), ticked, s))
                    player.Say(new SquadAiCommand(option, (flags & option) == 0) { Tick = player.Session.CommandTick });
            }
            else
            {
                int k = i - SquadAiTab.AiOptionRows.Length;
                var mod = modOptions[k];
                if (DrawAiRow(canvas, KitMotion.Id(0x7740u, k), rowR, innerR, mod.Caption, mod.Tooltip, mod.Ticked, s))
                    mod.Press();
            }
        }

        canvas.Renderer.PopClip();
        canvas.Scrollbar(scrollId, wellR, contentH, innerR.Height, insetRight: 4f, padY: 5f);
    }

    /// <summary>
    /// Draws a single Squad AI toggle row with Kenshi's tickbox sprite and updates <see cref="_activeTip"/> on hover.
    /// </summary>
    bool DrawAiRow(KitCanvas canvas, ulong id, UiRect rowR, UiRect clipR, string caption, string tip, bool ticked, float s)
    {
        var hitR = rowR.Intersect(clipR);
        var (hovered, _, clicked, _, _) = hitR.Width > 0f && hitR.Height > 0f
            ? canvas.Input.Interact(id, hitR, focusable: true)
            : (false, false, false, false, false);
        if (hovered) _activeTip = tip;

        var bg = ticked
            ? UiTokens.Rgba(56, 47, 36, hovered ? 0.94f : 0.84f)
            : UiTokens.Rgba(28, 24, 20, hovered ? 0.86f : 0.72f);
        var border = ticked
            ? canvas.Tokens.BrassLight with { W = 0.56f }
            : hovered ? canvas.Tokens.PaperLight with { W = 0.28f } : canvas.Tokens.PlateRimSoft;
        canvas.Renderer.Rect(rowR, bg, 4f * s, border, 1f);

        float tickSz = 22f * s;
        var tickR = new UiRect(rowR.X + 10f * s, rowR.Y + (rowR.Height - tickSz) * 0.5f, tickSz, tickSz);
        var atlas = canvas.Renderer.Atlas;
        var region = ticked ? atlas.TickOn : atlas.TickOff;
        if (atlas.HasAtlas && region.Valid)
            canvas.Renderer.Sprite(region, tickR, hovered ? new Vector4(1.12f, 1.12f, 1.12f, 1f) : Vector4.One);
        else
            canvas.Renderer.Rect(tickR, ticked ? canvas.Tokens.PaperLight : canvas.Tokens.WellFill, 3f * s, canvas.Tokens.Main with { W = 0.35f }, 1f);

        float px = 13f * s;
        float tx = tickR.X + tickSz + 10f * s;
        float ty = rowR.Y + (rowR.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        string fitted = canvas.Renderer.FitText(caption, rowR.X + rowR.Width - tx - 10f * s, px);
        canvas.Renderer.DrawText(fitted, tx, ty, px, ticked || hovered ? canvas.Tokens.PaperLight : canvas.Tokens.Main);

        return clicked;
    }

    /// <summary>
    /// Draws the Follow Formation selector strip (<c>Random</c> | <c>Military</c> | <c>Caravan</c>).
    /// </summary>
    void DrawFormationBar(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        canvas.Well(r, 4f);
        if (r.Contains(canvas.Input.Pointer.X, canvas.Input.Pointer.Y))
            _activeTip = Loc.Tr("Formation used when squad members are following a leader");

        float padX = 14f * s;
        float px = 13f * s;
        float ty = r.Y + (r.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        canvas.Renderer.DrawText(Loc.Tr("Follow Formation"), r.X + padX, ty, px, canvas.Tokens.BrassLight);

        int current = player.Session.CurrentSnapshot.FactionFormation;
        int selectedIdx = Array.FindIndex(SquadAiTab.FormationItems, f => (int)f.Formation == current);
        if (selectedIdx < 0) selectedIdx = 0;

        float segW = 340f * s, segH = 28f * s;
        var segR = new UiRect(r.X + r.Width - padX - segW, r.Y + (r.Height - segH) * 0.5f, segW, segH);
        ReadOnlySpan<string> labels =
        [
            Loc.Tr(SquadAiTab.FormationItems[0].Caption),
            Loc.Tr(SquadAiTab.FormationItems[1].Caption),
            Loc.Tr(SquadAiTab.FormationItems[2].Caption),
        ];
        int next = canvas.SegmentedSwitch(KitMotion.Id(0x7780u), segR, labels, selectedIdx);
        if (next != selectedIdx && next >= 0 && next < SquadAiTab.FormationItems.Length)
            player.Say(new SquadFormationCommand(SquadAiTab.FormationItems[next].Formation) { Tick = player.Session.CommandTick });
    }

    /// <summary>
    /// Draws the Haul to storage selector strip (<c>Private</c> | <c>Ally</c> | <c>Public</c>, <see cref="SquadAiTab.HaulReachItems"/>).
    /// </summary>
    void DrawHaulReachBar(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        canvas.Well(r, 4f);
        if (r.Contains(canvas.Input.Pointer.X, canvas.Input.Pointer.Y)) _activeTip = SquadAiTab.HaulReachTip;

        float padX = 14f * s;
        float px = 13f * s;
        float ty = r.Y + (r.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        canvas.Renderer.DrawText(Loc.Tr("Haul to storage"), r.X + padX, ty, px, canvas.Tokens.BrassLight);

        var current = player.Session.CurrentSnapshot.HaulReach;
        int selectedIdx = Math.Max(0, Array.FindIndex(SquadAiTab.HaulReachItems, h => h.Reach == current));

        float segW = 380f * s, segH = 28f * s;
        var segR = new UiRect(r.X + r.Width - padX - segW, r.Y + (r.Height - segH) * 0.5f, segW, segH);
        ReadOnlySpan<string> labels =
        [
            Loc.Tr(SquadAiTab.HaulReachItems[0].Caption),
            Loc.Tr(SquadAiTab.HaulReachItems[1].Caption),
            Loc.Tr(SquadAiTab.HaulReachItems[2].Caption),
            Loc.Tr(SquadAiTab.HaulReachItems[3].Caption),
        ];
        int next = canvas.SegmentedSwitch(KitMotion.Id(0x7790u), segR, labels, selectedIdx);
        if (next != selectedIdx && next >= 0 && next < SquadAiTab.HaulReachItems.Length)
            player.Say(new HaulReachCommand(SquadAiTab.HaulReachItems[next].Reach) { Tick = player.Session.CommandTick });
    }

    /// <summary>
    /// Draws the bottom worn-parchment description card explaining the hovered AI option.
    /// </summary>
    void DrawTooltipCard(KitCanvas canvas, UiRect r, float s)
    {
        canvas.PaperCard(r, 5f, dropShadow: false);
        float padX = 16f * s, padY = 12f * s;
        string text = string.IsNullOrEmpty(_activeTip)
            ? Loc.Tr("Hover an AI option above to inspect what it controls.")
            : _activeTip;
        var ink = string.IsNullOrEmpty(_activeTip) ? canvas.Tokens.Secondary with { W = 0.62f } : canvas.Tokens.Secondary;
        canvas.Renderer.DrawWrappedText(text, r.X + padX, r.Y + padY, MathF.Max(20f, r.Width - padX * 2f), 13f * s, ink, 2f * s);
    }

    #endregion
}
