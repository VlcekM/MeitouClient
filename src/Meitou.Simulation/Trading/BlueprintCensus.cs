using Meitou.Data.Fcs;
using Meitou.Data.Save;
using Meitou.Simulation.Items;

namespace Meitou.Simulation.Trading;

/// <summary>
/// Counts the blueprints of one research everywhere the world holds items (<see cref="ItemCensus"/>; docs/game/loot-recovery.md "Counting copies").
/// A blueprint is an item of type <see cref="FcsRecordType.Blueprint"/> whose manufacturer is the research.
/// </summary>
static class BlueprintCensus
{
    /// <summary>
    /// The units of blueprints of <paramref name="research"/> anywhere in <paramref name="world"/>.
    /// </summary>
    public static int Count(World world, string research)
    {
        int units = 0;
        ItemCensus.Walk(world, item => units += Of(item, research), saved => units += OfRecord(saved, research));

        return units;
    }

    /// <summary>
    /// The units of one item when it is a blueprint of <paramref name="research"/>.
    /// </summary>
    static int Of(ItemInstance item, string research) => Teaches(item, research) ? item.Quantity : 0;

    /// <summary>
    /// Whether <paramref name="item"/> is a blueprint of <paramref name="research"/>.
    /// </summary>
    public static bool Teaches(ItemInstance item, string research) =>
        item.Type == FcsRecordType.Blueprint && string.Equals(item.CompanyId, research, StringComparison.Ordinal);

    /// <summary>
    /// The units of one save record item: a blueprint is saved with the research as its company and material.
    /// </summary>
    static int OfRecord(SaveItem item, string research) => item.CompanyId == research && item.MaterialId == research ? item.Quantity : 0;
}
