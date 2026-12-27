using System.Numerics;
using Meitou.Data.World;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Terrain;

namespace Meitou.Game.Rendering.Foliage;

/// <summary>
/// Card trimming (docs/render-foliage.md, "Card trimming"): The alpha-tested cards of a mesh (leaf quads, fern fronds) are cut down to the outline of
/// what the cut-out lets through, so the rasteriser spends no fragments on the transparent corners. The mesh is trimmed when it is decoded (on the
/// worker, with the masks read from FoliageCardMask's disk cache); the trimmed triangles follow the original ones in the part's index buffer, and a
/// draw picks one range or the other, so the Meitou switch can flip it.
/// </summary>
public sealed unsafe partial class FoliageRenderer
{
    /// <summary>
    /// The Meitou <c>card-trim</c> switch: the alpha-tested cards of FOLIAGE-mode meshes and leaves are drawn cut to the opaque outline of their
    /// texture. Faithful draws the whole cards.
    /// </summary>
    public bool CardTrim { get; set; } = true;

    /// <summary>
    /// What the trimming did to the meshes decoded so far (cards, triangles and areas; the sum over the parts).
    /// </summary>
    public FoliageCardTrimStats CardTrimStats { get; private set; }

    /// <summary>
    /// Whether batch <paramref name="batch"/> should use card-trimmed outlines: near batches keep trimmed outlines to save close-up fill-rate;
    /// distant batches past the resolution-scaled <see cref="CardTrimMaxDistance"/> keep untrimmed 2-triangle quads to reduce PrimS vertex/primitive volume.
    /// </summary>
    bool UseCardTrim(int batch, bool gpu) => CardTrim && (!gpu || _gpuBatchNearDist[batch] <= CardTrimMaxDistance * DistanceScale);

    /// <summary>
    /// The first index and the index count a draw of <paramref name="part"/> uses.
    /// </summary>
    static uint DrawFirst(FoliageGpuPart part, bool trim) => trim && part.TrimCount > 0 ? (uint)part.Count : 0;
    /// <summary>
    /// As <see cref="DrawFirst"/>: the index count.
    /// </summary>
    static uint DrawCount(FoliageGpuPart part, bool trim) => trim && part.TrimCount > 0 ? (uint)part.TrimCount : (uint)part.Count;

    /// <summary>
    /// <see cref="Decode"/>, then the trimming when the mesh is cut out at draw time: FOLIAGE mode (or the leaves mesh) with the diffuse and the
    /// normal map both found, no tiling (the card's texture coordinates are the texture's). The mesh's bounds stay the untrimmed ones, so nothing
    /// that depends on them (size classes, impostor distances) moves.
    /// </summary>
    Model? DecodeTrimmed(string name, FoliageMesh mesh, bool leaves, bool weld)
    {
        var model = Decode(name, weld);
        if (model is null) return model;
        if (!leaves && mesh.MaterialType == 2 && RockSmoothing.Enabled) RockSmoothing.Apply(model);   // TERRAIN mode: the rocks' welded normals
        bool cutOut = leaves || mesh.MaterialType == 4;
        float threshold = (leaves ? mesh.LeavesAlphaThreshold : mesh.AlphaThreshold) / 255f;
        var diffuse = leaves ? mesh.LeavesTexture : mesh.Texture;
        var normal = leaves ? mesh.LeavesNormal : mesh.Normal;
        if (!cutOut || !(threshold > 0) || (!leaves && (mesh.TileX != 1 || mesh.TileY != 1))) return model;
        string? Find(string? n) => n is null ? null : _assets.Find(Path.GetFileName(n.Replace('\\', '/'))) ?? _assets.Find(n);
        if (Find(diffuse) is null || Find(normal) is not { } normalPath) return model;
        var stats = FoliageCardTrimming.Apply(model, normalPath, threshold);
        foreach (var part in model.Parts)
            if (part.TrimmedIndices is { Length: >= 9 }) VertexCacheOptimizer.OptimizeIndices(part.TrimmedIndices, part.Vertices.Length);
        lock (Messages) CardTrimStats += stats;
        return model;
    }
}