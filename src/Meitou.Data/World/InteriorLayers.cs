using Meitou.Data.Fcs;

namespace Meitou.Data.World;

/// <summary>
/// The level layers' <c>interiors.level</c> files one by one, read again from disk: which layers have a layout, and what the layers before the level
/// editor's mod make of it (docs/game/interior-editor.md). A file that does not read is left out.
/// </summary>
public sealed class InteriorLayers(WorldLevelData levels)
{
    /// <summary>
    /// The files by layer index, read on first use.
    /// </summary>
    IReadOnlyList<(int Layer, FcsFile File)>? _files;

    /// <summary>
    /// The layers that have each layout, by its string id, in load order.
    /// </summary>
    Dictionary<string, List<int>>? _layers;

    /// <summary>
    /// The files by layer index.
    /// </summary>
    IReadOnlyList<(int Layer, FcsFile File)> Files => _files ??= [.. ReadFiles()];

    /// <summary>
    /// The layers whose file has layout <paramref name="id"/>, in load order: indices into <see cref="WorldLevelData.Layers"/>.
    /// </summary>
    public IReadOnlyList<int> Of(string id) => (_layers ??= Index()).TryGetValue(id, out var layers) ? layers : [];

    /// <summary>
    /// The records the layers before <paramref name="layer"/> make.
    /// </summary>
    public GameDatabase Below(int layer)
    {
        var below = new GameDatabase { LocalRecords = true };
        foreach (var (index, file) in Files)
            if (index < layer) below.Apply(file, levels.Layers[index].ToString());

        return below;
    }

    /// <summary>
    /// The highest number an instance or state id of the files starts with: a new one counts on from it.
    /// </summary>
    public int HighestNumber() => Files
        .SelectMany(f => f.File.Records.Select(r => r.StringId).Concat(f.File.Records.SelectMany(r => r.Instances).Select(i => i.Id)))
        .Select(NumberOf)
        .DefaultIfEmpty()
        .Max();

    /// <summary>
    /// The number an id starts with; 0 for one without.
    /// </summary>
    static int NumberOf(string id)
    {
        int end = id.IndexOf('-');
        return int.TryParse(end < 0 ? id : id.AsSpan(0, end), System.Globalization.CultureInfo.InvariantCulture, out int n) ? n : 0;
    }

    /// <summary>
    /// The layers that have each layout.
    /// </summary>
    Dictionary<string, List<int>> Index()
    {
        var layers = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        foreach (var (layer, file) in Files)
        {
            foreach (var record in file.Records)
            {
                if (record.RecordType != FcsRecordType.InstanceCollection) continue;
                if (!layers.TryGetValue(record.StringId, out var list)) layers[record.StringId] = list = [];
                list.Add(layer);
            }
        }

        return layers;
    }

    /// <summary>
    /// Reads the file of every layer that has one.
    /// </summary>
    IEnumerable<(int Layer, FcsFile File)> ReadFiles()
    {
        for (int i = 0; i < levels.Layers.Count; i++)
        {
            string path = Content.GameFiles.Resolve(Path.Combine(levels.Layers[i].Directory, WorldLevelData.InteriorsFileName));
            if (File.Exists(path) && ReadFile(path) is { } file) yield return (i, file);
        }
    }

    /// <summary>
    /// The level file at <paramref name="path"/>; null when it does not read.
    /// </summary>
    public static FcsFile? ReadFile(string path)
    {
        try
        {
            return LevelFile.ReadFile(path).Data;
        }
        catch (Exception e) when (e is FcsFormatException or EndOfStreamException or InvalidDataException or IOException)
        {
            return null;
        }
    }
}
