using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Data.World;
using Meitou.Game.Rendering.Gpu;

namespace Meitou.Game.Rendering.Sky;

/// <summary>
/// Precomputes the volumetric haze medium's distance-and-elevation basis integrals and opaque-distance calibration (<c>skyLight</c>, <c>sunCap</c>)
/// (<see cref="AtmosphereMedium"/>) once whenever atmosphere uniforms change, into a compact <c>128×512</c> <c>RGBA16F</c> texture (8 bands of
/// <c>128×64</c>, 512 KB): bands 0..2 hold the haze branch <c>(I_aero, I_dust, I_air×16)</c> with <c>I_amb.rgb</c> packed in alpha, bands 3..5 hold
/// the weather branch when weather fog is active, band 6 holds the haze calibration <c>(skyLight.rgb, sunCap)</c> and band 7 holds the weather
/// calibration <c>(skyLightW.rgb, sunCapW)</c> over <c>(sqrt((1 - cosSun) / 2), calDir.y)</c>. Fragment shaders reconstruct the exact phase-weighted
/// scattering and analytical transmittance in 4 L1-cached fetches (8 in weather fog) with no per-pixel opaque-distance calibration. Render thread only.
/// </summary>
sealed class AtmosphereVolumeLut : IDisposable
{
    #region Layout

    /// <summary>
    /// Texels along distance / cosSun (<see cref="Width"/>), texels along elevation per band (<see cref="BandHeight"/>), number of packed bands
    /// (<see cref="Bands"/>), and total texture height (<see cref="Height"/>).
    /// </summary>
    internal const int Width = 128, BandHeight = 64, Bands = 8, Height = BandHeight * Bands;

    /// <summary>
    /// Scale applied to the Rayleigh air basis integral when stored in <c>RGBA16F</c> so small near-camera values stay in normal FP16 range.
    /// </summary>
    internal const float AirScale = 16f;

    /// <summary>
    /// Compute shader uniform block (std140, 160 bytes).
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    readonly record struct LutParams(
        Vector4 Sun,
        Vector4 Haze,
        Vector4 Altitude,
        Vector4 Volume,
        Vector4 VolumeRays,
        Vector4 VolumeWeather,
        Vector4 HazeCloud,
        Vector4 Night,
        Vector4 SunLight,
        Vector4 FogColour);

    /// <summary>
    /// Formats a float in invariant culture for GLSL emission.
    /// </summary>
    static string F(float v) => v.ToString("G9", CultureInfo.InvariantCulture);

    /// <summary>
    /// Formats a <see cref="Vector3"/> as a GLSL <c>vec3</c>.
    /// </summary>
    static string V3(Vector3 v) => $"vec3({F(v.X)}, {F(v.Y)}, {F(v.Z)})";

    /// <summary>
    /// Cross-backend compute kernel (Vulkan and Metal) that fills all 8 bands of <see cref="_lut"/> in 128 workgroups of <c>8×8</c>.
    /// </summary>
    internal static readonly string Kernel = $$"""
        #version 450
        layout(local_size_x = 8, local_size_y = 8) in;

        layout(std140, set = 0, binding = 0) uniform Params
        {
            vec4 sun;             // xyz sunDir, w 1 when weather branch active
            vec4 haze;            // x on, y start, z end (opaqueAt), w rho
            vec4 altitude;        // x unused, y hazeStrength, z maxEnd0, w maxEnd1
            vec4 volume;          // x on, y nearDust, z g, w gNear
            vec4 volumeRays;      // x rays, y raysGlow, z raysReach, w invHa
            vec4 volumeWeather;   // rgb weatherAlbedo, w sunScale
            vec4 hazeCloud;       // rgb cloud colour, w pull
            vec4 night;           // rgb night air colour, w weight
            vec4 sunLight;        // rgb uAtmoSunLight, w unused
            vec4 fogColour;       // rgb uAtmoFogColour, w weather cover
        } u;

        layout(set = 0, binding = 1, rgba16f) writeonly uniform image2D outLut;

        const float VOL_SUN_MU_MIN = 0.035;
        const float VOL_WEATHER_RAMP = 1.38629436;
        const float VOL_NODE_X[4] = float[4](0.069431844, 0.330009478, 0.669990522, 0.930568156);
        const float VOL_NODE_W[4] = float[4](0.173927423, 0.326072577, 0.326072577, 0.173927423);
        const float VOL_AIR_SCALE = {{F(AirScale)}};

        {{AtmosphereMedium.SharedFunctions}}

        const float SKYX_INNER = {{F(SkyAtmosphere.InnerRadius)}};
        const float SKYX_CAMERA_Y = {{F(SkyAtmosphere.CameraY)}};
        const float SKYX_SCALE = {{F(1f / SkyAtmosphere.Thickness)}};
        const float SKYX_SCALE_DEPTH = {{F(SkyAtmosphere.ScaleDepth)}};
        const float SKYX_SOSD = {{F(1f / SkyAtmosphere.ScaleHeight)}};
        const vec3 SKYX_EXTINCTION = {{V3(SkyAtmosphere.Extinction)}};
        const vec3 SKYX_RAYLEIGH = {{V3(SkyAtmosphere.InverseWaveLength4 * SkyAtmosphere.KrESun)}};
        const float SKYX_EXPOSURE = {{F(SkyAtmosphere.Exposure)}};
        const float HAZE_DOME = {{F(KenshiHaze.DomeRadius)}};

        float skyxScale(float c)
        {
            float x = 1.0 - c;
            return SKYX_SCALE_DEPTH * exp(-0.00287 + x * (0.459 + x * (3.83 + x * (-6.80 + x * 5.25))));
        }

        vec3 skyxInScatter(vec3 ray, float len, vec3 sun)
        {
            vec3 start = vec3(0.0, SKYX_CAMERA_Y, 0.0);
            float startOffset = exp(SKYX_SOSD * (SKYX_INNER - SKYX_CAMERA_Y)) * skyxScale(ray.y);
            float step = len * 0.25;
            vec3 sum = vec3(0.0);
            for (int i = 0; i < 4; i++)
            {
                vec3 pt = start + ray * (step * (float(i) + 0.5));
                float h = length(pt), density = exp(SKYX_SOSD * (SKYX_INNER - h));
                float optical = startOffset + density * (skyxScale(dot(sun, pt) / h) - skyxScale(dot(ray, pt) / h));
                sum += exp(-clamp(optical, {{F(SkyXModel.OpticalFloor)}}, 1e4) * SKYX_EXTINCTION) * (density * step * SKYX_SCALE);
            }
            return sum;
        }

        float skyxRayleighPhase(float c) { return 0.75 * (1.0 + 0.5 * c * c); }

        vec3 hazeTargetAt(vec3 offset)
        {
            vec3 pt = offset / HAZE_DOME;
            float y = pt.y + SKYX_INNER;
            y = mix(max(y, SKYX_INNER), y, clamp(dot(pt.xz, pt.xz), 0.0, 1.0));
            vec3 r = vec3(pt.x, y - SKYX_CAMERA_Y, pt.z);
            float len = length(r);
            vec3 hazeCol = vec3(0.0);
            if (len >= 1e-9)
            {
                r /= len;
                float phase = skyxRayleighPhase(dot(u.sun.xyz, r));
                if (r.y < -0.3) r = vec3(0.0, -0.3, 0.953);
                hazeCol = SKYX_EXPOSURE * phase * SKYX_RAYLEIGH * skyxInScatter(r, min(len, 1.0), u.sun.xyz);
            }
            vec3 d = offset * inversesqrt(max(dot(offset, offset), 1e-12));
            vec3 nightAir = u.night.rgb * (u.night.a * exp(-max(d.y, 0.0) * {{F(1f / NightAir.FalloffHeight)}}));
            return hazeCol + nightAir;
        }

        VolMedium buildMedium()
        {
            VolMedium m;
            float haze = max(u.altitude.y, 0.0);
            float start = u.haze.y, end = u.haze.z;
            bool on = haze > 0.0 && end > start;
            m.rampStart = on ? start : 0.0;
            m.rampEnd = on ? start + (end - start) / haze : 0.0;
            m.column = on ? haze * 0.693147181 / max(0.5 * (start + end), 1.0) : 0.0;
            bool dusty = on && u.volume.y > 0.0 && start > 0.0;
            m.nearEnd = dusty ? m.rampStart : 0.0;
            m.nearSigma = dusty ? u.volume.y * haze / (end - start) : 0.0;
            m.rho = u.haze.w;
            m.airScale = clamp(haze, 0.0, 1.0);
            return m;
        }

        void integrateBasis(VolMedium m, bool withWeather, float dirY, float dist,
            out vec3 iAero, out vec3 iDust, out vec3 iAir, out vec3 iAmb)
        {
            iAero = vec3(0.0);
            iDust = vec3(0.0);
            iAir = vec3(0.0);
            iAmb = vec3(0.0);

            float rho = withWeather ? m.rho : 0.0;
            float sigmaCol = m.column + VOL_WEATHER_RAMP * rho;
            float invHa = u.volumeRays.w;
            bool haze = m.rampEnd > m.rampStart, weather = rho > 0.0, dusty = m.nearSigma > 0.0 && m.nearEnd > 0.0;
            float width = max(m.rampEnd - m.rampStart, 1e-3);
            float kr = dirY * (1.0 / VOL_AIR_H), ka = dirY * invHa;

            float end = dist;
            if (haze) end = min(end, m.rampEnd);
            if (weather) end = min(end, 1.0 / rho);
            if (!(end > 0.0)) return;

            float b1 = haze ? m.rampStart : (dusty ? m.nearEnd : end);
            float b2 = weather ? 0.5 / rho : end;
            float edge[4];
            edge[0] = 0.0;
            edge[1] = clamp(min(b1, b2), 0.0, end);
            edge[2] = clamp(max(b1, b2), 0.0, end);
            edge[3] = end;

            float shadowDepth = (1.0 / max(u.sun.y, VOL_SUN_MU_MIN)) / max(invHa, 1e-12);
            vec3 albedoW = u.volumeWeather.rgb;

            for (int p = 0; p < 3; ++p)
            {
                float a = edge[p], span = edge[p + 1] - a;
                if (!(span > 0.0)) continue;
                for (int i = 0; i < 4; ++i)
                {
                    float s = a + span * VOL_NODE_X[i], w = span * VOL_NODE_W[i];
                    float th = haze ? 1.0 - volRamp(s, m.rampStart, m.rampEnd) : 1.0;
                    float dh = (haze && s > m.rampStart && s < m.rampEnd) ? 1.0 / width : 0.0;
                    float x = s * rho;
                    float tws = weather ? 1.0 - volEase(x) : 1.0;
                    float dw = weather ? rho * volEaseSlope(x) : 0.0;
                    vec3 rayleigh = VOL_RAYLEIGH * m.airScale;
                    vec3 ta = exp(-rayleigh * volSegment(s, kr));
                    vec3 sa = rayleigh * exp(-max(kr * s, -80.0));
                    float sun = exp(-sigmaCol * exp(-max(ka * s, -80.0)) * shadowDepth);
                    bool inDust = dusty && s < m.nearEnd;
                    float tn = dusty ? exp(-m.nearSigma * min(s, m.nearEnd)) : 1.0;
                    float dn = inDust ? m.nearSigma : 0.0;
                    vec3 aerosol = vec3(VOL_HAZE_ALBEDO * dh * tws) + albedoW * (dw * th);
                    float dust = VOL_HAZE_ALBEDO * dn * th * tws;
                    vec3 airIn = sa * (th * tws);
                    vec3 weight = w * ta * tn;
                    iAero += weight * aerosol * sun;
                    iDust += weight * (dust * sun);
                    iAir += weight * airIn * sun;
                    iAmb += weight * (aerosol + vec3(dust) + airIn);
                }
            }
        }

        vec3 volOpacity(VolMedium m, bool withWeather, float dirY, float dist)
        {
            float rho = withWeather ? m.rho : 0.0;
            bool haze = m.rampEnd > m.rampStart, weather = rho > 0.0, dusty = m.nearSigma > 0.0 && m.nearEnd > 0.0;
            float oh = haze ? volRamp(dist, m.rampStart, m.rampEnd) : 0.0;
            float ow = weather ? volEase(dist * rho) : 0.0;
            float on = dusty ? volSegment(m.nearSigma * min(dist, m.nearEnd), 1.0) : 0.0;
            vec3 tauAir = (VOL_RAYLEIGH * m.airScale) * volSegment(dist, dirY * (1.0 / VOL_AIR_H));
            vec3 oa = vec3(volSegment(tauAir.r, 1.0), volSegment(tauAir.g, 1.0), volSegment(tauAir.b, 1.0));
            float tw = (1.0 - on) * (1.0 - oh) * (1.0 - ow);
            return vec3(on + (1.0 - on) * (oh + (1.0 - oh) * ow)) + tw * oa;
        }

        float volSunCap(vec3 wanted, vec3 sunIn)
        {
            vec3 ratio = vec3(sunIn.r > 1e-30 ? wanted.r / sunIn.r : 1e30, sunIn.g > 1e-30 ? wanted.g / sunIn.g : 1e30, sunIn.b > 1e-30 ? wanted.b / sunIn.b : 1e30);
            return clamp(min(ratio.r, min(ratio.g, ratio.b)), 0.0, 1.0);
        }

        vec3 volSkyLight(vec3 wanted, vec3 sunIn, vec3 ambResp) { return max((wanted - sunIn) / max(ambResp, vec3(1e-30)), vec3(0.0)); }

        void main()
        {
            int x = int(gl_GlobalInvocationID.x);
            int y = int(gl_GlobalInvocationID.y);
            if (x >= {{Width}} || y >= {{BandHeight}}) return;

            float u01 = float(x) / float({{Width - 1}});
            float v01 = float(y) / float({{BandHeight - 1}});
            float dirY = v01 * 2.0 - 1.0;
            VolMedium m = buildMedium();

            vec3 aero, dust, air, amb;
            integrateBasis(m, false, dirY, u01 * u01 * u.altitude.z, aero, dust, air, amb);
            imageStore(outLut, ivec2(x, y), vec4(aero, amb.r));
            imageStore(outLut, ivec2(x, {{BandHeight}} + y), vec4(dust, amb.g));
            imageStore(outLut, ivec2(x, {{2 * BandHeight}} + y), vec4(air * VOL_AIR_SCALE, amb.b));

            if (u.sun.w > 0.5)
            {
                integrateBasis(m, true, dirY, u01 * u01 * u.altitude.w, aero, dust, air, amb);
                imageStore(outLut, ivec2(x, {{3 * BandHeight}} + y), vec4(aero, amb.r));
                imageStore(outLut, ivec2(x, {{4 * BandHeight}} + y), vec4(dust, amb.g));
                imageStore(outLut, ivec2(x, {{5 * BandHeight}} + y), vec4(air * VOL_AIR_SCALE, amb.b));
            }

            // Quadratic warp towards cosSun = 1 keeps the sharp forward-scattering aureole (g = 0.92) well sampled.
            float cosSun = 1.0 - 2.0 * u01 * u01;
            float calY = v01;
            float h = sqrt(max(1.0 - calY * calY, 0.0));
            float sunH = length(u.sun.xz);
            vec2 sunFwd = sunH > 1e-5 ? (u.sun.xz / sunH) : vec2(0.0, 1.0);
            vec2 sunRight = vec2(-sunFwd.y, sunFwd.x);
            float cosPhi = (h * sunH > 1e-6) ? clamp((cosSun - calY * u.sun.y) / (h * sunH), -1.0, 1.0) : 1.0;
            float sinPhi = sqrt(max(1.0 - cosPhi * cosPhi, 0.0));
            vec2 xz = (sunFwd * cosPhi + sunRight * sinPhi) * h;
            vec3 calDir = vec3(xz.x, calY, xz.y);
            float opaqueAt = u.haze.z;
            vec3 k = mix(hazeTargetAt(calDir * opaqueAt), u.hazeCloud.rgb, u.hazeCloud.a);

            float calPhaseA = volPhaseHg(cosSun, u.volume.z);
            float calPhaseN = volPhaseHg(cosSun, u.volume.w);
            float calPhaseR = volPhaseRayleigh(cosSun);
            vec3 sunE = u.sunLight.rgb * (6.28318530718 * u.volumeWeather.w * clamp(0.5 + u.sun.y / 0.004653, 0.0, 1.0));

            vec3 aeroAt, dustAt, airAt, ambAt;
            integrateBasis(m, false, calY, opaqueAt, aeroAt, dustAt, airAt, ambAt);
            vec3 sunAt = (aeroAt * calPhaseA + dustAt * calPhaseN + airAt * calPhaseR) * sunE;
            vec3 hazeOpacityAt = volOpacity(m, false, calY, opaqueAt);
            float sunCap = volSunCap(k * hazeOpacityAt, sunAt);
            vec3 skyLight = volSkyLight(k * hazeOpacityAt, sunAt * sunCap, ambAt);
            imageStore(outLut, ivec2(x, {{6 * BandHeight}} + y), vec4(min(skyLight, vec3(65000.0)), sunCap));

            if (u.sun.w > 0.5)
            {
                vec3 hazeInAt = sunAt * sunCap + skyLight * ambAt;
                vec3 aeroWAt, dustWAt, airWAt, ambWAt;
                integrateBasis(m, true, calY, opaqueAt, aeroWAt, dustWAt, airWAt, ambWAt);
                vec3 sunWAt = (aeroWAt * calPhaseA + dustWAt * calPhaseN + airWAt * calPhaseR) * sunE;
                vec3 opacityWAt = volOpacity(m, true, calY, opaqueAt);
                float cover = u.fogColour.a;
                vec3 target = mix(k, u.fogColour.rgb, cover * volEase(opaqueAt * m.rho));
                vec3 mixOpacity = mix(hazeOpacityAt, opacityWAt, cover);
                vec3 wanted = (target * mixOpacity - (1.0 - cover) * hazeInAt) / cover;
                float sunCapW = volSunCap(wanted, sunWAt);
                vec3 skyLightW = volSkyLight(wanted, sunWAt * sunCapW, ambWAt);
                imageStore(outLut, ivec2(x, {{7 * BandHeight}} + y), vec4(min(skyLightW, vec3(65000.0)), sunCapW));
            }
        }
        """;

    #endregion

    #region State

    /// <summary>
    /// The GPU context owning the LUT texture, sampler and compute pipeline.
    /// </summary>
    readonly IGpuContext _ctx;

    /// <summary>
    /// The <c>128×512</c> <c>RGBA16F</c> LUT texture (null until first active <see cref="Update"/>).
    /// </summary>
    GpuTexture? _lut;

    /// <summary>
    /// Linear clamp-to-edge sampler for <see cref="_lut"/>.
    /// </summary>
    GpuSampler _sampler;

    /// <summary>
    /// Compute program and pipeline that populate <see cref="_lut"/>.
    /// </summary>
    GpuProgram _program;

    /// <summary>
    /// See <see cref="_program"/>.
    /// </summary>
    GpuComputePipeline _pipeline;

    /// <summary>
    /// Last parameters baked into <see cref="_lut"/> (skips dispatch when atmosphere inputs did not change).
    /// </summary>
    LutParams _last;

    /// <summary>
    /// Whether <see cref="_lut"/> has been populated at least once.
    /// </summary>
    bool _ready;

    /// <summary>
    /// Creates the LUT owner; GPU resources are allocated lazily on the first frame volumetric haze is active.
    /// </summary>
    public AtmosphereVolumeLut(IGpuContext ctx) => _ctx = ctx;

    /// <summary>
    /// Sampled LUT texture for <see cref="FrameGlobals"/> (<c>default</c> before first populate).
    /// </summary>
    public SampledTexture Texture => _ready && _lut is not null ? new(_sampler, _lut.View()) : default;

    /// <summary>
    /// <c>uAtmoVolumeLutParams</c>: <c>(maxEnd0, maxEnd1, 1 / maxEnd0, 1 / maxEnd1)</c>.
    /// </summary>
    public Vector4 Params { get; private set; }

    /// <summary>
    /// Whether <see cref="Texture"/> holds valid integrals for the current frame.
    /// </summary>
    public bool Ready => _ready;

    #endregion

    #region Update

    /// <summary>
    /// Updates <see cref="_lut"/> on <see cref="IGpuFrame.PreFrame"/> whenever volumetric haze is active and any atmosphere input changed.
    /// </summary>
    public void Update(in SkyRenderer.AtmosphereUniforms u, Vector4 volume, Vector4 volumeRays, Vector4 volumeWeather)
    {
        if (volume.X <= 0.5f || u.Params.X <= 0.5f || !_ctx.Frame.Open) return;

        float haze = MathF.Max(u.Altitude.Y, 0f);
        float start = u.Haze.Y, end = u.Haze.Z;
        bool hasHaze = haze > 0f && end > start;
        float rampEnd = hasHaze ? start + (end - start) / haze : 0f;
        float rho = u.Haze.W;
        float cover = Math.Clamp(u.Fog.Z, 0f, 1f);
        bool hasWeather = cover > 0f && rho > 0f;
        float farDist = MathF.Max(u.Fog.W, MathF.Max(end, 1f));
        float maxEnd0 = hasHaze ? MathF.Max(rampEnd, 1e-3f) : farDist;
        float maxEnd1 = hasWeather ? MathF.Max(MathF.Min(maxEnd0, 1f / rho), 1e-3f) : maxEnd0;

        Params = new Vector4(maxEnd0, maxEnd1, 1f / maxEnd0, 1f / maxEnd1);

        var next = new LutParams(
            new Vector4(u.Sun.X, u.Sun.Y, u.Sun.Z, hasWeather ? 1f : 0f),
            u.Haze,
            new Vector4(0f, haze, maxEnd0, maxEnd1),
            volume,
            volumeRays,
            volumeWeather,
            u.HazeCloud,
            u.Night,
            new Vector4(u.SunLight.X, u.SunLight.Y, u.SunLight.Z, 0f),
            new Vector4(u.FogColour.X, u.FogColour.Y, u.FogColour.Z, cover));

        if (_ready && next == _last) return;

        EnsureResources();
        Dispatch(in next);
        _last = next;
        _ready = true;
    }

    /// <summary>
    /// Allocates the <c>128×512</c> texture, sampler and compute pipeline on first use.
    /// </summary>
    void EnsureResources()
    {
        if (_lut is not null) return;

        var desc = new TextureDesc(InternalFormat.Rgba16F, Width, Height, Use: TextureUse.Sampled | TextureUse.Storage,
            Name: "atmosphere volume lut");
        using (var batch = _ctx.Uploads.Begin()) _lut = batch.Create(desc);

        _sampler = _ctx.Samplers.Get(new SamplerDesc(TextureMinFilter.Linear, TextureMagFilter.Linear, false,
            TextureWrapMode.ClampToEdge, TextureWrapMode.ClampToEdge, TextureWrapMode.ClampToEdge,
            false, DepthFunction.Always, false, false, 1, 0));
        _program = _ctx.Shaders.Compute(Kernel, "atmosphere volume lut");
        _pipeline = _ctx.Pipelines.Get(new ComputePipelineDesc(_program, "atmosphere volume lut"));
    }

    /// <summary>
    /// Records the <c>16×8</c> compute dispatch into <see cref="IGpuFrame.PreFrame"/> with a write-to-sampled barrier.
    /// </summary>
    void Dispatch(in LutParams parameters)
    {
        var cmd = _ctx.Frame.PreFrame;
        var slice = _ctx.Frame.WriteConstants(MemoryMarshal.AsBytes(new ReadOnlySpan<LutParams>(in parameters)),
            Math.Max(_ctx.UniformBufferAlign, 16));
        Span<GpuBinding> bindings =
        [
            GpuBinding.Uniform(0, new GpuBufferBinding(slice.Handle, slice.Offset, (ulong)Marshal.SizeOf<LutParams>())),
            GpuBinding.StorageImage(1, new SampledTexture(default, _lut!.View())),
        ];
        cmd.BeginLabel("atmosphere volume lut");
        cmd.BindPipeline(_pipeline);
        cmd.BindProgramResources(_program, 0, bindings);
        cmd.Dispatch(Width / 8, BandHeight / 8, 1);
        cmd.Barrier([new GpuDependency(Access.StorageWrite, Access.Sampled)]);
        cmd.EndLabel();
    }

    /// <summary>
    /// Releases the LUT texture and compute program.
    /// </summary>
    public void Dispose()
    {
        if (_lut is null) return;

        _lut.Dispose();
        _lut = null;
        _ctx.Shaders.Dispose(_program);
        _ready = false;
    }

    #endregion
}
