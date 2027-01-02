namespace Meitou.Simulation.Production;

/// <summary>
/// One power frame's disjoint machine list and scratch space. The tick thread gathers the level draws and publishes the totals.
/// A worker can then share power within its own town without writing the other towns' dictionaries.
/// </summary>
sealed class PowerGrid(int town)
{
    /// <summary>
    /// The town's key, negative for a level town.
    /// </summary>
    internal readonly int Town = town;

    /// <summary>
    /// All participating machines in registry order.
    /// </summary>
    internal readonly List<Machine> Machines = [];

    /// <summary>
    /// The subset that must integrate the last grant even when this town does not share power this tick.
    /// </summary>
    internal readonly List<Machine> Batteries = [];

    /// <summary>
    /// Rates and stored energy in battery membership order.
    /// </summary>
    internal readonly BatteryBank Bank = new();

    /// <summary>
    /// Draws of level buildings without a machine in their original order.
    /// </summary>
    internal readonly List<PseudoDraw> Draws = [];

    /// <summary>
    /// A copy of the draws sorted by demand for sharing.
    /// </summary>
    internal readonly List<PseudoDraw> SortedDraws = [];

    /// <summary>
    /// The machines demanding power.
    /// </summary>
    internal readonly List<Machine> Consumers = [];

    /// <summary>
    /// The merged demand order of consumers and level draws.
    /// </summary>
    internal readonly List<IPowerDraw> Order = [];

    /// <summary>
    /// Power supplied by the level generators this frame.
    /// </summary>
    internal float Generation;

    /// <summary>
    /// Whether this frame starts and then ends in battery mode.
    /// </summary>
    internal bool BatteryMode;

    /// <summary>
    /// What this frame's generators and batteries can supply.
    /// </summary>
    internal (bool Generators, bool Batteries) Supply;

    /// <summary>
    /// Totals after sharing, before integrating the batteries.
    /// </summary>
    internal TownPower Power;

    /// <summary>
    /// Machine inputs and the grants still installed from the previous frame, in membership order.
    /// </summary>
    internal readonly GridGrants Grants = new();

    /// <summary>
    /// Indexes batteries once per membership change, in the same order as filtering the full list.
    /// </summary>
    internal void Add(Machine machine)
    {
        Machines.Add(machine);
        if (!machine.Data.IsBattery) return;

        Batteries.Add(machine);
        machine.Bank = Bank;
        Bank.Invalidate();
    }

    /// <summary>
    /// Drops the old membership before rebuilding the grids.
    /// </summary>
    internal void Clear()
    {
        Grants.Invalidate();
        Machines.Clear();
        foreach (var battery in Batteries) battery.Bank = null;
        Batteries.Clear();
        Bank.Invalidate();
        Consumers.Clear();
        Order.Clear();
        Draws.Clear();
        SortedDraws.Clear();
    }
}
