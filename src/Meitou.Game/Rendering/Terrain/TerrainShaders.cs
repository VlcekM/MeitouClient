using System.Text.RegularExpressions;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Objects;
using Meitou.Game.Rendering.Shadows;
using Meitou.Game.Rendering.Sky;

namespace Meitou.Game.Rendering.Terrain;

/// <summary>
/// GLSL for the world view's terrain (OpenGL 3.3 core). The layer model follows the facts in docs/formats/terrain.md ("How the terrain is textured"):
/// per biome six layers (base, slope, cliff, grass, dirt, road) chosen by slope and the overlay map, tinted by the colour map, up to four biomes per
/// pixel weighted by the blend map. Far away (beyond the game's material distance) and outside the loaded region the terrain takes the biomes'
/// blended ground colour, like the game's distant terrain.
/// </summary>
static partial class TerrainShaders
{
    /// <summary>
    /// Rows of the per-biome parameter texture (RGBA32F, one row per biome).
    /// </summary>
    public const int ParamTexels = 15;

    /// <summary>
    /// GpuTexture units of the world-wide maps (TerrainTextures binds units 0..6 for the region).
    /// </summary>
    public const int HeightCoarseUnit = 7, HeightFineUnit = 8, GroundUnit = 9, WorldColourUnit = 10;

    /// <summary>
    /// Terrain height anywhere in the world: a coarse whole-world grid, replaced by the loaded region's finer grid inside the region (blended over a
    /// band at its edge so the height stays continuous). Shared by the terrain and water shaders.
    /// </summary>
    public const string HeightFunctions = HeightUniforms + HeightCode;

    /// <summary>
    /// The uniforms <see cref="HeightCode"/> reads (<see cref="PuddleHollow"/>'s kernel declares its own under the same names).
    /// </summary>
    const string HeightUniforms = """
        uniform sampler2D uHeightCoarse;   // whole world, R16: raw / 65535
        uniform vec4 uCoarseRect;          // world x0, z0, x1, z1 of the first and last samples
        uniform vec2 uCoarseCells;         // samples - 1 along X and Z
        uniform sampler2D uHeightFine;     // the loaded region
        uniform vec4 uFineRect;
        uniform vec2 uFineCells;
        uniform float uFineBand;           // world units over which the region fades into the coarse grid
        uniform bool uHasFine;
        uniform vec3 uEye;

        """;

    /// <summary>
    /// <see cref="HeightFunctions"/>' functions.
    /// </summary>
    public const string HeightCode = HeightReads + WetHollowFunction;

    /// <summary>
    /// The height, its spacing and its normal at a point.
    /// </summary>
    const string HeightReads = """
        float gridHeight(sampler2D s, vec2 p, vec4 rect, vec2 cells)
        {
            vec2 t = (p - rect.xy) / (rect.zw - rect.xy);
            return texture(s, (t * cells + 0.5) / (cells + 1.0)).r * 9800.0;
        }
        float fineWeight(vec2 p)
        {
            if (!uHasFine) return 0.0;
            vec2 d = min(p - uFineRect.xy, uFineRect.zw - p);
            float box = clamp(min(d.x, d.y) / max(uFineBand, 1.0), 0.0, 1.0);
        #ifndef FINE_NO_RADIAL
            // Camera-centred radial fade strictly inside the minimum recenter margin (0.5 - RecentreFraction = 0.375) so recentering uFineRect
            // never pops cliff normals or creates forward/backward hysteresis.
            float outer = min(uFineRect.z - uFineRect.x, uFineRect.w - uFineRect.y) * 0.34;
            float radial = clamp((outer - length(p - uEye.xz)) / max(uFineBand, 1.0), 0.0, 1.0);
            return min(box, radial);
        #else
            return box;
        #endif
        }
        float terrainHeight(vec2 p)
        {
            float w = fineWeight(p);
            // Inside the fine window (weight 1) the coarse grid is not read: mix(c, f, 1) is f, and the window covers nearly all the picture's terrain.
            if (w >= 1.0) return gridHeight(uHeightFine, p, uFineRect, uFineCells);
            float c = gridHeight(uHeightCoarse, p, uCoarseRect, uCoarseCells);
            return w <= 0.0 ? c : mix(c, gridHeight(uHeightFine, p, uFineRect, uFineCells), w);
        }
        float terrainSpacing(vec2 p)
        {
            float coarse = (uCoarseRect.z - uCoarseRect.x) / uCoarseCells.x;
            return uHasFine ? mix(coarse, (uFineRect.z - uFineRect.x) / uFineCells.x, fineWeight(p)) : coarse;
        }
        vec3 terrainNormal(vec2 p)
        {
            float e = terrainSpacing(p);
            float hx = terrainHeight(p - vec2(e, 0.0)) - terrainHeight(p + vec2(e, 0.0));
            float hz = terrainHeight(p - vec2(0.0, e)) - terrainHeight(p + vec2(0.0, e));
            return normalize(vec3(hx, 2.0 * e, hz));
        }
        // gridHeight with the four heights fetched and blended here: the sampler blends with 8 bits of a cell (256 places across it), so a height cut
        // at a level (the water's edge, a puddle's outline) ran in steps a 256th of a cell wide, teeth from close up, and the steps of the points
        // round it drew the outline again beside it.
        float gridHeightExact(sampler2D s, vec2 p, vec4 rect, vec2 cells)
        {
            vec2 t = clamp((p - rect.xy) / (rect.zw - rect.xy), 0.0, 1.0) * cells, cell = min(floor(t), cells - 1.0), f = t - cell;
            // One gather at the corner the four texels share: w and z are the row of cell, x and y the row after it.
            vec4 h = textureGather(s, (cell + 1.0) / vec2(textureSize(s, 0)), 0);
            return mix(mix(h.w, h.z, f.x), mix(h.x, h.y, f.x), f.y) * 9800.0;
        }
        float terrainHeightExact(vec2 p)
        {
            float w = fineWeight(p);
            if (w >= 1.0) return gridHeightExact(uHeightFine, p, uFineRect, uFineCells);
            float c = gridHeightExact(uHeightCoarse, p, uCoarseRect, uCoarseCells);
            return w <= 0.0 ? c : mix(c, gridHeightExact(uHeightFine, p, uFineRect, uFineCells), w);
        }
        """;

    /// <summary>
    /// <c>wetHollow(p)</c>: the ground's hollow at a point, from <c>terrainHeightExact</c>.
    /// </summary>
    const string WetHollowFunction = """

        // How far the ground at p lies under the ground round it, for the wet world's puddles (AtmosphereShaders wetGround; WetPuddles.Hollow is this on
        // the CPU): the mean height of six points 1.2 m away and of six 4 m away, less the height here; 12 cm under the near ring or 40 cm under the far
        // one count as full (0.25 each), a rise as much the other way. An even slope gives 0.
        float wetHollow(vec2 p)
        {
            float h = terrainHeightExact(p), near = 0.0, far = 0.0;
            for (int i = 0; i < 6; i++)
            {
                vec2 d = vec2(cos(float(i) * 1.0471976), sin(float(i) * 1.0471976));
                near += terrainHeightExact(p + d * 12.0);
                far += terrainHeightExact(p + d * 40.0);
            }
            return 0.25 * clamp((near / 6.0 - h) / 1.2, -1.0, 1.0) + 0.25 * clamp((far / 6.0 - h) / 4.0, -1.0, 1.0);
        }
        """;

    /// <summary>
    /// <see cref="WetHollowFunction"/> under another <paramref name="name"/>, from the exact height function <paramref name="height"/>.
    /// </summary>
    internal static string WetHollow(string name, string height) =>
        WetHollowFunction.Replace("wetHollow", name).Replace("terrainHeightExact", height);

    /// <summary>
    /// The puddle hollow read from <see cref="PuddleHollow"/>'s table where it covers the point (one texel instead of <c>wetHollow</c>'s thirteen
    /// heights), else computed. Terrain only (its constants block holds the table).
    /// </summary>
    public const string PuddleHollowFunctions = """

        uniform sampler2D uPuddleHollow;   // PuddleHollow: wetHollow baked round the eye, R16 hollow + 0.5
        uniform vec4 uPuddleHollowRect;    // its world x0, z0, x1, z1 (PuddleHollow.None: no table)
        float puddleHollow(vec2 p)
        {
            vec2 t = (p - uPuddleHollowRect.xy) / (uPuddleHollowRect.zw - uPuddleHollowRect.xy);
            if (all(greaterThan(t, vec2(0.001))) && all(lessThan(t, vec2(0.999)))) return textureLod(uPuddleHollow, t, 0.0).r - 0.5;
            return wetHollow(p);
        }
        """;

    /// <summary>
    /// CDLOD patch: a grid of <c>cells</c>² quads placed over one quadtree node; vertices slide onto the next coarser grid with distance
    /// (TerrainQuadtree), heights come from <see cref="HeightFunctions"/>.
    /// </summary>
    public const string PatchVertex = "#version 330 core\n" + HeightFunctions + """

        layout(location = 0) in vec2 aGrid;   // integer grid coordinates 0..cells
        uniform mat4 uViewProjection;
        uniform vec3 uEye;
        uniform vec4 uNode;                    // x0, z0, size, cells
        uniform vec2 uMorph;                   // distance where morphing starts and ends (start >= 1e30: never)
        out vec3 vWorld;
        out vec3 vNormal;
        out vec2 vCliffBlend;                  // unused: the terrain's cliff projection weights come from the per-pixel normal
        void main()
        {
            vCliffBlend = vec2(0.5);
            vec2 p = uNode.xy + aGrid * (uNode.z / uNode.w);
            float h = terrainHeight(p);
            float d = distance(vec3(p.x, h, p.y), uEye);
            float k = uMorph.x >= 1e30 ? 0.0 : clamp((d - uMorph.x) / (uMorph.y - uMorph.x), 0.0, 1.0);
            vec2 off = mod(aGrid, 2.0);
            if (k > 0.0 && (off.x != 0.0 || off.y != 0.0))
            {
                p = uNode.xy + (aGrid - off * k) * (uNode.z / uNode.w);
                h = terrainHeight(p);
            }
            vWorld = vec3(p.x, h, p.y);
            vNormal = vWorld;   // patches: the undisplaced point (the material's coordinates, as the tessellated twin's); the normal comes from the height field
            gl_Position = uViewProjection * vec4(vWorld, 1.0);
        }
        """;

    /// <summary>
    /// Seamless world-space stratified rock ledges and fracture detail, Nyquist-attenuated by the tessellated segment length so distant cliffs do
    /// not shimmer. Shared by the terrain cliff evaluation, rock evaluation and fragment shading stages.
    /// </summary>
    internal const string CliffStrataFunctions = """

        uniform vec4 uWorldOrigin;
        float cliffStrata(vec3 p, float segment)
        {
            p.xz += uWorldOrigin.xy;
            float warp = sin(p.x * 0.011 + cos(p.z * 0.009) * 1.3) * 14.0
                       + cos(p.z * 0.013 - sin(p.x * 0.010) * 1.1) * 14.0;
            float yBed = (p.y + warp) * 0.068;
            float strata = sin(yBed) * 0.56 + sin(yBed * 2.35 + 1.1) * 0.28;
            float crackMask = 1.0 - smoothstep(4.5, 16.0, segment);
            float crack = sin(p.x * 0.037 + p.z * 0.029 + strata * 1.35) * cos(p.z * 0.041 - p.x * 0.023) * crackMask;
            float fineMask = 1.0 - smoothstep(1.6, 6.5, segment);
            float fine = sin(p.x * 0.095 - p.y * 0.11 + p.z * 0.085) * 0.24 * fineMask;
            return (strata * 0.56 + crack * 0.34 + fine) * 0.45;
        }
        """;

    /// <summary>
    /// A layer's relief depth and height (GroundRelief, docs/render-terrain.md "Ground relief"), shared by the displacement's stages and the
    /// fragment.
    /// </summary>
    const string ReliefDepth = CliffStrataFunctions + """

        uniform sampler2D uRelief;     // per layer slot: 1 / (side × its height's steepness), 0 flat (TerrainTextures.LoadHeight)
        uniform float uMaxDepth;       // GroundRelief.MaxDepth over ReferenceDepth: the most a layer's depth gives
        uniform float uTargetSlope;    // GroundRelief.TargetSlope: the root-mean-square slope a layer is given at its tile's size
        uniform float uScaleFollow;    // GroundRelief.ScaleFollow: the power that depth is raised to (0 every layer as deep, 1 in proportion)
        uniform float uCliffScale;     // GroundRelief.CliffScale: the cliff layer's depth times this (its cap too)
        uniform vec4 uRockDisplace;    // RockSmoothing: depth, distance, detail, max edge level (x <= 0: Phong smoothing only)
        uniform vec4 uCliffDisplace;   // GroundRelief steep cliffside: depth, distance, slope start, detail (x <= 0: off)
        uniform vec4 uCliffExtra;      // x: steep ridge refine pixels (0 off), y: > 0.5 skips redundant cliff POM where tessellated, z: > 0.5 turns the mirrored normal maps' red round (NormalFrame)

        // A layer's depth as a multiple of the reference depth (GroundRelief.ReferenceDepth, 2 units; GroundRelief.LayerDepthCm); 0 flat: the depth
        // that gives it a root-mean-square slope of uTargetSlope over its tile (5000 / scale units across), raised to uScaleFollow, at most uMaxDepth.
        float reliefDepth(float layer, vec2 scale)
        {
            float r = texelFetch(uRelief, ivec2(int(layer), 0), 0).r;
            if (r <= 0.0) return 0.0;
            float tile = 5000.0 / max(0.5 * (scale.x + scale.y), 1e-3);
            return min(pow(uTargetSlope * r * tile / 2.0, uScaleFollow), uMaxDepth);
        }

        // The texture field (the terrain sandbox, GroundRelief.FieldCentre): square tiles from uFieldOrigin, uFieldColumns a row, each one biome row
        // and the layer it shows (TerrainLayer) in uFieldTiles (R row, G layer, B 1 once the biome is resident).
        uniform usampler2D uFieldTiles;
        uniform vec2 uFieldOrigin;
        uniform float uFieldTile;
        uniform int uFieldColumns;
        uniform int uFieldCount;

        // The field's tile at xz: its biome row and layer (x -1 outside the field or while the biome loads), and inside: 0 at the tile's edge, 1 from
        // 8% of its side in (the relief fades out to the edge, so neighbouring tiles meet on the flat ground).
        ivec2 fieldTile(vec2 xz, out float inside)
        {
            inside = 1.0;
            if (uFieldCount <= 0) return ivec2(-1);
            vec2 t = (xz - uFieldOrigin) / uFieldTile;
            ivec2 c = ivec2(floor(t));
            int i = c.y * uFieldColumns + c.x;
            if (c.x < 0 || c.y < 0 || c.x >= uFieldColumns || i >= uFieldCount) return ivec2(-1);
            uvec4 e = texelFetch(uFieldTiles, ivec2(i, 0), 0);
            if (e.b == 0u) return ivec2(-1);
            vec2 f = fract(t);
            inside = smoothstep(0.0, 0.08, min(min(f.x, 1.0 - f.x), min(f.y, 1.0 - f.y)));
            return ivec2(int(e.r), int(e.g));
        }

        // A field tile's layer as the material's weights: the overlay (R/G grass, B dirt, A road) and the slope (x) and cliff (y) weights.
        void fieldMask(int layer, inout vec4 map, inout vec4 w)
        {
            map = vec4(0.0);
            w = vec4(0.0);
            if (layer == 1) w.x = 1.0;
            else if (layer == 2) w.y = 1.0;
            else if (layer == 3) map.r = 1.0;
            else if (layer == 4) map.b = 1.0;
            else if (layer == 5) map.a = 1.0;
        }
        """;

    /// <summary>
    /// The ground displacement (GroundRelief, docs/render-terrain.md "Ground relief"): how far the ground is moved at a point, from the biome layers
    /// the material shows there. Only a layer with a height (its depth factor is not 0) moves it, by its height about the middle (half up, half down:
    /// what stands on the ground sits level with the bumps) times its depth factor and how much of the pixel it shows: the base layer, and with
    /// <c>uOverlayRelief</c> the grass, slope, dirt and road layers at that share (not the cliff), weighted by the biome blend. <c>reliefMove(p,
    /// false, ...)</c> is that coverage alone (the control stage's test).
    /// </summary>
    const string ReliefFunctions = ReliefDepth + """

        uniform bool uTextured;
        uniform bool uHasMaps;
        uniform int uMapState;
        uniform sampler2DArray uHeight;
        uniform sampler2D uParams;
        uniform usampler2D uCells;
        uniform sampler2D uBlendMap;
        uniform sampler2D uOverlay;
        uniform vec4 uRegion;
        uniform vec2 uCellGrid;
        uniform float uHalfWorld;
        uniform float uDisplace;       // world units from the lowest point to the highest, centred on the ground; 0 off
        uniform float uDisplaceEnd;    // GroundRelief.DisplaceDistance: moved in full to 60% of it, none from it
        uniform float uBroadCut;       // GroundRelief.BroadCut: the displacement leaves out shapes wider than this (world units; 0 keeps all)
        uniform float uPixelScale;     // pixels per radian of the picture (TerrainPixelScale)
        uniform float uOverlayRelief;  // GroundRelief.OverlayRelief: the grass, slope, dirt and road layers' share of relief (0: the base layer alone)
        uniform float uTessDetail;     // GroundRelief.TessDetail: the segments' length divided by it
        uniform vec3 uEye;

        // Segments of at least TessMinEdge, or TessPixelAngle times the distance (both over uTessDetail).
        const float TessMinEdge = 0.6, TessPixelAngle = 0.004, TessMax = 64.0;

        vec4 reliefP(uint b, int k) { return texelFetch(uParams, ivec2(k, int(b)), 0); }

        // One layer's term of reliefMove's ground: its share of the pixel times its depth factor, times its height about the middle (height) or not. The height is
        // read at the level whose texels are half a segment apart (segment: the mesh's spacing there, world units; 0 the finest), so what the mesh
        // cannot carry is left out rather than aliased into spikes.
        float reliefLayer(vec2 xz, float layer, vec2 scale, float share, bool height, float segment)
        {
            if (share <= 0.0) return 0.0;
            float depth = reliefDepth(layer, scale);
            if (depth <= 0.0) return 0.0;   // flat: no relief (no normal map)
            if (!height) return share * depth;
            float texelsPerUnit = 0.5 * (scale.x + scale.y) * float(textureSize(uHeight, 0).x) / 5000.0;
            vec3 c = vec3(xz / 5000.0 * scale, layer);
            float lod = segment > 0.0 ? max(0.0, log2(2.0 * segment * texelsPerUnit)) : 0.0;
            // The broad shapes left out (the height less its level whose texels are half the cut): what stands on the ground (the characters walk on the
            // undisplaced surface) is not swallowed by a swell; the bumps and grain stay.
            float broad = uBroadCut > 0.0 ? textureLod(uHeight, c, max(0.0, log2(0.5 * uBroadCut * texelsPerUnit))).r : 0.5;
            return share * depth * (textureLod(uHeight, c, lod).r - broad);
        }

        // The relief at p (one pass for both, one blend lookup and one normal): ground, how far the ground's layers lift it (upward; reliefLayer), and
        // cliff, how far the cliff layer moves it along the ground's normal n, from its two vertical projections blended as the material blends them
        // (a texel's height is the same however the texture is laid: cracks stay low), each by how much of the pixel it shows and the biome blend.
        // height false: those coverages alone (the vertex stage's test for the control stage). absorb: the blended rain absorbance (height true).
        void reliefMove(vec3 p, bool height, float segment, out float ground, out float cliff, out float cliffCover, out vec3 n, out float absorb)
        {
            ground = 0.0;
            cliff = 0.0;
            cliffCover = 0.0;
            absorb = 0.5;
            n = terrainNormal(p.xz);
            if (!uTextured) return;
            vec2 xz = p.xz;
            vec2 world01 = (xz + uHalfWorld) / (2.0 * uHalfWorld);
            ivec2 cell = clamp(ivec2(floor(world01 * uCellGrid)), ivec2(0), ivec2(uCellGrid) - 1);
            uvec4 slots = texelFetch(uCells, ivec2(cell.x * 2, cell.y), 0);
            uint slot4 = texelFetch(uCells, ivec2(cell.x * 2 + 1, cell.y), 0).r;
            vec4 weights = textureLod(uBlendMap, world01, 0.0);
            float rest = max(0.0, 1.0 - dot(weights, vec4(1.0)));
            vec4 overlay = vec4(0.0);
            if (uHasMaps && uMapState == 2)
            {
                overlay = textureLod(uOverlay, fract((xz + uHalfWorld) * uRegion.zw), 0.0);
                overlay.r = max(overlay.r, overlay.g);
            }
            float slope = 1.0 - n.y;
            vec2 cb = max(abs(normalize(n.xz + vec2(1e-5))) - 0.2, vec2(0.0)) * 7.0;
            cb *= cb;
            cb /= max(cb.x + cb.y, 1e-5);
            if (n.y > 0.995) cb = vec2(0.5);
            float inside;
            ivec2 field = fieldTile(xz, inside);
            if (field.x >= 0) { slots = uvec4(uint(field.x), 255u, 255u, 255u); slot4 = 255u; weights = vec4(1.0, 0.0, 0.0, 0.0); rest = 0.0; }
            vec2 uv = xz / 5000.0;
            float texels = float(textureSize(uHeight, 0).x);
            float total = 0.0, sumAbsorb = 0.0;
            for (int k = 0; k < 5; k++)
            {
                uint b = k < 4 ? slots[k] : slot4;
                float wk = k < 4 ? weights[k] : rest;
                if (b >= 254u || wk < 0.004) continue;
                total += wk;
                vec4 map = overlay;
                vec4 smin = reliefP(b, 5), smax = reliefP(b, 6), sblend = reliefP(b, 7);
                vec4 w = smoothstep(smin - sblend, smin, vec4(slope)) * smoothstep(smax + sblend, smax, vec4(slope));
                if (field.x >= 0) fieldMask(field.y, map, w);
                // What each layer shows, in the material's order: base, grass, slope, dirt, road, the cliff over all.
                float top = 1.0 - w.y, aboveDirt = top * (1.0 - map.a), aboveSlope = aboveDirt * (1.0 - map.b);
                vec4 la = reliefP(b, 0), lb = reliefP(b, 1), sA = reliefP(b, 2), sB = reliefP(b, 3), sC = reliefP(b, 4);
                if (height)
                {
                    // Same rain absorbance blend as Fragment biome(), so PatchEvaluation's puddle surface matches wetGround's fill.
                    vec4 ab0 = reliefP(b, 11), ab1 = reliefP(b, 12);
                    float ab = mix(ab0.x, ab0.w, map.r);
                    ab = mix(ab, ab0.y, w.x);
                    ab = mix(ab, ab1.x, map.b);
                    ab = mix(ab, ab1.y, map.a);
                    sumAbsorb += wk * mix(ab, ab0.z, w.y);
                }
                if (top > 0.0)
                {
                    float sum = reliefLayer(xz, la.x, sB.xy, aboveSlope * (1.0 - w.x) * (1.0 - map.r), height, segment);
                    if (uOverlayRelief > 0.0)
                        sum += reliefLayer(xz, la.w, sB.zw, uOverlayRelief * aboveSlope * (1.0 - w.x) * map.r, height, segment)
                            + reliefLayer(xz, la.y, sA.xy, uOverlayRelief * aboveSlope * w.x, height, segment)
                            + reliefLayer(xz, lb.x, sC.xy, uOverlayRelief * aboveDirt * map.b, height, segment)
                            + reliefLayer(xz, lb.y, sC.zw, uOverlayRelief * top * map.a, height, segment);
                    ground += wk * sum * lb.w;   // the biome's relief factor (GroundRelief.BiomeDepth)
                }
                if (w.y <= 0.0) continue;
                cliffCover += wk * w.y;
                float depth = reliefDepth(la.z, sA.zw) * uCliffScale * lb.w;
                if (depth <= 0.0) continue;
                if (!height) { cliff += wk * w.y * depth; continue; }
                vec4 distort = reliefP(b, 10);
                float vert = 1.0 - p.y / 5000.0 + (cos(p.x * distort.x) + cos(p.z * distort.x)) * distort.y;
                // reliefLayer's level: texels half a segment apart.
                float lod = segment > 0.0 ? max(0.0, log2(2.0 * segment * 0.5 * (sA.z + sA.w) * texels / 5000.0)) : 0.0;
                float hx = textureLod(uHeight, vec3(vec2(uv.y, vert) * sA.zw, la.z), lod).r;
                float hz = textureLod(uHeight, vec3(vec2(uv.x, vert) * sA.zw, la.z), lod).r;
                cliff += wk * w.y * depth * (cb.x * hx + cb.y * hz - 0.5);
            }
            if (total > 0.0) { ground *= inside / total; cliff *= inside / total; cliffCover *= inside / total; if (height) absorb = sumAbsorb / total; }
        }

        // Cliff-layer weight (w.y) of the dominant resident biome at xz for slope: keeps steep sand dunes out of rock-cliff strata and displacement.
        float dominantCliffWeight(vec2 xz, float slope)
        {
            if (!uTextured) return 0.0;
            float inside;
            ivec2 field = fieldTile(xz, inside);
            if (field.x >= 0) return field.y == 2 ? inside : 0.0;

            vec2 w01 = clamp((xz + uHalfWorld) / (2.0 * uHalfWorld), 0.0, 0.999999);
            ivec2 cell = clamp(ivec2(floor(w01 * uCellGrid)), ivec2(0), ivec2(uCellGrid) - 1);
            uvec4 slots = texelFetch(uCells, ivec2(cell.x * 2, cell.y), 0);
            uint slot4 = texelFetch(uCells, ivec2(cell.x * 2 + 1, cell.y), 0).r;
            vec4 weights = textureLod(uBlendMap, w01, 0.0);
            float rest = max(0.0, 1.0 - dot(weights, vec4(1.0)));

            uint best = 255u;
            float bestW = 0.0;
            if (slots.x < 254u && weights.x > bestW) { best = slots.x; bestW = weights.x; }
            if (slots.y < 254u && weights.y > bestW) { best = slots.y; bestW = weights.y; }
            if (slots.z < 254u && weights.z > bestW) { best = slots.z; bestW = weights.z; }
            if (slots.w < 254u && weights.w > bestW) { best = slots.w; bestW = weights.w; }
            if (slot4 < 254u && rest > bestW) { best = slot4; bestW = rest; }
            if (best >= 254u) best = slot4 < 254u ? slot4 : slots.x;
            if (best >= 254u) return 0.0;

            vec4 smin = reliefP(best, 5), smax = reliefP(best, 6), sblend = reliefP(best, 7);
            return smoothstep(smin.y - sblend.y, smin.y, slope) * smoothstep(smax.y + sblend.y, smax.y, slope);
        }
        """;

    /// <summary>
    /// The steep cliffside relief's fade at a tessellated patch's sides that border a plain patch (<see cref="PatchSeams"/>): 0 on such a side, so
    /// both patches meet on the same unsplit, unraised edge, rising to 1 one grid cell inside. <c>uEdges</c>: bits 1 -X, 2 +X, 4 -Z, 8 +Z, plus 16 x
    /// the drawn part (0 the whole node, 1..4 a quarter).
    /// </summary>
    const string SeamFunctions = """

        uniform float uEdges;
        float seamFade(vec2 xz, vec4 node)
        {
            int e = int(uEdges + 0.5);
            int sides = e & 15;
            if (sides == 0) return 1.0;

            int part = e >> 4;
            float s = part == 0 ? node.z : node.z * 0.5;
            vec2 lo = node.xy + (part == 0 ? vec2(0.0) : vec2(float((part - 1) & 1), float((part - 1) >> 1)) * s);
            vec2 hi = lo + vec2(s);
            float cell = node.z / node.w;
            float nearest = 1e30;
            if ((sides & 1) != 0) nearest = min(nearest, xz.x - lo.x);
            if ((sides & 2) != 0) nearest = min(nearest, hi.x - xz.x);
            if ((sides & 4) != 0) nearest = min(nearest, xz.y - lo.y);
            if ((sides & 8) != 0) nearest = min(nearest, hi.y - xz.y);
            return clamp((nearest - 0.01 * cell) / cell, 0.0, 1.0);
        }
        """;

    /// <summary>
    /// <see cref="PatchVertex"/> for the tessellated patches: the same morphed grid point, to the control stage (no clip position), plus a steep
    /// mountain factor (<c>vcMountain</c>) so steep walls tessellate independently of flat ground.
    /// </summary>
    public const string PatchVertexTess = "#version 330 core\n" + HeightFunctions + ReliefFunctions + SeamFunctions + """

        layout(location = 0) in vec2 aGrid;
        uniform vec4 uNode;
        uniform vec2 uMorph;
        layout(location = 0) out vec3 vcWorld;
        layout(location = 1) out float vcCover;      // whether ground relief lies here (reliefMove's coverage)
        layout(location = 2) out float vcMountain;   // steep cliffside factor (0 on flat terrain, 1 on steep faces)
        void main()
        {
            vec2 p = uNode.xy + aGrid * (uNode.z / uNode.w);
            float h = terrainHeight(p);
            float d = distance(vec3(p.x, h, p.y), uEye);
            float k = uMorph.x >= 1e30 ? 0.0 : clamp((d - uMorph.x) / (uMorph.y - uMorph.x), 0.0, 1.0);
            vec2 off = mod(aGrid, 2.0);
            if (k > 0.0 && (off.x != 0.0 || off.y != 0.0))
            {
                p = uNode.xy + (aGrid - off * k) * (uNode.z / uNode.w);
                h = terrainHeight(p);
            }
            vcWorld = vec3(p.x, h, p.y);
            float ground, cliff, cliffCover = 0.0, absorb;
            vec3 n;
            bool ranRelief = false;
            vcCover = 0.0;
            if (uDisplace > 0.0 && distance(vcWorld, uEye) < uDisplaceEnd + 50.0)
            {
                reliefMove(vcWorld, false, 0.0, ground, cliff, cliffCover, n, absorb);
                vcCover = ground + cliff;
                ranRelief = true;
            }
            vcMountain = 0.0;
            if ((uCliffDisplace.x > 0.0 || uCliffExtra.x > 0.0) && uCliffDisplace.y > 0.0
                && distance(vcWorld, uEye) < uCliffDisplace.y + 160.0)
            {
                vec3 mn = ranRelief ? n : terrainNormal(vcWorld.xz);
                float slope = 1.0 - mn.y;
                float cw = ranRelief ? cliffCover : dominantCliffWeight(vcWorld.xz, slope);
                vcMountain = smoothstep(uCliffDisplace.z, uCliffDisplace.z + 0.16, slope) * cw * seamFade(vcWorld.xz, uNode);
            }
        }
        """;

    /// <summary>
    /// The control stage: each edge's level from the edge alone (its length, its midpoint's distance, whether relief or steep cliffside lies at its
    /// ends), so the two triangles sharing an edge split it alike and nothing cracks; 1 (not split) on flat ground beyond the displacement, or 0
    /// when outside the frustum or facing strictly away.
    /// </summary>
    public const string PatchControl = "#version 330 core\n" + HeightFunctions + ReliefFunctions + """

        layout(vertices = 3) out;
        layout(location = 0) in vec3 vcWorld[];
        layout(location = 1) in float vcCover[];
        layout(location = 2) in float vcMountain[];
        layout(location = 0) out vec3 teWorld[];
        uniform mat4 uViewProjection;

        // Whether the view projects in perspective: its clip w depends on the position (the camera's), not 1 everywhere (a sun cascade's ortho).
        bool isPerspective(mat4 vp) { return length(vec3(vp[0][3], vp[1][3], vp[2][3])) > 1e-3; }

        // Conservative frustum and steep-backface cull so off-screen or back-facing mountain triangles emit no subdivided geometry.
        bool patchCulled(bool isPersp)
        {
            if (uCliffDisplace.x <= 0.0 && uCliffExtra.x <= 0.0 && uDisplace <= 0.0) return false;
            vec4 c0 = uViewProjection * vec4(vcWorld[0], 1.0);
            vec4 c1 = uViewProjection * vec4(vcWorld[1], 1.0);
            vec4 c2 = uViewProjection * vec4(vcWorld[2], 1.0);
            float pad = max(max(uCliffDisplace.x, uDisplace) * 18.0, 80.0);
            if (c0.w > 0.0 && c1.w > 0.0 && c2.w > 0.0)
            {
                if (c0.x < -c0.w - pad && c1.x < -c1.w - pad && c2.x < -c2.w - pad) return true;
                if (c0.x >  c0.w + pad && c1.x >  c1.w + pad && c2.x >  c2.w + pad) return true;
                if (c0.y < -c0.w - pad && c1.y < -c1.w - pad && c2.y < -c2.w - pad) return true;
                if (c0.y >  c0.w + pad && c1.y >  c1.w + pad && c2.y >  c2.w + pad) return true;
            }
            if (isPersp && max(vcMountain[0], max(vcMountain[1], vcMountain[2])) > 0.5)
            {
                vec3 n0 = terrainNormal(vcWorld[0].xz);
                vec3 n1 = terrainNormal(vcWorld[1].xz);
                vec3 n2 = terrainNormal(vcWorld[2].xz);
                if (dot(n0, normalize(uEye - vcWorld[0])) < -0.50
                    && dot(n1, normalize(uEye - vcWorld[1])) < -0.50
                    && dot(n2, normalize(uEye - vcWorld[2])) < -0.50)
                    return true;
            }
            return false;
        }

        // The ridge refinement (GroundRelief.CliffRidgeRefinePixels): how far the terrain leaves the straight edge (at its quarters and middle), in pixels; a split in n
        // takes a smooth curve's deviation down by about n², so the level is the root of that over the tolerance.
        float refineEdge(vec3 a, vec3 b, float d, float tolPx)
        {
            if (tolPx <= 0.0) return 1.0;
            float dev = 0.0;
            for (int k = 1; k <= 3; k++)
            {
                vec3 q = mix(a, b, float(k) * 0.25);
                dev = max(dev, abs(terrainHeight(q.xz) - q.y));
            }
            float pScale = uPixelScale > 10.0 ? uPixelScale : 1100.0;
            return clamp(sqrt(dev * pScale / max(d, 1.0) / tolPx), 1.0, 16.0);
        }

        // An edge's level from the edge alone (its ends, length, distance), so both triangles sharing it split it alike: ground relief where
        // displaced, steep mountain cliffside and ridge refinement on steep faces.
        float edgeLevel(int i, int j)
        {
            vec3 a = vcWorld[i], b = vcWorld[j];
            vec3 mid = (a + b) * 0.5;
            float d = distance(mid, uEye);
            float level = 1.0;
            if (uDisplace > 0.0 && d < uDisplaceEnd && max(vcCover[i], vcCover[j]) > 0.0)
                level = max(level, clamp(distance(a, b) * uTessDetail / max(TessMinEdge, d * TessPixelAngle), 1.0, TessMax));

            float mEdge = max(vcMountain[i], vcMountain[j]);
            if (mEdge > 0.0 && uCliffDisplace.y > 0.0 && d < uCliffDisplace.y)
            {
                float mFade = 1.0 - smoothstep(0.60 * uCliffDisplace.y, uCliffDisplace.y, d);
                if (uCliffExtra.x > 0.0)
                    level = max(level, mix(1.0, refineEdge(a, b, d, uCliffExtra.x), mEdge * mix(0.25, 1.0, mFade)));
                if (uCliffDisplace.x > 0.0 && mFade > 0.0)
                {
                    float mDetail = max(uCliffDisplace.w, 0.15);
                    float seg = max(0.85, d * 0.0048) / mDetail;
                    vec3 mn = terrainNormal(mid.xz);
                    float ndv = abs(dot(mn, normalize(uEye - mid)));
                    float silBoost = mix(1.40, 0.90, smoothstep(0.0, 0.55, ndv));
                    float mDisp = clamp((distance(a, b) / seg) * silBoost * mix(0.35, 1.0, mFade) * mEdge, 1.0, 32.0);
                    level = max(level, mDisp);
                }
            }
            return level;
        }

        void main()
        {
            teWorld[gl_InvocationID] = vcWorld[gl_InvocationID];
            if (gl_InvocationID == 0)
            {
                bool isPersp = isPerspective(uViewProjection);
                if (patchCulled(isPersp))
                {
                    gl_TessLevelOuter[0] = 0.0;
                    gl_TessLevelOuter[1] = 0.0;
                    gl_TessLevelOuter[2] = 0.0;
                    gl_TessLevelInner[0] = 0.0;
                }
                else
                {
                    // Outer level i is the edge facing control point i (where its coordinate is 0).
                    float e0 = edgeLevel(1, 2), e1 = edgeLevel(2, 0), e2 = edgeLevel(0, 1);
                    gl_TessLevelOuter[0] = e0;
                    gl_TessLevelOuter[1] = e1;
                    gl_TessLevelOuter[2] = e2;
                    gl_TessLevelInner[0] = max(e0, max(e1, e2));
                }
            }
        }
        """;

    /// <summary>
    /// The evaluation stage: the point on the flat triangle (the base surface is interpolated, not sampled again, so an unraised split edge is the
    /// plain patch's edge), moved by the ground's height near the eye and by steep cliffside relief out to <c>uCliffDisplace.y</c>. Its outputs are
    /// the patch vertex stage's, so the terrain's fragment stage is unchanged.
    /// </summary>
    public const string PatchEvaluation = "#version 330 core\n" + HeightFunctions + PuddleHollowFunctions + AtmosphereShaders.WetNoiseFunctions + ReliefFunctions + TrailFunctions + SeamFunctions + """

        layout(triangles, fractional_odd_spacing, ccw) in;
        layout(location = 0) in vec3 teWorld[32];   // gl_MaxPatchVertices, written out: InterfaceLocations sizes every array it reads
        uniform mat4 uViewProjection;
        uniform vec4 uNode;
        uniform float uTrailMesh;      // 1: the mesh carries the trails (displaced with no parallax to march them); the prepass runs this stage too
        uniform vec4 uWeatherWet;      // WeatherSurfaces: x wetness
        uniform float uWetWorld;       // 1: puddles on wet ground
        uniform float uWaterHeight;    // puddles only stand above the water line
        out vec3 vWorld;
        out vec3 vNormal;
        out vec2 vCliffBlend;
        invariant gl_Position;

        // The marks at xz, averaged over the mesh's spacing there: what it cannot carry is left out rather than aliased into spikes.
        float trailMesh(vec2 xz, float segment)
        {
            float s = 0.5 * segment;
            float sum = trailHeightAt(xz + vec2(s, s)) + trailHeightAt(xz + vec2(-s, s)) + trailHeightAt(xz + vec2(s, -s)) + trailHeightAt(xz - vec2(s, s));
            return 0.25 * sum * trailEdge(xz);
        }

        // Fast single-dominant-biome cliff relief plus geological strata for steep walls beyond uDisplaceEnd.
        float mountainCliffRelief(vec3 p, vec3 n, float segment)
        {
            if (!uTextured) return 0.0;
            vec2 xz = p.xz;
            vec2 w01 = clamp((xz + uHalfWorld) / (2.0 * uHalfWorld), 0.0, 0.999999);
            ivec2 cell = clamp(ivec2(floor(w01 * uCellGrid)), ivec2(0), ivec2(uCellGrid) - 1);
            uvec4 slots = texelFetch(uCells, ivec2(cell.x * 2, cell.y), 0);
            uint slot4 = texelFetch(uCells, ivec2(cell.x * 2 + 1, cell.y), 0).r;
            vec4 weights = textureLod(uBlendMap, w01, 0.0);
            float rest = max(0.0, 1.0 - dot(weights, vec4(1.0)));

            uint best = 255u;
            float bestW = 0.0;
            if (slots.x < 254u && weights.x > bestW) { best = slots.x; bestW = weights.x; }
            if (slots.y < 254u && weights.y > bestW) { best = slots.y; bestW = weights.y; }
            if (slots.z < 254u && weights.z > bestW) { best = slots.z; bestW = weights.z; }
            if (slots.w < 254u && weights.w > bestW) { best = slots.w; bestW = weights.w; }
            if (slot4 < 254u && rest > bestW) { best = slot4; bestW = rest; }
            if (best >= 254u) best = slot4 < 254u ? slot4 : slots.x;
            if (best >= 254u) return 0.0;

            float slope = 1.0 - n.y;
            vec4 smin = reliefP(best, 5), smax = reliefP(best, 6), sblend = reliefP(best, 7);
            float cliffW = smoothstep(smin.y - sblend.y, smin.y, slope) * smoothstep(smax.y + sblend.y, smax.y, slope);
            if (cliffW <= 0.0) return 0.0;

            float hDisp = cliffStrata(p, segment) * 0.70;
            vec4 la = reliefP(best, 0);
            vec4 lb = reliefP(best, 1);
            vec4 sA = reliefP(best, 2);
            vec4 distort = reliefP(best, 10);
            float cliffScale = uCliffScale > 0.0 ? uCliffScale : 1.0;
            float biomeFactor = lb.w > 0.0 ? lb.w : 1.0;
            float depth = reliefDepth(la.z, sA.zw) * cliffScale * biomeFactor;
            if (depth <= 0.0) return hDisp * cliffW;

            vec2 cb = max(abs(normalize(n.xz + vec2(1e-5))) - 0.2, vec2(0.0)) * 7.0;
            cb *= cb;
            cb /= max(cb.x + cb.y, 1e-5);
            if (n.y > 0.995) cb = vec2(0.5);

            float texels = float(textureSize(uHeight, 0).x);
            vec2 uv = xz / 5000.0;
            float vert = 1.0 - p.y / 5000.0 + (cos(p.x * distort.x) + cos(p.z * distort.x)) * distort.y;
            float lod = segment > 0.0 ? max(0.0, log2(1.35 * segment * 0.5 * (sA.z + sA.w) * texels / 5000.0)) : 0.0;
            float hx = cb.x > 0.01 ? textureLod(uHeight, vec3(vec2(uv.y, vert) * sA.zw, la.z), lod).r : 0.5;
            float hz = cb.y > 0.01 ? textureLod(uHeight, vec3(vec2(uv.x, vert) * sA.zw, la.z), lod).r : 0.5;
            return (hDisp + max(depth, 0.85) * (cb.x * hx + cb.y * hz - 0.5) * 1.45) * cliffW;
        }

        void main()
        {
            vec3 p = gl_TessCoord.x * teWorld[0] + gl_TessCoord.y * teWorld[1] + gl_TessCoord.z * teWorld[2];
            vec3 mtnN = vec3(0.0, 1.0, 0.0);
            float mW = 0.0;
            bool mtnActive = (uCliffDisplace.x > 0.0 || uCliffExtra.x > 0.0) && uCliffDisplace.y > 0.0;
            if (mtnActive)
            {
                mtnN = terrainNormal(p.xz);
                float slope = 1.0 - mtnN.y;
                float rawW = smoothstep(uCliffDisplace.z, uCliffDisplace.z + 0.16, slope) * seamFade(p.xz, uNode);
                mW = rawW > 0.0 ? rawW * dominantCliffWeight(p.xz, slope) : 0.0;
            }
            // The ridge refinement: the new point on the terrain, not on the flat triangle (an unsplit edge keeps its ends: the neighbours meet there).
            if (mtnActive && uCliffExtra.x > 0.0 && mW > 0.0) p.y = mix(p.y, terrainHeight(p.xz), mW);
            vNormal = p;   // the undisplaced point: the material's coordinates are read there, so the texture stays on the moved surface (Fragment's texWorld)
            float d = distance(p, uEye), fade = 1.0 - smoothstep(0.6 * uDisplaceEnd, uDisplaceEnd, d);
            bool didGround = false;
            // The mesh's spacing here (PatchControl's edge levels): the height is read no finer than it can carry.
            if (uDisplace > 0.0 && fade > 0.0)
            {
                didGround = true;
                float segment = max(TessMinEdge, d * TessPixelAngle) / uTessDetail;
                // From the flat triangle's point: the ground's upward, the cliff's along the ground's normal (its height runs up the face).
                float ground, cliff, cliffCover, absorb;
                vec3 n;
                reliefMove(p, true, segment, ground, cliff, cliffCover, n, absorb);
                float cliffMul = uDisplace * fade;
                float extraStrata = 0.0;
                float localCliff = mW > 0.0 ? smoothstep(uCliffDisplace.z, uCliffDisplace.z + 0.16, 1.0 - n.y) * cliffCover * seamFade(p.xz, uNode) : 0.0;
                if (uCliffDisplace.x > 0.0 && localCliff > 0.0 && d < uCliffDisplace.y)
                {
                    float mFade = 1.0 - smoothstep(0.60 * uCliffDisplace.y, uCliffDisplace.y, d);
                    cliffMul = max(cliffMul, uCliffDisplace.x * localCliff * mFade);
                    extraStrata = cliffStrata(p, segment) * 0.70 * uCliffDisplace.x * localCliff * mFade;
                }
                float dispY = ground * uDisplace * fade;
                if (uTrailMesh > 0.0) dispY += trailMesh(vNormal.xz, segment) * fade;
                // Wet world puddles fill the displaced mesh's troughs strictly inside open water (matching wetGround's +/-0.3 hollow clamp and 30 cm
                // outline): a point under the water's level rises to it, one above keeps its height, so crests stand out of the water and dry ground
                // and soaked rims keep 100% of their tessellated relief.
                if (uWetWorld > 0.5 && uWeatherWet.x > 0.2)
                {
                    float even = smoothstep(0.975, 0.997, n.y);
                    float shown = 1.0 - smoothstep(1200.0, 3000.0, d);
                    float shore = smoothstep(uWaterHeight + 2.0, uWaterHeight + 4.0, p.y);
                    if (even > 0.0 && shown > 0.0 && shore > 0.0)
                    {
                        float baseOver = wetPuddleBase(p.xz, even, absorb, uWeatherWet.x, puddleHollow(p.xz));
                        float outline = 0.1 * (wetNoise(vec3(p.x, 0.0, p.z) / 3.0) - 0.5) * (1.0 - smoothstep(1.5, 3.0, segment));
                        float over = baseOver - outline + clamp(-dispY / 1.5, -0.3, 0.3);
                        float water = smoothstep(0.02, 0.08, over);
                        if (water > 0.0)
                        {
                            float waterDisp = clamp(baseOver * 1.5, -0.45, 0.45) * fade;
                            dispY = mix(dispY, max(dispY, waterDisp), water * shown * shore);
                        }
                    }
                }
                float cliffCap = max(uDisplace, uCliffDisplace.x) * 1.4;
                p += vec3(0.0, dispY, 0.0) + n * clamp(cliff * cliffMul + extraStrata, -cliffCap, cliffCap);
            }
            if (!didGround && uCliffDisplace.x > 0.0 && mW > 0.0 && d < uCliffDisplace.y)
            {
                float mFade = 1.0 - smoothstep(0.60 * uCliffDisplace.y, uCliffDisplace.y, d);
                if (mFade > 0.0)
                {
                    float mSeg = max(0.85, d * 0.0048) / max(uCliffDisplace.w, 0.15);
                    float mc = mountainCliffRelief(p, mtnN, mSeg);
                    float shift = clamp(mc * uCliffDisplace.x, -uCliffDisplace.x * 1.4, uCliffDisplace.x * 1.4) * mW * mFade;
                    p += mtnN * shift;
                }
            }
            vWorld = p;
            vCliffBlend = vec2(0.5);
            gl_Position = uViewProjection * vec4(p, 1.0);
        }
        """;

    /// <summary>
    /// The ground trails' read (<see cref="TerrainTrailRenderer"/>, docs/render-terrain.md "Ground trails"), for the evaluation stage and the colour
    /// programs built with <c>TERRAIN_TRAILS</c>: a height in a world-anchored toroidal window round the eye.
    /// </summary>
    const string TrailFunctions = """

        uniform sampler2D uTrails;     // the marks' height: 0 untouched, -1 pressed in full, above 0 a rim; texel = world mod side
        uniform vec4 uTrailWindow;     // the window's centre x, z, half its side, 1 / its side
        uniform float uTrailDepth;     // a full mark's depth in world units
        uniform sampler2D uTrailsFine; // the fine image: x the height, y 1 where a mark was recorded; its window below (half 0: none)
        uniform vec4 uTrailFineWindow;
        uniform sampler2D uTrailCells; // TerrainTrailRenderer's grid: 1 in the cells (2 units) a stamp wrote to, each coarser level the largest of its four; addressed as uTrails

        // The fine image at uv (a cubic B-spline through four bilinear reads, so no texel shows in the normals the marks give).
        vec2 trailFineAt(vec2 uv)
        {
            vec2 size = vec2(textureSize(uTrailsFine, 0));
            vec2 x = uv * size - 0.5;
            vec2 i = floor(x);
            vec2 f = x - i;
            vec2 w0 = (1.0 - f) * (1.0 - f) * (1.0 - f) / 6.0;
            vec2 w1 = (4.0 - 6.0 * f * f + 3.0 * f * f * f) / 6.0;
            vec2 w2 = (1.0 + 3.0 * f + 3.0 * f * f - 3.0 * f * f * f) / 6.0;
            vec2 w3 = f * f * f / 6.0;
            vec2 g0 = w0 + w1, g1 = w2 + w3;
            vec2 h0 = (i - 0.5 + w1 / g0) / size, h1 = (i + 1.5 + w3 / g1) / size;
            return g0.y * (g0.x * textureLod(uTrailsFine, vec2(h0.x, h0.y), 0.0).rg + g1.x * textureLod(uTrailsFine, vec2(h1.x, h0.y), 0.0).rg)
                 + g1.y * (g0.x * textureLod(uTrailsFine, vec2(h0.x, h1.y), 0.0).rg + g1.x * textureLod(uTrailsFine, vec2(h1.x, h1.y), 0.0).rg);
        }

        // The marks' height at xz in world units (the repeat sampler wraps it): the coarse image, with the fine one over it where it has recorded a mark, fading out at its window's edge.
        // The coarse image through the same cubic B-spline as the fine one: read bilinearly its 0.25-unit texels show as stairs along a mark's outline.
        float trailCoarseAt(vec2 uv)
        {
            vec2 size = vec2(textureSize(uTrails, 0));
            vec2 p = uv * size - 0.5, i = floor(p), f = p - i;
            vec2 w0 = (1.0 - f) * (1.0 - f) * (1.0 - f) / 6.0, w1 = (4.0 - 6.0 * f * f + 3.0 * f * f * f) / 6.0;
            vec2 w3 = f * f * f / 6.0, w2 = 1.0 - w0 - w1 - w3;
            vec2 g0 = w0 + w1, g1 = w2 + w3;
            vec2 h0 = (i - 1.0 + w1 / g0 + 0.5) / size, h1 = (i + 1.0 + w3 / g1 + 0.5) / size;
            return g0.y * (g0.x * textureLod(uTrails, vec2(h0.x, h0.y), 0.0).r + g1.x * textureLod(uTrails, vec2(h1.x, h0.y), 0.0).r)
                 + g1.y * (g0.x * textureLod(uTrails, vec2(h0.x, h1.y), 0.0).r + g1.x * textureLod(uTrails, vec2(h1.x, h1.y), 0.0).r);
        }

        float trailHeightAt(vec2 xz)
        {
            float h = trailCoarseAt(xz * uTrailWindow.w);
            if (uTrailFineWindow.z > 0.0)
            {
                vec2 d = abs(xz - uTrailFineWindow.xy);
                float inside = 1.0 - smoothstep(0.8 * uTrailFineWindow.z, 0.95 * uTrailFineWindow.z, max(d.x, d.y));
                if (inside > 0.0)
                {
                    vec2 f = trailFineAt(xz * uTrailFineWindow.w);
                    h = mix(h, f.x, clamp(f.y, 0.0, 1.0) * inside);
                }
            }
            return h * uTrailDepth;
        }

        // 1 inside the window, fading to 0 at its edge: the strips the window is about to clear are never shown.
        // Whether a mark may lie within reach (world units) of xz: one filtered read at the grid's level whose cells are at least twice the reach
        // wide, so the four cells read cover it (a cell that weighs nothing is half a cell away at least).
        bool trailWithin(vec2 xz, float reach)
        {
            float level = clamp(ceil(log2(max(reach, 1.0))), 0.0, 8.0);
            return textureLod(uTrailCells, xz * uTrailWindow.w, level).r > 0.0;
        }

        float trailEdge(vec2 xz)
        {
            vec2 d = abs(xz - uTrailWindow.xy);
            return 1.0 - smoothstep(0.9 * uTrailWindow.z, uTrailWindow.z, max(d.x, d.y));
        }
        """;

    /// <summary>
    /// Plain meshes drawn with the terrain material (TERRAIN-mode map features, the game's <c>Feature_Terrain_DX11</c>; docs/formats/foliage.md,
    /// "TERRAIN-mode meshes"). The cliff projection weights are made per vertex from the mesh normal, and a surface facing up (normal.y above 0.9)
    /// takes the (z, height) projection alone, as the game's feature vertex program does. Instanced: the placement's rows at <see
    /// cref="MeshInstanceLocation"/>, row 0's w the feature's biome row (read by <see cref="MeshFragment"/>; the w row of a placement only reaches
    /// the position's unused w).
    /// </summary>
    public const string MeshVertex = """
        #version 330 core
        layout(location = 0) in vec3 aPosition;
        layout(location = 1) in vec3 aNormal;
        layout(location = 7) in vec4 aModel0;
        layout(location = 8) in vec4 aModel1;
        layout(location = 9) in vec4 aModel2;
        layout(location = 10) in vec4 aModel3;
        uniform mat4 uViewProjection;
        out vec3 vWorld;
        out vec3 vTexWorld;
        out vec3 vNormal;
        out vec2 vCliffBlend;
        flat out int vFeatureBiome;
        flat out float vFade;
        flat out float vRockBand;
        void main()
        {
            mat4 model = mat4(vec4(aModel0.xyz, 0.0), vec4(aModel1.xyz, 0.0), vec4(aModel2.xyz, 0.0), aModel3);   // the placement of the map feature
            vFeatureBiome = int(aModel0.w);
            vFade = aModel1.w;   // the foliage cull's dither threshold for a rock crossfading with its impostor (0: none; a placement's row 1 w is otherwise 0)
            vRockBand = aModel2.w;   // per-rock terrain-object blend band height from the foliage cull (0: fallback to TOB_ROCK_HEIGHT; < 0: none)
            vWorld = (model * vec4(aPosition, 1.0)).xyz;
            vTexWorld = vWorld;
            vNormal = transpose(inverse(mat3(model))) * aNormal;
            vec3 n = normalize(vNormal);
            vec2 cb = max(abs(normalize(n.xz + vec2(1e-6))) - 0.2, vec2(0.0)) * 7.0;
            cb *= cb;
            cb /= max(cb.x + cb.y, 1e-6);
            if (n.y > 0.9) cb = vec2(1.0, 0.0);
            vCliffBlend = cb;
            gl_Position = uViewProjection * vec4(vWorld, 1.0);
        }
        """;

    /// <summary>
    /// First of the four locations the instanced depth path reads a placement's rows from (the meshes use 0 to 6).
    /// </summary>
    public const int MeshInstanceLocation = 7;

    /// <summary>
    /// <see cref="MeshVertex"/>'s position for the shadow map, the placement per instance instead of <c>uModel</c> (the
    /// TERRAIN-mode meshes' casters drawn instanced; the arithmetic is the uniform form's, so the map is the same).
    /// </summary>
    public const string MeshInstancedDepthVertex = """
        #version 330 core
        layout(location = 0) in vec3 aPosition;
        layout(location = 7) in vec4 aModel0;
        layout(location = 8) in vec4 aModel1;
        layout(location = 9) in vec4 aModel2;
        layout(location = 10) in vec4 aModel3;
        uniform mat4 uViewProjection;
        void main()
        {
            mat4 model = mat4(aModel0, aModel1, aModel2, aModel3);
            vec3 world = (model * vec4(aPosition, 1.0)).xyz;
            gl_Position = uViewProjection * vec4(world, 1.0);
        }
        """;

    /// <summary>
    /// <see cref="MeshVertex"/> for the tessellated TERRAIN-mode meshes (RockSmoothing, docs/render-terrain.md "Rocks"), to the control stage (no
    /// clip position): also the welded geometry normal the triangles curve and displace along, stored in the tangent slot with <c>w</c> round
    /// <c>RockSmoothing.Tag</c> (distinct from 0 and +/-1), the rock's thickness and edge length there (RockRoom), and a deterministic biome row for
    /// rock relief.
    /// </summary>
    public const string MeshVertexTess = """
        #version 330 core
        layout(location = 0) in vec3 aPosition;
        layout(location = 1) in vec3 aNormal;
        layout(location = 3) in vec4 aTangent;
        layout(location = 7) in vec4 aModel0;
        layout(location = 8) in vec4 aModel1;
        layout(location = 9) in vec4 aModel2;
        layout(location = 10) in vec4 aModel3;
        uniform bool uTextured;
        uniform float uHalfWorld;
        uniform vec2 uCellGrid;
        uniform usampler2D uCells;
        uniform sampler2D uBlendMap;
        layout(location = 0) out vec3 vcWorld;
        layout(location = 1) out vec3 vcNormal;
        layout(location = 2) out vec3 vcCurve;
        layout(location = 3) out vec2 vcCliffBlend;
        layout(location = 4) flat out int vcFeatureBiome;
        layout(location = 5) flat out float vcFade;
        layout(location = 6) flat out int vcRockBiome;
        layout(location = 7) out vec2 vcRoom;   // RockRoom: the rock's thickness behind the surface and the edges' length, in world units
        layout(location = 8) flat out float vcRockBand;

        int pickRockBiome(vec2 xz)
        {
            if (!uTextured) return -1;
            vec2 w01 = clamp((xz + uHalfWorld) / (2.0 * uHalfWorld), 0.0, 0.999999);
            ivec2 cell = clamp(ivec2(floor(w01 * uCellGrid)), ivec2(0), ivec2(uCellGrid) - 1);
            uvec4 slots = texelFetch(uCells, ivec2(cell.x * 2, cell.y), 0);
            uint slot4 = texelFetch(uCells, ivec2(cell.x * 2 + 1, cell.y), 0).r;
            vec4 w = textureLod(uBlendMap, w01, 0.0);
            float rest = max(0.0, 1.0 - dot(w, vec4(1.0)));
            uint best = 255u;
            float bestW = 0.0;
            if (slots.x < 254u && w.x > bestW) { best = slots.x; bestW = w.x; }
            if (slots.y < 254u && w.y > bestW) { best = slots.y; bestW = w.y; }
            if (slots.z < 254u && w.z > bestW) { best = slots.z; bestW = w.z; }
            if (slots.w < 254u && w.w > bestW) { best = slots.w; bestW = w.w; }
            if (slot4 < 254u && rest > bestW) { best = slot4; bestW = rest; }
            if (best >= 254u) best = slot4 < 254u ? slot4 : slots.x;
            return best < 254u ? int(best) : -1;
        }

        void main()
        {
            mat4 model = mat4(vec4(aModel0.xyz, 0.0), aModel1, aModel2, aModel3);
            vcFeatureBiome = int(aModel0.w);
            vcFade = aModel1.w;
            vcWorld = (model * vec4(aPosition, 1.0)).xyz;
            mat3 normalMatrix = transpose(inverse(mat3(model)));
            vcNormal = normalMatrix * aNormal;
            // RockSmoothing.Tag (0.5, RockRoom.Pack within 0.2 of it) fits Snorm4 without clamping while staying distinct from untangented (0) and
            // authored tangents (+/-1).
            bool hasCurve = aTangent.w > 0.25 && aTangent.w < 0.75 && dot(aTangent.xyz, aTangent.xyz) > 0.25;
            vcCurve = hasCurve ? normalize(normalMatrix * aTangent.xyz) : vec3(0.0);
            // RockRoom.Pack's two powers of two, in mesh units, at the placement's scale.
            vec2 power = clamp(vec2((aTangent.w - 0.3) / 0.4, (length(aTangent.xyz) - 0.6) / 0.4), 0.0, 1.0) * 16.0 - 4.0;
            vcRoom = hasCurve ? exp2(power) * pow(abs(determinant(mat3(model))), 1.0 / 3.0) : vec2(0.0);
            vec3 n = normalize(vcNormal);
            vec2 cb = max(abs(normalize(n.xz + vec2(1e-6))) - 0.2, vec2(0.0)) * 7.0;
            cb *= cb;
            cb /= max(cb.x + cb.y, 1e-6);
            if (n.y > 0.9) cb = vec2(1.0, 0.0);
            vcCliffBlend = cb;
            // The placement's origin, not the vertex: one biome per rock, so the triangles sharing an edge displace it alike.
            vcRockBiome = vcFeatureBiome >= 0 ? vcFeatureBiome : pickRockBiome(aModel3.xz);
            vcRockBand = aModel2.w;
        }
        """;

    /// <summary>
    /// The meshes' control stage: each edge split by its Phong curve bend and silhouette-weighted rock relief displacement, from the edge alone so
    /// neighbouring triangles split it alike; conservative frustum and perspective backface culling skips triangles that cannot contribute.
    /// </summary>
    public const string MeshControl = """
        #version 330 core
        layout(vertices = 3) out;
        layout(location = 0) in vec3 vcWorld[];
        layout(location = 1) in vec3 vcNormal[];
        layout(location = 2) in vec3 vcCurve[];
        layout(location = 3) in vec2 vcCliffBlend[];
        layout(location = 4) flat in int vcFeatureBiome[];
        layout(location = 5) flat in float vcFade[];
        layout(location = 6) flat in int vcRockBiome[];
        layout(location = 7) in vec2 vcRoom[];
        layout(location = 8) flat in float vcRockBand[];
        layout(location = 0) out vec3 teWorld[];
        layout(location = 1) out vec3 teNormal[];
        layout(location = 2) out vec3 teCurve[];
        layout(location = 3) out vec2 teCliffBlend[];
        layout(location = 4) out int teFeatureBiome[];
        layout(location = 5) out float teFade[];
        layout(location = 6) out int teRockBiome[];
        layout(location = 7) out vec2 teRoom[];
        layout(location = 8) out float teRockBand[];
        uniform mat4 uViewProjection;
        uniform vec3 uEye;
        uniform float uRockRound;      // RockSmoothing.Roundness: the curve's share (MeshEvaluation's)
        uniform float uTessDetail;     // GroundRelief.TessDetail: the deviation a segment may keep divided by it
        uniform vec4 uRockDisplace;    // RockSmoothing: depth, distance, detail, max edge level
        // The deviation a segment may keep in radians of the view, and the most segments an edge takes.
        const float SmoothPixelAngle = 0.0015, SmoothMax = 16.0;

        // Whether the view projects in perspective: its clip w depends on the position (the camera's), not 1 everywhere (a sun cascade's ortho).
        bool isPerspective(mat4 vp) { return length(vec3(vp[0][3], vp[1][3], vp[2][3])) > 1e-3; }

        bool meshCulled(bool isPersp)
        {
            if (uRockDisplace.x <= 0.0) return false;
            vec4 c0 = uViewProjection * vec4(vcWorld[0], 1.0);
            vec4 c1 = uViewProjection * vec4(vcWorld[1], 1.0);
            vec4 c2 = uViewProjection * vec4(vcWorld[2], 1.0);
            float pad = max(uRockDisplace.x * 16.0, 48.0);
            if (c0.w > 0.0 && c1.w > 0.0 && c2.w > 0.0)
            {
                if (c0.x < -c0.w - pad && c1.x < -c1.w - pad && c2.x < -c2.w - pad) return true;
                if (c0.x >  c0.w + pad && c1.x >  c1.w + pad && c2.x >  c2.w + pad) return true;
                if (c0.y < -c0.w - pad && c1.y < -c1.w - pad && c2.y < -c2.w - pad) return true;
                if (c0.y >  c0.w + pad && c1.y >  c1.w + pad && c2.y >  c2.w + pad) return true;
            }
            if (isPersp)
            {
                bool backAll = true;
                for (int k = 0; k < 3; k++)
                {
                    vec3 vd = normalize(uEye - vcWorld[k]);
                    vec3 nk = normalize(vcNormal[k] + vec3(1e-6));
                    if (dot(nk, vd) > -0.35) { backAll = false; break; }
                    if (dot(vcCurve[k], vcCurve[k]) > 0.25 && dot(normalize(vcCurve[k]), vd) > -0.35) { backAll = false; break; }
                }
                if (backAll) return true;
            }
            return false;
        }

        float edgeLevel(int i, int j, bool isPersp)
        {
            vec3 a = vcWorld[i], b = vcWorld[j], e = b - a;
            if (dot(vcCurve[i], vcCurve[i]) < 0.25 || dot(vcCurve[j], vcCurve[j]) < 0.25) return 1.0;
            vec3 mid = (a + b) * 0.5;
            float d = distance(mid, uEye);
            float bend = uRockRound * 0.25 * length(dot(e, vcCurve[j]) * vcCurve[j] - dot(e, vcCurve[i]) * vcCurve[i]);
            float pixel = d * SmoothPixelAngle / max(uTessDetail, 0.1);
            float maxL = isPersp ? SmoothMax : 4.0;
            float level = clamp(sqrt(bend / max(pixel, 1e-4)), 1.0, maxL);

            if (uRockDisplace.x > 0.0 && uRockDisplace.y > 0.0)
            {
                float rockDist = uRockDisplace.y;
                float dfade = 1.0 - smoothstep(0.65 * rockDist, rockDist, d);
                if (!isPersp) level = min(level, 4.0);
                if (dfade <= 0.0)
                    return mix(1.0, level, 1.0 - smoothstep(rockDist, rockDist * 1.15, d));

                float rockDetail = max(uRockDisplace.z, 0.15);
                float rockMax = isPersp ? clamp(uRockDisplace.w, 2.0, SmoothMax) : min(clamp(uRockDisplace.w, 2.0, SmoothMax), 4.0);
                float seg = max(1.0, d * 0.0052) / rockDetail;
                vec3 nAvg = vcCurve[i] + vcCurve[j];
                float nLen = length(nAvg);
                nAvg = nLen > 1e-4 ? (nAvg / nLen) : vec3(0.0, 1.0, 0.0);
                float ndv = abs(dot(nAvg, normalize(uEye - mid)));
                float silBoost = mix(1.45, 0.90, smoothstep(0.0, 0.60, ndv));
                float steep = smoothstep(0.05, 0.35, 1.0 - abs(nAvg.y));
                float dispLevel = clamp((length(e) / seg) * silBoost * mix(0.60, 1.0, steep) * mix(0.35, 1.0, dfade), 1.0, rockMax);
                level = max(level, dispLevel);
            }
            return level;
        }

        void main()
        {
            teWorld[gl_InvocationID] = vcWorld[gl_InvocationID];
            teNormal[gl_InvocationID] = vcNormal[gl_InvocationID];
            teCurve[gl_InvocationID] = vcCurve[gl_InvocationID];
            teCliffBlend[gl_InvocationID] = vcCliffBlend[gl_InvocationID];
            teFeatureBiome[gl_InvocationID] = vcFeatureBiome[gl_InvocationID];
            teFade[gl_InvocationID] = vcFade[gl_InvocationID];
            teRockBiome[gl_InvocationID] = vcRockBiome[gl_InvocationID];
            teRoom[gl_InvocationID] = vcRoom[gl_InvocationID];
            teRockBand[gl_InvocationID] = vcRockBand[gl_InvocationID];
            if (gl_InvocationID == 0)
            {
                bool isPersp = isPerspective(uViewProjection);
                if (meshCulled(isPersp))
                {
                    gl_TessLevelOuter[0] = 0.0;
                    gl_TessLevelOuter[1] = 0.0;
                    gl_TessLevelOuter[2] = 0.0;
                    gl_TessLevelInner[0] = 0.0;
                }
                else
                {
                    // Outer level i is the edge facing control point i (where its coordinate is 0).
                    float e0 = edgeLevel(1, 2, isPersp), e1 = edgeLevel(2, 0, isPersp), e2 = edgeLevel(0, 1, isPersp);
                    gl_TessLevelOuter[0] = e0;
                    gl_TessLevelOuter[1] = e1;
                    gl_TessLevelOuter[2] = e2;
                    gl_TessLevelInner[0] = max(e0, max(e1, e2));
                }
            }
        }
        """;

    /// <summary>
    /// The Phong curve (Boubekeur and Alexa) plus deterministic welded cliff-strata and height-map relief for TERRAIN-mode rocks, shared by
    /// <see cref="MeshEvaluation"/> and <see cref="MeshEvaluationDepth"/> so colour and shadow passes match bit-for-bit.
    /// </summary>
    const string MeshCurve = CliffStrataFunctions + """

        layout(triangles, fractional_odd_spacing, ccw) in;
        layout(location = 0) in vec3 teWorld[32];   // gl_MaxPatchVertices, written out: InterfaceLocations sizes every array it reads
        layout(location = 2) in vec3 teCurve[32];
        layout(location = 6) in int teRockBiome[32];
        layout(location = 7) in vec2 teRoom[32];
        uniform mat4 uViewProjection;
        uniform vec3 uEye;
        uniform float uRockRound;      // RockSmoothing.Roundness, MeshControl's
        uniform vec4 uRockDisplace;    // RockSmoothing: depth, distance, detail, max edge level
        uniform bool uTextured;
        uniform sampler2D uParams;
        uniform sampler2DArray uHeight;
        uniform sampler2D uRelief;
        uniform float uMaxDepth;
        uniform float uTargetSlope;
        uniform float uScaleFollow;
        uniform float uCliffScale;
        invariant gl_Position;
        // RoomShare: the share of the rock's thickness the curve and the relief may each move its surface. PhongMost: RockSmoothing.PhongDeviation.
        // LayerUnit: GroundRelief.ReferenceDepth, the world units a layer's depth of 1 stands for.
        const float RoomShare = 0.12, PhongMost = 4.0, LayerUnit = 2.0;

        // The thickness and the edge length here (RockRoom): along an edge from its two ends alone, so both its triangles move it alike.
        vec2 rockRoom() { return gl_TessCoord.x * teRoom[0] + gl_TessCoord.y * teRoom[1] + gl_TessCoord.z * teRoom[2]; }

        vec3 curvedPoint()
        {
            vec3 b = gl_TessCoord;
            vec3 p = b.x * teWorld[0] + b.y * teWorld[1] + b.z * teWorld[2];
            vec3 q = b.x * (p - dot(p - teWorld[0], teCurve[0]) * teCurve[0])
                + b.y * (p - dot(p - teWorld[1], teCurve[1]) * teCurve[1])
                + b.z * (p - dot(p - teWorld[2], teCurve[2]) * teCurve[2]);
            vec3 move = (q - p) * uRockRound;
            float most = min(PhongMost, RoomShare * rockRoom().x);
            return p + move * (most / max(sqrt(most * most + dot(move, move)), 1e-6));
        }

        float rockReliefDepth(float layer, vec2 scale)
        {
            float r = texelFetch(uRelief, ivec2(int(layer), 0), 0).r;
            if (r <= 0.0) return 0.0;
            float tile = 5000.0 / max(0.5 * (scale.x + scale.y), 1e-3);
            float slope = uTargetSlope > 0.0 ? uTargetSlope : 0.2;
            float follow = uScaleFollow > 0.0 ? uScaleFollow : 0.5;
            float maxD = uMaxDepth > 0.0 ? uMaxDepth : 4.0;
            return min(pow(slope * r * tile / 2.0, follow), maxD);
        }

        vec3 rockDisplace(vec3 baseP, vec3 curveSum, int bm, out float outCliffW, out float outSeg, out float outFade)
        {
            outCliffW = 0.0;
            outSeg = 4.0;
            outFade = 0.0;
            float rockDepth = uRockDisplace.x;
            float rockDist = uRockDisplace.y;
            float rockDetail = max(uRockDisplace.z, 0.15);
            if (rockDepth <= 0.0 || rockDist <= 0.0) return baseP;
            float clen = length(curveSum);
            if (clen < 0.25) return baseP;
            float d = distance(baseP, uEye);
            float fade = 1.0 - smoothstep(0.65 * rockDist, rockDist, d);
            if (fade <= 0.0) return baseP;

            vec3 cn = curveSum / clen;
            float slope = clamp(1.0 - cn.y, 0.0, 1.0);
            float cliffW = smoothstep(0.18, 0.45, slope);
            // What the split edges carry here: where the most splits leave them longer than the wanted segment, finer heights stood up in spikes.
            vec2 room = rockRoom();
            float segment = max(max(1.0, d * 0.0052) / rockDetail, room.y / clamp(uRockDisplace.w, 2.0, 16.0));
            float move = cliffStrata(baseP, segment) * mix(0.45, 1.0, cliffW) * 0.65 * rockDepth;

            if (uTextured && bm >= 0)
            {
                vec4 la = texelFetch(uParams, ivec2(0, bm), 0);
                vec4 lb = texelFetch(uParams, ivec2(1, bm), 0);
                vec4 sA = texelFetch(uParams, ivec2(2, bm), 0);
                vec4 sB = texelFetch(uParams, ivec2(3, bm), 0);
                vec4 smin = texelFetch(uParams, ivec2(5, bm), 0);
                vec4 smax = texelFetch(uParams, ivec2(6, bm), 0);
                vec4 sblend = texelFetch(uParams, ivec2(7, bm), 0);
                vec4 distort = texelFetch(uParams, ivec2(10, bm), 0);

                float biomeCliff = smoothstep(smin.y - sblend.y, smin.y, slope) * smoothstep(smax.y + sblend.y, smax.y, slope);
                cliffW = max(cliffW, biomeCliff);

                vec2 cb = max(abs(normalize(cn.xz + vec2(1e-5))) - 0.2, vec2(0.0)) * 7.0;
                cb *= cb;
                cb /= max(cb.x + cb.y, 1e-5);
                if (abs(cn.y) > 0.995) cb = vec2(0.5);

                float texels = float(textureSize(uHeight, 0).x);
                vec2 uv = baseP.xz / 5000.0;
                float cliffScale = uCliffScale > 0.0 ? uCliffScale : 1.0;
                float biomeFactor = lb.w > 0.0 ? lb.w : 1.0;

                if (cliffW > 0.001)
                {
                    float rDepth = rockReliefDepth(la.z, sA.zw) * cliffScale * biomeFactor;
                    if (rDepth > 0.0)
                    {
                        float effD = max(rDepth, 0.85);
                        float vert = 1.0 - baseP.y / 5000.0 + (cos(baseP.x * distort.x) + cos(baseP.z * distort.x)) * distort.y;
                        float lod = max(0.0, log2(2.0 * segment * 0.5 * (sA.z + sA.w) * texels / 5000.0));
                        float hx = cb.x > 0.01 ? textureLod(uHeight, vec3(vec2(uv.y, vert) * sA.zw, la.z), lod).r : 0.5;
                        float hz = cb.y > 0.01 ? textureLod(uHeight, vec3(vec2(uv.x, vert) * sA.zw, la.z), lod).r : 0.5;
                        move += cliffW * effD * LayerUnit * (cb.x * hx + cb.y * hz - 0.5) * 1.45;
                    }
                }
                if (cliffW < 0.999)
                {
                    float bDepth = rockReliefDepth(la.x, sB.xy) * biomeFactor;
                    if (bDepth > 0.0)
                    {
                        float lodB = max(0.0, log2(2.0 * segment * 0.5 * (sB.x + sB.y) * texels / 5000.0));
                        float hb = textureLod(uHeight, vec3(uv * sB.xy, la.x), lodB).r;
                        move += (1.0 - cliffW) * max(bDepth, 0.65) * LayerUnit * (hb - 0.5) * 1.15;
                    }
                }
            }

            outCliffW = cliffW;
            outSeg = segment;
            // The whole relief lower on a thin rock, not cut off: at full depth it turned small rocks and ledges inside out.
            fade *= min(1.0, RoomShare * room.x / rockDepth);
            outFade = fade;
            return baseP + cn * clamp(move, -rockDepth, rockDepth) * fade;
        }

        vec3 rockNormal(vec3 baseP, vec3 curveSum, vec3 baseN, float cliffW, float segment, float fade)
        {
            float rockDepth = uRockDisplace.x;
            float clen = length(curveSum);
            if (rockDepth <= 0.0 || clen < 0.25 || fade <= 0.0) return baseN;
            vec3 cn = curveSum / clen;
            vec3 upRef = abs(cn.y) < 0.92 ? vec3(0.0, 1.0, 0.0) : vec3(1.0, 0.0, 0.0);
            vec3 t1 = normalize(cross(upRef, cn));
            vec3 t2 = cross(cn, t1);
            float eps = max(segment * 0.75, 1.2);
            float s0 = cliffStrata(baseP, segment);
            float sx = (cliffStrata(baseP + t1 * eps, segment) - s0) / eps;
            float sy = (cliffStrata(baseP + t2 * eps, segment) - s0) / eps;
            float nStr = clamp(rockDepth * 0.42 * fade * mix(0.45, 1.0, cliffW), 0.0, 3.2);
            vec3 nBase = normalize(baseN + vec3(1e-6));
            return normalize(nBase - t1 * clamp(sx * nStr, -0.70, 0.70) - t2 * clamp(sy * nStr, -0.70, 0.70));
        }
        """;

    /// <summary>
    /// The meshes' evaluation stage: the curved and displaced point, undisplaced texture coordinates (<c>vTexWorld</c>) so textures stay locked,
    /// and perturbed shading normals matching the sculpted rock strata.
    /// </summary>
    public const string MeshEvaluation = "#version 330 core\n" + MeshCurve + """

        layout(location = 1) in vec3 teNormal[32];
        layout(location = 3) in vec2 teCliffBlend[32];
        layout(location = 4) in int teFeatureBiome[32];
        layout(location = 5) in float teFade[32];
        layout(location = 8) in float teRockBand[32];
        out vec3 vWorld;
        out vec3 vTexWorld;
        out vec3 vNormal;
        out vec2 vCliffBlend;
        flat out int vFeatureBiome;
        flat out float vFade;
        flat out float vRockBand;
        void main()
        {
            vec3 b = gl_TessCoord;
            vec3 baseP = curvedPoint();
            vec3 cSum = b.x * teCurve[0] + b.y * teCurve[1] + b.z * teCurve[2];
            int bm = teFeatureBiome[0] >= 0 ? teFeatureBiome[0] : teRockBiome[0];
            float cliffW, seg, fade;
            vec3 dispP = rockDisplace(baseP, cSum, bm, cliffW, seg, fade);
            vTexWorld = baseP;
            vWorld = dispP;
            vec3 baseN = b.x * teNormal[0] + b.y * teNormal[1] + b.z * teNormal[2];
            vNormal = rockNormal(baseP, cSum, baseN, cliffW, seg, fade);
            vCliffBlend = b.x * teCliffBlend[0] + b.y * teCliffBlend[1] + b.z * teCliffBlend[2];
            vFeatureBiome = teFeatureBiome[0];
            vFade = teFade[0];
            vRockBand = teRockBand[0];
            gl_Position = uViewProjection * vec4(dispP, 1.0);
        }
        """;

    /// <summary>
    /// The shadow casters' evaluation stage: the same curved and displaced point (<see cref="MeshEvaluation"/>), the position alone.
    /// </summary>
    public const string MeshEvaluationDepth = "#version 330 core\n" + MeshCurve + """

        void main()
        {
            vec3 b = gl_TessCoord;
            vec3 baseP = curvedPoint();
            vec3 cSum = b.x * teCurve[0] + b.y * teCurve[1] + b.z * teCurve[2];
            float cliffW, seg, fade;
            vec3 dispP = rockDisplace(baseP, cSum, teRockBiome[0], cliffW, seg, fade);
            gl_Position = uViewProjection * vec4(dispP, 1.0);
        }
        """;

    /// <summary>
    /// The runtime defaults of the terrain's compile-time switches: the normal maps and the relief quality. A colour program defines
    /// <see cref="TerrainNormalMaps"/> or <see cref="ReliefQualityName"/> before this text, so the compiler removes the samples and the
    /// tangent-frame path, or fixes the march's layers and steps, instead of testing a uniform (a uniform quality cost High about 12% of the
    /// terrain's GPU time on swamp-low).
    /// </summary>
    const string TerrainNormalMaps = "TERRAIN_NORMAL_MAPS", ReliefQualityName = "RELIEF_QUALITY", ReliefCapName = "RELIEF_CAP";

    /// <summary>
    /// The relief layers the march keeps at a quality (<c>RELIEF_CAP</c>: the <c>Relief</c> fields the shader's code is written out for): five at
    /// High, two at Medium, one at Low.
    /// </summary>
    static int ReliefCap(int quality) => quality >= 2 ? 5 : quality >= 1 ? 2 : 1;

    /// <summary>
    /// The runtime defaults of <see cref="TerrainNormalMaps"/> and <see cref="ReliefQualityName"/>: the uniforms, unless a variant defined them.
    /// </summary>
    const string VariantDefaults = """
        #ifndef TERRAIN_NORMAL_MAPS
        #define TERRAIN_NORMAL_MAPS uNormalMaps
        #endif
        #ifndef RELIEF_QUALITY
        #define RELIEF_QUALITY uReliefQuality
        #endif
        #ifndef RELIEF_CAP
        #define RELIEF_CAP 5
        #endif

        """;

    /// <summary>
    /// The terrain's colour stage (patches and, through <see cref="PerInstanceBiome"/>, the TERRAIN-mode meshes): the biomes' layers blended by the
    /// cells, the overlay and colour windows, the far ground colour, relief, blood, wetness, lighting and haze (and the ground trails' functions
    /// under <c>TERRAIN_TRAILS</c>).
    /// </summary>
    public static readonly string Fragment = "#version 330 core\n#extension GL_ARB_derivative_control : require\n" + VariantDefaults + HeightFunctions + PuddleHollowFunctions
        + ReliefDepth + "\n#ifdef TERRAIN_TRAILS\n" + TrailFunctions + "\n#endif\n#ifndef TERRAIN_NO_PUDDLES\n#define ATMO_PUDDLE_FOG\n#endif\n"
        + AtmosphereShaders.Functions + "\n#ifdef ATMO_PUDDLE_FOG\n" + FogVolumeShaders.Functions + "\n#endif\n" + Frame.GroundBandShaders.Functions
        + """

        in vec3 vWorld;
        in vec3 vNormal;
        in vec2 vCliffBlend;           // meshes: the per-vertex cliff projection weights (MeshVertex)
        out vec4 fragColour;

        uniform vec3 uEye;
        uniform vec3 uLightDir;
        uniform vec3 uSunColour;
        uniform vec3 uAmbientSky;
        uniform vec3 uAmbientGround;
        uniform vec3 uFogColour;
        uniform float uFogDistance;
        uniform bool uWireframe;
        float groundSideKeep = 1.0;    // the resolve's ground side (resolveGroundSide): 0 where the ground takes the contact band's material whole
        uniform bool uHeightNormals;   // terrain patches: normal from the height field; meshes: from the vertices
        uniform float uWaterHeight;    // underwater ground is darkened (the game's wetness rule)
        uniform bool uGrid;            // the sandbox's floor grid: lines every 10 units, stronger every 100, within 1000 of the origin

        uniform bool uTextured;        // biome layers available
        uniform bool uNormalMaps;
        uniform bool uHasMaps;         // overlay + colour window textures available
        uniform int uMapState;         // 0 no maps, 1 maps still loading (ground colour only), 2 ready
        uniform int uDebug;            // 0 normal, 1 slot weights, 2 layer weights, 3 LOD-free shading
        uniform bool uFeature;         // map features (Feature_Terrain): no road layer, slope clamped to 1, cliff weights per vertex
        uniform int uFeatureBiome;     // map features: the one biome (parameter row) of the feature's origin; -1 = blend as the terrain
        uniform float uFarStart;       // distance where the textured terrain gives way to the ground colour
        uniform float uFarEnd;
        uniform bool uHasGround;       // whole-world ground colour map available
        uniform bool uHasWorldColour;  // whole-world colour map available
        uniform float uCliffEps;       // the cliff weights up to this are dropped, the next as much ramp in (0: every nonzero weight counts)

        uniform sampler2DArray uDiffuse;     // near arrays: tier 0..2 at full size, by near slot (params texels 13 and 14: tier*256+slot, -1 none)
        uniform sampler2DArray uNormal;
        uniform sampler2DArray uDiffuseMid;
        uniform sampler2DArray uNormalMid;
        uniform sampler2DArray uDiffuseHigh;
        uniform sampler2DArray uNormalHigh;
        uniform sampler2DArray uDiffuseFar;  // far arrays: every resident pair, smaller, by far index (params texels 0 and 1)
        uniform sampler2DArray uNormalFar;
        uniform float uFarLod;         // far-array level threshold (-LodBias): below it a sample reads its near tier, else the far arrays
        uniform sampler2DArray uHeight;   // the layers' heights (GroundRelief): R from their normal maps, G from their diffuse; 1 the top, flat 1 without one
        uniform float uParallax;       // ground parallax: the depth of the height range in world units (1 unit = 10 cm); 0 off
        uniform float uBroadCut;       // GroundRelief.BroadCut: the relief's shapes wider than this are not hollows for the puddles (world units; 0 keeps all)
        uniform float uDisplace;       // ground displacement (tessellated patches near the eye) in world units; 0 off. The parallax gives way to it there.
        uniform float uDisplaceEnd;    // GroundRelief.DisplaceDistance: displaced in full to 60% of it
        uniform float uParallaxEnd;    // GroundRelief.ParallaxDistance: the parallax in full to half of it, none from it
        uniform float uTessDetail;     // GroundRelief.TessDetail (PatchControl's segments)
        uniform float uOverlayRelief;  // GroundRelief.OverlayRelief: the grass, slope, dirt and road layers' share of relief (0: the base layer alone)
        uniform float uSelfShadow;     // GroundRelief.SelfShadow: the self-shadow's darkening
        uniform int uReliefQuality;    // GroundRelief.Quality: 0 low, 1 medium, 2 high (the march's layers and steps)
        uniform sampler2D uParams;     // row = biome, ParamTexels texels
        uniform usampler2D uCells;     // blend cells, two texels each: slots 0..3, slot 4; biome row, 254 = not loaded yet, 255 = unused
        uniform sampler2D uBlendMap;   // whole world: weights of slots 0..3; slot 4 takes the remainder
        uniform sampler2D uOverlay;    // window: R/G grass, B dirt, A road
        uniform sampler2D uColour;     // window: tint (×1.2), A gloss
        uniform sampler2D uGround;     // whole world: blended biome ground colour × brightness fix
        uniform sampler2D uWorldColour;// whole world: the colour map, downsampled
        uniform vec4 uRegion;          // x0, z0, 1/width, 1/depth of the overlay and colour windows (the same square); they wrap: texel = world mod width
        uniform vec2 uCellGrid;        // cells along X and Z
        uniform float uHalfWorld;
        uniform uint uCutVolumes;
        uniform vec4 uCutRanges[4];
        uniform vec4 uCutPlanes[32];
        bool inCutVolume(vec3 p)
        {
            for (uint v = 0u; v < uCutVolumes; v++)
            {
                vec4 r = uCutRanges[v];
                if (p.y < r.z || p.y > r.w) continue;
                bool inside = true;
                for (int i = int(r.x); i < int(r.x + r.y) && inside; i++) inside = dot(uCutPlanes[i].xy, p.xz) >= uCutPlanes[i].z;
                if (inside) return true;
            }
            return false;
        }
        uniform sampler2DArray uBlood; // the blood decal cells near the eye (TerrainDecalRenderer): one layer each
        uniform int uBloodCount;       // cells in use (0: no blood)
        uniform float uBloodCellSize;
        uniform vec4 uBloodCells[32];  // column, row, layer
        uniform sampler2DArray uBakeHeight;   // the relief cache (TerrainRenderer.MaterialCache), a layer per page with its border: the relief height
        uniform int uBakeLevels;              // its levels (0: none, every pixel shades the layers)
        uniform vec4 uBakeOrigin[8];          // per level: x, z of its window's first page corner, the texel size, the window's side in pages (0: none); the last: the tables' index
        uniform sampler2DArray uBakeFine;     // its relief finer than the displaced mesh (the height less its level at the mesh's spacing, over BakeFineSpan, + 0.5)
        uniform sampler2DArray uBakeShade;    // the relief's own shadow on the sun there (0 none), as baked for the sun of then
        uniform sampler2DArray uBakeDev;      // per page (one texel): twice the fine relief's largest deviation from the surface (0.5) over the page, border included
        uniform sampler2DArray uBakeDevBlocks;// the same per block of 16 texels (the deviation passes' first step)
        uniform sampler2DArray uBakeTable;    // per level (layer): a page's pool layer + 1 (red + 256 green; 0: not baked) at its column and row modulo 64
        uniform float uBakeBias;              // the upscaler's texture bias (negative): the layers' sampler takes it, so the cache level is chosen that much finer
        uniform float uBakeReach;             // the cache is read nearer than this: beyond it a biome's distance fade (which the bake has not) may begin

        // The span of the cache's relief height in world units (BakeOutput): the deepest a layer gets, the cliff's scale included.
        #define BakeSpan (uParallax * uMaxDepth * max(uCliffScale, 1.0))
        // The span of the cache's fine relief (uBakeFine): what the height has over its level at the displaced mesh's spacing stays within half
        // the whole span, so its eight bits are twice as fine and the ray through it half as long.
        #define BakeFineSpan (0.5 * BakeSpan)

        // A page's texels without its border, the border and with it (MaterialCache.PageInner, PageBorder, PageSide).
        const float BakeInner = 224.0, BakeBorder = 16.0, BakeSide = 256.0;

        // The pool layer of level k's page that holds xz (-1: not baked, or outside the level's window), and xz's place in that page's image
        // (texels). The table (a layer per level) holds a page's layer + 1 at its column and row modulo 64.
        int bakePage(int k, vec2 xz, out vec2 inPage)
        {
            vec4 o = uBakeOrigin[k];
            float side = o.z * BakeInner;
            vec2 p = (xz - o.xy) / side, pg = floor(p);
            inPage = (p - pg) * BakeInner + BakeBorder;
            if (o.w <= 0.0 || any(lessThan(pg, vec2(0.0))) || any(greaterThanEqual(pg, vec2(o.w)))) return -1;
            ivec2 cell = (ivec2(pg) + ivec2(floor(o.xy / side + 0.5))) & 63;
            vec2 e = texelFetch(uBakeTable, ivec3(cell, k), 0).rg;
            return int(e.r * 255.0 + 0.5) + int(e.g * 255.0 + 0.5) * 256 - 1;
        }

        #ifdef TERRAIN_TRAILS
        float trailShown = 0.0;     // how much the marks show at this pixel (the window's edge, steep faces): set at the top of main
        float trailSpan = 0.0;      // the ground march's depth in world units before its distance fade; 0: the march running is not the ground's
        vec2 trailPoint;            // where the marks are read: the material's point, moved by the march
        #endif

        // The view march's height at xz: read in the pixel's page (layer s, q the place there) while q is in its image, else in the page of the
        // ray's first end (sa, qa) or of its last (sb, qb), which with the pixel's hold all of a ray shorter than a page; 0.5 where none holds
        // it. fineOnly: the relief finer than the displaced mesh over its own span (uBakeFine as stored); else over BakeSpan, the whole
        // height as much as whole.
        float bakedMarchHeight(int s, vec2 q, int sa, vec2 qa, int sb, vec2 qb, bool fineOnly, float whole, vec2 xz)
        {
            vec2 hi = vec2(BakeSide - 0.5);
            if (any(lessThan(q, vec2(0.5))) || any(greaterThan(q, hi)))
            {
                bool first = all(greaterThanEqual(qa, vec2(0.5))) && all(lessThanEqual(qa, hi));
                s = first ? sa : sb;
                q = first ? qa : clamp(qb, vec2(0.5), hi);
            }
            if (s < 0) return 0.5;
            vec3 c = vec3(q / BakeSide, float(s));
            float x = whole < 1.0 ? textureLod(uBakeFine, c, 0.0).r : 0.5;
            if (!fineOnly)
            {
                x = (x - 0.5) * BakeFineSpan / BakeSpan + 0.5;
                if (whole > 0.0) x = mix(x, textureLod(uBakeHeight, c, 0.0).r, whole);
            }
            return x;
        }

        vec4 P(int biome, int k) { return texelFetch(uParams, ivec2(k, biome), 0); }

        // The layers' colours, weights and shade are HALF here, in biome() and in main(): at full precision Metal's compiler gives up on the
        // meshes' marching program (docs/metal-backend.md "Half precision"). The normals feed the specular and stay 32-bit.
        struct Surface { HALF vec4 albedo; vec4 normal; HALF float absorb; HALF float shade; HALF float cliff; };

        // The ground layers' tangent-space normal of the pixel (main, the layers' path): the material cache's bake writes it.
        vec3 bakeTangent = vec3(0.0, 0.0, 1.0);

        // Where the material is read: the patches' undisplaced point (vNormal carries it; the relief moves vWorld, and a cliff's projections would slide
        // with it), the meshes' own position. Set by main before biome().
        vec3 texWorld;

        int fieldLayer = -1;   // the texture field's layer at this pixel (fieldTile), -1 outside it; set by main before biome()   // shade: the relief's own shadow on the sun (1 none)

        vec4 tex(sampler2DArray s, vec2 uv, float layer) { return texture(s, vec3(uv, layer)); }

        // A layer's coordinate with its screen derivatives. lod: the level the near arrays' sampler takes before its bias (16x anisotropic: the long axis
        // over up to 16 taps, never under the short axis). The derivatives follow from the material point's (texDx, texDy), taken once at the top of main
        // in uniform control flow (derivatives inside a branch that only some pixels of a 2 x 2 quad take are undefined), by the chain rule: every layer
        // coordinate is the point scaled, but the cliff's vertical one (cliffVert), whose derivative cliffVert works out.
        struct GradCoord { vec2 p, dx, dy; float lod; };
        vec3 texDx, texDy;
        GradCoord gradCoord(vec2 p, vec2 dx, vec2 dy)
        {
            GradCoord c; c.p = p; c.dx = dx; c.dy = dy;
            float size = float(textureSize(uDiffuseFar, 0).x), a = length(dx) * size, b = length(dy) * size;
            float hi = max(a, b), lo = max(min(a, b), 1e-6);
            c.lod = log2(max(hi / min(ceil(hi / lo), 16.0), 1e-6));
            return c;
        }
        // A ground layer's coordinate at tiling s ((texWorld.xz + uWorldOrigin.xy) / 5000 is the unscaled one).
        GradCoord groundCoord(vec2 s) {
            return gradCoord((texWorld.xz + uWorldOrigin.xy) / 5000.0 * s, texDx.xz / 5000.0 * s, texDy.xz / 5000.0 * s);
        }
        // The cliff's two projections at tiling s: (z, vert) and (x, vert), vert from cliffVert with its derivatives (vd).
        GradCoord cliffCoordX(float vert, vec2 vd, vec2 s) {
            return gradCoord(vec2((texWorld.z + uWorldOrigin.y) / 5000.0, vert) * s,
                vec2(texDx.z / 5000.0, vd.x) * s, vec2(texDy.z / 5000.0, vd.y) * s);
        }
        GradCoord cliffCoordZ(float vert, vec2 vd, vec2 s) {
            return gradCoord(vec2((texWorld.x + uWorldOrigin.x) / 5000.0, vert) * s,
                vec2(texDx.x / 5000.0, vd.x) * s, vec2(texDy.x / 5000.0, vd.y) * s);
        }
        vec4 tex(sampler2DArray s, GradCoord c, float layer) { return textureGrad(s, vec3(c.p, layer), c.dx, c.dy); }

        #ifdef TERRAIN_FEEDBACK
        // Records the finest screen-space far-array LOD needed by pair `far` on 1 in 256 pixels (progressively jittered by uCliffExtra.w).
        // Quantises (8.0 - lod) * 16 into 1..255 so atomicMax yields the minimum visible LOD across the frame; skips the atomic once already met.
        void recordPairFeedback(float lod, float far)
        {
            if (uCliffExtra.w <= 0.5) return;
            int seed = int(uCliffExtra.w) - 1;
            if ((((int(gl_FragCoord.x) + (seed & 15)) | (int(gl_FragCoord.y) + (seed >> 4))) & 15) != 0) return;
            int idx = int(far + 0.5);
            if (idx < 0 || idx >= 256) return;
            uint req = uint(clamp(floor((8.0 - lod) * 16.0), 1.0, 255.0));
            if (terrainFeedback.need[idx] < req) atomicMax(terrainFeedback.need[idx], req);
        }
        #endif

        // Samples a layer's diffuse from its near tier (encoded as tier * 256 + slot in params texels 13 and 14) when resident and the far-array
        // level is under uFarLod, else the far array. Branches over the fixed uniform sampler arrays so descriptor indexing stays dynamically
        // uniform (avoids nonuniformEXT on sampler2DArray with textureGrad, which corrupts 8x8 tiles on Mesa/RADV).
        vec4 layerDiffuse(GradCoord c, float near, float far)
        {
            #ifdef TERRAIN_FEEDBACK
            recordPairFeedback(c.lod, far);
            #endif
            if (!(near >= 0.0 && c.lod < uFarLod)) return tex(uDiffuseFar, c, far);
            if (near >= 512.0) return tex(uDiffuseHigh, c, near - 512.0);
            if (near >= 256.0) return tex(uDiffuseMid, c, near - 256.0);
            return tex(uDiffuse, c, near);
        }
        // Rebuilds Z of a BC5 normal sample (x and y stored). A map authored the other way round from the game's frame has its red turned round when bit k
        // of the biome's mask (params texel 12's Z, k the layer's place in the row: base 0, slope 1, cliff 2, grass 3, dirt 4, road 5) and the switch
        // (uCliffExtra.z) are set: docs/render-terrain.md, "Normal map frame".
        vec4 decodeLayerNormal(vec4 n, float mirrors, int k)
        {
            if (uCliffExtra.z > 0.5 && ((int(mirrors) >> k) & 1) != 0) n.r = 1.0 - n.r;
            vec2 xy = n.rg * 2.0 - 1.0;
            return vec4(n.rg, sqrt(max(1.0 - dot(xy, xy), 0.0)) * 0.5 + 0.5, 1.0);
        }
        // Samples a layer's diffuse and (when TERRAIN_NORMAL_MAPS) BC5 normal in one pass, decoding useNear, tier and slice once for both lookups
        // through dynamically uniform per-tier sampler branches (no nonuniformEXT on sampler2DArray).
        void sampleLayerPair(GradCoord c, float near, float far, float mirrors, int k, out HALF vec4 alb, out vec4 nrm)
        {
            #ifdef TERRAIN_FEEDBACK
            recordPairFeedback(c.lod, far);
            #endif
            if (!(near >= 0.0 && c.lod < uFarLod))
            {
                alb = tex(uDiffuseFar, c, far);
                nrm = TERRAIN_NORMAL_MAPS ? decodeLayerNormal(tex(uNormalFar, c, far), mirrors, k) : vec4(0.5, 0.5, 1.0, 1.0);
                return;
            }
            if (near >= 512.0)
            {
                float slice = near - 512.0;
                alb = tex(uDiffuseHigh, c, slice);
                nrm = TERRAIN_NORMAL_MAPS ? decodeLayerNormal(tex(uNormalHigh, c, slice), mirrors, k) : vec4(0.5, 0.5, 1.0, 1.0);
                return;
            }
            if (near >= 256.0)
            {
                float slice = near - 256.0;
                alb = tex(uDiffuseMid, c, slice);
                nrm = TERRAIN_NORMAL_MAPS ? decodeLayerNormal(tex(uNormalMid, c, slice), mirrors, k) : vec4(0.5, 0.5, 1.0, 1.0);
                return;
            }
            alb = tex(uDiffuse, c, near);
            nrm = TERRAIN_NORMAL_MAPS ? decodeLayerNormal(tex(uNormal, c, near), mirrors, k) : vec4(0.5, 0.5, 1.0, 1.0);
        }

        // A layer weight with its small values dropped: 0 up to eps, rising smoothly to the weight itself at twice eps (continuous, so no seam where a
        // layer stops being sampled); eps 0 is the weight unchanged. docs/render-terrain.md, "Layer weight threshold".
        float keepWeight(float x, float eps) { return eps > 0.0 ? x * smoothstep(eps, 2.0 * eps, x) : x; }

        // Layers whose relief is marched together (GroundRelief): their common unscaled coordinate with its derivatives, and per layer its tiling (xy: the
        // coordinate's scale, also its move per unit of the march's offset), array layer (z) and weight (w: its share of the pixel times its depth factor).
        // Kept this small on purpose: the march carries it through every step, and a larger one (a coordinate and derivatives per layer) cost the
        // parallax several times over in registers (docs/render-terrain.md, "Cost"). The quality keeps the heaviest one, two or five layers
        // (RELIEF_CAP); the rest only shade the surface.
        // The layers are five named fields, not an array, and every use is written out per field: an array indexed by a variable lives in memory, and
        // the Metal translation copied the whole struct before each of the march's reads (2.9 KB spilled a pixel, docs/render-terrain.md "Registers").
        struct Relief { GradCoord base; vec4 l0; vec4 l1; vec4 l2; vec4 l3; vec4 l4; int n; float total; };

        Relief noRelief(GradCoord base)
        {
            Relief r;
            r.base = base;
            r.l0 = r.l1 = r.l2 = r.l3 = r.l4 = vec4(0.0);
            r.n = 0;
            r.total = 0.0;
            return r;
        }

        // Layer k of r (k a constant once the calls are written out).
        vec4 reliefLayer(Relief r, int k) { return k == 0 ? r.l0 : k == 1 ? r.l1 : k == 2 ? r.l2 : k == 3 ? r.l3 : r.l4; }

        // r with layer k set to l.
        void setReliefLayer(inout Relief r, int k, vec4 l)
        {
            if (k == 0) r.l0 = l;
            else if (k == 1) r.l1 = l;
            else if (k == 2) r.l2 = l;
            else if (k == 3) r.l3 = l;
            else r.l4 = l;
        }

        // The same layer (texture and scale) from another biome adds its weight to the entry it has; true when it had one.
        bool mergeRelief(inout vec4 entry, bool held, vec2 scale, float layer, float w)
        {
            if (!held || entry.z != layer || entry.xy != scale) return false;
            entry.w += w;
            return true;
        }

        // Layers a and b in weight order (a the heavier) where b is held.
        void orderRelief(inout vec4 a, inout vec4 b, bool held)
        {
            if (!held || b.w <= a.w) return;
            vec4 t = a;
            a = b;
            b = t;
        }

        // share: how much of the pixel the layer shows; factor: its biome's relief factor (GroundRelief.BiomeDepth).
        void addRelief(inout Relief r, vec2 scale, float layer, float share, float factor)
        {
            // A layer showing under 5% of the pixel is left out, fading in to 15% (continuous: no seam where it drops out); the march's cost is per layer.
            float w = share * smoothstep(0.05, 0.15, share) * reliefDepth(layer, scale) * factor;
            if (w <= 0.0) return;
            r.total += w;

            // The same layer from another biome (biomes share textures) adds to its entry.
            bool merged = mergeRelief(r.l0, r.n > 0, scale, layer, w);
            #if RELIEF_CAP > 1
            merged = merged || mergeRelief(r.l1, r.n > 1, scale, layer, w);
            #endif
            #if RELIEF_CAP > 2
            merged = merged || mergeRelief(r.l2, r.n > 2, scale, layer, w);
            merged = merged || mergeRelief(r.l3, r.n > 3, scale, layer, w);
            merged = merged || mergeRelief(r.l4, r.n > 4, scale, layer, w);
            #endif

            // A new layer goes last; with the kept ones all taken it replaces the lightest when heavier, else it is left out.
            if (!merged)
            {
                int keep = RELIEF_QUALITY >= 2 ? 5 : RELIEF_QUALITY >= 1 ? 2 : 1;
                vec4 entry = vec4(scale, layer, w);
                if (r.n < keep)
                {
                    setReliefLayer(r, r.n, entry);
                    r.n++;
                }
                else
                {
                    float lightest = reliefLayer(r, keep - 1).w;
                    if (w <= lightest)
                    {
                        r.total -= w;
                        return;
                    }
                    r.total -= lightest;
                    setReliefLayer(r, keep - 1, entry);
                }
            }

            // The heaviest layers are kept, sorted, so a later heavy layer replaces a light one; the height is a weighted average, so the order only
            // matters for the cap. One entry changed and can only have risen: one pass from the end carries it to its place.
            #if RELIEF_CAP > 2
            orderRelief(r.l3, r.l4, r.n > 4);
            orderRelief(r.l2, r.l3, r.n > 3);
            orderRelief(r.l1, r.l2, r.n > 2);
            #endif
            #if RELIEF_CAP > 1
            orderRelief(r.l0, r.l1, r.n > 1);
            #endif
        }

        // Where the ground is displaced (ReliefFunctions), the mesh carries the relief down to its spacing there (reliefSegment, world units; 0 not
        // displaced); the view ray marches what is finer, the height less its level at that spacing, as much as 1 - reliefWhole (all of it again where the
        // displacement fades out). Set per pixel in pixelRelief().
        float reliefSegment = 0.0, reliefWhole = 1.0;

        // The march's steps (view ray, sun), fewer with distance (set in pixelRelief(): high 16 and 8 near, 6 and 3 at the parallax's end; medium 6 and 3
        // to 3 and 2; low 4 and 2 to 2 and 1).
        int reliefSteps = 16, reliefShadowSteps = 8;

        // One layer's share of reliefHeight: its height at offset o, times its weight.
        float reliefLayerHeight(Relief r, vec4 l, vec2 o, bool finer, float blur, float texels)
        {
            vec3 c = vec3((r.base.p + o) * l.xy, l.z);
            // The level of the footprint's short axis, the long one at most 8 times it (as an anisotropic read picks its level, with one tap): at a
            // grazing angle the long axis alone chose a level whose heights were a blur, and the march runs along that axis anyway.
            vec2 gx = r.base.dx * l.xy * blur, gy = r.base.dy * l.xy * blur;
            float ax = dot(gx, gx), ay = dot(gy, gy);
            float shrink = 1.0 / clamp(sqrt(max(ax, ay) / max(min(ax, ay), 1e-20)), 1.0, 8.0);
            if (ax > ay) gx *= shrink; else gy *= shrink;
            float x = textureGrad(uHeight, c, gx, gy).r;
            if (finer && reliefSegment > 0.0 && reliefWhole < 1.0)
            {
                // ReliefFunctions' level for this spacing: texels half a segment apart.
                float lod = max(0.0, log2(2.0 * reliefSegment * 0.5 * (l.x + l.y) * texels / 5000.0));
                x = mix(clamp(x - textureLod(uHeight, c, lod).r + 0.5, 0.0, 1.0), x, reliefWhole);
            }
            return l.w * x;
        }

        // The relief's height at offset o (1 the top): the layers' heights by weight; finer: only the detail the displaced mesh leaves out (above).
        // Sampled with the unmoved coordinates' derivatives, so the mip does not jump.
        // blur: the derivatives' scale (the sun's march reads 4: two levels coarser, its shadow is soft, and the coarser level is far cheaper to fetch).
        float reliefHeight(Relief r, vec2 o, bool finer, float blur)
        {
            float texels = float(textureSize(uHeight, 0).x);
            float h = r.n > 0 ? reliefLayerHeight(r, r.l0, o, finer, blur, texels) : 0.0;
            #if RELIEF_CAP > 1
            if (r.n > 1) h += reliefLayerHeight(r, r.l1, o, finer, blur, texels);
            #endif
            #if RELIEF_CAP > 2
            if (r.n > 2) h += reliefLayerHeight(r, r.l2, o, finer, blur, texels);
            if (r.n > 3) h += reliefLayerHeight(r, r.l3, o, finer, blur, texels);
            if (r.n > 4) h += reliefLayerHeight(r, r.l4, o, finer, blur, texels);
            #endif
            h /= r.total;
            #ifdef TERRAIN_TRAILS
            // The marks in the ground's march, whole also where the ground is displaced (the mesh leaves them to the march); both its moves are in the
            // unscaled coordinate (world / 5000). In the span's terms, so they fade with the distance as the relief does.
            if (trailSpan > 0.0 && trailShown > 0.0) h = clamp(h + trailShown * trailHeightAt((r.base.p + o) * 5000.0 - uWorldOrigin.xy) / trailSpan, 0.0, 1.0);
            #endif
            return h;
        }

        // How far the ground the pixel shows lies under its broad level, by the layers' weights (positive in a trough): the height less its level at
        // uBroadCut, as the displacement takes it (ReliefFunctions reliefLayer). For the wet world's puddles (wetGround): read from the height texture
        // at the pixel, the water's outline is the relief's own; the displaced mesh's height, linear over each triangle, gave it straight edges and
        // corners.
        float wetUnder = 0.0;
        bool wetKnown = false;   // wetUnder was read (the puddles are on, or the fragment is near the water line)

        // A layer's height at c (xy the coordinate, z the layer) at a whole level of its texture: a quadratic B-spline over that level's texels,
        // fetched one by one and weighted here. The sampler's own blend has 256 places across a texel (a height cut at a level then runs in
        // steps a 256th of a texel wide: with texels of 10 to 50 cm, teeth from close up), a crease along every texel's edge, and a level bias
        // that an exact level cannot be asked through.
        float reliefSmooth(vec3 c, int level)
        {
            ivec2 size = textureSize(uHeight, level).xy;
            vec2 s = c.xy * vec2(size) - 0.5, mid = floor(s + 0.5), t = s - mid;
            vec2 wa = 0.5 * (0.5 - t) * (0.5 - t), wb = 0.75 - t * t, wc = 0.5 * (0.5 + t) * (0.5 + t);
            ivec2 q = ivec2(mid);
            float sum = 0.0;
            for (int j = -1; j <= 1; j++)
            {
                float wy = j < 0 ? wa.y : j == 0 ? wb.y : wc.y;
                for (int i = -1; i <= 1; i++)
                {
                    ivec2 at = q + ivec2(i, j);
                    at -= size * ivec2(floor(vec2(at) / vec2(size)));   // the texture repeats
                    sum += (i < 0 ? wa.x : i == 0 ? wb.x : wc.x) * wy * texelFetch(uHeight, ivec3(at, int(c.z + 0.5)), level).r;
                }
            }
            return sum;
        }

        // A layer's height for an outline cut at a level (the water's edge), with the footprint's derivatives: from close up, where a pixel is
        // under a texel of level 2, that level read smoothly (reliefSmooth), eased in from the footprint's own. The stored height has 256 steps:
        // cut at a level, level 0 gave islands a texel square; level 2 is a mean of 16 texels.
        float reliefLevelled(vec3 c, vec2 gx, vec2 gy)
        {
            vec2 size0 = vec2(textureSize(uHeight, 0).xy);
            float foot = max(dot(gx * size0, gx * size0), dot(gy * size0, gy * size0));   // the pixel's long axis in level 0's texels, squared
            float plain = textureGrad(uHeight, c, gx, gy).r;
            return foot >= 16.0 ? plain : mix(reliefSmooth(c, 2), plain, smoothstep(4.0, 16.0, foot));
        }

        // One layer's share of reliefUnder.
        float reliefLayerUnder(Relief r, vec4 l, vec2 o, float texels, int top)
        {
            vec3 c = vec3((r.base.p + o) * l.xy, l.z);
            // The broad level, at the whole level nearest its spacing, read smoothly: its texels are metres wide.
            float broad = uBroadCut > 0.0 ? reliefSmooth(c, min(int(max(0.0, log2(0.25 * uBroadCut * (l.x + l.y) * texels / 5000.0)) + 0.5), top)) : 0.5;
            return l.w * (broad - reliefLevelled(c, r.base.dx * l.xy, r.base.dy * l.xy));
        }

        float reliefUnder(Relief r, vec2 o)
        {
            float texels = float(textureSize(uHeight, 0).x);
            int top = int(log2(texels) + 0.5);
            float under = r.n > 0 ? reliefLayerUnder(r, r.l0, o, texels, top) : 0.0;
            #if RELIEF_CAP > 1
            if (r.n > 1) under += reliefLayerUnder(r, r.l1, o, texels, top);
            #endif
            #if RELIEF_CAP > 2
            if (r.n > 2) under += reliefLayerUnder(r, r.l2, o, texels, top);
            if (r.n > 3) under += reliefLayerUnder(r, r.l3, o, texels, top);
            if (r.n > 4) under += reliefLayerUnder(r, r.l4, o, texels, top);
            #endif
            return under;
        }

        // The relief march (GroundRelief, docs/render-terrain.md): the offset along the view ray to where it meets the height (viewSpan: the ray's move
        // over the full depth), then a march toward the sun (sunSpan, likewise; lit: the sun is above the surface) for a soft self-shadow. Flat layers
        // (height 1) stop at once. Returns the shadow on the sun (1 none), as much as strength. finer: the view ray marches only what the displaced mesh
        // leaves out (reliefHeight); the sun's march takes the whole height (the displaced mesh casts no shadow of its own on itself).
        float reliefMarch(Relief r, out vec2 moved, vec2 viewSpan, vec2 sunSpan, bool lit, float strength, bool finer)
        {
            // The detail finer than a displaced mesh is shallow and fine: half the steps do (each also reads its level at the spacing).
            int ShadowSteps = reliefShadowSteps;
            int Steps = finer && reliefSegment > 0.0 && reliefWhole < 1.0 ? min(RELIEF_QUALITY >= 2 ? 8 : 4, reliefSteps) : reliefSteps;
            bool moving = dot(viewSpan, viewSpan) > 0.0;
            if (moving && r.n > 0)
            {
                // Two steps for each texel of the level it reads (the heaviest layer's) the ray crosses, between half and four times the quality's count:
                // a fixed count stepped over whole bumps at a grazing angle (the relief in slices) and was wasted looking straight down; one a texel still
                // passed over the top of a bump one texel wide, which showed as teeth along its edge from close up.
                vec2 tiling = r.l0.xy;
                vec2 fx = r.base.dx * tiling, fy = r.base.dy * tiling;
                float texel = max(sqrt(min(dot(fx, fx), dot(fy, fy))), 1.0 / float(textureSize(uHeight, 0).x));
                Steps = clamp(int(ceil(2.0 * length(viewSpan * tiling) / texel)), max(Steps / 2, 2), Steps * 4);
            }
            vec2 rayStep = viewSpan / float(Steps);
            // Centred, as the displacement is: the flat surface is the relief's middle (half the depth above it, half below), so what stands on the ground
            // stands in it. The ray enters the top half a span before the pixel's point, where it is at the middle.
            vec2 o = moving ? -0.5 * viewSpan : vec2(0.0);
            float rayH = 1.0, prevRay = 1.0;
            float h = reliefHeight(r, o, finer, 1.0), prevH = h;
            for (int i = 0; moving && i < Steps && h < rayH; i++)
            {
                prevH = h; prevRay = rayH;
                o += rayStep; rayH -= 1.0 / float(Steps);
                h = reliefHeight(r, o, finer, 1.0);
            }
            if (h >= rayH && rayH < 1.0)
            {
                // The crossing lies in the last step: halve it a few times (the height between two steps is not a straight line), then take the point
                // between the two ends left, where the ray crossed the height.
                vec2 back = rayStep;
                float drop = 1.0 / float(Steps);
                for (int k = 0; k < (RELIEF_QUALITY >= 2 ? 4 : 2); k++)
                {
                    back *= 0.5; drop *= 0.5;
                    vec2 mid = o - back;
                    float midRay = rayH + drop, midH = reliefHeight(r, mid, finer, 1.0);
                    if (midH >= midRay) { o = mid; rayH = midRay; h = midH; }
                    else { prevH = midH; prevRay = midRay; }
                }
                float above = prevRay - prevH, below = h - rayH;
                o -= back * (below / max(above + below, 1e-5));
            }
            moved = o;
            if (!lit || uSelfShadow <= 0.0) return 1.0;
            float hp = reliefHeight(r, o, false, 4.0), occlusion = 0.0;
            vec2 lightStep = sunSpan / float(ShadowSteps);
            for (int k = 1; k <= ShadowSteps; k++)
            {
                float ray = hp + float(k) / float(ShadowSteps);
                if (ray >= 1.0) break;
                // Soft: how far a step's height rises above the ray, less the further along it is (a lone far peak only dims).
                float above = reliefHeight(r, o + lightStep * float(k), false, 4.0) - ray;
                occlusion = max(occlusion, above * (1.0 - float(k) / float(ShadowSteps + 1)));
            }
            return 1.0 - uSelfShadow * clamp(occlusion * 4.0, 0.0, 1.0) * strength;
        }

        // The cliff projections' vertical coordinate of biome b (its distortion), and its screen derivatives (vd: x, y) from the point's.
        float cliffVert(int b, out vec2 vd)
        {
            vec4 distort = P(b, 10);
            float k = -distort.x * distort.y, sx = sin(texWorld.x * distort.x), sz = sin(texWorld.z * distort.x);
            vd = vec2(-texDx.y / 5000.0 + k * (sx * texDx.x + sz * texDx.z), -texDy.y / 5000.0 + k * (sx * texDy.x + sz * texDy.z));
            return 1.0 - texWorld.y / 5000.0 + (cos(texWorld.x * distort.x) + cos(texWorld.z * distort.x)) * distort.y;
        }

        // Cliff: two vertical projections, weighted by how much the surface faces X or Z (meshes: per vertex).
        vec2 cliffBlend(vec3 n)
        {
            vec2 cb = max(abs(normalize(n.xz + vec2(1e-5))) - 0.2, vec2(0.0)) * 7.0;
            cb *= cb;
            cb /= max(cb.x + cb.y, 1e-5);
            if (n.y > 0.995) cb = vec2(0.5);
            if (uFeature) cb = vCliffBlend;
            return cb;
        }

        // The slope-chosen layers' weights of biome b (x slope, y cliff), the texture field's mask applied (it may change map).
        vec4 layerWeights(int b, float slope, inout vec4 map)
        {
            vec4 smin = P(b, 5), smax = P(b, 6), sblend = P(b, 7);
            vec4 w = smoothstep(smin - sblend, smin, vec4(slope)) * smoothstep(smax + sblend, smax, vec4(slope));
            w.y = keepWeight(w.y, uCliffEps);
            if (fieldLayer >= 0) fieldMask(fieldLayer, map, w);
            return w;
        }

        // What the relief march gives the pixel: the moves of the ground layers' and of the cliff projections' unscaled coordinates, and the shadow on the sun.
        struct ReliefOut { vec2 ground; vec2 cliffX; vec2 cliffZ; float shade; };

        // The pixel's relief, gathered over the biomes blended (gatherRelief) and marched once (pixelRelief): the ground layers of every biome by their
        // share of the pixel in one Relief (the heaviest RELIEF_CAP: five, two or one by the quality), so every biome's ground coordinates move alike; the
        // cliff on the projections of the biome whose cliff relief weighs most, its moves applied to every biome's cliff. A march per biome (up to
        // five a pixel) kept a result each through the shading (docs/render-terrain.md "Registers").
        struct ReliefGather { Relief ground; int cliffBiome; float cliffWeight, cliffShare, share; };

        ReliefGather noGather()
        {
            ReliefGather g;
            g.ground = noRelief(groundCoord(vec2(1.0)));
            g.cliffBiome = -1; g.cliffWeight = 0.0; g.cliffShare = 0.0; g.share = 0.0;
            return g;
        }

        // Biome b, showing wk of the pixel, into the gather.
        void gatherRelief(inout ReliefGather g, int b, float wk, float slope, vec4 map)
        {
            vec4 layersA = P(b, 0), layersB = P(b, 1);
            vec4 sA = P(b, 2), sB = P(b, 3), sC = P(b, 4);
            vec4 w = layerWeights(b, slope, map);
            // What each layer shows, in the material's order (biome(): base, grass, slope, dirt, road, the cliff over all): the base layer, and the
            // others at uOverlayRelief's share.
            float top = 1.0 - w.y, aboveDirt = top * (1.0 - map.a), aboveSlope = aboveDirt * (1.0 - map.b);
            addRelief(g.ground, sB.xy, layersA.x, wk * aboveSlope * (1.0 - w.x) * (1.0 - map.r), layersB.w);
            if (uOverlayRelief > 0.0)
            {
                addRelief(g.ground, sB.zw, layersA.w, wk * uOverlayRelief * aboveSlope * (1.0 - w.x) * map.r, layersB.w);
                addRelief(g.ground, sA.xy, layersA.y, wk * uOverlayRelief * aboveSlope * w.x, layersB.w);
                addRelief(g.ground, sC.xy, layersB.x, wk * uOverlayRelief * aboveDirt * map.b, layersB.w);
                addRelief(g.ground, sC.zw, layersB.y, wk * uOverlayRelief * top * map.a, layersB.w);
            }
            float cliff = wk * w.y * reliefDepth(layersA.z, sA.zw) * layersB.w;
            if (cliff > g.cliffWeight) { g.cliffBiome = b; g.cliffWeight = cliff; }
            g.cliffShare += wk * w.y;
            g.share += wk;
        }

        // The march over the gathered layers (GroundRelief, docs/render-terrain.md): the ground's, then the cliff's two projections.
        ReliefOut pixelRelief(ReliefGather g, vec3 n, float distance)
        {
            ReliefOut res = ReliefOut(vec2(0.0), vec2(0.0), vec2(0.0), 1.0);
            if (g.share <= 0.0) return res;
            float strength = 1.0 - smoothstep(0.5 * uParallaxEnd, uParallaxEnd, distance);
            float far = clamp(distance / uParallaxEnd, 0.0, 1.0), shade = 1.0;
            float viewNear = RELIEF_QUALITY >= 2 ? 16.0 : RELIEF_QUALITY >= 1 ? 6.0 : 4.0;
            float viewFar = RELIEF_QUALITY >= 2 ? 6.0 : RELIEF_QUALITY >= 1 ? 3.0 : 2.0;
            float sunNear = RELIEF_QUALITY >= 2 ? 8.0 : RELIEF_QUALITY >= 1 ? 3.0 : 2.0;
            float sunFar = RELIEF_QUALITY >= 2 ? 3.0 : RELIEF_QUALITY >= 1 ? 2.0 : 1.0;
            reliefSteps = int(round(mix(viewNear, viewFar, far)));
            reliefShadowSteps = int(round(mix(sunNear, sunFar, far)));
            vec3 v = normalize(uEye - vWorld);
            vec3 sun = normalize(uLightDir);   // not "l": RockBakeFragment patches the lighting at that line
            // Where the geometry is displaced (ReliefFunctions, to uDisplaceEnd) the view ray marches only the detail finer than the mesh's spacing
            // there (PatchControl: max(0.6, 0.004 × distance) over the detail), the whole height again as the displacement fades; the ground's and the
            // cliff's alike.
            reliefWhole = 1.0;
            reliefSegment = 0.0;
            if (uDisplace > 0.0 && distance < uDisplaceEnd)
            {
                reliefWhole = smoothstep(0.6 * uDisplaceEnd, uDisplaceEnd, distance);
                reliefSegment = max(0.6, distance * 0.004) / uTessDetail;
            }
            if (g.ground.n > 0)
            {
                // The full depth in world units, the biomes' depths by their share (each layer's weight holds its biome's share and factor), in the
                // unscaled coordinate (uv).
                float depth = uParallax * g.ground.total / g.share * strength / 5000.0;
                vec2 o;
                #ifdef TERRAIN_TRAILS
                trailSpan = uParallax * g.ground.total / g.share;
                // No mark within what the two marches reach (the view's, then the sun's from where it ends): none of their steps reads the images.
                if (trailShown <= 0.0 || !trailWithin(trailPoint, trailSpan * (length(v.xz) / max(v.y, 0.25) + (sun.y > 0.0 ? length(sun.xz) / max(sun.y, 0.15) : 0.0)) + 3.0))
                    trailSpan = 0.0;
                #endif
                shade = reliefMarch(g.ground, o, -v.xz / max(v.y, 0.25) * depth, sun.xz / max(sun.y, 0.15) * depth, sun.y > 0.0, strength, true);
                #ifdef TERRAIN_TRAILS
                trailSpan = 0.0;
                #endif
                res.ground = o;
                // The wet world's puddles: the trough the pixel shows, in world units (the relief's depth, the displacement's where it is on).
                // Near the water line too: the game's wet edge there follows the same height.
                #ifdef TERRAIN_NO_PUDDLES
                if (vWorld.y < uWaterHeight + 6.0)
                #else
                if ((uWetWorld > 0.5 && uWeatherWet.x > 0.2) || vWorld.y < uWaterHeight + 6.0)
                #endif
                {
                    // Where the mesh is displaced the height is read at the fragment's own place, the march's move left out as far as the mesh
                    // carries the relief: that move is taken from the mesh's flat triangles, creased along their edges, and the water's edge
                    // drew those edges as straight lines across a puddle.
                    wetUnder = reliefUnder(g.ground, o * reliefWhole) / g.share * (uDisplace > 0.0 ? uDisplace : uParallax) * strength;
                    wetKnown = true;
                }
            }
            bool skipCliffPom = uCliffExtra.y > 0.5 && (
                (uFeature && uRockDisplace.x > 0.0 && distance < uRockDisplace.y * 0.90)
                || (!uFeature && uCliffDisplace.x > 0.0 && distance < uCliffDisplace.y * 0.90 && (1.0 - n.y) > uCliffDisplace.z));
            if (g.cliffBiome >= 0 && !skipCliffPom)
            {
                // A projection's coordinate is (along the surface, vert): vert runs down the world's y. Its depth runs along the surface's normal n, as the
                // displacement moves it (reliefMove): a ray point s along the view ray is s (v · n) under the surface, over the point s (v − n (v · n))
                // back along the surface, which is what the projection's coordinate moves by (on a vertical wall: along its axis, as before). Both read the
                // height as stored: the shading turns the normal map round (biome()), but a texel's height does not change with that (cracks stay low).
                int b = g.cliffBiome;
                vec4 layersA = P(b, 0), layersB = P(b, 1), sA = P(b, 2);
                float depth = uParallax * reliefDepth(layersA.z, sA.zw) * uCliffScale * layersB.w * strength / 5000.0;
                vec2 vd;
                float vert = cliffVert(b, vd);
                vec2 cb = cliffBlend(n);
                vec3 tv = n * dot(v, n) - v, ts = sun - n * dot(sun, n);
                float vn = max(dot(v, n), 0.25), sn = max(dot(sun, n), 0.15);
                bool lit = dot(sun, n) > 0.0;
                float shadeX = 1.0, shadeZ = 1.0;
                vec2 o;
                if (cb.x > 0.1)
                {
                    Relief r = noRelief(cliffCoordX(vert, vd, vec2(1.0)));
                    addRelief(r, sA.zw, layersA.z, 1.0, 1.0);
                    shadeX = reliefMarch(r, o, vec2(tv.z, -tv.y) / vn * depth, vec2(ts.z, -ts.y) / sn * depth, lit, strength, true);
                    res.cliffX = o;
                }
                if (cb.y > 0.1)
                {
                    Relief r = noRelief(cliffCoordZ(vert, vd, vec2(1.0)));
                    addRelief(r, sA.zw, layersA.z, 1.0, 1.0);
                    shadeZ = reliefMarch(r, o, vec2(tv.x, -tv.y) / vn * depth, vec2(ts.x, -ts.y) / sn * depth, lit, strength, true);
                    res.cliffZ = o;
                }
                shade = mix(shade, shadeX * cb.x + shadeZ * cb.y, g.cliffShare / g.share);
            }
            res.shade = shade;
            return res;
        }

        // A blend slot's biome row (slots 0..3 by the blend map's weights, slot 4 the rest) and its share of the pixel. A share up to BiomeEps is dropped
        // and the next BiomeEps ramp in (keepWeight: continuous, no seam where a biome stops being shaded); the shares left are normalised by their sum.
        // Every biome shaded costs up to 14 layer samples, and the blend map's bilinear fringes gave many pixels a biome at a few percent.
        const float BiomeEps = 0.03;
        void blendSlot(int k, uvec4 slots, uint slot4, vec4 weights, float rest, out uint b, out float wk)
        {
            // Components picked by comparison: a vector indexed by a variable can live in memory on Metal (as the relief's layers did).
            b = k == 0 ? slots.x : k == 1 ? slots.y : k == 2 ? slots.z : k == 3 ? slots.w : slot4;
            wk = keepWeight(k == 0 ? weights.x : k == 1 ? weights.y : k == 2 ? weights.z : k == 3 ? weights.w : rest, BiomeEps);
        }

        // Biome b's cliff layer: its two projections blended by the facing, tinted (omult.x), moved by the march (relief.cliffX, cliffZ), its normal turned
        // into the surface frame; biome() mixes it over the ground by the cliff weight. Projections with zero facing weight are skipped.
        void cliffLayer(int b, vec3 n, HALF vec4 colour, ReliefOut relief, out HALF vec4 albedo, out vec4 normal)
        {
            vec4 layersA = P(b, 0), nearA = P(b, 13), sA = P(b, 2), omult = P(b, 8);
            vec2 vd;
            float vert = cliffVert(b, vd);
            vec2 cb = cliffBlend(n);
            float mirrors = TERRAIN_NORMAL_MAPS ? P(b, 12).z : 0.0;
            HALF vec4 aSum = vec4(0.0);
            vec4 nSum = vec4(0.0);
            if (cb.x != 0.0)
            {
                GradCoord cliffX = cliffCoordX(vert, vd, sA.zw);
                cliffX.p += relief.cliffX * sA.zw;
                HALF vec4 ax;
                vec4 nx;
                sampleLayerPair(cliffX, nearA.z, layersA.z, mirrors, 2, ax, nx);
                aSum += ax * cb.x;
                if (TERRAIN_NORMAL_MAPS)
                {
                    // The cliff projections' normals are turned into the surface frame: red flipped on both, green flipped on
                    // the (z, height) one where the surface faces -X and on the (x, height) one where it faces +Z (terrain.md).
                    nx.rg = vec2(1.0 - nx.r, n.x > 0.0 ? nx.g : 1.0 - nx.g);
                    nSum += nx * cb.x;
                }
            }
            if (cb.y != 0.0)
            {
                GradCoord cliffZ = cliffCoordZ(vert, vd, sA.zw);
                cliffZ.p += relief.cliffZ * sA.zw;
                HALF vec4 az;
                vec4 nz;
                sampleLayerPair(cliffZ, nearA.z, layersA.z, mirrors, 2, az, nz);
                aSum += az * cb.y;
                if (TERRAIN_NORMAL_MAPS)
                {
                    nz.rg = vec2(1.0 - nz.r, n.z < 0.0 ? nz.g : 1.0 - nz.g);
                    nSum += nz * cb.y;
                }
            }
            albedo = aSum * mix(vec4(1.0), colour, omult.x);
            normal = TERRAIN_NORMAL_MAPS ? nSum : vec4(0.5, 0.5, 1.0, 1.0);
        }

        // One biome's surface (the layer model of docs/formats/terrain.md), its coordinates moved by the march's result (pixelRelief).
        Surface biome(int b, vec3 n, float slope, HALF vec4 map, HALF vec4 colour, float distance, ReliefOut relief)
        {
            vec4 layersA = P(b, 0), layersB = P(b, 1), nearA = P(b, 13), nearB = P(b, 14);
            vec4 sA = P(b, 2), sB = P(b, 3), sC = P(b, 4);
            vec4 omult = P(b, 8), fade = P(b, 9);

            vec4 w = layerWeights(b, slope, map);
            HALF vec4 white = vec4(1.0);
            bool cliff = w.y != 0.0;
            float far = clamp(distance * fade.a - 0.3, 0.0, 1.0);
            float mirrors = TERRAIN_NORMAL_MAPS ? P(b, 12).z : 0.0;

            // A layer whose weight is exactly 0 or that is fully covered (weight 1) by a later RGBA layer is not sampled (and its groundCoord/LOD is
            // never computed, keeping only one GradCoord live at a time). Far fade and Road only mix RGB (preserving s.albedo.a gloss), so they do not
            // cover earlier layers; Cliff (w.y), Dirt (map.b), Slope (w.x), and Grass (map.r) overwrite all four channels of albedo and normal.
            bool cov = w.y >= 1.0;
            bool needRoad = map.a != 0.0 && !cov;
            bool needDirt = map.b != 0.0 && !cov;
            cov = cov || map.b >= 1.0;
            bool needSlope = w.x != 0.0 && !cov;
            cov = cov || w.x >= 1.0;
            bool needGrass = map.r != 0.0 && !cov;
            bool needBase = !cov && map.r < 1.0;

            Surface s;
            if (needBase)
            {
                GradCoord c = groundCoord(sB.xy);
                c.p += relief.ground * sB.xy;
                sampleLayerPair(c, nearA.x, layersA.x, mirrors, 0, s.albedo, s.normal);
                s.albedo *= colour;
            }
            else
            {
                s.albedo = vec4(0.0);
                s.normal = vec4(0.5, 0.5, 1.0, 1.0);
            }
            if (needGrass)
            {
                GradCoord g = groundCoord(sB.zw);
                g.p += relief.ground * sB.zw;
                HALF vec4 ga;
                vec4 gn;
                sampleLayerPair(g, nearA.w, layersA.w, mirrors, 3, ga, gn);
                s.albedo = mix(s.albedo, ga * mix(white, colour, omult.y), map.r);
                if (TERRAIN_NORMAL_MAPS) s.normal = mix(s.normal, gn, map.r);
            }
            if (needSlope)
            {
                GradCoord sc = groundCoord(sA.xy);
                sc.p += relief.ground * sA.xy;
                HALF vec4 sa;
                vec4 sn;
                sampleLayerPair(sc, nearA.y, layersA.y, mirrors, 1, sa, sn);
                s.albedo = mix(s.albedo, sa * colour, w.x);
                if (TERRAIN_NORMAL_MAPS) s.normal = mix(s.normal, sn, w.x);
            }
            if (needDirt)
            {
                GradCoord d = groundCoord(sC.xy);
                d.p += relief.ground * sC.xy;
                HALF vec4 da;
                vec4 dn;
                sampleLayerPair(d, nearB.x, layersB.x, mirrors, 4, da, dn);
                s.albedo = mix(s.albedo, da * mix(white, colour, omult.z), map.b);
                if (TERRAIN_NORMAL_MAPS) s.normal = mix(s.normal, dn, map.b);
            }
            s.albedo.rgb = mix(s.albedo.rgb, fade.rgb * colour.rgb, far);
            if (TERRAIN_NORMAL_MAPS) s.normal = mix(s.normal, vec4(0.5, 0.5, 1.0, 1.0), far);
            if (needRoad)
            {
                GradCoord r = groundCoord(sC.zw);
                r.p += relief.ground * sC.zw;
                HALF vec4 ra;
                vec4 rn;
                sampleLayerPair(r, nearB.y, layersB.y, mirrors, 5, ra, rn);
                s.albedo.rgb = mix(s.albedo.rgb, (ra * mix(white, colour, omult.w)).rgb, map.a);
                if (TERRAIN_NORMAL_MAPS) s.normal = mix(s.normal, rn, map.a);
            }
            if (cliff)
            {
                HALF vec4 cliffAlbedo;
                vec4 cliffNormal;
                cliffLayer(b, n, colour, relief, cliffAlbedo, cliffNormal);
                s.albedo = mix(s.albedo, cliffAlbedo, w.y);
                if (TERRAIN_NORMAL_MAPS) s.normal = mix(s.normal, cliffNormal, w.y);
            }
            s.albedo.rgb *= layersB.z;
            s.shade = relief.shade;
            if (uDebug == 2) { s.albedo = vec4(w.y, w.x, map.r, 1.0); }
            // The rain absorbance of the layers, blended like the textures (terrainfp4.hlsl computeBiome).
            vec4 ab0 = P(b, 11), ab1 = P(b, 12);
            float absorb = mix(ab0.x, ab0.w, map.r);
            absorb = mix(absorb, ab0.y, w.x);
            absorb = mix(absorb, ab1.x, map.b);
            absorb = mix(absorb, ab1.y, map.a);
            s.absorb = cliff ? mix(absorb, ab0.z, w.y) : absorb;
            s.cliff = w.y;
            return s;
        }

        #ifdef TERRAIN_SIMPLE
        // Engine choice: how far below the strongest a layer (or a cliff projection) still shows; a wider margin nears
        // the full material and its cost.
        const float SIMPLE_MARGIN = 0.25;

        // The same for a biome, as wide as the border between two of them, which few pixels lie on: a narrower strip still reads as a line.
        const float SIMPLE_BIOME_MARGIN = 1.0;

        // What is left of a layer's or a biome's weight beside the strongest one's: all of the strongest, fading out over the margin below
        // it. With the strongest alone the ground jumped to another look along a hard line where two of them are equally strong.
        float simpleWeight(float weight, float strongest, float margin)
        {
            return weight * clamp((weight - strongest) / margin + 1.0, 0.0, 1.0);
        }

        // The two biomes a pixel shows (next: 255 none, share: its part of the two), and the resident and still loading biomes' shares together.
        struct SimpleBlend { uint best; uint next; float share; float resident; float loading; };

        // The pixel's strongest biome (its blend slots, blendSlot; best 255 when none is resident) and the second beside it (simpleWeight).
        // Two are enough (engine choice): the material is the cost, and a third counts only at a corner where three biomes meet.
        SimpleBlend simpleBlend(uvec4 slots, uint slot4, vec4 weights, float rest)
        {
            SimpleBlend g = SimpleBlend(255u, 255u, 0.0, 0.0, 0.0);
            float bestW = 0.0, nextW = 0.0;
            for (int k = 0; k < 5; k++)
            {
                uint b; float wk;
                blendSlot(k, slots, slot4, weights, rest, b, wk);
                if (b == 254u && wk > 0.0) g.loading += wk;
                if (b >= 254u || wk <= 0.0) continue;
                g.resident += wk;
                if (wk > bestW)
                {
                    g.next = g.best; nextW = bestW;
                    g.best = b; bestW = wk;
                }
                else if (wk > nextW) { g.next = b; nextW = wk; }
            }
            nextW = simpleWeight(nextW, bestW, SIMPLE_BIOME_MARGIN);
            g.share = nextW > 0.0 ? nextW / (bestW + nextW) : 0.0;
            return g;
        }

        // The simple material (TerrainSimpleShading): biome b's surface for weak GPUs: the base layer and the strongest of grass, slope and dirt
        // (with those close to it), the road, the cliff's stronger projection (both where they are close); no normal maps.
        Surface biomeSimple(int b, vec3 n, float slope, vec4 map, vec4 colour, float distance, ReliefOut relief)
        {
            vec4 layersA = P(b, 0), layersB = P(b, 1), nearA = P(b, 13), nearB = P(b, 14);
            vec4 sA = P(b, 2), sB = P(b, 3), sC = P(b, 4);
            vec4 omult = P(b, 8), fade = P(b, 9);
            vec4 w = layerWeights(b, slope, map);
            vec4 white = vec4(1.0);
            float far = clamp(distance * fade.a - 0.3, 0.0, 1.0);

            Surface s;
            GradCoord base = groundCoord(sB.xy);
            base.p += relief.ground * sB.xy;
            s.albedo = layerDiffuse(base, nearA.x, layersA.x) * colour;

            // The strongest of the three overlay-or-slope layers, at its own weight, and those close to it (simpleWeight).
            float strongest = max(map.r, max(w.x, map.b));
            if (far < 1.0 && strongest > 0.0)
            {
                float wg = simpleWeight(map.r, strongest, SIMPLE_MARGIN);
                float ws = simpleWeight(w.x, strongest, SIMPLE_MARGIN);
                float wd = simpleWeight(map.b, strongest, SIMPLE_MARGIN);
                if (wg > 0.0)
                {
                    GradCoord c = groundCoord(sB.zw); c.p += relief.ground * sB.zw;
                    s.albedo = mix(s.albedo, layerDiffuse(c, nearA.w, layersA.w) * mix(white, colour, omult.y), wg);
                }
                if (ws > 0.0)
                {
                    GradCoord c = groundCoord(sA.xy); c.p += relief.ground * sA.xy;
                    s.albedo = mix(s.albedo, layerDiffuse(c, nearA.y, layersA.y) * colour, ws);
                }
                if (wd > 0.0)
                {
                    GradCoord c = groundCoord(sC.xy); c.p += relief.ground * sC.xy;
                    s.albedo = mix(s.albedo, layerDiffuse(c, nearB.x, layersB.x) * mix(white, colour, omult.z), wd);
                }
            }
            s.albedo.rgb = mix(s.albedo.rgb, fade.rgb * colour.rgb, far);
            if (map.a != 0.0)
            {
                GradCoord road = groundCoord(sC.zw); road.p += relief.ground * sC.zw;
                s.albedo.rgb = mix(s.albedo.rgb, (layerDiffuse(road, nearB.y, layersB.y) * mix(white, colour, omult.w)).rgb, map.a);
            }
            if (w.y != 0.0)
            {
                vec2 vd;
                float vert = cliffVert(b, vd);
                // The stronger projection, crossing over to the other within SIMPLE_MARGIN of equal shares (cb sums to 1).
                vec2 cb = cliffBlend(n);
                float shareX = clamp((cb.x - cb.y) / (2.0 * SIMPLE_MARGIN) + 0.5, 0.0, 1.0);
                vec4 cliffAlbedo = vec4(0.0);
                if (shareX > 0.0) cliffAlbedo += layerDiffuse(cliffCoordX(vert, vd, sA.zw), nearA.z, layersA.z) * shareX;
                if (shareX < 1.0) cliffAlbedo += layerDiffuse(cliffCoordZ(vert, vd, sA.zw), nearA.z, layersA.z) * (1.0 - shareX);
                s.albedo = mix(s.albedo, cliffAlbedo * mix(white, colour, omult.x), w.y);
            }
            s.albedo.rgb *= layersB.z;
            s.shade = relief.shade;
            s.normal = vec4(0.5, 0.5, 1.0, 1.0);

            vec4 ab0 = P(b, 11), ab1 = P(b, 12);
            float absorb = mix(ab0.x, ab0.w, map.r);
            absorb = mix(absorb, ab0.y, w.x);
            absorb = mix(absorb, ab1.x, map.b);
            absorb = mix(absorb, ab1.y, map.a);
            s.absorb = w.y != 0.0 ? mix(absorb, ab0.z, w.y) : absorb;
            s.cliff = w.y;
            return s;
        }

        // The simple material of a pixel's two biomes (simpleBlend), the second worked out only where it shows.
        Surface groundSimple(SimpleBlend g, vec3 n, float slope, vec4 map, vec4 colour, float distance, ReliefOut relief)
        {
            Surface s = biomeSimple(int(g.best), n, slope, map, colour, distance, relief);
            if (g.share > 0.0)
            {
                Surface t = biomeSimple(int(g.next), n, slope, map, colour, distance, relief);
                s.albedo = mix(s.albedo, t.albedo, g.share);
                s.normal = mix(s.normal, t.normal, g.share);
                s.absorb = mix(s.absorb, t.absorb, g.share);
                s.shade = mix(s.shade, t.shade, g.share);
                s.cliff = mix(s.cliff, t.cliff, g.share);
            }
            return s;
        }
        #endif

        uniform vec4 uGroundDisplace;
        uniform vec4 uGroundReliefTune;
""" + Frame.GroundDisplaceShaders.TerrainNames + Frame.GroundDisplaceShaders.Functions + """

        // Untextured: height tint (sand, olive, grey).
        vec3 heightTint(float y)
        {
            float h = clamp(y / 3500.0, 0.0, 1.0);
            vec3 low = vec3(0.76, 0.70, 0.50), mid = vec3(0.55, 0.50, 0.36), high = vec3(0.62, 0.60, 0.58);
            return h < 0.5 ? mix(low, mid, h * 2.0) : mix(mid, high, h * 2.0 - 1.0);
        }

        void main()
        {
            if (uWireframe) { fragColour = vec4(0.1, 0.1, 0.1, 1.0); return; }
            texWorld = uHeightNormals ? vNormal : vWorld;
            texDx = dFdxCoarse(texWorld);
            texDy = dFdyCoarse(texWorld);
            vec3 n = uHeightNormals ? terrainNormal(texWorld.xz) : normalize(vNormal);
            float distance = length(vWorld - uEye);
            // World-space terrain-object blend on TERRAIN-mode rocks (Meitou look): mirror-folds ground coordinates up the rock foot over the displaced
            // 3D ground height and blends rock and multi-biome ground surfaces onto a terminator-clamped fillet normal.
            // The band's material and drift shape (Shaders.MeshFragment wShape).
            float rockGroundBlend = 0.0, rockGroundShape = 0.0, rockBandRise = 0.0, rockIndirectShare = 0.0;
            float rockBandSun = 1.0;   // the sun left to the band on a face it grazes or misses (GroundBandShaders tobSunFace)
            vec3 rockBaseN = n;
            float rockFoldUp = 0.0, rockGroundAbsorb = 0.5;   // the height the ground is laid up the face to (tobUnder), its layers' absorbance
            vec2 rockFoldRise = vec2(0.0);   // that height's derivatives
            vec3 rockGroundSmooth = n, rockGroundDispN = n;
            #if !defined(MATERIAL_BAKE) && !defined(RELIEF_PASS) && !defined(TERRAIN_NO_FEATURES)
            #ifndef TOB_ROCK_BAND
            #define TOB_ROCK_BAND TOB_ROCK_HEIGHT
            #endif
            float rockBandH = TOB_ROCK_BAND;
            if (uFeature && rockBandH > 0.0 && uWaterHeight > -1.0e5 && uGroundBlend > 0.5 && distance < 3600.0
                && !(uCutVolumes > 0u && inCutVolume(vWorld)))
            {
                float below = max(2.0, 0.5 * rockBandH);
                float reachMax = tobReach(1.0, rockBandH);
                float baseY = terrainHeightExact(vWorld.xz);
                float roughAbove = vWorld.y - baseY;
                if (roughAbove > -below - GROUND_DISPLACE_MOST && roughAbove < reachMax + GROUND_DISPLACE_MOST)
                {
                    vec3 gSmooth = normalize(vec3(
                        terrainHeight(vWorld.xz - vec2(2.0, 0.0)) - terrainHeight(vWorld.xz + vec2(2.0, 0.0)),
                        4.0,
                        terrainHeight(vWorld.xz - vec2(0.0, 2.0)) - terrainHeight(vWorld.xz + vec2(0.0, 2.0))));
                    float dispY = uTextured ? groundDisplaceOffset(vWorld.xz, baseY, gSmooth, distance) : 0.0;
                    float above = vWorld.y - (baseY + dispY);
                    // Natural rock formations blend across both steep faces and gently sloping shoulders emerging from dunes; only undersides drop out.
                    float faceShare = tobRockShare(rockBaseN.y);
                    // The band over the drawn ground, as the objects' (Shaders.MeshFragment groundBlendSurface; GroundBandShaders tobFade).
                    if (above > -below - 0.8 && above < reachMax && faceShare > 0.002)
                    {
                        float bandNoise = tobNoise(vWorld, max(rockBandH, TOB_HEIGHT));
                        if (above < tobReach(bandNoise, rockBandH))
                        {
                            float profile = tobFade(above, bandNoise, rockBandH);
                            float sinkFade = smoothstep(-below - 0.8, -below + 0.4, above);
                            float distFade = 1.0 - smoothstep(2200.0, 3600.0, distance);
                            rockGroundBlend = clamp(profile * sinkFade * faceShare * distFade, 0.0, 1.0);
                            rockGroundShape = clamp(tobShape(above, bandNoise, rockBandH) * sinkFade * faceShare * distFade, 0.0, 1.0);
                            rockBandRise = tobRise(above, bandNoise, rockBandH);
                            if (rockGroundBlend > 1.0 / 255.0)
                            {
                                // The ground laid up the face from the exact height (GroundBandShaders tobUnder).
                                rockFoldUp = max(roughAbove, 0.0);
                                float invGy = 1.0 / max(gSmooth.y, 0.25);
                                rockFoldRise = vec2(texDx.y + dot(texDx.xz, gSmooth.xz) * invGy, texDy.y + dot(texDy.xz, gSmooth.xz) * invGy);
                                // The ground's normal map on its smooth normal, as the terrain shades it (Shaders.MeshFragment groundBlendSurface).
                                rockGroundSmooth = terrainNormal(vWorld.xz);
                                rockGroundDispN = rockGroundSmooth;
                                // The fillet's treatment runs with the material (Shaders.MeshFragment groundBlendSurface).
                                if (rockGroundBlend > 0.01)
                                {
                                    atmoFillet = true;
                                    atmoFilletDrop = tobDrop(above, bandNoise, rockBandH, rockBaseN, gSmooth);
                                }
                            }
                        }
                    }
                }
            }
            #endif
            // Map features clamp the slope at 1, so overhangs (normal pointing down) keep the cliff layer.
            float slope = uFeature ? min(1.0, 1.0 - n.y) : 1.0 - n.y;
            vec2 world01 = (texWorld.xz + uHalfWorld) / (2.0 * uHalfWorld);
            #ifdef TERRAIN_TRAILS
            trailShown = trailEdge(texWorld.xz) * smoothstep(0.55, 0.7, n.y);
            trailPoint = texWorld.xz;
            #endif

            // How much of the textured shading applies: before the far distance, and inside the overlay window once the
            // maps are loaded (the window follows the eye, so its edge lies beyond the material distance).
            float nearWeight = 1.0;
            if (uMapState == 1) nearWeight = 0.0;
            else if (uMapState == 2)
            {
                vec2 wuv = (vWorld.xz - uRegion.xy) * uRegion.zw;
                nearWeight = clamp(min(min(wuv.x, 1.0 - wuv.x), min(wuv.y, 1.0 - wuv.y)) / (3000.0 * uRegion.z), 0.0, 1.0);
            }
            nearWeight *= 1.0 - smoothstep(uFarStart, uFarEnd, distance);

            HALF vec4 albedo = vec4(0.0);
            HALF float absorbance = 0.5;   // the layers' rain absorbance; the ground colour (far, untextured) takes the old fixed 0.5
            float reliefShade = 1.0;   // the relief's own shadow on the sun (GroundRelief), given to the lighting
            float cliffWeight = 0.0;   // the blended biome cliff-layer weight (w.y), gating procedural cliff strata away from sand dunes
            vec3 shadingNormal = n;
            bool baked = false;
            // The relief cache marched the pixel (below): its move over the ground (world units) and its shadow on the sun.
            bool cacheMarched = false;
            vec2 cacheMove = vec2(0.0);
            float cacheShade = 1.0;
            #if defined(TERRAIN_BAKED) && !defined(NO_MARCH) && !defined(RELIEF_READ)
            // The relief cache (TerrainRenderer.MaterialCache): the relief march runs over the cache's height (the ground's and the cliff's relief as one
            // height field over xz, BakeOutput), from the level whose texel is the pixel's footprint (its short axis, as the layers' anisotropic
            // sampling takes it): one read a step and no per-biome work. The layers are then shaded at the point it gives, as after their own march
            // (pixelRelief), which runs where no page holds the pixel, beyond uBakeReach, where the puddles' trough is read (pixelRelief finds it) and
            // on steep faces (n.y under BakeMinUp): an xz texel there spans 1 / n.y of the face.
            const float BakeMinUp = 0.5;
            #ifdef TERRAIN_NO_PUDDLES
            bool troughRead = vWorld.y < uWaterHeight + 6.0;
            #else
            bool troughRead = (uWetWorld > 0.5 && uWeatherWet.x > 0.2) || vWorld.y < uWaterHeight + 6.0;
            #endif
            if (uBakeLevels > 0 && !uFeature && uTextured && nearWeight > 0.0 && distance < uBakeReach && n.y > BakeMinUp && !troughRead
                && uParallax > 0.0 && distance < uParallaxEnd)
            {
                float a = max(length(texDx.xz), 1e-6), b = max(length(texDy.xz), 1e-6), hi = max(a, b), lo = min(a, b);
                // The footprint's short axis, the long one at most 8 times it: continuous. A footprint finer than level 0 reads level 0, magnified.
                float level = max(log2(max(max(lo, hi / 8.0), 1e-6) / uBakeOrigin[0].z) + uBakeBias, 0.0);
                int k = clamp(int(floor(level)), 0, uBakeLevels - 1);
                // The page of the pixel's level. Where it is not baked yet (MaterialCache bakes the pages a view reads over a few frames) the
                // layers' march runs.
                vec2 q0;
                int s0 = bakePage(k, texWorld.xz, q0);
                // The next coarser where that one is missing, then the next finer: the footprint differs from one displaced triangle to the
                // next, so a pixel may read a level next to that of the pages kept round it (MaterialCache keeps one level a place).
                if (s0 < 0 && k + 1 < uBakeLevels) s0 = bakePage(++k, texWorld.xz, q0);
                if (s0 < 0 && k >= 2) { k -= 2; s0 = bakePage(k, texWorld.xz, q0); }
                if (s0 >= 0)
                {
                    vec2 at = texWorld.xz;
                    bool marksNear = false;
                    // pixelRelief's march over the stored span (BakeSpan × the distance's strength; the stored height is its share of it, so the march
                    // reads it as pixelRelief reads a layer's): where the ground is displaced, only the detail finer than the mesh's spacing (the height
                    // less its level at that spacing, baked with it: uBakeFine), the whole again as the displacement fades.
                    float strength = 1.0 - smoothstep(0.5 * uParallaxEnd, uParallaxEnd, distance);
                    float far = clamp(distance / uParallaxEnd, 0.0, 1.0);
                    int steps = int(round(mix(RELIEF_QUALITY >= 2 ? 16.0 : RELIEF_QUALITY >= 1 ? 6.0 : 4.0, RELIEF_QUALITY >= 2 ? 6.0 : RELIEF_QUALITY >= 1 ? 3.0 : 2.0, far)));
                    int sunSteps = int(round(mix(RELIEF_QUALITY >= 2 ? 8.0 : RELIEF_QUALITY >= 1 ? 3.0 : 2.0, RELIEF_QUALITY >= 2 ? 3.0 : RELIEF_QUALITY >= 1 ? 2.0 : 1.0, far)));
                    float whole = 1.0;
                    if (uDisplace > 0.0 && distance < uDisplaceEnd)
                    {
                        whole = smoothstep(0.6 * uDisplaceEnd, uDisplaceEnd, distance);
                        if (whole < 1.0) steps = min(RELIEF_QUALITY >= 2 ? 8 : 4, steps);
                    }
                    float depth = BakeSpan * strength;   // world units
                    // Where the displaced mesh carries the relief, the view ray runs through the fine relief alone, over its own span (BakeFineSpan): half
                    // the ray, so its steps are twice as close.
                    vec3 v = normalize(uEye - vWorld);
                    vec3 sun = normalize(uLightDir);   // not "l": RockBakeFragment patches the lighting at that line
                    // reliefMarch's rules: as many steps as the ray crosses texels of the level read, and the crossing halved before the point between
                    // its two ends is taken.
                    vec2 viewSpan = -v.xz / max(v.y, 0.25) * depth;
                    #ifdef TERRAIN_TRAILS
                    #endif
                    bool fineOnly = whole <= 0.0;
                    if (fineOnly) viewSpan *= BakeFineSpan / BakeSpan;
                    // The ray runs only through the band the height lies in: the fine relief's largest deviation over the page (uBakeDev), and over the
                    // pages of the ray's two ends where it leaves the pixel's; the whole span where the whole height is in it.
                    float band = fineOnly ? min(0.5 * texelFetch(uBakeDev, ivec3(0, 0, s0), 0).r, 0.5) : 0.5;
                    #ifdef TERRAIN_TRAILS
                    // A mark within the view ray's reach and a unit more (the sun's ray is the longer, but a mark is shallow: it shades no further than
                    // that): the layers' march runs, which reads the marks.
                    marksNear = trailShown > 0.0 && trailWithin(at, band * length(viewSpan) + 1.0);
                    #endif
                    if (!marksNear)
                    {
                    // Two steps for each pixel footprint the ray crosses (reliefMarch's rule, a footprint being the texel it reads), up to four times the
                    // quality's count; twice over the fine relief, whose ray is the shorter.
                    float texelM = uBakeOrigin[k].z;
                    // A read a step: in the pixel's page while the ray is in its image (the border with it), past it in the pages of the ray's two
                    // ends, looked up once here where the ray leaves the pixel's.
                    vec2 o = -band * viewSpan, reach = abs(o) / texelM + 1.5, qa = q0 + o / texelM, qb = q0 - o / texelM, oa = o;
                    int sa = s0, sb = s0;
                    if (any(lessThan(q0 - reach, vec2(0.0))) || any(greaterThan(q0 + reach, vec2(BakeSide))))
                    {
                        sa = bakePage(k, at + o, qa);
                        sb = bakePage(k, at - o, qb);
                        if (fineOnly)
                        {
                            if (sa >= 0) band = max(band, min(0.5 * texelFetch(uBakeDev, ivec3(0, 0, sa), 0).r, 0.5));
                            if (sb >= 0) band = max(band, min(0.5 * texelFetch(uBakeDev, ivec3(0, 0, sb), 0).r, 0.5));
                            o = -band * viewSpan;
                        }
                    }
                    // Two steps for each pixel footprint the ray crosses in the band (reliefMarch's rule, a footprint being the texel it reads).
                    steps = clamp(int(ceil(4.0 * band * length(viewSpan) / max(lo, texelM))), 2, steps * (fineOnly ? 1 : 4));
                    float stepDrop = 2.0 * band / float(steps), top = 0.5 + band;
                    vec2 rayStep = viewSpan * stepDrop;
                    float rayH = top, prevRay = top;
                    float h = bakedMarchHeight(s0, q0 + o / texelM, sa, qa + (o - oa) / texelM, sb, qb + (o + oa) / texelM, fineOnly, whole, at + o), prevH = h;
                    for (int i = 0; i < steps && h < rayH; i++)
                    {
                        prevH = h; prevRay = rayH;
                        o += rayStep; rayH -= stepDrop;
                        h = bakedMarchHeight(s0, q0 + o / texelM, sa, qa + (o - oa) / texelM, sb, qb + (o + oa) / texelM, fineOnly, whole, at + o);
                    }
                    if (h >= rayH && rayH < top)
                    {
                        vec2 back = rayStep;
                        float drop = stepDrop;
                        // The crossing lies in the last step: halved until it is under a texel (the height read is linear within one, so the point between
                        // the two ends is the crossing itself), a few times at most.
                        int halvings = clamp(int(ceil(log2(max(length(rayStep) / texelM, 1.0)))), 0, RELIEF_QUALITY >= 2 ? 4 : 2);
                        for (int halving = 0; halving < halvings; halving++)
                        {
                            back *= 0.5; drop *= 0.5;
                            float midRay = rayH + drop, midH = bakedMarchHeight(s0, q0 + (o - back) / texelM, sa, qa + (o - back - oa) / texelM, sb, qb + (o - back + oa) / texelM, fineOnly, whole, at + o - back);
                            if (midH >= midRay) { o -= back; rayH = midRay; h = midH; }
                            else { prevH = midH; prevRay = midRay; }
                        }
                        float above = prevRay - prevH, below = h - rayH;
                        o -= back * (below / max(above + below, 1e-5));
                    }
                    at += o;
                    if (sun.y > 0.0 && uSelfShadow > 0.0)
                    {
                        // The relief's shadow on the sun as the page holds it (BakeOutput: pixelRelief's sun march, run when the page was baked; MaterialCache
                        // bakes a page again as the sun moves), read where the view ray ended: in the pixel's page, else in that of the ray's end.
                        vec2 hi = vec2(BakeSide - 0.5), qf = q0 + o / texelM;
                        int sf = s0;
                        if (any(lessThan(qf, vec2(0.5))) || any(greaterThan(qf, hi)))
                        {
                            vec2 qfa = qa + (o - oa) / texelM;
                            bool first = all(greaterThanEqual(qfa, vec2(0.5))) && all(lessThanEqual(qfa, hi));
                            sf = first ? sa : sb;
                            qf = first ? qfa : clamp(qb + (o + oa) / texelM, vec2(0.5), hi);
                        }
                        if (sf >= 0) cacheShade = 1.0 - uSelfShadow * textureLod(uBakeShade, vec3(qf / BakeSide, float(sf)), 0.0).r * strength;
                    }
                    cacheMove = at - texWorld.xz;
                    cacheMarched = true;
                    #ifdef RELIEF_PASS
                    // The pass's targets, as the layers' march writes them below (no trough read here).
                    float passRise = dot(n.xz, cacheMove) / max(n.y, 0.3);
                    fragColour = vec4(cacheMove, cacheMove.y, passRise);
                    reliefSecond = vec4(cacheMove.x, passRise, cacheShade, 65504.0);
                    return;
                    #endif
                    }
                }
            }
            #endif
            if (!baked && nearWeight > 0.0)
            {
                HALF vec4 map = vec4(0.0);
                HALF vec4 colour = vec4(1.0);
                if (uHasMaps)
                {
                    map = texture(uOverlay, fract((texWorld.xz + uHalfWorld) * uRegion.zw));
                    map.r = max(map.r, map.g);
                    if (uFeature) map.a *= rockGroundBlend;
                    colour = texture(uColour, fract((texWorld.xz + uHalfWorld) * uRegion.zw)) * 1.2;
                }
                if (uTextured)
                {
                    ivec2 cell = clamp(ivec2(floor(world01 * uCellGrid)), ivec2(0), ivec2(uCellGrid) - 1);
                    uvec4 slots = texelFetch(uCells, ivec2(cell.x * 2, cell.y), 0);
                    uint slot4 = texelFetch(uCells, ivec2(cell.x * 2 + 1, cell.y), 0).r;
                    vec4 weights = texture(uBlendMap, world01);
                    float rest = max(0.0, 1.0 - dot(weights, vec4(1.0)));
                    HALF vec4 sumA = vec4(0.0);
                    vec4 sumN = vec4(0.0);
                    HALF float sumAbsorb = 0.0;
                    HALF float sumShade = 0.0;
                    HALF float sumCliff = 0.0;
                    HALF float total = 0.0, pending = 0.0;
                    float fieldInside;
                    ivec2 field = uFeature ? ivec2(-1) : fieldTile(texWorld.xz, fieldInside);
                    fieldLayer = field.y;
                    int single = field.x >= 0 ? field.x : uFeatureBiome;
                    // The pixel's relief first, once for all its biomes (pixelRelief), then the shading. Without the march (NO_MARCH) none.
                    ReliefOut relief = ReliefOut(vec2(0.0), vec2(0.0), vec2(0.0), 1.0);
                    // The cache marched it: the ground's move, and the cliff projections' from it (each projection's coordinate is one of x and z
                    // and the height, which the move changes by the slope).
                    if (cacheMarched)
                    {
                        float rise = dot(n.xz, cacheMove) / max(n.y, 0.3);
                        relief = ReliefOut(cacheMove / 5000.0, vec2(cacheMove.y, rise) / 5000.0, vec2(cacheMove.x, rise) / 5000.0, cacheShade);
                    }
                    #if defined(RELIEF_READ)
                    // The relief pass marched this pixel (TerrainRenderer.Resolve, docs/render-terrain.md "Relief pass"): its moves (in world units), shade
                    // and the puddles' trough (65504: none read).
                    if (!cacheMarched && uParallax > 0.0 && distance < uParallaxEnd)
                    {
                        vec4 marchedA = texelFetch(uReliefA, resolvePixel, 0), marchedB = texelFetch(uReliefB, resolvePixel, 0);
                        relief = ReliefOut(marchedA.xy / 5000.0, marchedA.zw / 5000.0, marchedB.xy / 5000.0, marchedB.z);
                        wetKnown = marchedB.w < 65000.0;
                        if (wetKnown) wetUnder = marchedB.w;
                    }
                    #elif !defined(NO_MARCH)
                    if (!cacheMarched && uParallax > 0.0 && distance < uParallaxEnd)
                    {
                        ReliefGather g = noGather();
                        if (single >= 0) gatherRelief(g, single, 1.0, slope, map);
                        else
                        {
                            for (int k = 0; k < 5; k++)
                            {
                                uint b; float wk;
                                blendSlot(k, slots, slot4, weights, rest, b, wk);
                                if (b < 254u && wk > 0.0) gatherRelief(g, int(b), wk, slope, map);
                            }
                        }
                        relief = pixelRelief(g, n, distance);
                        #ifdef RELIEF_PASS
                        // The pass's targets (read under RELIEF_READ above): the moves in world units, so half floats keep them to a 2000th.
                        fragColour = vec4(relief.ground * 5000.0, relief.cliffX * 5000.0);
                        reliefSecond = vec4(relief.cliffZ * 5000.0, relief.shade, wetKnown ? wetUnder : 65504.0);
                        return;
                        #endif
                    }
                    #endif
                    #ifdef RELIEF_PASS
                    discard;   // not marched: the resolve reads nothing here
                    #endif
                    // The ground side (resolveGroundSide): beside an object the relief fades out to the band's unmarched ground.
                    relief.ground *= groundSideKeep;
                    relief.cliffX *= groundSideKeep;
                    relief.cliffZ *= groundSideKeep;
                    relief.shade = mix(1.0, relief.shade, groundSideKeep);
                    #ifdef TERRAIN_TRAILS
                    trailPoint += relief.ground * 5000.0;
                    #endif
                    vec4 rockGroundTangentN = vec4(0.5, 0.5, 1.0, 1.0);
                    if (single >= 0)
                    {
                        // A map feature has one biome for its whole surface (the game builds its material for the biome at its origin).
                        #ifdef TERRAIN_SIMPLE
                        Surface s = biomeSimple(single, n, slope, map, colour, distance, relief);
                        #else
                        Surface s = biome(single, n, slope, map, colour, distance, relief);
                        #endif
                        sumA = s.albedo; sumN = s.normal; sumAbsorb = s.absorb; sumShade = s.shade; sumCliff = s.cliff; total = 1.0;
                        #if !defined(MATERIAL_BAKE) && !defined(RELIEF_PASS) && !defined(TERRAIN_NO_FEATURES)
                        if (uFeature && rockGroundBlend > 1.0 / 255.0)
                        {
                            vec3 savedWorld = texWorld, savedDx = texDx, savedDy = texDy;
                            vec3 underShares = tobUnderShares(rockBaseN);
                            vec3 rockView = normalize(vWorld - uEye);
                            vec2 besideDx = tobGroundFootprint(savedDx, rockView, rockGroundSmooth).xz;
                            vec2 besideDy = tobGroundFootprint(savedDy, rockView, rockGroundSmooth).xz;
                            float gSlope = 1.0 - rockGroundDispN.y;
                            ReliefOut gRelief = ReliefOut(vec2(0.0), vec2(0.0), vec2(0.0), 1.0);
                            HALF vec4 gA = vec4(0.0);
                            vec4 gN = vec4(0.0);
                            HALF float gAbs = 0.0, gSh = 0.0, gTot = 0.0;

                            // The soil and its tint at the pixel's own place, not under the rock (Shaders.MeshFragment groundSampleMaterial).
                            vec2 gWorld01 = (vWorld.xz + uHalfWorld) / (2.0 * uHalfWorld);
                            HALF vec4 gMap = vec4(0.0), gColour = vec4(1.0);
                            if (uHasMaps)
                            {
                                vec2 gUv = fract((vWorld.xz + uHalfWorld) * uRegion.zw);
                                gMap = textureGrad(uOverlay, gUv, savedDx.xz * uRegion.zw, savedDy.xz * uRegion.zw);
                                gMap.r = max(gMap.r, gMap.g);
                                gColour = textureGrad(uColour, gUv, savedDx.xz * uRegion.zw, savedDy.xz * uRegion.zw) * 1.2;
                            }
                            ivec2 gCell = clamp(ivec2(floor(gWorld01 * uCellGrid)), ivec2(0), ivec2(uCellGrid) - 1);
                            uvec4 gSlots = texelFetch(uCells, ivec2(gCell.x * 2, gCell.y), 0);
                            uint gSlot4 = texelFetch(uCells, ivec2(gCell.x * 2 + 1, gCell.y), 0).r;
                            vec4 gWeights = textureLod(uBlendMap, gWorld01, 0.0);
                            float gRest = max(0.0, 1.0 - dot(gWeights, vec4(1.0)));
                            #ifdef TERRAIN_SIMPLE
                            SimpleBlend gBlend = simpleBlend(gSlots, gSlot4, gWeights, gRest);
                            #endif

                            for (int read = 0; read < 3; read++)
                            {
                                float share = underShares[read];
                                if (share <= 0.0) continue;

                                vec2 under = tobUnder(rockBaseN, read);
                                texWorld.xz = vWorld.xz + under * rockFoldUp;
                                texDx.xz = savedDx.xz + under * rockFoldRise.x;
                                texDy.xz = savedDy.xz + under * rockFoldRise.y;
                                float widen = tobGroundWiden(texDx.xz, texDy.xz, besideDx, besideDy);
                                texDx.xz *= widen;
                                texDy.xz *= widen;
                                #ifdef TERRAIN_SIMPLE
                                if (gBlend.best < 254u)
                                {
                                    Surface gs = groundSimple(gBlend, rockGroundDispN, gSlope, gMap, gColour, distance, gRelief);
                                    gA += gs.albedo * share; gN += gs.normal * share; gAbs += gs.absorb * share; gSh += gs.shade * share; gTot += share;
                                }
                                #else
                                for (int gk = 0; gk < 5; gk++)
                                {
                                    uint gb; float gwk;
                                    blendSlot(gk, gSlots, gSlot4, gWeights, gRest, gb, gwk);
                                    if (gb >= 254u || gwk <= 0.0) continue;
                                    gwk *= share;
                                    Surface gs = biome(int(gb), rockGroundDispN, gSlope, gMap, gColour, distance, gRelief);
                                    gA += gs.albedo * gwk;
                                    gN += gs.normal * gwk;
                                    gAbs += gs.absorb * gwk;
                                    gSh += gs.shade * gwk;
                                    gTot += gwk;
                                }
                                #endif
                            }
                            texWorld = savedWorld;
                            texDx = savedDx;
                            texDy = savedDy;
                            if (gTot > 0.0)
                            {
                                rockIndirectShare = tobIndirectShare(rockGroundBlend, sumA.rgb, gA.rgb / gTot);
                                sumA = mix(sumA, gA / gTot, rockGroundBlend);
                                rockGroundTangentN = gN / gTot;
                                rockGroundAbsorb = gAbs / gTot;
                                sumAbsorb = mix(sumAbsorb, rockGroundAbsorb, rockGroundBlend);
                                sumShade = mix(sumShade, gSh / gTot, rockGroundBlend);
                            }
                        }
                        #endif
                    }
                    #ifdef TERRAIN_SIMPLE
                    else
                    {
                        // The simple material (TerrainSimpleShading): the pixel's strongest biome and the next one close to it.
                        // They stand for every resident biome's share, so the loading ones' (pending) weighs as in the full blend.
                        SimpleBlend g = simpleBlend(slots, slot4, weights, rest);
                        pending = g.loading;
                        if (g.best < 254u)
                        {
                            Surface s = groundSimple(g, n, slope, map, colour, distance, relief);
                            sumA = s.albedo * g.resident;
                            sumN = s.normal * g.resident;
                            sumAbsorb = s.absorb * g.resident;
                            sumShade = s.shade * g.resident;
                            sumCliff = s.cliff * g.resident;
                            total = g.resident;
                        }
                    }
                    #else
                    else
                    {
                        for (int k = 0; k < 5; k++)
                        {
                            uint b; float wk;
                            blendSlot(k, slots, slot4, weights, rest, b, wk);
                            if (b == 254u && wk > 0.0) pending += wk;   // biome still loading: its share shows the ground colour
                            if (b >= 254u || wk <= 0.0) continue;
                            Surface s = biome(int(b), n, slope, map, colour, distance, relief);
                            sumA += s.albedo * wk;
                            sumN += s.normal * wk;
                            sumAbsorb += s.absorb * wk;
                            sumShade += s.shade * wk;
                            sumCliff += s.cliff * wk;
                            total += wk;
                        }
                    }
                    #endif
                    uint fallback = slot4 < 254u ? slot4 : slots.x;
                    if (total <= 0.0 && pending <= 0.0 && fallback < 254u)
                    {
                        #ifdef TERRAIN_SIMPLE
                        Surface s = biomeSimple(int(fallback), n, slope, map, colour, distance, ReliefOut(vec2(0.0), vec2(0.0), vec2(0.0), 1.0));
                        #else
                        Surface s = biome(int(fallback), n, slope, map, colour, distance, ReliefOut(vec2(0.0), vec2(0.0), vec2(0.0), 1.0));
                        #endif
                        sumA = s.albedo; sumN = s.normal; sumAbsorb = s.absorb; sumShade = s.shade; sumCliff = s.cliff; total = 1.0;
                    }
                    if (total > 0.0) { albedo = sumA / total; sumN /= total; absorbance = sumAbsorb / total; reliefShade = mix(1.0, sumShade / total, nearWeight); cliffWeight = (sumCliff / total) * nearWeight; bakeTangent = sumN.rgb * 2.0 - 1.0; bakeTangent = dot(bakeTangent, bakeTangent) > 1e-8 ? normalize(bakeTangent) : vec3(0.0, 0.0, 1.0); }
                    else { albedo = vec4(0.6, 0.55, 0.45, 0.2); sumN = vec4(0.5, 0.5, 1.0, 1.0); }
                    // Biomes still loading show the ground colour in their share.
                    if (total > 0.0) nearWeight *= total / (total + pending);
                    else if (pending > 0.0) nearWeight = 0.0;
                    if (uDebug == 1) albedo = vec4(weights.rgb + weights.a * vec3(1.0, 1.0, 0.0) + rest * vec3(1.0), 1.0);
                    if (TERRAIN_NORMAL_MAPS)
                    {
                        // Tangent frame as the game builds it for terrain: binormal = n x (-1, 0, 0), tangent = binormal x n.
                        vec3 bn = normalize(cross(n, vec3(-1.0, 0.0, 0.0)));
                        vec3 t = normalize(cross(bn, n));
                        vec3 tn = sumN.rgb * 2.0 - 1.0;
                        shadingNormal = normalize(mix(n, normalize(t * tn.x + bn * tn.y + n * tn.z), nearWeight));
                    }
                    #if !defined(MATERIAL_BAKE) && !defined(RELIEF_PASS) && !defined(TERRAIN_NO_FEATURES)
                    if (uFeature && rockGroundBlend > 1.0 / 255.0)
                    {
                        bool haveSun = uAtmoParams.x > 0.5
                            ? (max(uAtmoSunLight.r, max(uAtmoSunLight.g, uAtmoSunLight.b)) > 1e-4 && dot(uAtmoLight.xyz, uAtmoLight.xyz) > 0.5)
                            : true;
                        vec3 toSun = uAtmoParams.x > 0.5 && haveSun ? normalize(uAtmoLight.xyz) : normalize(uLightDir);
                        if (haveSun) rockBandSun = tobSunFace(rockBaseN, rockGroundSmooth, toSun, rockGroundBlend);
                        vec3 gShadeN = rockGroundDispN;
                        if (TERRAIN_NORMAL_MAPS)
                        {
                            vec3 gBn = normalize(cross(rockGroundDispN, vec3(-1.0, 0.0, 0.0)));
                            vec3 gT = normalize(cross(gBn, rockGroundDispN));
                            vec3 gTn = rockGroundTangentN.rgb * 2.0 - 1.0;
                            gShadeN = normalize(mix(rockGroundDispN, normalize(gT * gTn.x + gBn * gTn.y + rockGroundDispN * gTn.z), nearWeight));
                        }
                        vec3 rockGroundBlendN = normalize(mix(rockGroundSmooth, gShadeN, rockGroundShape));
                        // Both direct and indirect normals track rockIndirectShare so the lit transition stays monotonic (Shaders.MeshFragment
                        // groundBlendSurface).
                        groundBandNormals(shadingNormal, rockBaseN, rockGroundSmooth, rockGroundBlendN, rockIndirectShare,
                            groundFilletTurn(rockBaseN, rockGroundSmooth, toSun, haveSun) * rockBandRise, n, atmoIndirectNormal);
                        atmoFilletShare = rockIndirectShare;
                        atmoBandFace = rockBaseN;
                        atmoBandGround = rockGroundSmooth;
                    }
                    #endif
                }
                else albedo = vec4(uHasMaps ? colour.rgb / 1.2 : heightTint(vWorld.y), 0.2);
            }
            #ifdef RELIEF_PASS
            discard;   // the layers are not shaded here: nothing marched
            #endif
            if (nearWeight < 1.0)
            {
                // Far: the blended biome ground colour (what the textured layers fade to), tinted by the colour map.
                vec3 far = uHasGround && uTextured ? texture(uGround, world01).rgb : heightTint(vWorld.y);
                if (uHasWorldColour && uTextured) far *= texture(uWorldColour, world01).rgb * 1.2;
                albedo = mix(vec4(far, 0.2), albedo, nearWeight);
                absorbance = mix(0.5, absorbance, nearWeight);
            }

            #ifdef TERRAIN_TRAILS
            // The ground trails (docs/render-terrain.md "Ground trails"): the marks' slopes on the shading normal, over the pixel's footprint (at least
            // a texel and a bit) so fine marks do not shimmer, and pressed ground a little darker, which is what shows of them from afar.
            trailShown *= groundSideKeep;   // the contact band has no trails (resolveGroundSide)
            if (trailShown > 0.0 && trailWithin(trailPoint, 3.0))
            {
                float e = clamp(max(length(texDx.xz), length(texDy.xz)), 0.08, 2.0);
                float hx = trailHeightAt(trailPoint + vec2(e, 0.0)) - trailHeightAt(trailPoint - vec2(e, 0.0));
                float hz = trailHeightAt(trailPoint + vec2(0.0, e)) - trailHeightAt(trailPoint - vec2(0.0, e));
                shadingNormal = normalize(shadingNormal - vec3(hx, 0.0, hz) * 0.5 / e * trailShown);
                albedo.rgb *= 1.0 - 0.15 * trailShown * clamp(-trailHeightAt(trailPoint) / uTrailDepth, 0.0, 1.0);
            }
            #endif

            // Blood on the ground (docs/game/blood-decals.md): the cell's decal texture over the albedo, the gloss kept (the game's TerrainBlood pass into the G-buffer).
            // Sampled at texWorld.xz (undisplaced), matching the ground layers and trails so displacement does not slide blood across cell edges.
            if (uBloodCount > 0)
            {
                vec2 bloodUv = (texWorld.xz + uHalfWorld) / uBloodCellSize;
                vec2 bloodCell = floor(bloodUv);
                for (int k = 0; k < uBloodCount; k++)
                {
                    if (uBloodCells[k].xy != bloodCell) continue;
                    vec4 blood = textureLod(uBlood, vec3(bloodUv - bloodCell, uBloodCells[k].z), 0.0);
                    albedo.rgb = mix(albedo.rgb, blood.rgb, clamp(blood.a, 0.0, 1.0));
                    break;
                }
            }

            // The game's wetness (common/wet.hlsl, terrainfp4.hlsl): the rain's wetness plus the water line (a 2-unit edge) on an absorbance of 1 - gloss plus
            // the layers'. A rock bake (ROCK_BAKE) skips makeWet entirely: makeWet brightens dry matte albedo by 1 + 0.2143 * absorbance even at wet = 0,
            // and ImpostorShaders.RockFragmentNative applies makeWet at draw time.
            float wetAmount = uWaterHeight > -1.0e5 ? uWeatherWet.x : 0.0;
            // The ground's height for the water line: the relief's own at the pixel where it was read (reliefUnder), not the displaced mesh's, whose
            // triangles drew the wet edge along the shore in straight steps.
            float shoreY = wetKnown ? terrainHeightExact(vWorld.xz) - wetUnder : vWorld.y;
            #if !defined(MATERIAL_BAKE) && !defined(ROCK_BAKE)
            makeWet(albedo, wetAmount, 1.0 - albedo.a + absorbance, uWaterHeight - shoreY, 2.0);
            #endif
            // The wet world's puddles (Meitou, the "Rain drops and puddles" row), above the water line only.
            // The hollow's thirteen heights are read only where wetGround goes on to use them.
            float puddleWater = 0.0;
            #ifndef TERRAIN_NO_PUDDLES
            float puddlesShown = 1.0 - smoothstep(1200.0, 3000.0, distance);
            if (uWetWorld > 0.5 && wetAmount > 0.2 && shoreY > uWaterHeight + 2.0 && wetGroundShows(n, wetAmount, puddlesShown))
                puddleWater = wetGround(vWorld, n, absorbance, wetAmount, uWeatherWet.y, max(length(dFdx(vWorld.xz)), length(dFdy(vWorld.xz))),
                    puddleHollow(vWorld.xz) + clamp(wetUnder / 1.5, -0.3, 0.3), puddlesShown, shadingNormal, albedo);
            #ifndef TERRAIN_NO_FEATURES
            // The soaked soil round a puddle at a rock's foot goes on into its band (Shaders.MeshFragment wetGroundBand).
            float soakShown = rockGroundBlend * (1.0 - rockBandRise) * puddlesShown;
            if (soakShown > 0.0 && uWetWorld > 0.5 && vWorld.y > uWaterHeight + 2.0 && wetGroundShows(rockGroundSmooth, wetAmount, soakShown))
                wetGroundSoak(albedo, wetPuddleOver(vWorld.xz, rockGroundSmooth, rockGroundAbsorb, wetAmount, puddleHollow(vWorld.xz), 0.0), 0.0, soakShown);
            #endif
            #endif

            #if !defined(RELIEF_PASS) && !defined(MATERIAL_BAKE)
            if (!uFeature && uCliffDisplace.x > 0.0 && cliffWeight > 0.0 && distance < uCliffDisplace.y)
            {
                float mW = smoothstep(uCliffDisplace.z, uCliffDisplace.z + 0.16, 1.0 - n.y) * cliffWeight;
                float mFade = 1.0 - smoothstep(0.60 * uCliffDisplace.y, uCliffDisplace.y, distance);
                if (mW > 0.0 && mFade > 0.0)
                {
                    float mSeg = max(0.85, distance * 0.0048) / max(uCliffDisplace.w, 0.15);
                    vec3 upRef = abs(n.y) < 0.92 ? vec3(0.0, 1.0, 0.0) : vec3(1.0, 0.0, 0.0);
                    vec3 t1 = normalize(cross(upRef, n));
                    vec3 t2 = cross(n, t1);
                    float eps = max(mSeg * 0.75, 1.2);
                    float s0 = cliffStrata(texWorld, mSeg);
                    float sx = (cliffStrata(texWorld + t1 * eps, mSeg) - s0) / eps;
                    float sy = (cliffStrata(texWorld + t2 * eps, mSeg) - s0) / eps;
                    float nStr = clamp(uCliffDisplace.x * 0.42 * mW * mFade, 0.0, 3.2);
                    shadingNormal = normalize(shadingNormal - t1 * clamp(sx * nStr, -0.65, 0.65) - t2 * clamp(sy * nStr, -0.65, 0.65));
                    reliefShade *= clamp(1.0 + s0 * 0.30 * mW * mFade, 0.72, 1.16);
                }
            }
            #endif
            // Open puddle water sits level above the troughs, so the dry relief's parallax self-shadow does not stripe the water reflection.
            atmoSelfShadow = mix(reliefShade * rockBandSun, 1.0, puddleWater);
            atmoSurfaceNormal = n;
            // A trough displaced below the ground looks up the sun shadow from the ground, where the flat shadow casters are, not from under them.
            bool displaced = (uDisplace > 0.0 && distance < uDisplaceEnd) || (!uFeature && uCliffDisplace.x > 0.0 && distance < uCliffDisplace.y);
            if (displaced || rockGroundShape > 0.0)
            {
                float underGround = max(terrainHeight(vWorld.xz) - vWorld.y, 0.0);
                atmoShadowLift = max(displaced ? underGround : 0.0, (underGround + 0.6) * rockGroundShape);
            }
            else atmoShadowLift = 0.0;
            vec3 l = normalize(uLightDir);
            float diff = max(dot(shadingNormal, l), 0.0) * reliefShade;
            vec3 v = normalize(uEye - vWorld);
            float gloss = clamp(albedo.a, 0.0, 1.0);
            vec3 colourOut;
            // Game sky: the game's deferred lighting (docs/formats/lighting.md); terrainfp4.hlsl writes the biome albedo's alpha as the gloss.
            giInterior = uCutVolumes > 0u && inCutVolume(vWorld);
            if (uAtmoParams.x > 0.5) colourOut = kenshiLight(albedo.rgb, shadingNormal, v, gloss, vWorld);
            else
            {
                // The viewer's plain lighting (the simple sky); the game sky above does not need it.
                vec3 ambient = mix(uAmbientGround, uAmbientSky, 0.5 + 0.5 * shadingNormal.y);
                float spec = pow(max(dot(shadingNormal, normalize(l + v)), 0.0), 8.0 + 40.0 * gloss) * gloss * 0.25;
                colourOut = albedo.rgb * (ambient + diff * uSunColour) + spec * diff * uSunColour;
            }
            if (uDebug == 3) colourOut = vec3(0.5) * (0.3 + 0.7 * diff);
            colourOut = atmoApply(colourOut, uEye, vWorld);   // aerial perspective (AtmosphereShaders)

            if (uGrid && max(abs(vWorld.x), abs(vWorld.z)) <= 500.0)
            {
                // Anti-aliased lines a pixel wide (two on the hundreds), by the distance to the nearest line in screen derivatives.
                vec2 w = fwidth(vWorld.xz);
                vec2 m10 = abs(fract(vWorld.xz / 10.0 + 0.5) - 0.5) * 10.0 / w;
                vec2 m100 = abs(fract(vWorld.xz / 100.0 + 0.5) - 0.5) * 100.0 / w;
                float minor = 1.0 - clamp(min(m10.x, m10.y), 0.0, 1.0);
                float major = 1.0 - clamp(min(m100.x, m100.y) - 0.5, 0.0, 1.0);
                vec2 axis = 1.0 - clamp(abs(vWorld.xz) / w - 0.5, 0.0, 1.0);
                colourOut = mix(colourOut, vec3(0.15), 0.35 * minor);
                colourOut = mix(colourOut, vec3(0.1), 0.75 * major);
                colourOut = mix(colourOut, vec3(1.0, 0.45, 0.4), 0.8 * axis.y);   // the X axis (z = 0) red
                colourOut = mix(colourOut, vec3(0.45, 0.6, 1.0), 0.8 * axis.x);   // the Z axis (x = 0) blue
            }
            fragColour = vec4(colourOut, 1.0);
        }
        """;

    /// <summary>
    /// <see cref="Fragment"/> for the instanced <see cref="MeshVertex"/>: the feature's biome per instance instead of the uniform.
    /// </summary>
    public static readonly string MeshFragment = PerInstanceBiome(Fragment, fade: true);

    /// <summary>
    /// <see cref="MeshFragment"/> without the cross-fade's <c>discard</c>, for the placements that are not mid-fade (no discard anywhere in the
    /// program, so the depth test runs before it; <see cref="EarlyDepth"/>).
    /// </summary>
    public static readonly string MeshFragmentSolid = PerInstanceBiome(Fragment, fade: false);

    /// <summary>
    /// <paramref name="fragment"/> with the feature biome and the cross-fade per placement (flat inputs from the mesh vertex stage) instead of the
    /// uniform; <paramref name="fade"/> keeps the cross-fade's dither <c>discard</c>.
    /// </summary>
    static string PerInstanceBiome(string fragment, bool fade)
    {
        const string uniform = "uniform int uFeatureBiome;";
        if (!fragment.Contains(uniform))
            throw new InvalidOperationException("TerrainShaders.Fragment no longer declares uFeatureBiome.");
        const string featureInputs = "in vec3 vTexWorld;\nflat in int vFeatureBiome;\n#define uFeatureBiome vFeatureBiome\nflat in float vFade;\n"
            + "flat in float vRockBand;\n#define TOB_ROCK_BAND (vRockBand > 0.0 ? vRockBand : (vRockBand < 0.0 ? 0.0 : TOB_ROCK_HEIGHT))\n";
        string f = fragment.Replace(uniform, featureInputs);
        const string texWorldLine = "texWorld = uHeightNormals ? vNormal : vWorld;";
        if (!f.Contains(texWorldLine))
            throw new InvalidOperationException("TerrainShaders.Fragment no longer sets texWorld from vWorld.");
        f = f.Replace(texWorldLine, "texWorld = uHeightNormals ? vNormal : vTexWorld;");
        // A rock crossfading with its impostor (docs/impostors.md section 13): the cull's dither threshold in the placement's row 1 w, as the foliage
        // meshes dither (a threshold in (0, 1) keeps that share of the pixels; 0, what every other placement has, keeps all).
        const string wireframe = "if (uWireframe) { fragColour = vec4(0.1, 0.1, 0.1, 1.0); return; }";
        int at = f.IndexOf(wireframe, StringComparison.Ordinal);
        if (at < 0)
            throw new InvalidOperationException("TerrainShaders.Fragment no longer starts with the wireframe line.");
        return !fade ? f : f.Insert(at,
            "if (vFade > 0.0 && vFade < 1.0 && fract(52.9829189 * fract(dot(gl_FragCoord.xy, vec2(0.06711056, 0.00583715)))) " +
            ">= vFade) discard;\n            ");
    }

    // ---- the native model (docs/renderer-native.md 3.3, step O): the texts above through NativeShaders.Port, bodies unchanged ----

    /// <summary>
    /// Set of <see cref="ConstantsBlock"/> (after the native model's frame set 0 and bindless set 1).
    /// </summary>
    public const int ConstantsSet = 2;

    /// <summary>
    /// The terrain's own per-segment values (set 2, binding 0, a dynamic uniform buffer in the frame's constants; <see cref="TerrainConstants"/> is
    /// the C# side): what <c>TerrainRenderer.Apply</c> and <c>BindHeights</c> set as loose uniforms, and the bindless indices of the terrain's
    /// textures. Too big for the 128-byte push range, and the same for every draw of a segment.
    /// </summary>
    public const string ConstantsBlock = """
        layout(std140, set = 2, binding = 0) uniform TerrainConstants
        {
            vec4 coarseRect;
            vec4 fineRect;
            vec4 region;
            vec3 sunColour;
            float waterHeight;
            vec3 ambientSky;
            float halfWorld;
            vec3 ambientGround;
            float farStart;
            vec2 coarseCells;
            vec2 fineCells;
            vec2 cellGrid;
            float fineBand;
            float farEnd;
            bool hasFine;
            bool wireframe;
            bool heightNormals;
            bool textured;
            bool normalMaps;
            bool hasMaps;
            int mapState;
            int debug;
            bool feature;
            int featureBiome;
            bool hasGround;
            bool hasWorldColour;
            uint heightCoarse;
            uint heightFine;
            uint diffuse;
            uint normal;
            uint params;
            uint cells;
            uint blendMap;
            uint overlay;
            uint colour;
            uint ground;
            uint worldColour;
            bool grid;
            float cliffEps;
            uint interiorMask;
            bool interiorCut;
            uint blood;
            int bloodCount;
            float bloodCellSize;
            uint height;
            float parallax;
            vec4 bloodCells[32];
            float displace;
            uint relief;
            float displaceEnd;
            float parallaxEnd;
            float overlayRelief;
            float selfShadow;
            float tessDetail;
            float rockRound;
            vec2 fieldOrigin;
            float fieldTile;
            int fieldColumns;
            int fieldCount;
            uint fieldTiles;
            float maxDepth;
            float targetSlope;
            float scaleFollow;
            float cliffScale;
            uint groundSide;
            float pixelScale;
            float broadCut;
            int reliefQuality;
            uint diffuseFar;
            uint normalFar;
            float farLod;
            uint bakeAlbedo;
            uint bakeNormal;
            int bakeLevels;
            vec4 bakeOrigin[8];
            float bakeReach;
            uint trails;
            float trailDepth;
            float trailMesh;
            vec4 trailWindow;
            uint trailFine;
            float bakeBias;
            uint trailCells;
            uint resolveG;
            vec4 trailFineWindow;
            uint resolveDepth;
            uint reliefA;
            uint reliefB;
            mat4 resolveInverse;
            vec4 rockDisplace;
            vec4 cliffDisplace;
            vec4 cliffExtra;
            uint diffuseMid;
            uint normalMid;
            uint diffuseHigh;
            uint normalHigh;
            vec4 puddleHollowRect;
            uint puddleHollow;
        } terrain;
        #ifdef TERRAIN_FEEDBACK
        layout(std430, set = 2, binding = 1) buffer TerrainFeedbackBuffer
        {
            uint need[256];
        } terrainFeedback;
        #endif

        """;

    /// <summary>
    /// The per-draw values of a patch (<see cref="TerrainPush"/> is the C# side; std430): <c>uNode</c>, <c>uMorph</c> and
    /// <c>uEdges</c>.
    /// </summary>
    public const string PushMembers = """
            vec4 node;
            vec2 morph;
            float edges;
        """;

    /// <summary>
    /// The terrain's uniforms: <see cref="ConstantsBlock"/> members, the textures by bindless index (the array each one's format selects: the layer
    /// arrays in <c>textures2DArray</c>, the integer blend cells in <c>utextures2D</c>), the patch's node in the push block. The camera, light and
    /// fog are <see cref="ViewConstants"/> (<see cref="NativeShaders.ViewMap"/>).
    /// </summary>
    static readonly Dictionary<string, string> NativeMap = new()
    {
        ["uHeightCoarse"] = "textures2D[terrain.heightCoarse]",
        ["uHeightFine"] = "textures2D[terrain.heightFine]",
        ["uPuddleHollow"] = "textures2D[terrain.puddleHollow]",
        ["uPuddleHollowRect"] = "terrain.puddleHollowRect",
        ["uCoarseRect"] = "terrain.coarseRect",
        ["uCoarseCells"] = "terrain.coarseCells",
        ["uFineRect"] = "terrain.fineRect",
        ["uFineCells"] = "terrain.fineCells",
        ["uFineBand"] = "terrain.fineBand",
        ["uHasFine"] = "terrain.hasFine",
        ["uNode"] = "pc.node",
        ["uMorph"] = "pc.morph",
        ["uEdges"] = "pc.edges",
        ["uSunColour"] = "terrain.sunColour",
        ["uAmbientSky"] = "terrain.ambientSky",
        ["uAmbientGround"] = "terrain.ambientGround",
        ["uWireframe"] = "terrain.wireframe",
        ["uGrid"] = "terrain.grid",
        ["uHeightNormals"] = "terrain.heightNormals",
        ["uWaterHeight"] = "terrain.waterHeight",
        ["uTextured"] = "terrain.textured",
        ["uNormalMaps"] = "terrain.normalMaps",
        ["uHasMaps"] = "terrain.hasMaps",
        ["uMapState"] = "terrain.mapState",
        ["uDebug"] = "terrain.debug",
        ["uFeature"] = "terrain.feature",
        ["uFeatureBiome"] = "terrain.featureBiome",
        ["uFarStart"] = "terrain.farStart",
        ["uFarEnd"] = "terrain.farEnd",
        ["uCliffEps"] = "terrain.cliffEps",
        ["uHasGround"] = "terrain.hasGround",
        ["uHasWorldColour"] = "terrain.hasWorldColour",
        ["uDiffuse"] = "textures2DArray[terrain.diffuse]",
        ["uNormal"] = "textures2DArray[terrain.normal]",
        ["uDiffuseMid"] = "textures2DArray[terrain.diffuseMid]",
        ["uNormalMid"] = "textures2DArray[terrain.normalMid]",
        ["uDiffuseHigh"] = "textures2DArray[terrain.diffuseHigh]",
        ["uNormalHigh"] = "textures2DArray[terrain.normalHigh]",
        ["uDiffuseFar"] = "textures2DArray[terrain.diffuseFar]",
        ["uNormalFar"] = "textures2DArray[terrain.normalFar]",
        ["uFarLod"] = "terrain.farLod",
        ["uParams"] = "textures2D[terrain.params]",
        ["uCells"] = "utextures2D[terrain.cells]",
        ["uBlendMap"] = "textures2D[terrain.blendMap]",
        ["uOverlay"] = "textures2D[terrain.overlay]",
        ["uColour"] = "textures2D[terrain.colour]",
        ["uGround"] = "textures2D[terrain.ground]",
        ["uWorldColour"] = "textures2D[terrain.worldColour]",
        ["uRegion"] = "terrain.region",
        ["uCellGrid"] = "terrain.cellGrid",
        ["uHalfWorld"] = "terrain.halfWorld",
        ["uInteriorMask"] = "textures2D[terrain.interiorMask]",
        ["uInteriorCut"] = "terrain.interiorCut",   // declared by the cut patch variants and the meshes' colour program (InteriorMaskRenderer.WithCut)
        ["uCutVolumes"] = "view.cutVolumes",
        ["uCutRanges"] = "view.cutRanges",
        ["uCutPlanes"] = "view.cutPlanes",
        ["uBlood"] = "textures2DArray[terrain.blood]",
        ["uBloodCount"] = "terrain.bloodCount",
        ["uBloodCellSize"] = "terrain.bloodCellSize",
        ["uBloodCells"] = "terrain.bloodCells",
        ["uHeight"] = "textures2DArray[terrain.height]",
        ["uParallax"] = "terrain.parallax",
        ["uDisplace"] = "terrain.displace",
        ["uRelief"] = "textures2D[terrain.relief]",
        ["uDisplaceEnd"] = "terrain.displaceEnd",
        ["uParallaxEnd"] = "terrain.parallaxEnd",
        ["uOverlayRelief"] = "terrain.overlayRelief",
        ["uSelfShadow"] = "terrain.selfShadow",
        ["uTessDetail"] = "terrain.tessDetail",
        ["uRockRound"] = "terrain.rockRound",
        ["uFieldTiles"] = "utextures2D[terrain.fieldTiles]",
        ["uFieldOrigin"] = "terrain.fieldOrigin",
        ["uFieldTile"] = "terrain.fieldTile",
        ["uFieldColumns"] = "terrain.fieldColumns",
        ["uFieldCount"] = "terrain.fieldCount",
        ["uMaxDepth"] = "terrain.maxDepth",
        ["uTargetSlope"] = "terrain.targetSlope",
        ["uScaleFollow"] = "terrain.scaleFollow",
        ["uCliffScale"] = "terrain.cliffScale",
        ["uPixelScale"] = "terrain.pixelScale",
        ["uBroadCut"] = "terrain.broadCut",
        ["uReliefQuality"] = "terrain.reliefQuality",
        ["uBakeHeight"] = "textures2DArray[terrain.bakeNormal]",
        ["uBakeShade"] = "textures2DArray[terrain.bakeAlbedo]",
        ["uBakeTable"] = "textures2DArray[uint(terrain.bakeOrigin[7].x)]",
        ["uBakeFine"] = "textures2DArray[uint(terrain.bakeOrigin[7].y)]",
        ["uBakeDev"] = "textures2DArray[uint(terrain.bakeOrigin[7].z)]",
        ["uBakeDevBlocks"] = "textures2DArray[uint(terrain.bakeOrigin[7].w)]",
        ["uBakeLevels"] = "terrain.bakeLevels",
        ["uBakeOrigin"] = "terrain.bakeOrigin",
        ["uBakeReach"] = "terrain.bakeReach",
        ["uBakeBias"] = "terrain.bakeBias",
        ["uTrails"] = "textures2D[terrain.trails]",
        ["uTrailDepth"] = "terrain.trailDepth",
        ["uTrailMesh"] = "terrain.trailMesh",
        ["uTrailWindow"] = "terrain.trailWindow",
        ["uTrailsFine"] = "textures2D[terrain.trailFine]",
        ["uTrailCells"] = "textures2D[terrain.trailCells]",
        ["uTrailFineWindow"] = "terrain.trailFineWindow",
        ["uResolveG"] = "textures2D[terrain.resolveG]",
        ["uReliefA"] = "textures2D[terrain.reliefA]",
        ["uReliefB"] = "textures2D[terrain.reliefB]",
        ["uGroundSide"] = "textures2D[terrain.groundSide]",
        ["uGroundSideOn"] = "(terrain.groundSide != 0u)",
        ["uResolveDepth"] = "textures2D[terrain.resolveDepth]",
        ["uResolveInverse"] = "terrain.resolveInverse",
        ["uRockDisplace"] = "terrain.rockDisplace",
        ["uCliffDisplace"] = "terrain.cliffDisplace",
        ["uCliffExtra"] = "terrain.cliffExtra",
    };

    /// <summary>
    /// The derivative control extension line, moved up to the <c>#version</c> line in the native texts.
    /// </summary>
    const string DerivativeControl = "#extension GL_ARB_derivative_control : require\n";

    /// <summary>
    /// The native variant of a terrain text: <see cref="NativeShaders.Port"/> with <see cref="NativeMap"/> and <see cref="PushMembers"/>, and
    /// <see cref="ConstantsBlock"/> after the prelude. Only declarations move: <see cref="Fragment"/>'s <c>#extension</c> line goes up to
    /// right after <c>#version</c> (an extension directive must come before the prelude's declarations).
    /// </summary>
    static string Native(string legacy, string pushMembers = PushMembers)
    {
        const string preludeEnd = "#define gl_VertexID gl_VertexIndex\n";
        string text = NativeShaders.Port(RenderOrigin.Relative(legacy), NativeShaders.Map(NativeMap), pushMembers);
        int at = text.IndexOf(preludeEnd, StringComparison.Ordinal);
        if (at < 0)
            throw new InvalidOperationException("TerrainShaders.Native: the native prelude no longer ends with the gl_VertexID define.");
        text = text.Insert(at + preludeEnd.Length, ConstantsBlock);
        if (text.Contains(DerivativeControl, StringComparison.Ordinal))
        {
            text = text.Replace(DerivativeControl, "", StringComparison.Ordinal).Replace("#version 450\n", "#version 450\n" + DerivativeControl,
                    StringComparison.Ordinal);
        }
        return text;
    }

    /// <summary>
    /// <paramref name="native"/> with <c>uFeature</c> fixed: the patches are never a map feature, the TERRAIN-mode meshes always are
    /// (<c>TerrainRenderer.PrepareConstants</c>). Read at run time, the features' ground band kept its registers in the ground's programs, which leave it out
    /// (<c>TERRAIN_NO_FEATURES</c>).
    /// </summary>
    static string OfFeature(string native, bool feature)
    {
        string text = Regex.Replace(native, @"\bterrain\.feature\b", feature ? "true" : "false");
        return feature ? text : Defined(text, "TERRAIN_NO_FEATURES");
    }

    /// <summary>
    /// A native terrain text with the normal-map switch or the relief quality fixed. Null leaves the runtime uniform in place; a value emits a
    /// <c>#define</c> before <see cref="VariantDefaults"/> so the preprocessor takes the literal path. The uniforms stay in the constants block for
    /// the ABI.
    /// </summary>
    static string Variant(string native, bool? normalMaps = null, int? reliefQuality = null)
    {
        string defines = (normalMaps is { } maps ? $"#define {TerrainNormalMaps} {(maps ? "true" : "false")}\n" : "")
            + (reliefQuality is { } quality ? $"#define {ReliefQualityName} {quality}\n#define {ReliefCapName} {ReliefCap(quality)}\n" : "");
        if (defines.Length == 0) return native;
        int line = native.IndexOf('\n');
        if (line < 0)
            throw new InvalidOperationException("TerrainShaders.Variant: the native text has no version line.");
        return native.Insert(line + 1, defines);
    }

    /// <summary>
    /// The rock bake's extra push members (after <see cref="PushMembers"/>; std430 offsets 32, 48, 64, 80; <see cref="TerrainBakePush"/> is the C#
    /// side): the frame's direction (towards the viewer; w the distance the material is shaded at), its image axes and the output pass.
    /// </summary>
    public const string RockBakePushMembers = PushMembers + """

            vec4 bakeDir;
            vec4 bakeRight;
            vec4 bakeUp;
            int bakePass;
        """;

    /// <summary>
    /// <see cref="MeshFragment"/> for the impostor bake of a TERRAIN-mode rock (docs/impostors.md section 13): the same layer model with the biome of
    /// the instance's row 0 w, three changes in a copy (the shader the terrain draws with is untouched): the distance the material fades by is the
    /// bake's (<c>bakeDir.w</c>, the rock's transition distance) instead of the eye's, the material is always fully applied (no window or far fade:
    /// those are applied per pixel at draw time by the impostor), and an output switch before the lighting writes the albedo (pass 0), the shading
    /// normal in the frame's basis (pass 1) or the gloss (pass 2), as <see cref="Impostors.ImpostorShaders.BakeFragmentNative"/> does for the mesh
    /// shader.
    /// </summary>
    public static string RockBakeFragmentNative()
    {
        static string Patch(string text, string from, string to)
        {
            int at = text.IndexOf(from, StringComparison.Ordinal);
            if (at < 0)
            {
                throw new InvalidOperationException($"TerrainShaders.RockBakeFragmentNative: '{from}' not found in the terrain fragment shader; " +
                    "update the patch.");
            }
            return text.Remove(at, from.Length).Insert(at, to);
        }
        string f = MeshFragment;
        f = f.Insert(f.IndexOf('\n') + 1, "#define ROCK_BAKE\n");
        f = Patch(f, "float distance = length(vWorld - uEye);", "float distance = pc.bakeDir.w;");
        f = Patch(f, "nearWeight *= 1.0 - smoothstep(uFarStart, uFarEnd, distance);", "nearWeight = 1.0;");
        f = Patch(f, "vec3 l = normalize(uLightDir);", """
            if (pc.bakePass == 0) { fragColour = vec4(albedo.rgb, 1.0); return; }
            if (pc.bakePass == 1)
            {
                vec3 bn = normalize(shadingNormal);
                fragColour = vec4(vec3(dot(bn, pc.bakeRight.xyz), dot(bn, pc.bakeUp.xyz), dot(bn, pc.bakeDir.xyz)) * 0.5 + 0.5, 1.0);
                return;
            }
            fragColour = vec4(0.0, clamp(albedo.a, 0.0, 1.0), 0.0, 1.0);
            return;
            vec3 l = normalize(uLightDir);
            """);
        return Native(f, RockBakePushMembers);
    }

    /// <summary>
    /// The vertex stage of the rock bake: <see cref="MeshVertex"/> with the bake's push block (both stages declare the same members).
    /// </summary>
    public static string RockBakeVertexNative() => Native(MeshVertex, RockBakePushMembers);

    /// <summary>
    /// The patches' vertex stage, native.
    /// </summary>
    public static string PatchVertexNative() => Native(PatchVertex);

    /// <summary>
    /// The ground displacement's stages (GroundRelief): <see cref="PatchVertexTess"/>, <see cref="PatchControl"/>, <see cref="PatchEvaluation"/>.
    /// </summary>
    public static string PatchVertexTessNative() => Native(PatchVertexTess);

    /// <summary>
    /// The displacement's control stage, native.
    /// </summary>
    public static string PatchControlNative() => Native(PatchControl);

    /// <summary>
    /// The displacement's evaluation stage, native.
    /// </summary>
    public static string PatchEvaluationNative() => Native(PatchEvaluation);

    /// <summary>
    /// The patches' colour stage, native, with the material cache's reads; <paramref name="interiorCut"/> adds the cut, <paramref name="march"/>
    /// false leaves the parallax march out, and <paramref name="normalMaps"/> and <paramref name="reliefQuality"/> fix those switches (null:
    /// the uniforms); <paramref name="trails"/> adds the ground trails (<see cref="FragmentTrails"/>).
    /// </summary>
    public static string FragmentNative(bool interiorCut = false, bool march = true, bool? normalMaps = null, int? reliefQuality = null,
        bool trails = false, bool simple = false, bool lean = false) =>
        FragmentNative(interiorCut, march, normalMaps, reliefQuality, trails, simple, lean ? Frame.LightingMode.Lean : Frame.LightingMode.Full);

    /// <summary>
    /// <see cref="FragmentNative(bool, bool, bool?, int?, bool, bool, bool)"/> with an explicit <see cref="Frame.LightingMode"/>.
    /// </summary>
    internal static string FragmentNative(bool interiorCut, bool march, bool? normalMaps, int? reliefQuality,
        bool trails, bool simple, Frame.LightingMode lighting)
    {
        string shaded = Leaned(Simplified(Marched(Fragment, march), simple), lighting);
        string marched = interiorCut ? InteriorMaskRenderer.WithCut(shaded) : shaded;
        return Gi.GiResolveShaders.WithAlbedo(Variant(OfFeature(Native(Trailed(Baked(marched), trails)), false), normalMaps, reliefQuality));
    }

    /// <summary>
    /// The patches' colour program with the ground trails (<see cref="TerrainTrails"/>); without the switch none of their code is in the program.
    /// </summary>
    public static string FragmentTrails(bool interiorCut, bool march, bool normalMaps, int reliefQuality, bool simple = false, bool lean = false) =>
        FragmentNative(interiorCut, march, normalMaps, reliefQuality, trails: true, simple, lean);

    /// <summary>
    /// <see cref="FragmentTrails(bool, bool, bool, int, bool, bool)"/> with an explicit <see cref="Frame.LightingMode"/>.
    /// </summary>
    internal static string FragmentTrails(bool interiorCut, bool march, bool normalMaps, int reliefQuality, bool simple, Frame.LightingMode lighting) =>
        FragmentNative(interiorCut, march, normalMaps, reliefQuality, trails: true, simple, lighting);

    /// <summary>
    /// <paramref name="fragment"/> with <c>TERRAIN_BAKED</c> defined (the material cache's reads).
    /// </summary>
    static string Baked(string fragment) => fragment.Insert(fragment.IndexOf('\n') + 1, "#define TERRAIN_BAKED\n");

    /// <summary>
    /// The patches' depth pass for the resolved colour (<see cref="ResolveFragmentNative"/>): besides the depth it writes, per pixel, the
    /// undisplaced point less the drawn one (what the material's coordinates need back) and the fragment's depth (0 stays where no patch drew).
    /// With <see cref="TerrainPrepassDepth"/> the stored depth is that same value, written by the fragment.
    /// </summary>
    public static string PrepassResolveFragmentNative(bool interiorCut = false) =>
        PrepassResolveFragmentNative(interiorCut, depthOnly: false);

    /// <summary>
    /// <see cref="PrepassResolveFragmentNative(bool)"/>; <paramref name="depthOnly"/> writes only <c>gl_FragCoord.z</c> into red (for an
    /// <c>R32F</c> target when displacement is off and <c>vNormal - vWorld</c> is zero everywhere).
    /// </summary>
    internal static string PrepassResolveFragmentNative(bool interiorCut, bool depthOnly)
    {
        // The resolve keeps a pixel whose stored depth equals the z kept here (resolvePoint): the fragment's z written as the depth makes the two
        // one value, where the rasteriser's own depth may round another way.
        string ownDepth = TerrainPrepassDepth.Enabled ? "    gl_FragDepth = gl_FragCoord.z;\n" : "";
        string value = depthOnly ? "vec4(gl_FragCoord.z, 0.0, 0.0, 0.0)" : "vec4(vNormal - vWorld, gl_FragCoord.z)";
        string text = "#version 330 core\nin vec3 vWorld;\nin vec3 vNormal;\nout vec4 fragColour;\nvoid main()\n{\n"
            + $"    fragColour = {value};\n" + ownDepth + "}\n";

        return Native(interiorCut ? InteriorMaskRenderer.WithCut(text) : text);
    }

    /// <summary>
    /// The resolved colour's vertex stage: a triangle over the picture.
    /// </summary>
    public static string ResolveVertexNative() => Native("""
        #version 330 core
        void main() { gl_Position = vec4(vec2((gl_VertexID << 1) & 2, gl_VertexID & 2) * 2.0 - 1.0, 0.0, 1.0); }
        """);

    /// <summary>
    /// The resolved colour's inputs and functions, added after <c>uWireframe</c>: the prepass's target, the scene's depth and the points and steps
    /// rebuilt from them.
    /// </summary>
    const string ResolveInputs = """
        uniform sampler2D uResolveG;       // the prepass's: xyz the undisplaced point less the drawn one, w the fragment's depth (0: no patch)
        uniform sampler2D uResolveDepth;   // the scene's depth now
        uniform mat4 uResolveInverse;      // clip space to the point less the eye
        uniform sampler2D uReliefA;        // the relief pass's (RELIEF_READ): the ground's and the X projection's moves, world units
        uniform sampler2D uReliefB;        // the Z projection's move, the shade, the puddles' trough (65504: none)
        uniform sampler2D uGroundSide;     // the ground's distance to the nearest object (Gi.GroundSidePass), world units
        uniform bool uGroundSideOn;        // uGroundSide was traced this frame
        // The ground side of the terrain-object blend (KenshiNative fx_tob_weight_ps): beside an object the ground takes the contact band's
        // material, which no march moves or shades, by its distance from the object with the band's profile over GroundBandShaders.GroundShare of
        // its height; so at the contact both sides are the same unmarched ground. The share of the ground's own it keeps.
        float resolveGroundSide(ivec2 q, vec3 world, float distance, float maxDist)
        {
            if (!uGroundSideOn || distance >= maxDist) return 1.0;

            float d = texelFetch(uGroundSide, q >> 1, 0).r;
            float r = TOB_GROUND_SHARE * TOB_HEIGHT;
            if (!(d < tobTop(1.0, r))) return 1.0;

            float noise = tobNoise(world, TOB_HEIGHT);
            if (!(d < tobTop(noise, r))) return 1.0;

            float fade = 1.0 - smoothstep(1400.0, 2400.0, distance);   // as the objects' band
            return 1.0 - tobBand(d, noise, r) * fade;
        }
        ivec2 resolveSize;
        vec4 resolveBase, resolveColX, resolveColY;
        vec3 resolveUnprojectAt(vec4 base, float depth)
        {
            vec4 h = base + uResolveInverse[2] * depth;
            return h.xyz / h.w;
        }
        // Two stored depth values match the same prepass surface within 2 ULPs: the hardware rasteriser's depth and the fragment's gl_FragCoord.z
        // can differ by 1 ULP without writing gl_FragDepth (keeping Early-Z / Apple Silicon HSR enabled in the prepass). Under reversed float depth,
        // 2 ULPs is 2.4e-7 * z (~2.4 mm at 1 km).
        bool resolveDepthMatches(float d, float g)
        {
            uint bd = floatBitsToUint(d), bg = floatBitsToUint(g);
            return (bd > bg ? bd - bg : bg - bd) <= 2u;
        }
        // The point the prepass drew at a pixel, less the eye; depth 0 when a patch is not what the pixel shows now.
        vec3 resolvePointAt(ivec2 q, vec4 base, out vec3 shift, out float depth)
        {
            shift = vec3(0.0); depth = 0.0;
            if (q.x < 0 || q.y < 0 || q.x >= resolveSize.x || q.y >= resolveSize.y) return vec3(0.0);
            #ifdef RESOLVE_DEPTH_ONLY
            float g = texelFetch(uResolveG, q, 0).r;
            if (g == 0.0) return vec3(0.0);
            float d = texelFetch(uResolveDepth, q, 0).r;
            if (!resolveDepthMatches(d, g)) return vec3(0.0);
            depth = d;
            #else
            vec4 g = texelFetch(uResolveG, q, 0);
            if (g.w == 0.0) return vec3(0.0);
            float d = texelFetch(uResolveDepth, q, 0).r;
            if (!resolveDepthMatches(d, g.w)) return vec3(0.0);
            shift = g.xyz; depth = d;
            #endif
            return resolveUnprojectAt(base, d);
        }
        // The step to the next pixel along an axis: to the nearer of the two neighbours that still show a patch (the other may lie across an outline), else the pixel's own depth aside.
        void resolveStep(ivec2 q, ivec2 axis, vec4 colStep, vec3 at, vec3 shift, float depth, out vec3 worldStep, out vec3 shiftStep)
        {
            vec3 sa, sb;
            float da, db;
            vec4 basePlus = resolveBase + colStep;
            vec3 a = resolvePointAt(q + axis, basePlus, sa, da), b = resolvePointAt(q - axis, resolveBase - colStep, sb, db);
            vec3 ea = a - at, eb = at - b;
            if (da > 0.0 && (db <= 0.0 || dot(ea, ea) <= dot(eb, eb))) { worldStep = ea; shiftStep = sa - shift; }
            else if (db > 0.0) { worldStep = eb; shiftStep = shift - sb; }
            else { worldStep = resolveUnprojectAt(basePlus, depth) - at; shiftStep = vec3(0.0); }
        }

        """;

    /// <summary>
    /// The resolved colour's start of <c>main</c>, in place of the texture point's choice: the pixel's point, discarded where no patch shows, and
    /// its steps to the next pixels.
    /// </summary>
    const string ResolvePrelude = """
        ivec2 resolvePixel = ivec2(gl_FragCoord.xy);
            #ifdef RESOLVE_DEPTH_ONLY
            float resolveG0 = texelFetch(uResolveG, resolvePixel, 0).r;
            if (resolveG0 == 0.0) discard;   // no patch drew here
            float resolveDepth = texelFetch(uResolveDepth, resolvePixel, 0).r;
            if (!resolveDepthMatches(resolveDepth, resolveG0)) discard;   // something nearer was drawn over the patch
            #else
            vec4 resolveG0 = texelFetch(uResolveG, resolvePixel, 0);
            if (resolveG0.w == 0.0) discard;   // no patch drew here
            float resolveDepth = texelFetch(uResolveDepth, resolvePixel, 0).r;
            if (!resolveDepthMatches(resolveDepth, resolveG0.w)) discard;   // something nearer was drawn over the patch
            #endif
            resolveSize = textureSize(uResolveDepth, 0);
            vec2 resolveInvSize2 = 2.0 / vec2(resolveSize);
            vec2 resolveClip = (vec2(resolvePixel) + 0.5) * resolveInvSize2 - 1.0;
            #ifdef RESOLVE_ROWS_DOWN
            resolveClip.y = -resolveClip.y;   // the target's row 0 is at the top (Metal: IGpuContext.RenderTargetsBottomUp false), clip y +1
            float resolveStepY = -resolveInvSize2.y;
            #else
            float resolveStepY = resolveInvSize2.y;
            #endif
            resolveColX = uResolveInverse[0] * resolveInvSize2.x;
            resolveColY = uResolveInverse[1] * resolveStepY;
            resolveBase = uResolveInverse[0] * resolveClip.x + uResolveInverse[1] * resolveClip.y + uResolveInverse[3];
            #ifdef RESOLVE_DEPTH_ONLY
            vec3 resolveShift = vec3(0.0);
            #else
            vec3 resolveShift = resolveG0.xyz;
            #endif
            vec3 resolveAt = resolveUnprojectAt(resolveBase, resolveDepth);
            vWorld = uEye + resolveAt;
            vNormal = vWorld + resolveShift;
            texWorld = vNormal;
            // RESOLVE_PART
            #if defined(TERRAIN_TRAILS)
            groundSideKeep = resolveGroundSide(resolvePixel, vWorld, length(resolveAt), max(uParallax > 0.0 ? uParallaxEnd : 0.0, 256.0));
            #else
            groundSideKeep = resolveGroundSide(resolvePixel, vWorld, length(resolveAt), uParallax > 0.0 ? uParallaxEnd : 0.0);
            #endif
            resolveStep(resolvePixel, ivec2(1, 0), resolveColX, resolveAt, resolveShift, resolveDepth, resolveWorldDx, resolveShiftDx);
            resolveStep(resolvePixel, ivec2(0, 1), resolveColY, resolveAt, resolveShift, resolveDepth, resolveWorldDy, resolveShiftDy);
        """;

    /// <summary>
    /// The patches' colour resolved over the picture (docs/render-terrain.md "Resolved colour"): <see cref="Fragment"/> run once per pixel that
    /// still shows a patch, its point rebuilt from the scene's depth and the prepass's target instead of interpolated over the patch's triangles.
    /// Nothing here takes a derivative from the rasteriser (a neighbour may be discarded): the steps to the next pixels come from the neighbours'
    /// points, and every lookup names its level or its gradients.
    /// </summary>
    public static string ResolveFragmentNative(bool march = true, bool? normalMaps = null, int? reliefQuality = null, bool trails = false,
        ResolvePart part = ResolvePart.Whole, bool simple = false, bool lean = false) =>
        ResolveFragmentNative(march, normalMaps, reliefQuality, trails, part, simple, lean, reliefRead: false, rowsDown: false);

    /// <summary>
    /// <see cref="ResolveFragmentNative(bool, bool?, int?, bool, ResolvePart, bool, bool)"/>; <paramref name="reliefRead"/>: the ground march's result is
    /// read from the relief pass's targets (<see cref="ReliefFragmentNative"/>) instead of marched here, so its code and registers are not this program's
    /// (the material cache's own march stays). <paramref name="rowsDown"/>: the targets' row 0 is at the top (<c>RESOLVE_ROWS_DOWN</c>; Metal's,
    /// <see cref="IGpuContext.RenderTargetsBottomUp"/> false), so a pixel's clip y is turned round.
    /// </summary>
    internal static string ResolveFragmentNative(bool march, bool? normalMaps, int? reliefQuality, bool trails, ResolvePart part, bool simple,
        bool lean, bool reliefRead, bool rowsDown, bool feedback = false) =>
        ResolveFragmentNative(march, normalMaps, reliefQuality, trails, part, simple,
            lean ? Frame.LightingMode.Lean : Frame.LightingMode.Full, reliefRead, rowsDown, feedback);

    /// <summary>
    /// <see cref="ResolveFragmentNative(bool, bool?, int?, bool, ResolvePart, bool, bool, bool, bool, bool)"/> with an explicit
    /// <see cref="Frame.LightingMode"/>.
    /// </summary>
    internal static string ResolveFragmentNative(bool march, bool? normalMaps, int? reliefQuality, bool trails, ResolvePart part, bool simple,
        Frame.LightingMode lighting, bool reliefRead, bool rowsDown, bool feedback = false, bool puddles = true, bool depthOnly = false)
    {
        bool far = part == ResolvePart.Far;
        string f = ResolvedFragment(simple, lighting);
        if (part != ResolvePart.Whole) f = ResolvePatch(f, "// RESOLVE_PART", ResolvePartTest(far));
        string native = Variant(OfFeature(Native(Trailed(Baked(Marched(f, march && !far)), trails)), false), normalMaps, reliefQuality);
        if (reliefRead && march && !far) native = Defined(native, "RELIEF_READ");
        if (rowsDown) native = Defined(native, "RESOLVE_ROWS_DOWN");
        if (feedback) native = Defined(native, "TERRAIN_FEEDBACK");
        if (!puddles) native = Defined(native, "TERRAIN_NO_PUDDLES");
        if (depthOnly) native = Defined(native, "RESOLVE_DEPTH_ONLY");

        return Gi.GiResolveShaders.WithAlbedo(native);
    }

    /// <summary>
    /// The relief pass (docs/render-terrain.md "Relief pass"): the resolve's pixels up to the ground march, which writes its result (the moves, the
    /// shade, the puddles' trough) into two targets and stops; a pixel the march does not reach is discarded. The resolve built with <c>reliefRead</c>
    /// takes the result from there. Without normal maps: the march does not read them. <paramref name="rowsDown"/> as the resolve's.
    /// </summary>
    internal static string ReliefFragmentNative(int reliefQuality, bool trails, bool simple, bool lean, bool rowsDown) =>
        ReliefFragmentNative(reliefQuality, trails, simple, lean ? Frame.LightingMode.Lean : Frame.LightingMode.Full, rowsDown);

    /// <summary>
    /// <see cref="ReliefFragmentNative(int, bool, bool, bool, bool)"/> with an explicit <see cref="Frame.LightingMode"/>.
    /// </summary>
    internal static string ReliefFragmentNative(int reliefQuality, bool trails, bool simple, Frame.LightingMode lighting, bool rowsDown,
        bool depthOnly = false)
    {
        string f = ResolvedFragment(simple, lighting);
        f = ResolvePatch(f, "out vec4 fragColour;", "layout(location = 0) out vec4 fragColour;\n        layout(location = 1) out vec4 reliefSecond;");
        f = ResolvePatch(f, "// RESOLVE_PART", ReliefReachTest);
        string feature = OfFeature(Native(Trailed(Baked(Marched(f, true)), trails)), false);
        string native = Defined(Variant(feature, normalMaps: false, reliefQuality), "RELIEF_PASS");
        if (depthOnly) native = Defined(native, "RESOLVE_DEPTH_ONLY");

        return rowsDown ? Defined(native, "RESOLVE_ROWS_DOWN") : native;
    }

    /// <summary>
    /// The relief pass's test in the resolve's prelude: a pixel beyond the march's reach is discarded before its steps to the neighbours are read,
    /// by the condition both marches take (the cache's and the layers'), so the pass writes the same pixels (docs/render-terrain.md "Relief pass").
    /// </summary>
    const string ReliefReachTest = "if (!(uParallax > 0.0 && length(vWorld - uEye) < uParallaxEnd)) discard;   // not marched: nothing written";

    /// <summary>
    /// <see cref="Fragment"/> with its point rebuilt per pixel (<see cref="ResolveFragmentNative(bool, bool?, int?, bool, ResolvePart, bool, bool)"/>).
    /// </summary>
    static string ResolvedFragment(bool simple, Frame.LightingMode lighting) =>
        ResolvedLookupPatches(ResolvedPointPatches(Leaned(Simplified(Fragment, simple), lighting)));

    /// <summary>
    /// <paramref name="native"/> with <paramref name="name"/> defined after its version line.
    /// </summary>
    static string Defined(string native, string name)
    {
        int line = native.IndexOf('\n');
        if (line < 0) throw new InvalidOperationException("TerrainShaders.Defined: the native text has no version line.");

        return native.Insert(line + 1, $"#define {name} 1\n");
    }

    /// <summary>
    /// Which pixels a resolve program shades (<see cref="ResolveFragmentNative"/>, docs/render-terrain.md "Resolved colour"): all of them, or one
    /// side of the split at the ground march's distance, the far side's program built without the march. The march's registers are the whole
    /// shader's (<see cref="Marched"/>), so a pixel it cannot reach paid for it: 0.5 ms at a town seen from 170 m, none of whose ground it reaches.
    /// </summary>
    public enum ResolvePart
    {
        /// <summary>Every pixel.</summary>
        Whole,

        /// <summary>The pixels within the march's distance and a unit more.</summary>
        Near,

        /// <summary>The pixels at the march's distance and beyond.</summary>
        Far,
    }

    /// <summary>
    /// The split's test in the resolve's prelude (<see cref="ResolvePart"/>): the far side leaves a pixel out exactly where the march's own test
    /// (<c>uParallax > 0.0 &amp;&amp; distance &lt; uParallaxEnd</c>) holds; the near side keeps a unit more, so the two programs' rounding leaves
    /// no pixel to neither. The near side is drawn last: where both shade a pixel, the full program's colour stays. Uses plain <c>discard;</c>
    /// rather than <c>{ discard; return; }</c>, because an early return after demote here triggers <c>VK_ERROR_DEVICE_LOST</c> on NVIDIA Vulkan
    /// drivers (#4114).
    /// </summary>
    static string ResolvePartTest(bool far) =>
        $"bool resolveNear = uParallax > 0.0 && length(vWorld - uEye) < uParallaxEnd + {(far ? "0.0" : "1.0")};\n"
        + $"            if ({(far ? "resolveNear" : "!resolveNear")}) discard;";

    /// <summary>
    /// <paramref name="f"/> with its point, normal and steps rebuilt from the prepass and the scene's depth instead of the rasteriser's.
    /// </summary>
    static string ResolvedPointPatches(string f)
    {
        f = f.Insert(f.IndexOf('\n') + 1, "vec3 resolveWorldDx, resolveWorldDy, resolveShiftDx, resolveShiftDy;\n");
        f = ResolvePatch(f, "in vec3 vWorld;", "vec3 vWorld;");
        f = ResolvePatch(f, "in vec3 vNormal;", "vec3 vNormal;");
        f = ResolvePatch(f, "in vec2 vCliffBlend;", "vec2 vCliffBlend = vec2(0.5);");
        f = ResolvePatch(f, "uniform bool uWireframe;", "uniform bool uWireframe;\n" + ResolveInputs);
        f = ResolvePatch(f, "texWorld = uHeightNormals ? vNormal : vWorld;", ResolvePrelude);
        f = ResolvePatch(f, "texDx = dFdxCoarse(texWorld);", "texDx = resolveWorldDx + resolveShiftDx;");
        f = ResolvePatch(f, "texDy = dFdyCoarse(texWorld);", "texDy = resolveWorldDy + resolveShiftDy;");
        // Both places that take the shadow plane: kenshiLight's (msPlane) and kenshiShadowMeitou's fallback.
        f = ResolvePatchAll(f, "cross(dFdx(world), dFdy(world))", "cross(resolveWorldDx, resolveWorldDy)");
        f = ResolvePatch(f, "max(length(dFdx(vWorld.xz)), length(dFdy(vWorld.xz)))",
            "max(length(resolveWorldDx.xz), length(resolveWorldDy.xz))");
        f = ResolvePatch(f, "vec2 w = fwidth(vWorld.xz);", "vec2 w = abs(resolveWorldDx.xz) + abs(resolveWorldDy.xz);");
        return f;
    }

    /// <summary>
    /// The lookups that left their level to the rasteriser: the world's maps (magnified wherever they show: level 0), the dust's noise and the
    /// region's maps by the steps.
    /// </summary>
    static string ResolvedLookupPatches(string f)
    {
        f = ResolvePatch(f, "return texture(s, (t * cells + 0.5) / (cells + 1.0)).r * 9800.0;",
            "return textureLod(s, (t * cells + 0.5) / (cells + 1.0), 0.0).r * 9800.0;");
        f = ResolvePatch(f, "texture(uWeatherDustNoise, world.xz * 0.002)",
            "textureGrad(uWeatherDustNoise, world.xz * 0.002, resolveWorldDx.xz * 0.002, resolveWorldDy.xz * 0.002)");
        f = ResolvePatch(f, "texture(uWeatherGround, (world.xz + uAtmoMaps.w) / (2.0 * uAtmoMaps.w))",
            "textureLod(uWeatherGround, (world.xz + uAtmoMaps.w) / (2.0 * uAtmoMaps.w), 0.0)");
        f = ResolvePatch(f, "texture(uAtmoAmbientMap, (world.xz + uAtmoMaps.w) / (2.0 * uAtmoMaps.w))",
            "textureLod(uAtmoAmbientMap, (world.xz + uAtmoMaps.w) / (2.0 * uAtmoMaps.w), 0.0)");
        f = ResolvePatch(f, "map = texture(uOverlay, fract((texWorld.xz + uHalfWorld) * uRegion.zw));",
            "map = textureGrad(uOverlay, fract((texWorld.xz + uHalfWorld) * uRegion.zw), texDx.xz * uRegion.zw, texDy.xz * uRegion.zw);");
        f = ResolvePatch(f, "colour = texture(uColour, fract((texWorld.xz + uHalfWorld) * uRegion.zw)) * 1.2;",
            "colour = textureGrad(uColour, fract((texWorld.xz + uHalfWorld) * uRegion.zw), texDx.xz * uRegion.zw, texDy.xz * uRegion.zw) * 1.2;");
        f = ResolvePatch(f, "vec4 weights = texture(uBlendMap, world01);",
            "vec4 weights = textureGrad(uBlendMap, world01, texDx.xz / (2.0 * uHalfWorld), texDy.xz / (2.0 * uHalfWorld));");
        f = ResolvePatch(f, "texture(uGround, world01).rgb",
            "textureGrad(uGround, world01, texDx.xz / (2.0 * uHalfWorld), texDy.xz / (2.0 * uHalfWorld)).rgb");
        f = ResolvePatch(f, "texture(uWorldColour, world01).rgb",
            "textureGrad(uWorldColour, world01, texDx.xz / (2.0 * uHalfWorld), texDy.xz / (2.0 * uHalfWorld)).rgb");
        return f;
    }

    /// <summary>
    /// <paramref name="text"/> with its first <paramref name="from"/> replaced by <paramref name="to"/>; throws when it is not there.
    /// </summary>
    static string ResolvePatch(string text, string from, string to)
    {
        int at = text.IndexOf(from, StringComparison.Ordinal);
        if (at < 0)
        {
            throw new InvalidOperationException(
                $"TerrainShaders.ResolveFragmentNative: '{from}' not found in the terrain fragment shader; update the patch.");
        }

        return text.Remove(at, from.Length).Insert(at, to);
    }

    /// <summary>
    /// <paramref name="text"/> with every <paramref name="from"/> replaced by <paramref name="to"/>; throws when it is not there.
    /// </summary>
    static string ResolvePatchAll(string text, string from, string to)
    {
        if (!text.Contains(from, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"TerrainShaders.ResolveFragmentNative: '{from}' not found in the terrain fragment shader; update the patch.");
        }

        return text.Replace(from, to, StringComparison.Ordinal);
    }

    /// <summary>
    /// <paramref name="fragment"/> with <c>TERRAIN_TRAILS</c> defined when <paramref name="trails"/> (the ground trails' code).
    /// </summary>
    static string Trailed(string fragment, bool trails) =>
        trails ? fragment.Insert(fragment.IndexOf('\n') + 1, "#define TERRAIN_TRAILS\n") : fragment;

    /// <summary>
    /// The material cache's bake (TerrainRenderer.MaterialCache): a triangle over the level's image.
    /// </summary>
    public static string MaterialBakeVertexNative() => Native("""
        #version 330 core
        void main() { gl_Position = vec4(vec2((gl_VertexID << 1) & 2, gl_VertexID & 2) * 2.0 - 1.0, 0.0, 1.0); }
        """, RockBakePushMembers);

    /// <summary>
    /// The relief cache's deviation passes (MaterialCache.BakeDeviation) over the page in pool layer <c>uBakeOrigin[1].y</c>: twice the fine relief's
    /// largest deviation from the surface (0.5), rounded up. The first (<c>uBakeOrigin[1].z</c> 0) per block of 16 texels, the second over those
    /// blocks, into the page's one texel of <c>uBakeDev</c>: the resolve's march runs only through that band.
    /// </summary>
    public static string MaterialDeviationFragmentNative() => Native("""
        #version 330 core
        uniform sampler2DArray uBakeFine;
        uniform sampler2DArray uBakeDevBlocks;
        uniform vec4 uBakeOrigin[8];
        out vec4 fragColour;
        void main()
        {
            int layer = int(uBakeOrigin[1].y);
            float dev = 0.0;
            if (uBakeOrigin[1].z < 0.5)
            {
                ivec2 block = ivec2(gl_FragCoord.xy) * 16;
                for (int y = 0; y < 16; y++)
                    for (int x = 0; x < 16; x++)
                        dev = max(dev, abs(texelFetch(uBakeFine, ivec3(block + ivec2(x, y), layer), 0).r - 0.5));
                dev = 2.0 * dev + 1.5 / 255.0;
            }
            else
            {
                for (int y = 0; y < 16; y++)
                    for (int x = 0; x < 16; x++)
                        dev = max(dev, texelFetch(uBakeDevBlocks, ivec3(x, y, layer), 0).r);
            }
            fragColour = vec4(dev, 0.0, 0.0, 1.0);
        }
        """, RockBakePushMembers);

    /// <summary>
    /// The bake's outputs (<see cref="MaterialBakeFragmentNative"/>), before the blood: the layers' albedo and gloss; their tangent-space normal's x
    /// and y (z follows), the rain absorbance and the relief as one height field over <c>BakeSpan</c> (0.5 the surface): the ground's (pixelRelief's
    /// gather, depth and height) and the cliff's (its projections' heights along the normal, as a height), mixed by the cliff's share.
    /// </summary>
    const string BakeOutput = """
        fragColour = albedo;
        float bakeHeight = 0.5, bakeFine = 0.5, bakeShade = 0.0;
        if (uTextured && uParallax > 0.0)
        {
            vec4 bm = vec4(0.0);
            if (uHasMaps) { bm = texture(uOverlay, fract((texWorld.xz + uHalfWorld) * uRegion.zw)); bm.r = max(bm.r, bm.g); }
            ivec2 bc = clamp(ivec2(floor(world01 * uCellGrid)), ivec2(0), ivec2(uCellGrid) - 1);
            uvec4 bs = texelFetch(uCells, ivec2(bc.x * 2, bc.y), 0);
            uint b4 = texelFetch(uCells, ivec2(bc.x * 2 + 1, bc.y), 0).r;
            vec4 bw = texture(uBlendMap, world01);
            float brest = max(0.0, 1.0 - dot(bw, vec4(1.0)));
            ReliefGather g = noGather();
            for (int s = 0; s < 5; s++)
            {
                uint b; float wk;
                blendSlot(s, bs, b4, bw, brest, b, wk);
                if (b < 254u && wk > 0.0) gatherRelief(g, int(b), wk, slope, bm);
            }
            // Twice: the whole height, then what the displaced mesh leaves out of it, as the layers' march reads it (reliefLayerHeight, finer:
            // each layer's height less its level at the mesh's spacing, uBakeOrigin[1].x; 0 where the ground is not displaced).
            float h = 0.0, hWhole = 0.0;
            for (int pass = 0; pass < 2 && g.share > 0.0; pass++)
            {
                bool finer = pass == 1;
                reliefSegment = finer ? uBakeOrigin[1].x : 0.0;
                reliefWhole = finer ? 0.0 : 1.0;
                hWhole = h;
                h = 0.0;
                // The ground's relief in world units (pixelRelief's depth × the gathered height, centred), and the cliff's: its projections'
                // heights by the facing, along the surface's normal, as a height over the ground (÷ n.y, steep faces held at 0.3).
                if (g.ground.n > 0) h = uParallax * g.ground.total / g.share * (reliefHeight(g.ground, vec2(0.0), finer, 1.0) - 0.5);
                if (g.cliffBiome >= 0)
                {
                    int cbm = g.cliffBiome;
                    vec4 la = P(cbm, 0), lb = P(cbm, 1), sa = P(cbm, 2);
                    vec2 vd;
                    float vert = cliffVert(cbm, vd);
                    vec2 cb = cliffBlend(n);
                    Relief rx = noRelief(cliffCoordX(vert, vd, vec2(1.0))), rz = noRelief(cliffCoordZ(vert, vd, vec2(1.0)));
                    addRelief(rx, sa.zw, la.z, 1.0, 1.0);
                    addRelief(rz, sa.zw, la.z, 1.0, 1.0);
                    float hc = (rx.n > 0 ? reliefHeight(rx, vec2(0.0), finer, 1.0) : 0.5) * cb.x + (rz.n > 0 ? reliefHeight(rz, vec2(0.0), finer, 1.0) : 0.5) * cb.y;
                    float cliffDepth = uParallax * reliefDepth(la.z, sa.zw) * uCliffScale * lb.w;
                    h = mix(h, cliffDepth * (hc - 0.5) / max(n.y, 0.3), g.cliffShare / g.share);
                }
            }
            reliefSegment = 0.0;
            reliefWhole = 1.0;
            bakeHeight = clamp(hWhole / BakeSpan + 0.5, 0.0, 1.0);
            bakeFine = clamp(h / BakeFineSpan + 0.5, 0.0, 1.0);
            // The ground's shadow on the sun (uBakeOrigin[2]: its direction), as reliefMarch's second march takes it from the unmoved point:
            // eight steps over the height two levels coarser.
            vec3 bakeSun = normalize(uBakeOrigin[2].xyz);
            if (g.ground.n > 0 && g.share > 0.0 && bakeSun.y > 0.0)
            {
                vec2 lightStep = bakeSun.xz / max(bakeSun.y, 0.15) * (uParallax * g.ground.total / g.share / 5000.0) / 8.0;
                float hp = reliefHeight(g.ground, vec2(0.0), false, 4.0), occlusion = 0.0;
                for (int s = 1; s <= 8; s++)
                {
                    float ray = hp + float(s) / 8.0;
                    if (ray >= 1.0) break;
                    float above = reliefHeight(g.ground, lightStep * float(s), false, 4.0) - ray;
                    occlusion = max(occlusion, above * (1.0 - float(s) / 9.0));
                }
                bakeShade = clamp(occlusion * 4.0, 0.0, 1.0);
            }
        }
        fragColour = vec4(bakeHeight, 0.0, 0.0, 1.0);
        bakeFineOut = vec4(bakeFine, 0.0, 0.0, 1.0);
        bakeShadeOut = vec4(bakeShade, 0.0, 0.0, 1.0);
        return;
        // Blood on the ground
        """;

    /// <summary>
    /// The material cache's bake: <see cref="Fragment"/> run for the world point of each texel of level <c>bakePass</c> (its terrain height and
    /// normal, the texel as the footprint, at distance 0, without the march), writing before the blood, the wetness and the lighting: the albedo and
    /// gloss to the colour target, the shading normal and absorbance to the extra one.
    /// </summary>
    public static string MaterialBakeFragmentNative()
    {
        static string Patch(string text, string from, string to)
        {
            int at = text.IndexOf(from, StringComparison.Ordinal);
            if (at < 0)
            {
                throw new InvalidOperationException($"TerrainShaders.MaterialBakeFragmentNative: '{from}' not found in the terrain fragment shader; " +
                    "update the patch.");
            }
            return text.Remove(at, from.Length).Insert(at, to);
        }
        string f = Marched(Fragment, false);
        f = f.Insert(f.IndexOf('\n') + 1, "#define MATERIAL_BAKE\n#define FINE_NO_RADIAL\n");
        f = Patch(f, "nearWeight *= 1.0 - smoothstep(uFarStart, uFarEnd, distance);", "nearWeight = 1.0;");
        f = Patch(f, "in vec3 vWorld;", "vec3 vWorld;");
        f = Patch(f, "in vec3 vNormal;", "vec3 vNormal;");
        f = Patch(f, "in vec2 vCliffBlend;", "vec2 vCliffBlend = vec2(0.5);");
        f = Patch(f, "out vec4 fragColour;", "out vec4 fragColour;\nlayout(location = 1) out vec4 bakeFineOut;\nlayout(location = 2) out vec4 bakeShadeOut;");
        f = Patch(f, "texWorld = uHeightNormals ? vNormal : vWorld;",
            "vec4 bo = uBakeOrigin[0];\n"
            + "vec2 xz = bo.xy + (floor(gl_FragCoord.xy) + 0.5 - bo.w) * bo.z;\n"
            + "vec3 n = terrainNormal(xz);\n"
            + "texWorld = vec3(xz.x, terrainHeight(xz), xz.y);\n"
            + "vWorld = texWorld;\n"
            + "vNormal = texWorld;");
        f = Patch(f, "texDx = dFdxCoarse(texWorld);", "texDx = vec3(bo.z, -n.x / max(n.y, 0.05) * bo.z, 0.0);");
        f = Patch(f, "texDy = dFdyCoarse(texWorld);", "texDy = vec3(0.0, -n.z / max(n.y, 0.05) * bo.z, bo.z);");
        f = Patch(f, "vec3 n = uHeightNormals ? terrainNormal(texWorld.xz) : normalize(vNormal);", "");
        f = Patch(f, "float distance = length(vWorld - uEye);", "float distance = 0.0;");
        f = Patch(f, "// Blood on the ground", BakeOutput);
        // The highest relief quality: it keeps every layer's height (the lower ones only the heaviest), so the cache holds the full height field.
        return Variant(Native(f, RockBakePushMembers), normalMaps: true, reliefQuality: 2);
    }

    /// <summary>
    /// <paramref name="fragment"/> with the ground parallax's march (march false: left out, by defining NO_MARCH). Off it never runs (uParallax 0),
    /// but its registers were the shader's: about 220 a thread, which held the terrain colour pass to a tenth of the warps; without it the pass took
    /// 2.4 ms instead of 3.4 (docs/render-terrain.md "Cost"). TerrainRenderer keeps a set of each and draws with the one the setting asks for.
    /// </summary>
    static string Marched(string fragment, bool march) => march ? fragment : fragment.Insert(fragment.IndexOf('\n') + 1, "#define NO_MARCH\n");

    /// <summary>
    /// <paramref name="fragment"/> with <see cref="Frame.LeanLighting"/>'s macro for <paramref name="lighting"/> defined.
    /// </summary>
    static string Leaned(string fragment, Frame.LightingMode lighting) => Frame.LeanLighting.Define(fragment, lighting);

    /// <summary>
    /// <paramref name="fragment"/> with <c>TERRAIN_SIMPLE</c> defined when <paramref name="simple"/> (<see cref="TerrainSimpleShading"/>): the
    /// blended patches shade only their dominant biome, two of its ground layers and no normal maps. A program of its own, so the full blend pays
    /// nothing for it.
    /// </summary>
    static string Simplified(string fragment, bool simple) =>
        simple ? fragment.Insert(fragment.IndexOf('\n') + 1, "#define TERRAIN_SIMPLE\n") : fragment;

    /// <summary>
    /// The terrain colour pass's depth-only twin: the same vertex stage (so the depths are the same), a fragment stage that writes nothing (<see
    /// cref="TerrainLateColour"/>).
    /// </summary>
    public static string PrepassFragmentNative(bool interiorCut = false)
    {
        const string empty = "#version 330 core\nvoid main()\n{\n}\n";
        return Native(interiorCut ? InteriorMaskRenderer.WithCut(empty) : empty);
    }

    /// <summary>
    /// The TERRAIN-mode meshes' vertex stage, native.
    /// </summary>
    public static string MeshVertexNative() => Native(MeshVertex);

    /// <summary>
    /// The TERRAIN-mode meshes' colour program, with the interior cut (on per draw: <see cref="TerrainConstants.InteriorCut"/>; the cross-fade
    /// already discards).
    /// </summary>
    public static string MeshFragmentNative(bool march = true, bool? normalMaps = null, int? reliefQuality = null, bool lean = false) =>
        MeshFragmentNative(march, normalMaps, reliefQuality, lean ? Frame.LightingMode.Lean : Frame.LightingMode.Full);

    /// <summary>
    /// <see cref="MeshFragmentNative(bool, bool?, int?, bool)"/> with an explicit <see cref="Frame.LightingMode"/>.
    /// </summary>
    internal static string MeshFragmentNative(bool march, bool? normalMaps, int? reliefQuality, Frame.LightingMode lighting)
    {
        string cut = InteriorMaskRenderer.WithCut(Leaned(Marched(MeshFragment, march), lighting));
        return Gi.GiResolveShaders.WithAlbedo(Variant(OfFeature(Native(cut), true), normalMaps, reliefQuality));
    }

    /// <summary>
    /// <see cref="MeshFragmentSolid"/>, native: the placements not mid-fade (no <c>discard</c>, no interior cut).
    /// </summary>
    public static string MeshFragmentSolidNative(bool march = true, bool? normalMaps = null, int? reliefQuality = null, bool lean = false) =>
        MeshFragmentSolidNative(march, normalMaps, reliefQuality, lean ? Frame.LightingMode.Lean : Frame.LightingMode.Full);

    /// <summary>
    /// <see cref="MeshFragmentSolidNative(bool, bool?, int?, bool)"/> with an explicit <see cref="Frame.LightingMode"/>.
    /// </summary>
    internal static string MeshFragmentSolidNative(bool march, bool? normalMaps, int? reliefQuality, Frame.LightingMode lighting) =>
        Gi.GiResolveShaders.WithAlbedo(Variant(OfFeature(Native(Leaned(Marched(MeshFragmentSolid, march), lighting)), true), normalMaps,
            reliefQuality));

    /// <summary>
    /// The TERRAIN-mode meshes' instanced caster vertex stage, native.
    /// </summary>
    public static string MeshInstancedDepthVertexNative() => Native(MeshInstancedDepthVertex);

    /// <summary>
    /// The rocks' smoothing (RockSmoothing): <see cref="MeshVertexTess"/>, <see cref="MeshControl"/>, <see cref="MeshEvaluation"/> and its casters'
    /// twin.
    /// </summary>
    public static string MeshVertexTessNative() => Native(MeshVertexTess);

    /// <summary>
    /// The rocks' smoothing control stage, native.
    /// </summary>
    public static string MeshControlNative() => Native(MeshControl);

    /// <summary>
    /// The rocks' smoothing evaluation stage, native.
    /// </summary>
    public static string MeshEvaluationNative() => Native(MeshEvaluation);

    /// <summary>
    /// The rocks' smoothing evaluation stage for the casters, native.
    /// </summary>
    public static string MeshEvaluationDepthNative() => Native(MeshEvaluationDepth);

    /// <summary>
    /// <see cref="ShadowShaders.DepthFragment"/> (the caster block at set 0, binding 2) with the terrain's push block, so both stages of a depth
    /// program declare the same one.
    /// </summary>
    public static string DepthFragmentNative() => Native(ShadowShaders.DepthFragment);
}

/// <summary>
/// The C# side of <see cref="TerrainShaders.ConstantsBlock"/> (std140; offsets checked against the reflection by a test). GLSL bools are 32-bit (0 /
/// 1).
/// </summary>
[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Explicit, Size = 1248)]
struct TerrainConstants
{
    /// <summary>
    /// <c>uCoarseRect</c>: world x0, z0, x1, z1 of the coarse grid's first and last samples.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(0)] public System.Numerics.Vector4 CoarseRect;
    /// <summary>
    /// <c>uFineRect</c>: the same for the fine window.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(16)] public System.Numerics.Vector4 FineRect;
    /// <summary>
    /// <c>uRegion</c>: x0, z0, 1/width, 1/depth of the overlay and colour windows (they wrap: texel = world mod width).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(32)] public System.Numerics.Vector4 Region;
    /// <summary>
    /// <c>uSunColour</c>.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(48)] public System.Numerics.Vector3 SunColour;
    /// <summary>
    /// <c>uWaterHeight</c>: underwater ground is darkened (the game's wetness rule).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(60)] public float WaterHeight;
    /// <summary>
    /// <c>uAmbientSky</c>.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(64)] public System.Numerics.Vector3 AmbientSky;
    /// <summary>
    /// <c>uHalfWorld</c>: half the world's side.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(76)] public float HalfWorld;
    /// <summary>
    /// <c>uAmbientGround</c>.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(80)] public System.Numerics.Vector3 AmbientGround;
    /// <summary>
    /// <c>uFarStart</c>: the distance where the textured terrain gives way to the ground colour.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(92)] public float FarStart;
    /// <summary>
    /// <c>uCoarseCells</c>: the coarse grid's samples − 1 along X and Z.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(96)] public System.Numerics.Vector2 CoarseCells;
    /// <summary>
    /// <c>uFineCells</c>: the fine window's.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(104)] public System.Numerics.Vector2 FineCells;
    /// <summary>
    /// <c>uCellGrid</c>: the blend cells along X and Z.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(112)] public System.Numerics.Vector2 CellGrid;
    /// <summary>
    /// <c>uFineBand</c>: world units over which the fine window fades into the coarse grid.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(120)] public float FineBand;
    /// <summary>
    /// <c>uFarEnd</c>: the distance where the ground colour has taken over.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(124)] public float FarEnd;
    /// <summary>
    /// <c>uHasFine</c>: a fine window is bound.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(128)] public uint HasFine;
    /// <summary>
    /// <c>uWireframe</c>.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(132)] public uint Wireframe;
    /// <summary>
    /// <c>uHeightNormals</c>: patches take their normal from the height field; meshes (0) from their vertices.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(136)] public uint HeightNormals;
    /// <summary>
    /// <c>uTextured</c>: the biome layers are available.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(140)] public uint Textured;
    /// <summary>
    /// <c>uNormalMaps</c>.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(144)] public uint NormalMaps;
    /// <summary>
    /// <c>uHasMaps</c>: the overlay and colour windows are available.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(148)] public uint HasMaps;
    /// <summary>
    /// <c>uMapState</c>: 0 no maps, 1 maps still loading (ground colour only), 2 ready.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(152)] public int MapState;
    /// <summary>
    /// <c>uDebug</c>: 0 normal, 1 slot weights, 2 layer weights, 3 LOD-free shading.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(156)] public int Debug;
    /// <summary>
    /// <c>uFeature</c>: map features (no road layer, slope clamped to 1, cliff weights per vertex).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(160)] public uint Feature;
    /// <summary>
    /// <c>uFeatureBiome</c>: a feature's one biome (parameter row); -1 blends as the terrain.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(164)] public int FeatureBiome;
    /// <summary>
    /// <c>uHasGround</c>: the whole-world ground colour map is available.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(168)] public uint HasGround;
    /// <summary>
    /// <c>uHasWorldColour</c>: the whole-world colour map is available.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(172)] public uint HasWorldColour;
    /// <summary>
    /// Bindless index of <c>uHeightCoarse</c> (the whole world, R16).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(176)] public uint HeightCoarse;
    /// <summary>
    /// Bindless index of <c>uHeightFine</c> (the fine window).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(180)] public uint HeightFine;
    /// <summary>
    /// Bindless index of <c>uDiffuse</c> (the near diffuse array).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(184)] public uint Diffuse;
    /// <summary>
    /// Bindless index of <c>uNormal</c> (the near normal array).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(188)] public uint Normal;
    /// <summary>
    /// Bindless index of <c>uParams</c> (a row per biome).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(192)] public uint Params;
    /// <summary>
    /// Bindless index of <c>uCells</c> (the blend cells, integer).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(196)] public uint Cells;
    /// <summary>
    /// Bindless index of <c>uBlendMap</c> (the whole world's slot weights).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(200)] public uint BlendMap;
    /// <summary>
    /// Bindless index of <c>uOverlay</c> (the overlay window: grass, dirt, road).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(204)] public uint Overlay;
    /// <summary>
    /// Bindless index of <c>uColour</c> (the colour window: tint and gloss).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(208)] public uint Colour;
    /// <summary>
    /// Bindless index of <c>uGround</c> (the whole world's ground colour).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(212)] public uint Ground;
    /// <summary>
    /// Bindless index of <c>uWorldColour</c> (the whole world's colour map, downsampled).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(216)] public uint WorldColour;
    /// <summary>
    /// <c>uGrid</c>: the sandbox's floor grid.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(220)] public uint Grid;
    /// <summary>
    /// <c>uCliffEps</c>: the cliff weights up to this are dropped, the next as much ramp in (0: every nonzero weight
    /// counts; <see cref="TerrainLayerSkip"/>).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(224)] public float CliffEps;
    /// <summary>
    /// Bindless index of <c>uInteriorMask</c> (<see cref="InteriorMaskRenderer"/>).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(228)] public uint InteriorMask;
    /// <summary>
    /// <c>uInteriorCut</c>: the interior cut is on for the draw.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(232)] public uint InteriorCut;
    /// <summary>
    /// Bindless index of <c>uBlood</c> (the blood cells' layers, <see cref="TerrainDecalRenderer"/>).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(236)] public uint Blood;
    /// <summary>
    /// <c>uBloodCount</c>: the blood cells in use (0: no blood).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(240)] public int BloodCount;
    /// <summary>
    /// <c>uBloodCellSize</c>: a blood cell's side (world units).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(244)] public float BloodCellSize;
    /// <summary>
    /// Bindless index of <c>uHeight</c> (the layers' heights, GroundRelief).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(248)] public uint Height;
    /// <summary>
    /// <c>uParallax</c>: the ground parallax's depth of the height range (world units; 0 off).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(252)] public float Parallax;
    /// <summary>
    /// <c>uBloodCells</c>: column, row, layer per cell in use.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(256)] public BloodCells BloodCells;
    /// <summary>
    /// <c>uDisplace</c>: the ground displacement near the eye (world units; 0 off).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(768)] public float Displace;
    /// <summary>
    /// Bindless index of <c>uRelief</c> (per layer slot: 1 / (side × its height's steepness), 0 flat).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(772)] public uint Relief;
    /// <summary>
    /// <c>uDisplaceEnd</c>: GroundRelief.DisplaceDistance (displaced in full to 60% of it).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(776)] public float DisplaceEnd;
    /// <summary>
    /// <c>uParallaxEnd</c>: GroundRelief.ParallaxDistance (the parallax in full to half of it, none from it).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(780)] public float ParallaxEnd;
    /// <summary>
    /// <c>uOverlayRelief</c>: the grass, slope, dirt and road layers' share of relief (0: the base layer alone).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(784)] public float OverlayRelief;
    /// <summary>
    /// <c>uSelfShadow</c>: the relief self-shadow's darkening.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(788)] public float SelfShadow;
    /// <summary>
    /// <c>uTessDetail</c>: GroundRelief.TessDetail (the segments' length divided by it).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(792)] public float TessDetail;
    /// <summary>
    /// <c>uRockRound</c>: RockSmoothing.Roundness, the curve's share.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(796)] public float RockRound;
    /// <summary>
    /// <c>uFieldOrigin</c>: the texture field's corner (the terrain sandbox).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(800)] public System.Numerics.Vector2 FieldOrigin;
    /// <summary>
    /// <c>uFieldTile</c>: a field tile's side (world units).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(808)] public float FieldTile;
    /// <summary>
    /// <c>uFieldColumns</c>: the field's tiles a row.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(812)] public int FieldColumns;
    /// <summary>
    /// <c>uFieldCount</c>: the field's tiles (0: no field).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(816)] public int FieldCount;
    /// <summary>
    /// Bindless index of <c>uFieldTiles</c> (per tile: biome row, layer, resident).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(820)] public uint FieldTiles;
    /// <summary>
    /// <c>uMaxDepth</c>: GroundRelief.MaxDepth over ReferenceDepth, the most a layer's depth gives.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(824)] public float MaxDepth;
    /// <summary>
    /// <c>uTargetSlope</c>: the root-mean-square slope a layer is given at its tile's size.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(828)] public float TargetSlope;
    /// <summary>
    /// <c>uScaleFollow</c>: the power the layer depth is raised to (0 every layer as deep, 1 in proportion).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(832)] public float ScaleFollow;
    /// <summary>
    /// <c>uCliffScale</c>: the cliff layer's depth times this (its cap too).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(836)] public float CliffScale;
    /// <summary>
    /// Bindless index of <c>uGroundSide</c>, the resolved colour's input: the ground's distance to the nearest object (<c>Gi.GroundSidePass</c>);
    /// 0: none traced.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(840)] public uint GroundSide;
    /// <summary>
    /// <c>uPixelScale</c>: pixels per radian of the picture.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(844)] public float PixelScale;
    /// <summary>
    /// <c>uBroadCut</c>: the displacement leaves out shapes wider than this (world units; 0 keeps all).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(848)] public float BroadCut;
    /// <summary>
    /// <c>uReliefQuality</c>: 0 low, 1 medium, 2 high.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(852)] public int ReliefQuality;
    /// <summary>
    /// Bindless index of <c>uDiffuseFar</c> (every resident pair, smaller).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(856)] public uint DiffuseFar;
    /// <summary>
    /// Bindless index of <c>uNormalFar</c>.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(860)] public uint NormalFar;
    /// <summary>
    /// <c>uFarLod</c>: the near level from which a sample reads the far arrays.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(864)] public float FarLod;
    /// <summary>
    /// Bindless index of <c>uBakeAlbedo</c> (the material cache's albedo and gloss; <see cref="MaterialCache"/>).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(868)] public uint BakeAlbedo;
    /// <summary>
    /// Bindless index of <c>uBakeNormal</c> (its shading normal and rain absorbance).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(872)] public uint BakeNormal;
    /// <summary>
    /// <c>uBakeLevels</c>: the cache's levels (0: none, every pixel shades the layers).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(876)] public int BakeLevels;
    /// <summary>
    /// <c>uBakeOrigin</c>: per cache level.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(880)] public BakeOrigins BakeOrigin;
    /// <summary>
    /// <c>uBakeReach</c>: the cache is read nearer than this (beyond it a biome's distance fade, which the bake has not, may begin).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(1008)] public float BakeReach;
    /// <summary>
    /// Bindless index of <c>uTrails</c>: the ground trails' coarse height (<see cref="TerrainTrailRenderer"/>).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(1012)] public uint Trails;
    /// <summary>
    /// <c>uTrailDepth</c>: a full mark's depth in world units.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(1016)] public float TrailDepth;
    /// <summary>
    /// <c>uTrailMesh</c>: 1 where the mesh carries the trails (displaced with no parallax to march them).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(1020)] public float TrailMesh;
    /// <summary>
    /// <c>uTrailWindow</c>: the coarse window's centre x, z, half its side and 1 / its side.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(1024)] public System.Numerics.Vector4 TrailWindow;
    /// <summary>
    /// Bindless index of <c>uTrailsFine</c>: the fine image (x the height, y 1 where a mark was recorded).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(1040)] public uint TrailFine;
    /// <summary>
    /// <c>uBakeBias</c>: the upscaler's texture bias (negative), so the cache level is chosen that much finer.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(1044)] public float BakeBias;
    /// <summary>
    /// Bindless index of <c>uTrailCells</c>: the grid of cells a stamp wrote to.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(1048)] public uint TrailCells;
    /// <summary>
    /// Bindless index of <c>uResolveG</c>, the resolved colour's input (TerrainRenderer.Resolve): the prepass's target.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(1052)] public uint ResolveG;
    /// <summary>
    /// <c>uTrailFineWindow</c>: the fine window as <see cref="TrailWindow"/> (half 0: none).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(1056)] public System.Numerics.Vector4 TrailFineWindow;
    /// <summary>
    /// Bindless index of <c>uResolveDepth</c>, the resolved colour's input: the scene's depth.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(1072)] public uint ResolveDepth;
    /// <summary>
    /// Bindless index of <c>uReliefA</c>, the relief pass's first target (TerrainRenderer.Resolve): the ground's and the X projection's moves.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(1076)] public uint ReliefA;
    /// <summary>
    /// Bindless index of <c>uReliefB</c>, the relief pass's second target: the Z projection's move, the shade and the puddles' trough.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(1080)] public uint ReliefB;
    /// <summary>
    /// <c>uResolveInverse</c>, the resolved colour's input: clip space to the point less the eye.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(1088)] public System.Numerics.Matrix4x4 ResolveInverse;
    /// <summary>
    /// <c>uRockDisplace</c>: RockSmoothing relief depth, distance, detail and max edge level (x &lt;= 0: Phong smoothing only).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(1152)] public System.Numerics.Vector4 RockDisplace;
    /// <summary>
    /// <c>uCliffDisplace</c>: GroundRelief steep cliffside depth, distance, slope start and detail (x &lt;= 0: off).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(1168)] public System.Numerics.Vector4 CliffDisplace;
    /// <summary>
    /// <c>uCliffExtra</c>: steep ridge refine pixels (x) and cliff POM skip switch (y &gt; 0.5 skips redundant cliff POM where tessellated).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(1184)] public System.Numerics.Vector4 CliffExtra;
    /// <summary>
    /// Bindless index of <c>uDiffuseMid</c> (tier 1 near diffuse array, 2× base size).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(1200)] public uint DiffuseMid;
    /// <summary>
    /// Bindless index of <c>uNormalMid</c> (tier 1 near normal array, 2× base size).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(1204)] public uint NormalMid;
    /// <summary>
    /// Bindless index of <c>uDiffuseHigh</c> (tier 2 near diffuse array, 4× base size).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(1208)] public uint DiffuseHigh;
    /// <summary>
    /// Bindless index of <c>uNormalHigh</c> (tier 2 near normal array, 4× base size).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(1212)] public uint NormalHigh;

    /// <summary>
    /// <c>uPuddleHollowRect</c>: the puddle hollow table's world x0, z0, x1, z1 (<see cref="PuddleHollow.None"/>: no table).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(1216)] public System.Numerics.Vector4 PuddleHollowRect;

    /// <summary>
    /// Bindless index of <c>uPuddleHollow</c> (<see cref="PuddleHollow"/>).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(1232)] public uint PuddleHollow;
}

/// <summary>
/// The material cache's levels for <see cref="TerrainConstants.BakeOrigin"/> (std140 <c>vec4[8]</c>, up to <c>MaterialCache.CacheLevels</c> used): x, z
/// of the first texel's corner, the texel, the side (0: not valid; negative: a first bake under way over that square, the side negated).
/// </summary>
[System.Runtime.CompilerServices.InlineArray(8)]
struct BakeOrigins
{
    /// <summary>
    /// One level.
    /// </summary>
    System.Numerics.Vector4 _level;
}

/// <summary>
/// The cells of <see cref="TerrainConstants.BloodCells"/>: column, row, layer (std140 <c>vec4[32]</c>).
/// </summary>
[System.Runtime.CompilerServices.InlineArray(TerrainDecalRenderer.MaxSlots)]
struct BloodCells
{
    /// <summary>
    /// One cell.
    /// </summary>
    System.Numerics.Vector4 _cell;
}

/// <summary>
/// The C# side of <see cref="TerrainShaders.PushMembers"/> (std430 push constants): a patch's <c>uNode</c>, <c>uMorph</c> and <c>uEdges</c>.
/// </summary>
[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Explicit, Size = 28)]
struct TerrainPush
{
    /// <summary>
    /// <c>uNode</c>: the patch's x0, z0, size and cells.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(0)] public System.Numerics.Vector4 Node;
    /// <summary>
    /// <c>uMorph</c>: the distances where morphing starts and ends (start at least 1e30: never).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(16)] public System.Numerics.Vector2 Morph;

    /// <summary>
    /// <c>uEdges</c>: the sides of a tessellated patch that border a plain one, and its drawn part (<see cref="PatchSeams.Encode"/>); 0 elsewhere.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(24)] public float Edges;
}

/// <summary>
/// The C# side of <see cref="TerrainShaders.RockBakePushMembers"/> (std430 push constants, 84 bytes; the node and morph at 0 and 16 are unused): a
/// bake draw's frame.
/// </summary>
[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Explicit, Size = 96)]
struct TerrainBakePush
{
    /// <summary>
    /// The frame's direction towards the viewer; w the distance the material is shaded at.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(32)] public System.Numerics.Vector4 Dir;
    /// <summary>
    /// The image's right axis.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(48)] public System.Numerics.Vector4 Right;
    /// <summary>
    /// The image's up axis.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(64)] public System.Numerics.Vector4 Up;
    /// <summary>
    /// The output pass (the rock bake's output; the material cache's level).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(80)] public int Pass;
}