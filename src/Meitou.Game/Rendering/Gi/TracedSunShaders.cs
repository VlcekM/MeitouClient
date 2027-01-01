using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Sky;
using System.Globalization;

namespace Meitou.Game.Rendering.Gi;

/// <summary>
/// The traced sun's shaders (docs/render-shadows.md "Traced sun"). Port of KenshiNative's traced sun shadows (<c>knSunShadowRay</c>,
/// <c>kn_grass_card.hlsl</c>), which starts from a G-buffer and knows each pixel's triangle; here the scene is forward and the receiver is known by
/// its depth and the surface target, so what KenshiNative skips by name is skipped by distance along the ray.
/// </summary>
static class TracedSunShaders
{
    /// <summary>
    /// Instance mask: the fine terrain grid. The masks: <see cref="GiMask"/> is what the probes see, so <see cref="SmallFoliage"/>,
    /// <see cref="Grass"/> and <see cref="Characters"/> are the casters' alone: the lamps' shadow rays see everything (<see cref="LampMask"/>).
    /// </summary>
    public const byte TerrainFine = 0x01;

    /// <summary>
    /// Instance mask: the objects.
    /// </summary>
    public const byte Objects = 0x02;

    /// <summary>
    /// Instance mask: the foliage the probes see.
    /// </summary>
    public const byte Foliage = 0x04;

    /// <summary>
    /// Instance mask: the coarse terrain grid.
    /// </summary>
    public const byte TerrainCoarse = 0x08;

    /// <summary>
    /// Instance mask: the small foliage, the casters' alone.
    /// </summary>
    public const byte SmallFoliage = 0x10;

    /// <summary>
    /// Instance mask: the grass (<see cref="TracedGrass"/>), the casters' alone.
    /// </summary>
    public const byte Grass = 0x20;

    /// <summary>
    /// Instance mask: the characters (<see cref="TracedCharacters"/>), the casters' alone.
    /// </summary>
    public const byte Characters = 0x40;

    /// <summary>
    /// Instance mask: an object that has moved in the last second.
    /// </summary>
    public const byte Moving = 0x80;

    /// <summary>
    /// What the probes see.
    /// </summary>
    public const byte GiMask = TerrainFine | Objects | Foliage | TerrainCoarse | Moving;

    /// <summary>
    /// What the lamps' shadow rays see: everything.
    /// </summary>
    public const byte LampMask = GiMask | SmallFoliage | Grass | Characters;

    /// <summary>
    /// What the per-pixel lamp rays see beside the tiles: what moves (characters, and an object that has moved in the last second,
    /// <see cref="Moving"/>).
    /// </summary>
    public const byte LampMovers = Characters | Moving;

    /// <summary>
    /// Whether a point is walled in: at least seven of eight level rays of 300 units from 2 units over it meet an object (shown or hidden). A face of
    /// a viewed building's shell that is turned up is the street's (a plinth, a ledge, the top of a cut wall) unless it lies inside the walls (a
    /// skirting, a step, a dais), where the room's roof shades it.
    /// </summary>
    public const string Enclosed = """
        bool enclosed(vec3 o)
        {
            rayQueryEXT q;
            // The top of a wall the view cuts has the hidden wall standing on it: no room's, though its level rays start inside that wall and meet it.
            rayQueryInitializeEXT(q, uScene, gl_RayFlagsOpaqueEXT | gl_RayFlagsTerminateOnFirstHitEXT, 2u, o, 0.02, vec3(0.0, 1.0, 0.0), 8.0);
            while (rayQueryProceedEXT(q)) { }
            if (rayQueryGetIntersectionTypeEXT(q, true) != gl_RayQueryCommittedIntersectionNoneEXT) return false;
            // Seven hits decide the enclosure. In an open street the second miss usually settles it much sooner.
            int misses = 0;
            for (int k = 0; k < 8; k++)
            {
                float a = 0.3927 + 0.7853982 * float(k);
                rayQueryInitializeEXT(q, uScene, gl_RayFlagsOpaqueEXT | gl_RayFlagsTerminateOnFirstHitEXT, 2u, o + vec3(0.0, 2.0, 0.0), 0.5, vec3(cos(a), 0.0, sin(a)), 300.0);
                while (rayQueryProceedEXT(q)) { }
                if (rayQueryGetIntersectionTypeEXT(q, true) == gl_RayQueryCommittedIntersectionNoneEXT) misses++;
                if (misses == 2) return false;
                if (k == 6 && misses == 0) return true;
            }
            return true;
        }

        """;

    /// <summary>
    /// What a lamp's cached tile holds (LampTiles): what stands still and does not follow the eye.
    /// </summary>
    public const byte LampTileObjects = Objects | Foliage | SmallFoliage;

    /// <summary>
    /// The ground of a lamp's cached tile, apart as it takes its own ray.
    /// </summary>
    public const byte LampTileGround = TerrainFine | TerrainCoarse;

    /// <summary>
    /// What the surfaces' sun rays see besides the terrain and the grass.
    /// </summary>
    const byte Solids = Objects | Foliage | SmallFoliage | Characters | Moving;


    /// <summary>
    /// What the visibility volume's rays see besides the terrain (<see cref="TracedSunVolume"/>): every solid the surfaces' rays see; no grass (a ray
    /// from the air).
    /// </summary>
    public const byte VolumeSolids = Solids;

    /// <summary>
    /// What of <see cref="VolumeSolids"/> stands still, which the sun map keeps from frame to frame (<see cref="TracedSunCache"/>).
    /// </summary>
    public const byte VolumeStill = Objects | Foliage | SmallFoliage;

    /// <summary>
    /// What of <see cref="VolumeSolids"/> moves, which the sun map traces every frame.
    /// </summary>
    public const byte VolumeMovers = Characters | Moving;

    /// <summary>
    /// The fine terrain grid (smooth, 8 apart: <see cref="GiScene"/>) is asked from a point this many units above the surface, plus a share of the
    /// distance (<see cref="FineTerrainLiftPerUnit"/>), along the whole ray: the grid is not the drawn ground (its displacement, the curved outline),
    /// so a ray from the ground itself would hit its own facets, while the 24-unit blind range it had let the ground at a cliff's foot see the sun
    /// through the cliff.
    /// </summary>
    const float FineTerrainLift = 3;

    /// <summary>
    /// The fine terrain grid's lift per unit of distance from the eye. At 0.002 (11 units at 4000) a far hill's or rock's shadow came loose from its
    /// foot: the lifted rays saw over the ridge that cast it, and the shadow broke into pieces with lit gaps.
    /// </summary>
    const float FineTerrainLiftPerUnit = 0.0005f;

    /// <summary>
    /// The coarse terrain grid's quads a side and their spacing (the grid is 40960 units across; the fine one, <see cref="FineTerrainCells"/> quads 8 apart, covers
    /// 4096 round the eye). At 160 apart (256 quads) it held no ridge or dune smaller than its blind range, so past the fine grid the hills lost the shadows the
    /// cascades gave them; at 40 apart, asked from 80, the heightmap's slope stood in front of the cliffs' rocks and shadowed their faces in wedges
    /// (docs/render-shadows.md "Traced sun").
    /// </summary>
    internal const int CoarseTerrainCells = 512;

    /// <summary>
    /// The fine terrain grid's quads a side, 8 apart (8192 across, 4096 round the eye). With 512 (2048 round the eye) a hill 3000 units off cast
    /// its shadow from the coarse grid's 80-unit facets, a triangle with straight edges where the drawn hill is round.
    /// </summary>
    internal const int FineTerrainCells = 1024;

    /// <summary>
    /// The coarse terrain grid's spacing (see <see cref="CoarseTerrainCells"/>).
    /// </summary>
    internal const float CoarseTerrainSpacing = 80;

    /// <summary>
    /// The middle terrain grid's quads a side and their spacing (24576 across, at least 10240 round the eye): past the fine grid, over the streamed
    /// heights (18 apart) and the world grid's (144 apart) beyond them, taken straight between the samples as the far ground is drawn; the coarse
    /// grid is sunk under it (<see cref="TerrainTiles"/>' hole). Under the coarse mask (no mask bit is free). The coarse grid, asked from one of its
    /// quads on, missed a far hill's shadow on its own foot that the ground itself casts (docs/render-shadows.md "Traced sun").
    /// </summary>
    internal const int MidTerrainCells = 768;

    /// <summary>
    /// The middle terrain grid's spacing (see <see cref="MidTerrainCells"/>).
    /// </summary>
    internal const float MidTerrainSpacing = 32;

    /// <summary>
    /// A vertex of a grid inside a finer grid's square takes this height: its triangles lie far under the ground, where no ray from it goes.
    /// </summary>
    internal const float SunkTerrainHeight = -20000;

    /// <summary>
    /// The coarse terrain grid is asked from this far along the ray (two of its quads: its facets' error from the fine grid).
    /// </summary>
    internal const float CoarseTerrainBlind = 2 * CoarseTerrainSpacing;

    /// <summary>
    /// World units: the most the drawn ground's relief displaces it from the heightmap (GroundRelief's max depth at the deepest setting), what
    /// <c>terrainOrigin</c> takes back.
    /// </summary>
    const float ReliefAmplitude = 12;

    /// <summary>
    /// On a character (docs/render-shadows.md "Traced sun"): how far a ray from under a turned facet may go before the back of a face blocks it (a
    /// body's thickness).
    /// </summary>
    const float BodyChord = 0.8f;

    /// <summary>
    /// On a character: a shadow edge's least half width (world units; skin spreads light some millimetres).
    /// </summary>
    const float BodyPenumbra = 0.025f;

    /// <summary>
    /// A grass card read as coverage (<see cref="GrassTransmission"/>): the finest and the coarsest level of its sprite the ray's footprint is
    /// read at (KenshiNative's footprint rule: 0.5 to 5).
    /// </summary>
    const float GrassCoverageFinest = 0.5f, GrassCoverageCoarsest = 5;

    /// <summary>
    /// Levels a grass card's coverage is read coarser than the footprint spans: the swaying blades blur it (KenshiNative <c>KN_GRASS_SOFT_MIPS</c>).
    /// </summary>
    const float GrassCoverageLevels = 1;

    /// <summary>
    /// Less light than this left after the grass cards' coverage, and the card that took it blocks the ray (KenshiNative
    /// <c>KN_ALPHA_TRANSMIT_FLOOR</c>).
    /// </summary>
    const float GrassTransmitFloor = 0.05f;

    /// <summary>
    /// On a character: what a ray from a facet facing the sun skips, past the creases between facets.
    /// </summary>
    const float BodyContact = 0.03f;

    /// <summary>
    /// A shadow ray's cut-out test at a candidate: kept where the map the draw cuts with reaches its threshold (an object part's own pair for the
    /// casters, else the probes'). A grass card's coordinates are its corners' order; a character's map channel is in its record's <c>diffuse</c>
    /// (the probes never see characters). Needs <c>geometries</c>, the bindless table, <c>TexCoord</c>, <c>Triangle</c> and <c>offsetBy</c>.
    /// </summary>
    internal static readonly string CasterCutout = $$"""
        // A grass card's vertices are its four corners in order, u the first bit, v the second (TracedGrass).
        vec2 cardCorner(uint vertex) { return vec2(vertex & 1u, (vertex >> 1u) & 1u); }
        vec2 casterUv(Geometry g, uvec3 tri, vec2 bary)
        {
            vec2 ua, ub, uc;
            if (g.kind == {{GeometryRecord.Grass}}u)
            {
                ua = cardCorner(tri.x);
                ub = cardCorner(tri.y);
                uc = cardCorner(tri.z);
            }
            else
            {
                ua = TexCoord(offsetBy(g.vertices, tri.x * g.stride + {{GpuVertex.UvOffset}}u)).v;
                ub = TexCoord(offsetBy(g.vertices, tri.y * g.stride + {{GpuVertex.UvOffset}}u)).v;
                uc = TexCoord(offsetBy(g.vertices, tri.z * g.stride + {{GpuVertex.UvOffset}}u)).v;
            }
            return ua * (1.0 - bary.x - bary.y) + ub * bary.x + uc * bary.y;
        }
        bool casterKept(int record, int primitive, vec2 bary, float lod)
        {
            Geometry g = geometries[record];
            uint map = g.sunMap != 0u ? g.sunMap : g.alphaMap;
            float cut = g.sunMap != 0u ? g.sunCut : g.alphaThreshold;
            if (cut <= 0.0 || map == 0u) return true;
            uvec3 tri = Triangle(offsetBy(g.indices, uint(primitive) * 12u)).v;
            // What a character wears (its record's tint 204 in red, CharacterRenderer.AddRayPart) casts as cloth: the cut-out read coarsely, kept from a quarter of
            // it on. Hole by hole a hood's weave let single rays through, a stipple of sun on the face under it; a real opening still lets the light pass.
            bool worn = g.kind == {{GeometryRecord.Character}}u && (g.charTint & 255u) == 204u;
            vec4 texel = textureLod(textures2D[nonuniformEXT(map)], casterUv(g, tri, bary), worn ? max(lod, 4.0) : lod);
            return (g.kind == {{GeometryRecord.Character}}u ? texel[g.diffuse & 3u] : texel.a) >= (worn ? 0.25 * cut : cut);
        }
        """;

    /// <summary>
    /// How much of a ray's footprint a cut-out caster covers, for the rays that take a share of the light instead of all or nothing. Needs
    /// <see cref="CasterCutout"/>, the vertex buffers and ray queries.
    /// </summary>
    internal static readonly string CasterCoverage = $$"""
        // The level of a map (size: its texels) at which one texel is as wide as a footprint of width on a triangle.
        float footprintLevel(vec3 a, vec3 b, vec3 c, vec2 ua, vec2 ub, vec2 uc, vec2 size, float width)
        {
            float area = length(cross(b - a, c - a));
            vec2 du = (ub - ua) * size, dv = (uc - ua) * size;
            float perUnit = area > 1e-12 ? sqrt(abs(du.x * dv.y - du.y * dv.x) / area) : 0.0;
            return log2(max(width * perUnit, 1.0));
        }
        // What of a footprint width wide (world units) the caster covers where the ray meets it: its map read at the level that footprint spans. A map
        // read at one fixed level answered yes or no for gaps narrower than a pixel, which flipped with the frame's jitter and the wind (**Observed**,
        // scrub by a torch). A grass sprite with a plain alpha (its record's diffuse) is its coverage itself; any other map's levels keep the share of
        // texels past the cut, so its coverage is a ramp round the cut. What a character wears keeps the cut (casterKept).
        // scale: the instance's, its vertices being its own.
        float casterShare(int record, int primitive, vec2 bary, float scale, float width, float fixedLevel)
        {
            Geometry g = geometries[record];
            uint map = g.sunMap != 0u ? g.sunMap : g.alphaMap;
            float cut = g.sunMap != 0u ? g.sunCut : g.alphaThreshold;
            if (cut <= 0.0 || map == 0u) return 1.0;
            if (g.kind == {{GeometryRecord.Character}}u) return casterKept(record, primitive, bary, fixedLevel) ? 1.0 : 0.0;

            bool plain = g.kind == {{GeometryRecord.Grass}}u && g.diffuse != 0u;
            if (plain) map = g.diffuse;
            uvec3 tri = Triangle(offsetBy(g.indices, uint(primitive) * 12u)).v;
            vec3 a = Position(offsetBy(g.vertices, tri.x * g.stride)).v;
            vec3 b = Position(offsetBy(g.vertices, tri.y * g.stride)).v;
            vec3 c = Position(offsetBy(g.vertices, tri.z * g.stride)).v;
            vec2 ua = casterUv(g, tri, vec2(0.0)), ub = casterUv(g, tri, vec2(1.0, 0.0)), uc = casterUv(g, tri, vec2(0.0, 1.0));
            float level = footprintLevel(a, b, c, ua, ub, uc, vec2(textureSize(textures2D[nonuniformEXT(map)], 0)), width / max(scale, 1e-4));
            level = plain ? clamp(level, {{F(GrassCoverageFinest)}}, {{F(GrassCoverageCoarsest)}}) + {{F(GrassCoverageLevels)}} : min(level, {{F(GrassCoverageCoarsest)}});

            vec2 uv = ua * (1.0 - bary.x - bary.y) + ub * bary.x + uc * bary.y;
            float alpha = textureLod(textures2D[nonuniformEXT(map)], uv, level).a;
            return clamp(plain ? alpha : alpha / cut - 0.5, 0.0, 1.0);
        }
        """;

    /// <summary>
    /// The shared <c>Params</c> uniform block layout read by both the classify and trace kernels.
    /// </summary>
    const string ParamsBlock = """
        layout(set = 0, binding = 6, std140) uniform Params
        {
            mat4 inverse;      // NDC, jittered as the frame was -> position relative to the eye
            vec4 eye;          // xyz: the eye relative to the traced origin, w: the tangent of the sun's radius (the penumbra's spread per unit of blocker distance)
            vec4 sun;          // xyz: towards the sun, w: the ray's length
            vec4 size;         // width, height, the frame, a pixel's width per unit of depth
            vec4 grass;        // x: how far from the eye grass is traced (0: none), y: the blades' tallest, z: what a blade's own ray does not see of other blades, w: the fade past that
            vec4 lod;          // x: the most pixels a drawn rock level may deviate from the mesh the rays see (0: no levels), y: past which distance that grows with it (0: never)
            vec4 fine;         // the fine terrain grid's square relative to the traced origin: x and z of its least corner, then of its greatest (zero: no grid)
            vec4 mid;          // the middle terrain grid's square, the same way
            vec4 grassMap;     // traced grass height map: corner xz relative to origin, cell size, side (0: none)
            vec4 grassLift;    // x: scene origin Y, y: map height offset, z: mip levels
        } p;
        """;

    /// <summary>
    /// Helpers shared by the classify kernels (no ray queries, no bindless table).
    /// </summary>
    static readonly string ClassifyCommon = $$"""
        #version 460
        layout(local_size_x = 8, local_size_y = 8) in;

        layout(set = 0, binding = 1) uniform usampler2D uSurface;
        layout(set = 0, binding = 2) uniform sampler2D uTerm;
        layout(set = 0, binding = 3, rg16f) uniform writeonly image2D uOut;
        {{ParamsBlock}}
        layout(set = 0, binding = 9, std430) buffer Control { uint control[]; };
        layout(set = 0, binding = 10, std430) writeonly buffer Work { uint work[]; };

        // The penumbra filter's input (PenumbraFilter): no receiver has alpha -1 so the filter neither reads nor spreads it.
        const vec2 NO_RECEIVER = vec2(1.0, -1.0);

        // Whether px takes rays: a pixel the sun does not light (no traced pixel, or turned away from the sun: its term is 0) is no receiver.
        bool receives(ivec2 px, out uvec4 surface)
        {
            surface = texelFetch(uSurface, px, 0);
            if ((surface.w & 65536u) == 0u) return false;
            vec3 term = texelFetch(uTerm, px, 0).rgb;
            return max(term.r, max(term.g, term.b)) >= 1e-5;
        }

        // The pixel traced first for a block of 2 x 2. It moves round the block from one to the next, so that two neighbouring blocks have one in every row and column of
        // pixels: at the same corner of each, a shadow one pixel wide along the other column was met by none.
        ivec2 samplePixel(ivec2 block)
        {
            ivec2 corner = ivec2((block.x + block.y) & 1, block.x & 1);
            return min(block * 2 + corner, ivec2(p.size.xy) - 1);
        }
        """;

    /// <summary>
    /// The position relative to the eye before perspective division. Its w is the classifier's nearness, linear across a plane.
    /// </summary>
    const string HomogeneousPosition = """
        vec4 positionAt(ivec2 px)
        {
            ivec2 q = clamp(px, ivec2(0), ivec2(p.size.xy) - 1);
            return p.inverse * vec4((vec2(q) + 0.5) / p.size.xy * 2.0 - 1.0, texelFetch(uDepth, q, 0).r, 1.0);
        }
        """;

    /// <summary>
    /// Declarations shared by the compacted 32-wide trace kernels (one wave32 / SIMD-group per workgroup, zero shared memory).
    /// </summary>
    static readonly string TraceHeader = $$"""
        #version 460
        #extension GL_EXT_ray_query : require
        #extension GL_EXT_buffer_reference : require
        #extension GL_EXT_buffer_reference_uvec2 : require
        #extension GL_EXT_scalar_block_layout : require
        layout(local_size_x = 32) in;
        {{Meitou.Game.Rendering.Gpu.BindlessTable.Declarations(1)}}

        layout(set = 0, binding = 0) uniform sampler2D uDepth;
        layout(set = 0, binding = 1) uniform usampler2D uSurface;
        layout(set = 0, binding = 3, rg16f) uniform writeonly image2D uOut;
        layout(set = 0, binding = 4) uniform accelerationStructureEXT uScene;
        {{GiShaders.GeometryStruct}}
        layout(set = 0, binding = 5, std430) readonly buffer Geometries { Geometry geometries[]; };
        {{ParamsBlock}}
        layout(set = 0, binding = 7, std430) readonly buffer GrassMap { uint grassMap[]; };
        layout(buffer_reference, scalar, buffer_reference_align = 4) readonly buffer TexCoord { vec2 v; };
        layout(buffer_reference, scalar, buffer_reference_align = 4) readonly buffer Triangle { uvec3 v; };
        layout(buffer_reference, scalar, buffer_reference_align = 4) readonly buffer Position { vec3 v; };
        uvec2 offsetBy(uvec2 a, uint bytes) { uint lo = a.x + bytes; return uvec2(lo, a.y + (lo < a.x ? 1u : 0u)); }
        """ + DepthConvention.Glsl + $$"""

        vec3 octDir(vec2 e)
        {
            vec3 d = vec3(e.x, 1.0 - abs(e.x) - abs(e.y), e.y);
            if (d.y < 0.0) d.xz = (1.0 - abs(d.zx)) * vec2(d.x >= 0.0 ? 1.0 : -1.0, d.z >= 0.0 ? 1.0 : -1.0);
            return normalize(d);
        }

        {{HomogeneousPosition}}

        vec3 pointAt(ivec2 px)
        {
            vec4 h = positionAt(px);
            return h.xyz / h.w;
        }

        // The drawn triangle's plane from the depth, along the neighbours of the smaller step, facing like n (or toward the eye on a sand-fillet
        // pixel, where n turns upward).
        vec3 planeNormal(ivec2 px, vec3 at, vec3 n, bool fillet)
        {
            vec3 l = at - pointAt(px - ivec2(1, 0)), r = pointAt(px + ivec2(1, 0)) - at;
            vec3 d = at - pointAt(px - ivec2(0, 1)), u = pointAt(px + ivec2(0, 1)) - at;
            vec3 g = cross(dot(r, r) < dot(l, l) ? r : l, dot(u, u) < dot(d, d) ? u : d);
            float len = length(g);
            if (!(len > 1e-8)) return fillet ? normalize(-at) : n;
            g /= len;
            return (fillet ? dot(g, at) > 0.0 : dot(g, n) < 0.0) ? -g : g;
        }

        """ + CasterCutout + "\n" + CasterCoverage + "\n" + $$"""
        #define CANDIDATE_RECORD(q) (rayQueryGetIntersectionInstanceCustomIndexEXT(q, false) + rayQueryGetIntersectionGeometryIndexEXT(q, false))
        #define CANDIDATE_KEPT(q) casterKept(CANDIDATE_RECORD(q), rayQueryGetIntersectionPrimitiveIndexEXT(q, false), rayQueryGetIntersectionBarycentricsEXT(q, false), 1.0)
        #define BLOCKED(q) (rayQueryGetIntersectionTypeEXT(q, true) != gl_RayQueryCommittedIntersectionNoneEXT)
        #define HIT_T(q) (BLOCKED(q) ? rayQueryGetIntersectionTEXT(q, true) : 0.0)

        float leafWidth = 0.0;

        """;

    /// <summary>
    /// Grass-card ray query helpers shared by the full trace and grass-only trace kernels.
    /// </summary>
    static readonly string GrassCommon = $$"""
        // What of a grass card's sprite covers the ray's footprint where the ray meets it (the grasslight switch, GrassTransmission): the sprite's plain
        // alpha (its record's diffuse, set only for a binary sprite) at the level the footprint spans, plus GrassCoverageLevels, as the swaying blades
        // blur it. The footprint is width wide; the card's texels per unit come from the triangle itself. -1: no coverage, the card cuts as before.
        // For a grass blade receiver (card), also returns perp (perpendicular distance from the unshifted surface point to the candidate card's plane)
        // and ndot (|dir . N|), so a grazing own card or a crossing card swaying parallel to the sun fades smoothly to 0 instead of popping across sides.
        float grassCoverage(int record, int primitive, vec2 bary, float width, vec3 dir, float rayT, bool card, out float perp, out float ndot)
        {
            Geometry g = geometries[record];
            perp = rayT;
            ndot = 1.0;
            if (g.diffuse == 0u && !card) return -1.0;

            uvec3 tri = Triangle(offsetBy(g.indices, uint(primitive) * 12u)).v;
            vec3 a = Position(offsetBy(g.vertices, tri.x * g.stride)).v;
            vec3 b = Position(offsetBy(g.vertices, tri.y * g.stride)).v;
            vec3 c = Position(offsetBy(g.vertices, tri.z * g.stride)).v;
            vec3 crossN = cross(b - a, c - a);
            float area = length(crossN);
            if (card && area > 1e-12)
            {
                ndot = abs(dot(dir, crossN)) / area;
                perp = rayT * ndot;
            }
            if (g.diffuse == 0u) return -1.0;

            vec2 ua = cardCorner(tri.x), ub = cardCorner(tri.y), uc = cardCorner(tri.z);
            vec2 size = vec2(textureSize(textures2D[nonuniformEXT(g.diffuse)], 0));
            float level = clamp(footprintLevel(a, b, c, ua, ub, uc, size, width), {{F(GrassCoverageFinest)}}, {{F(GrassCoverageCoarsest)}}) + {{F(GrassCoverageLevels)}};

            vec2 uv = ua * (1.0 - bary.x - bary.y) + ub * bary.x + uc * bary.y;
            return clamp(textureLod(textures2D[nonuniformEXT(g.diffuse)], uv, level).a, 0.0, 1.0);
        }

        // Conservative TracedGrass.Map check: skips the Grass ray query when no traced grass card stands above o.y anywhere along the ray's XZ footprint.
        bool grassMayBlock(vec3 o, vec3 dir, float rayLen)
        {
            int side0 = int(p.grassMap.w);
            if (side0 <= 0 || dir.y < 0.0) return true;
            vec2 endXz = o.xz + dir.xz * rayLen;
            vec2 lo = min(o.xz, endXz) - p.grassMap.xy;
            vec2 hi = max(o.xz, endXz) - p.grassMap.xy;
            float extent = max(hi.x - lo.x, hi.y - lo.y);
            int levels = int(p.grassLift.z);
            int lvl = clamp(int(ceil(log2(max(extent / (3.0 * p.grassMap.z), 1.0)))), 0, levels - 1);
            float cell = p.grassMap.z * exp2(float(lvl));
            int side = side0 >> lvl;
            ivec2 c0 = ivec2(floor(lo / cell)), c1 = ivec2(floor(hi / cell));
            if (c0.x < 0 || c0.y < 0 || c1.x >= side || c1.y >= side) return true;
            uint base = 0u;
            for (int l = 0; l < lvl; l++) base += uint((side0 >> l) * (side0 >> l));
            uint minY = floatBitsToUint(max(o.y + p.grassLift.x + p.grassLift.y - 0.5, 1e-30));
            for (int z = c0.y; z <= c1.y; z++)
                for (int x = c0.x; x <= c1.x; x++)
                    if (grassMap[base + uint(z * side + x)] >= minY) return true;
            return false;
        }

        vec2 grassBlocks(vec3 o, vec3 dir, float tMin, float clearance, bool card, float pixel, float dist)
        {
            float start = card && dist > {{F(TracedGrass.SwayReach)}} ? max(tMin, p.grass.z) : tMin;
            float rayLen = max(start + 1.0, p.grass.y / max(dir.y, 0.05));
            if (!grassMayBlock(o, dir, rayLen)) return vec2(1.0, 0.0);
            // For grass-on-grass (card), fade self-shadowing in over tuft scale (8 units) so perpendicular cross-quads do not slice a bright
            // vertical seam down the middle of their own tuft, while neighboring tufts and grass-on-ground (card == false) stay crisp.
            float twinEnd = start + max(8.0, 3.0 * pixel);
            float left = 1.0, nearest = 0.0;
            rayQueryEXT q;
            rayQueryInitializeEXT(q, uScene, gl_RayFlagsTerminateOnFirstHitEXT, {{(int)Grass}}, o, start, dir, rayLen);
            while (rayQueryProceedEXT(q))
            {
                float t = rayQueryGetIntersectionTEXT(q, false);
                int record = CANDIDATE_RECORD(q), primitive = rayQueryGetIntersectionPrimitiveIndexEXT(q, false);
                vec2 bary = rayQueryGetIntersectionBarycentricsEXT(q, false);
                float perp, ndot;
                float c = grassCoverage(record, primitive, bary, leafWidth + t * 2.0 * p.eye.w * 0.017453292, dir, clearance + t, card, perp, ndot);
                float w = card ? smoothstep(start, twinEnd, min(t, perp)) * smoothstep(0.04, 0.20, ndot) : 1.0;
                if (c < 0.0)
                {
                    if (w <= 0.0 || !casterKept(record, primitive, bary, 1.0)) continue;
                    if (w >= 1.0) rayQueryConfirmIntersectionEXT(q);
                    else left *= 1.0 - w;
                    continue;
                }
                if (c <= 0.0 || w <= 0.0) continue;

                left *= 1.0 - c * w;
                if (w >= 1.0)
                {
                    nearest = nearest > 0.0 ? min(nearest, t) : t;
                    if (left <= {{F(GrassTransmitFloor)}}) rayQueryConfirmIntersectionEXT(q);
                }
            }
            return BLOCKED(q) ? vec2(0.0, rayQueryGetIntersectionTEXT(q, true)) : vec2(left, nearest);
        }
        """;

    /// <summary>
    /// The full mask trace kernels' declarations and ray of one pixel: solids, terrain, and grass.
    /// </summary>
    static readonly string MaskCommon = TraceHeader + "\n" + $$"""
        #define RECORD_HIDDEN(r) ((geometries[r].interior & 2u) != 0u)

        // A caster not wholly shown (fading in, or at its range's edge: GeometryRecord.Fade) blocks its share of the sun and the ray goes on: the
        // largest share met and how far that caster is. Combined with casterShare so geometries[record] is loaded once per non-opaque candidate.
        float fadeShare = 0.0, fadeT = 0.0;
        float leafLeft = 1.0, leafT = 0.0;
        bool leafBlocks(float share, float t)
        {
            if (share >= 1.0) return true;
            if (share <= 0.0) return false;
            leafLeft *= 1.0 - share;
            leafT = leafT > 0.0 ? min(leafT, t) : t;
            return leafLeft <= {{F(GrassTransmitFloor)}};
        }
        bool candidateBlocks(int record, int primitive, vec2 bary, float scale, float t, bool skipHidden)
        {
            Geometry g = geometries[record];
            if (skipHidden && (g.interior & 2u) != 0u) return false;
            uint map = g.sunMap != 0u ? g.sunMap : g.alphaMap;
            float cut = g.sunMap != 0u ? g.sunCut : g.alphaThreshold;
            float share = 1.0;
            if (cut > 0.0 && map != 0u)
                share = casterShare(record, primitive, bary, scale, leafWidth, 1.0);
            if (!leafBlocks(share, t)) return false;
            uint f = (g.interior >> 8u) & 255u;
            if (f == 0u) return true;
            float fs = float(f) / 255.0;
            if (fs > fadeShare) { fadeShare = fs; fadeT = t; }
            return false;
        }
        #define CANDIDATE_SCALE(q) length(rayQueryGetIntersectionObjectToWorldEXT(q, false)[0])
        #define CANDIDATE_BLOCKS(q, skipHidden) candidateBlocks(CANDIDATE_RECORD(q), rayQueryGetIntersectionPrimitiveIndexEXT(q, false), rayQueryGetIntersectionBarycentricsEXT(q, false), CANDIDATE_SCALE(q), rayQueryGetIntersectionTEXT(q, false), skipHidden)
        void leavesAnew() { leafLeft = 1.0; leafT = 0.0; }
""" + "\n" + Enclosed + "\n" + $$"""
        // open: the receiver is no interior's and no character. What the floor view hides (GeometryRecord.Interior bit 1) does not shade it when its ray
        // starts in or right under such a part (one within 12 units): the ground where a hidden wall stands, the foot of a wall under hidden eaves, which
        // were a dark band round a viewed building's floor. Asked only of a ray a hidden part blocks.
        // street: a face of a viewed building's shell turned to the outside (surface bit 30): every hidden part is passed.
        // inside: how far a ray may leave a rock from within before that rock counts (see visibility).
        float solidBlocks(vec3 o, vec3 dir, float tMin, bool open, bool street, float inside)
        {
            bool skipHidden = street;
            float startT = tMin;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                leavesAnew();
                rayQueryEXT q;
                rayQueryInitializeEXT(q, uScene, gl_RayFlagsTerminateOnFirstHitEXT, {{(int)Solids}}, o, startT, dir, p.sun.w);
                while (rayQueryProceedEXT(q)) if (CANDIDATE_BLOCKS(q, skipHidden)) rayQueryConfirmIntersectionEXT(q);
                float hitT = HIT_T(q);
                if (!BLOCKED(q)) return 0.0;

                int hitRec = rayQueryGetIntersectionInstanceCustomIndexEXT(q, true) + rayQueryGetIntersectionGeometryIndexEXT(q, true);
                if (attempt == 0 && !skipHidden && inside > 0.0 && hitT < inside && !rayQueryGetIntersectionFrontFaceEXT(q, true)
                    && geometries[hitRec].kind == {{GeometryRecord.Terrain}}u)
                {
                    startT = inside;
                    continue;
                }
                if (skipHidden || !open || !RECORD_HIDDEN(hitRec)) return hitT;

                rayQueryEXT nearHidden;
                rayQueryInitializeEXT(nearHidden, uScene, gl_RayFlagsTerminateOnFirstHitEXT, {{(int)Solids}}, o, 0.0, dir, 12.0);
                while (rayQueryProceedEXT(nearHidden)) if (RECORD_HIDDEN(CANDIDATE_RECORD(nearHidden)) && CANDIDATE_KEPT(nearHidden)) rayQueryConfirmIntersectionEXT(nearHidden);
                if (!BLOCKED(nearHidden)) return hitT;

                skipHidden = true;
                startT = tMin;
            }
            return 0.0;
        }

        // From under a character's facet that is turned from the sun: the ray crosses the body and leaves it by the back of its far side, which must not block (a dark
        // triangle on a low-poly face, where the smooth shading is still lit). The nearest back of a face within a body's thickness is where it leaves; the blockers are
        // looked for from there on (a strand of hair, a hat, a wall).
        float bodyBlocks(vec3 o, vec3 dir)
        {
            float leaves;
            {
                rayQueryEXT q;
                rayQueryInitializeEXT(q, uScene, gl_RayFlagsOpaqueEXT | gl_RayFlagsCullFrontFacingTrianglesEXT, {{(int)Solids}}, o, 0.0, dir, {{F(BodyChord)}});
                while (rayQueryProceedEXT(q)) { }
                leaves = HIT_T(q);
            }
            return solidBlocks(o, dir, leaves > 0.0 ? leaves + 0.002 : 0.0, false, false, 0.0);
        }

        // The ground's height fields. Their back faces are skipped as the probes' rays skip them (the drawn ground lies under the grid in a hollow), but an interior's are not: a room
        // dug into a hillside lies under the ground on purpose.
        float terrainBlocks(vec3 o, vec3 dir, uint mask, float tMin, float tMax, bool interior)
        {
            rayQueryEXT q;
            rayQueryInitializeEXT(q, uScene, gl_RayFlagsOpaqueEXT | gl_RayFlagsTerminateOnFirstHitEXT | (interior ? 0u : gl_RayFlagsCullBackFacingTrianglesEXT), mask, o, tMin, dir, tMax);
            while (rayQueryProceedEXT(q)) { }
            return HIT_T(q);
        }

        // 2D XZ slab intersection of ray (o, dir) with the fine terrain square p.fine: skips TerrainFine rays that miss it and bounds tMax inside it.
        bool fineTerrainSpan(vec3 o, vec3 dir, out float t0, out float t1)
        {
            vec4 f = p.fine;
            t0 = 0.0; t1 = 1e5;
            if (f.z <= f.x) return false;
            float ax = -1e9, bx = 1e9, az = -1e9, bz = 1e9;
            if (abs(dir.x) > 1e-6)
            {
                float tx0 = (f.x - o.x) / dir.x, tx1 = (f.z - o.x) / dir.x;
                ax = min(tx0, tx1); bx = max(tx0, tx1);
            }
            else if (o.x < f.x || o.x > f.z) return false;
            if (abs(dir.z) > 1e-6)
            {
                float tz0 = (f.y - o.z) / dir.z, tz1 = (f.w - o.z) / dir.z;
                az = min(tz0, tz1); bz = max(tz0, tz1);
            }
            else if (o.z < f.y || o.z > f.w) return false;
            float enter = max(ax, az), exit = min(bx, bz);
            if (enter > exit || exit < 0.0) return false;
            t0 = max(enter - 16.0, 0.0);
            t1 = min(exit + 16.0, 1e5);
            return t0 < t1;
        }

        // Where the terrain grids are asked from: the ground displaced by the relief (up to its amplitude above or below the fine grid) is taken back to the grid's height, so a
        // raised crest does not see over a ridge its trough is shadowed by (the grid holds no relief: the relief shades itself, GroundRelief); then lifted by the grid's error.
        // Anything farther from the grid (a roof, a wall's top) leaves from where it is.
        vec3 terrainOrigin(vec3 o, float dist)
        {
            vec3 lift = vec3(0.0, {{F(FineTerrainLift)}} + dist * {{F(FineTerrainLiftPerUnit)}}, 0.0);
            vec4 f = p.fine;
            if (f.z <= f.x || o.x < f.x || o.x > f.z || o.z < f.y || o.z > f.w) return o + lift;
            rayQueryEXT q;
            rayQueryInitializeEXT(q, uScene, gl_RayFlagsOpaqueEXT | gl_RayFlagsTerminateOnFirstHitEXT, {{(int)TerrainFine}}u, o + vec3(0.0, {{F(ReliefAmplitude)}}, 0.0), 0.0,
                vec3(0.0, -1.0, 0.0), {{F(2 * ReliefAmplitude)}});
            while (rayQueryProceedEXT(q)) { }
            if (!BLOCKED(q)) return o + lift;
            // Only down to the grid, never up: a point the grid passes above (a wall's foot against a cliff, a room in a hillside) is under the ground the grid
            // holds, and lifted onto it would see over the cliff.
            float grid = o.y + {{F(ReliefAmplitude)}} - rayQueryGetIntersectionTEXT(q, true);
            return vec3(o.x, min(grid, o.y), o.z) + lift;
        }

        // Where the middle and coarse grids (one mask) start to count along a ray: where the ray leaves the fine grid's square, whose ground they hold
        // again coarser (their facets above the drawn ground in a hollow shadowed it); one quad of the grid that shades a point past the square on. With
        // two coarse quads everywhere, the ground at a far ridge's foot saw the sun under the ridge: its shadow came loose in triangles with lit bands
        // between them and the dark slope. From the start, a grid filling a cliff's notch narrower than its quads shadowed the notch's back.
        float coarseStart(vec3 o, vec3 dir)
        {
            vec4 f = p.fine, m = p.mid;
            if (f.z <= f.x) return {{F(CoarseTerrainBlind)}};
            if (o.x < f.x || o.x > f.z || o.z < f.y || o.z > f.w)
                return m.z > m.x && o.x >= m.x && o.x <= m.z && o.z >= m.y && o.z <= m.w ? {{F(MidTerrainSpacing)}} : {{F(CoarseTerrainSpacing)}};

            float tx = dir.x > 0.0 ? (f.z - o.x) / dir.x : dir.x < 0.0 ? (f.x - o.x) / dir.x : 1e9;
            float tz = dir.z > 0.0 ? (f.w - o.z) / dir.z : dir.z < 0.0 ? (f.y - o.z) / dir.z : 1e9;
            return min(tx, tz);
        }

        """ + GrassCommon + $$"""

        // Whether only leaves thinned the pixel's light: their shadow has a penumbra to filter, from a crown high over the ground.
        bool leavesAlone = false;

        // One ray a pixel to the sun's centre, the same every frame: x what of the sun reaches the pixel, y how far its blocker is (0: none).
        vec2 visibility(ivec2 px, uvec4 surface)
        {
            vec3 at = pointAt(px);
            float dist = length(at);
            float pixel = dist * p.size.w;
            vec3 dir = p.sun.xyz;
            vec3 n = octDir(vec2(surface.xy) / 65535.0 * 2.0 - 1.0);
            uint receiver = (surface.w >> 17u) & 3u;
            bool blade = receiver == 1u, card = receiver == 2u, interior = (surface.w & 512u) != 0u;
            bool fillet = receiver != 3u && (surface.w & 2147483648u) != 0u;
            // A card leaves from the face the sun is on (a lit leaf's back); a grass blade's normal says nothing of it; a solid leaves off the plane it drew.
            vec3 side = card ? (dot(n, dir) < 0.0 ? -n : n) : blade ? dir : planeNormal(px, at, n, fillet);
            float slope = 1.0 / max(dot(side, dir), 0.2);
            float clearance = (0.01 + pixel * 0.5) * slope;
            vec3 o = p.eye.xyz + at + side * (fillet ? max(clearance, 2.0 * pixel) : clearance);
            float tMin = card ? max(clearance, 0.5 + pixel * 3.0) : blade ? max(pixel * 2.0, 0.25) : clearance;

            // A character's facet turned from the sun while its shading still takes it (the smooth normal's terminator lies past the facets', skin's light further still).
            // Its facets that face the sun skip what lies within BodyContact: a crease between two facets (a brow on a nose, an eyelid) drew a hair-thin dark line.
            if (receiver == 3u) tMin = max(tMin, {{F(BodyContact)}});
            // What is worn (bit 20 of a character's pixel that is no skin) has no body to cross: a cloth turned from the sun is in its own shadow (the lamps' rule,
            // LampShadowShaders.lampBlocker).
            bool worn = receiver == 3u && (surface.w >> 28) == 0u && (surface.w & 1048576u) != 0u;
            bool street = receiver != 3u && (surface.w & 1073741824u) != 0u;
            bool inside = street && side.y > 0.5 && enclosed(p.eye.xyz + at);
            // A rock drawn at a generated level (FoliageLod) lies up to the level's tolerance off the full rock the rays see: from under it a ray left
            // through the full rock and shadowed its own surface, in dark caps and patches on far rocks the cascades never had (they draw the level). A rock
            // left by a back face within that deviation is passed; one met by its front (the ground at its foot) still shadows. A smoothed rock (RockSmoothing,
            // lod.z its deviation in units) lies as far under its flat triangles where its relief sinks it: the sun's ray left the rock and shadowed it in
            // islands the relief's shape.
            float levelled = p.lod.x > 0.0 ? pixel * p.lod.x * (p.lod.y > 0.0 ? max(1.0, dist / p.lod.y) : 1.0) * slope : 0.0;
            levelled = max(levelled, p.lod.z * slope);

            // The pixel's footprint on the surface, its two sides' mean where the eye grazes it.
            leafWidth = pixel / sqrt(max(abs(dot(side, at)) / max(dist, 1e-3), 0.1));
            float t = 0.0;
            if (receiver == 3u && dot(side, dir) < 0.0)
                t = worn ? 1e-3 : bodyBlocks(p.eye.xyz + at - side * (0.002 + pixel * 0.25), dir);
            else
                t = solidBlocks(o, dir, tMin, !interior && receiver != 3u && !inside, street && !inside, levelled);
            if (t <= 0.0)
            {
                vec3 ground = receiver == 0u || blade ? terrainOrigin(o, dist) : o + vec3(0.0, {{F(FineTerrainLift)}} + dist * {{F(FineTerrainLiftPerUnit)}}, 0.0);
                float ft0, ft1;
                if (fineTerrainSpan(ground, dir, ft0, ft1))
                    t = terrainBlocks(ground, dir, {{(int)TerrainFine}}u, ft0, ft1, interior);
                if (t <= 0.0) t = terrainBlocks(ground, dir, {{(int)TerrainCoarse}}u, coarseStart(ground, dir), 1e5, interior);
            }
            // Grass fades out over the last quarter of its reach, by how much it takes, not by noise. Light only thinned by cards' coverage is
            // filtered as a shadow whose blocker is the nearest card that took light (KenshiNative's soft-card blocker): kept as it was, the cards'
            // sprites drew sharp bands across the ground under them, along a ripple's slopes like contour lines.
            if (t <= 0.0 && dist < p.grass.x)
            {
                vec2 g = grassBlocks(o, dir, tMin, clearance, blade, pixel, dist);
                float takes = clamp((p.grass.x - dist) / (p.grass.x * 0.25), 0.0, 1.0);
                if (g.x <= 0.0) return vec2((1.0 - takes) * leafLeft, g.y);
                if (g.x < 1.0) return vec2((1.0 - (1.0 - g.x) * takes) * leafLeft, g.y);
            }
            if (t > 0.0) return vec2(0.0, t);
            if (fadeShare > 0.0) return vec2((1.0 - fadeShare) * leafLeft, fadeT);
            leavesAlone = leafT > 0.0;
            return vec2(leafLeft, leafT);
        }

        vec2 traced(ivec2 px, uvec4 surface)
        {
            vec2 v = visibility(px, surface);
            // On a character a shadow's edge is at least BodyPenumbra wide: light spreads that far under skin, and the low-poly body's own shadows are polygons.
            float spread = v.y == {{F(PenumbraFilter.Kept)}} ? v.y : v.y * p.eye.w;
            if (v.y > 0.0 && ((surface.w >> 17u) & 3u) == 3u) spread = max(spread, {{F(BodyPenumbra)}});
            // A value strictly between none and all of the sun (grass cards read as coverage, the fades) is the pixel's own footprint's answer: kept as it is while its
            // neighbours read it (KenshiNative's coverage pixel, fx_gtao_blur_ps with its coverage mode on, the default; filtered, the blades' shadows blurred away).
            if (!leavesAlone && v.x > 0.5 / 255.0 && v.x < 254.5 / 255.0) spread = {{F(PenumbraFilter.Kept)}};
            return vec2(v.x, spread);
        }

        // The pixel traced first for a block of 2 x 2 (same pattern as ClassifyCommon).
        ivec2 samplePixel(ivec2 block)
        {
            ivec2 corner = ivec2((block.x + block.y) & 1, block.x & 1);
            return min(block * 2 + corner, ivec2(p.size.xy) - 1);
        }

        """;

    /// <summary>
    /// Clears the compacted worklist counters (<c>control[0]</c> for full rays, <c>control[4]</c> for grass-only rays) before a classify pass.
    /// </summary>
    public const string Reset = """
        #version 460
        layout(local_size_x = 1) in;
        layout(set = 0, binding = 9, std430) writeonly buffer Control { uint control[]; };
        void main()
        {
            control[0] = 0u;
            control[4] = 0u;
        }
        """;

    /// <summary>
    /// Converts the compacted pixel counts in <c>control[0]</c> and <c>control[4]</c> into 32-wide indirect dispatch arguments.
    /// </summary>
    public const string Arguments = """
        #version 460
        layout(local_size_x = 1) in;
        layout(set = 0, binding = 9, std430) buffer Control { uint control[]; };
        void main()
        {
            control[1] = (control[0] + 31u) / 32u;
            control[2] = 1u;
            control[3] = 1u;
            control[5] = (control[4] + 31u) / 32u;
            control[6] = 1u;
            control[7] = 1u;
        }
        """;

    /// <summary>
    /// The mask's first pass: direct 8 x 4 (one wave32 / SIMD-group, zero shared memory) ray of one pixel in each 2 x 2 block (<c>samplePixel</c>),
    /// into the block's texel of a scratch target.
    /// </summary>
    public static readonly string Quarter = MaskCommon.Replace("layout(local_size_x = 32) in;", "layout(local_size_x = 8, local_size_y = 4) in;", StringComparison.Ordinal) + """
        layout(set = 0, binding = 2) uniform sampler2D uTerm;
        const vec2 NO_RECEIVER = vec2(1.0, -1.0);
        bool receives(ivec2 px, out uvec4 surface)
        {
            surface = texelFetch(uSurface, px, 0);
            if ((surface.w & 65536u) == 0u) return false;
            vec3 term = texelFetch(uTerm, px, 0).rgb;
            return max(term.r, max(term.g, term.b)) >= 1e-5;
        }
        void main()
        {
            ivec2 block = ivec2(gl_GlobalInvocationID.xy);
            if (any(greaterThanEqual(block * 2, ivec2(p.size.xy)))) return;
            ivec2 px = samplePixel(block);
            uvec4 surface;
            imageStore(uOut, block, vec4(receives(px, surface) ? traced(px, surface) : NO_RECEIVER, 0.0, 0.0));
        }
        """;

    /// <summary>
    /// Classifies every full-resolution pixel: copies <c>px == from</c>, writes <c>NO_RECEIVER</c> and settled pixels directly to <c>uOut</c>,
    /// compacts unsettled pixels to the front of <c>work</c> for <see cref="Fill"/>, and compacts settled lit pixels within grass reach to the
    /// back of <c>work</c> for <see cref="FillGrass"/>.
    /// </summary>
    public static readonly string FillClassify = ClassifyCommon + $$"""
        layout(set = 0, binding = 0) uniform sampler2D uDepth;
        layout(set = 0, binding = 8) uniform sampler2D uQuarter;

        // The first pass' answers of the group's 4 x 4 blocks and one more on each side, plus the per-block 3 x 3 agreement result.
        #define SIDE 6
        shared vec2 answers[SIDE * SIDE];
        shared vec2 blockAgreed[16];
        shared uint localTrace, localGrass, traceBase, grassBase;

        {{HomogeneousPosition}}

        // Whether px, its four neighbours and the traced pixel of its block lie on one plane, within a pixel's width.
        bool flatAround(ivec2 px, ivec2 from, float w)
        {
            float l = positionAt(px - ivec2(1, 0)).w, r = positionAt(px + ivec2(1, 0)).w;
            float d = positionAt(px - ivec2(0, 1)).w, u = positionAt(px + ivec2(0, 1)).w;
            float slack = abs(w) * p.size.w;
            if (abs(l + r - 2.0 * w) > slack || abs(d + u - 2.0 * w) > slack) return false;

            // The traced corner is already one of those four neighbours unless it is diagonally opposite.
            vec2 to = vec2(from - px);
            float wf;
            if (to.x == 0.0) wf = to.y < 0.0 ? d : u;
            else if (to.y == 0.0) wf = to.x < 0.0 ? l : r;
            else wf = positionAt(from).w;
            return abs(wf - w - 0.5 * ((r - l) * to.x + (u - d) * to.y)) <= slack;
        }

        // The answer of the 3 x 3 blocks round the pixel's own (at in answers), where they give one: all lit, or all blocked with their penumbrae alike. A share of the
        // sun (leaves, fades, grass) and a pixel that is no receiver never agree.
        bool agreed(ivec2 at, out vec2 v)
        {
            v = answers[at.y * SIDE + at.x];
            if (v.x != 1.0 && v.x != 0.0) return false;
            bool lit = v.x == 1.0;
            float least = 1e9, most = 0.0, sum = 0.0;
            for (int y = -1; y <= 1; y++)
            {
                for (int x = -1; x <= 1; x++)
                {
                    vec2 o = answers[(at.y + y) * SIDE + at.x + x];
                    if (o.x != v.x || (lit ? o.y != 0.0 : o.y <= 0.0)) return false;
                    least = min(least, o.y);
                    most = max(most, o.y);
                    sum += o.y;
                }
            }
            v.y = lit ? 0.0 : sum / 9.0;
            return lit || most <= least * 1.5;
        }

        void main()
        {
            ivec2 px = ivec2(gl_GlobalInvocationID.xy), first = ivec2(gl_WorkGroupID.xy) * 4 - 1, last = (ivec2(p.size.xy) - 1) / 2;
            int i = int(gl_LocalInvocationIndex);
            if (i < SIDE * SIDE) answers[i] = texelFetch(uQuarter, clamp(first + ivec2(i % SIDE, i / SIDE), ivec2(0), last), 0).rg;
            if (i == 0) { localTrace = 0u; localGrass = 0u; }
            barrier();
            if (i < 16)
            {
                vec2 av;
                blockAgreed[i] = agreed(ivec2((i & 3) + 1, (i >> 2) + 1), av) ? av : vec2(0.0, -2.0);
            }
            barrier();

            bool needTrace = false, needGrass = false;
            if (px.x < int(p.size.x) && px.y < int(p.size.y))
            {
                ivec2 block = px / 2, at = block - first, from = samplePixel(block);
                vec2 v = answers[at.y * SIDE + at.x];
                uvec4 surface;
                if (px == from) imageStore(uOut, px, vec4(v, 0.0, 0.0));
                else if (!receives(px, surface)) imageStore(uOut, px, vec4(NO_RECEIVER, 0.0, 0.0));
                else
                {
                    // Outdoor solids reuse agreeing 3 x 3 blocks when on one plane (flatAround); foliage cards reuse agreeing 3 x 3 blocks
                    // when on the same canopy depth (within 2 % of nearness). Lit solids within grass reach still trace grass alone.
                    uint receiver = (surface.w >> 17u) & 3u;
                    bool outdoors = (surface.w & 512u) == 0u;
                    vec2 av = blockAgreed[(at.y - 1) * 4 + (at.x - 1)];
                    bool hasAgreed = outdoors && av.y >= 0.0;
                    bool settled = false;
                    if (hasAgreed && receiver == 0u)
                    {
                        vec4 h = positionAt(px);
                        settled = flatAround(px, from, h.w);
                        needGrass = settled && av.x == 1.0 && p.grass.x > 0.0 && length(h.xyz / h.w) < p.grass.x;
                    }
                    else if (hasAgreed && receiver == 2u)
                    {
                        float w = positionAt(px).w, wf = positionAt(from).w;
                        settled = abs(w - wf) <= 0.02 * abs(w);
                    }
                    if (!settled) needTrace = true;
                    else if (!needGrass) imageStore(uOut, px, vec4(av, 0.0, 0.0));
                }
            }

            uint traceSlot = needTrace ? atomicAdd(localTrace, 1u) : 0u;
            uint grassSlot = needGrass ? atomicAdd(localGrass, 1u) : 0u;
            barrier();
            if (i == 0)
            {
                if (localTrace > 0u) traceBase = atomicAdd(control[0], localTrace);
                if (localGrass > 0u) grassBase = atomicAdd(control[4], localGrass);
            }
            barrier();
            uint packed = uint(px.x) | (uint(px.y) << 16u);
            if (needTrace) work[traceBase + traceSlot] = packed;
            if (needGrass)
            {
                uint capacity = uint(p.size.x) * uint(p.size.y);
                work[capacity - 1u - (grassBase + grassSlot)] = packed;
            }
        }
        """;

    /// <summary>
    /// Compacted worklist buffer declarations shared by <see cref="Fill"/> and <see cref="FillGrass"/> (omitted from <see cref="Quarter"/>).
    /// </summary>
    const string WorklistBuffers = """
        layout(set = 0, binding = 9, std430) readonly buffer Control { uint control[]; };
        layout(set = 0, binding = 10, std430) readonly buffer Work { uint work[]; };

        """;

    /// <summary>
    /// The mask's second trace pass: traces only the compacted unsettled pixels queued by <see cref="FillClassify"/>, 32 per wave with zero
    /// shared memory.
    /// </summary>
    public static readonly string Fill = MaskCommon + WorklistBuffers + """
        void main()
        {
            uint id = gl_GlobalInvocationID.x;
            if (id >= control[0]) return;
            uint packed = work[id];
            ivec2 px = ivec2(packed & 0xffffu, packed >> 16u);
            uvec4 surface = texelFetch(uSurface, px, 0);
            imageStore(uOut, px, vec4(traced(px, surface), 0.0, 0.0));
        }
        """;

    /// <summary>
    /// Dedicated grass-only trace pass for settled lit outdoor solid pixels within grass reach queued by <see cref="FillClassify"/>, compiling
    /// out solids/terrain traversal for lower VGPR pressure and full occupancy.
    /// </summary>
    public static readonly string FillGrass = TraceHeader + WorklistBuffers + GrassCommon + $$"""
        void main()
        {
            uint id = gl_GlobalInvocationID.x;
            if (id >= control[4]) return;
            uint capacity = uint(p.size.x) * uint(p.size.y);
            uint packed = work[capacity - 1u - id];
            ivec2 px = ivec2(packed & 0xffffu, packed >> 16u);
            uvec4 surface = texelFetch(uSurface, px, 0);
            vec3 at = pointAt(px);
            float dist = length(at);
            float pixel = dist * p.size.w;
            vec3 dir = p.sun.xyz;
            vec3 n = octDir(vec2(surface.xy) / 65535.0 * 2.0 - 1.0);
            bool fillet = (surface.w & 2147483648u) != 0u;
            vec3 side = planeNormal(px, at, n, fillet);
            float slope = 1.0 / max(dot(side, dir), 0.2);
            float clearance = (0.01 + pixel * 0.5) * slope;
            vec3 o = p.eye.xyz + at + side * (fillet ? max(clearance, 2.0 * pixel) : clearance);
            leafWidth = pixel / sqrt(max(abs(dot(side, at)) / max(dist, 1e-3), 0.1));

            vec2 g = grassBlocks(o, dir, clearance, clearance, false, pixel, dist);
            float takes = clamp((p.grass.x - dist) / (p.grass.x * 0.25), 0.0, 1.0);
            vec2 v = g.x <= 0.0 ? vec2(1.0 - takes, g.y) : g.x < 1.0 ? vec2(1.0 - (1.0 - g.x) * takes, g.y) : vec2(1.0, 0.0);
            float spread = v.y * p.eye.w;
            if (v.x > 0.5 / 255.0 && v.x < 254.5 / 255.0) spread = {{F(PenumbraFilter.Kept)}};
            imageStore(uOut, px, vec4(v.x, spread, 0.0, 0.0));
        }
        """;

    /// <summary>
    /// <c>--debug-shadows 4</c>, over the scene in place of its colour: dark blue where the cascades light the sun (no traced share), else what the
    /// rays let through, green lit and red shadowed, dimmed where the pixel takes no sun (its back, the night).
    /// </summary>
    public static readonly string Debug = "#version 330 core\n" + AtmosphereShaders.Functions + GiResolveShaders.Reconstruct + """
        in vec2 vUv;
        out vec4 fragColour;
        uniform usampler2D uAlbedo;
        uniform sampler2D uTerm;
        uniform sampler2D uMask;

        void main()
        {
            ivec2 px = ivec2(floor(gl_FragCoord.xy));
            if (depthAt(px) <= 0.0) { fragColour = vec4(0.0, 0.0, 0.0, 1.0); return; }
            if ((texelFetch(uAlbedo, px, 0).w & 65536u) == 0u) { fragColour = vec4(0.0, 0.0, 0.35, 1.0); return; }
            float m = texelFetch(uMask, px, 0).r;
            vec3 term = texelFetch(uTerm, px, 0).rgb;
            float lit = max(term.r, max(term.g, term.b)) > 1e-5 ? 1.0 : 0.25;
            fragColour = vec4(vec3(1.0 - m, m, 0.0) * lit, 1.0);
        }
        """;

    /// <summary>
    /// The sun over the scene (blend one, one; red, green and blue): the fragment's term, what the rays let through, and the haze the fragment's own
    /// colour went through (<c>atmoApply</c> is linear in the colour, so its multiplier is the same at this position).
    /// </summary>
    public static readonly string Add = "#version 330 core\n" + AtmosphereShaders.Functions + GiResolveShaders.Reconstruct + """
        in vec2 vUv;
        out vec4 fragColour;
        uniform usampler2D uAlbedo;
        uniform sampler2D uTerm;
        uniform sampler2D uMask;

        void main()
        {
            ivec2 px = ivec2(floor(gl_FragCoord.xy));
            if ((texelFetch(uAlbedo, px, 0).w & 65536u) == 0u) discard;
            float mask = texelFetch(uMask, px, 0).r;
            if (mask <= 0.0) discard;
            float z = depthAt(px);
            if (z <= 0.0) discard;
            vec3 term = texelFetch(uTerm, px, 0).rgb;
            if (max(term.r, max(term.g, term.b)) <= 0.0) discard;
            vec3 hazeMul = atmoTransmittance(uGiEye, positionAt(px, z));
            fragColour = vec4(term * mask * hazeMul, 0.0);
        }
        """;

    /// <summary>
    /// <see cref="BodyChord"/> as a GLSL constant, for the lamps' rays on a character (<see cref="LampShadowShaders"/>).
    /// </summary>
    internal static string BodyChordText => F(BodyChord);

    /// <summary>
    /// <see cref="BodyContact"/> as a GLSL constant, for the lamps' rays on a character (<see cref="LampShadowShaders"/>).
    /// </summary>
    internal static string BodyContactText => F(BodyContact);

    /// <summary>
    /// <see cref="GrassTransmitFloor"/> in the lamps' shader.
    /// </summary>
    internal static string GrassTransmitFloorText => F(GrassTransmitFloor);

    /// <summary>
    /// A float as a GLSL literal: invariant culture, at least one decimal, at most nine.
    /// </summary>
    static string F(float v) => v.ToString("0.0########", CultureInfo.InvariantCulture);
}
