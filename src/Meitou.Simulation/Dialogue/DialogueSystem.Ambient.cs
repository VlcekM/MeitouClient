using System.Numerics;
using Meitou.Data.Gameplay.Dialogue;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Perception;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Dialogue;

/// <summary>
/// A line on show over a character's head (docs/game/dialogue.md "Ambient conversations"): <see cref="Large"/> for the events that use the large
/// font, <see cref="Interrupting"/> for the interrupting set, whose bubbles fade over a longer range and stay on screen.
/// </summary>
public sealed record SpeechBubble(CharacterId Speaker, string Text, bool Large, bool Interrupting = false);

/// <summary>
/// The dialogue system's ambient conversations: event lines said as bubbles over heads (the sight events fired by
/// <see cref="Perception.SightSystem"/>, the crime events cutting in, getting up), their cooldowns, the starter test and crowd triggers.
/// </summary>
public sealed partial class DialogueSystem
{
    /// <summary>
    /// A speech-bubble conversation under way (docs/game/dialogue.md "Ambient conversations"): the line said next, by whom, and when; once said
    /// (<see cref="Said"/>), the line whose wait runs until <paramref name="DueTick"/>. <paramref name="Chained"/>: a line after the first, which
    /// the original runs on its speaker's own dialogue state (<c>FUN_140684720</c>); the first runs on the owner's (<c>FUN_140683f90</c>).
    /// </summary>
    sealed record Bubble(Conversation C, DialogueNode Line, long DueTick, CharacterId Speaker, bool Chained = false)
    {
        /// <summary>
        /// The first line of an event fired with the speaker taken as conscious (<see cref="DialogueEvent.AwakeAtSource"/>): said even though the
        /// speaker is out cold by now, as the original said it before the knock-out.
        /// </summary>
        public bool AwakeAtSource { get; init; }

        /// <summary>
        /// The interjection nodes the line's pick went through, stamped used with it (<see cref="MarkUsed"/>).
        /// </summary>
        public IReadOnlyList<DialogueNode> Through { get; init; } = [];

        /// <summary>
        /// A non-monologue root's first line said outside a player conversation, left waiting on choices no window shows (<see cref="Hold"/>):
        /// never due again, it keeps its speaker talking until something ends the conversation.
        /// </summary>
        public bool Held { get; init; }

        /// <summary>
        /// The line was said by <see cref="Speaker"/>, who keeps the conversation through its wait; at <see cref="DueTick"/> the chain moves on
        /// (<see cref="MoveOnAfterWait"/>).
        /// </summary>
        public bool Said { get; init; }
    }

    /// <summary>
    /// The speech-bubble conversations under way.
    /// </summary>
    readonly List<Bubble> _bubbles = [];
    /// <summary>
    /// EV_SPEECH_INTERRUPTED_ATTACKED_BY_TARGET: said at an attacker that is the partner of the conversation it broke (<see cref="SpeechInterrupted"/>).
    /// </summary>
    const int AttackedByTarget = 28;
    /// <summary>
    /// EV_SPEECH_INTERRUPTED_ATTACKED_BY_STRANGERS: said at any other attacker that broke a conversation (<see cref="SpeechInterrupted"/>).
    /// </summary>
    const int AttackedByStrangers = 29;
    /// <summary>
    /// The events whose conversation an attack does not break (<c>FUN_1406855c0</c>, <b>Verified</b>): 15 I_DEFEATED_SQUAD, 16 LAUNCH_ATTACK,
    /// 17 INTRUDER_FOUND, 24 GET_UP_FIGHT, 66 I_SEE_ENEMY_PLAYER.
    /// </summary>
    static readonly int[] UninterruptedByAttack = [15, 16, 17, 24, 66];
    /// <summary>
    /// The lines on show: the text and the tick it goes, whether it keeps its speaker from starting a conversation (the game's lines always; a
    /// mod's unless it asked otherwise, <see cref="SpeechOptions.Holds"/>) and whether a code mod said it (event 0). Display only: follows from
    /// the bubbles, so not hashed.
    /// </summary>
    readonly SortedDictionary<CharacterId, (string Text, long Until, bool Large, bool Interrupting, int Event, bool Holds, bool ByMod)> _shown =
        new(Comparer<CharacterId>.Create(CompareIds));
    /// <summary>
    /// The code mods' speech chains (<see cref="StartChain"/>).
    /// </summary>
    readonly SpeechChains _chains = new();
    /// <summary>
    /// The speech bubbles <see cref="PublishSpeech"/> last handed out, given again while <see cref="_shown"/> is unchanged; never changed once
    /// published (the host reads them on its own thread).
    /// </summary>
    IReadOnlyList<SpeechBubble> _publishedSpeech = [];
    /// <summary>
    /// Whether <see cref="_shown"/> changed since <see cref="_publishedSpeech"/> was made.
    /// </summary>
    bool _speechChanged;
    /// <summary>
    /// The per-event cooldowns (the original's Dialogue <c>+0xd0</c>): the tick until which a character's event is refused, kept only while it runs.
    /// Hashed.
    /// </summary>
    readonly SortedDictionary<(CharacterId Npc, int Event), long> _eventCooldown =
        new(Comparer<(CharacterId, int)>.Create((a, b) => CompareIds(a.Item1, b.Item1) is var c and not 0 ? c : a.Item2.CompareTo(b.Item2)));

    /// <summary>
    /// The event of a crowd trigger's lines (EV_CROWD_TRIGGERED).
    /// </summary>
    const int CrowdTriggered = 74;
    /// <summary>
    /// EV_UNLOCK_MY_CAGE_OR_SHACKLES: a freed prisoner's thanks, which also makes its squad remember the liberator (<see cref="Freed"/>).
    /// </summary>
    const int UnlockMyCageOrShackles = 13;
    /// <summary>
    /// EV_UNLOCK_MY_CAGE_ATTEMPT: what a captive says at a picker whose roll failed, from inside its locked cage.
    /// </summary>
    const int UnlockMyCageAttempt = 14;
    /// <summary>
    /// The event of a contract's end talk (EV_CONTRACT_JOB_ENDED).
    /// </summary>
    public const int ContractJobEnded = 30;
    /// <summary>
    /// The event a hired squad's member says at one of its employer's faction it sees turn on its own (the contract packages' slot +0x40,
    /// <c>FUN_140289620</c>).
    /// </summary>
    internal const int Betrayal = 31;
    /// <summary>
    /// DC 16 TARGET_IN_TALKING_RANGE's range (the squared 67600 of <c>DAT_1416fdfec</c>, 260 units).
    /// </summary>
    const float TalkingRange = 260;

    /// <summary>
    /// The events whose bubbles use the large font (<c>FUN_1406713a0</c>, <b>Verified</b>); the others use the medium one.
    /// </summary>
    static bool IsLarge(int ev) => ev is 2 or 11 or 17 or 26 or 31 or 34 or 36 or 40 or 45 or 74;

    /// <summary>
    /// The interrupting set (<c>FUN_1406712f0</c>, <b>Verified</b>): the large-font events and 6, 13, 30, 46, 48, 51, 54.
    /// </summary>
    static bool IsInterrupting(int ev) => IsLarge(ev) || ev is 6 or 13 or 30 or 46 or 48 or 51 or 54;

    /// <summary>
    /// The lines on show, for the renderer's speech bubbles: the last list while they have not changed.
    /// </summary>
    public IReadOnlyList<SpeechBubble> PublishSpeech()
    {
        if (!_speechChanged) return _publishedSpeech;

        _speechChanged = false;
        return _publishedSpeech = _shown.Count == 0
            ? []
            : [.. _shown.Select(s => new SpeechBubble(s.Key, s.Value.Text, s.Value.Large, s.Value.Interrupting))];
    }

    /// <summary>
    /// A campaign's <c>dialog announcement</c> (docs/game/factions-squads-towns.md "Campaigns", announcement): <paramref name="dialogueId"/> fired as
    /// event 2 by <paramref name="npc"/> with no target. The lines' conditions ask about the player of the campaign's target faction when it is a
    /// played one, else about any player's (<see cref="Conversation.Side"/>). Its lines are said one after another as speech bubbles. Their effects
    /// run as said (an <c>interrupt</c> makes the next talk with the speaker that dialogue). An animal never announces (in the original only the
    /// leader's AI package does). Returns whether it started.
    /// </summary>
    public bool Announce(World world, CharacterId npc, string dialogueId) =>
        world.Characters.TryResolveNext(npc, out int slot) && world.Characters.Cold(slot) is { } c && !SquadRegistry.IsAnimal(c)
        && _dialogue.Node(dialogueId) is { IsRoot: true } root
            && StartBubbles(world, npc, CharacterId.None, root, DialogueEvents.Announcement, now: false,
                side: Bodies.CharacterFacts.Campaign(world, c) is { } campaign ? world.Players.Of(campaign.Enemy) : null);

    /// <summary>
    /// <c>isMessageDelivered</c> (state 76, <c>FUN_140792190</c> -> <c>FUN_140673830(dialogue, 2)</c>, <b>Verified</b>): an ANNOUNCEMENT conversation of
    /// <paramref name="npc"/> has ended (<see cref="_delivered"/>) in its current status town (any town while it is in none), and it is saying nothing
    /// now (its conversation ended, no chained speaker: here no line on show, no bubble chain of its own and not in the open conversation). Read by
    /// the AI's parallel think and the war manager; only serial steps write what it reads.
    /// </summary>
    internal bool MessageDelivered(World world, CharacterId npc)
    {
        if (!_delivered.TryGetValue(npc, out var town) || !SaysNothing(npc)) return false;

        var now = world.Characters.TryResolveNext(npc, out int s) ? world.Characters.Cold(s)?.StatusTown ?? CampaignTown.None : CampaignTown.None;
        return now.IsNone || now == town;
    }

    /// <summary>
    /// <c>Dialogue::conversationHasEnded</c> as the announcement reads it: <paramref name="npc"/> has no line on show, no bubble chain of its own or
    /// to speak in, and is not the open conversation's NPC. Any phase.
    /// </summary>
    internal bool SaysNothing(CharacterId npc) => !BubbleOf(npc) && OpenWithNpc(npc) is null;

    /// <summary>
    /// Whether <paramref name="npc"/> is saying an ANNOUNCEMENT bubble conversation of its own.
    /// </summary>
    bool Announcing(CharacterId npc)
    {
        foreach (var b in _bubbles)
            if (b.C.Npc == npc && b.C.Event == DialogueEvents.Announcement) return true;

        return false;
    }

    /// <summary>
    /// Records an ANNOUNCEMENT of <paramref name="npc"/> as delivered in its current status town (<see cref="_delivered"/>); records of characters no
    /// longer in the world go (their Dialogue object went with them).
    /// </summary>
    void Deliver(World world, CharacterId npc)
    {
        var table = world.Characters;
        foreach (var gone in _delivered.Keys.Where(k => !table.TryResolveNext(k, out _)).ToArray()) _delivered.Remove(gone);
        if (!table.TryResolveNext(npc, out int s) || table.Cold(s) is not { } c) return;

        _delivered[npc] = c.StatusTown;
    }

    /// <summary>
    /// Starts <paramref name="root"/> as a bubble conversation of <paramref name="npc"/> with <paramref name="whom"/> (<c>FUN_140683f90</c>): the
    /// best of its lines (speakers resolved as in any choice) is said, the chain after it. <paramref name="now"/>: said this tick, else on the next
    /// bubble step. Returns whether a line was found. <paramref name="force"/> (a crowd trigger): the start is not refused for a character busy
    /// talking or caged; what it was saying is dropped without the end step (no counter), as the original overwrites the state (a character in the
    /// open player conversation is still refused: engine choice). <paramref name="checkRoot"/>: the root itself must first pass the line check, its
    /// <c>repetition limit</c> included, as the arrival banter's <c>scoreCustomDialog</c> (<c>FUN_14067e060</c>) runs it on the DIALOGUE.
    /// <paramref name="side"/>: <see cref="Conversation.Side"/>. <paramref name="ended"/>: <see cref="DialogueEvent.EndedContract"/>.
    /// </summary>
    internal bool StartBubbles(
        World world, CharacterId npc, CharacterId whom, DialogueNode root, int ev, bool now = true, bool force = false, bool checkRoot = false,
        PlayerFaction? side = null, string? ended = null)
    {
        if (!world.Characters.TryResolveNext(npc, out int n)) return false;
        if (force)
        {
            if (!CanSpeak(world.Characters, n) || InOpenTalk(npc)) return false;
            DropBubbles(npc);
        }
        else if (!Awake(world.Characters, n) || BubbleOf(npc)) return false;
        var c = new Conversation { Npc = npc, Player = whom, Event = ev, Root = root, Side = side, EndedContract = ended };
        IReadOnlyList<DialogueNode> from = checkRoot ? [root] : root.Children;
        if (Pick(world, c, from) is not { } first) return false;

        // An announcement cuts the camera to its speaker once a line of it is picked (FUN_140683f90, Verified).
        if (ev == DialogueEvents.Announcement) _cuts.Started(world, npc, side);
        if (!force && Busy(first.Speaker, c)) return false;

        _starters.Started(npc, whom);
        FaceOnce(world, n, whom);
        _bubbles.Add(new Bubble(c, first.Line, world.Tick, first.Speaker) { Through = first.Through });
        if (now) StepBubbles(world);
        return true;
    }

    /// <summary>
    /// The arrival banter's score of <paramref name="root"/> said by <paramref name="npc"/> to <paramref name="whom"/> (<c>scoreCustomDialog</c>
    /// <c>FUN_14067e060</c>, docs/game/dialogue.md "Arrival banter"): -1 for a speaker that is not free or a root that fails the line check or has no
    /// line; else the root's score plus the chosen line's plus the best score among that line's children (0 without any). The line is chosen by a
    /// walk of its own, so <see cref="StartBubbles"/> may say another of equal standing, as the original walks again when it runs the dialogue.
    /// </summary>
    internal int ArrivalScore(World world, CharacterId npc, CharacterId whom, DialogueNode root)
    {
        if (!world.Characters.TryResolveNext(npc, out int n) || !Awake(world.Characters, n) || BubbleOf(npc)) return -1;

        var c = new Conversation { Npc = npc, Player = whom, Event = 0, DryRun = true };
        if (Pick(world, c, [root]) is not { } picked) return -1;

        var line = picked.Line;
        int bestChild = line.Children.Count == 0 ? 0 : Math.Max(0, line.Children.Max(child => child.Score));
        return root.Score + line.Score + bestChild;
    }

    /// <summary>
    /// Drops what <paramref name="npc"/> is saying: its bubble chains, the chains it speaks in and its shown bubble, without the end step (no
    /// counter), as when the original overwrites the character's one dialogue state with a new start.
    /// </summary>
    void DropBubbles(CharacterId npc)
    {
        _bubbles.RemoveAll(b => b.C.Npc == npc || b.Speaker == npc);
        _speechChanged |= _shown.Remove(npc);
    }

    /// <summary>
    /// <paramref name="ev"/> fired at <paramref name="npc"/> with <paramref name="whom"/> as its target outside a player conversation
    /// (<c>FUN_140684990</c>, <b>Verified</b>): refused while the event cools down, by the starter test (<see cref="StarterRefuses"/>), for a
    /// character asleep, out cold or caged (<see cref="AwakeFor"/>), for one talking (any event: the interrupting set does not lift this) and for one
    /// in a building whose interior is not shown (<see cref="UnseenIndoors"/>); else a line is chosen from
    /// the NPC's list for the event and said as a speech bubble, the rest of its chain after it. With <paramref name="awakeAtSource"/> the NPC is
    /// not tested for being out cold (<see cref="DialogueEvent.AwakeAtSource"/>). Returns whether a line was said.
    /// </summary>
    bool Fire(World world, CharacterId npc, CharacterId whom, int ev, bool awakeAtSource = false)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(npc, out int n) || !table.Next[n].Alive || CoolingDown(world, npc, ev)) return false;
        if (StarterRefuses(world, npc, ev) || UnseenIndoors(world, n, ev)) return false;
        if (!AwakeFor(table, n, ev, awakeAtSource) || SleepsThrough(table, n, ev) || BubbleOf(npc)) return false;

        var c = new Conversation { Npc = npc, Player = whom, Event = ev };
        if (Pick(world, c, SetOf(world, n).For(ev)) is not { } picked || picked.Speaker.IsNone || picked.Speaker == whom || Busy(picked.Speaker, c))
            return false;

        c.Root = picked.Root;
        _starters.Started(npc, whom);
        FaceOnce(world, n, whom);
        _bubbles.Add(new Bubble(c, picked.Line, world.Tick, picked.Speaker)
        {
            AwakeAtSource = awakeAtSource && picked.Speaker == npc,
            Through = picked.Through,
        });
        StepBubbles(world);
        if (ev is 3 or 4 or SeeAnimalSquad or 66 or 67) _eventCooldown[(npc, ev)] = world.Tick + CooldownTicks(world);
        return true;
    }

    /// <summary>
    /// The owner test of <see cref="Fire"/>: conscious (or only alive, <paramref name="awakeAtSource"/>) and not caged. A cage's lock events, 13 at a
    /// picker who opened it and 14 at one whose roll failed, are said from inside the cage: <c>Task_PickLock</c> fires them at the captive still held
    /// (<c>FUN_140359160</c>), and <c>FUN_140684990</c> and its cut-in <c>FUN_140685660</c> test only the dead and out-cold bytes (<c>+0x5bc</c>,
    /// <c>+0x5b9</c>), so a picked prisoner's thanks is said (Espher's <c>Vault break</c>, whose AI change gets him out of the cage and runs his
    /// escape; <b>Verified</b>, decompile). So is event 11: a captive killed, eaten or racked screams from its cage.
    /// </summary>
    static bool AwakeFor(CharacterTable table, int slot, int ev, bool awakeAtSource)
    {
        if (ev is UnlockMyCageOrShackles or UnlockMyCageAttempt or Kidnap.CaptiveSystem.ScreamingTorture)
            return CanSpeak(table, slot, awakeAtSource);

        return awakeAtSource ? table.Cold(slot) is { IsImprisoned: false } : Awake(table, slot);
    }

    /// <summary>
    /// The interior test of <c>FUN_140684990</c> (<b>Verified</b>): a character in a building says no line while the building's interior is not shown
    /// (<c>Building::myInterior</c> <c>+0x1f0</c>, its <c>+0x10</c> set only while shown), but for events 6 (sound the alarm), 11 (screaming torture)
    /// and 39 (slave delivery). Without a view (<see cref="World.ShownInteriors"/> null) it never refuses.
    /// </summary>
    static bool UnseenIndoors(World world, int slot, int ev) =>
        ev is not (6 or Kidnap.CaptiveSystem.ScreamingTorture or Kidnap.CaptiveSystem.SlaveDelivery)
        && world.HasInteriorView
        && world.Sight.BuildingOf(slot) is { } building
        && world.InteriorUnseen(building);

    /// <summary>
    /// The starter test of <c>FUN_140684990</c> (<b>Verified</b>), for a speaker that runs no conversation of its own (Dialogue <c>+0x190</c>
    /// empty): it refuses an event outside the interrupting set (event 1 with a pending interrupt passes too) while the character that started the
    /// speaker's last conversation (<c>+0x2a0</c>, <see cref="ConversationStarters"/>) is still talking; passing, the speaker becomes its own starter.
    /// With <see cref="World.TalkOverStarterFix"/>, event 1 only waits while that starter leads the open player conversation (<see cref="NotInOpenTalk"/>).
    /// </summary>
    bool StarterRefuses(World world, CharacterId npc, int ev)
    {
        if (LeadsTalk(npc)) return false;

        bool exempt = IsInterrupting(ev) || ev == DialogueEvents.PlayerTalkToMe && _interrupts.ContainsKey(npc);
        Func<CharacterId, bool> free = ev == DialogueEvents.PlayerTalkToMe && world.TalkOverStarterFix ? NotInOpenTalk : Free;
        return _starters.Refuses(npc, exempt, free);
    }

    /// <summary>
    /// Whether <paramref name="who"/> does not lead the open player conversation.
    /// </summary>
    bool NotInOpenTalk(CharacterId who) => OpenWithNpc(who) is null;

    /// <summary>
    /// Whether the character's dialogue state is free (<c>FUN_140671c60</c>): it says no line, has none on show and is not the NPC of the open
    /// player conversation.
    /// </summary>
    internal bool Free(CharacterId who) => !BubbleOf(who) && OpenWithNpc(who) is null;

    /// <summary>
    /// A crime event of the sight pass (<c>FUN_140685730</c> -> <c>FUN_140685660</c>, <b>Verified</b>: events 45, 36, 40, 17 and 9) or a lost limb's
    /// line (<see cref="Bodies.LimbCut"/>): fired as any
    /// event when the looker is free; else, when the conversation it is in runs another event and it has a line for this one, that conversation
    /// ends (<c>FUN_140674830</c>) and the event fires; the same event again does nothing. Returns whether a line was said.
    /// </summary>
    internal bool CutIn(World world, int slot, int target, int ev) => CutIn(world, slot, world.Characters.IdOf(target), ev);

    /// <summary>
    /// <see cref="CutIn(World, int, int, int)"/> with a partner given by id, none for an event said to nobody (a slave's escape, 55).
    /// </summary>
    internal bool CutIn(World world, int slot, CharacterId whom, int ev, bool awakeAtSource = false)
    {
        var npc = world.Characters.IdOf(slot);
        if (Free(npc)) return Fire(world, npc, whom, ev, awakeAtSource);
        if (RunningEvent(npc) == ev || SetOf(world, slot).For(ev).Count == 0) return false;

        EndTalkOf(world, npc);
        return Fire(world, npc, whom, ev, awakeAtSource);
    }

    /// <summary>
    /// The speech interrupt of an attack on <paramref name="slot"/> by <paramref name="attacker"/> (<c>FUN_1406855c0</c>, <b>Verified</b>: from
    /// <c>AI::underMeleeAttack</c> and the shot handler while the victim's fight is off, docs/game/dialogue.md "Firing an event"): a victim running a
    /// conversation of its own that is none of the events <see cref="UninterruptedByAttack"/> has it ended (<c>FUN_140674830</c>) and says event 28
    /// SPEECH_INTERRUPTED_ATTACKED_BY_TARGET at the attacker when the attacker is that conversation's partner, else 29 ..._BY_STRANGERS.
    /// </summary>
    internal void SpeechInterrupted(World world, int slot, int attacker)
    {
        var npc = world.Characters.IdOf(slot);
        if (OwnConversation(npc) is not { } c || UninterruptedByAttack.Contains(c.Event)) return;

        var by = world.Characters.IdOf(attacker);
        bool byTarget = c.Player == by || _opens.Values.Any(o => o.Npc == npc && o.Player == by);
        EndTalkOf(world, npc);
        Fire(world, npc, by, byTarget ? AttackedByTarget : AttackedByStrangers);
    }

    /// <summary>
    /// The conversation running on the character's own dialogue state (its ended byte <c>+0x148</c> clear): the open player conversation it is the
    /// NPC of, a bubble chain it owns, or one whose later line it says (<see cref="Bubble.Chained"/>); null for none.
    /// </summary>
    Conversation? OwnConversation(CharacterId who)
    {
        if (OpenWithNpc(who) is { } open) return open;

        return _bubbles.Find(b => b.C.Npc == who || b.Chained && b.Speaker == who)?.C;
    }

    /// <summary>
    /// A queued <see cref="DialogueEvent"/> without a dialogue of its own: through the cut-in when it asks for one, else the plain fire.
    /// </summary>
    void FireQueued(World world, DialogueEvent e)
    {
        if (!e.CutIn)
        {
            Fire(world, e.Npc, e.Target, e.Event, e.AwakeAtSource);
            return;
        }

        if (world.Characters.TryResolveNext(e.Npc, out int slot)) CutIn(world, slot, e.Target, e.Event, e.AwakeAtSource);
    }

    /// <summary>
    /// The event of the conversation the character is in (Dialogue <c>+0x188</c>): the open player conversation's, a bubble chain's it owns or
    /// speaks in, else the line it still has on show.
    /// </summary>
    int RunningEvent(CharacterId who)
    {
        if (OpenWithNpc(who) is { } open) return open.Event;
        foreach (var b in _bubbles)
            if (b.C.Npc == who || b.Speaker == who) return b.C.Event;

        return _shown.TryGetValue(who, out var shown) ? shown.Event : 0;
    }

    /// <summary>
    /// Ends the conversations the character is in (<c>FUN_140674830</c>): every open player conversation it is the NPC of, the bubble chains it owns
    /// or speaks in (each conversation counted once), and its line on show.
    /// </summary>
    void EndTalkOf(World world, CharacterId who)
    {
        foreach (var open in _opens.Values.Where(o => o.Npc == who).ToArray()) End(world, open);
        foreach (var c in _bubbles.Where(b => b.C.Npc == who || b.Speaker == who).Select(b => b.C).Distinct().ToArray())
        {
            EndBubbles(world, c);
            _bubbles.RemoveAll(b => b.C == c);
        }
        _speechChanged |= _shown.Remove(who);
    }

    /// <summary>
    /// The game seconds an event the sight pass fires (3, 4, 27, 66, 67) is refused for after a line of it was said (<c>FUN_140684990</c> sets the
    /// timer to 1.0, <c>FUN_140685090</c> takes the update's time off it, <b>Verified</b>).
    /// </summary>
    const float EventCooldownSeconds = 1;

    /// <summary>
    /// <see cref="EventCooldownSeconds"/> in ticks, at least one.
    /// </summary>
    static long CooldownTicks(World world) => Math.Max(1, (long)MathF.Ceiling(EventCooldownSeconds / world.TickSeconds));

    /// <summary>
    /// Whether the character's <paramref name="ev"/> is still refused by its cooldown (<c>FUN_140684990</c>: the event's timer above 0); a run-out
    /// entry is dropped.
    /// </summary>
    bool CoolingDown(World world, CharacterId npc, int ev)
    {
        if (!_eventCooldown.TryGetValue((npc, ev), out long until)) return false;
        if (world.Tick < until) return true;

        _eventCooldown.Remove((npc, ev));
        return false;
    }

    /// <summary>
    /// The "one at a time" test of a root (<c>FUN_140678f30</c>, <b>Verified</b>): a member of the conversation owner's squad, the owner included,
    /// has a live conversation rooted at <paramref name="node"/>, the open window or a bubble chain of another conversation than
    /// <paramref name="c"/>.
    /// </summary>
    bool RootLive(World world, Conversation c, DialogueNode node) =>
        SquadOf(world, c.Npc).Any(m =>
            _opens.Values.Any(o => o != c && o.Npc == m && o.Root == node) || _bubbles.Any(b => b.C != c && b.C.Npc == m && b.C.Root == node));

    /// <summary>
    /// Whether <paramref name="who"/> is the NPC of a bubble conversation or of the open player conversation (a follower keeps following while it
    /// is).
    /// </summary>
    internal bool LeadsTalk(CharacterId who)
    {
        foreach (var b in _bubbles)
            if (b.C.Npc == who) return true;

        return OpenWithNpc(who) is not null;
    }

    /// <summary>
    /// Whether <paramref name="who"/> is either side of a bubble conversation or of the open player conversation; a held one (<see cref="Hold"/>)
    /// lives on its owner's dialogue state alone, so its target is not talking.
    /// </summary>
    internal bool Talking(CharacterId who)
    {
        foreach (var b in _bubbles)
            if (b.C.Npc == who || !b.Held && b.C.Player == who) return true;

        return InOpenTalk(who);
    }

    /// <summary>
    /// Whether <paramref name="who"/> has a line on show that holds it or is the speaker or NPC of a bubble conversation.
    /// </summary>
    bool BubbleOf(CharacterId who) => _shown.TryGetValue(who, out var shown) && shown.Holds || _bubbles.Any(b => b.Speaker == who || b.C.Npc == who);

    /// <summary>
    /// Whether <paramref name="who"/> is saying a line of another conversation, or is in the open player conversation.
    /// </summary>
    bool Busy(CharacterId who, Conversation c) =>
        InOpenTalk(who) || _bubbles.Any(b => b.C != c && (b.Speaker == who || b.C.Npc == who));

    /// <summary>
    /// Drops the per-event cooldowns that have run out (<see cref="CoolingDown"/> drops one when it is next asked; this keeps the table to the
    /// running ones).
    /// </summary>
    void DropRunOutCooldowns(World world)
    {
        List<(CharacterId, int)>? over = null;
        foreach (var (key, until) in _eventCooldown)
            if (world.Tick >= until) (over ??= []).Add(key);
        if (over is null) return;

        foreach (var key in over) _eventCooldown.Remove(key);
    }

    /// <summary>
    /// The faction owning the training dummy the character is using now (Character <c>+0x158</c>); -1 when it uses none.
    /// </summary>
    internal static int TrainingDummyOwner(World world, int slot) =>
        world.Characters.Cold(slot) is { OperateSite: { } site } && world.Fixtures.Find(site) is { Kind: Locks.FixtureKind.Training } dummy
            ? dummy.Owner : -1;

    /// <summary>
    /// I_SEE_ANIMAL_SQUAD (<c>FUN_140859680</c>: fired at an animal before the friend / other split).
    /// </summary>
    const int SeeAnimalSquad = 27;

    /// <summary>
    /// A sight event (<c>FUN_140685070</c>): fires <paramref name="ev"/> at the character in <paramref name="target"/> when the looker has lines for
    /// it; whether a line was said.
    /// </summary>
    internal bool Say(World world, int slot, int target, int ev) =>
        SetOf(world, slot).For(ev).Count > 0 && Fire(world, world.Characters.IdOf(slot), world.Characters.IdOf(target), ev);

    /// <summary>
    /// Per-slot flag of characters that were down at the last look (the get-up events); hashed with <see cref="_downGen"/>.
    /// </summary>
    bool[] _down = [];
    /// <summary>
    /// Generation of each slot marked in <see cref="_down"/>.
    /// </summary>
    int[] _downGen = [];
    /// <summary>
    /// Number of slots currently marked in <see cref="_down"/>.
    /// </summary>
    int _downCount;

    /// <summary>
    /// EV_GET_UP_PEACE, EV_GET_UP_FIGHT, EV_GET_UP_UNNECCESSARY_FIGHT.
    /// </summary>
    const int GetUpPeace = 23, GetUpFight = 24, GetUpUnnecessaryFight = 25;

    /// <summary>
    /// Slots currently tracked as down (<see cref="_down"/> true), so <see cref="SeeGettingUp"/> only visits slots that were down or are down now.
    /// </summary>
    readonly List<int> _downSlots = [];

    /// <summary>
    /// Getting up (<c>Task_GetUp</c>, <c>FUN_14033ca10</c> / <c>FUN_1408c6780</c>, docs/game/ragdolls.md): the events fire only when the task starts
    /// with posture 0, so a character that was not standing (out cold, staying low, crawling) at the last look and stands now fires, with no target
    /// (a wake that stays low fires nothing until it stands), 23 when it senses no enemy or neutral (<see cref="BodySystem.Senses"/>); else, stood up
    /// on the player's order with no conscious ally sensed, 25; else 24.
    /// </summary>
    void SeeGettingUp(World world)
    {
        var table = world.Characters;
        int highWater = table.HighWater;
        if (_down.Length < highWater)
        {
            int size = Math.Max(highWater, _down.Length * 2);
            Array.Resize(ref _down, size);
            Array.Resize(ref _downGen, size);
        }

        // First, revisit slots that were down last tick (in ascending slot order) to detect get-ups, deaths or removals.
        int write = 0;
        for (int k = 0; k < _downSlots.Count; k++)
        {
            int i = _downSlots[k];
            if (i >= highWater || !table.Next[i].Alive || table.Cold(i) is not { Medical: { } medical } c || medical.Dead)
            {
                ClearDown(i);
                continue;
            }

            // One a standing order stood gets up only once its 65 starts; an order that cleared it leaves no start to fire at.
            bool waits = medical.Standing && c.GetUpWait != Combat.GetUpWait.None;
            if (waits && !Combat.BodyOrders.QueuesGetUp(c))
            {
                ClearDown(i);
                continue;
            }

            var id = table.IdOf(i);
            if (!medical.Standing || waits)
            {
                _downGen[i] = id.Generation;
                _downSlots[write++] = i;
                continue;
            }

            int wasGen = _downGen[i];
            _down[i] = false;
            _downCount--;
            if (wasGen != id.Generation) continue;

            FireGettingUp(world, i, id, c);
        }

        if (write < _downSlots.Count) _downSlots.RemoveRange(write, _downSlots.Count - write);

        // Next, record any newly down/prone/crawling slots from the posture column (skipping dead slots).
        const byte nonDeadDown = (byte)(PostureBits.Unconscious | PostureBits.StayingLow | PostureBits.LimbDown);
        bool added = false;
        foreach (int i in table.AnyBitSlots(ColdColumn.Posture, nonDeadDown))
        {
            if (_down[i] || !table.Next[i].Alive || table.Cold(i) is not { Medical: { Dead: false } medical }) continue;
            if (medical.Standing) continue;

            _down[i] = true;
            _downGen[i] = table.IdOf(i).Generation;
            _downCount++;
            _downSlots.Add(i);
            added = true;
        }

        if (added) _downSlots.Sort();
    }

    /// <summary>
    /// Fires the appropriate getting-up ambient dialogue event for character <paramref name="id"/> in slot <paramref name="i"/>.
    /// </summary>
    void FireGettingUp(World world, int i, CharacterId id, CharacterCold c)
    {
        bool ordered = c.OrderedUp;
        c.OrderedUp = false;
        int ev;
        if (world.SystemOf<Combat.CombatSystem>() is { } combat)
        {
            var (enemies, neutrals, allies) = BodySystem.Senses(world, combat, i, c);
            ev = enemies + neutrals == 0 ? GetUpPeace : ordered && allies == 0 ? GetUpUnnecessaryFight : GetUpFight;
        }
        else ev = c.InCombat || EnemyNear(world, i, c) ? GetUpFight : GetUpPeace;
        Fire(world, id, CharacterId.None, ev);
    }

    /// <summary>
    /// Clears slot <paramref name="slot"/> from <see cref="_down"/> when set.
    /// </summary>
    void ClearDown(int slot)
    {
        if (!_down[slot]) return;

        _down[slot] = false;
        _downCount--;
    }

    /// <summary>
    /// Whether a hostile awake character is within the character's outdoor sight range (the get-up events without a combat system).
    /// </summary>
    bool EnemyNear(World world, int slot, CharacterCold c)
    {
        var table = world.Characters;
        if (!_data.Relations.Knows(c.Faction)) return false;
        float r = AggroSystem.RangeOf(c, AggroSystem.OutdoorSight);
        for (int i = 0; i < table.HighWater; i++)
        {
            if (i == slot || !table.Next[i].Alive || table.Cold(i) is not { Medical.Incapacitated: false } o || !_data.Relations.Knows(o.Faction))
                continue;
            if (_data.Relations.IsHostile(c.Faction, o.Faction)
                && Vector3.DistanceSquared(table.Next[i].Position, table.Next[slot].Position) <= r * r)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Whether talking to <paramref name="npc"/> opens a pending <c>interrupt</c> dialogue (a campaign's negotiation).
    /// </summary>
    public bool HasInterrupt(CharacterId npc) => _interrupts.ContainsKey(npc);

    /// <summary>
    /// The line said after <paramref name="line"/> (<c>FUN_140684720</c>): the best of its children with their speakers resolved (the owner, its
    /// target, an interjector), as in a choice; none when the root is not a monologue (a non-monologue root in bubble mode, an event-1 Talk's
    /// closing line, ends after it, <c>FUN_140685090</c>) or the speaker is busy elsewhere.
    /// </summary>
    Picked? NextBubble(World world, Conversation c, DialogueNode line)
    {
        if (line.Children.Count == 0 || c.Root is { Monologue: false }) return null;
        return Pick(world, c, line.Children) is { } next && !Busy(next.Speaker, c) ? next : null;
    }

    /// <summary>
    /// Says the bubbles that are due (serial, <see cref="SayBubble"/>), then moves each chain on (<see cref="MoveOn"/>).
    /// </summary>
    void StepBubbles(World world)
    {
        for (int k = 0; k < _bubbles.Count; k++)
        {
            var current = _bubbles[k];
            if (current.Held)
            {
                if (!StillHeld(world, current)) _bubbles.RemoveAt(k--);
                continue;
            }
            if (world.Tick < current.DueTick) continue;
            if (current.Said)
            {
                if (!MoveOnAfterWait(world, k, current))
                {
                    k--;
                    continue;
                }
                current = _bubbles[k];
            }
            if (!world.Characters.TryResolveNext(current.Speaker, out int n) || !CanSpeak(world.Characters, n, current.AwakeAtSource))
            {
                _bubbles.RemoveAt(k--);
                continue;
            }

            // Not due while it is said: a step nested in its effects (one starting another conversation) must not say it again.
            current = current with { DueTick = long.MaxValue, Said = true };
            _bubbles[k] = current;
            float seconds = SayBubble(world, current, n);

            // A crowd trigger's forced starts drop bubbles from the list (this one too when its owner or speaker joins the crowd): find it again.
            if ((k = _bubbles.FindIndex(b => ReferenceEquals(b, current))) < 0) continue;
            if (MoveOn(world, k, current, seconds)) k--;
        }
    }

    /// <summary>
    /// Says one bubble line as the original's monologue step does (<c>FUN_140683910</c>, <b>Verified</b>): the text and its bubble first
    /// (<c>FUN_14067fd80</c>), then the line's effects (<c>FUN_140680560</c>). Returns the seconds until the next line: 2 + 0.12 × the text's length,
    /// or DA 12's own wait when longer.
    /// </summary>
    float SayBubble(World world, Bubble b, int n)
    {
        var (c, line, _, speaker, chained) = b;
        MarkUsed(world, c, line, b.Through);
        var (said, shown) = Line(world, c, line, speaker, speaker, speaker == c.Player ? c.Npc : c.Player);
        string cost = MoneySuffix(line);
        string text = said + cost;
        float seconds = 2 + 0.12f * text.Length;   // the game's text: the mods' text never changes how long a bubble stays
        if (text.Length > 0)
        {
            string bubble = shown + cost;
            if (!WindowLine(b)) ShowBubble(world, c, speaker, bubble, seconds);
            world.Said(world.ShownName(speaker, ShownPlace.Dialogue), bubble, world.Characters.Cold(n) is { IsPlayer: true }, speaker, c.Player);
        }
        LogBubble(world, c, line, speaker, text);

        // locks, unlocks, interrupt and the rest land on the state of whoever says a chained line
        RunEffects(world, c, line, chained ? speaker : c.Npc);
        foreach (var e in line.Effects) if (e.Action == DialogueActions.BubbleWait) seconds = MathF.Max(seconds, e.Value);
        return seconds;
    }

    /// <summary>
    /// After bubble <paramref name="k"/>'s line is said: its chain waits <paramref name="seconds"/> (<see cref="MoveOnAfterWait"/> then picks the
    /// next line), a window line with choices is held, and a window line without choices or a chain an effect ended ends now. Returns whether it
    /// ended (and left the list).
    /// </summary>
    bool MoveOn(World world, int k, Bubble b, float seconds)
    {
        var (c, line, _, _, _) = b;
        if (!c.Ended && WindowLine(b) && HasChoices(world, c, line))
        {
            Hold(world, k, b);
            return false;
        }
        if (c.Ended) return EndChain(world, k, c, " (ended by an effect)");
        if (WindowLine(b)) return EndChain(world, k, c, " (a window line with no choices)");

        long due = world.Tick + (long)MathF.Ceiling(seconds / world.TickSeconds);
        _bubbles[k] = b with { DueTick = due, Said = true };
        return false;
    }

    /// <summary>
    /// The end of a said line's wait (<c>FUN_140685090</c>, <b>Verified</b>: it counts the line's two timers down each update and only when both
    /// have run out picks the next line, <c>FUN_140684720</c>, or ends the chain): the next line's conditions are read now, not when the line before
    /// was said. Bubble <paramref name="k"/> becomes that line, due now; false when the chain ended instead (and left the list).
    /// </summary>
    bool MoveOnAfterWait(World world, int k, Bubble b)
    {
        var (c, line, _, _, _) = b;
        if (c.Ended) return !EndChain(world, k, c, " (ended by an effect)");
        if (NextBubble(world, c, line) is { } next)
        {
            _bubbles[k] = new Bubble(c, next.Line, world.Tick, next.Speaker, Chained: true) { Through = next.Through };
            return true;
        }

        string why = line.Children.Count == 0 ? " (last line)" : " (no next line passes, or its speaker is busy)";
        return !EndChain(world, k, c, why);
    }

    /// <summary>
    /// Ends bubble <paramref name="k"/>'s chain and takes it off the list, logging <paramref name="why"/>; always true.
    /// </summary>
    bool EndChain(World world, int k, Conversation c, string why)
    {
        world.DialogueLines.Line(world, "bubble", $"{EventLog.Who(world, c.Npc)}: chain of {DialogueLog.Node(c.Root)} ends{why}");
        EndBubbles(world, c);
        _bubbles.RemoveAt(k);
        return true;
    }

    /// <summary>
    /// Puts <paramref name="text"/> over <paramref name="speaker"/>'s head for <paramref name="seconds"/>.
    /// </summary>
    void ShowBubble(World world, Conversation c, CharacterId speaker, string text, float seconds)
    {
        long until = world.Tick + (long)MathF.Ceiling(seconds / world.TickSeconds);
        _shown[speaker] = (text, until, IsLarge(c.Event), IsInterrupting(c.Event), c.Event, true, false);
        _speechChanged = true;
    }

    /// <summary>
    /// Whether <paramref name="b"/> is the first line of a non-monologue root started outside a player conversation. The original says that one
    /// as a window line (<c>FUN_1406839a0</c>, <b>Verified</b>: the bubble <c>FUN_140683910</c> only for a monologue root outside event 1): into
    /// the dialogue log and the window's text, with no bubble, then its choices (<c>FUN_140680130</c>); the window itself opens only for a player
    /// conversation (<c>FUN_1406746a0</c>, from <c>FUN_140684320</c>), so nothing shows them.
    /// </summary>
    static bool WindowLine(Bubble b) => !b.Chained && b.C.Event != DialogueEvents.PlayerTalkToMe && b.C.Root is { Monologue: false };

    /// <summary>
    /// Whether the window line <paramref name="line"/> leaves choices (<c>FUN_140680130</c>): a passing child the speaker itself says (the
    /// <c>[...]</c>), or any other passing child with text. Without one the conversation ends at once.
    /// </summary>
    bool HasChoices(World world, Conversation c, DialogueNode line)
    {
        foreach (var child in line.Children)
        {
            if (child.Interjection)
            {
                if (FindInterjector(world, c, child) is not null) return true;
                continue;
            }
            if (!SpeakerOf(world, c, child, out var speaker)) continue;
            if (!Check(world, c, child, IsNpcSide(child.Speaker) ? speaker : c.Npc, c.Player, retarget: false)) continue;
            if (child.Speaker == Talker.Me || child.Texts.Any(t => t.Length > 0) || MoneySuffix(child).Length > 0) return true;
        }

        return false;
    }

    /// <summary>
    /// Leaves bubble <paramref name="k"/>'s conversation waiting on its unseen choices: its owner stays talking, so it fires no other event
    /// (<c>FUN_140684990</c>) and a DA_FOLLOW_WHILE_TALKING follower keeps following, until a Talk, a cut-in, an attack or a knock-out ends it.
    /// </summary>
    void Hold(World world, int k, Bubble b)
    {
        _bubbles[k] = b with { DueTick = long.MaxValue, Held = true };
        world.DialogueLines.Line(world, "bubble", $"{EventLog.Who(world, b.C.Npc)}: {DialogueLog.Node(b.C.Root)} waits on choices no window shows");
    }

    /// <summary>
    /// Whether the held conversation <paramref name="b"/> goes on: ended (<see cref="EndBubbles"/>) once its owner is dead or out cold, as going
    /// down ends a character's conversation (<c>FUN_1407a6200</c> sets the down flag <c>+0x5bc</c> and calls <c>FUN_140674830</c>).
    /// </summary>
    bool StillHeld(World world, Bubble b)
    {
        if (world.Characters.TryResolveNext(b.C.Npc, out int n) && CanSpeak(world.Characters, n)) return true;

        EndBubbles(world, b.C);
        return false;
    }

    /// <summary>
    /// The dialogue log's line for a bubble line said: speaker, target, text, event, root, line and effects.
    /// </summary>
    static void LogBubble(World world, Conversation c, DialogueNode line, CharacterId speaker, string text)
    {
        var to = speaker == c.Player ? c.Npc : c.Player;
        world.DialogueLines.Line(world, "bubble", $"{EventLog.Who(world, speaker)} to {EventLog.Who(world, to)}: \"{text}\" "
            + $"({DialogueLog.Event(c.Event)}, root {DialogueLog.Node(c.Root)}, line {DialogueLog.Node(line)}{DialogueLog.Effects(line)})");
    }

    /// <summary>
    /// A line's <c>crowd trigger</c> (<c>FUN_140680560</c>, <b>Verified</b>): unless the conversation is itself of event 74 and the line hangs
    /// straight under its root (a line with no grandparent), every member of the squad of <paramref name="owner"/> (the state the effects run on),
    /// that member itself, the conversation's owner and player characters included, that is not down (<see cref="CharacterFacts.Down"/>), not an
    /// animal and not in a bed starts that DIALOGUE as event 74 at the target, forced (<see cref="StartBubbles"/>): a conversation it was in is
    /// overwritten without its end step, so a greeter that sets off its crowd says the crowd's line instead of going on with its own chain. The
    /// trigger's val0 is never read.
    /// </summary>
    void CrowdTrigger(World world, Conversation c, DialogueNode line, CharacterId owner)
    {
        if (line.CrowdTrigger is not { } id || _dialogue.Node(id) is not { IsRoot: true } root) return;
        if (c.Event == CrowdTriggered && c.Root?.Children.Contains(line) == true) return;

        var table = world.Characters;
        foreach (var m in SquadOf(world, owner).ToArray())
        {
            if (!table.TryResolveNext(m, out int s) || !table.Next[s].Alive || table.Cold(s) is not { } mc) continue;
            if (SquadRegistry.IsAnimal(mc) || CharacterFacts.Down(mc) || mc.InSomething == Locks.HeldState.Bed) continue;

            StartBubbles(world, m, c.Player, root, CrowdTriggered, now: false, force: true);
        }
    }

    /// <summary>
    /// Whether the character at <paramref name="slot"/> can say a bubble line: alive and conscious, or only alive when <paramref name="awakeAtSource"/>
    /// (<see cref="Bubble.AwakeAtSource"/>). A caged one can (the original's step stops only for a ragdolled owner).
    /// </summary>
    static bool CanSpeak(CharacterTable table, int slot, bool awakeAtSource = false) =>
        table.Next[slot].Alive && table.Cold(slot) is { } c && (awakeAtSource || c.Medical?.Incapacitated != true);

    /// <summary>
    /// A bubble conversation's end (<c>FUN_140674830</c>): the event's counter and time, the owner's starter cleared; only an event-1 conversation
    /// leaves the speaker's squad remembering the target.
    /// </summary>
    void EndBubbles(World world, Conversation c)
    {
        _starters.Ended(c.Npc);
        if (c.Event == DialogueEvents.Announcement) Deliver(world, c.Npc);
        var key = (c.Npc, c.Event);
        var (count, _) = _counters.GetValueOrDefault(key);
        _counters[key] = (count + 1, world.GameHours);
        if (c.Event == DialogueEvents.PlayerTalkToMe && !c.Player.IsNone && world.Characters.TryResolveNext(c.Npc, out int n)
            && world.Characters.Cold(n) is { SquadId: >= 0 } nc)
            Memory.Remember(world, nc.SquadId, c.Player, MemoryTag.None);
    }

    /// <summary>
    /// A code mod's line in a speech bubble over <paramref name="who"/>, shown as an ambient line is (the normal font, not interrupting) for
    /// <paramref name="seconds"/>, or 2 + 0.12 x its length when that is 0 or less, the bubble lines' time. It replaces the character's line on
    /// show and runs no event. Not hashed or saved; like any line on show it keeps the character from starting another until it ends. Call it
    /// from a system's serial step. Engine API, not in the original.
    /// </summary>
    public void Say(World world, CharacterId who, string text, float seconds = 0) =>
        Say(world, who, text, seconds == 0 ? SpeechOptions.Default : new SpeechOptions { Seconds = seconds });

    /// <summary>
    /// A code mod's line in a speech bubble over <paramref name="who"/>, shown as <paramref name="options"/> say (the font, interrupting, time,
    /// facing, the dialogue log, whether it holds the speaker). It replaces the character's line on show, unless
    /// <see cref="SpeechOptions.OnlyWhenFree"/> and the character is speaking or in a conversation, and runs no event. Returns whether it was
    /// said: not for an empty text, a character not in the world, or a busy one with <see cref="SpeechOptions.OnlyWhenFree"/>. Not hashed or saved.
    /// Call it from a system's serial step. Engine API, not in the original.
    /// </summary>
    public bool Say(World world, CharacterId who, string text, SpeechOptions options)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrEmpty(text) || !world.Characters.TryResolveNext(who, out _)) return false;
        if (options.OnlyWhenFree && (IsSpeaking(who) || IsInConversation(who))) return false;

        SayLine(world, who, text, options);
        return true;
    }

    /// <summary>
    /// Whether <paramref name="who"/> is speaking: it has a line on show, any mod's or the game's, or is the NPC or the next speaker of one of the
    /// game's bubble conversations. A speaker waiting for its turn in a mod's speech chain is not. Read-only; any serial step may ask. Engine API,
    /// not in the original.
    /// </summary>
    public bool IsSpeaking(CharacterId who) => _shown.ContainsKey(who) || BubbleOf(who);

    /// <summary>
    /// Whether <paramref name="who"/> is in one of the game's conversations: the open conversation window (either side), or a bubble conversation
    /// (its NPC, its target, or a speaker of its lines). A mod's lines and chains are not conversations. Read-only; any serial step may ask.
    /// Engine API, not in the original.
    /// </summary>
    public bool IsInConversation(CharacterId who) => Talking(who) || _bubbles.Any(b => b.Speaker == who);

    /// <summary>
    /// The line on show over <paramref name="who"/> (any mod's or the game's, as shown), or null. Engine API, not in the original.
    /// </summary>
    public string? LineOnShow(CharacterId who) => _shown.TryGetValue(who, out var shown) ? shown.Text : null;

    /// <summary>
    /// Takes down the line a code mod said over <paramref name="who"/> (any mod's); the game's own lines stay. Returns whether one was taken down.
    /// Call it from a system's serial step. Engine API, not in the original.
    /// </summary>
    public bool StopSaying(CharacterId who)
    {
        if (!_shown.TryGetValue(who, out var shown) || !shown.ByMod) return false;

        _shown.Remove(who);
        _speechChanged = true;
        return true;
    }

    /// <summary>
    /// Starts a code mod's speech chain: <paramref name="turns"/> said in order by any characters, each when the last one's time and pause are up,
    /// the first at once. A turn whose speaker is gone, dead, out cold or in one of the game's conversations waits or drops out as
    /// <paramref name="options"/> say (default: stop there). Returns the chain's id for <see cref="ChainStatus"/> and <see cref="StopChain"/>, or 0
    /// for no turns. Not saved or hashed: a loaded world has no chains. Call it from a system's serial step. Engine API, not in the original.
    /// </summary>
    public int StartChain(World world, IReadOnlyList<SpeechTurn> turns, SpeechChainOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(world);
        return _chains.Start(world, this, turns, options);
    }

    /// <summary>
    /// Where speech chain <paramref name="id"/> stands: running (until the last line's time and pause are up), finished or stopped (and why), the
    /// turns done and skipped; unknown once forgotten (the last 64 ended are kept). Ids start again from 1 in each new or loaded world. Engine
    /// API, not in the original.
    /// </summary>
    public SpeechChainStatus ChainStatus(int id) => _chains.Status(id);

    /// <summary>
    /// Stops speech chain <paramref name="id"/>; its line on show stays until its time is up (<see cref="StopSaying"/> takes it down). Returns
    /// whether it was running. A running chain's line taken down early (<see cref="StopSaying"/>, or a game line replacing it) moves the chain on
    /// to its next turn after the turn's pause alone. Engine API, not in the original.
    /// </summary>
    public bool StopChain(int id) => _chains.Stop(id);

    /// <summary>
    /// Shows a mod's line (<see cref="Say(World, CharacterId, string, SpeechOptions)"/>, a chain's turn) over <paramref name="who"/>, already
    /// checked to be in the world, and returns its seconds on show.
    /// </summary>
    internal float SayLine(World world, CharacterId who, string text, SpeechOptions options)
    {
        float seconds = options.Seconds > 0 ? options.Seconds : 2 + 0.12f * text.Length;
        long until = world.Tick + (long)MathF.Ceiling(seconds / world.TickSeconds);
        _shown[who] = (text, until, options.Large, options.Interrupting, 0, options.Holds, true);
        _speechChanged = true;

        var table = world.Characters;
        if (!table.TryResolveNext(who, out int slot)) return seconds;

        if (!options.Facing.IsNone) FaceOnce(world, slot, options.Facing);
        if (options.Logged) world.Said(world.ShownName(who, ShownPlace.Dialogue), text, table.Cold(slot) is { IsPlayer: true }, who, CharacterId.None);
        return seconds;
    }

    /// <summary>
    /// Why <paramref name="who"/> cannot say a chain's turn now, or <see cref="SpeechDropout.None"/>.
    /// </summary>
    internal SpeechDropout DropoutOf(World world, CharacterId who)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(who, out int slot) || table.Cold(slot) is not { } cold) return SpeechDropout.Gone;
        if (cold.Medical?.Dead == true) return SpeechDropout.Dead;
        if (cold.Medical?.Incapacitated == true) return SpeechDropout.Unconscious;

        bool talks = InOpenTalk(who) || _bubbles.Any(b => b.Speaker == who || b.C.Npc == who);
        return talks ? SpeechDropout.InConversation : SpeechDropout.None;
    }

    /// <summary>
    /// Whether one of the game's own lines is on show over <paramref name="who"/> (a chain's turn waits it out).
    /// </summary>
    internal bool GameLineOnShow(CharacterId who) => _shown.TryGetValue(who, out var shown) && !shown.ByMod;

    /// <summary>
    /// Drops the lines whose time is up or whose speaker is gone (serial, each tick).
    /// </summary>
    void ExpireSpeech(World world)
    {
        if (_chains.Any) _chains.Step(world, this);
        if (_shown.Count == 0) return;
        foreach (var who in _shown.Where(s => world.Tick >= s.Value.Until || !world.Characters.TryResolveNext(s.Key, out _)).Select(s => s.Key)
            .ToArray())
        {
            _speechChanged |= _shown.Remove(who);
        }
    }
}