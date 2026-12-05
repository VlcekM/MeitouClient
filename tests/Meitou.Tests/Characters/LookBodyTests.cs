using System.Numerics;
using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;

namespace Meitou.Tests.Characters;

/// <summary>
/// A code mod's body in place of the race's (docs/modding.md "Look extras"): how the mods' answers merge, what is refused, and what the look draws.
/// </summary>
public sealed class LookBodyTests
{
    [Fact]
    public void The_last_mod_naming_a_body_wins_and_one_without_keeps_it()
    {
        var first = new LookExtras { Body = new LookBody("first.mesh") };
        var second = new LookExtras { Body = new LookBody("second.mesh") };
        var none = new LookExtras { PoseWeights = new Dictionary<string, float> { ["smile"] = 1 } };

        var merged = ModLooks.Merge([first, second, none]);

        Assert.Equal("second.mesh", merged.Body?.Mesh);
        Assert.Equal(1, merged.PoseWeights["smile"]);
    }

    [Fact]
    public void Without_a_body_the_race_keeps_its_own()
    {
        var merged = ModLooks.Merge([new LookExtras { Tints = [new LookTint(LookArea.Body, new Vector2(0.5f), 0.1f, Vector3.One)] }]);

        Assert.Null(merged.Body);
        Assert.Single(merged.Tints);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void A_body_without_a_mesh_is_refused(string mesh) =>
        Assert.Equal("a body without a mesh", ModLooks.ExtrasProblem(new LookExtras { Body = new LookBody(mesh) }));

    [Fact]
    public void A_body_with_a_mesh_is_accepted() =>
        Assert.Null(ModLooks.ExtrasProblem(new LookExtras { Body = new LookBody("lean.mesh") { PartMap = "lean_parts.png" } }));

    [Fact]
    public void The_look_draws_the_mods_body_with_its_files_and_no_strong_or_skinny_normals()
    {
        var look = new CharacterAppearance { Race = GameRecord.Synthetic("1-test", FcsRecordType.Race, "Test race") };
        var body = new LookBody("lean.mesh") { Texture = "lean_d.dds", Normal = "lean_n.dds", Mask = "lean_mask.dds", PartMap = "lean_parts.png" };

        look.UseBody(body);

        Assert.Equal("lean.mesh", look.BodyMesh);
        Assert.Equal("lean_d.dds", look.BodyTexture);
        Assert.Equal("lean_n.dds", look.BodyNormal);
        Assert.Equal("lean_mask.dds", look.BodyMask);
        Assert.Equal("lean_parts.png", look.PartMap);
        Assert.Null(look.BodyNormalStrong);
        Assert.Null(look.BodyNormalSkinny);
    }
}
