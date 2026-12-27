using Meitou.Game.Rendering.Frame;

namespace Meitou.Game.Rendering.Foliage;

/// <summary>
/// Post-transform vertex-cache (Tom Forsyth linear-speed LRU) and vertex-fetch locality optimizer for decoded foliage meshes.
/// Reorders triangle indices in-place to maximize NGG/vertex-cache reuse while preserving triangle winding, and remaps vertices into
/// first-use sequential order for coherent vertex-buffer reads.
/// </summary>
static class VertexCacheOptimizer
{
    const int CacheSize = 32;
    const int MaxValenceScore = 32;
    const float CacheDecayPower = 1.5f;
    const float LastTriScore = 0.75f;
    const float ValenceBoostScale = 2.0f;
    const float ValenceBoostPower = 0.5f;

    static readonly float[] CacheScore = BuildCacheScore();
    static readonly float[] ValenceScore = BuildValenceScore();

    static float[] BuildCacheScore()
    {
        var table = new float[CacheSize + 1];
        for (int i = 0; i < CacheSize; i++)
        {
            if (i < 3) table[i] = LastTriScore;
            else
            {
                const float scaler = 1f / (CacheSize - 3);
                float score = 1f - (i - 3) * scaler;
                table[i] = MathF.Pow(score, CacheDecayPower);
            }
        }
        return table;
    }

    static float[] BuildValenceScore()
    {
        var table = new float[MaxValenceScore + 1];
        for (int i = 1; i <= MaxValenceScore; i++)
            table[i] = ValenceBoostScale * MathF.Pow(i, -ValenceBoostPower);
        return table;
    }

    static float ComputeVertexScore(int cachePos, int activeTris)
    {
        if (activeTris <= 0) return -1f;
        float score = cachePos >= 0 && cachePos < CacheSize ? CacheScore[cachePos] : 0f;
        score += activeTris <= MaxValenceScore ? ValenceScore[activeTris] : ValenceBoostScale * MathF.Pow(activeTris, -ValenceBoostPower);
        return score;
    }

    /// <summary>
    /// Optimizes every part of <paramref name="model"/>: Forsyth index reorder followed by sequential vertex-fetch remap.
    /// </summary>
    public static void Optimize(Model model)
    {
        foreach (var part in model.Parts)
        {
            if (part.Indices.Length < 9 || part.Vertices.Length == 0) continue;
            OptimizeIndices(part.Indices, part.Vertices.Length);
            OptimizeFetch(part.Vertices, part.Indices);
        }
    }

    /// <summary>
    /// Reorders <paramref name="indices"/> in-place using Forsyth's linear-speed vertex-cache algorithm (32-entry LRU), preserving every
    /// triangle's <c>(i0, i1, i2)</c> winding.
    /// </summary>
    public static void OptimizeIndices(uint[] indices, int vertexCount)
    {
        int triCount = indices.Length / 3;
        if (triCount < 3 || vertexCount <= 0) return;

        // Validate indices up front so malformed mod meshes never throw out of Decode's catch filter.
        int indexCount = triCount * 3;
        for (int i = 0; i < indexCount; i++)
            if (indices[i] >= (uint)vertexCount) return;

        // 1. Count incident triangles per vertex and build CSR adjacency.
        var valence = new int[vertexCount];
        for (int i = 0; i < indexCount; i++) valence[indices[i]]++;

        var offset = new int[vertexCount + 1];
        for (int v = 0; v < vertexCount; v++) offset[v + 1] = offset[v] + valence[v];
        var adj = new int[offset[vertexCount]];
        var cursor = new int[vertexCount];
        Array.Copy(offset, cursor, vertexCount);

        for (int t = 0; t < triCount; t++)
        {
            int b = t * 3;
            adj[cursor[indices[b]]++] = t;
            adj[cursor[indices[b + 1]]++] = t;
            adj[cursor[indices[b + 2]]++] = t;
        }

        // 2. Initial vertex and triangle scores.
        var cachePos = new sbyte[vertexCount];
        Array.Fill(cachePos, (sbyte)-1);
        var vScore = new float[vertexCount];
        for (int v = 0; v < vertexCount; v++) vScore[v] = ComputeVertexScore(-1, valence[v]);

        var tScore = new float[triCount];
        var emitted = new bool[triCount];
        int bestTri = -1;
        float bestScore = -1f;
        for (int t = 0; t < triCount; t++)
        {
            int b = t * 3;
            float s = vScore[indices[b]] + vScore[indices[b + 1]] + vScore[indices[b + 2]];
            tScore[t] = s;
            if (s > bestScore) { bestScore = s; bestTri = t; }
        }

        // 3. Emit triangles in cache-optimal order.
        var output = new uint[indices.Length];
        int outPos = 0;
        var cache = new int[CacheSize + 3];
        int cacheCount = 0;
        int scanPos = 0;

        for (int emittedCount = 0; emittedCount < triCount; emittedCount++)
        {
            if (bestTri < 0)
            {
                while (scanPos < triCount && emitted[scanPos]) scanPos++;
                if (scanPos >= triCount) break;
                bestTri = scanPos;
            }

            emitted[bestTri] = true;
            int tb = bestTri * 3;
            uint i0 = indices[tb], i1 = indices[tb + 1], i2 = indices[tb + 2];
            output[outPos++] = i0;
            output[outPos++] = i1;
            output[outPos++] = i2;

            // Decrement valence of the 3 vertices and move them to the front of the LRU cache.
            // Keep cachePos accurate for all 0..cacheCount-1 (including slots CacheSize..cacheCount-1 evicted earlier in this triangle)
            // so a vertex pushed past CacheSize on k=0 and reused on k=1/k=2 is pulled back cleanly without duplicating it in cache[].
            Span<int> triVerts = [(int)i0, (int)i1, (int)i2];
            for (int k = 0; k < 3; k++)
            {
                int v = triVerts[k];
                valence[v]--;
                int pos = cachePos[v];
                if (pos >= 0)
                {
                    for (int j = pos; j > 0; j--)
                    {
                        cache[j] = cache[j - 1];
                        cachePos[cache[j]] = (sbyte)j;
                    }
                    cache[0] = v;
                    cachePos[v] = 0;
                }
                else
                {
                    for (int j = cacheCount; j > 0; j--)
                    {
                        cache[j] = cache[j - 1];
                        cachePos[cache[j]] = (sbyte)j;
                    }
                    cache[0] = v;
                    cachePos[v] = 0;
                    cacheCount++;
                }
            }
            for (int j = CacheSize; j < cacheCount; j++) cachePos[cache[j]] = -1;

            // Recompute scores for all vertices in the cache (including evicted ones in slots CacheSize..cacheCount-1)
            // and pick the highest-scoring adjacent triangle.
            bestTri = -1;
            bestScore = -1f;
            for (int j = 0; j < cacheCount; j++)
            {
                int v = cache[j];
                float oldScore = vScore[v];
                float newScore = ComputeVertexScore(cachePos[v], valence[v]);
                float delta = newScore - oldScore;
                vScore[v] = newScore;
                int start = offset[v], end = offset[v + 1];
                for (int e = start; e < end; e++)
                {
                    int t = adj[e];
                    if (emitted[t]) continue;
                    float ts = tScore[t] + delta;
                    tScore[t] = ts;
                    if (ts > bestScore) { bestScore = ts; bestTri = t; }
                }
            }
            if (cacheCount > CacheSize) cacheCount = CacheSize;
        }

        Array.Copy(output, indices, outPos);
    }

    /// <summary>
    /// Remaps <paramref name="vertices"/> and <paramref name="indices"/> in-place into first-use sequential order for L0/L1 vertex-fetch locality.
    /// </summary>
    internal static void OptimizeFetch(Vertex[] vertices, uint[] indices)
    {
        int n = vertices.Length;
        for (int i = 0; i < indices.Length; i++)
            if (indices[i] >= (uint)n) return;
        var remap = new int[n];
        Array.Fill(remap, -1);
        var reordered = new Vertex[n];
        int next = 0;
        for (int i = 0; i < indices.Length; i++)
        {
            uint old = indices[i];
            int mapped = remap[old];
            if (mapped < 0)
            {
                mapped = next++;
                remap[old] = mapped;
                reordered[mapped] = vertices[old];
            }
            indices[i] = (uint)mapped;
        }
        // Preserve any unreferenced trailing vertices so array length stays identical.
        for (int v = 0; v < n && next < n; v++)
        {
            if (remap[v] < 0) reordered[next++] = vertices[v];
        }
        Array.Copy(reordered, vertices, n);
    }
}
