namespace Meitou.Game.Rendering.Ui;

/// <summary>
/// Small monochrome faction emblems shared by the picker and both chat panels. Private-use characters keep their size in text layout.
/// </summary>
static class BadgeGlyphs
{
    /// <summary>
    /// First reserved character.
    /// </summary>
    internal const int First = 0xEAE1;

    /// <summary>
    /// Pixel width and height at the design size.
    /// </summary>
    internal const int Side = 15;

    /// <summary>
    /// Phoenix with spread wings, jeweled crown and horned warrior mask.
    /// </summary>
    static readonly string[] Masks =
    [
        "#.............#" +
        "##.....##....##" +
        "###...####..###" +
        ".###...#...###." +
        "..###..#..###.." +
        "#..#########..#" +
        ".###.#####.###." +
        "..###########.." +
        "....#######...." +
        "...##.###.##..." +
        "..##.#####.##.." +
        "....##.#.##...." +
        "...##..#..##..." +
        "......###......" +
        ".......#.......",

        ".......#......." +
        "......###......" +
        ".......#......." +
        ".#....###....#." +
        "###...###...###" +
        ".#...#####...#." +
        ".##.###.###.##." +
        ".#####...#####." +
        "..#####.#####.." +
        "..###########.." +
        "..##..###..##.." +
        "...#########..." +
        "..............." +
        "...#########..." +
        "...#########...",

        "#.............#" +
        "#.............#" +
        "##....#.#....##" +
        "##...#####...##" +
        "###..#####..###" +
        ".#############." +
        ".#############." +
        "..##.#####.##.." +
        "...#..###..#..." +
        "...##..#..##..." +
        "....#######...." +
        "....###.###...." +
        ".....##.##....." +
        ".....#.#.#....." +
        ".......#.......",
    ];

    /// <summary>
    /// Prefix only a recognized badge.
    /// </summary>
    internal static string Prefix(int style) => (style & 3) is > 0 and var badge ? char.ConvertFromUtf32(First + badge - 1) + " " : "";

    /// <summary>
    /// Supply the atlas with the coverage mask for one badge.
    /// </summary>
    internal static void Copy(int code, Span<byte> pixels)
    {
        string mask = Masks[code - First];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = mask[i] == '#' ? byte.MaxValue : (byte)0;
    }
}
