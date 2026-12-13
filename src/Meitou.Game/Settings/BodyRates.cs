using Meitou.Game.Host;
using Meitou.Simulation.Bodies;

namespace Meitou.Game.Settings;

/// <summary>
/// The Advanced settings that the world's body options carry: the XP rates, the healing rate and the faction and squad limits.
/// </summary>
static class BodyRates
{
    /// <summary>
    /// Copies <paramref name="config"/>'s XP rates, healing rate and limits into <paramref name="options"/>; returns <paramref name="options"/>.
    /// </summary>
    internal static BodyOptions Apply(UserConfig config, BodyOptions options)
    {
        options.SquadXp = config.SquadXp;
        options.SquadSkillXp = SkillXp.Rates(config.SquadSkillXp);
        options.OthersXp = config.OthersXp;
        options.HealingRate = config.HealingRate;

        options.MaxFactionSize = config.MaxFactionSize;
        options.MaxSquadSize = config.MaxSquadSize;
        options.MaxSquads = config.MaxSquads;

        return options;
    }
}
