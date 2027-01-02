using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Meitou.Content;
using Meitou.Game.DevTools.Benchmark;
using Meitou.Game.Effects;
using Meitou.Game.Settings;
using Meitou.Game.Ui;
using Meitou.Modding;
using Meitou.Simulation.Movement.GroupTravel;

namespace Meitou.Game.Host;

/// <summary>
/// How the Graphics settings page positions the settings window (<see cref="UserConfig.GraphicsWindowDock"/>).
/// </summary>
enum GraphicsDockMode
{
    /// <summary>
    /// Stays at the settings window's normal size and position (the default).
    /// </summary>
    Normal,
    /// <summary>
    /// Docks as a narrow full-height panel on the left edge of the screen.
    /// </summary>
    Left,
    /// <summary>
    /// Docks as a narrow full-height panel on the right edge of the screen.
    /// </summary>
    Right
}

/// <summary>
/// The unit the run speed is shown in.
/// </summary>
enum SpeedUnit
{
    /// <summary>
    /// Miles per hour, as the game shows it (the default).
    /// </summary>
    Mph,
    /// <summary>
    /// Kilometres per hour.
    /// </summary>
    Kmh
}

/// <summary>
/// How the Meitou HUD's run speed control labels the mode it shows (Walk, Jog, Run, Group; <see cref="UserConfig.RunSpeedLabels"/>).
/// </summary>
enum RunSpeedLabelMode
{
    /// <summary>
    /// The mode's icon and its name beside it (the default).
    /// </summary>
    IconAndText,
    /// <summary>
    /// The icon alone; the name where the icon is missing.
    /// </summary>
    IconOnly,
    /// <summary>
    /// The name alone.
    /// </summary>
    TextOnly
}

/// <summary>
/// Whose frame generation the Frame generation setting turns on (<see cref="UserConfig.FrameGenerationVendor"/>): AMD's FSR 3 or FSR 4, or NVIDIA's DLSS.
/// </summary>
enum FrameGenerationVendor
{
    /// <summary>
    /// AMD's FSR 3 frame-interpolation swapchain (the default).
    /// </summary>
    Fsr,
    /// <summary>
    /// NVIDIA's DLSS frame generation through Streamline.
    /// </summary>
    Dlss,
    /// <summary>
    /// AMD's FSR 4 machine-learning frame generation.
    /// </summary>
    Fsr4
}

/// <summary>
/// When the next world tick runs during the world draw (<see cref="UserConfig.TickAhead"/>): never (Faithful), while ticks are expensive, or
/// always (the default).
/// </summary>
enum TickAheadMode
{
    /// <summary>
    /// Never: the world tick, then the draw, as the game does.
    /// </summary>
    Faithful,
    /// <summary>
    /// While a tick is expensive.
    /// </summary>
    Dynamic,
    /// <summary>
    /// Every frame (Meitou's default).
    /// </summary>
    Always
}

/// <summary>
/// The Metal display path's upscaler: none (the picture's size is the window's, or in full screen a whole division of the screen's), MetalFX temporal
/// at any preset scale, MetalFX spatial as an alternative, or TAA. The numbers are saved in <c>meitou.user.json</c>; <see cref="Disabled"/> is the
/// running state of <see cref="UserConfig.MetalUseUpscaling"/> off and is never saved as the <see cref="UserConfig.MetalUpscaler"/>.
/// </summary>
enum MetalUpscalerMode
{
    /// <summary>
    /// No upscaler (<see cref="UserConfig.MetalUseUpscaling"/> off, or MetalFX unavailable): the scene at the window's size, or in full screen at
    /// <see cref="UserConfig.MetalRenderDivisor"/> of the screen's, or in a window at its virtual Retina pixels
    /// (<see cref="UserConfig.MetalRetinaResolution"/> off), stretched to the screen with the nearest pixel. Was called Native.
    /// </summary>
    Disabled,
    /// <summary>
    /// MetalFX temporal upscaling at any preset scale (the default).
    /// </summary>
    Temporal,
    /// <summary>
    /// MetalFX spatial upscaling, as an alternative.
    /// </summary>
    Spatial,
    /// <summary>
    /// TAA.
    /// </summary>
    Taa
}

/// <summary>
/// The player's settings, kept in <c>meitou.user.json</c> (git-ignored) in the working directory, else next to the executable:
/// the frame limit, vsync, full screen, the simulation tick rate, the graphics sliders of the Tab panel (by label) and key bindings
/// (those that differ from the defaults, action name to comma-separated keys, as <see cref="Input.InputBindings.Apply"/> reads them). Written
/// back on exit.
/// One file is shared by every installed version (the launcher's data folder) and edited by the launcher too: docs/launcher.md "Graphics".
/// </summary>
sealed class UserConfig
{
    #region Settings

    /// <summary>
    /// The layout of this file, its <c>version</c> key; a file without one (written before it existed) is 1. Raise it when a key is renamed,
    /// retyped or read with a new meaning, and convert older files in <see cref="Migrate"/>. A Tab panel slider whose numbering changes
    /// takes a new label instead (<c>WorldFrame.UpscalerSliders</c>), so its old value is not misread.
    /// </summary>
    public const int CurrentVersion = 14;
    /// <summary>
    /// The default of <see cref="CharacterFlightSeconds"/>, and the distance from the view a squad member must be past for a double click to
    /// fly there.
    /// </summary>
    public const float DefaultFlightSeconds = 2, FlightDistance = 10000;
    /// <summary>
    /// <see cref="AttackSlots"/>'s Faithful value, the loaded game data's own number (1 in the base game, more under some mods), and its Meitou value.
    /// </summary>
    public const int FaithfulAttackSlots = 0, MeitouAttackSlots = 3;
    /// <summary>
    /// The Controls slider's range of <see cref="CameraRotateSpeed"/> (the original's 2 … 50).
    /// </summary>
    public const float MinCameraRotateSpeed = 2, MaxCameraRotateSpeed = 50;
    /// <summary>
    /// The range of <see cref="FontSize"/> (the original's slider -10 … 32).
    /// </summary>
    public const float MinFontSize = -10, MaxFontSize = 32;
    /// <summary>
    /// The range of <see cref="InterfaceScale"/> (50 … 200%).
    /// </summary>
    public const float MinInterfaceScale = 0.5f, MaxInterfaceScale = 2;
    /// <summary>
    /// The lowest <see cref="SettingsOpacity"/> (25%).
    /// </summary>
    public const float MinSettingsOpacity = 0.25f;
    /// <summary>
    /// The ranges of <see cref="CameraMoveSpeed"/> (150 … 1000) and <see cref="CameraZoomSpeed"/> (10 … 200), the original's.
    /// </summary>
    public const float MinCameraMoveSpeed = 150, MaxCameraMoveSpeed = 1000, MinCameraZoomSpeed = 10, MaxCameraZoomSpeed = 200;
    /// <summary>
    /// The range and default of <see cref="ShiftPanMultiplier"/>.
    /// </summary>
    public const float MinShiftPanMultiplier = 1.25f, MaxShiftPanMultiplier = 5, DefaultShiftPanMultiplier = 2;
    /// <summary>
    /// The range and default of <see cref="CorpseFlyRange"/>: 10% to 200% of the game's range; 30% (150 units) is Meitou's choice.
    /// </summary>
    public const float MinCorpseFlyRange = 0.1f, MaxCorpseFlyRange = 2, DefaultCorpseFlyRange = 0.3f;
    /// <summary>
    /// The range and default of proximity voice volume (<see cref="VoiceVolume"/>) and microphone gain (<see cref="VoiceMicGain"/>): 0% to 200%.
    /// </summary>
    public const float MinVoiceGain = 0, MaxVoiceGain = 2, DefaultVoiceGain = 1;
    /// <summary>
    /// Default voice activation threshold (<see cref="VoiceThreshold"/>).
    /// </summary>
    public const float DefaultVoiceThreshold = 0.12f;

    /// <summary>
    /// Default indoor/outdoor voice muffling strength (<see cref="VoiceInteriorMuffle"/>): 30% (slight muffling across building walls).
    /// </summary>
    public const float DefaultVoiceInteriorMuffle = 0.30f;
    /// <summary>
    /// The range and default of <see cref="PlayerTagRange"/>: horizontal units from the viewer's living characters within which another clan's
    /// overhead name tags show in multiplayer (0 hides them).
    /// </summary>
    public const float MinPlayerTagRange = 0, MaxPlayerTagRange = 3000, DefaultPlayerTagRange = 3000;
    /// <summary>
    /// The range and default of <see cref="PlayerTagDots"/>: on-screen player character threshold above which overlapping multiplayer name tags
    /// collapse to small faction dots (0 = always, <see cref="MaxPlayerTagDots"/> = off, default 20).
    /// </summary>
    public const int MinPlayerTagDots = 0, MaxPlayerTagDots = 105, DefaultPlayerTagDots = 20;
    /// <summary>
    /// The Advanced settings' player squad and faction cap sliders: the server caps' range (<see cref="Simulation.ServerScaling.MaxCharacterCap"/>), with
    /// the base game's CONSTANTS values (30, 20, 10) as defaults.
    /// </summary>
    public const int MinSquadLimit = Simulation.ServerScaling.MinCharacterCap, MaxSquadLimit = Simulation.ServerScaling.MaxCharacterCap,
        DefaultMaxFactionSize = 30, DefaultMaxSquadSize = 20, DefaultMaxSquads = 10;

    /// <summary>
    /// The cap the covered "256 Squad Limit" mods set, the sliders' top before they reached
    /// <see cref="MaxSquadLimit"/>: marked with a hairline on their tracks.
    /// </summary>
    public const int ModSquadLimit = 256;

    /// <summary>
    /// The file's layout: <see cref="CurrentVersion"/>, or the newer one of a later release whose file this is (kept, so that release does not
    /// convert its own keys again).
    /// </summary>
    [BenchmarkNeutral]
    public int Version { get; set; } = CurrentVersion;
    /// <summary>
    /// Top-level keys this release does not know (a newer one's), written back as read.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Unknown { get; set; }

    /// <summary>
    /// Frames per second when vsync is off; 0 = unlimited. Engine default 150.
    /// </summary>
    [BenchmarkNeutral]
    public int FpsLimit { get; set; } = 150;
    /// <summary>
    /// Vsync on: the frames follow the display and <see cref="FpsLimit"/> is not applied; <c>--vsync</c> / <c>--no-vsync</c> override it for one run.
    /// </summary>
    [BenchmarkNeutral]
    public bool VSync { get; set; }
    /// <summary>
    /// Frame generation: a generated frame between each two rendered ones, by <see cref="FrameGenerationVendor"/>. FSR 3 and FSR 4 use
    /// AMD's Vulkan replacement swapchain, and DLSS uses Streamline. Off by default; followed while the game runs without a restart
    /// (<c>GameLoop.FollowFrameGeneration</c>).
    /// </summary>
    public bool FrameGeneration { get; set; }

    /// <summary>
    /// HDR10 output where the display offers it (followed while the game runs; docs/render-post.md "HDR output"). Off by default.
    /// </summary>
    [BenchmarkNeutral]
    public bool Hdr { get; set; }

    /// <summary>
    /// HDR output: the nits of the picture's white (the interface, sunlit ground).
    /// </summary>
    [BenchmarkNeutral]
    public float HdrPaperNits { get; set; }

    /// <summary>
    /// The picture's white in nits this frame: <see cref="HdrPaperNits"/>, or under <see cref="HdrPaperAuto"/> what Windows shows SDR white at (200
    /// where it cannot say).
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public float HdrPaperNitsNow => HdrPaperNits >= HdrPaperAuto ? HdrPaperNits : Rendering.Display.WindowsHdr.SdrWhiteNits() ?? 200;

    /// <summary>
    /// A <see cref="HdrPaperNits"/> below this is automatic.
    /// </summary>
    public const float HdrPaperAuto = 80;

    /// <summary>
    /// HDR output: the nits of the display's peak.
    /// </summary>
    [BenchmarkNeutral]
    public float HdrPeakNits { get; set; } = 1000;

    /// <summary>
    /// Whose frame generation <see cref="FrameGeneration"/> turns on: FSR 3 (the default), DLSS (Windows, RTX 40 or later, through Streamline), or FSR 4.
    /// </summary>
    public FrameGenerationVendor FrameGenerationVendor { get; set; }

    /// <summary>
    /// The frame generation to start with: off, or <see cref="FrameGenerationVendor"/>'s.
    /// </summary>
    [JsonIgnore]
    public Rendering.Post.FrameGenerationMethod FrameGenerationMethod
    {
        get => !FrameGeneration ? Rendering.Post.FrameGenerationMethod.Off : FrameGenerationVendor switch
        {
            FrameGenerationVendor.Dlss => Rendering.Post.FrameGenerationMethod.Dlss,
            FrameGenerationVendor.Fsr4 => Rendering.Post.FrameGenerationMethod.Fsr4,
            _ => Rendering.Post.FrameGenerationMethod.Fsr,
        };
        set
        {
            FrameGeneration = value != Rendering.Post.FrameGenerationMethod.Off;
            if (FrameGeneration)
                FrameGenerationVendor = value switch
                {
                    Rendering.Post.FrameGenerationMethod.Dlss => FrameGenerationVendor.Dlss,
                    Rendering.Post.FrameGenerationMethod.Fsr4 => FrameGenerationVendor.Fsr4,
                    _ => FrameGenerationVendor.Fsr,
                };
        }
    }
    /// <summary>
    /// Whether the Metal path uses an upscaler or none: with it off the scene renders at the window's size, or in full screen at
    /// <see cref="MetalRenderDivisor"/> of the screen's. Null until the player chooses: the screen decides at each start
    /// (<see cref="DefaultMetalUpscaling"/>). Off by itself when MetalFX is unavailable.
    /// </summary>
    [BenchmarkNeutral]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? MetalUseUpscaling { get; set; }
    /// <summary>
    /// The Metal upscaler used while <see cref="MetalUseUpscaling"/> is on, kept while it is off: MetalFX balanced (temporal at 0.50) by default.
    /// Never <see cref="MetalUpscalerMode.Disabled"/>.
    /// </summary>
    [BenchmarkNeutral]
    public MetalUpscalerMode MetalUpscaler { get; set; } = MetalUpscalerMode.Temporal;
    /// <summary>
    /// The Metal render scale; the default 0.50 is the balanced profile. The Metal settings panel edits it live.
    /// </summary>
    [BenchmarkNeutral]
    public float MetalRenderScale { get; set; } = 0.5f;
    /// <summary>
    /// Without the Metal upscaler, in full screen: the screen's size divided by this (1 to <see cref="MetalRenderDivisorMax"/>, whole
    /// numbers) is the size the scene renders at. In a window the scene is as large as the window. Null until the player chooses: the screen
    /// decides at each start (<see cref="DefaultMetalRenderDivisor"/>).
    /// </summary>
    [BenchmarkNeutral]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MetalRenderDivisor { get; set; }

    /// <summary>
    /// The tallest screen (pixels) that renders at its own size without MetalFX until the player chooses: the 1080p class (1920x1200, a 2560x1080
    /// ultrawide).
    /// </summary>
    public const int MetalUpscalingNativeHeight = 1200;

    /// <summary>
    /// <see cref="MetalUseUpscaling"/> before the player chooses, for a screen <paramref name="screenHeight"/> pixels tall (null: unknown): off on a
    /// Retina screen (two pixels per point), whose half resolution renders faster without MetalFX, which took 30-40% of the GPU time from 1080p
    /// to 4K (Observed, M6); off on a screen up to <see cref="MetalUpscalingNativeHeight"/> pixels, where every Apple-silicon GPU renders the
    /// screen's own size and MetalFX at 0.50 would make a quarter of the pixels; on elsewhere.
    /// </summary>
    public static bool DefaultMetalUpscaling(bool retina, int? screenHeight) =>
        !retina && !(screenHeight <= MetalUpscalingNativeHeight);

    /// <summary>
    /// <see cref="MetalRenderDivisor"/> before the player chooses: half the screen's size on a Retina screen (one pixel per point), else the
    /// screen's.
    /// </summary>
    public static int DefaultMetalRenderDivisor(bool retina) => retina ? 2 : 1;

    /// <summary>
    /// Without the Metal upscaler, in a window (full screen has <see cref="MetalRenderDivisor"/>): whether the scene renders at the window's real
    /// pixels (the default) or at its virtual Retina pixels, one per point, stretched to the window. It changes nothing where the window has one
    /// pixel per point.
    /// </summary>
    [BenchmarkNeutral]
    public bool MetalRetinaResolution { get; set; } = true;
    /// <summary>
    /// The largest <see cref="MetalRenderDivisor"/>.
    /// </summary>
    public const int MetalRenderDivisorMax = 4;
    /// <summary>
    /// Without the Metal upscaler and a render size below the screen's (full screen): the interface is drawn at the screen's size over the
    /// stretched picture (the default), else at the render size with it.
    /// </summary>
    [BenchmarkNeutral]
    public bool MetalUiAtScreenResolution { get; set; } = true;
    /// <summary>
    /// The interface style: Meitou (the default) or Faithful, the game's.
    /// </summary>
    public Meitou.Data.Ui.UiMode UiMode { get; set; } = Data.Ui.UiMode.Meitou;

    /// <summary>
    /// Medical bar style in the native Meitou HUD: <c>cage</c> (Rib Cage, default) or <c>clean</c> (Clean Bars).
    /// </summary>
    [BenchmarkNeutral]
    public string HudBarStyle { get; set; } = "cage";

    /// <summary>
    /// Medical bar colours in the native Meitou HUD's inspector: <c>paper</c> (the game's paper bar textures, default) or <c>colour</c> (flat
    /// green, blue and amber fills).
    /// </summary>
    [BenchmarkNeutral]
    public string HudBarColours { get; set; } = "paper";

    /// <summary>
    /// Rust grain blend opacity on Meitou HUD plates (<c>0.25..0.90</c>, default <c>0.65</c>).
    /// </summary>
    [BenchmarkNeutral]
    public float HudRustOpacity { get; set; } = 0.65f;

    /// <summary>
    /// Overall Meitou HUD plate opacity (<c>0.50..1.00</c>, default <c>1.00</c>).
    /// </summary>
    [BenchmarkNeutral]
    public float HudPlateOpacity { get; set; } = 1.00f;

    /// <summary>
    /// Whether inventory and container slot tiles in the Meitou UI use the darker recessed look instead of vanilla slot tiles (default false).
    /// </summary>
    [BenchmarkNeutral]
    public bool HudDarkInventorySlots { get; set; }

    /// <summary>Slot darkness percentage. Older settings use HudDarkInventorySlots.</summary>
    [BenchmarkNeutral]
    public int? SlotDarkness { get; set; }

    /// <summary>Restore manually placed item windows.</summary>
    [BenchmarkNeutral]
    public bool RememberWindows { get; set; }

    /// <summary>Save item window placements across sessions.</summary>
    [BenchmarkNeutral]
    public bool PersistWindows { get; set; }

    /// <summary>Fractional top-left positions in the available viewport travel by screen.</summary>
    [BenchmarkNeutral]
    public Dictionary<string, float[]>? WindowPositions { get; set; }

    /// <summary>Show the attack pointer over valid attack move ground.</summary>
    [BenchmarkNeutral]
    public bool AttackCursor { get; set; } = true;

    /// <summary>Master switch. Earlier builds stored just the individual rules.</summary>
    [BenchmarkNeutral]
    public bool? ShowBuildingInteriors { get; set; }

    /// <summary>Keep the earlier settings active until the master switch is explicitly changed.</summary>
    [JsonIgnore]
    internal bool InteriorViewsEnabled => ShowBuildingInteriors ?? (BuildInteriors || HoverInteriors || CameraInteriors);

    /// <summary>Open the building at the strategy camera pivot.</summary>
    [BenchmarkNeutral]
    public bool CameraInteriors { get; set; }

    /// <summary>Restrict the optional views to build mode without opening any additional rooms by itself.</summary>
    [BenchmarkNeutral]
    public bool InteriorsBuildOnly { get; set; }

    /// <summary>Open owned ground floors in build mode.</summary>
    [BenchmarkNeutral]
    public bool BuildInteriors { get; set; }

    /// <summary>Open the ground floor under the pointer.</summary>
    [BenchmarkNeutral]
    public bool HoverInteriors { get; set; }

    /// <summary>Limit stat-driven changes to the drawn physique.</summary>
    [BenchmarkNeutral]
    public bool BodyMorphCap { get; set; }

    /// <summary>Include player characters in the visual cap.</summary>
    [BenchmarkNeutral]
    public bool CapPlayerBody { get; set; } = true;

    /// <summary>Shared maximum visual stat level.</summary>
    [BenchmarkNeutral]
    public int BodyMorphLimit { get; set; } = 100;

    /// <summary>The external code mod supplies the appearance when loaded.</summary>
    [JsonIgnore]
    internal bool ExternalBodyCap { get; set; }

    /// <summary>The drawing limit for a human character, or none when the port handles it.</summary>
    internal int? VisualLimit(bool player) => BodyMorphCap && !ExternalBodyCap && (!player || CapPlayerBody)
        ? Math.Clamp(BodyMorphLimit, 1, 1000) : null;

    /// <summary>Normalized slot darkness, falling back to the original switch.</summary>
    [JsonIgnore]
    internal float InventoryDarkness => Math.Clamp(SlotDarkness ?? (HudDarkInventorySlots ? 100 : 0), 0, 100) / 100f;

    /// <summary>
    /// Whether inventory and container items display quality-colored borders with a subtle inward fade (default false).
    /// </summary>
    [BenchmarkNeutral]
    public bool HudItemQualityBorders { get; set; }

    /// <summary>
    /// Squad bar background style: <c>frameless</c> (default) or <c>solid</c>.
    /// </summary>
    [BenchmarkNeutral]
    public string HudSquadBackground { get; set; } = "frameless";

    /// <summary>
    /// Squad switcher layout: <c>bottom</c> (default), <c>top</c>, or <c>stepper</c>.
    /// </summary>
    [BenchmarkNeutral]
    public string HudSquadTabs { get; set; } = "bottom";

    /// <summary>
    /// Horizontal alignment of portraits inside the squad bar: <c>left</c>, <c>center</c> (default), or <c>right</c>.
    /// </summary>
    [BenchmarkNeutral]
    public string HudSquadAlign { get; set; } = "center";

    /// <summary>
    /// Vertical alignment of portraits inside the squad bar: <c>top</c>, <c>center</c> (default), or <c>bottom</c>.
    /// </summary>
    [BenchmarkNeutral]
    public string HudSquadVAlign { get; set; } = "center";

    /// <summary>
    /// Squad bar portrait edge framing mode: <c>fade</c> (default), <c>clip</c> (hard cut-off), or <c>overflow</c>.
    /// </summary>
    [BenchmarkNeutral]
    public string HudSquadPortraitEdge { get; set; } = "fade";

    /// <summary>
    /// Whether the Meitou squad bar draws small floating status icons (injury cross and sleep <c>zZz</c>) on portraits (off by default).
    /// </summary>
    [BenchmarkNeutral]
    public bool HudSquadStatusIcons { get; set; }

    /// <summary>
    /// Whether the Meitou squad bar keeps normal portrait sizes across two rows for larger squads when enough space is available,
    /// instead of shrinking to compact portraits past 9 members.
    /// </summary>
    [BenchmarkNeutral]
    public bool HudSquadTwoRowNormal { get; set; } = true;

    /// <summary>
    /// Whether the directional dark corner vignette draws behind the Meitou HUD docks.
    /// </summary>
    [BenchmarkNeutral]
    public bool HudVignette { get; set; } = true;

    /// <summary>
    /// Whether the katana ornament draws over the Left Inspector parchment header.
    /// </summary>
    [BenchmarkNeutral]
    public bool HudKatanaDecor { get; set; } = true;

    /// <summary>
    /// Whether the 2px XP progress hairline draws beneath character combat stats in the Left Inspector.
    /// </summary>
    [BenchmarkNeutral]
    public bool HudStatHairlines { get; set; } = true;

    /// <summary>
    /// Whether the Meitou HUD Left Inspector shows effective stat totals coloured by modifier (matching original Kenshi) instead of trained base levels.
    /// </summary>
    [BenchmarkNeutral]
    public bool HudEffectiveStats { get; set; } = true;

    /// <summary>
    /// Active Meitou UI theme ID (<c>meitou</c> default, built-in or mod-supplied).
    /// </summary>
    [BenchmarkNeutral]
    public string UiTheme { get; set; } = "meitou";

    /// <summary>
    /// Per-dock layout overrides and active HUD preset for the native Meitou HUD.
    /// </summary>
    [BenchmarkNeutral]
    public Ui.Hud.HudLayoutConfig? HudLayout { get; set; }

    /// <summary>
    /// Whether the one-time Shift+F12 notice explaining where to find the level editor has been shown.
    /// </summary>
    [BenchmarkNeutral]
    public bool LevelEditorShortcutHintSeen { get; set; }
    /// <summary>
    /// The mod the level editor saves into, by name; empty for the one Meitou makes (docs/game/level-editor.md "Save Mod").
    /// </summary>
    [BenchmarkNeutral]
    public string LevelEditorMod { get; set; } = "";
    /// <summary>
    /// The unit of the run speed in the information panel (Interface settings): mph as the game, or km/h; weapon ranges and bolt velocities follow it
    /// (yards and ft/s with mph, metres and m/s with km/h, <see cref="Ui.WeaponUnits"/>) and wind speeds too (<see cref="Ui.WindUnits"/>).
    /// </summary>
    public SpeedUnit SpeedUnit { get; set; } = SpeedUnit.Mph;
    /// <summary>
    /// How the Meitou HUD's run speed control labels its mode (Interface settings, Meitou's own): icon and text, icon only or text only. The classic
    /// bar keeps the game's icon.
    /// </summary>
    [BenchmarkNeutral]
    public RunSpeedLabelMode RunSpeedLabels { get; set; } = RunSpeedLabelMode.IconAndText;
    /// <summary>
    /// The Interface scale (Interface settings, Meitou's own; 1 = 100%): the whole UI, its text, skins and layout-sized windows, is this much
    /// larger than the window height alone makes it.
    /// </summary>
    public float InterfaceScale { get; set; } = 1;
    /// <summary>
    /// The opacity of the in-game settings window (25% … 100%, default 100%; header bar and Interface settings).
    /// </summary>
    [BenchmarkNeutral]
    public float SettingsOpacity { get; set; } = 1;
    /// <summary>
    /// How the Graphics settings page positions the settings window: normal size and position (default), docked left, or docked right.
    /// </summary>
    [BenchmarkNeutral]
    public GraphicsDockMode GraphicsWindowDock { get; set; } = GraphicsDockMode.Normal;
    /// <summary>
    /// The damage floaters (Interface settings): the original's <c>floaters</c> option, Simple by default; Meitou also floats a green "+N" over a
    /// player character that heals.
    /// </summary>
    public FloaterMode Floaters { get; set; } = FloaterMode.Simple;
    /// <summary>
    /// Meitou's greyed context-menu rows (Interface settings, on by default): a row the selection cannot carry out now (First Aid or Repairs with no
    /// kit at hand, Splint Injuries without a splint kit, a mod row marked unavailable) is greyed and takes only a Shift click, which sets up its
    /// job. Off is the original's menu.
    /// </summary>
    public bool GreyUnavailableVerbs { get; set; } = true;
    /// <summary>
    /// The original's <c>censorship</c> option (Interface settings, off by default): five words swapped in the displayed dialogue.
    /// </summary>
    public bool Censorship { get; set; }
    /// <summary>
    /// The original's <c>Show names</c> option (Interface settings, on by default): the name over the player's characters; off, the tag keeps only
    /// its stealth and light icons.
    /// </summary>
    public bool ShowNames { get; set; } = true;
    /// <summary>
    /// The mods line at the bottom of an item tooltip and a building description (Interface settings, on by default).
    /// </summary>
    public bool ShowModInformation { get; set; } = true;

    /// <summary>
    /// Hovering an unequipped item shows the matching worn item; holding Shift also shows it while off
    /// (Interface settings, off by default).
    /// </summary>
    public bool ItemComparison { get; set; }

    /// <summary>
    /// With <see cref="ItemComparison"/>, the hovered tooltip also shows the signed difference on shared number rows (Interface settings, on by
    /// default).
    /// </summary>
    public bool ItemComparisonDeltas { get; set; } = true;

    /// <summary>
    /// Enable pin filters and Shift-click placement on the Faithful singleplayer map.
    /// </summary>
    public bool SingleplayerMapPins { get; set; }
    /// <summary>
    /// How far horizontally from the viewer's living characters another clan's overhead name tags show in multiplayer (Interface settings,
    /// <see cref="MinPlayerTagRange"/> … <see cref="MaxPlayerTagRange"/>; 0 hides them).
    /// </summary>
    [BenchmarkNeutral]
    public float PlayerTagRange { get; set; } = DefaultPlayerTagRange;

    /// <summary>
    /// Hide other clans' name tags behind terrain and buildings in multiplayer (Interface settings, on by default).
    /// </summary>
    [BenchmarkNeutral]
    public bool HideObscuredPlayerTags { get; set; } = true;

    /// <summary>
    /// On-screen player character threshold above which overlapping multiplayer overhead name tags collapse to small faction dots (Interface
    /// settings, <see cref="MinPlayerTagDots"/> = always … <see cref="MaxPlayerTagDots"/> = off; default <see cref="DefaultPlayerTagDots"/>).
    /// </summary>
    [BenchmarkNeutral]
    public int PlayerTagDots { get; set; } = DefaultPlayerTagDots;
    /// <summary>
    /// Highlights a squad member's portrait while the character is idle (Interface settings, off by default).
    /// </summary>
    [BenchmarkNeutral]
    public bool HighlightIdlePortraits { get; set; }

    /// <summary>
    /// Draws the world road network overlay over the terrain in normal view (Interface settings and Meitou UI map filters, off by default).
    /// </summary>
    [BenchmarkNeutral]
    public bool ShowWorldRoads { get; set; }

    /// <summary>
    /// Draws player town limits as a white ground circle with a fading vertical wall in build mode and when hovering the town panel (Interface
    /// settings and Meitou UI build mode, on by default).
    /// </summary>
    [BenchmarkNeutral]
    public bool ShowTownLimits { get; set; } = true;
    /// <summary>
    /// The Meitou UI's windows, HUD and settings window open, close, slide, fade, glow and scroll at once and pulses hold steady (Interface
    /// settings, No animations; off by default; <see cref="Ui.Kit.KitMotion.Instant"/>).
    /// </summary>
    [BenchmarkNeutral]
    public bool NoAnimations { get; set; }
    /// <summary>
    /// The Help &amp; Reports button at the top right during play (Interface settings, default on); off, it shows only on the title and with the game menu
    /// open.
    /// </summary>
    public bool FeedbackButton { get; set; } = true;
    /// <summary>
    /// Legacy config member retained for compatibility. The combined shortcut follows FeedbackButton.
    /// </summary>
    public bool AdminHelpButton { get; set; } = true;
    /// <summary>
    /// Check the player's submitted GitHub feedback issues for new comments or state changes on the main menu (Interface settings, default on;
    /// <see cref="FeedbackActivity"/>).
    /// </summary>
    [BenchmarkNeutral]
    public bool FeedbackCheckActivity { get; set; } = true;

    /// <summary>
    /// Share the current activity with the local Discord desktop client.
    /// </summary>
    public bool DiscordPresence { get; set; } = true;

    /// <summary>
    /// The low video memory warning at the top left during play (Interface settings, default on); off, the memory guard still acts, unannounced.
    /// </summary>
    public bool MemoryWarning { get; set; } = true;
    /// <summary>
    /// The multiplayer chat's pings (Interface settings, default on): a line naming this player with <c>@</c> plays a sound and flashes the chat; off,
    /// only an admin's still does.
    /// </summary>
    public bool ChatPings { get; set; } = true;
    /// <summary>
    /// Whether this player's chat lines may be sent to a server's translation service for players of other languages (Interface settings, default
    /// on; docs/replication.md "Chat translation").
    /// </summary>
    public bool ChatTranslateMine { get; set; } = true;
    /// <summary>
    /// Whether a server that translates chat sends this player translations of others' lines into the game's language (Interface settings,
    /// default on).
    /// </summary>
    public bool ChatShowTranslations { get; set; } = true;
    /// <summary>
    /// Whether the multiplayer chat panel is collapsed to its compact toggle button (both UIs; default expanded).
    /// </summary>
    public bool ChatCollapsed { get; set; }

    /// <summary>
    /// Whether the private-message tab is shown; private delivery and the All view remain available when hidden.
    /// </summary>
    public bool ChatWhisperTab { get; set; } = true;
    /// <summary>
    /// Saved width of the Faithful UI chat panel as a fraction of the screen width (null: default).
    /// </summary>
    public float? FaithfulChatWidth { get; set; }
    /// <summary>
    /// Saved height of the Faithful UI chat panel as a fraction of the screen height (null: default).
    /// </summary>
    public float? FaithfulChatHeight { get; set; }
    /// <summary>
    /// The Meitou load window's Hide Kenshi saves tick: the base game's saves are left out of the list (off by default).
    /// </summary>
    [BenchmarkNeutral]
    public bool HideKenshiSaves { get; set; }
    /// <summary>
    /// The original's splash at startup in the Faithful UI (Advanced settings: the switch's Faithful side), off by default; off, the menu shows as
    /// soon as the game has loaded.
    /// </summary>
    public bool SplashScreens { get; set; }
    /// <summary>
    /// The Meitou loading screen also shows the other <c>loading_screen*.dds</c> pictures of the enabled mods (Interface settings: the switch's Meitou
    /// side), on by default; off, only the game's numbered pictures (<see cref="LoadingPictures"/>).
    /// </summary>
    public bool ModLoadingScreens { get; set; } = true;
    /// <summary>
    /// The mods (by <c>mods.cfg</c> name) whose loading screen pictures the player turned off on the Mods page.
    /// </summary>
    public List<string> HiddenLoadingScreenMods { get; set; } = [];

    /// <summary>
    /// Whether the Meitou loading screen shows <paramref name="picture"/>: with <see cref="ModLoadingScreens"/> on, unless its mod is in
    /// <see cref="HiddenLoadingScreenMods"/>.
    /// </summary>
    public bool ShowsLoadingPicture(LoadingPicture picture) =>
        ModLoadingScreens && (picture.Mod is not { } mod || !LoadingPicturesOff(mod));

    /// <summary>
    /// Whether the player turned mod <paramref name="mod"/>'s loading screen pictures off.
    /// </summary>
    public bool LoadingPicturesOff(string mod) => HiddenLoadingScreenMods.Contains(mod, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Turns mod <paramref name="mod"/>'s loading screen pictures on or off.
    /// </summary>
    public void ShowLoadingPictures(string mod, bool on)
    {
        HiddenLoadingScreenMods.RemoveAll(m => m.Equals(mod, StringComparison.OrdinalIgnoreCase));
        if (!on) HiddenLoadingScreenMods.Add(mod);
    }
    /// <summary>
    /// The sky arrival's flight over a load from the title (Meitou main menu only; <see cref="Title.SkyArrival"/>), on by default.
    /// </summary>
    public bool MainMenuTransitions { get; set; } = true;
    /// <summary>
    /// The game's camera leash (Advanced settings, in neither side of the gameplay switch), on by default: the strategy and free cameras stay
    /// within <see cref="Data.World.KenshiCamera.LeashRadius"/> of the nearest of the player's characters.
    /// </summary>
    public bool CameraLeash { get; set; } = true;
    /// <summary>
    /// The title screen (Interface settings), independent of <see cref="UiMode"/>: on, Meitou's menu over the staged world scene; off, the original's picture.
    /// </summary>
    public bool MeitouMainMenu { get; set; } = true;
    /// <summary>
    /// The Meitou main menu's scene (Interface settings): off, Okran's Pride; on, where the player's squad last played
    /// (<see cref="Title.TitleSpots"/>). Read at boot. On by default.
    /// </summary>
    public bool MainMenuSceneFromSave { get; set; } = true;
    /// <summary>
    /// The sky arrival's flight over a load during play (Meitou UI only), on by default.
    /// </summary>
    public bool InGameTransitions { get; set; } = true;
    /// <summary>
    /// The speed of the sky arrival from the title (1.5 by default; <see cref="Title.SkyArrival"/> clamps it to 0.25 … 4).
    /// </summary>
    public float MainMenuTransitionSpeed { get; set; } = 1.5f;
    /// <summary>
    /// The speed of the sky arrival during play (1.5 by default; clamped as <see cref="MainMenuTransitionSpeed"/>).
    /// </summary>
    public float InGameTransitionSpeed { get; set; } = 1.5f;
    /// <summary>
    /// A double click (or double tap) on a squad member farther than <see cref="FlightDistance"/> from the view flies the camera there in an arc
    /// (Advanced settings; off by default, the game cuts).
    /// </summary>
    public bool CharacterFlights { get; set; } = false;
    /// <summary>
    /// Keeps the object meshes and textures and the terrain textures around every squad bar character loaded, not only around the camera (Advanced
    /// settings; on by default, costs video memory).
    /// </summary>
    public bool KeepTexturesAtCharacters { get; set; } = true;
    /// <summary>
    /// With <see cref="KeepTexturesAtCharacters"/>, the other player squads' members are kept too, not only the squad bar's (more video memory).
    /// </summary>
    public bool KeepTexturesAtAllSquads { get; set; }
    /// <summary>
    /// Seconds a character flight (and each squad tour hop, numpad /) takes.
    /// </summary>
    public float CharacterFlightSeconds { get; set; } = DefaultFlightSeconds;
    /// <summary>
    /// Keeps a rolling instant-replay buffer in RAM during single-player and multiplayer play so Photo Mode can scrub back and clips can be saved
    /// on demand (Advanced settings; on by default).
    /// </summary>
    public bool InstantReplay { get; set; } = true;
    /// <summary>
    /// Length of the rolling instant-replay buffer in game seconds (30 .. 300, default 120).
    /// </summary>
    public float InstantReplaySeconds { get; set; } = 120;
    /// <summary>
    /// Full screen (the Display page's Full screen row, Alt+Enter): borderless, or with <see cref="ExclusiveFullScreen"/> at a video mode of its
    /// own; <c>--windowed</c> starts in a window for one run.
    /// </summary>
    [BenchmarkNeutral]
    public bool FullScreen { get; set; } = true;
    /// <summary>
    /// With <see cref="FullScreen"/>, the Exclusive screen mode (<see cref="Rendering.Display.ScreenMode.Exclusive"/>): the monitor switches to
    /// <see cref="Resolution"/>'s video mode, as the original's Full screen option; off, borderless full screen at the monitor's own mode.
    /// </summary>
    [BenchmarkNeutral]
    public bool ExclusiveFullScreen { get; set; }
    /// <summary>
    /// The Resolution row's size, <c>1920x1080</c>: the Exclusive full screen's video mode (the monitor's own one when it has none of that size) and
    /// the window's size, no larger than the work area (<c>--size</c> wins for its run); null is Automatic: the monitor's own mode, a maximized window.
    /// </summary>
    [BenchmarkNeutral]
    public string? Resolution { get; set; }
    /// <summary>
    /// The monitor full screen goes to, 1-based in GLFW's order (as <c>--monitor</c>, which wins for its run), the window starts on too; 0 (or a
    /// monitor no longer there) is automatic: the one the window is on, else the primary (docs/viewer.md, Alt+Enter).
    /// </summary>
    [BenchmarkNeutral]
    public int Monitor { get; set; }
    /// <summary>
    /// The graphics card the game draws on, by its name (Display settings, read at start-up; <c>--gpu</c> and <c>MEITOU_GPU</c> win); null or one no
    /// longer there is automatic: the best hardware GPU (<see cref="Rendering.Gpu.Core.GpuChoice"/>, docs/renderer-native.md "Which GPU").
    /// </summary>
    [BenchmarkNeutral]
    public string? Gpu { get; set; }
    /// <summary>
    /// World ticks per second, 30 by default (the session's fixed-step clock).
    /// </summary>
    public int TickRate { get; set; } = 30;
    /// <summary>
    /// The next world tick run during the world draw (Display settings, docs/simulation.md "Tick ahead"): Faithful never (the world, then the draw,
    /// as the game), while a tick is expensive, or always (the default). Running ahead adds up to a tick (33 ms) of input delay.
    /// </summary>
    public TickAheadMode TickAhead { get; set; } = TickAheadMode.Always;
    /// <summary>
    /// Drops the local simulation rate to 15 or 10 ticks per game second under sustained load (Display settings, next to <see cref="TickAhead"/>).
    /// On by default on Medium quality and below, off on High and above.
    /// </summary>
    public bool Downshift { get; set; }
    /// <summary>
    /// How many enemies may swing at one target at once (Advanced settings, 1-5; plus the race's extra slots): Faithful
    /// <see cref="FaithfulAttackSlots"/> (the default, whatever the loaded CONSTANTS say), Meitou 3. A number chosen other than the
    /// loaded data's holds over a mod's (<see cref="ChooseAttackSlots"/>).
    /// </summary>
    [WorldSetting]
    public int AttackSlots { get; set; } = FaithfulAttackSlots;

    /// <summary>
    /// The setting for the combat system: null (the loaded CONSTANTS <c>max num attack slots</c>, 1 in the base game) at the Faithful value, else the
    /// chosen 1 to 5.
    /// </summary>
    public int? AttackSlotsOption =>
        AttackSlots == FaithfulAttackSlots ? null : Math.Clamp(AttackSlots, 1, Simulation.Combat.CombatSystem.MaxAttackSlots);

    /// <summary>
    /// The number the slider shows for <see cref="AttackSlots"/>: the chosen one, else <paramref name="loaded"/>, the loaded game data's.
    /// </summary>
    public int ShownAttackSlots(int loaded) => AttackSlotsOption ?? loaded;

    /// <summary>
    /// Chooses <paramref name="slots"/> attackers per target; the loaded game data's own number (<paramref name="loaded"/>) is the Faithful value, so
    /// the setting keeps following the data.
    /// </summary>
    public void ChooseAttackSlots(int slots, int loaded) =>
        AttackSlots = slots == loaded ? FaithfulAttackSlots : Math.Clamp(slots, 1, Simulation.Combat.CombatSystem.MaxAttackSlots);
    /// <summary>
    /// The off-screen switches (Advanced settings; Faithful off, Meitou on; docs/simulation.md "Off-screen tier"): roaming squads keep their
    /// characters off screen, hostile squads that meet off screen fight it out, a squad coming back has healed for the time away.
    /// </summary>
    [WorldSetting]
    public bool KeepRoamers { get; set; } = true;
    /// <summary>
    /// Hostile squads that meet off screen fight it out (see <see cref="KeepRoamers"/>).
    /// </summary>
    [WorldSetting]
    public bool OffscreenFights { get; set; } = true;
    /// <summary>
    /// A squad coming back has healed for the time away (see <see cref="KeepRoamers"/>).
    /// </summary>
    [WorldSetting]
    public bool OffscreenHealing { get; set; } = true;
    /// <summary>
    /// Campaign data counts each <c>inherits from</c> ancestor once (Fixes settings; Faithful off: twice, as the game does, doubling inherited squad
    /// weights and follow-up chances).
    /// </summary>
    [WorldSetting]
    public bool CampaignAncestorsOnce { get; set; } = true;
    /// <summary>
    /// A loaded raid goes on where it was: its phase, fight, arrival, announcement and carry clocks are read from the save (Fixes settings; off: they
    /// start again at load, as the game does; <c>PopulationSystem.KeepCampaignClocks</c>, docs/formats/save.md "WAR_SAVESTATE").
    /// </summary>
    [WorldSetting]
    public bool FixRaidClocks { get; set; } = true;
    /// <summary>
    /// An arrest's guard lifts a downed target only with a cage free for it and never from another carrier of his faction (Fixes settings; off: he
    /// lifts either way, as the game does, and guards at a full station pass the same body round; <c>ArrestSystem.LiftFix</c>).
    /// </summary>
    [WorldSetting]
    public bool FixArrestLifts { get; set; } = true;
    /// <summary>
    /// An arrest's guard who lost his target (his senses hold none of it once his fight stopped) gives the arrest up (Fixes settings; off: he takes
    /// the fight up again however far the target is, as the game does; <c>ArrestSystem.LostFix</c>).
    /// </summary>
    [WorldSetting]
    public bool FixArrestChases { get; set; } = true;
    /// <summary>
    /// A player released from a locked jail steps outside its door (<c>ArrestSystem.ReleaseOutsideFix</c>).
    /// </summary>
    [WorldSetting]
    public bool FixJailExit { get; set; } = true;
    /// <summary>
    /// Wild animals and homeless squads keep their characters while their area is unloaded (Advanced settings; Faithful off: removed and made anew,
    /// as the game does).
    /// </summary>
    [WorldSetting]
    public bool KeepWild { get; set; } = true;
    /// <summary>
    /// Town residents back after an hour or more unloaded are where their daily schedule puts them (Advanced settings; Faithful off: where they
    /// stood, as the game does).
    /// </summary>
    [WorldSetting]
    public bool ResidentSchedule { get; set; } = true;
    /// <summary>
    /// A knocked-out character left lying near the player's squads stays when his squad or town unloads, split off as a carried one is (Advanced
    /// settings; Faithful off: he goes with them once out of view, as the game does; #1085).
    /// </summary>
    [WorldSetting]
    public bool KeepDowned { get; set; } = true;
    /// <summary>
    /// A town away from the player's squads takes its override version (taken over, destroyed) as soon as the story allows (Advanced settings;
    /// Faithful off: only when the player comes near, as the game does).
    /// </summary>
    [WorldSetting]
    public bool OffscreenOverrides { get; set; } = true;
    /// <summary>
    /// Farms, automatic machines and generators work in unloaded zones (Advanced settings; Faithful off: they stop there and farms catch up on load,
    /// as the game does).
    /// </summary>
    [WorldSetting]
    public bool UnloadedProduction { get; set; } = true;
    /// <summary>
    /// A blow that destroys the head cuts it off, under the limbs' rule (Advanced settings; Faithful off: the game never does;
    /// docs/game/character-stats.md "Decapitation").
    /// </summary>
    [WorldSetting]
    public bool Decapitation { get; set; } = true;
    /// <summary>
    /// A new ragdoll keeps the character's motion and the downing blow's push, its joints have soft limits and a relaxed pull, and a cut-off head is
    /// thrown with it (Advanced settings; Faithful off: the game starts a ragdoll at rest; docs/game/ragdolls.md "Initial state").
    /// </summary>
    public bool AdvancedRagdolls { get; set; } = true;
    /// <summary>
    /// A right drag on open ground with two or more characters selected lays them out along it, facing its front, and each squad keeps the drag's
    /// spacing while it follows (Advanced settings, off by default; docs/game/formations.md).
    /// </summary>
    public bool FormationDrag { get; set; }
    /// <summary>
    /// With <see cref="FormationDrag"/>, each squad's shape and leader-ahead choice on the Squads tab (Advanced settings, off by default; off: every
    /// squad is a line).
    /// </summary>
    public bool SquadFormations { get; set; }
    /// <summary>
    /// Caps how far an already-placed building or furniture piece can be moved in build mode to half its size (Advanced settings, on by default).
    /// </summary>
    public bool LimitBuildMoveDistance { get; set; } = true;
    /// <summary>
    /// What the XP gains of the player's characters and faction are multiplied by (Advanced settings "Squad XP"; 1, as in the game;
    /// docs/game/character-stats.md "Levelling (XP)").
    /// </summary>
    [WorldSetting]
    public float SquadXp { get; set; } = 1;
    /// <summary>
    /// A skill's own multiplier in place of <see cref="SquadXp"/> (Advanced settings, under "Squad XP"), by its STATS field name
    /// (<c>strength</c>, <c>attack</c>...; <see cref="SkillXp"/>); a skill not listed follows Squad XP.
    /// </summary>
    [WorldSetting]
    public Dictionary<string, float> SquadSkillXp { get; set; } = [];
    /// <summary>
    /// What every other character's XP gains are multiplied by (Advanced settings "Others' XP"; 1, as in the game).
    /// </summary>
    [WorldSetting]
    public float OthersXp { get; set; } = 1;
    /// <summary>
    /// The XP sliders' range (<see cref="SquadXp"/>, <see cref="OthersXp"/>): none to a thousand times the game's, as the XP mods allow.
    /// </summary>
    public const float MinXpRate = 0, MaxXpRate = 1000;
    /// <summary>
    /// What every character's healing, stun recovery and blood recovery is multiplied by (Advanced settings "Healing rate"; 1, as in the game;
    /// docs/game/character-stats.md "Part tick").
    /// </summary>
    [WorldSetting]
    public float HealingRate { get; set; } = 1;
    /// <summary>
    /// The Healing rate slider's range (<see cref="HealingRate"/>): a quarter to ten times the game's.
    /// </summary>
    public const float MinHealingRate = 0.25f, MaxHealingRate = 10;
    /// <summary>
    /// What a raised bed's (BF_BED, <c>sleepinbed</c>) healing bonus is multiplied by (Advanced settings "Bed healing"; 1, as in the game;
    /// docs/game/character-stats.md "Beds").
    /// </summary>
    [WorldSetting]
    public float BedHealRate { get; set; } = 1;
    /// <summary>
    /// What a bedroll's (BF_BED, <c>sleeponfloor</c>) healing bonus is multiplied by (Advanced settings "Bedroll healing"; 1, as in the game;
    /// docs/game/character-stats.md "Beds").
    /// </summary>
    [WorldSetting]
    public float BedrollHealRate { get; set; } = 1;
    /// <summary>
    /// How many characters and animals the player faction may recruit (Advanced settings "Max faction size", <see cref="MinSquadLimit"/> …
    /// <see cref="MaxSquadLimit"/>; null: the loaded CONSTANTS <c>max faction size</c>, 30 in the base game).
    /// </summary>
    public int? MaxFactionSize { get; set; }
    /// <summary>
    /// How many members one of the player's squads may hold (Advanced settings "Max squad size", <see cref="MinSquadLimit"/> …
    /// <see cref="MaxSquadLimit"/>; null: the loaded CONSTANTS <c>max squad size</c>, 20 in the base game).
    /// </summary>
    public int? MaxSquadSize { get; set; }
    /// <summary>
    /// How many squads the player faction may create (Advanced settings "Max squads", <see cref="MinSquadLimit"/> … <see cref="MaxSquadLimit"/>;
    /// null: the loaded CONSTANTS <c>max squads</c>, 10 in the base game).
    /// </summary>
    public int? MaxSquads { get; set; }
    /// <summary>
    /// The mods (by <c>mods.cfg</c> name) whose settings Meitou has taken into its own built-in feature, once each (<c>BuiltInMods</c>); a name
    /// followed by " (again)" marks a second takeover, of settings a later Meitou added to the feature.
    /// </summary>
    [BenchmarkNeutral]
    public List<string> AdoptedMods { get; set; } = [];
    /// <summary>
    /// A loaded or imported save starts paused (Advanced settings; on by default; in the game it runs at once).
    /// <c>--load</c> is not paused.
    /// </summary>
    public bool PauseOnLoad { get; set; } = true;
    /// <summary>
    /// The game pauses while the zones round the camera load, as the original does (Advanced settings "Pause while loading", a Faithful / Meitou
    /// switch whose Faithful side is on; off by default, Meitou; <c>WorldSession.LoadingPause</c>, docs/game/game-loop.md "Loading pause").
    /// </summary>
    public bool LoadingPause { get; set; }
    /// <summary>
    /// A character's bag window opens with their inventory until OPEN BAG closes it (Advanced settings, a Faithful / Meitou switch; on by default,
    /// Meitou: in the game each bag stays shut until OPEN BAG is pressed once per session).
    /// </summary>
    public bool AutoOpenBags { get; set; } = true;
    /// <summary>
    /// Meitou's stack splitting (Advanced settings, a Faithful / Meitou switch; on by default, Meitou): a left press lifts the whole stack, Shift
    /// half, Alt one unit, Shift + Alt asks how many. Off, as in the game: one unit, the whole stack with Shift or Ctrl.
    /// </summary>
    public bool SplitStacks { get; set; } = true;
    /// <summary>
    /// The player's animals pick up loose items into their bags (Advanced settings, a Faithful / Meitou switch whose
    /// Faithful side is on, as the game lets animals pick up; off by default, Meitou;
    /// <c>PlayerSystem.AnimalsPickUp</c>).
    /// </summary>
    [WorldSetting]
    public bool AnimalsPickUp { get; set; }
    /// <summary>
    /// Cage guards do not turn a caged member of their own faction into a slave (Advanced settings, a Meitou option; off by default, as the game
    /// enslaves them; <c>CaptiveSettings.SpareOwnFaction</c>).
    /// </summary>
    [WorldSetting]
    public bool CagesSpareOwn { get; set; }
    /// <summary>
    /// Fixes of the game's own bugs (Fixes settings; on: fixed, off: as the game does; docs/audio.md): doors and gates sound when they break, a biome
    /// entered before its bank loads gets the right day or night ambience, and the wind bed stops when the wind does.
    /// </summary>
    public bool FixDoorBreak { get; set; } = true;
    /// <summary>
    /// A biome entered before its bank loads gets the right day or night ambience (see <see cref="FixDoorBreak"/>).
    /// </summary>
    public bool FixAmbienceSuffix { get; set; } = true;
    /// <summary>
    /// The wind bed stops when the wind does (see <see cref="FixDoorBreak"/>).
    /// </summary>
    public bool FixWindStop { get; set; } = true;
    /// <summary>
    /// The Faithful load window's Load button waits for a readable save (Fixes settings; off: always live, as in the game).
    /// </summary>
    public bool FixLoadButton { get; set; } = true;
    /// <summary>
    /// A turret's gunner faces along the barrel as the gun turns (Fixes settings; off: toward the turret, as the game does).
    /// </summary>
    [WorldSetting]
    public bool FixGunnerFacing { get; set; } = true;
    /// <summary>
    /// "ma badpunch"'s attack distance -4 reads as 4 (Fixes settings; off: as written, as the game does).
    /// </summary>
    [WorldSetting]
    public bool FixPunchReach { get; set; } = true;
    /// <summary>
    /// Turrets and crossbowmen do not shoot a target inside another building they cannot see (Fixes settings; off: the line of fire alone decides,
    /// as the game does, and walls without collision above the knee let shots through).
    /// </summary>
    [WorldSetting]
    public bool FixIndoorShots { get; set; } = true;
    /// <summary>
    /// A closed gate stops the lines of fire and bolts (Fixes settings; off by default: shots pass it, as the game's do; docs/game/combat.md "Line
    /// of fire and the hit shape").
    /// </summary>
    [WorldSetting]
    public bool FixGateShots { get; set; }
    /// <summary>
    /// An animal fighting with a weapon drawn from its manufacturer (the Swamp Turtle) attacks with the elephant creature moves (Fixes settings;
    /// off: its weapon's moves, which its body cannot play, as the game does).
    /// </summary>
    [WorldSetting]
    public bool FixAnimalMoves { get; set; } = true;
    /// <summary>
    /// An unarmed fighter whose only attacks need an arm that is out kicks instead (Fixes settings; off: it never strikes, as in the game).
    /// </summary>
    [WorldSetting]
    public bool FixArmOutKick { get; set; } = true;
    /// <summary>
    /// A player gunner's turret harpoon that hits its target is an Assault, as an unprovoked attack is (Fixes settings; off: no crime, as the game
    /// does; docs/game/economy.md "Turret fire").
    /// </summary>
    [WorldSetting]
    public bool FixTurretAssault { get; set; } = true;
    /// <summary>
    /// A bench with its table behind is sat facing away from it (Fixes settings; off: towards the world origin, as the game does;
    /// docs/game/ai-tasks.md "Town goals").
    /// </summary>
    [WorldSetting]
    public bool FixBenchFacing { get; set; } = true;
    /// <summary>
    /// A seat playing a bed's clip is lain on at its nearest use node (Fixes settings; off: on its origin, across the bed, as the game does;
    /// docs/game/ai-tasks.md "Town goals").
    /// </summary>
    [WorldSetting]
    public bool FixSeatBeds { get; set; } = true;
    /// <summary>
    /// A bed with no use nodes that shares its mattress part and clip with one that has some (a mod's copy of the base Bed) lies its sleeper at that
    /// bed's nodes (Fixes settings; off: on the bed's position marker, across the foot of the bed, as the game does; <c>World.BedNodeFix</c>).
    /// </summary>
    [WorldSetting]
    public bool FixBedNodes { get; set; } = true;
    /// <summary>
    /// An NPC puts down a member of its own squad that came round on its shoulder and can walk, whatever its AI package (Fixes settings; off:
    /// only where the package lists the put-down goal, as the game does; docs/game/carry-loot.md "Goal 169").
    /// </summary>
    [WorldSetting]
    public bool FixWokenCarry { get; set; } = true;
    /// <summary>
    /// The player's awake characters fight a kidnapper carrying one of them off (Fixes settings; off: nobody reacts, as in the game;
    /// docs/game/carry-loot.md "The kidnap victim flag").
    /// </summary>
    [WorldSetting]
    public bool FixKidnapRescue { get; set; } = true;
    /// <summary>
    /// A follower under attack ends its follow order and fights back (Fixes settings; off: it keeps following until the followed character is
    /// attacked, as in the game; docs/game/ai-tasks.md "Precedence").
    /// </summary>
    [WorldSetting]
    public bool FixFollowerDefence { get; set; } = true;
    /// <summary>
    /// A prisoner in a cage or on a pole plays only the fixture's pose (Fixes settings; off: it holds its wounds there, as the game does;
    /// docs/animation.md "Injury holds").
    /// </summary>
    [WorldSetting]
    public bool FixPrisonPose { get; set; } = true;
    /// <summary>
    /// An animal in a cage or on a pole plays its idles (Fixes settings; off: a still frame, as the game does; docs/game/locks.md "Cages and beds").
    /// </summary>
    [WorldSetting]
    public bool FixCagedAnimals { get; set; } = true;
    /// <summary>
    /// Guards' smuggling search and starving looters' food take reach into bags carried in the inventory grid (Fixes settings; off: only the grid
    /// and the worn backpack, as the game does; docs/game/dialogue.md "Conditions").
    /// </summary>
    [WorldSetting]
    public bool FixBagSearch { get; set; } = true;
    /// <summary>
    /// A stolen ground pick-up is a Theft from the item's owner (Fixes settings; off: from the building the thief stands in, as the game does;
    /// docs/game/economy.md "Fencing, stealing and smuggling").
    /// </summary>
    [WorldSetting]
    public bool FixPickUpTheft { get; set; } = true;
    /// <summary>
    /// A builder told to build a site it has no material for names the materials the site still owes (Fixes settings; off: "I don't have any
    /// building materials." whatever the site lacks, as the game says; docs/game/buildings-production.md "Missing-material speech").
    /// </summary>
    [WorldSetting]
    public bool FixMissingMaterials { get; set; } = true;
    /// <summary>
    /// A builder fetching a material from a storage or a machine takes all the site still owes of it that fits and delivers it in one go (Fixes
    /// settings; off: 2 units a trip and one unit per delivery, as the game does; docs/game/buildings-production.md "Material delivery").
    /// </summary>
    [WorldSetting]
    public bool FixFetchAll { get; set; } = true;
    /// <summary>
    /// A builder keeps what it fetched while its site needs work, and one with no room for a material ditches resources first (Fixes settings,
    /// <see cref="Simulation.World.KeepMaterialsFix"/>; off: the haul takes it back, and a full builder skips its builder job until it has room;
    /// docs/game/buildings-production.md "Hauling").
    /// </summary>
    [WorldSetting]
    public bool FixKeepMaterials { get; set; } = true;
    /// <summary>
    /// Builders finish an upgrade whose materials are all delivered already (Fixes settings, <see cref="Simulation.World.CoveredUpgradeFix"/>; off:
    /// it stays unfinished, as in the game; docs/optional-fixes.md "Upgrades that owe nothing").
    /// </summary>
    [WorldSetting]
    public bool FixCoveredUpgrade { get; set; } = true;
    /// <summary>
    /// A slave the player sets free stops obeying its owner, so it stays out of its cage (Fixes settings; off: it walks back in, as the game does;
    /// docs/optional-fixes.md "Freed slaves walk back into a cage").
    /// </summary>
    [WorldSetting]
    public bool FixFreedSlaves { get; set; } = true;
    /// <summary>
    /// At most two NPC medics treat one patient at a time (Fixes settings, <see cref="Simulation.World.MedicsPerPatientFix"/>; off: a whole squad
    /// may treat one prisoner, as the game does; docs/optional-fixes.md "A whole squad treats one prisoner").
    /// </summary>
    [WorldSetting]
    public bool FixMedicsPerPatient { get; set; } = true;
    /// <summary>
    /// An NPC lying in its bed stays there for its bed hours, also after a load (Fixes settings, <see cref="Simulation.World.SleepersStayFix"/>;
    /// off: a goal that outscores the bed, as a leader's throne, gets it up, as the game does; docs/optional-fixes.md "Leaders get up from bed to
    /// reign").
    /// </summary>
    [WorldSetting]
    public bool FixSleepersStay { get; set; } = true;

    /// <summary>
    /// Prefer free repair beds for rescued robots on the Fixes page.
    /// </summary>
    [WorldSetting]
    public bool FixRepairBeds { get; set; } = true;
    /// <summary>
    /// A research queue entry can be dragged while a queued research waits on one that is neither finished nor queued, or stands ahead of the one it
    /// needs (Fixes settings, <see cref="Simulation.World.ResearchOrderFix"/>; off: such a queue refuses every drop, as the game does;
    /// docs/optional-fixes.md "Research queue stuck by a missing prerequisite").
    /// </summary>
    [WorldSetting]
    public bool FixResearchOrder { get; set; } = true;
    /// <summary>
    /// An animal bodyguard keeps following its charge with its jobs switch off, as a person does (Fixes settings,
    /// <see cref="Simulation.World.AnimalStayCloseFix"/>; off: its Staying close stops with the switch, as the game does; docs/optional-fixes.md
    /// "Animal bodyguards stop with jobs off").
    /// </summary>
    [WorldSetting]
    public bool FixAnimalStayClose { get; set; } = true;
    /// <summary>
    /// An animal lying in a bed gets out to fight when it is attacked or an enemy is near, as a person does (Fixes settings,
    /// <see cref="Simulation.World.AnimalBedFix"/>; off: it never gets out on its own and is hit freely, as in the game; docs/optional-fixes.md
    /// "Animals never leave a bed").
    /// </summary>
    [WorldSetting]
    public bool FixAnimalBed { get; set; } = true;
    /// <summary>
    /// The members of a squad whose leader alone relaxes in a bar sit down in the bar with it (Fixes settings,
    /// <see cref="Simulation.World.RelaxWithLeaderFix"/>; off: they stand round the seated leader, as in the game; docs/optional-fixes.md
    /// "Squads stand by their relaxing leader").
    /// </summary>
    [WorldSetting]
    public bool FixRelaxWithLeader { get; set; } = true;
    /// <summary>
    /// You can talk to someone even while a bystander is speaking a line at them (Fixes settings,
    /// <see cref="Simulation.World.TalkOverStarterFix"/>; off: clicking Talk does nothing until the bystander finishes talking, as the game does;
    /// docs/optional-fixes.md "Ambient lines block talking to their target").
    /// </summary>
    [WorldSetting]
    public bool FixTalkOverStarter { get; set; } = true;
    /// <summary>
    /// Player replies to robot-only lines are hidden when the talker is neither a robot nor fitted with a robot limb (Fixes settings,
    /// <see cref="Simulation.World.RobotReplyFix"/>; off: an organic talker whose squad includes a skeleton is offered those replies, as the game
    /// does; docs/optional-fixes.md "Robot replies for organic talkers").
    /// </summary>
    [WorldSetting]
    public bool FixRobotReply { get; set; } = true;
    /// <summary>
    /// Let Fogmen use prisoner poles in other nests of their faction (Fixes settings, <see cref="Simulation.World.FogmenPolesFix"/>).
    /// </summary>
    [WorldSetting]
    public bool FixFogmenPoles { get; set; } = true;
    /// <summary>
    /// A prisoner you free thanks you even while its last line to you is still showing (Fixes settings, <see cref="Simulation.World.FreedThanksFix"/>;
    /// off: it says nothing and stays put, as the game does; docs/optional-fixes.md "Freed prisoners talked to just before stay silent").
    /// </summary>
    [WorldSetting]
    public bool FixFreedThanks { get; set; } = true;
    /// <summary>
    /// A leader who is held prisoner is passed over when his faction gathers a raid (Fixes settings,
    /// <see cref="Simulation.World.CaptiveLeaderFix"/>; off: he leads it from his cage and it appears round him, as in the game;
    /// docs/optional-fixes.md "A raid led by a prisoner").
    /// </summary>
    [WorldSetting]
    public bool FixCaptiveLeader { get; set; } = true;
    /// <summary>
    /// Raids and visits stop outside a player outpost's nearest outer gate instead of picking inner partition gates, announcing from inside walls,
    /// or activating inside sealed player bases (Fixes settings, <see cref="Simulation.World.RaidGateFix"/>; off: the original's last-built gate
    /// lookup, inside-gate announcement reach, and anchor-only spawn repair; docs/optional-fixes.md "Raids activate and announce inside bases").
    /// </summary>
    [WorldSetting]
    public bool FixRaidGate { get; set; } = true;
    /// <summary>
    /// A regenerating town or nest squad that still has someone alive keeps its survivors and spawns only its missing members (Fixes settings,
    /// <see cref="Simulation.World.RegenerateMembersOnlyFix"/>; off: it drops its old characters and builds the squad afresh, as the game does;
    /// docs/optional-fixes.md "Regenerating squads replace survivors").
    /// </summary>
    [WorldSetting]
    public bool FixRegenerateMembersOnly { get; set; } = true;
    /// <summary>
    /// Characters kept fed by the game stop draining at their hunger floor instead of dipping below it and bouncing back every tick (Fixes settings,
    /// <see cref="Simulation.World.HungerFloorFix"/>; off: a slave at 100 hunger flickers between Starving and Hungry or Wounded, as in the game;
    /// docs/optional-fixes.md "Slave hunger flickers at the floor").
    /// </summary>
    [WorldSetting]
    public bool FixHungerFloor { get; set; } = true;
    /// <summary>
    /// A building shop's restock clears non-unique items from every stock container in the shop, not only the ones that can hold its vendor lists
    /// (Fixes settings, <see cref="Simulation.World.ShopRestockClearFix"/>; off: containers the lists never fill keep items sold into them, as in
    /// the game; docs/optional-fixes.md "Sold items survive a shop restock").
    /// </summary>
    [WorldSetting]
    public bool FixShopRestockClear { get; set; } = true;
    /// <summary>
    /// A slaver can pay for every character offered in the Selling Slaves window (Fixes settings, <see cref="Simulation.World.SlaveSaleFix"/>; off:
    /// its squad purse gates the sale, and base slavers carry none, as in the game; docs/optional-fixes.md "Slavers cannot pay for slaves").
    /// </summary>
    [WorldSetting]
    public bool FixSlaveSale { get; set; } = true;
    /// <summary>
    /// An awake, non-friendly NPC victim of a failed stealth knock-out treats the attacker as an active threat (Fixes settings,
    /// <see cref="Simulation.World.StealthKoRetaliationFix"/>; off: neutral NPCs that book no crimes ignore missed attempts unless their speech
    /// triggers hostility, as in the game; docs/optional-fixes.md "Failed stealth KO ignored by neutral NPCs").
    /// </summary>
    [WorldSetting]
    public bool FixStealthKoRetaliation { get; set; } = true;
    /// <summary>
    /// Robot races with a hunger rate, such as the Hive Queen, eat food and fetch it from storage (Fixes settings,
    /// <see cref="Simulation.World.HungryRobotsEatFix"/>; off: robot races never eat, so a captured or recruited Hive Queen starves;
    /// docs/optional-fixes.md "Hungry robots never eat").
    /// </summary>
    [WorldSetting]
    public bool FixHungryRobotsEat { get; set; } = true;
    /// <summary>
    /// A hungry character whose bag has no room for the food a store would hand over eats a bite from the store (Fixes settings,
    /// <see cref="Simulation.World.FullBagStoreEatFix"/>; off: the take needs room, as in the game, so a bag filled with anything leaves the
    /// character idle and hungry; docs/optional-fixes.md "Full bags cannot eat from a food store").
    /// </summary>
    [WorldSetting]
    public bool FixFullBagStoreEat { get; set; } = true;
    /// <summary>
    /// Fitted prosthetics add their <c>unarmed damage bonus</c> to martial arts attacks (Fixes settings,
    /// <see cref="Simulation.World.LimbUnarmedDamageFix"/>; off: shown on the item tooltip but never applied, as in the game;
    /// docs/optional-fixes.md "Prosthetic unarmed damage bonus does nothing").
    /// </summary>
    [WorldSetting]
    public bool FixLimbUnarmedDamage { get; set; } = true;
    /// <summary>
    /// Taking off or swapping a prosthetic leg while standing drops the character straight into crawling without the 3 s knock-out timer (Fixes
    /// settings, <see cref="Simulation.World.ProstheticLegKoFix"/>; off: posture 0 to 2 writes the 3 s knock-out, as in the game;
    /// docs/optional-fixes.md "Removing a prosthetic leg knocks the character out").
    /// </summary>
    [WorldSetting]
    public bool FixProstheticLegKo { get; set; } = true;
    /// <summary>
    /// The player's dogs play with severed limbs near their squad and leave them alone on Hold (Fixes settings,
    /// <see cref="Simulation.World.DogPlayLeashFix"/>; off: they run off far with a limb whatever their orders, as in the game;
    /// docs/optional-fixes.md "Dogs run off with limbs").
    /// </summary>
    [WorldSetting]
    public bool FixDogPlayLeash { get; set; } = true;
    /// <summary>
    /// A worker emptying a full bench passes over a leftover ingredient its pack has no room for (Fixes settings,
    /// <see cref="Simulation.World.LeftoverSkipFix"/>; off: it keeps going for the leftover and the bench stands still, as in the game;
    /// docs/optional-fixes.md "A leftover that does not fit stops a bench").
    /// </summary>
    [WorldSetting]
    public bool FixLeftoverSkip { get; set; } = true;
    /// <summary>
    /// Town guards defend non-hostile resident shops of another faction in their own town, witness crimes against them, answer their alarms, and
    /// neighbouring shops treat goods stolen from them as local (Fixes settings, <see cref="Simulation.World.TownProtectsShopsFix"/>; off: guards
    /// ignore them and neighbouring shops fence their goods at 100% chance when the shop's faction is <c>Adventurer</c>, as in the game;
    /// docs/optional-fixes.md "Town guards ignore resident shops of another faction").
    /// </summary>
    [WorldSetting]
    public bool FixTownProtectsShops { get; set; } = true;
    /// <summary>
    /// A shopkeeper at its counter is talked to from the counter's front (Gameplay settings, Meitou; off: the game's talk reach, so the customer
    /// walks round behind the counter; <c>World.CounterTalk</c>).
    /// </summary>
    [WorldSetting]
    public bool CounterTalk { get; set; } = true;
    /// <summary>
    /// The player's hungry animals eat severed limbs lying near them (Gameplay settings, Meitou; off: only bonedogs and boneyard wolves take limbs, as
    /// the game does; <c>World.AnimalsEatLimbs</c>).
    /// </summary>
    [WorldSetting]
    public bool AnimalsEatLimbs { get; set; } = true;
    /// <summary>
    /// Workers carry a full load of output to a storage (Advanced settings, a Faithful / Meitou switch; Faithful: 5 per trip, as the game does;
    /// <c>World.FullHaulLoads</c>).
    /// </summary>
    [WorldSetting]
    public bool FullHaulLoads { get; set; } = true;
    /// <summary>
    /// An operator at a full machine whose output no storage takes carries it and works on (Advanced settings, a Faithful / Meitou switch;
    /// Faithful: it stands idle, as the game does; <c>World.CarryUnstoredOutput</c>), unless it has a hauling job for a full storage that takes it.
    /// </summary>
    [WorldSetting]
    public bool CarryUnstoredOutput { get; set; } = true;
    /// <summary>
    /// The copper drills Meitou adds are offered once the Ore Drill research is done (Advanced settings, a Faithful / Meitou switch; Faithful: not
    /// offered, as in the game; <c>World.CopperDrills</c>).
    /// </summary>
    [WorldSetting]
    public bool CopperDrills { get; set; } = true;
    /// <summary>
    /// The stock town buildings Meitou adds (the swamp towns' buildings, the Lagoon houses, the Metal Wallhouse and Warehouse, storage, lights, cages
    /// and tier V walls) are offered once their research is done (Advanced settings, off by default and left alone by the Faithful and Meitou looks:
    /// not offered, as in the game; <c>World.StockBuildings</c>).
    /// </summary>
    [WorldSetting]
    public bool StockBuildings { get; set; }
    /// <summary>
    /// Adds the Traders Backpack Large to backpack vendors' stock (Advanced settings, off by default and left alone by the Faithful and Meitou
    /// looks; <c>World.TraderBackpacksInShops</c>).
    /// </summary>
    [WorldSetting]
    public bool TraderBackpacksInShops { get; set; }
    /// <summary>
    /// Other buildings' parts (the Hub's wall in the Shinobi Thieves tower) are cut inside a building in the interior view (Fixes settings; off:
    /// drawn, as the game does; docs/render-interior-cut.md).
    /// </summary>
    public bool FixPartsInBuildings { get; set; } = true;
    /// <summary>
    /// The rain (and the dust and ash the game cuts inside buildings) is also left out in front of a building in the interior view, over the open
    /// room (Fixes settings; off: only inside it, as the game does; docs/render-interior-cut.md).
    /// </summary>
    public bool FixRainInBuildings { get; set; } = true;
    /// <summary>
    /// The terrain inside an Ash Dome Ruin stays drawn and orders land on it (Fixes settings; off: the ruin's interior mask cuts it, as the game
    /// does; docs/render-interior-cut.md "Interior terrain").
    /// </summary>
    public bool FixRuinGround { get; set; } = true;
    /// <summary>
    /// A head a task turned toward something turns back to the front once nothing is looked at (Fixes settings; on by default; off: it stays turned
    /// until the next look, as the game does; docs/animation.md "Head turning").
    /// </summary>
    public bool FixHeadTurnBack { get; set; } = true;
    /// <summary>
    /// Fits male-only armour meshes worn by female characters clear of the body and tucks bulky leg armour under long coats when no overlap mesh is
    /// supplied (Fixes settings; on by default; <see cref="Rendering.Characters.ArmourClipFix"/>).
    /// </summary>
    public bool FixArmourClipping { get; set; } = true;
    /// <summary>
    /// The game's own heightmap has its holes filled and its needles lowered (Fixes settings; off: read as the file holds it, as the game does;
    /// read at start; <c>HeightmapRepair</c>, docs/formats/terrain.md "Holes and needles").
    /// </summary>
    public bool FixGround { get; set; } = true;
    /// <summary>
    /// The information panel opens extended or collapsed as it was last left (<see cref="InfoPanelExtended"/>), also after a restart (Fixes
    /// settings; off: collapsed at every start, as the game does; docs/game/ui-screens.md "Information panel").
    /// </summary>
    public bool KeepInfoPanel { get; set; } = true;
    /// <summary>
    /// The lockpick pointer's chance label shows 0 for a building's lock below the minimum pick chance, as the Pick Lock row does (Fixes settings;
    /// off: the bare chance, as the game does; docs/game/ui-input.md "Pointer chance label").
    /// </summary>
    public bool FixLockpickLabel { get; set; } = true;
    /// <summary>
    /// The health word shows "Dying" for blood loss with a lost limb only while the character still bleeds (Fixes settings; off: also once the blood
    /// recovers on its own, as the game does; docs/game/ui-screens.md "Health word choice").
    /// </summary>
    public bool FixDyingLabel { get; set; } = true;
    /// <summary>
    /// A selected building's own window sits above the information panel while it is extended and follows its ^ button (Fixes settings; off: above
    /// the collapsed panel, over the extended panel's state lines, as the game does; docs/optional-fixes.md).
    /// </summary>
    public bool FixBuildingWindowClear { get; set; } = true;
    /// <summary>
    /// Every floater shows only within 4000 units of the camera, as a hit's does (Fixes settings; off: the other floaters at any distance, a harvest's
    /// "Failed" over a base across the map, as the game does; docs/optional-fixes.md).
    /// </summary>
    public bool FixFloaterRange { get; set; } = true;
    /// <summary>
    /// Selecting another building while an order's storage or container is open beside the inventory closes them and shows the selected building's
    /// window alone (Fixes settings; off: its window opens beside them, two storage windows at once, as the game does; docs/optional-fixes.md).
    /// </summary>
    public bool FixReplaceTargetWindow { get; set; } = true;
    /// <summary>
    /// The information panel was last left extended (its ^ button), written at every press; read at start while <see cref="KeepInfoPanel"/> is on.
    /// </summary>
    public bool InfoPanelExtended { get; set; }
    /// <summary>
    /// The strategy camera's turn and tilt rate in degrees per second per unit of input (Controls settings): the original's <c>mouse speed pan</c> /
    /// <c>mouse speed tilt</c> (slider 2 … 50, default 6), one value for both here.
    /// </summary>
    public float CameraRotateSpeed { get; set; } = Data.World.KenshiCamera.DefaultRotateSpeed;
    /// <summary>
    /// The pointer at the screen's edge pans the strategy camera (the original's <c>Edge scrolling</c>, default on; Controls settings); null until
    /// first used, then taken from the install's settings.cfg.
    /// </summary>
    public bool? EdgeScroll { get; set; }
    /// <summary>
    /// The strategy camera's turn and tilt ease in and out as the original's always do (Controls settings; the original has no such option).
    /// </summary>
    public bool CameraSmoothing { get; set; } = true;
    /// <summary>
    /// Shift held with the pan keys multiplies the strategy camera's pan speed by <see cref="ShiftPanMultiplier"/> (Controls settings, a Faithful /
    /// Meitou switch; Faithful off: the game has no such boost).
    /// </summary>
    public bool ShiftPanBoost { get; set; } = true;
    /// <summary>
    /// Keep player characters at their group's pace during combat, including retaliation and Attack Move (Advanced settings).
    /// </summary>
    [WorldSetting]
    public bool KeepGroupSpeedInCombat { get; set; } = true;

    /// <summary>
    /// Picked-up and looted items go into the backpack first (Advanced settings, an on / off switch; off by default, as in the game;
    /// <c>World.TakeIntoBackpack</c>).
    /// </summary>
    [WorldSetting]
    public bool TakeIntoBackpack { get; set; }
    /// <summary>
    /// Items dragged out of a non-player character's loot window onto the ground drop there (Advanced settings, Meitou, on by default; off: they go
    /// back, as in the game; <c>World.DropFromLoot</c>).
    /// </summary>
    [WorldSetting]
    public bool DropFromLoot { get; set; } = true;
    /// <summary>
    /// The pan speed factor while Shift is held (Controls settings, <see cref="MinShiftPanMultiplier"/> … <see cref="MaxShiftPanMultiplier"/>,
    /// default 2).
    /// </summary>
    public float ShiftPanMultiplier { get; set; } = DefaultShiftPanMultiplier;
    /// <summary>
    /// The in-game tutorials (the original's <c>tutorials</c>, default on; Gameplay settings); null until first used, then taken from the install's
    /// settings.cfg.
    /// </summary>
    public bool? Tutorials { get; set; }
    /// <summary>
    /// Blood decals and blood on weapons/gear (the original's <c>Blood</c>, default on; Gameplay settings); null until first used, then taken from
    /// the install's settings.cfg.
    /// </summary>
    [BenchmarkNeutral]
    public bool? Blood { get; set; }
    /// <summary>
    /// Whether the F10 (Ctrl+F10 on Metal) debug menu shortcut is enabled (Advanced settings, on by default).
    /// </summary>
    [BenchmarkNeutral]
    public bool DebugMenuEnabled { get; set; } = true;
    /// <summary>
    /// The player's own translation service (Interface settings): for the chat they read, replacing the server's, and with
    /// <see cref="MachineTranslationGameText"/> the game's text (docs/formats/localisation.md "Machine translation"): <c>off</c>,
    /// <c>libretranslate</c>, <c>google</c> or <c>azure</c>.
    /// </summary>
    [BenchmarkNeutral]
    public string MachineTranslation { get; set; } = "off";
    /// <summary>
    /// The language machine translation translates into (a locale code such as <c>de_DE</c>); "" the game's language.
    /// </summary>
    [BenchmarkNeutral]
    public string MachineTranslationLanguage { get; set; } = "";
    /// <summary>
    /// The machine translation service's address ("" its own: LibreTranslate's on this computer, Google's, Azure's global one).
    /// </summary>
    [BenchmarkNeutral]
    public string MachineTranslationUrl { get; set; } = "";
    /// <summary>
    /// The machine translation service's key ("" none; Google and Azure need one). Kept only in this file.
    /// </summary>
    [BenchmarkNeutral]
    public string MachineTranslationKey { get; set; } = "";
    /// <summary>
    /// The Azure resource's region ("" global).
    /// </summary>
    [BenchmarkNeutral]
    public string MachineTranslationRegion { get; set; } = "";
    /// <summary>
    /// The most characters machine translation sends to Google or Azure in a day (UTC); 0 for no limit. Those services bill by the character.
    /// </summary>
    [BenchmarkNeutral]
    public int MachineTranslationDailyChars { get; set; } = MachineTranslationSetup.DefaultDailyChars;
    /// <summary>
    /// Whether the player's translation service also translates the game's own text (interface, items, dialogue), not only the chat.
    /// </summary>
    [BenchmarkNeutral]
    public bool MachineTranslationGameText { get; set; }
    /// <summary>
    /// The original's `invert X` (default off) and `invert Y` (default on); Controls settings. Null until first used, then taken from the install's
    /// settings.cfg.
    /// </summary>
    public bool? InvertX { get; set; }
    /// <summary>
    /// The original's <c>invert Y</c> (default on); see <see cref="InvertX"/>.
    /// </summary>
    public bool? InvertY { get; set; }
    /// <summary>
    /// The original's `swap mouse buttons` (default off; Controls settings): the left and right buttons trade places in the GUI and the game view.
    /// Null until first used, then taken from the install's settings.cfg.
    /// </summary>
    public bool? SwapMouseButtons { get; set; }
    /// <summary>
    /// The original's `font size2` (slider -10 … 32, default 3; Interface settings): points added to every GUI font's default height (<see
    /// cref="Meitou.Data.Ui.KenshiFontSize"/>). Null until first used, then taken from the install's settings.cfg.
    /// </summary>
    public float? FontSize { get; set; }
    /// <summary>
    /// The original's `camera speed` (150 … 1000, default 500) and `camera zoom` (10 … 200, default 125); Controls settings. Null until first used,
    /// then taken from the install's settings.cfg.
    /// </summary>
    public float? CameraMoveSpeed { get; set; }
    /// <summary>
    /// The original's <c>camera zoom</c> (10 … 200, default 125); see <see cref="CameraMoveSpeed"/>.
    /// </summary>
    public float? CameraZoomSpeed { get; set; }
    /// <summary>
    /// The green marker where a move order was given (the original's `Movement marker`, default on; Interface settings); null until first used, then
    /// taken from the install's settings.cfg.
    /// </summary>
    public bool? MovementMarker { get; set; }
    /// <summary>
    /// The marker on the camera's pivot while it is turned (the original's `Rotation marker`, default on; Interface settings); null until first used,
    /// then taken from the install's settings.cfg.
    /// </summary>
    public bool? RotationMarker { get; set; }
    /// <summary>
    /// Sounds are heard from the first selected character instead of the camera (Audio settings; off, the default: the camera, as the game does).
    /// </summary>
    public bool HearFromSelected { get; set; }
    /// <summary>
    /// The corpse flies make no sound (Audio settings; Meitou only, default off: they buzz, as in the game); the mute-flies mods' feature.
    /// </summary>
    public bool MuteCorpseFlies { get; set; }
    /// <summary>
    /// The corpse flies are heard only within <see cref="CorpseFlyRange"/> of their range (Audio settings; Meitou only, default off: the full 500
    /// units); the Immersive Flies mod's feature.
    /// </summary>
    public bool QuietCorpseFlies { get; set; }
    /// <summary>
    /// With <see cref="QuietCorpseFlies"/>: the corpse flies' range, of the game's (Audio settings, <see cref="MinCorpseFlyRange"/> …
    /// <see cref="MaxCorpseFlyRange"/>).
    /// </summary>
    public float CorpseFlyRange { get; set; } = DefaultCorpseFlyRange;
    /// <summary>
    /// The Windows cursor instead of the game's drawn pointer (the original's <c>hardware_mouse</c>, default off; Interface settings).
    /// </summary>
    public bool HardwareMouse { get; set; }
    /// <summary>
    /// With <see cref="HardwareMouse"/>: the action's pointer beside the Windows cursor and the hand over what a click acts on (Interface settings;
    /// Meitou only, default on).
    /// </summary>
    public bool EnhancedHardwareMouse { get; set; } = true;
    /// <summary>
    /// Outline and tint the character under the cursor (Advanced settings; Meitou only, the game has none).
    /// </summary>
    public bool HoverOutline { get; set; } = true;
    /// <summary>
    /// How far from the camera's focus the held Highlight key outlines characters (Advanced settings,
    /// <see cref="Simulation.Player.PlayerSeat.MinHighlightReach"/> … <see cref="Simulation.Player.PlayerSeat.MaxHighlightReach"/>; Meitou only).
    /// </summary>
    public float HighlightReach { get; set; } = Simulation.Player.PlayerSeat.DefaultHighlightReach;
    /// <summary>
    /// A press of the Highlight key shows its view (lit signs, character outlines, ground item labels) until the next press, instead of while it
    /// is held (Advanced settings; Meitou only, default off). Orders still read the held key.
    /// </summary>
    public bool HighlightToggles { get; set; }
    /// <summary>
    /// Outline and tint the selected building, and the one under the cursor, the same way, except while its interior is shown (Advanced settings;
    /// Meitou only).
    /// </summary>
    public bool BuildingOutline { get; set; } = true;
    /// <summary>
    /// Tint the visible parts of outlined characters, buildings and objects (hover, Highlight key, selection, code mods' outlines) in the outline's
    /// colour; off keeps only the outline (Advanced settings; Meitou only, default on).
    /// </summary>
    public bool OutlineTint { get; set; } = true;
    /// <summary>
    /// A left click on the ground (nothing picked) ends the building's selection (Advanced settings; Faithful off: it stays selected, as in the
    /// game).
    /// </summary>
    public bool DeselectBuildings { get; set; } = true;
    /// <summary>
    /// A box select with none of the player's characters in it shows another faction's character in it in the HUD panels, as a click on it does
    /// (Advanced settings, on by default; Meitou only: the original's box takes the player's characters alone).
    /// </summary>
    public bool BoxSelectInspects { get; set; } = true;
    /// <summary>
    /// A right click on the ground with the Attack move key held (default X) is an attack move: the selection walks there and attacks the nearest
    /// enemy to the spot, the movement marker red (Advanced settings, on by default; Meitou only).
    /// </summary>
    public bool AttackMove { get; set; } = true;
    /// <summary>
    /// A character that takes a fatal hit explodes, covers everything around in blood and sends bones flying (Advanced settings; an easter egg, off
    /// by default, not part of the all Faithful / all Meitou switches; docs/game/luckyren.md).
    /// </summary>
    [WorldSetting]
    public bool LuckyrenMode { get; set; }

    /// <summary>
    /// Opt out of the annual Christmas special, including the main menu.
    /// </summary>
    public bool DisableChristmas { get; set; }

    /// <summary>
    /// Individually disabled decorations and effects. Map-wide weather is opt-in.
    /// </summary>
    public int DisabledChristmasEffects { get; set; } = DefaultDisabledChristmasEffects;

    /// <summary>
    /// Whether this installation has answered the Christmas notice in a world.
    /// </summary>
    [BenchmarkNeutral]
    public bool ChristmasNoticeDismissed { get; set; }

    /// <summary>
    /// Snowfall and overcast skies start off.
    /// </summary>
    internal const int DefaultDisabledChristmasEffects = ChristmasWeather;

    /// <summary>
    /// Weather switches grouped by the Christmas notice.
    /// </summary>
    internal const int ChristmasWeather = Simulation.ChristmasState.Snow | Simulation.ChristmasState.Cloudy;

    /// <summary>
    /// Local time from midnight on 23 December up to, but excluding, New Year's Day.
    /// </summary>
    internal int ChristmasMask => !DisableChristmas && DateTime.Now is { Month: 12, Day: >= 23 }
        ? Simulation.ChristmasState.Part("all") & ~DisabledChristmasEffects
        : 0;

    /// <summary>
    /// Classic arcade big-head mode: enlarges every character's head (humans, custom races and animals) around the neck-head joint
    /// (Advanced settings; an easter egg, off by default; <see cref="Rendering.Characters.BigHeadMode"/>).
    /// </summary>
    public bool BigHeadMode { get; set; }
    /// <summary>
    /// Optional spring-damper wobble for <see cref="BigHeadMode"/> (Advanced settings; off by default).
    /// </summary>
    public bool BobbleheadWobble { get; set; }
    /// <summary>
    /// With "Blood on weapons and gear" on, worn items keep their blood stains after the wound heals and wash clean (Advanced settings, a Faithful /
    /// Meitou switch; on by default, Meitou; <c>GearBlood.KeptStains</c>, docs/game/blood-decals.md "On weapons and gear").
    /// </summary>
    public bool KeptStains { get; set; } = true;
    /// <summary>
    /// The camera following a character looks at a point moved up and sideways from the game's (Advanced settings; optional, off by default;
    /// <see cref="Cameras.FollowFocus"/>, after ErasmianFolly's Camera Tweaks mod).
    /// </summary>
    public bool FollowCameraOffset { get; set; }
    /// <summary>
    /// With <see cref="FollowCameraOffset"/>: the point is at the followed character's head bone's height instead of <see cref="FollowCameraRaise"/>
    /// above the game's.
    /// </summary>
    public bool FollowCameraHeadLock { get; set; }
    /// <summary>
    /// With <see cref="FollowCameraOffset"/>: how far above the game's point the camera looks, in world units (0: the game's height).
    /// </summary>
    public float FollowCameraRaise { get; set; } = Cameras.FollowFocus.DefaultRaise;
    /// <summary>
    /// With <see cref="FollowCameraOffset"/>: how far to the camera's right the point is, in world units (positive: over the right shoulder).
    /// </summary>
    public float FollowCameraSide { get; set; }
    /// <summary>
    /// Inventory items turn a quarter with the Rotate item control (Advanced settings; optional, off by default; docs/game/ui-screens.md "Rotating an
    /// item", after ErasmianFolly's GetRotatedIdiot mod).
    /// </summary>
    [WorldSetting]
    public bool RotateItems { get; set; }
    /// <summary>
    /// Where the hats of the player's characters are left out of the drawing (Advanced settings; optional, off by default;
    /// <see cref="HiddenHatLooks"/>).
    /// </summary>
    public HideHats HideHats { get; set; }
    /// <summary>
    /// With <see cref="HideHats"/> on (not portraits only): the other factions' characters lose their hats the same way.
    /// </summary>
    public bool HideHatsOfOthers { get; set; }
    /// <summary>
    /// Player faction armour and backpacks whose material has a colour map show faction and character dyes even when their record has
    /// <c>dont colorise</c> set (Advanced settings; optional, off by default; <see cref="Data.Gameplay.ItemColours.ColouriseAll"/>,
    /// docs/optional-fixes.md).
    /// </summary>
    public bool DyeAllPlayerGear { get; set; }

    /// <summary>
    /// Allow extra player gear to be dyed individually, starting undyed.
    /// </summary>
    public bool DyeGearPerItem { get; set; }

    /// <summary>
    /// The local player's equipment dye mode (<see cref="DyeAllPlayerGear"/>, <see cref="DyeGearPerItem"/>).
    /// </summary>
    internal Data.Gameplay.GearDyeMode LocalGearDyeMode() =>
        DyeAllPlayerGear ? Data.Gameplay.GearDyeMode.On
        : DyeGearPerItem ? Data.Gameplay.GearDyeMode.PerItem
        : Data.Gameplay.GearDyeMode.Off;
    /// <summary>
    /// The second and third speed buttons' (and keys') game speeds (Advanced settings; the game's 2 and 5 by default; <see
    /// cref="Meitou.Simulation.Session.SimulationClock.SetFastSpeeds"/>).
    /// </summary>
    public double FastSpeed { get; set; } = Simulation.Session.SimulationClock.DefaultSpeeds[1];
    /// <summary>
    /// The third speed button's (and key's) game speed (the game's 5 by default); see <see cref="FastSpeed"/>.
    /// </summary>
    public double FastestSpeed { get; set; } = Simulation.Session.SimulationClock.DefaultSpeeds[2];
    /// <summary>
    /// How many items dropped in play stay on the ground before the oldest goes (Advanced settings; <see
    /// cref="Meitou.Simulation.Items.GroundItems.Limit"/>).
    /// </summary>
    [WorldSetting]
    public int GroundItemLimit { get; set; } = Simulation.Items.GroundItems.DefaultLimit;
    /// <summary>
    /// How the player's characters travel together (Fixes settings; <see cref="World.GroupTravel"/>, docs/game/group-travel.md).
    /// </summary>
    [WorldSetting]
    public GroupTravelRules GroupTravel { get; set; } = new();
    /// <summary>
    /// The <c>--sandbox</c> debug panel at the top right is folded to its button (a down arrow); a click on the button toggles it.
    /// </summary>
    public bool SandboxPanelCollapsed { get; set; }
    /// <summary>
    /// The audio sliders (Audio settings): the original's six volumes and the music frequency; null until first used, then taken from the install's
    /// settings.cfg.
    /// </summary>
    public Audio.AudioSettings? Audio { get; set; }
    /// <summary>
    /// The sound output, by OpenAL's name for it (Audio settings, docs/audio.md "Output device"); null, or one no longer there, is the system default.
    /// </summary>
    [BenchmarkNeutral]
    public string? AudioDevice { get; set; }
    /// <summary>
    /// Proximity voice chat enabled in multiplayer (Audio settings, docs/replication.md "Proximity voice chat"; on by default).
    /// </summary>
    [BenchmarkNeutral]
    public bool VoiceChatEnabled { get; set; } = true;
    /// <summary>
    /// Voice activation mode instead of push-to-talk (Audio settings; off, the default: push-to-talk).
    /// </summary>
    [BenchmarkNeutral]
    public bool VoiceActivation { get; set; }
    /// <summary>
    /// Microphone capture device, by OpenAL's name for it (Audio settings); null, or one no longer there, is the system default.
    /// </summary>
    [BenchmarkNeutral]
    public string? VoiceInputDevice { get; set; }
    /// <summary>
    /// Optional separate sound output for proximity voice chat, by OpenAL's name for it (Audio settings, docs/audio.md "Output device");
    /// null (default) routes voice chat through the main game output (<see cref="AudioDevice"/>).
    /// </summary>
    [BenchmarkNeutral]
    public string? VoiceOutputDevice { get; set; }
    /// <summary>
    /// Proximity voice playback volume (0..2 = 0%..200%, default 100%; Audio settings).
    /// </summary>
    [BenchmarkNeutral]
    public float VoiceVolume { get; set; } = DefaultVoiceGain;
    /// <summary>
    /// Proximity voice microphone input gain (0..2 = 0%..200%, default 100%; Audio settings).
    /// </summary>
    [BenchmarkNeutral]
    public float VoiceMicGain { get; set; } = DefaultVoiceGain;
    /// <summary>
    /// Voice activation sensitivity threshold (0..1 = 0%..100%, default 12%; Audio settings).
    /// </summary>
    [BenchmarkNeutral]
    public float VoiceThreshold { get; set; } = DefaultVoiceThreshold;
    /// <summary>
    /// Indoor/outdoor voice muffling strength (0..1 = 0%..100%, default 30%; 0% disables muffling; Audio settings).
    /// </summary>
    [BenchmarkNeutral]
    public float VoiceInteriorMuffle { get; set; } = DefaultVoiceInteriorMuffle;
    /// <summary>
    /// The original's Gameplay options (Gameplay settings); null until first used, then taken from the install's settings.cfg.
    /// </summary>
    [WorldSetting]
    public GameplaySettings? Gameplay { get; set; }
    /// <summary>
    /// Worker threads of the simulation; null = half the cores.
    /// </summary>
    public int? SimThreads { get; set; }
    /// <summary>
    /// The autosave slot written last (the original's <c>settings.cfg</c> <c>autosaveindex</c>); the next autosave takes the one after.
    /// </summary>
    [BenchmarkNeutral]
    public int AutosaveIndex { get; set; }
    /// <summary>
    /// The save folder the title's Continue loads: the last save written (the original's <c>settings.cfg</c> <c>continue</c>, docs/formats/save.md
    /// "Where saves live"); null until Meitou writes one (<see cref="ContinueFolder"/> then picks one).
    /// </summary>
    [BenchmarkNeutral]
    public string? ContinueSave { get; set; }

    /// <summary>
    /// The local player's last title region across singleplayer and multiplayer. Null until the first session ends.
    /// </summary>
    [BenchmarkNeutral]
    public string? LastTitleRegion { get; set; }

    /// <summary>
    /// The code mods' settings the player changed (docs/modding.md "Settings"): mod id to setting key to the value as text; a default is not kept.
    /// </summary>
    public Dictionary<string, Dictionary<string, string>> ModSettings { get; set; } = [];
    /// <summary>
    /// The code mods' named setting presets (docs/modding.md "Settings"): mod id to preset name to setting key to the value as text; Restore
    /// defaults keeps them.
    /// </summary>
    [BenchmarkNeutral]
    public Dictionary<string, Dictionary<string, Dictionary<string, string>>> ModSettingPresets { get; set; } = [];
    /// <summary>
    /// The feedback form's ticks and Discord name, as last used; null until the form first opens.
    /// </summary>
    [BenchmarkNeutral]
    public FeedbackSettings? Feedback { get; set; }
    /// <summary>
    /// The world map's filter checkboxes, as last set; null until the player changes one.
    /// </summary>
    [BenchmarkNeutral]
    public MapFilterSettings? MapFilters { get; set; }
    /// <summary>
    /// What the Multiplayer window remembers: the name, port, mode and save of the Host page and the servers joined; null until it first opens.
    /// </summary>
    [BenchmarkNeutral]
    public Multiplayer.MultiplayerSettings? Multiplayer { get; set; }
    /// <summary>
    /// The Tab panel's graphics sliders, by label.
    /// </summary>
    public Dictionary<string, float> Graphics { get; set; } = [];
    /// <summary>
    /// The Graphics quality preset (Potato, Low, Medium, High, Ultra, Extreme, Custom): the game saves the one its settings
    /// sit at; one the launcher chose is applied at start unless the settings already sit at it (<c>SettingsMenu.ApplySavedPreset</c>). Null: nothing saved yet.
    /// </summary>
    public string? GraphicsPreset { get; set; }
    /// <summary>
    /// The active look preset's name (Graphics; null: Meitou); the presets are files in the <c>presets</c> folder beside this file (docs/native-ui.md
    /// "Settings").
    /// </summary>
    public string? LookPreset { get; set; }
    /// <summary>
    /// Whether the look is Faithful (the game as it ships, a starting point the player may change) rather than a Meitou preset (Graphics); null:
    /// decided from the switches (all on the game's side: Faithful).
    /// </summary>
    public bool? FaithfulLook { get; set; }
    /// <summary>
    /// The costly look switches kept on at Potato and Low quality (their labels); there the others are held off.
    /// </summary>
    public List<string> KeepAtLow { get; set; } = [];
    /// <summary>
    /// The key bindings that differ from the defaults (the engine's and the install's controls.cfg): action name to comma-separated keys, as
    /// <see cref="Input.InputBindings.Apply"/> reads them; an empty value unbinds.
    /// </summary>
    [BenchmarkNeutral]
    public Dictionary<string, string> Bindings { get; set; } = [];
    /// <summary>
    /// The physical outline in Controls > Overview, independent of the labels and saved key bindings.
    /// </summary>
    [BenchmarkNeutral]
    public KeyboardLayoutMode KeyboardLayout { get; set; } = KeyboardLayoutMode.Auto;
    /// <summary>
    /// The code mods' key actions whose keys differ from their defaults (docs/modding.md "Key actions"): mod id to action name to comma-separated
    /// keys, as <see cref="Bindings"/>; an empty value unbinds. Null, and not written, until a mod's action is rebound; a mod not running keeps its
    /// entries.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [BenchmarkNeutral]
    public Dictionary<string, Dictionary<string, string>>? ModBindings { get; set; }
    /// <summary>
    /// The Meitou skin per race, where chosen against the default (RACE string id to on or off; Graphics > Skin): <c>CharacterRenderer.SkinRaces</c>.
    /// </summary>
    public Dictionary<string, bool> SkinRaces { get; set; } = [];

    /// <summary>
    /// Fills the camera options still unset from the install's settings.cfg (the original's missing-key defaults).
    /// </summary>
    public void SeedCamera(Content.GameInstall install)
    {
        InvertX ??= Meitou.Game.Audio.AudioSystem.Setting(install, "invert X", 0) != 0;
        InvertY ??= Meitou.Game.Audio.AudioSystem.Setting(install, "invert Y", 1) != 0;
        SwapMouseButtons ??= Meitou.Game.Audio.AudioSystem.Setting(install, "swap mouse buttons", 0) != 0;
        FontSize ??= Meitou.Game.Audio.AudioSystem.Setting(install, "font size2", Data.Ui.KenshiFontSize.DefaultSetting, MinFontSize, MaxFontSize);
        CameraMoveSpeed ??= Meitou.Game.Audio.AudioSystem.Setting(install, "camera speed", Data.World.KenshiCamera.DefaultMoveSpeed,
            MinCameraMoveSpeed, MaxCameraMoveSpeed);
        CameraZoomSpeed ??= Meitou.Game.Audio.AudioSystem.Setting(install, "camera zoom", Data.World.KenshiCamera.DefaultZoomSpeed,
            MinCameraZoomSpeed, MaxCameraZoomSpeed);
    }

    /// <summary>
    /// The folder Continue loads: <see cref="ContinueSave"/>; for a config from before it was kept, the newest save in Meitou's own save folder (the
    /// last one Meitou wrote); else the save the install's <c>settings.cfg</c> <c>continue</c> names in the original's save folders (the per-user
    /// ones first, then the install's); null for none.
    /// </summary>
    public string? ContinueFolder(Content.GameInstall install)
    {
        if (ContinueSave is { Length: > 0 } saved) return saved;
        if (Data.Save.SaveCatalog.Scan(Simulation.Saving.QuickSave.DefaultRoot).FirstOrDefault() is { } own) return own.Folder;

        var settings = Meitou.Localisation.GameLanguage.ReadSettings(System.IO.Path.Combine(install.Root, "settings.cfg"));
        if (!settings.TryGetValue("continue", out var name) || name.Length == 0) return null;

        return install.UserSaveDirectories.Append(install.SaveDirectory)
            .Select(root => System.IO.Path.Combine(root, name))
            .FirstOrDefault(folder => File.Exists(System.IO.Path.Combine(folder, Data.Save.SaveFolder.QuickSaveName)));
    }

    /// <summary>
    /// Hands the camera options to the strategy camera's settings (unset ones keep the camera's own defaults, which are the original's).
    /// </summary>
    public void ApplyCamera(Cameras.CameraSettings camera)
    {
        camera.InvertX = InvertX ?? camera.InvertX;
        camera.InvertY = InvertY ?? camera.InvertY;
        camera.Smoothing = CameraSmoothing;
        camera.MoveSpeed = CameraMoveSpeed ?? camera.MoveSpeed;
        camera.ZoomSpeed = CameraZoomSpeed ?? camera.ZoomSpeed;
        camera.ShiftPanFactor = ShiftPanBoost ? ShiftPanMultiplier : 1;
    }

    /// <summary>
    /// A multiplayer player tag range inside <see cref="MinPlayerTagRange"/> … <see cref="MaxPlayerTagRange"/>; one that is not finite is the
    /// default.
    /// </summary>
    public static float ClampPlayerTagRange(float range) =>
        float.IsFinite(range) ? Math.Clamp(range, MinPlayerTagRange, MaxPlayerTagRange) : DefaultPlayerTagRange;

    /// <summary>
    /// A multiplayer player tag dots threshold inside <see cref="MinPlayerTagDots"/> … <see cref="MaxPlayerTagDots"/>.
    /// </summary>
    public static int ClampPlayerTagDots(int count) => Math.Clamp(count, MinPlayerTagDots, MaxPlayerTagDots);

    #endregion

    #region File

    /// <summary>
    /// The file's name, stored in <see cref="DataFolder.Root"/> (<see cref="DefaultPath"/>).
    /// </summary>
    public const string FileName = "meitou.user.json";
    /// <summary>
    /// The file's JSON form: indented, camelCase keys.
    /// </summary>
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    /// <summary>
    /// <see cref="BenchmarkText"/>'s JSON form: compact, camelCase keys, without the settings marked <see cref="BenchmarkNeutralAttribute"/>.
    /// </summary>
    static readonly JsonSerializerOptions BenchmarkJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { DropBenchmarkNeutral } },
    };
    /// <summary>
    /// <see cref="WorldSettings"/>' JSON form: compact, camelCase keys, only the settings marked <see cref="WorldSettingAttribute"/>.
    /// </summary>
    static readonly JsonSerializerOptions WorldJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { KeepWorldSettings } },
    };

    /// <summary>
    /// The settings file in Meitou's data folder (<see cref="DataFolder.Root"/>: <c>%LocalAppData%/Meitou</c>, <c>~/.local/share/Meitou</c>,
    /// <c>~/Library/Application Support/Meitou</c>, or <c>MEITOU_DATA_DIR</c>).
    /// </summary>
    public static string DefaultPath => DataFolder.Folder(FileName);

    /// <summary>
    /// Path equality comparer for the current OS (case-insensitive on Windows and macOS, case-sensitive on Linux).
    /// </summary>
    static StringComparer PathComparer =>
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>
    /// The file this config was read from and is written back to; for a config made new, <see cref="DefaultPath"/>.
    /// </summary>
    [JsonIgnore]
    public string Path { get; private set; } = FileName;

    /// <summary>
    /// A config that is never written (<see cref="Save"/> does nothing): the launcher benchmark's (<c>--benchmark</c>).
    /// </summary>
    [JsonIgnore]
    public bool ReadOnly { get; private set; }

    /// <summary>
    /// The launcher benchmark's config (docs/bench.md "Launcher benchmark"): the defaults with the tutorials off (else the install's settings.cfg
    /// decides, and their state file carries from run to run), the file neither read nor written.
    /// </summary>
    public static UserConfig ForBenchmark() => new()
    {
        Path = DefaultPath,
        ReadOnly = true,
        Tutorials = false,
    };

    /// <summary>
    /// <see cref="ForBenchmark"/>'s config as compact JSON, its benchmark-neutral settings left out (the benchmark's fingerprint, BenchmarkSpec).
    /// </summary>
    internal static string BenchmarkText() => JsonSerializer.Serialize(ForBenchmark(), BenchmarkJson);

    /// <summary>
    /// This config as indented JSON for a feedback report: omits <c>multiplayer</c> (server addresses and MOTD) and <c>feedback</c> (remembered
    /// Discord name when unticked), and hides the player's user folder and save names in every text (<see cref="SaveNames.Hide"/>:
    /// <c>continueSave</c>'s save). The file on disk is not changed.
    /// </summary>
    internal string FeedbackJson(SaveNames names)
    {
        var node = JsonSerializer.SerializeToNode(this, Json)!.AsObject();
        node.Remove("multiplayer");
        node.Remove("feedback");
        HideTexts(node, names);
        return node.ToJsonString(Json);
    }

    /// <summary>
    /// Hides the user folder and save names in each text under <paramref name="node"/>: done on the values, as the written JSON doubles the
    /// backslashes the paths' Windows form is matched with.
    /// </summary>
    static void HideTexts(JsonNode? node, SaveNames names)
    {
        if (node is JsonObject obj)
        {
            foreach (var (key, child) in obj.ToList())
            {
                if (child is JsonValue v && v.TryGetValue(out string? text)) obj[key] = names.Hide(text);
                else HideTexts(child, names);
            }
        }
        else if (node is JsonArray array)
        {
            for (int i = 0; i < array.Count; i++)
            {
                if (array[i] is JsonValue v && v.TryGetValue(out string? text)) array[i] = names.Hide(text);
                else HideTexts(array[i], names);
            }
        }
    }

    /// <summary>
    /// Removes the config's properties marked <see cref="BenchmarkNeutralAttribute"/> from <paramref name="info"/>.
    /// </summary>
    static void DropBenchmarkNeutral(JsonTypeInfo info) => DropProperties(info, IsMarked<BenchmarkNeutralAttribute>);

    /// <summary>
    /// Leaves in <paramref name="info"/> only the config's properties marked <see cref="WorldSettingAttribute"/>.
    /// </summary>
    static void KeepWorldSettings(JsonTypeInfo info) => DropProperties(info, property => !IsMarked<WorldSettingAttribute>(property));

    /// <summary>
    /// Removes the config's properties <paramref name="drop"/> names from <paramref name="info"/>; another type is left whole.
    /// </summary>
    static void DropProperties(JsonTypeInfo info, Func<JsonPropertyInfo, bool> drop)
    {
        if (info.Type != typeof(UserConfig)) return;

        for (int i = info.Properties.Count - 1; i >= 0; i--)
            if (drop(info.Properties[i])) info.Properties.RemoveAt(i);
    }

    /// <summary>
    /// Whether <paramref name="property"/> carries the attribute <typeparamref name="T"/>.
    /// </summary>
    static bool IsMarked<T>(JsonPropertyInfo property) where T : Attribute =>
        property.AttributeProvider?.IsDefined(typeof(T), inherit: false) == true;

    /// <summary>
    /// Reads the config from <see cref="DefaultPath"/>; without one there, migrates a legacy file from the working directory or next to the
    /// executable (and its <c>presets</c> folder) into <see cref="DefaultPath"/>, else returns the defaults for <see cref="DefaultPath"/>.
    /// </summary>
    public static UserConfig Load() => Load(readOnly: false);

    /// <summary>
    /// <see cref="Load()"/> with <paramref name="readOnly"/>: when true, nothing is written or migrated on disk.
    /// </summary>
    internal static UserConfig Load(bool readOnly) =>
        LoadFrom(DefaultPath, [Directory.GetCurrentDirectory(), AppContext.BaseDirectory], readOnly);

    /// <summary>
    /// Loads <paramref name="targetFile"/> when it exists; otherwise migrates the first <see cref="FileName"/> found in
    /// <paramref name="legacyDirectories"/> to <paramref name="targetFile"/> (and copies its <c>presets</c> folder alongside it), or returns
    /// defaults bound to <paramref name="targetFile"/>. When <paramref name="readOnly"/> is true, nothing is written to disk.
    /// </summary>
    internal static UserConfig LoadFrom(string targetFile, IEnumerable<string> legacyDirectories, bool readOnly = false)
    {
        if (File.Exists(targetFile)) return Load(targetFile, readOnly);

        string? legacy = FindLegacyFile(FileName, targetFile, legacyDirectories);
        if (legacy is null) return new UserConfig { Path = targetFile, ReadOnly = readOnly };

        var read = Read(legacy, out _);
        var config = read ?? new UserConfig();
        config.Path = targetFile;
        config.ReadOnly = readOnly;
        config.Normalize();
        if (!readOnly && read is not null)
        {
            config.Save();
            CopyLegacyPresets(System.IO.Path.GetDirectoryName(legacy), System.IO.Path.GetDirectoryName(targetFile));
            Console.WriteLine($"config    migrated {legacy} to {targetFile}");
        }
        return config;
    }

    /// <summary>
    /// The config file <paramref name="name"/> in <see cref="DataFolder.Root"/>, else the working directory, else next to the executable;
    /// null without any.
    /// </summary>
    internal static string? FindFile(string name) =>
        DistinctPaths(name, [DataFolder.Root, Directory.GetCurrentDirectory(), AppContext.BaseDirectory])
            .FirstOrDefault(File.Exists);

    /// <summary>
    /// The first existing <paramref name="name"/> in <paramref name="legacyDirectories"/> that is not <paramref name="targetFile"/>; null when none.
    /// </summary>
    internal static string? FindLegacyFile(string name, string targetFile, IEnumerable<string> legacyDirectories)
    {
        string targetFull = System.IO.Path.GetFullPath(targetFile);
        return DistinctPaths(name, legacyDirectories)
            .Where(path => !PathComparer.Equals(path, targetFull))
            .FirstOrDefault(File.Exists);
    }

    /// <summary>
    /// Full paths to <paramref name="name"/> in each directory of <paramref name="directories"/>, deduplicated in order.
    /// </summary>
    static IEnumerable<string> DistinctPaths(string name, IEnumerable<string> directories) =>
        directories
            .Select(dir => System.IO.Path.GetFullPath(System.IO.Path.Combine(dir, name)))
            .Distinct(PathComparer);

    /// <summary>
    /// Copies any player look presets (<c>presets/*.json</c>) sitting beside a migrated config into <paramref name="targetDir"/>'s presets folder,
    /// without overwriting files already there.
    /// </summary>
    static void CopyLegacyPresets(string? sourceDir, string? targetDir)
    {
        if (string.IsNullOrEmpty(sourceDir) || string.IsNullOrEmpty(targetDir)) return;

        string from = System.IO.Path.Combine(sourceDir, LookPresets.LookFolder);
        if (!Directory.Exists(from)) return;

        string to = System.IO.Path.Combine(targetDir, LookPresets.LookFolder);
        try
        {
            Directory.CreateDirectory(to);
            foreach (string file in Directory.GetFiles(from, "*.json"))
            {
                string dest = System.IO.Path.Combine(to, System.IO.Path.GetFileName(file));
                if (!File.Exists(dest)) File.Copy(file, dest);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"config    could not migrate presets from {from}: {e.Message}");
        }
    }

    /// <summary>
    /// Reads an existing <paramref name="file"/> (see <see cref="Read"/>); <see cref="Save"/> writes back to it. When the read migrated an older
    /// layout, saves right away so a later crash does not leave the launcher locked on the old version.
    /// </summary>
    internal static UserConfig Load(string file, bool readOnly = false)
    {
        var config = Read(file, out bool migrated) ?? new UserConfig();
        config.Path = file;
        config.ReadOnly = readOnly;
        config.Normalize();
        if (migrated && !readOnly) config.Save();
        return config;
    }

    /// <summary>
    /// Writes only which save was written last into the file as it is now: a hosted server's (<c>--stop-with-host</c>), whose other settings are its
    /// host's game's to keep. The Host page selects that save the next time.
    /// </summary>
    internal void SaveHostedMarks()
    {
        if (ReadOnly || !File.Exists(Path) || Read(Path, out _) is not { } file) return;

        file.Path = Path;
        file.AutosaveIndex = AutosaveIndex;
        if (ContinueSave is { Length: > 0 } folder) file.NoteHostedSave(folder);
        file.Save();
    }

    /// <summary>
    /// The save in <paramref name="folder"/> is what the hosted game goes on from: Continue's and the Host page's.
    /// </summary>
    internal void NoteHostedSave(string folder)
    {
        ContinueSave = folder;
        if (Multiplayer is { } hosting) hosting.Save = folder;
    }

    /// <summary>
    /// Reads the file key by key: a value this release cannot read (a newer release changed its type, a hand edit) is dropped and takes its
    /// default, the rest are kept. Before anything is dropped the file is copied aside, as the next save writes over it.
    /// </summary>
    static UserConfig? Read(string file, out bool migrated)
    {
        migrated = false;
        JsonObject? json;
        try
        {
            json = JsonNode.Parse(File.ReadAllText(file)) as JsonObject;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"config    {file} is not valid ({e.Message}); using the defaults");
            Backup(file);
            return null;
        }
        if (json is null)
        {
            Console.Error.WriteLine($"config    {file} is not a JSON object; using the defaults");
            Backup(file);
            return null;
        }
        int version = json["version"] is JsonValue v && v.TryGetValue(out int n) ? n : 1;
        bool older = version < CurrentVersion;
        if (older) Migrate(json, version);
        else if (version > CurrentVersion)
            Console.WriteLine($"config    {file} is from a newer Meitou (layout {version}, this one reads {CurrentVersion}); its new keys are kept");
        json["version"] = Math.Max(version, CurrentVersion);
        bool backedUp = false;
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                var result = json.Deserialize<UserConfig>(Json);
                migrated = older && result is not null;
                return result;
            }
            catch (JsonException e) when (attempt < 100)
            {
                backedUp = backedUp || Backup(file);
                if (!RemoveAt(json, e.Path))
                {
                    Console.Error.WriteLine($"config    {file} is not valid ({e.Message}); using the defaults");
                    return null;
                }
                Console.Error.WriteLine($"config    {file}: {e.Path} could not be read ({e.Message}); using its default");
            }
        }
    }

    /// <summary>
    /// Converts a file of an older <see cref="CurrentVersion"/>, one step at a time. A renamed key moves only where the new one is missing: the
    /// launcher may already have written it.
    /// </summary>
    static void Migrate(JsonObject json, int from)
    {
        if (from < 2 && json["graphics"] is JsonObject graphics)
        {
            // 2: haze, heat haze, night grading and the tone map became a switch and a Meitou strength kept while it is off. Layout 1 stored Faithful
            // as the strength at the game's value, which would leave the switch's Meitou side looking the same: such a strength goes, so Meitou's
            // default is used. The tone map slider lost its 0 (the clamp is the switch's Faithful side); a saved 0 goes, so it is not clamped to the
            // shoulder curve.
            float? Get(string key) => graphics[key] is JsonValue v && v.TryGetValue(out double d) ? (float)d : null;
            bool AtGame(string key, float game) => Get(key) is { } v && MathF.Abs(v - game) < 1e-3f;
            void Strength(string switchKey, float game, params string[] keys)
            {
                if (!keys.All(k => AtGame(k, game) || Get(k) is null) || !keys.Any(k => Get(k) is not null)) return;
                float? on = Get(switchKey);
                if (on is null) graphics[switchKey] = 0;   // layout 1 read the switch from the strength: at the game's value it was Faithful
                if (on is null or < 0.5f) foreach (var k in keys) graphics.Remove(k);
            }
            Strength("Meitou: Haze", 1, "Haze strength (1 = game)");
            Strength("Meitou: Heat haze", 1, "Heat haze strength (1 = game)");
            Strength("Meitou: Night grading", 0, "Night grading strength (0 = game)");
            Strength("Meitou: Tone map and grade", 0, "Tone map (0 = game)", "Grading (0 = game)");
            if (AtGame("Tone map (0 = game)", 0)) graphics.Remove("Tone map (0 = game)");
        }
        if (from < 3) MigrateMetalUpscaling(json);
        if (from < 4) MigrateShadowCascades(json);
        if (from < 5) MigrateTickAhead(json);
        if (from < 6) MigrateMetalDisplayDefaults(json);
        if (from < 7) MigrateMetalSwitchNames(json);
        if (from < 8) MigrateArmourClipping(json);
        if (from < 9) MigrateDyeAllGear(json);
        if (from < 10) MigrateEffectiveStats(json);
        if (from < 11) MigrateHeadTurnBack(json);

        // Every old file wrote the scene choice, even when untouched. Take the new default once.
        if (from < 12) json.Remove("mainMenuSceneFromSave");
        if (from < 13) MigrateAttackSlots(json);
        if (from < 14) MigrateLowPreset(json);
    }

    /// <summary>
    /// Layout 14 makes Potato the lightest quality preset and Low a heavier one above it: a saved Low, the lightest until then, becomes Potato.
    /// </summary>
    static void MigrateLowPreset(JsonObject json)
    {
        if (json["graphicsPreset"] is JsonValue value && value.TryGetValue(out string? preset) && preset == "Low") json["graphicsPreset"] = "Potato";
    }

    /// <summary>
    /// Layout 13 saves the Faithful attackers per target as 0, the loaded game data's number, so a chosen 1 can hold over a mod's (#3418). Until
    /// then 1 was both the Faithful value and the default every file wrote: it goes.
    /// </summary>
    static void MigrateAttackSlots(JsonObject json)
    {
        if (json["attackSlots"] is JsonValue value && value.TryGetValue(out int slots) && slots == 1) json.Remove("attackSlots");
    }

    /// <summary>
    /// Layout 11 turns the head-turn-back fix on by default (#3038): a file's off (the earlier default, which every file wrote) becomes on.
    /// </summary>
    static void MigrateHeadTurnBack(JsonObject json)
    {
        if (json["fixHeadTurnBack"] is JsonValue value && value.TryGetValue(out bool on) && !on) json["fixHeadTurnBack"] = true;
    }

    /// <summary>
    /// Layout 10 turns effective stat values on by default: a file's off (the earlier default, which every file wrote) becomes on.
    /// </summary>
    static void MigrateEffectiveStats(JsonObject json)
    {
        if (json["hudEffectiveStats"] is JsonValue value && value.TryGetValue(out bool on) && !on) json["hudEffectiveStats"] = true;
    }

    /// <summary>
    /// Layout 9 carries the dye-all switch over its rename: <c>fixColouriseAll</c> (on by default before 0.28.1) became <c>dyeAllPlayerGear</c> (off by
    /// default) with nothing moved, so gear that showed its dye stopped showing it on the upgrade (#2690). A file whose old key is on turns
    /// the new one on, also over the off every later save wrote; the old key goes either way.
    /// </summary>
    static void MigrateDyeAllGear(JsonObject json)
    {
        bool wasOn = json["fixColouriseAll"] is JsonValue value && value.TryGetValue(out bool on) && on;
        json.Remove("fixColouriseAll");
        if (wasOn) json["dyeAllPlayerGear"] = true;
    }

    /// <summary>
    /// Layout 8 turns the armour clipping fix on by default: a file's off (the earlier default, which every file wrote) becomes on.
    /// </summary>
    static void MigrateArmourClipping(JsonObject json)
    {
        if (json["fixArmourClipping"] is JsonValue value && value.TryGetValue(out bool on) && !on) json["fixArmourClipping"] = true;
    }

    /// <summary>
    /// Layout 7 saves Metal's skin and icon switches under the shared catalogue's names, as Vulkan and the launcher do: <c>Meitou: Skin
    /// scattering</c> becomes <c>Meitou: Skin</c> and <c>Meitou: Enhanced item icons</c> <c>Meitou: Item icons</c>.
    /// </summary>
    static void MigrateMetalSwitchNames(JsonObject json)
    {
        if (json["graphics"] is not JsonObject graphics) return;

        foreach (var (old, now) in new[] { ("Meitou: Skin scattering", "Meitou: Skin"), ("Meitou: Enhanced item icons", "Meitou: Item icons") })
        {
            if (graphics[old] is not { } value) continue;

            graphics.Remove(old);
            graphics[now] ??= value;
        }
    }

    /// <summary>
    /// Layout 6 leaves <c>metalUseUpscaling</c> and <c>metalRenderDivisor</c> unsaved until the player chooses them (the screen decides). The game
    /// wrote all four Metal display keys into every file, so one with all four at the earlier defaults (the switch on with MetalFX temporal at
    /// 0.50, the division 1) loses those two; a file the launcher alone wrote has only the keys chosen there, and keeps them.
    /// </summary>
    static void MigrateMetalDisplayDefaults(JsonObject json)
    {
        bool Is(string key, double value) => json[key] is JsonValue v && v.TryGetValue(out double d) && Math.Abs(d - value) < 1e-3;
        bool untouched = json["metalUseUpscaling"] is JsonValue on && on.TryGetValue(out bool upscaling) && upscaling
            && Is("metalUpscaler", (int)MetalUpscalerMode.Temporal) && Is("metalRenderScale", 0.5) && Is("metalRenderDivisor", 1);
        if (!untouched) return;

        json.Remove("metalUseUpscaling");
        json.Remove("metalRenderDivisor");
    }

    /// <summary>
    /// Layout 5 makes Always the default tick ahead: a file's "while busy" (<see cref="TickAheadMode.Dynamic"/>, the earlier default, which every
    /// file wrote) becomes Always; Faithful stays.
    /// </summary>
    static void MigrateTickAhead(JsonObject json)
    {
        if (json["tickAhead"] is JsonValue value && value.TryGetValue(out int mode) && mode == (int)TickAheadMode.Dynamic)
            json["tickAhead"] = (int)TickAheadMode.Always;
    }

    /// <summary>
    /// Layout 4 turns the fifth shadow cascade's switch (<c>Meitou: Shadow cascade 5 (Meitou)</c>, 1 on) into the cascade count slider
    /// (<c>Shadow cascades (Meitou)</c>): on is 5, off 4. A count the launcher already wrote stays.
    /// </summary>
    static void MigrateShadowCascades(JsonObject json)
    {
        const string old = "Meitou: Shadow cascade 5 (Meitou)", count = "Shadow cascades (Meitou)";
        if (json["graphics"] is not JsonObject graphics || graphics[old] is not JsonValue value || !value.TryGetValue(out double on))
            return;

        graphics.Remove(old);
        graphics[count] ??= on >= 0.5 ? 5 : 4;
    }

    /// <summary>
    /// Layout 3 saves "no upscaler" as <c>metalUseUpscaling</c> off, never as a <c>metalUpscaler</c> of 0. A layout 1 or 2 file with that 0
    /// (Native, saved with a <c>metalRenderScale</c> of 1) gets the switch off and loses both, so turning it on picks the defaults (MetalFX
    /// temporal at 0.50).
    /// </summary>
    static void MigrateMetalUpscaling(JsonObject json)
    {
        if (json["metalUpscaler"] is not JsonValue value || !value.TryGetValue(out int mode) || mode != (int)MetalUpscalerMode.Disabled) return;

        json.Remove("metalUpscaler");
        json.Remove("metalRenderScale");
        json["metalUseUpscaling"] = false;
    }

    /// <summary>
    /// Copies the file to <c>meitou.user.&lt;time&gt;.bak.json</c> beside it.
    /// </summary>
    static bool Backup(string file)
    {
        var copy = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(file) ?? ".", $"meitou.user.{DateTime.Now:yyyyMMdd-HHmmss}.bak.json");
        try
        {
            File.Copy(file, copy, overwrite: true);
            Console.Error.WriteLine($"config    kept a copy of the old file as {copy}");
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"config    could not copy {file}: {e.Message}");
            return false;
        }
    }

    /// <summary>
    /// Removes the value a <see cref="JsonException.Path"/> names (<c>$.a.b</c>, <c>$['a b']</c>, <c>$.a[2]</c>); false when there is none.
    /// </summary>
    static bool RemoveAt(JsonObject json, string? path)
    {
        if (path is null || !path.StartsWith('$')) return false;
        var segments = new List<object>();
        for (int i = 1; i < path.Length;)
        {
            if (path[i] == '.')
            {
                int end = path.IndexOfAny(['.', '['], i + 1);
                if (end < 0) end = path.Length;
                segments.Add(path[(i + 1)..end]);
                i = end;
            }
            else if (path.AsSpan(i).StartsWith("['"))
            {
                int end = path.IndexOf("']", i + 2, StringComparison.Ordinal);
                if (end < 0) return false;
                segments.Add(path[(i + 2)..end]);
                i = end + 2;
            }
            else if (path[i] == '[')
            {
                int end = path.IndexOf(']', i);
                if (end < 0 || !int.TryParse(path.AsSpan(i + 1, end - i - 1), out int index)) return false;
                segments.Add(index);
                i = end + 1;
            }
            else return false;
        }
        if (segments.Count == 0) return false;
        JsonNode? parent = json;
        foreach (var segment in segments.SkipLast(1))
            parent = segment is int index ? parent is JsonArray a && index < a.Count ? a[index] : null
                : parent is JsonObject o ? o[(string)segment] : null;
        switch (parent, segments[^1])
        {
            case (JsonObject o, string key):
                return o.Remove(key);
            case (JsonArray a, int index) when index < a.Count:
                a.RemoveAt(index);
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Keeps the setting's value in <see cref="ModSettings"/>, or drops it when it is the default (and the mod's entry when it holds none); written
    /// with the rest of the config.
    /// </summary>
    public void KeepModSetting(ModSetting setting)
    {
        string mod = setting.Group.ModId;
        if (!ModSettings.TryGetValue(mod, out var saved)) ModSettings[mod] = saved = [];
        if (setting.KeptDefault) saved.Remove(setting.Key);
        else saved[setting.Key] = setting.KeptText;
        if (saved.Count == 0) ModSettings.Remove(mod);
    }

    /// <summary>
    /// Keeps a mod's setting presets in <see cref="ModSettingPresets"/> (none: the mod's entry dropped); written with the rest of the config.
    /// </summary>
    public void KeepModPresets(ModSettingsGroup group)
    {
        var presets = group.PresetValues();
        if (presets.Count == 0) ModSettingPresets.Remove(group.ModId);
        else ModSettingPresets[group.ModId] = presets;
    }

    /// <summary>
    /// Keeps a hand-edited or older config inside the values the Metal path can use.
    /// </summary>
    void Normalize()
    {
        if (!float.IsFinite(MetalRenderScale)) MetalRenderScale = 0.5f;
        MetalRenderScale = Math.Clamp(MetalRenderScale, 0.33f, 1f);
        if (!Enum.IsDefined(MetalUpscaler) || MetalUpscaler == MetalUpscalerMode.Disabled) MetalUpscaler = MetalUpscalerMode.Temporal;
        if (MetalUpscaler is MetalUpscalerMode.Temporal or MetalUpscalerMode.Spatial) MetalRenderScale = Math.Clamp(MetalRenderScale, 0.4f, 1f);
        if (!float.IsFinite(HudRustOpacity)) HudRustOpacity = 0.65f;
        HudRustOpacity = Math.Clamp(HudRustOpacity, 0f, 0.90f);
        if (!float.IsFinite(HudPlateOpacity)) HudPlateOpacity = 1.00f;
        HudPlateOpacity = Math.Clamp(HudPlateOpacity, 0.50f, 1.00f);
        if (HudBarStyle is not ("cage" or "clean")) HudBarStyle = "cage";
        if (HudSquadBackground is not ("solid" or "frameless")) HudSquadBackground = "frameless";
        if (HudSquadTabs is not ("top" or "bottom" or "stepper")) HudSquadTabs = "bottom";
        if (HudSquadAlign is not ("left" or "center" or "right")) HudSquadAlign = "center";
        if (HudSquadVAlign is not ("top" or "center" or "bottom")) HudSquadVAlign = "center";
        if (HudSquadPortraitEdge is not ("fade" or "clip" or "overflow")) HudSquadPortraitEdge = "fade";
        if (string.IsNullOrWhiteSpace(UiTheme)) UiTheme = "meitou";
        HudLayout?.Normalize();
        MetalRenderDivisor = MetalRenderDivisor is { } divisor ? Math.Clamp(divisor, 1, MetalRenderDivisorMax) : null;
        ModSettings ??= [];
        ModSettingPresets ??= [];
        AdoptedMods ??= [];
        GroupTravel = (GroupTravel ?? new()).Bounded();
        AttackSlots = Math.Clamp(AttackSlots, FaithfulAttackSlots, Simulation.Combat.CombatSystem.MaxAttackSlots);
        SquadXp = float.IsFinite(SquadXp) ? Math.Clamp(SquadXp, MinXpRate, MaxXpRate) : 1;
        OthersXp = float.IsFinite(OthersXp) ? Math.Clamp(OthersXp, MinXpRate, MaxXpRate) : 1;
        HealingRate = float.IsFinite(HealingRate) ? Math.Clamp(HealingRate, MinHealingRate, MaxHealingRate) : 1;
        BedHealRate = float.IsFinite(BedHealRate)
            ? Math.Clamp(BedHealRate, Simulation.ServerScaling.MinBedHealRate, Simulation.ServerScaling.MaxBedHealRate) : 1;
        BedrollHealRate = float.IsFinite(BedrollHealRate)
            ? Math.Clamp(BedrollHealRate, Simulation.ServerScaling.MinBedHealRate, Simulation.ServerScaling.MaxBedHealRate) : 1;
        HighlightReach = Simulation.Player.PlayerSeat.ClampHighlightReach(HighlightReach);
        PlayerTagRange = ClampPlayerTagRange(PlayerTagRange);
        PlayerTagDots = ClampPlayerTagDots(PlayerTagDots);
        SquadSkillXp = SkillXp.Kept(SquadSkillXp);
        MaxFactionSize = MaxFactionSize is { } faction ? Math.Clamp(faction, MinSquadLimit, MaxSquadLimit) : null;
        MaxSquadSize = MaxSquadSize is { } squad ? Math.Clamp(squad, MinSquadLimit, MaxSquadLimit) : null;
        MaxSquads = MaxSquads is { } squads ? Math.Clamp(squads, MinSquadLimit, MaxSquadLimit) : null;
        foreach (var (mod, saved) in ModSettings.ToList())
            if (saved is null) ModSettings.Remove(mod);
    }

    #endregion

    #region World settings

    /// <summary>
    /// The settings that set the world (<see cref="WorldSettingAttribute"/>), keyed as in the file: what a server sends its players and its host
    /// changes (docs/replication.md "World settings").
    /// </summary>
    internal JsonObject WorldSettings() => JsonSerializer.SerializeToNode(this, WorldJson)!.AsObject();

    /// <summary>
    /// A config holding the world settings of <paramref name="json"/>, never written to a file; null when it cannot be read.
    /// </summary>
    internal static UserConfig? FromWorldSettings(string json)
    {
        var config = new UserConfig { ReadOnly = true };
        return ParseWorldSettings(json) is { } settings && config.TakeWorldSettings(settings) ? config : null;
    }

    /// <summary>
    /// <paramref name="json"/> as a JSON object; null when it is none.
    /// </summary>
    internal static JsonObject? ParseWorldSettings(string json)
    {
        try
        {
            return JsonNode.Parse(json, documentOptions: new() { AllowDuplicateProperties = false }) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Takes the world settings in <paramref name="settings"/>, the others kept; false, with nothing taken, when a value cannot be read.
    /// </summary>
    internal bool TakeWorldSettings(JsonObject settings)
    {
        UserConfig? read;
        try
        {
            read = settings.Deserialize<UserConfig>(WorldJson);
        }
        catch (JsonException)
        {
            return false;
        }
        if (read is null) return false;

        foreach (var property in WorldJson.GetTypeInfo(typeof(UserConfig)).Properties)
            if (settings.ContainsKey(property.Name)) property.Set!(this, property.Get!(read));

        Normalize();
        return true;
    }

    /// <summary>
    /// The world settings of <paramref name="now"/> that differ from <paramref name="before"/>'s, as <see cref="TakeWorldSettings"/> takes them.
    /// </summary>
    internal static JsonObject WorldSettingChanges(UserConfig before, UserConfig now)
    {
        var (old, changes) = (before.WorldSettings(), now.WorldSettings());
        foreach (var (key, value) in old)
            if (JsonNode.DeepEquals(value, changes[key])) changes.Remove(key);

        return changes;
    }

    #endregion

    #region Writing

    /// <summary>
    /// Writes the config back to <see cref="Path"/>; a write that fails (I/O, access) is logged.
    /// </summary>
    public void Save()
    {
        if (ReadOnly) return;

        try
        {
            if (System.IO.Path.GetDirectoryName(Path) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
            AtomicFile.WriteAllText(Path, JsonSerializer.Serialize(this, Json));
        }
        catch (IOException e)
        {
            Console.Error.WriteLine($"config    could not write {Path}: {e.Message}");
        }
        catch (UnauthorizedAccessException e)
        {
            Console.Error.WriteLine($"config    could not write {Path}: {e.Message}");
        }
    }

    #endregion
}
