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
    /// The near dust's amount (KenshiNative <c>volfog.near</c>): the haze's density where its ramp starts, from the eye to there, times this
    /// (scaled by <see cref="SkyRenderer.VolumetricHazeDayStrength"/> / <see cref="SkyRenderer.VolumetricHazeNightStrength"/>).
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
        uniform sampler2D uAtmoVolumeLut; // precomputed 128x512 volumetric medium basis integrals and opaque-distance calibration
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

        // One medium: the haze's ramp in world units (both 0 for none), its column's density at the eye, the near dust, the weather's density,
        // and the Rayleigh air scale (0 when haze strength is 0 so strength 0 removes haze cleanly).
        struct VolMedium
        {
            float rampStart, rampEnd, column, nearSigma, nearEnd, rho, airScale;
        };

        float volPhaseHg(float cosTheta, float g)
        {
            float d = 1.0 + g * g - 2.0 * g * cosTheta;
            return (1.0 - g * g) / (12.5663706 * d * sqrt(d));
        }
        float volPhaseRayleigh(float cosTheta) { return (3.0 / (16.0 * 3.14159265)) * (1.0 + cosTheta * cosTheta); }
        """;

    /// <summary>
    /// The medium's functions: <c>atmoVolume</c> (the colour transform of a ray, sampling <see cref="AtmosphereVolumeLut"/>) and
    /// <c>atmoVolumeTransmittance</c> (its multiplier alone).
    /// </summary>
    public static readonly string Functions = $$"""

        // ---- volumetric haze (KenshiNative volfog, LUT-accelerated basis integrals) ----
        {{SharedFunctions}}

        // Closed-form haze transmittance (without weather veil) along a ray of elevation dirY and length dist.
        vec3 volTrans(VolMedium m, float dirY, float dist)
        {
            bool haze = m.rampEnd > m.rampStart, dusty = m.nearSigma > 0.0 && m.nearEnd > 0.0;
            float oh = haze ? volRamp(dist, m.rampStart, m.rampEnd) : 0.0;
            float on = dusty ? volSegment(m.nearSigma * min(dist, m.nearEnd), 1.0) : 0.0;
            vec3 tauAir = (VOL_RAYLEIGH * m.airScale) * volSegment(dist, dirY * (1.0 / VOL_AIR_H));
            return (1.0 - on) * (1.0 - oh) * exp(-tauAir);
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

        // Precomputed opaque-distance calibration (skyLight.rgb, sunCap) from band 6 (haze) or band 7 (weather).
        vec4 volSampleCal(float band, float cosSunCal, float calY)
        {
            const float invW = 1.0 / float({{AtmosphereVolumeLut.Width}});
            const float invH = 1.0 / float({{AtmosphereVolumeLut.Height}});
            float u01 = sqrt(clamp(0.5 - 0.5 * cosSunCal, 0.0, 1.0));
            float v01 = clamp(calY, 0.0, 1.0);
            float u = (0.5 + u01 * float({{AtmosphereVolumeLut.Width - 1}})) * invW;
            float v = (band * float({{AtmosphereVolumeLut.BandHeight}}) + 0.5 + v01 * float({{AtmosphereVolumeLut.BandHeight - 1}})) * invH;
            return textureLod(uAtmoVolumeLut, vec2(u, v), 0.0);
        }

        // The medium for this frame: the game's ramp (start .. start + (end - start) / haze, matching atmoKenshiAlpha), the near dust, the weather's density.
        VolMedium volMedium()
        {
            VolMedium m;
            float haze = max(uAtmoAltitude.y, 0.0);
            float start = uAtmoHaze.y, end = uAtmoHaze.z;
            bool on = haze > 0.0 && end > start;
            m.rampStart = on ? start : 0.0;
            m.rampEnd = on ? start + (end - start) / haze : 0.0;
            m.column = 0.0;
            bool dusty = on && uAtmoVolume.y > 0.0 && start > 0.0;
            m.nearEnd = dusty ? m.rampStart : 0.0;
            m.nearSigma = dusty ? uAtmoVolume.y * haze / (end - start) : 0.0;
            m.rho = uAtmoHaze.w;
            m.airScale = clamp(haze, 0.0, 1.0);
            return m;
        }
        vec3 volSunE() { return uAtmoSunLight * (ATMO_PI * 2.0 * uAtmoVolumeWeather.w * clamp(0.5 + uAtmoSun.y / 0.004653, 0.0, 1.0)); }

        // The medium along `ray` (a point's offset from the eye, dist its length) as a colour transform: colour * mul + add.
        void atmoVolume(vec3 ray, float dist, out vec3 mul, out vec3 add)
        {
            vec3 dir = ray / dist;
            VolMedium m = volMedium();
            vec3 sunDir = uAtmoSun.xyz, sunE = volSunE();
            float g = uAtmoVolume.z, gNear = uAtmoVolume.w;
            float cover = clamp(uAtmoFog.z, 0.0, 1.0);
            bool weather = cover > 0.0 && m.rho > 0.0;

            float cosSun = dot(dir, sunDir);
            float phaseA = volPhaseHg(cosSun, g), phaseN = volPhaseHg(cosSun, gNear), phaseR = volPhaseRayleigh(cosSun);

            vec3 trans = volTrans(m, dir.y, dist);
            vec3 sunIn, ambResp;
            volSampleLut(0.0, dist, uAtmoVolumeLutParams.z, dir.y, phaseA, phaseN, phaseR, sunE, sunIn, ambResp);

            // Calibration direction: above the horizon use dir directly; below, use the horizon ray of the same azimuth.
            float calY = max(dir.y, 0.0);
            float cosSunCal = cosSun;
            if (dir.y < 0.0)
            {
                float h2 = dot(dir.xz, dir.xz);
                cosSunCal = h2 > 1e-8 ? dot(dir.xz, sunDir.xz) * inversesqrt(h2) : sunDir.z;
            }
            vec4 cal = volSampleCal(6.0, cosSunCal, calY);
            vec3 inscatter = sunIn * cal.a + cal.rgb * ambResp;

            if (weather)
            {
                vec3 sunW, ambW;
                volSampleLut(3.0, dist, uAtmoVolumeLutParams.w, dir.y, phaseA, phaseN, phaseR, sunE, sunW, ambW);
                vec4 calW = volSampleCal(7.0, cosSunCal, calY);
                trans *= 1.0 - cover * volEase(dist * m.rho);
                inscatter = mix(inscatter, sunW * calW.a + calW.rgb * ambW, cover);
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
            float y = max(dir.y, 0.0);
            float w = max(1.0 - smoothstep(0.02, 0.22, y), clamp(uAtmoFog.z, 0.0, 1.0) * (1.0 - smoothstep(0.05, 0.45, y)));
            if (w <= 0.0) return base;   // the upper sky in clear weather takes none of the medium: its lookups are skipped

            float farDist = max(uAtmoFog.w, uAtmoHaze.z);
            vec3 volMul, volAdd;
            atmoVolume(dir * farDist, farDist, volMul, volAdd);
            vec3 volCol = colour * volMul + volAdd;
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
            return (1.0 - on) * (1.0 - oh) * (1.0 - ow) * exp(-(VOL_RAYLEIGH * m.airScale) * volSegment(dist, dir.y * (1.0 / VOL_AIR_H)));
        }
        """;
}
