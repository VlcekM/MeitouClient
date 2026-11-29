using Meitou.Content;
using Meitou.Game.Rendering.Characters;
using Meitou.Game.Rendering.Sky;

namespace Meitou.Tests.Modding;

/// <summary>
/// The code mods' character surface hooks (docs/modding.md "Character surface hooks"): the manifest key, which files go into the characters'
/// colour program and the names they get there, the marks that choose the parts, and that the hooks reach the programs only when installed.
/// </summary>
[Collection("CharacterSurfaceHooks")]
public class CharacterSurfaceHookTests
{
    /// <summary>
    /// A hook as Brutality writes its wound overlays: a helper, the feathered disc, the vertex colour as pigment and strength.
    /// </summary>
    const string Wounds = """
        float stainOf(vec2 uv) { return 0.58 * sin(uv.x * 12.7 + uv.y * 8.8); }
        void hookSurface(inout vec3 albedo, inout float gloss, inout float metal, inout float alpha, vec2 uv, vec4 meshColour, vec3 bind)
        {
            float edge = length(uv) + 0.095 * stainOf(uv);
            alpha = clamp((1.0 - smoothstep(0.38, 1.05, edge)) * meshColour.a, 0.0, 1.0);
            albedo = meshColour.rgb;
            gloss = 0.15;
            metal = 0.0;
        }
        """;

    /// <summary>
    /// A second mod's hook with the first one's helper name under another meaning.
    /// </summary>
    const string Wet = """
        float stainOf(vec2 uv) { return uv.x; }
        void hookSurface(inout vec3 albedo, inout float gloss, inout float metal, inout float alpha, vec2 uv, vec4 meshColour, vec3 bind)
        {
            gloss = mix(gloss, 0.65, meshColour.a * stainOf(uv));
        }
        """;

    static CharacterSurfaceHooks.Source Source(string id, string text) => new(id, new CodeModCharacterSurface("surface.glsl"), text);

    [Fact]
    public void The_manifest_key_names_a_file_in_the_mods_folder()
    {
        string folder = Path.Combine(Path.GetTempPath(), "meitou-surface-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string path = Path.Combine(folder, "meitou.json");
            CodeModCharacterSurface? Read(string surface)
            {
                File.WriteAllText(path, """
                    { "id": "sample", "apiVersion": 2, "assemblies": ["Sample.dll"], "entry": "Sample.Mod" SURFACE }
                    """.Replace("SURFACE", surface));
                return CodeModManifest.Read(path).CharacterSurface;
            }

            Assert.Null(Read(""));
            Assert.Equal("wounds.glsl", Read(""", "characterSurface": { "file": "wounds.glsl" }""")!.File);
            Assert.Throws<InvalidDataException>(() => Read(", \"characterSurface\": \"wounds.glsl\""));
            Assert.Throws<InvalidDataException>(() => Read(""", "characterSurface": { "file": "../wounds.glsl" }"""));
            Assert.Throws<InvalidDataException>(() => Read(""", "characterSurface": { }"""));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Theory]
    [InlineData(Wounds, null)]
    [InlineData("void hookSurface(inout vec3 a, inout float g, inout float m, inout float o, vec2 uv, vec4 c, vec3 b) { o = c.a; }", null)]
    [InlineData("float helper(float x) { return x; }", "hookSurface")]
    [InlineData("uniform float uMine;\nvoid hookSurface(inout vec3 a, inout float g, inout float m, inout float o, vec2 uv, vec4 c, vec3 b) { }", "'uniform'")]
    [InlineData("void hookSurface(inout vec3 a, inout float g, inout float m, inout float o, vec2 uv, vec4 c, vec3 b) { discard; }", "discard")]
    public void A_surface_file_goes_in_or_is_refused_with_its_reason(string text, string? problem)
    {
        string? read = LightingHookFile.ParseSurface(text, 0, out string? reason);
        if (problem is null)
        {
            Assert.Null(reason);
            Assert.Contains("meitouSurface0_hookSurface", read);
        }
        else
        {
            Assert.Null(read);
            Assert.Contains(problem, reason);
        }
    }

    [Fact]
    public void Two_hooks_keep_their_own_helpers_and_compile_together()
    {
        CharacterSurfaceHooks.Reset();
        try
        {
            var refused = CharacterSurfaceHooks.Install([Source("sample.wounds", Wounds), Source("sample.wet", Wet)]);
            Assert.Empty(refused);
            Assert.Equal(2, CharacterSurfaceHooks.Installed.Count);
            string block = CharacterSurfaceHooks.Block();
            Assert.Contains("meitouSurface0_stainOf", block);
            Assert.Contains("meitouSurface1_stainOf", block);
            string call = CharacterSurfaceHooks.Call();
            Assert.Contains("surfaceHook == 1u) meitouSurface0_hookSurface", call);
            Assert.Contains("surfaceHook == 2u) meitouSurface1_hookSurface", call);
            // Made once: a hook installed after the text is read is left out.
            Assert.Single(CharacterSurfaceHooks.Install([Source("sample.late", Wet)]));
        }
        finally
        {
            CharacterSurfaceHooks.Reset();
        }
    }

    [Fact]
    public void A_hook_that_does_not_compile_is_left_out()
    {
        CharacterSurfaceHooks.Reset();
        try
        {
            const string broken = "void hookSurface(inout vec3 a, inout float g, inout float m, inout float o, vec2 uv, vec4 c, vec3 b) { o = c; }";
            var refused = CharacterSurfaceHooks.Install([Source("sample.broken", broken), Source("sample.wounds", Wounds)]);
            Assert.Equal("sample.broken", Assert.Single(refused).ModId);
            Assert.Equal("sample.wounds", Assert.Single(CharacterSurfaceHooks.Installed).ModId);
            Assert.Equal(0, CharacterSurfaceHooks.Installed[0].Index);
        }
        finally
        {
            CharacterSurfaceHooks.Reset();
        }
    }

    [Fact]
    public void Without_a_hook_the_colour_program_holds_no_hook_code()
    {
        CharacterSurfaceHooks.Reset();
        Assert.Equal("", CharacterSurfaceHooks.Block());
        Assert.Equal("", CharacterSurfaceHooks.Call());
        CharacterSurfaceHooks.Reset();
    }
}
