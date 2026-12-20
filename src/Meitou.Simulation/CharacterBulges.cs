using Meitou.Data.Characters;

namespace Meitou.Simulation;

/// <summary>
/// A character's display-only look edits by layer (<see cref="ModLookBulges.Order"/>, load order), each with its strength. No list already
/// published to a rendering worker is ever changed.
/// </summary>
internal sealed class CharacterBulges
{
    /// <summary>
    /// One layer on this character: its bulges as set and its strength.
    /// </summary>
    sealed class Entry
    {
        /// <summary>
        /// The bulges as the mod set them (a copy).
        /// </summary>
        public IReadOnlyList<LookBulge> Bulges = [];

        /// <summary>
        /// What each push is multiplied by.
        /// </summary>
        public float Strength = 1;
    }

    /// <summary>
    /// Each layer's entry, by its place.
    /// </summary>
    readonly SortedList<int, Entry> _layers = [];

    /// <summary>
    /// The most recent drawn look, the base appearance, fault count and hideable revision it was made with. Cleared when a layer changes.
    /// </summary>
    (CharacterAppearance From, int Faults, int HideableVersion, CharacterAppearance Drawn)? _cached;

    /// <summary>
    /// Separate cache slot for <see cref="CharacterCold.OwnAppearance"/> so publishing both looks in one tick does not thrash <see cref="_cached"/>.
    /// </summary>
    (CharacterAppearance From, int Faults, int HideableVersion, CharacterAppearance Drawn)? _cachedOwn;

    /// <summary>
    /// One layer's bulges, without the others'.
    /// </summary>
    public IReadOnlyList<LookBulge> Get(int layer) => _layers.TryGetValue(layer, out var entry) ? entry.Bulges : [];

    /// <summary>
    /// One layer's strength; 1 when it has none set.
    /// </summary>
    public float StrengthOf(int layer) => _layers.TryGetValue(layer, out var entry) ? entry.Strength : 1;

    /// <summary>
    /// Replaces one layer's bulges with a copy of <paramref name="bulges"/>, so a mod can reuse its buffer; nothing when it holds the same already.
    /// </summary>
    public void Set(int layer, IReadOnlyList<LookBulge> bulges)
    {
        var entry = EntryOf(layer);
        if (entry.Bulges.SequenceEqual(bulges)) return;

        entry.Bulges = Array.AsReadOnly(bulges.ToArray());
        _cached = null;
        _cachedOwn = null;
    }

    /// <summary>
    /// Sets one layer's strength; nothing when it is the same already.
    /// </summary>
    public void SetStrength(int layer, float strength)
    {
        var entry = EntryOf(layer);
        if (entry.Strength == strength) return;

        entry.Strength = strength;
        _cached = null;
        _cachedOwn = null;
    }

    /// <summary>
    /// Drops one layer, bulges and strength; whether none is left.
    /// </summary>
    public bool Remove(int layer)
    {
        if (_layers.Remove(layer))
        {
            _cached = null;
            _cachedOwn = null;
        }
        return _layers.Count == 0;
    }

    /// <summary>
    /// Each layer for diagnostics, in drawing order; <paramref name="faults"/> (the world's, null: none) says whose mod has faulted.
    /// </summary>
    public IReadOnlyList<LookBulgeLayer> Layers(ModSystemFaults? faults)
    {
        var list = new List<LookBulgeLayer>(_layers.Count);
        foreach (var (layer, entry) in _layers)
        {
            string mod = ModLookBulges.ModAt(layer);
            bool drawn = entry.Strength != 0 && entry.Bulges.Count > 0 && !Dropped(mod, faults);
            list.Add(new LookBulgeLayer(mod, entry.Bulges.Count, entry.Strength, drawn));
        }

        return list;
    }

    /// <summary>
    /// <paramref name="look"/> with its own bulges (<see cref="LookExtras.Bulges"/>) followed by every drawn simulation layer's bulges, each push
    /// times its layer's strength, the layers in order and each layer's own in its order. A layer of a mod that has faulted
    /// (<paramref name="faults"/>, the world's; null: none) and a bulge that pushes nothing are left out, and with no layer bulges left the look
    /// itself is drawn. Made again only when the look, a layer or the fault count changed.
    /// </summary>
    public CharacterAppearance Draw(CharacterAppearance look, ModSystemFaults? faults, bool own = false)
    {
        int count = faults?.Count ?? 0;
        int hideableVersion = ModLookBulges.HideableVersion;
        ref var slot = ref (own ? ref _cachedOwn : ref _cached);
        if (slot is { } made && ReferenceEquals(made.From, look) && made.Faults == count && made.HideableVersion == hideableVersion)
            return made.Drawn;

        var bulges = Combined(look.Bulges, faults, out var hideable);
        var drawn = bulges is null ? look : look.WithSimulationBulges(bulges, look.Bulges.Count, hideable);
        slot = (look, count, hideableVersion, drawn);
        return drawn;
    }

    /// <summary>
    /// <paramref name="baseBulges"/> followed by the drawn simulation layers' bulges in order, each push scaled by its layer's strength; those left
    /// pushing nothing are dropped. Null when no simulation layer contributes a bulge (so <paramref name="baseBulges"/> stays on the look as is).
    /// Sets <paramref name="hideable"/> only when at least one contributed bulge comes from a layer with
    /// <see cref="ModLookBulges.HideableInEditor"/> set.
    /// </summary>
    IReadOnlyList<LookBulge>? Combined(IReadOnlyList<LookBulge> baseBulges, ModSystemFaults? faults, out IReadOnlyList<bool>? hideable)
    {
        List<LookBulge>? list = null;
        List<bool>? hideableFlags = null;
        foreach (var (layer, entry) in _layers)
        {
            if (entry.Strength == 0 || Dropped(ModLookBulges.ModAt(layer), faults)) continue;

            bool layerHideable = ModLookBulges.IsHideableAt(layer);
            foreach (var bulge in entry.Bulges)
            {
                float push = bulge.Push * entry.Strength;
                if (push == 0) continue;

                if (list is null)
                {
                    list = new List<LookBulge>(baseBulges.Count + entry.Bulges.Count);
                    for (int i = 0; i < baseBulges.Count; i++) list.Add(baseBulges[i]);
                }

                if (layerHideable && hideableFlags is null)
                {
                    hideableFlags = new List<bool>(list.Capacity);
                    for (int m = 0; m < list.Count; m++) hideableFlags.Add(false);
                }

                list.Add(entry.Strength == 1 ? bulge : bulge with { Push = push });
                hideableFlags?.Add(layerHideable);
            }
        }

        hideable = hideableFlags is null ? null : Array.AsReadOnly(hideableFlags.ToArray());
        return list?.AsReadOnly();
    }

    /// <summary>
    /// Whether a layer of <paramref name="mod"/> is left out: its mod has faulted in this world.
    /// </summary>
    static bool Dropped(string mod, ModSystemFaults? faults) => faults is not null && faults.HasFaulted(mod);

    /// <summary>
    /// The entry of <paramref name="layer"/>, made when missing.
    /// </summary>
    Entry EntryOf(int layer)
    {
        if (_layers.TryGetValue(layer, out var entry)) return entry;

        entry = new Entry();
        _layers[layer] = entry;
        return entry;
    }
}
