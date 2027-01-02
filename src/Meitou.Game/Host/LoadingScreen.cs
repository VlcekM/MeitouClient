using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Meitou.Data;
using Meitou.Data.Ogre;
using Meitou.Data.Textures;
using Meitou.Data.Ui;
using Meitou.Game.Rendering.Overlays;
using Meitou.Game.Rendering.Ui;
using Meitou.Game.Settings;
using Meitou.Game.Ui;
using Meitou.Game.Ui.Hud;
using Meitou.Game.Ui.Kit;
using Meitou.Simulation;

namespace Meitou.Game.Host;

/// <summary>
/// The loading screen drawn while the game starts and between scenes (docs/engine.md "Loading", docs/game/ui-screens.md "Loading screen"). <see
/// cref="Faithful"/>: the original's <c>Kenshi_LoadingScreen</c> as it shows it (a picture of the <c>Kenshi_LoadingScreen</c> image set, the layout's
/// own panel with "Loading" and its dots and a tip, hidden at once when done). Meitou: one of the pictures (<see cref="LoadingPictures"/>), a
/// parchment tip card at the bottom right, and Meitou's panel at the bottom left: LOADING... and an approximate progress bar under it with the
/// running step on the left and percentage on the right (engine choice); both slide out when done. The bar eases towards the end of the running step
/// by the time the step usually takes, so it moves while a step runs; it never goes back.
/// </summary>
sealed class LoadingScreen : IDisposable
{
    #region Showing

    /// <summary>
    /// The overlay the screen draws its rectangles and text with.
    /// </summary>
    readonly DebugOverlay _overlay;

    /// <summary>
    /// The original's LOADING... face (Kenshi_UI_Messages: MailartRubberstamp-Regular.ttf); null without the font.
    /// </summary>
    DebugOverlay? _stamp;

    /// <summary>
    /// The overlay's face baked at <see cref="StepBakedPixels"/> for the running step's text, sharp at twice the 1080-row size (null: the overlay's).
    /// </summary>
    DebugOverlay? _step;

    /// <summary>
    /// The size <see cref="_step"/>'s glyphs are baked at.
    /// </summary>
    const float StepBakedPixels = 32;

    /// <summary>
    /// Paints the layout's controls; null when the original's layout did not load (the spinner only).
    /// </summary>
    readonly UiPainter? _painter;
    /// <summary>
    /// Native GPU renderer for Meitou mode loading panels; null when MyGUI resources did not load.
    /// </summary>
    MeitouUiRenderer? _meitouRenderer;
    /// <summary>
    /// Kit canvas backed by <see cref="_meitouRenderer"/> for Meitou mode loading panels.
    /// </summary>
    KitCanvas? _meitouCanvas;
    /// <summary>
    /// Direct <see cref="UiControl"/> painter for Meitou mode loading panels.
    /// </summary>
    readonly MeitouControlPainter _meitouControlPainter = new();
    /// <summary>
    /// Bottom-right Clans <c>/motd</c> onboarding slide card shown instead of the tip while connecting to a Clans multiplayer server.
    /// </summary>
    readonly LoadingSlideCard _slides = new();
    /// <summary>
    /// The original's MyGUI resources (<c>kenshi_init.xml</c>); null when they did not load.
    /// </summary>
    readonly MyGuiResources? _resources;
    /// <summary>
    /// The expanded <c>Kenshi_LoadingScreen.layout</c>; null without it.
    /// </summary>
    readonly MyGuiLayout? _layout;
    /// <summary>
    /// Picks each showing's tip, picture and group.
    /// </summary>
    readonly Random _random = new();
    /// <summary>
    /// What a showing picks from: the faithful single-file tips, the merged base + enabled mod tips, the Meitou pictures (the game's numbered
    /// <c>loading_screen*.dds</c>) and the image set's groups (Faithful).
    /// </summary>
    readonly string[] _tips, _mergedTips, _pictures, _groups;
    /// <summary>
    /// Whether <see cref="_mergedTips"/> should be used instead of the faithful single-file <see cref="_tips"/>.
    /// </summary>
    readonly Func<bool>? _mergeTips;
    /// <summary>
    /// The other <c>loading_screen*.dds</c> pictures the resource folders hold (mods'), each added to <see cref="_pictures"/> while
    /// <see cref="_shows"/> says so.
    /// </summary>
    readonly IReadOnlyList<LoadingPicture> _extraPictures;
    /// <summary>
    /// Whether the Meitou pictures include one of <see cref="_extraPictures"/> (the Mod loading screens setting's Meitou side and its mod's
    /// switch on the Mods page), asked at each showing.
    /// </summary>
    readonly Func<LoadingPicture, bool> _shows;
    /// <summary>
    /// This showing's picture and image-set group; null when there are none.
    /// </summary>
    string? _picture, _group;
    /// <summary>
    /// This showing's tip, translated; empty without tips.
    /// </summary>
    string _tip = "";
    /// <summary>
    /// When this showing began (seconds of <see cref="_clock"/>): the Faithful dots count from it.
    /// </summary>
    double _shownAt;
    /// <summary>
    /// The screen's clock (seconds) for the steps, the exit and the splash.
    /// </summary>
    readonly Stopwatch _clock = Stopwatch.StartNew();
    /// <summary>
    /// The original's image set of the Faithful pictures.
    /// </summary>
    const string ImageSet = "Kenshi_LoadingScreen";

    /// <summary>
    /// Texture name of the baked Meitou dark rust plate surface used by the loading panel.
    /// </summary>
    const string MeitouWindowTexture = "meitou:loading:window";

    /// <summary>
    /// Texture name of the baked Meitou worn parchment surface used by the tip panel.
    /// </summary>
    const string MeitouTipTexture = "meitou:loading:tip";

    /// <summary>
    /// Nine-slice border in pixels for <see cref="MeitouTipTexture"/> (shadow margin + worn edge).
    /// </summary>
    const int TipBorder = (int)((16 + 10) * SettingsMenuArt.WindowDensity);

    /// <summary>
    /// Logical header height of the bottom-left loading panel at 1080 rows.
    /// </summary>
    const float LoadingHeaderHeight = 60;

    /// <summary>
    /// Resolved path to <c>Kenshi_UI.png</c> for baking the Meitou plate and parchment surfaces; null when absent.
    /// </summary>
    readonly string? _atlasPath;

    /// <summary>
    /// True once baking <see cref="MeitouWindowTexture"/> and <see cref="MeitouTipTexture"/> has been attempted since the last texture release.
    /// </summary>
    bool _meitouArtReady;

    /// <summary>
    /// Ink colour for the tip text on <see cref="MeitouTipTexture"/>, picked for contrast against the atlas's paper.
    /// </summary>
    Vector4 _tipInk = new(20 / 255f, 8 / 255f, 6 / 255f, 1);
    /// <summary>
    /// Windows-1252, its code page provider registered once.
    /// </summary>
    static readonly Lazy<System.Text.Encoding> Windows1252 = new(() =>
    {
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        return System.Text.Encoding.GetEncoding(1252);
    });

    /// <summary>
    /// The original's background-loading bar, drawn over the Faithful screen (the host steps it).
    /// </summary>
    public ResourceLoadBar? LoadBar { get; set; }

    /// <summary>
    /// The original's screen (the Faithful UI mode); set by the host before drawing.
    /// </summary>
    public bool Faithful { get; set; }

    /// <summary>
    /// A screen with its resources and what it picks from, the first showing's tip and picture picked.
    /// </summary>
    LoadingScreen(DebugOverlay overlay, UiPainter? painter, MyGuiResources? resources, MyGuiLayout? layout, string[] tips, string[] mergedTips,
        LoadingPictures pictures, string[] groups, Func<LoadingPicture, bool> shows, Func<bool>? mergeTips = null, string? atlasPath = null)
    {
        (this._overlay, this._painter, this._resources, this._layout,
            this._tips, this._mergedTips, this._pictures, this._extraPictures, this._groups, _atlasPath) =
            (overlay, painter, resources, layout, tips, mergedTips, [.. pictures.Numbered], pictures.Extra, groups, atlasPath);
        _shows = shows;
        _mergeTips = mergeTips;
        Pick();
    }

    /// <summary>
    /// What a showing of the screen draws, picked anew each time as the original's window does when shown (<c>FUN_140916ca0</c>): a tip, a picture
    /// (Meitou) and a group of the image set (Faithful: one of its groups by position, shown by name, so <c>MyGuiImages</c> takes the first group of
    /// that name, as MyGUI does).
    /// </summary>
    void Pick()
    {
        var pool = _mergeTips?.Invoke() == true && _mergedTips.Length > 0 ? _mergedTips : _tips;
        _tip = pool.Length > 0 ? Loc.Tr(pool[_random.Next(pool.Length)]) : "";
        string[] pictures = [.. _pictures, .. _extraPictures.Where(_shows).Select(p => p.Name)];
        _picture = pictures.Length > 0 ? pictures[_random.Next(pictures.Length)] : null;
        _group = _groups.Length > 0 ? _groups[_random.Next(_groups.Length)] : null;
        _shownAt = _clock.Elapsed.TotalSeconds;
    }

    /// <summary>
    /// The screen with the original's layout, picture and tips when they are found (else the spinner and bar on black), the Meitou mode's picture
    /// one of <paramref name="pictures"/>' numbered ones or of its others that <paramref name="shows"/> lets through.
    /// </summary>
    public static LoadingScreen Create(DebugOverlay overlay, Func<string, string?> resolve, string? dataDirectory, bool faithful,
        LoadingPictures pictures, Func<LoadingPicture, bool> shows) =>
        Create(overlay, resolve, dataDirectory, faithful, pictures, shows, null, null, null);

    /// <summary>
    /// <see cref="Create(DebugOverlay, Func{string, string?}, string?, bool, LoadingPictures, Func{LoadingPicture, bool})"/> also collecting
    /// additive tips from enabled mods' <c>tips.txt</c> files (deduplicated against the base game's tips and earlier mods) while
    /// <paramref name="mergeTips"/> returns true.
    /// </summary>
    public static LoadingScreen Create(DebugOverlay overlay, Func<string, string?> resolve, string? dataDirectory, bool faithful,
        LoadingPictures pictures, Func<LoadingPicture, bool> shows, IReadOnlyList<LoadOrderEntry>? mods, OgreScriptResources? assetResources,
        Func<bool>? mergeTips)
    {
        // tips.txt through the resource lookup: the active language's own copy (locale/<code>/tips.txt) replaces data/tips.txt; a tip that is also a
        // message of the catalog (main.pot lists the tips) is translated. The original keeps every non-empty line (FUN_14091a280; a written "\n" is a
        // line break, which the painter honours).
        string[] tips = [];
        string? tipsFile = resolve("tips.txt") ?? (dataDirectory is null ? null : Path.Combine(dataDirectory, "tips.txt"));
        if (tipsFile is not null && File.Exists(tipsFile)) tips = ReadTips(tipsFile);
        string[] mergedTips = mods is { Count: > 0 } ? CollectTips(tips, dataDirectory, mods, assetResources) : tips;
        try
        {
            var resources = MyGuiResources.Load("kenshi_init.xml", resolve, "kenshi_fonts.xml");
            var layout = resolve("Kenshi_LoadingScreen.layout") is { } file ? MyGuiTemplates.Expand(MyGuiReader.ReadLayout(file), resources) : null;
            // Faithful: the image set's groups in file order, repeats kept.
            string[] groups = resources.Resources.TryGetValue(ImageSet, out var set)
                ? [.. set.Elements("Group").Select(g => (string?)g.Attribute("name")).OfType<string>()] : [];
            var painter = new UiPainter(overlay, resources, resolve);
            var meitouRenderer = new MeitouUiRenderer(overlay.Gpu, resources, resolve);
            var meitouCanvas = new KitCanvas(meitouRenderer, new UiTokens(), new KitMotion(), new KitInput());
            var stamp = resolve("MailartRubberstamp-Regular.ttf") is { } stampFile ? DebugOverlay.FromFont(overlay.Gpu, stampFile, 96) : null;
            var step = DebugOverlay.TryCreate(overlay.Gpu, resolve, StepBakedPixels);
            return new(overlay, painter, resources, layout, tips, mergedTips, pictures, groups, shows, mergeTips, resolve("Kenshi_UI.png"))
            {
                _meitouRenderer = meitouRenderer,
                _meitouCanvas = meitouCanvas,
                _stamp = stamp,
                _step = step,
                Faithful = faithful,
            };
        }
        catch (Exception e) when (e is IOException or InvalidDataException or System.Xml.XmlException)
        {
            Console.Error.WriteLine($"loading   the original loading screen did not load ({e.Message}); spinner only");
            return new(overlay, null, null, null, tips, mergedTips, LoadingPictures.Empty, [], shows, mergeTips) { Faithful = faithful };
        }
    }

    /// <summary>
    /// Merges the base game's active-locale <c>tips.txt</c> with every enabled non-base mod's <c>tips.txt</c> in load order, skipping exact
    /// duplicate lines so mods that copied vanilla tips do not repeat them and mods with only their own tips add cleanly to the pool.
    /// </summary>
    internal static string[] CollectTips(string[] fallbackTips, string? dataDirectory, IReadOnlyList<LoadOrderEntry> mods,
        OgreScriptResources? resources = null)
    {
        var collected = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var filesSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddFile(string? path)
        {
            if (path is null || !File.Exists(path) || !filesSeen.Add(Path.GetFullPath(path))) return;

            foreach (string line in ReadTips(path))
            {
                if (seen.Add(line)) collected.Add(line);
            }
        }

        if (dataDirectory is not null) AddFile(Loc.FindTextFile(dataDirectory, "tips.txt"));

        foreach (var entry in mods)
        {
            if (LoadOrder.BaseFiles.Contains(entry.Name) || string.IsNullOrEmpty(entry.Path)) continue;
            if (Path.GetDirectoryName(entry.Path) is not { Length: > 0 } modDir || !Directory.Exists(modDir)) continue;

            AddFile(FindFileInDirectory(modDir, "tips.txt"));
            if (resources is null) continue;

            string modRoot = Path.GetFullPath(modDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            foreach (var loc in resources.Locations)
            {
                string fullLoc = Path.GetFullPath(loc.Path);
                if (fullLoc.StartsWith(modRoot, StringComparison.OrdinalIgnoreCase))
                    AddFile(FindFileInDirectory(fullLoc, "tips.txt"));
            }
        }

        return collected.Count > 0 ? [.. collected] : fallbackTips;
    }

    /// <summary>
    /// Finds a file named <paramref name="fileName"/> (case-insensitive) directly inside <paramref name="directory"/>; null if absent.
    /// </summary>
    static string? FindFileInDirectory(string directory, string fileName)
    {
        if (!Directory.Exists(directory)) return null;

        string direct = Path.Combine(directory, fileName);
        if (File.Exists(direct)) return direct;

        foreach (string path in Directory.EnumerateFiles(directory))
        {
            if (string.Equals(Path.GetFileName(path), fileName, StringComparison.OrdinalIgnoreCase)) return path;
        }

        return null;
    }

    /// <summary>
    /// The non-empty lines of a tips file: by its byte order mark when it has one, else UTF-8 when it is valid UTF-8, else Windows-1252 (the French,
    /// German and Spanish files are; engine choice: how the original's MyGUI strings show those bytes is Unknown).
    /// </summary>
    static string[] ReadTips(string file)
    {
        byte[] bytes = File.ReadAllBytes(file);
        string text;
        try
        {
            using var reader = new StreamReader(new MemoryStream(bytes), new System.Text.UTF8Encoding(false, true),
                detectEncodingFromByteOrderMarks: true);
            text = reader.ReadToEnd();
        }
        catch (System.Text.DecoderFallbackException)
        {
            text = Windows1252.Value.GetString(bytes);
        }
        return [.. text.Split(['\r', '\n']).Select(l => l.Trim()).Where(l => l.Length > 0)];
    }

    /// <summary>
    /// Starts the bar again (a new load between scenes), with a new tip and picture.
    /// </summary>
    public void Restart()
    {
        _shown = 0;
        _from = _to = 0;
        _exitStart = null;
        _drawn = false;
        _released = false;
        _slides.Clear();
        if (_painter is not null && (!_painter.HasTexture(MeitouWindowTexture) || !_painter.HasTexture(MeitouTipTexture)))
            _meitouArtReady = false;
        Pick();
    }

    /// <summary>
    /// Shows the Clans <c>/motd</c> onboarding slides in place of the bottom-right tip in Meitou UI mode when <paramref name="snapshot"/> is a
    /// Clans multiplayer server.
    /// </summary>
    public void SetMultiplayerSlides(WorldSnapshot? snapshot) => _slides.Set(snapshot, _random, _clock.Elapsed.TotalSeconds);

    /// <summary>
    /// Steps the active multiplayer loading slide by <paramref name="delta"/> when slides are showing.
    /// </summary>
    public void StepSlide(int delta) => _slides.Step(delta, _clock.Elapsed.TotalSeconds);

    /// <summary>
    /// Updates pointer position in framebuffer pixels for interactive links on the Meitou loading screen.
    /// </summary>
    public void PointerMove(Vector2 pointer) => _slides.PointerMove(pointer);

    /// <summary>
    /// Handles a left click at <paramref name="pointer"/> (framebuffer pixels) on the Meitou loading screen; returns true if handled.
    /// </summary>
    public bool Click(Vector2 pointer) => !Faithful && _slides.Click(pointer);

    /// <summary>
    /// One frame of the screen: the splash while it plays, else the Faithful window or Meitou's two panels with the bar, sliding out as it exits;
    /// nothing once gone.
    /// </summary>
    public void Draw(int width, int height, bool background = true)
    {
        float t = ExitProgress;
        if (t >= 1) return;
        _drawn = true;
        if (SplashPlaying && _exitStart is null)
        {
            DrawSplash(width, height);
            return;
        }
        if (Faithful && _painter is not null && _layout is not null && _resources is not null)
        {
            // Hidden at once when done, also when the mode was switched to Faithful during the Meitou slide-out.
            if (_exitStart is null) DrawFaithful(width, height, background);
            return;
        }
        if (_painter is not null) _painter.Mode = UiMode.Meitou;
        float departure = t * t * (3 - 2 * t), opacity = 1 - departure;
        if (background)
        {
            _overlay.Rect(0, 0, width, height, new Vector4(0.02f, 0.02f, 0.018f, opacity));
            _overlay.Flush(width, height);
        }
        float progress = _exitStart is null ? Progress : 1;
        // Two Meitou rust plates along the bottom: the loading panel on the left (header, progress bar, running step) and the tip panel on the
        // right. Sizes at 1080 rows, scaled with the height.
        float s = height / 1080f, margin = 40 * s, panelHeight = 108 * s, top = height - margin - panelHeight;
        float half = Math.Max(width / 2f - 1.5f * margin, 1);
        var box = new UiRect(margin, top, Math.Min(480 * s, half), panelHeight);
        var tipBox = new UiRect(width - margin - Math.Min(480 * s, half), top, Math.Min(480 * s, half), panelHeight);
        float slide = (box.Width + margin + 24 * s) * departure;
        box = box with { X = box.X - slide };
        tipBox = tipBox with { X = tipBox.X + slide };
        DrawPanels(width, height, background, departure, opacity, s, box, tipBox);
        DrawProgressRow(width, height, s, box, progress, opacity);
    }

    /// <summary>
    /// Bakes <see cref="MeitouWindowTexture"/> and <see cref="MeitouTipTexture"/> from <see cref="_atlasPath"/> when not already uploaded.
    /// </summary>
    void EnsureMeitouArt()
    {
        if (_meitouArtReady || _painter is null) return;
        _meitouArtReady = true;
        if (_atlasPath is null || !File.Exists(_atlasPath)) return;

        try
        {
            var atlas = TextureLoader.LoadFile(_atlasPath, allMips: false).Levels[0];
            float d = SettingsMenuArt.WindowDensity;
            int w = (int)(224 * d), h = (int)(144 * d);
            _painter.SetImage(MeitouWindowTexture, MenuArt.WindowSurface(atlas, w, h, d), srgb: false);
            _painter.SetImage(MeitouTipTexture, MenuArt.Card(atlas, MenuArt.PaperCrop, w, h, d, 16 * d, 1, cornerRadius: 6, shadowSpread: 14,
                wearWidth: 10), srgb: false);
            string skinInk = _resources is not null ? MyGuiColours.TemplateInk(_resources, "Kenshi_GenericTextBoxSkin") : "";
            _tipInk = PaperInk.Pick(MenuArt.MeanLuminance(atlas, MenuArt.PaperCrop), skinInk);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or NotSupportedException or OutOfMemoryException)
        {
            Console.Error.WriteLine($"loading   Meitou loading art did not load ({e.Message}); using fallback panels");
        }
    }

    /// <summary>
    /// Adds a nine-sliced Meitou dark rust plate covering <paramref name="r"/> (falling back to a dark rimmed panel without the atlas).
    /// </summary>
    void AddMeitouPlate(List<UiControl> controls, string name, UiRect r, float s, float opacity)
    {
        if (_painter is not null && _painter.HasTexture(MeitouWindowTexture))
        {
            float margin = 16 * s;
            var props = new Dictionary<string, string>
            {
                ["ImageTexture"] = MeitouWindowTexture,
                ["ImageBorder"] = SettingsMenuArt.WindowBorder.ToString(CultureInfo.InvariantCulture),
                ["ImageBorderScale"] = (s / SettingsMenuArt.WindowDensity).ToString(CultureInfo.InvariantCulture),
                ["Alpha"] = opacity.ToString(CultureInfo.InvariantCulture),
            };
            controls.Add(new(name, "ImageBox", new(r.X - margin, r.Y - margin, r.Width + margin * 2, r.Height + margin * 2),
                "", "", "", true, props, Vector4.Zero, Pickable: false));
            return;
        }

        controls.Add(new(name, "Panel", r, "", "", "", true, new Dictionary<string, string>(),
            new Vector4(25 / 255f, 20 / 255f, 18 / 255f, 0.94f * opacity), Pickable: false));
    }

    /// <summary>
    /// Adds a nine-sliced Meitou worn parchment card covering <paramref name="r"/> (falling back to a warm parchment panel without the atlas).
    /// </summary>
    void AddMeitouParchment(List<UiControl> controls, string name, UiRect r, float s, float opacity)
    {
        if (_painter is not null && _painter.HasTexture(MeitouTipTexture))
        {
            float margin = 16 * s;
            var props = new Dictionary<string, string>
            {
                ["ImageTexture"] = MeitouTipTexture,
                ["ImageBorder"] = TipBorder.ToString(CultureInfo.InvariantCulture),
                ["ImageBorderScale"] = (s / SettingsMenuArt.WindowDensity).ToString(CultureInfo.InvariantCulture),
                ["Alpha"] = opacity.ToString(CultureInfo.InvariantCulture),
            };
            controls.Add(new(name, "ImageBox", new(r.X - margin, r.Y - margin, r.Width + margin * 2, r.Height + margin * 2),
                "", "", "", true, props, Vector4.Zero, Pickable: false));
            return;
        }

        controls.Add(new(name, "Panel", r, "", "", "", true, new Dictionary<string, string>(),
            new Vector4(182 / 255f, 168 / 255f, 138 / 255f, 0.96f * opacity), Pickable: false));
    }

    /// <summary>
    /// The Meitou dark rust plate round <paramref name="box"/> (the loading panel) and either the Clans multiplayer slide card or the worn
    /// parchment tip card round <paramref name="tipBox"/>, over the picture.
    /// </summary>
    void DrawPanels(int width, int height, bool background, float departure, float opacity, float s, UiRect box, UiRect tipBox)
    {
        if (_painter is null || _layout is null || _resources is null)
        {
            _overlay.Rect(box.X, box.Y, box.X + box.Width, box.Y + box.Height, new Vector4(0.09f, 0.075f, 0.068f, 0.92f * opacity));
            return;
        }

        EnsureMeitouArt();

        bool showSlides = _slides.Active && _meitouRenderer is not null && _meitouCanvas is not null;

        // A tip wrapped to more lines than the text box holds grows its panel upwards, so the last line is not cut off; never past the top.
        if (!showSlides)
        {
            var tipTextArea = new UiRect(tipBox.X + 18 * s, tipBox.Y + 12 * s, tipBox.Width - 36 * s, tipBox.Height - 24 * s);
            float overflow = Math.Min(TipOverflow(tipTextArea, s), tipBox.Y);
            if (overflow > 0)
                tipBox = tipBox with { Y = tipBox.Y - overflow, Height = tipBox.Height + overflow };
        }

        var controls = new List<UiControl>(12);
        if (background && _picture is not null)
        {
            controls.Add(new("BackgroundImage", "ImageBox", new(0, 0, width, height), "", "", "", true,
                new Dictionary<string, string>
                {
                    ["ImageTexture"] = _picture,
                    ["Alpha"] = opacity.ToString(CultureInfo.InvariantCulture),
                }, Vector4.Zero, Pickable: false));
        }

        float line = MathF.Max(1, MathF.Round(s));
        var rim = new Vector4(196 / 255f, 174 / 255f, 140 / 255f, 0.22f * opacity);

        // Bottom-left loading plate with dark header band and warm bronze divider (matching Settings chrome).
        AddMeitouPlate(controls, "LoadingBox", box, s, opacity);
        float headH = LoadingHeaderHeight * s;
        controls.Add(new("LoadingHeader", "Panel", new(box.X + line, box.Y + line, box.Width - line * 2, headH), "", "", "", true,
            new Dictionary<string, string>(), new Vector4(10 / 255f, 8 / 255f, 7 / 255f, 0.46f * opacity), Pickable: false));
        controls.Add(new("LoadingHeaderRule", "Panel", new(box.X + line, box.Y + headH, box.Width - line * 2, line), "", "", "", true,
            new Dictionary<string, string>(), rim, Pickable: false));

        // Bottom-right worn parchment tip card with dark-ink wrapped tip text (replaced by the Clans slide card when loading a Clans MP server).
        if (!showSlides && _tip.Length > 0)
        {
            AddMeitouParchment(controls, "TipBox", tipBox, s, opacity);

            var textR = new UiRect(tipBox.X + 18 * s, tipBox.Y + 12 * s, tipBox.Width - 36 * s, tipBox.Height - 24 * s);
            controls.Add(new("MessageText", "TextBox", textR, _tip, "", "", true,
                new Dictionary<string, string>
                {
                    ["Static"] = "true",
                    ["WordWrap"] = "true",
                    ["TextAlign"] = "Center",
                    ["FontName"] = "Kenshi_StandardFont_Medium",
                    ["FontPixels"] = TipPixels(s).ToString(CultureInfo.InvariantCulture),
                }, Vector4.Zero, _tipInk with { W = _tipInk.W * opacity }, Pickable: false));
        }

        if (_meitouRenderer is not null && _meitouCanvas is not null)
        {
            _meitouRenderer.BeginFrame(width, height);
            _meitouControlPainter.Draw(_meitouCanvas, _resources, _painter?.Textures, controls, width, height, new Vector2(-1, -1), null,
                1f, 0f, resetEditBoxes: true);
            if (showSlides)
                _slides.Draw(_meitouCanvas, _painter?.Textures, width, height, box.Width, s, departure, opacity, _clock.Elapsed.TotalSeconds);
            _meitouRenderer.Flush(_overlay.Target);
        }
        else
        {
            _painter.Draw(controls, width, height, new Vector2(-1, -1), null);
        }
    }

    /// <summary>
    /// The rows the tip's wrapped lines need beyond <paramref name="area"/>, measured as the painter draws the caption; 0 when they fit.
    /// </summary>
    float TipOverflow(UiRect area, float s)
    {
        if (_tip.Length == 0 || _painter is null) return 0;

        float needed = _painter.MeasurePixelText(_tip, area.Width, TipPixels(s), s).Height;
        return MathF.Ceiling(Math.Max(0, needed - area.Height));
    }

    /// <summary>
    /// The tip's font size in pixels: 16 at 1080 rows, scaled with the height, at least 8.
    /// </summary>
    static int TipPixels(float s) => Math.Max(8, (int)MathF.Round(16 * s));

    /// <summary>
    /// The loading panel's content: large stamp <c>LOADING...</c> header, and a single bottom row with the running step on the left, forged Meitou
    /// progress bar in the middle, and percentage on the right.
    /// </summary>
    void DrawProgressRow(int width, int height, float s, UiRect box, float progress, float opacity)
    {
        float pad = 16 * s, headH = LoadingHeaderHeight * s, barHeight = 9 * s;
        float x0 = box.X + pad, x1 = box.X + box.Width - pad;
        float headCy = box.Y + headH * 0.5f;

        var face = _step ?? _overlay;
        float baseDiv = _step is null ? 16 : StepBakedPixels;
        face.Target = _overlay.Target;

        // Header: large Kenshi rubber-stamp LOADING... face (falling back to the step face without the font).
        if (_stamp is not null)
        {
            float stampScale = headH * 0.78f / _stamp.LineHeight;
            float stampTop = headCy - _stamp.LineHeight * stampScale * 0.5f;
            _stamp.Target = _overlay.Target;
            _stamp.TextScaled("LOADING...", x0 + 2f * s, stampTop + 2f * s, new Vector4(0, 0, 0, 0.75f * opacity), stampScale, shadow: true);
            _stamp.TextScaled("LOADING...", x0, stampTop, new Vector4(217 / 255f, 206 / 255f, 184 / 255f, opacity), stampScale);
            _stamp.Flush(width, height);
        }
        else
        {
            float titleScale = 36 * s / baseDiv;
            face.TextScaled("LOADING...", x0, headCy - face.LineHeight * titleScale * 0.5f,
                new Vector4(217 / 255f, 206 / 255f, 184 / 255f, opacity), titleScale);
        }

        // Bottom row: [running step] [progress bar] [percentage], vertically centred in the body band.
        float rowCy = box.Y + headH + (box.Height - headH) * 0.5f;
        float textScale = 14 * s / baseDiv;
        float textY = rowCy - face.CapMiddle * textScale;   // the letters' middle on the bar's, not the line box's

        float barX0 = x0;
        if (_label.Length > 0)
        {
            float maxLabelW = MathF.Max(20, (x1 - x0) * 0.36f);
            string fitted = face.FitText(_label, maxLabelW, textScale);
            face.TextScaled(fitted, x0, textY, new Vector4(175 / 255f, 166 / 255f, 139 / 255f, 0.92f * opacity), textScale);
            barX0 = x0 + face.MeasureText(fitted, textScale) + 12 * s;
        }

        string pct = ((int)Math.Clamp(MathF.Round(progress * 100), 0, 100)).ToString(CultureInfo.InvariantCulture) + "%";
        float pctSlotW = face.MeasureText("100%", textScale);
        float pctW = face.MeasureText(pct, textScale);
        face.TextScaled(pct, x1 - pctW, textY, new Vector4(196 / 255f, 160 / 255f, 98 / 255f, opacity), textScale);

        if (_step is not null) _step.Flush(width, height);

        float barX1 = MathF.Max(barX0 + 12 * s, x1 - pctSlotW - 10 * s);
        float barTop = rowCy - barHeight * 0.5f;

        // Forged Meitou recessed progress bar with brass-bone bevelled fill and bright leading edge.
        float border = MathF.Max(1, MathF.Round(s));
        _overlay.Rect(barX0 - border, barTop - border, barX1 + border, barTop + barHeight + border,
            new Vector4(196 / 255f, 174 / 255f, 140 / 255f, 0.24f * opacity));
        _overlay.Rect(barX0, barTop, barX1, barTop + barHeight, new Vector4(10 / 255f, 8 / 255f, 7 / 255f, 0.92f * opacity));

        float fillW = (barX1 - barX0) * Math.Clamp(progress, 0, 1);
        if (fillW > 0.5f)
        {
            float fx1 = barX0 + fillW;
            _overlay.Rect(barX0, barTop, fx1, barTop + barHeight, new Vector4(196 / 255f, 160 / 255f, 98 / 255f, opacity));
            _overlay.Rect(barX0, barTop, fx1, barTop + border, new Vector4(232 / 255f, 213 / 255f, 168 / 255f, 0.60f * opacity));
            _overlay.Rect(barX0, barTop + barHeight - border, fx1, barTop + barHeight, new Vector4(94 / 255f, 74 / 255f, 40 / 255f, 0.70f * opacity));
            if (progress is > 0.01f and < 0.995f)
            {
                float capW = MathF.Min(fillW, MathF.Max(2, 2.5f * s));
                _overlay.Rect(fx1 - capW, barTop, fx1, barTop + barHeight, new Vector4(244 / 255f, 239 / 255f, 226 / 255f, 0.90f * opacity));
            }
        }

        _overlay.Flush(width, height);
    }

    /// <summary>
    /// The original's window (<c>LoadingWindow</c>, <c>FUN_14091a280</c>, docs/game/ui-screens.md "Loading screen"): the layout as it is, the picture
    /// in <c>BackgroundImage</c>, the tip in <c>MessageText</c>, and in <c>LoadingText</c> the catalog's "Loading" upper-cased (its font,
    /// <c>Kenshi_UI_Messages</c>, has only A to Z and the dot) with one more dot each second, back to none after three, left-aligned where
    /// "LOADING.." would be centred in the panel.
    /// </summary>
    void DrawFaithful(int width, int height, bool background)
    {
        _painter!.Mode = UiMode.Faithful;
        var b = new UiBindings();
        if (!background) b.Hidden.Add("BackgroundImage");
        if (_group is not null)
            b.Properties["BackgroundImage"] = new Dictionary<string, string> { ["ImageResource"] = ImageSet, ["ImageGroup"] = _group,
                ["ImageName"] = "Background" };
        string word = Loc.Tr("Loading").ToUpperInvariant();
        int dots = (int)Math.Floor(_clock.Elapsed.TotalSeconds - _shownAt) % 4;
        b.Text["LoadingText"] = word + new string('.', dots);
        b.Text["MessageText"] = _tip;
        var controls = MyGuiPresentation.Arrange(_layout!, width, height, b, _resources!.Layers).ToList();
        int text = controls.FindIndex(c => c.Name == "LoadingText"), panel = controls.FindIndex(c => c.Name == "LoadingPanel");
        if (text >= 0 && panel >= 0)
        {
            var c = controls[text];
            float measured = _painter.MeasureText(c.Properties.GetValueOrDefault("FontName") ?? "", word + "..", height, 0, 0).Width;
            var box = controls[panel].Bounds;
            var properties = new Dictionary<string, string>(c.Properties) { ["TextAlign"] = "Left VCenter" };
            controls[text] = c with { Bounds = c.Bounds with { X = box.X + (box.Width - measured) * 0.5f }, Properties = properties };
        }
        if (LoadBar is { Visible: true } bar) controls.AddRange(bar.Controls(_resources, width, height));
        if (_meitouRenderer is not null && _meitouCanvas is not null)
        {
            _meitouRenderer.BeginFrame(width, height);
            _meitouControlPainter.Draw(_meitouCanvas, _resources, _painter?.Textures, controls, width, height, new Vector2(-1, -1), null,
                1f, 0f, resetEditBoxes: true);
            _meitouRenderer.Flush(_overlay.Target);
        }
        else
        {
            _painter.Draw(controls, width, height, new Vector2(-1, -1), null);
        }
    }

    /// <summary>
    /// Frees the painter and the LOADING... face.
    /// </summary>
    public void Dispose()
    {
        _meitouRenderer?.Dispose();
        _painter?.Dispose();
        _stamp?.Dispose();
        _step?.Dispose();
    }

    #endregion

    #region Progress

    /// <summary>
    /// The running step's name.
    /// </summary>
    string _label = "";
    /// <summary>
    /// The running step's share of the bar (from, to; 0..1), the seconds it usually takes and when it started.
    /// </summary>
    double _from, _to, _expected = 1, _stepStart;
    /// <summary>
    /// The bar's position last shown; it never goes back.
    /// </summary>
    float _shown;

    /// <summary>
    /// The share of the running step's work done as its owner measured it (<see cref="Report"/>), 0..1; null while it measures nothing, the bar
    /// then eased by time alone.
    /// </summary>
    double? _measured;

    /// <summary>
    /// A step starts: its name, the bar's share it covers (<paramref name="start"/> to <paramref name="end"/>, 0..1) and about how long it takes.
    /// </summary>
    public void Step(string name, double start, double end, double seconds)
    {
        _label = name;
        _from = Math.Max(start, _shown);
        _to = Math.Max(end, _from);
        _expected = Math.Max(seconds, 0.05);
        _stepStart = _clock.Elapsed.TotalSeconds;
        _measured = null;
    }

    /// <summary>
    /// The running step's work as its owner measures it: <paramref name="done"/> of it (0..1), and what it waits for now (<paramref name="label"/>;
    /// null keeps the step's name). From then on the bar follows the measure, not the time the step usually takes.
    /// </summary>
    public void Report(double done, string? label)
    {
        _measured = Math.Clamp(done, 0, 1);
        if (label is not null) _label = label;
    }

    /// <summary>
    /// The bar's position now: the step's start, then the share its owner measured (<see cref="Report"/>), else eased towards 95 % of its share by
    /// the time it has run against the time it usually takes.
    /// </summary>
    public float Progress
    {
        get
        {
            double t = (_clock.Elapsed.TotalSeconds - _stepStart) / _expected;
            double share = _measured is { } measured ? 0.98 * measured : 0.95 * (1 - Math.Exp(-2.5 * t));
            double eased = _from + (_to - _from) * share;
            return _shown = Math.Max(_shown, (float)Math.Clamp(eased, 0, 1));
        }
    }

    #endregion

    #region Exit

    /// <summary>
    /// How long the panels take to slide out (seconds).
    /// </summary>
    const double ExitSeconds = 0.7;
    /// <summary>
    /// When the exit began (seconds of <see cref="_clock"/>); null while loading.
    /// </summary>
    double? _exitStart;
    /// <summary>
    /// The screen was drawn this showing: a load that never showed it has nothing to dismiss.
    /// </summary>
    bool _drawn;
    /// <summary>
    /// The pictures were freed since the screen went (<see cref="ReleaseWhenGone"/>).
    /// </summary>
    bool _released;

    /// <summary>
    /// The exit's progress, 0..1; 0 before it starts.
    /// </summary>
    float ExitProgress => _exitStart is { } start ? (float)Math.Clamp((_clock.Elapsed.TotalSeconds - start) / ExitSeconds, 0, 1) : 0;
    /// <summary>
    /// The panels are sliding out.
    /// </summary>
    public bool Exiting => _exitStart is not null && ExitProgress < 1;

    /// <summary>
    /// Reveal the ready scene with the UI mode's usual timing.
    /// </summary>
    public void Finish() => Finish(immediate: false);

    /// <summary>
    /// Reveal the ready scene while the panels slide out (Faithful or headless: hidden at once). A fast sky load that never showed
    /// panels has nothing to dismiss.
    /// </summary>
    public void Finish(bool immediate)
    {
        if (_drawn) _exitStart ??= _clock.Elapsed.TotalSeconds - (Faithful || immediate ? ExitSeconds : 0);
    }

    /// <summary>
    /// Once the screen has gone, frees its pictures (the picture and the UI atlas, about 17 MB at 1080p); the next showing loads them again. The host
    /// calls it on frames the screen is not drawn.
    /// </summary>
    public void ReleaseWhenGone()
    {
        if (_released || _exitStart is null || ExitProgress < 1) return;
        _painter?.ReleaseTextures();
        _meitouArtReady = false;
        _released = true;
    }

    #endregion

    #region Splash

    /// <summary>
    /// The original's splash (<c>FUN_140916140</c>, stepped by <c>FUN_140913720</c>; docs/game/ui-screens.md "Splash"): on black, the
    /// <c>Kenshi_Splash_Logos</c> picture (its height × 100, so the screen's height) and then <c>Kenshi_Splash_LoFi</c> (× 0.7), each centred, at the
    /// image's height × the UI scale × that factor, capped at the screen's height.
    /// </summary>
    static readonly (string ImageSet, float Scale)[] SplashSlides = [("Kenshi_Splash_Logos", 100), ("Kenshi_Splash_LoFi", 0.7f)];
    /// <summary>
    /// The splash picture showing (-1 before the splash, past the last once it is over), and the frames it was drawn fully opaque.
    /// </summary>
    int _splashSlide = -1, _fullFrames;
    /// <summary>
    /// When the picture showing started (seconds of <see cref="_clock"/>).
    /// </summary>
    double _slideStart;
    /// <summary>
    /// A press asked to end the picture showing.
    /// </summary>
    bool _skipSlide;

    /// <summary>
    /// A splash slide's height: the image height × the GUI's horizontal scale (<c>DAT_1421337ec</c> = screen width / the 1920 px width of
    /// <c>Kenshi_UI.png</c>, set by <c>FUN_1406e3c30</c>) × the slide's factor, capped at the screen height.
    /// </summary>
    internal static int SplashSlideHeight(float imageHeight, int screenWidth, int screenHeight,
        float factor) => (int)Math.Min(imageHeight * (screenWidth / 1920f) * factor, screenHeight);

    /// <summary>
    /// Plays the splash from its first picture (the Faithful start, which opens on the title); the loading screen shows once it is over.
    /// </summary>
    public void StartSplash()
    {
        if (_painter is null || _resources is null) return;
        (_splashSlide, _fullFrames, _skipSlide, _slideStart) = (0, 0, false, _clock.Elapsed.TotalSeconds);
    }

    /// <summary>
    /// The splash is still showing a picture.
    /// </summary>
    public bool SplashPlaying => _splashSlide >= 0 && _splashSlide < SplashSlides.Length;

    /// <summary>
    /// A key or button was pressed: the picture showing ends once it is fully shown.
    /// </summary>
    public void SkipSplash()
    {
        if (SplashPlaying) _skipSlide = true;
    }

    /// <summary>
    /// One frame of the splash: the picture fades in at 3 a second and ends after 4 seconds, or on a press, once it has been drawn fully opaque on
    /// more than three frames; then the next one starts at once, with no fade out.
    /// </summary>
    void DrawSplash(int width, int height)
    {
        double elapsed = _clock.Elapsed.TotalSeconds - _slideStart;
        float alpha = (float)Math.Min(1, elapsed * 3);
        if (alpha == 1) _fullFrames++;
        bool ended = (_skipSlide || elapsed > 4) && _fullFrames > 3;
        _overlay.Rect(0, 0, width, height, new Vector4(0, 0, 0, 1));
        _overlay.Flush(width, height);
        if (!ended && _resources!.Resources.TryGetValue(SplashSlides[_splashSlide].ImageSet, out var set)
            && set.Element("Group")?.Attribute("size")?.Value.Split(' ') is [var w, var h]
            && float.TryParse(w, CultureInfo.InvariantCulture, out float imageWidth)
                && float.TryParse(h, CultureInfo.InvariantCulture, out float imageHeight) && imageHeight > 0)
        {
            int shownHeight = SplashSlideHeight(imageHeight, width, height, SplashSlides[_splashSlide].Scale);
            int shownWidth = (int)(imageWidth / imageHeight * shownHeight);
            var bounds = new UiRect((int)(width * 0.5f - shownWidth * 0.5f), (int)(height * 0.5f - shownHeight * 0.5f), shownWidth, shownHeight);
            var properties = new Dictionary<string, string>
            {
                ["ImageResource"] = SplashSlides[_splashSlide].ImageSet,
                ["ImageGroup"] = "Main",
                ["ImageName"] = "Main",
                ["Alpha"] = alpha.ToString(CultureInfo.InvariantCulture),
            };
            _painter!.Mode = UiMode.Faithful;
            _painter.Draw([new UiControl("Splash", "ImageBox", bounds, "", "", "", true, properties, Vector4.Zero)], width,
                height, new Vector2(-1, -1), null);
        }
        if (ended) (_splashSlide, _fullFrames, _skipSlide, _slideStart) = (_splashSlide + 1, 0, false, _clock.Elapsed.TotalSeconds);
    }

    #endregion
}