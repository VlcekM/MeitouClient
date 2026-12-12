using Meitou.Data.World;

namespace Meitou.Simulation.Replication;

/// <summary>
/// The codecs of the terrain and map patches (<see cref="TerrainPatch"/>, <see cref="MapPatch"/>): validated, immutable grids a mod sets over the
/// ground, built by a constructor that checks them, so they are written by their public members and read through that constructor (a bad one throws
/// <see cref="ArgumentException"/>, which a command decode answers with false).
/// </summary>
internal static class GridPatchCodecs
{
    /// <summary>
    /// Registers the codecs.
    /// </summary>
    public static void Register()
    {
        WireCodecs.Register<TerrainPatch>(WriteTerrain, ReadTerrain, 6 * 8);
        WireCodecs.Register<MapPatch>(WriteMap, ReadMap, 8 * 8);
    }

    #region Terrain

    /// <summary>
    /// Writes a terrain patch: its id, its cells' place and size, its ownership mask and its raw heights.
    /// </summary>
    static void WriteTerrain(WireWriter w, TerrainPatch patch)
    {
        WriteHeader(w, patch);
        var raw = patch.Raw;
        w.WriteVarUInt((ulong)raw.Length);
        foreach (ushort sample in raw) w.WriteVarUInt(sample);

        WriteOwned(w, patch);
    }

    /// <summary>
    /// Reads a terrain patch.
    /// </summary>
    static TerrainPatch ReadTerrain(WireReader r)
    {
        var (id, column0, row0, columns, rows) = ReadHeader(r);
        var raw = new ushort[r.ReadCount(8)];
        for (int k = 0; k < raw.Length; k++) raw[k] = (ushort)r.ReadVarUInt();

        return new TerrainPatch(id, column0, row0, columns, rows, raw, ReadOwned(r, columns * rows));
    }

    #endregion

    #region Map

    /// <summary>
    /// Writes a map patch: its kind, its id, its biome, its cells' place and size, its samples and its ownership mask.
    /// </summary>
    static void WriteMap(WireWriter w, MapPatch patch)
    {
        w.WriteVarUInt((ulong)patch.Kind);
        w.WriteInterned(patch.Biome);
        WriteHeader(w, patch);
        var samples = patch.Samples;
        w.WriteVarUInt((ulong)samples.Length);
        foreach (uint sample in samples) w.WriteVarUInt(sample);

        WriteOwned(w, patch);
    }

    /// <summary>
    /// Reads a map patch.
    /// </summary>
    static MapPatch ReadMap(WireReader r)
    {
        var kind = (MapKind)(int)Math.Min(r.ReadVarUInt(), int.MaxValue);
        string? biome = r.ReadInterned();
        var (id, column0, row0, columns, rows) = ReadHeader(r);
        var samples = new uint[r.ReadCount(8)];
        for (int k = 0; k < samples.Length; k++) samples[k] = (uint)r.ReadVarUInt();

        return new MapPatch(kind, id, column0, row0, columns, rows, samples, ReadOwned(r, columns * rows), biome);
    }

    #endregion

    #region Shared

    /// <summary>
    /// Writes the id and the cells' place and size.
    /// </summary>
    static void WriteHeader(WireWriter w, GridPatch patch)
    {
        w.WriteInterned(patch.Id);
        w.WriteVarInt(patch.Column0);
        w.WriteVarInt(patch.Row0);
        w.WriteVarInt(patch.Columns);
        w.WriteVarInt(patch.Rows);
    }

    /// <summary>
    /// Reads what <see cref="WriteHeader"/> wrote.
    /// </summary>
    static (string Id, int Column0, int Row0, int Columns, int Rows) ReadHeader(WireReader r) =>
        (r.ReadInterned() ?? "", (int)r.ReadVarInt(), (int)r.ReadVarInt(), (int)r.ReadVarInt(), (int)r.ReadVarInt());

    /// <summary>
    /// Writes whether the patch owns every cell and, when it does not, a bit for each.
    /// </summary>
    static void WriteOwned(WireWriter w, GridPatch patch)
    {
        w.WriteBit(patch.OwnsAll);
        if (patch.OwnsAll) return;

        for (int j = 0; j < patch.Rows; j++)
        {
            for (int i = 0; i < patch.Columns; i++) w.WriteBit(patch.Owns(i, j));
        }
    }

    /// <summary>
    /// Reads the ownership mask of <paramref name="cells"/> cells (empty: every cell).
    /// </summary>
    static bool[] ReadOwned(WireReader r, int cells)
    {
        if (r.ReadBit()) return [];

        var owned = new bool[(int)Math.Clamp(cells, 0, r.BitsLeft)];
        for (int k = 0; k < owned.Length; k++) owned[k] = r.ReadBit();

        return owned;
    }

    #endregion
}
