using Meitou.Game.Rendering.Characters;
using Meitou.Game.Rendering.Foliage;
using Meitou.Game.Rendering.Gi;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Impostors;
#if MEITOU_METAL
using Meitou.Game.Rendering.Metal.Gi;
#endif
using Meitou.Game.Rendering.Objects;
using Meitou.Game.Rendering.Post;
using Meitou.Game.Rendering.Sky;
using Meitou.Game.Rendering.Terrain;

namespace Meitou.Game.Rendering.Frame;

/// <summary>
/// Collects the active settings' cold SPIR-V shaders (terrain, sky/clouds, GI, traced sun, penumbra, lamp shadows and post-processing) and compiles
/// them in parallel across worker threads ahead of the first drawn frame, reporting <c>(done, total)</c> progress to the loading screen.
/// </summary>
static class WorldShaderPrecompile
{
    /// <summary>
    /// Precompiles the active settings' uncached SPIR-V stages for <paramref name="world"/> on <paramref name="gpu"/>, calling
    /// <paramref name="progress"/> with <c>(done, total)</c> as each stage finishes.
    /// </summary>
    internal static void PrecompileActive(IGpuContext gpu, WorldGpu world, WorldRenderOptions render, Action<int, int>? progress = null)
    {
        PrimeLighting(world);
        var native = new List<(string, string)>();
        var tess = new List<(string, string, string, string)>();
        var compute = new List<string>();
        var legacy = new List<(string, string)>();

        CollectTerrain(gpu, world, render, native, tess);
        CollectSceneGeometry(gpu, world, native, compute);
        CollectSkyAndClouds(world, compute, legacy);
        if (gpu is GpuContext ctx)
        {
            CollectGiAndLighting(ctx, world, compute, legacy);
            CollectPost(world, compute, legacy);
        }
        else
        {
            CollectMetalPostAndGi(world, compute, legacy);
        }

        gpu.Shaders.PrecompileBatch(native, tess, compute, legacy, progress);
    }

    /// <summary>
    /// Seeds <see cref="LeanLighting"/> from <paramref name="world"/>'s initial settings so precompilation warms the active specialization before
    /// the first world frame runs.
    /// </summary>
    static void PrimeLighting(WorldGpu world)
    {
        bool probesOn = world.Probes is { Enabled: true, Shade: true } || world.ProbeGi is { Enabled: true, Shade: true };
        bool traced = world.PostChain is { Options.TracedSun: true } && world.Shadow is { Enabled: true, Meitou: true }
                      && (world.Gi is not null || world.ProbeGi is not null);
        bool probesIdle = !probesOn && !traced;
        LeanLighting.ProbesIdle = LeanLighting.Enabled && probesIdle;
        LeanLighting.Active = LeanLighting.Enabled && probesIdle && world.Shadow is not { Enabled: true };
        LeanLighting.ShadowMeitou = LeanLighting.Enabled && world.Shadow is { Enabled: true } s ? s.Meitou : null;
        LeanLighting.TracedSun = LeanLighting.Enabled && traced;
        LeanLighting.SimpleShadows = world.Shadow is { Enabled: true, Meitou: false, SimpleFilter: true };
        LeanLighting.NoWetWorld = LeanLighting.Enabled && world.Surfaces is not { WetWorld: true };
    }

    /// <summary>
    /// Appends the active terrain patch, trails, resolve (both dry and wet puddles while wet-world is on) and relief shaders.
    /// </summary>
    static void CollectTerrain(IGpuContext gpu, WorldGpu world, WorldRenderOptions render, List<(string, string)> native,
        List<(string, string, string, string)> tess)
    {
        // GroundTrails creates world.Trails lazily on the first UpdateTrails() tick, so check TerrainTrails.Enabled directly.
        // Likewise compute reliefTargets from GroundRelief.ParallaxActive rather than _programs.ColourKey.March (not yet switched to the active tier).
        bool trails = TerrainTrails.Enabled;
        bool reliefTargets = TerrainLateColour.Enabled && (TerrainReliefPass.Enabled ?? gpu is not GpuContext) && GroundRelief.ParallaxActive;
        bool wetWorld = world.Surfaces is { WetWorld: true };
        world.Terrain.CollectPrecompileActive(render, trails, reliefTargets, native, tess, wetWorld);
        native.Add((TerrainShaders.RockBakeVertexNative(), TerrainShaders.RockBakeFragmentNative()));
    }

    /// <summary>
    /// Appends the lazy object, foliage and impostor native shaders (and active GPU cull compute kernels) used on the first world frames.
    /// </summary>
    static void CollectSceneGeometry(IGpuContext gpu, WorldGpu world, List<(string, string)> native, List<string> compute)
    {
        LightingMode lighting = LeanLighting.Mode;
        bool fb = world.TexFeedback is not null;

        if (world.Objects is not null)
        {
            string vs = BuildingLodShaders.VertexNative();
            native.Add((vs, BuildingLodShaders.FragmentNative(false, lighting, groundBlend: false)));
            native.Add((vs, BuildingLodShaders.FragmentNative(true, lighting, groundBlend: false)));
            if (lighting != LightingMode.Full)
            {
                native.Add((vs, BuildingLodShaders.FragmentNative(false, lighting, groundBlend: true)));
                native.Add((vs, BuildingLodShaders.FragmentNative(true, lighting, groundBlend: true)));
            }
            if (fb)
            {
                native.Add((vs, BuildingLodShaders.FragmentNative(false, lighting, feedback: true, groundBlend: false)));
                native.Add((vs, BuildingLodShaders.FragmentNative(true, lighting, feedback: true, groundBlend: false)));
                if (lighting != LightingMode.Full)
                {
                    native.Add((vs, BuildingLodShaders.FragmentNative(false, lighting, feedback: true, groundBlend: true)));
                    native.Add((vs, BuildingLodShaders.FragmentNative(true, lighting, feedback: true, groundBlend: true)));
                }
            }

            if (GroundBandShaders.Enabled)
            {
                string bandVs = gpu.HasClipDistance ? BuildingLodShaders.BandVertexNative() : vs;
                native.Add((bandVs, BuildingLodShaders.BandNative(lighting)));
            }
        }

        if (world.Foliage is not null)
        {
            string fvs = FoliageShaders.MeshVertexNative();
            native.Add((fvs, FoliageShaders.MeshFragmentNative(false, false, groundBlend: true, lighting, leafCard: false)));
            native.Add((fvs, FoliageShaders.MeshFragmentNative(false, false, groundBlend: false, lighting, leafCard: false)));
            native.Add((fvs, FoliageShaders.MeshFragmentNative(false, false, groundBlend: false, lighting, leafCard: true)));
            native.Add((fvs, FoliageShaders.MeshFragmentNative(true, false, groundBlend: true, lighting, leafCard: false)));
            native.Add((fvs, FoliageShaders.MeshFragmentNative(true, false, groundBlend: false, lighting, leafCard: false)));
            native.Add((fvs, FoliageShaders.MeshFragmentNative(true, false, groundBlend: false, lighting, leafCard: true)));
            native.Add((FoliageShaders.MeshPrepassVertexNative(false), FoliageShaders.MeshPrepassNative()));
            native.Add((FoliageShaders.MeshPrepassVertexNative(true), FoliageShaders.MeshPrepassLeafNative()));
            native.Add((FoliageShaders.MeshDepthVertexNative(), FoliageShaders.MeshDepthNative()));
            if (fb)
            {
                native.Add((fvs, FoliageShaders.MeshFragmentNative(false, true, groundBlend: true, lighting, leafCard: false)));
                native.Add((fvs, FoliageShaders.MeshFragmentNative(false, true, groundBlend: false, lighting, leafCard: false)));
                native.Add((fvs, FoliageShaders.MeshFragmentNative(false, true, groundBlend: false, lighting, leafCard: true)));
                native.Add((fvs, FoliageShaders.MeshFragmentNative(true, true, groundBlend: true, lighting, leafCard: false)));
                native.Add((fvs, FoliageShaders.MeshFragmentNative(true, true, groundBlend: false, lighting, leafCard: false)));
                native.Add((fvs, FoliageShaders.MeshFragmentNative(true, true, groundBlend: false, lighting, leafCard: true)));
            }

            if (lighting != LightingMode.Full)
            {
                // GPU-driven grass uses gl_DrawID (Vulkan multi-draw indirect); Metal uses the instanced CPU-submitted grass shader.
                if (gpu is GpuContext) native.Add((FoliageGrassShaders.GrassVertexGpu(), FoliageGrassShaders.GrassFragmentGpu(lighting)));
                else native.Add((FoliageShaders.GrassVertexNative(), FoliageShaders.GrassFragmentNative(lighting)));
            }

            if (world.Foliage.GpuCull)
            {
                compute.Add(FoliageShaders.CullCompute);
                compute.Add(FoliageShaders.ScanCompute);
                compute.Add(FoliageShaders.CompactCompute);
                if (gpu is GpuContext)
                {
                    compute.Add(FoliageGrassShaders.CullCompute);
                    compute.Add(FoliageGrassShaders.OrderCompute);
                }
            }

            string ivs = ImpostorShaders.VertexNative();
            string rvs = ImpostorShaders.RockVertexNative();
            LightingMode impostorLighting = LeanLighting.ModeFor(usesWetWorld: false);
            string impPlain = ImpostorShaders.FragmentNative(impostorLighting);
            string impAfter = ImpostorShaders.FragmentAfterPrepassNative(impostorLighting);
            string impRock = ImpostorShaders.RockFragmentNative(impostorLighting);
            native.Add((ivs, impPlain));
            native.Add((ivs, impAfter));
            native.Add((ivs, ImpostorShaders.PrepassFragmentNative()));
            native.Add((rvs, impRock));
            if (fb)
            {
                native.Add((ivs, TextureFeedback.EnableShader(impPlain, earlyDepth: false)));
                native.Add((ivs, TextureFeedback.EnableShader(impAfter, earlyDepth: true)));
                native.Add((rvs, TextureFeedback.EnableShader(impRock, earlyDepth: false)));
            }
        }

        if (world.Characters is not null)
        {
            LightingMode charLighting = LeanLighting.ModeFor(usesWetWorld: false);
            string cvs = CharacterShaders.Vertex();
            bool lateDepth = gpu.Shaders.DiscardNeedsLateDepth;
            AddCharacterFragment(native, cvs, charLighting, lateDepth, earlyDepth: false, fb);
            native.Add((cvs, CharacterRenderer.ColourFragment(LightingMode.Full, lateDepth, feedback: false, worldOnly: false, earlyDepth: false)));
            if (CharacterPrepass.Enabled)
            {
                // What the main view draws after its prepass (CharacterRenderer.ColourProg).
                AddCharacterFragment(native, cvs, charLighting, lateDepth: false, earlyDepth: !lateDepth, fb);
                native.Add((cvs, CharacterShaders.PrepassFragment()));
            }

            if (gpu is GpuContext)
            {
                string rfs = GiResolveShaders.WithAlbedo(CharacterVisibilityShaders.ResolveFragment(charLighting), inShader: true);
                if (fb) rfs = TextureFeedback.EnableShader(rfs, earlyDepth: false);
                native.Add((CharacterVisibilityShaders.ResolveVertex(), rfs));
                native.Add((CharacterVisibilityShaders.ResolveVertex(), CharacterVisibilityShaders.MotionFragment()));
            }
        }
    }

    /// <summary>
    /// Appends one world character colour fragment variant (and its feedback twin when <paramref name="feedback"/> is enabled) to
    /// <paramref name="native"/>.
    /// </summary>
    static void AddCharacterFragment(List<(string, string)> native, string vertex, LightingMode lighting, bool lateDepth, bool earlyDepth,
        bool feedback)
    {
        native.Add((vertex, CharacterRenderer.ColourFragment(lighting, lateDepth, feedback: false, worldOnly: true, earlyDepth)));
        if (feedback) native.Add((vertex, CharacterRenderer.ColourFragment(lighting, lateDepth, feedback: true, worldOnly: true, earlyDepth)));
    }

    /// <summary>
    /// Appends the active sky, volumetric haze LUT and cloud shaders.
    /// </summary>
    static void CollectSkyAndClouds(WorldGpu world, List<string> compute, List<(string, string)> legacy)
    {
        string vs = PostProcessShaders.Vertex;
        if (world.Sky.VolumetricHaze) compute.Add(AtmosphereVolumeLut.Kernel);

        if (world.Sky.LitClouds)
        {
            legacy.Add((vs, VolumetricCloudShaders.March));
            legacy.Add((vs, VolumetricCloudShaders.Resolve));
            if (world.Sky.CloudShadows) legacy.Add((vs, VolumetricCloudShaders.Shadow));
        }
    }

    /// <summary>
    /// Appends the active Vulkan ray-query GI, traced sun, penumbra, ground-side and lamp-shadow compute and resolve shaders.
    /// </summary>
    static void CollectGiAndLighting(GpuContext gpu, WorldGpu world, List<string> compute, List<(string, string)> legacy)
    {
        string vs = PostProcessShaders.Vertex;
        bool hasGi = world.Gi is not null;
        if (!hasGi) return;

        bool relocate = world.Probes?.Relocate == true;
        bool clouds = world.Probes?.CloudShadows == true;
        int rays = world.Probes?.Rays ?? GiProbes.DefaultRays;
        bool subgroup32 = gpu.Device.HasWave32Subgroups;

        if (world.Probes is not null)
        {
            compute.Add(GiShaders.ProbeInvalidate);
            compute.Add(GiShaders.ProbeOffsetPublish);
            compute.Add(GiShaders.ProbeTrace(rays, relocate, clouds));
            compute.Add(GiShaders.ProbeBlend(rays));
            if (relocate) compute.Add(GiShaders.ProbeRelocate(rays));
            compute.Add(GiShaders.Reflect);
            compute.Add(CharacterLightShaders.SurfelList);
            compute.Add(CharacterLightShaders.SurfelWeights);
            compute.Add(CharacterLightShaders.GatherFor(subgroup32));
            compute.Add(CharacterLightShaders.Expand);
            compute.Add(CharacterLightShaders.Pixels);
            compute.Add(CharacterOcclusionPass.Trace);
            legacy.Add((vs, CharacterOcclusionPass.Apply));
        }

        if (world.GiCache is { } cache)
        {
            int cap = cache.SlotCount;
            compute.Add(GiCacheShaders.ForCapacity(GiCacheShaders.Evict, cap));
            compute.Add(GiCacheShaders.ForCapacity(GiCacheShaders.Touch, cap));
            compute.Add(GiCacheShaders.Arguments);
            compute.Add(GiCacheShaders.ForCapacity(GiCacheShaders.Trace(relocate, clouds, subgroup32), cap));
            compute.Add(GiCacheShaders.ForCapacity(GiCacheShaders.Trace(relocate, clouds, subgroup32, sunMap: true), cap));
            compute.Add(GiCacheShaders.ForCapacity(GiCacheShaders.Smooth, cap));
            compute.Add(GiCacheShaders.ForCapacity(GiCacheShaders.Gather, cap));
            compute.Add(GiResolveShaders.Denoise);
        }

        if (world.Probes is not null)
        {
            legacy.Add((vs, GiResolveShaders.ResolveFor(relocate, world.GiCache is not null)));
            legacy.Add((vs, GiResolveShaders.Apply));
        }

        if (GroundBandShaders.Enabled) compute.Add(GroundSidePass.Trace);

        // Traced sun, grass/character ray builders, penumbra filter and lamp shadows.
        compute.Add(TracedSunShaders.Reset);
        compute.Add(TracedSunShaders.Arguments);
        compute.Add(TracedSunShaders.Quarter);
        compute.Add(TracedSunShaders.FillClassify);
        compute.Add(TracedSunShaders.Fill);
        compute.Add(TracedSunShaders.FillGrass);
        compute.Add(TracedSunVolume.Source);
        compute.Add(TracedGrass.Expand);
        compute.Add(TracedGrass.MarkSource);
        compute.Add(TracedGrass.MipSource);
        compute.Add(TracedCharacters.SkinIndexed);
        compute.Add(PenumbraFilter.Source);
        compute.Add(PenumbraFilter.MaskSource);
        compute.Add(PenumbraFilter.ListSource);
        compute.Add(PenumbraFilter.HalfSource);
        compute.Add(PenumbraFilter.PlanesSource);
        legacy.Add((vs, TracedSunShaders.Add));

        if (world.Lamps is not null)
        {
            compute.Add(LampShadowShaders.TileFill);
            compute.Add(LampShadowShaders.Classify);
            compute.Add(LampShadowShaders.Trace(LampShadowShaders.MaxLamps));
            compute.Add(LampShadowShaders.TraceOne);
            compute.Add(LampShadowShaders.TraceOneHalf);
            compute.Add(LampShadowShaders.TraceLight);
            compute.Add(LampShadowShaders.TraceLightHalf);
            compute.Add(LampShadowShaders.TraceOwn);
            legacy.Add((vs, LampShadowShaders.Apply));
            legacy.Add((vs, LampShadowShaders.ApplyPerLamp));
            legacy.Add((vs, LampShadowShaders.Floor));
        }
    }

    /// <summary>
    /// Appends the active Vulkan post-processing shaders (only those enabled by the current <see cref="PostOptions"/>).
    /// </summary>
    static void CollectPost(WorldGpu world, List<string> compute, List<(string, string)> legacy)
    {
        if (world.Post is null) return;

        var o = world.Post.Options;
        string vs = PostProcessShaders.Vertex;
        compute.Add(HizShaders.Base);
        compute.Add(HizShaders.Reduce);
        if (o.Upscale.Temporal) compute.Add(MergedShaders.Velocity);
        compute.Add(MergedShaders.Exposure);

        if (o.Ssao && o.Gtao)
        {
            legacy.Add((vs, GtaoShaders.Pack(true)));
            legacy.Add((vs, GtaoShaders.DepthLevel));
            legacy.Add((vs, GtaoShaders.Gather(true)));
            legacy.Add((vs, GtaoShaders.Blur));
            legacy.Add((vs, GtaoShaders.Apply));
            if (o.TracedSun) legacy.Add((vs, GtaoShaders.ApplyTracedSun));
        }
        if (o.Ssr)
        {
            legacy.Add((vs, SsrShaders.March));
            legacy.Add((vs, SsrShaders.Shade));
            legacy.Add((vs, SsrShaders.Apply));
        }
        if (o.LightShafts)
        {
            compute.Add(LightShaftShaders.Scan);
            legacy.Add((vs, LightShaftShaders.Inject));
            legacy.Add((vs, LightShaftShaders.InjectClouded));
            legacy.Add((vs, LightShaftShaders.Resolve));
        }
        if (Sky.LightModel.Linear) legacy.Add((vs, LinearLightPass.Merge));

        legacy.Add((vs, PostProcessShaders.FogRateDistance));
        legacy.Add((vs, PostProcessShaders.FogRate));
        legacy.Add((vs, PostProcessShaders.LayersHalf));
        legacy.Add((vs, PostProcessShaders.SceneLayers));
        legacy.Add((vs, PostProcessShaders.SceneLayersLean));
        legacy.Add((vs, PostProcessShaders.ParticleSoftDepth));
        legacy.Add((vs, PostProcessShaders.ParticleDepth));
        legacy.Add((vs, PostProcessShaders.ParticleLate));
        legacy.Add((vs, PostProcessShaders.ParticleLateApply));
        legacy.Add((vs, PostProcessShaders.FogShadowHalf));
        legacy.Add((vs, PostProcessShaders.LateFogShadow));
        legacy.Add((vs, PostProcessShaders.LateFogShadowAdd));
        if (o.Bloom)
        {
            legacy.Add((vs, PostProcessShaders.BloomPrefilter));
            legacy.Add((vs, PostProcessShaders.BloomDown));
            legacy.Add((vs, PostProcessShaders.BloomUp));
        }
        legacy.Add((vs, PostProcessShaders.Composite));
    }

    /// <summary>
    /// Appends the active Metal post-processing (GTAO, light shafts scan, SSR) and Metal probe GI shaders.
    /// </summary>
    static void CollectMetalPostAndGi(WorldGpu world, List<string> compute, List<(string, string)> legacy)
    {
        string flippedVs = PostProcessShaders.Vertex.Replace("vUv = p * 0.5 + 0.5;", "vUv = vec2(p.x * 0.5 + 0.5, 0.5 - p.y * 0.5);");

        if (world.PostChain is { Options: { } o })
        {
            if (o.Ssao && o.Gtao)
            {
                bool surface = world.PostChain.GiResolve > 0;
                legacy.Add((flippedVs, GtaoShaders.Pack(surface)));
                legacy.Add((flippedVs, GtaoShaders.DepthLevel));
                legacy.Add((flippedVs, GtaoShaders.Gather(surface)));
                legacy.Add((flippedVs, GtaoShaders.Blur));
                legacy.Add((flippedVs, GtaoShaders.Apply));
            }
            if (o.LightShafts) compute.Add(LightShaftShaders.Scan);
#if MEITOU_METAL
            if (o.Ssr || world.PostChain.SsrSurfaces)
            {
                string vs = PostProcessShaders.Vertex;
                legacy.Add((vs, MetalGiResolve.Flip(MetalReflections.TopDown(SsrShaders.March))));
                legacy.Add((vs, MetalGiResolve.Flip(SsrShaders.Shade)));
                legacy.Add((vs, MetalGiResolve.Flip(SsrShaders.Apply)));
            }
#endif
        }

#if MEITOU_METAL
        if (world.ProbeGi is { Enabled: true } probeGi)
        {
            string vs = PostProcessShaders.Vertex;
            bool relocate = probeGi.Relocate;
            compute.Add(GiShaders.ProbeInvalidate);
            compute.Add(GiShaders.ProbeOffsetPublish);
            compute.Add(GiShaders.ProbeTrace(GiProbes.DefaultRays, relocate, clouds: false));
            compute.Add(GiShaders.ProbeBlend(GiProbes.DefaultRays));
            if (relocate) compute.Add(GiShaders.ProbeRelocate(GiProbes.DefaultRays));
            if (probeGi.Resolve)
            {
                legacy.Add((vs, MetalGiResolve.Flip(GiResolveShaders.ResolveFor(relocate, cache: false))));
                legacy.Add((vs, MetalGiResolve.Flip(GiResolveShaders.Apply)));
            }
        }
#endif
    }
}
