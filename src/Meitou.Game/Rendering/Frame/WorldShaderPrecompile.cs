using Meitou.Game.Rendering.Foliage;
using Meitou.Game.Rendering.Gi;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Impostors;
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
        var native = new List<(string, string)>();
        var tess = new List<(string, string, string, string)>();
        var compute = new List<string>();
        var legacy = new List<(string, string)>();

        CollectTerrain(world, render, native, tess);
        CollectSceneGeometry(gpu, world, native);
        CollectSkyAndClouds(world, compute, legacy);
        if (gpu is GpuContext)
        {
            CollectGiAndLighting(world, compute, legacy);
            CollectPost(world, compute, legacy);
        }

        gpu.Shaders.PrecompileBatch(native, tess, compute, legacy, progress);
    }

    /// <summary>
    /// Appends the active terrain patch, trails, resolve and relief shaders.
    /// </summary>
    static void CollectTerrain(WorldGpu world, WorldRenderOptions render, List<(string, string)> native,
        List<(string, string, string, string)> tess)
    {
        bool trails = TerrainTrails.Enabled && world.Trails is not null;
        bool reliefTargets = TerrainLateColour.Enabled && world.Terrain.ReliefPassWanted;
        world.Terrain.CollectPrecompileActive(render, trails, reliefTargets, native, tess);
    }

    /// <summary>
    /// Appends the lazy object, foliage and impostor native shaders used on the first world frames.
    /// </summary>
    static void CollectSceneGeometry(IGpuContext gpu, WorldGpu world, List<(string, string)> native)
    {
        bool lean = LeanLighting.Active;
        bool fb = world.TexFeedback is not null;

        if (world.Objects is not null)
        {
            string vs = BuildingLodShaders.VertexNative();
            native.Add((vs, BuildingLodShaders.FragmentNative(lean: lean, groundBlend: false)));
            native.Add((vs, BuildingLodShaders.FragmentNative(solid: true, lean: lean, groundBlend: false)));
            if (fb)
            {
                native.Add((vs, BuildingLodShaders.FragmentNative(lean: lean, feedback: true, groundBlend: false)));
                native.Add((vs, BuildingLodShaders.FragmentNative(solid: true, lean: lean, feedback: true, groundBlend: false)));
            }

            if (GroundBandShaders.Enabled)
            {
                string bandVs = gpu.HasClipDistance ? BuildingLodShaders.BandVertexNative() : vs;
                native.Add((bandVs, BuildingLodShaders.BandNative(lean)));
            }
        }

        if (world.Foliage is not null)
        {
            string fvs = FoliageShaders.MeshVertexNative();
            native.Add((fvs, FoliageShaders.MeshFragmentNative(groundBlend: false, lean: lean)));
            native.Add((fvs, FoliageShaders.MeshFragmentNative(solid: true, lean: lean)));
            native.Add((fvs, FoliageShaders.MeshFragmentNative(solid: true, groundBlend: false, lean: lean)));
            native.Add((fvs, FoliageShaders.MeshPrepassNative(false)));
            native.Add((fvs, FoliageShaders.MeshPrepassNative(true)));
            if (fb)
            {
                native.Add((fvs, FoliageShaders.MeshFragmentNative(feedback: true, groundBlend: false, lean: lean)));
                native.Add((fvs, FoliageShaders.MeshFragmentNative(solid: true, feedback: true, lean: lean)));
                native.Add((fvs, FoliageShaders.MeshFragmentNative(solid: true, feedback: true, groundBlend: false, lean: lean)));
            }

            string ivs = ImpostorShaders.VertexNative();
            native.Add((ivs, ImpostorShaders.FragmentNative(lean)));
            native.Add((ivs, ImpostorShaders.FragmentAfterPrepassNative(lean)));
            native.Add((ivs, ImpostorShaders.PrepassFragmentNative()));
            native.Add((ivs, ImpostorShaders.RockFragmentNative(lean)));
        }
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
    static void CollectGiAndLighting(WorldGpu world, List<string> compute, List<(string, string)> legacy)
    {
        string vs = PostProcessShaders.Vertex;
        bool hasGi = world.Gi is not null;
        if (!hasGi) return;

        bool relocate = world.Probes?.Relocate == true;
        bool clouds = world.Probes?.CloudShadows == true;
        int rays = world.Probes?.Rays ?? GiProbes.DefaultRays;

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
            compute.Add(CharacterLightShaders.Gather);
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
            compute.Add(GiCacheShaders.ForCapacity(GiCacheShaders.Trace(relocate, clouds), cap));
            compute.Add(GiCacheShaders.ForCapacity(GiCacheShaders.Gather, cap));
        }

        if (world.Probes is not null)
        {
            legacy.Add((vs, GiResolveShaders.ResolveFor(relocate, world.GiCache is not null)));
            legacy.Add((vs, GiResolveShaders.Apply));
        }

        if (GroundBandShaders.Enabled) compute.Add(GroundSidePass.Trace);

        // Traced sun, grass/character ray builders, penumbra filter and lamp shadows.
        compute.Add(TracedSunShaders.Mask);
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
    /// Appends the active Vulkan post-processing shaders (GTAO, SSR, shafts, fog rate, layers, particles, bloom, velocity, exposure, composite).
    /// </summary>
    static void CollectPost(WorldGpu world, List<string> compute, List<(string, string)> legacy)
    {
        if (world.Post is null) return;

        string vs = PostProcessShaders.Vertex;
        compute.Add(HizShaders.Base);
        compute.Add(HizShaders.Reduce);
        compute.Add(MergedShaders.Velocity);
        compute.Add(MergedShaders.Exposure);
        compute.Add(LightShaftShaders.Scan);

        legacy.Add((vs, GtaoShaders.Pack(true)));
        legacy.Add((vs, GtaoShaders.DepthLevel));
        legacy.Add((vs, GtaoShaders.Gather(true)));
        legacy.Add((vs, GtaoShaders.Blur));
        legacy.Add((vs, GtaoShaders.Apply));
        legacy.Add((vs, GtaoShaders.ApplyTracedSun));
        legacy.Add((vs, SsrShaders.March));
        legacy.Add((vs, SsrShaders.Shade));
        legacy.Add((vs, SsrShaders.Apply));
        legacy.Add((vs, LightShaftShaders.Inject));
        legacy.Add((vs, LightShaftShaders.InjectClouded));
        legacy.Add((vs, LightShaftShaders.Resolve));
        legacy.Add((vs, LinearLightPass.Merge));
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
        legacy.Add((vs, PostProcessShaders.BloomPrefilter));
        legacy.Add((vs, PostProcessShaders.BloomDown));
        legacy.Add((vs, PostProcessShaders.BloomUp));
        legacy.Add((vs, PostProcessShaders.Composite));
    }
}
