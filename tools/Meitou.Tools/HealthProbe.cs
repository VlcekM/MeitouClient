using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Combat;

/// <summary>
/// The <c>health</c> mode of <c>meitou-tools probe</c>: every health change of the player's characters (or those named like a filter) over a
/// run, with what made it (<see cref="HealthChangeKind"/>) and, for a hit, who struck it, and each round a summary per character: the changes by
/// kind and value, its task, hunger, blood and bleeding, and any part whose max HP moved. For "my characters lose a little health with nobody
/// attacking them". The world's weather and the renderer's effect zones are not in a probe (<see cref="World.Weather"/> is null), so weather
/// damage does not show.
/// </summary>
sealed class HealthProbe : IHealthChangeObserver, ICombatHitObserver
{
    /// <summary>
    /// The probe <see cref="ProbeWorld.Load"/> registers with the world it makes (systems are added before the first tick); set before loading.
    /// </summary>
    public static HealthProbe? Pending;

    /// <summary>
    /// Only characters whose name contains this; null: the player's faction.
    /// </summary>
    public string? Filter;

    /// <summary>
    /// Whether each gain is printed too, not only each loss.
    /// </summary>
    public bool Gains;

    /// <summary>
    /// Whether changes are recorded yet: off while the probe settles.
    /// </summary>
    bool _recording;

    /// <summary>
    /// The round's sum of the changes per character, kind and value.
    /// </summary>
    readonly Dictionary<(string Who, HealthChangeKind Kind, HealthValue Value), float> _sums = [];

    /// <summary>
    /// Adds a watched character's change to the round's sums and prints it when it is a loss (or with <see cref="Gains"/>).
    /// </summary>
    public void HealthChanged(World world, in HealthChange change)
    {
        if (!_recording || !world.Characters.TryResolveNext(change.Character, out int slot)) return;
        if (world.Characters.Cold(slot) is not { } cold || !Watches(world, cold)) return;

        string who = $"{cold.Name}#{slot}";
        var key = (who, change.Kind, change.Value);
        _sums[key] = _sums.GetValueOrDefault(key) + change.Delta;

        if (!IsLoss(change) && !Gains) return;

        string part = PartName(cold, change.Part);
        Console.WriteLine($"  t{change.Tick} {who} {change.Kind} {change.Value} {part}: {change.Before:F3} -> {change.After:F3} "
            + $"({change.Delta:+0.000;-0.000})");
    }

    /// <summary>
    /// The name of a character's part <paramref name="part"/>; "blood" for a change to no part.
    /// </summary>
    static string PartName(CharacterCold cold, int part)
    {
        if (part < 0 || cold.Medical is not { } med || part >= med.Parts.Count) return "blood";

        return med.Parts[part].Template.Name;
    }

    /// <summary>
    /// Prints who struck a watched character: the attacker, its faction, the hit's source and whether the victim was the one aimed at.
    /// </summary>
    public void HitResolved(World world, in CombatHit hit)
    {
        var table = world.Characters;
        if (!_recording || !table.TryResolveNext(hit.Victim, out int slot)) return;
        if (table.Cold(slot) is not { } victim || !Watches(world, victim)) return;

        string attacker = table.TryResolveNext(hit.Attacker, out int a) && table.Cold(a) is { } cold
            ? $"{cold.Name}#{a} [faction {cold.Faction}]"
            : "nobody";
        Console.WriteLine($"  t{hit.Tick} {victim.Name}#{slot} hit by {attacker} ({hit.Source}, intended={hit.Intended})");
    }

    /// <summary>
    /// Runs <paramref name="rounds"/> rounds of <paramref name="interval"/> ticks, printing each round's summary.
    /// </summary>
    public void Run(ProbeWorld probe, int rounds, int interval)
    {
        var slots = Watched(probe);
        var maxHp = slots.ToDictionary(i => i, i => MaxHps(probe, i));
        _recording = true;

        for (int round = 0; round < rounds; round++)
        {
            probe.Tick(interval);
            Console.WriteLine($"== tick {probe.World.Tick}");
            PrintSums();
            foreach (int i in slots) PrintCharacter(probe, i, maxHp);
            probe.PrintMessages();
        }
    }

    /// <summary>
    /// Whether a change is a loss: flesh or blood down, stun up. The treated pool and the splint going down is healing, not a loss.
    /// </summary>
    static bool IsLoss(in HealthChange change) => change.Value switch
    {
        HealthValue.Stun => change.Delta > 0,
        HealthValue.Bandage or HealthValue.Rig => false,
        _ => change.Delta < 0,
    };

    /// <summary>
    /// Whether the probe watches a character: the filter's name, else the player's faction.
    /// </summary>
    bool Watches(World world, CharacterCold cold) => Filter is null ? cold.Faction == world.Player.Faction : cold.Name.Contains(Filter);

    /// <summary>
    /// Prints and clears the round's sums.
    /// </summary>
    void PrintSums()
    {
        var ordered = _sums
            .OrderBy(k => k.Key.Who)
            .ThenBy(k => k.Key.Kind);
        foreach (var (key, sum) in ordered)
            Console.WriteLine($"  {key.Who} {key.Kind} {key.Value}: {sum:+0.000;-0.000}");

        _sums.Clear();
    }

    /// <summary>
    /// One watched character's line (who, hunger, blood, bleeding, running job, knocked out, worst part), then each part whose max HP moved since the
    /// last round.
    /// </summary>
    static void PrintCharacter(ProbeWorld probe, int i, Dictionary<int, float[]> maxHp)
    {
        if (probe.Characters.Cold(i) is not { Medical: { } med } cold) return;


        Console.WriteLine($"  {probe.Who(i)} hunger={med.Hunger:F3} blood={med.Blood:F2} bleeding={med.Bleeding:F3} running={cold.Running?.Row}"
            + $" ko={med.Unconscious} worst={med.WorstPart:F2}");

        var now = MaxHps(probe, i);
        var before = maxHp[i];
        for (int p = 0; p < now.Length && p < before.Length; p++)
        {
            if (now[p] == before[p]) continue;
            Console.WriteLine($"    max hp {med.Parts[p].Template.Name}: {before[p]:F3} -> {now[p]:F3} wear={med.Parts[p].Wear:F3}");
        }

        maxHp[i] = now;
    }

    /// <summary>
    /// The slots of the living characters the probe watches.
    /// </summary>
    List<int> Watched(ProbeWorld probe)
    {
        var table = probe.Characters;
        var watched = Enumerable
            .Range(0, table.HighWater)
            .Where(i => table.Next[i].Alive && table.Cold(i) is { } c && Watches(probe.World, c));

        return [.. watched];
    }

    /// <summary>
    /// Each part's max HP of the character in slot <paramref name="i"/>.
    /// </summary>
    static float[] MaxHps(ProbeWorld probe, int i) => probe.Characters.Cold(i)?.Medical?.Parts.Select(p => p.MaxHp).ToArray() ?? [];
}
