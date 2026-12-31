using Meitou.Game.Rendering.Sky;
using Meitou.Game.Rendering.Frame;
namespace Meitou.Game.Rendering.Post;

/// <summary>
/// Ground-truth ambient occlusion (the <c>gtao</c> switch; docs/render-post.md "GTAO"), the alternative to <see cref="PostProcessShaders.Ssao"/>: a
/// horizon search per view-aligned slice with the closed-form visibility integral (Jimenez et al. 2016). Port of KenshiNative's <c>fx_gtao_ps</c>,
/// adapted to a depth-only forward scene. <see cref="Gather"/> writes what the SSAO writes (R the visibility, G the view depth), <see cref="Blur"/>
/// filters it as KenshiNative does; <see cref="Apply"/> then upsamples it by depth and multiplies the scene by it.
/// </summary>
static class GtaoShaders
{
    /// <summary>
    /// The surface target as the gather and the blur's guide read it (<c>giAlbedoOut</c>): bit 8 of w says a lit fragment wrote it.
    /// </summary>
    const string SurfaceSampler = """

        uniform usampler2D uSurface;   // the GI resolve's surface target (AtmosphereShaders' giAlbedoOut)

        """;

    /// <summary>
    /// The gather's world: every vector is an offset from the eye along the camera's world axes, as the SSAO's air visibility rebuilds it.
    /// </summary>
    const string GatherDeclarations = """

        in vec2 vUv;
        layout(location = 0) out vec4 fragColour;
        layout(location = 1) out vec4 guideOut;
        uniform sampler2D uPacked;          // the view depth at the render size (Pack): 0 the sky, negative on a character's pixel; its coarser levels by DepthLevel
        uniform vec2 uLevels;               // x: the coarsest level a tap may read (0: the pixels alone), y: what a tap's reach in pixels gives up before the level rises
        uniform float uCharacterOccluder;   // how much a character counts as an occluder (1: as anything else)
        uniform vec2 uTan;      // tan(fov/2) * aspect, tan(fov/2)
        uniform vec2 uNearFar;  // of the scene depth
        uniform vec2 uSize;     // the render size
        uniform vec4 uReach;    // x the radius in world units; y, z the most and the least pixels it spans; w the share of it at full weight
        uniform vec4 uMarch;    // x slices, y steps along each side, z how much a passed horizon is kept (1: occluders are solid behind), w the noise's offset
        uniform float uFadeStart, uFadeEnd;
        uniform vec3 uRight, uUp, uBack;    // the camera's axes in the world
        uniform vec3 uGtaoEye;
        uniform float uWaterY;              // the water plane's height (float min: no water)

        """;

    /// <summary>
    /// The same rules as <see cref="PostProcessShaders.Ssao"/>'s, kept apart so the two programs change independently.
    /// </summary>
    const string Visibility = """

        // The share of a surface's occlusion the water in front of it leaves (docs/render-water.md "Edges").
        float waterVisibility(vec3 offset)
        {
            float below = uWaterY - (uGtaoEye.y + offset.y);
            if (uWaterY < -1e30 || below <= 0.0 || uGtaoEye.y <= uWaterY) return 1.0;
            return 1.0 - clamp(length(offset) * below / max(-offset.y, 1e-6) / 2.0, 0.0, 1.0);
        }

        // The share of a surface's own light that reaches the eye through the haze, the weather's fog and the fog volumes.
        float airVisibility(vec3 offset)
        {
            vec3 position = uGtaoEye + offset;
            HALF vec3 t = atmoTransmittance(uGtaoEye, position);
            HALF float visible = clamp(dot(t, vec3(0.299, 0.587, 0.114)), 0.0, 1.0);
            float dist = length(offset);
            return dist < 1.0 ? visible : visible * fogVolumesTransmittance(uGtaoEye, offset / dist, dist);
        }

        """;

    /// <summary>
    /// The gather's geometry: the noise, the depth and offset lookups, the depth normal, one tap's horizon update and a slice's visibility integral.
    /// </summary>
    const string Geometry = """

        const float GTAO_PI = 3.14159265, GTAO_HALF_PI = 1.57079633;

        float ign(vec2 p) { return fract(52.9829189 * fract(dot(p, vec2(0.06711056, 0.00583715)))); }

        float viewZAt(ivec2 t)
        {
            t = clamp(t, ivec2(0), ivec2(uSize) - 1);
            return abs(texelFetch(uPacked, t, 0).r);
        }

        vec3 gRayDX, gRayDY, gRay0;

        vec3 offsetAt(ivec2 t, float z)
        {
            return (gRay0 + float(t.x) * gRayDX + float(t.y) * gRayDY) * z;
        }

        // The face's normal from the depth: each axis' neighbour on the nearer side, so a silhouette does not tilt it.
        vec3 depthNormal(ivec2 c, vec3 p, float z, vec3 view)
        {
            ivec2 dx = ivec2(1, 0), dy = ivec2(0, 1);
            float zl = viewZAt(c - dx), zr = viewZAt(c + dx), zb = viewZAt(c - dy), zu = viewZAt(c + dy);
            vec3 x = abs(zr - z) < abs(z - zl) ? offsetAt(c + dx, zr) - p : p - offsetAt(c - dx, zl);
            vec3 y = abs(zu - z) < abs(z - zb) ? offsetAt(c + dy, zu) - p : p - offsetAt(c - dy, zb);
            vec3 n = normalize(cross(x, y));
            return dot(n, view) < 0.0 ? -n : n;
        }

        // One tap's update of a side's horizon cosine: past the radius it fades to straight behind the eye (-1, KenshiNative's fx_gtao_ps; XeGTAO's
        // fade to the surface's own horizon left every faded tap some occlusion), a character counts by its share, a horizon the march has passed
        // decays (uMarch.z), so a thin occluder is not a wall running away from the eye for ever, and none drops below the surface's horizon (low).
        HALF float horizon(ivec2 t, vec3 p, vec3 view, float radius, float radiusSq, float invFade, HALF float low, HALF float best, int level)
        {
            if (any(lessThan(t, ivec2(0))) || any(greaterThanEqual(t, ivec2(uSize)))) return best;
            float packed = texelFetch(uPacked, min(t >> level, max(ivec2(uSize) >> level, ivec2(1)) - 1), level).r;
            // Bit 0 of the packed depth carries the terrain-object blend's fillet flag (Pack): sand drifted against a face raises no horizon.
            if (packed == 0.0 || (floatBitsToUint(packed) & 1u) != 0u) return best;
            vec3 v = offsetAt(t, abs(packed)) - p;
            float len2 = dot(v, v);
            if (len2 < 1e-8) return best;
            if (len2 >= radiusSq && uMarch.z >= 1.0) return best;
            float len = sqrt(len2);
            HALF float weight = clamp((radius - len) * invFade, 0.0, 1.0);
            if (uCharacterOccluder < 1.0)
                weight *= packed < 0.0 ? uCharacterOccluder : 1.0;
            float cosH = dot(v, view) / len;
            HALF float h = mix(-1.0, cosH, weight);
            return h > best ? h : max(low, mix(h, best, uMarch.z));
        }

        // One side's arc of the slice's visibility integral using cos(h) directly (avoids extra cos(2h - n)).
        HALF float arcFromCos(HALF float h, HALF float cosH, HALF float sinH, HALF float cosN, HALF float sinN)
        {
            HALF float cos2H = 2.0 * cosH * cosH - 1.0;
            HALF float sin2H = 2.0 * cosH * sinH;
            return 0.25 * (cosN + 2.0 * h * sinN - (cos2H * cosN + sin2H * sinN));
        }

        // The visibility seen by a slice (x) and what the same slice sees with nothing on the surface (y). Their ratio over the slices is the
        // occlusion: projLen * (arcs) alone only averages to 1 on open ground over many slices, and with three it would mottle a flat floor.
        HALF vec2 sliceVisibility(ivec2 c, vec3 p, vec3 view, HALF vec3 n, vec2 screen, float radius, float radiusSq, float invFade,
            float radiusPixels, float jitter)
        {
            vec3 dir = normalize(uRight * screen.x * uTan.x / uSize.x + uUp * screen.y * uTan.y / uSize.y);
            HALF vec3 ortho = normalize(dir - view * dot(dir, view));
            HALF vec3 axis = normalize(cross(ortho, view));
            HALF vec3 proj = n - axis * dot(n, axis);
            HALF float projLen = length(proj);
            if (projLen < 1e-4) return vec2(0.0);
            HALF float angle = (dot(ortho, proj) >= 0.0 ? 1.0 : -1.0) * acos(clamp(dot(proj / projLen, view), -1.0, 1.0));
            HALF float cosN = cos(angle), sinN = sin(angle);
            HALF float lowUp = -sinN, lowDown = sinN;
            HALF float up = lowUp, down = lowDown;
            int steps = int(uMarch.y);
            for (int j = 0; j < steps; j++)
            {
                // Evenly over the radius (KenshiNative's fx_gtao_ps), at least a pixel out, so none rereads the texel it started from.
                float f = (float(j) + jitter) / float(steps);
                float reach = max(f * radiusPixels, 1.0);
                ivec2 o = ivec2(round(screen * reach));
                // A far tap reads a coarser level of the depth (XeGTAO): its texels lie far apart in the picture, in the pyramid they lie together.
                int level = int(clamp(log2(reach) - uLevels.y, 0.0, uLevels.x) + 0.5);
                up = horizon(c + o, p, view, radius, radiusSq, invFade, lowUp, up, level);
                down = horizon(c - o, p, view, radius, radiusSq, invFade, lowDown, down, level);
            }
            HALF float cu = clamp(up, -1.0, 1.0), cd = clamp(down, -1.0, 1.0);
            HALF float h1 = acos(cu), h0 = -acos(cd);
            HALF float su = sqrt(max(1.0 - cu * cu, 0.0)), sd = -sqrt(max(1.0 - cd * cd, 0.0));
            return vec2(projLen * (arcFromCos(h0, cd, sd, cosN, sinN) + arcFromCos(h1, cu, su, cosN, sinN)), projLen * (cosN + angle * sinN));
        }

        """;

    /// <summary>
    /// The gather's depth: each pixel's view depth, 0 on the sky, negative where the scene's alpha marks a character, and mantissa bit 0 set where
    /// <paramref name="surface"/> marks the terrain-object blend's sand fillet (so every horizon tap tests sky, depth, character and sand in one
    /// 4-byte mip-mapped fetch instead of scattered full-resolution 16-byte <c>uSurface</c> reads).
    /// </summary>
    public static string Pack(bool surface) => "#version 330 core\n" + (surface ? SurfaceSampler : "") + """
        in vec2 vUv;
        out vec4 fragColour;
        uniform sampler2D uDepth;
        uniform sampler2D uScene;   // its alpha: 1 on characters
        uniform vec2 uNearFar;
        """ + DepthConvention.Glsl + (surface ? """
        void main()
        {
            ivec2 c = ivec2(gl_FragCoord.xy);
            float d = texelFetch(uDepth, c, 0).r;
            if (depthIsSky(d)) { fragColour = vec4(0.0); return; }
            float z = depthViewZ(d, uNearFar);
            float signedZ = texelFetch(uScene, c, 0).a > 0.5 ? -z : z;
            uvec4 s = texelFetch(uSurface, c, 0);
            // Skip horizon occlusion only where the sand fillet dominates (atmoFilletShare >= 0.5), so upper bare wall/rock tails still occlude.
            bool sand = (s.w & (2147483648u | 524288u)) == 2147483648u && (s.z >> 24) >= 128u;
            uint bits = (floatBitsToUint(signedZ) & ~1u) | (sand ? 1u : 0u);
            fragColour = vec4(uintBitsToFloat(bits), 0.0, 0.0, 1.0);
        }
        """ : """
        void main()
        {
            ivec2 c = ivec2(gl_FragCoord.xy);
            float d = texelFetch(uDepth, c, 0).r;
            if (depthIsSky(d)) { fragColour = vec4(0.0); return; }
            float z = depthViewZ(d, uNearFar);
            float signedZ = texelFetch(uScene, c, 0).a > 0.5 ? -z : z;
            fragColour = vec4(uintBitsToFloat(floatBitsToUint(signedZ) & ~1u), 0.0, 0.0, 1.0);
        }
        """);

    /// <summary>
    /// A coarser level of <see cref="Pack"/>'s depth, from the level before it (XeGTAO's depth filter): the four texels' depths averaged by how near
    /// each is to the farthest of them, full weight within the part of the gather's radius that counts in full and none a radius nearer, so a level
    /// holds the surface behind and a thin near thing does not smear over it. The sky when one of the four is the sky; a character's or sand's when
    /// two or more are.
    /// </summary>
    public const string DepthLevel = """
        #version 330 core
        in vec2 vUv;
        out vec4 fragColour;
        uniform sampler2D uPacked;
        uniform vec4 uReach;    // as the gather's: x the radius in world units; y, z the most and the least pixels it spans; w the share of it at full weight
        uniform vec2 uFrom;     // x: the level read, y: a pixel's width per unit of depth
        void main()
        {
            int level = int(uFrom.x);
            ivec2 c = ivec2(gl_FragCoord.xy) * 2, last = textureSize(uPacked, level) - 1;
            vec4 d = vec4(texelFetch(uPacked, min(c, last), level).r, texelFetch(uPacked, min(c + ivec2(1, 0), last), level).r,
                texelFetch(uPacked, min(c + ivec2(0, 1), last), level).r, texelFetch(uPacked, min(c + ivec2(1, 1), last), level).r);
            if (any(equal(d, vec4(0.0)))) { fragColour = vec4(0.0); return; }
            vec4 z = abs(d);
            float far = max(max(z.x, z.y), max(z.z, z.w));
            float pixel = uFrom.y * far;
            float radius = clamp(uReach.x / pixel, uReach.z, max(uReach.y, uReach.z)) * pixel;
            float fade = max(radius * (1.0 - uReach.w), 1e-4);
            vec4 w = clamp((radius - (far - z)) / fade, 0.0, 1.0);
            float depth = dot(w, z) / max(dot(w, vec4(1.0)), 1e-6);
            float characters = dot(vec4(lessThan(d, vec4(0.0))), vec4(1.0));
            uvec4 rawBits = floatBitsToUint(d);
            float sands = dot(vec4(notEqual(rawBits & 1u, uvec4(0u))), vec4(1.0));
            float signedZ = characters >= 2.0 ? -depth : depth;
            uint outBits = (floatBitsToUint(signedZ) & ~1u) | (sands >= 2.0 ? 1u : 0u);
            fragColour = vec4(uintBitsToFloat(outBits), 0.0, 0.0, 1.0);
        }
        """;

    /// <summary>
    /// The gather's entry point: the slices' visibilities over a pixel's radius, faded with distance and scaled by the air and water in front of it;
    /// writes R the visibility, G the view depth.
    /// </summary>
    const string GatherMain = """

        void main()
        {
            ivec2 c = ivec2(floor(vUv * uSize));
            float z = abs(texelFetch(uPacked, c, 0).r);
            if (z == 0.0) { fragColour = vec4(1.0, 60000.0, 0.0, 1.0); guideOut = vec4(0.0); return; }
            gRayDX = uRight * (2.0 * uTan.x / uSize.x);
            gRayDY = uUp * (2.0 * uTan.y / uSize.y);
            gRay0 = -uRight * uTan.x - uUp * uTan.y - uBack + 0.5 * (gRayDX + gRayDY);
            vec3 p = offsetAt(c, z);
            vec3 view = normalize(-p);
            HALF float aoFillet = 0.0;
            HALF vec3 n, gn;
            normalAt(c, p, z, view, aoFillet, n, gn);
            if (z >= uFadeEnd) { fragColour = vec4(1.0, z, 0.0, 1.0); guideOut = vec4(gn * 0.5 + 0.5, 1.0); return; }

            // The radius in pixels between its bounds, and in the world what that span is: the falloff is of the area actually searched.
            float pixelSize = 2.0 * uTan.y * z / uSize.y;
            float radiusPixels = clamp(uReach.x / pixelSize, uReach.z, max(uReach.y, uReach.z));
            float radius = radiusPixels * pixelSize;
            float radiusSq = radius * radius;
            float invFade = 1.0 / max(radius * (1.0 - uReach.w), 1e-4);

            // Half a turn: a slice searches both ways. The march's offset is decorrelated from the angle, or per-pixel noise becomes a pattern the blur keeps.
            float noise = ign(gl_FragCoord.xy + uMarch.w);
            float jitter = fract(noise + 0.6180339887);
            int slices = int(uMarch.x);
            HALF vec2 sum = vec2(0.0);
            for (int s = 0; s < slices; s++)
            {
                float phi = (float(s) + noise) * GTAO_PI / float(slices);
                sum += sliceVisibility(c, p, view, n, vec2(cos(phi), sin(phi)), radius, radiusSq, invFade, radiusPixels, jitter);
            }
            HALF float ao = sum.y > 1e-4 ? clamp(sum.x / sum.y, 0.0, 1.0) : 1.0;
            ao = mix(ao, 1.0, aoFillet);
            ao = mix(ao, 1.0, smoothstep(uFadeStart, uFadeEnd, z));
            if (ao < 0.999) ao = mix(1.0, ao, airVisibility(p) * waterVisibility(p));   // 1 - (1 - ao) * visibility
            fragColour = vec4(ao, z, 0.0, 1.0);
            guideOut = vec4(gn * 0.5 + 0.5, 1.0);
        }
        """;

    /// <summary>
    /// The normal from the depth alone, used for both the horizon search and the blur's guide.
    /// </summary>
    const string NormalFromDepth = """

        void normalAt(ivec2 c, vec3 p, float z, vec3 view, out HALF float aoFillet, out HALF vec3 n, out HALF vec3 gn)
        {
            aoFillet = 0.0;
            n = gn = depthNormal(c, p, z, view);
        }

        """;

    /// <summary>
    /// The lit fragment's shading normal where it wrote one and it faces the eye (a normal map can tilt it past the silhouette); else the depth's. A grass
    /// blade's (receiver 1 without the resolve's bit 8 or a character's bit 19) is straight up, the normal its lighting takes, as KenshiNative's
    /// occlusion reads the up vector the game's grass writes to the G-buffer (**Verified**, its foliage and fx shaders: grass writes no geometric
    /// normal and the occlusion falls back to the G-buffer's). The blade's face from the depth looked at the eye, so the grass took almost no occlusion.
    /// The blur's guide (<c>gn</c>, KenshiNative's <c>fx_ao_guide_ps</c>) takes the smooth geometric normal, except on grass blades (up) and sand fillets.
    /// </summary>
    const string NormalFromSurface = """

        void normalAt(ivec2 c, vec3 p, float z, vec3 view, out HALF float aoFillet, out HALF vec3 n, out HALF vec3 gn)
        {
            uvec4 s = texelFetch(uSurface, c, 0);
            bool fillet = (s.w & (2147483648u | 524288u)) == 2147483648u;
            aoFillet = 0.0;
            if (fillet)
            {
                // The band's own normal, the fillet's: at the contact the ground's, matching the ground beside it without a brightness jump.
                HALF vec3 band = giOctDir(vec2(s.xy) / 65535.0 * 2.0 - 1.0);
                n = gn = dot(band, view) > 0.05 ? band : depthNormal(c, p, z, view);
                return;
            }
            if ((s.w & (256u | 524288u | 393216u)) == 131072u)
            {
                n = gn = vec3(0.0, 1.0, 0.0);
                return;
            }
            HALF vec3 dn = depthNormal(c, p, z, view);
            gn = dn;
            if ((s.w & 256u) != 0u)
            {
                HALF vec3 sn = giOctDir(vec2(s.xy) / 65535.0 * 2.0 - 1.0);
                if (dot(sn, view) > 0.05) { n = sn; return; }
            }
            n = dn;
        }

        """;

    /// <summary>
    /// The horizon search and the blur's guide (MRT 0: visibility + depth; MRT 1: guide normal encoded in [0, 1] + validity). <paramref name="surface"/>:
    /// the program reads the surface target for its normals.
    /// </summary>
    public static string Gather(bool surface) => "#version 330 core\n" + AtmosphereShaders.Functions + FogVolumeShaders.Functions
        + GatherDeclarations + DepthConvention.Glsl + (surface ? SurfaceSampler : "") + Geometry
        + Visibility + (surface ? NormalFromSurface : NormalFromDepth) + GatherMain;

    /// <summary>
    /// The blur's inputs: the occlusion (R the visibility, G the view depth, 60000 on the sky), the guide, the characters' mask, one tap's step.
    /// </summary>
    const string BlurDeclarations = """
        #version 330 core
        in vec2 vUv;
        out vec4 fragColour;
        uniform sampler2D uAo, uGuide, uMask;   // uGuide: BlurGuide's; uMask: the scene colour, whose alpha is 1 on characters (only they write it)
        uniform vec2 uStep;                     // one tap's step in this direction, in the occlusion's coordinates
        uniform float uCharacterAo;             // the share of the occlusion kept on the characters' own pixels (1: no mask)

        bool blurNormal(vec2 uv, out HALF vec3 n)
        {
            HALF vec4 g = texture(uGuide, uv);
            n = g.xyz * 2.0 - 1.0;
            return g.w > 0.5;
        }

        """;

    /// <summary>
    /// KenshiNative's AO filter (<c>fx_gtao_blur_ps</c>, Pipi's <c>gtao.blur</c> 4, <c>blursharp</c> 0.056, <c>blur_normal</c> 0.866): four taps a side
    /// weighted <c>2^(−i²/16)</c>, times <c>1 − |Δdepth| / (0.056 depth)</c>, none from the sky, none whose normal is more than 30 degrees from the
    /// centre's. A blade's normal is up like the ground's, so the grass's occlusion spreads onto the ground round it as in KenshiNative.
    /// </summary>
    const string BlurMain = """

        void main()
        {
            vec2 c = texture(uAo, vUv).rg;
            if (c.g >= 60000.0) { fragColour = vec4(1.0, c.g, 0.0, 1.0); return; }
            HALF vec3 nc;
            bool centreNormal = blurNormal(vUv, nc);

            const HALF float BLUR_W[4] = float[4](0.95760328, 0.84089642, 0.67712777, 0.5);
            float invSharp = 1.0 / (c.g * 0.056);
            HALF float sum = c.r, weights = 1.0;
            for (int i = 1; i <= 4; i++)
            {
                HALF float gw = BLUR_W[i - 1];
                for (int side = -1; side <= 1; side += 2)
                {
                    vec2 uv = vUv + uStep * float(i * side);
                    vec2 t = texture(uAo, uv).rg;
                    if (t.g >= 60000.0) continue;
                    float dwf = 1.0 - abs(t.g - c.g) * invSharp;
                    if (dwf <= 0.0) continue;
                    HALF vec3 n;
                    if (centreNormal && blurNormal(uv, n) && dot(n, nc) < 0.866) continue;
                    HALF float dw = min(dwf, 1.0);
                    HALF float w = dw * gw;
                    HALF float tr = t.r;
                    sum += tr * w;
                    weights += w;
                }
            }

            HALF float ao = sum / weights;
            if (uCharacterAo < 1.0)
            {
                HALF float maskA = texture(uMask, vUv).a;
                ao = mix(ao, 1.0, maskA * (1.0 - uCharacterAo));
            }
            fragColour = vec4(ao, c.g, 0.0, 1.0);
        }
        """;

    /// <summary>
    /// One direction of the occlusion's blur.
    /// </summary>
    public static readonly string Blur = BlurDeclarations + BlurMain;

    /// <summary>
    /// The apply's inputs: the blurred occlusion, the scene depth, the two sizes and the contrast curve.
    /// </summary>
    const string ApplyDeclarations = """
        #version 330 core
        in vec2 vUv;
        out vec4 fragColour;
        uniform sampler2D uAo;      // blurred: R the visibility, G the view depth
        uniform sampler2D uDepth;
        uniform vec2 uSize;         // the render size
        uniform vec2 uAoSize;       // the occlusion's size
        uniform vec2 uNearFar;      // of the scene depth
        uniform vec4 uCurve;        // x the contrast's exponent, y the strength, w the half-size gather's shift in its texels

        """;

    /// <summary>
    /// Depth-weighted visibility upsample shared by <see cref="Apply"/>, <see cref="ApplyTracedSun"/> and
    /// <see cref="PostProcessShaders.SceneLayersGtao"/> (direct fetch at full size).
    /// </summary>
    internal const string ApplyVisibility = """

        // The occlusion's four nearest texels, weighted by how near each one's depth is to this pixel's; none near: open, never the wrong surface's occlusion.
        HALF float visibilityAt(ivec2 px, float z, vec2 fullSize)
        {
            if (uAoSize == fullSize) return texelFetch(uAo, px, 0).r;
            vec2 f = (vec2(px) + 0.5) * uAoSize / fullSize - 0.5 - uCurve.w;
            ivec2 i0 = ivec2(floor(f));
            vec2 w = f - vec2(i0);
            HALF float sum = 0.0, total = 0.0;
            for (int k = 0; k < 4; k++)
            {
                ivec2 o = ivec2(k & 1, k >> 1);
                vec2 t = texelFetch(uAo, clamp(i0 + o, ivec2(0), ivec2(uAoSize) - 1), 0).rg;
                HALF vec2 b = mix(1.0 - w, w, vec2(o));
                HALF float weight = b.x * b.y * exp(-abs(t.g - z) / max(z * 0.02, 0.05));
                HALF float tr = t.r;
                sum += tr * weight;
                total += weight;
            }
            return total > 1e-4 ? sum / total : 1.0;
        }
        """;

    /// <summary>
    /// The apply's entry point: the depth-weighted upsample of the occlusion and its contrast curve, multiplied onto the scene as it is: KenshiNative
    /// scales Kenshi's ambient by the visibility with no multi-bounce (its deferred shader; the multi-bounce is only on its GI).
    /// </summary>
    const string ApplyMain = ApplyVisibility + """

        void main()
        {
            ivec2 px = ivec2(floor(gl_FragCoord.xy));
            float d = texelFetch(uDepth, px, 0).r;
            if (depthIsSky(d)) { fragColour = vec4(1.0); return; }
            HALF float v = visibilityAt(px, depthViewZ(d, uNearFar), uSize);
            v = mix(1.0, pow(max(v, 0.0), uCurve.x), uCurve.y);   // the curve after the blur: the blur averages visibilities
            fragColour = vec4(vec3(v), 1.0);
        }
        """;

    /// <summary>
    /// The finished occlusion as a colour the scene is multiplied by.
    /// </summary>
    public static readonly string Apply = ApplyDeclarations + DepthConvention.Glsl + ApplyMain;

    /// <summary>
    /// Single-pass GTAO apply keeping the traced sun out of the occlusion: outputs <c>vec4(sun * (1 - v), v)</c> for hardware blend
    /// <c>One, SrcAlpha</c> over the scene RGB (<c>sun * (1 - v) + scene * v = (scene - sun) * v + sun</c>), avoiding separate subtract and add passes.
    /// </summary>
    public static readonly string ApplyTracedSun = "#version 330 core\n" + AtmosphereShaders.Functions + Gi.GiResolveShaders.Reconstruct + """
        in vec2 vUv;
        out vec4 fragColour;
        uniform sampler2D uAo;
        uniform usampler2D uAlbedo;
        uniform sampler2D uTerm;
        uniform sampler2D uMask;
        uniform vec2 uAoSize;
        uniform vec4 uCurve;
        """ + ApplyVisibility + """

        void main()
        {
            ivec2 px = ivec2(floor(gl_FragCoord.xy));
            float z = depthAt(px);
            if (z <= 0.0) { fragColour = vec4(0.0, 0.0, 0.0, 1.0); return; }
            HALF float v = visibilityAt(px, z, uFullSize);
            v = mix(1.0, pow(max(v, 0.0), uCurve.x), uCurve.y);
            vec3 sun = vec3(0.0);
            if (v < 0.9999 && (texelFetch(uAlbedo, px, 0).w & 65536u) != 0u)
            {
                float mask = texelFetch(uMask, px, 0).r;
                if (mask > 0.0)
                {
                    vec3 hazeMul = atmoTransmittance(uGiEye, positionAt(px, z));
                    sun = texelFetch(uTerm, px, 0).rgb * mask * hazeMul;
                }
            }
            fragColour = vec4(sun * (1.0 - v), v);
        }
        """;
}
