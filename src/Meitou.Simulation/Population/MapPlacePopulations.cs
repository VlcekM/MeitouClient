using System.Diagnostics.CodeAnalysis;

namespace Meitou.Simulation.Population;

/// <summary>
/// Which kind of world map place a <see cref="MapPlacePopulation"/> describes.
/// </summary>
public enum MapPlaceKind : byte
{
    /// <summary>
    /// A placed town in <see cref="PopulationData.Sites"/> (<see cref="MapPlacePopulation.Id"/> is its site index).
    /// </summary>
    Town,

    /// <summary>
    /// A wild nest or camp (<see cref="MapPlacePopulation.Id"/> is its wild site index).
    /// </summary>
    Camp,

    /// <summary>
    /// A player-built outpost (<see cref="MapPlacePopulation.Id"/> is its outpost number).
    /// </summary>
    Outpost,
}

/// <summary>
/// The population and occupation figures a map place's tooltip shows (docs/game/ui-screens.md "Map", Tooltip; <c>FUN_140922e60</c>,
/// <c>FUN_1408f9c50</c>).
/// </summary>
/// <param name="Kind">Whether this entry is a placed town, a wild camp/nest or a player outpost.</param>
/// <param name="Id">The placed town site index, wild site index or player outpost number.</param>
/// <param name="Started">Whether the resident pool has been populated (<c>started</c>; false shows <c>???</c>).</param>
/// <param name="Dead">Whether the town or nest has been wiped out (<c>ded</c>; shows <c>DEAD</c> on the max and resident rows).</param>
/// <param name="ResidentsCurrent">Pool 1's current max (<c>pop</c>), rounded to two decimals.</param>
/// <param name="ResidentsDesired">Pool 1's desired max (<c>popd</c>).</param>
/// <param name="ActualResidents">Living or kept members of every platoon in pool 1 (<c>FUN_1408f6a40</c>).</param>
/// <param name="RoamingCurrent">Pool 2's current max truncated to an integer (<c>(int)pop2</c>).</param>
/// <param name="RoamingDesired">Pool 2's desired max (<c>popd2</c>).</param>
/// <param name="RoamingPopulation">Living or kept members of every platoon in pool 2.</param>
/// <param name="RoamingSquads">Number of platoons in pool 2.</param>
/// <param name="ResidentFactions">Distinct resident faction indices (<c>Town + 0xe8</c>), in ascending index order.</param>
/// <param name="HostileOccupiers">Names of squads occupying the town (<c>Town + 0x118</c>).</param>
public sealed record MapPlacePopulation(
    MapPlaceKind Kind,
    int Id,
    bool Started,
    bool Dead,
    float ResidentsCurrent,
    int ResidentsDesired,
    int ActualResidents,
    int RoamingCurrent,
    int RoamingDesired,
    int RoamingPopulation,
    int RoamingSquads,
    IReadOnlyList<int> ResidentFactions,
    IReadOnlyList<string> HostileOccupiers)
{
    /// <summary>
    /// Structural equality including the faction and occupier lists, so unchanged entries keep their previous reference across publishes.
    /// </summary>
    public bool Equals(MapPlacePopulation? other) =>
        other is not null
        && Kind == other.Kind
        && Id == other.Id
        && Started == other.Started
        && Dead == other.Dead
        && ResidentsCurrent.Equals(other.ResidentsCurrent)
        && ResidentsDesired == other.ResidentsDesired
        && ActualResidents == other.ActualResidents
        && RoamingCurrent == other.RoamingCurrent
        && RoamingDesired == other.RoamingDesired
        && RoamingPopulation == other.RoamingPopulation
        && RoamingSquads == other.RoamingSquads
        && ResidentFactions.SequenceEqual(other.ResidentFactions)
        && HostileOccupiers.SequenceEqual(other.HostileOccupiers);

    /// <summary>
    /// Hash matching <see cref="Equals(MapPlacePopulation?)"/>.
    /// </summary>
    [SuppressMessage("Design", "CA1065", Justification = "Standard record hash override.")]
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Kind);
        hash.Add(Id);
        hash.Add(Started);
        hash.Add(Dead);
        hash.Add(ResidentsCurrent);
        hash.Add(ResidentsDesired);
        hash.Add(ActualResidents);
        hash.Add(RoamingCurrent);
        hash.Add(RoamingDesired);
        hash.Add(RoamingPopulation);
        hash.Add(RoamingSquads);
        foreach (int faction in ResidentFactions) hash.Add(faction);
        foreach (string occupier in HostileOccupiers) hash.Add(occupier, StringComparer.Ordinal);
        return hash.ToHashCode();
    }
}

/// <summary>
/// Publishes <see cref="WorldSnapshot.MapPlacePopulations"/> once a second (as <see cref="MapSquads"/> does), keeping previous element references
/// and the list reference itself whenever nothing changed so replication skips unchanged data.
/// </summary>
public sealed class MapPlacePopulations
{
    #region State

    /// <summary>
    /// The list as last published.
    /// </summary>
    IReadOnlyList<MapPlacePopulation> _shown = [];

    /// <summary>
    /// Previous entries by key, for reusing unchanged references.
    /// </summary>
    readonly Dictionary<(MapPlaceKind Kind, int Id), MapPlacePopulation> _previous = [];

    /// <summary>
    /// Scratch buffer filled by the population system on each refresh.
    /// </summary>
    readonly List<MapPlacePopulation> _scratch = [];

    /// <summary>
    /// The tick <see cref="_shown"/> is refreshed at next.
    /// </summary>
    long _due;

    #endregion

    #region Publishing

    /// <summary>
    /// The map place populations, refreshed at the start and once every second of simulation ticks thereafter.
    /// </summary>
    public IReadOnlyList<MapPlacePopulation> Published(World world)
    {
        if (world.Tick < _due) return _shown;

        float interval = world.Settings.Server is not null ? 3f : 1f;
        _due = world.Tick + Math.Max(1, (long)(interval / world.TickSeconds));
        var population = world.SystemOf<PopulationSystem>();
        if (population is null)
        {
            if (_shown.Count == 0) return _shown;

            _previous.Clear();
            return _shown = [];
        }

        _scratch.Clear();
        population.CollectMapPopulations(world, _scratch);
        return Commit();
    }

    /// <summary>
    /// Replaces each unchanged scratch entry with its previous instance and returns <see cref="_shown"/> unchanged when the whole list matches.
    /// </summary>
    IReadOnlyList<MapPlacePopulation> Commit()
    {
        bool changed = _scratch.Count != _shown.Count;
        for (int i = 0; i < _scratch.Count; i++)
        {
            var entry = _scratch[i];
            if (_previous.TryGetValue((entry.Kind, entry.Id), out var old) && old.Equals(entry))
                entry = _scratch[i] = old;

            if (!changed && !ReferenceEquals(entry, _shown[i])) changed = true;
        }

        if (!changed) return _shown;

        _previous.Clear();
        var next = _scratch.Count == 0 ? Array.Empty<MapPlacePopulation>() : _scratch.ToArray();
        foreach (var entry in next) _previous[(entry.Kind, entry.Id)] = entry;
        return _shown = next;
    }

    #endregion
}
