using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Ui.Kit;
using Meitou.Game.Rendering.Ui;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Native Meitou UI renderer for the remaining MyGUI-driven windows (<c>tutorials</c>, <c>feedback</c>, <c>character-trade</c>,
/// <c>leveleditor</c>) and HUD overlays (left-edge tutorial hint strip and top-right <c>FEEDBACK</c> button).
/// Renders directly from the arranged controls so every slider, morph, list, text edit, dropdown, and shortcut stays 100% intact while using
/// unified Meitou rust plates, folded worn-parchment headers, weathered dark iron wells, forged buttons, and Kenshi tickboxes.
/// </summary>
internal sealed class MeitouMyGuiScreens
{
    #region Fields & Identification

    /// <summary>
    /// Per-screen open animation progress (<c>0..1</c>) for smooth pop-in/slide-in transitions.
    /// </summary>
    readonly Dictionary<string, float> _screenVis = new(StringComparer.Ordinal);

    /// <summary>
    /// Per-pill slide-in animation progress (<c>0..1</c>) for left-edge tutorial hints.
    /// </summary>
    readonly Dictionary<string, float> _pillVis = new(StringComparer.Ordinal);

    /// <summary>
    /// Reusable set of active screen/pill keys seen this frame for pruning closed entries.
    /// </summary>
    readonly HashSet<string> _seen = new(StringComparer.Ordinal);

    /// <summary>
    /// The control painter that records the edit boxes drawn here for click-to-caret and draws their caret and selection.
    /// </summary>
    readonly MeitouControlPainter _painter;

    /// <summary>
    /// A renderer whose edit boxes go through <paramref name="painter"/>.
    /// </summary>
    public MeitouMyGuiScreens(MeitouControlPainter painter) => _painter = painter;

    /// <summary>
    /// Returns whether <paramref name="screenId"/> is rendered natively by this class in Meitou UI mode.
    /// </summary>
    public static bool HandlesScreen(string screenId) => screenId is "tutorials" or "feedback" or "leveleditor"
        || screenId == TradeWindows.CharacterTradeScreen
        || screenId == DevTools.DebugCharactersLayout.Screen
        || screenId == DevTools.DebugItemsLayout.Screen
        || screenId == DevTools.DebugSpawnLayout.Screen
        || screenId == DevTools.DebugResearchLayout.Screen
        || screenId == Editor.LevelTransformWindow.Screen
        || screenId == Editor.LevelRecordWindow.Screen
        || screenId == Editor.LevelFogWindow.Screen;

    /// <summary>
    /// Returns whether a non-screen overlay <paramref name="c"/> (left-edge tutorial strip or top-right Feedback button) is rendered natively by
    /// this class in Meitou UI mode.
    /// </summary>
    public static bool HandlesOverlayControl(UiControl c) => c.Name == FeedbackPanel.FeedbackButton || IsTutorialOverlay(c);

    /// <summary>
    /// Whether <paramref name="c"/> belongs to the tutorial hint strip or popup (<see cref="DrawOverlays"/>).
    /// </summary>
    static bool IsTutorialOverlay(UiControl c) =>
        c.Name.StartsWith("tutorial-", StringComparison.Ordinal)
        || c.Name.StartsWith("Tutorial", StringComparison.Ordinal);

    #endregion

    #region Entry Points

    /// <summary>
    /// Draws the left-edge tutorial hint strip and floating tutorial popup (<c>tutorial-window-*</c>) from <paramref name="controls"/> onto
    /// <paramref name="canvas"/> with smooth slide-in and pop-in animations. The <c>FEEDBACK</c> button is <see cref="DrawFeedbackButton"/>'s.
    /// </summary>
    public bool DrawOverlays(KitCanvas canvas, PlayerInterface player, IReadOnlyList<UiControl> controls, float baseScale)
    {
        if (!player.UiVisible || player.TitleOpen || player.HideHudForSettings)
        {
            _pillVis.Clear();
            _screenVis.Remove("tutorial-popup");
            return false;
        }

        float prevScale = canvas.Scale;
        canvas.Scale = baseScale;
        var ptr = player.Mouse;
        bool mouseDown = canvas.Input.LeftDown;
        bool drew = false;
        List<UiControl>? tutorialPopup = null;
        _seen.Clear();

        for (int i = 0; i < controls.Count; i++)
        {
            var c = controls[i];
            if (!IsTutorialOverlay(c) || MeitouPanelHelpers.TooSmall(c)) continue;

            if (c.Name.StartsWith("tutorial-window-", StringComparison.Ordinal))
            {
                tutorialPopup ??= [];
                tutorialPopup.Add(c);
                continue;
            }

            canvas.Input.CoverWith(c);
            if (c.Name == "tutorial-highlight" || (c.Type == "Widget" && c.Background.W > 0.01f && c.Background.X > 0.7f && c.Background.Y > 0.7f))
            {
                // Preserve the pulsing tutorial highlight box with restrained brass tint.
                var tint = new Vector4(canvas.Tokens.BrassLight.X, canvas.Tokens.BrassLight.Y, canvas.Tokens.BrassLight.Z, MathF.Min(c.Background.W, 0.28f));
                canvas.Renderer.Rect(c.Bounds, tint, 4f * baseScale, canvas.Tokens.BrassLight with { W = 0.65f }, 1.5f);
                drew = true;
            }
            else if (c.Type == "Button")
            {
                string pillKey = PillKeyOf(c.Name);
                _seen.Add(pillKey);
                float pVis = canvas.Motion.Advance(_pillVis.GetValueOrDefault(pillKey), 0.18f);
                _pillVis[pillKey] = pVis;
                float pEase = 1f - MathF.Pow(1f - pVis, 3f);

                canvas.Renderer.PushOpacity(pEase);
                canvas.Renderer.PushOffset(new Vector2(-(1f - pEase) * 44f * baseScale, 0f));

                bool isDismiss = c.Caption == "X" || c.Action.StartsWith("tutorial-dismiss", StringComparison.Ordinal)
                    || c.Name.Contains("Close", StringComparison.OrdinalIgnoreCase);
                bool isHintRow = c.Action.StartsWith("tutorial-open", StringComparison.Ordinal) || (!isDismiss && c.Bounds.Width > 60f);
                if (isHintRow)
                    DrawTutorialPill(canvas, c, ptr, baseScale);
                else
                    DrawForgedButton(canvas, c, ptr, mouseDown, primary: false, danger: isDismiss, baseScale);

                canvas.Renderer.PopOffset();
                canvas.Renderer.PopOpacity();
                drew = true;
            }
            else if (c.Type == "TextBox" && !string.IsNullOrEmpty(c.Caption))
            {
                DrawControlText(canvas, c, onPaper: false, baseScale);
                drew = true;
            }
        }

        PruneMissing(_pillVis, _seen);

        if (tutorialPopup is { Count: > 0 })
        {
            bool justOpened = !_screenVis.ContainsKey("tutorial-popup");
            if (justOpened) player.InterfaceSounds.Sound("General_Click");
            float tVis = canvas.Motion.Advance(_screenVis.GetValueOrDefault("tutorial-popup"), 0.16f);
            _screenVis["tutorial-popup"] = tVis;
            float tEase = 1f - MathF.Pow(1f - tVis, 3f);

            canvas.Renderer.PushOpacity(tEase);
            canvas.Renderer.PushOffset(new Vector2(-(1f - tEase) * 20f * baseScale, 0f));
            DrawScreen(canvas, player, "tutorials", tutorialPopup, ptr, mouseDown, baseScale);
            canvas.Renderer.PopOffset();
            canvas.Renderer.PopOpacity();
            drew = true;
        }
        else
        {
            _screenVis.Remove("tutorial-popup");
        }

        canvas.Scale = prevScale;
        return drew;
    }

    /// <summary>
    /// Draws the top-right <c>FEEDBACK</c> button (<see cref="FeedbackPanel.AddFeedbackButton"/>) from <paramref name="controls"/>: the last of the
    /// frontend layer, over the HUD, the title menu, the Esc menu and every dialog, wherever the classic screens show it (the Graphics settings'
    /// hidden HUD included), as its press is taken before anything else; returns whether it was drawn.
    /// </summary>
    public bool DrawFeedbackButton(KitCanvas canvas, PlayerInterface player, IReadOnlyList<UiControl> controls, float baseScale)
    {
        if (!player.UiVisible) return false;

        // The frame adds the button among its last controls (PlayerInterface.AddFrameControls), so look from the end.
        for (int i = controls.Count - 1; i >= 0; i--)
        {
            var c = controls[i];
            if (c.Name != FeedbackPanel.FeedbackButton || MeitouPanelHelpers.TooSmall(c)) continue;

            float prevScale = canvas.Scale;
            canvas.Scale = baseScale;
            canvas.Input.CoverWith(c);
            DrawForgedButton(canvas, c, player.Mouse, canvas.Input.LeftDown, primary: false, danger: false, baseScale);
            canvas.Scale = prevScale;
            return true;
        }
        return false;
    }

    /// <summary>
    /// Draws all open non-modal skinned screens (<c>tutorials</c>, <c>character-trade</c>, <c>leveleditor</c>) or modal skinned screens
    /// (<c>file</c>, <c>feedback</c>) from <see cref="MyGuiScreenHost.LastFrame"/> with smooth pop-in animations.
    /// </summary>
    public bool DrawScreens(KitCanvas canvas, PlayerInterface player, bool modalPass, float baseScale)
    {
        if (!player.UiVisible || player.HideHudForSettings) return false;

        var frames = player.FaithfulScreens.LastFrame;
        float prevScale = canvas.Scale;
        canvas.Scale = baseScale;
        var ptr = player.Mouse;
        bool mouseDown = canvas.Input.LeftDown;
        bool drewAny = false;
        _seen.Clear();

        for (int i = 0; i < frames.Count; i++)
        {
            var frame = frames[i];
            if (!HandlesScreen(frame.Id) || frame.Controls.Count == 0 || player.FeedbackPanel.HiddenInShot(frame.Id)) continue;
            bool isModal = player.FaithfulScreens.IsModal(frame.Id);
            if (isModal != modalPass) continue;

            _seen.Add(frame.Id);
            float vis = canvas.Motion.Advance(_screenVis.GetValueOrDefault(frame.Id), 0.16f);
            _screenVis[frame.Id] = vis;
            float ease = 1f - MathF.Pow(1f - vis, 3f);

            canvas.Renderer.PushOpacity(ease);
            canvas.Renderer.PushOffset(new Vector2(0f, (1f - ease) * 16f * baseScale));
            DrawScreen(canvas, player, frame.Id, frame.Controls, ptr, mouseDown, baseScale);
            canvas.Renderer.PopOffset();
            canvas.Renderer.PopOpacity();
            drewAny = true;
        }

        // Prune any closed screens belonging to this pass.
        foreach (string key in _screenVis.Keys.ToArray())
        {
            if (key == "tutorial-popup" || _seen.Contains(key)) continue;
            if (player.FaithfulScreens.IsModal(key) == modalPass) _screenVis.Remove(key);
        }

        canvas.Scale = prevScale;
        return drewAny;
    }

    /// <summary>
    /// Groups a tutorial pill's NameButton and CloseButton under a single animation key.
    /// </summary>
    static string PillKeyOf(string name)
    {
        int dash = name.LastIndexOf('-');
        return dash > 0 ? name[..dash] : name;
    }

    /// <summary>
    /// Removes entries from <paramref name="map"/> not present in <paramref name="active"/>.
    /// </summary>
    static void PruneMissing(Dictionary<string, float> map, HashSet<string> active)
    {
        if (map.Count == active.Count) return;
        foreach (string key in map.Keys.ToArray())
            if (!active.Contains(key)) map.Remove(key);
    }

    #endregion

    #region Screen Rendering

    /// <summary>
    /// Renders one arranged MyGUI screen onto <paramref name="canvas"/> using unified Meitou rust plates, folded parchment headers, dark iron
    /// wells, forged buttons, Kenshi tickboxes, and forged sliders.
    /// </summary>
    void DrawScreen(KitCanvas canvas, PlayerInterface player, string screenId, IReadOnlyList<UiControl> controls, Vector2 ptr,
        bool mouseDown, float s)
    {
        canvas.Input.CoverWith(controls);
        var textures = player.UiTextures;
        var windowHeaders = new HashSet<UiControl>();
        var windowHeaderRects = new List<UiRect>();

        // Pass 1: Draw Window roots as unified rust plates with folded parchment title headers.
        for (int i = 0; i < controls.Count; i++)
        {
            var c = controls[i];
            if (c.Type != "Window" || c.Bounds.Width <= 1f || c.Bounds.Height <= 1f) continue;

            var winR = c.Bounds;
            var captionCtrl = FindCaptionFor(controls, i);
            float captionH = captionCtrl is not null && captionCtrl.Bounds.Height > 8f ? captionCtrl.Bounds.Height : 30f * s;
            float inset = 5f * s;
            var headR = new UiRect(winR.X + inset, winR.Y + inset, MathF.Max(20f, winR.Width - inset * 2f), MathF.Max(22f * s, captionH - inset));

            canvas.Plate(winR, 6f, tileOffset: new Vector2(winR.X * 0.2f, winR.Y * 0.2f));
            canvas.PaperCard(headR, 3f, dropShadow: false);
            windowHeaderRects.Add(headR);

            string rawTitle = !string.IsNullOrEmpty(captionCtrl?.Caption) ? captionCtrl.Caption : c.Caption;
            if (!string.IsNullOrEmpty(rawTitle))
            {
                float px = Math.Clamp(headR.Height * 0.46f, 12f * s, 15.5f * s);
                string title = canvas.Renderer.FitText(rawTitle, MathF.Max(20f, headR.Width - 42f * s), px, 0.5f * s, uppercase: true);
                float ty = headR.Y + (headR.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
                canvas.Renderer.DrawText(title, headR.X + 10f * s, ty, px, canvas.Tokens.Secondary, 0.5f * s);
            }

            if (captionCtrl is not null) windowHeaders.Add(captionCtrl);
        }

        // Pass 2: Draw all inner controls in exact order. A scroll bar's parts follow it, so the last bar seen owns them and says which way they run.
        UiControl? scrollBar = null;
        for (int i = 0; i < controls.Count; i++)
        {
            var c = controls[i];
            if (c.Type == "ScrollBar") scrollBar = c;
            if (c.Type == "Window" || windowHeaders.Contains(c)) continue;
            if (MeitouPanelHelpers.TooSmall(c)) continue;
            if (MeitouPanelHelpers.ClippedAway(c)) continue;

            if (IsHiddenChrome(c))
            {
                if (UiPainter.IsEditCaption(c))
                    DrawEditText(canvas, c, s);
                else if (!string.IsNullOrWhiteSpace(c.Caption) && c.Properties.GetValueOrDefault("TemplatePart") == "Client")
                    DrawControlText(canvas, c, onPaper: false, s);
                continue;
            }

            if (c.Type == "Widget" && OverlapsWindowHeader(c.Bounds, windowHeaderRects)) continue;

            bool pushedClip = false;
            if (c.Clip is { } clip)
            {
                canvas.Renderer.PushClip(clip);
                pushedClip = true;
            }

            if (c.Action.StartsWith("mygui:close", StringComparison.Ordinal))
            {
                DrawCloseButton(canvas, c.Bounds, c.Bounds.Contains(ptr.X, ptr.Y), s);
            }
            else if (IsTickBox(c))
            {
                DrawTickBoxControl(canvas, c, ptr, s);
            }
            else if (IsSliderPart(c))
            {
                DrawHorizontalSliderPart(canvas, c, ptr, s);
            }
            else if (IsScrollPart(c) && IsPartOf(c, scrollBar))
            {
                // Before the slider checks: Kenshi_ScrollBar's thumb is a Kenshi_SliderButtonSkin button.
                DrawScrollPart(canvas, c, ptr, s, scrollBar?.Properties.GetValueOrDefault("BarVertical") == "false");
            }
            else if (IsSliderTrack(c))
            {
                DrawSliderTrack(canvas, c);
            }
            else if (IsSliderThumb(c))
            {
                DrawSliderThumb(canvas, c, ptr);
            }
            else if (IsScrollPart(c))
            {
                DrawScrollPart(canvas, c, ptr, s, horizontal: false);
            }
            else if (c.Type == "ImageBox")
            {
                // The screens' controls as arranged: a portrait's cell is given after (RecordPortraits.Resolve).
                DrawImageControl(canvas, player, textures, player.RecordPortraits.Shown(c), s);
            }
            else if (c.Type == "Button")
            {
                bool primary = IsPrimaryAction(screenId, c);
                bool danger = c.Name.Contains("Cancel", StringComparison.OrdinalIgnoreCase)
                    || c.Name.Contains("Delete", StringComparison.OrdinalIgnoreCase);
                DrawForgedButton(canvas, c, ptr, mouseDown, primary, danger, s);
            }
            else if (c.Type is "EditBox" or "ComboBox" or "ListBox" or "ScrollView")
            {
                DrawWellControl(canvas, c, ptr, s);
            }
            else if (c.Type == "TabControl")
            {
                MeitouPanelHelpers.DrawWarmWell(canvas, c.Bounds, 4f);
            }
            else if (c.Type == "Widget" && IsPanelWell(c))
            {
                if (c.Skin.Contains("floating", StringComparison.OrdinalIgnoreCase) || c.Skin.Contains("panel", StringComparison.OrdinalIgnoreCase))
                    canvas.Plate(c.Bounds, 5f, tileOffset: new Vector2(c.Bounds.X * 0.2f, c.Bounds.Y * 0.2f));
                else
                    MeitouPanelHelpers.DrawWarmWell(canvas, c.Bounds, 4f);
            }
            else if (c.Type == "Widget" && c.Background.W > 0.01f && string.IsNullOrEmpty(c.Skin))
            {
                // Colour swatches (e.g. hair/skin colour bars in Character Editor) and solid accents.
                canvas.Renderer.Rect(c.Bounds, c.Background, 2f * s);
            }
            else if (c.Type == "TextBox" && !string.IsNullOrEmpty(c.Caption))
            {
                DrawControlText(canvas, c, onPaper: false, s);
            }

            if (pushedClip) canvas.Renderer.PopClip();
        }
    }

    #endregion

    #region Control Primitives

    /// <summary>
    /// Draws a sleek left-edge tutorial hint pill in weathered dark rust/iron with subtle brass flash on new hints.
    /// </summary>
    static void DrawTutorialPill(KitCanvas canvas, UiControl c, Vector2 ptr, float s)
    {
        bool hov = c.Bounds.Contains(ptr.X, ptr.Y);
        bool flash = c.Background.W > 0.2f && c.Background.X > 0.5f;
        var bg = flash
            ? UiTokens.Rgba(78, 66, 46, 0.92f)
            : hov ? UiTokens.Rgba(44, 37, 31, 0.94f) : UiTokens.Rgba(24, 20, 17, 0.90f);
        var rim = flash || hov ? canvas.Tokens.BrassLight with { W = 0.72f } : canvas.Tokens.PlateRim;
        canvas.Renderer.Rect(c.Bounds, bg, 3f * s, rim, 1f);

        float px = Math.Clamp(c.Bounds.Height * 0.46f, 10.5f * s, 12.5f * s);
        string fitted = canvas.Renderer.FitText(c.Caption, MathF.Max(16f, c.Bounds.Width - 12f * s), px);
        float ty = c.Bounds.Y + (c.Bounds.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        canvas.Renderer.DrawText(fitted, c.Bounds.X + 7f * s, ty, px, flash || hov ? canvas.Tokens.PaperLight : canvas.Tokens.Main);
    }

    /// <summary>
    /// Draws a forged button (or worn-parchment primary action button when <paramref name="primary"/> is true).
    /// </summary>
    static void DrawForgedButton(KitCanvas canvas, UiControl c, Vector2 ptr, bool mouseDown, bool primary, bool danger, float s)
    {
        bool enabled = c.Enabled;
        bool hov = enabled && c.Bounds.Contains(ptr.X, ptr.Y);
        bool pressed = hov && mouseDown;
        bool selected = c.Properties.GetValueOrDefault("StateSelected") == "true" || c.Properties.GetValueOrDefault("Checked") == "true";

        if (primary && enabled)
        {
            var drawR = pressed ? c.Bounds with { Y = c.Bounds.Y + 1f } : c.Bounds;
            canvas.PaperCard(drawR, 4f, brightness: pressed ? 0.94f : hov ? 1.08f : 1.00f, dropShadow: false);
            float ppx = Math.Clamp(drawR.Height * 0.44f, 11f * s, 14f * s);
            string pfit = canvas.Renderer.FitText(c.Caption, MathF.Max(12f, drawR.Width - 10f * s), ppx, 0.5f * s, uppercase: true);
            canvas.DrawCenteredText(pfit, drawR, ppx, canvas.Tokens.Secondary, 0.5f * s);
            return;
        }

        float rad = 3f * s;
        float bright = !enabled ? 0.50f : pressed || selected ? 0.92f : hov ? 0.94f : 0.78f;
        var tint = danger && enabled
            ? new Vector4(bright * 1.08f, bright * 0.80f, bright * 0.78f, 1f)
            : new Vector4(bright, bright, bright, 1f);
        var rim = !enabled ? canvas.Tokens.PlateRimSoft
            : selected ? canvas.Tokens.BrassLight with { W = 0.75f }
            : danger && hov ? canvas.Tokens.BadBright with { W = 0.75f }
            : hov ? canvas.Tokens.PaperLight with { W = 0.36f } : canvas.Tokens.Main with { W = 0.20f };

        var atlas = canvas.Renderer.Atlas;
        var skin = pressed || selected ? atlas.ButtonPressed : atlas.ButtonRaised;
        if (atlas.HasAtlas && skin.Valid)
            canvas.Renderer.NineSlice(skin, c.Bounds, 5f * s, 5f * s, rad, tint, rim, 1f, pressed || selected ? 0f : 0.08f);
        else
            canvas.Renderer.Rect(c.Bounds, canvas.Tokens.Plate, rad, rim, 1f);

        if (string.IsNullOrEmpty(c.Caption)) return;

        var (plain, _) = MeitouPanelHelpers.StripMyGuiTags(c.Caption);
        float px = Math.Clamp(c.Bounds.Height * 0.44f, 10f * s, 13.5f * s);
        string fitted = canvas.Renderer.FitText(plain, MathF.Max(10f, c.Bounds.Width - 10f * s), px);
        var col = !enabled ? canvas.Tokens.Greyed
            : danger ? canvas.Tokens.BadBright
            : hov || selected ? canvas.Tokens.PaperLight : canvas.Tokens.Main;
        canvas.DrawCenteredText(fitted, c.Bounds, px, col);
    }

    /// <summary>
    /// Draws a compact forged close (<c>x</c>) caption button.
    /// </summary>
    static void DrawCloseButton(KitCanvas canvas, UiRect r, bool hov, float s)
    {
        float rad = 3f * s;
        float bright = hov ? 0.94f : 0.78f;
        var rim = hov ? canvas.Tokens.PaperLight with { W = 0.36f } : canvas.Tokens.Main with { W = 0.22f };
        var atlas = canvas.Renderer.Atlas;
        if (atlas.HasAtlas && atlas.ButtonRaised.Valid)
            canvas.Renderer.NineSlice(atlas.ButtonRaised, r, 5f * s, 5f * s, rad, new Vector4(bright, bright, bright, 1f), rim, 1f, 0.08f);
        else
            canvas.Renderer.Rect(r, canvas.Tokens.Plate, rad, rim, 1f);

        canvas.DrawCenteredText("x", r, Math.Clamp(r.Height * 0.50f, 10f * s, 12.5f * s), hov ? canvas.Tokens.PaperLight : canvas.Tokens.Main);
    }

    /// <summary>
    /// Draws a Kenshi tickbox control using <c>Kenshi_TickBoxSkin</c> sprites and optional caption beside it.
    /// </summary>
    static void DrawTickBoxControl(KitCanvas canvas, UiControl c, Vector2 ptr, float s)
    {
        bool ticked = c.Properties.GetValueOrDefault("StateSelected") == "true" || c.Properties.GetValueOrDefault("Checked") == "true";
        bool hov = c.Bounds.Contains(ptr.X, ptr.Y);
        float boxSz = MathF.Min(c.Bounds.Height, 22f * s);
        var boxR = new UiRect(c.Bounds.X, c.Bounds.Y + (c.Bounds.Height - boxSz) * 0.5f, boxSz, boxSz);

        var atlas = canvas.Renderer.Atlas;
        var region = ticked ? atlas.TickOn : atlas.TickOff;
        if (atlas.HasAtlas && region.Valid)
            canvas.Renderer.Sprite(region, boxR, hov ? new Vector4(1.12f, 1.12f, 1.12f, 1f) : Vector4.One);
        else
            canvas.Renderer.Rect(boxR, ticked ? canvas.Tokens.BrassLight : canvas.Tokens.WellFill, 3f * s, canvas.Tokens.PlateRim, 1f);

        if (!string.IsNullOrEmpty(c.Caption) && c.Bounds.Width > boxSz + 10f * s)
        {
            float px = 12f * s;
            float ty = c.Bounds.Y + (c.Bounds.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
            string fitted = canvas.Renderer.FitText(c.Caption, c.Bounds.Width - boxSz - 8f * s, px);
            canvas.Renderer.DrawText(fitted, boxR.X + boxSz + 6f * s, ty, px, hov || ticked ? canvas.Tokens.PaperLight : canvas.Tokens.Main);
        }
    }

    /// <summary>
    /// Draws a slider's track as the Meitou slider's groove (<see cref="SliderLook"/>); the knob is a control of its own.
    /// </summary>
    static void DrawSliderTrack(KitCanvas canvas, UiControl c) => canvas.SliderGroove(c.Bounds, 0f);

    /// <summary>
    /// Draws a slider's thumb as the Meitou slider's knob, centred on the control.
    /// </summary>
    static void DrawSliderThumb(KitCanvas canvas, UiControl c, Vector2 ptr) => canvas.SliderKnob(c.Bounds, 0.5f, c.Bounds.Contains(ptr.X, ptr.Y));

    /// <summary>
    /// Draws a weathered dark iron EditBox / ListBox / ScrollView well with text and optional caret.
    /// </summary>
    void DrawWellControl(KitCanvas canvas, UiControl c, Vector2 ptr, float s)
    {
        MeitouPanelHelpers.DrawWarmWell(canvas, c.Bounds, 4f);
        if (c.Properties.GetValueOrDefault("Focused") == "true")
            canvas.Renderer.Rect(c.Bounds, Vector4.Zero, 4f * s, canvas.Tokens.BrassLight with { W = 0.65f }, 1.2f);

        if (UiPainter.IsEditCaption(c))
            DrawEditText(canvas, c, s);
        else if (!string.IsNullOrEmpty(c.Caption))
            DrawControlText(canvas, c, onPaper: false, s);
        _ = ptr;
    }

    /// <summary>
    /// Draws an edit box's text (single-line or wrapped) and hands it to <see cref="MeitouControlPainter"/> for its caret, selection and
    /// click-to-caret.
    /// </summary>
    void DrawEditText(KitCanvas canvas, UiControl c, float s)
    {
        var (plain, inlineHex) = MeitouPanelHelpers.StripMyGuiTags(c.Caption);
        var colour = TextColour(canvas, c, onPaper: false, inlineHex);
        float px = TextPixels(c, s);
        float lineH = canvas.Renderer.LineHeight(px);

        if (IsWrapped(c, plain))
        {
            float padX = 6f * s, padY = 4f * s;
            float innerW = MathF.Max(16f, c.Bounds.Width - padX * 2f);
            float innerH = MathF.Max(1f, c.Bounds.Height - padY * 2f);
            var lines = UiPainter.IsTypedCaption(c) ? canvas.Renderer.WrapEditText(plain, innerW, px) : canvas.Renderer.WrapText(plain, innerW, px);
            float step = lineH + 1f;
            bool focused = c.Properties.GetValueOrDefault("Focused") == "true";
            int[][]? map = focused && lines.Count > 0 ? UiPainter.MapLineIndices(plain, lines) : null;
            float drawY = c.Bounds.Y + padY - WrappedEditScroll(c, plain, map, lines.Count, innerH, step);
            var wrappedOrigin = new Vector2(c.Bounds.X + padX, drawY);

            canvas.Renderer.PushClip(c.Bounds);
            _painter.PaintWrappedEditCaret(canvas.Renderer, c, plain, lines, c.Bounds, wrappedOrigin, px, lineH, step, colour,
                precomputedMap: map);
            for (int i = 0; i < lines.Count; i++)
                if (lines[i].Length > 0) canvas.Renderer.DrawText(lines[i], wrappedOrigin.X, drawY + i * step, px, colour);
            canvas.Renderer.PopClip();
            return;
        }

        var origin = new Vector2(EditTextLeft(canvas, c, plain, px, s), c.Bounds.Y + (c.Bounds.Height - lineH) * 0.5f);

        canvas.Renderer.PushClip(c.Bounds);
        _painter.PaintEditCaret(canvas.Renderer, c, plain, c.Bounds, origin, px, lineH, colour);
        canvas.Renderer.DrawText(plain, origin.X, origin.Y, px, colour);
        canvas.Renderer.PopClip();
    }

    /// <summary>
    /// Reads the non-negative <c>TextScroll</c> property from <paramref name="c"/> when present.
    /// </summary>
    static bool TryReadTextScroll(UiControl c, out float scroll)
    {
        if (c.Properties.TryGetValue("TextScroll", out string? scrollText)
            && float.TryParse(scrollText, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed))
        {
            scroll = MathF.Max(0f, parsed);
            return true;
        }

        scroll = 0f;
        return false;
    }

    /// <summary>
    /// Vertical scroll for a wrapped edit box of <paramref name="lineCount"/> lines: its bar's position (<c>TextScroll</c> of <c>TextScrollMax</c>, by
    /// its share of this text's own range, whose line step differs from the measured one) moved to the caret line while the box follows it
    /// (<see cref="MyGuiPresentation.FollowCaretProperty"/>); without a bar enough to keep the caret line in view when focused.
    /// </summary>
    static float WrappedEditScroll(UiControl c, string plain, int[][]? map, int lineCount, float innerH, float step)
    {
        bool barred = TryReadTextScroll(c, out float scroll);
        if (barred && float.TryParse(c.Properties.GetValueOrDefault("TextScrollMax"), NumberStyles.Float, CultureInfo.InvariantCulture, out float max)
            && max > 0f)
        {
            scroll = scroll / max * MathF.Max(0f, lineCount * step - innerH);
        }

        if (map is null || barred && c.Properties.GetValueOrDefault(MyGuiPresentation.FollowCaretProperty) != "true") return scroll;

        int caret = int.TryParse(c.Properties.GetValueOrDefault("CaretIndex"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v)
            ? Math.Clamp(v, 0, plain.Length)
            : plain.Length;
        var (caretLine, _) = UiPainter.IndexToLineCol(map, caret);
        return MyGuiPresentation.KeepInView(scroll, caretLine * step, step, innerH);
    }

    /// <summary>
    /// Where an edit box's one line of <paramref name="plain"/> text starts, by its <c>TextAlign</c>.
    /// </summary>
    static float EditTextLeft(KitCanvas canvas, UiControl c, string plain, float px, float s)
    {
        string align = c.Properties.GetValueOrDefault("TextAlign") ?? "Left VCenter";
        float padX = 6f * s;
        float width = canvas.Renderer.MeasureText(plain, px);
        if (align.Contains("Right", StringComparison.OrdinalIgnoreCase)) return c.Bounds.X + c.Bounds.Width - padX - width;
        if (align.Contains("Left", StringComparison.OrdinalIgnoreCase)) return c.Bounds.X + padX;

        return c.Bounds.X + (c.Bounds.Width - width) * 0.5f;
    }

    /// <summary>
    /// Draws a horizontal slider part (<c>FirstPart</c>, <c>SecondPart</c>, <c>Track</c>, <c>Start</c>, <c>End</c>) of MyGUI slider templates such
    /// as the Character Editor morph bars in the Meitou slider look: the groove filled left of the knob, the knob, the steppers.
    /// </summary>
    static void DrawHorizontalSliderPart(KitCanvas canvas, UiControl c, Vector2 ptr, float s)
    {
        string part = c.Properties.GetValueOrDefault("TemplatePart") ?? "";
        bool hov = c.Bounds.Contains(ptr.X, ptr.Y);
        if (IsPart(c, part, "FirstPart"))
        {
            canvas.SliderGroove(c.Bounds, 1f);
        }
        else if (IsPart(c, part, "SecondPart"))
        {
            canvas.SliderGroove(c.Bounds, 0f);
        }
        else if (IsPart(c, part, "Track"))
        {
            canvas.SliderKnob(c.Bounds, 0.5f, hov);
        }
        else if (IsPart(c, part, "start") || IsPart(c, part, "end"))
        {
            float sz = MathF.Min(MathF.Min(c.Bounds.Width, c.Bounds.Height), SliderLook.StepperSize * s);
            var btnR = new UiRect(c.Bounds.X + (c.Bounds.Width - sz) * 0.5f, c.Bounds.Y + (c.Bounds.Height - sz) * 0.5f, sz, sz);
            canvas.SliderStepperFace(btnR, IsPart(c, part, "start") ? "<" : ">", hov);
        }
    }

    /// <summary>
    /// Whether <paramref name="c"/> is the slider template part <paramref name="name"/> (by its template part, else by its name).
    /// </summary>
    static bool IsPart(UiControl c, string part, string name) =>
        string.Equals(part, name, StringComparison.OrdinalIgnoreCase) || c.Name.Contains("@" + name, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Draws a forged scrollbar track or thumb: a slim pill along the bar; a <paramref name="horizontal"/> one (a slider) as the Meitou slider.
    /// </summary>
    static void DrawScrollPart(KitCanvas canvas, UiControl c, Vector2 ptr, float s, bool horizontal)
    {
        string part = c.Properties.GetValueOrDefault("TemplatePart") ?? "";
        var b = c.Bounds;
        bool thumb = part == "Track" || c.Name.EndsWith("-thumb", StringComparison.Ordinal);
        bool track = part == "TrackPlace" || c.Name.EndsWith("-track", StringComparison.Ordinal);

        // A horizontal bar is a slider: the Meitou slider's knob and groove.
        if (horizontal)
        {
            if (thumb) canvas.SliderKnob(b, 0.5f, b.Contains(ptr.X, ptr.Y));
            else if (track) canvas.SliderGroove(b, 0f);
            return;
        }

        if (thumb)
        {
            bool hov = b.Contains(ptr.X, ptr.Y);
            var thumbR = Along(b, 7f * s, 14f);
            var col = hov ? canvas.Tokens.PaperLight with { W = 0.88f } : canvas.Tokens.BrassLight with { W = 0.62f };
            canvas.Renderer.Rect(thumbR, col, MathF.Min(thumbR.Width, thumbR.Height) * 0.5f);
        }
        else if (track)
        {
            var trackR = Along(b, 5f * s, 0f);
            canvas.Renderer.Rect(trackR, UiTokens.Rgba(8, 6, 5, 0.60f), MathF.Min(trackR.Width, trackR.Height) * 0.5f);
        }
    }

    /// <summary>
    /// A vertical bar part's pill: at most <paramref name="thickness"/> wide, centred, the part's height (at least <paramref name="minLength"/>).
    /// </summary>
    static UiRect Along(UiRect b, float thickness, float minLength)
    {
        float w = MathF.Max(3f, MathF.Min(b.Width - 2f, thickness));
        return new UiRect(b.X + (b.Width - w) * 0.5f, b.Y + 1f, w, MathF.Max(minLength, b.Height - 2f));
    }

    /// <summary>
    /// Draws an ImageBox texture (icons, previews, colour gradients) via <see cref="Rendering.Ui.UiTextureStore"/>.
    /// </summary>
    static void DrawImageControl(KitCanvas canvas, PlayerInterface player, Rendering.Ui.UiTextureStore? textures, UiControl c, float s)
    {
        if (textures is null) return;

        // A texture's ImageRect picks its part: a trade row's portrait is one cell of the portrait atlas.
        if (!string.IsNullOrEmpty(c.Properties.GetValueOrDefault("ImageTexture")))
        {
            MeitouControlPainter.PaintImage(canvas, player.UiResources, textures, c, c.Bounds, 2f * s);
        }
        else if (c.Properties.TryGetValue("ImageSet", out string? set)
            && c.Properties.TryGetValue("ImageGroup", out string? group)
            && c.Properties.TryGetValue("ImageName", out string? name)
            && textures.TryResolveImageSampled(player.UiResources, set, group, name) is { } img)
        {
            canvas.Renderer.Texture(img.Sampled, c.Bounds, img.Uv, Vector4.One, radius: 2f * s);
        }
    }

    /// <summary>
    /// How far wrapped non-edit text is scrolled up: the control's <c>TextScroll</c>, else 0.
    /// </summary>
    static float WrappedTextScroll(UiControl c) => TryReadTextScroll(c, out float scroll) ? scroll : 0f;

    /// <summary>
    /// Draws aligned single-line or wrapped text from a <see cref="UiControl"/>.
    /// </summary>
    static void DrawControlText(KitCanvas canvas, UiControl c, bool onPaper, float s)
    {
        var (plain, inlineHex) = MeitouPanelHelpers.StripMyGuiTags(c.Caption);
        if (string.IsNullOrWhiteSpace(plain)) return;

        var col = TextColour(canvas, c, onPaper, inlineHex);
        float px = TextPixels(c, s);
        float padX = 6f * s, padY = 4f * s;

        if (IsWrapped(c, plain))
        {
            float innerW = MathF.Max(16f, c.Bounds.Width - padX * 2f);
            float drawY = c.Bounds.Y + padY - WrappedTextScroll(c);

            canvas.Renderer.PushClip(c.Bounds);
            canvas.Renderer.DrawWrappedText(plain, c.Bounds.X + padX, drawY, innerW, px, col);
            canvas.Renderer.PopClip();
            return;
        }

        string align = c.Properties.GetValueOrDefault("TextAlign") ?? "Left VCenter";
        string fitted = canvas.Renderer.FitText(plain, MathF.Max(12f, c.Bounds.Width - padX * 2f), px);
        if (align.Contains("Center", StringComparison.OrdinalIgnoreCase) && !align.Contains("Left", StringComparison.OrdinalIgnoreCase))
            canvas.DrawCenteredText(fitted, c.Bounds, px, col);
        else if (align.Contains("Right", StringComparison.OrdinalIgnoreCase))
            canvas.DrawRightText(fitted, new UiRect(c.Bounds.X, c.Bounds.Y, c.Bounds.Width - padX, c.Bounds.Height), px, col);
        else
            canvas.Renderer.DrawText(fitted, c.Bounds.X + padX, c.Bounds.Y + (c.Bounds.Height - canvas.Renderer.LineHeight(px)) * 0.5f, px, col);
    }

    /// <summary>
    /// Whether <paramref name="c"/>'s text (<paramref name="plain"/>) is drawn wrapped over several lines.
    /// </summary>
    static bool IsWrapped(UiControl c, string plain) => c.Properties.GetValueOrDefault("WordWrap") == "true" || plain.Contains('\n');

    /// <summary>
    /// The pixel size of <paramref name="c"/>'s text at scale <paramref name="s"/>.
    /// </summary>
    static float TextPixels(UiControl c, float s) => Math.Clamp(12.5f * s * (c.TextScale is { } ts and > 0.01f ? ts : 1f), 10f * s, 16f * s);

    /// <summary>
    /// The ink of <paramref name="c"/>'s text: its inline colour (<paramref name="inlineHex"/>), else its <c>TextColour</c> property (the layout's
    /// or a binding's, as <see cref="MyGuiColours.Text"/> reads it for the classic painter), else its own, mapped onto parchment or a dark well.
    /// </summary>
    static Vector4 TextColour(KitCanvas canvas, UiControl c, bool onPaper, string? inlineHex)
    {
        string? colour = inlineHex ?? c.Properties.GetValueOrDefault("TextColour");
        if (onPaper) return MeitouPanelHelpers.PaperInkFor(canvas.Tokens, colour);
        if (colour is not null) return MeitouPanelHelpers.DarkInkFor(canvas.Tokens, colour);
        if (c.TextColour is not { } tc) return canvas.Tokens.Main;

        // Kenshi's parchment EditBoxes carry dark Secondary ink; lift dark ink onto warm off-white for dark iron wells.
        return MeitouPanelHelpers.LiftDarkInk(canvas.Tokens, tc);
    }

    #endregion

    #region Classifiers

    /// <summary>
    /// Finds the template <c>Caption</c> child control belonging to the Window at <paramref name="windowIdx"/>.
    /// </summary>
    static UiControl? FindCaptionFor(IReadOnlyList<UiControl> controls, int windowIdx)
    {
        for (int i = windowIdx + 1; i < controls.Count; i++)
        {
            if (controls[i].Type == "Window") break;
            if (controls[i].Properties.GetValueOrDefault("TemplatePart") == "Caption") return controls[i];
        }

        return null;
    }

    /// <summary>
    /// Whether <paramref name="c"/> is legacy MyGUI template chrome already replaced by the native rust frame.
    /// </summary>
    static bool IsHiddenChrome(UiControl c) =>
        c.Properties.GetValueOrDefault("TemplatePart") is "Client" or "Border" or "Top" or "Bottom" or "Left" or "Right" or "Caption"
            or "Main" or "Title" or "TitleBar"
        || c.Skin.Contains("WhiteSkin", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether <paramref name="r"/> substantially overlaps a Window's folded parchment header strip (e.g. a full-size backdrop Widget).
    /// </summary>
    static bool OverlapsWindowHeader(UiRect r, List<UiRect> headers)
    {
        for (int i = 0; i < headers.Count; i++)
        {
            var h = headers[i];
            if (r.X <= h.X + 4f && r.Y <= h.Y + 4f && r.X + r.Width >= h.X + h.Width - 4f && r.Y + r.Height >= h.Y + h.Height - 4f)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Whether <paramref name="c"/> is a sub-part of a horizontal MyGUI slider template (e.g. Character Editor morph sliders).
    /// </summary>
    static bool IsSliderPart(UiControl c) =>
        c.Name.Contains("@Slider#", StringComparison.OrdinalIgnoreCase)
        || c.Name.Contains("Slider@", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether <paramref name="c"/> is a MyGUI tickbox or checkbox control.
    /// </summary>
    static bool IsTickBox(UiControl c) =>
        c.Skin.Contains("TickBox", StringComparison.OrdinalIgnoreCase) || c.Skin.Contains("CheckBox", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether <paramref name="c"/> is a horizontal or vertical slider track.
    /// </summary>
    static bool IsSliderTrack(UiControl c) =>
        c.Properties.GetValueOrDefault("Slider") == "true" || c.Skin.Contains("SliderSkin", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether <paramref name="c"/> is a draggable slider thumb button.
    /// </summary>
    static bool IsSliderThumb(UiControl c) =>
        c.Skin.Contains("SliderButton", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether <paramref name="c"/> is the scroll bar itself or one of its template parts.
    /// </summary>
    static bool IsPartOf(UiControl c, UiControl? bar) =>
        bar is not null && (ReferenceEquals(c, bar) || c.Properties.GetValueOrDefault("TemplateOwner") == bar.Name);

    /// <summary>
    /// Whether <paramref name="c"/> is a scrollbar track, thumb, or stepper part.
    /// </summary>
    static bool IsScrollPart(UiControl c) =>
        c.Type == "ScrollBar" || c.Name.EndsWith("-track", StringComparison.Ordinal) || c.Name.EndsWith("-thumb", StringComparison.Ordinal)
        || c.Properties.GetValueOrDefault("TemplatePart") is "Track" or "TrackPlace" or "Start" or "End";

    /// <summary>
    /// Whether <paramref name="c"/> is a skinned sub-panel that should draw a recessed dark iron well.
    /// </summary>
    static bool IsPanelWell(UiControl c) =>
        !string.IsNullOrEmpty(c.Skin) && !c.Skin.Contains("Empty", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether <paramref name="c"/> is the focal primary confirmation button for <paramref name="screenId"/>.
    /// </summary>
    static bool IsPrimaryAction(string screenId, UiControl c) =>
        (screenId == "editor" && c.Name.Contains("confirm", StringComparison.OrdinalIgnoreCase))
        || (screenId == "feedback" && c.Name.Contains("send", StringComparison.OrdinalIgnoreCase));

    #endregion
}
