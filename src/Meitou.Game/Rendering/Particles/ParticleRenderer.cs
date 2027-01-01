using System.Diagnostics;
using System.Numerics;
using Meitou.Content;
using Meitou.Data.Ogre;
using Meitou.Data.Particles;
using Meitou.Data.Textures;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Objects;
using Meitou.Game.Rendering.Post;
using Meitou.Game.Rendering.Sky;
using Meitou.Game.Rendering.Water;

namespace Meitou.Game.Rendering.Particles;

/// <summary>
/// ParticleUniverse particles as instanced billboards (docs/formats/particle-universe.md "Drawing"): the weather's effect groups and the map's effect
/// placers are simulated on the CPU (<see cref="EffectGroup"/>), each technique's particles are written into the frame's constants (a ring per frame
/// slot, no stall) and drawn as one instanced quad strip with its material's texture and blend, after the opaque scene, depth tested and never
/// written, and not fogged: the game draws them in queue 84, after the haze and every fog volume (queue 82), with materials that apply no fog
/// (docs/formats/fogfeatures.md). The effects' fog volumes (the twisters' dust balls) are handed to <see cref="FogVolumes"/>
/// (<see cref="CollectFogVolumes"/>). Nothing is recorded while no unit has a particle and there is no <see cref="Tracers"/> streak, so a clear
/// weather with no placer in sight draws exactly what it did.
/// </summary>
public sealed unsafe class ParticleRenderer : IEffectGroups, IDisposable
{
    #region Shaders

    /// <summary>
    /// The billboards' vertex stage: each instance's quad placed by its billboard type and anchor, camera-relative, with the Meitou lighting and haze
    /// per vertex.
    /// </summary>
    internal static readonly string Vertex = "#version 330 core\n" + AtmosphereShaders.Functions + FogVolumeShaders.Functions + """

        layout(location = 0) in vec2 aCorner;       // the quad's corner, -0.5 .. 0.5, in triangle-strip order
        layout(location = 1) in vec4 aPositionRotation;   // camera-relative position, texture rotation (radians)
        layout(location = 2) in vec4 aDirectionWidth;     // unit direction of travel, width
        layout(location = 3) in vec4 aColour;
        layout(location = 4) in vec4 aHeight;             // height, depth
        uniform mat4 uViewProjection;               // world-from-camera-relative included: the positions are relative to the eye
        uniform vec3 uCameraRight;
        uniform vec3 uCameraUp;
        // 0 point, 1 oriented_common, 2 oriented_self, 3 perpendicular_common, 4 perpendicular_self, 5 a quad on its own axes (Meitou's trails)
        uniform int uMode;
        uniform vec2 uAnchor;                       // the origin of the quad as an offset from its centre, in widths and heights (bottom_center: 0, -0.5)
        uniform vec3 uCommonDirection;
        uniform vec3 uCommonUp;
        uniform vec4 uColourScale;                  // the fragment program's `colour` parameter, with the ambient factor in rgb
        out vec2 vUv;
        out vec4 vColour;
        out float vDepth;                           // the view depth (clip w), for the soft fade
        out float vSoft;                            // the soft fade's distance: a quarter of the sprite's size, 2 to 300 units
        uniform vec4 uLitVertex;                    // x 1: lit (Meitou fog switch), z the glow towards the sun
        uniform vec3 uParticleEye;                  // the eye in the world (the positions are relative to it)
        out vec3 vHazeMul, vHazeAdd;                // the haze and the fog volumes in front of the corner: colour * mul + add
        out float vSun;                             // the sun's visibility through the sprite's volume (the same at every corner)
        out float vGlow;                            // the light scattered forward when the sprite is seen towards the sun
        // x 1: lit as a medium (the dustlight switch, a unit that scatters), y pi x the noon sun's luminance, z the noon environment factor,
        // w 1: a translucent medium (EffectUnit.Translucent), lit through its shadows
        uniform vec4 uDustLight;
        out vec3 vLight;                            // the light on a scattering sprite against the noon's (1: as drawn)

        // The sun's visibility averaged through a sprite's volume: eight bilinear compares at the corners of a cube half its size about its centre, each
        // in the first cascade that holds it (1 beyond them). Read at each fragment of the flat quad, the shadow printed the outline of every tree and
        // rock on every sprite, so overlapping dust showed blurred copies of them at the sprites' depths.
        float particleSun(vec3 centre, float size)
        {
            float lit = 0.0;
            for (int i = 0; i < 8; i++)
            {
                vec3 w = centre + (vec3(i & 1, (i >> 1) & 1, (i >> 2) & 1) - 0.5) * (0.5 * size);
                if (uShadowAtlas.w > 0.5 && msVolumeOn())
                {
                    lit += msVolumeAt(w);   // the traced sun's map (no cascades, or nearer than they start)
                    continue;
                }

                int c = shadowCascade(w);
                if (c < 0)
                {
                    lit += 1.0;
                    continue;
                }
                vec3 tile = (uShadowTile[c] * vec4(w - uShadowOrigin.xyz, 1.0)).xyz;
                lit += shadowCascadeLayer(tile.xy, c, tile.z);
            }
            return lit * 0.125;
        }

        // The light on a scattering sprite (dust, spray) at its centre against the noon's in the open, where the game's additive sprite was made to look
        // right: the sun through its shadows (sun, the volume's visibility), half of it as on a sphere's mean, brighter seen towards it (glow); the sky
        // from above; the lamps from both sides of the plane facing the eye. Both terms take the ambient map as the ground does, the noon's too, so
        // by day the sprite keeps its colour. At most twice the noon's (a sprite at a lamp's heart). A translucent one (thrown water) keeps most of
        // the sun in a shadow (the light goes through it; the shadow of the body it is thrown off turned it near black) and takes the light's
        // brightness, not its hue: tinted by a low or dusty sun it looked like sand beside the water's white foam.
        const float TRANSLUCENT_SUN = 0.6;
        vec3 dustLight(vec3 centre, vec3 toEye, float sun, float glow)
        {
            const vec3 luma = vec3(0.2126, 0.7152, 0.0722);
            vec4 am = atmoAmbientMapAt(centre);
            if (uDustLight.w > 0.5) sun = mix(TRANSLUCENT_SUN, 1.0, sun);
            vec3 sky = atmoIrradiance(vec3(0.0, 1.0, 0.0));
            vec3 light = uAtmoSunLight * (am.a * atmoCloudShadow(centre) * sun * glow * ATMO_PI) + sky * am.rgb * uAtmoLight.w;
            if (uLightGrid.w > 0.5)
            {
                vec3 front = vec3(0.0), back = vec3(0.0), specular = vec3(0.0);
                lampLight(centre, toEye, toEye, 1.0, 1.0, front, specular);
                lampLight(centre, -toEye, toEye, 1.0, 1.0, back, specular);
                light += 0.5 * (front + back);
            }
            float noon = uDustLight.y * am.a + dot(sky, luma) * dot(am.rgb, luma) * uDustLight.z;
            if (uDustLight.w > 0.5) light = vec3(dot(light, luma));
            return min(light / max(noon, 1e-4), vec3(2.0));
        }

        void main()
        {
            vec3 position = aPositionRotation.xyz;
            float width = aDirectionWidth.w;
            float height = aHeight.x;
            vSoft = clamp(0.25 * max(width, height), 2.0, 300.0);
            vec2 q = (aCorner - uAnchor) * vec2(width, height);
            vec2 middle = -uAnchor * vec2(width, height);   // the quad's centre, as q
            vec3 right, up;
            if (uMode == 0)
            {
                float c = cos(aPositionRotation.w), s = sin(aPositionRotation.w);
                q = vec2(c * q.x - s * q.y, s * q.x + c * q.y);
                middle = vec2(c * middle.x - s * middle.y, s * middle.x + c * middle.y);
                right = uCameraRight;
                up = uCameraUp;
            }
            else if (uMode == 1 || uMode == 2)
            {
                // The quad's up axis is the common direction (1) or the direction of travel (2); it turns about it to face the eye.
                up = uMode == 1 ? normalize(uCommonDirection) : (dot(aDirectionWidth.xyz, aDirectionWidth.xyz) > 0.5 ? aDirectionWidth.xyz : uCameraUp);
                vec3 toEye = -position;
                right = cross(up, toEye);
                float l = length(right);
                right = l > 1e-5 ? right / l : uCameraRight;
            }
            else if (uMode == 5)
            {
                // A mod's trail piece (Meitou): its own axes, up the direction row, right in the rotation and the last two of the height row.
                up = aDirectionWidth.xyz;
                right = vec3(aPositionRotation.w, aHeight.z, aHeight.w);
            }
            else
            {
                // A flat quad: facing along the common direction (3) or the direction of travel (4), its up the common up vector.
                vec3 normal = uMode == 3 ? normalize(uCommonDirection) : (dot(aDirectionWidth.xyz, aDirectionWidth.xyz) > 0.5 ? aDirectionWidth.xyz : normalize(uCommonDirection));
                up = uCommonUp;
                right = cross(up, normal);
                float l = length(right);
                right = l > 1e-5 ? right / l : uCameraRight;
                up = normalize(cross(normal, right));
            }
            vec3 world = position + right * q.x + up * q.y;
            gl_Position = uViewProjection * vec4(world, 1.0);
            vDepth = gl_Position.w;
            vUv = vec2(uMode == 5 ? aHeight.y : aCorner.x + 0.5, 0.5 - aCorner.y);   // a trail piece: u where it lies along the trail
            vColour = vec4(aColour.rgb * uColourScale.rgb, aColour.a * uColourScale.a);
            vHazeMul = vec3(1.0);
            vHazeAdd = vec3(0.0);
            vSun = 1.0;
            vGlow = 1.0;
            vLight = vec3(1.0);
            vec3 centre = uParticleEye + position + right * middle.x + up * middle.y;
            float worldLen = length(world);
            vec3 worldDir = worldLen > 1e-4 ? world / worldLen : vec3(0.0, 1.0, 0.0);
            if (uDustLight.x > 0.5)
            {
                float glow = 1.0 + uLitVertex.z * pow(max(dot(worldDir, uAtmoSun.xyz), 0.0), 8.0);
                vLight = dustLight(centre, -worldDir, particleSun(centre, max(width, height)), glow);
            }
            if (uLitVertex.x > 0.5)
            {
                vSun = particleSun(centre, max(width, height));
                atmoApplyCoefficients(uParticleEye, uParticleEye + world, vHazeMul, vHazeAdd);
                // And the placed fog volumes and the effects' fog spheres in front of it, blended over that as the game blends them over the hazed scene
                // (the sprites came after them, so a dust cloud behind a fog bank showed through it).
                vec3 fogAdd;
                float fogTrans;
                fogVolumesAccumulate(uParticleEye, world / max(worldLen, 1e-3), worldLen, fogAdd, fogTrans);
                vHazeMul *= fogTrans;
                vHazeAdd = vHazeAdd * fogTrans + fogAdd;
                vGlow = 1.0 + uLitVertex.z * pow(max(dot(worldDir, uAtmoSun.xyz), 0.0), 8.0);
            }
        }
        """;

    /// <summary>
    /// The billboards' fragment stage: the textured colour (lit with the Meitou fog switch), the Meitou soft fade against the scene depth, and the
    /// coverage outputs for the reactive mask and the low-resolution target.
    /// </summary>
    internal static readonly string Fragment = """
        #version 330 core
        in vec2 vUv;
        in vec3 vHazeMul, vHazeAdd;
        in float vSun;
        in float vGlow;
        in vec3 vLight;                             // a scattering sprite's light against the noon's (1: as drawn)
        uniform vec4 uLitFragment;                  // x 1: lit (Meitou fog switch), y how much of the light the sun's shadow takes, z 0 alpha blend, 1 additive, 2 neither
        in vec4 vColour;
        in float vDepth;
        in float vSoft;
        out vec4 fragColour;
        uniform sampler2D uTexture;
        uniform sampler2D uSoftDepth;               // the scene's depth at this target's size (the Meitou fog switch), as a colour
        uniform vec4 uSoft;                         // x: 0 hard (the game's), 1 fade the alpha, 2 the colour and alpha (additive), 3 towards white (modulate); y, z: the scene depth's near, far; w 0, or with no depth attached (the draws over the upscaler's output) uSoftDepth's pixels per pixel of this target, negative for a material without depth_check (no test)
        uniform float uCoverageMax, uCoverageGain;
        uniform int uCoverage;                      // 0: colour; 1: the particle's alpha, 2: its brightest channel (the upscalers' reactive mask); 3 / 4: the low-resolution target's premultiplied alpha / additive; 5: the fire's light (its brightest channel as drawn)
        uniform sampler2D uInteriorMask;            // the interior cut's depth range (InteriorMaskRenderer): r the nearest near-side mask face's depth + 1 (none: above 60000, read as 0), a the farthest far-side one's, b minus the farthest open building's, or the nearest far-side one's while the eye is in a mask
        uniform vec4 uInterior;                     // x 1: the material clips inside buildings (CLIP_INTERIOR); y, z: the mask's pixels per pixel of this target; w 1: also cut in front of open buildings (full-size camera rain/ash), 2: the same with the eye in one (its farthest face is a)
        """ + DepthConvention.Glsl + InteriorMaskRenderer.FrontGlsl + """
        // Whether the fragment's blend leaves the target as it is (the sprite's transparent texels, its soft fade at 0): an alpha blend or a
        // coverage that adds or keeps the larger value, at alpha 0; an additive blend at black. Left out, the target is the same to the bit and the
        // blend's read and write are spared: a dust storm's full-size sprites are fill-bound (docs/render-post.md "Weather particle resolution").
        bool leavesTargetAlone(vec4 c)
        {
            float lit = max(c.r, max(c.g, c.b));
            if (uCoverage == 1 || uCoverage == 3) return c.a <= 0.0;
            if (uCoverage == 2) return lit * c.a <= 0.0;
            if (uCoverage == 4 || uCoverage == 5) return lit <= 0.0;
            if (uCoverage != 0) return false;
            return uLitFragment.z < 0.5 ? c.a <= 0.0 : uLitFragment.z < 1.5 && lit <= 0.0;
        }

        void main()
        {
            // The draws over the upscaler's output (sparks, rain, bolt tracers) have no depth attached: the scene's depth there is the nearest
            // surface of the four scene pixels round the fragment (the scene's depth is jittered and the output is not, so an outline lies a
            // pixel either way: a streak never shows through it), which a material with depth_check is tested against.
            float lateScene = 0.0;
            if (uSoft.w != 0.0)
            {
                ivec2 lateBase = ivec2(floor(gl_FragCoord.xy * abs(uSoft.w) - 0.5));
                ivec2 lateLast = textureSize(uSoftDepth, 0) - 1;
                lateScene = 1e30;
                for (int i = 0; i < 4; i++)
                {
                    ivec2 at = clamp(lateBase + ivec2(i & 1, i >> 1), ivec2(0), lateLast);
                    lateScene = min(lateScene, depthViewZ(texelFetch(uSoftDepth, at, 0).r, uSoft.yz));
                }
                if (uSoft.w > 0.0 && lateScene <= vDepth) discard;
            }
            // basic.hlsl under CLIP_INTERIOR: a fragment between the nearest and the farthest interior-mask face is left out (rain in a building).
            if (uInterior.x > 0.5)
            {
                ivec2 maskCoord = clamp(ivec2(gl_FragCoord.xy * uInterior.yz), ivec2(0), textureSize(uInteriorMask, 0) - 1);
                vec4 interiorRange = texelFetch(uInteriorMask, maskCoord, 0);
                float interiorDepth = 1.0 / max(gl_FragCoord.w, 1e-5);
                float interiorNear = interiorFront(interiorRange);
                if (interiorDepth < interiorRange.a && interiorDepth > interiorNear || interiorFromEye(interiorRange, interiorDepth)) discard;
                // Meitou: camera rain and ash in front of a building whose roof is hidden too, so no streaks fall over the open room (b is 0 where
                // there is none). When the scene depth is available, keep streaks over surfaces clearly in front of the building (its outer wall or
                // a foreground structure) or behind it (sky or distant terrain seen through a hidden upper floor's mask).
                float openBack = uInterior.w > 1.5 ? interiorRange.a : -interiorRange.b;
                if (uInterior.w > 0.5 && interiorDepth < openBack)
                {
                    if (uSoft.x <= 0.0) discard;
                    float sceneZ = uSoft.w != 0.0 ? lateScene : depthViewZ(texelFetch(uSoftDepth, ivec2(gl_FragCoord.xy), 0).r, uSoft.yz);
                    float frontMargin = 2.0 + 0.002 * interiorNear;
                    if (sceneZ >= interiorNear - frontMargin && sceneZ <= openBack + 24.0) discard;
                }
            }
            // basic.hlsl: texture * colour * vertex colour. A recoloured burst (negative vertex rgb, Burst's recolour) takes that colour instead of the texture's hue, keeping its brightness.
            vec4 t = texture(uTexture, vUv);
            if (min(vColour.r, min(vColour.g, vColour.b)) < 0.0) t.rgb = vec3(max(t.r, max(t.g, t.b)));
            vec4 c = t * abs(vColour);
            c.rgb *= vLight;
            // Meitou fog: dust and smoke lit as the scene is (the game's sprites are flat, and not fogged): darker where the sun is shadowed, brighter seen
            // towards the sun, then seen through the haze in front of them like the land behind; an additive sprite (fire) only dimmed by the haze.
            if (uLitFragment.x > 0.5 && uLitFragment.z < 1.5)
            {
                if (uLitFragment.z < 0.5)
                {
                    c.rgb *= (1.0 - uLitFragment.y * (1.0 - vSun)) * mix(1.0, vGlow, vSun);
                    c.rgb = c.rgb * vHazeMul + vHazeAdd;
                }
                else c.rgb *= vHazeMul;
            }
            // Meitou fog: the sprite fades out over its last vSoft units before the surface behind it, instead of cutting into it.
            if (uSoft.x > 0.0)
            {
                float scene = uSoft.w != 0.0 ? lateScene : depthViewZ(texelFetch(uSoftDepth, ivec2(gl_FragCoord.xy), 0).r, uSoft.yz);
                float fade = clamp((scene - vDepth) / vSoft, 0.0, 1.0);
                if (uSoft.x == 1.0) c.a *= fade;
                else if (uSoft.x == 2.0) c *= fade;
                else c.rgb = mix(vec3(1.0), c.rgb, fade);
            }
            if (leavesTargetAlone(c)) discard;
            // Alpha for alpha-blended sprites (rgb where alpha is 0 shows nothing), brightness times alpha for additive ones, times uCoverageGain (RecordDraws).
            if (uCoverage == 1) c = vec4(clamp(c.a * uCoverageGain, 0.0, uCoverageMax));
            else if (uCoverage == 2) c = vec4(clamp(max(c.r, max(c.g, c.b)) * c.a * uCoverageGain, 0.0, uCoverageMax));
            else if (uCoverage == 3) c = vec4(c.rgb * c.a, c.a);   // premultiplied "over": rgb = colour added, a = opacity (1 - transmittance); blend (one, 1 - src alpha)
            else if (uCoverage == 4) c = vec4(c.rgb, 0.0);          // additive: the same blend adds rgb and leaves the opacity
            else if (uCoverage == 5) c = vec4(max(c.r, max(c.g, c.b)));   // the fire's light for the composite (PostProcessShaders.Composite, uFire)
            fragColour = c;
        }
        """;

    #endregion

    #region Setup

    /// <summary>
    /// The size of an instance row (four vec4 attributes), in bytes.
    /// </summary>
    const int InstanceBytes = 64;
    /// <summary>
    /// The farthest a unit is drawn.
    /// </summary>
    public const float DrawRange = 20400;
    /// <summary>
    /// Whether the close particle pass runs on Metal (env opt-out <c>MEITOU_METAL_CLOSE_PARTICLES=0</c>).
    /// </summary>
    static readonly bool MetalCloseParticles =
        Environment.GetEnvironmentVariable("MEITOU_METAL_CLOSE_PARTICLES") is not ("0" or "false");

    /// <summary>
    /// The device the particles are drawn on.
    /// </summary>
    readonly IGpuContext _gpu;
    /// <summary>
    /// A material's texture name to its file: Ogre's lookup by bare name, mods' folders included (<see cref="AssetLocator"/>).
    /// </summary>
    readonly Func<string, string?> _findTexture;
    /// <summary>
    /// The billboard program.
    /// </summary>
    readonly LegacyProgram _program;
    /// <summary>
    /// The native segment the draws are recorded through.
    /// </summary>
    readonly NativeSegment _segment;
    /// <summary>
    /// The quad's four corners (a triangle strip).
    /// </summary>
    readonly DeviceBuffer _quad;
    /// <summary>
    /// The vertex bindings: the quad corner and the four instance rows.
    /// </summary>
    readonly VertexArrayBindings _vertexSource;
    /// <summary>
    /// Scratch for the draws' vertex buffer bindings.
    /// </summary>
    readonly GpuBufferBinding[] _bindings = new GpuBufferBinding[5];
    /// <summary>
    /// The program's camera, billboard and coverage uniforms.
    /// </summary>
    readonly UniformHandle _viewProjection, _cameraRight, _cameraUp, _mode, _anchor, _commonDirection, _commonUp, _colourScale, _coverageMode,
        _coverageLimit, _coverageGain, _soft, _interior;
    /// <summary>
    /// The program's uniforms for the Meitou lighting.
    /// </summary>
    readonly UniformHandle _litVertex, _litFragment, _particleEye, _dustLight;
    /// <summary>
    /// Meitou (the <c>dustlight</c> switch, docs/render-post.md "Lit dust"): the sprites of a unit that scatters (<see cref="EffectUnit.Scatters"/>:
    /// the dust and spray a foot throws up) take the light where they are, the sun through its shadows, the sky and the lamps, against the noon's
    /// (<see cref="DustNoon"/>). The game draws them additive and unlit, as bright by night as by day.
    /// </summary>
    public bool LitDust { get; set; }
    /// <summary>
    /// The light <see cref="LitDust"/> measures against: x pi times the luminance of the sun's light at the zenith, y the environment light's
    /// factor at noon (<see cref="Sky.SkyRenderer.NoonLight"/>).
    /// </summary>
    public Vector2 DustNoon { get; set; }
    /// <summary>
    /// Optional scene-matched brightness scale for <c>Ambient</c> particle materials (<see cref="Sky.SkyRenderer.ParticleAmbient"/>); null falls back
    /// to Kenshi's fixed <c>basic.hlsl</c> curve.
    /// </summary>
    public float? AmbientFactor { get; set; }
    /// <summary>
    /// The sky's colour, which tints the effects that have a <c>sky colour multiplier</c> (<see cref="EffectRecord.SkyTint"/>).
    /// </summary>
    public Vector3 SkyColour { get; set; } = Vector3.One;
    /// <summary>
    /// Meitou (the <c>fog</c> switch): alpha sprites lit as the scene is, darker where the sun is shadowed (by <see cref="SunShade"/>), brighter seen
    /// towards the sun, and seen through the haze in front of them; additive ones dimmed by the haze. The game's are flat and not fogged, so a dust
    /// cloud had one brightness everywhere, in sun and in shade, near and far (docs/render-post.md "Fog").
    /// </summary>
    public bool Lit { get; set; }
    /// <summary>
    /// The interior masks of this frame, which the materials with <c>CLIP_INTERIOR</c> are cut by (docs/render-interior-cut.md); null: no cut.
    /// </summary>
    internal InteriorMaskRenderer? InteriorCut { get; set; }
    /// <summary>
    /// How much of the light on a sprite the sun's shadow takes (the light shafts' darkening: the sun's share of the light).
    /// </summary>
    public float SunShade { get; set; }
    /// <summary>
    /// How much brighter a sprite seen straight towards the sun is (forward scattering; falls off as the eighth power of the cosine).
    /// </summary>
    public const float SunGlow = 0.5f;
    /// <summary>
    /// This frame's eye (<see cref="StoreFrame"/>).
    /// </summary>
    Vector3 _frameEye;
    /// <summary>
    /// The program's texture and soft-depth samplers.
    /// </summary>
    readonly SamplerSlot _textureSlot, _softDepthSlot, _interiorSlot;
    /// <summary>
    /// The 1 × 1 white stand-in for a missing texture.
    /// </summary>
    readonly SampledImage _white;
    /// <summary>
    /// The uploaded textures by name (null: missing or failed).
    /// </summary>
    readonly Dictionary<string, SampledImage?> _textures = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>
    /// A texture's name to the pixels across its sprites need to keep their detail (<see cref="ParticleTextureDetail"/>; missing: 1).
    /// </summary>
    readonly Dictionary<string, float> _pixelsNeeded = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The weather's groups, the map's placers, the bursts and the buildings' effects.
    /// </summary>
    readonly EffectGroupSet _groups;
    /// <summary>
    /// Runs the units' simulation on the thread pool.
    /// </summary>
    readonly EffectSimulator _simulator = new();
    /// <summary>
    /// Scratch: the units to simulate this frame.
    /// </summary>
    readonly List<EffectUnit> _simulationWork = [];
    /// <summary>
    /// Scratch: the units drawn this frame, with whether each is rain, a camera-box weather effect, and whether it is placed.
    /// </summary>
    readonly List<(EffectUnit Unit, bool Rain, bool Camera, bool Placed)> _drawUnits = [];
    /// <summary>
    /// This frame's draws (<see cref="Prepare"/>).
    /// </summary>
    readonly List<DrawItem> _draws = [];
    /// <summary>
    /// The frame clock at the last <see cref="Update"/> (NaN before the first).
    /// </summary>
    double _lastSeconds = double.NaN;

    /// <summary>
    /// The frame clock's step at the last <see cref="Update"/>, clamped to 0.25 s as the groups step (0 at the first): still while paused, longer
    /// at higher speeds. The code mods' effects age by it.
    /// </summary>
    internal float LastStep { get; private set; }
    /// <summary>
    /// Particles and units drawn in the last frame, and the units active.
    /// </summary>
    int _drawnParticles, _drawnUnits, _activeUnits;
    /// <summary>
    /// The simulation running (null: none).
    /// </summary>
    EffectSimulator.Job? _simulation;
    /// <summary>
    /// The last frame's simulation and wait ticks, their totals, and the frames simulated.
    /// </summary>
    long _simulationTicks, _waitTicks, _simulationTotal, _waitTotal, _simulationFrames;
    /// <summary>
    /// Mean simulation and main-thread wait per simulated frame since the start (for the benchmarks).
    /// </summary>
    public (double Simulation, double Wait) MeanMilliseconds => _simulationFrames == 0 ? (0,
        0) : (_simulationTotal * 1000.0 / Stopwatch.Frequency / _simulationFrames, _waitTotal * 1000.0 / Stopwatch.Frequency / _simulationFrames);

    /// <summary>
    /// The particle systems and materials the groups are made from.
    /// </summary>
    public ParticleLibrary Library { get; }
    /// <summary>
    /// What the groups need of the world: the ground height, the area effects are placed in. The viewer fills it once; the scheduler's hookup can
    /// change <see cref="EffectWorld.Area"/> with the region.
    /// </summary>
    public EffectWorld World { get; } = new();
    /// <summary>
    /// The viewer's <c>--no-particles</c>: nothing is simulated or drawn.
    /// </summary>
    public bool Enabled { get; set; } = true;
    /// <summary>
    /// The Tab panel's weather particles slider at 0: the weather's groups are neither simulated nor drawn (the map's effect placers, fires and
    /// smoke, stay; so do the effects' fog volumes).
    /// </summary>
    public bool WeatherParticles { get; set; } = true;
    /// <summary>
    /// Meitou (the <c>fog</c> switch): each unit is drawn faded by its distance (<see cref="EffectUnit.RangeFade"/>). The game simulates an effect
    /// only within a distance of the camera; a unit coming into it appeared with its whole cloud at once and one leaving it vanished (clouds of dust
    /// popping in and out some 14 km away in the Great Desert's streamers).
    /// </summary>
    public bool RangeFade { get; set; }
    /// <summary>
    /// Seconds simulated before the first picture, for the new groups: null (the default) is each system's longest particle life, capped at
    /// <see cref="MaxAutoPrewarm"/>; 0 starts empty.
    /// </summary>
    public float? PrewarmSeconds { get => _groups.Weather.PrewarmSeconds; set => _groups.Weather.PrewarmSeconds = value; }
    /// <summary>
    /// The longest automatic prewarm, in seconds (<see cref="WeatherGroups.MaxAutoPrewarm"/>).
    /// </summary>
    public const float MaxAutoPrewarm = WeatherGroups.MaxAutoPrewarm;
    /// <summary>
    /// The seed of the groups' random numbers (a group takes the seed plus its place in the list).
    /// </summary>
    public int Seed { get => _groups.Weather.Seed; set => _groups.Weather.Seed = value; }
    /// <summary>
    /// Seconds the camera must stay in another weather region before the groups are rebuilt for it (<see cref="WeatherGroups.RegionDwell"/>); 0
    /// rebuilds at once.
    /// </summary>
    public float RegionDwell { get => _groups.Weather.RegionDwell; set => _groups.Weather.RegionDwell = value; }
    /// <summary>
    /// Whether a changed weather is warmed on a worker while the old groups run on (the default); false makes and warms it at once on the render
    /// thread (<see cref="WeatherGroups.Background"/>).
    /// </summary>
    public bool BackgroundWeather { get => _groups.Weather.Background; set => _groups.Weather.Background = value; }

    /// <summary>
    /// Cut between independent views without the region dwell or the previous view’s fading weather.
    /// </summary>
    internal void UseWeatherCuts()
    {
        RegionDwell = 0;
        _groups.Weather.FadeSeconds = 0;
        BackgroundWeather = false;
    }

    /// <summary>
    /// Particles drawn in the last frame, for the statistics.
    /// </summary>
    public int DrawnParticles => _drawnParticles;
    /// <summary>
    /// Units drawn in the last frame.
    /// </summary>
    public int DrawnUnits => _drawnUnits;
    /// <summary>
    /// Units simulated in the last frame.
    /// </summary>
    public int ActiveUnits => _activeUnits;
    /// <summary>
    /// The last frame's simulation time (summed over its threads' work: the wall time of the background task) and how long the main thread waited for
    /// it, in milliseconds.
    /// </summary>
    public double SimulationMilliseconds => _simulationTicks * 1000.0 / Stopwatch.Frequency;
    /// <summary>
    /// See <see cref="SimulationMilliseconds"/>.
    /// </summary>
    public double WaitMilliseconds => _waitTicks * 1000.0 / Stopwatch.Frequency;
    /// <summary>
    /// The particles alive in the weather's groups and the placers (waits for the simulation).
    /// </summary>
    public int ParticleCount { get { Sync(); return _groups.WeatherGroups.Concat(_groups.Placers).Sum(g => g.ParticleCount); } }
    /// <summary>
    /// The weather's groups (camera and nearby regions, not the map placers').
    /// </summary>
    public IReadOnlyList<EffectGroup> Groups => _groups.WeatherGroups;

    /// <summary>
    /// Map feature groups eligible to supply local weather damage.
    /// </summary>
    IReadOnlyList<EffectGroup> IEffectGroups.MapGroups => _groups.MapGroups;

    /// <summary>
    /// The map's placers, bursts and building effects.
    /// </summary>
    public IReadOnlyList<EffectGroup> PlacerGroups => _groups.Placers;
    /// <summary>
    /// The entries of the weather's effect list that have no group (a type that is not a weather effect, or an unknown particle system).
    /// </summary>
    public IReadOnlyList<WeatherEffectEntry> Skipped => _groups.Weather.Skipped;

    /// <summary>
    /// A streak from <see cref="Tail"/> to <see cref="Head"/> (world positions), <see cref="Width"/> units wide, in <see cref="Colour"/> (its alpha
    /// at the head, fading to nothing at the tail).
    /// </summary>
    public readonly record struct Tracer(Vector3 Head, Vector3 Tail, float Width, Vector4 Colour);

    #endregion

    #region Tracers and effects

    /// <summary>
    /// The Meitou <c>tracers</c> switch's streaks behind the bolts (docs/game/combat.md "Bolt visuals"), which the game fills every frame: drawn
    /// after the effects as one oriented_self technique, alpha blended, unlit (as bright by night as by day), always at full size, and counted in the
    /// upscalers' reactive mask as rain is (thin and fast).
    /// </summary>
    public List<Tracer> Tracers { get; } = [];

    /// <summary>
    /// The code mods' trail pieces (docs/modding.md "Trails"), which the host fills every frame: drawn after the tracers, one draw per material,
    /// each piece a quad on its own axes, unlit, at full size.
    /// </summary>
    internal List<Modding.TrailQuad> Ribbons { get; } = [];

    /// <summary>
    /// One technique's draw: its instances in the frame's constants, its material, texture and target size.
    /// </summary>
    struct DrawItem
    {
        /// <summary>
        /// The instance rows.
        /// </summary>
        public Transient Instances;
        /// <summary>
        /// How many instances, and how many of the first are nearer than the near plane.
        /// </summary>
        public int Count, Close;
        /// <summary>
        /// The technique drawn.
        /// </summary>
        public PuTechniqueDef Technique;
        /// <summary>
        /// Its material.
        /// </summary>
        public ParticleMaterial Material;
        /// <summary>
        /// Its texture.
        /// </summary>
        public SampledImage Texture;
        /// <summary>
        /// 1: drawn into the scene at full size; 2 or 4: into the low-resolution accumulation target of 1/2 or 1/4 the render size (Meitou).
        /// </summary>
        public int Divisor;
        /// <summary>
        /// The sprites' total area in screens (layers of overdraw, before clipping and the depth test).
        /// </summary>
        public float Fill;
        /// <summary>
        /// Rain (a <c>CAMERA_RAIN</c> or <c>CAMERA_ACID_RAIN</c> effect's draw), camera-box weather (<c>CAMERA</c>, <c>CAMERA_RAIN</c>,
        /// <c>CAMERA_ACID_RAIN</c>, whose particles sit in a box ahead of the eye) and fire (a placed effect's additive draw: flames, sparks): rain
        /// and fire stay full size at every setting, each with its own coverage; full-size camera draws take the open-building front cut
        /// (RecordDraws).
        /// </summary>
        public bool Rain, Camera, Fire;
        /// <summary>
        /// The draw of a unit whose particles scatter the light they are in (<see cref="EffectUnit.Scatters"/>): lit as the scene is with
        /// <see cref="LitDust"/>.
        /// </summary>
        public bool Scatter;
        /// <summary>
        /// A <see cref="Scatter"/> draw of a translucent unit (<see cref="EffectUnit.Translucent"/>).
        /// </summary>
        public bool Translucent;
        /// <summary>
        /// The <see cref="Tracers"/>' draw: full size, counted in the reactive mask as rain.
        /// </summary>
        public bool Tracer;
        /// <summary>
        /// A fire draw whose sprites leave their own place within <see cref="StreakSeconds"/> (sparks): no temporal history holds them, so they
        /// count in the reactive mask as rain does.
        /// </summary>
        public bool Streak;
        /// <summary>
        /// A <see cref="Streak"/>, rain or the bolts' tracers kept for <see cref="DrawStreaks"/> (<see cref="StreaksAfterUpscale"/>): not in
        /// the scene or the reactive mask.
        /// </summary>
        public bool Late;
    }

    /// <summary>
    /// Compiles the program, resolves its handles and makes the quad, the white stand-in and the tracers' texture.
    /// </summary>
    ParticleRenderer(IGpuContext gpu, Func<string, string?> findTexture, ParticleLibrary library)
    {
        this._gpu = gpu;
        this._findTexture = findTexture;
        Library = library;
        _groups = new EffectGroupSet(library, World);
        _program = LegacyProgram.Create(gpu, Vertex, Fragment, "particles");
        _segment = new NativeSegment(gpu, _program, PrimitiveType.TriangleStrip, "particles");
        _viewProjection = _program.Uniform("uViewProjection");
        _cameraRight = _program.Uniform("uCameraRight");
        _cameraUp = _program.Uniform("uCameraUp");
        _mode = _program.Uniform("uMode");
        _anchor = _program.Uniform("uAnchor");
        _commonDirection = _program.Uniform("uCommonDirection");
        _commonUp = _program.Uniform("uCommonUp");
        _colourScale = _program.Uniform("uColourScale");
        _coverageMode = _program.Uniform("uCoverage");
        _coverageLimit = _program.Uniform("uCoverageMax");
        _coverageGain = _program.Uniform("uCoverageGain");
        _textureSlot = _program.Sampler("uTexture");
        _softDepthSlot = _program.Sampler("uSoftDepth");
        _interiorSlot = _program.Sampler("uInteriorMask");
        _interior = _program.Uniform("uInterior");
        _soft = _program.Uniform("uSoft");
        _dustLight = _program.Uniform("uDustLight");
        (_litVertex, _litFragment, _particleEye) = (_program.Uniform("uLitVertex"), _program.Uniform("uLitFragment"),
            _program.Uniform("uParticleEye"));
        float[] corners = [-0.5f, -0.5f, -0.5f, 0.5f, 0.5f, -0.5f, 0.5f, 0.5f];   // triangle strip
        _quad = DeviceBuffer.Create(gpu, sizeof(float) * (ulong)corners.Length, BufferUse.Vertex, "particle quad");
        using (var batch = gpu.Uploads.Begin()) batch.Write(_quad, 0, System.Runtime.InteropServices.MemoryMarshal.AsBytes(corners.AsSpan()));
        var attributes = new LegacyProgram.Attribute?[5];
        attributes[0] = WaterRenderer.QuadAttribute(_quad);
        for (int a = 0; a < 4; a++)
            attributes[1 + a] = new LegacyProgram.Attribute(default, InternalFormat.Rgba32F, InstanceBytes, true);
        _vertexSource = new VertexArrayBindings(attributes, default);
        _white = SampledImage.Rgba8(gpu, 1, 1, [255, 255, 255, 255], repeat: false, mipmaps: false, "particle white");
        _tracerTexture = SampledImage.Rgba8(gpu, TracerTextureWidth, TracerTextureHeight, TracerPixels(), repeat: false,
            mipmaps: true, "particle tracer");
        _ribbonTexture = SampledImage.Rgba8(gpu, 1, RibbonTextureHeight, RibbonPixels(), repeat: false, mipmaps: true, "particle ribbon");
    }

    /// <summary>
    /// The tracers' texture size in pixels.
    /// </summary>
    const int TracerTextureWidth = 16, TracerTextureHeight = 64;
    /// <summary>
    /// The tracers' technique: an oriented_self billboard.
    /// </summary>
    static readonly PuTechniqueDef TracerTechnique = new()
    {
        Name = "meitou tracer",
        Renderer = new PuRendererDef { TypeName = "Billboard", BillboardType = "oriented_self" },
        Source = new PuNode("technique", [], 0),
    };
    /// <summary>
    /// The tracers' material: alpha blended, depth tested and not written, unlit, clamped.
    /// </summary>
    static readonly ParticleMaterial TracerMaterial = new("meitou tracer", null, ParticleBlend.Alpha, DepthCheck: true, DepthWrite: false,
        Ambient: false, Vector4.One, Clamp: true);
    /// <summary>
    /// The tracers' streak (<see cref="TracerPixels"/>).
    /// </summary>
    readonly SampledImage _tracerTexture;

    /// <summary>
    /// The tracers' white streak: v 0 is the head (an oriented_self quad's top, along the travel), its alpha falling off linearly towards the tail at
    /// v 1 and softly across the width, with a short taper at the very head so the front end is not a hard edge.
    /// </summary>
    static byte[] TracerPixels()
    {
        var rgba = new byte[TracerTextureWidth * TracerTextureHeight * 4];
        for (int y = 0; y < TracerTextureHeight; y++)
            for (int x = 0; x < TracerTextureWidth; x++)
            {
                float v = (y + 0.5f) / TracerTextureHeight, across = (x + 0.5f) / TracerTextureWidth * 2 - 1;
                float along = (1 - v) * Math.Min(1, v / 0.04f);
                float a = along * (1 - across * across);
                int i = (y * TracerTextureWidth + x) * 4;
                rgba[i] = rgba[i + 1] = rgba[i + 2] = 255;
                rgba[i + 3] = (byte)MathF.Round(Math.Clamp(a, 0, 1) * 255);
            }
        return rgba;
    }

    /// <summary>
    /// The renderer over <paramref name="library"/>, or over the scripts and materials of the base game and the enabled mods
    /// (<see cref="ParticleLibrary.Load(OgreScriptResources, OgreMaterialLibrary)"/>).
    /// </summary>
    public static ParticleRenderer Create(IGpuContext gpu, AssetLocator assets, ParticleLibrary? library = null)
    {
        // the group kinds' code is compiled off the render thread, before the first weather change needs it
        BackgroundWork.Run(EffectGroups.PrimeJit);
        return new(gpu, assets.Find, library ?? ParticleLibrary.Load(assets.Configured, assets.Materials));
    }

    /// <summary>
    /// Sets the weather's effect list, strength and wind, every frame. The groups are rebuilt when the list object (<c>Effects</c>, so a caller may
    /// pass a fresh input every frame for the strength and wind) or its <see cref="WeatherEffectInput.Version"/> changed, but not here and not at
    /// once (<see cref="WeatherGroups"/>): the camera crossing into another weather region waits <see cref="RegionDwell"/> seconds, and the new
    /// groups are warmed on a worker and swapped in when they are ready, the old weather's particles being drawn until then; the very first groups
    /// are made at the next <see cref="Update"/>. An entry whose type is not a weather effect (NONE) or whose particle system is unknown is skipped.
    /// </summary>
    public void SetWeather(WeatherEffectInput weather) => _groups.Weather.Want(weather, Now());

    /// <summary>
    /// Sets the nearby regions' spatial weather inputs so neighbouring zones' dust clouds and storms spawn and remain visible across boundaries.
    /// </summary>
    public void SetRegionWeathers(IReadOnlyList<RegionWeatherInput> regions) => _groups.SetRegionWeathers(regions, Now());

    /// <summary>
    /// The time in seconds on the high-resolution clock.
    /// </summary>
    static double Now() => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    /// <summary>
    /// The map's effect placers (docs/formats/weather.md "Effect placers on the map"): always on, whatever the weather. Replaces the previous list.
    /// </summary>
    public void SetPlacers(IReadOnlyList<MapEffectPlacement> placements)
    {
        Sync();
        _groups.SetPlacers(placements);
    }

    /// <summary>
    /// The keys with building effects (<see cref="SetBuildingEffects"/>) and their groups, one group per effect of a key.
    /// </summary>
    public (int Buildings, int Groups) BuildingEffectCount => _groups.BuildingEffectCount;

    /// <summary>
    /// The EFFECT instances of a building (docs/formats/lights.md, "Effects on buildings") under <paramref name="key"/>, replacing what the key had;
    /// drawn with the map's placers, whatever the weather switch. The records' sounds are left out: the buildings' own emitters play their fire.
    /// </summary>
    public void SetBuildingEffects(string key, IReadOnlyList<Data.World.PlacedEffect> effects)
    {
        Sync();
        if (_groups.SetBuildingEffects(key, effects) is { } groups) PreloadTextures(groups);
    }

    /// <summary>
    /// Drops the building effects of <paramref name="key"/> (<see cref="SetBuildingEffects"/>).
    /// </summary>
    public void RemoveBuildingEffects(string key)
    {
        Sync();
        _groups.RemoveBuildingEffects(key);
    }

    /// <summary>
    /// Drops the building effects of the placement <paramref name="placementId"/> and of its layout objects
    /// (<see cref="EffectGroupSet.RemovePlacementEffects"/>).
    /// </summary>
    public void RemovePlacementEffects(string placementId)
    {
        Sync();
        _groups.RemovePlacementEffects(placementId);
    }

    /// <summary>
    /// Hides the building effects of each layout object while <paramref name="hides"/> says the floor view hides the object (docs/formats/lights.md,
    /// "Effects on buildings"): neither simulated nor drawn.
    /// </summary>
    public void HideLayoutEffects(Func<Data.World.LayoutObjectView, bool> hides) => HideHeldEffects(e => e.Layout is { } view && hides(view));

    /// <summary>
    /// Hides the building effects with a place in the floor view (a layout object's, a building's own: <see cref="Data.World.PlacedEffect.Standing"/>)
    /// while <paramref name="hides"/> says the view hides the meshes they go with (docs/formats/lights.md, "Effects on buildings"): neither simulated
    /// nor drawn.
    /// </summary>
    public void HideHeldEffects(Func<Data.World.PlacedEffect, bool> hides)
    {
        Sync();
        _groups.HideHeldEffects(hides);
    }

    /// <summary>
    /// Fires the particle system <paramref name="system"/> once at <paramref name="position"/>, its emitters turned by
    /// <paramref name="orientation"/>, emitting for
    /// <paramref name="seconds"/> of the frame clock, the particles <paramref name="size"/> times as big and <paramref name="lifeScale"/> times as
    /// long-lived (luckyren Mode's blood). With <paramref name="recolour"/> the particles take that colour (rgb, 0 to about 2) in place of their
    /// texture's hue (a race's <c>blood colour</c>). <paramref name="scatters"/>: the particles are dust or spray lit by the scene
    /// (<see cref="EffectUnit.Scatters"/>). <paramref name="stretch"/> scales the system node (its emitters' places and shapes,
    /// <see cref="ParticleSimulation.Stretch"/>); <paramref name="keepLocal"/> keeps its particles in its frame, following its moves and turns
    /// (<see cref="ParticleSimulation.KeepLocal"/>). Drawn with the map's placers; an unknown system does nothing. Returns the burst's unit (null: none), for
    /// <see cref="MoveBurst"/>.
    /// </summary>
    public EffectUnit? Burst(string system, Vector3 position, Quaternion orientation, float seconds, float size = 1, float lifeScale = 1,
        Vector3? recolour = null, bool scatters = false, float stretch = 1, bool keepLocal = false)
    {
        if (!Enabled) return null;
        Sync();
        var unit = _groups.BurstGroup(system)?.Spawn(position, orientation, seconds, size, lifeScale, recolour, stretch, keepLocal);
        if (unit is not null) unit.Scatters = scatters;
        return unit;
    }

    /// <summary>
    /// Clears all active one-shot burst particle emitters (blood splashes/sprays, block sparks, explosion mist) without disturbing weather or ambient
    /// map/building effects.
    /// </summary>
    public void ClearBursts()
    {
        Sync();
        _groups.ClearBursts();
        Tracers.Clear();
    }

    /// <summary>
    /// The signature before <c>scatters</c>, <c>stretch</c> and <c>keepLocal</c>, kept for code mods built against it
    /// (docs/modding.md "API compatibility").
    /// </summary>
    public EffectUnit? Burst(
        string system, Vector3 position, Quaternion orientation, float seconds, float size, float lifeScale, Vector3? recolour) =>
        Burst(system, position, orientation, seconds, size, lifeScale, recolour, false, 1, false);

    /// <summary>
    /// The signature before <c>stretch</c> and <c>keepLocal</c>, kept for code mods built against it (docs/modding.md "API compatibility").
    /// </summary>
    public EffectUnit? Burst(string system, Vector3 position, Quaternion orientation, float seconds, float size, float lifeScale, Vector3? recolour,
        bool scatters) =>
        Burst(system, position, orientation, seconds, size, lifeScale, recolour, scatters, 1, false);

    /// <summary>
    /// Moves a <see cref="Burst"/>'s emitter to <paramref name="position"/>, turned by <paramref name="orientation"/>, from the next
    /// <see cref="Update"/> (no wait for the running simulation); the particles it threw already stay where they are (a neck's spurt that follows the
    /// falling body).
    /// </summary>
    public void MoveBurst(EffectUnit unit, Vector3 position, Quaternion orientation) => _groups.MoveBurst(unit, position, orientation);

    /// <summary>
    /// Makes the <see cref="Burst"/> groups of <paramref name="systems"/> and starts decoding their textures, so a first burst is not drawn without
    /// them.
    /// </summary>
    public void PrepareBursts(params string[] systems)
    {
        Sync();
        foreach (var system in systems)
            if (_groups.BurstGroup(system) is { } group) PreloadTextures([group]);
    }

    /// <summary>
    /// The effects' fog volumes as they stand after the last <see cref="Update"/> (main thread), into <paramref name="into"/> (cleared first): one
    /// per EFFECT_FOG_VOLUME of each unit, at the unit's position plus the record's offset, with the unit's fade. <see cref="FogVolumes"/> draws them
    /// with the placed volumes (the game's <c>FogSphere</c> / <c>FogCylinder</c>, docs/formats/weather.md "Fog volumes").
    /// </summary>
    internal void CollectFogVolumes(List<FogVolumes.EffectFog> into)
    {
        into.Clear();
        if (!Enabled) return;
        for (int gi = 0; gi < _groups.Count; gi++)
        {
            var g = _groups.At(gi);
            if (g.Hidden) continue;
            for (int ui = 0; ui < g.Units.Count; ui++)
            {
                var u = g.Units[ui];
                if (u.Effect.FogVolumes.Count == 0) continue;
                float fade = u.FogFade * u.Alpha;
                if (fade <= 0) continue;
                foreach (var f in u.Effect.FogVolumes)
                {
                    into.Add(new FogVolumes.EffectFog(f.Name, f.Cylinder, u.Position + f.Offset, u.Position + f.Offset2, f.Radius, f.Distance,
                            f.Colour,
                        Math.Clamp(f.Alpha, 0, 1), f.Additive, fade));
                }
            }
        }
    }

    /// <summary>
    /// Engine choice (2026-10-12, the user's taste): weather effects drawn fainter than the game's data says. Vain's red rain (`Kenshi_red_Rain`) at
    /// half its opacity.
    /// </summary>
    static float EffectOpacity(string effect) => effect.Equals("Kenshi_red_Rain", StringComparison.OrdinalIgnoreCase) ? 0.5f : 1;

    /// <summary>
    /// The most a unit's particles are drawn ahead along their velocity (its slowest step, 10 Hz).
    /// </summary>
    const float MaxDrawAhead = 0.1f;

    /// <summary>
    /// Steps the groups to <paramref name="seconds"/> on the frame clock (the first call only sets the clock, so a held-still frame advances nothing)
    /// and, once after a weather change, runs the start-up so particles are present at the first picture. The simulation of the units (the particles)
    /// then runs on the thread pool, one unit per task, while the caller does the rest of its frame; <see cref="Prepare"/> waits for it.
    /// </summary>
    public void Update(double seconds, WorldCamera camera)
    {
        long start = Stopwatch.GetTimestamp();
        LastStep = double.IsNaN(_lastSeconds) ? 0 : (float)Math.Clamp(seconds - _lastSeconds, 0, 0.25);
        UpdateInner(seconds, camera);
        _updateTotal += Stopwatch.GetTimestamp() - start;
        _updateFrames++;
    }

    /// <summary>
    /// The update without its timing.
    /// </summary>
    void UpdateInner(double seconds, WorldCamera camera)
    {
        Sync();
        _groups.ApplyBurstMoves();
        _coveragePending = false;   // the last frame's quads live in its constants: only a Draw in this frame makes coverage
        if (!Enabled)
        {
            _lastSeconds = seconds;
            return;
        }
        var view = new EffectCamera(camera.Eye, camera.Forward) { Centre = camera.Centre };

        // A weather change: the groups made on the side are swapped in once warmed (with the frame's simulation finished, so nothing runs on the old
        // ones).
        _groups.Advance(view, Now(), _preloadTargets);
        if (_preloadTargets.Count > 0) PreloadTextures(_preloadTargets);   // decoded on a worker while the groups are warmed
        DropStalePreloads();
        if (_groups.WeatherGroups.Count == 0 && _groups.Placers.Count == 0)
        {
            _lastSeconds = seconds;
            return;
        }
        float dt = double.IsNaN(_lastSeconds) ? 0 : (float)Math.Clamp(seconds - _lastSeconds, 0, 0.25);
        _lastSeconds = seconds;
        _groups.Step(dt, view);
        StartSimulation();
    }

    /// <summary>
    /// Reused list of groups whose textures should be preloaded on the current frame.
    /// </summary>
    readonly List<EffectGroup> _preloadTargets = [];

    /// <summary>
    /// Starts the simulation of the active units on the thread pool.
    /// </summary>
    void StartSimulation()
    {
        var work = _simulationWork;
        work.Clear();
        _activeUnits = 0;
        for (int gi = 0; gi < _groups.Count; gi++)
        {
            var g = _groups.At(gi);
            for (int ui = 0; ui < g.Units.Count; ui++)
            {
                var u = g.Units[ui];
                if (!u.Active) continue;
                // weather off or hidden with its layout object: nothing queues up for when it comes back
                if (!WeatherParticles && g.Entry is not null || g.Hidden)
                {
                    u.Pending = 0;
                    continue;
                }
                _activeUnits++;

                // Distant units step at a lower rate (the time queues up until a step is due): 20 Hz beyond 4000 units, 10 Hz beyond 9000
                // (Observed choice for the cost; a particle moves about a pixel per step at that range). Measured to the unit's near edge (as
                // EffectGroups.Tick and CollectUnits do) so large storms such as The Eye still step every frame while filling the view.
                float reach = float.IsPositiveInfinity(u.Radius) ? 0 : u.Radius;
                float edgeDistance = MathF.Max(0, u.DistanceToCamera - reach);
                float due = edgeDistance > 9000 ? 0.1f : edgeDistance > 4000 ? 0.05f : 0;
                if (u.Pending > 0 && u.Pending >= due) work.Add(u);
            }
        }
        if (work.Count == 0)
        {
            _simulationTicks = 0;
            return;
        }

        // Heavier units first, so the last one run is a short one.
        work.Sort((a, b) => b.Pending.CompareTo(a.Pending));
        _simulation = _simulator.Start(work.ToArray());
    }

    /// <summary>
    /// One line per effect unit with its place relative to the eye (for the viewer's log): which effects exist, how far and in which direction,
    /// whether simulated.
    /// </summary>
    public IEnumerable<string> Describe(Vector3 eye, int max = 60)
    {
        Sync();
        int n = 0;
        foreach (var g in _groups.WeatherGroups.Concat(_groups.Placers))
            foreach (var u in g.Units)
            {
                if (g is CameraEffectGroup) continue;
                if (n++ >= max)
                {
                    yield return "  ...";
                    yield break;
                }
                var d = u.Position - eye;
                yield return $"  {u.Effect.Name,-26} [{u.Effect.Type}] {(u.Active ? "sim " : "idle")} " +
                    $"{u.Simulation?.ParticleCount ?? 0,6} particles  " +
                    $"at {u.DistanceToCamera,7:0} ({d.X:+0;-0}, {d.Y:+0;-0}, {d.Z:+0;-0}) " +
                    $"= world ({u.Position.X:0}, {u.Position.Y:0}, {u.Position.Z:0})  " +
                    $"life {(float.IsPositiveInfinity(u.Life) ? "inf" : u.Life.ToString("0"))}  radius {u.Radius:0}  age {u.Age:0.0} " +
                    $"pending {u.Pending:0.00}{(u.Stopped ? " stopped" : "")} emission-scale {u.Environment.EmissionScale:0.00}";
            }
    }

    /// <summary>
    /// Waits for the frame's particle simulation.
    /// </summary>
    void Sync()
    {
        if (_simulation is null) return;
        long start = Stopwatch.GetTimestamp();
        var job = _simulation;
        _simulation = null;
        job.Wait();
        _waitTicks = Stopwatch.GetTimestamp() - start;
        _waitTotal += _waitTicks;
        _simulationTicks = job.RunTicks;
        _simulationTotal += job.RunTicks;
        _simulationFrames++;
    }

    #endregion

    #region Frame

    /// <summary>
    /// Writes this frame's instances into the frame's constants (the CPU half; <see cref="Record"/> draws them). Called once per frame only (units
    /// beyond <see cref="DrawRange"/> are not drawn). The viewer's near plane grows with the camera's height (to 200), the game's is a few units: a
    /// particle nearer than the camera's near plane (<paramref name="nearPlane"/>) is drawn with
    /// <paramref name="closeViewProjection"/> (a projection with a near plane of 0.5) and no depth test, which is right because nothing of
    /// the scene is nearer than that plane; the others as usual, tested against the scene's depth. Units are drawn far to near.
    /// </summary>
    /// <param name="pixelsPerUnit">Meitou: the render size in pixels of one world unit at distance 1 (0: everything full size). Alpha and additive
    /// draws whose sprites are big on screen go to a low-resolution target, the biggest to a quarter-size one (<see cref="QuarterPixels"/>,
    /// <see cref="HalfPixels"/>); small ones (rain) stay full size.</param>
    /// <param name="forcedDivisor">0: by sprite size; 1, 2 or 4: every eligible draw there but rain and fire (for measuring, and the Half and Quarter
    /// settings).</param>
    public void Prepare(Matrix4x4 viewProjectionMatrix, Matrix4x4 closeViewProjection, float nearPlane, Matrix4x4 view, Vector3 eye,
        Vector3 sunDirection, float pixelsPerUnit, float screenPixels, int forcedDivisor = 0,
        Matrix4x4? lowViewProjection = null, Matrix4x4? lowCloseViewProjection = null)
    {
        long start = Stopwatch.GetTimestamp();
        PrepareInner(viewProjectionMatrix, closeViewProjection, nearPlane, view, eye, sunDirection, pixelsPerUnit, screenPixels, forcedDivisor,
            late: lowViewProjection is not null);

        // The low-resolution draws' own matrices: unjittered when they are blended after the upscaler (PostProcess.ParticlesAfterUpscale), whose
        // output is.
        _frameLowVp = lowViewProjection ?? _frameVp;
        _frameLowCloseVp = lowCloseViewProjection ?? _frameCloseVp;
        long ticks = Stopwatch.GetTimestamp() - start;
        _drawTotal += ticks;
        _drawFrames++;
    }

    /// <summary>
    /// Mean screen size (the square root of the mean sprite area, in render pixels) from which a draw goes to the half-size and to the quarter-size
    /// target.
    /// </summary>
    public const float HalfPixels = 20, QuarterPixels = 80;
    /// <summary>
    /// The overdraw (sprite area in screens) a size needs before it is used at all: the two extra passes cost about as much as 10 million pixels of
    /// blending.
    /// </summary>
    public const float MinLayers = 6;
    /// <summary>
    /// The draws prepared for each size, by divisor.
    /// </summary>
    readonly int[] _divisorCounts = new int[5];
    /// <summary>
    /// The draws prepared for each size: 1 the scene's, 2 and 4 the low-resolution targets'.
    /// </summary>
    public int CountFor(int divisor) => _divisorCounts[divisor];
    /// <summary>
    /// Draws prepared this frame for the scene target (full size).
    /// </summary>
    public int FullCount => _divisorCounts[1];
    /// <summary>
    /// Draws prepared this frame for the low-resolution targets.
    /// </summary>
    public int LowCount => _divisorCounts[2] + _divisorCounts[4];

    /// <summary>
    /// Records the draws of the last <see cref="Prepare"/> into the open pass: the full-size ones (colour into the scene) or the low-resolution ones
    /// (premultiplied into the accumulation target, whose pass the caller opened).
    /// </summary>
    public void Record(int divisor, SoftDepth? softDepth = null)
    {
        if (_divisorCounts[divisor] == 0) return;
        bool low = divisor > 1;
        var cmd = _gpu.BeginGuest(low ? "particles low" : "particles");
        var targets = _gpu.CurrentTargets();
        bool hasDepth = targets.Formats.Depth != InternalFormat.None, hasColour = targets.Formats.Colour != InternalFormat.None;
        var baseState = _gpu.CurrentState();
        cmd.SetViewport(targets.Viewport);
        cmd.SetScissor(targets.Scissor);

        // The alpha channel of the scene target carries the characters' mask: particles write colour only (the low-resolution target uses all four).
        const ColorMask rgb = ColorMask.R | ColorMask.G | ColorMask.B;
        RecordDraws(cmd, in baseState, in targets, hasDepth, hasColour, low ? rgb | ColorMask.A : rgb, low ? Kind.Low : Kind.Colour, softDepth,
            divisor);
        _gpu.EndGuest(cmd);
    }

    /// <summary>
    /// Scratch for a technique's instances, grown as needed.
    /// </summary>
    ParticleInstance[] _scratch = new ParticleInstance[4096];
    /// <summary>
    /// The draw, update and collection ticks summed and their frame counts (for the means).
    /// </summary>
    long _drawTotal, _drawFrames, _updateTotal, _updateFrames, _collectTotal;
    /// <summary>
    /// Mean per-frame cost of filling the instance buffers (inside Draw), in ms.
    /// </summary>
    public double CollectMilliseconds => _drawFrames == 0 ? 0 : _collectTotal * 1000.0 / Stopwatch.Frequency / _drawFrames;
    /// <summary>
    /// Mean main-thread cost of Update and Draw (draw includes the wait for the simulation) per frame, in ms (for the benchmarks).
    /// </summary>
    public (double Update,
        double Draw) MeanMainThreadMilliseconds => (_updateFrames == 0 ? 0 : _updateTotal * 1000.0 / Stopwatch.Frequency / _updateFrames,
        _drawFrames == 0 ? 0 : _drawTotal * 1000.0 / Stopwatch.Frequency / _drawFrames);

    /// <summary>
    /// The prepare without its timing.
    /// </summary>
    void PrepareInner(Matrix4x4 viewProjectionMatrix, Matrix4x4 closeViewProjection, float nearPlane, Matrix4x4 view, Vector3 eye,
        Vector3 sunDirection, float pixelsPerUnit, float screenPixels, int forcedDivisor, bool late)
    {
        (_lastDivisors, _nextDivisors) = (_nextDivisors, _lastDivisors);
        _nextDivisors.Clear();
        Sync();
        Array.Clear(_divisorCounts);
        _fireDraws = 0;
        _drawnParticles = 0;
        _drawnUnits = 0;
        _lateStreaks = 0;
        _coveragePending = false;
        if (!Enabled || (_groups.WeatherGroups.Count == 0 && _groups.Placers.Count == 0 && Tracers.Count == 0 && Ribbons.Count == 0)) return;
        _draws.Clear();
        var frame = _gpu.Frame;
        var forward = -new Vector3(view.M13, view.M23, view.M33);   // the view's -Z axis in the world
        CollectUnits(WorldCamera.FrustumPlanes(viewProjectionMatrix), eye);   // eye-relative: tested with positions less the eye
        foreach (var (u, rain, camera, placed) in _drawUnits)
        {
            var offset = u.Anchor - eye;
            if (u.Simulation is not { } sim || u.CatchingUp) continue;
            float shown = (RangeFade ? u.RangeFade : 1) * u.Alpha;
            if (shown <= 0) continue;
            _drawnUnits++;
            var tint = u.Tint * u.Effect.SkyTint(SkyColour);
            for (int t = 0; t < sim.Techniques.Count; t++)
            {
                int n = sim.TechniqueParticleCount(t);
                var def = sim.Techniques[t];
                if (n == 0 || !def.Enabled || !def.Renderer.IsBillboard) continue;
                var material = Library.FindMaterial(def.Material);
                if (material is null || TextureFor(material) is not { } texture) continue;   // a texture still decoding: left out of this frame
                long collectStart = Stopwatch.GetTimestamp();

                // Built in ordinary memory and copied over in one go: the frame constants are write-combined upload memory, where per-field
                // writes and the partition's reads are slow (this was 5 ms for 18000 particles).
                if (_scratch.Length < n) _scratch = new ParticleInstance[Math.Max(n, _scratch.Length * 2)];

                // A unit stepped at a lower rate (StartSimulation) is drawn ahead by the time it has queued since its last step, so it moves every
                // frame.
                int written = sim.Collect(t, _scratch.AsSpan(0, n), material.Blend == ParticleBlend.Add ? tint * shown : tint,
                    EffectOpacity(u.Effect.Name) * shown, offset, Math.Min(u.Pending, MaxDrawAhead));
                if (written == 0) continue;
                written = FilterAndPartitionClose(_scratch, written, forward, nearPlane, ModeOf(def.Renderer.BillboardType) == 0, out int close);
                if (written == 0) continue;
                if (_gpu is not GpuContext && !MetalCloseParticles) close = 0;
                var instances = frame.AllocateConstants((ulong)(written * InstanceBytes), 16);
                _scratch.AsSpan(0, written).CopyTo(new Span<ParticleInstance>(instances.Pointer, written));
                long collected = Stopwatch.GetTimestamp() - collectStart;
                _collectTotal += collected;
                int divisor = 1;
                float fill = 0;
                // A burst that scatters (dust, spray: EffectUnit.Scatters) is no fire, whatever its blend.
                bool scatter = u.Scatters;
                bool fire = placed && material.Blend == ParticleBlend.Add && !scatter;
                bool streak = fire && sim.CrossingTime(t) < StreakSeconds;
                bool lateStreak = (streak || rain) && StreaksAfterUpscale is not null;
                if (lateStreak) _lateStreaks++;
                // A mod's effect on an anchor marked AtFullResolution never goes to the low-resolution targets (docs/modding.md "Visual effects").
                bool lowResBlend = material.Blend == ParticleBlend.Alpha || material.Blend == ParticleBlend.Add;
                if (pixelsPerUnit > 0 && !rain && !fire && !u.FullResolution && lowResBlend)
                {
                    float needed = material.Texture is { } name && _pixelsNeeded.TryGetValue(name, out float texels) ? texels : 1;
                    (divisor, fill) = DivisorFor(_scratch.AsSpan(0, written), forward, nearPlane, pixelsPerUnit, screenPixels, forcedDivisor,
                        _lastDivisors.TryGetValue((u, t), out int last) ? last : 0, needed);
                    _nextDivisors[(u, t)] = divisor;
                }
                _draws.Add(new DrawItem { Instances = instances, Count = written, Close = close, Technique = def, Material = material,
                    Texture = texture, Divisor = divisor, Fill = fill, Rain = rain, Camera = camera, Fire = fire, Scatter = scatter,
                    Translucent = u.Translucent, Streak = streak, Late = lateStreak });
                _drawnParticles += written;
            }
        }
        if (Tracers.Count > 0) AddTracers(frame, eye, forward, nearPlane);
        if (Ribbons.Count > 0) AddRibbons(frame, eye, forward, nearPlane);

        // A size is worth its two extra passes (the depth reduction, the composite) only when it saves enough fill: it is taken up from MinLayers and
        // left below half that (so a storm thickening or the view turning does not flip the dust between full size and low resolution, which looked
        // different, every few frames). Not after a vendor upscaler: there the low-resolution draws are kept out of what it upscales, and full-size
        // dust drifting in it trailed in streaks.
        ChooseSizes(late, forcedDivisor);
        foreach (var d in _draws)
        {
            _divisorCounts[d.Divisor]++;
            if (d.Fire) _fireDraws++;
        }
        if (_draws.Count == 0) return;

        StoreFrame(eye, viewProjectionMatrix, closeViewProjection, view, sunDirection);
    }

    /// <summary>
    /// Lists the units to draw, farthest first: the weather's and the placed ones that are within the draw range and in view.
    /// </summary>
    void CollectUnits(Vector4[] planes, Vector3 eye)
    {
        var units = _drawUnits;
        units.Clear();
        for (int gi = 0; gi < _groups.Count; gi++)
        {
            var g = _groups.At(gi);
            if (g.Hidden) continue;
            for (int ui = 0; ui < g.Units.Count; ui++)
            {
                var u = g.Units[ui];
                if (!WeatherParticles && g.Entry is not null) continue;
                if (u.Radius != float.PositiveInfinity)
                {
                    if (u.DistanceToCamera - u.Radius > DrawRange) continue;
                    if (!InFrustum(planes, u.Position - eye, u.Radius)) continue;
                }

                units.Add((u, g.Effect.Type is EffectType.CameraRain or EffectType.CameraAcidRain, g.Effect.IsCameraGroup, g.Entry is null));
            }
        }

        units.Sort((a, b) => b.Unit.DistanceToCamera.CompareTo(a.Unit.DistanceToCamera));
    }

    /// <summary>
    /// Picks each size (half and quarter resolution) by its layers: taken up from <see cref="MinLayers"/> and left below half that. Not when a
    /// vendor upscaler forces the divisor (<paramref name="forcedDivisor"/>).
    /// </summary>
    void ChooseSizes(bool late, int forcedDivisor)
    {
        if (forcedDivisor != 0) return;
        for (int s = 0; s < 2; s++)
        {
            int size = s == 0 ? 2 : 4;
            float layers = 0;
            foreach (var d in _draws)
            {
                if (d.Divisor == size) layers += d.Fill;
            }

            _sizeInUse[s] = late || (_sizeInUse[s] ? layers >= MinLayers * 0.5f : layers >= MinLayers);
            if (_sizeInUse[s]) continue;
            for (int i = 0; i < _draws.Count; i++)
            {
                if (_draws[i].Divisor != size) continue;
                var d = _draws[i];
                d.Divisor = 1;
                _draws[i] = d;
            }
        }
    }

    /// <summary>
    /// Keeps the frame's camera-relative matrices, right and up, ambient light and eye for the draws.
    /// </summary>
    void StoreFrame(Vector3 eye, Matrix4x4 viewProjectionMatrix, Matrix4x4 closeViewProjection, Matrix4x4 view, Vector3 sunDirection)
    {
        // Camera-relative positions and matrices (the caller's are eye-relative: RenderOrigin).
        var (vp, closeVp) = (viewProjectionMatrix, closeViewProjection);
        var right = new Vector3(view.M11, view.M21, view.M31);
        var up = new Vector3(view.M12, view.M22, view.M32);
        // basic.hlsl's AMBIENT reads SharedSkyParams' sunDirection, whose height the game clamps to 0 below the horizon (FUN_14066f190):
        // at night the factor is 0.2, not the 0.1 the real sun gives. When the sky supplies AmbientFactor, dust clouds follow night lighting too.
        float ambient = AmbientFactor ?? Math.Clamp(MathF.Max(sunDirection.Y, 0) * 5 + 0.2f, 0.1f, 1f);
        (_frameVp, _frameCloseVp, _frameRight, _frameUp, _frameAmbient, _frameEye) = (vp, closeVp, right, up, ambient, eye);
        _coveragePending = true;
    }

    /// <summary>
    /// The <see cref="Tracers"/> as one draw, after the effects': each a quad centred between its ends, as long as they are apart, its up along the
    /// travel.
    /// </summary>
    void AddTracers(IGpuFrame frame, Vector3 eye, Vector3 forward, float nearPlane)
    {
        int n = 0;
        if (_scratch.Length < Tracers.Count) _scratch = new ParticleInstance[Math.Max(Tracers.Count, _scratch.Length * 2)];
        foreach (var t in Tracers)
        {
            var along = t.Head - t.Tail;
            float length = along.Length();
            if (length < 1e-3f || Vector3.Distance(t.Head, eye) - length > DrawRange) continue;
            _scratch[n++] = new ParticleInstance { Position = (t.Head + t.Tail) * 0.5f - eye, Direction = along / length, Width = t.Width,
                Height = length, Colour = t.Colour };
        }
        if (n == 0) return;
        n = FilterAndPartitionClose(_scratch, n, forward, nearPlane, pointBillboard: false, out int close);
        if (n == 0) return;
        if (_gpu is not GpuContext && !MetalCloseParticles) close = 0;
        var instances = frame.AllocateConstants((ulong)(n * InstanceBytes), 16);
        _scratch.AsSpan(0, n).CopyTo(new Span<ParticleInstance>(instances.Pointer, n));
        _draws.Add(new DrawItem { Instances = instances, Count = n, Close = close, Technique = TracerTechnique, Material = TracerMaterial,
            Texture = _tracerTexture, Divisor = 1, Tracer = true, Late = StreaksAfterUpscale is not null });
        if (StreaksAfterUpscale is not null) _lateStreaks++;
        _drawnParticles += n;
    }

    /// <summary>
    /// The billboard type that makes the shader place a quad on its own axes (mode 5).
    /// </summary>
    const string RibbonBillboard = "meitou_quad";
    /// <summary>
    /// The trails' technique: a quad on its own axes.
    /// </summary>
    static readonly PuTechniqueDef RibbonTechnique = new()
    {
        Name = "meitou ribbon",
        Renderer = new PuRendererDef { TypeName = "Billboard", BillboardType = RibbonBillboard },
        Source = new PuNode("technique", [], 0),
    };
    /// <summary>
    /// The trails' own material when a style names none: additive, depth tested and not written, unlit, clamped.
    /// </summary>
    static readonly ParticleMaterial RibbonMaterial = new("meitou ribbon", null, ParticleBlend.Add, DepthCheck: true, DepthWrite: false,
        Ambient: false, Vector4.One, Clamp: true);
    /// <summary>
    /// The trails' texture height in pixels (one column: it varies across the trail only).
    /// </summary>
    const int RibbonTextureHeight = 32;
    /// <summary>
    /// The trails' own soft streak (<see cref="RibbonPixels"/>).
    /// </summary>
    readonly SampledImage _ribbonTexture;
    /// <summary>
    /// The trail pieces by material ("" for the trails' own), kept to avoid allocating.
    /// </summary>
    readonly Dictionary<string, List<Modding.TrailQuad>> _ribbonGroups = new(StringComparer.Ordinal);

    /// <summary>
    /// The trails' white streak: opaque along its middle, its alpha falling off softly to both edges.
    /// </summary>
    static byte[] RibbonPixels()
    {
        var rgba = new byte[RibbonTextureHeight * 4];
        for (int y = 0; y < RibbonTextureHeight; y++)
        {
            float across = (y + 0.5f) / RibbonTextureHeight * 2 - 1;
            rgba[y * 4] = rgba[y * 4 + 1] = rgba[y * 4 + 2] = 255;
            rgba[y * 4 + 3] = (byte)MathF.Round(Math.Clamp(1 - across * across, 0, 1) * 255);
        }
        return rgba;
    }

    /// <summary>
    /// The <see cref="Ribbons"/>, one draw per material; a material the particles do not have draws as the trails' own, one whose texture is still
    /// decoding waits a frame.
    /// </summary>
    void AddRibbons(IGpuFrame frame, Vector3 eye, Vector3 forward, float nearPlane)
    {
        foreach (var list in _ribbonGroups.Values) list.Clear();
        foreach (var q in Ribbons)
        {
            string key = q.Material is { } name && Library.FindMaterial(name) is not null ? name : "";
            if (!_ribbonGroups.TryGetValue(key, out var list)) _ribbonGroups[key] = list = [];
            list.Add(q);
        }

        foreach (var (key, list) in _ribbonGroups)
        {
            if (list.Count == 0) continue;

            var material = key.Length == 0 ? RibbonMaterial : Library.FindMaterial(key)!;
            var texture = key.Length == 0 ? _ribbonTexture : TextureFor(material);
            if (texture is not null) AddRibbonDraw(frame, list, material, texture, eye, forward, nearPlane);
        }
    }

    /// <summary>
    /// One material's trail pieces as one draw.
    /// </summary>
    void AddRibbonDraw(IGpuFrame frame, List<Modding.TrailQuad> pieces, ParticleMaterial material, SampledImage texture, Vector3 eye,
        Vector3 forward, float nearPlane)
    {
        int n = 0;
        if (_scratch.Length < pieces.Count) _scratch = new ParticleInstance[Math.Max(pieces.Count, _scratch.Length * 2)];
        bool additive = material.Blend == ParticleBlend.Add;
        foreach (var q in pieces)
        {
            if (RibbonPiece(q, eye, additive) is { } piece) _scratch[n++] = piece;
        }
        if (n == 0) return;

        n = FilterAndPartitionClose(_scratch, n, forward, nearPlane, pointBillboard: false, out int close);
        if (n == 0) return;
        if (_gpu is not GpuContext && !MetalCloseParticles) close = 0;
        var instances = frame.AllocateConstants((ulong)(n * InstanceBytes), 16);
        _scratch.AsSpan(0, n).CopyTo(new Span<ParticleInstance>(instances.Pointer, n));
        _draws.Add(new DrawItem { Instances = instances, Count = n, Close = close, Technique = RibbonTechnique, Material = material,
            Texture = texture, Divisor = 1, Tracer = true });
        _drawnParticles += n;
    }

    /// <summary>
    /// A trail piece as an instance (camera-relative): a swept band's parallelogram between its two samples (right from the older to the newer,
    /// up from base to tip), or a point ribbon's quad from the older to the newer point turned to face the eye; null when it is too small or out
    /// of range. An additive one's colour is taken by its alpha.
    /// </summary>
    internal static ParticleInstance? RibbonPiece(in Modding.TrailQuad q, Vector3 eye, bool additive)
    {
        var centre = (q.BaseA + q.TipA + q.BaseB + q.TipB) * 0.25f;
        bool band = Vector3.DistanceSquared(q.BaseA, q.TipA) > 1e-6f;
        var right = band ? (q.BaseA + q.TipA - q.BaseB - q.TipB) * 0.5f : q.BaseA - q.BaseB;
        var up = band ? (q.TipA + q.TipB - q.BaseA - q.BaseB) * 0.5f : Vector3.Cross(right, eye - centre);
        float width = right.Length();
        float height = band ? up.Length() : (q.WidthA + q.WidthB) * 0.5f;
        if (width < 1e-3f || up.LengthSquared() < 1e-12f || height <= 0 || Vector3.Distance(centre, eye) > DrawRange) return null;

        right /= width;
        up = Vector3.Normalize(up);
        var rgb = new Vector3(q.Colour.X, q.Colour.Y, q.Colour.Z) * (additive ? q.Colour.W : 1);
        return new ParticleInstance { Position = centre - eye, Rotation = right.X, Direction = up, Width = width,
            Colour = new Vector4(rgb, q.Colour.W), Height = height, Depth = q.Along, Pad0 = right.Y, Pad1 = right.Z };
    }


    /// <summary>
    /// This frame's camera-relative view-projections: the scene's, the close one, and the low-resolution draws' pair.
    /// </summary>
    Matrix4x4 _frameVp, _frameCloseVp, _frameLowVp, _frameLowCloseVp;
    /// <summary>
    /// The camera's right and up axes.
    /// </summary>
    Vector3 _frameRight, _frameUp;
    /// <summary>
    /// The sprites' ambient light from the sun's height.
    /// </summary>
    float _frameAmbient;
    /// <summary>
    /// Whether this frame's draws have not yet been written into the reactive mask.
    /// </summary>
    bool _coveragePending;
    /// <summary>
    /// The fire draws (<see cref="DrawItem.Fire"/>) prepared this frame.
    /// </summary>
    int _fireDraws;

    /// <summary>
    /// Whether this frame drew particles that <see cref="DrawCoverage"/> has not yet written into the upscalers' reactive mask.
    /// </summary>
    public bool HasCoverage => _coveragePending && _draws.Count > 0;

    /// <summary>
    /// Whether this frame drew fire (<see cref="DrawItem.Fire"/>), for <see cref="DrawFireLight"/>.
    /// </summary>
    public bool HasFire => _coveragePending && _fireDraws > 0;

    #endregion

    #region Streaks

    /// <summary>
    /// A fire draw whose particles travel their own larger side in less than this (<see cref="ParticleSimulation.CrossingTime"/>, seconds) is a
    /// streak: sparks, which are in a pixel for a frame, where a flame's sprites stay in place (docs/render-post.md "Streaks": the Holy Sinner
    /// Torch's sparks 0.020 at most, its flames and the street torch's 0.26 at least).
    /// </summary>
    public const float StreakSeconds = 0.1f;
    /// <summary>
    /// How many draws of this frame are kept for <see cref="DrawStreaks"/>.
    /// </summary>
    int _lateStreaks;
    /// <summary>
    /// The scene depth's pixels per pixel of the target <see cref="DrawStreaks"/> records into.
    /// </summary>
    float _lateDepthScale;

    /// <summary>
    /// Set before <see cref="Prepare"/> by a chain that upscales with a vendor upscaler (DLSS, FSR, MetalFX): the scene's view-projections without
    /// the jitter. The streaks (a fire's sparks, rain, the bolts' tracers) are then left out of the scene and the reactive mask and drawn over
    /// the upscaler's output by <see cref="DrawStreaks"/>: a sprite under a render pixel wide that is in it for a frame or a few is noise to
    /// the upscaler; DLSS dropped nearly all of the Holy Sinner Torch's sparks and of a tracer and three quarters of the rain
    /// (docs/render-post.md "Streaks"). Null: they are drawn in the scene.
    /// </summary>
    public (Matrix4x4 ViewProjection, Matrix4x4 Close)? StreaksAfterUpscale { get; set; }

    /// <summary>
    /// Whether the last <see cref="Prepare"/> kept streaks for <see cref="DrawStreaks"/>.
    /// </summary>
    public bool HasLateStreaks => _lateStreaks > 0;

    /// <summary>
    /// Records the streaks kept by the last <see cref="Prepare"/> into the open pass: the upscaler's output, of the display's size and without a
    /// depth attachment. Each fragment is tested against <paramref name="sceneDepth"/> (the scene's depth, of the render size) instead:
    /// <paramref name="depthScale"/> of its pixels to one of the target's.
    /// </summary>
    public void DrawStreaks(SoftDepth sceneDepth, float depthScale)
    {
        if (!HasLateStreaks) return;

        var cmd = _gpu.BeginGuest("particle streaks");
        var targets = _gpu.CurrentTargets();
        var baseState = _gpu.CurrentState();
        cmd.SetViewport(targets.Viewport);
        cmd.SetScissor(targets.Scissor);

        _lateDepthScale = depthScale;
        RecordDraws(cmd, in baseState, in targets, false, true, ColorMask.R | ColorMask.G | ColorMask.B, Kind.Late, sceneDepth);
        _gpu.EndGuest(cmd);
    }

    #endregion

    #region Coverage

    /// <summary>
    /// The frame's particles again into the upscalers' reactive mask (docs/renderer-native.md 8.20): the same quads and matrices as the colour draw,
    /// adding their alpha (or brightness times alpha, for additive ones) into <paramref name="mask"/>'s channels. Without it the temporal history
    /// keeps about 90% of what was behind a fast, thin particle (rain), which then barely shows. Both post chains pass <paramref name="depthTest"/>
    /// with the scene's depth bound, so a particle hidden behind terrain does not make its pixels less stable. Called by the post chain with the
    /// target bound (cleared or loaded as it wants), once per frame after <c>Draw</c>.
    /// </summary>
    public void DrawCoverage(ColorMask mask, bool depthTest = false, SoftDepth? softDepth = null)
    {
        if (!HasCoverage || FullCount == 0) return;
        var cmd = _gpu.BeginGuest("particle coverage");
        var targets = _gpu.CurrentTargets();
        var baseState = _gpu.CurrentState();
        cmd.SetViewport(targets.Viewport);
        cmd.SetScissor(targets.Scissor);
        RecordDraws(cmd, in baseState, in targets, depthTest, true, mask, Kind.Coverage, softDepth);
        _gpu.EndGuest(cmd);
    }

    /// <summary>
    /// The frame's fire again (<see cref="DrawItem.Fire"/>: the placed effects' additive flames and sparks), as the colour draw drew it, each
    /// sprite's brightest channel added into the bound target's red: how much of a pixel's light is fire, which the composite keeps out of the
    /// Meitou tone curve (docs/render-post.md "Colour, night and particles"). Called by the post chain with the target cleared and the scene's
    /// depth bound, once per frame after <c>Draw</c>.
    /// </summary>
    public void DrawFireLight(SoftDepth? softDepth = null)
    {
        if (!HasFire) return;
        var cmd = _gpu.BeginGuest("particle fire light");
        var targets = _gpu.CurrentTargets();
        var baseState = _gpu.CurrentState();
        cmd.SetViewport(targets.Viewport);
        cmd.SetScissor(targets.Scissor);
        RecordDraws(cmd, in baseState, in targets, true, true, ColorMask.R, Kind.FireLight, softDepth);
        _gpu.EndGuest(cmd);
    }

    /// <summary>
    /// What a draw records: colour into the scene, coverage for the upscalers' reactive mask, into the low-resolution accumulation target, or the
    /// fire's light for the composite.
    /// </summary>
    enum Kind
    {
        /// <summary>
        /// Colour into the scene.
        /// </summary>
        Colour,
        /// <summary>
        /// Coverage for the upscalers' reactive mask.
        /// </summary>
        Coverage,
        /// <summary>
        /// Premultiplied into the low-resolution accumulation target.
        /// </summary>
        Low,
        /// <summary>
        /// The fire draws alone, lit and faded as their colour is, their brightest channel added (the scene's fire: not the streaks kept for
        /// after the upscaler).
        /// </summary>
        FireLight,
        /// <summary>
        /// The streaks' colour over the upscaler's output (<see cref="DrawStreaks"/>).
        /// </summary>
        Late
    }

    /// <summary>
    /// The scene's depth for the Meitou <c>fog</c> switch's soft fade (docs/render-post.md "Fog"): a colour copy at the pass's size (the depth
    /// attachment itself cannot be read while it is tested), with the scene projection's near and far planes.
    /// </summary>
    public readonly record struct SoftDepth(SampledTexture Texture, float Near, float Far);

    /// <summary>
    /// Whether the last <see cref="Prepare"/> has low-resolution draws, whose coverage the post chain derives from the accumulation target
    /// (<see cref="PostProcess"/>).
    /// </summary>
    public bool HasLowCoverage => _coveragePending && LowCount > 0;

    /// <summary>
    /// Each unit's techniques' sizes last frame and this one (<see cref="DivisorFor"/>'s hysteresis), and whether each low-resolution size (half,
    /// quarter) was in use last frame.
    /// </summary>
    Dictionary<(EffectUnit, int), int> _lastDivisors = [], _nextDivisors = [];
    /// <summary>
    /// See <see cref="_lastDivisors"/>: whether each low-resolution size (half, quarter) was in use last frame.
    /// </summary>
    readonly bool[] _sizeInUse = new bool[2];

    /// <summary>
    /// The size a draw of these particles gets: the larger their mean screen size, the smaller the target (soft big sprites lose nothing at a
    /// fraction of the pixels; thin streaks keep their full size). With <paramref name="last"/> (the size the same technique of the same unit had
    /// last frame) a size is left only 15 % past its threshold, so a draw near one does not flip between sizes, which looked different, as the camera
    /// moves. A smaller target must also leave the sprites the pixels their texture needs (<paramref name="needed"/>,
    /// <see cref="ParticleTextureDetail"/>): the Border Zone's dust swirls carry crisp dark twigs, 5 to 20 units, that a quarter-size target blurred
    /// into smudges whenever a few flew close to the camera.
    /// </summary>
    static (int Divisor, float Fill) DivisorFor(ReadOnlySpan<ParticleInstance> instances, Vector3 forward, float nearPlane, float pixelsPerUnit,
        float screenPixels, int forced, int last = 0,
        float needed = 1)
    {
        double area = 0;
        foreach (ref readonly var p in instances)
        {
            float scale = pixelsPerUnit / Math.Max(Vector3.Dot(p.Position, forward), nearPlane);
            area += (double)p.Width * p.Height * scale * scale;
        }
        float fill = (float)(area / screenPixels);
        if (forced > 0) return (forced >= 3 ? 4 : forced, fill);
        double size = Math.Sqrt(area / instances.Length);
        int divisor = size >= QuarterPixels ? 4 : size >= HalfPixels ? 2 : 1;
        if (last == 4 && size >= QuarterPixels * 0.85) divisor = 4;
        else if (last >= 2 && divisor < 2 && size >= HalfPixels * 0.85) divisor = 2;
        else if (last == 2 && divisor == 4 && size < QuarterPixels * 1.15) divisor = 2;
        else if (last == 1 && divisor == 2 && size < HalfPixels * 1.15) divisor = 1;
        while (divisor > 1 && size / divisor < needed * (last >= divisor ? 0.85 : 1)) divisor /= 2;
        return (divisor, fill);
    }

    /// <summary>
    /// Cached per-draw <see cref="DrawState"/> variants keyed by base state, depth-test flag, blend mode, and colour mask.
    /// </summary>
    readonly Dictionary<(DrawState Base, bool DepthTest, BlendState Blend, ColorMask Mask), DrawState> _drawStateCache = [];

    /// <summary>
    /// Returns a cached <see cref="DrawState"/> matching the particle pass parameters without allocating on every draw.
    /// </summary>
    DrawState CachedParticleState(DrawState baseState, bool depthTest, BlendState blend, ColorMask mask)
    {
        var key = (baseState, depthTest, blend, mask);
        if (_drawStateCache.TryGetValue(key, out var cached)) return cached;

        if (_drawStateCache.Count >= 64) _drawStateCache.Clear();
        return _drawStateCache[key] = baseState with
        {
            Cull = CullMode.None,
            DepthTest = depthTest,
            DepthWrite = false,
            ColourMask = mask,
            Blend = blend,
        };
    }

    /// <summary>
    /// Records the prepared draws of <paramref name="divisor"/> for <paramref name="kind"/>: per draw the far particles depth tested, then the ones
    /// nearer than the near plane without the test. The draws keep their order (the blending needs it); each pass records only the state and
    /// uniforms that differ from the previous one's (<see cref="Recorded"/>).
    /// </summary>
    void RecordDraws(IGpuCommandList cmd, in DrawState baseState, in PassTargets targets, bool hasDepth, bool hasColour,
        ColorMask rgb, Kind kind, SoftDepth? softDepth, int divisor = 1)
    {
        int coverage = kind == Kind.Coverage ? 1 : 0;
        var (vp, closeVp) = kind switch
        {
            Kind.Low => (_frameLowVp, _frameLowCloseVp),
            Kind.Late => StreaksAfterUpscale ?? (_frameVp, _frameCloseVp),
            _ => (_frameVp, _frameCloseVp),
        };
        _program.ApplyGlobals();   // the atmosphere's and the shadows' uniforms (the Meitou lit sprites)
        _program.Set(_cameraRight, _frameRight);
        _program.Set(_cameraUp, _frameUp);
        _program.Set(_particleEye, _frameEye);
        var recorded = new Recorded();
        foreach (var d in _draws)
        {
            if (d.Divisor != divisor || d.Late != (kind == Kind.Late) || (kind == Kind.FireLight && !d.Fire)) continue;
            var m = d.Material;
            SetDrawUniforms(d, rgb, kind, coverage, softDepth, targets, divisor);

            // The far particles first (tested against the scene's depth), then the ones nearer than the near plane (no depth test).
            for (int pass = 0; pass < 2; pass++)
            {
                bool close = pass == 1;
                int first = close ? 0 : d.Close, count = close ? d.Close : d.Count - d.Close;
                if (count == 0) continue;
                var state = CachedParticleState(baseState, hasDepth && m.DepthCheck && !close, BlendOf(m, rgb, kind, coverage, hasColour), rgb);
                _program.Set(_viewProjection, close ? closeVp : vp);
                RecordPass(cmd, state, targets, d, first, count, ref recorded);
            }
        }
    }

    /// <summary>
    /// The uniforms and textures of a draw (the same for both its passes): its billboard, colour, coverage, soft fade, lighting and interior cut.
    /// </summary>
    void SetDrawUniforms(in DrawItem d, ColorMask rgb, Kind kind, int coverage, SoftDepth? softDepth, in PassTargets targets, int divisor)
    {
        var m = d.Material;
        var r = d.Technique.Renderer;
        SetCoverage(d, m, rgb, kind, coverage);
        _program.Set(_mode, ModeOf(r.BillboardType));
        _program.Set(_anchor, AnchorOf(r.Origin));
        _program.Set(_commonDirection, r.CommonDirection);
        _program.Set(_commonUp, r.CommonUp);
        float lit = m.Ambient ? _frameAmbient : 1;
        _program.Set(_colourScale, m.ColourScale.X * lit, m.ColourScale.Y * lit, m.ColourScale.Z * lit, m.ColourScale.W);
        _program.Bind(_textureSlot, d.Texture.Sampled());
        SetSoftAndLight(d, kind, softDepth);
        SetInteriorCut(d, m, targets, divisor);
    }

    /// <summary>
    /// The blend of a pass: premultiplied over into the low-resolution target, the coverage's into the reactive mask, else the material's.
    /// </summary>
    static BlendState BlendOf(ParticleMaterial m, ColorMask rgb, Kind kind, int coverage, bool hasColour) =>
        kind == Kind.Low ? new BlendState(true, BlendingFactor.One, BlendingFactor.OneMinusSrcAlpha)
            : kind == Kind.FireLight ? new BlendState(true, BlendingFactor.One, BlendingFactor.One)
            // The reactive mask is a per-pixel confidence in [0, 1]: overlapping particles must not add past 1.
            // (TAA's motion alpha keeps the additive 2 = all-current-frame convention.)
            : coverage != 0 ? rgb == ColorMask.R
                ? new BlendState(true, BlendingFactor.One, BlendingFactor.One, BlendOperation.Max, BlendOperation.Max)
                : new BlendState(true, BlendingFactor.One, BlendingFactor.One)
            : hasColour ? BlendFor(m.Blend) : BlendState.Off;

    /// <summary>
    /// The coverage uniforms of a draw: what it writes into the reactive mask, at most how much and with which gain.
    /// </summary>
    void SetCoverage(in DrawItem d, ParticleMaterial m, ColorMask rgb, Kind kind, int coverage)
    {
        int mode = kind == Kind.FireLight ? 5
            : kind == Kind.Low ? (m.Blend == ParticleBlend.Alpha ? 3 : 4)
            : coverage == 0 ? 0
            : m.Blend == ParticleBlend.Alpha ? 1
            : 2;
        _program.Set(_coverageMode, mode);

        // The TAA takes half the motion target's alpha, so 2 is "all current frame". Rain's streaks change fast with a small alpha per pixel:
        // the history would keep most of what is behind them, so they count 30x, saturating. Fire counts its brightness, at most 0.9 of
        // "all current frame" (AMD's guidance for FSR's reactive mask), so a distant flame a few pixels high keeps some history and does not
        // flicker; its sparks (Streak) are in a pixel for one frame, so they count 30x as rain does: counted by their brightness the TAA
        // showed under a third of each. The other sprites count as they are: 30x on big soft ones (dust, smoke) would fill the mask and leave
        // FSR and TAA no history (docs/render-post.md).
        float all = rgb == ColorMask.A ? 2f : 1f;
        _program.Set(_coverageLimit, d.Fire ? 0.9f * all : all);
        _program.Set(_coverageGain, d.Rain || d.Tracer || d.Streak ? 30f : 1f);
    }

    /// <summary>
    /// The soft fade against the scene's depth and the Meitou sun lighting of a draw's sprites.
    /// </summary>
    void SetSoftAndLight(in DrawItem d, Kind kind, SoftDepth? softDepth)
    {
        var m = d.Material;
        int coverage = kind == Kind.Coverage ? 1 : 0;

        // The draws over the upscaler's output always have the depth, for their test (a material without depth_check does not take it: a
        // negative scale) and the open-building front cut; they fade into it only where the scene's draws do (the Meitou fog).
        bool late = kind == Kind.Late;
        int fade = softDepth is null || (late && !Lit) ? 0 : SoftFadeOf(d);
        var sd = softDepth.GetValueOrDefault();
        _program.Set(_soft, fade, sd.Near, sd.Far, !late ? 0f : m.DepthCheck ? _lateDepthScale : -_lateDepthScale);

        bool litOn = Lit && coverage == 0;
        _program.Set(_litVertex, litOn ? 1 : 0, 0, SunGlow, 0);
        _program.Set(_litFragment, litOn ? 1 : 0, Math.Clamp(SunShade, 0, 1),
            m.Blend == ParticleBlend.Alpha ? 0 : m.Blend == ParticleBlend.Add ? 1 : 2, 0);

        // Every pass of a lit scatterer, the reactive mask's too: what it adds is what it shows.
        _program.Set(_dustLight, LitDust && d.Scatter ? 1 : 0, DustNoon.X, DustNoon.Y, d.Translucent ? 1 : 0);
        _program.Bind(_softDepthSlot, softDepth is { } bound ? bound.Texture : _white.Sampled());
    }

    /// <summary>
    /// The soft fade of a draw by its blend (the fragment stage's <c>uSoft.x</c>): an alpha sprite fades its alpha (1), an additive or
    /// colour-blended one its colour (2), a modulating one towards white (3). Fire takes none (0), as the game draws it, and so the streaks
    /// over the upscaler's output (fire all): a flame burns inside its fuel (a campfire's logs cross the flame's middle, a torch's bowl holds
    /// it), nearer than the fade's shortest distance, so the fade took the flame off the wood and left the lit log end as a flat yellow patch
    /// in the fire (docs/render-post.md "Fog").
    /// </summary>
    static int SoftFadeOf(in DrawItem d)
    {
        if (d.Fire) return 0;

        return d.Material.Blend switch
        {
            ParticleBlend.Alpha => 1,
            ParticleBlend.Add or ParticleBlend.ColourBlend => 2,
            ParticleBlend.Modulate => 3,
            _ => 0,
        };
    }

    /// <summary>
    /// The interior cut of a material's sprites: on when it clips inside buildings (<see cref="ParticleMaterial.ClipInterior"/>) and the mask drew
    /// this frame, read at the mask's size whatever the target's (the low-resolution ones, after the upscale). The open-building front cut
    /// (<c>uInterior.w</c>, Fixes settings <c>Rain in open buildings</c>) applies only to full-size camera-box effects (rain and ash flakes, which
    /// stay ahead of the eye so the game's rule misses them when zoomed out): world-space duststorms are already cut inside buildings by the game's
    /// rule, and cutting them in front of an open building punches a blocky hole through the dust between the camera and the building.
    /// </summary>
    void SetInteriorCut(in DrawItem d, ParticleMaterial m, in PassTargets targets, int divisor)
    {
        var viewport = targets.Viewport;
        if (!m.ClipInterior || InteriorCut?.DepthRange is not { } range || viewport.Width <= 0 || viewport.Height <= 0)
        {
            _program.Set(_interior, 0f, 0f, 0f, 0f);
            _program.Bind(_interiorSlot, _white.Sampled());
            return;
        }

        float frontCut = !d.Camera || divisor != 1 ? 0f : InteriorCut.EyeInOpen ? 2f : 1f;
        _program.Set(_interior, 1f, (float)range.Width / viewport.Width, (float)range.Height / viewport.Height, frontCut);
        _program.Bind(_interiorSlot, range.Texture);
    }

    /// <summary>
    /// What a <see cref="RecordDraws"/> call has recorded so far, so a pass records only what differs from the previous one's: the raster and depth
    /// bias (the same for every pass of a call), the depth test, the pipeline (by the blend, the one key field that varies within a call) and the
    /// instance buffer, bound once at a base its later draws reach by their first instance (the frame's constants hand out consecutive slices of
    /// one buffer).
    /// </summary>
    struct Recorded
    {
        /// <summary>
        /// Whether a pass has been recorded: until then nothing is known to be set.
        /// </summary>
        public bool Started;
        /// <summary>
        /// The depth test last set.
        /// </summary>
        public bool DepthTest;
        /// <summary>
        /// The blend the bound pipeline was made for.
        /// </summary>
        public BlendState Blend;
        /// <summary>
        /// The pipeline bound.
        /// </summary>
        public GpuPipeline Pipeline;
        /// <summary>
        /// The buffer the instance rows are bound from.
        /// </summary>
        public GpuBuffer Instances;
        /// <summary>
        /// The offset in <see cref="Instances"/> the instance rows are bound at (instance 0).
        /// </summary>
        public ulong InstanceBase;
    }

    /// <summary>
    /// Records one pass of a draw: what changed of its raster and depth state, pipeline and instance buffer since the last pass, then the instanced
    /// draw.
    /// </summary>
    void RecordPass(IGpuCommandList cmd, in DrawState state, in PassTargets targets, in DrawItem d, int first, int count, ref Recorded recorded)
    {
        if (!recorded.Started)
        {
            cmd.SetRaster(state.Cull, state.Front);
            cmd.SetDepthBias(state.BiasEnable, state.BiasConstant, state.BiasSlope);
        }

        if (!recorded.Started || recorded.DepthTest != state.DepthTest) cmd.SetDepth(state.DepthTest, state.DepthWrite, state.Compare);
        if (!recorded.Started || recorded.Blend != state.Blend) recorded.Pipeline = _segment.Get(state, targets.Formats, _vertexSource);
        cmd.BindPipeline(recorded.Pipeline);
        uint firstInstance = InstanceIndex(cmd, d.Instances, ref recorded) + (uint)first;
        (recorded.Started, recorded.DepthTest, recorded.Blend) = (true, state.DepthTest, state.Blend);
        _program.Flush(cmd);
        cmd.Draw(4, (uint)count, 0, firstInstance);
    }

    /// <summary>
    /// The instance index of <paramref name="instances"/>' first row from the bound base. Binds the quad and the rows anew, at the rows' own offset,
    /// when they are not in the bound buffer a whole number of rows past its base.
    /// </summary>
    uint InstanceIndex(IGpuCommandList cmd, in Transient instances, ref Recorded recorded)
    {
        ulong offset = instances.Offset;
        bool reachable = recorded.Started && instances.Handle == recorded.Instances && offset >= recorded.InstanceBase
            && (offset - recorded.InstanceBase) % InstanceBytes == 0;
        if (reachable) return (uint)((offset - recorded.InstanceBase) / InstanceBytes);

        _bindings[0] = new GpuBufferBinding(_quad.Handle, 0);
        for (int a = 0; a < 4; a++) _bindings[1 + a] = new GpuBufferBinding(instances.Handle, offset + (ulong)(16 * a));
        cmd.BindVertexBuffers(0, _bindings);
        (recorded.Instances, recorded.InstanceBase) = (instances.Handle, offset);
        return 0;
    }

    /// <summary>
    /// Whether the sphere at <paramref name="centre"/> of <paramref name="radius"/> is not wholly outside any of <paramref name="planes"/>.
    /// </summary>
    static bool InFrustum(Vector4[] planes, Vector3 centre, float radius)
    {
        foreach (var p in planes)
            if (p.X * centre.X + p.Y * centre.Y + p.Z * centre.Z + p.W < -radius * new Vector3(p.X, p.Y, p.Z).Length()) return false;
        return true;
    }

    /// <summary>
    /// Drops particles lying behind the close projection's near plane (<c>min(0.5, nearPlane * 0.5)</c>), compacts the survivors in place, and
    /// partitions those under <paramref name="nearPlane"/> to the front (<paramref name="close"/>); returns the surviving count.
    /// </summary>
    internal static int FilterAndPartitionClose(Span<ParticleInstance> instances, int count, Vector3 forward, float nearPlane,
        bool pointBillboard, out int close)
    {
        float closeNear = Math.Min(0.5f, nearPlane * 0.5f);
        int kept = 0;

        for (int i = 0; i < count; i++)
        {
            ref readonly var p = ref instances[i];
            float depth = Vector3.Dot(p.Position, forward);
            float reach = pointBillboard ? 0f : 0.75f * MathF.Max(p.Width, p.Height);
            if (depth + reach < closeNear) continue;

            if (kept != i) instances[kept] = p;
            kept++;
        }

        close = PartitionByDepth(instances[..kept], forward, nearPlane);
        return kept;
    }

    /// <summary>
    /// Moves the particles whose depth along <paramref name="forward"/> (positions are camera-relative) is under <paramref name="nearPlane"/> to the
    /// front; returns how many there are.
    /// </summary>
    static int PartitionByDepth(Span<ParticleInstance> instances, Vector3 forward, float nearPlane)
    {
        int front = 0;
        for (int i = 0; i < instances.Length; i++)
        {
            if (Vector3.Dot(instances[i].Position, forward) >= nearPlane) continue;
            (instances[front], instances[i]) = (instances[i], instances[front]);
            front++;
        }
        return front;
    }

    /// <summary>
    /// The blend of a material's <paramref name="blend"/> mode.
    /// </summary>
    static BlendState BlendFor(ParticleBlend blend) => blend switch
    {
        ParticleBlend.Add => new BlendState(true, BlendingFactor.One, BlendingFactor.One),
        ParticleBlend.Modulate => new BlendState(true, BlendingFactor.DstColor, BlendingFactor.Zero),
        ParticleBlend.ColourBlend => new BlendState(true, BlendingFactor.SrcColor, BlendingFactor.OneMinusSrcColor),
        ParticleBlend.Opaque => BlendState.Off,
        _ => new BlendState(true, BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha),
    };

    /// <summary>
    /// The shader's billboard mode: 0 point (and any other), 1 oriented_common, 2 oriented_self (and oriented_shape), 3 perpendicular_common, 4
    /// perpendicular_self.
    /// </summary>
    static int ModeOf(string billboardType) => billboardType switch
    {
        "oriented_common" => 1,
        "oriented_self" or "oriented_shape" => 2,   // oriented_shape: Unknown, drawn as oriented_self
        "perpendicular_common" => 3,
        "perpendicular_self" => 4,
        RibbonBillboard => 5,
        _ => 0,
    };

    /// <summary>
    /// Ogre's billboard origins as the anchor point's offset from the quad's centre in quad units (y up).
    /// </summary>
    static Vector2 AnchorOf(string origin) => origin switch
    {
        "top_left" => new(-0.5f, 0.5f),
        "top_center" => new(0, 0.5f),
        "top_right" => new(0.5f, 0.5f),
        "center_left" => new(-0.5f, 0),
        "center_right" => new(0.5f, 0),
        "bottom_left" => new(-0.5f, -0.5f),
        "bottom_center" => new(0, -0.5f),
        "bottom_right" => new(0.5f, -0.5f),
        _ => Vector2.Zero,
    };

    #endregion

    #region Textures

    /// <summary>
    /// The decodes of the particle textures in flight (<see cref="BackgroundWork"/>): a file is read and decoded off the render thread; the upload is
    /// quick.
    /// </summary>
    readonly Dictionary<string, (Task<(RgbaImage Image, float PixelsNeeded)?> Task, long Started)> _decoding = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// A preloaded decode not drawn this long after it started is dropped (a decoded 2048² texture is 16 MB; a later first sight decodes it again).
    /// </summary>
    const long PreloadKeepMilliseconds = 30_000;

    /// <summary>
    /// Starts reading and decoding a texture on a worker, with the pixels it needs (<see cref="ParticleTextureDetail"/>); null on failure.
    /// </summary>
    Task<(RgbaImage Image, float PixelsNeeded)?> StartDecode(string name)
    {
        string? path = _findTexture(name);
        var task = BackgroundWork.Run<(RgbaImage, float)?>(() =>
        {
            if (path is null || !File.Exists(path)) return null;
            try
            {
                var image = TextureLoader.LoadFile(path, allMips: false).Levels[0];
                return (image, ParticleTextureDetail.PixelsNeeded(image));
            }
            catch (Exception e) when (e is IOException or InvalidDataException or NotSupportedException)
            {
                Console.WriteLine($"warning   particle texture {name}: {e.Message}");
                return null;
            }
        });
        _decoding[name] = (task, Environment.TickCount64);
        return task;
    }

    /// <summary>
    /// Drops the finished decodes nothing drew within <see cref="PreloadKeepMilliseconds"/> (effects preloaded but never shown).
    /// </summary>
    void DropStalePreloads()
    {
        long now = Environment.TickCount64;
        foreach (var (name, (task, started)) in _decoding)
            if (task.IsCompleted && now - started > PreloadKeepMilliseconds) _decoding.Remove(name);
    }

    /// <summary>
    /// Starts decoding the textures the groups' techniques will draw with (the ones not yet loaded), so they are there when the groups are shown.
    /// </summary>
    void PreloadTextures(IEnumerable<EffectGroup> groups)
    {
        foreach (var g in groups)
            foreach (var t in g.System.Techniques)
                if (Library.FindMaterial(t.Material)?.Texture is { } name
                    && !_textures.ContainsKey(name) && !_decoding.ContainsKey(name)) StartDecode(name);
    }

    /// <summary>
    /// The first frames of a view wait for the texture decodes they start (a screenshot has no frames to spare).
    /// </summary>
    const int FramesThatWaitForTextures = 3;

    /// <summary>
    /// The material's texture, or null while it is still being read and decoded on a worker (the technique is then left out of the frame: a first
    /// sight of a fire or of rain shows a frame or two late instead of stalling the render thread for the 3 to 5 ms of a PNG decode, Observed). The
    /// first frames wait for it, so a still picture has its particles.
    /// </summary>
    SampledImage? TextureFor(ParticleMaterial material)
    {
        if (material.Texture is not { } name) return _white;
        if (_textures.TryGetValue(name, out var cached)) return cached ?? _white;
        var task = _decoding.TryGetValue(name, out var pending) ? pending.Task : StartDecode(name);
        if (!task.IsCompleted)
        {
            if (_drawFrames > FramesThatWaitForTextures) return null;
            task.Wait();
        }
        _decoding.Remove(name);
        SampledImage? image = null;
        if (task.IsFaulted) Console.WriteLine($"warning   particle texture {name}: {task.Exception?.GetBaseException().Message}");
        else if (task.Result is { } decoded)
        {
            image = SampledImage.Rgba8(_gpu, decoded.Image, repeat: !material.Clamp, mipmaps: true, "particle " + name);
            _pixelsNeeded[name] = decoded.PixelsNeeded;
        }
        _textures[name] = image;
        return image ?? _white;
    }

    #endregion

    /// <summary>
    /// Waits for the simulation, then frees the groups, the simulator, the textures, the quad and the program.
    /// </summary>
    public void Dispose()
    {
        Sync();
        _groups.Dispose();
        _simulator.Dispose();
        foreach (var t in _textures.Values) t?.Dispose();
        _white.Dispose();
        _tracerTexture.Dispose();
        _ribbonTexture.Dispose();
        _quad.Dispose();
        _program.Dispose();
    }
}
