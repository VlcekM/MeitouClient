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
    /// The text of a row's guide link (<see cref="SettingsMenu.Entry.Help"/>).
    /// </summary>
    internal const string HelpLinkText = "How to set it up";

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
    internal static readonly Vector4 HintInk = new(0.62f, 0.59f, 0.53f, 1);

    /// <summary>
    /// Vertical breathing room inserted before each top-level feature card (except the first).
    /// </summary>
    internal const float FeatureGap = 3;

    /// <summary>
    /// Symmetric horizontal inner padding inside setting cards, the Look bar and the page title strip.
    /// </summary>
    internal const float CardPadX = 12;

    /// <summary>
    /// The standard setting row's vertical padding, label, hint and button sizes.
    /// </summary>
    internal const float RowPadY = 3, RowLabelSize = 14, RowHintSize = 12, RowControlHeight = 22;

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
    /// Maximum visible options and their logical row height in an open drop-down.
    /// </summary>
    internal const int ChoiceVisibleRows = 6, ChoiceRowHeight = 24;

    /// <summary>
    /// Space above a searchable choice's rows, including the filter field and its gap.
    /// </summary>
    const int ChoiceFilterHeight = 29;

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
    internal void Rect(UiRect at, Vector4 colour, UiRect? clip = null) => ControlShapes.Fill(menu.Controls, at, colour, clip);

    /// <summary>
    /// A rim one pixel wide at the window's scale around <paramref name="at"/>; without its <paramref name="top"/> or <paramref name="bottom"/> edge
    /// where the box goes on in the row above or below.
    /// </summary>
    internal void Frame(UiRect at, Vector4 colour, UiRect? clip = null, bool top = true, bool bottom = true) =>
        ControlShapes.Frame(menu.Controls, at, colour, menu.Scale, clip, top, bottom);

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
    /// A surface: a window, paper or button, from the Meitou kit's textures, else the game's skins.
    /// </summary>
    internal void Surface(UiRect at, string kind, bool selected = false, bool hover = false, UiRect? clip = null)
    {
        if (Meitou)
        {
            string texture = kind switch
            {
                "window" => "window",
                "primary" or "paper" => hover ? "paper-hover" : "paper",
                _ => selected ? "button-selected" : hover ? "button-hover" : "button",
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
                new Dictionary<string, string> { ["State"] = selected ? "pushed" : hover ? "highlighted" : "normal" },
                kind == "window" ? new(0.12f, 0.11f, 0.09f, 1) : Vector4.Zero, Clip: clip, Pickable: false));
        }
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
        float textInset = 0, bool uppercase = false, string? prefix = null, bool disabled = false, bool translate = true,
        string? hoverId = null)
    {
        bool hovered = !disabled && at.Contains(menu.Pointer.X, menu.Pointer.Y) && (clip is null || clip.Value.Contains(menu.Pointer.X, menu.Pointer.Y));
        float hover = disabled ? 0 : menu.Motion.Hover(hoverId ?? label, hovered);
        var drawn = at with { Y = at.Y + (hovered && menu.PointerDown ? menu.Scale : 0) };
        bool pressed = hovered && menu.PointerDown;
        Surface(drawn, primary ? "primary" : "button", selected || pressed, false, clip);
        if (hover > 0)
        {
            int first = menu.Controls.Count;
            Surface(drawn, primary ? "primary" : "button", selected || pressed, true, clip);
            menu.Motion.Opacity(first, hover);
        }

        var ink = disabled ? MutedInk : primary && Meitou ? PaperInk.On(menu.Player) : Vector4.Lerp(MainInk, LightInk, selected ? 1 : hover);
        var textAt = new UiRect(drawn.X + 8 * menu.Scale, drawn.Y, drawn.Width - (16 + textInset) * menu.Scale, drawn.Height);
        string text = translate ? Loc.Tr(label) : label;
        string caption = uppercase ? text.ToUpperInvariant() : text;
        if (prefix is not null) caption = prefix + caption;
        Text(caption, textAt, primary ? 14 : 13, ink, "Center", clip, translate: false);
        if (!disabled && (clip is null || at.Intersect(clip.Value).Height >= at.Height - 1))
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
    /// A flat horizontal underline tab (used for Graphics sub-tabs to avoid rows of heavy boxed buttons), with an optional brass dot when modified.
    /// </summary>
    internal void UnderlineTab(string label, UiRect at, Action action, bool selected, bool marked = false)
    {
        bool hovered = at.Contains(menu.Pointer.X, menu.Pointer.Y);
        float hover = menu.Motion.Hover("tab:" + label, hovered);
        if (hover > 0.01f && !selected) Rect(at, MainInk with { W = 0.05f * hover });

        var ink = selected ? LightInk : Vector4.Lerp(MutedInk, MainInk, hover);
        Text(label, at, 13, ink, "Center");

        if (marked)
        {
            float textW = TextWidth(Loc.Tr(label), 13) * menu.Scale;
            float dot = MathF.Max(4, MathF.Round(4.5f * menu.Scale));
            float dotX = MathF.Min(at.X + at.Width - dot - 3 * menu.Scale, at.X + (at.Width + textW) / 2 + 4 * menu.Scale);
            float dotY = at.Y + (at.Height - dot) / 2;
            Rect(new(dotX, dotY, dot, dot), Brass);
        }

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
        PaperButton("Collapse all", C(right - expandW - collapseW - 6, top, collapseW, 18), collapse, down: false);
        PaperButton("Expand all", C(right - expandW, top, expandW, 18), expand, down: true);
    }

    /// <summary>
    /// A single action button seated on the right end of the parchment page title strip.
    /// </summary>
    internal void TitleButton(string label, Action action)
    {
        float right = menu.ContentWidth - CardPadX;
        float top = SettingsMenu.TitleTop + 3;
        float width = Math.Max(96, MathF.Ceiling(TextWidth(Loc.Tr(label), 12)) + 20);
        PaperButton(label, C(right - width, top, width, 18), action);
    }

    /// <summary>
    /// A parchment-strip button with a subtle dark translucent frame and optional chevron icon.
    /// </summary>
    void PaperButton(string label, UiRect at, Action action, bool? down = null)
    {
        bool hovered = at.Contains(menu.Pointer.X, menu.Pointer.Y);
        var wash = new Vector4(20 / 255f, 8 / 255f, 6 / 255f, hovered ? 0.22f : 0.10f);
        var border = new Vector4(20 / 255f, 8 / 255f, 6 / 255f, hovered ? 0.42f : 0.24f);
        Rect(at, wash);
        Frame(at, border);

        UiRect textAt;
        if (down is { } arrowDown)
        {
            Arrow(at.X + 10 * menu.Scale, at.Y + at.Height / 2, arrowDown, hovered, size: 0.64f);
            textAt = new(at.X + 18 * menu.Scale, at.Y, at.Width - 22 * menu.Scale, at.Height);
        }
        else
        {
            textAt = new(at.X + 6 * menu.Scale, at.Y, at.Width - 12 * menu.Scale, at.Height);
        }

        Text(label, textAt, 12, PaperInk.On(menu.Player) with { W = hovered ? 1f : 0.86f }, "Center");
        menu.Hits.Add(new(at, action, Label: label));
    }

    /// <summary>
    /// A button that opens a list: its text, and the list's arrow against its right edge.
    /// </summary>
    internal void DropDown(string label, UiRect at, Action open, UiRect? clip = null, bool disabled = false)
    {
        Button(label, at, open, clip: clip, textInset: 20, disabled: disabled);
        Arrow(at.X + at.Width - 14 * menu.Scale, at.Y + at.Height / 2, true, !disabled && at.Contains(menu.Pointer.X, menu.Pointer.Y), clip,
            size: 0.78f);
    }

    /// <summary>
    /// A page-local filter field showing its prompt, or its text and native selection when being edited.
    /// </summary>
    internal void FilterBox(string id, string prompt, UiRect box, TextField field, bool focused, Action press, bool showPromptWhenFocused = false)
    {
        bool lit = focused || box.Contains(menu.Pointer.X, menu.Pointer.Y);
        Rect(box, new(0.06f, 0.05f, 0.04f, 0.95f));
        Rect(box with { Y = box.Y + box.Height - menu.Scale, Height = menu.Scale }, Brass with { W = lit ? 0.9f : 0.45f });
        menu.Hits.Add(new(box, press, Label: prompt));

        var textAt = box with { X = box.X + 7 * menu.Scale, Width = box.Width - 14 * menu.Scale };
        if (field.Text.Length == 0 && (!focused || showPromptWhenFocused))
        {
            var promptAt = focused ? textAt with { X = textAt.X + 4 * menu.Scale, Width = textAt.Width - 4 * menu.Scale } : textAt;
            Text(prompt, promptAt, 13.5f, MutedInk);
            if (!focused) return;
        }

        menu.Controls.Add(new(id, "EditBox", textAt, field.Text, "", "", true,
            new Dictionary<string, string>
            {
                ["Focused"] = focused ? "true" : "false",
                ["TextAlign"] = "Left VCenter",
                ["FontPixels"] = FontPixels(13.5f).ToString(CultureInfo.InvariantCulture),
                ["CaretIndex"] = field.Caret.ToString(CultureInfo.InvariantCulture),
                ["SelectionStart"] = field.SelectionStart.ToString(CultureInfo.InvariantCulture),
                ["SelectionLength"] = field.SelectionLength.ToString(CultureInfo.InvariantCulture),
            }, Vector4.Zero, LightInk, Pickable: false));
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
        float label = TextHeight(Loc.Tr(entry.Label), Math.Max(80, LabelColumnWidth - indent), entry.Depth > 0 ? 13.5f : RowLabelSize);
        float? hint = entry.Hint.Length > 0 ? TextHeight(Loc.Tr(entry.Hint), HintWidth(entry), RowHintSize) : null;
        return RowHeight(label, hint);
    }

    /// <summary>
    /// Native setting row height from measured text, including the padding and optional hint.
    /// </summary>
    internal static float RowHeight(float labelHeight, float? hintHeight = null) =>
        Math.Max(28, 2 * RowPadY + labelHeight + (hintHeight is { } hint ? 1 + hint : 0));

    /// <summary>
    /// A row's height with its picture.
    /// </summary>
    internal float EntryHeight(SettingsMenu.Entry entry) => RowHeight(entry) + (entry.Picture is null ? 0 : PictureGap + PictureHeight);

    /// <summary>
    /// Draws a row at <paramref name="y"/>: its card band, group header, name, reset link, hint and control.
    /// </summary>
    internal void DrawEntry(SettingsMenu.Entry entry, float y, bool lastInCard = true)
    {
        float row = RowHeight(entry), buttonY = y + (row - RowControlHeight) / 2;
        DrawFeatureBand(entry, y, row, lastInCard);
        if (!lastInCard && entry.Depth > 0)
            Rect(C(CardPadX + 12, y + EntryHeight(entry) - 1, menu.ContentWidth - CardPadX * 2 - 12, 1), MainInk with { W = 0.08f }, menu.Viewport);
        DrawPicture(entry, y, row);
        float indent = Indent(entry), labelSize = entry.Depth > 0 ? 13.5f : RowLabelSize;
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

        DrawFeatureCard(C(0, y, menu.ContentWidth, EntryHeight(entry)), menu.Viewport);
    }

    /// <summary>
    /// The background and rim of a standalone settings row.
    /// </summary>
    internal void DrawFeatureCard(UiRect card, UiRect? clip = null)
    {
        Rect(card, new(20 / 255f, 16 / 255f, 14 / 255f, 0.68f), clip);
        Frame(card, MainInk with { W = 0.12f }, clip);
    }

    /// <summary>
    /// The background and rim of a settings feature group or one band within it.
    /// </summary>
    internal void DrawGroupCard(UiRect band, UiRect? clip = null, bool top = true, bool bottom = true)
    {
        Rect(band, GroupTint, clip);
        Frame(band, GroupRim, clip, top: top, bottom: bottom);
    }

    /// <summary>
    /// A group's rows as one box, so its settings stand apart from the page: a faint warm tint inside one rim, opened by the header's top edge,
    /// closed by the last row's bottom edge, a hairline under the header (a row with no settings shown under it is a box of its own).
    /// </summary>
    void DrawGroupBand(SettingsMenu.Entry entry, float y, float row, bool lastInCard)
    {
        bool header = entry.Depth == 0;
        var band = C(0, y, menu.ContentWidth, header ? row : EntryHeight(entry));
        DrawGroupCard(band, menu.Viewport, top: header, bottom: lastInCard);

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
        // Something that does not work (Danger): its name and hint in red.
        var nameInk = entry.Danger ? DangerInk
            : entry.Changed ? Brass
            : entry.Depth == 0 ? LightInk
            : ChildInk;
        float nameHeight = entry.Hint.Length > 0 ? labelHeight + 1 : row - 2 * RowPadY;
        Text(entry.Label, C(CardPadX + indent, y + RowPadY, Math.Max(80, LabelColumnWidth - indent), nameHeight),
            labelSize, nameInk, clip: menu.Viewport, wrap: labelWrap);

        // The restart tag at the column's right end, a guide's link and the impact left of it.
        float tagRoom = DrawTag(entry, y);
        tagRoom += DrawHelpLink(entry, y, tagRoom);
        if (entry.Impact is { } impact)
            Text(impact, C(CardPadX, y + 3, LabelColumnWidth - tagRoom, 16), 12, ImpactInk(impact), "Right VCenter", menu.Viewport);
    }

    /// <summary>
    /// A row's guide link at the name column's right end, <paramref name="right"/> left of it, underlined; a click opens the guide in the
    /// browser. The width it takes, 0 without one.
    /// </summary>
    float DrawHelpLink(SettingsMenu.Entry entry, float y, float right)
    {
        if (entry.Help is not { } help) return 0;

        float width = MathF.Ceiling(TextWidth(Loc.Tr(HelpLinkText), 12)) + 4;
        var link = C(CardPadX + LabelColumnWidth - right - width, y + 3, width, 16);
        bool over = link.Contains(menu.Pointer.X, menu.Pointer.Y) && menu.Viewport.Contains(menu.Pointer.X, menu.Pointer.Y);
        var ink = over ? LightInk : Brass;
        Text(HelpLinkText, link, 12, ink, "Right VCenter", menu.Viewport);
        Rect(new(link.X, link.Y + link.Height - menu.Scale, link.Width, menu.Scale), ink with { W = 0.6f }, menu.Viewport);
        if (link.Intersect(menu.Viewport).Height >= link.Height - 1)
            menu.Hits.Add(new(link, () => BrowserLink.Open(help), Label: HelpLinkText + " " + entry.Label));

        return width + 6;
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
    /// The entry's tag (a restart due, a row the server decides) at the name column's right end, as wide as its text needs (filled once a
    /// restart is due); the width it takes, 0 without one.
    /// </summary>
    float DrawTag(SettingsMenu.Entry entry, float y)
    {
        if (entry.Tag is not { } tag) return 0;

        float width = Math.Max(TagWidth, MathF.Ceiling(TextWidth(Loc.Tr(tag), 12)) + 16);
        var plate = C(CardPadX + LabelColumnWidth - width, y + 3, width, 16);
        Rect(plate, entry.TagHot ? Brass : Brass with { W = 0.16f }, menu.Viewport);
        if (!entry.TagHot) Rect(plate with { Height = menu.Scale }, Brass with { W = 0.5f }, menu.Viewport);

        Text(tag, plate, 12, entry.TagHot ? new Vector4(0.08f, 0.07f, 0.05f, 1) : Brass, "HCenter VCenter", menu.Viewport);

        return width + 6;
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
            float hintHeight = TextHeight(Loc.Tr(entry.Hint), hintW, RowHintSize);
            Text(entry.Hint, C(CardPadX + indent, y + RowPadY + labelHeight + 1, hintW, hintHeight + 1), RowHintSize, HintInkOf(entry),
                "Left Top", menu.Viewport, wrap: true);
        }
    }

    /// <summary>
    /// The ink of <paramref name="entry"/>'s hint: red for something that does not work, brass for a warning, else the hint's.
    /// </summary>
    static Vector4 HintInkOf(SettingsMenu.Entry entry) => entry.Danger ? DangerInk : entry.Warn ? Brass : HintInk;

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
            Segmented(C(innerRight - w, y + (row - 20) / 2, w, 20), toggle.Get() ? 1 : 0, i => toggle.Set(i == 1), sides, entry.Locked);
        }
        else if (entry is { Segmented: true, Choice: { } sides })
        {
            string[] opts = [.. sides.Options()];
            float minW = opts.Length <= 2 ? seg2W : Compact ? 216 : 252;
            float segW = SegmentedWidth(opts, minW, segMaxW);
            Segmented(C(innerRight - segW, y + (row - 20) / 2, segW, 20), sides.Current(), sides.Choose, opts, entry.Locked);
        }
        else if (entry.Choice is { } choice)
        {
            DrawChoiceButton(choice, buttonY, innerRight, entry.Locked);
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
            Button(label.Length > 0 ? label : "Unbound", C(innerRight - ControlColumnWidth, buttonY, ControlColumnWidth, 22),
                () => menu.BeginBinding(binding), clip: menu.Viewport);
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
    void DrawChoiceButton(SettingsMenu.Choice choice, float buttonY, float innerRight, bool locked = false)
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
        }, menu.Viewport, locked);
    }

    /// <summary>
    /// A free-text row's box: its text as the row shows it (<see cref="TextEntry.Shown"/>), cut at the box's edge, or the text being typed; a
    /// click starts typing.
    /// </summary>
    void DrawTextBox(TextEntry entry, UiRect at)
    {
        Rect(at, new(0.06f, 0.05f, 0.04f, 0.95f), menu.Viewport);
        var textAt = at with { X = at.X + 6 * menu.Scale, Width = at.Width - 12 * menu.Scale };
        var clip = textAt.Intersect(menu.Viewport);
        if (menu.TextEdit.Edits(entry))
        {
            DrawTextEdit(entry, at, textAt, clip);
            return;
        }

        if (at.Contains(menu.Pointer.X, menu.Pointer.Y)) Rect(at, MainInk with { W = 0.06f }, menu.Viewport);
        Text(entry.Shown(entry.Get()), textAt, 13.5f, LightInk, "Left VCenter", clip, translate: false);
        if (at.Intersect(menu.Viewport).Height >= at.Height - 1) menu.Hits.Add(new(at, () => menu.TextEdit.Begin(entry, at)));
    }

    /// <summary>
    /// The box being typed in, its text with the caret and the selection: a text longer than the box slides left as far as the caret needs to
    /// stay inside it.
    /// </summary>
    void DrawTextEdit(TextEntry entry, UiRect at, UiRect textAt, UiRect clip)
    {
        var field = menu.TextEdit.Field;
        string shown = entry.Shown(field.Text);
        float slide = MathF.Max(0, TextWidth(shown[..field.Caret], 13.5f) * menu.Scale + 2 - textAt.Width);
        var slid = textAt with { X = textAt.X - slide, Width = textAt.Width + slide };

        menu.TextEdit.Bounds = at;
        menu.Controls.Add(new("settings-text", "EditBox", slid, shown, "", "", true,
            new Dictionary<string, string>
            {
                ["Focused"] = "true",
                ["TextAlign"] = "Left VCenter",
                ["FontPixels"] = FontPixels(13.5f).ToString(CultureInfo.InvariantCulture),
                ["SelectionStart"] = field.SelectionStart.ToString(CultureInfo.InvariantCulture),
                ["SelectionLength"] = field.SelectionLength.ToString(CultureInfo.InvariantCulture),
                ["CaretIndex"] = field.Caret.ToString(CultureInfo.InvariantCulture),
            }, Vector4.Zero, LightInk, Clip: clip, Pickable: false));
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
    /// A value marked on a slider's track with a hairline in every look: the "256 Squad Limit" mods' cap on the player squad and faction caps.
    /// </summary>
    static float? HairlineAt(string label) =>
        label is GamePages.MaxFactionSizeLabel or GamePages.MaxSquadSizeLabel or GamePages.MaxSquadsLabel ? Host.UserConfig.ModSquadLimit : null;

    /// <summary>
    /// The width of a hairline across a slider's track.
    /// </summary>
    float HairlineWidth => MathF.Max(1.5f, MathF.Round(1.5f * menu.Scale));

    /// <summary>
    /// A hairline across a slider's <paramref name="track"/> at <paramref name="x"/> (its left edge), standing out above and below the track.
    /// </summary>
    void Hairline(UiRect track, float x)
    {
        float tickH = MathF.Round(track.Height + 4 * menu.Scale);
        float tickY = track.Y - MathF.Round(2 * menu.Scale);
        Rect(new(x, tickY, HairlineWidth, tickH), FaithfulInk with { W = 0.72f }, menu.Viewport);
    }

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
        float trackH = hasQuickSwitch ? 8f : SliderLook.GrooveHeight;
        float trackY = hasQuickSwitch ? y + row - trackH - 3f : y + (row - trackH) / 2;
        var track = C(trackX, trackY, trackW, trackH);
        var hit = C(trackX - 6, trackY - 6, trackW + 12, trackH + 12);
        bool hovered = !entry.Locked && hit.Contains(menu.Pointer.X, menu.Pointer.Y) && menu.Viewport.Contains(menu.Pointer.X, menu.Pointer.Y);

        SliderControls.Groove(menu.Controls, track, slider.Fraction, entry.Locked, menu.Scale, menu.Viewport);

        // In Faithful look, highlight the original game's default range on the track without capping the slider.
        if (faithfulLook && FaithfulRangeOf(slider.Label) is { } range)
        {
            float f0 = slider.FractionOf(range.Min), f1 = slider.FractionOf(range.Max);
            float rx = MathF.Round(track.X + f0 * track.Width);
            float rw = MathF.Max(2, MathF.Round((f1 - f0) * track.Width));
            Rect(new(rx, track.Y + 1f, rw, MathF.Max(1f, track.Height - 2f)), FaithfulInk with { W = 0.28f }, menu.Viewport);
            Hairline(track, rx);
            Hairline(track, rx + rw - HairlineWidth);
        }

        if (HairlineAt(slider.Label) is { } marked)
        {
            float centre = track.X + slider.FractionOf(marked) * track.Width;
            Hairline(track, MathF.Round(centre - HairlineWidth / 2));
        }

        if (slider.Faithful is { } faithful) RemasterMark(slider, faithful, track, FaithfulInk);
        if (!faithfulLook && slider.Meitou is { } meitou) RemasterMark(slider, meitou, track, Brass);
        if (hasQuickSwitch)
        {
            DrawQuickSwitch(slider, slider.Faithful!.Value, slider.Meitou!.Value, trackX, trackW, y, entry.Locked);
        }

        SliderControls.Knob(menu.Controls, track, slider.Fraction, entry.Locked, hovered, Meitou, menu.Scale, menu.Viewport);
        // A locked slider (a mode's value, SettingModes) shows its value but takes no drag, key or typed value.
        if (entry.Locked) return;

        if (hit.Intersect(menu.Viewport).Height >= hit.Height - 1) menu.Hits.Add(new(hit, () => { }, slider, track, entry.Label));
        if (valueAt.Intersect(menu.Viewport).Height >= valueAt.Height - 1) menu.Hits.Add(new(valueAt, () => menu.BeginNumber(slider, valueAt)));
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
        SliderControls.ValueBox(menu.Controls, valueAt, hovered, menu.Scale, menu.Viewport);

        var textAt = valueAt with { X = valueAt.X + 5 * menu.Scale, Width = valueAt.Width - 10 * menu.Scale };
        // A value in words ("Automatic") is translated, a number is not.
        string value = slider.Display;
        bool words = value.AsSpan().IndexOfAnyInRange('0', '9') < 0;
        Text(value, textAt, 13, entry.Locked ? MutedInk : LightInk, "Right VCenter", menu.Viewport, translate: words);
    }

    /// <summary>
    /// The switch between the game's value and Meitou's for a slider, the one it is at marked.
    /// </summary>
    void DrawQuickSwitch(Rendering.Frame.Slider slider, float f, float m, float trackX, float trackW, float y, bool locked)
    {
        // The quick switch: jump to the game's value or Meitou's; the one the slider is at is marked.
        float now = slider.Get(), near = 0.002f * (slider.Max - slider.Min);
        int at = MathF.Abs(now - m) <= near ? 1 : MathF.Abs(now - f) <= near ? 0 : -1;
        float quickW = Math.Min(SegmentedWidth(["Faithful", "Meitou"], 136, 176), trackW);
        Segmented(C(trackX, y + 2, quickW, 16), at, i => slider.Set(i == 1 ? m : f), ["Faithful", "Meitou"], locked);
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
    /// A compact Faithful | Meitou switch. The selected half (0 Faithful, 1 Meitou, -1 neither) uses the pressed button skin.
    /// </summary>
    internal void Segmented(UiRect at, int selected, Action<int> choose, string faithful = "Faithful", string meitou = "Meitou") =>
        Segmented(at, selected, choose, [faithful, meitou]);

    /// <summary>
    /// A switch with any number of parts, such as Off | On or Off | Faithful | Meitou.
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

        Surface(drawn, "button", selected: chosen || pressed, hover: false, clip: menu.Viewport);
        if (hover > 0 && !chosen)
        {
            int first = menu.Controls.Count;
            Surface(drawn, "button", selected: false, hover: true, clip: menu.Viewport);
            menu.Motion.Opacity(first, hover);
        }

        var ink = chosen && choose is not null ? LightInk : Vector4.Lerp(MainInk, LightInk, hover);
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

        _choiceProgress = menu.Motion.Advance(_choiceProgress, 0.1f);
        int first = menu.Controls.Count;
        menu.Hits.Clear();
        var options = choice.Options();
        int count = Math.Min(ChoiceVisibleRows, options.Count);
        menu.ChoiceScroll = Math.Clamp(menu.ChoiceScroll, 0, Math.Max(0, options.Count - count));
        bool searchable = choice.Filter is not null;
        var at = ChoiceBounds(options.Count, searchable);
        bool scrollable = options.Count > count;
        float rowsTop = at.Y + (5 + (searchable ? ChoiceFilterHeight : 0)) * menu.Scale;
        Surface(at, "window");
        if (choice.Filter is { } filter)
        {
            var box = ChoiceFilterBounds(options.Count);
            FilterBox("choice-filter", "Search", box, filter, true, () => menu.PressTextField(filter, box, menu.Pointer),
                showPromptWhenFocused: true);
            if (count == 0)
                Text("No matches", new(at.X, rowsTop, at.Width, 20 * menu.Scale), 13, MutedInk, "Center");
        }

        for (int i = 0; i < count; i++)
        {
            int index = menu.ChoiceScroll + i;
            var optionAt = new UiRect(at.X + 5 * menu.Scale, rowsTop + i * ChoiceRowHeight * menu.Scale,
                at.Width - (scrollable ? 25 : 10) * menu.Scale, 20 * menu.Scale);

            // An option that cannot be chosen is greyed text with no click target.
            if (!choice.Allows(index))
            {
                Text(options[index], optionAt, 13, MutedInk, "Center", translate: false);
                continue;
            }

            Button(options[index], optionAt,
                () =>
                {
                    choice.Choose(index);
                    menu.ActiveChoice = null;
                    menu.Focus = -1;
                }, index == menu.ChoiceSelection);
        }

        if (scrollable)
        {
            float row = ChoiceRowHeight * menu.Scale;
            menu.DrawScrollbar(ChoiceScrollTrack(options.Count, searchable), (options.Count - count) * row, menu.ChoiceScroll * row, choice: true);
        }
        menu.Motion.Opacity(first, MenuMotion.Ease(_choiceProgress));
    }

    /// <summary>
    /// Bounds of a drop-down below its anchor, kept within the settings window.
    /// </summary>
    UiRect ChoiceBounds(int optionCount, bool searchable)
    {
        int count = Math.Min(ChoiceVisibleRows, optionCount);
        if (searchable) count = Math.Max(1, count);

        float header = searchable ? ChoiceFilterHeight : 0;
        float h = (count * ChoiceRowHeight + 10 + header) * menu.Scale;
        float maxHeight = searchable ? (ChoiceVisibleRows * ChoiceRowHeight + 10 + header) * menu.Scale : h;
        float y = Math.Min(ChoiceAnchor.Y + ChoiceAnchor.Height + 4 * menu.Scale,
            menu.Bounds.Y + menu.Bounds.Height - 20 * menu.Scale - maxHeight);
        return new(ChoiceAnchor.X, y, ChoiceAnchor.Width, h);
    }

    /// <summary>
    /// The searchable drop-down's text field, above its results.
    /// </summary>
    internal UiRect ChoiceFilterBounds(int optionCount)
    {
        var at = ChoiceBounds(optionCount, true);
        return new(at.X + 5 * menu.Scale, at.Y + 5 * menu.Scale, at.Width - 10 * menu.Scale, 25 * menu.Scale);
    }

    /// <summary>
    /// The drop-down scrollbar's resting track, inside its right edge and aligned with its options.
    /// </summary>
    internal UiRect ChoiceScrollTrack(int optionCount, bool searchable)
    {
        var at = ChoiceBounds(optionCount, searchable);
        float header = searchable ? ChoiceFilterHeight * menu.Scale : 0;
        return new(at.X + at.Width - 12 * menu.Scale, at.Y + 5 * menu.Scale + header, 4 * menu.Scale, at.Height - 10 * menu.Scale - header);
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
        menu.Controls.Add(new("settings-message", "TextBox", R(mx + 20, my + 46, mw - 40, 84), Loc.Tr(body), "", "", true,
            new Dictionary<string, string>
            {
                ["WordWrap"] = "true",
                ["FontPixels"] = FontPixels(14.5f).ToString(CultureInfo.InvariantCulture),
            }, Vector4.Zero, MainInk, Pickable: false, TextScale: FontTextScale(14.5f)));
        Button("Cancel", R(mx + mw - 266, my + mh - 42, 114, 26), cancel);
        if (confirm is not null) Button("Confirm", R(mx + mw - 144, my + mh - 42, 124, 26), confirm, primary: true);
    }
}
