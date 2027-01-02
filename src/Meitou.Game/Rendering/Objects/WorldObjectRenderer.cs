using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Data;
using Meitou.Data.Ogre;
using Meitou.Data.World;

using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Profiling;
using Meitou.Game.Rendering.Shadows;
using Meitou.Game.Rendering.Sky;
using Meitou.Game.Rendering.Terrain;
using SamplerInfo = Meitou.Game.Rendering.Gpu.Shaders.SamplerInfo;
using ScalarKind = Meitou.Game.Rendering.Gpu.Shaders.ScalarKind;

namespace Meitou.Game.Rendering.Objects;

/// <summary>
/// Draws the world's placed objects (docs/render-objects.md): buildings, map features and distant towns.
/// <list type="bullet">
/// <item>Zones around the camera are laid out on worker threads (<see cref="ObjectStreamer"/>); meshes decode on workers and upload in
/// steps (<see cref="ObjectMeshCache"/>); textures decode on workers (<see cref="WorldTextureCache"/>). <see cref="Update"/> drives it all.</item>
/// <item>Each instance picks a mesh LOD level by Kenshi's rule (<see cref="MeshLod"/>) and fades between levels and at the draw
/// distance with a dithered cross-fade; instances of one (mesh, material set, level) are drawn with one instanced call per part.</item>
/// <item>Towns with a baked distant mesh, and buildings' own distant meshes elsewhere, take over beyond <see cref="ObjectDistance"/>.</item>
/// <item>TERRAIN-mode map features go through the terrain shader (<see cref="TerrainRenderer.DrawMeshes"/>), one draw each, at their LOD
/// level.</item>
/// </list>
/// <see cref="Draw"/> can be called with any camera (e.g. the water reflection's) between <see cref="Update"/> calls.
/// </summary>
public sealed unsafe partial class WorldObjectRenderer : IObjectSpace, IDisposable
{
    #region Setup

    /// <summary>
    /// The frame and view constants the three native object programs share; <see cref="RecordDraws"/> prepares a segment's binding from it.
    /// </summary>
    readonly NativeFrame _nativeFrame;

    /// <summary>
    /// The install's asset locator: the caches and the material resolver load through it, and <see cref="MeshBounds"/> finds mesh files with it.
    /// </summary>
    readonly AssetLocator _assets;

    /// <summary>
    /// The colour program, the colour program without a discard (<see cref="EarlyDepth"/>: fully visible batches) and the depth (shadow caster)
    /// program, all native.
    /// </summary>
    readonly ReflectedProgram _colourProg, _solidProg, _depthProg, _blendedProg;

    /// <summary>
    /// Colour and solid program variants compiled on first use (no-ground-blend, feedback, no-probes and lean lighting).
    /// </summary>
    readonly Dictionary<(bool Solid, bool GroundBlend, bool Feedback, LightingMode Lighting), ReflectedProgram> _colourVariants = [];

    /// <summary>
    /// The ground band pass's programs by lighting mode (<see cref="PrepareBand"/>, <see cref="BuildingLodShaders.BandNative(LightingMode)"/>).
    /// </summary>
    readonly Dictionary<LightingMode, ReflectedProgram> _bandVariants = [];

    /// <summary>
    /// Feedback-recording variants of the startup colour, solid and blended programs.
    /// </summary>
    ReflectedProgram? _colourFb, _solidFb, _blendedFb;

    /// <summary>
    /// The objects' texture cache (decoded on workers, mip-streamed; <see cref="Textures"/>).
    /// </summary>
    readonly WorldTextureCache _textureCache;

    /// <summary>
    /// Which building programs faulted in the driver on an earlier run (<see cref="IGpuContext.GuardPipelines"/>, #2599): the full colour and solid
    /// programs fall back to their lean variants, and the see-through pass dithers in the opaque pass instead.
    /// </summary>
    readonly bool _colourFaulted, _solidFaulted, _seeThroughFaulted;

    /// <summary>
    /// Optional GPU visibility and mip feedback buffer shared with foliage (null or disabled when fragment storage atomics are unavailable).
    /// </summary>
    readonly TextureFeedback? _feedback;

    /// <summary>
    /// Finds the textures of a mesh's parts (<see cref="Resolver"/>).
    /// </summary>
    readonly MaterialResolver _resolver;

    /// <summary>
    /// The mesh cache's upload steps, run within the frame's budget at the end of each <see cref="Update(Vector3)"/>.
    /// </summary>
    readonly UploadQueue _uploads = new();

    /// <summary>
    /// The meshes: decoded on workers, uploaded in steps through <see cref="_uploads"/>, unloaded after their idle time.
    /// </summary>
    readonly ObjectMeshCache _meshes;

    /// <summary>
    /// The <c>MapKind.Clear</c> patches last seen by <see cref="Update(Vector3, double)"/>.
    /// </summary>
    MapPatches _clearSeen = MapPatches.Empty(MapKind.Clear);

    /// <summary>
    /// Lays out the zones around the camera on worker threads, and keeps the landmarks and the loose instances (ghosts, farm plants).
    /// </summary>
    readonly ObjectStreamer _streamer;

    /// <summary>
    /// The instances and buildings held out of the picture while they stream in.
    /// </summary>
    readonly LoadingBuildings _loadingBuildings = new();

    /// <summary>
    /// The world's placements: level data, runtime buildings, distant towns and the buildings' floors.
    /// </summary>
    readonly WorldObjects _objects;

    /// <summary>
    /// The distant towns (one per <see cref="WorldObjects.DistantTowns"/> entry) with their baked meshes.
    /// </summary>
    readonly List<TownDraw> _towns = [];

    /// <summary>
    /// The one material of distant towns and stand-ins: <see cref="DistantTowns.DiffuseTexture"/> times the vertex colour.
    /// </summary>
    readonly ObjectMaterialSet _distantMaterial;

    /// <summary>
    /// MEITOU_LOD_DEBUG: 1 colours solid surfaces by LOD level, 2 draws wireframe only coloured by level (green 0, yellow 1, orange 2, red 3, magenta
    /// manual, blue distant stand-ins).
    /// </summary>
    readonly int _debugLevels = int.TryParse(Environment.GetEnvironmentVariable("MEITOU_LOD_DEBUG"), out int dl) ? dl : 0;

    /// <summary>
    /// The native GPU API (docs/renderer-native.md 7.1 step 8; since phase 8 stage 1 the only one this renderer uses).
    /// </summary>
    public IGpuContext Gpu { get; }

    /// <summary>
    /// Makes the native programs, the caches and the streamer, starts the landmark collection on a worker when asked, and lists the distant towns.
    /// </summary>
    /// <param name="landmarks">Collect the world's landmarks (<see cref="LandmarkClass"/>) and keep them apart from the zones, to be drawn to
    /// <see cref="LandmarkDistance"/>. Without it (Faithful) every placement stays in its zone and the object distance rules all.</param>
    internal WorldObjectRenderer(IGpuContext gpu, AssetLocator assets, WorldObjects objects, bool landmarks = false,
        TextureFeedback? feedback = null)
    {
        Gpu = gpu;
        this._assets = assets;
        this._objects = objects;
        bool feedbackFaulted;
        (_colourFaulted, _solidFaulted, _seeThroughFaulted, feedbackFaulted) = GuardPipelines(gpu);
        _feedback = feedback is { Enabled: true } && !feedbackFaulted ? feedback : null;

        // Both native programs are made here with every handle resolved, never inside a draw (the GL programs they replace are not made).
        _nativeFrame = new NativeFrame(gpu);
        _colourProg = new ReflectedProgram(gpu, _nativeFrame, BuildingLodShaders.VertexNative(), BuildingLodShaders.FragmentNative(),
            "objects", RowLocation);
        _solidProg = new ReflectedProgram(gpu, _nativeFrame, BuildingLodShaders.VertexNative(),
            BuildingLodShaders.FragmentNative(solid: true), "objects solid", RowLocation);
        _depthProg = new ReflectedProgram(gpu, _nativeFrame, BuildingLodShaders.VertexNative(), BuildingLodShaders.DepthNative(),
            "objects depth", RowLocation);
        _blendedProg = new ReflectedProgram(gpu, _nativeFrame, BuildingLodShaders.VertexNative(), BuildingLodShaders.BlendedNative(),
            "objects see-through", RowLocation);
        Display.WindowKeepAlive.Tick();
        if (_feedback is not null)
        {
            GpuSetLayout[] fbOwn = [_feedback.SetLayout];
            _colourFb = new ReflectedProgram(gpu, _nativeFrame, BuildingLodShaders.VertexNative(), BuildingLodShaders.FragmentNative(feedback: true),
                "objects feedback", RowLocation, fbOwn);
            _solidFb = new ReflectedProgram(gpu, _nativeFrame, BuildingLodShaders.VertexNative(),
                BuildingLodShaders.FragmentNative(solid: true, feedback: true), "objects solid feedback", RowLocation, fbOwn);
            _blendedFb = new ReflectedProgram(gpu, _nativeFrame, BuildingLodShaders.VertexNative(), BuildingLodShaders.BlendedNative(feedback: true),
                "objects see-through feedback", RowLocation, fbOwn);
            Display.WindowKeepAlive.Tick();
        }
        _glassScene = new GlassScene(gpu);
        _textureCache = new WorldTextureCache(gpu, assets, "object textures") { Share = TextureShare.For(gpu), Feedback = _feedback };
        var library = assets.Materials;
        _resolver = new MaterialResolver(objects.Database, library, assets);
        _meshes = new ObjectMeshCache(gpu, assets, _uploads);
        Display.WindowKeepAlive.Tick();
        _meshes.Unloaded = gpu =>
        {
            _unloadedMeshes.Add(gpu);
            RemoveBatches(gpu);
        };
        _streamer = new ObjectStreamer(objects, _meshes) { Removed = _loadingBuildings.Removed };
        Doors = new DoorPoses(this);
        Joints = new JointPoses(Rotors);
        Farms = new FarmPlants(_streamer);
        Moving = new MovingMeshes(_streamer);
        if (landmarks)
        {
            _landmarkClass = new LandmarkClass(assets);
            _streamer.WaitForLandmarks = true;
            var collectWatch = Stopwatch.StartNew();
            _landmarkTask = Task.Run(() =>
            {
                var found = _landmarkClass.Collect(objects);
                _landmarkMs = collectWatch.Elapsed.TotalMilliseconds;
                return found;
            });
        }
        var distant = new SurfaceMaterial { Description = "DistantTown (vertex colour x texture x 1.5)", Diffuse = DistantTowns.DiffuseTexture,
            VertexColours = true, SpecularMult = 0 };
        var distantDiffuse = _textureCache.Get(distant.Diffuse, false);
        // its coordinates are the towns' own, not the mesh's: mip streaming leaves it
        if (distantDiffuse is not null) distantDiffuse.KeepAllMips = true;
        _distantMaterial = new ObjectMaterialSet([new ObjectPartMaterial(distant, distantDiffuse, null, null, null)]);
        _scaffoldGrid = _textureCache.Get(ScaffoldTexture, false);
        if (_scaffoldGrid is not null) _scaffoldGrid.KeepAllMips = true;   // drawn at every site, at its own tiling
        foreach (var t in objects.DistantTowns)
            _towns.Add(new TownDraw { Town = t, Mesh = _meshes.Get(t.MeshPath, distant: true), Centre = t.Position });
    }

    /// <summary>
    /// Optional synthetic indoor room volume for the graphics test studio (<see cref="Scenarios.GraphicsStudio"/>): supplies <see cref="InteriorFor"/>
    /// and <see cref="GiInteriorFocus"/> so DDGI room probes and traced indoor lamps operate inside the Cornell Box.
    /// </summary>
    internal InteriorVolume? StudioRoom { get; set; }

    /// <summary>
    /// Optional explicit material overrides for synthetic/studio placements, keyed by placement id or mesh path.
    /// </summary>
    internal Dictionary<string, SurfaceMaterial>? StudioMaterials { get; set; }

    /// <summary>
    /// The object mesh cache (exposed for registering procedural studio meshes).
    /// </summary>
    internal ObjectMeshCache MeshCache => _meshes;

    /// <summary>
    /// The object texture cache (exposed for registering procedural studio textures).
    /// </summary>
    internal WorldTextureCache TextureCache => _textureCache;

    /// <summary>
    /// Finds the textures of a mesh's parts (the <see cref="DebrisRenderer"/> shares it).
    /// </summary>
    public MaterialResolver Resolver => _resolver;

    /// <summary>
    /// The doors' open amounts and the door parts' poses.
    /// </summary>
    internal DoorPoses Doors { get; }

    /// <summary>
    /// The parts that turn by themselves; the host advances them once a frame.
    /// </summary>
    public RotatingParts Rotors { get; } = new();

    /// <summary>
    /// The turrets' turns and the poses of the parts with joints (turrets and rotating parts).
    /// </summary>
    internal JointPoses Joints { get; }

    /// <summary>
    /// The crops of the player's farms.
    /// </summary>
    internal FarmPlants Farms { get; }

    /// <summary>
    /// The meshes the host moves every frame (the code mods' moving meshes).
    /// </summary>
    internal MovingMeshes Moving { get; }

    /// <summary>
    /// Logs the generated LOD levels' counts and frees the programs, the streamer, the caches and the placements.
    /// </summary>
    public void Dispose()
    {
        if (ObjectLodGen.Built + ObjectLodGen.Cached > 0)
        {
            Console.WriteLine($"object lods  {ObjectLodGen.Built} meshes generated " +
                $"({Stopwatch.GetElapsedTime(0, ObjectLodGen.BuildTicks).TotalSeconds:0.0} s of worker time), " +
                $"{ObjectLodGen.Cached} read from the cache, {ObjectLodGen.Skipped} too small or not eligible");
        }
        DisposeBuildingIcons();
        DisposeSelection();
        _colourProg.Dispose();
        _solidProg.Dispose();
        foreach (var variant in _colourVariants.Values) variant.Dispose();
        foreach (var band in _bandVariants.Values) band.Dispose();
        _colourFb?.Dispose();
        _solidFb?.Dispose();
        _blendedFb?.Dispose();
        _stageProg?.Dispose();
        _depthProg.Dispose();
        _blendedProg.Dispose();
        _motionMeshes?.Dispose();
        _glassScene.Dispose();
        _nativeFrame.Dispose();
        _streamer.Dispose();
        _meshes.Dispose();
        _textureCache.Dispose();
        _objects.Dispose();
    }

    /// <summary>
    /// A distant town and its baked mesh, with the bounds taken from the mesh once it is resident.
    /// </summary>
    sealed class TownDraw
    {
        /// <summary>
        /// The town (its position and mesh path).
        /// </summary>
        public required DistantTown Town;

        /// <summary>
        /// Its baked distant mesh in the mesh cache.
        /// </summary>
        public required ObjectMesh Mesh;

        /// <summary>
        /// The bounds' centre in the world: the town's position until resolved, then that plus the mesh's centre.
        /// </summary>
        public Vector3 Centre;

        /// <summary>
        /// The bounds' radius (world units): 2500 until the mesh is resident.
        /// </summary>
        public float Radius = 2500;

        /// <summary>
        /// The bounds were taken from the resident mesh (<see cref="ResolveTowns"/>).
        /// </summary>
        public bool Resolved;
    }

    #endregion

    #region Ranges and switches

    /// <summary>
    /// How long an object takes to fade in once it is drawable, in seconds (0: at once; the offscreen pictures, which wait for what streams in and
    /// must repeat). Docs/render-objects.md "Fade in".
    /// </summary>
    public float AppearFade;

    /// <summary>
    /// <see cref="AppearFade"/> in the game (Engine choice: the original shows a streamed object at once).
    /// </summary>
    public const float InteractiveAppearFade = 0.5f;

    /// <summary>
    /// An instance whose mesh comes back within this many ms of leaving (a mesh remade at other levels) does not fade in again.
    /// </summary>
    const long RemadeWithin = 300;

    /// <summary>
    /// The guard behind <see cref="Guard"/> (null: no clamp).
    /// </summary>
    VramGuard? _guard;

    /// <summary>
    /// Interactive use (non-zero): bounded upload work per frame. 0 (screenshots): no limit.
    /// </summary>
    public int LoadBudget { get; set; }

    /// <summary>
    /// Colour real building parts owned by a BUILDING with <c>is sign</c> yellow while the highlight action is held.
    /// </summary>
    public bool HighlightSigns { get; set; }

    /// <summary>
    /// Whether a placement's EMISSIVE parts are dark now (its lights are off; <see cref="WorldLamps.EmissiveDark"/>); null: every one glows.
    /// </summary>
    public Func<string, bool>? EmissiveDark { get; set; }

    /// <summary>
    /// Real (full detail) objects are drawn up to this distance (<see cref="MeshLod.Value"/>-like: camera to bounds centre minus radius);
    /// buildings' parts have their own limits too (<see cref="ObjectRanges.PartRenderingDistance"/>). Beyond it distant towns take over.
    /// </summary>
    public float ObjectDistance { get; set; } = 12000;

    /// <summary>
    /// Landmarks (<see cref="LandmarkClass"/>) are drawn up to this distance instead of <see cref="ObjectDistance"/> (0: none, they use the object
    /// distance).
    /// </summary>
    public float LandmarkDistance { get; set; }

    /// <summary>
    /// The switch "Draw distances" is on Meitou: landmarks are drawn to <see cref="LandmarkDistance"/> and small building parts reach farther with a
    /// raised <see cref="ObjectDistance"/> (<see cref="PartReach"/>). Off (Faithful) landmarks stop at <see cref="ObjectDistance"/> like everything
    /// else (the landmark distance is kept for when the switch goes back) and the parts at <see cref="ObjectRanges.ObjectsViewRange"/>.
    /// </summary>
    public bool MeitouReach { get; set; } = true;

    /// <summary>
    /// Draw the Ashland Skylink to the landmark distance, as the other landmarks; off, only from <see cref="SkylinkNear"/>
    /// (<see cref="SkylinkWeight"/>).
    /// </summary>
    public bool SkylinkFar { get; set; } = true;

    /// <summary>
    /// How near its foot the Skylink is drawn with <see cref="SkylinkFar"/> off (engine choice): the Faithful object distance, which stands for the
    /// game's loading a map feature with the zones around the camera (<see cref="ObjectRanges.FeatureRangeZones"/>).
    /// </summary>
    const float SkylinkNear = Enhancements.FaithfulObjectDistance;

    /// <summary>
    /// Stand-ins and distant towns take over at this distance when it is past <see cref="ObjectDistance"/> (0: at the object distance). The water
    /// reflection sets it to the scene's object distance while it draws real objects to its own shorter reach, so a building the scene still shows
    /// as built never mirrors as its stand-in (#668); between the two it mirrors nothing.
    /// </summary>
    public float StandInDistance { get; set; }

    /// <summary>
    /// Ogre's camera LOD bias as a distance factor: the LOD value is multiplied by it, so above 1 coarser levels come sooner, below 1 later.
    /// </summary>
    public float LodBias { get; set; } = 1;

    /// <summary>
    /// The main camera's pixels per radian (set each frame by the world frame): what the generated levels' distances are worked out with
    /// (<see cref="ObjectLodGen"/>); 0: not known yet.
    /// </summary>
    public float LodPixelsPerRadian { get; set; }

    /// <summary>
    /// The lens's share of the LOD value (<see cref="MeshLod.LensFactor"/>, set each frame by the world frame): under 1 through a lens longer than
    /// the game's.
    /// </summary>
    public float LensLod { get; set; } = 1;

    /// <summary>
    /// Colour batches are drawn nearest first (Meitou, with the reach switch: early depth rejection of the shading of what a nearer batch covers);
    /// off: in the order they were first met.
    /// </summary>
    public bool SortNearestFirst { get; set; }

    /// <summary>
    /// Distant towns and buildings' distant meshes are drawn up to this distance (the game: its <c>distant town range</c> in zones).
    /// </summary>
    public float DistantRange { get; set; } = ObjectRanges.MaxDistantTownRangeZones * WorldLayout.ZoneSize;

    /// <summary>
    /// Draw nothing but the real objects (no distant meshes): the game with distant towns off.
    /// </summary>
    public bool NoDistant { get; set; }

    /// <summary>
    /// The memory-pressure guard (<see cref="VramGuard"/>): its range scale shortens <see cref="ObjectDistance"/> and <see cref="DistantRange"/>
    /// while the video memory is nearly used up, and the caches stop loading and evict. Null: no clamp.
    /// </summary>
    public VramGuard? Guard
    {
        get => _guard;
        set
        {
            _guard = value;
            _textureCache.Guard = value;
            _meshes.Guard = value;
        }
    }

    /// <summary>
    /// The ranges as drawn and streamed: the settings times the guard's scale (exactly the settings while it is 1).
    /// </summary>
    float RealRange => ObjectDistance * (_guard?.RangeScale ?? 1f);

    /// <summary>
    /// How far a landmark is drawn and streamed: <see cref="LandmarkDistance"/> times the guard's scale, never less than <see cref="RealRange"/> (0:
    /// the object distance).
    /// </summary>
    float LandmarkReach => MeitouReach ? Math.Max(RealRange, LandmarkDistance * (_guard?.RangeScale ?? 1f)) : RealRange;

    /// <summary>
    /// How far a small building part is drawn and streamed (half of it for a turret's, <see cref="ObjectRanges.PartRenderingDistance"/>): the game's
    /// default objects view range, and in Meitou longer in step with an object distance raised over the slider's start value (engine choice: the
    /// game has a slider for it, 1000 to 8000; Meitou has the one object distance for both). Never shorter, so up to the start value nothing changes.
    /// </summary>
    float PartReach => MeitouReach
        ? ObjectRanges.ObjectsViewRange * Math.Max(1, RealRange / Enhancements.MeitouObjectDistance)
        : ObjectRanges.ObjectsViewRange;

    /// <summary>
    /// Where the stand-ins and distant towns fade in: <see cref="StandInDistance"/> times the guard's scale, never less than <see cref="RealRange"/>.
    /// </summary>
    float StandInRange => Math.Max(RealRange, StandInDistance * (_guard?.RangeScale ?? 1f));

    /// <summary>
    /// How far distant towns and stand-ins are drawn and streamed: <see cref="DistantRange"/> times the guard's scale.
    /// </summary>
    float DistantReach => DistantRange * (_guard?.RangeScale ?? 1f);

    /// <summary>
    /// Whether the landmarks are kept apart from the zones (the renderer was made with them).
    /// </summary>
    public bool HasLandmarks => _landmarkClass is not null;

    #endregion

    #region Statistics

    /// <summary>
    /// Sums over every <see cref="Draw"/> since the start, [0, ...] colour (scene and reflection), [1, ...] depth (shadow cascades):
    /// instances, triangles, draw calls, part-limited instances, calls of Draw (a benchmark statistic; the caller divides by its frames).
    /// </summary>
    public readonly long[,] Totals = new long[2, 5];

    /// <summary>
    /// The instances in range still waiting for their mesh after the last update's scans (part of <see cref="Pending"/>).
    /// </summary>
    int _unresolvedInRange;

    /// <summary>
    /// Colour draws of parts whose diffuse map was not resident (drawn grey) and, at the same moment, textures waiting for a finer image,
    /// the largest of each since <see cref="TakePopStats"/> (the benchmark's pop-in lines).
    /// </summary>
    int _untexturedDraws, _untexturedMax, _heldNear, _coarseDraws, _coarseMax;

    /// <summary>
    /// Instances drawn by the last <see cref="Draw"/>.
    /// </summary>
    public int DrawnInstances { get; private set; }

    /// <summary>
    /// The triangles drawn by the last <see cref="Draw"/>.
    /// </summary>
    public long DrawnTriangles { get; private set; }

    /// <summary>
    /// The draw calls of the last <see cref="Draw"/>, the terrain shader's TERRAIN-mode draws included.
    /// </summary>
    public int DrawCalls { get; private set; }

    /// <summary>
    /// Real instances the last <see cref="Draw"/> left out because of their part distance (<see cref="ObjectRanges.PartRenderingDistance"/>)
    /// although within the object distance (in or out of view; a benchmark statistic).
    /// </summary>
    public int PartLimited { get; private set; }

    /// <summary>
    /// The CPU time of the last <see cref="Draw"/> (ms).
    /// </summary>
    public double LastDrawCpuMs { get; private set; }

    /// <summary>
    /// The time of the last <see cref="Update(Vector3)"/> (ms); an interactive one over 6 ms is noted in the spike log.
    /// </summary>
    public double LastUpdateMs { get; private set; }

    /// <summary>
    /// Requested work: zone layouts, meshes and textures, including used textures deferred by memory pressure.
    /// </summary>
    public int Pending => _streamer.Pending + _meshes.Pending + _uploads.Count + _textureCache.AwaitedCount + _textureCache.UnresidentUsedCount
        + _unresolvedInRange + (_landmarkTask is not null ? 1 : 0);

    /// <summary>
    /// <see cref="Pending"/> as the loading screen waits for it (<see cref="ObjectMeshCache.LoadingPending"/>).
    /// </summary>
    public int LoadingPending => _streamer.Pending + _meshes.LoadingPending + _uploads.Count + _textureCache.AwaitedCount
        + _textureCache.UnresidentUsedCount + _unresolvedInRange + (_landmarkTask is not null ? 1 : 0);

    /// <summary>
    /// What <see cref="Pending"/> is made of, for the loading log.
    /// </summary>
    public string PendingDetail => $"zones {_streamer.Pending}, meshes {_meshes.Pending}, uploads {_uploads.Count}, " +
        $"textures {_textureCache.AwaitedCount} loading {_textureCache.UnresidentUsedCount} deferred, unresolved {_unresolvedInRange}, " +
        $"landmarks {(_landmarkTask is not null ? 1 : 0)}";

    /// <summary>
    /// Warnings to log: each update writes them, with the caches' own (at most 30 in all), and clears them.
    /// </summary>
    public List<string> Messages { get; } = [];

    /// <summary>
    /// GPU memory held by streamed meshes and textures, for the stats line and the window title.
    /// </summary>
    public long ResidentBytes => _meshes.Bytes + _textureCache.ResidentBytes;

    /// <summary>
    /// The objects' texture cache (the VRAM dump lists it).
    /// </summary>
    public WorldTextureCache Textures => _textureCache;

    /// <summary>
    /// The resident meshes and textures in words (megabytes, counts, unloads, reloads, meshes remade finer or coarser), for the log and the
    /// VRAM report.
    /// </summary>
    public string ResidentDescription => $"{_meshes.Bytes / 1048576.0:0} MB in {_meshes.Resident} meshes ({_meshes.Unloads} unloaded, " +
        $"{_meshes.Reloads} reloaded, {_meshes.Refined} remade finer, {_meshes.Coarsened} coarser), {_textureCache.Describe()}";

    /// <summary>
    /// Meshes drawn in a reduced form while the full one loads (<see cref="ObjectMeshCache"/>).
    /// </summary>
    public int MeshesAwaitingDetail => _meshes.Upgrading;

    /// <summary>
    /// A benchmark statistic: the resolved real instances' bounding radii (world units, scaled) as percentiles, and how many have the
    /// part distance of <see cref="ObjectStreamer.PartReach"/> (small building parts) rather than none.
    /// </summary>
    public string SizeSurvey()
    {
        var radii = _streamer.AllZones.SelectMany(z => z.Real).Where(i => i.Gpu is not null).Select(i => i.Radius).Order().ToArray();
        if (radii.Length == 0) return "no resolved instances";
        int limited = _streamer.AllZones.SelectMany(z => z.Real).Count(i => i.Gpu is not null && i.Limit < float.MaxValue / 2);
        float P(double q) => radii[Math.Min((int)(radii.Length * q), radii.Length - 1)];
        return string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"{radii.Length} resolved real instances, radius p10 {P(0.1):0} / p25 {P(0.25):0} / p50 {P(0.5):0} / p75 {P(0.75):0} / p90 {P(0.9):0} " +
            $"/ max {radii[^1]:0}; {limited} with a part distance (<= {_streamer.PartReach:0} units)");
    }

    /// <summary>
    /// A line about what is loaded, for the log: zones, instances (resolved, landmarks), meshes, distant towns and the world's placements.
    /// </summary>
    public string Describe() =>
        $"{_streamer.Loaded} zones, {_streamer.Instances:N0} instances ({_streamer.Resolved:N0} resolved" +
        $"{(_streamer.LandmarkZone is { } lz ? $", of them {lz.Real.Count(i => i.Gpu is not null)} of {lz.Real.Count} landmarks" : "")}), " +
        $"{_meshes.Resident}/{_meshes.Total} meshes requested or resident, resident: {ResidentDescription}, " +
        $"{_towns.Count(t => t.Mesh.Status == ObjectMesh.State.Resident)}/{_towns.Count} distant towns; {_objects.Describe()}";

    /// <summary>
    /// The benchmark's pop-in counts, then starts over: the most untextured and coarse-level draws of one pass, the textures refining now, and the
    /// near instances held while their mesh is remade.
    /// </summary>
    public (int Untextured, int Refining, int Held, int Coarse) TakePopStats()
    {
        var result = (Math.Max(_untexturedMax, _untexturedDraws), _textureCache.Refining, heldNear: _heldNear, Math.Max(_coarseMax, _coarseDraws));
        _untexturedDraws = _untexturedMax = _heldNear = _coarseDraws = _coarseMax = 0;
        return result;
    }

    /// <summary>
    /// Adds this pass's instances, triangles, draw calls and part-limited instances to <see cref="Totals"/> (row 0 colour, 1 depth) and counts it.
    /// </summary>
    void AddTotals()
    {
        int kind = _depthPass ? 1 : 0;
        (Totals[kind, 0], Totals[kind, 1], Totals[kind, 2], Totals[kind, 3], Totals[kind, 4]) =
            (Totals[kind, 0] + DrawnInstances, Totals[kind, 1] + DrawnTriangles, Totals[kind, 2] + DrawCalls, Totals[kind, 3] + PartLimited,
                    Totals[kind, 4] + 1);
    }

    #endregion

    #region Runtime buildings and construction sites (docs/render-objects.md "Construction sites")

    /// <summary>
    /// The key prefix of a ground item's placement (see <see cref="WorldObjects.GroundKeyPrefix"/>).
    /// </summary>
    public const string GroundKeyPrefix = WorldObjects.GroundKeyPrefix;

    /// <summary>
    /// The scaffold grid of the sites (the CONSTRUCTION unit <c>scaffold</c>, docs/formats/runtime-materials.md).
    /// </summary>
    const string ScaffoldTexture = "construction.dds";

    /// <summary>
    /// The sites behind <see cref="Construction"/>.
    /// </summary>
    IReadOnlyDictionary<string, float>? _construction;

    /// <summary>
    /// The scaffold grid (<see cref="ScaffoldTexture"/>) with all its mips kept; null when the install has none.
    /// </summary>
    readonly WorldTexture? _scaffoldGrid;

    /// <summary>
    /// A building the player placed (or replaced in place): part of its zone from now on (laid out apart from the rest of an already loaded zone).
    /// Moving an existing placement into another zone removes its old parts from the previous zone; changing one within its zone, or standing a level
    /// building elsewhere (the level editor's move), replaces its parts once the new layout is ready.
    /// </summary>
    public void AddRuntime(BuildingPlacement placement)
    {
        var previous = _objects.PutRuntime(placement);
        if (previous is not null && previous.Zone != placement.Zone)
        {
            if (previous.DestroyedOverride is not null && _objects.IsFixed(previous.Zone, previous.Key))
                _streamer.Reload([previous.Zone]);
            else
                _streamer.RemoveRuntime(placement.Key, previous.InstanceId, previous.Zone);
        }

        bool replace = previous is not null ? previous.Zone == placement.Zone : _objects.IsFixed(placement.Zone, placement.Key);
        _streamer.AddRuntime(placement, replace);
    }

    /// <summary>
    /// A placed building is gone: its parts leave the zone. A town house's override is gone: its zone is laid out again, from the level data.
    /// </summary>
    public void RemoveRuntime(string instanceId)
    {
        if (_objects.RemoveRuntime(instanceId) is not { } removed) return;
        if (removed.DestroyedOverride is not null && _objects.IsFixed(removed.Zone, removed.Key))
            _streamer.Reload([removed.Zone]);
        else
            _streamer.RemoveRuntime(instanceId, removed.InstanceId, removed.Zone);
    }

    /// <summary>
    /// The level editor cleared a level-data building (<paramref name="on"/> false: put it back): its zone is laid out again.
    /// </summary>
    public void SetCleared(BuildingPlacement placement, bool on)
    {
        if (_objects.SetCleared(placement.Key, on)) _streamer.Reload([placement.Zone]);
    }

    /// <summary>
    /// The map features of a zone changed (the level editor): the zone is laid out again.
    /// </summary>
    public void FeaturesChanged(ZoneCoordinate zone)
    {
        _objects.InvalidateFeatures(zone);
        _streamer.Reload([zone]);
    }

    /// <summary>
    /// Forgets every runtime building (a loaded save replaces the world) and lays out the zones that had one again.
    /// </summary>
    public void ClearRuntime() => _streamer.Reload(_objects.ClearRuntime());

    /// <summary>
    /// The sites under construction: placement id to the look's <c>f</c> (docs/game/buildings-production.md "Construction look"). A listed building
    /// draws only the part below 1.2 f of each mesh's height, and a scaffold grid above. Read on the render thread; the host replaces it as it likes.
    /// </summary>
    public IReadOnlyDictionary<string, float>? Construction { get => _construction; set => _construction = value; }

    /// <summary>
    /// Whether a real instance belongs to a construction site (<see cref="Construction"/>), by its building's placement id.
    /// </summary>
    bool UnderConstruction(ObjectStreamer.Instance inst) =>
        _construction is { Count: > 0 } sites && !inst.Stand && sites.ContainsKey(inst.Placed.ParentPlacementId ?? inst.Placed.PlacementId);

    #endregion

    #region Placement ghosts (docs/render-objects.md "Placement ghost")

    /// <summary>
    /// The ghosts drawn, a slot each, kept between <see cref="SetGhosts"/> calls.
    /// </summary>
    readonly List<GhostSlot> _ghostSlots = [];

    /// <summary>
    /// There is at least one ghost: <see cref="Draw"/> draws them.
    /// </summary>
    bool _ghostsDrawn;

    /// <summary>
    /// One placement ghost: a building's parts laid out at the origin, drawn at <paramref name="World"/> (rotation, then position) in the tint of
    /// <paramref name="State"/>.
    /// </summary>
    public readonly record struct GhostDraw(IReadOnlyList<PlacedMesh> Parts, Matrix4x4 World, GhostState State);

    /// <summary>
    /// The tint of a ghost: the one at the cursor can be placed or not; a queued one waits for Confirm.
    /// </summary>
    public enum GhostState
    {
        /// <summary>
        /// At the cursor and placeable: tinted green.
        /// </summary>
        Valid,

        /// <summary>
        /// At the cursor but not placeable: tinted red.
        /// </summary>
        Invalid,

        /// <summary>
        /// Queued, waiting for Confirm: tinted blue in Faithful mode, settled with brass outline in Meitou mode.
        /// </summary>
        Queued,

        /// <summary>
        /// Queued and currently selected with the translation gizmo (Meitou mode): settled normal colour with bright brass-light outline.
        /// </summary>
        QueuedSelected,

        /// <summary>
        /// Building usage node / interaction spot marker: always rendered as translucent green even in Meitou ghost mode (its mesh carries no surface
        /// texture of its own).
        /// </summary>
        UseNode
    }

    /// <summary>
    /// When true (Meitou UI mode), placement ghosts render in normal material colours with a white highlight sheen and crisp green/red/brass
    /// silhouette outlines instead of the Faithful flat green/red/blue ghost tints.
    /// </summary>
    public bool MeitouGhosts { get; set; }

    /// <summary>
    /// The placement ghosts of Build mode (docs/render-objects.md "Placement ghost"): each list of parts is laid out once (the same list keeps its
    /// instances), the transforms follow every call. Empty: no ghost.
    /// </summary>
    public void SetGhosts(IReadOnlyList<GhostDraw> ghosts)
    {
        while (_ghostSlots.Count > ghosts.Count)
        {
            DropGhost(_ghostSlots[^1]);
            _ghostSlots.RemoveAt(_ghostSlots.Count - 1);
        }
        while (_ghostSlots.Count < ghosts.Count) _ghostSlots.Add(new());
        for (int s = 0; s < ghosts.Count; s++)
        {
            var (parts, world, state) = ghosts[s];
            var slot = _ghostSlots[s];
            if (!ReferenceEquals(parts, slot.Parts))
            {
                DropGhost(slot);
                slot.Parts = parts;
                slot.Base = [.. parts.Where(p => !p.RenderHidden)];
                foreach (var p in slot.Base) slot.Instances.Add(_streamer.MakeLoose(p, inWorld: false));
            }
            slot.State = state;
            for (int i = 0; i < slot.Instances.Count; i++)
            {
                var transform = slot.Base[i].Transform * world;
                var inst = slot.Instances[i];
                inst.Placed = slot.Base[i] with { Transform = transform };
                inst.Transform = transform;
                if (inst.Gpu is null && inst.Mesh.Status == ObjectMesh.State.Resident && Resolve(inst))
                    _streamer.Loose.Unresolved.Remove(inst);
                inst.Centre = inst.Gpu is { } gpu ? Vector3.Transform(gpu.Centre, transform) : transform.Translation;
            }
        }
        _ghostsDrawn = _ghostSlots.Count > 0;
    }

    /// <summary>
    /// Gives a slot's loose instances back to the streamer and empties it.
    /// </summary>
    void DropGhost(GhostSlot slot)
    {
        foreach (var inst in slot.Instances) _streamer.DropLoose(inst);
        slot.Instances.Clear();
        slot.Parts = null;
        slot.Base = [];
    }

    /// <summary>
    /// Sun direction of the last main-view colour pass, reused by <see cref="DrawSelectionMasks"/> so post-process ghost previews match scene lighting.
    /// </summary>
    Vector3 _lastLightDir = Vector3.UnitY;

    /// <summary>
    /// The ghosts' instances into the batches at their LOD levels (Faithful mode), or directly into the post-process ghost mask
    /// (<see cref="RecordGhostOutline"/>) when <see cref="MeitouGhosts"/> is set so Meitou ghosts and usage-node markers render with smooth true
    /// alpha blending after GI, AO and upscaling without writing dithered depth into the scene.
    /// </summary>
    void DrawGhosts(Vector3 eye, Vector4[] frustum, long now)
    {
        if (InReflection) return;

        bool meitou = MeitouGhosts;
        foreach (var slot in _ghostSlots)
        {
            if (HasPendingGhostPart(slot)) continue;

            int tint = slot.State switch
            {
                GhostState.Valid => BatchKind.Ghost,
                GhostState.Invalid => BatchKind.GhostBad,
                GhostState.UseNode => BatchKind.GhostMarker,
                _ => BatchKind.GhostQueued,
            };
            foreach (var inst in slot.Instances)
            {
                if (inst.Gpu is not { } gpu) continue;
                if (!ReferenceEquals(inst.Mesh.Gpu, gpu))
                {
                    Unresolve(_streamer.Loose, inst);
                    continue;
                }
                float value = Vector3.Distance(inst.Centre, eye) - inst.Radius;
                if (!FrustumTests.SphereVisible(frustum, inst.Centre, inst.Radius)) continue;
                inst.Mesh.LastUsed = now;
                DrawnInstances++;
                int level = Math.Max(gpu.Curve.Select(Math.Max(value, 0) * LodBias), gpu.MinLevel);

                if (meitou)
                {
                    RecordGhostOutline(slot.State, gpu, inst.Materials!, level, inst.Transform, value, BackCulled(inst.Placed), inst.Centre,
                        inst.Radius);
                    continue;
                }

                Add(gpu, inst.Materials!, level, inst.Transform, 0, 0.65f, value, ghost: tint);
            }
        }
    }

    /// <summary>
    /// Whether any loadable part of <paramref name="slot"/> has not finished resolving yet (prevents partial interior debris from flashing before
    /// its building shell resolves).
    /// </summary>
    static bool HasPendingGhostPart(GhostSlot slot)
    {
        foreach (var inst in slot.Instances)
            if (inst.Gpu is null && inst.Mesh.Status != ObjectMesh.State.Failed) return true;
        return false;
    }

    /// <summary>
    /// One slot per ghost drawn: the parts list its instances were made from, those instances, and the tint it is drawn in now.
    /// </summary>
    sealed class GhostSlot
    {
        /// <summary>
        /// The parts list the instances were made from (compared by reference; null: none).
        /// </summary>
        public object? Parts;

        /// <summary>
        /// The parts laid out at the origin, the interior parts left out.
        /// </summary>
        public PlacedMesh[] Base = [];

        /// <summary>
        /// One loose instance per part of <see cref="Base"/>, at the ghost's transform.
        /// </summary>
        public readonly List<ObjectStreamer.Instance> Instances = [];

        /// <summary>
        /// The tint the ghost is drawn in now.
        /// </summary>
        public GhostState State;
    }

    #endregion

    #region Streaming

    /// <summary>
    /// The render-thread time per frame (ms) that uploads and resolving take at most while <see cref="Covered"/>.
    /// </summary>
    const double CoveredBudgetMs = 16;

    /// <summary>
    /// A camera move farther than this between two mark passes (a second apart) is a cut or a flight, not travel (the host's flight distance).
    /// </summary>
    const float CutDistance = 10000;

    /// <summary>
    /// The landmarks being collected (all zones laid out once on a worker, about a second), the class that tells them, and what they cost.
    /// </summary>
    Task<List<(PlacedMesh Placed, float Radius)>>? _landmarkTask;

    /// <summary>
    /// The class that tells the landmarks (null: none kept apart, every placement stays in its zone).
    /// </summary>
    readonly LandmarkClass? _landmarkClass;

    /// <summary>
    /// The worker time the landmark collection took (ms), for the log line.
    /// </summary>
    double _landmarkMs;

    /// <summary>
    /// The eye of the last <see cref="Update(Vector3, double)"/>.
    /// </summary>
    Vector3 _eyeNow;

    /// <summary>
    /// How far ahead of the eye (world units) the textures are kept ready for: the camera's speed over half a second, at most 30000; 0 after a cut or
    /// during a flight (<see cref="UpdateNeedMargin"/>).
    /// </summary>
    float _needMargin;

    /// <summary>
    /// The meshes the cache unloaded since the last update: the instances resolved to them wait for them again.
    /// </summary>
    readonly HashSet<GpuObjectMesh> _unloadedMeshes = [];

    /// <summary>
    /// The material sets marked in this mark pass: their nearest needs are offered to the textures' mip streaming.
    /// </summary>
    readonly List<ObjectMaterialSet> _markedSets = [];

    /// <summary>
    /// The meshes marked in this mark pass: their nearest needs decide their finest LOD level.
    /// </summary>
    readonly List<ObjectMesh> _markedMeshes = [];

    /// <summary>
    /// The eye at the last mark pass, which <see cref="UpdateNeedMargin"/> measures the camera's speed from.
    /// </summary>
    Vector3 _lastMarkEye;

    /// <summary>
    /// When the last mark pass ran (<see cref="Environment.TickCount64"/> ms), for the speed measure; 0: none yet.
    /// </summary>
    long _lastMarkTime;

    /// <summary>
    /// When the last mark pass ran (ms): the next comes a second later; the <see cref="Ahead"/> setter zeroes it to mark a new arrival at once.
    /// </summary>
    long _lastMark;

    /// <summary>
    /// The mark pass's number: a material set or mesh stamped with it was already counted in this pass.
    /// </summary>
    int _markStamp;

    /// <summary>
    /// Render-thread time per frame spent on uploads and resolving.
    /// </summary>
    public double BudgetMs { get; set; } = 2;

    /// <summary>
    /// The view is under the loading screen (the host sets it each frame): its frames need not be smooth, so uploads and resolving take up to
    /// <see cref="CoveredBudgetMs"/> a frame instead of <see cref="BudgetMs"/>, and zones and instances are taken eight times as fast.
    /// </summary>
    public bool Covered { get; set; }

    /// <summary>
    /// The arrival eye of a character flight (<see cref="ObjectStreamer.Ahead"/>): its objects are laid out, loaded and kept, their meshes and
    /// textures as fine as seen from there. A new point re-marks at the next update instead of within the second.
    /// </summary>
    public Vector3? Ahead
    {
        get => _streamer.Ahead;
        set
        {
            if (value is not null && _streamer.Ahead is null) _lastMark = 0;
            _streamer.Ahead = value;
        }
    }

    /// <summary>
    /// Points kept loaded besides the eye's (<see cref="ObjectStreamer.Kept"/>).
    /// </summary>
    public IReadOnlyList<Vector3> Kept { get => _streamer.Kept; set => _streamer.Kept = value; }

    /// <summary>
    /// The ground's height under the eye, for the zones' loading (<see cref="ObjectStreamer.GroundUnderEye"/>).
    /// </summary>
    public float GroundUnderEye { get => _streamer.GroundUnderEye; set => _streamer.GroundUnderEye = value; }

    /// <summary>
    /// The camera's distance to its target (<see cref="ObjectStreamer.KeptViewDistance"/>).
    /// </summary>
    public float KeptViewDistance { get => _streamer.KeptViewDistance; set => _streamer.KeptViewDistance = value; }

    /// <summary>
    /// Places kept loaded (<see cref="WorldTextureCache.Areas"/>): the texture and mesh marks scale with it.
    /// </summary>
    public int Areas { set { _textureCache.Areas = value; _meshes.Areas = value; } }

    /// <summary>
    /// Presentation-only placements (<see cref="ObjectStreamer.Staged"/>): the Meitou title's staging; null in play.
    /// </summary>
    public IReadOnlyList<PlacedMesh>? Staged { get => _streamer.Staged; set => _streamer.Staged = value; }

    /// <summary>
    /// How far ahead a mesh is kept ready for: three times <see cref="_needMargin"/> (the camera's speed over 1.5 s).
    /// </summary>
    float MeshMargin => _needMargin * 3;

    /// <summary>
    /// Follows the eye: lays out zones and loads meshes and textures around it, within <see cref="BudgetMs"/> of render-thread time
    /// (<see cref="CoveredBudgetMs"/> under the loading screen).
    /// </summary>
    public void Update(Vector3 eye)
    {
        Update(eye, Covered ? Math.Max(BudgetMs, CoveredBudgetMs) : BudgetMs);
    }

    /// <summary>
    /// Tells the object textures' mip streaming (<see cref="MipStreaming"/>) the camera: the render size in pixels and the vertical field of view.
    /// </summary>
    public void SetView(int width, int height, float fieldOfView) => SetView(width, height, fieldOfView, Gpu.LodBias);

    /// <summary>
    /// <see cref="SetView(int, int, float)"/> with the LOD bias given instead of the GPU's current one.
    /// </summary>
    public void SetView(int width, int height, float fieldOfView, float lodBias) => _textureCache.Mips.SetView(width, height, fieldOfView, lodBias);

    /// <summary>
    /// Waits until everything wanted around <paramref name="eye"/> is laid out, decoded, uploaded and textured (offscreen rendering).
    /// </summary>
    public void Settle(Vector3 eye, int timeoutMs = 300000)
    {
        var watch = Stopwatch.StartNew();
        int rounds = 0;
        double? pressureSince = null;
        while (watch.ElapsedMilliseconds < timeoutMs)
        {
            _guard?.Tick();
            Update(eye, 1e9);
            if (++rounds > 2 && Pending == 0) return;

            // Under memory pressure the guard holds the loading back: what is missing will not come until it ends, so do not wait for it.
            pressureSince = _guard is { Pressure: true } ? pressureSince ?? watch.Elapsed.TotalSeconds : null;
            if (pressureSince is { } since && watch.Elapsed.TotalSeconds - since > 5)
            {
                Console.WriteLine("warning   object streaming stopped waiting: memory pressure (VramGuard)");
                return;
            }
            Display.WindowKeepAlive.Tick();
            Thread.Sleep(1);
        }
        Console.WriteLine($"warning   object streaming did not finish in {timeoutMs / 1000} s");
    }

    /// <summary>
    /// Where the last need pass measured from, for the VRAM dump: the eye, the margin for its speed, the arrival point and the kept points.
    /// </summary>
    public void WriteViewReport(TextWriter w)
    {
        static string P(Vector3 v) => $"{v.X:0}, {v.Y:0}, {v.Z:0}";
        w.WriteLine($"object needs measured from: eye {P(_lastMarkEye)}, speed margin {_needMargin:0}" +
            $"{(_streamer.Ahead is { } a ? $", arrival {P(a)}" : "")}");
        w.WriteLine($"  kept points ({_streamer.Kept.Count}, merged, detail from at least {_streamer.KeptViewDistance:0}): " +
            $"{string.Join("; ", _streamer.Kept.Select(P))}");
        w.WriteLine();
    }

    /// <summary>
    /// One update within <paramref name="budgetMs"/> (above 1e8: no limits, as <see cref="Settle"/> asks): the collected landmarks taken, the zones
    /// laid out, instances resolved, marks made, meshes and textures uploaded, warnings logged.
    /// </summary>
    void Update(Vector3 eye, double budgetMs)
    {
        var watch = Stopwatch.StartNew();
        _selectionDraws.Clear();   // kept for one frame's outline at most: the meshes they name may go now
        _eyeNow = eye;
        ObjectLodGen.Bias = LodBias;
        _meshes.LodBias = LodBias * LensLod;
        if (LodPixelsPerRadian > 0) _meshes.PixelsPerRadian = LodPixelsPerRadian;
        _meshes.LookAhead = MeshMargin;
        bool unlimited = budgetMs > 1e8;
        float streamRange = (NoDistant ? RealRange : Math.Max(RealRange, DistantReach)) + WorldLayout.ZoneSize * 0.5f;
        _streamer.Paused = _guard is { Streaming: false };
        _streamer.PausedReach = _guard is { LoadsNear: true } ? VramGuard.NearReach : 0;   // a layout holds no video memory itself
        if (_landmarkTask is { IsCompleted: true } collected)
        {
            _landmarkTask = null;
            if (collected.IsCompletedSuccessfully)
            {
                _streamer.Landmarks = _landmarkClass;
                _streamer.SetLandmarks(collected.Result);
                Console.WriteLine($"landmarks {collected.Result.Count} placements of radius {LandmarkClass.MinRadius:0}+ kept apart from the zones " +
                    $"({_landmarkMs:0} ms on the workers)");
            }
            else
            {
                _streamer.WaitForLandmarks = false;   // the zones keep them: drawn to the object distance
                Console.WriteLine($"warning   landmarks: {collected.Exception?.GetBaseException().Message}");
            }
        }

        // Under the loading screen (Covered) eight times the zones a frame, and 64 times the resolves: a save's first covered frames take up to a
        // second each, and at eight times its 11 000 instances took 3 s more.
        var clear = TerrainEditLayer.Shared.Maps.Clear;
        if (!ReferenceEquals(clear, _clearSeen))
        {
            var touched = new HashSet<ZoneCoordinate>();
            foreach (var r in clear.ChangedSince(_clearSeen))
            {
                int x0 = Math.Max(0, r.Column0), x1 = Math.Min(WorldLayout.ZoneCount, r.Column1);
                int z0 = Math.Max(0, r.Row0), z1 = Math.Min(WorldLayout.ZoneCount, r.Row1);
                for (int z = z0; z < z1; z++)
                    for (int x = x0; x < x1; x++) touched.Add(new ZoneCoordinate(x, z));
            }
            _clearSeen = clear;
            if (touched.Count > 0)
            {
                _objects.InvalidateClearedZones(touched);
                _streamer.Reload(touched);
            }
        }
        int scale = Covered ? 8 : 1, resolves = Covered ? 64 * 40 : 40;
        _streamer.Update(eye, streamRange, unlimited ? 64 : scale, Covered);
        ResolveTowns(eye);
        _streamer.SetPartReach(PartReach);
        _unresolvedInRange = _streamer.Scan(eye, RealRange, DistantReach, NoDistant, Resolve, unlimited ? int.MaxValue : resolves);
        _unresolvedInRange += _streamer.ScanLandmarks(eye, LandmarkReach, Resolve, unlimited ? int.MaxValue : 10 * scale);
        _unresolvedInRange += _streamer.ScanLoose(_streamer.Loose, eye, RealRange, Resolve, unlimited ? int.MaxValue : 10 * scale);
        _loadingBuildings.Update(_streamer.AllZones);
        _meshes.Covered = Covered;
        _meshes.Pump();
        MarkInRange(eye, force: unlimited);
        _meshes.Trim();
        if (_unloadedMeshes.Count > 0)
        {
            // Instances that resolved to a mesh just unloaded wait for it again (Scan asks for it once they are in range).
            foreach (var zone in _streamer.AllZones)
                foreach (var inst in zone.Real.Concat(zone.Stand))
                    if (inst.Gpu is { } resolved && _unloadedMeshes.Contains(resolved)) Unresolve(zone, inst);
            if (_streamer.LandmarkZone is { } landmarkZone)
                foreach (var inst in landmarkZone.Real)
                    if (inst.Gpu is { } resolved && _unloadedMeshes.Contains(resolved)) Unresolve(landmarkZone, inst);
            foreach (var inst in _streamer.Loose.Real)
                if (inst.Gpu is { } resolved && _unloadedMeshes.Contains(resolved)) Unresolve(_streamer.Loose, inst);
            _unloadedMeshes.Clear();
        }
        _textureCache.Pump(wait: unlimited, max: unlimited ? 16 : 8, budgetMs: Math.Max(budgetMs * 0.5, 0.5));
        FlushMessages();
        _uploads.Run(budgetMs);
        LastUpdateMs = watch.Elapsed.TotalMilliseconds;
        if (!unlimited && LastUpdateMs > 6) SpikeLog.Note($"slow objects update [{_uploads.LastRun}]", ms: LastUpdateMs);
    }

    /// <summary>
    /// The update's, the mesh cache's and the texture cache's messages to the console (30 at most), then cleared. Decode workers add to the
    /// lists meanwhile, so each is drained under its own lock.
    /// </summary>
    void FlushMessages()
    {
        var lines = WarningLines.Drain(Messages)
            .Concat(WarningLines.Drain(_meshes.Messages))
            .Concat(WarningLines.Drain(_textureCache.Messages))
            .Take(30);
        foreach (var m in lines) Console.WriteLine($"warning   {m}");
    }

    /// <summary>
    /// Normalized horizontal camera forward direction (XZ), set each frame before <see cref="Update(Vector3)"/> so textures strictly behind the
    /// 201° off-camera pre-warm hemisphere drop excess top mips and refine off-camera as the camera turns.
    /// </summary>
    internal Vector2 EyeForward { get; set; }

    /// <summary>
    /// Horizontal camera forward direction at the last <see cref="MarkInRange"/> pass.
    /// </summary>
    Vector2 _lastMarkForward;

    /// <summary>
    /// Once a second (or immediately when the camera rotates &gt; 5°), before <see cref="ObjectMeshCache.Trim"/>: everything within its draw range
    /// counts as in use, whether or not the camera looks at it (instances reading the mesh, materials the textures), so only what is out of range
    /// gets unloaded, after the idle time.
    /// </summary>
    void MarkInRange(Vector3 eye, bool force)
    {
        long now = Environment.TickCount64;
        bool turned = PrewarmCone.TurnedPastRescan(EyeForward, _lastMarkForward);
        if (!force && !turned && now - _lastMark < 1000) return;

        UpdateNeedMargin(eye, now, force);
        (_lastMarkEye, _lastMarkTime, _lastMarkForward) = (eye, now, EyeForward);
        _lastMark = now;
        _markStamp++;
        _markedSets.Clear();
        _markedMeshes.Clear();
        if (_streamer.Ahead is { } arrival) MarkArrival(arrival, eye, now);
        float realZoneMax = RealRange + ObjectStreamer.RequestMargin + 2000f;
        float standZoneMax = DistantReach + ObjectStreamer.RequestMargin + 2000f;
        foreach (var zone in _streamer.AllZones)
        {
            float zoneDist = _streamer.NearZoneXZ(zone, eye);
            if (zoneDist < realZoneMax)
                foreach (var inst in zone.Real) MarkInstance(inst, RealRange, eye, now);
            if (!NoDistant && zoneDist < standZoneMax)
                foreach (var inst in zone.Stand) MarkInstance(inst, DistantReach, eye, now);
        }
        if (_streamer.LandmarkZone is { } landmarkZone)
        {
            float reach = LandmarkReach;
            foreach (var inst in landmarkZone.Real) MarkInstance(inst, reach, eye, now);
        }

        // Mip streaming: each texture's nearest visible exterior/open user, over how large a texel is there; materials used only inside closed
        // buildings stay resident at a far need so they drop excess top mips until their building is opened.
        foreach (var set in _markedSets)
        {
            float near = float.IsFinite(set.Near) ? set.Near : 1e6f;
            float nearScaled = float.IsFinite(set.NearScaled) ? set.NearScaled : 1e6f;
            foreach (var part in set.Parts)
                part.Offer(part.Triplanar ? near : nearScaled);
        }
        _textureCache.CommitNeeds();
        _textureCache.Rebalance();

        // Distance-based streaming of the finest LOD level: each mesh in range, remade when its nearest user needs finer levels (or, after a while,
        // no longer needs them).
        foreach (var mesh in _markedMeshes) _meshes.Rebalance(mesh, mesh.NearPass);
        if (NoDistant) return;
        var maps = TerrainEditLayer.Shared.Maps;
        bool checkClear = !maps.Clear.IsEmpty;
        foreach (var t in _towns)
        {
            if (checkClear && maps.ClearsBuildings(WorldLayout.ZoneOf(t.Town.Position.X, t.Town.Position.Z))) continue;
            if (Vector3.Distance(eye, t.Centre) - t.Radius < DistantReach) t.Mesh.LastUsed = now;
        }
        _ = _distantMaterial.Parts[0].Diffuse;
    }

    /// <summary>
    /// How far the camera goes in the half second a finer texture takes to arrive: nearer than that counts as nearer. A flight or a cut is no
    /// camera speed: its arrival is known (Ahead), and a margin from it would ask the whole path, or all around the landing, for full detail.
    /// </summary>
    void UpdateNeedMargin(Vector3 eye, long now, bool force)
    {
        bool cut = _streamer.Ahead is not null || _lastMarkTime != 0 && Vector3.Distance(eye, _lastMarkEye) > CutDistance;
        if (force || cut) _needMargin = 0;
        else if (_lastMarkTime != 0)
            _needMargin = Math.Min(Vector3.Distance(eye, _lastMarkEye) / Math.Max((now - _lastMarkTime) / 1000f, 0.05f) * 0.5f, 30000f);
    }

    /// <summary>
    /// A flight: what the arrival view draws is marked first, its textures loaded ahead of the other streaming work (the flight path's after).
    /// </summary>
    void MarkArrival(Vector3 arrival, Vector3 eye, long now)
    {
        _textureCache.Urgent = true;
        try
        {
            foreach (var zone in _streamer.AllZones)
            {
                foreach (var inst in zone.Real)
                {
                    if (Vector3.Distance(arrival, inst.Centre) - inst.Radius < Math.Min(RealRange, inst.Limit)) MarkInstance(inst, RealRange, eye, now);
                }
                if (!NoDistant)
                {
                    foreach (var inst in zone.Stand)
                    {
                        if (Vector3.Distance(arrival, inst.Centre) - inst.Radius < DistantReach) MarkInstance(inst, DistantReach, eye, now);
                    }
                }
            }
        }
        finally
        {
            _textureCache.Urgent = false;
        }
    }

    /// <summary>
    /// Marks an instance within <paramref name="range"/> of the eye as in use (its mesh, its materials' textures) and records how near its
    /// materials and mesh are needed.
    /// </summary>
    void MarkInstance(ObjectStreamer.Instance inst, float range, Vector3 eye, long now)
    {
        if (inst.Gpu is null) return;
        // or from the arrival point (Ahead)
        float distance = _streamer.Near(eye, inst.Centre), value = distance - inst.Radius, limit = Math.Min(range, inst.Limit);
        if (value >= limit)
        {
            // Not drawn, but still within what Scan asks meshes for: kept, or it would be unloaded and asked for again.
            if (distance - ObjectStreamer.RequestMargin <= limit) inst.Mesh.LastUsed = now;
            return;
        }
        inst.Mesh.LastUsed = now;
        if (inst.Materials is not { } set) return;
        if (set.Stamp != _markStamp)
        {
            set.Stamp = _markStamp;
            set.Touch();
        }
        if (inst.Stand) return;

        // During a flight the path asks for nothing finer: needs and mesh levels count only the arrival and the kept points (it keeps what it
        // has).
        if (_streamer.Ahead is not null && (value = _streamer.LoadNear(eye, inst.Centre) - inst.Radius) >= limit) return;
        if (set.NeedStamp != _markStamp)
        {
            set.NeedStamp = _markStamp;
            set.Near = set.NearScaled = float.PositiveInfinity;
            _markedSets.Add(set);
        }
        if (InteriorHidden(inst.Placed) || StandsAbove(inst) || ClosedAround(inst)) return;
        value = _streamer.DetailNear(eye, inst.Centre) - inst.Radius;

        // A mesh is kept ready for where the camera will be by the next pass and the remake (1.5 s of its speed), a texture for half a second
        // (its two levels of margin do the rest).
        float meshNear = Math.Max(value - MeshMargin, 0);
        var mesh = inst.Mesh;
        if (mesh.NearStamp != _markStamp)
        {
            mesh.NearStamp = _markStamp;
            mesh.NearPass = meshNear;
            _markedMeshes.Add(mesh);
        }
        else if (meshNear < mesh.NearPass) mesh.NearPass = meshNear;
        if (!PrewarmCone.Contains(inst.Centre, inst.Radius, eye, EyeForward)) return;
        float near = Math.Max(value - _needMargin, 0);
        if (near < set.Near) set.Near = near;
        float scaled = near / Math.Max(inst.Radius / Math.Max(inst.Gpu.Radius, 1e-6f), 1e-6f);
        if (scaled < set.NearScaled) set.NearScaled = scaled;
    }

    /// <summary>
    /// A mesh was unloaded under an instance that had resolved to it: the instance waits for it again (<see cref="ObjectStreamer.Scan"/> asks for it
    /// once in range).
    /// </summary>
    static void Unresolve(ObjectStreamer.Zone zone, ObjectStreamer.Instance inst)
    {
        inst.Left = Environment.TickCount64;
        inst.Gpu = null;
        zone.Unresolved.Add(inst);
    }

    /// <summary>
    /// Forgets the batches of an unloaded mesh (their key would keep the deleted buffers' wrapper alive).
    /// </summary>
    void RemoveBatches(GpuObjectMesh gpu)
    {
        List<(GpuObjectMesh, ObjectMaterialSet, int, int)>? keys = null;
        foreach (var key in _batchMap.Keys)
            if (ReferenceEquals(key.Item1, gpu)) (keys ??= []).Add(key);
        if (keys is not null) foreach (var key in keys) _batchMap.Remove(key);
    }

    /// <summary>
    /// Takes each distant town's bounds from its mesh once resident, and asks for the meshes of the towns within the distant reach.
    /// </summary>
    void ResolveTowns(Vector3 eye)
    {
        if (NoDistant) return;
        var maps = TerrainEditLayer.Shared.Maps;
        bool checkClear = !maps.Clear.IsEmpty;
        foreach (var t in _towns)
        {
            if (checkClear && maps.ClearsBuildings(WorldLayout.ZoneOf(t.Town.Position.X, t.Town.Position.Z))) continue;
            if (!t.Resolved && t.Mesh.Status == ObjectMesh.State.Resident)
            {
                var g = t.Mesh.Gpu!;
                t.Centre = t.Town.Position + g.Centre;
                t.Radius = g.Radius;
                t.Resolved = true;
            }
            float d = Vector3.Distance(eye, t.Centre);
            if (t.Mesh.Status == ObjectMesh.State.None && d - t.Radius < DistantReach) _meshes.Request(t.Mesh, d);
        }
    }

    #endregion

    #region Materials

    /// <summary>
    /// The material sets by (lower-case mesh path, placing record id or "spec", owner record id or the chosen material's id): made once by
    /// <see cref="Resolve"/> and shared by every instance with the same key.
    /// </summary>
    readonly Dictionary<(string, string, string), ObjectMaterialSet> _materialSets = [];

    /// <summary>
    /// Makes the instance drawable once its mesh is resident: bounds, draw distance, material set. False when the mesh holds only coarser
    /// levels than this instance can need (it was loaded for farther ones): it is asked to be remade and the instance waits.
    /// </summary>
    bool Resolve(ObjectStreamer.Instance inst)
    {
        var gpu = inst.Mesh.Gpu!;
        var t = inst.Placed.Transform;
        var centre = Vector3.Transform(gpu.Centre, t);
        float scale = MathF.Sqrt(Math.Max(new Vector3(t.M11, t.M12, t.M13).LengthSquared(),
            Math.Max(new Vector3(t.M21, t.M22, t.M23).LengthSquared(), new Vector3(t.M31, t.M32, t.M33).LengthSquared())));
        float radius = gpu.Radius * scale;
        if (!inst.Stand && gpu.MinLevel > 0 && (inst.TerrainMode || inst.Placed.FarmPlant))
        {
            _meshes.Retarget(inst.Mesh, 0);   // the terrain shader wants every level; a farm plant is drawn at its finest
            return false;
        }
        if (!inst.Stand && gpu.MinLevel > 0)
        {
            float value = Math.Max(_streamer.LoadNear(_eyeNow, centre) - radius - MeshMargin, 0);
            if (gpu.Curve.LevelFor(value * LodBias) < gpu.MinLevel)
            {
                if (value < 3000) _heldNear++;   // an instance that close waiting for its mesh to be remade would be seen (the benchmark counts it)
                _meshes.Retarget(inst.Mesh, value * 0.7f);
                return false;
            }
        }
        inst.Gpu = gpu;
        long now = Environment.TickCount64;
        bool appears = inst.Appeared == 0 || now - inst.Left > RemadeWithin;
        if (appears) inst.Appeared = now;
        inst.Centre = centre;
        inst.DoorOpen = -1;   // a door part is posed again from its placement (DoorPoses.Pose)
        inst.TurretStamp = -1;   // a turret part is posed again (JointPoses.Pose)
        inst.RotorFrame = -1;   // a rotor part is posed again on its next draw or trace
        inst.Radius = radius;
        // A farm's plants have no draw distance of their own (the game's farm batch entity is given none, docs/game/buildings-production.md).
        inst.PartShare = inst.Placed.Kind == PlacedKind.BuildingPart && !inst.Placed.FarmPlant
            ? ObjectRanges.PartRenderingDistance(gpu.Radius, inst.Placed.Owner.GetInt("function"), objectsViewRange: 1,
                isWall: inst.Placed.Owner.GetBool("links together") && !inst.Placed.Owner.GetBool("is wall gate"),
                hasInterior: inst.Placed.Owner.GetReferences("interior").Count > 0)
            : float.MaxValue;
        _streamer.SetLimit(inst);
        var placed = inst.Placed;
        if (appears && !inst.Stand && placed.Kind == PlacedKind.BuildingPart && placed.ParentPlacementId is null && inst.Limit == float.MaxValue)
            _loadingBuildings.NoteShell(placed.PlacementId, now);
        if (inst.Stand)
        {
            inst.Materials = _distantMaterial;
            _loadingBuildings.Resolved(inst);
            return true;
        }

        // A part's look comes from the material the layout chose (which differs per town), else from the resolver's candidates.
        var key = inst.Placed.MeshPath;
        var mkey = StudioMaterials is { } sm && sm.ContainsKey(inst.Placed.PlacementId)
            ? (key.ToLowerInvariant(), "studio", inst.Placed.PlacementId)
            : inst.Placed.Material is { } spec
                ? (key.ToLowerInvariant(), inst.Placed.FarmPlant ? "farm" : "spec", spec.StringId)
                : (key.ToLowerInvariant(), inst.Placed.Source.StringId, inst.Placed.Owner.StringId);
        bool made = !_materialSets.TryGetValue(mkey, out var set);
        if (made) _materialSets[mkey] = set = MakeMaterials(inst.Placed, gpu);
        inst.Materials = set!;

        // Mip streaming: this instance's distance is a use of the textures from now on (before the pass that would find it), and a new set's textures
        // are loaded now, knowing it (they were made without loading: deferred). Measured as the mark pass does (from the nearest kept point too), or
        // a kept point's textures load coarse for the far eye and wait in the refine queue.
        float near = Math.Max(_streamer.DetailNear(_eyeNow, inst.Centre) - inst.Radius - _needMargin, 0);
        foreach (var part in set!.Parts) part.OfferNow(part.Triplanar ? near : near / Math.Max(scale, 1e-6f));
        if (made) set.Touch();
        _loadingBuildings.Resolved(inst);
        return true;
    }

    /// <summary>
    /// One material per part: the resolver's candidate that names the placing record (or its building) best.
    /// </summary>
    ObjectMaterialSet MakeMaterials(PlacedMesh placed, GpuObjectMesh gpu)
    {
        var result = new ObjectPartMaterial[gpu.Parts.Count];
        string source = $"'{placed.Source.Name}'", owner = $"'{placed.Owner.Name}'";
        SurfaceMaterial? studio = null;
        if (StudioMaterials is { } sm)
            _ = sm.TryGetValue(placed.PlacementId, out studio) || sm.TryGetValue(placed.MeshPath, out studio);
        var chosen = studio ?? (placed.Material is not { } spec
            ? null
            : placed.FarmPlant
                ? BuildingMaterial.FromFarmSpec(spec)
                : spec.Type == Data.Fcs.FcsRecordType.MaterialSpecsClothing
                    ? MaterialResolver.Clothing(spec)
                    : BuildingMaterial.FromSpec(spec));
        for (int i = 0; i < gpu.Parts.Count; i++)
        {
            var m = chosen ?? _resolver.Candidates(placed.MeshPath, new OgreSubMesh { MaterialName = gpu.Parts[i].MaterialName })
                .OrderByDescending(c => (c.Description.Contains(owner, StringComparison.Ordinal) ? 2 : 0) + (c.Description.Contains(source,
                        StringComparison.Ordinal) ? 1 : 0))
                .FirstOrDefault();
            m = GlassBottles.Apply(m, placed.MeshPath, [placed.Source.StringId, placed.Owner.StringId], _assets);
            m = ApplySidecarPbr(m);
            bool border = m?.BorderAddressing ?? false;

            // A map nothing can read is not loaded (<see cref="Material"/> never reads it): the normal map only with tangents, for an ALPHA
            // material's cut-out (its alpha) or for the emissive flag, which looks at its key; the second set only with vertex colours.
            var part = gpu.Parts[i];
            bool wantNormal = part.HasTangents || m?.Alpha == AlphaSource.NormalAlpha || (m?.Emissive ?? false);
            bool wantSecond = part.HasColours;

            // A see-through item's opacity map rides in the second set's diffuse slot: an item's material is never dual.
            var second = m?.Alpha == AlphaSource.Opacity
                ? m.Opacity
                : wantSecond
                    ? m?.Diffuse2
                    : null;

            // The textures are made without loading (<c>deferred</c>): <see cref="Resolve"/> tells them how near they are used, then reads their
            // keys.
            var tile = m?.Tile ?? Vector2.One;
            float minTile = Math.Min(tile.X, tile.Y);
            bool triplanar = m?.Triplanar ?? false;
            // triplanar: a surface edge-on to a projection axis has a footprint smaller than a pixel on that axis, so no bound
            float texel = minTile > 0 && !triplanar ? part.UvScale / minTile : float.PositiveInfinity;
            result[i] = new ObjectPartMaterial(m, DiffuseMap(m, chosen is not null, border),
                wantNormal ? _textureCache.Get(m?.Normal, border, deferred: true) : null,
                second is null ? null : _textureCache.Get(second, border, deferred: true),
                        wantSecond && part.HasTangents ? _textureCache.Get(m?.Normal2, border, deferred: true) : null,
                texel, triplanar)
            {
                Dust = placed.Kind == PlacedKind.BuildingPart && !placed.FarmPlant,
                GroundBlend = placed.Kind is PlacedKind.BuildingPart or PlacedKind.MapFeature or PlacedKind.BuildingDistant
                    && !placed.FarmPlant && !placed.Interior
                    && !(m?.Foliage ?? false) && !(m?.Emissive ?? false) && m?.Alpha != AlphaSource.Opacity,
                MetalMap = m?.Metal is null ? null : _textureCache.Get(m.Metal, border, deferred: true),
                MetalMap2 = wantSecond && m?.Metal2 is not null ? _textureCache.Get(m.Metal2, border, deferred: true) : null,
                EmissiveMap = m?.EmissiveMap is null ? null : _textureCache.Get(m.EmissiveMap, border, deferred: true),
            };
        }
        return new ObjectMaterialSet(result);
    }

    /// <summary>
    /// Each layer can have its own mask and packing. An unmodified layer keeps the record's decoder, even when its neighbour uses PBR.
    /// </summary>
    SurfaceMaterial? ApplySidecarPbr(SurfaceMaterial? m)
    {
        if (m is null || m.ExplicitVanilla || !PbrMaterialMode.AnyObjectPbr) return m;

        var first = PbrBinding.Resolve(_assets, m.Pbr, m.Diffuse, m.Metal, m.EmissiveMap);
        var second = PbrBinding.Resolve(_assets, m.Pbr, m.Diffuse2, m.Metal2);
        if (first.Spec == m.Pbr && first.Mask == m.Metal && first.Emissive == m.EmissiveMap
            && second.Spec == m.Pbr && second.Mask == m.Metal2) return m;

        // The draw has one emissive multiplier. A MEWA second layer can be the sole scalar source beside an ORM or vanilla first layer.
        var spec = first.Spec;
        if (first.Emissive is null && !spec.Channels.HasMaskEmissive && second.Spec.Channels.HasMaskEmissive)
            spec = spec with { EmissiveMult = second.Spec.EmissiveMult };

        return m with
        {
            Pbr = spec,
            PbrChannels2 = m.Diffuse2 is null ? null : second.Spec.Channels,
            Metal = first.Mask,
            Metal2 = second.Mask,
            EmissiveMap = first.Emissive,
        };
    }

    /// <summary>
    /// A part's diffuse map, made without loading; a MATERIAL_SPEC's (<paramref name="fromSpec"/>) that names a missing file is the template's
    /// <see cref="BuildingMaterial.MissingDiffuse"/>, after the cache has warned about the name.
    /// </summary>
    WorldTexture? DiffuseMap(SurfaceMaterial? m, bool fromSpec, bool border)
    {
        var diffuse = _textureCache.Get(m?.Diffuse, border, deferred: true);
        if (!fromSpec || diffuse is not { State: WorldTexture.Residency.Missing }) return diffuse;

        return _textureCache.Get(BuildingMaterial.MissingDiffuse, border, deferred: true);
    }

    #endregion

    #region GI and asset queries

    /// <summary>
    /// The current gather's stamp on shared object materials.
    /// </summary>
    long _rayPass;

    /// <summary>
    /// A disjoint run in a zone's real instances. Only its worker may fill the instances' interior memos.
    /// </summary>
    readonly record struct RayChunk(List<ObjectStreamer.Instance> Items, int Start, int Count, bool Landmarks);

    /// <summary>
    /// This gather's work in streamer order.
    /// </summary>
    readonly List<RayChunk> _rayChunks = [];

    /// <summary>
    /// One list per chunk, cleared after the merge to release departed zones.
    /// </summary>
    readonly List<List<RayObject>> _rayResults = [];

    /// <summary>
    /// A traced object and the per-instance data shared by all its parts. Priority starts as the distance to the bounds.
    /// </summary>
    internal readonly record struct RayObject(ObjectStreamer.Instance Instance, float Priority, uint Interior, uint Emitter)
    {
        /// <summary>
        /// Whether the floor view hides the instance while it stays in the traced scene.
        /// </summary>
        internal bool Hidden => (Interior & 2) != 0;

        /// <summary>
        /// Whether the caster is partly shown at its range edge or while fading in.
        /// </summary>
        internal bool Fading => (Interior & 0xFF00) != 0;
    }

    /// <summary>
    /// Resolves the diffuse and cut-out maps once per shared part in this gather. Reading the texture keys marks them used for streaming.
    /// </summary>
    internal (uint Texture, uint SunMap, float SunCut) RayMaps(ObjectMaterialSet materials, int part)
    {
        if (materials.Parts.Length == 0) return default;

        var pm = materials.Parts[Math.Min(part, materials.Parts.Length - 1)];
        if (pm.RayPass == _rayPass) return pm.RayMaps;

        uint diffuseKey = pm.Diffuse;
        uint diffuse = RayIndex(diffuseKey);
        uint map = 0;
        float cut = 0;
        if (pm.Material is { AlphaThreshold: > 0 } m)
        {
            uint key = m.Alpha switch { AlphaSource.NormalAlpha => pm.Normal, AlphaSource.DiffuseAlpha => diffuseKey, _ => 0 };
            if (key != 0)
            {
                map = m.Alpha == AlphaSource.DiffuseAlpha ? diffuse : RayIndex(key);
                cut = m.AlphaThreshold;
            }
        }

        pm.RayPass = _rayPass;
        return pm.RayMaps = (diffuse, map, cut);
    }

    /// <summary>
    /// A traced map's bindless index at the draws' bias (0 when absent or not resident).
    /// </summary>
    uint RayIndex(uint key) => key == 0 ? 0 : _textureCache.Index(key, Gpu.LodBias, 0);

    /// <summary>
    /// The instances the GI traces (what the global illumination's acceleration structures hold, docs/render-gi.md): the resolved real instances of
    /// the zones, the landmarks and the loose ones whose bounds come within <paramref name="range"/> of <paramref name="eye"/>, without the
    /// construction sites, whose parts are drawn clipped at the scaffold (the rays would meet the whole building, the roof of a half-built or ruined
    /// one included, and light the open site as a closed room). An instance past its own part distance (<see cref="ObjectStreamer.Instance.Limit"/>),
    /// which the frame does not draw, is not traced either. Keep the surface distances for the scene's priority order.
    /// </summary>
    internal void RayInstances(Vector3 eye, float range, List<RayObject> into, WorldLamps? lamps, Vector3? casterEye = null)
    {
        _rayPass++;
        into.Clear();
        foreach (var zone in _streamer.AllZones)
        {
            if (ObjectStreamer.ZoneDistance(zone.X0, zone.Z0, eye) > range) continue;
            // Pose animated parts (rotors, turrets, doors) on the render thread before parallel GatherRayChunk reads inst.Transform, because
            // UpdateLighting runs before DrawSceneObjects and TracedSun skips cascade depth draws (otherwise the TLAS trails by a frame).
            foreach (var inst in zone.Animated)
                if (inst.Gpu is { } gpu && inst.Materials is not null && !LeftOutOfRays(inst.Placed) && !ClosedAround(inst)
                    && !UnderConstruction(inst) && !Arriving(inst))
                    PoseAnimated(inst, gpu);

            QueueRayZone(zone.Real, landmarks: false);
        }
        if (_streamer.LandmarkZone is { } landmarks)
        {
            foreach (var inst in landmarks.Animated)
                if (inst.Gpu is { } gpu && inst.Materials is not null && !LeftOutOfRays(inst.Placed) && !ClosedAround(inst) && !Arriving(inst))
                    PoseAnimated(inst, gpu);

            QueueRayZone(landmarks.Real, landmarks: true);
        }
        while (_rayResults.Count < _rayChunks.Count) _rayResults.Add([]);

        // Create the lazy room index before readers start. The view, streaming lists and lamp table stay fixed until the jobs join.
        // Texture bindings are resolved later on the render thread.
        _ = _streamer.Rooms;
        RenderJobs.Each(_rayChunks.Count, 1, 8, i => GatherRayChunk(_rayChunks[i], eye, range, _rayResults[i], lamps, casterEye));
        for (int i = 0; i < _rayChunks.Count; i++)
        {
            into.AddRange(_rayResults[i]);
            _rayResults[i].Clear();
        }

        _rayChunks.Clear();

        // The loose instances: the farms' shown plants (FarmPlants) and the moved meshes (MovingMeshes, the code mods'), at this frame's transforms.
        // Placement ghosts, offscreen icon props, stage props and harvested/unshown farm plants have InWorld = false so GI and traced shadows ignore them.
        foreach (var inst in _streamer.Loose.Real)
        {
            if (!inst.InWorld || inst.Gpu is null || inst.Materials is null) continue;

            float distance = Vector3.Distance(inst.Centre, eye) - inst.Radius;
            if (distance <= range && !LeftOutOfRays(inst.Placed) && !Arriving(inst))
                into.Add(DescribeRay(inst, distance, lamps, casterEye));
        }
    }

    /// <summary>
    /// Splits large zones so the town under the camera can use more than one worker.
    /// </summary>
    void QueueRayZone(List<ObjectStreamer.Instance> instances, bool landmarks)
    {
        const int size = 256;
        for (int at = 0; at < instances.Count; at += size)
            _rayChunks.Add(new RayChunk(instances, at, Math.Min(size, instances.Count - at), landmarks));
    }

    /// <summary>
    /// Adds the resolved parts of one chunk in range of the rays and within each part's own draw distance.
    /// </summary>
    void GatherRayChunk(RayChunk chunk, Vector3 eye, float range, List<RayObject> into, WorldLamps? lamps, Vector3? casterEye)
    {
        foreach (var inst in CollectionsMarshal.AsSpan(chunk.Items).Slice(chunk.Start, chunk.Count))
        {
            if (inst.Gpu is null || inst.Materials is null) continue;

            float distance = Vector3.Distance(inst.Centre, eye) - inst.Radius;
            if (distance <= MathF.Min(range, inst.Limit) && !LeftOutOfRays(inst.Placed) && !ClosedAround(inst)
                && (chunk.Landmarks || !UnderConstruction(inst)) && !Arriving(inst) && SkylinkWeight(inst, eye) > 0)
            {
                into.Add(DescribeRay(inst, distance, lamps, casterEye));
            }
        }
    }

    /// <summary>
    /// The lighting and visibility bits for all parts. The caster fade uses the actual eye even when selection uses a snapped one.
    /// </summary>
    RayObject DescribeRay(ObjectStreamer.Instance inst, float distance, WorldLamps? lamps, Vector3? casterEye)
    {
        uint flags = (RayInterior(inst) ? 1u : 0u) | (RayHidden(inst) ? 2u : 0u);
        if (casterEye is { } eye) flags |= Gi.GeometryRecord.Fade(RayWeight(inst, eye));

        return new(inst, distance, flags, lamps?.Emitter(inst.Placed.PlacementId) ?? 0);
    }

    /// <summary>
    /// Adds the bounding spheres (xyz centre, w radius) of the static objects that may be drawn within <paramref name="reach"/> of
    /// <paramref name="at"/>, whatever the view: the zones' objects and stand-ins, the landmarks, the crops and the moved meshes.
    /// </summary>
    internal void StandingNear(Vector3 at, float reach, List<Vector4> spheres)
    {
        // No object reaches half a zone past its own.
        foreach (var zone in _streamer.AllZones)
        {
            if (ObjectStreamer.ZoneDistance(zone.X0, zone.Z0, at) > reach + WorldLayout.ZoneSize / 2) continue;
            AddStanding(zone.Real, at, reach, spheres);
            AddStanding(zone.Stand, at, reach, spheres);
        }

        if (_streamer.LandmarkZone is { } landmarks) AddStanding(landmarks.Real, at, reach, spheres);
        AddStanding(_streamer.Loose.Real, at, reach, spheres);
    }

    /// <summary>
    /// Adds the spheres of the resolved <paramref name="instances"/> within <paramref name="reach"/> of <paramref name="at"/>.
    /// </summary>
    static void AddStanding(List<ObjectStreamer.Instance> instances, Vector3 at, float reach, List<Vector4> spheres)
    {
        foreach (var inst in instances)
            if (inst.InWorld && inst.Gpu is not null && Vector3.Distance(inst.Centre, at) - inst.Radius <= reach)
                spheres.Add(new Vector4(inst.Centre, inst.Radius));
    }

    /// <summary>
    /// The top of a mesh (its bounds' maximum y), from its file's bounds chunk; 0 when not found.
    /// </summary>
    public float MeshTop(string meshPath) => MeshBounds(meshPath).Item2.Y;

    /// <summary>
    /// A mesh's local bounds from its file's bounds chunk (empty when the file is not found).
    /// </summary>
    (Vector3, Vector3) MeshBounds(string name)
    {
        var path = _assets.Find(name) ?? _assets.Find(Path.GetFileName(name.Replace('\\', '/')));
        return path is not null && OgreMeshReader.TryReadBounds(path, out var b) && b.Max.X >= b.Min.X ? (b.Min, b.Max) : default;
    }

    /// <summary>
    /// Finds a file a record names (an install-relative path, or a bare name the asset locator knows), or null.
    /// </summary>
    internal string? FindRecordFile(string recordPath) =>
        Data.Physics.CollisionPaths.Resolve(_objects.Install, recordPath) ?? _assets.Find(Path.GetFileName(recordPath.Replace('\\', '/')));

    /// <summary>
    /// Finds a collision file a record names the way the walking map does (<see cref="Data.Physics.CollisionPaths.ResolveCollision"/>), or null.
    /// </summary>
    internal string? FindCollisionFile(string recordPath) => Data.Physics.CollisionPaths.ResolveCollision(_objects.Install, recordPath);

    /// <summary>
    /// The LOD level the main view draws for <paramref name="inst"/> from <paramref name="eye"/> (matching <see cref="DrawReal"/> and
    /// <see cref="Emit(ObjectStreamer.Instance, GpuObjectMesh, float, float, float)"/>), so the ray-traced scene traces the drawn geometry instead of
    /// LOD 0 and avoids LOD self-shadowing patches on curved meshes such as giant skeleton ribcages.
    /// </summary>
    internal int RayLevel(ObjectStreamer.Instance inst, Vector3 eye)
    {
        var gpu = inst.Gpu!;
        int last = Math.Max(gpu.LevelCount - 1, 0);
        int minLevel = Math.Clamp(gpu.MinLevel, 0, last);
        if (last == 0 || inst.Placed.FarmPlant) return minLevel;

        float value = Vector3.Distance(inst.Centre, eye) - inst.Radius;
        int level;
        if (inst.TerrainMode) level = gpu.Curve.Select(value * LodBias);
        else
        {
            var blend = gpu.Curve.Blend(value * LodBias);
            level = blend.T >= 0.5f ? blend.Upper : blend.Lower;
        }
        return Math.Clamp(Math.Max(level, minLevel), 0, last);
    }

    #endregion

    #region Interiors

    /// <summary>
    /// How far beyond its zone a building's interior volume may reach (a building can stand over the zone's edge), and the most a memo keeps an
    /// answer for as its point moves (world units).
    /// </summary>
    const float InteriorOver = InteriorIndex.Over, InteriorKeep = InteriorIndex.Keep;

    /// <summary>
    /// <see cref="FloorViewHides(Data.World.LayoutObjectView)"/> as a delegate, made once (<see cref="LayoutEffectHides"/>).
    /// </summary>
    Func<Data.World.LayoutObjectView, bool>? _layoutEffectHides;

    /// <summary>
    /// <see cref="EffectHidden"/> as a delegate, made once (<see cref="EffectHides"/>).
    /// </summary>
    Func<Data.World.PlacedEffect, bool>? _effectHides;

    /// <summary>
    /// Where each building whose effects ask (<see cref="StandingHidden"/>) stands among the interiors, as <see cref="InteriorOf"/> keeps it on an
    /// instance; emptied when the interiors change (<see cref="_standingVersion"/>).
    /// </summary>
    readonly Dictionary<Data.World.StandingView, ObjectStreamer.InteriorAnswer> _standingAnswers = [];

    /// <summary>
    /// The interiors' version <see cref="_standingAnswers"/> holds answers for.
    /// </summary>
    int _standingVersion = -1;

    /// <summary>
    /// The buildings shown in the interior view (docs/render-objects.md, "Closed interiors"): placement id to the viewed floor. Their parts above
    /// that floor are hidden and their <c>interior</c> parts shown; every other building shows its outside (its interior parts hidden). Set by the
    /// game each frame.
    /// </summary>
    public IReadOnlyDictionary<string, int> InteriorView { get; set; } = new Dictionary<string, int>();

    /// <summary>
    /// While set, only placements whose id starts with this are drawn, cast or traced (the character editor's bar: the frame holds nothing of the
    /// world).
    /// </summary>
    public string? Isolated { get; set; }

    /// <summary>
    /// Whether <see cref="Isolated"/> is set and the placement's id does not start with it.
    /// </summary>
    bool OutOfIsolation(PlacedMesh p) => Isolated is { } only && !p.PlacementId.StartsWith(only, StringComparison.Ordinal);

    /// <summary>
    /// The loose items (placement ids) above the shown floor of their building in the interior view: not drawn. Set by the game, which picks by the
    /// same answer.
    /// </summary>
    public IReadOnlySet<string> HiddenItems { get; set; } = new HashSet<string>();

    /// <summary>
    /// The player buildings carried by or standing on a carrier a code mod has cut away from view (docs/modding.md "Interior view and camera"), by
    /// placement id: hidden as one above a building's shown floor. Set by the game each frame.
    /// </summary>
    public IReadOnlySet<string> HiddenCarrierSites { get; set; } = new HashSet<string>();

    /// <summary>
    /// Whether <paramref name="room"/> is a player building's on a carrier cut away from view (<see cref="HiddenCarrierSites"/>): not drawn, so
    /// neither the floor, face nor closed-building picks meet it.
    /// </summary>
    bool RoomCutAway(InteriorVolume room) => HiddenCarrierSites.Count > 0 && HiddenCarrierSites.Contains(room.PlacementId);

    /// <summary>
    /// Draw every floor of the buildings in the interior view (their interior parts stay as they are): the game does so in the water reflection.
    /// </summary>
    internal bool AllFloors { get; set; }

    /// <summary>
    /// True while drawing into the half-resolution water reflection pass: skips sub-meter terrain-object ground blending on mirrored surfaces.
    /// </summary>
    internal bool InReflection { get; set; }

    /// <summary>
    /// Placement id of the building whose surroundings are hidden this frame (<c>ModFrame.HideSurfaceOutside</c>), or null: while set, floor, face
    /// and closed-building picks ignore other (culled) buildings.
    /// </summary>
    internal string? HiddenSurfaceBuilding { get; set; }

    /// <inheritdoc/>
    string? IObjectSpace.HiddenSurfaceBuilding { get => HiddenSurfaceBuilding; set => HiddenSurfaceBuilding = value; }

    /// <summary>
    /// The nearest loaded building's movement destination, using collision up to the viewed floor, before the terrain.
    /// </summary>
    public Vector3? MoveHit(Vector3 origin, Vector3 direction, int floor, float maxDistance) =>
        _streamer.Rooms.FloorHit(origin, direction, floor, maxDistance, HiddenSurfaceBuilding, HiddenCarrierSites)?.Position;

    /// <summary>
    /// <see cref="MoveHit"/> with the building whose collision was hit, ruins included (the build ghost's). Kept for code mods built against it
    /// (docs/modding.md "API compatibility"); the build ghost reads the floor of the part met too (<see cref="IObjectSpace.FloorHit"/>).
    /// </summary>
    public (Vector3 Position, InteriorVolume Room)? FloorHit(Vector3 origin, Vector3 direction, int floor, float maxDistance) =>
        ((IObjectSpace)this).FloorHit(origin, direction, floor, maxDistance) is { } hit ? (hit.Position, hit.Room) : null;

    /// <inheritdoc/>
    (Vector3 Position, InteriorVolume Room, int Floor)? IObjectSpace.FloorHit(Vector3 origin, Vector3 direction, int floor, float maxDistance) =>
        _streamer.Rooms.FloorHit(origin, direction, floor, maxDistance, HiddenSurfaceBuilding, HiddenCarrierSites, ruins: true);

    /// <summary>
    /// How far outside a room's hull a terrain hit is still tested against its drawn mask (engine choice): the cheap test before the mask's.
    /// </summary>
    const float CutMargin = 10;

    /// <summary>
    /// How far along the ray a floor pick looks when the terrain it meets at <paramref name="ground"/> is cut by a loaded building's interior mask
    /// (<see cref="InteriorVolume.CutsGround"/>): the pick goes on to where the ray leaves that room's box (a tower's ground floor below a hillside,
    /// feedback #712). Null when no mask cuts the terrain there.
    /// </summary>
    public float? CutGroundReach(Vector3 origin, Vector3 direction, Vector3 ground)
    {
        float distance = Vector3.Distance(origin, ground);
        float? reach = null;
        foreach (var zone in _streamer.AllZones)
            foreach (var room in zone.Interiors)
            {
                if (MaskUsed(room) && room.Contains(ground, CutMargin) && room.CutsGround(origin, direction, distance)
                    && room.BoxExit(origin, direction) is { } exit && exit > (reach ?? 0))
                    reach = exit;
            }
        return reach;
    }

    /// <summary>
    /// The nearest distance within <paramref name="maxDistance"/> at which the ray first meets a loaded building's collision on a face nobody
    /// stands on (<see cref="InteriorVolume.FaceHit"/>, floors up to <paramref name="floor"/>); null for none.
    /// </summary>
    public float? FaceHit(Vector3 origin, Vector3 direction, int floor, float maxDistance) =>
        _streamer.Rooms.FaceHit(origin, direction, floor, maxDistance, HiddenSurfaceBuilding, HiddenCarrierSites);

    /// <summary>
    /// <see cref="ClosedBuildingHit(Vector3, Vector3, float, bool)"/> for a target that is not drawn wherever it stands (an item, furniture).
    /// </summary>
    public float? ClosedBuildingHit(Vector3 origin, Vector3 direction, float maxDistance) => ClosedBuildingHit(origin, direction, maxDistance, false);

    /// <summary>
    /// The nearest distance along the ray at which it enters a loaded building seen from outside (not in <see cref="InteriorView"/>), within
    /// <paramref name="maxDistance"/>: characters and items beyond it are hidden from the pointer. One does not hide what is drawn in the open on it
    /// at <paramref name="maxDistance"/> (<see cref="InteriorVolume.InTheOpen(Vector3, Vector3, float, bool)"/>): a character on its roof (#1750)
    /// or under a warehouse canopy (#3174) when <paramref name="drawn"/>, else an object drawn while closed (<see cref="DrawnFurnitureAt"/>, #1376).
    /// Nor what is inside a smaller open building standing in it (<see cref="OpenWithin"/>, #4594).
    /// Null when none is in the way.
    /// </summary>
    public float? ClosedBuildingHit(Vector3 origin, Vector3 direction, float maxDistance, bool drawn) =>
        ClosedBuildingHit(origin, direction, maxDistance, drawn, false);

    /// <summary>
    /// <see cref="ClosedBuildingHit(Vector3, Vector3, float, bool)"/>, where with <paramref name="ownInside"/> a building that holds the target at
    /// <paramref name="maxDistance"/> does not hide it: the player's site inside a closed house, as the original takes what stands inside a
    /// whole-shown interior of the player's though it is not visible (docs/game/ui-input.md "Building picking and selection", #3042).
    /// </summary>
    public float? ClosedBuildingHit(Vector3 origin, Vector3 direction, float maxDistance, bool drawn, bool ownInside)
    {
        if (HiddenSurfaceBuilding is not null) return null;

        var at = origin + direction * maxDistance;
        float? best = null;
        foreach (var zone in _streamer.AllZones)
        {
            foreach (var room in zone.Interiors)
            {
                if (InteriorView.ContainsKey(room.PlacementId) || RoomCutAway(room)) continue;
                if (ownInside && room.Contains(at)) continue;
                if (room.MaskHit(origin, direction, best ?? maxDistance) is not { } t) continue;
                if (room.InTheOpen(origin, direction, maxDistance, character: drawn) && (drawn || DrawnFurnitureAt(room, at))) continue;
                if (OpenWithin(room, at)) continue;

                best = t;
            }
        }

        return best;
    }

    /// <summary>
    /// Whether <paramref name="at"/>, in the hull of closed <paramref name="room"/>, is inside a building of its own there that the view has open
    /// (<see cref="InteriorVolume.Within"/>: a hut in a larger house's yard), which the closed one does not hide.
    /// </summary>
    bool OpenWithin(InteriorVolume room, Vector3 at) =>
        room.Contains(at) && InteriorAt(at) is { } inner && InteriorView.ContainsKey(inner.PlacementId);

    /// <summary>
    /// Whether the bounds of an object that goes with <paramref name="room"/>'s building and is drawn while it is closed hold <paramref name="at"/>: a
    /// layout object with the outside flag (not <see cref="PlacedMesh.Interior"/>), or a building placed in it that <see cref="ClosedAround"/> leaves
    /// drawn. Layout furniture without the flag (Stack's rooftop camp beds) is hidden while closed, so it is not pointed at either.
    /// </summary>
    bool DrawnFurnitureAt(InteriorVolume room, Vector3 at)
    {
        foreach (var zone in _streamer.AllZones)
        {
            if (ObjectStreamer.ZoneDistance(zone.X0, zone.Z0, at) > InteriorOver) continue;

            foreach (var inst in zone.Real)
            {
                if (inst.Gpu is null || Vector3.DistanceSquared(inst.Centre, at) > inst.Radius * inst.Radius) continue;
                if (DrawnWithClosed(inst, room.PlacementId)) return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether the instance goes with building <paramref name="key"/> and stays drawn while that building is closed (<see cref="DrawnFurnitureAt"/>).
    /// </summary>
    bool DrawnWithClosed(ObjectStreamer.Instance inst, string key)
    {
        var p = inst.Placed;
        if (p.ParentPlacementId == key) return !p.Interior;

        return p.Contained && InteriorOf(inst).Building == key && !ClosedAround(inst);
    }

    /// <summary>
    /// The nearest distance along the ray at which it meets any shown collision part (wall, floor, roof or underside) of a building in
    /// <see cref="InteriorView"/> on a floor it shows, within <paramref name="maxDistance"/>: what lies beyond is not pointed at (game: the pick's
    /// walk ends at such a building's hit, <c>FUN_140800250</c>). Null when none is in the way.
    /// </summary>
    public float? ShownInteriorHit(Vector3 origin, Vector3 direction, float maxDistance) =>
        _streamer.Rooms.ShownHit(origin, direction, maxDistance, InteriorView, AllFloors);

    /// <summary>
    /// The indoor volume of a loaded building that contains <paramref name="p"/> (widened by <paramref name="margin"/>), or null.
    /// </summary>
    public InteriorVolume? InteriorAt(Vector3 p, float margin = 0) => InteriorAt(p, margin, null);

    /// <summary>
    /// Every loaded building's indoor volume.
    /// </summary>
    public IEnumerable<InteriorVolume> LoadedInteriors() => _streamer.Rooms.All();

    /// <summary>
    /// <see cref="InteriorAt(Vector3, float)"/> without a margin, asked again only once <paramref name="p"/> has moved farther than the nearest
    /// interior's box was (at most 50 units, over every zone the moved point could ask) or the interiors changed. Standing still inside asks nothing
    /// either: there the distance kept is 0.
    /// </summary>
    public InteriorVolume? InteriorAt(Vector3 p, ref InteriorMemo memo) => InteriorAt(p, 0, ref memo);

    /// <summary>
    /// <see cref="InteriorAt(Vector3, ref InteriorMemo)"/> with the volumes widened by <paramref name="margin"/>
    /// (<see cref="InteriorAt(Vector3, float)"/>); one memo is asked with one margin.
    /// </summary>
    public InteriorVolume? InteriorAt(Vector3 p, float margin, ref InteriorMemo memo)
    {
        // Strictly nearer: a point on a box's edge can be inside.
        if (memo.Set && memo.Version == _streamer.InteriorVersion && Vector3.DistanceSquared(p,
                memo.At) is var moved && (moved == 0 || moved < memo.Clear * memo.Clear)) return memo.Volume;
        float clear = InteriorKeep, reach = InteriorOver + InteriorKeep + margin;
        InteriorVolume? found = null;
        var (lo, hi) = (WorldLayout.ZoneOf(p.X - reach, p.Z - reach), WorldLayout.ZoneOf(p.X + reach, p.Z + reach));
        for (int x = lo.X; x <= hi.X; x++)
            for (int y = lo.Y; y <= hi.Y; y++)
            {
                if (_streamer.ZoneAt(new ZoneCoordinate(x, y)) is not { Interiors.Length: > 0 } zone) continue;
                float zoneDistance = ObjectStreamer.ZoneDistance(zone.X0, zone.Z0, p);
                if (zoneDistance > reach) continue;
                foreach (var v in zone.Interiors)
                {
                    clear = MathF.Min(clear, MathF.Max(0, v.Distance(p) - margin));
                    if (zoneDistance <= InteriorOver + margin && v.Contains(p, margin) && v.Within(found)) found = v;
                }
            }
        memo = new InteriorMemo { Set = true, Version = _streamer.InteriorVersion, At = p, Clear = found is null ? clear : 0, Volume = found };
        return found;
    }

    /// <summary>
    /// The loaded volume of <paramref name="volume"/>'s building (the same, or its zone's re-laid one), or null once its zone is unloaded or the
    /// building removed or destroyed.
    /// </summary>
    public InteriorVolume? LoadedInterior(InteriorVolume volume) => _streamer.Rooms.Loaded(volume);

    /// <summary>
    /// The indoor volume of a loaded building straight above or below the ground point (<paramref name="x"/>, <paramref name="z"/>), whatever the
    /// height: what a ray cast down from far above hits (the game's interior ambience test, docs/audio.md "Interiors"). The highest one when several
    /// overlap; null when none.
    /// </summary>
    public InteriorVolume? InteriorUnder(float x, float z) => _streamer.Rooms.Under(x, z);

    /// <summary>
    /// The GroundType a character at <paramref name="feet"/> stands on when the floor under it is a building's: its <c>interior material</c> when
    /// <paramref name="inside"/> (the character is in a building), else its <c>exterior material</c>; -1 when the ground is not a building's or its
    /// floors are still being made (docs/audio.md "Surface").
    /// </summary>
    public int FloorMaterialUnder(Vector3 feet, bool inside) => _objects.Floors.MaterialUnder(feet, inside);

    /// <summary>
    /// The highest ordinary floor part of any building at a point, on floors up to <paramref name="floorOf"/> of its placement key; null for none or
    /// still being made (docs/formats/camera.md "Height").
    /// </summary>
    public float? FloorHeightAt(float x, float z, Func<string, int> floorOf) => _objects.Floors.HighestFloorAt(x, z, floorOf);

    /// <summary>
    /// The highest map feature surface at a point at or under <paramref name="top"/>; null for none or still being made (docs/formats/camera.md
    /// "Height").
    /// </summary>
    public float? FeatureHeightBelow(float x, float z, float top) => _objects.FeatureFloors.HighestBelow(x, z, top);

    /// <summary>
    /// The loaded mask of a building or one of its layout objects (building id / item id).
    /// </summary>
    public InteriorVolume? InteriorFor(string placementId) =>
        StudioRoom is { } sr && placementId.StartsWith(sr.PlacementId, StringComparison.Ordinal) ? sr : _streamer.Rooms.For(placementId);

    /// <summary>
    /// The loaded mask of a building or one of its layout objects (building id / item id); includes ruins when <paramref name="ruins"/> is set.
    /// </summary>
    public InteriorVolume? InteriorFor(string placementId, bool ruins) =>
        StudioRoom is { } sr && placementId.StartsWith(sr.PlacementId, StringComparison.Ordinal) ? sr : _streamer.Rooms.For(placementId, ruins);

    /// <summary>
    /// The loaded mask of the building a placed fixture names as its parent: a site's id or a level building's bare instance id (what a fixture in
    /// a town building records), the nearest to <paramref name="near"/> of the buildings with that id (instance ids repeat between zone files).
    /// </summary>
    internal InteriorVolume? ContainerFor(string parent, Vector3 near) => _streamer.Rooms.ContainerFor(parent, near);

    /// <inheritdoc/>
    InteriorVolume? IObjectSpace.ContainerFor(string parent, Vector3 near) => ContainerFor(parent, near);

    /// <summary>
    /// Whether a building's mask meshes cut now: the building is one whose mask cuts (<see cref="CutsItsGround"/>), and it is drawn (one still
    /// streaming in would open a hole in the ground with no floor over it, <see cref="Arriving"/>).
    /// </summary>
    bool MaskUsed(InteriorVolume v) => CutsItsGround(v) && !BuildingArriving(v.PlacementId) && !BuildingFadingIn(v.PlacementId);

    /// <summary>
    /// Whether the terrain and the map features are cut out of a building's rooms once it is drawn: it has mask meshes, and they do not hold its
    /// own ground while <see cref="KeepHeldGround"/>.
    /// </summary>
    internal bool CutsItsGround(InteriorVolume v) => v.MaskMeshes.Count > 0 && !(KeepHeldGround && v.MaskHoldsGround);

    /// <summary>
    /// The room round a lamp at <paramref name="p"/> (<paramref name="known"/>, the room it belongs to, else the one it stands in) whose mask cuts
    /// rocks, plants and ground out of the picture: they must not shadow the lamp there (docs/render-lights.md "Lamp tiles"). Null for none.
    /// </summary>
    internal InteriorVolume? CutRoomAt(Vector3 p, InteriorVolume? known) =>
        (known ?? InteriorAt(p)) is { } room && CutsItsGround(room) ? room : null;

    /// <summary>
    /// Whether building <paramref name="placementId"/> is still fading in (<see cref="AppearWeight"/>): its mask does not cut the ground yet, which
    /// would show as a hole through its half-drawn floor.
    /// </summary>
    bool BuildingFadingIn(string placementId) =>
        AppearFade > 0 && Environment.TickCount64 - _loadingBuildings.ShownAt(placementId) < (long)(AppearFade * 1000);

    /// <summary>
    /// Whether building <paramref name="placementId"/> stands in the picture, faded in (<see cref="LoadingBuildings.Shows"/>): what is hung on a
    /// building apart from its own parts shows only then. A loaded volume alone does not say so: it comes with the zone's layout, before the
    /// building's meshes, which short of video memory may stay away.
    /// </summary>
    internal bool BuildingShown(string placementId) => _loadingBuildings.Shows(placementId) && !BuildingFadingIn(placementId);

    /// <summary>
    /// The loaded buildings with interior mask meshes whose footprint comes within <paramref name="range"/> of <paramref name="eye"/> (X/Z), into
    /// <paramref name="into"/>, and optionally those whose terrain is kept inside (<paramref name="heldGround"/>).
    /// </summary>
    internal void InteriorMasks(Vector3 eye, float range, List<InteriorVolume> into, List<InteriorVolume>? heldGround = null)
    {
        into.Clear();
        heldGround?.Clear();
        var q = new Vector2(eye.X, eye.Z);
        foreach (var zone in _streamer.AllZones)
        {
            if (zone.Interiors.Length == 0 || ObjectStreamer.ZoneDistance(zone.X0, zone.Z0, eye) > range + 200) continue;
            foreach (var v in zone.Interiors)
            {
                bool used = MaskUsed(v);
                bool held = !used && heldGround is not null && !v.IsGateway && KeepHeldGround && v.MaskHoldsGround;
                if ((!used && !held) || v.Footprint.Length == 0) continue;
                float nearest = float.MaxValue;
                foreach (var p in v.Footprint) nearest = MathF.Min(nearest, Vector2.DistanceSquared(p, q));
                if (nearest <= range * range || v.ContainsGround(eye.X, eye.Z)) (used ? into : heldGround!).Add(v);
            }
        }
    }

    /// <summary>
    /// Use room-scale probes only while the camera target is in or beside a viewed building and under its cover
    /// (<see cref="InteriorVolume.Covered"/>): on a walkable roof, the hull's top storey, the room grid stood its probes under the roof slab and
    /// darkened the roof as a closed room. A construction site (a ruin being rebuilt included) is open above its clip, so it never takes the room
    /// grid.
    /// </summary>
    internal Vector3? GiInteriorFocus(Vector3 target)
    {
        if (StudioRoom is { } sr) return new Vector3(target.X, Math.Clamp(target.Y, sr.YMin, sr.YMax), target.Z);
        if (InteriorView.Count == 0) return null;
        foreach (var zone in _streamer.AllZones)
            foreach (var room in zone.Interiors)
            {
                if (!InteriorView.ContainsKey(room.PlacementId) || _construction is { } sites && sites.ContainsKey(room.PlacementId)) continue;
                var p = new Vector3(target.X, Math.Clamp(target.Y, room.YMin, room.YMax), target.Z);
                if (!room.Contains(p, 64)) continue;

                int coverFloor = int.MaxValue;
                if (InteriorDebug.CoverIgnoresHiddenFloors && InteriorView.TryGetValue(room.PlacementId, out int shown))
                    coverFloor = shown;

                if (room.Covered(p, coverFloor)) return p;
            }
        return null;
    }

    /// <summary>
    /// Whether a ray's hit on the instance is lit as an interior (<see cref="IndoorFurniture"/>), for the traced scene's records.
    /// </summary>
    internal bool RayInterior(ObjectStreamer.Instance inst) => IndoorFurniture(inst);

    /// <summary>
    /// Whether the floor view leaves the instance out of the picture while the rays still hold it (<see cref="LeftOutOfRays"/>): a part or an
    /// object above the viewed floor of a building in the interior view.
    /// (<see cref="Gi.GeometryRecord.Interior"/> bit 1).
    /// </summary>
    internal bool RayHidden(ObjectStreamer.Instance inst) => InteriorHidden(inst.Placed) || StandsAbove(inst);

    /// <summary>
    /// An outer part (walls, roof, walkways, doors) of a building in the interior view that the view shows: lit as the room is
    /// (<see cref="IndoorFurniture"/>), though most of it is seen from the street.
    /// </summary>
    bool ViewedShell(PlacedMesh p) =>
        p.Kind == PlacedKind.BuildingPart && !p.Interior && p.ParentPlacementId is null && p.Floor >= 0
        && InteriorView.TryGetValue(p.PlacementId, out int shown) && (p.Floor <= shown || p.DoorIndex >= 0);

    /// <summary>
    /// Whether the instance's building keeps this floor's rooms in its shell (<see cref="InteriorVolume.ShellHoldsFloor"/>): its faces turned up are
    /// the room's floors (such as the Ash Dome or the Ancient Lab's upper floors 1 and 2, whose floor slabs sit in <c>parts</c> rather than
    /// <c>interior</c>), not the street's ledges. False on unwalkable roofs and when its own volume is not found round the instance.
    /// </summary>
    bool ShellHoldsRooms(ObjectStreamer.Instance inst, GpuObjectMesh gpu)
    {
        var p = inst.Placed;
        if (p.Source.GetBool("is unwalkable roof")) return false;
        return InteriorAt(inst.Transform.Translation, 2, p.PlacementId) is { } own && own.PlacementId == p.PlacementId
            && own.ShellHoldsFloor(p.Floor, in inst.Transform, gpu.Min, gpu.Max);
    }

    /// <summary>
    /// Whether the instance takes the indoor GI (docs/render-gi.md): a building's interior part, its covered layout furniture, or a building of
    /// its own (furniture or a station the player placed) under another building's cover. A walkable roof lies inside its hull but takes outdoor light.
    /// </summary>
    bool IndoorFurniture(ObjectStreamer.Instance inst)
    {
        var p = inst.Placed;
        if (p.Interior) return true;

        // A part of an upper floor of a building in the interior view, at or below the viewed floor: its floor slab is seen from inside the cut-away
        // room (the game lights it with the one ambient, docs/render-gi.md "Indoor"), not an outer wall of a closed building, so a hidden floor or a
        // ceiling plane over it does not leave it black. Floor 0 too: the top of a wall the view cuts open sits under the hidden wall above it, its
        // rays start among hidden geometry and the hybrid GI's cache flickered there, black, even paused. Its doors too, whatever floor they name: a
        // door is shown on every viewed floor (InteriorHidden), and as an outside part it took the outdoor probes, dark inside the walls, and none of
        // the room's floor: a black door from inside with the GI on.
        if (p.Kind == PlacedKind.BuildingPart && p.ParentPlacementId is null && InteriorView.TryGetValue(p.PlacementId, out int shownFloor)
            && (p.Floor <= shownFloor || p.DoorIndex >= 0))
        {
            return true;
        }

        if (p.ParentPlacementId is not null) return InteriorOf(inst) is { Inside: true, Covered: true };

        // A loose item on a shelf or a floor indoors is lit as the room is: the hybrid GI's cache gave it nothing and, without the indoor floor, it
        // read pitch black.
        if (p.Kind is not (PlacedKind.BuildingPart or PlacedKind.Item)) return false;

        return InteriorOf(inst) is { Inside: true, Covered: true, Building: { } holder } && holder != p.PlacementId;
    }

    /// <summary>
    /// Where an instance stands among the interiors (inside a hull or not, the building holding it and its floor), kept on the instance until the
    /// interiors or its place change.
    /// </summary>
    ObjectStreamer.InteriorAnswer InteriorOf(ObjectStreamer.Instance inst)
    {
        // A raised gate can reach the floor above. Testing that pose hides the leaf before DrawReal can pose it closed again.
        var at = inst.Placed.DoorIndex >= 0 ? inst.Placed.Transform.Translation : inst.Transform.Translation;
        if (inst.Interior is { } known && known.Version == _streamer.InteriorVersion && known.At == at) return known;

        var part = inst.Placed;
        bool checkCover = part.OutsideWhenUncovered || part.ParentPlacementId is not null || part.Kind is PlacedKind.BuildingPart or PlacedKind.Item;

        return inst.Interior = InteriorAnswerAt(at, part.ContainerId, checkCover);
    }

    /// <summary>
    /// <see cref="InteriorOf"/> for where a building whose effects ask stands (<see cref="Data.World.StandingView"/>), kept until the interiors change.
    /// </summary>
    ObjectStreamer.InteriorAnswer StandingAnswer(Data.World.StandingView standing)
    {
        if (_standingVersion != _streamer.InteriorVersion)
        {
            _standingAnswers.Clear();
            _standingVersion = _streamer.InteriorVersion;
        }
        if (_standingAnswers.TryGetValue(standing, out var known)) return known;

        var answer = InteriorAnswerAt(standing.Position, standing.ContainerId, standing.OutsideWhenUncovered);
        _standingAnswers[standing] = answer;
        return answer;
    }

    /// <summary>
    /// Where a point stands among the interiors: inside a hull or not, the building holding it (<paramref name="containerId"/>'s where it reaches
    /// the point) and its floor there, and whether that one covers it (asked only when <paramref name="checkCover"/>).
    /// </summary>
    ObjectStreamer.InteriorAnswer InteriorAnswerAt(Vector3 at, string? containerId, bool checkCover)
    {
        bool inside = InteriorAt(at) is not null;

        // Engine choice: the 2-unit margin the host gives characters, so an object standing on the hull's top floor counts as on it. A building
        // placed inside another takes that one's hull where it reaches it (a neighbour's within the margin is not its holder).
        var holder = InteriorAt(at, 2, containerId);
        // Where the holder's floor collision is not known, what it holds stays inside, as before.
        bool covered = checkCover && holder is not null && (!holder.KnowsCover || holder.Covered(at));
        return new(_streamer.InteriorVersion, at, inside, holder?.PlacementId, holder?.FloorAt(at) ?? 0, covered);
    }

    /// <summary>
    /// Whether a building of its own (a turret on a wall, furniture the player placed) stands above the viewed floor of a building in the interior
    /// view: it is hidden with that floor (game: FUN_140547140 / FUN_14054a8f0 test the building's stored floor). A player building placed in or on
    /// another is on the floor it stores (<see cref="PlacedMesh.OwnFloor"/>: a ceiling lamp hangs under the slab of the floor above, its room's), all
    /// its meshes alike (<see cref="AboveParentFloor"/>); any other on the floor of where it stands in that building's hull, as the host does for
    /// characters. A loose item: the game's answer
    /// (<see cref="HiddenItems"/>, FUN_1409fb540). One on a carrier cut away from view: hidden (<see cref="HiddenCarrierSites"/>), as is a
    /// mod's moving mesh drawn on one (<see cref="ObjectStreamer.Instance.CutAway"/>).
    /// </summary>
    bool StandsAbove(ObjectStreamer.Instance inst)
    {
        var p = inst.Placed;
        if (inst.CutAway) return !AllFloors;
        if (p.Kind == PlacedKind.Item) return !AllFloors && HiddenItems.Contains(p.PlacementId);
        if (CarriedAway(p)) return true;
        if (p.Kind != PlacedKind.BuildingPart || p.ParentPlacementId is not null || !FloorViewTests(p.PlacementId)) return false;

        return AboveParentFloor(p, InteriorView) ?? AboveHolderFloor(p.OwnFloor, InteriorOf(inst));
    }

    /// <summary>
    /// Whether the floor view tests where building <paramref name="placement"/> stands: some building is in the interior view, not with all its
    /// floors, and not this one.
    /// </summary>
    bool FloorViewTests(string placement) => InteriorView.Count > 0 && !AllFloors && !InteriorView.ContainsKey(placement);

    /// <summary>
    /// Whether a building of its own standing where <paramref name="answer"/> says stands above the viewed floor of the building whose hull holds it:
    /// on the floor it stores (<paramref name="ownFloor"/>), else on the floor under it there.
    /// </summary>
    bool AboveHolderFloor(int? ownFloor, ObjectStreamer.InteriorAnswer answer)
    {
        int standsOn = ownFloor ?? answer.Floor;
        return answer.Building is { } building && InteriorView.TryGetValue(building, out int floor) && standsOn > floor;
    }

    /// <summary>
    /// Whether a part (or the distant stand-in) of a player building on a carrier cut away from view (<see cref="HiddenCarrierSites"/>) is hidden.
    /// </summary>
    bool CarriedAway(PlacedMesh p) =>
        p.Kind is PlacedKind.BuildingPart or PlacedKind.BuildingDistant && CarriedAway(p.ParentPlacementId ?? p.PlacementId);

    /// <summary>
    /// Whether building <paramref name="placement"/> is a player building on a carrier cut away from view (<see cref="HiddenCarrierSites"/>).
    /// </summary>
    bool CarriedAway(string placement) => !AllFloors && HiddenCarrierSites.Count > 0 && HiddenCarrierSites.Contains(placement);

    /// <summary>
    /// For a player building placed in or on another (<see cref="PlacedMesh.OwnFloor"/> and <see cref="PlacedMesh.ContainerId"/>): whether its
    /// stored floor is above the viewed floor of the building it was placed in, false while that one is not in <paramref name="view"/>; null for
    /// any other mesh. The game hides the whole building by its stored floor (FUN_140547140), so every mesh of it takes the same answer wherever it
    /// hangs: a rooftop wind generator's blades and head, high above the hull, went with its base.
    /// </summary>
    internal static bool? AboveParentFloor(PlacedMesh p, IReadOnlyDictionary<string, int> view) => AboveParentFloor(p.OwnFloor, p.ContainerId, view);

    /// <summary>
    /// <see cref="AboveParentFloor(PlacedMesh, IReadOnlyDictionary{string, int})"/> for a building that stores <paramref name="ownFloor"/> and was
    /// placed in <paramref name="containerId"/>.
    /// </summary>
    static bool? AboveParentFloor(int? ownFloor, string? containerId, IReadOnlyDictionary<string, int> view)
    {
        if (ownFloor is not { } own || containerId is not { } parent) return null;

        foreach (var (key, viewed) in view)
            if (InteriorIndex.IsKeyOf(key, parent)) return own > viewed;
        return false;
    }

    /// <summary>
    /// Whether building <paramref name="placementId"/> is currently closed (not in <see cref="InteriorView"/> and not an open construction site).
    /// </summary>
    internal bool IsClosedBuilding(string placementId) =>
        (StudioRoom is null || placementId != StudioRoom.PlacementId)
        && !InteriorView.ContainsKey(placementId) && _construction?.ContainsKey(placementId) != true;

    /// <summary>
    /// Whether a building placed inside another (<see cref="PlacedMesh.Contained"/>) is hidden: the building whose hull holds it shows its outside
    /// (not in the interior view; a construction site is open). Game: closing an interior hides its contained objects, in every view, except those
    /// flagged outside, which a player's placed building is when nothing of the building stands over it (<see cref="PlacedMesh.OutsideWhenUncovered"/>,
    /// docs/render-objects.md "Closed interiors"): a bench on a roof stays drawn (#1136).
    /// </summary>
    bool ClosedAround(ObjectStreamer.Instance inst) =>
        inst.Placed.Contained && ClosedAround(inst.Placed.PlacementId, inst.Placed.OutsideWhenUncovered, InteriorOf(inst));

    /// <summary>
    /// <see cref="ClosedAround(ObjectStreamer.Instance)"/> for a contained building <paramref name="placement"/> standing where
    /// <paramref name="answer"/> says.
    /// </summary>
    bool ClosedAround(string placement, bool outsideWhenUncovered, ObjectStreamer.InteriorAnswer answer)
    {
        if (outsideWhenUncovered && !answer.Covered) return false;

        return answer.Building is { } holder && holder != placement && IsClosedBuilding(holder);
    }

    /// <summary>
    /// How much of the instance shows <paramref name="now"/> (<see cref="Environment.TickCount64"/>): 0 when it became drawable, 1 from
    /// <see cref="AppearFade"/> on, smooth between. A building held back until its last part was in (<see cref="Arriving"/>) counts from its
    /// release, with what stands in it.
    /// </summary>
    internal float AppearWeight(ObjectStreamer.Instance inst, long now)
    {
        if (AppearFade <= 0) return 1;

        long since = inst.Appeared;
        if (_loadingBuildings.AnyReleased) since = Math.Max(since, BuildingReleased(inst));
        float x = (now - since) / (AppearFade * 1000);
        if (x >= 1) return 1;

        x = Math.Max(x, 0);
        return x * x * (3 - 2 * x);
    }

    /// <summary>
    /// When the building that held the instance back (<see cref="Arriving"/>'s cases) was let go, if lately (0: not).
    /// </summary>
    long BuildingReleased(ObjectStreamer.Instance inst)
    {
        var p = inst.Placed;
        if (p.Kind == PlacedKind.BuildingPart && p.ParentPlacementId is null) return _loadingBuildings.ReleasedAt(p.PlacementId);
        if (p.ParentPlacementId is { } parent) return _loadingBuildings.ReleasedAt(parent);
        if (p.Kind != PlacedKind.Item && !p.Contained) return 0;
        return InteriorOf(inst).Building is { } holder && holder != p.PlacementId ? _loadingBuildings.ReleasedAt(holder) : 0;
    }

    /// <summary>
    /// How much is drawn from <paramref name="eye"/> of an instance that is the Skylink, beside its range's edge: with <see cref="SkylinkFar"/> off,
    /// or landmarks drawn no farther than other objects (Faithful), it fades out at <see cref="SkylinkNear"/> along the ground (it is so tall that
    /// the distance to its bounds stays small from far off). 1 for every other instance.
    /// </summary>
    float SkylinkWeight(ObjectStreamer.Instance inst, Vector3 eye)
    {
        if (!inst.Skylink || (SkylinkFar && MeitouReach && LandmarkDistance > ObjectDistance)) return 1;

        float ground = Vector2.Distance(new Vector2(inst.Centre.X, inst.Centre.Z), new Vector2(eye.X, eye.Z));
        return ObjectRanges.EdgeWeight(ground, SkylinkNear, SkylinkNear * 0.1f);
    }

    /// <summary>
    /// How much of the instance the sun's rays take as a caster: what the colour pass draws of it from <paramref name="eye"/>, its range's edge
    /// (<see cref="DrawReal"/>'s weight) times its fade in.
    /// </summary>
    internal float RayWeight(ObjectStreamer.Instance inst, Vector3 eye)
    {
        float limit = Math.Min(inst.Landmark ? LandmarkReach : RealRange, inst.Limit);
        float edge = ObjectRanges.EdgeWeight(Vector3.Distance(inst.Centre, eye) - inst.Radius, limit, Math.Clamp(limit * 0.1f, 50, 1500));
        return edge * SkylinkWeight(inst, eye) * AppearWeight(inst, Environment.TickCount64);
    }

    /// <summary>
    /// Whether the instance is held out of the picture while it streams in (docs/render-objects.md "Arriving buildings"): its own textures are not in
    /// yet, or it belongs to a building with a part still loading: one of that building's parts, its layout's furniture, or an item or a building of
    /// its own standing in its hull.
    /// </summary>
    bool Arriving(ObjectStreamer.Instance inst)
    {
        if (inst.TexturesPending) return true;
        if (!_loadingBuildings.Any) return false;

        var p = inst.Placed;
        if (p.Kind == PlacedKind.BuildingPart && p.ParentPlacementId is null && _loadingBuildings.Contains(p.PlacementId)) return true;
        if (p.ParentPlacementId is { } parent) return _loadingBuildings.Contains(parent);
        if (p.Kind != PlacedKind.Item && !p.Contained) return false;
        return InteriorOf(inst).Building is { } holder && holder != p.PlacementId && _loadingBuildings.Contains(holder);
    }

    /// <summary>
    /// Whether building <paramref name="placementId"/> is held out of the picture while a part of it streams in (<see cref="Arriving"/>): the host
    /// keeps the characters standing in it out too.
    /// </summary>
    internal bool BuildingArriving(string placementId) => _loadingBuildings.Any && _loadingBuildings.Contains(placementId);

    /// <summary>
    /// Some building is held out of the picture while it streams in (<see cref="BuildingArriving"/>).
    /// </summary>
    internal bool AnyArriving => _loadingBuildings.Any;

    /// <summary>
    /// <see cref="InteriorAt(Vector3, float)"/>, preferring the building <paramref name="prefer"/> names (a site's id or a level building's instance
    /// id,
    /// <see cref="PlacedMesh.ContainerId"/>) when its volume is one of those containing the point.
    /// </summary>
    InteriorVolume? InteriorAt(Vector3 p, float margin, string? prefer) =>
        StudioRoom is { } sr && sr.Contains(p, margin) ? sr : _streamer.Rooms.At(p, margin, prefer);

    /// <summary>
    /// Whether the interior view leaves a building part out: an interior part (or inside-only furniture) of a building seen from outside, or, in the
    /// view, a part or object above the viewed floor. Floor 0 is never hidden (game: only the floor 1..3 lists are switched). Nor is a door: in the
    /// game it is a building of its own, which the view of the building it belongs to does not switch, and 15 of the base game's door leaves are
    /// floor-1 parts (Storm Houses, shacks), which left the doorway empty at floor 0 (docs/render-objects.md "Doors").
    /// </summary>
    bool InteriorHidden(PlacedMesh p)
    {
        if (OutOfIsolation(p)) return true;
        if (StudioRoom is { } sr && (p.ParentPlacementId ?? p.PlacementId).StartsWith(sr.PlacementId, StringComparison.Ordinal)) return false;
        if (InteriorDebug.HideMesh is { } hide && p.Kind == PlacedKind.BuildingPart && p.MeshPath.Contains(hide, StringComparison.OrdinalIgnoreCase))
            return true;
        if (p.Kind != PlacedKind.BuildingPart) return false;
        if (p.DoorIndex >= 0 && !p.Interior)
            return InteriorView.TryGetValue(p.ParentPlacementId ?? p.PlacementId, out int doorFloor)
                && doorFloor < 0 && p.Floor > doorFloor && !AllFloors;

        // Layout objects (signs, furniture) go with their building.
        return FloorViewHides(p.ParentPlacementId ?? p.PlacementId, p.Floor, p.IsBottomFloor, p.Interior);
    }

    /// <summary>
    /// Whether the floor view hides a layout object's effects: as it hides the object's meshes (<see cref="InteriorHidden"/>).
    /// </summary>
    public bool FloorViewHides(Data.World.LayoutObjectView view) => FloorViewHides(view.Building, view.Floor, view.IsBottomFloor, view.InsideOnly);

    /// <summary>
    /// <see cref="FloorViewHides(Data.World.LayoutObjectView)"/> for the particles' per-frame hand-over, without a delegate made each frame.
    /// </summary>
    public Func<Data.World.LayoutObjectView, bool> LayoutEffectHides => _layoutEffectHides ??= FloorViewHides;

    /// <summary>
    /// Whether the floor view hides a building effect, as it hides the meshes it goes with: a layout object's
    /// (<see cref="FloorViewHides(Data.World.LayoutObjectView)"/>), else its building's (<see cref="StandingHidden"/>): a player's campfire on a
    /// floor above the viewed one is out with that floor.
    /// </summary>
    public bool EffectHidden(Data.World.PlacedEffect effect) => ViewHides(effect.Layout, effect.Standing);

    /// <summary>
    /// Whether the floor view hides a placed building's light, with its meshes and its flame (<see cref="EffectHidden"/>): the game shows a light
    /// only while its building is visible (docs/formats/lights.md "When a light is on").
    /// </summary>
    internal bool LightHidden(Data.World.WorldLight light) => ViewHides(light.Layout, light.Standing);

    /// <summary>
    /// Whether the floor view hides what goes with a layout object (<paramref name="layout"/>) or a building of its own
    /// (<paramref name="standing"/>); false with neither.
    /// </summary>
    bool ViewHides(Data.World.LayoutObjectView? layout, Data.World.StandingView? standing) =>
        layout is not null ? FloorViewHides(layout) : standing is not null && StandingHidden(standing);

    /// <summary>
    /// <see cref="EffectHidden"/> for the particles' per-frame hand-over, without a delegate made each frame.
    /// </summary>
    public Func<Data.World.PlacedEffect, bool> EffectHides => _effectHides ??= EffectHidden;

    /// <summary>
    /// Whether the floor view hides a building of its own standing as <paramref name="standing"/> says, as it hides each of its parts: on a carrier cut
    /// away (<see cref="CarriedAway(string)"/>), closed in (<see cref="ClosedAround(ObjectStreamer.Instance)"/>) or above the viewed floor
    /// (<see cref="StandsAbove"/>).
    /// </summary>
    bool StandingHidden(Data.World.StandingView standing)
    {
        if (CarriedAway(standing.Placement)) return true;
        if (standing.Contained && ClosedAround(standing.Placement, standing.OutsideWhenUncovered, StandingAnswer(standing))) return true;
        if (!FloorViewTests(standing.Placement)) return false;

        var byParent = AboveParentFloor(standing.OwnFloor, standing.ContainerId, InteriorView);
        return byParent ?? AboveHolderFloor(standing.OwnFloor, StandingAnswer(standing));
    }

    /// <summary>
    /// Whether the floor view hides what is on <paramref name="floor"/> of the building <paramref name="building"/> (a part, or a layout object
    /// with its building): an <paramref name="interior"/> one unless the building is in the interior view; in the view, one above its viewed floor.
    /// </summary>
    bool FloorViewHides(string building, int floor, bool isBottomFloor, bool interior)
    {
        if (InteriorView.Count == 0 || !interior && (isBottomFloor || AllFloors)) return interior;
        if (!InteriorView.TryGetValue(building, out int viewed)) return interior;

        return floor > viewed && !AllFloors;
    }

    /// <summary>
    /// The parts the floor view hides still cast, in both shadow modes as in the game (<c>docs/render-objects.md</c> "Closed interiors"): a lower
    /// floor stays shaded under its hidden ceiling (#1977).
    /// </summary>
    public bool HiddenFloorsCast { get; set; } = true;

    /// <summary>
    /// Meitou's shadows: a building part casts with both its sides. Drawn like the colour pass, its faces turned from the sun culled, the parts that
    /// are not closed meshes let the sun through at their feet (docs/render-shadows.md "Meitou bias").
    /// </summary>
    public bool CastersBothSides { get; set; } = true;

    /// <summary>
    /// What the traced scene leaves out: the rays stand for the shadows and the light in the room, so the roof a floor view hides still blocks the
    /// sun and the sky.
    /// </summary>
    bool LeftOutOfRays(PlacedMesh p) => InteriorDebug.ShadowsLeaveOutHidden ? InteriorHidden(p) : OutsideHidden(p);

    /// <summary>
    /// What <see cref="InteriorHidden"/> leaves out whatever the viewed floor: an interior part of a building not in the interior view.
    /// </summary>
    bool OutsideHidden(PlacedMesh p) =>
        OutOfIsolation(p) || p.Kind == PlacedKind.BuildingPart && p.Interior
        && (StudioRoom is null || !(p.ParentPlacementId ?? p.PlacementId).StartsWith(StudioRoom.PlacementId, StringComparison.Ordinal))
        && !InteriorView.ContainsKey(p.ParentPlacementId ?? p.PlacementId);

    /// <summary>
    /// A point's last <see cref="InteriorAt(Vector3, ref InteriorMemo)"/> answer, kept by the asker (a character): good while the interiors are the
    /// same and the point within <c>Clear</c> of where it was asked.
    /// </summary>
    public struct InteriorMemo
    {
        /// <summary>
        /// An answer is held.
        /// </summary>
        internal bool Set;

        /// <summary>
        /// The streamer's interior version the answer was found under.
        /// </summary>
        internal int Version;

        /// <summary>
        /// Where the answer was asked.
        /// </summary>
        internal Vector3 At;

        /// <summary>
        /// How far the point may move with the answer still good (0 inside a volume).
        /// </summary>
        internal float Clear;

        /// <summary>
        /// The answer: the volume the point was in, or null.
        /// </summary>
        internal InteriorVolume? Volume;
    }

    #endregion

    #region Drawing

    /// <summary>
    /// The batches by (mesh, material set, level, <see cref="BatchKind"/> flags), kept between passes (emptied at each start; an unloaded mesh's
    /// are removed).
    /// </summary>
    readonly Dictionary<(GpuObjectMesh, ObjectMaterialSet, int, int), Batch> _batchMap = [];

    /// <summary>
    /// The batches holding instances in this pass, in the order first met (or nearest first with <see cref="SortNearestFirst"/>).
    /// </summary>
    readonly List<Batch> _active = [];

    /// <summary>
    /// The TERRAIN-mode instances of a pass (part mesh, index count, transform), drawn through <see cref="TerrainRenderer.DrawMeshes"/>.
    /// </summary>
    readonly List<(MeshBindings, int, Matrix4x4)> _terrainMeshes = [];   // the TERRAIN-mode instances of a draw (TerrainRenderer.DrawMeshes)

    /// <summary>
    /// Those TERRAIN-mode instances over an interior mask (<see cref="InteriorCut"/>): drawn with the cut.
    /// </summary>
    readonly List<(MeshBindings, int, Matrix4x4)> _terrainMeshesCut = [];   // those over an interior mask (InteriorCut)

    /// <summary>
    /// The fog cull (set by the world frame around the main camera's draw only): instances wholly hidden by the fog the eye is in are skipped.
    /// </summary>
    internal FogVolumes? FogCull { get; set; }

    /// <summary>
    /// The interior cut (docs/render-interior-cut.md; set by the world frame around its scene's colour draw, null otherwise): map features over a
    /// mask take it.
    /// </summary>
    internal InteriorMaskRenderer? InteriorCut { get; set; }

    /// <summary>
    /// A per-view cull, set around one draw: the water reflection's, or the underground view's volume test in the main view. An instance (bounding
    /// sphere centre and radius) it answers false for is skipped, unless it belongs to <see cref="MirrorCullKeep"/>.
    /// </summary>
    internal Func<Vector3, float, bool>? MirrorCull { get; set; }

    /// <summary>
    /// Placement id exempt from <see cref="MirrorCull"/> (the building whose surroundings are hidden, plus its interior furniture), or null.
    /// </summary>
    internal string? MirrorCullKeep { get; set; }

    /// <summary>
    /// Draws the objects seen from <paramref name="eye"/> through <paramref name="frustum"/>. The vertices are projected relative to the eye
    /// (BuildingLodShaders.Vertex): <paramref name="relative"/> is the view-projection without the eye's translation when the caller has it
    /// formed precisely (the scene's, WorldFrame), else translation(eye) x <paramref name="viewProjection"/>.
    /// </summary>
    public void Draw(Matrix4x4 viewProjection, Vector3 eye, Vector4[] frustum, WorldRenderOptions options, Vector3 light, Vector3 fogColour,
        float fogDistance, TerrainRenderer terrain, Matrix4x4? relative = null)
    {
        var cpu = Stopwatch.StartNew();
        long now = Environment.TickCount64;
        float real = RealRange;
        BeginDraw();

        // 1. Cull and choose levels: every instance into the batch of its (mesh, materials, level) with its dither range.
        float standIn = StandInRange;
        float standInBand = Math.Clamp(standIn * 0.1f, 50, 1500);
        float distantBand = Math.Clamp(DistantReach * 0.15f, 500, 4000);
        bool still = _casters != DepthCasters.Movers;
        foreach (var zone in _landmarksOnly ? [] : _streamer.ZonesNear(eye, Math.Max(real, NoDistant || !still ? 0 : DistantReach), frustum))
        {
            if (ObjectStreamer.ZoneDistance(zone.X0, zone.Z0, eye) <= real)
                foreach (var inst in still ? zone.Real : zone.Animated) DrawReal(zone, inst, real, eye, frustum, options, now);
            if (NoDistant || !still) continue;
            foreach (var inst in zone.Stand) DrawDistant(zone, inst, eye, frustum, now, standIn, standInBand, distantBand);
        }

        // The landmarks (a few hundred, kept apart from the zones): the same test with their own reach, the part distance still applying.
        if (_streamer.LandmarkZone is { } landmarkZone)
        {
            float reach = LandmarkReach;
            foreach (var inst in still ? landmarkZone.Real : landmarkZone.Animated) DrawReal(landmarkZone, inst, reach, eye, frustum, options, now);
        }

        // The crops of the player's farms: drawn as real objects, in the shadow passes too.
        if (Farms.Count > 0 && !_landmarksOnly && still) DrawFarms(real, eye, frustum, options, now);

        // The meshes the host moves (the code mods'): real objects too, in the shadow passes as well.
        if (Moving.Count > 0 && !_landmarksOnly && _casters != DepthCasters.Still) DrawMoving(real, eye, frustum, options, now);

        // The placement ghost (Build mode): its parts at the cursor, dithered and tinted green or red; not in a shadow or the landmarks-only pass.
        if (!_depthPass && !InReflection) _lastLightDir = light;
        if (_ghostsDrawn && !_depthPass && !_landmarksOnly) DrawGhosts(eye, frustum, now);
        if (!NoDistant && !_landmarksOnly && still) DrawTowns(eye, frustum, now);

        // Nearest first: what a nearer batch covers fails the early depth test of the farther ones (the colour pass only; the depth passes have no
        // shading to save).
        if (SortNearestFirst && !InteriorDebug.NoObjectSort && !_depthPass)
            _active.Sort(static (a, b) => a.Near.CompareTo(b.Near));

        // 2. The instances.
        UploadInstances();

        // 3. Draw: Prepare reads the textures (WorldTexture.Key) and makes the draw list, Record puts it into a native segment of VkGl's pass.
        var prog = _depthPass ? _depthProg : ColourProg();
        int wireMode = _debugLevels == 2 ? 2 : options.Wireframe;
        if (_active.Count > 0)
        {
            var eyeRelative = relative ?? Matrix4x4.CreateTranslation(eye) * viewProjection;
            var view = new ViewConstants
            {
                ViewProjection = eyeRelative,
                Eye = eye,
                LightDir = light,
                FogColour = fogColour,
                FogDistance = fogDistance,
            };
            if (!_depthPass) InteriorMaskRenderer.Apply(ref view, InteriorCut);
            else (view.CutVolumes, view.CutRanges, view.CutPlanes) = (_cutConstants.CutVolumes, _cutConstants.CutRanges, _cutConstants.CutPlanes);
            var fadeRange = new Vector4(standIn - standInBand, standIn, DistantReach - distantBand, DistantReach);
            if (wireMode != 2)
            {
                PrepareDraws(options, wire: false);
                if (BlendSeeThrough && !_seeThroughFaulted && !_depthPass) HoldSeeThrough(in view, fadeRange);
                RecordDraws(prog, wire: false, in view, fadeRange);
            }
            if (wireMode != 0)
            {
                PrepareDraws(options, wire: true);
                RecordDraws(prog, wire: true, in view, fadeRange);
            }
        }
        if (_terrainMeshes.Count > 0) DrawCalls += terrain.DrawMeshes(_terrainMeshes, _depthPass);
        if (_terrainMeshesCut.Count > 0) DrawCalls += terrain.DrawMeshes(_terrainMeshesCut, cut: InteriorCut);
        LastDrawCpuMs = cpu.Elapsed.TotalMilliseconds;
        AddTotals();
        _selecting.Clear();
    }

    /// <summary>
    /// Starts a pass: the counters zeroed (their maxima kept), the batches emptied, the shadow pass's cut and the selection begun.
    /// </summary>
    void BeginDraw()
    {
        DrawnInstances = 0;
        PartLimited = 0;
        _untexturedMax = Math.Max(_untexturedMax, _untexturedDraws);
        _untexturedDraws = 0;
        _coarseMax = Math.Max(_coarseMax, _coarseDraws);
        _coarseDraws = 0;
        DrawnTriangles = 0;
        DrawCalls = 0;
        foreach (var b in _batchMap.Values) b.Count = 0;
        _active.Clear();
        _terrainMeshes.Clear();
        _terrainMeshesCut.Clear();
        if (_depthPass) ShadowCut(ref _cutConstants);
        BeginSelection();
    }

    /// <summary>
    /// A zone's distant stand-in: drawn within the distant reach when visible, faded in past the stand-in range (<see cref="StandInRange"/>)
    /// and out at the reach's edge.
    /// </summary>
    void DrawDistant(ObjectStreamer.Zone zone, ObjectStreamer.Instance inst, Vector3 eye, Vector4[] frustum, long now, float standIn,
        float standInBand, float distantBand)
    {
        if (inst.Gpu is not { } gpu) return;
        if (!ReferenceEquals(inst.Mesh.Gpu, gpu))
        {
            Unresolve(zone, inst);
            return;
        }
        float value = Vector3.Distance(inst.Centre, eye) - inst.Radius;
        if (value >= DistantReach || !FrustumTests.SphereVisible(frustum, inst.Centre, inst.Radius)
            || MirrorCull?.Invoke(inst.Centre, inst.Radius) == false
            || FogCull?.Hidden(inst.Centre, inst.Radius, FogVolumes.CullKind.Objects) == true) return;
        float w = ObjectRanges.RiseWeight(value, standIn - standInBand, standInBand) * ObjectRanges.EdgeWeight(value, DistantReach, distantBand);
        if (w <= 0) return;
        inst.Mesh.LastUsed = now;
        DrawnInstances++;
        Emit(inst, gpu, value, w);
    }

    /// <summary>
    /// The towns' distant meshes within the distant reach and visible, into the town batch.
    /// </summary>
    void DrawTowns(Vector3 eye, Vector4[] frustum, long now)
    {
        var maps = TerrainEditLayer.Shared.Maps;
        bool checkClear = !maps.Clear.IsEmpty;
        foreach (var t in _towns)
        {
            if (t.Mesh.Gpu is not { } gpu) continue;
            if (checkClear && maps.ClearsBuildings(WorldLayout.ZoneOf(t.Town.Position.X, t.Town.Position.Z))) continue;
            float value = Vector3.Distance(t.Centre, eye) - t.Radius;
            if (value >= DistantReach || !FrustumTests.SphereVisible(frustum, t.Centre, t.Radius) || MirrorCull?.Invoke(t.Centre, t.Radius) == false
                || FogCull?.Hidden(t.Centre, t.Radius, FogVolumes.CullKind.Objects) == true) continue;
            t.Mesh.LastUsed = now;
            var batch = BatchFor(gpu, _distantMaterial, 0, BatchKind.Town);
            if (batch.Count == 0)
            {
                _active.Add(batch);
                batch.Near = 0;
            }
            batch.Add(Matrix4x4.CreateTranslation(t.Town.Position));
            DrawnInstances++;
        }
    }

    /// <summary>
    /// The active batches' matrices, each batch's contiguous, into this frame's constants (one copy; the draws reach a batch by firstInstance).
    /// </summary>
    void UploadInstances()
    {
        int total = 0;
        foreach (var b in _active)
        {
            b.Offset = total;
            total += b.Count;
        }
        if (total == 0) return;

        _instances = Gpu.Frame.AllocateConstants((ulong)(total * InstanceStride), 16);
        var target = _instances.Bytes;
        foreach (var b in _active)
            System.Runtime.InteropServices.MemoryMarshal.AsBytes(b.Data.AsSpan(0, b.Count)).CopyTo(target[(b.Offset * InstanceStride)..]);
    }

    /// <summary>
    /// One real instance of <see cref="Draw"/>: culled by its range (<paramref name="range"/>, the object distance or, for a landmark, the landmark
    /// reach, and its part distance) and the frustum, then its LOD level and batches. The range is the one <see cref="MarkInRange"/> and the
    /// streamer's scans use.
    /// </summary>
    void DrawReal(ObjectStreamer.Zone zone, ObjectStreamer.Instance inst, float range, Vector3 eye, Vector4[] frustum, WorldRenderOptions options,
        long now)
    {
        if (inst.Gpu is not { } gpu) return;
        if (!ReferenceEquals(inst.Mesh.Gpu, gpu))
        {
            Unresolve(zone, inst);
            return;
        }
        if (_casters == DepthCasters.Still && ObjectStreamer.IsAnimated(inst.Placed)) return;

        // A shadow pass keeps what the floor view hides above the viewed floor, so a lower floor stays shaded under its ceiling
        // (docs/render-objects.md "Closed interiors"): only a closed building's interior parts stay out.
        if (HiddenForPass(inst, _depthPass)) return;

        PoseAnimated(inst, gpu);
        float value = Vector3.Distance(inst.Centre, eye) - inst.Radius;
        float limit = Math.Min(range, inst.Limit);
        bool keptByBuilding = MirrorCullKeep is { } keep
            && (inst.Placed.PlacementId == keep || inst.Placed.ParentPlacementId == keep);
        if (value >= limit || !FrustumTests.SphereVisible(frustum, inst.Centre, inst.Radius) || (!keptByBuilding && MirrorCull?.Invoke(inst.Centre,
                inst.Radius) == false) || FogCull?.Hidden(inst.Centre, inst.Radius, FogVolumes.CullKind.Objects) == true)
        {
            if (value >= inst.Limit && value < range) PartLimited++;   // stopped by the game's part distance, not the object distance (benchmark)
            return;
        }
        float w = ObjectRanges.EdgeWeight(value, limit, Math.Clamp(limit * 0.1f, 50, 1500)) * AppearWeight(inst, now) * SkylinkWeight(inst, eye);
        if (w <= 0) return;
        // a far shadow cascade: no finer a level than ShadowLod.ObjectLodFloor; a farm plant always at its finest (the game's farm batch has
        // no levels)
        float lodValue = inst.Placed.FarmPlant
            ? 0
            : _shadowLodFloor > 0
                ? Math.Max(value, _shadowLodFloor)
                : value;
        inst.Mesh.LastUsed = now;
        DrawnInstances++;
        if (Motion && !_depthPass && eye == _motionEye && (inst.Placed.DoorIndex >= 0 || inst.Placed.Joints is not null || inst.Placed.Moving))
            NoteMotion(inst, gpu, lodValue);

        if (inst.TerrainMode && options.Textures)
        {
            // Selected TERRAIN-mode map features (level editor) also feed the selection mask so they show an outline.
            if (!_depthPass && _selecting.Count > 0 && inst.Materials is { } materials && SelectingKey(inst.Placed) is { } selectedTerrainKey)
            {
                var blend = gpu.Curve.Blend(lodValue * LodBias);
                if (gpu.MinLevel > 0) blend = new LodBlend(Math.Max(blend.Lower, gpu.MinLevel), Math.Max(blend.Upper, gpu.MinLevel), blend.T);
                _selectionDraws.Add(new(selectedTerrainKey, gpu, materials, blend, inst.Transform, w, value, BackCulled(inst.Placed), false,
                    inst.Centre, inst.Radius));
            }

            // The terrain shader's path: one draw each, no fading, the level the game would pick.
            int level = gpu.Curve.Select(lodValue * LodBias);
            var g = gpu.Manual[level] ?? gpu;
            int lv = gpu.Manual[level] is null ? level : 0;

            // A TERRAIN-mode feature over an interior mask: drawn with the cut (Feature_Terrain_DX11 clips against the mask,
            // docs/render-interior-cut.md).
            var into = !_depthPass && inst.Placed.Kind == PlacedKind.MapFeature && InteriorCut is { Active: true } mask && mask.Overlaps(inst.Centre,
                inst.Radius) ? _terrainMeshesCut : _terrainMeshes;
            foreach (var gp in g.Parts)
            {
                int use = lv > 0 && gp.LevelIndices is null ? 0 : lv;
                if (gp.Count[use] > 0)
                {
                    into.Add((_meshes.PlainMesh(gp, use), gp.Count[use], inst.Transform));
                    DrawnTriangles += gp.Count[use] / 3;
                }
            }
            return;
        }
        Emit(inst, gpu, value, w, lodValue);
    }

    /// <summary>
    /// The farms' shown plants, as real instances of <see cref="Draw"/>.
    /// </summary>
    void DrawFarms(float range, Vector3 eye, Vector4[] frustum, WorldRenderOptions options, long now)
    {
        foreach (var slot in Farms.Slots)
            for (int i = 0; i < slot.Instances.Count; i++)
                if (slot.Shown[i]) DrawReal(_streamer.Loose, slot.Instances[i], range, eye, frustum, options, now);
    }

    /// <summary>
    /// The moved meshes, as real instances of <see cref="Draw"/>.
    /// </summary>
    void DrawMoving(float range, Vector3 eye, Vector4[] frustum, WorldRenderOptions options, long now)
    {
        foreach (var slot in Moving.Slots)
            foreach (var inst in slot.Instances) DrawReal(_streamer.Loose, inst, range, eye, frustum, options, now);
    }

    /// <summary>
    /// Adds an instance at its LOD level (<see cref="AddLevels"/>).
    /// </summary>
    void Emit(ObjectStreamer.Instance inst, GpuObjectMesh gpu, float value, float weight) => Emit(inst, gpu, value, weight, value);

    /// <summary>
    /// <paramref name="lodValue"/> picks the levels (at least <paramref name="value"/>, the distance, in a far shadow cascade).
    /// </summary>
    void Emit(ObjectStreamer.Instance inst, GpuObjectMesh gpu, float value, float weight, float lodValue)
    {
        var blend = gpu.Curve.Blend(lodValue * LodBias);

        // A mesh held without its finest levels (made for farther users, see ObjectMeshCache.Retarget) draws its finest instead, until it is remade.
        if (gpu.MinLevel > 0 && blend.Lower < gpu.MinLevel) _coarseDraws++;
        if (gpu.MinLevel > 0) blend = new LodBlend(Math.Max(blend.Lower, gpu.MinLevel), Math.Max(blend.Upper, gpu.MinLevel), blend.T);
        var m = inst.Transform;

        // Spare instance-matrix component: room GI gain without splitting shared furniture batches (1), plus 2 when its building's lights are off,
        // which darkens its EMISSIVE materials (BuildingLodShaders).
        // Plus a half for the own shell of a building whose inside is viewed (ViewedShell): its walls turned to the street are no room's
        // pixels (BuildingLodShaders atmoStreet); three quarters when that shell holds the rooms, whose floors face up.
        m.M34 = (IndoorFurniture(inst) ? 1 : 0)
            + (!_depthPass && EmissiveDark is { } dark && dark(inst.Placed.ParentPlacementId ?? inst.Placed.PlacementId) ? 2 : 0)
            + (_depthPass || !ViewedShell(inst.Placed) ? 0
                : ShellHoldsRooms(inst, gpu) ? 0.75f
                : 0.5f);

        // Another spare component, M44: 1, or for a construction site BuildingLodShaders.ScaffoldBase + its look's f, or a negative packed tint
        // (FarmPlants.PackTint). A site's M34 also carries its part's mesh top and the scaffold tiling (BuildingLodShaders.PackSite).
        bool site = false;
        bool highlight = HighlightSigns && !_depthPass && !inst.Stand && inst.Placed.Owner.GetBool("is sign");
        if (_construction is { Count: > 0 } && !inst.Stand && _construction.TryGetValue(inst.Placed.ParentPlacementId ?? inst.Placed.PlacementId,
                out float built))
        {
            m.M44 = BuildingLodShaders.ScaffoldBase + Math.Clamp(built, 0f, 1f);
            m.M34 += BuildingLodShaders.PackSite(gpu.Top, inst.Placed.Owner.GetFloat("scaffolding tex scale"));
            site = true;
        }
        else if (inst.Tint < 0) m.M44 = inst.Tint;

        // A viewed shell's part carries its mesh top as a site does (BuildingLodShaders vTopGap: the top of a wall the view cuts).
        if (!site && !_depthPass && ViewedShell(inst.Placed)) m.M34 += BuildingLodShaders.PackSite(gpu.Top, 1);

        // A map feature (CLIP_INTERIOR, docs/render-interior-cut.md) over a building's interior mask takes the cut, and so does another building's
        // part over the mask of a building in the interior view (CutsIntoViewed); the rest keep the programs without it. In a shadow pass such a part
        // casts nothing inside the viewed buildings' hulls (ShadowCut).
        bool cut = _depthPass
            ? _shadowCuts.Count > 0 && CutsShadow(inst)
            : InteriorCut is { Active: true } mask
                && (inst.Placed.Kind == PlacedKind.MapFeature ? mask.Overlaps(inst.Centre, inst.Radius) : CutsIntoViewed(inst, mask));
        if (_selecting.Count > 0 && SelectingKey(inst.Placed) is { } selectedKey)
        {
            _selectionDraws.Add(new(selectedKey, gpu, inst.Materials!, blend, WholeSite(m, site), weight, value, BackCulled(inst.Placed), site,
                    inst.Centre, inst.Radius));
        }
        AddLevels(gpu, inst.Materials!, blend, m, weight, value, BackCulled(inst.Placed), site, highlight, cut);
    }

    /// <summary>
    /// Whether a placement's back faces are culled: a building part's and an interior part's, in colour and in the shadow passes as the game does
    /// (docs/render-objects.md "Back faces"; a double-sided material is drawn both sides, and <see cref="CastersBothSides"/> draws the casters
    /// both sides).
    /// </summary>
    bool BackCulled(PlacedMesh p) => p.Interior || p.Kind == PlacedKind.BuildingPart;

    /// <summary>
    /// Adds an instance at its LOD level: two batches while blending levels, the upper level taking [0, t·w) of the dither range and the lower [t·w,
    /// w).
    /// </summary>
    void AddLevels(GpuObjectMesh gpu, ObjectMaterialSet materials, LodBlend blend, Matrix4x4 m, float weight, float near, bool backCull, bool site,
        bool highlight = false, bool cut = false, int ghost = 0)
    {
        if (!blend.IsBlending)
        {
            Add(gpu, materials, blend.Lower, m, 0, weight >= 0.999f ? 2 : weight, near, backCull, site, highlight: highlight, cut: cut, ghost: ghost);
            return;
        }
        Add(gpu, materials, blend.Upper, m, 0, blend.T * weight, near, backCull, site, highlight: highlight, cut: cut, ghost: ghost);
        Add(gpu, materials, blend.Lower, m, blend.T * weight, weight, near, backCull, site, highlight: highlight, cut: cut, ghost: ghost);
    }

    /// <summary>
    /// Adds an instance's matrix to its batch at a LOD level (a manual level's own mesh, at level 0), its dither range [<paramref name="lo"/>,
    /// <paramref name="hi"/>) in M14/M24 (lo 0 and hi 2: fully visible).
    /// </summary>
    void Add(GpuObjectMesh gpu, ObjectMaterialSet materials, int level, Matrix4x4 m, float lo, float hi, float near, bool backCull = false,
        bool site = false, int ghost = 0, bool highlight = false, bool cut = false)
    {
        var manual = gpu.Manual[level];

        // Fully visible: lo 0 and hi 2 (the shader keeps everything when hi >= 1 and lo is 0). With the early depth test off every batch is "fading":
        // the old merging. A construction site discards the fragments above its clip plane, so it needs the program with a discard as well.
        bool fading = !EarlyDepth.Enabled || lo > 0 || hi < 1 || site;
        var batch = BatchFor(manual ?? gpu, materials, manual is null ? level : 0,
            (fading ? BatchKind.Fading : BatchKind.Solid) | (backCull ? BatchKind.BackCull : 0) | ghost | (highlight ? BatchKind.Highlight : 0)
            | (cut ? BatchKind.Cut : 0));
        batch.Manual = manual is not null;
        if (batch.Count == 0)
        {
            _active.Add(batch);
            batch.Near = near;
        }
        else if (near < batch.Near) batch.Near = near;
        m.M14 = lo;
        m.M24 = hi;
        batch.Add(m);
    }

    /// <summary>
    /// The batch for (mesh, materials, level, kind flags), made on first use with the flags decoded into its fields.
    /// </summary>
    Batch BatchFor(GpuObjectMesh gpu, ObjectMaterialSet materials, int level, int kind)
    {
        var key = (gpu, materials, level, kind);
        if (!_batchMap.TryGetValue(key, out var batch))
        {
            _batchMap[key] = batch = new Batch
            {
                Mesh = gpu,
                Materials = materials,
                Level = level,
                Town = kind == BatchKind.Town,
                Fading = (kind & ~(BatchKind.BackCull | BatchKind.Ghost | BatchKind.GhostBad | BatchKind.GhostQueued
                    | BatchKind.GhostMarker | BatchKind.Highlight | BatchKind.Cut)) != BatchKind.Solid,
                BackCull = (kind & BatchKind.BackCull) != 0,
                Highlight = (kind & BatchKind.Highlight) != 0,
                Cut = (kind & BatchKind.Cut) != 0,
                Ghost = (kind & BatchKind.GhostMarker) != 0 ? 4 : (kind & BatchKind.GhostQueued) != 0 ? 3
                    : (kind & BatchKind.GhostBad) != 0 ? 2 : (kind & BatchKind.Ghost) != 0 ? 1 : 0
            };
        }
        return batch;
    }

    /// <summary>
    /// One batch of instances: the same (mesh, materials, LOD level), drawn with one call per part.
    /// </summary>
    sealed class Batch
    {
        /// <summary>
        /// The mesh drawn: a manual LOD level's own mesh when the level is manual.
        /// </summary>
        public required GpuObjectMesh Mesh;

        /// <summary>
        /// One material per part of <see cref="Mesh"/>.
        /// </summary>
        public required ObjectMaterialSet Materials;

        /// <summary>
        /// The LOD level drawn (0 for a manual level's own mesh).
        /// </summary>
        public required int Level;

        /// <summary>
        /// A distant town's batch (<see cref="BatchKind.Town"/>): the fade comes per vertex.
        /// </summary>
        public required bool Town;

        /// <summary>
        /// Back faces culled: the instances are building parts (docs/render-objects.md "Back faces"; the game culls every building part but a
        /// FOLIAGE material, so a room's ceiling vanishes seen from above).
        /// </summary>
        public bool BackCull;

        /// <summary>
        /// The placement ghost: 0 not, 1 valid (green), 2 invalid (red), 3 queued (blue), 4 usage node marker (always flat green).
        /// </summary>
        public int Ghost;

        /// <summary>
        /// Drawn plain yellow: a sign's part while <see cref="HighlightSigns"/>.
        /// </summary>
        public bool Highlight;

        /// <summary>
        /// The level is a manual LOD level's own mesh (the LOD debug colours it magenta).
        /// </summary>
        public bool Manual;

        /// <summary>
        /// Some instance is mid cross-fade (or a town's per-vertex fade): its draws need the program with the dither <c>discard</c>.
        /// </summary>
        public bool Fading;

        /// <summary>
        /// Map features overlapping an interior mask (<see cref="InteriorCut"/>): drawn with the cut (the full program, push <c>fadeMode</c> bit 2),
        /// never solid.
        /// </summary>
        public bool Cut;

        /// <summary>
        /// The instances' matrices (M14/M24 the dither range, M34 and M44 spare data, see
        /// <see cref="Emit(ObjectStreamer.Instance, GpuObjectMesh, float, float, float)"/>), the first <see cref="Count"/> used; grows by doubling.
        /// </summary>
        public Matrix4x4[] Data = new Matrix4x4[16];

        /// <summary>
        /// The instances in <see cref="Data"/> this pass, and where the batch's matrices start in the frame's instance
        /// constants (<see cref="UploadInstances"/>).
        /// </summary>
        public int Count, Offset;

        /// <summary>
        /// The nearest instance's distance (to its bounds' edge) this frame: batches are drawn nearest first.
        /// </summary>
        public float Near;

        /// <summary>
        /// Appends an instance's matrix, doubling <see cref="Data"/> when full.
        /// </summary>
        public void Add(in Matrix4x4 m)
        {
            if (Count == Data.Length) Array.Resize(ref Data, Count * 2);
            Data[Count++] = m;
        }
    }

    /// <summary>
    /// What a batch's instances share besides mesh, materials and level: all fully visible (their draws can use the programs without a
    /// <c>discard</c>, see <see cref="EarlyDepth"/>), some dithered by the LOD cross-fade, or a distant town (the fade comes per vertex).
    /// </summary>
    static class BatchKind
    {
        /// <summary>
        /// The batch kinds: all fully visible, some dithered by the LOD cross-fade, a distant town.
        /// </summary>
        public const int Solid = 0, Fading = 1, Town = 2;

        /// <summary>
        /// A flag on Solid or Fading: <see cref="Batch.BackCull"/>.
        /// </summary>
        public const int BackCull = 4;

        /// <summary>
        /// Flags: the placement ghost, valid, invalid, queued or usage-node marker (<see cref="Batch.Ghost"/>).
        /// </summary>
        public const int Ghost = 8, GhostBad = 16, GhostQueued = 32, GhostMarker = 256;

        /// <summary>
        /// A flag: <see cref="Batch.Highlight"/>.
        /// </summary>
        public const int Highlight = 64;

        /// <summary>
        /// A flag: <see cref="Batch.Cut"/>.
        /// </summary>
        public const int Cut = 128;
    }

    #endregion

    #region Interior cut

    /// <summary>
    /// The viewed buildings' hulls a shadow pass cuts (<see cref="ShadowCut"/>).
    /// </summary>
    readonly List<InteriorVolume> _shadowCuts = [];

    /// <summary>
    /// The shadow cut's hulls for the depth program's view block, made by <see cref="ShadowCut"/> at each depth pass's start.
    /// </summary>
    ViewConstants _cutConstants;

    /// <summary>
    /// Leave out other buildings' parts inside a building in the interior view (Fixes settings, on by default; docs/render-interior-cut.md "Meitou"):
    /// the Hub's town wall runs into the Shinobi Thieves tower (issue #111). Not the parts of a building with a drawn mask (the viewed one's own
    /// floors and interior), nor doors, layout objects or buildings placed inside another.
    /// </summary>
    public bool CutIntoViewed { get; set; } = true;

    /// <summary>
    /// Meitou (Fixes settings, <c>Rain in open buildings</c>): full-size camera-box <c>CLIP_INTERIOR</c> particles (rain and ash flakes) are also
    /// cut in front of a building in the interior view, over its mask (docs/render-interior-cut.md); off, only inside it, as the game does.
    /// </summary>
    public bool CutRainOverViewed { get; set; } = true;

    /// <summary>
    /// Meitou (Fixes settings, <c>Ground in buried ruins</c>): the mask of a building that holds its own ground
    /// (<see cref="InteriorVolume.MaskHoldsGround"/>) is not used, so nothing is cut in it and a move pick stops on its terrain
    /// (docs/render-interior-cut.md "Interior terrain"); off, it cuts as the game's does.
    /// </summary>
    public bool KeepHeldGround { get; set; } = true;

    /// <summary>
    /// The interior masks last drawn (the main view's), whose owners a shadow pass leaves uncut as the colour pass does.
    /// </summary>
    internal InteriorMaskRenderer? Masks { get; set; }

    /// <summary>
    /// Whether a building part takes the cut over the mask of a building in the interior view (<see cref="CutIntoViewed"/>): it overlaps one of those
    /// masks, its own building drew none and it is no interior furniture.
    /// </summary>
    bool CutsIntoViewed(ObjectStreamer.Instance inst, InteriorMaskRenderer mask) =>
        CutIntoViewed && InteriorView.Count > 0 && Cuttable(inst) && mask.Overlaps(inst.Centre, inst.Radius, InteriorView)
        && !mask.Drew(inst.Placed.PlacementId) && !InteriorFurniture(inst);

    /// <summary>
    /// A building of its own with <c>is interior furniture</c>: made to stand in a building, so the cut, which keeps neighbours' walls out of a viewed
    /// building, leaves it drawn. Tested last, after the bounds, as it reads the record. Level-editor furniture in a house has no parent and was cut
    /// away with its room in view (docs/render-interior-cut.md, #1964).
    /// </summary>
    static bool InteriorFurniture(ObjectStreamer.Instance inst) => inst.Placed.Owner.GetBool("is interior furniture");

    /// <summary>
    /// A part the cut may leave out: a building's own part, not a door, layout object, contained building or distant stand-in.
    /// </summary>
    bool Cuttable(ObjectStreamer.Instance inst) =>
        !inst.Stand && inst.Placed is { Kind: PlacedKind.BuildingPart, DoorIndex: < 0, ParentPlacementId: null, Contained: false };

    /// <summary>
    /// Whether a building part casts nothing inside the viewed buildings' hulls in a shadow pass: cuttable, not itself viewed or drawn with a mask,
    /// its bounds reach a hull and it is no interior furniture.
    /// </summary>
    bool CutsShadow(ObjectStreamer.Instance inst)
    {
        if (!Cuttable(inst) || InteriorView.ContainsKey(inst.Placed.PlacementId) || Masks?.Drew(inst.Placed.PlacementId) == true) return false;
        foreach (var v in _shadowCuts)
            if (v.Distance(inst.Centre) <= inst.Radius) return !InteriorFurniture(inst);
        return false;
    }

    /// <summary>
    /// The shadow side of <see cref="CutIntoViewed"/>: the hulls (convex footprint, height range) of the buildings in the interior view, into
    /// <paramref name="view"/> for the depth program, up to 4 buildings and 32 edges in all; a hull that does not fit is left uncut.
    /// </summary>
    void ShadowCut(ref ViewConstants view)
    {
        _shadowCuts.Clear();
        view.CutVolumes = 0;
        if (!CutIntoViewed || InteriorView.Count == 0) return;
        int planes = 0;
        foreach (var id in InteriorView.Keys)
        {
            if (_shadowCuts.Count == 4) break;
            if (InteriorFor(id) is not { Footprint: { Length: >= 3 } f } v || planes + f.Length > 32) continue;
            view.CutRanges[_shadowCuts.Count] = new Vector4(planes, f.Length, v.YMin, v.YMax);
            for (int i = 0; i < f.Length; i++)
            {
                var e = f[(i + 1) % f.Length] - f[i];
                // counter-clockwise: inside on the left
                var n = e.LengthSquared() > 1e-8f ? Vector2.Normalize(new Vector2(-e.Y, e.X)) : Vector2.Zero;
                view.CutPlanes[planes++] = new Vector4(n, Vector2.Dot(n, f[i]), 0);
            }
            _shadowCuts.Add(v);
        }
        view.CutVolumes = (uint)_shadowCuts.Count;
    }

    #endregion

    #region Native recording

    // docs/renderer-native.md 3.3 and 7.5, step O: native-model programs (BuildingLodShaders' native variants: the same maths, the values in
    // FrameConstants / ViewConstants / push constants, the textures by bindless index), recorded into the pass VkGl has open
    // (BeginNativeInPass). Draw is split into Prepare (cull, levels, batches, then PrepareDraws: the texture keys through WorldTexture.Key,
    // which can start a reload, and the draw list) and Record (the list into one native segment: the sets and dynamic state once, per draw a
    // push of the changed bytes and the part's own buffers). Since phase 8 stage 1 the meshes and textures are native (ObjectMeshCache,
    // WorldTextureCache): the vertex layout is made once per part, the bindless index kept on the texture per LOD bias. Nothing but commands in
    // the loop, no hidden allocation.

    /// <summary>
    /// The bytes per instance in the frame's constants: one 4x4 float matrix.
    /// </summary>
    const int InstanceStride = 64;

    /// <summary>
    /// The first location the per-instance rows (the batch matrices) take; the mesh's own inputs are below it.
    /// </summary>
    const int RowLocation = BuildingLodShaders.InstanceLocation;

    /// <summary>
    /// This call's batch matrices in the frame's constants (a batch at its <see cref="Batch.Offset"/>; the draws reach it by firstInstance).
    /// </summary>
    Transient _instances;

    /// <summary>
    /// The draw list <see cref="PrepareDraws"/> makes (grows by doubling).
    /// </summary>
    ObjDraw[] _draws = new ObjDraw[256];

    /// <summary>
    /// The draws in <see cref="_draws"/> this pass.
    /// </summary>
    int _drawCount;

    /// <summary>
    /// The segment ids by (segment kind, pipeline state).
    /// </summary>
    readonly Dictionary<(int Kind, SegmentPipeline State), int> _segmentByState = [];

    /// <summary>
    /// The last state per segment kind (0 colour, 1 depth, 2 colour wireframe, 3 depth wireframe, 4 solid colour, 5 see-through, 6-8 feedback,
    /// 9-12 no-blend and no-blend feedback), for the quick compare.
    /// </summary>
    readonly SegmentPipeline[] _lastSegment = new SegmentPipeline[14];

    /// <summary>
    /// The id of <see cref="_lastSegment"/> per kind (0: none yet).
    /// </summary>
    readonly int[] _segmentIds = new int[14];

    /// <summary>
    /// The segment ids handed out so far.
    /// </summary>
    int _segmentCount;

    /// <summary>
    /// The segment's LOD bias (the upscaler's, <see cref="IGpuContext.LodBias"/>) and GL's stand-in for a texture not resident.
    /// </summary>
    float _textureBias;

    /// <summary>
    /// The stand-in's bindless index (<see cref="IGpuContext.StandIn2D"/>) in this segment.
    /// </summary>
    uint _textureStandIn;

    /// <summary>
    /// Scratch for the reorder of <see cref="SolidDrawsFirst"/>, as long as <see cref="_draws"/> when used.
    /// </summary>
    ObjDraw[] _drawScratch = [];

    /// <summary>
    /// The pooled segment jobs; a job returns itself once recorded.
    /// </summary>
    readonly JobPool<DrawJob> _drawJobs = new();

    /// <summary>
    /// On by default (the <c>solid-first</c> A/B turns it off): see <see cref="SolidDrawsFirst"/>.
    /// </summary>
    public static bool SolidFirst { get; set; } = true;

    /// <summary>
    /// The batches' parts as draws, in order, with the texture keys (reading a key counts as use: here, not in Record).
    /// </summary>
    void PrepareDraws(WorldRenderOptions options, bool wire)
    {
        _drawCount = 0;
        foreach (var b in _active)
        {
            int fade = b.Town ? 1 : 0;
            for (int i = 0; i < b.Mesh.Parts.Count; i++)
            {
                var gp = b.Mesh.Parts[i];
                if (gp.Count[b.Level] == 0) continue;
                if (_drawCount == _draws.Length) Array.Resize(ref _draws, _drawCount * 2);
                ref var d = ref _draws[_drawCount++];
                d = default;
                d.Part = gp;
                d.Level = b.Level;
                d.FirstInstance = (uint)b.Offset;
                d.Instances = (uint)b.Count;
                d.Push.TriplanarScale = 1f / 5000;
                d.Push.FadeMode = fade | (b.Cut ? 2 : 0);
                if (wire || _debugLevels == 1)
                {
                    d.Push.Spare |= 64u;
                    d.Push.FlatColour = LevelColour(b.Level, b.Manual, ReferenceEquals(b.Materials, _distantMaterial));
                }
                else
                {
                    var pm = b.Materials.Parts[Math.Min(i, b.Materials.Parts.Length - 1)];
                    Material(ref d, gp, pm, options, untextured: b.Ghost == 4);

                    // The placement ghost: usage-node markers (4) always use the flat green tint (no surface texture); Faithful mode tints via positive
                    // RGB; Meitou mode uses negative-x sentinel modes for normal colours + white sheen.
                    if (b.Ghost != 0)
                    {
                        d.Push.FlatColour = b.Ghost == 4 ? new Vector3(0.35f, 1f, 0.45f)
                            : MeitouGhosts
                                ? b.Ghost == 1 ? new Vector3(-1f, 0f, 0f) : b.Ghost == 2 ? new Vector3(-2f, 0f, 0f) : new Vector3(-3f, 0f, 0f)
                                : b.Ghost == 1 ? new Vector3(0.35f, 1f, 0.45f) : b.Ghost == 2 ? new Vector3(1f, 0.3f, 0.25f) : new Vector3(0.5f, 0.7f, 1f);
                    }
                    if (b.Highlight) d.Push.FlatColour = new Vector3(1f, 1f, 0f);
                    bool groundBand = Frame.GroundBandShaders.Enabled && !_depthPass && !InReflection && !b.Town && b.Ghost == 0 && !b.Highlight;
                    if (groundBand && pm.GroundBlend && b.Near < 3600f)
                    {
                        float sx = b.Count > 0 ? new Vector3(b.Data[0].M11, b.Data[0].M12, b.Data[0].M13).Length() : 1f;
                        float maxBand = b.BackCull ? Frame.GroundBandShaders.Height : Frame.GroundBandShaders.RockHeight;
                        int band = GroundBlendBandCode(b.Mesh, sx, maxBand);
                        if (band > 0) d.Push.FadeMode |= 4 | (band << 8);   // a low object (a bedroll) takes none
                    }

                    // A part whose diffuse map is not resident yet is drawn plain grey (pop-in the benchmark counts).
                    if (!_depthPass && options.Textures && b.Ghost != 4 && d.Diffuse == 0 && pm.WantsDiffuse) _untexturedDraws++;
                    bool dithered = d.Push.AlphaSource == (int)AlphaSource.Opacity;
                    d.TwoSided = pm.Material is { DoubleSided: true };
                    d.Solid = !_depthPass && !b.Fading && !b.Cut && d.Push.AlphaThreshold == 0f && !dithered;
                    d.BackCull = b.BackCull && pm.Material is not { DoubleSided: true } && !(_depthPass && CastersBothSides);
                }
                DrawCalls++;
                DrawnTriangles += (long)gp.Count[b.Level] / 3 * b.Count;
            }
        }
        if (SolidFirst && !_depthPass && !wire) SolidDrawsFirst();
    }

    /// <summary>
    /// Encodes the per-mesh terrain-object blend band height (1/16-unit steps) from the scaled local bounds
    /// (<see cref="GroundBlendBandCode(Vector3, float)"/>).
    /// </summary>
    static int GroundBlendBandCode(GpuObjectMesh mesh, float scale, float maxHeight) =>
        GroundBlendBandCode((mesh.Max - mesh.Min) * MathF.Max(scale, 0.1f), maxHeight);

    /// <summary>
    /// Encodes the terrain-object blend band height (1/16-unit steps, 0 for none) from scaled world extents:
    /// <see cref="Frame.GroundBandShaders.BandHeight"/> of the height and the middle of the three extents capped at <paramref name="maxHeight"/>,
    /// so walls and boulders keep proportional drifts while thin posts, rails and small props stay subtle.
    /// </summary>
    internal static int GroundBlendBandCode(Vector3 ext, float maxHeight = Frame.GroundBandShaders.Height)
    {
        if (!(ext.Y > 0.01f)) return Math.Clamp((int)MathF.Round(maxHeight * 16f), 0, 255);

        float middle = MathF.Max(MathF.Min(ext.X, ext.Y), MathF.Min(MathF.Max(ext.X, ext.Y), ext.Z));
        float band = Frame.GroundBandShaders.BandHeight(ext.Y, middle, maxHeight);
        return Math.Clamp((int)MathF.Round(band * 16f), 0, 255);
    }

    /// <summary>
    /// The solid draws (early depth test) ahead of the dithered and cut-out ones, each group still nearest first: what they write to the depth
    /// buffer is there for the coarse depth test of the others, whose fragments are shaded before the exact test.
    /// </summary>
    void SolidDrawsFirst()
    {
        if (_drawScratch.Length < _drawCount) _drawScratch = new ObjDraw[_draws.Length];
        int solid = 0;
        for (int i = 0; i < _drawCount; i++) if (_draws[i].Solid) solid++;
        if (solid == 0 || solid == _drawCount) return;
        int s = 0, o = solid;
        for (int i = 0; i < _drawCount; i++) _drawScratch[_draws[i].Solid ? s++ : o++] = _draws[i];
        Array.Copy(_drawScratch, _draws, _drawCount);
    }

    /// <summary>
    /// A part's material into a draw: the texture keys the options and the part's vertex streams allow, and the push block's material fields.
    /// Set <paramref name="untextured"/> for usage-node markers so their placeholder missing-texture diffuse is ignored.
    /// </summary>
    static void Material(ref ObjDraw d, GpuObjectPart gp, ObjectPartMaterial pm, WorldRenderOptions options, bool untextured = false)
    {
        var m = pm.Material;
        uint diffuse = pm.Diffuse;
        bool textured = !untextured && options.Textures && diffuse != 0;
        uint normalId = textured ? pm.Normal : 0;
        bool normal = options.NormalMaps && textured && normalId != 0 && gp.HasTangents;
        uint diffuse2 = textured ? pm.Diffuse2 : 0;
        var alpha = m?.Alpha ?? AlphaSource.None;

        // A see-through item: its opacity map is in the second diffuse slot (MakeMaterials); drawn solid until that map is resident, and a glass
        // bottle's own (GlassBottles) with the glass switch off.
        bool seeThrough = alpha == AlphaSource.Opacity && textured && diffuse2 != 0 && (GlassBottles.Enabled || m?.BuiltInGlass != true);
        bool dual = textured && diffuse2 != 0 && gp.HasColours && alpha != AlphaSource.Opacity;

        d.Diffuse = textured ? diffuse : 0;
        d.Normal = normalId;
        d.Diffuse2 = dual || seeThrough ? diffuse2 : 0;
        d.Normal2 = dual ? pm.Normal2 : 0;
        d.Metal = textured ? pm.Metal : 0;
        d.Metal2 = dual ? pm.Metal2 : 0;
        d.EmissiveTex = textured ? pm.EmissiveTex : 0;

        bool noCutMap = alpha == AlphaSource.NormalAlpha && normalId == 0 || alpha == AlphaSource.Opacity && !seeThrough;
        if (!textured || noCutMap) alpha = AlphaSource.None;

        MaterialChannels(ref d, m, textured, dual, normal, alpha);
        ref var pc = ref d.Push;
        pc.NormalSwizzled = pm.Swizzled ? 1u : 0u;
        pc.HasDiffuse = textured ? 1u : 0u;
        pc.HasDual = dual ? 1u : 0u;
        pc.Triplanar = textured && (m?.Triplanar ?? false) ? 1u : 0u;
        pc.Tile = m?.Tile ?? Vector2.One;
        pc.Tint = m?.Tint ?? Vector3.One;
        pc.UseVertexColour = gp.HasColours && (m?.VertexColours ?? false) ? 1u : 0u;
        pc.Specular = textured ? m?.SpecularMult ?? 1 : 0.3f;

        uint emissiveMultBits = PbrMaterialMode.PackEmissiveMult8(m?.EmissiveMult ?? PbrMaterialMode.DefaultRgbEmissiveMult) << 24;
        pc.Spare = emissiveMultBits | (pm.Dust ? MeshSurface.Dust : 0u) | (m?.Foliage ?? false ? MeshSurface.Foliage : 0u)
            | (m?.Dust ?? false ? MeshSurface.TriplanarDust : 0u)
            | (textured && MetalTextures.Enabled && MetalTextures.Holds(m?.Diffuse) ? MeshSurface.MetalByTexture : 0u)
            | (seeThrough && m!.BuiltInGlass ? MeshSurface.Glass : 0u);
    }

    /// <summary>
    /// Each layer's PBR selectors ride above a channel byte in the existing push block. A missing second descriptor inherits the first.
    /// </summary>
    static void MaterialChannels(ref ObjDraw d, SurfaceMaterial? m, bool textured, bool dual, bool normal, AlphaSource alpha)
    {
        var first = textured ? m?.PbrChannels ?? PbrChannels.None : PbrChannels.None;
        var second = dual ? m?.PbrChannels2 ?? first : PbrChannels.None;
        bool pbr = first.IsPbr || second.IsPbr;
        int grey = textured ? Math.Clamp(m?.GreyChannel ?? -1, -1, 3) : -1;

        // Cut-outs and the legacy EMISSIVE fallback use normal alpha even without tangents or normal-map lighting.
        bool emissive = textured && (pbr || d.Normal != 0) && (m?.Emissive ?? false);
        bool normalEmission = emissive && d.Normal != 0 && d.EmissiveTex == 0 && !first.HasMaskEmissive;

        ref var pc = ref d.Push;
        pc.HasNormal = normal || alpha == AlphaSource.NormalAlpha || normalEmission ? 1u : 0u;
        pc.Emissive = emissive ? 1u : 0u;
        pc.AlphaSource = (int)alpha;
        pc.AlphaThreshold = alpha is AlphaSource.None or AlphaSource.Opacity ? 0f : m!.AlphaThreshold;
        pc.AlphaChannel = Math.Clamp(m?.AlphaChannel ?? 3, 0, 3) | (int)(first.Packed << 8);
        pc.GreyChannel = (grey & 0xFF) | (int)(second.Packed << 8);
        pc.FadeMode |= (pbr ? 8 : 0) | (m?.FlipNormalGreen ?? false ? 32 : 0);
    }

    /// <summary>
    /// The LOD debug colour (MEITOU_LOD_DEBUG): green level 0, yellow 1, orange 2, red 3, magenta a manual level, blue a distant stand-in.
    /// </summary>
    static Vector3 LevelColour(int level, bool manual, bool stand) =>
        stand ? new Vector3(0.2f, 0.6f, 1f) : manual ? new Vector3(0.9f, 0.2f, 0.9f) : level switch
        {
            0 => new Vector3(0.1f, 0.85f, 0.2f),
            1 => new Vector3(0.95f, 0.9f, 0.1f),
            2 => new Vector3(0.95f, 0.5f, 0.1f),
            _ => new Vector3(0.95f, 0.15f, 0.1f),
        };

    /// <summary>
    /// The draw list in one native segment of VkGl's open pass (colour or depth, solid or wireframe).
    /// </summary>
    void RecordDraws(ReflectedProgram prog, bool wire, in ViewConstants view, Vector4 fadeRange)
    {
        if (_drawCount == 0) return;
        string label = _depthPass ? "objects depth" : wire ? "objects wire" : "objects";
        bool fbActive = !_depthPass && !wire && !InReflection && _feedback is { ActiveThisFrame: true };
        if (fbActive) prog = ColourProg(feedback: true);
        int kind = fbActive ? 6 : (_depthPass ? 1 : 0) + (wire ? 2 : 0);

        // Prepare (wave 4, docs/renderer-native.md 6.2): the pass state, the sets, and per draw everything resolved (pipeline, buffers, the push
        // block with its bindless indices), into a job that only records.
        var targets = Gpu.CurrentTargets();

        // The objects are drawn double-sided (the GL version turned the cull face off); the wireframe as lines pulled forward
        // (GL's PolygonMode LINE with POLYGON_OFFSET_LINE and PolygonOffset(-1, -1), toward the viewer in the scene's depth convention).
        var state = Gpu.CurrentState() with { Cull = CullMode.None };
        if (wire)
        {
            var (biasConstant, biasSlope) = DepthConvention.TowardViewer(1);
            state = state with { Polygon = PolygonKind.Line, BiasEnable = true, BiasConstant = biasConstant, BiasSlope = biasSlope };
        }
        int segment = SegmentId(kind, prog.P, targets, state);

        // The fully visible draws of a colour pass use the program without a discard (own segment, own pipelines per part). Every colour draw uses
        // the NO_GROUND_BLEND variant: the ground band's code held the whole part at its register pressure (+0.68 ms at the Hub, RTX 3060 Laptop at
        // 1080p, with no band pixel), so the band is drawn after in a pass of its own (PrepareBand).
        bool colourPass = !_depthPass && !wire;
        var solidProg = SolidProg(fbActive);
        int solidSegment = colourPass ? SegmentId(fbActive ? 7 : 4, solidProg.P, targets, state) : 0;
        var noBlendProg = colourPass ? ColourProg(fbActive, groundBlend: false) : null;
        int noBlendSegment = colourPass ? SegmentId(fbActive ? 11 : 9, noBlendProg!.P, targets, state) : 0;
        var solidNoBlendProg = colourPass ? SolidProg(fbActive, groundBlend: false) : null;
        int solidNoBlendSegment = colourPass ? SegmentId(fbActive ? 12 : 10, solidNoBlendProg!.P, targets, state) : 0;
        var job = _drawJobs.Rent();
        (job.Owner, job.Targets, job.State, job.Program, job.Count) = (this, targets, state, prog.P, 0);
        job.FeedbackSet = fbActive ? _feedback!.Set : default;
        job.Frame = _nativeFrame.Prepare(in view);
        for (int a = 0; a < 4; a++) job.Rows[a] = new GpuBufferBinding(_instances.Handle, _instances.Offset + (ulong)(16 * a));
        NewTextureSegment();
        if (job.Draws.Length < _drawCount) job.Draws = new DrawJob.Draw[Math.Max(_drawCount, job.Draws.Length * 2)];
        var list = _draws;
        for (int i = 0; i < _drawCount; i++)
        {
            ref var d = ref list[i];
            ref var pc = ref d.Push;
            pc.FadeRange = fadeRange;
            pc.Diffuse = Texture(d.Diffuse);
            pc.Normal = Texture(d.Normal);
            pc.Diffuse2 = Texture(d.Diffuse2);
            pc.Normal2 = Texture(d.Normal2);
            pc.MetalMap = PackMetalMaps(d.Metal, d.Metal2);
            pc.FadeMode = (pc.FadeMode & 0xFFFF) | (d.EmissiveTex == 0 ? 0 : (int)(((Texture(d.EmissiveTex) + 1u) & 0xFFFFu) << 16));
            pc.Spare = (pc.Spare & 0xFF0000FFu) | (_scaffoldGrid is { Key: not 0 } grid ? ((Texture(grid.Key) + 1u) & 0xFFFFu) << 8 : 0u);
            var part = d.Part;
            bool solid = d.Solid && solidSegment != 0;
            bool noBlend = colourPass;
            ref var n = ref (_depthPass ? ref part.DepthNative
                : ref (noBlend ? ref (solid ? ref part.ColourSolidNoBlendNative : ref part.ColourNoBlendNative)
                    : ref (solid ? ref part.ColourSolidNative : ref part.ColourNative)));
            var drawProg = noBlend ? (solid ? solidNoBlendProg! : noBlendProg!) : (solid ? solidProg : prog);
            int drawSegment = noBlend ? (solid ? solidNoBlendSegment : noBlendSegment) : (solid ? solidSegment : segment);
            Current(ref n, part, drawProg);
            job.Draws[i] = new DrawJob.Draw
            {
                Pipeline = n.SegA == drawSegment ? n.PipeA!.Value : PipelineFor(ref n, drawProg, drawSegment, state, targets.Formats, label),
                Vertices = n.Vertices,
                Elements = new GpuBufferBinding(n.Elements.Buffer, n.Elements.Offset + (ulong)part.Offset[d.Level] * 4),
                Push = pc,
                IndexCount = (uint)part.Count[d.Level],
                Instances = d.Instances,
                FirstInstance = d.FirstInstance,
                Cull = d.BackCull ? CullMode.Back : state.Cull,
            };
        }
        job.Count = _drawCount;

        // Prepare the band job before submitting the main job: Gpu.Record releases the job (synchronously on Metal, on a worker on Vulkan).
        DrawJob? band = colourPass ? PrepareBand(job, targets, state) : null;
        Gpu.Record(label, job);
        if (band is not null) Gpu.Record("objects band", band);
    }

    /// <summary>
    /// Prepares the ground band pass job (docs/render-objects.md "Terrain-object blend"): the colour draws whose parts take the band (push
    /// <c>fadeMode</c> bit 4) drawn again with <see cref="BuildingLodShaders.BandNative"/>, depth EQUAL without writing it, over what
    /// <paramref name="main"/> draws. Returns null when no draw takes the band.
    /// </summary>
    DrawJob? PrepareBand(DrawJob main, PassTargets targets, DrawState state)
    {
        LightingMode mode = _colourFaulted ? LightingMode.Lean : LeanLighting.Mode;
        if (!_bandVariants.TryGetValue(mode, out var bandProg)) _bandVariants[mode] = bandProg = NewBandProgram(mode);
        var (biasConstant, biasSlope) = DepthConvention.TowardViewer(2);
        var bandState = Gpu.HasClipDistance
            ? state with { Compare = DepthConvention.SceneCompare, DepthWrite = false, BiasEnable = true, BiasConstant = biasConstant, BiasSlope = biasSlope }
            : state with { Compare = DepthFunction.Equal, DepthWrite = false };
        int segment = SegmentId(13, bandProg.P, targets, bandState);
        DrawJob? job = null;
        var list = _draws;
        for (int i = 0; i < _drawCount; i++)
        {
            ref var d = ref list[i];
            if ((d.Push.FadeMode & 4) == 0) continue;

            job ??= BandJob(main, targets, bandState, bandProg);
            var part = d.Part;
            ref var n = ref part.BandNative;
            Current(ref n, part, bandProg);
            var draw = main.Draws[i];
            draw.Pipeline = n.SegA == segment ? n.PipeA!.Value : PipelineFor(ref n, bandProg, segment, bandState, targets.Formats, "objects band");
            draw.Vertices = n.Vertices;
            draw.Elements = new GpuBufferBinding(n.Elements.Buffer, n.Elements.Offset + (ulong)part.Offset[d.Level] * 4);
            job.Draws[job.Count++] = draw;
        }

        return job;
    }

    /// <summary>
    /// The ground band pass's job (<see cref="PrepareBand"/>): <paramref name="main"/>'s frame and instance rows, no feedback.
    /// </summary>
    DrawJob BandJob(DrawJob main, PassTargets targets, DrawState state, ReflectedProgram prog)
    {
        var job = _drawJobs.Rent();
        (job.Owner, job.Targets, job.State, job.Program, job.Count) = (this, targets, state, prog.P, 0);
        job.FeedbackSet = default;
        job.Frame = main.Frame;
        for (int a = 0; a < 4; a++) job.Rows[a] = main.Rows[a];
        if (job.Draws.Length < _drawCount) job.Draws = new DrawJob.Draw[Math.Max(_drawCount, job.Draws.Length * 2)];
        return job;
    }

    /// <summary>
    /// A ground band pass program (<see cref="BuildingLodShaders.BandNative(LightingMode)"/>) for <paramref name="lighting"/>.
    /// </summary>
    ReflectedProgram NewBandProgram(LightingMode lighting) => new(Gpu, _nativeFrame, BandVertex(), BuildingLodShaders.BandNative(lighting),
        "objects band" + LeanLighting.Suffix(lighting), RowLocation);

    /// <summary>
    /// The band pass's vertex shader: clipped to the band where the device clips by distance, else the scene's (the fragment stage's first test then
    /// drops the same pixels, each paying for it).
    /// </summary>
    string BandVertex() => Gpu.HasClipDistance ? BuildingLodShaders.BandVertexNative() : BuildingLodShaders.VertexNative();

    /// <summary>
    /// Guards the building programs with a fallback against a driver fault (<see cref="IGpuContext.GuardPipelines"/>, #2599): whether making each
    /// faulted in an earlier run on this device and driver.
    /// </summary>
    static (bool Colour, bool Solid, bool SeeThrough, bool Feedback) GuardPipelines(IGpuContext gpu)
    {
        bool colour = gpu.GuardPipelines("objects") == PipelineRecord.Faulted
            | gpu.GuardPipelines("objects no-blend") == PipelineRecord.Faulted;
        bool solid = gpu.GuardPipelines("objects solid") == PipelineRecord.Faulted
            | gpu.GuardPipelines("objects solid no-blend") == PipelineRecord.Faulted;
        bool seeThrough = gpu.GuardPipelines("objects see-through") == PipelineRecord.Faulted;
        bool feedback = gpu.GuardPipelines("objects feedback") == PipelineRecord.Faulted
            | gpu.GuardPipelines("objects solid feedback") == PipelineRecord.Faulted
            | gpu.GuardPipelines("objects no-blend feedback") == PipelineRecord.Faulted
            | gpu.GuardPipelines("objects solid no-blend feedback") == PipelineRecord.Faulted
            | gpu.GuardPipelines("objects see-through feedback") == PipelineRecord.Faulted
            | gpu.GuardPipelines("objects lean feedback") == PipelineRecord.Faulted
            | gpu.GuardPipelines("objects solid lean feedback") == PipelineRecord.Faulted
            | gpu.GuardPipelines("objects lean no-blend feedback") == PipelineRecord.Faulted
            | gpu.GuardPipelines("objects solid lean no-blend feedback") == PipelineRecord.Faulted;

        const string earlier = " in an earlier run on this device and driver";
        if (colour) Console.WriteLine("objects   lean colour program: the driver faulted making the objects pipeline" + earlier);
        if (solid) Console.WriteLine("objects   lean solid program: the driver faulted making the objects solid pipeline" + earlier);
        if (seeThrough) Console.WriteLine("objects   dithered see-through: the driver faulted making the objects see-through pipeline" + earlier);
        if (feedback) Console.WriteLine("objects   texture mip feedback off: the driver faulted making a feedback pipeline" + earlier);

        return (colour, solid, seeThrough, feedback);
    }

    /// <summary>
    /// The main colour program for this frame's lighting: <see cref="LeanLighting.Mode"/> (or lean after a driver fault on <c>objects</c>), the
    /// feedback-recording variant when <paramref name="feedback"/> is true, and the <c>NO_GROUND_BLEND</c> variant when
    /// <paramref name="groundBlend"/> is false.
    /// </summary>
    ReflectedProgram ColourProg(bool feedback = false, bool groundBlend = true) =>
        ObjectProgram(solid: false, groundBlend, feedback, _colourFaulted ? LightingMode.Lean : LeanLighting.Mode);

    /// <summary>
    /// The solid colour program for this frame's lighting (<see cref="ColourProg"/>), or the lean one after a driver fault on <c>objects solid</c>.
    /// </summary>
    ReflectedProgram SolidProg(bool feedback = false, bool groundBlend = true) =>
        ObjectProgram(solid: true, groundBlend, feedback, _solidFaulted ? LightingMode.Lean : LeanLighting.Mode);

    /// <summary>
    /// Returns the colour or solid program matching the requested variant, reusing the startup programs for full-lighting ground-blend draws and
    /// compiling other combinations on first use.
    /// </summary>
    ReflectedProgram ObjectProgram(bool solid, bool groundBlend, bool feedback, LightingMode lighting)
    {
        bool useFb = feedback && _feedback is not null;
        if (groundBlend && lighting == LightingMode.Full)
        {
            if (useFb && (solid ? _solidFb : _colourFb) is { } startupFb) return startupFb;
            if (!useFb) return solid ? _solidProg : _colourProg;
        }

        var key = (solid, groundBlend, useFb, lighting);
        if (_colourVariants.TryGetValue(key, out var prog)) return prog;

        string name = "objects" + (solid ? " solid" : "") + LeanLighting.Suffix(lighting) + (groundBlend ? "" : " no-blend")
            + (useFb ? " feedback" : "");
        GpuSetLayout[] own = useFb ? [_feedback!.SetLayout] : [];
        prog = new ReflectedProgram(Gpu, _nativeFrame, BuildingLodShaders.VertexNative(),
            BuildingLodShaders.FragmentNative(solid, lighting, useFb, groundBlend), name, RowLocation, own);
        _colourVariants[key] = prog;
        return prog;
    }

    /// <summary>
    /// A stable number for a segment's pipeline state, so a part compares one int per draw.
    /// </summary>
    int SegmentId(int kind, GpuProgram p, PassTargets t, DrawState s)
    {
        var segment = new SegmentPipeline(p, t.Formats, s.Blend, s.ColourMask, s.Polygon, s.AlphaToCoverage, s.DepthClamp);
        if (_segmentIds[kind] != 0 && segment == _lastSegment[kind]) return _segmentIds[kind];
        if (!_segmentByState.TryGetValue((kind, segment), out int id)) _segmentByState[(kind, segment)] = id = ++_segmentCount;
        _lastSegment[kind] = segment;
        return _segmentIds[kind] = id;
    }

    /// <summary>
    /// A part's native state for <paramref name="p"/>, made on first use from its native buffers (they never change while the part
    /// lives). The batch matrices are four per-instance rows of 64 bytes at locations 7 to 10 (bound once per segment).
    /// </summary>
    static void Current(ref ObjectNativeMesh n, GpuObjectPart part, ReflectedProgram p)
    {
        if (n.Layout is not null) return;
        Span<LegacyProgram.Attribute?> attributes = stackalloc LegacyProgram.Attribute?[16];
        part.Attributes.AsSpan().CopyTo(attributes);
        AddRows(attributes);
        n.Layout = p.Layout(attributes);
        n.Vertices = p.Buffers(attributes, p.Own);
        n.Elements = new GpuBufferBinding(part.Indices.Handle, 0, part.Indices.Size);
        n.SegA = n.SegB = 0;
        n.PipeA = n.PipeB = null;
    }

    /// <summary>
    /// The batch matrices' four per-instance rows at locations 7 to 10.
    /// </summary>
    static void AddRows(Span<LegacyProgram.Attribute?> attributes)
    {
        for (int a = 0; a < 4; a++)
            attributes[RowLocation + a] = new LegacyProgram.Attribute(default, InternalFormat.Rgba32F, InstanceStride, true);
    }

    /// <summary>
    /// The part's pipeline for a segment, made on a miss: the part keeps its last two (A the newest, B the one before).
    /// </summary>
    GpuPipeline PipelineFor(ref ObjectNativeMesh n, ReflectedProgram p, int segment, DrawState state, AttachmentFormats formats, string label)
    {
        if (n.SegB == segment) return n.PipeB!.Value;
        var pipeline = Gpu.Pipelines.Get(state.Pipeline(p.P, n.Layout!, PrimitiveType.Triangles, formats, label));
        (n.SegB, n.PipeB) = (n.SegA, n.PipeA);
        (n.SegA, n.PipeA) = (segment, pipeline);
        return pipeline;
    }

    /// <summary>
    /// A new segment: the bias in effect now and the stand-in's bindless index (the 2D float array the shaders index).
    /// </summary>
    void NewTextureSegment()
    {
        _textureBias = Gpu.LodBias;
        _textureStandIn = Gpu.StandIn2D;
    }

    /// <summary>
    /// The bindless index of a texture by its <see cref="WorldTexture.Key"/> (0: the stand-in), as the GL texture was sampled.
    /// </summary>
    uint Texture(uint key) => key == 0 ? _textureStandIn : _textureCache.Index(key, _textureBias, _textureStandIn);

    /// <summary>
    /// One part draw, in the renderer-owned list: the part, its level and instance range, the texture keys (their bindless indices
    /// are patched into <see cref="Push"/> per segment) and the push constants it needs.
    /// </summary>
    struct ObjDraw
    {
        /// <summary>
        /// The part drawn.
        /// </summary>
        public GpuObjectPart Part;

        /// <summary>
        /// The part's LOD level (its index range).
        /// </summary>
        public int Level;

        /// <summary>
        /// The batch's first instance in the instance constants, and its instance count.
        /// </summary>
        public uint FirstInstance, Instances;

        /// <summary>
        /// The texture keys (<see cref="WorldTexture.Key"/>, 0: none) of the diffuse and normal maps, of the second set, of the metalness/ORM maps
        /// and of an optional RGB emissive map; <see cref="RecordDraws"/> turns them into bindless indices.
        /// </summary>
        public uint Diffuse, Normal, Diffuse2, Normal2, Metal, Metal2, EmissiveTex;

        /// <summary>
        /// The push constants (the texture indices patched in when recorded).
        /// </summary>
        public ObjectPush Push;

        /// <summary>
        /// Drawn with the program without a discard (<see cref="EarlyDepth"/>): a batch of fully visible instances, a material without a cut-out.
        /// </summary>
        public bool Solid;

        /// <summary>
        /// The material is double-sided (the blended pass draws a see-through item's back faces only then).
        /// </summary>
        public bool TwoSided;

        /// <summary>
        /// Back faces culled (<see cref="Batch.BackCull"/>, not for a double-sided material).
        /// </summary>
        public bool BackCull;
    }

    /// <summary>
    /// The pipeline state a segment's draws share (everything of <see cref="GraphicsPipelineDesc"/> but the vertex layout).
    /// </summary>
    readonly record struct SegmentPipeline(GpuProgram Program, AttachmentFormats Formats, BlendState Blend, ColorMask Mask,
        PolygonKind Polygon, bool AlphaToCoverage, bool DepthClamp);

    /// <summary>
    /// One objects segment as prepared (<see cref="RecordDraws"/>): recorded on any thread, the same commands as before wave 4.
    /// </summary>
    sealed class DrawJob : RecordJob
    {
        /// <summary>
        /// One draw as recorded: everything resolved.
        /// </summary>
        public struct Draw
        {
            /// <summary>
            /// The part's pipeline for the segment.
            /// </summary>
            public GpuPipeline Pipeline;

            /// <summary>
            /// The part's vertex buffers by location.
            /// </summary>
            public GpuBufferBinding[] Vertices;

            /// <summary>
            /// The index buffer at the level's first index.
            /// </summary>
            public GpuBufferBinding Elements;

            /// <summary>
            /// The push constants, texture indices included.
            /// </summary>
            public ObjectPush Push;

            /// <summary>
            /// The level's index count, and the batch's instance count and first instance.
            /// </summary>
            public uint IndexCount, Instances, FirstInstance;

            /// <summary>
            /// The face culling (the segment's, or back faces for an interior part).
            /// </summary>
            public CullMode Cull;
        }

        /// <summary>
        /// The renderer whose pool the job goes back to.
        /// </summary>
        public WorldObjectRenderer Owner = null!;

        /// <summary>
        /// The pass's targets (viewport, scissor).
        /// </summary>
        public PassTargets Targets = null!;

        /// <summary>
        /// The pass's draw state (raster, depth, bias).
        /// </summary>
        public DrawState State = null!;

        /// <summary>
        /// The program the push constants and the frame sets are for.
        /// </summary>
        public GpuProgram Program = default;

        /// <summary>
        /// The frame and view constants' binding (<see cref="NativeFrame.Prepare"/>).
        /// </summary>
        public FrameBinding Frame;

        /// <summary>
        /// Optional set-2 texture feedback descriptor set bound on colour and blended passes.
        /// </summary>
        public GpuSet FeedbackSet;

        /// <summary>
        /// The four instance-row bindings: the batch matrices' rows, 16 bytes apart.
        /// </summary>
        public readonly GpuBufferBinding[] Rows = new GpuBufferBinding[4];

        /// <summary>
        /// The draws (grown by <see cref="RecordDraws"/>).
        /// </summary>
        public Draw[] Draws = new Draw[64];

        /// <summary>
        /// The draws in <see cref="Draws"/>.
        /// </summary>
        public int Count;
        /// <inheritdoc/>
        public override int Size => Count;

        public override void Record(IGpuCommandList cmd)
        {
            var (targets, state) = (Targets, State);
            cmd.SetViewport(targets.Viewport);
            cmd.SetScissor(targets.Scissor);
            cmd.SetRaster(state.Cull, state.Front);
            cmd.SetDepth(state.DepthTest, state.DepthWrite, state.Compare);
            cmd.SetDepthBias(state.BiasEnable, state.BiasConstant, state.BiasSlope);
            cmd.BindVertexBuffers(RowLocation, Rows);

            // Metal packs bindless arguments per program's active resources, so re-bind frame sets when switching between full and no-blend programs.
            GpuProgram boundProgram = default;
            bool frameBound = false;
            ObjectPush last = default;
            bool pushed = false;
            var cull = state.Cull;
            for (int i = 0; i < Count; i++)
            {
                ref readonly var d = ref Draws[i];
                cmd.BindPipeline(d.Pipeline);
                var drawProgram = d.Pipeline.Desc.Program;
                if (!frameBound || drawProgram.Index != boundProgram.Index)
                {
                    NativeFrame.Record(cmd, drawProgram, in Frame);
                    if (!FeedbackSet.IsNull) cmd.BindSets(drawProgram, 2, [FeedbackSet], []);
                    boundProgram = drawProgram;
                    frameBound = true;
                    pushed = false;
                }
                if (d.Cull != cull) cmd.SetRaster(cull = d.Cull, state.Front);
                cmd.BindVertexBuffers(0, d.Vertices);
                cmd.BindIndexBuffer(d.Elements, IndexKind.U32);
                if (!pushed || !System.Runtime.InteropServices.MemoryMarshal.AsBytes(new ReadOnlySpan<ObjectPush>(in d.Push))
                    .SequenceEqual(System.Runtime.InteropServices.MemoryMarshal.AsBytes(new ReadOnlySpan<ObjectPush>(in last))))
                {
                    cmd.PushConstants(drawProgram, GpuStage.Vertex | GpuStage.Fragment, in d.Push);
                    last = d.Push;
                    pushed = true;
                }
                cmd.DrawIndexed(d.IndexCount, d.Instances, 0, 0, d.FirstInstance);
            }
        }

        public override void Release()
        {
            Array.Clear(Draws, 0, Count);
            Count = 0;
            Owner._drawJobs.Return(this);
        }
    }

    #endregion

    #region See-through items (the blended pass)

    /// <summary>
    /// The see-through draws the last main colour pass held back (<see cref="BlendSeeThrough"/>), nearest first.
    /// </summary>
    readonly List<ObjDraw> _blended = [];

    /// <summary>
    /// The held draws' view, fade range and instance rows: those of the pass that held them.
    /// </summary>
    ViewConstants _blendedView;

    /// <summary>
    /// The dither fades' distances of the pass that held the draws.
    /// </summary>
    Vector4 _blendedFade;

    /// <summary>
    /// The instance constants of the pass that held the draws (the frame's own allocation, alive until the frame's jobs have run).
    /// </summary>
    GpuBufferBinding _blendedRows;

    /// <summary>
    /// The blended pass's blend: the fragment's colour added to the scene's times the fragment's alpha (an item writes its colour times its opacity
    /// and one less the opacity, a glass bottle the glass over the scene's copy and 0); the scene's alpha (the character mask) kept.
    /// </summary>
    static readonly BlendState Premultiplied = new(true, BlendingFactor.One, BlendingFactor.SrcAlpha, AlphaSrc: BlendingFactor.Zero,
        AlphaDst: BlendingFactor.One);

    /// <summary>
    /// The scene's copy the glass bottles refract.
    /// </summary>
    readonly GlassScene _glassScene;

    /// <summary>
    /// The copy's bindless index this frame (null: none, the bottles drawn as ordinary see-through items).
    /// </summary>
    uint? _glassSceneIndex;

    /// <summary>
    /// The scene's formats the blended pass's pipeline was made for ahead of any see-through draw (<see cref="PrepareSeeThroughPipeline"/>).
    /// </summary>
    AttachmentFormats? _seeThroughPrepared;

    /// <summary>
    /// Set by the world frame around the main view's <see cref="Draw"/>: the see-through items' draws (<see cref="AlphaSource.Opacity"/>) are held
    /// back for <see cref="DrawSeeThrough"/> instead of being dithered into the opaque scene (docs/render-objects.md "See-through items").
    /// </summary>
    public bool BlendSeeThrough { get; set; }

    /// <summary>
    /// Whether the main view held see-through draws back this frame.
    /// </summary>
    public bool HasSeeThrough => _blended.Count > 0;

    /// <summary>
    /// Makes the blended pass's pipeline for the scene's <paramref name="targets"/> before any see-through item is in view: every item shares it (one
    /// vertex layout), and made the first time a turn brought one in, it held that frame for seconds with a cold driver cache (#1857).
    /// </summary>
    public void PrepareSeeThroughPipeline(PassTargets targets)
    {
        if (_seeThroughFaulted || _seeThroughPrepared == targets.Formats) return;

        _seeThroughPrepared = targets.Formats;
        Span<LegacyProgram.Attribute?> attributes = stackalloc LegacyProgram.Attribute?[16];
        GpuVertex.ObjectFormats().AsSpan().CopyTo(attributes);
        AddRows(attributes);
        var state = SeeThroughState(SceneHost.PassState(targets));
        Gpu.Pipelines.Get(state.Pipeline(_blendedProg.P, _blendedProg.Layout(attributes), PrimitiveType.Triangles, targets.Formats,
            "objects see-through"));
    }

    /// <summary>
    /// The blended pass's state in the scene's pass of <paramref name="pass"/>: both faces (the draws pick theirs), no depth written, premultiplied.
    /// </summary>
    static DrawState SeeThroughState(DrawState pass) =>
        pass with { Cull = CullMode.None, DepthWrite = false, Blend = Premultiplied, ColourMask = DrawState.Rgb };

    /// <summary>
    /// Takes the see-through draws out of the prepared list into <see cref="_blended"/>, the others keeping their order.
    /// </summary>
    void HoldSeeThrough(in ViewConstants view, Vector4 fadeRange)
    {
        _blended.Clear();
        int kept = 0;
        for (int i = 0; i < _drawCount; i++)
        {
            if (_draws[i].Push.AlphaSource == (int)AlphaSource.Opacity) _blended.Add(_draws[i]);
            else _draws[kept++] = _draws[i];
        }
        _drawCount = kept;
        if (_blended.Count == 0) return;

        (_blendedView, _blendedFade) = (view, fadeRange);
        _blendedRows = new GpuBufferBinding(_instances.Handle, _instances.Offset);
    }

    /// <summary>
    /// Copies the scene for the glass bottles among the held draws (none: no copy); with no pass open, before <see cref="DrawSeeThrough"/>.
    /// </summary>
    public void PrepareSeeThrough(GpuTexture sceneColour)
    {
        _glassSceneIndex = HoldsGlass() ? _glassScene.Capture(sceneColour) : null;
    }

    /// <summary>
    /// Draws the held draws into the open pass (the scene's colour and depth), premultiplied (<see cref="Premultiplied"/>), tested against the
    /// scene's depth. First the glass bottles, when the scene was copied for them (<see cref="PrepareSeeThrough"/>): their front faces replace
    /// the scene with the glass over the copy and write their depth, so overlapping bottles and a neck over its shoulder keep their order. Then
    /// the other see-through items, farthest first, writing no depth: over the scene by their opacity, front faces only unless the material is
    /// double-sided, as two layers of a closed shape would show nearly twice the opacity (a bottle without the copy is one of them). After the
    /// opaque scene and the GI's resolve: the program reads the probes itself.
    /// </summary>
    public void DrawSeeThrough()
    {
        if (_seeThroughFaulted || _blended.Count == 0) return;

        var targets = Gpu.CurrentTargets();
        var state = SeeThroughState(Gpu.CurrentState());
        if (_glassSceneIndex is not null) RecordBlended(targets, state with { DepthWrite = true }, glass: true, "objects glass");
        RecordBlended(targets, state, glass: false, "objects see-through");

        _blended.Clear();
        _glassSceneIndex = null;
    }

    /// <summary>
    /// Records the held draws that are (<paramref name="glass"/>) or are not drawn as glass in one job of <paramref name="state"/>, farthest
    /// first; nothing when there are none.
    /// </summary>
    void RecordBlended(PassTargets targets, DrawState state, bool glass, string label)
    {
        bool fb = _feedback is { ActiveThisFrame: true } && _blendedFb is not null;
        var prog = fb ? _blendedFb! : _blendedProg;
        int segment = SegmentId(fb ? 8 : 5, prog.P, targets, state);
        var job = BlendedJob(targets, state, prog, fb);
        for (int i = _blended.Count - 1; i >= 0; i--)
        {
            var d = _blended[i];
            if (DrawnAsGlass(d) == glass) job.Draws[job.Count++] = BlendedDraw(d, prog, segment, state, targets.Formats);
        }

        if (job.Count > 0) Gpu.Record(label, job);
        else job.Release();
    }

    /// <summary>
    /// A draw job for the held draws: the pass state, the view and the instance rows.
    /// </summary>
    DrawJob BlendedJob(PassTargets targets, DrawState state, ReflectedProgram prog, bool fb)
    {
        var job = _drawJobs.Rent();
        (job.Owner, job.Targets, job.State, job.Program, job.Count) = (this, targets, state, prog.P, 0);
        job.FeedbackSet = fb ? _feedback!.Set : default;
        job.Frame = _nativeFrame.Prepare(in _blendedView);
        for (int a = 0; a < 4; a++) job.Rows[a] = new GpuBufferBinding(_blendedRows.Buffer, _blendedRows.Offset + (ulong)(16 * a));
        NewTextureSegment();
        if (job.Draws.Length < _blended.Count) job.Draws = new DrawJob.Draw[Math.Max(_blended.Count, job.Draws.Length * 2)];
        return job;
    }

    /// <summary>
    /// Packs the primary and dual-texture metalness/PBR mask bindless indices into one 32-bit push word (low 16 bits = metal1 + 1, high 16 bits
    /// = metal2 + 1; 0 means unbound).
    /// </summary>
    uint PackMetalMaps(uint metal, uint metal2)
    {
        uint lo = metal == 0 ? 0u : (Texture(metal) + 1u) & 0xFFFFu;
        uint hi = metal2 == 0 ? 0u : (Texture(metal2) + 1u) & 0xFFFFu;
        return lo | (hi << 16);
    }

    /// <summary>
    /// Whether held draw <paramref name="d"/> is drawn as glass this frame: a glass bottle with the scene's copy.
    /// </summary>
    bool DrawnAsGlass(in ObjDraw d) => IsGlass(d) && _glassSceneIndex is not null;

    /// <summary>
    /// Whether a held draw is a glass bottle.
    /// </summary>
    bool HoldsGlass()
    {
        foreach (var d in _blended)
            if (IsGlass(d)) return true;
        return false;
    }

    /// <summary>
    /// Whether <paramref name="d"/> is one of Meitou's glass bottles (<see cref="MeshSurface.Glass"/>).
    /// </summary>
    static bool IsGlass(in ObjDraw d) => (d.Push.Spare & MeshSurface.Glass) != 0;

    /// <summary>
    /// One held draw resolved for the blended segment: its pipeline, buffers and push block with the textures' bindless indices; drawn as glass,
    /// the second normal slot (a see-through item is never dual) carries the scene's copy and only the front faces are drawn, else the glass
    /// flag is dropped.
    /// </summary>
    DrawJob.Draw BlendedDraw(ObjDraw d, ReflectedProgram prog, int segment, DrawState state, AttachmentFormats formats)
    {
        bool glass = DrawnAsGlass(d);
        ref var pc = ref d.Push;
        pc.FadeRange = _blendedFade;
        pc.Diffuse = Texture(d.Diffuse);
        pc.Normal = Texture(d.Normal);
        pc.Diffuse2 = Texture(d.Diffuse2);
        pc.Normal2 = glass ? _glassSceneIndex!.Value : Texture(d.Normal2);
        pc.MetalMap = PackMetalMaps(d.Metal, d.Metal2);
        pc.FadeMode = (pc.FadeMode & 0xFFFF) | (d.EmissiveTex == 0 ? 0 : (int)(((Texture(d.EmissiveTex) + 1u) & 0xFFFFu) << 16));
        pc.Spare = (pc.Spare & 0xFF000000u) | (pc.Spare & (glass ? 0xFFu : 0xFFu & ~MeshSurface.Glass));

        var part = d.Part;
        ref var n = ref part.BlendedNative;
        Current(ref n, part, prog);
        return new DrawJob.Draw
        {
            Pipeline = n.SegA == segment ? n.PipeA!.Value : PipelineFor(ref n, prog, segment, state, formats, "objects see-through"),
            Vertices = n.Vertices,
            Elements = new GpuBufferBinding(n.Elements.Buffer, n.Elements.Offset + (ulong)part.Offset[d.Level] * 4),
            Push = pc,
            IndexCount = (uint)part.Count[d.Level],
            Instances = d.Instances,
            FirstInstance = d.FirstInstance,
            Cull = d.TwoSided && !glass ? CullMode.None : CullMode.Back,
        };
    }

    #endregion

    #region Depth only (the sun's shadow map, ShadowPass)

    /// <summary>
    /// <see cref="Draw"/> is drawing a depth pass (<see cref="DrawDepth"/>): the depth program, no ghosts, the shadow cut.
    /// </summary>
    bool _depthPass;

    /// <summary>
    /// The least LOD value a depth draw takes (<see cref="ShadowLod.ObjectLodFloor"/>): in a far cascade an object is drawn at the level the game
    /// picks that far away, never a finer one. 0: the distance rule alone.
    /// </summary>
    float _shadowLodFloor;

    /// <summary>
    /// <see cref="Draw"/> draws the landmarks alone (<see cref="DrawLandmarksDepth"/>).
    /// </summary>
    bool _landmarksOnly;

    /// <summary>
    /// Which casters a depth pass draws
    /// (<see cref="DrawDepth(Matrix4x4, Vector3, Vector4[], WorldRenderOptions, TerrainRenderer, float, DepthCasters)"/>).
    /// </summary>
    DepthCasters _casters;

    /// <summary>
    /// Draws the objects' depth for a shadow cascade: <see cref="Draw"/>'s culling, levels and batches (chosen by the camera's
    /// <paramref name="eye"/>) with <see cref="ShadowShaders.MeshDepthFragment"/> (the materials' cut-outs and the caster bias), and the TERRAIN-mode
    /// meshes through the terrain's depth path. <paramref name="coarseTexel"/>: the texel of a far cascade (0: not coarsened), which sets the finest
    /// level an instance takes (<see cref="ShadowLod"/>). Leaves the draw counters describing this call.
    /// </summary>
    public void DrawDepth(Matrix4x4 viewProjection, Vector3 eye, Vector4[] frustum, WorldRenderOptions options, TerrainRenderer terrain,
        float coarseTexel = 0) => DrawDepth(viewProjection, eye, frustum, options, terrain, coarseTexel, DepthCasters.All);

    /// <summary>
    /// <see cref="DrawDepth(Matrix4x4, Vector3, Vector4[], WorldRenderOptions, TerrainRenderer, float)"/> for <paramref name="casters"/> alone: a
    /// cascade kept between its redraws holds what stands still, and the moved meshes are drawn into it each frame (docs/render-shadows.md
    /// "Movers").
    /// </summary>
    public void DrawDepth(Matrix4x4 viewProjection, Vector3 eye, Vector4[] frustum, WorldRenderOptions options, TerrainRenderer terrain,
        float coarseTexel, DepthCasters casters)
    {
        _depthPass = true;
        _casters = casters;
        _shadowLodFloor = ShadowLod.ObjectLodFloor(coarseTexel, options.TerrainPixelScale);
        try { Draw(viewProjection, eye, frustum, options, Vector3.UnitY, Vector3.Zero, 0, terrain); }
        finally
        {
            _depthPass = false;
            _casters = DepthCasters.All;
            _shadowLodFloor = 0;
        }
    }

    /// <summary>
    /// The moved meshes (<see cref="Moving"/>) and animated building parts (doors, turrets, rotors) a shadow cascade may hold, added to the lists:
    /// their bounding spheres (xyz centre, w radius) and, to tell that one turned, a point on each one's sphere that turns with it.
    /// </summary>
    public void MoverCasters(List<Vector4> spheres, List<Vector3> turns)
    {
        foreach (var slot in Moving.Slots)
            foreach (var inst in slot.Instances)
                if (inst.Gpu is not null) AddMoverCaster(inst, spheres, turns);

        foreach (var zone in _streamer.AllZones) CollectAnimatedMovers(zone.Animated, spheres, turns);
        if (_streamer.LandmarkZone is { } landmarks) CollectAnimatedMovers(landmarks.Animated, spheres, turns);
    }

    /// <summary>
    /// <see cref="DrawDepth"/> for the landmarks alone (the landmark shadow map, ShadowPass.Meitou): the same reach, levels and batches.
    /// </summary>
    public void DrawLandmarksDepth(Matrix4x4 viewProjection, Vector3 eye, Vector4[] frustum, WorldRenderOptions options, TerrainRenderer terrain)
    {
        _landmarksOnly = true;
        try { DrawDepth(viewProjection, eye, frustum, options, terrain); }
        finally { _landmarksOnly = false; }
    }

    /// <summary>
    /// The landmarks <see cref="Draw"/> would draw from <paramref name="eye"/> looking any way (resolved, within the landmark reach and their part
    /// distance): their bounding spheres (xyz centre, w radius) into <paramref name="spheres"/>. Returns a key that changes when that set does.
    /// </summary>
    public long LandmarkCasters(Vector3 eye, List<Vector4> spheres)
    {
        spheres.Clear();
        if (_streamer.LandmarkZone is not { } zone) return 0;
        float reach = LandmarkReach;
        long key = 17;
        for (int i = 0; i < zone.Real.Count; i++)
        {
            var inst = zone.Real[i];
            if (inst.Gpu is not { } gpu || !ReferenceEquals(inst.Mesh.Gpu, gpu)) continue;
            if (Vector3.Distance(inst.Centre, eye) - inst.Radius >= Math.Min(reach, inst.Limit) || SkylinkWeight(inst, eye) <= 0) continue;
            spheres.Add(new Vector4(inst.Centre, inst.Radius));
            key = key * 31 + i + 1;
        }
        return key;
    }

    /// <summary>
    /// Whether <paramref name="inst"/> is hidden in the current pass (interior floor cut, closed interior or arriving building).
    /// </summary>
    bool HiddenForPass(ObjectStreamer.Instance inst, bool depthPass)
    {
        bool castHidden = depthPass && HiddenFloorsCast && !InteriorDebug.ShadowsLeaveOutHidden;
        return (castHidden ? OutsideHidden(inst.Placed) : InteriorHidden(inst.Placed) || StandsAbove(inst))
            || ClosedAround(inst) || Arriving(inst);
    }

    /// <summary>
    /// Updates <paramref name="inst"/>'s transform and centre to this frame's door, turret or rotor pose when it is animated.
    /// </summary>
    void PoseAnimated(ObjectStreamer.Instance inst, GpuObjectMesh gpu)
    {
        if (inst.Placed.DoorIndex >= 0) Doors.Pose(inst, gpu);
        if (inst.Placed.Joints is not null) Joints.Pose(inst, gpu);
    }

    /// <summary>
    /// Poses and adds every drawable animated instance of <paramref name="instances"/> to the shadow mover lists.
    /// </summary>
    void CollectAnimatedMovers(List<ObjectStreamer.Instance> instances, List<Vector4> spheres, List<Vector3> turns)
    {
        foreach (var inst in instances)
        {
            if (inst.Gpu is not { } gpu || !ReferenceEquals(inst.Mesh.Gpu, gpu) || HiddenForPass(inst, depthPass: true)) continue;

            PoseAnimated(inst, gpu);
            AddMoverCaster(inst, spheres, turns);
        }
    }

    /// <summary>
    /// Appends <paramref name="inst"/>'s bounding sphere and a turning point on its rim to <paramref name="spheres"/> and <paramref name="turns"/>.
    /// </summary>
    static void AddMoverCaster(ObjectStreamer.Instance inst, List<Vector4> spheres, List<Vector3> turns)
    {
        spheres.Add(new Vector4(inst.Centre, inst.Radius));
        turns.Add(MoverTurnPoint(inst));
    }

    /// <summary>
    /// A point on <paramref name="inst"/>'s bounding sphere that moves whenever the instance turns: for jointed parts, along the local axis most
    /// perpendicular to all of its joints' axes so spinning about any local axis shifts the point.
    /// </summary>
    static Vector3 MoverTurnPoint(ObjectStreamer.Instance inst)
    {
        var t = inst.Transform;
        var axis = new Vector3(t.M11, t.M12, t.M13);
        if (inst.Placed.Joints is { Count: > 0 } joints)
        {
            var p = inst.Placed.Transform;
            float d0 = MaxJointDot(UnitRow(p.M11, p.M12, p.M13), joints);
            float d1 = MaxJointDot(UnitRow(p.M21, p.M22, p.M23), joints);
            float d2 = MaxJointDot(UnitRow(p.M31, p.M32, p.M33), joints);
            if (d1 <= d0 && d1 <= d2) axis = new Vector3(t.M21, t.M22, t.M23);
            else if (d2 <= d0 && d2 <= d1) axis = new Vector3(t.M31, t.M32, t.M33);
        }

        return inst.Centre + axis * (inst.Radius / MathF.Max(axis.Length(), 1e-6f));

        static Vector3 UnitRow(float x, float y, float z) =>
            new Vector3(x, y, z) is var v && v.LengthSquared() > 1e-12f ? Vector3.Normalize(v) : Vector3.UnitX;

        static float MaxJointDot(Vector3 dir, IReadOnlyList<TurnJoint> list)
        {
            float max = 0;
            for (int k = 0; k < list.Count; k++) max = MathF.Max(max, MathF.Abs(Vector3.Dot(dir, list[k].Axis)));
            return max;
        }
    }

    #endregion

    #region Motion vectors (doors, turret joints, rotors)

    // For the temporal upscalers: the animated instances are drawn again into the motion target with this and last frame's transform.

    /// <summary>
    /// An animated instance's draw into the motion target: a mesh part, its index count, and its eye-relative transform now and last frame.
    /// </summary>
    readonly record struct MotionDraw(MeshBindings Mesh, int IndexCount, Matrix4x4 Model, Matrix4x4 Previous);

    /// <summary>
    /// This frame's noted animated instances.
    /// </summary>
    readonly List<MotionDraw> _motionDraws = [];

    /// <summary>
    /// The motion pass's program and pipelines (made at the first noted draw).
    /// </summary>
    MotionMeshes? _motionMeshes;

    /// <summary>
    /// The scene camera's eye this frame (only its view writes motion).
    /// </summary>
    Vector3 _motionEye;

    /// <summary>
    /// Counts the frames (<see cref="BeginMotion"/>): an instance drawn last frame carries the frame before this one.
    /// </summary>
    long _motionFrame;

    /// <summary>
    /// Set each frame by the world frame when a temporal upscaler runs (<see cref="BeginMotion"/>).
    /// </summary>
    public bool Motion { get; private set; }

    /// <summary>
    /// Starts a frame for the scene camera at <paramref name="eye"/> (the only view that writes motion).
    /// </summary>
    public void BeginMotion(bool on, Vector3 eye)
    {
        _motionDraws.Clear();
        Motion = on;
        _motionEye = eye;
        _motionFrame++;
    }

    /// <summary>
    /// Compiles the mesh motion pipeline for <paramref name="formats"/> ahead of the first moving instance.
    /// </summary>
    internal void WarmMotion(AttachmentFormats formats)
    {
        if (_motionMeshes is not null) return;

        _motionMeshes = new MotionMeshes(Gpu, _nativeFrame, GpuVertex.ObjectSize);
        _motionMeshes.Warm(formats);
    }

    /// <summary>
    /// Draws the noted instances into the motion target (the post chain's object-motion pass).
    /// </summary>
    internal void DrawMotion(Post.MotionTargets targets, MotionCamera camera)
    {
        if (!Motion) return;
        if (_motionDraws.Count == 0)
        {
            WarmMotion(Gpu.CurrentTargets().Formats);
            return;
        }

        var m = _motionMeshes ??= new MotionMeshes(Gpu, _nativeFrame, GpuVertex.ObjectSize);
        m.Begin(targets, camera);
        foreach (var d in _motionDraws)
        {
            if (d.Mesh.Attributes[0] is not { } position || d.Mesh.Attributes[2] is not { } uv) continue;
            m.Mesh(position.Buffer, uv.Buffer, d.Mesh.Elements);
            m.Draw((uint)d.IndexCount, 0, 0, d.Model, d.Previous, Gpu.StandIn2D, 0);
        }

        m.End();
        _motionDraws.Clear();
    }

    /// <summary>
    /// An animated instance drawn in the scene view: with a transform from the last frame that differs from this frame's, its meshes are noted with
    /// both, relative to the eye. One that was not drawn last frame (new, or back from out of range) has no motion from before.
    /// </summary>
    void NoteMotion(ObjectStreamer.Instance inst, GpuObjectMesh gpu, float lodValue)
    {
        var now = inst.Transform;
        var before = inst.LastDrawnFrame == _motionFrame - 1 ? inst.LastDrawn : now;
        if (inst.LastDrawnFrame != _motionFrame) (inst.LastDrawn, inst.LastDrawnFrame) = (now, _motionFrame);
        if (before == now) return;

        var toEye = Matrix4x4.CreateTranslation(-_motionEye);
        int level = gpu.Curve.Select(lodValue * LodBias);
        var g = gpu.Manual[level] ?? gpu;
        int lv = gpu.Manual[level] is null ? level : 0;
        foreach (var gp in g.Parts)
        {
            int use = lv > 0 && gp.LevelIndices is null ? 0 : lv;
            if (gp.Count[use] > 0)
                _motionDraws.Add(new MotionDraw(_meshes.PlainMesh(gp, use), gp.Count[use], now * toEye, before * toEye));
        }
    }

    #endregion
}
