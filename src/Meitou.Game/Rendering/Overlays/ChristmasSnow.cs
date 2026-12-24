using System.Numerics;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Sky;

namespace Meitou.Game.Rendering.Overlays;

/// <summary>
/// A repeating volume of falling snow centred on the camera. World-space positions survive pans and zooms without spawning emitters.
/// </summary>
sealed class ChristmasSnow : IDisposable
{
    /// <summary>
    /// Two triangles per flake. Wrap beyond the fade radius so entering flakes do not pop into view.
    /// </summary>
    const string Vertex = """
        #version 330 core
        uniform mat4 uViewProjection;
        uniform vec3 uEye;
        uniform vec3 uScreenTime;
        out vec2 vCorner;
        out float vOpacity;
        vec3 random3(float seed)
        {
            vec3 p = fract(vec3(seed) * vec3(0.1031, 0.1030, 0.0973));
            p += dot(p, p.yzx + 33.33);
            return fract((p.xxy + p.yzz) * p.zyx);
        }
        void main()
        {
            int corner = gl_VertexID % 6;
            float seed = float(gl_VertexID / 6) + 1.0;
            vec3 r = random3(seed);
            float time = uScreenTime.z;
            float wave = r.z * 50.0 + time * (0.7 + r.x);
            vec3 motion = vec3(time * 3.2 + sin(wave) * 1.8, -time * (7.0 + 7.0 * r.x), cos(wave) * 1.5);
            vec3 pos = mod(r * 420.0 + motion - uEye + 210.0, 420.0) - 210.0;
            float d = length(pos);
            vCorner = vec2(corner == 1 || corner == 2 || corner == 4 ? 1.0 : -1.0, corner == 0 || corner == 1 || corner == 3 ? -1.0 : 1.0);
            vOpacity = (1.0 - smoothstep(90.0, 207.0, d)) * smoothstep(3.0, 12.0, d) * (0.48 + 0.47 * r.y);
            vec4 clip = uViewProjection * vec4(pos, 1.0);
            float radius = clamp((0.07 + 0.12 * r.z) * uScreenTime.y / max(clip.w, 1.0), 0.95, 4.0);
            clip.xy += vCorner * (2.0 * radius / uScreenTime.xy) * clip.w;
            gl_Position = clip;
        }
        """;

    /// <summary>
    /// Premultiplied flakes stop at opaque scene depth, including terrain and buildings.
    /// </summary>
    const string Fragment = """
        #version 330 core
        in vec2 vCorner;
        in float vOpacity;
        uniform sampler2D uSceneDepth;
        uniform vec2 uDepthScale;
        out vec4 fragColour;
        """ + DepthConvention.Glsl + """
        void main()
        {
            float alpha = vOpacity * (1.0 - smoothstep(0.13, 1.0, dot(vCorner, vCorner)));
            if (alpha < 0.025) discard;
            float scene = texelFetch(uSceneDepth, ivec2(gl_FragCoord.xy * uDepthScale), 0).r;
            if (depthNearerThan(scene, gl_FragCoord.z)) discard;
            fragColour = vec4(vec3(0.94, 0.97, 1.0) * alpha, alpha);
        }
        """;

    /// <summary>
    /// Snow shares the multisampled marker pass and depth target.
    /// </summary>
    internal readonly NativeSegment Segment;

    /// <summary>
    /// Procedural vertex and depth-tested fragment programs.
    /// </summary>
    readonly LegacyProgram _program;

    /// <summary>
    /// Depth image for the current view.
    /// </summary>
    readonly SamplerSlot _depth;

    /// <summary>
    /// Camera, rendering scale and time uniforms.
    /// </summary>
    readonly UniformHandle _vp, _eye, _screenTime, _scale;

    /// <summary>
    /// Compile once with the seasonal prop programs.
    /// </summary>
    internal ChristmasSnow(IGpuContext gpu)
    {
        _program = LegacyProgram.Create(gpu, Vertex, Fragment, "Christmas snow");
        Segment = new NativeSegment(gpu, _program, PrimitiveType.Triangles, "Christmas snow");
        _vp = _program.Uniform("uViewProjection");
        _eye = _program.Uniform("uEye");
        _screenTime = _program.Uniform("uScreenTime");
        _depth = _program.Sampler("uSceneDepth");
        _scale = _program.Uniform("uDepthScale");
    }

    /// <summary>
    /// Draw in output pixels while sampling depth at the scene resolution.
    /// </summary>
    internal void Frame(Matrix4x4 vp, Vector3 eye, SampledTexture depth, float x, float y, float time, int width, int height)
    {
        _program.Set(_vp, in vp);
        _program.Set(_eye, eye);
        _program.Set(_screenTime, new Vector3(width, height, time));
        _program.Bind(_depth, depth);
        _program.Set(_scale, x, y);
    }

    /// <summary>
    /// Submit the volume without per-flake CPU work.
    /// </summary>
    internal void Draw(IGpuCommandList cmd)
    {
        _program.Flush(cmd);
        cmd.Draw(36000 * 6);
    }

    /// <summary>
    /// Release the program with its owning renderer.
    /// </summary>
    public void Dispose() => _program.Dispose();
}
