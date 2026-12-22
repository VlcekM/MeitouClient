namespace Meitou.Simulation.Publishing;

/// <summary>
/// Per-seat display-only cache of <see cref="World.CanTalk"/> answers for nearby NPCs, so hover outlines and the talk pointer read
/// <see cref="CharacterSnapshot.CanTalk"/> from the snapshot already on the client without a round-trip per hover. Invalidated immediately when the
/// lead, dialogue version, faction money or lead's carried body changes, and refreshed on a staggered tick cadence otherwise. Not hashed or saved.
/// </summary>
internal sealed class TalkCache
{
    /// <summary>
    /// Base tick interval before a cached nearby entry is re-evaluated.
    /// </summary>
    const int RefreshBaseTicks = 20;

    /// <summary>
    /// Per-slot tick spread added to <see cref="RefreshBaseTicks"/> so nearby NPCs refresh across different ticks.
    /// </summary>
    const int RefreshSpreadTicks = 20;

    /// <summary>
    /// Entry count above which stale entries are pruned.
    /// </summary>
    const int PruneThreshold = 96;

    /// <summary>
    /// Tick cadence for pruning stale entries.
    /// </summary>
    const int PruneInterval = 60;

    /// <summary>
    /// Age in ticks past which an unseen entry is dropped during pruning.
    /// </summary>
    const int PruneAge = 120;

    /// <summary>
    /// Cached talkability for one NPC against a specific lead and dialogue state.
    /// </summary>
    record struct Entry(CharacterId Lead, bool CanTalk, int Version, long Money, CharacterId Carrying, long RefreshTick, long SeenTick);

    /// <summary>
    /// Cached answers keyed by NPC id.
    /// </summary>
    readonly Dictionary<CharacterId, Entry> _entries = [];

    /// <summary>
    /// Scratch key list reused during pruning.
    /// </summary>
    readonly List<CharacterId> _stale = [];

    /// <summary>
    /// The last world tick at which <see cref="Prune"/> ran.
    /// </summary>
    long _lastPruneTick = -1;

    /// <summary>
    /// Returns a still-valid cached answer for <paramref name="npc"/> against the current inputs and stamps it seen at <paramref name="tick"/>.
    /// </summary>
    public bool TryGet(CharacterId npc, CharacterId lead, int version, long money, CharacterId carrying, long tick, out bool canTalk)
    {
        if (_entries.TryGetValue(npc, out var entry)
            && entry.Lead == lead
            && entry.Version == version
            && entry.Money == money
            && entry.Carrying == carrying
            && tick >= entry.SeenTick
            && tick < entry.RefreshTick)
        {
            if (entry.SeenTick != tick) _entries[npc] = entry with { SeenTick = tick };
            canTalk = entry.CanTalk;
            return true;
        }

        canTalk = false;
        return false;
    }

    /// <summary>
    /// Records <paramref name="canTalk"/> for <paramref name="npc"/> in <paramref name="slot"/> with a staggered refresh deadline after
    /// <paramref name="tick"/>.
    /// </summary>
    public void Store(CharacterId npc, int slot, CharacterId lead, bool canTalk, int version, long money, CharacterId carrying, long tick)
    {
        long refresh = tick + RefreshBaseTicks + (int)((uint)slot % RefreshSpreadTicks);
        _entries[npc] = new Entry(lead, canTalk, version, money, carrying, refresh, tick);
    }

    /// <summary>
    /// Drops entries unseen for more than <see cref="PruneAge"/> ticks once the table exceeds <see cref="PruneThreshold"/>.
    /// </summary>
    public void Prune(long tick)
    {
        if (_entries.Count <= PruneThreshold || tick == _lastPruneTick || tick % PruneInterval != 0) return;

        _lastPruneTick = tick;
        _stale.Clear();

        foreach (var (id, entry) in _entries)
        {
            if (tick < entry.SeenTick || tick - entry.SeenTick > PruneAge) _stale.Add(id);
        }

        foreach (var id in _stale) _entries.Remove(id);
    }
}
