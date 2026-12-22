namespace Meitou.Simulation.Population;

/// <summary>
/// The worn gear players took from an NPC, for the server's NPC redress (<see cref="NpcRedress"/>).
/// </summary>
public sealed class StrippedGear
{
    /// <summary>
    /// The game hour (<see cref="World.GameHours"/>) a player last took from the NPC or gave to it.
    /// </summary>
    public double Since { get; set; }

    /// <summary>
    /// The worn sections players emptied, in ordinal order.
    /// </summary>
    public SortedSet<string> Sections { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Adds the hour and the sections to the world's state hash.
    /// </summary>
    internal void AddTo(ref StateHasher hasher)
    {
        hasher.Add(0x5374726Eu);
        hasher.Add(Since);
        foreach (string section in Sections)
            foreach (char c in section)
                hasher.Add((int)c);
    }
}
