using System.Collections.Concurrent;
using System.Numerics;
using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.World;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Items;
using Meitou.Simulation.Perception;
using Meitou.Simulation.Player;
using Meitou.Simulation.Publishing;
using Meitou.Simulation.Towns;

namespace Meitou.Simulation.Population;

/// <summary>
/// Rolls and builds the characters' looks for the population (<see cref="PopulationData.Appearances"/>); null when the host gives none.
/// </summary>
public interface IAppearanceSource
{
    /// <summary>
    /// The look of a CHARACTER record, rolled from <paramref name="seed"/>; <paramref name="factionId"/> limits hair and beards.
    /// </summary>
    CharacterAppearance? Create(string recordId, string? factionId, int seed);

    /// <summary>
    /// As <see cref="Create(string, string?, int)"/> for a member of the SQUAD_TEMPLATE <paramref name="templateId"/>, whose <c>race override</c>
    /// wins over the CHARACTER's races.
    /// </summary>
    CharacterAppearance? Create(string recordId, string? factionId, int seed, string? templateId) => Create(recordId, factionId, seed);

    /// <summary>
    /// As the 4-argument <c>Create</c>, the race forced to <paramref name="raceId"/> when given (debug: control channel <c>spawn-at --race</c>).
    /// </summary>
    CharacterAppearance? Create(string recordId, string? factionId, int seed, string? templateId, string? raceId) =>
        Create(recordId, factionId, seed, templateId);

    /// <summary>
    /// As the 4-argument <c>Create</c>, with character-roll overrides (<see cref="SpawnOptions.Female"/>, <see cref="SpawnOptions.AllowedRaces"/>,
    /// <see cref="SpawnOptions.RaceOverrides"/>). Null or default options match the 4-argument overload with zero extra allocation.
    /// </summary>
    CharacterAppearance? Create(string recordId, string? factionId, int seed, string? templateId, SpawnOptions? options) =>
        Create(recordId, factionId, seed, templateId);

    /// <summary>
    /// The look of a CHARACTER record drawn from a given loadout (a saved character's appearance and worn items); nothing is rolled. Null: no look.
    /// </summary>
    CharacterAppearance? Create(string recordId, Loadout loadout) => null;

    /// <summary>
    /// As <see cref="Create(string, Loadout)"/> with the head shaven or not as <paramref name="shaved"/> says (the character's own state); null: the
    /// CHARACTER's <c>shaved</c>.
    /// </summary>
    CharacterAppearance? Create(string recordId, Loadout loadout, bool? shaved) => Create(recordId, loadout);

    /// <summary>
    /// As <see cref="Create(string, Loadout, bool?)"/> with the character's <paramref name="headgearHair"/> override.
    /// </summary>
    CharacterAppearance? Create(string recordId, Loadout loadout, bool? shaved, HeadgearHairMode headgearHair) =>
        Create(recordId, loadout, shaved);

    /// <summary>
    /// The look of an ANIMAL_CHARACTER record wearing the CONTAINER <paramref name="backpackId"/> (null: no bag). Null: no look.
    /// </summary>
    CharacterAppearance? CreateAnimal(string recordId, string? backpackId) => null;

    /// <summary>
    /// The look of an ANIMAL_CHARACTER record of RACE <paramref name="raceId"/> (null: the record's default race) wearing the CONTAINER
    /// <paramref name="backpackId"/> (null: no bag). Null: no look.
    /// </summary>
    CharacterAppearance? CreateAnimal(string recordId, string? backpackId, string? raceId) => CreateAnimal(recordId, backpackId);

    /// <summary>
    /// A random name for a <c>named</c> CHARACTER of the sex (<see cref="NamePool"/>); null: none (no lists).
    /// </summary>
    string? RandomName(bool female, ulong roll) => null;

    /// <summary>
    /// A proposed CHARACTER_APPEARANCE made valid for <paramref name="race"/> (<see cref="CharacterDraft.Sanitize"/>, which needs the install's
    /// editor limits). Null: not checked.
    /// </summary>
    FcsRecord? Sanitize(FcsRecord proposed, GameRecord race) => null;
}

/// <summary>
/// <see cref="IAppearanceSource"/> over the game data and the install.
/// </summary>
public sealed class GeneratedAppearances(GameDatabase db, string installRoot) : IAppearanceSource
{
    /// <summary>
    /// Cache key for shared animal appearances: record id, chosen RACE id, and worn backpack id (null: no bag).
    /// </summary>
    readonly record struct AnimalLookKey(string RecordId, string RaceId, string? BackpackId);

    /// <summary>
    /// One look per ANIMAL_CHARACTER, rolled RACE and worn bag: every animal of a record and race wearing the same bag shares it, so the renderer
    /// builds one asset per species variant and bag.
    /// </summary>
    readonly ConcurrentDictionary<AnimalLookKey, CharacterAppearance?> _animals = new();

    /// <summary>
    /// The look of a CHARACTER or ANIMAL_CHARACTER record rolled from <paramref name="seed"/>, with no squad template.
    /// </summary>
    public CharacterAppearance? Create(string recordId, string? factionId, int seed) => Create(recordId, factionId, seed, null);

    /// <summary>
    /// As the 4-argument <c>Create</c>, the race forced to <paramref name="raceId"/> when given (debug: control channel <c>spawn-at --race</c>).
    /// </summary>
    public CharacterAppearance? Create(string recordId, string? factionId, int seed, string? templateId, string? raceId) =>
        raceId is null
            ? Create(recordId, factionId, seed, templateId)
            : Create(recordId, factionId, seed, templateId, [new GameReference(raceId, new ReferenceValues(1, 0, 0))]);

    /// <summary>
    /// The look of a CHARACTER or ANIMAL_CHARACTER record rolled from <paramref name="seed"/> (<paramref name="templateId"/>: the squad template it
    /// is made for; a template's <c>race override</c> applies only to CHARACTERs, matching <c>Faction::chooseARace</c>). Null, with a warning once
    /// per record, when the look cannot be built.
    /// </summary>
    public CharacterAppearance? Create(string recordId, string? factionId, int seed, string? templateId) =>
        Create(recordId, factionId, seed, templateId, explicitRaceOverride: null, female: null, allowedRaces: null);

    /// <summary>
    /// As the 4-argument <c>Create</c>, applying <paramref name="options"/> (<see cref="SpawnOptions.RaceOverrides"/>,
    /// <see cref="SpawnOptions.AllowedRaces"/>, <see cref="SpawnOptions.Female"/>) when any look override is set.
    /// </summary>
    public CharacterAppearance? Create(string recordId, string? factionId, int seed, string? templateId, SpawnOptions? options)
    {
        if (options is null || !options.HasLookOverrides)
            return Create(recordId, factionId, seed, templateId);

        IReadOnlyList<GameReference>? explicitOverride = null;
        if (options.RaceOverrides is { Count: > 0 } explicitRaces)
        {
            List<GameReference>? refs = null;
            foreach (var rw in explicitRaces)
            {
                if (rw.Weight <= 0 || string.IsNullOrEmpty(rw.RaceId)) continue;
                refs ??= new List<GameReference>(explicitRaces.Count);
                refs.Add(new GameReference(rw.RaceId, new ReferenceValues(rw.Weight, 0, 0)));
            }
            explicitOverride = refs;
        }

        return Create(recordId, factionId, seed, templateId, explicitOverride, options.Female, options.AllowedRaces);
    }

    /// <summary>
    /// The look with <paramref name="explicitRaceOverride"/> (RACE references, value 0 the weight) winning over the record's races when given; a
    /// squad template's <c>race override</c> applies only to CHARACTERs (<c>Faction::chooseARace</c> skips it for ANIMAL_CHARACTER).
    /// </summary>
    CharacterAppearance? Create(string recordId, string? factionId, int seed, string? templateId,
        IReadOnlyList<GameReference>? explicitRaceOverride, bool? female = null, IReadOnlySet<string>? allowedRaces = null)
    {
        try
        {
            if (db.Find(recordId) is { Type: FcsRecordType.AnimalCharacter } animal)
            {
                var faction = factionId is not null ? CharacterAppearance.Find(db, factionId, FcsRecordType.Faction) : null;
                var race = CharacterGenerator.ChooseAnimalRace(db, animal, seed, faction, explicitRaceOverride, allowedRaces);
                return AnimalLook(animal, CharacterAppearance.DefaultAnimalBackpack(db, animal), race);
            }

            var raceOverride = explicitRaceOverride ?? db.Find(templateId ?? "")?.GetReferences("race override");
            var options = new CharacterOptions
            {
                Seed = seed,
                Faction = factionId,
                Female = female,
                RaceOverride = raceOverride,
                AllowedRaces = allowedRaces,
                CrossbowLevels = SquadTemplate.CrossbowLevelsOf(db.Find(templateId ?? "")),
            };
            return CharacterAppearance.Build(db, installRoot, recordId, options);
        }
        catch (Exception e) when (e is IOException or FcsFormatException or KeyNotFoundException or InvalidDataException or UnauthorizedAccessException)
        {
            Warn(recordId, e);
            return null;
        }
    }

    /// <summary>
    /// The look of an ANIMAL_CHARACTER wearing the CONTAINER <paramref name="backpackId"/> (null: none) using its default race; null when the record
    /// is no animal or its look cannot be built.
    /// </summary>
    public CharacterAppearance? CreateAnimal(string recordId, string? backpackId) => CreateAnimal(recordId, backpackId, null);

    /// <summary>
    /// The look of an ANIMAL_CHARACTER of RACE <paramref name="raceId"/> (null: the record's default race) wearing the CONTAINER
    /// <paramref name="backpackId"/> (null: none), shared by every animal of that record, race and bag; null when the record is no animal or its
    /// look cannot be built.
    /// </summary>
    public CharacterAppearance? CreateAnimal(string recordId, string? backpackId, string? raceId)
    {
        if (db.Find(recordId) is not { Type: FcsRecordType.AnimalCharacter } animal) return null;

        var race = raceId is not null && db.Find(raceId) is { Type: FcsRecordType.Race } chosen
            ? chosen
            : DefaultAnimalRace(animal);
        if (race is null) return null;

        var backpack = backpackId is null ? null : db.Find(backpackId);
        return AnimalLook(animal, backpack, race);
    }

    /// <summary>
    /// The shared look for <paramref name="animal"/> of <paramref name="race"/> wearing <paramref name="backpack"/> (null: none).
    /// </summary>
    CharacterAppearance? AnimalLook(GameRecord animal, GameRecord? backpack, GameRecord race) =>
        _animals.GetOrAdd(
            new AnimalLookKey(animal.StringId, race.StringId, backpack?.StringId),
            static (_, s) => BuildAnimal(() => CharacterAppearance.BuildAnimal(s.db, s.installRoot, s.animal, s.backpack, s.race)),
            (db, installRoot, animal, backpack, race));

    /// <summary>
    /// The fallback RACE for an ANIMAL_CHARACTER when no rolled or saved race id was given: its default race
    /// (<see cref="CharacterAppearance.AnimalRaceId"/>), else Greenlander; null when neither exists in the database.
    /// </summary>
    GameRecord? DefaultAnimalRace(GameRecord animal) =>
        CharacterAppearance.AnimalRaceId(animal) is { } id && db.Find(id) is { Type: FcsRecordType.Race } found
            ? found
            : db.Find(CharacterGenerator.DefaultRaceId) is { Type: FcsRecordType.Race } fallback
                ? fallback
                : null;

    /// <summary>
    /// An animal's look from <paramref name="build"/>; null when its record names no race.
    /// </summary>
    static CharacterAppearance? BuildAnimal(Func<CharacterAppearance> build)
    {
        try
        {
            return build();
        }
        catch (KeyNotFoundException)
        {
            return null;
        }
    }

    /// <summary>
    /// A record whose look fails is drawn as a marker; say so once per record, not per character.
    /// </summary>
    readonly ConcurrentDictionary<string, byte> _warned = new(StringComparer.Ordinal);

    /// <summary>
    /// Writes the warning for a record whose look failed, once per record.
    /// </summary>
    void Warn(string recordId, Exception e)
    {
        if (_warned.TryAdd(recordId, 0)) Console.Error.WriteLine($"warning   no appearance for {recordId}: {e.Message}");
    }

    /// <summary>
    /// The proposed appearance made valid for the race with the install's editor limits (<see cref="CharacterDraft.Sanitize"/>).
    /// </summary>
    public FcsRecord? Sanitize(FcsRecord proposed, GameRecord race) => CharacterDraft.Sanitize(db, installRoot, proposed, race);

    /// <summary>
    /// The install's name pool, read on first use.
    /// </summary>
    readonly Lazy<NamePool> _names = new(() => NamePool.Load(installRoot));

    /// <summary>
    /// A random name of the pool by <paramref name="roll"/>; null when the pool has none.
    /// </summary>
    public string? RandomName(bool female, ulong roll) => _names.Value.Pick(female, roll);

    /// <summary>
    /// The look of a CHARACTER record dressed in <paramref name="loadout"/> (an animal's: its species' look); null, with a warning, when it cannot
    /// be built.
    /// </summary>
    public CharacterAppearance? Create(string recordId, Loadout loadout) => Create(recordId, loadout, null);

    /// <summary>
    /// The look of a CHARACTER record dressed in <paramref name="loadout"/>, its head shaven or not as <paramref name="shaved"/> says (null: the
    /// record's own <c>shaved</c>); an animal's: its species' look. Null, with a warning, when it cannot be built.
    /// </summary>
    public CharacterAppearance? Create(string recordId, Loadout loadout, bool? shaved) =>
        Create(recordId, loadout, shaved, HeadgearHairMode.Default);

    /// <summary>
    /// The look of a CHARACTER record dressed in <paramref name="loadout"/>, with <paramref name="shaved"/> and <paramref name="headgearHair"/>
    /// applied; an animal's: its species' look. Null, with a warning, when it cannot be built.
    /// </summary>
    public CharacterAppearance? Create(string recordId, Loadout loadout, bool? shaved, HeadgearHairMode headgearHair)
    {
        try
        {
            if (db.Find(recordId) is { Type: FcsRecordType.AnimalCharacter })
                return CreateAnimal(recordId, loadout.Backpack?.Record.StringId, loadout.Race.StringId);

            var options = new CharacterOptions { Loadout = loadout, Shaved = shaved, HeadgearHair = headgearHair };
            return CharacterAppearance.Build(db, installRoot, recordId, options);
        }
        catch (Exception e) when (e is IOException or FcsFormatException or KeyNotFoundException or InvalidDataException or UnauthorizedAccessException)
        {
            Warn(recordId, e);
            return null;
        }
    }
}

/// <summary>
/// A town placed in the world: <see cref="Record"/> is the placement's TOWN.
/// </summary>
public sealed record TownSite(int Index, TownData Record, Vector3 Position, ZoneCoordinate Zone)
{
    /// <summary>
    /// The TOWN the town is now, as the original's <c>Town::getGameData</c> (its replacement, else its own record): <see cref="Replacement"/> with
    /// the placement's id and names (engine choice: the override records' names are editor labels; KenshiExtensionPlugin's <c>town name
    /// override</c> takes the replacement's name) and, when it names no faction, the faction the town had; else <see cref="Record"/>. A code
    /// mod's claim lies over it (<see cref="Claim"/>).
    /// </summary>
    public TownData Town { get; private set; } = Record;

    /// <summary>
    /// The one way to read how far a placed town reaches in the world (<c>Town::getRadius</c>, <b>Verified</b>, <c>FUN_140926eb0</c>); never read
    /// <see cref="Town"/>'s own, which a human faction's town outgrows with its buildings (<see cref="RefitRadius"/>).
    /// </summary>
    public float Radius => RefitRadius > 0 ? RefitRadius : Town.Radius;

    /// <summary>
    /// The radius a human faction's town was refitted to (<see cref="TownTwins.Measure"/>); 0 for any other and until its first refit. Written in
    /// serial phases, saved with its twin.
    /// </summary>
    internal float RefitRadius { get; set; }

    /// <summary>
    /// <see cref="Town"/> without a code mod's claim: the version in place, with its own owner and squads.
    /// </summary>
    internal TownData Version { get; private set; } = Record;

    /// <summary>
    /// The owner and squads a code mod gave the town over its version (<see cref="PopulationSystem.ClaimTown"/>); null: none.
    /// </summary>
    public TownClaim? Claim => Held?.Claim;

    /// <summary>
    /// <see cref="Claim"/> with the mod it belongs to; null: none.
    /// </summary>
    internal HeldTownClaim? Held { get; private set; }

    /// <summary>
    /// <see cref="ClearedCamps"/>; null: none.
    /// </summary>
    SortedSet<string>? _clearedCamps;

    /// <summary>
    /// The homes whose residents' camps the town's owner or the mod claiming it cleared, by building key, and <see cref="TownCamps.Centre"/> for the
    /// one at the town's centre: none is laid there until the town has another owner or its claim ends.
    /// </summary>
    internal IReadOnlyCollection<string> ClearedCamps => _clearedCamps is { } cleared ? cleared : [];

    /// <summary>
    /// Lists or unlists a home among the <see cref="ClearedCamps"/>; false when it already was as asked.
    /// </summary>
    internal bool MarkCamp(string home, bool cleared) =>
        cleared ? (_clearedCamps ??= new SortedSet<string>(StringComparer.Ordinal)).Add(home) : _clearedCamps?.Remove(home) == true;

    /// <summary>
    /// No camp is cleared any more.
    /// </summary>
    internal void ForgetClearedCamps() => _clearedCamps = null;

    /// <summary>
    /// Whether the claim's faction is in the game data (false: a removed mod's, and the version's own owner stands).
    /// </summary>
    bool _claimantKnown;

    /// <summary>
    /// Set a project's absolute radius multiplier from the original record. Reused population data must start the next world at the original size.
    /// </summary>
    internal void SetRadiusMultiplier(float multiplier)
    {
        Version = Version with { TownRadiusMult = multiplier };
        Town = Claimed();
    }

    /// <summary>
    /// The <c>override town</c> that took the town's place (docs/game/factions-squads-towns.md "Town overrides"; saved as <c>replacementTown</c>);
    /// null: none.
    /// </summary>
    public TownData? Replacement { get; private set; }

    /// <summary>
    /// The saved <c>replacementTown</c> of a TOWN the data lacks (a removed mod's): the town stands as its own record, and a save writes this id back
    /// so the version returns with the mod, as a saved faction the data lacks is kept (docs/formats/save.md "Towns"); null: none. Any change of
    /// version forgets it.
    /// </summary>
    public string? UnknownReplacement { get; private set; }

    /// <summary>
    /// Puts <paramref name="replacement"/> in the town's place (null: back to its own record) and keeps it as <see cref="Replacement"/>.
    /// </summary>
    internal void Replace(TownData? replacement)
    {
        string? owner = Town.Faction;
        Version = replacement is null ? Record : TakenOver(replacement);
        Town = Claimed();
        if (Town.Faction != owner) ForgetClearedCamps();
        SwapsTaken = false;
        Replacement = replacement;
        UnknownReplacement = null;
    }

    /// <summary>
    /// Lays a claim over the version in place, or takes it off (null). <paramref name="claimantKnown"/>: whether its faction is in the game data. A
    /// new owner has building swaps of its own to take.
    /// </summary>
    internal void Hold(HeldTownClaim? held, bool claimantKnown)
    {
        string? owner = Town.Faction;
        Held = held;
        _claimantKnown = claimantKnown;
        Town = Claimed();
        if (held is null || Town.Faction != owner) ForgetClearedCamps();
        if (Town.Faction != owner) SwapsTaken = false;
    }

    /// <summary>
    /// The version in place with the claim over it.
    /// </summary>
    TownData Claimed() => Held is null ? Version : Held.Claim.Over(Version, _claimantKnown);

    /// <summary>
    /// Keeps a saved <c>replacementTown</c> the data has no TOWN for (<see cref="UnknownReplacement"/>).
    /// </summary>
    internal void KeepUnknownReplacement(string id) => UnknownReplacement = id;

    /// <summary>
    /// <paramref name="replacement"/> as the town from its own <see cref="Record"/> without changing <see cref="Town"/> (for read-only save
    /// inspection before a load replaces the world).
    /// </summary>
    internal TownData WithReplacement(TownData replacement) => WithReplacement(Record, replacement);

    /// <summary>
    /// <paramref name="replacement"/> as the town whose own record is <paramref name="record"/>: the record's id and names (the replacement's name
    /// when it sets <c>town name override</c>) and, when the replacement names no faction, the record's.
    /// </summary>
    internal static TownData WithReplacement(TownData record, TownData replacement) => replacement with
    {
        Id = record.Id,
        Name = replacement.NameOverride ? replacement.Name : record.Name,
        NameRecord = replacement.NameOverride ? replacement.Id : record.NameRecord,
        UnexploredName = record.UnexploredName,
        Faction = replacement.Faction ?? record.Faction,
    };

    /// <summary>
    /// <paramref name="replacement"/> as the town: the placement's id and names (the replacement's name when it sets <c>town name override</c>)
    /// and, when it names no faction, the faction the town had.
    /// </summary>
    TownData TakenOver(TownData replacement) => WithReplacement(Record with { Faction = Version.Faction }, replacement);

    /// <summary>
    /// The placement's instance id in the level data (<c>9-rebirth-INGAME</c>), which the save's town state names.
    /// </summary>
    public string InstanceId { get; init; } = "";

    /// <summary>
    /// The placement's state in the level data (<see cref="TownPlacement.StateId"/>); null for none.
    /// </summary>
    internal string? StateId { get; init; }

    /// <summary>
    /// The town's placed buildings with their beds and nodes (<see cref="TownBuildings"/>), the AI's homes; empty when the host gave none. A building
    /// laid out afresh (<see cref="PopulationData.Relay"/>) takes its old one's place.
    /// </summary>
    public IReadOnlyList<TownBuilding> Buildings { get => Volatile.Read(ref _buildings); init => _buildings = value; }

    /// <summary>
    /// The list behind <see cref="Buildings"/>, swapped whole by <see cref="SetBuildings"/>.
    /// </summary>
    IReadOnlyList<TownBuilding> _buildings = [];

    /// <summary>
    /// The buildings as the boot laid them out, by key, of those laid out afresh since.
    /// </summary>
    Dictionary<string, TownBuilding> _booted = [];

    /// <summary>
    /// The town with lists of its own: its buildings can change without this one's changing.
    /// </summary>
    internal TownSite Separate()
    {
        var copy = this with { };
        copy._booted = new(_booted);
        return copy;
    }

    /// <summary>
    /// Swaps the list for another (copy on write: readers on other threads hold the list they took, never one being changed); only
    /// <see cref="PopulationData"/> calls it, in the serial phase.
    /// </summary>
    internal void SetBuildings(IReadOnlyList<TownBuilding> list) => Volatile.Write(ref _buildings, list);

    /// <summary>
    /// Puts <paramref name="relaid"/> in <paramref name="old"/>'s place in the list, keeping the booted one by its key; nothing when the old one is
    /// not listed.
    /// </summary>
    internal void Relay(TownBuilding old, TownBuilding relaid)
    {
        var list = _buildings.ToList();
        int index = list.FindIndex(x => ReferenceEquals(x, old));
        if (index < 0) return;

        _booted.TryAdd(old.Key, old);
        list[index] = relaid;
        SetBuildings(list);
    }

    /// <summary>
    /// What the swaps of a town's replacements did to its list (<see cref="Swap"/>): the list <paramref name="Before"/> the first of them, the
    /// buildings not made since (<see cref="TownStock.Gone"/>), and the keys of those only a swap <paramref name="Made"/>: the boot had none there.
    /// </summary>
    sealed record SwapHistory(IReadOnlyList<TownBuilding> Before, IReadOnlyDictionary<string, TownBuilding> Gone, IReadOnlySet<string> Made);

    /// <summary>
    /// The swaps' history; null while the town has the boot's list. Replaced whole, so a save's or the navmesh's thread reads one state.
    /// </summary>
    volatile SwapHistory? _swapped;

    /// <summary>
    /// Whether the buildings are as the swaps of the version in place now left them (<see cref="TownSwaps"/>): a version's are taken once, however
    /// often its zone is reset.
    /// </summary>
    internal bool SwapsTaken { get; set; }

    /// <summary>
    /// Whether a save's zone files name the buildings this town has, not the level data's: it is or was replaced, or it kept the buildings a
    /// replacement gave it.
    /// </summary>
    internal bool HasOwnSwaps => Replacement is not null || SwapsTaken || _swapped is not null;

    /// <summary>
    /// The buildings the swaps left out, by key; null while the town has the boot's.
    /// </summary>
    internal IReadOnlyDictionary<string, TownBuilding>? SwappedOut => _swapped?.Gone;

    /// <summary>
    /// Level pieces temporarily displaced by municipal works. Keep these out of the save's permanent faction swaps.
    /// </summary>
    internal IReadOnlyList<TownBuilding> UnderWorks { get; set; } = [];

    /// <summary>
    /// The town as its building swaps see it.
    /// </summary>
    internal SwappedTown ForSwaps => new(InstanceId, Position, Zone, Town, Record.Faction);

    /// <summary>
    /// The buildings after a swap take the place of the list; each one's booted building is kept as a relaid one's is.
    /// </summary>
    internal void Swap(TownStock stock)
    {
        var standing = stock.Standing.ToDictionary(b => b.Key, StringComparer.Ordinal);
        var before = _swapped?.Before ?? _buildings;
        var levels = before.Select(b => b.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var old in _buildings)
            if (levels.Contains(old.Key) && !ReferenceEquals(standing.GetValueOrDefault(old.Key), old)) _booted.TryAdd(old.Key, old);

        var known = _buildings.Select(b => b.Key).Concat(levels).ToHashSet(StringComparer.Ordinal);
        var made = standing.Keys.Where(key => !known.Contains(key));
        _swapped = new(before, stock.Gone, (_swapped?.Made ?? new HashSet<string>()).Concat(made).ToHashSet(StringComparer.Ordinal));
        SetBuildings(stock.Standing);
    }

    /// <summary>
    /// The town's buildings as the boot laid them out (without mutating <see cref="_buildings"/> or <see cref="_booted"/>): a building the level
    /// editor cleared since stays cleared, one it placed stays, one only a swap made is left out.
    /// </summary>
    internal IReadOnlyList<TownBuilding> BootedBuildings()
    {
        if (_swapped is not { } swapped) return _booted.Count == 0 ? _buildings : [.. _buildings.Select(Booted)];

        var now = _buildings.ToDictionary(b => b.Key, StringComparer.Ordinal);
        var before = swapped.Before
            .Where(b => now.ContainsKey(b.Key) || swapped.Gone.ContainsKey(b.Key) || UnderWorks.Contains(b))
            .Select(b => now.GetValueOrDefault(b.Key, b));
        var levels = swapped.Before.Select(b => b.Key).ToHashSet(StringComparer.Ordinal);
        var placed = _buildings.Where(b => !levels.Contains(b.Key) && !swapped.Made.Contains(b.Key));
        return [.. before.Select(Booted), .. placed];
    }

    /// <summary>
    /// The building the boot laid out in <paramref name="b"/>'s place.
    /// </summary>
    TownBuilding Booted(TownBuilding b) => _booted.GetValueOrDefault(b.Key, b);

    /// <summary>
    /// The building the boot laid out at <paramref name="key"/>; null when it laid none.
    /// </summary>
    internal TownBuilding? BootedAt(string key)
    {
        if (_booted.TryGetValue(key, out var booted)) return booted;

        return (_swapped?.Before ?? _buildings).FirstOrDefault(b => b.Key == key);
    }

    /// <summary>
    /// The buildings laid out afresh or swapped go back to the boot's (<see cref="BootedBuildings"/>). Whether any was.
    /// </summary>
    internal bool ClearRelays()
    {
        SwapsTaken = false;
        if (_booted.Count == 0 && _swapped is null) return false;

        SetBuildings(BootedBuildings());
        UnderWorks = [];
        _booted.Clear();
        _swapped = null;
        return true;
    }

    /// <summary>
    /// The zones the town's level state lists, as the original files them at load, which discovery counts as well as <see cref="Zone"/>
    /// (docs/game/ui-screens.md "Map"); empty for a Nest and when the host gave none.
    /// </summary>
    public IReadOnlyList<ZoneCoordinate> Coverage { get; init; } = [];
}

/// <summary>
/// What the population needs to know about the game: its data, the placed towns, the factions.
/// </summary>
public sealed class PopulationData
{
    /// <summary>
    /// The game data.
    /// </summary>
    public required GameDatabase Db { get; init; }

    /// <summary>
    /// Custom COLOR_DATA id chosen for a human faction (indexed by faction number), or null when the faction uses its data record's own scheme.
    /// </summary>
    internal Func<int, string?>? FactionColourOf { get; set; }

    /// <summary>
    /// The count behind <see cref="BuildingsRevision"/>.
    /// </summary>
    int _buildingsRevision;

    /// <summary>
    /// Counts the changes of the towns' building lists after the world was made (<see cref="TownEdits"/>, a building laid out afresh); the host's and
    /// the systems' caches of them are rebuilt when it moves.
    /// </summary>
    public int BuildingsRevision => Volatile.Read(ref _buildingsRevision);

    /// <summary>
    /// Index of the level buildings by instance id and full key, in site and building order. A bare id can occur in several zones.
    /// </summary>
    sealed record BuildingIndex(int Revision, ILookup<string, (TownBuilding Building, Vector3 Town)> Entries);

    /// <summary>
    /// Last complete index, shared by readers until the building lists change.
    /// </summary>
    volatile BuildingIndex? _buildingIndex;

    /// <summary>
    /// Candidates for a level host lookup. Preserve the scan order so equal distances still pick the first building.
    /// </summary>
    internal IEnumerable<(TownBuilding Building, Vector3 Town)> BuildingsNamed(string instance)
    {
        int revision = BuildingsRevision;
        var index = _buildingIndex;
        if (index is null || index.Revision != revision)
        {
            var entries = BuildingNames().ToLookup(static e => e.Name, static e => (e.Building, e.Town), StringComparer.Ordinal);
            _buildingIndex = index = new BuildingIndex(revision, entries);
        }

        return index.Entries[instance];
    }

    /// <summary>
    /// The one way to find which level building a bare instance id means: of the buildings with instance id or key <paramref name="instance"/>
    /// (instance ids are unique only within a zone), the one nearest <paramref name="near"/> (X/Z) with its town's centre; null when no town has one.
    /// Never qualify the id with the zone <paramref name="near"/> lies in, as a house on a zone border can be the next zone's.
    /// </summary>
    internal (TownBuilding Building, Vector3 Town)? NearestBuilding(string instance, Vector3 near)
    {
        (TownBuilding, Vector3)? nearest = null;
        float best = float.MaxValue;
        foreach (var (building, town) in BuildingsNamed(instance))
        {
            float d = Vector2.DistanceSquared(new(building.Position.X, building.Position.Z), new(near.X, near.Z));
            if (d < best) (best, nearest) = (d, (building, town));
        }

        return nearest;
    }

    /// <summary>
    /// Both names accepted by a host lookup, once each.
    /// </summary>
    IEnumerable<(string Name, TownBuilding Building, Vector3 Town)> BuildingNames()
    {
        foreach (var town in Sites)
        {
            foreach (var building in town.Buildings)
            {
                yield return (building.InstanceId, building, town.Position);
                if (building.Key != building.InstanceId) yield return (building.Key, building, town.Position);
            }
        }
    }

    /// <summary>
    /// Puts <paramref name="building"/> into the list of the town with placement id <paramref name="town"/>, replacing one of its key; the town's
    /// index, -1 when there is no such town.
    /// </summary>
    internal int PutBuilding(string town, TownBuilding building)
    {
        var site = Sites.FirstOrDefault(s => s.InstanceId == town);
        if (site is null) return -1;

        site.SetBuildings([.. site.Buildings.Where(b => b.Key != building.Key), building]);
        Interlocked.Increment(ref _buildingsRevision);
        return site.Index;
    }

    /// <summary>
    /// Takes the building of <paramref name="key"/> out of its town's list: the town's index and the building; -1 when no town holds it.
    /// </summary>
    internal (int Site, TownBuilding? Building) TakeBuilding(string key)
    {
        foreach (var site in Sites)
        {
            if (site.Buildings.FirstOrDefault(b => b.Key == key) is not { } found) continue;

            site.SetBuildings([.. site.Buildings.Where(b => b.Key != key)]);
            Interlocked.Increment(ref _buildingsRevision);
            return (site.Index, found);
        }

        return (-1, null);
    }

    /// <summary>
    /// The placed towns, by site index. The level editor's town edits swap the list whole (<see cref="PutTown"/>), never shorter and with every
    /// other town at its index.
    /// </summary>
    public required IReadOnlyList<TownSite> Sites { get => Volatile.Read(ref _sites); init => _sites = value; }

    /// <summary>
    /// The placed towns as placements, those the level editor deleted left out.
    /// </summary>
    internal IEnumerable<TownPlacement> Placements =>
        Sites.Where(s => s.InstanceId.Length > 0).Select(s => new TownPlacement(s.InstanceId, s.Record.Id, s.Position, s.StateId));

    /// <summary>
    /// The list behind <see cref="Sites"/>.
    /// </summary>
    IReadOnlyList<TownSite> _sites = [];

    /// <summary>
    /// The factions, by faction index.
    /// </summary>
    public required IReadOnlyList<FactionData> Factions { get; init; }

    /// <summary>
    /// The name of faction <paramref name="faction"/> (<paramref name="name"/> when the player renamed it, else the data's) as the mods' text
    /// sources show it, asked with the faction's record (<see cref="GameDatabase.ShownName"/>); display only.
    /// </summary>
    public string ShownFactionName(int faction, string? name = null) =>
        Db.ShownName("faction", FactionRecord(faction).Id, name ?? FactionRecord(faction).Name);

    /// <summary>
    /// Rolls the characters' looks; null leaves them without (headless tests, markers only).
    /// </summary>
    public IAppearanceSource? Appearances { get; init; }

    /// <summary>
    /// The world event states the squads' conditions read (<see cref="IWorldStates.None"/>: none answered).
    /// </summary>
    public IWorldStates States { get; init; } = IWorldStates.None;

    /// <summary>
    /// Whether the host gave the towns' buildings (<see cref="Create"/>). Never tell it from a town's empty <see cref="TownSite.Buildings"/>: a camp
    /// in the open has none either.
    /// </summary>
    internal bool HasTownBuildings { get; init; }

    /// <summary>
    /// The player's faction (FACTION <see cref="FactionData.PlayerId"/>, Nameless), a position in <see cref="Factions"/>; -1 when there is none.
    /// </summary>
    public int PlayerFaction { get; init; } = -1;

    /// <summary>
    /// The player faction of <paramref name="world"/>: seat 0's once a game has started, else the game data's <see cref="PlayerFaction"/> (-1: none).
    /// The one place that answers "the player's faction" for code that has no character or town to take the faction from.
    /// </summary>
    public int PlayerFactionOf(World world) => world.Player.Faction >= 0 ? world.Player.Faction : PlayerFaction;

    /// <summary>
    /// Every faction a human plays in <paramref name="world"/>, the first player's first; before a game starts the game data's
    /// <see cref="PlayerFaction"/> alone (-1: none), as <see cref="PlayerFactionOf"/> answers.
    /// </summary>
    public int[] PlayerFactionsOf(World world)
    {
        if (!world.Player.Exists) return [PlayerFaction];

        return [.. world.Players.Factions.Where(f => f.Exists).Select(f => f.Index)];
    }

    /// <summary>
    /// The buildings kept out of resident housing by any human faction, or the game data's player before a game starts.
    /// </summary>
    public HashSet<string> PlayerOwnedIn(World world, int site)
    {
        if (!world.Player.Exists) return world.Fixtures.PlayerOwnedIn(this, site, PlayerFaction);

        return world.Fixtures.HumanHomes(world, this, site);
    }

    /// <summary>
    /// Whether any human faction's ownership keeps a resident of another faction out of building <paramref name="key"/> of town
    /// <paramref name="site"/> (<see cref="Locks.FixtureRegistry.HumansKeepResidentsOut"/>); before a game starts, the game data's player's.
    /// </summary>
    public bool KeepsResidentsOut(World world, int site, string key) => world.Player.Exists
        ? world.Fixtures.HumansKeepResidentsOut(world, this, site, key)
        : world.Fixtures.KeepsResidentsOut(this, site, key, PlayerFaction);

    /// <summary>
    /// The human faction that owns the placed town <paramref name="site"/>, else the player's (<see cref="PlayerFactionOf"/>): the faction whose
    /// town rules (its residents, its guests) apply there.
    /// </summary>
    public int PlayerFactionAt(World world, int site)
    {
        int owner = (uint)site < (uint)_siteFactions.Length ? _siteFactions[site] : -1;
        return owner >= 0 && world.Players.Of(owner) is not null ? owner : PlayerFactionOf(world);
    }

    /// <summary>
    /// Whether <paramref name="faction"/> is the player's (<see cref="PlayerFactionOf"/>) or one a human plays (<see cref="PlayerRoster.Of"/>).
    /// Unguarded like the comparison it replaces: an unset faction (-1) is the player's while no game has started and the data names none.
    /// </summary>
    public bool IsPlayerFaction(World world, int faction) => faction == PlayerFactionOf(world) || world.Players.Of(faction) is not null;

    /// <summary>
    /// Whether a town's <paramref name="owner"/> is <paramref name="faction"/>, or (with a <paramref name="world"/>) a faction a human plays.
    /// </summary>
    public bool OwnedBy(World? world, int owner, int faction) => owner == faction || world is not null && IsPlayerFaction(world, owner);

    /// <summary>
    /// The positions in <see cref="Sites"/>, ascending, of the towns <see cref="OwnedBy"/> <paramref name="faction"/> or a human faction: the few a
    /// nearest-town search of the player's side need look at, not every town for every character (a server's hundreds of clans made that scan the
    /// slow world's largest cost). Remade when a town's faction or a human faction's index moves. The parallel phases may ask, and so may two worlds
    /// sharing the data: each answer is the list its own call made or found current, never another's.
    /// </summary>
    internal int[] PlacedSitesOwnedBy(World world, int faction)
    {
        var roster = world.Players;
        var made = _ownedSites;
        if (made is not null && made.Roster == roster && made.RosterVersion == roster.Version && made.SiteVersion == _siteFactionsVersion
            && made.Faction == faction)
            return made.Positions;

        var positions = new List<int>();
        for (int i = 0; i < Sites.Count; i++)
        {
            int index = Sites[i].Index;
            if (index < _siteFactions.Length && OwnedBy(world, _siteFactions[index], faction)) positions.Add(i);
        }

        var owned = new OwnedSites(roster, roster.Version, _siteFactionsVersion, faction, [.. positions]);
        _ownedSites = owned;

        return owned.Positions;
    }

    /// <summary>
    /// The live relation table of the game (who is hostile to whom: roaming squads avoid hostile towns, <see cref="AggroSystem"/> starts fights by
    /// it); it starts as the data's (section 3.2), a loaded save replaces its values, and the player's deeds change it
    /// (<see cref="Combat.CombatSystem"/>). Worlds built on the same data share it.
    /// </summary>
    public FactionRelations Relations { get; init; } = FactionRelations.Build([]);

    /// <summary>
    /// The faction of every placed town, a position in <see cref="Factions"/> (-1: none); a <see cref="SetReplacement"/> changes it.
    /// </summary>
    public IReadOnlyList<int> SiteFactions { get => _siteFactions; init => _siteFactions = [.. value]; }

    /// <summary>
    /// The list behind <see cref="SiteFactions"/>.
    /// </summary>
    int[] _siteFactions = [];

    /// <summary>
    /// How many times a site's faction was set (<see cref="OwnerSet"/>): what <see cref="_ownedSites"/> is checked against.
    /// </summary>
    int _siteFactionsVersion;

    /// <summary>
    /// Monotonic version bumped whenever a site's town, replacement or claim changes (<see cref="OwnerSet"/>).
    /// </summary>
    internal int SitesVersion => _siteFactionsVersion;

    /// <summary>
    /// The placed towns but the nest markers and the null ones in a grid for the nearest-town question (<see cref="TownSiteIndex"/>), made again when
    /// a site's town was replaced. The parallel phases may ask: two threads at worst make it twice.
    /// </summary>
    internal TownSiteIndex TownIndex =>
        IndexOf(ref _townIndex, static town => town.Type is not (TownType.NestMarker or TownType.Null));

    /// <summary>
    /// <see cref="TownIndex"/> over the placed towns that are no nest, the null ones among them: the towns a building may belong to
    /// (<see cref="Construction.TownLookup.NearestKey"/>).
    /// </summary>
    internal TownSiteIndex NonNestIndex =>
        IndexOf(ref _nonNestIndex, static town => town.Type is not (TownType.Nest or TownType.NestMarker) && !town.Removed);

    /// <summary>
    /// The index kept in <paramref name="kept"/>, made again when a site's town was replaced since.
    /// </summary>
    TownSiteIndex IndexOf(ref TownSiteIndex? kept, Predicate<TownData> counts)
    {
        var made = kept;
        if (made is not null && made.Version == _siteFactionsVersion) return made;

        return kept = new TownSiteIndex(Sites, _siteFactionsVersion, counts);
    }

    /// <summary>
    /// The last <see cref="TownIndex"/>.
    /// </summary>
    TownSiteIndex? _townIndex;

    /// <summary>
    /// The last <see cref="NonNestIndex"/>.
    /// </summary>
    TownSiteIndex? _nonNestIndex;

    /// <summary>
    /// The last answer of <see cref="PlacedSitesOwnedBy"/>.
    /// </summary>
    OwnedSites? _ownedSites;

    /// <summary>
    /// The positions in <see cref="Sites"/> of the towns one side owns, made for one roster, faction and state of the site factions and the roster.
    /// </summary>
    sealed record OwnedSites(PlayerRoster Roster, int RosterVersion, int SiteVersion, int Faction, int[] Positions);

    /// <summary>
    /// The faction (a position in <see cref="Factions"/>) whose town site <paramref name="site"/> is (<see cref="SiteFactions"/>); -1 for none
    /// and for a site out of range.
    /// </summary>
    public int FactionOfSite(int site) => (uint)site < (uint)_siteFactions.Length ? _siteFactions[site] : -1;

    /// <summary>
    /// Puts <paramref name="replacement"/> in the town's place, or the town's own record back (null): the original's <c>FUN_1409fe7a0</c>, whose town
    /// then reads everything from it and takes its <c>faction</c> when it names one (docs/game/factions-squads-towns.md "Town overrides").
    /// </summary>
    public void SetReplacement(int site, TownData? replacement)
    {
        Sites[site].Replace(replacement);
        OwnerSet(site);
    }

    /// <summary>
    /// Lays a code mod's claim over the version of town <paramref name="site"/>, or takes it off (null). A claimed faction the data lacks (a removed
    /// mod's) leaves the version's own, and a save writes it back.
    /// </summary>
    internal void SetClaim(int site, HeldTownClaim? held)
    {
        Sites[site].Hold(held, held?.Claim.Faction is { } id && FactionIndex(id) >= 0);
        OwnerSet(site);
    }

    /// <summary>
    /// A town's faction follows what the town is now, and what was made from the towns is made again.
    /// </summary>
    void OwnerSet(int site)
    {
        if (site < _siteFactions.Length) _siteFactions[site] = FactionOfTown(Sites[site]);
        _siteFactionsVersion++;
    }

    /// <summary>
    /// A home has another key, <paramref name="to"/> in the place of <paramref name="from"/>: its camp stays cleared when it was.
    /// </summary>
    internal void MoveClearedCamp(string from, string to)
    {
        foreach (var s in Sites)
            if (s.MarkCamp(from, cleared: false)) s.MarkCamp(to, cleared: true);
    }

    /// <summary>
    /// No town claimed by a code mod.
    /// </summary>
    internal void ClearClaims()
    {
        foreach (var s in Sites)
            if (s.Held is not null) SetClaim(s.Index, null);
    }

    /// <summary>
    /// Every town back to its own record, unclaimed and unflagged for guests (a new game or a save starting; the data outlives the worlds, as
    /// <see cref="Relations"/> does).
    /// </summary>
    public void ClearReplacements()
    {
        ClearClaims();
        foreach (var s in Sites)
        {
            s.ForgetClearedCamps();
            s.RefitRadius = 0;
            if (s.Replacement is not null || s.UnknownReplacement is not null || s.Town.TownRadiusMult != s.Record.TownRadiusMult)
                SetReplacement(s.Index, null);
        }

        Guests.Clear();
        ClearRelays();
    }

    /// <summary>
    /// The player towns a code mod lets other factions' residents into (<see cref="GuestResidents"/>).
    /// </summary>
    public GuestResidents Guests { get; } = new();

    /// <summary>
    /// The resident templates town <paramref name="site"/> houses (docs/game/factions-squads-towns.md "Town residents"): all (null) unless it is of
    /// the player's faction <paramref name="player"/>, which houses none, as the original runs the resident pick (<c>FUN_1409370d0</c>) from the zone
    /// populate (<c>FUN_140a0e760</c>) only for a town whose faction lacks the player flag (Verified, decompile); a code mod's guest flag lets
    /// templates of other factions in (<see cref="GuestResidents.Admits"/>).
    /// </summary>
    public Predicate<SquadTemplate>? ResidentAdmit(int site, int player)
    {
        if (player < 0 || (uint)site >= (uint)_siteFactions.Length || _siteFactions[site] != player) return null;
        if (Guests.ExcludedAt(site) is not { } excluded) return NoResidents;

        return t => GuestResidents.Admits(t, excluded, player, FactionIndex);
    }

    /// <summary>
    /// The filter of a player town that houses nobody.
    /// </summary>
    static readonly Predicate<SquadTemplate> NoResidents = _ => false;

    /// <summary>
    /// The building layouts, for laying a town building out afresh (<see cref="Relay"/>); null: buildings keep the boot's layouts.
    /// </summary>
    public BuildingLayouts? Layouts { get; set; }

    /// <summary>
    /// Lays building <paramref name="b"/> of town <paramref name="site"/> out with other layout names (a town override's or a loaded save's
    /// residents, docs/game/factions-squads-towns.md "Town residents"), or only renamed (<paramref name="naming"/>): the new building takes its place
    /// in <see cref="TownSite.Buildings"/> and is returned; <paramref name="b"/> itself when the names are its own already or there are no layouts.
    /// </summary>
    public TownBuilding Relay(int site, TownBuilding b, string interior, string exterior, BuildingNaming? naming = null)
    {
        bool sameLayouts = b.LayoutName(exterior: false) == interior && b.LayoutName(exterior: true) == exterior;
        if (Layouts is null || sameLayouts && (naming is null || naming == b.Naming)) return b;

        var relaid = TownBuildings.Relay(Db, Layouts, b, interior, exterior, naming);
        if (!ReferenceEquals(relaid, b)) Replace(site, b, relaid);
        return relaid;
    }

    /// <summary>
    /// Lays building <paramref name="b"/> of town <paramref name="site"/> out with the furniture <paramref name="owner"/>'s swaps give it
    /// (<see cref="TownBuildings.Furnish"/>): the new building takes its place in <see cref="TownSite.Buildings"/> and is returned;
    /// <paramref name="b"/> itself when there are no layouts.
    /// </summary>
    internal TownBuilding Refurnish(int site, TownBuilding b, string owner)
    {
        if (Layouts is null) return b;

        var furnished = TownBuildings.Furnish(Db, Layouts, b, owner);
        if (!ReferenceEquals(furnished, b)) Replace(site, b, furnished);
        return furnished;
    }

    /// <summary>
    /// The replaced towns' building swaps; null without level data.
    /// </summary>
    public TownSwaps? Swaps { get; set; }

    /// <summary>
    /// Collision hulls for siting municipal buildings, shared by worlds using the same game data.
    /// </summary>
    internal Navigation.BuildingFootprints? Footprints { get; set; }

    /// <summary>
    /// The buildings of town <paramref name="site"/> and those not made there (<see cref="TownSwaps"/>).
    /// </summary>
    internal TownStock StockOf(int site)
    {
        var town = Sites[site];
        return town.SwappedOut is { } gone ? new(town.Buildings, gone) : Swaps!.Booted(town.InstanceId, town.Buildings);
    }

    /// <summary>
    /// The BUILDING of each building of the replaced towns that the swaps decide (<see cref="TownSwaps.Decides"/>) or have changed, by zone and
    /// instance id, "" for one not made there now: what a save's zone files name.
    /// </summary>
    internal Dictionary<ZoneCoordinate, Dictionary<string, string>> SwapTargets()
    {
        var targets = new Dictionary<ZoneCoordinate, Dictionary<string, string>>();
        foreach (var site in Sites)
        {
            if (!site.HasOwnSwaps) continue;

            foreach (var b in site.Buildings)
            {
                if (TownSwaps.Decides(site.ForSwaps, b) || site.BootedAt(b.Key)?.BuildingId != b.BuildingId)
                    Of(b.Zone)[b.InstanceId] = b.BuildingId;
            }

            foreach (var b in site.SwappedOut?.Values ?? []) Of(b.Zone)[b.InstanceId] = "";
        }

        return targets;

        Dictionary<string, string> Of(ZoneCoordinate zone)
        {
            if (!targets.TryGetValue(zone, out var ofZone)) targets[zone] = ofZone = new(StringComparer.Ordinal);
            return ofZone;
        }
    }

    /// <summary>
    /// Refresh the published town limits even if all the building plots were blocked.
    /// </summary>
    internal void ResizeTown(TownSite site, float multiplier)
    {
        site.SetRadiusMultiplier(multiplier);
        Interlocked.Increment(ref _buildingsRevision);
    }

    /// <summary>
    /// Puts <paramref name="stock"/> in the place of town <paramref name="site"/>'s buildings; the caches of the lists follow.
    /// </summary>
    internal void SwapBuildings(int site, TownStock stock)
    {
        Sites[site].Swap(stock);
        lock (_turrets) _turrets.Remove(site);
        Interlocked.Increment(ref _buildingsRevision);
    }

    /// <summary>
    /// Lays building <paramref name="b"/> of town <paramref name="site"/>, laid out as a ruin, out standing (<see cref="TownBuildings.Stand"/>): the
    /// new building takes its place in <see cref="TownSite.Buildings"/> and is returned; <paramref name="b"/> itself when it is laid out standing or
    /// there are no layouts.
    /// </summary>
    public TownBuilding Stand(int site, TownBuilding b)
    {
        if (Layouts is null) return b;

        var stood = TownBuildings.Stand(Db, Layouts, b);
        if (!ReferenceEquals(stood, b)) Replace(site, b, stood);
        return stood;
    }

    /// <summary>
    /// Puts <paramref name="relaid"/> in <paramref name="old"/>'s place in town <paramref name="site"/>'s list; the caches of the lists follow.
    /// </summary>
    void Replace(int site, TownBuilding old, TownBuilding relaid)
    {
        Sites[site].Relay(old, relaid);
        lock (_turrets) _turrets.Remove(site);
        Interlocked.Increment(ref _buildingsRevision);
    }

    #region Towns placed while the world runs

    /// <summary>
    /// The list of <see cref="Sites"/> holds copies of its own (<see cref="TownSite.Separate"/>), not the boot's towns.
    /// </summary>
    bool _ownSites;

    /// <summary>
    /// This data with the towns of <paramref name="sites"/> (the boot's), for the next world: a shallow copy sharing every other member, so the
    /// running world keeps its towns whatever the level editor does to the copy's (<see cref="PutTown"/>, <see cref="RemoveTown"/>).
    /// </summary>
    internal PopulationData WithSites(IReadOnlyList<TownSite> sites)
    {
        var copy = (PopulationData)MemberwiseClone();
        copy._ownSites = false;
        copy._sites = sites;
        copy._siteFactions = [.. sites.Select(FactionOfTown)];
        copy._turrets = [];
        copy.TownsChanged();
        return copy;
    }

    /// <summary>
    /// This data with town lists of its own, as the boot laid the buildings out, and <paramref name="layouts"/>: the next world's, whose buildings
    /// the level editor lays out before it starts (<see cref="LayOut"/>).
    /// </summary>
    internal PopulationData WithLayouts(BuildingLayouts? layouts)
    {
        var sites = Sites.Select(s => s.Separate()).ToList();
        foreach (var site in sites) site.ClearRelays();

        var copy = WithSites(sites);
        copy._ownSites = true;
        copy._buildingIndex = null;
        copy.Layouts = layouts;
        copy.Swaps = Swaps?.WithLayouts(layouts);
        return copy;
    }

    /// <summary>
    /// Puts <paramref name="laid"/> in the place of the building of its key in every town, as if the boot had laid it out so.
    /// </summary>
    internal void LayOut(IReadOnlyDictionary<string, TownBuilding> laid)
    {
        foreach (var site in Sites)
            if (site.Buildings.Any(b => laid.ContainsKey(b.Key))) site.SetBuildings([.. site.Buildings.Select(b => laid.GetValueOrDefault(b.Key, b))]);

        Interlocked.Increment(ref _buildingsRevision);
    }

    /// <summary>
    /// Places a town of the level editor, or stands the one of its instance id elsewhere (docs/game/level-editor.md "Town placement"): its index, a
    /// new town's after all others; -1 when the data has no such TOWN. Its buildings stay as they are listed.
    /// </summary>
    internal int PutTown(TownPlacement town, IReadOnlyList<ZoneCoordinate> zones)
    {
        if (Db.Find(town.TownId) is not { Type: FcsRecordType.Town } record) return -1;

        int index = SiteNamed(town.InstanceId);
        var placed = SiteOf(index >= 0 ? index : Sites.Count, TownData.From(record), town, zones);
        SetSite(index < 0 ? placed : Sites[index] with { Position = placed.Position, Zone = placed.Zone, Coverage = placed.Coverage });
        return placed.Index;
    }

    /// <summary>
    /// Takes a town of the level editor off the map: its place in the list stays, as a town without a name, a faction, a radius or residents, which
    /// everything that looks for towns passes over (<see cref="TownData.Removed"/>). Its index, -1 when no town has the instance id.
    /// </summary>
    internal int RemoveTown(string instance)
    {
        int index = SiteNamed(instance);
        if (index >= 0) SetSite(Removed(Sites[index]));
        return index;
    }

    /// <summary>
    /// The place <paramref name="gone"/> leaves in the list.
    /// </summary>
    static TownSite Removed(TownSite gone)
    {
        var nothing = new TownData { Id = gone.Record.Id, Name = "", Type = TownType.Null, Removed = true };
        return new TownSite(gone.Index, nothing, gone.Position, gone.Zone) { Buildings = gone.Buildings };
    }

    /// <summary>
    /// Stands the town at <paramref name="index"/> where the server's level editor left it (<paramref name="view"/>: moved, taken off the map, or
    /// new after all others), for a client, whose own list is its boot's. Another TOWN than the one known there (the server loaded another save) is
    /// <paramref name="boot"/>'s when that has it at the index, with its buildings, else a new one. Whether that changed anything.
    /// </summary>
    internal bool FollowSite(int index, SiteView view, IReadOnlyList<TownSite> boot)
    {
        var known = index < Sites.Count ? Sites[index] : null;
        if (view.Id.Length == 0)
        {
            if (known is null || known.Record.Removed) return false;

            SetSite(Removed(known));
            return true;
        }

        var zone = WorldLayout.ZoneOf(view.Position.X, view.Position.Z);
        if (known is { Record.Removed: false } && known.Record.Id == view.Id)
        {
            if (Vector3.DistanceSquared(known.Position, view.Position) < 1) return false;

            SetSite(known with { Position = view.Position, Zone = zone });
            return true;
        }

        if (index < boot.Count && boot[index].Record.Id == view.Id)
        {
            SetSite(boot[index].Separate() with { Position = view.Position, Zone = zone });
            return true;
        }

        if (index > Sites.Count || Db.Find(view.Id) is not { Type: FcsRecordType.Town } record) return false;

        SetSite(new TownSite(index, TownData.From(record), view.Position, zone));
        return true;
    }

    /// <summary>
    /// Gives the town at <paramref name="index"/> the version and owner the server's snapshot names (<paramref name="view"/>), for a client.
    /// </summary>
    internal void FollowVersion(int index, SiteView view)
    {
        var version = view.ReplacementIn(Db);
        var known = Sites[index];
        if (known.Replacement?.Id != version?.Id || version is not null && known.Version.Faction != version.Faction) SetReplacement(index, version);

        // A version's owner comes with it; one without a version is a code mod's claim.
        string? claimant = version is null ? view.Faction : null;
        if (known.Claim?.Faction == claimant) return;

        // The server has the faction, though this data may not (a clan founded there): the map finds it in the snapshot's directory.
        var claim = claimant is null ? null : new HeldTownClaim("", new TownClaim { Faction = claimant }, Furnished: false);
        known.Hold(claim, claimantKnown: true);
        OwnerSet(index);
    }

    /// <summary>
    /// The index of the town with placement id <paramref name="instance"/>; -1 for none.
    /// </summary>
    int SiteNamed(string instance) =>
        instance.Length == 0 ? -1 : Sites.FirstOrDefault(s => s.InstanceId == instance)?.Index ?? -1;

    /// <summary>
    /// Puts <paramref name="site"/> at its index, or after the last town.
    /// </summary>
    void SetSite(TownSite site)
    {
        var sites = _ownSites ? Sites.ToList() : [.. Sites.Select(s => s.Separate())];
        var factions = _siteFactions.ToList();

        if (site.Index == sites.Count)
        {
            sites.Add(site);
            factions.Add(FactionOfTown(site));
        }
        else
        {
            sites[site.Index] = site;
            factions[site.Index] = FactionOfTown(site);
        }

        _ownSites = true;
        _siteFactions = [.. factions];
        Volatile.Write(ref _sites, sites);
        TownsChanged();
    }

    /// <summary>
    /// The faction index of a town as it is now; -1 for none.
    /// </summary>
    int FactionOfTown(TownSite site) => site.Town.Faction is { } id ? FactionIndex(id) : -1;

    /// <summary>
    /// Whatever was worked out from the list of towns is worked out again.
    /// </summary>
    void TownsChanged()
    {
        lock (_turrets) _turrets.Clear();
        _siteFactionsVersion++;
        Interlocked.Increment(ref _buildingsRevision);
    }

    #endregion

    /// <summary>
    /// Every building back to the boot's layouts (with <see cref="ClearReplacements"/>, a new game or a save starting).
    /// </summary>
    void ClearRelays()
    {
        bool changed = false;
        foreach (var s in Sites) changed |= s.ClearRelays();
        if (changed) Interlocked.Increment(ref _buildingsRevision);   // a list the swaps changed is another one again

        _buildingIndex = null;
        lock (_turrets) _turrets.Clear();
    }

    /// <summary>
    /// The nearest placed town whose radius holds a point (the game's position lookup, <c>FUN_140928890</c>), -1 when none.
    /// </summary>
    public int TownAt(Vector3 p)
    {
        int best = -1;
        float bestD = float.MaxValue;
        for (int s = 0; s < Sites.Count; s++)
        {
            float r = Sites[s].Radius, d = Vector2.DistanceSquared(new(p.X, p.Z), new(Sites[s].Position.X, Sites[s].Position.Z));
            if (d <= r * r && d < bestD) (best, bestD) = (s, d);
        }

        return best;
    }

    /// <summary>
    /// The area sectors and their BIOME_GROUPs (6.2, 6.3): when set, zones get their homeless squads and the biome groups their nests; null: no wild
    /// population (the worlds of the pinned tests).
    /// </summary>
    public BiomeMap? Biomes { get; init; }

    /// <summary>
    /// The world's mineable rocks (ore mines' yield); null: none known, so ore mines yield nothing.
    /// </summary>
    public Meitou.Data.Gameplay.Construction.IResourceNodes? ResourceNodes { get; set; }

    /// <summary>
    /// The level data's building ids a new player site's id skips; null: no level data.
    /// </summary>
    public Construction.LevelBuildingIds? LevelBuildingIds { get; set; }

    /// <summary>
    /// The level buildings that draw power and that no town takes (<see cref="TownBuildings.Townless"/>); empty without level data.
    /// </summary>
    public IReadOnlyList<TownlessBuilding> Townless { get; set; } = [];

    /// <summary>
    /// The town buildings' rooms and lamps for the sight tests (<see cref="SightMap"/>); null: everyone outdoors and unlit.
    /// </summary>
    public ISightSource? Sight { get; set; }

    /// <summary>
    /// Backing field for <see cref="Roads"/> so the level editor can replace the network safely while readers inspect it.
    /// </summary>
    RoadNetwork? _roads;

    /// <summary>
    /// The road network squads travel by, off screen here and on screen through the walkability's long routes (null: none, they go straight).
    /// </summary>
    public RoadNetwork? Roads { get => Volatile.Read(ref _roads); init => _roads = value; }

    /// <summary>
    /// Replaces <see cref="Roads"/> in place on the running world (the level editor's <see cref="DebugSetRoads"/>).
    /// </summary>
    internal void SetRoads(RoadNetwork? roads) => Volatile.Write(ref _roads, roads);

    /// <summary>
    /// This data with <paramref name="roads"/> for the next world: a shallow copy so the running world keeps its own road network.
    /// </summary>
    internal PopulationData WithRoads(RoadNetwork? roads)
    {
        var copy = (PopulationData)MemberwiseClone();
        copy._roads = roads;
        return copy;
    }

    /// <summary>
    /// The new-game options that change the body mechanics (hunger time, chance of death...).
    /// </summary>
    public BodyOptions BodyOptions { get => _bodyOptions; init => _bodyOptions = value; }

    /// <summary>
    /// The options behind <see cref="BodyOptions"/>.
    /// </summary>
    BodyOptions _bodyOptions = BodyOptions.Default;

    /// <summary>
    /// A new world's body options without changing the data retained by the running world's systems: a shallow copy sharing every other member and
    /// cache, with only the body factory built again; the same data when the options are unchanged.
    /// </summary>
    public PopulationData WithBodyOptions(BodyOptions options)
    {
        if (options == _bodyOptions) return this;

        var copy = (PopulationData)MemberwiseClone();
        copy._bodyOptions = options;
        copy._bodies = null;
        return copy;
    }

    /// <summary>
    /// The faction index of each faction string id, made on first use.
    /// </summary>
    Dictionary<string, int>? _factionIndex;
    /// <summary>
    /// The first faction listing each squad template, by template id, made on first use (<see cref="FactionOfTemplate"/>).
    /// </summary>
    Dictionary<string, int>? _templateFaction;

    /// <summary>
    /// The faction index a squad template's <c>faction</c> reference names, by template id (<see cref="HousedFaction"/>); -1 for none.
    /// </summary>
    readonly ConcurrentDictionary<string, int> _housedFaction = new(StringComparer.Ordinal);

    /// <summary>
    /// Whether a BUILDING record is a house a faction may hold as a plot, by record id (<see cref="Construction.PropertyScope"/>).
    /// </summary>
    internal ConcurrentDictionary<string, bool> PlotHouses { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// The turret buildings of each site, cached by <see cref="Turrets"/> (locked: the AI asks from worker threads).
    /// </summary>
    Dictionary<int, IReadOnlyList<TownBuilding>> _turrets = [];

    /// <summary>
    /// The turret buildings of the site (<see cref="TownBuilding.Turret"/>), in placement order; empty for no site, no building data or none. Cached:
    /// the AI asks the package cadence of every town squad.
    /// </summary>
    public IReadOnlyList<TownBuilding> Turrets(int site)
    {
        lock (_turrets)
        {
            if (_turrets.TryGetValue(site, out var known)) return known;

            IReadOnlyList<TownBuilding> list = site >= 0 && site < Sites.Count ? [.. Sites[site].Buildings.Where(b => b.Turret is not null)] : [];
            _turrets[site] = list;
            return list;
        }
    }

    /// <summary>
    /// The BIOME_GROUP id at a point (null without a biome map or outside every group).
    /// </summary>
    public string? BiomeGroupAt(Vector2 at)
    {
        if (Biomes is not { } biomes) return null;

        var (cx, cz) = WeatherAreas.CellOf(at.X, at.Y);
        int g = biomes.GroupOf(cx, cz);
        return g >= 0 ? biomes.Groups[g].Id : null;
    }

    /// <summary>
    /// Whether the BIOME_GROUP at <paramref name="at"/> is one of <paramref name="faction"/>'s FACTION <c>biomes</c>
    /// (<c>FactionWarMgr::isBiomeHomeTerritory</c> <c>FUN_1409c3b30</c> over the list the war manager reads from <c>biomes</c> at <c>+0x88</c>,
    /// <c>FUN_1409cabd0</c>, <b>Verified</b>). False without a biome map, outside every group or for no faction.
    /// </summary>
    public bool InHomeBiome(int faction, Vector3 at)
    {
        if ((uint)faction >= (uint)Factions.Count || BiomeGroupAt(new Vector2(at.X, at.Z)) is not { } group) return false;

        foreach (var link in Factions[faction].Biomes)
            if (link.Id == group) return true;

        return false;
    }

    /// <summary>
    /// The trader's next town (the town chooser <c>FUN_14092c5e0</c> as <c>Package_WanderingTrader</c> calls it, docs/game/ai.md "Package classes",
    /// Verified by code): towns other than <paramref name="exclude"/> of type town, village, slave camp or military (mask 0x6c) or any player town
    /// (<paramref name="outposts"/>), public or of <paramref name="faction"/>, whose faction takes the trader (<see cref="TakesTrader"/>) and not in its <c>no-go zones</c>; the 4
    /// nearest to <paramref name="at"/> (X/Z), one drawn uniformly by <paramref name="roll"/>. None when there is none. Placed towns come before the
    /// outposts in a tie (engine choice: the original's order over its two lists is <b>Unknown</b>).
    /// </summary>
    public CampaignTown TraderTown(int faction, Vector2 at, CampaignTown exclude, IReadOnlyList<Construction.PlayerTown> outposts, ulong roll)
    {
        var fd = faction >= 0 && faction < Factions.Count ? Factions[faction] : null;
        Span<(float D, CampaignTown Town)> best = stackalloc (float, CampaignTown)[4];
        int n = 0;
        bool Eligible(Vector2 centre, int theirs, bool open) =>
            (open || theirs == faction) && TakesTrader(theirs, faction)
            && !(fd is { NoGoZones.Count: > 0 } && BiomeGroupAt(centre) is { } group && fd.NoGoZones.Any(z => z.Id == group));

        static void Offer(Span<(float D, CampaignTown Town)> best, ref int n, float d, CampaignTown town)
        {
            // Insertion into the 4 nearest (a tie keeps the first, as the original's map keeps the first of equal keys).
            int k = n < 4 ? n++ : 4;
            while (k > 0 && best[k - 1].D > d)
            {
                if (k < 4) best[k] = best[k - 1];
                k--;
            }

            if (k < 4) best[k] = (d, town);
        }

        foreach (var site in Sites)
        {
            if (site.Index == exclude.Site || site.Town.Type is not (TownType.Town or TownType.Village or TownType.SlaveCamp or TownType.Military))
                continue;

            var centre = new Vector2(site.Position.X, site.Position.Z);
            int owner = FactionOfSite(site.Index);
            if (Eligible(centre, owner, TownTwins.PublicOf(outposts, this, site)))
                Offer(best, ref n, Vector2.DistanceSquared(at, centre), CampaignTown.OfSite(site.Index));
        }

        foreach (var town in outposts)
        {
            var centre = new Vector2(town.Position.X, town.Position.Z);
            if (town.Number != exclude.PlayerTown && TownTwins.SiteOf(this, town) < 0 && Eligible(centre, town.Owner, town.Public))
                Offer(best, ref n, Vector2.DistanceSquared(at, centre), CampaignTown.OfPlayer(town.Number));
        }

        return n == 0 ? CampaignTown.None : best[Rng.Int(roll, n)].Town;
    }

    /// <summary>
    /// Whether a travelling trader of <paramref name="faction"/> may pick a town of <paramref name="owner"/> (<c>FUN_14092c5e0</c>, <b>Verified</b>):
    /// the owner is not hostile to it, no <c>not real</c> faction, a bandit one only for a bandit trader, and one hostile by default (below -30) only
    /// when it is the trader's ally. True where a faction is unknown.
    /// </summary>
    bool TakesTrader(int owner, int faction)
    {
        if (faction < 0 || !Relations.Knows(owner)) return true;
        if (Relations.IsHostile(owner, faction)) return false;

        var town = Relations.Record(owner);
        if (town.NotReal) return false;
        if (town.FundamentalType == FundamentalType.Bandit
            && !(Relations.Knows(faction) && Relations.Record(faction).FundamentalType == FundamentalType.Bandit))
        {
            return false;
        }

        return !(town.DefaultRelation < FactionRelations.HostileThreshold) || Relations.IsAlly(owner, faction);
    }

    /// <summary>
    /// The faction is "lawless": <c>not real</c> or of <c>fundamental type</c> BANDIT (<c>+0x1d0</c> / <c>+0x34</c> = 8); false for no valid faction.
    /// </summary>
    public bool IsLawless(int faction)
    {
        if (faction < 0 || faction >= Factions.Count) return false;

        var data = Factions[faction];
        return data.NotReal || data.FundamentalType == FundamentalType.Bandit;
    }

    /// <summary>
    /// FACTION <c>road preference</c> of a position in <see cref="Factions"/>; 0 (never the roads) for none.
    /// </summary>
    public float RoadPreferenceOf(int faction) =>
        (uint)faction < (uint)Factions.Count || Relations.IsClan(faction) ? FactionRecord(faction).RoadPreference : 0;

    /// <summary>
    /// The faction owning a town building before any saved owner (docs/game/factions-squads-towns.md "Building owner after populate"): the player's
    /// faction when the level data names it; else, for a home, the faction its residents' template names (the housing <c>FUN_14092e4b0</c> ->
    /// <c>FUN_140552140</c>:23 sets it, so a slave shop is the Slave Traders' and a shop its traders'); else the town's faction whatever the level
    /// data says, since the town populate gives the town faction every non-player building of the town (<c>FUN_1409370d0</c>:35-75).
    /// </summary>
    public int LevelOwnerOf(TownBuilding b, int townFaction)
    {
        if (b.OwnerFactionId is { } id && FactionIndex(id) is >= 0 and var named && named == PlayerFaction) return named;

        // The template the housing gave it (a town override's first), not the one a later squad stamped on it: only the housing sets the faction.
        string housed = b.Naming?.SquadTemplate ?? b.ResidentsTemplate;
        return housed.Length > 0 && HousedFaction(housed) is >= 0 and var residents ? residents : townFaction;
    }

    /// <summary>
    /// The faction index a squad template's <c>faction</c> reference names (its first entry, as the housing reads it); -1 for no such template, no
    /// reference, or a faction that is not loaded.
    /// </summary>
    int HousedFaction(string templateId) => _housedFaction.GetOrAdd(templateId, ReadHousedFaction);

    /// <summary>
    /// <see cref="HousedFaction"/> read from the game data.
    /// </summary>
    int ReadHousedFaction(string templateId)
    {
        if (Db.Find(templateId) is not { } record) return -1;

        var faction = record.GetReferences("faction");
        return faction.Count > 0 ? FactionIndex(faction[0].TargetStringId) : -1;
    }

    /// <summary>
    /// The position of a faction id in <see cref="Factions"/> (the first when an id repeats), or -1. The index is built once.
    /// </summary>
    public int FactionIndex(string id)
    {
        var index = LazyInitializer.EnsureInitialized(ref _factionIndex, () => BuildFactionIndex(Factions));
        return index.TryGetValue(id, out int f) ? f : Relations.IndexOf(id);
    }

    /// <summary>
    /// The record of faction <paramref name="f"/>: <see cref="Factions"/>' entry, or a clan's (<see cref="FactionRelations.AddClan"/>); throws for
    /// a number that is neither.
    /// </summary>
    public FactionData FactionRecord(int f) => (uint)f < (uint)Factions.Count ? Factions[f] : Relations.Record(f);

    /// <summary>
    /// The FACTION record id at position <paramref name="index"/> of <see cref="Factions"/>; null for one outside it.
    /// </summary>
    public string? FactionId(int index) => (uint)index < (uint)Factions.Count ? Factions[index].Id : null;

    /// <summary>
    /// The faction <c>Wildlife</c> (<c>3943-gamedata.base</c>): a spawned squad's faction when nothing else gives one (<c>FUN_1408fe6b0</c>); -1
    /// when absent.
    /// </summary>
    public int WildlifeFaction => FactionIndex("3943-gamedata.base");

    /// <summary>
    /// Whether human faction <paramref name="human"/> has joined the Shinobi Thieves (<c>14491-rebirth.mod</c>, the Thieves Guild): its rank there
    /// is above 0, as the faction's dialogue tests it (DC_FACTION_RANK; docs/game/factions-squads-towns.md "Faction rank").
    /// </summary>
    public bool ThievesGuildMember(int human) => Relations.RankOf(human, FactionIndex("14491-rebirth.mod")) > 0;

    /// <summary>
    /// The first faction, in load order, whose <c>squads</c> or <c>squad default</c> lists the squad template (<c>FUN_1402e7d10</c>), or -1. The map
    /// is built once.
    /// </summary>
    public int FactionOfTemplate(string templateId)
    {
        var map = LazyInitializer.EnsureInitialized(ref _templateFaction, () =>
        {
            var m = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int f = 0; f < Factions.Count; f++)
            {
                foreach (var link in Factions[f].Squads.Concat(Factions[f].SquadDefault)) m.TryAdd(link.Id, f);
            }

            return m;
        });
        return map.GetValueOrDefault(templateId, -1);
    }

    /// <summary>
    /// The spawn faction of a squad template (<c>FUN_1408fe6b0</c>): the template's own <c>faction</c> (Wildlife when it does not resolve); without
    /// one the owning town's (<paramref name="town"/>, when there is a town), else the first faction listing the template; failing those Wildlife.
    /// </summary>
    public int SpawnFactionOf(SquadTemplate template, int? town = null)
    {
        int f = template.Faction is { } named ? FactionIndex(named) : town ?? FactionOfTemplate(template.Id);
        return f >= 0 ? f : WildlifeFaction;
    }

    /// <summary>
    /// The factions the player knows once the factions are set up (<c>FUN_1406b40d0</c>; docs/game/factions-squads-towns.md "Factions met"): those
    /// the player faction's FACTION <c>relations</c> list names.
    /// </summary>
    public HashSet<int> KnownAtSetup() => PlayerFaction < 0 ? [] : [.. Factions[PlayerFaction].Relations.Keys.Select(FactionIndex).Where(f => f >= 0)];

    /// <summary>
    /// The factions a new game's player knows before the start-off's are added (<c>FUN_1409ef230</c>; docs/game/factions-squads-towns.md
    /// "Factions met"): the <c>known</c> list of the level data's GAMESTATE_FACTION of the player faction (the last when several name it),
    /// else <see cref="KnownAtSetup"/>.
    /// </summary>
    public HashSet<int> KnownAtNewGame() => _levelKnown is { } level ? [.. level] : KnownAtSetup();

    /// <summary>
    /// The level data's <c>known</c> factions of the player faction (null: none, see <see cref="KnownAtNewGame"/>).
    /// </summary>
    IReadOnlyList<int>? _levelKnown;

    /// <summary>
    /// The index of each faction id (the first when two share one).
    /// </summary>
    static Dictionary<string, int> BuildFactionIndex(IReadOnlyList<FactionData> factions)
    {
        var index = new Dictionary<string, int>(factions.Count, StringComparer.Ordinal);
        for (int i = 0; i < factions.Count; i++) index.TryAdd(factions[i].Id, i);
        return index;
    }

    /// <summary>
    /// The factory behind <see cref="Bodies"/>, made on first use.
    /// </summary>
    BodyFactory? _bodies;

    /// <summary>
    /// Makes the stats and medical states of the characters spawned (race data cached).
    /// </summary>
    public BodyFactory Bodies => LazyInitializer.EnsureInitialized(ref _bodies, () => new BodyFactory(Db) { Options = BodyOptions });

    /// <summary>
    /// The data behind <see cref="Combat"/>, made on first use.
    /// </summary>
    Meitou.Data.Gameplay.Combat.CombatDatabase? _combat;

    /// <summary>
    /// The weapon, armour and technique data of combat.
    /// </summary>
    public Meitou.Data.Gameplay.Combat.CombatDatabase Combat =>
        LazyInitializer.EnsureInitialized(ref _combat, () => Data.Gameplay.Combat.CombatDatabase.From(Db));

    /// <summary>
    /// The factory behind <see cref="Items"/>, made on first use.
    /// </summary>
    ItemFactory? _items;

    /// <summary>
    /// Makes item instances and the starting inventories (loadout and the CHARACTER's <c>inventory</c> list).
    /// </summary>
    public ItemFactory Items => LazyInitializer.EnsureInitialized(ref _items, () => new ItemFactory(Db, Bodies.Constants, () => Combat));

    /// <summary>
    /// The data behind <see cref="Ai"/>, made on first use.
    /// </summary>
    Meitou.Data.Gameplay.Ai.AiDatabase? _ai;

    /// <summary>
    /// The AI_TASK and AI_PACKAGE records with their inheritance resolved (<see cref="Ai.AiSystem"/>).
    /// </summary>
    public Meitou.Data.Gameplay.Ai.AiDatabase Ai => Volatile.Read(ref _ai)
        ?? LazyInitializer.EnsureInitialized(ref _ai, () => new Meitou.Data.Gameplay.Ai.AiDatabase(Db));

    /// <summary>
    /// The data behind <see cref="Surgeons"/>, made on first use.
    /// </summary>
    SurgeonDialogues? _surgeons;

    /// <summary>
    /// The plastic surgeons' editor lines and costs (<see cref="Meitou.Data.Characters.SurgeonDialogues"/>).
    /// </summary>
    public SurgeonDialogues Surgeons => LazyInitializer.EnsureInitialized(ref _surgeons, () => new SurgeonDialogues(Db));

    /// <summary>
    /// The data behind <see cref="Dialogue"/>, made on first use.
    /// </summary>
    Meitou.Data.Gameplay.Dialogue.DialogueDatabase? _dialogue;

    /// <summary>
    /// The dialogue trees, packages and word swaps (docs/game/dialogue.md).
    /// </summary>
    public Meitou.Data.Gameplay.Dialogue.DialogueDatabase Dialogue =>
        LazyInitializer.EnsureInitialized(ref _dialogue, () => new Meitou.Data.Gameplay.Dialogue.DialogueDatabase(Db));

    /// <summary>
    /// Makes the population data of <paramref name="db"/> for the towns of <paramref name="placements"/>.
    /// </summary>
    /// <param name="buildings">The towns' buildings by placement id (<see cref="TownBuildings.Build"/>), for the AI's homes; null: none.</param>
    /// <param name="townZones">The zones each town's level state lists, by placement id (<see cref="WorldLevelData.TownZones"/>), for discovery;
    /// null: none.</param>
    /// <param name="level">
    /// The merged level files (<see cref="WorldLevelData.Level"/>), for the player faction's state a new game starts from
    /// (<see cref="KnownAtNewGame"/>); null: none.
    /// </param>
    public static PopulationData Create(
        GameDatabase db, IEnumerable<TownPlacement> placements, IAppearanceSource? appearances = null, BodyOptions? bodyOptions = null,
        BiomeMap? biomes = null, IReadOnlyDictionary<string, List<TownBuilding>>? buildings = null, IEnumerable<RoadPath>? roads = null,
        IReadOnlyDictionary<string, List<ZoneCoordinate>>? townZones = null, GameDatabase? level = null)
    {
        var sites = new List<TownSite>();
        foreach (var p in placements)
        {
            if (db.Find(p.TownId) is not { Type: FcsRecordType.Town } record) continue;

            sites.Add(SiteOf(sites.Count, TownData.From(record), p, townZones?.GetValueOrDefault(p.InstanceId) ?? []) with
            {
                Buildings = buildings?.GetValueOrDefault(p.InstanceId) ?? [],
            });
        }

        var factions = FactionData.LoadAll(db);
        var byId = BuildFactionIndex(factions);
        int player = factions.FindIndex(f => f.Id == FactionData.PlayerId);
        var relations = FactionRelations.Build(factions);
        relations.PlayerFaction = player;
        return new PopulationData
        {
            Db = db,
            Sites = sites,
            Factions = factions,
            Appearances = appearances,
            Biomes = biomes,
            Roads = roads is null ? null : new RoadNetwork(roads),
            BodyOptions = bodyOptions ?? BodyOptions.Default,
            PlayerFaction = player,
            HasTownBuildings = buildings is not null,
            Relations = relations,
            SiteFactions = [.. sites.Select(s => s.Town.Faction is { } fid ? byId.GetValueOrDefault(fid, -1) : -1)],
            _levelKnown = LevelKnownOf(level, factions, player, byId),
        };
    }

    /// <summary>
    /// The town of <paramref name="placement"/> at <paramref name="index"/>, with the zones its level state lists and no buildings.
    /// </summary>
    static TownSite SiteOf(int index, TownData town, TownPlacement placement, IReadOnlyList<ZoneCoordinate> zones)
    {
        var zone = WorldLayout.ZoneOf(placement.Position.X, placement.Position.Z);
        return new TownSite(index, town, placement.Position, zone)
        {
            InstanceId = placement.InstanceId,
            StateId = placement.StateId,
            Coverage = town.Type != TownType.Nest ? CoverageOf(zone, zones) : [],
        };
    }

    /// <summary>
    /// The factions the player's GAMESTATE_FACTION of the level data knows (<see cref="KnownAtNewGame"/>), null when the level data names none.
    /// </summary>
    static IReadOnlyList<int>? LevelKnownOf(GameDatabase? level, IReadOnlyList<FactionData> factions, int player, Dictionary<string, int> byId)
    {
        if (player < 0) return null;

        string playerId = factions[player].Id;
        var states = level?.OfType(FcsRecordType.GamestateFaction) ?? [];
        if (states.LastOrDefault(s => s.GetString("gamedata stringID") == playerId) is not { } state) return null;

        return [.. state.GetReferences("known").Select(r => byId.GetValueOrDefault(r.TargetStringId, -1)).Where(f => f >= 0)];
    }

    /// <summary>
    /// The listed zones a town keeps: the first 6 inside the grid, none when one is more than 2 zones from its own (docs/game/ui-screens.md "Map").
    /// </summary>
    static IReadOnlyList<ZoneCoordinate> CoverageOf(ZoneCoordinate own, IReadOnlyList<ZoneCoordinate> listed)
    {
        var kept = new List<ZoneCoordinate>();
        foreach (var z in listed)
        {
            if (!z.IsInsideGrid) continue;
            if (Math.Abs(z.X - own.X) > 2 || Math.Abs(z.Y - own.Y) > 2) return [];

            kept.Add(z);
            if (kept.Count == 6) break;
        }

        return kept;
    }
}

/// <summary>
/// The population's settings: the new-game multipliers and the engine's choices of the residents, roaming squads, stand-ins and wild squads.
/// </summary>
public sealed class PopulationSettings
{
    /// <summary>
    /// The <c>Squad size multiplier</c> setting (factions-squads-towns.md section 9).
    /// </summary>
    public float SquadSizeMultiplier { get; set; } = 1;

    /// <summary>
    /// The <c>Fast zone hopping</c> setting: a ring of one more zone round each box the player's characters ask for (<c>FUN_140a0f640</c>'s flag,
    /// <b>Verified</b>; the camera's block is not ringed).
    /// </summary>
    public bool FastZoneHopping { get; set; }

    /// <summary>
    /// Game seconds a zone stays loaded after nothing asks for it. The original has three real-time countdowns whose lengths are Unknown
    /// (game-loop.md); this is an engine choice, long enough that walking back and forth over a zone edge never reloads.
    /// </summary>
    public float UnloadGraceSeconds { get; init; } = 60;

    /// <summary>
    /// Game seconds a town site stays loaded after its zones lapsed: 0, the original's rule (a town unloads with its zones, 4 to 6 s after the last
    /// request, docs/game/character-stats.md "Which zones are loaded"). Wild sites and roaming squads keep <see cref="UnloadGraceSeconds"/>.
    /// </summary>
    public float TownUnloadGraceSeconds { get; init; }

    /// <summary>
    /// Ticks between looks at the zones (engine choice: twice a game second).
    /// </summary>
    public int CheckEveryTicks { get; init; } = 15;

    /// <summary>
    /// Build the towns' characters on a background thread (the game) or inside the tick (tests).
    /// </summary>
    public bool Background { get; init; }

    /// <summary>
    /// Share of the town radius a resident squad may be placed within (engine choice: home buildings are Unknown).
    /// </summary>
    public float PlacementRadiusShare { get; init; } = 0.6f;

    // ---- roaming squads (6.4, 6.3) ----

    /// <summary>
    /// Ticks between looks at the roaming pools (engine choice: 2 game seconds, the original's area tick).
    /// </summary>
    public int RoamCheckTicks { get; init; } = 60;

    /// <summary>
    /// Share of a faction's <c>roaming population</c> a loaded town's roaming pool may hold, made from its <c>roaming squads</c> over time. 0, the
    /// original's: only nests call the pool spawner, a town never does (docs/game/factions-squads-towns.md "Off-screen world", Pool growth). A
    /// positive share is an engine extension that lets every loaded town with such a list draw its squads (0.7 is the nests' floor).
    /// </summary>
    public float RoamingShare { get; init; }

    /// <summary>
    /// The <c>Global population multiplier</c> setting.
    /// </summary>
    public float PopulationMultiplier { get; set; } = 1;

    /// <summary>
    /// Game seconds a loaded roaming squad stays loaded after its zone stopped being active (the original's 4 to 5 s countdown, 6.x of game-loop.md;
    /// engine choice 10).
    /// </summary>
    public float RoamUnloadGraceSeconds { get; init; } = 10;

    /// <summary>
    /// A roaming squad has reached a town within this distance of its centre.
    /// </summary>
    public float RoamArrivalRadius { get; init; } = 60;

    /// <summary>
    /// Seconds a roaming squad stays at a town it reached (engine choice).
    /// </summary>
    public float RoamWaitMin { get; init; } = 30;

    /// <summary>
    /// The most seconds a roaming squad stays at a town it reached (see <see cref="RoamWaitMin"/>).
    /// </summary>
    public float RoamWaitMax { get; init; } = 120;

    /// <summary>
    /// Stand-in speeds of the engine's travel stand-in (job NONE) in units per second: 25, or 90 when the way exceeds 25000 (the original's
    /// TRAVEL_TARGET_FAST numbers), capped at <see cref="PopulationSystem.StandInSpeedCap"/>.
    /// </summary>
    public float StandInSpeed { get; init; } = 25;

    /// <summary>
    /// The stand-in speed when the way exceeds <see cref="StandInFarDistance"/> (see <see cref="StandInSpeed"/>).
    /// </summary>
    public float StandInFarSpeed { get; init; } = 90;

    /// <summary>
    /// The way, in units, past which a stand-in goes at <see cref="StandInFarSpeed"/>.
    /// </summary>
    public float StandInFarDistance { get; init; } = 25000;

    // ---- the off-screen tier's Faithful / Meitou switches (docs/simulation.md "Off-screen tier"; the live values are the population system's) ----

    /// <summary>
    /// Meitou: a roaming squad keeps its characters off screen. Faithful: it is despawned on leaving, and a stand-in after 60 s, as the original.
    /// </summary>
    public bool KeepRoamers { get; init; } = true;

    /// <summary>
    /// Meitou: hostile stand-ins that meet fight it out by strength. Faithful: nothing happens off screen.
    /// </summary>
    public bool OffscreenFights { get; init; } = true;

    /// <summary>
    /// Meitou: a squad coming back catches up its healing for the time away. Faithful: it comes back as it left.
    /// </summary>
    public bool OffscreenHealing { get; init; } = true;

    /// <summary>
    /// Meitou: a campaign's <c>inherits from</c> ancestors count once. Faithful: twice, as the original applies them (doubled squad weights and
    /// follow-up chances).
    /// </summary>
    public bool CampaignAncestorsOnce { get; init; } = true;

    /// <summary>
    /// Fixes option: a loaded campaign takes its phase, fight, arrival, announcement and carry clocks from Meitou's WAR_SAVESTATE keys. Off: they are
    /// ignored and each clock starts as the original's after a load (the phase at the load's hour, the rest not started); they are written either way.
    /// </summary>
    public bool KeepCampaignClocks { get; init; } = true;

    /// <summary>
    /// Meitou: a wild site keeps its squads' characters while it is unloaded and makes the same ones again. Faithful: they are dropped (and a save's
    /// wild platoon despawned on leaving), as the original.
    /// </summary>
    public bool KeepWild { get; init; } = true;

    /// <summary>
    /// Meitou: a town's residents back from at least <see cref="PopulationSystem.ScheduleAfterHours"/> unloaded are where their schedule puts them
    /// now (in bed at night, at the counter, at their node or seat). Faithful: where they stood when the town unloaded, as the original, which runs
    /// nothing for them off screen.
    /// </summary>
    public bool ResidentSchedule { get; init; } = true;

    /// <summary>
    /// Meitou: a squad that unloads splits off each member lying knocked out inside the loaded zones, as it does a carried one, so a guard carried
    /// off and put down stays (#1085). Faithful: he goes with his squad once out of view, as the original.
    /// </summary>
    public bool KeepDowned { get; init; } = true;

    /// <summary>
    /// Meitou: a town that is not loaded takes its <c>override town</c> at the next look once one qualifies (<see cref="TownOverrides"/>).
    /// Faithful: only when its zone loads, as the original.
    /// </summary>
    public bool OffscreenOverrides { get; init; } = true;

    // ---- faction campaigns (docs/game/factions-squads-towns.md "Campaigns") ----

    /// <summary>
    /// The original's <c>raidFrequencyMult</c> (settings.cfg, "Town raid events: frequency" 0.25 to 3; default 1): times the roll chance.
    /// </summary>
    public float RaidFrequencyMult { get; set; } = 1;

    /// <summary>
    /// The original's <c>raidSizeMult</c> ("Town raid events: size" 0.25 to 4; default 1): times <c>num forces</c>.
    /// </summary>
    public float RaidSizeMult { get; set; } = 1;

    // ---- the wild: homeless squads and nests (6.2, 6.3) ----

    /// <summary>
    /// The new game's <i>Number of nests multiplier</i> (slider 0.5 to 4; its default is <b>Unknown</b>, 1 here).
    /// </summary>
    public float NestsMultiplier { get; init; } = 1;

    /// <summary>
    /// Radius a homeless squad wanders in round the spot it was made (engine choice: the original's AI packages are not decoded).
    /// </summary>
    public float HomelessHomeRadius { get; init; } = 300;

    /// <summary>
    /// Least distance of a homeless squad's spot from a player character (6.2, Observed: 1382.4 from the view position).
    /// </summary>
    public float HomelessPlayerDistance { get; init; } = 1382.4f;

    /// <summary>
    /// Least distance of a nest squad's spot from a player character (6.3: sqrt(1250) = 35.4 from the view point; 36 as the roaming pools use).
    /// </summary>
    public float NestPlayerDistance { get; init; } = 36;

    /// <summary>
    /// Share of a nest's <c>nest resident population</c> its roaming pool fills (6.3, Observed: floor(0.7 N)).
    /// </summary>
    public float NestShare { get; init; } = 0.7f;
}

/// <summary>
/// Where a town's residents are in their life.
/// </summary>
public enum SiteStatus
{
    /// <summary>
    /// Its residents are not in the world.
    /// </summary>
    Unloaded,
    /// <summary>
    /// Its residents are being made (on the background thread when enabled).
    /// </summary>
    Loading,
    /// <summary>
    /// Its residents are in the world.
    /// </summary>
    Loaded
}
