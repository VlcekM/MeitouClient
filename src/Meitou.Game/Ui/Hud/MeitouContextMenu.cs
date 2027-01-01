using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Ui.Kit;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Native Meitou UI renderer for the right-click Context Menu (<see cref="ContextMenuWindow"/>): renders the exact arranged <c>context-*</c>
/// controls (preserving hold-right-click-and-release hit-testing and side-by-side <c>Beside</c> menus) as unified rust plates with folded
/// worn-parchment target-name headers, staggered slide-in forged verb rows, hover/open sounds, and colour-coded chance badges.
/// </summary>
internal sealed class MeitouContextMenu
{
    #region Constants & Fields

    /// <summary>
    /// Pop-in animation duration in seconds.
    /// </summary>
    const float OpenDuration = 0.14f;

    /// <summary>
    /// The last row index that adds to the slide-in stagger: later rows move with it. A row's progress is the open progress x 1.45 less 0.08 per
    /// index, so past index 5 it would still be short of 1 when the opening ends and the row would stay faded and shifted left.
    /// </summary>
    const int LastStaggeredRow = 5;

    /// <summary>
    /// Open animation progress (<c>0..1</c>).
    /// </summary>
    float _openProgress;

    /// <summary>
    /// Whether the context menu was open last frame (for open sound &amp; animation reset).
    /// </summary>
    bool _wasOpen;

    /// <summary>
    /// Last context target title caption (resets animation if the target changes while held).
    /// </summary>
    string? _lastTitle;

    /// <summary>
    /// Last hovered verb control name (plays subtle hover tick when moving between verbs).
    /// </summary>
    string? _lastHoveredVerb;

    #endregion

    #region Identification & Drawing

    /// <summary>
    /// Returns whether <paramref name="c"/> is a context menu control rendered natively by this class in Meitou UI mode.
    /// </summary>
    public static bool HandlesControl(UiControl c) => c.Name.StartsWith("context-", StringComparison.Ordinal);

    /// <summary>
    /// Draws any open context menu panels from <paramref name="controls"/> onto <paramref name="canvas"/>; returns <see langword="true"/> when
    /// drawn.
    /// </summary>
    public bool Draw(KitCanvas canvas, PlayerInterface player, IReadOnlyList<UiControl> controls, float baseScale)
    {
        bool open = player.UiVisible && player.ContextMenuWindow.ContextMenuOpen;
        if (!open)
        {
            _wasOpen = false;
            _openProgress = 0f;
            _lastTitle = null;
            _lastHoveredVerb = null;
            return false;
        }

        string? curTitle = FindTitle(controls, "context-");
        if (!_wasOpen || curTitle != _lastTitle)
        {
            _wasOpen = true;
            _lastTitle = curTitle;
            _openProgress = 0f;
            _lastHoveredVerb = null;
            player.InterfaceSounds.Sound("General_Click");
        }

        _openProgress = canvas.Motion.Advance(_openProgress, OpenDuration);
        float ease = 1f - MathF.Pow(1f - _openProgress, 3f);

        float prevScale = canvas.Scale;
        canvas.Scale = baseScale;
        var ptr = player.Mouse;
        string? hoveredNow = null;
        bool drew = false;

        drew |= DrawPanel(canvas, controls, "context-", ptr, ease, baseScale, ref hoveredNow);
        drew |= DrawPanel(canvas, controls, "context-beside-", ptr, ease, baseScale, ref hoveredNow);

        if (hoveredNow != _lastHoveredVerb)
        {
            if (hoveredNow is not null) player.InterfaceSounds.Sound("Hover");
            _lastHoveredVerb = hoveredNow;
        }

        canvas.Scale = prevScale;
        return drew;
    }

    /// <summary>
    /// Draws one context menu panel (<paramref name="prefix"/> is <c>"context-"</c> or <c>"context-beside-"</c>) with pop-in plate animation and
    /// staggered verb row slide-in.
    /// </summary>
    bool DrawPanel(KitCanvas canvas, IReadOnlyList<UiControl> controls, string prefix, Vector2 ptr, float plateEase, float s,
        ref string? hoveredNow)
    {
        UiControl? panel = null;
        UiControl? title = null;
        for (int i = 0; i < controls.Count; i++)
        {
            var c = controls[i];
            if (c.Name == prefix + "menu") panel = c;
            else if (c.Name == prefix + "title") title = c;
        }

        if (panel is null) return false;

        float popY = (1f - plateEase) * 14f * s;
        canvas.Renderer.PushOpacity(plateEase);
        canvas.Renderer.PushOffset(new Vector2(0f, popY));

        var winR = panel.Bounds;
        canvas.Input.Cover(winR, PointerSurface.Faithful);
        canvas.Plate(winR, 6f, tileOffset: new Vector2(winR.X * 0.2f, winR.Y * 0.2f));

        // Folded worn-parchment target-name header at top of context plate.
        if (title is not null)
        {
            float pad = 4f * s;
            var headR = new UiRect(winR.X + pad, winR.Y + pad, MathF.Max(20f, winR.Width - pad * 2f), MathF.Max(20f * s, title.Bounds.Height - pad));
            canvas.PaperCard(headR, 3f, dropShadow: false);
            float px = Math.Clamp(headR.Height * 0.46f, 11.5f * s, 14f * s);
            string fitted = canvas.Renderer.FitText(title.Caption, MathF.Max(16f, headR.Width - 12f * s), px, 0.4f * s, uppercase: true);
            canvas.DrawCenteredText(fitted, headR, px, canvas.Tokens.Secondary, 0.4f * s);
        }

        string verbPrefix = prefix + "verb-";
        string chancePrefix = prefix + "chance-";
        string sepName = prefix + "sep";
        int verbIndex = 0;

        for (int i = 0; i < controls.Count; i++)
        {
            var c = controls[i];
            if (c.Name == sepName)
            {
                canvas.Rule(c.Bounds.X, c.Bounds.Y, c.Bounds.Width);
            }
            else if (c.Name.StartsWith(verbPrefix, StringComparison.Ordinal))
            {
                if (DrawVerbButton(canvas, c, ptr, verbIndex++, s)) hoveredNow = c.Name;
            }
            else if (c.Name.StartsWith(chancePrefix, StringComparison.Ordinal))
            {
                var boxR = new UiRect(c.Bounds.X + 2f * s, c.Bounds.Y + 1f, MathF.Max(14f, c.Bounds.Width - 5f * s), c.Bounds.Height - 2f);
                MeitouPanelHelpers.DrawWarmWell(canvas, boxR, 3f);
                float px = Math.Clamp(boxR.Height * 0.42f, 10.5f * s, 12.5f * s);
                canvas.DrawCenteredText(c.Caption, boxR, px, c.TextColour ?? canvas.Tokens.Main);
            }
        }

        canvas.Renderer.PopOffset();
        canvas.Renderer.PopOpacity();
        return true;
    }

    /// <summary>
    /// Draws one verb button row with staggered slide-in (and the blue admin highlight when <see cref="ContextMenuWindow.AdminHighlightProperty"/>
    /// is set); returns whether the pointer hovers it.
    /// </summary>
    bool DrawVerbButton(KitCanvas canvas, UiControl c, Vector2 ptr, int verbIndex, float s)
    {
        var atlas = canvas.Renderer.Atlas;
        float rowT = Math.Clamp((_openProgress * 1.45f) - Math.Min(verbIndex, LastStaggeredRow) * 0.08f, 0f, 1f);
        float rowEase = 1f - MathF.Pow(1f - rowT, 3f);
        bool hov = c.Bounds.Contains(ptr.X, ptr.Y);
        float slideX = (1f - rowEase) * -12f * s;
        var btnR = c.Bounds with { X = c.Bounds.X + slideX };
        canvas.Renderer.PushOpacity(rowEase);

        bool admin = c.Properties.ContainsKey(ContextMenuWindow.AdminHighlightProperty);
        float rad = 3f * s;
        float bright = hov ? 0.96f : 0.78f;
        var tint = admin
            ? hov ? new Vector4(0.68f, 0.84f, 1.0f, 1f) : new Vector4(0.52f, 0.70f, 0.92f, 1f)
            : new Vector4(bright, bright, bright, 1f);
        var rim = admin
            ? new Vector4(0.38f, 0.66f, 1f, hov ? 0.95f : 0.72f)
            : hov ? canvas.Tokens.BrassLight with { W = 0.72f } : canvas.Tokens.Main with { W = 0.20f };

        if (atlas.HasAtlas && atlas.ButtonRaised.Valid)
        {
            canvas.Renderer.NineSlice(atlas.ButtonRaised, btnR, 5f * s, 5f * s, rad, tint, rim, 1f, hov ? 0.14f : 0.06f);
            if (admin) canvas.Renderer.Rect(btnR, new Vector4(0.20f, 0.44f, 0.85f, hov ? 0.28f : 0.16f), rad);
        }
        else
        {
            var fill = admin
                ? hov ? new Vector4(0.16f, 0.32f, 0.56f, 0.96f) : new Vector4(0.11f, 0.22f, 0.40f, 0.94f)
                : hov ? UiTokens.Rgba(44, 37, 30, 0.95f) : canvas.Tokens.Plate;
            canvas.Renderer.Rect(btnR, fill, rad, rim, 1f);
        }

        var baseInk = c.TextColour ?? canvas.Tokens.Main;
        bool dimmed = baseInk.X < 0.6f && baseInk.Y < 0.6f && baseInk.Z < 0.6f;
        var ink = admin
            ? hov ? new Vector4(0.84f, 0.94f, 1f, 1f) : baseInk
            : hov && !dimmed ? canvas.Tokens.PaperLight : baseInk;
        float px = Math.Clamp(btnR.Height * 0.46f, 11.5f * s, 13.5f * s);
        string fitted = canvas.Renderer.FitText(c.Caption, MathF.Max(14f, btnR.Width - 12f * s), px);
        canvas.DrawCenteredText(fitted, btnR, px, ink);

        canvas.Renderer.PopOpacity();
        return hov;
    }

    /// <summary>
    /// Finds the target title caption for <paramref name="prefix"/>.
    /// </summary>
    static string? FindTitle(IReadOnlyList<UiControl> controls, string prefix)
    {
        string target = prefix + "title";
        for (int i = 0; i < controls.Count; i++)
            if (controls[i].Name == target) return controls[i].Caption;
        return null;
    }

    #endregion
}
