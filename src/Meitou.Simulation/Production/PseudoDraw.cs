namespace Meitou.Simulation.Production;

/// <summary>
/// A consumer of a town's power frame (docs/game/buildings-production.md "Power"): a player machine or a pseudo consumer.
/// </summary>
interface IPowerDraw
{
    /// <summary>
    /// What it wants this tick.
    /// </summary>
    float Demand { get; }

    /// <summary>
    /// What the frame gave it this tick.
    /// </summary>
    float Granted { get; set; }

    /// <summary>
    /// Whether it takes battery power when the generators leave it short (<c>gets battery</c>, +0x3b4).
    /// </summary>
    bool GetsBattery { get; }
}

/// <summary>
/// A building the simulation has no machine for that draws on a frame a player machine is on: an NPC town's level building or layout object, or a
/// town-less level building. <paramref name="Key"/> is its level key or layout object id.
/// </summary>
sealed record PseudoDraw(string Key, float Demand, bool GetsBattery) : IPowerDraw
{
    /// <summary>
    /// What the frame gave it this tick.
    /// </summary>
    public float Granted { get; set; }
}

/// <summary>
/// Rebuilds one grid's draw list in registration order. Unchanged consumers keep their object, local to this grid across sharing passes.
/// </summary>
ref struct PseudoDrawWriter(List<PseudoDraw> draws)
{
    /// <summary>
    /// The next slot to fill.
    /// </summary>
    int _count;

    /// <summary>
    /// Whether a draw was added or replaced while gathering this frame.
    /// </summary>
    bool _changed;

    /// <summary>
    /// Keeps the draw and its grant when its inputs match. ShareOut overwrites every grant when the frame changes.
    /// </summary>
    internal void Add(string key, float demand, bool battery)
    {
        int index = _count++;
        if (index == draws.Count)
        {
            _changed = true;
            draws.Add(new PseudoDraw(key, demand, battery));
            return;
        }

        var old = draws[index];
        if (old.Key == key && old.Demand == demand && old.GetsBattery == battery) return;

        _changed = true;
        draws[index] = new PseudoDraw(key, demand, battery);
    }

    /// <summary>
    /// Drops vanished consumers and reports any difference from the previous frame.
    /// </summary>
    internal readonly bool Finish()
    {
        if (_count == draws.Count) return _changed;

        draws.RemoveRange(_count, draws.Count - _count);
        return true;
    }
}
