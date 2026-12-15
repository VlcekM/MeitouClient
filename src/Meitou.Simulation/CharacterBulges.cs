using Meitou.Data.Characters;

namespace Meitou.Simulation;

/// <summary>
/// A character's display-only look edits by layer (<see cref="ModLookBulges.Order"/>, load order; the fork-only <see cref="CharacterCold.LookBulges"/>
/// first). No list already published to a rendering worker is ever changed.
/// </summary>
internal sealed class CharacterBulges
{
    /// <summary>
    /// The place of the fork-only <see cref="CharacterCold.LookBulges"/> list, before every mod's layer.
    /// </summary>
    public const int Shared = -1;

    /// <summary>
    /// Each layer's own list, by its place.
    /// </summary>
    readonly SortedList<int, IReadOnlyList<LookBulge>> _layers = [];

    /// <summary>
    /// The most recent drawn look and the base appearance it came from. Cleared when a layer changes.
    /// </summary>
    (CharacterAppearance From, CharacterAppearance Drawn)? _cached;

    /// <summary>
    /// One layer's bulges, without the others'.
    /// </summary>
    public IReadOnlyList<LookBulge> Get(int layer) => _layers.TryGetValue(layer, out var list) ? list : [];

    /// <summary>
    /// Replaces one layer with a copy of <paramref name="bulges"/>, so a mod can reuse its buffer; nothing when it holds the same already.
    /// </summary>
    public void Set(int layer, IReadOnlyList<LookBulge> bulges)
    {
        if (_layers.TryGetValue(layer, out var old) && old.SequenceEqual(bulges)) return;

        _layers[layer] = Array.AsReadOnly(bulges.ToArray());
        _cached = null;
    }

    /// <summary>
    /// Drops one layer; whether none is left.
    /// </summary>
    public bool Remove(int layer)
    {
        if (_layers.Remove(layer)) _cached = null;
        return _layers.Count == 0;
    }

    /// <summary>
    /// <paramref name="look"/> with every layer's bulges, the layers in order and each layer's own in its order; made again only when the look or
    /// a layer changed.
    /// </summary>
    public CharacterAppearance Draw(CharacterAppearance look)
    {
        if (_cached is { } made && ReferenceEquals(made.From, look)) return made.Drawn;

        var bulges = _layers.Count == 1
            ? _layers.Values[0]
            : Array.AsReadOnly(_layers.Values.SelectMany(list => list).ToArray());
        var drawn = look.WithBulges(bulges);
        _cached = (look, drawn);
        return drawn;
    }
}
