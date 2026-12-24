using System.Collections.Concurrent;
using System.Numerics;
using System.Runtime.CompilerServices;
using Meitou.Content;
using Meitou.Data.Ogre;
using Meitou.Data.Physics;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// One shape of a collision file, triangulated once in Kenshi's Y-up axes (the exporter-to-Ogre map applied, the shape's pose applied).
/// </summary>
internal sealed class PreparedShape(CollisionShapeKind kind, Vector3[] vertices, int[] indices, bool isConvex)
{
    /// <summary>
    /// The shape type the triangles come from (box, capsule, convex hull, triangle mesh).
    /// </summary>
    public CollisionShapeKind Kind { get; } = kind;

    /// <summary>
    /// The vertices in Kenshi's Y-up world axes, the shape's pose applied.
    /// </summary>
    public Vector3[] Vertices { get; } = vertices;

    /// <summary>
    /// Three indices per triangle, outward-facing.
    /// </summary>
    public int[] Indices { get; } = indices;

    /// <summary>
    /// True for boxes, capsule prisms and convex hulls (a closed convex solid: the navmesh can cut a prism around it).
    /// </summary>
    public bool IsConvex { get; } = isConvex;

    /// <summary>
    /// A triangle mesh in which every connected shell encloses a volume and has been turned outward.
    /// </summary>
    public bool IsClosedMesh { get; init; }
}

/// <summary>
/// A collision file ready for placement: the triangles of every shape that gives any, and its first box's frame (what a door leaf slides along).
/// </summary>
internal sealed class PreparedCollision(PreparedShape[] shapes, Meitou.Data.World.DoorFrame door)
{
    /// <summary>
    /// The prepared shapes that gave triangles, in file order.
    /// </summary>
    public PreparedShape[] Shapes { get; } = shapes;

    /// <summary>
    /// The frame of the file's first box: what a door leaf slides along.
    /// </summary>
    public Meitou.Data.World.DoorFrame Door { get; } = door;
}

/// <summary>
/// Loads and triangulates collision files by record path, once each; safe from several threads.
/// </summary>
internal sealed class CollisionCache(GameInstall install)
{
    /// <summary>
    /// Shared cache per <see cref="OgreScriptResources"/> index (<see cref="GameResources.For"/> creates a new index whenever <c>mods.cfg</c> or the
    /// active load order changes), so navmesh building, ragdoll geometry and building footprints share one collision cache without serving stale mod
    /// assets across load-order changes.
    /// </summary>
    static readonly ConditionalWeakTable<OgreScriptResources, CollisionCache> ByResources = [];

    /// <summary>
    /// Fallback shared cache per <see cref="GameInstall"/> for test installs without <c>resources.cfg</c>.
    /// </summary>
    static readonly ConditionalWeakTable<GameInstall, CollisionCache> ByInstall = [];

    /// <summary>
    /// Shared thread-safe collision cache for <paramref name="install"/> and its current resource load order.
    /// </summary>
    public static CollisionCache For(GameInstall install)
    {
        if (File.Exists(Path.Combine(install.Root, "resources.cfg")))
            return ByResources.GetValue(GameResources.For(install), _ => new CollisionCache(install));

        return ByInstall.GetValue(install, static i => new CollisionCache(i));
    }
    /// <summary>
    /// The prepared files by record path (case-insensitive); null for a path with no readable file.
    /// </summary>
    readonly ConcurrentDictionary<string, PreparedCollision?> _files = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>
    /// Lookups that found no file or an unreadable one; read through <see cref="Missing"/>.
    /// </summary>
    int _missing;

    /// <summary>
    /// Number of lookups that found no file (or an unreadable one).
    /// </summary>
    public int Missing => _missing;

    /// <summary>
    /// The prepared file, or null when the record's path is empty, the file is not in the install, or it cannot be read.
    /// </summary>
    public PreparedCollision? Get(string recordPath)
    {
        if (string.IsNullOrWhiteSpace(recordPath)) return null;

        return _files.GetOrAdd(recordPath, Load);
    }

    /// <summary>
    /// Resolves <paramref name="recordPath"/> in the install, reads it and triangulates every shape (closed triangle meshes turned outward); null,
    /// counted in <see cref="Missing"/>, when it is not found or cannot be read.
    /// </summary>
    PreparedCollision? Load(string recordPath)
    {
        var path = CollisionPaths.ResolveCollision(install, recordPath);
        if (path is null)
        {
            Interlocked.Increment(ref _missing);
            return null;
        }

        CollisionFile file;
        try
        {
            file = CollisionFile.ReadFile(path);
        }
        catch (Exception e) when (e is InvalidDataException or IOException or System.Xml.XmlException or FormatException)
        {
            Interlocked.Increment(ref _missing);
            return null;
        }

        var shapes = new List<PreparedShape>();
        foreach (var s in file.Shapes)
        {
            var v = new List<Vector3>();
            var i = new List<int>();
            CollisionTriangulator.Triangulate(s, v, i);
            if (i.Count == 0) continue;

            var world = v.Select(CollisionTriangulator.ToWorldAxes).ToArray();
            var indices = i.ToArray();
            bool convex = s.Kind is CollisionShapeKind.Box or CollisionShapeKind.Capsule or CollisionShapeKind.Convex;
            bool closedMesh = s.Kind == CollisionShapeKind.TriangleMesh && FixClosedWinding(world, indices) != Winding.Open;

            shapes.Add(new PreparedShape(s.Kind, world, indices, convex) { IsClosedMesh = closedMesh });
        }

        return new PreparedCollision([.. shapes], Data.World.DoorFrame.Of(file));
    }

    /// <summary>
    /// What <see cref="FixClosedWinding"/> found.
    /// </summary>
    internal enum Winding
    {
        /// <summary>
        /// The mesh has an open or degenerate component; kept as stored.
        /// </summary>
        Open,
        /// <summary>
        /// All shells enclose positive signed volume; kept.
        /// </summary>
        Outward,
        /// <summary>
        /// One or more closed shells were inside out and have been flipped.
        /// </summary>
        Flipped
    }

    /// <summary>
    /// Turn closed shells outward. A two-sided sheet has paired edges too, and a separate rock can give the whole mesh positive volume.
    /// Check each shell before changing any faces (docs/game/pathfinding.md, "Foliage meshes").
    /// </summary>
    internal static Winding FixClosedWinding(Vector3[] v, int[] idx)
    {
        if (idx.Length == 0) return Winding.Open;

        var edges = new Dictionary<(int, int), int>(idx.Length);
        for (int t = 0; t < idx.Length; t += 3)
        {
            for (int k = 0; k < 3; k++)
            {
                var (a, b) = Edge(idx, t, k);
                if (a == b || !edges.TryAdd((a, b), t)) return Winding.Open;
            }
        }

        var seen = new bool[idx.Length / 3];
        var shell = new List<int>();
        var flip = new List<int>();
        for (int t = 0; t < idx.Length; t += 3)
        {
            if (seen[t / 3]) continue;
            if (!CollectShell(t, idx, edges, seen, shell)) return Winding.Open;

            double volume = SignedVolume(v, idx, shell);
            if (volume == 0) return Winding.Open;
            if (volume < 0) flip.AddRange(shell);
        }

        if (flip.Count == 0) return Winding.Outward;

        foreach (int t in flip)
            (idx[t + 1], idx[t + 2]) = (idx[t + 2], idx[t + 1]);

        return Winding.Flipped;
    }

    /// <summary>
    /// The directed edge starting at corner <paramref name="k"/> of the triangle at index offset <paramref name="t"/>.
    /// </summary>
    static (int, int) Edge(int[] idx, int t, int k) => (idx[t + k], idx[t + (k + 1) % 3]);

    /// <summary>
    /// Follow each edge to the face with its reverse. A missing neighbour leaves the shell open.
    /// </summary>
    static bool CollectShell(int start, int[] idx, Dictionary<(int, int), int> edges, bool[] seen, List<int> shell)
    {
        shell.Clear();
        shell.Add(start);
        seen[start / 3] = true;

        for (int i = 0; i < shell.Count; i++)
        {
            int t = shell[i];
            for (int k = 0; k < 3; k++)
            {
                var (a, b) = Edge(idx, t, k);
                if (!edges.TryGetValue((b, a), out int other)) return false;
                if (seen[other / 3]) continue;

                seen[other / 3] = true;
                shell.Add(other);
            }
        }

        return true;
    }

    /// <summary>
    /// Six times the shell's signed volume about one of its vertices, in double to keep distant meshes stable. Treat roundoff relative to the
    /// products of the three vector lengths as zero, so the cutoff scales with the mesh.
    /// </summary>
    static double SignedVolume(Vector3[] v, int[] idx, List<int> shell)
    {
        const double relativeTolerance = 1e-12;
        static Vector3d Offset(Vector3 p, Vector3 origin) => new((double)p.X - origin.X, (double)p.Y - origin.Y, (double)p.Z - origin.Z);

        var origin = v[idx[shell[0]]];
        double volume = 0, scale = 0;
        foreach (int t in shell)
        {
            var a = v[idx[t]];
            var p = Offset(a, origin);
            var ab = Offset(v[idx[t + 1]], a);
            var ac = Offset(v[idx[t + 2]], a);
            var normal = Vector3d.Cross(ab, ac);
            if (normal == default) return 0;

            volume += Vector3d.Dot(p, normal);
            scale += Math.Sqrt(Vector3d.Dot(p, p) * Vector3d.Dot(ab, ab) * Vector3d.Dot(ac, ac));
        }

        return double.IsFinite(volume) && Math.Abs(volume) > relativeTolerance * scale ? volume : 0;
    }
}
