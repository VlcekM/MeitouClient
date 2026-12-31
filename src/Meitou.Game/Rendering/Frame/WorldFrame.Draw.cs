using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Data.World;
using Meitou.Game.Rendering.Gi;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Objects;
using Meitou.Game.Rendering.Overlays;
using Meitou.Game.Rendering.Particles;
using Meitou.Game.Rendering.Post;
using Meitou.Game.Rendering.Profiling;
using Meitou.Game.Rendering.Shadows;
using Meitou.Game.Rendering.Sky;
using Meitou.Game.Rendering.Terrain;

namespace Meitou.Game.Rendering.Frame;

/// <summary>
/// <see cref="Draw"/>: one world frame, a method per profiler stage (<see cref="StageClock"/>), in the order they run.
/// </summary>
static partial class WorldFrame
{
    /// <summary>
    /// What the stages of one <see cref="Draw"/> share: its inputs, and what the earlier stages work out for the later ones.
    /// </summary>
    struct FrameState
    {
        /// <summary>
        /// The world's renderers.
        /// </summary>
        public WorldGpu Gpu;

        /// <summary>
        /// The loaded region.
        /// </summary>
        public WorldScene Scene;

        /// <summary>
        /// The camera.
        /// </summary>
        public WorldCamera Camera;

        /// <summary>
        /// What to draw (textures, objects, water, the debug views).
        /// </summary>
        public WorldRenderOptions Render;

        /// <summary>
        /// The post-processing chain the scene is drawn into (set by <see cref="BeginFrame"/>).
        /// </summary>
        public IWorldPostChain Post;

        /// <summary>
        /// The output's size in pixels.
        /// </summary>
        public int Width, Height;

        /// <summary>
        /// The time of day (game hours), the animation clock (seconds) and the haze distance.
        /// </summary>
        public float Hour, Time, FogDistance;

        /// <summary>
        /// The hour the weather schedule reads when it is not <see cref="Hour"/>; null: <see cref="Hour"/>.
        /// </summary>
        public float? WeatherHour;

        /// <summary>
        /// BeginFrame: the render size (smaller than the display with an upscaler).
        /// </summary>
        public int RenderWidth, RenderHeight;

        /// <summary>
        /// BeginFrame: the upscaler's jitter.
        /// </summary>
        public Vector2 Jitter;

        /// <summary>
        /// BeginFrame: the eye, and what its float leaves of the double-precision eye (WorldCamera.EyeResidual).
        /// </summary>
        public Vector3 Eye, EyeResidual;

        /// <summary>
        /// UpdateTerrain and PrepareSky: the ground under the eye, and the floor (ground or water) under it.
        /// </summary>
        public float GroundUnderEye, Floor;

        /// <summary>
        /// PrepareSky: the sun's direction.
        /// </summary>
        public Vector3 Sun;

        /// <summary>
        /// PrepareSky: the sky's colours.
        /// </summary>
        public SkyColours Colours;

        /// <summary>
        /// DrawSky to DrawSkyBehind: the sky's projection.
        /// </summary>
        public Matrix4x4 SkyProjection;

        /// <summary>
        /// DrawSceneTerrain to DrawSceneLate: the colour targets of the terrain's resolved colour (null: the patches draw it).
        /// </summary>
        public PassTargets? TerrainColour;

        /// <summary>
        /// DrawSky to DrawSkyBehind: whether the sky shows at all.
        /// </summary>
        public bool SkyShown;

        /// <summary>
        /// PrepareSky: the sky's light.
        /// </summary>
        public WorldLighting Light;

        /// <summary>
        /// DrawReflection: whether the water reflects this frame.
        /// </summary>
        public bool Reflecting;

        /// <summary>
        /// FinishOpaqueLight: whether the GI resolve, the lamps' traced shadows and the characters' gathered light are on the scene (before the
        /// water when the eye is under water or while linear lighting's lamps are written apart, else in FinishScene).
        /// </summary>
        public bool OpaqueLit;

        /// <summary>
        /// DrawScene: whether a lamp's light reaches the view (its radius' box meets the frustum); without one Metal's traced lamp shadows would
        /// take nothing off the scene.
        /// </summary>
        public bool LampsInView;

        /// <summary>
        /// DrawSky: the scene's pass host.
        /// </summary>
        public SceneHost Host;

        /// <summary>
        /// DrawSky: the output's aspect ratio.
        /// </summary>
        public float Aspect;

        /// <summary>
        /// DrawSky: the camera's view, the view without its translation (the world to view rotation), and the eye-relative view (the rotation with
        /// the eye's residual: RenderOrigin).
        /// </summary>
        public Matrix4x4 View, Rotation, RelativeRotation;

        /// <summary>
        /// DrawScene, for DrawParticles: the scene's views for the weather particles: the scene's view-projection, the jittered close one, and the
        /// unjittered pair for the low-resolution particles blended after the upscaler.
        /// </summary>
        public Matrix4x4 ParticleView, ParticleClose, ParticleLow, ParticleLowClose;

        /// <summary>
        /// DrawScene, for DrawParticles: the near plane splitting the close particles off (0 when no scene was drawn).
        /// </summary>
        public float ParticleNear;
    }

    #region Frame

    /// <summary>
    /// One world frame, in order: the updates (terrain, objects, foliage, characters; each a profiler stage, <see cref="StageClock"/>), then the sky,
    /// reflection, shadows, GI, the scene passes, post-processing and the overlays, into a <paramref name="width"/> × <paramref name="height"/>
    /// output.
    /// <paramref name="hour"/> is the time of day, <paramref name="time"/> the animation clock in seconds, <paramref name="weatherHour"/> the hour
    /// the weather schedule reads when it is not <paramref name="hour"/>. Render thread.
    /// </summary>
    public static void Draw(WorldGpu gpu, WorldScene scene, WorldCamera camera, WorldRenderOptions render, int width, int height, float hour,
        float time, float fogDistance, float? weatherHour = null)
    {
        var f = new FrameState
        {
            Gpu = gpu,
            Scene = scene,
            Camera = camera,
            Render = render,
            Width = width,
            Height = height,
            Hour = hour,
            Time = time,
            FogDistance = fogDistance,
            WeatherHour = weatherHour,
        };
        if (!BeginFrame(ref f)) return;

        UpdateWorld(ref f);
        PrepareWorld(ref f);
        DrawPicture(ref f);
    }

    /// <summary>
    /// The frame's streamed and animated parts: terrain, objects, foliage and characters.
    /// </summary>
    static void UpdateWorld(ref FrameState f)
    {
        UpdateTerrain(ref f);
        StageClock.Lap(0);
        StageDone();
        UpdateObjects(ref f);
        StageClock.Lap(1);
        StageDone();
        UpdateFoliage(ref f);
        StageClock.Lap(2);
        StageDone();
        UpdateCharacters(ref f);
        StageClock.Lap(StageClock.UpdChars);
        StageDone();
    }

    /// <summary>
    /// The sky's state, the effects, the shadows, the lighting and the blood decals, all before anything is drawn.
    /// </summary>
    static void PrepareWorld(ref FrameState f)
    {
        PrepareSky(ref f);
        StageClock.Lap(3);
        StageDone();
        UpdateEffects(ref f);
        StageClock.Lap(13);
        StageDone();
        Shadows(ref f);
        StageClock.Lap(12);
        StageDone();
        UpdateLighting(ref f);
        StageClock.Lap(14);
        StageDone();
        RecordBlood(ref f);
        StageClock.Lap(StageClock.Blood, "blood decals");
        StageDone();
    }

    /// <summary>
    /// Between the stages that come before the draw: a first frame builds what it shows there (characters, effects, lamps, the terrain's
    /// material cache) and holds the thread for seconds, so the window is served meanwhile (<see cref="Display.WindowKeepAlive"/>; nothing on a
    /// frame of normal length).
    /// </summary>
    static void StageDone() => Display.WindowKeepAlive.Tick();

    /// <summary>
    /// Draws the reflection, the sky and the scene into the picture, then finishes it.
    /// </summary>
    static void DrawPicture(ref FrameState f)
    {
        // Its compute pass goes into the pre-frame commands, which Metal may record into the frame's own list: before any pass is open.
        bool wetWorld = f.Gpu.Surfaces is { WetWorld: true };
        f.Gpu.Terrain.UpdatePuddleHollow(f.Eye, wetWorld && f.Gpu.Surfaces!.Wetness > 0.2f, wetWorld);
        f.Gpu.Foliage?.GrassBend.Record(f.Camera.Target, f.Gpu.GameHours ?? f.Gpu.HeatHazeHours);
        DrawReflection(ref f);
        StageClock.Lap(4);
        DrawSky(ref f);
        StageClock.Lap(5);
        DrawScene(ref f);   // laps terrain, objects, foliage, characters and water
        FinishScene(ref f);   // laps the GI resolve, the shafts and the fog volumes
        DrawParticles(ref f);   // laps particles when there are any
        FinishPicture(ref f);
        WarmPipelines(ref f);
        StageClock.Lap(10);
    }

    /// <summary>
    /// Idempotent one-shot warmup for travel-only pipelines (mesh motion, character trail imprints, rock impostor bake) under the loading cover.
    /// </summary>
    static void WarmPipelines(ref FrameState f)
    {
        var gpu = f.Gpu;
        if (f.Post.Temporal)
        {
            var motionFormats = new AttachmentFormats(InternalFormat.Rgba16F, InternalFormat.None);
            gpu.Debris?.WarmMotion(motionFormats);
            gpu.Objects?.WarmMotion(motionFormats);
        }

        gpu.Characters?.PrepareImprintPipeline();
        if (gpu.Foliage is not null) gpu.Terrain.WarmRockBake(new AttachmentFormats(InternalFormat.Rgba8, InternalFormat.DepthComponent24, 1));
    }

    /// <summary>
    /// Starts the post chain's frame and reads the render size, jitter and eye; false when out of video memory (no world this frame).
    /// </summary>
    static bool BeginFrame(ref FrameState f)
    {
        var gpu = f.Gpu;
        gpu.Terrain.Activate();
        var post = f.Post = gpu.PostChain ?? throw new InvalidOperationException("the world frame needs a post-processing chain");
        if (gpu.Surfaces is { } surfaces) surfaces.GameTime = f.Time;

        // Everything is drawn into the post-processing chain's HDR framebuffer (before the reflection pass, which restores whatever is bound).
        bool giResolve = PrepareGiResolve(gpu, post);
        PrepareTracedSun(gpu, post, giResolve);
        post.Begin(f.Width, f.Height);
        if (post is PostProcess { Unallocated: true })
        {
            gpu.Guard?.Tick();
            return false;
        }

        // The scene is drawn at the render size (smaller than the display with an upscaler), its projection jittered by the upscaler.
        (f.RenderWidth, f.RenderHeight) = (post.RenderWidth, post.RenderHeight);

        // The terrain LOD measures its error in the pixels actually rendered (after the upscaler's render scale).
        f.Render.TerrainPixelScale = TerrainLod.ProjectionScale(f.RenderHeight, f.Camera.FieldOfView);
        if (gpu.Terrain.TextureSet is { } nearRange) nearRange.PixelScale = f.Render.TerrainPixelScale;   // the terrain layers' near ranges
        f.Jitter = post.JitterPixels;
        f.Eye = f.Camera.Eye;
        f.EyeResidual = f.Camera.EyeResidual;
        GiDiagnostics.Camera(f.Camera.Yaw, f.Eye);
        gpu.Guard?.Tick();
        return true;
    }

    /// <summary>
    /// The GI resolve and the reflections' switches on the post chain and the probes for this frame; returns whether the scene targets carry the
    /// surface and term targets the resolve, the traced sun and the traced lamps read.
    /// </summary>
    static bool PrepareGiResolve(WorldGpu gpu, IWorldPostChain post)
    {
        // The GI resolve while the probes light the world: the scene targets carry the albedo target, the lit fragments write it. The traced sun and
        // lamps want the same targets without the probes (the indirect light off): the fragments keep the sky's ambient and store their surface for
        // the lamps (uGiParams.z bit 64), and the resolve does not run.
        bool probesShade = gpu.GiActive && (gpu.Probes is { Enabled: true, Shade: true } || gpu.ProbeGi is { Enabled: true, Shade: true });
        bool giResolve = gpu.GiResolve > 0 && (probesShade || TracedWithoutProbes(gpu, post));
        bool probesResolve = giResolve && probesShade;

        // The reflections subtract the sky's reflection as the surfaces stored it: lit by the probes they need the resolve, whose fragments leave
        // it unoccluded.
        bool reflections = post.Options.Ssr && (giResolve || !probesShade);
        post.SsrSurfaces = reflections;

        if (gpu.Post is { } giPost)
        {
            giPost.GiResolve = giResolve ? gpu.GiResolve : 0;
            giPost.GiShade = probesShade;
            giPost.GiCache = PrepareGiCache(gpu, post.Context, probesResolve && post.Options.GiCaching);
        }

        // Metal's probes: the resolve, its relocation and the reflections' surfaces.
        if (gpu.ProbeGi is { } probeGi)
        {
            post.GiResolve = giResolve ? gpu.GiResolve : 0;
            post.GiShade = probesShade;
            probeGi.Resolve = giResolve;
            probeGi.Reflections = reflections;
            probeGi.Relocate = probesResolve && post.Options.GiRelocating;
            probeGi.ConfigureCache(probesResolve && post.Options.GiCaching, gpu.Guard?.Pressure == true);
        }

        if (gpu.Probes is { } giProbes)
        {
            giProbes.Resolve = giResolve;
            giProbes.Reflections = reflections;
            giProbes.SurfaceNormals = post.SurfaceNormalsWanted;
            giProbes.Relocate = probesResolve && post.Options.GiRelocating;
            giProbes.CloudShadows = post.Options.GiCloudShadowing;
            giProbes.Rays = post.Options.GiMoreRays ? GiProbes.MaxRays : GiProbes.DefaultRays;
            giProbes.BounceIntensity = post.Options.GiBounceIntensity;
            giProbes.BounceSaturation = post.Options.GiBounceSaturation;
        }

        return giResolve;
    }

    /// <summary>
    /// Whether the traced sun or the traced lamps are on with the probes not lighting the world: they still need the traced scene and the scene
    /// targets (docs/render-shadows.md "Traced sun", docs/render-lights.md "Traced lamp shadows").
    /// </summary>
    static bool TracedWithoutProbes(WorldGpu gpu, IWorldPostChain post)
    {
        if (!gpu.GiActive || (gpu.Gi is null && gpu.ProbeGi is null)) return false;

        bool sun = post.Options.TracedSun && gpu.Shadow is { Enabled: true, Meitou: true };
        return sun || post.Options.LampShadows;
    }

    /// <summary>
    /// Whether the probes light the world this frame (the indirect light on, its traced scene kept).
    /// </summary>
    static bool ProbesLight(WorldGpu gpu) => gpu.GiActive && (gpu.Probes is { Enabled: true } || gpu.ProbeGi is { Enabled: true });

    /// <summary>
    /// Keeps the hybrid radiance cache only while in use, sizing a fresh cache to the device's memory tier.
    /// </summary>
    static Gi.GiCache? PrepareGiCache(WorldGpu gpu, IGpuContext gpuContext, bool enabled)
    {
        if (!enabled || gpu.Gi is null || gpu.Probes is null || gpuContext is not GpuContext context)
        {
            gpu.GiCache?.Dispose();
            gpu.GiCache = null;

            return null;
        }

        if (gpu.GiCache is null)
        {
            int capacity = Gi.GiCache.CapacityFor(context.VideoMemoryBudget, gpu.Guard?.Pressure == true);
            gpu.GiCache = new Gi.GiCache(context, gpu.Gi, gpu.Probes, capacity);
        }

        return gpu.GiCache;
    }

    /// <summary>
    /// Whether this frame traces the sun (<see cref="WorldGpu.Traced"/>), told to the post chain and the traced scene, and the casters' sides.
    /// </summary>
    static void PrepareTracedSun(WorldGpu gpu, IWorldPostChain post, bool giResolve)
    {
        // Faithful shadows: the building parts cast with the colour pass's culling, as in the game.
        if (gpu.Objects is { } casters) casters.CastersBothSides = gpu.Shadow is { Meitou: true };

        // The traced sun needs the surface target and the rays; without either the cascades light the frame as ever.
        gpu.Traced = giResolve && gpu.Post is { Options.TracedSun: true } && gpu.Gi is not null && gpu.Shadow is { Enabled: true, Meitou: true };
        post.TracedSunMap = null;
        if (gpu.Post is { } tracedPost)
        {
            bool sunShadowed = gpu.Shadow is { Enabled: true };
            (tracedPost.TracedSun, tracedPost.TracedDebug, tracedPost.SunShadowed) = (gpu.Traced, gpu.DebugShadows == 4, sunShadowed);
            // The sun written apart for the contact shadows, or for GTAO, which keeps it out of its occlusion (PostProcess.KeepSunOutOfOcclusion).
            bool apart = tracedPost.Options.ContactShadows || tracedPost.OcclusionWantsSunApart;
            tracedPost.ContactSun = apart && !gpu.Traced && sunShadowed && gpu.Probes is not null;
        }

        if (gpu.Gi is { } tracedScene) tracedScene.Traced = gpu.Traced;

        // Metal's probes: the same rule over their own scene; the post chain carries the sun term's target while traced.
        if (gpu.ProbeGi is not null)
        {
            gpu.Traced = giResolve && post.Options.TracedSun && gpu.Shadow is { Enabled: true, Meitou: true };
            (post.TracedSun, post.TracedDebug) = (gpu.Traced, gpu.DebugShadows == 4);
        }

        // Without the probes (or while neither GI resolve, probe shading nor traced sun/lamps run), uGiParams stays x 0 and of z only reflections
        // (bit 2) and mod normals (bit 32), so LIGHTING_NO_PROBES (or LIGHTING_LEAN when sun shadows are also off) produces identical results with
        // lower register pressure.
        bool probesIdle = !giResolve && !ProbesLight(gpu) && !TracedWithoutProbes(gpu, post);
        LeanLighting.ProbesIdle = LeanLighting.Enabled && probesIdle;
        LeanLighting.Active = LeanLighting.Enabled && probesIdle && gpu.Shadow is not { Enabled: true };
        LeanLighting.ShadowMeitou = LeanLighting.Enabled && gpu.Shadow is { Enabled: true } s ? s.Meitou : null;
        LeanLighting.TracedSun = LeanLighting.Enabled && gpu.Traced && gpu.Shadow is { Enabled: true, Meitou: true };
        LeanLighting.SimpleShadows = gpu.Shadow is { Enabled: true, Meitou: false, SimpleFilter: true };
        LeanLighting.NoWetWorld = LeanLighting.Enabled && gpu.Surfaces is not { WetWorld: true };
        System.Diagnostics.Debug.Assert(!LeanLighting.NoProbes || (gpu.Probes is null && gpu.ProbeGi is null), "probes in a world built without them");
    }

    #endregion

    #region Per-frame updates

    /// <summary>
    /// The "upd-terrain" stage: what the streamers share (areas, look-ahead, kept points, the eye's lift), then the terrain's streaming.
    /// </summary>
    static void UpdateTerrain(ref FrameState f)
    {
        var gpu = f.Gpu;
        var eye = f.Eye;
        var camera = f.Camera;

        var kept = ObjectStreamer.MergeKept(gpu.Kept, eye);
        int keepLimit = f.Post.Context.VideoMemoryBudget switch
        {
            > 0 and <= (4ul << 30) => 0,
            > (4ul << 30) and <= (6ul << 30) => 1,
            > (6ul << 30) and <= (8ul << 30) => 2,
            _ => int.MaxValue,
        };
        if (kept.Count > keepLimit) kept = kept.OrderBy(point => Vector3.DistanceSquared(point, eye)).Take(keepLimit).ToArray();

        long areasNow = Environment.TickCount64;
        if (1 + kept.Count >= gpu.Areas || areasNow - gpu.AreasAt > AreasHoldMs)
            (gpu.Areas, gpu.AreasAt) = (1 + kept.Count, areasNow);
        if (gpu.Objects is { } areaObjects) areaObjects.Areas = gpu.Areas;
        if (gpu.Foliage is { } areaFoliage) areaFoliage.Areas = gpu.Areas;
        if (gpu.Characters is { } areaCharacters) areaCharacters.Areas = gpu.Areas;
        if (gpu.Streamer is { } areaTerrain) areaTerrain.Areas = gpu.Areas;

        if (gpu.Streamer is { } aheadTerrain)
            (aheadTerrain.Ahead, aheadTerrain.Kept, aheadTerrain.Guard) = (gpu.Ahead, kept, gpu.Guard);
        if (gpu.Objects is { } aheadObjects)
            (aheadObjects.Ahead, aheadObjects.Kept, aheadObjects.KeptViewDistance) = (gpu.Ahead, kept, camera.Distance);
        if (gpu.Foliage is { } aheadFoliage)
            (aheadFoliage.Ahead, aheadFoliage.Kept, aheadFoliage.KeptViewDistance) = (gpu.Ahead, kept, camera.Distance);
        if (gpu.Characters is { } aheadCharacters)
            (aheadCharacters.Ahead, aheadCharacters.Kept, aheadCharacters.KeptViewDistance) = (gpu.Ahead, kept, camera.Distance);

        // The loading counts the eye's height over the ground beyond the game's cameras (EyeLift): terrain textures, object zones, foliage,
        // characters. In flight the weather fog is off.
        float groundUnderEye = f.GroundUnderEye = gpu.Terrain.HeightAt(eye.X, eye.Z);
        var eyeForward = Terrain.TerrainStreamer.HorizontalForward(eye, f.Camera.Target);
        if (gpu.Streamer is { } liftedTerrain)
        {
            liftedTerrain.GroundUnderEye = groundUnderEye;
            liftedTerrain.EyeForward = eyeForward;
        }
        if (gpu.Objects is { } liftedObjects)
        {
            liftedObjects.GroundUnderEye = groundUnderEye;
            liftedObjects.EyeForward = eyeForward;
        }
        if (gpu.Foliage is { } fwdFoliage) fwdFoliage.EyeForward = eyeForward;
        if (gpu.Characters is { } fwdChars) fwdChars.EyeForward = eyeForward;
        if (gpu.Characters is { } liftedCharacters) liftedCharacters.GroundUnderEye = groundUnderEye;
        gpu.Sky.SetFlightHeight(eye.Y - groundUnderEye);

        gpu.Streamer?.Update(eye);

        // The far terrain shadow follows the whole-world heights a terrain patch replaced.
        gpu.Shadow?.SetTerrain(gpu.Terrain.Coarse, gpu.Terrain.CoarseSize);
    }

    /// <summary>
    /// The "upd-objects" stage: the views the texture streaming measures pixels in, then the objects' streaming and LOD.
    /// </summary>
    static void UpdateObjects(ref FrameState f)
    {
        var gpu = f.Gpu;

        // the generated object levels are placed by the pixel size too
        // (at the game's lens at the narrowest: through a longer one the levels, picked by distance, come sooner by the lens's factor instead)
        if (gpu.Objects is { } lodObjects)
        {
            lodObjects.LensLod = Meitou.Data.Ogre.MeshLod.LensFactor(f.Camera.FieldOfView);
            lodObjects.LodPixelsPerRadian = f.Render.TerrainPixelScale * lodObjects.LensLod;
        }

        // The object textures' mip streaming measures pixels at the render size.
        gpu.Objects?.SetView(f.RenderWidth, f.RenderHeight, f.Camera.FieldOfView);
        gpu.Foliage?.SetView(f.RenderWidth, f.RenderHeight, f.Camera.FieldOfView);
        gpu.Characters?.SetView(f.RenderWidth, f.RenderHeight, f.Camera.FieldOfView);

        gpu.TexFeedback?.Poll();
        gpu.Objects?.Update(f.Eye);
    }

    /// <summary>
    /// The "upd-foliage" stage.
    /// </summary>
    static void UpdateFoliage(ref FrameState f)
    {
        if (f.Gpu.Foliage is not { } foliage) return;
        foliage.LodPixelsPerRadian = f.Render.TerrainPixelScale;   // the generated mesh levels measure their deviation in rendered pixels
        foliage.GroundUnderEye = f.GroundUnderEye;
        foliage.KeepGrassForSun = f.Gpu.Traced && f.Post.Options.TracedGrass;
        foliage.Update(f.Eye);
    }

    /// <summary>
    /// The "upd-chars" stage: the characters' update (fill, textures, gather, pose, materials), then from its poses the stuck bolts, the squad
    /// portraits, the hover masks and the item icons; each a part of the stage (<see cref="StageClock.PartNames"/>).
    /// </summary>
    static void UpdateCharacters(ref FrameState f)
    {
        var gpu = f.Gpu;
        var camera = f.Camera;
        var render = f.Render;

        if (gpu.Characters is { } shown)
        {
            // The view the characters show in (CharacterRenderer.Shown): out to past their draw distance, the water's mirror image when the
            // reflection draws them.
            float aspect = f.RenderWidth / (float)Math.Max(f.RenderHeight, 1);
            shown.ShownView = WorldCamera.FrustumPlanes(camera.View * camera.Projection(aspect, camera.ClipNear, Math.Max(camera.ViewDistance,
                2 * shown.DrawDistance)));
            shown.ShownMirror = render.Water && render.SurfaceHiddenOutside is null && render.Reflections && gpu.Water is not null && gpu.Reflection is { Level: >= 2 }
                ? WorldWater.Height : null;
            shown.InteriorObjects = gpu.Objects;
            shown.SetShownLamps(gpu.PostChain is { Options.LampShadows: true, GiResolve: > 0 } ? gpu.Lamps : null, shown.ShownView);
            shown.PrepareGround(gpu.Terrain, f.Scene.Objects, camera.Target);
        }
        gpu.Characters?.Update(f.Eye);

        if (gpu.Characters is { } posed && gpu.Debris is { } boltMeshes)
        {
            posed.CollectBolts(gpu.BoltPieces, mesh => boltMeshes.Centre(mesh));

            // loads a mesh the first time (a held limb's with its look)
            foreach (var bolt in gpu.BoltPieces) boltMeshes.Extent(bolt.Mesh, null, bolt.Limb);
        }
        StageClock.Part(StageClock.PartBolts);

        gpu.Characters?.DrawPortraits();   // the squad portraits, from this update's poses
        if (gpu.Characters is { StageRequest: not null } staged)
        {
            staged.DrawStage();
            staged.ResolveStage();
        }
        StageClock.Part(StageClock.PartPortraits);

        // Before the colour pass, whose statistics stand.
        gpu.Characters?.DrawHoverMasks(gpu.HoverOutline is null ? [] : gpu.HoverKeys, f.Width, f.Height, camera.View, camera.FieldOfView, f.Eye,
            gpu.HoverOutline is null ? [] : gpu.ThroughKeys);
        StageClock.Part(StageClock.PartHover);

        gpu.Characters?.DrawIcons();   // the item icons being made, from the same update
        gpu.Objects?.DrawBuildingIcons();   // building icons and dropped-item previews
        StageClock.Part(StageClock.PartIcons);
    }

    /// <summary>
    /// The "sky-prepare" stage: the weather at the camera, the sky's tables, sun and ambient light for this sun and eye height, the exposure band,
    /// the heat haze, the water's waves and the clouds; then the view distance the haze allows.
    /// </summary>
    static void PrepareSky(ref FrameState f)
    {
        var gpu = f.Gpu;
        var eye = f.Eye;
        var post = f.Post;
        var render = f.Render;

        float floor = gpu.Terrain.HeightAt(eye.X, eye.Z);
        if (render.Water) floor = Math.Max(floor, WorldWater.Height);
        f.Floor = floor;
        f.Camera.EyeClearance = Math.Max(eye.Y - floor, 1);

        // Above the game's camera heights the haze (and the water's glint) move to the viewer's own altitude-aware forms
        // (SkyRenderer.AltitudeWeight).
        gpu.Sky.SetEye(eye, gpu.Terrain.HeightAt, render.Water ? WorldWater.Height : float.NegativeInfinity);

        // The atmosphere (SkyRenderer): sky tables, sun and ambient light for this sun and eye height. Thinner air higher up: the
        // haze takes longer to close in the higher the eye.
        var sun = f.Sun = f.Scene.Clock.SunDirection(f.Hour);
        long skyStep = Stopwatch.GetTimestamp();
        bool held = post.InstantAdaptation;
        UpdateWeather(ref f, held, ref skyStep);
        SetNightSky(ref f);
        (f.Colours, f.Light) = gpu.Sky.Prepare(sun, eye.Y, f.FogDistance + 3 * Math.Max(eye.Y, 0));
        SkyStep("sky tables", ref skyStep);

        // The game's exposure (0.55 over the mean luminance, clamped to its band) goes with the game's sky and light.
        post.AutoExposure = (gpu.Sky.MinLuminance, gpu.Sky.MaxLuminance);
        post.ShadeExposure = post.Options.AdaptiveExposure ? ShadeExposure(gpu.Sky, post.Options.AdaptiveExposureStrength) : default;
        post.WaterHeight = render.Water && render.SurfaceHiddenOutside is null && gpu.Water is not null ? WorldWater.Height : null;
        UpdateHeatHaze(gpu, post, sun.Y);

        // The Meitou water's waves on the game clock (the heat haze's, held still for a still picture), led by the wind at the camera.
        gpu.Water?.Animate(gpu.GameHours ?? gpu.HeatHazeHours, gpu.WeatherState.WindDirection, gpu.WeatherState.WindSpeed);
        gpu.Water?.Track(eye, gpu.Terrain.Snapshot());
        SkyStep("water", ref skyStep);

        // The clouds drift on the frame clock (game-speed seconds, 0 while paused), held still for a still picture.
        if (gpu.Weather is { } drift) gpu.Sky.StepClouds(drift.Times.Game);
        else gpu.Sky.StepClouds(held);
        gpu.Sky.PrepareCloudShadows();

        // Far enough that the haze is complete before the far plane and the water quad (1.5 × view distance wide) end,
        // so a high eye sees the sea fade into the sky instead of a cut-off edge.
        var camera = f.Camera;
        camera.ViewDistance = Math.Min(Math.Max(camera.MinViewDistance, f.Light.FogDistance / 0.7f), gpu.ViewCap ?? float.MaxValue);
    }

    /// <summary>
    /// Adaptive exposure (Meitou, docs/render-post.md "Adaptive exposure"): a scene darker than an open desert by day is exposed as that desert is
    /// (the scale is the game's daytime minimum over <see cref="PostProcess.ShadeExposureReference"/>, the same at every hour, so dusk still
    /// darkens), down to the daytime minimum over <paramref name="strength"/> (at most that many times brighter) but never under the night's
    /// minimum; at night the band's minimum is the floor and nothing changes.
    /// </summary>
    static (float Scale, float Floor) ShadeExposure(SkyRenderer sky, float strength)
    {
        float night = KenshiLighting.MinLuminance(-1, sky.Exposure.Min, sky.Exposure.NightDarkness);
        float floor = MathF.Min(MathF.Max(sky.Exposure.Min / Math.Max(strength, 1), night), sky.MinLuminance);
        return (sky.Exposure.Min / PostProcess.ShadeExposureReference, floor);
    }

    /// <summary>
    /// The weather at the camera's centre, before the sky's tables are prepared (the colour multiplier feeds them), and the wet surfaces it leaves.
    /// A held frame (a screenshot, <paramref name="held"/>) has dt 0; the first frame snaps.
    /// </summary>
    static void UpdateWeather(ref FrameState f, bool held, ref long skyStep)
    {
        var gpu = f.Gpu;
        if (gpu.Weather is { } weather)
        {
            float scheduleHour = f.WeatherHour ?? f.Hour;
            weather.Update(f.Camera, scheduleHour, f.Scene.Clock, held);
            SkyStep("weather update", ref skyStep);
            weather.Apply(gpu.Sky);
            SkyStep("weather apply", ref skyStep);
        }
        gpu.Sky.ChristmasOvercast = ((gpu.Markers?.Christmas?.LocalEffects ?? 0) & Simulation.ChristmasState.Cloudy) != 0;
        gpu.Surfaces?.Apply(gpu.WeatherState);
        SkyStep("surfaces", ref skyStep);
    }

    /// <summary>
    /// The night sky's clocks: the starfield shifts with the game hours since the load, the planets turn with the day and hour; and the eye and a
    /// pixel's angle, which the clouds' parallax and the puddles' cloud lookups take.
    /// </summary>
    static void SetNightSky(ref FrameState f)
    {
        var gpu = f.Gpu;
        var sky = gpu.Sky;
        sky.StarHours = gpu.GameHours ?? gpu.HeatHazeHours;
        sky.Day = gpu.Weather?.Day ?? 0;
        sky.Hour = f.Hour;
        sky.Clock = f.Scene.Clock;
        sky.StarSeconds = (float)(gpu.HeatHazeHours / HeatHaze.HoursPerSecond % 3600);   // the twinkle's clock: still for a picture
        sky.Eye = f.Eye;
        sky.PixelAngle = 2 * MathF.Tan(f.Camera.FieldOfView / 2) / Math.Max(f.RenderHeight, 1);
    }

    /// <summary>
    /// The "particles" stage's update (its draw is <see cref="DrawParticles"/>): the weather's camera particles, the building effects once read, the
    /// effects on the caller's time (1/600 s units; the game's clock, so still while paused; constant, so still, in pictures), then the fog volumes
    /// in view.
    /// </summary>
    static void UpdateEffects(ref FrameState f)
    {
        var gpu = f.Gpu;
        var camera = f.Camera;

        UpdateParticles(gpu, camera);
        TakeBuildingEffects(gpu);
        if (gpu.Particles is { } updated)
        {
            (updated.WeatherParticles, updated.World.Density) = (gpu.WeatherParticles && f.Render.SurfaceHiddenOutside is null, gpu.ParticleDensity);
            if (gpu.Objects is { } objects) updated.HideHeldEffects(objects.EffectHides);   // with their furniture or building (InteriorView)
            updated.Update(f.Time * SecondsPerTimeUnit, camera);
        }

        // The placed fog volumes in view and the effects' fog spheres (after the particles moved), for every world shader (FogVolumes).
        if (gpu.FogVolumes is { } fogVolumes)
        {
            gpu.Particles?.CollectFogVolumes(gpu.EffectFogs);
            float aspect = f.RenderWidth / (float)Math.Max(f.RenderHeight, 1);
            var (coneFov, coneAspect) = camera.CullCone(aspect);
            fogVolumes.Update(f.Eye, camera.Forward, coneFov, coneAspect, gpu.Sky.HazeDistance, f.Sun.Y, true, gpu.EffectFogs,
                gpu.Sky.FogCullDistance);
            gpu.Sky.CloudShadowScale = fogVolumes.CloudShadowScale;
        }
    }

    /// <summary>
    /// The buildings' particle effects, handed to the world's particles once their background read finishes.
    /// </summary>
    internal static void TakeBuildingEffects(WorldGpu gpu)
    {
        if (gpu.BuildingEffects is not { IsCompleted: true } effectsLoad) return;
        gpu.BuildingEffects = null;
        if (!effectsLoad.IsCompletedSuccessfully)
        {
            Console.WriteLine($"building effects not read: {effectsLoad.Exception?.InnerException?.Message}");
            return;
        }

        // The world's own renderer, not the frame's: the title draws with its particles (TitleScreen.DrawTitleWorld), and a read that finished
        // under it left the game without any building's fire (#1988).
        if (gpu.MakeParticles?.Invoke() is not { } particles) return;
        AddBuildingEffects(particles, effectsLoad.Result);
    }

    /// <summary>
    /// The level's building effects, read on a worker, handed to <paramref name="groups"/> by building (the renderer's particles and a
    /// <c>--no-gpu</c> run's groups).
    /// </summary>
    internal static void AddBuildingEffects(IEffectGroups groups, List<PlacedEffect> read)
    {
        foreach (var byBuilding in read.GroupBy(e => e.PlacementId)) groups.SetBuildingEffects(byBuilding.Key, byBuilding.ToList());
        var (buildings, count) = groups.BuildingEffectCount;
        Console.WriteLine($"particles {read.Count} building effects on {buildings} buildings in {count} groups");
    }

    /// <summary>
    /// The "shadows" stage: the cascades end where the weather fog hides everything (or at the view cap), or where the placed fog block the eye is in
    /// hides the whole view; then the shadow maps.
    /// </summary>
    static void Shadows(ref FrameState f)
    {
        var gpu = f.Gpu;
        if (gpu.Shadow is not { } shadow) return;
        shadow.RangeCap = gpu.ViewCap is { } cap ? Math.Min(cap, gpu.FogVolumes?.AtmosphereDistance ?? cap) : gpu.FogVolumes?.AtmosphereDistance;
        shadow.SetFogHide(gpu.FogVolumes?.ShadowHideDistance, gpu.FogVolumes?.ShadowHidePending == true);
        shadow.ViewDistance = f.Camera.ViewDistance;
        shadow.Temporal = f.Post.Temporal;
        DrawShadows(gpu, f.Camera, f.Render, f.Light, f.RenderWidth, f.RenderHeight, gpu.Sky.ShadowSunHeight);
    }

    /// <summary>
    /// The "gi" stage's update: the lamps (the lanterns characters carry among them), then the global illumination's traced scene and probes.
    /// </summary>
    static void UpdateLighting(ref FrameState f)
    {
        var gpu = f.Gpu;
        long lamps = GiDiagnostics.Now();
        UpdateLamps(ref f);
        GiDiagnostics.Lap(ref lamps, GiDiag.CpuLamps);

        // The traced scene of the global illumination: its acceleration structures for this eye (docs/render-gi.md), kept only while something
        // reads it (the indirect light off at High kept it for nothing: 0.9-1.3 ms of GPU, Radeon 8060S at 1080p).
        var options = f.Post.Options;
        bool probesOn = gpu.Probes is { Enabled: true } || gpu.ProbeGi is { Enabled: true };
        bool tracedSun = options.TracedSun && gpu.Shadow is { Enabled: true, Meitou: true };
        gpu.GiWanted = probesOn || tracedSun || options.LampShadows || gpu.GiDebug > 0;
        if (gpu.Probes is { } probesActive) probesActive.Active = gpu.GiActive;
        var objects = f.Render.Objects ? gpu.Objects : null;
        if (gpu.Gi is { } gi && gpu.GiActive) UpdateGiScene(ref f, gi, objects);

        if (gpu.ProbeGi is { } probeGi)
        {
            probeGi.Active = gpu.GiActive;
            probeGi.Rays = f.Post.Options.GiMoreRays ? GiProbes.MaxRays : GiProbes.DefaultRays;
            probeGi.BounceIntensity = f.Post.Options.GiBounceIntensity;
            probeGi.BounceSaturation = f.Post.Options.GiBounceSaturation;
            probeGi.CloudShadows = f.Post.Options.GiCloudShadowing;
            bool lampShadows = f.Post.Options.LampShadows && f.Post.GiResolve > 0 && gpu.Lamps is { Grid.W: > 0 };
            bool casters = gpu.Traced || lampShadows;
            probeGi.SetCasters(casters, casters || f.Post.CharacterOcclusionWanted, GiCasterRange(ref f), f.Render.TerrainPixelScale);
            probeGi.SetGrass(gpu.Traced && f.Post.Options.TracedGrass, TracedReach(ref f), gpu.InteriorMask?.Cuts ?? []);
            if (gpu.GiActive)
            {
                long metal = GiDiagnostics.Now();
                var foliage = gpu.Foliage is { Enabled: true } shown ? shown : null;
                var focus = gpu.Objects?.GiInteriorFocus(f.Camera.Target);
                probeGi.Update(f.Eye, gpu.Terrain.Snapshot(), objects, foliage, gpu.Lamps, gpu.FogVolumes, focus, gpu.Characters);
                if (gpu.Traced && gpu.Shadow is { TracedVolume: not null } volumeShadow)
                {
                    probeGi.TraceSunVolume(volumeShadow);
                    f.Post.TracedSunMap = volumeShadow.TracedSunMap;
                }
                GiDiagnostics.Lap(ref metal, GiDiag.CpuMetalGi);
                StageClock.Sub("gi metal");
            }
        }
    }

    /// <summary>
    /// The lamps for this frame: the moving ones (the lanterns characters carry among them), the room hull's margin, the visibility cache, then
    /// their update.
    /// </summary>
    static void UpdateLamps(ref FrameState f)
    {
        var gpu = f.Gpu;
        if (gpu.Lamps is { } lamps)
        {
            lamps.Moving.Clear();
            if (lamps.DebugCarried is { } debugCarried) lamps.Moving.Add(debugCarried);
            gpu.Characters?.CollectLamps(lamps.Moving);   // the lanterns characters carry, where this update posed them
            lamps.Moving.AddRange(gpu.PhotoLights);       // photo mode's own lights
            lamps.Moving.AddRange(gpu.ModLamps);          // the mods' lamps and those of the building sites they draw
        }

        // With the lamps traced the rays stop their light at the walls: the room's hull would only trim the wall round a door into a dark polygon.
        bool tracedLamps = gpu.PostChain is { Options.LampShadows: true, GiResolve: > 0 };
        if (gpu.Lamps is { } hull) hull.RoomMargin = tracedLamps ? WorldLamps.TracedRoomMargin : WorldLamps.RoomSurfaceMargin;

        // The lamps' visibility cache: while their shadows are on and the traced scene exists.
        if (gpu.Lamps is { } tiledLamps)
        {
            bool tiled = Gi.LampTiles.Enabled && tracedLamps && gpu.GiActive && gpu.Gi is not null;
            if (tiled) gpu.LampTiles ??= new Gi.LampTiles(gpu.Post!.Gpu);
            tiledLamps.Tiles = tiled ? gpu.LampTiles : null;
            if (tiled) gpu.LampTiles!.BeginFrame(f.Eye, gpu.Gi);
        }

        gpu.Lamps?.Update(f.Eye, gpu.Objects, WorldLights.DaylightFactor(f.Hour, f.Scene.Clock.Sunrise, f.Scene.Clock.Sunset));
    }

    /// <summary>
    /// The global illumination's traced scene for this eye, the lamps' visibility cache and the traced sun's volume from it, then the probes.
    /// </summary>
    static void UpdateGiScene(ref FrameState f, Gi.GiScene gi, WorldObjectRenderer? objects)
    {
        var gpu = f.Gpu;
        var heights = gpu.Terrain.Snapshot();
        var ctx = f.Post.Context as GpuContext;   // the GI diagnostics' GPU spans (MEITOU_GI_DIAG)
        SetGiSceneInputs(ref f, gi);
        long cpu = GiDiagnostics.Now();
        var span = GiDiagnostics.Begin(ctx);
        gi.Update(f.Eye, heights, objects, gpu.Foliage is { Enabled: true } giFoliage ? giFoliage : null, gpu.Lamps, gpu.Characters, f.Camera.Target);
        GiDiagnostics.End(ctx, span, GiDiag.GpuGiScene);
        GiDiagnostics.Lap(ref cpu, GiDiag.CpuGiScene);

        FillLampTiles(gpu, gi, ctx);
        RunTracedSunVolume(ref f, gi, ctx);
        StageClock.Sub("gi scene");

        if (gpu.Probes is { Enabled: true } probes)
        {
            cpu = GiDiagnostics.Now();
            span = GiDiagnostics.Begin(ctx);
            probes.Update(gi, f.Eye, heights, gpu.Lamps, gpu.FogVolumes, gpu.Objects?.GiInteriorFocus(f.Camera.Target));
            GiDiagnostics.End(ctx, span, GiDiag.GpuProbes);
            GiDiagnostics.Lap(ref cpu, GiDiag.CpuProbes);
        }
        StageClock.Sub("gi blend");
    }

    /// <summary>
    /// The lamps' visibility cache from this frame's traced scene, when the lamps keep one.
    /// </summary>
    static void FillLampTiles(WorldGpu gpu, Gi.GiScene gi, GpuContext? ctx)
    {
        if (gpu.Lamps is not { Tiles: { } lampTiles } tileLamps) return;

        long cpu = GiDiagnostics.Now();
        var span = GiDiagnostics.Begin(ctx);
        lampTiles.Fill(gi, tileLamps);
        tileLamps.RefreshTiles();
        GiDiagnostics.End(ctx, span, GiDiag.GpuLampTiles);
        GiDiagnostics.Lap(ref cpu, GiDiag.CpuLampTiles);
        StageClock.Sub("lamp tiles");
    }

    /// <summary>
    /// The traced sun's volume for what draws no traced pixel, before anything reads it (the reflection first).
    /// </summary>
    static void RunTracedSunVolume(ref FrameState f, Gi.GiScene gi, GpuContext? ctx)
    {
        var gpu = f.Gpu;
        if (!gpu.Traced || gpu.Shadow is not { TracedVolume: not null } volumeShadow || gpu.Post is not { } volumePost) return;

        long cpu = GiDiagnostics.Now();
        var span = GiDiagnostics.Begin(ctx);
        gpu.TracedSunVolume ??= new Gi.TracedSunVolume(volumePost.Gpu);
        gpu.TracedSunVolume.Run(gi, volumeShadow, f.Light.SunDirection);
        f.Post.TracedSunMap = volumeShadow.TracedSunMap;
        GiDiagnostics.End(ctx, span, GiDiag.GpuSunVolume);
        GiDiagnostics.Lap(ref cpu, GiDiag.CpuSunVolume);
        StageClock.Sub("traced sun volume");
    }

    /// <summary>
    /// What the traced scene's update reads this frame: the interior cuts, the lamps' shadows, the skin table, the grass's reach and shadows, the
    /// casters' range and the pixel scale.
    /// </summary>
    static void SetGiSceneInputs(ref FrameState f, Gi.GiScene gi)
    {
        var gpu = f.Gpu;
        gi.InteriorCuts = gpu.InteriorMask?.Cuts ?? [];
        gi.LampShadows = gpu.Post is { Options.LampShadows: true, GiResolve: > 0 } && gpu.Lamps is { Grid.W: > 0 };
        gi.TraceCharacters = gpu.Post is { CharacterOcclusionWanted: true };
        gi.SkinTable = gpu.Characters?.SkinTable ?? 0;
        gi.GrassReach = TracedReach(ref f);
        gi.GrassShadows = gpu.Post?.Options.TracedGrass ?? true;
        gi.Range = GiCasterRange(ref f);
        gi.PixelsPerRadian = f.Render.TerrainPixelScale;
    }

    /// <summary>
    /// How far the traced scene's objects cast: traced, as far as the rays reach (the probes see them too); else the probes' range.
    /// </summary>
    static float GiCasterRange(ref FrameState f)
    {
        var gpu = f.Gpu;

        // Through a lens longer than the game's what is far is drawn large, so the casters reach as much further (to 24000 at most: past it stand
        // distant meshes).
        float lens = Meitou.Data.Ogre.MeshLod.LensFactor(f.Camera.FieldOfView);
        if (!gpu.Traced || gpu.Shadow is not { } reach) return Gi.GiScene.ProbeRange;

        float range = reach.TracedRange;
        return Math.Max(Gi.GiScene.ProbeRange, lens < 1 ? Math.Max(range, Math.Min(range / lens, 24000)) : range);
    }

    /// <summary>
    /// <c>--debug-shadows 4</c>: whether this frame traces the sun, and what decides it (every 120th frame).
    /// </summary>
    static void LogTraced(ref FrameState f, bool traced)
    {
        var gpu = f.Gpu;
        string shadows = gpu.Shadow is { Enabled: true } s
            ? s.Meitou ? "meitou" : "faithful"
            : "off";
        string scene = gpu.Gi?.Top is null ? "none" : "ready";
        Console.WriteLine($"traced    {(traced ? "on" : "off")}: switch {gpu.Post?.Options.TracedSun}, gi resolve {gpu.Post?.GiResolve}, "
            + $"shadows {shadows}, scene {scene}, traced cascades {gpu.Shadow?.TracedCascades} to view depth {gpu.Shadow?.TracedDepth:0}, "
            + $"grass reach {gpu.Gi?.GrassReach:0}");
    }

    /// <summary>
    /// How far from the eye the traced sun's grass reaches (docs/render-shadows.md "Traced sun"): all the grass drawn, as KenshiNative traces every live
    /// grass page, within the rays' end taken to the frame's corners. Without the traced sun, 0 (the grass keeps its least reach for the lamps).
    /// </summary>
    static float TracedReach(ref FrameState f)
    {
        if (!f.Gpu.Traced || f.Gpu.Shadow is not { TracedDepth: > 0 } shadow) return 0;

        float tanY = MathF.Tan(f.Camera.FieldOfView * 0.5f), tanX = tanY * f.RenderWidth / Math.Max(f.RenderHeight, 1);
        float rays = shadow.TracedDepth * MathF.Sqrt(1 + tanX * tanX + tanY * tanY);
        return f.Gpu.Foliage is { } foliage ? MathF.Min(rays, foliage.GrassDrawnRange) : rays;
    }

    /// <summary>
    /// The "blood" stage's ground part: the blood on the ground near the eye (docs/game/blood-decals.md), before any terrain draw reads it.
    /// </summary>
    static void RecordBlood(ref FrameState f)
    {
        var gpu = f.Gpu;
        float aspect = f.RenderWidth / (float)Math.Max(f.RenderHeight, 1);
        if (gpu.Decals is { } decals && gpu.DecalStore is { } decalStore)
        {
            var frustum = WorldCamera.FrustumPlanes(f.Camera.View * f.Camera.Projection(aspect, f.Camera.ClipNear, f.Camera.ViewDistance));
            decals.UnderPressure = gpu.Guard?.Pressure == true;
            decals.Objects = gpu.Objects;
            decals.Record(decalStore, f.Eye, f.Camera.Target, frustum, gpu.Terrain.Bounds);
        }

        gpu.Terrain.RecordMaterialCache(f.Eye, f.Camera.Target, f.Camera.FieldOfView, aspect, f.RenderHeight);
        gpu.Terrain.Decals = gpu.DecalStore is null ? null : gpu.Decals;
        RecordTrails(gpu, f.Camera.Target);
    }

    /// <summary>
    /// The ground trails round what the camera looks at (docs/render-terrain.md "Ground trails"; not the eye, which zooming moves), worn by the
    /// weather, before any terrain draw reads them.
    /// </summary>
    static void RecordTrails(WorldGpu gpu, Vector3 focus)
    {
        var trails = TerrainTrails.Enabled ? gpu.Trails : null;
        gpu.Terrain.Trails = trails;
        if (trails is null) return;

        trails.Imprints = gpu.Characters;
        var weather = gpu.Weather;
        trails.Record(focus, weather?.Times.Game ?? 0, WeatherSurfaces.RainAmount(gpu.Surfaces?.Rain ?? 0), weather?.State.WindSpeed ?? 0);
    }

    #endregion

    #region Reflection and sky

    /// <summary>
    /// The "reflection" stage: the mirrored scene into the water reflection's own framebuffer (it restores the bound one), before the main pass;
    /// then the water's FFT, before the scene's render pass (Metal records compute in the same command buffer).
    /// </summary>
    static void DrawReflection(ref FrameState f)
    {
        var gpu = f.Gpu;
        var render = f.Render;
        var light = f.Light;

        // Level 0: no pass, the water shows the sky colour.
        // Under water the underwater pass shows no reflection (DrawUnderwater): no mirrored scene.
        bool reflecting = f.Reflecting = render.Water && render.SurfaceHiddenOutside is null && render.Reflections && gpu.Water is not null
            && gpu.Reflection is { Level: > 0 } && !IsUnderwater(in f);
        if (gpu.Reflection is { } setup)
        {
            setup.FaithfulShadows = gpu.Shadow is { Meitou: false };
            setup.Shadow = gpu.Shadow;
            setup.MaxDistance = gpu.Sky.HazeDistance * setup.Range;
            setup.HideDistance = gpu.FogVolumes?.AtmosphereDistance;
            setup.WaterDistance = gpu.Sky.HazeCompleteDistance;
            setup.FogVolumes = gpu.Water is { Meitou: true } && gpu.FogVolumes is { UsedData: > 0 };
        }

        // The mirrored scene keeps the flat ambient: the probes' light is not worth a second view's reads in a blurred reflection
        // (docs/render-gi.md).
        if (gpu.Probes is { } reflectedProbes) reflectedProbes.InReflection = reflecting && !reflectedProbes.Reflected;
        if (gpu.ProbeGi is { } metalReflected) metalReflected.InReflection = reflecting;
        if (reflecting)
        {
            f.Post.Context.BeginTransientPhase(TransientPhase.Reflection);
            bool anything = gpu.Objects is not null || gpu.Characters is not null || gpu.Foliage is not null;
            gpu.Reflection!.Render(f.Camera, f.RenderWidth, f.RenderHeight, gpu.Sky, f.Colours, light, gpu.Terrain, render,
                anything ? (vp, e, frustum) => DrawReflectedScene(gpu, render, light, vp, e, frustum) : null);
        }
        if (gpu.Probes is not null) gpu.Probes.InReflection = false;
        if (gpu.ProbeGi is not null) gpu.ProbeGi.InReflection = false;

        // What the reflection's rect learnt for the water pass: the nearest water in view (also estimated cheaply when reflections are off so
        // inland views on Low skip unnecessary scene depth copies).
        if (gpu.Water is { } gated)
        {
            gated.NearestWater = reflecting ? gpu.Reflection!.NearestWater
                : render.Water && render.SurfaceHiddenOutside is null && !IsUnderwater(in f) && gpu.Reflection is { } probe
                    ? probe.EstimateNearestWater(f.Camera, f.RenderWidth, f.RenderHeight, gpu.Terrain)
                    : float.NaN;
            gated.ReflectionWarm = reflecting && gpu.Reflection!.Warm;
        }
        gpu.Water?.PrepareFrame();
    }

    /// <summary>
    /// The reflection's scene by its level (docs/formats/settings.md): 2 characters, 3 buildings (and the map features, which are not told apart),
    /// 4 everything else (foliage). Characters still reflect when the debug object switch is off.
    /// </summary>
    static void DrawReflectedScene(WorldGpu gpu, WorldRenderOptions render, WorldLighting light, Matrix4x4 vp, Vector3 e, Vector4[] frustum)
    {
        var reflection = gpu.Reflection!;
        if (reflection.Level >= 3 && render.Objects && gpu.Objects is { } objects)
        {
            float distance = objects.ObjectDistance, landmarks = objects.LandmarkDistance;
            float bias = objects.LodBias;
            objects.LodBias = bias * reflection.ObjectLodBias;
            objects.ObjectDistance = Math.Min(distance, reflection.ObjectReach);
            objects.LandmarkDistance = Math.Min(landmarks,
                reflection.ObjectReach);   // the mirrored scene has no landmarks beyond the reflection's own object range
            objects.StandInDistance = distance;   // stand-ins start where the scene's do, not at the reflection's shorter reach (#668)
            objects.MirrorCull = reflection.CullToWater ? reflection.MayShow : null;
            objects.AllFloors = true;   // the game shows every floor in the water reflection (docs/formats/zones.md "Interior view")
            objects.InReflection = true;

            objects.Draw(vp, e, frustum, render, light.SunDirection, light.FogColour, light.FogDistance, gpu.Terrain);

            objects.InReflection = false;
            objects.AllFloors = false;
            objects.MirrorCull = null;
            reflection.Lap(2);
            StageClock.Sub("refl up to objects");
            objects.ObjectDistance = distance;
            objects.LandmarkDistance = landmarks;
            objects.StandInDistance = 0;
            objects.LodBias = bias;
        }

        if (reflection.Level >= 4 && render.Objects && gpu.Foliage is { } foliage)
        {
            foliage.InReflection = true;
            foliage.Draw(vp, e, frustum, render, light.SunDirection, light.FogColour, light.FogDistance, gpu.Terrain, grass: false,
                    maxRange: reflection.FoliageReach);
            foliage.InReflection = false;
        }

        reflection.Lap(3);
        StageClock.Sub("refl foliage");

        // Level 2 is the game's characters layer. They are drawn after the opaque objects and foliage as in the
        // main view, and without the main view's fog cull (the reflection's own range/HideDistance handles that).
        if (reflection.Level >= 2 && gpu.Characters is { } characters)
        {
            characters.FogCull = null;
            characters.InteriorObjects = null;
            characters.Draw(vp, e, frustum, light.SunDirection, light.FogColour, light.FogDistance);
            reflection.Lap(2);
            StageClock.Sub("refl characters");
        }

        var reflectedObjects = reflection.Level >= 3 && render.Objects
            ? $"{gpu.Objects?.DrawnInstances ?? 0} objects ({gpu.Objects?.DrawnTriangles ?? 0:N0} triangles, {gpu.Objects?.DrawCalls ?? 0} calls)"
            : "no objects (level < 3)";
        var reflectedFoliage = reflection.Level >= 4 && render.Objects
            ? $"{gpu.Foliage?.DrawnInstances ?? 0} foliage meshes ({gpu.Foliage?.DrawCalls ?? 0} calls)" : "";
        var reflectedPeople = reflection.Level >= 2 ? $"{gpu.Characters?.DrawnCharacters ?? 0} characters" : "no characters (level < 2)";
        reflection.SceneStats = $"{reflectedPeople}, {reflectedObjects}{(reflectedFoliage.Length > 0 ? $", {reflectedFoliage}" : "")}";
    }

    /// <summary>
    /// The "sky-draw" stage: the scene's pass host opened on its targets, cleared to the fog colour and the scene depth's clear (the rendering's load
    /// ops, <see cref="DepthConvention.Clear"/>), the interior masks, and the clouds' images; the sky itself is drawn by <see cref="DrawSkyBehind"/>.
    /// </summary>
    static void DrawSky(ref FrameState f)
    {
        var gpu = f.Gpu;
        var post = f.Post;
        var camera = f.Camera;

        // The scene's passes are a native host that hands its guests the targets and state (phase 8 stage 3); wave 4 (docs/renderer-native.md 6):
        // its rendering takes secondaries, the guests' segments recorded on the job threads when it ends.
        var host = f.Host = gpu.Scene ??= new SceneHost(post.Context);
        float aspect = f.Aspect = f.Width / (float)Math.Max(f.Height, 1);
        var view = f.View = camera.View;

        // Rotation only: with the eye's world position in the matrix, the directions rebuilt from it lose float
        // precision far from the origin and the sky blurs.
        var rotation = f.Rotation = view with { M41 = 0, M42 = 0, M43 = 0 };

        // The eye-relative views (positions less f.Eye) from the precise eye: f.Eye is its float rounding, the rest a translation of under half a
        // float step.
        f.RelativeRotation = Matrix4x4.CreateTranslation(-f.EyeResidual) * rotation;
        var skyProjection = rotation * Jitter.Apply(camera.Projection(aspect, 1, 1000), f.Jitter, f.RenderWidth, f.RenderHeight);

        // The fog volume pass runs over this view's sky exactly when volumes are in view (RunFogVolumes below), so the march may leave out what they
        // hide. With the placed fog block hiding the sky in every direction of the view, neither the sky nor its clouds can show: the clear colour
        // stands in.
        bool surfaceHidden = f.Render.SurfaceHiddenOutside is not null;
        bool skyHidden = surfaceHidden || gpu.Sky.Clouds.SkyFogSkip && gpu.FogVolumes is { SkyHidden: true };
        if (skyHidden) gpu.Sky.Clouds.SkipMainSky();
        else gpu.Sky.PrepareClouds(skyProjection, f.RenderWidth, f.RenderHeight, gpu.Sky.Eye, fogVolumes: gpu.FogVolumes is { UsedData: > 0 });

        RecordInteriorMask(ref f);

        // The terrain's resolved colour's targets (DrawSceneTerrain) are made outside the scene's pass, as the gate there asks for them.
        if (gpu.Post is { } groundSidePost) groundSidePost.GroundSideScene = GroundSideScene(gpu);
        if (TerrainLateColour.Enabled) post.MakeTerrainResolveTargets(gpu.Terrain.ReliefPassWanted);
        post.Context.BeginTransientPhase(TransientPhase.OpaqueScene);
        if (gpu.TexFeedback is { Enabled: true } texFb)
        {
            texFb.BeginScene();
            if (texFb.ActiveThisFrame)
            {
                var clearCmd = post.Context.BeginNative("texture feedback clear");
                texFb.RecordClear(clearCmd);
                post.Context.EndNative(clearCmd);
            }
        }

        // Alpha 0: no character (the SSAO mask). With the surface hidden the void around the building is black.
        var fog = surfaceHidden ? Vector3.Zero : f.Light.FogColour;
        host.Open(5, post.WithShadingRate(post.SceneTargets), new ClearColour(fog.X, fog.Y, fog.Z, 0), clearDepth: true);
        (f.SkyProjection, f.SkyShown) = (skyProjection, !skyHidden);
        if (!skyHidden && !SkyBehindScene) gpu.Sky.Draw(skyProjection, f.Colours);
    }

    /// <summary>
    /// The scene's sky is drawn after its opaque surfaces, where none was drawn (<c>MEITOU_SKY_FIRST=1</c>: before them, over the whole view, for
    /// comparing).
    /// </summary>
    public static bool SkyBehindScene { get; set; } = Environment.GetEnvironmentVariable("MEITOU_SKY_FIRST") != "1";

    /// <summary>
    /// The sky and its clouds behind the finished opaque scene, where no surface was drawn (the depth still the cleared one): drawn first it shaded
    /// every pixel of the view, also under the ground and the buildings (docs/render-sky.md). Before anything reads the scene's colour: the traced
    /// sun, the water, the reflections.
    /// </summary>
    static void DrawSkyBehind(ref FrameState f)
    {
        if (!f.SkyShown || !SkyBehindScene) return;

        f.Host.Stage(5);
        f.Gpu.Sky.Draw(f.SkyProjection, f.Colours, behind: true);
        StageClock.Lap(5);
    }

    #endregion

    #region Scene

    /// <summary>
    /// The frames <see cref="MarkTracedSun"/> has seen under <c>--debug-shadows 4</c>: <see cref="LogTraced"/> writes every 120th.
    /// </summary>
    static int s_tracedLogs;

    /// <summary>
    /// The interior masks with the scene's camera, before the scene's passes (the terrain reads them).
    /// </summary>
    static void RecordInteriorMask(ref FrameState f)
    {
        var gpu = f.Gpu;
        var post = f.Post;
        var camera = f.Camera;
        if (f.Render.Objects && gpu.Objects is { } objects)
        {
            gpu.InteriorMask ??= new InteriorMaskRenderer(post.Context, objects);
            var projection = Jitter.Apply(camera.Projection(f.Aspect, camera.ClipNear, camera.ViewDistance), f.Jitter, f.RenderWidth, f.RenderHeight);
            gpu.InteriorMask.Record(f.RelativeRotation * projection, f.Eye, post.RenderWidth, post.RenderHeight);
            objects.Masks = gpu.InteriorMask;
        }
        else gpu.InteriorMask?.Record(default, f.Eye, 0, 0);
    }

    /// <summary>
    /// The scene's camera: its range, and its projections (plain, jittered by the upscaler, with the view).
    /// </summary>
    readonly record struct SceneView(float Near, float Far, Matrix4x4 Projection, Matrix4x4 Jittered, Matrix4x4 ViewProjection, Vector4[] Frustum);

    /// <summary>
    /// The scene from the near plane to the view distance over one depth (<see cref="DepthConvention"/>): terrain, objects, foliage, the terrain's
    /// late colour and the debris, the surface blood, the characters, the water; each its own stage. The jobs recorded and run at the end.
    /// </summary>
    static void DrawScene(ref FrameState f)
    {
        var s = BeginScene(ref f);
        var gpu = f.Gpu;

        // Prints need only the terrain depth. Blood on walls and objects also needs the static scene's depth.
        bool surfaceBlood = gpu.Decals is { Surfaces: true, SurfaceCount: > 0 } bloodDecals
            && gpu.DecalStore is not null && bloodDecals.SurfacesNear(f.Eye, s.Frustum);
        bool projectedBlood = surfaceBlood || gpu.Decals?.FootprintsNear(f.Eye, s.Frustum) == true;

        bool traced = MarkTracedSun(ref f);
        bool apart = MarkContactSun(gpu, traced);
        bool lampReceivers = MarkLampReceivers(gpu);
        f.LampsInView = gpu.Lamps is { Grid.W: > 0 } inView && inView.AnyInFrustum(s.Frustum);
        bool lampsApart = MarkLampsApart(ref f);

        DrawSceneTerrain(ref f, s);
        if (projectedBlood) CaptureDepth(ref f, 7, gpu.Decals!.CaptureTerrainDepth);
        DrawSceneObjects(ref f, s);
        if (surfaceBlood) CaptureDepth(ref f, 8, gpu.Decals!.CaptureStaticDepth);
        DrawSceneFoliage(ref f, s);
        DrawSceneLate(ref f, s);
        if (projectedBlood) DrawSurfaceBlood(ref f, s);
        DrawSceneCharacters(ref f, s);
        if (lampReceivers && gpu.Probes is { } receivers) receivers.LampReceivers = false;
        if (lampReceivers && gpu.ProbeGi is { } metalReceivers) metalReceivers.LampReceivers = false;
        DrawSkyBehind(ref f);
        if (traced) TraceSun(ref f, s);
        if (apart) RunContactSunApart(ref f);
        if (lampsApart) AddLampsApart(ref f);
        DrawWater(ref f, s.Near, s.Far, s.ViewProjection, f.RelativeRotation * s.Jittered);
        KeepParticleViews(ref f, s);
        CloseScene(f.Host);
    }

    /// <summary>
    /// Whether the rays take the sun over in this frame's main view; if so the probes leave it out of the colours (kenshiLight) until
    /// <see cref="TraceSun"/>. Logs the decision under <c>--debug-shadows 4</c>.
    /// </summary>
    static bool MarkTracedSun(ref FrameState f)
    {
        var gpu = f.Gpu;

        // What the rays take over leaves the colours (kenshiLight) from here to TraceSun: the main view's opaque scene.
        bool traced = gpu.Traced && gpu.Gi is { Top: not null } && gpu.Shadow is { TracedCascades: > 0 } && gpu.Probes is not null;
        if (traced) gpu.Probes!.Traced = true;

        // Metal's probes: their own scene and flag.
        if (gpu.Traced && gpu.ProbeGi is { TracedReady: true } probeGi && gpu.Shadow is { TracedCascades: > 0 })
        {
            probeGi.Traced = true;
            traced = true;
        }

        if (gpu.DebugShadows == 4 && s_tracedLogs++ % 120 == 0) LogTraced(ref f, traced);
        return traced;
    }

    /// <summary>
    /// Whether the contact shadows' sun is drawn apart this frame (not while <paramref name="traced"/>); if so the probes leave it out of the
    /// colours until <see cref="RunContactSunApart"/>.
    /// </summary>
    static bool MarkContactSun(WorldGpu gpu, bool traced)
    {
        // The contact shadows' sun (PostProcess.ContactSun) leaves the colours the same way, with its cascades, until ContactSun puts it back.
        bool apart = !traced && gpu.Post is { ContactSunReady: true } && gpu.Probes is not null;
        if (apart) gpu.Probes!.SunApart = true;
        return apart;
    }

    /// <summary>
    /// Whether the characters mark themselves as the traced lamps' and occlusion's receivers this frame; if so the probes are told until the
    /// characters are drawn.
    /// </summary>
    static bool MarkLampReceivers(WorldGpu gpu)
    {
        // The traced lamps' shadows fall on the characters too, which mark themselves as receivers while the pass will run
        // (PostProcess.RunLampShadows). The same mark makes them the receivers of their traced occlusion (PostProcess.RunCharacterOcclusion).
        bool lampShadows = gpu.Post is { Options.LampShadows: true, GiResolve: > 0 } && gpu.Lamps is { Grid.W: > 0 };
        bool lampReceivers = gpu.Gi is { Top: not null } && gpu.Probes is not null
            && (lampShadows || gpu.Post is { CharacterOcclusionWanted: true });
        if (lampReceivers) gpu.Probes!.LampReceivers = true;

        // Metal's probes: their own scene and flag.
        bool metalShadows = gpu.PostChain is { Options.LampShadows: true, GiResolve: > 0 } && gpu.Lamps is { Grid.W: > 0 };
        bool metalReceivers = metalShadows || gpu.PostChain is { CharacterOcclusionWanted: true };
        if (metalReceivers && gpu.ProbeGi is { TracedReady: true } probeGi)
        {
            probeGi.LampReceivers = true;
            lampReceivers = true;
        }

        return lampReceivers;
    }

    /// <summary>
    /// Whether linear lighting's lamps are written apart this frame (docs/render-lights.md "Linear lighting": the scene's targets hold their light and
    /// lamps are near); if so the lit fragments write them apart (<see cref="LightModel.Apart"/>) until <see cref="AddLampsApart"/>.
    /// </summary>
    static bool MarkLampsApart(ref FrameState f)
    {
        f.OpaqueLit = false;
        bool apart = LightModel.Linear && !f.Post.SceneTargets.Extra3.IsNull && f.LampsInView;
        LightModel.Apart = apart;
        return apart;
    }

    /// <summary>
    /// Linear lighting's lamps onto the opaque scene before the water copies it: the pass closes for the GI resolve, the lamps' traced shadows and the
    /// characters' gathered light (their light is what the lamps add to, and the shadows come off the lamps' own), then the lamps are added, and it
    /// opens again for the water.
    /// </summary>
    static void AddLampsApart(ref FrameState f)
    {
        f.Host.Close();
        FinishOpaqueLight(ref f);
        f.Post.RunLinearLight();
        LightModel.Apart = false;
        StageClock.Lap(StageClock.LampShadows, "linear lamps");
        f.Host.Open(9, f.Post.WithShadingRate(f.Post.SceneTargets));
    }

    /// <summary>
    /// The contact shadows' sun put back over the opaque scene: the pass closes for it and opens again for the water.
    /// </summary>
    static void RunContactSunApart(ref FrameState f)
    {
        var gpu = f.Gpu;
        gpu.Probes!.SunApart = false;
        f.Host.Close();
        gpu.Post!.RunContactSun();
        f.Host.Open(9, gpu.Post.WithShadingRate(gpu.Post.SceneTargets));
        StageClock.Lap(14, "contact sun");
    }

    /// <summary>
    /// The traced sun (docs/render-shadows.md "Traced sun"): over the opaque scene, before the water copies it to refract: the pass closes for the
    /// rays and the sun they let through, and opens again for the water.
    /// </summary>
    static void TraceSun(ref FrameState f, in SceneView s)
    {
        var gpu = f.Gpu;
        long cpu = GiDiagnostics.Now();
        if (gpu.ProbeGi is { } probeGi)
        {
            probeGi.Traced = false;
            f.Host.Close();
            probeGi.TraceSun(f.Post, f.Light.SunDirection);
            f.Host.Open(9, f.Post.SceneTargets);
            GiDiagnostics.Lap(ref cpu, GiDiag.CpuTracedSun);
            StageClock.Lap(14, "traced sun");
            return;
        }

        var post = gpu.Post!;
        gpu.Probes!.Traced = false;
        f.Host.Close();
        gpu.TracedSun ??= new Gi.TracedSunPass(post.Gpu);
        post.RunTracedSun(gpu.TracedSun, gpu.Gi!, post.SceneToEye, f.Light.SunDirection);
        f.Host.Open(9, post.WithShadingRate(post.SceneTargets));
        GiDiagnostics.Lap(ref cpu, GiDiag.CpuTracedSun);
        StageClock.Lap(14, "traced sun");   // the gi stage's, as the resolve
    }

    /// <summary>
    /// The scene's projection to the post chain (after its camera: the reprojection needs both) and its views, with the motion vectors attached. The
    /// host <see cref="DrawSky"/> opened stays open: one depth, no second pass.
    /// </summary>
    static SceneView BeginScene(ref FrameState f)
    {
        var post = f.Post;
        var camera = f.Camera;
        float near = camera.ClipNear, far = camera.ViewDistance;
        post.SetCamera(f.Eye, f.View, camera.FieldOfView, f.Aspect, f.EyeResidual);
        post.BeginScene(near, far, camera.FieldOfView, f.Aspect);
        post.Options.LensFocus = camera.FocusDistance ?? camera.Distance;
        post.Options.LensAutoFocus = camera.FocusDistance is null;
        post.Options.LensAperture = camera.Aperture ?? post.Options.DofAperture;
        f.Gpu.Terrain.BeginFrame();

        var projection = camera.Projection(f.Aspect, near, far);
        var jittered = Jitter.Apply(projection, f.Jitter, f.RenderWidth, f.RenderHeight);
        var viewProjection = f.View * jittered;
        var s = new SceneView(near, far, projection, jittered, viewProjection, WorldCamera.FrustumPlanes(viewProjection));

        // the traced shadows' reconstruction
        if (Matrix4x4.Invert(f.Rotation * jittered, out var toEye))
        {
            if (f.Gpu.Post is { } tracedPost) tracedPost.SceneToEye = toEye;
            if (f.Gpu.ProbeGi is { } probeGi) probeGi.SceneToEye = toEye;
        }
        AttachMotion(ref f, s.ViewProjection, f.View * projection, s.Frustum, f.RelativeRotation * jittered, f.RelativeRotation * projection);
        return s;
    }

    /// <summary>
    /// Records the scene's jobs and executes them: the render thread's share (the fork-join) counts as "water", the last stage of the host.
    /// </summary>
    static void CloseScene(SceneHost host)
    {
        if (!host.IsOpen) return;
        host.Close();
        StageClock.Lap(9);
    }

    /// <summary>
    /// Closes the pass for <paramref name="capture"/> of the scene depth so far, and opens it again counting towards <paramref name="stage"/>.
    /// </summary>
    static void CaptureDepth(ref FrameState f, int stage, Action<GpuTexture> capture)
    {
        f.Host.Close();
        capture(f.Post.SceneDepth);
        f.Host.Open(stage, f.Post.WithShadingRate(f.Post.SceneTargets));
    }

    /// <summary>
    /// The terrain; its colour comes after the foliage (<see cref="DrawSceneLate"/>) when late colour is on.
    /// </summary>
    static void DrawSceneTerrain(ref FrameState f, in SceneView s)
    {
        var terrain = f.Gpu.Terrain;
        f.Host.Stage(6);
        f.TerrainColour = null;
        if (f.Render.SurfaceHiddenOutside is not null)
        {
            terrain.PrepareFrame(s.ViewProjection, f.Eye, f.Render, f.Light, f.RelativeRotation * s.Jittered);
            StageClock.Lap(6);
            return;
        }
        terrain.FogCull = f.Gpu.FogVolumes;
        terrain.InteriorCut = f.Gpu.InteriorMask;

        // The resolved colour (IWorldPostChain.TerrainResolveTargets): the patches' prepass in a pass of its own, into the scene's depth (cleared by
        // the scene's pass, which closes for it) and the target that holds the resolve's inputs; DrawSceneLate then shades the patches over the
        // picture, after the relief pass's march where the terrain wants it.
        if (TerrainLateColour.Enabled
            && f.Post.TerrainResolveTargets(terrain.ReliefPassWanted, out var prepass, out var colour, out var relief, out var inputs))
        {
            terrain.ReliefTargets = relief;
            DrawTerrainPrepass(ref f, s, prepass, inputs);
            f.TerrainColour = colour;
        }
        else
        {
            var relative = f.RelativeRotation * s.Jittered;
            terrain.Draw(s.ViewProjection, f.Eye, s.Frustum, f.Render, f.Light, defer: TerrainLateColour.Enabled, relative: relative);
        }

        terrain.InteriorCut = null;
        terrain.FogCull = null;
        StageClock.Lap(6);
    }

    /// <summary>
    /// The terrain patches' prepass for the resolved colour, outside the scene's pass: into <paramref name="prepass"/> with the resolve's
    /// <paramref name="inputs"/>; the scene's pass opens again after it.
    /// </summary>
    static void DrawTerrainPrepass(ref FrameState f, in SceneView s, PassTargets prepass, Post.TerrainResolveIndices inputs)
    {
        var terrain = f.Gpu.Terrain;
        f.Host.Close();
        var own = f.Gpu.TerrainPrepass ??= new SceneHost(f.Post.Context);
        own.Open(6, prepass, new ClearColour(0, 0, 0, 0));
        terrain.ResolveInputs = inputs;
        terrain.Draw(s.ViewProjection, f.Eye, s.Frustum, f.Render, f.Light, defer: true, relative: f.RelativeRotation * s.Jittered);
        own.Close();
        f.Host.Open(6, f.Post.WithShadingRate(f.Post.SceneTargets));
    }

    /// <summary>
    /// The objects, culled by the fog and the interior masks.
    /// </summary>
    static void DrawSceneObjects(ref FrameState f, in SceneView s)
    {
        var gpu = f.Gpu;
        var light = f.Light;
        f.Host.Stage(7);
        if (gpu.Objects is { } objects)
        {
            objects.FogCull = gpu.FogVolumes;
            objects.InteriorCut = gpu.InteriorMask;
            objects.Selected = gpu.HoverOutline is null ? [] : gpu.OutlinedBuildings;   // their draws kept for the outline's masks
            if (f.Render.Objects)
            {
                // The main view blends the see-through items after the scene (DrawSeeThrough) instead of dithering them.
                objects.BlendSeeThrough = true;
                objects.MirrorCull = f.Render.SurfaceHiddenOutside;
                objects.MirrorCullKeep = f.Render.SurfaceHiddenBuilding;
                objects.Draw(s.ViewProjection, f.Eye, s.Frustum, f.Render, light.SunDirection, light.FogColour, light.FogDistance, gpu.Terrain,
                    f.RelativeRotation * s.Jittered);
                objects.BlendSeeThrough = false;
                objects.MirrorCull = null;
                objects.MirrorCullKeep = null;
            }
            objects.FogCull = null;
            objects.InteriorCut = null;
            objects.Selected = [];
        }
        StageClock.Lap(7);
    }

    /// <summary>
    /// The foliage (it reaches 32000+ units at the default x4).
    /// </summary>
    static void DrawSceneFoliage(ref FrameState f, in SceneView s)
    {
        var gpu = f.Gpu;
        var light = f.Light;
        f.Host.Stage(8);
        if (gpu.Foliage is { } foliage && f.Render.SurfaceHiddenOutside is null)
        {
            foliage.FogCull = gpu.FogVolumes;
            foliage.Occlusion = f.Post.OcclusionFor(f.Eye);
            foliage.InteriorCut = gpu.InteriorMask;
            foliage.PrepassView = true;
            foliage.NearFade.BeginView(f.Camera);
            foliage.Draw(s.ViewProjection, f.Eye, s.Frustum, f.Render, light.SunDirection, light.FogColour, light.FogDistance, gpu.Terrain,
                relative: f.RelativeRotation * s.Jittered);
            foliage.NearFade.EndView();
            foliage.PrepassView = false;
            foliage.FogCull = null;
            foliage.Occlusion = default;
            foliage.InteriorCut = null;
        }
        StageClock.Lap(8);
    }

    /// <summary>
    /// The traced scene the terrain-object blend's ground side is traced in (<see cref="Post.PostProcess.RunGroundSide"/>): the scene of the global
    /// illumination while it is kept and the blend is on (<see cref="GroundBandShaders.Enabled"/>), else null.
    /// </summary>
    static Gi.GiScene? GroundSideScene(WorldGpu gpu) => gpu.GiActive && GroundBandShaders.Enabled ? gpu.Gi : null;

    /// <summary>
    /// The terrain colour where nothing nearer covers it (the depth is in from the draw above), and the debris and stuck bolts.
    /// </summary>
    static void DrawSceneLate(ref FrameState f, in SceneView s)
    {
        var gpu = f.Gpu;
        f.Host.Stage(6);
        if (f.TerrainColour is { } terrainColour && gpu.Terrain.ResolvePending)
        {
            // Over the picture, outside the scene's pass: it reads the depth the pass wrote.
            f.Host.Close();
            gpu.Post?.RunGroundSide();
            gpu.Terrain.InteriorCut = gpu.InteriorMask;
            gpu.Terrain.Resolve(terrainColour);
            gpu.Terrain.InteriorCut = null;
            f.Host.Open(6, f.Post.WithShadingRate(f.Post.SceneTargets));
        }
        else
        {
            gpu.Terrain.InteriorCut = gpu.InteriorMask;
            gpu.Terrain.DrawDeferred();
            gpu.Terrain.InteriorCut = null;
        }

        gpu.Terrain.ResolveInputs = null;
        gpu.Terrain.ReliefTargets = null;
        if (gpu.Debris is { } debris)
        {
            var relative = f.RelativeRotation * s.Jittered;
            debris.Draw(CollectionsMarshal.AsSpan(gpu.DebrisPieces), s.ViewProjection, f.Eye, s.Frustum, f.Light,
                look => gpu.Characters is { } chars && chars.SkinOn(look.Race, look.SkinDefault) ? chars.SkinTable : 0, relative);
            if (gpu.BirdPieces.Count > 0)
                debris.Draw(CollectionsMarshal.AsSpan(gpu.BirdPieces), s.ViewProjection, f.Eye, s.Frustum, f.Light, relative: relative);
            if (gpu.BoltPieces.Count > 0)
            {
                debris.Draw(CollectionsMarshal.AsSpan(gpu.BoltPieces), s.ViewProjection, f.Eye, s.Frustum, f.Light,
                    look => gpu.Characters is { } chars && chars.SkinOn(look.Race, look.SkinDefault) ? chars.SkinTable : 0, relative);
            }
        }
        StageClock.Lap(6);
    }

    /// <summary>
    /// Projected blood and footprints over the finished opaque scene, under the characters and the water.
    /// </summary>
    static void DrawSurfaceBlood(ref FrameState f, in SceneView s)
    {
        var post = f.Post;
        f.Host.Close();
        float tanY = MathF.Tan(f.Camera.FieldOfView * 0.5f);
        var jitterClip = new Vector2(2 * f.Jitter.X / f.RenderWidth, 2 * f.Jitter.Y / f.RenderHeight);
        f.Gpu.Decals!.RecordSurfaces(post.SceneColour, post.SceneDepth, s.Near, s.Far, f.Rotation, tanY * f.Aspect, tanY, f.Eye, jitterClip,
            s.Frustum);
        f.Host.Open(6, post.WithShadingRate(post.SceneTargets));
        StageClock.Lap(StageClock.Blood, "blood surfaces");
    }

    /// <summary>
    /// Characters after the opaque geometry: they alone write the scene's alpha (SSAO's character mask), so nothing drawn later may cover them
    /// but water. Their view-projection is the rotation-only one, for positions relative to the eye.
    /// </summary>
    static void DrawSceneCharacters(ref FrameState f, in SceneView s)
    {
        var gpu = f.Gpu;
        var light = f.Light;
        if (gpu.Characters is { } fogCharacters)
        {
            fogCharacters.FogCull = gpu.FogVolumes;
            fogCharacters.InteriorObjects = gpu.Objects;
        }

        f.Post.CharactersDrawn = false;   // none this frame unless some are drawn below
        if (gpu.Characters is not { } characters) return;
        f.Host.Stage(StageClock.Characters);
        characters.BlendSeeThrough = true;
        var relative = f.RelativeRotation * s.Jittered;
        if (characters.VisibilityWanted(f.Post))
        {
            // The visibility buffer (CharacterVisibility): its id pass and resolve run outside the scene's pass, which opens again after them.
            f.Host.Close();
            f.Post.Context.BeginTransientPhase(TransientPhase.Characters);
            characters.DrawVisible(f.Post, StageClock.Characters, s.ViewProjection, f.Eye, s.Frustum, light.SunDirection, light.FogColour,
                light.FogDistance, relative);
            f.Host.Open(StageClock.Characters, f.Post.WithShadingRate(f.Post.SceneTargets));
        }
        else characters.Draw(s.ViewProjection, f.Eye, s.Frustum, light.SunDirection, light.FogColour, light.FogDistance, relative);
        characters.BlendSeeThrough = false;
        f.Post.CharactersDrawn = characters.DrawnCharacters > 0;
        characters.MainViewDrawn();
        StageClock.Lap(StageClock.Characters);   // the colour draw; the motion draw (post chain, upscalers only) laps itself in
    }

    /// <summary>
    /// The scene's views for the weather particles, which come last, after the fog volumes (FinishScene): the game draws them in queue 84, the
    /// volumes in 82. The unjittered pair is for low-resolution particles blended after the upscaler (its output is unjittered).
    /// </summary>
    static void KeepParticleViews(ref FrameState f, in SceneView s)
    {
        // The close particles are those nearer than the camera's near rule (WorldCamera.Near), not the scene's clip plane (ClipNear).
        float near = f.Camera.Near;
        float close = Math.Min(0.5f, near * 0.5f);
        var closeProjection = f.Camera.Projection(f.Aspect, close, near);
        // Eye-relative (the particles' positions are less f.Eye), from the precise eye (RelativeRotation).
        f.ParticleView = f.RelativeRotation * s.Jittered;
        f.ParticleClose = f.RelativeRotation * Jitter.Apply(closeProjection, f.Jitter, f.RenderWidth, f.RenderHeight);
        f.ParticleLow = f.RelativeRotation * s.Projection;
        f.ParticleLowClose = f.RelativeRotation * closeProjection;
        f.ParticleNear = near;
    }

    #endregion

    #region Water and picture

    /// <summary>
    /// The scene's motion vectors: the grass's sway, and the characters' with their view-projection for positions relative to the eye (the rotation
    /// only, exact: the world matrix, with the eye's world position in its translation, has lost the digits far from the origin:
    /// CharacterRenderer.DrawView).
    /// </summary>
    static void AttachMotion(ref FrameState f, Matrix4x4 viewProjection, Matrix4x4 unjittered, Vector4[] frustum, Matrix4x4 relative,
        Matrix4x4 relativeUnjittered)
    {
        var gpu = f.Gpu;
        var post = f.Post;
        if (post.Temporal && gpu.Foliage is { } swaying)
        {
            post.ObjectMotion ??= swaying.DrawGrassMotion;
            swaying.SetMotionCamera(viewProjection, unjittered, f.Eye, frustum, relative, relativeUnjittered);
        }
        gpu.Characters?.AttachMotion(post, gpu.Foliage, viewProjection, unjittered, f.Eye, frustum, relative, relativeUnjittered);

        gpu.Debris?.BeginMotion(post.Temporal);   // the loose pieces' (birds, bolts, thrown bones and limbs) motion rides the characters' pass
        gpu.Objects?.BeginMotion(post.Temporal, f.Eye);
        if (gpu.Characters is { } chars)
        {
            var loose = post.Temporal ? gpu.Debris : null;
            var placed = post.Temporal ? gpu.Objects : null;
            chars.ExtraMotion = loose is null && placed is null
                ? null
                : (t, c) =>
                {
                    loose?.DrawMotion(t, c);
                    placed?.DrawMotion(t, c);
                };
        }
        else if (post.Temporal && (gpu.Debris is not null || gpu.Objects is not null))
        {
            if (!gpu.MeshMotionHooked)
            {
                gpu.MeshMotionHooked = true;
                post.ObjectMotion = t =>
                {
                    gpu.Foliage?.DrawGrassMotion(t);
                    DrawStandaloneMeshMotion(gpu, t);
                };
            }
            (gpu.MeshMotionRelative, gpu.MeshMotionRelativeUnjittered, gpu.MeshMotionEye) = (relative, relativeUnjittered, f.Eye);
            gpu.MeshMotionReady = true;
        }
    }

    /// <summary>
    /// Draws debris and moving world-object motion vectors when <see cref="WorldGpu.Characters"/> is absent (e.g. graphics studio,
    /// <c>--no-population</c> or the world viewer without a crowd).
    /// </summary>
    static void DrawStandaloneMeshMotion(WorldGpu gpu, Post.MotionTargets targets)
    {
        if (!gpu.MeshMotionReady) return;

        gpu.MeshMotionReady = false;
        var camera = MotionCamera.Step(gpu.MeshMotionRelative, gpu.MeshMotionRelativeUnjittered, gpu.MeshMotionEye,
            ref gpu.PreviousMeshMotionRelativeUnjittered, ref gpu.PreviousMeshMotionEye, ref gpu.HavePreviousMeshMotion);
        gpu.Debris?.DrawMotion(targets, camera);
        gpu.Objects?.DrawMotion(targets, camera);
    }

    /// <summary>
    /// Whether the fullscreen underwater pass runs this frame (the eye is below the water surface with Meitou underwater view on).
    /// </summary>
    static bool IsUnderwater(in FrameState f) =>
        f.Render.Water && f.Render.SurfaceHiddenOutside is null && f.Gpu.Water is { } w && w.IsUnderwater(f.Eye);

    /// <summary>
    /// The "water" stage: transparent water refracts the scene and measures its depth through it (water that needs neither takes no copy or pass
    /// restart), then the water itself.
    /// </summary>
    static void DrawWater(ref FrameState f, float near, float far, Matrix4x4 viewProjection, Matrix4x4 relative)
    {
        var gpu = f.Gpu;
        var post = f.Post;
        var host = f.Host;
        bool water = f.Render.Water && f.Render.SurfaceHiddenOutside is null;
        if (water && gpu.Water is { } capturing && capturing.NeedsCapture(near, f.Eye))
        {
            host.Close();

            // When submerged, finish opaque lighting and SSAO on the seabed before the underwater pass replaces the whole frame so above-water
            // silhouettes in the depth buffer never bleed through the underwater fog in FinishScene.
            if (capturing.IsUnderwater(f.Eye))
            {
                FinishOpaqueLight(ref f);
                post.ApplySsao();
                StageClock.Lap(10, "occlusion");
            }
            else
            {
                // The GI resolve first: the water shows the scene it copies here, which must hold the light the ground beside the water will have
                // (PostProcess.RunGiResolve).
                long resolve = GiDiagnostics.Now();
                post.RunGiResolve(early: true);
                GiDiagnostics.Lap(ref resolve, GiDiag.CpuGiResolve);
                StageClock.Lap(14, "gi resolve");
            }
            capturing.CaptureScene(post.SceneColour, post.SceneDepth, near, far);
            host.Open(9, post.WithShadingRate(post.SceneTargets));
        }

        host.Stage(9);
        if (water && gpu.Water is { } drawn)
        {
            drawn.Overcast = Overcast(gpu);
            var reflection = f.Reflecting ? gpu.Reflection : null;
            drawn.Draw(viewProjection, f.Eye, f.Light, f.Colours, f.Time, f.Camera.ViewDistance * 1.5f, reflection, relative);
        }
        StageClock.Lap(9);
    }

    /// <summary>
    /// After the scene's passes, over the finished scene: the GI resolve, the reflections, the Meitou light shafts (docs/render-shafts.md: the haze
    /// darkened where the sun is shadowed along the view, before the fog volumes blend over it), the placed fog volumes, then the SSAO.
    /// </summary>
    static void FinishScene(ref FrameState f)
    {
        // The fullscreen underwater pass already composited the submerged scene and light shafts after FinishOpaqueLight + ApplySsao in DrawWater:
        // running aerial shafts, fog volumes, reflections or SSAO over it stamps above-water horizon silhouettes through the underwater fog. The mip
        // feedback still ends its scene and the next frame still gets its fog shading rate.
        if (IsUnderwater(in f))
        {
            RecordTextureFeedbackCopy(ref f);
            f.Post.BuildShadingRate(f.Eye);
            return;
        }

        var gpu = f.Gpu;
        var post = f.Post;
        var camera = f.Camera;

        FinishOpaqueLight(ref f);
        StageClock.Lap(StageClock.LampShadows);

        post.Context.BeginTransientPhase(TransientPhase.Reflections);
        long reflections = GiDiagnostics.Now();
        gpu.Post?.RunReflections(ProbesLight(gpu) ? gpu.Probes : null, gpu.Gi);
        GiDiagnostics.Lap(ref reflections, GiDiag.CpuReflections);
        StageClock.Lap(14, "reflections");
        DrawSeeThrough(ref f);
        RecordTextureFeedbackCopy(ref f);

        // Volumetric clouds in front of distant opaque geometry that pierces or rises above the cloud slab (e.g. the Ashlands space elevator),
        // before light shafts and placed fog volumes.
        post.RunCloudComposite(gpu.Sky.Clouds.CloudVolume);

        if (gpu.Shadow is { Enabled: true })
        {
            float darkening = ShaftDarkening(post.Options, f.Light, f.Sun.Y) * ShaftCloudFade(Overcast(gpu));
            float distance = Math.Min(camera.ViewDistance, gpu.Sky.HazeCompleteDistance ?? gpu.Sky.HazeDistance);
            post.RunLightShafts(darkening, distance, f.Floor, ShaftAirByTime(post.Options, f.Scene.Clock, f.Hour));
            StageClock.Lap(StageClock.Shafts);
        }
        if (gpu.DebugShadows is >= 2 and < 4 && gpu.Shadow is not null)
            gpu.Shadow.CaptureDepth(post.SceneDepth, f.RenderWidth, f.RenderHeight);

        // The placed fog volumes over the finished scene (opaque, water, sky; the haze is in the shaders), one pass reading the depth, as the game's
        // queue 82 does.
        post.RunFogVolumes(gpu.FogVolumes is { UsedData: > 0 });
        post.BuildShadingRate(f.Eye);   // the next frame's fog shading rate (fog-vrs), from this frame's depth
        StageClock.Lap(StageClock.Fog, "fog volumes");

        // The SSAO onto the scene before the particles: they are not occluded by the surfaces behind them (the post chain leaves it out of its
        // composite). Its own lap (the post stage's): unlapped, the occlusion's time went to the particles'.
        post.ApplySsao();
        StageClock.Lap(10, "occlusion");
    }

    /// <summary>
    /// The light the opaque scene still takes once drawn, once a frame: the GI resolve, the lamps' traced shadows and the characters' gathered light.
    /// </summary>
    static void FinishOpaqueLight(ref FrameState f)
    {
        if (f.OpaqueLit) return;

        f.OpaqueLit = true;
        var gpu = f.Gpu;
        var post = f.Post;
        long cpu = GiDiagnostics.Now();
        post.RunGiResolve();
        GiDiagnostics.Lap(ref cpu, GiDiag.CpuGiResolve);
        StageClock.Lap(14, "gi resolve");

        cpu = GiDiagnostics.Now();
        post.Context.BeginTransientPhase(TransientPhase.LampShadows);
        gpu.Post?.RunLampShadows(gpu.Gi, gpu.Lamps);
        gpu.ProbeGi?.FinishScene(post, f.LampsInView ? gpu.Lamps : null, gpu.Characters?.SkinTable ?? 0);
        GiDiagnostics.Lap(ref cpu, GiDiag.CpuLampShadowPass);

        post.Context.BeginTransientPhase(TransientPhase.CharacterOcclusion);
        gpu.Post?.RunCharacterOcclusion(gpu.Probes, ProbesLight(gpu) ? gpu.Gi : null);
        GiDiagnostics.Lap(ref cpu, GiDiag.CpuCharacterOcclusion);
    }

    /// <summary>
    /// The see-through items (a mod's opacity map, docs/render-objects.md "See-through items") blended over the lit opaque scene: after the GI's
    /// resolve, the lamps' shadows, the characters' occlusion and the reflections, which read the opaque scene's colour, albedo and traced term,
    /// and before the shafts and fog, which then lie over them. Into the scene's colour and depth alone (the albedo and traced targets keep what
    /// the opaque scene wrote); they write no depth, so what comes later (fog, occlusion, motion) sees what is behind them. The objects', then
    /// the characters'. The glass bottles first get their copy of the scene (<see cref="WorldObjectRenderer.PrepareSeeThrough"/>), with no pass open.
    /// </summary>
    static void DrawSeeThrough(ref FrameState f)
    {
        var gpu = f.Gpu;
        var targets = PassTargets.Of(f.Post.SceneColour, f.Post.SceneDepth);

        // Their pipelines are made whether or not an item is in view: from the first frame, under the loading screen.
        gpu.Objects?.PrepareSeeThroughPipeline(targets);
        gpu.Characters?.PrepareSeeThroughPipeline(targets);

        bool objects = gpu.Objects is { HasSeeThrough: true };
        bool characters = gpu.Characters is { HasSeeThrough: true };
        if (!objects && !characters) return;

        if (objects) gpu.Objects!.PrepareSeeThrough(f.Post.SceneColour);
        f.Host.Open(7, targets);
        if (objects) gpu.Objects!.DrawSeeThrough();
        if (characters) gpu.Characters!.DrawSeeThrough();
        f.Host.Close();
        StageClock.Lap(7, "see-through");
    }

    /// <summary>
    /// Orders fragment writes and copies the object/foliage texture mip feedback buffer into its next async readback slot, then turns the
    /// feedback seed off so non-scene passes leave it untouched.
    /// </summary>
    static void RecordTextureFeedbackCopy(ref FrameState f)
    {
        if (f.Gpu.TexFeedback is not { Enabled: true } texFb) return;

        if (texFb.ActiveThisFrame)
        {
            var cmd = f.Post.Context.BeginNative("texture feedback copy");
            cmd.Barrier([new GpuDependency(Access.StorageWrite, Access.TransferSrc)]);
            texFb.RecordCopy(cmd);
            f.Post.Context.EndNative(cmd);
        }
        texFb.EndScene();
    }

    /// <summary>
    /// The "particles" stage's draw: blended over the scene and tested against its depth (they are not fogged; docs/formats/fogfeatures.md);
    /// in Meitou the big alpha and additive sprites into low-resolution targets (half, then quarter size), each over the scene with a depth-aware
    /// upsample.
    /// </summary>
    static void DrawParticles(ref FrameState f)
    {
        if (IsUnderwater(in f)) return;

        var gpu = f.Gpu;
        var post = f.Post;
        var host = f.Host;
        if (gpu.Particles is not { } particles || f.ParticleNear <= 0) return;

        particles.RangeFade = particles.Lit = post.Options.MeitouFog;
        particles.LitDust = post.Options.LitDust;
        particles.DustNoon = gpu.Sky.NoonLight;
        particles.AmbientFactor = gpu.Sky.ParticleAmbient(particles.Lit);
        particles.SkyColour = gpu.Sky.ParticleSky;
        particles.InteriorCut = gpu.InteriorMask;
        particles.SunShade = ShaftDarkening(post.Options, f.Light, f.Sun.Y) * ShaftCloudFade(Overcast(gpu));
        float pixelsPerUnit = post.ParticlePixelsPerUnit(f.Camera.Projection(f.Aspect, 1, 10).M22);
        bool late = post.ParticlesAfterUpscale;
        particles.StreaksAfterUpscale = post.StreaksAfterUpscale ? (f.ParticleLow, f.ParticleLowClose) : null;
        particles.Prepare(f.ParticleView, f.ParticleClose, f.ParticleNear, f.View, f.Eye, f.Sun, pixelsPerUnit,
            (float)post.RenderWidth * post.RenderHeight,
            post.Options.ParticleDivisor, lowViewProjection: late ? f.ParticleLow : null, lowCloseViewProjection: late ? f.ParticleLowClose : null);

        if (particles.FullCount > 0)
        {
            post.PrepareSoftParticleDepth();
            host.Open(13, post.SceneTargetsForParticles);
            particles.Record(1, post.SoftParticleDepth(1));
            host.Close();
        }

        if (post.LowResParticles)
        {
            foreach (int divisor in (ReadOnlySpan<int>)[2, 4])
            {
                if (particles.CountFor(divisor) == 0) continue;
                post.BeginParticlesLow(divisor);
                host.Open(13, post.ParticleTargets(divisor));
                particles.Record(divisor, post.SoftParticleDepth(divisor));
                host.Close();

                // Again against each block's farthest depth, where the chain keeps both (the depth-aware upsample takes each pixel's own surface from
                // either).
                if (post.ParticleTargetsFar(divisor) is { } farTargets)
                {
                    host.Open(13, farTargets);
                    particles.Record(divisor, post.SoftParticleDepthFar(divisor));
                    host.Close();
                }
                post.MarkParticleDraws();
                post.CompositeParticlesLow(divisor);
            }
        }

        StageClock.Lap(13);
    }

    /// <summary>
    /// The "post" stage: the post chain's end (SSAO, upscaler, exposure, tone map, FXAA into the chain's target), then what goes over the finished
    /// picture, sorted against the scene's depth: the movement marker and stealth arrows, the navmesh view, the hover outline, the shadow and GI
    /// debug views.
    /// </summary>
    static void FinishPicture(ref FrameState f)
    {
        var gpu = f.Gpu;
        var post = f.Post;
        var camera = f.Camera;
        var eye = f.Eye;
        int width = f.Width, height = f.Height;

        post.MarkParticles();
        post.Particles = IsUnderwater(in f) ? null : gpu.Particles;
        post.SetCloudMotion(gpu.Sky.Clouds.CloudMotion);
        post.End();

        // The scene's projection, asked only by an overlay that draws.
        float aspect = f.Aspect;
        var view = f.View;
        (float Near, float Far, Matrix4x4 Projection) SceneProjection() =>
            (camera.ClipNear, camera.ViewDistance, camera.Projection(aspect, camera.ClipNear, camera.ViewDistance));

        // The movement marker and stealth arrows, in their materials' colours, like the game's debug_marker.
        gpu.Markers?.Christmas?.Prepare(camera, aspect, f.Render.SurfaceHiddenOutside is null && !IsUnderwater(in f));
        if (gpu.Markers is { Active: true } marker && !gpu.MarkersHidden && f.ParticleNear > 0 && post.Target is { } picture)
        {
            marker.Record(picture, width, height, post.SceneDepth, post.RenderWidth, post.RenderHeight,
                f.RelativeRotation * SceneProjection().Projection, camera, f.Sun);
        }
        else gpu.Markers?.Idle();

        // The navmesh debug view (Meitou only).
        if (gpu.NavmeshOverlay is { Visible: true } navOverlay && post.Target is { } navPicture)
        {
            navOverlay.Record(navPicture, width, height, post.SceneDepth, post.RenderWidth, post.RenderHeight,
                f.RelativeRotation * SceneProjection().Projection, eye);
        }

        // The outposts' build limit rings while a building is held (Meitou only).
        if (gpu.TownRangeOverlay is { Visible: true } ringOverlay && post.Target is { } ringPicture)
        {
            ringOverlay.Record(ringPicture, width, height, post.SceneDepth, post.RenderWidth, post.RenderHeight,
                f.RelativeRotation * SceneProjection().Projection, eye);
        }

        // The pick & collision inspector's hulls over the finished picture (Meitou only).
        if (gpu.InspectorOverlay is { Visible: true } debugOverlay && post.Target is { } debugPicture)
        {
            debugOverlay.Record(debugPicture, width, height, post.SceneDepth, post.RenderWidth, post.RenderHeight,
                f.RelativeRotation * SceneProjection().Projection, eye);
        }

        // The hover outline (Meitou only): the characters' masks drawn after the portraits, the outlined buildings' from what the scene drew of them.
        if (gpu.HoverOutline is { } outline && post.Target is { } hoverPicture)
        {
            gpu.Objects?.DrawSelectionMasks(gpu.OutlinedBuildings, width, height, view, camera.FieldOfView, eye, f.Render);
            if (OutlineMasks(gpu) is { Count: > 0 } masks)
            {
                var (near, far, projection) = SceneProjection();
                outline.Record(hoverPicture, width, height, masks, post.SceneDepth, post.RenderWidth, post.RenderHeight, near, far,
                    view * projection, HoverOutlineRenderer.WaterSurface(post.WaterHeight, eye, view, projection));
            }
        }

        if (gpu.DebugShadows is > 0 and < 4 && gpu.Shadow is not null)
            gpu.Shadow.DrawDebug(gpu.DebugShadows, post.Target!, width, height, view, SceneProjection().Projection, eye);

        if (gpu.GiDebug > 0 && gpu.GiActive && gpu.Gi is { } traced && gpu.GiDebugPass is { } giDebug && post.Target is { } giTarget)
        {
            // The scene depth back to positions relative to the eye: the rotation-only view and the scene's projection, inverted.
            Matrix4x4.Invert(f.Rotation * SceneProjection().Projection, out var inverse);
            giDebug.Run(gpu.GiDebug, traced, post.SceneDepth, giTarget, post.RenderWidth, post.RenderHeight, inverse, eye, f.Light);
        }
    }

    /// <summary>
    /// The hover outline's masks: the characters', then the outlined buildings' (a list made only when both have some).
    /// </summary>
    static IReadOnlyList<HoverMask> OutlineMasks(WorldGpu gpu)
    {
        IReadOnlyList<HoverMask> characters = gpu.Characters?.HoverMasks ?? [], building = gpu.Objects?.SelectionMasks ?? [];
        if (building.Count == 0) return characters;
        return characters.Count == 0 ? building : [.. characters, .. building];
    }

    #endregion
}