using System.Collections.Concurrent;
using System.Numerics;
using Meitou.Data.Textures;
using Meitou.Data.Ui;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Overlays;
using Silk.NET.Vulkan;

namespace Meitou.Game.Rendering.Ui;

/// <summary>
/// Shared GPU store for UI textures, opacity masks, async file icons, rendered mesh icons, and mouse pointers.
/// Owned by <see cref="PlayerInterface"/> so <see cref="Ui.Hud.HudComposer"/> (<see cref="MeitouUiRenderer"/>) can sample all UI art and
/// pointers while <see cref="UiPainter"/> is created lazily only when <see cref="UiMode.Faithful"/> is active.
/// </summary>
public sealed class UiTextureStore : IDisposable
{
    #region Types

    /// <summary>
    /// Which texels of an uploaded texture are fully opaque (alpha 255), for <see cref="UiPainter.OpaqueCoverage"/>.
    /// </summary>
    internal sealed class OpacityMask
    {
        /// <summary>
        /// Texture dimensions in texels.
        /// </summary>
        readonly int _width, _height;

        /// <summary>
        /// Bitset of fully opaque texels (bit set when alpha == 255).
        /// </summary>
        readonly ulong[] _bits;

        /// <summary>
        /// Cached <see cref="Covers"/> answers by clamped texel rectangle.
        /// </summary>
        readonly Dictionary<(int, int, int, int), bool> _answers = [];

        /// <summary>
        /// Cached <see cref="Core"/> answers by clamped texel rectangle.
        /// </summary>
        readonly Dictionary<(int, int, int, int), UiRect?> _cores = [];

        /// <summary>
        /// Builds the opacity bitset from <paramref name="image"/>'s alpha channel.
        /// </summary>
        public OpacityMask(RgbaImage image)
        {
            (_width, _height) = (image.Width, image.Height);
            int pixels = _width * _height;
            _bits = new ulong[(pixels + 63) >> 6];
            for (int i = 0; i < pixels; i++)
            {
                if (image.Pixels[i * 4 + 3] == 255) _bits[i >> 6] |= 1UL << (i & 63);
            }
        }

        /// <summary>
        /// Clamps <paramref name="source"/> to texel bounds for cache lookup.
        /// </summary>
        (int X0, int Y0, int X1, int Y1) KeyOf(UiRect source) =>
            (Math.Max(0, (int)MathF.Floor(source.X)), Math.Max(0, (int)MathF.Floor(source.Y)),
                Math.Min(_width, (int)MathF.Ceiling(source.X + source.Width)), Math.Min(_height, (int)MathF.Ceiling(source.Y + source.Height)));

        /// <summary>
        /// Whether every texel of <paramref name="source"/> is opaque (false for an empty rectangle).
        /// </summary>
        public bool Covers(UiRect source)
        {
            var key = KeyOf(source);
            if (_answers.TryGetValue(key, out bool known)) return known;

            bool opaque = key.X1 > key.X0 && key.Y1 > key.Y0;
            for (int y = key.Y0; opaque && y < key.Y1; y++)
            {
                for (int x = key.X0; x < key.X1; x++)
                {
                    int i = y * _width + x;
                    if ((_bits[i >> 6] & 1UL << (i & 63)) == 0)
                    {
                        opaque = false;
                        break;
                    }
                }
            }

            return _answers[key] = opaque;
        }

        /// <summary>
        /// The largest rectangle of opaque texels inside <paramref name="source"/>, inset one texel so bilinear taps never reach a translucent
        /// neighbour; null when none is left.
        /// </summary>
        public UiRect? Core(UiRect source)
        {
            var key = KeyOf(source);
            if (_cores.TryGetValue(key, out var known)) return known;

            int w = key.X1 - key.X0;
            int h = key.Y1 - key.Y0;
            UiRect? best = null;
            if (w > 2 && h > 2)
            {
                var heights = new int[w];
                var stack = new Stack<int>();
                long bestArea = 0;
                for (int row = 0; row < h; row++)
                {
                    for (int x = 0; x < w; x++)
                    {
                        int i = (key.Y0 + row) * _width + key.X0 + x;
                        heights[x] = (_bits[i >> 6] & 1UL << (i & 63)) != 0 ? heights[x] + 1 : 0;
                    }

                    stack.Clear();
                    for (int x = 0; x <= w; x++)
                    {
                        int at = x == w ? 0 : heights[x];
                        while (stack.Count > 0 && heights[stack.Peek()] >= at)
                        {
                            int top = heights[stack.Pop()];
                            int left = stack.Count > 0 ? stack.Peek() + 1 : 0;
                            long area = (long)top * (x - left);
                            if (area > bestArea)
                            {
                                bestArea = area;
                                best = new UiRect(key.X0 + left, key.Y0 + row - top + 1, x - left, top);
                            }
                        }

                        stack.Push(x);
                    }
                }

                if (best is { } found)
                    best = found.Width > 2 && found.Height > 2 ? new UiRect(found.X + 1, found.Y + 1, found.Width - 2, found.Height - 2) : null;
            }

            return _cores[key] = best;
        }
    }

    #endregion

    #region Fields & Construction

    /// <summary>
    /// Overlay providing the GPU device, render target, and pointer batching.
    /// </summary>
    readonly DebugOverlay _overlay;

    /// <summary>
    /// MyGUI resources (skins, image sets, pointers).
    /// </summary>
    readonly MyGuiResources _resources;

    /// <summary>
    /// Resolves a game file name to an on-disk path; null when missing.
    /// </summary>
    readonly Func<string, string?> _resolve;

    /// <summary>
    /// Owned textures loaded from files or uploaded images, by name.
    /// </summary>
    readonly Dictionary<string, (GpuTexture Texture, SampledTexture Sampled)> _textures = new(StringComparer.Ordinal);

    /// <summary>
    /// Skin atlas borrowed from the native HUD. Its owner outlives this store and keeps it resident across Faithful texture releases.
    /// </summary>
    readonly (GpuTexture Texture, SampledTexture Sampled)? _hudAtlas;

    /// <summary>
    /// Faithful occlusion data built from the same pixels the HUD uploaded during loading.
    /// </summary>
    readonly OpacityMask? _hudMask;

    /// <summary>
    /// External GPU textures registered by the host (e.g. live portraits); not owned.
    /// </summary>
    readonly Dictionary<string, (GpuTexture Texture, SampledTexture Sampled)> _external = new(StringComparer.Ordinal);

    /// <summary>
    /// Opacity masks for uploaded textures, by name.
    /// </summary>
    readonly Dictionary<string, OpacityMask> _masks = new(StringComparer.Ordinal);

    /// <summary>
    /// Prefetched S3TC DDS files waiting for first upload, by name.
    /// </summary>
    readonly Dictionary<string, Task<DdsFile?>> _stored = new(StringComparer.Ordinal);

    /// <summary>
    /// Whether skin atlases were cleared via <see cref="ReleaseTextures"/> and must be reloaded before Faithful skin drawing.
    /// </summary>
    internal bool SkinsReleased { get; private set; }

    /// <summary>
    /// Cached <c>ResourceImageSet</c> entries resolved from <see cref="_cachedImageResources"/>, avoiding repeated XML scans per frame.
    /// </summary>
    readonly Dictionary<(string ImageSet, string Group, string Name, int Frame), MyGuiImage?> _imageCache = [];

    /// <summary>
    /// The <see cref="MyGuiResources"/> instance <see cref="_imageCache"/> and <see cref="_sampledImageCache"/> were built from.
    /// </summary>
    MyGuiResources? _cachedImageResources;

    /// <summary>
    /// Cached sampled sprites for non-volatile <c>ResourceImageSet</c> entries, keyed by image set, group, name, and frame.
    /// </summary>
    readonly Dictionary<(string ImageSet, string Group, string Name, int Frame), (SampledTexture Sampled, Vector4 Uv, float Width, float Height)>
        _sampledImageCache = [];

    /// <summary>
    /// <see cref="TextureVersion"/> when <see cref="_sampledImageCache"/> was last validated.
    /// </summary>
    int _sampledImageVersion = -1;

    /// <summary>
    /// Monotonic counter incremented whenever textures change (for <see cref="UiPainter"/> recording cache invalidation).
    /// </summary>
    internal int TextureVersion { get; private set; }

    /// <summary>
    /// Render target of the underlying overlay.
    /// </summary>
    internal GpuTexture? Target => _overlay.Target;

    /// <summary>
    /// Creates a shared UI texture, icon, and pointer store on <paramref name="overlay"/>'s GPU device.
    /// </summary>
    public UiTextureStore(DebugOverlay overlay, MyGuiResources resources, Func<string, string?> resolve)
    {
        _overlay = overlay;
        _resources = resources;
        _resolve = resolve;
    }

    /// <summary>
    /// Shares the native HUD upload so the first MyGUI sprite does not decode and upload the mod-resolved atlas a second time.
    /// </summary>
    internal UiTextureStore(DebugOverlay overlay, MyGuiResources resources, Func<string, string?> resolve, MeitouAtlas atlas, RgbaImage? image)
        : this(overlay, resources, resolve)
    {
        if (atlas.Texture is not { } texture || image is null) return;

        _hudAtlas = (texture, atlas.Atlas);
        _hudMask = new OpacityMask(image);
    }

    #endregion

    #region Textures

    /// <summary>
    /// Registers an externally owned GPU texture under <paramref name="name"/>.
    /// </summary>
    public void SetTexture(string name, GpuTexture texture, SampledTexture sampled)
    {
        if (texture.IsDisposed)
        {
            ClearTexture(name);
            return;
        }

        if (_external.TryGetValue(name, out var given) && given.Texture == texture && given.Sampled == sampled) return;
        _external[name] = (texture, sampled);
        TextureVersion++;
    }

    /// <summary>
    /// Removes an externally owned GPU texture registered under <paramref name="name"/> so UI passes no longer sample it.
    /// </summary>
    public void ClearTexture(string name)
    {
        if (_external.Remove(name)) TextureVersion++;
    }

    /// <summary>
    /// Returns a live externally owned texture for <paramref name="name"/>, evicting any entry whose owner has already disposed it.
    /// </summary>
    bool TryGetExternal(string name, out (GpuTexture Texture, SampledTexture Sampled) given)
    {
        if (_external.TryGetValue(name, out given))
        {
            if (!given.Texture.IsDisposed) return true;
            _external.Remove(name);
            TextureVersion++;
        }

        given = default;
        return false;
    }

    /// <summary>
    /// Uploads <paramref name="image"/> under <paramref name="name"/>; the store owns the GPU texture.
    /// </summary>
    public void SetImage(string name, RgbaImage image, bool srgb = true) => Upload(name, image, srgb);

    /// <summary>
    /// Uploads an embedded image once per store. Missing resources leave the texture absent.
    /// </summary>
    internal bool EnsureEmbeddedImage(string name, string resource, bool srgb = true)
    {
        if (HasTexture(name)) return true;

        using var stream = typeof(UiTextureStore).Assembly.GetManifestResourceStream(resource);
        if (stream is null) return false;

        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        SetImage(name, TextureLoader.LoadImage(bytes.ToArray()), srgb);

        return true;
    }

    /// <summary>
    /// Whether <paramref name="name"/> is resident in the store.
    /// </summary>
    public bool HasTexture(string name) => TryGetSkinTexture(name, out _) || TryGetExternal(name, out _);

    /// <summary>
    /// Whether <paramref name="name"/> is currently resident as an owned texture (used by async icon loading).
    /// </summary>
    internal bool HasOwnedTexture(string name) => _textures.ContainsKey(name);

    /// <summary>
    /// Retrieves a resident file or image texture, including the shared HUD atlas, without loading it from disk.
    /// </summary>
    internal bool TryGetSkinTexture(string name, out (GpuTexture Texture, SampledTexture Sampled) texture)
    {
        if (_textures.TryGetValue(name, out texture)) return true;
        if (name != MeitouAtlas.FileName || _hudAtlas is not { } atlas) return false;

        texture = atlas;
        return true;
    }

    /// <summary>
    /// Attempts to retrieve the opacity mask for <paramref name="name"/>.
    /// </summary>
    internal bool TryGetMask(string name, out OpacityMask mask)
    {
        if (_masks.TryGetValue(name, out mask!)) return true;
        if (name != MeitouAtlas.FileName || _hudMask is null) return false;

        mask = _hudMask;
        return true;
    }

    /// <summary>
    /// Frees texture <paramref name="name"/> if owned.
    /// </summary>
    public void Forget(string name)
    {
        if (_textures.Remove(name, out var t)) t.Texture.Dispose();
        _masks.Remove(name);
        TextureVersion++;
    }

    /// <summary>
    /// Frees every owned texture (keeping external textures registered via <see cref="SetTexture"/>).
    /// </summary>
    public void ReleaseTextures()
    {
        foreach (var t in _textures.Values) t.Texture.Dispose();
        _textures.Clear();
        _masks.Clear();
        SkinsReleased = true;
        TextureVersion++;
    }

    /// <summary>
    /// Reloads all MyGUI skin atlas textures after <see cref="ReleaseTextures"/> (or on first Faithful painter creation).
    /// </summary>
    internal void LoadSkinTextures()
    {
        var names = _resources.Skins.Values.Select(s => s.Texture).Where(s => s.Length > 0).Distinct();
        foreach (string name in names) LoadTexture(name);
        SkinsReleased = false;
    }

    /// <summary>
    /// Returns the resident texture <paramref name="name"/> or loads and uploads it from disk/rendered icons.
    /// </summary>
    internal (GpuTexture Texture, SampledTexture Sampled) LoadTexture(string name)
    {
        if (TryGetExternal(name, out var given) || TryGetSkinTexture(name, out given)) return given;

        bool icon = name.StartsWith(UiPainter.RenderedIconPrefix, StringComparison.Ordinal)
            || name.StartsWith(UiPainter.RenderedBuildingIconPrefix, StringComparison.Ordinal);
        if (icon && RenderedIcons?.Invoke(name) is { } rendered) return rendered;

        string path = _resolve(name) ?? throw new FileNotFoundException($"MyGUI texture not found: {name}");
        if (_stored.Remove(name, out var reading) && reading.Result is { } dds) return UploadStored(name, dds);
        if (path.EndsWith(".dds", StringComparison.OrdinalIgnoreCase) && ReadStoredTop(path) is { } top) return UploadStored(name, top);
        return Upload(name, TextureLoader.LoadFile(path, allMips: false).Levels[0]);
    }

    /// <summary>
    /// Starts background S3TC DDS prefetching for <paramref name="names"/>.
    /// </summary>
    public void Prefetch(IEnumerable<string> names)
    {
        foreach (string name in names.Distinct(StringComparer.Ordinal))
        {
            if (!name.EndsWith("GUI_Map.dds", StringComparison.OrdinalIgnoreCase)
                && !HasTexture(name) && !_stored.ContainsKey(name)
                && _resolve(name) is { } path
                && path.EndsWith(".dds", StringComparison.OrdinalIgnoreCase))
            {
                _stored[name] = Task.Run(() => ReadStored(path));
            }
        }
    }

    /// <summary>
    /// Resolves a named texture to a <see cref="SampledTexture"/> and pixel dimensions; returns null when missing or not yet ready.
    /// </summary>
    internal (SampledTexture Sampled, int Width, int Height)? TryGetTextureSampled(string textureName)
    {
        try
        {
            if (textureName.StartsWith(IconPrefix, StringComparison.Ordinal))
            {
                string path = textureName[IconPrefix.Length..];
                return IconReady(path) && _textures.TryGetValue(textureName, out var iconTex)
                    ? (iconTex.Sampled, (int)iconTex.Texture.Desc.Width, (int)iconTex.Texture.Desc.Height)
                    : null;
            }

            if (textureName.StartsWith(UiPainter.RenderedIconPrefix, StringComparison.Ordinal) && !RenderedIconReady(textureName))
                return null;

            var loaded = LoadTexture(textureName);
            return (loaded.Sampled, (int)loaded.Texture.Desc.Width, (int)loaded.Texture.Desc.Height);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// Resolves a widget's image properties using cached <c>ResourceImageSet</c> lookups where possible.
    /// </summary>
    internal MyGuiImage? ResolveImage(MyGuiResources resources, IReadOnlyDictionary<string, string> properties)
    {
        if (properties.ContainsKey("ImageTexture")
            || !properties.TryGetValue("ImageResource", out var imageSet)
            || !properties.TryGetValue("ImageGroup", out var group)
            || !properties.TryGetValue("ImageName", out var name))
        {
            return MyGuiImages.Resolve(resources, properties);
        }

        int frame = int.TryParse(properties.GetValueOrDefault("ImageFrame"), System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture, out int f)
            ? f
            : 0;
        return ResolveImage(resources, imageSet, group, name, frame);
    }

    /// <summary>
    /// Resolves a named MyGUI <c>ResourceImageSet</c> entry with per-store caching so repeated marker and icon lookups skip XML traversal.
    /// </summary>
    internal MyGuiImage? ResolveImage(MyGuiResources resources, string imageSet, string group, string name, int frame = 0)
    {
        if (!ReferenceEquals(resources, _cachedImageResources))
        {
            _cachedImageResources = resources;
            _imageCache.Clear();
            _sampledImageCache.Clear();
        }

        var key = (imageSet, group, name, frame);
        if (_imageCache.TryGetValue(key, out var cached)) return cached;

        var props = new Dictionary<string, string>(4, StringComparer.Ordinal)
        {
            ["ImageResource"] = imageSet,
            ["ImageGroup"] = group,
            ["ImageName"] = name,
        };
        if (frame != 0) props["ImageFrame"] = frame.ToString(System.Globalization.CultureInfo.InvariantCulture);

        return _imageCache[key] = MyGuiImages.Resolve(resources, props);
    }

    /// <summary>
    /// Resolves a named MyGUI <c>ResourceImageSet</c> entry to a <see cref="SampledTexture"/>, normalized UV bounds, and pixel dimensions.
    /// </summary>
    internal (SampledTexture Sampled, Vector4 Uv, float Width, float Height)? TryResolveImageSampled(
        MyGuiResources resources, string imageSet, string group, string name, int frame = 0)
    {
        if (!ReferenceEquals(resources, _cachedImageResources))
        {
            _cachedImageResources = resources;
            _imageCache.Clear();
            _sampledImageCache.Clear();
        }

        if (_sampledImageVersion != TextureVersion)
        {
            _sampledImageCache.Clear();
            _sampledImageVersion = TextureVersion;
        }

        var key = (imageSet, group, name, frame);
        if (_sampledImageCache.TryGetValue(key, out var hit)) return hit;

        if (ResolveImage(resources, imageSet, group, name, frame) is not { } img || img.Source.Width <= 0f || img.Source.Height <= 0f)
            return null;
        if (TryGetTextureSampled(img.Texture) is not { Width: > 0, Height: > 0 } tex) return null;

        float u0 = img.Source.X / tex.Width;
        float v0 = img.Source.Y / tex.Height;
        float u1 = (img.Source.X + img.Source.Width) / tex.Width;
        float v1 = (img.Source.Y + img.Source.Height) / tex.Height;
        var resolved = (tex.Sampled, new Vector4(u0, v0, u1, v1), img.Source.Width, img.Source.Height);

        bool volatileTex = img.Texture.StartsWith(IconPrefix, StringComparison.Ordinal)
            || img.Texture.StartsWith(UiPainter.RenderedIconPrefix, StringComparison.Ordinal)
            || img.Texture.StartsWith(UiPainter.RenderedBuildingIconPrefix, StringComparison.Ordinal);
        if (!volatileTex) _sampledImageCache[key] = resolved;

        return resolved;
    }

    /// <summary>
    /// Reads the top surface of an S3TC DDS file without mips; returns null if unsupported.
    /// </summary>
    static DdsFile? ReadStoredTop(string path)
    {
        try
        {
            using var file = File.OpenHandle(Content.GameFiles.Resolve(path));
            return StoredS3tc(DdsReader.ReadTopSurface(file));
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Reads an S3TC DDS file for background prefetching.
    /// </summary>
    static DdsFile? ReadStored(string path)
    {
        try
        {
            return StoredS3tc(DdsReader.ReadFile(path));
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Returns <paramref name="dds"/> when it is a plain 2D BC1-BC3 surface suitable for compressed upload.
    /// </summary>
    static DdsFile? StoredS3tc(DdsFile dds) =>
        dds is { Format: DdsFormat.Bc1 or DdsFormat.Bc2 or DdsFormat.Bc3, IsCubemap: false, IsVolume: false, ImageCount: 1, Width: > 0, Height: > 0 }
            ? dds
            : null;

    /// <summary>
    /// Uploads an S3TC DDS top surface directly to GPU memory.
    /// </summary>
    (GpuTexture Texture, SampledTexture Sampled) UploadStored(string name, DdsFile dds)
    {
        var format = dds.Format switch
        {
            DdsFormat.Bc1 => InternalFormat.CompressedRgbaS3TcDxt1Ext,
            DdsFormat.Bc2 => InternalFormat.CompressedRgbaS3TcDxt3Ext,
            _ => InternalFormat.CompressedRgbaS3TcDxt5Ext,
        };
        using var upload = _overlay.Gpu.Uploads.Begin();
        var texture = upload.Create(new TextureDesc(format, dds.Width, dds.Height, Name: $"UI {name}"));
        upload.Write(texture, 0, 0, new PixelRect(0, 0, (uint)dds.Width, (uint)dds.Height), dds.SurfaceData(dds.Surface(0, 0)));
        TextureVersion++;
        return _textures[name] = (texture, Sampled(texture));
    }

    /// <summary>
    /// Uploads an RGBA8 image and builds its opacity mask.
    /// </summary>
    (GpuTexture Texture, SampledTexture Sampled) Upload(string name, RgbaImage image, bool srgb = false)
    {
        if (_textures.Remove(name, out var old)) old.Texture.Dispose();
        using var upload = _overlay.Gpu.Uploads.Begin();
        var desc = new TextureDesc(srgb ? InternalFormat.Srgb8Alpha8 : InternalFormat.Rgba8, image.Width, image.Height, Name: $"UI {name}");
        var texture = upload.Create(desc);
        upload.Write(texture, 0, 0, new PixelRect(0, 0, (uint)image.Width, (uint)image.Height), image.Pixels);
        _masks[name] = new OpacityMask(image);
        TextureVersion++;
        return _textures[name] = (texture, Sampled(texture));
    }

    /// <summary>
    /// Creates a linear clamped <see cref="SampledTexture"/> for <paramref name="texture"/>.
    /// </summary>
    SampledTexture Sampled(GpuTexture texture) =>
        new(_overlay.Gpu.Samplers.Get(SamplerDesc.Clamped(TextureMinFilter.Linear, TextureMagFilter.Linear)), texture.View());

    #endregion

    #region Icons

    /// <summary>
    /// Prefix for file-backed icon texture names.
    /// </summary>
    internal const string IconPrefix = "file:";

    /// <summary>
    /// Maximum decoded file icons uploaded per frame.
    /// </summary>
    const int IconUploadsPerFrame = 4;

    /// <summary>
    /// Requested file icon names.
    /// </summary>
    readonly HashSet<string> _requestedIcons = new(StringComparer.Ordinal);

    /// <summary>
    /// Worker-decoded file icons awaiting GPU upload.
    /// </summary>
    readonly ConcurrentQueue<(string Name, RgbaImage Image)> _decodedIcons = new();

    /// <summary>
    /// File icons that failed to decode.
    /// </summary>
    readonly ConcurrentDictionary<string, bool> _failedIcons = new(StringComparer.Ordinal);

    /// <summary>
    /// The drawn part of each decoded file icon (texels with any opacity) as <c>(u0, v0, u1, v1)</c>, by texture name.
    /// </summary>
    readonly ConcurrentDictionary<string, Vector4> _iconContent = new(StringComparer.Ordinal);

    /// <summary>
    /// Host callback resolving rendered mesh/building icon textures.
    /// </summary>
    public Func<string, (GpuTexture Texture, SampledTexture Sampled)?>? RenderedIcons { get; set; }

    /// <summary>
    /// Uploads up to <see cref="IconUploadsPerFrame"/> decoded async file icons onto the GPU.
    /// </summary>
    public void PumpDecodedIcons()
    {
        for (int uploads = 0; uploads < IconUploadsPerFrame && _decodedIcons.TryDequeue(out var icon); uploads++)
        {
            if (_requestedIcons.Contains(icon.Name)) Upload(icon.Name, icon.Image);
        }
    }

    /// <summary>
    /// Returns whether file icon <paramref name="path"/> is resident; starts background decode on first request.
    /// </summary>
    public bool IconReady(string path)
    {
        string name = UiPainter.IconTexture(path);
        if (_textures.ContainsKey(name)) return true;

        if (_requestedIcons.Add(name))
        {
            Task.Run(() =>
            {
                try
                {
                    var image = TextureLoader.LoadFile(path, allMips: false).Levels[0];
                    _iconContent[name] = ContentBounds(image);
                    _decodedIcons.Enqueue((name, image));
                }
                catch (Exception)
                {
                    _failedIcons.TryAdd(name, true);
                }
            });
        }

        return false;
    }

    /// <summary>
    /// The drawn part of file icon <paramref name="path"/> as <c>(u0, v0, u1, v1)</c>; the whole texture until it is decoded.
    /// </summary>
    public Vector4 IconContent(string path) =>
        _iconContent.TryGetValue(UiPainter.IconTexture(path), out var content) ? content : new Vector4(0f, 0f, 1f, 1f);

    /// <summary>
    /// The smallest rectangle holding every texel of <paramref name="image"/> with any opacity, in texture coordinates; the whole image when
    /// none has.
    /// </summary>
    internal static Vector4 ContentBounds(RgbaImage image)
    {
        int x0 = image.Width, y0 = image.Height, x1 = -1, y1 = -1;
        for (int y = 0; y < image.Height; y++)
        {
            for (int x = 0; x < image.Width; x++)
            {
                if (image.Pixels[(y * image.Width + x) * 4 + 3] == 0) continue;

                x0 = Math.Min(x0, x);
                x1 = Math.Max(x1, x);
                y0 = Math.Min(y0, y);
                y1 = Math.Max(y1, y);
            }
        }

        if (x1 < 0) return new Vector4(0f, 0f, 1f, 1f);
        return new Vector4((float)x0 / image.Width, (float)y0 / image.Height, (x1 + 1f) / image.Width, (y1 + 1f) / image.Height);
    }

    /// <summary>
    /// Whether file icon <paramref name="path"/> failed to read or decode.
    /// </summary>
    public bool IconFailed(string path) => _failedIcons.ContainsKey(UiPainter.IconTexture(path));

    /// <summary>
    /// Forgets file icon <paramref name="path"/> so a later request reloads it.
    /// </summary>
    public void ForgetIcon(string path)
    {
        string name = UiPainter.IconTexture(path);
        _requestedIcons.Remove(name);
        _failedIcons.TryRemove(name, out _);
        _iconContent.TryRemove(name, out _);
        Forget(name);
    }

    /// <summary>
    /// Number of requested file icons still decoding or awaiting upload.
    /// </summary>
    public int PendingIconFiles => _requestedIcons.Count(n => !_textures.ContainsKey(n) && !_failedIcons.ContainsKey(n));

    /// <summary>
    /// Whether rendered icon <paramref name="name"/> is ready.
    /// </summary>
    public bool RenderedIconReady(string name) => RenderedIcons?.Invoke(name) is not null;

    /// <summary>
    /// Resolves a building or item icon to a GPU <see cref="SampledTexture"/> and pixel dimensions.
    /// </summary>
    internal (SampledTexture Sampled, int Width, int Height, bool FlipV)? TryGetIconSampled(string? filePath, string? renderedName)
    {
        if (filePath is not null)
        {
            return IconReady(filePath) && _textures.TryGetValue(UiPainter.IconTexture(filePath), out var tex)
                ? (tex.Sampled, (int)tex.Texture.Desc.Width, (int)tex.Texture.Desc.Height, false)
                : null;
        }

        if (renderedName is not null && RenderedIcons?.Invoke(renderedName) is { } rendered)
            return (rendered.Sampled, (int)rendered.Texture.Desc.Width, (int)rendered.Texture.Desc.Height, true);

        return null;
    }

    #endregion

    #region Pointers

    /// <summary>
    /// Cached MyGUI pointer definitions by name.
    /// </summary>
    readonly Dictionary<string, MyGuiPointer?> _pointers = new(StringComparer.Ordinal);

    /// <summary>
    /// Cached cropped pointer images for hardware cursors, by name.
    /// </summary>
    readonly Dictionary<string, (RgbaImage Image, int HotX, int HotY)?> _pointerImages = new(StringComparer.Ordinal);

    /// <summary>
    /// Draws mouse pointer <paramref name="name"/> with its hot spot at <paramref name="mouse"/>.
    /// </summary>
    public void DrawPointer(string name, Vector2 mouse, int width, int height, DebugOverlay.OverlayPass? pass = null)
    {
        if (Pointer(name) is { } pointer)
            DrawPointerImage(pointer, pointer.At(MathF.Round(mouse.X), MathF.Round(mouse.Y)), width, height, pass);
    }

    /// <summary>
    /// Draws pointer <paramref name="name"/> beside a hardware cursor.
    /// </summary>
    public void DrawPointerBeside(string name, Vector2 leftMiddle, int width, int height, DebugOverlay.OverlayPass? pass = null)
    {
        if (Pointer(name) is { } pointer)
        {
            DrawPointerImage(pointer, new(MathF.Round(leftMiddle.X), MathF.Round(leftMiddle.Y - pointer.Height / 2f), pointer.Width, pointer.Height),
                width, height, pass);
        }
    }

    /// <summary>
    /// Returns the cropped RGBA image and hot spot of pointer <paramref name="name"/> for hardware cursor creation.
    /// </summary>
    public (RgbaImage Image, int HotX, int HotY)? PointerImage(string name)
    {
        if (_pointerImages.TryGetValue(name, out var cached)) return cached;

        var pointer = Pointer(name);
        RgbaImage? sheet = null;
        try
        {
            if (pointer is not null && _resolve(pointer.Image.Texture) is { } path)
                sheet = TextureLoader.LoadFile(path, allMips: false).Levels[0];
        }
        catch (Exception e) when (e is IOException or InvalidDataException or NotSupportedException)
        {
        }

        var made = pointer is null || sheet is null
            ? ((RgbaImage, int, int)?)null
            : (Crop(sheet, pointer.Image.Source, (int)MathF.Round(pointer.Width), (int)MathF.Round(pointer.Height)),
                (int)MathF.Round(pointer.PointX), (int)MathF.Round(pointer.PointY));
        return _pointerImages[name] = made;
    }

    /// <summary>
    /// Resolves a MyGUI pointer entry once.
    /// </summary>
    MyGuiPointer? Pointer(string name)
    {
        if (!_pointers.TryGetValue(name, out var pointer))
            _pointers[name] = pointer = MyGuiPointers.Resolve(_resources, name);
        return pointer;
    }

    /// <summary>
    /// Draws a pointer quad onto <see cref="_overlay"/>.
    /// </summary>
    void DrawPointerImage(MyGuiPointer pointer, UiRect at, int width, int height, DebugOverlay.OverlayPass? pass)
    {
        _overlay.Flush(width, height, null, pass);
        var loaded = LoadTexture(pointer.Image.Texture);
        var source = pointer.Image.Source;
        float w = loaded.Texture.Desc.Width;
        float h = loaded.Texture.Desc.Height;
        _overlay.Image(loaded.Sampled, new(at.X, at.Y, at.X + at.Width, at.Y + at.Height),
            new(source.X / w, source.Y / h, (source.X + source.Width) / w, (source.Y + source.Height) / h), Vector4.One);
        _overlay.Flush(width, height, null, pass);
    }

    /// <summary>
    /// Crops and nearest-scales <paramref name="source"/> from <paramref name="sheet"/>.
    /// </summary>
    static RgbaImage Crop(RgbaImage sheet, UiRect source, int width, int height)
    {
        var image = new RgbaImage(Math.Max(width, 1), Math.Max(height, 1));
        for (int y = 0; y < image.Height; y++)
        {
            int sy = Math.Clamp((int)(source.Y + (y + 0.5f) * source.Height / image.Height), 0, sheet.Height - 1);
            for (int x = 0; x < image.Width; x++)
            {
                int sx = Math.Clamp((int)(source.X + (x + 0.5f) * source.Width / image.Width), 0, sheet.Width - 1);
                Array.Copy(sheet.Pixels, (sy * sheet.Width + sx) * 4, image.Pixels, (y * image.Width + x) * 4, 4);
            }
        }

        return image;
    }

    #endregion

    #region Disposal

    /// <summary>
    /// Releases all owned GPU textures.
    /// </summary>
    public void Dispose()
    {
        ReleaseTextures();
        _stored.Clear();
    }

    #endregion
}
