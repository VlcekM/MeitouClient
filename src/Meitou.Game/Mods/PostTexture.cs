namespace Meitou.Modding;

/// <summary>
/// Pixel format of a mod-owned <see cref="PostTexture"/>.
/// </summary>
public enum PostTextureFormat
{
    /// <summary>
    /// Four 8-bit normalised channels (R, G, B, A; 4 bytes per pixel).
    /// </summary>
    Rgba8,
    /// <summary>
    /// One 8-bit normalised channel (R; 1 byte per pixel).
    /// </summary>
    R8,
}

/// <summary>
/// Sampling filter of a mod-owned <see cref="PostTexture"/>.
/// </summary>
public enum PostTextureFilter
{
    /// <summary>
    /// Bilinear filtering, clamped to edge.
    /// </summary>
    Linear,
    /// <summary>
    /// Nearest-neighbour filtering, clamped to edge (crisp pixels / LUTs / indexed buffers).
    /// </summary>
    Nearest,
}

/// <summary>
/// A mod-owned 2D texture bound to a <see cref="PostPass"/> sampler via <see cref="PostPassFrame.Bind(string, PostTexture?)"/>.
/// Call <see cref="SetPixels"/> from any thread; the runner lazily creates the GPU texture and uploads only when the pixels change.
/// </summary>
public sealed class PostTexture
{
    /// <summary>
    /// Maximum width or height in texels.
    /// </summary>
    public const int MaxSize = 2048;

    /// <summary>
    /// Synchronises <see cref="_pixels"/> and <see cref="_version"/> between writer threads and the render thread.
    /// </summary>
    private readonly object _lock = new();

    /// <summary>
    /// Tightly packed row-major CPU copy of the texture's pixels.
    /// </summary>
    private readonly byte[] _pixels;

    /// <summary>
    /// Monotonic version bumped on every <see cref="SetPixels"/> call (0 for the initial zeroed buffer).
    /// </summary>
    private long _version;

    /// <summary>
    /// Creates a blank (zeroed) 2D texture of <paramref name="width"/> x <paramref name="height"/> texels.
    /// </summary>
    public PostTexture(int width, int height, PostTextureFormat format = PostTextureFormat.Rgba8,
        PostTextureFilter filter = PostTextureFilter.Linear)
    {
        if (width < 1 || width > MaxSize)
            throw new ArgumentOutOfRangeException(nameof(width), $"Width must be 1 to {MaxSize}.");
        if (height < 1 || height > MaxSize)
            throw new ArgumentOutOfRangeException(nameof(height), $"Height must be 1 to {MaxSize}.");
        if (format is not (PostTextureFormat.Rgba8 or PostTextureFormat.R8))
            throw new ArgumentOutOfRangeException(nameof(format));
        if (filter is not (PostTextureFilter.Linear or PostTextureFilter.Nearest))
            throw new ArgumentOutOfRangeException(nameof(filter));

        Width = width;
        Height = height;
        Format = format;
        Filter = filter;
        _pixels = new byte[width * height * (format == PostTextureFormat.Rgba8 ? 4 : 1)];
    }

    /// <summary>
    /// Width in texels.
    /// </summary>
    public int Width { get; }

    /// <summary>
    /// Height in texels.
    /// </summary>
    public int Height { get; }

    /// <summary>
    /// Pixel format.
    /// </summary>
    public PostTextureFormat Format { get; }

    /// <summary>
    /// Sampling filter.
    /// </summary>
    public PostTextureFilter Filter { get; }

    /// <summary>
    /// Required byte length for <see cref="SetPixels"/>.
    /// </summary>
    public int ByteLength => _pixels.Length;

    /// <summary>
    /// Monotonic version bumped on every <see cref="SetPixels"/> call (0 for the initial zeroed buffer).
    /// </summary>
    internal long Version
    {
        get { lock (_lock) return _version; }
    }

    /// <summary>
    /// Replaces the texture's pixels (tightly packed, row-major); uploaded on the next frame a pass binds it. Thread-safe.
    /// </summary>
    public void SetPixels(ReadOnlySpan<byte> data)
    {
        if (data.Length != _pixels.Length)
            throw new ArgumentException($"Expected {_pixels.Length} bytes for {Width}x{Height} {Format}, got {data.Length}.", nameof(data));

        lock (_lock)
        {
            data.CopyTo(_pixels);
            _version++;
        }
    }

    /// <summary>
    /// Invokes <paramref name="upload"/> directly on <see cref="_pixels"/> under the lock if the version differs from <paramref name="seenVersion"/>.
    /// </summary>
    internal bool UploadIfChanged(ref long seenVersion, Action<ReadOnlySpan<byte>> upload)
    {
        lock (_lock)
        {
            if (_version == seenVersion) return false;

            upload(_pixels);
            seenVersion = _version;
            return true;
        }
    }
}
