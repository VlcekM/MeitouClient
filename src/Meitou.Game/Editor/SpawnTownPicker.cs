using System.Globalization;
using Meitou.Data.Ui;

namespace Meitou.Game.Editor;

/// <summary>
/// One alphabetical list shared by both editors. The server numbers its offer independently, with the original start at zero.
/// </summary>
internal sealed class SpawnTownPicker
{
    /// <summary>
    /// Server index for each displayed row.
    /// </summary>
    readonly int[] _indices;

    /// <summary>
    /// Localised captions for the native dropdown.
    /// </summary>
    internal string[] Labels { get; }

    /// <summary>
    /// The same rows for the Faithful combo box.
    /// </summary>
    internal UiListItem[] Items { get; }

    /// <summary>
    /// Display index, initially the original start wherever it sorts.
    /// </summary>
    internal int Selected { get; private set; }

    /// <summary>
    /// The index to return to the server on confirmation.
    /// </summary>
    internal int ServerIndex => _indices[Selected];

    /// <summary>
    /// Sorts by the town name before formatting the captions.
    /// </summary>
    internal SpawnTownPicker(IReadOnlyList<string> towns)
    {
        _indices = Enumerable.Range(0, towns.Count)
            .OrderBy(i => towns[i], StringComparer.CurrentCultureIgnoreCase)
            .ToArray();

        Selected = Array.IndexOf(_indices, 0);
        Labels = [.. _indices.Select(i => Loc.Tr("Start in {1}", towns[i]))];
        Items = [.. Labels.Select((label, row) => new UiListItem(row.ToString(CultureInfo.InvariantCulture), label))];
    }

    /// <summary>
    /// Keeps the choice across character switches until the whole squad is confirmed.
    /// </summary>
    internal void Select(int row)
    {
        if (row >= 0 && row < Labels.Length) Selected = row;
    }
}
