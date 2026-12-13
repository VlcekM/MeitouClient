using System.Globalization;
using Meitou.Content;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Economy;
using Meitou.Data.Save;
using Meitou.Simulation.Items;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Trading;

/// <summary>
/// Meitou's lost blueprint recovery (docs/game/loot-recovery.md; not in the original), a per-save option, off by default: an ordinary blueprint a
/// one-time loot site placed (<see cref="TradeSystem.StockEmptyHome"/>) gets one replacement in the container it was placed in, a delay after its
/// last copy anywhere was destroyed. Taking, hiding or selling a copy never earns one; learning it ends recovery for that research (unless
/// <see cref="World.LearnInPlace"/>). Placements are recorded even while the option is off; a world whose tracking did not run since it was made
/// (an older save) never restores anything.
/// </summary>
public sealed class LootRecovery
{
    #region Options and register

    /// <summary>
    /// The delay a new world starts with, in game days.
    /// </summary>
    public const float DefaultDelayDays = 7;

    /// <summary>
    /// The shortest and longest delay the option takes, in game days.
    /// </summary>
    public const float MinDelayDays = 1, MaxDelayDays = 60;

    /// <summary>
    /// The item mark a tracked copy carries its id under (<see cref="ItemTags"/>): no mod id starts with <c>#</c>
    /// (<see cref="CodeModManifest.IsValidId"/>), so no mod's mark takes its place.
    /// </summary>
    const string CopyMark = "#loot";

    /// <summary>
    /// The id the next tracked copy gets.
    /// </summary>
    ulong _nextCopy = 1;

    /// <summary>
    /// The tracked copies alive, by id: the research each teaches and whether it was sold.
    /// </summary>
    readonly Dictionary<ulong, TrackedCopy> _copies = [];

    /// <summary>
    /// The research entries by research id, in ordinal order so every pass is the same on every run.
    /// </summary>
    readonly SortedDictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    /// <summary>
    /// The option as the settings last set it; <see cref="Step"/> applies a change on the simulation's thread.
    /// </summary>
    volatile bool _wanted;

    /// <summary>
    /// The option as the simulation applies it.
    /// </summary>
    bool _enabled;

    /// <summary>
    /// A tracked copy: the research it teaches and whether it was ever sold to a shop.
    /// </summary>
    sealed class TrackedCopy(string research)
    {
        /// <summary>
        /// The research the copy teaches.
        /// </summary>
        public string Research { get; } = research;

        /// <summary>
        /// Sold to a shop once: its destruction never starts a timer.
        /// </summary>
        public bool Sold { get; set; }
    }

    /// <summary>
    /// One research's recovery: the sites that placed it, whether its one replacement is spent or recovery retired, and when a replacement is due.
    /// </summary>
    sealed class Entry
    {
        /// <summary>
        /// The sites that placed the research, in the order they did.
        /// </summary>
        public List<SaveLootRecovery.Site> Sites { get; } = [];

        /// <summary>
        /// The one replacement per research and save is made.
        /// </summary>
        public bool Spent { get; set; }

        /// <summary>
        /// Recovery ended for good: the research was learned, or none of its sites is usable any more.
        /// </summary>
        public bool Retired { get; set; }

        /// <summary>
        /// The game hour the replacement is due (null: none pending).
        /// </summary>
        public double? Due { get; set; }

        /// <summary>
        /// Whether a destroyed copy may start a timer.
        /// </summary>
        public bool Waits => !Spent && !Retired && Due is null;
    }

    /// <summary>
    /// The per-save option (off by default): replacements are made. Turning it off clears the pending timers; turning it on again starts none for
    /// copies destroyed meanwhile. Settable from any thread.
    /// </summary>
    public bool Enabled
    {
        get => _wanted;
        set => _wanted = value;
    }

    /// <summary>
    /// The delay between the last copy's destruction and its replacement, in game days (<see cref="MinDelayDays"/> to <see cref="MaxDelayDays"/>).
    /// A change applies to timers started from then on.
    /// </summary>
    public float DelayDays
    {
        get;
        set => field = float.IsFinite(value) ? Math.Clamp(value, MinDelayDays, MaxDelayDays) : DefaultDelayDays;
    } = DefaultDelayDays;

    /// <summary>
    /// Tracking has run since the world was made: false for a world loaded from a save without the recovery file, which never restores anything
    /// (origins are never guessed).
    /// </summary>
    public bool Complete { get; private set; } = true;

    #endregion

    #region Recording and events

    /// <summary>
    /// The research ids a tracked, unsold copy of left the world since the last <see cref="Step"/>.
    /// </summary>
    readonly SortedSet<string> _gone = new(StringComparer.Ordinal);

    /// <summary>
    /// A one-time loot site's first fill of the home <paramref name="home"/> was placed in <paramref name="usable"/>: each ordinary blueprint among
    /// its units (not a special item, not unique) that landed in a container and that one of the site's vendor lists <paramref name="links"/> lists
    /// is recorded with that container, list and the container's owner (<see cref="RecordPlaced"/>). Recorded whether the option is on or not.
    /// </summary>
    internal void RecordFill(GameDatabase db, string home, IReadOnlyList<RecordLink> links, List<StockBox> usable, ShopFill fill)
    {
        foreach (var unit in fill.Units)
        {
            if (unit.Type != FcsRecordType.Blueprint || unit.Unique || db.Find(unit.CompanyId) is not { Type: FcsRecordType.Research }) continue;
            if (usable.Find(b => b.Grid.Items.Contains(unit))?.Fixture is not { } fixture) continue;
            if (ListOf(db, links, unit.CompanyId) is not { } list) continue;

            RecordPlaced(unit, unit.CompanyId, new SaveLootRecovery.Site(home, fixture.Id, list, fixture.Owner));
        }
    }

    /// <summary>
    /// The first of <paramref name="links"/> that lists <paramref name="research"/> (null: none, the blueprint did not come from a vendor list).
    /// </summary>
    static string? ListOf(GameDatabase db, IReadOnlyList<RecordLink> links, string research)
    {
        foreach (var link in links)
            if (ListHolds(db, link.Id, research)) return link.Id;

        return null;
    }

    /// <summary>
    /// A one-time loot site placed <paramref name="item"/>, a blueprint of <paramref name="research"/>, in the container of
    /// <paramref name="site"/>: the copy is marked with a new id and the site noted for the research.
    /// </summary>
    internal void RecordPlaced(ItemInstance item, string research, SaveLootRecovery.Site site)
    {
        Track(item, research);

        if (!_entries.TryGetValue(research, out var entry)) _entries[research] = entry = new Entry();
        if (!entry.Sites.Contains(site)) entry.Sites.Add(site);
    }

    /// <summary>
    /// Every tracked copy in <paramref name="item"/> and the bags in it left the world for good: a timer may start for its research at the next
    /// <see cref="Step"/>, once the tick's moves are settled.
    /// </summary>
    internal void NoteGone(ItemInstance item)
    {
        Gone(item);
        if (item.Contents is { } bag) NoteGone(bag);
    }

    /// <summary>
    /// <see cref="NoteGone(ItemInstance)"/> for everything in <paramref name="inventory"/> (nothing for none).
    /// </summary>
    internal void NoteGone(Inventory? inventory)
    {
        if (inventory is null || _copies.Count == 0) return;

        foreach (var item in inventory.All()) Gone(item);
    }

    /// <summary>
    /// A shop's fill clears <paramref name="inventory"/> but its unique items: the others go (<see cref="NoteGone(ItemInstance)"/>).
    /// </summary>
    internal void NoteCleared(Inventory inventory)
    {
        foreach (var item in inventory.Items)
            if (!item.Unique) NoteGone(item);
    }

    /// <summary>
    /// The character <paramref name="id"/> leaves the world for good with what it carries (a corpse that decays or is disposed of, one eaten, a
    /// squad despawned).
    /// </summary>
    internal void NoteGone(World world, CharacterId id)
    {
        if (world.Characters.TryResolveNext(id, out int slot)) NoteGone(world.Characters.Cold(slot)?.Inventory);
    }

    /// <summary>
    /// A save's character that was never made in the world is dropped with the items its record holds, bags included.
    /// </summary>
    internal void NoteGone(IEnumerable<SaveItem> items)
    {
        if (_copies.Count == 0) return;

        foreach (var i in items)
        {
            if (CopyOf(i.ModTag) is { } id) Forget(id);
            if (i.Contents is { } inner) NoteGone(inner);
        }
    }

    /// <summary>
    /// A copy was sold to a shop: its destruction never starts a timer, even after the shop clears it.
    /// </summary>
    internal void NoteSold(ItemInstance item)
    {
        if (CopyOf(item) is { } id && _copies.TryGetValue(id, out var copy)) copy.Sold = true;
    }

    /// <summary>
    /// A blueprint was read and used up (<see cref="Production.ProductionSystem.Learn(World, Player.PlayerFaction, string)"/>): its copy leaves the
    /// register without counting as destroyed.
    /// </summary>
    internal void NoteUsedUp(ItemInstance item)
    {
        if (CopyOf(item) is { } id) _copies.Remove(id);
    }

    /// <summary>
    /// A faction learned <paramref name="research"/> from a blueprint: recovery ends for it for good, unless reading leaves blueprints in place
    /// (<see cref="World.LearnInPlace"/>), where one faction's reading never ends it for the others.
    /// </summary>
    internal void NoteLearned(World world, string research)
    {
        if (world.LearnInPlace || !_entries.TryGetValue(research, out var entry)) return;

        entry.Retired = true;
        entry.Due = null;
    }

    /// <summary>
    /// A tracked copy's id (null: an item no site placed).
    /// </summary>
    static ulong? CopyOf(ItemInstance item) => CopyOf(item.Tags);

    /// <summary>
    /// The copy id stored marks <paramref name="tags"/> hold (null: none).
    /// </summary>
    static ulong? CopyOf(string tags) =>
        tags.Length > 0 && ulong.TryParse(ItemTags.Of(tags, CopyMark), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong id)
            ? id
            : null;

    /// <summary>
    /// Marks <paramref name="item"/> with a new copy id and registers it.
    /// </summary>
    void Track(ItemInstance item, string research)
    {
        ulong id = _nextCopy++;
        item.Tags = ItemTags.With(item.Tags, CopyMark, id.ToString("x", CultureInfo.InvariantCulture));
        _copies[id] = new TrackedCopy(research);
    }

    /// <summary>
    /// One item left the world: its copy leaves the register, and an unsold one queues its research for a timer.
    /// </summary>
    void Gone(ItemInstance item)
    {
        if (CopyOf(item) is { } id) Forget(id);
    }

    /// <summary>
    /// Copy <paramref name="id"/> left the world: it leaves the register, and when unsold its research waits for a timer.
    /// </summary>
    void Forget(ulong id)
    {
        if (_copies.Remove(id, out var copy) && !copy.Sold) _gone.Add(copy.Research);
    }

    #endregion

    #region Timers and restoring

    /// <summary>
    /// The earliest game hour a pending replacement is due or a blocked one is tried again (infinity: none).
    /// </summary>
    double _nextCheck = double.PositiveInfinity;

    /// <summary>
    /// How long a due replacement that found no room or no loaded container waits before it is tried again, in game hours.
    /// </summary>
    const double RetryHours = 1;

    /// <summary>
    /// Once a tick, after the tick's moves: applies an option change, starts the timers of research whose last copy went, and restores what is due.
    /// </summary>
    internal void Step(World world, PopulationData data)
    {
        ApplyOption();
        StartTimers(world);
        if (_enabled && world.GameHours >= _nextCheck) RestoreDue(world, data);
    }

    /// <summary>
    /// Takes the option as the settings set it; turned off, every pending timer is cleared.
    /// </summary>
    void ApplyOption()
    {
        bool wanted = _wanted;
        if (wanted == _enabled) return;

        _enabled = wanted;
        if (wanted) return;

        foreach (var entry in _entries.Values) entry.Due = null;
        _nextCheck = double.PositiveInfinity;
    }

    /// <summary>
    /// Starts the timer of each research a tracked copy of went this tick when no copy of it is left anywhere (<see cref="BlueprintCensus"/>); the
    /// option off or the tracking incomplete starts none, and none is made up later.
    /// </summary>
    void StartTimers(World world)
    {
        if (_gone.Count == 0) return;

        foreach (string research in _gone)
        {
            if (!_enabled || !Complete || !_entries.TryGetValue(research, out var entry) || !entry.Waits) continue;
            if (BlueprintCensus.Count(world, research) > 0) continue;

            entry.Due = world.GameHours + DelayDays * 24;
            _nextCheck = Math.Min(_nextCheck, entry.Due.Value);
        }

        _gone.Clear();
    }

    /// <summary>
    /// Every replacement due: a copy found anywhere cancels it; else it is put in its site's container, or waits when the container is not loaded
    /// yet or has no room; with no usable site left its research retires.
    /// </summary>
    void RestoreDue(World world, PopulationData data)
    {
        _nextCheck = double.PositiveInfinity;
        foreach (var (research, entry) in _entries)
        {
            if (entry.Due is not { } due) continue;

            if (due <= world.GameHours) Resolve(world, data, research, entry);
            if (entry.Due is { } next) _nextCheck = Math.Min(_nextCheck, Math.Max(next, world.GameHours + RetryHours));
        }
    }

    /// <summary>
    /// One due replacement (see <see cref="RestoreDue"/>).
    /// </summary>
    void Resolve(World world, PopulationData data, string research, Entry entry)
    {
        if (BlueprintCensus.Count(world, research) > 0)
        {
            entry.Due = null;
            return;
        }

        switch (Restore(world, data, research, entry))
        {
            case Outcome.Restored:
                entry.Spent = true;
                entry.Due = null;
                break;
            case Outcome.NoSite:
                entry.Retired = true;
                entry.Due = null;
                break;
        }
    }

    /// <summary>
    /// What a restore came to.
    /// </summary>
    enum Outcome
    {
        /// <summary>
        /// The copy is in its container.
        /// </summary>
        Restored,

        /// <summary>
        /// A usable container is not loaded or has no room: tried again later.
        /// </summary>
        Waiting,

        /// <summary>
        /// No site is usable any more.
        /// </summary>
        NoSite,
    }

    /// <summary>
    /// Puts one new blueprint of <paramref name="research"/> into the first usable site's container (<see cref="SiteState"/>), registering it as a
    /// tracked copy in the same step. Never into another container, never displacing an item.
    /// </summary>
    Outcome Restore(World world, PopulationData data, string research, Entry entry)
    {
        if (data.Db.Find(research) is not { Type: FcsRecordType.Research } record) return Outcome.NoSite;

        bool waiting = false;
        foreach (var site in entry.Sites)
        {
            var state = SiteState(world, data.Db, research, site);
            if (state == Outcome.Waiting) waiting = true;
            if (state != Outcome.Restored) continue;

            if (Place(world, data, record, research, world.Fixtures.Find(site.Fixture)!.Contents!)) return Outcome.Restored;
            waiting = true;
        }

        return waiting ? Outcome.Waiting : Outcome.NoSite;
    }

    /// <summary>
    /// Whether a site can take the replacement: <see cref="Outcome.Restored"/> when its container is registered in its building with the owner it
    /// had and its vendor list still lists the research; <see cref="Outcome.Waiting"/> while the container is not registered; else
    /// <see cref="Outcome.NoSite"/> (bought, rebuilt, or its loot changed by a mod).
    /// </summary>
    static Outcome SiteState(World world, GameDatabase db, string research, SaveLootRecovery.Site site)
    {
        if (world.Fixtures.Find(site.Fixture) is not { } fixture) return Outcome.Waiting;
        if (fixture.Contents is null || fixture.Building != site.Building || fixture.Owner != site.Owner) return Outcome.NoSite;

        return ListHolds(db, site.List, research) ? Outcome.Restored : Outcome.NoSite;
    }

    /// <summary>
    /// Makes the blueprint and puts it in <paramref name="box"/> when it has room, marked and registered as a tracked copy.
    /// </summary>
    bool Place(World world, PopulationData data, GameRecord record, string research, Inventory box)
    {
        if (data.Items.Blueprint(record) is not { } blueprint || !box.HasRoomFor(blueprint)) return false;

        Track(blueprint, research);
        ItemCreatedObservers.Report(world, ItemCreatedKind.ShopStock, blueprint, CharacterId.None);
        box.Add(blueprint);
        return true;
    }

    /// <summary>
    /// Whether the vendor list <paramref name="list"/> still lists <paramref name="research"/> as a blueprint.
    /// </summary>
    internal static bool ListHolds(GameDatabase db, string list, string research) =>
        db.Find(list) is { Type: FcsRecordType.VendorList } record
        && VendorList.From(db, record).Entries.Any(e => e.Type == FcsRecordType.Research && e.Id == research);

    #endregion

    #region Saving

    /// <summary>
    /// The state for the save's recovery file.
    /// </summary>
    internal SaveLootRecovery.Contents Write()
    {
        var copies = _copies
            .OrderBy(c => c.Key)
            .Select(c => new SaveLootRecovery.Copy(c.Key, c.Value.Research, c.Value.Sold))
            .ToList();
        var entries = _entries
            .Select(e => new SaveLootRecovery.Research(e.Key, e.Value.Spent, e.Value.Retired, e.Value.Due, [.. e.Value.Sites]))
            .ToList();
        return new SaveLootRecovery.Contents(_wanted, DelayDays, Complete, _nextCopy, copies, entries);
    }

    /// <summary>
    /// Takes a loaded save's state; null (no file, or one that does not read) leaves the tracking incomplete and the option off.
    /// </summary>
    internal void Load(SaveLootRecovery.Contents? contents)
    {
        _copies.Clear();
        _entries.Clear();
        _gone.Clear();
        _nextCheck = double.PositiveInfinity;
        if (contents is null)
        {
            Complete = false;
            _wanted = false;
            _enabled = false;
            return;
        }

        _wanted = contents.Enabled;
        _enabled = contents.Enabled;
        DelayDays = contents.DelayDays;
        Complete = contents.Complete;
        _nextCopy = Math.Max(contents.NextCopy, 1);
        foreach (var c in contents.Copies) _copies[c.Id] = new TrackedCopy(c.Research) { Sold = c.Sold };
        foreach (var e in contents.Entries) LoadEntry(e);
    }

    /// <summary>
    /// One research entry of a loaded save.
    /// </summary>
    void LoadEntry(SaveLootRecovery.Research e)
    {
        var entry = new Entry { Spent = e.Spent, Retired = e.Retired, Due = e.Due };
        entry.Sites.AddRange(e.Sites);
        _entries[e.Id] = entry;
        if (e.Due is { } due) _nextCheck = Math.Min(_nextCheck, due);
    }

    #endregion
}
