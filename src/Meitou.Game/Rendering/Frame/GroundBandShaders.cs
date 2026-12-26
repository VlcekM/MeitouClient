using System.Globalization;

namespace Meitou.Game.Rendering.Frame;

/// <summary>
/// The terrain-object blend's shared rules (docs/render-objects.md "Terrain-object blend"; KenshiNative's <c>kn_terrain_blend.hlsl</c>): the band's
/// height,
/// its noise and its profile, for the objects' band (<see cref="Shaders.MeshFragment"/>), the map features' (<c>Terrain.TerrainShaders</c>) and the
/// ground beside them (the terrain resolve's ground side, <c>Gi.GroundSidePass</c>).
/// </summary>
static class GroundBandShaders
{
    /// <summary>
    /// The terrain-object blend is drawn (the <c>groundblend</c> switch, <see cref="Enhancements"/>): off, objects draw with the programs without it
    /// and no ground side is traced.
    /// </summary>
    public static bool Enabled { get; set; } = true;

    /// <summary>
    /// The band's height H in world units for buildings and walls: the most a standard object takes (KenshiNative <c>object_blend_height</c>, 4 by
    /// default, 1 in the preset its author plays with; 4 read here as a haze up the wall, 1 left walls with too little sand).
    /// </summary>
    public const float Height = 2;

    /// <summary>
    /// The band's height ceiling in world units for non-TERRAIN opaque foliage (trunks, cacti, dead wood): kept low so sand grounds the root
    /// without climbing up short desert plants.
    /// </summary>
    public const float FoliageHeight = 0.65f;

    /// <summary>
    /// The band's height ceiling in world units for large natural rock formations (TERRAIN-mode rocks and large map features): taller than
    /// <see cref="Height"/> so large desert formations gather wide, gradual sand drifts while building walls keep <see cref="Height"/>.
    /// </summary>
    public const float RockHeight = 7.0f;

    /// <summary>
    /// An object's band as a share of its height (KenshiNative <c>object_blend_scale</c>): a wall 17 units tall takes the whole <see cref="Height"/>,
    /// a bedroll a few tenths of a unit, so it lies on the sand instead of under it.
    /// </summary>
    public const float HeightShare = 0.12f;

    /// <summary>
    /// A thin object's band as a share of its thickness (KenshiNative <c>KN_TOB_THIN_SHARE</c>): a post or a lamp's mast holds a drift a quarter
    /// of its width.
    /// </summary>
    public const float ThinShare = 0.22f;

    /// <summary>
    /// Objects lower than the first height take no band, those taller than the second their whole share (smoothstep between): a bedroll or a mat
    /// lies on the sand, a crate gathers a little, a wall its drift.
    /// </summary>
    public const float LowFrom = 3, LowTo = 10;

    /// <summary>
    /// The band of an object of <paramref name="height"/> whose middle extent of three is <paramref name="thickness"/>, capped at
    /// <paramref name="maxHeight"/>: the share of its height (faded out on low objects, <see cref="LowFrom"/>), at most <paramref name="maxHeight"/>
    /// and the share of its thickness (KenshiNative <c>knTobBandHeight</c> then <c>knTobThinBandHeight</c>, without their half-unit floor, which
    /// buried bedrolls).
    /// </summary>
    public static float BandHeight(float height, float thickness, float maxHeight = Height)
    {
        float t = Math.Clamp((height - LowFrom) / (LowTo - LowFrom), 0, 1);
        float byHeight = Math.Clamp(HeightShare * height, 0, maxHeight) * t * t * (3 - 2 * t);
        return MathF.Min(byHeight, ThinShare * thickness);
    }

    /// <summary>
    /// The band over an object's flat top (a bedroll, a step, a platform), in world units: a dusting where it lies flush with the ground, none a
    /// little above it.
    /// </summary>
    public const float LieHeight = 0.15f;

    /// <summary>
    /// The ground side's reach as a share of the band's height (KenshiNative <c>KN_TOB_GROUND_SHARE</c>): the ground takes the band's profile over
    /// this share of H out from the object.
    /// </summary>
    public const float GroundShare = 0.5f;

    /// <summary>
    /// How high over the ground the ground side's level rays run, a share of H (KenshiNative <c>KN_TOB_GROUND_LIFT</c>).
    /// </summary>
    public const float GroundLift = 0.1f;

    /// <summary>
    /// The noise's spread of the band's top (KenshiNative's <c>KN_TOB_NOISE_SPREAD</c> is 0.68; wider here, for drifts heaped higher and lower
    /// along a wall) and the softness of its edge as a share of H (<c>KN_TOB_SOFTNESS</c>).
    /// </summary>
    public const float Spread = 0.9f, Softness = 0.3f;

    /// <summary>
    /// The widest the band's lower fade under its top is, world units: capped so larger bands still start fading close enough to the ground to keep
    /// the transition gradual without opening the contact seam.
    /// </summary>
    public const float FadeMax = 3.5f;

    /// <summary>
    /// How far the band's fade on a face runs on over its top (<c>tobFade</c>), a share of H, at most <see cref="FadeOverMax"/> units: paired with
    /// the feathered <c>tobEase</c> tail so sand thins gradually up walls and large desert rock formations without a visible edge or climbing high
    /// up thin posts and stalks.
    /// </summary>
    public const float FadeOverShare = 2.0f, FadeOverMax = 14.0f;

    /// <summary>
    /// How far the drift's shape runs on over the band's top (<c>tobShape</c>), a share of H, at most <see cref="ShapeOverMax"/> units: its normal
    /// turns back to the face's over this (eased with <c>tobEase</c> so the upper coat stays aligned with the face instead of catching sky light in a
    /// rim; **Observed**, Sho Battai's walls at 17:30 in shade).
    /// </summary>
    public const float ShapeOverShare = 1.0f, ShapeOverMax = 6.0f;

    /// <summary>
    /// How far under a face the band reads the ground for each unit of height up it (<c>tobUnder</c>): 1 on an upright face keeps the ground's
    /// scale; a little more keeps it from stretching on one that leans over.
    /// </summary>
    public const float UnderStep = 1.4f;

    /// <summary>
    /// The farthest the ground side reaches from an object: its band's highest top.
    /// </summary>
    public const float GroundReach = GroundShare * Height * (1 + Spread + Softness);

    /// <summary>
    /// <c>tobTop(n, H)</c>, the band's top for a noise value; <c>tobStart(n, H)</c>, where the fade starts above the solid contact;
    /// <c>tobReach(n, H)</c>, the highest its sand reaches on a face with the fade over the top; and <c>tobVisReach(n, H)</c>, the visible cutoff
    /// where <c>tobEase</c> falls below 1/255: part of <see cref="Functions"/>, and apart for the objects' band pass vertex shader
    /// (BuildingLodShaders.BandVertexNative).
    /// </summary>
    public static readonly string ReachFunctions = $$"""
        float tobTop(float n, float H) { return H * (1.0 + {{F(Spread)}} * (2.0 * n - 1.0)) + {{F(Softness)}} * H; }
        float tobStart(float n, float H)
        {
            float top = tobTop(n, H);
            return min(0.3 * top, max(0.0, top - min(2.0 * {{F(Softness)}} * H, {{F(FadeMax)}})));
        }
        // The highest the band's sand reaches on a face for a noise value: its top and the fade over it (tobFade).
        float tobReach(float n, float H) { return tobTop(n, H) + min({{F(FadeOverShare)}} * H, {{F(FadeOverMax)}}); }
        // Where tobFade falls below the 8-bit visibility floor (tobEase(0, 1, 0.87) ~ 0.0022).
        float tobVisReach(float n, float H) { return mix(tobStart(n, H), tobReach(n, H), 0.87); }
        """;

    /// <summary>
    /// The GLSL: <c>TOB_HEIGHT</c> (<see cref="Height"/>), <c>TOB_GROUND_SHARE</c> (<see cref="GroundShare"/>), <c>TOB_LIE_HEIGHT</c>
    /// (<see cref="LieHeight"/>); <c>tobNoise(world, H)</c>, four octaves of world-anchored value noise in [0, 1] (96 and 12 units across the ground,
    /// 4 and 2 in 3D,
    /// contrast 2.4, period 3072 units; the position scaled up for a band under 4 units so its drifts keep their size against it);
    /// <c>tobTop(n, H)</c>, the band's top for a noise value; <c>tobCoord(h, n, H)</c>, the band's coordinate (the height's share of the top);
    /// <c>tobRise(h, n, H)</c>, the terminator's share up the drift; <c>tobUnderShares</c> and <c>tobUnder</c>, where the band reads the ground;
    /// <c>tobSunFace(nFace, nGround, toSun, w)</c>, the sun left to the band on a face it grazes or misses;
    /// <c>groundBandNormals</c>, the band's normals, with the turns they are made of;
    /// <c>tobGroundFootprint</c> and <c>tobGroundWiden</c>, the band's texture footprint filtered as the ground's beside it;
    /// <c>tobReach</c> and <c>tobFade</c>, the band on a face with its long fade over the top (<see cref="FadeOverShare"/>);
    /// <c>tobBand(h, n, H)</c>, its material: whole to 0.6 H (at most <see cref="FadeMax"/>) under the top, gone at it, and 0 again deep under the
    /// ground.
    /// </summary>
    public static readonly string Functions = $$"""

        #define TOB_HEIGHT {{F(Height)}}
        #define TOB_ROCK_HEIGHT {{F(RockHeight)}}
        #define TOB_GROUND_SHARE {{F(GroundShare)}}
        #define TOB_LIE_HEIGHT {{F(LieHeight)}}
        uniform float uGroundBlend;   // 1 while the blend is on (GroundBandShaders.Enabled)

        uint tobHash(ivec3 c)
        {
            uint h = uint(c.x) * 73856093u ^ uint(c.y) * 19349663u ^ uint(c.z) * 83492791u;
            h = (h ^ (h >> 13u)) * 1274126177u;
            h ^= h >> 16u;
            return h;
        }

        float tobValueNoise2(vec2 pw, float cell)
        {
            int n = int(3072.0 / cell + 0.5);
            vec2 q = pw / cell;
            vec2 b = floor(q);
            vec2 f = q - b;
            vec2 u = f * f * (3.0 - 2.0 * f);
            int x0 = int(b.x) % n; if (x0 < 0) x0 += n; int x1 = x0 + 1 < n ? x0 + 1 : 0;
            int z0 = int(b.y) % n; if (z0 < 0) z0 += n; int z1 = z0 + 1 < n ? z0 + 1 : 0;
            const float inv = 1.0 / 65535.0;
            float v00 = float(tobHash(ivec3(x0, 0, z0)) & 65535u) * inv;
            float v10 = float(tobHash(ivec3(x1, 0, z0)) & 65535u) * inv;
            float v01 = float(tobHash(ivec3(x0, 0, z1)) & 65535u) * inv;
            float v11 = float(tobHash(ivec3(x1, 0, z1)) & 65535u) * inv;
            return mix(mix(v00, v10, u.x), mix(v01, v11, u.x), u.y);
        }

        float tobValueNoise3(vec3 pw, float cell)
        {
            int n = int(3072.0 / cell + 0.5);
            vec3 q = pw / cell;
            vec3 b = floor(q);
            vec3 f = q - b;
            vec3 u = f * f * (3.0 - 2.0 * f);
            int x0 = int(b.x) % n; if (x0 < 0) x0 += n; int x1 = x0 + 1 < n ? x0 + 1 : 0;
            int y0 = int(b.y) % n; if (y0 < 0) y0 += n; int y1 = y0 + 1 < n ? y0 + 1 : 0;
            int z0 = int(b.z) % n; if (z0 < 0) z0 += n; int z1 = z0 + 1 < n ? z0 + 1 : 0;
            const float inv = 1.0 / 65535.0;
            float v000 = float(tobHash(ivec3(x0, y0, z0)) & 65535u) * inv;
            float v100 = float(tobHash(ivec3(x1, y0, z0)) & 65535u) * inv;
            float v010 = float(tobHash(ivec3(x0, y1, z0)) & 65535u) * inv;
            float v110 = float(tobHash(ivec3(x1, y1, z0)) & 65535u) * inv;
            float v001 = float(tobHash(ivec3(x0, y0, z1)) & 65535u) * inv;
            float v101 = float(tobHash(ivec3(x1, y0, z1)) & 65535u) * inv;
            float v011 = float(tobHash(ivec3(x0, y1, z1)) & 65535u) * inv;
            float v111 = float(tobHash(ivec3(x1, y1, z1)) & 65535u) * inv;
            return mix(
                mix(mix(v000, v100, u.x), mix(v010, v110, u.x), u.y),
                mix(mix(v001, v101, u.x), mix(v011, v111, u.x), u.y), u.z);
        }

        float tobNoise(vec3 world, float H)
        {
            float scale = max(1.0, floor(4.0 / max(H, 0.01) + 0.5));
            vec3 pw = mod(world, 3072.0) * scale;
            float n = 0.22 * tobValueNoise2(pw.xz, 96.0) + 0.43 * tobValueNoise2(pw.xz, 12.0) + 0.23 * tobValueNoise3(pw, 4.0)
                    + 0.12 * tobValueNoise3(pw, 2.0);
            return clamp(0.5 + (n - 0.5) * 2.4, 0.0, 1.0);
        }

        {{ReachFunctions}}

        float tobCoord(float h, float n, float H) { return clamp(h / max(tobTop(n, H), 1e-6), 0.0, 1.0); }

        // The share of the band a rock's face takes by its normal's height y: all of it, leaning out over the ground too, but for its undersides.
        // Dropped from 15 degrees of lean, a boulder's foot met the ground in a hard line (**Observed**, a red boulder in Shem, 12:00).
        float tobRockShare(float y) { return smoothstep(-0.65, -0.3, y); }

        // How far down to the ground the band's point at height h goes (AtmosphereShaders atmoFilletDrop), less up the drift near the contact but
        // always to within 0.4 of the ground: left higher on a wall or rock's tall band the point hung over the ground's GI cells, found no light in
        // them, and leaked coarse probes (**Observed**, a red boulder in Shem, 12:00, and buildings with ground blend). Matches the slope-following
        // outward step in GiCacheShaders.texelSurface (vertical walls and overhangs drop straight down; flared faces follow their slope out).
        float tobDrop(float h, float n, float H, vec3 nFace, vec3 nGround)
        {
            float side = length(nFace.xz);
            float slopeOut = clamp(nFace.y / max(side, 0.2), 0.0, 1.0);
            float rise = -dot(nGround.xz, nFace.xz) / max(side * nGround.y, 0.05);
            float down = max(max(h, 0.0) * (1.0 - tobCoord(h, n, H)), h - 0.4);
            return down / max(1.0 + rise * slopeOut, 0.6);
        }

        // How far up its drift height h lies for the terminator's turn on a face turned from the sun, 0 at the contact to 1 at the top, so the band
        // at the contact shades as the ground beside it. Turned the whole way up, the band's foot fell dark against the lit ground in front in a
        // line along the contact (**Observed**, Sho Battai's walls at 17:30).
        float tobRise(float h, float n, float H) { float u = tobCoord(h, n, H); return u * u * (3.0 - 2.0 * u); }

        // The share of the ground's sun the band takes on a face of normal nFace (w the band's share of the pixel): all of it on a face the sun
        // reaches half as well as the ground or better, less as the sun comes to lie along the face, none on a face turned from it, and never less
        // than the face's own share. The band shades by the ground's normal: with the sun along a wall it stood lit at the foot of a face near
        // black, and no shadow ray tells, for the sun does reach that face (**Observed**, the Hub's Longhouse from 9:00 to 11:00, the traced sun's
        // debug view). Where the band is thin the pixel is the face's, whose own light is near 0 there.
        // A face leaning out over the ground takes its own share alone: with more, the sand under a boulder's lean glowed pale (**Observed**, Shem).
        float tobSunFace(vec3 nFace, vec3 nGround, vec3 toSun, float w)
        {
            float share = clamp(dot(nFace, toSun) / max(dot(nGround, toSun), 1e-3), 0.0, 1.0);
            float whole = max(share, smoothstep(0.0, 0.5, share));
            return mix(1.0, mix(share, whole, smoothstep(-0.3, 0.0, nFace.y)), smoothstep(0.0, 0.25, w));
        }

        vec3 groundSlerpNormal(vec3 a, vec3 b, float t)
        {
            float c = clamp(dot(a, b), -1.0, 1.0);
            if (c > 0.9995) return normalize(mix(a, b, t));
            if (c < -0.9995) return t < 0.5 ? a : b;
            float theta = acos(c);
            float invSin = 1.0 / max(sin(theta), 1e-5);
            return normalize(a * (sin((1.0 - t) * theta) * invSin) + b * (sin(t * theta) * invSin));
        }

        // How far the band's frame turns from the ground's normal to the face's at the drift's top. On a face turned from the sun: to the sun's
        // terminator. On a sunlit face over a slope the sun only grazes: toward the face, to half of level ground's sun, else the band kept the
        // slope's dark up a bright wall, a black patch, and turned all the way it was a pale rim over the dim ground (**Observed**, two town walls
        // behind slopes at Mongrel, 12:00). Level ground takes none of that turn.
        float groundFilletTurn(vec3 nObjSmooth, vec3 nGroundSmooth, vec3 toSun, bool haveSun)
        {
            if (!haveSun) return 0.0;
            float a = dot(nGroundSmooth, toSun);
            float b = dot(nObjSmooth, toSun);
            if (b > a && b > 0.0) return clamp((0.5 * toSun.y - a) / max(b - a, 0.05), 0.0, 1.0);

            float shade = clamp(-b / 0.35, 0.0, 1.0);
            float c = clamp(dot(nGroundSmooth, nObjSmooth), -1.0, 1.0);
            float angle = acos(c);
            if (!(shade > 0.0) || !(a > 0.0) || angle < 1e-4) return 0.0;
            float turn = atan(a * sin(angle), a * c - b) / angle;
            return shade * clamp(turn, 0.0, 1.0);
        }

        vec3 groundRotateNormalOnto(vec3 v, vec3 fromN, vec3 toN)
        {
            float c = clamp(dot(fromN, toN), -1.0, 1.0);
            if (c > 0.9995) return v;
            vec3 axis = cross(fromN, toN);
            float s2 = dot(axis, axis);
            if (s2 < 1e-8) return v;
            vec3 k = axis * inversesqrt(s2);
            float s = sqrt(max(1.0 - c * c, 0.0));
            return normalize(v * c + cross(k, v) * s + k * (dot(k, v) * (1.0 - c)));
        }

        // The band's normal (KenshiNative knTobBandNormal): the ground's shading normal carried from its smooth frame onto the fillet's frame, the
        // ground's, turned on a face turned from the sun toward the sun's terminator by rise, how far up the drift it is (groundFilletTurn,
        // tobRise); taken from the object's own by sqrt(w), so at the contact (w 1) the band shades exactly as the ground beside it and turns to
        // the face only as the material thins at the top. Turned toward the face up a drift's slope as well, a lit face's band brightened to a
        // light strip along its top (**Observed**, a placed Concrete Wall at 17:30, 10 % over the ground).
        // share is the indirect light's share of the ground (tobIndirectShare) and how far the band has turned from the object's normal. The shading
        // normal nShade becomes the band's; surface is the band's without either texture's bumps, indirect the normal the indirect light takes (the
        // face's and the ground's mixed by share, untouched by the terminator's turn). turn: groundFilletTurn times rise. One function for the three:
        // they share their frame, and worked out apart they cost its arc functions three times.
        void groundBandNormals(inout vec3 nShade, vec3 nObjSmooth, vec3 nGroundSmooth, vec3 nGroundShade, float share, float turn,
            out vec3 surface, out vec3 indirect)
        {
            float fillet = smoothstep(-0.95, -0.80, dot(nGroundSmooth, nObjSmooth));
            vec3 shade = nObjSmooth, ground = nObjSmooth;
            surface = nObjSmooth;
            if (fillet > 0.0)
            {
                vec3 frame = groundSlerpNormal(nGroundSmooth, nObjSmooth, turn);
                shade = groundSlerpNormal(nObjSmooth, groundRotateNormalOnto(nGroundShade, nGroundSmooth, frame), fillet);
                surface = groundSlerpNormal(nObjSmooth, frame, fillet);
                ground = groundSlerpNormal(nObjSmooth, nGroundSmooth, fillet);
            }
            nShade = groundSlerpNormal(nShade, shade, share);
            surface = groundSlerpNormal(nObjSmooth, surface, share);
            indirect = normalize(mix(nObjSmooth, ground, share));
        }

        // How the band reads the ground on a face of normal nObj: the ground runs on under the face, laid up it, so its pattern goes on
        // over the contact as it does on the level. Read out in front of the face it was the ground's mirror image, and stepped along the face's
        // own normal it was warped wherever that turned, the more the higher (**Observed**, a placed Concrete Wall and a rock at Shark). So
        // the steps are along the world's axes (tobUnder) and the normal only weighs the reads (tobUnderShares: x and z the two level ones, y
        // straight down): at the contact all are one point, whatever the weights. The least of the three is taken from each, so two remain.
        vec3 tobUnderShares(vec3 nObj)
        {
            vec3 a = vec3(abs(nObj.x), max(nObj.y, 0.0), abs(nObj.z));
            a *= a;
            a *= a;
            a /= max(a.x + a.y + a.z, 1e-6);
            a = max(a - min(a.x, min(a.y, a.z)) - 0.06, vec3(0.0));
            return a / max(a.x + a.y + a.z, 1e-6);
        }

        // The step over the ground per unit of height for tobUnderShares' read k: UnderStep of them, for a face leaning over its foot (its normal's y
        // under 0) takes its lean back from the step, and one for one the ground was stretched up it in streaks (**Observed**, a rock at Shark).
        // Nor is it fitted to the lean to keep the ground's scale: seen square on beside ground seen grazing, the pattern stood tall and wavy on a
        // plinth leaning back (**Observed**, the statue at World's End).
        vec2 tobUnder(vec3 nObj, int k)
        {
            return k == 0 ? vec2(nObj.x < 0.0 ? 1.0 : -1.0, 0.0) * {{F(UnderStep)}} : k == 2 ? vec2(0.0, nObj.z < 0.0 ? 1.0 : -1.0) * {{F(UnderStep)}} : vec2(0.0);
        }

        // How far a face's normal from the pixel's world derivatives (dx, dy at world point p) can be trusted: the position holds a float's
        // precision, a few millimetres 60 km out, and a step of a pixel close up is about that. Trusted there, the facet's normal was noise and
        // tipped the band's fold out and its share pixel by pixel, in grains round Squin's posts (**Observed**).
        float tobFacetTrust(vec3 p, vec3 dx, vec3 dy)
        {
            float ulp = max(max(abs(p.x), abs(p.y)), abs(p.z)) * 1.19e-7;
            return smoothstep(16.0 * ulp, 32.0 * ulp, min(length(dx), length(dy)));
        }

        // A pixel's footprint d (a world derivative on the face) as the ground beside the band shows it: carried along the view ray onto the
        // ground's plane.
        vec3 tobGroundFootprint(vec3 d, vec3 view, vec3 nGround)
        {
            float den = dot(view, nGround);
            den = den < 0.0 ? min(den, -0.05) : max(den, 0.05);
            return d - view * (dot(d, nGround) / den);
        }

        // The texel span a footprint's level stands for, as the terrain's gradCoord takes it (16x anisotropic: the long axis over up to 16 taps).
        float tobFootprintSpan(vec2 dx, vec2 dy)
        {
            float a = length(dx), b = length(dy), hi = max(a, b), lo = max(min(a, b), 1e-12);
            return hi / min(ceil(hi / lo), 16.0);
        }

        // How much the band's texture footprint (dx, dy) widens to filter as coarsely as the ground beside it (gx, gy: tobGroundFootprint), its shape
        // kept: read on the face seen square on, Squin's pebbled ground showed every grain where the ground beside it, seen grazing, was filtered
        // smooth (**Observed**). Taken whole (the ground's footprint in place of the band's) it smeared the detail into upright streaks.
        float tobGroundWiden(vec2 dx, vec2 dy, vec2 gx, vec2 gy) { return max(1.0, tobFootprintSpan(gx, gy) / max(tobFootprintSpan(dx, dy), 1e-12)); }

        // How far the indirect light's normal turns from the face's to the ground's (normalize(mix), for light linear in the normal) where the
        // band's material share is w: by the albedo each brings, so the lit result runs from the face's to the ground's as the material does.
        // Turned by w (or its root) the face's own lighter albedo took the ground's skylight in the fade, a light band between the face's
        // texture and the sand on a shaded wall (**Observed**, a placed Concrete Wall in its shadow at 17:30).
        float tobIndirectShare(float w, vec3 faceAlbedo, vec3 groundAlbedo)
        {
            const vec3 lum = vec3(0.2126, 0.7152, 0.0722);
            float g = w * dot(groundAlbedo, lum);
            return clamp(g / max(g + (1.0 - w) * dot(faceAlbedo, lum), 1e-5), 0.0, 1.0);
        }


        // Feathered fade-out over [a, b]: smoothstep holds a flat tangent at the solid contact a, and squaring tapers the upper tail gradually so
        // longer transitions thin into the rock or wall without a mid-height veil or visible top edge.
        float tobEase(float a, float b, float x)
        {
            float u = 1.0 - smoothstep(a, b, x);
            return u * u;
        }

        // The band's material on a face: whole at the ground contact, then easing smoothly out to 0 at tobReach.
        float tobFade(float h, float n, float H)
        {
            if (h < -max(2.0, 0.5 * H)) return 0.0;

            return tobEase(tobStart(n, H), tobReach(n, H), h);
        }

        // The drift's shape on a face (its normal, the fillet's treatment): whole at the contact, easing out ShapeOver over the top.
        float tobShape(float h, float n, float H)
        {
            if (h < -max(2.0, 0.5 * H)) return 0.0;

            float top = tobTop(n, H);
            return tobEase(tobStart(n, H), top + min({{F(ShapeOverShare)}} * H, {{F(ShapeOverMax)}}), h);
        }

        float tobBand(float h, float n, float H)
        {
            if (h < -max(2.0, 0.5 * H)) return 0.0;

            float top = max(tobTop(n, H), 1e-6);
            return 1.0 - smoothstep((top - min(2.0 * {{F(Softness)}} * H, {{F(FadeMax)}})) / top, 1.0, tobCoord(h, n, H));
        }

        """;

    /// <summary>
    /// <paramref name="v"/> as a GLSL float literal.
    /// </summary>
    public static string F(float v) => v.ToString("0.0#####", CultureInfo.InvariantCulture);
}
