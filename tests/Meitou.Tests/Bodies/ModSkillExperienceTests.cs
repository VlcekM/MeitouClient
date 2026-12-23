using Meitou.Data.Gameplay.Bodies;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;

namespace Meitou.Tests.Bodies;

/// <summary>
/// A code mod's skill's gains pass the experience filters as a core stat's do (docs/modding.md "Experience"): the gain names the skill's
/// <see cref="ModSkill.Stat"/>, its level and source, and the skill trains by the filtered amount.
/// </summary>
[Collection(ModSkillRegistryCollection.Name)]
public sealed class ModSkillExperienceTests : IDisposable
{
    readonly ModSkill _skill = new("test.handling", "Handling", SkillColumn.Combat) { Start = 10 };

    public ModSkillExperienceTests() => ModSkills.Add(_skill);

    public void Dispose() => ModSkills.Clear();

    [Fact]
    public void ModSkill_Gain_asks_the_filters_as_Other_and_trains_by_their_answer()
    {
        var (stats, seen) = Character(2);

        float doubled = _skill.Gain(stats, 1);

        var gain = Assert.Single(seen);
        Assert.Equal(_skill.Stat, gain.Skill);
        Assert.Equal(ExperienceSource.Other, gain.Source);
        Assert.Equal(10, gain.Level);
        var (plain, _) = Character(1);
        Assert.True(doubled - 10 > (_skill.Gain(plain, 1) - 10) * 1.9f);
    }

    [Fact]
    public void A_gain_by_the_skills_number_carries_its_source_and_a_filter_can_cancel_it()
    {
        var (stats, seen) = Character(0);

        stats.Gain(_skill.Stat, 1, CharacterStats.XpCap, ExperienceSource.Work);

        Assert.Equal(ExperienceSource.Work, Assert.Single(seen).Source);
        Assert.Equal(10, _skill.Level(stats));
    }

    /// <summary>
    /// A character in a world with a filter that records each gain and multiplies its amount by <paramref name="factor"/>.
    /// </summary>
    static (CharacterStats Stats, List<ExperienceGain> Seen) Character(float factor)
    {
        var world = new Meitou.Simulation.World(new WorldSettings(), new OpenGroundWalkability((_, _) => 0));
        var seen = new List<ExperienceGain>();
        world.AddSystem(new Scaler(seen, factor));
        var stats = new CharacterStats();
        world.Characters.Spawn(new CharacterHot { Health = 100 }, new CharacterCold { Name = "Kite", Stats = stats }, 0);
        world.RunTicks(1);
        return (stats, seen);
    }

    /// <summary>
    /// Records each gain and multiplies its amount.
    /// </summary>
    sealed class Scaler(List<ExperienceGain> seen, float factor) : IExperienceFilter
    {
        public float Gain(Meitou.Simulation.World world, in ExperienceGain gain)
        {
            seen.Add(gain);
            return gain.Amount * factor;
        }
    }
}

/// <summary>
/// Runs the classes that register a code mod's skill alone: <see cref="ModSkills"/> is one registry for the process, and every other test's
/// characters publish their levels in it, so a skill added meanwhile makes a server's snapshot and its replica differ.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ModSkillRegistryCollection
{
    /// <summary>
    /// Collection name shared by the classes that change <see cref="ModSkills"/>.
    /// </summary>
    public const string Name = "ModSkillRegistry";
}
