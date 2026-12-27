using Meitou.Game.Rendering.Frame;

namespace Meitou.Game.Rendering.Foliage;

/// <summary>
/// Post-transform vertex-cache (Tom Forsyth linear-speed LRU) and vertex-fetch locality optimizer for decoded foliage meshes.
/// Reorders triangle indices in-place to maximize NGG/vertex-cache reuse while preserving triangle winding, and remaps vertices into
/// first-use sequential order for coherent vertex-buffer reads.
/// </summary>
static class VertexCacheOptimizer
{
    /// <summary>
    /// Simulated post-transform LRU cache capacity (entries).
    /// </summary>
    const int CacheSize = 32;

    /// <summary>
    /// Maximum vertex valence stored in <see cref="ValenceScore"/>; higher valences are computed directly.
    /// </summary>
    const int MaxValenceScore = 32;

    /// <summary>
    /// Forsyth cache-position score decay exponent.
    /// </summary>
    const float CacheDecayPower = 1.5f;

    /// <summary>
    /// Score assigned to the three vertices of the most recently emitted triangle.
    /// </summary>
    const float LastTriScore = 0.75f;

    /// <summary>
    /// Forsyth valence-boost multiplier favoring low-valence vertices so isolated tips are consumed promptly.
    /// </summary>
    const float ValenceBoostScale = 2.0f;

    /// <summary>
    /// Forsyth valence-boost decay exponent.
    /// </summary>
    const float ValenceBoostPower = 0.5f;

    /// <summary>
    /// Precomputed Forsyth scores indexed by LRU cache position.
    /// </summary>
    static readonly float[] CacheScore = BuildCacheScore();

    /// <summary>
    /// Precomputed Forsyth scores indexed by remaining active triangle count.
    /// </summary>
    static readonly float[] ValenceScore = BuildValenceScore();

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

        var (valence, offset, adj) = BuildAdjacency(indices, vertexCount, triCount);
        var (vScore, tScore, bestTri) = InitScores(indices, valence, vertexCount, triCount);

        var cachePos = new sbyte[vertexCount];
        Array.Fill(cachePos, (sbyte)-1);
        var emitted = new bool[triCount];
        var output = new uint[indices.Length];
        var cache = new int[CacheSize + 3];
        int outPos = 0, cacheCount = 0, scanPos = 0;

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

            cacheCount = UpdateCache([(int)i0, (int)i1, (int)i2], valence, cache, cachePos, cacheCount);
            bestTri = UpdateScores(cache, cacheCount, cachePos, valence, vScore, offset, adj, emitted, tScore);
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

    /// <summary>
    /// Counts incident triangles per vertex and builds a CSR vertex-to-triangle adjacency table.
    /// </summary>
    static (int[] Valence, int[] Offset, int[] Adj) BuildAdjacency(uint[] indices, int vertexCount, int triCount)
    {
        int indexCount = triCount * 3;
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

        return (valence, offset, adj);
    }

    /// <summary>
    /// Computes initial vertex and triangle scores and returns the highest-scoring starting triangle.
    /// </summary>
    static (float[] VScore, float[] TScore, int BestTri) InitScores(uint[] indices, int[] valence, int vertexCount, int triCount)
    {
        var vScore = new float[vertexCount];
        for (int v = 0; v < vertexCount; v++) vScore[v] = ComputeVertexScore(-1, valence[v]);

        var tScore = new float[triCount];
        int bestTri = -1;
        float bestScore = -1f;
        for (int t = 0; t < triCount; t++)
        {
            int b = t * 3;
            float s = vScore[indices[b]] + vScore[indices[b + 1]] + vScore[indices[b + 2]];
            tScore[t] = s;
            if (s > bestScore)
            {
                bestScore = s;
                bestTri = t;
            }
        }

        return (vScore, tScore, bestTri);
    }

    /// <summary>
    /// Decrements valence for the emitted triangle's three vertices, moves them to the front of the LRU cache, and marks evicted tail entries.
    /// </summary>
    static int UpdateCache(ReadOnlySpan<int> triVerts, int[] valence, int[] cache, sbyte[] cachePos, int cacheCount)
    {
        // Keep cachePos accurate for all 0..cacheCount-1 (including slots CacheSize..cacheCount-1 evicted earlier in this triangle)
        // so a vertex pushed past CacheSize on k=0 and reused on k=1/k=2 is pulled back cleanly without duplicating it in cache[].
        for (int k = 0; k < 3; k++)
        {
            int v = triVerts[k];
            valence[v]--;
            int pos = cachePos[v];
            int limit = pos >= 0 ? pos : cacheCount++;
            for (int j = limit; j > 0; j--)
            {
                cache[j] = cache[j - 1];
                cachePos[cache[j]] = (sbyte)j;
            }
            cache[0] = v;
            cachePos[v] = 0;
        }

        for (int j = CacheSize; j < cacheCount; j++) cachePos[cache[j]] = -1;

        return cacheCount;
    }

    /// <summary>
    /// Recomputes scores for every cached and just-evicted vertex and returns the highest-scoring unemitted adjacent triangle.
    /// </summary>
    static int UpdateScores(int[] cache, int cacheCount, sbyte[] cachePos, int[] valence, float[] vScore,
        int[] offset, int[] adj, bool[] emitted, float[] tScore)
    {
        int bestTri = -1;
        float bestScore = -1f;
        for (int j = 0; j < cacheCount; j++)
        {
            int v = cache[j];
            float newScore = ComputeVertexScore(cachePos[v], valence[v]);
            float delta = newScore - vScore[v];
            vScore[v] = newScore;

            int start = offset[v], end = offset[v + 1];
            for (int e = start; e < end; e++)
            {
                int t = adj[e];
                if (emitted[t]) continue;

                float ts = tScore[t] + delta;
                tScore[t] = ts;
                if (ts > bestScore)
                {
                    bestScore = ts;
                    bestTri = t;
                }
            }
        }

        return bestTri;
    }

    /// <summary>
    /// Builds <see cref="CacheScore"/> using Forsyth's cache-position decay curve.
    /// </summary>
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

    /// <summary>
    /// Builds <see cref="ValenceScore"/> using Forsyth's inverse-root valence boost.
    /// </summary>
    static float[] BuildValenceScore()
    {
        var table = new float[MaxValenceScore + 1];
        for (int i = 1; i <= MaxValenceScore; i++)
            table[i] = ValenceBoostScale * MathF.Pow(i, -ValenceBoostPower);

        return table;
    }

    /// <summary>
    /// Evaluates a vertex's combined cache-position and active-valence Forsyth score.
    /// </summary>
    static float ComputeVertexScore(int cachePos, int activeTris)
    {
        if (activeTris <= 0) return -1f;

        float score = cachePos >= 0 && cachePos < CacheSize ? CacheScore[cachePos] : 0f;
        score += activeTris <= MaxValenceScore ? ValenceScore[activeTris] : ValenceBoostScale * MathF.Pow(activeTris, -ValenceBoostPower);
        return score;
    }
}
