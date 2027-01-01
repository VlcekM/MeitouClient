using System.Collections.Concurrent;
using System.Numerics;
using Meitou.Data;
using Meitou.Data.Gameplay;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Post;
using Silk.NET.Vulkan;
using InternalFormat = Meitou.Game.Rendering.Gpu.InternalFormat;

namespace Meitou.Game.Rendering.Characters;

/// <summary>
/// An inventory icon wanted: the item's record, its <c>material sid</c> ("" none) and the COLOR_DATA it is dyed with ("" undyed), the ids the game's
/// saved icons are named by.
/// </summary>
public readonly record struct IconKey(string Record, string Material, string Colour = "");

/// <summary>
/// A live-dyed inventory icon preview (<see cref="CharacterRenderer.LiveIcon"/>): drawn into a single reused texture with no disk cache writes,
/// updating in place whenever <paramref name="Color1"/> or <paramref name="Color2"/> changes.
/// </summary>
public readonly record struct LiveIconRequest(string Record, string Material, int Color1, int Color2);

/// <summary>
/// The inventory icons the game would draw from an item's mesh (docs/game/ui-screens.md "Item icons"), made here when the game's saved picture is not
/// at hand. An icon is the item's mesh drawn through the item shader into a texture of its own, from the camera <see cref="ItemIconStyle"/> describes
/// and lit from the camera. A worker reads its mesh (<see cref="CharacterContent.IconMeshReady"/>). Once its textures are resident the renderer
/// draws the icon and saves it to <see cref="IconSaveDirectory"/> for later runs.
/// </summary>
internal sealed unsafe partial class CharacterRenderer
{
    /// <summary>
    /// Icons being drawn at once (a small texture each); the others wait their turn.
    /// </summary>
    const int IconsPerFrame = 16;
    /// <summary>
    /// Enhanced icons drawn per frame through the shared supersampled half-float target.
    /// </summary>
    const int EnhancedIconsPerFrame = 4;
    /// <summary>
    /// Icon assets built (their mesh uploaded) in a frame at most.
    /// </summary>
    const int IconAssetsPerFrame = 8;
    /// <summary>
    /// Frames an icon waits for full quality before it can use a coarser picture.
    /// </summary>
    const int IconGiveUpFrames = 300;

    /// <summary>
    /// One item icon (by its <see cref="IconKey"/>): its asset, style, textures and how far its drawing has come.
    /// </summary>
    sealed class IconEntry
    {
        /// <summary>
        /// The item, material and colour the icon is of.
        /// </summary>
        public required IconKey Key;
        /// <summary>
        /// The icon's asset (built in turn, at most <see cref="IconAssetsPerFrame"/> a frame); null until built or when it failed.
        /// </summary>
        public CharacterAsset? Asset;
        /// <summary>
        /// How the item is framed and lit (<see cref="ItemIconStyle"/>), set when the asset is built.
        /// </summary>
        public ItemIconStyle Style = null!;
        /// <summary>
        /// The icon's picture (RGBA8 at the style's texture size, made on first draw) and its depth target (plain icons only).
        /// </summary>
        public GpuTexture? Colour, Depth;
        /// <summary>
        /// <see cref="Colour"/> with a clamped bilinear sampler, as the interface samples it.
        /// </summary>
        public SampledTexture Sampled;
        /// <summary>
        /// The asset could not be made (no mesh): the cell keeps the name.
        /// </summary>
        public volatile bool Failed;
        /// <summary>
        /// The textures were all resident when this frame's materials were written.
        /// </summary>
        public bool TexturesReady;
        /// <summary>
        /// Drawn once with everything resident: it is kept as is.
        /// </summary>
        public volatile bool Settled;
        /// <summary>
        /// The image holds a picture (published to the UI thread).
        /// </summary>
        public volatile bool Drawn;
        /// <summary>
        /// Frames the live dye preview has spent waiting for its textures.
        /// </summary>
        public int Frames;
        /// <summary>
        /// Update when an inventory icon can first fall back, or stop watching an upgrade. Time in the queue counts too.
        /// </summary>
        public long WaitUntil;
        /// <summary>
        /// Zero when idle, otherwise one queue entry, either a fresh request or a check on a load already started.
        /// </summary>
        public int QueueState;
        /// <summary>
        /// The material record it is drawn with (the key's, else the item's first): the picture's file is named by it.
        /// </summary>
        public string MaterialId = "";
    }

    /// <summary>
    /// Shared supersampled scratch targets reused across all enhanced icons (grown on demand instead of allocating one per unsettled icon), given
    /// back when no icon needs them (<see cref="IdleIconTargets"/>).
    /// </summary>
    GpuTexture? _iconLarge, _iconLargeDepth;

    /// <summary>
    /// When an icon was last drawn into <see cref="_iconLarge"/> (<see cref="Environment.TickCount64"/>).
    /// </summary>
    long _iconLargeUsedAt;

    /// <summary>
    /// <see cref="_iconLarge"/> sampled for <see cref="PreviewResolve"/>.
    /// </summary>
    SampledTexture _iconLargeSampled;

    /// <summary>
    /// Samples each way of an enhanced icon (<see cref="EnhancedIcons"/>): drawn once, so 16 samples a pixel cost nothing that matters.
    /// </summary>
    const int IconSupersample = 4;

    /// <summary>
    /// The enhanced icons' resolve: supersampled, averaged by coverage, no tone curve or grade (the icon lighting's values are the picture's).
    /// </summary>
    static readonly PreviewLook IconLook = new(true, IconSupersample, ToneMapOperator.Clamp, 0, false, false);

    /// <summary>
    /// Backing field of <see cref="EnhancedIcons"/>, and whether a change of it has yet to drop the icons made so far.
    /// </summary>
    bool _enhancedIcons, _iconsStale;

    /// <summary>
    /// Icons drawn supersampled (the <c>icons</c> switch's Meitou side) rather than as the game draws them; a change drops the icons made so far,
    /// which are drawn again as they are asked for. Any thread (the drop happens on the render thread's next update).
    /// </summary>
    public bool EnhancedIcons
    {
        get => _enhancedIcons;
        set
        {
            if (_enhancedIcons == value) return;
            _enhancedIcons = value;
            _iconsStale = true;
        }
    }

    /// <summary>
    /// Where a finished icon is saved, as <c>&lt;item&gt;.&lt;material&gt;[.&lt;colour&gt;].png</c> (the game's saved pictures' names,
    /// docs/game/ui-screens.md "Item icons"); null: not saved. The picture is the texture as drawn (a power-of-two size, rows top first, alpha kept),
    /// read back without waiting for the GPU and written on a worker.
    /// </summary>
    public string? IconSaveDirectory { get; set; }

    /// <summary>
    /// The icon pictures being read back for saving, with the GPU frame of their copy (<see cref="IconSaveDirectory"/>).
    /// </summary>
    readonly List<(IconEntry Entry, IGpuReadback Buffer, long Frame)> _iconSaves = [];

    /// <summary>
    /// Every icon asked for, by key (any thread).
    /// </summary>
    readonly ConcurrentDictionary<IconKey, IconEntry> _icons = new();

    /// <summary>
    /// The live-dyed preview icon to render this frame (used by the Meitou UI faction colour picker); null clears and frees its targets.
    /// </summary>
    public LiveIconRequest? LiveIcon { get; set; }

    /// <summary>
    /// The live preview icon texture once drawn (RGBA8, rows bottom-first, draw with <c>flipV: true</c>); null before ready.
    /// </summary>
    public (GpuTexture Texture, SampledTexture Sampled)? LiveIconTexture =>
        _liveIcon is { Drawn: true, Colour: not null } e ? (e.Colour, e.Sampled) : null;

    /// <summary>
    /// Reused entry for <see cref="LiveIcon"/> (never added to <see cref="_icons"/> and never saved to disk).
    /// </summary>
    IconEntry? _liveIcon;

    /// <summary>
    /// The last <see cref="LiveIconRequest"/> whose colours were rendered into <see cref="_liveIcon"/>.
    /// </summary>
    LiveIconRequest _liveIconDrawn;

    /// <summary>
    /// A lookup asks for work. A retry without a new lookup can observe resident textures without keeping them in memory.
    /// </summary>
    const int IconRequested = 1, IconObserving = 2;
    /// <summary>
    /// Outstanding requests in arrival order. Repeated UI lookups share a turn, and retries go to the back.
    /// </summary>
    readonly ConcurrentQueue<IconEntry> _iconRequests = new();
    /// <summary>
    /// The icon of each built icon asset, for posing and drawing the live entries.
    /// </summary>
    readonly Dictionary<CharacterAsset, IconEntry> _iconByAsset = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// The drawn icon of <paramref name="key"/> as a texture (drawn upside down, as the renderer's targets are: show it flipped), once it exists;
    /// asking starts it being made. Any thread.
    /// </summary>
    public bool TryGetIcon(IconKey key, out (GpuTexture Texture, SampledTexture Sampled) icon)
    {
        var entry = _icons.GetOrAdd(key, static k => new IconEntry { Key = k });
        if (!entry.Settled && !entry.Failed && Volatile.Read(ref entry.QueueState) != IconRequested
            && Interlocked.Exchange(ref entry.QueueState, IconRequested) == 0)
        {
            _iconRequests.Enqueue(entry);
        }

        bool drawn = entry.Drawn;
        icon = drawn ? (entry.Colour!, entry.Sampled) : default;
        return drawn;
    }

    /// <summary>
    /// Icons waiting for a turn or for textures to stream in. An idle fallback has no outstanding work.
    /// </summary>
    public int PendingIcons => _iconRequests.Count;

    /// <summary>
    /// The icon texture of <paramref name="key"/> if it has been drawn (no request made).
    /// </summary>
    public bool HasIcon(IconKey key) => _icons.TryGetValue(key, out var e) && e.Drawn;

    /// <summary>
    /// The icon of <paramref name="key"/> was drawn with all its textures resident (not one shown after giving up on them).
    /// </summary>
    public bool IconComplete(IconKey key) => _icons.TryGetValue(key, out var e) && e.Settled;

    /// <summary>
    /// Adds the icons ready to draw after the characters. Only <see cref="DrawIcons"/> draws them, so the world and the shadows skip them.
    /// <see cref="PoseIcons"/> writes their node matrices later in <see cref="Update"/>.
    /// </summary>
    void GatherIcons(Vector3 eye, ref int attachCount)
    {
        if (_iconsStale)
        {
            _iconsStale = false;

            // The queue first: a request made while the icons are dropped stays queued with its entry.
            _iconRequests.Clear();
            DisposeIcons();
            _iconByAsset.Clear();
        }

        // Bound the work even if nothing can draw. Only actual draws use the smaller supersampling budget.
        int turns = Math.Min(_iconRequests.Count, IconsPerFrame);
        int draws = EnhancedIcons ? EnhancedIconsPerFrame : IconsPerFrame;
        int builds = IconAssetsPerFrame;
        while (turns-- > 0 && draws > 0 && _iconRequests.TryDequeue(out var entry))
        {
            if (entry.Settled || !_icons.TryGetValue(entry.Key, out var current) || current != entry) continue;
            var asset = entry.Asset ?? PrepareIcon(entry, ref builds);
            if (asset is null || !ReadyToDraw(entry, asset)) continue;

            AddIconDraw(asset, eye, ref attachCount);
            draws--;
        }

        GatherLiveIcon(eye, ref attachCount);
    }

    /// <summary>
    /// Keeps the request queued until its mesh is ready and there is room to upload it.
    /// </summary>
    CharacterAsset? PrepareIcon(IconEntry entry, ref int builds)
    {
        if (builds == 0 || _content.Database.Find(entry.Key.Record) is { } record && !_content.IconMeshReady(record))
        {
            _iconRequests.Enqueue(entry);
            return null;
        }

        builds--;
        BuildIconAsset(entry);
        return entry.Asset;
    }

    /// <summary>
    /// A fallback needs no source textures while the guard prevents refinement. It can still finish from another user's full mips.
    /// A fresh lookup after pressure ends requests full quality again (#3532).
    /// </summary>
    bool ReadyToDraw(IconEntry entry, CharacterAsset asset)
    {
        bool requested = Interlocked.Exchange(ref entry.QueueState, 0) == IconRequested;
        bool deferUpgrade = entry.Drawn && Guard?.Pressure == true;
        bool active = requested && !deferUpgrade;
        entry.TexturesReady = IconTexturesReady(asset, active, out bool loading);

        // Renew the wait for an upgrade, but never postpone the first fallback.
        if (active && (entry.WaitUntil == 0 || entry.Drawn)) entry.WaitUntil = _updateStamp + IconGiveUpFrames;
        bool fallback = !entry.Drawn && _updateStamp >= entry.WaitUntil;
        if ((entry.TexturesReady || fallback) && !AlphaPending(asset.Parts[0].Material)) return true;
        if (deferUpgrade) return false;

        // Watch for a single lookup's asynchronous result unless a concurrent lookup has already queued the next turn.
        if ((loading || _updateStamp < entry.WaitUntil) && Interlocked.CompareExchange(ref entry.QueueState, IconObserving, 0) == 0)
        {
            _iconRequests.Enqueue(entry);
        }

        return false;
    }

    /// <summary>
    /// Whether all maps are at full quality (missing files count as ready), and whether a load is in flight, even past the timeout.
    /// Only active requests ask for the finest mips. A distant wearer of the same item may otherwise leave the saved icon blurry (#3039).
    /// </summary>
    static bool IconTexturesReady(CharacterAsset asset, bool request, out bool loading)
    {
        loading = false;
        bool ready = true;
        foreach (var t in asset.Parts[0].Material.Tex)
        {
            if (t is null || t.State == WorldTexture.Residency.Missing) continue;

            if (request) t.RequestFullQuality();
            if (t.State == WorldTexture.Residency.Loading || t.Replacing) loading = true;
            if (t.Native is null || t.Dropped > t.QualityDrop) ready = false;
        }

        return ready;
    }

    /// <summary>
    /// Updates and gathers the single reused <see cref="_liveIcon"/> preview entry when <see cref="LiveIcon"/> is set.
    /// </summary>
    void GatherLiveIcon(Vector3 eye, ref int attachCount)
    {
        if (LiveIcon is not { } req)
        {
            DisposeLiveIcon();
            return;
        }

        bool itemChanged = _liveIcon is null
            || _liveIcon.Key.Record != req.Record
            || _liveIcon.Key.Material != req.Material;
        if (itemChanged)
        {
            if (_content.Database.Find(req.Record) is not { } record || !_content.IconMeshReady(record)) return;

            DisposeLiveIcon();
            _liveIcon = new IconEntry { Key = new IconKey(req.Record, req.Material, ItemColours.CustomId(req.Color1, req.Color2)) };
            BuildIconAsset(_liveIcon);
            if (_liveIcon.Failed)
            {
                _liveIcon = null;
                return;
            }
            _liveIconDrawn = default;
        }

        if (_liveIcon?.Asset is not { } asset) return;

        bool colourChanged = !_liveIcon.Settled || _liveIconDrawn != req;
        if (!colourChanged) return;

        var mat = asset.Parts[0].Material;
        mat.Colour1 = new Vector4(Meitou.Data.Characters.CharacterAppearance.Rgb(req.Color1), 0f);
        mat.Colour2 = new Vector4(Meitou.Data.Characters.CharacterAppearance.Rgb(req.Color2), 0f);

        // WriteMaterials rewrites only a stale record: without this the icon was redrawn in its old colour.
        asset.MarkStale(mat);
        _liveIcon.TexturesReady = IconTexturesReady(asset, request: true, out _);
        _liveIcon.Settled = false;
        AddIconDraw(asset, eye, ref attachCount);
    }

    /// <summary>
    /// Reserves a portrait-only draw and one attachment matrix for an inventory icon or the live dye preview.
    /// </summary>
    void AddIconDraw(CharacterAsset asset, Vector3 eye, ref int attachCount)
    {
        if (_liveCount == _live.Length) Array.Resize(ref _live, _liveCount * 2);
        ref var l = ref _live[_liveCount++];
        l = default;
        l.Asset = asset;
        l.World = Matrix4x4.Identity;
        l.Centre = eye;
        l.Radius = 1;
        l.PortraitOnly = true;
        l.AttachBase = attachCount;
        attachCount += 1;
    }

    /// <summary>
    /// Releases the reused <see cref="_liveIcon"/> targets and removes its asset lookup.
    /// </summary>
    void DisposeLiveIcon()
    {
        if (_liveIcon is null) return;
        if (_liveIcon.Asset is { } asset) _iconByAsset.Remove(asset);
        _liveIcon.Colour?.Dispose();
        _liveIcon.Depth?.Dispose();
        _liveIcon = null;
        _liveIconDrawn = default;
    }

    /// <summary>
    /// Builds the icon's asset from its item record, material and dye; marks the entry failed when the item or its mesh is missing.
    /// </summary>
    void BuildIconAsset(IconEntry entry)
    {
        var item = _content.Database.Find(entry.Key.Record);
        if (item is null)
        {
            entry.Failed = true;
            return;
        }

        var spec = _content.IconMaterialOf(item, entry.Key.Material);
        entry.MaterialId = spec?.StringId ?? "";
        entry.Style = ItemIconStyle.Of(item, spec);
        entry.Asset = _content.BuildIcon(item, spec, ItemColours.Find(_content.Database, entry.Key.Colour));
        if (entry.Asset is null)
        {
            entry.Failed = true;
            return;
        }

        _iconByAsset[entry.Asset] = entry;
    }

    /// <summary>
    /// Sets each icon's node matrix in the attachment table (the part is not skinned: its model matrix is the node's). Called in <see cref="Update"/>
    /// after the poses.
    /// </summary>
    void PoseIcons()
    {
        for (int i = 0; i < _liveCount; i++)
        {
            if (_live[i].Asset.IsIcon)
                _attach[_live[i].AttachBase] = _iconByAsset[_live[i].Asset].Style.Matrices().Model;
        }
    }

    /// <summary>
    /// Draws the icons gathered this frame, each into its own texture (after <see cref="Update"/>, outside any pass).
    /// </summary>
    public void DrawIcons()
    {
        WriteSavedIcons();
        for (int i = 0; i < _liveCount; i++)
        {
            if (!_live[i].Asset.IsIcon) continue;
            var entry = _iconByAsset[_live[i].Asset];
            bool isLive = ReferenceEquals(entry, _liveIcon);

            // A fallback uses the plain target. The final inventory picture uses the chosen mode even after the timeout.
            bool large = EnhancedIcons && (isLive ? entry.Frames <= IconGiveUpFrames : entry.TexturesReady);
            DrawIcon(entry, i, large, save: !isLive && entry.TexturesReady && IconSaveDirectory is not null && entry.MaterialId.Length > 0);

            // Shown once its textures were all resident (before that it would show stand-ins), or after a while if they never are (the video memory
            // guard keeps them out).
            if (isLive)
            {
                if (entry.TexturesReady || ++entry.Frames > IconGiveUpFrames) entry.Drawn = true;
                if (entry.TexturesReady && LiveIcon is { } req)
                {
                    entry.Settled = true;
                    _liveIconDrawn = req;
                }
                continue;
            }

            // A plain draw needs depth only for this frame, even if the memory guard delays the final draw.
            entry.Depth?.Dispose();
            entry.Depth = null;
            entry.Drawn = true;
            if (!entry.TexturesReady) continue;

            entry.Settled = true;
        }

        IdleIconTargets();
    }

    /// <summary>
    /// Releases the shared supersampled targets (48 MB once a bag and a long weapon were drawn) when no icon waits to be drawn: at once while video
    /// memory is short, else after the portraits' <see cref="PortraitHdrIdleMs"/>.
    /// </summary>
    void IdleIconTargets()
    {
        if (_iconLarge is null || LiveIcon is not null || !_iconRequests.IsEmpty) return;
        if (Guard?.Pressure != true && Environment.TickCount64 - _iconLargeUsedAt < PortraitHdrIdleMs) return;

        DisposeIconTargets();
    }

    /// <summary>
    /// Frees the shared supersampled targets.
    /// </summary>
    void DisposeIconTargets()
    {
        _iconLarge?.Dispose();
        _iconLargeDepth?.Dispose();
        (_iconLarge, _iconLargeDepth) = (null, null);
    }

    /// <summary>
    /// Draws the icon at <paramref name="index"/>, making its targets on first use. <paramref name="large"/> selects supersampling and resolve.
    /// <paramref name="save"/> also copies the picture into a read-back buffer.
    /// </summary>
    void DrawIcon(IconEntry entry, int index, bool large, bool save)
    {
        var (w, h) = entry.Style.TextureSize;
        if (entry.Colour is null)
        {
            entry.Colour = Gpu.CreateTexture(new TextureDesc(InternalFormat.Rgba8, w, h,
                Use: TextureUse.Sampled | TextureUse.ColourTarget | TextureUse.TransferSrc, Name: $"icon {entry.Key.Record}"));
            entry.Sampled = new SampledTexture(Gpu.Samplers.Get(SamplerDesc.Clamped(TextureMinFilter.Linear, TextureMagFilter.Linear)),
                entry.Colour.View());
        }

        // Enhanced: drawn into a shared half-float scratch target IconSupersample times larger, then resolved into the icon (coverage-weighted, so
        // the edges blend into the transparent background).
        if (large) EnsureSharedIconTargets(w, h);
        if (!large && entry.Depth is null)
        {
            entry.Depth = Gpu.CreateTexture(new TextureDesc(InternalFormat.DepthComponent24, w, h, Use: TextureUse.DepthTarget,
                    Name: $"icon depth {entry.Key.Record}"));
        }

        int s = large ? IconSupersample : 1;
        var cmd = Gpu.BeginNative("item icon");
        var target = large ? PassTargets.Of(_iconLarge, _iconLargeDepth) : PassTargets.Of(entry.Colour, entry.Depth);
        cmd.BeginRendering(new RenderingDesc(target.Colour, target.Depth with { Load = LoadOp.Clear, DepthClear = 1f }, target.Width, target.Height));
        Gpu.BeginHostPass(cmd, target, DrawState.Scene(target.Formats));
        var rect = new PixelRect(0, 0, (uint)(w * s), (uint)(h * s));
        cmd.Clear(true, default, true, 1, rect);
        Gpu.SetPassViewport(new PixelViewport(0, 0, w * s, h * s, 0, 1), rect);
        var (_, view, projection) = entry.Style.Matrices();
        var eye = new Vector3(0, 0, entry.Style.Distance);
        _portraitLive = index;
        try
        {
            DrawView(new ViewConstants { ViewProjection = view * projection, Eye = eye, LightDir = Vector3.UnitZ, FogDistance = -1 }, eye, []);
        }
        finally
        {
            _portraitLive = -1;
        }

        Gpu.EndHostPass(cmd);
        cmd.EndRendering();
        if (large)
        {
            Gpu.EndNative(cmd);
            _preview ??= new PreviewResolve(Gpu);
            _preview.Run(_iconLargeSampled, entry.Colour, IconLook, [new PixelRect(0, 0, (uint)w, (uint)h)]);
            cmd = Gpu.BeginNative("item icon readback");
        }
        if (save)
        {
            var buffer = Gpu.CreateReadback((ulong)(w * h * 4), $"icon readback {entry.Key.Record}");
            cmd.Order();
            cmd.CopyTextureToBuffer(entry.Colour, 0, 0, new PixelRect(0, 0, (uint)w, (uint)h), buffer.Handle, 0);
            cmd.Order();
            _iconSaves.Add((entry, buffer, Gpu.Frame.Number));
        }
        Gpu.EndNative(cmd);
    }

    /// <summary>
    /// Writes the icons whose read-back frame has completed (render thread; the PNG is encoded and written on a worker).
    /// </summary>
    void WriteSavedIcons()
    {
        for (int k = _iconSaves.Count - 1; k >= 0; k--)
        {
            var (entry, buffer, frame) = _iconSaves[k];
            if (!Gpu.FrameCompleted(frame)) continue;
            _iconSaves.RemoveAt(k);
            var (w, h) = entry.Style.TextureSize;
            byte[] pixels = buffer.Read(0, (ulong)(w * h * 4)).ToArray();
            buffer.Dispose();
            string name = $"{entry.Key.Record}.{entry.MaterialId}{(entry.Key.Colour.Length > 0 ? "." + entry.Key.Colour : "")}.png";
            if (IconSaveDirectory is not { } directory) continue;
            string path = Path.Combine(directory, name);
            BackgroundWork.Run(() =>
            {
                try
                {
                    // The texture's rows start at the bottom (as every target's); a PNG's at the top.
                    var rows = new byte[pixels.Length];
                    for (int y = 0; y < h; y++) pixels.AsSpan((h - 1 - y) * w * 4, w * 4).CopyTo(rows.AsSpan(y * w * 4));
                    Directory.CreateDirectory(directory);
                    string temporary = path + ".tmp";
                    Data.Textures.PngWriter.Write(temporary, w, h, rows);
                    File.Move(temporary, path, overwrite: true);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // not cached: the next run draws it again
                }

                return true;
            });
        }
    }

    /// <summary>
    /// Ensures the shared supersampled icon scratch targets are at least <paramref name="w"/> × <paramref name="h"/> destination pixels.
    /// </summary>
    void EnsureSharedIconTargets(int w, int h)
    {
        _iconLargeUsedAt = Environment.TickCount64;
        int needW = w * IconSupersample, needH = h * IconSupersample;
        if (_iconLarge is not null && _iconLarge.Desc.Width >= needW && _iconLarge.Desc.Height >= needH) return;

        int targetW = Math.Max(w, _iconLarge is not null ? _iconLarge.Desc.Width / IconSupersample : 0);
        int targetH = Math.Max(h, _iconLarge is not null ? _iconLarge.Desc.Height / IconSupersample : 0);
        DisposeIconTargets();
        (_iconLarge, _iconLargeDepth, _iconLargeSampled) = PreviewResolve.Targets(Gpu, targetW, targetH, IconLook, "icon large shared",
            streamed: true);
    }

    /// <summary>
    /// Frees the read-backs and every icon's targets.
    /// </summary>
    void DisposeIcons()
    {
        foreach (var save in _iconSaves) save.Buffer.Dispose();
        _iconSaves.Clear();
        DisposeLiveIcon();
        DisposeIconTargets();
        foreach (var entry in _icons.Values)
        {
            entry.Colour?.Dispose();
            entry.Depth?.Dispose();
        }
        _icons.Clear();
    }
}