using System.Globalization;
using System.Numerics;
using Meitou.Data.Save;
using Meitou.Data.Textures;
using Meitou.Data.Ui;
using Meitou.Game.Ui;
using Meitou.Modding;

namespace Meitou.Game.Title;

/// <summary>
/// The Meitou title's main menu, after the Meitou UI kit (docs/meitou-ui.md, "Layout and states"): a stack 320 wide, 56 from the left and 36
/// from the bottom of a 1600×900 frame, scaled with the height. On top, the save card: worn paper with its dark edge and a drop shadow, the
/// CONTINUE with an ENTER key badge, a katana ornament on top, and the save's name, day and member count. Below it, plate buttons (the game's
/// Button1Skin at 70% brightness, the pushed skin at 85% under the mouse) with the order-sprite icons. The surfaces are baked once per size
/// from crops of the game's Kenshi_UI.png (rounded corners, edges and shadow included) and drawn as images; the original title's buttons
/// stay in place, invisible, as the hit targets, so input is the faithful screen's.
/// </summary>
sealed class TitleMenu(PlayerInterface player)
{
    /// <summary>
    /// An upper-case button or title (<c>NEW GAME</c>, <c>YES</c>) in the active language: the catalog's message of the same text (<c>CONTINUE</c> is
    /// one), else of its capitalised form (<c>New game</c>) in upper case. Text that is not a message is unchanged.
    /// </summary>
    internal static string UpperTr(string upper)
    {
        if (!Loc.Translating || upper.Length == 0) return upper;
        string exact = Loc.Tr(upper);
        if (exact != upper) return exact;
        string plain = char.ToUpperInvariant(upper[0]) + upper[1..].ToLowerInvariant();
        string translated = Loc.Tr(plain);
        return translated == plain ? upper : translated.ToUpperInvariant();
    }

    /// <summary>
    /// The texture names of the menu's surfaces: the card, the katana ornament, the backing plate, the forged buttons, the key chip and the vignette.
    /// </summary>
    const string MenuCard = "meitou:menu:card:v6", MenuCardHover = "meitou:menu:card-hover:v6",
        MenuKatana = "meitou:menu:katana:v3", MenuPanel = "meitou:menu:panel:v2", MenuPlate = "meitou:menu:plate:v4",
        MenuPlateHover = "meitou:menu:plate-hover:v4", MenuKey = "meitou:menu:key:v5", MenuVignette = "meitou:menu:vignette";

    /// <summary>
    /// The kit's numbers at 1600×900.
    /// </summary>
    const float MenuLeft = 48, MenuBottom = 32, MenuWidth = 286, MenuButton = 31, MenuGap = 3, MenuExitGap = 6,
        MenuCardGap = 15, MenuCardHeight = 50, MenuShadow = 8, MenuPanelPad = 6;

    /// <summary>
    /// The title's buttons and the catalog messages their captions are (FUN_140918ef0, upper-cased).
    /// </summary>
    internal static readonly (string Widget, string Caption)[] TitleCaptions =
    [
        ("ContinueButton", "Continue"), ("NewGameButton", "New game"), ("LoadGameButton", "Load game"), ("ImportGameButton", "Import game"),
        (Multiplayer.MultiplayerLayouts.TitleButton, "Multiplayer (experimental)"), ("ReplaysButton", "Replays"), ("OptionsButton", "Options"),
        ("ExtrasButton", "Extras"), ("CreditsButton", "Credits"), ("ExitButton", "Exit"),
    ];

    /// <summary>
    /// The Esc menu's buttons and the catalog messages their captions are (FUN_1409180e0, upper-cased; the layout's own "EXIT GAME" is replaced).
    /// </summary>
    internal static readonly (string Widget, string Caption)[] MenuCaptions =
    [
        ("NewGameButton", "New game"), ("SaveGameButton", "Save game"), ("LoadGameButton", "Load game"), ("ReplaysButton", "Replays"),
        ("OptionsButton", "Options"), ("ExitGameButton", "Exit"), ("ResumeButton", "Resume"),
    ];

    /// <summary>
    /// The Meitou menu's buttons below the card: widget, caption and icon crop in the UI atlas. Import game is omitted when merged into the Meitou
    /// Load dialog.
    /// </summary>
    static readonly (string Widget, string Caption, UiRect Icon)[] MenuButtons =
    [
        ("NewGameButton", "NEW GAME", new(108, 88, 33, 37)), ("LoadGameButton", "LOAD GAME", new(222, 90, 32, 23)),
        ("ImportGameButton", "IMPORT GAME", new(73, 88, 32, 32)),   // pic_PointerPickupItem
        (Multiplayer.MultiplayerLayouts.TitleButton, "MULTIPLAYER (EXPERIMENTAL)", new(165, 0, 31, 36)),
        ("ReplaysButton", "REPLAYS", new(80, 120, 38, 32)),
        ("OptionsButton", "OPTIONS", new(146, 88, 34, 37)), ("ExtrasButton", "EXTRAS", new(108, 88, 33, 37)),
        ("CreditsButton", "CREDITS", new(49, 0, 44, 36)),
        ("ExitButton", "EXIT", new(202, 126, 30, 36)),
    ];

    /// <summary>
    /// A colour from 0-255 channels.
    /// </summary>
    static Vector4 Hex(int r, int g, int b, float a = 1) => new(r / 255f, g / 255f, b / 255f, a);

    /// <summary>
    /// The kit's inks: main, light, title and danger (text on paper takes PaperInk).
    /// </summary>
    static readonly Vector4 InkMain = Hex(175, 166, 139), InkLight = Hex(217, 206, 184), InkTitle = Hex(73, 38, 32),
        InkDanger = Hex(224, 114, 94);

    /// <summary>
    /// The scale the menu's surfaces were baked at (<see cref="MenuArtReady"/>).
    /// </summary>
    float _menuArtScale;

    /// <summary>
    /// Aspect ratio (width / height) of <see cref="MenuKatana"/>; 0 when unavailable.
    /// </summary>
    float _katanaAspect;

    /// <summary>
    /// Each button's hover progress (0..1) and when it was last updated (Stopwatch).
    /// </summary>
    Dictionary<string, (float Progress, long At)>? _menuHover;

    /// <summary>
    /// The tight icon box per atlas crop (<see cref="TightIconBounds"/>).
    /// </summary>
    readonly Dictionary<UiRect, UiRect> _menuIconBounds = [];

    /// <summary>
    /// The Continue card's save (the newest: folder and time written) and its info, read again when the save changes.
    /// </summary>
    (string Folder, DateTime Modified, SaveSlotInfo? Info) _continueInfo;

    /// <summary>
    /// The load's game data and level file problems (<see cref="GameDatabase.Issues"/>, <see cref="WorldLevelData.Issues"/>); listed in log.txt.
    /// </summary>
    public int DataProblems { get; set; }

    /// <summary>
    /// The loaded mods and their problems, for the Settings MODS page; null without game data.
    /// </summary>
    public ModReport? Mods { get; set; }

    /// <summary>
    /// The texture name of the title's wordmark.
    /// </summary>
    internal const string TitleLogoTexture = "meitou:title-logo";

    /// <summary>
    /// Makes the Meitou title's wordmark (<see cref="TitleLogo"/>); asked once, null keeps the plain lettering.
    /// </summary>
    public Func<RgbaImage?>? TitleLogoSource { get; set; }

    /// <summary>
    /// The wordmark, made once from <see cref="TitleLogoSource"/>.
    /// </summary>
    Lazy<RgbaImage?>? _titleLogo;

    /// <summary>
    /// The kit's scale for this frame: 1 at 900 pixels high.
    /// </summary>
    float MenuScale => player.Height / 900f;

    /// <summary>
    /// Button <paramref name="name"/>'s eased hover progress (0..1), moved towards <paramref name="hovered"/> over 0.16 s.
    /// </summary>
    float TitleHover(string name, bool hovered)
    {
        var states = _menuHover ??= [];
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        states.TryGetValue(name, out var previous);
        float dt = previous.At == 0 ? 0 : Math.Clamp((float)System.Diagnostics.Stopwatch.GetElapsedTime(previous.At, now).TotalSeconds, 0, 0.05f);
        float progress = Ui.Kit.KitMotion.Advance(previous.Progress, dt, hovered ? 0.16f : -0.16f, player.NoAnimations);
        states[name] = (progress, now);
        return progress * progress * (3 - 2 * progress);
    }

    /// <summary>
    /// Where each title button goes (the card first when there is a save), for the bindings and the drawing alike.
    /// </summary>
    internal Dictionary<string, UiRect> MenuLayout(bool card, bool includeImport = false)
    {
        float s = MenuScale, x = MenuLeft * s, w = MenuWidth * s, y = player.Height - MenuBottom * s - MenuButton * s;
        var at = new Dictionary<string, UiRect>(StringComparer.Ordinal) { ["ExitButton"] = new(x, y, w, MenuButton * s) };
        y -= MenuExitGap * s;
        for (int i = MenuButtons.Length - 2; i >= 0; i--)
        {
            if (!includeImport && MenuButtons[i].Widget == "ImportGameButton") continue;

            y -= (MenuGap + MenuButton) * s;
            at[MenuButtons[i].Widget] = new(x, y, w, MenuButton * s);
        }

        if (card) at["ContinueButton"] = new(x, y - (MenuCardGap + MenuCardHeight) * s, w, MenuCardHeight * s);
        return at;
    }

    /// <summary>
    /// Replaces the title buttons' looks with the kit's (their bounds and actions stay, invisible) and makes Continue the screen's default, so Enter
    /// continues. Falls back to the plain buttons until the art is baked.
    /// </summary>
    internal void MeitouTitleMenu(List<UiControl> controls)
    {
        if (!MenuArtReady()) return;
        float s = MenuScale;
        var art = new List<UiControl>();
        UiControl Image(string name, UiRect at, string texture, string? rect = null, string? colour = null)
        {
            var p = new Dictionary<string, string> { ["ImageTexture"] = texture };
            if (rect is not null) p["ImageRect"] = rect;
            if (colour is not null) p["Colour"] = colour;
            return new(name, "ImageBox", at, "", "", "", true, p, Vector4.Zero, Pickable: false);
        }

        UiControl Text(string name, UiRect at, string text, float pixels, Vector4 colour, string align = "Left VCenter") =>
            new(name, "TextBox", at, text, "", "", true, new Dictionary<string, string> { ["TextAlign"] = align }, Vector4.Zero, colour,
                Pickable: false, TextScale: pixels * s / 16);

        UiControl Fill(string name, UiRect at, Vector4 colour) =>
            new(name, "Panel", at, "", "", "", true, new Dictionary<string, string>(), colour, Pickable: false);

        void AddBorder(string prefix, UiRect r, Vector4 rim, float topHighlightAlpha)
        {
            float line = MathF.Max(1, MathF.Round(s));
            art.Add(Fill(prefix + "T", r with { Height = line }, rim));
            art.Add(Fill(prefix + "B", r with { Y = r.Y + r.Height - line, Height = line }, rim));
            art.Add(Fill(prefix + "L", r with { Width = line }, rim));
            art.Add(Fill(prefix + "R", r with { X = r.X + r.Width - line, Width = line }, rim));
            if (topHighlightAlpha > 0)
            {
                art.Add(Fill(prefix + "H", new(r.X + line, r.Y + line, MathF.Max(0, r.Width - line * 2), line),
                    InkLight with { W = topHighlightAlpha }));
            }
        }

        // The vignette behind the stack (kit: an ellipse 620×470 at 4% across, on the bottom edge).
        var vignette = new UiRect(0, player.Height - 470 * 0.8f * s, player.Width * 0.04f + 620 * 0.8f * s, 470 * 0.8f * s);
        art.Add(Image("MeitouMenuVignette", vignette, MenuVignette));

        var panel = AddMenuBacking(controls, art, s);

        for (int i = 0; i < controls.Count; i++)
        {
            var c = controls[i];
            if (c.Type != "Button") continue;
            var b = c.Bounds;
            bool hover = c.Enabled && b.Contains(player.Mouse.X, player.Mouse.Y);
            float hoverAmount = TitleHover(c.Name, hover);
            if (c.Name == "ContinueButton")
            {
                float pad = MenuPanelPad * s;
                var card = new UiRect(b.X - pad, b.Y, b.Width + pad * 2, b.Height);
                float m = MenuShadow * s;
                var cardBounds = new UiRect(card.X - m, card.Y - m, card.Width + 2 * m, card.Height + 2 * m);
                art.Add(Image("MeitouMenuCard", cardBounds, MenuCard));
                if (hoverAmount > 0) art.Add(Image("MeitouMenuCardHover", cardBounds, MenuCardHover,
                    colour: FormattableString.Invariant($"1 1 1 {hoverAmount}")));
                if (_katanaAspect > 0)
                {
                    float kh = 18 * s;
                    float kw = kh * _katanaAspect;
                    art.Add(Image("MeitouMenuKatana", new(card.X + 18 * s, card.Y - kh + 2 * s, kw, kh), MenuKatana));
                }

                string line = ContinueText();
                var paperInk = PaperInk.On(player);
                bool darkPaper = paperInk.X > 0.5f;
                var metaInk = darkPaper ? paperInk with { W = 0.78f } : InkTitle;
                art.Add(Text("MeitouMenuContinue", new(card.X + 14 * s, card.Y + 7 * s, card.Width - 74 * s, 20 * s), UpperTr("CONTINUE"), 17.5f, paperInk));
                art.Add(Image("MeitouMenuKey", new(card.X + card.Width - 58 * s, card.Y + 9 * s, 44 * s, 16 * s), MenuKey));
                art.Add(Text("MeitouMenuKeyText", new(card.X + card.Width - 58 * s, card.Y + 9 * s, 44 * s, 16 * s), "ENTER", 10, InkLight, "Center"));
                art.Add(Text("MeitouMenuSaveLine", new(card.X + 14 * s, card.Y + 29 * s, card.Width - 28 * s, 14 * s), line, 11.5f, metaInk));
                controls[i] = Hollow(c) with { Bounds = card, Properties = new Dictionary<string, string>(c.Properties) { ["DefaultAction"] = "true" } };
                continue;
            }

            if (Array.FindIndex(MenuButtons, m => m.Widget == c.Name) is not (>= 0 and var index)) continue;
            var (_, caption, icon) = MenuButtons[index];
            bool isExit = c.Name == "ExitButton";
            if (isExit)
            {
                float ruleY = b.Y - (MenuGap + MenuExitGap) * 0.5f * s;
                art.Add(Fill("MeitouMenuExitRule", new(b.X + 4 * s, ruleY, b.Width - 8 * s, MathF.Max(1, MathF.Round(s))),
                    InkMain with { W = 0.16f }));
            }

            art.Add(Image("MeitouMenuPlate" + index, b, MenuPlate, colour: c.Enabled ? null : "0.65 0.65 0.65 1"));
            if (hoverAmount > 0) art.Add(Image("MeitouMenuPlateHover" + index, b, MenuPlateHover,
                colour: FormattableString.Invariant($"1 1 1 {hoverAmount}")));

            var rim = !c.Enabled
                ? InkMain with { W = 0.09f }
                : Vector4.Lerp(InkMain with { W = 0.16f }, isExit ? InkDanger with { W = 0.45f } : InkLight with { W = 0.30f }, hoverAmount);
            AddBorder("MeitouMenuRim" + index, b, rim, c.Enabled ? 0.08f : 0f);

            // Use the sprite's tight visible box (stray pixels from neighbouring sprites dropped), fit it into the shared 18×16 slot
            // without upscaling, and centre it on the slot.
            var tight = TightIconBounds(icon);
            float fit = Math.Min(1f, Math.Min(18 / tight.Width, 16 / tight.Height)) * s;
            float iconX = b.X + 20 * s - tight.Width * fit / 2;
            float iconY = b.Y + b.Height / 2 - tight.Height * fit / 2 + 0.5f * s;
            string crop = FormattableString.Invariant($"{tight.X} {tight.Y} {tight.Width} {tight.Height}");
            string iconColour = FormattableString.Invariant($"1 1 1 {0.78f + 0.22f * hoverAmount}");
            art.Add(Image("MeitouMenuIcon" + index, new(iconX, iconY, tight.Width * fit, tight.Height * fit), "Kenshi_UI.png", crop, iconColour));
            var ink = !c.Enabled ? Hex(119, 119, 119) : Vector4.Lerp(InkMain, isExit ? InkDanger : InkLight, hoverAmount);
            var labelBounds = new UiRect(b.X + 40 * s, b.Y, b.Width - 48 * s, b.Height);
            art.Add(Text("MeitouMenuLabel" + index, labelBounds, UpperTr(caption), 13.5f, ink));
            controls[i] = Hollow(c);
        }

        if (panel.Width > 0 && ChristmasLights.Ready(player))
            art.Add(Image("MeitouMenuLights", ChristmasLights.Frame(panel, s), ChristmasLights.Texture, ChristmasLights.TitleCrop));

        // Drawn first: the buttons themselves are only hit targets now.
        controls.InsertRange(0, art);
    }

    /// <summary>
    /// Places the rust plate behind the option stack and returns its rim without the shadow or separate Continue card.
    /// </summary>
    static UiRect AddMenuBacking(List<UiControl> controls, List<UiControl> art, float s)
    {
        var stackButtons = controls
            .Where(c => c.Type == "Button" && c.Name != "ContinueButton")
            .Where(c => Array.Exists(MenuButtons, m => m.Widget == c.Name))
            .ToList();

        if (stackButtons.Count == 0) return default;

        float pad = MenuPanelPad * s, shadowM = 16 * s;
        float left = stackButtons.Min(b => b.Bounds.X) - pad;
        float top = stackButtons.Min(b => b.Bounds.Y) - pad;
        float right = stackButtons.Max(b => b.Bounds.X + b.Bounds.Width) + pad;
        float bottom = stackButtons.Max(b => b.Bounds.Y + b.Bounds.Height) + pad;
        var panelBounds = new UiRect(left - shadowM, top - shadowM, right - left + shadowM * 2, bottom - top + shadowM * 2);
        var panelProps = new Dictionary<string, string>
        {
            ["ImageTexture"] = MenuPanel,
            ["ImageBorder"] = Settings.SettingsMenuArt.WindowBorder.ToString(CultureInfo.InvariantCulture),
            ["ImageBorderScale"] = (s / Settings.SettingsMenuArt.WindowDensity).ToString(CultureInfo.InvariantCulture),
        };
        art.Add(new("MeitouMenuBacking", "ImageBox", panelBounds, "", "", "", true, panelProps, Vector4.Zero, Pickable: false));

        return new(left, top, right - left, bottom - top);
    }

    /// <summary>
    /// The title's notice of <see cref="DataProblems"/>, bottom right (a missing mod or a data conflict would otherwise look like a clean install).
    /// </summary>
    internal void AddDataProblems(List<UiControl> controls)
    {
        if (DataProblems == 0) return;

        float s = MenuScale;
        string text = DataProblems == 1 ? "1 game data problem, see log.txt" : $"{DataProblems} game data problems, see log.txt";
        var bounds = new UiRect(player.Width - 420 * s, player.Height - MenuBottom * s - 20 * s, 400 * s, 20 * s);
        controls.Add(new("MeitouDataProblems", "TextBox", bounds, text, "", "", true,
            new Dictionary<string, string> { ["TextAlign"] = "Right VCenter" }, Vector4.Zero, InkDanger, Pickable: false, TextScale: 13 * s / 16));
    }

    /// <summary>
    /// A title button with nothing drawn: no skin, caption or background, the same bounds and action.
    /// </summary>
    static UiControl Hollow(UiControl c) => c with { Skin = "", Caption = "", Background = Vector4.Zero };

    /// <summary>
    /// The tight box of a button's icon in the atlas, cached per crop.
    /// </summary>
    UiRect TightIconBounds(UiRect icon)
    {
        if (_menuIconBounds.TryGetValue(icon, out var cached)) return cached;
        if (player.UiAtlas() is not { } atlas) return icon;

        return _menuIconBounds[icon] = VisibleBounds(atlas, icon);
    }

    /// <summary>
    /// The tight box around an atlas crop's visible sprite: pixels with alpha ≥ 40 grouped into 8-connected blobs, blobs smaller than a tenth of the
    /// biggest dropped (stray pixels from neighbouring sprites), the rest unioned. Falls back to the crop itself.
    /// </summary>
    static UiRect VisibleBounds(RgbaImage atlas, UiRect crop)
    {
        int left = Math.Max(0, (int)MathF.Floor(crop.X)), top = Math.Max(0, (int)MathF.Floor(crop.Y));
        int right = Math.Min(atlas.Width, (int)MathF.Ceiling(crop.X + crop.Width));
        int bottom = Math.Min(atlas.Height, (int)MathF.Ceiling(crop.Y + crop.Height));
        int w = right - left, h = bottom - top;
        if (w <= 0 || h <= 0) return crop;
        bool Solid(int x, int y) => atlas.Pixels[((top + y) * atlas.Width + left + x) * 4 + 3] >= 40;

        var seen = new bool[w * h];
        var blobs = new List<(int Count, int X0, int Y0, int X1, int Y1)>();
        var stack = new Stack<(int X, int Y)>();
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                if (seen[y * w + x] || !Solid(x, y)) continue;
                int count = 0, x0 = x, y0 = y, x1 = x, y1 = y;
                seen[y * w + x] = true;
                stack.Push((x, y));
                while (stack.Count > 0)
                {
                    var (cx, cy) = stack.Pop();
                    count++;
                    x0 = Math.Min(x0, cx);
                    y0 = Math.Min(y0, cy);
                    x1 = Math.Max(x1, cx);
                    y1 = Math.Max(y1, cy);
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int nx = cx + dx, ny = cy + dy;
                            if (nx < 0 || ny < 0 || nx >= w || ny >= h || seen[ny * w + nx] || !Solid(nx, ny)) continue;
                            seen[ny * w + nx] = true;
                            stack.Push((nx, ny));
                        }
                }

                blobs.Add((count, x0, y0, x1, y1));
            }
        if (blobs.Count == 0) return crop;
        int biggest = blobs.Max(b => b.Count);
        var kept = blobs.Where(b => b.Count * 10 >= biggest).ToList();
        int minX = kept.Min(b => b.X0), minY = kept.Min(b => b.Y0), maxX = kept.Max(b => b.X1), maxY = kept.Max(b => b.Y1);
        return new(left + minX, top + minY, maxX - minX + 1, maxY - minY + 1);
    }

    /// <summary>
    /// The save card's summary line, from the save Continue loads: "Save | Day N | M members".
    /// </summary>
    string ContinueText()
    {
        if (player.Frontend.ContinueSlot is not { } slot) return "";
        if (_continueInfo.Folder != slot.Folder || _continueInfo.Modified != slot.ModifiedUtc)
        {
            SaveSlotInfo? info = null;
            try
            {
                info = SaveCatalog.ReadInfo(slot, Multiplayer.PlayerKeyFile.KnownIdentity);
            }
            catch (Exception e) when (SaveCatalog.IsReadError(e))
            {
            }

            _continueInfo = (slot.Folder, slot.ModifiedUtc, info);
        }

        if (_continueInfo.Info is not { } i) return slot.Name;
        string members = $"{i.Members} {(i.Members == 1 ? "member" : "members")}";
        return string.Join(" | ", new[] { slot.Name, $"Day {i.Day}", members }.Where(p => !string.IsNullOrWhiteSpace(p)));
    }

    /// <summary>
    /// Whether the menu's surfaces are on the GPU at this frame's size; bakes and uploads them when not (the atlas is read once).
    /// </summary>
    bool MenuArtReady()
    {
        if (player.UiTextures is not { } textures) return false;

        float s = MenuScale;
        if (_menuArtScale == s && textures.HasTexture(MenuPlateHover)) return true;
        if (player.UiAtlas() is not { } uiAtlas) return false;

        int W(float v) => Math.Max(1, (int)MathF.Round(v * s));

        var paper = MenuArt.PaperCrop;
        int cardW = W(MenuWidth + MenuPanelPad * 2), cardH = W(MenuCardHeight);
        textures.SetImage(MenuCard, MenuArt.Card(uiAtlas, paper, cardW, cardH, s, MenuShadow * s, 1, cornerRadius: 4, shadowSpread: 6, wearWidth: 5), srgb: false);
        textures.SetImage(MenuCardHover, MenuArt.Card(uiAtlas, paper, cardW, cardH, s, MenuShadow * s, 1.1f, cornerRadius: 4, shadowSpread: 6, wearWidth: 5), srgb: false);
        if (Rendering.Ui.MeitouAtlas.BuildKatanaTexture(uiAtlas, player.UiResources) is { } katanaCrop)
        {
            textures.SetImage(MenuKatana, katanaCrop, srgb: false);
            _katanaAspect = katanaCrop.Width / (float)Math.Max(katanaCrop.Height, 1);
        }

        // Unified dark rust backing plate (matching SettingsMenuArt.WindowSurface).
        float d = Settings.SettingsMenuArt.WindowDensity;
        textures.SetImage(MenuPanel, MenuArt.WindowSurface(uiAtlas, (int)(224 * d), (int)(144 * d), d), srgb: false);

        // Button1Skin: crisp forged square-cornered plates (matching SettingsCanvas.Button).
        var plateSkin = MenuArt.ButtonSkin(uiAtlas, pushed: false);
        textures.SetImage(MenuPlate, MenuArt.Plate(uiAtlas, plateSkin, W(MenuWidth), W(MenuButton), s, 0.76f, cornerRadius: 0), srgb: false);
        textures.SetImage(MenuPlateHover, MenuArt.Plate(uiAtlas, plateSkin, W(MenuWidth), W(MenuButton), s, 0.92f, cornerRadius: 0), srgb: false);
        textures.SetImage(MenuKey, MenuArt.Chip(W(44), W(16), 2 * s, Hex(18, 12, 10, 0.85f), Hex(217, 206, 184, 0.35f)), srgb: false);
        textures.SetImage(MenuVignette, MenuArt.Vignette(256, 160), srgb: false);
        _menuArtScale = s;
        return true;
    }

    #region Title logo

    /// <summary>
    /// Whether the wordmark can be drawn; the first ask makes it and hands it to the texture store.
    /// </summary>
    internal bool TitleLogoReady()
    {
        if (player.UiTextures is not { } textures || TitleLogoSource is not { } source) return false;
        if (textures.HasTexture(TitleLogoTexture)) return true;
        _titleLogo ??= new(source);
        if (_titleLogo.Value is not { } image) return false;
        textures.SetImage(TitleLogoTexture, image);
        return true;
    }

    /// <summary>
    /// The wordmark's texture goes while the title is closed (its image stays, so it is uploaded again when the title opens).
    /// </summary>
    internal void ReleaseTitleLogo()
    {
        if (player.UiTextures is { } textures && textures.HasTexture(TitleLogoTexture)) textures.Forget(TitleLogoTexture);
    }

    #endregion
}