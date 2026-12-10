using System.Numerics;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Tests.Simulation;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Modding;

/// <summary>
/// Status effects' tags and HUD priority (docs/modding-status-effects.md): tags are checked at registration and kept, and the HUD's list puts the
/// highest priority first, registration order breaking ties.
/// </summary>
public class StatusEffectTagsTests
{
    #region Fixtures

    /// <summary>
    /// A world with no systems and one character with stats.
    /// </summary>
    static (SimWorld World, CharacterId Character) Bare()
    {
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        var world = new SimWorld(new WorldSettings { Seed = 3, Threads = 1, PublishSnapshots = false }, walk, []);
        var cold = new CharacterCold { Name = "Drinker", Stats = new CharacterStats() };
        var who = world.Characters.Spawn(new CharacterHot { Position = new Vector3(1000, 150, 1000) }, cold, world.Tick);
        return (world, who);
    }

    /// <summary>
    /// <paramref name="effect"/> registered once for the whole test run (the registry is shared), or the copy registered before.
    /// </summary>
    static StatusEffect Register(StatusEffect effect)
    {
        if (StatusEffects.Find(effect.Id) is { } known) return known;

        StatusEffects.Add(effect);
        return effect;
    }

    #endregion

    #region Tags

    /// <summary>
    /// Bad tags are refused at registration: upper case, blank, too long, a space, a repeat, or a default array. Catches a tag vocabulary that
    /// splits on case ("Derived" and "derived" naming two kinds) or a null list reaching the registry.
    /// </summary>
    [Theory]
    [InlineData("Derived")]
    [InlineData("")]
    [InlineData("a tag")]
    [InlineData("abcdefghijklmnopqrstuvwxyz0123456")]
    public void A_bad_tag_is_refused(string tag)
    {
        var effect = new StatusEffect("test.tags.bad", "Bad tag") { Tags = [tag] };

        Assert.Contains("tag", StatusEffects.Refusal(effect, []));
    }

    /// <summary>
    /// A tag given twice, and a default (null) tag array, are refused; good tags pass.
    /// </summary>
    [Fact]
    public void A_repeated_or_missing_tag_list_is_refused_and_good_tags_pass()
    {
        var twice = new StatusEffect("test.tags.twice", "Twice") { Tags = ["derived", "derived"] };
        var missing = new StatusEffect("test.tags.missing", "Missing") { Tags = default };
        var good = new StatusEffect("test.tags.good", "Good") { Tags = ["derived", "intoxicant", "no-cure", "a_b.c-9"] };

        Assert.Contains("twice", StatusEffects.Refusal(twice, []));
        Assert.Contains("null list", StatusEffects.Refusal(missing, []));
        Assert.Null(StatusEffects.Refusal(good, []));
    }

    /// <summary>
    /// A registered effect keeps its tags, so another mod finds it by tag among every registered effect without knowing its id. Catches tags
    /// dropped on the way into the registry.
    /// </summary>
    [Fact]
    public void Another_mod_finds_an_effect_by_its_tag()
    {
        var withdrawal = Register(new StatusEffect("test.tags.withdrawal", "Withdrawal") { Tone = StatusEffectTone.Bad, Tags = ["derived"] });
        var poison = Register(new StatusEffect("test.tags.poison", "Poison") { Tone = StatusEffectTone.Bad, Tags = ["poison"] });

        var derived = StatusEffects.All.Where(e => e.Tags.Contains("derived")).ToList();

        Assert.Contains(withdrawal, derived);
        Assert.DoesNotContain(poison, derived);
        Assert.Equal(["derived"], StatusEffects.Find("test.tags.withdrawal")!.Tags);
    }

    #endregion

    #region Priority

    /// <summary>
    /// The HUD's list puts the highest priority first and keeps registration order between equal priorities, so the State line names the effect
    /// its mod marked most important, not the first mod loaded. Catches a sort that ignores priority or reorders equal ones.
    /// </summary>
    [Fact]
    public void The_hud_names_the_highest_priority_effect_first()
    {
        var early = Register(new StatusEffect("test.prio.early", "Early"));
        var urgent = Register(new StatusEffect("test.prio.urgent", "Urgent") { Priority = 5 });
        var late = Register(new StatusEffect("test.prio.late", "Late"));
        var (w, who) = Bare();
        using var world = w;

        Assert.True(late.Apply(w, who, 4));
        Assert.True(early.Apply(w, who, 4));
        Assert.True(urgent.Apply(w, who, 4));

        var shown = StatusEffects.Shown(w.Characters.Cold(who.Slot)!.Stats!, w.TickSeconds).Select(v => v.Effect.Id).ToList();

        Assert.Equal(["test.prio.urgent", "test.prio.early", "test.prio.late"], shown);
    }

    #endregion
}
