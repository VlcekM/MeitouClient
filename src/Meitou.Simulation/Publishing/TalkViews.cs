using Meitou.Simulation.Bodies;

namespace Meitou.Simulation.Publishing;

/// <summary>
/// What the context menu and the pointer ask the world about a shown character, asked once for the publish (<see cref="TalkViews.Of"/>): whether it
/// answers a Talk, whether it regards the selection's lead as friendly, and for the pointed character the pick-up verb's facts.
/// </summary>
/// <param name="Character">The shown character the facts are about.</param>
/// <param name="CanTalk">It answers a Talk from the lead (<see cref="World.CanTalk"/>).</param>
/// <param name="CanTalkAsCustomer">It answers a Talk from the customer: the selected character nearest to it that stands and is no animal.</param>
/// <param name="RegardsLead">It regards the lead as friendly (<see cref="World.RegardsFriendly"/>).</param>
internal readonly record struct TalkFact(CharacterId Character, bool CanTalk, bool CanTalkAsCustomer, bool RegardsLead);

/// <summary>
/// The pick-up and throw-out verbs' facts of the character a seat's pointer is on (<see cref="WorldSnapshot.PointedVerbs"/>), against the selection's
/// last member by slot: what <see cref="World.VerbFactsOf"/> answers for them.
/// </summary>
/// <param name="Target">The pointed character.</param>
/// <param name="Facts">What the verbs read about it.</param>
public sealed record PointedVerbFacts(CharacterId Target, VerbFacts Facts);

/// <summary>
/// The talk facts of the characters a viewer shows, made in the serial part of a publish (<see cref="World.CanTalk"/> is a dry run of a dialogue pick
/// that changes the system's dice and puts them back, so the parallel fills only read the answers).
/// </summary>
internal sealed class TalkViews
{
    /// <summary>
    /// No facts: a viewer that shows no NPC.
    /// </summary>
    public static readonly TalkViews None = new([], null);

    /// <summary>
    /// The facts of the shown characters (the pointed one, the inspected one, those the held Highlight key outlines).
    /// </summary>
    readonly TalkFact[] _facts;

    /// <summary>
    /// The pointed character's verb facts; null when the viewer points at no NPC or selects no one.
    /// </summary>
    public PointedVerbFacts? Verbs { get; }

    /// <summary>
    /// The facts <paramref name="facts"/> and the pointed character's <paramref name="verbs"/>.
    /// </summary>
    TalkViews(TalkFact[] facts, PointedVerbFacts? verbs) => (_facts, Verbs) = (facts, verbs);

    /// <summary>
    /// The characters the facts are about: the shown NPCs.
    /// </summary>
    public IEnumerable<CharacterId> Characters => _facts.Select(static f => f.Character);

    /// <summary>
    /// The facts about <paramref name="id"/>; null when it is not one of the shown characters.
    /// </summary>
    public TalkFact? Of(CharacterId id)
    {
        foreach (var fact in _facts)
        {
            if (fact.Character == id) return fact;
        }

        return null;
    }

    /// <summary>
    /// The facts of the characters <paramref name="viewer"/> shows (its pointed and inspected NPCs, and with <paramref name="highlight"/> the NPCs
    /// within its <see cref="Player.PlayerState.HighlightReach"/>: the outline colours), asked between ticks.
    /// </summary>
    public static TalkViews Of(World world, Player.PlayerState viewer, CharacterId pointed, System.Numerics.Vector3? highlight)
    {
        if (pointed.IsNone && viewer.Inspected.IsNone && highlight is null) return None;

        var selected = SelectedHumans(world, viewer);
        var facts = new List<TalkFact>(2);

        AddFact(world, viewer, pointed, selected, facts, needCustomer: true);
        AddFact(world, viewer, viewer.Inspected, selected, facts, needCustomer: true);

        if (highlight is { } centre) AddHighlighted(world, viewer, centre, selected, facts);

        var verbs = PointedVerbsOf(world, selected, pointed);
        if (facts.Count == 0 && verbs is null) return None;

        return new TalkViews([.. facts], verbs);
    }

    /// <summary>
    /// Adds the facts about <paramref name="shown"/> to <paramref name="facts"/> when it is an NPC not yet in them.
    /// </summary>
    static void AddFact(World world, Player.PlayerState viewer, CharacterId shown, List<int> selected, List<TalkFact> facts, bool needCustomer)
    {
        if (shown.IsNone || facts.Exists(f => f.Character == shown)) return;
        if (!world.Characters.TryResolveNext(shown, out int slot) || world.Characters.Cold(slot) is not { IsPlayer: false }) return;

        facts.Add(FactOf(world, viewer, shown, slot, selected, needCustomer));
    }

    /// <summary>
    /// Adds the facts about every living NPC within the viewer's <see cref="Player.PlayerState.HighlightReach"/> of <paramref name="centre"/>, by
    /// their drawn position (the snapshot's), as the Highlight key's outline reads them.
    /// </summary>
    static void AddHighlighted(World world, Player.PlayerState viewer, System.Numerics.Vector3 centre, List<int> selected, List<TalkFact> facts)
    {
        var table = world.Characters;
        float radius = viewer.HighlightReach;
        float reach = radius * radius;
        var state = table.Previous;

        // DrawnPositionOf adjusts only height. Reject distant slots before touching the NPC's cold state or sampling the water bed.
        for (int slot = 0; slot < table.HighWater; slot++)
        {
            if (!state[slot].Alive) continue;

            var at = state[slot].Position;
            if (MathF.Abs(at.X - centre.X) > radius || MathF.Abs(at.Z - centre.Z) > radius) continue;
            if (table.Cold(slot) is not { IsPlayer: false }) continue;
            if (System.Numerics.Vector3.DistanceSquared(world.DrawnPositionOf(slot), centre) > reach) continue;

            AddFact(world, viewer, table.IdOf(slot), selected, facts, needCustomer: false);
        }
    }

    /// <summary>
    /// The viewer's selected characters (human ones, as <c>Selected</c> shows them), by slot.
    /// </summary>
    static List<int> SelectedHumans(World world, Player.PlayerState viewer)
    {
        var slots = new SortedSet<int>();

        foreach (var id in viewer.Selection)
        {
            if (world.Characters.TryResolveNext(id, out int slot) && world.Characters.Cold(slot) is { IsPlayer: true }) slots.Add(slot);
        }

        return [.. slots];
    }

    /// <summary>
    /// What the menu asks about the NPC <paramref name="target"/> in <paramref name="slot"/>: against the lead (the selected character nearest to it,
    /// else the viewer's character nearest to it) and, when <paramref name="needCustomer"/> is set, the customer (the selected one nearest to it that
    /// stands and is no animal).
    /// </summary>
    static TalkFact FactOf(World world, Player.PlayerState viewer, CharacterId target, int slot, List<int> selected, bool needCustomer)
    {
        var table = world.Characters;
        var at = world.DrawnPositionOf(slot);
        int lead = Nearest(world, at, selected.Count > 0 ? selected : OwnHumans(world, viewer), static _ => true);
        if (lead < 0) return new TalkFact(target, false, false, false);

        var leadId = table.IdOf(lead);
        var cold = table.Cold(slot)!;
        bool canTalk = false;
        bool asCustomer = false;

        if (cold.Medical is not { Incapacitated: true } && !Carrying.CarrySystem.Asleep(table, slot))
        {
            canTalk = world.CanTalk(target, leadId);
            if (needCustomer)
            {
                int customer = Nearest(world, at, selected, s => table.Cold(s) is { } c && !CharacterFacts.Down(c) && !CharacterFacts.Animal(c));
                asCustomer = customer >= 0 && (customer == lead ? canTalk : world.CanTalk(target, table.IdOf(customer)));
            }
        }

        return new TalkFact(target, canTalk, asCustomer, world.RegardsFriendly(target, leadId));
    }

    /// <summary>
    /// The characters of the viewer's faction, by slot: the lead with nothing selected.
    /// </summary>
    static List<int> OwnHumans(World world, Player.PlayerState viewer)
    {
        var table = world.Characters;
        var slots = new List<int>();

        foreach (int slot in table.Slots(ColdColumn.Player))
        {
            if (table.Previous[slot].Alive && table.Cold(slot) is { IsPlayer: true } c && c.Faction == viewer.Faction) slots.Add(slot);
        }

        return slots;
    }

    /// <summary>
    /// The pick-up verbs' facts of the pointed NPC against the selection's last member by slot (what the menu's <c>Selected().LastOrDefault()</c> is).
    /// </summary>
    static PointedVerbFacts? PointedVerbsOf(World world, List<int> selected, CharacterId pointed)
    {
        if (selected.Count == 0 || pointed.IsNone) return null;
        if (!world.Characters.TryResolveNext(pointed, out int slot) || world.Characters.Cold(slot) is not { IsPlayer: false }) return null;

        return world.VerbFactsOf(world.Characters.IdOf(selected[^1]), pointed) is { } facts ? new PointedVerbFacts(pointed, facts) : null;
    }

    /// <summary>
    /// The slot among <paramref name="slots"/> nearest <paramref name="at"/> that <paramref name="accepts"/> (-1: none).
    /// </summary>
    static int Nearest(World world, System.Numerics.Vector3 at, List<int> slots, Func<int, bool> accepts)
    {
        int best = -1;
        float bestDistance = float.MaxValue;

        foreach (int slot in slots)
        {
            if (!accepts(slot)) continue;

            float distance = System.Numerics.Vector3.DistanceSquared(world.DrawnPositionOf(slot), at);
            if (distance >= bestDistance) continue;

            (best, bestDistance) = (slot, distance);
        }

        return best;
    }
}
