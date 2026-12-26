using System.Text.Json;
using Meitou.Data;
using Meitou.Simulation.Items;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Construction;

/// <summary>
/// What a seat does with its faction's <see cref="DismantleStash"/> (<see cref="DismantleStashCommand"/>).
/// </summary>
public enum DismantleStashAction : byte
{
    /// <summary>
    /// Moves up to <see cref="DismantleStashCommand.Quantity"/> units of <see cref="DismantleStashCommand.Record"/> into the target character's inventory.
    /// </summary>
    Take,

    /// <summary>
    /// Moves as many stashed items as fit into the target character's inventory.
    /// </summary>
    TakeAll,

    /// <summary>
    /// Clears the removed-buildings notice count (leaving any remaining items available to claim).
    /// </summary>
    Dismiss,
}

/// <summary>
/// Claims items from, or dismisses the removed-buildings notice of, the seat's faction's <see cref="DismantleStash"/>.
/// </summary>
/// <param name="Action">The action to run.</param>
/// <param name="Record">Item record id for <see cref="DismantleStashAction.Take"/>.</param>
/// <param name="Quantity">Units requested for <see cref="DismantleStashAction.Take"/> (0 or less: all of that record).</param>
/// <param name="Target">Character to receive items; <see cref="CharacterId.None"/> uses the first eligible selected character.</param>
public sealed record DismantleStashCommand(
    DismantleStashAction Action,
    string Record = "",
    int Quantity = 0,
    CharacterId Target = default) : SimCommand;

/// <summary>
/// One item entry in <see cref="DismantleStashView"/>.
/// </summary>
/// <param name="Record">The item record id.</param>
/// <param name="Name">The item record's base name for display.</param>
/// <param name="Quantity">Total stashed units of this record.</param>
public sealed record DismantleStashItem(string Record, string Name, int Quantity);

/// <summary>
/// Replicated view of a player faction's pending removed-buildings notice and reclaimable dismantled ingredients
/// (<see cref="SeatView.DismantleStash"/>). Null while nothing is waiting.
/// </summary>
/// <param name="RemovedCount">Buildings removed since the player last dismissed the notice.</param>
/// <param name="Items">Stashed item stacks, sorted by record id.</param>
public sealed record DismantleStashView(int RemovedCount, IReadOnlyList<DismantleStashItem> Items);

/// <summary>
/// Per-faction temporary inventory holding refunded ingredients from admin bulk dismantles (RCON <c>dismantle --all</c> / <c>--radius</c>),
/// accessible anywhere through the top HUD banner until claimed. Saved with clans and in single-player camera data; hashed only while non-empty.
/// </summary>
public sealed class DismantleStash
{
    #region State

    /// <summary>
    /// Stashed item counts keyed by record id, kept in ordinal order for deterministic hashing and saving.
    /// </summary>
    readonly SortedDictionary<string, int> _items = new(StringComparer.Ordinal);

    /// <summary>
    /// Number of buildings removed by an admin since the player last acknowledged or claimed everything.
    /// </summary>
    int _removedCount;

    /// <summary>
    /// Monotonic counter bumped on every mutation so <see cref="SeatView.OfOrKeep"/> detects changes cheaply.
    /// </summary>
    internal int Version { get; private set; }

    /// <summary>
    /// Last published view matching <see cref="_viewVersion"/>.
    /// </summary>
    DismantleStashView? _cachedView;

    /// <summary>
    /// <see cref="Version"/> at which <see cref="_cachedView"/> was built (-1: never).
    /// </summary>
    int _viewVersion = -1;

    /// <summary>
    /// Total stashed items across all records.
    /// </summary>
    public int TotalItems
    {
        get
        {
            long total = 0;
            foreach (int count in _items.Values) total += count;

            return total > int.MaxValue ? int.MaxValue : (int)total;
        }
    }

    /// <summary>
    /// Buildings removed since the notice was last dismissed or emptied.
    /// </summary>
    public int RemovedCount => _removedCount;

    /// <summary>
    /// Whether no items remain in the stash.
    /// </summary>
    public bool IsEmpty => _items.Count == 0;

    /// <summary>
    /// Whether the player should see the top banner (either buildings were removed or items remain).
    /// </summary>
    public bool HasNotice => _removedCount > 0 || _items.Count > 0;

    /// <summary>
    /// Read-only view of stashed item counts by record id.
    /// </summary>
    public IReadOnlyDictionary<string, int> Items => _items;

    #endregion

    #region Mutation

    /// <summary>
    /// Adds <paramref name="quantity"/> units of <paramref name="record"/> to the stash, saturating at <see cref="int.MaxValue"/>.
    /// </summary>
    internal void Add(string record, int quantity)
    {
        if (string.IsNullOrEmpty(record) || quantity <= 0) return;

        long sum = (long)_items.GetValueOrDefault(record) + quantity;
        _items[record] = sum > int.MaxValue ? int.MaxValue : (int)sum;
        Version++;
    }

    /// <summary>
    /// Adds <paramref name="count"/> to the pending removed-buildings count shown on login and on the banner.
    /// </summary>
    internal void AddRemoved(int count)
    {
        if (count <= 0) return;

        long sum = (long)_removedCount + count;
        _removedCount = sum > int.MaxValue ? int.MaxValue : (int)sum;
        Version++;
    }

    /// <summary>
    /// Clears the pending removed-buildings notice count while leaving any unclaimed items in place.
    /// </summary>
    internal void Acknowledge()
    {
        if (_removedCount == 0) return;

        _removedCount = 0;
        Version++;
    }

    /// <summary>
    /// Removes up to <paramref name="quantity"/> units of <paramref name="record"/> from the stash and returns the amount removed.
    /// </summary>
    internal int Remove(string record, int quantity)
    {
        if (quantity <= 0 || !_items.TryGetValue(record, out int have)) return 0;

        int taken = Math.Min(have, quantity);
        if (taken == have) _items.Remove(record);
        else _items[record] = have - taken;

        if (_items.Count == 0) _removedCount = 0;
        Version++;
        return taken;
    }

    /// <summary>
    /// Replaces the stash contents (save load).
    /// </summary>
    internal void Restore(int removedCount, IEnumerable<KeyValuePair<string, int>> items)
    {
        _items.Clear();
        _removedCount = Math.Max(0, removedCount);
        foreach (var (record, qty) in items)
        {
            if (string.IsNullOrEmpty(record) || qty <= 0) continue;

            long sum = (long)_items.GetValueOrDefault(record) + qty;
            _items[record] = sum > int.MaxValue ? int.MaxValue : (int)sum;
        }

        Version++;
        _viewVersion = -1;
    }

    #endregion

    #region Commands

    /// <summary>
    /// Applies a <see cref="DismantleStashCommand"/> for the seat that issued it.
    /// </summary>
    internal static void Apply(World world, ItemFactory items, DismantleStashCommand command)
    {
        if (world.Players.SeatOf(command) is not { Faction.Exists: true } seat) return;

        var stash = seat.Faction.DismantleStash;
        switch (command.Action)
        {
            case DismantleStashAction.Dismiss:
                stash.Acknowledge();
                return;
            case DismantleStashAction.Take:
                TakeOne(world, seat, items, stash, command);
                return;
            case DismantleStashAction.TakeAll:
                TakeAll(world, seat, items, stash, command);
                return;
        }
    }

    /// <summary>
    /// Moves up to the requested quantity of one item record into the receiving character's inventory.
    /// </summary>
    static void TakeOne(World world, PlayerSeat seat, ItemFactory items, DismantleStash stash, DismantleStashCommand command)
    {
        if (string.IsNullOrEmpty(command.Record) || !stash._items.TryGetValue(command.Record, out int available)) return;
        if (Receiver(world, seat, command.Target) is not { } inventory)
        {
            world.Post(seat.Faction, Loc.Tr("Select a character first."));
            return;
        }

        int wanted = command.Quantity > 0 ? Math.Min(command.Quantity, available) : available;
        int moved = MoveInto(items, inventory, command.Record, wanted);
        if (moved <= 0)
        {
            world.Post(seat.Faction, Loc.Tr("No room in inventory."));
            return;
        }

        stash.Remove(command.Record, moved);
    }

    /// <summary>
    /// Moves as many stashed items as fit into the receiving character's inventory, in ordinal record order.
    /// </summary>
    static void TakeAll(World world, PlayerSeat seat, ItemFactory items, DismantleStash stash, DismantleStashCommand command)
    {
        if (stash.IsEmpty)
        {
            stash.Acknowledge();
            return;
        }

        if (Receiver(world, seat, command.Target) is not { } inventory)
        {
            world.Post(seat.Faction, Loc.Tr("Select a character first."));
            return;
        }

        int totalMoved = 0;
        foreach (var (record, available) in stash._items.ToArray())
        {
            int moved = MoveInto(items, inventory, record, available);
            if (moved <= 0) continue;

            stash.Remove(record, moved);
            totalMoved += moved;
        }

        if (totalMoved == 0) world.Post(seat.Faction, Loc.Tr("No room in inventory."));
    }

    /// <summary>
    /// Picks the inventory receiving claimed items: the explicit target when valid and owned by the seat, else the first eligible selected character.
    /// </summary>
    static Inventory? Receiver(World world, PlayerSeat seat, CharacterId target)
    {
        var table = world.Characters;
        if (!target.IsNone) return EligibleInventory(table, seat, target);

        foreach (var id in seat.Selection)
        {
            if (EligibleInventory(table, seat, id) is { } inv) return inv;
        }

        return null;
    }

    /// <summary>
    /// The inventory of <paramref name="id"/> when alive, controllable by <paramref name="seat"/>, and carrying an inventory.
    /// </summary>
    static Inventory? EligibleInventory(CharacterTable table, PlayerSeat seat, CharacterId id)
    {
        if (!table.IsAlive(id) || !seat.MayOrder(table, id)) return null;
        if (table.Cold(id.Slot) is not { Medical.Dead: false, Inventory: { } inv }) return null;

        return inv;
    }

    /// <summary>
    /// Moves up to <paramref name="quantity"/> units of <paramref name="record"/> into <paramref name="inventory"/> one stack at a time so partial
    /// fits never lose or duplicate items; returns the exact number of units placed.
    /// </summary>
    static int MoveInto(ItemFactory items, Inventory inventory, string record, int quantity)
    {
        int placed = 0;
        int remaining = quantity;
        while (remaining > 0)
        {
            if (items.Create(record, 1) is not { } probe) break;

            int stackLimit = Math.Max(1, inventory.LimitOf(probe));
            int chunk = Math.Min(remaining, stackLimit);
            var item = chunk == 1 ? probe : items.Create(record, chunk);
            if (item is null) break;

            int before = item.Quantity;
            bool fitAll = inventory.Add(item);
            int left = fitAll ? 0 : item.Quantity;
            int added = before - left;
            if (added <= 0) break;

            placed += added;
            remaining -= added;
            if (!fitAll) break;
        }

        return placed;
    }

    #endregion

    #region View, notices, hashing and saving

    /// <summary>
    /// Replicated view of this stash, cached until <see cref="Version"/> changes; null while nothing is waiting.
    /// </summary>
    internal DismantleStashView? View(GameDatabase? db)
    {
        if (_viewVersion == Version) return _cachedView;

        _viewVersion = Version;
        if (!HasNotice)
        {
            _cachedView = null;
            return null;
        }

        var list = new DismantleStashItem[_items.Count];
        int i = 0;
        foreach (var (record, qty) in _items)
        {
            string name = db?.Find(record)?.Name ?? record;
            list[i++] = new DismantleStashItem(record, name, qty);
        }

        _cachedView = new DismantleStashView(_removedCount, list);
        return _cachedView;
    }

    /// <summary>
    /// Player notification text for <paramref name="removed"/> removed buildings and whether <paramref name="hasItems"/> ingredients wait in the stash.
    /// </summary>
    internal static string NoticeText(int removed, bool hasItems) => hasItems
        ? Loc.Plural(
            "{1,num} of your buildings was removed by an admin. Click the banner at the top to claim the ingredients.",
            "{1,num} of your buildings were removed by an admin. Click the banner at the top to claim the ingredients.",
            removed,
            removed)
        : Loc.Plural(
            "{1,num} of your buildings was removed by an admin.",
            "{1,num} of your buildings were removed by an admin.",
            removed,
            removed);

    /// <summary>
    /// Notification text posted when a player logs in while <see cref="RemovedCount"/> is non-zero.
    /// </summary>
    internal string LoginNotice() => NoticeText(_removedCount, _items.Count > 0);

    /// <summary>
    /// Adds the stash state to <paramref name="h"/> when non-empty.
    /// </summary>
    internal void Hash(ref StateHasher h)
    {
        if (!HasNotice) return;

        h.Add(0x44537468);
        h.Add(_removedCount);
        h.Add(_items.Count);
        foreach (var (record, qty) in _items)
        {
            h.Add(Rng.StableHash(record));
            h.Add(qty);
        }
    }

    /// <summary>
    /// Encodes the stash as JSON for single-player camera storage; empty string when nothing is waiting.
    /// </summary>
    internal string EncodeJson()
    {
        if (!HasNotice) return "";

        return JsonSerializer.Serialize(new SavedStash(_removedCount, new Dictionary<string, int>(_items, StringComparer.Ordinal)));
    }

    /// <summary>
    /// Restores the stash from JSON written by <see cref="EncodeJson"/>; ignores empty or invalid input.
    /// </summary>
    internal void DecodeJson(string? json)
    {
        if (string.IsNullOrEmpty(json))
        {
            Restore(0, []);
            return;
        }

        try
        {
            if (JsonSerializer.Deserialize<SavedStash>(json) is not { } saved) return;

            Restore(saved.Removed, saved.Items ?? []);
        }
        catch (JsonException)
        {
            // Ignore malformed sidecar values from hand-edited saves.
        }
    }

    /// <summary>
    /// Compact JSON payload for camera-string persistence.
    /// </summary>
    sealed record SavedStash(int Removed, Dictionary<string, int>? Items);

    #endregion
}
