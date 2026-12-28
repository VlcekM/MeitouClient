using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Meitou.Simulation.Publishing;

/// <summary>
/// Per-seat display-only cache of <see cref="World.CanTalk"/> answers for nearby NPCs, so hover outlines and the talk pointer read
/// <see cref="CharacterSnapshot.CanTalk"/> from the snapshot already on the client without a round-trip per hover. Invalidated immediately when the
/// lead, dialogue version, faction money or lead's carried body changes, and refreshed on a staggered tick cadence otherwise. On a server the
/// version moves nearly every tick (someone talks somewhere) and so does a trading clan's money, so an answer outlives a change of either for a few
/// ticks (<see cref="ServerStaleTicks"/>). Not hashed or saved.
/// </summary>
internal sealed class TalkCache
{
    #region Answers

    /// <summary>
    /// Base tick interval before a cached nearby entry is re-evaluated.
    /// </summary>
    const int RefreshBaseTicks = 20;

    /// <summary>
    /// Per-slot tick spread added to <see cref="RefreshBaseTicks"/> so nearby NPCs refresh across different ticks.
    /// </summary>
    const int RefreshSpreadTicks = 20;

    /// <summary>
    /// The ticks a server's answer outlives a change of the dialogue version or the faction's money, plus up to as many by slot.
    /// </summary>
    const int ServerStaleTicks = 6;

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
    record struct Entry(CharacterId Lead, bool CanTalk, int Version, long Money, CharacterId Carrying, long RefreshTick, long StaleTick, long SeenTick);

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
    /// Returns a still-valid cached answer for <paramref name="npc"/> against the current inputs and stamps it seen at <paramref name="tick"/>;
    /// <paramref name="server"/>: in a server's world, where it may be a little stale.
    /// </summary>
    public bool TryGet(CharacterId npc, CharacterId lead, int version, long money, CharacterId carrying, long tick, bool server, out bool canTalk)
    {
        ref var entry = ref CollectionsMarshal.GetValueRefOrNullRef(_entries, npc);
        if (!Unsafe.IsNullRef(ref entry)
            && entry.Lead == lead
            && entry.Carrying == carrying
            && tick >= entry.SeenTick
            && tick < entry.RefreshTick
            && (entry.Version == version && entry.Money == money || server && tick < entry.StaleTick))
        {
            if (entry.SeenTick != tick) entry.SeenTick = tick;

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
        long stale = tick + ServerStaleTicks + (int)((uint)slot % ServerStaleTicks);
        _entries[npc] = new Entry(lead, canTalk, version, money, carrying, refresh, stale, tick);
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

    #endregion

    #region Nearby facts of a server's seat

    /// <summary>
    /// The ticks a server keeps the talk facts of the characters round a seat's view for.
    /// </summary>
    const int ServerNearbyTicks = 4;

    /// <summary>
    /// How far (units) the view may move before they are gathered again: a tenth of the circle they are looked for in.
    /// </summary>
    const float NearbyMove = 200;

    /// <summary>
    /// The facts last gathered, the tick and the circles' centres they are of; null before the first.
    /// </summary>
    (long Tick, Vector3? View, Vector3? Highlight, List<TalkFact> Facts)? _nearby;

    /// <summary>
    /// The immutable view of the same facts for publishes with no pointed or inspected character.
    /// </summary>
    internal TalkViews? NearbyView { get; set; }

    /// <summary>
    /// The facts a server gathered for <paramref name="seat"/> a few ticks ago when they still do: the circles are where they were and the seat gave
    /// no command since (another selection asks for another lead). Null: gather them.
    /// </summary>
    public List<TalkFact>? KeptNearby(World world, Player.PlayerSeat seat, Vector3? view, Vector3? highlight)
    {
        if (world.Settings.Server is null || world.RepeatedPublish || _nearby is not { } kept) return null;
        if (world.Tick <= seat.CommandedTick + 1 || world.Tick - kept.Tick is < 0 or >= ServerNearbyTicks) return null;

        return Near(kept.View, view) && Near(kept.Highlight, highlight) ? kept.Facts : null;
    }

    /// <summary>
    /// Keeps <paramref name="facts"/>, gathered at <paramref name="tick"/> round these centres.
    /// </summary>
    public void KeepNearby(long tick, Vector3? view, Vector3? highlight, List<TalkFact> facts)
    {
        _nearby = (tick, view, highlight, facts);
        NearbyView = null;
    }

    /// <summary>
    /// Whether two circles' centres are both none or close together.
    /// </summary>
    static bool Near(Vector3? a, Vector3? b)
    {
        if (a is not { } from || b is not { } to) return a is null && b is null;

        return Vector3.DistanceSquared(from, to) <= NearbyMove * NearbyMove;
    }

    #endregion
}
