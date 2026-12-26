using System.Collections.Concurrent;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Replication;

/// <summary>
/// Which sneaking characters a human faction may see (docs/replication.md "Stealth masking", <b>Engine</b>). A sneaking character (the public
/// <see cref="CharacterSnapshot.Stealth"/> is set: a human character with the Sneak order) is in no zone chunk: it travels in the overlay of each faction
/// that may see it, as a full public record. A faction may see it when it is on the sneaker's side (the same faction, or allied by treaty:
/// <see cref="AggroSystem"/> keeps no spot meter between them, <c>SameSide</c>), or when one of its characters has the sneaker spotted: the sneaker's
/// watcher list (<see cref="CharacterCold.Watchers"/>, the entries of the last <see cref="AggroSystem.WatcherSeconds"/> seconds, kept for a looker that is
/// not carried) names a looker of that faction at <see cref="StealthExposure.Detected"/>, which is the spot meter full (a looker that only
/// <see cref="StealthExposure.Noticed"/> it has not seen it yet). That entry is the look's verdict: a human clan's looker spots another clan's sneaker
/// through the meter as an NPC does, its squad's shared sightings left out, so the faction sees it while one of its characters does (and the list's
/// last seconds). The raw meter is not read: it stays full for minutes once the sneaker is out of view.
/// A faction that is not on the sneaker's side gets the record without its <see cref="CharacterSnapshot.Stealth"/>, <see cref="CharacterSnapshot.Light"/>
/// and <see cref="CharacterSnapshot.Watchers"/>: those are the sneaker's own side's.
/// </summary>
internal sealed class StealthMasks
{
    /// <summary>
    /// A sneaking character and who may see it.
    /// </summary>
    /// <param name="Character">The public snapshot.</param>
    /// <param name="Side">The human factions on the sneaker's side (by index).</param>
    /// <param name="Spotters">The human factions that have it spotted and are not on its side (by index).</param>
    public sealed record Sneaker(CharacterSnapshot Character, IReadOnlyList<int> Side, IReadOnlyList<int> Spotters);

    /// <summary>
    /// No sneaker.
    /// </summary>
    public static readonly StealthMasks None = new([]);

    /// <summary>
    /// The sneaking characters of the publish, in slot order.
    /// </summary>
    public IReadOnlyList<Sneaker> Sneakers { get; }

    /// <summary>
    /// Visibility by identity for the copies held in the faction and seat overlays.
    /// </summary>
    readonly Dictionary<CharacterId, Sneaker> _byId;

    /// <summary>
    /// The factions that may see some sneaker, by index.
    /// </summary>
    readonly HashSet<int> _seers;

    /// <summary>
    /// The lists of <see cref="VisibleTo"/> without their sneakers, by the whole list: what each faction that may see none of them gets, so that
    /// factions given one list go on sharing one.
    /// </summary>
    readonly ConcurrentDictionary<IReadOnlyList<CharacterSnapshot>, IReadOnlyList<CharacterSnapshot>> _unmasked = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// The masks of <paramref name="sneakers"/>.
    /// </summary>
    StealthMasks(IReadOnlyList<Sneaker> sneakers)
    {
        Sneakers = sneakers;
        _byId = sneakers.ToDictionary(static s => s.Character.Id);
        _seers = [.. sneakers.SelectMany(static s => s.Side.Concat(s.Spotters))];
    }

    /// <summary>
    /// Drops hidden characters from the sparse overlays too, including a previous inspection that outlasts detection. Any thread.
    /// </summary>
    public IReadOnlyList<CharacterSnapshot> VisibleTo(int faction, IReadOnlyList<CharacterSnapshot> characters)
    {
        if (Sneakers.Count == 0 || characters.Count == 0) return characters;

        return _seers.Contains(faction) ? Unmasked(characters, faction) : _unmasked.GetOrAdd(characters, list => Unmasked(list, faction));
    }

    /// <summary>
    /// <paramref name="characters"/> without the sneakers <paramref name="faction"/> may not see: the list itself when it has none.
    /// </summary>
    IReadOnlyList<CharacterSnapshot> Unmasked(IReadOnlyList<CharacterSnapshot> characters, int faction)
    {
        List<CharacterSnapshot>? visible = null;
        for (int i = 0; i < characters.Count; i++)
        {
            var c = characters[i];
            if (_byId.TryGetValue(c.Id, out var sneaker) && !Revealed(sneaker, faction, out _))
                visible ??= [.. characters.Take(i)];
            else
                visible?.Add(c);
        }

        return visible ?? characters;
    }

    /// <summary>
    /// Whether a faction receives the character and may also see its private stealth readings.
    /// </summary>
    static bool Revealed(Sneaker sneaker, int faction, out bool ownSide)
    {
        ownSide = sneaker.Side.Contains(faction);

        return ownSide || sneaker.Spotters.Contains(faction);
    }

    /// <summary>
    /// Whether a public character is masked: it is sneaking.
    /// </summary>
    public static bool IsMasked(CharacterSnapshot c) => c.Stealth is not null;

    /// <summary>
    /// The sneakers of the publish and who sees each.
    /// </summary>
    public static StealthMasks Find(ReplicationParts parts)
    {
        List<Sneaker>? sneakers = null;
        Dictionary<int, List<int>>? sides = null;
        var world = parts.World;
        var table = world.Characters;

        foreach (int slot in table.Slots(ColdColumn.Player))
        {
            if (parts.Character(slot) is not { } c || !IsMasked(c) || table.Cold(slot) is not { } cold) continue;

            sides ??= new Dictionary<int, List<int>>(world.Players.Factions.Count);
            if (!sides.TryGetValue(cold.Faction, out var side)) sides[cold.Faction] = side = SideOf(world, cold.Faction);

            (sneakers ??= []).Add(new Sneaker(c, side, Spotters(world, cold, side)));
        }

        return sneakers is null ? None : new StealthMasks(sneakers);
    }

    /// <summary>
    /// The sneakers a faction may see: those it is on the side of and those it has spotted.
    /// </summary>
    public IEnumerable<(CharacterSnapshot Character, bool OwnSide)> SeenBy(int faction)
    {
        foreach (var s in Sneakers)
        {
            if (Revealed(s, faction, out bool ownSide)) yield return (s.Character, ownSide);
        }
    }

    /// <summary>
    /// <paramref name="sneaker"/> as a faction off its side sees it: a copy without the stealth tag, the light level and the watchers.
    /// </summary>
    public static CharacterSnapshot Stripped(CharacterSnapshot sneaker)
    {
        var copy = sneaker.Copy();
        copy.Stealth = null;
        copy.Light = 1;
        copy.Watchers = [];
        return copy;
    }

    /// <summary>
    /// The human factions on the side of a sneaker of <paramref name="own"/>: its own, permanent allies, and temporary coalition mates.
    /// </summary>
    static List<int> SideOf(World world, int own) => [.. world.Players.SideOf(own).Select(static f => f.Index)];

    /// <summary>
    /// The human factions off the sneaker's side that have a looker watching it at <see cref="StealthExposure.Detected"/> now.
    /// </summary>
    static List<int> Spotters(World world, CharacterCold sneaker, List<int> side)
    {
        var spotters = new List<int>();
        if (sneaker.Watchers is not { Count: > 0 } watchers) return spotters;

        long lapse = world.Tick - (long)MathF.Ceiling(AggroSystem.WatcherSeconds / world.TickSeconds);
        var table = world.Characters;

        foreach (var w in watchers)
        {
            if (w.Level < StealthExposure.Detected || w.Tick < lapse || !table.TryResolveNext(w.Looker, out int slot)) continue;
            if (table.Cold(slot) is not { CarriedBy.IsNone: true } looker || world.Players.Of(looker.Faction) is not { } faction) continue;

            if (!side.Contains(faction.Index) && !spotters.Contains(faction.Index)) spotters.Add(faction.Index);
        }

        return spotters;
    }
}
