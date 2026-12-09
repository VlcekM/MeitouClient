using System.Numerics;
using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Data.Ogre;

namespace Meitou.Tests.Ogre;

/// <summary>
/// Look bulges: the push keeps worn layers outside the body, moves only the front within reach, turns normals with the surface, and the drawn look
/// carries the bulges.
/// </summary>
public sealed class OgreMeshBulgeTests
{
    /// <summary>
    /// A bulge 4 units across at the origin pushing +Z by 1.5.
    /// </summary>
    static readonly MeshBulge Belly = new(Vector3.Zero, Vector3.UnitZ, 4, 1.5f);

    /// <summary>
    /// A point straight in front moves forward by the push times the falloff; behind, beside and beyond reach nothing moves.
    /// </summary>
    [Fact]
    public void PushesOnlyTheFrontWithinReach()
    {
        var front = OgreMeshBulge.Move(new Vector3(0, 0, 2), Belly);
        Assert.Equal(2 + 1.5f * 0.25f, front.Z, 4);
        Assert.Equal(0, front.X, 4);

        Assert.Equal(new Vector3(0, 0, -2), OgreMeshBulge.Move(new Vector3(0, 0, -2), Belly));
        Assert.Equal(new Vector3(2, 0, 0), OgreMeshBulge.Move(new Vector3(2, 0, 0), Belly));
        Assert.Equal(new Vector3(0, 0, 5), OgreMeshBulge.Move(new Vector3(0, 0, 5), Belly));
    }

    /// <summary>
    /// Along any ray from the centre an outer point stays outside an inner one, even with a push larger than the cap allows.
    /// </summary>
    [Fact]
    public void KeepsLayersInOrder()
    {
        var strong = Belly with { Push = 10 };
        foreach (var dir in new[] { Vector3.UnitZ, Vector3.Normalize(new Vector3(1, 1, 1)), Vector3.Normalize(new Vector3(0, -1, 0.2f)) })
        {
            for (float r = 0.05f; r < 4; r += 0.05f)
            {
                float inner = Vector3.Dot(OgreMeshBulge.Move(dir * r, strong), dir);
                float outer = Vector3.Dot(OgreMeshBulge.Move(dir * (r + 0.02f), strong), dir);
                Assert.True(outer > inner, $"order lost at r={r} along {dir}");
            }
        }
    }

    /// <summary>
    /// A normal on the bulge's side tilts outward with the surface; one outside reach is kept.
    /// </summary>
    [Fact]
    public void NormalsTurnWithTheSurface()
    {
        // On the surface of a flat front at z = 1, above the centre: the push grows toward the centre, so the surface tilts up.
        var tilted = OgreMeshBulge.MoveNormal(new Vector3(0, 1, 1), Vector3.UnitZ, Belly);
        Assert.True(tilted.Y > 0.05f);
        Assert.Equal(1, tilted.Length(), 4);
        Assert.Equal(Vector3.UnitZ, OgreMeshBulge.MoveNormal(new Vector3(0, 0, 9), Vector3.UnitZ, Belly));
    }

    /// <summary>
    /// The mesh's float positions and normals move in place; vertices out of reach are untouched.
    /// </summary>
    [Fact]
    public void AppliesToAMeshInPlace()
    {
        var mesh = new OgreMesh { SharedVertexData = Block([new(0, 0, 2), new(0, 0, -2)], [Vector3.UnitZ, -Vector3.UnitZ]) };

        Assert.Equal(1, OgreMeshBulge.Apply(mesh, Belly));
        var moved = mesh.SharedVertexData!.ReadPositions()!;
        Assert.Equal(2.375f, moved[0].Z, 4);
        Assert.Equal(-2, moved[1].Z);
        Assert.Equal(0, OgreMeshBulge.Apply(mesh, Belly with { Push = float.NaN }));
    }

    /// <summary>
    /// The drawn look carries the bulges, and setting the same bulges again keeps the look.
    /// </summary>
    [Fact]
    public void LookCarriesTheBulges()
    {
        var look = new CharacterAppearance { Race = GameRecord.Synthetic("1-test", FcsRecordType.Race, "Test race") };
        LookBulge[] bulges = [new("Bip01 Spine", new Vector3(0, 0, 1), 3, 1)];

        var bulged = look.WithBulges(bulges);
        Assert.Equal(bulges, bulged.Bulges);
        Assert.Empty(look.Bulges);
        Assert.Same(bulged, bulged.WithBulges([.. bulges]));
    }

    /// <summary>
    /// A vertex block of float-3 positions and normals in one buffer.
    /// </summary>
    static OgreVertexData Block(Vector3[] positions, Vector3[] normals)
    {
        var data = new OgreVertexData { VertexCount = (uint)positions.Length };
        data.Elements.Add(new OgreVertexElement(0, OgreVertexElementType.Float3, OgreVertexSemantic.Position, 0, 0));
        data.Elements.Add(new OgreVertexElement(0, OgreVertexElementType.Float3, OgreVertexSemantic.Normal, 12, 0));
        var bytes = new byte[positions.Length * 24];
        for (int i = 0; i < positions.Length; i++)
        {
            Write(bytes, i * 24, positions[i]);
            Write(bytes, i * 24 + 12, normals[i]);
        }

        data.Buffers[0] = new OgreVertexBuffer(24, bytes);
        return data;
    }

    /// <summary>
    /// Writes a vector's floats at <paramref name="at"/>.
    /// </summary>
    static void Write(byte[] bytes, int at, Vector3 v)
    {
        BitConverter.TryWriteBytes(bytes.AsSpan(at), v.X);
        BitConverter.TryWriteBytes(bytes.AsSpan(at + 4), v.Y);
        BitConverter.TryWriteBytes(bytes.AsSpan(at + 8), v.Z);
    }
}
