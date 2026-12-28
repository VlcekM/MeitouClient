using System.Numerics;
using FreeTypeSharp;
using Meitou.Data.Ui;
using Meitou.Game.Rendering.Gpu;
using Silk.NET.Vulkan;
using static FreeTypeSharp.FT;

namespace Meitou.Game.Rendering.Ui;

/// <summary>
/// How a <see cref="UiFont"/> is made (docs/formats/mygui.md "Fonts").
/// </summary>
/// <param name="Path">The font file.</param>
/// <param name="Size64">The FreeType character size in 26.6 points at <paramref name="Dpi"/>; pixels at 72 dpi for sizes given in pixels.</param>
/// <param name="Faithful">
/// MyGUI's own rendering: the font's hinting mode (native bytecode), the <c>Codes</c> ranges, the substitute glyph, MyGUI's line metrics and
/// whole-pixel placement. Otherwise the Meitou look: any glyph the face has, light hinting or 2x oversampling, the 1.25 em line.
/// </param>
/// <param name="Snapped">
/// Meitou only: glyphs hinted lightly at 1x, the baseline on a whole pixel row and the pen on quarter pixels (<see cref="UiFont.Phases"/>), instead
/// of oversampled at 2x and placed freely.
/// </param>
/// <param name="Resource">The <c>ResourceTrueTypeFont</c> the font comes from; null: its defaults.</param>
internal sealed record UiFontOptions(string Path, long Size64, uint Dpi, bool Faithful, bool Snapped, MyGuiTrueTypeFont? Resource);

/// <summary>
/// A UI font at one size: FreeType glyphs rasterised on demand into an R8 atlas, and colour glyphs (emoji) into an RGBA8 one, each growing (to
/// 2048 square); when one is full at that size, both start over. Layout metrics come from the same glyph records the atlases are drawn with, so
/// measuring and drawing agree for every script. Render thread only. <see cref="Generation"/> changes whenever glyph rectangles move (growth,
/// restart): anything holding atlas coordinates must drop them.
/// </summary>
internal sealed unsafe class UiFont : IDisposable
{
    /// <summary>
    /// One glyph: layout in output pixels (offsets from the pen and the baseline, quad size), and its rectangle in texels in the coverage atlas,
    /// or in the colour atlas when <paramref name="Colour"/> (<see cref="AtlasOf"/>).
    /// </summary>
    internal readonly record struct Glyph(float Advance, float OffsetX, float OffsetY, float Width, float Height, ushort X, ushort Y, ushort PixelWidth,
        ushort PixelHeight, bool Colour = false)
    {
        /// <summary>
        /// The glyph's rectangle as texture coordinates (left, top, right, bottom) in its atlas of side <paramref name="side"/>.
        /// </summary>
        public Vector4 Uv(float side) => new(X / side, Y / side, (X + PixelWidth) / side, (Y + PixelHeight) / side);
    }

    /// <summary>
    /// The side the colour atlas starts at: most fonts never draw a colour glyph, and those that do draw few.
    /// </summary>
    const int ColourSide = 256;

    /// <summary>
    /// The positions across a pixel a Meitou hinted glyph is rasterised at: its pen stands on quarter pixels.
    /// </summary>
    const int SubPixelPhases = 4;

    /// <summary>
    /// The device the atlas texture is made on.
    /// </summary>
    readonly IGpuContext _gpu;

    /// <summary>
    /// The font file's shared face.
    /// </summary>
    readonly FreeTypeFace _face;

    /// <summary>
    /// This font's FreeType size on the face (activated before each glyph is loaded).
    /// </summary>
    readonly FT_SizeRec_* _size;

    /// <summary>
    /// Whether the font draws in MyGUI's own way (<see cref="UiFontOptions.Faithful"/>).
    /// </summary>
    readonly bool _faithful;

    /// <summary>
    /// How many times larger glyphs are rasterised than drawn: 2 for oversampled Meitou fonts, else 1.
    /// </summary>
    readonly int _oversample;

    /// <summary>
    /// The FreeType load flags (the hinting); weakened after repeated hinting failures (<see cref="LoadGlyph"/>).
    /// </summary>
    FT_LOAD _loadFlags;

    /// <summary>
    /// How many glyph loads failed with the hinting asked for so far.
    /// </summary>
    int _hintingFailures;

    /// <summary>
    /// The code points the font resource allows (Faithful only; null: any).
    /// </summary>
    readonly MyGuiCodeRanges? _ranges;

    /// <summary>
    /// The character size the face is set to (26.6 points, times <see cref="_oversample"/>) and its resolution, for the fallback faces.
    /// </summary>
    readonly long _charSize64;

    /// <summary>
    /// The resolution <see cref="_charSize64"/> is at, in dots per inch.
    /// </summary>
    readonly uint _dpi;

    /// <summary>
    /// The fallback fonts (<see cref="UiFontFallbacks"/>) at this font's size by full path, each opened the first time a character this face
    /// lacks reaches it; null until then.
    /// </summary>
    Dictionary<string, FallbackFace>? _fallbacks;

    /// <summary>
    /// The <see cref="UiFontFallbacks.Version"/> the glyphs were made under.
    /// </summary>
    int _fallbackVersion;

    /// <summary>
    /// A fallback font at this font's size, and its glyphs rasterised so far by glyph index; no face when it could not be used.
    /// </summary>
    sealed class FallbackFace(FreeTypeFace? face, FT_SizeRec_* size, FT_LOAD loadFlags)
    {
        /// <summary>
        /// The fallback font's face; null when it could not be used.
        /// </summary>
        public FreeTypeFace? Face { get; } = face;

        /// <summary>
        /// The face's size for this font.
        /// </summary>
        public FT_SizeRec_* Size { get; } = size;

        /// <summary>
        /// Its glyphs rasterised so far, by glyph index and phase (<see cref="PhaseKey"/>); <see cref="Glyph"/>'s default for one that failed to
        /// load.
        /// </summary>
        public Dictionary<ulong, Glyph> ByIndex { get; } = [];

        /// <summary>
        /// Its load flags, weakened after its own hinting failures (<see cref="LoadGlyph"/>), so a fallback's broken hinting never changes how
        /// the font's own glyphs are hinted.
        /// </summary>
        public FT_LOAD LoadFlags = loadFlags;

        /// <summary>
        /// How many of its glyph loads failed with the hinting asked for.
        /// </summary>
        public int HintingFailures;
    }

    /// <summary>
    /// The resource's substitute code point (-1: none), its height offset (Faithful only) and the texels kept free around each glyph.
    /// </summary>
    readonly int _substituteCode, _offsetHeight, _pad;

    /// <summary>
    /// The resource's tab width (0: eight spaces), and the scale from font units to output pixels for kerning (0 for whole-pixel glyphs).
    /// </summary>
    readonly float _tabWidth, _kerningScale;

    /// <summary>
    /// The glyphs made, by code point and phase (<see cref="PhaseKey"/>).
    /// </summary>
    readonly Dictionary<ulong, Glyph> _glyphs = [];

    /// <summary>
    /// The glyphs rasterised, by glyph index and phase (<see cref="PhaseKey"/>; code points that resolve to one glyph share it).
    /// </summary>
    readonly Dictionary<ulong, Glyph> _byIndex = [];

    /// <summary>
    /// The coverage atlas of the ordinary glyphs.
    /// </summary>
    readonly UiGlyphAtlas _coverage;

    /// <summary>
    /// The colour atlas of the colour glyphs (<see cref="FreeTypeFace.HasColour"/>); null until the first.
    /// </summary>
    UiGlyphAtlas? _colour;

    /// <summary>
    /// The buffer a glyph's bitmap is copied through (grown as needed): a coverage byte, or RGBA8, per texel.
    /// </summary>
    byte[] _scratch = new byte[1024];

    /// <summary>
    /// The tab's advance, measured on first use (-1: not yet).
    /// </summary>
    float _tab = -1;

    /// <summary>
    /// Whether the font was disposed.
    /// </summary>
    bool _disposed;

    /// <summary>
    /// The coverage atlas's side in texels.
    /// </summary>
    public int Side => _coverage.Side;

    /// <summary>
    /// Raised whenever glyph rectangles move (the atlas grew or started over).
    /// </summary>
    public int Generation { get; private set; }

    /// <summary>
    /// Counts every font's <see cref="Generation"/> changes and atlas releases (render thread): recorded glyph quads are stale once it moves.
    /// </summary>
    public static int Changes { get; private set; }

    /// <summary>
    /// The baseline stands on a whole pixel row (Faithful, and Meitou fonts the original draws with <c>Antialias</c> false); the pen on a whole
    /// pixel too unless the font has <see cref="Phases"/>.
    /// </summary>
    public bool Snapped { get; }

    /// <summary>
    /// How many positions across a pixel each glyph is rasterised at (<see cref="Place"/>): <see cref="SubPixelPhases"/> for Meitou's hinted
    /// fonts, whose light hinting does not fit the outlines across, so no whole-pixel pen spaces them evenly; 1 for the rest (MyGUI's whole
    /// pixels, bitmap strikes, oversampled glyphs placed freely).
    /// </summary>
    public int Phases { get; }

    /// <summary>
    /// Glyphs stand on whole pixels across as well: they advance by the hinted whole-pixel advance and are not kerned.
    /// </summary>
    bool WholePixels => Snapped && Phases == 1;

    /// <summary>
    /// The line's height in pixels.
    /// </summary>
    public float LineHeight { get; }

    /// <summary>
    /// The distance from the line's top to the baseline, in pixels.
    /// </summary>
    public float Baseline { get; }

    /// <summary>
    /// The advance of 'M' in pixels.
    /// </summary>
    public float CharWidth { get; }

    /// <summary>
    /// Opens the face at the size, hinting and line metrics <paramref name="options"/> asks for and makes the usual glyphs.
    /// </summary>
    public UiFont(IGpuContext gpu, UiFontOptions options)
    {
        this._gpu = gpu;
        _faithful = options.Faithful;
        Snapped = _faithful || options.Snapped;
        var resource = options.Resource;
        _oversample = !_faithful && !Snapped ? 2 : 1;
        _ranges = _faithful ? resource?.Codes ?? MyGuiCodeRanges.Bmp : null;
        _substituteCode = resource?.SubstituteCode ?? -1;
        _offsetHeight = _faithful ? resource?.OffsetHeight ?? 0 : 0;
        _tabWidth = resource?.TabWidth ?? 0;
        _pad = Math.Max(1, _faithful ? resource?.Distance ?? 1 : 1) * _oversample;
        var hinting = resource?.Hinting ?? MyGuiHinting.UseNative;

        // use_native: the original's FreeType fits Exo2 with its auto-hinter, not the font's bytecode (docs/formats/mygui.md "Fonts").
        _loadFlags = !_faithful ? Snapped ? (FT_LOAD)FT_LOAD_TARGET_LIGHT : FT_LOAD.FT_LOAD_NO_HINTING : hinting switch
        {
            MyGuiHinting.DisableAuto => FT_LOAD.FT_LOAD_NO_AUTOHINT,
            MyGuiHinting.DisableAll => FT_LOAD.FT_LOAD_NO_HINTING,
            _ => FT_LOAD.FT_LOAD_FORCE_AUTOHINT,
        };
        _face = FreeTypeFace.Open(options.Path);
        Phases = !_faithful && Snapped && _face.Scalable ? SubPixelPhases : 1;
        (_charSize64, _dpi) = (options.Size64 * _oversample, options.Dpi);
        _fallbackVersion = UiFontFallbacks.Version;
        float ppem = options.Size64 / 64f * options.Dpi / 72f;
        lock (FreeTypeFace.Gate)
        {
            FT_SizeRec_* created;
            Check(FT_New_Size(_face.Face, &created), "FT_New_Size");
            _size = created;
            Check(FT_Activate_Size(_size), "FT_Activate_Size");
            if (_face.Scalable)
                Check(FT_Set_Char_Size(_face.Face, (nint)_charSize64, 0, _dpi, _dpi), "FT_Set_Char_Size");
            else SelectStrike(ppem * _oversample);
            var metrics = _face.Face->size->metrics;
            if (_faithful)
            {
                // MyGUI: the grid-fitted ascent and descent, raised to the OS/2 Windows and typographic values at the pixel size.
                int ascent = (int)(metrics.ascender >> 6), descent = (int)((-metrics.descender) >> 6);
                if (_face.Os2 is { } os2 && _face.UnitsPerEm > 0)
                {
                    int yppem = metrics.y_ppem, upem = _face.UnitsPerEm;
                    ascent = Math.Max(ascent, os2.WinAscent * yppem / upem);
                    descent = Math.Max(descent, os2.WinDescent * yppem / upem);
                    ascent = Math.Max(ascent, os2.TypoAscender * yppem / upem);
                    descent = Math.Max(descent, -os2.TypoDescender * yppem / upem);
                }
                LineHeight = ascent + descent;
                Baseline = ascent;
            }
            else
            {
                float em = ppem / Math.Max(1, _face.UnitsPerEm);
                LineHeight = ppem * 1.25f;
                Baseline = (LineHeight - (_face.Ascender - _face.Descender) * em) / 2 + _face.Ascender * em;
            }
            _kerningScale = WholePixels ? 0 : ppem / Math.Max(1, _face.UnitsPerEm);
        }
        int side = ppem * _oversample <= 48 ? 512 : ppem * _oversample <= 96 ? 1024 : UiGlyphAtlas.MaxSide;
        _coverage = new UiGlyphAtlas(gpu, InternalFormat.R8, 1, side, _pad, "UI font");
        PrimeGlyphs();
        CharWidth = Lookup('M').Advance;
    }

    /// <summary>
    /// Like MyGUI, which builds every glyph of its ranges at load: the usual ones now (not while a frame draws them), the rest on demand.
    /// </summary>
    void PrimeGlyphs()
    {
        if (_ranges is not null)
        {
            if (_ranges.Count <= 1024)
            {
                foreach (int cp in _ranges.CodePoints()) Lookup(cp);
            }

            return;
        }

        for (int cp = 32; cp < 127; cp++) Lookup(cp);
        for (int cp = 0xA0; cp < 0x100; cp++) Lookup(cp);
    }

    /// <summary>
    /// Throws when the FreeType call <paramref name="call"/> failed.
    /// </summary>
    static void Check(FT_Error error, string call)
    {
        if (error != FT_Error.FT_Err_Ok)
        {
            throw new InvalidOperationException($"{call} failed ({error}).");
        }
    }

    /// <summary>
    /// A bitmap-only font: the smallest strike at least as large as <paramref name="ppem"/>, else the largest.
    /// </summary>
    void SelectStrike(float ppem)
    {
        var f = _face.Face;
        if (f->num_fixed_sizes <= 0) return;
        int best = 0;
        float bestSize = float.MaxValue, largest = -1;
        int largestIndex = 0;
        for (int i = 0; i < f->num_fixed_sizes; i++)
        {
            float strike = f->available_sizes[i].y_ppem / 64f;
            if (strike >= ppem && strike < bestSize)
            {
                best = i;
                bestSize = strike;
            }

            if (strike > largest)
            {
                largest = strike;
                largestIndex = i;
            }
        }
        Check(FT_Select_Size(f, bestSize == float.MaxValue ? largestIndex : best), "FT_Select_Size");
    }

    /// <summary>
    /// The glyph of <paramref name="codePoint"/> with its pen on a whole pixel: its advance and layout, the same at every phase.
    /// </summary>
    public Glyph Lookup(int codePoint) => Lookup(codePoint, 0);

    /// <summary>
    /// The glyph drawn for <paramref name="codePoint"/> with its pen <paramref name="phase"/> of the <see cref="Phases"/> steps into a pixel
    /// (<see cref="Place"/>), rasterising it if it is new (CPU only; <see cref="Prepare"/> uploads).
    /// </summary>
    public Glyph Lookup(int codePoint, int phase)
    {
        CheckFallbacks();
        ulong key = PhaseKey((uint)codePoint, phase);
        if (_glyphs.TryGetValue(key, out var known)) return known;
        var made = Make(codePoint, phase);
        _glyphs[key] = made;
        return made;
    }

    /// <summary>
    /// Where a glyph with its pen at <paramref name="x"/> is drawn: the whole pixel its quad is measured from and which of the
    /// <see cref="Phases"/> bitmaps it takes, the pen rounded to that step of a pixel.
    /// </summary>
    public (float X, int Phase) Place(float x)
    {
        float steps = MathF.Round(x * Phases);
        float whole = MathF.Floor(steps / Phases);

        return (whole, (int)(steps - whole * Phases));
    }

    /// <summary>
    /// The key of a glyph (a code point or a glyph index) at <paramref name="phase"/> in the glyph tables.
    /// </summary>
    static ulong PhaseKey(uint glyph, int phase) => (ulong)phase << 32 | glyph;

    /// <summary>
    /// Makes the glyphs of <paramref name="text"/> exist and uploads what changed, so drawing it takes only <see cref="Lookup"/>.
    /// </summary>
    public void Ensure(string text)
    {
        foreach (var rune in MyGuiText.Runes(text)) Lookup(rune.Value);
        Prepare();
    }

    /// <summary>
    /// The kerning between two code points in output pixels; none for whole-pixel glyphs (MyGUI 3.2 does not kern, and a fractional kern rounded
    /// per glyph makes the gaps uneven).
    /// </summary>
    public float Kern(int left, int right) => WholePixels ? 0 : _face.KerningUnits(left, right) * _kerningScale;

    /// <summary>
    /// The glyph of <paramref name="codePoint"/>: a tab's advance, nothing for control characters (and in Meitou mode zero-width marks), else the
    /// face's glyph it resolves to, at <paramref name="phase"/>.
    /// </summary>
    Glyph Make(int codePoint, int phase)
    {
        if (codePoint == '\t')
        {
            if (_tab < 0) _tab = _tabWidth > 0 ? _tabWidth : 8 * Lookup(' ').Advance;
            return new Glyph(_tab, 0, 0, 0, 0, 0, 0, 0, 0);
        }

        // Line breaks are the text layout's; other C0 controls, (Meitou) zero-width marks and (both) the parts of an emoji sequence that only
        // join or restyle its emoji have no glyph.
        if (codePoint < 0x20 || !_faithful && codePoint is >= 0x200B and <= 0x200F or 0xFEFF or >= 0xFE00 and <= 0xFE0F) return default;
        if (UiEmoji.IsSequencePart(codePoint)) return default;
        if ((uint)(codePoint - BadgeGlyphs.First) < Simulation.Progression.ChatBadge.Distinguished) return Badge(codePoint);
        uint index;
        lock (FreeTypeFace.Gate) index = Index(codePoint);
        if (index != 0) return ForIndex(index, phase);
        var fallbackPaths = UiFontFallbacks.For(_faithful, codePoint);
        if (fallbackPaths.Length > 0)
        {
            // With fallback fonts the face's own glyph comes first, also outside the resource's Codes (Faithful), so the font's letters keep
            // its style.
            if (_ranges is not null && codePoint >= 0)
            {
                lock (FreeTypeFace.Gate) index = FT_Get_Char_Index(_face.Face, (nuint)codePoint);
                if (index != 0) return ForIndex(index, phase);
            }

            if (FromFallback(fallbackPaths, codePoint, phase) is { } fallback) return fallback;
        }

        return ForIndex(Substitute(), phase);
    }

    /// <summary>
    /// Rented chat emblems use the same coverage atlas, baseline and tint as the neighboring name on both graphics backends.
    /// </summary>
    Glyph Badge(int codePoint)
    {
        int size = Math.Clamp((int)MathF.Round(LineHeight), 1, 64);
        if (!Pack(_coverage, size, size, out int x, out int y)) return default;

        Span<byte> pixels = stackalloc byte[size * size];
        BadgeGlyphs.Rasterize(codePoint, size, pixels);
        _coverage.Write(x, y, size, size, pixels);

        float offset = MathF.Round((LineHeight - size) / 2 - Baseline);
        return new Glyph(size + 1, 0, offset, size, size, (ushort)x, (ushort)y, (ushort)size, (ushort)size);
    }

    /// <summary>
    /// The face glyph of a code point the font may draw (MyGUI: one the ranges allow; Meitou: any), 0 when the face lacks it. Called with the
    /// FreeType lock held.
    /// </summary>
    uint Index(int codePoint) =>
        codePoint >= 0 && (_ranges is null || codePoint == ' ' || _ranges.Contains(codePoint)) ? FT_Get_Char_Index(_face.Face, (nuint)codePoint) : 0;

    /// <summary>
    /// The face glyph drawn for a code point the font cannot draw (and no fallback font has). MyGUI: the <c>SubstituteCode</c> glyph if the font
    /// may draw it, else the face's undefined glyph (index 0). Meitou: the substitute, else '?', else the undefined glyph.
    /// </summary>
    uint Substitute()
    {
        lock (FreeTypeFace.Gate)
        {
            if (_substituteCode >= 0 && Index(_substituteCode) is var substitute and not 0) return substitute;
            if (!_faithful && Index('?') is var question and not 0) return question;
            return 0;
        }
    }

    /// <summary>
    /// The glyph of a code point this face cannot draw from the first of fallback fonts <paramref name="paths"/> that has it
    /// (<see cref="UiFontFallbacks"/>, their own glyphs, not limited by the resource's <c>Codes</c>), rasterised once at this font's size and
    /// hinting, at <paramref name="phase"/>; null when none has it. The line's height and baseline stay this font's.
    /// </summary>
    Glyph? FromFallback(string[] paths, int codePoint, int phase)
    {
        _fallbacks ??= [];
        foreach (var path in paths)
        {
            if (!_fallbacks.TryGetValue(path, out var fallback))
            {
                fallback = OpenFallback(path);
                _fallbacks[path] = fallback;
            }

            if (fallback.Face is null) continue;

            uint index;
            lock (FreeTypeFace.Gate) index = FT_Get_Char_Index(fallback.Face.Face, (nuint)codePoint);
            if (index == 0) continue;

            var made = FallbackGlyph(fallback, fallback.Face, index, phase);

            // A glyph that failed to load (no advance, no bitmap) leaves the character to the next fallback or the substitute.
            if (made != default) return made;
        }

        return null;
    }

    /// <summary>
    /// Glyph <paramref name="index"/> of fallback font <paramref name="fallback"/> at <paramref name="phase"/>, rasterised once; phase 0's when it
    /// has no outline to move.
    /// </summary>
    Glyph FallbackGlyph(FallbackFace fallback, FreeTypeFace face, uint index, int phase)
    {
        ulong key = PhaseKey(index, phase);
        if (fallback.ByIndex.TryGetValue(key, out var known)) return known;

        var made = Rasterise(face, fallback.Size, index, phase, ref fallback.LoadFlags, ref fallback.HintingFailures)
            ?? FallbackGlyph(fallback, face, index, 0);
        fallback.ByIndex[key] = made;
        return made;
    }

    /// <summary>
    /// Opens fallback font <paramref name="path"/> at this font's size; one with no face when it cannot be read or has no outlines (reported once
    /// per file).
    /// </summary>
    FallbackFace OpenFallback(string path)
    {
        if (UiFontFallbacks.IsUnusable(path)) return new FallbackFace(null, null, _loadFlags);

        FreeTypeFace face;
        try
        {
            face = FreeTypeFace.Open(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        {
            UiFontFallbacks.ReportUnusable(path, e.Message);
            return new FallbackFace(null, null, _loadFlags);
        }

        if (!face.Scalable)
        {
            UiFontFallbacks.ReportUnusable(path, "it has no outlines");
            return new FallbackFace(null, null, _loadFlags);
        }

        lock (FreeTypeFace.Gate)
        {
            FT_SizeRec_* created;
            if (FT_New_Size(face.Face, &created) != FT_Error.FT_Err_Ok)
            {
                UiFontFallbacks.ReportUnusable(path, "FreeType could not size it");
                return new FallbackFace(null, null, _loadFlags);
            }

            if (FT_Activate_Size(created) != FT_Error.FT_Err_Ok || FT_Set_Char_Size(face.Face, (nint)_charSize64, 0, _dpi, _dpi) != FT_Error.FT_Err_Ok)
            {
                FT_Done_Size(created);
                UiFontFallbacks.ReportUnusable(path, "FreeType could not size it");
                return new FallbackFace(null, null, _loadFlags);
            }

            // A colour font (emoji) is drawn in its colours, unhinted: hinting fits only the outline of a colour glyph's base, not its layers.
            var flags = face.HasColour ? FT_LOAD.FT_LOAD_NO_HINTING | FT_LOAD.FT_LOAD_COLOR : _loadFlags;
            return new FallbackFace(face, created, flags);
        }
    }

    /// <summary>
    /// Notices a fallback font added since the glyphs were chosen (<see cref="ForgetForFallbacks"/>); called before a glyph or cached text is
    /// used. One comparison when nothing changed.
    /// </summary>
    public void CheckFallbacks()
    {
        if (_fallbackVersion != UiFontFallbacks.Version) ForgetForFallbacks();
    }

    /// <summary>
    /// After a fallback font was added: forgets the glyphs chosen per code point (those this face lacks may now come from it) and tells the
    /// text caches, keeping the atlas and the glyphs rasterised.
    /// </summary>
    void ForgetForFallbacks()
    {
        _fallbackVersion = UiFontFallbacks.Version;
        _glyphs.Clear();
        _tab = -1;
        Generation++;
        Changes++;
    }

    /// <summary>
    /// The glyph of face glyph <paramref name="index"/> at <paramref name="phase"/>, rasterised once; phase 0's when it has no outline to move.
    /// </summary>
    Glyph ForIndex(uint index, int phase)
    {
        ulong key = PhaseKey(index, phase);
        if (_byIndex.TryGetValue(key, out var known)) return known;

        var made = Rasterise(_face, _size, index, phase, ref _loadFlags, ref _hintingFailures) ?? ForIndex(index, 0);
        _byIndex[key] = made;
        return made;
    }

    /// <summary>
    /// Loads and renders glyph <paramref name="index"/> of <paramref name="face"/> (this font's, or a fallback's) at <paramref name="size"/>, packs
    /// its bitmap into the atlas and returns its layout; an empty glyph with only its advance when it has no bitmap or does not fit. Null when
    /// <paramref name="phase"/> is not 0 and the glyph has no outline to move (an embedded bitmap): phase 0's glyph is drawn then.
    /// </summary>
    Glyph? Rasterise(FreeTypeFace face, FT_SizeRec_* size, uint index, int phase, ref FT_LOAD loadFlags, ref int hintingFailures)
    {
        float advance, offsetX, offsetY;
        int width, height, texelBytes;
        lock (FreeTypeFace.Gate)
        {
            Check(FT_Activate_Size(size), "FT_Activate_Size");
            if (LoadGlyph(face, index, ref loadFlags, ref hintingFailures) != FT_Error.FT_Err_Ok) return default(Glyph);
            var slot = face.Face->glyph;
            var format = slot->format;

            // Only an outline can be moved within the pixel: any other glyph (an embedded bitmap) is drawn as phase 0's.
            if (phase != 0 && format != FT_Glyph_Format_.FT_GLYPH_FORMAT_OUTLINE) return null;
            if (Phases > 1 && format != FT_Glyph_Format_.FT_GLYPH_FORMAT_BITMAP && !RenderShifted(slot, phase)) return default(Glyph);

            // Whole-pixel glyphs (MyGUI's, bitmap strikes) advance by the hinted whole-pixel advance, so every gap rounds alike; the others by
            // the unhinted one; both in output pixels.
            advance = WholePixels ? slot->advance.x / 64f
                : (slot->linearHoriAdvance != 0 ? slot->linearHoriAdvance / 65536f : slot->advance.x / 64f) / _oversample;
            ref var bitmap = ref slot->bitmap;
            width = (int)bitmap.width;
            height = (int)bitmap.rows;
            int largest = UiGlyphAtlas.MaxSide - 2 * _pad;
            if (width <= 0 || height <= 0 || bitmap.buffer == null || bitmap.pitch <= 0 || width > largest || height > largest)
            {
                return new Glyph(advance, 0, 0, 0, 0, 0, 0, 0, 0);
            }

            texelBytes = CopyBitmap(bitmap, width, height);
            if (texelBytes == 0) return new Glyph(advance, 0, 0, 0, 0, 0, 0, 0, 0);

            // MyGUI places the bitmap at the metrics' bearing (floor(ascent - horiBearingY) from the line top, less OffsetHeight); for
            // hinted glyphs that is bitmap_left / bitmap_top, which are used here.
            offsetX = slot->bitmap_left / (float)_oversample;
            offsetY = (-slot->bitmap_top - _offsetHeight) / (float)_oversample;
        }
        bool colour = texelBytes == 4;
        var atlas = colour ? ColourAtlas() : _coverage;
        if (!Pack(atlas, width, height, out int x0, out int y0)) return new Glyph(advance, 0, 0, 0, 0, 0, 0, 0, 0);

        atlas.Write(x0, y0, width, height, _scratch.AsSpan(0, width * height * texelBytes));
        return new Glyph(advance, offsetX, offsetY, width / (float)_oversample, height / (float)_oversample, (ushort)x0, (ushort)y0, (ushort)width,
            (ushort)height, colour);
    }

    /// <summary>
    /// The colour atlas, made on the first colour glyph.
    /// </summary>
    UiGlyphAtlas ColourAtlas() => _colour ??= new UiGlyphAtlas(_gpu, InternalFormat.Rgba8, 4, ColourSide, _pad, "UI font colour");

    /// <summary>
    /// Renders the outline just loaded into <paramref name="slot"/> moved right by <paramref name="phase"/> of the <see cref="Phases"/> steps of
    /// a pixel; false when FreeType fails. Called with the FreeType lock held.
    /// </summary>
    bool RenderShifted(FT_GlyphSlotRec_* slot, int phase)
    {
        if (phase != 0) FT_Outline_Translate(&slot->outline, 64 * phase / Phases, 0);
        return FT_Render_Glyph(slot, FT_Render_Mode_.FT_RENDER_MODE_NORMAL) == FT_Error.FT_Err_Ok;
    }

    /// <summary>
    /// Loads a glyph with the hinting it is asked for, rendered unless the font has <see cref="Phases"/> and it is not a colour glyph
    /// (<see cref="RenderShifted"/> renders it). A font whose bytecode this FreeType rejects (ume-pgs5.ttf: Invalid_Opcode at every size) is tried
    /// with the auto-hinter, then with no hinting, for the glyph; and for the font from the third failure on (a font whose hinting fails once is
    /// not tried at every glyph). Called with the FreeType lock held.
    /// </summary>
    FT_Error LoadGlyph(FreeTypeFace face, uint index, ref FT_LOAD loadFlags, ref int hintingFailures)
    {
        // A colour glyph is rendered as it loads: its layers cannot be moved within the pixel, so it is drawn as phase 0's.
        var render = Phases > 1 && (loadFlags & FT_LOAD.FT_LOAD_COLOR) == 0 ? default : FT_LOAD.FT_LOAD_RENDER;
        var error = FT_Load_Glyph(face.Face, index, loadFlags | render);
        if (error != FT_Error.FT_Err_Ok && (loadFlags & (FT_LOAD.FT_LOAD_NO_HINTING | FT_LOAD.FT_LOAD_FORCE_AUTOHINT)) == 0)
        {
            if (++hintingFailures >= 3) loadFlags = FT_LOAD.FT_LOAD_FORCE_AUTOHINT;
            error = FT_Load_Glyph(face.Face, index, FT_LOAD.FT_LOAD_FORCE_AUTOHINT | render);
        }

        if (error != FT_Error.FT_Err_Ok && (loadFlags & FT_LOAD.FT_LOAD_NO_HINTING) == 0)
        {
            if (++hintingFailures >= 3) loadFlags = FT_LOAD.FT_LOAD_NO_HINTING;
            error = FT_Load_Glyph(face.Face, index, FT_LOAD.FT_LOAD_NO_HINTING | render);
        }

        return error;
    }

    /// <summary>
    /// Copies the rendered bitmap of the current glyph into the scratch buffer: 8-bit coverage (returns 1), or a colour glyph as RGBA8 with
    /// straight alpha (returns 4); 0 for a pixel mode this does not take.
    /// </summary>
    int CopyBitmap(FT_Bitmap_ bitmap, int width, int height)
    {
        switch (bitmap.pixel_mode)
        {
            case FT_Pixel_Mode_.FT_PIXEL_MODE_GRAY:
                EnsureScratch(width * height);
                for (int row = 0; row < height; row++)
                {
                    new ReadOnlySpan<byte>(bitmap.buffer + (long)row * bitmap.pitch, width).CopyTo(_scratch.AsSpan(row * width, width));
                }

                return 1;
            case FT_Pixel_Mode_.FT_PIXEL_MODE_MONO:
                // An embedded bitmap strike: one bit per texel, most significant first.
                EnsureScratch(width * height);
                for (int row = 0; row < height; row++)
                {
                    byte* source = bitmap.buffer + (long)row * bitmap.pitch;
                    for (int x = 0; x < width; x++)
                    {
                        _scratch[row * width + x] = (source[x >> 3] >> (7 - (x & 7)) & 1) != 0 ? (byte)255 : (byte)0;
                    }
                }

                return 1;
            case FT_Pixel_Mode_.FT_PIXEL_MODE_BGRA:
                CopyColour(bitmap, width, height);
                return 4;
            default:
                return 0;
        }
    }

    /// <summary>
    /// Copies a colour glyph's bitmap into the scratch buffer as RGBA8. FreeType's BGRA is premultiplied; the UI blends straight alpha, so the
    /// colour is divided back out (else the emoji's edges darken).
    /// </summary>
    void CopyColour(FT_Bitmap_ bitmap, int width, int height)
    {
        EnsureScratch(width * height * 4);
        for (int row = 0; row < height; row++)
        {
            byte* source = bitmap.buffer + (long)row * bitmap.pitch;
            int to = row * width * 4;
            for (int x = 0; x < width; x++, source += 4, to += 4)
            {
                int alpha = source[3];
                _scratch[to + 0] = Unpremultiply(source[2], alpha);
                _scratch[to + 1] = Unpremultiply(source[1], alpha);
                _scratch[to + 2] = Unpremultiply(source[0], alpha);
                _scratch[to + 3] = (byte)alpha;
            }
        }
    }

    /// <summary>
    /// A premultiplied channel <paramref name="value"/> of a texel with <paramref name="alpha"/> as straight colour.
    /// </summary>
    static byte Unpremultiply(int value, int alpha) => alpha == 0 ? (byte)0 : (byte)Math.Min(255, (value * 255 + alpha / 2) / alpha);

    /// <summary>
    /// Grows the scratch buffer to hold <paramref name="bytes"/>.
    /// </summary>
    void EnsureScratch(int bytes)
    {
        if (_scratch.Length < bytes) _scratch = new byte[bytes];
    }

    /// <summary>
    /// A free rectangle of <paramref name="width"/> x <paramref name="height"/> texels in <paramref name="atlas"/>: growing it, then starting both
    /// atlases over, when it is full.
    /// </summary>
    bool Pack(UiGlyphAtlas atlas, int width, int height, out int x, out int y)
    {
        bool restarted = false;
        while (!atlas.TryPlace(width, height, out x, out y))
        {
            if (atlas.Grow())
            {
                Generation++;
                Changes++;
            }
            else if (!restarted)
            {
                Restart();
                restarted = true;
            }
            else
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Forgets every glyph and empties both atlases (one is full at its largest size).
    /// </summary>
    void Restart()
    {
        _coverage.Clear();
        _colour?.Clear();
        _glyphs.Clear();
        _byIndex.Clear();
        if (_fallbacks is not null)
        {
            foreach (var fallback in _fallbacks.Values) fallback.ByIndex.Clear();
        }

        _tab = -1;
        Generation++;
        Changes++;
    }

    /// <summary>
    /// Uploads the glyphs rasterised since the last call, creating the GPU textures first when there are none.
    /// </summary>
    public void Prepare()
    {
        _coverage.Prepare();
        _colour?.Prepare();
    }

    /// <summary>
    /// The coverage atlas as a draw samples it (uploads first).
    /// </summary>
    public SampledTexture Sampled => _coverage.Sampled;

    /// <summary>
    /// The atlas glyph <paramref name="glyph"/> is drawn from, as a draw samples it (uploads first), and its side in texels.
    /// </summary>
    public (SampledTexture Texture, float Side) AtlasOf(in Glyph glyph)
    {
        var atlas = glyph.Colour ? ColourAtlas() : _coverage;
        return (atlas.Sampled, atlas.Side);
    }

    /// <summary>
    /// The colour a colour glyph (<see cref="Glyph.Colour"/>) is drawn with in text of <paramref name="text"/>: its own colours at the text's
    /// opacity, or <paramref name="text"/> itself when <paramref name="shadow"/> is set (a drop shadow drawn behind the text).
    /// </summary>
    public static Vector4 ColourGlyphTint(Vector4 text, bool shadow = false) => shadow ? text : new(1, 1, 1, text.W);

    /// <summary>
    /// Frees the FreeType sizes and the GPU textures.
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        lock (FreeTypeFace.Gate)
        {
            FT_Done_Size(_size);
            if (_fallbacks is not null)
            {
                foreach (var fallback in _fallbacks.Values)
                {
                    if (fallback.Size != null) FT_Done_Size(fallback.Size);
                }
            }
        }

        _coverage.Dispose();
        _colour?.Dispose();
    }
}