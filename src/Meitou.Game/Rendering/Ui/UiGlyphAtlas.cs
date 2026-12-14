using Meitou.Game.Rendering.Gpu;

namespace Meitou.Game.Rendering.Ui;

/// <summary>
/// One texture of a <see cref="UiFont"/>'s glyphs: a CPU copy rows of glyphs are packed into, which grows (to <see cref="MaxSide"/> square) and
/// is uploaded on demand. R8 coverage for ordinary glyphs, RGBA8 for colour ones (emoji). The font decides what to do when it is full.
/// </summary>
internal sealed class UiGlyphAtlas : IDisposable
{
    /// <summary>
    /// The largest side in texels.
    /// </summary>
    public const int MaxSide = 2048;

    /// <summary>
    /// The device the texture is made on.
    /// </summary>
    readonly IGpuContext _gpu;

    /// <summary>
    /// The texture's format: <see cref="InternalFormat.R8"/> or <see cref="InternalFormat.Rgba8"/>.
    /// </summary>
    readonly InternalFormat _format;

    /// <summary>
    /// The bytes of one texel of <see cref="_format"/>.
    /// </summary>
    readonly int _texelBytes;

    /// <summary>
    /// The texels kept free around each glyph.
    /// </summary>
    readonly int _pad;

    /// <summary>
    /// The texture's debug name.
    /// </summary>
    readonly string _name;

    /// <summary>
    /// The texels, <see cref="Side"/> x <see cref="Side"/> of <see cref="_texelBytes"/> each.
    /// </summary>
    byte[] _pixels;

    /// <summary>
    /// The buffer an upload is copied through (grown as needed).
    /// </summary>
    byte[] _uploadScratch = new byte[1024];

    /// <summary>
    /// Where the next glyph is packed, and the height of the row being filled.
    /// </summary>
    int _cursorX, _cursorY, _rowHeight;

    /// <summary>
    /// The rectangle changed since the last upload.
    /// </summary>
    int _dirtyX0, _dirtyY0, _dirtyX1, _dirtyY1;

    /// <summary>
    /// Whether there are changes not uploaded yet.
    /// </summary>
    bool _dirty;

    /// <summary>
    /// The texture on the GPU (null until <see cref="Prepare"/> and after it is retired).
    /// </summary>
    GpuTexture? _texture;

    /// <summary>
    /// The texture with the sampler it is drawn with.
    /// </summary>
    SampledTexture _sampled;

    /// <summary>
    /// The side in texels.
    /// </summary>
    public int Side { get; private set; }

    /// <summary>
    /// An empty atlas of <paramref name="side"/> square in <paramref name="format"/> (<paramref name="texelBytes"/> per texel), glyphs
    /// <paramref name="pad"/> texels apart.
    /// </summary>
    public UiGlyphAtlas(IGpuContext gpu, InternalFormat format, int texelBytes, int side, int pad, string name)
    {
        _gpu = gpu;
        _format = format;
        _texelBytes = texelBytes;
        _pad = pad;
        _name = name;
        Side = side;
        _pixels = new byte[side * side * texelBytes];
        (_cursorX, _cursorY) = (pad, pad);
    }

    /// <summary>
    /// The texture as a draw samples it (uploads first).
    /// </summary>
    public SampledTexture Sampled
    {
        get
        {
            Prepare();
            return _sampled;
        }
    }

    /// <summary>
    /// A free rectangle of <paramref name="width"/> x <paramref name="height"/> texels (with the spacing around it) at the current size; false when
    /// the atlas is full.
    /// </summary>
    public bool TryPlace(int width, int height, out int x, out int y)
    {
        if (_cursorX > _pad && _cursorX + width + _pad > Side)
        {
            _cursorY += _rowHeight + _pad;
            _cursorX = _pad;
            _rowHeight = 0;
        }

        if (width + 2 * _pad > Side || _cursorY + height + _pad > Side)
        {
            (x, y) = (0, 0);
            return false;
        }

        (x, y) = (_cursorX, _cursorY);
        _cursorX += width + _pad;
        _rowHeight = Math.Max(_rowHeight, height);
        return true;
    }

    /// <summary>
    /// Doubles the side: glyph rectangles keep their place, texture coordinates change (and the GPU texture is made anew). False at
    /// <see cref="MaxSide"/>.
    /// </summary>
    public bool Grow()
    {
        if (Side >= MaxSide) return false;

        Retire();
        int side = Side * 2, row = Side * _texelBytes;
        var larger = new byte[side * side * _texelBytes];
        for (int y = 0; y < Side; y++) Buffer.BlockCopy(_pixels, y * row, larger, y * side * _texelBytes, row);
        _pixels = larger;
        Side = side;
        return true;
    }

    /// <summary>
    /// Forgets every glyph and empties the atlas.
    /// </summary>
    public void Clear()
    {
        Retire();
        Array.Clear(_pixels);
        (_cursorX, _cursorY, _rowHeight) = (_pad, _pad, 0);
    }

    /// <summary>
    /// Copies <paramref name="texels"/> (rows of <paramref name="width"/> texels) into the rectangle at (<paramref name="x"/>, <paramref name="y"/>).
    /// </summary>
    public void Write(int x, int y, int width, int height, ReadOnlySpan<byte> texels)
    {
        int row = width * _texelBytes;
        for (int r = 0; r < height; r++) texels.Slice(r * row, row).CopyTo(_pixels.AsSpan(((y + r) * Side + x) * _texelBytes, row));
        MarkDirty(x, y, x + width, y + height);
    }

    /// <summary>
    /// Uploads the glyphs written since the last call, creating the GPU texture first when there is none.
    /// </summary>
    public void Prepare()
    {
        if (_texture is null) Create();
        else if (_dirty) UploadDirty();
    }

    /// <summary>
    /// Grows the rectangle waiting for upload to hold the one given.
    /// </summary>
    void MarkDirty(int x0, int y0, int x1, int y1)
    {
        if (!_dirty)
        {
            (_dirtyX0, _dirtyY0, _dirtyX1, _dirtyY1, _dirty) = (x0, y0, x1, y1, true);
            return;
        }

        (_dirtyX0, _dirtyY0, _dirtyX1, _dirtyY1) = (Math.Min(_dirtyX0, x0), Math.Min(_dirtyY0, y0), Math.Max(_dirtyX1, x1), Math.Max(_dirtyY1, y1));
    }

    /// <summary>
    /// Drops the GPU texture after sending it what is pending (quads already queued sample it). It is freed once the frames that use it
    /// have finished (<see cref="GpuTexture.Dispose"/>), so the atlas can be replaced in the middle of a frame.
    /// </summary>
    void Retire()
    {
        if (_texture is null)
        {
            _dirty = false;
            return;
        }

        UploadDirty();
        _texture.Dispose();
        _texture = null;
    }

    /// <summary>
    /// Makes the GPU texture from the whole atlas.
    /// </summary>
    void Create()
    {
        using var upload = _gpu.Uploads.Begin();
        var created = upload.Create(new TextureDesc(_format, Side, Side, Use: TextureUse.Sampled | TextureUse.TransferDst, Name: _name));
        upload.Write(created, 0, 0, new PixelRect(0, 0, (uint)Side, (uint)Side), _pixels);
        _texture = created;
        _sampled = new SampledTexture(_gpu.Samplers.Get(SamplerDesc.Clamped(TextureMinFilter.Linear, TextureMagFilter.Linear)), created.View());
        _dirty = false;
    }

    /// <summary>
    /// Uploads the rectangle changed since the last upload.
    /// </summary>
    void UploadDirty()
    {
        if (!_dirty || _texture is null)
        {
            _dirty = false;
            return;
        }

        int width = _dirtyX1 - _dirtyX0, height = _dirtyY1 - _dirtyY0, row = width * _texelBytes;
        if (_uploadScratch.Length < row * height) _uploadScratch = new byte[row * height];
        for (int y = 0; y < height; y++) Buffer.BlockCopy(_pixels, ((_dirtyY0 + y) * Side + _dirtyX0) * _texelBytes, _uploadScratch, y * row, row);

        using var upload = _gpu.Uploads.Begin();
        upload.Write(_texture, 0, 0, new PixelRect(_dirtyX0, _dirtyY0, (uint)width, (uint)height), _uploadScratch.AsSpan(0, row * height));
        _dirty = false;
    }

    /// <summary>
    /// Frees the GPU texture.
    /// </summary>
    public void Dispose()
    {
        _texture?.Dispose();
        _texture = null;
    }
}
