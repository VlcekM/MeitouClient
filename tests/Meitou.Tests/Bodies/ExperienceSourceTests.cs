using Meitou.Data.Gameplay.Bodies;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;

namespace Meitou.Tests.Bodies;

/// <summary>
/// A mod's gain with a source (<see cref="CharacterStats.Gain(StatsEnumerated, float, float, ExperienceSource)"/>): the experience filters see
/// the source it names; the overload without one is Other.
/// </summary>
public class ExperienceSourceTests
{
    [Theory]
    [InlineData(ExperienceSource.Work)]
    [InlineData(ExperienceSource.Building)]
    public void A_mods_gain_reaches_the_filters_as_the_source_it_names(ExperienceSource source)
    {
        var (stats, seen) = Cook();

        stats.Gain(StatsEnumerated.Cooking, 1, CharacterStats.XpCap, source);

        Assert.Equal([source], seen);
    }

    [Fact]
    public void A_gain_without_a_source_is_Other()
    {
        var (stats, seen) = Cook();

        stats.Gain(StatsEnumerated.Cooking, 1);

        Assert.Equal([ExperienceSource.Other], seen);
    }

    /// <summary>
    /// A character in a world with a filter that records each gain's source and lets it through.
    /// </summary>
    static (CharacterStats Stats, List<ExperienceSource> Seen) Cook()
    {
        var world = new Meitou.Simulation.World(new WorldSettings(), new OpenGroundWalkability((_, _) => 0));
        var seen = new List<ExperienceSource>();
        world.AddSystem(new Recorder(seen));
        var stats = new CharacterStats();
        stats[StatsEnumerated.Cooking] = 10;
        world.Characters.Spawn(new CharacterHot { Health = 100 }, new CharacterCold { Name = "Kite", Stats = stats }, 0);
        world.RunTicks(1);
        return (stats, seen);
    }

    /// <summary>
    /// Records each gain's source and leaves its amount.
    /// </summary>
    sealed class Recorder(List<ExperienceSource> seen) : IExperienceFilter
    {
        public float Gain(Meitou.Simulation.World world, in ExperienceGain gain)
        {
            seen.Add(gain.Source);
            return gain.Amount;
        }
    }
}
