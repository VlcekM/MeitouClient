using Meitou.Game.Rendering.Gpu;

namespace Meitou.Game.Rendering.Ui;

/// <summary>
/// Compiles and owns the single uber-shader used by <see cref="MeitouUiRenderer"/> for analytical SDF rounded rectangles, soft drop shadows,
/// recessed wells, GPU UV-tiled rust plates, GPU 9-slice surfaces, sprites/live portraits, radial gradients, and R8 font glyphs.
/// GLSL 330 core compiles cleanly to SPIR-V (Vulkan) and translates via SPIRV-Cross to MSL 3.0 (Metal).
/// </summary>
internal sealed class MeitouUiShader : IDisposable
{
    /// <summary>
    /// Vertex stride in floats (26 floats = 104 bytes per vertex) for SDF shapes.
    /// </summary>
    public const int VertexFloats = 26;

    /// <summary>
    /// Vertex stride in bytes for SDF shapes.
    /// </summary>
    public const int VertexBytes = VertexFloats * 4;

    /// <summary>
    /// Vertex stride in floats (8 floats = 32 bytes per vertex) for lightweight R8 text glyphs.
    /// </summary>
    public const int GlyphVertexFloats = 8;

    /// <summary>
    /// Vertex stride in bytes for lightweight R8 text glyphs.
    /// </summary>
    public const int GlyphVertexBytes = GlyphVertexFloats * 4;

    /// <summary>
    /// Solid or vertical-gradient SDF rounded rectangle with optional 1px inner rim and top highlight hairline.
    /// </summary>
    public const float ModeSolid = 0f;

    /// <summary>
    /// Analytical soft SDF drop shadow.
    /// </summary>
    public const float ModeShadow = 1f;

    /// <summary>
    /// Recessed dark well (<c>.m-well</c>) with inner top/edge shading and 1px rim.
    /// </summary>
    public const float ModeWell = 2f;

    /// <summary>
    /// GPU UV-tiled rust plate (<c>.m-plate</c>) blended with vertical tint gradient, 1px rim, and top highlight hairline.
    /// </summary>
    public const float ModeRustPlate = 3f;

    /// <summary>
    /// GPU 9-slice surface (forged button, deckled paper rim, message banner) clipped to SDF rounded corners.
    /// </summary>
    public const float ModeNineSlice = 4f;

    /// <summary>
    /// Textured sprite or live render-target (portrait atlas, mod icon) clipped to SDF rounded corners with optional inner border.
    /// </summary>
    public const float ModeSprite = 5f;

    /// <summary>
    /// R8 coverage glyph sampled from a <see cref="UiFont"/> atlas.
    /// </summary>
    public const float ModeGlyph = 6f;

    /// <summary>
    /// Analytical radial gradient (HUD corner vignette, portrait radial backdrop).
    /// </summary>
    public const float ModeRadial = 7f;

    /// <summary>
    /// 2D HSV Saturation-Value colour plane for the hue in <c>vColor.x</c> (0..1), clipped to SDF rounded corners with optional rim.
    /// </summary>
    public const float ModeHsvPlane = 8f;

    /// <summary>
    /// Horizontal 0..360 degree HSV hue spectrum bar clipped to SDF rounded corners with optional rim.
    /// </summary>
    public const float ModeHueBar = 9f;

    /// <summary>
    /// Vertex shader source.
    /// </summary>
    const string VertexSource = """
        #version 330 core
        layout(location = 0) in vec2 aPos;
        layout(location = 1) in vec2 aLocal;
        layout(location = 2) in vec2 aHalfSize;
        layout(location = 3) in vec4 aUv;
        layout(location = 4) in vec4 aColor;
        layout(location = 5) in vec4 aColor2;
        layout(location = 6) in vec4 aParams;
        layout(location = 7) in vec4 aRectUv;

        uniform vec2 uScreen;

        out vec2 vLocal;
        flat out vec2 vHalfSize;
        out vec4 vUv;
        flat out vec4 vColor;
        flat out vec4 vColor2;
        flat out vec4 vParams;
        flat out vec4 vRectUv;

        void main()
        {
            vLocal = aLocal;
            vHalfSize = aHalfSize;
            vUv = aUv;
            vColor = aColor;
            vColor2 = aColor2;
            vParams = aParams;
            vRectUv = aRectUv;
            gl_Position = vec4(aPos / uScreen * vec2(2.0, -2.0) + vec2(-1.0, 1.0), 0.0, 1.0);
        }
        """;

    /// <summary>
    /// Fragment shader source.
    /// </summary>
    const string FragmentSource = """
        #version 330 core
        in vec2 vLocal;
        flat in vec2 vHalfSize;
        in vec4 vUv;
        flat in vec4 vColor;
        flat in vec4 vColor2;
        flat in vec4 vParams;
        flat in vec4 vRectUv;

        uniform sampler2D uAtlas;

        out vec4 fragColour;

        float sdRoundBox(vec2 p, vec2 b, float r)
        {
            float cr = min(r, min(b.x, b.y));
            vec2 q = abs(p) - b + vec2(cr);
            return min(max(q.x, q.y), 0.0) + length(max(q, 0.0)) - cr;
        }

        float mapNine(float p, float len, float dstBorder, float srcBorder)
        {
            float b = min(dstBorder, len * 0.5);
            if (p < b) return (p / max(b, 0.001)) * srcBorder;
            if (p > len - b) return 1.0 - ((len - p) / max(b, 0.001)) * srcBorder;
            float mid = max(len - 2.0 * b, 0.001);
            return srcBorder + ((p - b) / mid) * (1.0 - 2.0 * srcBorder);
        }

        vec3 hsvToRgb(vec3 c)
        {
            vec4 K = vec4(1.0, 2.0 / 3.0, 1.0 / 3.0, 3.0);
            vec3 p = abs(fract(c.xxx + K.xyz) * 6.0 - K.www);
            return c.z * mix(K.xxx, clamp(p - K.xxx, 0.0, 1.0), c.y);
        }

        void main()
        {
            int mode = int(vParams.z + 0.5);

            float d = sdRoundBox(vLocal, vHalfSize, vParams.x);

            if (mode == 1)
            {
                float soft = max(vParams.y, 1.0);
                float a = 1.0 - smoothstep(-soft * 0.15, soft, d);
                fragColour = vec4(vColor.rgb, vColor.a * a * a);
                return;
            }

            float cov = 1.0 - smoothstep(-0.5, 0.5, d);

            if (mode == 0)
            {
                vec4 col = vColor;
                if (vParams.y < -0.5)
                {
                    float t = clamp((vLocal.y / max(vHalfSize.y, 0.5)) * 0.5 + 0.5, 0.0, 1.0);
                    col = mix(vColor, vColor2, t);
                }
                else if (vParams.y > 0.01)
                {
                    float rim = smoothstep(-vParams.y - 0.5, -vParams.y + 0.5, d);
                    col.rgb = mix(col.rgb, vColor2.rgb, rim * vColor2.a);
                    col.a = max(col.a, rim * vColor2.a);
                }

                if (vParams.w > 0.001)
                {
                    float topLine = (1.0 - smoothstep(0.0, 1.5, vLocal.y + vHalfSize.y)) * (1.0 - smoothstep(-1.5, 0.0, d));
                    col.rgb = mix(col.rgb, vec3(0.851, 0.808, 0.722), topLine * vParams.w);
                }

                fragColour = vec4(col.rgb, col.a * cov);
                return;
            }

            if (mode == 2)
            {
                vec4 col = vColor;
                float topShadow = 1.0 - smoothstep(0.0, 6.0, vLocal.y + vHalfSize.y);
                float edgeShadow = 1.0 - smoothstep(0.0, 4.0, -d);
                col.rgb *= (1.0 - topShadow * 0.35 - edgeShadow * 0.20);
                float rim = smoothstep(-1.25, -0.25, d);
                col.rgb = mix(col.rgb, vColor2.rgb, rim * vColor2.a);
                fragColour = vec4(col.rgb, col.a * cov);
                return;
            }

            if (mode == 3)
            {
                vec2 tilePx = vLocal + vHalfSize + vUv.zw + vec2(60.0, 180.0);
                vec2 p = fract(tilePx / vec2(400.0, 510.0) * 0.5) * 2.0;
                vec2 tileNorm = 1.0 - abs(p - 1.0);
                vec2 sampleUv = vRectUv.xy + tileNorm * vRectUv.zw;
                vec3 rawTex = texture(uAtlas, sampleUv).rgb;
                float luma = dot(rawTex, vec3(0.299, 0.587, 0.114));
                vec3 texRgb = mix(vec3(luma), rawTex, 0.38) * 0.72;
                vec3 baseRgb = mix(vec3(0.114, 0.098, 0.090), texRgb, clamp(vParams.w * 0.50, 0.0, 1.0));
                float t = clamp((vLocal.y / max(vHalfSize.y, 0.5)) * 0.5 + 0.5, 0.0, 1.0);
                vec4 tint = mix(vColor, vColor2, t);
                vec3 rgb = mix(baseRgb, tint.rgb, tint.a);

                float rim = smoothstep(-1.25, -0.25, d);
                rgb = mix(rgb, vec3(0.769, 0.682, 0.549), rim * vParams.y);
                float topLine = (1.0 - smoothstep(0.0, 1.5, vLocal.y + vHalfSize.y)) * (1.0 - rim);
                rgb = mix(rgb, vec3(0.851, 0.808, 0.722), topLine * 0.11);

                fragColour = vec4(rgb, clamp(vUv.x, 0.0, 1.0) * cov);
                return;
            }

            if (mode == 4)
            {
                vec2 size = vHalfSize * 2.0;
                vec2 px = vLocal + vHalfSize;
                float u = mapNine(px.x, size.x, vUv.z, vUv.x);
                float v = mapNine(px.y, size.y, vUv.w, vUv.y);
                vec2 sampleUv = vRectUv.xy + vec2(u, v) * vRectUv.zw;
                vec4 tex = texture(uAtlas, sampleUv);
                vec4 col = vec4(tex.rgb * vColor.rgb, tex.a * vColor.a);

                if (vParams.y > 0.01)
                {
                    float rim = smoothstep(-vParams.y - 0.5, -vParams.y + 0.5, d);
                    col.rgb = mix(col.rgb, vColor2.rgb, rim * vColor2.a);
                }

                if (vParams.w > 0.001)
                {
                    float topLine = (1.0 - smoothstep(0.0, 1.5, vLocal.y + vHalfSize.y)) * (1.0 - smoothstep(-1.5, 0.0, d));
                    col.rgb = mix(col.rgb, vec3(0.851, 0.808, 0.722), topLine * vParams.w);
                }

                fragColour = vec4(col.rgb, col.a * cov);
                return;
            }

            if (mode == 5)
            {
                vec4 tex = texture(uAtlas, vUv.xy);
                if (vRectUv.x > 0.001)
                {
                    float luma = dot(tex.rgb, vec3(0.299, 0.587, 0.114));
                    tex.rgb = mix(tex.rgb, vec3(luma), vRectUv.x);
                }

                vec4 col = tex * vColor;
                if (vParams.y > 0.01)
                {
                    float rim = smoothstep(-vParams.y - 0.5, -vParams.y + 0.5, d);
                    col.rgb = mix(col.rgb, vColor2.rgb, rim * vColor2.a);
                    col.a = max(col.a, rim * vColor2.a);
                }

                if (vParams.w > 0.001)
                {
                    float normY = (vLocal.y + vHalfSize.y) / max(vHalfSize.y * 2.0, 1.0);
                    float edgeFade = 1.0 - smoothstep(1.0 - vParams.w, 1.0, normY);
                    col.a *= edgeFade;
                }

                if (vUv.z > 0.001)
                {
                    float edgeX = abs(vLocal.x) / max(vHalfSize.x, 0.5);
                    col.a *= 1.0 - smoothstep(1.0 - vUv.z * 2.0, 1.0, edgeX);
                }

                if (vUv.w > 0.001)
                {
                    float normY = (vLocal.y + vHalfSize.y) / max(vHalfSize.y * 2.0, 1.0);
                    col.a *= smoothstep(0.0, vUv.w, normY);
                }

                fragColour = vec4(col.rgb, col.a * cov);
                return;
            }

            if (mode == 8)
            {
                vec2 uv01 = clamp((vLocal + vHalfSize) / max(vHalfSize * 2.0, vec2(1.0)), 0.0, 1.0);
                vec3 rgb = hsvToRgb(vec3(vColor.x, uv01.x, 1.0 - uv01.y));
                vec4 col = vec4(rgb, vColor.a);
                if (vParams.y > 0.01)
                {
                    float rim = smoothstep(-vParams.y - 0.5, -vParams.y + 0.5, d);
                    col.rgb = mix(col.rgb, vColor2.rgb, rim * vColor2.a);
                    col.a = max(col.a, rim * vColor2.a);
                }

                fragColour = vec4(col.rgb, col.a * cov);
                return;
            }

            if (mode == 9)
            {
                float u01 = clamp((vLocal.x + vHalfSize.x) / max(vHalfSize.x * 2.0, 1.0), 0.0, 1.0);
                vec3 rgb = hsvToRgb(vec3(u01, 1.0, 1.0));
                vec4 col = vec4(rgb, vColor.a);
                if (vParams.y > 0.01)
                {
                    float rim = smoothstep(-vParams.y - 0.5, -vParams.y + 0.5, d);
                    col.rgb = mix(col.rgb, vColor2.rgb, rim * vColor2.a);
                    col.a = max(col.a, rim * vColor2.a);
                }

                fragColour = vec4(col.rgb, col.a * cov);
                return;
            }

            vec2 dNorm = (vLocal - vUv.zw) / max(vHalfSize, vec2(0.5));
            float r = clamp(length(dNorm), 0.0, 1.0);
            float f = smoothstep(0.18, 0.88, r);
            vec4 rcol = mix(vColor, vColor2, f);
            fragColour = vec4(rcol.rgb, rcol.a * cov);
        }
        """;

    /// <summary>
    /// Lightweight vertex shader for R8 text glyphs (32 bytes/vertex, 3 attributes).
    /// </summary>
    const string GlyphVertexSource = """
        #version 330 core
        layout(location = 0) in vec2 aPos;
        layout(location = 1) in vec2 aUv;
        layout(location = 2) in vec4 aColor;

        uniform vec2 uScreen;

        out vec2 vUv;
        flat out vec4 vColor;

        void main()
        {
            vUv = aUv;
            vColor = aColor;
            gl_Position = vec4(aPos / uScreen * vec2(2.0, -2.0) + vec2(-1.0, 1.0), 0.0, 1.0);
        }
        """;

    /// <summary>
    /// Lightweight fragment shader for R8 text glyphs.
    /// </summary>
    const string GlyphFragmentSource = """
        #version 330 core
        in vec2 vUv;
        flat in vec4 vColor;

        uniform sampler2D uAtlas;

        out vec4 fragColour;

        void main()
        {
            float cov = texture(uAtlas, vUv).r;
            fragColour = vec4(vColor.rgb, vColor.a * cov);
        }
        """;

    /// <summary>
    /// The compiled legacy SDF shape shader program.
    /// </summary>
    public LegacyProgram Program { get; }

    /// <summary>
    /// Viewport size uniform handle for <see cref="Program"/>.
    /// </summary>
    public UniformHandle ScreenUniform { get; }

    /// <summary>
    /// Texture atlas sampler slot for <see cref="Program"/>.
    /// </summary>
    public SamplerSlot AtlasSampler { get; }

    /// <summary>
    /// The compiled lightweight R8 glyph shader program.
    /// </summary>
    public LegacyProgram GlyphProgram { get; }

    /// <summary>
    /// Viewport size uniform handle for <see cref="GlyphProgram"/>.
    /// </summary>
    public UniformHandle GlyphScreenUniform { get; }

    /// <summary>
    /// Font atlas sampler slot for <see cref="GlyphProgram"/>.
    /// </summary>
    public SamplerSlot GlyphAtlasSampler { get; }

    /// <summary>
    /// Compiles the native Meitou UI SDF and lightweight glyph shaders on <paramref name="gpu"/>.
    /// </summary>
    public MeitouUiShader(IGpuContext gpu)
    {
        Program = LegacyProgram.Create(gpu, VertexSource, FragmentSource, "meitou ui");
        ScreenUniform = Program.Uniform("uScreen");
        AtlasSampler = Program.Sampler("uAtlas");

        GlyphProgram = LegacyProgram.Create(gpu, GlyphVertexSource, GlyphFragmentSource, "meitou ui glyph");
        GlyphScreenUniform = GlyphProgram.Uniform("uScreen");
        GlyphAtlasSampler = GlyphProgram.Sampler("uAtlas");
    }

    /// <summary>
    /// Releases both shader programs.
    /// </summary>
    public void Dispose()
    {
        Program.Dispose();
        GlyphProgram.Dispose();
    }
}
