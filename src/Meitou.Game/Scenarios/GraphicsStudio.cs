using System.Diagnostics;
using System.Numerics;
using Meitou.Content;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Ogre;
using Meitou.Data.World;
using Meitou.Game.Host;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Objects;

namespace Meitou.Game.Scenarios;

/// <summary>
/// Isolated graphics, GI and PBR test studio (<c>--graphics-studio [cornell|pbr|asset|dynamic|stress]</c>): builds real Cornell Box rooms (thick
/// matte red, green and white slabs, emissive ceiling panels and real indoor ceiling lamps) over the engine's live Vulkan/Metal pipeline so DDGI
/// room probes, hybrid GI color bleeding, traced lamp shadows, dynamic moving lights/occluders, SSR/ray-traced reflections and opt-in 4-channel PBR
/// masks can be tested interactively or via headless <c>--screenshot</c>.
/// </summary>
static class GraphicsStudio
{
    #region Constants

    /// <summary>
    /// Placement prefix isolating the studio's objects, interior volume and lights from the rest of the world.
    /// </summary>
    public const string Key = "meitou:graphics-studio";

    /// <summary>
    /// Interior width, height and depth of the Cornell Box (world units; 10 units ≈ 1 m, sized for the 32×24 DDGI room grid and hybrid GI cache).
    /// </summary>
    public const float RoomSize = 100f;

    /// <summary>
    /// Half of <see cref="RoomSize"/>.
    /// </summary>
    const float Half = RoomSize * 0.5f;

    /// <summary>
    /// Wall thickness outside the interior faces so shadow and GI rays never leak through corners.
    /// </summary>
    const float WallThickness = 6f;

    /// <summary>
    /// Height of the room's ceiling lamp above the studio floor (just below the ceiling emitter panel, which carries the lamp's emitter id so it
    /// never self-shadows).
    /// </summary>
    const float CeilingLampY = RoomSize - 4f;

    /// <summary>
    /// Elevation of the Cornell Box floor above <see cref="Rendering.Frame.WorldFrame.FlatHeight"/> so the flat terrain never Z-fights or ground-blends
    /// onto the exterior casing.
    /// </summary>
    public const float FloorLift = 20f;

    /// <summary>
    /// Camera target height above the studio floor.
    /// </summary>
    public const float CameraTargetY = RoomSize * 0.48f;

    /// <summary>
    /// Default camera boom distance looking straight into the open +Z front of the Cornell Box (at 45° FOV, Z = +170 frames the 100-unit front edge-to-edge).
    /// </summary>
    public const float CameraDistance = 170f;

    /// <summary>
    /// Length of the repeating showcase cycle in <c>dynamic</c> mode (seconds): smooth motion, sudden ceiling cut, sudden colour flip, bright flash.
    /// </summary>
    public const double DynamicCycleSeconds = 12.0;

    /// <summary>
    /// Duration of one full 360-degree turntable revolution in <c>asset --studio-spin</c> mode (seconds; 360 frames at 60 FPS).
    /// </summary>
    public const double TurntableCycleSeconds = 6.0;

    /// <summary>
    /// Grid dimensions and centre-to-centre spacing of the multi-room <c>stress</c> mode (4 columns × 3 floors = 12 duplicated Cornell Boxes).
    /// </summary>
    const int StressCols = 4, StressRows = 3;

    /// <summary>
    /// Centre-to-centre spacing between adjacent Cornell Boxes in <c>stress</c> mode (100-unit room + 18 units of solid walls/casing).
    /// </summary>
    const float StressStep = RoomSize + WallThickness * 2f + 6f;

    /// <summary>
    /// Default camera boom distance framing all 12 rooms of <c>stress</c> mode from the open +Z front.
    /// </summary>
    public const float StressCameraDistance = 540f;

    /// <summary>
    /// Default camera target height above the bottom studio floor in <c>stress</c> mode (vertical centre of the 3 floors).
    /// </summary>
    public const float StressCameraTargetY = (StressRows - 1) * StressStep * 0.5f + CameraTargetY;

    #endregion

    #region Dynamic state

    /// <summary>
    /// Wall-clock timer driving interactive <c>dynamic</c> and <c>stress</c> mode playback.
    /// </summary>
    static readonly Stopwatch Clock = new();

    /// <summary>
    /// Studio floor elevation recorded by <see cref="Setup"/> for per-frame dynamic updates.
    /// </summary>
    static float s_baseY;

    /// <summary>
    /// Dynamic/stress mode's moving placements (kept by stable list reference so <see cref="MovingMeshes"/> updates transforms in place).
    /// </summary>
    static List<PlacedMesh>? s_movingMeshes;

    /// <summary>
    /// Scratch per-frame transform list matching <see cref="s_movingMeshes"/>.
    /// </summary>
    static readonly List<Matrix4x4> MovingTransforms = [];

    /// <summary>
    /// Cached per-phase ceiling lamps for <c>dynamic</c> mode (reused by reference so <see cref="Rendering.Gi.LampTiles"/> keeps its shadow tile
    /// across frames instead of reallocating every tick) and the last phase published to <see cref="WorldLamps"/>.
    /// </summary>
    static WorldLight?[]? s_phaseCeilingLamps;

    /// <summary>
    /// Cached ceiling lamps for the 12 rooms in <c>stress</c> mode (reused by reference so <see cref="Rendering.Gi.LampTiles"/> keeps static room
    /// shadow tiles across phase switches).
    /// </summary>
    static WorldLight[]? s_stressCeilingLamps;

    /// <summary>
    /// Centre offsets of the 12 rooms in <c>stress</c> mode, matching <see cref="s_stressCeilingLamps"/>.
    /// </summary>
    static Vector3[]? s_stressRoomOrigins;

    /// <summary>
    /// Per-part turntable placement descriptor for <c>asset --studio-spin</c> mode.
    /// </summary>
    readonly record struct TurntablePart(Matrix4x4 PreSpin, float BaseYaw, Vector3 Origin);

    /// <summary>
    /// Rotating turntable parts matching <see cref="s_movingMeshes"/> in <c>asset --studio-spin</c> mode.
    /// </summary>
    static List<TurntablePart>? s_turntableParts;

    /// <summary>
    /// See <see cref="s_phaseCeilingLamps"/>.
    /// </summary>
    static int s_lastDynamicPhase = -1;

    /// <summary>
    /// World-space anchor of the studio (origin + floor height indoors, or terrain ground point in outdoor asset mode).
    /// </summary>
    static Vector3 s_origin;

    /// <summary>
    /// Deterministic clock override used by headless <c>--screenshot</c> captures (null uses <see cref="Clock"/>).
    /// </summary>
    internal static double? OverrideTime { get; set; }

    /// <summary>
    /// Whether <c>--graphics-studio asset</c> is staged outdoors in the real world (when <c>--town</c>, <c>--at</c>, or <c>--zone</c> is set).
    /// </summary>
    internal static bool IsOutdoorAsset(GameOptions game, WorldOptions world) =>
        game.GraphicsStudio == "asset" && (world.Town is not null || world.X is not null || world.Zone is not null);

    #endregion

    #region Setup

    /// <summary>
    /// Configures the studio's synthetic meshes, textures, PBR materials, interior volume, lights and camera on <paramref name="host"/>.
    /// </summary>
    public static void Setup(GameHost host)
    {
        if (host.GameOptions.GraphicsStudio is not { } mode) return;
        if (host.ActiveObjects is not { } objects) return;

        bool outdoor = IsOutdoorAsset(host.GameOptions, host.WorldOptions);
        float baseY = outdoor
            ? host.Gpu.Terrain.HeightAt(host.Scene.Focus.X, host.Scene.Focus.Z)
            : host.Scene.FlatHeight + FloorLift;
        s_baseY = baseY;
        s_origin = outdoor ? new Vector3(host.Scene.Focus.X, baseY, host.Scene.Focus.Z) : new Vector3(0, baseY, 0);
        s_movingMeshes = null;
        s_turntableParts = null;
        s_phaseCeilingLamps = null;
        s_stressCeilingLamps = null;
        s_stressRoomOrigins = null;
        s_lastDynamicPhase = -1;
        MovingTransforms.Clear();
        Clock.Restart();
        var tex = objects.TextureCache;
        var meshes = objects.MeshCache;
        var materials = objects.StudioMaterials ??= new Dictionary<string, SurfaceMaterial>(StringComparer.Ordinal);
        materials.Clear();

        RegisterBaseTextures(tex);
        if (outdoor) tex.RegisterSolid($"{Key}/pedestal-desert", 178, 128, 86, 255);
        RegisterBaseMeshes(meshes);

        var synthetic = GameRecord.Synthetic(Key, FcsRecordType.Building, "Graphics Studio");
        var placed = new List<PlacedMesh>();
        var transforms = new List<Matrix4x4>();

        if (outdoor)
        {
            BuildAssetShowcase(host.GameOptions, host.Assets, placed, transforms, materials, synthetic, s_origin, interior: false);
            objects.Staged = placed;
            if (host.GameOptions.StudioSpin) UpdateFrame(host);
            ApplyLookPreset(host);
            host.AgentChannel.InterfaceHidden = true;
            host.Camera.Target = s_origin + new Vector3(0, CameraTargetY, 0);
            Console.WriteLine($"studio    outdoor asset studio ready at ({s_origin.X:0.#}, {s_origin.Y:0.#}, {s_origin.Z:0.#}) "
                + $"({placed.Count} static, {s_movingMeshes?.Count ?? 0} moving)");
            return;
        }

        if (mode == "stress")
        {
            BuildStressShowcase(placed, transforms, materials, synthetic, baseY);
        }
        else
        {
            BuildCornellRoom(placed, transforms, materials, synthetic, baseY, includeLightPanel: mode != "dynamic");

            switch (mode)
            {
                case "pbr":
                    BuildPbrSpheres(placed, transforms, materials, tex, synthetic, baseY);
                    break;
                case "asset":
                    BuildAssetShowcase(host.GameOptions, host.Assets, placed, transforms, materials, synthetic, s_origin, interior: true);
                    break;
                case "dynamic":
                    BuildDynamicShowcase(placed, transforms, materials, synthetic, baseY);
                    break;
                default:
                    BuildCornellBoxes(placed, transforms, materials, synthetic, baseY);
                    break;
            }
        }

        // Register the Cornell Box (or multi-room stress grid) as a real indoor volume so DDGI RoomGrid and traced indoor lamp shadows run
        // authentically inside every room.
        float volHalfX = mode == "stress" ? (StressCols - 1) * StressStep * 0.5f + Half : Half;
        float volMaxY = mode == "stress" ? baseY + (StressRows - 1) * StressStep + RoomSize + 2f : baseY + RoomSize + 2f;
        var footprint = new Vector2[] { new(-volHalfX, -Half), new(volHalfX, -Half), new(volHalfX, Half), new(-volHalfX, Half) };
        objects.StudioRoom = new InteriorVolume(Key, footprint, baseY - 2f, volMaxY);
        objects.Isolated = Key;
        objects.Staged = placed;

        // Configure studio lighting: wide downward ceiling emitter (so the ceiling receives authentic indirect bounce instead of being blasted
        // at 4 units by an omnidirectional point light), under a clear dark night sky.
        // PlacementId matches only the ceiling emitter panel so the panel never self-shadows while all boxes and walls cast real shadows.
        const float ceilingInner = 115f * MathF.PI / 180f, ceilingOuter = 165f * MathF.PI / 180f;
        var lights = new List<WorldLight>();
        if (mode != "stress")
        {
            lights.Add(new WorldLight(new Vector3(0, baseY + CeilingLampY, 0), new Vector3(1.0f, 0.97f, 0.92f), mode == "asset" ? 1.45f : 1.55f, 260f,
                WorldLightType.Spot, -Vector3.UnitY, ceilingInner, ceilingOuter, 1, WorldLightEffect.None, WorldLightRule.WhenBuildingOn, true, 0,
                $"{Key}:ceiling-lamp", Key, $"{Key}/light-panel"));
        }
        if (mode == "asset")
        {
            lights.Add(new WorldLight(new Vector3(-24f, baseY + 58f, Half - 6f), new Vector3(1.0f, 0.96f, 0.90f), 1.15f, 240f,
                WorldLightType.Point, -Vector3.UnitZ, 0, 0, 1, WorldLightEffect.None, WorldLightRule.WhenBuildingOn, true, 0,
                $"{Key}:front-key", Key, $"{Key}/light-panel"));
            lights.Add(new WorldLight(new Vector3(26f, baseY + 42f, Half - 8f), new Vector3(0.86f, 0.92f, 1.0f), 0.65f, 220f,
                WorldLightType.Point, -Vector3.UnitZ, 0, 0, 1, WorldLightEffect.None, WorldLightRule.WhenBuildingOn, true, 0,
                $"{Key}:front-fill", Key, $"{Key}/light-panel"));
        }

        host.ActiveLamps?.SetRuntime(Key, lights);
        if (mode is "dynamic" or "stress" || (mode == "asset" && host.GameOptions.StudioSpin)) UpdateFrame(host);
        if (host.Gpu.Gi is { } gi) gi.SkipWorld = true;
        if (host.Gpu.Probes is { } probes) probes.InteriorGain = 1.0f;
        if (host.Gpu.FogVolumes is { } fog) fog.HidePlaced = true;
        ApplyLookPreset(host);
        host.AgentChannel.InterfaceHidden = true;

        float targetY = mode == "stress" ? baseY + (StressRows - 1) * StressStep * 0.5f + CameraTargetY : baseY + CameraTargetY;
        host.Camera.Target = new Vector3(0, targetY, 0);
        Console.WriteLine($"studio    graphics studio '{mode}' ready at Y={baseY:0.##} ({placed.Count} static, {s_movingMeshes?.Count ?? 0} moving)");
    }

    /// <summary>
    /// Applies <c>--look-preset</c> (by preset name in <see cref="Settings.LookPresets.LookFolder"/> or JSON file path) to the live sky and post
    /// options when requested.
    /// </summary>
    internal static void ApplyLookPreset(GameHost host)
    {
        if (host.GameOptions.LookPreset is not { Length: > 0 } name) return;

        string path = File.Exists(name)
            ? name
            : DataFolder.Folder(Settings.LookPresets.LookFolder, global::Meitou.Settings.LookPresetFile.FileName(name));
        if (!File.Exists(path) || global::Meitou.Settings.LookPresetFile.Read(File.ReadAllText(path)) is not { } preset)
        {
            Console.Error.WriteLine($"studio    look preset '{name}' not found at {path}");
            return;
        }

        var sliders = new List<Slider>();
        WorldFrame.AddSkySliders(sliders, host.Gpu.Sky, host.WorldOptions);
        if (host.Gpu.Post is { } post) WorldFrame.AddLookSliders(sliders, post.Options);
        int applied = 0;
        foreach (var (key, value) in preset.Values)
        {
            if (sliders.FirstOrDefault(s => s.Label == key) is not { } slider) continue;

            slider.Set(Math.Clamp(value, slider.Min, slider.Max));
            applied++;
        }
        Console.WriteLine($"studio    look preset '{preset.Name}' applied ({applied} settings from {path})");
    }

    /// <summary>
    /// Places the free camera looking straight into the open +Z front of the Cornell Box (respecting any explicit <c>--yaw</c>, <c>--pitch</c>
    /// or <c>--distance</c> overrides) so strategy-camera ground clamping does not pull the view down to the floor.
    /// </summary>
    public static void PlaceCamera(GameHost host)
    {
        bool stress = host.GameOptions.GraphicsStudio == "stress";
        float defaultDist = stress ? StressCameraDistance : CameraDistance;
        Vector3 offset = stress ? new Vector3(0, (StressRows - 1) * StressStep * 0.5f, 0) : Vector3.Zero;
        SetCameraPose(host, host.WorldOptions.Yaw ?? 0f, host.WorldOptions.Pitch ?? 0f, host.WorldOptions.Distance ?? defaultDist, offset);
    }

    /// <summary>
    /// Positions the studio's free camera at spherical <paramref name="yawDeg"/> / <paramref name="pitchDeg"/> / <paramref name="distance"/>
    /// around the studio anchor plus <paramref name="targetOffset"/>.
    /// </summary>
    public static void SetCameraPose(GameHost host, float yawDeg, float pitchDeg, float distance, Vector3 targetOffset)
    {
        var target = s_origin + new Vector3(0, CameraTargetY, 0) + targetOffset;
        float yaw = yawDeg * MathF.PI / 180f;
        float pitch = pitchDeg * MathF.PI / 180f;
        float cp = MathF.Cos(pitch);
        var offset = new Vector3(MathF.Sin(yaw) * cp, MathF.Sin(pitch), MathF.Cos(yaw) * cp) * distance;
        var eye = target + offset;
        var forward = Vector3.Normalize(target - eye);
        float freePitch = MathF.Asin(Math.Clamp(-forward.Y, -0.999f, 0.999f));
        var state = new Host.Cameras.CameraState(eye, forward, Vector3.UnitY, target, yaw, freePitch, distance, IsFree: true);
        host.Session.Camera.TakeOver(state, strategy: false);
        host.CameraSync.SendFocus();
        host.CameraSync.ApplyCamera(host.Session.Camera.Current);
        host.CameraSync.SendView();
    }

    /// <summary>
    /// Choreographs a 12-second camera sweep inside the <c>dynamic</c> studio (slow pan, fast rotation across the ceiling cut, fast dolly zoom
    /// across the colour flip, and smooth return) to stress GI temporal stability, disocclusion and cell-level transitions.
    /// </summary>
    public static void ApplyDynamicCamera(GameHost host, double timeSeconds)
    {
        float t = (float)(((timeSeconds % DynamicCycleSeconds) + DynamicCycleSeconds) % DynamicCycleSeconds);
        float yaw, pitch, distance;
        Vector3 pan;
        bool stress = host.GameOptions.GraphicsStudio == "stress";
        float baseDist = stress ? StressCameraDistance : CameraDistance;
        float distScale = baseDist / CameraDistance;
        float yLift = stress ? (StressRows - 1) * StressStep * 0.5f : 0f;
        if (t < 3.0f)
        {
            // Phase 0 (0..3s): slow pan and gentle orbit to inspect slow-motion shimmering.
            float u = t / 3.0f;
            float s = u * u * (3f - 2f * u);
            yaw = -12f + 24f * s;
            pitch = -2f + 6f * s;
            distance = baseDist;
            pan = new Vector3((-6f + 12f * s) * distScale, yLift, 0f);
        }
        else if (t < 6.0f)
        {
            // Phase 1 (3..6s): fast whip rotation across the sudden ceiling OFF cut.
            float u = (t - 3.0f) / 3.0f;
            yaw = 12f - 40f * MathF.Sin(u * MathF.PI * 0.5f) + 18f * MathF.Sin(u * MathF.PI * 2.0f);
            pitch = 4f - 12f * MathF.Sin(u * MathF.PI);
            distance = baseDist - 15f * distScale * MathF.Sin(u * MathF.PI);
            pan = new Vector3((6f - 14f * u) * distScale, yLift - 4f * distScale * MathF.Sin(u * MathF.PI), 0f);
        }
        else if (t < 9.0f)
        {
            // Phase 2 (6..9s): fast dolly zoom-in and sweep across the cyan/magenta colour flip (cellLevel transitions).
            float u = (t - 6.0f) / 3.0f;
            yaw = -28f + 54f * u;
            pitch = 4f - 8f * MathF.Cos(u * MathF.PI);
            distance = baseDist - 52f * distScale * MathF.Sin(u * MathF.PI);
            pan = new Vector3((-8f + 14f * u) * distScale, yLift + 3f * distScale * MathF.Sin(u * MathF.PI),
                -8f * distScale * MathF.Sin(u * MathF.PI));
        }
        else
        {
            // Phase 3 (9..12s): smooth return to centre and settle during the bright white flash.
            float u = (t - 9.0f) / 3.0f;
            float s = u * u * (3f - 2f * u);
            yaw = 26f * (1f - s);
            pitch = 12f * (1f - s);
            distance = baseDist;
            pan = new Vector3(6f * distScale * (1f - s), yLift, 0f);
        }
        SetCameraPose(host, yaw, pitch, distance, pan);
    }

    /// <summary>
    /// Registers the solid Cornell Box diffuse and vanilla emissive-normal textures in <paramref name="tex"/>.
    /// </summary>
    static void RegisterBaseTextures(WorldTextureCache tex)
    {
        tex.RegisterSolid($"{Key}/red", 215, 32, 24, 12);
        tex.RegisterSolid($"{Key}/green", 28, 198, 42, 12);
        tex.RegisterSolid($"{Key}/white", 220, 220, 220, 12);
        tex.RegisterSolid($"{Key}/emitter-albedo", 255, 252, 244, 12);
        tex.RegisterSolid($"{Key}/emitter-normal", 128, 128, 255, 0);
        tex.RegisterSolid($"{Key}/pbr-ao-dark-mask", 0, 0, 0, 48);
        tex.RegisterSolid($"{Key}/pbr-orm-ao-dark", 48, 243, 0, 255);
        tex.RegisterSolid($"{Key}/pbr-orm-charcoal", 28, 30, 34, 255);
        tex.RegisterSolid($"{Key}/pbr-orm-matte", 255, 220, 0, 255);
        tex.RegisterSolid($"{Key}/pbr-rgb-emissive", 255, 118, 24, 255);
        tex.RegisterSolid($"{Key}/pbr-emissive-mask", 0, 140, 0, 255);
        tex.RegisterSolid($"{Key}/pedestal", 92, 92, 96, 36);
        tex.RegisterSolid($"{Key}/cyan", 20, 215, 240, 12);
        tex.RegisterSolid($"{Key}/orange", 238, 122, 24, 12);
        tex.RegisterSolid($"{Key}/blue", 34, 96, 232, 12);
        tex.RegisterSolid($"{Key}/magenta", 222, 36, 178, 12);
        tex.RegisterSolid($"{Key}/yellow", 232, 206, 34, 12);
        tex.RegisterSolid($"{Key}/purple", 132, 46, 218, 12);
        tex.RegisterSolid($"{Key}/teal", 22, 184, 152, 12);
        tex.RegisterSolid($"{Key}/lamp-orb", 255, 210, 120, 12);
    }

    /// <summary>
    /// Registers the procedural unit cube and UV sphere meshes in <paramref name="meshes"/>.
    /// </summary>
    static void RegisterBaseMeshes(ObjectMeshCache meshes)
    {
        meshes.RegisterSynthetic($"{Key}/cube", BuildUnitCube());
        meshes.RegisterSynthetic($"{Key}/sphere", BuildUnitSphere(32, 20));
        meshes.RegisterSynthetic($"{Key}/cylinder", BuildUnitCylinder(48));
    }

    #endregion

    #region Scenes

    /// <summary>
    /// Builds the 5 closed slabs (floor, ceiling, back, red left, green right) and the emissive ceiling light fixture.
    /// </summary>
    static void BuildCornellRoom(List<PlacedMesh> placed, List<Matrix4x4> transforms, Dictionary<string, SurfaceMaterial> materials,
        GameRecord synthetic, float baseY, bool includeLightPanel = true) =>
        BuildCornellRoomAt(placed, transforms, materials, synthetic, new Vector3(0, baseY, 0), Key,
            MatteMaterial("Cornell Red", $"{Key}/red"), MatteMaterial("Cornell Green", $"{Key}/green"), includeLightPanel,
            includePlinth: true);

    /// <summary>
    /// Builds one Cornell Box room (5 thick interior slabs, disjoint exterior shell, optional plinth and ceiling emitter) centred horizontally at
    /// <paramref name="origin"/> with its floor at <c>origin.Y</c>.
    /// </summary>
    static void BuildCornellRoomAt(List<PlacedMesh> placed, List<Matrix4x4> transforms, Dictionary<string, SurfaceMaterial> materials,
        GameRecord synthetic, Vector3 origin, string prefix, SurfaceMaterial leftMat, SurfaceMaterial rightMat, bool includeLightPanel,
        bool includePlinth)
    {
        float outer = RoomSize + WallThickness * 2f;
        var white = MatteMaterial("Cornell White", $"{Key}/white");
        var emitter = EmissiveMaterial("Cornell Ceiling Light", $"{Key}/emitter-albedo");

        float outerHalf = Half + WallThickness;
        float roomDepth = RoomSize + WallThickness;
        float roomMidZ = -WallThickness * 0.5f;
        AddBox(placed, transforms, materials, synthetic, $"{prefix}/floor",
            origin + new Vector3(0, -WallThickness * 0.5f, roomMidZ), new Vector3(outer, WallThickness, roomDepth), 0, white);
        AddBox(placed, transforms, materials, synthetic, $"{prefix}/ceiling",
            origin + new Vector3(0, RoomSize + WallThickness * 0.5f, roomMidZ), new Vector3(outer, WallThickness, roomDepth), 0, white);
        AddBox(placed, transforms, materials, synthetic, $"{prefix}/back",
            origin + new Vector3(0, Half, -Half - WallThickness * 0.5f), new Vector3(outer, RoomSize, WallThickness), 0, white);
        AddBox(placed, transforms, materials, synthetic, $"{prefix}/left",
            origin + new Vector3(-Half - WallThickness * 0.5f, Half, 0), new Vector3(WallThickness, RoomSize, RoomSize), 0, leftMat);
        AddBox(placed, transforms, materials, synthetic, $"{prefix}/right",
            origin + new Vector3(Half + WallThickness * 0.5f, Half, 0), new Vector3(WallThickness, RoomSize, RoomSize), 0, rightMat);

        // Exterior neutral casing (Interior = false): strictly disjoint box-joint slabs around all five closed sides and flush at z = +Half so
        // outdoor faces never sample the indoor room probes and no two faces are coplanar (zero Z-fighting or corner slits).
        var shell = MatteMaterial("Cornell Exterior Shell", $"{Key}/pedestal");
        const float casing = 2f;
        float shellW = outer + casing * 2f;
        float innerH = RoomSize + WallThickness * 2f;
        float shellH = innerH + casing * 2f;
        AddBox(placed, transforms, materials, synthetic, $"{prefix}/shell-left",
            origin + new Vector3(-outerHalf - casing * 0.5f, Half, roomMidZ), new Vector3(casing, innerH, roomDepth), 0, shell,
            interior: false);
        AddBox(placed, transforms, materials, synthetic, $"{prefix}/shell-right",
            origin + new Vector3(outerHalf + casing * 0.5f, Half, roomMidZ), new Vector3(casing, innerH, roomDepth), 0, shell,
            interior: false);
        AddBox(placed, transforms, materials, synthetic, $"{prefix}/shell-top",
            origin + new Vector3(0, RoomSize + WallThickness + casing * 0.5f, roomMidZ), new Vector3(shellW, casing, roomDepth), 0, shell,
            interior: false);
        AddBox(placed, transforms, materials, synthetic, $"{prefix}/shell-bottom",
            origin + new Vector3(0, -WallThickness - casing * 0.5f, roomMidZ), new Vector3(shellW, casing, roomDepth), 0, shell,
            interior: false);
        AddBox(placed, transforms, materials, synthetic, $"{prefix}/shell-back",
            origin + new Vector3(0, Half, -outerHalf - casing * 0.5f), new Vector3(shellW, shellH, casing), 0, shell,
            interior: false);

        if (includePlinth)
        {
            float plinthTopY = origin.Y - WallThickness - casing;
            float plinthBotY = origin.Y - FloorLift - 4f;
            float plinthH = plinthTopY - plinthBotY;
            if (plinthH > 0.5f)
            {
                float plinthDepth = roomDepth - 2f;
                float plinthMidZ = Half - 1f - plinthDepth * 0.5f;
                AddBox(placed, transforms, materials, synthetic, $"{prefix}/shell-plinth",
                    new Vector3(origin.X, (plinthTopY + plinthBotY) * 0.5f, origin.Z + plinthMidZ),
                    new Vector3(outer - 2f, plinthH, plinthDepth), 0, shell, interior: false);
            }
        }

        if (includeLightPanel)
        {
            AddBox(placed, transforms, materials, synthetic, $"{prefix}/light-panel",
                origin + new Vector3(0, RoomSize - 0.35f, 0), new Vector3(28f, 0.7f, 28f), 0, emitter);
        }
    }

    /// <summary>
    /// Places the classic tall and short matte white boxes inside the Cornell Box.
    /// </summary>
    static void BuildCornellBoxes(List<PlacedMesh> placed, List<Matrix4x4> transforms, Dictionary<string, SurfaceMaterial> materials,
        GameRecord synthetic, float baseY)
    {
        var white = MatteMaterial("Cornell Box", $"{Key}/white");
        AddBox(placed, transforms, materials, synthetic, $"{Key}/tall-box",
            new Vector3(-16.5f, baseY + 28f, -14f), new Vector3(28f, 56f, 28f), 18f * MathF.PI / 180f, white);
        AddBox(placed, transforms, materials, synthetic, $"{Key}/short-box",
            new Vector3(17.5f, baseY + 14f, 13f), new Vector3(28f, 28f, 28f), -18f * MathF.PI / 180f, white);
    }

    /// <summary>
    /// Builds the dynamic GI stress-test scene (<c>--graphics-studio dynamic</c>): static matte white reference pillars paired with a sweeping
    /// overhead occluder, a sliding cyan colour-bounce baffle, an orbiting sphere and a visible moving light orb driven by <see cref="UpdateFrame"/>.
    /// </summary>
    static void BuildDynamicShowcase(List<PlacedMesh> placed, List<Matrix4x4> transforms, Dictionary<string, SurfaceMaterial> materials,
        GameRecord synthetic, float baseY)
    {
        var white = MatteMaterial("Dynamic White", $"{Key}/white");
        var cyan = MatteMaterial("Dynamic Cyan Baffle", $"{Key}/cyan");
        var lampOrb = EmissiveMaterial("Dynamic Moving Light Orb", $"{Key}/lamp-orb");

        // Static reference blocks so moving shadows, shifting bounce colours and sudden light cuts read clearly on stationary surfaces.
        AddBox(placed, transforms, materials, synthetic, $"{Key}/center-pedestal",
            new Vector3(0, baseY + 11f, -6f), new Vector3(26f, 22f, 26f), 0f, white);
        AddBox(placed, transforms, materials, synthetic, $"{Key}/back-pillar",
            new Vector3(-33f, baseY + 26f, -31f), new Vector3(18f, 52f, 18f), 14f * MathF.PI / 180f, white);

        // Moving meshes: updated in place every frame via WorldObjectRenderer.Moving so motion vectors, TLAS transforms and GI mover spheres stay live.
        var moving = new List<PlacedMesh>();
        void AddMoving(string meshPath, string id, SurfaceMaterial mat)
        {
            materials[id] = mat;
            moving.Add(new PlacedMesh(meshPath, Matrix4x4.Identity, synthetic, synthetic, id, PlacedKind.BuildingPart)
            {
                Interior = true,
                ParentPlacementId = Key,
                Moving = true,
            });
        }

        var ceilingPanel = EmissiveMaterial("Dynamic Ceiling Light Panel", $"{Key}/emitter-albedo");

        AddMoving($"{Key}/cube", $"{Key}/moving-blocker", white);
        AddMoving($"{Key}/cube", $"{Key}/moving-baffle", cyan);
        AddMoving($"{Key}/sphere", $"{Key}/moving-orb", white);
        AddMoving($"{Key}/sphere", $"{Key}/moving-lamp-orb", lampOrb);
        AddMoving($"{Key}/cube", $"{Key}/light-panel", ceilingPanel);
        s_movingMeshes = moving;
        const float ceilingInner = 115f * MathF.PI / 180f, ceilingOuter = 165f * MathF.PI / 180f;
        s_phaseCeilingLamps =
        [
            new WorldLight(new Vector3(0, baseY + CeilingLampY, 0), new Vector3(1.0f, 0.97f, 0.92f), 1.35f, 260f,
                WorldLightType.Spot, -Vector3.UnitY, ceilingInner, ceilingOuter, 1, WorldLightEffect.None, WorldLightRule.WhenBuildingOn, true, 0,
                $"{Key}:ceiling-lamp", Key, $"{Key}/light-panel"),
            null,
            new WorldLight(new Vector3(0, baseY + CeilingLampY, 0), new Vector3(0.22f, 0.86f, 1.0f), 1.50f, 260f,
                WorldLightType.Spot, -Vector3.UnitY, ceilingInner, ceilingOuter, 1, WorldLightEffect.None, WorldLightRule.WhenBuildingOn, true, 0,
                $"{Key}:ceiling-lamp", Key, $"{Key}/light-panel"),
            new WorldLight(new Vector3(0, baseY + CeilingLampY, 0), new Vector3(1.0f, 0.98f, 0.95f), 1.85f, 260f,
                WorldLightType.Spot, -Vector3.UnitY, ceilingInner, ceilingOuter, 1, WorldLightEffect.None, WorldLightRule.WhenBuildingOn, true, 0,
                $"{Key}:ceiling-lamp", Key, $"{Key}/light-panel"),
        ];
        s_lastDynamicPhase = -1;
    }

    /// <summary>
    /// Builds the multi-room GI &amp; lamp-shadow stress showcase (<c>--graphics-studio stress</c>): a 4×3 grid of 12 duplicated Cornell Boxes with
    /// distinct contrasting wall colours per room (exposing any cross-room light leak), static interior geometry, 16 moving occluders/orbs/baffles,
    /// 12 phase-switching ceiling spotlights and 6 orbiting moving point lights.
    /// </summary>
    static void BuildStressShowcase(List<PlacedMesh> placed, List<Matrix4x4> transforms, Dictionary<string, SurfaceMaterial> materials,
        GameRecord synthetic, float baseY)
    {
        var white = MatteMaterial("Stress White", $"{Key}/white");
        (string Left, string Right)[] palettes =
        [
            ($"{Key}/red", $"{Key}/green"),
            ($"{Key}/blue", $"{Key}/orange"),
            ($"{Key}/magenta", $"{Key}/cyan"),
            ($"{Key}/purple", $"{Key}/yellow"),
            ($"{Key}/red", $"{Key}/teal"),
            ($"{Key}/orange", $"{Key}/green"),
        ];
        var ceilingPanel = EmissiveMaterial("Stress Ceiling Panel", $"{Key}/emitter-albedo");
        var lampOrb = EmissiveMaterial("Stress Moving Light Orb", $"{Key}/lamp-orb");
        var cyan = MatteMaterial("Stress Cyan Baffle", $"{Key}/cyan");

        int roomCount = StressCols * StressRows;
        var origins = new Vector3[roomCount];
        var ceilingLamps = new WorldLight[roomCount];
        var moving = new List<PlacedMesh>();
        void AddMoving(string meshPath, string id, SurfaceMaterial mat)
        {
            materials[id] = mat;
            moving.Add(new PlacedMesh(meshPath, Matrix4x4.Identity, synthetic, synthetic, id, PlacedKind.BuildingPart)
            {
                Interior = true,
                ParentPlacementId = Key,
                Moving = true,
            });
        }

        const float ceilingInner = 115f * MathF.PI / 180f, ceilingOuter = 165f * MathF.PI / 180f;
        for (int row = 0; row < StressRows; row++)
        {
            for (int col = 0; col < StressCols; col++)
            {
                int idx = row * StressCols + col;
                float cx = (col - (StressCols - 1) * 0.5f) * StressStep;
                float cy = baseY + row * StressStep;
                var origin = new Vector3(cx, cy, 0);
                origins[idx] = origin;

                var pal = palettes[idx % palettes.Length];
                string prefix = $"{Key}/r{idx}";
                BuildCornellRoomAt(placed, transforms, materials, synthetic, origin, prefix,
                    MatteMaterial($"Stress Left {idx}", pal.Left), MatteMaterial($"Stress Right {idx}", pal.Right),
                    includeLightPanel: false, includePlinth: row == 0);

                // Varied static boxes & pillars in the rear half of every room so moving orbs, lamps and sliding baffles have unobstructed paths.
                float yawA = (14f + idx * 9f) * MathF.PI / 180f;
                float yawB = (-18f - idx * 7f) * MathF.PI / 180f;
                AddBox(placed, transforms, materials, synthetic, $"{prefix}/tall",
                    origin + new Vector3(-25f, 22f, -22f), new Vector3(20f, 44f, 20f), yawA, white);
                AddBox(placed, transforms, materials, synthetic, $"{prefix}/short",
                    origin + new Vector3(22f, 12f, -18f), new Vector3(24f, 24f, 24f), yawB, white);

                // Moving ceiling emitter panel per room (12) so rooms that snap OFF hide their emitter cleanly.
                AddMoving($"{Key}/cube", $"{prefix}/light-panel", ceilingPanel);

                // Moving orb or baffle in the first 10 rooms + 6 moving lamp orbs = 16 moving gameplay meshes + 12 panels.
                if (idx < 6)
                {
                    AddMoving($"{Key}/sphere", $"{prefix}/orb", white);
                    AddMoving($"{Key}/sphere", $"{prefix}/lamp-orb", lampOrb);
                }
                else
                {
                    AddMoving($"{Key}/cube", $"{prefix}/baffle", cyan);
                }

                Vector3 tint = (idx % 4) switch
                {
                    0 => new Vector3(1.0f, 0.96f, 0.90f),
                    1 => new Vector3(0.84f, 0.95f, 1.0f),
                    2 => new Vector3(1.0f, 0.88f, 0.72f),
                    _ => new Vector3(0.95f, 0.90f, 1.0f),
                };
                ceilingLamps[idx] = new WorldLight(origin + new Vector3(0, CeilingLampY, 0), tint, 1.50f, 220f,
                    WorldLightType.Spot, -Vector3.UnitY, ceilingInner, ceilingOuter, 1, WorldLightEffect.None, WorldLightRule.WhenBuildingOn,
                    true, 0, $"{Key}:r{idx}:ceiling", Key, $"{prefix}/light-panel");
            }
        }

        s_stressRoomOrigins = origins;
        s_stressCeilingLamps = ceilingLamps;
        s_movingMeshes = moving;
    }

    /// <summary>
    /// Advances the <c>stress</c> 12-room showcase by one frame: animates moving orbs/baffles in every room, toggles a rolling set of rooms OFF so
    /// dark rooms sit directly beside bright rooms, and orbits 6 coloured moving point lights across the lower and middle floors.
    /// </summary>
    static void UpdateStressFrame(GameHost host, WorldObjectRenderer objects)
    {
        if (s_stressRoomOrigins is not { } origins || s_stressCeilingLamps is not { } ceilingLamps || s_movingMeshes is null) return;

        double t = OverrideTime ?? host.GameOptions.StudioTime ?? Clock.Elapsed.TotalSeconds;
        double cycle = ((t % DynamicCycleSeconds) + DynamicCycleSeconds) % DynamicCycleSeconds;
        int phase = (int)(cycle / 3.0);
        float ft = (float)t;

        MovingTransforms.Clear();
        var activeCeiling = phase != s_lastDynamicPhase ? new List<WorldLight>(origins.Length) : null;
        var movingLights = new List<WorldLight>(6);

        for (int idx = 0; idx < origins.Length; idx++)
        {
            var origin = origins[idx];
            // Keep 1 room per row completely dark each phase (rotating with phase) so bright neighbours directly border dark rooms.
            bool ceilingOn = ((idx + phase) & 3) != 1;
            if (activeCeiling is not null && ceilingOn) activeCeiling.Add(ceilingLamps[idx]);

            var panelXf = ceilingOn
                ? Matrix4x4.CreateScale(28f, 0.7f, 28f) * Matrix4x4.CreateTranslation(origin + new Vector3(0, RoomSize - 0.35f, 0))
                : Matrix4x4.CreateScale(0f) * Matrix4x4.CreateTranslation(origin + new Vector3(0, -300f, 0));
            MovingTransforms.Add(panelXf);

            float ph = idx * 0.95f;
            if (idx < 6)
            {
                // Keep orb (Y in [56, 72], r=7.5 -> bottom 48.5) strictly above static tall/short tops (<= 44) and moving lamp (Y in [29, 43], r=3 -> top 46).
                var orbPos = origin + new Vector3(20f * MathF.Cos(ft * 1.25f + ph), 64f + 8f * MathF.Sin(ft * 1.7f + ph),
                    18f * MathF.Sin(ft * 1.25f + ph));
                MovingTransforms.Add(Matrix4x4.CreateScale(7.5f) * Matrix4x4.CreateTranslation(orbPos));

                var lampPos = origin + new Vector3(22f * MathF.Sin(ft * 1.1f + ph), 36f + 7f * MathF.Cos(ft * 0.85f + ph),
                    18f + 14f * MathF.Cos(ft * 1.1f + ph));
                MovingTransforms.Add(Matrix4x4.CreateScale(3.0f) * Matrix4x4.CreateTranslation(lampPos));

                Vector3 color = ((idx + phase) % 4) switch
                {
                    0 => new Vector3(1.0f, 0.62f, 0.22f),
                    1 => new Vector3(0.25f, 0.85f, 1.0f),
                    2 => new Vector3(1.0f, 0.25f, 0.55f),
                    _ => new Vector3(0.40f, 1.0f, 0.45f),
                };
                movingLights.Add(new WorldLight(lampPos, color, ceilingOn ? 1.25f : 1.85f, 200f,
                    WorldLightType.Point, -Vector3.UnitY, 0, 0, 1, WorldLightEffect.None, WorldLightRule.WhenBuildingOn, true, 0,
                    $"{Key}:r{idx}:moving-lamp", Key, $"{Key}/r{idx}/lamp-orb"));
            }
            else
            {
                // Sweep baffle cleanly across the front half (Z in [7, 41], X in [-31, 31]), strictly clear of the rear boxes (Z <= -1).
                float bx = 24f * MathF.Sin(ft * 0.9f + ph);
                float bz = 24f + 5f * MathF.Cos(ft * 0.9f + ph);
                var baffleXf = Matrix4x4.CreateScale(5f, 38f, 24f) * Matrix4x4.CreateRotationY(0.35f * MathF.Sin(ft * 0.7f + ph))
                    * Matrix4x4.CreateTranslation(origin + new Vector3(bx, 19f, bz));
                MovingTransforms.Add(baffleXf);
            }
        }

        objects.Moving.Set(Key, s_movingMeshes, MovingTransforms);
        if (activeCeiling is not null)
        {
            s_lastDynamicPhase = phase;
            host.ActiveLamps?.SetRuntime(Key, activeCeiling);
        }
        host.Gpu.PhotoLights = movingLights;
    }

    /// <summary>
    /// Advances the <c>dynamic</c> or <c>stress</c> GI showcase by one frame: updates moving occluders/baffles/orbs and switches/orbits the room's
    /// lights across the 4-phase 12-second stress-test cycle.
    /// </summary>
    public static void UpdateFrame(GameHost host)
    {
        if (host.ActiveObjects is not { } objects) return;
        if (host.GameOptions.GraphicsStudio == "stress")
        {
            UpdateStressFrame(host, objects);
            return;
        }
        if (host.GameOptions.GraphicsStudio == "asset" && s_turntableParts is not null && s_movingMeshes is not null)
        {
            UpdateTurntableFrame(host, objects);
            return;
        }
        if (host.GameOptions.GraphicsStudio != "dynamic" || s_movingMeshes is null) return;

        double t = OverrideTime ?? host.GameOptions.StudioTime ?? Clock.Elapsed.TotalSeconds;
        double cycle = ((t % DynamicCycleSeconds) + DynamicCycleSeconds) % DynamicCycleSeconds;
        int phase = (int)(cycle / 3.0);
        float ft = (float)t;
        float baseY = s_baseY;

        // 1. Overhead light-blocker slab sweeping across the room under the ceiling light.
        float blockerX = 28f * MathF.Sin(ft * 1.15f);
        float blockerTilt = 0.25f * MathF.Cos(ft * 1.15f);
        var blockerXf = Matrix4x4.CreateScale(26f, 5f, 22f) * Matrix4x4.CreateRotationZ(blockerTilt)
            * Matrix4x4.CreateTranslation(blockerX, baseY + 72f, -4f);

        // 2. Sliding vivid cyan colour-bounce baffle moving smoothly along the right side (kept clear of the orbiting sphere).
        float baffleX = 31f + 9f * MathF.Sin(ft * 0.85f);
        float baffleZ = 10f * MathF.Cos(ft * 0.85f);
        var baffleXf = Matrix4x4.CreateScale(5f, 40f, 26f) * Matrix4x4.CreateRotationY(-0.35f * MathF.Sin(ft * 0.6f))
            * Matrix4x4.CreateTranslation(baffleX, baseY + 20f, baffleZ);

        // 3. Orbiting matte white reference sphere catching live red/green/cyan indirect bounces above the pedestal.
        var orbPos = new Vector3(17f * MathF.Cos(ft * 1.4f), baseY + 51f + 5f * MathF.Sin(ft * 2.1f), 16f * MathF.Sin(ft * 1.4f));
        var orbXf = Matrix4x4.CreateScale(7.5f) * Matrix4x4.CreateTranslation(orbPos);

        // 4. Orbiting moving point light + visible emitter orb (kept clear of static pillars and the moving sphere).
        var lampPos = new Vector3(28f * MathF.Sin(ft * 1.25f + 0.8f), baseY + 36f + 12f * MathF.Cos(ft * 0.9f), 22f * MathF.Cos(ft * 1.25f + 0.8f));
        var lampOrbXf = Matrix4x4.CreateScale(3.2f) * Matrix4x4.CreateTranslation(lampPos);

        // 4-phase sudden light changes (3 s each): exposes GI ghosting, hysteresis lag and colour-bleed recovery.
        (bool ceilingOn, Vector3 moverColor, float moverPower) = phase switch
        {
            0 => (true, new Vector3(1.0f, 0.64f, 0.22f), 1.35f),
            1 => (false, new Vector3(1.0f, 0.56f, 0.16f), 1.95f),
            2 => (true, new Vector3(1.0f, 0.22f, 0.48f), 1.65f),
            _ => (true, new Vector3(0.35f, 1.0f, 0.45f), 1.15f),
        };

        // Hide the emissive ceiling panel cleanly underground at zero scale while the ceiling lamp is snapped OFF (never floating above the roof).
        var panelXf = ceilingOn
            ? Matrix4x4.CreateScale(28f, 0.7f, 28f) * Matrix4x4.CreateTranslation(0, baseY + RoomSize - 0.35f, 0)
            : Matrix4x4.CreateScale(0f) * Matrix4x4.CreateTranslation(0, baseY - 200f, 0);

        MovingTransforms.Clear();
        MovingTransforms.Add(blockerXf);
        MovingTransforms.Add(baffleXf);
        MovingTransforms.Add(orbXf);
        MovingTransforms.Add(lampOrbXf);
        MovingTransforms.Add(panelXf);
        objects.Moving.Set(Key, s_movingMeshes, MovingTransforms);

        if (phase != s_lastDynamicPhase && s_phaseCeilingLamps is not null)
        {
            s_lastDynamicPhase = phase;
            WorldLight? ceiling = s_phaseCeilingLamps[Math.Clamp(phase, 0, s_phaseCeilingLamps.Length - 1)];
            host.ActiveLamps?.SetRuntime(Key, ceiling is null ? [] : [ceiling]);
        }

        // Moving lamp rides in Gpu.PhotoLights -> WorldLamps.Moving so LampTiles traces its full shadow tile fresh every frame.
        host.Gpu.PhotoLights =
        [
            new WorldLight(lampPos, moverColor, moverPower, 220f,
                WorldLightType.Point, -Vector3.UnitY, 0, 0, 1, WorldLightEffect.None, WorldLightRule.WhenBuildingOn, true, 0,
                $"{Key}:moving-lamp", Key, $"{Key}/moving-lamp-orb"),
        ];
    }

    /// <summary>
    /// Places a 5×2 standard ORM PBR calibration sphere grid (dielectric vs metal across roughness 0.95..0.04 with opaque diffuse alpha) plus
    /// coexisting ORM AO, ORM + RGB emissive, and MEWA emissive reference blocks inside the Cornell Box.
    /// </summary>
    static void BuildPbrSpheres(List<PlacedMesh> placed, List<Matrix4x4> transforms, Dictionary<string, SurfaceMaterial> materials,
        WorldTextureCache tex, GameRecord synthetic, float baseY)
    {
        float[] glossSteps = [0.05f, 0.28f, 0.52f, 0.76f, 0.96f];
        const float radius = 6.2f;
        tex.RegisterSolid($"{Key}/pbr-orm-albedo-dielectric", 212, 212, 212, 255);
        tex.RegisterSolid($"{Key}/pbr-orm-albedo-metal", 224, 214, 198, 255);
        for (int row = 0; row < 2; row++)
        {
            bool metal = row == 1;
            float y = baseY + (metal ? 32f : 60f);
            byte metalByte = metal ? (byte)255 : (byte)0;
            string diffName = metal ? $"{Key}/pbr-orm-albedo-metal" : $"{Key}/pbr-orm-albedo-dielectric";

            for (int col = 0; col < glossSteps.Length; col++)
            {
                float x = (col - 2) * 16.5f;
                byte roughByte = (byte)Math.Clamp((int)MathF.Round((1f - glossSteps[col]) * 255f), 0, 255);
                string ormName = $"{Key}/pbr-orm-r{row}-c{col}";
                tex.RegisterSolid(ormName, 255, roughByte, metalByte, 255);

                var mat = new SurfaceMaterial
                {
                    Description = $"ORM Sphere {(metal ? "Metal" : "Dielectric")} r={1f - glossSteps[col]:0.00}",
                    Diffuse = diffName,
                    Metal = ormName,
                    PbrChannels = PbrChannels.Orm,
                    SpecularMult = 1f,
                };
                AddPart(placed, transforms, materials, synthetic, $"{Key}/sphere", $"{Key}/sphere-r{row}-c{col}",
                    Matrix4x4.CreateScale(radius) * Matrix4x4.CreateTranslation(x, y, -4f), mat);
            }
        }

        // Floor reference blocks: AO 1.0 baseline, ORM + separate RGB emissive (orange glow on charcoal), MEWA emissive (G=0.55 cyan), ORM AO 0.19.
        AddBox(placed, transforms, materials, synthetic, $"{Key}/ao-full",
            new Vector3(-30f, baseY + 6f, 18f), new Vector3(11f, 11f, 11f), 14f * MathF.PI / 180f,
            MatteMaterial("AO 1.0", $"{Key}/white"));
        AddBox(placed, transforms, materials, synthetic, $"{Key}/orm-rgb-emissive",
            new Vector3(-10f, baseY + 6f, 18f), new Vector3(11f, 11f, 11f), 6f * MathF.PI / 180f,
            new SurfaceMaterial
            {
                Description = "ORM + RGB Emissive",
                Diffuse = $"{Key}/pbr-orm-charcoal",
                Metal = $"{Key}/pbr-orm-matte",
                EmissiveMap = $"{Key}/pbr-rgb-emissive",
                PbrChannels = PbrChannels.Orm,
                EmissiveMult = 2.5f,
                SpecularMult = 1f,
            });
        AddBox(placed, transforms, materials, synthetic, $"{Key}/pbr-emissive",
            new Vector3(10f, baseY + 6f, 18f), new Vector3(11f, 11f, 11f), -6f * MathF.PI / 180f,
            new SurfaceMaterial
            {
                Description = "MEWA Emissive G=0.55",
                Diffuse = $"{Key}/cyan",
                Metal = $"{Key}/pbr-emissive-mask",
                PbrChannels = PbrChannels.Mewa,
                EmissiveMult = PbrMaterialMode.DefaultEmissiveMult,
                SpecularMult = 1f,
            });
        AddBox(placed, transforms, materials, synthetic, $"{Key}/ao-dark",
            new Vector3(30f, baseY + 6f, 18f), new Vector3(11f, 11f, 11f), -14f * MathF.PI / 180f,
            new SurfaceMaterial
            {
                Description = "ORM AO 0.19",
                Diffuse = $"{Key}/white",
                Metal = $"{Key}/pbr-orm-ao-dark",
                PbrChannels = PbrChannels.Orm,
                SpecularMult = 1f,
            });
    }

    /// <summary>
    /// Loads external or install <c>.mesh</c> files and PBR textures (ORM, RMA or MEWA) from <paramref name="options"/> onto a pedestal or
    /// rotating turntable anchored at <paramref name="anchor"/> (indoor Cornell Box or outdoor world ground).
    /// </summary>
    static void BuildAssetShowcase(GameOptions options, AssetLocator assets, List<PlacedMesh> placed, List<Matrix4x4> transforms,
        Dictionary<string, SurfaceMaterial> materials, GameRecord synthetic, Vector3 anchor, bool interior)
    {
        float baseY = anchor.Y;
        var resolvedMeshes = new List<string>();
        foreach (string raw in options.StudioMeshes)
        {
            string? found = File.Exists(raw) ? raw : assets.Find(raw);
            if (found is not null) resolvedMeshes.Add(found);
        }
        if (resolvedMeshes.Count == 0)
        {
            BuildCornellBoxes(placed, transforms, materials, synthetic, baseY);
            return;
        }

        // Compute combined bounds across all mesh parts so multi-part armour sets (torso + pants + boots) stay aligned and fit the room.
        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        bool skinned = false;
        foreach (string path in resolvedMeshes)
        {
            using var mesh = OgreMeshReader.ReadFile(path, pool: false);
            if (mesh.SkeletonName is not null) skinned = true;
            if (mesh.Bounds is { } b && b.Max.X >= b.Min.X)
            {
                min = Vector3.Min(min, b.Min);
                max = Vector3.Max(max, b.Max);
            }
            else
            {
                var model = Model.Build(mesh, null);
                min = Vector3.Min(min, model.Min);
                max = Vector3.Max(max, model.Max);
            }
        }
        if (min.X > max.X) (min, max) = (Vector3.Zero, Vector3.One);

        var size = max - min;
        float height = MathF.Max(size.Y, 0.1f);
        float maxHoriz = MathF.Max(MathF.Max(size.X, size.Z), 0.1f);
        float scale = MathF.Min(62f / height, (options.StudioCompare ? 38f : 62f) / maxHoriz);
        var centre = new Vector3((min.X + max.X) * 0.5f, min.Y, (min.Z + max.Z) * 0.5f);

        bool explicitLayout = PbrChannels.TryParsePreset(options.StudioLayout, out var parsed);
        PbrChannels channels = explicitLayout
            ? parsed
            : options.StudioOrm is not null
                ? PbrChannels.Orm
                : options.StudioMask is not null
                    ? PbrChannels.Mewa
                    : PbrChannels.None;
        string? maskTex = options.StudioOrm ?? options.StudioMask;
        // Studio meshes render through BuildingLodShaders (cross(n, t) * w); skinned meshes store downward +V mesh binormals (w = -1),
        // opposite of CharacterShaders's worn cross(t, n) * w, so skinned OpenGL green-up armour maps need one Y flip in the studio.
        var studioNormals = skinned ? NormalSpace.DirectX : NormalSpace.OpenGl;
        var pedestalMat = MatteMaterial("Studio Pedestal", interior ? $"{Key}/pedestal" : $"{Key}/pedestal-desert");
        var pbrMat = new SurfaceMaterial
        {
            Description = $"Studio Asset (PBR 0x{channels.Packed:X4})",
            Diffuse = options.StudioDiffuse,
            Normal = options.StudioNormal,
            Metal = maskTex,
            EmissiveMap = options.StudioEmissive,
            PbrChannels = channels,
            ExplicitFcs = explicitLayout || maskTex is not null,
            ExplicitVanilla = explicitLayout && !channels.IsPbr,
            NormalSpace = studioNormals,
            Alpha = options.StudioNormal is not null ? AlphaSource.NormalAlpha : AlphaSource.None,
            AlphaThreshold = options.StudioNormal is not null ? 0.5f : 0f,
            SpecularMult = 1f,
        };
        var vanillaMat = new SurfaceMaterial
        {
            Description = "Studio Asset (Vanilla)",
            Diffuse = options.StudioDiffuse,
            Normal = options.StudioNormal,
            Metal = null,
            PbrChannels = PbrChannels.None,
            ExplicitVanilla = true,
            NormalSpace = studioNormals,
            Alpha = options.StudioNormal is not null ? AlphaSource.NormalAlpha : AlphaSource.None,
            AlphaThreshold = options.StudioNormal is not null ? 0.5f : 0f,
            SpecularMult = 1f,
        };

        List<PlacedMesh>? moving = options.StudioSpin ? [] : null;
        List<TurntablePart>? parts = options.StudioSpin ? [] : null;

        void AddTurntablePart(string meshPath, string id, Matrix4x4 preSpin, float baseYaw, Vector3 origin, SurfaceMaterial mat)
        {
            materials[id] = mat;
            moving!.Add(new PlacedMesh(meshPath, Matrix4x4.Identity, synthetic, synthetic, id, PlacedKind.BuildingPart)
            {
                Interior = interior,
                ParentPlacementId = Key,
                Moving = true,
            });
            parts!.Add(new TurntablePart(preSpin, baseYaw, origin));
        }

        void PlaceFigure(string tag, float x, float yawRad, SurfaceMaterial mat)
        {
            const float pedestalH = 4f;
            float worldX = anchor.X + x, worldZ = anchor.Z;
            if (options.StudioSpin)
            {
                // Two-tier circular turntable plinth (static base collar rooted into the floor/dune + rotating upper platter with the armour).
                float collarH = interior ? 1.4f : 5.4f;
                float collarY = interior ? baseY + 0.7f : baseY + 1.4f - collarH * 0.5f;
                AddPart(placed, transforms, materials, synthetic, $"{Key}/cylinder", $"{Key}/plinth-base-{tag}",
                    Matrix4x4.CreateScale(32f, collarH, 32f) * Matrix4x4.CreateTranslation(worldX, collarY, worldZ), pedestalMat, interior);
                AddTurntablePart($"{Key}/cylinder", $"{Key}/pedestal-{tag}",
                    Matrix4x4.CreateScale(28f, pedestalH - 1.4f, 28f), yawRad,
                    new Vector3(worldX, baseY + 1.4f + (pedestalH - 1.4f) * 0.5f, worldZ), pedestalMat);
                var preSpin = Matrix4x4.CreateTranslation(-centre) * Matrix4x4.CreateScale(scale);
                var origin = new Vector3(worldX, baseY + pedestalH, worldZ);
                for (int i = 0; i < resolvedMeshes.Count; i++)
                    AddTurntablePart(resolvedMeshes[i], $"{Key}/asset-{tag}-{i}", preSpin, yawRad, origin, mat);
                return;
            }

            AddBox(placed, transforms, materials, synthetic, $"{Key}/pedestal-{tag}",
                new Vector3(worldX, baseY + pedestalH * 0.5f, worldZ), new Vector3(26f, pedestalH, 26f), 0, pedestalMat, interior);
            var xf = Matrix4x4.CreateTranslation(-centre) * Matrix4x4.CreateScale(scale) * Matrix4x4.CreateRotationY(yawRad)
                * Matrix4x4.CreateTranslation(worldX, baseY + pedestalH, worldZ);
            for (int i = 0; i < resolvedMeshes.Count; i++)
                AddPart(placed, transforms, materials, synthetic, resolvedMeshes[i], $"{Key}/asset-{tag}-{i}", xf, mat, interior);
        }

        if (options.StudioCompare)
        {
            PlaceFigure("vanilla", -21f, options.StudioSpin ? 0f : 18f * MathF.PI / 180f, vanillaMat);
            PlaceFigure("pbr", 21f, options.StudioSpin ? 0f : -18f * MathF.PI / 180f, pbrMat);
        }
        else
        {
            PlaceFigure("pbr", 0f, options.StudioSpin ? 0f : 15f * MathF.PI / 180f, pbrMat);
        }

        if (options.StudioSpin)
        {
            s_movingMeshes = moving;
            s_turntableParts = parts;
        }
    }

    /// <summary>
    /// Rotates the <c>asset --studio-spin</c> turntable platter and showcase meshes smoothly around Y.
    /// </summary>
    static void UpdateTurntableFrame(GameHost host, WorldObjectRenderer objects)
    {
        if (s_turntableParts is not { } parts || s_movingMeshes is null) return;

        double t = OverrideTime ?? host.GameOptions.StudioTime ?? Clock.Elapsed.TotalSeconds;
        float spin = (float)(t / TurntableCycleSeconds * MathF.Tau);
        MovingTransforms.Clear();
        for (int i = 0; i < parts.Count; i++)
        {
            var p = parts[i];
            MovingTransforms.Add(p.PreSpin * Matrix4x4.CreateRotationY(p.BaseYaw + spin) * Matrix4x4.CreateTranslation(p.Origin));
        }
        objects.Moving.Set(Key, s_movingMeshes, MovingTransforms);
    }

    /// <summary>
    /// Creates a clean matte material backed by <paramref name="diffuseKey"/>.
    /// </summary>
    static SurfaceMaterial MatteMaterial(string description, string diffuseKey) => new()
    {
        Description = description,
        Diffuse = diffuseKey,
        SpecularMult = 0.05f,
    };

    /// <summary>
    /// Creates an emissive material using the game's native normal-alpha emissive mask (<c>emitter-normal</c> alpha = 0).
    /// </summary>
    static SurfaceMaterial EmissiveMaterial(string description, string diffuseKey) => new()
    {
        Description = description,
        Diffuse = diffuseKey,
        Normal = $"{Key}/emitter-normal",
        Emissive = true,
        SpecularMult = 0.05f,
    };

    /// <summary>
    /// Adds a box scaled by <paramref name="size"/>, rotated by <paramref name="yaw"/> about Y, and centred at <paramref name="centre"/>.
    /// </summary>
    static void AddBox(List<PlacedMesh> placed, List<Matrix4x4> transforms, Dictionary<string, SurfaceMaterial> materials,
        GameRecord synthetic, string id, Vector3 centre, Vector3 size, float yaw, SurfaceMaterial material, bool interior = true)
    {
        var xf = Matrix4x4.CreateScale(size) * Matrix4x4.CreateRotationY(yaw) * Matrix4x4.CreateTranslation(centre);
        AddPart(placed, transforms, materials, synthetic, $"{Key}/cube", id, xf, material, interior);
    }

    /// <summary>
    /// Appends one studio placement and registers its explicit material override.
    /// </summary>
    static void AddPart(List<PlacedMesh> placed, List<Matrix4x4> transforms, Dictionary<string, SurfaceMaterial> materials,
        GameRecord synthetic, string meshPath, string id, Matrix4x4 transform, SurfaceMaterial material, bool interior = true)
    {
        materials[id] = material;
        placed.Add(new PlacedMesh(meshPath, transform, synthetic, synthetic, id, PlacedKind.BuildingPart) { Interior = interior, ParentPlacementId = Key });
        transforms.Add(transform);
    }

    #endregion

    #region Procedural meshes

    /// <summary>
    /// Builds a unit cube centred at the origin (<c>-0.5 .. +0.5</c>) with outward counter-clockwise faces, UVs and tangents.
    /// </summary>
    static Model BuildUnitCube()
    {
        var vertices = new List<Vertex>(24);
        var indices = new List<uint>(36);

        void Face(Vector3 n, Vector3 t, Vector3 b)
        {
            uint start = (uint)vertices.Count;
            var tan = new Vector4(t, 1f);
            Vector3 c = n * 0.5f;
            vertices.Add(new Vertex { Position = c - t * 0.5f - b * 0.5f, Normal = n, Uv = new(0, 0), Tangent = tan, Colour = Vector4.One });
            vertices.Add(new Vertex { Position = c + t * 0.5f - b * 0.5f, Normal = n, Uv = new(1, 0), Tangent = tan, Colour = Vector4.One });
            vertices.Add(new Vertex { Position = c + t * 0.5f + b * 0.5f, Normal = n, Uv = new(1, 1), Tangent = tan, Colour = Vector4.One });
            vertices.Add(new Vertex { Position = c - t * 0.5f + b * 0.5f, Normal = n, Uv = new(0, 1), Tangent = tan, Colour = Vector4.One });
            indices.Add(start); indices.Add(start + 1); indices.Add(start + 2);
            indices.Add(start); indices.Add(start + 2); indices.Add(start + 3);
        }

        Face(Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY);
        Face(-Vector3.UnitZ, -Vector3.UnitX, Vector3.UnitY);
        Face(Vector3.UnitX, -Vector3.UnitZ, Vector3.UnitY);
        Face(-Vector3.UnitX, Vector3.UnitZ, Vector3.UnitY);
        Face(Vector3.UnitY, Vector3.UnitX, -Vector3.UnitZ);
        Face(-Vector3.UnitY, Vector3.UnitX, Vector3.UnitZ);

        var model = new Model();
        model.Parts.Add(new ModelPart
        {
            SubMeshIndex = 0,
            MaterialName = "studio_cube",
            Vertices = [.. vertices],
            Indices = [.. indices],
            HasUv = true,
            HasTangents = true,
            HasColours = false,
        });
        return model;
    }

    /// <summary>
    /// Builds a unit-radius UV sphere with outward counter-clockwise winding, smooth normals and tangents.
    /// </summary>
    static Model BuildUnitSphere(int slices, int stacks)
    {
        var vertices = new List<Vertex>((slices + 1) * (stacks + 1));
        var indices = new List<uint>(slices * stacks * 6);

        for (int y = 0; y <= stacks; y++)
        {
            float v = (float)y / stacks;
            float phi = v * MathF.PI;
            float sp = MathF.Sin(phi), cp = MathF.Cos(phi);
            for (int x = 0; x <= slices; x++)
            {
                float u = (float)x / slices;
                float theta = u * MathF.Tau;
                float st = MathF.Sin(theta), ct = MathF.Cos(theta);
                var n = new Vector3(sp * ct, cp, sp * st);
                var t = new Vector3(-st, 0, ct);
                vertices.Add(new Vertex { Position = n, Normal = n, Uv = new(u, v), Tangent = new Vector4(t, 1f), Colour = Vector4.One });
            }
        }

        int stride = slices + 1;
        for (int y = 0; y < stacks; y++)
        {
            for (int x = 0; x < slices; x++)
            {
                uint a = (uint)(y * stride + x);
                uint b = a + 1;
                uint c = (uint)((y + 1) * stride + x);
                uint d = c + 1;
                indices.Add(a); indices.Add(b); indices.Add(c);
                indices.Add(b); indices.Add(d); indices.Add(c);
            }
        }

        var model = new Model();
        model.Parts.Add(new ModelPart
        {
            SubMeshIndex = 0,
            MaterialName = "studio_sphere",
            Vertices = [.. vertices],
            Indices = [.. indices],
            HasUv = true,
            HasTangents = true,
            HasColours = false,
        });
        return model;
    }

    /// <summary>
    /// Builds a unit-diameter, unit-height cylinder (<c>r = 0.5</c>, <c>y = -0.5 .. +0.5</c>) with smooth side ring and flat caps.
    /// </summary>
    static Model BuildUnitCylinder(int slices)
    {
        var vertices = new List<Vertex>((slices + 1) * 4 + 2);
        var indices = new List<uint>(slices * 12);

        // Side wall (counter-clockwise outward).
        uint sideStart = (uint)vertices.Count;
        for (int i = 0; i <= slices; i++)
        {
            float u = (float)i / slices;
            float a = u * MathF.Tau;
            float c = MathF.Cos(a), s = MathF.Sin(a);
            var n = new Vector3(c, 0, s);
            var t = new Vector4(-s, 0, c, 1f);
            vertices.Add(new Vertex { Position = new(c * 0.5f, -0.5f, s * 0.5f), Normal = n, Uv = new(u, 0), Tangent = t, Colour = Vector4.One });
            vertices.Add(new Vertex { Position = new(c * 0.5f, 0.5f, s * 0.5f), Normal = n, Uv = new(u, 1), Tangent = t, Colour = Vector4.One });
        }
        for (int i = 0; i < slices; i++)
        {
            uint b0 = sideStart + (uint)(i * 2), t0 = b0 + 1, b1 = b0 + 2, t1 = b0 + 3;
            indices.Add(b0); indices.Add(t0); indices.Add(b1);
            indices.Add(b1); indices.Add(t0); indices.Add(t1);
        }

        // Top cap (+Y).
        uint topCenter = (uint)vertices.Count;
        var topTan = new Vector4(Vector3.UnitX, 1f);
        vertices.Add(new Vertex { Position = new(0, 0.5f, 0), Normal = Vector3.UnitY, Uv = new(0.5f, 0.5f), Tangent = topTan, Colour = Vector4.One });
        uint topRing = (uint)vertices.Count;
        for (int i = 0; i <= slices; i++)
        {
            float a = (float)i / slices * MathF.Tau;
            float c = MathF.Cos(a), s = MathF.Sin(a);
            vertices.Add(new Vertex
            {
                Position = new(c * 0.5f, 0.5f, s * 0.5f),
                Normal = Vector3.UnitY,
                Uv = new(0.5f + c * 0.5f, 0.5f + s * 0.5f),
                Tangent = topTan,
                Colour = Vector4.One,
            });
        }
        for (int i = 0; i < slices; i++)
        {
            indices.Add(topCenter); indices.Add(topRing + (uint)i + 1); indices.Add(topRing + (uint)i);
        }

        // Bottom cap (-Y).
        uint botCenter = (uint)vertices.Count;
        vertices.Add(new Vertex { Position = new(0, -0.5f, 0), Normal = -Vector3.UnitY, Uv = new(0.5f, 0.5f), Tangent = topTan, Colour = Vector4.One });
        uint botRing = (uint)vertices.Count;
        for (int i = 0; i <= slices; i++)
        {
            float a = (float)i / slices * MathF.Tau;
            float c = MathF.Cos(a), s = MathF.Sin(a);
            vertices.Add(new Vertex
            {
                Position = new(c * 0.5f, -0.5f, s * 0.5f),
                Normal = -Vector3.UnitY,
                Uv = new(0.5f + c * 0.5f, 0.5f + s * 0.5f),
                Tangent = topTan,
                Colour = Vector4.One,
            });
        }
        for (int i = 0; i < slices; i++)
        {
            indices.Add(botCenter); indices.Add(botRing + (uint)i); indices.Add(botRing + (uint)i + 1);
        }

        var model = new Model();
        model.Parts.Add(new ModelPart
        {
            SubMeshIndex = 0,
            MaterialName = "studio_cylinder",
            Vertices = [.. vertices],
            Indices = [.. indices],
            HasUv = true,
            HasTangents = true,
            HasColours = false,
        });
        return model;
    }

    #endregion
}
