using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Ui.Kit;
using Meitou.Localisation;
using Meitou.Simulation.Production;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Native Meitou UI floating Prospecting Results window opened by the bottom-right <c>PROSPECT</c> action: draggable worn-parchment header,
/// two parchment summary cards (Zone/Altitude/Skill/Area and Wind/Environment), clickable resource rows with percentage badges, and the live
/// prospecting heatmap with rotated camera marker.
/// </summary>
internal sealed class MeitouProspectWindow
{
    #region Constants & Fields

    /// <summary>
    /// Logical window dimensions.
    /// </summary>
    const float LogicalWidth = 620f, HeadHeight = 36f, HeadGap = 6f, BodyHeight = 520f;
    const float LogicalHeight = HeadHeight + HeadGap + BodyHeight;
    const float OpenDuration = 0.16f, CloseDuration = 0.10f, OpenSlidePx = 12f;

    /// <summary>
    /// User drag offset in logical units and active header drag state.
    /// </summary>
    Vector2 _dragOffset, _dragStartMouse, _dragStartOffset;
    bool _dragging;
    float _openProgress;

    #endregion

    #region Entry Point

    /// <summary>
    /// Draws the native Meitou Prospecting Results window when <c>"prospect"</c> is open; returns <see langword="true"/> when drawn.
    /// </summary>
    public bool Draw(KitCanvas canvas, PlayerInterface player, float viewportW, float viewportH, float baseScale)
    {
        bool hidden = !player.UiVisible
            || player.TitleOpen
            || player.CharacterEditor.EditorOpen
            || player.DialogueWindow.ConversationShown
            || player.Build.Active
            || player.HideHudForSettings;
        if (hidden)
        {
            _dragging = false;
            _openProgress = 0f;
            return false;
        }

        bool isOpen = player.FaithfulScreens.IsOpen("prospect") && player.Prospecting.Report is not null;
        if (!isOpen) _dragging = false;

        float dt = canvas.Motion.DeltaTime;
        _openProgress = Math.Clamp(_openProgress + dt / (isOpen ? OpenDuration : -CloseDuration), 0f, 1f);
        if (_openProgress <= 0.001f) return false;

        float ease = 1f - MathF.Pow(1f - _openProgress, 3f);
        float prevScale = canvas.Scale;
        bool prevBlocked = canvas.Input.BlockedByWindow;
        float s = MathF.Min(baseScale, MathF.Min((viewportW - 24f) / LogicalWidth, (viewportH - 24f) / LogicalHeight));
        canvas.Scale = s;
        if (!isOpen) canvas.Input.BlockedByWindow = true;

        float slideY = (1f - ease) * OpenSlidePx * s;
        var (winR, headR, bodyR) = ResolveBounds(viewportW, viewportH, s, slideY);
        if (isOpen) canvas.Input.RegisterOverlayHitArea(winR);

        canvas.Renderer.PushOpacity(ease);

        canvas.Plate(winR, canvas.Tokens.RadiusWindow, tileOffset: new Vector2(80f, -60f));

        if (DrawHeader(canvas, player, headR, s))
        {
            canvas.Renderer.PopOpacity();
            canvas.Input.BlockedByWindow = prevBlocked;
            canvas.Scale = prevScale;
            return true;
        }

        if (player.Prospecting.Report is { } report)
            DrawBody(canvas, player, report, bodyR, s);

        canvas.Renderer.PopOpacity();
        canvas.Input.BlockedByWindow = prevBlocked;
        canvas.Scale = prevScale;
        return true;
    }

    #endregion

    #region Layout & Drawing

    /// <summary>
    /// Computes clamped unified window, folded parchment header band, and inner body rectangles centered above the bottom HUD by default.
    /// </summary>
    (UiRect Win, UiRect Head, UiRect Body) ResolveBounds(float viewportW, float viewportH, float s, float slideY)
    {
        float w = LogicalWidth * s, h = LogicalHeight * s;
        float headH = HeadHeight * s, insetX = 10f * s, insetTop = 8f * s, margin = 8f * s;
        float defaultX = (viewportW - w) * 0.5f;
        float defaultY = MathF.Max(margin, (viewportH - h - 220f * s) * 0.45f);
        float x = MathF.Round(Math.Clamp(defaultX + _dragOffset.X * s, margin, MathF.Max(margin, viewportW - w - margin)));
        float y = MathF.Round(Math.Clamp(defaultY + _dragOffset.Y * s, margin, MathF.Max(margin, viewportH - headH - margin)) + slideY);
        var winR = new UiRect(x, y, w, h);
        var headR = new UiRect(x + insetX, y + insetTop, w - insetX * 2f, headH);
        float bodyY = headR.Y + headR.Height;
        return (winR, headR, new(x, bodyY, w, y + h - bodyY));
    }

    /// <summary>
    /// Draws the folded-in draggable worn-parchment header band and forged close button.
    /// </summary>
    bool DrawHeader(KitCanvas canvas, PlayerInterface player, UiRect headR, float s)
    {
        canvas.PaperCard(headR, 4f, dropShadow: false);
        float closeSz = 22f * s;
        var closeR = new UiRect(headR.X + headR.Width - closeSz - 7f * s, headR.Y + (headR.Height - closeSz) * 0.5f, closeSz, closeSz);
        if (canvas.ForgedButton(KitMotion.Id(0x7A00u), closeR, "x", fontSize: 12f, uppercase: false))
        {
            player.FaithfulScreens.Close("prospect");
            _dragging = false;
            return true;
        }

        var dragArea = new UiRect(headR.X, headR.Y, closeR.X - headR.X - 6f * s, headR.Height);
        var (_, pressed, _, _, _) = canvas.Input.Interact(KitMotion.Id(0x7A01u), dragArea, silent: true);
        if (pressed && !_dragging)
        {
            _dragging = true;
            _dragStartMouse = canvas.Input.Pointer;
            _dragStartOffset = _dragOffset;
        }

        if (_dragging)
        {
            if (canvas.Input.LeftDown)
                _dragOffset = _dragStartOffset + (canvas.Input.Pointer - _dragStartMouse) / MathF.Max(s, 0.1f);
            else
                _dragging = false;
        }

        float px = 15.5f * s;
        canvas.Renderer.DrawText(Loc.Tr("PROSPECTING RESULTS"), headR.X + 14f * s,
            headR.Y + (headR.Height - canvas.Renderer.LineHeight(px)) * 0.5f, px, canvas.Tokens.Secondary, 0.6f * s, uppercase: true);
        return false;
    }

    /// <summary>
    /// Draws the two top parchment overview cards, the left resource radio rows, and the right live prospecting heatmap.
    /// </summary>
    static void DrawBody(KitCanvas canvas, PlayerInterface player, ProspectReport r, UiRect bodyR, float s)
    {
        float pad = 12f * s, gap = 10f * s;
        float innerW = bodyR.Width - pad * 2f;
        float topH = 114f * s;
        float cardW = (innerW - gap) * 0.5f;

        var card1R = new UiRect(bodyR.X + pad, bodyR.Y + pad, cardW, topH);
        var card2R = new UiRect(card1R.X + cardW + gap, bodyR.Y + pad, cardW, topH);
        MeitouPanelHelpers.DrawWarmWell(canvas, card1R, 4f);
        MeitouPanelHelpers.DrawWarmWell(canvas, card2R, 4f);

        List<PlayerInterface.HudLine> leftLines =
        [
            new(Loc.Tr("Zone:"), r.Zone, PlayerInterface.TitleColour, PlayerInterface.TitleColour),
            new(Loc.Tr("Altitude:"), Loc.Tr("{1,num} m", r.Altitude)),
            new(Loc.Tr("Prospector Skill:"), r.Skill.ToString(CultureInfo.InvariantCulture)),
            new(Loc.Tr("Area Size:"), Loc.Tr("{1,num} m", r.AreaMetres)),
        ];
        MeitouPanelHelpers.DrawPaperHudLines(canvas, KitMotion.Id(0x7A10u), card1R, leftLines, 12f, 21f, s, onPaper: false);

        double wind = Math.Round(r.WindSpeed * 0.22369362f, 1);
        var rightLines = new List<PlayerInterface.HudLine> { new(Loc.Tr("Wind Speed:"), Loc.Tr("{1,num} mph", wind)) };
        string[] env = r.Environment.Count == 0
            ? [Loc.Tr("Dead")]
            : r.Environment.Select(l => $"{Loc.Tr(l.Name)} {l.Percent.ToString(CultureInfo.InvariantCulture)}%").ToArray();
        for (int i = 0; i < env.Length; i++)
            rightLines.Add(new(i == 0 ? Loc.Tr("Environment:") : "", env[i]));
        MeitouPanelHelpers.DrawPaperHudLines(canvas, KitMotion.Id(0x7A11u), card2R, rightLines, 12f, 21f, s, onPaper: false);

        float botY = card1R.Y + topH + gap;
        float botH = bodyR.Y + bodyR.Height - pad - botY;
        float listW = 240f * s;
        var listR = new UiRect(bodyR.X + pad, botY, listW, botH);
        var mapR = new UiRect(listR.X + listW + gap, botY, innerW - listW - gap, botH);

        DrawResourcesList(canvas, player, r, listR, s);
        DrawProspectHeatmap(canvas, player, r, mapR, s);
    }

    /// <summary>
    /// Draws the clickable resource selector rows with colour-coded percentage badges.
    /// </summary>
    static void DrawResourcesList(KitCanvas canvas, PlayerInterface player, ProspectReport r, UiRect listR, float s)
    {
        canvas.Well(listR, 4f);
        float pad = 8f * s;
        float rowH = 30f * s, rowGap = 5f * s;
        float y = listR.Y + pad;
        float w = listR.Width - pad * 2f;

        for (int i = 0; i < r.Resources.Count; i++)
        {
            var line = r.Resources[i];
            var rowR = new UiRect(listR.X + pad, y, w, rowH);
            bool selected = i == player.Prospecting.SelectedRow;

            float valW = 52f * s;
            var btnR = new UiRect(rowR.X, rowR.Y, w - valW - 6f * s, rowH);
            var valR = new UiRect(btnR.X + btnR.Width + 6f * s, rowR.Y, valW, rowH);

            if (selected)
            {
                canvas.PaperCard(btnR, 3f, dropShadow: false);
                canvas.DrawCenteredText(Loc.Tr(line.Name), btnR, 12f * s, canvas.Tokens.Secondary);
                canvas.Input.Interact(KitMotion.Id(0x7A20u, i), btnR, focusable: true, silent: true);
            }
            else if (canvas.ForgedButton(KitMotion.Id(0x7A20u, i), btnR, Loc.Tr(line.Name), fontSize: 12f, uppercase: false))
            {
                player.Prospecting.SelectedRow = i;
            }

            MeitouPanelHelpers.DrawWarmWell(canvas, valR, 3f);
            var valCol = line.Value > 0.75f ? canvas.Tokens.Good : line.Value < 0.5f ? canvas.Tokens.BadBright : canvas.Tokens.Main;
            canvas.DrawCenteredText(line.Percent.ToString(CultureInfo.InvariantCulture) + "%", valR, 12f * s, valCol);

            y += rowH + rowGap;
        }
    }

    /// <summary>
    /// Draws the square prospecting heatmap texture and rotated camera indicator inside <paramref name="mapR"/>.
    /// </summary>
    static void DrawProspectHeatmap(KitCanvas canvas, PlayerInterface player, ProspectReport r, UiRect mapR, float s)
    {
        canvas.Well(mapR, 4f);
        float inset = 4f * s;
        float side = MathF.Min(mapR.Width - inset * 2f, mapR.Height - inset * 2f);
        var sqR = new UiRect(mapR.X + (mapR.Width - side) * 0.5f, mapR.Y + (mapR.Height - side) * 0.5f, side, side);

        if (player.Prospecting.EnsureMapTexture()
            && player.UiTextures?.TryGetTextureSampled(ProspectingPanel.ProspectMapTexture) is { } tex)
        {
            canvas.Renderer.PushClip(sqR);
            canvas.Renderer.Texture(tex.Sampled, sqR, new Vector4(0f, 0f, 1f, 1f), Vector4.One);

            if (r.Map is { } map && player.UiTextures.TryResolveImageSampled(player.UiResources, "Kenshi_MapMarkers", "Camera", "Camera") is { } cam)
            {
                var camera = player.Session.Camera.Current;
                var look = new Vector2(camera.Target.X - camera.Eye.X, camera.Target.Z - camera.Eye.Z);
                float angle = look.LengthSquared() > 1e-8f ? MathF.Acos(Math.Clamp(-Vector2.Normalize(look).Y, -1f, 1f)) * (look.X < 0f ? -1f : 1f) : 0f;
                float mw = sqR.Width * 0.106667f;
                float cx = sqR.X + (camera.Target.X - map.X) / map.Extent * sqR.Width;
                float cy = sqR.Y + (camera.Target.Z - map.Z) / map.Extent * sqR.Height;
                canvas.Renderer.RotatedTexture(cam.Sampled, new UiRect(cx - mw * 0.5f, cy - mw * 0.5f, mw, mw), cam.Uv, angle, WorldMap.PlayerColour);
            }

            canvas.Renderer.PopClip();
        }
    }

    #endregion
}
