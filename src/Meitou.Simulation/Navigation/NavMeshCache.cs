using System.Numerics;
using System.Text;
using Meitou.Content;
using Meitou.Data;
using Meitou.Data.World;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// The on-disk cache of built zone meshes, in our own format, keyed by the zone's building hash and the build settings (docs/simulation.md, stage 5).
/// Lives outside the repository, by default under <c>%LOCALAPPDATA%\Meitou\navmesh</c>.
/// </summary>
public sealed class NavMeshCache
{
    /// <summary>
    /// Bump when the builder's output changes for the same input (a new rule in the gatherer or the pruner).
    /// </summary>
    public const int BuilderVersion = 109;

    /// <summary>
    /// The layout version of the cache file; a file with another is not read.
    /// </summary>
    const int FormatVersion = 10;
    /// <summary>
    /// The first four bytes of a cache file.
    /// </summary>
    static readonly byte[] Magic = "MNAV"u8.ToArray();

    /// <summary>
    /// What a polygon's entry in the height section holds (<see cref="WriteHeights"/>).
    /// </summary>
    enum HeightKind : byte
    {
        /// <summary>
        /// No heights: the polygon lies on its plane.
        /// </summary>
        None,
        /// <summary>
        /// <see cref="HeightGrid.OnTerrain"/>.
        /// </summary>
        OnTerrain,
        /// <summary>
        /// <see cref="HeightGrid.OnTerrainTriangles"/>.
        /// </summary>
        OnTerrainTriangles,
        /// <summary>
        /// A packed grid: its box, step, size, lowest height, height per code step, then its codes.
        /// </summary>
        Grid,
    }

    /// <summary>
    /// A cache in <paramref name="directory"/>; null: <see cref="LoadCaches.Root"/>'s <c>navmesh</c>.
    /// </summary>
    public NavMeshCache(string? directory = null)
    {
        Directory = directory ?? LoadCaches.Folder("navmesh");
    }

    /// <summary>
    /// The folder the zone files are written to (made by the first <see cref="Save"/>).
    /// </summary>
    public string Directory { get; }

    /// <summary>
    /// The cache file of zone (<paramref name="zoneX"/>, <paramref name="zoneZ"/>): <c>zone.X.Z.nav</c> in <see cref="Directory"/>.
    /// </summary>
    public string PathOf(int zoneX, int zoneZ) => Path.Combine(Directory, $"zone.{zoneX}.{zoneZ}.nav");

    /// <summary>
    /// Hash of the settings that change the mesh (not the thread count).
    /// </summary>
    public static uint SettingsHash(NavBuildSettings s) => SettingsHash(s, BuilderVersion);

    /// <summary>
    /// The same settings hashed with a particular builder revision.
    /// </summary>
    static uint SettingsHash(NavBuildSettings s, int version)
    {
        uint h = (uint)version;
        foreach (var v in new[] { s.CellSize, s.CellHeight, s.DoorInflateCells, s.AgentHeight, s.MaxClimb, s.MaxSimplificationError,
            s.SeedDistance, s.SeedHeightSlack })
            h = (h * 16777619) ^ (uint)BitConverter.SingleToInt32Bits(v);

        foreach (var v in new[] { s.TileCells, s.MaxEdgeLength, s.MinRegionArea, s.MergeRegionArea, s.Watershed ? 1 : 0 })
            h = (h * 16777619) ^ (uint)v;

        return h;
    }

    /// <summary>
    /// Hash of the inputs every zone shares, by size and write time (not contents): the data files, map files, level files of every layer,
    /// collision files the records name and the DotRecast version (<see cref="NavContentHash"/>).
    /// </summary>
    public static uint ContentHash(GameInstall install, GameDatabase db, WorldLevelData levels) => NavContentHash.Of(install, db, levels);

    /// <summary>
    /// The cache stamp for a builder revision, with the current settings and shared game data.
    /// </summary>
    internal static uint Stamp(NavBuildSettings settings, uint content, int version = BuilderVersion) =>
        SettingsHash(settings, version) * 16777619 ^ content;

    /// <summary>
    /// Older builder stamps that differ only by revision. Builder 95 introduced format 10 (the packed height grids).
    /// </summary>
    internal static HashSet<uint> OlderStamps(NavBuildSettings settings, uint content)
    {
        const int firstPacked = 95;
        var stamps = new HashSet<uint>();
        for (int version = firstPacked; version < BuilderVersion; version++)
            stamps.Add(Stamp(settings, content, version));

        return stamps;
    }

    /// <summary>
    /// The cached mesh when the file exists and matches the hashes; null otherwise (missing, stale or damaged).
    /// </summary>
    public ZoneNavMesh? TryLoad(int zoneX, int zoneZ, uint buildingHash, uint settingsHash) =>
        TryLoad(zoneX, zoneZ, buildingHash, settingsHash, null);

    /// <summary>
    /// Like the strict load, optionally accepting earlier revisions of this builder with the same inputs.
    /// </summary>
    internal ZoneNavMesh? TryLoad(int zoneX, int zoneZ, uint buildingHash, uint settingsHash, IReadOnlySet<uint>? older)
    {
        var path = PathOf(zoneX, zoneZ);
        if (!File.Exists(path)) return null;

        try
        {
            using var r = new BinaryReader(File.OpenRead(path), Encoding.UTF8);
            if (!ReadHeader(r, zoneX, zoneZ, out uint buildings, out uint stamp) || buildings != buildingHash) return null;
            if (stamp != settingsHash && older?.Contains(stamp) != true) return null;

            return ReadBody(r, zoneX, zoneZ);
        }
        catch (Exception e) when (e is IOException or EndOfStreamException or InvalidDataException or OverflowException or OutOfMemoryException)
        {
            return null;
        }
    }

    /// <summary>
    /// Reads only the header for a background refresh. An absent, truncated or incompatible file is left to the normal load path.
    /// </summary>
    internal bool IsOlder(ZoneCoordinate zone, IReadOnlySet<uint> older, out uint buildings)
    {
        buildings = 0;
        var path = PathOf(zone.X, zone.Y);
        if (!File.Exists(path)) return false;

        try
        {
            using var r = new BinaryReader(File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete), Encoding.UTF8);
            return ReadHeader(r, zone.X, zone.Y, out buildings, out uint stamp) && older.Contains(stamp);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Verifies the layout and zone before returning the two hashes of its inputs.
    /// </summary>
    static bool ReadHeader(BinaryReader r, int x, int y, out uint buildings, out uint stamp)
    {
        buildings = 0;
        stamp = 0;

        if (!r.ReadBytes(4).AsSpan().SequenceEqual(Magic) || r.ReadInt32() != FormatVersion) return false;
        if (r.ReadInt32() != x || r.ReadInt32() != y) return false;

        buildings = r.ReadUInt32();
        stamp = r.ReadUInt32();

        return true;
    }

    /// <summary>
    /// Reads a cached mesh after its header; null when the trailer does not match (a truncated write).
    /// </summary>
    static ZoneNavMesh? ReadBody(BinaryReader r, int zoneX, int zoneZ)
    {
        var boundsMin = new Vector2(r.ReadSingle(), r.ReadSingle());
        var boundsMax = new Vector2(r.ReadSingle(), r.ReadSingle());
        int interiorStart = r.ReadInt32();
        var vertices = new Vector3[r.ReadInt32()];
        for (int i = 0; i < vertices.Length; i++)
            vertices[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());

        var doorIds = new string[r.ReadInt32()];
        for (int i = 0; i < doorIds.Length; i++)
            doorIds[i] = r.ReadString();

        var buildingIds = new string[r.ReadInt32()];
        for (int i = 0; i < buildingIds.Length; i++)
            buildingIds[i] = r.ReadString();

        int count = r.ReadInt32();
        var doorOf = doorIds.Length > 0 ? new int[count] : null;
        var buildingOf = buildingIds.Length > 0 ? new int[count] : null;
        var polygons = new int[count][];
        var neighbours = new int[count][];
        var areas = new byte[count];
        var kept = new bool[count];
        var links = new int[]?[count];
        for (int p = 0; p < count; p++)
        {
            int n = r.ReadByte();
            areas[p] = r.ReadByte();
            kept[p] = r.ReadBoolean();
            polygons[p] = new int[n];
            neighbours[p] = new int[n];
            for (int k = 0; k < n; k++)
                polygons[p][k] = r.ReadInt32();

            for (int k = 0; k < n; k++)
                neighbours[p][k] = r.ReadInt32();

            int linkCount = r.ReadUInt16();
            if (linkCount > 0)
            {
                links[p] = new int[linkCount * 2];
                for (int i = 0; i < links[p]!.Length; i++)
                    links[p]![i] = r.ReadInt32();
            }

            if (doorOf is not null) doorOf[p] = r.ReadInt16();
            if (buildingOf is not null) buildingOf[p] = r.ReadInt16();
        }

        var corners = new Vector3[r.ReadInt32() * 3];
        for (int i = 0; i < corners.Length; i++)
            corners[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());

        var heights = ReadHeights(r, count);
        var gateSides = ReadGateSides(r);
        var codePoints = ReadCodePoints(r);
        var portalWidths = ReadPortalWidths(r);
        var floorRows = ReadFloorRows(r);
        if (r.ReadInt32() != count)
            return null; // trailer: truncated writes fail here

        return new ZoneNavMesh
        {
            ZoneX = zoneX,
            ZoneZ = zoneZ,
            Vertices = vertices,
            Polygons = polygons,
            Neighbours = neighbours,
            Areas = areas,
            Links = links,
            Kept = kept,
            BoundsMin = boundsMin,
            BoundsMax = boundsMax,
            DoorIds = doorIds.Length > 0 ? doorIds : null,
            DoorOf = doorOf,
            GateSides = gateSides,
            BuildingIds = buildingIds.Length > 0 ? buildingIds : null,
            BuildingOf = buildingOf,
            CodePoints = codePoints,
            PortalWidths = portalWidths,
            FloorRows = floorRows,
            Surfaces = corners.Length > 0 ? new NavSurfaces(corners) : null,
            Heights = heights,
            InteriorStart = interiorStart,
        };
    }

    /// <summary>
    /// The per-polygon heights (null when the mesh has none): the zone's sample count, then an entry per polygon, the grids' codes read into one
    /// buffer for the zone.
    /// </summary>
    static HeightGrid?[]? ReadHeights(BinaryReader r, int count)
    {
        if (!r.ReadBoolean()) return null;

        var codes = new ushort[r.ReadInt32()];
        var heights = new HeightGrid?[count];
        int used = 0;
        for (int p = 0; p < count; p++)
        {
            heights[p] = (HeightKind)r.ReadByte() switch
            {
                HeightKind.None => null,
                HeightKind.OnTerrain => HeightGrid.OnTerrain,
                HeightKind.OnTerrainTriangles => HeightGrid.OnTerrainTriangles,
                HeightKind.Grid => ReadGrid(r, codes, ref used),
                _ => throw new InvalidDataException("Unknown height entry."),
            };
        }

        return heights;
    }

    /// <summary>
    /// One packed grid, its codes read into <paramref name="codes"/> from <paramref name="used"/> (moved past them).
    /// </summary>
    static HeightGrid ReadGrid(BinaryReader r, ushort[] codes, ref int used)
    {
        float x0 = r.ReadSingle();
        float z0 = r.ReadSingle();
        float step = r.ReadSingle();
        int columns = r.ReadUInt16();
        int rows = r.ReadUInt16();
        float low = r.ReadSingle();
        float scale = r.ReadSingle();
        int n = columns * rows;
        if (n == 0 || n > codes.Length - used) throw new InvalidDataException("Height grid past the zone's samples.");

        for (int i = 0; i < n; i++)
            codes[used + i] = r.ReadUInt16();

        var grid = HeightGrid.Packed(x0, z0, step, columns, rows, codes, used, low, scale);
        used += n;
        return grid;
    }

    /// <summary>
    /// The gates' side points (null when the zone has none).
    /// </summary>
    static GateSide[]? ReadGateSides(BinaryReader r)
    {
        var sides = new GateSide[r.ReadInt32()];
        for (int i = 0; i < sides.Length; i++)
            sides[i] = new GateSide(r.ReadString(), ReadVector(r), ReadVector(r));

        return sides.Length > 0 ? sides : null;
    }

    /// <summary>
    /// Where the zone's interior buildings read their own code (null when the zone has none).
    /// </summary>
    static BuildingCodePoint[]? ReadCodePoints(BinaryReader r)
    {
        var points = new BuildingCodePoint[r.ReadInt32()];
        for (int i = 0; i < points.Length; i++)
            points[i] = new BuildingCodePoint(r.ReadString(), ReadVector(r));

        return points.Length > 0 ? points : null;
    }

    /// <summary>
    /// The measured portal widths (null when the mesh has none).
    /// </summary>
    static NavPortalWidths? ReadPortalWidths(BinaryReader r)
    {
        var entries = new NavPortalWidth[r.ReadInt32()];
        for (int i = 0; i < entries.Length; i++)
        {
            var a = new Vector2(r.ReadSingle(), r.ReadSingle());
            var b = new Vector2(r.ReadSingle(), r.ReadSingle());
            entries[i] = new NavPortalWidth(a, b, r.ReadSingle());
        }

        return entries.Length > 0 ? new NavPortalWidths(entries) : null;
    }

    /// <summary>
    /// The openings on building floors (null when the mesh has none).
    /// </summary>
    static HashSet<(int Polygon, int Edge)>? ReadFloorRows(BinaryReader r)
    {
        int count = r.ReadInt32();
        var rows = new HashSet<(int Polygon, int Edge)>(count);
        for (int i = 0; i < count; i++) rows.Add((r.ReadInt32(), r.ReadInt32()));

        return count > 0 ? rows : null;
    }

    /// <summary>
    /// Reads three floats.
    /// </summary>
    static Vector3 ReadVector(BinaryReader r) => new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());

    /// <summary>
    /// Writes a zone's mesh with the hashes <see cref="TryLoad"/> checks: to a temporary file first, then moved over the zone's file.
    /// </summary>
    public void Save(ZoneNavMesh m, uint buildingHash, uint settingsHash)
    {
        System.IO.Directory.CreateDirectory(Directory);
        var path = PathOf(m.ZoneX, m.ZoneZ);
        var temp = path + "." + Environment.ProcessId + ".tmp";
        using (var w = new BinaryWriter(File.Create(temp), Encoding.UTF8))
        {
            w.Write(Magic);
            w.Write(FormatVersion);
            w.Write(m.ZoneX);
            w.Write(m.ZoneZ);
            w.Write(buildingHash);
            w.Write(settingsHash);
            w.Write(m.BoundsMin.X);
            w.Write(m.BoundsMin.Y);
            w.Write(m.BoundsMax.X);
            w.Write(m.BoundsMax.Y);
            w.Write(m.InteriorStart);
            w.Write(m.Vertices.Length);
            foreach (var v in m.Vertices)
            {
                w.Write(v.X);
                w.Write(v.Y);
                w.Write(v.Z);
            }

            var ids = m.DoorIds ?? [];
            w.Write(ids.Length);
            foreach (var id in ids)
                w.Write(id);

            var buildings = m.BuildingIds ?? [];
            w.Write(buildings.Length);
            foreach (var id in buildings)
                w.Write(id);

            w.Write(m.PolygonCount);
            for (int p = 0; p < m.PolygonCount; p++)
                WritePolygon(w, m, p, ids.Length > 0, buildings.Length > 0);

            var corners = m.Surfaces?.Corners ?? [];
            w.Write(corners.Length / 3);
            foreach (var c in corners)
            {
                w.Write(c.X);
                w.Write(c.Y);
                w.Write(c.Z);
            }

            WriteHeights(w, m.Heights);
            WriteGateSides(w, m.GateSides);
            WriteCodePoints(w, m.CodePoints);
            WritePortalWidths(w, m.PortalWidths);
            WriteFloorRows(w, m.FloorRows);
            w.Write(m.PolygonCount);
        }

        File.Move(temp, path, overwrite: true);
    }

    /// <summary>
    /// Writes one polygon: its corners, neighbours, links, area, kept flag, (with doors) its door and (with interiors) its building.
    /// </summary>
    static void WritePolygon(BinaryWriter w, ZoneNavMesh m, int p, bool withDoors, bool withBuildings)
    {
        w.Write((byte)m.Polygons[p].Length);
        w.Write(m.Areas[p]);
        w.Write(m.Kept[p]);
        foreach (int i in m.Polygons[p])
            w.Write(i);

        foreach (int n in m.Neighbours[p])
            w.Write(n);

        var l = m.LinksOf(p);
        w.Write((ushort)(l.Length / 2));
        foreach (int i in l)
            w.Write(i);

        if (withDoors) w.Write((short)(m.DoorOf?[p] ?? -1));
        if (withBuildings) w.Write((short)(m.BuildingOf?[p] ?? -1));
    }

    /// <summary>
    /// Writes the gates' side points (a count first).
    /// </summary>
    static void WriteGateSides(BinaryWriter w, GateSide[]? sides)
    {
        w.Write(sides?.Length ?? 0);
        foreach (var side in sides ?? [])
        {
            w.Write(side.Building);
            WriteVector(w, side.First);
            WriteVector(w, side.Second);
        }
    }

    /// <summary>
    /// Writes the interior buildings' code points (a count first).
    /// </summary>
    static void WriteCodePoints(BinaryWriter w, BuildingCodePoint[]? points)
    {
        w.Write(points?.Length ?? 0);
        foreach (var point in points ?? [])
        {
            w.Write(point.Building);
            WriteVector(w, point.At);
        }
    }

    /// <summary>
    /// Writes the measured portal widths (a count first).
    /// </summary>
    static void WritePortalWidths(BinaryWriter w, NavPortalWidths? widths)
    {
        w.Write(widths?.Entries.Length ?? 0);
        foreach (var e in widths?.Entries ?? [])
        {
            w.Write(e.A.X);
            w.Write(e.A.Y);
            w.Write(e.B.X);
            w.Write(e.B.Y);
            w.Write(e.Width);
        }
    }

    /// <summary>
    /// Writes the openings on building floors (a count first), in order, so equal meshes make equal files.
    /// </summary>
    static void WriteFloorRows(BinaryWriter w, HashSet<(int Polygon, int Edge)>? rows)
    {
        w.Write(rows?.Count ?? 0);
        foreach (var (polygon, edge) in (rows ?? []).Order())
        {
            w.Write(polygon);
            w.Write(edge);
        }
    }

    /// <summary>
    /// Writes three floats.
    /// </summary>
    static void WriteVector(BinaryWriter w, Vector3 v)
    {
        w.Write(v.X);
        w.Write(v.Y);
        w.Write(v.Z);
    }

    /// <summary>
    /// Writes the per-polygon heights (<see cref="ReadHeights"/>): a presence flag, the zone's sample count, then an entry per polygon.
    /// </summary>
    static void WriteHeights(BinaryWriter w, HeightGrid?[]? heights)
    {
        w.Write(heights is not null);
        if (heights is null) return;

        w.Write(HeightGrid.SampleCount(heights));
        foreach (var grid in heights)
            WriteGrid(w, grid);
    }

    /// <summary>
    /// Writes one polygon's height entry: its kind, and for a grid its box, step, size, lowest height, height per code step and codes.
    /// </summary>
    static void WriteGrid(BinaryWriter w, HeightGrid? grid)
    {
        var kind = grid is null ? HeightKind.None
            : grid == HeightGrid.OnTerrain ? HeightKind.OnTerrain
            : grid == HeightGrid.OnTerrainTriangles ? HeightKind.OnTerrainTriangles
            : HeightKind.Grid;
        w.Write((byte)kind);
        if (kind != HeightKind.Grid) return;

        var codes = grid!.Codes(out float low, out float scale);
        w.Write(grid.X0);
        w.Write(grid.Z0);
        w.Write(grid.Step);
        w.Write((ushort)grid.Columns);
        w.Write((ushort)grid.Rows);
        w.Write(low);
        w.Write(scale);
        foreach (ushort code in codes)
            w.Write(code);
    }
}
