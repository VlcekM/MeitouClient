using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Ui.Kit;
using Meitou.Simulation;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Bottom-center native Meitou Squad dock.
/// Supports Solid vs Frameless backgrounds, Tabs Top / Tabs Bottom / Stepper squad switchers, off-screen <see cref="SquadTabAlerts"/> combat pulses,
/// live <c>PortraitAtlas</c> tiles (standard 68x60 up to 9 members, compact 60x52 multi-row grid with wheel scroll for large squads),
/// click / Shift-click selection, double-click camera focus, and mod portrait overlays / squad tab badges.
/// </summary>
internal sealed class SquadDock
{
    #region Constants & Fields

    /// <summary>
    /// Maximum logical width of the squad dock.
    /// </summary>
    const float MaxLogicalWidth = 900f;

    /// <summary>
    /// Live screen-space bounding rectangle of the squad dock.
    /// </summary>
    public UiRect LastBounds { get; private set; }

    #endregion

    #region Entry Point

    /// <summary>
    /// Draws the squad dock at <paramref name="placement"/>.
    /// </summary>
    public void Draw(KitCanvas canvas, PlayerInterface player, HudDockPlacement placement, float viewportW, float viewportH,
        float baseScale, bool solidDock, string tabMode, SampledTexture? portraitAtlas, int atlasW, int atlasH,
        Action<CharacterSnapshot, UiRect>? drawPortraitOverlay = null, Action<SquadView, UiRect>? drawTabBadge = null)
    {
        if (!placement.Visible) return;

        var squads = player.SquadWindows.SquadTabSquads();
        var members = player.PortraitBar.SquadBarMembers();
        if (squads.Count == 0 && members.Count == 0)
        {
            LastBounds = default;
            return;
        }

        float prevScale = canvas.Scale;
        float s = baseScale * placement.Scale;
        canvas.Scale = s;

        bool large = members.Count > 9;
        float tileW = large ? 62f : 68f;
        float frameH = large ? 52f : (solidDock ? 60f : 62f);
        float capH = 16f;
        float tileH = frameH + capH;
        float tileGap = large ? 6f : (solidDock ? 7f : 10f);

        int maxCols = Math.Max(1, (int)((MaxLogicalWidth - 20f) / (tileW + tileGap)));
        int cols = Math.Clamp(members.Count, 1, large ? Math.Min(11, maxCols) : Math.Min(9, maxCols));
        int totalRows = (members.Count + cols - 1) / cols;
        int visibleRows = Math.Min(totalRows, 2);

        float gridW = cols * tileW + Math.Max(0, cols - 1) * tileGap;
        float gridH = visibleRows * tileH + Math.Max(0, visibleRows - 1) * tileGap;

        float padX = solidDock ? 10f : 2f;
        float padTop = solidDock ? 8f : 2f;
        float padBot = solidDock ? 6f : 2f;
        float plateW = gridW + padX * 2f;
        float plateH = gridH + padTop + padBot;

        bool stepper = tabMode.Equals("stepper", StringComparison.OrdinalIgnoreCase);
        bool tabsBottom = tabMode.Equals("bottom", StringComparison.OrdinalIgnoreCase);
        bool showTabs = squads.Count > 1 && !stepper;
        float tabsH = showTabs ? 28f : 0f;
        float tabsGap = showTabs && !solidDock ? 5f : 0f;
        float stepperW = stepper && squads.Count > 1 ? 148f : 0f;
        float stepperGap = stepperW > 0 ? 10f : 0f;

        float logicalW = MathF.Min(MaxLogicalWidth, plateW + stepperW + stepperGap);
        float logicalH = plateH + tabsH + tabsGap;

        var bounds = placement.ResolveRect(viewportW, viewportH, logicalW, logicalH, baseScale);
        LastBounds = bounds;
        canvas.Input.RegisterHitArea(bounds);

        if (solidDock)
            canvas.Plate(bounds, tileOffset: new Vector2(-140f, -320f));

        float plateX = bounds.X + (stepperW > 0 ? (stepperW + stepperGap) * s : 0f);
        float plateY = showTabs && !tabsBottom ? bounds.Y + (tabsH + tabsGap) * s : bounds.Y;
        var plateR = new UiRect(plateX, plateY, plateW * s, plateH * s);

        if (showTabs)
        {
            float ty = tabsBottom ? plateR.Y + plateR.Height + tabsGap * s : bounds.Y;
            var tabsR = new UiRect(bounds.X, ty, bounds.Width, tabsH * s);
            DrawSquadTabs(canvas, player, squads, tabsR, solidDock, tabsBottom, s, drawTabBadge);
        }
        else if (stepperW > 0)
        {
            var stepR = new UiRect(bounds.X, bounds.Y + bounds.Height - 42f * s, stepperW * s, 28f * s);
            DrawSquadStepper(canvas, player, squads, stepR, s);
        }

        // Portrait grid (wheel-scrollable when > 2 rows)
        var gridR = new UiRect(plateR.X + padX * s, plateR.Y + padTop * s, gridW * s, gridH * s);
        float contentH = (totalRows * tileH + Math.Max(0, totalRows - 1) * tileGap) * s;
        float scroll = canvas.Input.Scroll(KitMotion.Id(0x210u), gridR, contentH, (tileH + tileGap) * s);

        if (totalRows > visibleRows) canvas.Renderer.PushClip(gridR);

        var cam = player.Session.Camera.Current;
        int cellSize = player.PortraitBar.PortraitSize;
        for (int i = 0; i < members.Count; i++)
        {
            int col = i % cols;
            int row = i / cols;
            float tx = gridR.X + col * (tileW + tileGap) * s;
            float ty = gridR.Y + row * (tileH + tileGap) * s - scroll;
            var tileR = new UiRect(tx, ty, tileW * s, tileH * s);
            if (totalRows > visibleRows && (ty + tileR.Height < gridR.Y || ty > gridR.Y + gridR.Height)) continue;

            var m = members[i];
            Vector4 uv = default;
            SampledTexture? tex = null;
            if (portraitAtlas is { } atlas && atlasW > 0 && atlasH > 0 && i < 30)
            {
                int px = (i % 16) * 256;
                int py = (i / 16) * 256;
                uv = new Vector4(px / (float)atlasW, py / (float)atlasH, (px + cellSize) / (float)atlasW, (py + cellSize) / (float)atlasH);
                tex = atlas;
            }

            bool isDowned = m.Body is { Dead: true } or { Unconscious: true } || !m.CarriedBy.IsNone || m.InBed;
            bool isHurt = PortraitBar.InDangerAway(m, cam.Eye, cam.Target);
            bool isCombat = m.CombatMode;

            var (clicked, dbl, right) = canvas.PortraitTile(
                KitMotion.Id(0x220u, i), tileR, frameH * s, tex, uv, flipV: true,
                m.Name, m.Selected, solidDock, isHurt, isCombat, isDowned);

            drawPortraitOverlay?.Invoke(m, new UiRect(tileR.X, tileR.Y, tileR.Width, frameH * s));

            if (dbl)
            {
                player.FocusMember(m.Id, false);
            }
            else if (clicked)
            {
                player.Select([m.Id], canvas.Input.ShiftHeld);
            }
            else if (right)
            {
                player.FocusMember(m.Id, canvas.Input.ShiftHeld);
            }
        }

        if (totalRows > visibleRows) canvas.Renderer.PopClip();
        canvas.Scale = prevScale;
    }

    #endregion

    #region Squad Switchers

    /// <summary>
    /// Draws the horizontal squad tab strip (top or bottom) with <see cref="SquadTabAlerts"/> off-screen combat pulses.
    /// </summary>
    static void DrawSquadTabs(KitCanvas canvas, PlayerInterface player, List<SquadView> squads, UiRect r,
        bool solidDock, bool tabsBottom, float s, Action<SquadView, UiRect>? drawTabBadge)
    {
        if (solidDock)
        {
            canvas.Renderer.Rect(r, UiTokens.Rgba(10, 8, 7, 0.44f));
            float ruleY = tabsBottom ? r.Y : r.Y + r.Height - 1f;
            canvas.Rule(r.X, ruleY, r.Width);
        }
        else
        {
            canvas.Renderer.Rect(r, UiTokens.Rgba(12, 10, 8, 0.78f), 6f * s, canvas.Tokens.Main with { W = 0.16f }, 1f);
        }

        var alerts = player.SquadTabAlerts.AlertingTabs();
        int activeSquad = player.Session.CurrentSnapshot.ActiveSquad;
        float fontPx = 11f * s;
        float gap = 3f * s;
        float totalW = 0f;

        Span<float> tabWidths = squads.Count <= 32 ? stackalloc float[squads.Count] : new float[squads.Count];
        for (int i = 0; i < squads.Count; i++)
        {
            string lbl = $"{squads[i].Name} {squads[i].Members.Count}";
            tabWidths[i] = MathF.Max(46f * s, canvas.Renderer.MeasureText(lbl, fontPx, 0.5f * s, uppercase: true) + 20f * s);
            totalW += tabWidths[i] + (i > 0 ? gap : 0f);
        }

        float curX = r.X + MathF.Max(6f * s, (r.Width - totalW) * 0.5f);
        float tabH = 22f * s;
        float tabY = r.Y + (r.Height - tabH) * 0.5f;

        for (int i = 0; i < squads.Count; i++)
        {
            var sq = squads[i];
            var tabR = new UiRect(curX, tabY, tabWidths[i], tabH);
            curX += tabWidths[i] + gap;

            bool isActive = sq.Id == activeSquad;
            bool hasAlert = false;
            for (int a = 0; a < alerts.Count; a++)
            {
                if (alerts[a].Squad == sq.Id)
                {
                    hasAlert = true;
                    break;
                }
            }

            var (hovered, _, clicked, _, _) = canvas.Input.Interact(KitMotion.Id(0x230u, i), tabR, focusable: true);
            if (isActive)
            {
                canvas.PaperCard(tabR, 3f, dropShadow: false);
            }
            else if (hasAlert)
            {
                float pulse = 0.25f + 0.45f * canvas.Motion.Pulse(1.8f);
                canvas.Renderer.Rect(tabR, canvas.Tokens.BadBright with { W = pulse }, 3f * s, canvas.Tokens.BadBright with { W = 0.85f }, 1f);
            }
            else if (hovered)
            {
                canvas.Renderer.Rect(tabR, canvas.Tokens.Main with { W = 0.14f }, 3f * s);
            }

            string cap = string.Format(CultureInfo.InvariantCulture, "{0} {1}", sq.Name, sq.Members.Count);
            var col = isActive ? canvas.Tokens.Secondary : hovered ? canvas.Tokens.PaperLight : canvas.Tokens.GreyedBright;
            canvas.DrawCenteredText(cap, tabR, fontPx, col, 0.5f * s, uppercase: true);
            drawTabBadge?.Invoke(sq, tabR);

            if (clicked && !isActive)
                player.Say(new ActiveSquadCommand(sq.Id) { Tick = player.Session.World.Tick });
        }
    }

    /// <summary>
    /// Draws the compact <c>◂ SQUAD · N ▸</c> stepper switcher.
    /// </summary>
    static void DrawSquadStepper(KitCanvas canvas, PlayerInterface player, List<SquadView> squads, UiRect r, float s)
    {
        int activeSquad = player.Session.CurrentSnapshot.ActiveSquad;
        int idx = 0;
        for (int i = 0; i < squads.Count; i++)
        {
            if (squads[i].Id == activeSquad)
            {
                idx = i;
                break;
            }
        }

        var cur = squads[idx];
        string lbl = string.Format(CultureInfo.InvariantCulture, "{0} · {1}", cur.Name, cur.Members.Count);
        int delta = canvas.StepperPill(KitMotion.Id(0x240u), r, lbl, canPrev: squads.Count > 1, canNext: squads.Count > 1);
        if (delta != 0)
        {
            int next = (idx + delta + squads.Count) % squads.Count;
            player.Say(new ActiveSquadCommand(squads[next].Id) { Tick = player.Session.World.Tick });
        }
    }

    #endregion
}
