using System.Buffers.Binary;
using System.Numerics;

namespace Meitou.Data.Save;

/// <summary>
/// The dead ends the player's groups have found (Meitou-only, docs/game/group-travel.md), kept in <see cref="SaveFolder.DeadEndsName"/> at the save's
/// root (layout: docs/formats/save.md "Dead ends").
/// </summary>
/// <param name="GridSide">The cells on a side of the terrain grid the steps are of.</param>
/// <param name="Steps">The shut steps of that grid, each with the smallest radius it stops.</param>
/// <param name="Roads">The roads that do not lead on.</param>
public sealed record SaveDeadEnds(int GridSide, IReadOnlyList<(int Step, float Radius)> Steps, IReadOnlyList<SaveDeadEnds.RoadEnd> Roads)
{
    /// <summary>
    /// A road whose way from <paramref name="End"/> on to <paramref name="To"/> is shut for walkers of <paramref name="Radius"/> and larger.
    /// </summary>
    public sealed record RoadEnd(Vector3 End, Vector3 To, float Radius);

    /// <summary>
    /// The file's first bytes, "MTDE".
    /// </summary>
    static ReadOnlySpan<byte> Magic => "MTDE"u8;

    /// <summary>
    /// The file format this code writes and reads.
    /// </summary>
    const int Format = 1;

    /// <summary>
    /// The most steps and roads a file may hold.
    /// </summary>
    public const int MostSteps = 200_000, MostRoads = 2_000;

    /// <summary>
    /// The bytes of the head, a step and a road.
    /// </summary>
    const int HeadBytes = 20, StepBytes = 8, RoadBytes = 28;

    /// <summary>
    /// The file; null when there is nothing to keep, so a save without dead ends has none.
    /// </summary>
    public byte[]? Write()
    {
        if (Steps.Count + Roads.Count == 0) return null;

        using var stream = new MemoryStream(HeadBytes + Steps.Count * StepBytes + Roads.Count * RoadBytes);
        using var writer = new BinaryWriter(stream);
        writer.Write(Magic);
        writer.Write(Format);
        writer.Write(GridSide);
        writer.Write(Steps.Count);
        writer.Write(Roads.Count);
        foreach (var (step, radius) in Steps)
        {
            writer.Write(step);
            writer.Write(radius);
        }

        foreach (var road in Roads)
            foreach (float part in (float[])[road.End.X, road.End.Y, road.End.Z, road.To.X, road.To.Y, road.To.Z, road.Radius]) writer.Write(part);

        writer.Flush();
        return stream.ToArray();
    }

    /// <summary>
    /// The dead ends in <paramref name="file"/>: none when it is null; null when it cannot be read.
    /// </summary>
    public static SaveDeadEnds? Read(byte[]? file)
    {
        if (file is null) return new(0, [], []);
        if (file.Length < HeadBytes || !file.AsSpan(0, 4).SequenceEqual(Magic) || BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(4)) != Format)
            return null;

        using var reader = new BinaryReader(new MemoryStream(file, 8, file.Length - 8));
        int side = reader.ReadInt32(), steps = reader.ReadInt32(), roads = reader.ReadInt32();
        if (steps is < 0 or > MostSteps || roads is < 0 or > MostRoads || file.Length != HeadBytes + steps * StepBytes + roads * RoadBytes) return null;

        var shut = new (int Step, float Radius)[steps];
        for (int k = 0; k < steps; k++) shut[k] = (reader.ReadInt32(), reader.ReadSingle());

        var ends = new RoadEnd[roads];
        for (int k = 0; k < roads; k++) ends[k] = new(ReadPoint(reader), ReadPoint(reader), reader.ReadSingle());

        return new(side, shut, ends);
    }

    /// <summary>
    /// One point.
    /// </summary>
    static Vector3 ReadPoint(BinaryReader reader) => new(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
}
