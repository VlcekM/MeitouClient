using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Post;
using Meitou.Game.Rendering.Profiling;

namespace Meitou.Game.Rendering.Sky;

/// <summary>
/// GLSL of the placed fog volumes (docs/formats/fogfeatures.md "How the game draws them"): the game's <c>fog_planes_fs</c>, <c>fog_sphere_fs</c> and
/// <c>fog_beam_fs</c> (post/fog.hlsl). The game draws each volume's hull once after the opaque scene, the water and the haze, reading the G-buffer
/// depth; Meitou does the same in one full-screen pass (<see cref="PostProcessShaders.FogVolumes"/>, run by
/// <c>PostProcess.RunFogVolumes</c>)
/// that rebuilds each pixel's distance from the depth (the haze's far distance D for the sky; the water, which it does not hold, does not count),
/// and in SSAO's air visibility. In the world shaders only for a puddle's mirrored sky (<c>ATMO_PUDDLE_FOG</c>, <c>atmoSkyFogVolumes</c>). This text
/// uses <c>hazeTarget</c> (the haze colour plus the night air) and the atmosphere's uniforms (so follows <see cref="AtmosphereShaders.Functions"/>).
/// The data come from <see cref="FogVolumes"/>: every volume in view, packed into <c>uFogVolumeData</c> farthest first, each starting with a vec4
/// whose w is its type.
/// </summary>
static class FogVolumeShaders
{
    /// <summary>
    /// The vec4s of <c>uFogVolumeData</c> (the frame block's array; its GLSL size is written out in <see cref="NativeShaders.FrameBlock"/> and
    /// <see cref="Functions"/>).
    /// </summary>
    public const int MaxData = 512;

    /// <summary>
    /// Type tags (the first vec4's w) and the vec4s each type takes.
    /// </summary>
    public const int BlockType = 1, SphereType = 2, BeamType = 3;

    /// <summary>
    /// The vec4s a block, a sphere and a beam take.
    /// </summary>
    public const int BlockLength = 10, SphereLength = 3, BeamLength = 4;

    /// <summary>
    /// The vec4s a volume of <paramref name="type"/> takes.
    /// </summary>
    public static int Length(int type) => type switch
    {
        BlockType => BlockLength,
        SphereType => SphereLength,
        BeamType => BeamLength,
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    /// <summary>
    /// The shader's sphere radius over the stored one: the hull is <c>unit_sphere.mesh</c> (radius 0.5) scaled by 2r, and
    /// <c>fog_sphere_vs</c> measures 0.48 of the unscaled mesh (0.48 × 2r).
    /// </summary>
    public const float SphereShaderRadius = 0.96f;

    /// <summary>
    /// The shader's beam radius over the stored one: <c>cylinder.mesh</c> scaled by 2r across, <c>fog_beam_vs</c> measures 0.4 of it.
    /// </summary>
    public const float BeamShaderRadius = 0.8f;

    /// <summary>
    /// The packed layout (vec4s): block (type 1): (box min, 1), (box max, edgeBlur), (colour, density), the seven planes (normal, w); sphere (type
    /// 2): (centre, 2), (shader radius, hull radius, alpha, additive), (colour, density); beam (type 3): (start, 3), (unit axis, length), (shader
    /// radius, edgeBlur, alpha, additive), (colour, density).
    /// </summary>
    public const string Functions = """

        // ---- placed fog volumes (fogfeatures.dat and the weather's EFFECT_FOG_VOLUME spheres) ----
        float fogFront = 0.0;          // distance from the eye to the last volume's entry face (0 when inside)
        #ifdef FOG_VOLUME_SHADOW
        float fogLight = 1.0;          // the last volume's sun share along its path (1 unshadowed)
        #endif
        #ifdef FOG_VOLUME_DELTA
        vec3 fogAddLit = vec3(0.0);    // fogVolumesAccumulate's add with the sun's shadow; add itself leaves it out (the shadow applied after the upscaler)
        #endif
        uniform vec4 uFogVolumeEye;        // xyz the eye (for the sky pass), w the blocks' light: max(0.08, sunColour.w * 1.6 * saturate(3 sunY + 0.2))
        uniform vec4 uFogVolumeInfo;       // x the vec4s in use, y sunColour.w (the spheres' and beams' light)
        uniform vec4 uFogVolumeData[512];  // the volumes in view, farthest first (FogVolumeShaders: block 10, sphere 3, beam 4 vec4s)

        // post/fog.hlsl fogValue: the ease-in-out curve of saturate(depth * density).
        float fogVolumeCurve(float amount)
        {
            amount = clamp(amount, 0.0, 1.0);
            return amount < 0.5 ? 2.0 * amount * amount : 1.0 - 2.0 * (amount - 1.0) * (amount - 1.0);
        }

        // Exact inverse of fogVolumeCurve on [0, 1], used when an alpha-capped sphere or beam overlaps other volumes.
        float fogVolumeCurveInv(float a)
        {
            a = clamp(a, 0.0, 1.0);
            return a < 0.5 ? sqrt(0.5 * a) : 1.0 - sqrt(0.5 * (1.0 - a));
        }

        // Geometric ray intersection [t0, t1] of a block against (eye, d) up to dist; false when missed.
        bool fogVolumeBlockSpan(int o, vec3 eye, vec3 d, float dist, out float t0, out float t1)
        {
            t0 = 0.0;
            t1 = 0.0;
            vec3 boxMin = uFogVolumeData[o].xyz;
            vec3 boxMax = uFogVolumeData[o + 1].xyz;
            vec3 inv = 1.0 / d;
            vec3 a = (boxMin - eye) * inv, b = (boxMax - eye) * inv;
            vec3 lo = min(a, b), hi = max(a, b);
            if (max(max(lo.x, lo.y), max(lo.z, 0.0)) > min(min(hi.x, hi.y), min(hi.z, dist))) return false;
            float near = 0.0, far = dist;
            for (int i = 0; i < 7; i++)
            {
                vec4 p = uFogVolumeData[o + 3 + i];
                float dn = dot(p.xyz, d), s = p.w - dot(p.xyz, eye);
                if (abs(dn) < 1e-6) { if (s <= 0.0) return false; continue; }
                float t = s / dn;
                if (dn < 0.0) near = max(near, t); else far = min(far, t);
            }
            near = min(near, dist);
            if (far <= near) return false;
            t0 = near;
            t1 = far;
            return true;
        }

        // Geometric ray intersection [t0, t1] of a sphere against (eye, d) up to dist; false when missed.
        bool fogVolumeSphereSpan(int o, vec3 eye, vec3 d, float dist, out float t0, out float t1)
        {
            t0 = 0.0;
            t1 = 0.0;
            vec3 m = eye - uFogVolumeData[o].xyz;
            vec4 shape = uFogVolumeData[o + 1];
            float b = dot(m, d), mm = dot(m, m);
            float disc = b * b - (mm - shape.x * shape.x);
            if (disc <= 0.0) return false;
            float root = sqrt(disc);
            float near = clamp(-b - root, 0.0, dist), far = clamp(-b + root, 0.0, dist);
            float farFade = clamp((near - 10000.0) * 0.0001, 0.0, 1.0);
            if (farFade > 0.0)
            {
                float hull = -b - sqrt(max(b * b - (mm - shape.y * shape.y), 0.0));
                vec3 w = eye + d * hull;
                float ss = sin(w.y * 0.004) + 1.0 - (cos(w.z * 0.0008) * cos(w.x * 0.0008) - 1.0);
                far -= ss * farFade * 1000.0;
            }
            if (far <= near) return false;
            t0 = near;
            t1 = far;
            return true;
        }

        // Geometric ray intersection [t0, t1] of a capped cylinder beam against (eye, d) up to dist; false when missed.
        bool fogVolumeBeamSpan(int o, vec3 eye, vec3 d, float dist, out float t0, out float t1, out float e0nd, out float e1nd)
        {
            t0 = 0.0;
            t1 = 0.0;
            e0nd = 0.0;
            e1nd = 0.0;
            vec3 start = uFogVolumeData[o].xyz - eye;
            vec4 axis = uFogVolumeData[o + 1];
            vec4 shape = uFogVolumeData[o + 2];
            vec3 m = -start;
            float md = dot(m, axis.xyz), nd = dot(d, axis.xyz), mn = dot(m, d);
            float a = max(1.0 - nd * nd, 1e-7);
            float c = dot(m, m) - shape.x * shape.x - md * md;
            float b = mn - nd * md;
            float disc = b * b - a * c;
            if (disc <= 0.0) return false;
            float root = sqrt(disc);
            float near = clamp((-b - root) / a, 0.0, dist), far = clamp((-b + root) / a, 0.0, dist);
            if (abs(nd) < 1e-7) nd = nd < 0.0 ? -1e-7 : 1e-7;
            float e0 = dot(axis.xyz, start) / nd, e1 = dot(axis.xyz, start + axis.xyz * axis.w) / nd;
            near = max(near, nd > 0.0 ? e0 : e1);
            far = min(far, nd < 0.0 ? e0 : e1);
            if (far <= near) return false;
            t0 = near;
            t1 = far;
            e0nd = e0 * nd;
            e1nd = e1 * nd;
            return true;
        }

        // Soft edge weight of a block evaluated at distance tMid along (eye, d), with far-distance blur at tRef.
        float fogVolumeBlockEdge(int o, vec3 eye, vec3 d, float tMid, float tRef)
        {
            float edgeBlur = uFogVolumeData[o + 1].w * clamp(1.0 / (tRef * 0.00006), 0.0, 1.0);
            vec3 middle = eye + d * tMid;
            float edge = 1.0;
            for (int i = 0; i < 7; i++)
            {
                vec4 p = uFogVolumeData[o + 3 + i];
                edge *= clamp((p.w - dot(p.xyz, middle)) * edgeBlur, 0.0, 1.0);
            }
            return edge * (1.0 + abs(d.y) * 0.9);
        }

        // A block (fog_planes_fs) seen along the unit ray d from the eye to a point dist away: (colour, alpha) to blend over the scene.
        vec4 fogVolumeBlock(int o, vec3 eye, vec3 d, float dist)
        {
            float near, far;
            if (!fogVolumeBlockSpan(o, eye, d, dist, near, far)) return vec4(0.0);
            vec4 colourDensity = uFogVolumeData[o + 2];
            float edge = fogVolumeBlockEdge(o, eye, d, (far + near) * 0.5, far);
            float alpha = fogVolumeCurve((far - near) * colourDensity.a * edge);
            vec4 fog = vec4(colourDensity.rgb * uFogVolumeEye.w, alpha);
            #ifdef FOG_VOLUME_SHADOW
            fogLight = fogVolumeLight(d, near, far, colourDensity.a);   // Meitou light shafts: the sun shadowed along the visible path (LightShaftShaders.FogVolumeShadow)
            #ifndef FOG_VOLUME_DELTA
            fog.rgb *= fogLight;
            #endif
            #endif
            fogFront = near;
            if (near == 0.0 || uAtmoVolume.x > 0.5) return fog;
            // The eye outside (non-volumetric haze): far volumes give way to the haze at their near side, then the weather's fog over it.
            float toHaze = uAtmoHaze.x > 0.5 ? clamp((near - 12000.0) * 0.0001, 0.0, 1.0) : 0.0;
            vec4 r = fog;
            if (toHaze > 0.0)
            {
                float level = clamp((near - uAtmoHaze.y) / max(uAtmoHaze.z - uAtmoHaze.y, 1.0), 0.0, 1.0);
                level = min(level * uAtmoAltitude.y, 1.0);
                vec4 haze = vec4(mix(hazeTarget(d * near), uAtmoHazeCloud.rgb, uAtmoHazeCloud.a), level * alpha);
                r = mix(fog, clamp(haze, 0.0, 4.0), toHaze);
            }
            float global = uAtmoFog.z > 0.0 ? fogVolumeCurve(near * uAtmoHaze.w) * uAtmoFog.z : 0.0;
            r = mix(r, vec4(uAtmoFogColour, global), global);
            r.a = clamp(r.a + global, 0.0, 1.0) * alpha;
            return r;
        }

        // A sphere (fog_sphere_fs): the path through it, its far end pulled in by a slow pattern once its near side is beyond 10000.
        vec4 fogVolumeSphere(int o, vec3 eye, vec3 d, float dist)
        {
            float t0, t1;
            if (!fogVolumeSphereSpan(o, eye, d, dist, t0, t1)) return vec4(0.0);
            fogFront = t0;
            vec4 shape = uFogVolumeData[o + 1];
            vec4 colourDensity = uFogVolumeData[o + 2];
            #ifdef FOG_VOLUME_SHADOW
            vec4 fog = vec4(colourDensity.rgb * uFogVolumeInfo.y, fogVolumeCurve((t1 - t0) * colourDensity.a) * shape.z);
            fogLight = shape.w < 0.5 ? fogVolumeLight(d, t0, t1, colourDensity.a) : 1.0;   // Meitou light shafts; additive spheres glow of their own
            #ifndef FOG_VOLUME_DELTA
            fog.rgb *= fogLight;
            #endif
            return fog;
            #else
            return vec4(colourDensity.rgb * uFogVolumeInfo.y, fogVolumeCurve((t1 - t0) * colourDensity.a) * shape.z);
            #endif
        }

        // A beam (fog_beam_fs): the path through a cylinder capped at its two ends, faded towards the ends.
        vec4 fogVolumeBeam(int o, vec3 eye, vec3 d, float dist)
        {
            float t0, t1, e0nd, e1nd;
            if (!fogVolumeBeamSpan(o, eye, d, dist, t0, t1, e0nd, e1nd)) return vec4(0.0);
            fogFront = t0;
            vec4 axis = uFogVolumeData[o + 1];
            vec4 shape = uFogVolumeData[o + 2];
            float along = dot(d * ((t0 + t1) * 0.5), axis.xyz);
            float edge = clamp((along - e0nd) * shape.y, 0.0, 1.0) * clamp((e1nd - along) * shape.y, 0.0, 1.0);
            edge = 1.0 - (1.0 - edge) * (1.0 - edge);
            vec4 colourDensity = uFogVolumeData[o + 3];
            #ifdef FOG_VOLUME_SHADOW
            vec4 fog = vec4(colourDensity.rgb * uFogVolumeInfo.y, fogVolumeCurve((t1 - t0) * colourDensity.a * edge) * shape.z);
            fogLight = shape.w < 0.5 ? fogVolumeLight(d, t0, t1, colourDensity.a) : 1.0;   // Meitou light shafts; additive beams glow of their own
            #ifndef FOG_VOLUME_DELTA
            fog.rgb *= fogLight;
            #endif
            return fog;
            #else
            return vec4(colourDensity.rgb * uFogVolumeInfo.y, fogVolumeCurve((t1 - t0) * colourDensity.a * edge) * shape.z);
            #endif
        }

        // Entry-face haze transform for a single block seen from outside (near > 0) during multi-volume integration.
        void fogVolumeBlockHaze(vec3 d, float near, inout vec3 baseRgb, inout vec3 hazeAdd)
        {
            if (near <= 0.0) return;
            if (uAtmoVolume.x > 0.5)
            {
                vec3 hMul, hAdd;
                atmoVolume(d * near, near, hMul, hAdd);
                baseRgb *= hMul;
                hazeAdd += hAdd;
                return;
            }
            float toHaze = uAtmoHaze.x > 0.5 ? clamp((near - 12000.0) * 0.0001, 0.0, 1.0) : 0.0;
            if (toHaze > 0.0)
            {
                vec3 hazeCol = clamp(mix(hazeTarget(d * near), uAtmoHazeCloud.rgb, uAtmoHazeCloud.a), 0.0, 4.0);
                baseRgb *= 1.0 - toHaze;
                hazeAdd = hazeAdd * (1.0 - toHaze) + hazeCol * toHaze;
            }
            float global = uAtmoFog.z > 0.0 ? fogVolumeCurve(near * uAtmoHaze.w) * uAtmoFog.z : 0.0;
            if (global > 0.0)
            {
                baseRgb *= 1.0 - global;
                hazeAdd = hazeAdd * (1.0 - global) + uAtmoFogColour * global;
            }
        }

        // Single-volume accumulation (exact original Kenshi behaviour when only one volume intersects the ray).
        void fogVolumeSingle(int o, int type, vec3 eye, vec3 d, float dist, out vec3 add, out float trans)
        {
            add = vec3(0.0);
            trans = 1.0;
            fogFront = 0.0;
            if (type == 1)
            {
                vec4 f = fogVolumeBlock(o, eye, d, dist);
                if (f.a <= 0.0) return;
                vec3 rgb = f.rgb;
                #ifdef FOG_VOLUME_DELTA
                vec3 rgbLit = f.rgb * fogLight;
                #endif
                if (fogFront > 0.0 && uAtmoVolume.x > 0.5)
                {
                    vec3 hMul, hAdd;
                    atmoVolume(d * fogFront, fogFront, hMul, hAdd);
                    rgb = rgb * hMul + hAdd;
                    #ifdef FOG_VOLUME_DELTA
                    rgbLit = rgbLit * hMul + hAdd;
                    #endif
                }
                #ifdef FOG_VOLUME_DELTA
                fogAddLit = rgbLit * f.a;
                #endif
                add = rgb * f.a;
                trans = 1.0 - f.a;
                return;
            }
            vec4 f;
            float additive;
            if (type == 2) { f = fogVolumeSphere(o, eye, d, dist); additive = uFogVolumeData[o + 1].w; }
            else { f = fogVolumeBeam(o, eye, d, dist); additive = uFogVolumeData[o + 2].w; }
            if (f.a <= 0.0) return;
            vec3 rgb = f.rgb;
            #ifdef FOG_VOLUME_DELTA
            vec3 rgbLit = f.rgb * fogLight;
            #endif
            if (fogFront > 0.0 && uAtmoParams.x > 0.5)
            {
                vec3 hMul, hAdd;
                atmoApplyCoefficients(eye, eye + d * fogFront, hMul, hAdd);
                if (additive > 0.5)
                {
                    rgb *= hMul;
                    #ifdef FOG_VOLUME_DELTA
                    rgbLit *= hMul;
                    #endif
                }
                else
                {
                    rgb = rgb * hMul + hAdd;
                    #ifdef FOG_VOLUME_DELTA
                    rgbLit = rgbLit * hMul + hAdd;
                    #endif
                }
            }
            #ifdef FOG_VOLUME_DELTA
            fogAddLit = rgbLit * f.a;
            #endif
            if (additive > 0.5) add = rgb * f.a;
            else { add = rgb * f.a; trans = 1.0 - f.a; }
        }

        // Every volume in view along d to a point dist away, as one affine map of the colour behind them: colour * trans + add.
        // Single-volume rays keep the exact original shader. Multi-volume rays (e.g. overlapping Swamp blocks or Arach cylinder+block)
        // integrate front-to-back across elementary ray intervals without local arrays: overlapping densities add and mix by local optical
        // rate, and integration terminates as soon as cumulative optical thickness reaches 1.0 so hidden surfaces behind opaque fog can
        // never punch inverted silhouettes through a thinner overlapping volume or pop when culled or re-sorted.
        void fogVolumesAccumulate(vec3 eye, vec3 d, float dist, out vec3 add, out float trans)
        {
            add = vec3(0.0);
            trans = 1.0;
            #ifdef FOG_VOLUME_DELTA
            fogAddLit = vec3(0.0);
            #endif
            int used = int(uFogVolumeInfo.x);
            if (used <= 0) return;
            // The game's depth never exceeds its far clip D (the sky is at D): so a volume beyond D adds nothing (FogVolumes leaves those out).
            dist = min(dist, uAtmoFog.w);

            // Pass 1: count hitting volumes and track earliest entry. Most rays hit 0 or 1 volume and skip the multi-volume sweep.
            // The first four hit are kept with their spans: a sweep over no more than that tests no volume again.
            int hits = 0, firstO = 0, firstType = 0;
            ivec4 hitAt = ivec4(0);
            vec4 hitFrom = vec4(0.0), hitTo = vec4(0.0);
            float tMin = dist;
            int o = 0;
            while (o < used)
            {
                int type = int(uFogVolumeData[o].w);
                float t0, t1, e0, e1;
                bool hit = false;
                int step = 0;
                if (type == 1) { hit = fogVolumeBlockSpan(o, eye, d, dist, t0, t1); step = 10; }
                else if (type == 2) { hit = fogVolumeSphereSpan(o, eye, d, dist, t0, t1); step = 3; }
                else if (type == 3) { hit = fogVolumeBeamSpan(o, eye, d, dist, t0, t1, e0, e1); step = 4; }
                else break;
                if (hit)
                {
                    if (hits == 0) { firstO = o; firstType = type; }
                    if (hits < 4) { hitAt[hits] = o; hitFrom[hits] = t0; hitTo[hits] = t1; }
                    hits++;
                    tMin = min(tMin, t0);
                }
                o += step;
            }
            if (hits == 0) return;
            if (hits == 1)
            {
                fogVolumeSingle(firstO, firstType, eye, d, dist, add, trans);
                return;
            }

            // Pass 2: front-to-back ray-interval sweep across overlapping volumes (zero local arrays for Metal register pressure).
            bool kept = hits <= 4;
            float tCur = tMin;
            float tau = 0.0;
            for (int seg = 0; seg < 16; seg++)
            {
                if (tCur >= dist - 1e-3 || tau >= 1.0) break;

                // Find next interval boundary tNext > tCur and root-sum-square upper-bound rate across volumes active at tCur.
                // Kenshi's fogVolumeCurve(x) is quadratic (2x^2) near 0, so combining overlapping rates by sqrt(sum(r_i^2)) preserves
                // original visibility distance (instead of doubling opacity where 4 Swamp blocks overlap) while staying >= max(r_i)
                // so FogVolumes.HideDistance remains strictly conservative.
                float tNext = dist;
                float rawRateSq = 0.0;
                o = 0;
                for (int v = 0; kept ? v < hits : o < used; v++)
                {
                    if (kept) o = hitAt[v];
                    int type = int(uFogVolumeData[o].w);
                    float t0, t1, e0, e1;
                    bool hit = false;
                    int step = 0;
                    if (kept) { hit = true; t0 = hitFrom[v]; t1 = hitTo[v]; }
                    else if (type == 1) { hit = fogVolumeBlockSpan(o, eye, d, dist, t0, t1); step = 10; }
                    else if (type == 2) { hit = fogVolumeSphereSpan(o, eye, d, dist, t0, t1); step = 3; }
                    else if (type == 3) { hit = fogVolumeBeamSpan(o, eye, d, dist, t0, t1, e0, e1); step = 4; }
                    else break;
                    if (hit)
                    {
                        if (t0 > tCur + 1e-3) tNext = min(tNext, t0);
                        if (t1 > tCur + 1e-3) tNext = min(tNext, t1);
                        if (t0 <= tCur + 1e-3 && t1 > tCur + 1e-3)
                        {
                            float r = 0.0;
                            if (type == 1) r = uFogVolumeData[o + 2].a;
                            else if (type == 2 && uFogVolumeData[o + 1].w < 0.5) r = uFogVolumeData[o + 2].a * uFogVolumeData[o + 1].z;
                            else if (type == 3 && uFogVolumeData[o + 2].w < 0.5) r = uFogVolumeData[o + 3].a * uFogVolumeData[o + 2].z;
                            rawRateSq += r * r;
                        }
                    }
                    o += step;
                }
                float rawRate = sqrt(rawRateSq);

                // Cap each step at the saturation distance of rawRate so edge/shadow evaluation is bit-identical for any depth past opacity.
                float tStep = tNext;
                if (seg < 12 && rawRate > 1e-7)
                {
                    float tSat = tCur + max((1.0 - tau) / rawRate, 1.0);
                    tStep = min(tNext, tSat);
                }
                float segLen = tStep - tCur;
                if (segLen <= 1e-4) { tCur = tNext; continue; }
                float tMid = 0.5 * (tCur + tStep);

                // Accumulate quadratic-rate-weighted colours of every volume covering [tCur, tStep].
                float rateSqSum = 0.0;
                vec3 baseSum = vec3(0.0);
                vec3 hazeSum = vec3(0.0);
                vec3 addGlow = vec3(0.0);
                o = 0;
                for (int v = 0; kept ? v < hits : o < used; v++)
                {
                    if (kept) o = hitAt[v];
                    int type = int(uFogVolumeData[o].w);
                    float t0, t1, e0nd, e1nd;
                    bool hit = false;
                    int step = 0;
                    if (type == 3) { hit = fogVolumeBeamSpan(o, eye, d, dist, t0, t1, e0nd, e1nd); step = 4; }
                    else if (kept) { hit = true; t0 = hitFrom[v]; t1 = hitTo[v]; }
                    else if (type == 1) { hit = fogVolumeBlockSpan(o, eye, d, dist, t0, t1); step = 10; }
                    else if (type == 2) { hit = fogVolumeSphereSpan(o, eye, d, dist, t0, t1); step = 3; }
                    else break;

                    if (hit && t0 <= tCur + 1e-3 && t1 >= tStep - 1e-3)
                    {
                        if (type == 1)
                        {
                            vec4 colourDensity = uFogVolumeData[o + 2];
                            float edge = fogVolumeBlockEdge(o, eye, d, tMid, tStep);
                            float rate = colourDensity.a * edge;
                            if (rate > 0.0)
                            {
                                vec3 baseRgb = colourDensity.rgb * uFogVolumeEye.w;
                                vec3 hazeAdd = vec3(0.0);
                                fogVolumeBlockHaze(d, t0, baseRgb, hazeAdd);
                                float w = rate * rate;
                                rateSqSum += w;
                                baseSum += baseRgb * w;
                                hazeSum += hazeAdd * w;
                            }
                        }
                        else if (type == 2)
                        {
                            vec4 shape = uFogVolumeData[o + 1];
                            vec4 colourDensity = uFogVolumeData[o + 2];
                            vec3 baseRgb = colourDensity.rgb * uFogVolumeInfo.y;
                            vec3 hazeAdd = vec3(0.0);
                            if (t0 > 0.0 && uAtmoParams.x > 0.5)
                            {
                                vec3 hMul, hAdd;
                                atmoApplyCoefficients(eye, eye + d * t0, hMul, hAdd);
                                baseRgb *= hMul;
                                if (shape.w < 0.5) hazeAdd += hAdd;
                            }
                            if (shape.w > 0.5)
                            {
                                float fullA = fogVolumeCurve((t1 - t0) * colourDensity.a) * shape.z;
                                addGlow += baseRgb * (fullA * segLen / max(t1 - t0, 1e-4));
                            }
                            else
                            {
                                float rate = colourDensity.a;
                                if (shape.z < 0.999)
                                    rate = fogVolumeCurveInv(fogVolumeCurve((t1 - t0) * rate) * shape.z) / max(t1 - t0, 1e-4);
                                if (rate > 0.0)
                                {
                                    float w = rate * rate;
                                    rateSqSum += w;
                                    baseSum += baseRgb * w;
                                    hazeSum += hazeAdd * w;
                                }
                            }
                        }
                        else
                        {
                            vec4 axis = uFogVolumeData[o + 1];
                            vec4 shape = uFogVolumeData[o + 2];
                            vec4 colourDensity = uFogVolumeData[o + 3];
                            float along = dot(d * tMid, axis.xyz);
                            float edge = clamp((along - e0nd) * shape.y, 0.0, 1.0) * clamp((e1nd - along) * shape.y, 0.0, 1.0);
                            edge = 1.0 - (1.0 - edge) * (1.0 - edge);
                            vec3 baseRgb = colourDensity.rgb * uFogVolumeInfo.y;
                            vec3 hazeAdd = vec3(0.0);
                            if (t0 > 0.0 && uAtmoParams.x > 0.5)
                            {
                                vec3 hMul, hAdd;
                                atmoApplyCoefficients(eye, eye + d * t0, hMul, hAdd);
                                baseRgb *= hMul;
                                if (shape.w < 0.5) hazeAdd += hAdd;
                            }
                            if (shape.w > 0.5)
                            {
                                float fullA = fogVolumeCurve((t1 - t0) * colourDensity.a * edge) * shape.z;
                                addGlow += baseRgb * (fullA * segLen / max(t1 - t0, 1e-4));
                            }
                            else
                            {
                                float rate = colourDensity.a * edge;
                                if (shape.z < 0.999)
                                    rate = fogVolumeCurveInv(fogVolumeCurve((t1 - t0) * rate) * shape.z) / max(t1 - t0, 1e-4);
                                if (rate > 0.0)
                                {
                                    float w = rate * rate;
                                    rateSqSum += w;
                                    baseSum += baseRgb * w;
                                    hazeSum += hazeAdd * w;
                                }
                            }
                        }
                    }
                    o += step;
                }

                float t0Trans = 1.0 - fogVolumeCurve(tau);
                if (rateSqSum > 0.0)
                {
                    float rateEff = sqrt(rateSqSum);
                    float tau1 = min(tau + segLen * rateEff, 1.0);
                    float t1Trans = 1.0 - fogVolumeCurve(tau1);
                    float dAlpha = t0Trans - t1Trans;
                    float invWeight = 1.0 / rateSqSum;
                    vec3 segUnlit = (baseSum + hazeSum) * invWeight;
                    #ifdef FOG_VOLUME_SHADOW
                    float segLight = fogVolumeLight(d, tCur, tStep, rateEff);
                    vec3 segLit = (baseSum * segLight + hazeSum) * invWeight;
                    #ifdef FOG_VOLUME_DELTA
                    add += segUnlit * dAlpha;
                    fogAddLit += segLit * dAlpha;
                    #else
                    add += segLit * dAlpha;
                    #endif
                    #else
                    add += segUnlit * dAlpha;
                    #endif
                    tau = tau1;
                    trans = t1Trans;
                }
                if (any(greaterThan(addGlow, vec3(0.0))))
                {
                    float midTrans = 0.5 * (t0Trans + trans);
                    add += addGlow * midTrans;
                    #ifdef FOG_VOLUME_DELTA
                    fogAddLit += addGlow * midTrans;
                    #endif
                }
                tCur = tStep;
            }
        }
        // The share of what is behind the volumes that shows through them (SSAO's air visibility).
        float fogVolumesTransmittance(vec3 eye, vec3 d, float dist)
        {
            vec3 add;
            float trans;
            fogVolumesAccumulate(eye, d, dist, add, trans);
            return trans;
        }
        """;
}