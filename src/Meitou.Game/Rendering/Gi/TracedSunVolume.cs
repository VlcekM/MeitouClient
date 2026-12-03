using Meitou.Game.Rendering.Shadows;
using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Gpu.Core;
using Silk.NET.Vulkan;

namespace Meitou.Game.Rendering.Gi;

/// <summary>
/// The traced sun's depth map for what draws no traced pixel (docs/render-shadows.md "Traced sun"): rays from a plane towards the sun, down along the
/// sun's direction, one per texel of <see cref="ShadowPass.SunMapLayers"/> nested squares locked to the world, into the shadow pass's map: the
/// distance to the first caster. The light shafts, the lit dust, the water's foam, the skin's light entry, the reflection and impostors compare with
/// it, so a beam is as continuous as the samples along it and stays put as the camera moves. Render thread only.
/// </summary>
sealed unsafe class TracedSunVolume : IDisposable
{
    /// <summary>
    /// The compute shader: per texel of each traced layer, the nearest of the solids' and the fine and coarse terrain's first hits along the ray.
    /// </summary>
    internal static readonly string Source = $$"""
        #version 460
        #extension GL_EXT_ray_query : require
        #extension GL_EXT_buffer_reference : require
        #extension GL_EXT_buffer_reference_uvec2 : require
        #extension GL_EXT_scalar_block_layout : require
        layout(local_size_x = 8, local_size_y = 8, local_size_z = 1) in;
        {{BindlessTable.Declarations(1)}}
        layout(set = 0, binding = 0) uniform accelerationStructureEXT uScene;
        {{GiShaders.GeometryStruct}}
        layout(set = 0, binding = 1, std430) readonly buffer Geometries { Geometry geometries[]; };
        layout(set = 0, binding = 2, std140) uniform Params
        {
            vec4 eye;       // xyz: the eye relative to the traced origin
            vec4 size;      // x: texels across, y: the layers traced this frame, a bit each
            vec4 sun[3];    // per layer, in the basis it is traced in (ShadowPass.SunMapBases): xyz towards the sun, w the rays' length
            vec4 right[3];  // xyz, w: how far towards the sun the rays start
            vec4 up[3];
            vec4 layers[3]; // x, y: the square's centre along right and up from the eye, z: its half side
        } p;
        layout(set = 0, binding = 3, r32f) uniform writeonly image2DArray uOut;
        layout(buffer_reference, scalar, buffer_reference_align = 4) readonly buffer TexCoord { vec2 v; };
        layout(buffer_reference, scalar, buffer_reference_align = 4) readonly buffer Triangle { uvec3 v; };
        uvec2 offsetBy(uvec2 a, uint bytes) { uint lo = a.x + bytes; return uvec2(lo, a.y + (lo < a.x ? 1u : 0u)); }
        {{TracedSunShaders.CasterCutout}}

        float firstHit(vec3 o, vec4 sun, uint mask, bool opaque, float tMax)
        {
            rayQueryEXT q;
            rayQueryInitializeEXT(q, uScene, opaque ? gl_RayFlagsOpaqueEXT | gl_RayFlagsCullBackFacingTrianglesEXT : 0u, mask, o, 0.0, -sun.xyz, tMax);
            while (rayQueryProceedEXT(q))
            {
                int record = rayQueryGetIntersectionInstanceCustomIndexEXT(q, false) + rayQueryGetIntersectionGeometryIndexEXT(q, false);
                if (casterKept(record, rayQueryGetIntersectionPrimitiveIndexEXT(q, false), rayQueryGetIntersectionBarycentricsEXT(q, false), 2.0)) rayQueryConfirmIntersectionEXT(q);
            }
            return rayQueryGetIntersectionTypeEXT(q, true) != gl_RayQueryCommittedIntersectionNoneEXT ? rayQueryGetIntersectionTEXT(q, true) : 1e9;
        }

        void main()
        {
            ivec3 f = ivec3(gl_GlobalInvocationID);
            int texels = int(p.size.x);
            if (f.x >= texels || f.y >= texels || f.z >= {{ShadowPass.SunMapLayers}} || ((uint(p.size.y) >> uint(f.z)) & 1u) == 0u) return;
            vec2 at = (vec2(f.xy) + 0.5) / float(texels) * 2.0 - 1.0;
            vec4 layer = p.layers[f.z], sun = p.sun[f.z], right = p.right[f.z];
            vec3 o = p.eye.xyz + right.xyz * (layer.x + at.x * layer.z) + p.up[f.z].xyz * (layer.y + at.y * layer.z) + sun.xyz * right.w;
            // The terrain first (opaque, cheap), then the solids only as far as the ground the ray met: a caster past it would not be the first, and
            // the shorter ray tests fewer cut-out candidates. The coarse terrain counts past its facets' error from the fine grid (a ridge beyond the
            // fine grid, not its own surface over the fine one), so its ray stops that far before the fine hit.
            float fine = firstHit(o, sun, {{(int)TracedSunShaders.TerrainFine}}u, true, sun.w);
            float coarseReach = min(sun.w, fine - {{(int)TracedSunShaders.CoarseTerrainBlind}}.0);
            float ground = fine;
            if (coarseReach > 0.0) ground = min(ground, firstHit(o, sun, {{(int)TracedSunShaders.TerrainCoarse}}u, true, coarseReach));
            float first = ground;
            float solidReach = min(sun.w, ground);
            if (solidReach > 0.0) first = min(first, firstHit(o, sun, {{(int)TracedSunShaders.VolumeSolids}}u, false, solidReach));
            imageStore(uOut, f, vec4(first));
        }
        """;

    /// <summary>
    /// The shader's <c>Params</c> block (std140).
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct Params
    {
        /// <summary>
        /// The eye relative to the traced origin; the texels across with the layers traced this frame; per layer towards the sun with the rays'
        /// length, the plane's axes (right's w: how far towards the sun the rays start) and the square.
        /// </summary>
        public Vector4 Eye, Size, Sun0, Sun1, Sun2, Right0, Right1, Right2, Up0, Up1, Up2, Layer0, Layer1, Layer2;

        /// <summary>
        /// The constants for <paramref name="shadow"/>'s map this frame, the eye relative to <paramref name="origin"/> (the traced scene's).
        /// </summary>
        public static Params For(ShadowPass shadow, Vector3 origin)
        {
            var layers = shadow.SunMap.Layers;
            var b = shadow.SunMapBases;
            Vector4 Sun(int l) => new(b[l].ToSun, ShadowPass.SunMapRayLength);
            Vector4 Right(int l) => new(b[l].Right, ShadowPass.SunMapHeight);
            Vector4 Up(int l) => new(b[l].Up, 0);

            return new Params
            {
                Eye = new Vector4(shadow.VolumeEye - origin, 0),
                Size = new Vector4(ShadowPass.SunMapTexels, shadow.SunMapMask, 0, 0),
                Sun0 = Sun(0), Sun1 = Sun(1), Sun2 = Sun(2),
                Right0 = Right(0), Right1 = Right(1), Right2 = Right(2),
                Up0 = Up(0), Up1 = Up(1), Up2 = Up(2),
                Layer0 = layers[0], Layer1 = layers[1], Layer2 = layers[2],
            };
        }
    }

    /// <summary>
    /// The device the program, the pipeline and the frame's constants come from.
    /// </summary>
    readonly GpuContext _ctx;

    /// <summary>
    /// The compiled <see cref="Source"/>.
    /// </summary>
    readonly GpuProgram _program;

    /// <summary>
    /// The compute pipeline of <see cref="_program"/>.
    /// </summary>
    readonly GpuComputePipeline _pipeline;

    /// <summary>
    /// Compiles the shader with its four push-descriptor bindings and the bindless table, and makes its pipeline.
    /// </summary>
    public TracedSunVolume(GpuContext ctx)
    {
        this._ctx = ctx;
        _program = ctx.Shaders.Compute(Source, "traced sun volume",
            [
                (0, DescriptorType.AccelerationStructureKhr),
                (1, DescriptorType.StorageBuffer),
                (2, DescriptorType.UniformBuffer),
                (3, DescriptorType.StorageImage),
            ],
            GpuSetLayout.Bindless);
        _pipeline = ctx.Pipelines.Get(new ComputePipelineDesc(_program, "traced sun volume"));
    }

    /// <summary>
    /// Fills <paramref name="shadow"/>'s map for this frame's squares from <paramref name="scene"/>'s top level.
    /// </summary>
    public void Run(GiScene scene, ShadowPass shadow, Vector3 toSun)
    {
        if (scene.Top is null || shadow.TracedVolume is not { } volume) return;

        var parameters = Params.For(shadow, scene.Origin);
        var constants = _ctx.Frame.Constants.Write<Params>(new ReadOnlySpan<Params>(&parameters, 1), 256);

        var cmd = (CommandList)_ctx.BeginNative("traced sun volume");
        cmd.BeginLabel("traced sun volume");
        cmd.Barrier(BarrierBatch.Full);
        Bind(cmd, scene, volume, constants);
        cmd.BindPipeline(_pipeline);
        cmd.BindBindlessTable(_program, 1, GpuBindPoint.Compute);   // the cut-out maps at the candidates
        cmd.Dispatch((ShadowPass.SunMapTexels + 7) / 8, (ShadowPass.SunMapTexels + 7) / 8, ShadowPass.SunMapLayers);
        cmd.Barrier(BarrierBatch.Full);
        cmd.EndLabel();
        _ctx.EndNative(cmd);
    }

    /// <summary>
    /// Pushes the four descriptors: the top level, the geometry records, this frame's <see cref="Params"/> and the shadow pass's map.
    /// </summary>
    void Bind(CommandList cmd, GiScene scene, GpuTexture volume, in Transient constants)
    {
        var top = scene.Top!.Handle;
        var asWrite = new WriteDescriptorSetAccelerationStructureKHR
        {
            SType = StructureType.WriteDescriptorSetAccelerationStructureKhr,
            AccelerationStructureCount = 1,
            PAccelerationStructures = &top,
        };
        var records = new DescriptorBufferInfo(_ctx.Device.BufferAt(scene.Records.Buffer.Index), scene.Records.Offset, scene.Records.Size);
        var uniform = new DescriptorBufferInfo(_ctx.Device.BufferAt(constants.Handle.Index), constants.Offset, (ulong)sizeof(Params));
        var storage = new DescriptorImageInfo(default, _ctx.Device.ViewAt(volume.View().Index), ImageLayout.General);

        var writes = stackalloc WriteDescriptorSet[4];
        writes[0] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            PNext = &asWrite,
            DstBinding = 0,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.AccelerationStructureKhr,
        };
        writes[1] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstBinding = 1,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.StorageBuffer,
            PBufferInfo = &records,
        };
        writes[2] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstBinding = 2,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.UniformBuffer,
            PBufferInfo = &uniform,
        };
        writes[3] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstBinding = 3,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.StorageImage,
            PImageInfo = &storage,
        };
        cmd.PushDescriptors(_program, 0, new ReadOnlySpan<WriteDescriptorSet>(writes, 4), GpuBindPoint.Compute);
    }

    /// <summary>
    /// Releases the program.
    /// </summary>
    public void Dispose() => _ctx.Shaders.Dispose(_program);
}
