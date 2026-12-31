using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Content;
using Meitou.Data;
using Meitou.Data.Ogre;
using Meitou.Data.Textures;
using Meitou.Data.World;

using Meitou.Game.Rendering.Foliage;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Gpu.Shaders;
using Meitou.Game.Rendering.Sky;
using Meitou.Game.Rendering.Terrain;

namespace Meitou.Game.Rendering.Water;

/// <summary>
/// The <c>contactfoam</c> switch (docs/render-water.md "Contact foam"): off, none of its code runs or is in the water's program.
/// </summary>
public static class WaterContact
{
    /// <summary>
    /// Whether the contact foam and the interactive waves are on.
    /// </summary>
    public static bool Enabled { get; set; }
}

/// <summary>
/// Toggleable physical water features (docs/render-water.md): each switch is live without restarting and packs into
/// <c>WaterConstants.DepthPlanes.w</c> (bits 0..4), while <see cref="Underwater"/> enables the below-surface pass when the eye dips under
/// <see cref="WorldWater.Height"/>.
/// </summary>
public static class WaterFeatures
{
    /// <summary>
    /// Cast sun and cloud shadows onto the water surface (glint, caustics and sunlit volume scattering).
    /// </summary>
    public static bool SurfaceShadows { get; set; }

    /// <summary>
    /// Physical volume absorption and single scattering (flat-normal in-scatter, downward sun attenuation, Snell path), GGX sun glint with
    /// normal-variance antialiasing, and smooth shoreline wet-sheen fade.
    /// </summary>
    public static bool PhysicalShading { get; set; } = true;

    /// <summary>
    /// Include volumetric clouds and weather fog in the reflected sky fallback (<c>atmoSkySeen</c>) with horizon clamping.
    /// </summary>
    public static bool CloudReflections { get; set; } = true;

    /// <summary>
    /// Compute shallow-water caustics optically from the wave slopes' Hessian instead of scrolling cellular textures.
    /// </summary>
    public static bool OpticalCaustics { get; set; } = true;

    /// <summary>
    /// Draw biome floating algae and scum (<c>flowmap.b</c>, <c>texture scum</c> and <c>texture scum normal</c>), lit and shadowed.
    /// </summary>
    public static bool Scum { get; set; } = true;

    /// <summary>
    /// Shade the view when the camera moves below <see cref="WorldWater.Height"/>: Snell's window, total internal reflection, underwater caustics
    /// and forward-scattering light shafts.
    /// </summary>
    public static bool Underwater { get; set; } = true;

    /// <summary>
    /// Bitmask of the surface switches for <c>water.depthPlanes.w</c>.
    /// </summary>
    internal static int SurfaceBits() => (SurfaceShadows ? 1 : 0) | (PhysicalShading ? 2 : 0) | (CloudReflections ? 4 : 0)
        | (OpticalCaustics ? 8 : 0) | (Scum ? 16 : 0);
}

/// <summary>
/// Water as the game places it (docs/formats/terrain.md, "Water"): one surface at <see cref="WorldWater.Height"/>
/// over the whole world, hidden wherever the terrain is higher. Shading follows the facts of Kenshi's water material:
/// colour from <c>watercolourmap.png</c>, flow from <c>flowmap.png</c>, three phase-shifted scrolling samples of the
/// normal map, the biomes' water parameters, alpha from the water depth near the camera and opaque beyond 4000
/// units. With a <see cref="ReflectionPass"/> the water reflects the mirrored scene, else the sky colour. Not reproduced: scum, turbulence,
/// rain ripples and per-biome normal maps (all use <c>water.png</c>).
/// </summary>
public sealed unsafe class WaterRenderer : IDisposable
{
    #region Shaders

    /// <summary>
    /// Set 2: the water's own values and the bindless indices of its maps (the native frame is set 0 and the table set 1).
    /// </summary>
    const int ConstantsSet = 2;

    /// <summary>
    /// The block <see cref="WaterConstants"/> mirrors. It is already placed, so <see cref="NativeShaders.Port"/> leaves it alone.
    /// </summary>
    internal const string ConstantsBlock = """
        layout(std140, set = 2, binding = 0) uniform WaterConstants
        {
            vec4 params;          // water height, half world, grid step, animation time
            vec4 centreExtent;    // eye xz, plane extent, lean
            vec4 seaA;
            vec4 seaB;
            vec4 seaColour;
            vec4 sunDir;
            vec4 sunColour;
            vec4 glintDir;
            vec4 glintColour;
            vec4 ocean;
            vec4 shoreRect;
            vec4 shore;
            vec4 waveFade;
            vec4 clarity;         // absorption scale, far clarity, see-through distance, 1 when render targets have row 0 at the top (Metal)
            vec4 screenReflect;   // 1 / target xy, reflect, refract
            mat4 reflectionViewProjection;
            vec4 skySun;
            vec4 skyZenith;
            vec4 skyHorizon;
            vec4 skySunColour;    // rgb, twilight
            vec4 coarseRect;
            vec4 fineRect;
            vec4 coarseCellsFineBand; // coarse cells xy, fine band, has fine
            vec4 fineCells;
            vec4 depthPlanes;     // the scene's near and far planes, 1 with a scene depth copy (CaptureScene); w feature bitmask (WaterFeatures)
            uint colourMap;
            uint flowMap;
            uint foamMap;
            uint normalMap;
            uint rainMap;
            uint paramsA;
            uint paramsB;
            uint reflectionMap;
            uint refractionMap;
            uint oceanMap;
            uint shoreMap;
            uint riverMap;
            uint heightCoarse;
            uint heightFine;
            uint sceneDepthMap;
            uint rippleMap;       // the contactfoam switch's waves (WaterRipples)
            vec4 rippleWindow;
            vec4 rippleShape;
            uint oceanSurface;    // WindWaveMaps' surface (the stand-in on the old ocean)
            uint wakeMap;         // the foam a mod's bodies laid (WakeField)
            uint scumMap;
            uint scumNormal;
            vec4 wakeWindow;
            vec4 wakeShape;
            vec4 swellHeights;    // the long waves' and the chop's significant heights (units)
            mat4 inverseViewProjection;
            uint scumIndex;
            uint padScum1;
            uint padScum2;
            uint padScum3;
        } water;

        """;

    /// <summary>
    /// The C# side of <see cref="ConstantsBlock"/> (std140).
    /// </summary>
    [StructLayout(LayoutKind.Explicit, Size = 688)]
    internal struct WaterConstants
    {
        /// <summary>
        /// The water height, the half world, the grid step and the animation time.
        /// </summary>
        [FieldOffset(0)] public Vector4 Params;
        /// <summary>
        /// The eye's x, z, the plane's extent and the lean switch.
        /// </summary>
        [FieldOffset(16)] public Vector4 CentreExtent;
        /// <summary>
        /// The open sea's first parameters (as the parameters A map: scale X, scale Y, invStrength, invOpacity).
        /// </summary>
        [FieldOffset(32)] public Vector4 SeaA;
        /// <summary>
        /// The open sea's second parameters (as the parameters B map: gloss, glow, distortion).
        /// </summary>
        [FieldOffset(48)] public Vector4 SeaB;
        /// <summary>
        /// The open sea's colour, and the water's far distance in w (<c>uWaterFar</c>: the plane's extent over 1.5).
        /// </summary>
        [FieldOffset(64)] public Vector4 SeaColour;
        /// <summary>
        /// The sun's direction.
        /// </summary>
        [FieldOffset(80)] public Vector4 SunDir;
        /// <summary>
        /// The sun's colour.
        /// </summary>
        [FieldOffset(96)] public Vector4 SunColour;
        /// <summary>
        /// The specular glint's light direction (the sun's, or by night the planet's; <see cref="WorldLighting.Glint"/>), and
        /// <see cref="SeaCalm"/> in w.
        /// </summary>
        [FieldOffset(112)] public Vector4 GlintDir;
        /// <summary>
        /// The glint's colour (faded by the clouds' shade on the Meitou water), and the daytime sun share (1 by day, 0 under planetshine at night)
        /// in w.
        /// </summary>
        [FieldOffset(128)] public Vector4 GlintColour;
        /// <summary>
        /// The open waves' tiles and texels per side (0: not ready): <see cref="WindWaveMaps.Uniform"/>.
        /// </summary>
        [FieldOffset(144)] public Vector4 Ocean;
        /// <summary>
        /// The shore field's world rectangle (0: none yet).
        /// </summary>
        [FieldOffset(160)] public Vector4 ShoreRect;
        /// <summary>
        /// The breaking waves' phase and sizes (<see cref="WaveSet.Shore"/>).
        /// </summary>
        [FieldOffset(176)] public Vector4 Shore;
        /// <summary>
        /// Where the open-water waves and the shore waves fade (start, end each).
        /// </summary>
        [FieldOffset(192)] public Vector4 WaveFade;
        /// <summary>
        /// The clarity: the inverse clarity, the far clarity and the clear distance; w is 1 when the render targets have row 0 at the top (Metal), so the
        /// reflection's lookup flips its V (the mirrored view's clip y runs bottom-up in Vulkan's targets, top-down in Metal's).
        /// </summary>
        [FieldOffset(208)] public Vector4 Clarity;
        /// <summary>
        /// One over the target's size, and whether the reflection and the refraction are read this frame.
        /// </summary>
        [FieldOffset(224)] public Vector4 ScreenReflect;
        /// <summary>
        /// The reflection's view-projection (identity without one).
        /// </summary>
        [FieldOffset(240)] public Matrix4x4 ReflectionViewProjection;
        /// <summary>
        /// The simple sky's sun direction.
        /// </summary>
        [FieldOffset(304)] public Vector4 SkySun;
        /// <summary>
        /// The simple sky's zenith colour.
        /// </summary>
        [FieldOffset(320)] public Vector4 SkyZenith;
        /// <summary>
        /// The simple sky's horizon colour.
        /// </summary>
        [FieldOffset(336)] public Vector4 SkyHorizon;
        /// <summary>
        /// The simple sky's sun colour and twilight.
        /// </summary>
        [FieldOffset(352)] public Vector4 SkySunColour;
        /// <summary>
        /// The coarse heightmap's world rectangle (<see cref="TerrainShaders.HeightFunctions"/>).
        /// </summary>
        [FieldOffset(368)] public Vector4 CoarseRect;
        /// <summary>
        /// The fine heightmap's world rectangle.
        /// </summary>
        [FieldOffset(384)] public Vector4 FineRect;
        /// <summary>
        /// The coarse heightmap's cells, the fine band, and whether there is a fine heightmap.
        /// </summary>
        [FieldOffset(400)] public Vector4 CoarseCellsFineBand;
        /// <summary>
        /// The fine heightmap's cells.
        /// </summary>
        [FieldOffset(416)] public Vector4 FineCells;
        /// <summary>
        /// The scene's near and far planes, and 1 with a scene depth copy this frame (<see cref="CaptureScene"/>).
        /// </summary>
        [FieldOffset(432)] public Vector4 DepthPlanes;
        /// <summary>
        /// The colour map's bindless index (<c>watercolourmap.png</c>).
        /// </summary>
        [FieldOffset(448)] public uint ColourMap;
        /// <summary>
        /// The flow map's bindless index (<c>flowmap.png</c>).
        /// </summary>
        [FieldOffset(452)] public uint FlowMap;
        /// <summary>
        /// The foam lace's bindless index (Meitou).
        /// </summary>
        [FieldOffset(456)] public uint FoamMap;
        /// <summary>
        /// The normal map's bindless index (<c>water.png</c>).
        /// </summary>
        [FieldOffset(460)] public uint NormalMap;
        /// <summary>
        /// The rain ripples' bindless index (<c>rain-ripples.png</c>).
        /// </summary>
        [FieldOffset(464)] public uint RainMap;
        /// <summary>
        /// The baked parameters A map's bindless index.
        /// </summary>
        [FieldOffset(468)] public uint ParamsA;
        /// <summary>
        /// The baked parameters B map's bindless index.
        /// </summary>
        [FieldOffset(472)] public uint ParamsB;
        /// <summary>
        /// The reflection's bindless index (the stand-in without one).
        /// </summary>
        [FieldOffset(476)] public uint ReflectionMap;
        /// <summary>
        /// The refraction's bindless index (the stand-in without one).
        /// </summary>
        [FieldOffset(480)] public uint RefractionMap;
        /// <summary>
        /// The ocean's wave maps (a 2D array), bindless index: <see cref="WindWaveMaps.Displacement"/>, or the old ocean's maps.
        /// </summary>
        [FieldOffset(484)] public uint OceanMap;
        /// <summary>
        /// The shore field's bindless index.
        /// </summary>
        [FieldOffset(488)] public uint ShoreMap;
        /// <summary>
        /// The river flow map's bindless index (<see cref="RiverFlowBake"/>).
        /// </summary>
        [FieldOffset(492)] public uint RiverMap;
        /// <summary>
        /// The coarse heightmap's bindless index.
        /// </summary>
        [FieldOffset(496)] public uint HeightCoarse;
        /// <summary>
        /// The fine heightmap's bindless index.
        /// </summary>
        [FieldOffset(500)] public uint HeightFine;
        /// <summary>
        /// The scene depth copy's bindless index (the stand-in without one).
        /// </summary>
        [FieldOffset(504)] public uint SceneDepthMap;
        /// <summary>
        /// The contact ripples' surface's bindless index (the stand-in without them).
        /// </summary>
        [FieldOffset(508)] public uint RippleMap;
        /// <summary>
        /// The ripples' window: its centre and size in the world.
        /// </summary>
        [FieldOffset(512)] public Vector4 RippleWindow;
        /// <summary>
        /// The ripples' half side, one over their side in world units, their texel, and 1 while they are drawn.
        /// </summary>
        [FieldOffset(528)] public Vector4 RippleShape;
        /// <summary>
        /// The wind waves' surface array's bindless index (<see cref="WindWaveMaps.Surface"/>; the stand-in without it).
        /// </summary>
        [FieldOffset(544)] public uint OceanSurface;
        /// <summary>
        /// The laid foam's bindless index (<see cref="WakeField.Surface"/>; the stand-in without it).
        /// </summary>
        [FieldOffset(548)] public uint WakeMap;
        /// <summary>
        /// The biome floating scum diffuse texture array's bindless index.
        /// </summary>
        [FieldOffset(552)] public uint ScumMap;
        /// <summary>
        /// The biome floating scum normal/mask texture array's bindless index.
        /// </summary>
        [FieldOffset(556)] public uint ScumNormal;
        /// <summary>
        /// The laid foam's window: its centre in the world and that centre's place in the image.
        /// </summary>
        [FieldOffset(560)] public Vector4 WakeWindow;
        /// <summary>
        /// The laid foam's half side, one over its side in world units, its texel, and what its values are multiplied by now (0: none to draw).
        /// </summary>
        [FieldOffset(576)] public Vector4 WakeShape;
        /// <summary>
        /// The long waves' and the chop's significant heights (<see cref="WindWaveMaps.BandHeights"/>).
        /// </summary>
        [FieldOffset(592)] public Vector4 SwellHeights;
        /// <summary>
        /// Inverse eye-relative view-projection for reconstructing underwater rays from the scene depth copy.
        /// </summary>
        [FieldOffset(608)] public Matrix4x4 InverseViewProjection;
        /// <summary>
        /// The per-biome scum layer index and weight map's bindless index.
        /// </summary>
        [FieldOffset(672)] public uint ScumIndex;
        /// <summary>
        /// Padding to 688 bytes (16-byte std140 stride).
        /// </summary>
        [FieldOffset(676)] public uint PadScum1;
        /// <summary>
        /// Padding to 688 bytes (16-byte std140 stride).
        /// </summary>
        [FieldOffset(680)] public uint PadScum2;
        /// <summary>
        /// Padding to 688 bytes (16-byte std140 stride).
        /// </summary>
        [FieldOffset(684)] public uint PadScum3;
    }

    /// <summary>
    /// The game's water vertex stage: a quad at the water height that follows the eye, half its side past the far plane.
    /// </summary>
    const string Vertex = """
        #version 330 core
        layout(location = 0) in vec2 aXZ;
        uniform mat4 uViewProjection;
        uniform float uWaterHeight;
        uniform vec2 uCentre;          // the plane follows the eye, so the sea has no edge
        uniform float uExtent;         // half its side, past the far plane
        out vec3 vWorld;
        void main()
        {
            vWorld = vec3(uCentre.x + aXZ.x * uExtent, uWaterHeight, uCentre.y + aXZ.y * uExtent);
            gl_Position = uViewProjection * vec4(vWorld, 1.0);
        }
        """;

    /// <summary>
    /// The water's thickness along the view ray (docs/render-water.md "Edges"). The game's water reads its G-buffer's distance at the pixel and
    /// takes its own off (forward/water.hlsl); here the scene's depth, copied before the water (<see cref="CaptureScene"/>), whatever stands in
    /// the water included. -1 without a copy (Metal, or a view whose water is opaque).
    /// </summary>
    const string ThicknessFunctions = DepthConvention.Glsl + """

        uniform sampler2D uSceneDepth;   // the scene's depth before the water (CaptureScene), read where uDepthPlanes.z is 1
        uniform vec4 uDepthPlanes;       // the scene's near and far planes, 1 with a depth copy; w unused

        // From this fragment (dist from the eye) to the surface behind it along the view ray, or -1 without a depth copy.
        float sceneThickness(float dist)
        {
            if (uDepthPlanes.z < 0.5) return -1.0;
            float behind = depthViewZ(texelFetch(uSceneDepth, ivec2(gl_FragCoord.xy), 0).r, uDepthPlanes.xy);
            return max(dist * (behind / depthViewZ(gl_FragCoord.z, uDepthPlanes.xy) - 1.0), 0.0);
        }

        // The error of sceneThickness from the two stored depths' precision (one float step each, depthStep): the edge fades over at
        // least this, so distant shores do not shimmer.
        float thicknessError(float dist)
        {
            return 2.0 * depthStep(dist, uDepthPlanes.xy);
        }
        """;

    /// <summary>
    /// The game's water fragment stage: the biomes' colour and parameters blended per pixel, flow, rain ripples, the reflection, the sun's glint and
    /// the haze.
    /// </summary>
    static readonly string Fragment = "#version 330 core\n" + TerrainShaders.HeightFunctions + SkyRenderer.SkyFunctions + ThicknessFunctions + """

        in vec3 vWorld;
        out vec4 fragColour;
        uniform vec3 uEye;
        uniform float uWaterFar;
        uniform float uWaterHeight;
        uniform float uHalfWorld;
        uniform float uTime;
        uniform vec3 uSunDir;
        uniform vec3 uSunColour;
        uniform vec3 uGlintDir;         // the specular glint's light: the sun's direction and colour, or by night the planet's own radiance (WorldLighting.Glint)
        uniform vec3 uGlintColour;
        uniform float uGlintSun;        // 1 by day (point-source sun), 0 at night under planetshine (extended ~18-degree planet disc)
        uniform vec3 uFogColour;
        uniform float uFogDistance;
        uniform sampler2D uColourMap;   // watercolourmap.png: the biomes' water colour, whole world
        uniform sampler2D uFlowMap;     // flowmap.png: RG flow direction, B scum amount
        uniform sampler2D uNormalMap;   // water.png
        uniform sampler2D uRainMap;     // rain-ripples.png: R the ring's size, G B its normal, A the drop's phase
        uniform sampler2D uParamsA;     // per pixel, blended over biomes: scale X, scale Y (repeats per unit), invStrength, invOpacity
        uniform sampler2D uParamsB;     // gloss, glow, distortion, -
        uniform vec4 uSeaA;             // the open sea past the world's edge: parameters as in the two maps above, and colour
        uniform vec4 uSeaB;
        uniform vec3 uSeaColour;
        uniform sampler2D uReflection;  // the scene mirrored about the water (ReflectionPass), looked up with uReflectionViewProjection
        uniform mat4 uReflectionViewProjection;
        uniform float uReflect;         // 1 with a reflection this frame, else the sky colour is reflected
        uniform float uReflectFlip;     // 1 when the reflection's row 0 is at the top (Metal), else 0

        vec3 sampleNormal(vec2 coord, vec2 direction, float speed, float time)
        {
            float t = fract(time);
            vec3 n = texture(uNormalMap, coord + direction * speed * t).rgb * 2.0 - 1.0;
            return n.xzy * (1.0 - abs(t * 2.0 - 1.0));
        }

        // forward/water.hlsl rainRipple: a ring per texel, its phase scrolling with the time, the normal's xz scaled by the ring's profile.
        vec3 rainRipple(vec2 coord, float time, float weight)
        {
            vec4 ripple = texture(uRainMap, coord);
            float dropTime = fract(ripple.a + time * 0.5);
            float dropFrac = dropTime - 1.0 + ripple.r * 0.5 + 0.5;
            float s = -sin(clamp(dropFrac * 16.0, 0.0, 2.0) * 3.14159);
            vec3 rainNormal = ripple.grb;
            rainNormal.xz *= s;
            return rainNormal * weight * ripple.r;
        }

        void main()
        {
            vec2 map = (vWorld.xz + uHalfWorld) / (2.0 * uHalfWorld);
            vec4 pa = texture(uParamsA, map);
            vec4 pb = texture(uParamsB, map);
            vec3 waterColour = texture(uColourMap, map).rgb;
            // Past the world's edge the data's last pixels would stretch outwards: fade to the open sea instead.
            vec2 beyond = abs(vWorld.xz) - uHalfWorld;
            float outside = max(max(beyond.x, beyond.y), 0.0);
            // The data is shallow-coast colours right up to its edge: fade into the open sea across the edge, from inside it, so there is no straight seam.
            float sea = smoothstep(-30000.0, 12000.0, max(beyond.x, beyond.y));
            pa = mix(pa, uSeaA, sea);
            pb = mix(pb, uSeaB, sea);
            waterColour = mix(waterColour, uSeaColour, sea);
            vec3 toEye = uEye - vWorld;
            float dist = length(toEye);
            vec3 toEyeDir = toEye / dist;

            // Flow: direction from the flow map, speed from the texture scale and the biome's distortion.
            vec2 tex = vWorld.xz * pa.xy;
            vec2 direction = (texture(uFlowMap, map).rg * 2.0 - 1.0) * (pa.xy * 5000.0);
            float speed = length(direction);
            direction /= max(speed, 1e-5);
            float distortion = max(pb.z, 1.0);
            speed /= distortion;
            float time = uTime * distortion;
            vec3 n = vec3(0.0, 1.0, 0.0);
            n += sampleNormal(tex, direction, speed, time);
            n += sampleNormal(tex + vec2(0.1, 0.3), direction, speed, time + 0.33);
            n += sampleNormal(tex + vec2(0.4, 0.7), direction, speed, time + 0.66);
            n.y *= pa.z;
            // Rain ripples (docs/formats/weather.md): three layers weighted by rainAmount, faded out at grazing view and with distance.
            float rain = uWeatherWet.y * clamp(toEyeDir.y * 2.0 - dist * 0.0001, 0.0, 1.0);
            if (rain > 0.0)
            {
                vec2 rainCoord = vWorld.xz * 0.01;
                n += rainRipple(rainCoord * 6.0, time * 1.5, rain * 2.0);
                n += rainRipple(rainCoord.yx * 6.0, time * 1.5 + 0.5, rain * 2.0);
                n += rainRipple(rainCoord * 2.0, time + 0.3, rain * 0.8);
            }
            n = normalize(n);

            // Lighting: sun specular, sky reflection, a little diffuse for the water colour.
            float gloss = clamp(pb.x, 0.0, 1.0);
            vec3 l = normalize(uSunDir);
            vec3 glintL = normalize(uGlintDir);
            vec3 h = normalize(glintL + toEyeDir);
            // The ripples are finer than a pixel far away, so the glint widens and dims with distance instead of staying a hot point.
            float power = max(exp2(gloss * 11.0 + 1.0) / (1.0 + dist / 6000.0), 12.0);
            float spec = pow(max(dot(n, h), 0.0), power) * (power + 8.0) / 25.0 * gloss;
            // Above the game's camera heights (uAtmoAltitude.z, a viewer choice) every water pixel is far away and its widened glint covers
            // a large patch of sea: weigh it by the Fresnel term the game's own sun specular has (F0 0.04), so it stays a soft sheen.
            float lh = clamp(dot(glintL, h), 0.0, 1.0);
            spec *= mix(1.0, 0.04 + 0.96 * exp2((-5.55473 * lh - 6.98316) * lh), uAtmoAltitude.z);
            float cosv = max(dot(toEyeDir, n), 0.0);
            float schlick = 0.02 + 0.98 * pow(1.0 - cosv, 5.0);
            vec3 reflected = skyColour(reflect(-toEyeDir, n), false);
            if (uReflect > 0.5)
            {
                // As the game's water: the normal pushes the lookup sideways by 60 / depth, less the further away.
                vec4 rc = uReflectionViewProjection * vec4(vWorld, 1.0);
                vec2 offset = n.xz * (60.0 / rc.w);
                offset *= min(1.0, 0.04 / max(length(offset), 1e-5));
                vec2 uv = rc.xy / rc.w * 0.5 + 0.5 + offset;
                uv.y = mix(uv.y, 1.0 - uv.y, uReflectFlip);
                // Past the picture's border there is nothing to reflect: fade to the sky colour.
                vec2 inside = smoothstep(vec2(0.0), vec2(0.04), uv) * smoothstep(vec2(0.0), vec2(0.04), 1.0 - uv);
                reflected = mix(reflected, min(texture(uReflection, uv).rgb, vec3(3.0)), inside.x * inside.y);
            }
            vec3 diffuse = waterColour * (max(dot(n, l), 0.0) * uSunColour * 0.6 + uSkyZenith * 0.5 + 0.03);
            vec3 colour = mix(diffuse, reflected, schlick * gloss) + min(spec, 4.0) * uGlintColour * 0.25 + pb.y * waterColour;

            // Alpha as the game's water: see-through near the camera where shallow, opaque beyond 4000 units. Its depth is the game's, the
            // distance through the water to what is behind it; without a depth copy, the slant path down to the terrain's height.
            float depth = sceneThickness(dist);
            float edgeWidth = depth >= 0.0 ? max(2.0, thicknessError(dist)) : 2.0;   // the game's 2 units, wider where the copy's precision is coarser
            if (depth < 0.0) depth = max(0.0, uWaterHeight - terrainHeight(vWorld.xz)) / max(toEyeDir.y, 0.05);
            if (outside > 0.0) depth = 1e4;   // past the edge of the world there is only open sea
            float fresnel = 1.0 - pow(1.0 - cosv, 2.0);
            float a = clamp(1.0 - (dist - 4000.0) / 1000.0, 0.0, 1.0);
            a *= mix(1.0, clamp(depth * pa.w, 0.0, 1.0), fresnel);
            a *= clamp(depth / edgeWidth, 0.0, 1.0);
            a = mix(1.0, a, clamp((4000.0 - dist) / 400.0, 0.0, 1.0));

            fragColour = vec4(atmoApply(colour, uEye, vWorld), a * atmoWaterWeight(dist, uWaterFar));
        }
        """;

    /// <summary>
    /// The Meitou water's motion, shared by both stages (docs/render-water.md): the open waves (<see cref="WindWaveMaps"/>: four
    /// cascades of displacement and of gradients, foam and fold on the game clock) and the shore's breakers. A breaker's phase runs along the signed distance to the
    /// waterline from the <see cref="ShoreField"/>, so its crests follow the shore as real waves turn to do; the field's exposure keeps surf
    /// off ponds and sheltered bays.
    /// </summary>
    const string MeitouMotion = """

        uniform float uWaterHeight;
        uniform float uHalfWorld;
        uniform sampler2DArray uOceanMaps;     // WindWaveMaps' displacement: per cascade x, z lateral and the height (metres; its x, y are the world's x, z)
        uniform sampler2DArray uOceanSurface;  // WindWaveMaps' surface: per cascade the height's gradient along x, z (the slopes negated), foam energy, fold J
        uniform vec4 uOcean;                   // x the largest cascade's tile (units), y one tile over the next, z the whitecaps threshold, w texels per side (0: none yet)
        uniform sampler2D uShoreField;      // ShoreField: R the signed distance to the waterline (positive over water), G the exposure
        uniform vec4 uShoreRect;            // the field's x0, z0, x1, z1 (x1 <= x0: none yet)
        uniform vec4 uShore;                // x the breakers' wave count (cycles since the start, wrapping at 4096), y run-up height, z breaker wavelength, w breaker height
        uniform float uSeaCalm;             // how much of the sea shown stands at the coast (WaterRenderer.SeaCalm, at most 1)
        uniform vec4 uSwellHeights;         // x the long waves' significant height (units), y the chop's
        uniform vec4 uWaveFade;             // eye distances over which the open waves' heights (x to y) and the shore's breakers and foam (z to w) fade out
        uniform float uLean;                // skip work with zero contribution
        uniform sampler2D uRiverMap;        // RiverFlowBake: RG the flow direction (x, z), B the half-width over 8 texels, A the river weight; world bounds

        // The ocean's displacement at p, each cascade read at the mip whose texels are as far apart as the vertices sampling it (finer
        // waves would alias into the grid's facets; the fragment's normals carry them instead).
        // Where p is in a cascade of the given tile (units): its texels' centres lie on whole multiples of the texel (WaveWorks' UV offset).
        vec2 oceanUv(vec2 p, float tile) { return p / tile + 0.5 / uOcean.w; }

        // The displacement of the cascades from `from` up to `to` in units, the world's axes (x, height, z).
        vec3 oceanBand(vec2 p, float spacing, int from, int to)
        {
            vec3 d = vec3(0.0);
            if (uOcean.w <= 0.0) return d;
            float tile = uOcean.x;
            for (int c = 0; c < to; c++)
            {
                if (c >= from) d += textureLod(uOceanMaps, vec3(oceanUv(p, tile), float(c)), max(log2(spacing * uOcean.w / tile) + 0.5, 0.0)).xzy;
                tile /= uOcean.y;
            }
            return d * 10.0;
        }

        // river: how much p is in a river (0 none, 1 a river's channel), flow: its unit direction (x, z), speed: how fast it runs (units a second).
        // wave: the number of the breaker whose crest is in p's cycle (at g 0.5; it changes in the trough at g 0/1), wrapping at 4096.
        // sizeLift: the size the swash's raise goes by (shoreAt). len: the local wavelength of the shore waves (units); prop: the way they run (unit, towards the shore); swell: what is left of them here (0 to 1).
        struct Shore { float depth; float dist; float g; float wave; vec2 dir; float open; float size; float breakAt; float river; vec2 flow; float speed; float sizeWet; float brk; float len; vec2 prop; float swell; float sizeLift; };

        // Waves arrive in pieces, not as one line round the coast. Each wave has a number (the wave count at its place, which it keeps as it
        // travels in), and slow, coarse noise on the shore point it is heading for (constant across the wave, varying along the shore, drifting
        // with the clock) decides its height, whether it breaks at all, and (as a phase offset) where along its crest it breaks first.
        float wHash(vec2 p) { vec3 p3 = fract(vec3(p.xyx) * 0.1031); p3 += dot(p3, p3.yzx + 33.33); return fract((p3.x + p3.y) * p3.z); }
        float wNoise(vec2 p)
        {
            vec2 i = floor(p), f = fract(p);
            f = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);
            return mix(mix(wHash(i), wHash(i + vec2(1.0, 0.0)), f.x), mix(wHash(i + vec2(0.0, 1.0)), wHash(i + vec2(1.0, 1.0)), f.x), f.y);
        }

        // Wave number k at the shore point q: size, its height factor (0.2 to 1.7: they come in sets of about seven, the sets reaching
        // different stretches of the shore at different times), and brk, 0 where it rolls in without breaking and 1 where it breaks (a gap
        // is a few hundred units long, the more so for small waves). The numbers wrap at 4096 with the clock, so every term is periodic in it.
        void waveAt(float k, vec2 q, out float size, out float brk)
        {
            float id = mod(k, 4096.0);
            vec2 o = vec2(wHash(vec2(id, 3.7)), wHash(vec2(id, 9.1))) * 173.0;
            float arg = id * (606.0 * 6.2831853 / 4096.0) + 1.1 * sin(id * (261.0 * 6.2831853 / 4096.0) + 0.7) + 3.0 * (wNoise(q / 1500.0 + 3.3) - 0.5);
            float group = smoothstep(0.2, 0.85, 0.5 + 0.5 * sin(arg));
            float n = (wNoise(q / 620.0 + o) - 0.5) * 1.6 + 0.71 + 0.3 * (group - 0.5);
            brk = smoothstep(0.2, 0.6, n);
            size = mix(0.55, 1.6, group) * (0.8 + 0.4 * wNoise(q / 800.0 + o + 40.0)) * mix(0.7, 1.0, brk);
            // A crest is not one line round the shore: along it, it swells and dies out over a hundred or two units, each wave in its own
            // places. Where it breaks the water's depth holds every wave to the same height, so only a crest that dies out breaks the wall.
            size *= smoothstep(0.15, 0.6, wNoise(q / 170.0 + o * 1.7 + 70.0));
        }

        // The shore field through a cubic B-spline (four bilinear lookups): read bilinearly, the lines of equal distance to the waterline were straight
        // across each 10-unit texel and turned at its sides, so the wave fronts, the swash's line and the wet sand's ran in steps along a curved shore.
        vec4 shoreField(vec2 uv)
        {
            vec2 size = vec2(textureSize(uShoreField, 0));
            if (size.x < 4.0) return textureLod(uShoreField, uv, 0.0);   // the one-texel stand-in of a field with no waterline
            vec2 st = uv * size - 0.5, i = floor(st), f = st - i;
            vec2 w0 = (1.0 - f) * (1.0 - f) * (1.0 - f) / 6.0, w1 = (4.0 - 6.0 * f * f + 3.0 * f * f * f) / 6.0;
            vec2 w3 = f * f * f / 6.0, w2 = 1.0 - w0 - w1 - w3;
            vec2 g0 = w0 + w1, g1 = w2 + w3;
            vec2 p0 = (i - 0.5 + w1 / g0) / size, p1 = (i + 1.5 + w3 / g1) / size;
            return g0.x * (g0.y * textureLod(uShoreField, vec2(p0.x, p0.y), 0.0) + g1.y * textureLod(uShoreField, vec2(p0.x, p1.y), 0.0))
                 + g1.x * (g0.y * textureLod(uShoreField, vec2(p1.x, p0.y), 0.0) + g1.y * textureLod(uShoreField, vec2(p1.x, p1.y), 0.0));
        }

        // The swell's wave count at time tau (seconds; docs/render-water.md "Shore waves"): a wave every uShore.z seconds on average, in sets of seven over which the period
        // swings 20% either way, so the crests never come evenly spaced. period: the period at tau.
        float waveCount(float tau, out float period)
        {
            float n = floor(tau / uShore.z), r = tau - n * uShore.z;
            float a = 6.2831853 * (mod(n, 7.0) + r / uShore.z) / 7.0;
            period = uShore.z / (1.0 + 0.2 * cos(a));
            return n + r / uShore.z + 0.2 * 7.0 / 6.2831853 * sin(a);
        }

        // depth: still water over the ground (negative on land); dist: the distance to the waterline (negative inland); g: the breaker phase
        // in [0, 1), the crest at 0.5 with its steep front towards the shore; dir: the unit direction towards the shore; open: how exposed the
        // shore is (0 a pond or a sheltered bay, 1 open water): only exposed shores get surf. size: this breaker's height factor (they come in
        // sets, 0.6 to 1.4, varying smoothly from one to the next); breakAt: the distance from the waterline where it breaks.
        // One-tap bilinear sample of uShoreField (used for offshore reads and wide finite-difference gradients where bicubic is unnecessary).
        vec4 shoreFieldLinear(vec2 uv) { return textureLod(uShoreField, uv, 0.0); }

        Shore shoreAt(vec2 p)
        {
            Shore r;
            float travel = 0.0;   // the swell's arrival time here (seconds)
            r.depth = uWaterHeight - terrainHeight(p);
            r.dist = 1.0e6; r.dir = vec2(0.0); r.open = 0.0; r.flow = vec2(0.0); r.speed = 0.0; r.prop = vec2(1.0, 0.0); r.swell = 0.0;
            // Rivers (the baked map, 144 units a texel): the weight, the coarse direction downstream and the width.
            vec4 rv = textureLod(uRiverMap, (p + uHalfWorld) / (2.0 * uHalfWorld), 0.0);
            vec2 coarse = rv.rg * 2.0 - 1.0;
            // Between texels whose directions differ the filtered vector shortens: the river fades there instead of snapping round.
            r.river = rv.a * smoothstep(0.2, 0.6, length(coarse));
            coarse = length(coarse) > 0.05 ? normalize(coarse) : vec2(1.0, 0.0);
            r.flow = coarse;
            vec2 extent = uShoreRect.zw - uShoreRect.xy;
            // Open water further from any shore than the waves' scale looks (seaScales: 1500 units) and outside every river: one plain lookup
            // gives the distance, the exposure and the swell, and the rest (the cubic lookups for the shore's and the swell's directions, the
            // breakers' noise) only shapes what stays nil out there.
            vec2 uv = extent.x > 0.0 ? (p - uShoreRect.xy) / extent : vec2(0.0);
            vec4 plain = extent.x > 0.0 ? shoreFieldLinear(uv) : vec4(0.0);
            bool offshore = plain.r > 1600.0 && r.river <= 0.0;
            if (offshore)
            {
                vec2 inside = min(uv, 1.0 - uv) * extent;
                r.dist = plain.r;
                travel = plain.b;
                r.swell = plain.a;
                r.open = plain.g * smoothstep(0.0, 600.0, min(inside.x, inside.y));
            }
            else if (extent.x > 0.0)
            {
                vec4 f = shoreField(uv);
                r.dist = f.r;
                travel = f.b;
                r.swell = f.a;
                // Fade out towards the field's edge (it follows the eye; beyond it nothing is known).
                vec2 inside = min(uv, 1.0 - uv) * extent;
                r.open = f.g * smoothstep(0.0, 600.0, min(inside.x, inside.y));
                // The shore's and the swell's directions only shape surf/breakers (dist in -150..700, open > 0, non-river): skip all four
                // gradient lookups outside that band, and use 1-tap bilinear neighbours over the wide +-12-unit span (4 fetches vs 16 while
                // center f keeps bicubic smoothness).
                if (r.open > 0.0 && r.river < 1.0 && r.dist > -150.0 && r.dist < 700.0)
                {
                    vec2 e = vec2(12.0) / extent;
                    vec4 fx1 = shoreFieldLinear(uv + vec2(e.x, 0.0)), fx0 = shoreFieldLinear(uv - vec2(e.x, 0.0));
                    vec4 fz1 = shoreFieldLinear(uv + vec2(0.0, e.y)), fz0 = shoreFieldLinear(uv - vec2(0.0, e.y));
                    vec2 grad = vec2(fx1.r - fx0.r, fz1.r - fz0.r);
                    vec2 gradT = vec2(fx1.b - fx0.b, fz1.b - fz0.b);
                    r.dir = length(grad) > 1e-6 ? -normalize(grad) : vec2(0.0);
                    // The way the swell runs: up its arrival time (smooth; it bends round headlands and the ends of walls, it has no seam where two shores meet).
                    r.prop = length(gradT) > 1e-7 ? normalize(gradT) : r.dir;
                }
                // In a river the bank's isolines give the channel's axis at the shore field's resolution; the map says which way is down.
                if (r.river > 0.0)
                {
                    // Over 40 units each way: the 12-unit difference follows every kink of the bank and showed as facets in the flow.
                    vec2 w = vec2(40.0) / extent;
                    vec2 wide = vec2(shoreFieldLinear(uv + vec2(w.x, 0.0)).r - shoreFieldLinear(uv - vec2(w.x, 0.0)).r,
                                     shoreFieldLinear(uv + vec2(0.0, w.y)).r - shoreFieldLinear(uv - vec2(0.0, w.y)).r);
                    vec2 toShore = length(wide) > 1e-6 ? -normalize(wide) : vec2(0.0);
                    vec2 axis = vec2(-toShore.y, toShore.x);
                    float along = dot(axis, coarse);
                    // Only a small correction (within about 25 degrees of the map), and only in a narrow channel: round a pond the isolines circle,
                    // and following them made the water spin in a pinwheel.
                    float trust = smoothstep(12.0, 48.0, length(wide)) * smoothstep(0.85, 0.95, abs(along)) * (1.0 - smoothstep(2.0, 4.0, rv.b * 8.0));
                    r.flow = normalize(mix(coarse, axis * (along < 0.0 ? -1.0 : 1.0), trust));
                }
            }
            // Rivers have no open water: no surf, and (seaScales) no waves. They run faster where narrow and shallow.
            r.open *= 1.0 - r.river;
            r.speed = mix(30.0, 14.0, smoothstep(1.0, 5.0, rv.b * 8.0)) * mix(1.5, 0.8, smoothstep(5.0, 60.0, r.depth));
            // The breakers: the swell's crests, by its arrival time (travel; ShoreTravel), so they come in from the open water, slow and close up in the shallows and turn
            // towards the depth contours; a little slow noise bends them. Each wave its own size along its crest (waveAt, in the wave's own frame q, which runs with it), and
            // what is left of the swell here (in a narrow inlet, behind a wall or round a headland, less).
            float period;
            float x = waveCount(uShore.x - travel, period);
            if (!offshore) x += 0.3 * (wNoise(p / 420.0 + 11.3) - 0.5);
            r.len = (r.depth > 0.0 ? 22.0 * sqrt(clamp(r.depth / 60.0, 1.0 / 60.0, 1.0)) : 14.0) * period;
            r.size = 1.0; r.sizeWet = 1.0; r.brk = 1.0; r.sizeLift = 1.0;
            if (r.open > 0.0 && r.dist > -150.0 && r.dist < 700.0)
            {
                float k = floor(x);
                // The wave's frame goes by the water's speed also over the beach: len jumps there (14 units/s for the run-up), and with it
                // the size read on either side of the waterline, which lifted the swash's raise as a saw-tooth wall along it.
                float frame = 22.0 * sqrt(clamp(r.depth / 60.0, 1.0 / 60.0, 1.0)) * period;
                vec2 q = p - r.prop * frame * fract(x);
                float s0, b0, s1, b1;
                waveAt(k, q, s0, b0);
                waveAt(k - 1.0, q - r.prop * frame, s1, b1);
                // Continuous across the troughs between waves (the breakers' profile is nil there): the new wave's values take over at its front.
                float t = smoothstep(0.0, 0.25, fract(x));
                r.size = mix(s1, s0, t) * r.swell;
                r.brk = mix(b1, b0, t);
                r.sizeWet = (fract(x) >= 0.5 ? s0 : s1) * r.swell;   // the wet sand remembers the last crest that passed
                // The raise has to cover the wet sand, but sizeWet steps at the crest: lifted by it the surface had a wall along the crest, drawn
                // as a staircase of the grid's triangles with the foam smeared down it. Eased through the larger of the two over 0.1 of a cycle.
                float high = max(s0, s1), g = fract(x);
                r.sizeLift = (g < 0.5 ? mix(s1, high, smoothstep(0.4, 0.5, g)) : mix(high, s0, smoothstep(0.5, 0.6, g))) * r.swell;
            }
            r.g = fract(x);
            r.wave = mod(floor(x), 4096.0);
            // A wave breaks where the water is about 1.3 times as deep as it is high (depth 0.78 of the height); its distance from the waterline from the local slope
            // of the floor. One that does not break runs on to the shore (its break point is at the waterline).
            float breakDepth = uShore.w * r.size / 0.78;
            r.breakAt = mix(-40.0, clamp(breakDepth * r.dist / max(r.depth, 0.3), 10.0, 400.0), r.brk);
            return r;
        }

        // The significant height the sea can stand at p (units): 0.6 of the water's depth, and 0.15 of the distance to the waterline, so
        // off a steep shore it comes down over a stretch and not at once. The sea's floor is flat some 100 units down, which says
        // nothing of the depth: from there the room grows with the distance.
        float seaRoom(Shore s)
        {
            float depth = max(s.depth, 0.0), dist = max(s.dist, 0.0);
            return min(0.6 * (depth + 0.3 * dist * smoothstep(85.0, 98.0, depth)), 0.15 * dist);
        }

        // How much of the long waves the shore's own train carries at p (0 to 1): on an exposed shore the open sea's long waves hand over
        // to the breakers where those build (breakerScale), so the two never stand in one place; a sheltered shore has no train.
        float shoreTrain(Shore s) { return s.open * smoothstep(460.0, 160.0, s.dist); }

        // The open sea at p: x the long waves' scale and y the chop's, z how far the depth is breaking the long waves (0 to 1), w what
        // reaches p of the open sea (fewer waves in sheltered water, none in a river). Each band is held to what the sea can stand here
        // (seaRoom) as its significant height. A sea made higher than the weather's (uSeaCalm below 1) damps the long swells up to 600
        // units off the shore and grows to its own height by the shore field's farthest distance, 4000 (WaterRenderer.SeaGrowth);
        // short chop keeps its height (still held to seaRoom), since the JONSWAP tail saturates with wind and damping it by uSeaCalm
        // would flatten coastal water at high wave scales. Further from the coast both grow up to 30 % more over the same stretch (OffshoreGrowth).
        vec4 seaScales(Shore s)
        {
            float reach = mix(0.3, 1.0, max(s.open, smoothstep(400.0, 1500.0, s.dist))) * (1.0 - s.river);
            float offshore = 1.0 + 0.3 * smoothstep(600.0, 4000.0, s.dist);
            float storm = mix(uSeaCalm, 1.0, smoothstep(600.0, 4000.0, s.dist)) * offshore;
            float most = seaRoom(s), left = 1.0 - shoreTrain(s);
            float limit = min(most / max(uSwellHeights.x * storm, 1.0e-3), 1.0);
            float chop = min(most / max(uSwellHeights.y * offshore, 1.0e-3), 1.0);
            return vec4(reach * limit * storm * left, reach * chop * offshore * smoothstep(0.5, 12.0, s.depth), smoothstep(0.0, 0.5, 1.0 - limit) * left, reach);
        }

        // A breaker's height over its phase: a front (g below 0.5, the shore side) that steepens as it nears the break, and a long back.
        float breakerProfile(float g, float steep) { return g < 0.5 ? smoothstep(0.5 - mix(0.22, 0.1, steep), 0.5, g) : 1.0 - smoothstep(0.5, 0.97, g); }
        float breakerProfile(float g) { return breakerProfile(g, 0.0); }

        // The breaker's size (units) before its profile: it builds as the water shoals, peaks just before its break point, collapses into a
        // low bore of whitewater after it, and is gone at the waterline (the run-up takes over).
        float breakerScale(Shore s)
        {
            float build = smoothstep(460.0, 160.0, s.dist) * (1.0 + 0.9 * s.brk * smoothstep(s.breakAt + 140.0, s.breakAt + 10.0, s.dist));
            float collapse = mix(0.3, 1.0, smoothstep(s.breakAt - 30.0, s.breakAt + 5.0, s.dist));
            // No higher than the water is deep: past the break the bore shrinks with the depth, and a film over the sand carries none.
            float limit = clamp(0.78 * max(s.depth, 0.0) / max(uShore.w * s.size, 0.1), 0.0, 1.0);
            float scale = uShore.w * s.open * s.size * build * collapse * limit * smoothstep(-5.0, 20.0, s.dist) * smoothstep(250.0, 120.0, s.depth);
            // A breaker of a unit or less (what is left of one round a headland or behind a wall) is none: it only showed as a crease.
            return scale * smoothstep(0.4, 1.5, scale);
        }

        // The steep profile the fragment shades with: a front that steepens towards the break the more the higher the wave (a low one stays a swell).
        float breakerHeight(Shore s)
        {
            float scale = breakerScale(s);
            return scale * breakerProfile(s.g, smoothstep(s.breakAt + 160.0, s.breakAt, s.dist) * smoothstep(1.0, 6.0, scale));
        }

        #ifdef WATER_CONTACT
        uniform sampler2D uRippleMap;       // WaterRipples: height, its slopes along x and z, foam; world-anchored, wrapping
        uniform vec4 uRippleWindow;         // the window's centre (world xz) and that centre's place in the image
        uniform vec4 uRippleShape;          // x the half side the waves show over, y 1 / the image's side in units, z a texel (units), w 1 with a field

        // Where p is in the ripples' image, and how much of the field shows there (fading out over the window's last 12 units).
        vec2 rippleUv(vec2 p) { return (p - uRippleWindow.xy) * uRippleShape.y + uRippleWindow.zw; }
        // The field's texel, bounded: a value not finite reads as calm water (never a hole or a raised sheet over the land).
        vec4 rippleAt(vec2 p, float lod)
        {
            vec4 r = textureLod(uRippleMap, rippleUv(p), lod);
            if (isnan(r.x) || isnan(r.y) || isnan(r.z) || isnan(r.w) || isinf(r.x) || isinf(r.y) || isinf(r.z) || isinf(r.w)) return vec4(0.0);
            return clamp(r, vec4(-4.0, -2.0, -2.0, 0.0), vec4(4.0, 2.0, 2.0, 1.0));
        }

        float rippleWeight(vec2 p)
        {
            vec2 d = abs(p - uRippleWindow.xy);
            return uRippleShape.w * (1.0 - smoothstep(uRippleShape.x - 12.0, uRippleShape.x, max(d.x, d.y)));
        }
        #endif

        #ifndef WATER_NO_OPT_CAUSTICS
        // Optical wave focusing at floorP under depth floorDepth (KN water-rewrite): 1 / max(det(I + d (1 - 1/n) H), 0.28) - 1, where H is the
        // centred-difference 2x2 height Hessian of wind-wave gradient cascades 2 and 3 (uOceanSurface.xy = -grad h, tiles ~366 and ~70 units,
        // blurred to the sun's depth footprint). Kept active at reduced weight in sheltered ponds/lakes so caustics always drift smoothly with
        // the gravity dispersion rather than freezing on calm flow.
        float opticalCaustic(vec2 floorP, float floorDepth, vec3 l, float open, float dist)
        {
            if (uOcean.w <= 0.0) return 0.0;
            float ly = max(l.y, 0.18);
            vec2 surfP = floorP + l.xz / ly * floorDepth * 0.75;
            float d = min(floorDepth, 32.0) / ly;
            float waveW = mix(0.45, 1.0, clamp(open, 0.0, 1.0));
            float hxx = 0.0, hzz = 0.0, hxz = 0.0;
            float tile = uOcean.x / (uOcean.y * uOcean.y);
            for (int c = 2; c < 4; c++)
            {
                if (c == 3 && dist >= 800.0) break;
                float cascadeW = c == 3 ? 1.0 - smoothstep(500.0, 800.0, dist) : 1.0;
                float lod = clamp(log2(1.0 + floorDepth * 0.06 * (uOcean.w / tile)), 0.0, 3.5);
                float du = 1.0 / max(uOcean.w * exp2(-lod), 8.0);
                float stepW = du * tile;
                vec2 uv0 = oceanUv(surfP, tile);
                float layer = float(c);
                vec2 sxp = textureLod(uOceanSurface, vec3(uv0 + vec2(du, 0.0), layer), lod).xy;
                vec2 sxm = textureLod(uOceanSurface, vec3(uv0 - vec2(du, 0.0), layer), lod).xy;
                vec2 szp = textureLod(uOceanSurface, vec3(uv0 + vec2(0.0, du), layer), lod).xy;
                vec2 szm = textureLod(uOceanSurface, vec3(uv0 - vec2(0.0, du), layer), lod).xy;
                float inv2S = -0.5 * waveW * cascadeW / max(stepW, 0.05);
                hxx += (sxp.x - sxm.x) * inv2S;
                hzz += (szp.y - szm.y) * inv2S;
                hxz += 0.5 * ((szp.x - szm.x) + (sxp.y - sxm.y)) * inv2S;
                tile /= uOcean.y;
            }
            float k = d * 0.25;
            float detJ = (1.0 + k * hxx) * (1.0 + k * hzz) - (k * hxz) * (k * hxz);
            return clamp(1.0 / max(detJ, 0.28) - 1.0, -0.15, 2.2);
        }
        #endif
        """;

    /// <summary>
    /// The Meitou water's vertex stage: the polar grid around the eye (its outer ring out to the extent), displaced near the eye by the ocean waves
    /// and the breakers' smooth hump; the undisplaced position goes on for the fragment.
    /// </summary>
    const string MeitouVertex = "#version 330 core\n" + TerrainShaders.HeightFunctions + MeitouMotion + """

        layout(location = 0) in vec2 aXZ;   // the polar grid around the eye; the outer ring is marked by a length over 1e5
        uniform mat4 uViewProjection;
        uniform vec2 uCentre;
        uniform float uExtent;
        uniform vec3 uEye;
        uniform float uGridStep;            // the grid's spacing over its radius
        uniform float uGridHeight;          // the height the rings are spaced for (GridHeight)
        out vec3 vWorld;
        out vec2 vBase;                     // the undisplaced position: the fragment's waves and shore are evaluated there
        out vec2 vRaise;                    // the swash's lift and the breakers' hump in this vertex's height (units)
        void main()
        {
            vRaise = vec2(0.0);
            // A ring of radius r lies at r - h² / 4r from the eye's foot (none closer than r = h / 2 do: they meet at the foot), so the rings are
            // apart by the grid's step times the distance to the eye h above them, sqrt(radius² + h²), as they would be at the eye's own level.
            float r = length(aXZ), h = uGridHeight;
            float radius = r > 1.0e5 ? uExtent : max(r - h * h / (4.0 * max(r, 1.0e-6)), 0.0);
            vec2 p = uCentre + (r > 0.0 ? aXZ / r * radius : vec2(0.0));
            float spacing = max(sqrt(radius * radius + h * h), 1.0) * uGridStep;
            vec3 w = vec3(p.x, uWaterHeight, p.y);
            float dist = distance(w, uEye);
            bool inside = max(abs(p.x), abs(p.y)) < uHalfWorld;
            if (dist < uWaveFade.w && inside && r < 1.0e5)
            {
                float fade = 1.0 - smoothstep(uWaveFade.x, uWaveFade.y, dist), shoreFade = 1.0 - smoothstep(uWaveFade.z, uWaveFade.w, dist);
                Shore s = shoreAt(p);
                // The geometry gets a smooth hump only (the steep front a few units wide would fall between the vertices and facet; the
                // fragment shades it), and none where the vertices are too far apart for it.
                float hump = breakerScale(s) * pow(0.5 - 0.5 * cos(6.2831853 * s.g), 1.5) * smoothstep(0.45, 0.2, spacing / s.len);
                float lift = uShore.y * s.open * max(s.size, s.sizeLift) * (1.0 - smoothstep(10.0, 60.0, s.dist)) * smoothstep(-140.0, -60.0, s.dist);
                vec4 sea = seaScales(s);
                vec3 d = vec3(0.0);
                if (uLean < 0.5 || sea.x + sea.y > 0.0)
                {
                    d = (oceanBand(p, spacing, 0, 2) * sea.x + oceanBand(p, spacing, 2, 4) * sea.y) * fade;
                    // Pinned at the waterline: the surface rises and falls no further than 0.8 of what the sea can stand here (eased, so
                    // no crest is cut flat), which keeps it off the bed, and moves sideways no further than half the way to the shore,
                    // so no vertex carries its height over the shallows or the land.
                    float room = max(0.8 * seaRoom(s) / 0.6, 1.0e-3);
                    d.y /= sqrt(1.0 + d.y * d.y / (room * room));
                    float shift = length(d.xz), reachable = 0.5 * max(s.dist, 0.0);
                    if (shift > reachable) d.xz *= reachable / max(shift, 1.0e-3);
                }
                w += vec3(d.x, d.y + max(hump, lift) * shoreFade, d.z);
                vRaise = vec2(lift, hump) * shoreFade;
            }
            #ifdef WATER_CONTACT
            // The interactive waves' height, only where the vertices are close enough to carry it (further out the fragment's normals do).
            float rw = r < 1.0e5 ? rippleWeight(p) * (1.0 - smoothstep(1.0, 3.0, spacing / uRippleShape.z)) : 0.0;
            if (rw > 0.0) w.y += rippleAt(p, 0.0).r * rw;
            #endif
            vBase = p;
            vWorld = w;
            gl_Position = uViewProjection * vec4(w, 1.0);
        }
        """;

    /// <summary>
    /// The Meitou water's fragment body (after the shared functions), shading the waves and the shore at the undisplaced position.
    /// </summary>
    const string MeitouBody = """

        in vec3 vWorld;
        in vec2 vBase;
        in vec2 vRaise;
        out vec4 fragColour;
        uniform vec3 uEye;
        uniform float uWaterFar;
        uniform float uTime;
        uniform vec3 uSunDir;
        uniform vec3 uSunColour;
        uniform vec3 uGlintDir;         // the specular glint's light: the sun's direction and colour, or by night the planet's own radiance (WorldLighting.Glint)
        uniform vec3 uGlintColour;
        uniform float uGlintSun;        // 1 by day (point-source sun), 0 at night under planetshine (extended ~18-degree planet disc)
        uniform sampler2D uColourMap;
        uniform sampler2D uFlowMap;
        uniform sampler2D uFoamMap;     // WaterFoam: the caustics' lace in R, patches in G, bubbles in B, the froth in A
        uniform sampler2D uNormalMap;
        uniform sampler2D uRainMap;
        uniform sampler2D uParamsA;
        uniform sampler2D uParamsB;
        uniform sampler2DArray uScumMap;
        uniform sampler2DArray uScumNormal;
        uniform sampler2D uScumIndex;
        uniform vec4 uSeaA;
        uniform vec4 uSeaB;
        uniform vec3 uSeaColour;
        uniform sampler2D uReflection;
        uniform mat4 uReflectionViewProjection;
        uniform float uReflect;
        uniform float uReflectFlip;     // 1 when the reflection's row 0 is at the top (Metal), else 0
        uniform sampler2D uRefraction;  // the scene under the water, copied at half size before it (CaptureScene)

        // The scene under the water at a screen position, from the half-size copy: its four texels weighed by how near the depths they were made of are to this pixel's
        // own (zHere, 0 without a depth copy: plain filtering). A leg or a blade in the water otherwise took some of the bright floor beside it, which it shows through
        // its own thin layer of water: a light rim along its edge.
        vec3 sceneUnder(vec2 uv, float zHere, float dist)
        {
            if (zHere <= 0.0 || dist > 400.0) return textureLod(uRefraction, uv, 0.0).rgb;   // plain filtering when depth is absent or past close-range silhouettes
            ivec2 size = textureSize(uRefraction, 0);
            vec2 full = vec2(textureSize(uSceneDepth, 0));
            vec2 f = uv * vec2(size) - 0.5;
            ivec2 i0 = ivec2(floor(f));
            vec2 w = f - vec2(i0);
            vec3 sum = vec3(0.0);
            float total = 0.0;
            for (int k = 0; k < 4; k++)
            {
                ivec2 o = ivec2(k & 1, k >> 1);
                ivec2 q = clamp(i0 + o, ivec2(0), size - 1);
                vec4 d = textureGather(uSceneDepth, (vec2(q) * 2.0 + 1.0) / full);   // the four pixels the texel averages
                float rel = 0.0;
                for (int j = 0; j < 4; j++) rel = max(rel, abs(depthViewZ(d[j], uDepthPlanes.xy) - zHere));
                float weight = max((o.x == 1 ? w.x : 1.0 - w.x) * (o.y == 1 ? w.y : 1.0 - w.y), 1e-3) / (rel / zHere + 0.005);
                sum += texelFetch(uRefraction, q, 0).rgb * weight;
                total += weight;
            }
            return sum / total;
        }
        uniform float uRefract;         // 1: refract it and composite here; 0: blend over the scene as the game's water
        uniform vec2 uScreen;           // 1 / the target's size: gl_FragCoord to the copy's coordinates
        uniform vec3 uClarity;          // x: the absorption per unit of depth times this (1 / the Tab panel's clarity); y: the far water's clarity (0 the true slant path, 1 none); z: the see-through distance (the game: 4000)

        // A world map read between its four texels with the full fraction. The sampler's own filtering places a lookup to 1/256 of a
        // texel: the normal map's scale and scroll then change in steps, and each step times the world position (some 1e5 units) shifts
        // the pattern by a visible part of its tile, as hard blocks a few units across where the biomes' values differ.
        // Each component's four texels come in one gather at the corner they share (the sampler clamps to the edge as a clamped fetch
        // would); corner: that point, f: the fraction across the cell.
        // Takes the map's size, not the map: a sampler handed on from one function to the next did not compile on Metal.
        vec4 exactCell(vec2 size, vec2 uv)
        {
            vec2 st = uv * size - 0.5, cell = floor(st);
            return vec4((cell + 1.0) / size, st - cell);
        }

        // A gather's four texels (w the cell's own, z the next along x, x and y the row after) blended by f.
        float exactBlend(vec4 g, vec2 f) { return mix(mix(g.w, g.z, f.x), mix(g.x, g.y, f.x), f.y); }

        vec4 mapExact(sampler2D map, vec2 uv)
        {
            vec4 cell = exactCell(vec2(textureSize(map, 0)), uv);
            vec2 corner = cell.xy, f = cell.zw;
            return vec4(exactBlend(textureGather(map, corner, 0), f), exactBlend(textureGather(map, corner, 1), f),
                exactBlend(textureGather(map, corner, 2), f), exactBlend(textureGather(map, corner, 3), f));
        }

        // mapExact's x and y alone.
        vec2 mapExactXY(sampler2D map, vec2 uv)
        {
            vec4 cell = exactCell(vec2(textureSize(map, 0)), uv);
            vec2 corner = cell.xy, f = cell.zw;
            return vec2(exactBlend(textureGather(map, corner, 0), f), exactBlend(textureGather(map, corner, 1), f));
        }

        vec3 sampleNormal(vec2 coord, vec2 direction, float speed, float time)
        {
            float t = fract(time);
            vec3 n = texture(uNormalMap, coord + direction * speed * t).rgb * 2.0 - 1.0;
            return n.xzy * (1.0 - abs(t * 2.0 - 1.0));
        }

        vec3 rainRipple(vec2 coord, float time, float weight)
        {
            vec4 ripple = texture(uRainMap, coord);
            float dropTime = fract(ripple.a + time * 0.5);
            float dropFrac = dropTime - 1.0 + ripple.r * 0.5 + 0.5;
            float s = -sin(clamp(dropFrac * 16.0, 0.0, 2.0) * 3.14159);
            vec3 rainNormal = ripple.grb;
            rainNormal.xz *= s;
            return rainNormal * weight * ripple.r;
        }

        vec3 rotatedNormal(vec2 coord, vec2 direction, float speed, float time, mat2 r)
        {
            vec3 n = sampleNormal(r * coord, r * direction, speed, time);
            n.xz = transpose(r) * n.xz;
            return n;
        }

        // A river's moving normals: the game's normal map carried along the flow at its speed, as two samples half a cycle apart cross-faded
        // (each is renewed where its weight is zero, so the pattern does not stretch where the flow turns). The map's coordinates are rotated and
        // rescaled per layer so the layers do not line up; dp: the pixel's footprint (the samples are in a branch, so they take explicit gradients).
        vec3 riverLayer(vec2 p, vec2 flow, float speed, vec2 scale, mat2 r, float phase, vec2 dpx, vec2 dpy)
        {
            vec3 sum = vec3(0.0);
            for (int i = 0; i < 2; i++)
            {
                float t = fract(uTime * 240.0 + phase + 0.5 * float(i));   // a cycle of 2.5 s
                vec2 q = p - flow * speed * 2.5 * (t - 0.5);
                vec3 n = textureGrad(uNormalMap, r * q * scale, r * dpx * scale, r * dpy * scale).rgb * 2.0 - 1.0;
                n = n.xzy;
                n.xz = transpose(r) * n.xz;
                sum += n * (1.0 - abs(t * 2.0 - 1.0));
            }
            return sum;
        }

        // The foam's two blotch scales (x: froth, y: noise) stretched along the flow into streaks and carried with it, cross-faded the same way.
        void riverFoam(vec2 p, vec2 flow, float speed, vec2 dpx, vec2 dpy, out vec2 a1, out vec2 a2)
        {
            a1 = vec2(0.0); a2 = vec2(0.0);
            mat2 frame = mat2(flow.x, -flow.y, flow.y, flow.x);   // world to (along, across)
            vec2 s1 = vec2(0.0024, 0.009), s2 = vec2(0.0072, 0.027);
            for (int i = 0; i < 2; i++)
            {
                float t = fract(uTime * 240.0 + 0.5 * float(i));
                float w = 1.0 - abs(t * 2.0 - 1.0);
                vec2 q = frame * (p - flow * speed * 2.5 * (t - 0.5));
                a1 += textureGrad(uFoamMap, q * s1, frame * dpx * s1, frame * dpy * s1).ag * w;
                a2 += textureGrad(uFoamMap, q * s2 + 0.37, frame * dpx * s2, frame * dpy * s2).ag * w;
            }
        }

        // The foam lit as the land is lit (kenshiLight's diffuse terms, the sun by the biome's ambient map and the sun shadow, and the irradiance cube
        // by the ambient map's colour and the environment factor; no specular), with the ambient map read at level 0 as the shader runs in a branch.
        HALF vec3 foamLight(HALF vec3 albedo, HALF vec3 n, vec3 world, HALF float shadow)
        {
            HALF vec4 am = uAtmoMaps.z < 0.5 ? vec4(1.0, 1.0, 1.0, 0.5) : atmoAmbientFloor(textureLod(uAtmoAmbientMap, (world.xz + uAtmoMaps.w) / (2.0 * uAtmoMaps.w), 0.0), uAtmoMaps);
            HALF vec3 sun = uAtmoSunLight * am.a * 2.0 * atmoCloudShadow(world) * shadow;
            HALF vec3 diffuse = ATMO_PI * clamp(dot(n, uAtmoLight.xyz), 0.0, 1.0) * sun * 0.96;
            return albedo * (diffuse + atmoIrradiance(n) * 0.96 * am.rgb * uAtmoLight.w);
        }

        uniform sampler2D uWakeMap;         // WakeField: the foam a mod's bodies laid, times e^(t / its life); world-anchored, wrapping
        uniform vec4 uWakeWindow;           // the window's centre (world xz) and that centre's place in the image
        uniform vec4 uWakeShape;            // x the half side the foam shows over, y 1 / the image's side in units, z a texel (units), w the decay now (0: no field)

        // The laid foam at the world point q (docs/render-water.md "Laid foam"): fading out over the window's last 60 units, and where a pixel
        // covers several texels (the field has no mips).
        float wakeFoam(vec2 q, vec2 qx, vec2 qy)
        {
            vec2 d = abs(q - uWakeWindow.xy);
            float w = 1.0 - smoothstep(uWakeShape.x - 60.0, uWakeShape.x, max(d.x, d.y));
            w *= 1.0 - smoothstep(3.0, 8.0, max(length(qx), length(qy)) / uWakeShape.z);
            if (w <= 0.0) return 0.0;
            return min(textureLod(uWakeMap, (q - uWakeWindow.xy) * uWakeShape.y + uWakeWindow.zw, 0.0).r * uWakeShape.w, 1.0) * w;
        }

        #ifdef WATER_CONTACT
        // How far from the eye the contact foam and the wakes reach, and the distance over which they fade out there.
        const float ContactFar = 1200.0, ContactFade = 400.0;

        // Foam where something stands in the water (docs/render-water.md "Contact foam"): the view ray ends close behind the surface, on something that stands above
        // the terrain under it (the shore has foam of its own). thick: the way through the water to it; rise: its height over that terrain (over the terrain
        // under this point instead, a beach seen through the raised surface stood in the water: a pale band along the shore); blotch: the band's edge wanders
        // with the foam's noise.
        float contactFoam(float thick, float rise, float blotch)
        {
            if (thick < 0.0) return 0.0;
            float standing = smoothstep(2.5, 4.5, rise);   // the ground's relief (ripples, displacement) stands less than this
            return 0.85 * standing * (1.0 - smoothstep(0.0, mix(1.5, 4.0, blotch), thick));
        }

        #endif

        void main()
        {
            #if defined(WATER_LEAN)
            const bool waterLean = true;
            #elif defined(WATER_NO_LEAN)
            const bool waterLean = false;
            #else
            bool waterLean = uLean > 0.5;
            #endif
            vec2 p = vBase;
            vec2 dpx = dFdx(p), dpy = dFdy(p);
            vec2 map = (p + uHalfWorld) / (2.0 * uHalfWorld);
            vec4 pa = mapExact(uParamsA, map);
            vec4 pb = texture(uParamsB, map);
            HALF vec3 waterColour = texture(uColourMap, map).rgb;
            vec2 beyond = abs(p) - uHalfWorld;
            float outside = max(max(beyond.x, beyond.y), 0.0);
            HALF float sea = smoothstep(-30000.0, 12000.0, max(beyond.x, beyond.y));
            pa = mix(pa, uSeaA, sea);
            pb = mix(pb, uSeaB, sea);
            waterColour = mix(waterColour, uSeaColour, sea);
            vec3 toEye = uEye - vWorld;
            float dist = length(toEye);
            vec3 toEyeDir = toEye / dist;
            // The haze's medium lookup first, while few values are alive (docs/render-water.md "Register pressure").
            vec3 hazeMul, hazeAdd;
            atmoHazeVolume(uEye, vWorld, hazeMul, hazeAdd);

            // The motion fades with the eye distance; beyond it (and past the world's edge) this is the game's flat water.
            float fade = outside <= 0.0 ? 1.0 - smoothstep(uWaveFade.z, uWaveFade.w, dist) : 0.0;
            Shore s;
            s.depth = 1.0e4; s.dist = 1.0e6; s.g = 0.0; s.wave = 0.0; s.dir = vec2(0.0); s.open = 0.0; s.size = 1.0; s.breakAt = 0.0; s.river = 0.0; s.flow = vec2(1.0, 0.0); s.speed = 0.0; s.sizeWet = 1.0; s.brk = 1.0; s.len = 100.0; s.prop = vec2(1.0, 0.0); s.swell = 0.0; s.sizeLift = 1.0;
            if (fade > 0.0) s = shoreAt(p);
            else if (outside <= 0.0) s.depth = uWaterHeight - terrainHeight(p);

            // The swash: a breaker that reached the shore runs up the beach (to where the ground is `level` above the still water) and back,
            // leaving the sand wet behind it; above both the water is not there.
            float runup = uShore.y * s.open * s.size * fade * smoothstep(-120.0, -40.0, s.dist);   // at most about 10 m up the beach: low flats further in stay dry
            float above = -s.depth;
            float sinceCrest = fract(s.g - 0.5);
            float level = runup * breakerProfile(s.g);
            float wetLevel = uShore.y * s.open * s.sizeWet * fade * smoothstep(-120.0, -40.0, s.dist) * (1.0 - 0.8 * sinceCrest);
            // Each wave runs further up the beach in some places than in others (tongues some 70 units across), and the wet sand it leaves is as ragged,
            // so the waterline is not one smooth copy of the shore. Both levels only count on the swash or where the vertices raised the surface
            // (above over 0 or the lift): over the rest of the water they are read nowhere, so their noise is skipped there.
            if (runup > 0.0 && (above > 0.0 || vRaise.x > 0.0))
            {
                level *= mix(0.55, 1.0, wNoise(p / 70.0 + vec2(wHash(vec2(s.wave, 3.1)), wHash(vec2(s.wave, 8.7))) * 97.0));
                wetLevel *= mix(0.7, 1.0, wNoise(p / 55.0 + 13.7));
            }
            // The surface is drawn raised to the swash (the vertex stage's lift, beside the breakers' hump): its raise over the higher of the
            // hump and the run-up here is no water. With the scene's depth the swash lies on what the view ray meets behind the surface
            // (above: its height over the still water), not on the ground under the undisplaced point, which is off it by the raise's
            // parallax: there the swash hovered over the sand and ended in a lip cut along the mesh's triangles. A ray that meets the
            // ground under the still water has gone on into the sea: that pixel is the sea's, shaded as its neighbours over the water are.
            // The other way round too: a pixel over the water whose ray meets sand above the water under the raise is the swash's (wet
            // sand); left the sea's, it had no water to show and the sand stayed dry between the sea and the wet band, a pale line above it.
            float thick = sceneThickness(dist);
            vec3 end = vWorld - toEyeDir * max(thick, 0.0);   // where the view ray meets the scene behind the surface
            float raise = fade > 0.0 ? max(vRaise.x - max(vRaise.y, level), 0.0) : 0.0;
            bool swash = above > 0.0;
            float sheet = level - above;   // the swash's thickness (negative: wet sand only)
            if (thick >= 0.0 && (swash || raise > 0.0))
            {
                above = end.y - uWaterHeight;
                sheet = vWorld.y - uWaterHeight - raise - above;
                swash = above > 0.0 || (raise > 0.0 && sheet <= 0.0);
            }
            // Capture the shadow receiver's plane derivatives and seabed slope before discard so quad derivatives remain defined.
            msPlane = cross(dFdx(vWorld), dFdy(vWorld));
            vec3 endCross = cross(dFdx(end), dFdy(end));
            float bedUp = thick >= 0.0 && dot(endCross, endCross) > 1e-12 ? abs(normalize(endCross).y) : 1.0;
            if (swash && sheet <= 0.0 && above >= wetLevel) discard;
            if (!swash) sheet = 0.0;

            // Strength first: explicit gradients captured before discard keep mip selection defined in the branch.
            vec4 waves = seaScales(s);
            waves.xy *= 1.0 - smoothstep(9000.0, 14000.0, dist);
            float open = max(waves.x, waves.y);
            // One read per cascade: the gradients add up; the foam energy and the whitecaps' fold are combined as WaveWorks' sample does
            // (OceanSurfacePS): the energy is the product over the cascades (100 times), the finer ones easing to 0.7 / sqrt(ratio) from 30
            // tiles away; the fold is the sum of 1 - J, halved from one cascade to the next.
            vec2 oceanGradient = vec2(0.0);
            float oceanFoam = 0.0, oceanFold = 0.0, swellFold = 0.0;   // the gradient and the fold scaled per band; swellFold the long waves' fold unscaled
            if (uOcean.w > 0.0 && (!waterLean || open > 0.0))
            {
                float tile = uOcean.x, energyFar = 0.7 / sqrt(uOcean.y), weight = 1.0;
                oceanFoam = 100.0;
                for (int c = 0; c < 4; c++)
                {
                    vec4 o = textureGrad(uOceanSurface, vec3(oceanUv(p, tile), float(c)), dpx / tile, dpy / tile);
                    float band = c < 2 ? waves.x : waves.y;
                    oceanGradient += o.xy * band;
                    oceanFoam *= c == 0 ? o.z : mix(energyFar, o.z, clamp(0.033 * (30.0 - dist / tile), 0.0, 1.0));
                    oceanFold += (1.0 - o.w) * weight * band;
                    if (c < 2) swellFold += (1.0 - o.w) * weight;
                    weight *= 0.5;
                    tile /= uOcean.y;
                }
            }

            // The normal: the game's scrolled normal map along the flow, the rain's ripples, then the open waves' slopes added.
            vec2 tex = p * pa.xy;
            vec2 direction = (mapExactXY(uFlowMap, map) * 2.0 - 1.0) * (pa.xy * 5000.0);
            float speed = length(direction);
            direction /= max(speed, 1e-5);
            float distortion = max(pb.z, 1.0);
            speed /= distortion;
            float time = uTime * distortion;
            vec3 nm = vec3(0.0, 1.0, 0.0);
            // The game's three phase-shifted samples, but the second and third rotated and rescaled (and their normals turned back), so the
            // map's 250-unit tile no longer lines up into a grid; a slow noise makes some patches rougher than others.
            nm += sampleNormal(tex, direction, speed, time);
            nm += rotatedNormal(tex * 0.71 + vec2(0.1, 0.3), direction, speed, time + 0.33, mat2(0.36, 0.93, -0.93, 0.36));
            nm += rotatedNormal(tex * 1.37 + vec2(0.4, 0.7), direction, speed, time + 0.66, mat2(-0.74, 0.67, -0.67, -0.74));
            // Rivers: the normals run with the current instead (faster where it is narrow and shallow), rougher where it rushes.
            float rw = s.river * fade;
            HALF float blotch = texture(uFoamMap, p * 0.0013 + vec2(0.31, 0.17)).g;
            HALF float rapid = rw * smoothstep(32.0, 46.0, s.speed) * smoothstep(0.35, 0.7, blotch);   // fast, shallow stretches, in patches
            if (rw > 0.01)
            {
                vec3 rn = vec3(0.0, 1.0, 0.0);
                rn += riverLayer(p, s.flow, s.speed, pa.xy, mat2(1.0, 0.0, 0.0, 1.0), 0.0, dpx, dpy) * 0.5;
                rn += riverLayer(p, s.flow, s.speed, pa.xy * 0.71, mat2(0.36, 0.93, -0.93, 0.36), 0.33, dpx, dpy) * 0.5;
                rn += riverLayer(p, s.flow, s.speed, pa.xy * 1.37, mat2(-0.74, 0.67, -0.67, -0.74), 0.66, dpx, dpy) * 0.5;
                rn.xz *= 1.0 + 1.3 * rapid;
                nm = mix(nm, rn, rw);
            }
            HALF float rough = texture(uFoamMap, p * 0.00035 + vec2(uTime * 0.02, 0.0)).g;
            // Near the eye the ocean's own slopes carry the detail; the game's map takes over with the distance.
            nm.xz *= (0.55 + 0.9 * rough) * mix(0.35, 1.0, smoothstep(1500.0, 6000.0, dist));
            nm.y *= pa.z;
            float rain = uWeatherWet.y * clamp(toEyeDir.y * 2.0 - dist * 0.0001, 0.0, 1.0);
            if (rain > 0.0)
            {
                vec2 rainCoord = p * 0.01;
                nm += rainRipple(rainCoord * 6.0, time * 1.5, rain * 2.0);
                nm += rainRipple(rainCoord.yx * 6.0, time * 1.5 + 0.5, rain * 2.0);
                nm += rainRipple(rainCoord * 2.0, time + 0.3, rain * 0.8);
            }
            nm = normalize(nm);
            // The ocean: its height's slopes over the stretch of its horizontal displacement, and the Jacobian (below about 0.7 the crests
            // fold enough to foam).
            vec2 slope = nm.xz / max(nm.y, 0.05) + oceanGradient;
            // The breaker's hump tilts the surface: its height falls towards the shore on the front and rises on the back.
            // The breaker's shading fades with the distance: a few pixels across its steep front only read as a dark streak.
            float near = 1.0 - smoothstep(700.0, 2500.0, dist);
            float breaker = 0.0, behindHeight = 0.0;
            // breakerScale is nil on a sheltered shore, 460 units or more off the waterline, 5 or more inland and 250 or more deep: the three
            // heights are only evaluated where one of them can be other than that.
            if (s.open > 0.0 && s.depth < 250.0 && s.dist - 0.03 * s.len < 460.0 && s.dist + 0.03 * s.len > -5.0)
            {
                Shore ahead = s, behind = s;
                ahead.g = fract(s.g - 0.03); ahead.dist -= 0.03 * s.len;
                behind.g = fract(s.g + 0.03); behind.dist += 0.03 * s.len;
                breaker = breakerHeight(s) * fade;
                behindHeight = breakerHeight(behind);
                // Over 6% of a wavelength and at most 0.35: the 2% difference made a thin, steep strip ahead of every crest, which reflected as
                // a bright greenish line all along it.
                slope += s.prop * clamp((behindHeight - breakerHeight(ahead)) * fade * near * 0.7 / (0.06 * s.len), -0.35, 0.35);
            }
            #ifdef WATER_CONTACT
            // The interactive waves (docs/render-water.md "Wakes and ripples"): their slopes tilt the surface; their foam joins the rest below.
            vec4 ripple = vec4(0.0);
            float rippleW = outside <= 0.0 ? rippleWeight(p) : 0.0;
            if (rippleW > 0.0)
            {
                // The field has one level: where a pixel spans several of its texels the waves are smaller than it, and fade out (the foam stays).
                ripple = rippleAt(p, 0.0) * rippleW;
                ripple.xyz *= 1.0 - smoothstep(1.5, 4.0, max(length(dpx), length(dpy)) / uRippleShape.z);
            }
            slope -= ripple.yz;
            #endif
            vec3 n = normalize(vec3(slope.x, 1.0, slope.y));

            // The foam and the shore's other terms, worked out before the sun shadow and the reflected sky so that their inputs are dead there
            // (docs/render-water.md "Register pressure"); their colours are applied further down.
            // What the biome's water colour says: its brightness, hue (the strongest channel 1), how coloured it is, and `clean`: bright,
            // blue-green water, the only kind that glows through its crests and foams white (black, rusty or olive water does neither).
            HALF float wLuma = dot(waterColour, vec3(0.299, 0.587, 0.114));
            HALF vec3 hue = waterColour / max(max(waterColour.r, waterColour.g), max(waterColour.b, 1e-3));
            HALF float saturation = 1.0 - min(hue.r, min(hue.g, hue.b));
            HALF float warm = clamp((waterColour.r - waterColour.b) / (wLuma + 0.02), 0.0, 1.0);
            HALF float clean = smoothstep(0.06, 0.3, wLuma) * (1.0 - 0.75 * warm);
            // In the water beside the swash its raise is no water either, else the water stood a few units deep at the waterline while the
            // sand beside it was dry.
            if (thick >= 0.0 && !swash) thick = max(thick - raise / max(toEyeDir.y, 0.05), 0.0);
            // A breaker's face: light comes through its thin lip, so it is brighter than the water (in its colour), and less see-through.
            // Only as the wave steepens just before it breaks (along the whole swell it drew a yellow-green band ahead of every crest).
            // Both by the wave's own height in units, not the day's largest: in calm weather a low wave got all of it and read as a dark crease.
            HALF float lip = smoothstep(0.22, 0.45, s.g) * (1.0 - smoothstep(0.46, 0.51, s.g)) * smoothstep(1.0, 8.0, breaker) * smoothstep(4.0, 24.0, s.depth)
                * smoothstep(s.breakAt + 80.0, s.breakAt + 10.0, s.dist);
            // and the trough in front of it is darker.
            HALF float trough = smoothstep(0.05, 0.2, s.g) * (1.0 - smoothstep(0.2, 0.3, s.g)) * smoothstep(1.0, 8.0, behindHeight) * (1.0 - smoothstep(s.breakAt, s.breakAt - 30.0, s.dist));
            // Foam (WaterFoam's lace, let through the more the more foam there is): sharp open-water crests in a wind and the foam they leave
            // behind (WindWaveMaps' foam energy); the breaking crest as a line and the foam it leaves behind; a thin edge at the
            // waterline; the swash's front and the lace in its sheet.
            // Outside the break point the swell only feathers at its crest; at the break it bursts white; inside it a bore of whitewater runs
            // to the shore with lace trailing behind it.
            float surfZone = smoothstep(-2.0, 10.0, s.dist) * smoothstep(250.0, 120.0, s.depth) * fade * s.open * min(uShore.w, 1.0);
            // The surf's foam is read from the lace in the wave's own frame: q0 is the point's nearest shore point (where the wave front it
            // sits on crosses the shore) shifted along the normal by the phase g, so a point carried by the wave keeps its q0 and the foam
            // drifts in with it instead of swimming through a fixed pattern. A slow clump noise ragged-edges the band's front and back.
            // Every wave reads its own part of the lace: q0 is offset by a hash of the wave's number (which changes in the trough, g 0/1,
            // where there is no foam), so the next wave is not a copy of this one.
            // As the foam ages (ageS below: the way run in since the break, and the distance behind the crest) the lace is stretched along
            // the direction of travel about the crest, up to 2.1 times (the lookup's along-shore-normal scale shrinks): the bore's round
            // blobs run out into streaks in its wake. The clump (the bands' envelope) is not stretched.
            // Whitecaps where the crests fold past WaveWorks' threshold, and the foam energy they leave behind.
            // They stop short of the coast (none within 4 m of the waterline, all from 30 m out): there the foam is the surf's.
            // Where the depth breaks the long waves (waves.z: a shore without a train of its own) their crests whiten well below the
            // threshold and leave their foam, by what reaches the place (waves.w).
            HALF float offshore = smoothstep(0.5, 6.0, s.depth);
            HALF float amount = max(clamp((oceanFold - uOcean.z) * 10.0, 0.0, 1.0), clamp(oceanFoam * open, 0.0, 1.0) * 0.75) * offshore;
            if (waves.z > 0.0)
            {
                // A sea made higher than the weather's stands at the coast as a share of itself (uSeaCalm): it folds that much less there.
                HALF float calm = mix(uSeaCalm, 1.0, smoothstep(600.0, 4000.0, s.dist));
                HALF float breaking = max(clamp((swellFold * calm - uOcean.z * (1.0 - 0.6 * waves.z)) * 6.0, 0.0, 1.0), clamp(oceanFoam * calm, 0.0, 1.0) * 0.6);
                amount = max(amount, breaking * waves.z * min(waves.w, 1.0) * offshore * fade * 0.85);
            }
            HALF float surfAmount = 0.0, clump = 0.5, ageS = 0.0;
            vec2 q = vec2(0.0), b1 = vec2(0.5), b2 = vec2(0.5);
            HALF float fine = 0.5;
            // Sheltered ponds have no surf; keep river, open-water and waterline foam independent below.
            if (!waterLean || surfZone > 0.0 || swash)
            {
                HALF float travel = clamp((s.breakAt - (s.dist - s.len * (s.g - 0.5))) / max(s.breakAt + 10.0, 40.0), 0.0, 1.0);
                ageS = clamp(0.6 * travel + 0.5 * smoothstep(0.5, 0.95, s.g), 0.0, 1.0);
                HALF float squeeze = 1.0 - 1.0 / (1.0 + 1.1 * ageS * ageS);
                // The foam's frame runs with the wave (the phase goes back as the crest comes in), and is a new one for every wave (its number's hash).
                vec2 q0 = p - s.prop * (s.len * s.g) + vec2(wHash(vec2(s.wave, 21.7)), wHash(vec2(s.wave, 5.3))) * 997.0;
                q = q0 + s.prop * (s.len * (s.g - 0.5) * squeeze);
                vec2 gx = dpx + s.prop * (dot(s.prop, dpx) * (1.0 - squeeze)), gy = dpy + s.prop * (dot(s.prop, dpy) * (1.0 - squeeze));
                // On the swash the foam rides the sheet: up the beach with the uprush and back down with the backwash (the sheet's edge moves level / slope
                // across the sand; no per-wave hash, whose change would draw a line on the sand).
                if (swash)
                {
                    float beach = clamp(abs(s.depth) / max(abs(s.dist), 1.0), 0.02, 0.5);
                    q = p - s.prop * (level / beach);
                    gx = dpx;
                    gy = dpy;
                }
                clump = textureGrad(uFoamMap, q0 * 0.0037 + vec2(0.21, 0.63), dpx * 0.0037, dpy * 0.0037).g;
                if (fade > 0.0)
                {
                    b1 = textureGrad(uFoamMap, q * 0.009, gx * 0.009, gy * 0.009).ag;
                    b2 = textureGrad(uFoamMap, q * 0.027 + 0.37, gx * 0.027, gy * 0.027).ag;
                    mat2 turnA = mat2(0.8, 0.6, -0.6, 0.8), turnB = mat2(-0.28, 0.96, -0.96, -0.28);
                    fine = textureGrad(uFoamMap, turnA * q * 0.027 + 0.61, turnA * gx * 0.027, turnA * gy * 0.027).a * 0.5
                         + textureGrad(uFoamMap, turnB * q * 0.045 + 0.23, turnB * gx * 0.045, turnB * gy * 0.045).a * 0.5;
                }
                float gw = s.g + (clump - 0.5) * 0.22, dw = s.dist + (clump - 0.5) * 36.0;
                float crestAt = dw - s.len * (gw - 0.5);   // the distance of the crest this point trails (or leads)
                HALF float broken = smoothstep(s.breakAt + 15.0, s.breakAt - 15.0, crestAt);   // the wave has broken: its foam follows the crest back out to the break point
                HALF float burst = (1.0 - smoothstep(0.0, 45.0, abs(dw - s.breakAt + 10.0))) * smoothstep(0.42, 0.5, gw) * (1.0 - smoothstep(0.62, 0.8, gw));
                HALF float bore = broken * smoothstep(0.43, 0.5, gw) * (1.0 - smoothstep(0.54, 0.68, gw));
                HALF float trail = broken * smoothstep(0.56, 0.66, gw) * (1.0 - smoothstep(0.66, 0.95, gw)) * 0.8;
                HALF float feather = (1.0 - broken) * smoothstep(0.47, 0.5, gw) * (1.0 - smoothstep(0.5, 0.53, gw)) * smoothstep(s.breakAt + 120.0, s.breakAt + 20.0, dw);
                // Along the shore the breakers break harder in some stretches than others, and not at all in a few.
                HALF float stretch = smoothstep(0.2, 0.75, textureGrad(uFoamMap, p * 0.0011, dpx * 0.0011, dpy * 0.0011).g);
                HALF float surfFoam = max(max(burst * 1.3, bore * 0.9), max(trail * 1.1, feather * 0.6)) * min(s.size * 1.1, 1.3) * mix(0.275, 1.0, s.brk);
                surfAmount = min(surfFoam * surfZone * (0.525 + 0.725 * stretch) * (0.825 + 0.4 * clump) * 1.65, 0.88);   // capped: the lace shows through even the thickest whitewater
            }
            // At the waterline of an exposed shore a little foam comes in with each wave and wears off before the next (a pond's edge has none: it stood still).
            amount = max(amount, (1.0 - smoothstep(0.0, 4.0, abs(s.dist))) * 0.3 * s.open * (1.0 - sinceCrest) * fade);
            // The swash: its front is dense, the sheet behind it thins out.
            // The swash's front: a line of foam whose width wanders along the shore (a thread here, a broad band there), thinning out at its very
            // edge and broken by the lace, and a thin lace in the sheet behind it.
            if (swash && sheet > 0.0)
            {
                float wander = wNoise(p / 40.0 + 7.3);
                float band = runup * mix(0.04, 0.3, wander * wander);
                HALF float frontFoam = 0.8 * (1.0 - smoothstep(0.0, band, sheet + (b1.g - 0.5) * band)) * smoothstep(0.0, 0.03 + 0.12 * b2.g, sheet);
                surfAmount = max(surfAmount, max(frontFoam, 0.3 * (1.0 - sinceCrest) * smoothstep(0.0, 0.08, sinceCrest) * smoothstep(0.35, 0.75, b1.g)));
            }
            // Foam wears away as it ages: fresh at the break, and the further the wave has run in since (travel, from the break point to the
            // waterline) and the further behind its crest, the more of it is lace with holes (on the swash too: the sheet thins as it recedes).
            HALF float age = clamp(ageS + (0.5 - clump) * 0.5, 0.0, 1.0);
            // Carried by the current; on still water it still wanders a little (half a unit, over about a minute), so standing foam is never frozen.
            vec2 wander = fract(uTime * vec2(10.5, 7.93)) * 6.2832;   // phases of 57 and 76 s (uTime counts 600 s), kept small so they stay precise
            vec2 drift = direction * speed * uTime * 0.2 + vec2(sin(wander.x), cos(wander.y)) * (0.5 * 0.009);
            vec2 driftDx = dFdx(drift), driftDy = dFdy(drift);
            // Blotches (the multi-octave noise at two scales) with the froth's holes in them; the more foam, the lower the threshold. Up close the
            // foam shows its bubbles (B: rings of 0.13 to 0.4 units), lit on their walls and darker inside.
            HALF vec2 a1 = texture(uFoamMap, p * 0.009 + drift).ag, a2 = texture(uFoamMap, p * 0.027 - drift * 1.3).ag;
            if (rw > 0.01)
            {
                // A river's foam: streaks along the current, a thin trace everywhere in it and a white rush in its rapids.
                HALF vec2 r1, r2;
                riverFoam(p, s.flow, s.speed, dpx, dpy, r1, r2);
                a1 = mix(a1, r1, rw); a2 = mix(a2, r2, rw);
                amount = max(amount, rw * (0.02 + 0.55 * rapid));
            }
            HALF float touched = 0.0;
            #ifdef WATER_CONTACT
            HALF float contact = 0.0;
            if (!swash && outside <= 0.0 && dist < ContactFar)
            {
                // No foam through 4 units of water or more, whatever the ray meets (contactFoam): the terrain under it is not read there.
                if (thick >= 0.0 && thick < 4.0) contact = contactFoam(thick, end.y - terrainHeight(end.xz), a1.g);
                touched = max(contact, ripple.a) * (1.0 - smoothstep(ContactFar - ContactFade, ContactFar, dist));
            }
            #endif
            // Every foam pattern is in the world at fixed scales, so zooming never changes its size or shape. Detail finer than a pixel is filtered (the
            // texture's mips), and the finest octave, the bubbles' walls, is faded out by the pixel's footprint rather than the eye's distance.
            HALF float footprint = max(length(dpx), length(dpy));
            HALF float bubbleShow = 1.0 - smoothstep(0.12, 0.3, footprint);
            HALF float bubbles = 0.0;
            if (bubbleShow > 0.0)
                bubbles = textureGrad(uFoamMap, p * 0.06 - drift * 2.0, dpx * 0.06 - driftDx * 2.0, dpy * 0.06 - driftDy * 2.0).b * bubbleShow;
            // The blotches and the froth at two scales (holes of 0.4 to 9 units): organic clusters, holes and dots as the threshold rises, never a line network.
            HALF float pattern = (a1.g * 0.6 + a2.g * 0.4) * 0.8 + (a1.r * 0.4 + a2.r * 0.6) * 0.3 + bubbles * 0.08;
            // Dark and coloured water foams less (a thinner, more broken lace), and the foam takes its colour: white only on clear water, a dirty
            // grey-brown on black water, rust on red.
            amount *= mix(0.7, 1.0, clean);
            // Foam churned up by what moves in the water (a splash, a wake, a rock's surge) is as thick on dark water as on clear: only its colour changes.
            if (uWakeShape.w > 0.0 && outside <= 0.0) touched = max(touched, wakeFoam(vWorld.xz, dFdx(vWorld.xz), dFdy(vWorld.xz)));
            amount = max(amount, touched);
            HALF float foam = smoothstep(0.95 - amount, 1.25 - amount, pattern);
            if (surfAmount > 0.0)
            {
                // Where the foam lies: clumps and blotches of noise in the wave's frame, the holes opening as it ages (its threshold rises). Its texture: the froth at two
                // finer scales, turned against each other, which only shades it, so even the densest whitewater is not a flat white sheet.
                // Streaks along the waves' way: the blotch noise stretched five to one along it.
                vec2 along = s.prop, across = vec2(-s.prop.y, s.prop.x);
                vec2 sk = vec2(0.006, 0.03);
                HALF float streak = textureGrad(uFoamMap, vec2(dot(q, along), dot(q, across)) * sk + 0.13,
                    vec2(dot(dpx, along), dot(dpx, across)) * sk, vec2(dot(dpy, along), dot(dpy, across)) * sk).g;
                HALF float lace = smoothstep(0.15, 0.9, clump) * 0.35 + b1.g * 0.25 + b2.g * 0.15 + streak * 0.25;
                HALF float wear = 0.2 + age * 0.4;   // even fresh whitewater has holes
                HALF float surf = surfAmount * mix(0.7, 1.0, clean);
                // The rims also fray its edges, which stay crisp (a narrow threshold) rather than soft blobs.
                // The froth at fixed world scales (holes of 0.3 to 3.5 units, two scales turned against each other); far away the mips average it.
                HALF float rims = fine;
                HALF float cover = smoothstep(0.95 - surf + wear, 1.03 - surf + wear + 0.05 * age, lace + (rims - 0.3) * 0.35);
                // Inside, the foam's density follows its texture (bubbles, streaks), so even dense whitewater is never a flat white sheet.
                HALF float texture_ = rims * 0.5 + b2.g * 0.25 + streak * 0.25;
                foam = max(foam, min(cover * mix(0.3, 1.2, clamp(texture_, 0.0, 1.0)), 1.0));   // linear, so the filtered (distant) foam keeps the same mean
            }
            foam *= mix(0.8, 0.92, clean);
            // The last two units of water fade into what is behind it (the game's alpha term saturate(depth / 2), on the distance through the
            // water): no line where the surface meets the ground (displaced or not), a rock or a leg. The swash's raised surface lies nearly
            // along the beach, so it fades over half a unit where it meets the sand.
            // Over 2 units along the ray (0.5 for the swash) and 0.6 units of depth (0.2), whichever is longer, so a grazing view of ripples standing out of a thin
            // film does not cut them with a line; smoothstep, so no band shows at either end.
            HALF float edge = thick >= 0.0 ? smoothstep(0.0, 1.0, min(thick / max(swash ? 0.5 : 2.0, thicknessError(dist)), thick * max(toEyeDir.y, 0.02) / (swash ? 0.2 : 0.6))) : 1.0;
            #ifdef WATER_CONTACT
            edge = max(edge, max(contact, ripple.a) * foam);   // the foam stays up to the line it clings to, where the water itself has faded out
            #endif
            // Wet sand, behind the swash and under its front: darker and glossy, drying out until the next wave, faded out over the edge of its band.
            // The sand dries in patches after the backwash (a slow noise sets which patch dries first), and the wet line fades out over a soft band.
            HALF float wet = 0.0;
            if (swash || vRaise.x > 0.0)
            {
                HALF float drying = smoothstep(sinceCrest * 1.3 - 0.3, sinceCrest * 1.3, wNoise(p / 9.0 + 3.7) * 0.6 + wNoise(p / 23.0) * 0.4);
                wet = drying * 0.6 * smoothstep(0.0, 0.5, max(level, wetLevel) - above);
            }

            HALF float gloss = clamp(pb.x, 0.0, 1.0);
            uint wf = uint(uDepthPlanes.w + 0.5);
            #ifdef WATER_NO_SUN_SHADOW
            const bool fShadows = false;
            #else
            bool fShadows = (wf & 1u) != 0u;
            #endif
            #if defined(WATER_PBR)
            const bool fPbr = true;
            #elif defined(WATER_NO_PBR)
            const bool fPbr = false;
            #else
            bool fPbr = (wf & 2u) != 0u;
            #endif
            #if defined(WATER_CLOUDS)
            const bool fClouds = true;
            #elif defined(WATER_NO_CLOUDS)
            const bool fClouds = false;
            #else
            bool fClouds = (wf & 4u) != 0u;
            #endif
            #if defined(WATER_OPT_CAUSTICS)
            const bool fOptCaustics = true;
            #elif defined(WATER_NO_OPT_CAUSTICS)
            const bool fOptCaustics = false;
            #else
            bool fOptCaustics = (wf & 8u) != 0u;
            #endif
            #if defined(WATER_SCUM)
            const bool fScum = true;
            #elif defined(WATER_NO_SCUM)
            const bool fScum = false;
            #else
            bool fScum = (wf & 16u) != 0u;
            #endif
            vec3 l = normalize(uSunDir);
            vec3 glintL = normalize(uGlintDir);
            vec3 h = normalize(glintL + toEyeDir);
            // Sun shadow evaluated once per water pixel (reused for surface lighting, glint, caustics, scum and foam; single kenshiShadow call site).
            #ifdef WATER_NO_SUN_SHADOW
            // The surface shadows off: no cascade lookup in the program; the foam and the scum take the terrain's far shadow alone.
            HALF float sunShadow = uShadowAtlas.w > 0.5 && uShadowOrigin.w > 0.5 ? msTerrain(vWorld, dot(vWorld - uShadowOrigin.xyz, uShadowForward.xyz)) : 1.0;
            #else
            msPlaneSet = true;
            HALF float sunShadow = dist < 8000.0 ? kenshiShadow(vWorld, vec3(0.0, 1.0, 0.0)) : 1.0;
            msPlaneSet = false;
            #endif
            HALF float cloudVis = atmoCloudShadow(vWorld);
            HALF float waterSunVis = (fShadows ? sunShadow : 1.0) * cloudVis;
            float cosv = max(dot(toEyeDir, n), 0.0);
            HALF float schlick = 0.02 + 0.98 * pow(1.0 - cosv, 5.0);
            HALF float far = smoothstep(800.0, 4000.0, dist);
            float spec;
            #if defined(WATER_PBR)
            {
                // GGX sun glint (F0 = 0.02 for water n = 1.333) widened by the normal's screen variance (Tokuyoshi & Kaplanyan) for stable far glints.
                // At night (uGlintSun -> 0), scale down the 10x point-sun boost without hard-flattening the lobe so individual wave crests stay crisp
                // and sparkling against dark troughs instead of clipping into a flat grey or solid-white band.
                float r0 = max(1.0 - gloss, 0.035);
                vec3 dndx = dFdx(n), dndy = dFdy(n);
                float nVar = 0.25 * (dot(dndx, dndx) + dot(dndy, dndy));
                float a2 = clamp(r0 * r0 * r0 * r0 + min(2.0 * nVar, 0.16), 0.0003, 1.0);
                float nl = max(dot(n, glintL), 0.0), nv = max(cosv, 1e-3);
                float nh = clamp(dot(n, h), 0.0, 1.0), lh = clamp(dot(glintL, h), 0.0, 1.0);
                float denom = nh * nh * (a2 - 1.0) + 1.0;
                float D = a2 / (ATMO_PI * max(denom * denom, 1e-6));
                float vis = 0.5 / (nl * sqrt(nv * nv * (1.0 - a2) + a2) + nv * sqrt(nl * nl * (1.0 - a2) + a2));
                float fg = 0.02 + 0.98 * pow(1.0 - lh, 5.0);
                float glintBoost = mix(0.25, 10.0, uGlintSun);
                float rawSpec = nl > 0.0 ? nl * D * vis * fg * ATMO_PI * glintBoost : 0.0;
                spec = mix(rawSpec / (1.0 + rawSpec / 6.0), min(rawSpec, 12.0), uGlintSun);
            }
            #elif defined(WATER_NO_PBR)
            {
                float power = max(exp2(gloss * 11.0 + 1.0) / (1.0 + dist / 6000.0), 12.0);
                float nh = max(dot(n, h), 0.0);
                spec = pow(nh, power) * (power + 8.0) / 25.0 * gloss;
                spec += pow(nh, power * 0.12) * (power * 0.12 + 8.0) / 25.0 * gloss * 0.15 * far * 2.5;
                float lh = clamp(dot(glintL, h), 0.0, 1.0);
                spec *= mix(1.0, 0.04 + 0.96 * exp2((-5.55473 * lh - 6.98316) * lh), uAtmoAltitude.z);
            }
            #else
            if (fPbr)
            {
                float r0 = max(1.0 - gloss, 0.035);
                vec3 dndx = dFdx(n), dndy = dFdy(n);
                float nVar = 0.25 * (dot(dndx, dndx) + dot(dndy, dndy));
                float a2 = clamp(r0 * r0 * r0 * r0 + min(2.0 * nVar, 0.16), 0.0003, 1.0);
                float nl = max(dot(n, glintL), 0.0), nv = max(cosv, 1e-3);
                float nh = clamp(dot(n, h), 0.0, 1.0), lh = clamp(dot(glintL, h), 0.0, 1.0);
                float denom = nh * nh * (a2 - 1.0) + 1.0;
                float D = a2 / (ATMO_PI * max(denom * denom, 1e-6));
                float vis = 0.5 / (nl * sqrt(nv * nv * (1.0 - a2) + a2) + nv * sqrt(nl * nl * (1.0 - a2) + a2));
                float fg = 0.02 + 0.98 * pow(1.0 - lh, 5.0);
                float glintBoost = mix(0.25, 10.0, uGlintSun);
                float rawSpec = nl > 0.0 ? nl * D * vis * fg * ATMO_PI * glintBoost : 0.0;
                spec = mix(rawSpec / (1.0 + rawSpec / 6.0), min(rawSpec, 12.0), uGlintSun);
            }
            else
            {
                float power = max(exp2(gloss * 11.0 + 1.0) / (1.0 + dist / 6000.0), 12.0);
                float nh = max(dot(n, h), 0.0);
                spec = pow(nh, power) * (power + 8.0) / 25.0 * gloss;
                spec += pow(nh, power * 0.12) * (power * 0.12 + 8.0) / 25.0 * gloss * 0.15 * far * 2.5;
                float lh = clamp(dot(glintL, h), 0.0, 1.0);
                spec *= mix(1.0, 0.04 + 0.96 * exp2((-5.55473 * lh - 6.98316) * lh), uAtmoAltitude.z);
            }
            #endif
            // Reflected sky: clamp below-horizon rays to the horizon (avoids SkyX cyan blowup) and read volumetric clouds via atmoSkySeen when on.
            vec3 reflDir = reflect(-toEyeDir, n);
            if (reflDir.y < 0.002) reflDir = normalize(vec3(reflDir.x, 0.002, reflDir.z));
            HALF float mirrorBlend = 0.0;
            HALF vec3 mirrored = vec3(0.0);
            if (uReflect > 0.5)
            {
                vec4 rc = uReflectionViewProjection * vec4(vWorld, 1.0);
                // The waves bend the mirrored scene by about their tilt times how far what they mirror is from them, the land at least as far
                // as the waterline (the game's fixed 60 units showed the shore's edge twice, beside itself). Eased towards 3% of the screen, not
                // cut at 4%: in a low view most of the waves reached the cut, and the land's and the sky's colours lay in hard specks side by side.
                vec2 offset = n.xz * (min(60.0, max(s.dist, 0.0)) / rc.w);
                offset /= 1.0 + length(offset) / 0.03;
                vec2 uv = rc.xy / rc.w * 0.5 + 0.5 + offset;
                uv.y = mix(uv.y, 1.0 - uv.y, uReflectFlip);
                HALF vec2 inside = smoothstep(vec2(0.0), vec2(0.04), uv) * smoothstep(vec2(0.0), vec2(0.04), 1.0 - uv);
                mirrorBlend = rc.w > 0.0 ? inside.x * inside.y : 0.0;
                if (mirrorBlend > 0.0) mirrored = min(textureLod(uReflection, uv, 0.0).rgb, vec3(3.0));
            }
            HALF vec3 reflected;
            if (mirrorBlend >= 0.999)
            {
                // Full mirror coverage: skip atmoSkySeen and evaluate cloudless skyColour only when sun glint is non-zero so hill reflections still mask the streak.
                reflected = mirrored;
                if (spec > 1e-4)
                {
                    const vec3 lum = vec3(0.2126, 0.7152, 0.0722);
                    HALF vec3 skyRef = uAtmoParams.x > 0.5 ? atmoSkyFog(skyColour(reflDir, false)) : skyColour(reflDir, false);
                    spec *= smoothstep(0.5, 0.85, dot(mirrored, lum) / max(dot(skyRef, lum), 1e-4));
                }
            }
            else
            {
                #ifdef WATER_NO_CLOUDS
                reflected = uAtmoParams.x > 0.5 ? atmoSkyFog(skyColour(reflDir, false)) : skyColour(reflDir, false);
                #else
                reflected = fClouds && uAtmoParams.x > 0.5 ? atmoSkySeen(reflDir, vWorld)
                    : (uAtmoParams.x > 0.5 ? atmoSkyFog(skyColour(reflDir, false)) : skyColour(reflDir, false));
                #endif
                if (mirrorBlend > 0.0)
                {
                    // The sun's glint only where the mirror shows sky: where it shows land (darker than the sky the same way), the land hides the
                    // sun, else its streak runs through the hills' reflection. The game multiplies its specular by the reflection's brightness.
                    const vec3 lum = vec3(0.2126, 0.7152, 0.0722);
                    HALF float openSky = smoothstep(0.5, 0.85, dot(mirrored, lum) / max(dot(reflected, lum), 1e-4));
                    spec *= mix(1.0, openSky, mirrorBlend);
                    reflected = mix(reflected, mirrored, mirrorBlend);
                }
            }
            HALF float sunFactor = fPbr ? max(l.y, 0.0) : max(dot(n, l), 0.0);
            HALF vec3 sunBodyLight = sunFactor * uSunColour * 0.6 * (fShadows ? sunShadow * cloudVis : 1.0);
            HALF vec3 skyBodyLight = uSkyZenith * 0.5 + 0.03;
            HALF vec3 light = sunBodyLight + skyBodyLight;
            HALF float overcast = 1.0 - 0.8 * uWeatherWet.y;   // rain: no sun to shine through crests or to focus on the floor
            HALF float deepWater = smoothstep(6.0, 40.0, s.depth);   // over sand, a few units deep, there is nothing to glow
            // The light the water scatters back out of its body, and the light through the crests: with the sun behind a wave its thin top
            // glows in the water's own colour (a faint blue-green only in clear water; stronger the higher the crest and the more the eye looks
            // towards the sun), and not at all in the shallows.
            HALF vec3 body = waterColour * light;
            // The wind waves' swell is higher than this glow's fixed heights over whole stretches of sea (pale blotches from above): none there.
            HALF float crest = 0.0;
            vec2 towardsSun = normalize(l.xz + vec2(1e-5)), looking = normalize(-toEyeDir.xz + vec2(1e-5));
            HALF float back = pow(clamp(dot(looking, towardsSun), 0.0, 1.0), 3.0) * smoothstep(-0.05, 0.2, l.y);
            HALF vec3 crestGlow = (waterColour * 1.2 + vec3(0.02, 0.1, 0.09) * clean) * uSunColour * crest * deepWater * overcast * waterSunVis * (back * 0.7 + 0.04) * (1.0 - 0.6 * toEyeDir.y) * (1.0 - far);
            body += crestGlow;

            // The water's depth along the view: the distance through it to what is behind it (the floor, a rock, a leg), from the depth copy;
            // without one, the slant path down to the terrain's height. The swash: its own thin sheet (the surface is raised over the whole beach
            // and cut back to the run-up here, so its height over the sand is not the water's). The slant path grows to 20 times the depth at
            // grazing angles, so far water reads opaque; the far clarity (uClarity.y) shortens it towards the plain depth.
            float floorDepth = max(0.0, vWorld.y - (waterLean && outside <= 0.0 ? uWaterHeight - s.depth : terrainHeight(p)));
            float hVert = thick >= 0.0 && !swash ? thick * max(toEyeDir.y, 0.05) : (swash ? max(sheet, 0.0) : floorDepth);
            float muV = sqrt(max(1.0 - (1.0 - toEyeDir.y * toEyeDir.y) * 0.5628, 0.437));
            float muL = sqrt(max(1.0 - (1.0 - max(l.y, 0.0) * max(l.y, 0.0)) * 0.5628, 0.437));
            float depth = fPbr ? hVert / pow(muV, 1.0 - uClarity.y)
                : (thick >= 0.0 && !swash ? thick * pow(max(toEyeDir.y, 0.05), uClarity.y)
                    : (swash ? max(sheet, 0.0) : floorDepth) / pow(max(toEyeDir.y, 0.05), 1.0 - uClarity.y));
            if (outside > 0.0) depth = 1e4;
            #if defined(WATER_REFRACT)
            const bool refract = true;
            #elif defined(WATER_NO_REFRACT)
            const bool refract = false;
            #else
            bool refract = uRefract > 0.5;
            #endif
            HALF vec3 under = vec3(0.0);
            HALF vec3 colour;
            #ifndef WATER_NO_REFRACT
            #ifndef WATER_REFRACT
            if (refract)
            #endif
            {
                // Absorption: in clear water red goes first, then green, so the shallows over sand are turquoise and the deep water dark; a
                // strongly coloured biome water (a swamp's olive, a red lake) filters towards its own colour instead.
                HALF vec3 sigma = mix(1.0 + 3.0 * (1.0 - hue), vec3(4.5, 1.6, 1.1), (1.0 - smoothstep(0.15, 0.5, saturation)) * smoothstep(0.06, 0.3, wLuma));
                HALF vec3 kExt = max(pa.w, 0.002) * uClarity.x * sigma;
                HALF float clearFade = 1.0 - smoothstep(uClarity.z, uClarity.z * 1.5, dist);
                #if defined(WATER_PBR)
                // Calibrate Snell-path extinction (~1.45x compensates the shorter refracted slant path so breaking/shallow waves keep volume and
                // colour instead of turning glass-clear) and add slight foam-aeration turbidity in breaking waves.
                HALF float waveTurb = 1.0 + 0.6 * clamp(breaker / max(uShore.w, 0.2), 0.0, 1.0);
                HALF vec3 kPbr = kExt * 1.45 * waveTurb;
                HALF vec3 transmitPbr = exp(-depth * kPbr) * clearFade;
                HALF vec3 tDown = exp(-(hVert / muL) * kPbr * 0.65);
                HALF vec3 underWeight = transmitPbr * tDown;
                #elif defined(WATER_NO_PBR)
                HALF vec3 transmit = exp(-depth * kExt) * clearFade;
                HALF vec3 underWeight = transmit;
                #else
                HALF vec3 transmit = exp(-depth * kExt) * clearFade;
                HALF float waveTurb = 1.0 + 0.6 * clamp(breaker / max(uShore.w, 0.2), 0.0, 1.0);
                HALF vec3 kPbr = kExt * 1.45 * waveTurb;
                HALF vec3 transmitPbr = exp(-depth * kPbr) * clearFade;
                HALF vec3 tDown = fPbr ? exp(-(hVert / muL) * kPbr * 0.65) : vec3(1.0);
                HALF vec3 underWeight = fPbr ? transmitPbr * tDown : transmit;
                #endif
                // Water that lets under a thousandth of the floor's light through shows none of it: its lookups are skipped.
                if (!waterLean || max(underWeight.r, max(underWeight.g, underWeight.b)) > 0.001)
                {
                    // What lies under the water, seen through the waves: the scene copied before the water, its lookup bent by the surface's slope
                    // (less in thin water and far away).
                    vec2 bend = n.xz * 0.06 * clamp(depth / 30.0, 0.0, 1.0) / (1.0 + dist / 600.0);
                    float zHere = uDepthPlanes.z > 0.5 ? depthViewZ(texelFetch(uSceneDepth, ivec2(gl_FragCoord.xy), 0).r, uDepthPlanes.xy) : 0.0;
                    if (zHere > 0.0)
                    {
                        // The bend stays on what this pixel shows: across a silhouette it brought the floor's colour under a leg's thin water, or the leg's under the floor's deep water.
                        ivec2 bent = clamp(ivec2(gl_FragCoord.xy + bend / uScreen), ivec2(0), textureSize(uSceneDepth, 0) - 1);
                        bend *= 1.0 - smoothstep(0.03, 0.1, abs(depthViewZ(texelFetch(uSceneDepth, bent, 0).r, uDepthPlanes.xy) - zHere) / zHere);
                    }
                    under = sceneUnder(gl_FragCoord.xy * uScreen + bend, zHere, dist);
                    // Caustics: optical wave focusing from the wave slopes' Hessian (OpticalCaustics) or dual scrolling cellular textures.
                    // Use the depth-reconstructed seabed hit (end) when available so steep shores do not stretch with camera angle, and fade
                    // horizontal projection on near-vertical submerged banks.
                    float causticDepth = thick >= 0.0 ? max(vWorld.y - end.y, 0.0) : floorDepth;
                    if (!waterLean || (dist < 2500.0 && causticDepth > (fOptCaustics ? 0.8 : 1.5) && l.y > 0.0))
                    {
                        vec2 floorP = thick >= 0.0 ? end.xz : p - toEyeDir.xz / max(toEyeDir.y, 0.05) * floorDepth * 0.75;
                        float slopeFade = smoothstep(0.15, 0.65, bedUp);
                        HALF float caustic;
                        #if defined(WATER_OPT_CAUSTICS)
                        {
                            float focus = opticalCaustic(floorP, causticDepth, l, open, dist);
                            caustic = focus * 0.65 * max(l.y, 0.0) * smoothstep(0.5, 4.0, causticDepth) * exp(-causticDepth / 26.0) * (1.0 - smoothstep(600.0, 2500.0, dist)) * overcast * waterSunVis * slopeFade;
                        }
                        #elif defined(WATER_NO_OPT_CAUSTICS)
                        {
                            float tc = uTime * 30.0;
                            float blur = 1.0 + clamp(causticDepth * 0.15, 0.0, 3.0);
                            float c1 = textureLod(uFoamMap, floorP * 0.011 + vec2(tc * 0.011, tc * 0.006), blur).r;
                            float c2 = textureLod(uFoamMap, mat2(0.8, 0.6, -0.6, 0.8) * floorP * 0.0147 - vec2(tc * 0.008, -tc * 0.01), blur).r;
                            caustic = (c1 * c2 * 0.8 + (c1 + c2) * 0.04) * 0.5 * max(l.y, 0.0) * smoothstep(1.5, 7.0, causticDepth) * exp(-causticDepth / 18.0) * (1.0 - smoothstep(500.0, 2500.0, dist)) * overcast * waterSunVis * slopeFade;
                        }
                        #else
                        if (fOptCaustics)
                        {
                            float focus = opticalCaustic(floorP, causticDepth, l, open, dist);
                            caustic = focus * 0.65 * max(l.y, 0.0) * smoothstep(0.5, 4.0, causticDepth) * exp(-causticDepth / 26.0) * (1.0 - smoothstep(600.0, 2500.0, dist)) * overcast * waterSunVis * slopeFade;
                        }
                        else
                        {
                            float tc = uTime * 30.0;
                            float blur = 1.0 + clamp(causticDepth * 0.15, 0.0, 3.0);
                            float c1 = textureLod(uFoamMap, floorP * 0.011 + vec2(tc * 0.011, tc * 0.006), blur).r;
                            float c2 = textureLod(uFoamMap, mat2(0.8, 0.6, -0.6, 0.8) * floorP * 0.0147 - vec2(tc * 0.008, -tc * 0.01), blur).r;
                            caustic = (c1 * c2 * 0.8 + (c1 + c2) * 0.04) * 0.5 * max(l.y, 0.0) * smoothstep(1.5, 7.0, causticDepth) * exp(-causticDepth / 18.0) * (1.0 - smoothstep(500.0, 2500.0, dist)) * overcast * waterSunVis * slopeFade;
                        }
                        #endif
                        under *= max(1.0 + caustic * uSunColour, vec3(0.25));
                    }
                }
                #if defined(WATER_PBR)
                {
                    float kSun = 1.0 + muV / muL;
                    HALF vec3 inSun = waterColour * sunBodyLight * (1.0 - exp(-depth * kPbr * kSun)) / (0.5 * kSun + 0.5);
                    HALF vec3 inSky = waterColour * skyBodyLight * (1.0 - transmitPbr);
                    colour = mix(under * transmitPbr * tDown + inSun + inSky + crestGlow * (1.0 - transmitPbr), reflected, schlick);
                }
                #elif defined(WATER_NO_PBR)
                colour = mix(under * transmit + body * (1.0 - transmit), reflected, schlick * gloss);
                #else
                if (fPbr)
                {
                    float kSun = 1.0 + muV / muL;
                    HALF vec3 inSun = waterColour * sunBodyLight * (1.0 - exp(-depth * kPbr * kSun)) / (0.5 * kSun + 0.5);
                    HALF vec3 inSky = waterColour * skyBodyLight * (1.0 - transmitPbr);
                    colour = mix(under * transmitPbr * tDown + inSun + inSky + crestGlow * (1.0 - transmitPbr), reflected, schlick);
                }
                else colour = mix(under * transmit + body * (1.0 - transmit), reflected, schlick * gloss);
                #endif
            }
            #ifndef WATER_REFRACT
            else colour = mix(body, reflected, fPbr ? schlick : schlick * gloss);
            #endif
            #else
            colour = mix(body, reflected, fPbr ? schlick : schlick * gloss);
            #endif
            HALF float skyFogVis = uAtmoParams.x > 0.5 ? atmoSkyFogVis() : 1.0;
            HALF float glintWeight = fPbr ? 0.30 : 0.25;
            colour += min(spec, fPbr ? 12.0 : 4.0) * uGlintColour * glintWeight * waterSunVis * skyFogVis * (swash ? 0.25 : 1.0) + pb.y * waterColour;
            #ifndef WATER_NO_SCUM
            vec2 nDx = dFdx(n.xz), nDy = dFdy(n.xz);
            // Biome floating algae and scum (flowmap.b * scumNormal.a, scumAlbedo.a = gloss, per-biome texture array layer in uScumIndex.r).
            // Footprints from the plane's own derivatives: inside these branches implicit ones are undefined along a patch's edge.
            // The repeats per world unit are one biome's own (the index map's), never blended over biomes: times the world position (some 1e5 units)
            // a scale that changes across a border squeezes tens of tiles into it, drawn as stripes along the border.
            if (fScum)
            {
                vec2 mapDx = dpx / (2.0 * uHalfWorld), mapDy = dpy / (2.0 * uHalfWorld);
                float flowB = textureGrad(uFlowMap, map, mapDx, mapDy).b;
                vec4 scIdx = textureGrad(uScumIndex, map, mapDx, mapDy);
                float slot = floor(scIdx.r * 255.0 + 0.5), repeats = scIdx.a * 255.0 / (4.0 * 5000.0);
                if (flowB > 0.01 && slot >= 1.0 && repeats > 0.0)
                {
                    // The biome's weight fades between the map's texels (288 units), as the blend map's own does; the layer is the nearest texel's.
                    vec4 cell = exactCell(vec2(textureSize(uScumIndex, 0)), map);
                    float scumWeight = exactBlend(textureGather(uScumIndex, cell.xy, 1), cell.zw);
                    float layer = slot - 1.0;
                    vec2 scumUv = p * repeats + n.xz * (scIdx.b * 0.12);
                    vec2 scumDx = dpx * repeats + nDx * (scIdx.b * 0.12), scumDy = dpy * repeats + nDy * (scIdx.b * 0.12);
                    vec4 sc = textureGrad(uScumMap, vec3(scumUv, layer), scumDx, scumDy);
                    vec4 snTex = textureGrad(uScumNormal, vec3(scumUv, layer), scumDx, scumDy);
                    HALF float scumMask = clamp(flowB * snTex.a * scumWeight * (1.0 - sea), 0.0, 1.0) * (1.0 - smoothstep(2500.0, 5000.0, dist));
                    if (scumMask > 0.004)
                    {
                        // Kenshi's scum diffuse textures are stored as dark linear values (water.material reads them without sRGB decode).
                        HALF vec3 scAlbedo = sc.rgb;
                        HALF vec3 sn = normalize((snTex.rgb * 2.0 - 1.0).xzy);
                        HALF vec3 scumLit = uAtmoParams.x > 0.5 ? foamLight(scAlbedo, sn, vWorld, sunShadow)
                            : scAlbedo * (max(dot(sn, l), 0.0) * uSunColour * 0.9 * sunShadow + uSkyZenith * 0.8 + 0.04);
                        HALF float scGloss = sc.a;
                        HALF float scFresnel = 0.02 + 0.98 * pow(1.0 - max(dot(toEyeDir, sn), 0.0), 5.0);
                        colour = mix(colour, scumLit + reflected * scFresnel * scGloss * 0.45, scumMask);
                    }
                }
            }
            #endif

            HALF vec3 lipColour = (waterColour * 1.8 + vec3(0.01, 0.04, 0.035) * clean) * (uSunColour * 0.7 * overcast + uSkyZenith * 0.6);
            colour = mix(colour, max(colour, lipColour), lip * 0.35 * near);   // it only brightens: dark water has no light to show through its lip
            colour *= 1.0 - 0.25 * trough * near;

            // Reuse the sun shadow already sampled at the start of main (0 extra shadow taps).
            HALF vec3 foamN = normalize(mix(n, vec3(0.0, 1.0, 0.0), 0.6));   // up, a little tilted by the waves
            HALF float foamShadow = sunShadow;
            HALF vec3 surface = colour, foamColour = vec3(0.0);   // the water before its foam
            if (foam > 0.004)
            {
                HALF vec3 dirt = mix(vec3(0.8), hue, 0.5) * mix(0.42, 0.6, smoothstep(0.02, 0.25, wLuma));
                HALF vec3 foamAlbedo = mix(dirt, vec3(0.72) * mix(vec3(1.0), hue, 0.12), clean);
                // Lit as the land is (the sun through the sun shadows and the biome's ambient map, and the environment light), so it falls
                // into shadow and dims at night and in dark biomes; in the simple sky, by its old formula times the shadow.
                HALF vec3 foamLit = uAtmoParams.x > 0.5 ? foamLight(foamAlbedo, foamN, vWorld, foamShadow)
                    : foamAlbedo * (max(dot(foamN, l), 0.0) * uSunColour * 0.9 * foamShadow + uSkyZenith * 0.8 + 0.04);
                foamColour = foamLit * (0.84 + 0.2 * bubbles);
                colour = mix(colour, foamColour, foam);
            }

            HALF vec3 wetGloss = reflected * schlick * gloss + min(spec, 4.0) * uGlintColour * 0.15 * waterSunVis;
            HALF float a;
            #ifndef WATER_NO_REFRACT
            #ifndef WATER_REFRACT
            if (refract)
            #endif
            {
                // Composited here (the scene behind was copied at half size), over the scene itself where the edge fades.
                a = 1.0;
                if (swash)
                {
                    // The sheet thins into the wet sand at its front, and its foam's leading edge is a few units wide. Wet sand darkens and glosses
                    // the scene under it, scene * (1 - 0.35 wet) + gloss * wet: a blend over the scene at full size (the half-size copy blurred the sand).
                    float f = foam * smoothstep(0.0, 0.05 + 0.25 * b2.g, sheet), front = smoothstep(0.0, 0.3 + 0.6 * b1.g, sheet);
                    a = f + (1.0 - f) * (front + (1.0 - front) * 0.35 * wet);
                    colour = (foamColour * f + (1.0 - f) * (surface * front + (1.0 - front) * wetGloss * wet)) / max(a, 1e-4);
                    a *= edge;
                }
                else if (wet > 0.0)
                {
                    // The sea's last units at the beach fade into the wet sand, not the dry: else a dry strip lay between the water and the wet band.
                    a = edge + (1.0 - edge) * 0.35 * wet;
                    colour = (colour * edge + (1.0 - edge) * wetGloss * wet) / max(a, 1e-4);
                }
                else a *= edge;
            }
            #ifndef WATER_REFRACT
            else
            {
                // Alpha as the game's water from its depth (the swash: its own thin sheet), then the foam over it.
                float fresnel = 1.0 - pow(1.0 - cosv, 2.0);
                a = clamp(1.0 - (dist - uClarity.z) / (uClarity.z * 0.25), 0.0, 1.0);
                a *= mix(1.0, clamp(depth * pa.w * uClarity.x, 0.0, 1.0), fresnel);
                a *= clamp(depth / 2.0, 0.0, 1.0);
                // The lip (only where the water is deep enough for it, else an opaque stroke) is less see-through.
                a = max(a, lip * 0.6 * near);
                // The swash thins out to its edge instead of ending in a line.
                if (swash) a = max(a, 0.3 * smoothstep(0.0, 0.8, sheet));
                a = max(a, foam);
                if (swash && sheet <= 0.0)
                {
                    // Wet sand: darker and glossy, drying out until the next wave.
                    colour = wetGloss;
                    a = wet * 0.45;
                }
                if (swash) a *= edge;
                a = mix(1.0, a, 1.0 - smoothstep(uClarity.z * 0.9, uClarity.z * 1.25, dist));
            }
            #endif
            #else
            {
                float fresnel = 1.0 - pow(1.0 - cosv, 2.0);
                a = clamp(1.0 - (dist - uClarity.z) / (uClarity.z * 0.25), 0.0, 1.0);
                a *= mix(1.0, clamp(depth * pa.w * uClarity.x, 0.0, 1.0), fresnel);
                a *= clamp(depth / 2.0, 0.0, 1.0);
                a = max(a, lip * 0.6 * near);
                if (swash) a = max(a, 0.3 * smoothstep(0.0, 0.8, sheet));
                a = max(a, foam);
                if (swash && sheet <= 0.0)
                {
                    colour = wetGloss;
                    a = wet * 0.45;
                }
                if (swash) a *= edge;
                a = mix(1.0, a, 1.0 - smoothstep(uClarity.z * 0.9, uClarity.z * 1.25, dist));
            }
            #endif

            fragColour = vec4(atmoApplyHaze(colour, uEye, vWorld, true, hazeMul, hazeAdd), a * atmoWaterWeight(dist, uWaterFar));
        }
        """;

    /// <summary>
    /// Fullscreen triangle vertex stage for the underwater pass (<see cref="WaterFeatures.Underwater"/>).
    /// </summary>
    const string UnderwaterVertex = """
        #version 330 core
        void main() { gl_Position = vec4(vec2((gl_VertexID << 1) & 2, gl_VertexID & 2) * 2.0 - 1.0, 0.0, 1.0); }
        """;

    /// <summary>
    /// Underwater view fragment stage (docs/render-water.md "Underwater view"): runs when the eye dips below <see cref="WorldWater.Height"/>.
    /// Reconstructs the scene ray from the copied depth, shades submerged geometry with downward attenuation and optical caustics, shades the
    /// underside of the surface with exact water-to-air Fresnel (Snell's window within 48.6 degrees, total internal reflection outside) and
    /// transmitted sun glitter, and integrates Petzold forward-scattering volumetric shafts along the view ray.
    /// </summary>
    static readonly string UnderwaterFragment = "#version 330 core\n" + TerrainShaders.HeightFunctions + SkyRenderer.SkyFunctions + ThicknessFunctions
        + MeitouMotion + """

        out vec4 fragColour;
        uniform vec3 uEye;
        uniform float uTime;
        uniform vec3 uSunDir;
        uniform vec3 uSunColour;
        uniform vec3 uGlintDir;
        uniform vec3 uGlintColour;
        uniform sampler2D uColourMap;
        uniform sampler2D uFlowMap;
        uniform sampler2D uNormalMap;
        uniform sampler2D uParamsA;
        uniform sampler2D uParamsB;
        uniform sampler2D uRefraction;
        uniform float uReflectFlip;
        uniform vec2 uScreen;
        uniform vec3 uClarity;
        uniform mat4 uInverseViewProjection;

        vec3 sceneUnder(vec2 uv, float zHere)
        {
            if (zHere <= 0.0) return texture(uRefraction, uv).rgb;
            ivec2 size = textureSize(uRefraction, 0);
            vec2 full = vec2(textureSize(uSceneDepth, 0));
            vec2 f = uv * vec2(size) - 0.5;
            ivec2 i0 = ivec2(floor(f));
            vec2 w = f - vec2(i0);
            vec3 sum = vec3(0.0);
            float total = 0.0;
            for (int k = 0; k < 4; k++)
            {
                ivec2 o = ivec2(k & 1, k >> 1);
                ivec2 q = clamp(i0 + o, ivec2(0), size - 1);
                vec4 d = textureGather(uSceneDepth, (vec2(q) * 2.0 + 1.0) / full);
                float rel = 0.0;
                for (int j = 0; j < 4; j++) rel = max(rel, abs(depthViewZ(d[j], uDepthPlanes.xy) - zHere));
                float weight = max((o.x == 1 ? w.x : 1.0 - w.x) * (o.y == 1 ? w.y : 1.0 - w.y), 1e-3) / (rel / zHere + 0.005);
                sum += texelFetch(uRefraction, q, 0).rgb * weight;
                total += weight;
            }
            return sum / total;
        }

        float hgPhase(float cosTheta, float g)
        {
            float g2 = g * g;
            float d = max(1.0 + g2 - 2.0 * g * cosTheta, 1e-3);
            return (1.0 - g2) / (4.0 * ATMO_PI * d * sqrt(d));
        }

        // Exact water-to-air dielectric Fresnel (n = 1.333): 1 at and beyond the critical angle asin(1/n) = 48.6 degrees (total internal reflection).
        float waterToAirFresnel(float cosI)
        {
            const float n = 1.333;
            float sin2T = n * n * max(1.0 - cosI * cosI, 0.0);
            if (sin2T >= 1.0) return 1.0;
            float cosT = sqrt(1.0 - sin2T);
            float rs = (n * cosI - cosT) / max(n * cosI + cosT, 1e-5);
            float rp = (cosI - n * cosT) / max(cosI + n * cosT, 1e-5);
            return clamp(0.5 * (rs * rs + rp * rp), 0.0, 1.0);
        }

        // Actual wavy water surface height at world xz (matches MeitouVertex's band scaling, shore pinning and coastal breaker hump).
        float waveSurfaceY(vec2 p, float dist)
        {
            if (uOcean.w <= 0.0) return uWaterHeight;
            Shore s = shoreAt(p);
            vec4 sea = seaScales(s);
            float fade = 1.0 - smoothstep(uWaveFade.x, uWaveFade.y, dist);
            float spacing = max(dist * 0.012, 0.5);
            vec3 d = (oceanBand(p, spacing, 0, 2) * sea.x + oceanBand(p, spacing, 2, 4) * sea.y) * fade;
            float room = max(0.8 * seaRoom(s) / 0.6, 1.0e-3);
            float y = d.y / sqrt(1.0 + d.y * d.y / (room * room));
            float shoreFade = 1.0 - smoothstep(uWaveFade.z, uWaveFade.w, dist);
            float hump = breakerScale(s) * pow(0.5 - 0.5 * cos(6.2831853 * s.g), 1.5);
            return uWaterHeight + y + hump * shoreFade;
        }

        void main()
        {
            vec2 uv = gl_FragCoord.xy * uScreen;
            vec2 clip = vec2(uv.x * 2.0 - 1.0, uReflectFlip > 0.5 ? 1.0 - uv.y * 2.0 : uv.y * 2.0 - 1.0);
            vec4 farH = uInverseViewProjection * vec4(clip, DEPTH_SKY, 1.0);
            vec3 dir = normalize(farH.xyz / max(abs(farH.w), 1e-6) * sign(farH.w));
            float rawD = uDepthPlanes.z > 0.5 ? texelFetch(uSceneDepth, ivec2(gl_FragCoord.xy), 0).r : DEPTH_SKY;
            bool hitSky = depthIsSky(rawD);
            float tScene = 1.0e6;
            vec3 hitWorld = uEye + dir * 1.0e5;
            if (!hitSky)
            {
                vec4 hitH = uInverseViewProjection * vec4(clip, rawD, 1.0);
                vec3 hitRel = hitH.xyz / hitH.w;
                tScene = length(hitRel);
                hitWorld = uEye + hitRel;
            }

            uint wf = uint(uDepthPlanes.w + 0.5);
            bool fShadows = (wf & 1u) != 0u, fClouds = (wf & 4u) != 0u;
            vec2 eyeMap = clamp((uEye.xz + uHalfWorld) / (2.0 * uHalfWorld), vec2(0.0), vec2(1.0));
            vec4 pa = texture(uParamsA, eyeMap);
            vec4 pb = texture(uParamsB, eyeMap);
            vec3 waterColour = texture(uColourMap, eyeMap).rgb;
            float wLuma = dot(waterColour, vec3(0.299, 0.587, 0.114));
            vec3 hue = waterColour / max(max(waterColour.r, waterColour.g), max(waterColour.b, 1e-3));
            float saturation = 1.0 - min(hue.r, min(hue.g, hue.b));
            vec3 sigma = mix(1.0 + 3.0 * (1.0 - hue), vec3(4.5, 1.6, 1.1), (1.0 - smoothstep(0.15, 0.5, saturation)) * smoothstep(0.06, 0.3, wLuma));
            vec3 kExt = max(pa.w, 0.002) * uClarity.x * sigma;
            // Underwater extinction scaled for submerged viewing (clear oases stay readable past 200 units, lakes 70-140, swamps 30-60).
            vec3 kUw = clamp(kExt * 0.38, vec3(0.0025), vec3(0.065));

            vec3 l = normalize(uSunDir);
            float ly = max(l.y, 0.0);
            float muL = sqrt(max(1.0 - (1.0 - ly * ly) * 0.5628, 0.437));
            vec3 sunWater = normalize(vec3(l.x * 0.7502, muL, l.z * 0.7502));
            float eyeSurfY = waveSurfaceY(uEye.xz, 0.0);
            float eyeDepth = max(eyeSurfY - uEye.y, 0.02);
            float maxAmp = uOcean.w > 0.0 ? clamp((uSwellHeights.x + uSwellHeights.y) * 1.2 + uShore.w * 2.0, 1.5, 160.0) : 0.0;
            float tSurf = 1.0e9;
            bool seesSurface = false;
            float tLimit = min(tScene, 2400.0);
            if (maxAmp > 0.0)
            {
                float tStart = 0.0, tEnd = 0.0;
                if (dir.y > 1e-4)
                {
                    tStart = max(0.0, (uWaterHeight - maxAmp - uEye.y) / dir.y);
                    tEnd = min(tLimit, (uWaterHeight + maxAmp - uEye.y) / dir.y);
                }
                else if (dir.y < -1e-4 && uEye.y > uWaterHeight - maxAmp)
                {
                    tStart = 0.0;
                    tEnd = min(tLimit, (uWaterHeight - maxAmp - uEye.y) / dir.y);
                }
                else if (uEye.y > uWaterHeight - maxAmp)
                {
                    tStart = 0.0;
                    tEnd = min(tLimit, 900.0);
                }

                if (tEnd > tStart)
                {
                    float span = tEnd - tStart;
                    float curve = smoothstep(80.0, 600.0, span);
                    float tPrev = tStart;
                    float fPrev = (uEye.y + dir.y * tPrev) - waveSurfaceY(uEye.xz + dir.xz * tPrev, tPrev);
                    if (fPrev >= 0.0 && dir.y > 0.0)
                    {
                        seesSurface = true;
                        tSurf = max(tPrev, 0.02);
                    }
                    else
                    {
                        const int MarchSteps = 24;
                        for (int i = 1; i <= MarchSteps; i++)
                        {
                            float u = float(i) / float(MarchSteps);
                            float t = tStart + span * mix(u, u * u, curve);
                            float f = (uEye.y + dir.y * t) - waveSurfaceY(uEye.xz + dir.xz * t, t);
                            if (f >= 0.0 && fPrev < 0.0)
                            {
                                float a = tPrev, b = t;
                                for (int k = 0; k < 5; k++)
                                {
                                    float m = 0.5 * (a + b);
                                    float fm = (uEye.y + dir.y * m) - waveSurfaceY(uEye.xz + dir.xz * m, m);
                                    if (fm >= 0.0) b = m; else a = m;
                                }
                                seesSurface = true;
                                tSurf = 0.5 * (a + b);
                                break;
                            }
                            tPrev = t;
                            fPrev = f;
                        }
                    }
                }
            }
            if (!seesSurface && dir.y > 1e-4)
            {
                float tFlat = max(uWaterHeight - uEye.y, 0.02) / dir.y;
                if (tFlat <= tScene)
                {
                    seesSurface = true;
                    tSurf = tFlat;
                }
            }
            float len = seesSurface ? min(tSurf, 4000.0) : min(tScene, 4000.0);
            vec3 baseCol = vec3(0.0);
            // Underwater medium colour preserves deep biome hue without crushing dark lakes to black or washing them grey.
            vec3 uwAlbedo = mix(max(waterColour * 1.65, hue * 0.07), hue * 0.13, 0.35);
            vec3 skyIrrad = uAtmoParams.x > 0.5 ? atmoIrradiance(vec3(0.0, 1.0, 0.0)) * uAtmoLight.w : uSkyZenith;
            vec3 depthAtten = exp(-eyeDepth * kUw * 0.25);
            vec3 uwFog = uwAlbedo * (skyIrrad * 0.55 + uSunColour * ly * 0.40 + 0.025) * depthAtten;
            vec3 viewT = exp(-len * kUw);

            vec3 hitCross = cross(dFdx(hitWorld), dFdy(hitWorld));
            float uwBedUp = dot(hitCross, hitCross) > 1e-12 ? abs(normalize(hitCross).y) : 1.0;
            if (!seesSurface)
            {
                float zHere = !hitSky && uDepthPlanes.z > 0.5 ? depthViewZ(rawD, uDepthPlanes.xy) : 0.0;
                vec3 sceneCol = sceneUnder(uv, zHere);
                float hitDepth = max(uWaterHeight - hitWorld.y, 0.0);
                vec3 surfAbove = vec3(hitWorld.x + l.x / max(l.y, 0.15) * hitDepth * 0.75, uWaterHeight, hitWorld.z + l.z / max(l.y, 0.15) * hitDepth * 0.75);
                float sVis = (fShadows && len < 4000.0 ? kenshiShadow(surfAbove, vec3(0.0, 1.0, 0.0)) : 1.0) * atmoCloudShadow(surfAbove);
                float caustic = 0.0;
                if (uOcean.w > 0.0 && hitDepth > 0.5 && len < 1500.0 && ly > 0.0)
                    caustic = opticalCaustic(hitWorld.xz, hitDepth, l, 0.7, len) * 0.75 * ly * exp(-hitDepth / 36.0) * sVis * smoothstep(0.15, 0.65, uwBedUp);
                baseCol = sceneCol * exp(-(hitDepth / muL) * kUw * 0.55) * max(1.0 + caustic * uSunColour, vec3(0.35)) * viewT;
            }
            else
            {
                vec3 S = uEye + dir * len;
                vec2 slope = vec2(0.0);
                float surfFade = 1.0 - smoothstep(800.0, 2600.0, len);
                if (uOcean.w > 0.0 && surfFade > 0.0)
                {
                    Shore ss = shoreAt(S.xz);
                    vec4 wScales = seaScales(ss);
                    float tile = uOcean.x;
                    for (int c = 0; c < 4; c++)
                    {
                        float band = c < 2 ? wScales.x : wScales.y;
                        float lod = clamp(log2(max(len * 0.0025 * uOcean.w / tile, 1.0)), 0.0, 4.0);
                        slope += textureLod(uOceanSurface, vec3(oceanUv(S.xz, tile), float(c)), lod).xy * band * surfFade;
                        tile /= uOcean.y;
                    }
                }
                vec3 N = normalize(vec3(slope.x, 1.0, slope.y));
                float cosI = clamp(dot(dir, N), 0.0, 1.0);
                float F = waterToAirFresnel(cosI);
                vec3 aboveCol = vec3(0.0);
                if (F < 0.999)
                {
                    vec3 airDir = refract(dir, -N, 1.333);
                    if (airDir.y < 0.002) airDir = normalize(vec3(airDir.x, 0.002, airDir.z));
                    vec3 skyCol = fClouds && uAtmoParams.x > 0.5 ? atmoSkySeen(airDir, S)
                        : (uAtmoParams.x > 0.5 ? atmoSkyFog(skyColour(airDir, false)) : skyColour(airDir, false));
                    if (!hitSky)
                    {
                        vec2 refrUv = clamp(uv + slope * 0.04, vec2(0.0), vec2(1.0));
                        vec3 objAbove = texture(uRefraction, refrUv).rgb;
                        aboveCol = mix(skyCol, objAbove, smoothstep(0.02, 0.25, 1.0 - F));
                    }
                    else aboveCol = skyCol;
                    // Transmitted sun glitter through the rippled Snell window (Walter et al. / GGX transmission lobe).
                    vec3 glDir = normalize(uGlintDir);
                    if (glDir.y > 0.0)
                    {
                        float sVis = (fShadows && len < 4000.0 ? kenshiShadow(S, vec3(0.0, 1.0, 0.0)) : 1.0) * atmoCloudShadow(S);
                        float align = max(dot(airDir, glDir), 0.0);
                        float a2 = clamp(0.006 + 0.04 * (1.0 - dir.y), 0.004, 0.12);
                        float d = (1.0 - align * align) / max(a2, 1e-4) + 1.0;
                        aboveCol += uGlintColour * (1.0 / (d * d)) * 2.2 * sVis;
                    }
                }
                // Total internal reflection outside Snell's window: silvery liquid-mirror underside catching downwelling sky/sun sheen and wave ripples.
                vec3 rippleN = normalize(vec3(-slope.x * 2.4, 1.0, -slope.y * 2.4));
                float rippleCatch = 0.65 + 1.25 * pow(clamp(dot(rippleN, sunWater), 0.0, 1.0), 1.8);
                vec3 silverTint = mix(hue, vec3(0.82, 0.95, 1.0), 0.45);
                float waveSlopeAmt = clamp(length(slope) * 2.2, 0.0, 1.0);
                vec3 sheen = skyIrrad * silverTint * (0.14 + 0.34 * waveSlopeAmt) * depthAtten;
                vec3 reflDown = reflect(dir, -N);
                vec3 underSpec = uSunColour * ly * silverTint * pow(clamp(dot(reflDown, -sunWater), 0.0, 1.0), 10.0) * 0.40 * depthAtten;
                vec3 tirCol = uwFog * rippleCatch + sheen + underSpec;
                baseCol = mix(aboveCol, tirCol, F) * viewT;
            }

            // Volumetric underwater in-scattering with Petzold-style forward phase (double Henyey-Greenstein) and shadowed light shafts.
            float cosS = dot(dir, sunWater);
            float phase = 0.55 * hgPhase(cosS, 0.84) + 0.45 * hgPhase(cosS, 0.30);
            float marchLen = min(len, 650.0);
            float sunVisAvg = 0.0;
            const int Steps = 6;
            for (int i = 0; i < Steps; i++)
            {
                float u = (float(i) + 0.5) / float(Steps);
                float t = marchLen * u * u;
                vec3 q = uEye + dir * t;
                float qDepth = max(uWaterHeight - q.y, 0.0);
                vec3 surfQ = vec3(q.x + l.x / max(l.y, 0.15) * qDepth * 0.75, uWaterHeight, q.z + l.z / max(l.y, 0.15) * qDepth * 0.75);
                float sv = (fShadows ? kenshiShadow(surfQ, vec3(0.0, 1.0, 0.0)) : 1.0) * atmoCloudShadow(surfQ);
                sunVisAvg += sv * exp(-qDepth * 0.008);
            }
            sunVisAvg /= float(Steps);
            vec3 oneMinusT = 1.0 - viewT;
            vec3 inScatterSun = uwAlbedo * uSunColour * ly * sunVisAvg * (0.40 + 2.8 * min(phase, 5.0)) * depthAtten * oneMinusT;
            vec3 inScatterSky = uwAlbedo * (skyIrrad * 0.52 + 0.02) * depthAtten * oneMinusT;
            vec3 glow = pb.y * waterColour * oneMinusT;
            fragColour = vec4(baseCol + inScatterSun + inScatterSky + glow, 1.0);
        }
        """;

    /// <summary>
    /// The Meitou water's fragment stage: the shared functions and <see cref="MeitouBody"/>.
    /// </summary>
    static readonly string MeitouFragment = "#version 330 core\n" + TerrainShaders.HeightFunctions + SkyRenderer.SkyFunctions + ThicknessFunctions
        + MeitouMotion + MeitouBody;

    /// <summary>
    /// The Meitou water's vertex stage with the <c>contactfoam</c> switch's waves.
    /// </summary>
    static string MeitouContactVertex() => NativeVertex(WithContact(MeitouVertex));

    /// <summary>
    /// <paramref name="source"/> with <c>WATER_CONTACT</c> defined.
    /// </summary>
    static string WithContact(string source) => WithDefine(source, "WATER_CONTACT");

    /// <summary>
    /// <paramref name="source"/> with <paramref name="name"/> defined after its version line.
    /// </summary>
    static string WithDefine(string source, string name) => source.Insert(source.IndexOf('\n') + 1, "#define " + name + "\n");

    /// <summary>
    /// The water's own uniforms in the native model: <see cref="ConstantsBlock"/> and the bindless arrays.
    /// </summary>
    static readonly Dictionary<string, string> NativeOwn = new()
    {
        ["uWaterHeight"] = "water.params.x",
        ["uHalfWorld"] = "water.params.y",
        ["uGridStep"] = "water.params.z",
        ["uTime"] = "water.params.w",
        ["uCentre"] = "water.centreExtent.xy",
        ["uExtent"] = "water.centreExtent.z",
        ["uLean"] = "water.centreExtent.w",
        ["uSeaA"] = "water.seaA",
        ["uSeaB"] = "water.seaB",
        ["uSeaColour"] = "water.seaColour.xyz",
        ["uWaterFar"] = "water.seaColour.w",
        ["uSunDir"] = "water.sunDir.xyz",
        ["uGridHeight"] = "water.sunDir.w",
        ["uSunColour"] = "water.sunColour.xyz",
        ["uSeaCalm"] = "water.glintDir.w",
        ["uGlintDir"] = "water.glintDir.xyz",
        ["uGlintColour"] = "water.glintColour.xyz",
        ["uGlintSun"] = "water.glintColour.w",
        ["uOcean"] = "water.ocean",
        ["uShoreRect"] = "water.shoreRect",
        ["uShore"] = "water.shore",
        ["uWaveFade"] = "water.waveFade",
        ["uClarity"] = "water.clarity.xyz",
        ["uScreen"] = "water.screenReflect.xy",
        ["uReflect"] = "water.screenReflect.z",
        ["uReflectFlip"] = "water.clarity.w",
        ["uRefract"] = "water.screenReflect.w",
        ["uReflectionViewProjection"] = "water.reflectionViewProjection",
        ["uSkySun"] = "water.skySun.xyz",
        ["uSkyZenith"] = "water.skyZenith.xyz",
        ["uSkyHorizon"] = "water.skyHorizon.xyz",
        ["uSkySunColour"] = "water.skySunColour.xyz",
        ["uSkyTwilight"] = "water.skySunColour.w",
        ["uCoarseRect"] = "water.coarseRect",
        ["uFineRect"] = "water.fineRect",
        ["uCoarseCells"] = "water.coarseCellsFineBand.xy",
        ["uFineBand"] = "water.coarseCellsFineBand.z",
        ["uHasFine"] = "(water.coarseCellsFineBand.w > 0.5)",
        ["uFineCells"] = "water.fineCells.xy",
        ["uHeightCoarse"] = "textures2D[water.heightCoarse]",
        ["uHeightFine"] = "textures2D[water.heightFine]",
        ["uColourMap"] = "textures2D[water.colourMap]",
        ["uFlowMap"] = "textures2D[water.flowMap]",
        ["uFoamMap"] = "textures2D[water.foamMap]",
        ["uNormalMap"] = "textures2D[water.normalMap]",
        ["uRainMap"] = "textures2D[water.rainMap]",
        ["uParamsA"] = "textures2D[water.paramsA]",
        ["uParamsB"] = "textures2D[water.paramsB]",
        ["uReflection"] = "textures2D[water.reflectionMap]",
        ["uRefraction"] = "textures2D[water.refractionMap]",
        ["uOceanMaps"] = "textures2DArray[water.oceanMap]",
        ["uOceanSurface"] = "textures2DArray[water.oceanSurface]",
        ["uShoreField"] = "textures2D[water.shoreMap]",
        ["uRiverMap"] = "textures2D[water.riverMap]",
        ["uSceneDepth"] = "textures2D[water.sceneDepthMap]",
        ["uDepthPlanes"] = "water.depthPlanes",
        ["uRippleMap"] = "textures2D[water.rippleMap]",
        ["uRippleWindow"] = "water.rippleWindow",
        ["uRippleShape"] = "water.rippleShape",
        ["uWakeMap"] = "textures2D[water.wakeMap]",
        ["uWakeWindow"] = "water.wakeWindow",
        ["uWakeShape"] = "water.wakeShape",
        ["uSwellHeights"] = "water.swellHeights",
        ["uInverseViewProjection"] = "water.inverseViewProjection",
        ["uScumMap"] = "textures2DArray[water.scumMap]",
        ["uScumNormal"] = "textures2DArray[water.scumNormal]",
        ["uScumIndex"] = "textures2D[water.scumIndex]",
    };

    /// <summary>
    /// The uniforms' native forms: the common ones and <see cref="NativeOwn"/>.
    /// </summary>
    static readonly Dictionary<string, string> NativeMap = NativeShaders.Map(NativeOwn);

    /// <summary>
    /// Puts the water constants block after the version line, before the shared text.
    /// </summary>
    static string WithConstants(string source)
    {
        int line = source.IndexOf('\n');
        if (line < 0 || !source.StartsWith("#version", StringComparison.Ordinal))
            throw new InvalidOperationException("WaterRenderer: a native water shader has no #version line");
        return source[..(line + 1)] + ConstantsBlock + source[(line + 1)..];
    }

    /// <summary>
    /// A water vertex shader in the native model (the constants block put in, the uniforms mapped).
    /// </summary>
    static string NativeVertex(string source) => NativeShaders.Port(WithConstants(RenderOrigin.Relative(source)), NativeMap);

    /// <summary>
    /// A water fragment shader in the native model, its albedo for the GI resolve (none).
    /// </summary>
    static string NativeFragment(string source) => Gi.GiResolveShaders.WithAlbedo(NativeShaders.Port(WithConstants(source), NativeMap), none: true);

    #endregion

    #region Construction

    /// <summary>
    /// The native GPU API (phase 8 stage 2: the water makes no GL call; docs/renderer-native.md 8.6).
    /// </summary>
    public IGpuContext Gpu { get; }

    /// <summary>
    /// The game's water quad (<see cref="FaithfulLattice"/>, a triangle strip).
    /// </summary>
    readonly DeviceBuffer _quad;

    /// <summary>
    /// The vertex count of <see cref="_quad"/>.
    /// </summary>
    uint _quadVertices;

    /// <summary>
    /// The Meitou polar grid's vertices and indices (allocated lazily while water is in view or nearby, null inland or in Faithful mode).
    /// </summary>
    DeviceBuffer? _grid, _gridIndices;

    /// <summary>
    /// The grid's index count.
    /// </summary>
    uint _gridIndexCount;

    /// <summary>
    /// The grid's segments round the eye and its rings' radii, nearest first (<see cref="PolarRadii"/>); empty without the Meitou waves.
    /// </summary>
    readonly int _gridSegments;

    /// <summary>
    /// See <see cref="_gridSegments"/>.
    /// </summary>
    readonly double[] _gridRadii = [];

    /// <summary>
    /// Meitou: only the grid's rings and slices the picture can show are drawn (<see cref="DrawGrid"/>). The whole grid is 1.46 million vertices at
    /// 1024 segments, each reading the ocean's maps, whatever the view: 0.33 ms at a town with no water in sight (docs/render-water.md "Grid").
    /// </summary>
    public static bool RingsInView { get; set; } = true;

    /// <summary>
    /// The grid's slices round the eye (<see cref="PolarGrid"/>), each its own run of indices; one when the segments do not divide by it.
    /// </summary>
    const int GridSlices = 16;

    /// <summary>
    /// The ring pairs of a band of the grid's indices (<see cref="PolarGrid"/>): 8 rings are 5 % of their distance from the eye.
    /// </summary>
    internal const int GridBandPairs = 8;

    /// <summary>
    /// The most <see cref="GridReach"/> can be (units), the fixed reach it replaced. The strongest sea (<see cref="WindWaveMaps.MaxSeaWind"/>: a
    /// significant height of about 30 units, 39 with <see cref="OffshoreGrowth"/>) with the strongest breakers (20) and the ripples comes to about 130.
    /// </summary>
    const float MaxGridReach = 200;

    /// <summary>
    /// How far the surface can stand from its undisplaced place now, up, down or sideways (units), twice over: the open waves' significant height
    /// (<see cref="WindWaveMaps.SignificantHeight"/>, raised by <see cref="OffshoreGrowth"/>) with its sideways part (<see cref="WindWaveMaps.Choppiness"/>),
    /// the breakers' largest hump (the shader's <c>breakerScale</c>: the breaker height × 1.92, the largest wave size, × 1.9, the build-up) or
    /// run-up (× 1.92), and the ripples' clamp (4); at most <see cref="MaxGridReach"/>, raised with a rougher sea (<see cref="WaveSet.SeaScale"/>).
    /// </summary>
    float GridReach()
    {
        float ocean = _windWaves is { } wind ? wind.SignificantHeight * MathF.Max(1, wind.Choppiness) * (1 + OffshoreGrowth) : 0;
        var shore = _waves.Shore;
        float breakers = MathF.Max(1.92f * 1.9f * shore.W, 1.92f * shore.Y);
        float most = MaxGridReach * MathF.Max(1, WaveSet.SeaScale);

        return MathF.Min(2 * (ocean + breakers + 4), most);
    }

    /// <summary>
    /// The height the grid's rings are spaced for (the vertex stage's <c>uGridHeight</c>): the eye's over the highest the surface reaches (0 when
    /// within it), so from there on, nowhere nearer the eye than the surface can stand, the rings are as far apart as the grid's step times their
    /// distance to the eye.
    /// </summary>
    float GridHeight(Vector3 eye) => MathF.Max(eye.Y - WorldWater.Height - GridReach(), 0);

    /// <summary>
    /// The water's maps: colour, flow, normal, parameters A and B, rain ripples, foam (Meitou), river and scum index, in the order of
    /// <see cref="WaterProgram.MapNames"/> (null while released inland).
    /// </summary>
    SampledImage[]? _maps;

    /// <summary>
    /// The open sea's two parameter vectors (as the parameter maps').
    /// </summary>
    readonly Vector4 _seaA, _seaB;

    /// <summary>
    /// The open sea's colour.
    /// </summary>
    readonly Vector3 _seaColour;

    /// <summary>
    /// The frame and view constants of both programs.
    /// </summary>
    readonly NativeFrame _frame;

    /// <summary>
    /// The game's water program (the quad).
    /// </summary>
    readonly WaterProgram _faithful;

    /// <summary>
    /// Compile-time specialization key for Meitou water programs (<see cref="_meitouVariants"/>): every global water switch is folded into
    /// <c>#define</c> constants so unused paths (shadows, legacy vs PBR, volumetric reflection clouds, optical vs cellular caustics, scum,
    /// non-refraction fallback, non-lean path) are compiled out rather than costing registers across the whole fragment shader.
    /// </summary>
    readonly record struct MeitouKey(bool Contact, bool Shadows, bool Pbr, bool Clouds, bool OptCaustics, bool Scum, bool Refract, bool Lean);

    /// <summary>
    /// Whether this renderer was built with the Meitou waves enabled.
    /// </summary>
    readonly bool _meitouReady;

    /// <summary>
    /// Compiled Meitou water programs keyed by <see cref="MeitouKey"/>; the active startup variant is compiled at load and any later live switch
    /// compiles on first use.
    /// </summary>
    readonly Dictionary<MeitouKey, WaterProgram> _meitouVariants = [];

    /// <summary>
    /// The fullscreen underwater view program (<see cref="WaterFeatures.Underwater"/>), compiled at startup with the initial Meitou program.
    /// </summary>
    WaterProgram? _underwater;

    /// <summary>
    /// Whether the underwater graphics pipeline has been warmed against the scene's target formats (avoids a PSO compile stall on first dive).
    /// </summary>
    bool _underwaterWarmed;

    /// <summary>
    /// The grid's inputs, for <see cref="_meitouVariants"/>.
    /// </summary>
    LegacyProgram.Attribute?[] _gridInputs = [];

    /// <summary>
    /// The contact ripples (made while the contact foam is on).
    /// </summary>
    WaterRipples? _ripples;

    /// <summary>
    /// The foam a mod's bodies laid (made at the first stamp), and its bindless slot.
    /// </summary>
    WakeField? _wakes;

    /// <summary>
    /// The game hours the ripples last stepped at.
    /// </summary>
    double _rippleHours;

    /// <summary>
    /// The heights the ripples read.
    /// </summary>
    HeightSnapshot? _rippleHeights;

    /// <summary>
    /// The bindless entries of <see cref="_maps"/>.
    /// </summary>
    readonly BindlessTexture[] _mapTextures;

    /// <summary>
    /// The bindless entries of the ocean's maps, the shore field, the reflection, the refraction, the heightmaps, the scene depth copy and the scum arrays.
    /// </summary>
    readonly BindlessTexture _oceanMap, _shoreMap, _reflectionMap, _refractionMap, _heightCoarse, _heightFine, _sceneDepthMap, _rippleMap, _wakeMap, _scumMap, _scumNormal;

    /// <summary>
    /// The one-texel array the ocean's entry reads before its first step (every read is gated on the ocean's size).
    /// </summary>
    readonly GpuTexture _standInArrayTexture;

    /// <summary>
    /// The stand-in array's bindless index.
    /// </summary>
    readonly uint _standInArray;

    /// <summary>
    /// The constants set's layout: one uniform buffer, its offset given at bind.
    /// </summary>
    readonly GpuSetLayout _constantsLayout;

    /// <summary>
    /// The breaking waves' phase and the normals' time, stepped by the game time and the wind.
    /// </summary>
    readonly WaveSet _waves = new();

    /// <summary>
    /// The open waves (null without the Meitou waves).
    /// </summary>
    readonly WindWaveMaps? _windWaves;

    /// <summary>
    /// The bindless entry of <see cref="WindWaveMaps.Surface"/>.
    /// </summary>
    readonly BindlessTexture _oceanSurface;

    /// <summary>
    /// The shore field (null when off).
    /// </summary>
    readonly ShoreField? _shore;

    /// <summary>
    /// The polar grid's spacing over its radius (2π over the segments).
    /// </summary>
    readonly float _gridStep;

    /// <summary>
    /// The constants' alignment in the frame's buffer (the device's, at least 16).
    /// </summary>
    readonly ulong _uniformAlign;

    /// <summary>
    /// The walls the game set (<see cref="Walls"/>).
    /// </summary>
    Func<Vector2, float, IReadOnlyList<(Vector2 A, Vector2 B)>>? _walls;

    /// <summary>
    /// The <c>contactfoam</c> switch's interactive waves, made the first time they are asked for (Meitou water); null otherwise.
    /// </summary>
    public WaterRipples? Ripples =>
        WaterContact.Enabled && Meitou && _meitouReady
            ? _ripples ??= new WaterRipples(Gpu) { Walls = _walls }
            : null;

    /// <summary>
    /// The walls and posts standing in the water round a point (centre, radius: X/Z segments where the buildings' collision cuts the water's
    /// height, read on a worker), which neither the shore waves (<see cref="ShoreTravel"/>) nor the characters' wakes pass. Set by the game, which
    /// knows the buildings.
    /// </summary>
    public Func<Vector2, float, IReadOnlyList<(Vector2 A, Vector2 B)>>? Walls
    {
        get => _walls;
        set
        {
            _walls = value;
            if (_shore is not null) _shore.Walls = value;
            if (_ripples is not null) _ripples.Walls = value;
        }
    }

    /// <summary>
    /// The Meitou program for the current water switches, compiled on first use (the initial startup switches are precompiled in the constructor).
    /// </summary>
    WaterProgram MeitouProgram()
    {
        var key = CurrentMeitouKey();
        if (!_meitouVariants.TryGetValue(key, out var program)) _meitouVariants[key] = program = CreateMeitouProgram(Gpu, key);

        return program;
    }

    /// <summary>
    /// Current specialization key matching the live water feature toggles.
    /// </summary>
    MeitouKey CurrentMeitouKey() => new(WaterContact.Enabled, WaterFeatures.SurfaceShadows, WaterFeatures.PhysicalShading,
        WaterFeatures.CloudReflections, WaterFeatures.OpticalCaustics, WaterFeatures.Scum, Refraction, Lean);

    /// <summary>
    /// Native vertex and fragment GLSL for the given Meitou water feature combination (shared by program creation, precompile and tests).
    /// </summary>
    internal static (string Vertex, string Fragment) MeitouSources(bool contact, bool shadows, bool pbr, bool clouds, bool optCaustics, bool scum,
        bool refract, bool lean)
    {
        string vertex = contact ? MeitouContactVertex() : NativeVertex(MeitouVertex);
        string fragment = contact ? WithContact(MeitouFragment) : MeitouFragment;
        if (!shadows) fragment = WithDefine(fragment, "WATER_NO_SUN_SHADOW");
        fragment = WithDefine(fragment, pbr ? "WATER_PBR" : "WATER_NO_PBR");
        fragment = WithDefine(fragment, clouds ? "WATER_CLOUDS" : "WATER_NO_CLOUDS");
        fragment = WithDefine(fragment, optCaustics ? "WATER_OPT_CAUSTICS" : "WATER_NO_OPT_CAUSTICS");
        fragment = WithDefine(fragment, scum ? "WATER_SCUM" : "WATER_NO_SCUM");
        fragment = WithDefine(fragment, refract ? "WATER_REFRACT" : "WATER_NO_REFRACT");
        fragment = WithDefine(fragment, lean ? "WATER_LEAN" : "WATER_NO_LEAN");

        return (vertex, NativeFragment(fragment));
    }

    /// <summary>
    /// Compiles a specialized Meitou water program for <paramref name="key"/>.
    /// </summary>
    WaterProgram CreateMeitouProgram(IGpuContext gpu, MeitouKey key)
    {
        var (vertex, fragment) = MeitouSources(key.Contact, key.Shadows, key.Pbr, key.Clouds, key.OptCaustics, key.Scum, key.Refract, key.Lean);
        string name = "water meitou" + (key.Contact ? " contact" : "") + (key.Shadows ? "" : " unshadowed");

        return new WaterProgram(gpu, _frame, vertex, fragment, name, PrimitiveType.Triangles, _gridInputs, _constantsLayout);
    }

    /// <summary>
    /// The fullscreen underwater pass program, compiled at startup with <see cref="_meitou"/> (or on demand if recreated).
    /// </summary>
    WaterProgram UnderwaterProgram() => _underwater ??= CreateUnderwaterProgram(Gpu);

    /// <summary>
    /// Compiles the fullscreen underwater view program.
    /// </summary>
    WaterProgram CreateUnderwaterProgram(IGpuContext gpu) => new(gpu, _frame,
        NativeShaders.Port(WithConstants(UnderwaterVertex), NativeMap),
        NativeFragment(UnderwaterFragment), "water underwater", PrimitiveType.Triangles, [], _constantsLayout);

    /// <summary>
    /// The Meitou polar grid: segments round the eye (256 low, 1024 default), rings follow from it. A vertex's spacing is its distance from the eye
    /// times 2 pi over this, and the waves it carries are those that spacing can hold: at 256 (30 pixels a cell at 1080p) the crests a few hundred
    /// units out changed shape as the camera moved.
    /// </summary>
    public const int DefaultGridSegments = 512;

    /// <summary>
    /// Out to this radius the Meitou grid is fine enough for the waves; beyond it the water is flat.
    /// </summary>
    public const float GridDetailRadius = 6000;

    /// <summary>
    /// One native water program: the vertex layout and buffers its one draw needs.
    /// </summary>
    sealed class WaterProgram : IDisposable
    {
        /// <summary>
        /// The water maps' sampler names, in the order of <see cref="_maps"/>.
        /// </summary>
        public static readonly string[] MapNames = ["uColourMap", "uFlowMap", "uNormalMap", "uParamsA", "uParamsB", "uRainMap", "uFoamMap",
            "uRiverMap", "uScumIndex"];

        /// <summary>
        /// The native program.
        /// </summary>
        public readonly ReflectedProgram Program;

        /// <summary>
        /// The vertex layout of its one stream.
        /// </summary>
        public readonly VertexLayout Layout;

        /// <summary>
        /// The vertex buffers by location.
        /// </summary>
        public readonly GpuBufferBinding[] Vertices;

        /// <summary>
        /// The topology (the quad's strip, the grid's triangles).
        /// </summary>
        public readonly PrimitiveType Topology;

        /// <summary>
        /// The program's GPU handle.
        /// </summary>
        public GpuProgram Gpu => Program.P;

        /// <summary>
        /// Makes the native program with the water constants set, its vertex layout and buffers, and checks its samplers against Metal's budget.
        /// </summary>
        public WaterProgram(IGpuContext gpu, NativeFrame frame, string vertex, string fragment, string name, PrimitiveType topology,
            ReadOnlySpan<LegacyProgram.Attribute?> attributes, GpuSetLayout constants)
        {
            Program = new ReflectedProgram(gpu, frame, vertex, fragment, name, FoliageShaders.InstanceLocation, constants);
            Layout = Program.Layout(attributes);
            Vertices = Program.Buffers(attributes, attributes.Length);
            Topology = topology;
            // Every water texture is in the bindless table: the full atmosphere no longer competes for Metal's 16 direct slots.
            if (Program.P.Info.FragmentReflection is { } reflection)
                SamplerBudget.Require(name, reflection.Samplers, NativeShaders.BindlessSet);
        }

        /// <summary>
        /// Frees the program.
        /// </summary>
        public void Dispose() => Program.Dispose();
    }

    /// <summary>
    /// The install, BIOMES index colours and per-biome water parameters kept for live biome patch updates of <c>paramsA</c> and <c>paramsB</c>.
    /// </summary>
    readonly GameInstall _install;

    /// <summary>
    /// BIOMES record ids to index colours for <see cref="FollowBiomes"/>.
    /// </summary>
    readonly IReadOnlyDictionary<string, uint> _biomeColours;

    /// <summary>
    /// Per-biome water parameters by 24-bit index colour for <see cref="FollowBiomes"/>.
    /// </summary>
    readonly Dictionary<uint, BiomeWater> _waterBiomes;

    /// <summary>
    /// Fallback biome water parameters when a colour has no BIOMES entry.
    /// </summary>
    readonly BiomeWater _waterFallback;

    /// <summary>
    /// The biome land currently uploaded to the water parameter maps (null: the files' own).
    /// </summary>
    BiomeLand? _biomeLand;

    /// <summary>
    /// The biome patches last seen by <see cref="FollowBiomes"/>.
    /// </summary>
    MapPatches _biomesSeen = MapPatches.Empty(MapKind.Biome);

    /// <summary>
    /// Background biome derivation for the water parameter maps, or null.
    /// </summary>
    Task<WaterBiomeUpdate>? _biomeJob;

    /// <summary>
    /// Changed water parameter cells ready for upload on the render thread.
    /// </summary>
    sealed record WaterBiomeUpdate(BiomeLand? Land, int Side, List<(int X, int Z, Vector4[] A, Vector4[] B)> Cells);

    /// <summary>
    /// The per-biome scum diffuse and normal/mask 2D texture arrays (null when no active biome scum textures were loaded, or released).
    /// </summary>
    SampledImage? _scumDiffuseArray, _scumNormalArray;

    /// <summary>
    /// CPU water textures and baked biome/river fields kept for lazy GPU upload when water enters view or range.
    /// </summary>
    readonly Source _source;

    /// <summary>
    /// Milliseconds without visible water before heavy GPU water resources are released inland (60 s so looking away from water in a coastal area
    /// never triggers a release/re-upload hitch).
    /// </summary>
    const long WaterIdleMs = 60_000;

    /// <summary>
    /// Background build of the polar grid vertex/index arrays while approaching distant water beyond <see cref="WaveFadeEnd"/>.
    /// </summary>
    Task<(float[] Positions, uint[] Indices)>? _gridBuildTask;

    /// <summary>
    /// Last tick (<see cref="Environment.TickCount64"/>) water maps/grid or open waves were needed.
    /// </summary>
    long _lastWaterWantedMs, _lastOceanWantedMs;

    /// <summary>
    /// Whether <see cref="PrepareFrame"/> has seen at least one frame's <see cref="NearestWater"/> verdict, and the latest camera eye from
    /// <see cref="Track"/> so <see cref="_shore"/> only bakes once water enters view.
    /// </summary>
    bool _nearestWaterKnown;

    /// <summary>
    /// Camera eye passed to <see cref="Track"/> this frame.
    /// </summary>
    Vector3 _trackEye;

    /// <summary>
    /// Makes the ocean and shore field when asked, both programs (the grid with the Meitou waves), the bindless entries and the array stand-in.
    /// Heavy textures, the polar grid and the open waves' textures are allocated lazily when water enters view or range so inland scenes hold zero water VRAM.
    /// </summary>
    WaterRenderer(IGpuContext gpu, GameInstall install, IReadOnlyDictionary<string, uint> biomeColours, Dictionary<uint, BiomeWater> waterBiomes,
        BiomeWater waterFallback, Source source, Vector4 seaA, Vector4 seaB, Vector3 seaColour, int gridSegments, int oceanSize,
        bool meitouWaves, bool shoreField)
    {
        _install = install;
        _biomeColours = biomeColours;
        _waterBiomes = waterBiomes;
        _waterFallback = waterFallback;
        _source = source;
        // The open waves and the shore field are seam-neutral; the faithful water (the quad) simply does not read them.
        _windWaves = meitouWaves ? new WindWaveMaps(gpu, oceanSize) : null;
        _shore = shoreField ? new ShoreField(gpu) : null;
        Meitou = meitouWaves;
        _gridStep = (float)(2 * Math.PI / gridSegments);
        (this._seaA, this._seaB, this._seaColour) = (seaA, seaB, seaColour);
        Gpu = gpu;
        _frame = new NativeFrame(gpu);
        _uniformAlign = Math.Max(gpu.UniformBufferAlign, 16);
        _constantsLayout = GpuSetLayout.Fixed([new GpuSlot(0, GpuSlotKind.UniformBuffer, GpuStage.All, 1, OffsetAtBind: true)]);
        _mapTextures = [.. WaterProgram.MapNames.Select(_ => new BindlessTexture(gpu, BindlessKind.Texture2D))];
        _oceanMap = new BindlessTexture(gpu, BindlessKind.Texture2DArray);
        _oceanSurface = new BindlessTexture(gpu, BindlessKind.Texture2DArray);
        _scumMap = new BindlessTexture(gpu, BindlessKind.Texture2DArray);
        _scumNormal = new BindlessTexture(gpu, BindlessKind.Texture2DArray);
        _shoreMap = new BindlessTexture(gpu, BindlessKind.Texture2D);
        _reflectionMap = new BindlessTexture(gpu, BindlessKind.Texture2D);
        _refractionMap = new BindlessTexture(gpu, BindlessKind.Texture2D);
        _sceneDepthMap = new BindlessTexture(gpu, BindlessKind.Texture2D);
        _rippleMap = new BindlessTexture(gpu, BindlessKind.Texture2D);
        _wakeMap = new BindlessTexture(gpu, BindlessKind.Texture2D);
        _heightCoarse = new BindlessTexture(gpu, BindlessKind.Texture2D);
        _heightFine = new BindlessTexture(gpu, BindlessKind.Texture2D);
        // A valid one-texel array view for the frames before the open waves' first step; the shader gates every read on uOcean.w.
        _standInArrayTexture = gpu.CreateTexture(new TextureDesc(InternalFormat.Rgba8, 1, 1, Layers: 1, Kind: TextureKind.Texture2DArray,
            Use: TextureUse.Sampled | TextureUse.TransferDst, Name: "water array stand-in"));
        _standInArray = gpu.Bindless.Register(BindlessKind.Texture2DArray, new SampledTexture(gpu.Samplers.Get(ClampLinear),
            _standInArrayTexture.View()));

        (_quad, _faithful) = FaithfulWater(gpu);
        if (meitouWaves)
        {
            // Compile the active Meitou variant against _quad's identical Float2 vertex layout; the 44 MB polar grid buffers allocate lazily when
            // near water.
            _meitouReady = true;
            _gridInputs = [QuadAttribute(_quad)];
            var key = CurrentMeitouKey();
            _meitouVariants[key] = CreateMeitouProgram(gpu, key);
            _underwater = CreateUnderwaterProgram(gpu);
            (_gridSegments, _gridRadii) = (gridSegments, PolarRadii(gridSegments));
        }
    }

    /// <summary>
    /// The game's water: its quad's vertex buffer and its program.
    /// </summary>
    (DeviceBuffer Quad, WaterProgram Program) FaithfulWater(IGpuContext gpu)
    {
        float[] corners = FaithfulLattice();
        var quad = DeviceBuffer.Create(gpu, sizeof(float) * (ulong)corners.Length, BufferUse.Vertex, "water quad");
        using (var batch = gpu.Uploads.Begin()) batch.Write(quad, 0, MemoryMarshal.AsBytes(corners.AsSpan()));
        _quadVertices = (uint)(corners.Length / 2);
        LegacyProgram.Attribute?[] quadAttributes = [QuadAttribute(quad)];
        var program = new WaterProgram(gpu, _frame, NativeVertex(Vertex), NativeFragment(Fragment), "water", PrimitiveType.TriangleStrip,
            quadAttributes, _constantsLayout);
        return (quad, program);
    }

    /// <summary>
    /// The halvings of the game's water quad per side from its rim in to the eye: its finest cells are 2^-20 of the half side (a fraction of a unit).
    /// </summary>
    const int LatticeHalvings = 20;

    /// <summary>
    /// The game's water quad as a lattice in its [-1, 1]² space, its lines at ±2^-k (k 0 to <see cref="LatticeHalvings"/>), so no cell is wider than
    /// its distance from the eye: one triangle strip, its rows joined by degenerate triangles. Drawn as four corners round the eye, its two
    /// triangles reached hundreds of thousands of units past the screen and an AMD integrated GPU drew the normal map in screen-aligned blocks
    /// (#2664, docs/render-water.md "Surface and waves").
    /// </summary>
    internal static float[] FaithfulLattice()
    {
        var lines = LatticeLines();
        var strip = new List<float>(lines.Length * lines.Length * 4 + lines.Length * 8);
        for (int row = 0; row + 1 < lines.Length; row++)
        {
            if (row > 0) strip.AddRange([lines[0], lines[row]]);   // the join's second half: this row's first vertex twice
            for (int column = 0; column < lines.Length; column++)
                strip.AddRange([lines[column], lines[row], lines[column], lines[row + 1]]);
            if (row + 2 < lines.Length) strip.AddRange([lines[^1], lines[row + 1]]);   // the join's first half: this row's last vertex twice
        }

        return [.. strip];
    }

    /// <summary>
    /// The lattice's lines on one axis, ascending: -1, -1/2, ... -2^-<see cref="LatticeHalvings"/>, then the same positive.
    /// </summary>
    static float[] LatticeLines()
    {
        var lines = new float[2 * (LatticeHalvings + 1)];
        for (int k = 0; k <= LatticeHalvings; k++)
        {
            float line = MathF.ScaleB(1f, -k);
            lines[k] = -line;
            lines[^(k + 1)] = line;
        }

        return lines;
    }

    /// <summary>
    /// Allocates and uploads the polar grid vertex and index buffers on demand when Meitou water enters view. When water is still far beyond
    /// <see cref="WaveFadeEnd"/> (where wave displacement is zero), the polar grid builds off-thread so crossing from an inland desert to distant
    /// horizon water causes no render-thread stall.
    /// </summary>
    void EnsureGrid()
    {
        if (!Meitou || !_meitouReady || _grid is not null) return;

        bool farOnly = !_eyeUnderwater && float.IsFinite(NearestWater) && NearestWater > WaveFadeEnd;
        if (farOnly)
        {
            if (_gridBuildTask is null)
            {
                int segs = _gridSegments;
                _gridBuildTask = Task.Run(() => PolarGrid(segs));
                return;
            }
            if (!_gridBuildTask.IsCompleted) return;
        }

        (float[] positions, uint[] indices) = _gridBuildTask is not null ? _gridBuildTask.GetAwaiter().GetResult() : PolarGrid(_gridSegments);
        _gridBuildTask = null;

        var grid = DeviceBuffer.Create(Gpu, sizeof(float) * (ulong)positions.Length, BufferUse.Vertex, "water grid");
        var gridIndices = DeviceBuffer.Create(Gpu, sizeof(uint) * (ulong)indices.Length, BufferUse.Index, "water grid indices");
        using (var batch = Gpu.Uploads.Begin())
        {
            batch.Write(grid, 0, MemoryMarshal.AsBytes(positions.AsSpan()));
            batch.Write(gridIndices, 0, MemoryMarshal.AsBytes(indices.AsSpan()));
        }

        (_grid, _gridIndices, _gridIndexCount) = (grid, gridIndices, (uint)indices.Length);
    }

    /// <summary>
    /// Uploads the full-resolution water maps and biome scum arrays from <see cref="_source"/> on demand.
    /// </summary>
    void EnsureMaps()
    {
        if (_maps is not null) return;

        var s = _source;
        SampledImage Rgba(RgbaImage? img, bool repeat, byte[] flat, string name) =>
            img is null ? SampledImage.Rgba8(Gpu, 1, 1, flat, repeat, mipmaps: true, name) : SampledImage.Rgba8(Gpu, img, repeat, mipmaps: repeat,
                name);
        SampledImage riverMap = s.River is { } river
            ? SampledImage.Rgba8(Gpu, s.RiverSize, s.RiverSize, river, repeat: false, mipmaps: false, "water river map")
            : SampledImage.Rgba8(Gpu, 1, 1, [128, 128, 0, 0], repeat: false, mipmaps: false, "water river map");
        SampledImage scumIndexMap = s.ScumIndex is { } scumIndex
            ? SampledImage.Rgba8Nearest(Gpu, s.BlendWidth, s.BlendHeight, scumIndex, "water scum index")
            : SampledImage.Rgba8Nearest(Gpu, 1, 1, [0, 0, 0, 255], "water scum index");
        _scumDiffuseArray = s.ScumDiffuseLayers.Count > 0
            ? SampledImage.Rgba8Array(Gpu, ScumLayerSize, ScumLayerSize, s.ScumDiffuseLayers, repeat: true, mipmaps: true, "water scum diffuse")
            : null;
        _scumNormalArray = s.ScumNormalLayers.Count > 0
            ? SampledImage.Rgba8Array(Gpu, ScumLayerSize, ScumLayerSize, s.ScumNormalLayers, repeat: true, mipmaps: true, "water scum normal")
            : null;
        _maps =
        [
            Rgba(s.Colour, false, [0, 32, 64, 255], "water colour map"),
            Rgba(s.Flow, false, [128, 128, 0, 255], "water flow map"),
            Rgba(s.Normal, true, [128, 255, 128, 255], "water normal map"),
            SampledImage.Rgba32F(Gpu, s.A, s.BlendWidth, s.BlendHeight, "water parameters a"),
            SampledImage.Rgba32F(Gpu, s.B, s.BlendWidth, s.BlendHeight, "water parameters b"),
            Rgba(s.Rain, true, [0, 0, 0, 0], "water rain ripples"),
            SampledImage.Rgba8(Gpu, WaterFoam.Size, WaterFoam.Size, s.Foam, repeat: true, mipmaps: true, "water foam"),
            riverMap,
            scumIndexMap,
        ];
    }

    /// <summary>
    /// Releases the polar grid buffers when inland or switched to Faithful mode.
    /// </summary>
    void ReleaseGrid()
    {
        _gridBuildTask = null;
        _grid?.Dispose();
        _gridIndices?.Dispose();
        (_grid, _gridIndices, _gridIndexCount) = (null, null, 0);
    }

    /// <summary>
    /// Releases heavy GPU water textures, polar grid, the open waves' textures and spare shore fields when inland with no water in view or nearby.
    /// </summary>
    void ReleaseHeavyResources()
    {
        if (_maps is not null)
        {
            foreach (var bt in _mapTextures) bt.Clear();
            foreach (var t in _maps) t.Dispose();
            _maps = null;
        }

        if (_scumDiffuseArray is not null)
        {
            _scumMap.Clear();
            _scumDiffuseArray.Dispose();
            _scumDiffuseArray = null;
        }

        if (_scumNormalArray is not null)
        {
            _scumNormal.Clear();
            _scumNormalArray.Dispose();
            _scumNormalArray = null;
        }

        ReleaseGrid();
        ReleaseOcean();
        _shoreMap.Clear();
        _shore?.ReleaseGpu();
    }

    /// <summary>
    /// Logs the ocean's and the shore's costs and frees the programs, buffers, entries, maps and captures.
    /// </summary>
    public void Dispose()
    {
        if (_windWaves is { Steps: > 0 } wind)
        {
            Console.WriteLine(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"water     wind waves: {wind.Steps} steps ({wind.Size}²), cpu ms per step {wind.StepTicks * 1000.0 / Stopwatch.Frequency / wind.Steps:F3}"));
        }
        if (_shore is { } field)
        {
            Console.WriteLine(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"water     shore bake {field.LastBakeMs:F0} ms, {field.UploadedFields} fields uploaded and " +
                $"{field.UniformFields} uniform (one texel)"));
        }
        _faithful.Dispose();
        foreach (var variant in _meitouVariants.Values) variant.Dispose();
        _underwater?.Dispose();
        _frame.Dispose();
        _quad.Dispose();
        _grid?.Dispose();
        _gridIndices?.Dispose();
        foreach (var t in _mapTextures) t.Dispose();
        _oceanMap.Dispose();
        _oceanSurface.Dispose();
        _scumMap.Dispose();
        _scumNormal.Dispose();
        _scumDiffuseArray?.Dispose();
        _scumNormalArray?.Dispose();
        _shoreMap.Dispose();
        _reflectionMap.Dispose();
        _refractionMap.Dispose();
        _sceneDepthMap.Dispose();
        _rippleMap.Dispose();
        _wakeMap.Dispose();
        _wakes?.Dispose();
        _ripples?.Dispose();
        _heightCoarse.Dispose();
        _heightFine.Dispose();
        Gpu.Bindless.Free(BindlessKind.Texture2DArray, _standInArray);
        _standInArrayTexture.Dispose();
        if (_maps is not null) foreach (var t in _maps) t.Dispose();
        _windWaves?.Dispose();
        _shore?.Dispose();
        _refraction?.Dispose();
        _sceneDepthCopy?.Dispose();
    }

    /// <summary>
    /// The quad's only vertex input, location 0: two floats, 8 bytes apart (the GL vertex array's
    /// <c>VertexAttribPointer(0, 2, FLOAT, false, 8, 0)</c>); no element buffer.
    /// </summary>
    internal static LegacyProgram.Attribute QuadAttribute(DeviceBuffer quad) =>
        new(new GpuBufferBinding(quad.Handle, 0), GlConventions.VertexFormat(GlEnum.Float, 2, false, false), 8, false);

    /// <summary>
    /// The Meitou water's mesh: a centre vertex and rings round it whose spacing grows with the radius (as fine across as along, from
    /// 1 unit out to <see cref="GridDetailRadius"/>), then one ring marked to reach the plane's extent. Offsets from the eye, triangle list,
    /// counter-clockwise from above.
    /// </summary>
    internal static (float[] Positions, uint[] Indices) PolarGrid(int segments)
    {
        var radii = PolarRadii(segments);
        var positions = new float[(1 + radii.Length * segments) * 2];
        for (int ring = 0; ring < radii.Length; ring++)
            for (int s = 0; s < segments; s++)
            {
                double a = 2 * Math.PI * s / segments;
                int i = 1 + ring * segments + s;
                positions[i * 2] = (float)(Math.Cos(a) * radii[ring]);
                positions[i * 2 + 1] = (float)(Math.Sin(a) * radii[ring]);
            }
        var indices = new List<uint>(segments * 3 + (radii.Length - 1) * segments * 6);
        uint V(int ring, int s) => (uint)(1 + ring * segments + (s % segments));
        int slices = Slices(segments), wide = segments / slices;

        // Band by band from the farthest in, GridBandPairs ring pairs each; in a band slice by slice, a slice's rings far first; the eye's fan
        // last, slice by slice. The water writes no depth, so where a displaced crest stands in front of water further out the nearer triangle
        // must come later to cover it (drawn near first, the water behind a wave showed through it). The waves also move the surface sideways,
        // across the slices' borders, so a slice cannot be drawn whole before the next (the far water of one covered the near crests of the
        // other: light patches in columns towards the horizon): only within a band, a twentieth of its distance deep, do the slices follow
        // one another.
        int pairs = radii.Length - 1;
        for (int top = pairs - 1; top >= 0; top -= GridBandPairs)
            for (int slice = 0; slice < slices; slice++)
            {
                int s0 = slice * wide, s1 = s0 + wide;
                for (int ring = top; ring > top - GridBandPairs && ring >= 0; ring--)
                    for (int s = s0; s < s1; s++)
                        indices.AddRange([V(ring, s), V(ring, s + 1), V(ring + 1, s + 1), V(ring, s), V(ring + 1, s + 1), V(ring + 1, s)]);
            }

        for (int s = 0; s < segments; s++) indices.AddRange([0u, V(0, s + 1), V(0, s)]);

        return (positions, indices.ToArray());
    }

    /// <summary>
    /// The slices <see cref="PolarGrid"/> cuts <paramref name="segments"/> into: <see cref="GridSlices"/>, or one when they do not divide by it.
    /// </summary>
    static int Slices(int segments) => segments % GridSlices == 0 ? GridSlices : 1;

    /// <summary>
    /// The polar grid's ring radii, nearest first: from 1 unit, each 1 + 2 pi / segments times the last, out to <see cref="GridDetailRadius"/>,
    /// then the outer ring's mark (the vertex shader scales it to the plane's extent).
    /// </summary>
    internal static double[] PolarRadii(int segments)
    {
        double q = 1 + 2 * Math.PI / segments;
        var radii = new List<double>();
        for (double r = 1; r < GridDetailRadius; r *= q) radii.Add(r);
        radii.Add(GridDetailRadius);
        radii.Add(1e6);
        return [.. radii];
    }

    /// <summary>
    /// Where a view's picture can show the grid (<see cref="GridInView"/>): the ground distances between which its rays cross the slab the surface
    /// stays in, <paramref name="Reach"/> its half-height, and the rays' directions round the eye (radians from +x towards +z, as the grid's
    /// angles run): within <paramref name="Half"/> of <paramref name="Centre"/>, π when all round.
    /// </summary>
    readonly record struct GridWindow(double Near, double Far, double Reach, double Centre, double Half);

    /// <summary>
    /// Draws the grid's runs of indices the view can show (all of it with <see cref="RingsInView"/> off): in each slice the rings between the
    /// window's distances (<see cref="GridInView"/>); a slice beside the window only out to where the surface's sideways reach can bring it in.
    /// </summary>
    void DrawGrid(IGpuCommandList cmd, Matrix4x4 relativeViewProjection, Vector3 eye, float extent)
    {
        var window = RingsInView && _gridRadii.Length >= 2 ? GridInView(relativeViewProjection, eye) : null;
        if (window is not { } w)
        {
            cmd.DrawIndexed(_gridIndexCount, firstIndex: 0);
            return;
        }

        // The distances in the grid's radii (GridHeight): r - h² / 4r = d at r = (d + sqrt(d² + h²)) / 2; the rings within h / 2 meet at the foot.
        double h = GridHeight(eye);
        double GridRadius(double d) => double.IsPositiveInfinity(d) ? d : (d + Math.Sqrt(d * d + h * h)) / 2;
        double near = Math.Max(GridRadius(w.Near), h / 2), outer = GridRadius(extent);

        int slices = Slices(_gridSegments), wide = _gridSegments / slices;
        Span<(int Lo, int Hi, bool Fan)> rings = stackalloc (int, int, bool)[slices];
        for (int slice = 0; slice < slices; slice++)
            rings[slice] = SliceRings(near, GridRadius(SliceFar(w, slice, slices)), outer);

        DrawBands(cmd, rings, wide);
    }

    /// <summary>
    /// Draws the ring pairs <paramref name="rings"/> gives for each slice in the order of the grid's indices (<see cref="PolarGrid"/>): band by
    /// band from the farthest, then the fans; runs of indices that follow one another go in one draw.
    /// </summary>
    void DrawBands(IGpuCommandList cmd, ReadOnlySpan<(int Lo, int Hi, bool Fan)> rings, int wide)
    {
        int pairs = _gridRadii.Length - 1, slices = rings.Length;
        uint perPair = 6 * (uint)wide, first = 0, count = 0;
        void Add(uint from, uint length)
        {
            if (count > 0 && first + count != from)
            {
                cmd.DrawIndexed(count, firstIndex: first);
                count = 0;
            }

            if (count == 0) first = from;
            count += length;
        }

        for (int top = pairs - 1; top >= 0; top -= GridBandPairs)
        {
            int bottom = Math.Max(top - GridBandPairs + 1, 0);
            uint bandStart = perPair * (uint)slices * (uint)(pairs - 1 - top), sliceBlock = perPair * (uint)(top - bottom + 1);
            for (int slice = 0; slice < slices; slice++)
            {
                int hi = Math.Min(rings[slice].Hi, top), lo = Math.Max(rings[slice].Lo, bottom);
                if (hi >= lo) Add(bandStart + sliceBlock * (uint)slice + perPair * (uint)(top - hi), perPair * (uint)(hi - lo + 1));
            }
        }

        uint fans = perPair * (uint)slices * (uint)pairs, fan = 3 * (uint)wide;
        for (int slice = 0; slice < slices; slice++)
            if (rings[slice].Fan) Add(fans + fan * (uint)slice, fan);

        if (count > 0) cmd.DrawIndexed(count, firstIndex: first);
    }

    /// <summary>
    /// The view's window on the grid (<see cref="GridWindow"/>); null for the whole grid: the eye at or under the level, or the matrix cannot be
    /// inverted. A ray going down by angle a meets depth h under the eye at h / tan a from the point under the eye: the steepest ray of the
    /// picture gives the nearest distance, the flattest the farthest (none when it does not go down; no ray going down: Near above Far). With
    /// the eye within the slab a crest can rise to it, so there is no nearest distance, but the directions round the eye still bound the slices.
    /// </summary>
    GridWindow? GridInView(Matrix4x4 relativeViewProjection, Vector3 eye)
    {
        float depth = eye.Y - WorldWater.Height, reach = GridReach();
        Span<Vector3> corners = stackalloc Vector3[4];
        if (depth <= 0 || !CornerRays(relativeViewProjection, corners)) return null;

        float steepest = MostAlong(corners, -Vector3.UnitY), flattest = -MostAlong(corners, Vector3.UnitY);
        if (!float.IsFinite(steepest) || !float.IsFinite(flattest)) return null;
        bool inSlab = depth <= reach;
        if (steepest <= 0 && !inSlab) return new GridWindow(1, 0, reach, 0, Math.PI);   // no ray goes down: the slab is under the eye

        double near = steepest >= 1 || inSlab ? 0 : (depth - reach) * Math.Sqrt(1 - (double)steepest * steepest) / steepest - reach;
        double far = flattest <= 0 ? double.PositiveInfinity : (depth + reach) * Math.Sqrt(1 - (double)flattest * flattest) / flattest + reach;
        var (centre, half) = steepest >= 1 || flattest <= -1 ? (0.0, Math.PI) : Around(corners);

        return new GridWindow(near, far, reach, centre, half);
    }

    /// <summary>
    /// The picture's corner rays, a twentieth wider than it (the jitter, and a margin), unit directions from the eye: each from two points of its
    /// line, so what the matrix has left of the eye's place cancels. False when the matrix cannot be inverted or a ray is not finite.
    /// </summary>
    static bool CornerRays(Matrix4x4 relativeViewProjection, Span<Vector3> corners)
    {
        if (!Matrix4x4.Invert(relativeViewProjection, out var inverse)) return false;

        ReadOnlySpan<float> xs = [-1.05f, 1.05f, 1.05f, -1.05f], ys = [-1.05f, -1.05f, 1.05f, 1.05f];
        for (int i = 0; i < 4; i++)
        {
            var a = Vector4.Transform(new Vector4(xs[i], ys[i], 0.25f, 1), inverse);
            var b = Vector4.Transform(new Vector4(xs[i], ys[i], 0.75f, 1), inverse);
            if (!(MathF.Abs(a.W) > 1e-20f) || !(MathF.Abs(b.W) > 1e-20f)) return false;
            Vector3 pa = new Vector3(a.X, a.Y, a.Z) / a.W, pb = new Vector3(b.X, b.Y, b.Z) / b.W, along = pb - pa;
            float length = along.Length();
            if (!(length > 1e-9f) || !float.IsFinite(length)) return false;
            corners[i] = Vector3.Dot(along, pa + pb) < 0 ? -along / length : along / length;
        }

        return true;
    }

    /// <summary>
    /// The directions round the eye of the cone between four rays that holds neither straight down nor up: its centre and half-width (π when a ray
    /// is near vertical, or the spread reaches half a turn). Along an edge between two rays the direction round the eye runs one way, so the rays'
    /// own are the extremes; measured from the cone's axis, which lies inside.
    /// </summary>
    static (double Centre, double Half) Around(ReadOnlySpan<Vector3> rays)
    {
        var axis = rays[0] + rays[1] + rays[2] + rays[3];
        double centre = Math.Atan2(axis.Z, axis.X), lo = 0, hi = 0;
        foreach (var ray in rays)
        {
            if (!(ray.X * ray.X + ray.Z * ray.Z > 1e-8f)) return (0, Math.PI);
            double d = Math.IEEERemainder(Math.Atan2(ray.Z, ray.X) - centre, 2 * Math.PI);
            (lo, hi) = (Math.Min(lo, d), Math.Max(hi, d));
        }

        return hi - lo >= Math.PI ? (0, Math.PI) : (centre + (lo + hi) / 2, (hi - lo) / 2);
    }

    /// <summary>
    /// How far out <paramref name="slice"/> of <paramref name="slices"/> is drawn: to the window's far distance where its directions meet the
    /// window's; beside it, by an angle g, a point at distance r is r sin g from the window's edge, so only out to the reach / sin g (the reach
    /// beyond a quarter turn) can a wave bring it in.
    /// </summary>
    static double SliceFar(GridWindow w, int slice, int slices)
    {
        if (w.Half >= Math.PI) return w.Far;

        double half = Math.PI / slices, centre = (2 * slice + 1) * half;
        double gap = Math.Abs(Math.IEEERemainder(centre - w.Centre, 2 * Math.PI)) - half - w.Half;
        if (gap <= 0) return w.Far;

        return Math.Min(w.Far, gap >= Math.PI / 2 ? w.Reach : w.Reach / Math.Sin(gap));
    }

    /// <summary>
    /// A slice's ring pairs (the lowest and the highest; none: the highest below the lowest) between grid radii <paramref name="near"/> and
    /// <paramref name="far"/>, the outer ring at <paramref name="extent"/>, and whether the eye's fan is drawn: with the nearest pair, or alone
    /// when the eye's ring is within reach. A ring pair holds a point at ground distance d only if its outer ring is at least that far and its
    /// inner one no farther, to within a segment's sag (a 50th is far more).
    /// </summary>
    (int Lo, int Hi, bool Fan) SliceRings(double near, double far, double extent)
    {
        near *= 0.98;
        far *= 1.02;
        int rings = _gridRadii.Length, pairs = rings - 1, lo = pairs, hi = -1;
        for (int k = 0; k < pairs; k++)
        {
            double inner = _gridRadii[k], outer = k + 1 == rings - 1 ? Math.Max(extent, GridDetailRadius) : _gridRadii[k + 1];
            if (outer < near || inner > far) continue;
            lo = Math.Min(lo, k);
            hi = Math.Max(hi, k);
        }

        bool fan = _gridRadii[0] >= near && near <= far;
        return (lo, hi, fan && (hi < lo || lo == 0));
    }

    /// <summary>
    /// The largest <paramref name="n"/> · d over the unit directions d of the cone between four rays given in order round it (1 when the cone
    /// holds n): at a ray, or on a face where n's projection onto the face's plane falls between the face's two rays.
    /// </summary>
    static float MostAlong(ReadOnlySpan<Vector3> rays, Vector3 n)
    {
        var axis = rays[0] + rays[1] + rays[2] + rays[3];
        bool inside = true;
        float best = -1;
        for (int i = 0; i < 4; i++)
        {
            Vector3 a = rays[i], b = rays[(i + 1) & 3];
            best = MathF.Max(best, Vector3.Dot(n, a));
            var across = Vector3.Cross(a, b);
            float size = across.Length();
            if (!(size > 1e-9f)) return float.NaN;
            var inward = Vector3.Dot(across, axis) < 0 ? -across / size : across / size;
            float side = Vector3.Dot(n, inward);
            if (side < 0) inside = false;
            var onFace = n - side * inward;
            if (Vector3.Dot(Vector3.Cross(a, onFace), across) >= 0 && Vector3.Dot(Vector3.Cross(onFace, b), across) >= 0)
                best = MathF.Max(best, onFace.Length());
        }
        return inside ? 1 : best;
    }

    #endregion

    #region Sources

    /// <summary>
    /// Side length of each layer in the per-biome floating scum texture arrays (<see cref="_scumDiffuseArray"/>, <see cref="_scumNormalArray"/>).
    /// </summary>
    const int ScumLayerSize = 512;

    /// <summary>
    /// What <see cref="Create"/> reads and works out on the CPU (about 1.5 s at a cold start): the colour, flow, normal and rain maps, the biome
    /// water parameters baked per blend-map pixel, the open sea, the river flow map baked from the world's heights and the foam. Made by <see
    /// cref="Prepare"/> on any thread.
    /// </summary>
    public sealed class Source
    {
        /// <summary>
        /// The colour, flow, normal and rain ripple images (null when not found).
        /// </summary>
        internal RgbaImage? Colour, Flow, Normal, Rain;

        /// <summary>
        /// Per-biome active scum diffuse and normal/mask layers resized to <see cref="ScumLayerSize"/>, plus the baked per-pixel scum index map.
        /// </summary>
        internal List<byte[]> ScumDiffuseLayers = [], ScumNormalLayers = [];

        /// <summary>
        /// Per-blend-pixel RGBA8 scum lookup: R = 1-based layer (0 none), G = active scum biome weight, B = scum distortion, A = scale × 4.
        /// </summary>
        internal byte[]? ScumIndex;

        /// <summary>
        /// The biome water parameters baked per blend-map pixel (A and B).
        /// </summary>
        internal Vector4[] A = [], B = [];

        /// <summary>
        /// The blend map's size, and the river map's side.
        /// </summary>
        internal int BlendWidth, BlendHeight, RiverSize;

        /// <summary>
        /// The open sea's parameters and colour.
        /// </summary>
        internal (Vector4 A, Vector4 B, Vector3 Colour) Sea;

        /// <summary>
        /// The river flow map baked from the world's heights (null: none).
        /// </summary>
        internal byte[]? River;

        /// <summary>
        /// The foam lace (<see cref="WaterFoam"/>).
        /// </summary>
        internal byte[] Foam = [];

        /// <summary>
        /// The biome water parameters by index colour and the fallback biome, kept for live biome patches.
        /// </summary>
        internal Dictionary<uint, BiomeWater> Water = [];

        /// <summary>
        /// Fallback biome water parameters when a colour has no BIOMES entry.
        /// </summary>
        internal BiomeWater? Fallback;

        /// <summary>
        /// Warnings for the log (missing files).
        /// </summary>
        internal readonly List<string> Messages = [];
    }

    /// <summary>
    /// The first water parameter vector (scale X, scale Y, invStrength, invOpacity) for <paramref name="w"/>.
    /// </summary>
    static Vector4 ParamsAOf(BiomeWater w) => new(w.Scale.X, w.Scale.Y, w.InvStrength, w.InvOpacity);

    /// <summary>
    /// The second water parameter vector (gloss, glow, distortion, 0). The scum's scale is in the scum index map: it cannot be blended.
    /// </summary>
    static Vector4 ParamsBOf(BiomeWater w) => new(w.Gloss, w.Glow, w.Distortion.X, 0);

    /// <summary>
    /// The CPU part of <see cref="Create"/>, on any thread (it makes no GPU resource).
    /// </summary>
    public static Source Prepare(GameInstall install, GameDatabase db, AssetLocator assets, ushort[]? coarseHeights = null)
    {
        var s = new Source { Colour = LoadFile(BiomeWater.ColourMapPath(install)), Flow = Load(install, WorldWater.FlowMap) };
        var normalPath = assets.Find("water.png");
        s.Normal = normalPath is not null ? TextureLoader.LoadFile(normalPath, allMips: false).Levels[0] : null;
        var rainPath = assets.Find("rain-ripples.png");
        s.Rain = rainPath is not null ? TextureLoader.LoadFile(rainPath, allMips: false).Levels[0] : null;
        if (s.Normal is null) s.Messages.Add("water.png not found: flat water");
        if (s.Rain is null) s.Messages.Add("rain-ripples.png not found: no rain ripples");

        // Biome water parameters and per-biome floating scum layers baked per blend-map pixel.
        var info = BlendInfoFile.Open(install);
        var water = BiomeWater.ByIndex(db);
        var scumSlots = LoadScumLayers(install, assets, water, s.ScumDiffuseLayers, s.ScumNormalLayers);
        if (s.ScumDiffuseLayers.Count > 0)
            Console.WriteLine($"water     scum: {s.ScumDiffuseLayers.Count} biome layer(s) ({ScumLayerSize}²)");
        var blend = TextureLoader.LoadImage(File.ReadAllBytes(TerrainMaps.BlendMapPath(install)));
        var fallback = BiomeWater.FromRecord(db.OfType(Data.Fcs.FcsRecordType.Biomes).First());
        s.Water = water;
        s.Fallback = fallback;
        (s.BlendWidth, s.BlendHeight) = (blend.Width, blend.Height);
        s.A = BiomeField.Bake(info, blend.Width, blend.Height, blend.Pixels,
            c => water.TryGetValue(c, out var w) ? ParamsAOf(w) : null, ParamsAOf(fallback));
        s.B = BiomeField.Bake(info, blend.Width, blend.Height, blend.Pixels,
            c => water.TryGetValue(c, out var w) ? ParamsBOf(w) : null, ParamsBOf(fallback));
        if (scumSlots.Count > 0)
            s.ScumIndex = BakeScumIndex(info, blend.Width, blend.Height, blend.Pixels, water, scumSlots);

        s.Sea = OpenSea(s.A, s.B, blend.Width, blend.Height, s.Colour);
        Console.WriteLine($"sea       open-sea water: scale {s.Sea.A.X * 5000:0.#}, {s.Sea.A.Y * 5000:0.#}, gloss {s.Sea.B.X:0.##}, " +
            $"colour {s.Sea.Colour.X:0.##} {s.Sea.Colour.Y:0.##} {s.Sea.Colour.Z:0.##}");
        // The river map: baked from the whole-world heights at the flow map's size (the game's flow map does not follow the rivers); none without them.
        var riverWatch = System.Diagnostics.Stopwatch.StartNew();
        int riverSize = s.Flow?.Width ?? 0;
        if (coarseHeights is not null && riverSize > 0 && coarseHeights.Length == (riverSize + 1) * (riverSize + 1))
        {
            s.River = RiverFlowBake.Bake(coarseHeights, riverSize, (ushort)Math.Ceiling(WorldWater.Height * ushort.MaxValue / WorldLayout.MaxHeight));
            s.RiverSize = riverSize;
            Console.WriteLine($"rivers    flow map baked at {riverSize}² ({riverWatch.ElapsedMilliseconds} ms)");
        }
        s.Foam = WaterFoam.Bake();
        return s;
    }

    /// <param name="sky">Unused since phase 8 stage 2: the atmosphere comes through the frame globals.</param>
    /// <param name="source">What <see cref="Prepare"/> made (made here when null).</param>
    public static WaterRenderer Create(IGpuContext gpu, GameInstall install, GameDatabase db, AssetLocator assets, SkyRenderer? sky,
        List<string> messages, ushort[]? coarseHeights = null, int gridSegments = DefaultGridSegments, int oceanSize = WindWaveMaps.DefaultSize,
        Source? source = null, bool meitouWaves = true, bool shoreField = true)
    {
        _ = sky;
        var s = source ?? Prepare(install, db, assets, coarseHeights);
        messages.AddRange(s.Messages);
        return new WaterRenderer(gpu, install, BiomeLand.ColoursOf(db), s.Water,
            s.Fallback ?? BiomeWater.FromRecord(db.OfType(Data.Fcs.FcsRecordType.Biomes).First()),
            s, s.Sea.A, s.Sea.B, s.Sea.Colour, gridSegments, oceanSize, meitouWaves, shoreField);
    }

    /// <summary>
    /// The water of the open sea: the most common parameters among the pixels of the maps' outer ring (the world's edge is
    /// sea nearly all round), with the watercolourmap colour at one such pixel. The water plane uses it beyond the world.
    /// </summary>
    static (Vector4 A, Vector4 B, Vector3 Colour) OpenSea(Vector4[] a, Vector4[] b, int width, int height, RgbaImage? colour)
    {
        const int ring = 8;
        var counts = new Dictionary<(Vector4, Vector4), (int Count, int Pixel)>();
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                if (x >= ring && x < width - ring && y >= ring && y < height - ring)
                {
                    x = width - ring - 1;
                    continue;
                }
                int i = y * width + x;
                var key = (a[i], b[i]);
                counts[key] = counts.TryGetValue(key, out var c) ? (c.Count + 1, c.Pixel) : (1, i);
            }
        var best = counts.MaxBy(p => p.Value.Count);
        var rgb = new Vector3(0, 32, 64) / 255;
        if (colour is not null)
        {
            int px = best.Value.Pixel % width * colour.Width / width, py = best.Value.Pixel / width * colour.Height / height;
            int o = (py * colour.Width + px) * 4;
            rgb = new Vector3(colour.Pixels[o], colour.Pixels[o + 1], colour.Pixels[o + 2]) / 255;
        }
        return (best.Key.Item1, best.Key.Item2, rgb);
    }

    /// <summary>
    /// An image of the install's data directory (or an enabled mod's rebind of it, <see cref="ReKenshiRebinds"/>), or null when the file is missing.
    /// </summary>
    static RgbaImage? Load(GameInstall install, string relative) => LoadFile(ReKenshiRebinds.DataFile(install, relative));

    /// <summary>
    /// The image at <paramref name="path"/>; null when there is none.
    /// </summary>
    static RgbaImage? LoadFile(string path) => File.Exists(path) ? TextureLoader.LoadImage(File.ReadAllBytes(path)) : null;

    /// <summary>
    /// Deduplicates and loads every active biome scum diffuse/normal pair (skipping transparent placeholders whose normal alpha is all zero, such
    /// as <c>Scum_NML.dds</c>), returning 1-based layer slots per biome index colour.
    /// </summary>
    static Dictionary<uint, byte> LoadScumLayers(GameInstall install, AssetLocator assets, Dictionary<uint, BiomeWater> water,
        List<byte[]> diffuseLayers, List<byte[]> normalLayers)
    {
        var pairSlots = new Dictionary<(string, string), byte>();
        var biomeSlots = new Dictionary<uint, byte>();
        foreach (var (index, bw) in water)
        {
            if (string.IsNullOrEmpty(bw.ScumMap) || string.IsNullOrEmpty(bw.ScumNormal)) continue;

            var key = (bw.ScumMap.ToLowerInvariant(), bw.ScumNormal.ToLowerInvariant());
            if (!pairSlots.TryGetValue(key, out byte slot))
            {
                var dif = LoadScumImage(install, assets, bw.ScumMap);
                var nml = LoadScumImage(install, assets, bw.ScumNormal);
                if (dif is null || nml is null || !HasVisibleAlpha(nml))
                {
                    pairSlots[key] = 0;
                    continue;
                }

                slot = (byte)(diffuseLayers.Count + 1);
                diffuseLayers.Add(ResizeRgba(dif, ScumLayerSize, ScumLayerSize));
                normalLayers.Add(ResizeRgba(nml, ScumLayerSize, ScumLayerSize));
                pairSlots[key] = slot;
            }

            if (slot > 0) biomeSlots[index] = slot;
        }
        return biomeSlots;
    }

    /// <summary>
    /// Loads a biome scum DDS/PNG from either a Kenshi data-relative path (such as <c>.\data\newland\land\textures\SwampSCUM_DIF.dds</c>) or by
    /// asset basename.
    /// </summary>
    static RgbaImage? LoadScumImage(GameInstall install, AssetLocator assets, string rawPath)
    {
        string clean = rawPath.Replace('\\', '/');
        if (clean.StartsWith("./", StringComparison.Ordinal)) clean = clean[2..];
        if (clean.StartsWith("data/", StringComparison.OrdinalIgnoreCase)) clean = clean[5..];

        string path = ReKenshiRebinds.DataFile(install, clean);
        if (File.Exists(path)) return TextureLoader.LoadFile(path, allMips: false).Levels[0];
        if (assets.Find(Path.GetFileName(clean)) is { } found) return TextureLoader.LoadFile(found, allMips: false).Levels[0];
        return null;
    }

    /// <summary>
    /// True when <paramref name="image"/> carries an actual alpha opacity mask (at least one non-zero pixel and at least one transparent gap):
    /// skips both all-zero placeholders (<c>Scum_NML.dds</c>) and solid-alpha DXT1 terrain normals (<c>EasySand_NML.dds</c>) that lack a scum mask.
    /// </summary>
    static bool HasVisibleAlpha(RgbaImage image)
    {
        var px = image.Pixels;
        byte minA = 255, maxA = 0;
        for (int i = 3; i < px.Length; i += 4)
        {
            byte a = px[i];
            if (a < minA) minA = a;
            if (a > maxA) maxA = a;
            if (minA < 250 && maxA > 0) return true;
        }
        return false;
    }

    /// <summary>
    /// Bilinearly resamples <paramref name="src"/> into a <paramref name="dstW"/> × <paramref name="dstH"/> RGBA8 buffer for texture-array upload.
    /// </summary>
    static byte[] ResizeRgba(RgbaImage src, int dstW, int dstH)
    {
        if (src.Width == dstW && src.Height == dstH) return src.Pixels;

        var dst = new byte[dstW * dstH * 4];
        var sp = src.Pixels;
        int sw = src.Width, sh = src.Height;
        for (int y = 0; y < dstH; y++)
        {
            float fy = (y + 0.5f) * sh / dstH - 0.5f;
            int y0 = Math.Clamp((int)MathF.Floor(fy), 0, sh - 1), y1 = Math.Min(y0 + 1, sh - 1);
            float wy = Math.Clamp(fy - y0, 0f, 1f);
            for (int x = 0; x < dstW; x++)
            {
                float fx = (x + 0.5f) * sw / dstW - 0.5f;
                int x0 = Math.Clamp((int)MathF.Floor(fx), 0, sw - 1), x1 = Math.Min(x0 + 1, sw - 1);
                float wx = Math.Clamp(fx - x0, 0f, 1f);
                int i00 = (y0 * sw + x0) * 4, i10 = (y0 * sw + x1) * 4, i01 = (y1 * sw + x0) * 4, i11 = (y1 * sw + x1) * 4;
                int o = (y * dstW + x) * 4;
                for (int c = 0; c < 4; c++)
                {
                    float top = sp[i00 + c] + (sp[i10 + c] - sp[i00 + c]) * wx;
                    float bot = sp[i01 + c] + (sp[i11 + c] - sp[i01 + c]) * wx;
                    dst[o + c] = (byte)Math.Clamp((int)(top + (bot - top) * wy + 0.5f), 0, 255);
                }
            }
        }
        return dst;
    }

    /// <summary>
    /// Bakes a per-blend-pixel RGBA8 scum lookup (R = dominant 1-based scum layer or 0, G = total weight of active scum biomes, B = wave
    /// distortion scaled into 0..1, A = the dominant biome's mean scum scale in quarters, 0.25 to 63.75) so every biome renders its own scum map
    /// without seams across biome borders. A pixel without scum beside one with it takes its layer at weight 0, so the weight can fade out over it.
    /// </summary>
    static byte[] BakeScumIndex(BlendInfoFile info, int width, int height, byte[] blend, Dictionary<uint, BiomeWater> water,
        Dictionary<uint, byte> scumSlots)
    {
        var baked = new byte[width * height * 4];
        int ppx = width / info.Cells, ppz = height / info.Cells;
        Parallel.For(0, height, y =>
        {
            Span<byte> cellSlot = stackalloc byte[BlendInfoFile.SlotsPerCell];
            Span<float> cellDist = stackalloc float[BlendInfoFile.SlotsPerCell];
            Span<byte> cellScale = stackalloc byte[BlendInfoFile.SlotsPerCell];
            int cz = y / ppz, cell = -1;
            for (int x = 0; x < width; x++)
            {
                if (x / ppx != cell)
                {
                    cell = x / ppx;
                    for (int k = 0; k < BlendInfoFile.SlotsPerCell; k++)
                    {
                        uint biome = info.Slot(cell, cz, k);
                        cellSlot[k] = biome != 0 && scumSlots.TryGetValue(biome, out byte s) ? s : (byte)0;
                        var bw = cellSlot[k] > 0 ? water.GetValueOrDefault(biome) : null;
                        cellDist[k] = bw?.Distortion.Y ?? 0f;
                        cellScale[k] = bw is null ? (byte)0 : ScumScale(bw);
                    }
                }

                int o = (y * width + x) * 4;
                int w0 = blend[o], w1 = blend[o + 1], w2 = blend[o + 2], w3 = blend[o + 3], w4 = Math.Max(0, 255 - (w0 + w1 + w2 + w3));
                ReadOnlySpan<int> ws = [w0, w1, w2, w3, w4];
                int bestW = 0, scumSum = 0;
                byte bestSlot = 0, bestScale = 0;
                float bestDist = 0f;
                for (int k = 0; k < BlendInfoFile.SlotsPerCell; k++)
                {
                    if (cellSlot[k] == 0 || ws[k] <= 0) continue;
                    scumSum += ws[k];
                    if (ws[k] > bestW) (bestW, bestSlot, bestDist, bestScale) = (ws[k], cellSlot[k], cellDist[k], cellScale[k]);
                }

                baked[o] = bestSlot;
                baked[o + 1] = (byte)Math.Min(scumSum, 255);
                baked[o + 2] = (byte)Math.Clamp((int)(bestDist * 255f + 0.5f), 0, 255);
                baked[o + 3] = bestScale;
            }
        });

        var result = (byte[])baked.Clone();
        Parallel.For(0, height, y =>
        {
            for (int x = 0; x < width; x++)
            {
                int o = (y * width + x) * 4, best = -1;
                if (baked[o] != 0) continue;

                for (int v = Math.Max(y - 1, 0); v <= Math.Min(y + 1, height - 1); v++)
                    for (int u = Math.Max(x - 1, 0); u <= Math.Min(x + 1, width - 1); u++)
                    {
                        int q = (v * width + u) * 4;
                        if (baked[q] != 0 && (best < 0 || baked[q + 1] > baked[best + 1])) best = q;
                    }
                if (best >= 0) (result[o], result[o + 2], result[o + 3]) = (baked[best], baked[best + 2], baked[best + 3]);
            }
        });
        return result;
    }

    /// <summary>
    /// The mean scum scale of <paramref name="w"/> (tiles per <see cref="BiomeWater.ScaleUnit"/>) in quarters, as the scum index map holds it.
    /// </summary>
    static byte ScumScale(BiomeWater w) =>
        (byte)Math.Clamp((int)MathF.Round((w.Scale.Z + w.Scale.W) * 0.5f * BiomeWater.ScaleUnit * 4), 1, 255);

    #endregion

    #region Settings

    /// <summary>
    /// The Enhancements switch <c>water</c>: the game's flat water (Faithful) or Meitou's waves, breakers and foam (the default).
    /// </summary>
    public bool Meitou { get; set; } = true;

    /// <summary>
    /// The Meitou water refracts what lies under it (<see cref="CaptureScene"/> before each of its draws); off: it blends over it as
    /// the game's water does (no game option turns it off).
    /// </summary>
    public bool Refraction { get; set; } = true;

    /// <summary>
    /// Skip zero-contribution work (off only through the model viewer's <c>--ab water-lean</c>).
    /// </summary>
    public bool Lean { get; set; } = true;

    /// <summary>
    /// The distance to the nearest water in view this frame, from the reflection's rect (<see cref="ReflectionPass.NearestWater"/>), set by the frame
    /// loop: infinity with none, NaN when unknown (no reflection pass ran). The open waves and the refraction copy are
    /// skipped while no water within their reach is in view; unknown gates nothing.
    /// </summary>
    public float NearestWater { get; set; } = float.NaN;

    /// <summary>
    /// True on the reflection pass's single pipeline-warmup frame so inland scenes warm up water pipelines against stand-ins without uploading 180 MB
    /// of water maps and polar grid buffers.
    /// </summary>
    internal bool ReflectionWarm { get; set; }

    /// <summary>
    /// Whether heavy GPU water maps and polar grid are needed this frame (water visible in view, underwater, or reflections disabled so water
    /// presence is unknown).
    /// </summary>
    bool WaterWanted => _eyeUnderwater || float.IsFinite(NearestWater) || (float.IsNaN(NearestWater) && !ReflectionWarm);

    /// <summary>
    /// The Tab panel's "Water clarity x" (Meitou water; not in the game): the biome's absorption per unit of depth is divided by it, so
    /// above 1 the floor shows through deeper water. 1 is the game's opacity; the default 0.5 is murkier.
    /// </summary>
    public float Clarity { get; set; } = 0.5f;

    /// <summary>
    /// The Tab panel's "Far water clarity" (Meitou water; not in the game): 0 absorbs along the true slant path through the water (it is up to 20
    /// times the depth at grazing angles, so distant shallows read opaque), 1 only along the depth, as if looked at from straight above. Default
    /// 0.25.
    /// </summary>
    public float FarClarity { get; set; } = 0.25f;

    /// <summary>
    /// The Tab panel's "Water see-through distance" (Meitou water): the eye distance where the floor starts to fade out under the water,
    /// gone by 1.5 times it (refracted; by 1.25 times when blended). The game's water turns opaque at 4000 units, which from high above leaves
    /// only a disc of clear water under the camera. Default 10000.
    /// </summary>
    public float ClearDistance { get; set; } = 10000;

    /// <summary>
    /// How overcast the sky is this frame (<c>WorldFrame.Overcast</c>: the cloud density, or the rain's amount where that is more), which the
    /// Meitou water's sun glint fades under (<see cref="GlintCloudFade"/>).
    /// </summary>
    public float Overcast { get; set; }

    /// <summary>
    /// How much of the Meitou water's sun glint a full overcast takes away (docs/render-water.md "Glint under clouds"; not in the game, whose
    /// specular ignores the weather). Default 0.95.
    /// </summary>
    public float GlintCloudShade { get; set; } = 0.95f;

    /// <summary>
    /// The eye distance from which the Faithful water is opaque (the game's alpha: 1 from 4000 units), so needs no depth.
    /// </summary>
    public const float FaithfulOpaqueDistance = 4000;

    /// <summary>
    /// The eye distances over which the Meitou open waves fade into the flat water (the grid coarsens with the distance), and over which
    /// the shore's breakers and foam fade (they read from much further).
    /// </summary>
    public const float WaveFadeStart = 3000, WaveFadeEnd = 5500, ShoreFadeStart = 7000, ShoreFadeEnd = 10000;

    /// <summary>
    /// What is left of the glint at cloud density <paramref name="c"/>: 1 up to c 0.3, easing (smoothstep) to 1 − shade at full cover.
    /// </summary>
    internal static float GlintCloudFade(float shade, float c)
    {
        float t = Math.Clamp((c - 0.3f) / 0.7f, 0, 1);
        return 1 - Math.Clamp(shade, 0, 1) * t * t * (3 - 2 * t);
    }

    #endregion

    #region Motion

    /// <summary>
    /// Lays foam of <paramref name="strength"/> (0 to 1) on the Meitou water in the capsule from <paramref name="a"/> to <paramref name="b"/> of
    /// <paramref name="radius"/> (<see cref="WakeField"/>, made here at its first use); it then fades by itself. <paramref name="focus"/> is the
    /// camera's target, which the field's window follows. False when not laid: the Faithful water, or a stamp the field does not take.
    /// Render thread only.
    /// </summary>
    internal bool LayFoam(Vector3 focus, Vector3 a, Vector3 b, float radius, float strength)
    {
        if (!Meitou || !_meitouReady) return false;

        return (_wakes ??= new WakeField(Gpu)).Add(focus, a, b, radius, strength);
    }

    /// <summary>
    /// The waves' clock (game seconds, standing while paused): what a body following the surface (<see cref="WaveLift"/>) measures its motion by.
    /// </summary>
    internal double WaveSeconds => _rippleHours * WaveSet.SecondsPerGameHour;

    /// <summary>
    /// How much higher the wind waves are far from the coast than near it (<c>seaScales</c> in the shaders: from 600 units out to 4000).
    /// </summary>
    const float OffshoreGrowth = 0.3f;

    /// <summary>
    /// The shaders' <c>uSwellHeights</c>.
    /// </summary>
    Vector4 SwellHeightsUniform()
    {
        var (swell, chop) = _windWaves is { Ready: true } wind ? wind.BandHeights : default;

        return new Vector4(swell, chop, 0, 0);
    }



    /// <summary>
    /// The long-wave and short-chop scales at a place (the shaders' <c>seaScales</c> x and y), over water <paramref name="depth"/> units deep,
    /// <paramref name="distance"/> off a shore as exposed as <paramref name="open"/>: matching <c>MeitouVertex</c>.
    /// </summary>
    (float Swell, float Chop) WaveScales(float depth, float distance, float open, float river)
    {
        float reach = float.Lerp(0.3f, 1, MathF.Max(open, Smooth(400, 1500, distance))) * (1 - river);
        float offshore = 1 + OffshoreGrowth * Smooth(600, 4000, distance);
        float storm = SeaGrowth(distance) * offshore;
        var (swellHeight, chopHeight) = _windWaves is { Ready: true } wind ? wind.BandHeights : default;
        float room = SeaRoom(depth, distance);
        float limit = MathF.Min(room / MathF.Max(swellHeight * storm, 1e-3f), 1);
        float chop = MathF.Min(room / MathF.Max(chopHeight * offshore, 1e-3f), 1);

        return (reach * limit * storm * (1 - open * Smooth(460, 160, distance)),
            reach * chop * offshore * Smooth(0.5f, 12f, depth));
    }

    /// <summary>
    /// The significant height the sea can stand over water <paramref name="depth"/> units deep, <paramref name="distance"/> off the shore
    /// (the shaders' <c>seaRoom</c>): <see cref="CoastDepth"/> of the depth and <see cref="CoastRise"/> of the distance; from the sea's
    /// flat floor, which says nothing of the depth, the room grows with the distance.
    /// </summary>
    static float SeaRoom(float depth, float distance)
    {
        depth = MathF.Max(depth, 0);
        distance = MathF.Max(distance, 0);

        return MathF.Min(CoastDepth * (depth + 0.3f * distance * Smooth(85, 98, depth)), CoastRise * distance);
    }

    /// <summary>
    /// A lift of the open waves as the vertex stage pins it at the waterline: eased to 0.8 of the depths and distances
    /// <see cref="SeaRoom"/> takes, so the surface stays off the bed.
    /// </summary>
    static float Pinned(float lift, float depth, float distance)
    {
        float room = MathF.Max(0.8f * SeaRoom(depth, distance) / CoastDepth, 1e-3f);

        return lift / MathF.Sqrt(1 + lift * lift / (room * room));
    }

    /// <summary>
    /// How much of <see cref="WaveSet.SeaScale"/> the sea keeps at the coast, as a power of it: the shore's train takes its height from
    /// that sea (<see cref="CoastSea"/>).
    /// </summary>
    const float CoastSeaShare = 0.3f;

    /// <summary>
    /// The wind waves' significant height at the coast in depths of the water (a broken sea's height stays about that share of its depth).
    /// </summary>
    const float CoastDepth = 0.6f;

    /// <summary>
    /// The wind waves' significant height at the coast in distances to the waterline: off a steep shore the sea comes down over a stretch.
    /// </summary>
    const float CoastRise = 0.15f;

    /// <summary>
    /// How much of the sea shown stands at the coast (the shaders' <c>uSeaCalm</c>): 1 unless the shown <see cref="WaveSet.SeaScale"/> makes
    /// the sea higher, then that scale's <see cref="CoastSeaShare"/> power over it.
    /// </summary>
    float SeaCalm => MathF.Pow(MathF.Max(_windWaves is { Ready: true } wind ? wind.ShownScale : WaveSet.SeaScale, 1), CoastSeaShare - 1);

    /// <summary>
    /// The open sea's significant height as it stands at the coast (units; 0 without the wind waves): what the shore's train is sized by.
    /// </summary>
    float CoastSea => Meitou && _windWaves is { Ready: true } wind ? wind.SignificantHeight * SeaCalm : 0;

    /// <summary>
    /// How much of a sea made higher than the weather's (<see cref="SeaCalm"/>) stands at a distance from the shore (<c>storm</c> in the
    /// shaders): that share up to 600 units, its own height from the shore field's farthest distance, 4000.
    /// </summary>
    float SeaGrowth(float distance) => float.Lerp(SeaCalm, 1, Smooth(600, 4000, distance));

    /// <summary>
    /// How far the open waves lift the water's surface at a world point (units; 0 with the Faithful water, before the first
    /// step): the wind waves' band-scaled height there (<c>seaScales</c> and the fade with the eye's distance in <see cref="MeitouVertex"/>),
    /// pinned at the waterline, so a body drawn that much higher rides the actual surface. <paramref name="terrainY"/> is the ground under
    /// the point. Render thread only.
    /// </summary>
    internal float WaveLift(float x, float z, float terrainY) =>
        OpenWaves(x, z, terrainY, out var waves, out float swell, out float chop, out float distance)
            ? Pinned(waves.HeightAt(x, z, swell, chop, 0.5f * MathF.Max(distance, 0)), WorldWater.Height - terrainY, distance)
            : 0;

    /// <summary>
    /// The water surface height (units) at world (<paramref name="x"/>, <paramref name="z"/>), including open waves when Meitou water is ready.
    /// </summary>
    internal float SurfaceHeightAt(float x, float z)
    {
        if (!Meitou || _windWaves is not { Ready: true }) return WorldWater.Height;

        float terrainY = _rippleHeights is { } h ? h.HeightAt(x, z) : WorldWater.Height - 100f;
        return WorldWater.Height + WaveLift(x, z, terrainY);
    }

    /// <summary>
    /// The open waves' surface over a world point (<see cref="WindWaveMaps.SampleAt"/>: its lift, fold and sideways drift, units), scaled as
    /// the vertex stage scales it there (<see cref="WaveLift"/>), and the way they travel (<see cref="WindWaveMaps.Heading"/>): all 0 where the
    /// water is flat. Render thread only.
    /// </summary>
    internal (float Lift, float Fold, Vector2 Drift, Vector2 Heading) WaveSample(float x, float z, float terrainY)
    {
        if (!OpenWaves(x, z, terrainY, out var waves, out float swell, out float chop, out float distance)) return default;

        var (lift, fold, drift) = waves.SampleAt(x, z, swell, chop, 0.5f * MathF.Max(distance, 0));
        return (Pinned(lift, WorldWater.Height - terrainY, distance), fold, drift, waves.Heading);
    }

    /// <summary>
    /// The wind waves and the vertex stage's swell and chop scales at a world point (<see cref="WaveLift"/>); false where they do not reach it.
    /// </summary>
    bool OpenWaves(float x, float z, float terrainY, [NotNullWhen(true)] out WindWaveMaps? waves, out float swell, out float chop, out float distance)
    {
        (waves, swell, chop, distance) = (null, 0, 0, 1e6f);
        if (!Meitou || _windWaves is not { Ready: true } ready) return false;
        if (MathF.Max(MathF.Abs(x), MathF.Abs(z)) >= WorldLayout.HalfWorldSize) return false;

        float open = 0;
        if (_shore is { } shore && shore.TrySample(x, z, out float sampledDist, out float sampledOpen))
            (distance, open) = (sampledDist, sampledOpen);

        float eye = Vector3.Distance(new Vector3(x, WorldWater.Height, z), _trackEye);
        float fade = 1 - Smooth(WaveFadeStart, WaveFadeEnd, eye);
        if (fade <= 0) return false;

        (float s, float c) = WaveScales(WorldWater.Height - terrainY, distance, open, RiverAt(x, z));
        waves = ready;
        (swell, chop) = (s * fade, c * fade);
        return swell > 0 || chop > 0;
    }

    /// <summary>
    /// GLSL's smoothstep.
    /// </summary>
    static float Smooth(float from, float to, float value)
    {
        float t = Math.Clamp((value - from) / (to - from), 0, 1);
        return t * t * (3 - 2 * t);
    }

    /// <summary>
    /// How much a world point is in a river, 0 to 1: the river map's nearest texel, as <c>shoreAt</c> reads it (the weight, faded where the
    /// direction is short).
    /// </summary>
    float RiverAt(float x, float z)
    {
        if (_source.River is not { } river) return 0;

        int size = _source.RiverSize;
        float half = (float)WorldLayout.HalfWorldSize;
        int u = Math.Clamp((int)((x + half) / (2 * half) * size), 0, size - 1), v = Math.Clamp((int)((z + half) / (2 * half) * size), 0, size - 1);
        int at = (v * size + u) * 4;
        var flow = new Vector2(river[at], river[at + 1]) / 255 * 2 - Vector2.One;
        return river[at + 3] / 255f * Smooth(0.2f, 0.6f, flow.Length());
    }

    /// <summary>
    /// The eye distance past which the fragment stage reads no ocean texture: the open waves' detail fades from 9000 to 14000 units (<c>open</c> in
    /// <see cref="MeitouFragment"/>; the vertex displacement is gone by <see cref="WaveFadeEnd"/>). The open waves serve nothing beyond it.
    /// </summary>
    public const float OceanFadeEnd = 14000;

    /// <summary>
    /// Steps the Meitou water's motion once per frame: <paramref name="gameHours"/> is the game clock (hours since the load; it stands still while
    /// paused), the wind is the weather's at the camera. Each wave's phase is integrated, so a change of wind changes the waves smoothly.
    /// </summary>
    public void Animate(double gameHours, Vector2 windDirection, float windSpeed)
    {
        _waves.Step(gameHours, windDirection, windSpeed, CoastSea);
        if (Meitou) _windWaves?.Update(gameHours, windDirection, windSpeed);
        _rippleHours = gameHours;
    }

    /// <summary>
    /// Keeps the Meitou water's shore field (<see cref="ShoreField"/>) round the eye: once a frame on the render thread, with the
    /// terrain's heights of this frame. Nothing while the water is Faithful.
    /// </summary>
    internal void Track(Vector3 eye, HeightSnapshot heights)
    {
        _trackEye = eye;
        _rippleHeights = heights;
        if (Meitou && _nearestWaterKnown && WaterWanted) _shore?.Update(eye, heights);
    }

    /// <summary>
    /// Records the Meitou open waves' kernels before the scene host opens (Metal records compute into the same command buffer and
    /// cannot nest it in a render encoder). The reflection pass has already set <see cref="NearestWater"/>.
    /// </summary>
    internal void PrepareFrame()
    {
        _nearestWaterKnown = true;
        FollowBiomes();
        UpdateResidency();
        if (Meitou && WaterWanted && _shore is { Ready: false } && _rippleHeights is { } shoreHeights)
            _shore.Update(_trackEye, shoreHeights);
        if (Meitou && OceanWanted)
        {
            // The waves only while water near enough to show their detail is in view.
            _windWaves?.Record();
        }

        // The interactive waves only while their switch is on and water within their reach can be in view.
        if (Meitou && WaterContact.Enabled && _ripples is { } r && _rippleHeights is { } heights
            && (float.IsNaN(NearestWater) || NearestWater < ContactFar))
        {
            r.Record(_rippleHours, heights);
        }

        _wakes?.Record(WaveSeconds);
    }

    /// <summary>
    /// Allocates water maps and polar grid on demand when water enters view or range, and releases them after <see cref="WaterIdleMs"/> inland.
    /// </summary>
    void UpdateResidency()
    {
        long now = Environment.TickCount64;
        if (WaterWanted)
        {
            _lastWaterWantedMs = now;
            EnsureMaps();
            if (Meitou) EnsureGrid();
            else if (_grid is not null) ReleaseGrid();
        }
        else if ((_maps is not null || _grid is not null || OceanReady || _shore is { Ready: true })
            && (_lastWaterWantedMs == 0 || now - _lastWaterWantedMs >= WaterIdleMs))
        {
            ReleaseHeavyResources();
        }

        if (Meitou && OceanWanted)
        {
            _lastOceanWantedMs = now;
        }
        else if (OceanReady && (_lastOceanWantedMs == 0 || now - _lastOceanWantedMs >= WaterIdleMs))
        {
            ReleaseOcean();
        }
    }

    /// <summary>
    /// Whether the open waves hold their textures.
    /// </summary>
    bool OceanReady => _windWaves is { Ready: true };

    /// <summary>
    /// Releases the open waves' buffers and textures and their bindless entries.
    /// </summary>
    void ReleaseOcean()
    {
        _oceanMap.Clear();
        _oceanSurface.Clear();
        _windWaves?.ReleaseGpu();
    }

    /// <summary>
    /// Follows live biome patches (docs/game/map-patches.md) by rebaking and uploading the changed cells of the water parameter maps A and B. Inert
    /// with no biome patch in force.
    /// </summary>
    void FollowBiomes()
    {
        if (_biomeJob is { IsCompleted: true } job)
        {
            _biomeJob = null;
            ApplyBiomeUpdate(job);
        }
        if (_biomeJob is not null) return;

        var patches = TerrainEditLayer.Shared.Maps.Biome;
        if (ReferenceEquals(patches, _biomesSeen)) return;

        var before = _biomeLand;
        _biomesSeen = patches;
        _biomeJob = BackgroundWork.Run(() => PrepareBiomeUpdate(patches, before));
    }

    /// <summary>
    /// Uploads the finished <paramref name="job"/>'s changed water parameter cells on the render thread.
    /// </summary>
    void ApplyBiomeUpdate(Task<WaterBiomeUpdate> job)
    {
        WaterBiomeUpdate result;
        try
        {
            result = job.Result;
        }
        catch (AggregateException e)
        {
            Console.WriteLine($"warning   water biome patches: {e.InnerException?.Message ?? e.Message}");
            return;
        }

        if (result.Cells.Count > 0 && _source.BlendWidth == BiomeFiles.Grid && _source.BlendHeight == BiomeFiles.Grid)
        {
            // Keep CPU source in sync so lazy re-uploads after leaving inland retain live biome patches.
            int side = result.Side, width = _source.BlendWidth;
            foreach (var (cx, cz, a, b) in result.Cells)
            {
                for (int row = 0; row < side; row++)
                {
                    int dstOffset = (cz * side + row) * width + cx * side;
                    a.AsSpan(row * side, side).CopyTo(_source.A.AsSpan(dstOffset, side));
                    b.AsSpan(row * side, side).CopyTo(_source.B.AsSpan(dstOffset, side));
                }
            }

            if (_maps is { } maps && maps[3].Texture.Desc.Width == BiomeFiles.Grid && maps[3].Texture.Desc.Height == BiomeFiles.Grid
                && maps[4].Texture.Desc.Width == BiomeFiles.Grid && maps[4].Texture.Desc.Height == BiomeFiles.Grid)
            {
                using var batch = Gpu.Uploads.Begin();
                foreach (var (cx, cz, a, b) in result.Cells)
                {
                    var rect = new PixelRect(cx * side, cz * side, (uint)side, (uint)side);
                    batch.Write(maps[3].Texture, 0, 0, rect, MemoryMarshal.AsBytes(a.AsSpan()));
                    batch.Write(maps[4].Texture, 0, 0, rect, MemoryMarshal.AsBytes(b.AsSpan()));
                }
            }
        }

        _biomeLand = result.Land;
    }

    /// <summary>
    /// Derives the biome land for <paramref name="patches"/> on a worker and bakes each changed cell's water parameter A and B rectangles.
    /// </summary>
    WaterBiomeUpdate PrepareBiomeUpdate(MapPatches patches, BiomeLand? before)
    {
        var land = BiomeLand.Of(_install, _biomeColours, patches);
        var changed = BiomeLand.Changed(land, before);
        if (changed.Count == 0) return new WaterBiomeUpdate(land, 0, []);

        var files = (land ?? before)!.Files;
        int side = files.PixelsPerCell;
        var cells = new List<(int, int, Vector4[], Vector4[])>(changed.Count);
        var blend = new byte[side * side * 4];
        Span<uint> slots = stackalloc uint[BlendInfoFile.SlotsPerCell];
        Vector4 fallbackA = ParamsAOf(_waterFallback), fallbackB = ParamsBOf(_waterFallback);
        foreach (var (cx, cz) in changed)
        {
            if (land is not null)
            {
                land.CellBlend(cx, cz, blend);
                land.CellSlots(cx, cz, slots);
            }
            else
            {
                files.CellBlend(cx, cz, blend);
                files.CellSlots(cx, cz, slots);
            }

            var a = BiomeField.BakeCell(blend, slots, side, c => _waterBiomes.TryGetValue(c, out var w) ? ParamsAOf(w) : null, fallbackA);
            var b = BiomeField.BakeCell(blend, slots, side, c => _waterBiomes.TryGetValue(c, out var w) ? ParamsBOf(w) : null, fallbackB);
            cells.Add((cx, cz, a, b));
        }

        return new WaterBiomeUpdate(land, side, cells);
    }

    /// <summary>
    /// Whether the open waves have anything to feed this frame: water within <see cref="OceanFadeEnd"/> is in view, underwater, or unknown outside
    /// pipeline warm-up.
    /// </summary>
    bool OceanWanted => _eyeUnderwater || (float.IsFinite(NearestWater) && NearestWater <= OceanFadeEnd)
        || (float.IsNaN(NearestWater) && !ReflectionWarm);

    #endregion

    #region Scene capture

    /// <summary>
    /// The refraction: this frame's copy of the scene's colour (Meitou).
    /// </summary>
    GpuTexture? _refraction;

    /// <summary>
    /// The frame the refraction was copied in (-1: never).
    /// </summary>
    long _refractionFrame = -1;

    /// <summary>
    /// This frame's copy of the scene's depth.
    /// </summary>
    GpuTexture? _sceneDepthCopy;

    /// <summary>
    /// The frame the depth was copied in (-1: never).
    /// </summary>
    long _sceneDepthFrame = -1;

    /// <summary>
    /// The near and far planes of the copied depth.
    /// </summary>
    Vector2 _sceneDepthPlanes;

    /// <summary>
    /// Whether the eye was below the water surface on the last capture check (forces both colour and depth copies for the underwater pass).
    /// </summary>
    bool _eyeUnderwater;

    /// <summary>
    /// Maximum vertical band around <see cref="WorldWater.Height"/> within which waves can move the surface above or below the eye.
    /// </summary>
    const float UnderwaterWaveBand = 160f;

    /// <summary>
    /// Copies the scene drawn so far (the opaque geometry, with no pass open) for the water: at half the size the colour the Meitou water refracts
    /// (the floor and whatever stands in the water, seen through the waves), and the depth, from which both waters measure the distance through them
    /// (<see cref="ThicknessFunctions"/>). One native segment (a full barrier on each side), a blit for the colour and a copy for the depth.
    /// </summary>
    public void CaptureScene(GpuTexture sceneColour, GpuTexture? sceneDepth, float near, float far)
    {
        bool colour = NeedsRefraction(near), depth = sceneDepth is not null && NeedsDepth(near);
        if (!colour && !depth) return;

        var cmd = Gpu.BeginNative("water scene copy");
        if (colour) CopyRefraction(cmd, sceneColour);
        if (depth) CopyDepth(cmd, sceneDepth!, near, far);
        Gpu.EndNative(cmd);
    }

    /// <summary>
    /// The scene's colour blitted at half its size into the refraction texture (made again when the size or format changed).
    /// </summary>
    void CopyRefraction(IGpuCommandList cmd, GpuTexture sceneColour)
    {
        int w = Math.Max(sceneColour.Desc.Width / 2, 1), h = Math.Max(sceneColour.Desc.Height / 2, 1);
        if (_refraction is not { } r || r.Desc.Width != w || r.Desc.Height != h || r.Desc.Format != sceneColour.Desc.Format)
        {
            _refraction?.Dispose();
            var desc = new TextureDesc(sceneColour.Desc.Format, w, h,
                Use: Gpu is GpuContext ? TextureUse.Sampled | TextureUse.TransferDst : TextureUse.ColourTarget | TextureUse.Sampled,
                Name: "water refraction")
            {
                Transient = TransientLifetime.Single(TransientPhase.Water),
            };
            _refraction = Gpu is GpuContext vk ? vk.CreateTexture(desc, ((CommandList)cmd).Handle) : Gpu.CreateTexture(desc);
        }

        Gpu.BeginTransientPhase(TransientPhase.Water);
        cmd.Blit(sceneColour, _refraction, TextureMinFilter.Linear);
        _refractionFrame = Gpu.Frame.Number;
    }

    /// <summary>
    /// The scene's depth copied into the water's own (made again when the size or format changed), with the camera's
    /// <paramref name="near"/> and <paramref name="far"/> planes it was drawn with: Vulkan's image copy, another backend's blit (Metal's copies a
    /// depth of the same size and format).
    /// </summary>
    void CopyDepth(IGpuCommandList cmd, GpuTexture sceneDepth, float near, float far)
    {
        var d = sceneDepth.Desc;
        if (_sceneDepthCopy is not { } c || c.Desc.Width != d.Width || c.Desc.Height != d.Height || c.Desc.Format != d.Format)
        {
            _sceneDepthCopy?.Dispose();
            var desc = new TextureDesc(d.Format, d.Width, d.Height, Use: TextureUse.Sampled | TextureUse.TransferDst | TextureUse.DepthTarget,
                Name: "water scene depth")
            {
                Transient = TransientLifetime.Single(TransientPhase.Water),
            };
            _sceneDepthCopy = Gpu is GpuContext vk ? vk.CreateTexture(desc, ((CommandList)cmd).Handle) : Gpu.CreateTexture(desc);
        }

        Gpu.BeginTransientPhase(TransientPhase.Water);
        if (Gpu is GpuContext vulkan) CopyDepthVulkan(vulkan, cmd, sceneDepth);
        else cmd.Blit(sceneDepth, _sceneDepthCopy!, TextureMinFilter.Nearest);
        (_sceneDepthFrame, _sceneDepthPlanes) = (Gpu.Frame.Number, new Vector2(near, far));
    }

    /// <summary>
    /// Vulkan's depth copy into <see cref="_sceneDepthCopy"/>.
    /// </summary>
    void CopyDepthVulkan(GpuContext vulkan, IGpuCommandList cmd, GpuTexture sceneDepth)
    {
        var d = sceneDepth.Desc;

        // Same size and format: a copy (blitting into a depth format is not guaranteed, BLIT_DST), as ShadowPass.CaptureDepth.
        var region = new Silk.NET.Vulkan.ImageCopy
        {
            SrcSubresource = new Silk.NET.Vulkan.ImageSubresourceLayers(Silk.NET.Vulkan.ImageAspectFlags.DepthBit, 0, 0, 1),
            DstSubresource = new Silk.NET.Vulkan.ImageSubresourceLayers(Silk.NET.Vulkan.ImageAspectFlags.DepthBit, 0, 0, 1),
            Extent = new Silk.NET.Vulkan.Extent3D((uint)d.Width, (uint)d.Height, 1),
        };
        vulkan.Device.Vk.CmdCopyImage(((CommandList)cmd).Handle, vulkan.Device.NativeImage(sceneDepth), Silk.NET.Vulkan.ImageLayout.General,
            vulkan.Device.NativeImage(_sceneDepthCopy!), Silk.NET.Vulkan.ImageLayout.General, 1, &region);
    }

    /// <summary>
    /// Whether the scene needs <see cref="CaptureScene"/> before its water.
    /// </summary>
    internal bool NeedsCapture(float near) => NeedsCapture(near, new Vector3(0, float.PositiveInfinity, 0));

    /// <summary>
    /// Whether the fullscreen underwater pass is active for a camera at <paramref name="eyeY"/> (flat sea-level check).
    /// </summary>
    internal bool IsUnderwater(float eyeY) => Meitou && _meitouReady && WaterFeatures.Underwater && eyeY < WorldWater.Height;

    /// <summary>
    /// Whether the fullscreen underwater pass is active for a camera at <paramref name="eye"/>, checking against the actual wavy surface height
    /// at the camera's XZ when within <see cref="UnderwaterWaveBand"/> of <see cref="WorldWater.Height"/>.
    /// </summary>
    internal bool IsUnderwater(Vector3 eye)
    {
        if (!Meitou || !_meitouReady || !WaterFeatures.Underwater) return false;
        if (eye.Y > WorldWater.Height + UnderwaterWaveBand) return false;
        if (eye.Y < WorldWater.Height - UnderwaterWaveBand) return true;

        return eye.Y < SurfaceHeightAt(eye.X, eye.Z);
    }

    /// <summary>
    /// Whether the scene needs <see cref="CaptureScene"/> before its water when the camera sits at <paramref name="eye"/>.
    /// </summary>
    internal bool NeedsCapture(float near, Vector3 eye)
    {
        _eyeUnderwater = IsUnderwater(eye);
        return _eyeUnderwater || NeedsRefraction(near) || NeedsDepth(near);
    }

    /// <summary>
    /// The camera's near plane bounds every fragment's eye distance from below. Beyond both cutoffs neither
    /// transmitted floor colour nor wet sand contributes, so the blended path is opaque and needs no copy. The same
    /// bound holds for the nearest water in view: with none nearer, the view shows no transmitting water at all.
    /// </summary>
    internal bool NeedsRefraction(float near) => _eyeUnderwater || (Meitou && Refraction &&
        (!Lean || SliceCanTransmit(near, ClearDistance)) &&
        (float.IsNaN(NearestWater) || SliceCanTransmit(NearestWater, ClearDistance)));

    /// <summary>
    /// Whether the scene's water reads its depth (<see cref="CaptureScene"/>): only while water in it can be see-through: Meitou with
    /// <see cref="Refraction"/> on, as <see cref="NeedsRefraction"/>; Faithful nearer than <see cref="FaithfulOpaqueDistance"/>. With <see cref="NearestWater"/> unknown
    /// (reflections off) it is copied whether or not water is in view.
    /// </summary>
    internal bool NeedsDepth(float near)
    {
        if (_eyeUnderwater) return true;
        if (!Meitou) return near < FaithfulOpaqueDistance && (float.IsNaN(NearestWater) || NearestWater < FaithfulOpaqueDistance);
        // Without refraction (`Refraction` off) the Meitou water keeps the slant path: no pass restart or copy, unless the contact foam
        // reads the depth.
        return NeedsRefraction(near)
            || WaterContact.Enabled && near < ContactFar && (float.IsNaN(NearestWater) || NearestWater < ContactFar);
    }

    /// <summary>
    /// How far from the eye the contact foam reaches (the shader's ContactFar).
    /// </summary>
    const float ContactFar = 1200;

    /// <summary>
    /// Whether water at <paramref name="near"/> can still be see-through: nearer than 1.5 times the clear distance (at least 100) or the shore
    /// fade's end.
    /// </summary>
    internal static bool SliceCanTransmit(float near, float clearDistance) =>
        near < Math.Max(Math.Max(clearDistance, 100f) * 1.5f, ShoreFadeEnd);

    #endregion

    #region Drawing

    /// <summary>
    /// The constants sets by frame buffer.
    /// </summary>
    readonly Dictionary<ulong, GpuSet> _constantSets = [];

    /// <summary>
    /// The buffer of the last constants set.
    /// </summary>
    ulong _constantSetKey;

    /// <summary>
    /// The last constants set.
    /// </summary>
    GpuSet _constantSet;

    /// <summary>
    /// Linear, edge-clamped, no mipmaps (the array stand-in).
    /// </summary>
    static readonly SamplerDesc ClampLinear = new(TextureMinFilter.Linear, TextureMagFilter.Linear, false,
        TextureWrapMode.ClampToEdge, TextureWrapMode.ClampToEdge, TextureWrapMode.ClampToEdge, false,
        DepthFunction.Always, false, false, 1, 0);

    /// <summary>
    /// Nearest, edge-clamped (the scene depth copy).
    /// </summary>
    static readonly SamplerDesc ClampNearest = ClampLinear with { Min = TextureMinFilter.Nearest, Mag = TextureMagFilter.Nearest };

    /// <summary>
    /// Straight alpha blending (the water over the scene, when the target has colour).
    /// </summary>
    static readonly BlendState AlphaBlend = new(true, BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);

    /// <summary>
    /// The water surface: one draw, blended, into the pass VkGl has open. Prepare sets the uniforms and the textures the shader reads (the height
    /// textures, the atmosphere and the heights' uniforms come through the frame globals); Record is one native segment with the pass's state
    /// and the water's own: no culling, depth test without write, alpha blending. No GL state is changed (phase 8 stage 2): the GL code set
    /// these and put back the depth write and blending after the draw; what it left differently (the cull face off, the blend factors) is read by
    /// no later draw (docs/renderer-native.md 8.6). Faithful draws the game's quad; Meitou the polar grid with <see cref="Animate"/>'s motion.
    /// </summary>
    /// <param name="time">Animation time; the game's unit for it is Unknown (the viewer uses real hours). Meitou uses the game clock instead.</param>
    public void Draw(Matrix4x4 viewProjection, Vector3 eye, WorldLighting light, SkyColours colours, float time, float extent,
        ReflectionPass? reflection = null, Matrix4x4? relative = null)
    {
        if (WaterWanted)
        {
            EnsureMaps();
            if (Meitou) EnsureGrid();
        }

        var targets = Gpu.CurrentTargets();
        bool meitouWater = Meitou && _meitouReady;
        bool useGrid = meitouWater && _grid is not null && _gridIndices is not null;
        bool warmMeitou = meitouWater && !useGrid && ReflectionWarm;
        bool useMeitou = useGrid || warmMeitou;
        var view = View(viewProjection, eye, time, light, relative);
        if (meitouWater && WaterFeatures.Underwater && _underwater is not null && !_underwaterWarmed)
        {
            var uwState = UnderwaterState();
            Gpu.Pipelines.Get(uwState.Pipeline(_underwater.Gpu, _underwater.Layout, _underwater.Topology, targets.Formats, "water underwater"));
            _underwaterWarmed = true;
        }
        if (IsUnderwater(eye))
        {
            DrawUnderwater(targets, in view, eye, light, colours, _waves.NormalTime, extent);
            return;
        }
        var p = useMeitou ? MeitouProgram() : _faithful;
        var c = PrepareConstants(useMeitou, eye, light, colours, useMeitou ? _waves.NormalTime : time, extent, reflection, targets, in view);
        var slice = Gpu.Frame.WriteConstants(MemoryMarshal.AsBytes(new ReadOnlySpan<WaterConstants>(in c)), _uniformAlign);
        var set = ConstantSet(slice.Handle);
        var cmd = Gpu.BeginGuest(useMeitou ? "water meitou" : "water");
        var state = WaterState(targets);
        SetDynamicState(cmd, targets, state);
        _frame.Bind(cmd, p.Gpu, in view);
        uint offset = (uint)slice.Offset;
        cmd.BindSets(p.Gpu, ConstantsSet, new ReadOnlySpan<GpuSet>(in set), new ReadOnlySpan<uint>(in offset));
        cmd.BindPipeline(Gpu.Pipelines.Get(state.Pipeline(p.Gpu, p.Layout, p.Topology, targets.Formats, useMeitou ? "water meitou" : "water")));
        if (useGrid)
        {
            cmd.BindVertexBuffers(0, [new GpuBufferBinding(_grid!.Handle, 0)]);
            cmd.BindIndexBuffer(new GpuBufferBinding(_gridIndices!.Handle, 0, _gridIndices.Size), IndexKind.U32);
            DrawGrid(cmd, view.ViewProjection, eye, extent);
        }
        else if (warmMeitou)
        {
            cmd.BindVertexBuffers(0, p.Vertices);
            cmd.Draw(3);
        }
        else
        {
            cmd.BindVertexBuffers(0, p.Vertices);
            cmd.Draw(_quadVertices);
        }
        Gpu.EndGuest(cmd);
    }

    /// <summary>
    /// Fullscreen underwater view pass when the camera dips below <see cref="WorldWater.Height"/>.
    /// </summary>
    void DrawUnderwater(PassTargets targets, in ViewConstants view, Vector3 eye, WorldLighting light, SkyColours colours, float time, float extent)
    {
        var p = UnderwaterProgram();
        var c = PrepareConstants(meitouWater: true, eye, light, colours, time, extent, reflection: null, targets, in view);
        var slice = Gpu.Frame.WriteConstants(MemoryMarshal.AsBytes(new ReadOnlySpan<WaterConstants>(in c)), _uniformAlign);
        var set = ConstantSet(slice.Handle);
        var cmd = Gpu.BeginGuest("water underwater");
        var state = UnderwaterState();
        SetDynamicState(cmd, targets, state);
        _frame.Bind(cmd, p.Gpu, in view);
        uint offset = (uint)slice.Offset;
        cmd.BindSets(p.Gpu, ConstantsSet, new ReadOnlySpan<GpuSet>(in set), new ReadOnlySpan<uint>(in offset));
        cmd.BindPipeline(Gpu.Pipelines.Get(state.Pipeline(p.Gpu, p.Layout, p.Topology, targets.Formats, "water underwater")));
        cmd.Draw(3);
        Gpu.EndGuest(cmd);
    }

    /// <summary>
    /// Fullscreen blend-off, depth-off draw state shared by <see cref="DrawUnderwater"/> and its startup pipeline warmup.
    /// </summary>
    DrawState UnderwaterState() => Gpu.CurrentState() with { Cull = CullMode.None, DepthTest = false, DepthWrite = false, Blend = BlendState.Off };

    /// <summary>
    /// What the GL code's Enable(DepthTest), DepthMask(false), Disable(CullFace), Enable(Blend) and BlendFunc made of the pass's state (the
    /// depth test and blending only with the attachment they need, as VkGl's CurrentState).
    /// </summary>
    DrawState WaterState(PassTargets targets)
    {
        bool hasDepth = targets.Formats.Depth != InternalFormat.None, hasColour = targets.Formats.Colour != InternalFormat.None;
        return Gpu.CurrentState() with
        {
            Cull = CullMode.None,
            DepthTest = hasDepth,
            DepthWrite = false,
            Blend = hasColour ? AlphaBlend : BlendState.Off,
        };
    }

    /// <summary>
    /// The pass's viewport and scissor and the draw's raster, depth and bias state into <paramref name="cmd"/>.
    /// </summary>
    static void SetDynamicState(IGpuCommandList cmd, PassTargets targets, DrawState state)
    {
        cmd.SetViewport(targets.Viewport);
        cmd.SetScissor(targets.Scissor);
        cmd.SetRaster(state.Cull, state.Front);
        cmd.SetDepth(state.DepthTest, state.DepthWrite, state.Compare);
        cmd.SetDepthBias(state.BiasEnable, state.BiasConstant, state.BiasSlope);
    }

    /// <summary>
    /// The camera (eye-relative: <paramref name="relative"/>, else from <paramref name="viewProjection"/>), the animation <paramref name="time"/> and
    /// the light's direction and fog as <see cref="ViewConstants"/>.
    /// </summary>
    static ViewConstants View(Matrix4x4 viewProjection, Vector3 eye, float time, WorldLighting light, Matrix4x4? relative)
    {
        return new ViewConstants
        {
            ViewProjection = RenderOrigin.ViewProjection(viewProjection, eye, relative),
            Eye = eye,
            Time = time,
            LightDir = light.SunDirection,
            FogColour = light.FogColour,
            FogDistance = light.FogDistance,
        };
    }

    /// <summary>
    /// The water's constants for a draw: its own values, the light and the sky colours, then the height uniforms (<see cref="SetHeights"/>) and
    /// the maps' bindless indices (<see cref="SetMaps"/>).
    /// </summary>
    WaterConstants PrepareConstants(bool meitouWater, Vector3 eye, WorldLighting light, SkyColours colours, float time, float extent,
        ReflectionPass? reflection, PassTargets targets, in ViewConstants view)
    {
        var (glintDirection, glintColour) = light.Glint;
        if (meitouWater) glintColour *= GlintCloudFade(GlintCloudShade, Overcast);
        bool reflect = reflection is { Valid: true };
        bool refract = meitouWater && (Refraction || _eyeUnderwater) && _refraction is not null && _refractionFrame == Gpu.Frame.Number;
        Matrix4x4.Invert(view.ViewProjection, out var invVp);
        var c = new WaterConstants
        {
            Params = new Vector4(WorldWater.Height, (float)WorldLayout.HalfWorldSize, _gridStep, time),
            CentreExtent = new Vector4(eye.X, eye.Z, extent, Lean ? 1f : 0f),
            SeaA = _seaA,
            SeaB = _seaB,
            SeaColour = new Vector4(_seaColour, extent / 1.5f),
            SunDir = new Vector4(light.SunDirection, meitouWater ? GridHeight(eye) : 0f),
            SunColour = new Vector4(light.SunColour, 0f),
            GlintDir = new Vector4(glintDirection, SeaCalm),
            GlintColour = new Vector4(glintColour, 1f - Planetshine.Weight(colours.Sun.Y)),
            Ocean = OceanUniform(),
            SwellHeights = SwellHeightsUniform(),
            ShoreRect = _shore is { Ready: true } s ? s.Rect : Vector4.Zero,
            Shore = _waves.Shore,
            WaveFade = new Vector4(WaveFadeStart, WaveFadeEnd, ShoreFadeStart, ShoreFadeEnd),
            Clarity = new Vector4(1f / Math.Max(Clarity, 0.01f), Math.Clamp(FarClarity, 0f, 1f), Math.Max(ClearDistance, 100f),
                Gpu.RenderTargetsBottomUp ? 0f : 1f),
            ScreenReflect = new Vector4(1f / Math.Max(targets.Width, 1), 1f / Math.Max(targets.Height, 1), reflect ? 1f : 0f, refract ? 1f : 0f),
            ReflectionViewProjection = reflect ? reflection!.ViewProjection : Matrix4x4.Identity,
            InverseViewProjection = invVp,
            SkySun = new Vector4(colours.Sun, 0f),
            SkyZenith = new Vector4(colours.Zenith, 0f),
            SkyHorizon = new Vector4(colours.Horizon, 0f),
            SkySunColour = new Vector4(colours.SunColour, colours.Twilight),
        };
        var g = Gpu.Globals;
        SetHeights(ref c, g);
        SetMaps(ref c, g, reflection, reflect, refract);
        return c;
    }

    /// <summary>
    /// The heights' uniforms from the frame globals (<see cref="TerrainShaders.HeightFunctions"/>), the whole world when the terrain published
    /// none.
    /// </summary>
    static void SetHeights(ref WaterConstants c, FrameGlobals g)
    {
        float half = (float)WorldLayout.HalfWorldSize;
        var world = new Vector4(-half, -half, half, half);
        c.CoarseRect = ReadGlobal(g, "uCoarseRect", world);
        c.FineRect = ReadGlobal(g, "uFineRect", world);
        var coarseCells = ReadGlobal(g, "uCoarseCells", Vector2.One);
        var fineCells = ReadGlobal(g, "uFineCells", Vector2.One);
        float fineBand = ReadGlobal(g, "uFineBand", 1f);
        int hasFine = ReadGlobal(g, "uHasFine", 0);
        c.CoarseCellsFineBand = new Vector4(coarseCells, fineBand, hasFine != 0 ? 1f : 0f);
        c.FineCells = new Vector4(fineCells, 0f, 0f);
    }

    /// <summary>
    /// The shaders' <c>uOcean</c>: <see cref="WindWaveMaps.Uniform"/> (zero without the open waves).
    /// </summary>
    Vector4 OceanUniform() => _windWaves?.Uniform ?? Vector4.Zero;

    /// <summary>
    /// The open waves' bindless indices: the displacement and the surface; the array stand-in while not ready.
    /// </summary>
    void SetOceanMaps(ref WaterConstants c)
    {
        c.OceanMap = c.OceanSurface = _standInArray;
        if (_windWaves is { Ready: true } wind)
        {
            c.OceanMap = _oceanMap.Index(wind.Displacement);
            c.OceanSurface = _oceanSurface.Index(wind.Surface);
        }
    }

    /// <summary>
    /// The bindless indices of the water's maps, the ocean's and the shore's, the heights, the reflection (<paramref name="reflect"/>), the
    /// refraction (<paramref name="refract"/>) and the scene's depth; a stand-in for each one absent this frame.
    /// </summary>
    void SetMaps(ref WaterConstants c, FrameGlobals g, ReflectionPass? reflection, bool reflect, bool refract)
    {
        if (_maps is { } maps)
        {
            c.ColourMap = _mapTextures[0].Index(maps[0].Sampled());
            c.FlowMap = _mapTextures[1].Index(maps[1].Sampled());
            c.NormalMap = _mapTextures[2].Index(maps[2].Sampled());
            c.ParamsA = _mapTextures[3].Index(maps[3].Sampled());
            c.ParamsB = _mapTextures[4].Index(maps[4].Sampled());
            c.RainMap = _mapTextures[5].Index(maps[5].Sampled());
            c.FoamMap = _mapTextures[6].Index(maps[6].Sampled());
            c.RiverMap = _mapTextures[7].Index(maps[7].Sampled());
            c.ScumIndex = _mapTextures[8].Index(maps[8].Sampled());
        }
        else
        {
            uint standIn = Gpu.StandIn2D;
            c.ColourMap = c.FlowMap = c.NormalMap = c.ParamsA = c.ParamsB = c.RainMap = c.FoamMap = c.RiverMap = c.ScumIndex = standIn;
        }
        c.ScumMap = _scumDiffuseArray is { } sd ? _scumMap.Index(sd.Sampled()) : _standInArray;
        c.ScumNormal = _scumNormalArray is { } sn ? _scumNormal.Index(sn.Sampled()) : _standInArray;
        SetOceanMaps(ref c);
        c.ShoreMap = _shore is { Ready: true } readyShore ? _shoreMap.Index(readyShore.Sampled()) : Gpu.StandIn2D;
        c.HeightCoarse = _heightCoarse.IndexOr(g.Texture("uHeightCoarse")?.Invoke() ?? default, Gpu.StandIn2D);
        c.HeightFine = _heightFine.IndexOr(g.Texture("uHeightFine")?.Invoke() ?? default, Gpu.StandIn2D);
        c.ReflectionMap = reflect ? _reflectionMap.Index(reflection!.Sampled) : Gpu.StandIn2D;
        c.RefractionMap = refract
            ? _refractionMap.Index(new SampledTexture(Gpu.Samplers.Get(ClampLinear), _refraction!.View()))
            : Gpu.StandIn2D;
        bool depth = _sceneDepthCopy is not null && _sceneDepthFrame == Gpu.Frame.Number;
        c.DepthPlanes = new Vector4(_sceneDepthPlanes, depth ? 1f : 0f, WaterFeatures.SurfaceBits());
        c.SceneDepthMap = depth ? _sceneDepthMap.Index(new SampledTexture(Gpu.Samplers.Get(ClampNearest), _sceneDepthCopy!.View())) : Gpu.StandIn2D;
        SetRippleMap(ref c);
        SetWakeMap(ref c);
    }

    /// <summary>
    /// The laid foam's field, window and shape (the stand-in and 0 in w while there is none to draw).
    /// </summary>
    void SetWakeMap(ref WaterConstants c)
    {
        bool laid = _wakes is { } field && field.Ready(WaveSeconds);
        c.WakeMap = laid ? _wakeMap.Index(_wakes!.Surface) : Gpu.StandIn2D;
        c.WakeWindow = laid ? _wakes!.Window : default;
        c.WakeShape = new Vector4(WakeField.Reach, 1f / (WakeField.Side * WakeField.Texel), WakeField.Texel, laid ? _wakes!.Decay(WaveSeconds) : 0f);
    }

    /// <summary>
    /// The contact ripples' field, window and shape (the stand-in and 0 in w while there is no field to draw).
    /// </summary>
    void SetRippleMap(ref WaterConstants c)
    {
        bool ripple = WaterContact.Enabled && _ripples is { Ready: true };
        c.RippleMap = ripple ? _rippleMap.Index(_ripples!.Surface) : Gpu.StandIn2D;
        var (window, rippleHalf) = _ripples?.Window ?? default;
        c.RippleWindow = window;
        c.RippleShape = new Vector4(rippleHalf, 1f / (WaterRipples.Side * WaterRipples.Texel), WaterRipples.Texel, ripple ? 1f : 0f);
    }

    /// <summary>
    /// A published uniform's value from the frame globals (<paramref name="fallback"/> when not published).
    /// </summary>
    static T ReadGlobal<T>(FrameGlobals globals, string name, T fallback) where T : unmanaged
    {
        var value = fallback;
        var bytes = MemoryMarshal.AsBytes(new Span<T>(ref value));
        return globals.UniformValue(name)?.TryRead(bytes) == true ? value : fallback;
    }

    /// <summary>
    /// The constants set for this frame's buffer, made once per buffer.
    /// </summary>
    GpuSet ConstantSet(GpuBuffer buffer)
    {
        ulong key = (ulong)buffer.Index;
        if (!_constantSet.IsNull && key == _constantSetKey) return _constantSet;
        if (!_constantSets.TryGetValue(key, out var made))
            _constantSets[key] = made = Gpu.AllocateConstantSet(_constantsLayout, buffer, (ulong)sizeof(WaterConstants));
        (_constantSetKey, _constantSet) = (key, made);
        return made;
    }

    #endregion
}