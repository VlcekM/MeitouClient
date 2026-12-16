using System.Numerics;

namespace Meitou.Simulation.Population;

/// <summary>
/// One race candidate and its positive relative weight for <see cref="SpawnOptions.RaceOverrides"/>.
/// </summary>
public readonly record struct RaceWeight(string RaceId, int Weight = 100);

/// <summary>
/// General spawn customization options shared across <see cref="PopulationSystem.SpawnIntoPlayerSquad(World, int, string, Vector2, SpawnOptions)"/>,
/// <see cref="PopulationSystem.SpawnPlatoon(World, int, string, int, Vector2, float, float, SpawnOptions)"/>, and <see cref="ISpawnCustomizer"/>
/// (engine API, not in the original).
/// </summary>
/// <param name="Age">An ANIMAL_CHARACTER's age (1 the adult; a CHARACTER ignores it).</param>
/// <param name="IgnoreCaps">Bypass <c>max squad size</c> and <c>max faction size</c> on player-squad spawns.</param>
public sealed record SpawnOptions(float Age = 1, bool IgnoreCaps = false)
{
    /// <summary>
    /// Shared default instance (no overrides, age 1, caps enforced); avoids allocation on default paths.
    /// </summary>
    public static SpawnOptions Default { get; } = new();

    /// <summary>
    /// Starting purse (cats) for a spawned platoon (ignored by single-character player spawns). Negative values are clamped to 0.
    /// </summary>
    public long Money { get; init; }

    /// <summary>
    /// Maximum members for a spawned platoon (0 or less: no cap; ignored by single-character player spawns).
    /// </summary>
    public int MaxMembers { get; init; }

    /// <summary>
    /// Optional gender override for generated human members: true for female, false for male, null for the record's normal roll. Single-gender
    /// races ignore true, matching <see cref="Meitou.Data.Characters.CharacterGenerator"/>.
    /// </summary>
    public bool? Female { get; init; }

    /// <summary>
    /// Optional set of allowed RACE string ids: narrows the candidate race pools (race overrides, squad template race override, CHARACTER races, or
    /// faction races) to races present in this set while preserving their relative weights. Falls back to the normal unfiltered race roll when no
    /// candidate matches (for example animals or fixed-race uniques) so spawning never fails. Ignored when null or empty.
    /// </summary>
    public IReadOnlySet<string>? AllowedRaces { get; init; }

    /// <summary>
    /// Optional explicit weighted race list that overrides the squad template's <c>race override</c> and the CHARACTER's race list when it has at
    /// least one positive-weight entry. Entries with non-positive weight or unknown race ids are skipped; when combined with
    /// <see cref="AllowedRaces"/>, the list is narrowed by <see cref="AllowedRaces"/>; falls back to normal race selection if none remain.
    /// </summary>
    public IReadOnlyList<RaceWeight>? RaceOverrides { get; init; }

    /// <summary>
    /// Canonical sorted array of <see cref="AllowedRaces"/> populated by <see cref="NormalizeLookOverrides"/> for deterministic hashing and saving.
    /// </summary>
    internal string[]? CanonicalAllowedRaces { get; init; }

    /// <summary>
    /// Whether any character-look override (gender, allowed races, or race overrides) is set.
    /// </summary>
    public bool HasLookOverrides => Female is not null || AllowedRaces is { Count: > 0 } || RaceOverrides is { Count: > 0 };

    /// <summary>
    /// Returns an immutable, deterministically ordered snapshot of only the look overrides (<see cref="Female"/>, <see cref="AllowedRaces"/>,
    /// <see cref="RaceOverrides"/>) safe for background build threads, hashing, and save/load; null when no look override is active.
    /// </summary>
    internal SpawnOptions? NormalizeLookOverrides()
    {
        if (!HasLookOverrides) return null;

        string[]? sortedRaces = null;
        HashSet<string>? allowedSet = null;
        if (AllowedRaces is { Count: > 0 })
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            foreach (var id in AllowedRaces)
            {
                if (!string.IsNullOrEmpty(id)) set.Add(id);
            }
            if (set.Count > 0)
            {
                sortedRaces = [.. set];
                Array.Sort(sortedRaces, StringComparer.Ordinal);
                allowedSet = set;
            }
        }

        RaceWeight[]? overrides = null;
        if (RaceOverrides is { Count: > 0 })
        {
            var valid = new List<RaceWeight>(RaceOverrides.Count);
            foreach (var rw in RaceOverrides)
            {
                if (rw.Weight > 0 && !string.IsNullOrEmpty(rw.RaceId)) valid.Add(rw);
            }
            if (valid.Count > 0) overrides = [.. valid];
        }

        if (Female is null && allowedSet is null && overrides is null) return null;

        return new SpawnOptions
        {
            Female = Female,
            AllowedRaces = allowedSet,
            CanonicalAllowedRaces = sortedRaces,
            RaceOverrides = overrides,
        };
    }

    /// <summary>
    /// Adds this snapshot's look overrides to the world's state hash; callers must invoke only when normalized and non-null.
    /// </summary>
    internal void HashLookOverrides(ref StateHasher h)
    {
        h.Add(0x53704F70); // "SpOp"
        h.Add(Female is null ? 0 : Female.Value ? 2 : 1);

        var races = CanonicalAllowedRaces;
        if (races is { Length: > 0 })
        {
            h.Add(races.Length);
            foreach (var id in races) h.Add(Rng.StableHash(id));
        }
        else
        {
            h.Add(0);
        }

        if (RaceOverrides is { Count: > 0 } overrides)
        {
            h.Add(overrides.Count);
            foreach (var rw in overrides)
            {
                h.Add(Rng.StableHash(rw.RaceId));
                h.Add(rw.Weight);
            }
        }
        else
        {
            h.Add(0);
        }
    }
}
