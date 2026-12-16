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
/// a saved table, a copy leaving the world for good freeing its kind (<see cref="ItemsGone"/>). The world is also read (<see cref="ItemCensus"/>) at
/// the first new Meitou-grade weapon of a tick: it counts the copies no mark is on (a save's characters not made yet, weapons from before the limit
/// that a load did not reach), and a tracked copy it does not find leaves the register.</item>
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
    /// The copy ids the last read found on the world's items; the register keeps only these.
    /// </summary>
    readonly HashSet<ulong> _seen = [];

    /// <summary>
    /// The register of tracked copies, told of items that leave the world (<see cref="ItemsGone"/>).
    /// </summary>
    internal ICopyRegister Register => _copies;

    /// <summary>
    /// A new item (not the items in it): a Meitou-grade weapon whose kind has a living copy becomes an Edge Type 3 (true: a worn one's fighter
    /// is to be made again), one whose kind has none is tracked; a tracked copy, and anything without the limit, is left as it is.
    /// </summary>
    internal bool Admit(World world, ItemInstance item)
    {
        if (!world.LimitsMeitou || !IsMeitou(item) || _copies.TryGet(item, out _)) return false;
        if (world.SystemOf<PopulationSystem>()?.Data is not { } data) return false;

        var kind = ItemKind.Of(item);
        var found = FoundOf(world, data.Db, kind);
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
    /// After a load: every Meitou-grade weapon in the world that is not tracked yet is (a save from before the limit, or one the server made
    /// without it), so an existing world starts with its copies counted. Nothing without the limit.
    /// </summary>
    internal void Adopt(World world)
    {
        if (world.LimitsMeitou) ItemCensus.Walk(world, AdoptItem, static _ => { });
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
    List<object> FoundOf(World world, GameDatabase db, ItemKind kind)
    {
        if (_tick != world.Tick) Read(world, db);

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
    /// Takes the Meitou-grade weapons the world holds now; a tracked copy none of them is (one whose leaving no notice told of, one made and never
    /// placed) leaves the register, so it never holds its kind.
    /// </summary>
    void Read(World world, GameDatabase db)
    {
        _tick = world.Tick;
        _found.Clear();
        _seen.Clear();
        ItemCensus.Walk(world, NoteItem, saved => NoteSaved(db, saved));
        _copies.KeepOnly(_seen);
    }

    /// <summary>
    /// Notes an item of the world when it is a Meitou-grade weapon.
    /// </summary>
    void NoteItem(ItemInstance item)
    {
        if (!IsMeitou(item)) return;

        ListOf(ItemKind.Of(item)).Add(item);
        if (_copies.IdOf(item.Tags) is { } id) _seen.Add(id);
    }

    /// <summary>
    /// Notes a saved character's item when it is a Meitou-grade weapon.
    /// </summary>
    void NoteSaved(GameDatabase db, SaveItem item)
    {
        if (!IsMeitouLevel(item.Level) || db.Find(item.BaseId) is not { Type: FcsRecordType.Weapon }) return;

        ListOf(ItemKind.Of(item.BaseId, true, item.MaterialId, item.CompanyId)).Add(item);
        if (_copies.IdOf(item.ModTag) is { } id) _seen.Add(id);
    }

    /// <summary>
    /// Makes <paramref name="item"/> the <c>PLAYER_WEAPONS</c> Edge Type 3 a weaponsmith makes (<see cref="DebugGiveItem.Grade"/> at
    /// <see cref="EdgeLevel"/>); left as it is when the data has no such model.
    /// </summary>
    static void Downgrade(GameDatabase db, ItemInstance item)
    {
        if (DebugGiveItem.Grade(db, EdgeLevel) is { } edge) DebugGiveItem.SetGrade(item, edge);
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
        return new SaveMeitouLimit.Contents(_copies.NextId, copies);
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
    }

    #endregion
}
