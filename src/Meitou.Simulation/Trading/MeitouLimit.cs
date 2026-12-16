using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Save;
using Meitou.Simulation.Items;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Trading;

/// <summary>
/// The server's Meitou limit (<see cref="World.LimitsMeitou"/>: on unless <c>--no-meitou-limit</c>; Meitou, not in the original; docs/simulation.md
/// "Meitou limit"): each kind of Meitou-grade weapon (<see cref="ItemKind"/>: the record, model and maker) exists once in the world. A weapon the
/// world makes at Meitou grade while its kind has a living copy is made an Edge Type 3 instead (<see cref="Downgrade"/>).
/// <list type="bullet">
/// <item>The living copies are tracked as the lost blueprint recovery tracks its blueprints (<see cref="CopyRegister{T}"/>): an id mark on each and
/// a saved table, a copy leaving the world for good freeing its kind (<see cref="ItemsGone"/>). The table is authoritative: a copy the world does
/// not hold now (on a character or in a container not loaded) keeps its kind. The world is also read (<see cref="ItemCensus"/>) at the first new
/// Meitou-grade weapon of a tick: it counts the copies no mark is on (a save's characters not made yet, weapons from before the limit that a load
/// did not reach).</item>
/// <item>A server admin may return a copy to the pool (<see cref="MeitouReturns"/>): its kind is free at once, and the weapon is made an Edge
/// Type 3 now or when it is next found.</item>
/// <item>Told of each item the world makes (<see cref="ItemCreatedObservers"/>: shop fills and restocks, loot, a new character's kit, crafting, a
/// start's supplies), and by the loose-item slots, the unique respawn's special items, dialogue gifts and the debug and admin commands.</item>
/// </list>
/// Serial.
/// </summary>
sealed class MeitouLimit
{
    #region Admission

    /// <summary>
    /// The item mark a tracked copy carries its id under (<see cref="Content.ItemTags"/>): no mod id starts with <c>#</c>.
    /// </summary>
    const string CopyMark = "#meitou";

    /// <summary>
    /// The level a downgraded weapon's model is taken at: the top of grade 4 (<see cref="ShopQuality.WeaponGrade"/>), whose <c>PLAYER_WEAPONS</c>
    /// model is Edge Type 3.
    /// </summary>
    const int EdgeLevel = 80;

    /// <summary>
    /// The living copies tracked, by id: each one's kind.
    /// </summary>
    readonly CopyRegister<ItemKind> _copies = new(CopyMark);

    /// <summary>
    /// The tick <see cref="_found"/> was read at; -1: never.
    /// </summary>
    long _tick = -1;

    /// <summary>
    /// The Meitou-grade weapons the world held at the read, by kind, with those admitted since: each an <see cref="ItemInstance"/>, or the
    /// <see cref="SaveItem"/> of a saved character not made yet.
    /// </summary>
    readonly Dictionary<ItemKind, List<object>> _found = [];

    /// <summary>
    /// The returned copies the last read found, with their holders, for <see cref="MeitouReturns.Settle"/>.
    /// </summary>
    readonly List<(ItemInstance Item, object Holder)> _returned = [];

    /// <summary>
    /// The register of tracked copies, told of items that leave the world (<see cref="ItemsGone"/>).
    /// </summary>
    internal ICopyRegister Register => _copies;

    /// <summary>
    /// The living copies tracked, by id in ascending order.
    /// </summary>
    internal IEnumerable<KeyValuePair<ulong, ItemKind>> Copies => _copies.Copies;

    /// <summary>
    /// The copies a server admin returned to the pool, and the notices their players are owed (<see cref="MeitouReturns"/>).
    /// </summary>
    internal MeitouReturns Returns { get; } = new();

    /// <summary>
    /// A new item (not the items in it): a Meitou-grade weapon whose kind has a living copy becomes an Edge Type 3 (true: a worn one's fighter
    /// is to be made again), one whose kind has none is tracked; a tracked copy, and anything without the limit, is left as it is.
    /// </summary>
    internal bool Admit(World world, ItemInstance item)
    {
        if (!world.LimitsMeitou || !IsMeitou(item) || _copies.TryGet(item, out _)) return false;
        if (world.SystemOf<PopulationSystem>()?.Data is not { } data) return false;

        var kind = ItemKind.Of(item);
        var found = FoundOf(world, data, kind);
        if (found.Exists(c => !ReferenceEquals(c, item)) || _copies.Values.Contains(kind))
        {
            found.Remove(item);
            Downgrade(data.Db, item);
            return true;
        }

        _copies.Track(item, kind);
        if (!found.Contains(item)) found.Add(item);
        return false;
    }

    /// <summary>
    /// After a load: the copies an admin returned that the world holds now are made Edge Type 3 (<see cref="MeitouReturns.Sweep"/>), and every
    /// Meitou-grade weapon in the world that is not tracked yet is tracked (a save from before the limit, or one the server made without it), so an
    /// existing world starts with its copies counted. Nothing more without the limit.
    /// </summary>
    internal void Adopt(World world)
    {
        Returns.Sweep(world);
        if (world.LimitsMeitou) ItemCensus.Walk(world, AdoptItem, static _ => { });
    }

    /// <summary>
    /// The copy id stored marks <paramref name="tags"/> hold (null: none).
    /// </summary>
    internal ulong? CopyIdOf(string tags) => _copies.IdOf(tags);

    /// <summary>
    /// Takes the copy <paramref name="id"/> out of the register, its weapon not at hand: its kind is free at once (a returned copy not found).
    /// </summary>
    internal void Forget(ulong id)
    {
        _copies.Remove(id);
        _tick = -1;
    }

    /// <summary>
    /// Makes the copy <paramref name="item"/> (tracked, or returned before it was found) an Edge Type 3 (<see cref="Downgrade"/>): it loses its mark
    /// and leaves the register, so its kind may be made at Meitou grade again; the name of its new model, or null (nothing changed) when the data
    /// has none.
    /// </summary>
    internal string? Release(GameDatabase db, ItemInstance item)
    {
        if (Downgrade(db, item) is not { } edge) return null;

        _copies.Release(item);

        // The weapons found at this tick's read hold the copy no longer.
        _tick = -1;
        return edge.Name;
    }

    /// <summary>
    /// Tracks one item of the world when it is a Meitou-grade weapon not tracked yet.
    /// </summary>
    void AdoptItem(ItemInstance item)
    {
        if (IsMeitou(item) && !_copies.TryGet(item, out _)) _copies.Track(item, ItemKind.Of(item));
    }

    /// <summary>
    /// Whether <paramref name="item"/> is a weapon of Meitou grade.
    /// </summary>
    static bool IsMeitou(ItemInstance item) => item.Type == FcsRecordType.Weapon && IsMeitouLevel(item.Level);

    /// <summary>
    /// Whether a weapon of <paramref name="level"/> is of Meitou grade, the highest.
    /// </summary>
    static bool IsMeitouLevel(int level) => ShopQuality.WeaponGrade(level) == ShopQuality.MaxGrade;

    /// <summary>
    /// The Meitou-grade weapons of <paramref name="kind"/> the world holds, the world read first at a new tick.
    /// </summary>
    List<object> FoundOf(World world, PopulationData data, ItemKind kind)
    {
        if (_tick != world.Tick) Read(world, data);

        return ListOf(kind);
    }

    /// <summary>
    /// The list of <paramref name="kind"/>'s weapons found, made empty when it has none.
    /// </summary>
    List<object> ListOf(ItemKind kind)
    {
        if (!_found.TryGetValue(kind, out var found)) _found[kind] = found = [];

        return found;
    }

    /// <summary>
    /// Takes the Meitou-grade weapons the world holds now; a copy an admin returned that is found here is made an Edge Type 3 instead
    /// (<see cref="MeitouReturns.Settle"/>).
    /// </summary>
    void Read(World world, PopulationData data)
    {
        _tick = world.Tick;
        _found.Clear();
        _returned.Clear();
        ItemCensus.Walk(world, NoteItem, (saved, _) => NoteSaved(data.Db, saved));
        Returns.Settle(world, data, _returned);
    }

    /// <summary>
    /// Notes an item of the world when it is a Meitou-grade weapon, apart when it is a returned copy.
    /// </summary>
    void NoteItem(ItemInstance item, object holder)
    {
        if (!IsMeitou(item)) return;

        if (Returns.IsReturned(_copies.IdOf(item.Tags))) _returned.Add((item, holder));
        else ListOf(ItemKind.Of(item)).Add(item);
    }

    /// <summary>
    /// Notes a saved character's item when it is a Meitou-grade weapon.
    /// </summary>
    void NoteSaved(GameDatabase db, SaveItem item)
    {
        if (!IsMeitouLevel(item.Level) || db.Find(item.BaseId) is not { Type: FcsRecordType.Weapon }) return;
        if (Returns.IsReturned(_copies.IdOf(item.ModTag))) return;

        ListOf(ItemKind.Of(item.BaseId, true, item.MaterialId, item.CompanyId)).Add(item);
    }

    /// <summary>
    /// Makes <paramref name="item"/> the <c>PLAYER_WEAPONS</c> Edge Type 3 a weaponsmith makes (<see cref="DebugGiveItem.Grade"/> at
    /// <see cref="EdgeLevel"/>); left as it is when the data has no such model. The model given, or null for none.
    /// </summary>
    static (string Model, string Name, int Level)? Downgrade(GameDatabase db, ItemInstance item)
    {
        if (DebugGiveItem.Grade(db, EdgeLevel) is not { } edge) return null;

        DebugGiveItem.SetGrade(item, edge);
        return edge;
    }

    #endregion

    #region Saving

    /// <summary>
    /// The state for the save's file; null when no copy was ever tracked (single player, a server without the limit), so no file is written.
    /// </summary>
    internal SaveMeitouLimit.Contents? Write()
    {
        if (_copies.NextId == 1) return null;

        var copies = _copies.Copies
            .Select(static c => new SaveMeitouLimit.Copy(c.Key, c.Value.Record, c.Value.Material, c.Value.Company))
            .ToList();
        return new SaveMeitouLimit.Contents(_copies.NextId, copies, Returns.WriteReturned(), Returns.WriteNotices());
    }

    /// <summary>
    /// Takes a loaded save's state; null (no file, or one that does not read) tracks nothing until <see cref="Adopt"/>.
    /// </summary>
    internal void Load(SaveMeitouLimit.Contents? contents)
    {
        _tick = -1;
        _found.Clear();
        var copies = contents?.Copies.Select(static c => (c.Id, new ItemKind(c.Record, c.Model, c.Maker))) ?? [];
        _copies.Load(contents?.NextCopy ?? 1, copies);
        Returns.Load(contents?.Returned ?? [], contents?.Notices ?? []);
    }

    #endregion
}
