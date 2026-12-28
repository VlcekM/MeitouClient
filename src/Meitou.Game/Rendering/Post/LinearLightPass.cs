using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Sky;

namespace Meitou.Game.Rendering.Post;

/// <summary>
/// Linear lighting's lamps (docs/render-lights.md "Linear lighting"): while <see cref="LightModel.Apart"/> is set, the opaque scene's lit fragments
/// write the lamps' linear light apart (location 3, <c>GiResolveShaders.WithAlbedo</c>) into <see cref="Light"/>; the lamps' traced shadows take
/// their lost light off it; <see cref="Merge"/> then adds it as light to each pixel's unhazed light and hazes the sum again, after the GI resolve and
/// the characters' gathered light are on the scene. The light target and the scene's copy; each backend draws the merge with its own programs.
/// </summary>
sealed class LinearLightPass(IGpuContext gpu) : IDisposable
{
    /// <summary>
    /// The merge (RGB only; the scene's alpha is the characters' occlusion mask): the pixel's light before the haze, <c>(scene - add) / mul</c> with
    /// the haze's coefficients at its point (<c>atmoApply</c> is linear in the colour), decoded, the lamps added, encoded and hazed again. A pixel
    /// the haze hides wholly keeps its colour.
    /// </summary>
    public static readonly string Merge = "#version 330 core\n" + AtmosphereShaders.Functions + Gi.GiResolveShaders.Reconstruct + """
        in vec2 vUv;
        out vec4 fragColour;
        uniform sampler2D uScene;    // the scene's colour, copied
        uniform sampler2D uLamps;    // the lamps' linear light (lampLightOut)

        void main()
        {
            ivec2 px = ivec2(floor(gl_FragCoord.xy));
            vec3 lamps = max(texelFetch(uLamps, px, 0).rgb, vec3(0.0));
            if (max(lamps.r, max(lamps.g, lamps.b)) <= 0.0) discard;
            float z = depthAt(px);
            if (z <= 0.0) discard;
            vec3 hazeMul, hazeAdd;
            atmoApplyCoefficients(uGiEye, positionAt(px, z), hazeMul, hazeAdd);
            vec3 scene = texelFetch(uScene, px, 0).rgb;
            vec3 lit = (scene - hazeAdd) / max(hazeMul, vec3(1e-4));
            vec3 merged = hazeMul * lightEncode(lightDecode(lit) + lamps) + hazeAdd;
            fragColour = vec4(mix(scene, merged, step(vec3(1e-4), hazeMul)), 0.0);
        }
        """;

    /// <summary>
    /// The lamps' linear light at the render size (R11G11B10F; null while linear lighting is off).
    /// </summary>
    GpuTexture? _light;

    /// <summary>
    /// The scene's colour as the merge reads it (made on first merge).
    /// </summary>
    GpuTexture? _copy;

    /// <summary>
    /// The lamps' light target as <see cref="Light"/> last made it (null: none).
    /// </summary>
    public GpuTexture? Current => _light;

    /// <summary>
    /// The lamps' light target while this frame writes them apart (<see cref="LightModel.Apart"/>), else null.
    /// </summary>
    public GpuTexture? Apart => LightModel.Apart ? _light : null;

    /// <summary>
    /// The lamps' light target of this frame's scene passes: made at <paramref name="width"/> x <paramref name="height"/> while
    /// <see cref="LightModel.Linear"/> is on and a pass reads the lamps' light before the merge (<paramref name="read"/>: the GI resolve, the
    /// lamps' traced shadows and the characters' gathered light, which all need the frame's GI resolve), freed (null) otherwise. Without it the
    /// lit fragments add their lamps themselves, the same sum (docs/render-lights.md "Linear lighting"), and no merge runs.
    /// </summary>
    public GpuTexture? Light(int width, int height, bool read)
    {
        if (!LightModel.Linear || !read)
        {
            Free();
            return null;
        }
        if (_light is { } l && l.Desc.Width == width && l.Desc.Height == height) return l;

        Free();
        _light = gpu.CreateTexture(new TextureDesc(InternalFormat.Rgba16F, width, height,
            Use: TextureUse.ColourTarget | TextureUse.Sampled, Name: "linear lamps")
        {
            Transient = new TransientLifetime(TransientPhase.OpaqueScene, TransientPhase.FogAndAo),
        });
        return _light;
    }

    /// <summary>
    /// <paramref name="scene"/> copied (no rendering open on <paramref name="cmd"/>) for the merge to read.
    /// </summary>
    public GpuTexture Copy(IGpuCommandList cmd, GpuTexture scene)
    {
        var d = scene.Desc;
        if (_copy is not { } c || c.Desc.Width != d.Width || c.Desc.Height != d.Height || c.Desc.Format != d.Format)
        {
            _copy?.Dispose();
            _copy = gpu.CreateTexture(new TextureDesc(d.Format, d.Width, d.Height, Use: TextureUse.Sampled | TextureUse.TransferDst,
                Name: "linear lamps scene")
            {
                Transient = TransientLifetime.Single(TransientPhase.CharacterOcclusion),
            });
        }

        gpu.BeginTransientPhase(TransientPhase.CharacterOcclusion);
        cmd.Blit(scene, _copy, TextureMinFilter.Nearest);
        return _copy;
    }

    /// <summary>
    /// Frees both targets.
    /// </summary>
    void Free()
    {
        _light?.Dispose();
        _copy?.Dispose();
        (_light, _copy) = (null, null);
    }

    /// <summary>
    /// Frees both targets.
    /// </summary>
    public void Dispose() => Free();
}
