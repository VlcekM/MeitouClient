using System.Diagnostics;
using System.Numerics;
using Meitou.Content;
using Meitou.Data;
using Meitou.Data.Ogre;
using Meitou.Data.World;

using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Profiling;
using Meitou.Game.Rendering.Shadows;
using Meitou.Game.Rendering.Terrain;

namespace Meitou.Game.Rendering.Sky;

/// <summary>
/// The simple colour model the world view's sky had before the atmosphere (<c>--simple-sky</c>, key B): zenith and horizon colours from the sun's
/// height, a warm band at sunrise and sunset, the sun disc. Also the record that carries the sky's colours to the water shader. The game's sky (<see
/// cref="SkyRenderer"/>, docs/formats/sky.md) fills it from its own numbers.
/// </summary>
public readonly record struct SkyColours(Vector3 Sun, Vector3 Zenith, Vector3 Horizon, Vector3 SunColour, float Twilight)
{
    /// <summary>
    /// Hermite smoothstep of <paramref name="x"/> between <paramref name="a"/> and <paramref name="b"/> (0 below, 1 above).
    /// </summary>
    static float Smooth(float a, float b, float x)
    {
        float t = Math.Clamp((x - a) / (b - a), 0, 1);
        return t * t * (3 - 2 * t);
    }

    /// <summary>
    /// The simple model's colours for a sun direction: night to day by the sun's height, the warm twilight band at the horizon, the sun's colour
    /// fading out just below it.
    /// </summary>
    public static SkyColours For(Vector3 sun)
    {
        float e = sun.Y;
        float day = Smooth(-0.12f, 0.2f, e);
        float twilight = 1 - Smooth(0, 0.35f, MathF.Abs(e + 0.02f));
        var zenith = Vector3.Lerp(new(0.01f, 0.015f, 0.035f), new(0.20f, 0.40f, 0.72f), day);
        var horizon = Vector3.Lerp(new(0.03f, 0.035f, 0.06f), new(0.70f, 0.76f, 0.82f), day);
        horizon = Vector3.Lerp(horizon, new(0.90f, 0.55f, 0.32f), twilight * 0.55f * Smooth(-0.15f, 0.0f, e));
        var sunColour = Vector3.Lerp(new(1.0f, 0.55f, 0.3f), new(1.0f, 0.96f, 0.9f), Smooth(0, 0.4f, e)) * Smooth(-0.04f, 0.04f, e);
        return new SkyColours(sun, zenith, horizon, sunColour, twilight);
    }

    /// <summary>
    /// Light for the world shaders; <paramref name="fogDistance"/> is where the haze is complete.
    /// </summary>
    public WorldLighting Lighting(float fogDistance)
    {
        // Below the horizon the shaders still get a direction (lit faces stay lit) but no sun colour.
        var dir = Sun.Y > 0.02f ? Sun : Vector3.Normalize(new Vector3(Sun.X, 0.02f, Sun.Z));
        var ambientSky = (Horizon * 0.7f + Zenith * 0.3f) * 0.5f + new Vector3(0.01f);
        var ambientGround = Horizon * 0.28f + new Vector3(0.01f);
        return new WorldLighting(dir, SunColour, ambientSky, ambientGround, Horizon, fogDistance);
    }
}

/// <summary>
/// The world view's sky, light and haze (docs/formats/sky.md, docs/formats/lighting.md). Game mode (<see cref="Physical"/>): SkyX's sky drawn per
/// pixel with the game's options, the sun's colour taken from SkyX the way the game's sky controller takes it, the deferred lighting pass's
/// image-based light (<c>mp_irradiance.dds</c>, <c>mp_specularity.dds</c>) and per-biome ambient map, and the exposure band of the game's HDR
/// composite (<see cref="MinLuminance"/>, <see cref="MaxLuminance"/>). Simple mode is the old colour model. A shader that wants any of it includes
/// <see cref="AtmosphereShaders.Functions"/> and gets its uniforms from <see cref="Apply"/>.
/// </summary>
public sealed unsafe class SkyRenderer : IDisposable
{
    #region Fields

    /// <summary>
    /// The simple sky's and the physical sky's native programs (docs/renderer-native.md 7.1, wave 3 agent D): the same SPIR-V as the GL programs
    /// they replace.
    /// </summary>
    readonly SkyProg _simple, _sky;

    /// <summary>
    /// The physical sky program with <see cref="HighClouds"/> compiled in; created lazily when <see cref="HighClouds.Enabled"/> is turned on so
    /// the default sky shader stays small and avoids compiling the high-cloud noise tree when unused.
    /// </summary>
    SkyProg? _skyHighClouds;

    /// <summary>
    /// The cut-down copies of the physical sky whose pipelines are made before its first one on a new device or driver (#2142).
    /// </summary>
    readonly SkyPipelineProbes _probes;

    /// <summary>
    /// The driver faulted making the physical sky's pipeline (or a probe's) in an earlier run on this device and driver: the simple sky is drawn.
    /// </summary>
    readonly bool _physicalFaulted;

    /// <summary>
    /// The driver faulted making the high clouds' sky pipeline in an earlier run: the physical sky is drawn without them.
    /// </summary>
    readonly bool _highCloudsFaulted;

    /// <summary>
    /// The probes are made before the physical sky's first pipeline: it was never made on this device and driver.
    /// </summary>
    bool _probesDue;

    /// <summary>
    /// The sky's textures and the game's lighting textures.
    /// </summary>
    readonly SkyTextures _textures;

    /// <summary>
    /// Precomputed 2D LUT of <see cref="AtmosphereMedium"/>'s distance-and-elevation basis integrals and opaque-distance target.
    /// </summary>
    readonly AtmosphereVolumeLut _volumeLut;

    /// <summary>
    /// The code mods' lighting hooks' textures on this device (made with the frame globals).
    /// </summary>
    LightingHookTextures? _hookTextures;

    /// <summary>
    /// Times the sky pass on the GPU.
    /// </summary>
    readonly PassTimer _skyTimer;

    /// <summary>
    /// The GPU times read back this frame (scratch).
    /// </summary>
    readonly List<double> _gpuSamples = [];

    /// <summary>
    /// The sum of the GPU times in the running mean (ms; halved with the count past 120 samples).
    /// </summary>
    double _gpuTotal;

    /// <summary>
    /// The samples in the running mean.
    /// </summary>
    int _gpuCount;

    /// <summary>
    /// The cloud layer's offset (world units), moved by the wind (<see cref="StepClouds(float)"/>).
    /// </summary>
    (double X, double Z) _cloudOffset;

    /// <summary>
    /// The high clouds' clock in seconds.
    /// </summary>
    double _highCloudSeconds;

    /// <summary>
    /// The real time since the clouds last stepped.
    /// </summary>
    readonly Stopwatch _cloudClock = new();

    /// <summary>
    /// This frame's sky state (<see cref="Prepare(Vector3, float, float)"/>): sun, light, cloud lights, luminance band, night air.
    /// </summary>
    State _state;

    /// <summary>
    /// The sun direction the physical state was last built for (NaN: never).
    /// </summary>
    Vector3 _builtSun = new(float.NaN);

    /// <summary>
    /// The planetshine, sun and ambient settings the physical state was last built with.
    /// </summary>
    (bool On, float Strength, Vector3 Albedo, bool Air, float Sun, float Ambient, float NightAmbient) _builtPlanetshine;

    /// <summary>
    /// The weather the physical state was last built with.
    /// </summary>
    SkyWeather? _builtWeather;

    /// <summary>
    /// The sky colour multiplier the physical state was last built with.
    /// </summary>
    Vector3 _builtTint;

    /// <summary>
    /// A physical state was built (false after a simple one): the next physical prepare builds again.
    /// </summary>
    bool _builtPhysical;

    /// <summary>
    /// The values the published getters share, computed once per <c>ApplyGlobals</c> call (<see cref="FrameGlobals.ApplyCount"/>) instead of once
    /// per name.
    /// </summary>
    AtmosphereUniforms _published;

    /// <summary>
    /// The <see cref="FrameGlobals.ApplyCount"/> <see cref="_published"/> was computed at (-1: never).
    /// </summary>
    int _publishedAt = -1;

    /// <summary>
    /// With <see cref="Planetshine"/>, by night (faded like <see cref="NightAmbientStrength"/>), a darker biome's ambient colour is raised, hue kept,
    /// to this luminance: that of D6D6DB, the most common biome ambient. The swamp's 827A47 (0.47) would otherwise leave its night near black.
    /// </summary>
    public const float NightAmbientFloor = 0.84f;

    /// <summary>
    /// The night ambient's multiple of the game's at <see cref="NightAmbientStrength"/> 1.
    /// </summary>
    public const float NightAmbientBase = 1.2f;

    /// <summary>
    /// The viewer's height band (its own choice; no game behaviour exists up there) over which the game's haze, which measures from SkyX's fixed eye
    /// near the ground, gives way to the physical haze: none below <see cref="AltitudeBandStart"/>, all of it above <see cref="AltitudeBandEnd"/>.
    /// </summary>
    public const float AltitudeBandStart = 5100, AltitudeBandEnd = 18700;

    /// <summary>
    /// The default star brightness gain.
    /// </summary>
    public const float DefaultStarGain = 20;

    /// <summary>
    /// How far below the flight height the weather fog starts to thin (viewer choice).
    /// </summary>
    public const float FlightFogFade = 500;

    /// <summary>
    /// The weather fog's own ease-in-out term (<c>1 - 2 (1 - a)^2</c>) counts as complete from 0.9998, as <see cref="FogVolumes.CullAlpha"/> does.
    /// </summary>
    const float FogComplete = 0.9998f;

    #endregion

    /// <summary>
    /// The renderer whose uniforms <see cref="Apply"/> sets (there is one per world view).
    /// </summary>
    public static SkyRenderer? Active { get; private set; }

    #region Shaders

    /// <summary>
    /// GLSL for shaders that look up the sky colour for a direction: <c>skyColour(dir, disc)</c> (what the water reflects).
    /// </summary>
    public static readonly string SkyFunctions = AtmosphereShaders.Functions + """

        uniform vec3 uSkySun;
        uniform vec3 uSkyZenith;
        uniform vec3 uSkyHorizon;
        uniform vec3 uSkySunColour;
        uniform float uSkyTwilight;
        vec3 skySimple(vec3 dir, bool disc)
        {
            float up = clamp(dir.y, 0.0, 1.0);
            float t = pow(up, 0.45);
            vec3 c = mix(uSkyHorizon, uSkyZenith, t);
            float toward = max(dot(dir, uSkySun), 0.0);
            c += vec3(1.0, 0.6, 0.3) * pow(toward, 6.0) * uSkyTwilight * 0.45 * (1.0 - t);
            c += uSkySunColour * pow(toward, 64.0) * 0.25;
            if (disc) c += uSkySunColour * smoothstep(0.99955, 0.9998, toward) * 3.0;
            return c;
        }
        vec3 skyColour(vec3 dir, bool disc) { return uAtmoParams.x > 0.5 ? atmoSky(dir) : skySimple(dir, disc); }
        """;

    /// <summary>
    /// The fullscreen vertex stage: one triangle covering the screen, at the depth no surface has (the cleared value), so the scene's sky can be
    /// drawn after its surfaces, where none was drawn (Draw's behind); with its NDC position.
    /// </summary>
    const string Vertex = "#version 330 core\n" + DepthConvention.Glsl + """
        out vec2 vNdc;
        void main()
        {
            vec2 p = vec2((gl_VertexID & 1) * 4.0 - 1.0, (gl_VertexID & 2) * 2.0 - 1.0);
            vNdc = p;
            gl_Position = vec4(p, DEPTH_SKY, 1.0);
        }
        """;

    /// <summary>
    /// The simple sky's fragment stage: the old colour model per pixel, with the sun disc.
    /// </summary>
    const string SimpleFragment = "#version 330 core\n" + DepthConvention.Glsl + """

        in vec2 vNdc;
        out vec4 fragColour;
        uniform mat4 uInverseViewProjection;
        uniform vec3 uSkySun;
        uniform vec3 uSkyZenith;
        uniform vec3 uSkyHorizon;
        uniform vec3 uSkySunColour;
        uniform float uSkyTwilight;
        void main()
        {
            vec4 a = uInverseViewProjection * vec4(vNdc, DEPTH_NEAREST, 1.0);   // the near plane, then the far one, under either depth convention
            vec4 b = uInverseViewProjection * vec4(vNdc, DEPTH_SKY, 1.0);
            vec3 dir = normalize(b.xyz / b.w - a.xyz / a.w);
            float up = clamp(dir.y, 0.0, 1.0);
            float t = pow(up, 0.45);
            vec3 c = mix(uSkyHorizon, uSkyZenith, t);
            float toward = max(dot(dir, uSkySun), 0.0);
            c += vec3(1.0, 0.6, 0.3) * pow(toward, 6.0) * uSkyTwilight * 0.45 * (1.0 - t);
            c += uSkySunColour * pow(toward, 64.0) * 0.25;
            c += uSkySunColour * smoothstep(0.99955, 0.9998, toward) * 3.0;
            fragColour = vec4(c, 1.0);
        }
        """;

    /// <summary>
    /// The sky's own GLSL, for a backend that compiles the sky itself (the Metal path): the fullscreen vertex shader and the simple fragment shader.
    /// </summary>
    public static (string Vertex, string SimpleFragment) SimpleShader => (Vertex, SimpleFragment);

    /// <summary>
    /// The sky's own GLSL, the physical sky's fragment shader with it.
    /// </summary>
    public static (string Vertex, string Fragment) PhysicalShader => (Vertex, SkyFragment);

    /// <summary>
    /// The procedural stars' look, in pixels (the Meitou <c>stars</c> switch): the core's Gaussian sigma, and for stars brighter than <see
    /// cref="StarHaloFrom"/> a wider halo (sigma <see cref="StarHaloSigma"/> + <see cref="StarHaloGrow"/> × brightness, a share <see
    /// cref="StarHaloShare"/> of the brightness above the threshold, at most <see cref="StarHaloMax"/>).
    /// </summary>
    public const float StarSigma = 0.7f, StarCoreReach = 2.2f, StarHaloFrom = 0.4f, StarHaloSigma = 1.8f, StarHaloGrow = 1.6f,
        StarHaloShare = 0.25f, StarHaloMax = 0.5f;

    // The Meitou night sky (the `stars` switch; docs/formats/sky.md "Meitou night sky"): procedural point stars on the celestial sphere, evaluated
    // per pixel. StarField / NightAtmosphere (Meitou.Data) are the reference for every number here.

    /// <summary>
    /// The Meitou night sky (the <c>stars</c> switch; docs/formats/sky.md "Meitou night sky"): procedural point stars on the celestial sphere,
    /// evaluated per pixel. StarField and NightAtmosphere (Meitou.Data) are the reference for every number here.
    /// </summary>
    static readonly string StarShader = $$"""

        uniform vec4 uStarsMeitou;     // x: 1 stars computed, -1 Meitou but the sun is up (none), 0 the game's texture; y: layers drawn; z: seconds (twinkle); w: star gain
        uniform vec4 uCelX, uCelY, uCelZ;   // the celestial axes in world coordinates (the rows of the world -> celestial turn)
        const float STAR_SIGMA = {{F(StarSigma)}};
        const float STAR_GAMMA = {{F(StarField.BrightnessGamma)}};
        const vec3 EXTINCTION = {{Vec3(NightAtmosphere.ExtinctionPerAirMass)}};
        const vec4 STAR_A[3] = vec4[3]({{string.Join(", ", StarField.Layers.Select(l => Vec4(l.Cells, l.Count / (4 * MathF.PI), l.BrightestMagnitude, MathF.Pow(10, l.Slope * (l.FaintestMagnitude - l.BrightestMagnitude)))))}});
        const vec4 STAR_B[3] = vec4[3]({{string.Join(", ", StarField.Layers.Select(l => Vec4(1 / (l.Slope * MathF.Log(10)), 0, l.ReachPixels, 0)))}});
        const vec3 STAR_COLOUR[{{StarColours.TableSize}}] = vec3[{{StarColours.TableSize}}]({{string.Join(", ", StarColours.Table().Select(Vec3))}});

        // pcg3d, as StarField.Pcg3d.
        uvec3 starHash(uvec3 v)
        {
            v = v * 1664525u + 1013904223u;
            v.x += v.y * v.z; v.y += v.z * v.x; v.z += v.x * v.y;
            v ^= v >> 16u;
            v.x += v.y * v.z; v.y += v.z * v.x; v.z += v.x * v.y;
            return v;
        }
        // The one-word hash (PCG, O'Neill) of a cell id that decides whether the cell has a star: StarField.Pcg1.
        uint starHash1(uint v)
        {
            uint state = v * 747796405u + 2891336453u;
            uint word = ((state >> ((state >> 28u) + 4u)) ^ state) * 277803737u;
            return (word >> 22u) ^ word;
        }
        // The cube face of a direction (the largest component's axis) and the position on it, -1..1: StarField.Face.
        int starFace(vec3 d, out vec2 uv, out float m)
        {
            vec3 a = abs(d);
            if (a.x >= a.y && a.x >= a.z) { m = a.x; uv = d.yz / m; return d.x > 0.0 ? 0 : 1; }
            if (a.y >= a.z) { m = a.y; uv = d.xz / m; return d.y > 0.0 ? 2 : 3; }
            m = a.z; uv = d.xy / m;
            return d.z > 0.0 ? 4 : 5;
        }
        vec3 starFaceDir(int face, vec2 q)
        {
            float s = (face & 1) == 0 ? 1.0 : -1.0;
            int k = face >> 1;
            return k == 0 ? vec3(s, q.x, q.y) : (k == 1 ? vec3(q.x, s, q.y) : vec3(q.x, q.y, s));
        }
        vec2 starPick(vec3 v, int k) { return k == 0 ? v.yz : (k == 1 ? v.xz : v.xy); }
        float starComp(vec3 v, int k) { return k == 0 ? v.x : (k == 1 ? v.y : v.z); }

        // The light of the procedural stars at one pixel (texture units): the two or four cells of each layer nearest the pixel, a star a Gaussian of
        // STAR_SIGMA pixels with its energy kept (peak = brightness / (2 pi sigma^2)), the brightest with a wider halo. toPixels maps the face's units to pixels.
        vec3 starPoints(int face, vec2 uv, mat2 toPixels, int layers, float seconds, float twinkle)
        {
            vec3 sum = vec3(0.0);
            float pixelUv = inversesqrt(abs(toPixels[0].x * toPixels[1].y - toPixels[1].x * toPixels[0].y));   // face units per pixel
            for (int L = 0; L < layers; L++)
            {
                vec4 A = STAR_A[L], B = STAR_B[L];
                float n = A.x;
                int ni = int(n);
                vec2 g = (uv * 0.5 + 0.5) * n;
                vec2 cell = floor(g);
                vec2 fr = g - cell;
                ivec2 base = ivec2(cell);
                // A neighbouring cell's star can reach this pixel only from within B.z pixels of the shared edge (a star's spot is cut off there): look at the
                // neighbours on the sides that near, usually none or one, up to the diagonal one. A bright layer's cells are large, its reach (the halo) long.
                float reach = min(0.5, B.z * pixelUv * n * 0.5);
                ivec2 nb = ivec2(fr.x < reach ? -1 : (fr.x > 1.0 - reach ? 1 : 0), fr.y < reach ? -1 : (fr.y > 1.0 - reach ? 1 : 0));
                for (int k = 0; k < 4; k++)
                {
                    if (((k & 1) != 0 && nb.x == 0) || ((k & 2) != 0 && nb.y == 0)) continue;
                    ivec2 ic = base + ivec2((k & 1) != 0 ? nb.x : 0, (k & 2) != 0 ? nb.y : 0);
                    if (ic.x < 0 || ic.y < 0 || ic.x >= ni || ic.y >= ni) continue;
                    vec2 centre = (vec2(ic) + 0.5) * (2.0 / n) - 1.0;
                    // The cell's chance of a star (StarField.CellChance) against a one-word hash of the cell (StarField.Pcg1); the full three-word hash only for the stars.
                    float w3 = 1.0 + dot(centre, centre);
                    float chance = A.y * (4.0 / (n * n)) * inversesqrt(w3) / w3;
                    float draw = float(starHash1(((uint(L * 6 + face) * 256u + uint(ic.y)) * 256u + uint(ic.x))) >> 16u) * (1.0 / 65536.0);
                    if (draw >= chance) continue;
                    uvec3 h = starHash(uvec3(uint(ic.x), uint(ic.y), uint(face + 8 * L)));
                    vec2 j =vec2(float(h.y & 0xFFFFu), float(h.y >> 16u)) * (1.0 / 65536.0);
                    vec2 lo = vec2(ic.x == 0 ? {{F(StarField.FaceEdgeMargin)}} : {{F(StarField.CellMargin)}}, ic.y == 0 ? {{F(StarField.FaceEdgeMargin)}} : {{F(StarField.CellMargin)}});
                    vec2 hi = vec2(ic.x == ni - 1 ? {{F(1 - StarField.FaceEdgeMargin)}} : {{F(1 - StarField.CellMargin)}}, ic.y == ni - 1 ? {{F(1 - StarField.FaceEdgeMargin)}} : {{F(1 - StarField.CellMargin)}});
                    vec2 suv = (vec2(ic) + mix(lo, hi, j)) * (2.0 / n) - 1.0;
                    vec2 px = toPixels * (suv - uv);
                    float r2 = dot(px, px);
                    if (r2 > B.z * B.z) continue;   // out of the layer's reach: no need for the star's brightness
                    float mag = A.z + log(1.0 + float(h.z & 0xFFFFu) * (1.0 / 65536.0) * (A.w - 1.0)) * B.x;
                    float b = pow(10.0, -0.4 * STAR_GAMMA * mag);
                    if (r2 > (b > {{F(StarHaloFrom)}} ? 400.0 : {{F(StarCoreReach * StarCoreReach)}})) continue;
                    float sigma2 = STAR_SIGMA * STAR_SIGMA;
                    float e = b * exp(-r2 / (2.0 * sigma2)) / (6.2831853 * sigma2);
                    if (b > {{F(StarHaloFrom)}})
                    {
                        float hs = {{F(StarHaloSigma)}} + {{F(StarHaloGrow)}} * b, hs2 = hs * hs;
                        e += min((b - {{F(StarHaloFrom)}}) * {{F(StarHaloShare)}}, {{F(StarHaloMax)}}) * b * exp(-r2 / (2.0 * hs2)) / (6.2831853 * hs2);
                    }
                    // Twinkle: low stars only (the amplitude is 0 high up), two slow sines at random rates, fainter stars more.
                    if (twinkle > 0.0)
                    {
                        float p1 = float(h.x >> 16u) * (1.0 / 65536.0), p2 = fract(p1 * 37.17);
                        e *= max(1.0 + twinkle * (1.0 - 0.5 * min(b, 1.0)) * (0.6 * sin(seconds * (4.0 + 5.0 * p1) + 40.0 * p1) + 0.4 * sin(seconds * (9.0 + 7.0 * p2) + 40.0 * p2)), 0.0);
                    }
                    sum += STAR_COLOUR[int(float(h.z >> 16u) * ({{F(StarColours.TableSize / 65536f)}}))] * e;
                }
            }
            return sum;
        }

        """;

    /// <summary>
    /// SkyX's skydome per pixel (HDR) without the optional high clouds: the scattered light, its night glow and starfield, the clouds and planets;
    /// no sun disc (the game's sun is the Mie lobe).
    /// </summary>
    static readonly string SkyFragment = BuildSkyFragment(highClouds: false, SkyParts.All);

    /// <summary>
    /// SkyX's skydome per pixel (HDR) with <see cref="HighClouds"/> included.
    /// </summary>
    static readonly string SkyHighCloudsFragment = BuildSkyFragment(highClouds: true, SkyParts.All);

    /// <summary>
    /// The physical sky's fragment GLSL with only <paramref name="parts"/> of it (the probes of <see cref="SkyPipelineProbes"/>; the sky has all).
    /// </summary>
    internal static string PartialSkyFragment(SkyParts parts) => BuildSkyFragment(highClouds: false, parts);

    /// <summary>
    /// Builds the physical sky's fragment GLSL with <paramref name="parts"/>, optionally including <see cref="HighClouds.Functions"/>: a part
    /// left out is a <c>SKY_NO_</c> define that drops its code.
    /// </summary>
    static string BuildSkyFragment(bool highClouds, SkyParts parts) => "#version 330 core\n" + PartDefines(parts) + DepthConvention.Glsl
        + AtmosphereShaders.Functions + (parts.HasFlag(SkyParts.Stars) ? StarShader : "") + $$"""

        in vec2 vNdc;
        out vec4 fragColour;
        uniform mat4 uInverseViewProjection;
        uniform vec4 uSkyExtra;        // x: the planets' fill light (PlanetFill), y: cloud density c (0 skips the cloud pass), z: the starfield's shift (texture units, wrapped); w unused
        uniform vec4 uPlanetBody0, uPlanetBody1;   // the game's two planets (docs/formats/sky.md "Planets"): xyz towards the centre, w the sine of the angular radius
        uniform vec4 uPlanetSpin;      // cos and sin of each planet's turn about y: (cos 0, sin 0, cos 1, sin 1)
        uniform vec4 uCloudLight;      // rgb: zenithLight, a: Darkness
        uniform vec4 uCloudSun;        // rgb: sunColour.rgb, a: DensityOffset
        uniform vec4 uCloudWind;       // xy: the wind offset x 0.00005 (wrapped to 0..1)
        uniform vec4 uCloudMeitou;     // x: 2 prepared volume, 1 legacy lit layer, 0 Faithful; yzw legacy parallax
        uniform vec4 uCloudKey;        // Meitou clouds: rgb the key light (sun, and the planet at night) in sunColour's unit
        uniform vec4 uCloudKeyDir;     // Meitou clouds: xyz towards the key light
        uniform vec4 uCloudAmbient;    // Meitou clouds: rgb the sky's mean light on the clouds (before the exposure's square root)
        uniform sampler2D uStars, uPlanet0, uPlanet1, uClouds, uCloudsNormal, uCloudsTile, uCloudsSmooth, uCloudsTileSmooth;   // the last two: the Meitou clouds' smoothed copies (MeitouClouds.SmoothRed)
        uniform sampler2D uVolumeImage;
        uniform vec4 uHas;             // stars, planet 0, cloud textures (all three), planet 1 present
        #ifndef SKY_NO_PLANETS
        // moon.hlsl: planet01.mesh's texture lit by the real sun direction, plus the skydome's Rayleigh colour towards it (no Mie, no night glow), opaque.
        // The sphere is hit analytically; its object normal (the mesh turns about y) gives the mesh's UV sphere coordinate. rgba: colour and coverage.
        vec4 planet(vec3 dir, vec4 body, float cs, float sn, sampler2D tex)
        {
            float b = dot(dir, body.xyz), sr = body.w;
            float s = sqrt(max(1.0 - b * b, 0.0));   // the sine of the angle from the centre
            float t = b - sqrt(max(sr * sr - s * s, 0.0));
            vec3 n = (dir * t - body.xyz) / sr;
            n = normalize(n);
            vec3 o = vec3(n.x * cs - n.z * sn, n.y, n.x * sn + n.z * cs);
            vec2 uv = vec2({{F(SkyPlanet.UOffset)}} - atan(o.z, o.x) / (2.0 * ATMO_PI), acos(clamp(o.y, -1.0, 1.0)) / ATMO_PI);
            // The u seam: the gradients of whichever of u and u shifted by a half turn does not jump here (else the seam's pixels take the smallest mip).
            float u2 = fract(uv.x + 0.5) - 0.5;
            vec2 gx = vec2(abs(dFdx(uv.x)) < abs(dFdx(u2)) ? dFdx(uv.x) : dFdx(u2), dFdx(uv.y));
            vec2 gy = vec2(abs(dFdy(uv.x)) < abs(dFdy(u2)) ? dFdy(uv.x) : dFdy(u2), dFdy(uv.y));
            float cover = clamp((sr - s) / max(fwidth(s), 1e-6) + 0.5, 0.0, 1.0) * step(0.0, b);
            if (cover <= 0.0) return vec4(0.0);
            vec3 albedo = textureGrad(tex, uv, gx, gy).rgb;
            vec3 d = normalize(vec3(dir.x, max(dir.y, 0.0), dir.z));
            vec3 ray = d + vec3(0.0, SKYX_INNER - SKYX_CAMERA_Y, 0.0);
            float far = length(ray), thickness;
            ray /= far;
            vec3 scatter = SKYX_EXPOSURE * skyxRayleighPhase(dot(uAtmoSun.xyz, ray)) * SKYX_RAYLEIGH * skyxInScatter(ray, far, uAtmoSun.xyz, thickness);
            // uSkyExtra.x: a presentation-only fill from the viewer's side (PlanetFill), so the face away from the sun shows too; 0 in play.
            return vec4(albedo * (clamp(dot(n, uAtmoSun.xyz), 0.0, 1.0) + uSkyExtra.x * clamp(-dot(n, dir), 0.0, 1.0)) + scatter, cover);
        }
        #endif
        // The cloud layer's density and tile: the game's textures, or with the Meitou clouds their smoothed copies (MeitouClouds.SmoothRed: the BC1 blocks' steps
        // showed as grain and contour bands once the clouds were lit). The condition is on a uniform, so the derivatives stay defined.
        float cloudsRed(vec2 uv) { if (uCloudMeitou.x > 0.5) return texture(uCloudsSmooth, uv).r; return texture(uClouds, uv).r; }
        float cloudsTileRed(vec2 uv) { if (uCloudMeitou.x > 0.5) return texture(uCloudsTileSmooth, uv).r; return texture(uCloudsTile, uv).r; }
        vec3 cloudsNormal(vec2 uv) { return texture(uCloudsNormal, uv).rgb; }
        float cloudsSmooth(vec2 uv) { return texture(uCloudsSmooth, uv).r; }
        {{(parts.HasFlag(SkyParts.CloudLayer) ? CloudLayerShaders.Dome : "")}}
        {{(highClouds ? HighClouds.Functions : "")}}
        void main()
        {
            vec4 a = uInverseViewProjection * vec4(vNdc, DEPTH_NEAREST, 1.0);   // the near plane, then the far one, under either depth convention
            vec4 b = uInverseViewProjection * vec4(vNdc, DEPTH_SKY, 1.0);
            vec3 dir = normalize(b.xyz / b.w - a.xyz / a.w);
            float night;
            vec3 col = atmoSky(dir, night);
            vec3 skyBehind = col;   // the Meitou clouds' share of ambient from the sky right behind them
            float aboveHorizon = smoothstep(-0.02, 0.06, dir.y);

            // Stars: SkyX_Starfield.dds (SkyX's HDR form: nightmult · texture · (0.35 + saturate(−sunY · 0.45)) · 2) on the dome's own texture coordinates
            // (Starfield.Uv: azimuthal-equidistant round the zenith, the horizon a circle of radius 0.4 round (0.4, 0.4)), shifted along both axes with the
            // game hours. Sampled outside the branch below so the gradients are defined (t · normalize(xz) is continuous, also at the zenith).
            // The Meitou stars (uStarsMeitou.x: 1) replace that texture with the procedural sky of the celestial sphere (docs/formats/sky.md "Meitou night sky"): the
            // direction turned into celestial coordinates, its cube face position and the map from face units to pixels (all with derivatives, so outside the
            // non-uniform branches; these conditions are on uniforms), then the point stars, dimmed and reddened by the air.
            #ifndef SKY_NO_STARS
            vec3 stars = vec3(0.0);
            bool computeStars = uStarsMeitou.x > 0.5;
            int starFaceIndex = 0;
            vec2 starUv = vec2(0.0);
            mat2 starToPixels = mat2(1.0);
            if (computeStars)
            {
                vec3 cdir = vec3(dot(uCelX.xyz, dir), dot(uCelY.xyz, dir), dot(uCelZ.xyz, dir));
                vec3 dcx = dFdx(cdir), dcy = dFdy(cdir);
                float starMajor;
                starFaceIndex = starFace(cdir, starUv, starMajor);
                int sk = starFaceIndex >> 1;
                float sgn = (starFaceIndex & 1) == 0 ? 1.0 : -1.0;
                vec2 dux = (starPick(dcx, sk) - starUv * (sgn * starComp(dcx, sk))) / starMajor;
                vec2 duy = (starPick(dcy, sk) - starUv * (sgn * starComp(dcy, sk))) / starMajor;
                float det = dux.x * duy.y - duy.x * dux.y;
                starToPixels = abs(det) > 1e-14 ? mat2(duy.y, -dux.y, -duy.x, dux.x) / det : mat2(1e6);
            }
            else if (uStarsMeitou.x == 0.0)
            {
                float zenith = acos(clamp(dir.y, 0.0, 1.0)) / (0.5 * ATMO_PI);
                vec2 around = dot(dir.xz, dir.xz) > 1e-12 ? normalize(dir.xz) : vec2(0.0);
                stars = texture(uStars, vec2({{F(Starfield.Centre)}}) + {{F(Starfield.Radius)}} * zenith * around + uSkyExtra.z).rgb;
            }
            if (night > 0.0 && dir.y > 0.0 && (computeStars || uHas.x > 0.5))
            {
                if (computeStars)
                {
                    float altitude = degrees(asin(clamp(dir.y, 0.0, 1.0)));
                    float airMass = 1.0 / (dir.y + 0.50572 * pow(altitude + 6.07995, -1.6364));
                    vec3 transmission = exp(-EXTINCTION * (airMass - 1.0)) * smoothstep({{F(NightAtmosphere.HorizonLow)}}, {{F(NightAtmosphere.HorizonHigh)}}, altitude);
                    float twinkle = clamp((airMass - {{F(NightAtmosphere.ScintillationFreeAirMass)}}) / {{F(NightAtmosphere.ScintillationRange)}}, 0.0, 1.0) * {{F(NightAtmosphere.ScintillationMax)}};
                    stars = starPoints(starFaceIndex, starUv, starToPixels, int(uStarsMeitou.y), uStarsMeitou.z, twinkle) * uStarsMeitou.w * transmission;
                }
                col += night * aboveHorizon * stars * (0.35 + clamp(-uAtmoSun.y * 0.45, 0.0, 1.0)) * 2.0;
            }
            #endif
            // Meitou night air (docs/formats/sky.md "Night air"): a planet is far beyond the air, so it is seen through it: its light is hidden by the veil (more towards the
            // horizon) and the air's own glow shows over it, the same colour the sky beside it has (atmoSky), so the dark side of a planet is not a black hole in the glow
            // and its foot fades into the horizon haze as far land does. Both are exactly 0 in Faithful and by day (uAtmoNight.a = 0).
            #ifndef SKY_NO_PLANETS
            vec3 airDir = vec3(dir.x, max(dir.y, 0.0), dir.z);
            float veil = atmoNightVeil(airDir);
            vec3 air = atmoNightAir(normalize(airDir)) * uAtmoTint;
            // The planets: render queue 6 with the priorities 1 and 2, after the skydome (queue 5) and before the cloud entity (queue 6, priority 100), so the
            // clouds pass in front of them. The large one first, then the small one, which covers the large one's edge where the discs overlap (about half a degree).
            if (uHas.y > 0.5)
            {
                vec4 p = planet(dir, uPlanetBody0, uPlanetSpin.x, uPlanetSpin.y, uPlanet0);
                col = mix(col, p.rgb * (1.0 - veil) + air, p.a);
            }
            if (uHas.w > 0.5)
            {
                vec4 p = planet(dir, uPlanetBody1, uPlanetSpin.z, uPlanetSpin.w, uPlanet1);
                col = mix(col, p.rgb * (1.0 - veil) + air, p.a);
            }
            #endif
            // The Meitou high clouds (HighClouds), under the cloud layer below.
            {{(highClouds ? "col = highClouds(dir, col, skyBehind, uCloudKey.rgb, uCloudKeyDir.xyz, uCloudAmbient.rgb);" : "")}}
            // Clouds: SkyX's cloud layer on the dome (SkyX_Clouds.hlsl, docs/formats/clouds.md), after the sky, the stars and the planets;
            // alpha-blended over them in HDR. The dome direction below the horizon is evaluated at a hair above it (alpha is then the horizon value).
            #ifndef SKY_NO_CLOUD_VOLUME
            if (uCloudMeitou.x > 1.5)
            {
                vec4 cloud = texture(uVolumeImage, vNdc * 0.5 + 0.5);
                col = col * (1.0 - cloud.a) + cloud.rgb;
                // Match the far land's Kenshi haze target. The planar layer supplied this horizon band;
                // a finite volume misses shallow rays, which otherwise exposes a crisp seam at hazed mountains (AtmosphereShaders atmoCloudHorizon).
                col = atmoCloudHorizon(col, dir, uSkyExtra.y);
            }
            #endif
            #if !defined(SKY_NO_CLOUD_VOLUME) && !defined(SKY_NO_CLOUD_LAYER)
            else
            #endif
            #ifndef SKY_NO_CLOUD_LAYER
            if (uHas.z > 0.5 && uSkyExtra.y > 0.0)
            {
                // The layer (CloudLayerShaders, the source the puddles' reflection shares).
                vec4 layer = skyCloudLayer(dir, skyBehind);
                col = mix(col, layer.rgb, layer.a);
            }
            #endif
            // The game's fog pass (and the volumetric medium's horizon/sun halo when on) over the sky.
            col = atmoSkyVolume(col, dir);
            // The game's dome ends below the horizon: behind a hole an interior mask cuts in a hillside there is the weather's fog alone, not the
            // horizon's light. The black under the fog is an engine choice (docs/formats/sky.md "The dome's lower edge").
            if (dir.y < {{F(SkyAtmosphere.DomeBottom)}}) col = atmoSkyFog(vec3(0.0));
            fragColour = vec4(col, 1.0);
        }
        """;

    /// <summary>
    /// The <c>SKY_NO_</c> defines of the parts left out of <paramref name="parts"/>.
    /// </summary>
    static string PartDefines(SkyParts parts)
    {
        var defines = new System.Text.StringBuilder();
        if (!parts.HasFlag(SkyParts.Stars)) defines.Append("#define SKY_NO_STARS\n");
        if (!parts.HasFlag(SkyParts.Planets)) defines.Append("#define SKY_NO_PLANETS\n");
        if (!parts.HasFlag(SkyParts.CloudLayer)) defines.Append("#define SKY_NO_CLOUD_LAYER\n");
        if (!parts.HasFlag(SkyParts.CloudVolume)) defines.Append("#define SKY_NO_CLOUD_VOLUME\n");
        return defines.ToString();
    }

    /// <summary>
    /// A float as a GLSL literal (invariant culture, always with a decimal point).
    /// </summary>
    static string F(float v) => v.ToString("0.#########", System.Globalization.CultureInfo.InvariantCulture) + (v == MathF.Floor(v) ? ".0" : "");

    /// <summary>
    /// A vector as a GLSL <c>vec3</c> literal.
    /// </summary>
    static string Vec3(Vector3 v) => $"vec3({F(v.X)}, {F(v.Y)}, {F(v.Z)})";

    /// <summary>
    /// Four floats as a GLSL <c>vec4</c> literal.
    /// </summary>
    static string Vec4(float a, float b, float c, float d) => $"vec4({F(a)}, {F(b)}, {F(c)}, {F(d)})";

    #endregion

    #region Settings, textures and state

    /// <summary>
    /// The native GPU API (phase 8 stage 2: the sky makes no GL call; docs/renderer-native.md 8.6).
    /// </summary>
    public IGpuContext Gpu { get; }

    /// <summary>
    /// The game's sky and light (default) or the old simple colour model.
    /// </summary>
    public bool Physical { get; set; } = true;

    /// <summary>
    /// The physical sky is drawn: <see cref="Physical"/>, unless the driver faulted making its pipeline before (the simple sky then).
    /// </summary>
    bool PhysicalDrawn => Physical && !_physicalFaulted;

    /// <summary>
    /// Haze: Kenshi's own (default, docs/formats/sky.md "Haze") or the physical integral over SkyX's air.
    /// </summary>
    public bool KenshiHaze { get; set; } = true;

    /// <summary>
    /// Kenshi's far distance D (<c>view distance × 10</c>, set from the install at world build, <c>WorldGpuBuilder</c>; 50000 until then); its haze
    /// ramps in between 0.06 D and 0.6 D. Independent of the viewer's far clip: past it the game's own formula goes on.
    /// </summary>
    public float HazeDistance { get; set; } = Meitou.Data.World.KenshiHaze.FarDistance(Meitou.Data.World.KenshiHaze.ViewDistanceSetting);

    /// <summary>
    /// The Meitou haze switch: the haze at <see cref="HazeStrength"/>; Faithful is the game's (1).
    /// </summary>
    public bool MeitouHaze { get; set; } = true;

    /// <summary>
    /// The optional <c>volhaze</c> switch (off by default): the game's haze as the volumetric medium (<see cref="AtmosphereMedium"/>, docs/render-sky.md
    /// "Volumetric haze"); off is the game's flat blend. Needs <see cref="KenshiHaze"/>.
    /// </summary>
    public bool VolumetricHaze { get; set; } = false;

    /// <summary>
    /// Strength multiplier on the volumetric haze's near dust and sun glow during the day (0.2 = default, 0 = none).
    /// </summary>
    public float VolumetricHazeDayStrength { get; set; } = Enhancements.MeitouVolumetricHazeDayStrength;

    /// <summary>
    /// Strength multiplier on the volumetric haze's near dust and glow at night, faded in with <see cref="NightWeight"/> (1 = default, 0 = none).
    /// </summary>
    public float VolumetricHazeNightStrength { get; set; } = Enhancements.MeitouVolumetricHazeNightStrength;

    /// <summary>
    /// The viewer's haze strength (not the game's; 1 = the game's haze): scales how far the atmosphere haze is blended in (the game's ramp, or the
    /// physical haze's amount), not the weather's fog.
    /// </summary>
    public float HazeStrength { get; set; } = Enhancements.MeitouHazeStrength;

    /// <summary>
    /// The Meitou <c>night</c> switch, "night air" (viewer, not the game's; docs/formats/sky.md "Night air"): the game's haze colour is SkyX's sunlit
    /// in-scattering, which is black once the sun is down, so its ramp turns everything past 0.6 D black against a black sky. With this on the air
    /// has a faint radiance of its own at night (<see cref="Meitou.Data.World.NightAir"/>: airglow and the planet's light scattered by the air): the
    /// haze (its ramp the game's) fades the far land into it and the sky adds the same colour above the horizon, falling off with the height, in
    /// place of SkyX's own night glow. False: the game's black haze and glow.
    /// </summary>
    public bool NightAir { get; set; } = true;

    /// <summary>
    /// The Meitou <c>planetshine</c> switch (viewer, not the game's; docs/formats/sky.md "Planetshine"): the big planet lights the land at night. The
    /// published light (direction, colour: <c>uAtmoLight</c>, <c>uAtmoSunLight</c>, the <see cref="WorldLighting"/>, the shadows' direction) becomes
    /// the sun's and the planet's together, the planet's alone once the sun is down; the ambient and the sky stay the game's. False: the game's.
    /// </summary>
    public bool Planetshine { get; set; } = true;

    /// <summary>
    /// Presentation-only fill light on the planets from the viewer's side (the title raises it so their whole face shows); 0, the game's look, in
    /// play.
    /// </summary>
    public float PlanetFill { get; set; }

    /// <summary>
    /// Presentation-only turn of the planets' directions (the Meitou title nudges them into its framing); identity in play.
    /// </summary>
    public Quaternion PlanetTurn { get; set; } = Quaternion.Identity;

    /// <summary>
    /// The planetshine's strength: a multiple of the physical value (<see cref="Meitou.Data.World.Planetshine"/>).
    /// </summary>
    public float PlanetshineStrength { get; set; } = Enhancements.MeitouPlanetshineStrength;

    /// <summary>
    /// A multiple of the sun's direct light (the sunlit colour every lit surface, cloud and water reads); 1 is the game's.
    /// </summary>
    public float SunStrength { get; set; } = 1;

    /// <summary>
    /// A multiple of the sky's ambient light (the environment factor every lit surface, the probes and the GI resolve read); 1 is the game's.
    /// </summary>
    public float AmbientStrength { get; set; } = 1;

    /// <summary>
    /// <see cref="NightAmbientStrength"/> at start. With the planet lighting the whole night and the ambient shaped to the ground
    /// (<see cref="NightAmbientShape"/>), 1 made towns at midnight twice as bright on screen as before both.
    /// </summary>
    public const float DefaultNightAmbientStrength = 0.5f;

    /// <summary>
    /// A further multiple of the ambient by night (of <see cref="NightAmbientBase"/> times the game's), faded in like the exposure's night floor
    /// (<see cref="KenshiLighting.MinLuminance"/>: full from the horizon down, none from sunY 0.2).
    /// </summary>
    public float NightAmbientStrength { get; set; } = DefaultNightAmbientStrength;

    /// <summary>
    /// Night transition weight for <paramref name="sunY"/>, matching <see cref="KenshiLighting.MinLuminance"/>: full (1) from the horizon down, none
    /// (0) from <c>sunY = 0.2</c> up.
    /// </summary>
    static float NightWeight(float sunY) => 1f - Math.Clamp(sunY * 5f, 0f, 1f);

    /// <summary>
    /// The volumetric haze strength for this frame's sun height: <see cref="VolumetricHazeDayStrength"/> by day,
    /// <see cref="VolumetricHazeNightStrength"/> at night, blended by <see cref="NightWeight"/>.
    /// </summary>
    float VolumetricHazeScale()
    {
        float day = MathF.Max(VolumetricHazeDayStrength, 0f);
        float night = MathF.Max(VolumetricHazeNightStrength, 0f);
        return day + (night - day) * NightWeight(_state.Sun.Y);
    }

    /// <summary>
    /// The ambient's multiple for a sun height: <see cref="AmbientStrength"/>, times <see cref="NightAmbientBase"/> and <see
    /// cref="NightAmbientStrength"/> by night.
    /// </summary>
    float AmbientFor(float sunY) => MathF.Max(AmbientStrength,
        0) * (1 + (NightAmbientBase * MathF.Max(NightAmbientStrength, 0) - 1) * NightWeight(sunY));

    /// <summary>
    /// The planet's mean colour (<see cref="SkyTextures.PlanetAlbedo"/>), read when the texture loads.
    /// </summary>
    public Vector3 PlanetAlbedo => _textures.PlanetAlbedo;

    /// <summary>
    /// The noon's light in the open, which the lit dust measures its own against (<see cref="Particles.ParticleRenderer.DustNoon"/>): x pi times the
    /// luminance of the sun's light at the zenith, y the environment light's factor at noon with the ambient slider.
    /// </summary>
    public Vector2 NoonLight => new(MathF.PI * Meitou.Data.World.Planetshine.Luminance(KenshiLighting.SunLight(Vector3.UnitY))
        * MathF.Max(SunStrength, 0f),
        KenshiLighting.EnvironmentFactor(KenshiLighting.LightDirection(Vector3.UnitY)) * AmbientFor(1));

    /// <summary>
    /// The ambient brightness factor for <c>Ambient</c> particle sprites (weather dust clouds and storm sheets): follows Kenshi's curve by day and
    /// tracks the actual night ambient and planetshine irradiance (including <see cref="AmbientStrength"/> and <see cref="NightAmbientStrength"/>)
    /// below the horizon so night dust clouds never glow above darkened terrain and buildings.
    /// </summary>
    public float ParticleAmbient(bool lit)
    {
        if (!_state.Valid) return 1f;

        float sunY = _state.Sun.Y;
        float kenshi = KenshiLighting.EnvironmentFactor(KenshiLighting.LightDirection(_state.Sun));
        float night = NightWeight(sunY);
        float dayAmbient = MathF.Max(AmbientStrength, 0f);
        if (!lit) return Math.Clamp(kenshi * dayAmbient * (1f + (MathF.Max(NightAmbientStrength, 0f) - 1f) * night), 0f, 2f);

        // Upward sky irradiance luminance (irradiance cube up face * dielectric diffuse factor).
        const float skyUpLuma = 1.151f;
        const float diffuseSun = MathF.PI * (1f - KenshiLighting.DielectricSpecular);
        float noonSun = diffuseSun * Meitou.Data.World.Planetshine.Luminance(KenshiLighting.SunLight(Vector3.UnitY));
        float nowSun = diffuseSun * Meitou.Data.World.Planetshine.Luminance(_state.SunLight);
        float noonTotal = noonSun + skyUpLuma * KenshiLighting.EnvironmentFactor(Vector3.UnitY);
        float nowTotal = nowSun + skyUpLuma * _state.Environment * (1 + _state.AmbientShape.Y);
        float nightRatio = noonTotal > 1e-4f ? nowTotal / noonTotal : kenshi;
        return Math.Clamp(kenshi * dayAmbient + (nightRatio - kenshi * dayAmbient) * night, 0f, 2f);
    }

    /// <summary>
    /// The sky's colour towards the sun, which tints the weather's particles (<see cref="Particles.ParticleRenderer.SkyColour"/>).
    /// </summary>
    public Vector3 ParticleSky => _state.Valid ? _state.CloudSun : Vector3.One;

    /// <summary>
    /// The sun height the shadow pass tests against its cut-off (<see cref="ShadowPass.MinSunHeight"/>): the real sun's, but while the planet is
    /// lighting the land (planetshine on, some light of it) never under the horizon, so the shadows go on all night along the published direction.
    /// </summary>
    public float ShadowSunHeight => _state.PlanetLit ? MathF.Max(_state.Sun.Y, 0) : _state.Sun.Y;

    /// <summary>
    /// The eye's height above the highest ground or water within the game's longest camera boom (<see cref="KenshiCamera.MaxDistance"/>) around it,
    /// set each frame by <see cref="SetEye"/>. The game's camera never gets more than <see cref="KenshiCamera.MaxHeightAbovePivot"/> above its pivot,
    /// which sits on the ground within that distance, so in-game this stays under about 1840 (plus a roof the pivot may stand on).
    /// </summary>
    public float EyeClearance { get; private set; }

    /// <summary>
    /// 0 within the game's camera heights, rising to 1 across the altitude band (smoothstep of <see cref="EyeClearance"/>).
    /// </summary>
    public float AltitudeWeight
    {
        get
        {
            float t = Math.Clamp((EyeClearance - AltitudeBandStart) / (AltitudeBandEnd - AltitudeBandStart), 0, 1);
            return t * t * (3 - 2 * t);
        }
    }

    /// <summary>
    /// Measures the eye's <see cref="EyeClearance"/>: its height above the highest of the ground (<paramref name="groundAt"/>) and
    /// <paramref name="floor"/> (the water level, or −∞) at the eye and on two rings round it out to the game's longest boom.
    /// </summary>
    public void SetEye(Vector3 eye, Func<float, float, float> groundAt, float floor)
    {
        float top = MathF.Max(groundAt(eye.X, eye.Z), floor);
        foreach (float r in (ReadOnlySpan<float>)[KenshiCamera.MaxDistance * 0.5f, KenshiCamera.MaxDistance])
            for (int i = 0; i < 8; i++)
            {
                float a = i * MathF.PI / 4;
                top = MathF.Max(top, groundAt(eye.X + r * MathF.Cos(a), eye.Z + r * MathF.Sin(a)));
            }
        EyeClearance = eye.Y - top;
    }

    /// <summary>
    /// Game hours since the load (the starfield's shift: SkyX's time runs at game speed, from the sky's creation, docs/formats/sky.md "Stars").
    /// </summary>
    public double StarHours { get; set; }

    /// <summary>
    /// The game's day and hour, which turn the planets (<see cref="SkyPlanet.Spin"/>) and, with the Meitou <c>stars</c> switch, the stars (<see
    /// cref="CelestialSphere"/>).
    /// </summary>
    public int Day { get; set; }

    /// <summary>
    /// The game's hour of the day (0-24; see <see cref="Day"/>).
    /// </summary>
    public float Hour { get; set; } = 13;

    /// <summary>
    /// The sun's path (latitude, sunrise, sunset): the celestial pole of the Meitou stars is the axis it turns about. The game's CONSTANTS by default
    /// (54°, 5, 23).
    /// </summary>
    public SkyClock Clock { get; set; } = new(54, 5, 23);

    /// <summary>
    /// The Meitou <c>stars</c> switch (viewer design, not the game's; docs/formats/sky.md "Meitou night sky"): a procedural night sky, point stars
    /// turning about the sun's axis, in place of the game's starfield texture. False: the game's texture on its own mapping.
    /// </summary>
    public bool MeitouStars
    {
        get => _meitouStars;
        set => _meitouStars = value;
    }

    /// <summary>
    /// The switch behind <see cref="MeitouStars"/>.
    /// </summary>
    bool _meitouStars = true;

    /// <summary>
    /// The Meitou <c>clouds</c> switch: a world-anchored procedural volume lit by the sun and planet (docs/render-clouds.md). False: the game's flat
    /// cloud layer. Call PrepareClouds before opening each scene host.
    /// </summary>
    public bool LitClouds { get; set; } = true;

    /// <summary>
    /// The Meitou <c>cloudshadows</c> switch (viewer design; the game has no cloud shadows, docs/formats/clouds.md "Meitou cloud shadows"): the cloud
    /// layer, anchored to the world at <see cref="Meitou.Data.World.MeitouClouds.PlaneHeight"/>, shades the sun light on the land and the water.
    /// False: none.
    /// </summary>
    public bool CloudShadows { get; set; } = true;

    /// <summary>
    /// The volumetric clouds' base height in world units (a Meitou slider; the slab keeps <see cref="VolumetricClouds.Thickness"/>).
    /// </summary>
    public float CloudHeight { get; set; } = VolumetricClouds.Bottom;

    /// <summary>
    /// The eye in world units, for the Meitou clouds' parallax (the sky pass's matrix is a rotation only); the frame sets it.
    /// </summary>
    public Vector3 Eye { get; set; }

    /// <summary>
    /// The angle a pixel of the main view spans at its centre (radians; set by the frame), for the lookups of the cloud layer a puddle mirrors.
    /// </summary>
    public float PixelAngle { get; set; }

    /// <summary>
    /// The Meitou <c>cloudfog</c> switch: the cloud shadows fade near and inside placed fog blocks (<see cref="CloudShadowScale"/>), which they would
    /// otherwise darken too much (the swamp, the Deadlands).
    /// </summary>
    public bool CloudFog { get; set; } = true;

    /// <summary>
    /// The cloud shadows' strength factor near placed fog blocks (<see cref="FogVolumes.CloudShadowScale"/>; the frame sets it): 0 inside one.
    /// </summary>
    public float CloudShadowScale { get; set; } = 1;

    /// <summary>
    /// The cloud shadow's scale on the haze: <see cref="CloudShadowScale"/> with <see cref="CloudFog"/>, else 1.
    /// </summary>
    float FogScale => CloudFog ? CloudShadowScale : 1;

    /// <summary>
    /// Cloud shadows: strength, density offset (legacy) or coverage (volume), base height, and mode (0 legacy / 1 volume).
    /// </summary>
    Vector4 CloudShadowUniform()
    {
        if (VolumeShadows)
            return new Vector4(MeitouClouds.ShadowAt(_state.Sun.Y) * FogScale, CloudDensity, CloudHeight, 1);
        bool on = CloudShadows && Physical && _textures.CloudsSmooth is not null && _textures.CloudsTileSmooth is not null && CloudDensity > 0;
        float strength = on ? MeitouClouds.ShadowAt(_state.Sun.Y) * FogScale : 0;
        return new Vector4(strength, CloudLayer.DensityOffset(CloudDensity), MeitouClouds.PlaneHeight, 0);
    }

    /// <summary>
    /// The gain on the Meitou point stars' light, in the starfield texture's units.
    /// </summary>
    public float StarGain { get; set; } = DefaultStarGain;

    /// <summary>
    /// Seconds on the viewer's clock for the stars' twinkle (set by the frame; 0 holds them still for a picture).
    /// </summary>
    public float StarSeconds { get; set; }

    /// <summary>
    /// How many of <see cref="StarField.Layers"/> the sky draws: all on a discrete GPU, the brighter ones on an integrated one (the faint background
    /// is sub-pixel).
    /// </summary>
    public int StarLayers { get; set; } = StarField.Layers.Length;

    /// <summary>
    /// The physical haze only: world units in one density scale height of SkyX's air (the game's world unit is Unknown; a viewer choice).
    /// </summary>
    public float ScaleHeightUnits { get; set; } = 40000;

    /// <summary>
    /// The weather's sky numbers (cloud density, colour multiplier and the rest) that the inputs do not override.
    /// </summary>
    public SkyWeather Weather { get; set; } = SkyWeather.Default;

    /// <summary>
    /// Test override of the cloud density c (<c>--clouds</c>); wins over <see cref="CloudDensityInput"/> and the weather's.
    /// </summary>
    public float? CloudCoverage { get; set; }

    /// <summary>
    /// The cloud density c the weather system gives (after the sky's 30 s transition), when it drives the sky; null takes the forced
    /// <see cref="Weather"/> record's. Clamped to 0..1 as the game's sky controller does.
    /// </summary>
    public float? CloudDensityInput { get; set; }

    /// <summary>
    /// The sky colour multiplier the weather system gives (after the transition); null takes the forced <see cref="Weather"/> record's.
    /// </summary>
    public Vector3? SkyColourMultiplierInput { get; set; }

    /// <summary>
    /// The clouds' drift velocity (the weather's wind direction.xz × speed, world units per second); <see cref="StepClouds"/> accumulates it.
    /// </summary>
    public Vector2 CloudWind { get; set; }

    /// <summary>
    /// The cloud density in use, 0..1.
    /// </summary>
    public float CloudDensity => ChristmasOvercast ? .84f : Math.Clamp(CloudCoverage ?? CloudDensityInput ?? Weather.CloudDensity, 0, 1);

    /// <summary>
    /// Visual seasonal override, leaving region weather, gameplay hazards and developer settings intact.
    /// </summary>
    internal bool ChristmasOvercast { get; set; }

    /// <summary>
    /// The sky colour multiplier in use.
    /// </summary>
    public Vector3 SkyColourMultiplier => SkyColourMultiplierInput ?? Weather.SkyColourMultiplier;

    /// <summary>
    /// The weather fog the weather system gives (the camera's blend over up to four regions, <see cref="Meitou.Data.World.WeatherState"/>): the
    /// weight 0..1 (the game's
    /// <c>fogColour.a</c>), the colour and the distance where it is complete; null takes the forced <see cref="Weather"/> record's.
    /// </summary>
    public (float Weight, Vector3 Colour, float Distance)? FogInput { get; set; }

    /// <summary>
    /// The weather fog's share by the eye's height over the ground under it: 1 up to <see cref="FlightFogFade"/> below <see
    /// cref="KenshiCamera.FlightHeight"/> (the platoons' gate), easing to 0 at it, where the weather's effects stop too. Set each frame by <see
    /// cref="SetFlightHeight"/>.
    /// </summary>
    public float WeatherFogScale { get; private set; } = 1;

    /// <summary>
    /// Sets <see cref="WeatherFogScale"/> for an eye <paramref name="height"/> above the ground under it (1 with the ground unknown, not finite).
    /// </summary>
    public void SetFlightHeight(float height) => WeatherFogScale = WeatherFogScaleAt(height);

    /// <summary>
    /// <see cref="WeatherFogScale"/> for an eye <paramref name="height"/> above the ground under it (1 with the ground unknown, not finite); a
    /// <c>--no-gpu</c> run's weather effects stop where it is 0, as the renderer's do.
    /// </summary>
    public static float WeatherFogScaleAt(float height)
    {
        if (!float.IsFinite(height)) return 1;

        float t = Math.Clamp((KenshiCamera.FlightHeight - height) / FlightFogFade, 0, 1);
        return t * t * (3 - 2 * t);
    }

    /// <summary>
    /// The accumulated wind offset of the cloud layer (world units, the sky controller's; the shader shifts the textures by it × 0.00005).
    /// </summary>
    public (double X, double Z) CloudOffset => _cloudOffset;

    /// <summary>
    /// Advances the clouds' drift and the high clouds' clock by <paramref name="dt"/> seconds of the caller's frame clock (0 holds them still).
    /// </summary>
    public void StepClouds(float dt)
    {
        _cloudOffset = CloudLayer.Advance(_cloudOffset, CloudWind, dt);
        _highCloudSeconds += dt * HighClouds.Pace;
    }

    /// <summary>
    /// Advances the drift by the real time since the last call (at most 0.25 s, game speed 1), or holds it still for a still picture (<paramref
    /// name="held"/>: <c>--screenshot</c>), the viewer's frame clock as the heat haze's.
    /// </summary>
    public void StepClouds(bool held)
    {
        float dt = held || !_cloudClock.IsRunning ? 0 : (float)Math.Min(_cloudClock.Elapsed.TotalSeconds, 0.25);
        _cloudClock.Restart();
        StepClouds(dt);
    }

    /// <summary>
    /// CONSTANTS <c>exposure min</c> / <c>exposure max</c> / <c>night darkness</c>: the composite's luminance band.
    /// </summary>
    public ExposureConstants Exposure { get; set; } = ExposureConstants.Default;

    /// <summary>
    /// This frame's <c>MIN_LUMINANCE</c> / <c>MAX_LUMINANCE</c> (game mode); the composite scales by 0.55 over the scene's mean luminance clamped to
    /// them.
    /// </summary>
    public float MinLuminance => _state.MinLuminance;

    /// <summary>
    /// This frame's <c>MAX_LUMINANCE</c>: the exposure constants' max (see <see cref="MinLuminance"/>).
    /// </summary>
    public float MaxLuminance => Exposure.Max;

    /// <summary>
    /// CPU time of the last <see cref="Prepare"/> in ms.
    /// </summary>
    public double PrepareMs { get; private set; }

    /// <summary>
    /// Which of the game's lighting textures were found (irradiance cube, specular cube, ambient map).
    /// </summary>
    public string LightingTextures => _textures.LightingTextures;

    /// <summary>
    /// The sky state of one frame, as <see cref="Prepare(Vector3, float, float)"/> built it.
    /// </summary>
    internal struct State
    {
        /// <summary>
        /// The sun direction, its light and the lighting direction, and the cloud pass's sunColour.rgb and zenithLight.
        /// </summary>
        public Vector3 Sun, SunLight, LightDirection, CloudSun, CloudZenith;

        /// <summary>
        /// The Meitou clouds' key light (colour, direction) and ambient (MeitouClouds).
        /// </summary>
        public Vector3 CloudKey, CloudKeyDirection, CloudAmbient;

        /// <summary>
        /// The environment map strength, this frame's <c>MIN_LUMINANCE</c> and the fog distance.
        /// </summary>
        public float Environment, MinLuminance, FogDistance;

        /// <summary>
        /// The night ambient's shape (<see cref="NightAmbientShape"/>; zero by day and without the planetshine).
        /// </summary>
        public Vector3 AmbientShape;

        /// <summary>
        /// The colours for the simple model and the water.
        /// </summary>
        public SkyColours Colours;

        /// <summary>
        /// The light the world shaders get.
        /// </summary>
        public WorldLighting Light;

        /// <summary>
        /// The night air (Meitou.Data NightAir): rgb its colour at full night, w its weight (0: none).
        /// </summary>
        public Vector4 Night;

        /// <summary>
        /// The state is built; planetshine adds light of the planet in this state (<see cref="ShadowSunHeight"/>).
        /// </summary>
        public bool Valid, PlanetLit;
    }

    /// <summary>
    /// Makes the sky's textures, the clouds, both programs and the timer, takes the integrated GPU's star layers, loads the game's sky textures when
    /// given the assets, becomes the active sky and publishes its globals (and the shadows-off ones).
    /// </summary>
    public SkyRenderer(IGpuContext gpu, AssetLocator? assets = null)
    {
        Gpu = gpu;
        _textures = new SkyTextures(gpu);
        _volumeLut = new AtmosphereVolumeLut(gpu);
        Clouds = new SkyClouds(gpu);
        _simple = new SkyProg(gpu, Vertex, SimpleFragment, "sky simple");
        _sky = new SkyProg(gpu, Vertex, SkyFragment, "sky");
        _probes = new SkyPipelineProbes(gpu, Vertex);
        (_physicalFaulted, _highCloudsFaulted, _probesDue) = GuardPipelines(gpu, _probes);
        _skyTimer = new PassTimer(gpu);
        // MEITOU_FORCE_INTEGRATED=1 (VulkanDevice.IsIntegrated) shows the integrated GPU's star layers on any card.
        if (gpu.IsIntegrated) StarLayers = StarField.IntegratedLayers;
        if (assets is not null) _textures.Load(assets);
        Active = this;
        PublishGlobals();
        ShadowsOffGlobals.Publish(gpu);
    }

    /// <summary>
    /// Guards the physical sky's pipelines and its probes' against a driver fault (<see cref="IGpuContext.GuardPipelines"/>, #2142): whether making
    /// the sky's (or a probe's) or the high clouds' faulted in an earlier run on this device and driver, and whether the probes are due.
    /// </summary>
    static (bool Physical, bool HighClouds, bool ProbesDue) GuardPipelines(IGpuContext gpu, SkyPipelineProbes probes)
    {
        var sky = gpu.GuardPipelines("sky");
        bool physical = probes.AnyFaulted() | sky == PipelineRecord.Faulted;
        bool highClouds = gpu.GuardPipelines("sky high clouds") == PipelineRecord.Faulted;
        const string simpleSky = "sky       the simple sky: the driver faulted making the physical sky's pipeline in an earlier run "
            + "on this device and driver";
        if (physical) Console.WriteLine(simpleSky);

        return (physical, highClouds, sky == PipelineRecord.Unknown && !physical);
    }

    /// <summary>
    /// The ambient map, built the game's way from <c>biomemap.png</c> and the BIOMES records (<see cref="AmbientMap"/>), and the CONSTANTS exposure
    /// values.
    /// </summary>
    public void LoadWorld(GameInstall install, GameDatabase db)
    {
        Exposure = ExposureConstants.FromDatabase(db);
        _textures.LoadAmbientMap(install, db);
        Console.WriteLine(
            $"lighting  {LightingTextures}; exposure band {Exposure.Min:0.##}..{Exposure.Max:0.##}, night darkness {Exposure.NightDarkness:0.##}");
    }

    // ---- per frame -------------------------------------------------------------------------------------

    #endregion

    #region Prepare

    /// <summary>
    /// Brings the sky up to date for this frame's sun and returns the colours and light the world shaders use.
    /// <paramref name="fogDistance"/> is where the physical haze is complete.
    /// </summary>
    public (SkyColours Colours, WorldLighting Light) Prepare(Vector3 sun, float eyeHeight, float fogDistance)
    {
        var watch = Stopwatch.StartNew();
        _textures.FollowBiomes();
        if (!Physical) PrepareSimple(sun, fogDistance);
        else PreparePhysical(sun, fogDistance);
        _volumeLut.Update(Uniforms(), VolumeUniform(), VolumeRaysUniform(), VolumeWeatherUniform());
        PrepareMs = watch.Elapsed.TotalMilliseconds;
        return (_state.Colours, _state.Light);
    }

    /// <summary>
    /// The simple colour model's state for this frame (<see cref="Physical"/> off).
    /// </summary>
    void PrepareSimple(Vector3 sun, float fogDistance)
    {
        var simple = SkyColours.For(sun);
        var light = simple.Lighting(fogDistance);
        float sunScale = MathF.Max(SunStrength, 0f);
        float ambient = AmbientFor(sun.Y);
        light = light with
        {
            SunColour = light.SunColour * sunScale,
            AmbientSky = light.AmbientSky * ambient,
            AmbientGround = light.AmbientGround * ambient,
        };
        _state = new State
        {
            Sun = sun,
            Colours = simple,
            Light = light,
            FogDistance = fogDistance,
            Valid = true,
            MinLuminance = Exposure.Min,
            CloudSun = KenshiLighting.SunColour(sun),
            CloudZenith = CloudLayer.ZenithLight(sun, SkyColourMultiplier),
            CloudKey = KenshiLighting.SunColour(sun),
            CloudKeyDirection = sun,
            CloudAmbient = MeitouClouds.Ambient(sun, SkyColourMultiplier, Vector4.Zero)
        };
        _builtPhysical = false;
    }

    /// <summary>
    /// The physical sky's state for this frame: rebuilt when the sun, weather, tint or planetshine changed; else its fog distance only.
    /// </summary>
    void PreparePhysical(Vector3 sun, float fogDistance)
    {
        // SkyX's sky does not depend on the eye's height (its camera is fixed); the light only changes with the sun and the weather.
        var planetshine = (Planetshine, PlanetshineStrength, PlanetAlbedo, NightAir, SunStrength, AmbientStrength, NightAmbientStrength);
        bool changed = !_builtPhysical || !ReferenceEquals(_builtWeather, Weather) || _builtTint != SkyColourMultiplier
            || sun != _builtSun || _builtPlanetshine != planetshine;
        if (changed) RebuildPhysical(sun, fogDistance);
        else
        {
            _state.Light = _state.Light with { FogDistance = fogDistance };
            _state.FogDistance = fogDistance;
        }
    }

    /// <summary>
    /// Rebuilds the physical sky's light, colours and cloud light for <paramref name="sun"/> (<see cref="PreparePhysical"/>).
    /// </summary>
    void RebuildPhysical(Vector3 sun, float fogDistance)
    {
        _builtSun = sun;
        _builtWeather = Weather;
        _builtTint = SkyColourMultiplier;
        _builtPlanetshine = (Planetshine, PlanetshineStrength, PlanetAlbedo, NightAir, SunStrength, AmbientStrength, NightAmbientStrength);
        _builtPhysical = true;
        var sunLight = KenshiLighting.SunLight(sun) * MathF.Max(SunStrength, 0f);
        var lightDir = KenshiLighting.LightDirection(sun);
        // The ambient stays the game's: its factor comes from the sun's own (clamped) direction, never the planet's, whose height of 12 degrees
        // would raise the night ambient fivefold. The ambient sliders scale it.
        float env = KenshiLighting.EnvironmentFactor(lightDir) * AmbientFor(sun.Y);
        float reference = Meitou.Data.World.Planetshine.Luminance(KenshiLighting.SunLight(Vector3.UnitY));
        var planet = SkyNightLight.ApplyPlanetshine(Planetshine, PlanetAlbedo, PlanetshineStrength, sun, lightDir, sunLight, reference);
        var night = SkyNightLight.NightAirAt(NightAir, PlanetAlbedo, PlanetshineStrength, sun, reference);
        var (cloudKeyDirection, cloudKey) = MeitouClouds.Key(sun, SkyPlanet.All[0].Towards, planet.CloudPlanet);
        var tint = Vector3.One;   // the game tints only the cloud light (zenithLight, below), never the skydome (docs/formats/sky.md)
        var zenith = SkyXModel.Colour(Vector3.UnitY, sun) * tint;
        var flat = new Vector2(sun.X, sun.Z);
        flat = flat.LengthSquared() > 1e-8f ? Vector2.Normalize(flat) : Vector2.UnitX;
        var horizonA = SkyXModel.Colour(new Vector3(flat.X, 0.05f, flat.Y), sun);
        var horizonB = SkyXModel.Colour(new Vector3(-flat.X, 0.05f, -flat.Y), sun);
        var horizon = (horizonA + horizonB) * 0.5f * tint;
        float twilight = 1 - Math.Clamp(MathF.Abs(sun.Y + 0.02f) / 0.35f, 0, 1);
        // For the code that still takes a sun colour and an ambient (the water): a white surface facing the sun reflects π · 0.96 · light;
        // the ambient is the irradiance cube's up and down faces (docs/formats/lighting.md) times the environment factor.
        var sunRadiance = planet.SunLight * (MathF.PI * (1 - KenshiLighting.DielectricSpecular));
        var shape = Planetshine ? NightAmbientShape.At(sun) : Vector3.Zero;
        var ambientSky = new Vector3(1.09f, 1.20f, 1.51f) * (env * 0.96f * (1 + shape.Y));
        var ambientGround = new Vector3(1.11f, 1.05f, 0.96f) * (env * 0.96f * (1 - shape.Y));
        _state = new State
        {
            Sun = sun,
            SunLight = planet.SunLight,
            LightDirection = planet.LightDirection,
            Environment = env,
            AmbientShape = shape,
            FogDistance = fogDistance,
            CloudSun = KenshiLighting.SunColour(sun),
            CloudZenith = CloudLayer.ZenithLight(sun, SkyColourMultiplier),
            CloudKey = cloudKey,
            CloudKeyDirection = cloudKeyDirection,
            CloudAmbient = MeitouClouds.Ambient(sun, SkyColourMultiplier, night),
            MinLuminance = KenshiLighting.MinLuminance(sun.Y, Exposure.Min, Exposure.NightDarkness),
            PlanetLit = planet.PlanetLit,
            Colours = new SkyColours(sun, zenith, horizon, sunRadiance, twilight),
            Light = new WorldLighting(planet.LightDirection, sunRadiance, ambientSky, ambientGround, horizon, fogDistance,
                planet.GlintDirection, planet.GlintColour),
            Valid = true,
            Night = night,
        };
    }

    #endregion

    #region Uniforms and frame

    /// <summary>
    /// The values of <see cref="AtmosphereShaders.Functions"/>' loose uniforms (what <see cref="Apply"/> sets), by GLSL name minus <c>uAtmo</c>.
    /// </summary>
    public readonly record struct AtmosphereUniforms(Vector4 Tau, Vector4 Params, Vector4 Sun, Vector4 Light, Vector3 SunLight, Vector3 Tint,
        Vector4 Fog, Vector3 FogColour, Vector4 Simple, Vector4 Haze, Vector4 HazeCloud, Vector4 Altitude, Vector4 Maps, Vector4 Night);

    /// <summary>
    /// The distance from the eye beyond which the weather's fog replaces what a world shader's <c>atmoApply</c> would show by the fog colour, so a
    /// surface (and the sky behind it) there adds nothing; null when no distance does (<see cref="FogCullDistanceOf"/>).
    /// </summary>
    public float? FogCullDistance => _state.Valid ? FogCullDistanceOf(Uniforms()) : null;

    /// <summary>
    /// The least distance <c>D</c> such that every surface at <c>dist &gt;= D</c> comes out of <c>atmoApply</c> as the weather's fog colour (to
    /// 0.0002 of the difference), whatever it is, and the sky pass (the pixel's alternative when the surface is not drawn) gives the same colour;
    /// null when there is none.
    /// <para>Why the fog term and not the haze's transmittance: the Kenshi haze returns <c>mix(colour, rgb, alpha)</c>; <c>alpha = 1</c> removes the
    /// surface but leaves <c>rgb</c>, the haze colour, which depends on the distance below the dome radius and differs from the sky pass's colour.
    /// Only the weather fog (<c>rgb = mix(hazeRgb, fogColour, curve)</c>) at <c>curve = 1</c> makes the pixel independent of what is drawn. It also
    /// makes <c>alpha &gt;= 0.9998</c>, so the transmittance is below 1/255 in every channel. Verified from <see cref="AtmosphereShaders.Functions"/>:
    /// in the Kenshi branch alpha, curve and the weather term depend on the distance alone (the ray direction enters only <c>rgb</c>), so there is no
    /// vertical dependence to bound; the physical branch's column of air only lowers the transmittance, and its fog ramp is applied after it.</para>
    /// Null when: the simple sky is on (it never fogs fully); the fog is off or its weight is under 0.9998 (a partial weight leaves part of the
    /// surface); or the sky pass's own fog is not complete at the far clip (<c>Fog.W</c>, the distance of a pixel with no geometry). With the Kenshi
    /// haze in use the distance is where its curve reaches 0.9998 (0.99 of the fog distance); with the physical haze where the linear ramp reaches
    /// 0.9998 of the way; when both are blended (<c>Altitude.X</c> between 0 and 1) the larger.
    /// </summary>
    public static float? FogCullDistanceOf(in AtmosphereUniforms u)
    {
        if (u.Params.X < 0.5f || u.Fog.Z < FogComplete || !(u.Haze.W > 0)) return null;
        float curveStart = 1f - MathF.Sqrt((1f - FogComplete) / 2f);   // the curve's input at which it reaches FogComplete: 0.99
        if (u.Fog.W * u.Haze.W < curveStart) return null;
        float fogDistance = 1f / u.Haze.W;
        bool kenshi = u.Haze.X > 0.5f && u.Altitude.X < 1f;
        bool physical = !kenshi || u.Altitude.X > 0f;
        float distance = 0;
        if (kenshi) distance = fogDistance * curveStart;
        if (physical) distance = MathF.Max(distance, u.Fog.X + FogComplete * MathF.Max(u.Fog.Y - u.Fog.X, 1f));
        return distance;
    }

    /// <summary>
    /// Where the haze's alpha stops growing (the light shafts' grid ends there; docs/render-shafts.md); null before the sky has a state.
    /// </summary>
    public float? HazeCompleteDistance => _state.Valid ? HazeCompleteOf(Uniforms()) : null;

    /// <summary>
    /// The distance at which <c>atmoKenshiHaze</c>'s alpha reaches 1: the ramp's end stretched by the haze strength, or sooner where a full-weight
    /// weather fog completes (1 / density); the physical haze's complete distance; the simple sky's. At most the far clip (<c>Fog.W</c>).
    /// </summary>
    public static float HazeCompleteOf(in AtmosphereUniforms u)
    {
        if (u.Params.X < 0.5f) return u.Simple.W;
        float d = u.Haze.X > 0.5f && u.Altitude.X < 1f ? u.Haze.Y + (u.Haze.Z - u.Haze.Y) / MathF.Max(u.Altitude.Y, 1e-3f) : u.Params.Y;
        if (u.Fog.Z >= 0.999f && u.Haze.W > 0) d = MathF.Min(d, 1f / u.Haze.W);
        return MathF.Min(d, u.Fog.W);
    }

    /// <summary>
    /// The atmosphere uniforms for the current state (valid only while <c>state.Valid</c>).
    /// </summary>
    AtmosphereUniforms Uniforms()
    {
        var s = _state;
        var tau = SkyAtmosphere.RayleighZenithDepth;
        var tint = Vector3.One;   // uAtmoTint: the skydome is not tinted in the game
        var w = Weather;
        // The fog the weather system gives (weight, colour, distance), else the forced record's (on or off, complete at fog distance max).
        var (fogWeight, fogRgb, fogDistance) = FogInput ?? (w.FogEnabled ? 1f : 0f, w.FogColour, w.FogMax);
        float fogStart = FogInput is null ? w.FogMin : (w.FogMax > 0 ? fogDistance * w.FogMin / w.FogMax : 0f);
        fogWeight *= WeatherFogScale;
        // The weather fog's colour times sunColour.w, the daylight scale (the game's global fog term).
        var fog = fogRgb * (Physical ? KenshiLighting.Daylight(s.Sun.Y) : 1f);
        var hc = s.Colours.Horizon;
        float hazeStart = HazeDistance * Meitou.Data.World.KenshiHaze.StartFraction;
        float hazeEnd = MathF.Min(HazeDistance, HazeDistance * Meitou.Data.World.KenshiHaze.EndFraction);
        var (cloud, pull) = HorizonClouds(s);
        return new AtmosphereUniforms(
            new Vector4(tau.X, tau.Y, tau.Z, SkyAtmosphere.MieZenithDepth),
            new Vector4(Physical ? 1f : 0f, MathF.Max(s.FogDistance, 1), ScaleHeightUnits, GrazingSun.Enabled ? 1f : 0f),
            new Vector4(s.Sun.X, s.Sun.Y, s.Sun.Z, 0),
            new Vector4(s.LightDirection.X, s.LightDirection.Y, s.LightDirection.Z, s.Environment),
            new Vector3(s.SunLight.X, s.SunLight.Y, s.SunLight.Z),
            new Vector3(tint.X, tint.Y, tint.Z),
            new Vector4(fogStart, fogDistance, fogWeight, HazeDistance),   // w: the far clip D, the distance of a pixel with no geometry (the sky)
            new Vector3(fog.X, fog.Y, fog.Z),
            new Vector4(hc.X, hc.Y, hc.Z, MathF.Max(s.FogDistance, 1)),
            // The weather fog is complete at a distance between `fog distance min` and `max` by the wind; the viewer has no wind and takes max.
            new Vector4(KenshiHaze ? 1f : 0f, hazeStart, hazeEnd, fogWeight > 0 && fogDistance > 1 ? 1f / fogDistance : 0f),
            new Vector4(cloud.X, cloud.Y, cloud.Z, pull),
            new Vector4(KenshiHaze ? AltitudeWeight : 1f, MathF.Max(MeitouHaze ? HazeStrength : 1, 0), AltitudeWeight, 0),
            new Vector4(_textures.Irradiance is not null ? 1f : 0f, _textures.Specular is not null ? 1f : 0f,
                _textures.Ambient is not null ? 1f + (Planetshine ? NightAmbientFloor * NightWeight(s.Sun.Y) : 0f) : 0f,
                        AmbientMap.HalfWorld),
            s.Night);
    }

    /// <summary>
    /// <c>uAtmoVolume</c>: the volumetric haze's switch and its glows (<see cref="AtmosphereMedium"/>).
    /// </summary>
    Vector4 VolumeUniform() => new(VolumetricHaze && KenshiHaze ? 1f : 0f,
        AtmosphereMedium.NearDust * VolumetricHazeScale(), AtmosphereMedium.HazeGlow, AtmosphereMedium.NearGlow);

    /// <summary>
    /// <c>uAtmoVolumeRays</c>: the light rays' strength, glow and reach, and 1 / the aerosol's scale height.
    /// </summary>
    static Vector4 VolumeRaysUniform() =>
        new(AtmosphereMedium.Rays, AtmosphereMedium.RaysGlow, AtmosphereMedium.RaysReach, 1f / AtmosphereMedium.ScaleHeight);

    /// <summary>
    /// <c>uAtmoVolumeWeather</c>: the weather aerosol's albedo (the fog colour, at most <see cref="AtmosphereMedium.MaxAlbedo"/>) and the sun's light scale.
    /// </summary>
    Vector4 VolumeWeatherUniform()
    {
        var rgb = FogInput?.Colour ?? Weather.FogColour;
        var albedo = Vector3.Clamp(rgb, Vector3.Zero, new Vector3(AtmosphereMedium.MaxAlbedo));
        return new Vector4(albedo, AtmosphereMedium.SunScale * VolumetricHazeScale());
    }

    /// <summary>
    /// Publishes the atmosphere to the frame globals (docs/renderer-native.md 4.3): the uniform values (what the GL <c>Apply</c> set on a program),
    /// and the three textures, natively (phase 8 stage 2; before, the GL texture units <c>BindUnits</c> bound them to). Both appear once the sky has
    /// a state (<see cref="Prepare(Vector3, float, float)"/>), as the GL code set them from then on; before that the readers get the stand-in. A
    /// missing file gives the stand-in too (GL's unbound unit).
    /// </summary>
    void PublishGlobals()
    {
        var g = Gpu.Globals;
        bool Valid() => _state.Valid;
        g.PublishUniformArray("uModLight", LightingHooks.Values, () => LightingHooks.Vectors);
        _hookTextures = new LightingHookTextures(Gpu);
        g.Publish("uAtmoIrradiance", () => _state.Valid && _textures.Irradiance is { } t ? t.Sampled() : default);
        g.Publish("uAtmoSpecular", () => _state.Valid && _textures.Specular is { } t ? t.Sampled() : default);
        g.Publish("uAtmoAmbientMap", () => _state.Valid && _textures.Ambient is { } t ? t.Sampled() : default);
        g.PublishUniform("uAtmoTau", () => Published().Tau, Valid);
        g.PublishUniform("uAtmoParams", () => Published().Params, Valid);
        g.PublishUniform("uAtmoSun", () => Published().Sun, Valid);
        g.PublishUniform("uAtmoLight", () => Published().Light, Valid);
        g.PublishUniform("uAtmoSunLight", () => Published().SunLight, Valid);
        g.PublishUniform("uAtmoTint", () => Published().Tint, Valid);
        g.PublishUniform("uAtmoFog", () => Published().Fog, Valid);
        g.PublishUniform("uAtmoFogColour", () => Published().FogColour, Valid);
        g.PublishUniform("uAtmoSimple", () => Published().Simple, Valid);
        g.PublishUniform("uAtmoHaze", () => Published().Haze, Valid);
        g.PublishUniform("uAtmoHazeCloud", () => Published().HazeCloud, Valid);
        g.PublishUniform("uAtmoAltitude", () => Published().Altitude, Valid);
        g.PublishUniform("uAtmoMaps", () => Published().Maps, Valid);
        g.PublishUniform("uAtmoNight", () => Published().Night, Valid);
        g.PublishUniform("uAtmoAmbientShape", () => new Vector4(_state.AmbientShape, 0), Valid);
        g.PublishUniform("uAtmoVolume", VolumeUniform, Valid);
        g.PublishUniform("uAtmoVolumeRays", VolumeRaysUniform, Valid);
        g.PublishUniform("uAtmoVolumeWeather", VolumeWeatherUniform, Valid);
        g.PublishUniform("uAtmoVolumeLutParams", () => _volumeLut.Params, Valid);
        g.Publish("uAtmoVolumeLut", () => _volumeLut.Texture);
        g.PublishUniform("uLightModel", () => LightModel.Uniform);
        g.PublishUniform("uAtmoCloud", CloudShadowUniform, Valid);
        g.PublishUniform("uAtmoCloudWind",
            () =>
            {
                var w = CloudLayer.TextureShift(_cloudOffset);
                return VolumeShadows
                    ? new Vector4(Clouds.ShadowOrigin.X, Clouds.ShadowOrigin.Y, VolumetricClouds.ShadowSpan, DomeClouds)
                    : new Vector4(w.X, w.Y, 0, DomeClouds);
            }, Valid);
        g.Publish("uAtmoClouds", () => VolumeShadows ? Clouds.ShadowMap : _state.Valid && _textures.CloudsSmooth is { } t ? t.Sampled() : default);
        g.Publish("uAtmoCloudsTile", () => _state.Valid && _textures.CloudsTileSmooth is { } t ? t.Sampled() : default);
        PublishCloudLayer(g);
    }

    /// <summary>
    /// The cloud layer as the sky pass draws it, for a puddle's reflection (<see cref="CloudLayerShaders.Reflected"/>): its values (<see
    /// cref="CloudPassValues"/>, the sky pass's) and its textures as the sky pass reads them.
    /// </summary>
    void PublishCloudLayer(FrameGlobals g)
    {
        bool Valid() => _state.Valid;
        g.PublishUniform("uAtmoLayerLight", () => CloudPass().Light, Valid);
        g.PublishUniform("uAtmoLayerSun", () => CloudPass().Sun, Valid);
        g.PublishUniform("uAtmoLayerWind", () => CloudPass().Wind, Valid);
        g.PublishUniform("uAtmoLayerMeitou", () => CloudPass().Meitou, Valid);
        g.PublishUniform("uAtmoLayerKey", () => CloudPass().Key, Valid);
        g.PublishUniform("uAtmoLayerKeyDir", () => CloudPass().KeyDir, Valid);
        g.PublishUniform("uAtmoLayerAmbient", () => CloudPass().Ambient, Valid);
        g.Publish("uAtmoLayerClouds", () => _state.Valid ? _textures.LayerDensity(LitClouds) : default);
        g.Publish("uAtmoLayerTile", () => _state.Valid ? _textures.LayerTile(LitClouds) : default);
        g.Publish("uAtmoLayerNormal", () => _state.Valid ? _textures.LayerNormal() : default);
    }

    /// <summary>
    /// The cloud layer's values the sky pass takes now (<see cref="SetSkyUniforms"/>) and the frame globals give the puddles.
    /// </summary>
    CloudPassValues CloudPass() =>
        CloudPassValues.Of(in _state, CloudDensity, CloudLayer.TextureShift(_cloudOffset), LitClouds, !Clouds.VolumeImage.IsNull, Eye, PixelAngle);

    /// <summary>
    /// This apply's atmosphere uniforms, computed once per <see cref="FrameGlobals.ApplyCount"/>.
    /// </summary>
    AtmosphereUniforms Published()
    {
        int at = Gpu.Globals.ApplyCount;
        if (at != _publishedAt) (_published, _publishedAt) = (Uniforms(), at);
        return _published;
    }

    /// <summary>
    /// <c>horizonClouds</c> (docs/formats/sky.md): the pull is <c>saturate(DensityOffset + 0.5)</c>, the colour is the cloud pass's own light,
    /// <c>saturate(sun (1 − 0.1 (offset + 0.2) · 3) + zenithLight) (1 − darkness) √exposure</c>, from the same c as the layer.
    /// </summary>
    (Vector3 Colour, float Pull) HorizonClouds(State s)
    {
        float c = CloudDensity;
        return (CloudLayer.HorizonColour(s.CloudSun, s.CloudZenith, c), CloudLayer.HorizonAlpha(c));
    }

    // ---- drawing ---------------------------------------------------------------------------------------

    /// <summary>
    /// The sky pass: a full-screen triangle into the pass VkGl has open (the scene's, or the reflection's multisampled one). Prepare sets the
    /// program's uniforms and textures; Record is one native segment (docs/renderer-native.md 7.5) with the pass's state, depth test and write off.
    /// No GL state is changed (phase 8 stage 2): the GL code turned the depth test and write off around the draw and back on after it, and every
    /// caller turns the depth test on after the sky itself (docs/renderer-native.md 8.6).
    /// </summary>
    public void Draw(Matrix4x4 viewProjection, SkyColours colours, bool behind = false) => Draw(viewProjection, colours, behind, hideClouds: false);

    /// <summary>
    /// <see cref="Draw(Matrix4x4, SkyColours, bool)"/> with optional suppression of cloud layers (used by the water reflection pass when
    /// <see cref="Water.WaterFeatures.CloudReflections"/> is off).
    /// </summary>
    public void Draw(Matrix4x4 viewProjection, SkyColours colours, bool behind, bool hideClouds) =>
        Draw(viewProjection, colours, behind, hideClouds, scissor: null);

    /// <summary>
    /// <see cref="Draw(Matrix4x4, SkyColours, bool, bool)"/> into the pixels of <paramref name="scissor"/> only (null: the pass's own rectangle).
    /// </summary>
    internal void Draw(Matrix4x4 viewProjection, SkyColours colours, bool behind, bool hideClouds, PixelRect? scissor)
    {
        if (!Matrix4x4.Invert(viewProjection, out var inverse)) return;
        Poll();   // a timestamp pair is readable only for a few frames after its own (the arena's ring), so collect them as they come
        _skyTimer.Begin();
        var program = !PhysicalDrawn || !_state.Valid
            ? _simple
            : HighClouds.Enabled && !_highCloudsFaulted && !hideClouds
                ? (_skyHighClouds ??= new SkyProg(Gpu, Vertex, SkyHighCloudsFragment, "sky high clouds"))
                : _sky;
        Prepare(program, inverse, colours, hideClouds);
        Record(program, behind, scissor);
        _skyTimer.End();
    }

    /// <summary>
    /// Sets a program's inverse view-projection, colours (and the physical sky's own uniforms) and applies the frame globals.
    /// </summary>
    void Prepare(SkyProg program, in Matrix4x4 inverse, SkyColours colours, bool hideClouds)
    {
        var p = program.P;
        p.Set(program.InverseViewProjection, in inverse);
        program.Colours.Set(p, colours);
        if (program != _simple) SetSkyUniforms(program, hideClouds);
        p.ApplyGlobals();   // the atmosphere's uniforms and textures, through the frame globals
    }

    /// <summary>
    /// Draws the sky as a guest of the open pass: depth not written, one fullscreen triangle; tested only <paramref name="behind"/> the scene
    /// (where the depth is still the cleared one).
    /// </summary>
    void Record(SkyProg program, bool behind, PixelRect? scissor)
    {
        var cmd = Gpu.BeginGuest(program == _simple ? "sky simple" : "sky");
        var targets = Gpu.CurrentTargets();
        // What the GL code's Disable(DepthTest) and DepthMask(false) made of the pass's state; behind the scene: only where the depth is still the
        // cleared one.
        var drawState = behind
            ? Gpu.CurrentState() with { DepthTest = true, DepthWrite = false, Compare = DepthFunction.Equal }
            : Gpu.CurrentState() with { DepthTest = false, DepthWrite = false };
        cmd.SetViewport(targets.Viewport);
        cmd.SetScissor(scissor ?? targets.Scissor);
        cmd.SetRaster(drawState.Cull, drawState.Front);
        cmd.SetDepth(drawState.DepthTest, drawState.DepthWrite, drawState.Compare);
        cmd.SetDepthBias(drawState.BiasEnable, drawState.BiasConstant, drawState.BiasSlope);
        if (program != _simple && _probesDue) RunProbes(drawState, targets.Formats);
        cmd.BindPipeline(program.Segment.Get(drawState, targets.Formats, null));
        program.P.Flush(cmd);
        cmd.Draw(3);
        Gpu.EndGuest(cmd);
    }

    /// <summary>
    /// Makes the probes' pipelines for the physical sky's state and targets, once.
    /// </summary>
    void RunProbes(DrawState state, AttachmentFormats formats)
    {
        _probesDue = false;
        _probes.Run(state, formats);
    }

    /// <summary>
    /// The physical sky's own uniforms: the stars, the planets and the clouds, then which textures it has and the textures themselves.
    /// </summary>
    void SetSkyUniforms(SkyProg program, bool hideClouds)
    {
        float coverage = hideClouds ? 0f : CloudDensity;
        program.SetStars(MeitouStars, _state.Sun.Y, StarLayers, StarSeconds, StarGain);
        program.SetCelestialAxes(Clock, Day, Hour);
        program.SetExtra(PlanetFill, coverage, StarHours);
        program.SetPlanets(Day, Hour, PlanetTurn);
        program.SetClouds(hideClouds
            ? CloudPassValues.Of(in _state, 0f, Vector2.Zero, false, false, Eye, PixelAngle)
            : CloudPass());
        program.SetHighClouds(hideClouds ? Vector4.Zero : HighClouds.Uniform, (float)(_highCloudSeconds % HighClouds.Period));
        _textures.SetPresence(program);
        BindSkyTextures(program);
    }

    /// <summary>
    /// Binds the textures the sky has (a missing one reads the stand-in).
    /// </summary>
    void BindSkyTextures(SkyProg program)
    {
        var p = program.P;
        _textures.Bind(program);
        if (!Clouds.VolumeImage.IsNull) p.Bind(program.VolumeImage, Clouds.VolumeImage);
    }

    #endregion

    #region Clouds

    /// <summary>
    /// The Meitou volumetric clouds (docs/render-clouds.md): the volume, its images and the frame's skip switches.
    /// </summary>
    public SkyClouds Clouds { get; }

    /// <summary>
    /// Whether the volume is drawn this frame: the Meitou clouds on the game's sky with a state, and clouds to show (or the warm-up).
    /// </summary>
    bool VolumeEnabled => LitClouds && PhysicalDrawn && _state.Valid && (CloudDensity > 0 || Clouds.Warm);

    /// <summary>
    /// Whether the land is shaded by the volume's shadow map this frame (else by the flat layer's, or not at all).
    /// </summary>
    bool VolumeShadows => VolumeEnabled && CloudShadows && Clouds.ShadowsReady;

    /// <summary>
    /// The clouds the physical sky draws, as <c>uAtmoCloudWind.w</c> tells the puddles' reflection (<c>AtmosphereShaders</c> <c>atmoSkyClouds</c>): 2 the
    /// volume (a prepared volume image with the lit clouds, <see cref="SetSkyUniforms"/>), 1 the cloud layer (its three textures and a density over 0,
    /// as the sky pass's <c>uHas.z</c> and <c>uSkyExtra.y</c>), 0 none.
    /// </summary>
    float DomeClouds =>
        !PhysicalDrawn || !_state.Valid ? 0
        : LitClouds && !Clouds.VolumeImage.IsNull ? 2
        : _textures.HasCloudLayer && CloudDensity > 0 ? 1
        : 0;

    /// <summary>
    /// The cloud slab of this frame: the base height, the density and the wind's texture shift.
    /// </summary>
    CloudSlab Slab() => new(CloudHeight, CloudDensity, CloudLayer.TextureShift(_cloudOffset));

    /// <summary>
    /// Records the volume's sun-transmission map before any world or reflection pass.
    /// </summary>
    public void PrepareCloudShadows()
    {
        Clouds.DropShadows();
        if (!VolumeEnabled || !CloudShadows || _state.Sun.Y <= 0.03f && !Clouds.Warm) return;
        Clouds.RenderShadow(Eye, Slab(), _state.Sun);
    }

    /// <summary>
    /// True when the sky pass's weather fog (the game's fog over pixels with no geometry: the ease-in-out curve of the far clip over the fog
    /// distance, times the weather's weight) is at least <see cref="FogComplete"/>, as in <see cref="FogCullDistanceOf"/>: the sky then shows the fog
    /// colour to 0.0002 whatever is drawn under it, clouds included. The sky shader applies that term after the clouds in either view, so it holds
    /// for both.
    /// </summary>
    public static bool WeatherFogHidesSky(in AtmosphereUniforms u)
    {
        if (!(u.Fog.Z > 0) || !(u.Haze.W > 0)) return false;
        float amount = Math.Clamp(u.Fog.W * u.Haze.W, 0f, 1f);
        float curve = (amount < 0.5f ? 2f * amount * amount : 1f - 2f * (amount - 1f) * (amount - 1f)) * u.Fog.Z;
        return curve >= FogComplete;
    }

    /// <summary>
    /// Ray marches and filters this view's clouds before opening its scene host. <paramref name="fogVolumes"/>: the fog volume pass will run over
    /// this view's finished sky (the main view with volumes in view), so texels it hides completely need no march.
    /// </summary>
    public void PrepareClouds(Matrix4x4 viewProjection, int width, int height, Vector3 eye, bool reflection = false, bool fogVolumes = false)
    {
        Clouds.BeginView(reflection);
        // Made with the first frame that could show it (under the loading cover), not when the weather first brings clouds: its noise atlas and three
        // programs held that frame ~30 ms (docs/bench.md "Play benchmark").
        if (LitClouds && PhysicalDrawn && _state.Valid) Clouds.EnsureVolume();
        if (!VolumeEnabled)
        {
            Clouds.Invalidate();
            return;
        }

        if (Clouds.CloudFogSkip && !Clouds.Warm && WeatherFogHidesSky(Uniforms()))
        {
            // The sky shader falls back to the flat layer, which the same fog covers; the history starts again when the fog thins.
            Clouds.FogCovers(reflection);
            return;
        }

        Clouds.Render(in _state, viewProjection, eye, width, height, Slab(), reflection, fogVolumes);
    }

    #endregion

    #region Drawing

    /// <summary>
    /// Collects finished GPU timings: native timestamps, read once their frame's slot comes round. Nothing waits, also with
    /// <paramref name="wait"/> (kept for callers; the GL queries could block).
    /// </summary>
    public void Poll(bool wait = false)
    {
        _ = wait;
        _gpuSamples.Clear();
        _skyTimer.Poll(_gpuSamples);
        foreach (double ms in _gpuSamples)
        {
            if (ms <= 0 || ms >= 1000) continue;
            _gpuTotal += ms;
            _gpuCount++;
            if (_gpuCount > 120)
            {
                _gpuTotal *= 0.5;
                _gpuCount /= 2;
            }
        }
    }

    /// <summary>
    /// A line on the sky's cost: CPU prepare and GPU pass (and the clouds'), or the simple sky's GPU time.
    /// </summary>
    public string DescribeCost() =>
        Physical ? $"CPU {PrepareMs:0.00} ms (last prepare); GPU sky pass {GpuMs:0.00} ms/frame (SkyX per pixel)" + Clouds.CostText(VolumeEnabled)
                 : $"simple sky: GPU {GpuMs:0.00} ms/frame";

    /// <summary>
    /// Mean GPU time of a sky pass over the last hundred or so (a running mean, halved now and then).
    /// </summary>
    public double GpuMs => _gpuCount == 0 ? 0 : _gpuTotal / _gpuCount;

    /// <summary>
    /// Frees the textures, the clouds and the programs; no longer the active sky.
    /// </summary>
    public void Dispose()
    {
        if (Active == this) Active = null;
        _hookTextures?.Dispose();
        _volumeLut.Dispose();
        _textures.Dispose();
        Clouds.Dispose();
        _simple.Dispose();
        _sky.Dispose();
        _skyHighClouds?.Dispose();
    }

    #endregion
}
