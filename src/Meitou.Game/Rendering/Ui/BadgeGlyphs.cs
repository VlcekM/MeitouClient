using System.Globalization;
using System.Xml.Linq;
using Meitou.Simulation.Progression;
using static StbTrueTypeSharp.StbTrueType;

namespace Meitou.Game.Rendering.Ui;

/// <summary>
/// Small vector versions of the banner symbols and service awards, shared by the picker and both chat panels.
/// </summary>
static class BadgeGlyphs
{
    /// <summary>
    /// First reserved character.
    /// </summary>
    internal const int First = 0xEAE1;

    /// <summary>
    /// The square viewBox of the icons in assets/badges.
    /// </summary>
    const float Side = 48;

    /// <summary>
    /// Embedded paths in wire order, loaded once when a font first draws a badge.
    /// </summary>
    static readonly Lazy<stbtt_vertex[][]> Outlines = new(() =>
        [Load("HolyNation"), Load("UnitedCities"), Load("ShekKingdom"), Load("Veteran"), Load("DistinguishedVeteran")]);

    /// <summary>
    /// Prefix only a recognized badge.
    /// </summary>
    internal static string Prefix(int style) =>
        ChatBadge.Id(style) is > 0 and <= ChatBadge.Distinguished and var badge ? char.ConvertFromUtf32(First + badge - 1) + " " : "";

    /// <summary>
    /// Each bundled SVG has one filled path with space-separated absolute M, L, Q and Z commands and integer coordinates.
    /// </summary>
    static stbtt_vertex[] Load(string name)
    {
        using var stream = typeof(BadgeGlyphs).Assembly.GetManifestResourceStream("Badges." + name + ".svg")!;
        var path = XElement.Load(stream).Elements().Single();
        string[] tokens = path.Attribute("d")!.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        int i = 0;
        short Coordinate() => short.Parse(tokens[i++], CultureInfo.InvariantCulture);

        List<stbtt_vertex> outline = [];
        stbtt_vertex start = default;
        while (i < tokens.Length)
        {
            string command = tokens[i++];
            var point = command switch
            {
                "M" => start = new() { type = STBTT_vmove, x = Coordinate(), y = Coordinate() },
                "L" => new() { type = STBTT_vline, x = Coordinate(), y = Coordinate() },
                "Q" => new() { type = STBTT_vcurve, cx = Coordinate(), cy = Coordinate(), x = Coordinate(), y = Coordinate() },
                "Z" => new stbtt_vertex { type = STBTT_vline, x = start.x, y = start.y },
                _ => throw new InvalidDataException(name + ".svg: unsupported path command " + command),
            };
            outline.Add(point);
        }

        return [.. outline];
    }

    /// <summary>
    /// Render at the requested font size straight into the glyph atlas coverage buffer, with SVG's downward Y axis.
    /// </summary>
    internal static unsafe void Rasterize(int code, int size, Span<byte> pixels)
    {
        var outline = Outlines.Value[code - First];
        float scale = size / Side;
        fixed (byte* data = pixels[..(size * size)])
        fixed (stbtt_vertex* points = outline)
        {
            var bitmap = new stbtt__bitmap { pixels = data, w = size, h = size, stride = size };
            stbtt_Rasterize(&bitmap, 0.15f, points, outline.Length, scale, scale, 0, 0, 0, 0, 0, null, false);
        }
    }
}
