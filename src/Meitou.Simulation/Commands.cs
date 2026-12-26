using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation.Player;

namespace Meitou.Simulation;

/// <summary>
/// Something the player (or a test) tells the world, applied at the start of simulation tick <see cref="Tick"/>
/// (docs/simulation.md, "Threading": inputs are step 1 of a tick). Commands never touch the world directly, so the same commands
/// at the same ticks give the same world.
/// </summary>
public abstract record SimCommand
{
    /// <summary>
    /// The simulation tick the command applies at; a command for a tick already run applies at the next one.
    /// </summary>
    public required long Tick { get; init; }

    /// <summary>
    /// The seat that gave the command (<see cref="Player.PlayerRoster.Seats"/>): 0 for the host's own and the world's (docs/simulation.md "Players").
    /// The machine that receives a command from another stamps it with the seat of the connection it came over, never from the payload.
    /// </summary>
    [Replication.WireIgnore]
    public int Seat { get; init; }
}

/// <summary>
/// Move order: the characters walk to <see cref="Target"/> (world units; the height is taken from the ground).
/// </summary>
public sealed record MoveOrder(IReadOnlyList<CharacterId> Characters, Vector3 Target) : OrderCommand
{
    /// <summary>
    /// Points of their own for some of the characters (a formation): each listed character walks to its point and draws no scatter; the others
    /// scatter around <see cref="Target"/> as without it. One order keeps them in one speed group. <b>Engine</b>, not in the original.
    /// </summary>
    public IReadOnlyDictionary<CharacterId, Vector3>? Points { get; init; }

    /// <summary>
    /// The yaw (radians, <c>atan2(x, z)</c>) some of the characters turn to when their walk reaches its point (a formation's front); the others
    /// keep the way they walked. Not saved. <b>Engine</b>, not in the original.
    /// </summary>
    public IReadOnlyDictionary<CharacterId, float>? Facings { get; init; }

    /// <summary>
    /// An attack move (Advanced setting Attack move, docs/game/ui-input.md "Attack move"): each character that gets to its point attacks the
    /// conscious character hostile to its player closest to <see cref="Target"/> (<see cref="Combat.AttackMoves"/>). <b>Engine</b>, not in the
    /// original; not saved.
    /// </summary>
    public bool Attack { get; init; }
}

/// <summary>
/// The context menu's Follow (order 31, <c>Task_Follow</c>; docs/game/ui-input.md "Context menu verbs"): the characters (the selection when empty)
/// keep a formation place behind <see cref="Target"/> until another order replaces it or the target is gone
/// (<see cref="CharacterCold.FollowOrder"/>). <b>Engine</b>: the squad follower's slot rule, not saved.
/// </summary>
public sealed record FollowOrder(IReadOnlyList<CharacterId> Characters, CharacterId Target) : OrderCommand
{
    /// <summary>
    /// Bodyguard (order 45) rather than Follow (31): both plan a fight on an attacker of the target while it is threatened within 40 (state 16), a
    /// bodyguard also while it is itself (state 39; <see cref="CharacterCold.Guarding"/>, <see cref="Ai.FollowDefence"/>, docs/game/ai-tasks.md
    /// "Precedence"); the Bodyguard job's follow is the same row. The game's verb always gives the job, so only tools give this order.
    /// </summary>
    public bool Guard { get; init; }
}

/// <summary>
/// A mod's formation for a squad's followers (<see cref="Factions.Squad.ModFormationSlots"/>): each listed member keeps station at its slot instead
/// of the faction formation's, in the slot frame of <see cref="Movement.Formation.Layout"/> (X behind the head, Y across; world units); the head
/// and members not listed keep the faction formation's. Null or empty slots give the squad back the faction formation. Not saved: a mod sends it
/// again after a load. <b>Engine</b>, not in the original.
/// </summary>
public sealed record SquadFormationSlots(int Squad, IReadOnlyDictionary<CharacterId, Vector2>? Slots) : SimCommand;

/// <summary>
/// Sandbox only: fixes a character's speed mode (null: leave) and/or its walking speed in units per second (null: leave; 0: the speed chain's again).
/// The animation sandbox sends it, the game never does.
/// </summary>
public sealed record SandboxMovement(CharacterId Character, byte? Mode, float? Speed) : SimCommand;

/// <summary>
/// Commands waiting for their tick. Any thread may <see cref="Enqueue"/> (the UI runs on the host's thread); the simulation takes
/// the due ones with <see cref="TakeDue"/> in a fixed order: by tick, then in the order they were queued.
/// </summary>
public sealed class CommandQueue
{
    /// <summary>
    /// Guards <see cref="_pending"/> and <see cref="_sequence"/>.
    /// </summary>
    readonly Lock _gate = new();
    /// <summary>
    /// The commands waiting, each with its place in the queue.
    /// </summary>
    readonly List<(SimCommand Command, long Sequence)> _pending = [];
    /// <summary>
    /// The place the next command gets.
    /// </summary>
    long _sequence;

    /// <summary>
    /// The number of commands waiting.
    /// </summary>
    public int Count
    {
        get { lock (_gate) return _pending.Count; }
    }

    /// <summary>
    /// Queues a command for its tick (any thread). A camera view takes the place of the one still waiting for that tick (<see cref="RemoveWaiting"/>),
    /// and a connected player's move drops that player's move before it (<see cref="ReplacingLast"/>).
    /// </summary>
    public void Enqueue(SimCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        lock (_gate)
        {
            if (command is Bodies.CameraViewCommand view) RemoveWaiting(view);
            else if (command is MoveOrder { Seat: > 0, Queued: false } move) command = ReplacingLast(move);

            _pending.Add((command, _sequence++));
        }
    }

    /// <summary>
    /// Removes the camera view that waits for the same tick and seat as <paramref name="view"/>: a tick keeps only the last one
    /// (<see cref="Bodies.BodySystem.Inputs"/>). The host queues one every frame and the paused step takes none, so a pause would pile them up, and that
    /// step looks through the whole queue every frame.
    /// </summary>
    void RemoveWaiting(Bodies.CameraViewCommand view)
    {
        for (int k = _pending.Count - 1; k >= 0; k--)
        {
            var queued = _pending[k].Command;
            if (queued is Bodies.CameraViewCommand && queued.Tick == view.Tick && queued.Seat == view.Seat)
            {
                _pending.RemoveAt(k);
                return;
            }
        }
    }

    /// <summary>
    /// <paramref name="move"/> without the move it makes useless: the last command its seat has waiting leaves the queue when it is a move of the
    /// same characters, which this one would replace in the same tick after the full work of both. So a player clicking a thousand times a second
    /// costs the server one move a tick (engine choice, connected players only: every command of the host's own is kept). The move takes over the
    /// earlier tick, so a stream of clicks never puts it off.
    /// </summary>
    MoveOrder ReplacingLast(MoveOrder move)
    {
        for (int k = _pending.Count - 1; k >= 0; k--)
        {
            var waiting = _pending[k].Command;
            if (waiting.Seat != move.Seat) continue;
            if (waiting is not MoveOrder before || !before.Characters.SequenceEqual(move.Characters)) break;

            _pending.RemoveAt(k);
            return before.Tick < move.Tick ? move with { Tick = before.Tick } : move;
        }

        return move;
    }

    /// <summary>
    /// Removes and returns the commands whose tick is at or before <paramref name="tick"/>, oldest tick first, then queue order.
    /// </summary>
    public IReadOnlyList<SimCommand> TakeDue(long tick, Func<SimCommand, bool>? include = null)
    {
        List<(SimCommand Command, long Sequence)>? due = null;
        lock (_gate)
        {
            if (_pending.Count == 0) return [];
            int kept = 0;
            for (int k = 0; k < _pending.Count; k++)
            {
                var p = _pending[k];
                if (p.Command.Tick <= tick && (include is null || include(p.Command))) (due ??= []).Add(p);
                else _pending[kept++] = p;
            }

            if (due is null) return [];
            _pending.RemoveRange(kept, _pending.Count - kept);
        }

        due.Sort(static (a, b) => a.Command.Tick != b.Command.Tick ? a.Command.Tick.CompareTo(b.Command.Tick) : a.Sequence.CompareTo(b.Sequence));
        var commands = new SimCommand[due.Count];
        for (int k = 0; k < commands.Length; k++) commands[k] = due[k].Command;
        return commands;
    }

    /// <summary>
    /// The last of the <typeparamref name="T"/> commands due at or before <paramref name="tick"/> in <see cref="TakeDue"/>'s order (latest tick, then
    /// latest queued), left in the queue; null when none.
    /// </summary>
    public T? LastDue<T>(long tick) where T : SimCommand
    {
        // The pending list is in queue order, so a later one of the same tick replaces the one before.
        lock (_gate)
        {
            T? last = null;
            foreach (var (command, _) in _pending)
                if (command is T due && due.Tick <= tick && (last is null || due.Tick >= last.Tick)) last = due;
            return last;
        }
    }

    /// <summary>
    /// Whether any queued command matches <paramref name="predicate"/> (left in the queue).
    /// </summary>
    public bool AnyPending(Func<SimCommand, bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        lock (_gate)
        {
            foreach (var (command, _) in _pending)
                if (predicate(command)) return true;

            return false;
        }
    }
}

/// <summary>
/// Restarts the issuing seat in a new clan from the game's own start (<see cref="Player.PlayerRoster.StartId"/>; <paramref name="StartId"/> is
/// not read). The faction at confirmation guards against stale and duplicate requests.
/// </summary>
public sealed record RestartClanCommand(int Faction, string StartId) : SimCommand;

/// <summary>
/// A player joins the session as a new seat, numbered after the last (docs/simulation.md "Players"; <b>Engine</b>). Given by the host (seat 0) for
/// them. In <see cref="PlayerMode.SharedCoop"/> the seat plays the player faction; in <see cref="PlayerMode.FreeClans"/> it founds the clan
/// <paramref name="ClanId"/> (null: a free <c>clan_&lt;n&gt;</c>) named <paramref name="ClanName"/> and starts it from the game start <paramref name="StartId"/> (its record id or
/// name; null: the start the game was begun with, <see cref="Player.PlayerRoster.StartId"/>), as a new game starts the player; a clan already in the game that no seat plays (a loaded one) is seated as it
/// stands, and so is the player faction when <paramref name="ClanId"/> is its record id (the host taking up a loaded save's party).
/// </summary>
public sealed record SeatJoinCommand(string? ClanId = null, string? ClanName = null, string? StartId = null) : SimCommand
{
    /// <summary>
    /// An opaque id of the joining player (<see cref="PlayerSeat.PlayerId"/>: on a server, its verified identity); null: none. A player id the
    /// roster already binds to a faction (<see cref="PlayerRoster.Bindings"/>, kept in a save) is seated on that faction as it stands, in either
    /// mode, without founding or starting anything; the first join of an id binds it to the faction it is seated on.
    /// </summary>
    public string? PlayerId { get; init; }

    /// <summary>
    /// The joining player's name (<see cref="PlayerSeat.PlayerName"/>); null: none. Shown to players only: two players may share a name.
    /// </summary>
    public string? PlayerName { get; init; }
}

/// <summary>
/// The host gives the human faction <paramref name="FactionId"/>, which no present seat plays (<see cref="Player.PlayerSeat.Away"/>), to the player
/// <paramref name="PlayerId"/> (docs/replication.md "Identity", <b>Engine</b>): a player whose key was lost, or who joins by Steam now, gets their
/// faction back (the seat of the lost key, away, stays on it). The player's binding moves to it, and a
/// seat they hold now moves onto it as it stands, its first squad's leader selected; the faction the seat leaves keeps its characters. Other players
/// bound to the faction keep their binding.
/// </summary>
public sealed record SeatFactionCommand(string PlayerId, string FactionId) : SimCommand;

/// <summary>
/// The host makes a connected player the owner of the faction they still play. The member key survives seat renumbering.
/// </summary>
public sealed record RecoverOwnershipCommand(string Member, int Faction) : SimCommand;

/// <summary>
/// A seat asks for the game's clock (docs/replication.md "Replica session"; <b>Engine</b>): <paramref name="Paused"/> holds the game paused for as
/// long as the seat is present, <paramref name="Speed"/> is the speed it runs at (the speed buttons' 1, 2, 5). In <see cref="PlayerMode.SharedCoop"/>
/// the world runs at the slowest speed any present seat asks and pauses while any holds a pause; in <see cref="PlayerMode.FreeClans"/> the seats
/// that asked must agree on the speed (a seat that asked nothing does not count; 1x while none asked) and only an admin's pause counts. Sent by a replica client; a single
/// player's session sets its own clock directly.
/// </summary>
public sealed record SetTimeScale(bool Paused, double Speed) : SimCommand
{
    /// <summary>
    /// The seat takes back what it asked (its speed button pressed again): it asks for nothing, and the others' requests set the clock.
    /// </summary>
    public bool Withdraw { get; init; }

    /// <summary>
    /// An admin forces the clock (Shift+click on a speed button): it follows this request over every other seat's. The server's gate clears it on a
    /// request from a connection that is no admin's (<see cref="Replication.CommandGate"/>).
    /// </summary>
    public bool Forced { get; init; }
}

/// <summary>
/// The host sets how the seats share the world (<see cref="PlayerRoster.Mode"/>; <b>Engine</b>).
/// </summary>
public sealed record PlayerModeCommand(PlayerMode Mode) : SimCommand;

/// <summary>
/// The host turns mutual war on or off (<see cref="PlayerRoster.MutualWar"/>; docs/simulation.md "Mutual war"; <b>Engine</b>).
/// </summary>
public sealed record MutualWarCommand(bool On) : SimCommand;

/// <summary>
/// The host sets the treaty between the human factions <paramref name="A"/> and <paramref name="B"/> (record ids) both ways
/// (<see cref="Meitou.Data.Gameplay.FactionRelations.SetTreaty"/>; <b>Engine</b>).
/// </summary>
public sealed record TreatyCommand(string A, string B, Meitou.Data.Gameplay.FactionTreaty Treaty) : SimCommand;

/// <summary>
/// Tells the world where the player is looking (the camera focus), which zones to keep active and whose town residents to load
/// (docs/game/game-loop.md "Zones": the game activates zones around the player's characters; until there is a player, the camera).
/// </summary>
public sealed record FocusCommand(Vector3 Position) : SimCommand;

/// <summary>
/// Selects the player's own characters. No valid targets retains the selection; otherwise non-additive replaces it and additive (shift) adds to it.
/// <paramref name="Toggle"/> (shift on a single character's click, portrait or number key, <c>FUN_1407f9000</c> / <c>FUN_1407f8f60</c>): a character
/// already selected leaves the selection unless it is the only one; one not selected joins it.
/// </summary>
public sealed record SelectCommand(IReadOnlyList<CharacterId> Characters, bool Additive = false, bool Toggle = false) : SimCommand
{
    /// <summary>
    /// With no characters and not additive: empty the selection (agent-playtest control channel, <c>select --none</c>); the game's own empty selects
    /// change nothing.
    /// </summary>
    public bool Clear { get; init; }
}

/// <summary>
/// Clears order selection and shows another faction's character in the HUD panels. <see cref="CharacterId.None"/> clears inspection only.
/// </summary>
public sealed record InspectCommand(CharacterId Target) : SimCommand;

/// <summary>
/// The player's characters the pinned inventory windows show: the snapshot carries their item grids while they are not selected. Display only.
/// </summary>
public sealed record ShowInventoryCommand(IReadOnlyList<CharacterId> Targets) : SimCommand;

/// <summary>
/// The building the HUD panels show (docs/game/ui-screens.md "Selected building"): the snapshot then carries its doors' state. A null instance clears
/// it. Display only.
/// </summary>
public sealed record InspectBuildingCommand(string? Instance) : SimCommand;

/// <summary>
/// The map was closed: towns lose their recently-discovered mark (<see cref="TownKnowledge.Recent"/>).
/// </summary>
public sealed record SeenDiscoveriesCommand : SimCommand;

/// <summary>
/// Stop: the characters (the selection when the list is empty) drop their orders and stand.
/// </summary>
public sealed record StopCommand(IReadOnlyList<CharacterId> Characters) : SimCommand;

/// <summary>
/// The navmesh changed (a zone became ready, a door moved): characters on the way ask for their path again (those with a go-to in hand).
/// Paths made while a zone was still building came from the open-ground stand-in and may cross buildings.
/// With <see cref="Zones"/>, only those whose path still to walk crosses one of them, and those whose answer is on its way; null: all.
/// </summary>
public sealed record RepathCommand : SimCommand
{
    /// <summary>
    /// The zones whose crossers ask again (null: everyone on the way).
    /// </summary>
    public IReadOnlySet<ZoneCoordinate>? Zones { get; init; }
}