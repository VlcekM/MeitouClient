using System.Collections.Concurrent;
using System.Globalization;
using System.Numerics;
using System.Text;
using Meitou.Data.Gameplay.Dialogue;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Dialogue;

/// <summary>
/// The player's Talk order: <see cref="Talker"/> gets order 12 Talking on <see cref="Target"/> (<see cref="PlayerTalks"/>): it walks up and the
/// conversation opens in reach (event 1). The interface names one talker, the menu's Talk To as the quick right click (<c>FUN_1407fae70</c>);
/// the original's menu gives it to every selected character (<c>FUN_1407f9e20</c>), which Meitou does not by the owner's choice.
/// </summary>
public sealed record TalkOrder(CharacterId Talker, CharacterId Target) : OrderCommand;
/// <summary>
/// Clicks choice <see cref="Index"/> of the open conversation.
/// </summary>
public sealed record DialogueChoice(int Index) : SimCommand;
/// <summary>
/// Leaves the open conversation (its window closed).
/// </summary>
public sealed record EndConversation : SimCommand;
/// <summary>
/// Fires dialogue event <see cref="Event"/> at <see cref="Npc"/> with <see cref="Target"/> as its partner (the original's <c>FUN_140684990</c>, from
/// the systems that witness it): a line of the NPC's list for the event, or of <see cref="Dialogue"/> when given, said as speech bubbles.
/// </summary>
public sealed record DialogueEvent(CharacterId Npc, CharacterId Target, int Event, string? Dialogue = null) : SimCommand
{
    /// <summary>
    /// Fired through the cut-in (<c>FUN_140685730</c>, <see cref="DialogueSystem.CutIn(World, int, CharacterId, int, bool)"/>): a conversation of another
    /// event the NPC is in ends when it has a line for this one. Not with <see cref="Dialogue"/>.
    /// </summary>
    public bool CutIn { get; init; }

    /// <summary>
    /// The NPC was conscious when the event happened, and is taken as such on delivery, as the original fires the event there and then (a lost
    /// limb's line, said before the leg's collapse knocks the character out). Being caged and asleep are still tested.
    /// </summary>
    public bool AwakeAtSource { get; init; }

    /// <summary>
    /// The NPC's AI task system is reset after the event, said or not (<c>FUN_1405074a0</c> right after the fire, as a chase's give-up does in
    /// <c>FUN_14034ca40</c>, <b>Verified</b>): the orders its line just gave go too, so "Shek give up chase"'s DA 7 leaves no walk home.
    /// </summary>
    public bool ResetsPlan { get; init; }

    /// <summary>
    /// The AI_PACKAGE id of the contract whose end fired the event (30), null for any other. The original fires the event while that contract is
    /// still set and drops it afterwards (<c>FUN_14026a110</c>), so the <c>AI contract</c> of the line it says at once starts nothing when it names
    /// the same package (<c>FUN_140272240</c>, <b>Verified</b>): the Anti-Slavers' "..." (60805-Dialogue.mod) does not renew their escort.
    /// </summary>
    public string? EndedContract { get; init; }
}

/// <summary>
/// The open player conversation as the conversation window shows it (published with the snapshot).
/// </summary>
public sealed record ConversationView(CharacterId Npc, CharacterId Player, CharacterId Speaker, string SpeakerName, string PlayerName, string Text,
    IReadOnlyList<string> Choices, IReadOnlyList<string> Log, long PlayerMoney)
{
    /// <summary>
    /// Whether the player started it: opened by a player character's talk order (the menu's Talk, a walk to the NPC ending in it); false for a
    /// conversation an NPC's approach, a bail or any other event opened (docs/modding.md "Dialogue replies").
    /// </summary>
    public bool PlayerStarted { get; init; }
}

/// <summary>
/// What a conversation asks the host to do once it has ended: DA_CHARACTER_EDITOR, the surgeon's editor on <see cref="DialogueRequest.Player"/>,
/// already paid; DA_JOIN_SQUAD_WITH_EDIT, the in-play editor on the recruit (<see cref="DialogueRequest.Player"/>); the animal buying window's
/// confirm, the in-play editor on the bought animals (<see cref="DialogueRequest.Characters"/>, to name them).
/// </summary>
public enum DialogueRequestKind : byte
{
    /// <summary>
    /// DA_CHARACTER_EDITOR: the surgeon's editor on the player character.
    /// </summary>
    CharacterEditor,
    /// <summary>
    /// DA_JOIN_SQUAD_WITH_EDIT: the in-play editor on the recruit.
    /// </summary>
    RecruitEditor,
    /// <summary>
    /// The animal buying confirm: the in-play editor on the bought animals.
    /// </summary>
    AnimalEditor
}
/// <summary>
/// A request to the host from an ended conversation: its number (rising), what to open, the player character and the NPC.
/// </summary>
public sealed record DialogueRequest(long Id, DialogueRequestKind Kind, CharacterId Player, CharacterId Npc)
{
    /// <summary>
    /// The characters an <see cref="DialogueRequestKind.AnimalEditor"/> request opens the editor on.
    /// </summary>
    public IReadOnlyList<CharacterId> Characters { get; init; } = [];
}

/// <summary>
/// A system with a conversation to publish (the dialogue system).
/// </summary>
public interface IDialogueSource
{
    /// <summary>
    /// The open player conversation as the window shows it; null: none.
    /// </summary>
    ConversationView? PublishConversation();
    /// <summary>
    /// The last request to the host (<see cref="DialogueRequest.Id"/> tells a new one); null: none.
    /// </summary>
    DialogueRequest? PublishRequest();
    /// <summary>
    /// The open character trading window (DA 41 / 42; null: none).
    /// </summary>
    CharacterTradeView? PublishCharacterTrade() => null;
    /// <summary>
    /// The last camera cut to an announcing character (<see cref="CameraCut"/>; null: none).
    /// </summary>
    CameraCut? PublishCut() => null;
    /// <summary>
    /// The character answers the player's Talk (it has event-1 dialogue, and with <paramref name="talker"/> given, a line of it passes now).
    /// </summary>
    bool CanTalk(World world, int slot, CharacterId? talker = null);
    /// <summary>
    /// The character holds a line it wants to say to the player (the original's Dialogue <c>playerInterruptionDialog</c>, +0xc8): its quick right
    /// click pointer is <c>s_talk</c>.
    /// </summary>
    bool HasInterrupt(CharacterId npc) => false;
    /// <summary>
    /// The lines on show over characters' heads (speech bubbles).
    /// </summary>
    IReadOnlyList<SpeechBubble> PublishSpeech() => [];

    /// <summary>
    /// The conversation open in <paramref name="seat"/>'s window; a source with one window (the default) shows it to seat 0 only.
    /// </summary>
    ConversationView? PublishConversation(World world, PlayerSeat seat) => seat.Id == 0 ? PublishConversation() : null;

    /// <summary>
    /// The last request to the host for <paramref name="seat"/> (seat 0's only by default).
    /// </summary>
    DialogueRequest? PublishRequest(PlayerSeat seat) => seat.Id == 0 ? PublishRequest() : null;

    /// <summary>
    /// The character trading window open for <paramref name="seat"/> (seat 0's only by default).
    /// </summary>
    CharacterTradeView? PublishCharacterTrade(PlayerSeat seat) => seat.Id == 0 ? PublishCharacterTrade() : null;

    /// <summary>
    /// The last camera cut to an announcing character for <paramref name="faction"/> (the first faction's only by default).
    /// </summary>
    CameraCut? PublishCut(PlayerFaction faction) => faction.Ordinal == 0 ? PublishCut() : null;
}

/// <summary>
/// Settings of the <see cref="DialogueSystem"/>.
/// </summary>
public sealed class DialogueSettings
{
    /// <summary>
    /// Characters react to those they sense with an event line (the sight pass: 3 neutral, 66 enemy, 67 ally, 27 animals and the rest) and fire the
    /// other event lines as speech bubbles (docs/game/dialogue.md "Ambient conversations"): off by default (the pinned scenarios), the game turns it
    /// on.
    /// </summary>
    public bool AmbientEvents { get; init; }
    /// <summary>
    /// Whether the displayed lines go through <see cref="Censorship"/> (the player's setting, read when a line is built).
    /// </summary>
    public Func<bool>? Censored { get; init; }
}

/// <summary>
/// Dialogue (docs/game/dialogue.md; the engine design is its "Meitou design"): the player's conversations with NPCs. A <see cref="TalkOrder"/>'s
/// order 12 walks the talker up and fires event 1
/// (PLAYER_TALK_TO_ME) at the NPC: its event-1 dialogue is chosen (score, line checks, a random pick at the top score), the NPC's line is said (its
/// effects run at once) and the
/// passing replies become choices. The window pauses the game, so <see cref="DialogueChoice"/> and <see cref="EndConversation"/> apply between ticks
/// (<see cref="World.ApplyPausedInterfaceCommands"/>);
/// effects that give AI orders start on the next tick.
/// <list type="bullet">
/// <item><b>Engine choices</b>: an NPC line whose children all fail is shown with a single <c>[Leave]</c> (a childless one ends the conversation
/// and is said as a bubble, as the original's); a reply whose best
/// next line is another reply shows that reply as the only choice; conditions whose inputs Meitou lacks compute "no"
/// (<see cref="Condition"/>).</item>
/// <item><b>State</b> (hashed): last use per line (global, as the original's), permanent chance rolls and event counters per character, the squads'
/// memories (<see cref="Memory"/>), pending
/// interrupts, the open conversation. The characters' dialogue locks are on <see cref="CharacterCold.DialogueLocks"/>.</item>
/// </list>
/// </summary>
public sealed partial class DialogueSystem : ITickSystem, IStateHashed, IDialogueSource, ITaskOwner
{
    /// <summary>
    /// The world's data: dialogue, factions, towns and the game database.
    /// </summary>
    readonly PopulationData _data;
    /// <summary>
    /// The dialogue records (the data's).
    /// </summary>
    readonly DialogueDatabase _dialogue;

    /// <summary>
    /// Whether a Talk tree can roll a speaker's personality, by the immutable event list shared by characters of the same dialogue set.
    /// </summary>
    readonly ConcurrentDictionary<IReadOnlyList<DialogueNode>, bool> _checksPersonality = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// Orders per-clan dialogue keys by human faction ordinal, then node string id.
    /// </summary>
    internal static readonly Comparer<(int Faction, string Id)> ClanKeyComparer = Comparer<(int Faction, string Id)>.Create((a, b) =>
        a.Faction != b.Faction ? a.Faction.CompareTo(b.Faction) : string.CompareOrdinal(a.Id, b.Id));

    /// <summary>
    /// The game hour each line was last used, by line id (global, as the original's; in <see cref="PlayerMode.FreeClans"/>, for the first human
    /// faction and non-human conversations).
    /// </summary>
    readonly SortedDictionary<string, double> _lastUse = new(StringComparer.Ordinal);
    /// <summary>
    /// Per clan (<see cref="PlayerFaction.Ordinal"/> &gt; 0) in <see cref="PlayerMode.FreeClans"/>: the game hour each line was last used for that
    /// clan (saved in the clans' sidecar).
    /// </summary>
    readonly SortedDictionary<(int Faction, string Line), double> _clanLastUse = new(ClanKeyComparer);
    /// <summary>
    /// The permanent chance rolls per character and line: whether it passed.
    /// </summary>
    readonly SortedDictionary<(CharacterId, string), bool> _permanent = new(Comparer<(CharacterId, string)>.Create((a, b) =>
        a.Item1 != b.Item1 ? CompareIds(a.Item1, b.Item1) : string.CompareOrdinal(a.Item2, b.Item2)));
    /// <summary>
    /// Per NPC and event: how often it fired and the game hour of the last time.
    /// </summary>
    readonly SortedDictionary<(CharacterId, int), (int Count, double Last)> _counters = new(Comparer<(CharacterId, int)>.Create((a, b) =>
        a.Item1 != b.Item1 ? CompareIds(a.Item1, b.Item1) : a.Item2.CompareTo(b.Item2)));
    /// <summary>
    /// Per NPC: the status town it stood in when its last ANNOUNCEMENT (event 2) conversation ended, or when the player's talk took over one it was
    /// saying (the Dialogue's per-event map <c>+0xf8</c>, written by <c>FUN_140674830</c> and <c>FUN_140684320</c>, <b>Verified</b>; never cleared,
    /// not saved: <see cref="MessageDelivered"/>).
    /// </summary>
    readonly SortedDictionary<CharacterId, CampaignTown> _delivered = new(Comparer<CharacterId>.Create(CompareIds));
    /// <summary>
    /// Per NPC: the id of its pending <c>interrupt</c> dialogue, opened when the player talks to it.
    /// </summary>
    readonly SortedDictionary<CharacterId, string> _interrupts = new(Comparer<CharacterId>.Create(CompareIds));
    /// <summary>
    /// The dice rolled so far (the dialogue RNG's counter).
    /// </summary>
    ulong _rolls;
    /// <summary>
    /// The last request number given (<see cref="DialogueRequest.Id"/>).
    /// </summary>
    long _requestId;

    /// <summary>
    /// Monotonic counter bumped whenever dialogue locks, interrupts, cooldowns or open conversations change; display cache only (not hashed or
    /// saved).
    /// </summary>
    int _talkVersion;

    /// <summary>
    /// The current dialogue-state version for <see cref="Publishing.TalkViews"/> cache invalidation.
    /// </summary>
    internal int TalkVersion => _talkVersion;

    /// <summary>
    /// Last observed <see cref="SquadRegistry.Removals"/> for pruning gone squads.
    /// </summary>
    int _prunedSquadRemovals = -1;

    /// <summary>
    /// Last observed <see cref="CharacterTable.Removals"/> for pruning gone characters.
    /// </summary>
    long _prunedCharRemovals = -1;

    /// <summary>
    /// The NPCs on order 102, walking up to a player character to talk (<c>DA_TALK_TO_LEADER</c>).
    /// </summary>
    readonly ApproachQueue _npcApproaches;

    /// <summary>
    /// The characters on order 12, walking up to talk or trade.
    /// </summary>
    readonly PlayerTalks _talks;

    /// <summary>
    /// The owner of the talk orders 12, 102, 164 and 165 and their act-outs.
    /// </summary>
    readonly DialogueOrders _orders;

    /// <summary>
    /// The open player conversations, by the seat whose window shows them (<see cref="Conversation.Seat"/>); a seat has at most one, and a
    /// non-trader NPC is in the window of one seat at a time (<see cref="Start"/>).
    /// </summary>
    readonly SortedDictionary<int, Conversation> _opens = [];

    /// <summary>
    /// The conversations of <see cref="_opens"/> in its order, made again when it changes (<see cref="OpensChanged"/>): the sight pass asks for one
    /// of them per looker, and a walk of the sorted map allocates.
    /// </summary>
    Conversation[] _openList = [];

    /// <summary>
    /// The view of seat 0's open conversation published with the snapshot.
    /// </summary>
    ConversationView? _view;
    /// <summary>
    /// The last request to the host, by seat.
    /// </summary>
    readonly SortedDictionary<int, DialogueRequest> _requests = [];
    /// <summary>
    /// The camera cuts of announcements' starts.
    /// </summary>
    readonly AnnouncementCuts _cuts = new();

    /// <summary>
    /// The population system whose states and town levels the line checks read; null: the data's states and no town levels.
    /// </summary>
    readonly PopulationSystem? _population;

    /// <summary>
    /// The cultures' illegal goods and the smuggling messages posted (DC_HAS_ILLEGAL_ITEM).
    /// </summary>
    readonly IllegalGoods _illegalGoods;

    /// <summary>
    /// The arrival banter tries (<see cref="AreaArrival"/>) and the last one's result.
    /// </summary>
    readonly AreaArrivalDialogue _arrival;

    /// <summary>
    /// The character trading window (DA 41, 42, 48).
    /// </summary>
    readonly CharacterTrading _characterTrading;

    /// <summary>
    /// Confirmed noble charter donation. The normal sale consequences apply without paying the seller.
    /// </summary>
    internal void DonateRecruit(World world, CharacterCold recruit, CharacterCold trader, CharacterId customer) =>
        _characterTrading.Sell(world, recruit, trader, customer);

    /// <summary>
    /// The speakers following their targets while they talk (DA_FOLLOW_WHILE_TALKING).
    /// </summary>
    readonly TalkFollowers _followers;

    /// <summary>
    /// The town stalkers (DA_THUG_HUNTER).
    /// </summary>
    readonly TownStalkers _stalkers;

    /// <summary>
    /// Who started each character's last conversation (Dialogue <c>+0x2a0</c>).
    /// </summary>
    readonly ConversationStarters _starters = new();
    /// <summary>
    /// BFrizz's Extra Extensions' conditions 1000-1006, tested ahead of the line check.
    /// </summary>
    readonly ExtraExtensionChecks _extraChecks;
    /// <summary>
    /// BFrizz's Extra Extensions' item actions, run ahead of a line's other effects.
    /// </summary>
    readonly ExtraExtensionActions _extraActions;

    /// <summary>
    /// Sets up the dialogue system on <paramref name="data"/>'s dialogue (default settings when none are given) and its helpers.
    /// </summary>
    public DialogueSystem(PopulationData data, DialogueSettings? settings = null, PopulationSystem? population = null)
    {
        this._data = data;
        this._population = population;
        _dialogue = data.Dialogue;
        Settings = settings ?? new DialogueSettings();
        _talks = new(this);
        _npcApproaches = new(this);
        _illegalGoods = new(data);
        _arrival = new(this, data, _dialogue);
        _characterTrading = new(this, data);
        _extraChecks = new(this);
        _extraActions = new(data);
        _followers = new(this);
        _stalkers = new(this, data);
        _orders = new(_talks, _npcApproaches, _followers, _stalkers);
    }

    /// <summary>
    /// The settings.
    /// </summary>
    public DialogueSettings Settings { get; }

    /// <summary>
    /// The owner of the talk orders 12, 102, 164 and 165 (<see cref="World.OrderOwnerOf"/>).
    /// </summary>
    internal IOrderOwner TalkOrders => _orders;

    /// <summary>
    /// Registers the talk act-out (orders 12, 102 and 165).
    /// </summary>
    public void RegisterTasks(TaskHandlers tasks) => tasks.Register(CharacterTask.Talk, _orders);

    /// <summary>
    /// The result of the last arrival try (<see cref="AreaArrivalDialogue.ArrivalResult"/>).
    /// </summary>
    public (int Serial, bool Forget) ArrivalResult => _arrival.ArrivalResult;

    /// <summary>
    /// The squads' memories of characters (docs/game/dialogue.md "Squad memory"): written by dialogue effects and player conversations, read by the
    /// conditions.
    /// </summary>
    public SquadMemory Memory { get; } = new();

    /// <summary>
    /// Orders character ids by slot, then generation (the sorted maps' order).
    /// </summary>
    internal static int CompareIds(CharacterId a, CharacterId b) =>
        a.Slot != b.Slot ? a.Slot.CompareTo(b.Slot) : a.Generation.CompareTo(b.Generation);

    /// <summary>
    /// One open player conversation.
    /// </summary>
    sealed class Conversation
    {
        /// <summary>
        /// The NPC and the player character talking.
        /// </summary>
        public required CharacterId Npc, Player;
        /// <summary>
        /// The event the conversation was fired by.
        /// </summary>
        public required int Event;
        /// <summary>
        /// The seat whose window shows the conversation (<see cref="PlayerSeat.Id"/>); 0 for a bubble, which has no window.
        /// </summary>
        public int Seat { get; init; }

        /// <summary>
        /// The human faction the conversation is meant for while <see cref="Player"/> names nobody of one: a campaign's target faction for its
        /// announcement; null: not known, any player's.
        /// </summary>
        public PlayerFaction? Side { get; init; }

        /// <summary>
        /// The desk and talker whose bail list opens in this window after action 43 ends the conversation.
        /// </summary>
        public (CharacterId Npc, CharacterId Player)? BailAfter;

        /// <summary>
        /// Prisoners indexed by the choices in this seat's bail window, null for a regular conversation.
        /// </summary>
        public CharacterId[]? BailList { get; init; }

        /// <summary>
        /// The contract whose end the first line answers (<see cref="DialogueEvent.EndedContract"/>); null once that line is said.
        /// </summary>
        public string? EndedContract { get; set; }

        /// <summary>
        /// The Talk menu's dry run of the pick: conditions post no messages.
        /// </summary>
        public bool DryRun { get; init; }
        /// <summary>
        /// A line's chances (<c>chance temporary</c>, a <c>chance permanent</c> not rolled yet) pass when they are above 0: the pick answers whether
        /// a talk can open, the same each time it is asked (<see cref="CanTalk"/>).
        /// </summary>
        public bool HoldChances { get; set; }
        /// <summary>
        /// Opened by a player character's talk order (<see cref="ConversationView.PlayerStarted"/>).
        /// </summary>
        public bool PlayerStarted { get; init; }
        /// <summary>
        /// The dialogue root the conversation runs.
        /// </summary>
        public DialogueNode? Root;
        /// <summary>
        /// The NPC-side line on screen and who said it.
        /// </summary>
        public DialogueNode? Line;
        /// <summary>
        /// Who said <see cref="Line"/>.
        /// </summary>
        public CharacterId Speaker;
        /// <summary>
        /// The text of <see cref="Line"/> as shown.
        /// </summary>
        public string Text = "";
        /// <summary>
        /// The three interjectors the lines' speakers 1 to 3 name (none for an empty slot).
        /// </summary>
        public readonly CharacterId[] Interjectors = [CharacterId.None, CharacterId.None, CharacterId.None];
        /// <summary>
        /// The choices: a reply line, or <c>null</c> for <c>[...]</c> (continue <see cref="Line"/>) / <c>[Leave]</c> (when <see cref="Line"/> has no
        /// next).
        /// </summary>
        public readonly List<(DialogueNode? Reply, string Text, string? Shown)> Choices = [];
        /// <summary>
        /// The lines said so far, "name: text", for the window's log.
        /// </summary>
        public readonly List<string> Log = [];
        /// <summary>
        /// The conversation has ended (an effect or the last line); the caller closes it.
        /// </summary>
        public bool Ended;
    }

    /// <summary>
    /// Whether <paramref name="command"/> acts on a seat's own conversation window (a talk, a choice, an end): the window of the seat that gave it.
    /// </summary>
    static bool IsSeatWindowCommand(SimCommand command) => command is TalkOrder or DialogueChoice or EndConversation;

    /// <summary>
    /// Takes the Talk orders, the choices and ends of the open conversation, the character trade window, arrivals and dialogue events; then says
    /// bubbles a choice started and refreshes the view.
    /// </summary>
    public void Inputs(World world, IReadOnlyList<SimCommand> commands)
    {
        foreach (var command in commands)
        {
            switch (command)
            {
                case TalkOrder or DialogueChoice or EndConversation:
                    if (world.Players.SeatOf(command) is { } seat) ApplyToWindow(world, seat, command);
                    break;
                case Editing.InPlayEditorOpened:
                    if (world.Players.SeatOf(command) is { } opener) _requests.Remove(opener.Id);
                    break;
                case ConfirmCharacterTrade confirm:
                    if (world.Players.SeatOf(command) is { } tradeSeat) _characterTrading.ConfirmTrade(world, tradeSeat, confirm.Selected);
                    break;
                case CloseCharacterTrade:
                    if (world.Players.SeatOf(command) is { } closeSeat) _characterTrading.Close(closeSeat.Id);
                    break;
                case AreaArrival arrival:
                    _arrival.Arrive(world, arrival);
                    break;
                case DialogueEvent e:
                    if (e.Event == UnlockMyCageOrShackles && e.Dialogue is null) Freed(world, e.Npc, e.Target);
                    if (e.Dialogue is { } id)
                    {
                        if (_dialogue.Node(id) is { IsRoot: true } root) StartBubbles(world, e.Npc, e.Target, root, e.Event, ended: e.EndedContract);
                    }
                    else if (Settings.AmbientEvents) FireQueued(world, ThanksCutIn(world, e));

                    if (e.ResetsPlan && world.Characters.TryResolveNext(e.Npc, out int reset)) PlayerOrders.Wipe(world.Characters.Cold(reset)!);
                    break;
            }
        }
        // Bubbles a choice started (a crowd trigger) are said at once, also while the conversation window pauses the game.
        if (_bubbles.Count > 0) StepBubbles(world);
        RefreshView(world);
    }

    /// <summary>
    /// A talk, a choice or an end on the window of <paramref name="seat"/>, the seat that gave it: a choice or an end acts on that seat's open
    /// conversation only, and a talk ends it before the new one is given.
    /// </summary>
    void ApplyToWindow(World world, PlayerSeat seat, SimCommand command)
    {
        switch (command)
        {
            case TalkOrder t:
                End(world, seat.Id);
                GiveTalk(world, seat, t);
                break;
            case DialogueChoice choice when OpenOf(seat.Id) is { } open:
                Choose(world, open, choice.Index);
                if (OpenOf(seat.Id) is { Ended: true } ended) End(world, ended);
                break;
            case EndConversation:
                End(world, seat.Id);
                break;
        }
    }

    /// <summary>
    /// <see cref="World.FreedThanksFix"/>: a freed character's thanks (event 13) goes through the cut-in, which ends a conversation of its own still
    /// running (its last line on show after a talk) instead of dropping the event, as <c>FUN_140684990</c> does (#2060).
    /// </summary>
    static DialogueEvent ThanksCutIn(World world, DialogueEvent e) =>
        world.FreedThanksFix && e.Event == UnlockMyCageOrShackles ? e with { CutIn = true } : e;

    /// <summary>
    /// The slow-world step: the speech and trade window upkeep, the memory's ageing, the bubbles, the get-up events and the talk orders' act-outs
    /// (the player's talks, walk-ups, followers, stalkers; a talk's conversation opens in talk range). The sight events are
    /// <see cref="Perception.SightSystem"/>'s.
    /// </summary>
    public void SlowWorld(World world)
    {
        ExpireSpeech(world);
        _characterTrading.KeepCharacterTrade(world);
        PruneGone(world);
        Memory.Age(world);
        if (_bubbles.Count > 0) StepBubbles(world);
        if (Settings.AmbientEvents) SeeGettingUp(world);
        DropRunOutCooldowns(world);
        _starters.DropGone(world);
        _orders.Step(world);
        RefreshView(world);
    }

    /// <summary>
    /// Prunes squad memories for removed squads and per-character dialogue state for removed characters whenever removals occur.
    /// </summary>
    void PruneGone(World world)
    {
        if (world.Squads.Removals != _prunedSquadRemovals)
        {
            _prunedSquadRemovals = world.Squads.Removals;
            Memory.PruneRemovedSquads(world);
        }

        if (world.Characters.Removals == _prunedCharRemovals) return;

        _prunedCharRemovals = world.Characters.Removals;
        var table = world.Characters;
        if (_permanent.Count > 0)
        {
            List<(CharacterId, string)>? gone = null;
            foreach (var key in _permanent.Keys)
            {
                if (!table.TryResolveNext(key.Item1, out _)) (gone ??= []).Add(key);
            }

            if (gone is not null)
            {
                foreach (var key in gone) _permanent.Remove(key);
            }
        }

        if (_counters.Count > 0)
        {
            List<(CharacterId, int)>? gone = null;
            foreach (var key in _counters.Keys)
            {
                if (!table.TryResolveNext(key.Item1, out _)) (gone ??= []).Add(key);
            }

            if (gone is not null)
            {
                foreach (var key in gone) _counters.Remove(key);
            }
        }

        if (_interrupts.Count > 0)
        {
            List<CharacterId>? gone = null;
            foreach (var id in _interrupts.Keys)
            {
                if (!table.TryResolveNext(id, out _)) (gone ??= []).Add(id);
            }

            if (gone is not null)
            {
                foreach (var id in gone) _interrupts.Remove(id);
            }
        }
    }

    /// <summary>
    /// Gives a Talk order: a player character gets order 12 on an awake NPC through its queue (<see cref="PlayerOrders.Give"/>, the queue cleared
    /// unless <see cref="OrderCommand.Queued"/>); the order check (<c>FUN_1405d1940</c>, before the giver's clear) refuses a dumb talker, and a
    /// hostile NPC without a pending interrupt, prison hold, diplomat status or state-1 slavery is attacked instead.
    /// </summary>
    void GiveTalk(World world, PlayerSeat seat, TalkOrder order)
    {
        var table = world.Characters;
        if (seat.Id != 0 && !seat.MayOrder(table, order.Talker)) return;
        if (!table.TryResolveNext(order.Talker, out int p) || table.Cold(p) is not { IsPlayer: true } pc
            || !table.TryResolveNext(order.Target, out int n) || table.Cold(n) is not { IsPlayer: false } nc)
        {
            return;
        }
        // The order check (FUN_1405d1940, order 12): a character whose record says dumb refuses to talk to people.
        if (_data.Db.Find(pc.RecordId)?.GetBool("dumb") == true)
        {
            world.Post(order, Loc.Tr("{1} can't talk to people", world.ShownName(pc, ShownPlace.Notice)));
            return;
        }
        if (!Talkable(table, n) || SleepsThrough(table, n, DialogueEvents.PlayerTalkToMe)) return;
        // A campaign member with a pending interrupt (its negotiation), a caged NPC (#737), a diplomat (such as a Pacifier) and a state-1 slave talk
        // even when their faction is hostile (FUN_1407fb410, docs/game/ui-input.md "Quick right click on a character").
        if (_data.Relations.IsHostile(nc.Faction, world.Players.OfOrFirst(pc).Index) && !_interrupts.ContainsKey(order.Target) && !nc.IsImprisoned
            && nc.NpcClass != Data.Gameplay.FundamentalType.Diplomat && nc.SlaveState != 1)
        {
            world.Defer(new Combat.AttackOrder([order.Talker], order.Target) { Tick = world.Tick + 1, Cause = "talking to a hostile character" });
            return;
        }
        var entry = new OrderEntry(Data.Gameplay.Ai.TaskType.PlayerTalkTo, _orders) { Target = order.Target, Seat = seat.Id };
        PlayerOrders.Give(world, p, entry, order.Queued);
    }

    /// <summary>
    /// The talk distance beyond the target's radius while walking (7 x 3, <c>AI::isWithinChoppingRange</c> for a character, docs/game/dialogue.md
    /// "Player conversation").
    /// </summary>
    public const float TalkReach = 21;
    /// <summary>
    /// The reach that replaces <see cref="TalkReach"/> for a shopkeeper at its counter while <see cref="World.CounterTalk"/> is on (Meitou): the
    /// customer talks from the counter's front instead of walking round behind it (docs/game/dialogue.md "Player conversation", counter reach).
    /// </summary>
    public const float CounterTalkReach = 31;
    /// <summary>
    /// The largest height difference to talk across (the original's on the same floor; engine choice, the sim has no floors here).
    /// </summary>
    public const float TalkHeight = 35;

    /// <summary>
    /// Whether <paramref name="talker"/> is near enough <paramref name="target"/> to talk: X/Z within the target's scaled radius (footprint x body
    /// scale) + <see cref="TalkReach"/> while walking (<see cref="CounterTalkReach"/> for a shopkeeper standing at its counter,
    /// <see cref="CounterReach"/>), or twice <see cref="TalkReach"/> once the talker has stopped, and within <see cref="TalkHeight"/> in height.
    /// </summary>
    internal static bool InTalkRange(World world, int talker, int target)
    {
        var table = world.Characters;
        var (a, b) = (table.Next[talker].Position, table.Next[target].Position);
        bool stopped = (table.Next[talker].Flags & (ushort)MoveFlags.OnItsWay) == 0;
        float stride = stopped ? TalkReach * 2
            : CounterReach(world, target) ? CounterTalkReach
            : TalkReach;
        float reach = Combat.CombatSteering.Radius(table.Cold(target)) + stride;
        return Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z)) < reach && MathF.Abs(a.Y - b.Y) < TalkHeight;
    }

    /// <summary>
    /// Whether the character in <paramref name="target"/> is talked to across a shop counter: <see cref="World.CounterTalk"/> is on, it is not
    /// walking, and its AI goal is standing at a shopkeeper node (row 20, the node behind the counter).
    /// </summary>
    static bool CounterReach(World world, int target) =>
        world.CounterTalk
        && (world.Characters.Next[target].Flags & (ushort)MoveFlags.AnyPath) == 0
        && world.Characters.Cold(target)?.Ai?.Goal?.Task.Type == Data.Gameplay.Ai.TaskType.StandAtShopkeeperNode;

    /// <summary>
    /// Whether the character is alive, not imprisoned and not incapacitated.
    /// </summary>
    internal static bool Awake(CharacterTable table, int slot) =>
        table.Next[slot].Alive && table.Cold(slot) is { IsImprisoned: false } c && c.Medical?.Incapacitated != true;

    /// <summary>
    /// Whether a Talk order's target can be talked to: alive and not incapacitated, a caged one too (the order check <c>FUN_1405d1940</c> and the
    /// conversation start <c>FUN_140684320</c> test no imprisonment; Recruitable Prisoners' cage dialogue, #737).
    /// </summary>
    internal static bool Talkable(CharacterTable table, int slot) =>
        table.Next[slot].Alive && table.Cold(slot) is { } c && c.Medical?.Incapacitated != true;

    /// <summary>
    /// The events an asleep owner still fires, by bit (the mask <c>DAT_141eeaecc</c> of <c>FUN_140684990</c>, which shifts by the event's low five
    /// bits): 11, 23, 24, 25 and those 32 above them.
    /// </summary>
    const uint AsleepEvents = 0x03800800;

    /// <summary>
    /// Whether <paramref name="ev"/> is refused because its owner sleeps (<see cref="Carrying.CarrySystem.Asleep"/>): the original fires nothing
    /// at a sleeper but <see cref="AsleepEvents"/>, so a shopkeeper in bed neither greets nor answers a Talk (docs/game/dialogue.md "Firing an
    /// event").
    /// </summary>
    internal static bool SleepsThrough(CharacterTable table, int slot, int ev) =>
        (AsleepEvents >> (ev & 31) & 1) == 0 && Carrying.CarrySystem.Asleep(table, slot);

    /// <summary>
    /// The open conversation in <paramref name="seat"/>'s window, or null.
    /// </summary>
    Conversation? OpenOf(int seat) => _opens.GetValueOrDefault(seat);

    /// <summary>
    /// Keeps the participants in open player conversations on the server's full clock even if they move apart.
    /// </summary>
    internal void GatherParticipants(HashSet<CharacterId> participants)
    {
        foreach (var talk in _opens.Values)
        {
            participants.Add(talk.Npc);
            participants.Add(talk.Player);
        }
    }

    /// <summary>
    /// The open conversation whose NPC is <paramref name="who"/>, in any seat's window, or null.
    /// </summary>
    Conversation? OpenWithNpc(CharacterId who)
    {
        foreach (var o in _openList)
            if (o.Npc == who) return o;

        return null;
    }

    /// <summary>
    /// Whether <paramref name="who"/> is either side of an active (non-ended) open player conversation, in any seat's window.
    /// </summary>
    bool InOpenTalk(CharacterId who)
    {
        foreach (var o in _openList)
            if (!o.Ended && (o.Npc == who || o.Player == who)) return true;

        return false;
    }

    /// <summary>
    /// Makes <see cref="_openList"/> again; after every change of <see cref="_opens"/>.
    /// </summary>
    void OpensChanged() => _openList = [.. _opens.Values];

    /// <summary>
    /// Whether <paramref name="c"/> is a seat's open conversation (not a bubble, nor one already ended).
    /// </summary>
    bool IsOpen(Conversation c) => _opens.TryGetValue(c.Seat, out var open) && open == c;

    /// <summary>
    /// Whether a conversation of <paramref name="seat"/> with <paramref name="npc"/> cannot open now: the seat's window is taken, or the NPC is in the
    /// window of another seat when <paramref name="shared"/> is false (a non-trader NPC is busy for the others until that conversation ends).
    /// </summary>
    internal bool WindowBusy(int seat, CharacterId npc, bool shared = false) =>
        _opens.ContainsKey(seat) || !shared && OpenWithNpc(npc) is not null;

    /// <summary>
    /// The seat whose window a conversation of <paramref name="c"/> with <paramref name="player"/> is in: its own for an open one, else the first seat
    /// of the player character's faction.
    /// </summary>
    int SeatOf(World world, Conversation c, CharacterId player) =>
        IsOpen(c) ? c.Seat : world.Players.SeatOrFirst(Cold(world, player)).Id;

    /// <summary>
    /// The farthest the talking player character may be from the camera for a player conversation to start (<c>FUN_140684320</c>, constant 9216).
    /// </summary>
    public const float CameraReach = 9216;

    /// <summary>
    /// <see cref="NearestCameraSeat"/>'s answer when no player's window can show the conversation.
    /// </summary>
    internal const int NoSeat = -1;

    /// <summary>
    /// Whether the talker is more than <see cref="CameraReach"/> from the focus of the camera of <paramref name="seat"/>, the seat whose window the
    /// conversation would open in (no focus known: never; headless runs and tests have none). On a server each seat has its own camera, so a joiner's
    /// talk far from the host's camera opens.
    /// </summary>
    bool TooFarFromCamera(CharacterTable table, int seat, CharacterId talker) =>
        _population?.FocusOf(seat) is { } focus
        && table.TryResolveNext(talker, out int p)
        && Vector3.Distance(table.Next[p].Position, focus) > CameraReach;

    /// <summary>
    /// The seat a conversation with <paramref name="talker"/> opens in when no seat gave the talk (an NPC's walk-up): of the seats a player plays
    /// (<see cref="ClanMembership.IsPlayed"/>) that play the talker's faction, the one whose camera is nearest the talker (on a server each seat has
    /// its own, so a walk-up to a joiner's character opens in the joiner's window), else the first of them; seat 0 for a talker of no seat's faction
    /// in a single player's world. <see cref="NoSeat"/> when no player plays the talker's faction: a server's seat 0 has nobody at its window, and a
    /// conversation opened there was never answered and held the world (#3001).
    /// </summary>
    internal int NearestCameraSeat(World world, CharacterId talker)
    {
        var faction = world.Players.SeatFor(Cold(world, talker))?.Faction;
        if (faction is null) return world.Settings.Server is null ? 0 : NoSeat;

        Vector3? at = world.Characters.TryResolveNext(talker, out int p) ? world.Characters.Next[p].Position : null;
        PlayerSeat? played = null, nearest = null;
        float nearestDistance = float.MaxValue;
        foreach (var candidate in world.Players.Seats)
        {
            if (candidate.Faction != faction || !ClanMembership.IsPlayed(world, candidate)) continue;

            played ??= candidate;
            if (at is null || _population?.FocusOf(candidate.Id) is not { } focus) continue;

            float distance = Vector3.Distance(at.Value, focus);
            if (distance >= nearestDistance) continue;

            (nearest, nearestDistance) = (candidate, distance);
        }

        return (nearest ?? played)?.Id ?? NoSeat;
    }

    /// <summary>
    /// Event 1 without a pending interrupt is refused when its target, the talker, is in a campaign of its faction (<c>FUN_140684990</c> asks
    /// <c>FUN_1409c4b90</c> of the talker, not of the NPC; docs/game/dialogue.md "Firing an event").
    /// </summary>
    bool TalkerInCampaign(World world, CharacterId npc, CharacterId talker, int ev) =>
        ev == DialogueEvents.PlayerTalkToMe && !_interrupts.ContainsKey(npc)
        && world.Characters.TryResolveNext(talker, out int t) && world.Characters.Cold(t) is { } tc
        && CharacterFacts.Campaign(world, tc) is not null;

    /// <summary>
    /// Fires <paramref name="ev"/> at <paramref name="npc"/> with <paramref name="player"/> as its target and opens the conversation
    /// (docs/game/dialogue.md "Player conversation"); <paramref name="playerStarted"/>: a player character's talk order opens it.
    /// <paramref name="seat"/> is the seat whose window shows it (-1: <see cref="NearestCameraSeat"/>); a non-trader NPC that is in the window of
    /// another seat does not open one.
    /// </summary>
    internal void Start(World world, CharacterId npc, CharacterId player, int ev, bool quiet = false, bool playerStarted = false, int seat = -1)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(npc, out int n) || table.Cold(n) is not { } nc) return;
        string pair = $"{EventLog.Who(world, npc)} with {EventLog.Who(world, player)}, {DialogueLog.Event(ev)}";
        int owner = seat >= 0 ? seat : NearestCameraSeat(world, player);
        if (owner == NoSeat)
        {
            world.DialogueLines.Line(world, "talk", $"{pair}: not opened, no player plays the talker's faction");
            return;
        }
        if (ev == DialogueEvents.PlayerTalkToMe && TooFarFromCamera(table, owner, player))
        {
            world.DialogueLines.Line(world, "talk", $"{pair}: not opened, the talker is too far from the camera");
            return;
        }
        if (SleepsThrough(table, n, ev))
        {
            world.DialogueLines.Line(world, "talk", $"{pair}: not opened, asleep");
            return;
        }
        if (StarterRefuses(world, npc, ev))
        {
            world.DialogueLines.Line(world, "talk", $"{pair}: not opened, the starter of its last conversation still talks");
            return;
        }
        if (TalkerInCampaign(world, npc, player, ev))
        {
            world.DialogueLines.Line(world, "talk", $"{pair}: not opened, the talker is in a campaign");
            return;
        }

        if (OpenWithNpc(npc) is { } busy && busy.Seat != owner && !(ev == DialogueEvents.PlayerTalkToMe && Trades(world, n)))
        {
            world.DialogueLines.Line(world, "talk", $"{pair}: not opened, it talks to seat {busy.Seat}");
            return;
        }

        var c = new Conversation { Npc = npc, Player = player, Event = ev, PlayerStarted = playerStarted, Seat = owner };
        var interrupt = _interrupts.Remove(npc, out var pending) && _dialogue.Node(pending) is { IsRoot: true } root ? root : null;
        IReadOnlyList<DialogueNode> roots = interrupt is not null ? interrupt.Children : SetOf(world, n).For(ev);
        string from = pending is null ? $"{roots.Count} root(s) of the event" : $"pending interrupt {pending}";

        // A pending interrupt's root is taken as it is: only its lines are checked, never its own lock, conditions or chances (FUN_140684990 hands
        // the root to FUN_140684320, which picks among its children, Verified). A line picked under it names it as its root through c.Root.
        c.Root = interrupt;
        var picked = Pick(world, c, roots);
        if (picked is not { } p)
        {
            world.DialogueLines.Line(world, "talk", $"{pair}: nothing to say (from {from})");
            if (!quiet) world.PostAbout(Cold(world, player), NothingToSay(world, nc));
            return;
        }

        if (Announcing(npc)) Deliver(world, npc);   // the talk cuts an announcement short: it counts as delivered (FUN_140684320)
        DropBubbles(npc);   // the conversation takes over the NPC's dialogue state: a chain it was saying does not go on after (#707)
        _starters.Started(npc, player);
        world.DialogueLines.Line(world, "talk", $"{pair}: conversation opens with {DialogueLog.Node(p.Root ?? p.Line)} (from {from})");
        _opens[owner] = c;
        OpensChanged();
        _talkVersion++;
        FaceOnce(world, n, player);
        c.Root = p.Root;

        // A Talk's opening line is picked before the start, which sets the talker as the target before saying it (FUN_140684990, FUN_140684320,
        // Verified): a squad search during the pick moves nothing. A pending interrupt's line is picked inside the start, after that reset.
        if (interrupt is null) c.Player = player;

        if (IsNpcSide(p.Line.Speaker)) Say(world, c, p.Line, p.Speaker, p.Through);
        else Offer(world, c, p.Root ?? p.Line);

        // The start ends by writing the talker back (FUN_140684320, Verified): a search while the line's replies were checked moved the target for
        // those checks only; the window, the replies and Trade stay with the talker. A search in a line reached by a reply keeps its move.
        if (c.Ended) End(world, c);
        else c.Player = player;
    }

    /// <summary>
    /// A conversation's start turns its owner once to face the other party (<c>FUN_140684320</c> for the player's, <c>FUN_140683f90</c> for a
    /// bubble's: the owner's mover, Dialogue <c>+0x180</c>, <b>Verified</b>), unless the owner is down or carried (<c>FUN_1407d1440</c>) or talks to
    /// itself; nobody is stopped and the other party is not turned.
    /// </summary>
    static void FaceOnce(World world, int owner, CharacterId other)
    {
        var table = world.Characters;
        if (table.Cold(owner) is not { CarriedBy.IsNone: true } oc || oc.Medical is { Incapacitated: true }) return;
        if (!table.TryResolveNext(other, out int o) || o == owner) return;

        DialogueOrders.Face(table, owner, table.Next[o].Position);
    }

    /// <summary>
    /// The character's dialogue (its record, its squad's template and its role, docs/game/dialogue.md "Who has which dialogue").
    /// </summary>
    internal DialogueSet SetOf(World world, int slot)
    {
        var cold = world.Characters.Cold(slot)!;
        var squad = cold.SquadId >= 0 ? world.Squads.Find(cold.SquadId) : null;
        bool animal = cold.Fighter?.IsAnimal ?? cold.Appearance?.Animal is not null;
        string? playerFaction = null;
        if (cold.IsPlayer)
        {
            int human = world.Players.OfOrFirst(cold).Index;
            if (_data.Relations.Knows(human)) playerFaction = _data.FactionRecord(human).Id;
        }

        return _dialogue.SetFor(cold.RecordId, squad?.TemplateId, squad is not null && squad.Leader == world.Characters.IdOf(slot),
            cold.IsPlayer, animal, playerFaction);
    }

    /// <summary>
    /// Whether the NPC in <paramref name="slot"/> has a pending interrupt or at least one <see cref="DialogueEvents.PlayerTalkToMe"/> root (fast
    /// pre-filter before <see cref="CanTalk"/>).
    /// </summary>
    internal bool MayTalk(World world, int slot) =>
        _interrupts.ContainsKey(world.Characters.IdOf(slot)) || SetOf(world, slot).HasPlayerTalk;

    /// <summary>
    /// Whether the character's dialogue has a line for one of the sight events (<see cref="DialogueEvents.Sight"/>): the original's Dialogue
    /// <c>+0x28</c> flag, without which its sight pass reacts to nobody it sees (docs/game/dialogue.md "Sight").
    /// </summary>
    public bool HasSightLines(World world, int slot) => SetOf(world, slot).HasSightLines;

    /// <summary>
    /// The character offers Trade: its squad has a shop, or has no home building and a template with <c>vendors</c> (a Caravan, stocked at its first
    /// trade), and its record says <c>is trader</c> or its dialogue reaches a Trade line (docs/game/economy.md "Who trades"); the guards and other
    /// members of a trader squad do not, nor does a trader held in a cage (engine choice) or a vendor the server's vendor respawn replaced
    /// (<see cref="CharacterCold.FormerVendor"/>).
    /// </summary>
    public bool Trades(World world, int slot) => Trades(world, slot, out _);

    /// <summary>
    /// <see cref="Trades(World, int)"/>, with <paramref name="withoutTalk"/> set for a trader whose dialogue has no Trade line, conditions not
    /// checked (<see cref="DialogueSet.Trades"/>): only its record says <c>is trader</c>, and its trade opens without a conversation (engine choice:
    /// the original opens a trade from a Trade line only). One with Trade lines trades only through a talk.
    /// </summary>
    internal bool Trades(World world, int slot, out bool withoutTalk)
    {
        withoutTalk = false;
        if (world.Characters.Cold(slot) is not { IsPlayer: false, IsImprisoned: false, FormerVendor: false, SquadId: >= 0 } cold) return false;
        if (world.Squads.Find(cold.SquadId) is not { } squad) return false;
        if (squad.Shop is null && (squad.HomeBuilding is not null || !(_data.Db.Find(squad.TemplateId)?.ReferenceCount("vendors") > 0))) return false;
        if (SetOf(world, slot).Trades) return true;

        withoutTalk = _data.Db.Find(cold.RecordId)?.GetBool("is trader") == true;
        return withoutTalk;
    }

    /// <summary>
    /// Whether a character of CHARACTER record <paramref name="recordId"/> would trade as a member of a squad of template
    /// <paramref name="templateId"/> with a shop (<see cref="Trades"/>'s record test), leading it or not: its record says <c>is trader</c> or its
    /// dialogue reaches a Trade line in that place (the server's vendor respawn tells a shop's vendor by it).
    /// </summary>
    internal bool WouldTrade(string recordId, string templateId, bool leader) =>
        _data.Db.Find(recordId)?.GetBool("is trader") == true || _dialogue.SetFor(recordId, templateId, leader, false, false).Trades;

    /// <summary>
    /// Whether a character of CHARACTER record <paramref name="recordId"/> in a squad of template <paramref name="templateId"/>, leading it or not,
    /// would serve players without a shop's stock (<see cref="DialogueSet.Serves"/>): slaves, animals or a new look.
    /// </summary>
    internal bool WouldServe(string recordId, string templateId, bool leader) => _dialogue.SetFor(recordId, templateId, leader, false, false).Serves;

    /// <summary>
    /// Whether this resident post offers bounty payments or prisoner bail.
    /// </summary>
    internal bool BountyDesk(string recordId, string templateId, bool leader)
    {
        var set = _dialogue.SetFor(recordId, templateId, leader, false, false);
        return set.HasEffect(DialogueActions.PayBounty) || set.HasEffect(ChoosePrisonerBail);
    }

    /// <inheritdoc/>
    public bool CanTalk(World world, int slot, CharacterId? talker = null)
    {
        if (world.Characters.Cold(slot) is not { IsPlayer: false }) return false;
        if (SleepsThrough(world.Characters, slot, DialogueEvents.PlayerTalkToMe)) return false;

        var npc = world.Characters.IdOf(slot);
        if (_interrupts.ContainsKey(npc)) return true;
        var roots = SetOf(world, slot).For(DialogueEvents.PlayerTalkToMe);
        if (roots.Count == 0) return false;
        if (talker is not { } player) return true;
        // A dry run of Start's pick with every chance held, so the menu offers no Talk that can only end in "has nothing to say", and the answer
        // does not change with the world's dice (a server rolls them all the time: the pointer flickered at the send rate).
        return TrialPick(world, npc, player, roots, holdChances: true) is not null;
    }

    /// <summary>
    /// Per-thread dry-run state for <see cref="TrialPick"/> so parallel seat captures can evaluate talkability without mutating shared dice or
    /// permanent chance memoization.
    /// </summary>
    sealed class TrialState
    {
        /// <summary>
        /// Reused only for line checks. The walk can retarget the player, enter a root and choose interjectors.
        /// </summary>
        public readonly Conversation Trial = new()
        {
            Npc = CharacterId.None,
            Player = CharacterId.None,
            Event = DialogueEvents.PlayerTalkToMe,
            DryRun = true,
        };

        /// <summary>
        /// Dry-run roll counter isolated to the current thread.
        /// </summary>
        public ulong Rolls;

        /// <summary>
        /// Dry-run permanent chance outcomes isolated to the current thread.
        /// </summary>
        public readonly Dictionary<(CharacterId, string), bool> Permanent = [];
    }

    /// <summary>
    /// Active dry-run state on the calling thread, or null during live dialogue.
    /// </summary>
    [ThreadStatic]
    static TrialState? s_trial;

    /// <summary>
    /// Reused per-thread dry-run scratch container to avoid per-call allocations.
    /// </summary>
    [ThreadStatic]
    static TrialState? s_trialScratch;

    /// <summary>
    /// The line a talk of <paramref name="player"/>'s to <paramref name="npc"/> would open with: <see cref="Start"/>'s pick using per-thread dry-run
    /// dice and memoization so parallel seat captures never mutate shared state. <paramref name="holdChances"/>: whether any line can open it
    /// instead, whatever the dice (<see cref="Conversation.HoldChances"/>), the remaining draws (an interjector) from fixed dice.
    /// </summary>
    Picked? TrialPick(World world, CharacterId npc, CharacterId player, IReadOnlyList<DialogueNode> roots, bool holdChances = false)
    {
        var previous = s_trial;
        var state = previous is null ? (s_trialScratch ??= new TrialState()) : new TrialState();
        state.Rolls = holdChances ? 0 : _rolls;
        state.Permanent.Clear();
        s_trial = state;

        var trial = state.Trial;
        trial.Npc = npc;
        trial.Player = player;
        trial.HoldChances = holdChances;
        Array.Fill(trial.Interjectors, CharacterId.None);

        try
        {
            return Pick(world, trial, roots, firstOnly: holdChances && CanStopAtFirstLine(roots));
        }
        finally
        {
            s_trial = previous;
            trial.Root = null;
            state.Permanent.Clear();
        }
    }

    /// <summary>
    /// Keep the full walk for custom callbacks and trees where a later line can set a speaker's first personality roll, even in a dry run.
    /// </summary>
    bool CanStopAtFirstLine(IReadOnlyList<DialogueNode> roots)
    {
        if (Extensions?.DialogueConditions.Count > 0) return false;

        var states = _population?.States ?? _data.States;
        if (states is not WorldStates && !ReferenceEquals(states, IWorldStates.None)) return false;

        return !_checksPersonality.GetOrAdd(roots, ChecksAnyPersonality);
    }

    /// <summary>
    /// Whether a check in any of these trees can call <see cref="Personality.Of"/> for the NPC or an interjector.
    /// </summary>
    static bool ChecksAnyPersonality(IReadOnlyList<DialogueNode> roots)
    {
        var seen = new HashSet<DialogueNode>();
        foreach (var root in roots)
        {
            if (LeadsTo(root, ChecksPersonality, seen)) return true;
        }

        return false;
    }

    /// <summary>
    /// Whether Meitou's Trade order may open the trade with the trader in <paramref name="slot"/> for <paramref name="talker"/> at once. The original
    /// trades only through a dialogue line with the Trade effect (docs/game/economy.md "Who trades"), so a trader whose dialogue has such lines opens
    /// the trade only when the line a talk would open with (a dry run of <see cref="Start"/>'s pick) leads to one: the shopkeepers' "I ain't trading
    /// with no thief!" (DC 23 STOLE_FROM_ME on the talker) has none, so a thief gets that conversation instead (#1506). The conditions of the lines
    /// below that one are not checked, since its effects and the replies chosen can change them (engine choice). With no line that passes it has
    /// nothing to say and trades nothing, as a bar guard to whom a dialogue mod gave a Trade line for player towns (#3277). A trader without Trade
    /// lines (<c>is trader</c>) opens it, as does a shopkeeper of the player's faction with nothing to say (a code mod's shop, Meitou only: nobody
    /// talks to one).
    /// </summary>
    internal bool OpensTrade(World world, int slot, CharacterId talker)
    {
        var set = SetOf(world, slot);
        if (!set.Trades) return true;

        var npc = world.Characters.IdOf(slot);
        var roots = set.For(DialogueEvents.PlayerTalkToMe);
        var picked = TrialPick(world, npc, talker, roots);

        return picked is { } p ? LeadsToTrade(p.Line) : world.Characters.Cold(slot) is { IsPlayer: true };
    }

    /// <summary>
    /// Whether <paramref name="node"/> or a line under it has the Trade effect (<see cref="LeadsTo"/>).
    /// </summary>
    static bool LeadsToTrade(DialogueNode node) => LeadsTo(node, static n => n.Effects.Any(e => e.Action == DialogueActions.Trade), []);

    /// <summary>
    /// The one way to ask whether <paramref name="node"/> or any line under it passes <paramref name="test"/> (conditions of the lines below not
    /// checked, as <see cref="DialogueSet.Trades"/>); never walk <see cref="DialogueNode.Children"/> by hand, whose lines can lead back up.
    /// </summary>
    static bool LeadsTo(DialogueNode node, Func<DialogueNode, bool> test, HashSet<DialogueNode> seen) =>
        seen.Add(node) && (test(node) || node.Children.Any(n => LeadsTo(n, test, seen)));

    /// <summary>
    /// Whether <paramref name="t"/> is a speaker on the NPC's side (itself, an interjector or its whole squad).
    /// </summary>
    static bool IsNpcSide(Talker t) => t is Talker.Me or Talker.Interjector1 or Talker.Interjector2 or Talker.Interjector3 or Talker.WholeSquad;

    /// <summary>
    /// The NPC side says <paramref name="line"/> (docs/game/dialogue.md "Saying a line"): a text, marked used with the interjection nodes
    /// <paramref name="through"/> its pick went through, its effects at once, then the choices.
    /// </summary>
    void Say(World world, Conversation c, DialogueNode line, CharacterId speaker, IReadOnlyList<DialogueNode> through)
    {
        if (line.Children.Count == 0)
        {
            SayAsBubble(world, c, line, speaker, through);
            return;
        }

        c.Line = line;
        c.Speaker = speaker;
        MarkUsed(world, c, line, through);
        var (said, shown) = Line(world, c, line, speaker, speaker, c.Player);
        string cost = MoneySuffix(line);
        string text = said + cost;
        c.Text = shown + cost;
        string name = world.ShownName(speaker, ShownPlace.Dialogue);
        c.Log.Add($"{name}: {c.Text}");
        world.Said(name, c.Text, false, speaker, c.Player);
        world.DialogueLines.Line(world, "say", $"{EventLog.Who(world, speaker)} to {EventLog.Who(world, c.Player)}: \"{text}\" "
            + $"(line {DialogueLog.Node(line)}{DialogueLog.Effects(line)})");
        RunEffects(world, c, line, speaker);
        if (c.Ended) return;
        Offer(world, c, line);
    }

    /// <summary>
    /// A player conversation's NPC line with no children (<c>FUN_1406839a0</c>, <b>Verified</b>): the conversation ends and the line is said as a
    /// bubble (<c>FUN_140683910</c>: its text and bubble, then its effects), never shown in the window.
    /// </summary>
    void SayAsBubble(World world, Conversation c, DialogueNode line, CharacterId speaker, IReadOnlyList<DialogueNode> through)
    {
        c.Ended = true;
        if (!world.Characters.TryResolveNext(speaker, out int n)) return;

        SayBubble(world, new Bubble(c, line, world.Tick, speaker) { Through = through }, n);
    }

    /// <summary>
    /// The choices after <paramref name="line"/> (docs/game/dialogue.md "Choices"): the passing children in order; an NPC-side one makes a single
    /// <c>[...]</c>.
    /// </summary>
    void Offer(World world, Conversation c, DialogueNode line)
    {
        c.Choices.Clear();
        foreach (var child in line.Children)
        {
            if (child.Interjection)
            {
                if (FindInterjector(world, c, child) is null) continue;

                c.Choices.Clear();
                c.Choices.Add((null, "[...]", null));
                return;
            }
            if (!SpeakerOf(world, c, child, out var speaker)) continue;
            var me = IsNpcSide(child.Speaker) ? speaker : c.Npc;
            if (!Check(world, c, child, me, c.Player)) continue;
            if (IsNpcSide(child.Speaker))
            {
                c.Choices.Clear();
                c.Choices.Add((null, "[...]", null));
                return;
            }
            if (world.RobotReplyFix && RobotOnlyReply(line, Cold(world, speaker))) continue;
            var (said, shown) = Line(world, c, child, c.Player, c.Player, c.Npc);
            string cost = MoneySuffix(child);
            // a choice with no text and no cost is never offered (FUN_140680130); the button shows the mods' text
            if ((said + cost).Length > 0) c.Choices.Add((child, said + cost, shown + cost));
        }
        if (c.Choices.Count == 0) c.Choices.Add((null, LeaveChoice, null));
    }

    /// <summary>
    /// Whether <paramref name="line"/> targets only robot races and <paramref name="speaker"/> is neither a robot nor fitted with a robot limb
    /// (<see cref="HasRobotLimbs"/>; <see cref="World.RobotReplyFix"/>, #1468).
    /// </summary>
    bool RobotOnlyReply(DialogueNode line, CharacterCold? speaker) =>
        line.TargetRace.Count > 0
        && !HasRobotLimbs(speaker)
        && line.TargetRace.All(id => _data.Db.Find(id)?.GetBool("is robot") == true);

    /// <summary>
    /// Answers choice <paramref name="index"/> of <paramref name="c"/>: a bail list's pick, a reply said and its next line, or <c>[...]</c>
    /// and <c>[Leave]</c>.
    /// </summary>
    void Choose(World world, Conversation c, int index)
    {
        if ((uint)index >= (uint)c.Choices.Count) return;
        if (c.BailList is not null)
        {
            ChooseBail(world, c, index);
            return;
        }
        var (reply, text, chosen) = c.Choices[index];
        if (reply is not null && !StillOffered(world, c, reply)) return;

        bool leave = reply is null && text == LeaveChoice;
        if (world.DialogueChoiceObservers.Picked(world, c.Player, c.Npc, reply?.Record.StringId ?? "", text, index, leave))
        {
            c.Ended = true;
            return;
        }
        DialogueNode? from = c.Line;
        if (reply is not null)
        {
            string name = world.ShownName(c.Player, ShownPlace.Dialogue);
            c.Log.Add($"{name}: {chosen ?? text}");
            world.Said(name.Length > 0 ? name : "Player", chosen ?? text, true, c.Player, c.Player);
            world.DialogueLines.Line(world, "reply", $"{EventLog.Who(world, c.Player)} to {EventLog.Who(world, c.Npc)}: \"{text}\" "
                + $"(line {DialogueLog.Node(reply)}{DialogueLog.Effects(reply)})");
            MarkUsed(world, c, reply, []);
            RunEffects(world, c, reply, c.Npc);
            if (c.Ended) return;
            from = reply;
        }
        else if (text == LeaveChoice || from is null)
        {
            c.Ended = true;
            return;
        }
        var next = Pick(world, c, from.Children);
        if (next is not { } p)
        {
            c.Ended = true;
            return;
        }
        if (IsNpcSide(p.Line.Speaker)) Say(world, c, p.Line, p.Speaker, p.Through);
        else
        {
            c.Choices.Clear();
            var (said, shown) = Line(world, c, p.Line, c.Player, c.Player, c.Npc);
            string cost = MoneySuffix(p.Line);
            if ((said + cost).Length == 0) c.Ended = true;   // nothing to offer: the conversation ends
            else c.Choices.Add((p.Line, said + cost, shown + cost));
        }
    }

    /// <summary>
    /// Ends the conversation open in <paramref name="seat"/>'s window, if any (<see cref="End(World, Conversation)"/>).
    /// </summary>
    void End(World world, int seat)
    {
        if (OpenOf(seat) is { } open) End(world, open);
    }

    /// <summary>
    /// Ends the open conversation <paramref name="c"/> (<c>FUN_140674830</c>): the event counter and its time, the speaker squad's memory of the
    /// partner; nobody's AI is reset. Opens the seat's queued character trading window or bail list.
    /// </summary>
    void End(World world, Conversation c)
    {
        if (!IsOpen(c)) return;
        _opens.Remove(c.Seat);
        OpensChanged();
        _talkVersion++;
        _starters.Ended(c.Npc);
        world.DialogueLines.Line(world, "talk", $"{EventLog.Who(world, c.Npc)} with {EventLog.Who(world, c.Player)}: conversation ends");
        if (c.Seat == 0) _view = null;

        // the bail list closing: the conversation was counted already
        if (c.BailList is not null) return;

        var key = (c.Npc, c.Event);
        var (count, _) = _counters.GetValueOrDefault(key);
        _counters[key] = (count + 1, world.GameHours);
        // A player conversation (event 1) leaves the speaker's squad remembering the partner (FUN_140674830; other events do not).
        if (c.Event == DialogueEvents.PlayerTalkToMe && world.Characters.TryResolveNext(c.Npc, out int n)
            && world.Characters.Cold(n) is { SquadId: >= 0 } nc)
            Memory.Remember(world, nc.SquadId, c.Player, MemoryTag.None);

        OpenBail(world, c);

        _characterTrading.OpenCharacterTrade(world, c.Seat);
    }

    /// <summary>
    /// Marks <paramref name="line"/>, the interjection nodes <paramref name="through"/> its pick went through and the conversation's root used at
    /// this game hour (the original's stamp walks the line's parent chain, <c>FUN_140671770</c>, and an interjection node is a parent:
    /// docs/game/dialogue.md "Last use"). Without the nodes a once-only interjection, such as the bar patrons' Twomoon story, was told again
    /// whenever its root's own limit ran out (#1695).
    /// </summary>
    void MarkUsed(World world, Conversation c, DialogueNode line, IReadOnlyList<DialogueNode> through)
    {
        int scope = ClanScope(world, Cold(world, c.Npc), Cold(world, c.Player));
        double now = world.GameHours;
        StampUse(scope, line.StringId, now);
        foreach (var node in through) StampUse(scope, node.StringId, now);
        if (c.Root is { } root) StampUse(scope, root.StringId, now);
        _talkVersion++;
    }

    /// <summary>
    /// The human faction ordinal that scopes dialogue cooldowns and locks in <see cref="PlayerMode.FreeClans"/>: the target's clan ordinal when it
    /// is a clan after the first, else the speaker's, else 0 (the first faction, non-human conversations, or <see cref="PlayerMode.SharedCoop"/>).
    /// </summary>
    internal static int ClanScope(World world, CharacterCold? mc, CharacterCold? tc)
    {
        if (world.Players.Mode != PlayerMode.FreeClans) return 0;

        if (tc is not null && world.Players.OfCharacter(tc) is { Ordinal: > 0 } targetClan) return targetClan.Ordinal;
        if (mc is not null && world.Players.OfCharacter(mc) is { Ordinal: > 0 } speakerClan) return speakerClan.Ordinal;
        return 0;
    }

    /// <summary>
    /// Looks up the game hour <paramref name="id"/> was last used for the conversation's scope (<see cref="ClanScope"/>).
    /// </summary>
    bool TryLastUse(World world, CharacterCold? mc, CharacterCold? tc, string id, out double hours)
    {
        int scope = ClanScope(world, mc, tc);
        return scope > 0 ? _clanLastUse.TryGetValue((scope, id), out hours) : _lastUse.TryGetValue(id, out hours);
    }

    /// <summary>
    /// Stamps <paramref name="id"/> used at <paramref name="hours"/> for <paramref name="scope"/> (0: global; &gt; 0: that clan's table).
    /// </summary>
    void StampUse(int scope, string id, double hours)
    {
        if (scope > 0) _clanLastUse[(scope, id)] = hours;
        else _lastUse[id] = hours;
    }

    /// <summary>
    /// The game hour each line, root and word swap was last used, by its string id (saved by <see cref="Saving.LineUseSave"/>).
    /// </summary>
    internal IReadOnlyDictionary<string, double> LastUses => _lastUse;

    /// <summary>
    /// Sets the game hour <paramref name="id"/> was last used (a load's <see cref="Saving.LineUseSave"/>).
    /// </summary>
    internal void SetLastUse(string id, double hours) => _lastUse[id] = hours;

    /// <summary>
    /// The game hour each line, root and word swap was last used for a clan, by the clan's ordinal (&gt; 0; saved in the clans' sidecar).
    /// </summary>
    internal ILookup<int, (string Id, double Hours)> ClanLastUses() =>
        _clanLastUse.ToLookup(use => use.Key.Faction, use => (use.Key.Line, use.Value));

    /// <summary>
    /// Sets the game hour <paramref name="id"/> was last used for clan <paramref name="ordinal"/> (a clans sidecar load).
    /// </summary>
    internal void SetClanLastUse(int ordinal, string id, double hours)
    {
        if (ordinal > 0) _clanLastUse[(ordinal, id)] = hours;
    }

    /// <summary>
    /// The next dialogue roll of <paramref name="who"/>'s (using per-thread dry-run dice during <see cref="TrialPick"/>, else <see cref="_rolls"/>).
    /// </summary>
    ulong NextRoll(World world, CharacterId who)
    {
        ulong roll = s_trial is { } trial ? trial.Rolls++ : _rolls++;
        return Rng.Hash(world.RollSeed, Rng.Key(who), RngPurpose.Dialogue, roll);
    }

    /// <summary>
    /// One of the line's texts: none, its only one, or a roll's pick.
    /// </summary>
    string PickText(World world, CharacterId who, DialogueNode line) =>
        line.Texts.Count switch { 0 => "", 1 => line.Texts[0], var n => line.Texts[Rng.Int(NextRoll(world, who), n)] };

    /// <summary>
    /// The cost a line's text shows (<c>FUN_140675320</c>, for a said line and a choice button alike): " [c.N]" once for every DA_TAKE_MONEY effect,
    /// N its own val0 with thousands separators, in effect order. DA_GIVE_MONEY adds nothing.
    /// </summary>
    static string MoneySuffix(DialogueNode line)
    {
        var sb = new StringBuilder();
        foreach (var e in line.Effects)
            if (e.Action == DialogueActions.TakeMoney) sb.Append(" [c.").Append(e.Value.ToString("N0", CultureInfo.InvariantCulture)).Append(']');
        return sb.ToString();
    }

    /// <summary>
    /// The character's name; empty when the id no longer resolves.
    /// </summary>
    string NameOf(World world, CharacterId id) => world.Characters.TryResolveNext(id, out int s) && world.Characters.Cold(s) is { } c ? c.Name : "";

    /// <summary>
    /// Rebuilds the published view of seat 0's open conversation and the character trade window.
    /// </summary>
    internal void RefreshView(World world)
    {
        _characterTrading.RefreshCharacterTrade(world);
        _view = OpenOf(0) is { } c ? ViewOf(world, c) : null;
    }

    /// <summary>
    /// The view of the open conversation in <paramref name="seat"/>'s window, as the window shows it; null with none. Only seat 0's is published.
    /// </summary>
    internal ConversationView? ViewOf(World world, int seat) => OpenOf(seat) is { } c ? ViewOf(world, c) : null;

    /// <summary>
    /// The view of the open conversation <paramref name="c"/>.
    /// </summary>
    ConversationView ViewOf(World world, Conversation c)
    {
        var speaker = world.ShownName(c.Speaker.IsNone ? c.Npc : c.Speaker, ShownPlace.Dialogue);
        return new ConversationView(c.Npc, c.Player, c.Speaker, speaker, world.ShownName(c.Player, ShownPlace.Dialogue), c.Text,
            [.. c.Choices.Select(Shown)], [.. c.Log], PlayerSide(world, c).Money) { PlayerStarted = c.PlayerStarted };
    }

    /// <summary>
    /// The engine's own choice that ends the conversation. The simulation keeps this English marker; only the published view shows it translated.
    /// </summary>
    internal const string LeaveChoice = "[Leave]";

    /// <summary>
    /// A choice as the window shows it: the engine's [Leave] in the player's language; a reply's text is the data's own and stays as it is.
    /// </summary>
    static string Shown((DialogueNode? Reply, string Text, string? Shown) choice) =>
        choice.Shown ?? (choice.Reply is null && choice.Text == LeaveChoice ? Loc.Tr(LeaveChoice) : choice.Text);

    /// <inheritdoc/>
    public ConversationView? PublishConversation() => _view;
    /// <inheritdoc/>
    public ConversationView? PublishConversation(World world, PlayerSeat seat) => seat.Id == 0 ? _view : ViewOf(world, seat.Id);
    /// <inheritdoc/>
    public DialogueRequest? PublishRequest() => _requests.GetValueOrDefault(0);
    /// <inheritdoc/>
    public DialogueRequest? PublishRequest(PlayerSeat seat) => _requests.GetValueOrDefault(seat.Id);
    /// <inheritdoc/>
    public CharacterTradeView? PublishCharacterTrade() => _characterTrading.View;
    /// <inheritdoc/>
    public CharacterTradeView? PublishCharacterTrade(PlayerSeat seat) => _characterTrading.ViewOf(seat.Id);
    /// <inheritdoc/>
    public CameraCut? PublishCut() => _cuts.PublishedFor(0);
    /// <inheritdoc/>
    public CameraCut? PublishCut(PlayerFaction faction) => _cuts.PublishedFor(faction.Ordinal);

    /// <summary>
    /// EV_BOUGHT_ME_FROM_SLAVERY.
    /// </summary>
    internal const int BoughtMeFromSlavery = 51;

    /// <summary>
    /// The end of the animal buying confirm (<c>FUN_1406aac20</c> -> <c>FUN_1406e32f0</c>, <b>Verified</b>): the character editor opens in mode 1 on
    /// the animals that were bought, after the money is taken, and not at all when none was. The buying seat's host acts on the request (it names
    /// them: the editor's animal page, <see cref="Editing.CharacterEditing"/>'s name-only edit).
    /// </summary>
    internal void OpenAnimalEditor(int seat, CharacterId slaver, List<CharacterId> bought)
    {
        if (bought.Count == 0) return;

        _requests[seat] = new DialogueRequest(++_requestId, DialogueRequestKind.AnimalEditor, bought[0], slaver) { Characters = bought };
    }

    /// <summary>
    /// Adds the dialogue state (rolls, line uses, permanent rolls, counters, memories, followers, stalkers, interrupts, bubbles, cooldowns,
    /// approaches, downs, starters, the player's talks and the open conversation) to the world hash; nothing while all are empty.
    /// </summary>
    public void Hash(ref StateHasher hasher)
    {
        if (_lastUse.Count == 0 && _clanLastUse.Count == 0 && _permanent.Count == 0 && _counters.Count == 0 && Memory.IsEmpty
            && _interrupts.Count == 0 && _bubbles.Count == 0 && _delivered.Count == 0
            && _eventCooldown.Count == 0 && _npcApproaches.Count == 0 && _downCount == 0 && _starters.Count == 0
            && _followers.Count == 0 && _stalkers.Count == 0 && _opens.Count == 0 && _talks.Count == 0)
        {
            return;
        }
        hasher.Add(0x44696167);
        hasher.Add(_rolls);
        foreach (var (line, hours) in _lastUse)
        {
            hasher.Add(Rng.StableHash(line));
            hasher.Add(hours);
        }
        if (_clanLastUse.Count > 0)
        {
            hasher.Add(0x434C6173);
            foreach (var ((faction, line), hours) in _clanLastUse)
            {
                hasher.Add(faction);
                hasher.Add(Rng.StableHash(line));
                hasher.Add(hours);
            }
        }
        foreach (var ((who, line), passed) in _permanent)
        {
            hasher.Add(who);
            hasher.Add(Rng.StableHash(line));
            hasher.Add(passed);
        }
        foreach (var ((who, ev), (count, last)) in _counters)
        {
            hasher.Add(who);
            hasher.Add(ev);
            hasher.Add(count);
            hasher.Add(last);
        }
        Memory.Hash(ref hasher);
        _followers.Hash(ref hasher);
        _stalkers.Hash(ref hasher);
        foreach (var (who, line) in _interrupts)
        {
            hasher.Add(who);
            hasher.Add(Rng.StableHash(line));
        }
        foreach (var (who, town) in _delivered)
        {
            hasher.Add(who);
            hasher.Add(town.Site);
            hasher.Add(town.PlayerTown);
            hasher.Add(town.Nest);
        }
        foreach (var b in _bubbles)
        {
            hasher.Add(b.C.Npc);
            hasher.Add(Rng.StableHash(b.Line.StringId));
            hasher.Add(b.DueTick);
            hasher.Add(b.Said);
            if (b.C.EndedContract is { } ended) hasher.Add(Rng.StableHash(ended));   // only until the first line is said
        }
        foreach (var ((npc, ev), until) in _eventCooldown)
        {
            hasher.Add(npc);
            hasher.Add(ev);
            hasher.Add(until);
        }
        _npcApproaches.Hash(ref hasher);
        if (_downCount > 0)
        {
            for (int i = 0; i < _down.Length; i++)
                if (_down[i]) hasher.Add(new CharacterId(i, _downGen[i]));
        }
        _starters.Hash(ref hasher);
        _talks.Hash(ref hasher);

        // Seat 0's open conversation as a single player's game always hashed it; the other seats' follow, each with its seat.
        if (OpenOf(0) is { } first) HashOpen(ref hasher, first);

        foreach (var other in _opens.Values.Where(o => o.Seat != 0))
        {
            hasher.Add(other.Seat);
            HashOpen(ref hasher, other);
        }
    }

    /// <summary>
    /// Adds an open conversation: its NPC and player character, the line on show and the number of choices.
    /// </summary>
    static void HashOpen(ref StateHasher hasher, Conversation c)
    {
        hasher.Add(c.Npc);
        hasher.Add(c.Player);
        hasher.Add(c.Line is { } l ? Rng.StableHash(l.StringId) : 0UL);
        hasher.Add(c.Choices.Count);
    }
}