using Meitou.Game.Rendering.Gpu;

namespace Meitou.Game.Rendering.Terrain;

/// <summary>
/// The terrain's native programs (docs/renderer-native.md 7.1, step O), all made at load so a draw never compiles: the depth and prepass programs,
/// and the colour set the parallax setting asks for (<see cref="UseColour"/>).
/// </summary>
sealed class TerrainPrograms : IDisposable
{
    /// <summary>
    /// The context the programs are compiled on.
    /// </summary>
    readonly IGpuContext _gpu;

    /// <summary>
    /// The sets the programs bind: the frame set, the bindless arrays, the terrain set.
    /// </summary>
    readonly GpuSetLayout[] _sets;

    /// <summary>
    /// The colour sets made so far, by march, relief quality, trails, the simple material and the lighting mode (<see cref="Frame.LightingMode"/>).
    /// </summary>
    readonly Dictionary<(bool March, int Quality, bool Trails, bool Simple, Frame.LightingMode Lighting), ColourSet> _colourSets = [];

    /// <summary>
    /// The resolved colour's programs (TerrainRenderer.Resolve) by parallax march, relief quality, trails, the simple material, the lighting mode,
    /// normal maps, the part, whether the relief pass marched for it and whether rain puddles are compiled in.
    /// </summary>
    readonly Dictionary<(bool March, int Quality, bool Trails, bool Simple, Frame.LightingMode Lighting, bool Normal, TerrainShaders.ResolvePart Part,
        bool ReliefRead, bool Puddles, bool DepthOnly), TerrainProgram> _resolvePrograms = [];

    /// <summary>
    /// The relief pass's programs (TerrainRenderer.Resolve) by relief quality, trails, the simple material, the lighting mode and whether the
    /// resolve target holds depth alone.
    /// </summary>
    readonly Dictionary<(int Quality, bool Trails, bool Simple, Frame.LightingMode Lighting, bool DepthOnly), TerrainProgram> _reliefPrograms = [];

    /// <summary>
    /// The colour set and switches <see cref="PrecompileResolve"/> last compiled for: the resolve calls it every frame, and building every resolve
    /// program's source again each time cost 7 ms of render thread and 66 MB of allocation a frame (RTX 4090), 15 ms on a laptop.
    /// </summary>
    (bool March, int Quality, bool Trails, bool Simple, Frame.LightingMode Lighting, bool NormalMaps, bool ReliefTargets, bool Puddles,
        bool DepthOnly)? _precompiledResolve;

    /// <summary>
    /// Makes the depth and prepass programs, the colour set for the current relief, and the tessellated variants where the device has tessellation.
    /// </summary>
    public TerrainPrograms(IGpuContext gpu, GpuSetLayout[] sets)
    {
        _gpu = gpu;
        _sets = sets;
        UseColour(GroundRelief.ParallaxActive, GroundRelief.Quality, simple: TerrainSimpleShading.Enabled);
        PatchDepth = new TerrainProgram(gpu, sets, TerrainShaders.PatchVertexNative(), TerrainShaders.DepthFragmentNative(), "terrain depth");
        PatchPrepass = new TerrainProgram(gpu, sets, TerrainShaders.PatchVertexNative(), TerrainShaders.PrepassFragmentNative(), "terrain prepass");
        PatchPrepassCut = new TerrainProgram(gpu, sets, TerrainShaders.PatchVertexNative(),
            TerrainShaders.PrepassFragmentNative(interiorCut: true), "terrain prepass interior cut");
        PatchPrepassResolve = new TerrainProgram(gpu, sets, TerrainShaders.PatchVertexNative(), TerrainShaders.PrepassResolveFragmentNative(),
            "terrain resolve prepass");
        PatchPrepassResolveCut = new TerrainProgram(gpu, sets, TerrainShaders.PatchVertexNative(),
            TerrainShaders.PrepassResolveFragmentNative(interiorCut: true), "terrain resolve prepass interior cut");
        PatchPrepassResolveDepth = new TerrainProgram(gpu, sets, TerrainShaders.PatchVertexNative(),
            TerrainShaders.PrepassResolveFragmentNative(interiorCut: false, depthOnly: true), "terrain resolve prepass depth");
        PatchPrepassResolveDepthCut = new TerrainProgram(gpu, sets, TerrainShaders.PatchVertexNative(),
            TerrainShaders.PrepassResolveFragmentNative(interiorCut: true, depthOnly: true), "terrain resolve prepass depth interior cut");

        // The ground displacement (GroundRelief): the colour and prepass programs tessellated, for the patches near the eye (the same stages in both,
        // so the late colour's depth test meets the prepass's depths).
        if (gpu.HasTessellation)
        {
            PatchPrepassTess = new TerrainProgram(gpu, sets, TerrainShaders.PatchVertexTessNative(), TerrainShaders.PrepassFragmentNative(),
                "terrain relief prepass",
                TerrainShaders.PatchControlNative(), TerrainShaders.PatchEvaluationNative());
            PatchPrepassCutTess = new TerrainProgram(gpu, sets, TerrainShaders.PatchVertexTessNative(),
                TerrainShaders.PrepassFragmentNative(interiorCut: true), "terrain relief prepass interior cut",
                TerrainShaders.PatchControlNative(), TerrainShaders.PatchEvaluationNative());
            PatchPrepassResolveTess = new TerrainProgram(gpu, sets, TerrainShaders.PatchVertexTessNative(),
                TerrainShaders.PrepassResolveFragmentNative(), "terrain relief resolve prepass", TerrainShaders.PatchControlNative(),
                TerrainShaders.PatchEvaluationNative());
            PatchPrepassResolveCutTess = new TerrainProgram(gpu, sets, TerrainShaders.PatchVertexTessNative(),
                TerrainShaders.PrepassResolveFragmentNative(interiorCut: true), "terrain relief resolve prepass interior cut",
                TerrainShaders.PatchControlNative(), TerrainShaders.PatchEvaluationNative());
        }
        MeshDepth = new TerrainProgram(gpu, sets, TerrainShaders.MeshInstancedDepthVertexNative(), TerrainShaders.DepthFragmentNative(),
            "terrain mesh depth");
        // The rocks' smoothing (RockSmoothing): the mesh programs tessellated, the casters with the same curve.
        if (gpu.HasTessellation)
        {
            MeshDepthTess = new TerrainProgram(gpu, sets, TerrainShaders.MeshVertexTessNative(), TerrainShaders.DepthFragmentNative(),
                "terrain mesh depth smoothed",
                TerrainShaders.MeshControlNative(), TerrainShaders.MeshEvaluationDepthNative());
        }
    }

    /// <summary>
    /// The shadow casters' patches.
    /// </summary>
    public TerrainProgram PatchDepth { get; }

    /// <summary>
    /// The deferred colour's depth prepass of the patches.
    /// </summary>
    public TerrainProgram PatchPrepass { get; }

    /// <summary>
    /// The prepass of the patches overlapping an interior cut.
    /// </summary>
    public TerrainProgram PatchPrepassCut { get; }

    /// <summary>
    /// The prepass of the resolved colour (TerrainRenderer.Resolve): the prepass's stages with a fragment stage that writes the resolve's inputs.
    /// </summary>
    public TerrainProgram PatchPrepassResolve { get; }

    /// <summary>
    /// <see cref="PatchPrepassResolve"/> with the interior cut.
    /// </summary>
    public TerrainProgram PatchPrepassResolveCut { get; }

    /// <summary>
    /// <see cref="PatchPrepassResolve"/> writing depth alone into an <c>R32F</c> target (when displacement is off).
    /// </summary>
    public TerrainProgram PatchPrepassResolveDepth { get; }

    /// <summary>
    /// <see cref="PatchPrepassResolveDepth"/> with the interior cut.
    /// </summary>
    public TerrainProgram PatchPrepassResolveDepthCut { get; }

    /// <summary>
    /// <see cref="PatchPrepassResolve"/> tessellated (null without tessellation shaders).
    /// </summary>
    public TerrainProgram? PatchPrepassResolveTess { get; }

    /// <summary>
    /// <see cref="PatchPrepassResolveCut"/> tessellated (null without tessellation shaders).
    /// </summary>
    public TerrainProgram? PatchPrepassResolveCutTess { get; }

    /// <summary>
    /// The parallax march, relief quality, trails, simple material and lighting mode of the colour set in use (<see cref="UseColour"/>).
    /// </summary>
    public (bool March, int Quality, bool Trails, bool Simple, Frame.LightingMode Lighting) ColourKey { get; private set; }

    /// <summary>
    /// The shadow casters' TERRAIN-mode meshes.
    /// </summary>
    public TerrainProgram MeshDepth { get; }

    /// <summary>
    /// <see cref="PatchPrepass"/> tessellated (null without tessellation shaders).
    /// </summary>
    public TerrainProgram? PatchPrepassTess { get; }

    /// <summary>
    /// <see cref="PatchPrepassCut"/> tessellated (null without tessellation shaders).
    /// </summary>
    public TerrainProgram? PatchPrepassCutTess { get; }

    /// <summary>
    /// <see cref="MeshDepth"/> smoothed (null without tessellation shaders).
    /// </summary>
    public TerrainProgram? MeshDepthTess { get; }

    // The colour programs, from the set the parallax setting asks for (UseColour): meshSolid is meshColour without the cross-fade discard
    // (EarlyDepth).

    /// <summary>
    /// The patches' colour.
    /// </summary>
    public TerrainProgram PatchColour { get; private set; }

    /// <summary>
    /// <see cref="PatchColour"/> without the normal-map samples.
    /// </summary>
    public TerrainProgram PatchColourNoNormal { get; private set; }

    /// <summary>
    /// The colour of the patches overlapping an interior cut.
    /// </summary>
    public TerrainProgram PatchColourCut { get; private set; }

    /// <summary>
    /// <see cref="PatchColourCut"/> without the normal-map samples.
    /// </summary>
    public TerrainProgram PatchColourCutNoNormal { get; private set; }

    /// <summary>
    /// The TERRAIN-mode meshes' colour.
    /// </summary>
    public TerrainProgram MeshColour { get; private set; }

    /// <summary>
    /// <see cref="MeshColour"/> without the normal-map samples.
    /// </summary>
    public TerrainProgram MeshColourNoNormal { get; private set; }

    /// <summary>
    /// <see cref="MeshColour"/> without the cross-fade discard (EarlyDepth).
    /// </summary>
    public TerrainProgram MeshSolid { get; private set; }

    /// <summary>
    /// <see cref="MeshSolid"/> without the normal-map samples.
    /// </summary>
    public TerrainProgram MeshSolidNoNormal { get; private set; }

    /// <summary>
    /// <see cref="PatchColour"/> tessellated (null without tessellation shaders).
    /// </summary>
    public TerrainProgram? PatchColourTess { get; private set; }

    /// <summary>
    /// <see cref="PatchColourCut"/> tessellated (null without tessellation shaders).
    /// </summary>
    public TerrainProgram? PatchColourCutTess { get; private set; }

    /// <summary>
    /// <see cref="MeshColour"/> smoothed (null without tessellation shaders).
    /// </summary>
    public TerrainProgram? MeshColourTess { get; private set; }

    /// <summary>
    /// <see cref="MeshSolid"/> smoothed (null without tessellation shaders).
    /// </summary>
    public TerrainProgram? MeshSolidTess { get; private set; }

    /// <summary>
    /// The colour programs, with the parallax's march (<see cref="GroundRelief.ParallaxActive"/>) or without it
    /// (<see cref="TerrainShaders.FragmentNative"/>), and with the normal-map samples or without them (the no-normal variants are compile-time
    /// programs for Metal's shader compiler).
    /// </summary>
    sealed record ColourSet(bool March, TerrainProgram Patch, TerrainProgram PatchNoNormal, TerrainProgram PatchCut, TerrainProgram PatchCutNoNormal,
        TerrainProgram Mesh, TerrainProgram MeshNoNormal, TerrainProgram MeshSolid, TerrainProgram MeshSolidNoNormal,
        TerrainProgram? PatchTess, TerrainProgram? PatchCutTess, TerrainProgram? MeshTess, TerrainProgram? MeshSolidTess) : IDisposable
    {
        /// <summary>
        /// The trails' set: its patch programs are its own, its mesh programs the plain set's (<see cref="MakeTrailed"/>).
        /// </summary>
        public bool SharesMeshes { get; init; }

        /// <summary>
        /// Frees the set's programs (not the meshes' of a trails set, which the plain set holds).
        /// </summary>
        public void Dispose()
        {
            foreach (var p in new[] { Patch, PatchNoNormal, PatchCut, PatchCutNoNormal, PatchTess, PatchCutTess }) p?.Dispose();
            if (SharesMeshes) return;

            foreach (var p in new[] { Mesh, MeshNoNormal, MeshSolid, MeshSolidNoNormal, MeshTess, MeshSolidTess }) p?.Dispose();
        }
    }

    /// <summary>
    /// Draws with the colour set of <paramref name="march"/>, the relief <paramref name="quality"/>, <paramref name="simple"/> and
    /// <paramref name="lighting"/> (compiled in), made the first time it is asked for (at load the settings'; a change in play makes the other once,
    /// and keeps it: switching back costs nothing).
    /// </summary>
    [System.Diagnostics.CodeAnalysis.MemberNotNull(nameof(PatchColour), nameof(PatchColourNoNormal), nameof(PatchColourCut),
        nameof(PatchColourCutNoNormal), nameof(MeshColour), nameof(MeshColourNoNormal), nameof(MeshSolid), nameof(MeshSolidNoNormal))]
    public void UseColour(bool march, int quality, bool trails = false, bool simple = false, Frame.LightingMode lighting = Frame.LightingMode.Full)
    {
        quality = Math.Clamp(quality, 0, 2);
        ColourKey = (march, quality, trails, simple, lighting);
        var set = trails
            ? Trailed(march, quality, simple, lighting)
            : Plain(march, quality, simple, lighting);
        (PatchColour, PatchColourNoNormal, PatchColourCut,
            PatchColourCutNoNormal) = (set.Patch, set.PatchNoNormal, set.PatchCut, set.PatchCutNoNormal);
        (MeshColour, MeshColourNoNormal, MeshSolid, MeshSolidNoNormal) = (set.Mesh, set.MeshNoNormal, set.MeshSolid, set.MeshSolidNoNormal);
        (PatchColourTess, PatchColourCutTess, MeshColourTess, MeshSolidTess) = (set.PatchTess, set.PatchCutTess, set.MeshTess, set.MeshSolidTess);
    }

    /// <summary>
    /// The colour set of <paramref name="march"/>, <paramref name="quality"/>, <paramref name="simple"/> and <paramref name="lighting"/>, compiled
    /// now. The simple material changes only the blended patches; the map features' meshes shade their one biome in full either way.
    /// </summary>
    ColourSet MakeColour(bool march, int quality, bool simple, Frame.LightingMode lighting)
    {
        bool tess = _gpu.HasTessellation;
        PrecompileColour(_gpu, march, quality, simple, lighting);
        TerrainProgram Patch(string fragment, string name) => new(_gpu, _sets, TerrainShaders.PatchVertexNative(), fragment, name);
        TerrainProgram? PatchTess(string fragment, string name) => tess
            ? new(_gpu, _sets, TerrainShaders.PatchVertexTessNative(), fragment, name, TerrainShaders.PatchControlNative(),
                TerrainShaders.PatchEvaluationNative())
            : null;
        TerrainProgram Mesh(string fragment, string name) => new(_gpu, _sets, TerrainShaders.MeshVertexNative(), fragment, name);
        TerrainProgram? MeshTess(string fragment, string name) => tess
            ? new(_gpu, _sets, TerrainShaders.MeshVertexTessNative(), fragment, name, TerrainShaders.MeshControlNative(),
                TerrainShaders.MeshEvaluationNative())
            : null;
        string Fragment(bool cut, bool normal) =>
            TerrainShaders.FragmentNative(cut, march, normal ? null : false, quality, trails: false, simple: simple, lighting: lighting);
        string MeshFragment(bool normal) => TerrainShaders.MeshFragmentNative(march, normal ? null : false, quality, lighting);
        string MeshSolid(bool normal) => TerrainShaders.MeshFragmentSolidNative(march, normal ? null : false, quality, lighting);
        return new ColourSet(march,
            Patch(Fragment(false, true), "terrain"),
            Patch(Fragment(false, false), "terrain no normal"),
            Patch(Fragment(true, true), "terrain interior cut"),
            Patch(Fragment(true, false), "terrain interior cut no normal"),
            Mesh(MeshFragment(true), "terrain meshes"),
            Mesh(MeshFragment(false), "terrain meshes no normal"),
            Mesh(MeshSolid(true), "terrain meshes solid"),
            Mesh(MeshSolid(false), "terrain meshes solid no normal"),
            PatchTess(Fragment(false, true), "terrain relief"),
            PatchTess(Fragment(true, true), "terrain relief interior cut"),
            MeshTess(MeshFragment(true), "terrain meshes smoothed"),
            MeshTess(MeshSolid(true), "terrain meshes solid smoothed"));
    }

    /// <summary>
    /// The resolve's program for the colour set in use (<see cref="ColourKey"/>) and <paramref name="normalMaps"/>, made the first time;
    /// <paramref name="reliefRead"/>: the relief pass marched for it (<see cref="ReliefProgram"/>); <paramref name="puddles"/>: whether rain
    /// puddles are active (<c>TERRAIN_NO_PUDDLES</c> compiles them out in dry weather or with puddles off).
    /// </summary>
    public TerrainProgram ResolveProgram(bool normalMaps, TerrainShaders.ResolvePart part = TerrainShaders.ResolvePart.Whole, bool reliefRead = false,
        bool puddles = true, bool depthOnly = false)
    {
        var key = (ColourKey.March, ColourKey.Quality, ColourKey.Trails, ColourKey.Simple, ColourKey.Lighting, normalMaps, part, reliefRead, puddles,
            depthOnly);
        if (_resolvePrograms.TryGetValue(key, out var p)) return p;

        bool? normal = normalMaps ? null : false;
        var fragment = TerrainShaders.ResolveFragmentNative(key.March, normal, key.Quality, key.Trails, part, key.Simple, key.Lighting, reliefRead,
            rowsDown: !_gpu.RenderTargetsBottomUp, feedback: _gpu.HasFragmentStoresAndAtomics, puddles: puddles, depthOnly: depthOnly);
        string name = part switch
        {
            TerrainShaders.ResolvePart.Near => "terrain resolve near",
            TerrainShaders.ResolvePart.Far => "terrain resolve far",
            _ => "terrain resolve",
        };
        return _resolvePrograms[key] = new TerrainProgram(_gpu, _sets, TerrainShaders.ResolveVertexNative(), fragment, name);
    }

    /// <summary>
    /// The relief pass's program for the colour set in use (<see cref="ColourKey"/>, its march on), made the first time.
    /// </summary>
    public TerrainProgram ReliefProgram(bool depthOnly = false)
    {
        var key = (ColourKey.Quality, ColourKey.Trails, ColourKey.Simple, ColourKey.Lighting, depthOnly);
        if (_reliefPrograms.TryGetValue(key, out var p)) return p;

        var fragment = TerrainShaders.ReliefFragmentNative(key.Quality, key.Trails, key.Simple, key.Lighting, rowsDown: !_gpu.RenderTargetsBottomUp,
            depthOnly: depthOnly);
        return _reliefPrograms[key] = new TerrainProgram(_gpu, _sets, TerrainShaders.ResolveVertexNative(), fragment, "terrain relief pass");
    }

    /// <summary>
    /// The plain colour set of <paramref name="march"/>, <paramref name="quality"/>, <paramref name="simple"/> and <paramref name="lighting"/>,
    /// made the first time.
    /// </summary>
    ColourSet Plain(bool march, int quality, bool simple, Frame.LightingMode lighting)
    {
        var key = (march, quality, false, simple, lighting);
        if (!_colourSets.TryGetValue(key, out var set)) _colourSets[key] = set = MakeColour(march, quality, simple, lighting);
        return set;
    }

    /// <summary>
    /// The trailed colour set of <paramref name="march"/>, <paramref name="quality"/>, <paramref name="simple"/> and <paramref name="lighting"/>,
    /// made the first time.
    /// </summary>
    ColourSet Trailed(bool march, int quality, bool simple, Frame.LightingMode lighting)
    {
        var key = (march, quality, true, simple, lighting);
        if (!_colourSets.TryGetValue(key, out var set)) _colourSets[key] = set = MakeTrailed(march, quality, simple, lighting);
        return set;
    }

    /// <summary>
    /// The plain set with its patch programs built with the ground trails; the map features' meshes take no trails.
    /// </summary>
    ColourSet MakeTrailed(bool march, int quality, bool simple, Frame.LightingMode lighting)
    {
        PrecompileTrailed(_gpu, march, quality, simple, lighting);
        string Fragment(bool cut, bool normal) => TerrainShaders.FragmentTrails(cut, march, normal, quality, simple, lighting);
        return Plain(march, quality, simple, lighting) with
        {
            Patch = TrailedPatch(Fragment(false, true), "terrain trails"),
            PatchNoNormal = TrailedPatch(Fragment(false, false), "terrain trails no normal"),
            PatchCut = TrailedPatch(Fragment(true, true), "terrain trails interior cut"),
            PatchCutNoNormal = TrailedPatch(Fragment(true, false), "terrain trails interior cut no normal"),
            PatchTess = TrailedPatchTess(Fragment(false, true), "terrain trails relief"),
            PatchCutTess = TrailedPatchTess(Fragment(true, true), "terrain trails relief interior cut"),
            SharesMeshes = true,
        };
    }

    /// <summary>
    /// A trails set's patch program of <paramref name="fragment"/>.
    /// </summary>
    TerrainProgram TrailedPatch(string fragment, string name) => new(_gpu, _sets, TerrainShaders.PatchVertexNative(), fragment, name);

    /// <summary>
    /// A trails set's tessellated patch program of <paramref name="fragment"/>; null without tessellation.
    /// </summary>
    TerrainProgram? TrailedPatchTess(string fragment, string name) => _gpu.HasTessellation
        ? new(_gpu, _sets, TerrainShaders.PatchVertexTessNative(), fragment, name, TerrainShaders.PatchControlNative(),
            TerrainShaders.PatchEvaluationNative())
        : null;

    /// <summary>
    /// Compiles the SPIR-V of the constructor's initial programs (depth, prepass and initial colour set) in parallel so terrain setup does not stall
    /// on sequential shaderc runs.
    /// </summary>
    internal static void PrecompileInitial(IGpuContext gpu, bool march, int quality, bool simple)
    {
        var plain = new List<(string, string)>();
        var tess = new List<(string, string, string, string)>();
        AddColourStages(gpu.HasTessellation, march, quality, simple, Frame.LightingMode.Full, plain, tess);
        AddDepthPrepassStages(gpu.HasTessellation, plain, tess);
        gpu.Shaders.PrecompileNative(plain);
        if (tess.Count > 0) gpu.Shaders.PrecompileNativeTessellated(tess);
    }

    /// <summary>
    /// Appends the active settings' colour, trails, resolve (both dry and, when <paramref name="wetWorld"/> is enabled, wet puddles) and relief
    /// stage sources to <paramref name="plain"/> and <paramref name="tess"/>.
    /// </summary>
    internal static void CollectActive(IGpuContext gpu, bool march, int quality, bool trails, bool simple, Frame.LightingMode lighting,
        bool normalMaps, bool reliefTargets, List<(string, string)> plain, List<(string, string, string, string)> tess, bool wetWorld = false,
        bool depthOnly = false)
    {
        quality = Math.Clamp(quality, 0, 2);
        AddColourStages(gpu.HasTessellation, march, quality, simple, lighting, plain, tess);
        if (trails) AddTrailedStages(gpu.HasTessellation, march, quality, simple, lighting, plain, tess);
        AddResolveStages(gpu, march, quality, trails, simple, lighting, normalMaps, reliefTargets, puddles: false, depthOnly, plain);
        if (wetWorld) AddResolveStages(gpu, march, quality, trails, simple, lighting, normalMaps, reliefTargets, puddles: true, depthOnly, plain);
    }

    /// <summary>
    /// Compiles the SPIR-V of the active settings' colour, trails, resolve and relief programs in parallel ahead of the first drawn frame.
    /// </summary>
    internal static void PrecompileActive(IGpuContext gpu, bool march, int quality, bool trails, bool simple, Frame.LightingMode lighting,
        bool normalMaps, bool reliefTargets, bool wetWorld = false, bool depthOnly = false)
    {
        var plain = new List<(string, string)>();
        var tess = new List<(string, string, string, string)>();
        CollectActive(gpu, march, quality, trails, simple, lighting, normalMaps, reliefTargets, plain, tess, wetWorld, depthOnly);
        gpu.Shaders.PrecompileNative(plain);
        if (tess.Count > 0) gpu.Shaders.PrecompileNativeTessellated(tess);
    }

    /// <summary>
    /// Compiles the SPIR-V of every resolve (and relief) program for the active colour set in parallel before <see cref="ResolveProgram"/> runs,
    /// including both dry and wet-puddle variants when <paramref name="wetWorld"/> is enabled so rain never compiles shaders mid-gameplay.
    /// </summary>
    internal void PrecompileResolve(bool normalMaps, bool reliefTargets, bool wetWorld, bool depthOnly = false)
    {
        var key = (ColourKey.March, ColourKey.Quality, ColourKey.Trails, ColourKey.Simple, ColourKey.Lighting, normalMaps, reliefTargets, wetWorld,
            depthOnly);
        if (_precompiledResolve == key) return;

        _precompiledResolve = key;
        var plain = new List<(string, string)>();
        AddResolveStages(_gpu, ColourKey.March, ColourKey.Quality, ColourKey.Trails, ColourKey.Simple, ColourKey.Lighting, normalMaps, reliefTargets,
            puddles: false, depthOnly, plain);
        if (wetWorld)
        {
            AddResolveStages(_gpu, ColourKey.March, ColourKey.Quality, ColourKey.Trails, ColourKey.Simple, ColourKey.Lighting, normalMaps,
                reliefTargets, puddles: true, depthOnly, plain);
        }
        _gpu.Shaders.PrecompileNative(plain);
    }

    /// <summary>
    /// Precompiles the SPIR-V of one colour set in parallel.
    /// </summary>
    static void PrecompileColour(IGpuContext gpu, bool march, int quality, bool simple, Frame.LightingMode lighting)
    {
        var plain = new List<(string, string)>();
        var tess = new List<(string, string, string, string)>();
        AddColourStages(gpu.HasTessellation, march, quality, simple, lighting, plain, tess);
        gpu.Shaders.PrecompileNative(plain);
        if (tess.Count > 0) gpu.Shaders.PrecompileNativeTessellated(tess);
    }

    /// <summary>
    /// Precompiles the SPIR-V of a trails colour set (including its base plain set) in parallel.
    /// </summary>
    static void PrecompileTrailed(IGpuContext gpu, bool march, int quality, bool simple, Frame.LightingMode lighting)
    {
        var plain = new List<(string, string)>();
        var tess = new List<(string, string, string, string)>();
        AddColourStages(gpu.HasTessellation, march, quality, simple, lighting, plain, tess);
        AddTrailedStages(gpu.HasTessellation, march, quality, simple, lighting, plain, tess);
        gpu.Shaders.PrecompileNative(plain);
        if (tess.Count > 0) gpu.Shaders.PrecompileNativeTessellated(tess);
    }

    /// <summary>
    /// Appends the depth and prepass stage sources used by <see cref="TerrainPrograms"/>'s constructor.
    /// </summary>
    static void AddDepthPrepassStages(bool hasTess, List<(string, string)> plain, List<(string, string, string, string)> tess)
    {
        string patchVs = TerrainShaders.PatchVertexNative();
        string depthFs = TerrainShaders.DepthFragmentNative();
        string prepassFs = TerrainShaders.PrepassFragmentNative();
        string prepassCutFs = TerrainShaders.PrepassFragmentNative(interiorCut: true);
        string resolvePreFs = TerrainShaders.PrepassResolveFragmentNative();
        string resolvePreCutFs = TerrainShaders.PrepassResolveFragmentNative(interiorCut: true);
        string resolvePreDepthFs = TerrainShaders.PrepassResolveFragmentNative(interiorCut: false, depthOnly: true);
        string resolvePreDepthCutFs = TerrainShaders.PrepassResolveFragmentNative(interiorCut: true, depthOnly: true);

        plain.Add((patchVs, depthFs));
        plain.Add((patchVs, prepassFs));
        plain.Add((patchVs, prepassCutFs));
        plain.Add((patchVs, resolvePreFs));
        plain.Add((patchVs, resolvePreCutFs));
        plain.Add((patchVs, resolvePreDepthFs));
        plain.Add((patchVs, resolvePreDepthCutFs));
        plain.Add((TerrainShaders.MeshInstancedDepthVertexNative(), depthFs));

        if (!hasTess) return;

        string patchTessVs = TerrainShaders.PatchVertexTessNative();
        string patchTc = TerrainShaders.PatchControlNative();
        string patchTe = TerrainShaders.PatchEvaluationNative();
        tess.Add((patchTessVs, patchTc, patchTe, prepassFs));
        tess.Add((patchTessVs, patchTc, patchTe, prepassCutFs));
        tess.Add((patchTessVs, patchTc, patchTe, resolvePreFs));
        tess.Add((patchTessVs, patchTc, patchTe, resolvePreCutFs));
        tess.Add((TerrainShaders.MeshVertexTessNative(), TerrainShaders.MeshControlNative(), TerrainShaders.MeshEvaluationDepthNative(), depthFs));
    }

    /// <summary>
    /// Appends the stage sources of <see cref="MakeColour"/> for the given flags.
    /// </summary>
    static void AddColourStages(bool hasTess, bool march, int quality, bool simple, Frame.LightingMode lighting, List<(string, string)> plain,
        List<(string, string, string, string)> tess)
    {
        string patchVs = TerrainShaders.PatchVertexNative();
        string meshVs = TerrainShaders.MeshVertexNative();
        string fNormal = TerrainShaders.FragmentNative(false, march, null, quality, trails: false, simple: simple, lighting: lighting);
        string fNoNormal = TerrainShaders.FragmentNative(false, march, false, quality, trails: false, simple: simple, lighting: lighting);
        string fCutNormal = TerrainShaders.FragmentNative(true, march, null, quality, trails: false, simple: simple, lighting: lighting);
        string fCutNoNormal = TerrainShaders.FragmentNative(true, march, false, quality, trails: false, simple: simple, lighting: lighting);
        string mNormal = TerrainShaders.MeshFragmentNative(march, null, quality, lighting);
        string mNoNormal = TerrainShaders.MeshFragmentNative(march, false, quality, lighting);
        string msNormal = TerrainShaders.MeshFragmentSolidNative(march, null, quality, lighting);
        string msNoNormal = TerrainShaders.MeshFragmentSolidNative(march, false, quality, lighting);

        plain.Add((patchVs, fNormal));
        plain.Add((patchVs, fNoNormal));
        plain.Add((patchVs, fCutNormal));
        plain.Add((patchVs, fCutNoNormal));
        plain.Add((meshVs, mNormal));
        plain.Add((meshVs, mNoNormal));
        plain.Add((meshVs, msNormal));
        plain.Add((meshVs, msNoNormal));

        if (!hasTess) return;

        string patchTessVs = TerrainShaders.PatchVertexTessNative();
        string patchTc = TerrainShaders.PatchControlNative();
        string patchTe = TerrainShaders.PatchEvaluationNative();
        string meshTessVs = TerrainShaders.MeshVertexTessNative();
        string meshTc = TerrainShaders.MeshControlNative();
        string meshTe = TerrainShaders.MeshEvaluationNative();
        tess.Add((patchTessVs, patchTc, patchTe, fNormal));
        tess.Add((patchTessVs, patchTc, patchTe, fCutNormal));
        tess.Add((meshTessVs, meshTc, meshTe, mNormal));
        tess.Add((meshTessVs, meshTc, meshTe, msNormal));
    }

    /// <summary>
    /// Appends the stage sources of <see cref="MakeTrailed"/> for the given flags.
    /// </summary>
    static void AddTrailedStages(bool hasTess, bool march, int quality, bool simple, Frame.LightingMode lighting, List<(string, string)> plain,
        List<(string, string, string, string)> tess)
    {
        string patchVs = TerrainShaders.PatchVertexNative();
        string fNormal = TerrainShaders.FragmentTrails(false, march, true, quality, simple, lighting);
        string fNoNormal = TerrainShaders.FragmentTrails(false, march, false, quality, simple, lighting);
        string fCutNormal = TerrainShaders.FragmentTrails(true, march, true, quality, simple, lighting);
        string fCutNoNormal = TerrainShaders.FragmentTrails(true, march, false, quality, simple, lighting);

        plain.Add((patchVs, fNormal));
        plain.Add((patchVs, fNoNormal));
        plain.Add((patchVs, fCutNormal));
        plain.Add((patchVs, fCutNoNormal));

        if (!hasTess) return;

        string patchTessVs = TerrainShaders.PatchVertexTessNative();
        string patchTc = TerrainShaders.PatchControlNative();
        string patchTe = TerrainShaders.PatchEvaluationNative();
        tess.Add((patchTessVs, patchTc, patchTe, fNormal));
        tess.Add((patchTessVs, patchTc, patchTe, fCutNormal));
    }

    /// <summary>
    /// Appends the resolve and relief pass stage sources used by <see cref="ResolveProgram"/> and <see cref="ReliefProgram"/>.
    /// </summary>
    static void AddResolveStages(IGpuContext gpu, bool march, int quality, bool trails, bool simple, Frame.LightingMode lighting, bool normalMaps,
        bool reliefTargets, bool puddles, bool depthOnly, List<(string, string)> plain)
    {
        string vs = TerrainShaders.ResolveVertexNative();
        bool rowsDown = !gpu.RenderTargetsBottomUp;
        bool feedback = gpu.HasFragmentStoresAndAtomics;
        bool? normal = normalMaps ? null : false;
        bool reliefRead = march && reliefTargets;

        if (reliefRead)
            plain.Add((vs, TerrainShaders.ReliefFragmentNative(quality, trails, simple, lighting, rowsDown: rowsDown, depthOnly: depthOnly)));

        plain.Add((vs, TerrainShaders.ResolveFragmentNative(march, normal, quality, trails, TerrainShaders.ResolvePart.Whole, simple, lighting,
            reliefRead, rowsDown: rowsDown, feedback: feedback, puddles: puddles, depthOnly: depthOnly)));

        if (!march || !TerrainResolveSplit.Enabled) return;

        plain.Add((vs, TerrainShaders.ResolveFragmentNative(march, normal, quality, trails, TerrainShaders.ResolvePart.Far, simple, lighting,
            reliefRead: false, rowsDown: rowsDown, feedback: feedback, puddles: puddles, depthOnly: depthOnly)));
        plain.Add((vs, TerrainShaders.ResolveFragmentNative(march, normal, quality, trails, TerrainShaders.ResolvePart.Near, simple, lighting,
            reliefRead, rowsDown: rowsDown, feedback: feedback, puddles: puddles, depthOnly: depthOnly)));
    }

    /// <summary>
    /// Frees every program and colour set.
    /// </summary>
    public void Dispose()
    {
        foreach (var p in new[] { PatchDepth, PatchPrepass, PatchPrepassCut, MeshDepth, PatchPrepassResolve, PatchPrepassResolveCut,
            PatchPrepassResolveDepth, PatchPrepassResolveDepthCut })
            p.Dispose();
        PatchPrepassResolveTess?.Dispose();
        PatchPrepassResolveCutTess?.Dispose();
        foreach (var p in _resolvePrograms.Values) p.Dispose();
        foreach (var p in _reliefPrograms.Values) p.Dispose();
        foreach (var set in _colourSets.Values) set.Dispose();
        PatchPrepassTess?.Dispose();
        PatchPrepassCutTess?.Dispose();
        MeshDepthTess?.Dispose();
    }
}
