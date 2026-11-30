using Meitou.Data;
using Meitou.Localisation;

namespace Meitou.Simulation.Production;

/// <summary>
/// The floating bar over a player character working a machine (Meitou addition, docs/game/ui-screens.md "Production window bars": the game draws
/// none, since <c>Task_OperateMachine</c> is not a <c>ProgressBarTask</c>): what the work makes and how far the current one is, the same fill as
/// the machine's window shows. A crafting bench shows its first craft, a research bench the research being worked, a farm the plant being
/// harvested, any other machine with an output the item it makes; a machine with none of these (a training dummy has its own bar) shows none.
/// </summary>
static class MachineWorkBar
{
    /// <summary>
    /// The bar of <paramref name="m"/>'s work, captioned as the mods' text sources show the names; null when it makes nothing to show.
    /// </summary>
    internal static TaskBar? Of(World world, ProductionSystem production, Machine m)
    {
        if (m.Data.IsTraining) return null;
        if (m.Craft is { } craft) return CraftBar(craft, production.Items.Db);
        if (m.Data.IsResearch) return production.CurrentResearch(world) is { } r ? Bar(r.Name, r.Progress) : null;
        if (m.Output is not { } output) return null;

        string name = ItemName(production, output.Recipe.Item);
        return Bar(name, m.Farm is { } farm ? farm.HarvestProgress : output.Progress);
    }

    /// <summary>
    /// A crafting bench's first queued craft; null with an empty queue.
    /// </summary>
    static TaskBar? CraftBar(CraftState craft, GameDatabase db) =>
        craft.Queue is [var job, ..] ? Bar(job.Recipe.ShownName(db), job.Progress) : null;

    /// <summary>
    /// The name of item record <paramref name="record"/> as the mods' text sources show it (the record id when it is not an item).
    /// </summary>
    static string ItemName(ProductionSystem production, string record) =>
        production.Items.Info(record) is { } info ? ShownText.Record(record, info.Name) : record;

    /// <summary>
    /// A bar captioned <paramref name="text"/> filled by <paramref name="progress"/>, clamped to 0..1 (not a finite number: empty).
    /// </summary>
    static TaskBar Bar(string text, float progress) => new(text, float.IsFinite(progress) ? Math.Clamp(progress, 0, 1) : 0);
}
