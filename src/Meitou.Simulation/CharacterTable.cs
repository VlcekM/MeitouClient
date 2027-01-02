using System.Numerics;
using Meitou.Data.Characters;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Perception;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Towns;
using Meitou.Simulation.Weather;

namespace Meitou.Simulation;

/// <summary>
/// The state every tick touches for one character, in a dense struct array (docs/simulation.md, "World model"). Plain data, no
/// references, so the table copies it by block and the state hash reads it by value. What the fields mean is up to the systems;
/// the movement system uses position, velocity, yaw, goal, task and flags.
/// </summary>
public struct CharacterHot
{
    /// <summary>
    /// The slot holds a character. A dead slot's other fields are stale.
    /// </summary>
    public bool Alive;

    /// <summary>
    /// Its zone is not loaded: the character is deactivated and takes no part in the update (<c>FUN_1405c9410</c>, docs/game/game-loop.md "Inactive
    /// characters"). Set on <see cref="CharacterTable.Previous"/> once a tick by <see cref="World"/>; derived (not hashed).
    /// </summary>
    public bool Dormant;

    /// <summary>
    /// The slot's generation: raised each time the slot is used again, so an old <see cref="CharacterId"/> never names the new character.
    /// </summary>
    public int Generation;

    /// <summary>
    /// World position: X/Z on the map, Y the height the character stands at.
    /// </summary>
    public Vector3 Position;
    /// <summary>
    /// Velocity in world units per second.
    /// </summary>
    public Vector3 Velocity;

    /// <summary>
    /// Heading in radians, 0 along +Z, turning towards +X (the renderer's convention: yaw of <c>atan2(x, z)</c>).
    /// </summary>
    public float Yaw;

    /// <summary>
    /// Movement mode (walk, run, ...); the meaning is the movement system's.
    /// </summary>
    public byte Mode;
    /// <summary>
    /// The movement flags (<see cref="Movement.MoveFlags"/>).
    /// </summary>
    public ushort Flags;

    /// <summary>
    /// Where the character is going (X/Z).
    /// </summary>
    public Vector2 Goal;

    /// <summary>
    /// Cursor into the character's path (the path itself is cold state).
    /// </summary>
    public int PathCursor;

    /// <summary>
    /// Animation state and its time in seconds.
    /// </summary>
    public ushort Animation;
    /// <summary>
    /// The animation's time in seconds (see <see cref="Animation"/>).
    /// </summary>
    public float AnimationTime;
    /// <summary>
    /// The blood left as a percentage of the blood capacity, 0..100 (set by <see cref="BodySystem"/>).
    /// </summary>
    public float Health;

    /// <summary>
    /// What the character is doing (a <see cref="CharacterTask"/>) and the time in seconds that task keeps (a wait, a repath cooldown).
    /// </summary>
    public byte Task;
    /// <summary>
    /// The time in seconds the task keeps (see <see cref="Task"/>).
    /// </summary>
    public float TaskTime;

    /// <summary>
    /// The speed stat S in world units (decimetres) per second, and the race walk speed (the cap of speed mode 0).
    /// </summary>
    public float MaxSpeed;
    /// <summary>
    /// The race walk speed, the cap of speed mode 0 (see <see cref="MaxSpeed"/>).
    /// </summary>
    public float WalkSpeed;
}

/// <summary>
/// The rest of a character: things few systems touch per tick (identity, squad, path, body, inventory, combat state; the AI blackboard is still to
/// come).
/// </summary>
public sealed class CharacterCold
{
    /// <summary>
    /// The character's name.
    /// </summary>
    public string Name { get; set; } = "";
    /// <summary>
    /// The character's lasting id (<see cref="LastingIds"/>); none until a code mod asks for one, or the server's vendor respawn notes a vanished
    /// vendor by it (<see cref="Population.ShopVendorRespawn"/>). Given only by <see cref="LastingIds"/>, so two characters never share one.
    /// </summary>
    public LastingId LastingId { get; internal set; }
    /// <summary>
    /// The code mods' fields for its records in the vanilla save, by record and key (a null value removes the key); null until one is set
    /// (<see cref="Saving.CharacterSaveFields"/>).
    /// </summary>
    internal Dictionary<(Saving.CharacterSaveRecord Record, string Key), object?>? SaveFields { get; set; }
    /// <summary>
    /// The character's id while it is in the table (set when it enters, none once it leaves): for code that holds the character's state but not its
    /// slot.
    /// </summary>
    internal CharacterId Id { get; set; } = CharacterId.None;

    /// <summary>
    /// The table this record is bound to while in one; null outside it.
    /// </summary>
    CharacterTable? _table;

    /// <summary>
    /// The world observing this character's effects, if any.
    /// </summary>
    internal World? EffectWorld => _table?.Watch?.EffectWorld;

    /// <summary>
    /// The table's columns of the values the sweeps test first while the record is in the table (<see cref="ColdColumns"/>); null outside it.
    /// </summary>
    ColdColumns? _columns;

    /// <summary>
    /// The record's slot in <see cref="_columns"/>.
    /// </summary>
    int _slot;

    /// <summary>
    /// The table took the record into <paramref name="slot"/>: its column values are copied in, and its setters write them from now on.
    /// </summary>
    internal void Bind(CharacterTable table, ColdColumns columns, int slot)
    {
        if (_columns is null && _ai is not null) _ai.PostChanged += Mark;

        _table = table;
        _columns = columns;
        _slot = slot;
        OrderQueue.Bound = this;
        _medical?.BindColumns(columns, slot);
        columns.Write(slot, this);
        if (_slaveMaster >= 0) table.AddSlaveMaster(_slaveMaster, slot);
        if (_speedGroup >= 0) table.AddSpeedGroup(_speedGroup, slot);
        table.NoteVisionRange(_race);
    }

    /// <summary>
    /// The table of <paramref name="columns"/> freed the record's slot: its setters no longer write the columns.
    /// </summary>
    internal void Unbind(CharacterTable table, ColdColumns columns)
    {
        if (!ReferenceEquals(_columns, columns)) return;

        if (_slaveMaster >= 0) table.RemoveSlaveMaster(_slaveMaster, _slot);
        if (_speedGroup >= 0) table.RemoveSpeedGroup(_speedGroup, _slot);
        if (_ai is not null) _ai.PostChanged -= Mark;
        OrderQueue.Bound = null;
        _medical?.UnbindColumns(columns);
        _columns = null;
        _table = null;
    }

    /// <summary>
    /// Writes the record's value of <paramref name="column"/> into its slot's byte, while it is in a table.
    /// </summary>
    void Mark(ColdColumn column) => _columns?.Write(column, _slot, this);

    /// <summary>
    /// Marks <see cref="ColdColumn.StateDirty"/> while bound in a table.
    /// </summary>
    internal void MarkStateDirty() => _columns?.SetByte(ColdColumn.StateDirty, _slot, 1);

    /// <summary>
    /// The character's faction, a position in the world's faction list.
    /// </summary>
    public int Faction
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            if (_columns is { } cols)
            {
                cols.WriteFaction(_slot, value);
                cols.SetByte(ColdColumn.StateDirty, _slot, 1);
            }

            _table?.BumpSquadVersion(players: IsPlayer);
        }
    }

    /// <summary>
    /// What the renderer needs to draw the character; a character without one is simulated but not published in snapshots.
    /// </summary>
    public CharacterAppearance? Appearance
    {
        get;
        set
        {
            bool animalChanged = (field?.Animal is null) != (value?.Animal is null);
            bool had = field is { Lights.Count: > 0 };
            bool has = value is { Lights.Count: > 0 };
            field = value;
            if (had != has) Mark(ColdColumn.CarriedLight);
            if (animalChanged) Mark(ColdColumn.FreeBody);
        }
    }

    /// <summary>
    /// The character's look with <see cref="HiddenSlots"/> omitted (null when no slots are hidden): used as a faction override or the public look.
    /// </summary>
    public CharacterAppearance? OwnAppearance { get; set; }

    /// <summary>
    /// The tick the character appeared at.
    /// </summary>
    public long SpawnedTick { get; set; }

    /// <summary>
    /// The CHARACTER (or ANIMAL_CHARACTER) record it was made from.
    /// </summary>
    public string RecordId { get; set; } = "";

    /// <summary>
    /// The squad it belongs to (-1 for none) and its role in it (the editor's SquadMemberType).
    /// </summary>
    public int SquadId
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            _columns?.WriteSquad(_slot, value);
            _table?.BumpSquadVersion();
        }
    } = -1;
    /// <summary>
    /// Its role in the squad (see <see cref="SquadId"/>).
    /// </summary>
    public int Role { get; set; }

    /// <summary>
    /// Seconds left that a follower blocked on its way straight to its slot takes paths (<see cref="MovementSystem.FollowPathSeconds"/>).
    /// </summary>
    public float FollowPathTime { get; set; }

    /// <summary>
    /// A formation follower's heading (unit X/Z; zero until it starts), eased toward its leader's (<see cref="MovementSystem.HeadingEase"/>). Not
    /// saved; hashed while following.
    /// </summary>
    public Vector2 FollowHeading { get; set; }

    /// <summary>
    /// The speed a follower wants this tick (<see cref="MovementSystem"/>, the original's desired speed). Not saved; hashed while following.
    /// </summary>
    public float FollowSpeed { get; set; }

    /// <summary>
    /// The follower steers straight at its aim (the original's <c>Task_Follow</c> flag +0xac, with its 50 to 100 hysteresis) and where it was at its
    /// last update (+0x94). Not saved; the flag is hashed while following.
    /// </summary>
    public bool FollowDirect { get; set; }
    /// <summary>
    /// Where the follower was at its last update (see <see cref="FollowDirect"/>).
    /// </summary>
    public Vector3 FollowLast { get; set; }

    /// <summary>
    /// A campaign follower's pace near its trail point (task 215, <c>FUN_140349e70</c>; <see cref="PopulationSystem"/>'s campaign look sets it and
    /// clears it): its walk to the point goes no faster than this. Applies only to a <see cref="CharacterTask.GoTo"/> out of combat. Not saved (the
    /// next look sets it again); hashed while set.
    /// </summary>
    public float? PaceCap { get; set; }

    /// <summary>
    /// The code mods' caps on its walking speed, made on first use (<see cref="Movement.SpeedCaps"/>; docs/modding.md "Speed caps").
    /// </summary>
    public Movement.SpeedCaps SpeedCaps => _speedCaps ??= new();

    /// <summary>
    /// The code mods' speed caps when any mod has asked for them, else null (<see cref="SpeedCaps"/>).
    /// </summary>
    internal Movement.SpeedCaps? SpeedCapsOrNull => _speedCaps;

    /// <summary>
    /// The backing store of <see cref="SpeedCaps"/>.
    /// </summary>
    Movement.SpeedCaps? _speedCaps;

    /// <summary>
    /// Whom a <see cref="FollowOrder"/> told it to follow while its task is <see cref="CharacterTask.Follow"/> (None: its squad's leader). Not saved;
    /// hashed only while set.
    /// </summary>
    public CharacterId FollowOrder { get; set; } = CharacterId.None;

    /// <summary>
    /// The <see cref="FollowOrder"/> runs row 45 Bodyguard (order or job; <see cref="Running"/>): its fights also score its target's attackers (the
    /// protectee of the fight's target choice, the AI task's target of goal 45). Hashed with <see cref="FollowOrder"/>.
    /// </summary>
    public bool Guarding => Running is { Row: Data.Gameplay.Ai.TaskType.Bodyguard };

    /// <summary>
    /// A follower of row 31 or 289 left its follow for a fight that is a step of the row (<see cref="Running"/> kept through it,
    /// <see cref="TaskStart.Start"/>): once that fight leaves it idle it follows again, as the original's follow order is still queued; any other
    /// task first drops the row. Hashed only while set.
    /// </summary>
    public bool FollowResume =>
        Running is { Task: CharacterTask.Attack, Row: not Data.Gameplay.Ai.TaskType.Bodyguard } run && Production.PermaJobs.Follows(run.Row);

    /// <summary>
    /// The caged prisoner this character walks to free (Set Free, 110; <see cref="Locks.SetFreeOrder"/>); None: none. Not saved; hashed only while
    /// set.
    /// </summary>
    public CharacterId Freeing
    {
        get;
        set
        {
            bool changed = field.IsNone != value.IsNone;
            field = value;
            if (changed) Mark(ColdColumn.CageWork);
        }
    } = CharacterId.None;

    /// <summary>
    /// The free cage this character walks to get into (Get in, 107; <see cref="Locks.GetInCageOrder"/>); null: none. Not saved; hashed only while
    /// set.
    /// </summary>
    public string? EnteringCage
    {
        get;
        set
        {
            bool changed = (field is null) != (value is null);
            field = value;
            if (changed) Mark(ColdColumn.CageWork);
        }
    }

    /// <summary>
    /// The path being followed (world positions, the next one at <c>CharacterHot.PathCursor</c>); replaced whole in a serial phase.
    /// </summary>
    public Vector3[] Path { get; set; } = [];

    /// <summary>
    /// Where <see cref="Path"/> starts (the walker's spot when it asked): the leg to its first point begins there. Set with the path, not hashed.
    /// </summary>
    public Vector3 PathStart { get; set; }

    /// <summary>
    /// The goal <see cref="Path"/> was built for (set when a path answer is adopted; NaN when an older answer was adopted while a newer goal is in
    /// flight). Not saved, not hashed.
    /// </summary>
    internal Vector2 PathGoal { get; set; }

    /// <summary>
    /// The index into <see cref="Path"/> where its provisional long-range part begins (<see cref="PathResult.Exact"/>; int.MaxValue: none). Reaching
    /// it asks for the path again, at most every <see cref="MovementSystem.ProvisionalRepathSeconds"/> (<see cref="ProvisionalRepathTick"/>). Set
    /// with the path, not hashed.
    /// </summary>
    public int PathExact { get; set; } = int.MaxValue;
    /// <summary>
    /// The tick before which the provisional part is not asked for again (see <see cref="PathExact"/>).
    /// </summary>
    public long ProvisionalRepathTick { get; set; }

    /// <summary>
    /// The path cursor from which the way past the navmesh part is asked for ahead of its end, once (<see cref="MovementSystem.AskAheadFrom"/>;
    /// int.MaxValue: not). Set with the path, not hashed.
    /// </summary>
    internal int PathAskAhead { get; set; } = int.MaxValue;

    /// <summary>
    /// Times the walker was stopped on the provisional part since a long route last gained a navmesh part of more than a stride
    /// (<see cref="MovementSystem.ProvisionalBlockedLimit"/>).
    /// </summary>
    public int ProvisionalBlocked { get; set; }

    /// <summary>
    /// Times the walker was stopped on the navmesh part of its path since it last reached a waypoint or was given an order
    /// (<see cref="MovementSystem.BlockedRepathLimit"/>).
    /// </summary>
    public int BlockedRepaths { get; set; }

    /// <summary>
    /// The tick a move-order walker held blocked past those limits asks for its path again (<see cref="MovementSystem.BlockedRetrySeconds"/>); 0: not
    /// held. Not hashed.
    /// </summary>
    public long BlockedRetryTick { get; set; }

    /// <summary>
    /// Where the walker stood at the first block <see cref="BlockedRepaths"/> counts: the count starts again only once it has left that spot. Not
    /// hashed.
    /// </summary>
    public Vector2 BlockedAt { get; set; }

    /// <summary>
    /// Where a walker near the end of a way that stops short of its goal last got anywhere, and when (<see cref="MovementSystem.RestSeconds"/>). Not
    /// hashed.
    /// </summary>
    internal (Vector2 At, long Tick) NearEnd { get; set; }

    /// <summary>
    /// Position at the start of the NPC's current stretch of walking without advancing a final arrival radius. Not hashed.
    /// </summary>
    internal Vector3 WalkAnchor { get; set; }

    /// <summary>
    /// Simulation ticks spent trying to walk within that radius. Waiting for a path or being held still adds no time. Not hashed.
    /// </summary>
    internal int StalledTicks { get; set; }

    /// <summary>
    /// The goal of the walk the movement system last gave up (no path, or blocked past the limits). Not hashed.
    /// </summary>
    public Vector2 GivenUpGoal { get; set; }

    /// <summary>
    /// The tick a walk sent to <see cref="GivenUpGoal"/> again asks for its path (<see cref="MovementSystem.BlockedRetrySeconds"/>); 0: no walk
    /// given up. Not hashed.
    /// </summary>
    public long GivenUpRetryTick { get; set; }

    /// <summary>
    /// The path request in flight, so an answer to an older one is ignored.
    /// </summary>
    public long PathRequest { get; set; }

    /// <summary>
    /// The request whose path is being followed when it was not the one in flight (an order given again before its path came, holding the right
    /// button); set only with the asynchronous path service, so not hashed.
    /// </summary>
    public long PathApplied { get; set; }

    /// <summary>
    /// A splice asked for (<see cref="MovementSystem"/>, docs/game/pathfinding.md "Long routes"): the path it replaces the start of, up to and with
    /// its point <see cref="SpliceEnd"/>, while the goal is still <see cref="SpliceGoal"/>; null: the next request is for the whole way. Not saved,
    /// not hashed.
    /// </summary>
    public Vector3[]? SplicePath { get; set; }
    /// <summary>
    /// The last point of <see cref="SplicePath"/> the splice replaces.
    /// </summary>
    public int SpliceEnd { get; set; }
    /// <summary>
    /// The point on the leg past <see cref="SpliceEnd"/> the splice goes to; null: it goes to the point <see cref="SpliceEnd"/> itself.
    /// </summary>
    public Vector3? SpliceTo { get; set; }
    /// <summary>
    /// The goal the splice was asked for (see <see cref="SplicePath"/>).
    /// </summary>
    public Vector2 SpliceGoal { get; set; }

    /// <summary>
    /// The splice request in flight (0: none), and the last one sent, so its answer is never taken for a whole path. Not hashed.
    /// </summary>
    public long SpliceRequest { get; set; }
    /// <summary>
    /// The last splice request sent (see <see cref="SpliceRequest"/>).
    /// </summary>
    public long LastSplice { get; set; }

    /// <summary>
    /// Active road waypoints for the current walk (ending at <see cref="RoadGoal"/>), kept across zone-load repaths, hit restarts and provisional
    /// continuations so a committed road trip follows its nodes. Not saved, not hashed.
    /// </summary>
    internal RoadWaypoint[]? RoadRoute { get; set; }

    /// <summary>
    /// Base index in <see cref="RoadRoute"/> that <see cref="RoadStopCursors"/> starts from (or the exact current road waypoint when
    /// <see cref="RoadStopCursors"/> is null after a hit restart or older-answer arrival).
    /// </summary>
    internal int RoadIndex { get; set; }

    /// <summary>
    /// For each resolved prefix entry of <see cref="RoadRoute"/> starting at <see cref="RoadIndex"/>, the <see cref="Path"/> cursor where that
    /// waypoint's exact navmesh leg ends.
    /// </summary>
    internal int[]? RoadStopCursors { get; set; }

    /// <summary>
    /// The goal <see cref="RoadRoute"/> belongs to; any goal change invalidates the road route.
    /// </summary>
    internal Vector2 RoadGoal { get; set; }

    /// <summary>
    /// Navmesh snapshot and door version on which exit-to-goal reachability was last proved for <see cref="RoadRoute"/>.
    /// </summary>
    internal RoadExitProof RoadExitChecked { get; set; }

    /// <summary>
    /// The backing store of <see cref="IsPlayer"/>.
    /// </summary>
    bool _isPlayer;

    /// <summary>
    /// Member who brought this character into the current faction by accepting an invite, independent of squad control.
    /// </summary>
    internal string? JoinedWith { get; set; }

    /// <summary>
    /// Belongs to the player's faction: can be selected and ordered. Also a table column (<see cref="ColdColumn.Player"/>).
    /// </summary>
    public bool IsPlayer
    {
        get => _isPlayer;
        set
        {
            if (_isPlayer == value) return;
            _isPlayer = value;
            Mark(ColdColumn.Player);
            Mark(ColdColumn.OffTurn);
            _table?.BumpSquadVersion(players: true);
        }
    }

    /// <summary>
    /// Out of a server's world while no player who commands its squad is there (<see cref="Population.OfflineDepartures"/>, <b>engine</b>): kept in
    /// the table, suspended every tick (<see cref="OfflineProtection"/>) and left out of what is published. Not saved and not hashed: a load starts
    /// with everyone in the world.
    /// </summary>
    public bool Departed { get; internal set; }

    /// <summary>
    /// The order queue (<see cref="Meitou.Simulation.Player.OrderQueue"/>, <see cref="PlayerOrders"/>): the order in hand first, then the queued ones
    /// (Shift); changed only by the character's own partition or a serial phase.
    /// </summary>
    public OrderQueue OrderQueue { get; } = new();

    /// <summary>
    /// Acts a PATROL goal or has order 22 first in its queue, running or waiting for its first point (a squad that moved out of a bought
    /// building, <see cref="Ai.EngineOrders"/>).
    /// </summary>
    internal bool Patrols => Ai is { PatrolGoal: true } || OrderQueue.PatrolFront;

    /// <summary>
    /// The order step follows a change of front immediately. Patrol membership changes only when the front changes kind.
    /// </summary>
    internal void OrderChanged(bool patrolChanged)
    {
        Mark(ColdColumn.Order);
        if (patrolChanged) Mark(ColdColumn.Patrol);
    }

    /// <summary>
    /// The height a walk's goal was given at (a move order's clicked ground, a site's or fixture's floor, the character walked to), for the goal
    /// <see cref="GoalHeightAt"/>: it picks the floor where floors are stacked. Other goals use the character's own height. Derived from orders and
    /// not hashed.
    /// </summary>
    public float GoalHeight { get; set; } = float.NaN;
    /// <summary>
    /// The goal <see cref="GoalHeight"/> belongs to.
    /// </summary>
    public Vector2 GoalHeightAt { get; set; }

    /// <summary>
    /// How near (units) the walk's last waypoint counts as reached; 0: <see cref="MovementSystem.ArriveRadius"/>. The AI sets it for a walk to a
    /// node, post, seat or gun (<see cref="MovementSystem.SpotArrive"/>), which ends on the spot; <see cref="MovementSystem.GoTo"/> clears it.
    /// Derived from the AI and not hashed.
    /// </summary>
    public float ArriveWithin { get; set; }

    /// <summary>
    /// Animation layers in play (made by <see cref="AnimationSystem"/>; null before the first tick it runs).
    /// </summary>
    public CharacterAnimation? Animation { get; set; }

    /// <summary>
    /// Compact animation intent published when a dedicated server runs the animation proxy (<see cref="ServerScaling.AnimationProxy"/>); null
    /// otherwise. Runtime-only: not hashed, not saved.
    /// </summary>
    public Movement.AnimationIntent? AnimationIntent { get; set; }

    /// <summary>
    /// The backing value of <see cref="DrawnWeapon"/>.
    /// </summary>
    Data.Gameplay.WeaponKinds _drawnWeapon;

    /// <summary>
    /// The kind of weapon drawn in the right hand (None while sheathed): the stance animations are chosen for
    /// (<see cref="Data.Gameplay.HandHold.OfDrawn"/>); a drawn crossbow is plain <c>1 handed</c>, a person's melee weapon of no skill class
    /// <c>1 handed</c> with <see cref="Data.Gameplay.WeaponKinds.MeleeMark"/>. Any write puts away the fists (<see cref="FistsDrawn"/>).
    /// </summary>
    public Data.Gameplay.WeaponKinds DrawnWeapon
    {
        get => _drawnWeapon;
        set
        {
            _drawnWeapon = value;
            FistsDrawn = false;
        }
    }

    /// <summary>
    /// A person's fists are in hand (<see cref="DrawnWeapon"/> stays None, its stance unarmed): row 6 or 264 Equipping weapon, or the kill's start
    /// (<see cref="Kidnap.CaptiveSystem.DrawWeapon"/>), found nothing to draw, so the original equips the character's own FISTS weapon
    /// (docs/game/locks.md "Weapon in hand"), which counts for states 5 and 157.
    /// </summary>
    public bool FistsDrawn { get; set; }

    /// <summary>
    /// The bolts loaded in the crossbow (the combat slot's, mirrored for the renderer's loaded string and bolts; display only: not hashed, not
    /// saved).
    /// </summary>
    public int CrossbowShots { get; set; }

    /// <summary>
    /// The numbers of the HUD's extended lines, refreshed by <see cref="BodySystem"/> every tick (display only: not hashed, not saved).
    /// </summary>
    public ExtendedStats Extended { get; set; }

    /// <summary>
    /// The skill its job used at <see cref="SkillInUseTick"/> (the original's Character <c>+0x198</c> <c>currentSkillUsing</c>,
    /// docs/game/ui-screens.md section 4): what the HUD's "Current Skill" line shows. Set by the job systems with <see cref="UseSkill"/> (display
    /// only: not hashed, not saved).
    /// </summary>
    public Meitou.Data.Gameplay.Bodies.StatsEnumerated SkillInUse { get; private set; }
    /// <summary>
    /// The tick <see cref="SkillInUse"/> was set at.
    /// </summary>
    public long SkillInUseTick { get; private set; } = long.MinValue;

    /// <summary>
    /// Marks <paramref name="stat"/> as the skill its job uses this tick.
    /// </summary>
    public void UseSkill(Meitou.Data.Gameplay.Bodies.StatsEnumerated stat, long tick) => (SkillInUse, SkillInUseTick) = (stat, tick);

    /// <summary>
    /// The race, stats and medical state (null for anything without a race record): see <see cref="BodySystem"/>. While code mods' modifiers
    /// change this character's race numbers or traits, the race as modified (docs/modding.md "Modifiers"); setting it sets the race as loaded.
    /// </summary>
    public Meitou.Data.Gameplay.Bodies.RaceData? Race
    {
        get => _modifiedRace ?? _race;
        set
        {
            _race = value;
            _modifiedRace = null;
            ModifierStamp = -1;
            _table?.NoteVisionRange(value);
        }
    }

    /// <summary>
    /// The race as loaded, before code mods' modifiers (<see cref="Race"/>).
    /// </summary>
    Meitou.Data.Gameplay.Bodies.RaceData? _race;

    /// <summary>
    /// The race as code mods' modifiers change it for this character, or null when none does (<see cref="Bodies.ModifierTable"/>).
    /// </summary>
    Meitou.Data.Gameplay.Bodies.RaceData? _modifiedRace;

    /// <summary>
    /// The race as loaded, before code mods' modifiers.
    /// </summary>
    internal Meitou.Data.Gameplay.Bodies.RaceData? BaseRace => _race;

    /// <summary>
    /// Sets the race as modified (null: none), kept until the race is set again.
    /// </summary>
    internal void SetModifiedRace(Meitou.Data.Gameplay.Bodies.RaceData? race)
    {
        _modifiedRace = race;
        _table?.NoteVisionRange(race);
    }

    /// <summary>
    /// The <see cref="Bodies.ModifierTable"/> revision this character's modifiers were last worked out for (-1 once its race is set), so the
    /// table catches up a new character, a changed race, and one kept off the map while a race's modifiers changed.
    /// </summary>
    internal int ModifierStamp { get; set; } = -1;

    /// <summary>
    /// An animal's ANIMAL_CHARACTER fields (null for people), set with its body. Its age (the original's <c>CharacterAnimal+0x700</c>) is
    /// <see cref="Bodies.CharacterStats.Scale"/>; <see cref="BodySystem"/> grows it (docs/game/animals.md "Ageing").
    /// </summary>
    public Meitou.Data.Gameplay.Bodies.AnimalData? Animal { get; set; }

    /// <summary>
    /// The age an animal's drawn size was last refreshed at (the original's <c>+0x6fc</c>, the step gate of the look refresh only: no gameplay
    /// reader): the size the renderer shows is lerp(this, scale min, scale max). Follows from the age: not hashed.
    /// </summary>
    public float ShownAge { get; set; } = 1;

    /// <summary>
    /// The live age gameplay reads (the original's <c>CharacterAnimal+0x700</c>, vtable slot 0x398): <see cref="Bodies.CharacterStats.Scale"/>, 1
    /// without stats.
    /// </summary>
    public float Age => Stats?.Scale ?? 1;

    /// <summary>
    /// The bolts stuck in the character (docs/game/combat.md "Bolt visuals"): shown on their bones until a first-aid update finds no open wound
    /// left to close. A visual: not hashed, not saved (the original keeps them in its appearance only).
    /// </summary>
    public List<StuckBolt>? StuckBolts { get; set; }
    /// <summary>
    /// The character's stats (<see cref="Stats"/>).
    /// </summary>
    CharacterStats? _stats;

    /// <summary>
    /// The character's stats (null: none). New stats take over the old ones' binding to the code mods' experience filters
    /// (<see cref="CharacterStats.BindExperience"/>), so a character whose stats are replaced in the world (the editor) stays filtered; stats taken
    /// off (null) lose it, so they keep no world alive.
    /// </summary>
    public CharacterStats? Stats
    {
        get => _stats;
        set
        {
            if (ReferenceEquals(_stats, value)) return;

            if (value is null) _stats?.UnbindExperience();
            else value.TakeExperienceBinding(_stats);

            if (EffectWorld is not null)
            {
                // The stats may already have moved to another character.
                if (_stats?.EffectsOrNull is { } old && old.Owner == this) old.Owner = null;
                if (value?.EffectsOrNull is { } next) next.Owner = this;
            }

            _stats = value;
        }
    }
    /// <summary>
    /// Backing store of <see cref="Medical"/>.
    /// </summary>
    MedicalState? _medical;

    /// <summary>
    /// The character's medical state (null: none).
    /// </summary>
    public MedicalState? Medical
    {
        get => _medical;
        set
        {
            if (ReferenceEquals(_medical, value)) return;

            if (_columns is { } cols) _medical?.UnbindColumns(cols);
            _medical = value;
            if (_columns is { } bound)
            {
                if (_medical is not null) _medical.BindColumns(bound, _slot);
                else bound.SetByte(ColdColumn.Posture, _slot, 0);
                bound.SetByte(ColdColumn.HealthDirty, _slot, 1);
                bound.SetByte(ColdColumn.StateDirty, _slot, 1);
            }
        }
    }
    /// <summary>
    /// The health values the code mods' health change observers last saw of the character (<see cref="Bodies.HealthObservers"/>); null until one
    /// is registered and the character's health is first looked at, and again once it leaves the world. Never saved or hashed.
    /// </summary>
    internal Bodies.HealthWatch? HealthWatch { get; set; }
    /// <summary>
    /// The state snapshot last seen by the code mods' character state observers (<see cref="CharacterStateObservers"/>); null until one is
    /// registered and the character is first looked at, and again once it leaves the world. Never saved or hashed.
    /// </summary>
    internal CharacterStateWatch? StateWatch { get; set; }

    /// <summary>
    /// Sandbox only (the animation sandbox of the game host): replaces the movement mode of every order, and the speed the character walks at (0: the
    /// speed chain's). Not hashed; the normal game never sets them.
    /// </summary>
    public byte? ModeOverride { get; set; }
    /// <summary>
    /// The speed the character walks at in the sandbox (0: the speed chain's; see <see cref="ModeOverride"/>).
    /// </summary>
    public float SpeedOverride { get; set; }

    /// <summary>
    /// The path cost factor of water for this character (race <c>water avoidance</c>, halved for the player faction; 0: default), the floor of its
    /// <see cref="WaterCost"/>.
    /// </summary>
    public float WaterFactor { get; set; }

    /// <summary>
    /// How long a unit of path through water takes the character, by depth, in units of path on dry ground: its top speed out of the water over its
    /// top speed in that water state, set by <see cref="BodySystem"/> (unset before its first body step). Its <see cref="WaterCost"/> is no less.
    /// Derived each tick: not hashed, not saved.
    /// </summary>
    public WaterCost WaterTime { get; set; }

    /// <summary>
    /// Its top speed out of the water, also while it is in it (0 before its first body step). Set with <see cref="WaterTime"/>, derived like it.
    /// </summary>
    public float DrySpeed { get; set; }

    /// <summary>
    /// Its faction's FACTION <c>road preference</c> (0: none), with which trips over 1000 take the roads (<see cref="RoadNetwork.Route"/>).
    /// </summary>
    public float RoadPreference { get; set; }

    /// <summary>
    /// The road preference applied to loaded path queries: <see cref="RoadPreference"/> for non-animals and player-owned animals, 0 for NPC animals
    /// (<b>Verified</b>, <c>CharMovement::setDestination</c> <c>0x140661270</c>).
    /// </summary>
    internal float EffectiveRoadPreference => IsPlayer || (Animal is null && !Bodies.CharacterFacts.Animal(this)) ? RoadPreference : 0;

    /// <summary>
    /// The water state 0..3 (<see cref="Meitou.Simulation.Bodies.Speed.WaterState"/>) <see cref="MovementSystem"/> found at the character's position,
    /// and its swim speed (<see cref="Meitou.Simulation.Bodies.Speed.Swim"/>) <see cref="BodySystem"/> keeps up to date. Derived each tick: not
    /// hashed, not saved.
    /// </summary>
    public byte WaterState { get; set; }

    /// <summary>
    /// The ground height under a ragdolled body (the original's Character +0x698, set from the ragdoll's ground probe; 0: none yet). Derived: not
    /// hashed, not saved.
    /// </summary>
    public float StandHeight { get; set; }
    /// <summary>
    /// The swim speed (<see cref="Bodies.Speed.Swim"/>), set by <see cref="BodySystem"/>.
    /// </summary>
    public float SwimSpeed { get; set; }

    /// <summary>
    /// The weather acting on the character (the original's animation holder <c>+0x198</c> / <c>+0x1a0</c>, docs/formats/weather.md "Effects on
    /// characters"): its kind, the region's strength s and the worn protection from it, set by <see cref="WeatherSystem"/> while it is exposed and
    /// not immune; None otherwise. Sight and hearing read them. Derived each tick: not hashed, not saved.
    /// </summary>
    public Meitou.Data.World.WeatherAffecting Weather { get; set; }
    /// <summary>
    /// The region's strength of the weather (see <see cref="Weather"/>).
    /// </summary>
    public float WeatherStrength { get; set; }
    /// <summary>
    /// The worn protection from the weather (see <see cref="Weather"/>).
    /// </summary>
    public float WeatherProtection { get; set; }

    /// <summary>
    /// The status notice a player character's weather update put up this tick (the original's short status string, Character <c>+0x548</c>, cleared
    /// at the start of every weather update and set when the effect hurt it, docs/formats/weather.md "Effects on characters") and the protection it
    /// shows. Derived each tick: not hashed, not saved.
    /// </summary>
    public WeatherNotice WeatherNotice { get; set; }
    /// <summary>
    /// The protection <see cref="WeatherNotice"/> shows.
    /// </summary>
    public float WeatherNoticeProtection { get; set; }

    /// <summary>
    /// Where the last blood decal of its trail was left, and the drip build-up while it bleeds being carried (<see cref="BodySystem"/>,
    /// docs/game/blood-decals.md). Display only: not hashed, not saved.
    /// </summary>
    public Vector3 BloodMark { get; set; }
    /// <summary>
    /// The drip build-up while it bleeds upright or being carried (see <see cref="BloodMark"/>).
    /// </summary>
    public float BloodDrip { get; set; }

    /// <summary>
    /// Burst by a fatal hit in luckyren Mode (<see cref="World.Luckyren"/>): the blow's direction (X/Z); <see cref="BodySystem"/> removes it at the
    /// end of the tick. Not saved.
    /// </summary>
    public Vector2? Burst { get; set; }

    /// <summary>
    /// Meitou: the hit that put it down (<see cref="Ragdolls.RagdollBlow"/>; <see cref="Ragdolls.RagdollSystem"/> takes it and clears it). The
    /// original starts a ragdoll at rest. Not saved.
    /// </summary>
    public Ragdolls.RagdollBlow? Blow
    {
        get;
        set
        {
            field = value;
            Mark(ColdColumn.RagdollInput);
        }
    }

    /// <summary>
    /// Meitou: the moving box that knocked it down (a mod's carrier, docs/modding.md "Carriers"), whatever the ragdoll options: its new ragdoll's
    /// bodies start at the speeds the box gives them (<see cref="Ragdolls.RagdollStrike.Hit"/>), or one without a ragdoll slides off at the speed it
    /// gives the hips. <see cref="Ragdolls.RagdollSystem"/> takes it and clears it. Not hashed, not saved.
    /// </summary>
    public Ragdolls.RagdollStrike? Strike
    {
        get;
        set
        {
            field = value;
            Mark(ColdColumn.RagdollInput);
        }
    }

    /// <summary>
    /// Meitou: a throw given to a downed character (the debug explosion, <c>CombatSystem.Blast</c>): world units/s.
    /// <see cref="Ragdolls.RagdollSystem"/> adds it to the ragdoll's bodies (waking a frozen one) or, without a ragdoll, turns it into
    /// <see cref="Slide"/>, and clears it. Not hashed, not saved.
    /// </summary>
    public Vector3? Launch
    {
        get;
        set
        {
            field = value;
            Mark(ColdColumn.RagdollInput);
        }
    }

    /// <summary>
    /// The flat speed (world units/s) a downed character without a ragdoll is still sliding at after a <see cref="Launch"/>; it drags to a stop. Not
    /// hashed, not saved.
    /// </summary>
    public Vector3 Slide
    {
        get;
        set
        {
            bool changed = (field == Vector3.Zero) != (value == Vector3.Zero);
            field = value;
            if (changed) Mark(ColdColumn.RagdollInput);
        }
    }

    /// <summary>
    /// The last <see cref="Blow"/> it was given, kept for the drawing (a cut-off head is thrown with it, <see cref="CharacterSnapshot.Knockdown"/>).
    /// Not hashed, not saved.
    /// </summary>
    public Vector3 Knockdown { get; set; }

    /// <summary>
    /// What a replica needs to run its ragdoll (<see cref="Ragdolls.RagdollView"/>): the parts it wants ragdolled, set each tick by
    /// <see cref="Ragdolls.RagdollSystem"/> and the last knockdown (<c>CombatSystem.Knockdown</c>); null: none. Published, not hashed, not saved.
    /// </summary>
    public Ragdolls.RagdollView? RagdollView
    {
        get;
        set
        {
            if (ReferenceEquals(field, value)) return;

            field = value;
            Mark(ColdColumn.RagdollInput);
        }
    }

    /// <summary>
    /// A replica's shadow of a character (<see cref="Replication.ReplicaRagdolls"/>): the server's answers the ragdoll system takes in place of this
    /// character's own state (<see cref="Ragdolls.RagdollRemote"/>); null for a character a world simulates. Not hashed, not saved.
    /// </summary>
    public Ragdolls.RagdollRemote? Remote
    {
        get;
        set
        {
            bool changed = (field is null) != (value is null);
            field = value;
            if (changed)
            {
                Mark(ColdColumn.RemoteRagdoll);
                Mark(ColdColumn.RagdollInput);
            }
        }
    }

    /// <summary>
    /// What it carries (null for anything without a race; an animal's grid is its <c>inventory w</c> x <c>inventory h</c>, its luggage on the
    /// backpack slot):<see cref="Meitou.Simulation.Items.FeedSystem"/> eats from it, <see cref="BodySystem"/> weighs it.
    /// </summary>
    public Items.Inventory? Inventory { get; set; }

    /// <summary>
    /// The <see cref="World.ClockTick"/> it died at (-1: alive); the corpse decays 12 game hours later
    /// (<see cref="BodySystem.SlowWorld"/>, which holds the clock back while it is carried or held). Its sign tells dead
    /// from alive; its age is <see cref="DeadTicks"/>, never the tick minus this.
    /// </summary>
    public long DiedTick
    {
        get => _diedTick;
        set
        {
            _diedTick = value;
            Mark(ColdColumn.Died);
        }
    }

    /// <summary>
    /// The value of <see cref="DiedTick"/>.
    /// </summary>
    long _diedTick = -1;

    /// <summary>
    /// The HUD a server last made of it (<see cref="World.HudOf"/>); null before the first. Replaced whole, so the publish's workers may race.
    /// Derived, not hashed or saved.
    /// </summary>
    internal Publishing.KeptHud? KeptHud { get; set; }

    /// <summary>
    /// The ticks it had already lain dead at <see cref="DiedTick"/>: a corpse read from a save's <c>decay</c> (<see cref="Saving.CorpseSave"/>), dead
    /// before this world's tick 0, which <see cref="DiedTick"/> cannot hold as its sign means alive; 0 otherwise. Hashed while set.
    /// </summary>
    public long DiedEarlierTicks { get; set; }

    /// <summary>
    /// How many ticks it has lain dead at the <see cref="World.ClockTick"/> <paramref name="tick"/>, -1 while alive: the one way to
    /// read a corpse's age; never subtract <see cref="DiedTick"/> from a tick directly.
    /// </summary>
    public long DeadTicks(long tick) => DiedTick < 0 ? -1 : tick - DiedTick + DiedEarlierTicks;

    /// <summary>
    /// Holds a corpse's age at <paramref name="tick"/> to at most <paramref name="ticks"/> (a carried or held corpse,
    /// <see cref="BodySystem.SlowWorld"/>); nothing for the living or a younger corpse.
    /// </summary>
    public void KeepDeadAtMost(long tick, long ticks)
    {
        if (DeadTicks(tick) <= ticks) return;

        long at = tick - ticks;
        DiedTick = Math.Max(at, 0);
        DiedEarlierTicks = DiedTick - at;
    }

    /// <summary>
    /// The tick of the body system's last step for it (<see cref="BodySystem"/>, 2x and 5x step in turns); -1 before the first. Derived, not hashed
    /// or saved.
    /// </summary>
    public long BodyStepTick { get; set; } = -1;

    /// <summary>
    /// The medical time the character's update budget turns gave since its last body step (<see cref="Bodies.MedicalTimeBudget"/>, the original's
    /// second add to Character <c>+0xc8</c>); the body step adds it to its own time and clears it. Derived, not hashed or saved.
    /// </summary>
    public float MedicalBudgetSeconds { get; set; }

    /// <summary>
    /// The time gathered since the character's last medical turn (the original's Character <c>+0xc8</c> between turns), which the sneak XP of the
    /// next step pays on top of its own (<see cref="Bodies.BodySystem"/>). Derived, not hashed or saved.
    /// </summary>
    public float SenseSeconds { get; set; }

    /// <summary>
    /// The time the body steps covered since the character's last periodic update (the original's Character <c>+0xcc</c>), which the movement XP
    /// of that update trains over (<see cref="Bodies.BodySystem"/>). Derived, not hashed or saved.
    /// </summary>
    public float PeriodicSeconds { get; set; }

    /// <summary>
    /// Whether a periodic update turn (<see cref="Bodies.MedicalTimeBudget"/>) has come since the last body step; that step trains the movement XP,
    /// and a knockout ends or its character gets up only on one (<see cref="Bodies.MedicalContext.PeriodicTurn"/>). Derived, not hashed or saved.
    /// </summary>
    public bool PeriodicDue { get; set; }

    /// <summary>
    /// The top speed S a recompute would give now (<see cref="Bodies.TopSpeedDelay"/>), from the last body step (null: none yet). Derived, not hashed
    /// or saved.
    /// </summary>
    public float? TopSpeedNow { get; set; }

    /// <summary>
    /// The stats' top speed S (CharStats <c>+0x17c</c>, the information panel's run speed) as last recomputed (<see cref="Bodies.TopSpeedDelay"/>;
    /// null: not yet). Derived, not hashed or saved.
    /// </summary>
    public float? StatsTopSpeed { get; set; }

    /// <summary>
    /// The mover's top speed (CharMovement <c>+0xb4</c>, <see cref="CharacterHot.MaxSpeed"/>), one periodic update behind <see cref="StatsTopSpeed"/>
    /// (<see cref="Bodies.TopSpeedDelay"/>; null: not yet). Derived, not hashed or saved.
    /// </summary>
    public float? MoverTopSpeed { get; set; }

    /// <summary>
    /// The original's <c>CharBody::amIdle</c> (<see cref="BodySystem"/>): standing still out of combat with no task, refreshed only while the
    /// character is not down, so a knock-out keeps the value it had before. Derived, not hashed or saved.
    /// </summary>
    public bool AmIdle { get; set; }

    /// <summary>
    /// A corpse with flies (docs/game/character-stats.md "Corpses": 4 game hours after death while the weather leaves characters alone); it smells of
    /// blood (<see cref="SmellSystem"/>).
    /// </summary>
    public bool HasFlies { get; set; }

    /// <summary>
    /// Where the character came from in a loaded save, with the saved stats and medical state (null for a character the game made itself); see
    /// <c>Meitou.Simulation.Saving</c>.
    /// </summary>
    public Saving.SavedCharacterLink? Save { get; set; }

    /// <summary>
    /// The look was changed in the character editor (<see cref="Editing.EditCharacter"/>): a save writes its CHARACTER_APPEARANCE back.
    /// </summary>
    public bool LookEdited { get; set; }

    /// <summary>
    /// RACE <c>pathfind footprint radius</c> (0: not known, paths use the default human); what the navmesh keeps clear.
    /// </summary>
    public float FootprintRadius { get; set; }

    /// <summary>
    /// The backing store of <see cref="InCombat"/>.
    /// </summary>
    bool _inCombat;

    /// <summary>
    /// The character is in a fight (set by the combat system): the animation stance takes the combat clips. Also a table column
    /// (<see cref="ColdColumn.InCombat"/>).
    /// </summary>
    public bool InCombat
    {
        get => _inCombat;
        set
        {
            _inCombat = value;
            Mark(ColdColumn.InCombat);
        }
    }

    /// <summary>
    /// The world tick when this character last left combat or was directly targeted in a fight (<see cref="long.MinValue"/>: never). Used by
    /// <see cref="Population.OfflineDepartures"/> for the combat logout timer. Not saved, not hashed.
    /// </summary>
    internal long CombatEndedTick = long.MinValue;

    /// <summary>
    /// The status byte <c>+0x114</c> ("ordered", docs/game/economy.md 11.6): set on an attacker by the assault booking of an ordered attack
    /// (<c>FUN_140334070</c>), cleared when its fight ends (<see cref="Combat.CombatSystem"/> <c>EndFight</c>, the stand-in for the attack task's
    /// end, <c>FUN_1405c91c0</c>); a victim with it set is not assaulted again. Also set on every member of a squad running a war assault package
    /// (20, 32) on each package step (<c>FUN_14028a4e0</c>, <c>AiSystem.StepWar</c>), and cleared on them by the first step after that package
    /// stops running. The original also sets it at ordered task starts (not modelled). Not saved; hashed while set.
    /// </summary>
    public bool Ordered { get; set; }

    /// <summary>
    /// The crossbow controller's <c>combatMode</c> (<c>+0x2f0 → +0x36</c>, docs/game/ui-screens.md section 4 "Combat mode"): set by each shooting
    /// tick (the shooting task's update), cleared when the shooting ends (the fight's end, or the switch to melee). Only the HUD reads it; not saved,
    /// not hashed.
    /// </summary>
    public bool RangedCombatMode { get; set; }

    /// <summary>
    /// Character <c>+0x3d8 lastUsedWeaponCategory</c>: the <c>skill category</c> of the weapon in hand, written only by the HUD while it shows the
    /// character in a melee fight (0 at creation; no save key). At 7 the accuracy line takes Turrets. Display state: not saved, not hashed.
    /// </summary>
    public int LastWeaponCategory { get; set; }

    /// <summary>
    /// Last published effective skill array (<see cref="CharacterSnapshot.AllSkills"/>), reused while every effective skill value matches.
    /// </summary>
    internal float[]? CachedAllSkills;

    /// <summary>
    /// Last published read-only wrapper for <see cref="CachedAllSkills"/>.
    /// </summary>
    internal IReadOnlyList<float>? CachedAllSkillsView;

    /// <summary>
    /// Last published stored skill array (<see cref="CharacterSnapshot.StoredSkills"/>), reused while every stored skill value matches.
    /// </summary>
    internal float[]? CachedStoredSkills;

    /// <summary>
    /// Last published read-only wrapper for <see cref="CachedStoredSkills"/>.
    /// </summary>
    internal IReadOnlyList<float>? CachedStoredSkillsView;

    /// <summary>
    /// Last published health-part list (<see cref="CharacterSnapshot.HealthParts"/>) and the exact inputs it was built from.
    /// </summary>
    internal (IReadOnlyList<HealthPartView> View, Data.Gameplay.Bodies.RaceData Anatomy, Dismemberment Dismemberment, bool HasStats,
        bool HasStatsObject, object? Armour, long ShownRevision)? CachedHealthParts;

    /// <summary>
    /// Last published viewer-independent inventory grid view (<see cref="CharacterSnapshot.ItemGrid"/>), reused when every grid summary and item
    /// matches so unchanged inventory grids keep reference identity across sends.
    /// </summary>
    internal InventoryView? CachedInventoryView;

    /// <summary>
    /// The key of the turret the character mans this tick (set by the combat system's serial step, docs/simulation.md "Combat", turrets; null: none).
    /// Derived every tick; not saved, not hashed.
    /// </summary>
    public string? Gunning
    {
        get;
        set
        {
            bool changed = (field is null) != (value is null);
            field = value;
            if (changed) Mark(ColdColumn.Turret);
        }
    }

    /// <summary>
    /// Meitou (docs/modding.md "Shots"): the key of a gun a mod has the character work (null: none; the mod's own name for it, which no
    /// turret of the game has): while it is set and the character mans no turret, <see cref="Gunning"/> is this key, so the character counts
    /// as a gunner wherever that is asked, with no turret of the game behind it. The mod sets and clears it; not saved, not hashed.
    /// </summary>
    public string? ModGun
    {
        get;
        set
        {
            bool changed = (field is null) != (value is null);
            field = value;
            if (changed) Mark(ColdColumn.Turret);
        }
    }

    /// <summary>
    /// The key of the turret the character last manned: the original's turret hand (Character <c>+0x258</c>), written by the operator slot 150
    /// (<c>FUN_140434d20</c>) on every manning update and cleared only once the character's mover runs faster than 6 (the character update
    /// <c>FUN_1405ccd90</c>, <b>Verified</b>), so a gunner whose manning ended keeps it until it walks off. Its sight ray starts in front of it
    /// (<see cref="Perception.SightRay"/>). Not saved (null after a load), not hashed.
    /// </summary>
    public string? TurretHand
    {
        get;
        set
        {
            bool changed = (field is null) != (value is null);
            field = value;
            if (changed) Mark(ColdColumn.Turret);
        }
    }

    /// <summary>
    /// A fighter running at its target out of the combat stance (set by the <see cref="PursuitSystem"/>, docs/game/combat.md "Combat stance").
    /// </summary>
    public bool CombatRunning { get; set; }

    /// <summary>
    /// The slot of the target a fighter in its footwork faces while a path moves it (set by the <see cref="PursuitSystem"/> every tick, -1: none;
    /// docs/animation.md "Side steps"). Derived every tick; not saved, not hashed.
    /// </summary>
    public int FaceSlot { get; set; } = -1;

    /// <summary>
    /// The fight steering of a fighter in its footwork (<see cref="Combat.SteerState"/>; null until its first fight). Not saved; hashed while active
    /// or on a path chase.
    /// </summary>
    public SteerState? Steer { get; set; }

    /// <summary>
    /// The fight steering's speed (the original's steering +0x12c, <c>FUN_1402af1e0</c>): it grows by <see cref="MovementSystem.Acceleration"/> per
    /// second up to the top speed while the character fights and is never reset, so a fighter that has got going keeps its pace through stops, new
    /// paths and the footwork (whose 18 caps the speed used, not this).
    /// </summary>
    public float SteerSpeed { get; set; }

    /// <summary>
    /// The nav agent's own speed along its path, moved toward the wanted one at <see cref="MovementSystem.PathAcceleration(CharacterCold)"/>. A turn slows the step
    /// it takes, not this, so a walker taking a bend does not lose its pace bit by bit; 0 when it stands, lies or is held.
    /// </summary>
    public float AgentSpeed { get; set; }

    /// <summary>
    /// Seconds the fighter's target has been moving away out of a fight (the <see cref="PursuitSystem"/>'s fleeing check).
    /// </summary>
    public float TargetFleeingTime { get; set; }

    /// <summary>
    /// Its last path request came back with no way there (set by the <see cref="MovementSystem"/>, taken by the <see cref="PursuitSystem"/>).
    /// </summary>
    public bool PathFailed { get; set; }

    /// <summary>
    /// How its last walk (<see cref="CharacterTask.GoTo"/>) ended, set by the <see cref="MovementSystem"/>: <see cref="WalkEnd.Finished"/> when it
    /// followed its path to the last point, <see cref="WalkEnd.Failed"/> when it gave the path up (no way there, blocked, a locked door),
    /// <see cref="WalkEnd.None"/> while walking or when another system stopped it. What the AI's arrival reads (<c>isAtLocation</c>,
    /// docs/game/ai-tasks.md "Planner"). Not saved or hashed.
    /// </summary>
    public WalkEnd WalkEnd { get; set; }

    /// <summary>
    /// The locked door it last said "It's locked." at, and where it stood: a walk that keeps being asked through the same door from the same
    /// place (a job or goal repathing) says it once, not at every stop. Not saved or hashed.
    /// </summary>
    public (Locks.Fixture Door, Vector3 Where)? SaidLocked { get; set; }

    /// <summary>
    /// The target's place (height included) when the <see cref="PursuitSystem"/> last asked a path to <see cref="CharacterHot.Goal"/>: the path's end
    /// is measured against it, as the target may have moved since. Not saved.
    /// </summary>
    public Vector3 PursuitGoal { get; set; }

    /// <summary>
    /// The AI's ignore map (<c>AITaskSytem.pathFailures</c> +0x218, filled by <c>notifyPathImpossible</c> <c>FUN_140796ed0</c> with 20 s, read by
    /// <c>isPathImpossible</c> <c>FUN_1405b0290</c>): targets (a character, a site id, an <c>item:</c> id) it found no path to and the tick until
    /// which every finder leaves them out. Insertion order is kept (the lapse check reads it in order). Not saved.
    /// </summary>
    public List<(IgnoreKey Key, long Until)>? Ignored { get; set; }

    /// <summary>
    /// Ignores <paramref name="key"/> until the tick <paramref name="until"/> (a site id, <c>item:</c> id or machine's site id).
    /// </summary>
    public void NoteUnreachable(string key, long until) => Ignore(new IgnoreKey(key, default), until);

    /// <summary>
    /// Whether <paramref name="key"/> is still ignored at <paramref name="tick"/>.
    /// </summary>
    public bool IsUnreachable(string key, long tick) => IsIgnored(new IgnoreKey(key, default), tick);

    /// <summary>
    /// Ignores <paramref name="key"/> until <paramref name="until"/>, replacing an earlier entry for it.
    /// </summary>
    public void Ignore(IgnoreKey key, long until)
    {
        var list = Ignored ??= [];
        int at = list.FindIndex(e => e.Key == key);
        if (at >= 0) list[at] = (key, until); else list.Add((key, until));
    }

    /// <summary>
    /// Whether <paramref name="key"/> is ignored at <paramref name="tick"/>.
    /// </summary>
    public bool IsIgnored(IgnoreKey key, long tick)
    {
        if (Ignored is not { Count: > 0 } list) return false;
        foreach (var (k, until) in list) if (k == key && until > tick) return true;
        return false;
    }

    /// <summary>
    /// The number that turns its portrait camera (docs/game/ui-screens.md "Portrait cells"): the save's <c>portrait_serial</c>, else its handle's
    /// serial; a character the game makes gets random × 4e9 at <see cref="CharacterTable.Spawn"/>, as the original rolls one per character.
    /// </summary>
    public uint? PortraitSerial { get; set; }

    /// <summary>
    /// The build whose bone shape the character wears: made once, refreshed only while the character is of the player's faction
    /// (<c>FUN_140531820</c>, <c>FUN_1405338f0</c>). Not saved: made again at load, as the original.
    /// </summary>
    public BodyBuild? ShapedBuild { get; set; }

    /// <summary>
    /// The backing store of <see cref="Fleeing"/>.
    /// </summary>
    bool _fleeing;

    /// <summary>
    /// The character is running away (set and cleared by the <see cref="FleeSystem"/>, serial phases only): it neither looks for fights nor answers
    /// attacks. Also a table column (<see cref="ColdColumn.Fleeing"/>).
    /// </summary>
    public bool Fleeing
    {
        get => _fleeing;
        set
        {
            _fleeing = value;
            Mark(ColdColumn.Fleeing);
        }
    }

    /// <summary>
    /// The flight is one the AI asked for (32 through row 35, <see cref="Ai.SelfPreservation"/>, or a goal 35), not a broken squad's: for a mind of
    /// its own its goal's task, which ends with the goal; for one whose mind was dropped since it ends, from the threats, when no threat attacks
    /// the character within reach. Meaningful while <see cref="Fleeing"/>; set and cleared with it by the <see cref="FleeSystem"/>.
    /// </summary>
    public bool FleesAlone { get; set; }

    /// <summary>
    /// How exposed a sneaking character was at <see cref="StealthExposureTick"/> (set by the <see cref="AggroSystem"/> in its serial commit): what
    /// its stealth XP rate reads (<see cref="Bodies.XpService.Sneaking"/>).
    /// </summary>
    public StealthExposure StealthExposure { get; set; }
    /// <summary>
    /// The tick <see cref="StealthExposure"/> was set at.
    /// </summary>
    public long StealthExposureTick { get; set; } = long.MinValue;

    /// <summary>
    /// The factor on the stealth XP of a hearing check (CharStats <c>+0x174</c>, <c>FUN_1408c7330</c>): 1, x0.7 after each check, back to 1 by the
    /// sneak XP step (<see cref="BodySystem"/>). Set by <see cref="AggroSystem"/>'s serial commit, which also adds the checks' XP to
    /// <see cref="HearingXp"/>; <see cref="BodySystem"/> pays that into Stealth. Hashed once it leaves its start, not saved (the original keeps it in
    /// the stats object and no loader writes it: <b>Observed</b>).
    /// </summary>
    public float StealthFactor { get; set; } = 1;
    /// <summary>
    /// The hearing checks' XP, paid into Stealth by <see cref="BodySystem"/> (see <see cref="StealthFactor"/>).
    /// </summary>
    public float HearingXp { get; set; }

    /// <summary>
    /// The hostile NPCs noticing or detecting this sneaker lately (<see cref="AggroSystem"/>, serial commit; display only: not hashed, not saved).
    /// </summary>
    public List<StealthWatcher>? Watchers { get; set; }

    /// <summary>
    /// Weapon and worn armour (track F, docs/simulation.md "Combat").
    /// </summary>
    public Fighter? Fighter
    {
        get;
        set
        {
            bool changed = field?.IsAnimal != value?.IsAnimal;
            field = value;
            if (changed) Mark(ColdColumn.FreeBody);
        }
    }

    /// <summary>
    /// The patient of the <see cref="CharacterTask.Treat"/> task (itself for self-treatment); meaningful only while the task is set
    /// (<see cref="FirstAid.FirstAidSystem"/>).
    /// </summary>
    public CharacterId TreatTarget { get; set; } = CharacterId.None;

    /// <summary>
    /// The treatment splints instead of bandaging (the original's <c>SPLINT_ORDER</c>, task "Splinting").
    /// </summary>
    public bool TreatSplint { get; set; }

    /// <summary>
    /// The kit a first aid treatment is using (the first aid task's stored kit, +0x80, <c>FUN_14033c7e0</c>): kept while it is of the wanted function
    /// with charges left and still held, else searched again. Runtime only (not saved, not hashed): derived, as the next treatment tick finds the
    /// same kit again by the fewest-charges rule.
    /// </summary>
    public (Items.ItemInstance Item, Items.Inventory Owner)? TreatKit { get; set; }

    /// <summary>
    /// The treating medic kneels at its patient (the <c>medic</c> clip): in reach of a patient keeping still, or treating itself
    /// (<see cref="FirstAid.FirstAidSystem"/>'s serial step, every tick of the treatment). Runtime only (not saved, not hashed): drawing only.
    /// </summary>
    public bool TreatKneels { get; set; }

    /// <summary>
    /// The medic job (58 <c>JOB_MEDIC</c>) is in <see cref="Jobs"/>: an idle character with a kit treats hurt squad mates by itself. NPCs with a kit
    /// do so without it (an engine rule until the AI).
    /// </summary>
    public bool MedicJob => Jobs.Exists(j => j.Type == Data.Gameplay.Ai.TaskType.JobMedic);

    /// <summary>
    /// The character this one carries on its left shoulder (none: not carrying); the original's <c>isCarrying</c> with the partner handle. Set and
    /// cleared by <see cref="Carrying.CarrySystem"/> in serial phases only, together with <see cref="CarriedBy"/> of the other.
    /// </summary>
    public CharacterId Carrying
    {
        get => _carrying;
        set
        {
            if (_carrying == value) return;
            bool changed = _carrying.IsNone != value.IsNone;
            _carrying = value;
            if (changed) Mark(ColdColumn.Carrying);
            MarkStateDirty();
        }
    }

    /// <summary>
    /// The backing store of <see cref="Carrying"/>.
    /// </summary>
    CharacterId _carrying = CharacterId.None;

    /// <summary>
    /// The backing store of <see cref="CarriedBy"/>.
    /// </summary>
    CharacterId _carriedBy = CharacterId.None;

    /// <summary>
    /// The character carrying this one (none: not carried); the original's <c>isBeingCarried</c> with the partner handle. Whether it is set is a
    /// table column (<see cref="ColdColumn.Carried"/>).
    /// </summary>
    public CharacterId CarriedBy
    {
        get => _carriedBy;
        set
        {
            _carriedBy = value;
            Mark(ColdColumn.Carried);
            Mark(ColdColumn.FreeBody);
        }
    }

    /// <summary>
    /// The mod's hold on the character (null: none; Meitou's, docs/modding.md "Carriers"): the mod keeps it where it belongs, and its own
    /// movement stops, as on a carrier's shoulder or in a bed.
    /// </summary>
    public Carriers.CharacterHold? ModHold { get; set; }

    /// <summary>
    /// The clip a mod has the character play (null: none; Meitou's, docs/modding.md "Carriers"), while its tick is current. Not hashed: it follows
    /// from the mod's state.
    /// </summary>
    public Carriers.ModClip? ModClip { get; set; }

    /// <summary>
    /// The layers of look bulges on this character (<see cref="ModLookBulges"/>); null while it has none.
    /// </summary>
    CharacterBulges? _bulges;

    /// <summary>
    /// What each mod's layer of hidden body regions hides on this character, by layer (<see cref="ModBodyHide"/>); null while none does.
    /// </summary>
    BodyRegions[]? _hiddenRegions;

    /// <summary>
    /// What each mod's layer of hidden body regions shows on this character whatever hides it, by layer (<see cref="ModBodyHide.Show"/>); null
    /// while none does.
    /// </summary>
    BodyRegions[]? _shownRegions;

    /// <summary>
    /// What layer <paramref name="layer"/> hides; none when unset.
    /// </summary>
    internal BodyRegions HiddenRegionsOf(int layer) => RegionsOf(_hiddenRegions, layer);

    /// <summary>
    /// What layer <paramref name="layer"/> shows; none when unset.
    /// </summary>
    internal BodyRegions ShownRegionsOf(int layer) => RegionsOf(_shownRegions, layer);

    /// <summary>
    /// Sets what layer <paramref name="layer"/> hides (<see cref="ModBodyHide.Set"/>), keeping the array only while some layer hides something.
    /// </summary>
    internal void SetHiddenRegions(int layer, BodyRegions regions) => SetRegions(ref _hiddenRegions, layer, regions);

    /// <summary>
    /// Sets what layer <paramref name="layer"/> shows (<see cref="ModBodyHide.Show"/>), keeping the array only while some layer shows something.
    /// </summary>
    internal void SetShownRegions(int layer, BodyRegions regions) => SetRegions(ref _shownRegions, layer, regions);

    /// <summary>
    /// What every mod's layer hides on this character together (docs/modding.md "Hidden body regions"), leaving out the layers of mods that have
    /// faulted. None without a layer.
    /// </summary>
    public BodyRegions DrawnHiddenRegions() => DrawnHiddenRegions(null);

    /// <summary>
    /// <see cref="DrawnHiddenRegions()"/> leaving out the layers of mods that have faulted in <paramref name="faults"/> (the world's).
    /// </summary>
    internal BodyRegions DrawnHiddenRegions(ModSystemFaults? faults) => Together(_hiddenRegions, faults);

    /// <summary>
    /// What every mod's layer shows on this character together, whatever the look, the worn items or another layer hide (docs/modding.md "Hidden
    /// body regions"), leaving out the layers of mods that have faulted. None without a layer.
    /// </summary>
    public BodyRegions DrawnShownRegions() => DrawnShownRegions(null);

    /// <summary>
    /// <see cref="DrawnShownRegions()"/> leaving out the layers of mods that have faulted in <paramref name="faults"/> (the world's).
    /// </summary>
    internal BodyRegions DrawnShownRegions(ModSystemFaults? faults) => Together(_shownRegions, faults);

    /// <summary>
    /// Layer <paramref name="layer"/> of <paramref name="layers"/>; none when unset.
    /// </summary>
    static BodyRegions RegionsOf(BodyRegions[]? layers, int layer) =>
        layers is not null && (uint)layer < (uint)layers.Length ? layers[layer] : BodyRegions.None;

    /// <summary>
    /// Sets layer <paramref name="layer"/> of <paramref name="layers"/>, keeping the array only while some layer has a region.
    /// </summary>
    static void SetRegions(ref BodyRegions[]? layers, int layer, BodyRegions regions)
    {
        if (regions == BodyRegions.None && layers is null) return;
        if (layers is null || layers.Length <= layer) Array.Resize(ref layers, layer + 1);

        layers[layer] = regions;
        if (Array.TrueForAll(layers, r => r == BodyRegions.None)) layers = null;
    }

    /// <summary>
    /// The OR of <paramref name="layers"/>, leaving out the layers of mods that have faulted in <paramref name="faults"/> (no owner is looked up
    /// while none has).
    /// </summary>
    static BodyRegions Together(BodyRegions[]? layers, ModSystemFaults? faults)
    {
        if (layers is null) return BodyRegions.None;
        if (faults is { Count: 0 }) faults = null;

        var regions = BodyRegions.None;
        for (int layer = 0; layer < layers.Length; layer++)
        {
            if (layers[layer] == BodyRegions.None) continue;
            if (faults is not null && faults.HasFaulted(ModBodyHide.ModAt(layer))) continue;

            regions |= layers[layer];
        }

        return regions;
    }

    /// <summary>
    /// The bulges of layer <paramref name="layer"/>; empty for none.
    /// </summary>
    internal IReadOnlyList<LookBulge> BulgesOf(int layer) => _bulges?.Get(layer) ?? [];

    /// <summary>
    /// Replaces layer <paramref name="layer"/>'s bulges (null or empty: removes it), keeping the bulge state only while a layer has some.
    /// </summary>
    internal void SetBulges(int layer, IReadOnlyList<LookBulge>? bulges)
    {
        if (bulges is not { Count: > 0 })
        {
            if (_bulges is not null && _bulges.Remove(layer)) _bulges = null;
            return;
        }

        (_bulges ??= new()).Set(layer, bulges);
    }

    /// <summary>
    /// Layer <paramref name="layer"/>'s strength; 1 when none is set.
    /// </summary>
    internal float BulgeStrengthOf(int layer) => _bulges?.StrengthOf(layer) ?? 1;

    /// <summary>
    /// Sets layer <paramref name="layer"/>'s strength (<see cref="ModLookBulges.SetStrength"/>).
    /// </summary>
    internal void SetBulgeStrength(int layer, float strength) => (_bulges ??= new()).SetStrength(layer, strength);

    /// <summary>
    /// Which layers of look bulges are on this character, in drawing order, with their mod, bulge count, strength and whether they are drawn
    /// (docs/modding.md "Look bulges"); read only, empty for none. Every layer counts as drawn outside a world's publish.
    /// </summary>
    public IReadOnlyList<LookBulgeLayer> LookBulgeLayers => _bulges?.Layers(null) ?? [];

    /// <summary>
    /// The snapshot's look with every layer's bulges, reused until the appearance or a layer changes.
    /// </summary>
    public CharacterAppearance? DrawnAppearance() => DrawnAppearance(null);

    /// <summary>
    /// <see cref="DrawnAppearance()"/> leaving out the layers of mods that have faulted in <paramref name="faults"/> (the world's).
    /// </summary>
    internal CharacterAppearance? DrawnAppearance(ModSystemFaults? faults) =>
        Appearance is { } look && _bulges is not null ? _bulges.Draw(look, faults) : Appearance;

    /// <summary>
    /// <see cref="OwnAppearance"/> (falling back to <see cref="Appearance"/>) with every layer's bulges, leaving out mods that have faulted in
    /// <paramref name="faults"/>.
    /// </summary>
    internal CharacterAppearance? DrawnOwnAppearance(ModSystemFaults? faults)
    {
        var look = OwnAppearance ?? Appearance;
        return look is not null && _bulges is not null ? _bulges.Draw(look, faults, own: OwnAppearance is not null) : look;
    }

    /// <summary>
    /// The turret a mod has the character man from where it is (null: none; Meitou's, docs/modding.md "Carriers").
    /// </summary>
    public Carriers.CarriedTurret? CarriedTurret
    {
        get;
        set
        {
            bool changed = (field is null) != (value is null);
            field = value;
            if (changed) Mark(ColdColumn.Turret);
        }
    }

    /// <summary>
    /// The mods' own state of this character by its type (null: none kept): <see cref="Mod{T}"/>.
    /// </summary>
    Dictionary<Type, object>? _modState;

    /// <summary>
    /// A mod's own state of this character (Meitou's, docs/modding.md "Carriers"): the <typeparamref name="T"/> last set, or null. It lives and
    /// dies with the character; the mod hashes and saves it. Serial phases.
    /// </summary>
    public T? Mod<T>() where T : class => _modState is not null && _modState.TryGetValue(typeof(T), out object? state) ? (T)state : null;

    /// <summary>
    /// Sets a mod's own state of this character (<see cref="Mod{T}"/>); null drops it.
    /// </summary>
    public void SetMod<T>(T? state) where T : class
    {
        if (state is null) _modState?.Remove(typeof(T));
        else (_modState ??= [])[typeof(T)] = state;
    }

    /// <summary>
    /// Where on a carrier's closed floor the character stands (null: on none; Meitou's, docs/modding.md "Carriers"): the carrier's mod carries it
    /// and walks it there, and its own movement only shows the walk.
    /// </summary>
    public Carriers.CarrierPlace? Aboard { get; set; }

    /// <summary>
    /// The partner of a carry this character was in when its squad left the world (null: none): the original writes the link into the unloading
    /// platoon's record before its members are destroyed, and the destroy lets the partner go (docs/formats/save.md "Carry links"). Linked again once
    /// both are in the world (<see cref="Carrying.CarrySystem"/>); saved as the <c>carrying</c> link. Runtime only otherwise; not hashed.
    /// </summary>
    public CharacterCold? CarryRelink { get; set; }

    /// <summary>
    /// Whether this character was the carrier of <see cref="CarryRelink"/> (else the carried one).
    /// </summary>
    public bool CarryRelinkIsCarrier { get; set; }

    /// <summary>
    /// While carried: awake on the shoulder (lifted awake by a friendly carrier, or come round there); it rides until put down.
    /// </summary>
    public bool CarriedAwake { get; set; }

    /// <summary>
    /// While carried: lifted following an accepted pick-up offer from another human faction (<see cref="Carrying.CarryOffers"/>): put-down does not
    /// knock the character out, and the carried player may release itself at any time (<see cref="Factions.ReleaseCarriedCommand"/>).
    /// </summary>
    public bool CarriedByConsent { get; set; }

    /// <summary>
    /// While carried: where the body hangs on its carrier's shoulder, from the carrier's pose (<see cref="Ragdolls.RagdollSystem"/>, each tick); null
    /// without the carrier's skeleton.
    /// </summary>
    public Carrying.CarryAttach? CarryAttach { get; set; }

    /// <summary>
    /// The bone of another character this one is drawn on (null: none), for code mods (docs/modding.md "Bone anchors"): published as it is, not
    /// saved, not hashed and read by no system. A carried body is drawn on its carrier's shoulder whatever this says.
    /// </summary>
    public DrawAnchor? DrawAnchor { get; set; }

    /// <summary>
    /// The floating progress bar a code mod shows over this character (docs/modding.md "Task bars"; null: none): published as the snapshot's
    /// <see cref="CharacterSnapshot.Bar"/> ahead of the game's own bars, for any character; not saved, not hashed and read by no system.
    /// </summary>
    public TaskBar? ModTaskBar { get; set; }

    /// <summary>
    /// The rigid meshes code mods hang on this character's bones (docs/modding.md "Bone meshes"), in the order first set: replaced as a whole on each
    /// change, so the snapshot publishes it as it is. Not saved, not hashed and read by no system.
    /// </summary>
    public IReadOnlyList<BoneMesh> BoneMeshes { get; private set; } = [];

    /// <summary>
    /// Hangs <paramref name="mesh"/> on its bone, in place of the one with the same <see cref="BoneMesh.Key"/> (ordinal).
    /// </summary>
    public void SetBoneMesh(BoneMesh mesh)
    {
        var list = BoneMeshes.ToList();
        int at = list.FindIndex(m => m.Key == mesh.Key);
        if (at >= 0) list[at] = mesh; else list.Add(mesh);
        BoneMeshes = [.. list];
    }

    /// <summary>
    /// Takes off the bone mesh keyed <paramref name="key"/> (ordinal); nothing without one.
    /// </summary>
    public void RemoveBoneMesh(string key)
    {
        if (BoneMeshes.All(m => m.Key != key)) return;
        BoneMeshes = [.. BoneMeshes.Where(m => m.Key != key)];
    }

    /// <summary>
    /// The code mods' medical-panel readings by <see cref="Bodies.ModMeter.Index"/> (null: none), set through <see cref="Bodies.ModMeter.Set"/>
    /// (docs/modding.md "Medical meters"): published for a selected or inspected character, not saved, not hashed and read by no system.
    /// </summary>
    public Bodies.MeterReading?[]? Meters { get; internal set; }

    /// <summary>
    /// Whom the <see cref="CharacterTask.PickUp"/>, <see cref="CharacterTask.Loot"/> or <see cref="CharacterTask.StealthKo"/> task is for; meaningful
    /// only while one of those tasks is set. Whether it is set is a table column (<see cref="ColdColumn.CarryTarget"/>).
    /// </summary>
    public CharacterId CarryTarget
    {
        get => _carryTarget;
        set
        {
            _carryTarget = value;
            Mark(ColdColumn.CarryTarget);
        }
    }

    /// <summary>
    /// The backing store of <see cref="CarryTarget"/>.
    /// </summary>
    CharacterId _carryTarget = CharacterId.None;

    /// <summary>
    /// Seconds into the <c>shoulder lift left</c> clip of a pick-up or put-down, or the <c>knockout</c> swing of a stealth KO, in progress (-1: not
    /// yet; the animation system plays the clip at this time).
    /// </summary>
    public float LiftTime { get; set; } = -1;

    /// <summary>
    /// The stealth KO target heard the attacker on its last step before the swing (the sense entry's heard flag,
    /// <see cref="CharacterTask.StealthKo"/>).
    /// </summary>
    public bool KnockoutHeard { get; set; }

    /// <summary>
    /// Unused; retained for 0.51.0 public API compatibility.
    /// </summary>
    public int KnockoutExtra { get; set; }

    /// <summary>
    /// Unused; retained for 0.51.0 public API compatibility.
    /// </summary>
    public bool KnockoutMissed { get; set; }

    /// <summary>
    /// The <see cref="CharacterTask.PickUp"/> is a kidnap (<see cref="Carrying.PickUpOrder.Kidnap"/>): the lift rolls
    /// <see cref="Carrying.CarrySystem.KidnapChance"/> first.
    /// </summary>
    public bool Kidnapping { get; set; }

    /// <summary>
    /// The <see cref="CharacterTask.PickUp"/> may snatch a body from another carrier (the original's Task_LiftSomething <c>+0x79</c>, set for task
    /// types 213, 225 and 240): the player's pick-up order. Runtime only; hashed with the task.
    /// </summary>
    public bool Snatching { get; set; }

    /// <summary>
    /// The <see cref="CharacterTask.PickUp"/> is an admin's lift of another player's character (<see cref="Carrying.PickUpOrder.Admin"/>): lifts in
    /// any state, including out of a locked cage or while standing, hostile or carrying someone. Runtime only; hashed while set.
    /// </summary>
    public bool AdminLift { get; set; }

    /// <summary>
    /// The <see cref="CharacterTask.PickUp"/> follows an accepted pick-up offer for another player's character
    /// (<see cref="Carrying.AcceptPickUpOfferCommand"/>): lifts awake without snatching and marks <see cref="CarriedByConsent"/>. Runtime only;
    /// hashed while set.
    /// </summary>
    public bool ConsentedLift { get; set; }

    /// <summary>
    /// The <see cref="CharacterTask.Loot"/> is the foraging job's (Task_Loot_ResourcesWeHaveStorageFor, row 241): it takes only what the faction's
    /// storages accept, after a wait. Runtime only; hashed with the task.
    /// </summary>
    public bool Foraging { get; set; }

    /// <summary>
    /// The animation class's crouched byte (AnimationClass +0x21c, written with prone by <c>FUN_14051dda0</c>; both set clears crouched): set by
    /// Task_Crouch (27) once its <c>squat T</c> clip has passed a progress threshold (<c>FUN_140346440</c>), cleared by Task_UnCrouch (28) and the
    /// end of many tasks. The base data has no crouch task; nothing sets it yet (the task trigger is missing). Hashed only while set.
    /// </summary>
    public bool Crouched { get; set; }

    /// <summary>
    /// The NPC <see cref="CharacterTask.Loot"/>'s start flags (<see cref="Carrying.LootStart"/>), fixed when the task starts (<see cref="LiftTime"/>
    /// below 0); cleared with the task. Runtime only; hashed with the task.
    /// </summary>
    public Carrying.LootStart LootFlags { get; set; }

    /// <summary>
    /// The seat (<see cref="Player.PlayerSeat.Id"/>) whose window a loot with <see cref="Carrying.LootStart.OpensWindow"/> opens; means nothing
    /// without the flag. Runtime only; hashed with the flag.
    /// </summary>
    internal int LootSeat { get; set; }

    /// <summary>
    /// The character, told to open an inventory window (loot or container), was in combat or had an ally near it in combat when told
    /// (<see cref="Player.InventoryPause"/>): its pause while the window is open ignores combat. Serial phases; not saved; hashed while set.
    /// </summary>
    public bool PauseIgnoresCombat { get; set; }

    /// <summary>
    /// The tick until which the character's jobs wait after the inventory window it held closed (<see cref="Player.InventoryPause"/>); 0: none.
    /// Serial phases; not saved; hashed while set.
    /// </summary>
    public long JobsWaitUntil
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            Mark(ColdColumn.OffTurn);
        }
    }

    /// <summary>
    /// The rescue job (148 <c>FIND_AND_RESCUE_IF_THERES_BEDS</c>, NUM8) is in <see cref="Jobs"/>: an idle character picks up a downed member of its
    /// faction by itself.
    /// </summary>
    public bool RescueJob => Jobs.Exists(j => j.Type == Data.Gameplay.Ai.TaskType.FindAndRescueIfTheresBeds);

    /// <summary>
    /// The orders panel's toggles (<see cref="Meitou.Simulation.Player.Orders"/>); the player's characters only.
    /// </summary>
    public CharacterOrders Orders
    {
        get;
        set
        {
            bool changed = ((field & CharacterOrders.Sneak) != 0) != ((value & CharacterOrders.Sneak) != 0);
            field = value;
            if (changed) Mark(ColdColumn.Sneaking);
        }
    } = CharacterOrders.Jobs;

    /// <summary>
    /// <b>Engine</b> (code mods): while this character sneaks, the player's characters spot it as an NPC spots the player's sneaker, with the
    /// view cone, the light and its stealth less the looker's perception (docs/game/perception.md "Contested sneaking"), not by their all-round
    /// sight. A rival human clan's sneaker is spotted that way without it. Not saved: a mod sets it again after a load. One flag for every mod:
    /// a mod clears only a mark it set itself.
    /// </summary>
    public bool ContestedSneak { get; set; }

    /// <summary>
    /// The point the Hold order holds (CharStats +0x130): where Hold was turned on, then, while on Hold, the destination of the running ground move
    /// order (its own or a queued one; <see cref="OrderMove"/>); null: where it stands (not saved).
    /// </summary>
    public Vector3? HoldPoint { get; set; }

    /// <summary>
    /// The Stand Up order (28, <c>Task_UnCrouch</c>) is running: the crouch clip plays backwards (<see cref="AnimationSystem"/>) and
    /// <see cref="Bodies.MedicalState.StayingLow"/> clears when it is nearly back at its start. Not saved; hashed while set.
    /// </summary>
    public bool StandingUp { get; set; }

    /// <summary>
    /// The sleeper is getting out of a <c>gotobed</c> bed (<c>Task_GetOutOfBed</c>): the bed clip plays backwards (<see cref="AnimationSystem"/>)
    /// until <see cref="BedExitDone"/>. Not saved; hashed while set.
    /// </summary>
    public bool LeavingBed { get; set; }
    /// <summary>
    /// The backwards bed clip has played out (see <see cref="LeavingBed"/>).
    /// </summary>
    public bool BedExitDone { get; set; }

    /// <summary>
    /// The AI's manoeuvre mode (standing orders 8 and 9), which also picks the default task's row (<see cref="DecisionSystem"/>'s default task). Not
    /// saved, as the original's (<c>AI::AI</c> sets ROAM_FAR and no load path writes it, docs/game/ai-tasks.md "Precedence").
    /// </summary>
    public ManoeuvreMode Manoeuvre { get; set; } = ManoeuvreMode.RoamFar;

    /// <summary>
    /// The AI's centre of movement (<c>AI::setCenterOfMovement</c>, +0x2c0): set by NEAR to where the character stands and by its ground move orders
    /// while not ROAM_FAR; null: none (not saved).
    /// </summary>
    public Vector3? CentreOfMovement { get; set; }

    /// <summary>
    /// The running <see cref="CharacterTask.GoTo"/> is the player's ground move order or a queued one (the original's Task_Move flag <c>+0x95</c>,
    /// set for tasks 29 and 40 only): cleared by any other <see cref="MovementSystem.GoTo"/>. Runtime only.
    /// </summary>
    public bool OrderMove { get; set; }
    /// <summary>
    /// The client's proposed route until the move's first path request. Runtime only.
    /// </summary>
    internal byte[]? MoveRoute { get; set; }
    /// <summary>
    /// The yaw the running order walk turns to at its end (<see cref="MoveOrder.Facings"/>), kept here when the order step pops the move within 12 of
    /// its point while the walk goes on (<see cref="PlayerOrders.Arrived"/>); null: none. Cleared by any other walk. <b>Engine</b>, runtime only.
    /// </summary>
    public float? ArrivalFacing { get; set; }

    /// <summary>
    /// The tick its stumble clip ends (combat's StunUntil, set at each interrupting hit): until then it neither walks nor works (docs/game/combat.md
    /// "Stagger outside a fight").
    /// </summary>
    public long StaggeredUntil { get; set; }

    /// <summary>
    /// What the combat system's body step (parallel, its own slot) saw happen to the body this tick, for <see cref="Combat.BodyOrders"/>' serial pass
    /// the same tick: gone down, woken, or back to standing from staying low or crawling. A wake while carried waits here until it is put down, as the
    /// original's WHOLE ragdoll does. Not saved (a load re-requests WHOLE only for a body out cold or dead, so the original loses it too); the owed
    /// wake is hashed while set (<see cref="Combat.BodyEvents.Lying"/> follows the hashed medical state).
    /// </summary>
    internal Combat.BodyEvents BodyEvents
    {
        get;
        set
        {
            bool had = (field & ~Combat.BodyEvents.Lying) != 0;
            bool has = (value & ~Combat.BodyEvents.Lying) != 0;
            field = value;
            if (had != has) Mark(ColdColumn.BodyEvent);
        }
    }

    /// <summary>
    /// The tick its get-up after a knockout ends (its get-up clip's time from waking, <see cref="Combat.CombatSystem.GetUpClipSeconds"/> or an
    /// animal's <see cref="Combat.CombatSystem.AnimalGetUpSeconds"/>, after the clip; Character +0x278 isCurrentlyGettingUp).
    /// </summary>
    public long GettingUpUntil { get; set; }

    /// <summary>
    /// A get-up order that has not started yet (<see cref="Combat.BodyOrders.StandByOrder"/>). Not saved; hashed while set.
    /// </summary>
    internal Combat.GetUpWait GetUpWait { get; set; }

    /// <summary>
    /// <see cref="RunSpeed"/> once something wrote it; null until then.
    /// </summary>
    byte? _runSpeed;

    /// <summary>
    /// The mover's own speed mode (CharMovement <c>+0x20</c>, docs/game/pathfinding.md "Running after a moving target"): the mode of a walk whose
    /// task gives none, written by a speed order, a player character's saved <c>speed mode</c>, a recruitment, an NPC's move start
    /// (<see cref="Ai.MoveStart"/>) and the updates of the carry-out of town, of entering a building and of hunting a smell
    /// (<see cref="Ai.MoveStart.ThrowOut"/>, <see cref="Ai.MoveStart.EnterBuilding"/>, <see cref="Ai.MoveStart.HuntSmell"/>). Until written an
    /// NPC's is walk, the mover constructor's 0 (<c>FUN_140664ec0</c>, <b>Verified</b>), and a player character's no cap (engine).
    /// </summary>
    public byte RunSpeed
    {
        get => _runSpeed ?? (IsPlayer ? SpeedMode.Free : SpeedMode.Walk);
        set => _runSpeed = value;
    }

    /// <summary>
    /// CHARACTER <c>NPC class</c> (the editor's CharacterTypeEnum; <c>fcs.def</c>'s default is MILITARY), set from the record at spawn; <c>None</c>
    /// for a character without a record (hand-made in tests). The crime rules read it (who is police, who may loot, who can be booked); not hashed,
    /// it follows from the record.
    /// </summary>
    public Data.Gameplay.FundamentalType NpcClass { get; set; }

    /// <summary>
    /// CHARACTER <c>faction importance</c> (the game's <c>Character+0x41c</c>, read by <c>FUN_14062b210</c>): how much a deed against it moves its
    /// faction's relations (<see cref="FactionDeeds.Weight"/>); 0 without a CHARACTER record. Set from the record at spawn, so not hashed.
    /// </summary>
    public float FactionImportance { get; set; }

    /// <summary>
    /// The character's bounties by faction (null: none ever); <see cref="Crime.CrimeSystem"/>, serial phases only. Hashed only while set.
    /// </summary>
    public Crime.BountyLedger? Bounties { get; set; }

    /// <summary>
    /// A crime nobody has booked yet (null: none); <see cref="Crime.CrimeSystem"/>, serial phases only. Hashed only while set.
    /// </summary>
    public Crime.PendingCrime? Pending { get; set; }

    /// <summary>
    /// The mind behind <see cref="Ai"/>.
    /// </summary>
    AiMind? _ai;

    /// <summary>
    /// What the AI decided for it (null: a character the AI does not run: the player's, or one whose squad has no AI packages);
    /// <see cref="Ai.AiSystem"/>. Taking the mind away or giving it another ends the standing work the old one had it doing
    /// (<see cref="EndStandingWork"/>): a freed slave split off from its squad, a recruit or a bought slave puts its tool down (#2772). Whether it
    /// is set is a table column (<see cref="ColdColumn.Mind"/>).
    /// </summary>
    public AiMind? Ai
    {
        get => _ai;
        set
        {
            if (ReferenceEquals(_ai, value)) return;

            if (_ai is { } old)
            {
                if (_columns is not null) old.PostChanged -= Mark;
                EndStandingWork(old);
            }

            _ai = value;
            if (_columns is null) return;

            if (_ai is not null) _ai.PostChanged += Mark;
            Mark(ColdColumn.Mind);
            Mark(ColdColumn.TownRequest);
            Mark(ColdColumn.OffTurn);
            Mark(ColdColumn.Patrol);
            Mark(ColdColumn.Turret);
            Mark(ColdColumn.Operator);
            Mark(ColdColumn.Sitting);
            Mark(ColdColumn.FollowMeDirty);
        }
    }

    /// <summary>
    /// The one way to end the machine work <paramref name="mind"/> had the character doing standing: its work clip (<see cref="ActionClip"/>) and
    /// that clip's events and tool (<see cref="ActionWork"/>) go, unless another clip has replaced it since. Never clear them directly for work.
    /// </summary>
    public void EndStandingWork(AiMind mind)
    {
        if (mind.WorkClip is null || ActionClip != mind.WorkClip) return;

        ActionClip = null;
        ActionWork = null;
    }

    /// <summary>
    /// A hunger level a code mod keeps the character at for free (engine API; null: the game's rule alone, <c>BodySystem.HungerFloor</c>), so one
    /// a mod's squad carries off does not starve on the way. Not saved: the mod sets it again after a load. Serial phases only.
    /// </summary>
    public float? FedTo { get; set; }

    /// <summary>
    /// The personality tag dialogue tests (DC_PERSONALITY_TAG, docs/game/dialogue.md "Line check"): the save's <c>personality</c> when it has one,
    /// else rolled from the record on first use (<see cref="Dialogue.Personality"/>); 0 not yet known. Follows from the seed, the id and the record,
    /// so not hashed.
    /// </summary>
    public int Personality { get; set; }

    /// <summary>
    /// The dialogues this character has locked or unlocked (DIALOGUE string id → locked; saved as <c>lok*</c>); null: none changed.
    /// <see cref="Dialogue.DialogueSystem"/>; hashed only while set.
    /// </summary>
    public SortedDictionary<string, bool>? DialogueLocks { get; set; }

    /// <summary>
    /// The dialogues this character has locked or unlocked for clans after the first in <see cref="Player.PlayerMode.FreeClans"/>
    /// ((human faction ordinal, DIALOGUE string id) → locked; saved in the clans' sidecar); null: none changed. Hashed only while set.
    /// </summary>
    public SortedDictionary<(int Faction, string Dialogue), bool>? ClanDialogueLocks { get; set; }

    /// <summary>
    /// The original's <c>Character+0x2f8</c> (save key <c>in something</c>): in a bed or imprisoned in a cage or restraint, with <see cref="InWhat"/>
    /// the <see cref="Locks.Fixture.Id"/> it is in (null: not known, e.g. a loaded prisoner whose cage the world has not mapped). Set by
    /// <see cref="Locks.FixtureRegistry"/>, serial phases only.
    /// </summary>
    public Locks.HeldState InSomething
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            Mark(ColdColumn.Held);
            Mark(ColdColumn.FreeBody);
            MarkStateDirty();
        }
    }

    /// <summary>
    /// Game hours of the last update of a bed it lay in (status <c>+0xc0</c>, refreshed every update of Task_UseBed, <c>FUN_140347950</c>); 0 before
    /// any. Row 98's desire reads it ; derived, not hashed or saved.
    /// </summary>
    public double BedUsedHours { get; set; }
    /// <summary>
    /// The fixture id it is in (see <see cref="InSomething"/>).
    /// </summary>
    public string? InWhat
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            MarkStateDirty();
        }
    }

    /// <summary>
    /// Imprisoned: it does not move, fight, carry or run AI (docs/simulation.md "Cages, beds and locks").
    /// </summary>
    public bool IsImprisoned => InSomething == Locks.HeldState.Imprisoned;

    /// <summary>
    /// The prison sentence as the original stores it (docs/game/economy.md 11.5): the start in <see cref="World.GameHours"/> and the length in game
    /// hours (save keys <c>sentence</c>, <c>psts</c>); served when start + length is not after now. Start and length 0: no sentence (served); a start
    /// with length 0: a sentence under an hour, served.
    /// </summary>
    public double SentenceStart { get; set; }
    /// <summary>
    /// The sentence's length in game hours (see <see cref="SentenceStart"/>).
    /// </summary>
    public float SentenceLength { get; set; }

    /// <summary>
    /// The original's "recently wanted" marker (status <c>+0x110</c>, set to 250 by a booking or a witnessed crime, docs/game/economy.md 11.2/11.8):
    /// while above 0 a looker recognises the bounty at once. Game seconds counting down by dt (<c>AI::updateStateBroadcast</c> <c>FUN_1405a4ae0</c>,
    /// <b>Observed</b>); the same field is the disguise's blown cooldown (saved as <c>disguiseblown</c>). <see cref="Crime.CrimeSystem"/>; hashed
    /// only while set.
    /// </summary>
    public float RecentlyWanted { get; set; }

    /// <summary>
    /// The bounty recognition meter (economy.md 11.8; <b>engine</b>: one per target, not per looker): fires at 1. <see cref="Crime.ArrestSystem"/>;
    /// hashed only while set.
    /// </summary>
    public float Recognition { get; set; }

    /// <summary>
    /// The clothing disguise (status <c>+0x100</c>, docs/game/perception.md "Disguise"): 0..1, recomputed for the player's characters by
    /// <see cref="Crime.ArrestSystem"/>; with <see cref="DisguiseFaction"/> the uniform's faction (status <c>+0x108</c>, -1 none). Hashed only while
    /// set.
    /// </summary>
    public float DisguiseLevel { get; set; }
    /// <summary>
    /// The uniform's faction (-1: none; see <see cref="DisguiseLevel"/>).
    /// </summary>
    public int DisguiseFaction { get; set; } = -1;

    /// <summary>
    /// Seconds left on the disguise tooltip's three marks (same faction, slave owner, someone knows me; 14 s from the last looker that applied one).
    /// Runtime only, not hashed.
    /// </summary>
    public float[]? DisguiseMarks { get; set; }

    /// <summary>
    /// The escaped-prisoner flag (status <c>+0xe8</c>, docs/game/locks.md "Cages and beds"): left a cage by itself (the leave task's flag, written
    /// for a real cage owner only). Hashed only while set.
    /// </summary>
    public bool Escaped { get; set; }

    /// <summary>
    /// Held in a cage by a kidnapper (<see cref="Kidnap.KidnapSystem"/>), not sentenced: no sentence is ever served, no bail is offered, getting out
    /// is no crime. Meitou's own state, saved as <c>meitou kidnapped</c>. Hashed only while set.
    /// </summary>
    public bool Kidnapped { get; set; }

    /// <summary>
    /// A shop's vendor that was replaced by the server's vendor respawn (<see cref="Population.ShopVendorRespawn"/>): it trades no more and does not
    /// go back to its shop squad. Meitou's own state, saved as <c>meitou former vendor</c>. Hashed only while set.
    /// </summary>
    public bool FormerVendor { get; set; }

    /// <summary>
    /// A character of a unique's record the unique table does not follow, wherever it is, dead or alive: the old body after the server's boss respawn
    /// made the unique again (<see cref="Population.BossRespawn"/>), or a later player's copy of a start's unique character.
    /// Meitou's own state, saved as <c>meitou former unique</c>. Hashed only while set.
    /// </summary>
    public bool FormerUnique { get; set; }

    /// <summary>
    /// The worn gear players took from this NPC and when, while the server's NPC redress waits to replace it (<see cref="Population.NpcRedress"/>);
    /// null: none. Meitou's own state, saved by <see cref="Saving.StrippedGearSave"/>. Hashed only while set.
    /// </summary>
    public Population.StrippedGear? Stripped { get; set; }

    /// <summary>
    /// Pending server prosthetics and inactivity clocks, allocated only while needed.
    /// </summary>
    internal Population.NpcRecoveryState? Recovery { get; set; }

    /// <summary>
    /// Game hour (<see cref="World.GameHours"/>) when this unhired generic bar recruit's despawn clock started
    /// (<see cref="Population.BarRecruitRespawn"/>); below 0 when unset. Saved by <see cref="Saving.BarRecruitSave"/>. Hashed only while set.
    /// </summary>
    internal double BarRecruitSince { get; set; } = -1;

    /// <summary>
    /// The backing store of <see cref="KidnapVictim"/>.
    /// </summary>
    bool _kidnapVictim;

    /// <summary>
    /// The original's kidnap victim flag (status <c>+0xe9</c>, docs/game/carry-loot.md "The kidnap victim flag"): set when a kidnap's roll takes
    /// this character, cleared in a bed in its own town or when someone it regards as friendly carries it. Saved as <c>kidn</c>. Hashed only
    /// while set. Also a table column (<see cref="ColdColumn.KidnapVictim"/>).
    /// </summary>
    public bool KidnapVictim
    {
        get => _kidnapVictim;
        set
        {
            _kidnapVictim = value;
            Mark(ColdColumn.KidnapVictim);
        }
    }

    /// <summary>
    /// Let out of a cage by a releaser, a paid bail or a slave bought free (the original's status <c>+0xea</c>, set by <c>Task_ReleasePrisoner</c>,
    /// <c>FUN_1406ae170</c> and <c>FUN_1406add20</c>): no faction attacks it on sight for the relations alone unless it is not real or below -30 by
    /// default, and it attacks no one so (<see cref="AggroSystem"/>). Dropped when it is out of every town (<see cref="Crime.ArrestSystem"/>,
    /// <c>FUN_1405a4f50</c>) and when a pending crime is set through the original's wrapper (<see cref="Crime.CrimeSystem.SetPending"/>). Saved as
    /// <c>tn</c> (<see cref="Saving.CrimeSave"/>); hashed while set.
    /// </summary>
    public bool Freed { get; set; }

    /// <summary>
    /// When the access pass a released prisoner holds runs out, in game hours (the bounty manager's <c>+0x50</c>, Character <c>+0x140</c>; 0: none):
    /// <c>Task_ReleasePrisoner</c> gives one of <see cref="Locks.LockSystem.AccessPassHours"/>, and until then nobody calls it a trespasser
    /// (<see cref="Crime.CrimeSystem.Trespasses"/>). Saved as <c>meitou access pass</c> (<see cref="Saving.CrimeSave"/>; the original
    /// does not save it); hashed while set.
    /// </summary>
    public double AccessPassUntil { get; set; }

    /// <summary>
    /// The town the character is in for its status (the original's status <c>+0x88</c>, <see cref="Ai.AiSystem.StatusTownAt"/>): kept up by
    /// <see cref="Crime.ArrestSystem"/> before the status tests (<see cref="Freed"/>, the slave escape). Runtime only, not saved and not hashed: none
    /// at load (whether the original's is set before a loaded character's first update is <b>Unknown</b>).
    /// </summary>
    public CampaignTown StatusTown
    {
        get;
        set
        {
            field = value;
            StatusTownWritten = true;
        }
    } = CampaignTown.None;

    /// <summary>
    /// Whether <see cref="StatusTown"/> was written since the character was made or loaded: its none then means in no town, not one still to work
    /// out (<see cref="Ai.AiSystem.HeldStatusTown(Population.PopulationData, World, CharacterCold, Vector3)"/>). Runtime only.
    /// </summary>
    internal bool StatusTownWritten { get; private set; }

    /// <summary>
    /// The backing store of <see cref="SlaveState"/>.
    /// </summary>
    byte _slaveState;

    /// <summary>
    /// The original's slave state (status <c>+0</c>, saved as <c>slavestate</c>; <c>FUN_1405a4940</c>): 0 free, 1 slave, 2 escaped slave, 3 ex-slave.
    /// A slave's sentence is never served. <see cref="Locks.FixtureRegistry.Enslave"/>; an escaped slave lies low to ex-slave, then free
    /// (<see cref="Locks.FixtureRegistry.LayLow"/>); hashed only while set. Also a table column (<see cref="ColdColumn.SlaveState"/>).
    /// </summary>
    public byte SlaveState
    {
        get => _slaveState;
        set
        {
            _slaveState = value;
            Mark(ColdColumn.SlaveState);
        }
    }

    /// <summary>
    /// The game hours at which <see cref="SlaveState"/> last became 2 or 3 (status <c>+0x8</c>, saved as the float <c>ssct</c>;
    /// <see cref="Locks.FixtureRegistry.LayLow"/>). Hashed with a state above 1.
    /// </summary>
    public double SlaveSince { get; set; }

    /// <summary>
    /// The faction owning a slave or escaped slave (the original keeps a <c>slaver</c> handle; -1 none). Saved as <c>meitou slave owner</c>; hashed
    /// with <see cref="SlaveState"/>.
    /// </summary>
    public int SlaveOwner { get; set; } = -1;

    /// <summary>
    /// The character owning a slave or escaped slave (the original's owner handle names a character, saved as <c>slaver</c>); none: the leader of
    /// <see cref="SlaveMaster"/> stands in (<see cref="Kidnap.ObedientSlave.OwnerOf"/>). Set by a mod (<see cref="Locks.FixtureRegistry.SetSlaveOwner"/>)
    /// or from the save's <c>slaver</c>; cleared when the slave is freed or handed to another master. Hashed with <see cref="SlaveState"/>.
    /// </summary>
    public CharacterId SlaveOwnerCharacter { get; set; } = CharacterId.None;

    /// <summary>
    /// The last character whose melee blow left this one knocked out or dead (Character <c>+0x2c0</c>, written only by the melee take-hit
    /// <c>FUN_1404394f0</c>, <b>Verified</b>; the bolt hit <c>FUN_140439c90</c> has no write to it). Read by a slave's escape as its savior
    /// (<see cref="Kidnap.SlaveEscape"/>) and by a death no blow dealt as its killer (<see cref="Combat.CombatSystem.Died"/>).
    /// Not saved; hashed while set.
    /// </summary>
    public CharacterId DefeatedBy { get; set; } = CharacterId.None;

    /// <summary>
    /// The tick since which a slave's owner is not in the world (AI <c>+0x2f0</c>, stamped by <c>FUN_1405a4ae0</c>; -1: not running). Not saved;
    /// hashed while running.
    /// </summary>
    public long MasterLostTick { get; set; } = -1;

    /// <summary>
    /// The squad a slave obeys (the original's owner handle naming a platoon; -1 none): job 187 Obedient Slave runs that squad's <c>Slave AI
    /// Goals</c> (<see cref="Ai.AiSystem"/>). Set where the slave is made or sold; saved as the master platoon's slave list
    /// (<see cref="Saving.SlaveListSave"/>), not hashed.
    /// </summary>
    /// <summary>
    /// Backing store of <see cref="SlaveMaster"/>.
    /// </summary>
    int _slaveMaster = -1;

    /// <summary>
    /// The squad that currently owns this slave (-1 for none).
    /// </summary>
    public int SlaveMaster
    {
        get => _slaveMaster;
        set
        {
            if (_slaveMaster == value) return;
            int old = _slaveMaster;
            _slaveMaster = value;
            if (_table is { } table)
            {
                if (old >= 0) table.RemoveSlaveMaster(old, _slot);
                if (value >= 0) table.AddSlaveMaster(value, _slot);
            }
        }
    }

    /// <summary>
    /// An NPC slave's job 187 is gone though it stays a slave of its master: DA 28 split it into a squad of its own, whose perma-job wipe takes the
    /// job (<c>FUN_1405ce4e0</c> -> <c>FUN_140507280</c>), so it plans with its own lists, not the master's Slave list (<see cref="Ai.AiSystem.ObeyedRoles"/>).
    /// Cleared by every slave state change and reset, which add the job again. Saved as <c>meitou slave disobeys</c> (<see cref="Saving.SlaveSave"/>); not hashed.
    /// </summary>
    public bool ObedienceLost { get; set; }

    /// <summary>
    /// A player faction let this NPC slave, escaped slave or ex-slave out (<see cref="Locks.LockSystem.FreeBy"/>, under <see cref="World.FreedSlaveFix"/>,
    /// a Meitou fix): it goes to no cage by itself (<see cref="Kidnap.CaptiveSystem.FreedStaysOut"/>) until it is enslaved again or free.
    /// <see cref="Freed"/> does not tell it: that mark ends outside every town and any releaser sets it. Saved as <c>meitou slave let out</c>
    /// (<see cref="Saving.SlaveSave"/>).
    /// </summary>
    public bool SlaveLetOut { get; set; }

    /// <summary>
    /// Its head is shaven (<c>CharacterHuman::isHeadShaven</c>, Character vslot 124 <c>0x3e0</c>: the appearance's <c>shaved</c>, <b>Verified</b>;
    /// false in every other class). Processing a slave shaves it and an ex-slave's hair grows back once it is free
    /// (<see cref="Kidnap.CaptiveSystem"/>, <see cref="Locks.FixtureRegistry.LayLow"/>) or the in-play editor opens on it
    /// (<see cref="Editing.InPlayEditorOpened"/>: a plastic surgeon); the watchers leave a shaven slave that looks like one alone.
    /// From the CHARACTER's or the saved GAMESTATE_CHARACTER's <c>shaved</c> (<see cref="Saving.SlaveSave"/>); hashed while set.
    /// </summary>
    public bool Shaved { get; set; }

    /// <summary>
    /// Equipment sections hidden visually on this character (<see cref="Items.SetSlotHidden"/>): persists across unequip/re-equip, saved under
    /// <c>meitou hidden slots</c> (<see cref="Saving.SavedKit.WriteHiddenSlots"/>), and omitted from the character's drawn look without changing stats
    /// or inventory. Null when no slot is hidden; hashed while non-empty.
    /// </summary>
    public HashSet<string>? HiddenSlots { get; set; }

    /// <summary>
    /// Per-character override for hair visibility while wearing headgear (<see cref="Items.SetHeadgearHair"/>): saved under
    /// <c>meitou headgear hair</c> (<see cref="Saving.SavedKit.WriteHeadgearHair"/>); hashed while non-default.
    /// </summary>
    public HeadgearHairMode HeadgearHair { get; set; }

    /// <summary>
    /// Cached sorted view of <see cref="HiddenSlots"/> kept in sync by <see cref="SetHiddenSlots"/> and <see cref="SetSlotHidden"/> so snapshot
    /// publishing and hashing allocate nothing in steady state.
    /// </summary>
    internal string[] HiddenSlotsSorted { get; private set; } = [];

    /// <summary>
    /// Replaces <see cref="HiddenSlots"/> and updates <see cref="HiddenSlotsSorted"/>.
    /// </summary>
    internal void SetHiddenSlots(HashSet<string>? slots)
    {
        if (slots is { Count: > 0 })
        {
            HiddenSlots = slots;
            HiddenSlotsSorted = [.. slots.Order(StringComparer.Ordinal)];
        }
        else
        {
            HiddenSlots = null;
            HiddenSlotsSorted = [];
        }
    }

    /// <summary>
    /// Adds or removes <paramref name="section"/> in <see cref="HiddenSlots"/> and updates <see cref="HiddenSlotsSorted"/>.
    /// </summary>
    internal bool SetSlotHidden(string section, bool hidden)
    {
        if (hidden)
        {
            HiddenSlots ??= new HashSet<string>(StringComparer.Ordinal);
            if (!HiddenSlots.Add(section)) return false;

            HiddenSlotsSorted = [.. HiddenSlots.Order(StringComparer.Ordinal)];
            return true;
        }

        if (HiddenSlots is not { } set || !set.Remove(section)) return false;

        if (set.Count == 0)
        {
            HiddenSlots = null;
            HiddenSlotsSorted = [];
        }
        else
        {
            HiddenSlotsSorted = [.. set.Order(StringComparer.Ordinal)];
        }

        return true;
    }

    /// <summary>
    /// Stood up from playing dead on the player's order since it went down (<c>playerWantsMeToGetUp</c>): the get-up line may be event 25. Runtime
    /// only.
    /// </summary>
    public bool OrderedUp { get; set; }

    /// <summary>
    /// The player's speed group (<c>SpeedGroup</c>, made for the characters given Group speed or a right-click order together unless they already
    /// make up their whole group, and left when starting any task other than <see cref="Data.Gameplay.Ai.TaskType.MoveCusOrdered"/>: a key from
    /// <see cref="Meitou.Simulation.Player.PlayerState.NextSpeedGroup"/>; -1 none). Runtime only.
    /// </summary>
    /// <summary>
    /// Backing store of <see cref="SpeedGroup"/>.
    /// </summary>
    int _speedGroup = -1;

    /// <summary>
    /// The speed-matching group this character belongs to (-1 for none).
    /// </summary>
    public int SpeedGroup
    {
        get => _speedGroup;
        set
        {
            if (_speedGroup == value) return;
            int old = _speedGroup;
            _speedGroup = value;
            if (_table is { } table)
            {
                if (old >= 0) table.RemoveSpeedGroup(old, _slot);
                if (value >= 0) table.AddSpeedGroup(value, _slot);
            }
        }
    }

    /// <summary>
    /// The backing store of <see cref="PickingLock"/>.
    /// </summary>
    string? _pickingLock;

    /// <summary>
    /// The fixture this character is picking the lock of (<see cref="Locks.LockSystem"/>; null: none). Hashed only while set. Whether it is set is
    /// a table column (<see cref="ColdColumn.PickingLock"/>).
    /// </summary>
    public string? PickingLock
    {
        get => _pickingLock;
        set
        {
            _pickingLock = value;
            Mark(ColdColumn.PickingLock);
        }
    }

    /// <summary>
    /// The picker's or cutter's work this update (Task_PickLock, <c>FUN_140359160</c>; Task_CutLock, <c>FUN_140359f80</c>): the tick, the cage's
    /// <c>animation lockpick</c> clip (null: the medic clip) and the play speed 0.55 + 1.45 x 0.01 x skill (cosmetic). Not hashed: it follows
    /// from <see cref="PickingLock"/>, <see cref="ForcingLock"/> and <see cref="Shackles"/>.
    /// </summary>
    public (long Tick, string? Clip, float Rate) PickWork { get; set; } = (-1, null, 1);

    /// <summary>
    /// The backing store of <see cref="Bashing"/>.
    /// </summary>
    string? _bashing;

    /// <summary>
    /// The door this character is bashing in (<see cref="Locks.LockSystem"/>; null: none). Hashed only while set. Whether it is set is a table
    /// column (<see cref="ColdColumn.Bashing"/>).
    /// </summary>
    public string? Bashing
    {
        get => _bashing;
        set
        {
            _bashing = value;
            Mark(ColdColumn.Bashing);
        }
    }

    /// <summary>
    /// Whether <see cref="Bashing"/> was ordered by the player (Smash, 226) rather than found by the pursuit: the basher then needs no attack target.
    /// Hashed with <see cref="Bashing"/>.
    /// </summary>
    public bool BashOrdered { get; set; }

    /// <summary>
    /// Whether <see cref="Bashing"/> names a wall site (a building of the world's registry) rather than a door: Smashing (272, planned through 270
    /// when no gate leads to the target). Hashed with <see cref="Bashing"/>.
    /// </summary>
    public bool BashWall { get; set; }

    /// <summary>
    /// Whether <see cref="Bashing"/> is a door bashed for an errand (the ransackers' entry, row 81 planned for goal 216) rather than an attacker's:
    /// it needs no attack target and ends when the door opens. Hashed with <see cref="Bashing"/>.
    /// </summary>
    public bool BashErrand { get; set; }

    /// <summary>
    /// A walker's way through the locked door <see cref="Bashing"/> names (rows 80 / 78 unlock it when it is the walker's, 287 / 81 bash it;
    /// docs/game/locks.md "Locked doors on the way"): the goal and speed of the walk, which goes on once the door is open. Null for any other bash.
    /// Hashed with <see cref="Bashing"/>.
    /// </summary>
    public (System.Numerics.Vector2 Goal, byte Mode)? DoorWay { get; set; }

    /// <summary>
    /// The spot in front of the door of its <see cref="DoorWay"/> the character's paths go to until it is there, at the height of the leaf's foot;
    /// <see cref="CharacterHot.Goal"/> stays the walk's own goal, by which the walk's owner knows it (<see cref="Movement.MovementSystem.LegGoal"/>).
    /// Null while no way sends it to a door. Hashed with <see cref="DoorWay"/>.
    /// </summary>
    internal System.Numerics.Vector3? DoorSpot { get; set; }

    /// <summary>
    /// What holds the walker on its <see cref="DoorWay"/>, and the provenance of the walk it began on (<see cref="Running"/> then): the way is a step of
    /// that plan and ends with it (<see cref="Locks.LockSystem.StartDoorWay"/>). Set with <see cref="DoorWay"/>; hashed with it.
    /// </summary>
    internal (Locks.DoorWayHolder By, RunningTask? Walk) DoorWayHold { get; set; }

    /// <summary>
    /// The backing store of <see cref="ForcingLock"/>.
    /// </summary>
    string? _forcingLock;

    /// <summary>
    /// The fixture whose lock this character cuts or breaks by order (Use Tools 285, Use Strength 286; <see cref="Locks.LockSystem"/>; null: none).
    /// Hashed only while set. Whether it is set is a table column (<see cref="ColdColumn.ForcingLock"/>).
    /// </summary>
    public string? ForcingLock
    {
        get => _forcingLock;
        set
        {
            _forcingLock = value;
            Mark(ColdColumn.ForcingLock);
        }
    }

    /// <summary>
    /// How <see cref="ForcingLock"/> is forced.
    /// </summary>
    public Locks.LockForce Force { get; set; }

    /// <summary>
    /// The backing store of <see cref="DoorJob"/>.
    /// </summary>
    Locks.DoorLockJob? _doorJob;

    /// <summary>
    /// The door this character locks or unlocks by order (Lock 77, Unlock 140; <see cref="Locks.LockSystem"/>; null: none). Hashed only while set.
    /// Whether it is set is a table column (<see cref="ColdColumn.DoorJob"/>).
    /// </summary>
    public Locks.DoorLockJob? DoorJob
    {
        get => _doorJob;
        set
        {
            _doorJob = value;
            Mark(ColdColumn.DoorJob);
        }
    }

    /// <summary>
    /// The backing store of <see cref="DoorWalk"/>.
    /// </summary>
    string? _doorWalk;

    /// <summary>
    /// The door (<see cref="Locks.Fixture.Id"/>) this character walks to open or close (72 / 73, <see cref="Locks.DoorOrder"/>; null: none), each its
    /// own as the original's door tasks are. Hashed only while set; not saved (the order is). Whether it is set is a table column
    /// (<see cref="ColdColumn.DoorWalk"/>).
    /// </summary>
    public string? DoorWalk
    {
        get => _doorWalk;
        set
        {
            _doorWalk = value;
            Mark(ColdColumn.DoorWalk);
        }
    }

    /// <summary>
    /// Game seconds since the last swing at <see cref="Bashing"/>' door (-1: walking there).
    /// </summary>
    public float BashTime { get; set; }

    /// <summary>
    /// The tick of the basher's last update swinging at <see cref="Bashing"/> (Task_BashDoor <c>FUN_140348c10</c> plays its clip every update in
    /// reach): the animation plays the swing while it is current. Not hashed: it follows from <see cref="Bashing"/>.
    /// </summary>
    public long BashSwing { get; set; } = -1;

    /// <summary>
    /// Meitou: a mod steers the attacker meanwhile (docs/modding.md "Carriers"), as a basher's door does: while set, the pursuit does not steer
    /// it, and the mod walks it and swings (<see cref="BashSwing"/> plays the clip). The mod hashes its reason. Not saved.
    /// </summary>
    public bool PursuitPaused { get; set; }

    /// <summary>
    /// The tick of this character's last update working a door's lock (Task_LockDoor / Task_UnlockDoor, docs/game/locks.md "Lock and unlock"), the
    /// bar's fill and whether it locks: the bar the original's <c>ProgressBarTask</c> draws over a player's character. Not hashed: it follows from
    /// the work.
    /// </summary>
    public (long Tick, float Fill, bool Locking) LockWork { get; set; } = (-1, 0, false);

    /// <summary>
    /// The backing store of <see cref="Shackles"/>.
    /// </summary>
    Locks.ShackleJob? _shackles;

    /// <summary>
    /// The shackles this character is working on (<see cref="Locks.LockSystem"/>: picking, cutting; null: none). Hashed only while set. Whether it
    /// is set is a table column (<see cref="ColdColumn.Shackles"/>).
    /// </summary>
    public Locks.ShackleJob? Shackles
    {
        get => _shackles;
        set
        {
            _shackles = value;
            Mark(ColdColumn.Shackles);
        }
    }

    /// <summary>
    /// The backing store of <see cref="PickingUpItem"/>.
    /// </summary>
    int? _pickingUpItem;

    /// <summary>
    /// The ground item this character walks to and picks up (<see cref="Items.GroundItems"/> id, <see cref="PlayerSystem"/>; null: none). Hashed only
    /// while set. Whether it is set is a table column (<see cref="ColdColumn.PickingUpItem"/>).
    /// </summary>
    public int? PickingUpItem
    {
        get => _pickingUpItem;
        set
        {
            _pickingUpItem = value;
            Mark(ColdColumn.PickingUpItem);
        }
    }

    /// <summary>
    /// The pick-up in <see cref="PickingUpItem"/> is food fetched to eat (<see cref="Items.FeedSystem"/>, goal 259): a live animal's shut grid takes
    /// it. Not saved, as the pick-up is not; hashed only while set.
    /// </summary>
    public bool FetchingFood { get; set; }

    /// <summary>
    /// The limb an animal holds in its mouth (<see cref="Items.FeedSystem.HoldInMouth"/>; null: none), eaten later by <see cref="Items.FeedSystem"/>.
    /// Hashed only while set, not saved. Its presence is a table column (<see cref="ColdColumn.Mouth"/>).
    /// </summary>
    public Items.ItemInstance? Mouth
    {
        get;
        set
        {
            field = value;
            Mark(ColdColumn.Mouth);
        }
    }

    /// <summary>
    /// The <see cref="World.ClockTick"/> at which <see cref="Mouth"/> was taken.
    /// </summary>
    public long MouthSinceTick { get; set; }

    /// <summary>
    /// The skin tone of the character <see cref="Mouth"/> was cut from (<see cref="Items.FallSource.SkinTone"/>; 0: untinted), for its drawing only.
    /// </summary>
    public Vector3 MouthTone { get; set; }

    /// <summary>
    /// The building site the <see cref="CharacterTask.Build"/>, <see cref="CharacterTask.Dismantle"/> or <see cref="CharacterTask.DeliverMaterials"/>
    /// task works (<see cref="Construction.BuildSite.Id"/>; null: none). Serial phases only. Hashed only while set.
    /// </summary>
    public string? BuildSite
    {
        get;
        set
        {
            bool changed = (field is null) != (value is null);
            field = value;
            if (changed) Mark(ColdColumn.BuildSite);
        }
    }

    /// <summary>
    /// The material delivery bar (0 to 1, filling at 0.2 per second, <see cref="CharacterTask.DeliverMaterials"/>). Hashed with
    /// <see cref="BuildSite"/>.
    /// </summary>
    public float BuildBar { get; set; }

    /// <summary>
    /// The last tick of construction work in reach (building, repairing, delivering or dismantling); -1 before any work. The animation uses it
    /// to leave waiting walkers idle. Not saved or hashed: it follows from the construction task's work.
    /// </summary>
    public long BuildWorkTick { get; set; } = -1;

    /// <summary>
    /// The player building (<see cref="Construction.BuildSite.Id"/>) a <see cref="CharacterTask.FetchMaterials"/> builder takes
    /// <see cref="FetchRecord"/> from (null: none, or a ground item). Hashed with <see cref="BuildSite"/>.
    /// </summary>
    public string? FetchSite { get; set; }

    /// <summary>
    /// The ground item (<see cref="Items.GroundItems"/> id) a <see cref="CharacterTask.FetchMaterials"/> builder picks up (null: none). Hashed with
    /// <see cref="BuildSite"/>.
    /// </summary>
    public int? FetchItem { get; set; }

    /// <summary>
    /// The material record a <see cref="CharacterTask.FetchMaterials"/> builder fetches (null: not fetching). Hashed with <see cref="BuildSite"/>.
    /// </summary>
    public string? FetchRecord { get; set; }

    /// <summary>
    /// The building the <see cref="CharacterTask.Operate"/> task works (<see cref="Construction.BuildSite.Id"/>; null: none). Serial phases only.
    /// Hashed only while set.
    /// </summary>
    public string? OperateSite
    {
        get;
        set
        {
            bool changed = (field is null) != (value is null);
            field = value;
            if (changed) Mark(ColdColumn.Operator);
        }
    }

    /// <summary>
    /// The game hours (<see cref="World.GameHours"/>) until which the implicit job it is on is committed (<see cref="Production.ProductionSystem"/>,
    /// docs/game/ai-tasks.md "Perma-jobs"; 0: none): "Sleep when injured" (153) holds against its job list, "Sit when idle" (275) against the
    /// selection and the switches. Serial phases only; not saved. Hashed only while set.
    /// </summary>
    public double ImplicitCommitUntil { get; set; }

    /// <summary>
    /// The game hours until which the implicit "Sit when idle" job's (275) sitting runs before the job is picked anew (its task's timer, rolled when
    /// it sits down; docs/game/ai-tasks.md "Desire and commitment"; 0: not seated yet, or none). Serial phases only; not saved. Hashed only while set.
    /// </summary>
    public double ImplicitTaskUntil { get; set; }

    /// <summary>
    /// The bed's commitment as it read before the seat's shared <see cref="ImplicitCommitUntil"/>: that value while the implicit 153 job runs,
    /// else 0; set only while that job runs. Kept for built mods.
    /// </summary>
    [Obsolete("The seat's commitment shares the field now: read ImplicitCommitUntil with Running.")]
    public double BedCommitUntil
    {
        get => OnImplicitBed ? ImplicitCommitUntil : 0;
        set
        {
            if (OnImplicitBed) ImplicitCommitUntil = value;
        }
    }

    /// <summary>
    /// Whether the implicit 153 job runs (<see cref="BedCommitUntil"/>'s view).
    /// </summary>
    bool OnImplicitBed => Running is { Implicit: true, Row: Meitou.Data.Gameplay.Ai.TaskType.GoHomeAndGoToBed };

    /// <summary>
    /// The progress (0 to 1) of the <see cref="CharacterTask.Prospect"/> task (null: not prospecting). Serial phases only; not saved. Hashed only
    /// while set.
    /// </summary>
    public float? Prospecting { get; set; }

    /// <summary>
    /// The storage an operator walks to, to store its machine's output or fetch an input (<see cref="Production.ProductionSystem"/> "Hauling"; null:
    /// at its machine). Not saved. Hashed only while set.
    /// </summary>
    public string? HaulSite
    {
        get;
        set
        {
            bool changed = (field is null) != (value is null);
            field = value;
            if (changed) Mark(ColdColumn.Operator);
        }
    }

    /// <summary>
    /// The ITEM a hauling operator fetches from <see cref="HaulSite"/>; null: it stores what it carries.
    /// </summary>
    public string? HaulFetch { get; set; }

    /// <summary>
    /// The job list (Perma-Jobs, <see cref="Production.PermaJobs"/>), first = highest priority. Serial phases only. Hashed only while not empty.
    /// </summary>
    public List<Production.PermaJob> Jobs { get; } = [];

    /// <summary>
    /// The stuck causes of <see cref="Jobs"/> from the job pass's last walk (null: none to show), for the job queue. Serial phases only; display
    /// only: not saved, not hashed.
    /// </summary>
    public Production.JobStuckMarks? StuckJobs { get; set; }

    /// <summary>
    /// The provenance of the task (<see cref="TaskStart.Start"/>; null: none recorded): which job of <see cref="Jobs"/> or implicit job it runs
    /// (<see cref="Production.PermaJobs.ListJob"/>) and the task it goes back to. Serial phases only; not saved. Hashed while the task is a job's,
    /// with the resume task of a treatment, a carry, a site's work or a job list.
    /// </summary>
    public RunningTask? Running
    {
        get;
        set
        {
            if (Equals(field, value)) return;
            field = value;
            Mark(ColdColumn.FollowMeDirty);
            Mark(ColdColumn.OffTurn);
        }
    }

    /// <summary>
    /// The storage a <see cref="CharacterTask.Haul"/> trip ends at (a "Hauling to" job's, or the one an implicit ditch picked). Hashed with
    /// <see cref="HaulSite"/>.
    /// </summary>
    public string? HaulTo { get; set; }

    /// <summary>
    /// The ground item (<see cref="Items.GroundItems"/> id) a "Hauling to" trip picks up before it makes for <see cref="HaulTo"/> (null: none).
    /// Hashed with <see cref="HaulTo"/>.
    /// </summary>
    public int? HaulItem { get; set; }

    /// <summary>
    /// The weapon the character took on its back to carry it to a storage, as it fits no grid (<see cref="Production.ProductionSystem"/>, #4450):
    /// its record and the row of the back it lies in, as the character's own weapon may lie in the other (null: none, what lies there is its own).
    /// Forgotten once that weapon is off that row (<see cref="Bodies.CharacterAssembly.RefreshEquipment"/>). Hashed and saved
    /// (<see cref="Saving.BackLoadSave"/>).
    /// </summary>
    public (string Record, int Row)? BackLoad { get; set; }

    /// <summary>
    /// The clip the operator plays while it works (the functionality's <c>animation</c>).
    /// </summary>
    public string? OperateClip { get; set; }

    /// <summary>
    /// The tick <see cref="OperateClip"/> started playing at on registered shared furniture (shared across everyone using that piece, so their
    /// clips stay in step; null for unregistered furniture); derived, not hashed or saved.
    /// </summary>
    public long? OperateClipStart { get; set; }

    /// <summary>
    /// The tick an operator at a registered multi-user machine or training dummy started waiting for coworkers (<c>FurnitureUse.MinUsers</c> or an
    /// <see cref="Production.IFurniturePolicy"/>); null while not waiting. Derived, not hashed or saved.
    /// </summary>
    public long? CoworkersSince { get; set; }

    /// <summary>
    /// The HUD goal line shown while <see cref="CoworkersSince"/> is set (<see cref="Production.ProductionSystem.WaitingForCoworkers"/> or a
    /// policy override); derived, not hashed or saved.
    /// </summary>
    internal string? WaitGoal { get; set; }

    /// <summary>
    /// Whether the current operate walk sent its goal through <see cref="Production.ProductionSystem"/> (cleared on stop or task change so a stale
    /// <see cref="CharacterHot.Goal"/> from an earlier walk never counts as arriving at a registered work spot); derived, not hashed or saved.
    /// </summary>
    internal bool OperateWalkSent { get; set; }

    /// <summary>
    /// The clips of the cage it is held in (<see cref="Locks.Fixture.Clips"/>), set when it is caged; read only while <see cref="InSomething"/> is
    /// imprisoned. Derived, not hashed.
    /// </summary>
    public Locks.CageClips CageClips { get; set; }

    /// <summary>
    /// The BUILDING_FUNCTIONALITY (string id) of the machine its operate task runs, whose <c>animation events</c> sound on <see cref="OperateClip"/>;
    /// derived, not hashed.
    /// </summary>
    public string? OperateFunctionality { get; set; }

    /// <summary>
    /// The ITEM the operator holds at its machine (the functionality's <c>special tool</c>, while <see cref="OperateToolHeld"/>); derived, not hashed.
    /// </summary>
    public string? OperateTool { get; set; }

    /// <summary>
    /// The operator has reached its machine and holds <see cref="OperateTool"/>: not on the walk there or a haul trip (the original's walk is
    /// task 1 Moving, before <c>Task_OperateMachine</c> attaches the tool); derived, not hashed.
    /// </summary>
    public bool OperateToolHeld { get; set; }

    /// <summary>
    /// The machine's <see cref="Meitou.Data.Gameplay.Construction.MachineData.HungerRate"/> while its operate task runs; derived, not hashed.
    /// </summary>
    public float OperateHungerRate { get; set; } = 1;

    /// <summary>
    /// The machine's <see cref="Meitou.Data.Gameplay.Construction.MachineData.Stat"/> (<c>stat used</c>; 0 for none) while its operate task runs:
    /// the operator's level in it sets the rate of <see cref="OperateClip"/>; derived, not hashed.
    /// </summary>
    public int OperateStat { get; set; }

    /// <summary>
    /// The operator did work this tick (it plays <see cref="OperateClip"/>); derived, not hashed.
    /// </summary>
    public bool Operating { get; set; }

    /// <summary>
    /// The whole-body clip (an ANIMATION record name) a captor holds while it works a captive standing (<see cref="Kidnap.CaptiveSystem"/>: "chop
    /// down static", "eat", "medic"); null: none. Derived, not hashed.
    /// </summary>
    public string? ActionClip { get; set; }

    /// <summary>
    /// The machine an AI worker or obedient slave works standing (its functionality and the clip it set as <see cref="ActionClip"/>), whose
    /// <c>animation events</c> sound on that clip while <see cref="ActionClip"/> is still it (the original runs <c>Task_OperateMachine</c> for them
    /// too); null: none. Derived, not hashed.
    /// </summary>
    public WorkEvents? ActionWork { get; set; }

    /// <summary>
    /// The replan bit (<see cref="DecisionSystem.Request(CharacterCold)"/>): set by a replan trigger, consumed by the decision step. Player
    /// characters, and NPCs while they hold an order; not saved (a load sets it); hashed while set.
    /// </summary>
    public bool Replan
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            Mark(ColdColumn.OffTurn);
        }
    }

    /// <summary>
    /// An NPC's front order runs (the decision step's source 1 won, docs/simulation.md "Order queue"): its AI and the engine's reactions and duties
    /// leave it alone (<see cref="DecisionSystem.Ordered"/>). Set and cleared by the decision step and <see cref="PlayerOrders.Give"/> (serial
    /// phases); never set for a character the step decides. Not saved; hashed while set.
    /// </summary>
    public bool OrderWins
    {
        get;
        internal set
        {
            if (field == value) return;
            field = value;
            Mark(ColdColumn.Order);
        }
    }

    /// <summary>
    /// The routine (wander or follow its leader) an NPC its AI does not fully run had when an order took it, taken up again once its order no
    /// longer holds it (<see cref="DecisionSystem.Hold"/>); <see cref="CharacterTask.Idle"/>: none. Serial phases; not saved; hashed while set.
    /// </summary>
    public CharacterTask OrderRoutine
    {
        get;
        internal set
        {
            if (field == value) return;
            field = value;
            Mark(ColdColumn.Order);
        }
    }

    /// <summary>
    /// The receiver's second list (<c>+0x70</c>, count <c>+0x78</c>; docs/game/ai-tasks.md "Precedence" source 3): orders the chooser scores after
    /// its committed stop and before the urgent job pass (<see cref="Ladder"/>; the serial look scores each, the serial pass starts the pick). The
    /// queue loader <c>FUN_1405092d0</c> fills it from a saved order queue (<see cref="Saving.OrderSave.Restore"/>); entries are never popped by
    /// completion (a done one is skipped) nor for a hand that names nothing, and leave only by the clears (<c>FUN_1405074a0</c>,
    /// <c>FUN_140507530</c>) and the remove by type (<c>FUN_140507090</c>). Serial phases write it;
    /// hashed while not empty; not saved (the original's writer saves the order queue only).
    /// </summary>
    public List<OrderEntry> SecondList { get; } = [];

    /// <summary>
    /// The queued orders a load read (<see cref="Saving.OrderSave"/>), until the decision step puts them in the <see cref="SecondList"/>
    /// (<see cref="Saving.OrderSave.Restore"/>); null: none. Hashed by count while set.
    /// </summary>
    public IReadOnlyList<Saving.SavedOrder>? SavedOrders { get; set; }

    /// <summary>
    /// The last decision (<see cref="DecisionSystem.Tracing"/> on; null otherwise). Display only: not saved or hashed.
    /// </summary>
    public DecisionTrace? Decision { get; set; }

    /// <summary>
    /// Debug builds: the table tick (<see cref="CharacterTable.Ticks"/>) and the task the start path last set (<see cref="TaskStart.CheckStarts"/>);
    /// not hashed.
    /// </summary>
    internal long TaskSetTick = -1;
    /// <summary>
    /// The task the start path last set (see <see cref="TaskSetTick"/>).
    /// </summary>
    internal byte TaskSet;

    /// <summary>
    /// The table boundary (<see cref="CharacterTable.Ticks"/>, a paused step counting) of the last end through <see cref="TaskStart.End"/>, and its
    /// reason (<see cref="Ended"/>): the action log's (<see cref="ActionLog"/>). Not saved or hashed.
    /// </summary>
    internal long EndedTick = -1;
    /// <summary>
    /// Why the task ended at <see cref="EndedTick"/>.
    /// </summary>
    internal TaskEnd Ended;
}

/// <summary>
/// The characters of a world: <see cref="CharacterHot"/> structs in two dense arrays, <see cref="Previous"/> (the last tick's
/// result, which every phase reads, other characters' included) and <see cref="Next"/> (the tick being computed, where a phase
/// writes only its own characters), plus a <see cref="CharacterCold"/> object per slot. A tick starts with <see cref="BeginTick"/>
/// (Next becomes a copy of Previous) and ends with <see cref="EndTick"/> (the two swap). Slots are reused, the most recently freed
/// first, with the generation raised; spawning and removing happen only in the serial phases, in the order the commit sorts them,
/// which is what keeps slot assignment independent of the thread count.
/// </summary>
public sealed class CharacterTable
{
    /// <summary>
    /// The last tick's state, by slot (see <see cref="Previous"/>).
    /// </summary>
    CharacterHot[] _previous;
    /// <summary>
    /// The state being computed, by slot (see <see cref="Next"/>).
    /// </summary>
    CharacterHot[] _next;
    /// <summary>
    /// The cold half of each slot (null: free).
    /// </summary>
    CharacterCold?[] _cold;
    /// <summary>
    /// The freed slots, the most recently freed on top.
    /// </summary>
    readonly Stack<int> _free = [];
    /// <summary>
    /// The slots ever used (see <see cref="HighWater"/>).
    /// </summary>
    int _highWater;
    /// <summary>
    /// Whether a tick is under way (between <see cref="BeginTick"/> and <see cref="EndTick"/>): a change outside one goes to the last tick's
    /// state too.
    /// </summary>
    bool _inTick;
    /// <summary>
    /// Where in a tick the table is (see <see cref="Phase"/>).
    /// </summary>
    TablePhase _phase = TablePhase.Outside;
    /// <summary>
    /// The characters in the table that have a lasting id, by that id (<see cref="LastingIds"/>); null until one has.
    /// </summary>
    Dictionary<LastingId, CharacterId>? _lasting;
    /// <summary>
    /// The slots suspended for the tick (<see cref="Suspend"/>), until <see cref="Resume"/>.
    /// </summary>
    readonly HashSet<int> _suspended = [];

    /// <summary>
    /// Limbs cut off in the tick (the character's slot, the limb slot 0 to 3, whether the limb's item drops): the population system rebuilds the
    /// look and drops the severed limb between ticks. An eaten limb leaves no item (<c>FUN_140650370</c> severs with the item flag 0).
    /// </summary>
    public System.Collections.Concurrent.ConcurrentQueue<(int Character, int Limb, bool Drops)> LimbsChanged { get; } = new();

    /// <summary>
    /// A table with room for <paramref name="capacity"/> slots (it grows when they are used up).
    /// </summary>
    public CharacterTable(int capacity = 256)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        _previous = new CharacterHot[capacity];
        _next = new CharacterHot[capacity];
        _cold = new CharacterCold?[capacity];
        _columns.Resize(capacity);
        _coldColumns.Resize(capacity);
    }

    /// <summary>
    /// Slots ever used: every character is in 0..HighWater-1.
    /// </summary>
    public int HighWater => _highWater;

    /// <summary>
    /// The world's watch on characters entering and leaving the table, set only while a code mod's hook needs it (<see cref="CharacterWatch"/>);
    /// null otherwise.
    /// </summary>
    internal CharacterWatch? Watch { get; set; }

    /// <summary>
    /// Characters alive.
    /// </summary>
    public int Count => _highWater - _free.Count;

    /// <summary>
    /// The characters ever added: a pass waiting for a character to appear runs again only when this has changed.
    /// </summary>
    public long Spawns { get; private set; }

    /// <summary>
    /// <see cref="SavedSlots"/> as last made, with the <see cref="Spawns"/> it was made at.
    /// </summary>
    (long Spawns, Dictionary<Data.Save.Hand, int> Slots)? _savedSlots;

    /// <summary>
    /// The first slot of each saved handle the living characters came with (<see cref="CharacterCold.Save"/>), made again after a spawn. A
    /// character in it may be gone since, so the reader checks the slot. Serial phases.
    /// </summary>
    internal IReadOnlyDictionary<Data.Save.Hand, int> SavedSlots()
    {
        if (_savedSlots is { } made && made.Spawns == Spawns) return made.Slots;

        var slots = new Dictionary<Data.Save.Hand, int>();
        for (int s = 0; s < HighWater; s++)
            if (_next[s].Alive && _cold[s]?.Save?.Source is { } source) slots.TryAdd(source.Handle, s);

        _savedSlots = (Spawns, slots);
        return slots;
    }

    /// <summary>
    /// The characters ever removed: a pass pruning stale character references runs again only when this has changed.
    /// </summary>
    public long Removals { get; private set; }

    /// <summary>
    /// Monotonic counter incremented on every <see cref="Spawn"/>, <see cref="Remove"/>, <see cref="Suspend"/>, and <see cref="Resume"/> so
    /// systems can skip slot-generation sync passes on quiet ticks.
    /// </summary>
    internal long LifecycleVersion { get; private set; }

    /// <summary>
    /// Monotonic counter incremented on every <see cref="Place"/> call so post-movement neighbour grids know when a teleport occurred.
    /// </summary>
    internal long PlaceVersion { get; private set; }

    /// <summary>
    /// Monotonic counter incremented when any bound character's squad, faction, player flag, or table membership changes.
    /// </summary>
    internal long SquadVersion { get; private set; }

    /// <summary>
    /// Player slot membership or faction changed, including a player leaving a slot reused by an NPC.
    /// </summary>
    internal long PlayerVersion { get; private set; }

    /// <summary>
    /// Monotonic counter incremented whenever a bound character becomes dead.
    /// </summary>
    internal long Deaths => _coldColumns.Deaths;

    /// <summary>
    /// Advances <see cref="SquadVersion"/>.
    /// </summary>
    internal void BumpSquadVersion(bool players = false)
    {
        SquadVersion++;
        if (players) PlayerVersion++;
    }

    /// <summary>
    /// Highest <c>Race.VisionRangeMult</c> observed among characters in this table (at least 1), bounding witness neighbour grid queries.
    /// </summary>
    internal float MaxVisionRangeMult { get; private set; } = 1;

    /// <summary>
    /// Live slave slots indexed by <see cref="CharacterCold.SlaveMaster"/> squad id.
    /// </summary>
    readonly Dictionary<int, List<int>> _slavesByMaster = [];

    /// <summary>
    /// Bound slots indexed by <see cref="CharacterCold.SpeedGroup"/> id.
    /// </summary>
    readonly Dictionary<int, List<int>> _speedGroups = [];

    /// <summary>
    /// Empty list returned by index lookups when no slots match.
    /// </summary>
    static readonly IReadOnlyList<int> EmptySlots = [];

    /// <summary>
    /// Updates <see cref="MaxVisionRangeMult"/> from <paramref name="race"/>.
    /// </summary>
    internal void NoteVisionRange(Meitou.Data.Gameplay.Bodies.RaceData? race)
    {
        if (race is not null && race.VisionRangeMult > MaxVisionRangeMult) MaxVisionRangeMult = race.VisionRangeMult;
    }

    /// <summary>
    /// Registers <paramref name="slot"/> under <paramref name="master"/> in <see cref="_slavesByMaster"/>.
    /// </summary>
    internal void AddSlaveMaster(int master, int slot)
    {
        if (!_slavesByMaster.TryGetValue(master, out var list)) _slavesByMaster[master] = list = [];
        list.Add(slot);
    }

    /// <summary>
    /// Unregisters <paramref name="slot"/> from <paramref name="master"/> in <see cref="_slavesByMaster"/>.
    /// </summary>
    internal void RemoveSlaveMaster(int master, int slot)
    {
        if (!_slavesByMaster.TryGetValue(master, out var list)) return;
        list.Remove(slot);
        if (list.Count == 0) _slavesByMaster.Remove(master);
    }

    /// <summary>
    /// Returns the slots whose <see cref="CharacterCold.SlaveMaster"/> currently equals <paramref name="master"/>.
    /// </summary>
    internal IReadOnlyList<int> SlavesOf(int master) =>
        _slavesByMaster.TryGetValue(master, out var list) ? list : EmptySlots;

    /// <summary>
    /// Registers <paramref name="slot"/> under <paramref name="group"/> in <see cref="_speedGroups"/>.
    /// </summary>
    internal void AddSpeedGroup(int group, int slot)
    {
        if (!_speedGroups.TryGetValue(group, out var list)) _speedGroups[group] = list = [];
        list.Add(slot);
    }

    /// <summary>
    /// Unregisters <paramref name="slot"/> from <paramref name="group"/> in <see cref="_speedGroups"/>.
    /// </summary>
    internal void RemoveSpeedGroup(int group, int slot)
    {
        if (!_speedGroups.TryGetValue(group, out var list)) return;
        list.Remove(slot);
        if (list.Count == 0) _speedGroups.Remove(group);
    }

    /// <summary>
    /// Returns how many slots alive in <see cref="Previous"/> belong to speed group <paramref name="group"/>.
    /// </summary>
    internal int CountPreviousSpeedGroup(int group)
    {
        if (!_speedGroups.TryGetValue(group, out var list)) return 0;

        int count = 0;
        for (int i = 0; i < list.Count; i++)
        {
            int s = list[i];
            if (s < _highWater && _previous[s].Alive) count++;
        }

        return count;
    }

    /// <summary>
    /// The last tick's state of the slots 0..HighWater-1, writable only in serial <see cref="WorldShift"/>.
    /// </summary>
    internal Span<CharacterHot> PreviousMutable => _previous.AsSpan(0, _highWater);

    /// <summary>
    /// Refreshes gathered <see cref="HotColumns"/> and invalidates cached placement stamps after <see cref="WorldShift"/>
    /// updates <see cref="PreviousMutable"/>.
    /// </summary>
    internal void NoteWorldShifted()
    {
        if (_inTick) _columns.Gather(Previous);
        PlaceVersion++;
    }

    /// <summary>
    /// The last tick's state of the slots 0..HighWater-1.
    /// </summary>
    public ReadOnlySpan<CharacterHot> Previous => _previous.AsSpan(0, _highWater);

    /// <summary>
    /// The state being computed, same slots. A phase writes only the slots of its own partition.
    /// </summary>
    public Span<CharacterHot> Next => _next.AsSpan(0, _highWater);

    /// <summary>
    /// The cold half of the character in <paramref name="slot"/> (null: free).
    /// </summary>
    public CharacterCold? Cold(int slot) => _cold[slot];

    #region Columns

    /// <summary>
    /// The last tick's positions and activity flags as columns (<see cref="HotColumns"/>).
    /// </summary>
    readonly HotColumns _columns = new();

    /// <summary>
    /// The values of the cold records the sweeps test first, as columns (<see cref="ColdColumns"/>).
    /// </summary>
    readonly ColdColumns _coldColumns = new();

    /// <summary>
    /// The X of each slot's position in <see cref="Previous"/>, inside a tick (<see cref="HotColumns"/>).
    /// </summary>
    internal ReadOnlySpan<float> PreviousX => _columns.X.AsSpan(0, _highWater);

    /// <summary>
    /// The Y of each slot's position in <see cref="Previous"/>, inside a tick.
    /// </summary>
    internal ReadOnlySpan<float> PreviousY => _columns.Y.AsSpan(0, _highWater);

    /// <summary>
    /// The Z of each slot's position in <see cref="Previous"/>, inside a tick.
    /// </summary>
    internal ReadOnlySpan<float> PreviousZ => _columns.Z.AsSpan(0, _highWater);

    /// <summary>
    /// Each slot's <see cref="CharacterHot.Alive"/> in <see cref="Previous"/> as 1 or 0, inside a tick.
    /// </summary>
    internal ReadOnlySpan<byte> PreviousAlive => _columns.Alive.AsSpan(0, _highWater);

    /// <summary>
    /// Each slot's <see cref="CharacterHot.Dormant"/> in <see cref="Previous"/> as 1 or 0, inside a tick.
    /// </summary>
    internal ReadOnlySpan<byte> PreviousDormant => _columns.Dormant.AsSpan(0, _highWater);

    /// <summary>
    /// Each slot's <see cref="CharacterHot.Task"/> in <see cref="Next"/> (<see cref="HotColumns.DeadTask"/> when dead/suspended).
    /// </summary>
    internal ReadOnlySpan<byte> NextTaskColumn => _columns.NextTask.AsSpan(0, _highWater);

    /// <summary>
    /// Each slot's <see cref="CharacterCold.Faction"/> (-1 for free slots).
    /// </summary>
    internal ReadOnlySpan<int> FactionColumn => _coldColumns.Faction.AsSpan(0, _highWater);

    /// <summary>
    /// Each slot's <see cref="CharacterCold.SquadId"/> (-1 for free or squadless slots).
    /// </summary>
    internal ReadOnlySpan<int> SquadColumn => _coldColumns.Squad.AsSpan(0, _highWater);

    /// <summary>
    /// Writes <paramref name="task"/> into <see cref="Next"/>[slot].Task and mirrors it into <see cref="NextTaskColumn"/>.
    /// </summary>
    internal void SetTask(int slot, CharacterTask task) => SetTask(slot, (byte)task);

    /// <summary>
    /// Writes <paramref name="task"/> into <see cref="Next"/>[slot].Task and mirrors it into <see cref="NextTaskColumn"/>.
    /// </summary>
    internal void SetTask(int slot, byte task)
    {
        _next[slot].Task = task;
        _columns.NextTask[slot] = _next[slot].Alive ? task : HotColumns.DeadTask;
        _coldColumns.SetByte(ColdColumn.FollowMeDirty, slot, 1);
    }

    /// <summary>
    /// Synchronizes <see cref="NextTaskColumn"/> for <paramref name="slot"/> from <see cref="Next"/>.
    /// </summary>
    internal void SyncTask(int slot) => _columns.NextTask[slot] = _next[slot].Alive ? _next[slot].Task : HotColumns.DeadTask;

    /// <summary>
    /// Each slot's byte of <paramref name="column"/>, now (<see cref="ColdColumns"/>: the cold record's value; 0 for a free slot).
    /// </summary>
    internal ReadOnlySpan<byte> ColumnOf(ColdColumn column) => _coldColumns.Of(column).AsSpan(0, _highWater);

    /// <summary>
    /// Clears a single slot's byte in <paramref name="column"/> to 0.
    /// </summary>
    internal void ClearColumnByte(ColdColumn column, int slot) => _coldColumns.SetByte(column, slot, 0);

    /// <summary>
    /// Sets a single slot's byte in <paramref name="column"/> to <paramref name="value"/>.
    /// </summary>
    internal void SetColumnByte(ColdColumn column, int slot, byte value) => _coldColumns.SetByte(column, slot, value);

    /// <summary>
    /// Whether <paramref name="slot"/>'s byte of <paramref name="column"/> is set: for a flag, whether <c>Cold(slot) is { flag: true }</c>.
    /// </summary>
    internal bool Has(ColdColumn column, int slot) => _coldColumns.Of(column)[slot] != 0;

    /// <summary>
    /// The slots whose byte of <paramref name="column"/> is <paramref name="value"/> (1: a flag set), ascending, read as the walk goes
    /// (<see cref="ColdSlots"/>): a sweep that tests that value first visits only these, then tests the rest as before.
    /// </summary>
    internal ColdSlots Slots(ColdColumn column, byte value = 1) => new(this, column, value);

    /// <summary>
    /// The slots whose byte of <paramref name="column"/> has any bit of <paramref name="mask"/> set, ascending.
    /// </summary>
    internal ColdBitSlots AnyBitSlots(ColdColumn column, byte mask) => new(this, column, mask, 0, anyBit: true);

    /// <summary>
    /// The slots whose byte of <paramref name="column"/> satisfies <c>(b &amp; mask) == expected</c>, ascending.
    /// </summary>
    internal ColdBitSlots MaskSlots(ColdColumn column, byte mask, byte expected) => new(this, column, mask, expected, anyBit: false);

    /// <summary>
    /// The living slots whose <see cref="Next"/> task equals <paramref name="task"/>, ascending.
    /// </summary>
    internal TaskSlots TaskSlots(CharacterTask task) => new(this, (byte)task);

    /// <summary>
    /// The living slots whose <see cref="Next"/> task equals <paramref name="first"/> or <paramref name="second"/>, ascending.
    /// </summary>
    internal TwoTaskSlots TaskSlots(CharacterTask first, CharacterTask second) => new(this, (byte)first, (byte)second);

    #endregion

    /// <summary>
    /// The id of the character in <paramref name="slot"/> as of the last tick.
    /// </summary>
    public CharacterId IdOf(int slot) => new(slot, _previous[slot].Generation);

    /// <summary>
    /// The name of the character <paramref name="id"/> names, "" when it names none in the world (<see cref="TryResolveNext"/>).
    /// </summary>
    public string NameOf(CharacterId id) => TryResolveNext(id, out int slot) && Cold(slot) is { } cold ? cold.Name : "";

    /// <summary>
    /// The tooltip's robbed owner of a stolen item whose mark names <paramref name="owner"/>: its name, "" when it has left the world, null when the
    /// mark names no character (a building's owning faction; the tooltip then names the faction).
    /// </summary>
    public string? OwnerNameOf(CharacterId owner) => owner.IsNone ? null : NameOf(owner);

    /// <summary>
    /// Whether <paramref name="id"/> names a character alive as of the last tick.
    /// </summary>
    public bool IsAlive(CharacterId id) =>
        id.Slot >= 0 && id.Slot < _highWater && _previous[id.Slot].Alive && _previous[id.Slot].Generation == id.Generation;

    /// <summary>
    /// Finds the slot of <paramref name="id"/> in the state being computed (for the commit, which sees removals and spawns of this tick).
    /// </summary>
    public bool TryResolveNext(CharacterId id, out int slot)
    {
        slot = id.Slot;
        return slot >= 0 && slot < _highWater && _next[slot].Alive && _next[slot].Generation == id.Generation;
    }

    /// <summary>
    /// The character in the table that has lasting id <paramref name="id"/>; <see cref="CharacterId.None"/> when none has (never given, its squad
    /// out of the world, or removed).
    /// </summary>
    internal CharacterId FindLasting(LastingId id) =>
        _lasting is not null && _lasting.TryGetValue(id, out var found) && TryResolveNext(found, out int slot) && _cold[slot]?.LastingId == id
            ? found
            : CharacterId.None;

    /// <summary>
    /// Notes that the character <paramref name="character"/> has lasting id <paramref name="id"/> (its cold state holds it).
    /// </summary>
    internal void IndexLasting(LastingId id, CharacterId character) => (_lasting ??= [])[id] = character;

    /// <summary>
    /// How many characters in the table have a lasting id.
    /// </summary>
    internal int LastingCount => _lasting?.Count ?? 0;

    /// <summary>
    /// A save is under way (set by its capture, cleared when the next tick begins): no lasting id may be given (<see cref="LastingIds.GetOrGive"/>).
    /// </summary>
    internal bool SaveHold { get; set; }

    /// <summary>
    /// Where in a tick the table is: spawns and removals in the wrong phase throw.
    /// </summary>
    public TablePhase Phase
    {
        get => _phase;
        internal set => _phase = value;
    }

    /// <summary>
    /// The ticks begun (a paused interface step counts): the start path's debug stamp (<see cref="CharacterCold.TaskSetTick"/>).
    /// </summary>
    internal long Ticks { get; private set; }

    /// <summary>
    /// Sets the activity flag of a slot on the previous tick's state (<see cref="CharacterHot.Dormant"/>; serial phases).
    /// </summary>
    internal void SetDormant(int slot, bool dormant)
    {
        _previous[slot].Dormant = dormant;
        _columns.Dormant[slot] = dormant ? (byte)1 : (byte)0;
    }

    /// <summary>
    /// Excludes an occupied slot from scheduling, spatial queries and handle resolution without freeing it. BeginTick copies the mask into Next.
    /// </summary>
    internal void Suspend(int slot)
    {
        _previous[slot].Alive = false;
        _columns.Alive[slot] = 0;
        _columns.NextTask[slot] = HotColumns.DeadTask;
        _coldColumns.SetByte(ColdColumn.FollowMeDirty, slot, 1);
        _suspended.Add(slot);
        LifecycleVersion++;
    }

    /// <summary>
    /// Returns the original state before observers, squad maintenance, saves and snapshots see the table.
    /// </summary>
    internal void Resume(int slot)
    {
        _previous[slot].Alive = true;
        _columns.Alive[slot] = 1;
        _next[slot] = _previous[slot];
        _columns.NextTask[slot] = _next[slot].Task;
        _coldColumns.SetByte(ColdColumn.FollowMeDirty, slot, 1);
        _suspended.Remove(slot);
        _savedSlots = null;   // it was not alive when they were listed
        LifecycleVersion++;
    }

    /// <summary>
    /// <see cref="TryResolveNext"/>, a character suspended for the tick (<see cref="Suspend"/>) included: out of the world, yet still in the table,
    /// so its squad and the seats' selections keep it.
    /// </summary>
    internal bool TryResolveKept(CharacterId id, out int slot) =>
        TryResolveNext(id, out slot) || _suspended.Contains(slot) && _next[slot].Generation == id.Generation;

    /// <summary>
    /// Whether <paramref name="slot"/> holds a character in the world now or one suspended for the tick (<see cref="Suspend"/>).
    /// </summary>
    internal bool IsKept(int slot) => _next[slot].Alive || _suspended.Contains(slot);

    /// <summary>
    /// Starts a tick: the state being computed becomes a copy of the last one.
    /// </summary>
    internal void BeginTick()
    {
        Ticks++;
        SaveHold = false;
        Array.Copy(_previous, _next, _highWater);
        _columns.Gather(Previous);
        _inTick = true;
    }

    /// <summary>
    /// Ends a tick: the computed state becomes the last tick's.
    /// </summary>
    internal void EndTick()
    {
        (_previous, _next) = (_next, _previous);
        _inTick = false;
    }

    /// <summary>
    /// Copies <paramref name="slot"/> from the next buffer to the previous buffer: outside a tick for load-time adjustments before tick 1, in one
    /// for a character made in it, which has no last tick's state, that leaves in the same tick (<c>PopulationSystem.Unload</c>).
    /// </summary>
    internal void SyncPrevious(int slot) => _previous[slot] = _next[slot];

    /// <summary>
    /// Brings the state being computed level with the last tick's, at a tick boundary: until the next tick begins it is the state of the tick
    /// before, so <see cref="TryResolveNext"/> misses a character made in the last tick and finds one removed in it. A save calls it before it
    /// reads the world (<see cref="Saving.SaveCapture.BeginState"/>).
    /// </summary>
    internal void Settle()
    {
        if (_inTick) throw new InvalidOperationException("the table is settled at a tick boundary only");

        Array.Copy(_previous, _next, _highWater);
    }

    /// <summary>
    /// Adds a character; call only from the serial phases (inputs, commit, slow world) or before the first tick. The slot is the
    /// most recently freed one, else a new one. The generation and <c>Alive</c> in <paramref name="state"/> are set here.
    /// </summary>
    public CharacterId Spawn(CharacterHot state, CharacterCold cold, long tick)
    {
        ArgumentNullException.ThrowIfNull(cold);
        if (_phase == TablePhase.Parallel) throw new InvalidOperationException("characters are spawned in the serial phases only");
        int slot;
        int generation;
        if (_free.Count > 0)
        {
            slot = _free.Pop();
            generation = _next[slot].Generation + 1;
        }
        else
        {
            slot = _highWater;
            if (slot == _previous.Length) Grow();
            _highWater++;
            generation = 0;
        }

        state.Alive = true;
        state.Generation = generation;

        // No goal yet is its own spot, not the world's origin: a follower waiting out its first think steers at its goal (MovementSystem), and walked
        // off towards (0, 0) and asked for a path there, a long route across the world (issue #124).
        if (state.Goal == Vector2.Zero) state.Goal = new Vector2(state.Position.X, state.Position.Z);
        cold.SpawnedTick = tick;
        cold.PortraitSerial ??= (uint)(Rng.Float(Rng.Mix(Rng.Key(new CharacterId(slot, generation)) ^ (ulong)tick * 0x9E3779B97F4A7C15UL)) * 4e9f);
        _next[slot] = state;
        _columns.NextTask[slot] = state.Task;

        // Outside a tick there is no "last tick" to keep apart from the new one.
        if (!_inTick) _previous[slot] = state;
        this._cold[slot] = cold;
        cold.Bind(this, _coldColumns, slot);
        Spawns++;
        LifecycleVersion++;
        BumpSquadVersion(players: cold.IsPlayer);
        var id = new CharacterId(slot, generation);
        cold.Id = id;
        if (!cold.LastingId.IsNone) IndexLasting(cold.LastingId, id);
        Watch?.Added(id, cold);
        return id;
    }

    /// <summary>
    /// The id the next <see cref="Spawn"/> will give (serial phases), so a character's seeded body can be made before it is added.
    /// </summary>
    public CharacterId PeekNextId() =>
        _free.Count > 0 ? new CharacterId(_free.Peek(), _next[_free.Peek()].Generation + 1) : new CharacterId(_highWater, 0);

    /// <summary>
    /// Whether it is safe to remove a character before the next phase reads the table.
    /// </summary>
    internal bool CanRemove => _phase is not (TablePhase.Parallel or TablePhase.Inputs or TablePhase.Schedule);

    /// <summary>
    /// Removes a character in the state being computed; false when <paramref name="id"/> is not alive there. Serial phases only.
    /// </summary>
    public bool Remove(CharacterId id)
    {
        if (!CanRemove)
            throw new InvalidOperationException("characters are removed in the commit or the slow world only (a phase reads them as alive)");

        if (!TryResolveNext(id, out int slot)) return false;
        if (Watch is { } watch)
        {
            watch.Removing(slot, _cold[slot]!);

            // A code mod's death observer told of this character that removed it itself (against its contract, and disabled for it): it is gone,
            // and freeing the slot again would hand it to two characters.
            if (!TryResolveNext(id, out _)) return true;
        }

        _next[slot].Alive = false;
        _columns.NextTask[slot] = HotColumns.DeadTask;
        if (!_inTick) _previous[slot].Alive = false;
        if (_cold[slot] is { LastingId.IsNone: false } lasting) _lasting?.Remove(lasting.LastingId);
        BumpSquadVersion(players: _cold[slot]!.IsPlayer);
        _cold[slot]!.Id = CharacterId.None;
        _cold[slot]!.Unbind(this, _coldColumns);
        _coldColumns.Clear(slot);
        _coldColumns.SetByte(ColdColumn.FollowMeDirty, slot, 1);
        _cold[slot] = null;
        _free.Push(slot);
        Removals++;
        LifecycleVersion++;
        return true;
    }

    /// <summary>
    /// Puts a character at <paramref name="position"/> facing <paramref name="yaw"/>, standing still with no path (a teleport: into a cage), its task
    /// <paramref name="task"/>. Serial phases or setup only; outside a tick both buffers are written, as <see cref="Spawn"/> does.
    /// </summary>
    public void Place(int slot, Vector3 position, float yaw, CharacterTask task = CharacterTask.Idle)
    {
        if (_phase == TablePhase.Parallel) throw new InvalidOperationException("characters are placed in the serial phases only");
        ref var n = ref _next[slot];
        n.Position = position;
        n.Yaw = yaw;
        n.Velocity = Vector3.Zero;
        n.Goal = new Vector2(position.X, position.Z);
        n.Flags = (ushort)(n.Flags & ~(ushort)MoveFlags.AnyPath);
        n.Task = (byte)task;
        n.TaskTime = 0;
        _columns.NextTask[slot] = n.Alive ? (byte)task : HotColumns.DeadTask;
        _coldColumns.SetByte(ColdColumn.FollowMeDirty, slot, 1);
        PlaceVersion++;
        if (!_inTick) _previous[slot] = n;
    }

    /// <summary>
    /// Doubles the table's room.
    /// </summary>
    void Grow()
    {
        int size = _previous.Length * 2;
        Array.Resize(ref _previous, size);
        Array.Resize(ref _next, size);
        Array.Resize(ref _cold, size);
        _columns.Resize(size);
        _coldColumns.Resize(size);
    }

    /// <summary>
    /// Adds the table's canonical state, in slot order, to <paramref name="hasher"/>: every slot's state, the free list in reuse order and the cold
    /// fields that matter.
    /// </summary>
    internal void Hash(ref StateHasher hasher)
    {
        hasher.Add(_highWater);
        for (int i = 0; i < _highWater; i++) HashSlot(ref hasher, i);

        hasher.Add(_free.Count);
        foreach (int slot in _free) hasher.Add(slot);
    }

    /// <summary>
    /// One slot's part of <see cref="Hash"/> hashed on its own, so two runs that differ can name the characters that do (<c>meitou-tools
    /// mod-check</c>).
    /// </summary>
    internal ulong SlotHash(int slot)
    {
        var h = new StateHasher();
        HashSlot(ref h, slot);
        return h.Value;
    }

    /// <summary>
    /// One slot's part of <see cref="Hash"/>: its hot state, then, while alive, its cold state in groups (the order is fixed: the golden hashes
    /// depend on it). The hot state is the last tick's, or during a tick the one being computed (<see cref="World.AfterPhase"/>).
    /// </summary>
    void HashSlot(ref StateHasher hasher, int i)
    {
        ref readonly var c = ref (_inTick ? _next : _previous)[i];
        hasher.Add(c.Alive);
        hasher.Add(c.Generation);
        if (!c.Alive) return;
        hasher.Add(c.Position);
        hasher.Add(c.Velocity);
        hasher.Add(c.Yaw);
        hasher.Add((int)c.Mode);
        hasher.Add((int)c.Flags);
        hasher.Add(c.Goal);
        hasher.Add(c.PathCursor);
        hasher.Add((int)c.Animation);
        hasher.Add(c.AnimationTime);
        hasher.Add(c.Health);
        hasher.Add((int)c.Task);
        hasher.Add(c.TaskTime);
        hasher.Add(c.MaxSpeed);
        hasher.Add(c.WalkSpeed);
        var k = _cold[i]!;
        var resume = k.Running is { } run && run.Runs((CharacterTask)c.Task) ? run.Resume : CharacterTask.Idle;
        HashColdFields(ref hasher, in c, k);
        HashStates(ref hasher, in c, k, resume);
        HashJobs(ref hasher, in c, k, resume);
    }

    /// <summary>
    /// A living slot's first cold group for <see cref="Hash"/>: faction, squad, role, getting up and the fields after them.
    /// </summary>
    void HashColdFields(ref StateHasher hasher, in CharacterHot c, CharacterCold k)
    {
        hasher.Add(k.Faction);
        if (k.JoinedWith is { } member) hasher.Add(Rng.StableHash(member));

        hasher.Add(k.SpawnedTick);
        hasher.Add(k.SquadId);
        hasher.Add(k.Role);
        hasher.Add(k.FollowPathTime);
        if (k.StandingUp) hasher.Add(0x5374556E);
        if (k.GetUpWait != Combat.GetUpWait.None) hasher.Add(0x47557700 + (int)k.GetUpWait);
        if (k.LeavingBed)
        {
            hasher.Add(0x4C766742);
            hasher.Add(k.BedExitDone);
        }

        if (c.Task == (byte)CharacterTask.Follow)
        {
            hasher.Add(k.FollowHeading);
            hasher.Add(k.FollowSpeed);
            hasher.Add(k.FollowDirect);
        }

        if (k.PaceCap is { } pace) hasher.Add(pace);
        if (k.SpeedCapsOrNull is { All.Count: > 0 } caps) caps.AddTo(ref hasher);
        hasher.Add(k.Path.Length);
        hasher.Add(k.PathRequest);
        hasher.Add(k.IsPlayer);
        k.OrderQueue.Hash(ref hasher);
        hasher.Add((int)k.DrawnWeapon | (k.FistsDrawn ? 1 << 16 : 0));   // WeaponKinds is 16 bits
        BodyHash.Add(ref hasher, k.Stats, k.Medical);
        if (k.Inventory is null) hasher.Add(-1); else k.Inventory.Hash(ref hasher);
        hasher.Add(k.DiedTick);
        if (k.DiedEarlierTicks != 0) hasher.Add(k.DiedEarlierTicks);
        if (k.HasFlies) hasher.Add(0x466C6965);
        HashCombatMotion(ref hasher, k);
        if (k.Animation is { } anim) anim.Hash(ref hasher); else hasher.Add(-1);
        hasher.Add(k.Name.Length);
    }

    /// <summary>
    /// The second list (<see cref="CharacterCold.SecondList"/>): its count, then each order's row, start, try, row run, planned entry (when one is
    /// recorded), spent mark, target, site, point and wait for its target in list order.
    /// </summary>
    static void HashSecondList(ref StateHasher hasher, List<OrderEntry> list)
    {
        hasher.Add(0x32644C73);   // "2dLs"
        hasher.Add(list.Count);
        foreach (var e in list)
        {
            hasher.Add((int)e.Row);
            hasher.Add(e.Started);
            hasher.Add(e.Tried);
            hasher.Add(e.RowRuns);
            if (e.Planned is { } planned) hasher.Add(PlayerOrders.PlannedKey(planned));
            hasher.Add(e.Spent);
            hasher.Add(e.Target);
            hasher.Add(e.Site is { } site ? Rng.StableHash(site) : 0UL);
            hasher.Add(e.Point);
            if (e.Awaits is not null) hasher.Add(0x41776169);   // "Awai": a loaded order waiting for its target
        }
    }

    /// <summary>
    /// Hashes the ignore map (<see cref="CharacterCold.Ignored"/>): its character entries, then its named ones (a door, cage, store or disposal a lost
    /// walk put there, a site or item no path reached), each kind only while one is there.
    /// </summary>
    static void HashIgnored(ref StateHasher hasher, List<(IgnoreKey Key, long Until)> failures)
    {
        if (failures.Exists(e => e.Key.Name is null))
        {
            hasher.Add(0x50464C53);
            foreach (var (key, until) in failures)
            {
                if (key.Name is not null) continue;

                hasher.Add(key.Id.Slot);
                hasher.Add(key.Id.Generation);
                hasher.Add(until);
            }
        }

        if (!failures.Exists(e => e.Key.Name is not null)) return;

        hasher.Add(0x49676E4E);   // "IgnN"
        foreach (var (key, until) in failures)
        {
            if (key.Name is null) continue;

            hasher.Add(Rng.StableHash(key.Name));
            hasher.Add(until);
        }
    }

    /// <summary>
    /// The fight and steering part of <see cref="HashColdFields"/>: in combat, the chase run, the steer or path chase, the failed targets, the
    /// steer and agent speeds (each only while set).
    /// </summary>
    static void HashCombatMotion(ref StateHasher hasher, CharacterCold k)
    {
        hasher.Add(k.InCombat);
        if (k.CombatRunning || k.TargetFleeingTime != 0)
        {
            hasher.Add(0x43527573);
            hasher.Add(k.CombatRunning);
            hasher.Add(k.TargetFleeingTime);
        }   // only while set, so worlds without fights hash as before
        if (k.Steer is { Active: true } steer) steer.Hash(ref hasher);
        else if (k.Steer is { ChaseTarget: >= 0 } chase)
        {
            hasher.Add(0x43686173);
            hasher.Add(chase.ChaseTarget);
            hasher.Add(chase.PathUntil);
        }   // a path chase, only while on one
        if (k.Steer is { Active: false, Margin: not 0 } rested)
        {
            hasher.Add(0x4D617267);
            hasher.Add(rested.Margin);
        }   // its next fight's band, only once it has fought
        if (k.Ignored is { Count: > 0 } failures) HashIgnored(ref hasher, failures);

        if (k.SteerSpeed != 0)
        {
            hasher.Add(0x53746572);
            hasher.Add(k.SteerSpeed);
        }

        if (k.AgentSpeed != 0)
        {
            hasher.Add(0x41676e74);
            hasher.Add(k.AgentSpeed);
        }
    }

    /// <summary>
    /// A living slot's state groups for <see cref="Hash"/>, one after the other (the order is fixed: the golden hashes depend on it).
    /// </summary>
    void HashStates(ref StateHasher hasher, in CharacterHot c, CharacterCold k, CharacterTask resume)
    {
        HashFirstAid(ref hasher, in c, k, resume);
        HashCarrying(ref hasher, in c, k, resume);
        HashOrdersAndAi(ref hasher, k);
        HashBeds(ref hasher, k);
        HashLocks(ref hasher, k);
        HashLockTools(ref hasher, k);
        HashSites(ref hasher, k, resume);
    }

    /// <summary>
    /// The treatment, flight and stealth group of <see cref="HashStates"/>.
    /// </summary>
    void HashFirstAid(ref StateHasher hasher, in CharacterHot c, CharacterCold k, CharacterTask resume)
    {
        // First aid state adds to the hash only while it is set, so worlds that never use it hash as before.
        if (c.Task == (byte)CharacterTask.Treat)
        {
            hasher.Add(k.TreatTarget);
            hasher.Add((int)resume);
            if (k.TreatSplint) hasher.Add(0x53706C74);
        }

        if (k.Fleeing) hasher.Add(k.FleesAlone ? 0x466C6566 : 0x466C6565);   // only while set, so worlds without fleeing hash as before
        if (k.StealthExposureTick != long.MinValue)
        {
            hasher.Add((int)k.StealthExposure);
            hasher.Add(k.StealthExposureTick);
        }   // likewise, once a sneaker was exposed
        if (k.StealthFactor != 1 || k.HearingXp != 0)
        {
            hasher.Add(0x48724558);
            hasher.Add(k.StealthFactor);
            hasher.Add(k.HearingXp);
        }   // likewise, once a listener's hearing check gave it stealth XP
    }

    /// <summary>
    /// The carrying and carried group of <see cref="HashStates"/>.
    /// </summary>
    void HashCarrying(ref StateHasher hasher, in CharacterHot c, CharacterCold k, CharacterTask resume)
    {
        // Carrying, looting and the rescue job add to the hash only while set, so worlds without them hash as before.
        if (!k.Carrying.IsNone)
        {
            hasher.Add(0x43617272);
            hasher.Add(k.Carrying);
        }

        if (!k.CarriedBy.IsNone)
        {
            hasher.Add(0x42726E65);
            hasher.Add(k.CarriedBy);
        }

        if (k.CarriedAwake) hasher.Add(0x4177616B);
        if (k.CarriedByConsent) hasher.Add(0x436F6E73);
        if (c.Task is (byte)CharacterTask.PickUp or (byte)CharacterTask.PutDown or (byte)CharacterTask.Loot or (byte)CharacterTask.StealthKo)
        {
            hasher.Add(k.CarryTarget);
            hasher.Add(k.LiftTime);
            hasher.Add((int)resume);
            if (c.Task == (byte)CharacterTask.StealthKo) hasher.Add(k.KnockoutHeard);
            if (k.Kidnapping) hasher.Add(0x4B69646E);
            if (k.Snatching) hasher.Add(0x536E6174);
            if (k.AdminLift) hasher.Add(0x41646D4C);
            if (k.ConsentedLift) hasher.Add(0x436F6E4C);
            if (k.Foraging) hasher.Add(0x466F7267);
            if (k.LootFlags != 0) hasher.Add(0x4C6F6F74 ^ (int)k.LootFlags);
            if ((k.LootFlags & Carrying.LootStart.OpensWindow) != 0) hasher.Add(k.LootSeat);
        }
    }

    /// <summary>
    /// The orders, speeds and AI group of <see cref="HashStates"/>.
    /// </summary>
    void HashOrdersAndAi(ref StateHasher hasher, CharacterCold k)
    {
        // Orders add to the hash only while set, so worlds without them hash as before.
        if (k.Orders != CharacterOrders.None)
        {
            hasher.Add(0x4F726473);
            hasher.Add((int)k.Orders);
        }

        if (k.RunSpeed != SpeedMode.Free)
        {
            hasher.Add(0x52756E53);
            hasher.Add((int)k.RunSpeed);
        }

        // Bounties and pending crimes add to the hash only while set, so worlds without crimes hash as before.
        k.Bounties?.Hash(ref hasher);
        k.Pending?.Hash(ref hasher);

        // The AI's decision and the trade hold add to the hash only while set, so worlds without AI packages hash as before.
        if (k.Ai is { } mind)
        {
            hasher.Add(0x41694D64);
            mind.Hash(ref hasher);
        }

        if (k.FedTo is { } fed) hasher.Add(fed);
        if (!k.FollowOrder.IsNone)
        {
            hasher.Add(0x466F6C77);
            hasher.Add(k.FollowOrder);
            if (k.Guarding) hasher.Add(0x47756172);
        }

        if (k.FollowResume) hasher.Add(0x46526573);
        if (k.Replan) hasher.Add(0x52706C6E);
        if (k.OrderWins) hasher.Add(0x4F57696E);
        if (k.PauseIgnoresCombat) hasher.Add(0x50496743);
        if (k.JobsWaitUntil != 0) hasher.Add(k.JobsWaitUntil);
        if (k.OrderRoutine != CharacterTask.Idle) hasher.Add(0x4F527400 | (int)k.OrderRoutine);
        if (k.SecondList.Count > 0) HashSecondList(ref hasher, k.SecondList);
        if (k.SavedOrders is { } waiting) hasher.Add(0x53764F72 + waiting.Count);   // "SvOr": only while a load's orders wait

        // a wake owed while carried; the rest is told from the medical state
        if ((k.BodyEvents & Combat.BodyEvents.Woke) != 0) hasher.Add(0x576F6B65);

        // the target of a running Shoot At (its queue entry alone is hashed the legacy way)
        if (Combat.ShootAt.TargetOf(k) is { IsNone: false } shootAt)
        {
            hasher.Add(0x54725467);
            hasher.Add(shootAt);
        }

        if (!k.Freeing.IsNone)
        {
            hasher.Add(0x46726565);
            hasher.Add(k.Freeing);
        }

        if (k.EnteringCage is { } entering)
        {
            hasher.Add(0x456E7472);
            hasher.Add(Rng.StableHash(entering));
        }   // only while set, so worlds without follow orders hash as before
        if (k.DialogueLocks is { Count: > 0 } locks)
        {
            hasher.Add(0x4C6F6B73);
            foreach (var (dialogue, locked) in locks)
            {
                hasher.Add(Rng.StableHash(dialogue));
                hasher.Add(locked);
            }
        }

        if (k.ClanDialogueLocks is { Count: > 0 } clanLocks)
        {
            hasher.Add(0x434C6F6B);
            foreach (var ((faction, dialogue), locked) in clanLocks)
            {
                hasher.Add(faction);
                hasher.Add(Rng.StableHash(dialogue));
                hasher.Add(locked);
            }
        }
    }

    /// <summary>
    /// The beds, cages and sentence group of <see cref="HashStates"/>.
    /// </summary>
    void HashBeds(ref StateHasher hasher, CharacterCold k)
    {
        // Beds, cages and sentences add to the hash only while set, so worlds without them hash as before.
        if (k.InSomething != Locks.HeldState.None)
        {
            hasher.Add(0x496E536D);
            hasher.Add((int)k.InSomething);
            hasher.Add(k.InWhat is { } w ? Rng.StableHash(w) : 0UL);
        }

        if (k.SentenceStart > 0 || k.SentenceLength > 0)
        {
            hasher.Add(k.SentenceStart);
            hasher.Add(k.SentenceLength);
        }
    }

    /// <summary>
    /// The wanted, recognition and lock group of <see cref="HashStates"/>.
    /// </summary>
    void HashLocks(ref StateHasher hasher, CharacterCold k)
    {
        // The arrest state adds to the hash only while set, so worlds without it hash as before.
        if (k.RecentlyWanted > 0)
        {
            hasher.Add(0x52576E74);
            hasher.Add(k.RecentlyWanted);
        }

        if (k.Recognition > 0)
        {
            hasher.Add(0x5265636F);
            hasher.Add(k.Recognition);
        }

        if (k.DisguiseLevel > 0)
        {
            hasher.Add(0x44697367);
            hasher.Add(k.DisguiseLevel);
            hasher.Add(k.DisguiseFaction);
        }

        if (k.Escaped) hasher.Add(0x45736361);
        if (k.Kidnapped) hasher.Add(0x4B64706E);
        if (k.FormerVendor) hasher.Add(0x46566E64);
        if (k.FormerUnique) hasher.Add(0x46556E71);
        k.Stripped?.AddTo(ref hasher);
        if (k.BarRecruitSince >= 0)
        {
            hasher.Add(0x42617252);
            hasher.Add(k.BarRecruitSince);
        }
        if (k.KidnapVictim) hasher.Add(0x4B696476);
        if (k.Freed) hasher.Add(0x46726564);
        if (k.SlaveLetOut) hasher.Add(0x534C4F74);
        if (k.AccessPassUntil > 0)
        {
            hasher.Add(0x50617373);
            hasher.Add(k.AccessPassUntil);
        }
        if (k.Ordered) hasher.Add(0x4F72646E);
        if (k.SlaveState != 0)
        {
            hasher.Add(0x536C7653);
            hasher.Add(k.SlaveState);
            hasher.Add(k.SlaveOwner);
            if (!k.SlaveOwnerCharacter.IsNone) hasher.Add(k.SlaveOwnerCharacter);
            if (k.SlaveState > 1) hasher.Add(k.SlaveSince);
        }

        if (!k.DefeatedBy.IsNone)
        {
            hasher.Add(0x44656662);
            hasher.Add(k.DefeatedBy);
        }

        if (k.MasterLostTick >= 0) hasher.Add(k.MasterLostTick);

        if (k.Shaved) hasher.Add(0x53686176);
        if (k.HiddenSlotsSorted.Length > 0)
        {
            hasher.Add(0x48696453);
            foreach (string section in k.HiddenSlotsSorted)
                hasher.Add(Rng.StableHash(section));
        }

        if (k.HeadgearHair != HeadgearHairMode.Default)
        {
            hasher.Add(0x48644872);
            hasher.Add((int)k.HeadgearHair);
        }
        if (k.Crouched) hasher.Add(0x43726F63);
        if (k.PickingLock is { } pick)
        {
            hasher.Add(0x5069636B);
            hasher.Add(Rng.StableHash(pick));
        }
    }

    /// <summary>
    /// The lock forcing and bashing group of <see cref="HashStates"/>.
    /// </summary>
    void HashLockTools(ref StateHasher hasher, CharacterCold k)
    {
        if (k.Bashing is { } bash)
        {
            hasher.Add(0x42617368);
            hasher.Add(Rng.StableHash(bash));
            hasher.Add(k.BashTime);
            if (k.BashOrdered) hasher.Add(0x4F726473);
            if (k.BashWall) hasher.Add(0x57616C6C);
            if (k.BashErrand) hasher.Add(0x45727264);
            if (k.DoorWay is { } way)
            {
                hasher.Add(way.Goal.X);
                hasher.Add(way.Goal.Y);
                hasher.Add((int)way.Mode);
                if (k.DoorSpot is { } spot)
                {
                    hasher.Add(spot.X);
                    hasher.Add(spot.Y);
                    hasher.Add(spot.Z);
                }

                hasher.Add((int)k.DoorWayHold.By);
                if (Locks.LockSystem.SameWalk(k.Running, k.DoorWayHold.Walk)) hasher.Add(0x57616C6B);
            }
        }

        if (k.ForcingLock is { } force)
        {
            hasher.Add(0x466F7263);
            hasher.Add(Rng.StableHash(force));
            hasher.Add((int)k.Force);
        }

        if (k.DoorWalk is { } doorWalk)
        {
            hasher.Add(0x446F6F57);
            hasher.Add(Rng.StableHash(doorWalk));
        }

        if (k.DoorJob is { } doorJob)
        {
            hasher.Add(0x446F724A);
            hasher.Add(Rng.StableHash(doorJob.Door));
            hasher.Add(doorJob.Lock);
            hasher.Add(doorJob.Work);
        }

        if (k.Shackles is { } job)
        {
            hasher.Add(0x5368636B);
            hasher.Add(Rng.Key(job.Wearer));
            hasher.Add((int)job.Work);
        }

        if (k.PickingUpItem is { } taking)
        {
            hasher.Add(0x54616B65);
            hasher.Add(taking);
        }

        if (k.FetchingFood) hasher.Add(0x46657463);

        if (k.Mouth is { } mouth)
        {
            hasher.Add(0x4D6F7574);
            hasher.Add(Rng.StableHash(mouth.Record));
            hasher.Add(k.MouthSinceTick);
        }
    }

    /// <summary>
    /// The build and fetch site group of <see cref="HashStates"/>.
    /// </summary>
    void HashSites(ref StateHasher hasher, CharacterCold k, CharacterTask resume)
    {
        // A builder's site, bar and the task it goes back to add to the hash only while it works one, so worlds without sites hash as before.
        if (k.BuildSite is { } site)
        {
            hasher.Add(0x4275696C);
            hasher.Add(Rng.StableHash(site));
            hasher.Add(k.BuildBar);
            hasher.Add((int)resume);
            if (k.FetchRecord is { } fetch)
            {
                hasher.Add(0x46657463);
                hasher.Add(Rng.StableHash(fetch));
                hasher.Add(Rng.StableHash(k.FetchSite ?? ""));
                hasher.Add(k.FetchItem ?? 0);
            }
        }

        if (k.OperateSite is { } machine)
        {
            hasher.Add(0x4F706572);
            hasher.Add(Rng.StableHash(machine));
        }

        if (k.ImplicitCommitUntil != 0)
        {
            hasher.Add(0x42436F6D);
            hasher.Add(k.ImplicitCommitUntil);
        }

        if (k.ImplicitTaskUntil != 0)
        {
            hasher.Add(0x49547369);
            hasher.Add(k.ImplicitTaskUntil);
        }

        if (k.Prospecting is { } prospected)
        {
            hasher.Add(0x50726F73);
            hasher.Add(prospected);
        }

        if (k.HaulSite is { } haul)
        {
            hasher.Add(0x4861756C);
            hasher.Add(Rng.StableHash(haul));
            hasher.Add(Rng.StableHash(k.HaulFetch ?? ""));
        }

        if (k.HaulTo is { } haulTo) hasher.Add(Rng.StableHash(haulTo));
        if (k.HaulItem is { } haulItem) hasher.Add(haulItem);
        if (k.BackLoad is { } backLoad)
        {
            hasher.Add(Rng.StableHash(backLoad.Record));
            hasher.Add(backLoad.Row);
        }
    }

    /// <summary>
    /// A living slot's last group for <see cref="Hash"/>: its jobs (the running one, loot, pick-up and treatment).
    /// </summary>
    void HashJobs(ref StateHasher hasher, in CharacterHot c, CharacterCold k, CharacterTask resume)
    {
        var listJob = Production.PermaJobs.ListJob(k, (CharacterTask)c.Task);
        if (listJob is { Implicit: true })
        {
            hasher.Add(0x496D706C);
            hasher.Add((int)listJob.Row);
            hasher.Add((int)listJob.Resume);
        }

        // the job passes' mark, only while it runs
        if (k.Running is { Source: TaskSource.Job, Task: CharacterTask.Treat or CharacterTask.PickUp or CharacterTask.Loot } pass
            && pass.Runs((CharacterTask)c.Task))
        {
            hasher.Add(0x4A6F6254);
        }

        if (k.Jobs.Count > 0)
        {
            hasher.Add(0x4A6F6273);
            hasher.Add(listJob?.Job ?? -1);
            hasher.Add((int)resume);
            foreach (var perma in k.Jobs)
            {
                hasher.Add((int)perma.Type);
                hasher.Add(Rng.StableHash(perma.Site ?? ""));
                if (!perma.Character.IsNone) hasher.Add(perma.Character);
                if (perma.HaulReach is { } reach) hasher.Add(0x4A485200 + (int)reach);
            }
        }
    }
}

/// <summary>
/// Where in a tick the table is, so a spawn or removal in the wrong place fails loudly instead of corrupting a tick.
/// </summary>
public enum TablePhase
{
    /// <summary>
    /// Between ticks (setup): anything goes.
    /// </summary>
    Outside,
    /// <summary>
    /// Spawns allowed; removals not (the phases that follow read the character as alive).
    /// </summary>
    Inputs,
    /// <summary>
    /// The schedule: spawns allowed, removals not (as <see cref="Inputs"/>).
    /// </summary>
    Schedule,
    /// <summary>
    /// Think, move, act: no spawns or removals.
    /// </summary>
    Parallel,
    /// <summary>
    /// The commit: spawns and removals allowed.
    /// </summary>
    Commit,
    /// <summary>
    /// The slow world: spawns and removals allowed.
    /// </summary>
    SlowWorld,
}
