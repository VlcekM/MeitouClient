using System.Numerics;
using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Data.Ogre;
using Meitou.Game.Rendering.Characters;
using Meitou.Simulation;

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
    [Theory]
    [InlineData(10)]
    [InlineData(-10)]
    public void KeepsLayersInOrder(float strength)
    {
        var strong = Belly with { Push = strength };
        foreach (var dir in new[] { Vector3.UnitZ, Vector3.Normalize(new Vector3(1, 1, 1)), Vector3.Normalize(new Vector3(0, -1, 0.2f)) })
        {
            for (float r = 0.05f; r < 4; r += 0.05f)
            {
                float inner = Vector3.Dot(OgreMeshBulge.Move(dir * r, strong), dir);
                float outer = Vector3.Dot(OgreMeshBulge.Move(dir * (r + 0.02f), strong), dir);
                Assert.True(inner > 0);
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
    /// A sideways edit can expand or contract without affecting the opposite side or crossing the centre.
    /// </summary>
    [Fact]
    public void SignedStrengthMovesOnlyTheChosenSide()
    {
        var side = Belly with { Forward = -3 * Vector3.UnitX };
        var inward = side with { Push = -side.Push };
        var point = -2 * Vector3.UnitX;

        Assert.Equal(-2.375f, OgreMeshBulge.Move(point, side).X, 4);
        Assert.Equal(-1.625f, OgreMeshBulge.Move(point, inward).X, 4);
        Assert.Equal(-point, OgreMeshBulge.Move(-point, inward));
        Assert.Equal(Vector3.Zero, OgreMeshBulge.Move(Vector3.Zero, inward));
        Assert.Equal(Vector3.UnitZ, OgreMeshBulge.Move(Vector3.UnitZ, inward));

        var mesh = new OgreMesh { SharedVertexData = Block([point, -point], [-Vector3.UnitX, Vector3.UnitX]) };
        Assert.Equal(1, OgreMeshBulge.Apply(mesh, inward));
        Assert.Equal(-1.625f, mesh.SharedVertexData.ReadPositions()![0].X, 4);
        var normal = OgreMeshBulge.MoveNormal(new Vector3(-1, 1, 0), -Vector3.UnitX, inward);
        Assert.True(normal.Y < 0);
        Assert.Equal(1, normal.Length(), 4);
    }

    /// <summary>
    /// A malformed mod direction cannot inject non-finite positions or normals.
    /// </summary>
    [Fact]
    public void InvalidAxesLeaveTheMeshAlone()
    {
        foreach (var axis in new[] { new Vector3(float.NaN), new Vector3(float.PositiveInfinity) })
        {
            var invalid = Belly with { Forward = axis };
            var mesh = new OgreMesh { SharedVertexData = Block([Vector3.UnitZ], [Vector3.UnitY]) };
            Assert.Equal(0, OgreMeshBulge.Apply(mesh, invalid));
            Assert.Equal(Vector3.UnitZ, OgreMeshBulge.Move(Vector3.UnitZ, invalid));
            Assert.Equal(Vector3.UnitY, OgreMeshBulge.MoveNormal(Vector3.UnitZ, Vector3.UnitY, invalid));
        }
    }

    /// <summary>
    /// A zero direction pushes every side alike (weight, a muscle), out or in, and keeps layers in order on each.
    /// </summary>
    [Theory]
    [InlineData(1.5f)]
    [InlineData(-1.5f)]
    public void ZeroDirectionReachesEverySide(float push)
    {
        var round = Belly with { Forward = Vector3.Zero, Push = push };
        foreach (var dir in new[] { Vector3.UnitZ, -Vector3.UnitZ, Vector3.UnitX, -Vector3.UnitY })
        {
            var moved = OgreMeshBulge.Move(dir, round);
            Assert.Equal(1 + MathF.Sign(push) * (OgreMeshBulge.Move(Vector3.UnitZ, round) - Vector3.UnitZ).Length(), Vector3.Dot(moved, dir), 4);
            for (float r = 0.05f; r < 4; r += 0.05f)
                Assert.True(Vector3.Dot(OgreMeshBulge.Move(dir * (r + 0.02f), round), dir) > Vector3.Dot(OgreMeshBulge.Move(dir * r, round), dir));
        }
    }

    /// <summary>
    /// A stretch reaches farther along its long axis, is capped by its shortest reach, and keeps layers in order along every ray.
    /// </summary>
    [Fact]
    public void StretchMakesAnEllipsoid()
    {
        var arm = Belly with { Forward = Vector3.Zero, Radius = 1, Push = 10, Stretch = new Vector3(3, 1, 1) };
        Assert.NotEqual(new Vector3(2, 0, 0), OgreMeshBulge.Move(new Vector3(2, 0, 0), arm));
        Assert.Equal(new Vector3(0, 0, 2), OgreMeshBulge.Move(new Vector3(0, 0, 2), arm));

        var near = OgreMeshBulge.Move(new Vector3(0, 0, 1e-3f), arm);
        Assert.True(near.Z < 1e-3f + OgreMeshBulge.MaxPushShare + 1e-4f);
        foreach (var dir in new[] { Vector3.UnitX, Vector3.Normalize(new Vector3(1, 1, 0)), Vector3.UnitY })
        {
            for (float r = 0.02f; r < 3; r += 0.02f)
                Assert.True(Vector3.Dot(OgreMeshBulge.Move(dir * (r + 0.01f), arm), dir) > Vector3.Dot(OgreMeshBulge.Move(dir * r, arm), dir));
        }
    }

    /// <summary>
    /// The old constructor and deconstruction still work. Mesh cache keys distinguish identical edits facing different ways.
    /// </summary>
    [Fact]
    public void DirectionReachesTheMeshCache()
    {
        var skeleton = new OgreSkeleton();
        skeleton.Bones.Add(new OgreBone { Name = "root", Position = Vector3.UnitY });
        var rig = new SkeletonRig(skeleton);
        var look = new CharacterAppearance { Race = GameRecord.Synthetic("1-test", FcsRecordType.Race, "Test race") };
        var edit = new LookBulge("root", Vector3.UnitX, 4, -1);
        var (bone, offset, radius, push) = edit;
        Assert.Equal(edit, new LookBulge(bone, offset, radius, push));

        var forward = MeshEdits.Of(null, look.WithBulges([edit]), rig)!;
        var axis = Vector3.Normalize(new Vector3(1, 2, -1));
        var angled = MeshEdits.Of(null, look.WithBulges([edit with { Direction = axis }]), rig)!;
        Assert.Equal(Vector3.UnitZ, Assert.Single(forward.Bulges!).Forward);
        Assert.Equal(new MeshBulge(Vector3.UnitX + Vector3.UnitY, axis, 4, -1), Assert.Single(angled.Bulges!));
        Assert.NotEqual(forward, angled);
    }

    /// <summary>
    /// Each mod's layer is its own: replacing one keeps the others, the drawn look orders the layers by load order whoever set first, copying
    /// inputs protects old snapshots, a layer not yet taken sets nothing, and a bulge without a bone throws.
    /// </summary>
    [Fact]
    public void ModLayersAreIndependentInLoadOrder()
    {
        var look = new CharacterAppearance { Race = GameRecord.Synthetic("1-test", FcsRecordType.Race, "Test race") };
        var cold = new CharacterCold { Appearance = look };
        var weight = Layer("weight");
        var muscle = Layer("muscle");
        var side = new LookBulge("root", Vector3.Zero, 3, 1) { Direction = Vector3.UnitX };
        var other = side with { Direction = -Vector3.UnitX };
        var pull = side with { Push = -1 };
        LookBulge[] buffer = [side, other];
        muscle.Set(cold, [pull]);
        weight.Set(cold, buffer);
        var first = cold.DrawnAppearance()!;
        Assert.Equal([side, other, pull], first.Bulges);
        Assert.Equal([pull], muscle.Of(cold));
        Assert.Empty(cold.LookBulges);

        weight.Set(cold, [side, other]);
        Assert.Same(first, cold.DrawnAppearance());
        buffer[0] = other;
        Assert.Equal(side, weight.Of(cold)[0]);
        weight.Set(cold, buffer);
        Assert.Equal([other, other, pull], cold.DrawnAppearance()!.Bulges);
        Assert.Equal([side, other, pull], first.Bulges);

        weight.Clear(cold);
        Assert.Equal([pull], cold.DrawnAppearance()!.Bulges);
        muscle.Set(cold, []);
        Assert.Same(look, cold.DrawnAppearance());

        new ModLookBulges("late").Set(cold, [side]);
        Assert.Same(look, cold.DrawnAppearance());
        Assert.Throws<ArgumentException>(() => weight.Set(cold, [side with { Bone = null! }]));
        Assert.Same(look, cold.DrawnAppearance());
    }

    /// <summary>
    /// The fork's shared list is drawn before every mod's layer and cannot see or clear one. Changing clothes keeps both edits.
    /// </summary>
    [Fact]
    public void SharedListKeepsItsOwnLayer()
    {
        var legacy = new LookBulge("root", Vector3.Zero, 3, 1);
        var named = legacy with { Push = -1 };
        var cold = new CharacterCold { LookBulges = [legacy] };
        Layer("muscle").Set(cold, [named]);
        Assert.Null(cold.DrawnAppearance());

        cold.Appearance = new CharacterAppearance { Race = GameRecord.Synthetic("1-test", FcsRecordType.Race, "First race") };
        var old = cold.DrawnAppearance()!;
        Assert.Equal([legacy], cold.LookBulges);
        Assert.Equal([legacy, named], old.Bulges);

        cold.Appearance = new CharacterAppearance { Race = GameRecord.Synthetic("2-test", FcsRecordType.Race, "New race") };
        Assert.Same(cold.Appearance.Race, cold.DrawnAppearance()!.Race);
        cold.LookBulges = [];
        Assert.Equal([named], cold.DrawnAppearance()!.Bulges);
        Assert.Equal([legacy, named], old.Bulges);
    }

    /// <summary>
    /// A bulge without a bone is left out of the mesh edits rather than failing the build.
    /// </summary>
    [Fact]
    public void BonelessBulgeIsSkipped()
    {
        var skeleton = new OgreSkeleton();
        skeleton.Bones.Add(new OgreBone { Name = "root", Position = Vector3.UnitY });
        var rig = new SkeletonRig(skeleton);
        var look = new CharacterAppearance { Race = GameRecord.Synthetic("1-test", FcsRecordType.Race, "Test race") };
        var kept = new LookBulge("root", Vector3.Zero, 3, 1);

        var edits = MeshEdits.Of(null, look.WithBulges([kept with { Bone = null! }, kept]), rig)!;
        Assert.Equal(new MeshBulge(Vector3.UnitY, Vector3.UnitZ, 3, 1), Assert.Single(edits.Bulges!));
        Assert.Null(MeshEdits.Of(null, look.WithBulges([kept with { Bone = null! }]), rig));
    }

    /// <summary>
    /// A layer the registry has taken, as a mod's <c>AddLookBulges</c> gives once loaded.
    /// </summary>
    static ModLookBulges Layer(string mod)
    {
        var layer = new ModLookBulges(mod);
        layer.Take();
        return layer;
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
