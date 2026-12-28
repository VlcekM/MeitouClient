using Meitou.Game.Rendering.Sky;
using System.Globalization;
using Meitou.Data.World;

namespace Meitou.Game.Rendering.Gi;

/// <summary>
/// The indirect specular's reflections (docs/render-gi.md "Reflections"): <see cref="March"/> walks the reflected ray over the scene depth at the
/// GI resolve's size, <see cref="GiShaders.Reflect"/> traces what it missed where the device can, <see cref="Shade"/> turns the two into what
/// replaces the sky's reflection, and <see cref="Apply"/> upsamples that, Fresnel weighted, over the scene. Surfaces come from the GI surface target
/// (bits 10-15: the gloss, <c>kenshiLight</c>).
/// </summary>
static class SsrShaders
{
    /// <summary>
    /// World units a marched ray goes.
    /// </summary>
    public const float MarchRange = 3000;

    /// <summary>
    /// Steps along the marched ray.
    /// </summary>
    public const int MarchSteps = 40;

    /// <summary>
    /// The halvings that refine a marched hit.
    /// </summary>
    public const int MarchRefine = 5;

    /// <summary>
    /// World units a marched ray may be behind the depth and still hit it, at least.
    /// </summary>
    public const float MarchThickness = 6;

    /// <summary>
    /// What the march and the traced rays share: the same pixel, gloss, normal and direction for one block of the render size. A const:
    /// <see cref="GiShaders.Reflect"/> includes it while <see cref="AtmosphereShaders.Functions"/>, which <see cref="Shade"/> includes, may be
    /// initialising. The reflections start at a gloss of 0.25 and replace the sky from 0.45, what a wet surface reaches (<c>makeWet</c> pulls it
    /// towards 0.5).
    /// </summary>
    public const string Common = GiResolveShaders.StoredGloss + """

        // The first pixel of a block whose surface stored a gloss (GiResolveShaders.Resolve picks in the same order), x -1: none.
        ivec2 ssrPick(ivec2 base, int div, ivec2 size, out uvec4 surface)
        {
            for (int k = 0; k < 4; k++)
            {
                ivec2 q = min(base + ivec2(k & 1, k >> 1) * (div - 1), size - 1);
                surface = texelFetch(uAlbedo, q, 0);
                if (((surface.w >> 10) & 63u) != 0u) return q;
            }
            surface = uvec4(0u);
            return ivec2(-1);
        }
        // A hit's alpha: 0 none, else its sign says a ray proved the rest open, and its magnitude - 1 holds the share (8 levels) and the distance (64 levels).
        float ssrPackHit(float share, float t, bool open)
        {
            float e = round(clamp(share, 0.0, 1.0) * 7.0) + 8.0 * round(sqrt(clamp(t / 4000.0, 0.0, 1.0)) * 63.0);
            return (open ? -1.0 : 1.0) * (1.0 + e);
        }
        float ssrHitShare(float a) { return a == 0.0 ? 0.0 : mod(abs(a) - 1.0, 8.0) / 7.0; }
        float ssrHitDistance(float a) { if (a == 0.0) return 0.0; float q = floor((abs(a) - 1.0) / 8.0) / 63.0; return q * q * 4000.0; }
        // How much of the sky's reflection the traced light replaces (the rest keeps the sky, occluded).
        float ssrWeight(float gloss) { return smoothstep(0.25, 0.45, gloss); }
        vec3 ssrNormal(uvec4 surface)
        {
            vec2 p = vec2(surface.xy) / 65535.0 * 2.0 - 1.0;
            vec3 d = vec3(p.x, 1.0 - abs(p.x) - abs(p.y), p.y);
            if (d.y < 0.0) d.xz = (1.0 - abs(d.zx)) * vec2(d.x >= 0.0 ? 1.0 : -1.0, d.z >= 0.0 ? 1.0 : -1.0);
            return normalize(d);
        }
        // The reflected ray: the lobe's dominant direction, as kenshiLight reads the sky's reflection (towards the normal as the surface roughens). The same every frame:
        // a lobe sampled anew each frame leaves the upscaler noise it cannot average away.
        vec3 ssrDirection(vec3 n, vec3 v, float gloss)
        {
            float rough = 1.0 - gloss * 0.99;
            vec3 r = normalize(mix(n, reflect(-v, n), gloss * (sqrt(gloss) + rough)));
            return dot(r, n) > 0.0 ? r : reflect(-v, n);
        }
        // The real face at p out of its neighbours' positions (left, right, down, up: the nearer of each pair, so an edge beside it is not crossed),
        // towards the eye.
        vec3 ssrFace(vec3 p, vec3 l, vec3 r, vec3 d, vec3 u, vec3 v)
        {
            vec3 x = dot(r - p, r - p) < dot(p - l, p - l) ? r - p : p - l, y = dot(u - p, u - p) < dot(p - d, p - d) ? u - p : p - d;
            vec3 face = cross(x, y);
            float size = dot(face, face);
            if (size <= 0.0) return v;
            face *= inversesqrt(size);
            return dot(face, v) < 0.0 ? -face : face;
        }
        bool ssrFillet(uvec4 surface) { return (surface.w & 2147483648u) != 0u; }
        // A fillet (atmoFillet) shades a wall's foot with the ground's normal, and off that the ray goes into the wall: it bounces off the real face.
        // Left as it was it lit the band by what lies behind the wall, dark blots and glints along a wet wall's foot (**Observed**, a Concrete Wall
        // set across a swamp's shore).
        vec3 ssrOutward(vec3 r, vec3 face) { return r - 2.0 * min(dot(r, face), 0.0) * face; }

        """;

    /// <summary>
    /// One texel per block: the scene colour where the reflected ray meets the scene depth (rgb) and how far to trust it (a: the fade towards the
    /// screen's edges and the march's end; 0 no hit). The ray is walked in screen space with its inverse depth linear, then its crossing refined by
    /// halving.
    /// </summary>
    public static readonly string March = "#version 330 core\n" + GiResolveShaders.Reconstruct + "uniform usampler2D uAlbedo;\n" + Common
        + $$"""
        in vec2 vUv;
        out vec4 fragColour;
        uniform sampler2D uScene;
        uniform float uDiv;

        // Where the ray's screen position leaves -1..1, as a share of the segment s0..s1.
        float ssrScreenEnd(vec2 s0, vec2 s1)
        {
            vec2 d = s1 - s0;
            vec2 reach = mix((vec2(-1.0) - s0) / min(d, vec2(-1e-6)), (vec2(1.0) - s0) / max(d, vec2(1e-6)), step(vec2(0.0), d));
            return clamp(min(reach.x, reach.y), 0.0, 1.0);
        }
        ivec2 ssrPixel(vec2 s) { return ivec2((s * 0.5 + 0.5) * uFullSize); }
        // A reflected ray cannot reach a surface from behind it (the depth then shows some other surface in front).
        bool ssrBehind(ivec2 q, vec3 r)
        {
            uvec4 hit = texelFetch(uAlbedo, q, 0);
            return ((hit.w >> 10) & 63u) != 0u && dot(ssrNormal(hit), r) > 0.2;
        }
        float ssrFade(vec2 uv, float travelled)
        {
            vec2 edge = min(uv, 1.0 - uv);
            // The first units are left to the rays: a normal-mapped ray that dips under its own surface hits that surface there.
            float along = smoothstep(4.0, 12.0, travelled) * (1.0 - smoothstep(0.75, 1.0, travelled / {{F(MarchRange)}}));
            return smoothstep(0.0, 0.06, min(edge.x, edge.y)) * along;
        }
        // From world point p along r; returns the trust in the hit (0: none) and its uv.
        float ssrMarch(vec3 p, vec3 r, out vec2 uv, out float hitDistance)
        {
            uv = vec2(0.0);
            hitDistance = 0.0;
            mat3 toView = inverse(mat3(uRight * uTan.x, uUp * uTan.y, -uBack));
            vec3 a = toView * (p - uGiEye), d = toView * r;
            float nearest = uNearPlanes.x * 1.5, len = {{F(MarchRange)}};
            if (d.z < 0.0) len = min(len, (a.z - nearest) / -d.z);
            if (len <= 1.0) return 0.0;
            vec3 b = a + d * len;
            vec2 s0 = a.xy / a.z, s1 = b.xy / b.z;
            float k0 = 1.0 / a.z, k1 = 1.0 / b.z, end = ssrScreenEnd(s0, s1), before = 0.0;
            for (int i = 0; i < {{MarchSteps}}; i++)
            {
                float x = (float(i) + 0.5) / {{F(MarchSteps)}}, t = end * x * x;
                float rayZ = 1.0 / mix(k0, k1, t), sceneZ = depthAt(ssrPixel(mix(s0, s1, t)));
                float gap = rayZ - sceneZ, stepZ = abs(rayZ - 1.0 / mix(k0, k1, before));
                if (sceneZ <= 0.0 || gap <= 0.0 || gap > max({{F(MarchThickness)}}, stepZ * 1.5)) { before = t; continue; }
                float lo = before, hi = t;
                for (int j = 0; j < {{MarchRefine}}; j++)
                {
                    float mid = (lo + hi) * 0.5, z = depthAt(ssrPixel(mix(s0, s1, mid)));
                    if (z > 0.0 && 1.0 / mix(k0, k1, mid) > z) hi = mid; else lo = mid;
                }
                ivec2 q = ssrPixel(mix(s0, s1, hi));
                if (ssrBehind(q, r)) return 0.0;
                uv = (vec2(q) + 0.5) / uFullSize;
                hitDistance = length(positionAt(q, depthAt(q)) - p);
                return ssrFade(uv, hitDistance);
            }
            return 0.0;
        }

        vec3 ssrPositionBeside(ivec2 px, ivec2 step)
        {
            ivec2 q = clamp(px + step, ivec2(0), ivec2(uFullSize) - 1);
            return positionAt(q, depthAt(q));
        }

        void main()
        {
            fragColour = vec4(0.0);
            uvec4 surface;
            ivec2 px = ssrPick(ivec2(floor(gl_FragCoord.xy)) * int(uDiv), int(uDiv), ivec2(uFullSize), surface);
            if (px.x < 0) return;
            float gloss = storedGloss(surface);
            float z = ssrWeight(gloss) > 0.0 ? depthAt(px) : 0.0;
            if (z <= 0.0) return;
            vec3 n = ssrNormal(surface), p = positionAt(px, z), v = normalize(uGiEye - p);
            vec3 r = ssrDirection(n, v, gloss), off = n;
            if (ssrFillet(surface))
            {
                off = ssrFace(p, ssrPositionBeside(px, ivec2(-1, 0)), ssrPositionBeside(px, ivec2(1, 0)), ssrPositionBeside(px, ivec2(0, -1)),
                    ssrPositionBeside(px, ivec2(0, 1)), v);
                r = ssrOutward(r, off);
            }
            vec2 uv;
            float hitDistance;
            float trust = ssrMarch(p + off * (1.0 + z * 0.001), r, uv, hitDistance);
            if (trust > 0.0) fragColour = vec4(texture(uScene, uv).rgb, ssrPackHit(trust, hitDistance, false));
        }
        """;

    /// <summary>
    /// One texel per block of what the sky's reflection on this surface becomes, in two parts in one pass (a target each), hazed as the fragment
    /// was and per unit of the environment BRDF: location 0 the light the rays found in place of the sky; 1 the share of the sky's reflection that
    /// stays, less one (what <see cref="Apply"/> takes of the reflection the lit fragment put there). Apart, because the sky's reflection is each
    /// pixel's own: on a bumped glossy surface it changes from pixel to pixel, and one texel's difference from the sky left the rest as speckles, the
    /// brightest things in a dark room. Out: rgb the part, a the signed view depth as <see cref="GiResolveShaders.Resolve"/>'s. Every surface goes
    /// through here: below the gloss threshold the kept share is the specular occlusion alone, the same ratio the lit fragment takes without the
    /// resolve, recovered from the resolve's texel of this block. <c>uHit</c>'s alpha is <c>ssrPackHit</c>'s. A rough surface mirrors a cone: the
    /// hits round this texel on the same surface are averaged over the disc the cone covers at their distance.
    /// </summary>
    public static readonly string Shade = "#version 330 core\n" + AtmosphereShaders.Functions + GiResolveShaders.Reconstruct
        + "uniform usampler2D uAlbedo;\n" + Common + $$"""
        in vec2 vUv;
        layout(location = 0) out vec4 fragColour;
        layout(location = 1) out vec4 fragSky;
        uniform sampler2D uHit, uGiLow, uGiLowSky;
        uniform float uDiv, uHasGi;

        // The probes' light against the sky's at this texel: GiResolveShaders.Resolve stored probes x share x haze and -share x haze, so their sum with the
        // sky is (probes - sky) x share, and 1 + its luminance over the sky's is kenshiLight's mix(1, probes / sky, share), the clamp included.
        float ssrOcclusion(ivec2 cell, vec3 n, vec3 transmittance, vec3 ambient)
        {
            if (uHasGi < 0.5) return 1.0;
            vec3 sky = atmoIrradiance(n) * {{F(1 - KenshiLighting.DielectricSpecular)}} * ambient * uAtmoLight.w;
            vec3 change = (texelFetch(uGiLow, cell, 0).rgb + texelFetch(uGiLowSky, cell, 0).rgb * sky) / max(transmittance, vec3(1e-3));
            const vec3 lum = vec3(0.2126, 0.7152, 0.0722);
            return clamp(1.0 + dot(change, lum) / max(dot(sky, lum), 1e-4), 0.0, 1.0);
        }

        // A hit as the light found (rgb) and the share of the sky's reflection kept beside it (a): all of the rest where a ray proved it open, else
        // the occluded share.
        vec4 ssrResolved(vec4 hit, float occlusion)
        {
            float share = ssrHitShare(hit.a);
            return vec4(hit.rgb * share, (hit.a < 0.0 ? 1.0 : occlusion) * (1.0 - share));
        }
        // The texels of this block's surface within r cells, on a fixed spiral, so the picture is the same every frame.
        vec4 ssrCone(ivec2 cell, vec3 p, vec3 n, float z, float gloss, float occlusion)
        {
            float rough = 1.0 - gloss * 0.99;
            float cellsPerUnit = uFullSize.y / (2.0 * z * uTan.y * uDiv), cone = rough * rough * 0.5;
            ivec2 limit = ivec2(uFullSize / uDiv) - 1;
            const float golden = 2.39996323;
            float seek = min(30.0 * cone * cellsPerUnit, 16.0), total = 0.0, found = 0.0;
            for (int i = 0; i < 16; i++)
            {
                float a = float(i) * golden, d = sqrt((float(i) + 0.5) / 16.0) * seek;
                float packed = texelFetch(uHit, clamp(cell + ivec2(round(vec2(cos(a), sin(a)) * d)), ivec2(0), limit), 0).a;
                if (ssrHitShare(packed) > 0.0) { total += ssrHitDistance(packed); found += 1.0; }
            }
            vec4 sum = ssrResolved(texelFetch(uHit, cell, 0), occlusion);
            float radius = found > 0.0 ? min(total / found * cone * cellsPerUnit, 16.0) : 0.0, weight = 1.0;
            if (radius < 0.5) return sum;
            for (int i = 0; i < 32; i++)
            {
                float a = float(i) * golden, f = sqrt((float(i) + 0.5) / 32.0);
                ivec2 c = clamp(cell + ivec2(round(vec2(cos(a), sin(a)) * f * radius)), ivec2(0), limit);
                uvec4 other;
                ivec2 q = ssrPick(c * int(uDiv), int(uDiv), ivec2(uFullSize), other);
                float qz = q.x < 0 ? 0.0 : depthAt(q);
                if (qz <= 0.0 || abs(dot(n, positionAt(q, qz) - p)) > max(1.5, z * 0.01)) continue;
                float w = 1.0 - 0.75 * f * f;
                sum += ssrResolved(texelFetch(uHit, c, 0), occlusion) * w;
                weight += w;
            }
            return sum / weight;
        }

        void main()
        {
            ivec2 cell = ivec2(floor(gl_FragCoord.xy));
            uvec4 surface;
            ivec2 px = ssrPick(cell * int(uDiv), int(uDiv), ivec2(uFullSize), surface);
            float z = px.x < 0 ? 0.0 : depthAt(px);
            if (z <= 0.0)
            {
                fragColour = vec4(0.0);
                fragSky = vec4(0.0);
                return;
            }
            vec3 n = ssrNormal(surface), p = positionAt(px, z), v = normalize(uGiEye - p);
            float gloss = storedGloss(surface);
            vec3 ambient = atmoAmbientMapAt(p).rgb;
            vec3 transmittance = atmoTransmittance(uGiEye, p);
            float occlusion = ssrOcclusion(cell, n, transmittance, ambient);
            vec4 seen = vec4(0.0, 0.0, 0.0, occlusion);
            // Rough metals (below ssrWeight's gloss ramp) have little or no diffuse albedo and rely on hemisphere indirect reflection;
            // without GI irradiance here, rough iron/steel indoors or at night falls back to a dark sky cubemap and turns black.
            if (uHasGi > 0.5 && (surface.w & 268435456u) != 0u)
            {
                vec3 invT = 1.0 / max(transmittance, vec3(1e-3));
                vec3 giBounce = max(texelFetch(uGiLow, cell, 0).rgb * invT, vec3(0.0)) / {{F(1 - KenshiLighting.DielectricSpecular)}};
                float skyKept = clamp(1.0 + dot(texelFetch(uGiLowSky, cell, 0).rgb * invT, vec3(0.2126, 0.7152, 0.0722)), 0.0, 1.0);
                seen = vec4(giBounce, occlusion * skyKept);
            }
            if (ssrWeight(gloss) > 0.0) seen = mix(seen, ssrCone(cell, p, n, z, gloss, occlusion), ssrWeight(gloss));
            float signedZ = (surface.w & 512u) != 0u ? -z : z;
            fragColour = vec4(seen.rgb * transmittance, signedZ);
            fragSky = vec4((seen.a - 1.0) * transmittance, signedZ);
        }
        """;

    /// <summary>
    /// The two low targets over the scene (blend one, one; red, green and blue), upsampled by depth: the light found, plus this pixel's own
    /// reflection of the sky (as <c>kenshiLight</c> read it: its normal, its gloss) times the kept share less one, all times this pixel's
    /// environment BRDF with its own specular colour (<c>storedSpecular</c>: a metal's is many times a dielectric's 0.04).
    /// </summary>
    public static readonly string Apply = "#version 330 core\n#define ATMO_PUDDLE_FOG\n" + AtmosphereShaders.Functions + FogVolumeShaders.Functions
        + GiResolveShaders.Reconstruct + "uniform usampler2D uAlbedo;\n" + Common + $$"""

        in vec2 vUv;
        out vec4 fragColour;
        uniform sampler2D uLow, uLowSky;
        uniform vec2 uLowSize;
        uniform float uDiv;

        // A puddle's water (kenshiLight's bit 29 on a surface that is no lamp receiver, bit 19).
        bool ssrPuddle(uvec4 surface) { return (surface.w & 537395200u) == 536870912u; }
        // The sky's reflection as kenshiLight reads it, before the BRDF (a puddle's: the dome's sky, atmoSkyReflection).
        vec3 ssrSky(vec3 p, vec3 n, vec3 v, float gloss, vec3 ambient, bool puddle)
        {
            if (uAtmoMaps.y < 0.5) return vec3(0.0);
            float rough = 1.0 - gloss * 0.99;
            vec3 dominant = mix(n, reflect(-v, n), gloss * (sqrt(gloss) + rough));
            return atmoSkyReflection(dominant, gloss, ambient, uAtmoLight.w, puddle, p);
        }

        void main()
        {
            ivec2 px = ivec2(floor(gl_FragCoord.xy));
            uvec4 surface = texelFetch(uAlbedo, px, 0);
            if (((surface.w >> 10) & 63u) == 0u) discard;
            float z = depthAt(px);
            if (z <= 0.0) discard;

        {{GiResolveShaders.UpsamplePair}}

            vec3 n = ssrNormal(surface), p = positionAt(px, z), v = normalize(uGiEye - p);
            float gloss = storedGloss(surface);
            vec3 sky = ssrSky(p, n, v, gloss, atmoAmbientMapAt(p).rgb, ssrPuddle(surface));
            fragColour = vec4(kenshiEnvBrdf(gloss, clamp(dot(v, n), 0.0, 1.0), storedSpecular(surface)) * (add + sky * kept), 0.0);
        }
        """;

    /// <summary>
    /// A float as a GLSL literal: invariant culture, at least one decimal, at most nine.
    /// </summary>
    static string F(float v) => v.ToString("0.0########", CultureInfo.InvariantCulture);
}
