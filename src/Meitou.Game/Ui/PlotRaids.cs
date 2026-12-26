using System.Globalization;
using Meitou.Simulation;
using Meitou.Simulation.Population;

namespace Meitou.Game.Ui;

/// <summary>
/// Raid strength for the complete list of clan outposts, before search or filtering, in both Plots interfaces.
/// </summary>
internal readonly record struct PlotRaids(RaidScaling Rule, int Count, int LowestTier, int HighestTier)
{
    /// <summary>
    /// The label for the clan summary and the selected outpost.
    /// </summary>
    internal static string Label => Loc.Tr("Raid strength");

    /// <summary>
    /// How the server scales the base force. Also shown before the clan builds its first outpost.
    /// </summary>
    internal string Hint => Rule switch
    {
        RaidScaling.Outposts => Loc.Tr("Each extra outpost adds {1}% to raid strength, up to {2}.", RaidStrength.Step * 100, Maximum),
        RaidScaling.Tier => Loc.Tr("Each tier adds {1}% to raids on that outpost.", RaidStrength.Step * 100),
        _ => Loc.Tr("Raids use the server's base strength."),
    };

    /// <summary>
    /// The largest multiplier based on outpost count.
    /// </summary>
    static string Maximum => Format(RaidStrength.Multiplier(RaidScaling.Outposts, RaidStrength.OutpostLimit, 0));

    /// <summary>
    /// All current outposts share one multiplier unless their tiers give different results.
    /// </summary>
    internal string Range
    {
        get
        {
            if (Count == 0) return "-";

            float low = RaidStrength.Multiplier(Rule, Count, LowestTier);
            float high = RaidStrength.Multiplier(Rule, Count, HighestTier);

            return low == high ? Format(low) : Loc.Tr("{1}-{2}", Format(low), Format(high));
        }
    }

    /// <summary>
    /// The current multiplier for an outpost of the given tier.
    /// </summary>
    internal string AtTier(int tier) => Format(RaidStrength.Multiplier(Rule, Count, tier));

    /// <summary>
    /// A compact multiple of the server's normal raid size.
    /// </summary>
    static string Format(float value) => Loc.Tr("{1}x", value.ToString("0.#", CultureInfo.InvariantCulture));
}
