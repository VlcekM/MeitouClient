namespace Meitou.Game.Ui;

/// <summary>
/// Where a DatapanelGUI stands its lines in a panel <paramref name="Height"/> pixels high (docs/game/ui-screens.md "Text panels"): the panel
/// holds <paramref name="Count"/> lines, each 0.94 / <paramref name="Count"/> of its height below the last, the first 0.03 of it down, and
/// every line's top is cut to a whole pixel.
/// </summary>
internal readonly record struct DatapanelRows(float Height, int Count)
{
    /// <summary>
    /// The lines a screen-high panel holds by default (the DatapanelGUI constructor <c>FUN_1406fce20</c>).
    /// </summary>
    internal const float DefaultPerScreen = 55;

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
}
