using System.Collections.Concurrent;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Data.Ogre;
using Meitou.Game.Rendering.Characters;

namespace Meitou.Tests.Ogre;

public class HairFitTests
{
    static readonly Vector3 HeadOrigin = new(0f, 16.5f, 0f);
    static readonly HeadBounds StandardHead = HeadBounds.Default(HeadOrigin);

    [Fact]
    public void Full_closed_helmet_classifies_as_FullEnclosure_without_voxel_grid()
    {
        var center = HeadOrigin + StandardHead.SkullCenter;
        var helmet = BuildSphereShell(center, radius: 1.35f, latSteps: 14, lonSteps: 20, minLat: -MathF.PI * 0.48f, maxLat: MathF.PI * 0.48f);

        var sdf = HeadgearSdfBuilder.Build(helmet, StandardHead);

        Assert.NotNull(sdf);
        Assert.Equal(HeadgearKind.FullEnclosure, sdf.Kind);
        Assert.False(sdf.HasGrid);
    }

    [Fact]
    public void Upper_dome_hat_classifies_as_CrownOrHood_with_signed_clearance_and_open_exterior()
    {
        var center = HeadOrigin + StandardHead.SkullCenter;
        var hat = BuildSphereShell(center, radius: 1.35f, latSteps: 10, lonSteps: 20, minLat: 0.22f, maxLat: MathF.PI * 0.5f);

        var sdf = HeadgearSdfBuilder.Build(hat, StandardHead);

        Assert.NotNull(sdf);
        Assert.Equal(HeadgearKind.CrownOrHood, sdf.Kind);
        Assert.True(sdf.HasGrid);

        // Point poking out the top of the crown is strictly negative.
        var pokingTop = StandardHead.SkullCenter + new Vector3(0f, 1.85f, 0f);
        Assert.True(sdf.Sample(pokingTop) < -0.25f, $"expected negative SDF above crown, got {sdf.Sample(pokingTop)}");

        // Point inside the crown within the 1.0 cm safety margin is also negative.
        var tooCloseInner = StandardHead.SkullCenter + new Vector3(0f, 1.30f, 0f);
        Assert.True(sdf.Sample(tooCloseInner) < 0f, $"expected negative SDF inside margin, got {sdf.Sample(tooCloseInner)}");

        // Point well inside the cavity beneath the hat is positive.
        var safeInner = StandardHead.SkullCenter + new Vector3(0f, 0.70f, 0f);
        Assert.True(sdf.Sample(safeInner) > 0f, $"expected positive SDF in safe cavity, got {sdf.Sample(safeInner)}");

        // Point hanging freely outside the open bottom/back (ponytail) is positive.
        var ponytail = StandardHead.SkullCenter + new Vector3(0f, -0.80f, -1.20f);
        Assert.True(sdf.Sample(ponytail) > 0f, $"expected positive SDF for exterior ponytail, got {sdf.Sample(ponytail)}");
    }

    [Fact]
    public void Front_eye_visor_classifies_as_FaceAccessory()
    {
        var center = HeadOrigin + StandardHead.SkullCenter;
        var visor = BuildFrontBand(center + new Vector3(0f, -0.10f, 1.15f), halfWidth: 0.65f, halfHeight: 0.22f);

        var sdf = HeadgearSdfBuilder.Build(visor, StandardHead);

        Assert.NotNull(sdf);
        Assert.Equal(HeadgearKind.FaceAccessory, sdf.Kind);
        Assert.True(sdf.HasGrid);
    }

    [Fact]
    public void HairDeformer_compresses_poking_crown_preserves_ponytail_uvs_weights_and_sets_interior_ao()
    {
        var center = HeadOrigin + StandardHead.SkullCenter;
        var hat = BuildSphereShell(center, radius: 1.45f, latSteps: 10, lonSteps: 20, minLat: 0.22f, maxLat: MathF.PI * 0.5f);
        var sdf = HeadgearSdfBuilder.Build(hat, StandardHead)!;

        // Triangle 0: spiky crown tuft poking out above the hat dome (radius ~1.95 from skull centre).
        // Triangle 1: hanging ponytail well below the rim in open air.
        var crownTip = center + new Vector3(0f, 1.95f, 0f);
        var crownLeft = center + new Vector3(-0.20f, 1.75f, 0f);
        var crownRight = center + new Vector3(0.20f, 1.75f, 0f);
        var tailTop = center + new Vector3(0f, -0.75f, -1.25f);
        var tailMid = center + new Vector3(-0.15f, -1.35f, -1.35f);
        var tailEnd = center + new Vector3(0.15f, -1.35f, -1.35f);

        var positions = new[] { crownTip, crownLeft, crownRight, tailTop, tailMid, tailEnd };
        var normals = new[] { Vector3.UnitY, Vector3.UnitY, Vector3.UnitY, -Vector3.UnitZ, -Vector3.UnitZ, -Vector3.UnitZ };
        var uvs = new[] { new Vector2(0.1f, 0.2f), new Vector2(0.3f, 0.4f), new Vector2(0.5f, 0.6f), new Vector2(0.7f, 0.8f), new Vector2(0.2f, 0.9f), new Vector2(0.8f, 0.1f) };
        var hair = BuildSkinnedMesh(positions, normals, uvs, [0, 1, 2, 3, 4, 5], boneIndex: 7);

        var result = HairDeformer.Deform(hair, sdf, StandardHead);

        Assert.True(result.MovedVertices >= 3);
        Assert.NotNull(result.AoByBlock);

        var vd = hair.SubMeshes[0].VertexData!;
        var deformed = vd.ReadPositions()!;
        var ao = result.AoByBlock[vd];

        // Crown spike pushed cleanly inside the hat's safe surface (radius < 1.45 - margin).
        float deformedTipDist = Vector3.Distance(deformed[0], center);
        Assert.True(deformedTipDist < 1.35f, $"crown tip should compress beneath hat shell, dist={deformedTipDist}");
        Assert.True(sdf.Sample(deformed[0] - HeadOrigin) >= -0.05f, $"crown tip still penetrating SDF: {sdf.Sample(deformed[0] - HeadOrigin)}");

        // Exterior ponytail untouched.
        Assert.Equal(tailTop, deformed[3]);
        Assert.Equal(tailMid, deformed[4]);
        Assert.Equal(tailEnd, deformed[5]);

        // Interior AO darkens compressed crown vertices while leaving exterior ponytail at 1.0.
        Assert.True(ao[0] < 0.85f, $"expected interior AO darkening on compressed tip, got {ao[0]}");
        Assert.Equal(1f, ao[3]);
        Assert.Equal(1f, ao[4]);
        Assert.Equal(1f, ao[5]);

        // UVs and bone skinning weights stay untouched.
        var readUv = vd.ReadFloats(vd.Find(OgreVertexSemantic.TextureCoordinates)!)!;
        for (int i = 0; i < uvs.Length; i++)
        {
            Assert.Equal(uvs[i].X, readUv[i * 2], 5);
            Assert.Equal(uvs[i].Y, readUv[i * 2 + 1], 5);
        }

        Assert.Equal(positions.Length, hair.SubMeshes[0].BoneAssignments.Count);
        Assert.All(hair.SubMeshes[0].BoneAssignments, a =>
        {
            Assert.Equal((ushort)7, a.BoneIndex);
            Assert.Equal(1f, a.Weight);
        });
    }

    [Fact]
    public void HairDeformer_clamps_pushed_vertices_outside_skull_without_popping_embedded_roots()
    {
        var center = HeadOrigin + StandardHead.SkullCenter;
        // Tight visor sitting on the front forehead/face area so pushing hair inward pushes toward the skull face.
        var visor = BuildFrontBand(center + new Vector3(0f, -0.05f, StandardHead.SkullRadii.Z + 0.04f), halfWidth: 0.90f, halfHeight: 0.45f);
        var sdf = HeadgearSdfBuilder.Build(visor, StandardHead, marginOverride: 0.35f)!;

        // Vertex 0: forehead bang outside skull intersecting the visor.
        // Vertex 1: embedded scalp root authored slightly inside the skull ellipsoid.
        // Vertex 2: exterior vertex far away.
        var bang = center + new Vector3(0f, -0.05f, StandardHead.SkullRadii.Z + 0.02f);
        var embeddedRoot = center + new Vector3(0f, -0.05f, StandardHead.SkullRadii.Z * 0.70f);
        var distant = center + new Vector3(0f, -1.50f, -1.50f);

        var hair = BuildSkinnedMesh([bang, embeddedRoot, distant], [Vector3.UnitZ, Vector3.UnitZ, -Vector3.UnitZ],
            [Vector2.Zero, Vector2.Zero, Vector2.Zero], [0, 1, 2], boneIndex: 7);

        _ = HairDeformer.Deform(hair, sdf, StandardHead, smoothRings: 0);

        var deformed = hair.SubMeshes[0].VertexData!.ReadPositions()!;
        var invRadii = Vector3.One / StandardHead.SkullRadii;

        // Displaced forehead bang must remain on or outside the skull ellipsoid (r >= 0.999).
        float bangR = ((deformed[0] - center) * invRadii).Length();
        Assert.True(bangR >= 0.99f, $"bang clipped into skull face: ellipsoid r={bangR}");

        // Embedded root must not pop outward past its original skull depth.
        float origRootR = ((embeddedRoot - center) * invRadii).Length();
        float newRootR = ((deformed[1] - center) * invRadii).Length();
        Assert.True(newRootR <= origRootR + 0.01f, $"embedded scalp root popped outward: {origRootR} -> {newRootR}");
    }

    [Fact]
    public void HeadBounds_FromBody_respects_pose_morph_deltas()
    {
        var center = HeadOrigin + new Vector3(0f, 0.90f, 0.10f);
        var body = BuildSphereShell(center, radius: 0.85f, latSteps: 8, lonSteps: 12, minLat: -MathF.PI * 0.45f, maxLat: MathF.PI * 0.45f,
            boneIndex: 5);

        // Add a pose morph that expands every vertex outward along +X/-X by 0.25 units.
        var pose = new OgrePose { Name = "bone_wide_head", Target = 1 };
        var pts = body.SubMeshes[0].VertexData!.ReadPositions()!;
        for (uint i = 0; i < pts.Length; i++)
            pose.Vertices.Add(new OgrePoseVertex(i, new Vector3(MathF.Sign(pts[i].X) * 0.30f, 0f, 0f), Vector3.Zero));
        body.Poses.Add(pose);

        var neutral = HeadBounds.FromBody(body, HeadOrigin, b => b == 5);
        var morphed = HeadBounds.FromBody(body, HeadOrigin, b => b == 5, new Dictionary<string, float> { ["bone_wide_head"] = 1.0f });

        Assert.True(morphed.SkullRadii.X > neutral.SkullRadii.X + 0.05f,
            $"expected morphed skull X radius > neutral: {morphed.SkullRadii.X} vs {neutral.SkullRadii.X}");
    }

    [Fact]
    public void HeadMorphHash_is_zero_when_neutral_stable_within_quantization_and_distinct_on_morph_change()
    {
        var db = BuildMinimalDatabase(hatHidesHair: true, out var characterId);
        var neutral = CharacterAppearance.Build(db, ".", characterId);
        var jitter = CharacterAppearance.Build(db, ".", characterId);
        jitter.PoseWeights["bone_wide_jaw"] = 0.01f;   // rounds to 0.00 at 0.05 quantization

        var boneScaled = CharacterAppearance.Build(db, ".", characterId);
        boneScaled.Shape = new CharacterShapeInput
        {
            Sliders = new Dictionary<string, float> { ["Head size"] = 140f, ["Head shape"] = 70f, ["Jaw"] = 135f },
        };

        var morphedA = CharacterAppearance.Build(db, ".", characterId);
        morphedA.PoseWeights["bone_wide_jaw"] = 0.41f;  // rounds to 0.40

        var morphedB = CharacterAppearance.Build(db, ".", characterId);
        morphedB.PoseWeights["bone_wide_jaw"] = 0.42f;  // also rounds to 0.40

        var morphedC = CharacterAppearance.Build(db, ".", characterId);
        morphedC.PoseWeights["bone_wide_jaw"] = 0.70f;  // distinct bucket

        Assert.Equal(0UL, HairFit.ComputeHeadMorphHash(neutral));
        Assert.Equal(0UL, HairFit.ComputeHeadMorphHash(jitter));
        Assert.Equal(0UL, HairFit.ComputeHeadMorphHash(boneScaled));
        ulong hA = HairFit.ComputeHeadMorphHash(morphedA);
        ulong hB = HairFit.ComputeHeadMorphHash(morphedB);
        ulong hC = HairFit.ComputeHeadMorphHash(morphedC);
        Assert.NotEqual(0UL, hA);
        Assert.Equal(hA, hB);
        Assert.NotEqual(hA, hC);
    }

    [Fact]
    public void CharacterAppearance_preserves_HiddenHair_when_hat_sets_hide_hair_true()
    {
        var db = BuildMinimalDatabase(hatHidesHair: true, out var characterId);

        var look = CharacterAppearance.Build(db, ".", characterId);

        Assert.Null(look.Hair);
        Assert.NotNull(look.HiddenHair);
        Assert.NotNull(look.HiddenHairPart);
        Assert.Equal("hair_test.mesh", look.HiddenHairPart.Mesh);
        Assert.DoesNotContain(look.Parts, p => p.Record == look.HiddenHair);

        // Derived looks (SeveredHead) must retain HiddenHair via CopyLook().
        var head = look.SeveredHead();
        Assert.Same(look.HiddenHair, head.HiddenHair);
        Assert.Same(look.HiddenHairPart, head.HiddenHairPart);
    }

    [Fact]
    public void Wide_brimmed_conical_hat_classifies_as_CrownOrHood_not_FullEnclosure()
    {
        var center = HeadOrigin + StandardHead.SkullCenter;
        // Conical straw/iron hat: apex above skull (+1.9), wide drooping brim reaching radius 3.2 down to y = -0.35 (below eye level).
        var cone = BuildConicalHat(center, apexY: 1.90f, brimY: -0.35f, brimRadius: 3.20f, rings: 8, segments: 24);

        var sdf = HeadgearSdfBuilder.Build(cone, StandardHead);

        Assert.NotNull(sdf);
        Assert.Equal(HeadgearKind.CrownOrHood, sdf.Kind);
        Assert.True(sdf.HasGrid);
    }

    [Fact]
    public void Open_face_hood_covering_sides_and_neck_classifies_as_CrownOrHood()
    {
        var center = HeadOrigin + StandardHead.SkullCenter;
        // Hood wrapping crown, back, both sides/ears and neck down to -0.50 lat, leaving forward face cone open (|azimuth| < 50 deg).
        var hood = BuildOpenFaceHood(center, radius: 1.30f, latSteps: 12, lonSteps: 24, openHalfAngle: 0.90f);

        var sdf = HeadgearSdfBuilder.Build(hood, StandardHead);

        Assert.NotNull(sdf);
        Assert.Equal(HeadgearKind.CrownOrHood, sdf.Kind);
        Assert.True(sdf.HasGrid);
    }

    [Fact]
    public void HairFit_Resolve_loads_mixed_case_mesh_paths_on_case_sensitive_filesystems()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "MeitouHairFit_" + Guid.NewGuid().ToString("N"));
        string mixedDir = Path.Combine(tempRoot, "KenshiData", "ArmourMeshes");
        Directory.CreateDirectory(mixedDir);
        bool prev = HairFit.Enabled;
        try
        {
            HairFit.Enabled = true;
            string hatFile = Path.Combine(mixedDir, "StrawHat_MixedCase.mesh");
            string bodyFile = Path.Combine(mixedDir, "HumanMale_MixedCase.mesh");

            var center = HeadOrigin + StandardHead.SkullCenter;
            var cone = BuildConicalHat(center, apexY: 1.90f, brimY: -0.20f, brimRadius: 2.80f, rings: 6, segments: 18);
            var body = BuildSphereShell(center, radius: 0.90f, latSteps: 6, lonSteps: 10, minLat: -MathF.PI * 0.45f, maxLat: MathF.PI * 0.45f);
            File.WriteAllBytes(hatFile, SerializeSimpleOgreMesh(cone));
            File.WriteAllBytes(bodyFile, SerializeSimpleOgreMesh(body));

            var db = BuildMinimalDatabase(hatHidesHair: true, out var characterId);
            var look = CharacterAppearance.Build(db, tempRoot, characterId);
            var skel = new OgreSkeleton();
            skel.Bones.Add(new OgreBone { Handle = 0, Name = "Bip01 Head", Position = HeadOrigin, Orientation = Quaternion.Identity, Scale = Vector3.One });
            var rig = new SkeletonRig(skel);

            var decision = HairFit.Resolve(look, rig, bodyFile, name => name == "straw_hat.mesh" ? hatFile : null);

            Assert.NotNull(decision.Fit);
            Assert.Same(look.HiddenHair, decision.EffectiveHair);
            Assert.Same(look.HiddenHairPart, decision.RestoredPart);
            Assert.Equal(hatFile, decision.Fit.HeadgearPath);
            Assert.Equal(bodyFile, decision.Fit.BodyPath);
        }
        finally
        {
            HairFit.Enabled = prev;
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void HairDeformer_clamps_forehead_bangs_outside_morphed_HeadSurface_bulge()
    {
        var center = HeadOrigin + StandardHead.SkullCenter;
        var body = BuildSphereShell(center, radius: 0.85f, latSteps: 10, lonSteps: 16, minLat: -MathF.PI * 0.45f, maxLat: MathF.PI * 0.45f,
            boneIndex: 5);

        // Morph a pronounced forehead bulge forward past the symmetric ellipsoid radius.
        var pose = new OgrePose { Name = "bone_forehead_bulge", Target = 1 };
        var pts = body.SubMeshes[0].VertexData!.ReadPositions()!;
        for (uint i = 0; i < pts.Length; i++)
        {
            var rel = pts[i] - center;
            if (rel.Z > 0.45f && rel.Y > 0.10f)
                pose.Vertices.Add(new OgrePoseVertex(i, new Vector3(0f, 0f, 0.25f), Vector3.Zero));
        }

        body.Poses.Add(pose);
        var poses = new Dictionary<string, float> { ["bone_forehead_bulge"] = 1.0f };
        var bounds = HeadBounds.FromBody(body, HeadOrigin, b => b == 5, poses);
        var surface = HeadSurface.FromBody(body, HeadOrigin, b => b == 5, poses, bounds.SkullCenter);
        Assert.NotNull(surface);

        // Snug crown hat that pushes forehead bangs inward toward the protruding forehead bulge.
        var hat = BuildSphereShell(center, radius: 1.25f, latSteps: 10, lonSteps: 20, minLat: 0.15f, maxLat: MathF.PI * 0.5f);
        var sdf = HeadgearSdfBuilder.Build(hat, bounds)!;

        var bang = center + new Vector3(0f, 0.32f, 1.18f);
        var embeddedRoot = center + new Vector3(0f, 0.32f, 0.50f);
        var distant = center + new Vector3(0f, -1.20f, -1.20f);
        var hair = BuildSkinnedMesh([bang, embeddedRoot, distant], [Vector3.UnitZ, Vector3.UnitZ, -Vector3.UnitZ],
            [Vector2.Zero, Vector2.Zero, Vector2.Zero], [0, 1, 2], boneIndex: 7);

        _ = HairDeformer.Deform(hair, sdf, bounds, surface, smoothRings: 0);

        var deformed = hair.SubMeshes[0].VertexData!.ReadPositions()!;
        var stamps = surface.CreateScratch();
        int stamp = 0;

        float bangDepth = surface.SignedDepth(deformed[0] - HeadOrigin, stamps, ref stamp, out _, out _);
        Assert.True(bangDepth >= 0.045f, $"forehead bang clipped into morphed HeadSurface bulge: depth={bangDepth}");

        float origRootDepth = surface.SignedDepth(embeddedRoot - HeadOrigin, stamps, ref stamp, out _, out _);
        float newRootDepth = surface.SignedDepth(deformed[1] - HeadOrigin, stamps, ref stamp, out _, out _);
        Assert.True(newRootDepth <= origRootDepth + 0.01f, $"embedded root popped outward: {origRootDepth} -> {newRootDepth}");
    }

    [Fact]
    public void HairDeformer_lifts_bowing_triangle_midpoint_above_curved_forehead()
    {
        var center = HeadOrigin + StandardHead.SkullCenter;
        var body = BuildSphereShell(center, radius: 0.90f, latSteps: 12, lonSteps: 20, minLat: -MathF.PI * 0.45f, maxLat: MathF.PI * 0.45f,
            boneIndex: 5);
        var bounds = HeadBounds.FromBody(body, HeadOrigin, b => b == 5);
        var surface = HeadSurface.FromBody(body, HeadOrigin, b => b == 5, skullCenterHint: bounds.SkullCenter);
        Assert.NotNull(surface);

        // Tight crown dome compresses a wide hair-card triangle spanning across the curved forehead.
        var hat = BuildSphereShell(center, radius: 1.00f, latSteps: 10, lonSteps: 20, minLat: 0.10f, maxLat: MathF.PI * 0.5f);
        var sdf = HeadgearSdfBuilder.Build(hat, bounds)!;

        var leftBang = center + new Vector3(-0.52f, 0.25f, 0.90f);
        var rightBang = center + new Vector3(0.52f, 0.25f, 0.90f);
        var topBang = center + new Vector3(0.00f, 0.55f, 0.88f);
        var hair = BuildSkinnedMesh([leftBang, rightBang, topBang], [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ],
            [Vector2.Zero, Vector2.UnitX, Vector2.UnitY], [0, 1, 2], boneIndex: 7);

        _ = HairDeformer.Deform(hair, sdf, bounds, surface, smoothRings: 0);

        var deformed = hair.SubMeshes[0].VertexData!.ReadPositions()!;
        var stamps = surface.CreateScratch();
        int stamp = 0;

        var edgeMid = (deformed[0] + deformed[1]) * 0.5f - HeadOrigin;
        var centroid = (deformed[0] + deformed[1] + deformed[2]) * (1f / 3f) - HeadOrigin;
        float edgeDepth = surface.SignedDepth(edgeMid, stamps, ref stamp, out _, out _);
        float centroidDepth = surface.SignedDepth(centroid, stamps, ref stamp, out _, out _);

        Assert.True(edgeDepth > 0f, $"wide forehead hair-card edge bowed into skin: depth={edgeDepth}");
        Assert.True(centroidDepth > 0f, $"wide forehead hair-card centroid bowed into skin: depth={centroidDepth}");
    }

    [Fact]
    public void Ashland_style_hat_with_goggles_and_open_chin_classifies_as_CrownOrHood()
    {
        var center = HeadOrigin + StandardHead.SkullCenter;
        var hat = BuildSphereShell(center, radius: 1.35f, latSteps: 10, lonSteps: 20, minLat: 0.20f, maxLat: MathF.PI * 0.5f);
        var goggles = BuildFrontBand(center + new Vector3(0f, 0.04f, 1.12f), halfWidth: 0.72f, halfHeight: 0.24f);
        hat.SubMeshes.Add(goggles.SubMeshes[0]);

        var sdf = HeadgearSdfBuilder.Build(hat, StandardHead);

        Assert.NotNull(sdf);
        Assert.Equal(HeadgearKind.CrownOrHood, sdf.Kind);
        Assert.True(sdf.HasGrid);
    }

    [Fact]
    public void Open_chin_ninja_wrap_and_open_back_face_mask_classify_as_CrownOrHood()
    {
        var center = HeadOrigin + StandardHead.SkullCenter;

        // Ninja-wrap archetype: covers crown, back, and upper nose strip, leaving mouth/chin (lat < -0.14) open.
        var ninjaWrap = BuildZoneFilteredSphere(center, radius: 1.25f, latSteps: 14, lonSteps: 24,
            keep: dir => !(dir.Z >= 0.40f && dir.Y < -0.10f));
        var ninjaSdf = HeadgearSdfBuilder.Build(ninjaWrap, StandardHead);
        Assert.NotNull(ninjaSdf);
        Assert.Equal(HeadgearKind.CrownOrHood, ninjaSdf.Kind);

        // Skeleton-mask archetype: covers front face and top brow, leaving the back of the skull (dir.Z < -0.15) open.
        var skeletonMask = BuildZoneFilteredSphere(center, radius: 1.25f, latSteps: 14, lonSteps: 24,
            keep: dir => dir.Z >= -0.10f || dir.Y > 0.35f);
        var skelSdf = HeadgearSdfBuilder.Build(skeletonMask, StandardHead);
        Assert.NotNull(skelSdf);
        Assert.Equal(HeadgearKind.CrownOrHood, skelSdf.Kind);

        // Tagelmust archetype: covers upper cranium, mouth/chin, and back of head with an open eye slit -> still FullEnclosure.
        var tagelmust = BuildZoneFilteredSphere(center, radius: 1.25f, latSteps: 14, lonSteps: 24,
            keep: dir => !(dir.Z >= 0.50f && dir.Y >= -0.06f && dir.Y <= 0.12f));
        var tagelSdf = HeadgearSdfBuilder.Build(tagelmust, StandardHead);
        Assert.NotNull(tagelSdf);
        Assert.Equal(HeadgearKind.FullEnclosure, tagelSdf.Kind);
    }

    [Fact]
    public void HairDeformer_compresses_tall_mohawk_spikes_beyond_sdf_grid_bounds()
    {
        var center = HeadOrigin + StandardHead.SkullCenter;
        var body = BuildSphereShell(center, radius: 0.88f, latSteps: 10, lonSteps: 16, minLat: -MathF.PI * 0.45f, maxLat: MathF.PI * 0.45f,
            boneIndex: 5);
        var bounds = HeadBounds.FromBody(body, HeadOrigin, b => b == 5);
        var surface = HeadSurface.FromBody(body, HeadOrigin, b => b == 5, skullCenterHint: bounds.SkullCenter);
        Assert.NotNull(surface);

        // Open-face helmet covering crown and back down to nape (lat >= -0.35), leaving front face open.
        var helmet = BuildZoneFilteredSphere(center, radius: 1.20f, latSteps: 12, lonSteps: 24,
            keep: dir => dir.Y >= -0.35f && !(dir.Z >= 0.50f && dir.Y < 0.25f));
        var sdf = HeadgearSdfBuilder.Build(helmet, bounds)!;
        Assert.Equal(HeadgearKind.CrownOrHood, sdf.Kind);

        // Tall mohawk spikes sticking 3.4 units out the back/top (far past the ±2.2 SDF voxel box), plus a hanging neck ponytail below the rim.
        var backSpike = center + new Vector3(0f, 0.20f, -3.35f);
        var topSpike = center + new Vector3(0f, 2.85f, -1.75f);
        var spikeBase = center + new Vector3(0f, 0.30f, -1.05f);
        var neckTail0 = center + new Vector3(0f, -1.45f, -1.25f);
        var neckTail1 = center + new Vector3(-0.12f, -1.95f, -1.35f);
        var neckTail2 = center + new Vector3(0.12f, -1.95f, -1.35f);

        Assert.True(sdf.Sample(backSpike - HeadOrigin) < -1.0f,
            $"exterior spike beyond voxel bounds should sample deeply negative, got {sdf.Sample(backSpike - HeadOrigin)}");

        var hair = BuildSkinnedMesh([backSpike, topSpike, spikeBase, neckTail0, neckTail1, neckTail2],
            [-Vector3.UnitZ, Vector3.UnitY, -Vector3.UnitZ, -Vector3.UnitZ, -Vector3.UnitZ, -Vector3.UnitZ],
            [Vector2.Zero, Vector2.UnitX, Vector2.UnitY, Vector2.Zero, Vector2.UnitX, Vector2.UnitY],
            [0, 1, 2, 3, 4, 5], boneIndex: 7);

        _ = HairDeformer.Deform(hair, sdf, bounds, surface, smoothRings: 1);

        var deformed = hair.SubMeshes[0].VertexData!.ReadPositions()!;
        Assert.True(Vector3.Distance(deformed[0], center) < 1.18f,
            $"back mohawk spike still pokes outside helmet: r={Vector3.Distance(deformed[0], center)}");
        Assert.True(Vector3.Distance(deformed[1], center) < 1.18f,
            $"top mohawk spike still pokes outside helmet: r={Vector3.Distance(deformed[1], center)}");
        Assert.Equal(neckTail0, deformed[3]);
        Assert.Equal(neckTail1, deformed[4]);
        Assert.Equal(neckTail2, deformed[5]);
    }

    [Fact]
    public void HairDeformer_tucks_hair_behind_snug_brow_and_back_plates_without_rim_bridging()
    {
        var center = HeadOrigin + StandardHead.SkullCenter;
        var body = BuildSphereShell(center, radius: 0.90f, latSteps: 12, lonSteps: 20, minLat: -MathF.PI * 0.45f, maxLat: MathF.PI * 0.45f,
            boneIndex: 5);
        var bounds = HeadBounds.FromBody(body, HeadOrigin, b => b == 5);
        var surface = HeadSurface.FromBody(body, HeadOrigin, b => b == 5, skullCenterHint: bounds.SkullCenter);
        Assert.NotNull(surface);

        // Snug helmet/band sitting only 4 mm (0.04 units) outside the 0.90 skull over the front brow (dir.Y >= 0.18) and rear band (dir.Y >= -0.18).
        var helmet = BuildZoneFilteredSphere(center, radius: 0.94f, latSteps: 14, lonSteps: 24,
            keep: dir => dir.Y >= 0.18f || (dir.Z < 0f && dir.Y >= -0.18f));
        var sdf = HeadgearSdfBuilder.Build(helmet, bounds)!;
        Assert.Equal(HeadgearKind.CrownOrHood, sdf.Kind);

        // Triangle 0: brow-plate hair (covered by snug 0.94 brow plate) + open bang below the brow opening.
        var browCovered = center + Vector3.Normalize(new Vector3(0f, 0.32f, 0.95f)) * 1.02f;
        var browSide = center + Vector3.Normalize(new Vector3(0.20f, 0.32f, 0.93f)) * 1.02f;
        var openBang = center + Vector3.Normalize(new Vector3(0f, -0.02f, 1.00f)) * 0.97f;

        // Triangle 1: long rear hair card crossing the lower rim of the tight 0.94 rear band (top inside band, bottom hanging below rim).
        var rearTop = center + Vector3.Normalize(new Vector3(0f, 0.25f, -0.97f)) * 1.00f;
        var rearTopSide = center + Vector3.Normalize(new Vector3(0.15f, 0.25f, -0.96f)) * 1.00f;
        var rearNeck = center + Vector3.Normalize(new Vector3(0f, -0.32f, -0.95f)) * 1.08f;

        var hair = BuildSkinnedMesh([browCovered, browSide, openBang, rearTop, rearTopSide, rearNeck],
            [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ, -Vector3.UnitZ, -Vector3.UnitZ, -Vector3.UnitZ],
            [Vector2.Zero, Vector2.UnitX, Vector2.UnitY, Vector2.Zero, Vector2.UnitX, Vector2.UnitY],
            [0, 1, 2, 3, 4, 5], boneIndex: 7);

        _ = HairDeformer.Deform(hair, sdf, bounds, surface, smoothRings: 1);

        var deformed = hair.SubMeshes[0].VertexData!.ReadPositions()!;
        var stamps = surface.CreateScratch();
        int stamp = 0;

        // Brow-plate vertex must tuck cleanly inside the snug 0.94 metal plate without poking through.
        Assert.True(Vector3.Distance(deformed[0], center) < 0.92f,
            $"hair poked through snug brow plate: r={Vector3.Distance(deformed[0], center)}");

        // Open bang below the brow opening must remain strictly outside visible forehead skin.
        float openBangDepth = surface.SignedDepth(deformed[2] - HeadOrigin, stamps, ref stamp, out _, out _);
        Assert.True(openBangDepth >= 0.045f, $"open bang below brow rim clipped into forehead skin: depth={openBangDepth}");

        // Rear ribbon crossing the lower rear plate must tuck its midpoint inside the 0.94 rear plate while neck tip stays outside neck skin.
        var rearMid = (deformed[3] + deformed[5]) * 0.5f;
        Assert.True(Vector3.Distance(rearMid, center) < 0.935f,
            $"rear ribbon midpoint bridged outside snug rear band: r={Vector3.Distance(rearMid, center)}");
        float neckDepth = surface.SignedDepth(deformed[5] - HeadOrigin, stamps, ref stamp, out _, out _);
        Assert.True(neckDepth >= 0.04f, $"neck hair clipped into visible neck skin: depth={neckDepth}");
    }

    [Fact]
    public void HairDeformer_does_not_tuck_temple_hair_into_head_behind_thin_goggle_strap_on_crown_hat()
    {
        var center = HeadOrigin + StandardHead.SkullCenter;
        var body = BuildSphereShell(center, radius: 0.90f, latSteps: 12, lonSteps: 20, minLat: -MathF.PI * 0.45f, maxLat: MathF.PI * 0.45f,
            boneIndex: 5);
        var bounds = HeadBounds.FromBody(body, HeadOrigin, b => b == 5);
        var surface = HeadSurface.FromBody(body, HeadOrigin, b => b == 5, skullCenterHint: bounds.SkullCenter);
        Assert.NotNull(surface);

        // Crown hat with a snug 0.94 upper dome plus a thin horizontal goggle temple strap (0.93 radius, ~5 mm tall) along the side of the head.
        var hat = BuildZoneFilteredSphere(center, radius: 0.94f, latSteps: 14, lonSteps: 24, keep: dir => dir.Y >= 0.42f);
        var strap = BuildSideStrap(center, radius: 0.93f, halfHeight: 0.025f, minAz: 0.25f, maxAz: 1.85f, segments: 12);
        hat.SubMeshes.Add(strap.SubMeshes[0]);
        var sdf = HeadgearSdfBuilder.Build(hat, bounds)!;
        Assert.Equal(HeadgearKind.CrownOrHood, sdf.Kind);

        // Triangle 0: crown hair covered by the broad 0.94 upper dome.
        var crown0 = center + Vector3.Normalize(new Vector3(0f, 0.90f, 0.44f)) * 1.02f;
        var crown1 = center + Vector3.Normalize(new Vector3(0.18f, 0.90f, 0.40f)) * 1.02f;
        var crown2 = center + Vector3.Normalize(new Vector3(-0.18f, 0.90f, 0.40f)) * 1.02f;

        // Triangle 1: long temple hair lock crossing directly over the thin horizontal goggle strap on the side of the face.
        var templeOnStrap = center + Vector3.Normalize(new Vector3(0.95f, 0.00f, 0.31f)) * 0.99f;
        var templeAbove = center + Vector3.Normalize(new Vector3(0.95f, 0.14f, 0.28f)) * 0.99f;
        var templeBelow = center + Vector3.Normalize(new Vector3(0.95f, -0.22f, 0.22f)) * 0.99f;

        var hair = BuildSkinnedMesh([crown0, crown1, crown2, templeOnStrap, templeAbove, templeBelow],
            [Vector3.UnitY, Vector3.UnitY, Vector3.UnitY, Vector3.UnitX, Vector3.UnitX, Vector3.UnitX],
            [Vector2.Zero, Vector2.UnitX, Vector2.UnitY, Vector2.Zero, Vector2.UnitX, Vector2.UnitY],
            [0, 1, 2, 3, 4, 5], boneIndex: 7);

        _ = HairDeformer.Deform(hair, sdf, bounds, surface, smoothRings: 1);

        var deformed = hair.SubMeshes[0].VertexData!.ReadPositions()!;
        var stamps = surface.CreateScratch();
        int stamp = 0;

        // Broad snug crown dome still tucks crown hair strictly inside the 0.94 shell.
        Assert.True(Vector3.Distance(deformed[0], center) < 0.92f,
            $"crown hair poked through broad snug dome: r={Vector3.Distance(deformed[0], center)}");

        // Temple hair lock crossing the thin goggle strap must stay strictly outside visible temple skin (never pushed inside the head).
        float templeDepth = surface.SignedDepth(deformed[3] - HeadOrigin, stamps, ref stamp, out _, out _);
        Assert.True(templeDepth >= 0.045f, $"temple hair near thin goggle strap sank into head: depth={templeDepth}");
    }

    [Fact]
    public void HairDeformer_feathers_rim_transition_smoothly_over_multiple_rings_without_skin_clipping()
    {
        var center = HeadOrigin + StandardHead.SkullCenter;
        var body = BuildSphereShell(center, radius: 0.90f, latSteps: 12, lonSteps: 20, minLat: -MathF.PI * 0.45f, maxLat: MathF.PI * 0.45f,
            boneIndex: 5);
        var bounds = HeadBounds.FromBody(body, HeadOrigin, b => b == 5);
        var surface = HeadSurface.FromBody(body, HeadOrigin, b => b == 5, skullCenterHint: bounds.SkullCenter);
        Assert.NotNull(surface);

        // Cap dome covering upper cranium down to lat = 0.42 rad; hair ribbon exits beneath the rim along +X.
        var cap = BuildSphereShell(center, radius: 1.15f, latSteps: 10, lonSteps: 20, minLat: 0.42f, maxLat: MathF.PI * 0.5f);
        var sdf = HeadgearSdfBuilder.Build(cap, bounds)!;
        Assert.Equal(HeadgearKind.CrownOrHood, sdf.Kind);

        float[] lats = [0.54f, 0.34f, 0.16f, -0.02f];
        var pos = new List<Vector3>();
        var nrm = new List<Vector3>();
        var uv = new List<Vector2>();
        var idx = new List<uint>();

        for (int r = 0; r < lats.Length; r++)
        {
            float c = MathF.Cos(lats[r]), s = MathF.Sin(lats[r]);
            var dirL = Vector3.Normalize(new Vector3(c, s, -0.06f));
            var dirR = Vector3.Normalize(new Vector3(c, s, 0.06f));
            pos.Add(center + dirL * 1.50f);
            pos.Add(center + dirR * 1.50f);
            nrm.Add(dirL);
            nrm.Add(dirR);
            uv.Add(new Vector2(0f, r / 3f));
            uv.Add(new Vector2(1f, r / 3f));
        }

        for (int r = 0; r < lats.Length - 1; r++)
        {
            uint a = (uint)(r * 2), b = a + 1, c = a + 2, d = a + 3;
            idx.AddRange([a, c, b, b, c, d]);
        }

        // Disconnected ponytail triangle far below the rim must remain 100% untouched.
        uint tailBase = (uint)pos.Count;
        var tail0 = center + new Vector3(0f, -1.10f, -1.25f);
        var tail1 = center + new Vector3(-0.12f, -1.55f, -1.35f);
        var tail2 = center + new Vector3(0.12f, -1.55f, -1.35f);
        pos.AddRange([tail0, tail1, tail2]);
        nrm.AddRange([-Vector3.UnitZ, -Vector3.UnitZ, -Vector3.UnitZ]);
        uv.AddRange([Vector2.Zero, Vector2.UnitX, Vector2.UnitY]);
        idx.AddRange([tailBase, tailBase + 1, tailBase + 2]);

        var hair = BuildSkinnedMesh([.. pos], [.. nrm], [.. uv], [.. idx], boneIndex: 7);
        _ = HairDeformer.Deform(hair, sdf, bounds, surface);

        var deformed = hair.SubMeshes[0].VertexData!.ReadPositions()!;
        float d0 = Vector3.Distance(deformed[0], pos[0]);
        float d1 = Vector3.Distance(deformed[2], pos[2]);
        float d2 = Vector3.Distance(deformed[4], pos[4]);
        float d3 = Vector3.Distance(deformed[6], pos[6]);

        Assert.True(d0 > 0.25f, $"expected cap-covered row 0 to compress significantly, got {d0}");
        float r1 = d1 / d0, r2 = d2 / d0, r3 = d3 / d0;
        Assert.True(r1 >= 0.25f && r1 <= 0.75f, $"expected smooth ring-1 feathering ratio in [0.25, 0.75], got {r1}");
        Assert.True(r2 >= 0.05f && r2 < r1, $"expected monotonic ring-2 feathering below ring 1, got r2={r2}, r1={r1}");
        Assert.True(r3 < r2, $"expected monotonic ring-3 feathering below ring 2, got r3={r3}, r2={r2}");

        var stamps = surface.CreateScratch();
        int stamp = 0;
        for (int i = 2; i < 8; i++)
        {
            float depth = surface.SignedDepth(deformed[i] - HeadOrigin, stamps, ref stamp, out _, out _);
            Assert.True(depth >= 0.045f, $"feathered exterior vertex {i} clipped into head skin: depth={depth}");
        }

        Assert.Equal(tail0, deformed[tailBase]);
        Assert.Equal(tail1, deformed[tailBase + 1]);
        Assert.Equal(tail2, deformed[tailBase + 2]);
    }

    [Fact]
    public void HairDeformer_prevents_bald_patch_underneath_cap_visor_while_keeping_crown_inside()
    {
        var center = HeadOrigin + StandardHead.SkullCenter;
        var body = BuildSphereShell(center, radius: 0.90f, latSteps: 12, lonSteps: 20, minLat: -MathF.PI * 0.45f, maxLat: MathF.PI * 0.45f,
            boneIndex: 5);
        var bounds = HeadBounds.FromBody(body, HeadOrigin, b => b == 5);
        var surface = HeadSurface.FromBody(body, HeadOrigin, b => b == 5, skullCenterHint: bounds.SkullCenter);
        Assert.NotNull(surface);

        // Snug visored cap: tight 0.945 crown/brow dome down to dir.Y = 0.25 plus a horizontal forward visor bill projecting 6 cm out over the brow.
        var cap = BuildZoneFilteredSphere(center, radius: 0.945f, latSteps: 14, lonSteps: 24, keep: dir => dir.Y >= 0.25f);
        var visor = BuildVisorBill(center, baseY: 0.236f, tipY: 0.16f, startZ: 0.90f, endZ: 1.55f, halfWidth: 0.72f);
        cap.SubMeshes.Add(visor.SubMeshes[0]);
        var sdf = HeadgearSdfBuilder.Build(cap, bounds)!;
        Assert.Equal(HeadgearKind.CrownOrHood, sdf.Kind);

        // Triangle 0: crown hair covered by the snug 0.945 cap dome.
        var crown0 = center + Vector3.Normalize(new Vector3(0f, 0.90f, 0.44f)) * 1.04f;
        var crown1 = center + Vector3.Normalize(new Vector3(0.18f, 0.90f, 0.40f)) * 1.04f;
        var crown2 = center + Vector3.Normalize(new Vector3(-0.18f, 0.90f, 0.40f)) * 1.04f;

        // Forehead bangs exiting right beneath the visor seam across the curved forehead.
        var seamL = center + Vector3.Normalize(new Vector3(-0.22f, 0.29f, 0.93f)) * 1.00f;
        var seamR = center + Vector3.Normalize(new Vector3(0.22f, 0.29f, 0.93f)) * 1.00f;
        var bangL = center + Vector3.Normalize(new Vector3(-0.24f, 0.08f, 0.97f)) * 0.97f;
        var bangR = center + Vector3.Normalize(new Vector3(0.24f, 0.08f, 0.97f)) * 0.97f;

        var hair = BuildSkinnedMesh([crown0, crown1, crown2, seamL, seamR, bangL, bangR],
            [Vector3.UnitY, Vector3.UnitY, Vector3.UnitY, Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ],
            [Vector2.Zero, Vector2.UnitX, Vector2.UnitY, Vector2.Zero, Vector2.UnitX, Vector2.UnitY, Vector2.One],
            [0, 1, 2, 3, 5, 4, 4, 5, 6], boneIndex: 7);

        _ = HairDeformer.Deform(hair, sdf, bounds, surface);

        var deformed = hair.SubMeshes[0].VertexData!.ReadPositions()!;
        var stamps = surface.CreateScratch();
        int stamp = 0;

        // Snug crown stays strictly inside the 0.945 cap shell.
        Assert.True(Vector3.Distance(deformed[0], center) < 0.935f,
            $"crown hair poked through snug cap: r={Vector3.Distance(deformed[0], center)}");

        // Forehead bangs and card midpoints underneath the overhanging visor stay strictly outside the forehead skin (no bald patch).
        float bangLDepth = surface.SignedDepth(deformed[5] - HeadOrigin, stamps, ref stamp, out _, out _);
        float bangRDepth = surface.SignedDepth(deformed[6] - HeadOrigin, stamps, ref stamp, out _, out _);
        float seamExitMidDepth = surface.SignedDepth((deformed[3] + deformed[5]) * 0.5f - HeadOrigin, stamps, ref stamp, out _, out _);
        float bangSpanMidDepth = surface.SignedDepth((deformed[5] + deformed[6]) * 0.5f - HeadOrigin, stamps, ref stamp, out _, out _);

        Assert.True(bangLDepth >= 0.045f, $"left bang underneath visor sank into forehead: depth={bangLDepth}");
        Assert.True(bangRDepth >= 0.045f, $"right bang underneath visor sank into forehead: depth={bangRDepth}");
        Assert.True(seamExitMidDepth > 0f, $"bang exit beneath visor bowed into forehead (bald patch): depth={seamExitMidDepth}");
        Assert.True(bangSpanMidDepth > 0f, $"bang span beneath visor bowed into forehead (bald patch): depth={bangSpanMidDepth}");
    }

    [Fact]
    public void HairDeformer_conforms_covered_and_rim_bone_weights_to_rigid_helmet_preserving_hanging_tips()
    {
        const ushort headBone = 21;
        const ushort spineBone = 14;
        var center = HeadOrigin + StandardHead.SkullCenter;
        var body = BuildSphereShell(center, radius: 0.90f, latSteps: 12, lonSteps: 20, minLat: -MathF.PI * 0.45f, maxLat: MathF.PI * 0.45f,
            boneIndex: headBone);
        var bounds = HeadBounds.FromBody(body, HeadOrigin, b => b == headBone);
        var surface = HeadSurface.FromBody(body, HeadOrigin, b => b == headBone, skullCenterHint: bounds.SkullCenter);
        Assert.NotNull(surface);

        // Rigid Head-only open-face helmet covering crown and back down to lat = -0.25 (rim around Y = -0.32 relative to skull centre).
        var helmet = BuildZoneFilteredSphere(center, radius: 1.25f, latSteps: 14, lonSteps: 24,
            keep: dir => dir.Y >= -0.25f && !(dir.Z >= 0.50f && dir.Y < 0.25f));
        helmet.SubMeshes[0].BoneAssignments.Clear();
        for (uint i = 0; i < helmet.SubMeshes[0].VertexData!.VertexCount; i++)
            helmet.SubMeshes[0].BoneAssignments.Add(new OgreBoneAssignment(i, headBone, 1f));

        var sdf = HeadgearSdfBuilder.Build(helmet, bounds)!;
        Assert.Equal(HeadgearKind.CrownOrHood, sdf.Kind);

        // Back hair ribbon: row 0 covered inside helmet, row 1 right at the lower rim (within 1.5 cm), row 2 mid-back transition, row 3 far
        // hanging tip on the upper back. Originally all rows carry heavy Spine2 skinning (matching long hairstyles like arkhaircut03).
        var coveredL = center + Vector3.Normalize(new Vector3(-0.15f, 0.30f, -0.94f)) * 1.18f;
        var coveredR = center + Vector3.Normalize(new Vector3(0.15f, 0.30f, -0.94f)) * 1.18f;
        var rimL = center + new Vector3(-0.15f, -0.38f, -1.16f);
        var rimR = center + new Vector3(0.15f, -0.38f, -1.16f);
        var midL = center + new Vector3(-0.15f, -1.20f, -1.28f);
        var midR = center + new Vector3(0.15f, -1.20f, -1.28f);
        var tipL = center + new Vector3(-0.15f, -2.10f, -1.35f);
        var tipR = center + new Vector3(0.15f, -2.10f, -1.35f);

        var hair = BuildSkinnedMesh([coveredL, coveredR, rimL, rimR, midL, midR, tipL, tipR],
            [-Vector3.UnitZ, -Vector3.UnitZ, -Vector3.UnitZ, -Vector3.UnitZ, -Vector3.UnitZ, -Vector3.UnitZ, -Vector3.UnitZ, -Vector3.UnitZ],
            [Vector2.Zero, Vector2.UnitX, Vector2.Zero, Vector2.UnitX, Vector2.Zero, Vector2.UnitX, Vector2.Zero, Vector2.UnitX],
            [0, 2, 1, 1, 2, 3, 2, 4, 3, 3, 4, 5, 4, 6, 5, 5, 6, 7], boneIndex: null);

        var assigns = hair.SubMeshes[0].BoneAssignments;
        // Row 0: 70% Head, 30% Spine2; Row 1 (rim): 30% Head, 70% Spine2; Rows 2-3 (mid & tip): 100% Spine2.
        assigns.AddRange([
            new OgreBoneAssignment(0, headBone, 0.70f), new OgreBoneAssignment(0, spineBone, 0.30f),
            new OgreBoneAssignment(1, headBone, 0.70f), new OgreBoneAssignment(1, spineBone, 0.30f),
            new OgreBoneAssignment(2, headBone, 0.30f), new OgreBoneAssignment(2, spineBone, 0.70f),
            new OgreBoneAssignment(3, headBone, 0.30f), new OgreBoneAssignment(3, spineBone, 0.70f),
            new OgreBoneAssignment(4, spineBone, 1.00f),
            new OgreBoneAssignment(5, spineBone, 1.00f),
            new OgreBoneAssignment(6, spineBone, 1.00f),
            new OgreBoneAssignment(7, spineBone, 1.00f),
        ]);

        _ = HairDeformer.Deform(hair, sdf, bounds, surface);

        // Pose Head forward by +0.45 Z relative to Spine2 (standing idle / posture shift): covered & rim vertices must follow Head so they stay
        // strictly inside the 1.25 helmet radius in posed head-local space, while distant hanging tips stay on Spine2.
        var headShift = Matrix4x4.CreateTranslation(0f, 0f, 0.45f);
        var spineMat = Matrix4x4.Identity;
        var deformed = hair.SubMeshes[0].VertexData!.ReadPositions()!;
        var posedCenter = Vector3.Transform(center, headShift);

        var posedCovered = SkinVertex(deformed[0], 0, assigns, headBone, headShift, spineBone, spineMat);
        var posedRim = SkinVertex(deformed[2], 2, assigns, headBone, headShift, spineBone, spineMat);
        Assert.True(Vector3.Distance(posedCovered, posedCenter) < 1.23f,
            $"posed covered back hair sheared out of rigid helmet: r={Vector3.Distance(posedCovered, posedCenter)}");
        Assert.True(Vector3.Distance(posedRim, posedCenter) < 1.25f,
            $"posed rim-adjacent hair sheared out of rigid helmet: r={Vector3.Distance(posedRim, posedCenter)}");

        float midSpineWeight = WeightOf(assigns, 4, spineBone);
        float tipSpineWeight = WeightOf(assigns, 6, spineBone);
        Assert.True(midSpineWeight > 0.25f && midSpineWeight < 0.90f,
            $"mid-back row should smoothly feather between Head and Spine2, got spine={midSpineWeight}");
        Assert.True(tipSpineWeight > midSpineWeight && tipSpineWeight > 0.85f,
            $"distant hanging hair tip should recover Spine2 skinning monotonically, got mid={midSpineWeight} tip={tipSpineWeight}");
    }

    [Fact]
    public void HairDeformer_conforms_covered_hair_weights_to_multi_bone_hood_even_without_bind_pose_compression()
    {
        const ushort headBone = 21;
        const ushort neckBone = 20;
        const ushort spineBone = 14;
        var center = HeadOrigin + StandardHead.SkullCenter;
        var body = BuildSphereShell(center, radius: 0.88f, latSteps: 10, lonSteps: 16, minLat: -MathF.PI * 0.45f, maxLat: MathF.PI * 0.45f,
            boneIndex: headBone);
        var bounds = HeadBounds.FromBody(body, HeadOrigin, b => b == headBone);
        var surface = HeadSurface.FromBody(body, HeadOrigin, b => b == headBone, skullCenterHint: bounds.SkullCenter);
        Assert.NotNull(surface);

        // Roomy multi-bone hood/coif (radius 1.45): upper crown is 100% Head, lower rear drape is 60% Neck + 40% Spine2.
        var hood = BuildOpenFaceHood(center, radius: 1.45f, latSteps: 12, lonSteps: 24, openHalfAngle: 0.85f);
        var hoodPts = hood.SubMeshes[0].VertexData!.ReadPositions()!;
        var hoodAssigns = hood.SubMeshes[0].BoneAssignments;
        hoodAssigns.Clear();
        for (uint i = 0; i < hoodPts.Length; i++)
        {
            float relY = hoodPts[i].Y - center.Y;
            if (relY >= 0.15f)
            {
                hoodAssigns.Add(new OgreBoneAssignment(i, headBone, 1f));
            }
            else
            {
                hoodAssigns.Add(new OgreBoneAssignment(i, neckBone, 0.60f));
                hoodAssigns.Add(new OgreBoneAssignment(i, spineBone, 0.40f));
            }
        }

        var sdf = HeadgearSdfBuilder.Build(hood, bounds)!;
        Assert.Equal(HeadgearKind.CrownOrHood, sdf.Kind);

        // Hair triangle sits cleanly inside the roomy 1.45 hood in bind pose (radius ~1.12, zero bind-pose positional compression) with mismatched
        // 100% Spine2 weights on both upper-back and lower-nape vertices.
        var upperBack = center + Vector3.Normalize(new Vector3(0f, 0.45f, -0.89f)) * 1.12f;
        var lowerNapeL = center + Vector3.Normalize(new Vector3(-0.15f, -0.45f, -0.88f)) * 1.12f;
        var lowerNapeR = center + Vector3.Normalize(new Vector3(0.15f, -0.45f, -0.88f)) * 1.12f;

        var hair = BuildSkinnedMesh([upperBack, lowerNapeL, lowerNapeR],
            [-Vector3.UnitZ, -Vector3.UnitZ, -Vector3.UnitZ],
            [Vector2.Zero, Vector2.UnitX, Vector2.UnitY], [0, 1, 2], boneIndex: spineBone);

        var result = HairDeformer.Deform(hair, sdf, bounds, surface);
        Assert.Equal(0, result.MovedVertices);

        var assigns = hair.SubMeshes[0].BoneAssignments;
        Assert.True(WeightOf(assigns, 0, headBone) > 0.90f,
            $"upper-back hair inside multi-bone hood should inherit Head weight, got {WeightOf(assigns, 0, headBone)}");
        Assert.True(WeightOf(assigns, 1, neckBone) > 0.45f && WeightOf(assigns, 1, spineBone) > 0.25f,
            $"lower-nape hair inside multi-bone coif should inherit Neck/Spine2 blend, got neck={WeightOf(assigns, 1, neckBone)} spine={WeightOf(assigns, 1, spineBone)}");
    }

    [Fact]
    public async Task HeadgearSdfBuilder_does_not_deadlock_on_two_thread_non_inlining_scheduler()
    {
        var center = HeadOrigin + StandardHead.SkullCenter;
        var hat = BuildSphereShell(center, radius: 1.35f, latSteps: 8, lonSteps: 16, minLat: 0.20f, maxLat: MathF.PI * 0.5f);

        var ct = TestContext.Current.CancellationToken;
        using var scheduler = new NonInliningScheduler(2);
        var tasks = new Task<HeadgearSdf?>[6];
        for (int i = 0; i < tasks.Length; i++)
            tasks[i] = Task.Factory.StartNew(() => HeadgearSdfBuilder.Build(hat, StandardHead), ct, TaskCreationOptions.None, scheduler);

        // A deadlock never ends, so the limit only has to outlast slow builds on a loaded machine.
        var results = await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromMinutes(3), ct);
        Assert.All(results, sdf =>
        {
            Assert.NotNull(sdf);
            Assert.Equal(HeadgearKind.CrownOrHood, sdf.Kind);
            Assert.True(sdf.HasGrid);
        });
    }

    [Fact]
    public void CharacterAppearance_WithCostume_preserves_and_restores_HiddenHair()
    {
        var db = BuildMinimalDatabase(hatHidesHair: true, out var characterId);
        var bare = CharacterAppearance.Build(db, ".", characterId, new CharacterOptions { Naked = true });
        Assert.NotNull(bare.Hair);
        Assert.Null(bare.HiddenHair);

        var costumeHide = MakeCostumeHat("costume_hide_hat", hideHair: true);
        var dressedFromBare = bare.WithCostume([costumeHide], null);
        Assert.Null(dressedFromBare.Hair);
        Assert.Same(bare.Hair, dressedFromBare.HiddenHair);
        Assert.NotNull(dressedFromBare.HiddenHairPart);
        Assert.Equal("hair_test.mesh", dressedFromBare.HiddenHairPart.Mesh);
        Assert.True(HairFit.IsCandidate(dressedFromBare));

        var alreadyHatted = CharacterAppearance.Build(db, ".", characterId);
        var dressedFromHat = alreadyHatted.WithCostume([costumeHide], null);
        Assert.Null(dressedFromHat.Hair);
        Assert.Same(alreadyHatted.HiddenHair, dressedFromHat.HiddenHair);
        Assert.Same(alreadyHatted.HiddenHairPart, dressedFromHat.HiddenHairPart);

        var costumeOpen = MakeCostumeHat("costume_open_hat", hideHair: false);
        var restored = dressedFromHat.WithCostume([costumeOpen], null);
        Assert.Same(alreadyHatted.HiddenHair, restored.Hair);
        Assert.Null(restored.HiddenHair);
        Assert.Null(restored.HiddenHairPart);
        Assert.Contains(restored.Parts, p => p.Slot == AttachSlot.Hair && p.Mesh == "hair_test.mesh");
    }

    [Fact]
    public void HairFit_caches_are_bounded_and_cleared_without_dropping_spec_morphs()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "MeitouHairFitCache_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        bool prev = HairFit.Enabled;
        try
        {
            HairFit.Enabled = true;
            HairFit.ClearCaches();
            Assert.Equal(0, HairFit.CachedSdfCount);
            Assert.Equal(0, HairFit.CachedHeadCount);

            var center = HeadOrigin + StandardHead.SkullCenter;
            string hatFile = Path.Combine(tempRoot, "cache_hat.mesh");
            string bodyFile = Path.Combine(tempRoot, "cache_body.mesh");
            var cone = BuildConicalHat(center, apexY: 1.90f, brimY: -0.20f, brimRadius: 2.80f, rings: 5, segments: 14);
            var body = BuildSphereShell(center, radius: 0.90f, latSteps: 6, lonSteps: 10, minLat: -MathF.PI * 0.45f, maxLat: MathF.PI * 0.45f);
            File.WriteAllBytes(hatFile, SerializeSimpleOgreMesh(cone));
            File.WriteAllBytes(bodyFile, SerializeSimpleOgreMesh(body));

            var db = BuildMinimalDatabase(hatHidesHair: true, out var characterId);
            var skel = new OgreSkeleton();
            skel.Bones.Add(new OgreBone { Handle = 0, Name = "Bip01 Head", Position = HeadOrigin, Orientation = Quaternion.Identity, Scale = Vector3.One });
            var rig = new SkeletonRig(skel);

            HairFit.Spec? firstSpec = null;
            for (int step = 1; step <= HairFit.MaxCachedMorphedHeads + 12; step++)
            {
                var look = CharacterAppearance.Build(db, tempRoot, characterId);
                look.PoseWeights["bone_wide_jaw"] = step * 0.05f;
                var decision = HairFit.Resolve(look, rig, bodyFile, name => name == "straw_hat.mesh" ? hatFile : null);
                Assert.NotNull(decision.Fit);
                Assert.NotNull(decision.Fit.HeadMorphs);
                firstSpec ??= decision.Fit;

                var stripped = decision.Fit.WithoutMorphs();
                Assert.Null(stripped.HeadMorphs);
                Assert.Equal(decision.Fit, stripped);
                Assert.Equal(decision.Fit.GetHashCode(), stripped.GetHashCode());

                Assert.True(HairFit.TryHeadFrame(rig, out var origin, out ulong bones));
                Assert.True(HairFit.TryPeekDecision(look, origin, bones, bodyFile, name => name == "straw_hat.mesh" ? hatFile : null, out var peeked));
                Assert.Equal(decision.Fit, peeked.Fit);
                Assert.Null(peeked.Fit!.HeadMorphs);

                var hair = BuildSkinnedMesh([center + new Vector3(0f, 2.1f, 0f), center + new Vector3(-0.2f, 1.9f, 0f), center + new Vector3(0.2f, 1.9f, 0f)],
                    [Vector3.UnitY, Vector3.UnitY, Vector3.UnitY], [Vector2.Zero, Vector2.UnitX, Vector2.UnitY], [0, 1, 2], boneIndex: 0);
                _ = HairFit.Apply(hair, decision.Fit);
                Assert.True(HairFit.CachedMorphedHeadCount <= HairFit.MaxCachedMorphedHeads,
                    $"MorphedHeads cache exceeded bound: {HairFit.CachedMorphedHeadCount} > {HairFit.MaxCachedMorphedHeads}");
            }

            HairFit.ClearMorphedHeads();
            Assert.Equal(0, HairFit.CachedMorphedHeadCount);
            Assert.Equal(1, HairFit.CachedHeadCount);

            HairFit.ClearCaches();
            Assert.Equal(0, HairFit.CachedSdfCount);
            Assert.Equal(0, HairFit.CachedHeadCount);

            // An already-resolved Spec retains its quantized morphs and still applies cleanly after cache eviction.
            var postClearHair = BuildSkinnedMesh([center + new Vector3(0f, 2.1f, 0f), center + new Vector3(-0.2f, 1.9f, 0f), center + new Vector3(0.2f, 1.9f, 0f)],
                [Vector3.UnitY, Vector3.UnitY, Vector3.UnitY], [Vector2.Zero, Vector2.UnitX, Vector2.UnitY], [0, 1, 2], boneIndex: 0);
            var afterClear = HairFit.Apply(postClearHair, firstSpec!);
            Assert.True(afterClear.MovedVertices >= 3);
        }
        finally
        {
            HairFit.ClearCaches();
            HairFit.Enabled = prev;
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void HairDeformer_handles_out_of_bounds_indices_and_NaN_normals()
    {
        var center = HeadOrigin + StandardHead.SkullCenter;
        var body = BuildSphereShell(center, radius: 0.90f, latSteps: 8, lonSteps: 14, minLat: -MathF.PI * 0.45f, maxLat: MathF.PI * 0.45f,
            boneIndex: 5);
        var bounds = HeadBounds.FromBody(body, HeadOrigin, b => b == 5);
        var surface = HeadSurface.FromBody(body, HeadOrigin, b => b == 5, skullCenterHint: bounds.SkullCenter);
        var hat = BuildSphereShell(center, radius: 1.25f, latSteps: 8, lonSteps: 16, minLat: 0.15f, maxLat: MathF.PI * 0.5f);
        var sdf = HeadgearSdfBuilder.Build(hat, bounds)!;

        var positions = new[]
        {
            center + new Vector3(0f, 1.80f, 0f),
            center + new Vector3(-0.20f, 1.65f, 0f),
            center + new Vector3(0.20f, 1.65f, 0f),
        };
        var normals = new[]
        {
            new Vector3(float.NaN, 1f, 0f),
            Vector3.UnitY,
            Vector3.UnitY,
        };
        // Includes an out-of-bounds triangle (0, 1, 999) alongside the valid triangle (0, 1, 2).
        var hair = BuildSkinnedMesh(positions, normals, [Vector2.Zero, Vector2.UnitX, Vector2.UnitY], [0, 1, 2, 0, 1, 999], boneIndex: 7);

        var result = HairDeformer.Deform(hair, sdf, bounds, surface);
        Assert.True(result.MovedVertices >= 3);

        var vd = hair.SubMeshes[0].VertexData!;
        var outNormals = vd.ReadFloats(vd.Find(OgreVertexSemantic.Normal)!)!;
        Assert.True(float.IsFinite(outNormals[3]) && float.IsFinite(outNormals[4]) && float.IsFinite(outNormals[5]));
    }

    [Fact]
    public void HeadgearSdfBuilder_ignores_degenerate_triangles()
    {
        var center = HeadOrigin + StandardHead.SkullCenter;
        var hat = BuildSphereShell(center, radius: 1.35f, latSteps: 8, lonSteps: 16, minLat: 0.22f, maxLat: MathF.PI * 0.5f);
        var sub = hat.SubMeshes[0];
        var indices = new List<uint>(sub.Indices.Indices);
        // Append zero-area / collinear triangles.
        indices.AddRange([0, 0, 1, 1, 1, 1]);
        sub.Indices = new OgreIndexBuffer(true, [.. indices]);

        var sdf = HeadgearSdfBuilder.Build(hat, StandardHead);
        Assert.NotNull(sdf);
        Assert.Equal(HeadgearKind.CrownOrHood, sdf.Kind);
        Assert.True(float.IsFinite(sdf.Sample(StandardHead.SkullCenter + new Vector3(0f, 1.6f, 0f))));
        Assert.True(float.IsFinite(sdf.Sample(StandardHead.SkullCenter + new Vector3(0f, 0.5f, 0f))));
    }

    [Fact]
    public void HeadSurface_FromBody_guards_truncated_normal_buffer()
    {
        var center = HeadOrigin + StandardHead.SkullCenter;
        var body = BuildSphereShell(center, radius: 0.90f, latSteps: 6, lonSteps: 10, minLat: -MathF.PI * 0.45f, maxLat: MathF.PI * 0.45f,
            boneIndex: 5);
        var vd = body.SubMeshes[0].VertexData!;
        // Move normals to a separate truncated buffer (too short for VertexCount).
        vd.Elements.RemoveAll(e => e.Semantic == OgreVertexSemantic.Normal);
        vd.Elements.Add(new OgreVertexElement(1, OgreVertexElementType.Float3, OgreVertexSemantic.Normal, 0, 0));
        vd.Buffers[1] = new OgreVertexBuffer(12, new byte[12]);

        var surface = HeadSurface.FromBody(body, HeadOrigin, b => b == 5);
        Assert.NotNull(surface);
        Assert.True(surface.TriangleCount > 0);
        var scratch = surface.CreateScratch();
        int stamp = 0;
        float depth = surface.SignedDepth(StandardHead.SkullCenter + new Vector3(0f, 0f, 1.2f), scratch, ref stamp, out _, out var normal);
        Assert.True(float.IsFinite(depth));
        Assert.True(normal.LengthSquared() > 0.5f);
    }

    static (GameRecord Item, GameRecord Material) MakeCostumeHat(string id, bool hideHair)
    {
        var item = new FcsRecord { StringId = id, Name = id, RecordType = FcsRecordType.Armour };
        item.Ints["slot"] = (int)AttachSlot.Hat;
        item.Bools["hide hair"] = hideHair;
        item.Filenames["mesh"] = id + ".mesh";

        var mat = new FcsRecord { StringId = id + "_mat", Name = id, RecordType = FcsRecordType.MaterialSpecsClothing };
        return (GameRecord.Local(item, ""), GameRecord.Local(mat, ""));
    }

    sealed class NonInliningScheduler : TaskScheduler, IDisposable
    {
        readonly BlockingCollection<Task> _queue = [];
        readonly Thread[] _threads;

        public NonInliningScheduler(int threadCount)
        {
            _threads = new Thread[threadCount];
            for (int i = 0; i < threadCount; i++)
            {
                _threads[i] = new Thread(() =>
                {
                    foreach (var task in _queue.GetConsumingEnumerable())
                        TryExecuteTask(task);
                })
                { IsBackground = true, Name = $"test-no-inline-{i}" };
                _threads[i].Start();
            }
        }

        protected override void QueueTask(Task task) => _queue.Add(task);
        protected override bool TryExecuteTaskInline(Task task, bool taskWasPreviouslyQueued) => false;
        protected override IEnumerable<Task> GetScheduledTasks() => _queue.ToArray();
        public override int MaximumConcurrencyLevel => _threads.Length;

        public void Dispose()
        {
            _queue.CompleteAdding();
            foreach (var t in _threads) t.Join(TimeSpan.FromSeconds(5));
            _queue.Dispose();
        }
    }

    static Vector3 SkinVertex(Vector3 bindPos, uint vertexIndex, List<OgreBoneAssignment> assigns, ushort boneA, Matrix4x4 matA, ushort boneB,
        Matrix4x4 matB)
    {
        var acc = Vector3.Zero;
        float wSum = 0f;
        foreach (var a in assigns)
        {
            if (a.VertexIndex != vertexIndex) continue;
            var mat = a.BoneIndex == boneA ? matA : a.BoneIndex == boneB ? matB : Matrix4x4.Identity;
            acc += Vector3.Transform(bindPos, mat) * a.Weight;
            wSum += a.Weight;
        }

        return wSum > 1e-5f ? acc / wSum : bindPos;
    }

    static float WeightOf(List<OgreBoneAssignment> assigns, uint vertexIndex, ushort bone)
    {
        float sum = 0f;
        foreach (var a in assigns)
            if (a.VertexIndex == vertexIndex && a.BoneIndex == bone) sum += a.Weight;

        return sum;
    }

    static GameDatabase BuildMinimalDatabase(bool hatHidesHair, out string characterId)
    {
        const uint newFlag = 0x10;
        var hair = new FcsRecord { StringId = "hair-1", Flags = newFlag, Name = "Test Hair", RecordType = FcsRecordType.Attachment };
        hair.Ints["attach slot"] = (int)AttachSlot.Hair;
        hair.Filenames["mesh"] = "hair_test.mesh";

        var hat = new FcsRecord { StringId = "hat-1", Flags = newFlag, Name = "Straw Hat", RecordType = FcsRecordType.Armour };
        hat.Ints["slot"] = (int)AttachSlot.Hat;
        hat.Bools["hide hair"] = hatHidesHair;
        hat.Filenames["mesh"] = "straw_hat.mesh";

        var race = new FcsRecord { StringId = "race-1", Flags = newFlag, Name = "Greenlander", RecordType = FcsRecordType.Race };
        race.Filenames["male mesh"] = "human_male.mesh";
        race.References["hairs"] = [new FcsReference(hair.StringId, 100, 0, 0)];

        var character = new FcsRecord { StringId = "char-1", Flags = newFlag, Name = "Wanderer", RecordType = FcsRecordType.Character };
        character.References["race"] = [new FcsReference(race.StringId, 100, 0, 0)];
        character.References["clothing"] = [new FcsReference(hat.StringId, 1, 100, 0)];

        var file = new FcsFile();
        file.Records.AddRange([hair, hat, race, character]);
        var db = new GameDatabase();
        db.Apply(file, "test.mod");

        characterId = character.StringId;
        return db;
    }

    static OgreMesh BuildSphereShell(Vector3 center, float radius, int latSteps, int lonSteps, float minLat, float maxLat, ushort? boneIndex = null)
    {
        var positions = new List<Vector3>();
        var normals = new List<Vector3>();
        var uvs = new List<Vector2>();
        var indices = new List<uint>();

        for (int i = 0; i <= latSteps; i++)
        {
            float v = (float)i / latSteps;
            float lat = minLat + (maxLat - minLat) * v;
            float cosLat = MathF.Cos(lat), sinLat = MathF.Sin(lat);
            for (int j = 0; j <= lonSteps; j++)
            {
                float u = (float)j / lonSteps;
                float lon = u * 2f * MathF.PI;
                var dir = new Vector3(MathF.Cos(lon) * cosLat, sinLat, MathF.Sin(lon) * cosLat);
                positions.Add(center + dir * radius);
                normals.Add(dir);
                uvs.Add(new Vector2(u, v));
            }
        }

        int row = lonSteps + 1;
        for (int i = 0; i < latSteps; i++)
        {
            for (int j = 0; j < lonSteps; j++)
            {
                uint a = (uint)(i * row + j);
                uint b = a + 1;
                uint c = (uint)((i + 1) * row + j);
                uint d = c + 1;
                indices.AddRange([a, c, b, b, c, d]);
            }
        }

        return BuildSkinnedMesh([.. positions], [.. normals], [.. uvs], [.. indices], boneIndex);
    }

    static OgreMesh BuildFrontBand(Vector3 center, float halfWidth, float halfHeight)
    {
        var positions = new[]
        {
            center + new Vector3(-halfWidth, -halfHeight, 0f),
            center + new Vector3(halfWidth, -halfHeight, 0f),
            center + new Vector3(halfWidth, halfHeight, 0f),
            center + new Vector3(-halfWidth, halfHeight, 0f),
        };
        var normals = new[] { Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ };
        var uvs = new[] { Vector2.Zero, Vector2.UnitX, Vector2.One, Vector2.UnitY };
        return BuildSkinnedMesh(positions, normals, uvs, [0, 1, 2, 0, 2, 3], boneIndex: null);
    }

    static OgreMesh BuildSkinnedMesh(Vector3[] positions, Vector3[] normals, Vector2[] uvs, uint[] indices, ushort? boneIndex)
    {
        const ushort stride = 32;   // 12 pos + 12 normal + 8 uv
        var bytes = new byte[positions.Length * stride];
        for (int i = 0; i < positions.Length; i++)
        {
            int off = i * stride;
            MemoryMarshal.Write(bytes.AsSpan(off, 12), in positions[i]);
            MemoryMarshal.Write(bytes.AsSpan(off + 12, 12), in normals[i]);
            MemoryMarshal.Write(bytes.AsSpan(off + 24, 8), in uvs[i]);
        }

        var vd = new OgreVertexData { VertexCount = (uint)positions.Length };
        vd.Elements.Add(new OgreVertexElement(0, OgreVertexElementType.Float3, OgreVertexSemantic.Position, 0, 0));
        vd.Elements.Add(new OgreVertexElement(0, OgreVertexElementType.Float3, OgreVertexSemantic.Normal, 12, 0));
        vd.Elements.Add(new OgreVertexElement(0, OgreVertexElementType.Float2, OgreVertexSemantic.TextureCoordinates, 24, 0));
        vd.Buffers[0] = new OgreVertexBuffer(stride, bytes);

        var sub = new OgreSubMesh
        {
            MaterialName = "test",
            UseSharedVertices = false,
            VertexData = vd,
            Indices = new OgreIndexBuffer(true, indices),
            Operation = OgreOperationType.TriangleList,
        };
        if (boneIndex is { } bone)
        {
            for (uint i = 0; i < positions.Length; i++)
                sub.BoneAssignments.Add(new OgreBoneAssignment(i, bone, 1f));
        }

        var mesh = new OgreMesh();
        mesh.SubMeshes.Add(sub);
        return mesh;
    }

    static OgreMesh BuildConicalHat(Vector3 center, float apexY, float brimY, float brimRadius, int rings, int segments)
    {
        var positions = new List<Vector3>();
        var normals = new List<Vector3>();
        var uvs = new List<Vector2>();
        var indices = new List<uint>();

        for (int r = 0; r <= rings; r++)
        {
            float t = (float)r / rings;
            float y = apexY + (brimY - apexY) * t;
            float rad = brimRadius * t;
            for (int s = 0; s <= segments; s++)
            {
                float u = (float)s / segments;
                float a = u * 2f * MathF.PI;
                var dir = new Vector3(MathF.Cos(a), 0f, MathF.Sin(a));
                positions.Add(center + new Vector3(dir.X * rad, y, dir.Z * rad));
                normals.Add(Vector3.Normalize(new Vector3(dir.X, 0.5f, dir.Z)));
                uvs.Add(new Vector2(u, t));
            }
        }

        int row = segments + 1;
        for (int r = 0; r < rings; r++)
        {
            for (int s = 0; s < segments; s++)
            {
                uint a = (uint)(r * row + s);
                uint b = a + 1;
                uint c = (uint)((r + 1) * row + s);
                uint d = c + 1;
                indices.AddRange([a, c, b, b, c, d]);
            }
        }

        return BuildSkinnedMesh([.. positions], [.. normals], [.. uvs], [.. indices], boneIndex: null);
    }

    static OgreMesh BuildOpenFaceHood(Vector3 center, float radius, int latSteps, int lonSteps, float openHalfAngle)
    {
        var positions = new List<Vector3>();
        var normals = new List<Vector3>();
        var uvs = new List<Vector2>();
        var indices = new List<uint>();

        float minLat = -0.75f;
        float maxLat = MathF.PI * 0.5f;
        for (int i = 0; i <= latSteps; i++)
        {
            float v = (float)i / latSteps;
            float lat = minLat + (maxLat - minLat) * v;
            float cosLat = MathF.Cos(lat), sinLat = MathF.Sin(lat);
            for (int j = 0; j <= lonSteps; j++)
            {
                float u = (float)j / lonSteps;
                float lon = u * 2f * MathF.PI;
                var dir = new Vector3(MathF.Sin(lon) * cosLat, sinLat, MathF.Cos(lon) * cosLat);
                positions.Add(center + dir * radius);
                normals.Add(dir);
                uvs.Add(new Vector2(u, v));
            }
        }

        int row = lonSteps + 1;
        for (int i = 0; i < latSteps; i++)
        {
            float latMid = minLat + (maxLat - minLat) * ((i + 0.5f) / latSteps);
            for (int j = 0; j < lonSteps; j++)
            {
                float lonMid = ((j + 0.5f) / lonSteps) * 2f * MathF.PI;
                float azFromFront = MathF.Min(lonMid, 2f * MathF.PI - lonMid);
                // Leave the front face opening uncovered below the brow line (lat < 0.35).
                if (latMid < 0.35f && azFromFront < openHalfAngle) continue;

                uint a = (uint)(i * row + j);
                uint b = a + 1;
                uint c = (uint)((i + 1) * row + j);
                uint d = c + 1;
                indices.AddRange([a, c, b, b, c, d]);
            }
        }

        return BuildSkinnedMesh([.. positions], [.. normals], [.. uvs], [.. indices], boneIndex: null);
    }

    static OgreMesh BuildZoneFilteredSphere(Vector3 center, float radius, int latSteps, int lonSteps, Func<Vector3, bool> keep)
    {
        var positions = new List<Vector3>();
        var normals = new List<Vector3>();
        var uvs = new List<Vector2>();
        var indices = new List<uint>();

        float minLat = -MathF.PI * 0.48f;
        float maxLat = MathF.PI * 0.48f;
        for (int i = 0; i <= latSteps; i++)
        {
            float v = (float)i / latSteps;
            float lat = minLat + (maxLat - minLat) * v;
            float cosLat = MathF.Cos(lat), sinLat = MathF.Sin(lat);
            for (int j = 0; j <= lonSteps; j++)
            {
                float u = (float)j / lonSteps;
                float lon = u * 2f * MathF.PI;
                var dir = new Vector3(MathF.Sin(lon) * cosLat, sinLat, MathF.Cos(lon) * cosLat);
                positions.Add(center + dir * radius);
                normals.Add(dir);
                uvs.Add(new Vector2(u, v));
            }
        }

        int row = lonSteps + 1;
        for (int i = 0; i < latSteps; i++)
        {
            float latMid = minLat + (maxLat - minLat) * ((i + 0.5f) / latSteps);
            float cosLat = MathF.Cos(latMid), sinLat = MathF.Sin(latMid);
            for (int j = 0; j < lonSteps; j++)
            {
                float lonMid = ((j + 0.5f) / lonSteps) * 2f * MathF.PI;
                var midDir = new Vector3(MathF.Sin(lonMid) * cosLat, sinLat, MathF.Cos(lonMid) * cosLat);
                if (!keep(midDir)) continue;

                uint a = (uint)(i * row + j);
                uint b = a + 1;
                uint c = (uint)((i + 1) * row + j);
                uint d = c + 1;
                indices.AddRange([a, c, b, b, c, d]);
            }
        }

        return BuildSkinnedMesh([.. positions], [.. normals], [.. uvs], [.. indices], boneIndex: null);
    }

    static OgreMesh BuildSideStrap(Vector3 center, float radius, float halfHeight, float minAz, float maxAz, int segments)
    {
        var positions = new List<Vector3>();
        var normals = new List<Vector3>();
        var uvs = new List<Vector2>();
        var indices = new List<uint>();

        for (int i = 0; i <= segments; i++)
        {
            float u = (float)i / segments;
            float az = minAz + (maxAz - minAz) * u;
            var dir = new Vector3(MathF.Sin(az), 0f, MathF.Cos(az));
            positions.Add(center + dir * radius + new Vector3(0f, -halfHeight, 0f));
            positions.Add(center + dir * radius + new Vector3(0f, halfHeight, 0f));
            normals.Add(dir);
            normals.Add(dir);
            uvs.Add(new Vector2(u, 0f));
            uvs.Add(new Vector2(u, 1f));
        }

        for (int i = 0; i < segments; i++)
        {
            uint a = (uint)(i * 2);
            uint b = a + 1;
            uint c = a + 2;
            uint d = a + 3;
            indices.AddRange([a, b, c, b, d, c]);
        }

        return BuildSkinnedMesh([.. positions], [.. normals], [.. uvs], [.. indices], boneIndex: null);
    }

    static OgreMesh BuildVisorBill(Vector3 center, float baseY, float tipY, float startZ, float endZ, float halfWidth)
    {
        var positions = new[]
        {
            center + new Vector3(-halfWidth, baseY, startZ),
            center + new Vector3(halfWidth, baseY, startZ),
            center + new Vector3(halfWidth * 0.85f, tipY, endZ),
            center + new Vector3(-halfWidth * 0.85f, tipY, endZ),
        };
        var normals = new[] { Vector3.UnitY, Vector3.UnitY, Vector3.UnitY, Vector3.UnitY };
        var uvs = new[] { Vector2.Zero, Vector2.UnitX, Vector2.One, Vector2.UnitY };
        return BuildSkinnedMesh(positions, normals, uvs, [0, 2, 1, 0, 3, 2], boneIndex: null);
    }

    static byte[] SerializeSimpleOgreMesh(OgreMesh mesh)
    {
        var sub = mesh.SubMeshes[0];
        var pts = sub.VertexData!.ReadPositions()!;
        var idx = sub.Indices.Indices;
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        var open = new Stack<long>();

        void Begin(OgreMeshChunk id)
        {
            w.Write((ushort)id);
            open.Push(ms.Position);
            w.Write(0u);
        }

        void End()
        {
            long at = open.Pop(), end = ms.Position;
            ms.Position = at;
            w.Write((uint)(end - at + 2));
            ms.Position = end;
        }

        w.Write((ushort)0x1000);
        w.Write(Encoding.UTF8.GetBytes(OgreMeshReader.Version1100 + "\n"));
        Begin(OgreMeshChunk.Mesh);
        w.Write(false);
        Begin(OgreMeshChunk.SubMesh);
        w.Write(Encoding.UTF8.GetBytes("test\n"));
        w.Write(false);
        w.Write((uint)idx.Length);
        w.Write(true);
        foreach (uint i in idx) w.Write(i);
        Begin(OgreMeshChunk.Geometry);
        w.Write((uint)pts.Length);
        Begin(OgreMeshChunk.GeometryVertexDeclaration);
        Begin(OgreMeshChunk.GeometryVertexElement);
        w.Write((ushort)0);
        w.Write((ushort)OgreVertexElementType.Float3);
        w.Write((ushort)OgreVertexSemantic.Position);
        w.Write((ushort)0);
        w.Write((ushort)0);
        End();
        End();
        Begin(OgreMeshChunk.GeometryVertexBuffer);
        w.Write((ushort)0);
        w.Write((ushort)12);
        Begin(OgreMeshChunk.GeometryVertexBufferData);
        foreach (var p in pts)
        {
            w.Write(p.X);
            w.Write(p.Y);
            w.Write(p.Z);
        }
        End();
        End();
        End();
        Begin(OgreMeshChunk.SubMeshOperation);
        w.Write((ushort)OgreOperationType.TriangleList);
        End();
        End();
        End();
        return ms.ToArray();
    }
}
