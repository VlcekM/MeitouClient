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
    /// The near dust's glow (<c>volfog.near_glow</c>).
    /// </summary>
    public const float NearGlow = 0.98f;

    /// <summary>
    /// The light rays' strength (<c>volfog.rays</c>), their glow (<c>rays_glow</c>) and their reach in world units (<c>rays_reach</c>).
    /// </summary>
    public const float Rays = 8f, RaysGlow = 0.98f, RaysReach = 500f;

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
        """;

    /// <summary>
    /// The medium's functions: <c>atmoVolume</c> (the colour transform of a ray) and <c>atmoVolumeTransmittance</c> (its multiplier alone).
    /// </summary>
    public const string Functions = """

        // ---- volumetric haze (KenshiNative volfog) ----
        const float VOL_AIR_H = 84000.0;               // the air's scale height, world units (8 km at 10.5 units to the metre)
        const float VOL_HAZE_ALBEDO = 0.9;             // a mineral dust's single-scattering albedo
        const float VOL_SUN_MU_MIN = 0.035;            // the lowest sun elevation, as a sine, the sun's path through the aerosol is lengthened for
        const float VOL_WEATHER_RAMP = 1.38629436;     // 2 ln 2: the weather aerosol's weight in the sun's path through the column
        const float VOL_SERIES = 0.01;
        const vec3 VOL_RAYLEIGH = vec3(5.525714e-07, 1.291238e-06, 3.152381e-06);   // sea-level Rayleigh extinction per world unit
        const float VOL_NODE_X[4] = float[4](0.069431844, 0.330009478, 0.669990522, 0.930568156);
        const float VOL_NODE_W[4] = float[4](0.173927423, 0.326072577, 0.326072577, 0.173927423);

        // The integral of exp(-k t) over [0, s]: the optical depth of a unit-density exponential medium along a ray (a series keeps a level ray exact).
        float volSegment(float s, float k)
        {
            float x = max(k * s, -80.0);
            if (abs(x) < VOL_SERIES) return s * (1.0 - x * (0.5 - x * ((1.0 / 6.0) - x * (1.0 / 24.0))));
            return (1.0 - exp(-x)) / k;
        }
        float volPhaseHg(float cosTheta, float g)
        {
            float d = 1.0 + g * g - 2.0 * g * cosTheta;
            return (1.0 - g * g) / (12.5663706 * d * sqrt(d));
        }
        float volPhaseRayleigh(float cosTheta) { return (3.0 / (16.0 * 3.14159265)) * (1.0 + cosTheta * cosTheta); }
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

        // One view ray through the medium: transmittance, opacity (kept exact for a thin ray), the sun's in-scatter and the in-scatter per unit of a
        // uniform sky light. The aerosol is the game's distribution in distance: the haze's hazard 1 / (end - s) on its ramp, the weather's ease.
        // Four Gauss-Legendre nodes a piece, at most three pieces, no data-dependent loop.
        void volIntegrate(VolMedium m, bool withWeather, vec3 dir, float dist, float g, vec3 sunDir, vec3 sunE,
            out vec3 trans, out vec3 opacity, out vec3 sunIn, out vec3 ambResp)
        {
            float rho = withWeather ? m.rho : 0.0;
            float sigmaCol = m.column + VOL_WEATHER_RAMP * rho;
            float invHa = uAtmoVolumeRays.w;
            float gNear = uAtmoVolume.w;
            bool haze = m.rampEnd > m.rampStart, weather = rho > 0.0, dusty = m.nearSigma > 0.0 && m.nearEnd > 0.0;
            float width = max(m.rampEnd - m.rampStart, 1e-3);
            float kr = dir.y * (1.0 / VOL_AIR_H), ka = dir.y * invHa;

            float oh = haze ? volRamp(dist, m.rampStart, m.rampEnd) : 0.0;
            float ow = weather ? volEase(dist * rho) : 0.0;
            float on = dusty ? volSegment(m.nearSigma * min(dist, m.nearEnd), 1.0) : 0.0;
            vec3 tauAir = VOL_RAYLEIGH * volSegment(dist, kr);
            vec3 oa = vec3(volSegment(tauAir.r, 1.0), volSegment(tauAir.g, 1.0), volSegment(tauAir.b, 1.0));
            float tw = (1.0 - on) * (1.0 - oh) * (1.0 - ow);
            trans = tw * exp(-tauAir);
            opacity = vec3(on + (1.0 - on) * (oh + (1.0 - oh) * ow)) + tw * oa;
            sunIn = vec3(0.0);
            ambResp = vec3(0.0);

            // Nothing past the haze's end or the veil's cap reaches the eye; the pieces break where a curve changes formula.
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

            float cosSun = dot(dir, sunDir);
            float phaseA = volPhaseHg(cosSun, g), phaseN = volPhaseHg(cosSun, gNear), phaseR = volPhaseRayleigh(cosSun);
            float shadowDepth = (1.0 / max(sunDir.y, VOL_SUN_MU_MIN)) / max(invHa, 1e-12);
            vec3 albedoW = uAtmoVolumeWeather.rgb;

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
                    vec3 ta = exp(-VOL_RAYLEIGH * volSegment(s, kr));
                    vec3 sa = VOL_RAYLEIGH * exp(-max(kr * s, -80.0));
                    float sun = exp(-sigmaCol * exp(-max(ka * s, -80.0)) * shadowDepth);
                    bool inDust = dusty && s < m.nearEnd;
                    float tn = dusty ? exp(-m.nearSigma * min(s, m.nearEnd)) : 1.0;
                    float dn = inDust ? m.nearSigma : 0.0;
                    vec3 aerosol = vec3(VOL_HAZE_ALBEDO * dh * tws) + albedoW * (dw * th);
                    float dust = VOL_HAZE_ALBEDO * dn * th * tws;
                    vec3 airIn = sa * (th * tws);
                    vec3 weight = w * ta * tn;
                    sunIn += weight * (aerosol * phaseA + vec3(dust * phaseN) + airIn * phaseR) * (sunE * sun);
                    ambResp += weight * (aerosol + vec3(dust) + airIn);
                }
            }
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

        // The light rays' in-scatter along `dir` over `dist`: the near dust's sunlight with its tight forward lobe, shared between geometry and sky so
        // the sun's halo crosses horizon ridges and tree silhouettes without a step.
        vec3 volRays(VolMedium m, vec3 dir, float dist, vec3 sunDir, vec3 sunE)
        {
            if (!(uAtmoVolumeRays.x > 0.0) || !(m.nearSigma > 0.0) || !(m.nearEnd > 0.0)) return vec3(0.0);
            float reach = uAtmoVolumeRays.z;
            float len = min(min(dist, m.nearEnd), reach > 0.0 ? reach : 1e30);
            float opacityN = 1.0 - exp(-m.nearSigma * len);
            float column = m.column / max(max(sunDir.y, VOL_SUN_MU_MIN) * uAtmoVolumeRays.w, 1e-12);
            return uAtmoVolumeRays.x * (VOL_HAZE_ALBEDO * opacityN * volPhaseHg(dot(dir, sunDir), uAtmoVolumeRays.y) * exp(-column)) * sunE;
        }

        // The medium along `ray` (a point's offset from the eye, dist its length) as a colour transform: colour * mul + add.
        void atmoVolume(vec3 ray, float dist, out vec3 mul, out vec3 add)
        {
            vec3 dir = ray / dist;
            VolMedium m = volMedium();
            vec3 sunDir = uAtmoSun.xyz, sunE = volSunE();
            float g = uAtmoVolume.z;
            float opaqueAt = uAtmoHaze.z;
            float cover = clamp(uAtmoFog.z, 0.0, 1.0);
            bool weather = cover > 0.0 && m.rho > 0.0;

            vec3 trans, opacity, sunIn, ambResp;
            volIntegrate(m, false, dir, dist, g, sunDir, sunE, trans, opacity, sunIn, ambResp);

            // The haze branch at the game's opaque distance, where the medium must have the game's colour K.
            vec3 calDir = volCalibrationDir(dir);
            vec3 k = mix(hazeTarget(calDir * opaqueAt), uAtmoHazeCloud.rgb, uAtmoHazeCloud.a);
            vec3 transAt, hazeOpacityAt, sunAt, ambAt;
            volIntegrate(m, false, calDir, opaqueAt, g, sunDir, sunE, transAt, hazeOpacityAt, sunAt, ambAt);
            float sunCap = volSunCap(k * hazeOpacityAt, sunAt);
            vec3 skyLight = volSkyLight(k * hazeOpacityAt, sunAt * sunCap, ambAt);
            vec3 hazeInAt = sunAt * sunCap + skyLight * ambAt;
            vec3 inscatter = sunIn * sunCap + skyLight * ambResp;

            if (weather)
            {
                // The weather fog is a veil: it covers the fraction `cover` of the view, the haze alone the rest. Its sky light is solved so the mix
                // has the game's colour at the opaque distance (the haze's K eased into the weather's fog colour).
                vec3 transW, opacityW, sunW, ambW;
                volIntegrate(m, true, dir, dist, g, sunDir, sunE, transW, opacityW, sunW, ambW);
                vec3 transWAt, opacityWAt, sunWAt, ambWAt;
                volIntegrate(m, true, calDir, opaqueAt, g, sunDir, sunE, transWAt, opacityWAt, sunWAt, ambWAt);
                vec3 target = mix(k, uAtmoFogColour, cover * volEase(opaqueAt * m.rho));
                vec3 mixOpacity = mix(hazeOpacityAt, opacityWAt, cover);
                vec3 wanted = (target * mixOpacity - (1.0 - cover) * hazeInAt) / cover;
                float sunCapW = volSunCap(wanted, sunWAt);
                vec3 skyLightW = volSkyLight(wanted, sunWAt * sunCapW, ambWAt);
                trans = mix(trans, transW, cover);
                inscatter = mix(inscatter, sunW * sunCapW + skyLightW * ambW, cover);
            }

            // The light rays, a look: the near dust's sunlight along the view with its own lobe, added on top.
            inscatter += volRays(m, dir, dist, sunDir, sunE);
            mul = trans;
            add = inscatter;
        }

        // The volumetric medium over sky pixels: keeps the upper sky and clouds clear while blending smoothly into the same horizon glow and adding
        // the near-dust sun halo everywhere so distant ridges and tree silhouettes match the sky behind them seamlessly.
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
            vec3 rays = volRays(volMedium(), dir, farDist, uAtmoSun.xyz, volSunE());
            return mix(base + rays, volCol, w);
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
