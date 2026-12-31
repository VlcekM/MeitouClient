using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Meitou.Data.World;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Objects;
using Meitou.Game.Rendering.Shadows;
using Meitou.Game.Rendering.Sky;
using Meitou.Game.Rendering.Terrain;

namespace Meitou.Game.Rendering.Foliage;

/// <summary>
/// The foliage shaders (docs/render-foliage.md).
/// <list type="bullet">
/// <item>Meshes (trees, bushes, rocks): the viewer's shared mesh shaders (<see cref="Shaders"/>, so lighting and the atmosphere
/// follow whatever is added there) given a per-instance model matrix (attributes 7 to 10, divisor 1) whose row 0 w carries the
/// distance fade (a dither threshold, 2 = fully visible), and an alpha-to-coverage output for the cut-out leaves.</item>
/// <item>Grass: quads built from <c>gl_VertexID</c> around per-blade instances, with Kenshi's grass shader rules (foliage.hlsl):
/// the top edge sways along X by <c>sin(time + x × frequency)</c>, the blade sinks into the ground over the last fifth of its
/// range, the cut-out is diffuse alpha 0.6, the colour is the sprite times the colour map, the normal is straight up.</item>
/// </list>
/// </summary>
static class FoliageShaders
{
    /// <summary>
    /// The first attribute location of the per-instance model matrix (rows at 7 to 10, divisor 1).
    /// </summary>
    public const int InstanceLocation = 7;

    /// <summary>
    /// Builds an instanced non-skinned foliage vertex stage sharing a single <c>invariant gl_Position</c> expression across Colour, Equal, Prepass
    /// and shadow Depth passes so <c>DepthFunction.Equal</c> stays bit-exact and future transform changes update every stage at once.
    /// </summary>
    static string BuildMeshVertex(bool worldAndFade, bool normalAndColour, bool tangentAndWet)
    {
        var sb = new System.Text.StringBuilder(768);
        sb.Append("""
            #version 330 core
            layout(location = 0) in vec3 aPosition;

            """);
        if (normalAndColour) sb.Append("layout(location = 1) in vec3 aNormal;\n");
        sb.Append("layout(location = 2) in vec2 aUv;\n");
        if (tangentAndWet) sb.Append("layout(location = 3) in vec4 aTangent;\n");
        if (normalAndColour) sb.Append("layout(location = 4) in vec4 aColour;\n");
        sb.Append("""
            layout(location = 7) in vec4 aInstance0;
            layout(location = 8) in vec4 aInstance1;
            layout(location = 9) in vec4 aInstance2;
            layout(location = 10) in vec4 aInstance3;

            uniform mat4 uViewProjection;
            uniform vec3 uEye;

            """);
        if (worldAndFade) sb.Append("out vec3 vWorld;\n");
        if (normalAndColour) sb.Append("out vec3 vNormal;\n");
        if (tangentAndWet) sb.Append("out vec4 vTangent;\n");
        sb.Append("out vec2 vUv;\n");
        if (normalAndColour) sb.Append("out vec4 vColour;\n");
        if (worldAndFade) sb.Append("out float vFade;\n");
        if (tangentAndWet) sb.Append("out vec3 vWetPos;\n");
        sb.Append("""

            invariant gl_Position;
            void main()
            {
                mat4 uModel = mat4(vec4(aInstance0.xyz, 0.0), vec4(aInstance1.xyz, 0.0), vec4(aInstance2.xyz, 0.0), vec4(aInstance3.xyz, 1.0));
                mat3 n = mat3(uModel);
            """);
        if (worldAndFade || tangentAndWet)
            sb.Append("\n    vec3 rotated = n * aPosition;");
        if (worldAndFade)
            sb.Append("\n    vWorld = rotated + aInstance3.xyz;");
        if (normalAndColour)
            sb.Append("\n    vNormal = n * aNormal;");
        if (tangentAndWet)
            sb.Append("\n    vTangent = vec4(n * aTangent.xyz, aTangent.w);");
        sb.Append("\n    vUv = aUv;");
        if (normalAndColour)
            sb.Append("\n    vColour = aColour;");
        if (worldAndFade)
            sb.Append("\n    vFade = aInstance0.w;");
        if (tangentAndWet)
            sb.Append("""

                // The vertex less the instance's origin, in the world's axes, moved by a few units the origin picks: where the wet world's drops sit
                // (AtmosphereShaders wetFoliage), the same place on the leaf wherever it sways.
                vWetPos = rotated + fract(aInstance3.xyz * 0.371) * 7.0;
            """);
        sb.Append("""

                // Projected relative to the eye (docs/renderer-native.md "Render origin"): the instance's origin less the eye, exact, where the world
                // position at tens of thousands of units steps by 0.004 and a swaying leaf near the camera shook with it.
                gl_Position = uViewProjection * vec4(mat3(uModel) * aPosition + (aInstance3.xyz - uEye), 1.0);
            }
            """);
        return sb.ToString();
    }

    /// <summary>
    /// Dedicated non-skinned instanced foliage vertex stage: reads mesh attributes at locations 0 to 4 and the per-instance model matrix rows at
    /// locations 7 to 10 (row 0 w carries the distance fade), with <c>invariant gl_Position</c> shared across Prepass, Equal and Colour.
    /// </summary>
    public static string MeshVertex() => BuildMeshVertex(worldAndFade: true, normalAndColour: true, tangentAndWet: true);

    /// <summary>
    /// Lean instanced foliage depth vertex stage for shadow cascades (<see cref="ShadowShaders.MeshDepthFragment"/> reads only <c>vUv</c>):
    /// reads only <c>aPosition</c> (location 0), <c>aUv</c> (location 2) and the per-instance rows (locations 7 to 10).
    /// </summary>
    public static string MeshDepthVertex() => BuildMeshVertex(worldAndFade: false, normalAndColour: false, tangentAndWet: false);

    /// <summary>
    /// Lean instanced foliage prepass vertex stage: drops <c>aTangent</c> and <c>vWetPos</c>, and with <paramref name="lean"/> (non-triplanar,
    /// non-dual cut-out cards) also drops <c>aNormal</c> and <c>aColour</c> so only <c>aPosition</c>, <c>aUv</c> and the instance rows are fetched.
    /// </summary>
    public static string MeshPrepassVertex(bool lean = false) => BuildMeshVertex(worldAndFade: true, normalAndColour: !lean, tangentAndWet: false);

    /// <summary>
    /// Lean depth prepass fragment stage for non-triplanar, non-dual cut-out leaves: omits <c>vNormal</c>, <c>vColour</c>, triplanar projection
    /// and dual-map blending so <see cref="MeshPrepassVertex"/> (<c>lean: true</c>) only fetches position and UV.
    /// </summary>
    public static string MeshPrepassLeafFragment() => MeshPrepassFragment(lean: true);

    /// <summary>
    /// The depth prepass's fragment stage (<see cref="FoliagePrepass"/>): only what decides whether a fragment is seen, no lighting. The fade dither
    /// and the cut-out's hard alpha test are those of <see cref="MeshFragment"/>, on the same interpolants and samples (the colour pass has neither
    /// and tests depth EQUAL, so this is the one visibility test). With <paramref name="lean"/> (non-triplanar, non-dual cut-out leaves), omits
    /// <c>vNormal</c>, <c>vColour</c>, triplanar projection and dual-map blending. Only normal-map alpha (<c>uAlphaSource</c> 2) is handled, which is
    /// all the foliage meshes use.
    /// </summary>
    public static string MeshPrepassFragment(bool lean = false) => $$"""
        #version 330 core
        in vec3 vWorld;
        {{(lean ? "" : "in vec3 vNormal;\nin vec4 vColour;\n")}}in vec2 vUv;
        in float vFade;
        uniform sampler2D uNormal;
        {{(lean ? "" : "uniform sampler2D uNormal2;\nuniform bool uHasDual;\nuniform bool uTriplanar;\nuniform float uTriplanarScale;\n")}}uniform bool uHasNormal;
        uniform vec2 uTile;
        uniform int uAlphaSource;
        uniform float uAlphaThreshold;
        uniform vec3 uEye;
        uniform vec4 uFoliageNear;
        float foliageDither() { return fract(52.9829189 * fract(dot(gl_FragCoord.xy, vec2(0.06711056, 0.00583715)))); }
        {{(lean ? "" : """
        vec4 sampleMap(sampler2D map, vec2 uv, vec3 n)
        {
            if (!uTriplanar) return texture(map, uv);
            vec3 w = abs(normalize(n));
            w /= (w.x + w.y + w.z);
            vec3 p = vWorld * uTriplanarScale;
            return texture(map, p.zy * uTile) * w.x + texture(map, p.xz * uTile) * w.y + texture(map, p.xy * uTile) * w.z;
        }
        """ + "\n")}}void main()
        {
            if (vFade < 1.0 && foliageDither() >= vFade) discard;
        {{NearFadeTest}}    if (uAlphaThreshold > 0.0 && uAlphaSource == 2 && uHasNormal)
            {
        {{(lean ? """
                if (texture(uNormal, vUv * uTile).a < uAlphaThreshold) discard;
        """ : """
                vec3 n = normalize(vNormal);
                vec2 uv = vUv * uTile;
                float blend = uHasDual ? 1.0 - vColour.a : 0.0;
                vec4 nm = sampleMap(uNormal, uv, n);
                if (uHasDual) nm = mix(nm, sampleMap(uNormal2, uv, n), blend);
                if (nm.a < uAlphaThreshold) discard;
        """)}}    }
        }
        """;

    /// <summary>
    /// The shared mesh fragment stage (<see cref="Shaders.MeshFragment"/>) for foliage: the fade dither, the cut-out as a hard test or, with alpha
    /// to coverage, a one-pixel ramp around the threshold, and resolved GI for solid opaque non-leaf foliage (<paramref name="leafCard"/> false)
    /// so trunks, bones and rocks match the terrain's local GI occlusion and solid shadow-receiver rules even when ground blending is omitted.
    /// </summary>
    /// <param name="solid">For fully visible instances of a material without a cut-out: no <c>discard</c> in the program (the depth test runs before
    /// it).</param>
    /// <param name="groundBlend">True to include terrain-object ground blending; false to compile without ground-band samplers.</param>
    /// <param name="leafCard">True for leaf cards and water reflections (in-shader probe reads without visibility testing and <c>atmoReceiver = 2</c>);
    /// false for solid opaque non-leaf foliage (resolved GI, solid receiver). Defaults to <c>!groundBlend</c> for backwards compatibility.</param>
    public static string MeshFragment(bool solid = false, bool groundBlend = true, bool? leafCard = null)
    {
        bool card = leafCard ?? !groundBlend;
        string f = Shaders.MeshFragment;
        string giDefines = !card
            ? "#define OBJ_WORLD_ONLY"
            : "// Foliage cards read the probes without the visibility test (docs/render-gi.md \"Cheaper reads\"): half the fetches, over its overdraw.\n"
              + "#define GI_NO_VISIBILITY\n#define OBJ_WORLD_ONLY";
        f = Replace(f, @"#version\s+330\s+core", $$"""
            #version 330 core
            {{giDefines}}
            in float vFade;
            in vec3 vWetPos;
            uniform bool uCoverage;      // alpha to coverage (multisampled target): the cut-out edge becomes the coverage
            uniform vec4 uFoliageNear;
            float foliageDither() { return fract(52.9829189 * fract(dot(gl_FragCoord.xy, vec2(0.06711056, 0.00583715)))); }
            """, required: true);
        if (!solid)
            f = Replace(f, @"void\s+main\s*\(\s*\)\s*\{", """
            void main()
            {
                if (vFade < 1.0 && foliageDither() >= vFade) discard;
            """ + NearFadeTest, required: true);
        // Opaque foliage trunks, logs, rocks and junk blend into the ground; leaves and cut-out foliage (MeshSurface.Foliage) stay untouched.
        const string groundBlendLines = @"bool\s+groundBlendOn\s*=\s*\(uSurface\s*&\s*\(1u\s*\|\s*16u\)\)\s*!=\s*0u\s*&&\s*!inside\s*&&"
            + @"\s*!giInterior\s*;\s*float\s+groundBlendBand\s*=\s*TOB_HEIGHT\s*;";
        f = Replace(f, groundBlendLines,
            "bool groundBlendOn = (uSurface & 2u) == 0u && !inside && !giInterior;\n"
            + "                uint fbCode = (uSurface >> 24u) & 255u;\n"
            + "                float groundBlendBand = fbCode > 0u ? float(fbCode) * (1.0 / 16.0)\n"
            + "                    : (uAlphaThreshold > 0.0 ? min(1.5, TOB_HEIGHT) : TOB_HEIGHT);",
            required: true);
        // The wet world (Meitou): the drops' glints on the leaves, over the game's wetness as it is.
        f = Replace(f, @"glossLit\s*=\s*wetSurface\.a\s*;", """
            glossLit = wetSurface.a;
            #ifndef NO_WET_WORLD
            if (uWetWorld > 0.5 && uFogDistance > 0.0)
                wetFoliage(vWetPos, max(length(dFdx(vWetPos)), length(dFdy(vWetPos))), n, uWeatherWet.x, uWeatherWet.y, normalize(uLightDir), n, albedo, glossLit);
            #endif
            """, required: true);
        // The cut-out: a hard test, or with alpha to coverage a one-pixel ramp around the threshold. (The solid variant has none: its materials have
        // no cut-out.)
        f = Replace(f, @"if\s*\(\s*uAlphaThreshold\s*>\s*0\.0\s*&&\s*alpha\s*<\s*uAlphaThreshold\s*\)\s*discard\s*;",
            solid ? "float foliageCoverage = 1.0;" : """
            float foliageCoverage = 1.0;
            if (uAlphaThreshold > 0.0)
            {
                if (uCoverage)
                {
                    foliageCoverage = clamp((alpha - uAlphaThreshold) / max(fwidth(alpha), 1e-4) + 0.5, 0.0, 1.0);
                    if (foliageCoverage <= 0.0) discard;
                }
                else if (alpha < uAlphaThreshold) discard;
            }
            """, required: true);
        f = Replace(f, @"fragColour\s*=\s*vec4\s*\(\s*colour\s*,\s*1\.0\s*\)\s*;", "fragColour = vec4(colour, foliageCoverage);", required: false);
        if (card)
        {
            f = Replace(f, @"if\s*\(\s*uFogDistance\s*>\s*0\.0\s*&&\s*uAtmoParams\.x\s*>\s*0\.5\s*\)\s*colour\s*=\s*kenshiLight",
                "atmoReceiver = 2;\n            if (uFogDistance > 0.0 && uAtmoParams.x > 0.5) colour = kenshiLight", required: true);
        }
        return f;
    }

    /// <summary>
    /// The near fade's test (<see cref="FoliageNearFade"/>), at the top of the full mesh fragment stages (<c>vFade</c>, <c>vWorld</c>, <c>uEye</c>,
    /// <c>uFoliageNear</c>, <c>foliageDither</c>): a marked instance's fragment is kept where the pattern is under the largest of its distance's
    /// share (whole from the reach on), its angle's (whole outside the outer angle) and <see cref="FoliageNearFade.MinOpacity"/>. The pattern is the
    /// fade's, which never moves.
    /// </summary>
    static readonly string NearFadeTest = $$"""

                if (vFade > 1.1 && vFade < 1.4 && uFoliageNear.w > 0.0)
                {
                    vec3 nearRay = vWorld - uEye;
                    float nearDistance = max(length(nearRay), 1e-3);
                    float nearDepth = smoothstep((1.0 - {{F(FoliageNearFade.DepthBand)}}) * uFoliageNear.w, uFoliageNear.w, nearDistance);
                    float nearSide = 1.0 - smoothstep({{F(MathF.Cos(FoliageNearFade.OuterAngle))}}, {{F(MathF.Cos(FoliageNearFade.InnerAngle))}},
                        dot(nearRay, uFoliageNear.xyz) / nearDistance);
                    if (foliageDither() >= max(max(nearDepth, nearSide), {{F(FoliageNearFade.MinOpacity)}})) discard;
                }

        """;

    /// <summary>
    /// <paramref name="v"/> as a GLSL float literal.
    /// </summary>
    static string F(float v) => v.ToString("0.0######", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// Shared interactive grass bend lookup and top-vertex arc offset (<see cref="FoliageGrassBend"/>), used by both <see cref="GrassVertex"/> and
    /// <see cref="GrassMotionVertex"/> so colour, depth-first and temporal motion passes compute identical blade motion.
    /// </summary>
    const string GrassBendFunctions = """

        uniform vec4 uGrassBendWindow;           // xy = world centre, zw = toroidal centre UV
        uniform vec4 uGrassBendParams;           // x = half reach (0 = off/idle), y = 1 / span, z = 1 / fadeBand
        uniform sampler2D uGrassBendMap;         // rg = current bend, ba = previous frame bend
        vec4 sampleGrassBend(vec2 rootXz)
        {
            if (uGrassBendParams.x <= 0.0) return vec4(0.0);
            vec2 rel = rootXz - uGrassBendWindow.xy;
            float edge = max(abs(rel.x), abs(rel.y));
            if (edge >= uGrassBendParams.x) return vec4(0.0);
            float fade = clamp((uGrassBendParams.x - edge) * uGrassBendParams.z, 0.0, 1.0);
            vec2 uv = rel * uGrassBendParams.y + uGrassBendWindow.zw;
            return textureLod(uGrassBendMap, uv, 0.0) * fade;
        }
        vec3 grassTopOffset(vec2 rootXz, float height, float phase, vec2 bend)
        {
            float bendLen2 = dot(bend, bend);
            float bendAmt = bendLen2 > 1e-6 ? min(sqrt(bendLen2), 1.0) : 0.0;
            vec3 delta = vec3(uSway * sin(phase + rootXz.x * uFrequency) * (1.0 - 0.7 * bendAmt), 0.0, 0.0);
            if (bendLen2 > 1e-6)
            {
                vec2 dir = bend / sqrt(bendLen2);
                float capped = min(height, 18.0);
                delta.xz += dir * (capped * 0.85 * bendAmt);
                delta.y -= capped * (0.55 * bendAmt * bendAmt);
            }
            return delta;
        }

        """;

    /// <summary>
    /// The blades' vertex stage: quads built from <c>gl_VertexID</c> around each blade instance (two at right angles with <c>uCross</c>), the top
    /// edge swaying along X and parting away from nearby bodies (<see cref="FoliageGrassBend"/>), the blade sinking into the ground over the last
    /// fifth of the range, and the aerial perspective per vertex.
    /// </summary>
    /// <remarks>The aerial perspective is linear in the colour (<c>atmoApply</c> mixes), so it is evaluated per vertex as a multiply and an add:
    /// grass covers much of the screen.</remarks>
    public static readonly string GrassVertex = "#version 330 core\n" + AtmosphereShaders.Functions + """
        layout(location = 0) in vec4 aBlade;     // page-local UNORM16 (x, y, z) and packed UNORM8 (scale | yaw << 8) in w
        uniform mat4 uViewProjection;
        uniform vec4 uSize;                      // min width, max width, min height, max height
        uniform vec4 uPageBounds;                // x0, yMin, z0, yMax - yMin
        uniform float uPageSize;                 // page side in world units
        uniform bool uCross;                     // CROSSQUADS: two quads at right angles
        uniform float uTime;                     // sway phase (radians)
        uniform float uFrequency;
        uniform float uSway;                     // sway amplitude along X (units)
        uniform vec3 uEye;
        uniform float uRange;                    // the grass layer's range
        uniform float uDense;                    // how far every blade draws (FoliageGrassShaders, the cull, thins the pages past it)
        uniform float uFogDistance;
        """ + GrassBendFunctions + """
        out vec3 vHazeMul;
        out vec3 vHazeAdd;
        out vec3 vWorld;
        out vec2 vUv;
        out vec3 vWetPos;
        out float vFade;
        // invariant: the depth-first pair (FoliageRenderer.GrassDepthFirst) compiles this stage into a pipeline with the colour masked and one that
        // tests depth EQUAL; without it a driver may round the two positions apart, and those pixels keep the grass's depth but never its colour.
        invariant gl_Position;
        void main()
        {
            int quad = gl_VertexID / 6, corner = gl_VertexID % 6;
            // two triangles: (0,0) (1,0) (1,1)  (0,0) (1,1) (0,1); u along the quad, v = 1 at the ground, 0 at the top
            int cu[6] = int[6](0, 1, 1, 0, 1, 0);
            int cv[6] = int[6](1, 1, 0, 1, 0, 0);
            vec3 root = uPageBounds.xyz + aBlade.xyz * vec3(uPageSize, uPageBounds.w, uPageSize);
            uint sy = uint(aBlade.w * 65535.0 + 0.5);
            float s = float(sy & 255u) * (1.0 / 255.0);
            float baseYaw = float(sy >> 8u) * (6.2831853 / 255.0);
            float width = mix(uSize.x, uSize.y, s), height = mix(uSize.z, uSize.w, s);
            width *= clamp(distance(uEye.xz, root.xz) / uDense, 1.0, 8.0);   // past uDense the cull draws fewer blades: each as much wider
            float yaw = baseYaw + (quad == 1 ? 1.5707963 : 0.0);
            vec3 side = vec3(cos(yaw), 0.0, sin(yaw));
            float u = float(cu[corner]), v = float(cv[corner]);
            // The blade's own offsets, then its root less the eye (exact): projected relative to the eye (docs/renderer-native.md "Render origin").
            vec3 o = side * (u - 0.5) * width + vec3(0.0, (1.0 - v) * height, 0.0);
            vWetPos = o + fract(root * 0.371) * 7.0;   // the blade's own place before it sways: where its drops sit (wetFoliage)
            if (v == 0.0) o += grassTopOffset(root.xz, height, uTime, sampleGrassBend(root.xz).xy);
            float dist = distance(uEye.xz, root.xz);
            o.y -= height * clamp(5.0 * dist / uRange - 4.0, 0.0, 1.0);   // grows out of the ground over the last fifth of the range
            vec3 p = root + o;
            vWorld = p;
            vUv = vec2(u, v);
            vFade = 1.0;
            gl_Position = uViewProjection * vec4((root - uEye) + o, 1.0);
            vHazeMul = vec3(1.0);
            vHazeAdd = vec3(0.0);
            if (uFogDistance > 0.0) atmoApplyCoefficients(uEye, p, vHazeMul, vHazeAdd);
        }
        """;

    /// <summary>
    /// The blades' fragment stage: the sprite's cut-out at alpha 0.6 (alpha to coverage on a multisampled target), the colour map over the zone, the
    /// weather's wetness, lit as a surface facing straight up, then the per-vertex aerial perspective.
    /// </summary>
    public static readonly string GrassFragment = "#version 330 core\n#define GI_NO_VISIBILITY\n" + AtmosphereShaders.Functions + """
        in vec3 vWorld;
        in vec2 vUv;
        in vec3 vWetPos;
        in float vFade;
        in vec3 vHazeMul;
        in vec3 vHazeAdd;
        uniform sampler2D uSprite;
        uniform sampler2D uColourMap;
        uniform bool uHasColourMap;
        uniform vec4 uColourBounds;      // x0, z0, x1, z1: the colour map is stretched over the zone
        uniform bool uCoverage;
        uniform vec3 uLightDir;
        uniform vec3 uEye;
        uniform vec3 uFogColour;
        uniform float uFogDistance;
        uniform bool uWireframe;
        uniform float uGrassRayReach;   // how far the traced sun's rays see grass (0: they see none)
        uniform bool uGrassDepthOnly;   // the depth-first draw (FoliageRenderer.GrassDepthFirst): nothing after the cut
        out vec4 fragColour;
        void main()
        {
            if (uWireframe) { fragColour = vec4(0.3, 0.9, 0.3, 1.0); return; }
            vec4 d = texture(uSprite, vUv);
            const float threshold = 0.6;
            float coverage = 1.0;
            if (uCoverage)
            {
                coverage = clamp((d.a - threshold) / max(fwidth(d.a), 1e-4) + 0.5, 0.0, 1.0);
                if (coverage <= 0.0) discard;
            }
            else if (d.a < threshold) discard;
            if (uGrassDepthOnly) { fragColour = vec4(0.0); return; }
            vec3 albedo = d.rgb;
            if (uHasColourMap)
            {
                vec2 cuv = (vWorld.xz - uColourBounds.xy) / (uColourBounds.zw - uColourBounds.xy);
                albedo *= texture(uColourMap, cuv).rgb;
            }
            // The weather's wetness (foliage.hlsl: gloss 0, then makeWet unconditionally with absorbance 0.9 and the water line; the gloss is written × 0.6).
            float grassGloss = 0.0;
            vec3 grassNormal = vec3(0.0, 1.0, 0.0);
            if (uFogDistance > 0.0 && uAtmoParams.x > 0.5)
            {
                vec4 wetSurface = vec4(albedo, 0.0);
                makeWet(wetSurface, uWeatherWet.x, 0.9, uWeatherWet.w - vWorld.y, 0.5);
                albedo = wetSurface.rgb;
                grassGloss = wetSurface.a * 0.6;
            }
            // Geometric quad face normal toward the eye (reused by wetFoliage droplets and Frostbite backlit light distortion).
            vec3 viewDir = normalize(uEye - vWorld);
            vec3 crossFace = cross(dFdx(vWorld), dFdy(vWorld));
            float faceLen2 = dot(crossFace, crossFace);
            vec3 face = faceLen2 > 1e-12 ? crossFace * inversesqrt(faceLen2) : vec3(0.0, 1.0, 0.0);
            if (dot(face, viewDir) < 0.0) face = -face;
            // The wet world (Meitou, the "Rain drops and puddles" row): the drops' glints on the blades, over the game's wetness as it is.
            #ifndef NO_WET_WORLD
            if (uWetWorld > 0.5 && uFogDistance > 0.0)
                wetFoliage(vWetPos, max(length(dFdx(vWetPos)), length(dFdy(vWetPos))), face, uWeatherWet.x, uWeatherWet.y, normalize(uLightDir), grassNormal, albedo, grassGloss);
            #endif
            // Lit as the shared mesh shader lights a surface facing straight up (foliage.hlsl writes the normal (0, 1, 0)).
            vec3 l = normalize(uLightDir);
            float diff = max(l.y, 0.0);
            vec3 ambient = vec3(0.42, 0.45, 0.50);
            vec3 sunLight = vec3(1.0, 0.97, 0.92);
            vec3 colour = albedo * (ambient + diff * sunLight);
            // World view, game sky: the game's deferred lighting of what foliage.hlsl writes for grass: normal straight up, gloss 0 (grass_fs zeroes the
            // diffuse alpha before writing it × 0.6; only rain would raise it).
            atmoReceiver = 1;
            float depth = clamp(vUv.y, 0.0, 1.0);   // 0 at the tip, 1 at the root
            bool meitouGrass = uLightModel.x > 0.5 || uWetWorld > 0.5;
            // Ground the thick rooted base into the soil (lower half tapering to 0.50 at root) while keeping the upper blades at full brightness.
            float rootScale = meitouGrass ? mix(1.0, 0.50, smoothstep(0.50, 1.0, depth)) : 1.0;
            // Past the reach of the traced sun's rays no blade shades another, and the grass read flat and bright beside the near, shaded grass. There the sun on a blade is
            // what the grass over it lets down: all of it at the tip, less towards the root and under a low sun (Beer's law through the blades above); the sky's light a
            // little less towards the root too. It comes in over the band where the rays' grass fades out (TracedSunShaders: the last quarter of the reach).
            if (uGrassRayReach > 0.0)
            {
                float far = smoothstep(0.7, 1.0, distance(uEye.xz, vWorld.xz) / uGrassRayReach);
                atmoSelfShadow = mix(1.0, exp(-0.55 * depth / max(l.y, 0.4)), far);
                rootScale = min(rootScale, mix(1.0, 1.0 - 0.25 * depth, far));
            }
            albedo *= rootScale;
            if (uFogDistance > 0.0 && uAtmoParams.x > 0.5)
            {
                vec3 lightDir = uAtmoLight.xyz;
                float sunNl = clamp(dot(atmoSunNormal(grassNormal), lightDir), 0.0, 1.0);
                vec3 grassDiffuseNl = vec3(sunNl);
                if (meitouGrass)
                {
                    // Frostbite-style forward-scattered transmission: light direction slightly distorted by the blade face, dropping cleanly to 0 over
                    // the thick rooted base (depth >= 0.68) so roots stay opaque and grounded with no light leak while upper blades and tips glow.
                    vec3 scatterLight = normalize(lightDir + face * 0.25);
                    float back = pow(clamp(dot(-viewDir, scatterLight), 0.0, 1.0), 2.2);
                    float thin = smoothstep(0.68, 0.10, depth);
                    float lowSun = smoothstep(0.0, 0.06, lightDir.y);
                    vec3 tint = mix(vec3(1.0, 0.95, 0.74), vec3(1.0), smoothstep(-0.05, -0.15, uAtmoSun.y));
                    grassDiffuseNl += tint * (back * thin * lowSun * 2.8);
                }
                colour = kenshiLight(albedo, grassNormal, viewDir, grassGloss, vWorld, grassDiffuseNl);
                giAlbedoOut.w |= 131072u;   // a blade, the traced sun's receiver 1 even where it does not reach (GtaoShaders: its normal is up)
            }
            colour = colour * vHazeMul + vHazeAdd;
            fragColour = vec4(colour, coverage);
        }
        """;

    /// <summary>
    /// The swaying grass's own motion for the upscalers: the blades placed as <see cref="GrassVertex"/> places them, now and with last frame's
    /// sway phase and camera; the clip positions go to <see cref="GrassMotionFragment"/>.
    /// </summary>
    public const string GrassMotionVertex = """
        #version 330 core
        layout(location = 0) in vec4 aBlade;
        uniform mat4 uViewProjection;            // this frame's, jittered (as the grass was drawn)
        uniform mat4 uPreviousViewProjection;    // last frame's, unjittered
        uniform vec4 uSize;
        uniform vec4 uPageBounds;                // x0, yMin, z0, yMax - yMin
        uniform float uPageSize;
        uniform float uTime, uPreviousTime, uFrequency, uSway, uRange, uDense;
        uniform vec3 uEye;
        """ + GrassBendFunctions + """
        out vec2 vUv;
        out vec4 vNow;
        out vec4 vPrevious;
        void main()
        {
            int quad = gl_VertexID / 6, corner = gl_VertexID % 6;
            int cu[6] = int[6](0, 1, 1, 0, 1, 0);
            int cv[6] = int[6](1, 1, 0, 1, 0, 0);
            vec3 root = uPageBounds.xyz + aBlade.xyz * vec3(uPageSize, uPageBounds.w, uPageSize);
            uint sy = uint(aBlade.w * 65535.0 + 0.5);
            float s = float(sy & 255u) * (1.0 / 255.0);
            float baseYaw = float(sy >> 8u) * (6.2831853 / 255.0);
            float width = mix(uSize.x, uSize.y, s), height = mix(uSize.z, uSize.w, s);
            width *= clamp(distance(uEye.xz, root.xz) / uDense, 1.0, 8.0);   // past uDense the cull draws fewer blades: each as much wider
            float yaw = baseYaw + (quad == 1 ? 1.5707963 : 0.0);
            vec3 side = vec3(cos(yaw), 0.0, sin(yaw));
            float u = float(cu[corner]), v = float(cv[corner]);
            // Relative to the eye, both frames (the previous view-projection is last frame's camera seen from this frame's eye).
            vec3 p = (root - uEye) + side * (u - 0.5) * width + vec3(0.0, (1.0 - v) * height, 0.0);
            vec3 q = p;
            if (v == 0.0)
            {
                vec4 bendBoth = sampleGrassBend(root.xz);
                p += grassTopOffset(root.xz, height, uTime, bendBoth.xy);
                q += grassTopOffset(root.xz, height, uPreviousTime, bendBoth.zw);
            }
            float sink = height * clamp(5.0 * distance(uEye.xz, root.xz) / uRange - 4.0, 0.0, 1.0);
            p.y -= sink;
            q.y -= sink;
            vUv = vec2(u, v);
            gl_Position = uViewProjection * vec4(p, 1.0);
            vNow = gl_Position;
            vPrevious = uPreviousViewProjection * vec4(q, 1.0);
        }
        """;

    /// <summary>
    /// Writes the blade's motion (UV, current minus previous, jitter removed, as the velocity pass) where the blade is what the scene depth
    /// shows: its depth matches the depth buffer's within a small tolerance (the buffer is read, not tested, so the scene's depth stays untouched).
    /// </summary>
    public const string GrassMotionFragment = """
        #version 330 core
        in vec2 vUv;
        in vec4 vNow;
        in vec4 vPrevious;
        uniform sampler2D uSprite;
        uniform sampler2D uNearDepth;
        uniform vec2 uNearPlanes;
        uniform vec2 uJitterNdc;
        out vec4 fragColour;
        """ + DepthConvention.Glsl + MotionCamera.Glsl + MotionCamera.ShownGlsl + """
        void main()
        {
            if (texture(uSprite, vUv).a < 0.6) discard;
            float stored = texelFetch(uNearDepth, ivec2(gl_FragCoord.xy), 0).r;
            if (!motionShown(stored, depthViewZ(gl_FragCoord.z, uNearPlanes), uNearPlanes)) discard;
            vec2 now = vNow.xy / vNow.w - uJitterNdc;
            fragColour = vec4(motionUv(now, vPrevious, vec2(0.0)), 0.0, 0.0);
        }
        """;

    // ---- the native model (docs/renderer-native.md 3.3, step O): the texts above through NativeShaders.Port, bodies unchanged ----

    /// <summary>
    /// Foliage-specific uniform overrides over <see cref="NativeShaders.MeshMap"/>: foliage meshes are never skinned and never use character head
    /// maps, so constant-folding both lets the compiler strip dead branches and fetches.
    /// </summary>
    static readonly Dictionary<string, string> FoliageOwn = new()
    {
        ["uSkinned"] = "false",
        ["uHasHead"] = "false",
    };

    /// <summary>
    /// <see cref="MeshVertex"/> in the native model (the shared mesh uniforms on <see cref="MeshPush"/> and <see cref="ViewConstants"/>).
    /// </summary>
    public static string MeshVertexNative() => NativeShaders.Port(MeshVertex());

    /// <summary>
    /// <see cref="MeshDepthVertex"/> in the native model, for <see cref="MeshDepthNative"/>.
    /// </summary>
    public static string MeshDepthVertexNative() => NativeShaders.Port(MeshDepthVertex());

    /// <summary>
    /// <see cref="MeshFragment"/> in the native model; the full one (not <paramref name="solid"/>) also has the interior cut
    /// (<see cref="InteriorMaskRenderer.WithCut"/>, on while the view has it). <paramref name="feedback"/>: enables GPU texture mip feedback
    /// writes to set 2 binding 0. <paramref name="groundBlend"/>: includes terrain-object blend code; false compiles a lean variant without
    /// ground material sampling for leaf/cut-out materials and water reflections. <paramref name="lean"/>: lit without the sun shadows and probe
    /// GI (<see cref="LeanLighting"/>).
    /// </summary>
    public static string MeshFragmentNative(bool solid = false, bool feedback = false, bool groundBlend = true, bool lean = false,
        bool? leafCard = null) =>
        MeshFragmentNative(solid, feedback, groundBlend, lean ? LightingMode.Lean : LightingMode.Full, leafCard);

    /// <summary>
    /// <see cref="MeshFragmentNative(bool, bool, bool, bool, bool?)"/> with an explicit <see cref="LightingMode"/>.
    /// </summary>
    internal static string MeshFragmentNative(bool solid, bool feedback, bool groundBlend, LightingMode lighting, bool? leafCard = null)
    {
        bool card = leafCard ?? !groundBlend;
        string f = solid ? MeshFragment(true, groundBlend, card) : InteriorMaskRenderer.WithCut(MeshFragment(false, groundBlend, card));
        f = LeanLighting.Define(f, lighting);
        if (!groundBlend) f = f.Insert(f.IndexOf('\n') + 1, "#define NO_GROUND_BLEND\n");
        string native = Gi.GiResolveShaders.WithAlbedo(NativeShaders.Port(f, NativeShaders.Map(FoliageOwn)), inShader: card);
        return feedback ? TextureFeedback.EnableShader(native, earlyDepth: solid) : native;
    }

    /// <summary>
    /// <see cref="ShadowShaders.MeshDepthFragment"/> in the native model, for <see cref="MeshDepthVertexNative"/>.
    /// </summary>
    public static string MeshDepthNative() => NativeShaders.MeshDepthFragment();

    /// <summary>
    /// <see cref="MeshPrepassVertex"/> in the native model, for <see cref="MeshPrepassNative"/> and <see cref="MeshPrepassLeafNative"/>.
    /// </summary>
    public static string MeshPrepassVertexNative(bool lean = false) => NativeShaders.Port(MeshPrepassVertex(lean));

    /// <summary>
    /// <see cref="MeshPrepassLeafFragment"/> in the native model (with interior cut), for <see cref="MeshPrepassVertexNative"/> (<c>lean: true</c>).
    /// </summary>
    public static string MeshPrepassLeafNative() =>
        NativeShaders.Port(InteriorMaskRenderer.WithCut(MeshPrepassLeafFragment()));

    /// <summary>
    /// <see cref="MeshPrepassFragment"/> in the native model, for <see cref="MeshPrepassVertexNative"/>; includes the interior cut.
    /// </summary>
    public static string MeshPrepassNative() =>
        NativeShaders.Port(InteriorMaskRenderer.WithCut(MeshPrepassFragment()));

    /// <summary>
    /// The blade programs' push constants (<see cref="GrassPush"/> is the C# side; std430).
    /// </summary>
    public const string GrassPushMembers = """
            vec4 size;
            vec4 colourBounds;
            vec4 pageBounds;
            float sway;
            float range;
            float frequency;
            bool cross;
            bool hasColourMap;
            bool coverage;
            bool wireframe;
            uint sprite;
            uint colourMap;
            uint nearDepth;
            float pageSize;
        """;

    /// <summary>
    /// The blade programs' own uniforms: <see cref="GrassPush"/> members (the camera, light, fog and sway phases are <see cref="ViewConstants"/>).
    /// </summary>
    static readonly Dictionary<string, string> GrassMap = new()
    {
        ["uSize"] = "pc.size",
        ["uColourBounds"] = "pc.colourBounds",
        ["uPageBounds"] = "pc.pageBounds",
        ["uPageSize"] = "pc.pageSize",
        ["uSway"] = "pc.sway",
        ["uRange"] = "pc.range",
        ["uFrequency"] = "pc.frequency",
        ["uDense"] = "1e30",   // the draws without the GPU cull draw every blade
        ["uCross"] = "pc.cross",
        ["uHasColourMap"] = "pc.hasColourMap",
        ["uCoverage"] = "pc.coverage",
        ["uWireframe"] = "pc.wireframe",
        ["uGrassDepthOnly"] = "(view.previousTime < -0.5)",
        ["uSprite"] = "textures2D[pc.sprite]",
        ["uColourMap"] = "textures2D[pc.colourMap]",
        ["uNearDepth"] = "textures2D[pc.nearDepth]",
    };

    /// <summary>
    /// <see cref="GrassVertex"/> in the native model (<see cref="GrassPush"/> and <see cref="ViewConstants"/>).
    /// </summary>
    public static string GrassVertexNative() => NativeShaders.Port(GrassVertex, NativeShaders.Map(GrassMap), GrassPushMembers);

    /// <summary>
    /// The blades' colour program, with the interior cut (<see cref="InteriorMaskRenderer.WithCut"/>; the cut-out already has a <c>discard</c>).
    /// </summary>
    public static string GrassFragmentNative() => GrassFragmentNative(LightingMode.Full);

    /// <summary>
    /// <see cref="GrassFragmentNative()"/> built for <paramref name="lighting"/>.
    /// </summary>
    internal static string GrassFragmentNative(LightingMode lighting) =>
        Gi.GiResolveShaders.WithAlbedo(NativeShaders.Port(LeanLighting.Define(InteriorMaskRenderer.WithCut(GrassFragment), lighting),
            NativeShaders.Map(GrassMap), GrassPushMembers), inShader: true);
    /// <summary>
    /// <see cref="GrassMotionVertex"/> in the native model.
    /// </summary>
    public static string GrassMotionVertexNative() => NativeShaders.Port(GrassMotionVertex, NativeShaders.Map(GrassMap), GrassPushMembers);
    /// <summary>
    /// <see cref="GrassMotionFragment"/> in the native model.
    /// </summary>
    public static string GrassMotionFragmentNative() => NativeShaders.Port(GrassMotionFragment, NativeShaders.Map(GrassMap), GrassPushMembers);

    // ------------------------------------------------------------------ the GPU cull (docs/renderer-native.md 5.3, step A2)
    // Three kernels per view, recorded ahead of the frame (FoliageGpuCull): cull (per chunk of at most 256 instances of one group: the
    // A1 tests in FoliageCull's operation order, a packed fade or -1 per instance, the visible count per chunk), scan (one workgroup:
    // each chunk's output offset in chunk order, and each draw's instance count and first instance), compact (per chunk: the visible
    // instances' matrices, fade in row 0 w, at the chunk's offset plus their rank in it, so the order is the CPU's). Every float operation
    // of a decision is `precise` (no FMA contraction) and written out in the C#'s order: IEEE adds and multiplies are correctly rounded in
    // Vulkan, so the decisions are the CPU's bit for bit; the square root of the fade is corrected to the correctly rounded one (CrSqrt).

    /// <summary>
    /// The workgroup size and the largest chunk (instances of one group per workgroup).
    /// </summary>
    public const int CullChunk = 256;

    /// <summary>
    /// <c>float CrSqrt(float x)</c>: the correctly rounded square root, as .NET's <c>MathF.Sqrt</c> (sqrtss) gives it. Vulkan does not require
    /// <c>sqrt</c> to be correctly rounded; this takes the driver's result and moves it by an ulp while it is not: <c>r</c> is the correctly
    /// rounded root of <c>x</c> exactly when <c>x</c> lies strictly between the squares of the midpoints next to <c>r</c> (a tie cannot occur).
    /// The squares are compared exactly in 64-bit integers (<c>umulExtended</c>): x = X·2^F and a midpoint m·2^e with integer mantissas.
    /// Zero, denormal, infinite and NaN inputs return the driver's value (a ground distance below 1e-19 is not drawn any differently).
    /// </summary>
    public const string CrSqrt = """
        uvec2 CrSquare(uint a) { uint hi, lo; umulExtended(a, a, hi, lo); return uvec2(lo, hi); }
        uvec2 CrShift(uint x, int k) { return k == 0 ? uvec2(x, 0u) : k < 32 ? uvec2(x << k, x >> (32 - k)) : uvec2(0u, x << (k - 32)); }
        bool CrLess(uvec2 a, uvec2 b) { return a.y < b.y || (a.y == b.y && a.x < b.x); }
        float CrSqrt(float x)
        {
            float r = sqrt(x);
            uint xb = floatBitsToUint(x);
            if (!(x > 0.0) || (xb >> 23) == 0u || (xb >> 23) >= 255u) return r;
            uint X = (xb & 0x7FFFFFu) | 0x800000u;
            int F = int(xb >> 23) - 150;
            for (int step = 0; step < 4; step++)
            {
                uint rb = floatBitsToUint(r);
                uint M = (rb & 0x7FFFFFu) | 0x800000u;
                int E = int(rb >> 23) - 150;
                int k = F - 2 * E + 2;   // x < ((2M + 1) 2^(E-1))^2  <=>  X 2^k < (2M + 1)^2
                if (k < 0 || k > 38) return r;
                if (!CrLess(CrShift(X, k), CrSquare(2u * M + 1u))) { r = uintBitsToFloat(rb + 1u); continue; }
                bool power = M == 0x800000u;   // below a power of two the gap is half as wide
                if (!CrLess(power ? CrSquare(4u * M - 1u) : CrSquare(2u * M - 1u), power ? CrShift(X, k + 2) : CrShift(X, k))) { r = uintBitsToFloat(rb - 1u); continue; }
                return r;
            }
            return r;
        }
        """;

    /// <summary>
    /// The kernels' shared head: the instance, chunk and view records, the push constants, and the split and fog tests they share.
    /// </summary>
    const string CullCommon = """
        #version 450
        layout(local_size_x = 256) in;
        // 17 floats a record (FoliageInstanceRecord.Pack): rows 1 to 4 xyz at 0..11, the sphere at 12..15, a rock's bits at 16; std430 stride 68.
        struct Instance { float f[17]; };
        // batchStart and batchEnd: the chunk range of the chunk's batch (the split: a batch's visible instances are laid out solid first, then fading, see ScanCompute).
        struct Chunk { uint first; uint count; float range; float rangeSquared; float inverseBand; uint flags; float transition; float inverseTransitionBand; float lodError; float lodNextError; uint batchStart; uint batchEnd; float gain; };
        // A TERRAIN-mode rock chunk (flags 1; with 2 its group's mirroring placements, else the others): ground.w is 1024 when the placement
        // mirrors, plus its biome map row + 1 (0: none). The view's biome rows switch (mode.x) and the resident biomes (a bit per row).
        // A mesh chunk of a group with an impostor (flags 4) keeps the instances before the transition, the group's impostor chunk (flags 8,
        // the same instances) those from the crossfade band on (docs/impostors.md "Drawing"). Not drawn: -2 (visible values are above -1.5).
        // mode.y: the fog cull is on (main colour pass; FogVolumes.WriteCull): fog[0] box min and in w the weather fog's distance squared (0: none), fog[1] box max and in w 1 when the eye's block
        // is there, fog[2] eye + hide distance squared, fog[3..9] the block's planes.
        // mode.z: the occlusion cull is on (main colour pass; HizPyramid.ViewFor): hz and hzOff as OcclusionView.Vectors says.
        // mode.w: the interior masks' X/Z boxes in interior (min x, min z, max x, max z; the main colour pass with the split, docs/render-interior-cut.md): a fully visible mesh
        // or rock instance over one gets the fade 1.5 (drawn whole, as 2) and is laid out with the fading ones, so it is drawn with the program that has the cut.
        // near: the near fade (FoliageNearFade.CullVector; the main colour pass in the gameplay camera): the eye's height, the reach (0: off), the smallest radius.
        struct ViewData { vec4 planes[8]; vec4 lengths[2]; uvec4 resident[2]; uvec4 mode; vec4 fog[10]; vec4 hz[6]; uvec4 hzOff[3]; vec4 lod; vec4 interior[32]; vec4 near; };
        layout(push_constant) uniform Push { vec2 eye; uint planeCount; uint chunkCount; uint drawCount; float fullThreshold; uint split; } pc;
        // The split (pc.split, the colour views with EarlyDepth): an instance whose mesh shader dithers it (a fade below 1; not an impostor, and a rock only with its impostor transition,
        // the only one whose fade reaches the shader) is laid out after the batch's others, so the others can be drawn with the program that has no discard.
        bool IsFading(uint flags, float packed)
        {
            return pc.split != 0u && packed > -1.5 && (flags & 8u) == 0u
                && (packed == 1.5 || packed == 1.25 || packed < 1.0 && ((flags & 1u) == 0u || (flags & 4u) != 0u));
        }
        uint ChunkIndex() { return gl_WorkGroupID.y * gl_NumWorkGroups.x + gl_WorkGroupID.x; }
        // FogVolumes.Covers: the box wholly inside the eye's fog block (its box and seven planes) and its nearest point at least the hide distance away.
        bool FogHidden(ViewData v, vec3 mn, vec3 mx)
        {
            vec3 eye = v.fog[2].xyz;
            precise vec3 q = clamp(eye, mn, mx) - eye;
            precise float d2 = q.x * q.x + q.y * q.y + q.z * q.z;
            if (v.fog[0].w > 0.0 && d2 >= v.fog[0].w) return true;   // the weather fog alone hides it (FogVolumes.Covers)
            if (v.fog[1].w < 0.5 || d2 < v.fog[2].w) return false;
            if (any(lessThan(mn, v.fog[0].xyz)) || any(greaterThan(mx, v.fog[1].xyz))) return false;
            for (int k = 0; k < 7; k++)
            {
                vec4 p = v.fog[3 + k];
                precise float top = (p.x >= 0.0 ? p.x * mx.x : p.x * mn.x) + (p.y >= 0.0 ? p.y * mx.y : p.y * mn.y) + (p.z >= 0.0 ? p.z * mx.z : p.z * mn.z);
                if (top >= p.w - 1.0) return false;
            }
            return true;
        }
        """;

    /// <summary>
    /// Kernel 1: per chunk (one workgroup), each instance's packed fade (-1: not drawn) and the chunk's visible count. A rock chunk (TERRAIN-mode
    /// meshes, drawn through the terrain's mesh path) also needs a fade of at least 0.5 (the terrain shader has no dither:
    /// <c>FoliageRenderer.Emit</c>) and the chunk's mirroring.
    /// </summary>
    public static readonly string CullCompute = CullCommon + CrSqrt + """
        layout(std430, set = 0, binding = 0) readonly buffer View { ViewData view; };
        layout(std430, set = 0, binding = 1) readonly buffer Instances { Instance instances[]; };
        layout(std430, set = 0, binding = 2) readonly buffer Chunks { Chunk chunks[]; };
        layout(std430, set = 0, binding = 3) writeonly buffer Fades { float fades[]; };
        layout(std430, set = 0, binding = 4) writeonly buffer Counts { uint counts[]; };
        layout(std430, set = 0, binding = 9) readonly buffer Hiz { vec2 hiz[]; };
        // Deterministic per-instance transition offset in [-0.12, +0.12] hashed from ground XZ (matches FoliageCull.TransitionJitter).
        float TransitionJitter(vec2 ground)
        {
            uint h = floatBitsToUint(ground.x) * 0x9E3779B1u ^ floatBitsToUint(ground.y) * 0x85EBCA77u;
            h ^= h >> 16u;
            h *= 0x7FEB352Du;
            h ^= h >> 15u;

            // The caller's precise does not reach into this function. Keep the multiply and subtract separate as in FoliageCull.TransitionJitter.
            precise float offset = (float(h & 0xFFFFu) * (1.0 / 32767.5) - 1.0) * 0.12;
            return offset;
        }
        // Whether the sphere's X/Z square overlaps one of the interior masks' boxes (mode.w of them).
        bool InInterior(vec4 sphere)
        {
            for (uint b = 0u; b < view.mode.w; b++)
            {
                vec4 box = view.interior[b];
                if (sphere.x + sphere.w >= box.x && sphere.x - sphere.w <= box.z && sphere.z + sphere.w >= box.y && sphere.z - sphere.w <= box.w) return true;
            }
            return false;
        }
        // The occlusion cull (HizPyramid, docs/formats/foliage.md "Occlusion culling"): the sphere seen from the previous frame's eye, against that frame's nearest and
        // farthest view distance per block of pixels. view.hz[0] the previous eye and the eye's step, [1..3] its right, up and back axes, [4] tan x, tan y, width, height,
        // [5] pixels per unit of tangent, level count, level 0's width and height; view.hzOff the levels' offsets.
        // The texels covering the pixel rectangle r (x0, y0, x1, y1): the level where it spans at most 2 x 2 texels; false when it leaves the picture.
        bool HizRegion(vec4 r, out float least, out float most)
        {
            least = 3.0e38; most = 0.0;
            if (r.x < 0.0 || r.y < 0.0 || r.z >= view.hz[4].z || r.w >= view.hz[4].w) return false;
            int bw = int(view.hz[5].z), bh = int(view.hz[5].w), levels = int(view.hz[5].y);
            int x0 = int(r.x) >> 2, y0 = int(r.y) >> 2, x1 = min(int(r.z) >> 2, bw - 1), y1 = min(int(r.w) >> 2, bh - 1);
            int l = 0;
            while (l < levels - 1 && (((x1 >> l) - (x0 >> l)) > 1 || ((y1 >> l) - (y0 >> l)) > 1)) l++;
            int w = (bw + (1 << l) - 1) >> l;
            uint off = view.hzOff[l >> 2][l & 3];
            for (int y = y0 >> l; y <= (y1 >> l); y++)
                for (int x = x0 >> l; x <= (x1 >> l); x++)
                {
                    vec2 t = hiz[off + uint(y * w + x)];
                    least = min(least, t.x);
                    most = max(most, t.y);
                }
            return true;
        }
        // True when every ray from the eye to the sphere is stopped by the surfaces of the previous frame: the pixel rectangle the sphere's box covers there, grown by
        // a pixel (the depth was drawn with a jitter) and by the parallax of the eye's step against the nearest surface in it, holds nothing but surfaces nearer than the
        // sphere by a margin. The step's parallax: a ray from the new eye to a point of the sphere crosses the old view's picture within delta * f / z pixels of that
        // point's, at the depth z where it passes the surface it hits; so the rectangle must cover delta * f / (the nearest surface in it).
        bool HizOccluded(vec4 sphere)
        {
            vec3 d = sphere.xyz - view.hz[0].xyz;
            float zc = -dot(view.hz[3].xyz, d), xc = dot(view.hz[1].xyz, d), yc = dot(view.hz[2].xyz, d), r = sphere.w;
            float zn = zc - r, zf = zc + r;
            if (zn < 40.0) return false;   // near the eye (or behind it): drawn
            float tx0 = min(min((xc - r) / zn, (xc - r) / zf), min((xc + r) / zn, (xc + r) / zf));
            float tx1 = max(max((xc - r) / zn, (xc - r) / zf), max((xc + r) / zn, (xc + r) / zf));
            float ty0 = min(min((yc - r) / zn, (yc - r) / zf), min((yc + r) / zn, (yc + r) / zf));
            float ty1 = max(max((yc - r) / zn, (yc - r) / zf), max((yc + r) / zn, (yc + r) / zf));
            vec2 size = view.hz[4].zw, tn = view.hz[4].xy;
            vec4 rect = vec4((0.5 + 0.5 * tx0 / tn.x) * size.x - 1.0, (0.5 + 0.5 * ty0 / tn.y) * size.y - 1.0,
                             (0.5 + 0.5 * tx1 / tn.x) * size.x + 1.0, (0.5 + 0.5 * ty1 / tn.y) * size.y + 1.0);
            float delta = view.hz[0].w, f = view.hz[5].x, pad = 0.0, least, most;
            for (int i = 0; i < 3; i++)
            {
                if (!HizRegion(rect + vec4(-pad, -pad, pad, pad), least, most)) return false;
                float need = delta * f / max(least, 1.0);
                if (need <= pad + 0.5) return most + 0.01 * zn + 3.0 < zn;
                pad = need;
            }
            return false;
        }
        // Generated mesh levels (flag 16, FoliageLod): a chunk holds the instances of one level, whose deviation from the original (lodError, in radii of the mesh) is
        // below view.lod.z pixels (shadow cascades: texels) while the next level's (lodNextError, infinite for the last) is not. view.lod: the eye's height, the
        // pixels per radian (ortho views: 1 / the texel), the tolerance, 1 for an ortho view (a perspective view: minus the distance from which the tolerance grows with the distance, 0 for none). The distance is to the nearest point of the sphere.
        bool LodSelected(Chunk k, vec4 sphere)
        {
            float s;
            float tau = view.lod.z;
            if (view.lod.w > 0.5) s = sphere.w * view.lod.y;
            else
            {
                float dd = max(length(sphere.xyz - vec3(pc.eye.x, view.lod.x, pc.eye.y)) - sphere.w, 1.0);
                s = sphere.w * view.lod.y / dd;
                // Meitou: past -view.lod.w units the tolerance grows in proportion to the distance (0: constant).
                if (view.lod.w < -0.5) tau *= max(1.0, dd / -view.lod.w);
            }
            return k.lodError * s <= tau && !(k.lodNextError * s <= tau);
        }
        shared uint visibleCount, foggedCount, occludedCount, fadingCount;
        void main()
        {
            uint c = ChunkIndex();
            if (c >= pc.chunkCount) return;
            uint i = gl_LocalInvocationID.x;
            if (i == 0u) { visibleCount = 0u; foggedCount = 0u; occludedCount = 0u; fadingCount = 0u; }
            barrier();
            Chunk k = chunks[c];
            float packed = -2.0;
            uint fogged = 0u, occluded = 0u;
            if (i < k.count)
            {
                uint at = k.first + i;
                vec4 ground = vec4(instances[at].f[9], instances[at].f[11], 0.0, instances[at].f[16]);   // x, z of the translation
                vec4 sphere = vec4(instances[at].f[12], instances[at].f[13], instances[at].f[14], instances[at].f[15]);
                precise float dx = ground.x - pc.eye.x;
                precise float dz = ground.y - pc.eye.y;
                precise float d2 = dx * dx + dz * dz;
                if (!(d2 >= k.rangeSquared))
                {
                    precise float d = CrSqrt(d2);
                    precise float w = clamp((k.range - d) * k.inverseBand, 0.0, 1.0) * k.gain;
                    bool visible = true;
                    for (uint p = 0u; p < pc.planeCount; p++)
                    {
                        vec4 q = view.planes[p];
                        precise float side = q.x * sphere.x + q.y * sphere.y + q.z * sphere.z + q.w;
                        precise float limit = -sphere.w * view.lengths[p >> 2][p & 3u];
                        if (side < limit) { visible = false; break; }
                    }
                    if (visible && (k.flags & 1u) != 0u)
                        visible = !(w < 0.5) && ((uint(ground.w) >= 1024u) == ((k.flags & 2u) != 0u));
                    if (visible && (k.flags & 16u) != 0u) visible = LodSelected(k, sphere);
                    if (visible) packed = w >= pc.fullThreshold ? 2.0 : w;
                    if (visible && (k.flags & 12u) != 0u)
                    {
                        precise float jt = k.transition * (1.0 + TransitionJitter(ground.xy));
                        precise float m = clamp((jt - d) * k.inverseTransitionBand, 0.0, 1.0);
                        m = m * m * (3.0 - 2.0 * m);
                        if ((k.flags & 8u) != 0u) packed = m < 1.0 ? (m > 0.0 ? -m : packed) : -2.0;
                        else if ((k.flags & 1u) != 0u) packed = m > 0.0 ? (m < 1.0 ? m : 2.0) : -2.0;   // a rock: no range dither, the fade is the transition band's alone
                        else packed = m > 0.0 ? (m < 1.0 ? m : packed) : -2.0;
                    }
                    // The fog cull last, so it counts only what would have been drawn: the sphere's box (FoliageCull.CullGroup).
                    if (packed > -1.5 && view.mode.y != 0u && FogHidden(view, sphere.xyz - vec3(sphere.w), sphere.xyz + vec3(sphere.w))) { packed = -2.0; fogged = 1u; }
                    if (packed > -1.5 && view.mode.z != 0u && HizOccluded(sphere)) { packed = -2.0; occluded = 1u; }
                    // A rock without an impostor transition is drawn whole from a fade of 0.5, so it takes the mark from there.
                    if (view.mode.w != 0u && (k.flags & 8u) == 0u && (packed >= 1.0 || packed > -1.5 && (k.flags & 5u) == 1u) && InInterior(sphere)) packed = 1.5;
                    // The near fade: a large tree whose sphere reaches nearer the eye than the reach gets 1.25 (drawn whole, as 2; FoliageNearFade.Mark), laid out
                    // with the fading ones (the program with the discard), and the mesh fragment stages fade it round the middle of the view.
                    if (view.near.y > 0.0 && (k.flags & 32u) != 0u && packed >= 1.0 && sphere.w >= view.near.z
                        && length(sphere.xyz - vec3(pc.eye.x, view.near.x, pc.eye.y)) - sphere.w < view.near.y) packed = 1.25;
                }
            }
            fades[c * 256u + i] = packed;
            if (packed > -1.5) atomicAdd(visibleCount, 1u);
            if (IsFading(k.flags, packed)) atomicAdd(fadingCount, 1u);
            if (fogged != 0u) atomicAdd(foggedCount, 1u);
            if (occluded != 0u) atomicAdd(occludedCount, 1u);
            barrier();
            if (i == 0u) { counts[c] = visibleCount; counts[pc.chunkCount + c] = foggedCount; counts[2u * pc.chunkCount + c] = occludedCount; counts[3u * pc.chunkCount + c] = fadingCount; }
        }
        """;

    /// <summary>
    /// Kernel 2: one workgroup. Two exclusive prefixes over the chunks in chunk order: S of the solid counts and F of the fading counts
    /// (<c>pc.split</c> 0: no instance is fading, F is 0 and S is the visible prefix of before). A batch's chunks are consecutive [cs, ce); its
    /// instances are laid out solid first, then fading, from <c>S(cs) + F(cs)</c>: chunk c's solid ones at <c>S(c) + F(cs)</c>, its fading
    /// ones at <c>S(ce) + F(c)</c>. Writes S at offsets[0, n], the fog and occlusion totals at n + 1 and n + 2, F at offsets[n + 3, 2n + 3] and
    /// the visible total at 2n + 4; and per draw three argument sets: index d the batch whole (solid, then fading), index drawCount + d its solid
    /// instances, index 2 drawCount + d its fading ones.
    /// </summary>
    public static readonly string ScanCompute = CullCommon + """
        struct Draw { uint indexCount; uint chunkStart; uint chunkEnd; uint firstIndex; };
        struct Args { uint indexCount; uint instanceCount; uint firstIndex; int vertexOffset; uint firstInstance; };
        layout(std430, set = 0, binding = 4) readonly buffer Counts { uint counts[]; };   // [0, n) the visible, [n, 2n) the fog cull's, [2n, 3n) the occlusion cull's, [3n, 4n) the fading
        layout(std430, set = 0, binding = 5) writeonly buffer Offsets { uint offsets[]; };
        layout(std430, set = 0, binding = 6) readonly buffer Draws { Draw draws[]; };
        layout(std430, set = 0, binding = 7) writeonly buffer ArgsBuffer { Args args[]; };
        shared uint partialS[256], partialF[256];
        shared uint foggedTotal, occludedTotal;
        uint per;
        uint SolidCount(uint c) { return counts[c] - counts[3u * pc.chunkCount + c]; }
        uint FadingCount(uint c) { return counts[3u * pc.chunkCount + c]; }
        // S(c) and F(c): the exclusive prefixes at chunk c (c = chunkCount: the totals).
        uint SolidOffsetOf(uint c)
        {
            if (c >= pc.chunkCount) return partialS[255];
            uint segment = c / per;
            uint o = segment == 0u ? 0u : partialS[segment - 1u];
            for (uint j = segment * per; j < c; j++) o += SolidCount(j);
            return o;
        }
        uint FadingOffsetOf(uint c)
        {
            if (c >= pc.chunkCount) return partialF[255];
            uint segment = c / per;
            uint o = segment == 0u ? 0u : partialF[segment - 1u];
            for (uint j = segment * per; j < c; j++) o += FadingCount(j);
            return o;
        }
        void main()
        {
            uint t = gl_LocalInvocationID.x, n = pc.chunkCount;
            if (t == 0u) { foggedTotal = 0u; occludedTotal = 0u; }
            barrier();
            per = max((n + 255u) / 256u, 1u);
            uint begin = min(t * per, n), end = min(begin + per, n);
            uint sum = 0u, fadingSum = 0u;
            uint fogSum = 0u, occSum = 0u;
            for (uint c = begin; c < end; c++) { sum += SolidCount(c); fadingSum += FadingCount(c); fogSum += counts[n + c]; occSum += counts[2u * n + c]; }
            atomicAdd(foggedTotal, fogSum);
            atomicAdd(occludedTotal, occSum);
            partialS[t] = sum;
            partialF[t] = fadingSum;
            barrier();
            for (uint s = 1u; s < 256u; s <<= 1)
            {
                uint vS = t >= s ? partialS[t - s] : 0u;
                uint vF = t >= s ? partialF[t - s] : 0u;
                barrier();
                partialS[t] += vS;
                partialF[t] += vF;
                barrier();
            }
            uint baseS = partialS[t] - sum, baseF = partialF[t] - fadingSum;
            for (uint c = begin; c < end; c++)
            {
                offsets[c] = baseS; baseS += SolidCount(c);
                offsets[n + 3u + c] = baseF; baseF += FadingCount(c);
            }
            if (t == 255u) { offsets[n] = partialS[255]; offsets[2u * n + 3u] = partialF[255]; offsets[2u * n + 4u] = partialS[255] + partialF[255]; }
            if (t == 0u) offsets[n + 1u] = foggedTotal;   // the fog cull's total, after the barriers above
            if (t == 1u) offsets[n + 2u] = occludedTotal;
            for (uint d = t; d < pc.drawCount; d += 256u)
            {
                Draw draw = draws[d];
                uint s0 = SolidOffsetOf(draw.chunkStart), s1 = SolidOffsetOf(draw.chunkEnd);
                uint f0 = FadingOffsetOf(draw.chunkStart), f1 = FadingOffsetOf(draw.chunkEnd);
                args[d] = Args(draw.indexCount, (s1 - s0) + (f1 - f0), draw.firstIndex, 0, s0 + f0);
                args[pc.drawCount + d] = Args(draw.indexCount, s1 - s0, draw.firstIndex, 0, s0 + f0);
                args[2u * pc.drawCount + d] = Args(draw.indexCount, f1 - f0, draw.firstIndex, 0, s1 + f0);
            }
        }
        """;

    /// <summary>
    /// Kernel 3: per chunk, the visible instances' matrices (row 0 w = the packed fade) at the offsets <see cref="ScanCompute"/> describes (the
    /// chunk's offset plus their rank among the solid ones, or among the fading ones). A rock's row 0 w is what
    /// <see cref="TerrainRenderer.DrawMeshes"/> writes there: with the view's biome rows its biome row when resident, else -1; without them 0.
    /// </summary>
    public static readonly string CompactCompute = CullCommon + $$"""
        layout(std430, set = 0, binding = 0) readonly buffer View { ViewData view; };
        layout(std430, set = 0, binding = 1) readonly buffer Instances { Instance instances[]; };
        layout(std430, set = 0, binding = 2) readonly buffer Chunks { Chunk chunks[]; };
        layout(std430, set = 0, binding = 3) readonly buffer Fades { float fades[]; };
        layout(std430, set = 0, binding = 5) readonly buffer Offsets { uint offsets[]; };
        layout(std430, set = 0, binding = 8) writeonly buffer Rows { vec4 rows[]; };
        shared uint rank[256], rankFading[256];
        void main()
        {
            uint c = ChunkIndex();
            if (c >= pc.chunkCount) return;
            uint i = gl_LocalInvocationID.x;
            float f = fades[c * 256u + i];
            uint flags = chunks[c].flags;
            bool fading = IsFading(flags, f);
            uint visible = f > -1.5 ? 1u : 0u;
            rank[i] = visible != 0u && !fading ? 1u : 0u;
            rankFading[i] = fading ? 1u : 0u;
            barrier();
            for (uint s = 1u; s < 256u; s <<= 1)
            {
                uint v = i >= s ? rank[i - s] : 0u;
                uint vf = i >= s ? rankFading[i - s] : 0u;
                barrier();
                rank[i] += v;
                rankFading[i] += vf;
                barrier();
            }
            if (visible != 0u)
            {
                uint n = pc.chunkCount;
                // Solid: after the batch's earlier chunks' solid ones and every fading one before the batch (S(c) + F(cs)); fading: after all the batch's solid ones (S(ce) + F(c)).
                uint position = fading ? offsets[chunks[c].batchEnd] + offsets[n + 3u + c] + rankFading[i] - 1u
                                       : offsets[c] + offsets[n + 3u + chunks[c].batchStart] + rank[i] - 1u;
                uint o = position * 4u;
                uint at = chunks[c].first + i;
                float w = f;
                float lane = 0.0;
                float bandH = 0.0;
                if ((flags & 1u) != 0u)
                {
                    int row = int(uint(instances[at].f[16]) & 1023u) - 1;
                    bool resident = row >= 0 && ((view.resident[row >> 7][(row >> 5) & 3] >> uint(row & 31)) & 1u) != 0u;
                    w = view.mode.x != 0u ? (resident ? float(row) : -1.0) : 0.0;
                    // A rock with an impostor (flag 4) in its transition band: row 1's w, which the terrain's mesh vertex program passes on as the dither threshold.
                    if ((flags & 4u) != 0u && f < 1.0) lane = f;
                    // Proportional terrain-object blend band height from the rock's world radius (GroundBandShaders.BandHeight, capped at RockHeight;
                    // -1 skips tiny stones).
                    float rockSize = 1.5 * instances[at].f[15];
                    float low = clamp((rockSize - {{F(GroundBandShaders.LowFrom)}}) / {{F(GroundBandShaders.LowTo - GroundBandShaders.LowFrom)}},
                        0.0, 1.0);
                    float h = clamp({{F(GroundBandShaders.HeightShare)}} * rockSize, 0.0, {{F(GroundBandShaders.RockHeight)}})
                        * low * low * (3.0 - 2.0 * low);
                    bandH = h > 1e-3 ? h : -1.0;
                }
                // The fourth column is 0, 0, 0, 1 (FoliageInstanceRecord.Pack checks it); row 0's w is the fade, row 2's w the rock blend band height.
                rows[o] = vec4(instances[at].f[0], instances[at].f[1], instances[at].f[2], w);
                rows[o + 1u] = vec4(instances[at].f[3], instances[at].f[4], instances[at].f[5], lane);
                rows[o + 2u] = vec4(instances[at].f[6], instances[at].f[7], instances[at].f[8], bandH);
                rows[o + 3u] = vec4(instances[at].f[9], instances[at].f[10], instances[at].f[11], 1.0);
            }
        }
        """;

    /// <summary>
    /// <paramref name="source"/> with the first match of <paramref name="pattern"/> replaced; when there is none, throws if
    /// <paramref name="required"/>, else returns it unchanged.
    /// </summary>
    static string Replace(string source, string pattern, string replacement, bool required)
    {
        var regex = new Regex(pattern);
        if (!regex.IsMatch(source))
        {
            if (required) throw new InvalidOperationException($"FoliageShaders: '{pattern}' not found in the shared mesh shader; update the patch.");
            return source;
        }
        return regex.Replace(source, _ => replacement, 1);
    }
}

/// <summary>
/// The C# side of <see cref="FoliageShaders.GrassPushMembers"/> (std430 push constants). GLSL bools are 32-bit (0 / 1).
/// </summary>
[StructLayout(LayoutKind.Explicit, Size = 92)]
struct GrassPush
{
    /// <summary>
    /// <c>size</c>: the blade's minimum and maximum width, minimum and maximum height.
    /// </summary>
    [FieldOffset(0)] public Vector4 Size;
    /// <summary>
    /// <c>colourBounds</c>: the zone's x0, z0, x1, z1 the colour map is stretched over.
    /// </summary>
    [FieldOffset(16)] public Vector4 ColourBounds;
    /// <summary>
    /// <c>pageBounds</c>: the page's x0, yMin, z0 and height span (yMax - yMin) for unpacking page-local blades.
    /// </summary>
    [FieldOffset(32)] public Vector4 PageBounds;
    /// <summary>
    /// <c>sway</c>: the sway amplitude along X, in units.
    /// </summary>
    [FieldOffset(48)] public float Sway;
    /// <summary>
    /// <c>range</c>: the grass layer's range.
    /// </summary>
    [FieldOffset(52)] public float Range;
    /// <summary>
    /// <c>frequency</c>: the sway's spatial frequency.
    /// </summary>
    [FieldOffset(56)] public float Frequency;
    /// <summary>
    /// <c>cross</c>: CROSSQUADS, two quads at right angles.
    /// </summary>
    [FieldOffset(60)] public uint Cross;
    /// <summary>
    /// <c>hasColourMap</c>: the patch has a colour map.
    /// </summary>
    [FieldOffset(64)] public uint HasColourMap;
    /// <summary>
    /// <c>coverage</c>: alpha to coverage on a multisampled target.
    /// </summary>
    [FieldOffset(68)] public uint Coverage;
    /// <summary>
    /// <c>wireframe</c>: draws flat green for the wireframe view.
    /// </summary>
    [FieldOffset(72)] public uint Wireframe;
    /// <summary>
    /// <c>sprite</c>: the sprite's bindless index.
    /// </summary>
    [FieldOffset(76)] public uint Sprite;
    /// <summary>
    /// <c>colourMap</c>: the colour map's bindless index.
    /// </summary>
    [FieldOffset(80)] public uint ColourMap;
    /// <summary>
    /// <c>nearDepth</c>: the bindless index of the scene depth the motion pass's near test reads.
    /// </summary>
    [FieldOffset(84)] public uint NearDepth;
    /// <summary>
    /// <c>pageSize</c>: the page's side in world units.
    /// </summary>
    [FieldOffset(88)] public float PageSize;
}