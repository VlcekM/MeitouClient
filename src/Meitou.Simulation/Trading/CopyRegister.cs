using System.Globalization;
using Meitou.Content;
using Meitou.Data.Save;
using Meitou.Simulation.Items;

namespace Meitou.Simulation.Trading;

/// <summary>
/// A register of tracked item copies: each carries its id under an item mark (<see cref="ItemTags"/>) and the register keeps what it tracks it
/// for by id, saved by its owner. The lost blueprint recovery (<see cref="LootRecovery"/>) and the Meitou limit (<see cref="MeitouLimit"/>)
/// each keep one; <see cref="ItemsGone"/> tells both of items that leave the world.
/// </summary>
sealed class CopyRegister<T>(string mark, Action<T>? forgotten = null) : ICopyRegister
{
    /// <summary>
    /// The id the next tracked copy gets.
    /// </summary>
    ulong _next = 1;

    /// <summary>
    /// The tracked copies alive, by id.
    /// </summary>
    readonly Dictionary<ulong, T> _copies = [];

    /// <summary>
    /// The id the next tracked copy gets (saved).
    /// </summary>
    public ulong NextId => _next;

    /// <summary>
    /// The number of tracked copies alive.
    /// </summary>
    public int Count => _copies.Count;

    /// <summary>
    /// The tracked copies alive, by id in ascending order (for the save).
    /// </summary>
    public IEnumerable<KeyValuePair<ulong, T>> Copies => _copies.OrderBy(static c => c.Key);

    /// <summary>
    /// The tracked copies' values, in no order.
    /// </summary>
    public IEnumerable<T> Values => _copies.Values;

    /// <summary>
    /// Marks <paramref name="item"/> with a new copy id and registers it with <paramref name="value"/>.
    /// </summary>
    public void Track(ItemInstance item, T value)
    {
        ulong id = _next++;
        item.Tags = ItemTags.With(item.Tags, mark, id.ToString("x", CultureInfo.InvariantCulture));
        _copies[id] = value;
    }

    /// <summary>
    /// The value of <paramref name="item"/>'s tracked copy (false: not a tracked copy).
    /// </summary>
    public bool TryGet(ItemInstance item, out T value) => TryGet(item.Tags, out value);

    /// <summary>
    /// The value of the tracked copy stored marks <paramref name="tags"/> name (false: none, or one not tracked).
    /// </summary>
    public bool TryGet(string tags, out T value)
    {
        value = default!;
        return IdOf(tags) is { } id && _copies.TryGetValue(id, out value!);
    }

    /// <summary>
    /// Takes the copy <paramref name="id"/> out of the register without counting it as gone (its item not at hand).
    /// </summary>
    public void Remove(ulong id) => _copies.Remove(id);

    /// <summary>
    /// Takes <paramref name="item"/>'s copy out of the register without counting it as gone (a blueprint read and used up).
    /// </summary>
    public void Untrack(ItemInstance item)
    {
        if (IdOf(item.Tags) is { } id) _copies.Remove(id);
    }

    /// <summary>
    /// Takes <paramref name="item"/>'s copy out of the register, as <see cref="Untrack"/>, and its id mark off the item: it is no tracked copy now.
    /// </summary>
    public void Release(ItemInstance item)
    {
        Untrack(item);
        item.Tags = ItemTags.With(item.Tags, mark, null);
    }

    /// <inheritdoc/>
    public void NoteGone(ItemInstance item)
    {
        Gone(item.Tags);
        if (item.Contents is { } bag) NoteGone(bag);
    }

    /// <inheritdoc/>
    public void NoteGone(Inventory? inventory)
    {
        if (inventory is null || _copies.Count == 0) return;

        foreach (var item in inventory.All()) Gone(item.Tags);
    }

    /// <inheritdoc/>
    public void NoteGone(IEnumerable<SaveItem> items)
    {
        if (_copies.Count == 0) return;

        foreach (var i in items)
        {
            Gone(i.ModTag);
            if (i.Contents is { } inner) NoteGone(inner);
        }
    }

    /// <summary>
    /// Empties the register and takes a loaded save's next id and copies.
    /// </summary>
    public void Load(ulong next, IEnumerable<(ulong Id, T Value)> copies)
    {
        _copies.Clear();
        _next = Math.Max(next, 1);
        foreach (var (id, value) in copies) _copies[id] = value;
    }

    /// <summary>
    /// The copy id stored marks <paramref name="tags"/> hold (null: none).
    /// </summary>
    public ulong? IdOf(string tags) =>
        tags.Length > 0 && ulong.TryParse(ItemTags.Of(tags, mark), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong id) ? id : null;

    /// <summary>
    /// The copy stored marks <paramref name="tags"/> name left the world: it leaves the register, and the owner hears of it.
    /// </summary>
    void Gone(string tags)
    {
        if (IdOf(tags) is { } id && _copies.Remove(id, out var value)) forgotten?.Invoke(value);
    }
}

/// <summary>
/// What <see cref="ItemsGone"/> tells every copy register (<see cref="CopyRegister{T}"/>).
/// </summary>
interface ICopyRegister
{
    /// <summary>
    /// Every tracked copy in <paramref name="item"/> and the bags in it left the world for good.
    /// </summary>
    void NoteGone(ItemInstance item);

    /// <summary>
    /// <see cref="NoteGone(ItemInstance)"/> for everything in <paramref name="inventory"/> (nothing for none).
    /// </summary>
    void NoteGone(Inventory? inventory);

    /// <summary>
    /// A save's character that was never made in the world is dropped with the items its record holds, bags included.
    /// </summary>
    void NoteGone(IEnumerable<SaveItem> items);
}
