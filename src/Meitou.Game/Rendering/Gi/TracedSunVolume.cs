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
            vec4 window[3]; // the cache (TracedSunCache): x, y the square's corner cell, z, w the corner cell of the window the cache holds
            vec4 cache[3];  // x: 1 when the cache may be read, y: how far above this frame's plane its rays start, z, w: the cell they're placed from
            vec4 anchor[3]; // xyz: where that cell's cached ray starts, relative to the traced origin; w: the texel's side
            uvec4 marks[{{3 * TracedSunCache.MarkWords / 4}}]; // per layer the tiles to trace again, a bit each (TracedSunCache.Mark)
            uvec4 moving[{{3 * TracedSunCache.MarkWords / 4}}]; // per layer the tiles whose rays may cross what moves
        } p;
        layout(set = 0, binding = 3, r32f) uniform writeonly image2DArray uOut;
        layout(set = 0, binding = 4, rg32f) uniform image2DArray uCache;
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

        // The terrain's first hit along the ray from o, as far as reach. The coarse terrain counts past its facets' error from the fine grid (a
        // ridge beyond the fine grid, not its own surface over the fine one), so its ray stops that far before the fine hit.
        float groundHit(vec3 o, vec4 sun, float reach)
        {
            float fine = firstHit(o, sun, {{(int)TracedSunShaders.TerrainFine}}u, true, reach);
            float coarseReach = min(reach, fine - {{(int)TracedSunShaders.CoarseTerrainBlind}}.0);
            return coarseReach > 0.0 ? min(fine, firstHit(o, sun, {{(int)TracedSunShaders.TerrainCoarse}}u, true, coarseReach)) : fine;
        }

        // The still scene's first hit along the ray from o, as far as reach: the ground, then what stands still only as far as it (a caster past it
        // would not be the first, and the shorter ray tests fewer cut-out candidates).
        float stillHit(vec3 o, vec4 sun, float reach)
        {
            float ground = groundHit(o, sun, reach);
            float solidReach = min(reach, ground);
            return solidReach > 0.0 ? min(ground, firstHit(o, sun, {{(int)TracedSunShaders.VolumeStill}}u, false, solidReach)) : ground;
        }

        // The slot's tile in its layer's tile marks: the uvec4, its word, the bit.
        ivec3 tileBit(ivec3 slot)
        {
            ivec2 at = slot.xy >> {{TracedSunCache.TileShift}};
            int tile = at.y * {{ShadowPass.SunMapTexels >> TracedSunCache.TileShift}} + at.x;
            return ivec3(slot.z * {{TracedSunCache.MarkWords / 4}} + (tile >> 7), (tile >> 5) & 3, tile & 31);
        }

        // Whether a still solid that came, went or changed may cross the rays of the slot's tile.
        bool marked(ivec3 slot)
        {
            ivec3 t = tileBit(slot);
            return ((p.marks[t.x][t.y] >> uint(t.z)) & 1u) != 0u;
        }

        // Whether what moves may cross the rays of the slot's tile.
        bool mayMove(ivec3 slot)
        {
            ivec3 t = tileBit(slot);
            return ((p.moving[t.x][t.y] >> uint(t.z)) & 1u) != 0u;
        }

        // The still scene's hit from this frame's plane (TracedSunCache). Per texel the cache holds a hit and the start its ray left from, both along
        // the cached ray from the cache's start, with nothing between them: it answers every frame whose plane's start lies between the two. Else,
        // or where the cell is new or a change marks its tile, traced again, placed from the cache's anchor cell (so a cell's ray is the same
        // whichever frame traces it): from a margin before this frame's start (the cache's start at most), and from the start itself when that ray's
        // hit lies before it (above this frame's plane, where a low sun meets the hills); kept.
        float cachedStill(ivec3 f, vec4 sun, int texels)
        {
            vec4 window = p.window[f.z], cache = p.cache[f.z];
            ivec2 cell = ivec2(window.xy) + f.xy, kept = ivec2(window.zw);
            ivec3 slot = ivec3(cell & (texels - 1), f.z);
            float s = cache.y;
            bool held = cache.x > 0.5 && all(greaterThanEqual(cell, kept)) && all(lessThan(cell, kept + texels)) && !marked(slot);
            vec2 hit = held ? imageLoad(uCache, slot).rg : vec2(-1.0);
            if (!(hit.y <= s && s <= hit.x))
            {
                vec4 anchor = p.anchor[f.z];
                vec2 along = (vec2(cell - ivec2(cache.zw)) + 0.5) * anchor.w;
                vec3 start = anchor.xyz + p.right[f.z].xyz * along.x + p.up[f.z].xyz * along.y;
                float reach = sun.w + {{2 * (int)TracedSunCache.Margin}}.0;
                float from = max(s - {{(int)TracedSunCache.Margin}}.0, 0.0);
                hit = vec2(from + stillHit(start - sun.xyz * from, sun, reach - from), from);
                if (hit.x < s) hit = vec2(s + stillHit(start - sun.xyz * s, sun, reach - s), s);
                imageStore(uCache, slot, vec4(hit, 0.0, 0.0));
            }

            float first = hit.x - s;
            return first > sun.w ? 1e9 : first;
        }

        void main()
        {
            ivec3 f = ivec3(gl_GlobalInvocationID);
            int texels = int(p.size.x);
            if (f.x >= texels || f.y >= texels || f.z >= {{ShadowPass.SunMapLayers}} || ((uint(p.size.y) >> uint(f.z)) & 1u) == 0u) return;
            vec2 at = (vec2(f.xy) + 0.5) / float(texels) * 2.0 - 1.0;
            vec4 layer = p.layers[f.z], sun = p.sun[f.z], right = p.right[f.z];
            vec3 o = p.eye.xyz + right.xyz * (layer.x + at.x * layer.z) + p.up[f.z].xyz * (layer.y + at.y * layer.z) + sun.xyz * right.w;
            // The still scene from the cache, then what moves only as far as it, on the tiles its spheres' rays cross.
            float first = cachedStill(f, sun, texels);
            float moverReach = min(sun.w, first);
            ivec3 slot = ivec3((ivec2(p.window[f.z].xy) + f.xy) & (texels - 1), f.z);
            if (moverReach > 0.0 && mayMove(slot)) first = min(first, firstHit(o, sun, {{(int)TracedSunShaders.VolumeMovers}}u, false, moverReach));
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
        /// length, the plane's axes (right's w: how far towards the sun the rays start) and the square; per layer the cache's windows, its
        /// state and its anchor (<see cref="TracedSunCache.Frame"/>).
        /// </summary>
        public Vector4 Eye, Size, Sun0, Sun1, Sun2, Right0, Right1, Right2, Up0, Up1, Up2, Layer0, Layer1, Layer2, Window0, Window1, Window2, Cache0, Cache1,
            Cache2, Anchor0, Anchor1, Anchor2;

        /// <summary>
        /// Per layer the tiles the cache traces again (<see cref="TracedSunCache.MarkWords"/> words each).
        /// </summary>
        public fixed uint Marks[ShadowPass.SunMapLayers * TracedSunCache.MarkWords];

        /// <summary>
        /// Per layer the tiles whose rays may cross what moves.
        /// </summary>
        public fixed uint Moving[ShadowPass.SunMapLayers * TracedSunCache.MarkWords];

        /// <summary>
        /// The constants for <paramref name="shadow"/>'s map this frame, the eye relative to <paramref name="origin"/> (the traced scene's), the
        /// cache told the scene's terrain (<paramref name="groundHash"/>), its still solids that changed (<paramref name="changes"/>) and what moves
        /// (<paramref name="movers"/>, world spheres).
        /// </summary>
        public static Params For(ShadowPass shadow, Vector3 origin, ulong groundHash, TracedSunChanges changes, ReadOnlySpan<Vector4> movers)
        {
            var p = new Params();
            int n = ShadowPass.SunMapLayers;
            Span<Vector4> cache = stackalloc Vector4[3 * n];
            var marks = new Span<uint>(p.Marks, ShadowPass.SunMapLayers * TracedSunCache.MarkWords);
            var moving = new Span<uint>(p.Moving, ShadowPass.SunMapLayers * TracedSunCache.MarkWords);
            shadow.SunMapCache!.Frame(shadow, origin, groundHash, changes, cache[..n], cache[n..(2 * n)], cache[(2 * n)..], marks, movers, moving);
            var layers = shadow.SunMap.Layers;
            var b = shadow.SunMapBases;
            Vector4 Sun(int l) => new(b[l].ToSun, ShadowPass.SunMapRayLength);
            Vector4 Right(int l) => new(b[l].Right, ShadowPass.SunMapHeight);
            Vector4 Up(int l) => new(b[l].Up, 0);

            p.Eye = new Vector4(shadow.VolumeEye - origin, 0);
            p.Size = new Vector4(ShadowPass.SunMapTexels, shadow.SunMapMask, 0, 0);
            (p.Sun0, p.Sun1, p.Sun2) = (Sun(0), Sun(1), Sun(2));
            (p.Right0, p.Right1, p.Right2) = (Right(0), Right(1), Right(2));
            (p.Up0, p.Up1, p.Up2) = (Up(0), Up(1), Up(2));
            (p.Layer0, p.Layer1, p.Layer2) = (layers[0], layers[1], layers[2]);
            (p.Window0, p.Window1, p.Window2) = (cache[0], cache[1], cache[2]);
            (p.Cache0, p.Cache1, p.Cache2) = (cache[3], cache[4], cache[5]);
            (p.Anchor0, p.Anchor1, p.Anchor2) = (cache[6], cache[7], cache[8]);
            return p;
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
    /// Compiles the shader with its five push-descriptor bindings and the bindless table, and makes its pipeline.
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
                (4, DescriptorType.StorageImage),
            ],
            GpuSetLayout.Bindless);
        _pipeline = ctx.Pipelines.Get(new ComputePipelineDesc(_program, "traced sun volume"));
    }

    /// <summary>
    /// This frame's movers, as spheres.
    /// </summary>
    readonly List<(Vector3 Centre, float Radius)> _movers = [];

    /// <summary>
    /// The same, as the cache takes them.
    /// </summary>
    readonly List<Vector4> _moverSpheres = [];

    /// <summary>
    /// What moves in <paramref name="scene"/> this frame (characters, objects that moved in the last second), as world spheres.
    /// </summary>
    ReadOnlySpan<Vector4> Movers(GiScene scene)
    {
        _movers.Clear();
        _moverSpheres.Clear();
        scene.CollectMovers(_movers);
        foreach (var (centre, radius) in _movers) _moverSpheres.Add(new Vector4(centre, radius));
        return CollectionsMarshal.AsSpan(_moverSpheres);
    }

    /// <summary>
    /// Fills <paramref name="shadow"/>'s map for this frame's squares from <paramref name="scene"/>'s top level.
    /// </summary>
    public void Run(GiScene scene, ShadowPass shadow, Vector3 toSun)
    {
        if (scene.Top is null || shadow.TracedVolume is not { } volume) return;

        var parameters = Params.For(shadow, scene.Origin, scene.GroundHash, scene.SunChanges, Movers(scene));
        var constants = _ctx.Frame.Constants.Write<Params>(new ReadOnlySpan<Params>(&parameters, 1), 256);

        var cmd = (CommandList)_ctx.BeginNative("traced sun volume");
        cmd.BeginLabel("traced sun volume");
        cmd.Barrier(BarrierBatch.Full);
        Bind(cmd, scene, volume, shadow.SunMapCache!.Texture, constants);
        cmd.BindPipeline(_pipeline);
        cmd.BindBindlessTable(_program, 1, GpuBindPoint.Compute);   // the cut-out maps at the candidates
        cmd.Dispatch((ShadowPass.SunMapTexels + 7) / 8, (ShadowPass.SunMapTexels + 7) / 8, ShadowPass.SunMapLayers);
        cmd.Barrier(BarrierBatch.Full);
        cmd.EndLabel();
        _ctx.EndNative(cmd);
    }

    /// <summary>
    /// Pushes the five descriptors: the top level, the geometry records, this frame's <see cref="Params"/>, the shadow pass's map and its cache.
    /// </summary>
    void Bind(CommandList cmd, GiScene scene, GpuTexture volume, GpuTexture cache, in Transient constants)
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
        var kept = new DescriptorImageInfo(default, _ctx.Device.ViewAt(cache.View().Index), ImageLayout.General);

        var writes = stackalloc WriteDescriptorSet[5];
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
        writes[4] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstBinding = 4,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.StorageImage,
            PImageInfo = &kept,
        };
        cmd.PushDescriptors(_program, 0, new ReadOnlySpan<WriteDescriptorSet>(writes, 5), GpuBindPoint.Compute);
    }

    /// <summary>
    /// Releases the program.
    /// </summary>
    public void Dispose() => _ctx.Shaders.Dispose(_program);

}
