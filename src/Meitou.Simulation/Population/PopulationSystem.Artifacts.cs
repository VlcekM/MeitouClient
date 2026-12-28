using System.Globalization;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Economy;
using Meitou.Data.World;
using Meitou.Simulation.Items;

namespace Meitou.Simulation.Population;

/// <summary>
/// The towns' artifacts (docs/game/economy.md "Artifacts"): each town's list, made for a new game (<see cref="Artifacts.Plan"/>) or read from a
/// loaded save's town states, and given out into the town's buildings when it makes its residents.
/// </summary>
public sealed partial class PopulationSystem
{
    /// <summary>
    /// Each site's artifacts still to be given out (null until <see cref="EnsureArtifacts"/>).
    /// </summary>
    List<ArtifactStack>[]? _townArtifacts;

    /// <summary>
    /// The price constants the artifacts' values are reckoned with, read on first use.
    /// </summary>
    PriceConstants? _prices;

    /// <summary>
    /// The artifacts still to be given out at <paramref name="site"/>: empty once given, or for none.
    /// </summary>
    public IReadOnlyList<ArtifactStack> ArtifactsOf(World world, int site)
    {
        EnsureArtifacts(world);
        return (uint)site < (uint)_townArtifacts!.Length ? _townArtifacts[site] : [];
    }

    /// <summary>
    /// The lists, once: a loaded save's town states, else (a new game) the towns' share of the data's artifacts.
    /// </summary>
    void EnsureArtifacts(World world)
    {
        if (_townArtifacts is not null) return;

        _townArtifacts = new List<ArtifactStack>[_data.Sites.Count];
        for (int i = 0; i < _townArtifacts.Length; i++) _townArtifacts[i] = [];
        if (world.Saved is { } saved)
        {
            foreach (var site in _data.Sites)
            {
                if (site.InstanceId.Length > 0 && saved.TownStates.TryGetValue(site.InstanceId, out var state))
                    _townArtifacts[site.Index] = ReadArtifacts(state, _data.Db);
            }

            return;
        }

        foreach (var (site, list) in PlanArtifacts(_data)) _townArtifacts[site] = list;
    }

    /// <summary>
    /// The data's artifacts shared among the placed towns, by site index.
    /// </summary>
    internal static Dictionary<int, List<ArtifactStack>> PlanArtifacts(PopulationData data) =>
        Artifacts.Plan(data.Db, data.Sites.Select(s => new ArtifactTown(s.Index, s.Record, s.Position)));

    /// <summary>
    /// The GAMESTATE_TOWN keys of a town's artifact list: the entry count and each entry's key prefix.
    /// </summary>
    const string ArtifactCountKey = "artifacts count", ArtifactPrefix = "artifact_";

    /// <summary>
    /// The key of field <paramref name="field"/> of artifact entry <paramref name="k"/>.
    /// </summary>
    static string Key(int k, string field) => ArtifactPrefix + k.ToString(CultureInfo.InvariantCulture) + "_" + field;

    /// <summary>
    /// A town state's list (<c>artifacts count</c>, <c>artifact_&lt;k&gt;_itm/mat/man/lvl/qty</c>): the entries whose item the data has; a part it
    /// lacks is none.
    /// </summary>
    internal static List<ArtifactStack> ReadArtifacts(FcsRecord state, GameDatabase db)
    {
        var list = new List<ArtifactStack>();
        int count = state.Ints.GetValueOrDefault(ArtifactCountKey);
        for (int k = 0; k < count; k++)
        {
            string item = state.Strings.GetValueOrDefault(Key(k, "itm"), "");
            if (db.Find(item) is null) continue;

            string Part(string field) => state.Strings.GetValueOrDefault(Key(k, field), "") is var id && db.Find(id) is not null ? id : "";
            list.Add(new ArtifactStack(
                item, Part("mat"), Part("man"), state.Ints.GetValueOrDefault(Key(k, "lvl")), state.Ints.GetValueOrDefault(Key(k, "qty"))));
        }

        return list;
    }

    /// <summary>
    /// Writes <paramref name="list"/> as the town state's list, replacing the one it had.
    /// </summary>
    internal static void WriteArtifacts(FcsRecord state, IReadOnlyList<ArtifactStack> list)
    {
        foreach (var key in state.Strings.Keys.Where(k => k.StartsWith(ArtifactPrefix, StringComparison.Ordinal)).ToList())
            state.Strings.Remove(key);

        foreach (var key in state.Ints.Keys.Where(k => k.StartsWith(ArtifactPrefix, StringComparison.Ordinal)).ToList())
            state.Ints.Remove(key);

        state.Ints[ArtifactCountKey] = list.Count;
        for (int k = 0; k < list.Count; k++)
        {
            var s = list[k];
            state.Strings[Key(k, "itm")] = s.Item;
            state.Strings[Key(k, "mat")] = s.Part1;
            state.Strings[Key(k, "man")] = s.Part2;
            state.Ints[Key(k, "lvl")] = s.Level;
            state.Ints[Key(k, "qty")] = s.Units;
        }
    }

    /// <summary>
    /// An artifact made for the distribution: its value and the item.
    /// </summary>
    readonly record struct MadeArtifact(uint Value, ItemInstance Item);

    /// <summary>
    /// Gives a town's artifacts out into the buildings it housed residents in, as the original's distribution (docs/game/economy.md "Artifacts"); a
    /// town with no building that takes them keeps its list. Engine choices: ties and the buildings' turns follow the town's building order, the
    /// candidates are those Meitou housed a template in, and what goes to a building whose interior the level data does not name (the original
    /// generates one, Meitou has none) is lost.
    /// </summary>
    void GiveArtifacts(World world, BuiltTown town)
    {
        EnsureArtifacts(world);
        var list = _townArtifacts![town.Site];
        if (list.Count == 0 || town.Homes.Count == 0) return;

        if (_data.FactionOfSite(town.Site) is >= 0 and var owner && _data.IsPlayerFaction(world, owner))
            return;

        var site = _data.Sites[town.Site];
        var templateOf = new Dictionary<TownBuilding, SquadTemplate>(ReferenceEqualityComparer.Instance);
        foreach (var (b, t) in town.Homes) templateOf.TryAdd(b, t);
        var (itemHomes, gearHomes) = ArtifactHomes(world, site, templateOf.GetValueOrDefault);
        if (itemHomes.Count == 0 && gearHomes.Count == 0) return;

        var (items, gear) = MakeArtifacts(list);
        list.Clear();

        var rng = new BoostRandom(Artifacts.Seed);
        var given = new Dictionary<TownBuilding, List<MadeArtifact>>(ReferenceEqualityComparer.Instance);
        ShareOut(items, itemHomes, rng, given);
        ShareOut(gear, gearHomes, rng, given);
        PlaceInBoxes(world, town.Site, site, given, rng);
    }

    /// <summary>
    /// The buildings of a town that take item and gear artifacts, the first worth most first: those with a template
    /// (<paramref name="templateOf"/>: the one Meitou housed there), that are furnished and not the player's.
    /// </summary>
    (List<(uint Base, TownBuilding Building)> Items, List<(uint Base, TownBuilding Building)> Gear) ArtifactHomes(World world, TownSite site,
        Func<TownBuilding, SquadTemplate?> templateOf)
    {
        int player = _data.PlayerFactionOf(world);
        string? playerId = player >= 0 && player < _data.Factions.Count ? _data.FactionRecord(player).Id : null;
        var itemHomes = new List<(uint Base, TownBuilding Building)>();
        var gearHomes = new List<(uint Base, TownBuilding Building)>();
        foreach (var b in site.Buildings)
        {
            bool keptOut = _data.KeepsResidentsOut(world, site.Index, b.Key);
            if (!b.Furnished || playerId is not null && b.OwnerFactionId == playerId || keptOut || templateOf(b) is not { } t) continue;

            if (t.ItemArtifactsBaseValue != 0) itemHomes.Add(((uint)t.ItemArtifactsBaseValue, b));
            if (t.GearArtifactsBaseValue != 0) gearHomes.Add(((uint)t.GearArtifactsBaseValue, b));
        }

        itemHomes = [.. itemHomes.OrderByDescending(h => h.Base)];
        gearHomes = [.. gearHomes.OrderByDescending(h => h.Base)];
        return (itemHomes, gearHomes);
    }

    /// <summary>
    /// Makes one artifact per unit of each entry of the town's list, the item ones and the gear ones apart.
    /// </summary>
    (List<MadeArtifact> Items, List<MadeArtifact> Gear) MakeArtifacts(List<ArtifactStack> list)
    {
        _prices ??= PriceConstants.FromDatabase(_data.Db);
        var items = new List<MadeArtifact>();
        var gear = new List<MadeArtifact>();
        foreach (var s in list)
        {
            uint value = (uint)Artifacts.ValueOf(_data.Db, s, _prices);
            for (int u = 0; u < s.Units; u++)
            {
                if (MakeArtifact(s) is { } item) (item.Type == FcsRecordType.Item ? items : gear).Add(new MadeArtifact(value, item));
            }
        }

        return (items, gear);
    }

    /// <summary>
    /// Each artifact to a building drawn among the first ones worth at least as much; with none it is lost.
    /// </summary>
    static void ShareOut(List<MadeArtifact> made, List<(uint Base, TownBuilding Building)> homes, BoostRandom rng,
        Dictionary<TownBuilding, List<MadeArtifact>> given)
    {
        foreach (var entry in made.OrderByDescending(m => m.Value))
        {
            int worth = homes.FindIndex(h => entry.Value > h.Base);
            int last = (worth < 0 ? homes.Count : worth) - 1;
            if (last < 0) continue;

            var home = homes[rng.UniformInt(0, last)].Building;
            (given.TryGetValue(home, out var mine) ? mine : given[home] = []).Add(entry);
        }
    }

    /// <summary>
    /// Within each building that was given artifacts: its stock containers emptied, strongest lock first; each item into one of the first 1, 2, 4...
    /// drawn, else the others in a shuffled order; the containers that hold something are locked. Each artifact put in a box is told to the
    /// item-created observers with its box and town <paramref name="town"/>.
    /// </summary>
    void PlaceInBoxes(World world, int town, TownSite site, Dictionary<TownBuilding, List<MadeArtifact>> given, BoostRandom rng)
    {
        var shuffler = rng.Clone();
        foreach (var b in site.Buildings)
        {
            if (!given.TryGetValue(b, out var mine)) continue;

            var boxes = StockBoxes(world, b, empty: true);
            if (boxes.Count == 0) continue;

            foreach (var (item, box) in PutInBoxes(boxes, mine, rng, shuffler))
                ItemCreatedObservers.ReportLoot(world, item, ItemCreatedPlace.Container, box.Id, town);

            LockFilledBoxes(world, boxes);
        }
    }

    /// <summary>
    /// The building's stock containers, strongest lock first; emptied when <paramref name="empty"/> (the distribution's clear, which spares
    /// nothing).
    /// </summary>
    List<(int Lock, Locks.Fixture Box)> StockBoxes(World world, TownBuilding b, bool empty)
    {
        var boxes = new List<(int Lock, Locks.Fixture Box)>();
        foreach (var f in b.Fixtures)
        {
            if (f.HoldsShopStock && world.Fixtures.Find(f.Id) is { Contents: { } grid } box)
            {
                if (empty) grid.Items.Clear();
                boxes.Add((box.Lock?.Level ?? 0, box));
            }
        }

        return [.. boxes.OrderByDescending(x => x.Lock)];
    }

    /// <summary>
    /// Puts each artifact into a box: a drawn one among the first ones, else one of the others in a shuffled order. Returns the artifacts placed,
    /// each with its box.
    /// </summary>
    List<(ItemInstance Item, Locks.Fixture Box)> PutInBoxes(List<(int Lock, Locks.Fixture Box)> boxes, List<MadeArtifact> mine,
        BoostRandom rng, BoostRandom shuffler)
    {
        var placed = new List<(ItemInstance, Locks.Fixture)>();
        int limit = 1;
        foreach (var made in mine.OrderByDescending(m => m.Value))
        {
            int pick = rng.UniformInt(0, limit - 1);
            if (PutInBox(boxes[pick].Box, made.Item)) placed.Add((made.Item, boxes[pick].Box));
            else if (OtherBox(boxes, pick, made.Item, shuffler) is { } other) placed.Add((made.Item, other));

            limit = Math.Min(limit * 2, boxes.Count);
        }

        return placed;
    }

    /// <summary>
    /// The box <paramref name="item"/> went into when the drawn one (<paramref name="pick"/>) did not take it: the others in a shuffled order; null when
    /// none took it.
    /// </summary>
    Locks.Fixture? OtherBox(List<(int Lock, Locks.Fixture Box)> boxes, int pick, ItemInstance item, BoostRandom shuffler)
    {
        var order = Enumerable.Range(0, boxes.Count).ToList();
        shuffler.Shuffle(order);
        foreach (int k in order)
        {
            if (k != pick && PutInBox(boxes[k].Box, item)) return boxes[k].Box;
        }

        return null;
    }

    /// <summary>
    /// Puts the item in a box that takes it (<see cref="ContainerAccess.Takes"/>) and has room; false when it does not.
    /// </summary>
    bool PutInBox(Locks.Fixture box, ItemInstance item) =>
        ContainerAccess.Takes(_data.Db, box, item) && box.Contents!.AddTo("main", item);

    /// <summary>
    /// Locks the containers that hold something.
    /// </summary>
    static void LockFilledBoxes(World world, List<(int Lock, Locks.Fixture Box)> boxes)
    {
        foreach (var (_, box) in boxes)
        {
            if (box.Contents!.Items.Count > 0 && box.Lock is { } l)
            {
                l.Locked = true;
                world.Fixtures.Touch(box);
            }
        }
    }

    /// <summary>
    /// One unit of an entry as an item flagged unique: armour at its level as quality, a weapon of its maker and model, a crossbow or limb at
    /// its level.
    /// </summary>
    ItemInstance? MakeArtifact(ArtifactStack s)
    {
        if (_data.Db.Find(s.Item) is not { } record || _data.Items.Create(s.Item, 1, record.Type == FcsRecordType.Armour ? s.Level : 0) is not { } item)
            return null;

        if (record.Type == FcsRecordType.Weapon)
        {
            item.CompanyId = s.Part2;
            item.MaterialId = s.Part1;
            item.Level = s.Level;
        }
        else if (record.Type is FcsRecordType.Crossbow or FcsRecordType.LimbReplacement)
        {
            item.Level = s.Level;
        }

        item.Unique = true;
        return item;
    }

    /// <summary>
    /// The towns' share of the data's artifacts as a new game gives them out (<see cref="PlanArtifacts"/>), made on first use: what the server's
    /// unique respawn holds each town's containers against (<see cref="Trading.UniqueRespawn"/>).
    /// </summary>
    Dictionary<int, List<ArtifactStack>>? _artifactPlan;

    /// <summary>
    /// The artifacts town <paramref name="site"/> was given in a new game; none while its own list is still to be given out, or for a town
    /// that got none.
    /// </summary>
    internal IReadOnlyList<ArtifactStack> GivenArtifacts(World world, int site)
    {
        if (ArtifactsOf(world, site).Count > 0) return [];

        _artifactPlan ??= PlanArtifacts(_data);
        return _artifactPlan.TryGetValue(site, out var list) ? list : [];
    }

    /// <summary>
    /// The server's unique respawn puts one unit of a town's artifact back (<see cref="Trading.UniqueRespawn"/>): made as the distribution makes
    /// it, for a building drawn by <paramref name="roll"/> among the first ones worth at least as much (the buildings by the template each
    /// is a home of now, <see cref="Locks.FixtureRegistry.HomeTemplate"/>), into its first stock container, strongest lock first, that takes
    /// it; nothing is cleared, and the container is locked. False when no building or container takes it: the unit is not made.
    /// </summary>
    internal bool PutBackArtifact(World world, int site, ArtifactStack s, ulong roll, Func<string, bool>? blocked = null)
    {
        if (MakeArtifact(s) is not { } item) return false;

        _prices ??= PriceConstants.FromDatabase(_data.Db);
        uint value = (uint)Artifacts.ValueOf(_data.Db, s, _prices);
        var town = _data.Sites[site];
        var (itemHomes, gearHomes) = ArtifactHomes(world, town, b => TemplateHoused(world, site, b));
        var homes = item.Type == FcsRecordType.Item ? itemHomes : gearHomes;
        int worth = homes.FindIndex(h => value > h.Base);
        int last = (worth < 0 ? homes.Count : worth) - 1;
        if (last < 0) return false;

        var target = homes[(int)(roll % (ulong)(last + 1))].Building;
        if (blocked?.Invoke(target.Key) == true) return false;

        var boxes = StockBoxes(world, target, empty: false);
        int taken = boxes.FindIndex(x => PutInBox(x.Box, item));
        if (taken < 0) return false;

        ItemCreatedObservers.ReportLoot(world, item, ItemCreatedPlace.Container, boxes[taken].Box.Id, site);
        LockFilledBoxes(world, boxes);
        return true;
    }

    /// <summary>
    /// The squad template a building of town <paramref name="site"/> is the home of now (<see cref="Locks.FixtureRegistry.HomeTemplate"/>); null
    /// when it names none the data has.
    /// </summary>
    SquadTemplate? TemplateHoused(World world, int site, TownBuilding b) =>
        _data.Db.Find(world.Fixtures.HomeTemplate(_data, site, b)) is { } r && Factions.SquadFactory.IsTemplate(r) ? SquadTemplate.From(r) : null;

    /// <summary>
    /// The lists while any town has artifacts left (so worlds without hash as before).
    /// </summary>
    void HashArtifacts(ref StateHasher h)
    {
        if (_townArtifacts is null || _townArtifacts.All(l => l.Count == 0)) return;

        for (int site = 0; site < _townArtifacts.Length; site++)
        {
            if (_townArtifacts[site].Count == 0) continue;

            h.Add(site);
            h.Add(_townArtifacts[site].Count);
            foreach (var s in _townArtifacts[site])
            {
                h.Add(Rng.StableHash(s.Item));
                h.Add(Rng.StableHash(s.Part1));
                h.Add(Rng.StableHash(s.Part2));
                h.Add(s.Level);
                h.Add(s.Units);
            }
        }
    }
}
