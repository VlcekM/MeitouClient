using System.Numerics;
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
/// that changes the system's dice and puts them back, so the parallel fills only read the answers). Nearby NPCs around the seat's view are
/// pre-populated through <see cref="TalkCache"/> so hovering a talkable NPC needs no server round-trip.
/// </summary>
internal sealed class TalkViews
{
    /// <summary>
    /// No facts: a viewer that shows no NPC.
    /// </summary>
    public static readonly TalkViews None = new([], null);

    /// <summary>
    /// Radius around the seat's camera within which talkable NPCs have <see cref="CharacterSnapshot.CanTalk"/> pre-published (matches
    /// <c>PointerView.OutlineReach</c>).
    /// </summary>
    const float HoverTalkReach = 2000f;

    /// <summary>
    /// Fact count above which <see cref="_facts"/> is sorted by character slot for binary search in <see cref="Of"/>.
    /// </summary>
    const int BinarySearchThreshold = 4;

    /// <summary>
    /// Precomputed lead candidate of the viewer's selection (or faction when nothing is selected).
    /// </summary>
    readonly record struct LeadCandidate(CharacterId Id, Vector3 Position, CharacterId Carrying, bool CanBeCustomer);

    /// <summary>
    /// The non-neutral facts of the shown and nearby talkable characters; sorted by <see cref="CharacterId.Slot"/> when longer than
    /// <see cref="BinarySearchThreshold"/>.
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
    /// The published facts of NPCs with at least one non-neutral talk or friendly fact.
    /// </summary>
    internal ReadOnlySpan<TalkFact> Facts => _facts;

    /// <summary>
    /// The facts about <paramref name="id"/>; null when it has only neutral (false) facts.
    /// </summary>
    public TalkFact? Of(CharacterId id)
    {
        if (_facts.Length <= BinarySearchThreshold)
        {
            foreach (var fact in _facts)
            {
                if (fact.Character == id) return fact;
            }

            return null;
        }

        int lo = 0, hi = _facts.Length - 1;
        while (lo <= hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            int slot = _facts[mid].Character.Slot;
            if (slot == id.Slot) return _facts[mid].Character == id ? _facts[mid] : null;
            if (slot < id.Slot) lo = mid + 1;
            else hi = mid - 1;
        }

        return null;
    }

    /// <summary>
    /// The facts of the characters <paramref name="viewer"/> shows (its pointed and inspected NPCs fresh, plus talkable NPCs near its view and
    /// <paramref name="highlight"/> through <see cref="TalkCache"/>), asked between ticks.
    /// </summary>
    public static TalkViews Of(World world, Player.PlayerState viewer, CharacterId pointed, Vector3? highlight)
    {
        var viewCentre = viewer.Seat.ViewPosition ?? (viewer.Seat.Id == 0 ? world.ViewPosition : null);
        if (pointed.IsNone && viewer.Inspected.IsNone && highlight is null && viewCentre is null) return None;

        var selected = SelectedHumans(world, viewer);
        var verbs = PointedVerbsOf(world, selected, pointed);
        var leadSlots = selected.Count > 0 ? selected : OwnHumans(world, viewer);
        if (leadSlots.Count == 0) return verbs is null ? None : new TalkViews([], verbs);

        var cache = viewer.Seat.TalkCache ??= new TalkCache();
        var nearby = world.HasDialogue ? cache.KeptNearby(world, viewer.Seat, viewCentre, highlight) : null;
        bool targeted = !pointed.IsNone || !viewer.Inspected.IsNone;
        if (!targeted && !world.HasDialogue) return None;

        var leads = targeted || nearby is null ? BuildLeads(world, leadSlots, fromSelection: selected.Count > 0) : [];
        int version = world.TalkVersion;
        long money = viewer.Money;
        List<TalkFact>? facts = null;

        if (targeted)
        {
            facts = new List<TalkFact>(8);
            AddFreshFact(world, pointed, leads, cache, version, money, facts);
            if (viewer.Inspected != pointed) AddFreshFact(world, viewer.Inspected, leads, cache, version, money, facts);
        }

        if (world.HasDialogue)
        {
            nearby ??= GatherNearby(world, viewer, highlight, viewCentre, leads, cache, version, money);
            cache.Prune(world.Tick);
            if (facts is null) return cache.NearbyView ??= MakeView(nearby, null);

            foreach (var fact in nearby)
            {
                if (fact.Character != pointed && fact.Character != viewer.Inspected) facts.Add(fact);
            }
        }

        return MakeView(facts!, verbs);
    }

    /// <summary>
    /// Sorts the immutable copy for lookup. Keep the cached list in gathering order for a later publish with fresh facts.
    /// </summary>
    static TalkViews MakeView(List<TalkFact> facts, PointedVerbFacts? verbs)
    {
        if (facts.Count == 0 && verbs is null) return None;

        var shown = facts.ToArray();
        if (shown.Length > BinarySearchThreshold) Array.Sort(shown, static (a, b) => a.Character.Slot.CompareTo(b.Character.Slot));

        return new TalkViews(shown, verbs);
    }

    /// <summary>
    /// Evaluates <paramref name="shown"/> fresh (pointed or inspected NPC, including <see cref="TalkFact.CanTalkAsCustomer"/> and
    /// <see cref="TalkFact.RegardsLead"/>), updates <paramref name="cache"/> and appends to <paramref name="facts"/> when non-neutral.
    /// </summary>
    static void AddFreshFact(World world, CharacterId shown, LeadCandidate[] leads, TalkCache cache, int version, long money, List<TalkFact> facts)
    {
        if (shown.IsNone) return;
        if (!world.Characters.TryResolveNext(shown, out int slot) || world.Characters.Cold(slot) is not { IsPlayer: false } cold) return;

        var at = world.DrawnPositionOf(slot);
        int leadIndex = Nearest(at, leads, customerOnly: false);
        if (leadIndex < 0) return;

        var lead = leads[leadIndex];
        bool canTalk = false;
        bool asCustomer = false;

        if (cold.Medical is not { Incapacitated: true } && !Carrying.CarrySystem.Asleep(world.Characters, slot))
        {
            canTalk = world.CanTalk(shown, lead.Id);
            cache.Store(shown, slot, lead.Id, canTalk, version, money, lead.Carrying, world.Tick);

            int customerIndex = lead.CanBeCustomer ? leadIndex : Nearest(at, leads, customerOnly: true);
            asCustomer = customerIndex >= 0 && (customerIndex == leadIndex ? canTalk : world.CanTalk(shown, leads[customerIndex].Id));
        }

        bool regardsLead = world.RegardsFriendly(shown, lead.Id);
        if (canTalk || asCustomer || regardsLead) facts.Add(new TalkFact(shown, canTalk, asCustomer, regardsLead));
    }

    /// <summary>
    /// The facts of the talkable NPCs round the seat's view and highlight (<see cref="AddNearbyCircles"/>), kept for a server's next publishes.
    /// </summary>
    static List<TalkFact> GatherNearby(World world, Player.PlayerState viewer, Vector3? highlight, Vector3? viewCentre, LeadCandidate[] leads,
        TalkCache cache, int version, long money)
    {
        var facts = new List<TalkFact>(8);
        AddNearbyCircles(world, viewer, highlight, viewCentre, leads, cache, version, money, facts);
        cache.KeepNearby(world.Tick, viewCentre, highlight, facts);

        return facts;
    }

    /// <summary>
    /// Scans the seat's view and highlight circles for nearby talkable NPCs, merging them when their centres match so each slot is checked once.
    /// </summary>
    static void AddNearbyCircles(World world, Player.PlayerState viewer, Vector3? highlight, Vector3? viewCentre, LeadCandidate[] leads,
        TalkCache cache, int version, long money, List<TalkFact> facts)
    {
        float hoverReach = HoverReachOf(world, viewer);

        if (highlight is { } hl && viewCentre is { } vc)
        {
            if (Vector3.DistanceSquared(hl, vc) <= 1f)
            {
                AddNearby(world, hl, MathF.Max(hoverReach, viewer.HighlightReach), leads, cache, version, money, facts);
                return;
            }

            AddNearby(world, hl, viewer.HighlightReach, leads, cache, version, money, facts);
            AddNearby(world, vc, hoverReach, leads, cache, version, money, facts);
            return;
        }

        if (highlight is { } onlyHighlight)
            AddNearby(world, onlyHighlight, viewer.HighlightReach, leads, cache, version, money, facts);
        else if (viewCentre is { } onlyView)
            AddNearby(world, onlyView, hoverReach, leads, cache, version, money, facts);
    }

    /// <summary>
    /// Pre-populates <see cref="TalkFact.CanTalk"/> for every awake, standing NPC within <paramref name="radius"/> of <paramref name="centre"/>,
    /// using <paramref name="cache"/> so steady scenes run almost no dialogue dry-runs. Only talkable NPCs are added to <paramref name="facts"/>.
    /// </summary>
    static void AddNearby(World world, Vector3 centre, float radius, LeadCandidate[] leads, TalkCache cache, int version, long money,
        List<TalkFact> facts)
    {
        var table = world.Characters;
        bool server = world.Settings.Server is not null;
        float reach = radius * radius;
        long tick = world.Tick;
        int previous = facts.Count;
        int index = 0;

        foreach (int slot in LivingAround(world, centre, radius))
        {
            if (table.Cold(slot) is not { IsPlayer: false } cold) continue;
            if (cold.Medical is { Incapacitated: true } || Carrying.CarrySystem.Asleep(table, slot)) continue;

            var drawn = world.DrawnPositionOf(slot);
            if (Vector3.DistanceSquared(drawn, centre) > reach) continue;

            // Both circles visit slots in order. Only the first circle's prefix can contain a duplicate.
            while (index < previous && facts[index].Character.Slot < slot) index++;

            var id = table.IdOf(slot);
            if (index < previous && facts[index].Character == id) continue;

            var lead = leads[Nearest(drawn, leads, customerOnly: false)];
            if (!cache.TryGet(id, lead.Id, version, money, lead.Carrying, tick, server, out bool canTalk))
            {
                canTalk = world.MayTalk(slot) && world.CanTalk(id, lead.Id);
                cache.Store(id, slot, lead.Id, canTalk, version, money, lead.Carrying, tick);
            }

            if (canTalk) facts.Add(new TalkFact(id, true, lead.CanBeCustomer, false));
        }
    }

    /// <summary>
    /// This thread's list behind <see cref="LivingAround"/>.
    /// </summary>
    [ThreadStatic]
    static List<int>? s_around;

    /// <summary>
    /// Living candidates in ascending slot order. The seat grid can discard those outside the horizontal radius before sorting or touching
    /// the NPC's cold state. <see cref="World.DrawnPositionOf"/> adjusts only the height.
    /// Holds until the thread's next call.
    /// </summary>
    static List<int> LivingAround(World world, Vector3 centre, float radius)
    {
        var around = s_around ??= [];
        around.Clear();
        if (world.SeatGrid is { } grid)
        {
            grid.QueryWithin(centre.X, centre.Z, radius, ref around, static (int slot, ref List<int> into) => into.Add(slot));
            around.Sort();

            return around;
        }

        var state = world.Characters.Previous;
        for (int slot = 0; slot < world.Characters.HighWater; slot++)
        {
            if (!state[slot].Alive) continue;

            var at = state[slot].Position;
            if (MathF.Abs(at.X - centre.X) <= radius && MathF.Abs(at.Z - centre.Z) <= radius) around.Add(slot);
        }

        return around;
    }

    /// <summary>
    /// The hover pre-publish reach for <paramref name="viewer"/>: <see cref="HoverTalkReach"/>, clamped to its character draw reach when smaller.
    /// </summary>
    static float HoverReachOf(World world, Player.PlayerState viewer)
    {
        if (viewer.Seat.Reach is { Near: > 0 } reach) return MathF.Min(HoverTalkReach, reach.Near);
        if (viewer.Seat.Id == 0 && world.NearRadius > 0) return MathF.Min(HoverTalkReach, world.NearRadius);

        return HoverTalkReach;
    }

    /// <summary>
    /// Builds the precomputed <see cref="LeadCandidate"/> array from <paramref name="slots"/> so <see cref="World.DrawnPositionOf"/> is called once
    /// per lead instead of once per NPC.
    /// </summary>
    static LeadCandidate[] BuildLeads(World world, List<int> slots, bool fromSelection)
    {
        var table = world.Characters;
        var leads = new LeadCandidate[slots.Count];

        for (int i = 0; i < slots.Count; i++)
        {
            int slot = slots[i];
            var cold = table.Cold(slot);
            bool customer = fromSelection && cold is not null && !CharacterFacts.Down(cold) && !CharacterFacts.Animal(cold);
            leads[i] = new LeadCandidate(table.IdOf(slot), world.DrawnPositionOf(slot), cold?.Carrying ?? CharacterId.None, customer);
        }

        return leads;
    }

    /// <summary>
    /// The viewer's selected characters (human ones, as <c>Selected</c> shows them), by slot.
    /// </summary>
    static List<int> SelectedHumans(World world, Player.PlayerState viewer)
    {
        var slots = new List<int>(viewer.Selection.Count);

        foreach (var id in viewer.Selection)
        {
            if (world.Characters.TryResolveNext(id, out int slot) && world.Characters.Cold(slot) is { IsPlayer: true }) slots.Add(slot);
        }

        SortedIndices.SortUnique(slots);
        return slots;
    }

    /// <summary>
    /// The characters of the viewer's faction, by slot: the lead with nothing selected.
    /// </summary>
    static List<int> OwnHumans(World world, Player.PlayerState viewer)
    {
        var table = world.Characters;
        var slots = new List<int>();

        if (viewer.Faction >= 0 && world.SeatCensus?.TryGetValue(viewer.Seat.Faction, out var census) == true && census.Slots is { } candidates)
        {
            foreach (int slot in candidates) Take(slot);
        }
        else
        {
            foreach (int slot in table.Slots(ColdColumn.Player)) Take(slot);
        }

        return slots;

        void Take(int slot)
        {
            if (table.Previous[slot].Alive && table.Cold(slot) is { IsPlayer: true } c && c.Faction == viewer.Faction) slots.Add(slot);
        }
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
    /// Index in <paramref name="leads"/> nearest <paramref name="at"/>, optionally restricted to standing non-animal selected customers (-1: none).
    /// </summary>
    static int Nearest(Vector3 at, LeadCandidate[] leads, bool customerOnly)
    {
        int best = -1;
        float bestDistance = float.MaxValue;

        for (int i = 0; i < leads.Length; i++)
        {
            if (customerOnly && !leads[i].CanBeCustomer) continue;

            float distance = Vector3.DistanceSquared(leads[i].Position, at);
            if (distance >= bestDistance) continue;

            (best, bestDistance) = (i, distance);
        }

        return best;
    }
}
