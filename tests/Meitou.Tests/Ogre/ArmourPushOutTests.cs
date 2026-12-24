using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Data.Ogre;

namespace Meitou.Tests.Ogre;

/// <summary>
/// Pushing a worn mesh clear of the body (<see cref="OgreMeshArmourFit.PushOutFromBody(OgreMesh, OgreMesh, Func{OgreMeshArmourFit.BodyVertex, bool})"/>):
/// skin a worn item hides is left out, by its texture coordinate, position or strongest bone.
/// </summary>
public sealed class ArmourPushOutTests
{
    /// <summary>
    /// The skin's side.
    /// </summary>
    const float Half = 4;

    /// <summary>
    /// How deep the worn sheet starts under the skin.
    /// </summary>
    const float Depth = -0.2f;

    /// <summary>
    /// A sheet sunk under the skin is pushed out where the skin shows and stays where the skin is hidden: here the half on bone 1, away from
    /// the seam where the pushed half's smoothing reaches.
    /// </summary>
    [Fact]
    public void HiddenSkinIsNotCleared()
    {
        var body = Skin();
        var sheet = Sheet();

        int moved = OgreMeshArmourFit.PushOutFromBody(sheet, body, v => v.Bone == 1);

        Assert.True(moved > 0);
        foreach (var p in Positions(sheet))
        {
            if (p.X <= -3) Assert.Equal(Depth, p.Y, 4);
            if (p.X >= 2) Assert.True(p.Y > 0, $"{p} still under the skin");
        }
    }

    /// <summary>
    /// The predicate is handed each body vertex's position and texture coordinate; a body without texture coordinates hides nothing through the
    /// texture-coordinate form.
    /// </summary>
    [Fact]
    public void HiddenByPositionOrTextureCoordinate()
    {
        var byPosition = Sheet();
        OgreMeshArmourFit.PushOutFromBody(byPosition, Skin(), v => v.Position.X < 0);
        Assert.All(Positions(byPosition).Where(p => p.X <= -3), p => Assert.Equal(Depth, p.Y, 4));

        var byUv = Sheet();
        OgreMeshArmourFit.PushOutFromBody(byUv, Skin(), uv => uv.X < 0.5f);
        Assert.All(Positions(byUv).Where(p => p.X <= -3), p => Assert.Equal(Depth, p.Y, 4));

        var noUv = Sheet();
        OgreMeshArmourFit.PushOutFromBody(noUv, Skin(uvs: false), (Vector2 _) => true);
        Assert.All(Positions(noUv), p => Assert.True(p.Y > 0, $"{p} still under the skin"));
    }

    /// <summary>
    /// A square of skin at height 0 facing up, its vertices every half unit: those with x &lt; 0 on bone 1, the rest on bone 2; texture
    /// coordinates across it unless <paramref name="uvs"/> is false.
    /// </summary>
    static OgreMesh Skin(bool uvs = true)
    {
        var (positions, indices) = Grid(0, 0.5f);
        var normals = positions.Select(_ => Vector3.UnitY).ToArray();
        var coordinates = uvs ? positions.Select(p => new Vector2((p.X + Half) / (2 * Half), (p.Z + Half) / (2 * Half))).ToArray() : null;
        var mesh = Mesh(positions, normals, coordinates, indices);
        var weights = mesh.SubMeshes[0].BoneAssignments;
        for (uint i = 0; i < positions.Length; i++) weights.Add(new OgreBoneAssignment(i, positions[i].X < 0 ? (ushort)1 : (ushort)2, 1f));
        return mesh;
    }

    /// <summary>
    /// A worn sheet over the same square at <see cref="Depth"/>, its vertices every unit.
    /// </summary>
    static OgreMesh Sheet()
    {
        var (positions, indices) = Grid(Depth, 1);
        return Mesh(positions, [.. positions.Select(_ => Vector3.UnitY)], null, indices);
    }

    /// <summary>
    /// A grid of vertices over the square at height <paramref name="y"/>, <paramref name="step"/> apart, and its triangles.
    /// </summary>
    static (Vector3[] Positions, uint[] Indices) Grid(float y, float step)
    {
        int n = (int)(2 * Half / step) + 1;
        var positions = new Vector3[n * n];
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++) positions[i * n + j] = new Vector3(-Half + i * step, y, -Half + j * step);

        var indices = new List<uint>();
        for (int i = 0; i + 1 < n; i++)
        {
            for (int j = 0; j + 1 < n; j++)
            {
                uint a = (uint)(i * n + j), b = a + 1, c = (uint)((i + 1) * n + j), d = c + 1;
                indices.AddRange([a, b, c, b, d, c]);
            }
        }

        return (positions, [.. indices]);
    }

    /// <summary>
    /// A one-submesh mesh of positions, normals and, when given, texture coordinates.
    /// </summary>
    static OgreMesh Mesh(Vector3[] positions, Vector3[] normals, Vector2[]? uvs, uint[] indices)
    {
        int stride = uvs is null ? 24 : 32;
        var bytes = new byte[positions.Length * stride];
        for (int i = 0; i < positions.Length; i++)
        {
            int at = i * stride;
            MemoryMarshal.Write(bytes.AsSpan(at, 12), in positions[i]);
            MemoryMarshal.Write(bytes.AsSpan(at + 12, 12), in normals[i]);
            if (uvs is not null) MemoryMarshal.Write(bytes.AsSpan(at + 24, 8), in uvs[i]);
        }

        var data = new OgreVertexData { VertexCount = (uint)positions.Length };
        data.Elements.Add(new OgreVertexElement(0, OgreVertexElementType.Float3, OgreVertexSemantic.Position, 0, 0));
        data.Elements.Add(new OgreVertexElement(0, OgreVertexElementType.Float3, OgreVertexSemantic.Normal, 12, 0));
        if (uvs is not null) data.Elements.Add(new OgreVertexElement(0, OgreVertexElementType.Float2, OgreVertexSemantic.TextureCoordinates, 24, 0));
        data.Buffers[0] = new OgreVertexBuffer((ushort)stride, bytes);

        var mesh = new OgreMesh();
        mesh.SubMeshes.Add(new OgreSubMesh
        {
            MaterialName = "test",
            UseSharedVertices = false,
            VertexData = data,
            Indices = new OgreIndexBuffer(true, indices),
            Operation = OgreOperationType.TriangleList,
        });
        return mesh;
    }

    /// <summary>
    /// The mesh's vertex positions as they are now.
    /// </summary>
    static Vector3[] Positions(OgreMesh mesh) => mesh.SubMeshes[0].VertexData!.ReadPositions()!;
}
