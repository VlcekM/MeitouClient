namespace Meitou.Game.Ui;

/// <summary>
/// Where a DatapanelGUI stands its lines in a panel <paramref name="Height"/> pixels high (docs/game/ui-screens.md "Text panels"): the panel
/// holds <paramref name="Count"/> lines, each 0.94 / <paramref name="Count"/> of its height below the last, the first 0.03 of it down, and
/// every line's top is cut to a whole pixel. Across, a line's parts are shares of its canvas's width, each cut to whole pixels; where the canvas
/// is as wide as the panel (<see cref="PanelWideCanvas"/>) Meitou stands them as the original's.
/// </summary>
internal readonly record struct DatapanelRows(float Height, int Count)
{
    /// <summary>
    /// The lines a screen-high panel holds by default (the DatapanelGUI constructor <c>FUN_1406fce20</c>).
    /// </summary>
    internal const float DefaultPerScreen = 55;

    /// <summary>
    /// The most of a panel's width a button line's button takes (<c>FUN_1406f8390</c> clamps the width it is given to 0..0.98).
    /// </summary>
    const float MaxButtonShare = 0.98f;

    /// <summary>
    /// A button's height in DatapanelGUI line heights (the button line constructor <c>FUN_1406f8390</c> sets +0x14c to 1.2).
    /// </summary>
    const float ButtonLines = 1.2f;

    /// <summary>
    /// The panel's canvas is as wide as the panel: a DatapanelGUI made without its scroll flag, as the HUD's (<c>FUN_1406fb740</c>; the fourth
    /// argument of <c>FUN_14073ffe0</c>), so its lines stand across as <see cref="Text"/>, <see cref="Button"/> and <see cref="Progress"/>.
    /// </summary>
    internal bool PanelWideCanvas { get; init; }

    /// <summary>
    /// The share of the panel's height between one line's top and the next.
    /// </summary>
    float Spacing => 0.94f / Count;

    /// <summary>
    /// The pixels between one line's top and the next, before the cut to whole pixels.
    /// </summary>
    internal float Pitch => Spacing * Height;

    /// <summary>
    /// The rows of a panel <paramref name="height"/> pixels high that holds <paramref name="perScreen"/> lines at the height of a screen of
    /// <paramref name="screenLines"/> lines (<c>FUN_1406f62a0</c>): the whole lines of its share of the screen, at least one.
    /// </summary>
    internal static DatapanelRows For(float height, float perScreen, float screenLines) =>
        new(height, Math.Max(1, (int)(perScreen * (height * (1f / Math.Max(1, screenLines))))));

    /// <summary>
    /// Line <paramref name="index"/>'s top below the panel's, in whole pixels (<c>FUN_1406f7cb0</c>, <c>FUN_1406f9ab0</c>). The single-precision
    /// steps are the original's: a top that lands on a whole pixel depends on them.
    /// </summary>
    internal float Top(int index) => (int)(Height * (index * Spacing + 0.03f));

    /// <summary>
    /// A button line's button height in whole pixels (<c>FUN_1406fa4a0</c>): <see cref="ButtonLines"/> DatapanelGUI line heights, a line height
    /// being 0.9 of the spacing (<c>FUN_1406f62a0</c>, a double step), so 1.08 of the pitch, standing from the line's top.
    /// </summary>
    internal float ButtonHeight => (int)(Height * (float)(Spacing * 0.9) * ButtonLines);

    /// <summary>
    /// Each of <paramref name="count"/> lines' tops below the panel's, then the top of the line that would come next (the list's end);
    /// <paramref name="isButton"/> tells the button lines. The panel stands its lines on <see cref="Top"/> until a line other than a text line
    /// is added (<c>FUN_1406fd4e0</c> clears the panel's fixed-row flag +0x130, which clearing the panel <c>FUN_1406fd9a0</c> sets again); from
    /// then on a line stands at the previous line's bottom (<c>FUN_1406f7cb0</c>: its widgets' lowest bottom, slot 11 <c>FUN_1406f6ae0</c>,
    /// over the panel's height), and a button line's bottom is its top plus <see cref="ButtonHeight"/>. A text line's own bottom is its text's
    /// height (<c>FUN_1406f9ab0</c>); Meitou keeps the fixed rows' step after one.
    /// </summary>
    internal float[] Tops(int count, Func<int, bool> isButton)
    {
        var tops = new float[count + 1];
        tops[0] = Top(0);
        for (int i = 1; i <= count; i++)
            tops[i] = isButton(i - 1) ? Below(tops[i - 1] + ButtonHeight) : tops[i - 1] + Top(i) - Top(i - 1);

        return tops;
    }

    /// <summary>
    /// The top of a line placed at <paramref name="bottom"/> pixels below the panel's top: the original passes it as a share of the panel's height
    /// and cuts it back to whole pixels, so it can land a pixel above.
    /// </summary>
    float Below(float bottom) => Height > 0 ? (int)(Height * (bottom / Height)) : bottom;

    /// <summary>
    /// A text line's label and value box across a panel <paramref name="width"/> pixels wide, from the panel's left (<c>FUN_1406f9ab0</c>): from
    /// 3 % of the width, 96 % wide. The value is made 93 % wide and then given the label's size, so a right-aligned value ends at 99 %.
    /// </summary>
    internal static (float Left, float Width) Text(float width) => (MathF.Truncate(width * 0.03f), MathF.Truncate(width * 0.96f));

    /// <summary>
    /// A button line's button across a panel <paramref name="width"/> pixels wide, from the panel's left (<c>FUN_1406fa4a0</c>):
    /// <paramref name="share"/> of the width (at most 0.98, what a button line without a label is given), ending at 99 % of it.
    /// </summary>
    internal static (float Left, float Width) Button(float width, float share)
    {
        float wide = Math.Clamp(share, 0, MaxButtonShare);
        return (MathF.Truncate(width * (0.99f - wide)), MathF.Truncate(width * wide));
    }

    /// <summary>
    /// A progress line without a label across a panel <paramref name="width"/> pixels wide, from the panel's left (<c>FUN_1406fb1b0</c>): its
    /// bar and centred text from 2 % of the width, 96 % wide.
    /// </summary>
    internal static (float Left, float Width) Progress(float width) => (MathF.Truncate(width * 0.02f), MathF.Truncate(width * 0.96f));
}
