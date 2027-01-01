using System.Numerics;
using Meitou.Data.Gameplay.Dialogue;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Dialogue;

/// <summary>
/// The dialogue system's line choice: the line picked, its speaker or interjector, and the checks a line passes.
/// </summary>
public sealed partial class DialogueSystem
{
    /// <summary>
    /// A chosen line, the root it came from (a root's chosen child), who says it, and the interjection nodes the walk went through to reach it
    /// (outermost first), which are stamped used with it (<see cref="MarkUsed"/>).
    /// </summary>
    readonly record struct Picked(DialogueNode Line, DialogueNode? Root, CharacterId Speaker, IReadOnlyList<DialogueNode> Through);

    /// <summary>
    /// Parallel Talk previews use separate stacks. Every recursive walk or reentrant check owns only the tail it appended.
    /// </summary>
    [ThreadStatic]
    static List<Picked>? s_candidates;

    /// <summary>
    /// Chooses a line from <paramref name="list"/> (<c>FUN_14067a0c0</c>, docs/game/dialogue.md "Choosing a line"): the list is sorted by score; the
    /// walk stops at the first line whose score (with the race bonus) is below the best so far; each node's speaker is resolved and the line check
    /// run with that speaker as "me" (the NPC for a player-side line); a passing root descends into its children; every passing line scoring at least
    /// the best so far is a candidate (earlier lower ones stay) and one candidate is picked at random. The checks and the race bonus use the target
    /// the walk started with (<paramref name="target"/>): a line check that retargets (<see cref="SetTarget"/>) changes who the T_TARGET speakers are
    /// for the rest of the walk, not the target the walk tests. A token's walk passes <paramref name="retarget"/> false (see <see cref="Check"/>).
    /// The Talk menu can ask only whether any line passes (<paramref name="firstOnly"/>). The first candidate always survives the score test.
    /// </summary>
    Picked? Pick(World world, Conversation c, IReadOnlyList<DialogueNode> list, int depth = 0, CharacterId? target = null, bool retarget = true,
        bool firstOnly = false)
    {
        if (depth > 8) return null;

        var whom = target ?? c.Player;
        var candidates = s_candidates ??= [];
        int start = candidates.Count;
        int best = int.MinValue;

        try
        {
            for (int i = 0; i < list.Count; i++)
            {
                var node = list[i];
                int score = firstOnly ? 0 : node.Score + RaceBonus(world, node, whom);
                if (!node.IsRoot && score < best) break;

                if (PickNode(world, c, node, depth, whom, retarget, firstOnly) is not { } pick) continue;
                if (firstOnly) return pick;

                if (node.Interjection || node.IsRoot) score += pick.Line.Score + RaceBonus(world, pick.Line, whom);
                if (score < best) continue;

                // Every candidate scoring at least the best so far joins the list and sets the best. Earlier lower ones stay in the draw.
                best = score;
                candidates.Add(pick);
            }

            int count = candidates.Count - start;
            if (count == 0) return null;

            return count == 1 ? candidates[start] : candidates[start + Rng.Int(NextRoll(world, c.Npc), count)];
        }
        finally
        {
            if (candidates.Count > start) candidates.RemoveRange(start, candidates.Count - start);

            // Leave room for unusually wide modded trees without keeping their peak scratch on every worker.
            if (start == 0 && candidates.Capacity > 1024) s_candidates = null;
        }
    }

    /// <summary>
    /// Resolves one candidate, descending through its root or interjection. Only a selected line needs the intervening nodes for marking used.
    /// </summary>
    Picked? PickNode(World world, Conversation c, DialogueNode node, int depth, CharacterId whom, bool retarget, bool firstOnly)
    {
        if (node.Interjection)
        {
            int slot = node.Speaker is >= Talker.Interjector1 and <= Talker.Interjector3 ? node.Speaker - Talker.Interjector1 : 0;
            c.Interjectors[slot] = CharacterId.None;
            if (FindInterjector(world, c, node) is not { } interjector) return null;

            c.Interjectors[slot] = interjector;
            if (Pick(world, c, node.Children, depth + 1, whom, retarget, firstOnly) is not { } inner) return null;
            if (firstOnly) return inner;

            return inner with { Root = inner.Root ?? c.Root, Through = [node, .. inner.Through] };
        }

        if (!SpeakerOf(world, c, node, out var speaker)) return null;

        var me = IsNpcSide(node.Speaker) ? speaker : c.Npc;
        if (!Check(world, c, node, me, whom, retarget)) return null;
        if (!node.IsRoot) return new Picked(node, c.Root, speaker, []);

        var root = c.Root;
        c.Root = node;
        var child = Pick(world, c, node.Children, depth + 1, whom, retarget, firstOnly);
        c.Root = root;

        return child is { } p ? p with { Root = node } : null;
    }

    /// <summary>
    /// +2 when the target's race, or one of its RACE_GROUP, is in the line's <c>target race</c> (<c>FUN_140671bb0</c>).
    /// </summary>
    int RaceBonus(World world, DialogueNode node, CharacterId target) =>
        node.TargetRace.Count > 0 && Cold(world, target)?.Race is { } race && _dialogue.RaceMatches(race.StringId, node.TargetRace) ? 2 : 0;

    /// <summary>
    /// Who says <paramref name="node"/> (<c>FUN_140672bf0</c>); false: nobody (the line is skipped).
    /// </summary>
    bool SpeakerOf(World world, Conversation c, DialogueNode node, out CharacterId speaker)
    {
        speaker = node.Speaker switch
        {
            Talker.Me or Talker.WholeSquad => c.Npc,
            Talker.Target => c.Player,
            Talker.TargetIfPlayer => Cold(world, c.Player) is { IsPlayer: true } ? c.Player : CharacterId.None,
            Talker.Interjector1 or Talker.Interjector2 or Talker.Interjector3 => c.Interjectors[node.Speaker - Talker.Interjector1],
            Talker.TargetWithRace => WithRace(world, node, c.Player),
            _ => CharacterId.None,
        };
        return !speaker.IsNone;
    }

    /// <summary>
    /// T_TARGET_WITH_RACE (<c>FUN_140672bf0</c>): for each listed race in turn, the first member of the target's squad (in squad order, perceived or
    /// not) whose race matches it.
    /// </summary>
    CharacterId WithRace(World world, DialogueNode node, CharacterId target)
    {
        if (target.IsNone) return CharacterId.None;
        var squad = SquadOf(world, target);
        foreach (string listed in node.TargetRace)
            foreach (var m in squad)
                if (Cold(world, m)?.Race is { } r && _dialogue.RaceMatches(r.StringId, listed)) return m;
        return CharacterId.None;
    }

    /// <summary>
    /// An interjector for <paramref name="node"/> (<c>FUN_140679bc0</c>): an awake member of the NPC's own squad, not an animal, not already talking
    /// or interjecting, passing the node's check as the speaker; a <c>dumb</c> character only when the node's <c>is character</c> lists it. Weighted
    /// by distance (1 within 30, 0 beyond ~450, x0.1 for another race).
    /// </summary>
    CharacterId? FindInterjector(World world, Conversation c, DialogueNode node)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(c.Npc, out int n) || table.Cold(n) is not { } owner) return null;
        var at = table.Next[n].Position;
        var weighted = new List<(CharacterId Id, float Weight)>();
        foreach (var m in SquadOf(world, c.Npc))
        {
            if (m == c.Npc || c.Interjectors.Contains(m) || !table.TryResolveNext(m, out int s) || !Awake(table, s) || table.Cold(s) is not { } mc)
                continue;
            if (Talking(m) || mc.Fighter?.IsAnimal == true) continue;
            if (!ListsSpeaker(node, mc.RecordId)) continue;
            float d2 = Vector3.DistanceSquared(table.Next[s].Position, at);
            float w = Math.Clamp((d2 - 202800f) / (900f - 202800f), 0, 1);
            if (mc.Race?.StringId != owner.Race?.StringId) w *= 0.1f;
            if (w <= 0 || !Check(world, c, node, m, c.Player)) continue;
            weighted.Add((m, w));
        }
        if (weighted.Count == 0) return null;
        float pick = Rng.Float(NextRoll(world, c.Npc)) * weighted.Sum(e => e.Weight);
        foreach (var (id, w) in weighted)
        {
            if (pick < w) return id;
            pick -= w;
        }
        return weighted[^1].Id;
    }

    /// <summary>
    /// The is-character list test of an interjector or an arrival banter speaker (<c>FUN_14067e060</c>, <c>FUN_140684d70</c>, <c>FUN_140679bc0</c>,
    /// Verified): a <c>dumb</c> record (<c>FUN_1405e89c0</c> false) speaks a root or an interjection only when the list names it, so an empty list
    /// fails; any other record passes an empty list or one that names it. The line check has no dumb rule (<see cref="Listed"/>).
    /// </summary>
    internal bool ListsSpeaker(DialogueNode node, string record) =>
        node.IsCharacter.Contains(record)
            || node.IsCharacter.Count == 0 && !((node.IsRoot || node.Interjection) && _data.Db.Find(record)?.GetBool("dumb") == true);

    /// <summary>
    /// The line check (<c>FUN_140678f30</c>, docs/game/dialogue.md "Line check") with <paramref name="me"/> as the speaker and <paramref
    /// name="other"/> the target, after BFrizz's Extra Extensions' conditions and variables (its hooks run first): tag masks, the lock, <c>chance
    /// temporary</c>, the record lists, <c>repetition limit</c>, <c>target is type</c>, <c>chance permanent</c>, then the conditions. <paramref
    /// name="retarget"/> false is the flag the token expander passes (<c>FUN_14067a530</c>): a <c>target race</c> hit in the target's squad passes
    /// the line but does not become the target.
    /// </summary>
    bool Check(World world, Conversation c, DialogueNode node, CharacterId me, CharacterId other, bool retarget = true)
    {
        var table = world.Characters;
        if (!_extraChecks.ConditionsPass(world, node, me, other) || !_extraChecks.TagConditionsPass(world, node, me, other)) return false;
        if (!VariablesHold(world, node)) return false;
        if (!table.TryResolveNext(me, out int ms) || table.Cold(ms) is not { } mc) return false;
        var tc = Cold(world, other);
        if (!SpeakerPasses(world, c, node, me, ms, mc, tc, other)) return false;
        if (node.TargetCarryingCharacter.Count > 0 && !CarrierFound(world, c, node, me, other)) return false;

        if (node.WorldStates.Count > 0)
        {
            var side = world.Players.OfCharacter(tc) ?? world.Players.OfCharacter(mc) ?? ConversationFaction(world, c);
            if (!WorldStatesHold(node, side?.Index ?? -1)) return false;
        }

        if ((node.TargetHasItemFunction != 0 || node.TargetHasItem.Count > 0) && !ItemsFound(world, c, node, me, other)) return false;
        if (node.TargetRace.Count > 0 && !(tc?.Race is { } targetRace && _dialogue.RaceMatches(targetRace.StringId, node.TargetRace))
            && !RaceFound(world, c, node, me, other, retarget))
        {
            return false;
        }
        return LastChecksPass(world, c, node, me, mc, tc, other);
    }

    /// <summary>
    /// Check the line for its human audience, or against the shared world when no human is involved.
    /// </summary>
    bool WorldStatesHold(DialogueNode node, int playerFaction)
    {
        var states = _population?.States ?? _data.States;
        var tests = node.WorldStates;

        for (int i = 0; i < tests.Count; i++)
        {
            var (state, value) = tests[i];
            if (!IWorldStates.Passes(states, _data.Db, state, value ? 1 : 0, playerFaction)) return false;
        }

        return true;
    }

    /// <summary>
    /// BFrizz's Extra Extensions variable conditions (docs/game/dialogue.md "Variables"), ANDed onto the line check's first test: each variable's
    /// current value (<see cref="World.Variables"/>) against the reference's val0.
    /// </summary>
    bool VariablesHold(World world, DialogueNode node)
    {
        foreach (var test in node.Variables)
        {
            if (!test.Holds(world.Variables.Value(_data.Db, test.Variable))) return false;
        }
        return true;
    }

    /// <summary>
    /// The line check's tests of the speaker <paramref name="mc"/> (slot <paramref name="ms"/>), in order: personality, the squad's tags on the
    /// target, the lock, one at a time, <c>chance temporary</c>, the town, the factions, the packages and the speaker list.
    /// </summary>
    bool SpeakerPasses(
        World world, Conversation c, DialogueNode node, CharacterId me, int ms, CharacterCold mc, CharacterCold? tc, CharacterId other)
    {
        if (ChecksPersonality(node))
        {
            uint bit = 1u << PersonalityOf(world, me, mc);
            if (node.PersonalityRequired != 0 && (node.PersonalityRequired & bit) == 0) return false;
            if ((node.PersonalityForbidden & bit) != 0) return false;
        }

        // DC_HAS_TAG (FUN_140674c50): the speaker squad's long-term tags on the target hold every required tag and no forbidden one; never noted:
        // only lines that require nothing pass; no target: not tested.
        if ((node.MemoryRequired | node.MemoryForbidden) != 0 && tc is not null)
        {
            if (Memory.Find(world, mc.SquadId, other) is not { } known)
            {
                if (node.MemoryRequired != 0) return false;
            }
            else if ((known.Long & node.MemoryRequired) != node.MemoryRequired || (known.Long & node.MemoryForbidden) != 0) return false;
        }
        if (node.IsRoot && IsLocked(world, mc, tc, node)) return false;
        if (node.OneAtATime && node.IsRoot && RootLive(world, c, node)) return false;
        if (node.ChanceTemporary < 99 && !ChanceHolds(world, c, me, node.ChanceTemporary)) return false;
        if (node.InTownOf.Count > 0 && !InTownOf(world, me, node.InTownOf)) return false;
        if (node.MyFaction.Count > 0 && !node.MyFaction.Contains(FactionId(mc.Faction))) return false;
        if (node.TargetFaction.Count > 0 && (tc is null || !node.TargetFaction.Contains(FactionId(tc.Faction)))) return false;
        if (node.HasPackage.Count > 0 && !node.HasPackage.Overlaps(SetOf(world, ms).Packages)) return false;
        return Listed(node, mc.RecordId);
    }

    /// <summary>
    /// Whether the root <paramref name="node"/> is locked on <paramref name="mc"/> for the conversation's scope (<see cref="ClanScope"/>).
    /// </summary>
    static bool IsLocked(World world, CharacterCold mc, CharacterCold? tc, DialogueNode node)
    {
        int scope = ClanScope(world, mc, tc);
        if (scope > 0) return mc.ClanDialogueLocks?.TryGetValue((scope, node.StringId), out bool clanLocked) == true ? clanLocked : node.Locked;

        return mc.DialogueLocks?.TryGetValue(node.StringId, out bool locked) == true ? locked : node.Locked;
    }

    /// <summary>
    /// The line check's is-character test (<c>FUN_140678f30</c>): an empty list or one that names the speaker, so a dumb NPC answers its own
    /// conversations, such as Agnu's recruitment (#446).
    /// </summary>
    static bool Listed(DialogueNode node, string record) => node.IsCharacter.Count == 0 || node.IsCharacter.Contains(record);

    /// <summary>
    /// <c>target carrying character</c>: each listed character in turn, the first member of the target's squad (perceived) carrying it becomes the
    /// target; any hit passes.
    /// </summary>
    bool CarrierFound(World world, Conversation c, DialogueNode node, CharacterId me, CharacterId other)
    {
        bool carried = false;
        foreach (string listed in node.TargetCarryingCharacter)
        {
            foreach (var m in Known(world, me, other))
            {
                if (Cold(world, m) is { Carrying.IsNone: false } carrier && Cold(world, carrier.Carrying) is { } body && body.RecordId == listed)
                {
                    SetTarget(c, me, m);
                    carried = true;
                    break;
                }
            }
        }
        return carried;
    }

    /// <summary>
    /// <c>target has item</c> and its function: one ordered pass over the target's squad (FUN_140678f30): per member the function is seen first
    /// (sticky), then the listed items; the first member holding a listed item (any member when the line lists none) becomes the target and ends the
    /// pass. The line needs both flags.
    /// </summary>
    bool ItemsFound(World world, Conversation c, DialogueNode node, CharacterId me, CharacterId other)
    {
        bool itemOk = node.TargetHasItem.Count == 0, typeOk = node.TargetHasItemFunction == 0;
        foreach (var m in Known(world, me, other))
        {
            var items = Cold(world, m)?.Inventory;
            if (!typeOk && items is not null && items.Items.Any(i => _data.Db.Find(i.Record)?.GetInt("item function") == node.TargetHasItemFunction))
                typeOk = true;
            if (!itemOk && items is not null) itemOk = Listed(items).Any(i => node.TargetHasItem.Contains(i.Record));
            if (!itemOk) continue;
            SetTarget(c, me, m);
            break;
        }
        return itemOk && typeOk;
    }

    /// <summary>
    /// <c>target race</c> when the target itself is of none (it passes with no side effect): per listed race in turn the first member of its squad
    /// of that race becomes the target (the last race to hit decides), unless <paramref name="retarget"/> is false (a token's walk).
    /// </summary>
    bool RaceFound(World world, Conversation c, DialogueNode node, CharacterId me, CharacterId other, bool retarget)
    {
        bool hit = false;
        foreach (string listed in node.TargetRace)
        {
            foreach (var m in Known(world, me, other))
            {
                if (Cold(world, m)?.Race is { } r && _dialogue.RaceMatches(r.StringId, listed))
                {
                    if (retarget) SetTarget(c, me, m);
                    hit = true;
                    break;
                }
            }
        }
        return hit;
    }

    /// <summary>
    /// Whether a line's chance of <paramref name="percent"/> holds for its speaker <paramref name="me"/>: a dialogue roll, or any chance above 0
    /// under <see cref="Conversation.HoldChances"/>.
    /// </summary>
    bool ChanceHolds(World world, Conversation c, CharacterId me, float percent) =>
        c.HoldChances ? percent > 0 : Rng.Float(NextRoll(world, me)) * 100 < percent;

    /// <summary>
    /// The line check's last tests, in order: the speaker's race and subrace, the cooldown, <c>target is type</c>, <c>chance permanent</c>, then
    /// the conditions.
    /// </summary>
    bool LastChecksPass(World world, Conversation c, DialogueNode node, CharacterId me, CharacterCold mc, CharacterCold? tc, CharacterId other)
    {
        if (node.MyRace.Count > 0 && (mc.Race is null || !_dialogue.RaceMatches(mc.Race.StringId, node.MyRace))) return false;
        if (node.MySubrace.Count > 0 && (mc.Race is null || !node.MySubrace.Contains(mc.Race.StringId))) return false;
        if (node.CooldownHours > 0 && TryLastUse(world, mc, tc, node.StringId, out double last) && world.GameHours - last < node.CooldownHours)
            return false;
        if (node.TargetIsType > 0)
        {
            if (tc is null) return false;
            // Slave (6) also takes a target whose slave state is slave or escaped, and an accepted
            // slave line is final: chance permanent and the conditions are not looked at.
            if (node.TargetIsType == 6) return tc.SlaveState is 1 or 2 || (int)tc.NpcClass == 6;
            if ((int)tc.NpcClass != node.TargetIsType) return false;
        }
        if (node.ChancePermanent < 99)
        {
            var key = (me, node.StringId);
            bool passed;
            if (s_trial is { } trial)
            {
                if (!_permanent.TryGetValue(key, out passed) && !trial.Permanent.TryGetValue(key, out passed))
                    trial.Permanent[key] = passed = ChanceHolds(world, c, me, node.ChancePermanent);
            }
            else if (!_permanent.TryGetValue(key, out passed))
            {
                _permanent[key] = passed = ChanceHolds(world, c, me, node.ChancePermanent);
            }

            if (!passed) return false;
        }

        var conditions = node.Conditions;
        for (int i = 0; i < conditions.Count; i++)
        {
            if (!Condition(world, c, conditions[i], me, mc, other)) return false;
        }

        return true;
    }

    /// <summary>
    /// A line check found <paramref name="member"/> of the target's squad (<c>FUN_140671930</c>): it becomes the conversation's target unless it is
    /// the NPC itself or already the target. The state written is <paramref name="me"/>'s, so only a check of the conversation's NPC retargets (an
    /// interjector candidate's own state is not the conversation's). Happens when the test matches, even if a later test of the line fails.
    /// </summary>
    static void SetTarget(Conversation c, CharacterId me, CharacterId member)
    {
        if (me == c.Npc && !member.IsNone && member != c.Npc) c.Player = member;
    }

    /// <summary>
    /// What a <c>target has item</c> test scans (<c>FUN_140745f70</c>): the inventory's own flat list, then the worn backpack's own list; no
    /// container deeper.
    /// </summary>
    static IEnumerable<Items.ItemInstance> Listed(Items.Inventory inventory) =>
        inventory.Backpack?.Contents is { } bag ? inventory.Items.Concat(bag.Items) : inventory.Items;

    /// <summary>
    /// The character's cold state; null when the id no longer resolves.
    /// </summary>
    internal static CharacterCold? Cold(World world, CharacterId id) =>
        world.Characters.TryResolveNext(id, out int s) ? world.Characters.Cold(s) : null;

    /// <summary>
    /// The members of <paramref name="id"/>'s squad (itself alone without one).
    /// </summary>
    static IReadOnlyList<CharacterId> SquadOf(World world, CharacterId id) =>
        Cold(world, id) is { SquadId: >= 0 } c && world.Squads.Find(c.SquadId) is { } squad ? squad.Members : [id];

    /// <summary>
    /// The members of <paramref name="target"/>'s squad that <paramref name="me"/> knows (<c>FUN_140855960</c> with its flag clear, as every squad
    /// search of the line check calls it): the target itself, <paramref name="me"/>, and the members its senses hold an entry of
    /// (<see cref="CharacterFacts.Knows"/>).
    /// </summary>
    static KnownMembers Known(World world, CharacterId me, CharacterId target)
    {
        if (!world.Characters.TryResolveNext(me, out int ms)) return default;

        return new KnownMembers(world, ms, me, target, SquadOf(world, target));
    }

    /// <summary>
    /// Walks the perceived squad in member order without allocating a predicate and iterator for each check.
    /// </summary>
    struct KnownMembers(World world, int slot, CharacterId me, CharacterId target, IReadOnlyList<CharacterId>? members)
    {
        /// <summary>
        /// Next squad member to consider.
        /// </summary>
        int _next;

        /// <summary>
        /// The last perceived member.
        /// </summary>
        public CharacterId Current { get; private set; }

        /// <summary>
        /// Each search advances its own copy.
        /// </summary>
        public readonly KnownMembers GetEnumerator() => this;

        /// <summary>
        /// Finds the next member. An unresolved speaker leaves the squad empty.
        /// </summary>
        public bool MoveNext()
        {
            if (members is null) return false;

            while (_next < members.Count)
            {
                var member = members[_next++];
                if (member != target && member != me && !CharacterFacts.Knows(world, slot, member)) continue;

                Current = member;
                return true;
            }

            return false;
        }
    }

    /// <summary>
    /// Whether a line checks the personality tag of its speaker.
    /// </summary>
    static bool ChecksPersonality(DialogueNode node) => (node.PersonalityRequired | node.PersonalityForbidden) != 0;

    /// <summary>
    /// The character's personality tag (<see cref="Personality"/>): rolled from its own record, else its faction's.
    /// </summary>
    int PersonalityOf(World world, CharacterId id, CharacterCold cold) => Personality.Of(world, _data.Db, id, cold, FactionId(cold.Faction));

    /// <summary>
    /// The record id of <paramref name="faction"/>, empty for a missing one.
    /// </summary>
    string FactionId(int faction) => _data.Relations.Knows(faction) ? _data.FactionRecord(faction).Id : "";

    /// <summary>
    /// The placed town whose radius holds <paramref name="at"/> (the game's position lookup, <see cref="PopulationData.TownAt"/>: the town status of
    /// a character), or -1.
    /// </summary>
    int TownAt(Vector3 at) => _data.TownAt(at);

    /// <summary>
    /// The speaker's status town must belong to a listed faction (FUN_140795050). A clan outpost also matches the player record
    /// its faction was created from.
    /// </summary>
    bool InTownOf(World world, CharacterId speaker, IReadOnlySet<string> factions)
    {
        int owner = StatusTownOf(world, speaker).Owner(world, _data);
        if (owner < 0) return false;

        return factions.Contains(FactionId(owner)) || _data.Relations.IsClan(owner) && factions.Contains(Data.Gameplay.FactionData.PlayerId);
    }
}
