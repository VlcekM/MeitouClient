using System.Text.RegularExpressions;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Shadows;

namespace Meitou.Game.Rendering.Objects;

/// <summary>
/// The world's object shaders: the viewer's shared mesh shaders (<see cref="Shaders"/>, so fog, lighting and whatever is
/// added to them follow) given a per-instance model matrix (attributes 7 to 10, divisor 1) and a dithered cross-fade.
/// The patches are made on the source text at run time and fail loudly when an anchor has moved.
/// </summary>
/// <remarks>
/// Instance layout: the four rows of the System.Numerics matrix (the column-vector form GL reads when the matrix is uploaded
/// whole), whose last column is constant, so row 0's w and row 1's w carry <c>lo</c> and <c>hi</c>: a fragment is kept when
/// its dither value <c>d</c> in [0, 1) satisfies <c>lo &lt;= d &lt; hi</c>. A fully visible instance has lo 0 and hi 2.
/// Two draws of the two LOD levels of one instance split [0, 1) between them, so they never both cover a pixel.
/// With <c>uFadeMode</c> bit 1 (distant towns) hi comes per vertex from the distance to <c>uFadeEye</c> instead.
/// </remarks>
static class BuildingLodShaders
{
    /// <summary>
    /// The first of the four per-instance matrix rows' locations (7 to 10); the mesh's own inputs are below it.
    /// </summary>
    public const int InstanceLocation = 7;

    /// <summary>
    /// The shared mesh vertex shader given the per-instance matrix (its spare w column carrying the dither range, the interior and site data and the
    /// scaffold) and the distant towns' per-vertex fade.
    /// </summary>
    public static string Vertex()
    {
        string v = Shaders.MeshVertex;
        v = Replace(v, @"uniform\s+mat4\s+uModel\s*;", """
            layout(location = 7) in vec4 aInstance0;
            layout(location = 8) in vec4 aInstance1;
            layout(location = 9) in vec4 aInstance2;
            layout(location = 10) in vec4 aInstance3;
            uniform int uFadeMode;
            uniform vec3 uFadeEye;
            uniform vec3 uEye;
            uniform vec4 uFadeRange;
            out vec2 vRange;
            flat out float vInterior;
            flat out float vScaffold;
            out float vBuildY;
            out float vTopGap;
            flat out float vScaffoldTiling;
            out vec3 vWetPos;
            out vec2 vToAxis;
            #define uModel mat4(vec4(aInstance0.xyz, 0.0), vec4(aInstance1.xyz, 0.0), vec4(aInstance2.xyz, 0.0), vec4(aInstance3.xyz, 1.0))
            """);
        // invariant: the ground band pass (WorldObjectRenderer.PrepareBand) draws a part again next to another fragment stage and tests depth EQUAL.
        v = Replace(v, @"void\s+main\s*\(\s*\)\s*\{", """
            invariant gl_Position;
            void main()
            {
                vRange = vec2(aInstance0.w, aInstance1.w);
                vInterior = mod(aInstance2.w, 4.0);
                vScaffold = aInstance3.w;
                // A site (BuildingLodShaders.PackSite): the vertex's height over its part's mesh top, and the scaffold tiling.
                float site = floor(aInstance2.w / 4.0);
                vBuildY = aPosition.y / max(mod(site, 4096.0) * 0.1, 0.1);
                vTopGap = mod(site, 4096.0) * 0.1 - aPosition.y;   // a viewed shell's part carries its mesh top too (WorldObjectRenderer.Emit)
                vScaffoldTiling = floor(site / 4096.0) / 16.0;
                if ((uFadeMode & 1) == 1)
                {
                    float fd = length((uModel * vec4(aPosition, 1.0)).xyz - uFadeEye);
                    vRange = vec2(0.0, smoothstep(uFadeRange.x, uFadeRange.y, fd) * (1.0 - smoothstep(uFadeRange.z, uFadeRange.w, fd)));
                }
            """);
        // Projected relative to the eye (uViewProjection has no translation, WorldObjectRenderer.Draw): the instance's origin less the eye is one
        // subtraction of near values, exact, where the world position at tens of thousands of units steps by 0.004 and a mesh's layers a hair
        // apart (a ruin's plaster over its wall, plates over planks) fought for depth (docs/render-objects.md "Precision").
        v = Replace(v, @"gl_Position\s*=\s*uViewProjection\s*\*\s*p\s*;", """
                vec4 local = skin * vec4(aPosition, 1.0);
                // The vertex less the instance's origin, in the world's orientation, moved by a few units the origin picks (so two of a mesh do not wear the
                // same drops): where the wet world's drops and runs sit (AtmosphereShaders wetObject), small numbers at any place in the world.
                vWetPos = mat3(uModel) * local.xyz + fract(aInstance3.xyz * 0.371) * 7.0;
                vToAxis = -(mat3(uModel) * local.xyz).xz;   // from the vertex to the upright through the instance's origin
                gl_Position = uViewProjection * vec4(mat3(uModel) * local.xyz + (aInstance3.xyz - uEye), 1.0);
            """);
        return v;
    }

    /// <summary>
    /// The shared mesh fragment shader with the instances' dither, tint, scaffold, cut, optional studio (<paramref name="worldOnly"/> false),
    /// wet world, game lighting and ghost tint.
    /// </summary>
    /// <param name="solid">The variant for fully visible instances of a material without a cut-out: no <c>discard</c> anywhere, so the GPU
    /// tests depth before the fragment shader runs (a shader that may discard gets its depth test late). The same maths otherwise.</param>
    /// <param name="blended">The variant of the see-through items' blended pass (<see cref="OpacityDither"/>): premultiplied by the opacity, not
    /// dithered, and the glass bottles' glass (<see cref="WithGlass"/>).</param>
    /// <param name="worldOnly">When true (world objects, bands, blended glass), omits the character editor's studio shadow/sky and stage lighting
    /// (<c>OBJ_WORLD_ONLY</c>); false keeps them for <see cref="StageFragmentNative"/>.</param>
    public static string Fragment(bool solid = false, bool blended = false, bool worldOnly = true)
    {
        string f = Shaders.MeshFragment;
        f = WithInstanceInputs(f);
        if (worldOnly) f = f.Insert(f.IndexOf('\n') + 1, "#define OBJ_WORLD_ONLY\n");
        else f = WithStudio(f);
        f = WithDitherAndCut(f, solid, blended);
        f = WithWetWorld(f);
        f = WithGameLighting(f);
        f = WithEmissiveAndGhost(f);
        if (blended) f = WithGlass(f);
        return f;
    }

    /// <summary>
    /// The blended pass's output (WorldObjectRenderer.Premultiplied): an item's colour times its opacity map's red and one less it; a glass bottle
    /// (<see cref="Sky.MeshSurface.Glass"/>) as glass, its map's green the drink and blue how solid it is (GlassBottles), the drink's colour in the
    /// tint and the scene's copy in the second normal slot (WorldObjectRenderer.BlendedDraw).
    /// </summary>
    static string WithGlass(string f)
    {
        f = Replace(f, @"void\s+main\s*\(\s*\)\s*\{", GlassFunctions + "\nvoid main()\n{");

        // The wireframe (or LOD debug) colour replaces the scene: an alpha of 0 under the premultiplied blend.
        f = Literal(f, "if (uWireframe) { fragColour = vec4(uFlatColour, 1.0); return; }",
            "if (uWireframe) { fragColour = vec4(uFlatColour, 0.0); return; }");
        return Literal(f, "fragColour = vec4(colour, 1.0);", """
            float opacity = uAlphaSource == 4 ? texture(uDiffuse2, uv).r : 1.0;
            fragColour = vec4(colour * opacity, 1.0 - opacity);
            if ((uSurface & 128u) != 0u) fragColour = glassColour(colour, n, v, albedo, uv);
            """);
    }

    /// <summary>
    /// <c>glassColour</c>: a glass bottle's front face in the blended pass (docs/render-objects.md "Glass bottles"), replacing the scene: the
    /// scene's copy seen through both walls and the drink, bent as a thick lens bends it, plus the near wall's reflection and the far wall's,
    /// dimmed by the near wall and the drink. A reflection is the game lighting's specular of a smooth dielectric (kenshiLight with no albedo:
    /// the sun's, the sky's and the lamps', Fresnel in its terms). Where the map is solid (the neck, the cork) the lit texture.
    /// </summary>
    const string GlassFunctions = """
        uniform sampler2D uGlassScene;
        uniform mat4 uViewProjection;
        // A world point's place in the scene's copy (0 to 1; gl_FragCoord's, as the Vulkan viewport is not flipped, GlConventions.VkViewport).
        vec2 glassScreen(vec3 world)
        {
            vec4 c = uViewProjection * vec4(world - uEye, 1.0);
            return c.xy / c.w * 0.5 + 0.5;
        }
        // Where the scene's copy shows what the bent view ray from this fragment meets: the bend measured by projecting both rays a unit (10 cm) on,
        // at most 6 pixels (no depth keeps it off what stands in front of the bottle).
        vec2 glassBent(vec3 n, vec3 v, vec2 size)
        {
            vec2 here = gl_FragCoord.xy / size;
            vec2 bend = glassScreen(vWorld + refract(-v, n, 1.0 / 1.5)) - glassScreen(vWorld);
            float pixels = length(bend * size);
            return here + bend * min(1.0, 6.0 / max(pixels, 1e-4));
        }
        // A wall's reflection at normal n, dimmed by the haze (its own light is not added again: the copy already holds it), at most 16 so a
        // lamp's or the sun's glint on the smooth glass is no single blinding pixel.
        vec3 glassReflection(vec3 n, vec3 v)
        {
            vec3 r = kenshiLight(vec3(0.0), n, v, 0.96, vWorld);
            if (uFogDistance > 0.0) r *= atmoTransmittance(uEye, vWorld);
            return min(r, vec3(16.0));
        }
        vec4 glassColour(vec3 lit, vec3 n, vec3 v, vec3 albedo, vec2 uv)
        {
            vec4 map = texture(uDiffuse2, uv);
            float solid = map.b;
            float drink = map.g;
            float nv = clamp(dot(n, v), 0.02, 1.0);
            atmoMetalness = 0.0;
            atmoMetalDiffuse = 0.0;
            vec3 reflection = glassReflection(n, v);
            // The far wall where the view ray leaves a round bottle: its inner normal is this one mirrored across the plane facing the eye.
            vec3 far = glassReflection(normalize(2.0 * dot(n, v) * v - n), v);

            // The glass: the texture's hue mostly washed out, darker the denser the bottle's glass (the map's red) and the longer the path through
            // the wall (towards the silhouette, which draws the outline); the drink's colour under its level, its surface a darker line.
            float top = max(albedo.r, max(albedo.g, albedo.b));
            vec3 tint = mix(vec3(1.0), albedo / max(top, 1e-3), 0.55) * (1.0 - 0.3 * map.r);
            vec3 wall = pow(tint, vec3(min(1.0 / nv, 3.0)));
            vec3 drinkColour = mix(vec3(1.0), uTint, drink * 0.85) * (1.0 - 1.8 * drink * (1.0 - drink));
            float fresnel = 0.04 + 0.96 * pow(1.0 - nv, 5.0);
            vec2 size = vec2(textureSize(uGlassScene, 0));
            vec3 behind = textureLod(uGlassScene, glassBent(n, v, size), 0.0).rgb;
            vec3 through = (behind * wall + far * 0.6) * wall * drinkColour * (1.0 - fresnel);
            vec3 glass = through + reflection + lit * 0.06;
            return vec4(mix(glass, lit, solid), 0.0);
        }

        """;

    /// <summary>
    /// The instances' inputs and helpers, the vertex colour, a farm plant's tint and a site's grid, and the scaffold functions.
    /// </summary>
    static string WithInstanceInputs(string f)
    {
        f = Replace(f, @"#version\s+330\s+core", """
            #version 330 core
            in vec2 vRange;
            flat in float vInterior;
            in float vTopGap;
            flat in float vScaffold;
            in vec3 vWetPos;
            in vec2 vToAxis;
            uniform int uFadeMode;
            uniform sampler2D uInteriorMask;
            uniform bool uInteriorCut;
            uniform bool uHasInteriorMask;
            """ + "\n" + InteriorMaskRenderer.FrontGlsl + """
            float gridLine(float v) { float f = fract(v); return min(f, 1.0 - f); }
            float ditherValue() { return fract(52.9829189 * fract(dot(gl_FragCoord.xy, vec2(0.06711056, 0.00583715)))); }
            """ + OpacityDither.Function + """
            vec3 instanceTint(float v) { float p = -v - 1.0; return vec3(mod(p, 256.0), mod(floor(p / 256.0), 256.0), floor(p / 65536.0)) * (1.275 / 255.0); }
            """);
        // A negative spare M44 is a tint (a farm plant's, FarmPlants.PackTint).
        // A site's grid lies over the built part too, until it fades from the top down past f = 0.8 (above 1 - 5 (f - 0.8) none).
        f = Literal(f, "if (uUseVertexColour) albedo *= vColour.rgb;", """
            if (uUseVertexColour) albedo *= vColour.rgb;
            if (vScaffold < 0.0) albedo *= instanceTint(vScaffold);
            if (vScaffold > 2.0)
            {
                vec4 grid = scaffoldGrid(uv);
                albedo = mix(albedo, grid.rgb, 1.0 - (vScaffold - 10000.0 - 0.8) * 5.0 < vBuildY ? 0.0 : grid.a);
            }
            """);
        f = Replace(f, @"void\s+main\s*\(\s*\)\s*\{", ScaffoldFunctions + "\nvoid main()\n{");

        // A site takes no dust: the game builds its parts' material without DUST (docs/formats/runtime-materials.md, buildings under construction).
        f = Literal(f, "if (((uSurface & 1u) != 0u || ((uSurface & 16u) != 0u && uWeatherDust.w > 0.5)) && dustAmount > 0.0)",
            "if ((((uSurface & 1u) != 0u && vScaffold < 2.0) || ((uSurface & 16u) != 0u && uWeatherDust.w > 0.5)) && dustAmount > 0.0)");

        // Terrain-object blend covers all eligible outdoor building parts and map features (uFadeMode bit 4), using the per-mesh band height (bits
        // 8..15)
        // while strictly excluding interiors, inward walls of opened shells, pixels inside an interior mask, construction sites and placement ghosts.
        f = Literal(f, """
            bool groundBlendOn = (uSurface & (1u | 16u)) != 0u && !inside && !giInterior;
            float groundBlendBand = TOB_HEIGHT;
            """, """
            bool groundBlendOn = (uFadeMode & 4) != 0 && vScaffold < 2.0 && !inside && !giInterior
                && (shell <= 0.25 || atmoStreet)
                && uFlatColour.x >= -0.5 && dot(uFlatColour, uFlatColour) == 0.0;
            if (groundBlendOn && uHasInteriorMask)
            {
                vec4 ir = texelFetch(uInteriorMask, ivec2(gl_FragCoord.xy), 0);
                float id = 1.0 / gl_FragCoord.w;
                bool irFloor = ir.g < 0.0 && -ir.g >= ir.a - 0.3;
                float irBack = (irFloor ? ir.a + 24.0 : ir.a) + 1.5;
                if (ir.a > 0.0 && id < irBack && id > interiorFront(ir) || interiorFromEye(ir, id)) groundBlendOn = false;
            }
            float groundBlendBand = max(float((uFadeMode >> 8) & 255), 1.0) * (1.0 / 16.0);
            """);

        return f;
    }

    /// <summary>
    /// The editor's studio: its lighting, shadow and sky on the platform, and its depth draw's cut-outs.
    /// </summary>
    static string WithStudio(string f)
    {
        // The editor's studio (Meitou, previewsun; CharacterRenderer.Studio): the platform lit as the character on it, the character's shadow and its
        // sky's occlusion on it (the view block's interior-cut fields: the native port leaves view.* and the bindless tables as they are).
        f = Replace(f, @"void\s+main\s*\(\s*\)\s*\{", Characters.StudioShaders.Functions + "\nvoid main()\n{");
        // A studio depth draw (a fog distance of -5, the platform casting into the studio's maps): its cut-outs only.
        f = Literal(f, "vec3 l = normalize(uLightDir);",
            "if (uFogDistance < -4.5) { fragColour = vec4(0.0); return; }\n            vec3 l = normalize(uLightDir);");

        // MEITOU_STUDIO_DEBUG=1: the studio's shadow and sky shown as colours.
        string studioDebug = Environment.GetEnvironmentVariable("MEITOU_STUDIO_DEBUG") == "1"
            ? "    colour = vec3(shade, studioSky(vWorld, n), 0.0);"
            : "";
        f = Literal(f, "if (uFogDistance < -1.5) colour = stageLight(albedo, n, v, normalize(uLightDir), glossLit, uFogDistance < -2.5);", """
            if (uFogDistance < -3.5)
            {
                vec3 sl = normalize(uLightDir);
                float shade = studioShadow(vWorld, n, sl);
                vec3 sky = studioAmbient(n, studioSky(vWorld, n));
                vec3 sh = normalize(sl + v);
                float sd = max(dot(n, sl), 0.0);
                float sspec = pow(max(dot(n, sh), 0.0), 8.0 + 56.0 * gloss) * gloss * uSpecular * 0.6;
                colour = albedo * (sky + sd * vec3(1.0, 0.92, 0.80) * 1.9 * shade) + sspec * sd * vec3(1.0, 0.92, 0.80) * 1.9 * shade;
            """ + studioDebug + """
            }
            else if (uFogDistance < -1.5) colour = stageLight(albedo, n, v, normalize(uLightDir), glossLit, uFogDistance < -2.5);
            """);

        return f;
    }

    /// <summary>
    /// The dither range and the cut volumes' test (none of it in the <paramref name="solid"/> variant, which never discards).
    /// </summary>
    static string WithDitherAndCut(string f, bool solid, bool blended)
    {
        const string alphaDiscard = @"if\s*\(\s*uAlphaThreshold\s*>\s*0\.0\s*&&\s*alpha\s*<\s*uAlphaThreshold\s*\)\s*discard\s*;";
        if (solid) return Replace(f, alphaDiscard, "");

        // A see-through item (uAlphaSource 4, AlphaSource.Opacity) where it is not blended: its opacity map, in the second diffuse slot, against
        // the dither.
        if (!blended)
        {
            f = Replace(f, alphaDiscard, "if (uAlphaThreshold > 0.0 && alpha < uAlphaThreshold) discard;\n"
                + "            if (uAlphaSource == 4 && opacityDither() >= texture(uDiffuse2, uv).r) discard;");
        }

        return Replace(f, @"void\s+main\s*\(\s*\)\s*\{", CutVolumes + """

            void main()
            {
                if (vRange.y < 1.0 || vRange.x > 0.0)
                {
                    float dv = ditherValue();
                    if (dv < vRange.x || dv >= vRange.y) discard;
                }
                if ((uFadeMode & 2) != 0 && inCutVolume(vWorld)) discard;
            """ + ScaffoldTest);
    }

    /// <summary>
    /// The wet world's runs, film and drops.
    /// </summary>
    static string WithWetWorld(string f)
    {
        // The wet world (Meitou): runs, a film and drops on what the rain wets (the world's view only).
        f = Literal(f, """
            albedo = wetSurface.rgb;
            glossLit = wetSurface.a;
            """, """
            albedo = wetSurface.rgb;
            float dryGloss = glossLit;
            glossLit = wetSurface.a;
            #ifndef NO_WET_WORLD
            if (uWetWorld > 0.5 && uFogDistance > 0.0 && (uSurface & 2u) == 0u && !inside && !giInterior)
                wetObject(vWetPos, max(length(dFdx(vWetPos)), length(dFdy(vWetPos))), dryGloss, uWeatherWet.x, uWeatherWet.y, normalize(uLightDir), n, albedo, glossLit);
            #endif
            """);

        return f;
    }

    /// <summary>
    /// The game sky's lighting in place of the viewer's, with the metalness.
    /// </summary>
    static string WithGameLighting(string f)
    {
        f = WithMaterialMaps(f);
        f = WithRoomAndRoughness(f);
        return WithSkyLighting(f);
    }

    /// <summary>
    /// Map selectors and samplers. A DUAL material needs each diffuse alpha before the vertex blend for its own gloss and custom channels.
    /// </summary>
    static string WithMaterialMaps(string f)
    {
        f = Literal(f, "uniform sampler2D uNormal;", $$"""
            uniform sampler2D uNormal;
            uniform sampler2D uMetal;
            uniform uint uMetalMap;
            #ifdef OBJ_PBR_MASKS
            uniform sampler2D uMetal2;
            uniform uint uMetalMap2;
            uniform sampler2D uEmissiveTex;
            uniform uint uEmissiveMap;
            uniform bool uIsPbr;
            uniform uint uPbrChannels;
            uniform uint uPbrChannels2;
            uniform bool uFlipNormalGreen;
            uniform float uEmissiveMult;
            {{PbrChannels.PickShader}}

            HALF vec4 objectChannels(vec4 mask, bool hasMask, uint channels, float diffuseAlpha, float defaultGloss)
            {
                // Vanilla metalness maps use red, including a vanilla layer paired with a PBR one.
                if (channels == 0u) return vec4(1.0, hasMask ? mask.r : 0.0, defaultGloss, 0.0);

                return pbrValues(mask, hasMask, channels, diffuseAlpha, defaultGloss);
            }
            #endif
            """);

        if (!PbrMaterialMode.AnyObjectPbr) return f;

        f = f.Insert(f.IndexOf('\n') + 1, "#define OBJ_PBR_MASKS\n");
        f = Literal(f, "vec4 base = vec4(0.72, 0.72, 0.72, 1.0);", """
            vec4 base = vec4(0.72, 0.72, 0.72, 1.0);
            HALF vec2 layerAlpha = vec2(1.0);
            """);
        f = Literal(f, "if (uHasDual) base = mix(base, sampleMap(uDiffuse2, uv, n), blend);", """
            if (uHasDual)
            {
                vec4 second = sampleMap(uDiffuse2, uv, n);
                layerAlpha = vec2(base.a, second.a);
                base = mix(base, second, blend);
            }
            """);
        return Literal(f, "vec3 tn = decodeNormal(nm);", """
            vec3 tn = decodeNormal(nm);
            if (uFlipNormalGreen) tn.y = -tn.y;
            """);
    }

    /// <summary>
    /// Compute room membership and unpack masks before the weather block so dust, wetness and terrain-object blend see true surface roughness.
    /// Triplanar map features sample via world-space projection.
    /// </summary>
    static string WithRoomAndRoughness(string f)
    {
        return Literal(f, "float glossLit = gloss * uSpecular;", """
            giInterior = mod(floor(vInterior), 2.0) > 0.5;
            // A wall of the shell of a building whose inside is viewed (the instance's half, WorldObjectRenderer.Emit) that does not face the
            // building's middle is seen from the street, whatever hidden part hangs over it (a cornice, a jetty), and so is what faces up (a
            // plinth, a ledge, the top of a wall the view cuts): lit as the outside. Lit as the room, a
            // ledge under the hidden eaves and a cut wall's top took the room's light (light squares and rims on the outside). The mark (surface bit 30) also
            // tells the traced sun's rays to pass what the view hides (TracedSunShaders): under hidden floors and eaves these were black; lit
            // without any shadow or probe instead, they were flat and bright in another caster's shadow.
            float shell = fract(vInterior);
            atmoStreet = false;
            if (shell > 0.25)
            {
                vec3 shellFace = cross(dFdx(vWorld), dFdy(vWorld));
                if (dot(shellFace, uEye - vWorld) < 0.0) shellFace = -shellFace;
                shellFace /= max(length(shellFace), 1e-20);
                // The triangle's own plane, not the shading normal: a bevel shaded smooth and a rough stone's normal map left lines and speckles in the room.
                // A shell holding the rooms (three quarters, ShellHoldsRooms: the Ash Dome, Ancient Lab upper floors) keeps its faces turned up in the
                // room, and uses a looser outward threshold (-0.15 instead of 0.3) so curved inner wall facets, ribs and panel bevels do not flip to
                // outdoor GI and form blotches.
                float wallDot = shell > 0.6 ? -0.15 : 0.3;
                atmoStreet = shellFace.y > 0.5 && shell < 0.6 || (abs(shellFace.y) <= 0.5 && dot(shellFace.xz, vToAxis) <= wallDot * length(vToAxis));
            }
            if (atmoStreet) giInterior = false;
            #ifdef OBJ_PBR_MASKS
            bool hasMask = uMetalMap != 0u;
            HALF vec4 raw = hasMask ? sampleMap(uMetal, uv, geometricNormal) : vec4(0.0);
            HALF vec4 material = objectChannels(raw, hasMask, uPbrChannels, uHasDual ? layerAlpha.x : base.a, uHasDual ? layerAlpha.x : gloss);

            if (uIsPbr && uHasDual)
            {
                bool hasMask2 = uMetalMap2 != 0u;
                HALF vec4 raw2 = hasMask2 ? sampleMap(uMetal2, uv, geometricNormal) : vec4(0.0);
                material = mix(material, objectChannels(raw2, hasMask2, uPbrChannels2, layerAlpha.y, layerAlpha.y), blend);
            }

            if (uIsPbr) gloss = clamp(material.z, 0.0, 1.0);
            #endif
            float glossLit = gloss * uSpecular;
            """);
    }

    /// <summary>
    /// Compute the viewer's plain lighting only where the game sky's lighting does not replace it.
    /// </summary>
    static string WithSkyLighting(string f)
    {
        f = Literal(f, "if (uFogDistance > 0.0 && uAtmoParams.x > 0.5) colour = kenshiLight(albedo, n, v, glossLit, vWorld);", "");
        return Literal(f, """
            vec3 l = normalize(uLightDir);
            vec3 v = normalize(uEye - vWorld);
            float diff = max(dot(n, l), 0.0);
            float hemi = 0.5 + 0.5 * n.y;
            vec3 ambient = mix(vec3(0.22, 0.20, 0.18), vec3(0.42, 0.45, 0.50), hemi);
            vec3 h = normalize(l + v);
            float spec = pow(max(dot(n, h), 0.0), 8.0 + 56.0 * gloss) * gloss * uSpecular * 0.5;
            vec3 sunLight = vec3(1.0, 0.97, 0.92);
            vec3 colour = albedo * (ambient + diff * sunLight) + spec * diff * sunLight;
            """, """
            vec3 v = normalize(uEye - vWorld);
            vec3 colour;
            // The game's metalness map (objects.hlsl), or unified PBR mask (ORM / RMA / MEWA),
            // then the named metal textures (MetalTextures): what has no colour of its own; rust and paint are saturated.
            #ifdef OBJ_PBR_MASKS
            atmoMetalness = material.y;
            atmoAo = material.x;
            atmoIsPbr = uIsPbr;
            atmoIsMewa = uIsPbr && (pbrIsMewa(uPbrChannels) || (uHasDual && blend > 0.5 && pbrIsMewa(uPbrChannels2)));
            bool runMetalHeuristic = (uSurface & 32u) != 0u && !uIsPbr;
            #else
            atmoMetalness = uMetalMap != 0u ? sampleMap(uMetal, uv, geometricNormal).r : 0.0;
            bool runMetalHeuristic = (uSurface & 32u) != 0u;
            #endif
            if (runMetalHeuristic)
            {
                float top = max(baseAlbedo.r, max(baseAlbedo.g, baseAlbedo.b));
                float baseLow = min(baseAlbedo.r, min(baseAlbedo.g, baseAlbedo.b));
                float bare = smoothstep(0.04, 0.16, top) * (1.0 - smoothstep(0.3, 0.6, 1.0 - baseLow / max(top, 1e-3))) * 0.3;
                bare *= 1.0 - groundBlend;
                atmoMetalness = max(atmoMetalness, bare);
                atmoMetalDiffuse = 0.85;
                glossLit = mix(glossLit, mix(0.3, 0.75, glossLit), bare);
            }
            atmoMetalness *= 1.0 - groundBlend;
            if (uFogDistance > 0.0 && uAtmoParams.x > 0.5) colour = kenshiLight(albedo, n, v, glossLit, vWorld);
            else
            {
                vec3 l = normalize(uLightDir);
                float diff = max(dot(n, l), 0.0);
                float hemi = 0.5 + 0.5 * n.y;
                vec3 ambient = mix(vec3(0.22, 0.20, 0.18), vec3(0.42, 0.45, 0.50), hemi);
                #ifdef OBJ_PBR_MASKS
                ambient *= atmoAo;
                #endif
                vec3 h = normalize(l + v);
                float spec = pow(max(dot(n, h), 0.0), 8.0 + 56.0 * gloss) * gloss * uSpecular * 0.5;
                vec3 sunLight = vec3(1.0, 0.97, 0.92);
                colour = albedo * (ambient + diff * sunLight) + spec * diff * sunLight;
            }
            #ifdef OBJ_PBR_MASKS
            atmoAo = 1.0;
            atmoIsPbr = false;
            atmoIsMewa = false;
            #endif
            """);
    }

    /// <summary>
    /// The EMISSIVE glow while the lights are on, and the placement ghost's tint.
    /// </summary>
    static string WithEmissiveAndGhost(string f)
    {
        // An EMISSIVE material glows only while its building's lights are on (the instance's spare component carries 2 when they are off,
        // WorldObjectRenderer.Emit). A scalar selector overrides normal alpha even when a texel's emission is zero.
        f = Literal(f, "if (uEmissive) colour += albedo * (1.0 - nm.a) * 3.2;", """
            #ifdef OBJ_PBR_MASKS
            bool pbrLitOn = !uEmissive || floor(vInterior) < 1.5;
            if (uEmissiveMap != 0u && pbrLitOn) colour += sampleMap(uEmissiveTex, uv, geometricNormal).rgb * uEmissiveMult;
            else if (pbrLitOn && material.w > 0.0) colour += baseAlbedo * material.w * uEmissiveMult;
            else if (pbrLitOn && uEmissive && (uPbrChannels & 0xF000u) == 0u) colour += albedo * (1.0 - nm.a) * 3.2;
            #else
            if (uEmissive && floor(vInterior) < 1.5) colour += albedo * (1.0 - nm.a) * 3.2;
            #endif
            """);

        // The placement ghost (docs/render-objects.md "Placement ghost"): positive uFlatColour applies the Faithful colour tint; negative x selects
        // Meitou's normal-colour modes (-1 active placing with white highlight sheen, -2 blocked with subtle red rim, -3 settled queued ghost).
        f = Literal(f, "fragColour = vec4(colour, 1.0);\n", """
            if (uFlatColour.x < -0.5)
            {
                vec3 ghostView = normalize(uEye - vWorld);
                float ghostRim = pow(1.0 - max(dot(n, ghostView), 0.0), 2.1);
                if (uFlatColour.x > -1.5)
                    colour = colour * 1.02 + vec3(0.03) + vec3(0.18) * ghostRim;
                else if (uFlatColour.x > -2.5)
                    colour = colour * 0.94 + vec3(0.12, 0.02, 0.01) + vec3(0.28, 0.04, 0.02) * ghostRim;
                else
                {
                    float luma = dot(colour, vec3(0.299, 0.587, 0.114));
                    colour = mix(colour, vec3(luma), 0.24) * 0.80 + vec3(0.05, 0.04, 0.02);
                }
            }
            else if (dot(uFlatColour, uFlatColour) > 0.0)
                colour = mix(colour, colour * uFlatColour * 1.6 + uFlatColour * 0.12, 0.7);
            fragColour = vec4(colour, 1.0);
            """);

        return f;
    }

    /// <summary>
    /// The scaffold of an unfinished building (docs/game/buildings-production.md "Construction look"): <c>vScaffold</c> is the instance matrix's
    /// spare M44, 1 for every ordinary instance and <see cref="ScaffoldBase"/> plus the look's f for a site. Above 1.2 f of the part's mesh top only
    /// the grid (<c>construction.dds</c> at the mesh coordinates x the tiling, alpha above 0.7) is kept; without the texture (not loaded) a
    /// procedural grid stands in.
    /// </summary>
    public const float ScaffoldBase = 10000;

    /// <summary>
    /// What a site adds to the instance's M34 (whose low two bits are its interior and lights flags): 4 x (the part's mesh top in decimetres, 1-4095,
    /// + 4096 x round(16 x <c>scaffolding tex scale</c>), 0-255; 1 when the field is 0 or absent), exact in a float.
    /// </summary>
    public static float PackSite(float top, float tiling)
    {
        int t = Math.Clamp((int)MathF.Round(top * 10), 1, 4095);
        int s = Math.Clamp((int)MathF.Round((tiling > 0 ? tiling : 1) * 16), 0, 255);
        return 4 * (t + 4096 * s);
    }

    /// <summary>
    /// The largest tint channel <see cref="FarmPlants.PackTint"/> keeps (a plant's brightness goes to 1.1); <c>instanceTint</c> has the same
    /// number.
    /// </summary>
    public const float TintRange = 1.275f;

    /// <summary>
    /// The grid and its helpers (<c>uScaffold</c>: the push spare's upper bits, index + 1, 0 not loaded), at the tiled mesh coordinates
    /// (objects.hlsl).
    /// </summary>
    const string ScaffoldFunctions = """
            in float vBuildY;
            flat in float vScaffoldTiling;
            uniform sampler2D uScaffold;
            vec4 scaffoldGrid(vec2 uv)
            {
                if (((uSurface >> 8u) & 0xFFFFu) != 0u) return texture(uScaffold, uv * vScaffoldTiling);
                float cell = 0.12;
                bool onGrid = gridLine(vWorld.y * cell) < 0.06 || gridLine((vWorld.x + vWorld.z) * cell) < 0.06 || gridLine((vWorld.x - vWorld.z) * cell) < 0.06;
                return vec4(0.35, 0.3, 0.25, onGrid ? 1.0 : 0.0);
            }
        """;

    /// <summary>
    /// The site's clip in the fragment: above 1.2 f of the part's mesh top only the scaffold grid's opaque texels (alpha above 0.7) are kept.
    /// </summary>
    const string ScaffoldTest = """
                if (vScaffold > 2.0 && (vScaffold - 10000.0) * 1.2 < vBuildY && scaffoldGrid(vUv * uTile).a <= 0.7) discard;
        """;

    /// <summary>
    /// The view's cut volumes (convex footprint and height range each): a fragment of a cut draw (fadeMode bit 2) inside one is left out. The shadow
    /// side of the cut into viewed buildings (WorldObjectRenderer.ShadowCut), and the selection mask's floor (WorldObjectRenderer.DrawSelectionMask);
    /// the main view has none.
    /// </summary>
    const string CutVolumes = """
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
        """;

    /// <summary>
    /// The caster's fragment shader with the same clip, so a site's shadow is its built part and scaffold; and the dither range taken at its middle
    /// (a caster has no dither): of an instance's two blending levels exactly one casts, and a distant town casts only where it is drawn (the
    /// camera's distance fade). Without that test the Hub's baked distant mesh, the intact town, cast its roofs' shadows into the ruins at every
    /// distance.
    /// </summary>
    static string Depth()
    {
        string f = ShadowShaders.MeshDepthFragment;
        f = Replace(f, @"in\s+vec2\s+vUv\s*;", """
            in vec2 vUv;
            in vec3 vWorld;
            in vec2 vRange;
            flat in float vScaffold;
            float gridLine(float v) { float f = fract(v); return min(f, 1.0 - f); }
            uniform sampler2D uDiffuse2;
            """ + OpacityDither.Function);

        // A see-through item casts through the dither (a still pattern, which the shadow's filter blurs).
        return Replace(f, @"void\s+main\s*\(\s*\)\s*\{",
            "uniform uint uSurface;\nuniform int uFadeMode;\n" + ScaffoldFunctions + "\n" + CutVolumes
            + "\nvoid main()\n{\n    if (vRange.x > 0.5 || vRange.y <= 0.5) discard;\n"
            + "    if ((uFadeMode & 2) != 0 && inCutVolume(vWorld)) discard;\n"
            + "    if (uAlphaSource == 4 && opacityDither() >= texture(uDiffuse2, vUv * uTile).r) discard;\n" + ScaffoldTest);
    }

    // ---- the native model (docs/renderer-native.md 3.3, step O) ----

    /// <summary>
    /// The objects' push constants (<see cref="ObjectPush"/> is the C# side; std430, 128 bytes): <see cref="NativeShaders.MeshPushMembers"/>
    /// without what these programs never vary (the head textures, <c>uHasHead</c> and <c>uSkinned</c>, which the GL code set to 0 once, are
    /// constants false here; <c>uCoverage</c> is foliage's), plus the dither fade's mode and range.
    /// </summary>
    public const string PushMembers = """
            vec3 tint;
            float triplanarScale;
            vec3 flatColour;
            float alphaThreshold;
            vec2 tile;
            float specular;
            int alphaSource;
            int alphaChannel;
            int greyChannel;
            uint diffuse;
            uint normal;
            uint diffuse2;
            uint normal2;
            int fadeMode;
            bool normalSwizzled;
            bool hasDiffuse;
            bool hasNormal;
            bool hasDual;
            bool triplanar;
            bool emissive;
            bool useVertexColour;
            uint metalMap;
            uint spare;
            vec4 fadeRange;
        """;

    /// <summary>
    /// What these programs map beyond <see cref="NativeShaders.Map"/>: the fade (the eye is the view's), and the constants.
    /// </summary>
    static readonly Dictionary<string, string> Own = new()
    {
        ["uFadeMode"] = "pc.fadeMode",
        ["uFadeEye"] = "view.eye",
        ["uFadeRange"] = "pc.fadeRange",
        // A glass bottle's scene copy rides in the second normal slot of its blended draws (WorldObjectRenderer.AddBlended); read only for those.
        ["uGlassScene"] = "textures2D[pc.normal2]",
        // The interior cut: the view's mask, for the draws of map features over it (fadeMode bit 2, WorldObjectRenderer.Batch.Cut).
        ["uInteriorCut"] = "(view.interiorCut != 0u && (pc.fadeMode & 2) != 0)",
        ["uHasInteriorMask"] = "(view.interiorCut != 0u)",
        ["uCutVolumes"] = "view.cutVolumes",
        ["uCutRanges"] = "view.cutRanges",
        ["uCutPlanes"] = "view.cutPlanes",
        ["uSkinned"] = "false",
        ["uHasHead"] = "false",
        // The wireframe is bit 64 of the push spare; metalMap packs metal1 + 1 in the low 16 bits and metal2 + 1 (DUAL) in the high 16 bits.
        ["uWireframe"] = "((pc.spare & 64u) != 0u)",
        ["uMetalMap"] = "(pc.metalMap & 0xFFFFu)",
        ["uMetalMap2"] = "(pc.metalMap >> 16u)",
        ["uMetal"] = "textures2D[max(pc.metalMap & 0xFFFFu, 1u) - 1u]",
        ["uMetal2"] = "textures2D[max(pc.metalMap >> 16u, 1u) - 1u]",
        ["uAlphaChannel"] = "(pc.alphaChannel & 3)",
        ["uGreyChannel"] = "bitfieldExtract(pc.greyChannel, 0, 8)",
        ["uEmissiveMap"] = "(uint(pc.fadeMode) >> 16u)",
        ["uEmissiveTex"] = "textures2D[max(uint(pc.fadeMode) >> 16u, 1u) - 1u]",
        ["uIsPbr"] = "((pc.fadeMode & 8) != 0)",
        ["uPbrChannels"] = "(uint(pc.alphaChannel) >> 8u)",
        ["uPbrChannels2"] = "(uint(pc.greyChannel) >> 8u)",
        ["uFlipNormalGreen"] = "((pc.fadeMode & 32) != 0)",
        ["uEmissiveMult"] = "(float(pc.spare >> 24u) * (1.0 / 16.0))",
        // The scaffold grid (construction.dds): bits 8..23 of pc.spare hold its bindless index + 1 (WorldObjectRenderer.RecordDraws); read only
        // when not 0 (bits 24..31 carry quantized emissiveMult).
        ["uScaffold"] = "textures2D[max((pc.spare >> 8u) & 0xFFFFu, 1u) - 1u]",
        // Read only under uHasHead (never): any valid bindless entry.
        ["uHeadDiffuse"] = "textures2D[pc.diffuse]",
        ["uHeadNormal"] = "textures2D[pc.normal]",
    };

    /// <summary>
    /// The vertex shader in the native model (the push block, the view's eye for the fade).
    /// </summary>
    public static string VertexNative() => NativeShaders.Port(Vertex(), NativeShaders.Map(Own), PushMembers);

    /// <summary>
    /// The colour program; the full one (not <paramref name="solid"/>) also has the interior cut (<see cref="InteriorMaskRenderer.WithCut"/>).
    /// <paramref name="lean"/>: lit without the sun shadows and probe GI (<see cref="LeanLighting"/>). <paramref name="feedback"/>: enables
    /// GPU texture mip feedback writes to set 2 binding 0. <paramref name="groundBlend"/>: includes terrain-object blend code; false compiles a
    /// lean variant without the ground material sampler block for reflections, interiors, props and distant draws.
    /// </summary>
    public static string FragmentNative(bool solid = false, bool lean = false, bool feedback = false, bool groundBlend = true) =>
        FragmentNative(solid, lean ? LightingMode.Lean : LightingMode.Full, feedback, groundBlend);

    /// <summary>
    /// <see cref="FragmentNative(bool, bool, bool, bool)"/> with an explicit <see cref="LightingMode"/>.
    /// </summary>
    internal static string FragmentNative(bool solid, LightingMode lighting, bool feedback = false, bool groundBlend = true)
    {
        string f = solid ? Fragment(true) : InteriorMaskRenderer.WithCut(Fragment());
        f = LeanLighting.Define(f, lighting);
        if (!groundBlend) f = f.Insert(f.IndexOf('\n') + 1, "#define NO_GROUND_BLEND\n");
        string native = Gi.GiResolveShaders.WithAlbedo(NativeShaders.Port(f, NativeShaders.Map(Own), PushMembers));
        return feedback ? TextureFeedback.EnableShader(native, metalMap: true, earlyDepth: solid) : native;
    }

    /// <summary>
    /// The character editor stage platform's fragment shader (<c>WorldObjectRenderer.DrawStageProp</c>, <c>RecordStagePropDepth</c>): keeps the
    /// studio shadow/sky and <c>stageLight</c>, and drops ground blend, world lighting and wet-world rain drops which never run on the stage.
    /// </summary>
    internal static string StageFragmentNative()
    {
        string f = Fragment(solid: false, blended: false, worldOnly: false);
        f = LeanLighting.Define(f, LightingMode.Lean | LightingMode.NoWetWorld);
        f = f.Insert(f.IndexOf('\n') + 1, "#define NO_GROUND_BLEND\n");
        return Gi.GiResolveShaders.WithAlbedo(NativeShaders.Port(f, NativeShaders.Map(Own), PushMembers));
    }

    /// <summary>
    /// The ground band pass's program (WorldObjectRenderer.PrepareBand; docs/render-objects.md "Terrain-object blend"): the full colour program, drawn
    /// again over a part the scene drew with the program without the band, keeping only the band's pixels. A pixel out of every band's reach leaves
    /// at once by the band's own first test, one the band leaves bare after it, so only the band pays for its code.
    /// </summary>
    public static string BandNative(bool lean = false) => BandNative(lean ? LightingMode.Lean : LightingMode.Full);

    /// <summary>
    /// <see cref="BandNative(bool)"/> with an explicit <see cref="LightingMode"/>.
    /// </summary>
    internal static string BandNative(LightingMode lighting)
    {
        string f = InteriorMaskRenderer.WithCut(Fragment());
        f = LeanLighting.Define(f, lighting);
        f = Replace(f, @"void\s+main\s*\(\s*\)\s*\{", BandSpan + """
            void main()
            {
                {
                    if (uGroundBlend <= 0.5 || uFogDistance <= 0.0 || uAtmoParams.x <= 0.5
                        || (uFadeMode & 4) == 0 || vScaffold >= 2.0 || (uSurface & (2u | 4u | 8u | 64u | 128u)) != 0u
                        || uAlphaSource == 4 || uEmissive || uGroundHasFine == 0 || uGroundFineCells.x <= 0.0 || uAtmoMaps.w <= 0.0) discard;
                    float bandH = max(float((uFadeMode >> 8) & 255), 1.0) * (1.0 / 16.0);
                    vec2 span = bandSpan();
                    vec3 bandEye = uEye - vWorld;
                    float bandDistSq = dot(bandEye, bandEye);
                    float bandAbove = vWorld.y - groundBlendHeight(vWorld.xz);
                    if (bandDistSq > 3600.0 * 3600.0 || bandAbove < span.x || bandAbove > span.y) discard;
                    float maxDisp = uGroundDisplace.x > 0.0 && bandDistSq < uGroundDisplace.y * uGroundDisplace.y ? GROUND_DISPLACE_MOST : 0.35;
                    float bNoise = tobNoise(vWorld, max(bandH, TOB_HEIGHT));
                    if (bandAbove > tobVisReach(bNoise, bandH) + maxDisp) discard;
                    groundBlendCachedNoise = bNoise;
                }
            """);
        f = Literal(f, "vec3 v = normalize(uEye - vWorld);",
            "if (groundBlend <= 0.0) discard;\n            vec3 v = normalize(uEye - vWorld);");
        string native = Gi.GiResolveShaders.WithAlbedo(NativeShaders.Port(f, NativeShaders.Map(Own), PushMembers));
        const string version = "#version 450\n";
        return version + "layout(early_fragment_tests) in;\n" + native[version.Length..];
    }

    /// <summary>
    /// <c>bandSpan()</c>: the heights over the ground between which a part's band can draw, its band height in <c>uFadeMode</c>'s bits 8 to 15 in
    /// sixteenths (WorldObjectRenderer.Emit): from a little under the ground to its sand's highest reach (<c>tobReach</c>) and 4 units over it.
    /// </summary>
    const string BandSpan = """
        vec2 bandSpan()
        {
            float h = max(float((uFadeMode >> 8) & 255), 1.0) * (1.0 / 16.0);
            float visTop = tobVisReach(1.0, h);
            float most = uGroundDisplace.x <= 0.0 ? 2.5 : 10.0;   // GROUND_DISPLACE_MOST
            return vec2(-max(2.0, 0.5 * h) - most, visTop + most);
        }

        """;

    /// <summary>
    /// How far past <c>bandSpan</c> the band pass's clipping keeps a face (<see cref="BandVertexNative"/>), in world units: the ground under a face
    /// is read at its corners and taken as straight between them, where it bends.
    /// </summary>
    const float BandClipMargin = 4;

    /// <summary>
    /// The band pass's vertex shader (WorldObjectRenderer.PrepareBand) where the device clips by distance (<see cref="IGpuContext.HasClipDistance"/>):
    /// <see cref="VertexNative"/> clipped to <c>bandSpan</c> over the ground under each vertex, <see cref="BandClipMargin"/> to spare, so the
    /// rasteriser drops the upper walls and roofs before <see cref="BandNative"/>'s first test runs. Depth uses <c>SceneCompare</c> with a 2-ULP
    /// viewer bias so clipped triangles pass without losing occlusion against closer geometry.
    /// </summary>
    public static string BandVertexNative()
    {
        string v = Vertex();
        string declarations = "uniform vec4 uGroundDisplace;\n" + Shaders.GroundHeight + "\n" + GroundBandShaders.ReachFunctions + "\n" + BandSpan;
        v = Replace(v, @"invariant\s+gl_Position\s*;", declarations + "invariant gl_Position;");
        v = Literal(v, "gl_Position = uViewProjection * vec4(mat3(uModel) * local.xyz + (aInstance3.xyz - uEye), 1.0);", $$"""
            gl_Position = uViewProjection * vec4(mat3(uModel) * local.xyz + (aInstance3.xyz - uEye), 1.0);
            vec3 bandWorld = mat3(uModel) * local.xyz + aInstance3.xyz;
            float bandAbove = bandWorld.y - groundBlendHeight(bandWorld.xz);
            vec2 span = bandSpan();
            gl_ClipDistance[0] = bandAbove - span.x + {{GroundBandShaders.F(BandClipMargin)}};
            gl_ClipDistance[1] = span.y + {{GroundBandShaders.F(BandClipMargin)}} - bandAbove;
            """);
        return NativeShaders.Port(v, NativeShaders.Map(Own), PushMembers);
    }

    /// <summary>
    /// The see-through items' blended program (<see cref="Fragment"/> <c>blended</c>): drawn after the GI's resolve, so it reads the probes itself.
    /// </summary>
    public static string BlendedNative(bool feedback = false)
    {
        string f = InteriorMaskRenderer.WithCut(Fragment(blended: true));
        f = f.Insert(f.IndexOf('\n') + 1, "#define NO_GROUND_BLEND\n");
        string native = Gi.GiResolveShaders.WithAlbedo(NativeShaders.Port(f, NativeShaders.Map(Own), PushMembers), inShader: true);
        return feedback ? TextureFeedback.EnableShader(native, metalMap: true, earlyDepth: false) : native;
    }

    /// <summary>
    /// <see cref="ShadowShaders.MeshDepthFragment"/> for <see cref="VertexNative"/>.
    /// </summary>
    public static string DepthNative() => NativeShaders.Port(Depth(), NativeShaders.Map(Own), PushMembers);

    /// <summary>
    /// The first <paramref name="from"/> in <paramref name="source"/> (text, with the lines' indentation made equal) replaced by
    /// <paramref name="to"/>.
    /// </summary>
    static string Literal(string source, string from, string to)
    {
        static string Flat(string s) => string.Join("\n", s.Replace("\r\n", "\n").Split('\n').Select(l => l.Trim()));
        string[] sourceLines = source.Replace("\r\n", "\n").Split('\n'), fromLines = Flat(from).Split('\n');
        if (fromLines[^1].Length == 0) fromLines = fromLines[..^1];
        for (int i = 0; i + fromLines.Length <= sourceLines.Length; i++)
        {
            bool match = true;
            for (int k = 0; k < fromLines.Length && match; k++) match = sourceLines[i + k].Trim() == fromLines[k];
            if (!match) continue;
            var result = new List<string>(sourceLines[..i]);
            result.AddRange(to.Replace("\r\n", "\n").TrimEnd('\n').Split('\n'));
            result.AddRange(sourceLines[(i + fromLines.Length)..]);
            return string.Join("\n", result);
        }
        throw new InvalidOperationException($"BuildingLodShaders: '{fromLines[0]}...' not found in the shared mesh shader; update the patch.");
    }

    /// <summary>
    /// Replaces the first match of <paramref name="pattern"/> in the shared shader source; throws when it is not found (the anchor moved).
    /// </summary>
    static string Replace(string source, string pattern, string replacement)
    {
        var regex = new Regex(pattern);
        if (!regex.IsMatch(source))
            throw new InvalidOperationException($"BuildingLodShaders: '{pattern}' not found in the shared mesh shader; update the patch.");
        return regex.Replace(source, _ => replacement, 1);
    }
}

/// <summary>
/// The C# side of <see cref="BuildingLodShaders.PushMembers"/> (std430 push constants, 128 bytes). GLSL bools are 32-bit (0 / 1).
/// </summary>
[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Explicit, Size = 128)]
struct ObjectPush
{
    /// <summary>
    /// The material's tint.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(0)] public System.Numerics.Vector3 Tint;
    /// <summary>
    /// World units to texture coordinates for a triplanar material (1/5000).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(12)] public float TriplanarScale;
    /// <summary>
    /// A flat colour: the wireframe's or the LOD debug's, or the ghost's or highlight's tint (the shader tints a draw where it is not 0).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(16)] public System.Numerics.Vector3 FlatColour;
    /// <summary>
    /// The cut-out threshold (0: none).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(28)] public float AlphaThreshold;
    /// <summary>
    /// The material's tiling.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(32)] public System.Numerics.Vector2 Tile;
    /// <summary>
    /// The specular multiplier (0.3 untextured).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(40)] public float Specular;
    /// <summary>
    /// Where the alpha comes from (<see cref="Objects.AlphaSource"/>, as int).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(44)] public int AlphaSource;
    /// <summary>
    /// The channel holding the alpha (0-3) in the low byte, then the first layer's <see cref="PbrChannels"/>.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(48)] public int AlphaChannel;
    /// <summary>
    /// The grey channel in the signed low byte (-1 for none), then the second layer's <see cref="PbrChannels"/>.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(52)] public int GreyChannel;
    /// <summary>
    /// The diffuse map's bindless index (the stand-in when none).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(56)] public uint Diffuse;
    /// <summary>
    /// The normal map's bindless index.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(60)] public uint Normal;
    /// <summary>
    /// The second set's diffuse map, bindless index.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(64)] public uint Diffuse2;
    /// <summary>
    /// The second set's normal map, bindless index.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(68)] public uint Normal2;
    /// <summary>
    /// 1: a distant town's per-vertex fade; 2: the interior cut (map features over a mask, a shadow pass's cut volumes); 4: terrain-object blend,
    /// 8: PBR in either layer, 32: OpenGL normals. Bits 8..15 hold the band height in 1/16 world units, bits 16..31 the emissive map index + 1.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(72)] public int FadeMode;
    /// <summary>
    /// The normal map is stored with X in alpha and Y in green.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(76)] public uint NormalSwizzled;
    /// <summary>
    /// A diffuse map is read.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(80)] public uint HasDiffuse;
    /// <summary>
    /// A normal map is read (the part has tangents).
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(84)] public uint HasNormal;
    /// <summary>
    /// The second texture set is blended in by the vertex colour.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(88)] public uint HasDual;
    /// <summary>
    /// The material is mapped triplanar from the world position.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(92)] public uint Triplanar;
    /// <summary>
    /// The material is EMISSIVE and its glow follows the building's lights.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(96)] public uint Emissive;
    /// <summary>
    /// The diffuse is multiplied by the vertex colour.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(100)] public uint UseVertexColour;
    /// <summary>
    /// Two 16-bit metalness or mask map indices + 1 (0 for none). Its slot held the wireframe switch, now bit 64 of <see cref="Spare"/>.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(104)] public uint MetalMap;
    /// <summary>
    /// The low byte: the <see cref="Sky.MeshSurface"/> flags and 64 the wireframe (or LOD debug: the flat colour only); above it the scaffold grid's
    /// bindless index + 1 (0: not loaded) and the high byte holds the emissive multiplier in sixteenths.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(108)] public uint Spare;
    /// <summary>
    /// The dither fades' distances: the real range's band start and end, then the distant reach's.
    /// </summary>
    [System.Runtime.InteropServices.FieldOffset(112)] public System.Numerics.Vector4 FadeRange;
}
