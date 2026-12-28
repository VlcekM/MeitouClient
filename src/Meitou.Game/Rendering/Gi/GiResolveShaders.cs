using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Meitou.Data.World;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Sky;

namespace Meitou.Game.Rendering.Gi;

/// <summary>
/// Per-pass uniform block for <see cref="GiResolveShaders.Denoise"/> (precomputed camera ray basis and à-trous step).
/// </summary>
[StructLayout(LayoutKind.Sequential)]
readonly struct GiDenoiseParams
{
    /// <summary>
    /// Camera ray direction at pixel (0, 0) in <c>xyz</c> and low-target divisor in <c>w</c>.
    /// </summary>
    public readonly Vector4 Ray0;

    /// <summary>
    /// Camera ray step per +X full-resolution pixel in <c>xyz</c> and signed à-trous stride in <c>w</c> (positive: <c>+</c>, negative: <c>x</c>).
    /// </summary>
    public readonly Vector4 RayDX;

    /// <summary>
    /// Camera ray step per +Y full-resolution pixel in <c>xyz</c>.
    /// </summary>
    public readonly Vector4 RayDY;

    /// <summary>
    /// Low-target dimensions in <c>xy</c> and full render dimensions in <c>zw</c>.
    /// </summary>
    public readonly Vector4 Sizes;

    /// <summary>
    /// Creates a parameter block for <see cref="GiResolveShaders.Denoise"/>.
    /// </summary>
    GiDenoiseParams(Vector4 ray0, Vector4 rayDX, Vector4 rayDY, Vector4 sizes) =>
        (Ray0, RayDX, RayDY, Sizes) = (ray0, rayDX, rayDY, sizes);

    /// <summary>
    /// Builds the precomputed ray basis for the given camera axes, tangents, sizes and stride (<paramref name="flipY"/> true for top-down Metal).
    /// </summary>
    public static GiDenoiseParams For(Vector3 right, Vector3 up, Vector3 back, Vector2 tan, int fullW, int fullH, int lowW, int lowH, int divisor,
        float step, bool flipY = false)
    {
        float ndcX0 = 1f / fullW - 1f, ndcXStep = 2f / fullW;
        float ndcY0 = flipY ? 1f - 1f / fullH : 1f / fullH - 1f;
        float ndcYStep = flipY ? -2f / fullH : 2f / fullH;
        Vector3 ray0 = right * (ndcX0 * tan.X) + up * (ndcY0 * tan.Y) - back;
        Vector3 rayDX = right * (ndcXStep * tan.X);
        Vector3 rayDY = up * (ndcYStep * tan.Y);
        return new GiDenoiseParams(new Vector4(ray0, divisor), new Vector4(rayDX, step), new Vector4(rayDY, 0f),
            new Vector4(lowW, lowH, fullW, fullH));
    }
}

/// <summary>
/// The GI resolve (docs/render-gi.md "Resolve"): the probes read once per pixel of a lower-resolution target after the scene instead of in every
/// lit fragment. The lit fragments write their albedo to a second colour target (<see cref="WithAlbedo"/>); <see cref="Resolve"/> reconstructs
/// each low texel's position and normal from the depth and stores what swapping the sky's ambient for the probes' adds per unit of albedo, hazed;
/// <see cref="Apply"/> upsamples that by depth and adds it, times the albedo, to the scene.
/// </summary>
static partial class GiResolveShaders
{
    /// <summary>
    /// <paramref name="v"/> as a GLSL float literal (invariant culture, always with a decimal point).
    /// </summary>
    static string F(float v) => v.ToString("0.0########", CultureInfo.InvariantCulture);

    /// <summary>
    /// A shader's <c>void main()</c>.
    /// </summary>
    [GeneratedRegex(@"void\s+main\s*\(\s*\)")]
    private static partial Regex MainRegex();

    /// <summary>
    /// A shader's <c>out vec4 fragColour;</c> declaration without a layout qualifier.
    /// </summary>
    [GeneratedRegex(@"(?<!\)\s*)\bout\s+vec4\s+fragColour\s*;")]
    private static partial Regex ColourOutRegex();

    /// <summary>
    /// The reader of the three luminances <see cref="WithAlbedo"/> packs into the sun term's alpha.
    /// </summary>
    internal const string TermLuminances = """
        // The three luminances a lit fragment packed into the sun term's alpha (WithAlbedo): x the lamps' diffuse light it took, y their specular, z what it
        // took of the sky beside its diffuse light.
        vec3 giTermLuminances(float packed)
        {
            // The number is one more than the three fields (0: nothing written); its sign is the specular's eighth bit.
            float whole = max(abs(packed) - 1.0, 0.0), high = floor(whole / 16384.0), rest = whole - high * 16384.0, middle = floor(rest / 128.0);
            return (exp2(vec3(high / 1022.0, (middle + (packed < 0.0 ? 128.0 : 0.0)) / 255.0, (rest - middle * 128.0) / 127.0) * 12.0) - 1.0) / 256.0;
        }

        """;

    /// <summary>
    /// The readers of the gloss and specular colour a lit fragment stored in its surface (<c>giAlbedoOut</c>, AtmosphereShaders' <c>kenshiLight</c>).
    /// </summary>
    internal const string StoredGloss = """
        // The stored gloss, below 0 where none is.
        float storedGloss(uvec4 surface) { return (float((surface.w >> 10) & 63u) - 1.0) / 62.0; }
        // The surface's specular colour: a dielectric's unless the lit fragment stored a metal's (bit 28).
        vec3 storedSpecular(uvec4 surface)
        {
            if ((surface.w & 268435456u) == 0u) return vec3(0.04);   // KenshiLighting.DielectricSpecular
            vec3 s = vec3(float((surface.z >> 16) & 255u), float(surface.z >> 24), float((surface.w >> 20) & 255u)) / 255.0;
            return s * s;
        }

        """;

    /// <summary>
    /// <paramref name="fragment"/> (a final, native-ported fragment shader) with the albedo output at location 1: its <c>main</c> renamed and a new
    /// one that calls it and then writes <c>giAlbedoOut</c> (set by <c>kenshiLight</c>), so early returns and discards keep working.
    /// <paramref name="inShader"/>: the program keeps reading the probes itself (foliage, grass, characters, impostors) and writes 0;
    /// <paramref name="none"/>: a fragment without <c>kenshiLight</c> (the water) that only clears the target where it draws. Location 2 is the
    /// traced sun's term (<c>tracedSunOut</c>, docs/render-shadows.md "Traced sun"), written the same way; it goes nowhere without that attachment.
    /// Location 3 (not with <paramref name="none"/>) is linear lighting's lamps (<c>lampLightOut</c>, <see cref="Post.LinearLightPass"/>), the same.
    /// </summary>
    public static string WithAlbedo(string fragment, bool inShader = false, bool none = false)
    {
        if (!MainRegex().IsMatch(fragment))
            throw new InvalidOperationException("WithAlbedo: the fragment shader has no main()");
        string body = LeanLighting.DefineProbes(MainRegex().Replace(fragment, "void giLitMain()", 1));

        // With two outputs every one needs its location: the colour's is 0.
        body = ColourOutRegex().Replace(body, "layout(location = 0) out vec4 fragColour;", 1);
        if (inShader) body = GiShaders.Relocating(AfterVersion(body, "#define GI_IN_SHADER\n"));
        if (!none) body = AfterVersion(body, "#define LAMPS_APART\n");
        return body + $$"""

            layout(location = 1) out uvec4 oGiAlbedo;
            layout(location = 2) out vec4 oTracedSun;
            {{(none ? "" : "layout(location = 3) out vec4 oLampLight;")}}
            // A level (0 to 16) as a whole number below levels, logarithmic. The term's alpha holds three in its 24 exact bits and its sign: the lamps' diffuse
            // light the fragment took (1023 levels, steps of 0.8 %), their specular (8 bits, the eighth the sign) and what it took of the sky beside its diffuse
            // light (7 bits); TermLuminances reads them back. The specular is rounded up: read back below what the fragment took, a blocked lamp's highlight
            // left a rest that showed green on a face in the lamp's shadow.
            float giPackLuminance(float x, float levels) { return floor(clamp(log2(1.0 + max(x, 0.0) * 256.0) / 12.0, 0.0, 1.0) * (levels - 1.0) + 0.5); }
            float giPackTerm(float diffuse, float specular, float gloss)
            {
                if (diffuse <= 0.0 && specular <= 0.0) return gloss <= 0.0 ? 1.0 : giPackLuminance(gloss, 128.0) + 1.0;
                float s = min(ceil(clamp(log2(1.0 + max(specular, 0.0) * 256.0) / 12.0, 0.0, 1.0) * 255.0 - 1e-3), 255.0), top = floor(s / 128.0);
                float whole = giPackLuminance(diffuse, 1023.0) * 16384.0 + (s - top * 128.0) * 128.0 + giPackLuminance(gloss, 128.0) + 1.0;
                return top > 0.5 ? -whole : whole;
            }
            void main() { giLitMain(); oGiAlbedo = {{(none ? "uvec4(0u)" : "giAlbedoOut")}}; oTracedSun = {{(none ? "vec4(0.0)" : "vec4(tracedSunOut, giPackTerm(lampDiffuseOut, lampSpecularOut, ambientGlossOut))")}};{{(none ? "" : " oLampLight = vec4(lampLightOut, 0.0);")}} }

            """;
    }

    /// <summary>
    /// <paramref name="body"/> with <paramref name="line"/> after its <c>#version</c> line.
    /// </summary>
    static string AfterVersion(string body, string line)
    {
        int end = body.IndexOf('\n');
        if (end < 0 || !body.StartsWith("#version", StringComparison.Ordinal))
            throw new InvalidOperationException("WithAlbedo: no #version line");
        return body[..(end + 1)] + line + body[(end + 1)..];
    }

    /// <summary>
    /// The scene's position from the scene depth, shared by both passes.
    /// </summary>
    internal const string Reconstruct = ReconstructUniforms + ReconstructFunctions;

    /// <summary>
    /// The uniforms <see cref="ReconstructFunctions"/> reads: the scene depth, its planes, the camera and the render size.
    /// </summary>
    const string ReconstructUniforms = """
        uniform sampler2D uNearDepth;
        uniform vec2 uNearPlanes;               // near, far of the scene depth
        uniform vec2 uTan;                      // tan(fov/2) * aspect, tan(fov/2)
        uniform vec3 uRight, uUp, uBack;        // the camera's axes in the world
        uniform vec3 uGiEye;
        uniform vec2 uFullSize;                 // the render size
        """;

    /// <summary>
    /// What <see cref="Reconstruct"/> computes, for a shader that declares those names itself (the lamp shadow trace).
    /// </summary>
    internal const string ReconstructFunctions = DepthConvention.Glsl + """

        // The depth along the view axis at a pixel of the render size (0: the sky).
        float depthAt(ivec2 px)
        {
            px = clamp(px, ivec2(0), ivec2(uFullSize) - 1);
            float d = texelFetch(uNearDepth, px, 0).r;
            return depthIsSky(d) ? 0.0 : depthViewZ(d, uNearPlanes);
        }
        vec3 positionAt(ivec2 px, float z)
        {
            vec2 ndc = (vec2(px) + 0.5) / uFullSize * 2.0 - 1.0;
            return uGiEye + (uRight * ndc.x * uTan.x + uUp * ndc.y * uTan.y - uBack) * z;
        }

        """;

    /// <summary>
    /// One texel of the low target per <c>uDiv</c> × <c>uDiv</c> block: the first pixel of the block that takes the probes (its surface flag set),
    /// its position from the depth, its shading normal as the lit fragment wrote it, the probes' irradiance there. Two parts in one pass (a target
    /// each), both times the haze's transmittance: location 0 the probes' light × the GI share × the strength; location 1 minus that share: how much
    /// of the sky's ambient <see cref="Apply"/> takes back, of each pixel's own (the sky's ambient follows the pixel's normal: one texel's taken from
    /// every pixel of a bumped wall left the difference as speckles in the sky's colour, bright in a dark room). Out: rgb the part, a = signed
    /// view depth (negative: interior, positive: exterior, 0: nothing in the block takes the probes).
    /// </summary>
    public static readonly string Resolve = "#version 330 core\n" + AtmosphereShaders.Functions + Reconstruct + $$"""
        in vec2 vUv;
        layout(location = 0) out vec4 fragColour;
        layout(location = 1) out vec4 fragSky;
        layout(location = 2) out vec4 fragNormal;
        uniform usampler2D uAlbedo;
        uniform float uDiv;

        void main()
        {
            ivec2 base = ivec2(floor(gl_FragCoord.xy)) * int(uDiv);
            ivec2 px = ivec2(-1);
            int pickedK = 0;
            uvec4 surface = uvec4(0u);
            for (int k = 0; k < 4 && px.x < 0; k++)
            {
                ivec2 q = min(base + ivec2(k & 1, k >> 1) * (int(uDiv) - 1), ivec2(uFullSize) - 1);
                uvec4 s = texelFetch(uAlbedo, q, 0);
                if ((s.w & 256u) != 0u) { px = q; pickedK = k; surface = s; }
            }
            float z = px.x < 0 ? 0.0 : depthAt(px);
            if (z <= 0.0)
            {
                fragColour = vec4(0.0);
                fragSky = vec4(0.0);
                fragNormal = vec4(0.5, 0.5, 0.5, 0.0);
                return;
            }
            vec3 p = positionAt(px, z);
            vec3 n = giOctDir(vec2(surface.xy) / 65535.0 * 2.0 - 1.0);
            vec3 toEye = uGiEye - p;
            float eyeLen = length(toEye);
            vec3 v = eyeLen > 1e-5 ? toEye / eyeLen : n;
            bool interior = (surface.w & 512u) != 0u;
            float cacheTrust = 0.0;
            vec4 gi = giIrradiance(p, n, v, interior);
            float share = giWeight(gi.a, interior);
            // A viewed building's face lit as the street (surface bit 30) takes the probes by their trust (giTrust): next to the cut-away room its probes
            // stand in the walls and the hidden storey, and its plinth read their dark, black with a speckled edge (Observed, save lamp, the Storm
            // House's base); the sky's ambient takes the rest. Where the radiance cache covers the texel (its rays pass hidden walls), keep full share.
            if (!interior && (surface.w & 1073741824u) != 0u) share *= mix(giTrust(), 1.0, cacheTrust);
            if (interior)
            {
                vec3 sky = atmoIrradiance(n) * {{F(1 - KenshiLighting.DielectricSpecular)}} * atmoAmbientMapAt(p).rgb * uAtmoLight.w;
                gi.rgb = giSurfaceIrradiance(gi.rgb, sky, true);
            }
            // The haze is linear in the colour (colour · T + in-scattering): T (atmoTransmittance), so the added light is hazed as the fragment's was.
            // Beyond the probe cascades, apply the analytical outdoor hemisphere fallback to the unprobed share so distant vertical rocks and cliffs
            // stay consistent with probe-occluded midground surfaces.
            float unprobed = interior ? 0.0 : max(uGiParams.y - share, 0.0);
            vec3 transmittance = atmoTransmittance(uGiEye, p);
            vec3 light = gi.rgb * share + atmoFarBounce(p, atmoAmbientMapAt(p).a, n.y) * unprobed;
            vec3 outLight = light * transmittance;
            if (any(isnan(outLight)) || any(isinf(outLight))) outLight = vec3(0.0);
            outLight = clamp(outLight, vec3(0.0), vec3(65000.0));
            vec3 outSky = -(share + unprobed * (1.0 - giFarHemisphere(n.y))) * transmittance;
            if (any(isnan(outSky)) || any(isinf(outSky))) outSky = vec3(0.0);
            fragColour = vec4(outLight, interior ? -z : z);
            fragSky = vec4(clamp(outSky, vec3(-65000.0), vec3(65000.0)), interior ? -z : z);
            fragNormal = vec4(n * 0.5 + 0.5, float(pickedK) / 3.0);
        }
        """;

    /// <summary>
    /// The line of <see cref="Resolve"/> that reads the probes, after which the cache's light is taken.
    /// </summary>
    const string ProbesRead = "vec4 gi = giIrradiance(p, n, v, interior);";

    /// <summary>
    /// The last of <see cref="Resolve"/>'s uniforms, after which the cache's sampler goes.
    /// </summary>
    const string ResolveUniforms = "uniform float uDiv;";

    /// <summary>
    /// <see cref="Resolve"/> for the frame's <c>gihybrid</c> parts (docs/render-gi.md "Hybrid GI"): reading relocated probes; taking the radiance
    /// cache (<see cref="GiCache"/>, the same texels: its a says how much) in place of the probes' light.
    /// </summary>
    public static string ResolveFor(bool relocate, bool cache)
    {
        string resolve = relocate ? GiShaders.Relocating(Resolve) : Resolve;
        if (!cache) return resolve;
        if (!resolve.Contains(ProbesRead, StringComparison.Ordinal))
            throw new InvalidOperationException("ResolveFor: no probe read");

        string taken = $$"""
                vec4 cached = texelFetch(uGiCache, ivec2(floor(gl_FragCoord.xy)), 0);
                if (any(isnan(cached)) || any(isinf(cached))) cached = vec4(0.0);
                cached = vec4(clamp(cached.rgb, vec3(0.0), vec3(65000.0)), clamp(cached.a, 0.0, 1.0));
                vec4 gi;
                if (cached.a >= 1.0)
                {
                    gi = vec4(cached.rgb, 1.0);
                    giKept = 1.0;
                    cacheTrust = 1.0;
                }
                else
                {
                    gi = giIrradiance(p, n, v, interior);
                    // Where the cache is unsure (a below 1: cells just made, cells only on another plane) the probes fill in, bounded by the cache's own
                    // light in proportion to its confidence (so freshly created low-confidence cells during fast camera motion do not clamp probes to black),
                    // fading to the probes alone towards the cache's end.
                    float bound = cached.a * (1.0 - smoothstep({{F(0.75f * GiCache.Range)}}, {{F(GiCache.Range)}}, length(p - uGiEye)));
                    vec3 fill = mix(gi.rgb, min(gi.rgb, cached.rgb), bound);
                    gi = vec4(mix(fill, cached.rgb, cached.a), mix(gi.a, 1.0, cached.a));
                    giKept = mix(giKept, 1.0, cached.a);   // the cache's light is its own texel's, not probes the point barely sees (giWeight's trust)
                    cacheTrust = cached.a;
                }
            """;
        return resolve.Replace(ResolveUniforms, ResolveUniforms + "\nuniform sampler2D uGiCache;", StringComparison.Ordinal)
            .Replace(ProbesRead, taken, StringComparison.Ordinal);
    }

    /// <summary>
    /// The statements that make <c>add</c>: a low target's value at this pixel, its four nearest texels with their bilinear weights divided by how
    /// far each one's depth is from this pixel's (relative). Needs <c>uLow</c> (alpha the signed view depth), <c>uLowSize</c>, <c>uDiv</c>,
    /// <c>surface</c>, <c>px</c>, <c>z</c>.
    /// </summary>
    internal const string Upsample = """
            vec2 f = (vec2(px) + 0.5) / uDiv - 0.5;
            ivec2 i0 = ivec2(floor(f));
            vec2 w = f - vec2(i0);
            vec3 sum = vec3(0.0);
            float total = 0.0;
            vec3 nearest = vec3(0.0);
            float best = 1e9;
            for (int k = 0; k < 4; k++)
            {
                ivec2 o = ivec2(k & 1, k >> 1);
                vec4 t = texelFetch(uLow, clamp(i0 + o, ivec2(0), ivec2(uLowSize) - 1), 0);
                if (t.a == 0.0 || (t.a < 0.0) != ((surface.w & 512u) != 0u)) continue;
                float rel = abs(abs(t.a) - z) / z;
                float weight = (o.x == 1 ? w.x : 1.0 - w.x) * (o.y == 1 ? w.y : 1.0 - w.y) / (rel + 0.01);
                sum += t.rgb * weight;
                total += weight;
                if (rel < best) { best = rel; nearest = t.rgb; }
            }
            vec3 add = total > 1e-6 ? sum / total : nearest;
        """;

    /// <summary>
    /// <see cref="Upsample"/> over two low targets with the same weights: <c>add</c> from <c>uLow</c> (alpha the signed view depth) and
    /// <c>kept</c> from <c>uLowSky</c>.
    /// </summary>
    internal const string UpsamplePair = """
            vec2 f = (vec2(px) + 0.5) / uDiv - 0.5;
            ivec2 i0 = ivec2(floor(f));
            vec2 w = f - vec2(i0);
            vec3 add = vec3(0.0), kept = vec3(0.0), nearestAdd = vec3(0.0), nearestKept = vec3(0.0);
            float total = 0.0, best = 1e9;
            for (int k = 0; k < 4; k++)
            {
                ivec2 o = ivec2(k & 1, k >> 1);
                ivec2 at = clamp(i0 + o, ivec2(0), ivec2(uLowSize) - 1);
                vec4 t = texelFetch(uLow, at, 0);
                if (t.a == 0.0 || (t.a < 0.0) != ((surface.w & 512u) != 0u)) continue;
                vec3 s = texelFetch(uLowSky, at, 0).rgb;
                float rel = abs(abs(t.a) - z) / z;
                float weight = (o.x == 1 ? w.x : 1.0 - w.x) * (o.y == 1 ? w.y : 1.0 - w.y) / (rel + 0.01);
                add += t.rgb * weight;
                kept += s * weight;
                total += weight;
                if (rel < best) { best = rel; nearestAdd = t.rgb; nearestKept = s; }
            }
            if (total > 1e-6) { add /= total; kept /= total; } else { add = nearestAdd; kept = nearestKept; }
        """;

    /// <summary>
    /// Edge-preserving alternating 5-tap (<c>+</c> / <c>x</c>) à-trous compute filter over the low GI resolve target (<c>uLow</c>): removes
    /// cell-to-cell radiance cache variance along coplanar surfaces while stopping strictly on interior/exterior boundaries, normal discontinuities
    /// (90° corners) and geometric plane-distance steps. Positive <c>rayDX.w</c> samples cardinal <c>+</c> pairs; negative <c>rayDX.w</c> samples
    /// diagonal <c>x</c> pairs, cutting tap count in half while rotating 45° each octave. Opposite offsets at wide strides are paired with
    /// <c>min(wPos, wNeg)</c> plus a tight luminance-guarded fallback so one-sided taps near silhouettes and corners never bias gradients or echo edges.
    /// </summary>
    public static readonly string Denoise = """
        #version 460
        layout(local_size_x = 8, local_size_y = 8) in;
        layout(set = 0, binding = 0) uniform sampler2D uLow;
        layout(set = 0, binding = 1) uniform sampler2D uLowNormal;
        layout(set = 0, binding = 2, rgba16f) uniform writeonly image2D uDst;
        layout(set = 0, binding = 3, std140) uniform Params
        {
            vec4 ray0;      // xyz ray at pixel (0,0), w divisor
            vec4 rayDX;     // xyz ray step per +x pixel, w signed step (+ cardinal, - diagonal)
            vec4 rayDY;     // xyz ray step per +y pixel
            vec4 sizes;     // xy lowSize, zw fullSize
        };

        vec3 lowNormal(ivec2 coord, out ivec2 px)
        {
            vec4 g = texelFetch(uLowNormal, coord, 0);
            int k = int(g.a * 3.0 + 0.5);
            int div = int(ray0.w);
            px = min(coord * div + ivec2(k & 1, k >> 1) * (div - 1), ivec2(sizes.zw) - 1);
            return g.xyz * 2.0 - 1.0;
        }

        float sampleTap(ivec2 q, ivec2 maxCoord, bool interior, vec3 n0, float nr0, float nrX, float nrY, float np0, float invPlaneScale,
            float centerLuma, out vec3 rgb, out float luma)
        {
            rgb = vec3(0.0);
            luma = 0.0;
            if (q.x < 0 || q.y < 0 || q.x > maxCoord.x || q.y > maxCoord.y) return 0.0;
            vec4 t = texelFetch(uLow, q, 0);
            if (isnan(t.a) || isinf(t.a) || t.a == 0.0 || (t.a < 0.0) != interior || any(isnan(t.rgb)) || any(isinf(t.rgb))) return 0.0;
            ivec2 px1;
            vec3 n1 = lowNormal(q, px1);
            float nd = max(dot(n0, n1), 0.0);
            if (nd < 0.85) return 0.0;
            float plane = abs((nr0 + float(px1.x) * nrX + float(px1.y) * nrY) * abs(t.a) - np0);
            float n2 = nd * nd, n4 = n2 * n2, n8 = n4 * n4, n16 = n8 * n8;
            vec3 clamped = clamp(t.rgb, vec3(0.0), vec3(65000.0));
            luma = dot(clamped, vec3(0.2126, 0.7152, 0.0722));
            float wLuma = exp2(-abs(luma - centerLuma) * 1.44269504 / max(0.90 * max(centerLuma, luma), 0.12));
            rgb = clamped;
            return exp2(-plane * invPlaneScale) * (n16 * n16) * wLuma;
        }

        void addPair(ivec2 coord, ivec2 d, ivec2 maxCoord, bool interior, vec3 n0, float nr0, float nrX, float nrY, float np0, float invPlaneScale,
            float centerLuma, bool symmetric, inout vec3 sum, inout float total)
        {
            vec3 rgbPos, rgbNeg;
            float lumaPos, lumaNeg;
            float wPos = sampleTap(coord + d, maxCoord, interior, n0, nr0, nrX, nrY, np0, invPlaneScale, centerLuma, rgbPos, lumaPos);
            float wNeg = sampleTap(coord - d, maxCoord, interior, n0, nr0, nrX, nrY, np0, invPlaneScale, centerLuma, rgbNeg, lumaNeg);
            if (symmetric)
            {
                float wSym = min(wPos, wNeg);
                float gPos = exp2(-abs(lumaPos - centerLuma) * 1.44269504 / max(0.20 * max(centerLuma, lumaPos), 0.04));
                float gNeg = exp2(-abs(lumaNeg - centerLuma) * 1.44269504 / max(0.20 * max(centerLuma, lumaNeg), 0.04));
                float wp = (wSym + (wPos - wSym) * 0.35 * gPos) * 0.1666667;
                float wn = (wSym + (wNeg - wSym) * 0.35 * gNeg) * 0.1666667;
                sum += rgbPos * wp + rgbNeg * wn;
                total += wp + wn;
            }
            else
            {
                float wp = wPos * 0.1666667, wn = wNeg * 0.1666667;
                sum += rgbPos * wp + rgbNeg * wn;
                total += wp + wn;
            }
        }

        void main()
        {
            ivec2 coord = ivec2(gl_GlobalInvocationID.xy);
            ivec2 lowSize = ivec2(sizes.xy);
            if (coord.x >= lowSize.x || coord.y >= lowSize.y) return;
            vec4 center = texelFetch(uLow, coord, 0);
            if (isnan(center.a) || isinf(center.a) || center.a == 0.0) { imageStore(uDst, coord, vec4(0.0)); return; }
            bool centerFinite = !(any(isnan(center.rgb)) || any(isinf(center.rgb)));
            vec3 centerRgb = centerFinite ? clamp(center.rgb, vec3(0.0), vec3(65000.0)) : vec3(0.0);
            bool interior = center.a < 0.0;
            float z0 = abs(center.a);
            ivec2 px0;
            vec3 n0 = lowNormal(coord, px0);
            float nr0 = dot(n0, ray0.xyz), nrX = dot(n0, rayDX.xyz), nrY = dot(n0, rayDY.xyz);
            float np0 = (nr0 + float(px0.x) * nrX + float(px0.y) * nrY) * z0;
            float invPlaneScale = 1.44269504 / max(0.012 * z0, 0.35);
            float centerLuma = dot(centerRgb, vec3(0.2126, 0.7152, 0.0722));
            float stepSigned = rayDX.w;
            bool diag = stepSigned < 0.0;
            int stepPx = int(abs(stepSigned));
            bool symmetric = abs(stepSigned) > 2.5;
            ivec2 maxCoord = lowSize - 1;
            float centerW = centerFinite ? 0.3333333 : 0.0;
            vec3 sum = centerRgb * centerW;
            float total = centerW;
            ivec2 d0 = diag ? ivec2(stepPx, stepPx) : ivec2(stepPx, 0);
            ivec2 d1 = diag ? ivec2(stepPx, -stepPx) : ivec2(0, stepPx);
            addPair(coord, d0, maxCoord, interior, n0, nr0, nrX, nrY, np0, invPlaneScale, centerLuma, symmetric, sum, total);
            addPair(coord, d1, maxCoord, interior, n0, nr0, nrX, nrY, np0, invPlaneScale, centerLuma, symmetric, sum, total);
            vec3 outRgb = total > 1e-6 ? sum / total : vec3(0.0);
            if (any(isnan(outRgb)) || any(isinf(outRgb))) outRgb = vec3(0.0);
            imageStore(uDst, coord, vec4(clamp(outRgb, vec3(0.0), vec3(65000.0)), center.a));
        }
        """;

    /// <summary>
    /// The resolve over the scene (blend one, one; red, green and blue): per pixel that takes the probes, its four nearest low texels with their
    /// bilinear weights weighted by depth and surface normal agreement (preventing half-res bleed across 90° corners): the probes' light, less the
    /// share of this pixel's own sky ambient (as the lit fragment had it: its normal) that the probes replace, times the albedo.
    /// </summary>
    public static readonly string Apply = "#version 330 core\n" + AtmosphereShaders.Functions + Reconstruct + $$"""
        in vec2 vUv;
        out vec4 fragColour;
        uniform usampler2D uAlbedo;
        uniform sampler2D uLow, uLowSky, uLowNormal;
        uniform vec2 uLowSize;
        uniform float uDiv;

        void main()
        {
            ivec2 px = ivec2(floor(gl_FragCoord.xy));
            uvec4 surface = texelFetch(uAlbedo, px, 0);
            if ((surface.w & 256u) == 0u) discard;
            float z = depthAt(px);
            if (z <= 0.0) discard;
            vec3 n = giOctDir(vec2(surface.xy) / 65535.0 * 2.0 - 1.0);

            vec2 f = (vec2(px) + 0.5) / uDiv - 0.5;
            ivec2 i0 = ivec2(floor(f));
            vec2 w = f - vec2(i0);
            vec3 add = vec3(0.0), kept = vec3(0.0), nearestAdd = vec3(0.0), nearestKept = vec3(0.0);
            float total = 0.0, best = 1e9;
            for (int k = 0; k < 4; k++)
            {
                ivec2 o = ivec2(k & 1, k >> 1);
                ivec2 at = clamp(i0 + o, ivec2(0), ivec2(uLowSize) - 1);
                vec4 t = texelFetch(uLow, at, 0);
                if (isnan(t.a) || isinf(t.a) || t.a == 0.0 || (t.a < 0.0) != ((surface.w & 512u) != 0u) || any(isnan(t.rgb)) || any(isinf(t.rgb))) continue;
                vec3 s = texelFetch(uLowSky, at, 0).rgb;
                if (any(isnan(s)) || any(isinf(s))) continue;
                float rel = abs(abs(t.a) - z) / z;
                vec3 nTap = texelFetch(uLowNormal, at, 0).xyz * 2.0 - 1.0;
                float nd = dot(n, nTap);
                float nw = smoothstep(0.25, 0.70, nd);
                float weight = (o.x == 1 ? w.x : 1.0 - w.x) * (o.y == 1 ? w.y : 1.0 - w.y) * nw / (rel + 0.01);
                add += t.rgb * weight;
                kept += s * weight;
                total += weight;
                float score = rel + (1.0 - max(nd, 0.0)) * 2.0;
                if (score < best) { best = score; nearestAdd = t.rgb; nearestKept = s; }
            }
            if (total <= 1e-6 && best > 1.0)
            {
                // Thin edges between interior and exterior geometry can fall between low-res rows so all four bilinear taps face 90 deg away;
                // search the 3x3 ring around i0 for a same-class, normal-aligned texel before falling back to a perpendicular face.
                ivec2 center = clamp(ivec2(floor(f + 0.5)), ivec2(0), ivec2(uLowSize) - 1);
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        ivec2 at = clamp(center + ivec2(dx, dy), ivec2(0), ivec2(uLowSize) - 1);
                        vec4 t = texelFetch(uLow, at, 0);
                        if (isnan(t.a) || isinf(t.a) || t.a == 0.0 || (t.a < 0.0) != ((surface.w & 512u) != 0u) || any(isnan(t.rgb)) || any(isinf(t.rgb))) continue;
                        vec3 s = texelFetch(uLowSky, at, 0).rgb;
                        if (any(isnan(s)) || any(isinf(s))) continue;
                        float nd = dot(n, texelFetch(uLowNormal, at, 0).xyz * 2.0 - 1.0);
                        if (nd < 0.70) continue;
                        float rel = abs(abs(t.a) - z) / z;
                        float score = rel + (1.0 - nd) * 2.0;
                        if (score < best) { best = score; nearestAdd = t.rgb; nearestKept = s; }
                    }
            }
            if (total > 1e-6) { add /= total; kept /= total; } else { add = nearestAdd; kept = nearestKept; }

            if (total <= 1e-6 && best >= 1e9) discard;
            vec3 albedo = vec3(float(surface.z & 255u), float((surface.z >> 8) & 255u), float(surface.w & 255u)) / 255.0;
            vec3 sky = atmoIrradiance(n) * {{F(1 - KenshiLighting.DielectricSpecular)}} * atmoAmbientMapAt(positionAt(px, z)).rgb * uAtmoLight.w;
            vec3 applied = albedo * albedo * (add + sky * kept);
            if (any(isnan(applied)) || any(isinf(applied))) discard;
            fragColour = vec4(applied, 0.0);
        }
        """;
}