using Meitou.Data.Characters;

namespace Meitou.Simulation;

/// <summary>
/// A character's display-only look edits, in first registration order. No list already published to a rendering worker is ever changed.
/// </summary>
internal sealed class CharacterBulges
{
    /// <summary>
    /// Each mod's own list. The empty key belongs to the legacy property.
    /// </summary>
    readonly OrderedDictionary<string, IReadOnlyList<LookBulge>> _entries = new(StringComparer.Ordinal);

    /// <summary>
    /// The most recent snapshot and the base appearance it came from. Cleared when a contribution changes.
    /// </summary>
    (CharacterAppearance From, CharacterAppearance Drawn)? _cached;

    /// <summary>
    /// One mod's contribution, without the others' edits.
    /// </summary>
    public IReadOnlyList<LookBulge> Get(string key) => _entries.TryGetValue(key, out var list) ? list : [];

    /// <summary>
    /// Copies changed input so a mod can safely reuse its buffer after setting a look.
    /// </summary>
    public void Set(string key, IReadOnlyList<LookBulge> bulges)
    {
        if (_entries.TryGetValue(key, out var old) && old.SequenceEqual(bulges)) return;

        _entries[key] = Array.AsReadOnly(bulges.ToArray());
        _cached = null;
    }

    /// <summary>
    /// Drops just this key and returns whether the whole collection is now empty.
    /// </summary>
    public bool Remove(string key)
    {
        if (_entries.Remove(key)) _cached = null;
        return _entries.Count == 0;
    }

    /// <summary>
    /// Combines contributions once for the snapshot, preserving each mod's order within its entry.
    /// </summary>
    public CharacterAppearance Draw(CharacterAppearance look)
    {
        if (_cached is { } made && ReferenceEquals(made.From, look)) return made.Drawn;

        var bulges = _entries.Count == 1
            ? _entries.GetAt(0).Value
            : Array.AsReadOnly(_entries.Values.SelectMany(list => list).ToArray());
        var drawn = look.WithBulges(bulges);
        _cached = (look, drawn);
        return drawn;
    }
}
