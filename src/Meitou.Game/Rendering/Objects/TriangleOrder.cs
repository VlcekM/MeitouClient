using System.Buffers;

namespace Meitou.Game.Rendering.Objects;

/// <summary>
/// Orders a mesh level's triangles so the GPU runs fewer vertices. A GPU runs the vertex program over batches of triangles as the index list has them
/// and shares a vertex only within its batch, so a list that jumps about the mesh runs its vertices several times over. Each batch is grown here from
/// the triangles at the vertices it already holds. The triangles and the order of their corners stay as they are, so the picture does too.
/// </summary>
internal static class TriangleOrder
{
    /// <summary>
    /// The vertices and indices a batch is grown to: NVIDIA's (Kerbl et al. 2018, "Revisiting the Vertex Cache"); the others' reach further, so an
    /// order for these serves them too.
    /// </summary>
    const int BatchVertices = 32, BatchIndices = 96;

    /// <summary>
    /// Thread-local batch lists reused across calls.
    /// </summary>
    [ThreadStatic]
    static List<int>? s_batch, s_before;

    /// <summary>
    /// Reorders the triangle list <paramref name="indices"/> in place.
    /// </summary>
    public static void Apply(Span<uint> indices)
    {
        if (indices.Length <= 3) return;

        int indexCount = indices.Length;
        uint[] source = ArrayPool<uint>.Shared.Rent(indexCount);
        try
        {
            indices.CopyTo(source);
            var run = new Run(source, indexCount);
            try
            {
                run.Write(indices);
            }
            finally
            {
                run.Dispose();
            }
        }
        finally
        {
            ArrayPool<uint>.Shared.Return(source);
        }
    }

    /// <summary>
    /// One list being ordered: the triangles at each vertex, which are written, and the batch being grown.
    /// </summary>
    sealed class Run : IDisposable
    {
        /// <summary>
        /// The list as it was given (pooled, valid up to <see cref="_indexCount"/>).
        /// </summary>
        readonly uint[] _source;

        /// <summary>
        /// Valid index count inside <see cref="_source"/>.
        /// </summary>
        readonly int _indexCount;

        /// <summary>
        /// The triangles at each vertex, vertex after vertex; a vertex's start at its entry of <see cref="_first"/> and end at the next one's.
        /// </summary>
        readonly int[] _triangles;

        /// <summary>
        /// Where each vertex's triangles start (<see cref="_triangles"/>), one entry more than there are vertices.
        /// </summary>
        readonly int[] _first;

        /// <summary>
        /// How many of each vertex's triangles are not written yet.
        /// </summary>
        readonly int[] _left;

        /// <summary>
        /// Which triangles are written.
        /// </summary>
        readonly bool[] _written;

        /// <summary>
        /// The last batch each vertex was taken into (0: none).
        /// </summary>
        readonly int[] _batchOf;

        /// <summary>
        /// The vertices of the batch being grown, and those of the one before it.
        /// </summary>
        List<int> _batch, _before;

        /// <summary>
        /// The number of the batch being grown, and how many indices it has.
        /// </summary>
        int _number = 1, _indices;

        /// <summary>
        /// No triangle before this one is left to write.
        /// </summary>
        int _next;

        /// <summary>
        /// Lists the triangles at each vertex of <paramref name="source"/> (valid up to <paramref name="indexCount"/>).
        /// </summary>
        public Run(uint[] source, int indexCount)
        {
            _source = source;
            _indexCount = indexCount;
            uint maxVertex = 0;
            for (int i = 0; i < indexCount; i++)
            {
                if (source[i] > maxVertex) maxVertex = source[i];
            }
            int vertices = (int)maxVertex + 1;
            int triCount = indexCount / 3;
            _first = ArrayPool<int>.Shared.Rent(vertices + 1);
            _triangles = ArrayPool<int>.Shared.Rent(indexCount);
            _left = ArrayPool<int>.Shared.Rent(vertices);
            _written = ArrayPool<bool>.Shared.Rent(triCount);
            _batchOf = ArrayPool<int>.Shared.Rent(vertices);

            Array.Clear(_first, 0, vertices + 1);
            Array.Clear(_left, 0, vertices);
            Array.Clear(_written, 0, triCount);
            Array.Clear(_batchOf, 0, vertices);

            for (int i = 0; i < indexCount; i++) _first[source[i] + 1]++;
            for (int v = 0; v < vertices; v++) _first[v + 1] += _first[v];

            for (int i = 0; i < indexCount; i++)
            {
                uint v = source[i];
                _triangles[_first[v] + _left[v]++] = i / 3;
            }

            _batch = s_batch ??= new List<int>(BatchVertices);
            _before = s_before ??= new List<int>(BatchVertices);
            _batch.Clear();
            _before.Clear();
        }

        /// <summary>
        /// Returns rented scratch arrays to <see cref="ArrayPool{T}.Shared"/>.
        /// </summary>
        public void Dispose()
        {
            _batch.Clear();
            _before.Clear();
            s_batch = _batch;
            s_before = _before;
            ArrayPool<int>.Shared.Return(_first);
            ArrayPool<int>.Shared.Return(_triangles);
            ArrayPool<int>.Shared.Return(_left);
            ArrayPool<bool>.Shared.Return(_written);
            ArrayPool<int>.Shared.Return(_batchOf);
        }

        /// <summary>
        /// Writes the triangles in their new order.
        /// </summary>
        public void Write(Span<uint> target)
        {
            for (int at = 0; at + 2 < target.Length; at += 3)
            {
                int triangle = NextInBatch();
                Take(triangle >= 0 ? triangle : StartBatch(), target.Slice(at, 3));
            }
        }

        /// <summary>
        /// The batch's next triangle, -1 when it is full: the best at its vertices, or the mesh's next loose piece once the one it was on is done.
        /// </summary>
        int NextInBatch()
        {
            if (_indices + 3 > BatchIndices) return -1;

            var (triangle, fresh) = Best(_batch);
            if (triangle < 0) (triangle, fresh) = (FirstLeft(), 3);
            return _batch.Count + fresh <= BatchVertices ? triangle : -1;
        }

        /// <summary>
        /// Opens a new batch and returns its first triangle: on the border of the batch before, where one is left, so neighbouring batches are
        /// neighbours on the mesh (for the GPUs whose batches reach further).
        /// </summary>
        int StartBatch()
        {
            (_batch, _before) = (_before, _batch);
            _batch.Clear();
            _number++;
            _indices = 0;

            int triangle = Best(_before).Triangle;
            return triangle >= 0 ? triangle : FirstLeft();
        }

        /// <summary>
        /// The best unwritten triangle at <paramref name="vertices"/> (-1: none is left): the one that brings the batch the fewest new vertices, then
        /// the one with the fewest unwritten triangles about it, which would otherwise be left behind alone.
        /// </summary>
        (int Triangle, int Fresh) Best(List<int> vertices)
        {
            var (best, bestFresh, bestAround) = (-1, int.MaxValue, int.MaxValue);
            foreach (int v in vertices)
            {
                if (_left[v] == 0) continue;

                for (int i = _first[v]; i < _first[v + 1]; i++)
                {
                    int triangle = _triangles[i];
                    if (_written[triangle]) continue;

                    var (fresh, around) = Weigh(triangle);
                    if (fresh > bestFresh || fresh == bestFresh && around >= bestAround) continue;
                    (best, bestFresh, bestAround) = (triangle, fresh, around);
                }
            }

            return (best, bestFresh);
        }

        /// <summary>
        /// How many vertices <paramref name="triangle"/> would add to the batch, and how many unwritten triangles its corners have.
        /// </summary>
        (int Fresh, int Around) Weigh(int triangle)
        {
            int fresh = 0, around = 0;
            for (int k = 0; k < 3; k++)
            {
                uint v = _source[3 * triangle + k];
                if (_batchOf[v] != _number) fresh++;
                around += _left[v];
            }

            return (fresh, around);
        }

        /// <summary>
        /// The first triangle not written yet (there is one).
        /// </summary>
        int FirstLeft()
        {
            while (_written[_next]) _next++;
            return _next;
        }

        /// <summary>
        /// Writes <paramref name="triangle"/> to <paramref name="target"/> and adds its vertices to the batch.
        /// </summary>
        void Take(int triangle, Span<uint> target)
        {
            _written[triangle] = true;
            _indices += 3;
            for (int k = 0; k < 3; k++)
            {
                int v = (int)_source[3 * triangle + k];
                target[k] = (uint)v;
                _left[v]--;
                if (_batchOf[v] == _number) continue;

                _batchOf[v] = _number;
                _batch.Add(v);
            }
        }
    }
}
