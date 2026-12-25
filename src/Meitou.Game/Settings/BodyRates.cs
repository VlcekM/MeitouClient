using Meitou.Game.Host;
using Meitou.Simulation.Bodies;

namespace Meitou.Game.Settings;

/// <summary>
/// The Advanced settings that the world's body options carry: the XP rates, the healing rates and the faction and squad limits.
/// </summary>
static class BodyRates
{
    /// <summary>
    /// Copies <paramref name="config"/>'s XP rates, healing rate and (when <paramref name="includeLimits"/> is set) singleplayer bed healing rates
    /// and faction and squad limits into <paramref name="options"/>; returns <paramref name="options"/>.
    /// </summary>
    internal static BodyOptions Apply(UserConfig config, BodyOptions options, bool includeLimits = true)
    {
        options.SquadXp = config.SquadXp;
        options.SquadSkillXp = SkillXp.Rates(config.SquadSkillXp);
        options.OthersXp = config.OthersXp;
        options.HealingRate = config.HealingRate;

        if (includeLimits)
        {
            options.BedHealRate = config.BedHealRate;
            options.BedrollHealRate = config.BedrollHealRate;
            options.MaxFactionSize = config.MaxFactionSize;
            options.MaxSquadSize = config.MaxSquadSize;
            options.MaxSquads = config.MaxSquads;
        }
        else
        {
            options.BedHealRate = options.BedrollHealRate = 1;
            options.MaxFactionSize = options.MaxSquadSize = options.MaxSquads = null;
        }

        return options;
    }
}
