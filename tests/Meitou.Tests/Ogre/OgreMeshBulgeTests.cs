using System.Numerics;
using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Data.Ogre;
using Meitou.Game.Rendering.Characters;
using Meitou.Simulation;
using Meitou.Simulation.Replication;
using Meitou.Tests.Modding;

namespace Meitou.Tests.Ogre;

/// <summary>
/// Look bulges: the push keeps worn layers outside the body, moves only the front within reach, turns normals with the surface, and the drawn look
/// carries the bulges.
/// </summary>
[Collection(ModLooksRegistryCollection.Name)]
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

        var forward = new BulgeSequence(MeshEdits.Place([edit], rig)!);
        var axis = Vector3.Normalize(new Vector3(1, 2, -1));
        var angled = new BulgeSequence(MeshEdits.Place([edit with { Direction = axis }], rig)!);
        Assert.Equal(Vector3.UnitZ, Assert.Single(forward.Items).Forward);
        Assert.Equal(new MeshBulge(Vector3.UnitX + Vector3.UnitY, axis, 4, -1), Assert.Single(angled.Items));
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
    /// Changing the appearance keeps every layer's bulges, and clearing one layer leaves the other's.
    /// </summary>
    [Fact]
    public void LayersSurviveANewAppearance()
    {
        var belly = new LookBulge("root", Vector3.Zero, 3, 1);
        var named = belly with { Push = -1 };
        var cold = new CharacterCold();
        var first = Layer("belly");
        first.Set(cold, [belly]);
        Layer("muscle").Set(cold, [named]);
        Assert.Null(cold.DrawnAppearance());

        cold.Appearance = new CharacterAppearance { Race = GameRecord.Synthetic("1-test", FcsRecordType.Race, "First race") };
        var old = cold.DrawnAppearance()!;
        Assert.Equal([belly], first.Of(cold));
        Assert.Equal([belly, named], old.Bulges);

        cold.Appearance = new CharacterAppearance { Race = GameRecord.Synthetic("2-test", FcsRecordType.Race, "New race") };
        Assert.Same(cold.Appearance.Race, cold.DrawnAppearance()!.Race);
        first.Clear(cold);
        Assert.Equal([named], cold.DrawnAppearance()!.Bulges);
        Assert.Equal([belly, named], old.Bulges);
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

        var placed = MeshEdits.Place([kept with { Bone = null! }, kept], rig)!;
        Assert.Equal(new MeshBulge(Vector3.UnitY, Vector3.UnitZ, 3, 1), Assert.Single(placed));
        Assert.Null(MeshEdits.Place([kept with { Bone = null! }], rig));
    }

    /// <summary>
    /// A layer the registry has not taken reads nothing, not even another mod's layer, and sets nothing.
    /// </summary>
    [Fact]
    public void UntakenLayerReadsNothing()
    {
        var bulge = new LookBulge("root", Vector3.Zero, 3, 1);
        var cold = new CharacterCold();
        var taken = Layer("taken");
        taken.Set(cold, [bulge]);
        var untaken = new ModLookBulges("untaken");

        Assert.Empty(untaken.Of(cold));
        Assert.Equal(1, untaken.StrengthOf(cold));
        untaken.SetStrength(cold, 0);
        Assert.Equal([bulge], taken.Of(cold));
        Assert.Single(cold.LookBulgeLayers);
    }

    /// <summary>
    /// Only an exactly zero direction is all round: a nonzero one too short to be a direction is refused, by the mesh edit and by the look bulge.
    /// </summary>
    [Fact]
    public void TinyDirectionIsRefused()
    {
        var tiny = Belly with { Forward = new Vector3(1e-8f, 0, 0) };
        Assert.False(OgreMeshBulge.Moves(tiny));
        Assert.Equal(Vector3.UnitZ, OgreMeshBulge.Move(Vector3.UnitZ, tiny));
        Assert.True(OgreMeshBulge.Moves(tiny with { Forward = Vector3.Zero }));
        Assert.NotNull((new LookBulge("root", Vector3.Zero, 3, 1) { Direction = new Vector3(0, 1e-9f, 0) }).Problem());
        Assert.Null((new LookBulge("root", Vector3.Zero, 3, 1) { Direction = Vector3.Zero }).Problem());
    }

    /// <summary>
    /// A bulge that pushes nothing, or a layer at strength 0, makes no mesh edit and leaves the drawn look the character's own; a bulge that can
    /// never move is left out when set.
    /// </summary>
    [Fact]
    public void IneffectiveBulgesMakeNoMesh()
    {
        var rig = Rig(Quaternion.Identity);
        var look = new CharacterAppearance { Race = GameRecord.Synthetic("1-test", FcsRecordType.Race, "Test race") };
        var flat = new LookBulge("root", Vector3.Zero, 3, 0);
        Assert.Null(MeshEdits.Place([flat], rig));

        var cold = new CharacterCold { Appearance = look };
        var layer = Layer("ineffective");
        layer.Set(cold, [flat, flat with { Radius = -1 }]);
        Assert.Equal([flat], layer.Of(cold));
        Assert.Same(look, cold.DrawnAppearance());

        layer.Set(cold, [flat with { Push = 1 }]);
        layer.SetStrength(cold, 0);
        Assert.Same(look, cold.DrawnAppearance());
        Assert.False(Assert.Single(cold.LookBulgeLayers).Drawn);
    }

    /// <summary>
    /// A layer's strength multiplies its pushes, rounded to its steps; a strength within the same step keeps the drawn look, and other layers
    /// keep their own strength.
    /// </summary>
    [Fact]
    public void StrengthScalesEachLayerInSteps()
    {
        var look = new CharacterAppearance { Race = GameRecord.Synthetic("1-test", FcsRecordType.Race, "Test race") };
        var cold = new CharacterCold { Appearance = look };
        var belly = Layer("belly");
        belly.Steps = 8;
        var weight = Layer("weight");
        var bump = new LookBulge("root", Vector3.Zero, 4, 2);
        belly.Set(cold, [bump]);
        weight.Set(cold, [bump with { Direction = Vector3.Zero }]);

        belly.SetStrength(cold, 0.3f);
        weight.SetStrength(cold, 0.35f);
        var drawn = cold.DrawnAppearance()!;
        Assert.Equal(0.25f, belly.StrengthOf(cold));
        Assert.Equal([bump with { Push = 0.5f }, bump with { Direction = Vector3.Zero, Push = 0.7f }], drawn.Bulges);

        belly.SetStrength(cold, 0.26f);
        Assert.Same(drawn, cold.DrawnAppearance());
        Assert.Equal([bump], belly.Of(cold));
        Assert.Equal([0.25f, 0.35f], cold.LookBulgeLayers.Select(l => l.Strength));
        Assert.Throws<ArgumentOutOfRangeException>(() => belly.SetStrength(cold, float.NaN));
    }

    /// <summary>
    /// Along its bone a bulge's offset, side and stretch turn with the bone's bind rotation; without it they stay in the model's axes.
    /// </summary>
    [Fact]
    public void AlongBoneTurnsWithTheBone()
    {
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);
        var rig = Rig(turn);
        var look = new CharacterAppearance { Race = GameRecord.Synthetic("1-test", FcsRecordType.Race, "Test race") };
        var arm = new LookBulge("root", Vector3.UnitZ, 1, 0.3f) { Direction = Vector3.UnitZ, Stretch = new Vector3(1, 1, 3), AlongBone = true };

        var placed = Assert.Single(MeshEdits.Place([arm], rig)!);
        Assert.Equal(Vector3.UnitY + Vector3.UnitX, placed.Centre, new VectorClose());
        Assert.Equal(Vector3.UnitX, placed.Forward, new VectorClose());
        Assert.True(OgreMeshBulge.Move(placed.Centre + Vector3.UnitX * 2, placed) != placed.Centre + Vector3.UnitX * 2);
        var ahead = placed.Centre + Vector3.UnitZ * 2;
        Assert.Equal(ahead, OgreMeshBulge.Move(ahead, placed with { Forward = Vector3.Zero }));

        var modelAxes = Assert.Single(MeshEdits.Place([arm with { AlongBone = false }], rig)!);
        Assert.Equal(Vector3.UnitY + Vector3.UnitZ, modelAxes.Centre);
        Assert.Equal(Quaternion.Identity, modelAxes.Axes);
    }

    /// <summary>
    /// Once a system of a mod faults in a world, that mod's layers are left out of the look the world draws, and diagnostics say so.
    /// </summary>
    [Fact]
    public void FaultedModsLayersAreNotDrawn()
    {
        var look = new CharacterAppearance { Race = GameRecord.Synthetic("1-test", FcsRecordType.Race, "Test race") };
        var cold = new CharacterCold { Appearance = look };
        var bump = new LookBulge("root", Vector3.Zero, 4, 1);
        Layer("faulty-mod").Set(cold, [bump]);
        Layer("steady-mod").Set(cold, [bump with { Push = -1 }]);

        var system = new IdleSystem();
        SimulationExtensions.Made(system, new SystemFactory("faulty-mod", "idle", default, _ => null));
        var faults = new ModSystemFaults();
        faults.Add(system);
        Assert.Equal([bump, bump with { Push = -1 }], cold.DrawnAppearance(faults)!.Bulges);

        faults.Fault(0, "test", new InvalidOperationException("test"));
        Assert.Equal([bump with { Push = -1 }], cold.DrawnAppearance(faults)!.Bulges);
        Assert.Equal([bump, bump with { Push = -1 }], cold.DrawnAppearance()!.Bulges);
    }

    /// <summary>
    /// <see cref="LookExtras.Bulges"/> from multiple mods merge in registration order, skip zero-push and reject invalid bulges without affecting
    /// other mods, prepend ahead of simulation <see cref="ModLookBulges"/> layers in <see cref="CharacterBulges.Draw"/>, survive faulted simulation
    /// mods, and survive <see cref="CharacterAppearance.WithoutHat"/>.
    /// </summary>
    [Fact]
    public void LookExtrasBulgesMergeAndStackAheadOfSimulationLayers()
    {
        var race = GameRecord.Synthetic("1-test-bulge-extras", FcsRecordType.Race, "Test race");
        var editorA = new LookBulge("Bip01 Spine", new Vector3(0, 0, 1), 3, 0.8f);
        var editorB = new LookBulge("Bip01 Pelvis", new Vector3(0, 0, -1), 2.5f, 0.5f) { Direction = -Vector3.UnitZ };
        var zeroPush = new LookBulge("Bip01 Spine", Vector3.Zero, 2, 0);
        var invalid = new LookBulge("Bip01 Spine", Vector3.Zero, -1, 1);
        var simLayer = new LookBulge("Bip01 Spine", Vector3.Zero, 4, 1.2f);

        try
        {
            ModLooks.AddExtras("mod-a", ctx => ctx.Race.StringId == race.StringId
                ? new LookExtras { Bulges = [editorA, zeroPush] }
                : null);
            ModLooks.AddExtras("mod-bad", ctx => ctx.Race.StringId == race.StringId
                ? new LookExtras { Bulges = [invalid] }
                : null);
            ModLooks.AddExtras("mod-b", ctx => ctx.Race.StringId == race.StringId
                ? new LookExtras { Bulges = [editorB] }
                : null);

            var merged = ModLooks.Merged(new LookExtrasContext(new FcsRecord(), race, false, null));
            Assert.NotNull(merged);
            Assert.Equal([editorA, editorB], merged.Bulges);

            var look = new CharacterAppearance { Race = race }.WithBulges(merged.Bulges);
            var cold = new CharacterCold { Appearance = look };

            // No simulation layers: DrawnAppearance returns the exact base look (zero allocation, keeps LookExtras.Bulges).
            Assert.Same(look, cold.DrawnAppearance());

            // Simulation layer appends after LookExtras.Bulges instead of replacing them.
            var sim = Layer("sim-mod");
            sim.Set(cold, [simLayer]);
            var combined = cold.DrawnAppearance()!;
            Assert.Equal([editorA, editorB, simLayer], combined.Bulges);

            // Hide Hats preserves both LookExtras.Bulges and simulation layers.
            Assert.Equal([editorA, editorB, simLayer], combined.WithoutHat(new GameDatabase(), "").Bulges);

            // Editor preview stacking keeps a draft's updated base shape and appends the live look's simulation layers on top.
            var draftLook = new CharacterAppearance { Race = race }.WithBulges([editorB]);
            Assert.Same(draftLook, draftLook.WithSimulationBulgesFrom(look));
            var previewed = draftLook.WithSimulationBulgesFrom(combined);
            Assert.Equal([editorB, simLayer], previewed.Bulges);

            // Faulting the simulation mod removes only its simulation layer while keeping LookExtras.Bulges.
            var system = new IdleSystem();
            SimulationExtensions.Made(system, new SystemFactory("sim-mod", "idle", default, _ => null));
            var faults = new ModSystemFaults();
            faults.Add(system);
            faults.Fault(0, "test", new InvalidOperationException("test"));
            Assert.Same(look, cold.DrawnAppearance(faults));
            Assert.Equal([editorA, editorB], cold.DrawnAppearance(faults)!.Bulges);
        }
        finally
        {
            ModLooks.Clear();
        }
    }

    /// <summary>
    /// <see cref="ModLookBulges.HideableInEditor"/> marks only that layer's simulation bulges as hideable in the editor preview: base
    /// <see cref="LookExtras.Bulges"/> and non-hideable simulation layers stay visible when hidden, and a character with no hideable layer keeps
    /// <see cref="CharacterAppearance.HasHideableBulges"/> false.
    /// </summary>
    [Fact]
    public void HideableInEditorFiltersOnlyMarkedSimulationLayers()
    {
        var baseA = new LookBulge("Bip01 Spine1", Vector3.Zero, 2, 0.25f);
        var baseEdited = new LookBulge("Bip01 Spine1", Vector3.Zero, 2, 0.75f);
        var perm = new LookBulge("Bip01 Spine2", Vector3.UnitZ, 2, 0.4f);
        var temp = new LookBulge("Bip01 Pelvis", Vector3.UnitZ, 3, 1.1f);

        var race = GameRecord.Synthetic("1-test-hideable", FcsRecordType.Race, "Test race");
        var baseLook = new CharacterAppearance { Race = race }.WithBulges([baseA]);
        var editedDraftLook = new CharacterAppearance { Race = race }.WithBulges([baseEdited]);

        var permLayer = Layer("perm_mod");
        var tempLayer = Layer("temp_mod");
        tempLayer.HideableInEditor = true;

        var cold = new CharacterCold { Appearance = baseLook };
        permLayer.Set(cold, [perm]);
        var nonHideableDrawn = cold.DrawnAppearance(null)!;
        Assert.False(nonHideableDrawn.HasHideableBulges);
        Assert.Equal([baseA, perm], nonHideableDrawn.Bulges);

        tempLayer.Set(cold, [temp]);
        var bothDrawn = cold.DrawnAppearance(null)!;
        Assert.True(bothDrawn.HasHideableBulges);
        Assert.Equal([baseA, perm, temp], bothDrawn.Bulges);

        // Opening the editor and moving a slider keeps all simulation layers by default, and hides only hideable ones when toggled off.
        var shownPreview = editedDraftLook.WithSimulationBulgesFrom(bothDrawn, hideHideable: false);
        Assert.True(shownPreview.HasHideableBulges);
        Assert.Equal([baseEdited, perm, temp], shownPreview.Bulges);

        var hiddenPreview = editedDraftLook.WithSimulationBulgesFrom(bothDrawn, hideHideable: true);
        Assert.False(hiddenPreview.HasHideableBulges);
        Assert.Equal([baseEdited, perm], hiddenPreview.Bulges);

        // Direct removal on the live look (animal / unedited fast path) drops only hideable layers too.
        var stripped = bothDrawn.WithoutHideableBulges();
        Assert.False(stripped.HasHideableBulges);
        Assert.Equal([baseA, perm], stripped.Bulges);

        // Multiplayer wire round-trip must preserve BaseBulgeCount and HideableBulges so a client editor neither doubles base bulges nor hides
        // the built-in Shapes toggle.
        using var writer = new WireWriter(1024);
        WireCodecs.For<CharacterAppearance>().Write(writer, bothDrawn);
        var reader = new WireReader();
        reader.Reset(writer.Written.ToArray());
        var replicated = WireCodecs.For<CharacterAppearance>().Read(reader);
        Assert.Equal(1, replicated.BaseBulgeCount);
        Assert.True(replicated.HasHideableBulges);
        Assert.Equal([baseEdited, perm, temp], editedDraftLook.WithSimulationBulgesFrom(replicated, hideHideable: false).Bulges);
        Assert.Equal([baseEdited, perm], editedDraftLook.WithSimulationBulgesFrom(replicated, hideHideable: true).Bulges);
    }

    /// <summary>
    /// <see cref="CharacterBulgeArena.BlendBulges"/> smoothly interpolates matched placements, fades removed and added bulges, and returns endpoints
    /// directly.
    /// </summary>
    [Fact]
    public void BlendBulgesInterpolatesMatchedAndFadesUnmatched()
    {
        var a = new MeshBulge(Vector3.UnitY, Vector3.UnitZ, 3, 0.2f);
        var aNext = a with { Push = 1.0f };
        var removed = new MeshBulge(Vector3.UnitX, Vector3.UnitX, 2, 0.6f);
        var added = new MeshBulge(-Vector3.UnitX, -Vector3.UnitX, 2, -0.8f);
        var from = new BulgeSequence([a, removed]);
        var to = new BulgeSequence([aNext, added]);

        Assert.Same(from, CharacterBulgeArena.BlendBulges(from, to, 0f));
        Assert.Same(to, CharacterBulgeArena.BlendBulges(from, to, 1f));

        var mid = CharacterBulgeArena.BlendBulges(from, to, 0.5f)!;
        Assert.Equal(3, mid.Items.Length);
        Assert.Equal(0.6f, mid.Items[0].Push, 4);
        Assert.Equal(-0.4f, mid.Items[1].Push, 4);
        Assert.Equal(0.3f, mid.Items[2].Push, 4);
    }

    /// <summary>
    /// <see cref="CharacterBulgeArena.TouchesPart"/> skips parts outside every bulge ellipsoid, and
    /// <see cref="CharacterBulgeArena.ExpandPickBoxes"/> widens boxes to cover every deformed vertex.
    /// </summary>
    [Fact]
    public void TouchesPartAndExpandPickBoxesCoverDeformedBounds()
    {
        var rawBulges = new[] { new MeshBulge(new Vector3(0, 10, 0), Vector3.UnitZ, 3, 1.5f) };
        var bulges = new BulgeSequence(rawBulges);
        Assert.False(CharacterBulgeArena.TouchesPart(new Vector3(-2, 0, -2), new Vector3(2, 3, 2), bulges));
        Assert.True(CharacterBulgeArena.TouchesPart(new Vector3(-2, 8, -2), new Vector3(2, 12, 2), bulges));

        var box = new PickBox(0, new Vector3(-2, 8, -2), new Vector3(2, 12, 2));
        var expanded = CharacterBulgeArena.ExpandPickBoxes([box], bulges)[0];
        Assert.True(expanded.Max.Z > box.Max.Z + 0.1f);

        // Every sample point inside the original box must still lie inside the expanded box after deformation.
        for (int ix = 0; ix <= 4; ix++)
            for (int iy = 0; iy <= 4; iy++)
                for (int iz = 0; iz <= 4; iz++)
                {
                    var p = new Vector3(
                        float.Lerp(box.Min.X, box.Max.X, ix / 4f),
                        float.Lerp(box.Min.Y, box.Max.Y, iy / 4f),
                        float.Lerp(box.Min.Z, box.Max.Z, iz / 4f));
                    var moved = OgreMeshBulge.Move(p, rawBulges[0]);
                    Assert.True(moved.X >= expanded.Min.X - 1e-4f && moved.X <= expanded.Max.X + 1e-4f);
                    Assert.True(moved.Y >= expanded.Min.Y - 1e-4f && moved.Y <= expanded.Max.Y + 1e-4f);
                    Assert.True(moved.Z >= expanded.Min.Z - 1e-4f && moved.Z <= expanded.Max.Z + 1e-4f);
                }
    }

    /// <summary>
    /// A tick system that does nothing.
    /// </summary>
    sealed class IdleSystem : ITickSystem;

    /// <summary>
    /// Vectors equal within a float's rounding.
    /// </summary>
    sealed class VectorClose : IEqualityComparer<Vector3>
    {
        /// <summary>
        /// Whether <paramref name="a"/> and <paramref name="b"/> are within 1e-5 of each other.
        /// </summary>
        public bool Equals(Vector3 a, Vector3 b) => Vector3.Distance(a, b) < 1e-5f;

        /// <summary>
        /// Every vector hashes alike, so only <see cref="Equals(Vector3, Vector3)"/> decides.
        /// </summary>
        public int GetHashCode(Vector3 v) => 0;
    }

    /// <summary>
    /// A rig of one bone, "root", one unit up and turned by <paramref name="turn"/>.
    /// </summary>
    static SkeletonRig Rig(Quaternion turn)
    {
        var skeleton = new OgreSkeleton();
        skeleton.Bones.Add(new OgreBone { Name = "root", Position = Vector3.UnitY, Orientation = turn });
        return new SkeletonRig(skeleton);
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
