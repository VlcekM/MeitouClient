using System.Collections.Concurrent;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Dialogue;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Replication;

/// <summary>
/// The human characters with hidden equipment slots while other factions see them in PvP only (<see cref="World.PvpHiddenSlots"/>): every faction is
/// sent all of them. The factions with nothing to do with any of them see them alike and share one list; any other asks only about the wearers it may
/// see otherwise. Made once for a publish on the world's thread, read on any after.
/// </summary>
internal sealed class CosmeticWearers
{
    /// <summary>
    /// The wearers' public snapshots, in slot order.
    /// </summary>
    public IReadOnlyList<CharacterSnapshot> Sources { get; }

    /// <summary>
    /// <see cref="Sources"/> as a faction with nothing to do with any of them sees them (<see cref="World.ForStranger"/>).
    /// </summary>
    public IReadOnlyList<CharacterSnapshot> ToStrangers { get; }

    /// <summary>
    /// The view to strangers by slot, so a faction can check its exceptions without scanning every wearer.
    /// </summary>
    readonly Dictionary<int, CharacterSnapshot> _sharedBySlot = [];

    /// <summary>
    /// The copies made so far, by their public snapshot and what they show: the factions that see a character alike share one.
    /// </summary>
    readonly ConcurrentDictionary<(CharacterSnapshot Source, World.FactionValues Values), CharacterSnapshot> _views = new(2, 64);

    /// <summary>
    /// By faction index, the places of the wearers it may see otherwise whatever its relations: its own, and those that sense one of its characters.
    /// </summary>
    readonly Dictionary<int, List<int>> _near = [];

    /// <summary>
    /// The places of the wearers of each faction, by its index: those a faction at war with it sees otherwise.
    /// </summary>
    readonly Dictionary<int, List<int>> _byFaction = [];

    /// <summary>
    /// The places of the wearers whose squad holds a grudge (<see cref="SquadMemory.AnyTempEnemy"/>): each faction asks about them.
    /// </summary>
    readonly List<int> _grudging = [];

    /// <summary>
    /// The wearers among <paramref name="humans"/>, the publish's human characters in slot order.
    /// </summary>
    public CosmeticWearers(World world, IReadOnlyList<CharacterSnapshot> humans, in World.PublishFacts facts)
    {
        var sources = new List<CharacterSnapshot>();
        var toStrangers = new List<CharacterSnapshot>();
        foreach (var human in humans)
        {
            if (WearerOf(world, human) is not { } cold) continue;

            // Warm the mutable bulge cache before the factions' workers read the same look.
            _ = cold.DrawnOwnAppearance(world.ModFaults);

            NoteWhoDiffers(world, human, cold, sources.Count, in facts);
            sources.Add(human);
            var view = View(human, world.ForStranger(human));
            toStrangers.Add(view);
            _sharedBySlot.Add(human.Id.Slot, view);
        }

        (Sources, ToStrangers) = (sources, toStrangers);
    }

    /// <summary>
    /// The cold row of <paramref name="human"/> when it hides equipment slots (<see cref="CharacterCold.OwnAppearance"/>); else null.
    /// </summary>
    public static CharacterCold? WearerOf(World world, CharacterSnapshot human) =>
        human.Faction >= 0 && world.Characters.Cold(human.Id.Slot) is { OwnAppearance: not null } cold ? cold : null;

    /// <summary>
    /// The copy shared by strangers, or null for a character outside the shared list.
    /// </summary>
    public CharacterSnapshot? SharedAt(int slot) => _sharedBySlot.GetValueOrDefault(slot);

    /// <summary>
    /// The copy of <paramref name="source"/> that shows <paramref name="values"/>. Any thread.
    /// </summary>
    public CharacterSnapshot View(CharacterSnapshot source, World.FactionValues values) =>
        _views.GetOrAdd((source, values), static key => key.Values.Of(key.Source));

    /// <summary>
    /// Files the wearer <paramref name="human"/>, in place <paramref name="place"/>, under the factions that may see it otherwise than a stranger.
    /// </summary>
    void NoteWhoDiffers(World world, CharacterSnapshot human, CharacterCold cold, int place, in World.PublishFacts facts)
    {
        Add(_near, human.Faction, place);
        Add(_byFaction, human.Faction, place);
        if (facts.Talk?.Memory.AnyTempEnemy(cold.SquadId) == true) _grudging.Add(place);

        foreach (int faction in CharacterFacts.SensedFactions(world, facts.Aggro?.SensesOf(human.Id.Slot))) Add(_near, faction, place);
    }

    /// <summary>
    /// Puts <paramref name="place"/> under <paramref name="faction"/> unless it is there.
    /// </summary>
    static void Add(Dictionary<int, List<int>> places, int faction, int place)
    {
        if (!places.TryGetValue(faction, out var held)) places[faction] = held = [];
        if (held.Count == 0 || held[^1] != place) held.Add(place);
    }

    /// <summary>
    /// Fills <paramref name="into"/> with the places in <see cref="Sources"/> of the wearers <paramref name="faction"/> may see
    /// otherwise than a stranger does (one may come twice). <paramref name="hostileToAll"/> and <paramref name="hostileRow"/> are its relations
    /// (<see cref="FactionPart.HostileRow"/>).
    /// </summary>
    public void PlacesApart(PlayerFaction faction, bool hostileToAll, IReadOnlyList<bool> hostileRow, List<int> into)
    {
        into.Clear();
        into.AddRange(_grudging);
        if (_near.TryGetValue(faction.Index, out var near)) into.AddRange(near);

        foreach (var (wearers, places) in _byFaction)
        {
            if (SnapshotDerive.IsHostile(hostileToAll, hostileRow, wearers)) into.AddRange(places);
        }
    }
}
