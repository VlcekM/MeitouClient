namespace Meitou.Game.Rendering.Sky;

/// <summary>
/// GLSL of the analytic volumetric medium (docs/render-sky.md, "Volumetric haze"): the game's haze as an aerosol spread along the view where the
/// game's fog puts it, with Rayleigh air, the sun's glow through the aerosol and a sky light solved so the medium has the game's fog colour at the
/// game's opaque distance. A port of KenshiNative's <c>volfog</c> medium (<c>fx_vol_medium_ps</c>, <c>kn_vol_distance.hlsl</c>, GPL-3.0), evaluated per
/// fragment with no temporal filtering. Included by <see cref="AtmosphereShaders"/> after <c>hazeTarget</c>.
/// </summary>
static class AtmosphereMedium
{
    /// <summary>
    /// The near dust's amount (KenshiNative <c>volfog.near</c>): the haze's density where its ramp starts, from the eye to there, times this.
    /// </summary>
    public const float NearDust = 2f;

    /// <summary>
    /// The haze's glow (Henyey-Greenstein anisotropy, <c>volfog.glow</c>).
    /// </summary>
    public const float HazeGlow = 0.92f;

    /// <summary>
    /// The near dust's glow (<c>volfog.near_glow</c>), kept below the sharp unshadowed sun-disc spike so near dust never paints a fake sun through hills.
    /// </summary>
    public const float NearGlow = 0.88f;

    /// <summary>
    /// Unshadowed near-dust light rays are disabled (0): without traced sun visibility they shine straight through occluding terrain and clouds;
    /// shadowed sun shafts are drawn by <see cref="LightShaftShaders"/>.
    /// </summary>
    public const float Rays = 0f, RaysGlow = 0.98f, RaysReach = 500f;

    /// <summary>
    /// The aerosol's scale height in world units (<c>volfog.height</c>).
    /// </summary>
    public const float ScaleHeight = 5000f;

    /// <summary>
    /// The weather aerosol's albedo ceiling, and the sun's light scale (<c>volfog.sun</c>).
    /// </summary>
    public const float MaxAlbedo = 0.97f, SunScale = 1f;

    /// <summary>
    /// The uniform declarations, for the shaders that declare the atmosphere's uniforms by hand.
    /// </summary>
    public const string Uniforms = """
        uniform vec4 uAtmoVolume;         // volumetric haze: x 1 when on, y the near dust's amount, z the haze's glow (anisotropy), w the near dust's glow
        uniform vec4 uAtmoVolumeRays;     // x the light rays' strength, y their glow, z their reach in world units (0 all), w 1 / the aerosol's scale height
        uniform vec4 uAtmoVolumeWeather;  // rgb the weather aerosol's albedo, w the sun's light scale
        uniform vec4 uAtmoVolumeLutParams;// x maxEnd0, y maxEnd1, z 1 / maxEnd0, w 1 / maxEnd1
        uniform sampler2D uAtmoVolumeLut; // precomputed 128x448 volumetric medium basis integrals and opaque-distance target
        """;

    /// <summary>
    /// Constants and curve helpers shared by the fragment LUT reader (<see cref="Functions"/>) and <see cref="AtmosphereVolumeLut"/>'s compute kernel.
    /// </summary>
    public const string SharedFunctions = """
        const float VOL_AIR_H = 84000.0;               // the air's scale height, world units (8 km at 10.5 units to the metre)
        const float VOL_HAZE_ALBEDO = 0.9;             // a mineral dust's single-scattering albedo
        const float VOL_SERIES = 0.01;
        const vec3 VOL_RAYLEIGH = vec3(5.525714e-07, 1.291238e-06, 3.152381e-06);   // sea-level Rayleigh extinction per world unit

        // The integral of exp(-k t) over [0, s]: the optical depth of a unit-density exponential medium along a ray (a series keeps a level ray exact).
        float volSegment(float s, float k)
        {
            float x = max(k * s, -80.0);
            if (abs(x) < VOL_SERIES) return s * (1.0 - x * (0.5 - x * ((1.0 / 6.0) - x * (1.0 / 24.0))));
            return (1.0 - exp(-x)) / k;
        }
        // The game's weather ease (fog.hlsl's fogValue) and its slope.
        float volEase(float x)
        {
            float c = clamp(x, 0.0, 1.0);
            return c < 0.5 ? 2.0 * c * c : 1.0 - 2.0 * (c - 1.0) * (c - 1.0);
        }
        float volEaseSlope(float x)
        {
            if (!(x > 0.0) || !(x < 1.0)) return 0.0;
            return x < 0.5 ? 4.0 * x : 4.0 * (1.0 - x);
        }
        float volRamp(float s, float rampStart, float rampEnd) { return clamp((s - rampStart) / max(rampEnd - rampStart, 1e-3), 0.0, 1.0); }

        // One medium: the haze's ramp in world units (both 0 for none), its column's density at the eye, the near dust, the weather's density.
        struct VolMedium
        {
            float rampStart, rampEnd, column, nearSigma, nearEnd, rho;
        };
        """;

    /// <summary>
    /// The medium's functions: <c>atmoVolume</c> (the colour transform of a ray, sampling <see cref="AtmosphereVolumeLut"/>) and
    /// <c>atmoVolumeTransmittance</c> (its multiplier alone).
    /// </summary>
    public static readonly string Functions = $$"""

        // ---- volumetric haze (KenshiNative volfog, LUT-accelerated basis integrals) ----
        {{SharedFunctions}}

        float volPhaseHg(float cosTheta, float g)
        {
            float d = 1.0 + g * g - 2.0 * g * cosTheta;
            return (1.0 - g * g) / (12.5663706 * d * sqrt(d));
        }
        float volPhaseRayleigh(float cosTheta) { return (3.0 / (16.0 * 3.14159265)) * (1.0 + cosTheta * cosTheta); }

        // Closed-form transmittance of one branch along a ray of elevation dirY and length dist.
        vec3 volTrans(VolMedium m, bool withWeather, float dirY, float dist)
        {
            float rho = withWeather ? m.rho : 0.0;
            bool haze = m.rampEnd > m.rampStart, weather = rho > 0.0, dusty = m.nearSigma > 0.0 && m.nearEnd > 0.0;
            float oh = haze ? volRamp(dist, m.rampStart, m.rampEnd) : 0.0;
            float ow = weather ? volEase(dist * rho) : 0.0;
            float on = dusty ? volSegment(m.nearSigma * min(dist, m.nearEnd), 1.0) : 0.0;
            vec3 tauAir = VOL_RAYLEIGH * volSegment(dist, dirY * (1.0 / VOL_AIR_H));
            return (1.0 - on) * (1.0 - oh) * (1.0 - ow) * exp(-tauAir);
        }

        // Closed-form opacity of one branch (exact for thin rays via volSegment) at calibration distance.
        vec3 volOpacity(VolMedium m, bool withWeather, float dirY, float dist)
        {
            float rho = withWeather ? m.rho : 0.0;
            bool haze = m.rampEnd > m.rampStart, weather = rho > 0.0, dusty = m.nearSigma > 0.0 && m.nearEnd > 0.0;
            float oh = haze ? volRamp(dist, m.rampStart, m.rampEnd) : 0.0;
            float ow = weather ? volEase(dist * rho) : 0.0;
            float on = dusty ? volSegment(m.nearSigma * min(dist, m.nearEnd), 1.0) : 0.0;
            vec3 tauAir = VOL_RAYLEIGH * volSegment(dist, dirY * (1.0 / VOL_AIR_H));
            vec3 oa = vec3(volSegment(tauAir.r, 1.0), volSegment(tauAir.g, 1.0), volSegment(tauAir.b, 1.0));
            float tw = (1.0 - on) * (1.0 - oh) * (1.0 - ow);
            return vec3(on + (1.0 - on) * (oh + (1.0 - oh) * ow)) + tw * oa;
        }

        // Reconstructs sun in-scatter and uniform sky-light response from the 3 packed bands of AtmosphereVolumeLut.
        void volSampleLut(float baseBand, float dist, float invMaxEnd, float dirY,
            float phaseA, float phaseN, float phaseR, vec3 sunE, out vec3 sunIn, out vec3 ambResp)
        {
            const float invW = 1.0 / float({{AtmosphereVolumeLut.Width}});
            const float invH = 1.0 / float({{AtmosphereVolumeLut.Height}});
            const float bandStep = float({{AtmosphereVolumeLut.BandHeight}}) * invH;
            const float invAirScale = 1.0 / {{AtmosphereVolumeLut.AirScale.ToString("G9", System.Globalization.CultureInfo.InvariantCulture)}};
            float u01 = sqrt(clamp(dist * invMaxEnd, 0.0, 1.0));
            float v01 = clamp(dirY * 0.5 + 0.5, 0.0, 1.0);
            float u = (0.5 + u01 * float({{AtmosphereVolumeLut.Width - 1}})) * invW;
            float vBase = (baseBand * float({{AtmosphereVolumeLut.BandHeight}}) + 0.5 + v01 * float({{AtmosphereVolumeLut.BandHeight - 1}})) * invH;
            vec4 b0 = textureLod(uAtmoVolumeLut, vec2(u, vBase), 0.0);
            vec4 b1 = textureLod(uAtmoVolumeLut, vec2(u, vBase + bandStep), 0.0);
            vec4 b2 = textureLod(uAtmoVolumeLut, vec2(u, vBase + 2.0 * bandStep), 0.0);
            sunIn = (b0.rgb * phaseA + b1.rgb * phaseN + b2.rgb * (phaseR * invAirScale)) * sunE;
            ambResp = vec3(b0.a, b1.a, b2.a);
        }

        // Precomputed opaque-distance calibration target: mix(hazeTarget(calDir * opaqueAt), uAtmoHazeCloud.rgb, uAtmoHazeCloud.a).
        vec3 volSampleK(float cosSunCal, float calY)
        {
            const float invW = 1.0 / float({{AtmosphereVolumeLut.Width}});
            const float invH = 1.0 / float({{AtmosphereVolumeLut.Height}});
            float u01 = clamp(cosSunCal * 0.5 + 0.5, 0.0, 1.0);
            float v01 = clamp(calY, 0.0, 1.0);
            float u = (0.5 + u01 * float({{AtmosphereVolumeLut.Width - 1}})) * invW;
            float v = (6.0 * float({{AtmosphereVolumeLut.BandHeight}}) + 0.5 + v01 * float({{AtmosphereVolumeLut.BandHeight - 1}})) * invH;
            return textureLod(uAtmoVolumeLut, vec2(u, v), 0.0).rgb;
        }

        // How much of the sun's glow fits under the game's colour: one factor for all channels, so the glow keeps the sun's hue.
        float volSunCap(vec3 wanted, vec3 sunIn)
        {
            vec3 ratio = vec3(sunIn.r > 1e-30 ? wanted.r / sunIn.r : 1e30, sunIn.g > 1e-30 ? wanted.g / sunIn.g : 1e30, sunIn.b > 1e-30 ? wanted.b / sunIn.b : 1e30);
            return clamp(min(ratio.r, min(ratio.g, ratio.b)), 0.0, 1.0);
        }
        // The sky light that gives a ray the in-scatter `wanted`: per channel, never negative.
        vec3 volSkyLight(vec3 wanted, vec3 sunIn, vec3 ambResp) { return max((wanted - sunIn) / max(ambResp, vec3(1e-30)), vec3(0.0)); }

        // The medium for this frame: the game's ramp (scaled by the haze strength), the near dust, the weather's density.
        VolMedium volMedium()
        {
            VolMedium m;
            float haze = max(uAtmoAltitude.y, 0.0);
            float start = uAtmoHaze.y, end = uAtmoHaze.z;
            bool on = haze > 0.0 && end > start;
            m.rampStart = on ? start / haze : 0.0;
            m.rampEnd = on ? end / haze : 0.0;
            m.column = on ? haze * 0.693147181 / max(0.5 * (start + end), 1.0) : 0.0;
            bool dusty = on && uAtmoVolume.y > 0.0 && start > 0.0;
            m.nearEnd = dusty ? start / haze : 0.0;
            m.nearSigma = dusty ? uAtmoVolume.y * haze / (end - start) : 0.0;
            m.rho = uAtmoHaze.w;
            return m;
        }
        vec3 volSunE() { return uAtmoSunLight * (ATMO_PI * 2.0 * uAtmoVolumeWeather.w * clamp(0.5 + uAtmoSun.y / 0.004653, 0.0, 1.0)); }

        // The ray a pixel is calibrated on: the game paints its colour at the opaque distance on rays that get there above the ground, so a ray
        // below the horizon takes the horizon ray of its azimuth.
        vec3 volCalibrationDir(vec3 dir)
        {
            if (dir.y >= 0.0) return dir;
            float h = length(dir.xz);
            return h > 1e-4 ? vec3(dir.x / h, 0.0, dir.z / h) : vec3(0.0, 0.0, 1.0);
        }

        // The medium along `ray` (a point's offset from the eye, dist its length) as a colour transform: colour * mul + add.
        void atmoVolume(vec3 ray, float dist, out vec3 mul, out vec3 add)
        {
            vec3 dir = ray / dist;
            VolMedium m = volMedium();
            vec3 sunDir = uAtmoSun.xyz, sunE = volSunE();
            float g = uAtmoVolume.z, gNear = uAtmoVolume.w;
            float opaqueAt = uAtmoHaze.z;
            float cover = clamp(uAtmoFog.z, 0.0, 1.0);
            bool weather = cover > 0.0 && m.rho > 0.0;

            float cosSun = dot(dir, sunDir);
            float phaseA = volPhaseHg(cosSun, g), phaseN = volPhaseHg(cosSun, gNear), phaseR = volPhaseRayleigh(cosSun);

            vec3 trans = volTrans(m, false, dir.y, dist);
            vec3 sunIn, ambResp;
            volSampleLut(0.0, dist, uAtmoVolumeLutParams.z, dir.y, phaseA, phaseN, phaseR, sunE, sunIn, ambResp);

            // The haze branch at the game's opaque distance, where the medium must have the game's colour K.
            vec3 calDir = volCalibrationDir(dir);
            float cosSunCal = dir.y >= 0.0 ? cosSun : dot(calDir, sunDir);
            float calPhaseA = dir.y >= 0.0 ? phaseA : volPhaseHg(cosSunCal, g);
            float calPhaseN = dir.y >= 0.0 ? phaseN : volPhaseHg(cosSunCal, gNear);
            float calPhaseR = dir.y >= 0.0 ? phaseR : volPhaseRayleigh(cosSunCal);
            vec3 k = volSampleK(cosSunCal, calDir.y);

            vec3 hazeOpacityAt = volOpacity(m, false, calDir.y, opaqueAt);
            vec3 sunAt, ambAt;
            volSampleLut(0.0, opaqueAt, uAtmoVolumeLutParams.z, calDir.y, calPhaseA, calPhaseN, calPhaseR, sunE, sunAt, ambAt);
            float sunCap = volSunCap(k * hazeOpacityAt, sunAt);
            vec3 skyLight = volSkyLight(k * hazeOpacityAt, sunAt * sunCap, ambAt);
            vec3 hazeInAt = sunAt * sunCap + skyLight * ambAt;
            vec3 inscatter = sunIn * sunCap + skyLight * ambResp;

            if (weather)
            {
                // The weather fog is a veil: it covers the fraction `cover` of the view, the haze alone the rest. Its sky light is solved so the mix
                // has the game's colour at the opaque distance (the haze's K eased into the weather's fog colour).
                vec3 transW = volTrans(m, true, dir.y, dist);
                vec3 sunW, ambW;
                volSampleLut(3.0, dist, uAtmoVolumeLutParams.w, dir.y, phaseA, phaseN, phaseR, sunE, sunW, ambW);

                vec3 opacityWAt = volOpacity(m, true, calDir.y, opaqueAt);
                vec3 sunWAt, ambWAt;
                volSampleLut(3.0, opaqueAt, uAtmoVolumeLutParams.w, calDir.y, calPhaseA, calPhaseN, calPhaseR, sunE, sunWAt, ambWAt);

                vec3 target = mix(k, uAtmoFogColour, cover * volEase(opaqueAt * m.rho));
                vec3 mixOpacity = mix(hazeOpacityAt, opacityWAt, cover);
                vec3 wanted = (target * mixOpacity - (1.0 - cover) * hazeInAt) / cover;
                float sunCapW = volSunCap(wanted, sunWAt);
                vec3 skyLightW = volSkyLight(wanted, sunWAt * sunCapW, ambWAt);
                trans = mix(trans, transW, cover);
                inscatter = mix(inscatter, sunW * sunCapW + skyLightW * ambW, cover);
            }

            mul = trans;
            add = inscatter;
        }

        // The volumetric medium over sky pixels: keeps the upper sky and clouds clear while blending smoothly into the same horizon glow so distant
        // ridges match the sky behind them seamlessly.
        vec3 atmoSkyVolume(vec3 colour, vec3 dir)
        {
            vec3 base = atmoSkyFog(colour);
            if (uAtmoVolume.x <= 0.5) return base;
            float farDist = max(uAtmoFog.w, uAtmoHaze.z);
            vec3 volMul, volAdd;
            atmoVolume(dir * farDist, farDist, volMul, volAdd);
            vec3 volCol = colour * volMul + volAdd;
            float y = max(dir.y, 0.0);
            float w = max(1.0 - smoothstep(0.02, 0.22, y), clamp(uAtmoFog.z, 0.0, 1.0) * (1.0 - smoothstep(0.05, 0.45, y)));
            return mix(base, volCol, w);
        }

        // atmoVolume's multiplier alone: the haze's and the weather's transmittance in closed form, with the air's.
        vec3 atmoVolumeTransmittance(vec3 ray, float dist)
        {
            vec3 dir = ray / dist;
            VolMedium m = volMedium();
            float cover = clamp(uAtmoFog.z, 0.0, 1.0);
            bool haze = m.rampEnd > m.rampStart;
            float oh = haze ? volRamp(dist, m.rampStart, m.rampEnd) : 0.0;
            float on = (m.nearSigma > 0.0 && m.nearEnd > 0.0) ? volSegment(m.nearSigma * min(dist, m.nearEnd), 1.0) : 0.0;
            float ow = (cover > 0.0 && m.rho > 0.0) ? volEase(dist * m.rho) * cover : 0.0;
            return (1.0 - on) * (1.0 - oh) * (1.0 - ow) * exp(-VOL_RAYLEIGH * volSegment(dist, dir.y * (1.0 / VOL_AIR_H)));
        }
        """;
}
