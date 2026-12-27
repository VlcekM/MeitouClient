using System.Globalization;
using Meitou.Data.World;

using Meitou.Game.Rendering.Terrain;

namespace Meitou.Game.Rendering.Shadows;

/// <summary>
/// GLSL of the Meitou shadows (the <c>shadows</c> enhancement; docs/formats/shadows.md, "Meitou shadows"): the receiver
/// <c>kenshiShadowMeitou</c> that <see cref="ShadowShaders.Functions"/> dispatches to when the receiver block's mode is 1, the terrain
/// shadow sweep and the blocker map pass. The cascade matrices are the faithful block's (<see cref="ShadowShaders.ReceiverBlock"/>, the same layout);
/// what only Meitou needs is in its own block (<see cref="Block"/>, binding <see cref="Binding"/>).
/// </summary>
static class MeitouShadowShaders
{
    /// <summary>
    /// The Meitou block's uniform buffer binding point.
    /// </summary>
    public const uint Binding = 8;

    /// <summary>
    /// The Meitou block's GLSL name.
    /// </summary>
    public const string Block = "MeitouShadowReceiver";

    /// <summary>
    /// Size of <see cref="Block"/> (std140): two vec4 arrays of <see cref="ShadowSettings.MaxCascades"/>, four vec4, a mat4 and a vec4.
    /// </summary>
    public const int BlockBytes = 2 * ShadowSettings.MaxCascades * 16 + 4 * 16 + 64 + 16;

    /// <summary>
    /// Float offsets in <see cref="Block"/> of the members after the two per-cascade arrays (<c>uMsParams</c> and on).
    /// </summary>
    public const int ParamsOffset = 2 * ShadowSettings.MaxCascades * 4;

    /// <summary>
    /// Taps of the filter and of the blocker search.
    /// </summary>
    public const int FilterTaps = 16, BlockerTaps = 8;

    /// <summary>
    /// The sunflower disk of <paramref name="n"/> points as GLSL vec2 constants (radius sqrt((k + 0.5) / n), angle k times the golden angle).
    /// </summary>
    static string Disk(int n) => string.Join(", ", Enumerable.Range(0, n).Select(k =>
    {
        double r = Math.Sqrt((k + 0.5) / n), a = k * 2.3999632;
        return $"vec2({F((float)(r * Math.Cos(a)))}, {F((float)(r * Math.Sin(a)))})";
    }));

    /// <summary>
    /// A float as a GLSL literal (invariant culture, always with a decimal point).
    /// </summary>
    static string F(float v) => v.ToString("0.#########", CultureInfo.InvariantCulture) + (v == MathF.Floor(v) ? ".0" : "");

    /// <summary>
    /// Included by <see cref="ShadowShaders.Functions"/> after the faithful receiver (it uses that block, the map and
    /// <c>kenshiShadowFaithful</c>). In a vertex stage (the grass's includes the lighting) it falls back to the faithful receiver:
    /// derivatives and the pixel position exist only in fragment stages (the compiler defines MEITOU_FRAGMENT there).
    /// </summary>
    public static readonly string Functions = $$"""

        layout(std140) uniform {{Block}}
        {
            vec4 uMsSlice[{{ShadowSettings.MaxCascades}}];      // x: first view depth the cascade serves (its blend band included), y: last, z: filter radius (tile UV), w: texel (world)
            vec4 uMsBox[{{ShadowSettings.MaxCascades}}];        // x: world units per tile UV, y: box depth (world), z: blocker search radius (tile UV), w: penumbra (tile UV) per world unit of blocker distance
            vec4 uMsParams;        // x: noise offset (changes per frame under a temporal upscaler), y: shadow range, z: fade start, w: terrain term fade start
            vec4 uMsTerrain;       // xy: world x, z of the first sample, z: samples per world unit, w: 1 when the terrain term is on
            vec4 uMsTerrain2;      // x: samples per side, y: height bias, z: minimum softness (height), w: softness per unit of occluder distance
            vec4 uMsFlags;         // x: 1 when the blocker map is valid (contact-hardening penumbrae), y: terrain term fade end, z: cascades filtered in full (the filter tier), w: cascades with character layers (the traced sun)
            mat4 uMsLandmarkTile;  // (world - origin) -> (u, v, depth) in the landmark map (ShadowPass.Meitou, "landmark shadows")
            vec4 uMsLandmark;      // x: filter radius (UV), y: normal offset (world), z: 1 when the traced sun's map is on (msVolumeOn), w: 1 when the landmark map is on
        };
        // While set (kenshiLight, the traced sun's term): the cascades are left out; the rays hold their casters.
        bool msTraced = false;
        // While set (kenshiLight, the share of a traced receiver the rays hand to the cascades): the cascades alone, not the sun map.
        bool msCascadesOnly = false;
        // The cross product of the world position's derivatives (the surface's plane), taken by kenshiLight before a branch around the lookup (derivatives need
        // the whole quad), and whether it is set: the lookup then uses it instead of its own.
        vec3 msPlane = vec3(0.0);
        bool msPlaneSet = false;
        uniform sampler2D uShadowTerrain;   // per world grid sample: (height of the shadow's top, distance to the occluder)
        uniform sampler2DArray uShadowBlocker;   // the cascades' depth at half resolution, nearest of each 2 × 2 (raw, for the blocker search), a layer per cascade
        uniform sampler2DShadow uShadowLandmark;   // the landmarks' depth along the sun (comparison)

        uniform sampler2DArray uShadowSunMap;   // the traced sun's map (Gi.TracedSunVolume): a layer per square, the distance from its plane to the first caster

        // The traced sun's map (ShadowPass.PutSunMap), on while the sun is traced (uMsLandmark.z 1); its tiles and slices from ShadowPass.SunMapSlot (msSun). Tile msSun + l takes the
        // position relative to the eye to layer l's (u, v, distance from its plane), uMsSlice[msSun].x the layers, uMsSlice[msSun + 1].xyz towards the sun and w the view depth the rays
        // end at, uMsSlice[msSun + 2] each layer's texel. It serves every depth (no cascade is drawn with it). Returns -1 outside its squares so callers can hand off to msTerrain/msLandmark.
        const int msSun = {{ShadowPass.SunMapSlot}};
        bool msVolumeOn() { return uMsLandmark.z > 0.5 && uShadowOrigin.w > 0.5; }
        float msVolumeLookup(vec3 world)
        {
            vec3 rel = world - uShadowOrigin.xyz;
            for (int l = 0; l < int(uMsSlice[msSun].x); l++)
            {
                vec3 c = (uShadowTile[msSun + l] * vec4(rel, 1.0)).xyz;
                ivec2 size = textureSize(uShadowSunMap, 0).xy;
                vec2 f = c.xy * vec2(size) - 0.5;
                ivec2 i = ivec2(floor(f));
                if (i.x < 0 || i.y < 0 || i.x >= size.x - 1 || i.y >= size.y - 1) continue;
                vec2 a = f - vec2(i);
                float reach = c.z - uMsSlice[msSun + 2][l] * 1.5;
                vec4 lit = vec4(texelFetch(uShadowSunMap, ivec3(i, l), 0).r >= reach ? 1.0 : 0.0, texelFetch(uShadowSunMap, ivec3(i + ivec2(1, 0), l), 0).r >= reach ? 1.0 : 0.0,
                    texelFetch(uShadowSunMap, ivec3(i + ivec2(0, 1), l), 0).r >= reach ? 1.0 : 0.0, texelFetch(uShadowSunMap, ivec3(i + ivec2(1, 1), l), 0).r >= reach ? 1.0 : 0.0);
                return mix(mix(lit.x, lit.y, a.x), mix(lit.z, lit.w, a.x), a.y);
            }
            return -1.0;
        }
        float msVolumeAt(vec3 world)
        {
            float v = msVolumeLookup(world);
            return v >= 0.0 ? v : 1.0;
        }
        // A surface's: looked up a little towards the sun, so that it does not shade itself (-1 outside the sun map's squares).
        float msVolumeSurface(vec3 world, float depth) { return msVolumeLookup(world + uMsSlice[msSun + 1].xyz * 2.0); }

        // The terrain's own shadow beyond the cascades: a world point is shadowed by the land towards the sun when it lies below the
        // top of that land's shadow (precomputed per sun direction, TerrainShadowMap), softened by the occluder's distance.
        float msTerrain(vec3 world, float depth)
        {
            if (uMsTerrain.w < 0.5) return 1.0;
            float w = smoothstep(uMsParams.w, uMsFlags.y, depth);
            if (w <= 0.0) return 1.0;
            vec2 grid = (world.xz - uMsTerrain.xy) * uMsTerrain.z;
            vec2 ht = textureLod(uShadowTerrain, (grid + 0.5) / uMsTerrain2.x, 0.0).rg;
            float soft = uMsTerrain2.z + ht.y * uMsTerrain2.w;
            float lit = smoothstep(-soft, soft, world.y + uMsTerrain2.y - ht.x);
            return mix(1.0, lit, w);
        }

        // The filter's sunflower disks (point k at radius sqrt((k + 0.5) / n), angle k times the golden angle) as constants: each tap used to
        // take a sqrt, a sine and a cosine, per pixel. The blocker search and the landmark filter use the 8-point disk too.
        const vec2 msDisk8[8] = vec2[]({{Disk(8)}});
        const vec2 msDisk16[16] = vec2[]({{Disk(16)}});

        // A program may define MS_NO_BLOCKER_SEARCH before including this: its receivers then filter at the minimum radius without the
        // blocker search (the impostors: far, a few pixels per crown, and the search was 30 % of their cost; docs/impostors.md section 14).
        #ifdef MEITOU_FRAGMENT
        // Interleaved gradient noise (Jimenez 2014): a per-pixel angle whose neighbours differ, so a few taps look like many.
        float msNoise(vec2 p) { return fract(52.9829189 * fract(dot(p, vec2(0.06711056, 0.00583715)))); }

        #ifndef SHADOW_TRACED_SUN
        // The direction the tile's v runs along light-space y: 1 where it runs with it (Vulkan), -1 where it runs against it (Metal: ShadowPass.ReceiverTile
        // flips v, as its render targets are top-down). Both axes are rows of the matrices, taken in world space, so their dot product has the sign.
        float msTileV(int c)
        {
            vec3 v = vec3(uShadowTile[c][0][1], uShadowTile[c][1][1], uShadowTile[c][2][1]);
            vec3 y = vec3(uShadowLight[0][1], uShadowLight[1][1], uShadowLight[2][1]);
            return dot(v, y) < 0.0 ? -1.0 : 1.0;
        }

        // One cascade: the point moved off its surface by a normal offset of a quarter to half a texel, a blocker search in the half-resolution map
        // (when there is one) for the penumbra's width, then a rotated Vogel disk of bilinear comparisons whose depths follow the
        // receiver's plane. -1 when the point (with the filter) is not in the cascade's box, e.g. one drawn some frames ago. (No out
        // parameters: the interface scan of the Vulkan layer would take a global-scope "out" for a stage output.)
        float msCascade(int c, vec3 world, vec3 ng, vec3 nl, float noise)
        {
            int layer = c;
            float texel = uMsSlice[c].w;
            float cosL = clamp(-nl.z, 0.0, 1.0);
            vec3 p = world - uShadowOrigin.xyz + ng * (texel * (0.25 + 0.25 * sqrt(1.0 - cosL * cosL)));
            vec3 t = (uShadowTile[c] * vec4(p, 1.0)).xyz;
            float radius = uMsSlice[c].z;
            float reach = uMsBox[c].z + uShadowExtent[c].y * 2.0;
            if (any(lessThan(t.xy, vec2(reach))) || any(greaterThan(t.xy, vec2(1.0 - reach))) || t.z >= 1.0) return -1.0;
            // The receiver's plane in tile units: depth change per unit of tile UV (steep planes clamped). The light-space y is turned to run with v.
            float nz = max(cosL, 0.25);
            vec2 slope = vec2(nl.x, nl.y * msTileV(c)) * (uMsBox[c].x / (nz * uMsBox[c].y));
            // The bias, all of it the receiver's (the casters are drawn with none): its plane's depth change over one texel each way (a bilinear
            // compare reads the four texels round its point, each up to a texel off it) and a quarter texel. A caster's bias by its own slope left
            // every shadow short of its caster's foot by up to ten texels along the light: lit bands under stair treads and cart sides.
            t.z -= (abs(slope.x) + abs(slope.y)) * (texel / uMsBox[c].x) + 0.25 * texel / uMsBox[c].y;
            float angle = noise * 6.2831853;
            vec2 rot = vec2(cos(angle), sin(angle));
            // The filter tier: the nearest cascades in full, the others half the taps at the least radius (no blocker search).
            bool full = float(c) < uMsFlags.z;
            int taps = full ? {{FilterTaps}} : {{FilterTaps / 2}};
            #ifndef MS_NO_BLOCKER_SEARCH
            if (full && uMsFlags.x > 0.5)
            {
                // Blocker search: the mean depth of what lies nearer the sun than the point, within the widest penumbra.
                float search = uMsBox[c].z, sum = 0.0, found = 0.0;
                for (int k = 0; k < {{BlockerTaps}}; k++)
                {
                    vec2 d = msDisk8[k];
                    vec2 o = vec2(rot.x * d.x - rot.y * d.y, rot.y * d.x + rot.x * d.y) * search;
                    vec2 uv = clamp(t.xy + o, vec2(0.0), vec2(1.0));
                    float z = textureLod(uShadowBlocker, vec3(uv, float(layer)), 0.0).r;
                    float limit = t.z + dot(o, slope) - 0.0005;
                    if (z < limit) { sum += z; found += 1.0; }
                }
                if (found < 0.5) return 1.0;   // nothing between the point and the sun
                float blocker = sum / found;
                radius = clamp(radius + (t.z - blocker) * uMsBox[c].y * uMsBox[c].w, radius, uMsBox[c].z);
            }
            #endif
            float lit = 0.0;
            if (full)
            {
                // Every other point of the disk first (each half spans the whole radius): where they all agree, the pixel wholly lit or wholly in
                // shadow, the other half is skipped. In a penumbra the sum is that of all the points.
                for (int k = 0; k < {{FilterTaps}}; k += 2)
                {
                    vec2 d = msDisk16[k];
                    vec2 o = vec2(rot.x * d.x - rot.y * d.y, rot.y * d.x + rot.x * d.y) * radius;
                    lit += shadowLayer(t.xy + o, layer, t.z + dot(o, slope));
                }
                if (lit == 0.0 || lit == {{F(FilterTaps / 2)}}) return lit / {{F(FilterTaps / 2)}};
                for (int k = 1; k < {{FilterTaps}}; k += 2)
                {
                    vec2 d = msDisk16[k];
                    vec2 o = vec2(rot.x * d.x - rot.y * d.y, rot.y * d.x + rot.x * d.y) * radius;
                    lit += shadowLayer(t.xy + o, layer, t.z + dot(o, slope));
                }
                return lit / {{F(FilterTaps)}};
            }
            for (int k = 0; k < {{FilterTaps / 2}}; k++)
            {
                vec2 d = msDisk8[k];
                vec2 o = vec2(rot.x * d.x - rot.y * d.y, rot.y * d.x + rot.x * d.y) * radius;
                lit += shadowLayer(t.xy + o, layer, t.z + dot(o, slope));
            }
            return lit / {{F(FilterTaps / 2)}};
        }
        #endif

        // The landmarks' shadow beyond the cascades (they draw the near ones): one map along the sun around every landmark drawn, read with
        // the terrain term's fade, the point moved off its surface by the normal offset, a rotated 8-tap disk. Outside the map: lit.
        float msLandmark(vec3 world, vec3 ng, float depth, float noise)
        {
            if (uMsLandmark.w < 0.5) return 1.0;
            float w = smoothstep(uMsParams.w, uMsFlags.y, depth);
            if (w <= 0.0) return 1.0;
            vec3 t = (uMsLandmarkTile * vec4(world - uShadowOrigin.xyz + ng * uMsLandmark.y, 1.0)).xyz;
            if (any(lessThan(t.xy, vec2(0.0))) || any(greaterThan(t.xy, vec2(1.0))) || t.z <= 0.0) return 1.0;
            float angle = noise * 6.2831853;
            vec2 rot = vec2(cos(angle), sin(angle));
            float lit = 0.0;
            for (int k = 0; k < 8; k++)
            {
                vec2 d = msDisk8[k];
                vec2 o = vec2(rot.x * d.x - rot.y * d.y, rot.y * d.x + rot.x * d.y) * uMsLandmark.x;
                lit += textureLod(uShadowLandmark, vec3(t.xy + o, min(t.z, 1.0)), 0.0);
            }
            return mix(1.0, lit / 8.0, w);
        }

        #ifndef SHADOW_TRACED_SUN
        // The first cascade whose slice and box hold the point, blended into the next over the last part of its slice; 1 in none. One call of
        // msCascade serves both reads (the next cascade's on the following step): a second call site made the NVIDIA driver compile the
        // filter once more per kenshiShadow call (docs/renderer-native.md "Pipeline creation time").
        float msCascades(vec3 world, float depth, vec3 ng, vec3 nl, float noise)
        {
            int count = min(int(uShadowForward.w), {{ShadowSettings.MaxCascades}});
            float s = 1.0, b = 0.0;
            bool blending = false;
            for (int c = 0; c < count; c++)
            {
                if (!blending && depth > uMsSlice[c].y) continue;
                float v = msCascade(c, world, ng, nl, noise);
                if (blending) return v >= 0.0 ? mix(s, v, b) : s;
                if (v < 0.0) continue;   // not in this box: the next, coarser cascade
                s = v;
                // Over the last part of the slice the next cascade is blended in (it covers that band too): no seam.
                if (c + 1 >= count) return s;
                float band = uMsSlice[c + 1].x;
                b = clamp((depth - band) / max(uMsSlice[c].y - band, 1e-3), 0.0, 1.0);
                if (b <= 0.0) return s;
                blending = true;
            }
            return s;
        }
        #endif

        float kenshiShadowMeitou(vec3 world, vec3 n)
        {
            if (uShadowOrigin.w < 0.5) return 1.0;
            float depth = dot(world - uShadowOrigin.xyz, uShadowForward.xyz);
            // Uniform fast path for reflections (ShadowPass.TryGetReflectionTerrainBlocks): skips cascades, landmarks and derivatives for 1-tap terrain shadow only.
            if (uMsParams.y < 0.0 && uMsLandmark.w < 0.5) return msTerrain(world, depth);
            // The surface's own plane (the triangle's, not the shading normal, which may carry a normal map), facing like n.
            vec3 ng = msPlaneSet ? msPlane : cross(dFdx(world), dFdy(world));
            float len = length(ng);
            ng = len > 1e-20 ? ng / len : n;
            if (dot(ng, n) < 0.0) ng = -ng;
            vec3 nl = mat3(uShadowLight) * ng;
            float noise = msNoise(gl_FragCoord.xy + uMsParams.x);
            float csm = 1.0;
            float mapDepth = depth;
            // The traced sun's term (ShadowPass.Traced) takes no cascade: the rays hold everything the cascades held, the terrain and landmark maps stay.
            if (depth < uMsParams.y && !msTraced)
            {
                // Traced, what draws no traced pixel (impostors, the reflection, foam, skin entry) reads the sun map; outside its squares, hand off immediately to msTerrain/msLandmark.
                if (msVolumeOn() && !msCascadesOnly)
                {
                    float v = msVolumeSurface(world, depth);
                    if (v >= 0.0) csm = v;
                    else mapDepth = max(depth, uMsFlags.y);
                }
                #ifndef SHADOW_TRACED_SUN
                else csm = msCascades(world, depth, ng, nl, noise);
                #endif
                csm = mix(csm, 1.0, smoothstep(uMsParams.z, uMsParams.y, depth));   // no hard edge where the range ends
            }
            return min(csm, min(msTerrain(world, mapDepth), msLandmark(world, ng, mapDepth, noise)));
        }
        #else
        float kenshiShadowMeitou(vec3 world, vec3 n) { return kenshiShadowFaithful(world, n); }
        #endif

        """;

    /// <summary>
    /// One pass of the terrain shadow sweep over the world height grid (<see cref="TerrainShadowMap"/>): each sample takes the higher of its own
    /// shadow top and that of the sample <c>uStep</c> towards the sun, lowered by the sun's slope over that distance. The first pass reads the raw
    /// heights (the land one sample towards the sun); after n passes every sample has seen 2^n samples.
    /// </summary>
    public const string SweepFragment = """
        #version 330 core
        uniform sampler2D uSource;   // the first pass: raw heights (R16, × 9800); then the previous pass (height, distance)
        uniform int uFirst;
        uniform vec2 uStep;          // samples towards the sun
        uniform float uDrop;         // the sun's fall over that distance (world)
        uniform float uDistance;     // that distance (world)
        uniform float uSize;         // samples per side
        out vec4 fragColour;
        void main()
        {
            vec2 here = gl_FragCoord.xy;
            vec2 there = here + uStep;
            bool outside = any(lessThan(there, vec2(0.5))) || any(greaterThan(there, vec2(uSize - 0.5)));
            if (uFirst == 1)
            {
                float h = outside ? -60000.0 : max(texture(uSource, there / uSize).r * 9800.0 - uDrop, -60000.0);
                fragColour = vec4(h, uDistance, 0.0, 1.0);
                return;
            }
            vec2 a = texture(uSource, here / uSize).rg;
            if (!outside)
            {
                vec2 b = texture(uSource, there / uSize).rg + vec2(-uDrop, uDistance);
                if (b.x > a.x) a = b;
            }
            fragColour = vec4(a, 0.0, 1.0);
        }
        """;

    /// <summary>
    /// The blocker map's layer <c>uLayer</c>: that cascade's raw depth (comparison off while it runs), the nearest of each 2 × 2 texels.
    /// </summary>
    public const string BlockerFragment = """
        #version 330 core
        uniform sampler2DArray uAtlas;
        uniform float uAtlasSize;
        uniform int uLayer;
        out vec4 fragColour;
        void main()
        {
            vec2 base = floor(gl_FragCoord.xy) * 2.0;
            float z = 1.0;
            for (int j = 0; j < 2; j++)
                for (int i = 0; i < 2; i++)
                    z = min(z, texelFetch(uAtlas, ivec3(ivec2(base) + ivec2(i, j), uLayer), 0).r);
            fragColour = vec4(z, 0.0, 0.0, 1.0);
        }
        """;
}