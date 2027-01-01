using System.Numerics;
using Meitou.Data.Textures;
using Meitou.Data.Ui;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Ui;
using Silk.NET.Vulkan;

namespace Meitou.Game.Rendering.Ui;

/// <summary>
/// Runtime-loaded <c>Kenshi_UI.png</c> GPU texture and indexed UV regions for the native Meitou HUD renderer.
/// Extracts clean regions at runtime through the mod-aware resolver so UI texture packs apply automatically without committing game assets.
/// </summary>
internal sealed class MeitouAtlas : IDisposable
{
    #region Setup

    /// <summary>
    /// Game file shared by native HUD regions and MyGUI image and skin references.
    /// </summary>
    public const string FileName = "Kenshi_UI.png";

    /// <summary>
    /// Normalized UV sub-rectangle: <c>X = u0, Y = v0, Z = du, W = dv</c>.
    /// </summary>
    public readonly record struct AtlasRegion(Vector4 RectUv, float PixelWidth, float PixelHeight)
    {
        /// <summary>
        /// Top-left and bottom-right UV coordinates <c>(u0, v0, u1, v1)</c>.
        /// </summary>
        public Vector4 BoundsUv => new(RectUv.X, RectUv.Y, RectUv.X + RectUv.Z, RectUv.Y + RectUv.W);

        /// <summary>
        /// Whether this region maps a non-empty area of the atlas.
        /// </summary>
        public bool Valid => RectUv.Z > 0 && RectUv.W > 0;
    }

    /// <summary>
    /// The uploaded <c>Kenshi_UI.png</c> GPU texture (null if the atlas could not be loaded).
    /// </summary>
    public GpuTexture? Texture { get; }

    /// <summary>
    /// Derived rib-cage overlay GPU texture cropped from <c>Kenshi_HealthPanelTopSkin</c> with a clean right value column.
    /// </summary>
    readonly GpuTexture? _ribCageTexture;

    /// <summary>
    /// Derived katana header ornament GPU texture cropped from the top strip of <c>Kenshi_NamePanelSkin</c>.
    /// </summary>
    readonly GpuTexture? _katanaTexture;

    /// <summary>
    /// Derived 4-cell white alpha-mask strip (Walk, Jog, Run, Group) built from <c>Kenshi_CharacterSpeedSet</c> / <c>Icons</c>
    /// so the dark-ink silhouettes can be tinted cleanly on dark HUD plates.
    /// </summary>
    readonly GpuTexture? _runSpeedIconsTexture;

    /// <summary>
    /// 1x1 opaque white fallback texture used for solid/SDF draws when no sprite atlas is bound.
    /// </summary>
    readonly GpuTexture _whiteTexture;

    /// <summary>
    /// Sampled view of <c>Kenshi_UI.png</c> (falls back to <see cref="White"/> if unavailable).
    /// </summary>
    public SampledTexture Atlas { get; }

    /// <summary>
    /// Sampled view of the derived rib-cage overlay (null if unavailable).
    /// </summary>
    public SampledTexture? RibCage { get; }

    /// <summary>
    /// Normalized (top, height) spans of the 9 transparent bar holes measured from <see cref="RibCage"/> (null if unavailable).
    /// </summary>
    public (float Top, float Height)[]? RibHoles { get; }

    /// <summary>
    /// Sampled view of the derived katana header ornament (null if unavailable).
    /// </summary>
    public SampledTexture? Katana { get; }

    /// <summary>
    /// Sampled 4-cell white alpha-mask strip (Walk, Jog, Run, Group) for the Command dock's run speed control (null if unavailable).
    /// </summary>
    public SampledTexture? RunSpeedIconStrip { get; }

    /// <summary>
    /// Aspect ratio (width / height) of <see cref="Katana"/>.
    /// </summary>
    public float KatanaAspect { get; } = 5.3f;

    /// <summary>
    /// Sampled 1x1 white texture.
    /// </summary>
    public SampledTexture White { get; }

    /// <summary>
    /// Whether <c>Kenshi_UI.png</c> loaded cleanly.
    /// </summary>
    public bool HasAtlas => Texture is not null;

    /// <summary>
    /// Alpha-weighted mean sRGB luminance of the worn paper crop (for dark-UI contrast checks).
    /// </summary>
    public float PaperLuminance { get; }

    /// <summary>
    /// Resolved readable ink colour on worn paper surfaces (<see cref="PaperInk"/> rule).
    /// </summary>
    public Vector4 PaperInkColour { get; }

    #endregion

    #region Indexed Regions

    /// <summary>
    /// Uninterrupted rust sheet (<c>1620, 136, 200, 510</c>).
    /// </summary>
    public AtlasRegion Rust { get; }

    /// <summary>
    /// Cropped worn paper interior (<c>346, 451, 176, 93</c>).
    /// </summary>
    public AtlasRegion PaperInner { get; }

    /// <summary>
    /// Full <c>GenericTextBoxSkin</c> (<c>341, 446, 186, 102</c>) for deckled 9-slice paper rims.
    /// </summary>
    public AtlasRegion PaperDeckled { get; }

    /// <summary>
    /// Raised forged button skin (<c>Button1Skin</c> normal, <see cref="MenuArt.ButtonSkin"/>).
    /// </summary>
    public AtlasRegion ButtonRaised { get; }

    /// <summary>
    /// Sunken forged button skin (<c>Button1Skin</c> pushed, <see cref="MenuArt.ButtonSkin"/>).
    /// </summary>
    public AtlasRegion ButtonPressed { get; }

    /// <summary>
    /// Vanilla inventory grid cell tile (<c>Kenshi_InventorySlotSkin</c>, normal state).
    /// </summary>
    public AtlasRegion InventorySlot { get; }

    /// <summary>
    /// Vanilla disabled inventory grid cell tile (<c>Kenshi_InventorySlotSkin</c>, disabled state).
    /// </summary>
    public AtlasRegion InventorySlotDisabled { get; }

    /// <summary>
    /// Vanilla biome banner underline (<c>Kenshi_WhiteLine2</c>, <c>429, 300, 291, 8</c>).
    /// </summary>
    public AtlasRegion BiomeLine { get; }

    /// <summary>
    /// Message banner skin (<c>MessageSkin</c>, <c>761, 251, 170, 70</c>).
    /// </summary>
    public AtlasRegion MessageBanner { get; }

    /// <summary>
    /// Close button normal / highlighted / pushed crops (<c>CloseButtonSkin</c>).
    /// </summary>
    public AtlasRegion CloseNormal { get; }

    /// <summary>
    /// Close button highlighted crop.
    /// </summary>
    public AtlasRegion CloseHover { get; }

    /// <summary>
    /// Close button pushed crop.
    /// </summary>
    public AtlasRegion ClosePressed { get; }

    /// <summary>
    /// Unchecked tickbox (<c>TickBoxSkin</c>, <c>601, 456, 35, 33</c>).
    /// </summary>
    public AtlasRegion TickOff { get; }

    /// <summary>
    /// Checked tickbox (<c>TickBoxSkin</c>, <c>639, 456, 35, 33</c>).
    /// </summary>
    public AtlasRegion TickOn { get; }

    /// <summary>
    /// Time speed button sprites indexed <c>[speed 0..3, state]</c>, the states in <see cref="SpeedButtonStates"/>' order.
    /// </summary>
    public AtlasRegion[,] SpeedButtons { get; } = new AtlasRegion[4, SpeedButtonStates.Length];

    /// <summary>
    /// The speed button skins' states <see cref="SpeedButtons"/> holds: normal, highlighted, pushed, then the same three selected (the lit
    /// current speed).
    /// </summary>
    public static readonly string[] SpeedButtonStates =
        ["normal", "highlighted", "pushed", "normal_checked", "highlighted_checked", "pushed_checked"];

    /// <summary>
    /// Floor down arrow normal / hover sprites.
    /// </summary>
    public AtlasRegion FloorDownNormal { get; }

    /// <summary>
    /// Floor down arrow hover sprite.
    /// </summary>
    public AtlasRegion FloorDownHover { get; }

    /// <summary>
    /// Floor up arrow normal sprite.
    /// </summary>
    public AtlasRegion FloorUpNormal { get; }

    /// <summary>
    /// Floor up arrow hover sprite.
    /// </summary>
    public AtlasRegion FloorUpHover { get; }

    /// <summary>
    /// Vanilla extended stats expand-up arrow normal sprite (<c>Kenshi_ExtendedStatsButton</c>).
    /// </summary>
    public AtlasRegion ExpandUpNormal { get; }

    /// <summary>
    /// Vanilla extended stats expand-up arrow hover sprite (<c>Kenshi_ExtendedStatsButton</c>).
    /// </summary>
    public AtlasRegion ExpandUpHover { get; }

    /// <summary>
    /// Vanilla extended stats expand-up arrow pressed sprite (<c>Kenshi_ExtendedStatsButton</c>).
    /// </summary>
    public AtlasRegion ExpandUpPressed { get; }

    /// <summary>
    /// Vanilla extended stats expand-down arrow normal sprite (<c>Kenshi_ExtendedStatsButton</c>).
    /// </summary>
    public AtlasRegion ExpandDownNormal { get; }

    /// <summary>
    /// Vanilla extended stats expand-down arrow hover sprite (<c>Kenshi_ExtendedStatsButton</c>).
    /// </summary>
    public AtlasRegion ExpandDownHover { get; }

    /// <summary>
    /// Vanilla extended stats expand-down arrow pressed sprite (<c>Kenshi_ExtendedStatsButton</c>).
    /// </summary>
    public AtlasRegion ExpandDownPressed { get; }

    /// <summary>
    /// Build mode button normal / hover / pushed sprites.
    /// </summary>
    public AtlasRegion BuildNormal { get; }

    /// <summary>
    /// Build mode button hover sprite.
    /// </summary>
    public AtlasRegion BuildHover { get; }

    /// <summary>
    /// Build mode button pushed sprite.
    /// </summary>
    public AtlasRegion BuildPressed { get; }

    /// <summary>
    /// Character run speed icons (<c>Walk</c>, <c>Jog</c>, <c>Run</c>, <c>Group</c>).
    /// </summary>
    public AtlasRegion[] RunSpeedIcons { get; } = new AtlasRegion[4];

    /// <summary>
    /// Medical bar fill textures: <c>Life</c>, <c>Healed</c>, <c>Stunned</c>, <c>Hurt</c>, <c>Robot</c>, <c>Splint</c>, <c>Crushed</c>.
    /// </summary>
    public AtlasRegion BarLife { get; }

    /// <summary>
    /// Bandaged / healed life bar fill.
    /// </summary>
    public AtlasRegion BarHealed { get; }

    /// <summary>
    /// Stunned / wear cap bar fill.
    /// </summary>
    public AtlasRegion BarStunned { get; }

    /// <summary>
    /// Cut / hurt life bar fill.
    /// </summary>
    public AtlasRegion BarHurt { get; }

    /// <summary>
    /// Robotic limb bar fill.
    /// </summary>
    public AtlasRegion BarRobot { get; }

    /// <summary>
    /// Splinted limb bar fill.
    /// </summary>
    public AtlasRegion BarSplint { get; }

    /// <summary>
    /// Crushed / damaged bar fill.
    /// </summary>
    public AtlasRegion BarCrushed { get; }

    /// <summary>
    /// Progress bar empty trough (<c>ProgressBarEmptySkin</c>).
    /// </summary>
    public AtlasRegion ProgressEmpty { get; }

    /// <summary>
    /// Progress bar filled meter (<c>ProgressBarFilledSkin</c>).
    /// </summary>
    public AtlasRegion ProgressFilled { get; }

    /// <summary>
    /// Vanilla <c>Kenshi_PausedTextSkin</c> / <c>Kenshi_FloatingPanelSkin</c> region for the Paused banner.
    /// </summary>
    public AtlasRegion PausedPanel { get; }

    /// <summary>
    /// Header katana ornament crop from <c>Kenshi_UI.png</c>.
    /// </summary>
    public AtlasRegion KatanaOrnament { get; }

    /// <summary>
    /// Vanilla Kenshi squad portrait background (<c>Kenshi_PortraitImage</c> <c>Background/Normal</c>).
    /// </summary>
    public AtlasRegion PortraitBgNormal { get; }

    /// <summary>
    /// Vanilla Kenshi hurt/danger squad portrait background (<c>Kenshi_PortraitImage</c> <c>Background/Hurt</c>).
    /// </summary>
    public AtlasRegion PortraitBgHurt { get; }

    /// <summary>
    /// Vanilla Kenshi being-eaten squad portrait overlay (<c>Kenshi_PortraitImage</c> <c>FrontOverlay/Eaten</c>).
    /// </summary>
    public AtlasRegion PortraitEaten { get; }

    /// <summary>
    /// Vanilla Kenshi imprisoned squad portrait overlay (<c>Kenshi_PortraitImage</c> <c>FrontOverlay/Prison</c>).
    /// </summary>
    public AtlasRegion PortraitPrison { get; }

    /// <summary>
    /// Vanilla Kenshi enslaved squad portrait overlay (<c>Kenshi_PortraitImage</c> <c>FrontOverlay/Slave</c>).
    /// </summary>
    public AtlasRegion PortraitSlave { get; }

    #endregion

    #region Construction

    /// <summary>
    /// Loads <c>Kenshi_UI.png</c> via <paramref name="resolve"/> and indexes all UI regions on <paramref name="gpu"/>.
    /// </summary>
    public MeitouAtlas(IGpuContext gpu, MyGuiResources resources, Func<string, string?> resolve, RgbaImage? preloaded = null)
    {
        _whiteTexture = UploadRgba(gpu, new RgbaImage(1, 1, [255, 255, 255, 255]), "Meitou UI White");
        White = Sampled(gpu, _whiteTexture);

        var image = preloaded ?? LoadAtlasImage(resolve);
        if (image is null)
        {
            Atlas = White;
            PaperLuminance = 0.44f;
            PaperInkColour = new(0.078f, 0.031f, 0.024f, 1f);
            return;
        }

        Texture = UploadRgba(gpu, image, "Meitou UI Atlas");
        Atlas = Sampled(gpu, Texture);

        float w = image.Width, h = image.Height;
        PaperLuminance = MenuArt.MeanLuminance(image, MenuArt.PaperCrop);
        PaperInkColour = ResolvePaperInk(resources, PaperLuminance);

        Rust = Region(w, h, 1620, 136, 200, 510);
        PaperInner = Region(w, h, 351, 456, 166, 83);
        PaperDeckled = Region(w, h, 344, 449, 180, 96);
        ButtonRaised = Region(w, h, MenuArt.ButtonSkin(image, pushed: false));
        ButtonPressed = Region(w, h, MenuArt.ButtonSkin(image, pushed: true));
        InventorySlot = SkinRegion(resources, w, h, "Kenshi_InventorySlotSkin", "normal", default);
        InventorySlotDisabled = SkinRegion(resources, w, h, "Kenshi_InventorySlotSkin", "disabled", default);
        BiomeLine = SkinBoundsRegion(resources, w, h, "Kenshi_WhiteLine2", "normal", new(429, 300, 291, 8));
        MessageBanner = Region(w, h, 761, 251, 170, 70);
        CloseNormal = Region(w, h, 697, 542, 31, 32);
        CloseHover = Region(w, h, 733, 542, 31, 32);
        ClosePressed = Region(w, h, 769, 542, 31, 32);
        TickOff = SkinRegion(resources, w, h, "Kenshi_TickBoxSkin", "normal", new(601, 456, 35, 33));
        TickOn = SkinRegion(resources, w, h, "Kenshi_TickBoxSkin", "normal_checked", new(639, 456, 35, 33));

        LoadSpeedButtons(resources, w, h);

        FloorDownNormal = SkinRegion(resources, w, h, "Kenshi_FloorArrowDownSkin", "normal", new(814, 720, 49, 31));
        FloorDownHover = SkinRegion(resources, w, h, "Kenshi_FloorArrowDownSkin", "highlighted", new(815, 679, 49, 31));
        FloorUpNormal = SkinRegion(resources, w, h, "Kenshi_FloorArrowUpSkin", "normal", new(750, 718, 50, 34));
        FloorUpHover = SkinRegion(resources, w, h, "Kenshi_FloorArrowUpSkin", "highlighted", new(751, 677, 50, 34));

        ExpandUpNormal = SkinRegion(resources, w, h, "Kenshi_ExtendedStatsButton", "normal", new(786, 499, 37, 36));
        ExpandUpHover = SkinRegion(resources, w, h, "Kenshi_ExtendedStatsButton", "highlighted", new(786, 458, 37, 36));
        ExpandUpPressed = SkinRegion(resources, w, h, "Kenshi_ExtendedStatsButton", "pushed", new(786, 416, 37, 36));
        ExpandDownNormal = SkinRegion(resources, w, h, "Kenshi_ExtendedStatsButton", "normal_checked", new(836, 499, 37, 36));
        ExpandDownHover = SkinRegion(resources, w, h, "Kenshi_ExtendedStatsButton", "highlighted_checked", new(836, 458, 37, 36));
        ExpandDownPressed = SkinRegion(resources, w, h, "Kenshi_ExtendedStatsButton", "pushed_checked", new(836, 416, 37, 36));

        BuildNormal = SkinRegion(resources, w, h, "Kenshi_BuildButtonSkin", "normal", new(1068, 550, 74, 52));
        BuildHover = SkinRegion(resources, w, h, "Kenshi_BuildButtonSkin", "highlighted", new(1068, 606, 74, 52));
        BuildPressed = SkinRegion(resources, w, h, "Kenshi_BuildButtonSkin", "pushed", new(1068, 662, 74, 52));

        string[] speedNames = ["Walk", "Jog", "Run", "Group"];
        for (int i = 0; i < 4; i++)
        {
            RunSpeedIcons[i] = ImageSetRegion(resources, w, h, "Kenshi_CharacterSpeedSet", "Icons", speedNames[i]);
            if (!RunSpeedIcons[i].Valid) RunSpeedIcons[i] = Region(w, h, 1100 + i * 50, 765, 50, 50);
        }

        BarLife = SkinRegion(resources, w, h, "Kenshi_LifeBarSkin", "normal", new(338, 640, 300, 26));
        BarHealed = SkinRegion(resources, w, h, "Kenshi_LifeBarHealedSkin", "normal", new(338, 614, 300, 26));
        BarStunned = SkinRegion(resources, w, h, "Kenshi_LifeBarStunnedSkin", "normal", new(338, 666, 300, 26));
        BarHurt = SkinRegion(resources, w, h, "Kenshi_LifeBarHurtSkin", "normal", new(338, 692, 300, 26));
        BarRobot = SkinRegion(resources, w, h, "Kenshi_LifeBarRobotSkin", "normal", new(338, 148, 300, 26));
        BarSplint = SkinRegion(resources, w, h, "Kenshi_LifeBarSplintSkin", "normal", new(338, 586, 300, 28));
        BarCrushed = SkinRegion(resources, w, h, "Kenshi_LifeBarCrushedSkin", "normal", new(338, 117, 300, 26));

        ProgressEmpty = SkinRegion(resources, w, h, "Kenshi_ProgressBarEmptySkin", "normal", new(900, 479, 140, 16));
        ProgressFilled = SkinRegion(resources, w, h, "Kenshi_ProgressBarFilledSkin", "normal", new(900, 458, 140, 16));

        PausedPanel = Region(w, h, 1074, 367, 246, 172);
        KatanaOrnament = SkinRegion(resources, w, h, "Kenshi_NamePanelSkin", "normal", new(0, 580, 330, 65));
        PortraitBgNormal = ImageSetRegion(resources, w, h, "Kenshi_PortraitImage", "Background", "Normal");
        if (!PortraitBgNormal.Valid) PortraitBgNormal = Region(w, h, 456, 335, 60, 60);
        PortraitBgHurt = ImageSetRegion(resources, w, h, "Kenshi_PortraitImage", "Background", "Hurt");
        if (!PortraitBgHurt.Valid) PortraitBgHurt = Region(w, h, 392, 335, 60, 60);
        PortraitEaten = ImageSetRegion(resources, w, h, "Kenshi_PortraitImage", "FrontOverlay", "Eaten");
        if (!PortraitEaten.Valid) PortraitEaten = Region(w, h, 808, 88, 122, 131);
        PortraitPrison = ImageSetRegion(resources, w, h, "Kenshi_PortraitImage", "FrontOverlay", "Prison");
        if (!PortraitPrison.Valid) PortraitPrison = Region(w, h, 268, 262, 122, 131);
        PortraitSlave = ImageSetRegion(resources, w, h, "Kenshi_PortraitImage", "FrontOverlay", "Slave");
        if (!PortraitSlave.Valid) PortraitSlave = Region(w, h, 146, 262, 122, 131);

        var ribCrop = BuildRibCageTexture(image, resources, out var ribHoles);
        if (ribCrop is not null)
        {
            _ribCageTexture = UploadRgba(gpu, ribCrop, "Meitou UI Rib Cage");
            RibCage = Sampled(gpu, _ribCageTexture);
            RibHoles = ribHoles;
        }

        var katanaCrop = BuildKatanaTexture(image, resources);
        if (katanaCrop is not null)
        {
            _katanaTexture = UploadRgba(gpu, katanaCrop, "Meitou UI Katana");
            Katana = Sampled(gpu, _katanaTexture);
            KatanaAspect = katanaCrop.Width / (float)Math.Max(katanaCrop.Height, 1);
        }

        var speedStrip = BuildRunSpeedIconsTexture(image, RunSpeedIcons);
        if (speedStrip is not null)
        {
            _runSpeedIconsTexture = UploadRgba(gpu, speedStrip, "Meitou UI Run Speed Icons");
            RunSpeedIconStrip = Sampled(gpu, _runSpeedIconsTexture);
        }
    }

    #endregion

    #region Private Helpers

    /// <summary>
    /// Decodes <c>Kenshi_UI.png</c> through <paramref name="resolve"/>.
    /// </summary>
    static RgbaImage? LoadAtlasImage(Func<string, string?> resolve)
    {
        try
        {
            if (resolve(FileName) is { } path) return TextureLoader.LoadFile(path, allMips: false).Levels[0];
        }
        catch (Exception e) when (e is IOException or InvalidDataException or NotSupportedException or OutOfMemoryException)
        {
            Console.Error.WriteLine($"ui        Meitou HUD atlas did not load ({e.Message})");
        }

        return null;
    }

    /// <summary>
    /// Uploads an <see cref="RgbaImage"/> to <paramref name="gpu"/> as <see cref="InternalFormat.Rgba8"/>.
    /// </summary>
    static GpuTexture UploadRgba(IGpuContext gpu, RgbaImage image, string name)
    {
        using var upload = gpu.Uploads.Begin();
        var texture = upload.Create(new TextureDesc(InternalFormat.Rgba8, image.Width, image.Height, Name: name));
        upload.Write(texture, 0, 0, new PixelRect(0, 0, (uint)image.Width, (uint)image.Height), image.Pixels);
        return texture;
    }

    /// <summary>
    /// Builds a clamped linear <see cref="SampledTexture"/> for <paramref name="texture"/>.
    /// </summary>
    static SampledTexture Sampled(IGpuContext gpu, GpuTexture texture) =>
        new(gpu.Samplers.Get(SamplerDesc.Clamped(TextureMinFilter.Linear, TextureMagFilter.Linear)), texture.View());

    /// <summary>
    /// Converts pixel coordinates to a normalized <see cref="AtlasRegion"/>.
    /// </summary>
    static AtlasRegion Region(float atlasW, float atlasH, float x, float y, float w, float h)
    {
        if (atlasW <= 0 || atlasH <= 0 || w <= 0 || h <= 0) return default;
        return new AtlasRegion(new Vector4(x / atlasW, y / atlasH, w / atlasW, h / atlasH), w, h);
    }

    /// <summary>
    /// The region of the pixel rectangle <paramref name="r"/> in an atlas of <paramref name="atlasW"/> by <paramref name="atlasH"/>.
    /// </summary>
    static AtlasRegion Region(float atlasW, float atlasH, UiRect r) => Region(atlasW, atlasH, r.X, r.Y, r.Width, r.Height);

    /// <summary>
    /// Fills <see cref="SpeedButtons"/> from the <c>Kenshi_TimeSpeedButton*Skin</c> skins. A skin without a selected state shows the current speed
    /// pushed, as the control painters do (<see cref="UiPainter"/>'s skin states).
    /// </summary>
    void LoadSpeedButtons(MyGuiResources resources, float w, float h)
    {
        for (int i = 0; i < 4; i++)
        {
            string skin = $"Kenshi_TimeSpeedButton{i + 1}Skin";
            float sy = 550 + i * 53;
            UiRect[] fallbacks = [new(879, sy, 46, 52), new(926, sy, 46, 52), new(973, sy, 46, 52)];

            for (int state = 0; state < SpeedButtonStates.Length; state++)
            {
                string name = state < 3 || SkinHasState(resources, skin, SpeedButtonStates[state]) ? SpeedButtonStates[state] : "pushed";
                SpeedButtons[i, state] = SkinRegion(resources, w, h, skin, name, fallbacks[Math.Min(state, 2)]);
            }
        }
    }

    /// <summary>
    /// Whether skin <paramref name="skinName"/> in <paramref name="resources"/> draws state <paramref name="state"/>.
    /// </summary>
    static bool SkinHasState(MyGuiResources resources, string skinName, string state) =>
        resources.Skins.TryGetValue(skinName, out var skin) && skin.Parts.Any(p => p.States.ContainsKey(state));

    /// <summary>
    /// Reads a skin state rectangle from <paramref name="resources"/> when available, else uses <paramref name="fallback"/>.
    /// </summary>
    static AtlasRegion SkinRegion(MyGuiResources resources, float atlasW, float atlasH, string skinName, string state, UiRect fallback)
    {
        if (resources.Skins.TryGetValue(skinName, out var skin))
        {
            foreach (var part in skin.Parts)
            {
                if (part.States.TryGetValue(state, out var r) && r.Width > 0 && r.Height > 0)
                    return Region(atlasW, atlasH, r.X, r.Y, r.Width, r.Height);
            }

            foreach (var part in skin.Parts)
            {
                if (part.States.TryGetValue("normal", out var r) && r.Width > 0 && r.Height > 0)
                    return Region(atlasW, atlasH, r.X, r.Y, r.Width, r.Height);
            }
        }

        return Region(atlasW, atlasH, fallback.X, fallback.Y, fallback.Width, fallback.Height);
    }

    /// <summary>
    /// Reads the union rectangle of all parts of <paramref name="skinName"/> in <paramref name="state"/> (for multi-part strips such as
    /// <c>Kenshi_WhiteLine2</c>), falling back to <paramref name="fallback"/> when absent.
    /// </summary>
    static AtlasRegion SkinBoundsRegion(MyGuiResources resources, float atlasW, float atlasH, string skinName, string state, UiRect fallback)
    {
        if (resources.Skins.TryGetValue(skinName, out var skin))
        {
            float minX = float.PositiveInfinity, minY = float.PositiveInfinity;
            float maxX = float.NegativeInfinity, maxY = float.NegativeInfinity;
            foreach (var part in skin.Parts)
            {
                if (!part.States.TryGetValue(state, out var r) && !part.States.TryGetValue("normal", out r)) continue;
                if (r.Width <= 0 || r.Height <= 0) continue;

                minX = MathF.Min(minX, r.X);
                minY = MathF.Min(minY, r.Y);
                maxX = MathF.Max(maxX, r.X + r.Width);
                maxY = MathF.Max(maxY, r.Y + r.Height);
            }

            if (maxX > minX && maxY > minY) return Region(atlasW, atlasH, minX, minY, maxX - minX, maxY - minY);
        }

        return Region(atlasW, atlasH, fallback.X, fallback.Y, fallback.Width, fallback.Height);
    }

    /// <summary>
    /// Resolves a named frame from an XML <c>ResourceImageSet</c> in <paramref name="resources"/>.
    /// </summary>
    static AtlasRegion ImageSetRegion(MyGuiResources resources, float atlasW, float atlasH, string imageSet, string group, string name)
    {
        var props = new Dictionary<string, string>(3, StringComparer.Ordinal)
        {
            ["ImageResource"] = imageSet,
            ["ImageGroup"] = group,
            ["ImageName"] = name,
        };
        if (MyGuiImages.Resolve(resources, props) is { } img && img.Source.Width > 0 && img.Source.Height > 0)
            return Region(atlasW, atlasH, img.Source.X, img.Source.Y, img.Source.Width, img.Source.Height);

        return default;
    }

    /// <summary>
    /// Derives the rib-cage overlay from <c>Kenshi_HealthPanelTopSkin</c> (<c>240, 755, 350, 325</c>), measuring the 9 transparent bar cutouts from
    /// the loaded texture so modded UI skins (such as Dark UI) stay aligned with their bars, or returning null when the skin has no 9-bar mask.
    /// </summary>
    static RgbaImage? BuildRibCageTexture(RgbaImage atlas, MyGuiResources resources, out (float Top, float Height)[]? holes)
    {
        holes = null;
        UiRect src = new(240, 755, 350, 325);
        if (resources.Skins.TryGetValue("Kenshi_HealthPanelTopSkin", out var skin))
        {
            foreach (var part in skin.Parts)
            {
                if (part.States.TryGetValue("normal", out var r) && r.Width > 100 && r.Height > 100)
                {
                    src = r;
                    break;
                }
            }
        }

        int srcX = Math.Clamp((int)src.X, 0, atlas.Width - 1);
        int srcY = Math.Clamp((int)src.Y, 0, atlas.Height - 1);
        int srcW = Math.Clamp((int)MathF.Round(src.Width), 0, atlas.Width - srcX);
        int srcH = Math.Clamp((int)MathF.Round(src.Height), 0, atlas.Height - srcY);
        if (srcW < 32 || srcH < 32) return null;

        var bands = DetectRibBands(atlas, srcX, srcY, srcW, srcH);
        if (bands is null) return null;

        int gap = Math.Max(0, bands[1].Top - (bands[0].Top + bands[0].Height));
        int pad = Math.Clamp(gap * 3 / 4, 4, Math.Max(8, srcH / 32));
        int cropX = (int)MathF.Round(srcW * (2f / 350f));
        int cropW = (int)MathF.Round(srcW * (285f / 350f));
        int cropY = Math.Max(0, bands[0].Top - pad);
        int cropBottom = Math.Min(srcH, bands[8].Top + bands[8].Height + pad);
        int sx = Math.Clamp(srcX + cropX, 0, atlas.Width - 1);
        int sy = Math.Clamp(srcY + cropY, 0, atlas.Height - 1);
        int sw = Math.Clamp(cropW, 1, atlas.Width - sx);
        int sh = Math.Clamp(cropBottom - cropY, 1, atlas.Height - sy);
        if (sw < 16 || sh < 16) return null;

        holes = new (float Top, float Height)[9];
        for (int i = 0; i < 9; i++)
            holes[i] = ((bands[i].Top - cropY) / (float)sh, bands[i].Height / (float)sh);

        var dest = new RgbaImage(sw, sh);
        for (int y = 0; y < sh; y++)
        {
            int srcRow = (sy + y) * atlas.Width * 4 + sx * 4;
            Array.Copy(atlas.Pixels, srcRow, dest.Pixels, y * sw * 4, sw * 4);
        }

        return dest;
    }

    /// <summary>
    /// Scans the alpha channel of <c>Kenshi_HealthPanelTopSkin</c> across the bar track width for 9 interior transparent bar cutouts.
    /// Returns the 9 evenly-spaced bands in skin-local Y pixels, or null when the skin does not have 9 bar holes.
    /// </summary>
    static (int Top, int Height)[]? DetectRibBands(RgbaImage atlas, int srcX, int srcY, int srcW, int srcH)
    {
        int x0 = srcX + (int)(srcW * 0.18f);
        int x1 = srcX + (int)(srcW * 0.68f);
        if (x1 <= x0) return null;

        int minH = Math.Max(8, srcH / 30);
        var bands = new List<(int Top, int Height)>(12);
        bool inHole = false;
        int start = 0;
        for (int y = 0; y < srcH; y++)
        {
            int rowOff = (srcY + y) * atlas.Width * 4;
            int total = 0, trans = 0;
            for (int x = x0; x < x1; x += 2)
            {
                total++;
                if (atlas.Pixels[rowOff + x * 4 + 3] < 128) trans++;
            }

            bool isHole = total > 0 && trans * 10 >= total * 7;
            if (isHole && !inHole)
            {
                inHole = true;
                start = y;
            }
            else if (!isHole && inHole)
            {
                inHole = false;
                if (start > 0 && y - start >= minH) bands.Add((start, y - start));
            }
        }

        if (bands.Count < 9) return null;
        if (bands.Count == 9) return [.. bands];

        // More than 9 cutouts (e.g. a transparent header box above the bars): pick the 9 consecutive bands with the most uniform pitch.
        int bestStart = bands.Count - 9;
        float bestVar = float.PositiveInfinity;
        for (int s = 0; s <= bands.Count - 9; s++)
        {
            float mean = (bands[s + 8].Top - bands[s].Top) / 8f;
            float var = 0f;
            for (int i = 0; i < 8; i++)
            {
                float d = (bands[s + i + 1].Top - bands[s + i].Top) - mean;
                var += d * d;
            }

            if (var < bestVar)
            {
                bestVar = var;
                bestStart = s;
            }
        }

        var result = new (int Top, int Height)[9];
        for (int i = 0; i < 9; i++) result[i] = bands[bestStart + i];
        return result;
    }

    /// <summary>
    /// Extracts ONLY the katana silhouette sitting on top of <c>Kenshi_NamePanelSkin</c> (<c>x=218..320, y=1..18</c> inside <c>0, 580, 330, 65</c>),
    /// excluding the wide horizontal border bar at <c>y &gt;= 19</c> so the katana renders crisp and unsquished.
    /// </summary>
    internal static RgbaImage? BuildKatanaTexture(RgbaImage atlas, MyGuiResources? resources)
    {
        UiRect src = new(0, 580, 330, 65);
        if (resources is not null && resources.Skins.TryGetValue("Kenshi_NamePanelSkin", out var skin))
        {
            foreach (var part in skin.Parts)
            {
                if (part.States.TryGetValue("normal", out var r) && r.Width > 100 && r.Height > 20)
                {
                    src = r;
                    break;
                }
            }
        }

        int sx = Math.Clamp((int)MathF.Round(src.X + src.Width * (216f / 330f)), 0, atlas.Width - 1);
        int sy = Math.Clamp((int)MathF.Round(src.Y + src.Height * (1f / 65f)), 0, atlas.Height - 1);
        int sw = Math.Clamp((int)MathF.Round(src.Width * (104f / 330f)), 1, atlas.Width - sx);
        int sh = Math.Clamp((int)MathF.Round(src.Height * (17f / 65f)), 1, atlas.Height - sy);

        int minX = sw, maxX = -1, minY = sh, maxY = -1;
        for (int y = 0; y < sh; y++)
        {
            int row = (sy + y) * atlas.Width * 4;
            for (int x = 0; x < sw; x++)
            {
                if (atlas.Pixels[row + (sx + x) * 4 + 3] > 28)
                {
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }
        }

        if (maxX <= minX || maxY <= minY) return null;
        int cw = maxX - minX + 1;
        int ch = maxY - minY + 1;
        var dest = new RgbaImage(cw, ch);
        for (int y = 0; y < ch; y++)
        {
            int srcRow = (sy + minY + y) * atlas.Width * 4 + (sx + minX) * 4;
            Array.Copy(atlas.Pixels, srcRow, dest.Pixels, y * cw * 4, cw * 4);
        }

        return dest;
    }

    /// <summary>
    /// Builds a 4-cell white alpha-mask strip (Walk, Jog, Run, Group) from the dark-ink <c>Kenshi_CharacterSpeedSet</c> / <c>Icons</c>
    /// sprites so they can be tinted in light ink on dark HUD plates.
    /// </summary>
    static RgbaImage? BuildRunSpeedIconsTexture(RgbaImage atlas, AtlasRegion[] regions)
    {
        const int cell = 50;
        var dest = new RgbaImage(cell * 4, cell);
        bool any = false;

        for (int i = 0; i < 4; i++)
        {
            var r = regions[i];
            if (!r.Valid) continue;

            int sx = Math.Clamp((int)MathF.Round(r.RectUv.X * atlas.Width), 0, atlas.Width - 1);
            int sy = Math.Clamp((int)MathF.Round(r.RectUv.Y * atlas.Height), 0, atlas.Height - 1);
            int sw = Math.Clamp((int)MathF.Round(r.PixelWidth), 1, Math.Min(cell, atlas.Width - sx));
            int sh = Math.Clamp((int)MathF.Round(r.PixelHeight), 1, Math.Min(cell, atlas.Height - sy));
            int ox = i * cell + (cell - sw) / 2;
            int oy = (cell - sh) / 2;

            for (int y = 0; y < sh; y++)
            {
                int srcRow = (sy + y) * atlas.Width * 4;
                int dstRow = (oy + y) * dest.Width * 4;
                for (int x = 0; x < sw; x++)
                {
                    byte a = atlas.Pixels[srcRow + (sx + x) * 4 + 3];
                    if (a == 0) continue;

                    int dst = dstRow + (ox + x) * 4;
                    dest.Pixels[dst] = 255;
                    dest.Pixels[dst + 1] = 255;
                    dest.Pixels[dst + 2] = 255;
                    dest.Pixels[dst + 3] = a;
                    any = true;
                }
            }
        }

        return any ? dest : null;
    }

    /// <summary>
    /// Computes readable ink colour on worn paper matching <see cref="PaperInk"/>.
    /// </summary>
    static Vector4 ResolvePaperInk(MyGuiResources resources, float paperLuminance) =>
        PaperInk.Pick(paperLuminance, MyGuiColours.TemplateInk(resources, "Kenshi_GenericTextBoxSkin"));

    #endregion

    /// <summary>
    /// Releases uploaded GPU textures.
    /// </summary>
    public void Dispose()
    {
        _runSpeedIconsTexture?.Dispose();
        _katanaTexture?.Dispose();
        _ribCageTexture?.Dispose();
        Texture?.Dispose();
        _whiteTexture.Dispose();
    }
}
