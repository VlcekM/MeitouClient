using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Meitou.Data.Ui;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Ui;
using Silk.NET.Vulkan;
using StbTrueTypeSharp;

namespace Meitou.Game.Rendering.Overlays;

/// <summary>
/// Text panels drawn over the frame (the viewer's frame statistics and key list). Text is rasterised from a monospace
/// system font with stb_truetype (else the game's Exo2); without a font the overlay stays off. Draws into <see cref="Target"/> after
/// everything else, so screenshots taken before it don't include it. Native (docs/renderer-native.md 7.5, 8.9): one <see cref="LegacyProgram"/>
/// draw in a segment and rendering of its own, the vertices in the frame's constants, the font a native R8 texture.
/// </summary>
public sealed unsafe class DebugOverlay : IDisposable
{
    #region Setup

    /// <summary>
    /// The baked characters: printable ASCII and Latin-1 up to the middle dot (U+00B7), which the Meitou UI joins details with.
    /// </summary>
    const int FirstChar = 32, CharCount = 0xB8 - FirstChar;

    /// <summary>
    /// The size the glyphs are baked at (16 px; a display face is baked larger so it stays sharp drawn big).
    /// </summary>
    readonly float _pixelHeight = 16;

    /// <summary>
    /// The side of the square atlas that holds the baked glyphs (the smallest that fits, 256 to 2048).
    /// </summary>
    readonly int _atlasSize = 512;

    /// <summary>
    /// The monospace system fonts tried in order (Windows, the Linux distributions' paths, macOS); the game's Exo2 when none is found.
    /// </summary>
    static readonly string[] FontCandidates =
    [
        @"C:\Windows\Fonts\consola.ttf", @"C:\Windows\Fonts\CascadiaMono.ttf", @"C:\Windows\Fonts\cour.ttf",
        "/usr/share/fonts/truetype/dejavu/DejaVuSansMono.ttf", "/usr/share/fonts/TTF/DejaVuSansMono.ttf",
        "/usr/share/fonts/truetype/liberation/LiberationMono-Regular.ttf", "/usr/share/fonts/liberation/LiberationMono-Regular.ttf",
        // Arch (newer noto-fonts ships the variable file)
        "/usr/share/fonts/noto/NotoSansMono-Regular.ttf", "/usr/share/fonts/noto/NotoSansMono[wdth,wght].ttf",
        "/usr/share/fonts/dejavu-sans-mono-fonts/DejaVuSansMono.ttf", "/usr/share/fonts/liberation-mono/LiberationMono-Regular.ttf",   // Fedora
        // stb_truetype cannot bake from .ttc collections without an index, so macOS needs a plain .ttf (Menlo is a .ttc here).
        "/System/Library/Fonts/Supplemental/Courier New.ttf", "/System/Library/Fonts/SFNS.ttf",
        "/System/Library/Fonts/Menlo.ttc",
    ];

    /// <summary>
    /// The vertex shader: position (pixels), uv (u &lt; 0: solid), colour.
    /// </summary>
    const string Vertex = """
        #version 330 core
        layout(location = 0) in vec2 aPos;
        layout(location = 1) in vec2 aUv;
        layout(location = 2) in vec4 aColour;
        uniform vec2 uScreen;
        out vec2 vUv;
        out vec4 vColour;
        void main()
        {
            vUv = aUv;
            vColour = aColour;
            gl_Position = vec4(aPos / uScreen * vec2(2.0, -2.0) + vec2(-1.0, 1.0), 0.0, 1.0);
        }
        """;

    /// <summary>
    /// The fragment shader: the colour with the atlas's coverage as alpha for text, the colour times the texel for an image, the colour alone for a
    /// solid quad.
    /// </summary>
    const string Fragment = """
        #version 330 core
        in vec2 vUv;
        in vec4 vColour;
        out vec4 fragColour;
        uniform sampler2D uAtlas;
        uniform int uImage;
        void main()
        {
            vec4 texel = vUv.x < 0.0 ? vec4(1.0) : texture(uAtlas, vUv);
            fragColour = uImage != 0 ? vColour * texel : vec4(vColour.rgb, vColour.a * texel.r);
        }
        """;

    /// <summary>
    /// The native GPU API (docs/renderer-native.md 7.1 step 8).
    /// </summary>
    public IGpuContext Gpu { get; }

    /// <summary>
    /// The baked glyph atlas (R8); null when a UI font draws instead.
    /// </summary>
    readonly GpuTexture? _atlas;

    /// <summary>
    /// The baked atlas with the sampler it is drawn with.
    /// </summary>
    readonly SampledTexture _atlasSampled;

    /// <summary>
    /// The overlay's program (<see cref="Vertex"/>, <see cref="Fragment"/>).
    /// </summary>
    readonly LegacyProgram _program;

    /// <summary>
    /// The screen size uniform.
    /// </summary>
    readonly UniformHandle _uScreen;

    /// <summary>
    /// The uniform that says the batch is an image (its texels' colour kept).
    /// </summary>
    readonly UniformHandle _uImage;

    /// <summary>
    /// The image the batch draws (null: text and solid shapes).
    /// </summary>
    SampledTexture? _imageBatch;

    /// <summary>
    /// The program's atlas sampler slot.
    /// </summary>
    readonly SamplerSlot _samplerAtlas;

    /// <summary>
    /// The baked glyphs' rectangles and advances, from the first baked character.
    /// </summary>
    readonly StbTrueType.stbtt_bakedchar[] _glyphs = new StbTrueType.stbtt_bakedchar[CharCount];

    /// <summary>
    /// The queued vertices, <see cref="Stride"/> floats each, until <see cref="Flush"/>.
    /// </summary>
    readonly List<float> _batch = [];

    /// <summary>
    /// Floats per vertex: position, uv and colour.
    /// </summary>
    const int Stride = 8;
    /// <summary>
    /// Queued text geometry by caption, position, scale and colour; for a UI font valid for one <see cref="UiFont.Generation"/> of its atlas.
    /// </summary>
    readonly Dictionary<(string Text, float X, float Top, float Scale, Vector4 Colour), (float[] Vertices, float Width)> _textGeometry = [];

    /// <summary>
    /// The floats held by <see cref="_textGeometry"/>, to bound it.
    /// </summary>
    int _cachedTextFloats;
    /// <summary>
    /// The glyph-cache font this overlay draws and measures with (null: the stb_truetype faces).
    /// </summary>
    readonly UiFont? _uiFont;

    /// <summary>
    /// The UI font atlas generation <see cref="_textGeometry"/> was made for.
    /// </summary>
    int _cacheGeneration;
    /// <summary>
    /// Where, in <see cref="_batch"/>, the quads of each atlas texture begin (a UI font's atlas can be replaced while quads are queued), and
    /// whether the texture is drawn as an image (a UI font's colour glyphs) rather than as coverage.
    /// </summary>
    readonly List<(int Start, SampledTexture Texture, bool Image)> _atlasRuns = [];

    /// <summary>
    /// The line height in pixels: a row of text.
    /// </summary>
    public float LineHeight { get; }

    /// <summary>
    /// From a line's top down to the middle of its capitals and digits, in pixels at scale 1. A text beside a bar or an icon is centred with
    /// this (its top at the centre minus this, scaled): half the line height puts the letters low, as the line's box holds the descenders
    /// and the spacing too.
    /// </summary>
    public float CapMiddle { get; }

    /// <summary>
    /// The width of a character in pixels (monospace).
    /// </summary>
    public float CharWidth { get; }

    /// <summary>
    /// Whether <see cref="Draw"/> shows its panels.
    /// </summary>
    public bool Visible { get; set; }

    /// <summary>
    /// What <see cref="Flush"/> draws into: the frame's final picture (the window's backbuffer, or an offscreen texture). Set by the host.
    /// </summary>
    public GpuTexture? Target { get; set; }

    /// <summary>
    /// Bakes the glyphs of <paramref name="font"/> at <paramref name="pixelHeight"/> into the smallest atlas that holds them and makes the program.
    /// </summary>
    DebugOverlay(IGpuContext gpu, byte[] font, float pixelHeight = 16)
    {
        Gpu = gpu;
        _pixelHeight = pixelHeight;

        // The smallest square the glyphs fit in (the baker says how many rows it used, negative when they did not fit), at most 2048.
        byte[] pixels;
        for (_atlasSize = 256; ; _atlasSize *= 2)
        {
            pixels = new byte[_atlasSize * _atlasSize];
            int rows;
            fixed (byte* f = font)
            fixed (byte* p = pixels)
            fixed (StbTrueType.stbtt_bakedchar* g = _glyphs)
                rows = StbTrueType.stbtt_BakeFontBitmap(f, 0, _pixelHeight, p, _atlasSize, _atlasSize, FirstChar, CharCount, g);
            if (rows > 0 || _atlasSize >= 2048) break;
        }
        LineHeight = _pixelHeight * 1.25f;
        CharWidth = _glyphs['M' - FirstChar].xadvance;
        CapMiddle = _pixelHeight + _glyphs['H' - FirstChar].yoff * 0.5f;   // the baseline is _pixelHeight below the top; yoff is the H's top above it

        // The glyphs (R8), sampled as the GL texture was: linear, repeating, no mips.
        using (var upload = gpu.Uploads.Begin())
        {
            _atlas = upload.Create(new TextureDesc(InternalFormat.R8, _atlasSize, _atlasSize, Use: TextureUse.Sampled | TextureUse.TransferDst,
                Name: "debug overlay font"));
            upload.Write(_atlas, 0, 0, new PixelRect(0, 0, (uint)_atlasSize, (uint)_atlasSize), pixels);
        }
        _atlasSampled = new SampledTexture(gpu.Samplers.Get(SamplerDesc.FromGl(TextureMinFilter.Linear, TextureMagFilter.Linear,
            TextureWrapMode.Repeat, TextureWrapMode.Repeat, TextureWrapMode.Repeat, false, DepthFunction.Lequal, false, 1, false, 0)),
            _atlas!.View());

        _program = LegacyProgram.Create(gpu, Vertex, Fragment, "debug overlay");
        _uScreen = _program.Uniform("uScreen");
        _uImage = _program.Uniform("uImage");
        _samplerAtlas = _program.Sampler("uAtlas");
    }

    /// <summary>
    /// An overlay that draws and measures with the glyph-cache font <paramref name="font"/> (owned from here on).
    /// </summary>
    DebugOverlay(IGpuContext gpu, UiFont font)
    {
        Gpu = gpu;
        _uiFont = font;
        _cacheGeneration = font.Generation;
        LineHeight = font.LineHeight;
        CharWidth = font.CharWidth;
        CapMiddle = font.Baseline - font.Lookup('H').Height * 0.5f;
        _program = LegacyProgram.Create(gpu, Vertex, Fragment, "debug overlay");
        _uScreen = _program.Uniform("uScreen");
        _uImage = _program.Uniform("uImage");
        _samplerAtlas = _program.Sampler("uAtlas");
    }

    /// <summary>
    /// <see cref="TryCreate(IGpuContext, Func{string, string?}?, float)"/> at 16 pixels (the released signature, kept for built mods:
    /// docs/modding.md "API compatibility").
    /// </summary>
    public static DebugOverlay? TryCreate(IGpuContext gpu, Func<string, string?>? resolve) => TryCreate(gpu, resolve, 16);

    /// <summary>
    /// The overlay, or null when no font is found: a monospace system font (the columns are padded with spaces), else, if <paramref name="resolve"/>
    /// finds game files, the game's standard face (proportional, so columns drift). Its glyphs are baked at <paramref name="pixelHeight"/>.
    /// </summary>
    public static DebugOverlay? TryCreate(IGpuContext gpu, Func<string, string?>? resolve = null, float pixelHeight = 16)
    {
        var path = SystemMonoFont() ?? resolve?.Invoke(UiPainter.StandardFontFile);
        return path is null ? null : new DebugOverlay(gpu, File.ReadAllBytes(path), pixelHeight);
    }

    /// <summary>
    /// The first installed monospace system font of <see cref="FontCandidates"/> whose file ends in <paramref name="extension"/> (any, when null); null
    /// when none is. The Meitou UI's chat draws its time and channel letters in it too.
    /// </summary>
    internal static string? SystemMonoFont(string? extension = null) =>
        FontCandidates.FirstOrDefault(p => (extension is null || p.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) && File.Exists(p));

    /// <summary>
    /// An overlay drawing in the TrueType font file <paramref name="path"/>, its glyphs baked with stb_truetype.
    /// </summary>
    /// <param name="pixelHeight">The size the glyphs are baked at: about the size the face is drawn at keeps it sharp.</param>
    public static DebugOverlay FromFont(IGpuContext gpu, string path, float pixelHeight = 16) => new(gpu, File.ReadAllBytes(path), pixelHeight);

    /// <summary>
    /// A UI face (<see cref="UiFont"/>: FreeType glyphs for any code point, MyGUI's or Meitou's metrics). The overlay owns <paramref name="font"/>
    /// and frees it; measuring (<see cref="MeasureText"/>, <see cref="FitText"/>, <see cref="WrapText"/>) and drawing use the same glyph advances.
    /// </summary>
    internal static DebugOverlay FromUiFont(IGpuContext gpu, UiFont font) => new(gpu, font);

    #endregion

    #region Measuring text

    /// <summary>
    /// Whether the overlay's baked font covers the characters in the text.
    /// </summary>
    internal static bool SupportsBakedText(string text) => text.All(c => c is >= (char)FirstChar and < (char)(FirstChar + CharCount));

    /// <summary>
    /// The advance of one code point (kerned against <paramref name="previous"/>, -1: none), which becomes the new previous. The stb faces have the
    /// baked range only: '?' for the rest.
    /// </summary>
    float Step(int codePoint, ref int previous, float scale)
    {
        float advance;
        if (_uiFont is { } ui)
        {
            advance = ui.Lookup(codePoint).Advance * scale;
            if (previous >= 0) advance += ui.Kern(previous, codePoint) * scale;
        }
        else
        {
            int index = codePoint - FirstChar;
            if (index < 0 || index >= CharCount) index = '?' - FirstChar;
            advance = _glyphs[index].xadvance * scale;
        }
        previous = codePoint;
        return advance;
    }

    /// <summary>
    /// The width of <paramref name="text"/> in pixels at <paramref name="scale"/>, kerned.
    /// </summary>
    public float MeasureText(string text, float scale = 1)
    {
        float width = 0;
        int previous = -1;
        foreach (var rune in MyGuiText.Runes(text)) width += Step(rune.Value, ref previous, scale);
        return width;
    }

    /// <summary>
    /// <paramref name="text"/> as it fits in <paramref name="width"/> pixels at <paramref name="scale"/>: whole, or cut with "..." (empty when not
    /// even that fits).
    /// </summary>
    public string FitText(string text, float width, float scale = 1)
    {
        if (MeasureText(text, scale) <= width) return text;
        const string suffix = "...";
        float available = width - MeasureText(suffix, scale), used = 0;
        if (available <= 0) return "";
        int count = 0, previous = -1;
        foreach (var rune in MyGuiText.Runes(text))
        {
            used += Step(rune.Value, ref previous, scale);
            if (used > available) break;
            count += rune.Utf16SequenceLength;
        }
        return text[..count] + suffix;
    }

    /// <summary>
    /// Lines of at most <paramref name="width"/>, broken at spaces and, in scripts written without them (CJK), between characters.
    /// </summary>
    public IReadOnlyList<string> WrapText(string text, float width, float scale = 1) =>
        WrapLines(text, width, s => MeasureText(s, scale), (s, w) => FitText(s, w, scale));

    /// <summary>
    /// An edit box's text in lines of <paramref name="width"/>, its spaces kept (<see cref="WrapEditLines"/>).
    /// </summary>
    public IReadOnlyList<string> WrapEditText(string text, float width, float scale = 1) => WrapEditLines(text, width, s => MeasureText(s, scale));

    /// <summary>
    /// Wraps <paramref name="text"/> into lines fitting within <paramref name="width"/> using caller-supplied measurement and fitting delegates,
    /// breaking at spaces and between CJK pieces.
    /// </summary>
    internal static IReadOnlyList<string> WrapLines(string text, float width, Func<string, float> measure, Func<string, float, string> fit)
    {
        var result = new List<string>();
        foreach (string paragraph in text.ReplaceLineEndings("\n").Split('\n'))
        {
            string line = "";
            foreach (string word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                bool glued = false;
                foreach (string piece in Pieces(word))
                {
                    string next = line.Length == 0 ? piece : glued ? line + piece : line + " " + piece;
                    if (line.Length > 0 && measure(next) > width)
                    {
                        result.Add(fit(line, width));
                        line = piece;
                    }
                    else line = next;
                    glued = true;
                }
            }
            result.Add(fit(line, width));
        }
        return result;
    }

    /// <summary>
    /// An edit box's <paramref name="text"/> wrapped to <paramref name="width"/> with every character kept, so a typed space shows at once and the
    /// caret finds its place: the spaces after a word stay at the end of its line, past the width if they must, and a word longer than the line is
    /// cut where it is full. Joined, the lines of a paragraph are the paragraph.
    /// </summary>
    internal static IReadOnlyList<string> WrapEditLines(string text, float width, Func<string, float> measure)
    {
        var result = new List<string>();
        foreach (string paragraph in text.ReplaceLineEndings("\n").Split('\n'))
        {
            string line = "";
            int at = 0;
            while (at < paragraph.Length)
            {
                int end = paragraph.IndexOf(' ', at);
                foreach (string piece in Pieces(paragraph[at..(end < 0 ? paragraph.Length : end)]))
                {
                    // Between two spaces in a row there is no word to move down.
                    if (piece.Length == 0) continue;

                    if (line.Length > 0 && measure(line + piece) > width)
                    {
                        result.Add(line);
                        line = "";
                    }

                    line += piece;
                    while (line.Length > 1 && measure(line) > width)
                    {
                        int full = FullAt(line, width, measure);
                        if (full >= line.Length) break;

                        result.Add(line[..full]);
                        line = line[full..];
                    }
                }

                if (end < 0) break;

                line += ' ';
                at = end + 1;
            }

            result.Add(line);
        }

        return result;
    }

    /// <summary>
    /// How many characters of <paramref name="line"/> fit in <paramref name="width"/>, at least its first one and never half a surrogate pair.
    /// </summary>
    static int FullAt(string line, float width, Func<string, float> measure)
    {
        int fits = MyGuiText.RuneAt(line, 0).Utf16SequenceLength, over = line.Length;
        while (fits < over - 1)
        {
            int middle = (fits + over) / 2;
            if (measure(line[..middle]) <= width) fits = middle;
            else over = middle;
        }

        return fits > 1 && fits < line.Length && char.IsLowSurrogate(line[fits]) ? fits - 1 : fits;
    }

    /// <summary>
    /// A word as the pieces a line may break between: the word itself, but each ideograph, kana, hangul syllable or full-width form on its own,
    /// except that closing punctuation and small kana stay with the character before them and an opening bracket with the one after it (the CJK rule
    /// that a line starts or ends without them).
    /// </summary>
    static IEnumerable<string> Pieces(string word)
    {
        bool wide = false;
        foreach (var rune in MyGuiText.Runes(word))
        {
            if (IsBreakable(rune.Value))
            {
                wide = true;
                break;
            }
        }

        if (!wide)
        {
            yield return word;
            yield break;
        }
        int start = 0, previous = -1;
        for (int i = 0; i < word.Length;)
        {
            var rune = MyGuiText.RuneAt(word, i);
            if (previous >= 0 && BreaksBetween(previous, rune.Value))
            {
                yield return word[start..i];
                start = i;
            }
            previous = rune.Value;
            i += rune.Utf16SequenceLength;
        }
        yield return word[start..];
    }

    /// <summary>
    /// Whether a line may break between code points <paramref name="before"/> and <paramref name="after"/>: one of them a CJK character, and neither
    /// kept to its neighbour by punctuation.
    /// </summary>
    static bool BreaksBetween(int before, int after) =>
        (IsBreakable(before) || IsBreakable(after)) && !Listed(NoLineStart, after) && !Listed(NoLineEnd, before);

    /// <summary>
    /// The punctuation and small kana a line may not start with.
    /// </summary>
    const string NoLineStart = "、。，．,.：:；;？?！!）)」』】〕〉》］]｝}" +
        "ー・…々ゝゞぁぃぅぇぉっゃゅょゎァィゥェォッャュョヮ";

    /// <summary>
    /// The opening brackets a line may not end with.
    /// </summary>
    const string NoLineEnd = "（(「『【〔〈《［[｛{";

    /// <summary>
    /// Whether <paramref name="codePoint"/> (in the basic plane) is one of <paramref name="set"/>.
    /// </summary>
    static bool Listed(string set, int codePoint) => codePoint < 0x10000 && set.Contains((char)codePoint);

    /// <summary>
    /// Whether a line may break before or after <paramref name="cp"/>: CJK ideographs, Hangul, compatibility ideographs, full-width forms and the
    /// supplementary ideograph planes.
    /// </summary>
    static bool IsBreakable(int cp) =>
        cp is >= 0x2E80 and <= 0x9FFF or >= 0xAC00 and <= 0xD7AF or >= 0xF900 and <= 0xFAFF
            or >= 0xFF00 and <= 0xFFEF or >= 0x20000 and <= 0x3FFFF;

    #endregion

    #region Usage text

    /// <summary>
    /// The items of a usage text's <c>Keys:</c> section, one per line ("T textures", "Esc quit"...): split at commas and
    /// semicolons, except inside parentheses.
    /// </summary>
    public static List<string> KeyItems(string usage)
    {
        int at = usage.IndexOf("Keys:", StringComparison.Ordinal);
        var items = new List<string>();
        if (at < 0) return items;
        var keys = string.Join(' ', usage[(at + 5)..].Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
        int depth = 0, start = 0;
        for (int i = 0; i <= keys.Length; i++)
        {
            char c = i < keys.Length ? keys[i] : ',';

            // "Esc quit. F1 post off": a full stop before the next line's first key ends an item too.
            if (c == '.' && i + 2 < keys.Length && keys[i + 1] == ' ' && char.IsUpper(keys[i + 2])) c = ',';
            if (c == '(') depth++;
            else if (c == ')') depth--;
            else if (depth == 0 && (c == ',' || c == ';'))
            {
                // ", / . time of day": a comma right after a separator is a key, not another separator.
                if (c == ',' && i < keys.Length && keys[start..i].Trim().Length == 0) continue;
                var item = keys[start..i].Trim().TrimEnd('.');
                if (item.Length > 0) items.Add(item);
                start = i + 1;
            }
        }
        return items;
    }

    #endregion

    #region Panels

    /// <summary>
    /// The panels' background and their text's colour.
    /// </summary>
    public static readonly Vector4 PanelColour = new(0.05f, 0.05f, 0.06f, 0.78f), TextColour = new(0.92f, 0.92f, 0.88f, 1f);

    /// <summary>
    /// Draws a titled panel listing <paramref name="lines"/> when <see cref="Visible"/>; see <see cref="Panel"/>.
    /// </summary>
    public float Draw(int width, int height, string title, IReadOnlyList<string> lines, float top = 0) =>
        Visible ? Panel(width, height, title, lines, top) : top;

    /// <summary>
    /// Draws a titled panel at the left edge, below <paramref name="top"/>, listing <paramref name="lines"/> in as many
    /// columns as the height left needs; returns the panel's bottom (where a next panel can start). <paramref name="laidOut"/> gets each
    /// drawn (wrapped) line and its pixel rectangle (x0, y0, x1, y1), for clicks on it.
    /// </summary>
    public float Panel(int width, int height, string title, IReadOnlyList<string> lines, float top = 0, float scale = 1,
        List<(string Line, Vector4 Rect)>? laidOut = null)
    {
        if (width <= 0 || height <= 0) return top;
        const float margin = 16, pad = 12, gap = 28;
        float lineHeight = LineHeight * scale, charWidth = CharWidth * scale;
        float y = top + margin;
        int rowsFit = Math.Max((int)((height - y - margin - 2 * pad - lineHeight * 1.5f) / lineHeight), 1);

        // Lines wider than the window wrap (the resident memory lines run long); with more than one column, to the column's share of it.
        float usable = width - 2 * margin - 2 * pad;
        var source = lines;
        lines = Wrap(source, (int)(usable / charWidth));
        int columns = (lines.Count + rowsFit - 1) / rowsFit;
        for (int pass = 0; pass < 2 && columns > 1; pass++)
        {
            lines = Wrap(source, (int)((usable - (columns - 1) * gap) / columns / charWidth));
            columns = (lines.Count + rowsFit - 1) / rowsFit;
        }
        int rows = (lines.Count + columns - 1) / Math.Max(columns, 1);
        float columnWidth = (lines.Count == 0 ? 0 : lines.Max(l => l.Length)) * charWidth;
        float panelW = Math.Max(columns * columnWidth + (columns - 1) * gap, title.Length * charWidth) + 2 * pad;
        float panelH = (rows + 1.5f) * lineHeight + 2 * pad;

        Rect(margin, y, margin + panelW, y + panelH, PanelColour);
        TextScaled(title, margin + pad, y + pad, TextColour, scale);
        laidOut?.Clear();
        for (int i = 0; i < lines.Count; i++)
        {
            float x = margin + pad + i / rows * (columnWidth + gap), lineTop = y + pad + (i % rows + 1.5f) * lineHeight;
            TextScaled(lines[i], x, lineTop, TextColour, scale);
            laidOut?.Add((lines[i], new Vector4(x, lineTop, x + lines[i].Length * charWidth, lineTop + lineHeight)));
        }
        Flush(width, height);
        return y + panelH;
    }

    /// <summary>
    /// The lines broken to at most <paramref name="maxChars"/> characters, after a space where there is one in the line's second half (else hard);
    /// a continuation is indented four characters past its line's own indent.
    /// </summary>
    public static IReadOnlyList<string> Wrap(IReadOnlyList<string> lines, int maxChars)
    {
        maxChars = Math.Max(maxChars, 16);
        if (lines.All(l => l.Length <= maxChars)) return lines;
        var result = new List<string>(lines.Count + 4);
        foreach (var line in lines)
        {
            string indent = new(' ', Math.Min(line.Length - line.TrimStart(' ').Length + 4, maxChars / 2));
            string rest = line;
            bool first = true;
            while (true)
            {
                string piece = first ? rest : indent + rest;
                if (piece.Length <= maxChars)
                {
                    result.Add(piece);
                    break;
                }

                int cut = piece.LastIndexOf(' ', maxChars);
                if (cut <= maxChars / 2) cut = maxChars;
                result.Add(piece[..cut].TrimEnd());
                rest = piece[cut..].TrimStart();
                first = false;
            }
        }
        return result;
    }

    #endregion

    #region Text and shapes

    /// <summary>
    /// Queues a solid rectangle (pixels, top-left origin) for the next <see cref="Flush"/>.
    /// </summary>
    public void Rect(float x0, float y0, float x1, float y1, Vector4 colour) => Quad(x0, y0, x1, y1, -1, 0, -1, 0, colour);

    /// <summary>
    /// Queues a line of text whose top is at <paramref name="top"/>; returns its width in pixels.
    /// </summary>
    public float Text(string s, float x, float top, Vector4 colour) => TextScaled(s, x, top, colour, 1);

    /// <summary>
    /// <see cref="Text"/> drawn <paramref name="scale"/> times the font's size.
    /// </summary>
    public float TextScaled(string s, float x, float top, Vector4 colour, float scale) => TextScaled(s, x, top, colour, scale, shadow: false);

    /// <summary>
    /// <see cref="Text"/> drawn <paramref name="scale"/> times the font's size; pass <paramref name="shadow"/> for a drop-shadow pass so colour
    /// glyphs (emoji) draw as a silhouette in <paramref name="colour"/>.
    /// </summary>
    public float TextScaled(string s, float x, float top, Vector4 colour, float scale, bool shadow)
    {
        if (_imageBatch is not null) throw new InvalidOperationException("Flush UI images before queuing text.");
        var key = (s, x, top, scale, colour);
        if (_uiFont is { } ui)
        {
            // A new atlas texture or a restart moves glyph rectangles: geometry made before it samples the wrong texels. A fallback font added
            // since may draw characters that were substitutes.
            ui.CheckFallbacks();
            if (ui.Generation != _cacheGeneration) DropCachedGeometry(ui.Generation);
            if (_textGeometry.TryGetValue(key, out var hit))
            {
                NoteAtlas(ui.Sampled, false);
                _batch.AddRange(hit.Vertices.AsSpan());
                return hit.Width;
            }
            ui.Ensure(s);
            if (ui.Generation != _cacheGeneration) DropCachedGeometry(ui.Generation);
            return UiText(ui, key, shadow);
        }

        // The stb faces are immutable. Bound the cache even for scrolling text and continuously changing counters.
        if (_textGeometry.TryGetValue(key, out var cached))
        {
            _batch.AddRange(cached.Vertices.AsSpan());
            return cached.Width;
        }
        int first = _batch.Count;
        float start = x, baseline = top + _pixelHeight * scale;
        foreach (var rune in MyGuiText.Runes(s))
        {
            int index = rune.Value - FirstChar;
            if (index < 0 || index >= CharCount) index = '?' - FirstChar;
            var g = _glyphs[index];
            float x0 = MathF.Round(x + g.xoff * scale), y0 = MathF.Round(baseline + g.yoff * scale);
            Quad(x0, y0, x0 + (g.x1 - g.x0) * scale, y0 + (g.y1 - g.y0) * scale,
                g.x0 / (float)_atlasSize, g.y0 / (float)_atlasSize, g.x1 / (float)_atlasSize, g.y1 / (float)_atlasSize, colour);
            x += g.xadvance * scale;
        }
        Remember(key, first, x - start);
        return x - start;
    }

    /// <summary>
    /// Caches the quads queued since <paramref name="first"/> as the geometry of <paramref name="key"/> (bounded in entries and floats).
    /// </summary>
    void Remember((string Text, float X, float Top, float Scale, Vector4 Colour) key, int first, float width)
    {
        int added = _batch.Count - first;
        if (added > 16384) return;
        if (_textGeometry.Count >= 512 || _cachedTextFloats + added > 262144)
        {
            _textGeometry.Clear();
            _cachedTextFloats = 0;
        }
        _textGeometry[key] = (CollectionsMarshal.AsSpan(_batch)[first..].ToArray(), width);
        _cachedTextFloats += added;
    }

    /// <summary>
    /// Forgets the cached text geometry for a new UI font atlas <paramref name="generation"/>.
    /// </summary>
    void DropCachedGeometry(int generation)
    {
        _textGeometry.Clear();
        _cachedTextFloats = 0;
        _cacheGeneration = generation;
    }

    /// <summary>
    /// Starts a run of quads for atlas <paramref name="texture"/> (an <paramref name="image"/>: a UI font's colour glyphs) when the last quads
    /// were queued against another one.
    /// </summary>
    void NoteAtlas(SampledTexture texture, bool image)
    {
        if (_atlasRuns.Count == 0 || _atlasRuns[^1].Texture != texture || _atlasRuns[^1].Image != image) _atlasRuns.Add((_batch.Count, texture, image));
    }

    /// <summary>
    /// Queues the glyph quads of a UI-font line (every glyph exists: <see cref="UiFont.Ensure"/> ran) and caches them.
    /// </summary>
    float UiText(UiFont ui, (string Text, float X, float Top, float Scale, Vector4 Colour) key, bool shadow)
    {
        var (s, x, top, scale, colour) = key;
        int first = _batch.Count, generation = ui.Generation;

        // A whole-pixel line starts on a whole pixel, a half rounded down as MyGUI's integer centring does: rounding each glyph's pen instead
        // sends the glyphs of a line starting on a half pixel alternately left and right (to the even pixel), a pixel more or less per gap.
        if (ui.Snapped && ui.Phases == 1) x = MathF.Ceiling(x - 0.5f);

        float start = x, baseline = top + ui.Baseline * scale;
        float gy = ui.Snapped ? MathF.Round(baseline) : baseline;
        int previous = -1;
        bool colourGlyphs = false;
        foreach (var rune in MyGuiText.Runes(s))
        {
            int codePoint = rune.Value;
            if (previous >= 0) x += ui.Kern(previous, codePoint) * scale;
            previous = codePoint;
            var (gx, phase) = PenPlace(ui, x, scale);
            var g = ui.Lookup(codePoint, phase);
            if (g.PixelWidth > 0)
            {
                GlyphQuad(ui, g, gx, gy, scale, colour, shadow);
                colourGlyphs |= g.Colour;
            }
            x += g.Advance * scale;
        }
        float width = x - start;

        // A line that moved the atlas partway holds quads for two textures, as does one with colour glyphs: not worth remembering.
        if (ui.Generation == generation && !colourGlyphs) Remember(key, first, width);
        return width;
    }

    /// <summary>
    /// Queues the quad of UI-font glyph <paramref name="g"/> drawn from (<paramref name="x"/>, <paramref name="baseline"/>): a colour glyph (an
    /// emoji) as an image of the font's colour atlas, keeping its colours (<see cref="UiFont.ColourGlyphTint"/>).
    /// </summary>
    void GlyphQuad(UiFont ui, in UiFont.Glyph g, float x, float baseline, float scale, Vector4 colour, bool shadow)
    {
        // The atlas can have been replaced by the lookup of a glyph the line needed after all (it was too full): it is read for each glyph.
        var (texture, side) = ui.AtlasOf(g);
        NoteAtlas(texture, g.Colour);

        var uv = g.Uv(side);
        var tint = g.Colour ? UiFont.ColourGlyphTint(colour, shadow) : colour;
        Quad(x + g.OffsetX * scale, baseline + g.OffsetY * scale, x + (g.OffsetX + g.Width) * scale, baseline + (g.OffsetY + g.Height) * scale,
            uv.X, uv.Y, uv.Z, uv.W, tint);
    }

    /// <summary>
    /// Where a UI-font glyph with its pen at <paramref name="x"/> is drawn from, and the phase of its bitmap (<see cref="UiFont.Place"/>): the
    /// pen itself for glyphs placed freely, and for glyphs drawn at another <paramref name="scale"/> than 1 (resampled anyway).
    /// </summary>
    static (float X, int Phase) PenPlace(UiFont ui, float x, float scale) => ui.Snapped && (ui.Phases == 1 || scale == 1) ? ui.Place(x) : (x, 0);

    #endregion

    #region Flushing

    /// <summary>
    /// Draws everything queued since the last flush over <see cref="Target"/> (viewport <paramref name="width"/> × <paramref name="height"/>).
    /// </summary>
    public void Flush(int width, int height, Meitou.Data.Ui.UiRect? clip = null)
        => Flush(width, height, clip, null);

    /// <summary>
    /// A pass that collects several overlays (the HUD, the debug text, the loading screen) into one render encoder; dispose it to draw them.
    /// </summary>
    public OverlayPass BeginPass(int width, int height) => new(Gpu, width, height);

    /// <summary>
    /// The scissor of a flush: the whole target without a clip (as <see cref="PassTargets.At"/> gives), else the clip in the target's pixels.
    /// Vulkan's target is bottom-up, so its scissor is measured from the bottom; Metal's has the UI rectangles' top-left origin (a missing flip
    /// shifts every clipped widget down).
    /// </summary>
    PixelRect Scissor(GpuTexture target, int width, int height, Meitou.Data.Ui.UiRect? clip)
    {
        if (clip is not { } rect) return new PixelRect(0, 0, (uint)target.Desc.Width, (uint)target.Desc.Height);
        var clipped = rect.Intersect(new(0, 0, width, height));
        int left = (int)Math.Floor(clipped.X), right = (int)Math.Ceiling(clipped.X + clipped.Width);
        int top = (int)Math.Floor(clipped.Y), bottom = (int)Math.Ceiling(clipped.Y + clipped.Height);
        int scissorTop = Gpu.RenderTargetsBottomUp ? height - bottom : top;
        return new PixelRect(left, scissorTop, (uint)(right - left), (uint)(bottom - top));
    }

    /// <summary>
    /// Widget and font batches share one rendering; scissors and draw order still change per flush.
    /// </summary>
    public void Flush(int width, int height, Meitou.Data.Ui.UiRect? clip, OverlayPass? pass)
    {
        if (_batch.Count == 0 || width <= 0 || height <= 0 || Target is null)
        {
            ClearBatch();
            return;
        }

        var scissor = Scissor(Target, width, height, clip);
        if (pass is not null)
        {
            FlushToPass(pass, scissor);
            return;
        }

        DrawSegment(Target, width, height, scissor);
    }

    /// <summary>
    /// The atlas texture of a batch without atlas runs: the UI font's coverage atlas, else the baked one.
    /// </summary>
    SampledTexture Atlas => _uiFont is { } ui ? ui.Sampled : _atlasSampled;

    /// <summary>
    /// Empties the batch, its image and its atlas runs.
    /// </summary>
    void ClearBatch()
    {
        _batch.Clear();
        _imageBatch = null;
        _atlasRuns.Clear();
    }

    /// <summary>
    /// Hands the batch to <paramref name="pass"/>, which draws it with the other overlays in one render encoder.
    /// </summary>
    void FlushToPass(OverlayPass pass, PixelRect scissor)
    {
        // Only the scissor goes to the pass (the whole target without a clip, as PassTargets.At gives).
        var all = CollectionsMarshal.AsSpan(_batch);
        if (_atlasRuns.Count == 0)
        {
            pass.Add(this, all, _imageBatch, scissor, _imageBatch is null ? Atlas : null);
        }
        else
        {
            for (int run = 0; run < _atlasRuns.Count; run++)
            {
                var (from, to) = RunRange(run, all.Length);
                var (_, texture, image) = _atlasRuns[run];
                pass.Add(this, all[from..to], image ? texture : null, scissor, image ? null : texture);
            }
        }

        ClearBatch();
    }

    /// <summary>
    /// Draws the batch in a native segment of its own over <paramref name="target"/>. It is begun first: the overlay is also drawn after a frame
    /// ended (a screenshot's key list), and the segment opens the frame whose constants hold the vertices.
    /// </summary>
    void DrawSegment(GpuTexture target, int width, int height, PixelRect scissor)
    {
        // The pass's targets only here, for a segment of its own: a pass needs only the scissor (PassTargets is a class, made per flush it was
        // garbage).
        var t = PassTargets.Of(target, null).At(new PixelViewport(0, 0, width, height, 0, 1)) with { Scissor = scissor };
        var cmd = Gpu.BeginNative("debug overlay");
        cmd.BeginRendering(t.Rendering);
        _program.Set(_uScreen, (float)width, height);
        var floats = CollectionsMarshal.AsSpan(_batch);
        var vertices = Gpu.Frame.AllocateConstants((ulong)(floats.Length * 4), 16);
        MemoryMarshal.AsBytes(floats).CopyTo(new Span<byte>(vertices.Pointer, floats.Length * 4));

        // As the GL version drew: no depth test or culling, blended over by alpha. The alpha channel accumulates as "over" does, so a transparent
        // target (the UI layer) ends up premultiplied: colour a * c, alpha a.
        var state = DrawState.For(t.Formats, Gpu.DepthClamp,
            blend: new BlendState(true, BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha, AlphaSrc: BlendingFactor.One,
            AlphaDst: BlendingFactor.OneMinusSrcAlpha));
        state.Record(cmd, t);
        Span<LegacyProgram.Attribute?> attributes =
        [
            new LegacyProgram.Attribute(new GpuBufferBinding(vertices.Handle, vertices.Offset), InternalFormat.Rg32F, Stride * 4, false),
            new LegacyProgram.Attribute(new GpuBufferBinding(vertices.Handle, vertices.Offset + 8), InternalFormat.Rg32F, Stride * 4, false),
            new LegacyProgram.Attribute(new GpuBufferBinding(vertices.Handle, vertices.Offset + 16), InternalFormat.Rgba32F, Stride * 4, false),
        ];
        var pipeline = Gpu.Pipelines.Get(state.Pipeline(_program.Program, _program.VertexLayout(attributes), PrimitiveType.Triangles,
            t.Formats, "debug overlay"));
        cmd.BindPipeline(pipeline);
        Span<GpuBufferBinding> buffers = [attributes[0]!.Value.Buffer, attributes[1]!.Value.Buffer, attributes[2]!.Value.Buffer];
        cmd.BindVertexBuffers(0, buffers);
        DrawAtlasRuns(cmd, floats.Length);
        cmd.EndRendering();
        Gpu.EndNative(cmd);
        ClearBatch();
    }

    /// <summary>
    /// Draws the batch's first <paramref name="count"/> floats: one draw when one atlas texture serves them all, else one draw per atlas run.
    /// </summary>
    void DrawAtlasRuns(IGpuCommandList cmd, int count)
    {
        if (_imageBatch is not null || _atlasRuns.Count == 0)
        {
            _program.Set(_uImage, _imageBatch is null ? 0 : 1);
            _program.Bind(_samplerAtlas, _imageBatch ?? Atlas);
            _program.Flush(cmd);
            cmd.Draw((uint)(count / Stride));
            return;
        }

        for (int run = 0; run < _atlasRuns.Count; run++)
        {
            var (from, to) = RunRange(run, count);
            _program.Set(_uImage, _atlasRuns[run].Image ? 1 : 0);
            _program.Bind(_samplerAtlas, _atlasRuns[run].Texture);
            _program.Flush(cmd);
            cmd.Draw((uint)((to - from) / Stride), firstVertex: (uint)(from / Stride));
        }
    }

    /// <summary>
    /// The floats of the batch (of <paramref name="count"/> in all) that atlas run <paramref name="run"/> covers: from its start, the first
    /// run's from the batch's, to the next run's.
    /// </summary>
    (int From, int To) RunRange(int run, int count) =>
        (run == 0 ? 0 : _atlasRuns[run].Start, run + 1 < _atlasRuns.Count ? _atlasRuns[run + 1].Start : count);

    #endregion

    #region Overlay pass

    /// <summary>
    /// Collects painter-ordered batches, coalescing adjacent compatible draws into one upload and rendering.
    /// </summary>
    public sealed class OverlayPass(IGpuContext gpu, int width, int height) : IDisposable
    {
        /// <summary>
        /// The floats of the live adds (a replayed recording's stay in its array, <see cref="_chunks"/>).
        /// </summary>
        readonly List<float> _vertices = [];

        /// <summary>
        /// The pass's vertex floats in order: stretches of <see cref="_vertices"/> and of replayed recordings, copied once into the upload.
        /// </summary>
        readonly List<Chunk> _chunks = [];

        /// <summary>
        /// The floats queued so far, over every chunk.
        /// </summary>
        int _floatCount;

        /// <summary>
        /// The draws: runs of vertices with the same texture and scissor.
        /// </summary>
        readonly List<Run> _runs = [];

        /// <summary>
        /// The overlay whose program draws the pass (the first that adds).
        /// </summary>
        DebugOverlay? _renderer;

        /// <summary>
        /// The target every add draws into.
        /// </summary>
        GpuTexture? _target;

        /// <summary>
        /// A draw of the pass: its texture, whether it is an image, its scissor, and its vertices.
        /// </summary>
        readonly record struct Run(SampledTexture Texture, bool Image, PixelRect Scissor, int First, int Count);

        /// <summary>
        /// A stretch of the pass's floats: <paramref name="Source"/>'s from <paramref name="Start"/> (null: <see cref="_vertices"/>'s).
        /// </summary>
        readonly record struct Chunk(float[]? Source, int Start, int Count);

        /// <summary>
        /// One <see cref="Add"/> as recorded: its arguments, the data at <paramref name="First"/> in the recording's floats, and what the add found of
        /// it in a <paramref name="PassWidth"/> x <paramref name="PassHeight"/> pass: whether it lies wholly inside the clip and whether it is only
        /// solid shapes (a replay into a pass of that size reuses both).
        /// </summary>
        public readonly record struct Recorded(DebugOverlay Owner, SampledTexture? Image, PixelRect Clip, SampledTexture? Atlas, int First,
            int Count, bool Contained, bool Solid, int PassWidth, int PassHeight)
        {
            /// <summary>
            /// The signature before <c>Contained</c>, <c>Solid</c>, <c>PassWidth</c> and <c>PassHeight</c>, kept for code mods built against it
            /// (docs/modding.md "API compatibility").
            /// </summary>
            public void Deconstruct(
                out DebugOverlay owner, out SampledTexture? image, out PixelRect clip, out SampledTexture? atlas, out int first, out int count)
            {
                owner = Owner;
                image = Image;
                clip = Clip;
                atlas = Atlas;
                first = First;
                count = Count;
            }
        }

        /// <summary>
        /// The adds recorded since <see cref="BeginRecording"/>; null when not recording.
        /// </summary>
        List<Recorded>? _recording;

        /// <summary>
        /// The floats recorded with them.
        /// </summary>
        List<float>? _recordedFloats;

        /// <summary>
        /// Until <see cref="EndRecording"/>, every <see cref="Add"/> is also written to <paramref name="adds"/> and <paramref name="floats"/>.
        /// </summary>
        public void BeginRecording(List<Recorded> adds, List<float> floats) => (_recording, _recordedFloats) = (adds, floats);

        /// <summary>
        /// Stops recording.
        /// </summary>
        public void EndRecording() => (_recording, _recordedFloats) = (null, null);

        /// <summary>
        /// Adds again what was recorded, as <see cref="Add"/> would add each: the floats as one stretch, read from <paramref name="floats"/> when the
        /// pass draws (a recording's arrays are never changed once made), and the clip test's results kept from the recording when the pass is the
        /// size it was.
        /// </summary>
        public void Replay(float[] floats, Recorded[] adds)
        {
            if (_recording is not null)
            {
                foreach (var r in adds) Add(r.Owner, floats.AsSpan(r.First, r.Count), r.Image, r.Clip, r.Atlas);
                return;
            }

            int start = _floatCount;
            foreach (var r in adds)
            {
                Claim(r.Owner);
                bool known = r.PassWidth == width && r.PassHeight == height;
                var (contained, solid) = known ? (r.Contained, r.Solid) : Inspect(floats.AsSpan(r.First, r.Count), r.Clip);
                AddRun(r.Owner, r.Image, r.Atlas, contained ? FullClip : r.Clip, solid, (start + r.First) / Stride, r.Count / Stride);
            }

            if (floats.Length == 0) return;

            _chunks.Add(new(floats, 0, floats.Length));
            _floatCount += floats.Length;
        }

        /// <summary>
        /// Empties the pass for a new frame of <paramref name="newWidth"/> x <paramref name="newHeight"/>.
        /// </summary>
        public OverlayPass Reset(int newWidth, int newHeight)
        {
            width = newWidth;
            height = newHeight;
            ClearQueued();
            return this;
        }

        /// <summary>
        /// Adds <paramref name="owner"/>'s vertices <paramref name="data"/> to the pass, drawn with <paramref name="image"/> (null: the font atlas,
        /// or none for solid shapes) inside <paramref name="clip"/>; joined to the last run when they share its clip and texture.
        /// </summary>
        /// <param name="atlas">The font atlas texture the glyph quads of <paramref name="data"/> sample (a UI font's can change between runs); null:
        /// the owner's baked one.</param>
        public void Add(DebugOverlay owner, ReadOnlySpan<float> data, SampledTexture? image, PixelRect clip, SampledTexture? atlas = null)
        {
            Claim(owner);
            var (contained, solid) = Inspect(data, clip);
            if (_recording is not null && _recordedFloats is not null)
            {
                _recording.Add(new(owner, image, clip, atlas, _recordedFloats.Count, data.Length, contained, solid, width, height));
                _recordedFloats.AddRange(data);
            }

            int first = _floatCount / Stride;
            QueueLive(data);
            AddRun(owner, image, atlas, contained ? FullClip : clip, solid, first, data.Length / Stride);
        }

        /// <summary>
        /// The whole target as a scissor.
        /// </summary>
        PixelRect FullClip => new(0, 0, (uint)width, (uint)height);

        /// <summary>
        /// Checks that <paramref name="owner"/> shares the pass's GPU and target, and makes it the pass's renderer when it is the first.
        /// </summary>
        void Claim(DebugOverlay owner)
        {
            if (owner.Gpu != gpu || _target is not null && _target != owner.Target)
                throw new InvalidOperationException("An overlay pass must share its GPU and target.");
            _renderer ??= owner;
            _target = owner.Target;
        }

        /// <summary>
        /// Whether every vertex of <paramref name="data"/> lies inside <paramref name="clip"/>, and whether all are solid shapes.
        /// </summary>
        (bool Contained, bool Solid) Inspect(ReadOnlySpan<float> data, PixelRect clip)
        {
            // If no geometry reaches outside this scissor, the full viewport clips it identically.
            // Different widget clips can then share a draw without changing their pixels.
            bool contained = true, solid = true;
            float left = clip.X, right = left + clip.Width;
            float top = gpu.RenderTargetsBottomUp ? height - clip.Y - clip.Height : clip.Y, bottom = top + clip.Height;
            for (int i = 0; i < data.Length; i += Stride)
            {
                contained &= data[i] >= left && data[i] <= right && data[i + 1] >= top && data[i + 1] <= bottom;
                solid &= data[i + 2] < 0;
            }

            return (contained, solid);
        }

        /// <summary>
        /// Appends a live add's floats to <see cref="_vertices"/>, extending the last chunk when it ends where they start.
        /// </summary>
        void QueueLive(ReadOnlySpan<float> data)
        {
            if (data.Length == 0) return;

            int start = _vertices.Count;
            if (_chunks.Count > 0 && _chunks[^1] is { Source: null } last && last.Start + last.Count == start)
                _chunks[^1] = last with { Count = last.Count + data.Length };
            else
                _chunks.Add(new(null, start, data.Length));
            _vertices.AddRange(data);
            _floatCount += data.Length;
        }

        /// <summary>
        /// Draws <paramref name="count"/> vertices from <paramref name="first"/> with the add's texture inside <paramref name="clip"/>: joined to the
        /// last run when they share its clip and texture (solid shapes join any texture).
        /// </summary>
        void AddRun(DebugOverlay owner, SampledTexture? image, SampledTexture? atlas, PixelRect clip, bool solid, int first, int count)
        {
            var texture = image ?? atlas ?? owner._atlasSampled;
            bool isImage = image.HasValue;
            if (_runs.Count > 0)
            {
                var last = _runs[^1];
                if (SameClip(last.Scissor, clip) && (solid || last.Texture == texture && last.Image == isImage))
                {
                    _runs[^1] = last with { Count = last.Count + count };
                    return;
                }
            }
            _runs.Add(new(texture, isImage, clip, first, count));
        }

        /// <summary>
        /// Forgets every queued float, chunk and run, and the renderer and target.
        /// </summary>
        void ClearQueued()
        {
            _vertices.Clear();
            _chunks.Clear();
            _floatCount = 0;
            _runs.Clear();
            _renderer = null;
            _target = null;
        }

        /// <summary>
        /// Copies every chunk, in order, into <paramref name="upload"/>.
        /// </summary>
        void CopyChunks(Span<float> upload)
        {
            var own = CollectionsMarshal.AsSpan(_vertices);
            int at = 0;
            foreach (var chunk in _chunks)
            {
                var from = chunk.Source is { } source ? source.AsSpan(chunk.Start, chunk.Count) : own.Slice(chunk.Start, chunk.Count);
                from.CopyTo(upload[at..]);
                at += chunk.Count;
            }
        }

        /// <summary>
        /// Whether two scissors are the same rectangle.
        /// </summary>
        static bool SameClip(PixelRect a, PixelRect b) => a.X == b.X && a.Y == b.Y
            && a.Width == b.Width && a.Height == b.Height;

        /// <summary>
        /// Draws every run queued so far into the target in one rendering and empties the pass (nothing when nothing was added). Call before an
        /// interleaved native pass (such as <see cref="Ui.Hud.HudComposer"/>) that draws directly to the same target.
        /// </summary>
        public void Flush()
        {
            if (_renderer is not { } painter || _target is null || _runs.Count == 0) return;
            var cmd = gpu.BeginNative("UI overlay");
            var targets = PassTargets.Of(_target, null).At(new PixelViewport(0, 0, width, height, 0, 1));
            cmd.BeginRendering(targets.Rendering);
            try
            {
                var state = DrawState.For(targets.Formats, gpu.DepthClamp,
                    blend: new BlendState(true, BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha, AlphaSrc: BlendingFactor.One,
                    AlphaDst: BlendingFactor.OneMinusSrcAlpha));
                state.Record(cmd, targets);
                var upload = gpu.Frame.AllocateConstants((ulong)(_floatCount * 4), 16);
                CopyChunks(new Span<float>(upload.Pointer, _floatCount));
                Span<LegacyProgram.Attribute?> attributes =
                [
                    new(new GpuBufferBinding(upload.Handle, upload.Offset), InternalFormat.Rg32F, Stride * 4, false),
                    new(new GpuBufferBinding(upload.Handle, upload.Offset + 8), InternalFormat.Rg32F, Stride * 4, false),
                    new(new GpuBufferBinding(upload.Handle, upload.Offset + 16), InternalFormat.Rgba32F, Stride * 4, false),
                ];
                var program = painter._program;
                var pipeline = gpu.Pipelines.Get(state.Pipeline(program.Program, program.VertexLayout(attributes), PrimitiveType.Triangles,
                    targets.Formats, "UI overlay"));
                cmd.BindPipeline(pipeline);
                Span<GpuBufferBinding> buffers = [attributes[0]!.Value.Buffer, attributes[1]!.Value.Buffer, attributes[2]!.Value.Buffer];
                cmd.BindVertexBuffers(0, buffers);
                program.Set(painter._uScreen, (float)width, height);
                var scissor = targets.Scissor;
                foreach (var run in _runs)
                {
                    if (!SameClip(scissor, run.Scissor))
                    {
                        cmd.SetScissor(run.Scissor);
                        scissor = run.Scissor;
                    }

                    program.Set(painter._uImage, run.Image ? 1 : 0);
                    program.Bind(painter._samplerAtlas, run.Texture);
                    program.Flush(cmd);
                    cmd.Draw((uint)run.Count, firstVertex: (uint)run.First);
                }
            }
            finally
            {
                cmd.EndRendering();
                gpu.EndNative(cmd);
                ClearQueued();
            }
        }

        /// <summary>
        /// Draws every remaining run into the target (<see cref="Flush"/>).
        /// </summary>
        public void Dispose() => Flush();
    }

    #endregion

    #region Images and shapes

    /// <summary>
    /// Queues a texture rectangle. Flush before switching between image and font batches.
    /// </summary>
    public void Image(SampledTexture texture, Vector4 destination, Vector4 uv, Vector4 colour)
    {
        if (_batch.Count > 0 && (_imageBatch is null || _imageBatch.Value != texture))
            throw new InvalidOperationException("Flush before switching overlay textures.");
        _imageBatch = texture;
        Quad(destination.X, destination.Y, destination.Z, destination.W, uv.X, uv.Y, uv.Z, uv.W, colour);
    }

    /// <summary>
    /// Queues a texture rectangle turned by <paramref name="angle"/> radians (clockwise on screen) about its centre.
    /// </summary>
    public void ImageRotated(SampledTexture texture, Vector4 destination, Vector4 uv, Vector4 colour, float angle)
    {
        if (_batch.Count > 0 && (_imageBatch is null || _imageBatch.Value != texture))
            throw new InvalidOperationException("Flush before switching overlay textures.");
        _imageBatch = texture;
        var centre = new Vector2(destination.X + destination.Z, destination.Y + destination.W) / 2;
        var half = new Vector2(destination.Z - destination.X, destination.W - destination.Y) / 2;
        var (sin, cos) = MathF.SinCos(angle);
        Vector2 Corner(float sx, float sy) => centre + new Vector2(sx * half.X * cos - sy * half.Y * sin, sx * half.X * sin + sy * half.Y * cos);
        var (a, b, c, d) = (Corner(-1, -1), Corner(1, -1), Corner(1, 1), Corner(-1, 1));
        Emit(a.X, a.Y, uv.X, uv.Y, colour);
        Emit(b.X, b.Y, uv.Z, uv.Y, colour);
        Emit(c.X, c.Y, uv.Z, uv.W, colour);
        Emit(a.X, a.Y, uv.X, uv.Y, colour);
        Emit(c.X, c.Y, uv.Z, uv.W, colour);
        Emit(d.X, d.Y, uv.X, uv.W, colour);
    }

    /// <summary>
    /// Queues a solid triangle (pixels, top-left origin).
    /// </summary>
    public void Triangle(Vector2 a, Vector2 b, Vector2 c, Vector4 colour)
    {
        var vertices = Reserve(3);
        vertices[0] = new(new(a.X, a.Y, -1, 0), colour);
        vertices[1] = new(new(b.X, b.Y, -1, 0), colour);
        vertices[2] = new(new(c.X, c.Y, -1, 0), colour);
    }

    /// <summary>
    /// Queues a solid line segment <paramref name="thickness"/> pixels wide.
    /// </summary>
    public void Line(float x0, float y0, float x1, float y1, float thickness, Vector4 colour)
    {
        var d = new Vector2(x1 - x0, y1 - y0);
        float length = d.Length();
        if (length < 1e-3f) return;
        var n = new Vector2(-d.Y, d.X) / length * (thickness * 0.5f);
        OverlayVertex a = new(new(x0 + n.X, y0 + n.Y, -1, 0), colour), b = new(new(x1 + n.X, y1 + n.Y, -1, 0), colour);
        OverlayVertex c = new(new(x1 - n.X, y1 - n.Y, -1, 0), colour), e = new(new(x0 - n.X, y0 - n.Y, -1, 0), colour);
        var vertices = Reserve(6);
        vertices[0] = a;
        vertices[1] = b;
        vertices[2] = c;
        vertices[3] = a;
        vertices[4] = c;
        vertices[5] = e;
    }

    /// <summary>
    /// Queues a rectangle of two triangles with its corners' texture coordinates (<paramref name="u0"/> &lt; 0: solid).
    /// </summary>
    void Quad(float x0, float y0, float x1, float y1, float u0, float v0, float u1, float v1, Vector4 c)
    {
        OverlayVertex a = new(new(x0, y0, u0, v0), c), b = new(new(x1, y0, u1, v0), c);
        OverlayVertex d = new(new(x1, y1, u1, v1), c), e = new(new(x0, y1, u0, v1), c);
        var vertices = Reserve(6);
        vertices[0] = a;
        vertices[1] = b;
        vertices[2] = d;
        vertices[3] = a;
        vertices[4] = d;
        vertices[5] = e;
    }

    /// <summary>
    /// Queues one vertex.
    /// </summary>
    void Emit(float x, float y, float u, float v, Vector4 c)
    {
        Reserve(1)[0] = new(new(x, y, u, v), c);
    }

    /// <summary>
    /// One queued vertex as <see cref="Stride"/> floats: position and uv, then colour.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    readonly record struct OverlayVertex(Vector4 PositionUv, Vector4 Colour);

    /// <summary>
    /// Room for <paramref name="count"/> vertices at the end of the batch, to be written.
    /// </summary>
    Span<OverlayVertex> Reserve(int count)
    {
        int start = _batch.Count;
        int added = count * Stride;
        _batch.EnsureCapacity(start + added);
        CollectionsMarshal.SetCount(_batch, start + added);
        return MemoryMarshal.Cast<float, OverlayVertex>(CollectionsMarshal.AsSpan(_batch).Slice(start, added));
    }

    #endregion

    /// <summary>
    /// Releases the baked atlas, the UI font and the program.
    /// </summary>
    public void Dispose()
    {
        _atlas?.Dispose();
        _uiFont?.Dispose();
        _program.Dispose();
    }
}