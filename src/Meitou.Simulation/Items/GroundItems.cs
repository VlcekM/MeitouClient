using System.Numerics;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Items;

/// <summary>
/// Where and when a severed limb falls from (docs/game/character-stats.md, docs/simulation.md "Ground items"): the character it was cut from, the
/// bone of its stump (RACE-part <c>bone name 2</c>), the tick of the drop and the cut character's skin tone (the tint the original keeps on the item,
/// <c>FUN_1400ced10</c>: 1 - the appearance's <c>Skin Tone</c>; not saved, so a limb loaded from a save has none). The simulation has no skeleton;
/// the host draws the fall from that bone's place (display only, not hashed or saved).
/// </summary>
public readonly record struct FallSource(CharacterId Character, string Bone, long Tick, Vector3 SkinTone = default);

/// <summary>
/// An item lying in the world, as the host draws it (docs/simulation.md "Ground items"): a saved one by its whole <see cref="Rotation"/>, a
/// <see cref="Dropped"/> one turned by it about Y and laid flat on the ground by the host. <see cref="Type"/>, <see cref="Level"/> and
/// <see cref="Quality"/> are the item's, for its label's grade colour, <see cref="OwnedBy"/> <see cref="GroundItem.OwnedBy"/>. <see cref="Fall"/> is
/// set for a severed limb, which the host drops from its stump. <see cref="Material"/> is the item's <c>material sid</c> (a weapon's model: its
/// look), <see cref="ModTag"/> its shared code-mod mark and <see cref="Tags"/> all its marks as stored ("" none; the mods' shown text,
/// docs/modding.md "Shown text").
/// </summary>
public readonly record struct GroundItemSnapshot(int Id, string Record, string Name, Vector3 Position, Quaternion Rotation, bool Dropped,
    Data.Fcs.FcsRecordType Type = default, int Level = 0, float Quality = 0, int OwnedBy = -1, FallSource? Fall = null, string Material = "",
    string ModTag = "")
{
    /// <summary>
    /// The item's code-mod marks as stored (<see cref="Meitou.Content.ItemTags"/>: the shared <see cref="ModTag"/> and each mod's own; "" none).
    /// </summary>
    public string Tags { get; init; } = "";

    /// <summary>
    /// The mark the mod <paramref name="mod"/> put on the item; "" none.
    /// </summary>
    public string TagOf(string mod) => Meitou.Content.ItemTags.Of(Tags ?? "", mod);

    /// <summary>
    /// The item has an inventory (a bag), so a held press shows its menu with Loot (<see cref="GroundBags"/>).
    /// </summary>
    public bool HasInventory { get; init; }

    /// <summary>
    /// The signature before <c>ModTag</c>, kept for code mods built against it (docs/modding.md "API compatibility").
    /// </summary>
    public GroundItemSnapshot(
        int id, string record, string name, Vector3 position, Quaternion rotation, bool dropped, Data.Fcs.FcsRecordType type, int level,
        float quality, int ownedBy, FallSource? fall, string material)
        : this(id, record, name, position, rotation, dropped, type, level, quality, ownedBy, fall, material, "")
    {
    }

    /// <summary>
    /// The signature before <c>ModTag</c>, kept for code mods built against it (docs/modding.md "API compatibility").
    /// </summary>
    public void Deconstruct(
        out int id, out string record, out string name, out Vector3 position, out Quaternion rotation, out bool dropped,
        out Data.Fcs.FcsRecordType type, out int level, out float quality, out int ownedBy, out FallSource? fall, out string material)
    {
        id = Id;
        record = Record;
        name = Name;
        position = Position;
        rotation = Rotation;
        dropped = Dropped;
        type = Type;
        level = Level;
        quality = Quality;
        ownedBy = OwnedBy;
        fall = Fall;
        material = Material;
    }
}

/// <summary>
/// One loose item: where it lies and how it is turned (a saved item's whole rotation, written back as read; a dropped one turned about Y, saved
/// where the host draws it).
/// </summary>
public sealed record GroundItem(int Id, ItemInstance Item, Vector3 Position, Quaternion Rotation)
{
    /// <summary>
    /// Laid by the host as a drop (turned about Y only here): dropped in play, or loaded never placed (<see cref="GroundItems.Load"/>).
    /// </summary>
    public bool Dropped { get; init; }
    /// <summary>
    /// The loose-item slot it fills (<see cref="ItemSlots"/>; null: none). Such items are not counted against <see cref="GroundItems.Limit"/>.
    /// </summary>
    public string? Slot { get; init; }
    /// <summary>
    /// The faction owning it (-1: none, or a <c>not real</c> faction): its saved <c>ownedby</c> owner's (<see cref="Saving.GroundItemSave"/>), its
    /// slot's building's, or for an item dropped in play the one it was stolen from (<see cref="StolenMark.Faction"/>: the robbed character's now;
    /// so with <see cref="Owner"/>).
    /// Taking it is stealing for another faction (label red, pick-up "Steal", the item marked stolen).
    /// </summary>
    public int OwnedBy { get => Slot is null && (Item.Mark.Robbed ?? Owner) is { } owner ? owner.Faction : field; init; } = -1;
    /// <summary>
    /// The character the save's <c>ownedby</c> names for an item with no stolen mark, once it is in the world
    /// (<see cref="Saving.SavedPopulation.NoteOwner"/>); null: none known.
    /// </summary>
    internal CharacterCold? Owner { get; init; }
    /// <summary>
    /// The stump a severed limb fell from (null: none, e.g. any other item).
    /// </summary>
    public FallSource? Fall { get; init; }
    /// <summary>
    /// The camp that laid it (<see cref="NestBuildings"/>' key: a nest's debris or loot; null: none). Not counted against
    /// <see cref="GroundItems.Limit"/>; saved as the original's <c>persist</c> handle naming the nest or town.
    /// </summary>
    public int? Camp { get; init; }

    /// <summary>
    /// Multiplayer expiry for an item dropped in play (1 real hour for severed limbs, 24 real hours for everything else). Never set on building
    /// item-slot props, camp/nest items or world items loaded from a save without a deadline.
    /// </summary>
    internal long ExpiryUtc { get; init; }
}

/// <summary>
/// Loose items lying in the world (docs/simulation.md "Ground items"): the save's (its zones' <c>1-itemlist</c>, docs/formats/save.md "Zone files")
/// and the severed limbs combat drops. Oldest first; beyond <see cref="Limit"/> items dropped in play the oldest of those goes (not a slot's or a
/// camp's). Hashed by <see cref="World.StateHash"/> only while it holds one.
/// </summary>
public sealed class GroundItems
{
    /// <summary>
    /// The default and largest <see cref="Limit"/>.
    /// </summary>
    public const int DefaultLimit = 1024, MaxLimit = 4096;

    /// <summary>
    /// The limit's value (<see cref="Limit"/>).
    /// </summary>
    int _limit = DefaultLimit;

    /// <summary>
    /// How many items dropped in play (not read from the save) lie in the world at most (an engine choice beside the original's zone unload,
    /// <see cref="GroundItemUnload"/>): 1 to <see cref="MaxLimit"/>, the host's "Dropped items kept" setting. Lowered, the oldest beyond it go at the
    /// next drop.
    /// </summary>
    public int Limit { get => _limit; set => _limit = Math.Clamp(value, 1, MaxLimit); }

    /// <summary>
    /// The items on the ground, oldest first.
    /// </summary>
    readonly List<GroundItem> _items = [];
    /// <summary>
    /// The id the next item gets.
    /// </summary>
    int _nextId = 1;
    /// <summary>
    /// Count of entries in <see cref="_items"/> currently matching <see cref="Capped"/>, kept in step on every add, claim and removal so
    /// <see cref="Drop"/> avoids scanning the whole list when below <see cref="Limit"/>.
    /// </summary>
    int _cappedCount;
    /// <summary>
    /// The last record set (<see cref="Holds"/>); null until first asked.
    /// </summary>
    volatile RecordSet? _records;
    /// <summary>
    /// The <see cref="Revision"/> bumps that only moved items (<see cref="Move(int, Vector3, Quaternion)"/>): they leave the set of items lying on
    /// the ground unchanged.
    /// </summary>
    long _moves;
    /// <summary>
    /// The owning world (null for a standalone instance in tests), for serial-phase checks and move observers.
    /// </summary>
    World? _world;

    /// <summary>
    /// Per-zone mutation counters so replication skips re-boxing and re-encoding unchanged ground-item zones.
    /// </summary>
    readonly Dictionary<int, long> _zoneRevisions = [];

    /// <summary>
    /// Frozen snapshot of <see cref="_zoneRevisions"/> as of <see cref="_publishedZonesAt"/>.
    /// </summary>
    Dictionary<int, long>? _publishedZoneRevisions;

    /// <summary>
    /// Chunk size (power of two) for <see cref="Published"/> snapshots so each chunk stays well under the 85 KB LOH threshold and updates copy only
    /// touched chunks.
    /// </summary>
    const int PublishChunkShift = 8, PublishChunkSize = 1 << PublishChunkShift;

    /// <summary>
    /// The <see cref="Revision"/> <see cref="_publishedZoneRevisions"/> was copied at.
    /// </summary>
    long _publishedZonesAt = -1;

    /// <summary>
    /// Published 256-item chunks reused by reference across publishes when untouched.
    /// </summary>
    GroundItemSnapshot[][] _publishedChunks = [];

    /// <summary>
    /// Lowest item index shifted by a removal since the last <see cref="Published"/> build (<see cref="int.MaxValue"/> when no shift occurred).
    /// </summary>
    int _dirtyShiftFrom = int.MaxValue;

    /// <summary>
    /// Chunk indices modified in place or appended since the last <see cref="Published"/> build.
    /// </summary>
    readonly HashSet<int> _dirtyChunks = [];

    /// <summary>
    /// Marks the single chunk holding item index <paramref name="index"/> dirty for incremental snapshot rebuild.
    /// </summary>
    void MarkChunkDirty(int index) => _dirtyChunks.Add(index >> PublishChunkShift);

    /// <summary>
    /// Marks every chunk at and after <paramref name="index"/> dirty after a list removal shifts tail indices.
    /// </summary>
    void MarkShiftDirty(int index)
    {
        if (index < _dirtyShiftFrom) _dirtyShiftFrom = index;
    }

    /// <summary>
    /// Marks the zone containing <paramref name="position"/> dirty for incremental spatial replication.
    /// </summary>
    void TouchZone(Vector3 position)
    {
        int key = Replication.ZoneKeys.KeyAt(position.X, position.Z);
        _zoneRevisions[key] = _zoneRevisions.GetValueOrDefault(key) + 1;
    }

    /// <summary>
    /// Frozen per-zone revisions for replication capture; rebuilt only when <see cref="Revision"/> moved.
    /// </summary>
    internal IReadOnlyDictionary<int, long> PublishedZoneRevisions()
    {
        if (_publishedZonesAt != Revision || _publishedZoneRevisions is null)
        {
            _publishedZoneRevisions = new Dictionary<int, long>(_zoneRevisions);
            _publishedZonesAt = Revision;
        }

        return _publishedZoneRevisions;
    }

    /// <summary>
    /// Connects this collection to its owning <paramref name="world"/> for serial-phase checks and move observers.
    /// </summary>
    internal void Bind(World world) => _world = world;

    /// <summary>
    /// Multiplayer drop expiry: 1 real hour for severed limbs, 24 real hours for all other items dropped in play. Disabled in single-player and
    /// co-op; building item-slot props and camp/nest items use <see cref="Place"/> and never get a deadline.
    /// </summary>
    long DropDeadline(ItemInstance item)
    {
        if (_world?.Settings.Server is null || _world.Players.Mode == Player.PlayerMode.SharedCoop) return 0;

        long seconds = item.ItemFunction == FeedSystem.LimbFunction ? TimeSpan.SecondsPerHour : TimeSpan.SecondsPerDay;
        return DateTimeOffset.UtcNow.ToUnixTimeSeconds() + seconds;
    }

    /// <summary>
    /// Removes expired dropped items. A slot or camp claiming a saved item takes precedence over its old deadline. Disabled in co-op.
    /// </summary>
    internal void Expire(long now)
    {
        if (_world?.Players.Mode == Player.PlayerMode.SharedCoop) return;

        RemoveAll(g => g.ExpiryUtc > 0 && g.ExpiryUtc <= now && g.Slot is null && g.Camp is null);
    }

    /// <summary>
    /// How many items lie on the ground.
    /// </summary>
    public int Count => _items.Count;
    /// <summary>
    /// The items on the ground, oldest first.
    /// </summary>
    public IReadOnlyList<GroundItem> All => _items;
    /// <summary>
    /// Bumped when an item is dropped, loaded, moved or goes: the host diffs <see cref="Published"/> by id when it changes.
    /// </summary>
    public long Revision { get; private set; }
    /// <summary>
    /// Bumped only when items are added, removed or claimed (not by <see cref="Move(int, Vector3, Quaternion)"/>): used by <see cref="Holds"/>,
    /// <see cref="GroundItemUnload"/> and the move index so moving items does not look like a change of contents.
    /// </summary>
    internal long ContentsRevision => Revision - _moves;

    /// <summary>
    /// Drops an item made in play, turned <paramref name="yaw"/> about Y; <paramref name="fall"/> is the stump a severed limb falls from. A stolen
    /// item lies owned by the faction it was stolen from: the original keeps the item's <c>ownedby</c> on the ground (<b>Observed</b>,
    /// docs/game/ui-input.md "Ground item labels").
    /// </summary>
    public void Drop(ItemInstance item, Vector3 position, float yaw, FallSource? fall = null)
    {
        var rotation = SimRotation.AroundAxis(Vector3.UnitY, yaw);
        var entry = new GroundItem(_nextId++, item, position, rotation)
        {
            Dropped = true,
            Fall = fall,
            OwnedBy = item.Mark.Faction,
            ExpiryUtc = DropDeadline(item),
        };
        _items.Add(entry);
        MarkChunkDirty(_items.Count - 1);
        if (Capped(entry)) _cappedCount++;
        TouchZone(position);

        while (_cappedCount > _limit)
        {
            int victim = FindFirstCapped();
            if (victim < 0) break;

            Evict(victim);
        }

        Revision++;
    }

    /// <summary>
    /// Index of the oldest entry in <see cref="_items"/> matching <see cref="Capped"/> (-1 when none).
    /// </summary>
    int FindFirstCapped()
    {
        for (int i = 0; i < _items.Count; i++)
            if (Capped(_items[i])) return i;

        return -1;
    }

    /// <summary>
    /// Takes the item at <paramref name="index"/> off the ground for good (the limit's oldest), telling the registers of tracked copies
    /// (<see cref="Trading.ItemsGone"/>).
    /// </summary>
    void Evict(int index)
    {
        var victim = _items[index];
        if (Capped(victim)) _cappedCount--;
        TouchZone(victim.Position);
        if (_world is { } world) Trading.ItemsGone.Note(world, victim.Item);
        _items.RemoveAt(index);
        MarkShiftDirty(index);
    }

    /// <summary>
    /// Whether the item counts against <see cref="Limit"/>: dropped in play, kept by no slot and no camp.
    /// </summary>
    static bool Capped(GroundItem i) => i.Item.Saved is null && i.Slot is null && i.Camp is null;

    /// <summary>
    /// Lays a slot's item (<see cref="ItemSlots"/>) on the ground, turned <paramref name="yaw"/> about Y and laid flat as a dropped one (no limit
    /// while it keeps <paramref name="slot"/>; null: a loose item at once), or a camp's (<paramref name="camp"/>, <see cref="GroundItem.Camp"/>);
    /// returns its id.
    /// </summary>
    public int Place(ItemInstance item, Vector3 position, float yaw, string? slot, int owner, int? camp = null)
    {
        var entry = new GroundItem(_nextId, item, position, SimRotation.AroundAxis(Vector3.UnitY, yaw))
        {
            Dropped = true,
            Slot = slot,
            OwnedBy = owner,
            Camp = camp,
        };
        _items.Add(entry);
        MarkChunkDirty(_items.Count - 1);
        if (Capped(entry)) _cappedCount++;
        TouchZone(position);

        Revision++;
        return _nextId++;
    }

    /// <summary>
    /// <paramref name="owner"/> changed faction: the loose items stolen from it, or its own in the save, are the new one's
    /// (<see cref="GroundItem.OwnedBy"/>), so their labels are published again.
    /// </summary>
    internal void OwnerMoved(CharacterCold owner)
    {
        bool any = false;
        for (int i = 0; i < _items.Count; i++)
        {
            if (!ReferenceEquals(_items[i].Item.Mark.Robbed ?? _items[i].Owner, owner)) continue;

            MarkChunkDirty(i);
            TouchZone(_items[i].Position);
            any = true;
        }
        if (any) Revision++;
    }

    /// <summary>
    /// Gives the loaded item <paramref name="id"/> the character that owns it (<see cref="GroundItem.Owner"/>); nothing when it was taken since.
    /// </summary>
    internal void SetOwner(int id, CharacterCold owner)
    {
        int k = _items.FindIndex(g => g.Id == id);
        if (k >= 0) _items[k] = _items[k] with { Owner = owner };
    }

    /// <summary>
    /// Binds a lying item to a slot (a loaded save's item found in its slot): it takes the slot and owner, and a yaw-only one is laid flat again.
    /// </summary>
    public void Claim(int id, string slot, int owner)
    {
        int k = IndexOf(id);
        if (k < 0) return;

        var g = _items[k];
        if (Capped(g)) _cappedCount--;

        _items[k] = g with { ExpiryUtc = 0, Slot = slot, OwnedBy = owner, Dropped = g.Dropped || YawOnly(g.Rotation) };
        MarkChunkDirty(k);
        TouchZone(g.Position);
        Revision++;
    }

    /// <summary>
    /// Binds a lying item to the camp that laid it (a loaded save's item found where the camp lays one, <see cref="GroundItem.Camp"/>).
    /// </summary>
    public void ClaimCamp(int id, int camp) => BindCamp(id, camp);

    /// <summary>
    /// Leaves a camp's item lying as no camp's any more, a loose item with the deadline of one dropped in play.
    /// </summary>
    internal void ReleaseCamp(int id) => BindCamp(id, null);

    void BindCamp(int id, int? camp)
    {
        int k = IndexOf(id);
        if (k < 0) return;

        var g = _items[k];
        if (Capped(g)) _cappedCount--;

        var bound = g with { ExpiryUtc = camp is null ? DropDeadline(g.Item) : 0, Camp = camp };
        _items[k] = bound;
        if (Capped(bound)) _cappedCount++;
        MarkChunkDirty(k);
        TouchZone(g.Position);
        Revision++;
    }

    /// <summary>
    /// Puts a saved item back where the save had it (no limit), owned by <paramref name="ownedBy"/> (<see cref="GroundItem.OwnedBy"/>). The original
    /// keeps a loaded item's saved pose (docs/game/carry-loot.md "Dropped item placement"); a WEAPON, ARMOUR or CONTAINER saved turned about Y only
    /// was never placed (a save of an older Meitou wrote its drops so), so it is laid as a dropped one (<see cref="NeverPlaced"/>).
    /// </summary>
    public void Load(ItemInstance item, Vector3 position, Quaternion rotation, int ownedBy = -1) => Lay(item, position, rotation, ownedBy);

    /// <summary>
    /// <see cref="Load"/>, with the id the item got.
    /// </summary>
    internal int Lay(ItemInstance item, Vector3 position, Quaternion rotation, int ownedBy)
    {
        var entry = new GroundItem(_nextId++, item, position, rotation)
        {
            OwnedBy = ownedBy,
            Dropped = NeverPlaced(item.Type, rotation),
            ExpiryUtc = Saving.GroundItemSave.Deadline(item.Saved),
        };
        _items.Add(entry);
        MarkChunkDirty(_items.Count - 1);
        if (Capped(entry)) _cappedCount++;
        TouchZone(position);

        Revision++;
        return entry.Id;
    }

    /// <summary>
    /// Whether a saved item of <paramref name="type"/> turned by <paramref name="rotation"/> cannot be one the original placed: its placement turns
    /// a WEAPON about its Z axis and lays ARMOUR and CONTAINER on their side, never only about Y (<c>FUN_1407626e0</c>, <b>Verified</b>).
    /// </summary>
    static bool NeverPlaced(Data.Fcs.FcsRecordType type, Quaternion rotation) =>
        type is Data.Fcs.FcsRecordType.Weapon or Data.Fcs.FcsRecordType.Armour or Data.Fcs.FcsRecordType.Container && YawOnly(rotation);

    /// <summary>
    /// Whether a rotation turns only about Y.
    /// </summary>
    static bool YawOnly(Quaternion rotation) => MathF.Abs(rotation.X) < 1e-4f && MathF.Abs(rotation.Z) < 1e-4f;

    /// <summary>
    /// The item of <paramref name="id"/>; null when it is gone.
    /// </summary>
    public GroundItem? Find(int id) => IndexOf(id) is >= 0 and int k ? _items[k] : null;

    /// <summary>
    /// Index of <paramref name="id"/> in <see cref="_items"/> (-1 when gone): ids are handed out in rising order and new items go at the end, so the
    /// list is always sorted by id.
    /// </summary>
    int IndexOf(int id)
    {
        int low = 0, high = _items.Count - 1;
        while (low <= high)
        {
            int middle = (low + high) >>> 1;
            int found = _items[middle].Id;
            if (found == id) return middle;

            if (found < id) low = middle + 1;
            else high = middle - 1;
        }

        return -1;
    }

    /// <summary>
    /// Moves a lying item in place to <paramref name="position"/>, turned <paramref name="rotation"/>, keeping its id and without dropping it again
    /// (docs/modding.md "Ground items"); the host draws it there from the next snapshot. False when it is gone; a no-op (returning true without
    /// bumping <see cref="Revision"/>) when its position and rotation are already equal. Serial phases only; throws in a parallel phase or for a
    /// non-finite position or zero/non-finite rotation. Replaces the entry in <see cref="All"/>, so use an indexed loop or collect moves for
    /// <see cref="Move(ReadOnlySpan{GroundItemMove})"/> instead of calling this inside a <c>foreach</c> over <see cref="All"/>. Cost: O(log n)
    /// lookup, and a tick with a move publishes the item list again.
    /// </summary>
    public bool Move(int id, Vector3 position, Quaternion rotation)
    {
        CheckSerial();
        var unit = ValidPose(position, rotation);
        int k = IndexOf(id);
        if (k < 0) return false;

        var was = _items[k];
        if (was.Position == position && was.Rotation == unit) return true;

        _items[k] = was with { Position = position, Rotation = unit };
        MarkChunkDirty(k);
        TouchZone(was.Position);
        if (Replication.ZoneKeys.KeyAt(was.Position.X, was.Position.Z) != Replication.ZoneKeys.KeyAt(position.X, position.Z))
            TouchZone(position);
        Revision++;
        _moves++;
        if (_world is { GroundItemMoveObservers.Active: true } w)
            w.GroundItemMoveObservers.Observe(w, new GroundItemMoved(id, was.Item.Record, was.Position, was.Rotation, position, unit));
        return true;
    }

    /// <summary>
    /// Moves many lying items in place in one batch, bumping <see cref="Revision"/> once when at least one item changes position or rotation
    /// (docs/modding.md "Ground items"). Returns how many items changed pose (items whose id is gone or whose pose is unchanged are skipped). Serial
    /// phases only; throws in a parallel phase or if any entry has a non-finite position or zero/non-finite rotation (leaving all items untouched).
    /// </summary>
    public int Move(ReadOnlySpan<GroundItemMove> moves)
    {
        CheckSerial();
        if (moves.IsEmpty) return 0;

        for (int i = 0; i < moves.Length; i++) ValidPose(moves[i].Position, moves[i].Rotation);

        var world = _world;
        List<GroundItemMoved>? events = world is { GroundItemMoveObservers.Active: true } ? [] : null;
        int moved = 0;
        for (int i = 0; i < moves.Length; i++)
        {
            var m = moves[i];
            int k = IndexOf(m.Id);
            if (k < 0) continue;

            var unit = Quaternion.Normalize(m.Rotation);
            var was = _items[k];
            if (was.Position == m.Position && was.Rotation == unit) continue;

            _items[k] = was with { Position = m.Position, Rotation = unit };
            MarkChunkDirty(k);
            TouchZone(was.Position);
            if (Replication.ZoneKeys.KeyAt(was.Position.X, was.Position.Z) != Replication.ZoneKeys.KeyAt(m.Position.X, m.Position.Z))
                TouchZone(m.Position);
            moved++;
            events?.Add(new GroundItemMoved(m.Id, was.Item.Record, was.Position, was.Rotation, m.Position, unit));
        }

        if (moved == 0) return 0;

        Revision++;
        _moves++;
        if (events is not null)
        {
            for (int i = 0; i < events.Count; i++) world!.GroundItemMoveObservers.Observe(world, events[i]);
        }

        return moved;
    }

    /// <summary>
    /// Throws when called from a parallel phase.
    /// </summary>
    void CheckSerial()
    {
        if (_world?.Characters.Phase == TablePhase.Parallel)
            throw new InvalidOperationException("Ground items may be moved in the serial phases only.");
    }

    /// <summary>
    /// Validates a finite position and non-zero finite rotation, returning the normalised quaternion.
    /// </summary>
    static Quaternion ValidPose(Vector3 position, Quaternion rotation)
    {
        if (!float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(position.Z))
            throw new ArgumentException("Position must be finite.", nameof(position));
        if (!float.IsFinite(rotation.X) || !float.IsFinite(rotation.Y) || !float.IsFinite(rotation.Z) || !float.IsFinite(rotation.W)
            || rotation.LengthSquared() < 1e-12f)
            throw new ArgumentException("Rotation must be a non-zero finite quaternion.", nameof(rotation));

        return Quaternion.Normalize(rotation);
    }

    /// <summary>
    /// Takes an item off the ground (null when it is gone).
    /// </summary>
    public GroundItem? Take(int id)
    {
        int k = IndexOf(id);
        if (k < 0) return null;

        var taken = _items[k];
        if (Capped(taken)) _cappedCount--;
        TouchZone(taken.Position);

        _items.RemoveAt(k);
        MarkShiftDirty(k);
        Revision++;
        return taken;
    }

    /// <summary>
    /// Takes every item that <paramref name="match"/> picks off the ground for good (one <see cref="Revision"/> for them all), telling the copy
    /// registers; returns how many went.
    /// </summary>
    internal int RemoveAll(Predicate<GroundItem> match)
    {
        int kept = 0, firstRemoved = int.MaxValue;
        var world = _world;
        for (int i = 0; i < _items.Count; i++)
        {
            var g = _items[i];
            if (match(g))
            {
                if (firstRemoved == int.MaxValue) firstRemoved = i;
                if (Capped(g)) _cappedCount--;
                TouchZone(g.Position);
                if (world is not null) Trading.ItemsGone.Note(world, g.Item);
                continue;
            }

            if (kept != i) _items[kept] = g;
            kept++;
        }

        int gone = _items.Count - kept;
        if (gone > 0)
        {
            _items.RemoveRange(kept, gone);
            MarkShiftDirty(firstRemoved);
            Revision++;
        }

        return gone;
    }

    /// <summary>
    /// The items as published, made again only when <see cref="Revision"/> changed.
    /// </summary>
    internal IReadOnlyList<GroundItemSnapshot> Published()
    {
        if (_publishedAt != Revision) (_published, _publishedAt) = (PublishAll(), Revision);
        return _published;
    }

    /// <summary>
    /// Builds an immutable chunked snapshot list reusing untouched 256-item chunks by reference so drops, moves and claims never allocate a
    /// multi-megabyte LOH array.
    /// </summary>
    IReadOnlyList<GroundItemSnapshot> PublishAll()
    {
        int count = _items.Count;
        if (count == 0)
        {
            _publishedChunks = [];
            _dirtyShiftFrom = int.MaxValue;
            _dirtyChunks.Clear();
            return [];
        }

        int chunkCount = (count + PublishChunkSize - 1) >> PublishChunkShift;
        var nextChunks = new GroundItemSnapshot[chunkCount][];
        int prevChunks = _publishedChunks.Length;
        for (int c = 0; c < chunkCount; c++)
        {
            int start = c << PublishChunkShift;
            int len = Math.Min(PublishChunkSize, count - start);
            // A removal shifts every item from its index on, so the chunk holding it changes too.
            if (c < prevChunks && start + len <= _dirtyShiftFrom && !_dirtyChunks.Contains(c) && _publishedChunks[c].Length == len)
            {
                nextChunks[c] = _publishedChunks[c];
                continue;
            }

            var chunk = new GroundItemSnapshot[len];
            for (int j = 0; j < len; j++) chunk[j] = Publish(_items[start + j]);
            nextChunks[c] = chunk;
        }

        _publishedChunks = nextChunks;
        _dirtyShiftFrom = int.MaxValue;
        _dirtyChunks.Clear();
        return new ChunkedSnapshots(nextChunks, count);
    }

    /// <summary>
    /// Immutable chunked <see cref="IReadOnlyList{T}"/> over 256-item <see cref="GroundItemSnapshot"/> slabs.
    /// </summary>
    sealed class ChunkedSnapshots(GroundItemSnapshot[][] chunks, int count) : IReadOnlyList<GroundItemSnapshot>
    {
        /// <summary>
        /// Total item count across all chunks.
        /// </summary>
        public int Count => count;

        /// <summary>
        /// Item at <paramref name="index"/>.
        /// </summary>
        public GroundItemSnapshot this[int index]
        {
            get
            {
                if ((uint)index >= (uint)count) throw new ArgumentOutOfRangeException(nameof(index));
                return chunks[index >> PublishChunkShift][index & (PublishChunkSize - 1)];
            }
        }

        /// <summary>
        /// Enumerates every item in index order.
        /// </summary>
        public IEnumerator<GroundItemSnapshot> GetEnumerator()
        {
            for (int c = 0; c < chunks.Length; c++)
            {
                var chunk = chunks[c];
                for (int j = 0; j < chunk.Length; j++) yield return chunk[j];
            }
        }

        /// <summary>
        /// Non-generic enumerator.
        /// </summary>
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>
    /// One item as published.
    /// </summary>
    static GroundItemSnapshot Publish(GroundItem i) =>
        new(i.Id, i.Item.Record, i.Item.Name, i.Position, i.Rotation, i.Dropped, i.Item.Type, i.Item.Level, i.Item.Quality, i.OwnedBy, i.Fall,
            i.Item.MaterialId, i.Item.ModTag)
        {
            Tags = i.Item.Tags,
            HasInventory = i.Item.Contents is not null,
        };

    /// <summary>
    /// Whether an item of <paramref name="record"/> lies on the ground.
    /// </summary>
    public bool Holds(string record) => RecordsLying().First.ContainsKey(record);

    /// <summary>
    /// Item indices by record, oldest first. Moves replace the item at its index, so only a contents change needs a rebuild. Parallel readers
    /// can each build the same immutable index.
    /// </summary>
    internal RecordSet RecordsLying()
    {
        var set = _records;
        long contents = ContentsRevision;
        if (set is not null && set.Revision == contents) return set;

        var first = new Dictionary<string, int>(StringComparer.Ordinal);
        var next = new int[_items.Count];
        for (int i = _items.Count - 1; i >= 0; i--)
        {
            string record = _items[i].Item.Record;
            next[i] = first.GetValueOrDefault(record, -1);
            first[record] = i;
        }

        return _records = new RecordSet(contents, first, next);
    }

    /// <summary>
    /// First index per record and the next index of the same record for each item (-1 ends the chain).
    /// </summary>
    internal sealed record RecordSet(long Revision, Dictionary<string, int> First, int[] Next);

    /// <summary>
    /// The last published list.
    /// </summary>
    IReadOnlyList<GroundItemSnapshot> _published = [];
    /// <summary>
    /// The <see cref="Revision"/> <see cref="_published"/> was made at.
    /// </summary>
    long _publishedAt;

    /// <summary>
    /// Adds each item (id, record, quantity, position, rotation; its slot, camp, owner and mod tag when set) to the world hash.
    /// </summary>
    public void Hash(ref StateHasher h)
    {
        h.Add(_items.Count);
        foreach (var i in _items)
        {
            h.Add(i.Id);
            h.Add(Rng.StableHash(i.Item.Record));
            h.Add(i.Item.Quantity);
            h.Add(i.Position);
            h.Add(i.Rotation.X);
            h.Add(i.Rotation.Y);
            h.Add(i.Rotation.Z);
            h.Add(i.Rotation.W);
            if (i.Slot is not null)
            {
                h.Add(Rng.StableHash(i.Slot));
                h.Add(i.OwnedBy);
            }   // only for a slot's, so other items hash as before
            if (i.Camp is { } camp) h.Add(camp);
            if (i.Item.Tags.Length > 0) Inventory.HashTag(ref h, i.Item.Tags);
        }
    }
}