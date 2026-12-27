using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Gpu.Core;
using Meitou.Game.Rendering.Frame;
using Silk.NET.Vulkan;

namespace Meitou.Game.Rendering.Gi;

/// <summary>
/// The ground side of the terrain-object blend (docs/render-objects.md "Terrain-object blend"; KenshiNative's <c>fx_tob_weight_ps</c>): for every
/// pixel the terrain's resolve will shade, how far the nearest object stands from it along the level, out to
/// <see cref="GroundBandShaders.GroundReach"/>; the resolve then takes the contact band's material by that distance (<c>TerrainShaders</c>
/// <c>resolveGroundSide</c>). Eight level rays from <see cref="GroundBandShaders.GroundLift"/> of the band's height over the ground, against the
/// objects alone (not the terrain, the foliage or the characters), for each block of 4x4 pixels: eight of its pixels trace one direction each (one
/// without ground from the block's first ground pixel), and every pixel takes its own distance to the nearest of the eight hits, so the distance
/// keeps to the pixel and shows no blocks. Half a ray a pixel: two a pixel in 2x2 quads cost 0.35 ms at the Hub (RTX 3060 Laptop, 1080p). The
/// distance is the world's, so it does not change with the camera. Render thread only.
/// </summary>
sealed unsafe class GroundSidePass : IDisposable
{
    /// <summary>
    /// Farthest from the eye the ground side is traced: the objects' band ends there (Shaders.MeshFragment <c>groundBlendSurface</c>).
    /// </summary>
    public const float Far = 2400;

    /// <summary>
    /// The GPU context the pass records into.
    /// </summary>
    readonly GpuContext _ctx;

    /// <summary>
    /// The trace (<see cref="Trace"/>).
    /// </summary>
    readonly GpuProgram _program;

    /// <summary>
    /// The pipeline of <see cref="_program"/>.
    /// </summary>
    readonly GpuComputePipeline _pipeline;

    /// <summary>
    /// The nearest, clamped sampler the depth and the terrain's prepass target are read with.
    /// </summary>
    readonly GpuSampler _sampler;

    /// <summary>
    /// The trace's constants (its Params block).
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    struct Params
    {
        /// <summary>
        /// NDC, jittered as the frame was, to the position relative to the eye.
        /// </summary>
        public Matrix4x4 Inverse;

        /// <summary>
        /// The eye relative to the traced origin (w the rays' mask); the output size, rays' reach and lift; the full render size and squared max range.
        /// </summary>
        public Vector4 Eye, Size, FullSize;
    }

    /// <summary>
    /// Compiles the trace and makes its pipeline and sampler.
    /// </summary>
    public GroundSidePass(GpuContext ctx)
    {
        _ctx = ctx;
        _program = ctx.Shaders.Compute(Trace, "ground side",
        [
            (0, DescriptorType.CombinedImageSampler), (1, DescriptorType.CombinedImageSampler), (3, DescriptorType.StorageImage),
            (4, DescriptorType.AccelerationStructureKhr), (6, DescriptorType.UniformBuffer),
        ]);
        _pipeline = ctx.Pipelines.Get(new ComputePipelineDesc(_program, "ground side"));
        _sampler = ctx.Samplers.Get(SamplerDesc.Clamped(TextureMinFilter.Nearest, TextureMagFilter.Nearest));
    }

    /// <summary>
    /// Writes to <paramref name="output"/>'s red the distance from each pixel the terrain's prepass drew, and nothing nearer covers, to the nearest
    /// object (the reach where none is that near). <paramref name="terrain"/>: the prepass's target (w the fragment's depth); <paramref
    /// name="inverse"/>:
    /// NDC to the position relative to the eye.
    /// </summary>
    public void Run(GiScene scene, GpuTexture depth, GpuTexture terrain, GpuTexture output, int fullWidth, int fullHeight, int width, int height,
        float far, in Matrix4x4 inverse, Vector3 eye, bool depthOnly = false)
    {
        if (scene.Top is null || far <= 0f) return;

        var parameters = new Params
        {
            Inverse = inverse,
            Eye = new Vector4(eye - scene.Origin, TracedSunShaders.Objects | TracedSunShaders.Foliage),
            Size = new Vector4(width, height, GroundBandShaders.GroundReach, GroundBandShaders.GroundLift * GroundBandShaders.Height),
            FullSize = new Vector4(fullWidth, fullHeight, far * far, depthOnly ? 1f : 0f),
        };
        var constants = _ctx.Frame.Constants.Write<Params>(new ReadOnlySpan<Params>(&parameters, 1), 256);
        var cmd = (CommandList)_ctx.BeginNative("ground side");
        cmd.BeginLabel("ground side");
        var before = new BarrierBatch();
        before.Add(PipelineStageFlags2.ColorAttachmentOutputBit | PipelineStageFlags2.LateFragmentTestsBit | PipelineStageFlags2.EarlyFragmentTestsBit,
            AccessFlags2.ColorAttachmentWriteBit | AccessFlags2.DepthStencilAttachmentWriteBit,
            PipelineStageFlags2.ComputeShaderBit, AccessFlags2.ShaderSampledReadBit);
        cmd.Barrier(before);

        var depthInfo = SampledImage(depth);
        var terrainInfo = SampledImage(terrain);
        var storage = new DescriptorImageInfo(default, _ctx.Device.ViewAt(output.View().Index), ImageLayout.General);
        var top = scene.Top!.Handle;
        var asWrite = new WriteDescriptorSetAccelerationStructureKHR
        {
            SType = StructureType.WriteDescriptorSetAccelerationStructureKhr, AccelerationStructureCount = 1, PAccelerationStructures = &top,
        };
        var uniform = new DescriptorBufferInfo(_ctx.Device.BufferAt(constants.Handle.Index), constants.Offset, (ulong)sizeof(Params));

        var writes = stackalloc WriteDescriptorSet[5];
        writes[0] = Image(0, DescriptorType.CombinedImageSampler, &depthInfo);
        writes[1] = Image(1, DescriptorType.CombinedImageSampler, &terrainInfo);
        writes[2] = Image(3, DescriptorType.StorageImage, &storage);
        writes[3] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet, PNext = &asWrite, DstBinding = 4, DescriptorCount = 1,
            DescriptorType = DescriptorType.AccelerationStructureKhr,
        };
        writes[4] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet, DstBinding = 6, DescriptorCount = 1, DescriptorType = DescriptorType.UniformBuffer,
            PBufferInfo = &uniform,
        };
        cmd.PushDescriptors(_program, 0, new ReadOnlySpan<WriteDescriptorSet>(writes, 5), GpuBindPoint.Compute);

        cmd.BindPipeline(_pipeline);
        cmd.Dispatch((uint)((width + 7) / 8), (uint)((height + 7) / 8));
        var after = new BarrierBatch();
        after.Add(PipelineStageFlags2.ComputeShaderBit, AccessFlags2.ShaderStorageWriteBit,
            PipelineStageFlags2.FragmentShaderBit, AccessFlags2.ShaderSampledReadBit);
        cmd.Barrier(after);
        cmd.EndLabel();
        _ctx.EndNative(cmd);
    }

    /// <summary>
    /// Disposes the trace.
    /// </summary>
    public void Dispose() => _ctx.Shaders.Dispose(_program);

    /// <summary>
    /// <paramref name="texture"/> read through <see cref="_sampler"/>.
    /// </summary>
    DescriptorImageInfo SampledImage(GpuTexture texture) =>
        new(_ctx.Device.SamplerAt(_sampler.Index), _ctx.Device.ViewAt(texture.View().Index), ImageLayout.General);

    /// <summary>
    /// A descriptor write of image <paramref name="info"/> as <paramref name="type"/> at <paramref name="binding"/>.
    /// </summary>
    static WriteDescriptorSet Image(uint binding, DescriptorType type, DescriptorImageInfo* info) =>
        new() { SType = StructureType.WriteDescriptorSet, DstBinding = binding, DescriptorCount = 1, DescriptorType = type, PImageInfo = info };

    /// <summary>
    /// A group of 8x8 pixels as four 4x4 blocks of sixteen consecutive invocations, which share their points and hits through shared memory.
    /// </summary>
    internal static readonly string Trace = $$"""
        #version 460
        #extension GL_EXT_ray_query : require
        layout(local_size_x = 64) in;

        layout(set = 0, binding = 0) uniform sampler2D uDepth;
        layout(set = 0, binding = 1) uniform sampler2D uTerrain;
        layout(set = 0, binding = 3, r16f) uniform writeonly image2D uOut;
        layout(set = 0, binding = 4) uniform accelerationStructureEXT uScene;
        layout(set = 0, binding = 6, std140) uniform Params
        {
            mat4 inverse;      // NDC, jittered as the frame was -> position relative to the eye
            vec4 eye;          // xyz: the eye relative to the traced origin, w: the rays' mask
            vec4 size;         // half-res width, height, the rays' reach, their lift over the ground
            vec4 fullSize;     // full render width, height, squared active trace range, unused
        } p;
        """ + DepthConvention.Glsl + $$"""

        shared vec3 sFrom[64];
        shared float sGround[64];
        shared vec3 sHit[64];

        vec3 pointAt(ivec2 q, float depth)
        {
            vec4 h = p.inverse * vec4((vec2(q) + 0.5) / p.fullSize.xy * 2.0 - 1.0, depth, 1.0);
            return h.xyz / h.w;
        }

        const vec2 LEVEL_DIRS[8] = vec2[8](
            vec2(1.0, 0.0), vec2(0.70710678, 0.70710678), vec2(0.0, 1.0), vec2(-0.70710678, 0.70710678),
            vec2(-1.0, 0.0), vec2(-0.70710678, -0.70710678), vec2(0.0, -1.0), vec2(0.70710678, -0.70710678));

        // The point one level direction first meets an object from, xz and 1 in z; 0 in z where none is within the reach.
        vec3 levelHit(vec3 from, uint direction)
        {
            vec2 dir = LEVEL_DIRS[direction];
            rayQueryEXT q;
            rayQueryInitializeEXT(q, uScene, gl_RayFlagsOpaqueEXT, uint(p.eye.w), from, 0.0, vec3(dir.x, 0.0, dir.y), p.size.z);
            while (rayQueryProceedEXT(q)) { }
            if (rayQueryGetIntersectionTypeEXT(q, true) == gl_RayQueryCommittedIntersectionNoneEXT) return vec3(0.0);
            return vec3(from.xz + dir * rayQueryGetIntersectionTEXT(q, true), 1.0);
        }

        void main()
        {
            // Four blocks of 4x4 pixels, sixteen consecutive invocations each.
            uint index = gl_LocalInvocationIndex;
            uint block = index >> 4u, sub = index & 15u;
            ivec2 px = ivec2(gl_WorkGroupID.xy) * 8 + ivec2(int(block & 1u) * 4 + int(sub & 3u), int(block >> 1u) * 4 + int(sub >> 2u));
            bool inside = px.x < int(p.size.x) && px.y < int(p.size.y);

            // A ground pixel: the terrain's prepass drew it and nothing nearer covers it (as the resolve's resolvePoint tells).
            float ground = 0.0;
            vec3 from = vec3(0.0);
            if (inside)
            {
                ivec2 fullPx = min(px * 2, ivec2(p.fullSize.xy) - 1);
                vec4 terrainG = texelFetch(uTerrain, fullPx, 0);
                float drawn = p.fullSize.w > 0.5 ? terrainG.r : terrainG.w;
                if (drawn != 0.0)
                {
                    float depth = texelFetch(uDepth, fullPx, 0).r;
                    if (depth == drawn && !depthIsSky(depth))
                    {
                        vec3 at = pointAt(fullPx, depth);
                        if (dot(at, at) < p.fullSize.z)
                        {
                            ground = 1.0;
                            from = p.eye.xyz + at + vec3(0.0, p.size.w, 0.0);
                        }
                    }
                }
            }
            sFrom[index] = from;
            sGround[index] = ground;
            barrier();

            // Eight lanes of a block with ground trace one direction each, from their own point or, without ground, from the block's first.
            uint first = index & ~15u;
            int source = -1;
            for (uint i = 0u; i < 16u; i++)
            {
                if (sGround[first + i] > 0.0)
                {
                    source = int(first + i);
                    break;
                }
            }
            vec3 hit = vec3(0.0);
            if (source >= 0 && sub < 8u) hit = levelHit(sFrom[ground > 0.0 ? index : uint(source)], sub);
            sHit[index] = hit;
            barrier();

            // Each pixel's distance to the nearest of its block's eight hits.
            float d = p.size.z;
            for (uint i = 0u; ground > 0.0 && i < 8u; i++)
            {
                vec3 h = sHit[first + i];
                if (h.z > 0.0) d = min(d, length(h.xy - from.xz));
            }
            if (inside) imageStore(uOut, px, vec4(d, 0.0, 0.0, 1.0));
        }
        """;
}
