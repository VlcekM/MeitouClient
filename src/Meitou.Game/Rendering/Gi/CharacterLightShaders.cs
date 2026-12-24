using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Game.Rendering.Characters;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Objects;

namespace Meitou.Game.Rendering.Gi;

/// <summary>
/// The kernels of the characters' gathered light (docs/render-gi.md "Characters"): the light is gathered on surfels fixed to each part (the vertices
/// of its coarsest level), spread over every vertex of the part, and read per pixel at the traced triangle under it. Each surfel takes the same
/// directions every frame, so a still scene gathers the same light whatever the camera, the upscaler's jitter or the screen does.
/// </summary>
static class CharacterLightShaders
{
    #region Layout

    /// <summary>
    /// Rays a surfel gathers its light with, one invocation each: a workgroup a surfel.
    /// </summary>
    public const int Rays = 32;

    /// <summary>
    /// Surfels a vertex's light is spread from (the nearest facing its way).
    /// </summary>
    public const int Spread = 4;

    /// <summary>
    /// A surfel is covered (a garment over skin, a layer under another, the inside of a thigh against the other) as the share of its rays meeting a
    /// character round <see cref="CoverDistance"/> units rises across <see cref="CoverShare"/>: its share fades log-linearly down to
    /// <see cref="CoveredShare"/>, so the vertices round it take their open surfels' without popping when a limb swings across the threshold, and a
    /// surface covered all over (a seat, a belt's pouch) still has its own.
    /// </summary>
    public const float CoverDistance = 0.5f, CoverShare = 0.6f;

    /// <summary>
    /// Half-width of the smooth transitions round <see cref="CoverDistance"/> (as a fraction of it) and <see cref="CoverShare"/>.
    /// </summary>
    public const float CoverDistanceBand = 0.3f, CoverShareBand = 0.15f;

    /// <summary>
    /// The share of its light a covered surfel keeps (<see cref="CoverShare"/>).
    /// </summary>
    public const float CoveredShare = 1f / 32;

    /// <summary>
    /// The share of a light below which it is not known (a vertex whose surfels keep none): above every covered surfel's.
    /// </summary>
    public const float KnownShare = 1e-4f;

    /// <summary>
    /// A surfel whose rays leave it on fewer than this many (the rest start inside another piece of the character: the back of its face is met)
    /// keeps no light: its mean would rest on a few rays.
    /// </summary>
    public const int MinSeenRays = 4;

    /// <summary>
    /// The most a surfel's light is of its smooth sky basis, both encoded (<see cref="Gather"/>): allows bright indoor lamp bounces at night without
    /// clamping while bounding extreme ratios.
    /// </summary>
    public const float MaxRatio = 16f;

    /// <summary>
    /// Floor added to the encoded sky irradiance when forming a character's smooth ratio basis (<see cref="Gather"/> and
    /// <see cref="CharacterOcclusionPass.Apply"/>): keeps the denominator strictly positive at night and indoors without spatial probe cliffs near
    /// walls or doorways.
    /// </summary>
    public const float BasisFloor = 0.05f;

    /// <summary>
    /// World units: a ray meeting a character nearer than the first weighs nothing in the surfel's mean, from the second in full. Such occlusion
    /// (a scabbard on the back, a garment's own folds, a belt on the trousers) is finer than the surfels, which spread it over their whole share as
    /// dark patches moving with the gait; the screen's occlusion (GTAO) draws it per pixel. Without GTAO the rays weigh in full, so the contact
    /// stays (<see cref="GatherPush.Contact"/>). A surfel whose rays nearly all meet such contact takes the mean of every ray that left it.
    /// </summary>
    public const float ContactStart = 0.1f, ContactEnd = 0.25f;

    /// <summary>
    /// Where a traced vertex holds its light (four halves: rgb the light, a the share of it known): bytes 12 to 19, free in both layouts
    /// (<see cref="TracedCharacters"/>' unique vertices, Metal's corners).
    /// </summary>
    public const uint LightSlot = 12;

    /// <summary>
    /// Where a Metal corner holds the index of its vertex in its part (<see cref="TracedCharacters.Skin"/>).
    /// </summary>
    public const uint CornerSource = 28;

    /// <summary>
    /// Workgroups a row of the gather's dispatch (the rest go in rows: Vulkan allows 65535 a dimension).
    /// </summary>
    public const int GroupsX = 32768;

    /// <summary>
    /// A surfel map's words before its marks (<see cref="SurfelList"/>): the count, then padding.
    /// </summary>
    public const int MapHeader = 4;

    /// <summary>
    /// The light at a point of a traced character's triangle: its corners' light, weighted by the barycentrics (rgb over a: the share known).
    /// Needs <c>offsetBy</c> and the <c>Geometry</c> record.
    /// </summary>
    internal static readonly string LightAt = $$"""
        layout(buffer_reference, scalar, buffer_reference_align = 4) buffer CharacterLight { uvec2 v; };
        vec4 characterLight(Geometry g, uint vertex)
        {
            uvec2 packed = CharacterLight(offsetBy(g.vertices, vertex * g.stride + {{LightSlot}}u)).v;
            return vec4(unpackHalf2x16(packed.x), unpackHalf2x16(packed.y));
        }
        vec4 characterLightAt(Geometry g, uvec3 tri, vec2 bary)
        {
            return characterLight(g, tri.x) * (1.0 - bary.x - bary.y) + characterLight(g, tri.y) * bary.x + characterLight(g, tri.z) * bary.y;
        }
        """;

    #endregion

    #region Jobs

    /// <summary>
    /// A part's surfels: the vertices its coarsest level's triangles use, the level with the fewest indices (a character part's levels are the
    /// generated reductions, then the file's own levels, which can be finer than the last reduction; the full mesh where it has none).
    /// </summary>
    public static int SurfelLevel(GpuObjectPart group)
    {
        int best = 0;
        for (int level = 1; level < group.Count.Length; level++)
            if (group.Count[level] > 0 && group.Count[level] < group.Count[best]) best = level;
        return best;
    }

    /// <summary>
    /// At most this many surfels in a part: its level's indices, its vertices and the 16 bits a map's slot holds.
    /// </summary>
    public static int SurfelBound(GpuObjectPart group, int vertices) =>
        Math.Min(Math.Min(group.Count[SurfelLevel(group)], vertices), 65535);

    /// <summary>
    /// A part's map: its words (the count, a mark a vertex, the list, four a vertex for its slots and weights, then <see cref="Rays"/> a surfel
    /// for its members) and where the four start.
    /// </summary>
    public static (int Words, int MapBase) MapLayout(int vertices, int bound)
    {
        int mapBase = (MapHeader + vertices + bound + 3) & ~3;
        return (MembersBase(mapBase, vertices) + bound * Rays, mapBase);
    }

    /// <summary>
    /// The word a map's surfels' members start at (<see cref="SurfelWeights"/>): after the vertices' entries.
    /// </summary>
    public static int MembersBase(int mapBase, int vertices) => mapBase + vertices * 4;

    /// <summary>
    /// How many frames apart a character's surfels are gathered, by its size on the screen (its sphere's radius over the distance to its centre;
    /// <paramref name="distance"/> is to the sphere's surface): every frame from 0.35 (a close-up), then every 2, 4 and 8 as it halves, four times
    /// as rarely while its pose is held. The light is fixed to the surface, so a wait only delays how it follows a change of pose or place.
    /// </summary>
    public static int Period(float radius, float distance, bool held)
    {
        float size = radius / (MathF.Max(distance, 0) + radius);
        int period = size > 0.35f ? 1 : size > 0.175f ? 2 : size > 0.09f ? 4 : 8;
        return held ? period * 4 : period;
    }

    /// <summary>
    /// Whether the character with <paramref name="key"/> gathers in <paramref name="frame"/>: never gathered, or its turn of <paramref name="period"/>
    /// (characters spread over the frames by a hash of their key: keys share their low bits, which put a crowd on the same frames).
    /// </summary>
    public static bool Due(long key, long frame, long gathered, int period)
    {
        long turn = (long)(((ulong)key * 0x9E3779B97F4A7C15UL) >> 56);
        return gathered < 0 || (frame - gathered >= period && ((frame + turn) & (period - 1)) == 0) || frame - gathered >= 2 * period;
    }

    /// <summary>
    /// Whether a character at <paramref name="anchor"/> (last gathered at <paramref name="gatheredAnchor"/>) should gather surfels in
    /// <paramref name="frame"/>: never gathered, crossed an indoor/outdoor boundary (<paramref name="interiorChanged"/>), moved past 4 units since
    /// its last gather (prevents carrying stale shadow darkness into sunlit ground), or its normal turn (a moving character is never treated as held
    /// even when animation LOD throttles its pose).
    /// </summary>
    public static bool ShouldGather(long key, long frame, long gathered, Vector3 anchor, Vector3 gatheredAnchor, float radius, float distance,
        bool skinned, bool interiorChanged = false)
    {
        if (gathered < 0 || interiorChanged) return true;

        float movedSq = Vector3.DistanceSquared(anchor, gatheredAnchor);
        if (movedSq > 16f) return true;

        bool held = !skinned && movedSq <= 0.25f;
        return Due(key, frame, gathered, Period(radius, distance, held));
    }
    /// <summary>
    /// Time constants (seconds) for the surfels' temporal blend (<see cref="BlendFactor"/>): steady motion, and fast travel past 4 units between
    /// gathers so shadow boundaries never trail behind.
    /// </summary>
    public const float TemporalTau = 0.14f, FastMoveTau = 0.04f;

    /// <summary>
    /// Updates <paramref name="frameSeconds"/> with an exponential moving average of elapsed time since <paramref name="lastTick"/>.
    /// </summary>
    public static void StepFrameTime(ref long lastTick, ref float frameSeconds)
    {
        long now = Stopwatch.GetTimestamp();
        if (lastTick != 0)
        {
            float dt = (float)Stopwatch.GetElapsedTime(lastTick, now).TotalSeconds;
            if (dt is > 0f and < 0.5f) frameSeconds += (dt - frameSeconds) * 0.1f;
        }

        lastTick = now;
    }

    /// <summary>
    /// Temporal blend weight for a character's surfels: 1 on its first gather, on an indoor/outdoor transition (<paramref name="interiorChanged"/>,
    /// where the gathered light switches between indoor room fill and outdoor sky), or after a large jump; faster when it moved past 4 units
    /// since its last gather, and a frame-rate-independent decay (<see cref="TemporalTau"/>) otherwise so 32-ray sampling variance and pose changes
    /// do not pop in motion while still scenes converge cleanly to their exact deterministic value.
    /// </summary>
    public static float BlendFactor(long frame, long gathered, float frameSeconds, float movedSq, bool interiorChanged = false)
    {
        if (gathered < 0 || interiorChanged || movedSq > 256f) return 1f;

        long elapsed = Math.Max(frame - gathered, 1);
        float dt = elapsed * Math.Clamp(frameSeconds, 1f / 240f, 1f / 20f);
        float tau = movedSq > 16f ? FastMoveTau : TemporalTau;
        return Math.Clamp(1f - MathF.Exp(-dt / tau), 0.08f, 1f);
    }

    /// <summary>
    /// The map kernels' push constants.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct MapPush
    {
        /// <summary>
        /// The part's vertices' and its surfel level's indices' addresses.
        /// </summary>
        public ulong Vertices, Indices;

        /// <summary>
        /// The level's indices, the part's vertices, the most surfels, and the word where the vertices' slots start.
        /// </summary>
        public uint IndexCount, VertexCount, Bound, MapBase;
    }

    /// <summary>
    /// One part's surfels to gather (<see cref="Gather"/>'s <c>Job</c>, 144 bytes).
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct GatherJob
    {
        /// <summary>
        /// The part's model relative to the character's anchor.
        /// </summary>
        public Matrix4x4 Model;

        /// <summary>
        /// The character's anchor in the world; w 1 when it is indoors.
        /// </summary>
        public Vector4 Anchor;

        /// <summary>
        /// Addresses: the part's vertices, its surfel list, its surfel count, the light the surfels' go to and their members.
        /// </summary>
        public ulong Vertices, List, Count, Light, Members;

        /// <summary>
        /// The most surfels, the character's first bone, the part's first morph and its flags, and the job's first workgroup.
        /// </summary>
        public uint Bound, BoneBase, MorphBase, Flags, First;

        /// <summary>
        /// Temporal blend weight for this gather (<see cref="BlendFactor"/>).
        /// </summary>
        public float Blend;
    }

    /// <summary>
    /// One part's traced vertices to spread its surfels' light over (<see cref="Expand"/>'s <c>Job</c>, 48 bytes).
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct ExpandJob
    {
        /// <summary>
        /// Addresses: the traced vertices, the part's map entries and its surfels' light.
        /// </summary>
        public ulong Traced, Map, Light;

        /// <summary>
        /// The traced vertices, their stride, 1 when they are corners (Metal), and the job's first invocation.
        /// </summary>
        public uint Count, Stride, Corners, First;

        /// <summary>
        /// Padding to 16 bytes.
        /// </summary>
        uint _pad0, _pad1;
    }

    /// <summary>
    /// <see cref="GatherPush.Fill"/> for the probes' Indoor GI switch and indoor gain; -1 with the switch off, when an indoor character gathers
    /// nothing and keeps the game's ambient its pixels took (<c>kenshiLight</c>'s <c>useGi</c>), like its room. Its rays cannot give that
    /// ambient: a room's walls send back the probes' light alone (<c>giHitAmbient</c>), so its share of the open sky's was nearly nothing by day
    /// (**Observed**, a bar at 6:46: people at 1 to 2 of 255, the floor under them at about 100).
    /// </summary>
    public static float FillFor(bool interiorEnabled, float interiorGain) => interiorEnabled ? Math.Clamp(interiorGain - 1, 0, 1) : -1;

    /// <summary>
    /// The gather's push constants.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct GatherPush
    {
        /// <summary>
        /// The jobs and the surfel slots over them.
        /// </summary>
        public uint Jobs, Total;

        /// <summary>
        /// The rooms' fill (GiProbes.InteriorGain - 1, 0 to 1); below 0 with Indoor GI off: indoor characters gather nothing (<see cref="FillFor"/>).
        /// </summary>
        public float Fill;

        /// <summary>
        /// 1 while GTAO draws the contact between a character's pieces (<see cref="ContactStart"/>), 0 when the rays keep it.
        /// </summary>
        public uint Contact;
    }

    /// <summary>
    /// The expansion's push constants: the jobs and the traced vertices over them.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct ExpandPush
    {
        /// <summary>
        /// The jobs and the traced vertices over them.
        /// </summary>
        public uint Jobs, Total;
    }

    /// <summary>
    /// The gather's dispatch for <paramref name="slots"/> surfel slots: a workgroup each, in rows of <see cref="GroupsX"/>.
    /// </summary>
    public static (uint X, uint Y) GatherGroups(int slots) =>
        ((uint)Math.Min(slots, GroupsX), (uint)((slots + GroupsX - 1) / GroupsX));

    #endregion

    #region Surfel maps

    /// <summary>
    /// A part's surfels (once a part and level): every vertex the level's triangles use is one, listed once (its mark set). Words of the map
    /// buffer: the count at 0, a mark a vertex from <see cref="MapHeader"/>, then the list. One invocation an index.
    /// </summary>
    public static readonly string SurfelList = $$"""
        #version 460
        #extension GL_EXT_buffer_reference : require
        #extension GL_EXT_buffer_reference_uvec2 : require
        #extension GL_EXT_scalar_block_layout : require
        layout(local_size_x = 64) in;
        layout(set = 0, binding = 0, std430) buffer Map { uint words[]; };
        layout(push_constant) uniform Push { uvec2 vertices; uvec2 indices; uint indexCount; uint vertexCount; uint bound; uint mapBase; } pc;
        layout(buffer_reference, scalar, buffer_reference_align = 4) readonly buffer Index { uint v; };
        uvec2 offsetBy(uvec2 a, uint bytes) { uint lo = a.x + bytes; return uvec2(lo, a.y + (lo < a.x ? 1u : 0u)); }

        void main()
        {
            uint i = gl_GlobalInvocationID.x;
            if (i >= pc.indexCount) return;
            uint v = Index(offsetBy(pc.indices, i * 4u)).v;
            if (v >= pc.vertexCount || atomicCompSwap(words[{{MapHeader}}u + v], 0u, 1u) != 0u) return;
            uint s = atomicAdd(words[0], 1u);
            if (s < pc.bound) words[{{MapHeader}}u + pc.vertexCount + s] = v;
        }
        """;

    /// <summary>
    /// Each vertex's surfels (once a part and level): the <see cref="Spread"/> nearest in the bind pose that face its way, weighted down to nothing at
    /// the distance of the next one, so the light changes smoothly along the surface where the nearest change (including at surfel vertices, avoiding
    /// point spikes and letting covered surfels yield cleanly to open neighbours). Writes a vertex's slots (16 bits each) and weights (8 bits) at
    /// <c>mapBase</c>, and the vertex into its nearest surfel's members (<see cref="MembersBase"/>, <see cref="Rays"/> slots a surfel). One
    /// invocation a vertex, the surfels read in tiles.
    /// </summary>
    public static readonly string SurfelWeights = $$"""
        #version 460
        #extension GL_EXT_buffer_reference : require
        #extension GL_EXT_buffer_reference_uvec2 : require
        #extension GL_EXT_scalar_block_layout : require
        layout(local_size_x = 64) in;
        layout(set = 0, binding = 0, std430) buffer Map { uint words[]; };
        layout(push_constant) uniform Push { uvec2 vertices; uvec2 indices; uint indexCount; uint vertexCount; uint bound; uint mapBase; } pc;
        layout(buffer_reference, scalar, buffer_reference_align = 4) readonly buffer Float3 { vec3 v; };
        layout(buffer_reference, scalar, buffer_reference_align = 4) readonly buffer Words { uvec2 v; };
        uvec2 offsetBy(uvec2 a, uint bytes) { uint lo = a.x + bytes; return uvec2(lo, a.y + (lo < a.x ? 1u : 0u)); }

        shared vec4 tilePosition[64];
        shared vec3 tileNormal[64];

        vec3 positionOf(uint v) { return Float3(offsetBy(pc.vertices, v * {{GpuVertex.CharacterSize}}u)).v; }
        vec3 normalOf(uint v)
        {
            uvec2 packed = Words(offsetBy(pc.vertices, v * {{GpuVertex.CharacterSize}}u + 12u)).v;
            vec3 n = vec3(unpackSnorm2x16(packed.x), unpackSnorm2x16(packed.y).x);
            return dot(n, n) > 1e-8 ? normalize(n) : vec3(0.0, 1.0, 0.0);
        }

        void main()
        {
            uint v = gl_GlobalInvocationID.x;
            bool live = v < pc.vertexCount;
            uint count = min(words[0], pc.bound);
            vec3 p = live ? positionOf(v) : vec3(0.0), n = live ? normalOf(v) : vec3(0.0, 1.0, 0.0);
            // The nearest five facing the vertex's way (squared distances, ascending); the fifth sets where the weights reach nothing.
            float near[5] = float[5](1e30, 1e30, 1e30, 1e30, 1e30);
            uint slot[5] = uint[5](0u, 0u, 0u, 0u, 0u);
            for (uint base = 0u; base < count; base += 64u)
            {
                uint mine = base + gl_LocalInvocationID.x;
                if (mine < count)
                {
                    uint u = words[{{MapHeader}}u + pc.vertexCount + mine];
                    tilePosition[gl_LocalInvocationID.x] = vec4(positionOf(u), 1.0);
                    tileNormal[gl_LocalInvocationID.x] = normalOf(u);
                }
                barrier();
                uint inTile = min(64u, count - base);
                for (uint k = 0u; live && k < inTile; k++)
                {
                    if (dot(tileNormal[k], n) < 0.25) continue;
                    vec3 d = tilePosition[k].xyz - p;
                    float dd = dot(d, d);
                    if (dd >= near[4]) continue;
                    uint s = base + k;
                    for (int j = 4; j >= 0; j--)
                    {
                        if (j > 0 && near[j - 1] > dd) { near[j] = near[j - 1]; slot[j] = slot[j - 1]; continue; }
                        near[j] = dd;
                        slot[j] = s;
                        break;
                    }
                }
                barrier();
            }
            if (!live) return;

            // Fewer than five found: the reach is half again the farthest; none facing its way leaves the vertex without light (its pixels keep the probes').
            float reach = near[4] < 1e29 ? sqrt(near[4]) : 1.5 * sqrt(max(near[3] < 1e29 ? near[3] : near[2] < 1e29 ? near[2] : near[1] < 1e29 ? near[1] : near[0], 0.0)) + 1e-4;
            vec4 w = vec4(0.0);
            for (int j = 0; j < 4; j++)
                if (near[j] < 1e29) w[j] = pow(max(1.0 - sqrt(near[j]) / reach, 0.0), 2.0);
            float total = w.x + w.y + w.z + w.w;
            uvec4 packedWeights = total > 0.0 ? uvec4(round(w / total * 255.0)) : uvec4(0u);
            uint at = pc.mapBase + v * 4u;
            words[at] = (slot[0] & 65535u) | (slot[1] << 16u);
            words[at + 1u] = (slot[2] & 65535u) | (slot[3] << 16u);
            words[at + 2u] = packedWeights.x | (packedWeights.y << 8u) | (packedWeights.z << 16u) | (packedWeights.w << 24u);
            words[at + 3u] = 0u;

            // The vertex joins its nearest surfel's members, the points its rays leave from: a slot picked by a hash of the vertex, the highest
            // vertex (+1, 0 being none) kept where two meet, so the members do not hang on the order the invocations run in.
            if (near[0] < 1e29)
                atomicMax(words[pc.mapBase + pc.vertexCount * 4u + slot[0] * {{Rays}}u + ((v * 2654435761u) >> 16u) % {{Rays}}u], v + 1u);
        }
        """;

    #endregion

    #region Gather

    /// <summary>
    /// What the gather's hits ask beyond a probe ray's: the characters' shadows on the sun and the lamps at a hit (the lamp tiles hold the still world
    /// alone; one lamp asked, picked with the chance of its light there over the light so far, its answer scaling the lamps' light together), the
    /// rooms' fill on what a ray brings from a room, and a ray that leaves a character indoors lit by the room whatever it hits.
    /// </summary>
    static readonly string HitHooks = $$"""
        bool solid(int record, int primitive, vec2 barycentrics);
        float gatherMoverShadow(vec3 world, vec3 n, vec3 toLamp, float d)
        {
            if (d <= 1.5) return 1.0;
            rayQueryEXT shadow;
            rayQueryInitializeEXT(shadow, uScene, gl_RayFlagsTerminateOnFirstHitEXT, {{TracedSunShaders.Characters}}, world - origin.xyz + n * 0.05, {{TracedSunShaders.BodyContactText}}, toLamp / d, d - 1.0);
            while (rayQueryProceedEXT(shadow))
            {
                if (solid(rayQueryGetIntersectionInstanceCustomIndexEXT(shadow, false) + rayQueryGetIntersectionGeometryIndexEXT(shadow, false),
                    rayQueryGetIntersectionPrimitiveIndexEXT(shadow, false), rayQueryGetIntersectionBarycentricsEXT(shadow, false)))
                    rayQueryConfirmIntersectionEXT(shadow);
            }
            return rayQueryGetIntersectionTypeEXT(shadow, true) == gl_RayQueryCommittedIntersectionNoneEXT ? 1.0 : 0.0;
        }
        float giLampStill(int lamp, vec3 world, vec3 n, vec3 toLamp, float d, int indoor, uint emitter);
        float moverSum = 0.0, moverD = 0.0, moverDraw = 0.5;
        vec3 moverTo = vec3(0.0);
        float gatherLampSeen(int lamp, vec3 world, vec3 n, vec3 toLamp, float d, int indoor, uint emitter, float light)
        {
            float still = giLampStill(lamp, world, n, toLamp, d, indoor, emitter), weight = still * light;
            if (weight > 0.0 && d > 1.5)
            {
                moverSum += weight;
                moverDraw = fract(moverDraw + 0.6180339887);
                if (moverDraw * moverSum < weight) { moverTo = toLamp; moverD = d; }
            }
            return still;
        }
        #define LAMP_VISIBILITY(world, n, toLamp, indoor, emitter) gatherLampSeen(lamp, world, n, toLamp, d, indoor, emitter, dot(radiance, vec3(0.2126, 0.7152, 0.0722)) * nl)
        float gatherMoverLamps(vec3 world, vec3 n)
        {
            float seen = moverSum > 0.0 ? gatherMoverShadow(world, n, moverTo, moverD) : 1.0;
            moverSum = 0.0;
            return seen;
        }
        #define SUN_MOVER_SHADOW(hit, n, l) gatherMoverShadow(hit, n, (l) * 10000.0, 10000.0)
        bool gatherIndoors = false;
        float gatherFillShare = 0.0;
        // The rooms' fill light (GiProbes.InteriorGain), as giSurfaceIrradiance gives it to a room's surfaces: what a ray brings a character from the
        // room, or from past it, is at least that; a ray a character stops brings none, so the fill is occluded like the rest. sky: the sky's ambient.
        vec3 giFill(vec3 light, vec3 sky, float share);
        vec3 gatherFill(vec3 light, vec3 sky) { return gatherIndoors ? giFill(light, sky, gatherFillShare) : light; }
        #define HIT_INTERIOR ((g.interior & 1u) != 0u || gatherIndoors)
        """;

    /// <summary>
    /// The surfels' light: a workgroup a surfel, an invocation a ray. The surfel is skinned as the frame draws it; its <see cref="Rays"/> rays leave
    /// from its members in turn (the vertices nearest it), each in one direction of a cosine-weighted spiral about the member's normal, the same
    /// every frame (a basis whose one turn lies straight down), so nothing changes while nothing moves. A hit is lit as a probe ray's (the sun through
    /// a shadow ray, the lamps, the probes' light there), the characters shadowing the sun and the lamps there; a hit on a character takes its
    /// ambient times the share gathered there last (its bounces settle over a few gathers); a ray meeting the back of a body's or garment's face
    /// left from inside that piece and is left out, counted as covering; a miss brings the sky's ambient that way. Writes the rays' light over the
    /// ambient their points take unoccluded (rgb, at most <see cref="MaxRatio"/>) and the share known (<see cref="CoverShare"/>,
    /// <see cref="MinSeenRays"/>): the apply multiplies each pixel's own ambient by it.
    /// </summary>
    public static readonly string Gather = BuildGather(subgroup32: false);

    /// <summary>
    /// Returns the surfel gather kernel for the device: a 32-wide subgroup with zero shared memory when <paramref name="subgroup32"/> is set.
    /// </summary>
    internal static string GatherFor(bool subgroup32) => subgroup32 ? BuildGather(subgroup32: true) : Gather;

    /// <summary>
    /// Builds the surfel gather kernel (<see cref="Gather"/>); when <paramref name="subgroup32"/> is set, uses ballot, shuffle and subgroup
    /// reductions in place of shared memory and barriers.
    /// </summary>
    static string BuildGather(bool subgroup32)
    {
        string subgroupExtensions = subgroup32 ? """
            #extension GL_KHR_shader_subgroup_basic : require
            #extension GL_KHR_shader_subgroup_ballot : require
            #extension GL_KHR_shader_subgroup_arithmetic : require
            #extension GL_KHR_shader_subgroup_shuffle : require
            """ + "\n" : "";
        int localSize = Rays;
        string sharedAndHelpers = subgroup32 ? """
            uint nthBit(uint mask, uint rank)
            {
                uint idx = 0u;
                uint lo = bitCount(mask & 0x0000FFFFu);
                if (rank >= lo) { rank -= lo; mask >>= 16u; idx += 16u; }
                lo = bitCount(mask & 0x000000FFu);
                if (rank >= lo) { rank -= lo; mask >>= 8u; idx += 8u; }
                lo = bitCount(mask & 0x0000000Fu);
                if (rank >= lo) { rank -= lo; mask >>= 4u; idx += 4u; }
                lo = bitCount(mask & 0x00000003u);
                if (rank >= lo) { rank -= lo; mask >>= 2u; idx += 2u; }
                lo = mask & 1u;
                if (rank >= lo) idx += 1u;
                return idx;
            }
            """ : $$"""
            // Per ray: the light weighed by its contact weight and whether it covers; the light of a ray that left the surfel and 1; its ratio basis
            // weighed by its contact weight and the weight; its ratio basis if it left the surfel.
            shared vec4 sums[{{Rays}}];
            shared vec4 seen[{{Rays}}];
            shared vec4 kept[{{Rays}}];
            shared vec3 opened[{{Rays}}];

            // The surfel's members (vertices), packed to the front, and how many.
            shared uint members[{{Rays}}];
            shared uint memberCount;
            """;
        string packHelper = subgroup32 ? "" : $$"""
            // The members' slots packed to the front (a slot holds its vertex + 1, 0 when empty); returns how many.
            uint packMembers()
            {
                uint n = 0u;
                for (uint k = 0u; k < {{Rays}}u; k++)
                {
                    if (members[k] != 0u)
                    {
                        members[n] = members[k] - 1u;
                        n++;
                    }
                }
                return n;
            }
            """;
        string surfelId = subgroup32 ? $$"""
            uint surfel = gl_WorkGroupID.y * {{GroupsX}}u + gl_WorkGroupID.x;
            uint i = gl_SubgroupInvocationID;
            """ : $$"""
            uint surfel = gl_WorkGroupID.y * {{GroupsX}}u + gl_WorkGroupID.x;
            uint i = gl_LocalInvocationID.x;
            """;
        string pickMember = subgroup32 ? $$"""
            uint member = Word(offsetBy(job.members, (s * {{Rays}}u + i) * 4u)).v;
            uint memberMask = subgroupBallot(member != 0u).x;
            uint memberCount = bitCount(memberMask);
            uint target = memberCount > 0u ? nthBit(memberMask, i % memberCount) : 0u;
            uint picked = subgroupShuffle(member, target);
            uint from = memberCount > 0u ? picked - 1u : vertex;
            """ : $$"""
            members[i] = Word(offsetBy(job.members, (s * {{Rays}}u + i) * 4u)).v;
            barrier();
            if (i == 0u) memberCount = packMembers();
            barrier();
            uint from = memberCount > 0u ? members[i % memberCount] : vertex;
            """;
        string reduceAndStore = subgroup32 ? """
            weight *= sees;
            vec4 sumSums = subgroupAdd(vec4(brought * weight, covering));
            vec4 sumSeen = subgroupAdd(vec4(brought * sees, sees));
            vec4 sumKept = subgroupAdd(vec4(open * weight, weight));
            vec3 sumOpened = subgroupAdd(open * sees);
            if (i == 0u)
            {
                uvec2 addr = offsetBy(job.light, s * 8u);
                uvec2 packedPrev = SurfelLight(addr).v;
                vec4 prev = vec4(unpackHalf2x16(packedPrev.x), unpackHalf2x16(packedPrev.y));
                SurfelLight(addr).v = surfelLight(sumSums, sumSeen, sumKept, sumOpened, prev, job.blend);
            }
            """ : $$"""
            weight *= sees;
            sums[i] = vec4(brought * weight, covering);
            seen[i] = vec4(brought * sees, sees);
            kept[i] = vec4(open * weight, weight);
            opened[i] = open * sees;
            barrier();
            for (uint width = {{Rays / 2}}u; width > 0u; width >>= 1u)
            {
                if (i < width)
                {
                    sums[i] += sums[i + width];
                    seen[i] += seen[i + width];
                    kept[i] += kept[i + width];
                    opened[i] += opened[i + width];
                }
                barrier();
            }
            if (i == 0u)
            {
                uvec2 addr = offsetBy(job.light, s * 8u);
                uvec2 packedPrev = SurfelLight(addr).v;
                vec4 prev = vec4(unpackHalf2x16(packedPrev.x), unpackHalf2x16(packedPrev.y));
                SurfelLight(addr).v = surfelLight(sums[0], seen[0], kept[0], opened[0], prev, job.blend);
            }
            """;
        return GiShaders.Relocating($$"""
        #version 460
        {{GiShaders.TraceExtensions}}
        {{subgroupExtensions}}layout(local_size_x = {{localSize}}) in;
        {{GiShaders.TraceScene}}
        {{GiShaders.TraceParams}}
        {{HitHooks}}
        {{GiShaders.TraceShared}}
        layout(set = 0, binding = 19, std430) readonly buffer Palettes { mat4 bones[]; };
        layout(set = 0, binding = 20, std430) readonly buffer Morphs { vec4 deltas[]; };
        struct Job { mat4 model; vec4 anchor; uvec2 vertices; uvec2 list; uvec2 count; uvec2 light; uvec2 members; uint bound; uint boneBase; uint morphBase; uint flags; uint first; float blend; };
        layout(set = 0, binding = 21, std430) readonly buffer Jobs { Job jobs[]; };
        layout(set = 0, binding = 22, std430) readonly buffer BulgeDeltas { uvec4 bulgeDeltas[]; };
        layout(push_constant) uniform Push { uint jobCount; uint total; float fill; uint contact; } pc;
        layout(buffer_reference, scalar, buffer_reference_align = 4) buffer SurfelLight { uvec2 v; };
        {{TracedCharacters.SkinVertex}}
        {{LightAt}}

        {{sharedAndHelpers}}

        // The surfel's light over its smooth sky ratio basis, premultiplied by its share known and temporally blended with the surfel's previous value:
        // smooth transitions across the buried (seen.a), contact-filtered (kept.a) and covered (sums.a) bands prevent 32-ray patches from popping
        // in motion while still scenes converge to their exact deterministic value.
        uvec2 surfelLight(vec4 sums, vec4 seen, vec4 kept, vec3 opened, vec4 prev, float blend)
        {
            float seenT = smoothstep(1.0, {{MinSeenRays + 2}}.0, seen.a);
            float coverT = smoothstep({{GiShaders.F(CoverShare - CoverShareBand)}}, {{GiShaders.F(CoverShare + CoverShareBand)}}, sums.a / {{Rays}}.0);
            float currShare = seenT * pow({{GiShaders.F(CoveredShare)}}, coverT);
            vec3 keptLight = sums.rgb / max(kept.rgb, vec3(1e-6));
            vec3 seenLight = seen.rgb / max(opened, vec3(1e-6));
            vec3 currLight = mix(seenLight, keptLight, smoothstep({{MinSeenRays - 2}}.0, {{MinSeenRays + 2}}.0, kept.a));
            currLight = min(giEncode(currLight), vec3({{GiShaders.F(MaxRatio)}}));

            vec3 light = currLight;
            float share = currShare;
            if (blend < 0.999)
            {
                if (prev.a > {{GiShaders.F(KnownShare)}})
                {
                    vec3 prevLight = prev.rgb / prev.a;
                    light = currShare > {{GiShaders.F(KnownShare)}} ? mix(prevLight, currLight, blend) : prevLight;
                    share = mix(prev.a, currShare, blend);
                }
                else
                    share = currShare * blend;
            }
            if (share <= {{GiShaders.F(KnownShare)}}) return uvec2(0u);
            return uvec2(packHalf2x16(light.rg * share), packHalf2x16(vec2(light.b * share, share)));
        }

        {{packHelper}}

        // Smooth, wall-independent ratio basis shared with CharacterOcclusionPass.Apply: the encoded sky irradiance plus BasisFloor. Using the
        // probes here (with a 28.8-unit bias along normal) pushed q through nearby walls into closed rooms, collapsing the denominator to ~0 and
        // blowing the ratio up to MaxRatio on walls and doorways.
        vec3 ratioBasis(vec3 sky) { return sky + vec3({{GiShaders.F(BasisFloor)}}); }

        void main()
        {
            {{surfelId}}
            if (surfel >= pc.total) return;
            uint lo = 0u, hi = pc.jobCount - 1u;
            while (lo < hi)
            {
                uint mid = (lo + hi + 1u) / 2u;
                if (jobs[mid].first <= surfel) lo = mid; else hi = mid - 1u;
            }
            Job job = jobs[lo];
            uint s = surfel - job.first;
            if (s >= job.bound || s >= Word(job.count).v) return;

            // Indoors with Indoor GI off the character keeps the game's ambient (FillFor): no light known, so its pixels are left as drawn.
            gatherIndoors = job.anchor.w > 0.5;
            if (gatherIndoors && pc.fill < 0.0)
            {
                if (i == 0u) SurfelLight(offsetBy(job.light, s * 8u)).v = uvec2(0u);
                return;
            }
            gatherFillShare = pc.fill;

            // The surfel skinned as drawn (a hidden one, a lost limb's, gathers nothing: its pixels are discarded).
            uint vertex = Word(offsetBy(job.list, s * 4u)).v;
            mat4 model = mat4(vec4(job.model[0].xyz, 0.0), vec4(job.model[1].xyz, 0.0), vec4(job.model[2].xyz, 0.0), vec4(job.model[3].xyz, 1.0));
            uint regions = uint(job.model[3].w + 0.5);   // the body's hidden regions (CharacterRenderer.AddRayPart)
            vec2 uv;
            bool hidden;
            mat3 turn;
            vec3 at = job.anchor.xyz + skinVertex(job.vertices, model, job.boneBase, job.morphBase, job.flags, regions, vertex, uv, hidden, turn);
            vec3 normal = turn * sourceNormal(job.vertices, job.morphBase, vertex);
            if (hidden || !(dot(normal, normal) > 1e-12))
            {
                if (i == 0u) SurfelLight(offsetBy(job.light, s * 8u)).v = uvec2(0u);
                return;
            }
            normal = normalize(normal);

            // The ray leaves from one of the surfel's members in turn, so the surfel's light is its patch's mean: from the surfel alone, the one point
            // it stands on (a fold's bottom, a ridge) lit the whole patch, in blotches. The surfel itself where the member is hidden.
            {{pickMember}}
            if (from != vertex)
            {
                bool memberHidden;
                mat3 memberTurn;
                vec3 memberAt = job.anchor.xyz + skinVertex(job.vertices, model, job.boneBase, job.morphBase, job.flags, regions, from, uv, memberHidden, memberTurn);
                vec3 memberNormal = memberTurn * sourceNormal(job.vertices, job.morphBase, from);
                if (!memberHidden && dot(memberNormal, memberNormal) > 1e-12)
                {
                    at = memberAt;
                    normal = normalize(memberNormal);
                }
            }

            // The basis turns once, straight down (the soles), so the directions follow the normal smoothly everywhere a surface is seen from.
            vec3 m = vec3(normal.x, normal.z, normal.y);
            float a = m.z > -0.9999999 ? 1.0 / (1.0 + m.z) : 0.0, b = -m.x * m.y * a;
            vec3 t1 = m.z > -0.9999999 ? vec3(1.0 - m.x * m.x * a, b, -m.x) : vec3(0.0, -1.0, 0.0);
            vec3 t2 = m.z > -0.9999999 ? vec3(b, 1.0 - m.y * m.y * a, -m.y) : vec3(-1.0, 0.0, 0.0);
            vec3 tx = vec3(t1.x, t1.z, t1.y), ty = vec3(t2.x, t2.z, t2.y);
            float radius = sqrt((float(i) + 0.5) / {{Rays}}.0), phi = float(i) * 2.3999632;
            vec3 dir = tx * (radius * cos(phi)) + ty * (radius * sin(phi)) + normal * sqrt(1.0 - radius * radius);

            float env = lightDir.w;
            vec3 fill = skyIrradiance(normal) * {{GiShaders.F(1 - Meitou.Data.World.KenshiLighting.DielectricSpecular)}} * ambientMap(at).rgb * env;
            vec3 open = giDecode(ratioBasis(fill));
            vec3 world = at + normal * {{TracedSunShaders.BodyContactText}};
            rayQueryEXT rq;
            rayQueryInitializeEXT(rq, uScene, gl_RayFlagsCullBackFacingTrianglesEXT, {{TracedSunShaders.GiMask | TracedSunShaders.Characters}}, world - origin.xyz, {{TracedSunShaders.BodyContactText}}, dir, rayLength.x);
            TRACE(rq)
            vec3 brought = vec3(0.0);
            float covering = 0.0, sees = 1.0, weight = 1.0;
            if (rayQueryGetIntersectionTypeEXT(rq, true) != gl_RayQueryCommittedIntersectionTriangleEXT)
                brought = giDecode(gatherFill(skyIrradiance(dir) * {{GiShaders.F(1 - Meitou.Data.World.KenshiLighting.DielectricSpecular)}} * ambientMap(at).rgb * env, fill));
            else
            {
                float t = rayQueryGetIntersectionTEXT(rq, true);
                int record = rayQueryGetIntersectionInstanceCustomIndexEXT(rq, true) + rayQueryGetIntersectionGeometryIndexEXT(rq, true);
                Geometry g = geometries[record];
                if (g.kind == {{GeometryRecord.Character}}u)
                    covering = 1.0 - smoothstep({{GiShaders.F(CoverDistance * (1f - CoverDistanceBand))}}, {{GiShaders.F(CoverDistance * (1f + CoverDistanceBand))}}, t);
                // A character met within contact range weighs that share of the ray alone in the mean while GTAO draws it (ContactStart).
                if (g.kind == {{GeometryRecord.Character}}u && pc.contact != 0u) weight = smoothstep({{GiShaders.F(ContactStart)}}, {{GiShaders.F(ContactEnd)}}, t);
                // The back of a body's or a garment's face (hair cards have two sides): the ray left from inside that piece (an animal's leg sunk
                // into its body, a garment's layer), so it says nothing of the light there and the surfel is buried that way. It counts as covering.
                bool inside = g.kind == {{GeometryRecord.Character}}u && (g.charTint >> 24) != 0u && !rayQueryGetIntersectionFrontFaceEXT(rq, true);
                if (inside)
                {
                    covering = 1.0;
                    sees = 0.0;
                }
                else
                {
                    moverDraw = fract(float(i) * 0.7548776662 + 0.11);
                    vec2 hitBary = rayQueryGetIntersectionBarycentricsEXT(rq, true);
        {{GiShaders.HitShadeAt("3.0", bounce: true)}}
                    lamps *= gatherMoverLamps(hit, n);
                    if (g.kind == {{GeometryRecord.Character}}u)
                    {
                        vec4 there = characterLightAt(g, tri, hitBary);
                        if (there.a > {{GiShaders.F(KnownShare)}})
                        {
                            vec3 hitSky = skyIrradiance(n) * {{GiShaders.F(1 - Meitou.Data.World.KenshiLighting.DielectricSpecular)}} * amHit.rgb * env;
                            ambient = ratioBasis(hitSky) * (there.rgb / there.a);
                        }
                        brought = giBounceLight(colour, sun, ambient, lamps);
                    }
                    else brought = giDecode(gatherFill(giEncode(giBounceLight(colour, sun, ambient, lamps)), fill));
                }
            }

            {{reduceAndStore}}
        }
        """);
    }

    /// <summary>
    /// The surfels' light spread over a part's traced vertices (Vulkan's unique ones, Metal's corners by the vertex each stands for): each takes its
    /// surfels' by the map's weights into its <see cref="LightSlot"/>. One invocation a traced vertex over every job.
    /// </summary>
    public static readonly string Expand = $$"""
        #version 460
        #extension GL_EXT_buffer_reference : require
        #extension GL_EXT_buffer_reference_uvec2 : require
        #extension GL_EXT_scalar_block_layout : require
        layout(local_size_x = 64) in;
        struct Job { uvec2 traced; uvec2 map; uvec2 light; uint count; uint stride; uint corners; uint first; uint pad0; uint pad1; };
        layout(set = 0, binding = 0, std430) readonly buffer Jobs { Job jobs[]; };
        layout(push_constant) uniform Push { uint jobCount; uint total; } pc;
        layout(buffer_reference, scalar, buffer_reference_align = 4) readonly buffer Word { uint v; };
        layout(buffer_reference, scalar, buffer_reference_align = 4) readonly buffer Entry { uvec4 v; };
        layout(buffer_reference, scalar, buffer_reference_align = 4) buffer Light { uvec2 v; };
        uvec2 offsetBy(uvec2 a, uint bytes) { uint lo = a.x + bytes; return uvec2(lo, a.y + (lo < a.x ? 1u : 0u)); }

        vec4 surfel(uvec2 light, uint slot)
        {
            uvec2 packed = Light(offsetBy(light, slot * 8u)).v;
            return vec4(unpackHalf2x16(packed.x), unpackHalf2x16(packed.y));
        }

        void main()
        {
            uint g = gl_GlobalInvocationID.x;
            if (g >= pc.total) return;
            uint lo = 0u, hi = pc.jobCount - 1u;
            while (lo < hi)
            {
                uint mid = (lo + hi + 1u) / 2u;
                if (jobs[mid].first <= g) lo = mid; else hi = mid - 1u;
            }
            Job job = jobs[lo];
            uint v = g - job.first;
            if (v >= job.count) return;

            uvec2 at = offsetBy(job.traced, v * job.stride);
            uint source = job.corners != 0u ? Word(offsetBy(at, {{CornerSource}}u)).v : v;
            uvec4 e = Entry(offsetBy(job.map, source * 16u)).v;
            vec4 light = vec4(0.0);
            for (uint k = 0u; k < {{Spread}}u; k++)
            {
                float w = float((e.z >> (8u * k)) & 255u) / 255.0;
                uint slot = ((k < 2u ? e.x : e.y) >> (16u * (k & 1u))) & 65535u;
                if (w > 0.0) light += w * surfel(job.light, slot);
            }
            Light(offsetBy(at, {{LightSlot}}u)).v = uvec2(packHalf2x16(light.rg), packHalf2x16(light.ba));
        }
        """;

    #endregion

    #region Pixels

    /// <summary>
    /// Each character pixel's light (the surface target's bit 19): a ray from the eye to the pixel's point finds the traced triangle there, and the
    /// light of its corners is read at the point. Writes rgb the light over the smooth sky ratio basis and a 1; 0 where no character is or the ray
    /// finds none (the apply then takes its neighbours'). Bindings as the reflections' (<see cref="GiShaders.Reflect"/>).
    /// </summary>
    public static readonly string Pixels = $$"""
        #version 460
        {{GiShaders.TraceExtensions}}
        layout(local_size_x = 8, local_size_y = 8) in;
        {{GiShaders.TraceScene}}
        layout(set = 0, binding = 2, rgba16f) uniform writeonly image2D uHit;
        {{GiShaders.TraceParams}}
        {{GiShaders.HitBuffers}}
        {{GiShaders.HitCutout}}
        {{LightAt}}
        layout(set = 0, binding = 13) uniform usampler2D uAlbedo;
        layout(set = 0, binding = 14) uniform sampler2D uNearDepth;
        layout(set = 0, binding = 15, std140) uniform Camera
        {
            vec4 eye, right, up, back;
            vec4 view;         // xy: tan(fov/2) * aspect, tan(fov/2), zw: near, far
            vec4 sizes;        // xy: the render size
        } cam;
        {{DepthConvention.Glsl}}

        void main()
        {
            ivec2 px = ivec2(gl_GlobalInvocationID.xy);
            if (any(greaterThanEqual(px, imageSize(uHit)))) return;
            float depth = texelFetch(uNearDepth, px, 0).r;
            if ((texelFetch(uAlbedo, px, 0).w & 524288u) == 0u || depthIsSky(depth)) { imageStore(uHit, px, vec4(0.0)); return; }

            float z = depthViewZ(depth, cam.view.zw);
            vec2 ndc = (vec2(px) + 0.5) / cam.sizes.xy * 2.0 - 1.0;
            vec3 toPoint = (cam.right.xyz * ndc.x * cam.view.x + cam.up.xyz * ndc.y * cam.view.y - cam.back.xyz) * z;
            float dist = length(toPoint);
            // The pixel's point lies on the drawn triangle, the traced one is the same: the ray looks for it within a few pixels' width of the depth.
            float margin = 0.05 + 3.0 * dist * 2.0 * cam.view.y / cam.sizes.y;
            rayQueryEXT rq;
            rayQueryInitializeEXT(rq, uScene, gl_RayFlagsNoOpaqueEXT, {{TracedSunShaders.Characters}},
                cam.eye.xyz - origin.xyz, max(dist - margin, 0.0), toPoint / dist, dist + margin);
            while (rayQueryProceedEXT(rq))
            {
                // CharacterShaders excludes hair from bit 19. A card in the search interval cannot be the receiver under this pixel.
                int record = rayQueryGetIntersectionInstanceCustomIndexEXT(rq, false) + rayQueryGetIntersectionGeometryIndexEXT(rq, false);
                if ((geometries[record].charTint >> 24) == 0u) continue;
                if (solid(record, rayQueryGetIntersectionPrimitiveIndexEXT(rq, false), rayQueryGetIntersectionBarycentricsEXT(rq, false)))
                    rayQueryConfirmIntersectionEXT(rq);
            }
            vec4 light = vec4(0.0);
            if (rayQueryGetIntersectionTypeEXT(rq, true) == gl_RayQueryCommittedIntersectionTriangleEXT)
            {
                Geometry g = geometries[rayQueryGetIntersectionInstanceCustomIndexEXT(rq, true) + rayQueryGetIntersectionGeometryIndexEXT(rq, true)];
                uvec3 tri = Triangle(offsetBy(g.indices, uint(rayQueryGetIntersectionPrimitiveIndexEXT(rq, true)) * 12u)).v;
                light = characterLightAt(g, tri, rayQueryGetIntersectionBarycentricsEXT(rq, true));
            }
            imageStore(uHit, px, light.a > {{GiShaders.F(KnownShare)}} ? vec4(light.rgb / light.a, 1.0) : vec4(0.0));
        }
        """;

    #endregion
}
