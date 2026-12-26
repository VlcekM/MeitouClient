using Meitou.Simulation.Player;

namespace Meitou.Simulation.Population;

/// <summary>
/// The Clans force multiplier shared by campaign recruitment and the Plots tab. A raid drafts whole squads against this target.
/// </summary>
internal static class RaidStrength
{
    /// <summary>
    /// Each extra outpost or tier adds this fraction of the server's base raid size.
    /// </summary>
    internal const float Step = 0.5f;

    /// <summary>
    /// The first outpost costs nothing extra. Five or more request triple strength.
    /// </summary>
    internal const int OutpostLimit = 5;

    /// <summary>
    /// The active rule, including an explicit Off. Other modes have no Clans raid rule.
    /// </summary>
    internal static RaidScaling? Rule(World world) =>
        world.Players.Mode == PlayerMode.FreeClans ? world.Settings.Server?.RaidScaling : null;

    /// <summary>
    /// Scale the normal recruitment target by the clan's holdings or by the target's tier.
    /// </summary>
    internal static float Multiplier(RaidScaling rule, int outposts, int tier)
    {
        int steps = rule switch
        {
            RaidScaling.Outposts => Math.Clamp(outposts, 1, OutpostLimit) - 1,
            RaidScaling.Tier => tier,
            _ => 0,
        };

        return 1 + Step * steps;
    }
}
