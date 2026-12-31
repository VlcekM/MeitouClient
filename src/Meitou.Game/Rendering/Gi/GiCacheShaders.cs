using Meitou.Game.Rendering.Frame;
namespace Meitou.Game.Rendering.Gi;

/// <summary>
/// The hybrid GI's world-space radiance cache (docs/render-gi.md "Hybrid GI"): cells in a hash table keyed by a world position quantised at a size
/// that grows with the eye distance and by the surface's axis, made by the low texels of the GI resolve that land in them, each traced from its own
/// surface point and read back by interpolating the cells round each texel. Nothing is kept in screen space. <see cref="GiCache"/> runs the passes.
/// </summary>
static class GiCacheShaders
{
    /// <summary>
    /// How high over a surface a plane the eye sees it through is looked for (<c>overlayOver</c>), in units.
    /// </summary>
    const float OverlayReach = 12;

    /// <summary>
    /// A float as a GLSL literal (invariant culture, always with a decimal point).
    /// </summary>
    static string F(float v) => v.ToString("0.0########", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// The per-frame view (<see cref="GiCacheView"/>), alone or after the trace's probe constants.
    /// </summary>
    static readonly string ViewFields = $$"""
            vec4 vEye;      // xyz the eye, w the low target's divisor
            vec4 vRight, vUp, vBack;   // vRight.w and vUp.w carry the frame's clip-space jitter NDC (2 * JitterPixels / FullSize)
            vec4 vPlanes;   // xy the scene depth's near and far, zw tan(fov/2) * aspect, tan(fov/2) of the drawn window
            vec4 vSize;     // xy the low target, zw the render size
            vec4 vCells;    // x the finest cell, y cell size per unit of eye distance, z the eye distance the cache ends at, w where in a level the next one starts to blend in
            uvec4 vFrame;   // x the frame (from 1), y the age a cell is evicted at, z the most frames between a settled cell's traces, w the frames between any other's (GiCachePace)
            uvec4 vMoverCount;   // x the moving objects set, y lighting flags (bit 0: reset cached light, bit 1: fast lighting change)
            vec4 vMovers[{{GiCacheView.MaxMovers}}];   // xyz the centre, w the radius

        """;

    /// <summary>
    /// <see cref="ViewFields"/> as the View uniform block at binding 8.
    /// </summary>
    static readonly string ViewBlock = "\nlayout(set = 0, binding = 8, std140) uniform View\n{\n" + ViewFields + "};\n";

    /// <summary>
    /// A cell as the table holds it, and the table's constants.
    /// </summary>
    static readonly string CellStruct = $$"""
        struct Cell
        {
            vec4 light;     // rgb the mean of the ring's subsets, a how many of them there are / RING
            vec3 point;     // xyz the cell's surface point (mean of its texels' positions)
            uint smoothRgb; // E5B9G9R9 packed smoothed light written by Smooth (0: fall back to light.rgb)
            vec4 normal;    // xyz the surface normal (mean, unnormalised), w the cell's state (cellState)
            ivec4 coord;    // xyz the cell, w level | (axis << 8) | (kept << 16)
        };
        const uint CAPACITY = MEITOU_CACHE_CAPACITY, WAYS = 8u, RING = {{GiCache.Ring}}u, NONE = 0xffffffffu;
        // A cell's state, 24 bits exact in a float: the ring's valid subsets as a bit mask (16; none: a new cell), how many traces running gave the
        // light the ring held (4), the subset traced next (4).
        float cellState(uint mask, uint quiet, uint next) { return float(mask | (quiet << 16) | (next << 20)); }
        uint stateMask(float state) { return uint(state) & 0xffffu; }
        uint stateQuiet(float state) { return (uint(state) >> 16) & 15u; }
        uint stateNext(float state) { return uint(state) >> 20; }
        // Shared exponent, 9 bits a channel (as E5B9G9R9): a subset's or smoothed cell's light in one word.
        uint packLight(vec3 c)
        {
            if (any(isnan(c)) || any(isinf(c))) return 0u;
            c = clamp(c, vec3(0.0), vec3(65408.0));
            float m = max(c.r, max(c.g, c.b));
            if (m < 1.0 / 16384.0) return 0u;
            int e = clamp(int(floor(log2(m))) + 1, -14, 16);
            uvec3 q = uvec3(c * exp2(float(9 - e)) + 0.5);
            if (max(q.r, max(q.g, q.b)) >= 512u && e < 16) { e++; q = uvec3(c * exp2(float(9 - e)) + 0.5); }
            q = min(q, uvec3(511u));
            return q.r | (q.g << 9) | (q.b << 18) | (uint(e + 15) << 27);
        }
        vec3 unpackLight(uint v)
        {
            if (v == 0u) return vec3(0.0);
            return vec3(float(v & 511u), float((v >> 9) & 511u), float((v >> 18) & 511u)) * exp2(float(int(v >> 27) - 15 - 9));
        }

        """;

    /// <summary>
    /// Sets the table size before compiling the cache's Vulkan or Metal shader.
    /// </summary>
    internal static string ForCapacity(string source, int capacity) =>
        source
            .Replace("MEITOU_CACHE_CAPACITY", capacity.ToString(System.Globalization.CultureInfo.InvariantCulture) + "u", StringComparison.Ordinal);

    /// <summary>
    /// The key hashes and the cell size. Needs <c>vCells</c>.
    /// </summary>
    const string Hashes = """
        uint cacheMix(uint h)
        {
            h ^= h >> 16; h *= 0x7feb352du; h ^= h >> 15; h *= 0x846ca68bu; h ^= h >> 16;
            return h;
        }
        uint cacheHash(ivec3 c, int level, int axis, uint seed)
        {
            uint h = cacheMix(uint(c.x) ^ seed);
            h = cacheMix(h ^ uint(c.y));
            h = cacheMix(h ^ uint(c.z));
            return cacheMix(h ^ uint(level | (axis << 8)));
        }
        // The first of the eight slots a key may take, and the key as stored (never 0, the empty slot).
        uint cacheBase(ivec3 c, int level, int axis) { return cacheHash(c, level, axis, 0x9e3779b9u) & (CAPACITY - WAYS); }
        uint cacheCheck(ivec3 c, int level, int axis) { return cacheHash(c, level, axis, 0x85ebca6bu) | 1u; }
        // A cell's own number: its turn among the others and the shift of its rays. w holds level | (axis << 8) | (kept << 16), masked to level+axis.
        uint cellSeed(ivec4 coord)
        {
            return cacheMix(uint(coord.x) * 73856093u ^ uint(coord.y) * 19349663u ^ uint(coord.z) * 83492791u ^ uint(coord.w & 65535));
        }
        float cellSize(int level) { return vCells.x * exp2(float(level)); }
        vec3 axisDirection(int axis)
        {
            int a = axis % 6;
            vec3 d = vec3(0.0);
            d[a >> 1] = (a & 1) == 0 ? 1.0 : -1.0;
            return d;
        }
        // Tangential distance of a cell's mean surface point q from its cell boundaries, down-weighting thin boundary sliver cells against full
        // coplanar neighbours.
        float sliverWeight(vec3 q, ivec3 cCoord, float s, int normalAxis)
        {
            vec3 uCell = clamp(q / s - vec3(cCoord), 0.0, 1.0);
            vec3 edgeDist = min(uCell, 1.0 - uCell);
            float tanMargin = normalAxis == 0 ? min(edgeDist.y, edgeDist.z)
                            : normalAxis == 1 ? min(edgeDist.x, edgeDist.z)
                                              : min(edgeDist.x, edgeDist.y);
            return max(smoothstep(0.0, 0.12, tanMargin), 0.02);
        }

        """;

    /// <summary>
    /// A low texel's surface (as the resolve picks it: the first pixel of its block that takes the probes), its position from the depth and its flat
    /// normal from the depth's slope (KenshiNative: a mapped normal's bumps are noise to the light), and which cells it belongs to: the level by the
    /// eye distance (the next coarser one blending in over the top of each level) and the axis nearest the normal (the second nearest blending in
    /// towards the diagonal), interiors apart.
    /// </summary>
    static readonly string Surface = DepthConvention.Glsl + $$"""
        {{GiShaders.OctEncode}}
        {{GiShaders.OctDirection}}
        float depthAt(ivec2 px)
        {
            float d = texelFetch(uNearDepth, px, 0).r;
            return depthIsSky(d) ? 0.0 : depthViewZ(d, vPlanes.xy);
        }
        vec3 positionAt(ivec2 px, float z)
        {
            vec2 ndc = (vec2(px) + 0.5) / vSize.zw * 2.0 - 1.0;
            return vEye.xyz + (vRight.xyz * (ndc.x - vRight.w) * vPlanes.z + vUp.xyz * (ndc.y - vUp.w) * vPlanes.w - vBack.xyz) * z;
        }
        // On the side with the smaller step at an edge.
        vec3 sideStep(ivec2 px, vec3 p, ivec2 o)
        {
            ivec2 last = ivec2(vSize.zw) - 1, a = clamp(px + o, ivec2(0), last), b = clamp(px - o, ivec2(0), last);
            float za = depthAt(a), zb = depthAt(b);
            vec3 ahead = za > 0.0 ? positionAt(a, za) - p : vec3(1e9), behind = zb > 0.0 ? p - positionAt(b, zb) : vec3(1e9);
            return dot(ahead, ahead) < dot(behind, behind) ? ahead : behind;
        }
        vec3 towardsEye(vec3 g, vec3 p) { return dot(g, vEye.xyz - p) < 0.0 ? -g : g; }
        vec3 planeNormal(vec3 a, vec3 b, vec3 p)
        {
            vec3 g = cross(a, b);
            float size = dot(g, g);
            return size < 1e-12 || size > 1e30 ? vec3(0.0) : towardsEye(g / sqrt(size), p);
        }
        // The surface's flat normal from the depth, on the side with the smaller step. Where it turns more than 45 degrees from the lit fragment's own normal (an edge
        // the step rule got wrong: a silhouette, a crest, a pixel-thin part), the plane through one neighbour along each axis nearest that normal; none near it, the
        // fragment's normal itself. On a sand fillet (where shading turns upward from the wall) reject planes built across a silhouette depth jump so
        // thin poles and corners never hand back a grazing background plane.
        vec3 flatNormal(ivec2 px, vec3 p, vec3 shading, bool fillet)
        {
            vec3 dx = sideStep(px, p, ivec2(1, 0)), dy = sideStep(px, p, ivec2(0, 1));
            vec3 g = planeNormal(dx, dy, p);
            float maxStep = max(16.0 * (2.0 * vPlanes.w * distance(p, vEye.xyz) / max(vSize.w, 1.0)), 2.0);
            if (fillet && dot(g, g) > 0.5 && max(length(dx), length(dy)) <= maxStep) return g;
            if (!fillet && dot(g, shading) >= 0.7071) return g;
            ivec2 last = ivec2(vSize.zw) - 1;
            vec3 best = shading;
            float fit = fillet ? -1.0 : 0.7071;
            for (int k = 0; k < 4; k++)
            {
                ivec2 ox = ivec2((k & 1) == 0 ? 1 : -1, 0), oy = ivec2(0, (k & 2) == 0 ? 1 : -1);
                ivec2 a = clamp(px + ox, ivec2(0), last), b = clamp(px + oy, ivec2(0), last);
                float za = depthAt(a), zb = depthAt(b);
                if (za <= 0.0 || zb <= 0.0 || a == px || b == px) continue;
                vec3 ea = positionAt(a, za) - p, eb = positionAt(b, zb) - p;
                if (fillet && max(length(ea), length(eb)) > maxStep) continue;
                vec3 c = planeNormal(ea, eb, p);
                if (dot(c, c) > 0.5 && dot(c, shading) > fit) { best = c; fit = dot(c, shading); }
            }
            return best;
        }
        // A fillet's ground normal out of its shading normal m = normalize(mix(face, ground, s)) (AtmosphereShaders atmoFilletShare): the unit
        // vector g with m * k = (1 - s) face + s g. Gathered at m by the axis nearest it the light stepped from the face's to the ground's as
        // m passed 45 degrees, a light or a dark band across the sand's fade on a shaded wall (**Observed**, a placed Concrete Wall at 17:30).
        // Where flatN diverges from the mesh's smooth normal (bevels, curved walls, rocks, thin poles) and s is small, (1 - s)/s amplifies the
        // error and tips g sideways or downward: guard the discriminant and blend smoothly to +Y when g loses upward alignment or s is low.
        vec3 filletGround(vec3 m, vec3 face, float s)
        {
            const vec3 up = vec3(0.0, 1.0, 0.0);
            if (s < 0.02) return up;
            float r = 1.0 - s, c = dot(m, face);
            float disc = r * r * c * c - r * r + s * s;
            if (disc < 0.0) return up;
            vec3 g = (r * c + sqrt(disc)) * m - r * face;
            float g2 = dot(g, g);
            if (g2 <= 1e-8) return up;
            g *= inversesqrt(g2);
            float trust = smoothstep(0.15, 0.45, s) * smoothstep(0.45, 0.70, g.y);
            return normalize(mix(up, g, trust));
        }
        // False: nothing in the block takes the probes, or it is past the cache's end. A fillet texel is two: the ground's part at p along n,
        // and the face's (faceShare of its light) at pFace along nFace.
        bool texelSurface(ivec2 low, out vec3 p, out vec3 n, out bool interior, out bool fillet, out vec3 pFace, out vec3 nFace, out float faceShare, out int pickedK)
        {
            pFace = nFace = vec3(0.0);
            faceShare = 0.0;
            pickedK = 0;
            int div = int(vEye.w);
            ivec2 px = ivec2(-1);
            uvec4 surface = uvec4(0u);
            p = n = vec3(0.0);
            interior = false;
            fillet = false;
            for (int k = 0; k < 4 && px.x < 0; k++)
            {
                ivec2 q = min(low * div + ivec2(k & 1, k >> 1) * (div - 1), ivec2(vSize.zw) - 1);
                uvec4 s = texelFetch(uSurfaceTarget, q, 0);
                if ((s.w & 256u) != 0u) { px = q; pickedK = k; surface = s; }
            }
            float z = px.x < 0 ? 0.0 : depthAt(px);
            if (z <= 0.0) return false;
            p = positionAt(px, z);
            if (distance(p, vEye.xyz) >= vCells.z) return false;
            vec3 shading = giOctDir(vec2(surface.xy) / 65535.0 * 2.0 - 1.0);
            fillet = (surface.w & (2147483648u | 524288u)) == 2147483648u;
            vec3 flatN = flatNormal(px, p, shading, fillet);
            if (fillet)
            {
                // Step off the geometric face along flatN (capped at 0.4 units like KN's knGiBandReceiver so zoomed-out bands stay in the corner)
                // and trace/gather around the upward fillet shading normal so the blend matches the ground beside it and agrees with GiResolve.Apply.
                // On a face standing from the ground the point also drops down and out by the pixel's drop (AtmosphereShaders atmoFilletDrop): the
                // ground's own point at the contact, the face's at the band's top, on the fillet's 45-degree line between. Lit from up the face at the
                // contact, a point saw more sky than the ground at the face's foot and the band stood out lighter than the ground it meets
                // (**Observed**,
                // a placed Concrete Wall in its shadow at 17:30).
                float pixelWorld = 2.0 * vPlanes.w * z / max(vSize.w, 1.0);
                float stepOff = min(max(2.0 * pixelWorld, 0.15), 0.40);
                float drop = float((surface.z >> 16) & 255u) / 8.0;
                float side = length(flatN.xz);
                pFace = p;
                nFace = flatN;
                faceShare = 1.0 - float(surface.z >> 24) / 255.0;
                n = filletGround(shading, flatN, 1.0 - faceShare);
                if (side > 0.5)
                {
                    // Vertical walls, poles and overhangs drop straight down at stepOff off the face (staying inside local shade/overhangs);
                    // flared faces (flatN.y > 0) step out along their slope so p stays outside the base.
                    float slopeOut = clamp(flatN.y / side, 0.0, 1.0);
                    float outDist = min(stepOff + drop * slopeOut, 4.0);
                    vec2 away = flatN.xz / side * outDist;
                    p += vec3(away.x, -drop, away.y);
                }
                else p += flatN * stepOff;
            }
            else
            {
                n = flatN;
                // Nudge 2 mm along the surface normal into open air so flat walls/floors aligned with exact FinestCell (2.0) boundaries never
                // split randomly across two parallel cell planes under floating-point depth reconstruction and Halton jitter.
                p += n * 0.02;
            }
            interior = (surface.w & 512u) != 0u;
            return true;
        }
        // The level (and how much of the next coarser one) at eye distance d.
        int cellLevel(float d, out float up)
        {
            float level = log2(max(d * vCells.y, vCells.x) / vCells.x);
            up = smoothstep(vCells.w, 1.0, fract(level));
            return int(floor(level));
        }
        // The axis nearest n (0..5: +x, -x, +y, -y, +z, -z; 6..11 the same indoors), the second nearest and how much of it: half on the diagonal between them, none {{F(GiCache.AxisBlend)}} past it.
        int cellAxis(vec3 n, bool interior, out int second, out float share)
        {
            vec3 a = abs(n);
            int i = a.x >= a.y && a.x >= a.z ? 0 : a.y >= a.z ? 1 : 2;
            int j = i == 0 ? (a.y >= a.z ? 1 : 2) : i == 1 ? (a.x >= a.z ? 0 : 2) : (a.x >= a.y ? 0 : 1);
            int indoor = interior ? 6 : 0;
            second = j * 2 + (n[j] < 0.0 ? 1 : 0) + indoor;
            share = 0.5 * (1.0 - smoothstep(0.0, {{F(GiCache.AxisBlend)}}, a[i] - a[j]));
            return i * 2 + (n[i] < 0.0 ? 1 : 0) + indoor;
        }

        """;

    /// <summary>
    /// Whether any moving object (<c>vMovers</c>) is within ray reach (<c>moverNear</c>) or directly touching (<c>moverTouch</c>) a cell of size
    /// <c>s</c> at <c>p</c>, shared by <see cref="Evict"/>, <see cref="Touch"/> and <see cref="BuildTraceSource"/>.
    /// </summary>
    static readonly string MoverNear = $$"""
        bool moverNear(vec3 p, float s)
        {
            float baseReach = max({{F(GiCache.Reach)}}, {{F(GiCache.ReachCells)}} * s) + s;
            for (uint i = 0u; i < vMoverCount.x; i++)
            {
                // Cap per-mover wake-up reach by the mover's own scale so distant spinning windmills do not force far outdoor town cells to trace
                // every frame, while indoor rooms (doors, baffles, orbs) still stay fully covered.
                float reach = min(baseReach, max(8.0 * vMovers[i].w, 120.0));
                if (distance(p, vMovers[i].xyz) < vMovers[i].w + reach) return true;
            }
            return false;
        }
        bool moverTouch(vec3 p, float s)
        {
            float margin = 1.5 * s;
            for (uint i = 0u; i < vMoverCount.x; i++)
                if (distance(p, vMovers[i].xyz) < vMovers[i].w + margin) return true;
            return false;
        }

        """;

    /// <summary>
    /// Once a frame, first: every cell no texel touched for <c>vFrame.y</c> frames (fewer as the table fills; 1 frame on a lighting jump so
    /// vanished fixtures and off-screen surfaces drop stale pre-cut radiance, 1 frame when touching a moving object, and 30 frames within ray reach
    /// of one so jitter-occluded corner cells survive the 8-frame Halton cycle) gives its slot back, its state emptied (a slot taken again reads as
    /// a new cell from its first touch); the list of this frame's cells empties. A cell left untouched for a while, or whose surface moved, forgets
    /// that it had settled: what lights it may have changed.
    /// </summary>
    public static readonly string Evict = "#version 460\nlayout(local_size_x = 64) in;\n" + CellStruct + """
        layout(set = 0, binding = 0, std430) buffer Keys { uint keys[]; };
        layout(set = 0, binding = 1, std430) readonly buffer Stamps { uint stamps[]; };   // twice the frame last touched, plus one where movedOut
        layout(set = 0, binding = 2, std430) buffer Control { uint control[]; };   // 0 this frame's cells, 1..3 the trace's dispatch, 4 the cells held
        layout(set = 0, binding = 3, std430) buffer Cells { Cell cells[]; };
        const uint UNSEEN = 16u;   // frames
        """ + ViewBlock + Hashes + MoverNear + """
        void main()
        {
            uint slot = gl_GlobalInvocationID.x;
            if (slot == 0u) { control[0] = 0u; control[5] = 0u; }
            if (slot >= CAPACITY || keys[slot] == 0u) return;
            uint held = control[4], age = vFrame.y;
            if (held > CAPACITY / 2u) age = min(age, 120u);
            if (held > CAPACITY * 5u / 8u) age = min(age, 30u);
            uint unseen = vFrame.x - stamps[slot] / 2u;
            if (unseen >= 2u && vMoverCount.x > 0u)
            {
                float s = cellSize(cells[slot].coord.w & 255);
                vec3 cPos = (vec3(cells[slot].coord.xyz) + 0.5) * s;
                if (moverTouch(cPos, s)) age = 1u;
                else if (unseen >= 31u && moverNear(cPos, s)) age = 30u;
            }
            if (unseen > age)
            {
                keys[slot] = 0u;
                cells[slot].light = vec4(0.0);
                cells[slot].normal.w = 0.0;
                cells[slot].smoothRgb = 0u;
                atomicAdd(control[4], 0xffffffffu);
                return;
            }
            uint flags = vMoverCount.y;
            if ((flags & 1u) != 0u || ((flags & 2u) != 0u && unseen > 4u))
            {
                cells[slot].light = vec4(0.0);
                cells[slot].smoothRgb = 0u;
                cells[slot].normal.w = cellState(0u, 0u, stateNext(cells[slot].normal.w));
                return;
            }
            if (unseen == UNSEEN || (stamps[slot] & 1u) != 0u)
            {
                float state = cells[slot].normal.w;
                cells[slot].normal.w = cellState(stateMask(state), 0u, stateNext(state));
            }
        }
        """;

    /// <summary>
    /// Per low texel: the cells it belongs to (up to two levels times two axes), made where missing; its position and normal added into each one's
    /// sums for the frame (12-bit fixed point within the cell); each cell listed once for the trace. A cell
    /// that is not traced this frame (<c>cellDue</c>) is only stamped.
    /// </summary>
    public static readonly string Touch = "#version 460\nlayout(local_size_x = 8, local_size_y = 8) in;\n" + CellStruct + """
        layout(set = 0, binding = 0) uniform usampler2D uSurfaceTarget;
        layout(set = 0, binding = 1) uniform sampler2D uNearDepth;
        layout(set = 0, binding = 2, std430) buffer Keys { uint keys[]; };
        layout(set = 0, binding = 3, std430) buffer Stamps { uint stamps[]; };
        layout(set = 0, binding = 4, std430) buffer Sums { uvec4 sums[]; };     // per cell: position and count, normal
        layout(set = 0, binding = 5, std430) buffer Cells { Cell cells[]; };
        layout(set = 0, binding = 6, std430) buffer Control { uint control[]; };
        layout(set = 0, binding = 7, std430) writeonly buffer Active { uint listed[]; };
        layout(set = 0, binding = 9, std430) writeonly buffer Touched { uint touched[]; };
        layout(set = 0, binding = 10, r32ui) uniform writeonly uimage2D uTexelCache;
        """ + ViewBlock + Hashes + MoverNear + Surface + $$"""
        uint cacheInsert(ivec3 c, int level, int axis, out bool made)
        {
            made = false;
            uint base = cacheBase(c, level, axis), check = cacheCheck(c, level, axis);
            for (uint k = 0u; k < WAYS; k++)
                if (keys[base + k] == check) return base + k;
            for (uint k = 0u; k < WAYS; k++)
            {
                uint was = atomicCompSwap(keys[base + k], 0u, check);
                if (was == 0u) { made = true; return base + k; }
                if (was == check) return base + k;
            }
            return NONE;
        }
        // Whether a cell is traced this frame. A new or just changed one always; the others every vFrame.w frames or so, their turn by their seed: a still scene's
        // rays give the same light again, so tracing each cell every frame only shortens how fast a change of light is followed. For the same reason
        // a cell whose traces keep giving the light it holds waits twice as long after every fourth, up to vFrame.z; not one with something moving
        // in its rays' reach. The answer is the same for all the cell's texels: traced on some of them alone, its point went to those and its light with it.
        bool cellDue(uint slot, ivec4 coord, float s)
        {
            float state = cells[slot].normal.w;
            if (bitCount(stateMask(state)) < {{GiCache.FirstSubsets}}) return true;
            // Odd, so the turns go through every phase of the upscaler's jitter: at 4 or 8 frames a cell always saw the same few, and its point with them.
            // The finest cells, four times as many to a surface as the next, take turns of twice the length: every 3, 5, 7 or 9 frames where the others
            // take 1, 3 or 5, a ring of under 2 s at any pace (not on a fast change of the light).
            uint turn = (coord.w & 255) == 0 && vFrame.z > vFrame.w ? vFrame.w * 2u : vFrame.w;
            uint seed = cellSeed(coord), stride = turn | 1u;
            uint period = min(turn << (stateQuiet(state) >> 2), vFrame.z) | 1u;
            if ((vFrame.x + seed % period) % period == 0u) return true;
            if (vMoverCount.x == 0u) return false;
            int level = coord.w & 255;
            bool indoorNear = ((coord.w >> 8) & 255) >= 6 && level <= 2;
            bool strideDue = period != stride && (vFrame.x + seed % stride) % stride == 0u;
            if (indoorNear || strideDue || level <= 1)
            {
                vec3 cPos = (vec3(coord.xyz) + 0.5) * s;
                if ((indoorNear || strideDue) && moverNear(cPos, s)) return true;
                if (level <= 1 && moverTouch(cPos, s)) return true;
            }
            return false;
        }
        // Whether the surface at p has moved out past the point its cell is traced from (a door the movers do not name).
        bool movedOut(uint slot, vec3 p, int axis, float s)
        {
            int along = axis % 6;
            float ahead = p[along >> 1] - cells[slot].point[along >> 1];
            return ((along & 1) == 0 ? ahead : -ahead) > 0.25 * s;
        }
        void touch(vec3 p, vec3 n, int level, int axis, bool fillet)
        {
            float s = cellSize(level);
            ivec3 c = ivec3(floor(p / s));
            bool made;
            uint slot = cacheInsert(c, level, axis, made);
            if (slot == NONE) return;
            if (made)
            {
                cells[slot] = Cell(vec4(0.0), vec3(0.0), 0u, vec4(0.0), ivec4(c, level | (axis << 8)));
                atomicAdd(control[4], 1u);
            }
            uint prevStamp = atomicMax(stamps[slot], vFrame.x * 2u + (!made && movedOut(slot, p, axis, s) ? 1u : 0u));
            if (prevStamp / 2u != vFrame.x) touched[atomicAdd(control[5], 1u)] = slot;
            if (!made && !cellDue(slot, ivec4(c, level | (axis << 8)), s)) return;
            uvec3 q = uvec3(clamp(p / s - vec3(c), 0.0, 1.0) * 4095.0 + 0.5), m = uvec3((n * 0.5 + 0.5) * 4095.0 + 0.5);
            atomicAdd(sums[slot * 2u].x, q.x);
            atomicAdd(sums[slot * 2u].y, q.y);
            atomicAdd(sums[slot * 2u].z, q.z);
            // The trace empties the sums of every cell listed, so the first texel to add to them lists the cell.
            if (atomicAdd(sums[slot * 2u].w, 1u) == 0u) listed[atomicAdd(control[0], 1u)] = slot;
            atomicAdd(sums[slot * 2u + 1u].x, m.x);
            atomicAdd(sums[slot * 2u + 1u].y, m.y);
            atomicAdd(sums[slot * 2u + 1u].z, m.z);
            // The texel farthest out along the cell's axis (plus one: 0 is none), for the point the cell traces from (the trace's main).
            // Fillet pixels lie on a vertical/sloped wall while binning into +Y; skipping outer-snapping keeps shared cells on the ground height
            // and fillet-only cells on the mean of their outward-offset points instead of snapping y into a sloped wall.
            if (!fillet)
            {
                int along = axis % 6;
                uint out_ = q[along >> 1];
                atomicMax(sums[slot * 2u + 1u].w, ((along & 1) == 0 ? out_ : 4095u - out_) + 1u);
            }
        }

        // The cells a texel's point p along n lights from, at its level and the next coarser one, on its axis and the second nearest.
        void touchTexel(vec3 p, vec3 n, bool interior, bool fillet)
        {
            float up, share;
            int second, level = cellLevel(distance(p, vEye.xyz), up);
            int axis = cellAxis(n, interior, second, share);
            for (int l = 0; l < 2; l++)
            {
                if ((l == 0 ? 1.0 - up : up) <= 0.0) continue;
                touch(p, n, level + l, axis, fillet);
                if (share > 0.0) touch(p, n, level + l, second, fillet);
            }
        }

        void main()
        {
            ivec2 low = ivec2(gl_GlobalInvocationID.xy);
            if (any(greaterThanEqual(low, ivec2(vSize.xy)))) return;
            vec3 p, n, pFace, nFace;
            bool interior, fillet;
            float faceShare;
            int pickedK;
            if (!texelSurface(low, p, n, interior, fillet, pFace, nFace, faceShare, pickedK))
            {
                imageStore(uTexelCache, low, uvec4(0u));
                return;
            }
            uint packed = 1u | (uint(pickedK) << 1) | (interior ? 8u : 0u);
            if (fillet) packed |= 16u;
            else
            {
                uvec2 oct = uvec2(clamp(giOct(n) * 0.5 + 0.5, 0.0, 1.0) * 8191.0 + 0.5);
                packed |= (oct.x << 5) | (oct.y << 18);
            }
            imageStore(uTexelCache, low, uvec4(packed, 0u, 0u, 0u));
            // Upright terrain-blend fillets project p downward toward the ground: let real ground pixels populate the +Y cells instead of
            // dragging cell centres into flared foundations or below displaced terrain, while Gather still interpolates from them. Always
            // populate the real face cell (pFace, nFace) on fillets so Gather can fall back to local traced face light when no +Y ground cell
            // exists at p (e.g. ground hidden under grass, props or overhangs) instead of leaking coarse probes.
            if (faceShare < 0.98 && (!fillet || length(nFace.xz) <= 0.5)) touchTexel(p, n, interior, fillet);
            if (fillet || faceShare > 0.02) touchTexel(pFace, nFace, interior, false);
        }
        """;

    /// <summary>
    /// The trace's and smooth's indirect dispatches: one workgroup per cell listed for trace (<c>control[1..3]</c>) and one 64-thread workgroup per
    /// 64 cells touched this frame for <see cref="Smooth"/> (<c>control[6..8]</c>).
    /// </summary>
    public const string Arguments = """
        #version 460
        layout(local_size_x = 1) in;
        layout(set = 0, binding = 0, std430) buffer Control { uint control[]; };
        void main()
        {
            control[1] = control[0];
            control[2] = 1u;
            control[3] = 1u;
            control[6] = (control[5] + 63u) / 64u;
            control[7] = 1u;
            control[8] = 1u;
        }
        """;

    /// <summary>
    /// Builds the trace's declarations; its Params block: <see cref="GiProbes"/>' constants, the rays' reach, the view, and (when
    /// <paramref name="sunMap"/> is set) the traced sun map's lookup parameters and sampler.
    /// </summary>
    static string BuildTraceSource(bool subgroup32, bool sunMap)
    {
        string subgroupExtensions = subgroup32 ? """
            #extension GL_KHR_shader_subgroup_basic : require
            #extension GL_KHR_shader_subgroup_ballot : require
            #extension GL_KHR_shader_subgroup_arithmetic : require
            """ + "\n" : "";
        string sunMapFields = sunMap ? """
            vec4 sunMapOrigin;   // xyz: VolumeEye, w: layer count
            vec4 sunMapTexels;   // xyz: per-layer texel size in world units
            mat4 sunMapTile[3];  // world - sunMapOrigin.xyz -> (u, v, distance from plane)
        """ + "\n" : "";
        string sunMapBinding = sunMap ? "layout(set = 0, binding = 19) uniform sampler2DArray uShadowSunMap;\n" : "";
        return $$"""
        #version 460
        #extension GL_EXT_ray_query : require
        #extension GL_EXT_buffer_reference : require
        #extension GL_EXT_buffer_reference_uvec2 : require
        #extension GL_EXT_scalar_block_layout : require
        {{subgroupExtensions}}layout(local_size_x = {{GiCache.RaysPerCell}}) in;
        {{Meitou.Game.Rendering.Gpu.BindlessTable.Declarations(1)}}

        layout(set = 0, binding = 0) uniform accelerationStructureEXT uScene;
        {{GiShaders.GeometryStruct}}
        {{CellStruct}}
        layout(set = 0, binding = 1, std430) readonly buffer Geometries { Geometry geometries[]; };
        layout(set = 0, binding = 2, std430) buffer Cells { Cell cells[]; };
        layout(set = 0, binding = 3, std140) uniform Params
        {
            vec4 uGiParams;
            vec4 uGiGrid[4];
            vec4 uGiRoom[2];
            mat4 rotation;
            vec4 origin;        // xyz: the traced scene's origin
            vec4 sunLight;
            vec4 lightDir;
            vec4 maps;
            vec4 skyShape;
            vec4 albedo;
            vec4 rayLength;
            vec4 uLightGrid;
            vec4 extra;         // y: the far cascade's period
            vec4 cloudSlots[3];
            vec4 cacheReach;    // x the rays' least length, y the most one sample may bring, z how far the drawn rocks lie under the traced ones (RockSmoothing.RayDeviation), w the rays' length in cells
        {{ViewFields}}{{sunMapFields}}
        };
        layout(set = 0, binding = 4) uniform sampler2D uGiIrradiance;
        layout(set = 0, binding = 5) uniform sampler2D uGiDistance;
        layout(set = 0, binding = 6) uniform sampler2D uGiBase;
        layout(set = 0, binding = 7) uniform samplerCube uAtmoIrradiance;
        layout(set = 0, binding = 8) uniform sampler2D uAtmoAmbientMap;
        layout(set = 0, binding = 9) uniform sampler2D uGround;
        layout(set = 0, binding = 10) uniform sampler2D uLightCells;
        layout(set = 0, binding = 11) uniform sampler2D uLightIndex;
        layout(set = 0, binding = 12) uniform sampler2D uLightData;
        layout(set = 0, binding = 13, std430) buffer Sums { uvec4 sums[]; };
        layout(set = 0, binding = 14, std430) readonly buffer Active { uint listed[]; };
        layout(set = 0, binding = 17, std430) buffer Ring { uint ring[]; };
        {{sunMapBinding}}#define LAMP_DIFFUSE_ONLY
        #define HIT_INTERIOR ((g.interior & 1u) != 0u || !open)
        {{GiShaders.LampTileTrace}}
        {{GiShaders.ProbeSampling}}
        {{GiShaders.HitFunctions}}
        {{Hashes}}
        {{MoverNear}}
        """;
    }

    /// <summary>
    /// Builds the trace's body: one workgroup per cell listed this frame, one ray per invocation from the cell's surface point (its texels' mean,
    /// averaged over frames) round its normal, cosine weighted; the mean into the ring's slot for this frame's subset of directions, and the cell's
    /// light the mean of the subsets it holds. With <paramref name="subgroup32"/>, uses zero shared memory and zero barriers; with
    /// <paramref name="sunMap"/>, samples <c>uShadowSunMap</c> instead of tracing a secondary sun shadow ray at each hit.
    /// </summary>
    static string BuildTraceBody(bool subgroup32, bool sunMap)
    {
        string overlayDecl = subgroup32 ? "" : "shared float overlay;   // the group's cell's overlayOver\n";
        string partialDecl = subgroup32 ? "" : $"shared vec3 partial[{GiCache.RaysPerCell}];\n";
        string cellSetup = subgroup32
            ? "uint slot = listed[gl_WorkGroupID.x], i = gl_SubgroupInvocationID;"
            : "uint slot = listed[gl_WorkGroupID.x], i = gl_LocalInvocationID.x;";
        string activeExpr = "gl_NumWorkGroups.x";
        string overlayCompute = subgroup32 ? """
                float overlay = 0.0;
                if (subgroupElect())
                {
                    float high = overlayOver(world, n);
                    overlay = high > 0.0 ? 2.0 * high + 0.5 : 0.0;
                }
                overlay = subgroupBroadcastFirst(overlay);
            """ : """
                if (i == 0u)
                {
                    float high = overlayOver(world, n);
                    overlay = high > 0.0 ? 2.0 * high + 0.5 : 0.0;
                }
                barrier();
            """;
        string reduceLoop = subgroup32 ? $$"""
                    vec3 sampleLight = rayLight(world, dir, max(cacheReach.x, cacheReach.w * s), axis < 6, cacheReach.z / max(dot(n, dir), 0.2), overlay, n);
                    if (any(isnan(sampleLight)) || any(isinf(sampleLight))) sampleLight = vec3(0.0);
                    vec3 sumLight = subgroupAdd(sampleLight);
                    if (i == 0u)
                    {
                        vec3 traced = sumLight / float({{GiCache.RaysPerCell}});
                        if (!warming) updateQuiet(unpackLight(ring[slot * RING + k]), traced, giDecode(cell.light.rgb), mask, quiet);
                        ring[slot * RING + k] = packLight(traced);
                    }
                    mask |= 1u << k;
            """ : $$"""
                    vec3 sampleLight = rayLight(world, dir, max(cacheReach.x, cacheReach.w * s), axis < 6, cacheReach.z / max(dot(n, dir), 0.2), overlay, n);
                    partial[i] = any(isnan(sampleLight)) || any(isinf(sampleLight)) ? vec3(0.0) : sampleLight;
                    barrier();
                    for (uint step = gl_WorkGroupSize.x / 2u; step > 0u; step >>= 1u)
                    {
                        if (i < step) partial[i] += partial[i + step];
                        barrier();
                    }
                    if (i == 0u)
                    {
                        vec3 traced = partial[0] / float({{GiCache.RaysPerCell}});
                        if (!warming) updateQuiet(unpackLight(ring[slot * RING + k]), traced, giDecode(cell.light.rgb), mask, quiet);
                        ring[slot * RING + k] = packLight(traced);
                    }
                    mask |= 1u << k;
                    barrier();
            """;
        return $$"""
        // Cosine-weighted about n; the basis is Duff et al.'s with y as its pole, continuous on everything that does not face straight down.
        vec3 cosineDirection(vec3 n, vec2 xi)
        {
            float s = n.y >= 0.0 ? 1.0 : -1.0, a = -1.0 / (s + n.y), b = n.x * n.z * a;
            vec3 t = vec3(1.0 + s * n.x * n.x * a, -s * n.x, s * b), u = vec3(b, -n.z, s + n.z * n.z * a);
            float r = sqrt(xi.x), phi = 6.2831853 * xi.y;
            return normalize(t * (r * cos(phi)) + u * (r * sin(phi)) + n * sqrt(max(1.0 - xi.x, 0.0)));
        }
        // The irradiance at end towards dir: the probes', the sky's ambient where they do not reach.
        vec3 probeOrSky(vec3 end, vec3 dir)
        {
            vec4 cache = giIrradiance(end, dir, -dir);
            vec3 sky = skyIrradiance(dir) * {{F(1 - Meitou.Data.World.KenshiLighting.DielectricSpecular)}} * ambientMap(end).rgb * lightDir.w;
            // Below the horizon the ray ends over ground that it did not reach, lit by the sun (giFarBounce).
            if (albedo.w > 0.5 && dir.y < 0.0)
            {
                vec3 ground = textureLod(uGround, (end.xz + maps.w) / (2.0 * maps.w), GI_GROUND_LOD).rgb;
                vec3 sun = {{F(MathF.PI * (1 - Meitou.Data.World.KenshiLighting.DielectricSpecular))}} * max(lightDir.y, 0.0) * sunLight.rgb * ambientMap(end).a * 2.0;
                sky += giFarBounce(ground, sun, dir.y);
            }
            return mix(sky, cache.rgb, cache.a);
        }
        // The probes as a radiance cache: the light coming from dir, read at the ray's end (radianceFrom: their irradiance towards dir and away from
        // it).
        vec3 cached(vec3 end, vec3 dir)
        {
            return radianceFrom(giDecode(probeOrSky(end, dir)), giDecode(probeOrSky(end, -dir)));
        }
        // The room probes as a radiance cache at p towards dir (no sky fallback): used when an interior ray passes a cut-away hidden roof or wall and
        // misses all drawn geometry, so it receives indoor bounce instead of leaking bright outdoor sky into a cut-away room.
        vec3 cachedRoom(vec3 p, vec3 dir)
        {
            return radianceFrom(giDecode(giRoomIrradiance(p, dir, -dir).rgb), giDecode(giRoomIrradiance(p, -dir, dir).rgb));
        }
        // The plane of the triangle a query's committed hit is on, turned as its front (not normalised).
        #define HIT_PLANE(rq, record) hitPlane(record, rayQueryGetIntersectionPrimitiveIndexEXT(rq, true), mat3(rayQueryGetIntersectionWorldToObjectEXT(rq, true)))
        vec3 hitPlane(int record, int primitive, mat3 toObject)
        {
            Geometry g = geometries[record];
            uvec3 tri = Triangle(offsetBy(g.indices, uint(primitive) * 12u)).v;
            vec3 a = Position(offsetBy(g.vertices, tri.x * g.stride)).v;
            vec3 b = Position(offsetBy(g.vertices, tri.y * g.stride)).v;
            vec3 c = Position(offsetBy(g.vertices, tri.z * g.stride)).v;
            return cross(b - a, c - a) * toObject;
        }
        // How high over the surface at world (its normal n) a one-sided plane lies that the eye sees the surface through, its back to the eye (0: none
        // within OverlayReach). Such a plane is not drawn from there, but a ray from the surface meets its front at once.
        float overlayOver(vec3 world, vec3 n)
        {
            vec3 to = vEye.xyz - world;
            float d = length(to), rise = dot(to, n) / max(d, 1e-3);
            if (rise < 0.05) return 0.0;
            rayQueryEXT rq;
            rayQueryInitializeEXT(rq, uScene, gl_RayFlagsCullBackFacingTrianglesEXT, {{TracedSunShaders.GiMask}}, world - origin.xyz, 0.0, to / d,
                min(d, {{F(OverlayReach)}} / rise));
            TRACE(rq)
            return rayQueryGetIntersectionTypeEXT(rq, true) != gl_RayQueryCommittedIntersectionTriangleEXT ? 0.0 : rayQueryGetIntersectionTEXT(rq, true) * rise;
        }
        {{overlayDecl}}
        // One ray's light: a hit lit as a probe ray's, on either side (the underside of a tent's canvas is a surface: it is drawn one-sided and the probes where the ray
        // started moved from frame to frame, docs/render-gi.md "Radiance cache"); a miss, the probes at its end (or the room probes at start when an
        // interior ray passed floor-view-hidden geometry). Clamped per channel (KenshiNative's firefly clamp).
        // Rays pass what the floor view hides (GeometryRecord.Interior bit 1; up to 6 parts): outdoors, the ground where a hidden wall stands and the
        // foot of a wall under hidden eaves; indoors, the cut-away exterior shell overlapping drawn interior walls and hidden upper-floor beams so they
        // never cast ghost shadows or blacken wall cells.
        // under: how far along dir the ray may still be inside a smoothed rock (RockSmoothing), drawn under the flat triangles the rays see where its
        // relief sinks it: it passes the rock's own back face. Kept inside, every ray of the cell ended there and the rock had black patches.
        // over: how high over the start the ray passes a front turned away from the eye (overlayOver; 0: none), up the start's normal.
        vec3 rayLight(vec3 world, vec3 dir, float reach, bool open, float under, float over, vec3 up)
        {
            rayQueryEXT rq;
            vec3 start = world;
            vec3 end = start + dir * reach;
            for (int pass = 0; ; pass++)
            {
                rayQueryInitializeEXT(rq, uScene, gl_RayFlagsCullBackFacingTrianglesEXT, {{TracedSunShaders.GiMask}}, world - origin.xyz, 0.0, dir, reach);
                TRACE(rq)
                if (pass >= 6 || rayQueryGetIntersectionTypeEXT(rq, true) != gl_RayQueryCommittedIntersectionTriangleEXT) break;
                float through = rayQueryGetIntersectionTEXT(rq, true);
                int hidden = rayQueryGetIntersectionInstanceCustomIndexEXT(rq, true) + rayQueryGetIntersectionGeometryIndexEXT(rq, true);
                under -= through;
                bool leaves = under > 0.0 && geometries[hidden].kind == {{GeometryRecord.Terrain}}u && !rayQueryGetIntersectionFrontFaceEXT(rq, true);
                bool skipHidden = (geometries[hidden].interior & 2u) != 0u;
                bool overlaid = false;
                if (over > 0.0 && dot(world + dir * through - start, up) < over)
                    overlaid = dot(HIT_PLANE(rq, hidden), vEye.xyz - world - dir * through) < 0.0;
                if (!leaves && !skipHidden && !overlaid) break;
                world += dir * (through + 0.05);
                reach = max(reach - through - 0.05, 0.01);
            }
            bool missed = rayQueryGetIntersectionTypeEXT(rq, true) != gl_RayQueryCommittedIntersectionTriangleEXT;
            int record = missed ? 0 : rayQueryGetIntersectionInstanceCustomIndexEXT(rq, true) + rayQueryGetIntersectionGeometryIndexEXT(rq, true);
            if (missed || (geometries[record].interior & 2u) != 0u)
            {
                vec3 fallback = !open ? cachedRoom(start, dir) : cached(end, dir);
                return min(fallback, giDecode(vec3(cacheReach.y)));
            }
            float t = rayQueryGetIntersectionTEXT(rq, true);
            Geometry g = geometries[record];
            float env = lightDir.w;
        {{GiShaders.HitShadeAt("4.0", bounce: true, sunMap: sunMap)}}
            return min(giBounceLight(colour, sun, ambient, lamps), giDecode(vec3(cacheReach.y)));
        }

        // Subset k traced again, against what it held: tracks whether the cell is steady so settled cells can back off (cellDue).
        // Per-cell ring wipes are intentionally avoided here: wiping mask on individual cells as a moving shadow sweeps across a wall caused single
        // cells to jump 16 frames ahead of their neighbours as popping squares; global lamp/sun jumps clear all active cells in unison in Evict.
        void updateQuiet(vec3 before, vec3 now, vec3 mean, uint mask, inout uint quiet)
        {
            vec3 dPrev = abs(now - before);
            float m = max(mean.r, max(mean.g, mean.b));
            float bMax = max(before.r, max(before.g, before.b));
            float moved = max(dPrev.r, max(dPrev.g, dPrev.b));
            bool fast = vFrame.z <= vFrame.w || (vMoverCount.y & 2u) != 0u;
            bool steady = mask == (1u << RING) - 1u && moved <= {{F(GiCache.SteadyShare)}} * m + 0.005 * bMax && !fast;
            quiet = steady ? min(quiet + 1u, 15u) : 0u;
        }

        {{partialDecl}}
        // Ray i of subset k in cell c: a 32-ray Fibonacci lattice shifted by R2 over (k + 16 * spatialSub(c)), where spatialSub is a 4x4x4
        // bit-reversed cell index (lo 2x2x2 parity + 8 * hi 2x2x2 block). Neighbouring 2x2x2 and 4x4 cell blocks span disjoint stratified
        // directions (preventing both random white-noise clumping on thin rims and zero-shift ray starbursts on flat terrain).
        uint spatialSub(ivec3 c)
        {
            uint x = uint(c.x) & 3u, y = uint(c.y) & 3u, z = uint(c.z) & 3u;
            uint lo = (x & 1u) + (y & 1u) * 2u + (z & 1u) * 4u;
            uint hi = (x >> 1u) + (y >> 1u) * 2u + (z >> 1u) * 4u;
            return lo + hi * 8u;
        }
        vec2 rayPoint(uint i, uint k, uint sub)
        {
            vec2 lattice = vec2((float(i) + 0.5) / float({{GiCache.RaysPerCell}}), fract(float(i) * 0.6180339887));
            return fract(lattice + fract(vec2(0.7548776662, 0.5698402910) * float(k + sub * RING)));
        }

        void main()
        {
            {{cellSetup}}
            Cell cell = cells[slot];
            uint mask = stateMask(cell.normal.w), quiet = stateQuiet(cell.normal.w);
            // The cells listed are due (cellDue), each with the subset after the last it traced: its ring fills in order however long it waits between turns.
            // A new (or just changed) cell traces its first subsets at once; when zooming out or turning fast brings thousands of new cells in at once,
            // 2 a frame (reaching FirstSubsets in 2 frames).
            int initSubsets = {{activeExpr}} > 8192u ? 2 : {{GiCache.FirstSubsets}};
            bool warming = bitCount(mask) < {{GiCache.FirstSubsets}};
            int subsets = warming ? initSubsets : 1;

            uvec4 a = sums[slot * 2u], b = sums[slot * 2u + 1u];
            int level = cell.coord.w & 255, axis = (cell.coord.w >> 8) & 255;
            float s = cellSize(level), count = max(float(a.w), 1.0);
            // The surface point and normal: this frame's mean of the cell's texels, averaged over up to 64 frames.
            vec3 framePoint = (vec3(cell.coord.xyz) + vec3(a.xyz) / (4095.0 * count)) * s, frameMean = framePoint;
            vec3 frameNormal = vec3(b.xyz) / (4095.0 * count) * 2.0 - 1.0;
            // Along the cell's axis, the texel farthest out, not the mean: a cell holds every surface facing its axis (two treads of a stair, a ledge over a
            // floor), and their mean lies between them, under the upper one or inside what joins them, where every ray ends at once and the cell is black.
            // Restrict this single-axis pull to surfaces aligned with that cardinal axis: on a curved or diagonal wall, replacing one coordinate alone
            // shifts framePoint off the curved surface and into solid wall geometry (double-sided self-hits) or off the gather tangent plane.
            if (b.w > 0u)
            {
                int along = axis % 6;
                int comp = along >> 1;
                float nLen2 = dot(frameNormal, frameNormal);
                float axisAlign = nLen2 > 1e-8 ? abs(frameNormal[comp]) * inversesqrt(nLen2) : 1.0;
                float snap = smoothstep(0.85, 0.97, axisAlign);
                float outer = float(b.w - 1u) / 4095.0;
                float snapped = (float(cell.coord[comp]) + ((along & 1) == 0 ? outer : 1.0 - outer)) * s;
                framePoint[comp] = mix(framePoint[comp], snapped, snap);
            }
            float kept = float((cell.coord.w >> 16) & 127);
            vec3 fnUnit = dot(frameNormal, frameNormal) > 1e-8 ? normalize(frameNormal) : axisDirection(axis);
            vec3 oldUnit = dot(cell.normal.xyz, cell.normal.xyz) > 1e-8 ? normalize(cell.normal.xyz) : fnUnit;
            float pointShift = kept > 0.0 ? distance(framePoint, cell.point) : 0.0;
            float normalDot = dot(fnUnit, oldUnit);
            bool touchingMover = vMoverCount.x > 0u && moverTouch(framePoint, s);
            // Moving surfaces (cells touching a mover) snap immediately to this frame's surface point and normal instead of lagging behind a
            // 64-frame average (which left origins inside moved solid geometry); static cells keep smooth 64-frame averaging so sub-pixel jitter on
            // rocks and ruin corners never resets quiet backoff or re-triggers 4-subset warming.
            bool snapGeom = touchingMover;
            bool resetGeom = touchingMover && kept > 0.0 && (pointShift > 0.65 * s || normalDot < 0.70);
            if (resetGeom)
            {
                mask = 0u;
                quiet = 0u;
                warming = true;
                subsets = initSubsets;
            }
            else if (touchingMover && !warming)
            {
                subsets = 2;
            }
            // Once a cell has averaged 32+ frames and this frame's surface point is within 5 % of a cell of the stored one, freeze sub-cell DLSS
            // jitter drift so rays keep leaving from the exact same origin on a settled camera; a moving surface (door, rotor) still pulls point.
            bool settledPoint = !snapGeom && kept >= 32.0 && distance(framePoint, cell.point) < 0.05 * s;
            float w = snapGeom ? 1.0 : settledPoint ? 0.0 : 1.0 / min(kept + 1.0, 64.0);
            vec3 point = kept > 0.0 && !snapGeom ? mix(cell.point, framePoint, w) : framePoint;
            vec3 normalSum = kept > 0.0 && !snapGeom ? mix(cell.normal.xyz, frameNormal, w) : frameNormal;
            if (snapGeom) kept = 0.0;
            vec3 n = dot(normalSum, normalSum) > 1e-8 ? normalize(normalSum) : axisDirection(axis);
            // Along the normal the point is the farthest texel's average, but never behind this frame's mean (with a small jitter deadband): a
            // surface that moves out (a door, a rotor's blade) leaves the average behind it, inside what moved, where every ray ends at once.
            point += n * max(dot(n, frameMean - point) - (settledPoint ? 0.01 * s : 0.0), 0.0);
            // Off the surface by what the depth's precision and the traced geometry's difference from the drawn one call for, plus sagitta lift on
            // curved surfaces (zero on flat faces where length(frameNormal) == 1) so convex cells do not start rays inside their own solid mesh.
            float curveLift = 0.35 * s * sqrt(max(1.0 - dot(frameNormal, frameNormal), 0.0));
            vec3 world = point + n * (0.05 + distance(point, vEye.xyz) * 0.002 + curveLift);
            // The plane may be tilted: twice its height here, and a margin.
        {{overlayCompute}}
            // Synchronise the subset index to the global frame phase (vFrame.x & 15) while stratifying ray directions across 4x4x4 neighbouring
            // cells (spatialSub); odd turn periods still visit all 16 subsets since gcd(odd, 16) == 1.
            uint phase = vFrame.x & (RING - 1u);
            uint sub = spatialSub(cell.coord.xyz);
            uint warmSkip = (warming && initSubsets == 2 && mask != 0u) ? 2u : 0u;
            for (int j = 0; j < subsets; j++)
            {
                uint k = j == 0 ? phase : ((phase + RING - uint(j) - warmSkip) & (RING - 1u));
                vec3 dir = cosineDirection(n, rayPoint(i, k, sub));
        {{reduceLoop}}
            }
            if (i != 0u) return;
            vec3 total = vec3(0.0);
            for (uint k = 0u; k < RING; k++)
                if ((mask & (1u << k)) != 0u) total += unpackLight(ring[slot * RING + k]);
            float valid = max(float(bitCount(mask)), 1.0);
            vec3 meanLight = total / valid;
            if (any(isnan(meanLight)) || any(isinf(meanLight))) meanLight = vec3(0.0);
            // Smooth updates in linear light to damp Monte Carlo variance: brand-new or jump-cleared cells (cell.light.a == 0) snap immediately,
            // local resets damp raw 128-ray noise (0.70), global lighting jumps react quickly (0.75), mover-touching cells trace 2 subsets/frame
            // with 0.30 EMA, and static cells tracing every frame near a mover use 0.20 EMA to eliminate single-frame corner/crevice shimmer.
            if (cell.light.a > 0.0 && !(any(isnan(cell.light.rgb)) || any(isinf(cell.light.rgb))))
            {
                bool nearMover = !touchingMover && vMoverCount.x > 0u && moverNear(point, s);
                float ema = warming ? 0.70 : vFrame.z <= vFrame.w ? 0.75 : touchingMover ? 0.30 : nearMover ? 0.20 : 0.40;
                meanLight = mix(giDecode(cell.light.rgb), meanLight, ema);
            }
            if (any(isnan(meanLight)) || any(isinf(meanLight))) meanLight = vec3(0.0);
            cells[slot].light = vec4(giEncode(max(meanLight, vec3(0.0))), valid / float(RING));
            cells[slot].point = point;
            cells[slot].coord.w = level | (axis << 8) | (int(min(kept + 1.0, 64.0)) << 16);
            cells[slot].normal = vec4(normalSum, cellState(mask, quiet, (phase + 1u) & (RING - 1u)));
            sums[slot * 2u] = uvec4(0u);
            sums[slot * 2u + 1u] = uvec4(0u);
        }
        """;
    }

    /// <summary>
    /// The trace for the frame's options (<see cref="GiShaders.Relocating"/>, <see cref="GiShaders.Clouded"/>).
    /// </summary>
    public static string Trace(bool relocate, bool clouds) => Trace(relocate, clouds, subgroup32: false, sunMap: false);

    /// <summary>
    /// The trace for the frame's options, using a 32-wide subgroup with zero shared memory when <paramref name="subgroup32"/> is set, and
    /// sampling <c>uShadowSunMap</c> instead of tracing secondary sun rays when <paramref name="sunMap"/> is set.
    /// </summary>
    internal static string Trace(bool relocate, bool clouds, bool subgroup32, bool sunMap = false)
    {
        string trace = BuildTraceSource(subgroup32, sunMap) + BuildTraceBody(subgroup32, sunMap);

        if (clouds) trace = GiShaders.Clouded(trace.Replace("vec4 cloudSlots[3];", "", StringComparison.Ordinal));

        return relocate ? GiShaders.Relocating(trace) : trace;
    }

    /// <summary>
    /// World-space coplanar cell filter run between <see cref="Trace"/> and <see cref="Gather"/> via indirect dispatch over only cells touched this
    /// frame (<c>touched</c> / <c>control[5]</c>): blends each cell with its four cardinal coplanar same-level, same-axis neighbours and packs the
    /// result into <c>cells[slot].smoothRgb</c> (leaving <c>cells[slot].light</c> untouched so temporal EMA never diffuses recursively, and keeping
    /// <see cref="Gather"/> on a single 64-byte cache line per cell with zero separate smoothed buffer).
    /// </summary>
    public static readonly string Smooth = "#version 460\nlayout(local_size_x = 64) in;\n" + CellStruct + """
        layout(set = 0, binding = 0, std430) readonly buffer Keys { uint keys[]; };
        layout(set = 0, binding = 1, std430) readonly buffer Control { uint control[]; };
        layout(set = 0, binding = 2, std430) buffer Cells { Cell cells[]; };
        layout(set = 0, binding = 4, std430) readonly buffer Touched { uint touched[]; };
        """ + ViewBlock + Hashes + """
        uint cacheFind(ivec3 c, int level, int axis)
        {
            uint base = cacheBase(c, level, axis), check = cacheCheck(c, level, axis);
            for (uint k = 0u; k < WAYS; k++)
                if (keys[base + k] == check) return base + k;
            return NONE;
        }

        void main()
        {
            uint idx = gl_GlobalInvocationID.x;
            if (idx >= control[5]) return;
            uint slot = touched[idx];
            if (slot >= CAPACITY || keys[slot] == 0u) return;
            vec4 selfLight = cells[slot].light;
            if (selfLight.a <= 0.0 || any(isnan(selfLight.rgb)) || any(isinf(selfLight.rgb))) { cells[slot].smoothRgb = 0u; return; }

            ivec4 selfCoord = cells[slot].coord;
            ivec3 coord = selfCoord.xyz;
            int level = selfCoord.w & 255, axis = (selfCoord.w >> 8) & 255;
            int normalAxis = (axis % 6) >> 1;
            float s = cellSize(level);
            vec3 p0 = cells[slot].point;
            vec3 selfNormal = cells[slot].normal.xyz;
            vec3 n0 = dot(selfNormal, selfNormal) > 1e-8 ? normalize(selfNormal) : axisDirection(axis);
            ivec3 duVec = normalAxis == 0 ? ivec3(0, 1, 0) : ivec3(1, 0, 0);
            ivec3 dvVec = normalAxis == 2 ? ivec3(0, 1, 0) : ivec3(0, 0, 1);

            float selfW = max(sliverWeight(p0, coord, s, normalAxis), 0.15);
            vec3 sum = selfLight.rgb * selfW;
            float wSum = selfW;
            float invPlane = 1.44269504 / (0.25 * s);
            for (int k = 0; k < 4; k++)
            {
                ivec3 stepVec = (k & 2) == 0 ? duVec : dvVec;
                ivec3 nc = coord + ((k & 1) == 0 ? stepVec : -stepVec);
                uint nSlot = cacheFind(nc, level, axis);
                if (nSlot == NONE) continue;
                vec4 nl = cells[nSlot].light;
                if (nl.a <= 0.0 || any(isnan(nl.rgb)) || any(isinf(nl.rgb))) continue;
                vec3 np = cells[nSlot].point, nm = cells[nSlot].normal.xyz;
                float plane = abs(dot(n0, np - p0));
                if (plane > 0.35 * s) continue;
                float nd = dot(nm, nm) > 1e-8 ? dot(n0, normalize(nm)) : 0.0;
                if (nd < 0.88) continue;
                float w = 0.85 * exp2(-plane * invPlane) * (nd * nd) * sliverWeight(np, nc, s, normalAxis) * min(nl.a * 8.0, 1.0);
                sum += nl.rgb * w;
                wSum += w;
            }
            cells[slot].smoothRgb = packLight(sum / wSum);
        }
        """;

    /// <summary>
    /// Per low texel: the light of the cells round it, as the resolve takes it (rgb the light, a how much). Per level and axis it belongs to, the
    /// eight cells whose centres surround it, each weighted by its trilinear weight, its surface point's distance from the texel's tangent plane
    /// (half a cell: no light across a step or onto a parallel surface), its normal's agreement and how many of its ring's subsets it has; a: the
    /// subsets held (full from <see cref="GiCache.FirstSubsets"/>) times how much of the found cells' trilinear weight those weights keep (full from
    /// <see cref="GiCache.MatchFloor"/>), fading out over the last quarter of the cache's range.
    /// </summary>
    public static readonly string Gather = "#version 460\nlayout(local_size_x = 8, local_size_y = 8) in;\n" + CellStruct + """
        layout(set = 0, binding = 0) uniform usampler2D uSurfaceTarget;
        layout(set = 0, binding = 1) uniform sampler2D uNearDepth;
        layout(set = 0, binding = 2, std430) readonly buffer Keys { uint keys[]; };
        layout(set = 0, binding = 5, std430) readonly buffer Cells { Cell cells[]; };
        layout(set = 0, binding = 6, rgba16f) uniform writeonly image2D uOut;
        layout(set = 0, binding = 10, r32ui) uniform readonly uimage2D uTexelCache;
        """ + ViewBlock + Hashes + Surface + $$"""
        uint cacheFind(ivec3 c, int level, int axis)
        {
            uint base = cacheBase(c, level, axis), check = cacheCheck(c, level, axis);
            for (uint k = 0u; k < WAYS; k++)
                if (keys[base + k] == check) return base + k;
            return NONE;
        }
        // One level and axis, its share of the texel: adds its light (weighted by confidence) and its confidence.
        void gatherCells(vec3 p, vec3 n, int level, int axis, float share, inout vec3 light, inout float sure, inout float match)
        {
            float s = cellSize(level);
            vec3 g = p / s - 0.5;
            ivec3 i0 = ivec3(floor(g));
            vec3 f = g - vec3(i0);
            vec3 sum = vec3(0.0);
            float reach = 0.0, total = 0.0, totalMatch = 0.0, found = 0.0;
            int normalAxis = (axis % 6) >> 1;
            float invHalfS = 1.44269504 / (0.5 * s);
            for (int k = 0; k < 8; k++)
            {
                ivec3 o = ivec3(k & 1, (k >> 1) & 1, k >> 2);
                vec3 t = mix(1.0 - f, f, vec3(o));
                float trilin = t.x * t.y * t.z;
                if (trilin < 1e-4) continue;
                ivec3 cCoord = i0 + o;
                uint slot = cacheFind(cCoord, level, axis);
                if (slot == NONE) continue;
                Cell cell = cells[slot];
                if (cell.light.a <= 0.0) continue;
                vec3 rgb = cell.smoothRgb != 0u ? unpackLight(cell.smoothRgb) : cell.light.rgb;
                if (any(isnan(rgb)) || any(isinf(rgb))) continue;
                vec3 q = cell.point, m = cell.normal.xyz;
                float facing = dot(m, m) > 1e-8 ? max(dot(n, normalize(m)), 0.0) : 0.0, f2 = facing * facing, f4 = f2 * f2;
                float baseW = trilin * exp2(-abs(dot(n, q - p)) * invHalfS) * f4;
                // A wall or floor ending just past a world cell boundary leaves a thin sliver cell whose mean point sits right on the
                // perpendicular seam and is only hit intermittently across low-res texels. Down-weight tangential sliver cells against full
                // coplanar neighbours while keeping totalMatch intact so standalone thin poles never drop confidence or leak coarse probes.
                float w = baseW * sliverWeight(q, cCoord, s, normalAxis);
                // Reach full cell confidence at 2 subsets (64 coherent rays) so freshly reset/uncovered cells under large >8192 dispatches never
                // drop below alpha 1.0 (leaking coarse probes through walls for 1 frame) and are never overpowered 4x-8x by stale 16-subset neighbours.
                float c = min(cell.light.a * {{F((float)GiCache.Ring / 2f)}}, 1.0);
                sum += rgb * (w * c);
                reach += trilin;
                total += w;
                totalMatch += baseW;
                found += w * c;
            }
            if (found <= 1e-6) return;
            light += sum * (share / total);
            sure += found * (share / total);
            // Cells found only on another plane or facing away (their weights next to nothing against their trilinear ones) leave the texel to the probes.
            match += share * clamp(totalMatch / (reach * {{F(GiCache.MatchFloor)}}), 0.0, 1.0);
        }

        // A texel's point p along n, weight of its light: its level and the next coarser one, its axis and the second nearest.
        void gatherTexel(vec3 p, vec3 n, bool interior, float weight, inout vec3 light, inout float sure, inout float match)
        {
            float up, share;
            int second, level = cellLevel(distance(p, vEye.xyz), up);
            int axis = cellAxis(n, interior, second, share);
            for (int l = 0; l < 2; l++)
            {
                float w = weight * (l == 0 ? 1.0 - up : up);
                if (w <= 0.0) continue;
                gatherCells(p, n, level + l, axis, w * (1.0 - share), light, sure, match);
                if (share > 0.0) gatherCells(p, n, level + l, second, w * share, light, sure, match);
            }
        }

        void main()
        {
            ivec2 low = ivec2(gl_GlobalInvocationID.xy);
            if (any(greaterThanEqual(low, ivec2(vSize.xy)))) return;
            uint packed = imageLoad(uTexelCache, low).r;
            if (packed == 0u)
            {
                imageStore(uOut, low, vec4(0.0));
                return;
            }
            vec3 p, n, pFace, nFace;
            bool interior, fillet;
            float faceShare;
            if ((packed & 16u) != 0u)
            {
                int pickedK;
                if (!texelSurface(low, p, n, interior, fillet, pFace, nFace, faceShare, pickedK))
                {
                    imageStore(uOut, low, vec4(0.0));
                    return;
                }
            }
            else
            {
                int div = int(vEye.w);
                int k = int((packed >> 1) & 3u);
                ivec2 px = min(low * div + ivec2(k & 1, k >> 1) * (div - 1), ivec2(vSize.zw) - 1);
                float z = depthAt(px);
                if (z <= 0.0)
                {
                    imageStore(uOut, low, vec4(0.0));
                    return;
                }
                vec2 oct = vec2(float((packed >> 5) & 8191u), float((packed >> 18) & 8191u)) / 8191.0 * 2.0 - 1.0;
                n = giOctDir(oct);
                p = positionAt(px, z) + n * 0.02;
                interior = (packed & 8u) != 0u;
                fillet = false;
                pFace = nFace = vec3(0.0);
                faceShare = 0.0;
            }
            float d = distance(p, vEye.xyz);
            float fade = 1.0 - smoothstep(0.75 * vCells.z, vCells.z, d);
            vec4 result = vec4(0.0);
            if (!fillet)
            {
                vec3 light = vec3(0.0);
                float sure = 0.0, match = 0.0;
                gatherTexel(p, n, interior, 1.0, light, sure, match);
                if (sure > 1e-6)
                    result = vec4(light / sure, fade * match * clamp(sure, 0.0, 1.0));
            }
            else
            {
                // Gather ground and face cells separately so warming differences never skew the mix, and let whichever side has local cache
                // coverage carry the other's missing confidence instead of dropping alpha and leaking coarse probes onto the blend band.
                vec3 gLight = vec3(0.0), fLight = vec3(0.0);
                float gSure = 0.0, gMatch = 0.0, fSure = 0.0, fMatch = 0.0;
                if (faceShare < 0.98) gatherTexel(p, n, interior, 1.0, gLight, gSure, gMatch);
                float gConf = gSure > 1e-6 ? gMatch * clamp(gSure, 0.0, 1.0) : 0.0;
                if (faceShare > 0.02 || gConf < 0.99) gatherTexel(pFace, nFace, interior, 1.0, fLight, fSure, fMatch);
                float fConf = fSure > 1e-6 ? fMatch * clamp(fSure, 0.0, 1.0) : 0.0;
                vec3 gRgb = gSure > 1e-6 ? gLight / gSure : vec3(0.0);
                vec3 fRgb = fSure > 1e-6 ? fLight / fSure : vec3(0.0);
                float wG = (1.0 - faceShare) * gConf + faceShare * (1.0 - fConf) * gConf;
                float wF = faceShare * fConf + (1.0 - faceShare) * (1.0 - gConf) * fConf;
                float wTot = wG + wF;
                if (wTot > 1e-6)
                    result = vec4((gRgb * wG + fRgb * wF) / wTot, fade * clamp(wTot, 0.0, 1.0));
            }
            if (any(isnan(result)) || any(isinf(result))) result = vec4(0.0);
            result = vec4(clamp(result.rgb, vec3(0.0), vec3(65000.0)), clamp(result.a, 0.0, 1.0));
            imageStore(uOut, low, result);
        }
        """;
}
