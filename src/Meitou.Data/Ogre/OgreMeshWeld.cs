using System.Numerics;
using System.Runtime.InteropServices;

namespace Meitou.Data.Ogre;

/// <summary>
/// Welds a mesh's vertices that differ only in their tangent frame: the base game's meshes carry per-face tangents, so most corners are stored once
/// per triangle (docs/formats/ogre-mesh.md, "Vertex sharing"). Vertices with the same bytes in every other element, the same bone assignments, the
/// same pose offsets and the same handedness become one, whose tangent (and binormal) is the normalized sum of theirs. The submesh's indices, its
/// generated LOD levels, bone assignments and poses are renumbered to match. Not lossless: the tangents change by a few degrees on average.
/// </summary>
public static class OgreMeshWeld
{
    /// <summary>
    /// Welds every submesh with vertices of its own in place; returns the number of vertices removed. A mesh with shared vertices is left as it is.
    /// </summary>
    public static int Apply(OgreMesh mesh)
    {
        if (mesh.SharedVertexData is not null) return 0;
        int removed = 0;
        for (int s = 0; s < mesh.SubMeshes.Count; s++)
            if (mesh.SubMeshes[s] is { UseSharedVertices: false, VertexData: { VertexCount: > 1 } data } sub)
                removed += new SubMeshWeld(mesh, s, sub, data).Run();
        return removed;
    }

    /// <summary>
    /// Bounded shared pool of <see cref="WeldScratch"/> workspaces so <see cref="ThreadPool"/> churn never reallocates per-thread LOH buffers.
    /// </summary>
    static readonly WeldScratch?[] ScratchPool = new WeldScratch?[Math.Max(Environment.ProcessorCount * 2, 16)];

    /// <summary>
    /// Rents a reusable <see cref="WeldScratch"/> workspace from <see cref="ScratchPool"/> or creates one when all slots are busy.
    /// </summary>
    static WeldScratch RentScratch()
    {
        var slots = ScratchPool;
        int start = Environment.CurrentManagedThreadId % slots.Length;
        for (int i = 0; i < slots.Length; i++)
        {
            int idx = (start + i) % slots.Length;
            if (slots[idx] is not null && Interlocked.Exchange(ref slots[idx], null) is { } s) return s;
        }
        return new WeldScratch();
    }

    /// <summary>
    /// Returns a <see cref="WeldScratch"/> workspace to <see cref="ScratchPool"/> if a free slot is available.
    /// </summary>
    static void ReturnScratch(WeldScratch scratch)
    {
        var slots = ScratchPool;
        int start = Environment.CurrentManagedThreadId % slots.Length;
        for (int i = 0; i < slots.Length; i++)
        {
            int idx = (start + i) % slots.Length;
            if (slots[idx] is null && Interlocked.CompareExchange(ref slots[idx], scratch, null) is null) return;
        }
    }

    /// <summary>
    /// 1 when the frame is left-handed (a Float4 tangent's w below 0, or the binormal against cross(normal, tangent)), else 0.
    /// </summary>
    static byte Handedness(int v, Column? normal, Column? tangent, Column? binormal, bool tangentW)
    {
        if (tangent is not { } t) return 0;
        if (tangentW) return t.Float(v, 3) < 0 ? (byte)1 : (byte)0;
        if (binormal is not { } b || normal is not { } n) return 0;
        return Vector3.Dot(Vector3.Cross(n.Vector(v), t.Vector(v)), b.Vector(v)) < 0 ? (byte)1 : (byte)0;
    }

    /// <summary>
    /// Maximum vertex count retained per pooled <see cref="WeldScratch"/> instance.
    /// </summary>
    sealed class WeldScratch
    {
        /// <summary>
        /// Maximum vertex count retained per slot in <see cref="ScratchPool"/>.
        /// </summary>
        public const int MaxRetainedVertices = 262_144;

        /// <summary>
        /// Reusable hash bucket array.
        /// </summary>
        public int[] Buckets = [];

        /// <summary>
        /// Reusable bucket chain array.
        /// </summary>
        public int[] Next = [];

        /// <summary>
        /// Reusable arena byte offsets per group.
        /// </summary>
        public int[] KeyOffsets = [];

        /// <summary>
        /// Reusable arena key lengths per group.
        /// </summary>
        public int[] KeyLengths = [];

        /// <summary>
        /// Reusable key hashes per group.
        /// </summary>
        public int[] KeyHashes = [];

        /// <summary>
        /// Reusable bone-assignment prefix sums per vertex.
        /// </summary>
        public int[] BoneStart = [];

        /// <summary>
        /// Reusable single-vertex key buffer.
        /// </summary>
        public byte[] Key = new byte[256];

        /// <summary>
        /// Reusable vertex-to-group remap array.
        /// </summary>
        public uint[] Remap = [];

        /// <summary>
        /// Reusable filtered and sorted bone assignments array.
        /// </summary>
        public OgreBoneAssignment[] Assignments = [];

        /// <summary>
        /// Reusable tangent vector sums per group.
        /// </summary>
        public Vector3[] TangentSums = [];

        /// <summary>
        /// Reusable binormal vector sums per group.
        /// </summary>
        public Vector3[] BinormalSums = [];

        /// <summary>
        /// Reusable ordered source buffers list.
        /// </summary>
        public readonly List<KeyValuePair<ushort, OgreVertexBuffer>> Sources = [];

        /// <summary>
        /// Reusable poses list for the active submesh.
        /// </summary>
        public readonly List<OgrePose> Poses = [];

        /// <summary>
        /// Reusable first-vertex-per-group index buffer.
        /// </summary>
        public int[] First = [];

        /// <summary>
        /// Reusable vertex-to-pose-offsets lookup.
        /// </summary>
        public readonly Dictionary<uint, List<(int Pose, OgrePoseVertex Vertex)>> PoseEntries = [];

        /// <summary>
        /// Pool of pose entry lists returned on reset.
        /// </summary>
        public readonly Stack<List<(int Pose, OgrePoseVertex Vertex)>> PoseListPool = new();

        /// <summary>
        /// Reusable set of index arrays already remapped in place for shared LOD levels.
        /// </summary>
        public readonly HashSet<uint[]> DoneIndices = new(ReferenceEqualityComparer.Instance);

        /// <summary>
        /// Ensures <paramref name="array"/> has at least <paramref name="length"/> elements, doubling to avoid repeated stepwise reallocations on
        /// worker threads, and retains reasonable capacities on this scratch instance.
        /// </summary>
        public static T[] Ensure<T>(ref T[] array, int length, int maxRetained = MaxRetainedVertices)
        {
            if (array.Length >= length) return array;

            int cap = Math.Max(length, array.Length == 0 ? 16384 : array.Length * 2);
            var next = new T[cap];
            if (cap <= maxRetained) array = next;
            return next;
        }

        /// <summary>
        /// Clears all per-run lists and dictionaries, pooling pose lists back without retaining stale references.
        /// </summary>
        public void Reset()
        {
            Sources.Clear();
            Poses.Clear();
            DoneIndices.Clear();
            if (PoseEntries.Count > 0)
            {
                foreach (var list in PoseEntries.Values)
                {
                    list.Clear();
                    if (PoseListPool.Count < 4096) PoseListPool.Push(list);
                }
                PoseEntries.Clear();
            }
        }
    }

    /// <summary>
    /// Orders bone assignments by vertex, then bone, then weight without allocating closures.
    /// </summary>
    static readonly Comparer<OgreBoneAssignment> AssignmentComparer = Comparer<OgreBoneAssignment>.Create(static (a, b) =>
        a.VertexIndex != b.VertexIndex ? a.VertexIndex.CompareTo(b.VertexIndex)
        : a.BoneIndex != b.BoneIndex ? a.BoneIndex.CompareTo(b.BoneIndex)
        : a.Weight.CompareTo(b.Weight));

    /// <summary>
    /// Accumulates the sum of normalized vectors of <paramref name="column"/> into <paramref name="sums"/> by <paramref name="remap"/> group.
    /// </summary>
    static void Sums(Column column, ReadOnlySpan<uint> remap, Span<Vector3> sums)
    {
        sums.Clear();
        for (int v = 0; v < remap.Length; v++)
        {
            var d = column.Vector(v);
            if (d.LengthSquared() > 1e-12f) sums[(int)remap[v]] += Vector3.Normalize(d);
        }
    }

    /// <summary>
    /// Writes each group's normalized sum into its packed vertex, unless the sum is near zero.
    /// </summary>
    static void Write(byte[] packed, int stride, OgreVertexElement element, ReadOnlySpan<Vector3> sums)
    {
        for (int g = 0; g < sums.Length; g++)
        {
            if (sums[g].LengthSquared() < 1e-8f) continue;   // opposite members cancelled: keep the first's
            var d = Vector3.Normalize(sums[g]);
            var at = packed.AsSpan(g * stride + element.Offset);
            BitConverter.TryWriteBytes(at, d.X);
            BitConverter.TryWriteBytes(at[4..], d.Y);
            BitConverter.TryWriteBytes(at[8..], d.Z);
        }
    }

    /// <summary>
    /// One float element's place in its buffer, looked up once.
    /// </summary>
    readonly record struct Column(byte[] Data, int Stride, int Offset)
    {
        /// <summary>
        /// The column of element <paramref name="e"/> in <paramref name="data"/>; null when the element is absent.
        /// </summary>
        public static Column? Of(OgreVertexData data, OgreVertexElement? e) =>
            e is null ? null : new Column(data.Buffers[e.Source].Data, data.Buffers[e.Source].VertexSize, e.Offset);
        /// <summary>
        /// Float <paramref name="component"/> of the element at vertex <paramref name="v"/>.
        /// </summary>
        public float Float(int v, int component) => BitConverter.ToSingle(Data, v * Stride + Offset + component * 4);
        /// <summary>
        /// The element at vertex <paramref name="v"/> as three floats.
        /// </summary>
        public Vector3 Vector(int v) => MemoryMarshal.Read<Vector3>(Data.AsSpan(v * Stride + Offset, 12));
    }

    /// <summary>
    /// Renumbers every index in <paramref name="indices"/> below <paramref name="remap"/>'s length in place.
    /// </summary>
    static void RemapInPlace(uint[] indices, ReadOnlySpan<uint> remap)
    {
        for (int i = 0; i < indices.Length; i++)
            if (indices[i] < (uint)remap.Length) indices[i] = remap[(int)indices[i]];
    }

    /// <summary>
    /// The weld of one submesh: its vertices grouped by key, then its buffers, indices, LOD levels, bone assignments and poses rewritten.
    /// </summary>
    sealed class SubMeshWeld
    {
        /// <summary>
        /// The mesh.
        /// </summary>
        readonly OgreMesh _mesh;

        /// <summary>
        /// The submesh's index in the mesh.
        /// </summary>
        readonly int _s;

        /// <summary>
        /// The submesh.
        /// </summary>
        readonly OgreSubMesh _sub;

        /// <summary>
        /// The submesh's own vertex data.
        /// </summary>
        readonly OgreVertexData _data;

        /// <summary>
        /// Reusable workspace for the active <see cref="Run"/>; rented and returned in <see cref="Run"/>.
        /// </summary>
        WeldScratch _scratch = null!;

        /// <summary>
        /// The tangent frame's elements (null: not in the mesh).
        /// </summary>
        OgreVertexElement? _tangent, _binormal, _normal;

        /// <summary>
        /// The vertex count before the weld.
        /// </summary>
        int _n;

        /// <summary>
        /// Active bone-assignment count for vertices below <see cref="_n"/>.
        /// </summary>
        int _assignmentCount;

        /// <summary>
        /// The bytes of <see cref="WeldScratch.Key"/> in use.
        /// </summary>
        int _length;

        /// <summary>
        /// The tangent and binormal columns, read again for the welded frame.
        /// </summary>
        Column? _tangents0, _binormals0;

        /// <summary>
        /// Each vertex's group for the current run (first <see cref="_n"/> entries).
        /// </summary>
        uint[] _remap = [];

        /// <summary>
        /// First vertex index kept for each group (<c>0.._firstCount - 1</c>).
        /// </summary>
        int[] _first = [];

        /// <summary>
        /// Number of welded vertex groups produced by <see cref="GroupVertices"/>.
        /// </summary>
        int _firstCount;

        /// <summary>
        /// Filtered and sorted bone assignments for the current run.
        /// </summary>
        OgreBoneAssignment[] _assignments = [];

        /// <summary>
        /// Prefix sums into <see cref="_assignments"/> for vertices <c>0.._n</c>.
        /// </summary>
        int[] _boneStart = [];

        /// <summary>
        /// The weld of submesh <paramref name="s"/> of <paramref name="mesh"/>.
        /// </summary>
        public SubMeshWeld(OgreMesh mesh, int s, OgreSubMesh sub, OgreVertexData data)
        {
            _mesh = mesh;
            _s = s;
            _sub = sub;
            _data = data;
        }

        /// <summary>
        /// Welds the submesh; returns the number of vertices removed (0: left as it is).
        /// </summary>
        public int Run()
        {
            _scratch = RentScratch();
            _scratch.Reset();
            try
            {
                if (!ReadFrame()) return 0;
                if (!ReadSources()) return 0;

                SortAssignments();
                CollectPoses();

                GroupVertices();
                int count = _firstCount;
                if (count == _n) return 0;

                Repack(count);
                RemapIndices();
                CompactAssignments();
                CompactPoses();
                return _n - count;
            }
            finally
            {
                _scratch.Reset();
                ReturnScratch(_scratch);
                _scratch = null!;
            }
        }

        /// <summary>
        /// Finds the tangent frame's elements; false when one is of a type the weld does not handle.
        /// </summary>
        bool ReadFrame()
        {
            _tangent = _data.Find(OgreVertexSemantic.Tangent);
            _binormal = _data.Find(OgreVertexSemantic.Binormal);
            _normal = _data.Find(OgreVertexSemantic.Normal);
            if (_tangent is not null && _tangent.Type is not (OgreVertexElementType.Float3 or OgreVertexElementType.Float4))
                return false;
            if (_binormal is not null && _binormal.Type != OgreVertexElementType.Float3) return false;
            if (_normal is not null && _normal.Type != OgreVertexElementType.Float3) return false;
            return true;
        }

        /// <summary>
        /// Takes the vertex count and the buffers; false when a buffer is shorter than the count says.
        /// </summary>
        bool ReadSources()
        {
            _n = (int)_data.VertexCount;
            var sources = _scratch.Sources;
            sources.Clear();
            foreach (var pair in _data.Buffers)
            {
                if (pair.Value.Data.Length < _n * pair.Value.VertexSize) return false;
                sources.Add(pair);
            }

            // Insertion-sort buffers by source index (usually 1-3 buffers).
            for (int i = 1; i < sources.Count; i++)
            {
                var item = sources[i];
                int j = i - 1;
                while (j >= 0 && sources[j].Key > item.Key)
                {
                    sources[j + 1] = sources[j];
                    j--;
                }
                sources[j + 1] = item;
            }
            return true;
        }

        /// <summary>
        /// Sorts the submesh's bone assignments and finds each vertex's range of them.
        /// </summary>
        void SortAssignments()
        {
            // Each vertex's bone assignments in a fixed order: one sort, then its range by a running count.
            var src = _sub.BoneAssignments;
            _assignments = WeldScratch.Ensure(ref _scratch.Assignments, src.Count);
            int count = 0;
            for (int i = 0; i < src.Count; i++)
            {
                var a = src[i];
                if (a.VertexIndex < _n) _assignments[count++] = a;
            }

            _assignmentCount = count;
            if (count > 1) Array.Sort(_assignments, 0, count, AssignmentComparer);

            _boneStart = WeldScratch.Ensure(ref _scratch.BoneStart, _n + 1, WeldScratch.MaxRetainedVertices + 1);
            Array.Clear(_boneStart, 0, _n + 1);
            for (int i = 0; i < count; i++) _boneStart[_assignments[i].VertexIndex + 1]++;
            for (int v = 0; v < _n; v++) _boneStart[v + 1] += _boneStart[v];
        }

        /// <summary>
        /// The poses that target the submesh and each vertex's offsets in them, by pose.
        /// </summary>
        void CollectPoses()
        {
            var poses = _scratch.Poses;
            int target = _s + 1;
            for (int i = 0; i < _mesh.Poses.Count; i++)
            {
                var pose = _mesh.Poses[i];
                if (pose.Target == target) poses.Add(pose);
            }

            var entries = _scratch.PoseEntries;
            var pool = _scratch.PoseListPool;
            for (int p = 0; p < poses.Count; p++)
            {
                var verts = poses[p].Vertices;
                for (int i = 0; i < verts.Count; i++)
                {
                    var v = verts[i];
                    if (!entries.TryGetValue(v.Index, out var list))
                    {
                        list = pool.Count > 0 ? pool.Pop() : [];
                        entries[v.Index] = list;
                    }
                    list.Add((p, v));
                }
            }
        }

        /// <summary>
        /// Groups the vertices by key: <see cref="_remap"/> gets each vertex's group, <see cref="WeldScratch.First"/> each group's first vertex.
        /// </summary>
        void GroupVertices()
        {
            // The key: every buffer's bytes with the tangent frame's zeroed, the handedness, the bone assignments and the pose offsets.
            // Stored in pooled workspace arrays and a BoundedBytePool arena so ThreadPool/worker threads allocate zero LOH buffers.
            int bucketCount = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(_n * 2, 16));
            int bucketMask = bucketCount - 1;
            int[] buckets = WeldScratch.Ensure(ref _scratch.Buckets, bucketCount, WeldScratch.MaxRetainedVertices * 2);
            Array.Fill(buckets, -1, 0, bucketCount);
            int[] next = WeldScratch.Ensure(ref _scratch.Next, _n);
            int[] keyOffsets = WeldScratch.Ensure(ref _scratch.KeyOffsets, _n);
            int[] keyLengths = WeldScratch.Ensure(ref _scratch.KeyLengths, _n);
            int[] keyHashes = WeldScratch.Ensure(ref _scratch.KeyHashes, _n);
            byte[] arena = BoundedBytePool.Streaming.Rent(Math.Max(_n * 96, 65536));
            int arenaPos = 0;

            try
            {
                _remap = WeldScratch.Ensure(ref _scratch.Remap, _n);
                _first = WeldScratch.Ensure(ref _scratch.First, _n);
                int firstCount = 0;
                _length = 0;
                Span<byte> scratch = stackalloc byte[4];
                Column? normals = Column.Of(_data, _normal);
                _tangents0 = Column.Of(_data, _tangent);
                _binormals0 = Column.Of(_data, _binormal);
                for (int v = 0; v < _n; v++)
                {
                    var k = Key(v, normals, scratch);
                    int hash = HashKey(k);
                    int b = hash & bucketMask;
                    int found = -1;
                    for (int g = buckets[b]; g >= 0; g = next[g])
                    {
                        if (keyHashes[g] == hash && keyLengths[g] == k.Length && arena.AsSpan(keyOffsets[g], k.Length).SequenceEqual(k))
                        {
                            found = g;
                            break;
                        }
                    }

                    if (found < 0)
                    {
                        found = firstCount++;
                        _first[found] = v;
                        if (arenaPos + k.Length > arena.Length)
                        {
                            int nextSize = Math.Max(arena.Length * 2, arenaPos + k.Length);
                            byte[] grown = BoundedBytePool.Streaming.Rent(nextSize);
                            arena.AsSpan(0, arenaPos).CopyTo(grown);
                            BoundedBytePool.Streaming.Return(arena);
                            arena = grown;
                        }
                        k.CopyTo(arena.AsSpan(arenaPos));
                        keyOffsets[found] = arenaPos;
                        keyLengths[found] = k.Length;
                        keyHashes[found] = hash;
                        arenaPos += k.Length;
                        next[found] = buckets[b];
                        buckets[b] = found;
                    }
                    _remap[v] = (uint)found;
                }
                _firstCount = firstCount;
            }
            finally
            {
                BoundedBytePool.Streaming.Return(arena);
            }
        }

        /// <summary>
        /// The hash of a vertex key span, mixed eight bytes at a time.
        /// </summary>
        static int HashKey(ReadOnlySpan<byte> k)
        {
            ulong h = 14695981039346656037UL ^ (ulong)k.Length;
            var words = MemoryMarshal.Cast<byte, ulong>(k);
            foreach (var w in words) h = BitOperations.RotateLeft(h ^ w, 29) * 0x9E3779B97F4A7C15UL;
            for (int i = words.Length * 8; i < k.Length; i++) h = (h ^ k[i]) * 0x100000001B3UL;
            return (int)(h ^ (h >> 32));
        }

        /// <summary>
        /// Vertex <paramref name="v"/>'s key (valid until the next one is built).
        /// </summary>
        ReadOnlySpan<byte> Key(int v, Column? normals, Span<byte> scratch)
        {
            _length = 0;
            var sources = _scratch.Sources;
            for (int s = 0; s < sources.Count; s++)
            {
                var (source, buffer) = sources[s];
                int start = _length;
                Put(buffer.Data.AsSpan(v * buffer.VertexSize, buffer.VertexSize));
                if (_tangent?.Source == source) _scratch.Key.AsSpan(start + _tangent.Offset, _tangent.Type.Size()).Clear();
                if (_binormal?.Source == source) _scratch.Key.AsSpan(start + _binormal.Offset, _binormal.Type.Size()).Clear();
            }
            scratch[0] = Handedness(v, normals, _tangents0, _binormals0, _tangent?.Type == OgreVertexElementType.Float4);
            Put(scratch[..1]);
            PutBones(v, scratch);
            PutPoses(v, scratch);
            return _scratch.Key.AsSpan(0, _length);
        }

        /// <summary>
        /// Adds vertex <paramref name="v"/>'s bone assignments to the key.
        /// </summary>
        void PutBones(int v, Span<byte> scratch)
        {
            for (int b = _boneStart[v]; b < _boneStart[v + 1]; b++)
            {
                BitConverter.TryWriteBytes(scratch, _assignments[b].BoneIndex);
                Put(scratch[..2]);
                BitConverter.TryWriteBytes(scratch, _assignments[b].Weight);
                Put(scratch);
            }
        }

        /// <summary>
        /// Adds vertex <paramref name="v"/>'s pose offsets to the key.
        /// </summary>
        void PutPoses(int v, Span<byte> scratch)
        {
            if (_scratch.PoseEntries.TryGetValue((uint)v, out var moves))
                foreach (var (p, m) in moves)
                {
                    BitConverter.TryWriteBytes(scratch, p);
                    Put(scratch);
                    var offset = m.Offset;
                    var turn = m.Normal;
                    Put(MemoryMarshal.AsBytes(new ReadOnlySpan<Vector3>(ref offset)));
                    Put(MemoryMarshal.AsBytes(new ReadOnlySpan<Vector3>(ref turn)));
                }
        }

        /// <summary>
        /// Appends <paramref name="bytes"/> to the key, growing it when needed.
        /// </summary>
        void Put(ReadOnlySpan<byte> bytes)
        {
            if (_length + bytes.Length > _scratch.Key.Length)
                Array.Resize(ref _scratch.Key, Math.Max(_scratch.Key.Length * 2, _length + bytes.Length));
            bytes.CopyTo(_scratch.Key.AsSpan(_length));
            _length += bytes.Length;
        }

        /// <summary>
        /// The buffers cut to one vertex per group, with the welded tangent frame.
        /// </summary>
        void Repack(int count)
        {
            // The welded tangent frame: the normalized sum of the members' (each normalized), on the first member's bytes.
            var remap = _remap.AsSpan(0, _n);
            Span<Vector3> tangents = default;
            Span<Vector3> binormals = default;
            if (_tangents0 is { } tc)
            {
                tangents = WeldScratch.Ensure(ref _scratch.TangentSums, count).AsSpan(0, count);
                Sums(tc, remap, tangents);
            }
            if (_binormals0 is { } bc)
            {
                binormals = WeldScratch.Ensure(ref _scratch.BinormalSums, count).AsSpan(0, count);
                Sums(bc, remap, binormals);
            }

            var sources = _scratch.Sources;
            var first = _first;
            for (int s = 0; s < sources.Count; s++)
            {
                var (source, buffer) = sources[s];
                var packed = _mesh.RentVertexBuffer(count * buffer.VertexSize);
                for (int g = 0; g < count; g++)
                    buffer.Data.AsSpan(first[g] * buffer.VertexSize, buffer.VertexSize).CopyTo(packed.AsSpan(g * buffer.VertexSize));
                if (_tangent?.Source == source) Write(packed, buffer.VertexSize, _tangent, tangents);
                if (_binormal?.Source == source) Write(packed, buffer.VertexSize, _binormal, binormals);
                _data.Buffers[source] = new OgreVertexBuffer(buffer.VertexSize, packed);
                _mesh.ReturnVertexBuffer(buffer.Data);
            }
            _data.VertexCount = (uint)count;
        }

        /// <summary>
        /// The submesh's indices and its generated LOD levels' renumbered in place (each shared array remapped once).
        /// </summary>
        void RemapIndices()
        {
            var remap = _remap.AsSpan(0, _n);
            var done = _scratch.DoneIndices;
            done.Clear();
            if (done.Add(_sub.Indices.Indices)) RemapInPlace(_sub.Indices.Indices, remap);

            if (_mesh.Lod is { } lod)
            {
                foreach (var level in lod.Levels)
                    if (_s < level.Faces.Count && level.Faces[_s].Buffer is { } buffer && done.Add(buffer.Indices))
                        RemapInPlace(buffer.Indices, remap);
            }
        }

        /// <summary>
        /// The bone assignments of each group's first vertex, renumbered; the others' dropped.
        /// </summary>
        void CompactAssignments()
        {
            int w = 0;
            var weights = _sub.BoneAssignments;
            for (int i = 0; i < weights.Count; i++)
                if (Kept(weights[i].VertexIndex))
                    weights[w++] = weights[i] with { VertexIndex = _remap[weights[i].VertexIndex] };
            weights.RemoveRange(w, weights.Count - w);
        }

        /// <summary>
        /// The pose offsets of each group's first vertex, renumbered; the others' dropped.
        /// </summary>
        void CompactPoses()
        {
            var poses = _scratch.Poses;
            for (int p = 0; p < poses.Count; p++)
            {
                var pose = poses[p];
                int w = 0;
                var moves = pose.Vertices;
                for (int i = 0; i < moves.Count; i++)
                    if (Kept(moves[i].Index)) moves[w++] = moves[i] with { Index = _remap[moves[i].Index] };
                moves.RemoveRange(w, moves.Count - w);
            }
        }

        /// <summary>
        /// Whether vertex <paramref name="v"/> is its group's first (the one kept).
        /// </summary>
        bool Kept(uint v) => v < _n && _first[(int)_remap[v]] == v;
    }
}