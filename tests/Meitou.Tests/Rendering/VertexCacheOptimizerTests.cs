using System.Numerics;
using Meitou.Game.Rendering.Foliage;
using Meitou.Game.Rendering.Frame;
using Xunit;

namespace Meitou.Tests.Rendering;

/// <summary>
/// Unit tests for <see cref="VertexCacheOptimizer"/>: triangle/winding preservation, LRU eviction+reinsertion stability,
/// vertex-fetch locality, degenerate triangles, and malformed out-of-range indices.
/// </summary>
public sealed class VertexCacheOptimizerTests
{
    static (Vertex[] Vertices, uint[] Indices) MakeGrid(int cols, int rows)
    {
        var verts = new Vertex[(cols + 1) * (rows + 1)];
        for (int y = 0; y <= rows; y++)
            for (int x = 0; x <= cols; x++)
                verts[y * (cols + 1) + x] = new Vertex { Position = new Vector3(x, 0, y), Normal = Vector3.UnitY, Uv = new Vector2(x, y) };

        var indices = new uint[cols * rows * 6];
        int o = 0;
        for (int y = 0; y < rows; y++)
        {
            for (int x = 0; x < cols; x++)
            {
                uint i0 = (uint)(y * (cols + 1) + x);
                uint i1 = i0 + 1;
                uint i2 = i0 + (uint)(cols + 1);
                uint i3 = i2 + 1;
                indices[o++] = i0; indices[o++] = i2; indices[o++] = i1;
                indices[o++] = i1; indices[o++] = i2; indices[o++] = i3;
            }
        }
        return (verts, indices);
    }

    static double SimulateAcmr(uint[] indices, int cacheSize = 32)
    {
        var fifo = new List<uint>(cacheSize);
        int misses = 0;
        foreach (uint v in indices)
        {
            int idx = fifo.IndexOf(v);
            if (idx >= 0)
            {
                fifo.RemoveAt(idx);
                fifo.Insert(0, v);
            }
            else
            {
                misses++;
                if (fifo.Count == cacheSize) fifo.RemoveAt(fifo.Count - 1);
                fifo.Insert(0, v);
            }
        }
        return (double)misses / (indices.Length / 3);
    }

    [Fact]
    public void Optimize_PreservesTrianglesWindingAndImprovesCacheLocality()
    {
        var (verts, indices) = MakeGrid(16, 16);
        int triCount = indices.Length / 3;

        // Deterministically scramble triangle order to create poor cache locality.
        var rng = new Random(12345);
        for (int t = triCount - 1; t > 0; t--)
        {
            int j = rng.Next(t + 1);
            for (int k = 0; k < 3; k++)
                (indices[t * 3 + k], indices[j * 3 + k]) = (indices[j * 3 + k], indices[t * 3 + k]);
        }

        double beforeAcmr = SimulateAcmr(indices);
        var beforeTris = new Dictionary<(Vector3, Vector3, Vector3), int>();
        for (int t = 0; t < triCount; t++)
        {
            var key = (verts[indices[t * 3]].Position, verts[indices[t * 3 + 1]].Position, verts[indices[t * 3 + 2]].Position);
            beforeTris[key] = beforeTris.GetValueOrDefault(key) + 1;
        }

        var model = new Model();
        model.Parts.Add(new ModelPart { SubMeshIndex = 0, MaterialName = "", Vertices = verts, Indices = indices });
        VertexCacheOptimizer.Optimize(model);

        double afterAcmr = SimulateAcmr(indices);
        Assert.True(afterAcmr < beforeAcmr, $"Expected ACMR to improve: before={beforeAcmr:F3}, after={afterAcmr:F3}");

        // Verify exact triangle multiset and winding are preserved after both index reorder and vertex remap.
        var afterTris = new Dictionary<(Vector3, Vector3, Vector3), int>();
        for (int t = 0; t < triCount; t++)
        {
            var key = (verts[indices[t * 3]].Position, verts[indices[t * 3 + 1]].Position, verts[indices[t * 3 + 2]].Position);
            afterTris[key] = afterTris.GetValueOrDefault(key) + 1;
        }
        Assert.Equal(beforeTris, afterTris);

        // Verify first-use sequential vertex-fetch order.
        uint maxSeen = 0;
        bool started = false;
        foreach (uint idx in indices)
        {
            if (!started) { Assert.Equal(0u, idx); started = true; }
            else
            {
                Assert.True(idx <= maxSeen + 1, $"Non-sequential first vertex fetch: {idx} after max {maxSeen}");
                if (idx > maxSeen) maxSeen = idx;
            }
        }
    }

    [Fact]
    public void OptimizeIndices_HandlesCacheEvictionAndReinsertionInSameTriangle()
    {
        // Construct > 40 disconnected + connected triangles to force full 32-entry LRU evictions and same-triangle reuse of slot 31.
        const int verts = 80;
        var list = new List<uint>();
        // Fill cache with 32 distinct vertices across 11 triangles, then connect tail vertices back to head vertices.
        for (uint i = 0; i + 2 < 60; i += 3)
        {
            list.Add(i); list.Add(i + 1); list.Add(i + 2);
        }
        for (uint i = 0; i < 40; i++)
        {
            list.Add((i + 35) % verts);
            list.Add(i % verts);
            list.Add((i + 61) % verts);
        }

        var indices = list.ToArray();
        var expected = new Dictionary<(uint, uint, uint), int>();
        for (int t = 0; t < indices.Length / 3; t++)
        {
            var key = (indices[t * 3], indices[t * 3 + 1], indices[t * 3 + 2]);
            expected[key] = expected.GetValueOrDefault(key) + 1;
        }

        VertexCacheOptimizer.OptimizeIndices(indices, verts);

        var actual = new Dictionary<(uint, uint, uint), int>();
        for (int t = 0; t < indices.Length / 3; t++)
        {
            var key = (indices[t * 3], indices[t * 3 + 1], indices[t * 3 + 2]);
            actual[key] = actual.GetValueOrDefault(key) + 1;
        }
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Optimize_HandlesDegenerateTrianglesAndUnreferencedVertices()
    {
        var verts = new Vertex[6];
        for (int i = 0; i < verts.Length; i++) verts[i] = new Vertex { Position = new Vector3(i, 0, 0) };
        // Vertex 4 and 5 are unreferenced; includes (0, 0, 1) and (2, 2, 2) degenerates.
        uint[] indices = [0, 0, 1, 2, 2, 2, 1, 2, 3, 0, 1, 2];

        var model = new Model();
        model.Parts.Add(new ModelPart { SubMeshIndex = 0, MaterialName = "", Vertices = verts, Indices = indices });
        VertexCacheOptimizer.Optimize(model);

        Assert.Equal(6, verts.Length);
        Assert.Equal(12, indices.Length);
    }

    [Fact]
    public void Optimize_IgnoresOutOfRangeIndicesWithoutThrowing()
    {
        var verts = new Vertex[4];
        for (int i = 0; i < verts.Length; i++) verts[i] = new Vertex { Position = new Vector3(i, 0, 0) };
        uint[] original = [0, 1, 2, 1, 2, 99, 0, 2, 3];
        uint[] indices = (uint[])original.Clone();

        var model = new Model();
        model.Parts.Add(new ModelPart { SubMeshIndex = 0, MaterialName = "", Vertices = verts, Indices = indices });
        VertexCacheOptimizer.Optimize(model);

        Assert.Equal(original, indices);
    }
}
