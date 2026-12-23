using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Ogre;
using Meitou.Data.Textures;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;

namespace Meitou.Game.Rendering.Sky;

/// <summary>
/// The weather's frame-wide surface values (docs/formats/weather.md "Rain and wetness", "Dust"): the game's shared parameters <c>wetness</c>,
/// <c>dustAmount</c>, <c>rainAmount</c> and <c>gameTime</c>, published to every program as the frame globals <c>uWeatherWet</c> and
/// <c>uWeatherDust</c> (<see cref="AtmosphereShaders.Functions"/> declares them and <c>makeWet</c> / <c>dustCover</c>), with the dust noise texture.
/// The terrain publishes the ground colour map the dust takes its colour from (<c>uWeatherGround</c>). At 0 everywhere the shaders change nothing.
/// The viewer sets the values from <c>--weather</c> or the test options; the scheduler's <c>WeatherState</c> replaces that later.
/// </summary>
internal sealed class WeatherSurfaces : IDisposable
{
    /// <summary>
    /// The game's file for the dust noise (the <c>dust</c> unit the material builder adds, docs/formats/runtime-materials.md).
    /// </summary>
    public const string NoiseFile = "Turbulent.dds";

    /// <summary>
    /// The game's <c>Turbulent.dds</c> as the dust noise (null: not found).
    /// </summary>
    readonly SampledImage? _noise;

    /// <summary>
    /// Shared <c>wetness</c> 0..1: how wet the ground and objects are.
    /// </summary>
    public float Wetness;

    /// <summary>
    /// Shared <c>dustAmount</c>: x the current dust (above 1 covers more), y the dust inside buildings, z the slope value.
    /// </summary>
    public Vector3 Dust;

    /// <summary>
    /// The weather's rain, 0..100 × strength: <c>rainAmount</c> is <c>saturate(rain / 50)</c>.
    /// </summary>
    public float Rain;

    /// <summary>
    /// The water shader's <c>gameTime</c> (game hours); the frame sets it.
    /// </summary>
    public float GameTime;

    /// <summary>
    /// Game seconds wrapping at 4096, exact to under a millisecond (<see cref="GameTime"/>'s float steps by more than a second late in a game): the
    /// characters' water beads move by it (<c>uWetClock</c>); the host sets it.
    /// </summary>
    public float Seconds;

    /// <summary>
    /// The world's surfaces show their wetness (Meitou, the "Rain drops and puddles" row; docs/formats/weather.md "Wet world"): drops and runs on
    /// objects, puddles on the ground. Off: the game's wet look only.
    /// </summary>
    public bool WetWorld = true;

    /// <summary>
    /// The last feet that stepped in a puddle (<c>uWetSplash</c>): x, z, <see cref="Seconds"/> at the step, the strength (0: none). The terrain draws
    /// their rings for <see cref="SplashSeconds"/>; an older one is cleared, so the wrapping clock cannot play it again.
    /// </summary>
    readonly Vector4[] _splashes = new Vector4[8];

    /// <summary>
    /// The slot of <see cref="_splashes"/> the next step takes (the oldest).
    /// </summary>
    int _nextSplash;

    /// <summary>
    /// How long a splash's rings are drawn, game seconds.
    /// </summary>
    public const float SplashSeconds = 3;

    /// <summary>
    /// The shader's <c>rainAmount</c>.
    /// </summary>
    public static float RainAmount(float rain) => Math.Clamp(rain / 50f, 0f, 1f);

    /// <summary>
    /// Loads the dust noise and publishes the weather's surface uniforms and the noise as frame globals.
    /// </summary>
    public WeatherSurfaces(IGpuContext gpu, AssetLocator assets)
    {
        if (assets.Find(NoiseFile) is { } path)
        {
            _noise = SampledImage.Rgba8(gpu, TextureLoader.LoadFile(path, allMips: false).Levels[0], repeat: true, mipmaps: true,
                    "weather dust noise");
        }
        var g = gpu.Globals;
        g.PublishUniform("uWeatherWet", () => new Vector4(Wetness, RainAmount(Rain), GameTime, Meitou.Data.World.WorldWater.Height));
        g.PublishUniform("uWetClock", () => Seconds);
        g.PublishUniform("uWetWorld", () => WetWorld ? 1f : 0f);
        g.PublishUniform("uWaterShore", () => Water.WaterFeatures.PhysicalShading ? 1f : 0f);
        g.PublishUniform("uWorldOrigin", () =>
        {
            var (ox, oz) = Meitou.Data.World.TerrainEditLayer.Shared.Maps.OriginWorld;
            return new Vector4(ox, oz, 0, 0);
        });
        g.PublishUniformArray("uWetSplash", _splashes, () => _splashes.Length);
        g.PublishUniform("uWeatherDust", () => new Vector4(Dust, 1));   // w 1: triplanar map features get dust too (always on)
        g.Publish("uWeatherDustNoise", () => _noise is { } n ? n.Sampled() : default);
    }

    /// <summary>
    /// Test overrides (<c>--wetness</c>, <c>--rain</c>, <c>--dust</c>; a NaN dust component keeps the weather's): they win over the weather state.
    /// </summary>
    public float? WetnessOverride, RainOverride;

    /// <summary>
    /// The dust test override (see <see cref="WetnessOverride"/>).
    /// </summary>
    public Vector3? DustOverride;

    /// <summary>
    /// A foot stepped in a puddle at <paramref name="at"/> (world x, z) now: its rings, of <paramref name="strength"/>, replace the oldest splash.
    /// </summary>
    public void AddSplash(Vector2 at, float strength)
    {
        _splashes[_nextSplash] = new Vector4(at.X, at.Y, Seconds, strength);
        _nextSplash = (_nextSplash + 1) % _splashes.Length;
    }

    /// <summary>
    /// Takes the frame's weather at the camera (the scheduler's ramps, or a forced record snapped to its targets), then the overrides.
    /// </summary>
    public void Apply(Data.World.WeatherState state)
    {
        Wetness = WetnessOverride ?? state.Wetness;
        for (int i = 0; i < _splashes.Length; i++)
            if (_splashes[i].W > 0 && (Seconds - _splashes[i].Z + 4096) % 4096 > SplashSeconds) _splashes[i].W = 0;
        Rain = RainOverride ?? state.Rain;
        var d = state.DustAmount;
        if (DustOverride is { } o) d = new Vector3(o.X, float.IsNaN(o.Y) ? d.Y : o.Y, float.IsNaN(o.Z) ? d.Z : o.Z);
        Dust = d;
    }

    /// <summary>
    /// Frees the dust noise.
    /// </summary>
    public void Dispose() => _noise?.Dispose();
}


/// <summary>
/// The weather bits of a mesh draw (<c>uSurface</c> in <see cref="Shaders.MeshFragment"/>, the push constants' spare word).
/// </summary>
static class MeshSurface
{
    /// <summary>
    /// The DUST define (building parts, triplanar map features): the weather's dust covers it.
    /// </summary>
    public const uint Dust = 1;

    /// <summary>
    /// The foliage shader: wetness with the fixed absorbance 0.9 (leaf and plant map features).
    /// </summary>
    public const uint Foliage = 2;

    /// <summary>
    /// The diffuse is one of the named metal textures (<see cref="MetalTextures"/>): what has no colour of its own is bare metal.
    /// </summary>
    public const uint MetalByTexture = 32;

    /// <summary>
    /// Skips world-space terrain-object ground blending on this draw (used for half-resolution water reflection draws).
    /// </summary>
    public const uint NoGroundBlend = 64;

    /// <summary>
    /// An impostor bake: neither dust nor wetness is baked in.
    /// </summary>
    public const uint NoWeather = 4;

    /// <summary>
    /// A building interior: <c>dustAmount.y</c> instead of x, and no rain (nothing marks an interior in the viewer yet).
    /// </summary>
    public const uint Interior = 8;

    /// <summary>
    /// A triplanar map feature: dust as well (<c>uWeatherDust.w</c> is always 1; the game's caller table gives them no DUST).
    /// </summary>
    public const uint TriplanarDust = 16;

    /// <summary>
    /// One of Meitou's glass bottles (<c>GlassBottles</c>): the objects' blended pass draws it as glass, refracting the scene's copy
    /// (docs/render-objects.md "Glass bottles"). Elsewhere it is an ordinary see-through item.
    /// </summary>
    public const uint Glass = 128;
}