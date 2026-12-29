using Meitou.Data.Ogre;
using Meitou.Data.Textures;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Gpu.Core;
using Meitou.Game.Rendering.Profiling;
using Silk.NET.Vulkan;
using GpuTexture = Meitou.Game.Rendering.Gpu.GpuTexture;
using InternalFormat = Meitou.Game.Rendering.Gpu.InternalFormat;

namespace Meitou.Game.Rendering.Frame;

/// <summary>
/// A texture of the world view's objects and foliage: not resident until its file is decoded (in the background) and uploaded. Reading
/// <see cref="Key"/> counts as using it (the draw code reads it every frame it draws with the texture), and reading it after
/// the cache unloaded the texture starts loading it again.
/// </summary>
public sealed class WorldTexture
{
    /// <summary>
    /// Above 0: the alpha cut this cut-out mask is drawn with; its mips are loaded keeping the top level's cover (<see cref="AlphaCover"/>).
    /// </summary>
    public float Cut { get; init; }

    /// <summary>
    /// The texture's number in its cache (1-based, never reused): what <see cref="Key"/> returns while resident.
    /// </summary>
    internal uint Number;

    /// <summary>
    /// 0 until resident, then the texture's number in its cache, which <see cref="WorldTextureCache.Index"/> turns into a bindless index. Counts as
    /// use.
    /// </summary>
    public uint Key
    {
        get
        {
            Touch();
            return Native is null ? 0 : Number;
        }
    }

    /// <summary>
    /// Whether <paramref name="t"/> is absent, resident or known missing: a picture drawn with it now will not change as textures arrive.
    /// </summary>
    internal static bool Settled(WorldTexture? t) => t is null || t.Native is not null || t.State == Residency.Missing;

    /// <summary>
    /// Marks the texture used now, and starts loading it again when the cache had unloaded it.
    /// </summary>
    void Touch()
    {
        LastUsed = FrameTick.Now;   // not the system's clock: this runs tens of thousands of times a frame
        if (State == Residency.Unloaded) Owner?.Reload(this);
    }

    /// <summary>
    /// Normal map stored with X in alpha and Y in green (the model viewer's heuristic, docs/viewer.md).
    /// </summary>
    public bool Swizzled;

    /// <summary>
    /// The background decode of the file; null when none is running.
    /// </summary>
    internal Task<TextureData?>? Pending;

    /// <summary>
    /// Sampled with a transparent clamp-to-border edge instead of repeating.
    /// </summary>
    internal bool Border;

    /// <summary>
    /// The cache the texture belongs to.
    /// </summary>
    internal WorldTextureCache? Owner;

    /// <summary>
    /// The name the texture was asked for, as the material gives it.
    /// </summary>
    internal string Name = "";

    /// <summary>
    /// The file found for <see cref="Name"/>; null when it is missing.
    /// </summary>
    internal string? Path;

    /// <summary>
    /// Separate material maps after the worker has measured them. Reused for all subsequent level changes.
    /// </summary>
    internal PbrTexturePack? Pack;

    /// <summary>
    /// The first job for a generated mask reads its headers, before asking the guard for the measured image.
    /// </summary>
    internal bool NeedsPackHeaders => Pack is null && PbrTexturePack.IsPackKey(Path);

    /// <summary>
    /// When something last read <see cref="Key"/>, <see cref="Environment.TickCount64"/>.
    /// </summary>
    internal long LastUsed;

    /// <summary>
    /// The video memory the resident image takes, in bytes (0 when not resident).
    /// </summary>
    internal long Bytes;

    /// <summary>
    /// Bytes reserved while the texture loads (<see cref="WorldTextureCache.MayStart"/>), 0 when not counted.
    /// </summary>
    internal long InFlight;

    /// <summary>
    /// The texture was resident once (a later load is a reload).
    /// </summary>
    internal bool EverResident;

    /// <summary>
    /// Mip streaming (<see cref="MipStreaming"/>): how near the texture is used, as distance over the world length of a texture-coordinate unit,
    /// smallest over its users (infinity: unknown); set by the owner of the cache before each <see cref="WorldTextureCache.Rebalance"/>.
    /// </summary>
    public float Need = float.PositiveInfinity;

    /// <summary>
    /// Never loaded with fewer mips than the quality setting's (the distant towns' atlas, whose coordinates are not the mesh's).
    /// </summary>
    public bool KeepAllMips;

    /// <summary>
    /// Top levels the loaded image lacks against its file (the quality setting's and the streaming's), the quality's own share, and the file's top
    /// size (before either).
    /// </summary>
    internal int Dropped, QualityDrop, FileWidth, FileHeight;

    /// <summary>
    /// The <see cref="TextureQuality.Level"/> the image was asked at (-1: never loaded); <see cref="WorldTextureCache.Requalify"/> reloads it when
    /// the level moves.
    /// </summary>
    internal int QualityLevel = -1;

    /// <summary>
    /// A replacement image (another number of top levels) is loading while this one is still drawn.
    /// </summary>
    internal bool Replacing;

    /// <summary>
    /// When the image started being finer than needed, <see cref="Environment.TickCount64"/> (0: it is not).
    /// </summary>
    internal long TooFineSince;

    /// <summary>
    /// When its sharper image may be asked for again after the guard refused it (<see cref="Environment.TickCount64"/>; 0: never refused).
    /// </summary>
    internal long RefineAgainAt;

    /// <summary>
    /// The file could not be loaded with the asked number of dropped levels (a format that keeps its top mips): do not ask again.
    /// </summary>
    internal bool CannotDrop;

    /// <summary>
    /// The replacement being loaded is a finer image (something came near): counted in <see cref="WorldTextureCache.Refining"/>.
    /// </summary>
    internal bool Refine;

    /// <summary>
    /// The image was loaded lean (<see cref="WorldTextureCache.LeanSize"/>) under the guard's pressure: <see cref="WorldTextureCache.Rebalance"/>
    /// refines it once the pressure ends, whether or not its need is known.
    /// </summary>
    internal bool Lean;

    /// <summary>
    /// The smallest <see cref="Need"/> offered since the last <see cref="WorldTextureCache.CommitNeeds"/>.
    /// </summary>
    internal float NeedPass = float.PositiveInfinity;

    /// <summary>
    /// A pass outside the main view needs every mip allowed by the quality setting at the next rebalance. The world view's GPU feedback
    /// cannot see that pass. A zero distance alone also occurs on meshes with unknown UV scale.
    /// </summary>
    internal bool FullQualityRequested;

    /// <summary>
    /// Requests the finest allowed image for an offscreen draw, including a reload if evicted. Repeat while waiting for it to become resident.
    /// </summary>
    internal void RequestFullQuality()
    {
        FullQualityRequested = true;
        OfferNow(0);
        Touch();
    }

    /// <summary>
    /// A user of the texture at <paramref name="need"/> (distance over the world length of a texture-coordinate unit): this pass's smallest counts.
    /// </summary>
    public void Offer(float need) { if (need < NeedPass) NeedPass = need; }

    /// <summary>
    /// A user that just appeared (a new instance resolved): the need drops at once, before the pass that would find it.
    /// </summary>
    public void OfferNow(float need)
    {
        if (need < Need) Need = need;
        if (need < NeedPass) NeedPass = need;
    }

    /// <summary>
    /// <see cref="OfferNow"/> by one of several threads at once, which also marks the texture used now. False when the cache has unloaded it: the
    /// render thread is to read its <see cref="Key"/>, which loads it again.
    /// </summary>
    internal bool OfferShared(float need)
    {
        Lower(ref Need, need);
        Lower(ref NeedPass, need);

        // Written only when it changes: a crowd's characters share their textures, and a write takes the line from the other threads.
        long now = FrameTick.Now;
        if (LastUsed != now) LastUsed = now;
        return State != Residency.Unloaded;
    }

    /// <summary>
    /// Lowers <paramref name="value"/> to <paramref name="to"/> unless it is lower already, whatever other threads lower it to meanwhile.
    /// </summary>
    static void Lower(ref float value, float to)
    {
        float seen = Volatile.Read(ref value);
        while (to < seen)
        {
            float held = Interlocked.CompareExchange(ref value, to, seen);
            if (held == seen) return;

            seen = held;
        }
    }

    /// <summary>
    /// Where the texture is: loading, resident, unloaded (comes back when used) or missing.
    /// </summary>
    internal Residency State;

    /// <summary>
    /// The image (null until resident), the levels and the swizzle it is sampled with.
    /// </summary>
    internal GpuTexture? Native;

    /// <summary>
    /// The <see cref="TextureShare"/> entry <see cref="Native"/> is, when the cache shares its images.
    /// </summary>
    internal TextureShare.Image? Shared;

    /// <summary>
    /// The image's view: the levels sampled.
    /// </summary>
    internal int ViewLevels;

    /// <summary>
    /// The image's view: the component swizzle sampled with.
    /// </summary>
    internal GpuSwizzle ViewSwizzle;

    /// <summary>
    /// The bindless entries for the last two LOD biases (the upscaler's, and 0 where a pass runs without it).
    /// </summary>
    internal float BiasA, BiasB;

    /// <summary>
    /// The <see cref="SamplerCache.Generation"/> its entries were made under (the anisotropic filtering setting).
    /// </summary>
    internal int SamplerGeneration;

    /// <summary>
    /// The bindless indices for the two LOD biases <see cref="BiasA"/> and <see cref="BiasB"/>.
    /// </summary>
    internal uint IndexA, IndexB;

    /// <summary>
    /// Whether <see cref="IndexA"/> and <see cref="IndexB"/> are held.
    /// </summary>
    internal bool HasA, HasB;

    /// <summary>
    /// <see cref="TextureFeedback.Frames"/> count when this texture last became resident or registered a new bindless index, so feedback waits
    /// for full screen coverage before treating zero demand as unseen.
    /// </summary>
    internal long FeedbackFrame;

    /// <summary>
    /// A texture's residency: loading (a decode or upload is running), resident, unloaded (by the cache; comes back when used) or missing (no file,
    /// or none that decodes).
    /// </summary>
    internal enum Residency
    {
        /// <summary>
        /// The file is being decoded or its image uploaded.
        /// </summary>
        Loading,

        /// <summary>
        /// The image is in video memory and drawn with.
        /// </summary>
        Resident,

        /// <summary>
        /// Not loaded (unloaded by the cache, or deferred): the next read of <see cref="Key"/> loads it.
        /// </summary>
        Unloaded,

        /// <summary>
        /// No file was found for the name, or the file could not be decoded.
        /// </summary>
        Missing,
    }
}

/// <summary>
/// GpuTexture cache for the world view: files are decoded on worker threads and uploaded on the render thread by <see cref="Pump"/> into native
/// textures (through the <see cref="Uploader"/>), so loading a town's few hundred textures uses every core and never stalls a frame for long. Same
/// lookup, sampling and swizzle detection as <see cref="Renderer"/>, and the images, levels, views and samplers the GL textures had through VkGl
/// (docs/renderer-native.md 8, phase 8 stage 1). Textures nobody has read the key of for <see cref="IdleSeconds"/> are deleted (<see cref="Trim"/>),
/// earlier when the cache, with the caches it shares images with (<see cref="TextureShare"/>), holds more than <see cref="HighWaterMb"/>: the least
/// recently used go first, down to three quarters of it. A deleted texture comes back by itself (decode and upload again) the next time something
/// asks for its key.
/// </summary>
public sealed unsafe class WorldTextureCache : IDisposable
{
    #region Cache state

    /// <summary>
    /// The textures by name (case-insensitive).
    /// </summary>
    readonly Dictionary<string, WorldTexture> _cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The textures by number (<see cref="WorldTexture.Number"/> - 1).
    /// </summary>
    readonly List<WorldTexture> _byNumber = [];

    /// <summary>
    /// The textures whose decode is running, in the order they were started.
    /// </summary>
    readonly List<WorldTexture> _pending = [];

    /// <summary>
    /// The device the images are made on.
    /// </summary>
    readonly IGpuContext _gpu;

    /// <summary>
    /// Where the texture files are found.
    /// </summary>
    readonly AssetLocator _assets;

    /// <summary>
    /// The images' owner in their allocation names (the F12 VRAM pie groups by it).
    /// </summary>
    readonly string _allocationName;

    /// <summary>
    /// When <see cref="Trim"/> last ran, <see cref="Environment.TickCount64"/> (it runs at most once a second).
    /// </summary>
    long _lastTrim;

    /// <summary>
    /// When <see cref="Pump"/> last ran without waiting, <see cref="Environment.TickCount64"/> (0 before the first).
    /// </summary>
    long _lastPump;

    /// <summary>
    /// Optional millisecond clock override for unit tests; null reads <see cref="Environment.TickCount64"/>.
    /// </summary>
    internal Func<long>? Clock;

    /// <summary>
    /// A gap between two <see cref="Pump"/> calls longer than this (milliseconds) is a hitch: <see cref="Trim"/> then waits its second again.
    /// </summary>
    public const long HitchMs = 1000;

    /// <summary>
    /// An empty cache of the textures <paramref name="assets"/> finds, made on <paramref name="gpu"/>.
    /// </summary>
    /// <param name="name">The images' allocation name, by owner ("object textures", "foliage textures").</param>
    public WorldTextureCache(IGpuContext gpu, AssetLocator assets, string name)
    {
        this._gpu = gpu;
        this._assets = assets;
        _allocationName = name;
        _governor = new MipGovernor(this);
    }

    /// <summary>
    /// The cache's warnings (missing files, failed decodes), for the host to show.
    /// </summary>
    public List<string> Messages { get; } = [];

    /// <summary>
    /// The textures still loading, plus one while uploads are queued.
    /// </summary>
    public int PendingCount => _pending.Count + (_steps.Count > 0 ? 1 : 0);

    /// <summary>
    /// <see cref="PendingCount"/> without the coarser replacements, what a view waits for: a coarsening's finer image is drawn until it lands, so
    /// nothing is missing. Over the cache's mark the governor coarsens a few textures at a time, and a town's loading screen waited 10 s for hundreds
    /// of them.
    /// </summary>
    public int AwaitedCount => _pending.Count(t => !t.Replacing || t.Refine) + _uploadsAwaited;

    /// <summary>
    /// Queued uploads a view waits for (counted in <see cref="AwaitedCount"/>).
    /// </summary>
    int _uploadsAwaited;

    /// <summary>
    /// Recently used textures whose initial load is still deferred (e.g. by memory pressure). Includes the once-per-second range marking; unused
    /// deferred foliage textures do not hold up a scene.
    /// </summary>
    public int UnresidentUsedCount
    {
        get
        {
            long now = Environment.TickCount64;
            return _cache.Values.Count(t => t.State == WorldTexture.Residency.Unloaded && now - t.LastUsed <= 2000);
        }
    }

    /// <summary>
    /// GPU memory of the resident textures (all levels, RGBA8) and how many there are.
    /// </summary>
    public long ResidentBytes
    {
        get => _residentBytes;
        private set
        {
            if (Share is { } share) share.ResidentBytes += value - _residentBytes;
            _residentBytes = value;
        }
    }

    /// <summary>
    /// The backing field of <see cref="ResidentBytes"/>.
    /// </summary>
    long _residentBytes;

    /// <summary>
    /// How many textures are resident.
    /// </summary>
    public int ResidentCount { get; private set; }

    /// <summary>
    /// Changes whenever a texture's image comes or goes (a load, a swap, an unload), so its key and bindless index may differ: what a user that keeps
    /// them checks.
    /// </summary>
    public int Version { get; private set; }

    /// <summary>
    /// Textures unloaded so far.
    /// </summary>
    public int Unloads { get; private set; }

    /// <summary>
    /// Unloaded textures loaded again so far.
    /// </summary>
    public int Reloads { get; private set; }

    /// <summary>
    /// Mip streaming (<see cref="MipStreaming"/>, <see cref="Rebalance"/>): what the owner says about the camera.
    /// </summary>
    public MipStreaming Mips { get; } = new();

    /// <summary>
    /// Optional GPU visibility and mip feedback buffer feeding <see cref="MipGovernor"/> when active.
    /// </summary>
    internal TextureFeedback? Feedback { get; set; }

    /// <summary>
    /// Resident images replaced by another (<see cref="BeginSwap"/>): one with more levels (finer, as something came near) or fewer (what nothing
    /// near needed).
    /// </summary>
    public int Swaps { get; private set; }

    /// <summary>
    /// The replacements mip streaming and a texture quality change make (<see cref="Rebalance"/>, <see cref="Pump"/>) and their counts.
    /// </summary>
    readonly MipGovernor _governor;

    /// <summary>
    /// Resident textures waiting for a finer image (<see cref="MipGovernor.Refining"/>).
    /// </summary>
    public int Refining => _governor.Refining;

    /// <summary>
    /// Seconds a texture must have been finer than needed before it is replaced by a coarser image (<see cref="MipGovernor.CoarsenAfterSeconds"/>).
    /// </summary>
    public double CoarsenAfterSeconds { get => _governor.CoarsenAfterSeconds; set => _governor.CoarsenAfterSeconds = value; }

    /// <summary>
    /// Coarser replacements loading at once (<see cref="MipGovernor.MaxCoarsens"/>).
    /// </summary>
    public int MaxCoarsens { get => _governor.MaxCoarsens; set => _governor.MaxCoarsens = value; }

    /// <summary>
    /// Every texture of the cache, for <see cref="MipGovernor"/> (a value collection: its enumerator allocates nothing).
    /// </summary>
    internal Dictionary<string, WorldTexture>.ValueCollection Textures => _cache.Values;

    /// <summary>
    /// Unused for this long: unloaded.
    /// </summary>
    public double IdleSeconds { get; set; } = 20;

    /// <summary>
    /// Which texture quality category this cache follows (<see cref="TextureQuality.LevelOf"/>).
    /// </summary>
    public TextureCategory Category { get; init; } = TextureCategory.Object;

    /// <summary>
    /// Backing field of <see cref="HighWaterMb"/> when explicitly set; null uses <see cref="TextureQuality.MemoryBudgetMb"/> for <see cref="Category"/>.
    /// </summary>
    double? _highWaterMb;

    /// <summary>
    /// Above this the least recently used textures that were unused for <see cref="PressureIdleSeconds"/> go too. With a <see cref="Share"/> the mark
    /// is for all the sharing caches together (<see cref="TextureShare.ResidentBytes"/>), not for each.
    /// </summary>
    public double HighWaterMb
    {
        get => _highWaterMb ?? TextureQuality.MemoryBudgetMb(TextureQuality.LevelOf(Category));
        set => _highWaterMb = value;
    }

    /// <summary>
    /// Unused for this long, a texture goes when the cache is over its mark.
    /// </summary>
    public double PressureIdleSeconds { get; set; } = 8;

    /// <summary>
    /// The high-water mark as a share of the driver's video memory budget: the mark is the smaller of <see cref="HighWaterMb"/> and this share (the
    /// default share is what the fixed mark was on the 11.4 GB card it was tuned on), and three quarters of it under the guard's pressure.
    /// </summary>
    public double HighWaterShare { get; set; } = TextureQuality.MemoryBudgetMb(0) / 11453.0;

    /// <summary>
    /// The mark in effect (MB).
    /// </summary>
    public double MarkMb
    {
        get
        {
            double mark = EffectiveMark(HighWaterMb, HighWaterShare, Guard, Areas);
            return Share is not null && Guard is { BudgetBytes: > 0 } guard ? Math.Min(mark, guard.BudgetBytes / 1048576.0 * 0.40) : mark;
        }
    }

    /// <summary>
    /// Whether the device or guard calls for a smaller streamed mip footprint.
    /// </summary>
    internal bool CompactMips => Guard?.Active == true || _gpu?.VideoMemoryBudget is > 0 and <= (8ul << 30);

    /// <summary>
    /// Places kept loaded ("Keep textures at characters": the eye's and each merged kept point's, docs/render-objects.md "Kept points"): the mark is
    /// this many times larger, its share of the memory budget at most <see cref="MaxAreaShare"/> (never below the unscaled share).
    /// </summary>
    public int Areas { get; set; } = 1;

    /// <summary>
    /// The largest share of the driver's memory budget a mark scaled by <c>Areas</c> may take.
    /// </summary>
    internal const double MaxAreaShare = 0.5;

    /// <summary>
    /// The mark (MB) for <paramref name="highWaterMb"/> and <paramref name="share"/> of the guard's budget, scaled by <paramref name="areas"/> (the
    /// share to at most <paramref name="maxShare"/>): the smaller of the two, and three quarters of it while the guard is active (under pressure, or
    /// the ranges not back at 1: a full mark refilled the room the clamp freed, and the ranges never came back, #1390). Infinite marks stay
    /// infinite; without a known budget only the scaled mark counts.
    /// </summary>
    internal static double EffectiveMark(double highWaterMb, double share, VramGuard? guard, int areas = 1, double maxShare = MaxAreaShare)
    {
        if (double.IsInfinity(highWaterMb) || highWaterMb >= double.MaxValue) return highWaterMb;
        areas = Math.Max(areas, 1);
        highWaterMb *= areas;
        share = Math.Max(share, Math.Min(share * areas, maxShare));
        if (guard is not { BudgetBytes: > 0 } g) return highWaterMb;
        return Math.Min(highWaterMb, g.BudgetBytes / 1048576.0 * share) * (g.Active ? 0.75 : 1);
    }

    /// <summary>
    /// The memory-pressure guard (<see cref="VramGuard"/>): while it is under pressure no texture is refined and a texture something draws loads lean
    /// (at most <see cref="LeanSize"/>, refined when the pressure ends), and textures idle for <see cref="GuardIdleSeconds"/> are evicted, least
    /// recently used first, whatever the high-water mark.
    /// </summary>
    public VramGuard? Guard { get; set; }

    /// <summary>
    /// Images shared with the other caches on the same GPU (<see cref="TextureShare"/>); null: this cache's images are its own.
    /// </summary>
    public TextureShare? Share { get; init; }

    /// <summary>
    /// Unused for this long under the guard's pressure, a texture goes whatever the mark.
    /// </summary>
    public double GuardIdleSeconds { get; set; } = 2;

    /// <summary>
    /// The largest side of a texture loaded under the guard's pressure (a 256² BC3 image is 87 KB): blurry, not missing.
    /// </summary>
    public const int LeanSize = 256;

    /// <summary>
    /// What a lean load is counted as before its file is read (a 256² RGBA8 image with its levels).
    /// </summary>
    internal const long LeanBytes = 512 << 10;

    /// <summary>
    /// Current monotonic timestamp in milliseconds (<see cref="Clock"/> when set, else <see cref="Environment.TickCount64"/>).
    /// </summary>
    long Now() => Clock?.Invoke() ?? Environment.TickCount64;

    #endregion

    #region Reporting

    /// <summary>
    /// The resident textures for the VRAM dump (Ctrl+Shift+F12), largest first: MB, seconds since anything read the key, top levels dropped now,
    /// what mip streaming would drop at the last need (the quality setting's drop included), the need, the file's size and the file.
    /// </summary>
    public void WriteReport(TextWriter w)
    {
        long now = Environment.TickCount64;
        w.WriteLine($"{_allocationName}: {Describe()}; mark {MarkMb:0} MB");
        w.WriteLine("        MB   idle s  dropped  target      need       file size  flags  file");
        foreach (var t in _cache.Values.Where(t => t.State == WorldTexture.Residency.Resident).OrderByDescending(t => t.Bytes))
        {
            int target = t.KeepAllMips || t.FileWidth == 0 || !float.IsFinite(t.Need) ? t.QualityDrop : Math.Max(Mips.Drop(t.FileWidth, t.FileHeight,
                t.Need), t.QualityDrop);
            string flags = (t.KeepAllMips ? "k" : "") + (t.CannotDrop ? "c" : "") + (t.Replacing ? "r" : "")
                + (t.TooFineSince != 0 ? "f" : "") + (t.Shared is { Refs: > 1 } ? "s" : "");
            w.WriteLine($"{t.Bytes / 1048576.0,10:0.000} {(now - t.LastUsed) / 1000.0,8:0.0} {t.Dropped,8} {target,7} {t.Need,9:0.###} "
                + $"{t.FileWidth,9}x{t.FileHeight,-5} {flags,-5}  {t.Name}");
        }
        w.WriteLine("flags: k keeps every level, c cannot drop levels, r a replacement is loading, "
            + "f finer than needed (waiting to coarsen), s the image is shared with another cache");
        w.WriteLine();
    }

    /// <summary>
    /// The statistics line: resident count and memory, unloads, reloads and shares, and what mip streaming saves.
    /// </summary>
    public string Describe()
    {
        string counts = $"{ResidentCount} textures {ResidentBytes / 1048576.0:0} MB ({Unloads} unloaded, {Reloads} reloaded so far"
            + $"{(Shares > 0 ? $", {Shares} taken from another cache" : "")}";
        double lessMb = Math.Max(_governor.UnstreamedBytes - ResidentBytes, 0) / 1048576.0;
        string streaming = Mips.Enabled
            ? $"; mip streaming: {lessMb:0} MB less than every mip, {_governor.Refined} refined, {_governor.Coarsened} coarsened)"
            : ")";
        return counts + streaming;
    }

    /// <summary>
    /// Vanilla references to files the game never shipped (docs/formats/dds.md "Dead references"): not warned about.
    /// </summary>
    static readonly HashSet<string> DeadVanillaTextures = new(StringComparer.OrdinalIgnoreCase)
        { "Geobased_Rockloop_DIF_HI.dds", "Geobased_Rockloop_NML_HI.dds", "Rockloop09_DIF_HI.dds", "Rockloop09_NML_HI.dds" };
    /// <summary>
    /// Missing names already warned about by any cache (each cache resolves the same foliage names): one warning per name per run.
    /// </summary>
    static readonly HashSet<string> WarnedMissing = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Whether to warn about a missing <paramref name="name"/>: once per file name, and never for the dead vanilla references.
    /// </summary>
    static bool ShouldWarnMissing(string name)
    {
        string file = Path.GetFileName(name.Replace('\\', '/'));
        if (DeadVanillaTextures.Contains(file)) return false;
        lock (WarnedMissing) return WarnedMissing.Add(file);
    }

    #endregion

    #region Lookup

    /// <summary>
    /// Bindless <see cref="BindlessKind.Texture2D"/> slots kept free for non-cache callers (impostors, decals, trails, frame targets): soft
    /// headroom starts dropping secondary LOD-bias entries; hard headroom falls back to reusing an existing slot or <c>standIn</c> while
    /// emergency-evicting idle textures instead of crashing when the table is full.
    /// </summary>
    const int BindlessSoftHeadroom = 64, BindlessHardHeadroom = 32;

    /// <summary>
    /// Cooldown in milliseconds between bindless slot-pressure sweeps/evictions triggered from <see cref="Index"/> (freed slots wait
    /// <c>FrameRingDepth</c> frames before <see cref="IGpuBindlessTable.RegisteredOf"/> drops).
    /// </summary>
    const long BindlessTrimCooldownMs = 250;

    /// <summary>
    /// Minimum age in milliseconds before <see cref="EmergencyTrimForBindlessSlots"/> evicts a texture, keeping textures from the current draw
    /// burst intact.
    /// </summary>
    const long EmergencyMinIdleMs = 100;

    /// <summary>
    /// <see cref="Environment.TickCount64"/> of the last secondary-slot sweep and emergency eviction from <see cref="Index"/>.
    /// </summary>
    long _lastSecondarySweep, _lastEmergencyTrim;

    /// <summary>
    /// The bytes counted as in flight across the loading textures (<see cref="WorldTexture.InFlight"/>), for the guard's room.
    /// </summary>
    long _inFlight;

    /// <summary>
    /// The texture <paramref name="name"/> (with a border when <paramref name="border"/>), one per name; null for no name.
    /// </summary>
    /// <param name="deferred">The texture is not loaded now: it stays <see cref="WorldTexture.Residency.Unloaded"/> until something reads its
    /// <see cref="WorldTexture.Key"/> (the foliage makes its meshes' textures this way and reads the keys only of groups within their range).</param>
    /// <param name="cut">Above 0: a cut-out mask drawn with this alpha cut, whose mips keep the top level's cover (<see cref="AlphaCover"/>); a
    /// texture of its own, apart from the same file loaded plain.</param>
    public WorldTexture? Get(string? name, bool border, bool deferred = false, float cut = 0)
    {
        if (name is null) return null;

        string key = border ? name + "|border" : name;
        if (cut > 0) key += "|cut";

        if (_cache.TryGetValue(key, out var t))
        {
            if (!deferred)
            {
                t.LastUsed = Environment.TickCount64;
                if (t.State == WorldTexture.Residency.Unloaded) Reload(t);
            }
            return t;
        }
        _cache[key] = t = new WorldTexture { Border = border, Owner = this, Name = name, Cut = cut, LastUsed = Environment.TickCount64 };
        _byNumber.Add(t);
        t.Number = (uint)_byNumber.Count;

        // The game reduces texture fields to the bare file name (runtime-materials.md); a path (including an external test file) still works.
        t.Path = PbrTexturePack.IsPackKey(name) ? name
            : (Path.IsPathRooted(name) && File.Exists(name)) ? name
            : _assets.Find(Path.GetFileName(name.Replace('\\', '/'))) ?? _assets.Find(name);
        if (t.Path is null)
        {
            t.State = WorldTexture.Residency.Missing;
            if (ShouldWarnMissing(name)) WarningLines.Add(Messages, $"texture not found: {name}");
            return t;
        }

        // loaded when its key is read (and the guard lets it)
        if (deferred || !MayStart(t, out bool lean))
        {
            t.State = WorldTexture.Residency.Unloaded;
            return t;
        }

        Start(t, lean: lean);
        return t;
    }

    /// <summary>
    /// Registers a 4×4 solid RGBA8 texture synchronously under <paramref name="name"/> so procedural studio scenes and GI ray tracing share the same
    /// bindless texture path as loaded assets.
    /// </summary>
    public WorldTexture RegisterSolid(string name, byte r, byte g, byte b, byte a)
    {
        if (_cache.TryGetValue(name, out var existing) && existing.State == WorldTexture.Residency.Resident) return existing;

        var t = existing ?? new WorldTexture { Owner = this, Name = name, Path = name, KeepAllMips = true, LastUsed = Now() };
        if (existing is null)
        {
            _cache[name] = t;
            _byNumber.Add(t);
            t.Number = (uint)_byNumber.Count;
        }
        t.KeepAllMips = true;
        var pixels = new byte[4 * 4 * 4];
        for (int i = 0; i < pixels.Length; i += 4)
            (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = (r, g, b, a);
        int levels = FullChain(4, 4);
        var desc = new TextureDesc(InternalFormat.Rgba8, 4, 4, levels,
            Use: TextureUse.Sampled | TextureUse.TransferSrc | TextureUse.TransferDst, Name: name);
        _gpu.EnsureFrame();
        var texture = _gpu.Frame.PreFrame.CreateTexture(desc);
        using (var batch = _gpu.Uploads.Begin())
        {
            batch.Write(texture, 0, 0, new PixelRect(0, 0, 4, 4), pixels);
            batch.Commands.GenerateMips(texture);
        }
        t.FileWidth = 4;
        t.FileHeight = 4;
        t.QualityLevel = TextureQuality.LevelOf(Category);
        t.CannotDrop = true;
        t.Native = texture;
        t.ViewLevels = levels;
        t.ViewSwizzle = default;
        Resident(t, ChainBytes(InternalFormat.Rgba8, 4, 4, levels));
        return t;
    }

    /// <summary>
    /// Whether another image fits the room left under the guard, using the requested mip chain for a generated mask.
    /// </summary>
    internal bool MayStart(WorldTexture t, bool sharper = false, int targetDrop = -1) =>
        MayStart(t, out _, wanted: false, sharper, targetDrop);

    /// <summary>
    /// An image something reads now can still load <paramref name="lean"/> if the guard refuses its requested levels
    /// (top side at most <see cref="LeanSize"/>) while that fits under the guard's <see cref="VramGuard.AllowsLean"/>, so what is drawn is never left
    /// without one.
    /// </summary>
    bool MayStart(WorldTexture t, out bool lean, bool wanted = true, bool sharper = false, int targetDrop = -1)
    {
        lean = false;
        if (Guard is not { } guard) return true;

        // A separate-map set first reads only headers. Its second trip here reserves the image before decoding any pixels.
        if (t.NeedsPackHeaders) return true;

        if (guard.Streaming)
        {
            long bytes = EstimateBytes(t, targetDrop);

            // What is loading is not in the guard's sample yet (the image is made when its decode lands): it counts against the room too.
            if (sharper ? guard.AllowsSharper((ulong)bytes, (ulong)_inFlight) : guard.Allows((ulong)bytes, (ulong)_inFlight))
            {
                (t.InFlight, _inFlight) = (bytes, _inFlight + bytes);
                return true;
            }
        }
        if (!wanted || t.KeepAllMips || !guard.AllowsLean((ulong)LeanBytes, (ulong)_inFlight)) return false;
        (t.InFlight, _inFlight, lean) = (LeanBytes, _inFlight + LeanBytes, true);
        return true;
    }

    /// <summary>
    /// A generated ORM uses RGBA8 even for a single BC4 or PNG source. Its allocation includes every level down to 1x1.
    /// </summary>
    long EstimateBytes(WorldTexture t, int targetDrop)
    {
        if (t.Pack is { } pack)
        {
            int quality = QualityDrop(t, TextureQuality.LevelOf(Category));
            int drop = Request(t, quality, false, targetDrop).Drop(pack.Width, pack.Height);
            var (width, height) = pack.SizeAt(drop);
            return ChainBytes(InternalFormat.Rgba8, width, height, FullChain(width, height));
        }

        try
        {
            return new FileInfo(t.Path!).Length;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return 4 << 20;
        }
    }

    /// <summary>
    /// The bindless index (in the 2D float array) of the texture whose <see cref="WorldTexture.Key"/> is <paramref name="key"/>, sampled as the
    /// GL texture was (trilinear, 8x anisotropic, repeat or a transparent border) with the upscaler's LOD bias <paramref name="bias"/>
    /// (<see cref="IGpuContext.LodBias"/>, read where the GL code bound the texture); <paramref name="standIn"/> when it is not resident.
    /// Render thread, in Prepare (it may register an entry).
    /// </summary>
    public uint Index(uint key, float bias, uint standIn)
    {
        if (key == 0 || key > _byNumber.Count) return standIn;
        var t = _byNumber[(int)key - 1];
        if (t.Native is null) return standIn;
        if (t.SamplerGeneration != _gpu.Samplers.Generation)
        {
            // The anisotropic filtering changed: both entries go (after the frames in flight) and are made again with the new sampler.
            if (t.HasA) _gpu.Bindless.Free(BindlessKind.Texture2D, t.IndexA);
            if (t.HasB) _gpu.Bindless.Free(BindlessKind.Texture2D, t.IndexB);
            (t.HasA, t.HasB, t.SamplerGeneration) = (false, false, _gpu.Samplers.Generation);
        }
        if (t.HasA && t.BiasA == bias) return t.IndexA;
        if (t.HasB && t.BiasB == bias)
        {
            (t.BiasA, t.IndexA, t.BiasB, t.IndexB) = (t.BiasB, t.IndexB, t.BiasA, t.IndexA);
            return t.IndexA;
        }

        // Guard against saturating the shared Texture2D bindless table (e.g. PBR multi-map loads and LOD bias changes on Metal).
        int cap2D = (int)_gpu.Bindless.Capacity[(int)BindlessKind.Texture2D];
        if (cap2D > 0)
        {
            int used2D = _gpu.Bindless.RegisteredOf(BindlessKind.Texture2D);
            int softFloor = Math.Max(0, cap2D - Math.Min(BindlessSoftHeadroom, cap2D / 2));
            int hardFloor = Math.Max(0, cap2D - Math.Min(BindlessHardHeadroom, Math.Max(1, cap2D / 4)));
            if (used2D >= softFloor)
            {
                long now = Now();
                if (now - _lastSecondarySweep >= BindlessTrimCooldownMs)
                {
                    _lastSecondarySweep = now;
                    FreeSecondaryBindlessSlots(exclude: t, maxFree: 64);
                }

                if (used2D >= hardFloor)
                {
                    if (t.HasA) return t.IndexA;
                    if (now - _lastEmergencyTrim >= BindlessTrimCooldownMs)
                    {
                        _lastEmergencyTrim = now;
                        EmergencyTrimForBindlessSlots(t, now);
                    }

                    return standIn;
                }
            }
        }

        // A bias not seen yet: a new entry (the older of the two goes after the frames in flight; draws recorded earlier keep theirs).
        if (t.HasB) _gpu.Bindless.Free(BindlessKind.Texture2D, t.IndexB);
        (t.BiasB, t.IndexB, t.HasB) = (t.BiasA, t.IndexA, t.HasA);
        var wrap = t.Border ? TextureWrapMode.ClampToBorder : TextureWrapMode.Repeat;
        var sampler = _gpu.Samplers.Get(SamplerDesc.FromGl(TextureMinFilter.LinearMipmapLinear, TextureMagFilter.Linear, wrap, wrap,
            TextureWrapMode.Repeat,
            false, DepthFunction.Lequal, transparentBorder: true, anisotropy: 8, integerFormat: false, bias));
        var view = t.Native.View(0, t.ViewLevels, 0, 1, t.ViewSwizzle);
        t.IndexA = _gpu.Bindless.Register(BindlessKind.Texture2D, new SampledTexture(sampler, view));
        (t.BiasA, t.HasA) = (bias, true);
        t.FeedbackFrame = Feedback?.Frames ?? 0;
        return t.IndexA;
    }

    /// <summary>
    /// Drops secondary LOD-bias bindless entries (<see cref="WorldTexture.IndexB"/>) on resident textures other than <paramref name="exclude"/>,
    /// reclaiming up to <paramref name="maxFree"/> table slots without unloading any GPU texture.
    /// </summary>
    int FreeSecondaryBindlessSlots(WorldTexture? exclude, int maxFree)
    {
        int freed = 0;
        foreach (var other in _cache.Values)
        {
            if (freed >= maxFree) break;
            if (!other.HasB || ReferenceEquals(other, exclude)) continue;

            _gpu.Bindless.Free(BindlessKind.Texture2D, other.IndexB);
            other.HasB = false;
            freed++;
        }

        return freed;
    }

    /// <summary>
    /// Emergency LRU unload when <see cref="BindlessKind.Texture2D"/> slots are at hard headroom so subsequent frames reclaim slots instead of
    /// throwing; skips textures touched within <see cref="EmergencyMinIdleMs"/> so the current frame's draw burst stays intact.
    /// </summary>
    void EmergencyTrimForBindlessSlots(WorldTexture exclude, long now)
    {
        List<WorldTexture>? victims = null;
        foreach (var other in _cache.Values)
        {
            if (ReferenceEquals(other, exclude) || other.State != WorldTexture.Residency.Resident || other.Replacing || other.Pending is not null)
                continue;
            if (!other.HasA && !other.HasB || now - other.LastUsed < EmergencyMinIdleMs) continue;

            (victims ??= []).Add(other);
        }

        if (victims is null) return;
        victims.Sort((a, b) => a.LastUsed.CompareTo(b.LastUsed));
        foreach (var v in victims.Take(64)) Unload(v);
    }

    #endregion

    #region Streaming

    /// <summary>
    /// Loads started while this is set go ahead of the other streaming work (<see cref="BackgroundWork.RunUrgent"/>): the owner sets it while it
    /// touches what a flight's arrival view uses (docs/render-objects.md "Arrival prefetch").
    /// </summary>
    public bool Urgent { get; set; }

    /// <summary>
    /// The generated ORM has a full mip chain and follows the quality rule of a normal ORM DDS, regardless of its source extensions.
    /// </summary>
    internal int QualityDrop(WorldTexture t, int level)
    {
        if (t.Pack is { } pack)
        {
            int levels = FullChain(pack.Width, pack.Height);
            return Math.Min(TextureQuality.LevelsToDrop("orm.dds", "General", level), levels - 1);
        }

        if (t.NeedsPackHeaders) return 0;
        return TextureQuality.LevelsToDrop(Path.GetFileName(t.Path!), _assets.Configured.GroupOfFile(t.Path!), level);
    }

    /// <summary>
    /// Captures the same texture quality and camera inputs for the VRAM reservation and the worker.
    /// </summary>
    MipRequest Request(WorldTexture t, int quality, bool lean, int targetDrop) =>
        new(quality, t.KeepAllMips ? float.PositiveInfinity : t.Need, Mips.Enabled, Mips.PixelsPerDistance, Mips.Bias, Mips.Extra,
            lean ? LeanSize : 0, Mips.Compact, targetDrop);

    /// <summary>
    /// Starts loading <paramref name="t"/>: adopts a shared image of the same file when one fits, else decodes it on a streaming thread (<paramref
    /// name="replacing"/>: as a replacement while the old image is drawn; <paramref name="lean"/>: at most <see cref="LeanSize"/>).
    /// </summary>
    internal void Start(WorldTexture t, bool replacing = false, bool lean = false, int targetDrop = -1)
    {
        t.QualityLevel = TextureQuality.LevelOf(Category);
        t.QualityDrop = QualityDrop(t, t.QualityLevel);
        var request = Request(t, t.QualityDrop, lean, targetDrop);
        t.Lean = false;   // an image taken from another cache is not lean
        if (!t.NeedsPackHeaders && !replacing && Shared(t, request.Need, exact: false, targetDrop) is { } shared)
        {
            Adopt(t, shared);
            return;
        }

        t.Lean = lean;
        if (replacing) t.Replacing = true;
        else t.State = WorldTexture.Residency.Loading;

        TextureData? LoadTexture() => Decode(t, request);

        t.Pending = Urgent ? BackgroundWork.RunUrgent(LoadTexture) : BackgroundWork.Run(LoadTexture);
        _pending.Add(t);
    }

    /// <summary>
    /// Measures separate maps or decodes the chosen levels. A missing or malformed source leaves the texture unavailable.
    /// </summary>
    TextureData? Decode(WorldTexture t, MipRequest request)
    {
        string path = t.Path!;
        TextureData data;
        try
        {
            if (t.NeedsPackHeaders) return new TextureData(null, null) { PreparedPack = new PbrTexturePack(path) };

            data = t.Pack is { } pack
                ? pack.LoadOrm(request.Drop(pack.Width, pack.Height))
                : Load(path, request, t.Cut);
        }
        catch (Exception e) when (e is DdsFormatException or InvalidOperationException or IOException or ArgumentException
            or InvalidDataException or UnauthorizedAccessException or OverflowException)
        {
            lock (Messages) Messages.Add($"texture {t.Name}: {e.Message}");
            return null;
        }

        // A large image gets memory of its own, returned at unload. vkAllocateMemory takes from 0.3 ms to 50, which could cost a frame.
        try
        {
            data.Image = _gpu.CreateTextureOffThread(DescOf(path, data));
        }
        catch (VulkanException)
        {
            // No memory now. The render thread retries at upload.
        }

        return data;
    }

    /// <summary>
    /// What a texture's image is shared under: its file, and apart from that file loaded plain when its mips keep a cut-out's cover.
    /// </summary>
    static string ShareKey(WorldTexture t) => t.Cut > 0 ? t.Path! + "|cut" : t.Path!;

    /// <summary>
    /// An image of <paramref name="t"/>'s file another user already holds at the current quality level, with no more top levels dropped than mip
    /// streaming would drop at <paramref name="need"/> (exactly as many when <paramref name="exact"/>), the one with the most dropped of those; null
    /// when none (or no <see cref="Share"/>).
    /// </summary>
    internal TextureShare.Image? Shared(WorldTexture t, float need, bool exact, int targetDrop = -1)
    {
        if (Share is null) return null;
        int level = TextureQuality.LevelOf(Category);
        TextureShare.Image? best = null;
        foreach (var e in Share.Of(ShareKey(t)))
        {
            if (e.QualityLevel != level || e == t.Shared) continue;
            int target = targetDrop >= 0 ? Math.Max(targetDrop, t.QualityDrop)
                : Math.Max(Mips.Drop(e.FileWidth, e.FileHeight, need), t.QualityDrop);
            if (exact ? e.Dropped == target : e.Dropped <= target && (best is null || e.Dropped > best.Dropped))
                best = e;
        }
        return best;
    }

    /// <summary>
    /// <paramref name="t"/> draws the shared image <paramref name="e"/> (in place of the one it has, if any): resident at once, nothing loaded.
    /// </summary>
    internal void Adopt(WorldTexture t, TextureShare.Image e, bool replaced = false)
    {
        e.Refs++;
        BeginSwap(t, e.Dropped, e.Droppable, e.FileWidth, e.FileHeight, replaced);
        (t.Native, t.Shared, t.ViewLevels, t.ViewSwizzle, t.Swizzled) = (e.Texture, e, e.ViewLevels, e.ViewSwizzle, e.Swizzled);
        Resident(t, e.Bytes);
        Shares++;
    }

    /// <summary>
    /// Images taken from another cache instead of loaded (<see cref="Share"/>).
    /// </summary>
    public int Shares { get; private set; }

    /// <summary>
    /// Drops top mip levels of a resident texture <paramref name="t"/> GPU-to-GPU down to <paramref name="targetDropped"/> without re-reading or
    /// decoding from disk: copies the existing mip tail into a smaller <see cref="GpuTexture"/> and swaps it in immediately. Returns false if the
    /// texture cannot be coarsened on the GPU (the caller falls back to disk reload).
    /// </summary>
    internal bool TryCoarsenGpu(WorldTexture t, int targetDropped)
    {
        if (t.Native is not { } src || t.Path is null) return false;
        int delta = targetDropped - t.Dropped;
        if (delta <= 0 || src.Desc.Levels <= delta || (src.Desc.Use & TextureUse.TransferSrc) == 0) return false;

        int newW = Math.Max(src.Desc.Width >> delta, 1);
        int newH = Math.Max(src.Desc.Height >> delta, 1);
        int newLevels = src.Desc.Levels - delta;
        int viewLevels = Math.Clamp(t.ViewLevels - delta, 1, newLevels);
        var swizzle = t.ViewSwizzle;
        bool swizzled = t.Swizzled;

        if (Share?.Of(ShareKey(t)).FirstOrDefault(o => o != t.Shared && o.QualityLevel == t.QualityLevel
            && o.Dropped == targetDropped && o.ViewLevels == viewLevels) is { } existing)
        {
            Adopt(t, existing, replaced: true);
            return true;
        }

        var dstDesc = src.Desc with { Width = newW, Height = newH, Levels = newLevels };
        GpuTexture dst;
        try
        {
            using var batch = _gpu.Uploads.Begin();
            dst = batch.Create(dstDesc);
            batch.Commands.CopyTextureMips(src, delta, dst, 0, newLevels);
        }
        catch (VulkanException)
        {
            return false;
        }

        long bytes = ChainBytes(dstDesc.Format, newW, newH, newLevels);
        BeginSwap(t, targetDropped, droppable: true, t.FileWidth, t.FileHeight, replaced: true);
        if (Share is not null)
        {
            t.Shared = new TextureShare.Image
            {
                Path = ShareKey(t),
                Texture = dst,
                ViewLevels = viewLevels,
                ViewSwizzle = swizzle,
                Swizzled = swizzled,
                Bytes = bytes,
                Dropped = targetDropped,
                QualityLevel = t.QualityLevel,
                FileWidth = t.FileWidth,
                FileHeight = t.FileHeight,
                Droppable = true,
            };
            Share.Add(t.Shared);
        }
        (t.Native, t.ViewLevels, t.ViewSwizzle) = (dst, viewLevels, swizzle);
        Resident(t, bytes);
        return true;
    }

    /// <summary>
    /// Exact byte size of a 2D mip chain of <paramref name="levels"/> starting at <paramref name="width"/>×<paramref name="height"/> in
    /// <paramref name="format"/> (block-compressed or RGBA8).
    /// </summary>
    static long ChainBytes(InternalFormat format, int width, int height, int levels)
    {
        int blockBytes = format switch
        {
            InternalFormat.CompressedRgbaS3TcDxt1Ext or InternalFormat.CompressedRedRgtc1 => 8,
            InternalFormat.CompressedRgbaS3TcDxt3Ext or InternalFormat.CompressedRgbaS3TcDxt5Ext
                or InternalFormat.CompressedRgRgtc2 or InternalFormat.CompressedRgbaBptcUnorm => 16,
            _ => 0,
        };
        long total = 0;
        for (int l = 0; l < levels; l++)
        {
            long w = Math.Max(width >> l, 1), h = Math.Max(height >> l, 1);
            total += blockBytes > 0 ? ((w + 3) / 4) * ((h + 3) / 4) * blockBytes : w * h * 4;
        }
        return total;
    }

    /// <summary>
    /// A loaded image becomes <paramref name="t"/>'s: when another user already holds the same file at the same levels (both loaded it at once), that
    /// one is taken and the new one goes; else the new one is offered to the others.
    /// </summary>
    void Publish(WorldTexture t, GpuTexture texture, TextureData data, int viewLevels, GpuSwizzle swizzle, long bytes)
    {
        if (Share?.Of(t.Path!).FirstOrDefault(o => o != t.Shared && o.QualityLevel == t.QualityLevel
            && o.Dropped == data.Dropped && o.ViewLevels == viewLevels) is { } same)
        {
            texture.Dispose();
            Adopt(t, same, replaced: t.Replacing);
            return;
        }
        BeginSwap(t, data.Dropped, data.Droppable, data.FileWidth, data.FileHeight, replaced: t.Replacing);
        if (Share is not null)
        {
            t.Shared = new TextureShare.Image
            {
                Path = ShareKey(t),
                Texture = texture,
                ViewLevels = viewLevels,
                ViewSwizzle = swizzle,
                Swizzled = data.Swizzled,
                Bytes = bytes,
                Dropped = data.Dropped,
                QualityLevel = t.QualityLevel,
                FileWidth = data.FileWidth,
                FileHeight = data.FileHeight,
                Droppable = data.Droppable,
            };
            Share.Add(t.Shared);
        }
        (t.Native, t.ViewLevels, t.ViewSwizzle) = (texture, viewLevels, swizzle);
        Resident(t, bytes);
    }

    /// <summary>
    /// Loads an unloaded texture again (a read of its key), when the guard lets it start.
    /// </summary>
    internal void Reload(WorldTexture t)
    {
        if (t.State != WorldTexture.Residency.Unloaded) return;
        if (!MayStart(t, out bool lean)) return;
        if (t.EverResident) Reloads++;
        Start(t, lean: lean);
    }

    /// <summary>
    /// Uploads finished decodes (all of them, waiting, when <paramref name="wait"/>; else steps until <paramref name="budgetMs"/> passes, at most
    /// <paramref name="max"/> textures started).
    /// </summary>
    public void Pump(bool wait, int max = 16, double budgetMs = 1.5)
    {
        int started = 0, ranSteps = 0;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        using var scope = _gpu.Uploads.Scope();   // the steps' slabs share one command buffer (one per slab filled the queue's 64)
        if (!wait)
        {
            _governor.Requalify();
            if (Feedback is { Active: true } fb && _governor.NeedsFeedbackRebalance(fb)) _governor.Rebalance();
        }
        while (true)
        {
            if (_steps.Count > 0)
            {
                // The first step always runs; a later one waits for the next call when steps of its kind have cost more than what is left plus
                // StepCosts.Slack.
                if (!wait && (watch.Elapsed.TotalMilliseconds >= budgetMs || ranSteps > 0 && !_stepCosts.Fits(_steps.Peek().Method,
                        watch.Elapsed.TotalMilliseconds, budgetMs))) break;
                var step = _steps.Dequeue();
                var one = System.Diagnostics.Stopwatch.StartNew();
                _gpu.EnsureFrame();
                step();
                double stepMs = one.Elapsed.TotalMilliseconds;
                _stepCosts.Learn(step.Method, stepMs);
                ranSteps++;
                if (stepMs > 3) SpikeLog.Note($"slow texture step {step.Method.Name}", ms: stepMs);
                continue;
            }
            int found = -1;
            for (int i = 0; i < _pending.Count && found < 0; i++)
                if (wait || _pending[i].Pending!.IsCompleted) found = i;
            if (found < 0 || (!wait && (started >= max || watch.Elapsed.TotalMilliseconds >= budgetMs))) break;

            FinishPending(found);
            started++;
        }
        if (!wait)
        {
            long now = Environment.TickCount64;
            _lastTrim = TrimAfterGap(_lastTrim, _lastPump, now);
            _lastPump = now;

            var trim = System.Diagnostics.Stopwatch.StartNew();
            Trim();
            if (trim.Elapsed.TotalMilliseconds > 3)
                SpikeLog.Note("slow texture trim", ms: trim.Elapsed.TotalMilliseconds);
        }
    }

    /// <summary>
    /// A header result can now ask the guard for the measured allocation. A completed decode is uploaded, or its failure recorded.
    /// </summary>
    void FinishPending(int index)
    {
        var t = _pending[index];
        var data = t.Pending!.Result;
        t.Pending = null;
        _pending.RemoveAt(index);

        if (data?.PreparedPack is { } pack)
        {
            t.Pack = pack;
            t.State = WorldTexture.Residency.Unloaded;
            Reload(t);
            return;
        }

        if (data is not null)
        {
            QueueUpload(t, data);
            return;
        }

        if (t.Replacing)
        {
            // A failed replacement leaves the old image in use.
            if (t.Refine)
            {
                t.Refine = false;
                _governor.Refining--;
            }

            t.Replacing = false;
            t.CannotDrop = true;
        }
        else t.State = WorldTexture.Residency.Missing;

        Landed(t);
    }

    /// <summary>
    /// <see cref="_lastTrim"/> for a pump at <paramref name="now"/> after one at <paramref name="lastPump"/>: after a hitch (<see cref="HitchMs"/>),
    /// <paramref name="now"/>, so the users mark what they draw again (the characters every 500 ms) before anything is judged idle; else
    /// <paramref name="lastTrim"/>. A frame of over 2 s (the idle limit under pressure, <see cref="GuardIdleSeconds"/>) otherwise unloaded every
    /// drawn texture before its users could read a key (issue #1439, frames of up to 2.4 s).
    /// </summary>
    internal static long TrimAfterGap(long lastTrim, long lastPump, long now) => now - lastPump > HitchMs ? now : lastTrim;

    /// <summary>
    /// Deletes textures that have been idle too long, or the least recently used ones while the cache is over its high-water mark. At most once a
    /// second.
    /// </summary>
    internal void Trim()
    {
        long now = Now();
        if (now - _lastTrim < 1000) return;
        _lastTrim = now;
        bool guarded = Guard?.Pressure ?? false;
        long held = Share?.ResidentBytes ?? ResidentBytes;
        bool pressure = held > MarkMb * 1048576;
        int cap2D = (int)_gpu.Bindless.Capacity[(int)BindlessKind.Texture2D];
        int used2D = _gpu.Bindless.RegisteredOf(BindlessKind.Texture2D);
        bool slotPressure = cap2D > 0 && used2D >= cap2D * 3 / 4;
        int slotLow = cap2D * 3 / 5;
        if (slotPressure) used2D -= FreeSecondaryBindlessSlots(exclude: null, maxFree: 128);
        List<WorldTexture>? victims = null;
        foreach (var t in _cache.Values)
        {
            if (t.State != WorldTexture.Residency.Resident || t.Replacing || t.Pending is not null) continue;
            double idle = (now - t.LastUsed) / 1000.0;
            if (idle > IdleSeconds || (pressure || slotPressure) && idle > PressureIdleSeconds || guarded && idle > GuardIdleSeconds)
                (victims ??= []).Add(t);
        }
        if (victims is null) return;
        victims.Sort((a, b) => a.LastUsed.CompareTo(b.LastUsed));
        long lowWater = (long)(MarkMb * 1048576 * 0.75);
        foreach (var t in victims.Take(guarded || slotPressure ? 120 : 40))
        {
            bool old = (now - t.LastUsed) / 1000.0 > IdleSeconds;
            bool needBytes = pressure && held > lowWater;
            bool needSlots = slotPressure && used2D > slotLow;
            if (!old && !guarded && !needBytes && !needSlots) break;
            long before = ResidentBytes;
            int freedSlots = (t.HasA ? 1 : 0) + (t.HasB ? 1 : 0);
            Unload(t);
            held -= before - ResidentBytes;
            used2D -= freedSlots;
        }
    }

    /// <summary>
    /// Takes what the users offered since the last call as the textures' <see cref="WorldTexture.Need"/> (a texture nothing offered keeps its last).
    /// </summary>
    public void CommitNeeds()
    {
        foreach (var t in _cache.Values)
        {
            if (float.IsFinite(t.NeedPass)) t.Need = t.NeedPass;
            t.NeedPass = float.PositiveInfinity;
        }
    }

    /// <summary>
    /// Mip streaming's replacements after <see cref="CommitNeeds"/> (<see cref="MipGovernor.Rebalance"/>).
    /// </summary>
    public void Rebalance() => _governor.Rebalance();

    /// <summary>
    /// Releases a resident texture's image and entries and takes its bytes off the count; it comes back when used.
    /// </summary>
    void Unload(WorldTexture t)
    {
        Release(t);
        ResidentBytes -= t.Bytes;
        ResidentCount--;
        Unloads++;
        t.Bytes = 0;
        t.State = WorldTexture.Residency.Unloaded;
    }

    /// <summary>
    /// Frees the texture's bindless entries (after the frames in flight) and its image.
    /// </summary>
    void Release(WorldTexture t)
    {
        if (t.HasA) _gpu.Bindless.Free(BindlessKind.Texture2D, t.IndexA);
        if (t.HasB) _gpu.Bindless.Free(BindlessKind.Texture2D, t.IndexB);
        t.HasA = t.HasB = false;
        if (t.Shared is { } shared)
        {
            Share!.Release(shared);
            t.Shared = null;
        }
        else t.Native?.Dispose();
        t.Native = null;
        Version++;
    }

    #endregion

    #region Loading and decoding

    /// <summary>
    /// The upload steps queued for <see cref="Pump"/>, run in order.
    /// </summary>
    readonly Queue<Action> _steps = new();

    /// <summary>
    /// What each kind of upload step has cost, so <see cref="Pump"/> stops before its budget runs out.
    /// </summary>
    readonly StepCosts _stepCosts = new();

    /// <summary>
    /// The most bytes one upload step copies (512 KB): a larger level is split into slabs of whole rows.
    /// </summary>
    const int SlabBytes = 512 << 10;

    /// <summary>
    /// Inputs held fixed while a texture loads. The same calculation selects stored DDS levels and the top level of a generated ORM.
    /// </summary>
    readonly record struct MipRequest(int Quality, float Need, bool Streaming, float PerDistance, float Bias, int Extra, int LeanSize,
        bool Compact, int Target)
    {
        /// <summary>
        /// The number of top levels to skip for the quality setting, camera footprint and memory pressure.
        /// </summary>
        public int Drop(int width, int height)
        {
            int streamed = Target >= 0 ? Target : MipStreaming.Drop(width, height, Need, Streaming, PerDistance, Bias, Extra, Compact);
            int drop = Math.Max(Math.Max(Quality, streamed), LevelsAbove(width, height, LeanSize));
            return Math.Min(drop, FullChain(width, height) - 1);
        }
    }

    /// <summary>
    /// Reads and decodes the file at <paramref name="path"/>: DDS textures in BC1, BC2, BC3, BC4 or BC5 with a full mip chain go to the GPU as they
    /// are stored (BC4 through a swizzle that shows it as grey; BC5 with red into alpha and <c>Swizzled</c> set so normal decoding rebuilds Z instead
    /// of reading a zero blue channel as -1); the rest is decoded to RGBA8 on the CPU.
    /// </summary>
    static TextureData Load(string path, MipRequest request, float cut)
    {
        string resolved = Content.GameFiles.Resolve(path);
        using var file = File.OpenHandle(resolved, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.SequentialScan);
        Span<byte> magic = stackalloc byte[4];
        if (RandomAccess.Read(file, magic, 0) != 4 || System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(magic) != DdsReader.Magic)
        {
            var rgba = new LoadedTexture([TextureLoader.LoadImageFile(resolved)], null);
            return new TextureData(rgba, null, Swizzled: TextureData.ComputeSwizzled(rgba));
        }

        // The game drops top mips for quality (docs/formats/settings.md). Streaming can drop more. Reading only the kept mips skips
        // three quarters of the file per dropped level (docs/renderer-native.md 8.14). Pooled bytes return here or after the last stored upload.
        DdsFile Keep(DdsFile whole) => TextureQuality.DropTopMips(whole, request.Drop(whole.Width, whole.Height));
        var dds = DdsReader.ReadKept(file, Keep, out var whole, Data.BoundedBytePool.Streaming);
        bool handedOver = false;
        try
        {
            int dropped = whole.MipCount - dds.MipCount;
            AlphaCover.Apply(path, dds, whole, cut);   // before anything reads the levels: a cut-out's mips keep its cover
            bool droppable = TextureQuality.DropTopMips(whole, 1).MipCount < whole.MipCount;
            if (CanUploadCompressed(dds))
            {
                var compressed = StoredTexture(dds, whole, dropped, droppable);
                handedOver = true;
                return compressed;
            }

            var loaded = TextureLoader.FromDds(dds) with { Source = null };
            bool bc5 = dds.Format == DdsFormat.Bc5;
            return new TextureData(loaded, null, dropped, whole.Width, whole.Height, droppable,
                bc5 || TextureData.ComputeSwizzled(loaded), bc5 ? GpuSwizzle.RgZeroR : default);
        }
        finally
        {
            if (!handedOver) Data.BoundedBytePool.Streaming.Return(dds.Data);
        }
    }

    /// <summary>
    /// BC5 stores only X and Y. Map red into alpha and mark it swizzled so decodeNormal rebuilds unit Z.
    /// </summary>
    static TextureData StoredTexture(DdsFile dds, DdsFile whole, int dropped, bool droppable)
    {
        bool swizzled = dds.Format == DdsFormat.Bc5;
        if (!swizzled)
        {
            // Only the level the swizzle test looks at is decoded on the CPU into a pooled buffer.
            int level = 0;
            for (int s = 0; s < dds.Surfaces.Count; s++)
            {
                if (dds.Surfaces[s].Width > 256 || dds.Surfaces[s].Height > 256) continue;

                level = s;
                break;
            }

            swizzled = TestSwizzled(dds, level);
        }

        var viewSwizzle = dds.Format switch
        {
            DdsFormat.Bc4 => GpuSwizzle.RrrOne,
            DdsFormat.Bc5 => GpuSwizzle.RgZeroR,
            _ => default,
        };
        return new TextureData(null, dds, dropped, whole.Width, whole.Height, droppable, swizzled, viewSwizzle);
    }

    /// <summary>
    /// Decodes mip <paramref name="level"/> of <paramref name="dds"/> into a pooled buffer to detect DXT5-swizzled normal maps without LOH churn.
    /// </summary>
    static bool TestSwizzled(DdsFile dds, int level)
    {
        var surface = dds.Surface(0, level);
        int sliceBytes = surface.Length / Math.Max(surface.Depth, 1);
        int pixelBytes = surface.Width * surface.Height * 4;
        byte[] scratch = Data.BoundedBytePool.Streaming.Rent(pixelBytes);
        try
        {
            DdsDecoder.Decode(dds.Format, dds.Masks, dds.SurfaceData(surface)[..sliceBytes], surface.Width, surface.Height,
                scratch.AsSpan(0, pixelBytes));
            return LooksSwizzled(scratch.AsSpan(0, pixelBytes));
        }
        finally
        {
            Data.BoundedBytePool.Streaming.Return(scratch);
        }
    }

    /// <summary>
    /// Top levels to drop for the larger side to be at most <paramref name="size"/> (0: none).
    /// </summary>
    static int LevelsAbove(int width, int height, int size)
    {
        int n = 0;
        if (size > 0) while (Math.Max(width, height) >> n > size) n++;
        return n;
    }

    /// <summary>
    /// Whether a DDS file's blocks can go to the GPU as stored: BC1-BC5 or BC7, one 2D image, a full mip chain down to 1 x 1.
    /// </summary>
    static bool CanUploadCompressed(DdsFile dds) =>
        dds.Format is DdsFormat.Bc1 or DdsFormat.Bc2 or DdsFormat.Bc3 or DdsFormat.Bc4 or DdsFormat.Bc5 or DdsFormat.Bc7
        && !dds.IsCubemap && !dds.IsVolume && dds.ImageCount == 1 && dds.Width > 0 && dds.Height > 0
        && dds.MipCount == 1 + (int)Math.Log2(Math.Max(dds.Width, dds.Height)) && dds.Surfaces.Count == dds.MipCount;

    /// <summary>
    /// The number of levels down to 1 × 1 (the chain VkGl allocated for a texture's level 0).
    /// </summary>
    static int FullChain(int w, int h) => 1 + (int)Math.Floor(Math.Log2(Math.Max(Math.Max(w, h), 1)));

    /// <summary>
    /// The image a decoded file is uploaded into: a stored (S3TC) one with its format and full chain; an RGBA8 one with the full chain, its levels
    /// made by blits when the file's do not reach 1 × 1. Named "owner | file" (the VRAM pie groups by the owner, the VRAM dump lists the file). Any
    /// thread.
    /// </summary>
    TextureDesc DescOf(string path, TextureData data)
    {
        string name = $"{_allocationName} | {Path.GetFileName(path)}";
        if (data.Compressed is { } dds)
        {
            return new TextureDesc(FormatOf(dds.Format), dds.Width, dds.Height, FullChain(dds.Width, dds.Height),
                    Use: TextureUse.Sampled | TextureUse.TransferSrc | TextureUse.TransferDst, Name: name, Streamed: true);
        }

        var levels = data.Rgba!.Levels;
        var top = levels[0];
        return new TextureDesc(InternalFormat.Rgba8, top.Width, top.Height, FullChain(top.Width, top.Height),
            Use: TextureUse.Sampled | TextureUse.TransferSrc | TextureUse.TransferDst, Name: name, Streamed: true);
    }

    /// <summary>
    /// The RGBA8 levels do not reach 1 × 1: the chain is made from level 0 by blits.
    /// </summary>
    static bool GeneratesMips(LoadedTexture tex) => tex.Levels.Count == 1 || tex.Levels[^1].Width > 1 || tex.Levels[^1].Height > 1;

    /// <summary>
    /// The block-compressed format of a DDS format (BC3 for anything not listed).
    /// </summary>
    static InternalFormat FormatOf(DdsFormat format) => format switch
    {
        DdsFormat.Bc1 => InternalFormat.CompressedRgbaS3TcDxt1Ext,
        DdsFormat.Bc2 => InternalFormat.CompressedRgbaS3TcDxt3Ext,
        DdsFormat.Bc4 => InternalFormat.CompressedRedRgtc1,
        DdsFormat.Bc5 => InternalFormat.CompressedRgRgtc2,
        DdsFormat.Bc7 => InternalFormat.CompressedRgbaBptcUnorm,
        _ => InternalFormat.CompressedRgbaS3TcDxt5Ext,
    };

    /// <summary>
    /// The image for <paramref name="t"/>'s upload in GENERAL layout (the transition in the frame's upload commands, before the copies): the one the
    /// worker made (<see cref="IGpuContext.CreateTextureOffThread"/>), else a new one.
    /// </summary>
    GpuTexture Create(WorldTexture t, TextureData data)
    {
        if (data.Image is { } image)
        {
            data.Image = null;
            _gpu.Frame.PreFrame.InitTexture(image);
            return image;
        }
        return _gpu.Frame.PreFrame.CreateTexture(DescOf(t.Path!, data));
    }

    /// <summary>
    /// A stored (S3TC) texture's upload: the image is made with its full chain, each level is filled whole (up to about 512 KB) or in slabs of
    /// whole block rows of about 512 KB, nothing copied twice. Same sampling state as the RGBA8 path; the mip chain is the file's own.
    /// </summary>
    void QueueCompressedUpload(WorldTexture t, TextureData data)
    {
        var dds = data.Compressed!;
        t.Swizzled = data.Swizzled;
        int blockBytes = BlockCompression.BlockBytes(dds.Format);
        GpuTexture? texture = null;
        _steps.Enqueue(() => texture = Create(t, data));
        foreach (var surface in dds.Surfaces)
        {
            var s = surface;
            int blocksPerRow = (s.Width + 3) / 4, blockRows = (s.Height + 3) / 4, rowBytes = blocksPerRow * blockBytes;
            int length = Math.Min(s.Length, rowBytes * blockRows);
            int rowsPerSlab = length <= SlabBytes ? blockRows : Math.Max(1, SlabBytes / rowBytes);
            for (int row = 0; row < blockRows; row += rowsPerSlab)
            {
                int r0 = row, n = Math.Min(rowsPerSlab, blockRows - row);
                _steps.Enqueue(() =>
                {
                    uint height = (uint)Math.Min(n * 4, s.Height - r0 * 4);
                    int bytes = Math.Min(n * rowBytes, length - r0 * rowBytes);
                    using var batch = _gpu.Uploads.Begin();
                    batch.Write(texture!, s.Level, 0, new PixelRect(0, r0 * 4, (uint)s.Width, height),
                        dds.Data.AsSpan(s.Offset + r0 * rowBytes, bytes));
                });
            }
        }
        _steps.Enqueue(() =>
        {
            Publish(t, texture!, data, Math.Min(dds.MipCount, texture!.Desc.Levels), data.ViewSwizzle,
                dds.Surfaces.Sum(s => (long)s.Length));
            Data.BoundedBytePool.Streaming.Return(dds.Data);   // rented by Load; every slab above has been copied to staging
        });
    }

    /// <summary>
    /// A texture's upload as steps of about 512 KB: the image with its full chain, the levels filled in slabs of rows, then the mipmaps. Without
    /// a chain down to 1 × 1 the levels are made from level 0 by linear blits, as VkGl's <c>GenerateMipmap</c> made them (so only level 0 is
    /// uploaded: the blits overwrite the others).
    /// </summary>
    void QueueUpload(WorldTexture t, LoadedTexture tex, bool swizzled, TextureData data)
    {
        t.Swizzled = swizzled;
        var top = tex.Levels[0];
        int chain = FullChain(top.Width, top.Height);
        bool generate = GeneratesMips(tex);
        int uploaded = generate ? 1 : Math.Min(tex.Levels.Count, chain);
        GpuTexture? texture = null;
        _steps.Enqueue(() => texture = Create(t, data));
        for (int level = 0; level < uploaded; level++)
        {
            var img = tex.Levels[level];
            int lv = level, rowBytes = img.Width * 4;
            int rows = Math.Max(1, SlabBytes / rowBytes);
            for (int y = 0; y < img.Height; y += rows)
            {
                int y0 = y, h = Math.Min(rows, img.Height - y);
                _steps.Enqueue(() =>
                {
                    using var batch = _gpu.Uploads.Begin();
                    batch.Write(texture!, lv, 0, new PixelRect(0, y0, (uint)img.Width, (uint)h),
                        img.Pixels.AsSpan(y0 * rowBytes, h * rowBytes));
                });
            }
        }
        _steps.Enqueue(() =>
        {
            if (generate) GenerateMipmaps(_gpu, texture!);
            long bytes = ChainBytes(InternalFormat.Rgba8, top.Width, top.Height, chain);
            Publish(t, texture!, data, generate ? chain : uploaded, data.ViewSwizzle, bytes);
        });
    }

    /// <summary>
    /// Each level from the one above by a linear blit, in the frame's upload commands after the uploads (VkGl's <c>GenerateMipmap</c>).
    /// </summary>
    internal static void GenerateMipmaps(IGpuContext gpu, GpuTexture texture)
    {
        using var batch = gpu.Uploads.Begin();
        batch.Commands.GenerateMips(texture);
    }

    /// <summary>
    /// A texture left the loading state: its file size is no longer counted as in flight.
    /// </summary>
    void Landed(WorldTexture t)
    {
        _inFlight -= t.InFlight;
        t.InFlight = 0;
    }

    /// <summary>
    /// A loaded image became the texture's: resident from now, counted, and the version moved.
    /// </summary>
    void Resident(WorldTexture t, long bytes)
    {
        Landed(t);
        t.EverResident = true;
        t.Bytes = bytes;
        t.State = WorldTexture.Residency.Resident;
        t.LastUsed = Now();
        Version++;
        ResidentBytes += bytes;
        ResidentCount++;
    }

    /// <summary>
    /// Queues <paramref name="data"/>'s upload, stored blocks or RGBA8, counting it as awaited unless it is a coarser replacement.
    /// </summary>
    void QueueUpload(WorldTexture t, TextureData data)
    {
        bool awaited = !t.Replacing || t.Refine;   // AwaitedCount
        if (awaited) _uploadsAwaited++;
        if (data.Compressed is not null) QueueCompressedUpload(t, data);
        else QueueUpload(t, data.Rgba!, data.Swizzled, data);
        if (awaited) _steps.Enqueue(() => _uploadsAwaited--);
    }

    /// <summary>
    /// The new image is about to replace the one the texture has (a reload with another number of top levels, <see cref="Rebalance"/>): the old one
    /// goes (its bindless entries after the frames in flight, as an unload) and its bytes leave the count; <see cref="Resident"/> adds the new.
    /// Records the levels the new image lacks.
    /// </summary>
    void BeginSwap(WorldTexture t, int dropped, bool droppable, int fileWidth, int fileHeight, bool replaced = false)
    {
        if (t.Native is not null)
        {
            Release(t);
            ResidentBytes -= t.Bytes;
            ResidentCount--;
            t.Bytes = 0;
            if (t.State == WorldTexture.Residency.Resident) Swaps++;
        }

        // A generated mask may stay at the same effective size after a quality change while the distance still limits it.
        if (replaced && dropped == t.Dropped && t.Pack is null) t.CannotDrop = true;
        t.CannotDrop |= !droppable;
        if (t.Refine)
        {
            t.Refine = false;
            _governor.Refining--;
        }

        t.Replacing = false;
        t.TooFineSince = 0;
        t.Dropped = dropped;
        t.FileWidth = fileWidth;
        t.FileHeight = fileHeight;
        t.FeedbackFrame = Feedback?.Frames ?? 0;
    }

    /// <summary>
    /// Whether an RGBA8 normal map looks like a "DXT5 normal" (X in alpha): red, green and blue all near the same mean, below 180.
    /// </summary>
    internal static bool LooksSwizzled(RgbaImage image) => LooksSwizzled(image.Pixels);

    /// <summary>
    /// Whether RGBA8 pixel bytes look like a "DXT5 normal" (X in alpha): red, green and blue all near the same mean, below 180.
    /// </summary>
    internal static bool LooksSwizzled(ReadOnlySpan<byte> p)
    {
        long r = 0, g = 0, b = 0;
        for (int i = 0; i < p.Length; i += 4)
        {
            r += p[i];
            g += p[i + 1];
            b += p[i + 2];
        }

        long n = Math.Max(p.Length / 4, 1);
        return b / n < 180 && Math.Abs(r - b) / n < 8 && Math.Abs(g - b) / n < 8;
    }

    /// <summary>
    /// Waits for the running decodes (dropping images made for them), then releases every texture's image.
    /// </summary>
    public void Dispose()
    {
        foreach (var t in _pending)
        {
            t.Pending?.Wait();
            if (t.Pending is { IsCompletedSuccessfully: true, Result.Image: { } unused }) unused.Dispose();   // made on the worker, never uploaded
        }
        foreach (var t in _cache.Values) Release(t);
        ResidentBytes = 0;
    }

    #endregion
}

/// <summary>
/// A decoded texture file: the RGBA8 levels (null for stored S3TC textures after swizzle detection), and the DDS when its blocks are uploaded as
/// they are.
/// </summary>
sealed record TextureData(LoadedTexture? Rgba, DdsFile? Compressed, int Dropped = 0, int FileWidth = 0, int FileHeight = 0, bool Droppable = false,
    bool Swizzled = false, GpuSwizzle ViewSwizzle = default)
{
    /// <summary>
    /// Header-only result for a separate-map set, before any pixels or GPU image have been allocated.
    /// </summary>
    public PbrTexturePack? PreparedPack { get; init; }

    /// <summary>
    /// The image the worker made for it (<see cref="IGpuContext.CreateTextureOffThread"/>), until the upload takes it; null: made on the render
    /// thread.
    /// </summary>
    public GpuTexture? Image { get; set; }

    /// <summary>
    /// Whether an RGBA8 texture looks like a "DXT5 normal" (X in alpha), tested on the worker: the full image can be megabytes.
    /// </summary>
    internal static bool ComputeSwizzled(LoadedTexture rgba) =>
        WorldTextureCache.LooksSwizzled(rgba.Levels.FirstOrDefault(l => l.Width <= 256 && l.Height <= 256) ?? rgba.Levels[0]);
}

/// <summary>
/// The images the world's texture caches share (<see cref="WorldTextureCache.Share"/>): a file the objects, the foliage and the characters all draw
/// is in video memory once at a given number of dropped levels (the VRAM dump of 2026-11-01 held about 150 MB of such copies). An image goes when its
/// last user releases it. Each cache still counts the image's bytes as its own. Render thread only.
/// </summary>
public sealed class TextureShare
{
    /// <summary>
    /// One shared image: its file, texture and users, and what it was loaded as.
    /// </summary>
    internal sealed class Image
    {
        /// <summary>
        /// The file the image was loaded from.
        /// </summary>
        public required string Path;

        /// <summary>
        /// The image.
        /// </summary>
        public required GpuTexture Texture;

        /// <summary>
        /// How many textures use the image; it goes when the last releases it.
        /// </summary>
        public int Refs = 1;

        /// <summary>
        /// The image's view levels, the top levels dropped, the quality level it was asked at, and the file's top size.
        /// </summary>
        public int ViewLevels, Dropped, QualityLevel, FileWidth, FileHeight;

        /// <summary>
        /// The swizzle the image is sampled with.
        /// </summary>
        public GpuSwizzle ViewSwizzle;

        /// <summary>
        /// Whether the image is a swizzled normal map, and whether its file can drop levels.
        /// </summary>
        public bool Swizzled, Droppable;

        /// <summary>
        /// The video memory the image takes, in bytes.
        /// </summary>
        public long Bytes;
    }

    /// <summary>
    /// The shared images by file (case-insensitive).
    /// </summary>
    readonly Dictionary<string, List<Image>> _byPath = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The share of each device's caches.
    /// </summary>
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IGpuContext, TextureShare> Shares = new();

    /// <summary>
    /// The share of the caches on <paramref name="gpu"/>.
    /// </summary>
    public static TextureShare For(IGpuContext gpu) => Shares.GetValue(gpu, _ => new TextureShare());

    /// <summary>
    /// What the sharing caches hold together (each counts a shared image as its own), against which their one high-water mark is kept.
    /// </summary>
    public long ResidentBytes { get; internal set; }

    /// <summary>
    /// The shared images of <paramref name="path"/> (empty when none).
    /// </summary>
    internal IReadOnlyList<Image> Of(string path) => _byPath.TryGetValue(path, out var list) ? list : [];

    /// <summary>
    /// Adds a new image (one user) to the share.
    /// </summary>
    internal void Add(Image e)
    {
        if (!_byPath.TryGetValue(e.Path, out var list)) _byPath[e.Path] = list = [];
        list.Add(e);
    }

    /// <summary>
    /// Drops one user of <paramref name="e"/>: the last one disposes the image and forgets it.
    /// </summary>
    internal void Release(Image e)
    {
        if (--e.Refs > 0) return;
        e.Texture.Dispose();
        if (_byPath.TryGetValue(e.Path, out var list) && list.Remove(e) && list.Count == 0) _byPath.Remove(e.Path);
    }
}