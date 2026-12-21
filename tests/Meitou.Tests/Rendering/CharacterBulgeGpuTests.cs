using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Content;
using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Data.Ogre;
using Meitou.Game.Rendering.Characters;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gi;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Gpu.Core;
using Meitou.Game.Rendering.Gpu.Shaders;
using Meitou.Game.Rendering.Metal;
using Meitou.Game.Rendering.Objects;
using Silk.NET.SPIRV;

namespace Meitou.Tests.Rendering;

/// <summary>
/// End-to-end GPU verification of the character bulge compute pipeline: Metal and Vulkan shader compilation for every modified pass,
/// vertex-for-vertex position and normal parity against <see cref="OgreMeshBulge"/> on real Kenshi meshes (male body, female body, coat), lazy
/// zero-allocation when unused, bounded arena eviction, and zero-growth editor drag scratch ring reuse.
/// </summary>
public sealed class CharacterBulgeGpuTests
{
    static readonly GlslProgramCompiler MetalCompiler =
        new(new ShaderCompileOptions { FragmentBindingBase = 0, UseDiskCache = false, HalfPrecision = true });

    static VulkanDevice? TryCreate()
    {
        try
        {
            return VulkanDevice.Create(new VulkanDeviceOptions { Validation = true, Features12 = ["bufferDeviceAddress"] });
        }
        catch (Exception e) when (e is VulkanException or DllNotFoundException or EntryPointNotFoundException
            or Silk.NET.Core.Loader.SymbolLoadingException)
        {
            return null;
        }
    }

    /// <summary>
    /// Every compute kernel and graphics shader variant touched by GPU bulges compiles cleanly to SPIR-V and translates cleanly to MSL without
    /// swallowing <see cref="ShaderCompileException"/>.
    /// </summary>
    [Fact]
    [Slow]
    public void AllBulgeShadersCompileForVulkanAndTranslateToMetal()
    {
        // Compute kernels: bulge bake (argument-buffer set 0), Vulkan/Metal RT skinning and character GI gather (plain set 0 on Metal).
        var bake = MetalShaderLayout.TranslateCompute(MetalCompiler, CharacterBulgeArena.Kernel, null, bindless: false);
        Assert.Contains("compute_main", bake.Msl);

        var skin = MetalShaderLayout.TranslateCompute(MetalCompiler, TracedCharacters.Skin, 0u, bindless: false);
        Assert.Contains("compute_main", skin.Msl);

        var skinIndexed = MetalShaderLayout.TranslateCompute(MetalCompiler, TracedCharacters.SkinIndexed, 0u, bindless: false);
        Assert.Contains("compute_main", skinIndexed.Msl);

        var gather = MetalShaderLayout.TranslateCompute(MetalCompiler, CharacterLightShaders.Gather, 0u, bindless: true);
        Assert.Contains("compute_main", gather.Msl);

        // Character graphics shaders (main colour, depth, motion, visibility ID, visibility resolve) on Metal MSL translation.
        (string Name, string Vs, string Fs)[] variants =
        [
            ("character colour", CharacterShaders.Vertex(), CharacterShaders.Fragment()),
            ("character depth", CharacterShaders.DepthVertex(), CharacterShaders.DepthFragment()),
            ("character motion", CharacterShaders.MotionVertex(), CharacterShaders.MotionFragment()),
            ("character visibility id", CharacterShaders.Vertex(), CharacterVisibilityShaders.IdFragment(rate: false)),
            ("character visibility resolve", CharacterVisibilityShaders.ResolveVertex(), CharacterVisibilityShaders.ResolveFragment()),
        ];

        foreach (var (name, rawVs, rawFs) in variants)
        {
            var (vs, fs) = InterfaceLocations.Apply(rawVs, rawFs);
            vs = MetalShaderLayout.RewriteBindless(vs);
            fs = MetalShaderLayout.RewriteBindless(fs);
            var v = SpirvPatch.RemapBindings(MetalCompiler.CompileNative(vs, fragment: false),
                MetalShaderLayout.VertexBlockBase, 0, MetalShaderLayout.SetStride);
            v = SpirvPatch.BindlessFetchImages(v, NativeShaders.BindlessSet, MetalShaderLayout.TableTotal);
            var f = SpirvPatch.RemapBindings(MetalCompiler.CompileNative(fs, fragment: true), 0, 0, MetalShaderLayout.SetStride);
            f = SpirvPatch.BindlessFetchImages(f, NativeShaders.BindlessSet, MetalShaderLayout.TableTotal);
            string vMsl = MslTranslator.Translate(v, "vertex_main", ExecutionModel.Vertex, argumentBufferSet: NativeShaders.BindlessSet);
            string fMsl = MslTranslator.Translate(f, "fragment_main", ExecutionModel.Fragment, argumentBufferSet: NativeShaders.BindlessSet);
            Assert.False(string.IsNullOrEmpty(vMsl), $"{name}: empty vertex MSL");
            Assert.False(string.IsNullOrEmpty(fMsl), $"{name}: empty fragment MSL");
        }

        // Also compile all variants on Vulkan with validation layers when a Vulkan 1.3 device is available.
        using var d = TryCreate();
        if (d is null) return;
        using (var ctx = new GpuContext(d))
        {
            using var frame = new NativeFrame(ctx, extraStorage: 5);
            using var visFrame = new NativeFrame(ctx, extraStorage: 7);
            frame.Program(CharacterShaders.Vertex(), CharacterShaders.Fragment(), "test char colour");
            frame.Program(CharacterShaders.DepthVertex(), CharacterShaders.DepthFragment(), "test char depth");
            frame.Program(CharacterShaders.MotionVertex(), CharacterShaders.MotionFragment(), "test char motion");
            visFrame.Program(CharacterShaders.Vertex(), CharacterVisibilityShaders.IdFragment(rate: false), "test char vis id");
            visFrame.Program(CharacterVisibilityShaders.ResolveVertex(), CharacterVisibilityShaders.ResolveFragment(), "test char vis resolve");
        }
        Assert.True(d.ValidationErrors == 0, "Validation errors:\n" + string.Join("\n", d.ValidationLog));
    }

    /// <summary>
    /// GPU compute-baked positions and analytic normals match <see cref="OgreMeshBulge.Apply"/> within float rounding across real Kenshi meshes
    /// (male body, female body, and a worn drifter coat) using outward, inward, directional, all-round, ellipsoidal, and bone-aligned bulges.
    /// </summary>
    [Fact]
    [Slow]
    public void GpuBakeMatchesCpuOgreMeshBulgeOnRealMeshes()
    {
        var install = GameInstall.Locate();
        Assert.SkipWhen(install is null, "No Kenshi install");
        using var d = TryCreate();
        Assert.SkipWhen(d is null, "No Vulkan 1.3 device");

        string[] relativeMeshes =
        [
            "data/character/meshes/human/human_male.mesh",
            "data/character/meshes/human/human_female.mesh",
            "data/items/armour/meshes/Drifter_Coat.mesh",
        ];

        // Multi-zone profile exercising every bulge mode: outward front belly, inward waist sides, all-round hips, stretched thigh, rotated
        // bone-aligned shoulder, and an over-cap push that hits MaxPushShare.
        var rotated = Quaternion.CreateFromAxisAngle(Vector3.Normalize(new Vector3(0.3f, 1f, -0.4f)), 0.7f);
        MeshBulge[] bulges =
        [
            new(new Vector3(0, 10.5f, 0.3f), Vector3.UnitZ, 3.2f, 1.35f) { Stretch = new Vector3(1.1f, 0.9f, 1.0f) },
            new(new Vector3(1.1f, 10.8f, 0f), Vector3.UnitX, 2.4f, -0.7f),
            new(new Vector3(-1.1f, 10.8f, 0f), -Vector3.UnitX, 2.4f, -0.7f),
            new(new Vector3(0, 9.2f, -0.3f), Vector3.Zero, 3.4f, 0.9f) { Stretch = new Vector3(1.25f, 0.85f, 1.15f) },
            new(new Vector3(1.4f, 13.5f, 0.2f), Vector3.Normalize(new Vector3(1f, 0.2f, 0.5f)), 2.5f, 2.5f)
            {
                Stretch = new Vector3(1.4f, 0.9f, 1.1f),
                Axes = rotated,
            },
        ];

        using (var ctx = new GpuContext(d!))
        using (var arena = new CharacterBulgeArena(ctx))
        using (var dummyMorph = DeviceBuffer.Create(ctx, 64, BufferUse.Storage, "dummy morph"))
        using (var dummyIb = DeviceBuffer.Create(ctx, 16, BufferUse.Index, "dummy ib"))
        {
            var seq = new BulgeSequence(bulges);
            long frame = 1;

            foreach (string rel in relativeMeshes)
            {
                string full = Path.Combine(install!.Root, rel);
                Assert.True(File.Exists(full), $"Expected Kenshi mesh at {full}");
                var ogre = OgreMeshReader.ReadFile(full);
                var (srcVerts, basePositions, baseNormals) = ExtractVertices(ogre);
                Assert.True(srcVerts.Length > 100, $"{rel}: expected real mesh vertices");

                // CPU reference: apply the exact same bulge sequence to a fresh copy of the positions and normals.
                var cpuPositions = (Vector3[])basePositions.Clone();
                var cpuNormals = (Vector3[])baseNormals.Clone();
                int movedVerts = ApplyCpuReference(cpuPositions, cpuNormals, bulges);
                Assert.True(movedVerts > 50, $"{rel}: test bulges should move vertices");

                // Upload packed character vertices into a real GPU buffer and bake with CharacterBulgeArena.
                byte[] packed = GpuVertex.PackCharacter(srcVerts);
                using var vb = DeviceBuffer.Create(ctx, (ulong)(packed.Length + GpuVertex.CharacterSize),
                    BufferUse.Vertex | BufferUse.Storage, "test char vb");

                var (bMin, bMax) = Bounds(basePositions);
                var gpuPart = new GpuObjectPart
                {
                    SubMeshIndex = 0,
                    MaterialName = "test",
                    HasTangents = false,
                    HasColours = false,
                    Vertices = vb,
                    Indices = dummyIb,
                    Offset = [0],
                    Count = [0],
                    Stride = GpuVertex.CharacterSize,
                    VertexCount = srcVerts.Length,
                    BindMin = bMin,
                    BindMax = bMax,
                };
                var gpuMesh = new GpuObjectMesh { Distances = [0], Manual = [null], Centre = Vector3.Zero, Radius = 20 };
                gpuMesh.Parts.Add(gpuPart);
                var asset = MakeTestAsset(gpuMesh, seq);

                ctx.BeginFrame();
                using (var uploads = ctx.Uploads.Begin()) uploads.Write(vb, 0, packed);
                arena.BakeFrame([asset], dummyMorph.Binding(ctx.Frame), frame++);
                uint bakedTag = asset.Parts[0].BulgeBases![0];
                Assert.True((bakedTag & CharacterShaders.BulgeDeltaBit) != 0);
                uint bakedOffset = bakedTag & ~CharacterShaders.BulgeDeltaBit;

                using var readback = ReadbackBuffer.Create(ctx, (ulong)srcVerts.Length * 16, "bulge parity readback");
                arena.CopyRangeForReadback(bakedOffset, srcVerts.Length, readback);
                ctx.EndFrame();
                d!.Frames.WaitAll();

                var raw = MemoryMarshal.Cast<byte, uint>(readback.Read(0, (ulong)srcVerts.Length * 16)).ToArray();

                float maxPosErr = 0f;
                float minNormalDot = 1f;
                int normalChecked = 0;

                for (int i = 0; i < srcVerts.Length; i++)
                {
                    int o = i * 4;
                    var delta = new Vector3(
                        BitConverter.UInt32BitsToSingle(raw[o]),
                        BitConverter.UInt32BitsToSingle(raw[o + 1]),
                        BitConverter.UInt32BitsToSingle(raw[o + 2]));
                    uint packedN = raw[o + 3];

                    var gpuPos = basePositions[i] + delta;
                    float posErr = Vector3.Distance(gpuPos, cpuPositions[i]);
                    if (posErr > maxPosErr) maxPosErr = posErr;

                    if (baseNormals[i].LengthSquared() > 0.25f)
                    {
                        // Account for SNORM16 input quantization of baseNormals[i] in GpuVertex.PackCharacter.
                        var quantBaseN = QuantizeNormal(baseNormals[i]);
                        var gpuN = packedN == 0x80008000u ? quantBaseN : OctDecode(packedN);
                        var cpuN = Vector3.Normalize(cpuNormals[i]);
                        float dot = Vector3.Dot(gpuN, cpuN);
                        if (dot < minNormalDot) minNormalDot = dot;
                        normalChecked++;
                    }
                }

                // Exact float position match (< 1e-4 units on real Kenshi meshes).
                Assert.True(maxPosErr < 1e-4f, $"{rel}: max position error {maxPosErr:E3}");
                // Analytic Jacobian + 16-bit oct encoding matches CPU central differences (h=1e-3) tightly (> 0.995 cosine, worst case at
                // grazing falloff edges where finite differences smooth across the r = reach boundary).
                Assert.True(normalChecked > 100);
                Assert.True(minNormalDot > 0.995f, $"{rel}: worst normal dot {minNormalDot:F6}");
            }

            // Also verify the engine-choice ordering: face morphs applied before bulges into one delta slot on real human_male.mesh head vertices.
            string maleFull = Path.Combine(install!.Root, relativeMeshes[0]);
            var maleOgre = OgreMeshReader.ReadFile(maleFull);
            var (maleVerts, maleBasePos, maleBaseNorm) = ExtractVertices(maleOgre);
            var (mMin, mMax) = Bounds(maleBasePos);
            float headMinY = mMax.Y - 2.6f;

            var morphSlotList = new List<Vector4>();
            var headCpuPos = new Vector3[maleVerts.Length];
            for (int i = 0; i < maleVerts.Length; i++)
            {
                if (maleBasePos[i].Y >= headMinY)
                {
                    var dMorph = new Vector3(MathF.Sign(maleBasePos[i].X) * 0.14f, 0.06f, 0.18f);
                    morphSlotList.Add(new Vector4(dMorph, 0f));
                    uint slot = (uint)morphSlotList.Count;   // 1-based slot stored in Vertex.Colour.X, matching CharacterMorphs
                    maleVerts[i] = maleVerts[i] with { Colour = new Vector4(BitConverter.UInt32BitsToSingle(slot), 0f, 0f, 0f) };
                    headCpuPos[i] = maleBasePos[i] + dMorph;
                }
                else
                {
                    headCpuPos[i] = maleBasePos[i];
                }
            }
            Assert.True(morphSlotList.Count > 50, "Expected head vertices in human_male.mesh");
            var morphDeltas = morphSlotList.ToArray();

            var headBulges = new MeshBulge[]
            {
                new(new Vector3(0.42f, mMax.Y - 1.1f, 0.35f), Vector3.Normalize(new Vector3(0.85f, -0.2f, 0.45f)), 1.4f, 0.42f),
                new(new Vector3(-0.42f, mMax.Y - 1.1f, 0.35f), Vector3.Normalize(new Vector3(-0.85f, -0.2f, 0.45f)), 1.4f, -0.35f),
            };
            var headCpuNorm = (Vector3[])maleBaseNorm.Clone();
            int headMoved = ApplyCpuReference(headCpuPos, headCpuNorm, headBulges);
            Assert.True(headMoved > 30, "Expected cheek/jaw bulges to deform morphed head vertices");

            using var morphArena = new MorphArena(ctx);
            byte[] malePacked = GpuVertex.PackCharacter(maleVerts);
            using var maleVb = DeviceBuffer.Create(ctx, (ulong)(malePacked.Length + GpuVertex.CharacterSize),
                BufferUse.Vertex | BufferUse.Storage, "test morphed head vb");
            var maleGpuPart = new GpuObjectPart
            {
                SubMeshIndex = 0,
                MaterialName = "test",
                HasTangents = false,
                HasColours = false,
                Vertices = maleVb,
                Indices = dummyIb,
                Offset = [0],
                Count = [0],
                Stride = GpuVertex.CharacterSize,
                VertexCount = maleVerts.Length,
                BindMin = mMin,
                BindMax = mMax,
            };
            var maleGpuMesh = new GpuObjectMesh { Distances = [0], Manual = [null], Centre = Vector3.Zero, Radius = 20 };
            maleGpuMesh.Parts.Add(maleGpuPart);
            var headAsset = MakeTestAsset(maleGpuMesh, new BulgeSequence(headBulges));
            headAsset.Parts[0].Morphed = true;

            ctx.BeginFrame();
            using (var uploads = ctx.Uploads.Begin()) uploads.Write(maleVb, 0, malePacked);
            headAsset.MorphBase = morphArena.Add("test-head-morph", morphDeltas);
            headAsset.MorphMaxDelta = CharacterContent.MaxDeltaLength(morphDeltas);
            arena.BakeFrame([headAsset], morphArena.Binding(ctx.Frame), frame++);
            uint headTag = headAsset.Parts[0].BulgeBases![0];
            Assert.True((headTag & CharacterShaders.BulgeDeltaBit) != 0);
            uint headOffset = headTag & ~CharacterShaders.BulgeDeltaBit;

            using var headReadback = ReadbackBuffer.Create(ctx, (ulong)maleVerts.Length * 16, "morph bulge parity readback");
            arena.CopyRangeForReadback(headOffset, maleVerts.Length, headReadback);
            ctx.EndFrame();
            d!.Frames.WaitAll();

            var headRaw = MemoryMarshal.Cast<byte, uint>(headReadback.Read(0, (ulong)maleVerts.Length * 16)).ToArray();
            float headMaxPosErr = 0f;
            float headMinNormDot = 1f;
            for (int i = 0; i < maleVerts.Length; i++)
            {
                int o = i * 4;
                var delta = new Vector3(
                    BitConverter.UInt32BitsToSingle(headRaw[o]),
                    BitConverter.UInt32BitsToSingle(headRaw[o + 1]),
                    BitConverter.UInt32BitsToSingle(headRaw[o + 2]));
                uint packedN = headRaw[o + 3];

                var gpuPos = maleBasePos[i] + delta;
                float err = Vector3.Distance(gpuPos, headCpuPos[i]);
                if (err > headMaxPosErr) headMaxPosErr = err;

                if (maleBaseNorm[i].LengthSquared() > 0.25f)
                {
                    var quantBaseN = QuantizeNormal(maleBaseNorm[i]);
                    var gpuN = packedN == 0x80008000u ? quantBaseN : OctDecode(packedN);
                    var cpuN = Vector3.Normalize(headCpuNorm[i]);
                    float dot = Vector3.Dot(gpuN, cpuN);
                    if (dot < headMinNormDot) headMinNormDot = dot;
                }
            }

            Assert.True(headMaxPosErr < 1e-4f, $"morphed head: max position error {headMaxPosErr:E3}");
            Assert.True(headMinNormDot > 0.995f, $"morphed head: worst normal dot {headMinNormDot:F6}");
        }

        Assert.True(d!.ValidationErrors == 0, "Validation errors:\n" + string.Join("\n", d.ValidationLog));
    }

    /// <summary>
    /// Verifies zero GPU allocation when unused, strict cap enforcement with LRU/idle eviction under pressure, and zero arena growth during
    /// continuous 60-frame editor slider drags via the rotating scratch ring.
    /// </summary>
    [Fact]
    [Slow]
    public void ArenaIsLazyBoundedEvictsAndScratchRingDoesNotGrow()
    {
        using var d = TryCreate();
        Assert.SkipWhen(d is null, "No Vulkan 1.3 device");

        const int verts = 1024;
        var srcVerts = new Vertex[verts];
        for (int i = 0; i < verts; i++)
        {
            float a = i * 0.01f;
            srcVerts[i] = new Vertex
            {
                Position = new Vector3(MathF.Cos(a), 10f + (i % 16) * 0.1f, MathF.Sin(a)),
                Normal = Vector3.Normalize(new Vector3(MathF.Cos(a), 0f, MathF.Sin(a))),
            };
        }
        byte[] packed = GpuVertex.PackCharacter(srcVerts);

        // 256 KB cap holds at most ~16 parts (each 1024 * 16 = 16 KB), forcing eviction on 30 distinct cached shapes.
        const ulong smallCap = 256ul << 10;

        using (var ctx = new GpuContext(d!))
        using (var arena = new CharacterBulgeArena(ctx, maxBytes: smallCap))
        using (var dummyMorph = DeviceBuffer.Create(ctx, 64, BufferUse.Storage, "dummy morph"))
        using (var dummyIb = DeviceBuffer.Create(ctx, 16, BufferUse.Index, "dummy ib"))
        using (var vb = DeviceBuffer.Create(ctx, (ulong)(packed.Length + GpuVertex.CharacterSize),
            BufferUse.Vertex | BufferUse.Storage, "synthetic vb"))
        {
            var gpuPart = new GpuObjectPart
            {
                SubMeshIndex = 0,
                MaterialName = "test",
                HasTangents = false,
                HasColours = false,
                Vertices = vb,
                Indices = dummyIb,
                Offset = [0],
                Count = [0],
                Stride = GpuVertex.CharacterSize,
                VertexCount = verts,
                BindMin = new Vector3(-2, 9, -2),
                BindMax = new Vector3(2, 13, 2),
            };
            var gpuMesh = new GpuObjectMesh { Distances = [0], Manual = [null], Centre = Vector3.Zero, Radius = 20 };
            gpuMesh.Parts.Add(gpuPart);

            // 1. Unbulged asset: zero GPU allocation and zero dispatches.
            var unbulged = MakeTestAsset(gpuMesh, null);
            ctx.BeginFrame();
            using (var uploads = ctx.Uploads.Begin()) uploads.Write(vb, 0, packed);
            arena.BakeFrame([unbulged], dummyMorph.Binding(ctx.Frame), frame: 1);
            ctx.EndFrame();
            d!.Frames.WaitAll();
            Assert.Equal(0, arena.Bytes);
            Assert.Equal(0, arena.Entries);
            Assert.Equal(0, arena.BakesLastFrame);

            // 2. Continuous 60-frame editor drag (Blending = true): uses scratch ring only, 0 permanent entries, 0 growth.
            var baseSeq = new BulgeSequence([new MeshBulge(new Vector3(0, 10, 0), Vector3.UnitZ, 3, 0.2f)]);
            var dragAsset = MakeTestAsset(gpuMesh, baseSeq);
            dragAsset.Blending = true;
            long capAfterWarmup = 0;
            for (int f = 2; f <= 61; f++)
            {
                dragAsset.ActiveBulges = new BulgeSequence(
                    [new MeshBulge(new Vector3(0, 10, 0), Vector3.UnitZ, 3, 0.2f + f * 0.01f)]);
                ctx.BeginFrame();
                arena.BakeFrame([dragAsset], dummyMorph.Binding(ctx.Frame), frame: f);
                ctx.EndFrame();
                if (f == 5) capAfterWarmup = arena.Bytes;
                Assert.Equal(0, arena.Entries);
                Assert.Equal(1, arena.BakesLastFrame);
                Assert.True((dragAsset.Parts[0].BulgeBases![0] & CharacterShaders.BulgeDeltaBit) != 0);
            }
            d.Frames.WaitAll();
            Assert.Equal(capAfterWarmup, arena.Bytes);
            Assert.True((ulong)arena.Bytes <= smallCap);

            // 3. Cached world crowd exceeding cap: stays <= smallCap and evicts old entries cleanly.
            long stamp = 100;
            for (int k = 0; k < 40; k++)
            {
                var seq = new BulgeSequence(
                    [new MeshBulge(new Vector3(0, 10, 0), Vector3.UnitZ, 3, 0.1f + k * 0.025f)]);
                var asset = MakeTestAsset(gpuMesh, seq);
                // Advance frame stamp past FramesInFlight + 1 between waves so older entries are eligible for LRU eviction.
                stamp += 6;
                ctx.BeginFrame();
                arena.BakeFrame([asset], dummyMorph.Binding(ctx.Frame), frame: stamp);
                ctx.EndFrame();
                Assert.True((ulong)arena.Bytes <= smallCap, $"Arena exceeded cap: {arena.Bytes} > {smallCap}");
            }
            d.Frames.WaitAll();
            Assert.True(arena.Evictions > 0, "Expected LRU/idle evictions under cap pressure");
        }

        Assert.True(d!.ValidationErrors == 0, "Validation errors:\n" + string.Join("\n", d.ValidationLog));
    }

    static (Vertex[] Verts, Vector3[] Positions, Vector3[] Normals) ExtractVertices(OgreMesh mesh)
    {
        var list = new List<Vertex>();
        var posList = new List<Vector3>();
        var normList = new List<Vector3>();

        void AddBlock(OgreVertexData? vd)
        {
            if (vd is null) return;
            var pos = vd.ReadPositions();
            if (pos is null) return;
            var normElem = vd.Find(OgreVertexSemantic.Normal);
            var normFloats = normElem is not null ? vd.ReadFloats(normElem) : null;
            int nStride = normElem is not null ? normElem.Type.ComponentCount() : 0;
            for (int i = 0; i < pos.Length; i++)
            {
                var n = normFloats is not null && i * nStride + 2 < normFloats.Length
                    ? new Vector3(normFloats[i * nStride], normFloats[i * nStride + 1], normFloats[i * nStride + 2])
                    : Vector3.UnitY;
                list.Add(new Vertex { Position = pos[i], Normal = n });
                posList.Add(pos[i]);
                normList.Add(n);
            }
        }

        AddBlock(mesh.SharedVertexData);
        foreach (var sm in mesh.SubMeshes)
            if (!sm.UseSharedVertices) AddBlock(sm.VertexData);

        return ([.. list], [.. posList], [.. normList]);
    }

    static int ApplyCpuReference(Vector3[] positions, Vector3[] normals, ReadOnlySpan<MeshBulge> bulges)
    {
        int moved = 0;
        for (int i = 0; i < positions.Length; i++)
        {
            var p = positions[i];
            var n = normals[i];
            var orig = p;
            for (int b = 0; b < bulges.Length; b++)
            {
                n = OgreMeshBulge.MoveNormal(p, n, bulges[b]);
                p = OgreMeshBulge.Move(p, bulges[b]);
            }
            if (p != orig) moved++;
            positions[i] = p;
            normals[i] = n;
        }
        return moved;
    }

    static (Vector3 Min, Vector3 Max) Bounds(Vector3[] positions)
    {
        var min = new Vector3(float.PositiveInfinity);
        var max = new Vector3(float.NegativeInfinity);
        for (int i = 0; i < positions.Length; i++)
        {
            min = Vector3.Min(min, positions[i]);
            max = Vector3.Max(max, positions[i]);
        }
        return (min, max);
    }

    static CharacterAsset MakeTestAsset(GpuObjectMesh mesh, BulgeSequence? bulges)
    {
        var part = new AssetPart
        {
            Label = "test",
            Mesh = mesh,
            Material = new PartMaterial(),
            BoundsCentre = Vector3.Zero,
            BoundsRadius = 20,
            Shared = true,
            IsBody = true,
        };
        var rig = new SkeletonRig(new OgreSkeleton());
        var asset = new CharacterAsset
        {
            Appearance = new CharacterAppearance { Race = GameRecord.Synthetic("1-test", FcsRecordType.Race, "Test") },
            Rig = rig,
            PlacedBulges = bulges,
            ActiveBulges = bulges,
        };
        asset.Parts.Add(part);
        return asset;
    }

    static Vector3 QuantizeNormal(Vector3 n)
    {
        var v = Vector3.Normalize(n);
        static float S16(float f) => Math.Clamp(MathF.Round(Math.Clamp(f, -1f, 1f) * 32767f) / 32767f, -1f, 1f);
        return Vector3.Normalize(new Vector3(S16(v.X), S16(v.Y), S16(v.Z)));
    }

    static Vector3 OctDecode(uint packed)
    {
        short sx = unchecked((short)(packed & 0xFFFFu));
        short sy = unchecked((short)(packed >> 16));
        float x = Math.Max(sx / 32767f, -1f);
        float y = Math.Max(sy / 32767f, -1f);
        float z = 1f - MathF.Abs(x) - MathF.Abs(y);
        if (z < 0f)
        {
            float ox = (1f - MathF.Abs(y)) * (x >= 0f ? 1f : -1f);
            float oy = (1f - MathF.Abs(x)) * (y >= 0f ? 1f : -1f);
            (x, y) = (ox, oy);
        }
        return Vector3.Normalize(new Vector3(x, y, z));
    }
}
