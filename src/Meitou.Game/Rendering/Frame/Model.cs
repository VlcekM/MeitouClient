using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Data.Ogre;
using Meitou.Game.Rendering.Foliage;

namespace Meitou.Game.Rendering.Frame;

/// <summary>
/// The viewer's vertex: Ogre's per-source buffers deinterleaved into one fixed layout.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct Vertex
{
    /// <summary>
    /// The vertex position in the mesh's space.
    /// </summary>
    public Vector3 Position;

    /// <summary>
    /// The vertex normal.
    /// </summary>
    public Vector3 Normal;

    /// <summary>
    /// The texture coordinates of the first set.
    /// </summary>
    public Vector2 Uv;

    /// <summary>
    /// xyz tangent, w handedness (bitangent = cross(normal, tangent) * w).
    /// </summary>
    public Vector4 Tangent;

    /// <summary>
    /// Vertex colour RGBA 0–1 (white when the mesh has none).
    /// </summary>
    public Vector4 Colour;

    /// <summary>
    /// Four bone handles, one byte each.
    /// </summary>
    public uint Bones;

    /// <summary>
    /// The four bone weights matching <see cref="Bones"/>, normalised (all zero: not skinned).
    /// </summary>
    public Vector4 Weights;

    /// <summary>
    /// The struct's size in bytes.
    /// </summary>
    public static readonly int Size = Marshal.SizeOf<Vertex>();
}

/// <summary>
/// One submesh of a <see cref="Model"/>: its material and triangle list over its own vertices.
/// </summary>
public sealed class ModelPart
{
    /// <summary>
    /// The submesh's index in the Ogre mesh.
    /// </summary>
    public required int SubMeshIndex { get; init; }

    /// <summary>
    /// The material name the mesh gives the submesh.
    /// </summary>
    public required string MaterialName { get; init; }

    /// <summary>
    /// The submesh's vertices, deinterleaved into <see cref="Vertex"/>.
    /// </summary>
    public required Vertex[] Vertices { get; init; }

    /// <summary>
    /// The triangle list over <see cref="Vertices"/> (strips and fans converted).
    /// </summary>
    public required uint[] Indices { get; init; }

    /// <summary>
    /// Whether the vertex data has texture coordinates.
    /// </summary>
    public bool HasUv { get; init; }

    /// <summary>
    /// Whether the vertex data has tangents.
    /// </summary>
    public bool HasTangents { get; init; }

    /// <summary>
    /// Whether the vertex data has vertex colours.
    /// </summary>
    public bool HasColours { get; init; }

    /// <summary>
    /// Whether the vertices carry bone weights (built from the bone assignments for a skeleton).
    /// </summary>
    public bool Skinned { get; init; }

    /// <summary>
    /// The triangle list with the alpha-tested cards cut to their opaque outline (<see cref="FoliageCardTrimmer"/>), indexing <see cref="Vertices"/>
    /// (which then also hold the new corners after the originals); null: none.
    /// </summary>
    public uint[]? TrimmedIndices { get; init; }
}

/// <summary>
/// A mesh ready for upload: triangle lists per submesh, bounds, and skinning weights built from bone assignments.
/// </summary>
public sealed class Model
{
    /// <summary>
    /// The submeshes that are drawn, in mesh order (empty vertex data and unsupported operations left out).
    /// </summary>
    public List<ModelPart> Parts { get; } = [];

    /// <summary>
    /// The smallest corner of the vertices' bounds (the origin when there are no parts).
    /// </summary>
    public Vector3 Min { get; private set; }

    /// <summary>
    /// The largest corner of the vertices' bounds (1, 1, 1 when there are no parts).
    /// </summary>
    public Vector3 Max { get; private set; }

    /// <summary>
    /// What the build left out or could not read, one line each.
    /// </summary>
    public List<string> Warnings { get; } = [];

    /// <summary>
    /// The middle of the bounds.
    /// </summary>
    public Vector3 Center => (Min + Max) / 2;

    /// <summary>
    /// Half the bounds' diagonal (at least 0.001).
    /// </summary>
    public float Radius => Math.Max((Max - Min).Length() / 2, 1e-3f);

    /// <summary>
    /// Bounds of the vertices posed with <paramref name="skin"/> (as the vertex shader does), for framing an animated pose.
    /// </summary>
    public (Vector3 Min, Vector3 Max) PosedBounds(Matrix4x4[] skin)
    {
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        foreach (var part in Parts)
        {
            foreach (var v in part.Vertices)
            {
                var p = v.Position;
                if (part.Skinned && v.Weights != Vector4.Zero)
                {
                    p = Vector3.Zero;
                    for (int k = 0; k < 4; k++)
                    {
                        float w = k switch { 0 => v.Weights.X, 1 => v.Weights.Y, 2 => v.Weights.Z, _ => v.Weights.W };
                        int bone = (int)((v.Bones >> (8 * k)) & 0xFF);
                        if (w > 0 && bone < skin.Length) p += Vector3.Transform(v.Position, skin[bone]) * w;
                    }
                }

                min = Vector3.Min(min, p);
                max = Vector3.Max(max, p);
            }
        }

        return Parts.Count == 0 ? (Min, Max) : (min, max);
    }

    /// <summary>
    /// The model of <paramref name="mesh"/>: a part per drawable submesh with its vertices and indices, and the bounds of them all.
    /// </summary>
    /// <param name="boneCount">Bones in the skeleton the mesh will be skinned with, or null to drop skinning.</param>
    /// <param name="gameBinormals">Characters: the tangent's w makes cross(normal, tangent) × w the game's binormal, the mesh's BINORMAL × the
    /// stored w (1 when the tangent has three components; character.hlsl, skin.hlsl's skinning; docs/characters.md "Shading, poses and LOD").
    /// Otherwise the stored w is kept (objects).</param>
    /// <param name="tangentSign">Inventory icons (rtticons.hlsl): the tangent's own w, 1 when it has three components, the stored binormals ignored
    /// (the shader takes cross(tangent, normal) x w).</param>
    public static Model Build(OgreMesh mesh, int? boneCount, bool gameBinormals = false, bool tangentSign = false)
    {
        var model = new Model();
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        for (int s = 0; s < mesh.SubMeshes.Count; s++)
        {
            var sub = mesh.SubMeshes[s];
            var vd = sub.UseSharedVertices ? mesh.SharedVertexData : sub.VertexData;
            if (vd is null || vd.VertexCount == 0) continue;
            var assignments = sub.UseSharedVertices ? mesh.BoneAssignments : sub.BoneAssignments;
            if (UnweightedSkin(mesh, boneCount, assignments, model.Warnings, s)) continue;
            var indices = Triangulate(sub, model.Warnings, s);
            if (indices is null) continue;

            var part = BuildPart(s, sub, vd, assignments, boneCount, indices, model.Warnings, gameBinormals, tangentSign);
            foreach (var v in part.Vertices)
            {
                min = Vector3.Min(min, v.Position);
                max = Vector3.Max(max, v.Position);
            }
            model.Parts.Add(part);
        }

        if (model.Parts.Count == 0)
        {
            min = Vector3.Zero;
            max = Vector3.One;
        }

        model.Min = min;
        model.Max = max;
        return model;
    }

    /// <summary>
    /// Whether submesh <paramref name="s"/> is left out of a skinned build (with a warning): its mesh links a skeleton but its vertex data has
    /// no bone assignments, and the original draws nothing of such a worn mesh (docs/formats/ogre-mesh.md "Bone assignments").
    /// </summary>
    static bool UnweightedSkin(OgreMesh mesh, int? boneCount, List<OgreBoneAssignment> assignments, List<string> warnings, int s)
    {
        if (boneCount is null || mesh.SkeletonName is null || assignments.Count > 0) return false;

        warnings.Add($"submesh {s}: links {mesh.SkeletonName} but has no bone assignments; not drawn, as in the original");
        return true;
    }

    /// <summary>
    /// Submesh <paramref name="s"/>'s indices as a triangle list: a list as it is, a strip or fan converted; null (with a warning) for another
    /// operation.
    /// </summary>
    static uint[]? Triangulate(OgreSubMesh sub, List<string> warnings, int s)
    {
        var src = sub.Indices.Indices;
        switch (sub.Operation)
        {
            case OgreOperationType.TriangleList:
                return src;
            case OgreOperationType.TriangleStrip:
                {
                    if (src.Length < 3) return [];
                    var indices = new uint[(src.Length - 2) * 3];
                    for (int i = 2, o = 0; i < src.Length; i++, o += 3)
                    {
                        if (i % 2 == 0) (indices[o], indices[o + 1], indices[o + 2]) = (src[i - 2], src[i - 1], src[i]);
                        else (indices[o], indices[o + 1], indices[o + 2]) = (src[i - 1], src[i - 2], src[i]);
                    }

                    return indices;
                }
            case OgreOperationType.TriangleFan:
                {
                    if (src.Length < 3) return [];
                    var indices = new uint[(src.Length - 2) * 3];
                    for (int i = 2, o = 0; i < src.Length; i++, o += 3)
                        (indices[o], indices[o + 1], indices[o + 2]) = (src[0], src[i - 1], src[i]);
                    return indices;
                }
            default:
                warnings.Add($"submesh {s}: operation {sub.Operation} not drawn");
                return null;
        }
    }

    /// <summary>
    /// Submesh <paramref name="s"/>'s vertices read into <see cref="Vertex"/> and skinned from <paramref name="assignments"/>, with its triangle list
    /// <paramref name="indices"/>.
    /// </summary>
    static ModelPart BuildPart(int s, OgreSubMesh sub, OgreVertexData vd, List<OgreBoneAssignment> assignments, int? boneCount, uint[] indices,
        List<string> warnings, bool gameBinormals, bool tangentSign)
    {
        int n = (int)vd.VertexCount;
        var verts = new Vertex[n];
        var pos = System.Buffers.ArrayPool<Vector3>.Shared.Rent(n);
        float[]? normals = null, uvs = null, tangents = null, binormals = null, colours = null;
        try
        {
            if (!vd.ReadPositions(pos.AsSpan(0, n))) throw new InvalidOperationException("Mesh vertex data has no positions.");
            normals = RentFloats(vd, OgreVertexSemantic.Normal, n, out int nc);
            uvs = RentFloats(vd, OgreVertexSemantic.TextureCoordinates, n, out int uc);
            tangents = RentFloats(vd, OgreVertexSemantic.Tangent, n, out int tc);
            binormals = RentFloats(vd, OgreVertexSemantic.Binormal, n, out _);
            var colourElement = vd.Find(OgreVertexSemantic.Diffuse);
            colours = RentFloats(vd, colourElement, n, out _);
            for (int i = 0; i < n; i++)
            {
                ref var v = ref verts[i];
                v.Position = pos[i];
                v.Normal = normals is null ? Vector3.UnitY : Vector3.Normalize(new Vector3(normals[i * nc], normals[i * nc + 1], normals[i * nc + 2]));
                if (float.IsNaN(v.Normal.X)) v.Normal = Vector3.UnitY;
                v.Uv = uvs is null ? Vector2.Zero : new Vector2(uvs[i * uc], uc > 1 ? uvs[i * uc + 1] : 0);
                if (tangents is not null)
                {
                    var t = new Vector3(tangents[i * tc], tangents[i * tc + 1], tangents[i * tc + 2]);
                    float w = 1;
                    if (tc == 4) w = tangents[i * tc + 3] < 0 ? -1 : 1;
                    if (binormals is not null && !tangentSign && (tc != 4 || gameBinormals))
                    {
                        var b = new Vector3(binormals[i * 3], binormals[i * 3 + 1], binormals[i * 3 + 2]) * w;
                        w = Vector3.Dot(Vector3.Cross(v.Normal, t), b) < 0 ? -1 : 1;
                    }
                    v.Tangent = new Vector4(t, w);
                }
                if (colours is not null)
                {
                    // ARGB (and the deprecated generic colour) is stored B, G, R, A in memory; ABGR is R, G, B, A.
                    float c0 = colours[i * 4] / 255f, c1 = colours[i * 4 + 1] / 255f, c2 = colours[i * 4 + 2] / 255f, a = colours[i * 4 + 3] / 255f;
                    v.Colour = colourElement!.Type == OgreVertexElementType.ColourAbgr ? new Vector4(c0, c1, c2, a) : new Vector4(c2, c1, c0, a);
                }
                else v.Colour = Vector4.One;
            }
        }
        finally
        {
            System.Buffers.ArrayPool<Vector3>.Shared.Return(pos);
            if (normals is not null) System.Buffers.ArrayPool<float>.Shared.Return(normals);
            if (uvs is not null) System.Buffers.ArrayPool<float>.Shared.Return(uvs);
            if (tangents is not null) System.Buffers.ArrayPool<float>.Shared.Return(tangents);
            if (binormals is not null) System.Buffers.ArrayPool<float>.Shared.Return(binormals);
            if (colours is not null) System.Buffers.ArrayPool<float>.Shared.Return(colours);
        }

        bool skinned = boneCount is not null && assignments.Count > 0;
        if (skinned) Skin(verts, assignments, boneCount, warnings, s);

        return new ModelPart
        {
            SubMeshIndex = s,
            MaterialName = sub.MaterialName,
            Vertices = verts,
            Indices = indices,
            HasUv = uvs is not null,
            HasTangents = tangents is not null,
            HasColours = colours is not null,
            Skinned = skinned,
        };
    }

    /// <summary>
    /// The four heaviest bone assignments of each vertex, normalised; assignments past the skeleton's <paramref name="boneCount"/> bones are
    /// dropped (with a warning), and a vertex left without any follows the lowest bone used.
    /// </summary>
    static void Skin(Vertex[] verts, List<OgreBoneAssignment> assignments, int? boneCount, List<string> warnings, int s)
    {
        int n = verts.Length, limit = boneCount!.Value;
        int dropped = 0, lowest = int.MaxValue;
        for (int i = 0; i < assignments.Count; i++)
        {
            var a = assignments[i];
            if (a.VertexIndex >= n)
            {
                dropped++;
                continue;
            }
            if (a.BoneIndex >= limit)
            {
                dropped++;
                continue;
            }
            if (a.BoneIndex >= 256) continue;
            if (a.BoneIndex < lowest) lowest = a.BoneIndex;
            if (a.Weight <= 0) continue;

            InsertBoneWeight(ref verts[a.VertexIndex], a.BoneIndex, a.Weight);
        }

        if (dropped > 0)
            warnings.Add($"submesh {s}: {dropped} bone assignments name bones past the skeleton's {boneCount} and were dropped");

        // A vertex without assignments follows blend index 0 fully (Ogre's Mesh::compileBoneAssignments): the lowest bone the vertex data's
        // assignments use (docs/formats/ogre-mesh.md "Bone assignments"), so a hair's unweighted cards move with its head.
        int fallbackBone = lowest == int.MaxValue ? -1 : lowest;
        for (int i = 0; i < n; i++)
        {
            ref var v = ref verts[i];
            float sum = v.Weights.X + v.Weights.Y + v.Weights.Z + v.Weights.W;
            if (sum > 0) v.Weights /= sum;
            else if (fallbackBone >= 0) (v.Bones, v.Weights) = ((uint)fallbackBone, Vector4.UnitX);
        }
    }

    /// <summary>
    /// Keeps the four heaviest bone weights for <paramref name="v"/> in descending order inside <see cref="Vertex.Bones"/> and
    /// <see cref="Vertex.Weights"/> without heap allocations.
    /// </summary>
    static void InsertBoneWeight(ref Vertex v, uint bone, float weight)
    {
        if (weight <= v.Weights.W) return;

        float w0 = v.Weights.X, w1 = v.Weights.Y, w2 = v.Weights.Z;
        uint b0 = v.Bones & 0xFFu, b1 = (v.Bones >> 8) & 0xFFu, b2 = (v.Bones >> 16) & 0xFFu;
        if (weight > w0)
        {
            v.Weights = new Vector4(weight, w0, w1, w2);
            v.Bones = bone | (b0 << 8) | (b1 << 16) | (b2 << 24);
        }
        else if (weight > w1)
        {
            v.Weights = new Vector4(w0, weight, w1, w2);
            v.Bones = b0 | (bone << 8) | (b1 << 16) | (b2 << 24);
        }
        else if (weight > w2)
        {
            v.Weights = new Vector4(w0, w1, weight, w2);
            v.Bones = b0 | (b1 << 8) | (bone << 16) | (b2 << 24);
        }
        else
        {
            v.Weights = new Vector4(w0, w1, w2, weight);
            v.Bones = b0 | (b1 << 8) | (b2 << 16) | (bone << 24);
        }
    }

    /// <summary>
    /// Rents a pooled float buffer holding <paramref name="semantic"/>'s element in <paramref name="vd"/>; null (0 components) when absent.
    /// </summary>
    static float[]? RentFloats(OgreVertexData vd, OgreVertexSemantic semantic, int vertexCount, out int components) =>
        RentFloats(vd, vd.Find(semantic), vertexCount, out components);

    /// <summary>
    /// Rents a pooled float buffer holding <paramref name="element"/> in <paramref name="vd"/>; null when <paramref name="element"/> is null.
    /// </summary>
    static float[]? RentFloats(OgreVertexData vd, OgreVertexElement? element, int vertexCount, out int components)
    {
        components = 0;
        if (element is null) return null;
        components = element.Type.ComponentCount();
        int count = vertexCount * components;
        var buf = System.Buffers.ArrayPool<float>.Shared.Rent(count);
        try
        {
            vd.ReadFloats(element, buf.AsSpan(0, count));
            return buf;
        }
        catch
        {
            System.Buffers.ArrayPool<float>.Shared.Return(buf);
            throw;
        }
    }
}