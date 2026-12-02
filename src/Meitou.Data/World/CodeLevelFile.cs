namespace Meitou.Data.World;

/// <summary>
/// A level file a code mod made in its data phase (docs/modding.md "Data phase"; docs/formats/zones.md "Mods"): read as a file of that mod's own
/// level layer, the layer after its <c>leveldata</c> folder (or at the end of the list, for a mod the load order does not name), as if it were
/// a file of that folder.
/// </summary>
/// <param name="Layer">The mod's data file name without its extension (the name its layer goes by).</param>
/// <param name="FileName">The file's name: <c>zone.X.Y.zone</c>, <see cref="WorldLevelData.LevelFileName"/> or
/// <see cref="WorldLevelData.InteriorsFileName"/>.</param>
/// <param name="Bytes">The file's contents, as an FCS level file (<see cref="LevelFile.Read(byte[])"/> reads them).</param>
public sealed record CodeLevelFile(string Layer, string FileName, byte[] Bytes)
{
    /// <summary>
    /// Whether <paramref name="fileName"/> is a name the level loader reads from a layer: a zone file, the level file or the interiors file.
    /// </summary>
    public static bool IsLevelFileName(string fileName) =>
        fileName == WorldLevelData.LevelFileName
        || fileName == WorldLevelData.InteriorsFileName
        || ZoneCoordinate.TryParseFileName(fileName, out _);
}
