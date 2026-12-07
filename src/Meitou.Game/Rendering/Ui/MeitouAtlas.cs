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
    readonly GpuTexture? _atlasTexture;

    /// <summary>
    /// Derived rib-cage overlay GPU texture cropped from <c>Kenshi_HealthPanelTopSkin</c> with a clean right value column.
    /// </summary>
    readonly GpuTexture? _ribCageTexture;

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
    /// Sampled 1x1 white texture.
    /// </summary>
    public SampledTexture White { get; }

    /// <summary>
    /// Whether <c>Kenshi_UI.png</c> loaded cleanly.
    /// </summary>
    public bool HasAtlas => _atlasTexture is not null;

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
    /// Raised forged button skin (<c>Button1Skin</c> normal, <c>612, 766, 118, 45</c>).
    /// </summary>
    public AtlasRegion ButtonRaised { get; }

    /// <summary>
    /// Sunken forged button skin (<c>Button1Skin</c> pushed, <c>741, 766, 118, 45</c>).
    /// </summary>
    public AtlasRegion ButtonPressed { get; }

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
    /// Time speed button sprites indexed <c>[speed 0..3, state 0=normal/1=hover/2=active]</c>.
    /// </summary>
    public AtlasRegion[,] SpeedButtons { get; } = new AtlasRegion[4, 3];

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
    /// Header katana ornament crop from <c>Kenshi_UI.png</c> (derived from the classic top-left border sword ornament).
    /// </summary>
    public AtlasRegion KatanaOrnament { get; }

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

        _atlasTexture = UploadRgba(gpu, image, "Meitou UI Atlas");
        Atlas = Sampled(gpu, _atlasTexture);

        float w = image.Width, h = image.Height;
        PaperLuminance = MenuArt.MeanLuminance(image, MenuArt.PaperCrop);
        PaperInkColour = ResolvePaperInk(resources, PaperLuminance);

        Rust = Region(w, h, 1620, 136, 200, 510);
        PaperInner = Region(w, h, 346, 451, 176, 93);
        PaperDeckled = Region(w, h, 341, 446, 186, 102);
        ButtonRaised = Region(w, h, 612, 766, 118, 45);
        ButtonPressed = Region(w, h, 741, 766, 118, 45);
        MessageBanner = Region(w, h, 761, 251, 170, 70);
        CloseNormal = Region(w, h, 697, 542, 31, 32);
        CloseHover = Region(w, h, 733, 542, 31, 32);
        ClosePressed = Region(w, h, 769, 542, 31, 32);
        TickOff = SkinRegion(resources, w, h, "Kenshi_TickBoxSkin", "normal", new(601, 456, 35, 33));
        TickOn = SkinRegion(resources, w, h, "Kenshi_TickBoxSkin", "normal_checked", new(639, 456, 35, 33));

        for (int i = 0; i < 4; i++)
        {
            string skin = $"Kenshi_TimeSpeedButton{i + 1}Skin";
            float sy = 550 + i * 53;
            SpeedButtons[i, 0] = SkinRegion(resources, w, h, skin, "normal", new(879, sy, 46, 52));
            SpeedButtons[i, 1] = SkinRegion(resources, w, h, skin, "highlighted", new(926, sy, 46, 52));
            SpeedButtons[i, 2] = SkinRegion(resources, w, h, skin, "pushed", new(973, sy, 46, 52));
        }

        FloorDownNormal = SkinRegion(resources, w, h, "Kenshi_FloorDownButtonSkin", "normal", new(1152, 550, 32, 22));
        FloorDownHover = SkinRegion(resources, w, h, "Kenshi_FloorDownButtonSkin", "highlighted", new(1186, 550, 32, 22));
        FloorUpNormal = SkinRegion(resources, w, h, "Kenshi_FloorUpButtonSkin", "normal", new(1152, 576, 32, 22));
        FloorUpHover = SkinRegion(resources, w, h, "Kenshi_FloorUpButtonSkin", "highlighted", new(1186, 576, 32, 22));

        BuildNormal = SkinRegion(resources, w, h, "Kenshi_BuildButtonSkin", "normal", new(1068, 550, 74, 52));
        BuildHover = SkinRegion(resources, w, h, "Kenshi_BuildButtonSkin", "highlighted", new(1068, 606, 74, 52));
        BuildPressed = SkinRegion(resources, w, h, "Kenshi_BuildButtonSkin", "pushed", new(1068, 662, 74, 52));

        string[] speedNames = ["Walk", "Jog", "Run", "Group"];
        for (int i = 0; i < 4; i++)
            RunSpeedIcons[i] = ImageSetRegion(resources, w, h, "Kenshi_CharacterSpeedSet", "Speed", speedNames[i]);

        BarLife = SkinRegion(resources, w, h, "Kenshi_LifeBarSkin", "normal", new(338, 640, 300, 26));
        BarHealed = SkinRegion(resources, w, h, "Kenshi_LifeBarHealedSkin", "normal", new(338, 614, 300, 26));
        BarStunned = SkinRegion(resources, w, h, "Kenshi_LifeBarStunnedSkin", "normal", new(338, 666, 300, 26));
        BarHurt = SkinRegion(resources, w, h, "Kenshi_LifeBarHurtSkin", "normal", new(338, 692, 300, 26));
        BarRobot = SkinRegion(resources, w, h, "Kenshi_LifeBarRobotSkin", "normal", new(338, 148, 300, 26));
        BarSplint = SkinRegion(resources, w, h, "Kenshi_LifeBarSplintSkin", "normal", new(338, 614, 300, 26));
        BarCrushed = SkinRegion(resources, w, h, "Kenshi_LifeBarCrushedSkin", "normal", new(338, 692, 300, 26));

        ProgressEmpty = SkinRegion(resources, w, h, "Kenshi_ProgressBarEmptySkin", "normal", new(900, 479, 140, 16));
        ProgressFilled = SkinRegion(resources, w, h, "Kenshi_ProgressBarFilledSkin", "normal", new(900, 458, 140, 16));

        // Katana sword ornament sitting along the classic border strip of Kenshi_UI.png.
        KatanaOrnament = SkinRegion(resources, w, h, "Kenshi_MainPanelTopLeftSkin", "normal", new(1080, 110, 164, 30));

        var ribCrop = BuildRibCageTexture(image, resources);
        if (ribCrop is not null)
        {
            _ribCageTexture = UploadRgba(gpu, ribCrop, "Meitou UI Rib Cage");
            RibCage = Sampled(gpu, _ribCageTexture);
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
            if (resolve("Kenshi_UI.png") is { } path) return TextureLoader.LoadFile(path, allMips: false).Levels[0];
        }
        catch (Exception e) when (e is IOException or InvalidDataException or NotSupportedException)
        {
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
    /// Derives the rib-cage overlay from <c>Kenshi_HealthPanelTopSkin</c> (<c>240, 755, 350, 325</c>), fading out the right value column so
    /// tabular HP values sit cleanly beside the rib bars.
    /// </summary>
    static RgbaImage? BuildRibCageTexture(RgbaImage atlas, MyGuiResources resources)
    {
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

        int sx = Math.Clamp((int)src.X, 0, atlas.Width - 1);
        int sy = Math.Clamp((int)src.Y, 0, atlas.Height - 1);
        int sw = Math.Clamp((int)src.Width, 1, atlas.Width - sx);
        int sh = Math.Clamp((int)src.Height, 1, atlas.Height - sy);
        if (sw < 16 || sh < 16) return null;

        var dest = new RgbaImage(sw, sh);
        int clearStart = (int)(sw * 0.80f);
        int clearEnd = (int)(sw * 0.85f);

        for (int y = 0; y < sh; y++)
        {
            int srcRow = (sy + y) * atlas.Width * 4;
            int dstRow = y * sw * 4;
            for (int x = 0; x < sw; x++)
            {
                int si = srcRow + (sx + x) * 4;
                int di = dstRow + x * 4;
                byte a = atlas.Pixels[si + 3];
                if (x >= clearEnd)
                {
                    a = 0;
                }
                else if (x > clearStart)
                {
                    float fade = 1f - (float)(x - clearStart) / Math.Max(1, clearEnd - clearStart);
                    a = (byte)(a * fade);
                }

                dest.Pixels[di] = atlas.Pixels[si];
                dest.Pixels[di + 1] = atlas.Pixels[si + 1];
                dest.Pixels[di + 2] = atlas.Pixels[si + 2];
                dest.Pixels[di + 3] = a;
            }
        }

        return dest;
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
        _ribCageTexture?.Dispose();
        _atlasTexture?.Dispose();
        _whiteTexture.Dispose();
    }
}
