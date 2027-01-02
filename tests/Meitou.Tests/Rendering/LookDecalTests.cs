using Meitou.Data.Characters;
using Meitou.Game.Rendering.Characters;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Gpu.Shaders;
using Meitou.Game.Rendering.Metal;
using Silk.NET.SPIRV;

namespace Meitou.Tests.Rendering;

/// <summary>
/// The code mods' images over the skin (docs/modding.md "Look extras", <see cref="LookDecal"/>): how every mod's are merged and checked, the tint
/// companion record that carries them to the shader, and the characters' colour program compiling with them.
/// </summary>
public sealed class LookDecalTests
{
    /// <summary>
    /// A tattoo on the body texture.
    /// </summary>
    static LookDecal Ink(string file) => new(LookArea.Body, file);

    [Fact]
    public void Decals_merge_in_registration_order_and_stop_at_the_cap()
    {
        var first = new LookExtras { Decals = [Ink("a.dds"), Ink("b.dds"), Ink("c.dds")] };
        var second = new LookExtras { Decals = [Ink("d.dds"), Ink("e.dds")] };

        var merged = ModLooks.Merge([first, second]);

        Assert.Equal(["a.dds", "b.dds", "c.dds", "d.dds"], merged.Decals.Select(d => d.Texture));
        Assert.Equal(ModLooks.MaxDecals, merged.Decals.Count);
    }

    [Fact]
    public void Decals_do_not_take_the_tints_room()
    {
        var tint = new LookTint(LookArea.Body, new(0.5f, 0.5f), 0.1f, new(1, 0, 0));
        var extras = new LookExtras { Tints = [tint, tint, tint, tint], Decals = [Ink("a.dds")] };

        var merged = ModLooks.Merge([extras]);

        Assert.Equal(ModLooks.MaxTints, merged.Tints.Count);
        Assert.Single(merged.Decals);
    }

    [Theory]
    [InlineData("", 1f, LookDecalBlend.Multiply, LookArea.Body)]
    [InlineData("  ", 1f, LookDecalBlend.Multiply, LookArea.Body)]
    [InlineData("a.dds", -0.1f, LookDecalBlend.Multiply, LookArea.Body)]
    [InlineData("a.dds", 1.5f, LookDecalBlend.Over, LookArea.Head)]
    [InlineData("a.dds", float.NaN, LookDecalBlend.Multiply, LookArea.Body)]
    [InlineData("a.dds", 1f, (LookDecalBlend)7, LookArea.Body)]
    [InlineData("a.dds", 1f, LookDecalBlend.Multiply, (LookArea)7)]
    public void A_decal_that_is_not_valid_leaves_the_extras_out(string file, float strength, LookDecalBlend blend, LookArea area)
    {
        var extras = new LookExtras { Decals = [new LookDecal(area, file) { Strength = strength, Blend = blend }] };

        Assert.NotNull(ModLooks.ExtrasProblem(extras));
    }

    [Fact]
    public void Null_decals_are_refused_and_valid_ones_pass()
    {
        Assert.NotNull(ModLooks.ExtrasProblem(new LookExtras { Decals = [null!] }));
        Assert.NotNull(ModLooks.ExtrasProblem(new LookExtras { Decals = null! }));

        var valid = new LookExtras { Decals = [Ink("a.dds"), new LookDecal(LookArea.Head, "b.dds") { Strength = 0, Blend = LookDecalBlend.Over }] };
        Assert.Null(ModLooks.ExtrasProblem(valid));
    }

    [Fact]
    public void The_companion_carries_only_resident_decals_and_keeps_the_tint_count()
    {
        var tint = new LookTint(LookArea.Head, new(0.25f, 0.75f), 0.05f, new(0, 0, 1));
        LookDecal[] decals = [Ink("a.dds"), new LookDecal(LookArea.Head, "b.dds") { Strength = 0.5f, Blend = LookDecalBlend.Over }, Ink("c.dds")];
        var bound = new CharacterLookDecals { Mask = 0b011 };
        bound.Index[0] = 40;
        bound.Index[1] = 41;
        bound.Index[2] = 42;

        var r = CharacterLookTints.Record([tint], decals, in bound);

        Assert.Equal(1u, r.VestCount & 7u);
        Assert.Equal(0b011u, (r.VestCount >> 8) & 15u);
        Assert.Equal(40u, r.Tex[8]);
        Assert.Equal(41u, r.Tex[9]);
        Assert.Equal(0u, r.Tex[10]);
        Assert.Equal((uint)LookArea.Body, r.Tex[12]);
        Assert.Equal((uint)LookArea.Head | ((uint)LookDecalBlend.Over << 4), r.Tex[13]);
        Assert.Equal(1f, BitConverter.UInt32BitsToSingle(r.Tex[16]));
        Assert.Equal(0.5f, BitConverter.UInt32BitsToSingle(r.Tex[17]));
        Assert.Equal((uint)LookArea.Head, r.Tex[0]);
    }

    [Fact]
    public void Bindings_differ_by_index_or_residency()
    {
        var a = new CharacterLookDecals { Mask = 1 };
        a.Index[0] = 5;
        var b = a;

        Assert.True(a.Same(in b));
        b.Index[0] = 6;
        Assert.False(a.Same(in b));
        b = a;
        b.Mask = 0;
        Assert.False(a.Same(in b));
    }
}

/// <summary>
/// Serialises the tests that register a look extras source (a process-wide registry the characters' shaders and every look read).
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class LookExtrasRegistryCollection
{
    /// <summary>
    /// Collection name shared by the tests that register look extras.
    /// </summary>
    public const string Name = "LookExtrasRegistry";
}

/// <summary>
/// The characters' colour program with an extras source registered: the tints' and images' code is in it and compiles, with and without the texture
/// feedback, and translates to Metal as the Metal backend translates its native programs.
/// </summary>
[Collection(LookExtrasRegistryCollection.Name)]
public sealed class LookDecalShaderTests
{
    /// <summary>
    /// Compiler with the caches off.
    /// </summary>
    static readonly GlslProgramCompiler Compiler = new(new ShaderCompileOptions { UseDiskCache = false, UseMemoryCache = false });

    /// <summary>
    /// The Metal backend's compiler options (<see cref="MetalShaders.Compiler"/>).
    /// </summary>
    static readonly GlslProgramCompiler MetalCompiler = new(new ShaderCompileOptions
    {
        FragmentBindingBase = MetalShaderLayout.LegacyFragmentBase,
        UseDiskCache = false,
        UseMemoryCache = false,
        HalfPrecision = RelaxedToHalf.Available,
    });

    [Fact]
    public void The_colour_program_compiles_with_the_decals()
    {
        ModLooks.Clear();
        try
        {
            ModLooks.AddExtras("test.decals", _ => null);
            string glsl = CharacterShaders.Fragment();

            Assert.Contains("lookTints(", glsl);
            Assert.Contains("lookDecalFeedback", glsl);
            Assert.NotEmpty(Compiler.CompileNative(glsl, true));
            Assert.NotEmpty(Compiler.CompileNative(TextureFeedback.EnableShader(glsl), true));
            Assert.Contains("lookTints", Msl(TextureFeedback.EnableShader(glsl)));
        }
        finally
        {
            ModLooks.Clear();
        }
    }

    /// <summary>
    /// <paramref name="glsl"/> through the Metal backend's native fragment path (bindless rewrite, binding remap, fetch patch, spirv-cross).
    /// </summary>
    static string Msl(string glsl)
    {
        string fs = MetalShaderLayout.RewriteBindless(glsl);
        var f = SpirvPatch.RemapBindings(MetalCompiler.CompileNative(fs, fragment: true), 0, 0, MetalShaderLayout.SetStride);
        f = SpirvPatch.BindlessFetchImages(f, NativeShaders.BindlessSet, MetalShaderLayout.TableTotal);
        return MslTranslator.Translate(f, "fragment_main", ExecutionModel.Fragment, argumentBufferSet: NativeShaders.BindlessSet);
    }

    [Fact]
    public void Without_a_source_the_program_has_no_decal_code()
    {
        ModLooks.Clear();

        string glsl = CharacterShaders.Fragment();

        Assert.DoesNotContain("lookTints(", glsl);
        Assert.DoesNotContain("lookDecalFeedback", glsl);
    }
}
