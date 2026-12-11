using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Data.World;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Ui;
using Meitou.Game.Ui.Kit;

namespace Meitou.Game.Settings;

/// <summary>
/// The settings window's drawing: its inks, text, surfaces, buttons and switches, the setting rows, the open list and the message box.
/// </summary>
sealed class SettingsCanvas(SettingsMenu menu)
{
    /// <summary>
    /// The kit's main ink.
    /// </summary>
    internal static readonly Vector4 MainInk = new(175 / 255f, 166 / 255f, 139 / 255f, 1);

    /// <summary>
    /// The kit's light ink (selected and hovered text, titles).
    /// </summary>
    internal static readonly Vector4 LightInk = new(217 / 255f, 206 / 255f, 184 / 255f, 1);

    /// <summary>
    /// The muted ink.
    /// </summary>
    internal static readonly Vector4 MutedInk = new(0.52f, 0.49f, 0.43f, 1);

    /// <summary>
    /// Readable label ink for nested child rows inside a feature card.
    /// </summary>
    static readonly Vector4 ChildInk = Vector4.Lerp(MainInk, LightInk, 0.45f);

    /// <summary>
    /// The faint warm tint filling a feature group's box (its header and its settings).
    /// </summary>
    static readonly Vector4 GroupTint = new(36 / 255f, 29 / 255f, 23 / 255f, 0.88f);

    /// <summary>
    /// The rim around a feature group's box, brighter than a standalone setting's card.
    /// </summary>
    static readonly Vector4 GroupRim = MainInk with { W = 0.30f };

    /// <summary>
    /// Clear, legible muted ink for one-line setting descriptions.
    /// </summary>
    static readonly Vector4 HintInk = new(0.62f, 0.59f, 0.53f, 1);

    /// <summary>
    /// Vertical breathing room inserted before each top-level feature card (except the first).
    /// </summary>
    const float FeatureGap = 3;

    /// <summary>
    /// Symmetric horizontal inner padding inside setting cards, the Look bar and the page title strip.
    /// </summary>
    internal const float CardPadX = 12;

    /// <summary>
    /// The brass ink (the Meitou mark).
    /// </summary>
    internal static readonly Vector4 Brass = new(196 / 255f, 160 / 255f, 98 / 255f, 1);

    /// <summary>
    /// Danger ink (crimson-rust accent for Exit game and High impact badges).
    /// </summary>
    internal static readonly Vector4 DangerInk = new(224 / 255f, 114 / 255f, 94 / 255f, 1);

    /// <summary>
    /// The Faithful mark's ink.
    /// </summary>
    static readonly Vector4 FaithfulInk = new(0.62f, 0.66f, 0.70f, 1);

    /// <summary>
    /// Measured text heights by text, width, size, viewport height, scale and language.
    /// </summary>
    readonly Dictionary<(string Text, int Width, int Size, int Height, int Scale, string Language), float> _textHeights = [];

    /// <summary>
    /// Measured unwrapped text widths by text, size, viewport height, scale and language.
    /// </summary>
    readonly Dictionary<(string Text, int Size, int Height, int Scale, string Language), float> _textWidths = [];

    /// <summary>
    /// The window's pixel height (part of the text height cache's key).
    /// </summary>
    internal int TextViewportHeight;

    /// <summary>
    /// The open list's anchor (the row's button).
    /// </summary>
    internal UiRect ChoiceAnchor;

    /// <summary>
    /// The list whose fade-in is running.
    /// </summary>
    internal SettingsMenu.Choice? AnimatedChoice;

    /// <summary>
    /// The list's fade-in progress (0..1).
    /// </summary>
    float _choiceProgress;

    /// <summary>
    /// A picture under an entry's row: 560 units wide, the luckyren Mode image's proportions, with 6 units above it.
    /// </summary>
    const float PictureWidth = 560, PictureHeight = 72, PictureGap = 6;

    /// <summary>
    /// The width of a row's tag ("Restart to apply").
    /// </summary>
    const float TagWidth = 112;

    /// <summary>
    /// The Meitou UI mode is on.
    /// </summary>
    internal bool Meitou => menu.Player.UiMode == UiMode.Meitou;

    /// <summary>
    /// The player's Meitou UI theme (the selected look's colours).
    /// </summary>
    UiTokens Tokens => SelectedLook.ThemeOf(menu.Player.HudComposer);

    /// <summary>
    /// The text ink on a selected choice: the theme's in the Meitou UI mode, the light ink on the game's pushed skin.
    /// </summary>
    Vector4 SelectedInk => Meitou ? Tokens.SelectedInk : LightInk;

    /// <summary>
    /// Whether the content column is in its narrow docked layout.
    /// </summary>
    bool Compact => menu.ContentWidth < 680;

    /// <summary>
    /// Logical width reserved for the right-hand control column inside a card.
    /// </summary>
    float ControlColumnWidth => Compact ? 224 : 340;

    /// <summary>
    /// Logical width available for the left-hand label, hint, impact and reset link inside a card.
    /// </summary>
    float LabelColumnWidth => Math.Max(180, menu.ContentWidth - CardPadX * 2 - ControlColumnWidth - (Compact ? 12 : 16));

    /// <summary>
    /// A rectangle in the window's logical space, in pixels.
    /// </summary>
    internal UiRect R(float x, float y, float w, float h) =>
        new(MathF.Round(menu.Bounds.X + x * menu.Scale), menu.Bounds.Y + y * menu.Scale, MathF.Round(w * menu.Scale), MathF.Round(h * menu.Scale));

    /// <summary>
    /// A rectangle positioned relative to the content column's left edge (<see cref="SettingsMenu.ContentLeft"/>).
    /// </summary>
    internal UiRect C(float dx, float y, float w, float h) => R(menu.ContentLeft + dx, y, w, h);

    /// <summary>
    /// A filled rectangle.
    /// </summary>
    internal void Rect(UiRect at, Vector4 colour, UiRect? clip = null) =>
        menu.Controls.Add(new("settings-fill", "Panel", at, "", "", "", true, new Dictionary<string, string>(), colour, Clip: clip, Pickable: false));

    /// <summary>
    /// A rim one pixel wide at the window's scale around <paramref name="at"/>; without its <paramref name="top"/> or <paramref name="bottom"/> edge
    /// where the box goes on in the row above or below.
    /// </summary>
    internal void Frame(UiRect at, Vector4 colour, UiRect? clip = null, bool top = true, bool bottom = true)
    {
        float line = MathF.Max(1, MathF.Round(menu.Scale));
        if (top) Rect(at with { Height = line }, colour, clip);
        if (bottom) Rect(at with { Y = at.Y + at.Height - line, Height = line }, colour, clip);
        Rect(at with { Width = line }, colour, clip);
        Rect(at with { X = at.X + at.Width - line, Width = line }, colour, clip);
    }

    /// <summary>
    /// Effective pixel size for a logical settings font <paramref name="size"/>.
    /// </summary>
    internal int FontPixels(float size) => (int)MathF.Round(size * menu.Scale);

    /// <summary>
    /// Effective text scale factor for a logical settings font <paramref name="size"/>.
    /// </summary>
    internal float FontTextScale(float size) => size * menu.Scale / 16;

    /// <summary>
    /// A text box in the standard font at <paramref name="size"/> units (translated unless <paramref name="translate"/> is false).
    /// </summary>
    internal void Text(string caption, UiRect at, float size = 16, Vector4? colour = null, string align = "Left VCenter", UiRect? clip = null,
        bool wrap = false, bool translate = true)
    {
        if (translate) caption = Loc.Tr(caption);
        var properties = new Dictionary<string, string>
        {
            ["TextAlign"] = align,
            ["FontName"] = "Kenshi_StandardFont",
            ["FontPixels"] = FontPixels(size).ToString(CultureInfo.InvariantCulture),
        };
        if (wrap) properties["WordWrap"] = "true";
        menu.Controls.Add(new("settings-text", "TextBox", at, caption, "", "", true, properties, Vector4.Zero, colour ?? MainInk, Clip: clip,
            Pickable: false, TextScale: FontTextScale(size)));
    }

    /// <summary>
    /// A surface: a window, paper or button, from the Meitou kit's textures, else the game's skins; a button sunken while
    /// <paramref name="pressed"/>. A selected choice draws <see cref="SelectedSurface"/> instead.
    /// </summary>
    internal void Surface(UiRect at, string kind, bool pressed = false, bool hover = false, UiRect? clip = null)
    {
        if (Meitou)
        {
            string texture = kind switch
            {
                "window" => "window",
                "primary" or "paper" => hover ? "paper-hover" : "paper",
                _ => pressed ? "button-selected" : hover ? "button-hover" : "button",
            };
            float margin = kind == "window" ? 16 * menu.Scale : 0;
            bool window = kind == "window";
            var properties = new Dictionary<string, string>
            {
                ["ImageTexture"] = SettingsMenuArt.SurfacePrefix + texture,
                ["ImageBorder"] = window ? SettingsMenuArt.WindowBorder.ToString(CultureInfo.InvariantCulture) : "12",
                ["ImageBorderScale"] = (window ? menu.Scale / SettingsMenuArt.WindowDensity : menu.Scale).ToString(CultureInfo.InvariantCulture),
            };
            menu.Controls.Add(new("settings-surface", "ImageBox",
                new(at.X - margin, at.Y - margin, at.Width + margin * 2, at.Height + margin * 2), "", "", "", true,
                properties, Vector4.Zero, Clip: clip, Pickable: false));
        }
        else
        {
            menu.Controls.Add(new("settings-surface", "Panel", at, "", "", SurfaceSkin(kind), true,
                new Dictionary<string, string> { ["State"] = pressed ? "pushed" : hover ? "highlighted" : "normal" },
                kind == "window" ? new(0.12f, 0.11f, 0.09f, 1) : Vector4.Zero, Clip: clip, Pickable: false));
        }
    }

    /// <summary>
    /// A selected choice's surface (an Off | On or Faithful | Meitou side, a list's option, a toggled button): in the Meitou UI mode every choice's
    /// one look (<see cref="SelectedLook"/>), in the Faithful one the game's pushed button skin.
    /// </summary>
    internal void SelectedSurface(UiRect at, UiRect? clip = null)
    {
        if (Meitou)
            SelectedLook.AddPanels(menu.Controls, at, Tokens, menu.Scale, clip);
        else
            Surface(at, "button", pressed: true, clip: clip);
    }

    /// <summary>
    /// The MyGUI skin of a surface kind: a window, paper or a button.
    /// </summary>
    static string SurfaceSkin(string kind) =>
        kind == "window" ? "Kenshi_GenericWindowSkin" : kind == "paper" ? "Kenshi_GenericTextBoxSkin" : "Kenshi_Button1Skin";

    /// <summary>
    /// A button with its hover fade and press offset; a hit is added when it is not clipped.
    /// </summary>
    internal void Button(string label, UiRect at, Action action, bool selected = false, bool primary = false, UiRect? clip = null,
        float textInset = 0, bool uppercase = false, string? prefix = null)
    {
        bool hovered = at.Contains(menu.Pointer.X, menu.Pointer.Y) && (clip is null || clip.Value.Contains(menu.Pointer.X, menu.Pointer.Y));
        float hover = menu.Motion.Hover(label, hovered);
        var drawn = at with { Y = at.Y + (hovered && menu.PointerDown ? menu.Scale : 0) };
        bool pressed = hovered && menu.PointerDown;
        string kind = primary ? "primary" : "button";
        if (selected)
        {
            SelectedSurface(drawn, clip);
        }
        else
        {
            Surface(drawn, kind, pressed, false, clip);
            if (hover > 0)
            {
                int first = menu.Controls.Count;
                Surface(drawn, kind, pressed, true, clip);
                menu.Motion.Opacity(first, hover);
            }
        }

        var ink = primary && Meitou ? PaperInk.On(menu.Player)
            : selected ? SelectedInk
            : Vector4.Lerp(MainInk, LightInk, hover);
        var textAt = new UiRect(drawn.X + 8 * menu.Scale, drawn.Y, drawn.Width - (16 + textInset) * menu.Scale, drawn.Height);
        string caption = uppercase ? Loc.Tr(label).ToUpperInvariant() : Loc.Tr(label);
        if (prefix is not null) caption = prefix + caption;
        Text(caption, textAt, primary ? 14 : 13, ink, "Center", clip, translate: false);
        if (clip is null || at.Intersect(clip.Value).Height >= at.Height - 1)
            menu.Hits.Add(new(at, action, Label: label));
    }

    /// <summary>
    /// A clean borderless sidebar navigation item with a subtle active wash and 2.5px brass left accent.
    /// </summary>
    internal void SidebarNavItem(string label, UiRect at, Action action, bool selected = false, string? badge = null, bool interactive = true)
    {
        bool hovered = interactive && at.Contains(menu.Pointer.X, menu.Pointer.Y);
        float hover = menu.Motion.Hover("nav:" + label, hovered);

        if (selected)
        {
            Rect(at, MainInk with { W = 0.14f });
        }
        else if (hover > 0.01f)
        {
            Rect(at, MainInk with { W = 0.06f * hover });
        }

        var ink = Vector4.Lerp(MainInk, LightInk, selected ? 1 : hover * 0.85f);
        string caption = Loc.Tr(label).ToUpperInvariant();
        float badgeRoom = badge is not null ? 24 * menu.Scale : 0;
        var textAt = new UiRect(at.X + 10 * menu.Scale, at.Y, at.Width - 16 * menu.Scale - badgeRoom, at.Height);
        Text(caption, textAt, 13, ink, "Left VCenter", translate: false);

        if (badge is not null)
        {
            var badgeAt = new UiRect(at.X + at.Width - 28 * menu.Scale, at.Y, 22 * menu.Scale, at.Height);
            Text(badge, badgeAt, 12, selected ? Brass : MutedInk, "Right VCenter", translate: false);
        }

        if (interactive) menu.Hits.Add(new(at, action, Label: label));
    }

    /// <summary>
    /// A prominent sidebar action button for the integrated Esc game menu (Save game, Load game, New game, Main menu, Exit game).
    /// </summary>
    internal void SidebarAction(string label, UiRect at, Action action, bool danger = false, bool interactive = true)
    {
        bool hovered = interactive && at.Contains(menu.Pointer.X, menu.Pointer.Y);
        float hover = menu.Motion.Hover("act:" + label, hovered);

        var wash = danger
            ? DangerInk with { W = 0.07f + 0.14f * hover }
            : MainInk with { W = 0.05f + 0.09f * hover };
        var border = danger
            ? DangerInk with { W = 0.22f + 0.34f * hover }
            : MainInk with { W = 0.14f + 0.24f * hover };
        Rect(at, wash);
        Frame(at, border);

        var ink = Vector4.Lerp(danger ? DangerInk : MainInk, LightInk, hover * 0.90f);
        var textAt = new UiRect(at.X + 12 * menu.Scale, at.Y, at.Width - 20 * menu.Scale, at.Height);
        Text(Loc.Tr(label), textAt, 15.5f, ink, "Left VCenter", translate: false);
        if (interactive) menu.Hits.Add(new(at, action, Label: label));
    }

    /// <summary>
    /// A flat horizontal underline tab (used for Graphics sub-tabs to avoid rows of heavy boxed buttons).
    /// </summary>
    internal void UnderlineTab(string label, UiRect at, Action action, bool selected)
    {
        bool hovered = at.Contains(menu.Pointer.X, menu.Pointer.Y);
        float hover = menu.Motion.Hover("tab:" + label, hovered);
        if (hover > 0.01f && !selected) Rect(at, MainInk with { W = 0.05f * hover });

        var ink = selected ? LightInk : Vector4.Lerp(MutedInk, MainInk, hover);
        Text(label, at, 13, ink, "Center");

        if (selected)
        {
            float line = MathF.Max(2, MathF.Round(2 * menu.Scale));
            Rect(at with { Y = at.Y + at.Height - line, Height = line }, LightInk with { W = 0.85f });
        }

        menu.Hits.Add(new(at, action, Label: label));
    }

    /// <summary>
    /// Draws the rows from <paramref name="top"/>, scrolled, and sets the scroll's maximum.
    /// </summary>
    internal void DrawEntries(float top)
    {
        var entries = menu.Entries();
        float total = 0;
        for (int i = 0; i < entries.Count; i++)
        {
            if (i > 0 && entries[i].Depth == 0) total += FeatureGap;
            total += EntryHeight(entries[i]);
        }

        menu.MaxScroll = Math.Max(0, total * menu.Scale - menu.Viewport.Height);
        menu.Motion.AdvanceScroll();
        float entryY = top - menu.ScrollOffset / menu.Scale;
        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (i > 0 && entry.Depth == 0) entryY += FeatureGap;
            float row = EntryHeight(entry);
            bool lastInCard = i == entries.Count - 1 || entries[i + 1].Depth == 0;
            menu.Motion.AnimationScope = entry.Label;
            if (entryY + row >= top && entryY <= menu.ViewportBottom) DrawEntry(entry, entryY, lastInCard);
            entryY += row;
        }
    }

    /// <summary>
    /// Measures with the same font resource and wrapped width used by the settings text controls.
    /// </summary>
    internal float TextHeight(string text, float width, float size)
    {
        if (text.Length == 0) return 0;
        int px = FontPixels(size);
        var key = (text, (int)width, (int)MathF.Round(size * 10), textViewportHeight: TextViewportHeight,
            (int)MathF.Round(menu.Scale * 1000), Loc.Language.Code);
        if (_textHeights.TryGetValue(key, out float cached)) return cached;
        if (!menu.Player.CanMeasureUiText) return size * 1.25f;
        var pixels = menu.Player.MeasureUiPixelText(text, MathF.Round(width * menu.Scale), Math.Clamp(px, 8, 96), FontTextScale(size))!.Value;
        float measured = pixels.Height / menu.Scale;
        _textHeights[key] = measured;
        return measured;
    }

    /// <summary>
    /// Measures the unwrapped logical width of <paramref name="text"/> at font <paramref name="size"/> so buttons fit their labels without ellipsis.
    /// </summary>
    internal float TextWidth(string text, float size)
    {
        if (text.Length == 0) return 0;
        int px = FontPixels(size);
        var key = (text, (int)MathF.Round(size * 10), TextViewportHeight, (int)MathF.Round(menu.Scale * 1000), Loc.Language.Code);
        if (_textWidths.TryGetValue(key, out float cached)) return cached;
        if (!menu.Player.CanMeasureUiText) return text.Length * size * 0.58f;
        var pixels = menu.Player.MeasureUiPixelText(text, 0, Math.Clamp(px, 8, 96), FontTextScale(size))!.Value;
        float measured = pixels.Width / menu.Scale;
        _textWidths[key] = measured;
        return measured;
    }

    /// <summary>
    /// How many lines <paramref name="text"/> wraps to at <paramref name="width"/>.
    /// </summary>
    int TextLines(string text, float width, float size)
    {
        if (text.Length == 0) return 0;
        if (!menu.Player.CanMeasureUiText) return Math.Max(1, (int)MathF.Ceiling(text.Length / Math.Max(1, width / size)));
        float wrapped = TextHeight(text, width, size);
        float line = TextHeight("Mg", 0, size);
        return Math.Max(1, (int)MathF.Ceiling(wrapped / Math.Max(1, line)));
    }

    /// <summary>
    /// The hint's width: the label column less the indent, and less the Reset link's room on a changed row.
    /// </summary>
    float HintWidth(SettingsMenu.Entry entry) =>
        Math.Max(80, LabelColumnWidth - Indent(entry) - (entry is { Changed: true, Reset: not null } ? 48 : 0));

    /// <summary>
    /// The game's own arrow (the floor selector's: a grey chevron on a dark plate, gold when highlighted, <c>Kenshi_FloorArrowUpSkin</c> /
    /// <c>DownSkin</c>), 21 × 14 units centred on (<paramref name="x"/>, <paramref name="y"/>) in pixels: down opens (a closed group, a list), up
    /// closes (an open group). <paramref name="size"/> scales it.
    /// </summary>
    void Arrow(float x, float y, bool down, bool lit, UiRect? clip = null, float size = 1)
    {
        float w = MathF.Round(21 * size * menu.Scale), h = MathF.Round(14 * size * menu.Scale);
        string skin = down ? "Kenshi_FloorArrowDownSkin" : "Kenshi_FloorArrowUpSkin";
        menu.Controls.Add(new("settings-arrow", "Widget", new(MathF.Round(x - w / 2), MathF.Round(y - h / 2), w, h), "", "", skin, true,
            new Dictionary<string, string> { ["State"] = lit ? "highlighted" : "normal" }, Vector4.Zero, Clip: clip, Pickable: false));
    }

    /// <summary>
    /// Collapse all and Expand all controls with chevron icons seated on the right end of the parchment page title strip.
    /// </summary>
    internal void FoldButtons(Action collapse, Action expand)
    {
        float right = menu.ContentWidth - CardPadX;
        float top = SettingsMenu.TitleTop + 3;
        float expandW = Math.Max(96, MathF.Ceiling(TextWidth(Loc.Tr("Expand all"), 12)) + 30);
        float collapseW = Math.Max(104, MathF.Ceiling(TextWidth(Loc.Tr("Collapse all"), 12)) + 30);
        PaperFoldButton("Collapse all", C(right - expandW - collapseW - 6, top, collapseW, 18), collapse, down: false);
        PaperFoldButton("Expand all", C(right - expandW, top, expandW, 18), expand, down: true);
    }

    /// <summary>
    /// A parchment-strip fold button with a chevron icon and subtle dark translucent frame.
    /// </summary>
    void PaperFoldButton(string label, UiRect at, Action action, bool down)
    {
        bool hovered = at.Contains(menu.Pointer.X, menu.Pointer.Y);
        var wash = new Vector4(20 / 255f, 8 / 255f, 6 / 255f, hovered ? 0.22f : 0.10f);
        var border = new Vector4(20 / 255f, 8 / 255f, 6 / 255f, hovered ? 0.42f : 0.24f);
        Rect(at, wash);
        Frame(at, border);

        Arrow(at.X + 10 * menu.Scale, at.Y + at.Height / 2, down, hovered, size: 0.64f);
        var textAt = new UiRect(at.X + 18 * menu.Scale, at.Y, at.Width - 22 * menu.Scale, at.Height);
        Text(label, textAt, 12, PaperInk.On(menu.Player) with { W = hovered ? 1f : 0.86f }, "Center");
        menu.Hits.Add(new(at, action, Label: label));
    }

    /// <summary>
    /// A button that opens a list: its text, and the list's arrow against its right edge.
    /// </summary>
    internal void DropDown(string label, UiRect at, Action open, UiRect? clip = null)
    {
        Button(label, at, open, clip: clip, textInset: 20);
        Arrow(at.X + at.Width - 14 * menu.Scale, at.Y + at.Height / 2, true, at.Contains(menu.Pointer.X, menu.Pointer.Y), clip, size: 0.78f);
    }

    /// <summary>
    /// How far a row's text sits right of the inner left padding: a Graphics row's group chevron's room, and one step more inside a group or under
    /// the switch it depends on.
    /// </summary>
    static float Indent(SettingsMenu.Entry entry) => (entry.Raw is not null || entry.GroupId is not null ? 22 : 0) + entry.Depth * 18;

    /// <summary>
    /// A row's height: its label and hint, dense and scannable (at least 28 units).
    /// </summary>
    float RowHeight(SettingsMenu.Entry entry)
    {
        float indent = Indent(entry);
        float label = TextHeight(Loc.Tr(entry.Label), Math.Max(80, LabelColumnWidth - indent), entry.Depth > 0 ? 13.5f : 14f);
        if (entry.Hint.Length == 0) return Math.Max(28, label + 6);
        return Math.Max(28, 3 + label + 1 + TextHeight(Loc.Tr(entry.Hint), HintWidth(entry), 12) + 3);
    }

    /// <summary>
    /// A row's height with its picture.
    /// </summary>
    internal float EntryHeight(SettingsMenu.Entry entry) => RowHeight(entry) + (entry.Picture is null ? 0 : PictureGap + PictureHeight);

    /// <summary>
    /// Draws a row at <paramref name="y"/>: its card band, group header, name, reset link, hint and control.
    /// </summary>
    internal void DrawEntry(SettingsMenu.Entry entry, float y, bool lastInCard = true)
    {
        float row = RowHeight(entry), buttonY = y + (row - 22) / 2;
        DrawFeatureBand(entry, y, row, lastInCard);
        if (!lastInCard && entry.Depth > 0)
            Rect(C(CardPadX + 12, y + EntryHeight(entry) - 1, menu.ContentWidth - CardPadX * 2 - 12, 1), MainInk with { W = 0.08f }, menu.Viewport);
        DrawPicture(entry, y, row);
        float indent = Indent(entry), labelSize = entry.Depth > 0 ? 13.5f : 14f;
        float labelW = Math.Max(80, LabelColumnWidth - indent);
        string translatedLabel = Loc.Tr(entry.Label);
        float labelHeight = TextHeight(translatedLabel, labelW, labelSize);
        bool labelWrap = TextLines(translatedLabel, labelW, labelSize) > 1;
        DrawGroupHeader(entry, y, row);
        DrawName(entry, y, row, indent, labelSize, labelHeight, labelWrap);
        DrawResetLink(entry, y);
        DrawHint(entry, y, indent, labelHeight);
        DrawControl(entry, y, row, buttonY);
    }

    /// <summary>
    /// The entry's picture, when it has one and its texture is loaded.
    /// </summary>
    void DrawPicture(SettingsMenu.Entry entry, float y, float row)
    {
        if (entry.Picture is { } picture && menu.Player.UiTextures is { } textures)
        {
            menu.Art.EnsureLuckyrenImage(textures);
            if (textures.HasTexture(picture))
            {
                float w = Math.Min(PictureWidth, menu.ContentWidth - CardPadX * 2);
                menu.Controls.Add(new("settings-picture", "ImageBox", C(CardPadX, y + row - 2, w, PictureHeight), "", "", "", true,
                    new Dictionary<string, string> { ["ImageTexture"] = picture }, Vector4.Zero, Clip: menu.Viewport, Pickable: false));
            }
        }
    }

    /// <summary>
    /// The surface behind a row: a group's box (a feature's header, or a row with settings under it, and those settings), or a standalone
    /// setting's card.
    /// </summary>
    void DrawFeatureBand(SettingsMenu.Entry entry, float y, float row, bool lastInCard)
    {
        if (entry.Depth > 0 || entry.Open is not null || !lastInCard)
        {
            DrawGroupBand(entry, y, row, lastInCard);
            return;
        }

        var card = C(0, y, menu.ContentWidth, EntryHeight(entry));
        Rect(card, new(20 / 255f, 16 / 255f, 14 / 255f, 0.68f), menu.Viewport);
        Frame(card, MainInk with { W = 0.12f }, menu.Viewport);
    }

    /// <summary>
    /// A group's rows as one box, so its settings stand apart from the page: a faint warm tint inside one rim, opened by the header's top edge,
    /// closed by the last row's bottom edge, a hairline under the header (a row with no settings shown under it is a box of its own).
    /// </summary>
    void DrawGroupBand(SettingsMenu.Entry entry, float y, float row, bool lastInCard)
    {
        bool header = entry.Depth == 0;
        var band = C(0, y, menu.ContentWidth, header ? row : EntryHeight(entry));
        Rect(band, GroupTint, menu.Viewport);
        Frame(band, GroupRim, menu.Viewport, top: header, bottom: lastInCard);

        if (header && !lastInCard)
        {
            float line = MathF.Max(1, MathF.Round(menu.Scale));
            Rect(band with { Y = band.Y + band.Height - line, Height = line }, MainInk with { W = 0.12f }, menu.Viewport);
        }
    }

    /// <summary>
    /// A feature header's arrow and the click that opens or closes it.
    /// </summary>
    void DrawGroupHeader(SettingsMenu.Entry entry, float y, float row)
    {
        if (entry is { Open: { } open, GroupId: { } group })
        {
            // A feature's header: the arrow, and a click anywhere on its text opens or closes its settings.
            var header = C(0, y, CardPadX + LabelColumnWidth, row);
            if (header.Intersect(menu.Viewport).Height >= header.Height - 1)
                menu.Hits.Add(new(header, () => menu.Grouping.ToggleGroup(group), Label: entry.Label));

            var mark = C(CardPadX + Indent(entry) - 22, y + 2, 18, entry.Hint.Length > 0 ? 18 : row - 4);
            Arrow(mark.X + mark.Width / 2, mark.Y + mark.Height / 2, !open, header.Contains(menu.Pointer.X, menu.Pointer.Y), menu.Viewport, size: 0.78f);
        }
    }

    /// <summary>
    /// The entry's name, in brass when it differs from the preset, its restart tag and its impact.
    /// </summary>
    void DrawName(SettingsMenu.Entry entry, float y, float row, float indent, float labelSize, float labelHeight, bool labelWrap)
    {
        // A setting that differs from the preset: its name in brass and a Reset link back to the preset's value (a header's resets the feature).
        var nameInk = entry.Changed ? Brass : entry.Depth == 0 ? LightInk : ChildInk;
        Text(entry.Label, C(CardPadX + indent, y + 3, Math.Max(80, LabelColumnWidth - indent), entry.Hint.Length > 0 ? labelHeight + 1 : row - 6),
            labelSize, nameInk, clip: menu.Viewport, wrap: labelWrap);

        // The restart tag at the column's right end, the impact left of it.
        float tagRoom = DrawTag(entry, y);
        if (entry.Impact is { } impact)
            Text(impact, C(CardPadX, y + 3, LabelColumnWidth - tagRoom, 16), 12, ImpactInk(impact), "Right VCenter", menu.Viewport);
    }

    /// <summary>
    /// The ink of an impact note: brass for high, the main ink for medium, muted otherwise.
    /// </summary>
    static Vector4 ImpactInk(string impact)
    {
        if (impact.StartsWith("High", StringComparison.Ordinal)) return Brass;

        return impact.StartsWith("Medium", StringComparison.Ordinal) ? MainInk : MutedInk;
    }

    /// <summary>
    /// The entry's restart tag at the name column's right end (filled once a restart is due); the width it takes, 0 without one.
    /// </summary>
    float DrawTag(SettingsMenu.Entry entry, float y)
    {
        if (entry.Tag is not { } tag) return 0;

        var plate = C(CardPadX + LabelColumnWidth - TagWidth, y + 3, TagWidth, 16);
        Rect(plate, entry.TagHot ? Brass : Brass with { W = 0.16f }, menu.Viewport);
        if (!entry.TagHot) Rect(plate with { Height = menu.Scale }, Brass with { W = 0.5f }, menu.Viewport);

        Text(tag, plate, 12, entry.TagHot ? new Vector4(0.08f, 0.07f, 0.05f, 1) : Brass, "HCenter VCenter", menu.Viewport);

        return TagWidth + 6;
    }

    /// <summary>
    /// The Reset link of a changed entry, underlined, back to the preset's value.
    /// </summary>
    void DrawResetLink(SettingsMenu.Entry entry, float y)
    {
        if (entry is { Changed: true, Reset: { } reset })
        {
            var link = C(CardPadX + LabelColumnWidth - 48, y + 17, 48, 15);
            bool over = link.Contains(menu.Pointer.X, menu.Pointer.Y) && menu.Viewport.Contains(menu.Pointer.X, menu.Pointer.Y);
            Text("Reset", link, 12, over ? LightInk : Brass, "Right VCenter", menu.Viewport);
            Rect(new(link.X + link.Width - 28 * menu.Scale, link.Y + link.Height - menu.Scale, 28 * menu.Scale, menu.Scale),
                (over ? LightInk : Brass) with { W = 0.6f }, menu.Viewport);
            if (link.Intersect(menu.Viewport).Height >= link.Height - 1)
                menu.Hits.Add(new(link, reset, Label: "Reset " + entry.Label));
        }
    }

    /// <summary>
    /// The entry's hint under its name, wrapped.
    /// </summary>
    void DrawHint(SettingsMenu.Entry entry, float y, float indent, float labelHeight)
    {
        if (entry.Hint.Length > 0)
        {
            float hintW = HintWidth(entry);
            float hintHeight = TextHeight(Loc.Tr(entry.Hint), hintW, 12);
            Text(entry.Hint, C(CardPadX + indent, y + 3 + labelHeight + 1, hintW, hintHeight + 1), 12, entry.Warn ? Brass : HintInk,
                "Left Top", menu.Viewport, wrap: true);
        }
    }

    /// <summary>
    /// The entry's control: a Faithful / Meitou switch, a worded or plain toggle, a choice, a slider, a key binding or a run button.
    /// </summary>
    void DrawControl(SettingsMenu.Entry entry, float y, float row, float buttonY)
    {
        float innerRight = menu.ContentWidth - CardPadX;
        float seg2W = Compact ? 148 : 176;
        float segMaxW = Compact ? 260 : 380;

        if (entry.Toggle is { Remaster: true, Optional: false } remaster)
        {
            // A Faithful / Meitou switch: both sides as buttons, the active one marked.
            bool meitou = remaster.Get();
            if (remaster.OnOff)
            {
                string[] sides = ["Faithful (off)", "Meitou (on)"];
                float w = SegmentedWidth(sides, Compact ? 216 : 244, segMaxW);
                Segmented(C(innerRight - w, y + (row - 20) / 2, w, 20), meitou ? 1 : 0, i => remaster.Set(i == 1), sides, entry.Locked);
            }
            else
            {
                string[] sides = ["Faithful", "Meitou"];
                float w = SegmentedWidth(sides, seg2W, segMaxW);
                Segmented(C(innerRight - w, y + (row - 20) / 2, w, 20), meitou ? 1 : 0, i => remaster.Set(i == 1), sides, entry.Locked);
            }
        }
        // An optional effect (in neither look): Off | On, whatever words its sides have.
        else if (entry.Toggle is { Optional: true } optional)
        {
            string[] sides = ["Off", "On"];
            float w = SegmentedWidth(sides, seg2W, segMaxW);
            Segmented(C(innerRight - w, y + (row - 20) / 2, w, 20), optional.Get() ? 1 : 0, i => optional.Set(i == 1), sides);
        }
        // A switch with its own words (Hear from: Character / Camera): one button showing the current side.
        else if (entry.Toggle is { Text: { } words } worded)
        {
            string label = words();
            float w = Math.Max(120, MathF.Ceiling(TextWidth(Loc.Tr(label), 13)) + 26);
            Button(label, C(innerRight - w, buttonY, w, 22), () => worded.Set(!worded.Get()), worded.Get(), clip: menu.Viewport);
        }
        // An optional effect (bloom, in neither look) or a plain setting: Off | On in the same control.
        else if (entry.Toggle is { } toggle)
        {
            string[] sides = ["Off", "On"];
            float w = SegmentedWidth(sides, seg2W, segMaxW);
            Segmented(C(innerRight - w, y + (row - 20) / 2, w, 20), toggle.Get() ? 1 : 0, i => toggle.Set(i == 1), sides);
        }
        else if (entry is { Segmented: true, Choice: { } sides })
        {
            string[] opts = [.. sides.Options()];
            float minW = opts.Length <= 2 ? seg2W : Compact ? 216 : 252;
            float segW = SegmentedWidth(opts, minW, segMaxW);
            Segmented(C(innerRight - segW, y + (row - 20) / 2, segW, 20), sides.Current(), sides.Choose, opts);
        }
        else if (entry.Choice is { } choice)
        {
            DrawChoiceButton(choice, buttonY, innerRight);
        }
        else if (entry.Text is { } text)
        {
            DrawTextBox(text, C(innerRight - ControlColumnWidth, buttonY, ControlColumnWidth, 22));
        }
        else if (entry.Slider is { } slider)
        {
            DrawSliderRow(entry, slider, y, row, innerRight);
        }
        else if (entry.Binding is { } binding)
        {
            string label = menu.Bindings.Format(binding);
            Button(label.Length > 0 ? label : "Unbound", C(innerRight - ControlColumnWidth, buttonY, ControlColumnWidth, 22), () =>
            {
                menu.Rebinding = binding;
                menu.Notice = "";
            }, clip: menu.Viewport);
        }
        else if (entry.Run is { } run)
        {
            string label = entry.RunLabel ?? entry.Label;
            float runW = Math.Max(Compact ? 132 : 150, MathF.Ceiling(TextWidth(Loc.Tr(label), 13)) + 26);
            Button(label, C(innerRight - runW, buttonY, runW, 22), run, clip: menu.Viewport);
        }
    }

    /// <summary>
    /// Computes a logical total width for a segmented button row so every option label fits cleanly without ellipsis.
    /// </summary>
    float SegmentedWidth(string[] names, float minWidth, float maxWidth)
    {
        if (names.Length == 0) return minWidth;

        float sum = 0, widest = 0;
        for (int i = 0; i < names.Length; i++)
        {
            float needed = MathF.Ceiling(TextWidth(Loc.Tr(names[i]), 12.5f)) + 20;
            sum += needed;
            if (needed > widest) widest = needed;
        }

        float gaps = 3 * (names.Length - 1);
        float equalTotal = widest * names.Length + gaps;
        float preferred = equalTotal <= maxWidth ? equalTotal : sum + gaps;
        return Math.Clamp(Math.Max(minWidth, preferred), minWidth, maxWidth);
    }

    /// <summary>
    /// A choice's compact right-aligned drop-down showing the current option.
    /// </summary>
    void DrawChoiceButton(SettingsMenu.Choice choice, float buttonY, float innerRight)
    {
        var options = choice.Options();
        int index = choice.Current();
        string current = Loc.Tr(index >= 0 && index < options.Count ? options[index] : "Unavailable");
        float w = Math.Clamp(MathF.Ceiling(TextWidth(current, 13)) + 42, Compact ? 176 : 210, Compact ? 250 : 340);
        var at = C(innerRight - w, buttonY, w, 22);
        DropDown(current, at, () =>
        {
            menu.ActiveChoice = choice;
            menu.ChoiceSelection = Math.Clamp(choice.Current(), 0, Math.Max(0, options.Count - 1));
            menu.ChoiceScroll = Math.Max(0, menu.ChoiceSelection - 3);
            ChoiceAnchor = at;
            menu.Focus = -1;
        }, menu.Viewport);
    }

    /// <summary>
    /// A free-text row's box: its text, or the text being typed with its caret; a click starts typing.
    /// </summary>
    void DrawTextBox(TextEntry entry, UiRect at)
    {
        Rect(at, new(0.06f, 0.05f, 0.04f, 0.95f), menu.Viewport);
        var textAt = at with { X = at.X + 6 * menu.Scale, Width = at.Width - 12 * menu.Scale };
        if (!menu.TextEdit.Edits(entry))
        {
            if (at.Contains(menu.Pointer.X, menu.Pointer.Y)) Rect(at, MainInk with { W = 0.06f }, menu.Viewport);
            Text(entry.Get(), textAt, 13.5f, LightInk, "Left VCenter", menu.Viewport);
            if (at.Intersect(menu.Viewport).Height >= at.Height - 1) menu.Hits.Add(new(at, () => menu.TextEdit.Begin(entry, at)));
            return;
        }

        var field = menu.TextEdit.Field;
        menu.TextEdit.Bounds = at;
        menu.Controls.Add(new("settings-text", "EditBox", textAt, field.Text, "", "", true,
            new Dictionary<string, string>
            {
                ["Focused"] = "true",
                ["TextAlign"] = "Left VCenter",
                ["FontPixels"] = FontPixels(13.5f).ToString(CultureInfo.InvariantCulture),
                ["SelectionStart"] = field.SelectionStart.ToString(CultureInfo.InvariantCulture),
                ["SelectionLength"] = field.SelectionLength.ToString(CultureInfo.InvariantCulture),
                ["CaretIndex"] = field.Caret.ToString(CultureInfo.InvariantCulture),
            }, Vector4.Zero, LightInk, Clip: menu.Viewport, Pickable: false));
    }

    /// <summary>
    /// Original Kenshi slider ranges (docs/formats/settings.md) for graphics sliders that Meitou extends uncapped,
    /// so Faithful mode visually indicates the default Faithful range without capping the slider.
    /// </summary>
    static (float Min, float Max)? FaithfulRangeOf(string label) => label switch
    {
        WorldFrame.ShadowDistanceSlider => (KenshiShadows.MinRange, KenshiShadows.MaxRange),
        WorldFrame.ObjectDistanceSlider => (1000f, 8000f),
        WorldFrame.DistantTownsSlider => (0f, 8f),
        WorldFrame.FoliageDistanceSlider => (0.25f, 4f),
        WorldFrame.GrassDistanceSlider => (0.25f, 3f),
        WorldFrame.HazeDistanceSlider => (15000f, 120000f),
        _ => null,
    };

    /// <summary>
    /// A slider row: track with knob (and Faithful default range markers when in Faithful look) plus a recessed clickable value box.
    /// </summary>
    void DrawSliderRow(SettingsMenu.Entry entry, Rendering.Frame.Slider slider, float y, float row, float innerRight)
    {
        bool faithfulLook = menu.Page == SettingsMenu.GraphicsPageIndex && menu.LookPresets.FaithfulLook;
        bool hasQuickSwitch = !faithfulLook && slider.Faithful is not null && slider.Meitou is not null && entry.Depth == 0;
        float boxW = Compact ? 62 : 76, boxH = 20;
        float valueX = innerRight - boxW;
        var valueAt = C(valueX, y + (row - boxH) / 2, boxW, boxH);
        // By label: the rows (and their sliders) are built again each frame.
        bool editing = menu.EditingNumber?.Label == slider.Label;
        if (editing)
        {
            DrawNumberEdit(valueAt);
        }
        else
        {
            DrawSliderValue(entry, slider, valueAt);
        }

        float trackW = ControlColumnWidth - boxW - 8;
        float trackX = valueX - 8 - trackW;
        float trackH = hasQuickSwitch ? 8f : 9f;
        float trackY = hasQuickSwitch ? y + row - trackH - 3f : y + (row - trackH) / 2;
        var track = C(trackX, trackY, trackW, trackH);
        var hit = C(trackX - 6, trackY - 6, trackW + 12, trackH + 12);
        bool hovered = !entry.Locked && hit.Contains(menu.Pointer.X, menu.Pointer.Y) && menu.Viewport.Contains(menu.Pointer.X, menu.Pointer.Y);

        DrawRuggedSliderGroove(track, slider.Fraction, entry.Locked, hovered, menu.Viewport);

        // In Faithful look, highlight the original game's default range on the track without capping the slider.
        if (faithfulLook && FaithfulRangeOf(slider.Label) is { } range)
        {
            float f0 = slider.FractionOf(range.Min), f1 = slider.FractionOf(range.Max);
            float rx = MathF.Round(track.X + f0 * track.Width);
            float rw = MathF.Max(2, MathF.Round((f1 - f0) * track.Width));
            Rect(new(rx, track.Y + 1f, rw, MathF.Max(1f, track.Height - 2f)), FaithfulInk with { W = 0.28f }, menu.Viewport);
            float tickW = MathF.Max(1.5f, MathF.Round(1.5f * menu.Scale));
            float tickH = MathF.Round(track.Height + 4 * menu.Scale);
            float tickY = track.Y - MathF.Round(2 * menu.Scale);
            Rect(new(rx, tickY, tickW, tickH), FaithfulInk with { W = 0.72f }, menu.Viewport);
            Rect(new(rx + rw - tickW, tickY, tickW, tickH), FaithfulInk with { W = 0.72f }, menu.Viewport);
        }

        if (slider.Faithful is { } faithful) RemasterMark(slider, faithful, track, FaithfulInk);
        if (!faithfulLook && slider.Meitou is { } meitou) RemasterMark(slider, meitou, track, Brass);
        if (hasQuickSwitch)
        {
            DrawQuickSwitch(slider, slider.Faithful!.Value, slider.Meitou!.Value, trackX, trackW, y);
        }

        DrawRuggedSliderThumb(track, slider.Fraction, entry.Locked, hovered, menu.Viewport, compact: false);
        // A locked slider (a mode's value, SettingModes) shows its value but takes no drag, key or typed value.
        if (entry.Locked) return;

        if (hit.Intersect(menu.Viewport).Height >= hit.Height - 1) menu.Hits.Add(new(hit, () => { }, slider, track, entry.Label));
        if (valueAt.Intersect(menu.Viewport).Height >= valueAt.Height - 1) menu.Hits.Add(new(valueAt, () => menu.BeginNumber(slider, valueAt)));
    }

    /// <summary>
    /// Draws a character-editor-style carved dark-iron slider groove with metallic rim, inner top shadow, and warm amber fill.
    /// </summary>
    internal void DrawRuggedSliderGroove(UiRect track, float fraction, bool locked, bool active, UiRect? clip = null)
    {
        float line = MathF.Max(1f, MathF.Round(menu.Scale));
        Rect(track, new(12 / 255f, 10 / 255f, 9 / 255f, 0.95f), clip);

        // Outer metallic rim around the recessed groove.
        var rim = active ? Brass with { W = 0.65f } : new Vector4(122 / 255f, 106 / 255f, 84 / 255f, 0.36f);
        Frame(track, rim, clip);

        // Inner top shadow.
        float innerX = track.X + line;
        float innerW = MathF.Max(0f, track.Width - line * 2f);
        Rect(new(innerX, track.Y + line, innerW, MathF.Min(2f * menu.Scale, MathF.Max(1f, track.Height - line * 2f))),
            new(0f, 0f, 0f, 0.55f), clip);

        // Warm yellow/amber fill up to the thumb.
        float clamped = Math.Clamp(fraction, 0f, 1f);
        if (clamped > 0.005f)
        {
            float pad = MathF.Max(1.5f, MathF.Round(1.5f * menu.Scale));
            float fillW = MathF.Max(0f, (track.Width - pad * 2f) * clamped);
            float fillH = MathF.Max(2f, track.Height - pad * 2f);
            var fillR = new UiRect(track.X + pad, track.Y + pad, fillW, fillH);
            var fillCol = locked
                ? MutedInk with { W = 0.42f }
                : active
                    ? new Vector4(218 / 255f, 166 / 255f, 68 / 255f, 0.90f)
                    : new Vector4(188 / 255f, 140 / 255f, 54 / 255f, 0.80f);
            Rect(fillR, fillCol, clip);
            if (!locked && fillH >= 3f)
                Rect(fillR with { Height = line }, new(244 / 255f, 208 / 255f, 124 / 255f, 0.42f), clip);
        }
    }

    /// <summary>
    /// Draws a character-editor-style beveled metallic slider handle with warm brass rim and recessed vertical center grip line.
    /// </summary>
    internal void DrawRuggedSliderThumb(UiRect track, float fraction, bool locked, bool active, UiRect? clip = null, bool compact = false)
    {
        float s = menu.Scale;
        float line = MathF.Max(1f, MathF.Round(s));
        float thumbW = MathF.Round((compact ? 9f : 11f) * s);
        float thumbH = MathF.Round((compact ? 14f : 18f) * s);
        float clamped = Math.Clamp(fraction, 0f, 1f);
        float thumbX = MathF.Round(Math.Clamp(track.X + clamped * track.Width - thumbW * 0.5f, track.X, track.X + track.Width - thumbW));
        float thumbY = MathF.Round(track.Y + (track.Height - thumbH) * 0.5f);
        var thumbR = new UiRect(thumbX, thumbY, thumbW, thumbH);

        var body = locked
            ? new Vector4(0.32f, 0.30f, 0.27f, 0.96f)
            : active
                ? new Vector4(0.64f, 0.56f, 0.44f, 1f)
                : new Vector4(0.50f, 0.44f, 0.35f, 1f);
        var rim = locked
            ? MutedInk with { W = 0.45f }
            : active ? new Vector4(236 / 255f, 192 / 255f, 104 / 255f, 0.95f) : Brass with { W = 0.65f };

        Rect(thumbR, body, clip);
        // Subtle top metallic bevel highlight and bottom shadow.
        Rect(new(thumbR.X + line, thumbR.Y + line, MathF.Max(0f, thumbR.Width - line * 2f), line),
            new(1f, 0.96f, 0.88f, locked ? 0.12f : 0.28f), clip);
        Rect(new(thumbR.X + line, thumbR.Y + thumbR.Height - line * 2f, MathF.Max(0f, thumbR.Width - line * 2f), line),
            new(0f, 0f, 0f, 0.38f), clip);

        // Outer metallic rim.
        Frame(thumbR, rim, clip);

        // Recessed vertical center grip line.
        float gripH = MathF.Max(4f, thumbR.Height - 6f * s);
        Rect(new(MathF.Round(thumbR.X + thumbR.Width * 0.5f - line * 0.5f), MathF.Round(thumbR.Y + (thumbR.Height - gripH) * 0.5f), line, gripH),
            new(14 / 255f, 11 / 255f, 9 / 255f, 0.70f), clip);
    }

    /// <summary>
    /// The box a slider's value is typed into.
    /// </summary>
    void DrawNumberEdit(UiRect valueAt)
    {
        menu.NumberBounds = valueAt;
        Rect(valueAt, new(0.05f, 0.04f, 0.03f, 0.96f), menu.Viewport);
        float line = MathF.Max(1, MathF.Round(menu.Scale));
        Rect(valueAt with { Y = valueAt.Y + valueAt.Height - line, Height = line }, Brass with { W = 0.9f }, menu.Viewport);
        var textAt = valueAt with { X = valueAt.X + 5 * menu.Scale, Width = valueAt.Width - 10 * menu.Scale };
        menu.Controls.Add(new("settings-number", "EditBox", textAt, menu.Number.Text, "", "", true,
            new Dictionary<string, string>
            {
                ["Focused"] = "true",
                ["Numeric"] = "true",
                ["TextAlign"] = "Right VCenter",
                ["FontPixels"] = FontPixels(13).ToString(CultureInfo.InvariantCulture),
                ["SelectionStart"] = menu.Number.SelectionStart.ToString(CultureInfo.InvariantCulture),
                ["SelectionLength"] = menu.Number.SelectionLength.ToString(CultureInfo.InvariantCulture),
                ["CaretIndex"] = menu.Number.Caret.ToString(CultureInfo.InvariantCulture),
            }, Vector4.Zero, LightInk, Clip: menu.Viewport, Pickable: false));
    }

    /// <summary>
    /// A slider's recessed clickable value box at the row's right, lit under the pointer.
    /// </summary>
    void DrawSliderValue(SettingsMenu.Entry entry, Rendering.Frame.Slider slider, UiRect valueAt)
    {
        bool hovered = !entry.Locked && valueAt.Contains(menu.Pointer.X, menu.Pointer.Y) && menu.Viewport.Contains(menu.Pointer.X, menu.Pointer.Y);
        Rect(valueAt, new(0.06f, 0.05f, 0.04f, 0.90f), menu.Viewport);
        var rim = hovered ? Brass with { W = 0.72f } : MainInk with { W = 0.20f };
        Frame(valueAt, rim, menu.Viewport);

        var textAt = valueAt with { X = valueAt.X + 5 * menu.Scale, Width = valueAt.Width - 10 * menu.Scale };
        Text(slider.Display, textAt, 13, entry.Locked ? MutedInk : LightInk, "Right VCenter", menu.Viewport, translate: false);
    }

    /// <summary>
    /// The switch between the game's value and Meitou's for a slider, the one it is at marked.
    /// </summary>
    void DrawQuickSwitch(Rendering.Frame.Slider slider, float f, float m, float trackX, float trackW, float y)
    {
        // The quick switch: jump to the game's value or Meitou's; the one the slider is at is marked.
        float now = slider.Get(), near = 0.002f * (slider.Max - slider.Min);
        int at = MathF.Abs(now - m) <= near ? 1 : MathF.Abs(now - f) <= near ? 0 : -1;
        float quickW = Math.Min(SegmentedWidth(["Faithful", "Meitou"], 136, 176), trackW);
        Segmented(C(trackX, y + 2, quickW, 16), at, i => slider.Set(i == 1 ? m : f));
    }

    /// <summary>
    /// A notch under a slider's track at <paramref name="value"/>, in the colour of its side of the Faithful | Meitou switch.
    /// </summary>
    void RemasterMark(Rendering.Frame.Slider slider, float value, UiRect track, Vector4 ink)
    {
        float x = MathF.Round(track.X + slider.FractionOf(value) * track.Width), w = MathF.Max(2, MathF.Round(2 * menu.Scale));
        Rect(new(x - w / 2, track.Y + track.Height + menu.Scale, w, MathF.Round(4 * menu.Scale)), ink with { W = 0.9f }, menu.Viewport);
    }

    /// <summary>
    /// A compact Faithful | Meitou switch: two halves, the chosen one (<paramref name="selected"/>: 0 Faithful, 1 Meitou, -1 neither) in the selected
    /// look (<see cref="SelectedSurface"/>); a click on a half calls <paramref name="choose"/>.
    /// </summary>
    internal void Segmented(UiRect at, int selected, Action<int> choose, string faithful = "Faithful", string meitou = "Meitou") =>
        Segmented(at, selected, choose, [faithful, meitou]);

    /// <summary>
    /// The same switch with any number of parts (Off | On, Off | Faithful | Meitou, a technique's choices), the chosen one in the selected look.
    /// </summary>
    internal void Segmented(UiRect at, int selected, Action<int> choose, string[] names) => Segmented(at, selected, choose, names, false);

    /// <summary>
    /// HUD-style forged segmented switch (matching <see cref="KitCanvas.SegmentedSwitch"/>): individual crisp forged buttons separated by a 3px gap.
    /// </summary>
    internal void Segmented(UiRect at, int selected, Action<int> choose, string[] names, bool locked)
    {
        if (names.Length == 0) return;

        float gap = MathF.Round(3 * menu.Scale);
        float avail = MathF.Max(1, at.Width - gap * (names.Length - 1));
        float equalW = avail / names.Length;

        Span<float> needed = names.Length <= 8 ? stackalloc float[names.Length] : new float[names.Length];
        float sumNeeded = 0;
        bool fitsEqual = true;
        for (int i = 0; i < names.Length; i++)
        {
            needed[i] = (TextWidth(Loc.Tr(names[i]), 12.5f) + 14) * menu.Scale;
            sumNeeded += needed[i];
            if (needed[i] > equalW) fitsEqual = false;
        }

        float x = at.X;
        for (int i = 0; i < names.Length; i++)
        {
            float w = i == names.Length - 1
                ? at.X + at.Width - x
                : fitsEqual
                    ? MathF.Round(equalW)
                    : MathF.Round(avail * (needed[i] / MathF.Max(1, sumNeeded)));
            DrawSegmentPart(new(x, at.Y, w, at.Height), names[i], selected == i, locked ? null : choose, i);
            x += w + gap;
        }
    }

    /// <summary>
    /// One forged HUD button inside a <see cref="Segmented"/> switch.
    /// </summary>
    void DrawSegmentPart(UiRect part, string name, bool chosen, Action<int>? choose, int index)
    {
        bool pointed = part.Contains(menu.Pointer.X, menu.Pointer.Y) && menu.Viewport.Contains(menu.Pointer.X, menu.Pointer.Y);
        bool hovered = choose is not null && pointed;
        bool pressed = hovered && menu.PointerDown;
        float hover = menu.Motion.Hover(name, hovered);
        var drawn = part with { Y = part.Y + (pressed ? menu.Scale : 0) };

        if (chosen)
        {
            SelectedSurface(drawn, menu.Viewport);
        }
        else
        {
            Surface(drawn, "button", pressed, hover: false, clip: menu.Viewport);
            if (hover > 0)
            {
                int first = menu.Controls.Count;
                Surface(drawn, "button", pressed: false, hover: true, clip: menu.Viewport);
                menu.Motion.Opacity(first, hover);
            }
        }

        var ink = chosen && choose is not null ? SelectedInk : Vector4.Lerp(MainInk, LightInk, hover);
        Text(name, drawn, 12.5f, ink, "Center", menu.Viewport);
        if (choose is null) return;
        if (part.Intersect(menu.Viewport).Height >= part.Height - 1) menu.Hits.Add(new(part, () => choose(index), Label: name));
    }

    /// <summary>
    /// Draws the open list under its anchor: up to six options, scrolled, fading in; choosing one closes it.
    /// </summary>
    internal void DrawChoice(SettingsMenu.Choice choice)
    {
        if (!ReferenceEquals(AnimatedChoice, choice))
        {
            AnimatedChoice = choice;
            _choiceProgress = 0;
        }

        _choiceProgress = Math.Min(1, _choiceProgress + menu.Motion.FrameDelta / 0.1f);
        int first = menu.Controls.Count;
        menu.Hits.Clear();
        var options = choice.Options();
        int count = Math.Min(6, options.Count);
        menu.ChoiceScroll = Math.Clamp(menu.ChoiceScroll, 0, Math.Max(0, options.Count - count));
        float h = (count * 24 + 10) * menu.Scale;
        float y = Math.Min(ChoiceAnchor.Y + ChoiceAnchor.Height + 4 * menu.Scale, menu.Bounds.Y + menu.Bounds.Height - 20 * menu.Scale - h);
        var at = new UiRect(ChoiceAnchor.X, y, ChoiceAnchor.Width, h);
        Surface(at, "window");
        for (int i = 0; i < count; i++)
        {
            int index = menu.ChoiceScroll + i;
            Button(options[index], new(at.X + 5 * menu.Scale, at.Y + (5 + i * 24) * menu.Scale, at.Width - 10 * menu.Scale, 20 * menu.Scale),
                () =>
                {
                    choice.Choose(index);
                    menu.ActiveChoice = null;
                    menu.Focus = -1;
                }, index == menu.ChoiceSelection);
        }

        menu.Motion.Opacity(first, MenuMotion.Ease(_choiceProgress));
    }

    /// <summary>
    /// Draws a message box over the window: title, body, Cancel and an optional Confirm.
    /// </summary>
    internal void DrawMessage(string title, string body, Action cancel, Action? confirm = null)
    {
        menu.Hits.Clear();
        Rect(menu.Bounds, new(8 / 255f, 6 / 255f, 5 / 255f, 0.8f));
        float mw = Math.Min(460, menu.WindowWidth - 32), mh = 188;
        float mx = (menu.WindowWidth - mw) / 2, my = (menu.WindowHeight - mh) / 2;
        var at = R(mx, my, mw, mh);
        Surface(at, "window");
        Text(title, R(mx + 20, my + 12, mw - 40, 26), 18, LightInk);
        menu.Controls.Add(new("settings-message", "TextBox", R(mx + 20, my + 46, mw - 40, 84), body, "", "", true,
            new Dictionary<string, string>
            {
                ["WordWrap"] = "true",
                ["FontPixels"] = FontPixels(14.5f).ToString(CultureInfo.InvariantCulture),
            }, Vector4.Zero, MainInk, Pickable: false, TextScale: FontTextScale(14.5f)));
        Button("Cancel", R(mx + mw - 266, my + mh - 42, 114, 26), cancel);
        if (confirm is not null) Button("Confirm", R(mx + mw - 144, my + mh - 42, 124, 26), confirm, primary: true);
    }
}