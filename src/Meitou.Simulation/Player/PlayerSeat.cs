using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Player;


/// <summary>
/// One human player at the world (docs/simulation.md "Players"): the faction they play, what they have selected and inspect, and their open windows
/// and held item. Selection is world state, changed by <see cref="SelectCommand"/>, so a scripted game of selects and orders replays the same.
/// </summary>
public sealed class PlayerSeat
{
    #region Seat

    /// <summary>
    /// The seat's number, its position in <see cref="PlayerRoster.Seats"/> (0: the local player of a single-player game).
    /// </summary>
    public int Id { get; }

    /// <summary>
    /// The single character this seat may create on joining a new clan, or the first character of this seat's cooperative creation.
    /// Consumed on confirmation and never restored from a save.
    /// </summary>
    internal CharacterId Starter { get; set; } = CharacterId.None;

    /// <summary>
    /// The characters spawned for this seat's cooperative creation while its editor is open (either the initial start's members or a joining
    /// cooperative player's own spawned squad(s)); null otherwise. Immutable array so <see cref="Publishing.SeatViewCache"/> reuses the same
    /// reference across publishes. Consumed on <see cref="Editing.FinishCreation"/> and never restored from a save.
    /// </summary>
    internal CharacterId[]? CreationMembers
    {
        get;
        set
        {
            field = value;
            if (value is null) SpawnTowns = null;
        }
    }

    /// <summary>
    /// The fixed offer for this creation, cleared with the starting squad.
    /// </summary>
    internal SpawnTowns? SpawnTowns { get; set; }

    /// <summary>
    /// True when this remote seat holds the initial starting squad's creation on a new cooperative server (<see cref="PlayerFaction.InCreation"/>).
    /// </summary>
    internal bool OwnsFactionCreation { get; set; }

    /// <summary>
    /// True when this remote seat was retired after its player abandoned character creation; ignored by seat counts and dissolution checks.
    /// </summary>
    internal bool Retired { get; set; }

    /// <summary>
    /// The faction the seat plays.
    /// </summary>
    public PlayerFaction Faction { get; internal set; }

    /// <summary>
    /// Last founding quote for this seat's build queue.
    /// </summary>
    internal Construction.OutpostQuote? OutpostQuote { get; set; }

    /// <summary>
    /// The opaque id of the player the seat was given to (<see cref="SeatJoinCommand.PlayerId"/>: on a server, its verified identity, docs/replication.md
    /// "Identity"); null for seat 0 and for a join that gave none. What the seat's faction is bound to. Not a secret: the seat views carry it to every client.
    /// </summary>
    public string? PlayerId { get; internal set; }

    /// <summary>
    /// The name the seat's player joined with last (<see cref="SeatJoinCommand.PlayerName"/>); null for seat 0 and for a join that gave none. Not
    /// part of the world save. A player keeps their seat and faction under another name. Dedicated servers reserve exact names in player history.
    /// </summary>
    public string? PlayerName { get; internal set; }

    /// <summary>
    /// How the seat is named to players (<see cref="NameOf"/>).
    /// </summary>
    public string Name => NameOf(PlayerName, Id);

    /// <summary>
    /// How a seat is named to players, in messages, name tags and lists: its player's name, else "Player" and its number.
    /// </summary>
    public static string NameOf(string? playerName, int seat) => playerName ?? Loc.Tr("Player {1}", seat);

    /// <summary>
    /// Admin cheat: hides this seat's player name from overhead nametags and co-selector labels, and its clan's name tags from other players
    /// (runtime-only, cleared on admin logout).
    /// </summary>
    public bool HideName { get; set; }

    /// <summary>
    /// Runtime-only receipt for the last arena request, delivered with the next private progression snapshot.
    /// </summary>
    internal int ArenaReply { get; set; }

    /// <summary>
    /// Server-published per-member progress.
    /// </summary>
    internal Progression.ProgressionView? Projects { get; set; }

    /// <summary>
    /// Admin cheat: allows this seat to select and issue orders to non-player characters, including hostile NPCs (runtime-only, cleared on admin
    /// logout).
    /// </summary>
    public bool ControlNpcs { get; set; }

    /// <summary>
    /// Temporary simulation hold while a returning client prepares the world view. Server tick thread only, never saved.
    /// </summary>
    internal JoinHold? LoadingView { get; set; }

    /// <summary>
    /// Whether this seat is waiting for its player to accept the server's join rules (<c>multiplayer/rules.txt</c>): keeps the seat away,
    /// departed characters out of the world, and any non-departed unattended characters held (<see cref="LoadingView"/>) until accepted. Server
    /// tick thread only, never saved.
    /// </summary>
    internal bool AwaitingRules { get; set; }

    /// <summary>
    /// Whether nobody holds the seat: on a server the replication hub sets it while no connection plays the seat (a client left; it is cleared when
    /// one takes the seat again), and a faction whose seats are all away sleeps as one with no seat does (<see cref="PlayerRoster.PresentSeatsOf"/>,
    /// docs/simulation.md "Server scaling"). Set by the network layer, any thread; not hashed and not saved. A seat starts present.
    /// </summary>
    public bool Away
    {
        get => Volatile.Read(ref _away);
        set => Volatile.Write(ref _away, value);
    }

    /// <summary>
    /// <see cref="Away"/>, read and written atomically.
    /// </summary>
    bool _away;

    /// <summary>
    /// A seat of <paramref name="faction"/> numbered <paramref name="id"/>.
    /// </summary>
    internal PlayerSeat(int id, PlayerFaction faction)
    {
        Id = id;
        Faction = faction;
    }

    /// <summary>
    /// Puts the seat on <paramref name="faction"/> (<see cref="PlayerRoster.MoveSeat"/>): what it had in hand of the old one is let go, its active squad
    /// is found again among the new faction's (<see cref="SquadManagement.KeepActive(World)"/>), and it selects nobody until the move names its
    /// characters.
    /// </summary>
    internal void Rehome(PlayerFaction faction)
    {
        OutpostQuote = null;
        Faction = faction;
        Projects = null;
        ArenaReply = 0;
        Starter = CharacterId.None;
        CreationMembers = null;
        OwnsFactionCreation = false;
        Squad = -1;
        Selection.Clear();
        Inspected = CharacterId.None;
        InventoryShown.Clear();
    }

    /// <summary>
    /// Whether the seat may order the character in <paramref name="id"/>'s slot: one of the faction's, in a squad its player may control
    /// (<see cref="FactionRoles.MayControl"/>; seat 0 is not asked: <see cref="PlayerRoster.Ordered"/>), or any non-player character while
    /// <see cref="ControlNpcs"/> is on.
    /// </summary>
    internal bool MayOrder(CharacterTable table, CharacterId id) =>
        Faction.Exists && id.Slot >= 0 && id.Slot < table.HighWater && table.Cold(id.Slot) is { } c
        && (c.IsPlayer ? c.Faction == Faction.Index && MayControl(c.SquadId) : ControlNpcs);

    /// <summary>
    /// Whether the seat's player may control the faction's squad <paramref name="squad"/> (<see cref="FactionRoles.MayControl"/>); seat 0, the host's
    /// and the world's own, always, but for a squad the host stepped back from as the faction's owner.
    /// </summary>
    internal bool MayControl(int squad) =>
        Id == 0 ? !Faction.Roles.SteppedBack(squad, MemberKey) : Faction.Roles.MayControl(squad, MemberKey);

    /// <summary>
    /// The prefix of the member key of a seat whose player has no id (<see cref="MemberKey"/>).
    /// </summary>
    internal const string SeatKeyPrefix = "#";

    /// <summary>
    /// What names the seat's player in its faction's roles (<see cref="FactionRoles"/>): its player id, else "#" and the seat's number (the host's
    /// seat 0 is "#0" in every game).
    /// </summary>
    public string MemberKey => PlayerId ?? (_numberKey ??= SeatKeyPrefix + Id.ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>
    /// The <see cref="MemberKey"/> of a player with no id, made once.
    /// </summary>
    string? _numberKey;

    #endregion

    #region Selection and inspection

    /// <summary>
    /// <see cref="Pointed"/> packed as generation and slot, read and written atomically.
    /// </summary>
    long _pointed = (long)CharacterId.None.Generation << 32 | (uint)CharacterId.None.Slot;

    /// <summary>
    /// The held Highlight key's outline radius before it became a setting; kept for built mods.
    /// </summary>
    [Obsolete("The radius is the player's setting now: read HighlightReach.")]
    public const float HighlightRadius = 500;

    /// <summary>
    /// The range and default of <see cref="HighlightReach"/> (Advanced settings; Meitou's default is twice the first 500).
    /// </summary>
    public const float MinHighlightReach = 250, MaxHighlightReach = 4000, DefaultHighlightReach = 1000;

    /// <summary>
    /// <see cref="HighlightReach"/>, read and written atomically.
    /// </summary>
    float _highlightReach = DefaultHighlightReach;

    /// <summary>
    /// <see cref="HighlightCentre"/>, boxed so it is replaced whole (null: none), read and written atomically.
    /// </summary>
    object? _highlightCentre;

    /// <summary>
    /// <see cref="ShownMachines"/>, replaced whole, read and written atomically.
    /// </summary>
    IReadOnlyList<string> _shownMachines = [];

    /// <summary>
    /// <see cref="ViewPosition"/>, replaced whole, read and written atomically.
    /// </summary>
    SeatView? _view;

    /// <summary>
    /// The selected characters, in the order they were selected.
    /// </summary>
    public List<CharacterId> Selection { get; } = [];

    /// <summary>
    /// The key the next new speed group gets (<see cref="CharacterCold.SpeedGroup"/>), counted on the first seat for every seat's groups
    /// (<see cref="TakeSpeedGroup"/>). Runtime only, like the groups: not saved and not hashed.
    /// </summary>
    public int NextSpeedGroup { get; set; }

    /// <summary>
    /// A speed group key no other group has, whichever seat's (a group's members all slow to its slowest, so two groups must not share a key). The
    /// seats share one counter: a key made from the seat's number went below 0, which means no group, from seat 128 on.
    /// </summary>
    internal int TakeSpeedGroup()
    {
        var counting = Faction.Roster?.Seats[0] ?? this;
        return counting.NextSpeedGroup++;
    }

    /// <summary>
    /// The active squad (the original's cached squad, <c>FUN_1407f5520</c>): the one the squad bar shows and recruits join. The start's squad at
    /// first; the squad tabs, Tab (<see cref="ActiveSquadCommand"/>) and selecting a character of another squad change it
    /// (<see cref="SquadManagement"/>).
    /// </summary>
    public int Squad { get; set; } = -1;

    /// <summary>
    /// Where the seat's player looks (null: nowhere known, as with no camera): on a dedicated server, within <see cref="World.NearRadius"/> of it
    /// characters step every tick (docs/simulation.md "Server scaling"). Set by the server's network layer, not by a command (any thread). An input like
    /// <see cref="World.ViewPosition"/>: not hashed and not saved.
    /// </summary>
    public System.Numerics.Vector3? ViewPosition
    {
        get => Volatile.Read(ref _view)?.At;
        set => Volatile.Write(ref _view, value is { } at ? new SeatView(at) : null);
    }

    /// <summary>
    /// A view position as one object, so a reader never sees half of a new one.
    /// </summary>
    sealed record SeatView(System.Numerics.Vector3 At);

    /// <summary>
    /// The character of another faction the HUD shows (<see cref="InspectCommand"/>), or <see cref="CharacterId.None"/>. Display only: not hashed and
    /// not saved.
    /// </summary>
    public CharacterId Inspected { get; set; } = CharacterId.None;

    /// <summary>
    /// The character under the mouse pointer (the one a right click and its menu act on), or <see cref="CharacterId.None"/>: the publish gives it the
    /// menu's figures (kidnap and knock-out chances, shackles), which it skips for the crowd. Set by the host as the pointer moves, not by a command
    /// (any thread). Display only: not hashed and not saved.
    /// </summary>
    public CharacterId Pointed
    {
        get
        {
            long v = Volatile.Read(ref _pointed);
            return new((int)v, (int)(v >> 32));
        }
        set => Volatile.Write(ref _pointed, (long)value.Generation << 32 | (uint)value.Slot);
    }

    /// <summary>
    /// The camera's focus while the Highlight key is held, null otherwise: the publish gives every NPC within <see cref="HighlightReach"/> of it the
    /// talk facts the pointer's colour reads, as it does for the pointed one. Set by the host each frame, not by a command (any thread); a change
    /// while paused publishes again. Display only: not hashed and not saved.
    /// </summary>
    public System.Numerics.Vector3? HighlightCentre
    {
        get => Volatile.Read(ref _highlightCentre) is System.Numerics.Vector3 centre ? centre : null;
        set => Volatile.Write(ref _highlightCentre, value is { } centre ? centre : null);
    }

    /// <summary>
    /// How far from <see cref="HighlightCentre"/> the held Highlight key outlines characters (the player's setting, clamped by
    /// <see cref="ClampHighlightReach"/>). Set by the host, not by a command (any thread). Display only: not hashed and not saved.
    /// </summary>
    public float HighlightReach
    {
        get => Volatile.Read(ref _highlightReach);
        set => Volatile.Write(ref _highlightReach, ClampHighlightReach(value));
    }

    /// <summary>
    /// A highlight reach inside <see cref="MinHighlightReach"/> … <see cref="MaxHighlightReach"/>; one that is not finite is the default.
    /// </summary>
    public static float ClampHighlightReach(float reach) =>
        float.IsFinite(reach) ? Math.Clamp(reach, MinHighlightReach, MaxHighlightReach) : DefaultHighlightReach;

    /// <summary>
    /// The sites of the machines whose windows the host shows: only their snapshots carry <see cref="Production.MachineSnapshot.Storage"/>'s items
    /// (docs/simulation.md "Snapshots"). Set by the host, a new list on each change, not by a command (any thread); a change while paused publishes
    /// again. Display only: not hashed and not saved.
    /// </summary>
    public IReadOnlyList<string> ShownMachines
    {
        get => Volatile.Read(ref _shownMachines);
        set => Volatile.Write(ref _shownMachines, value);
    }

    /// <summary>
    /// The instance id of the building the HUD shows (<see cref="InspectBuildingCommand"/>), or null. Display only: not hashed and not saved.
    /// </summary>
    public string? InspectedBuilding { get; set; }

    /// <summary>
    /// The panels a server last made of <see cref="InspectedBuilding"/> (<see cref="World.PanelsOf"/>); null before the first. Display only: not
    /// hashed and not saved.
    /// </summary>
    internal Publishing.InspectedPanels? KeptPanels { get; set; }

    /// <summary>
    /// The tick the seat's last command came in at, one that only tells where the player looks left out: a server's kept views of the seat are made
    /// anew after it. Not hashed and not saved.
    /// </summary>
    internal long CommandedTick { get; set; } = long.MinValue / 2;

    /// <summary>
    /// Per-seat display-only cache of nearby NPC <see cref="World.CanTalk"/> answers (<see cref="Publishing.TalkViews"/>). Not hashed or saved.
    /// </summary>
    internal Publishing.TalkCache? TalkCache { get; set; }

    /// <summary>
    /// The characters the pinned inventory windows show (<see cref="ShowInventoryCommand"/>). Display only: not hashed and not saved.
    /// </summary>
    public List<CharacterId> InventoryShown { get; } = [];

    /// <summary>
    /// The mod containers whose sections the open mod windows show (<see cref="Items.ShowContainers"/>). Display only: not hashed and not saved.
    /// </summary>
    public List<string> ShownContainers { get; } = [];

    /// <summary>
    /// Every selected character's inventory grid is published, not only the inventory window's (the dev console and the agent channel read the
    /// whole selection's). Set by the host each frame (any thread). Display only: not hashed and not saved.
    /// </summary>
    public bool AllSelectedGrids { get; set; }

    /// <summary>
    /// What a seat asks of the game's clock (<see cref="SetTimeScale"/>).
    /// </summary>
    public sealed record ClockRequest(bool Paused, double Speed)
    {
        /// <summary>
        /// An admin's request, which the clock follows over every other seat's (<see cref="SetTimeScale.Forced"/>).
        /// </summary>
        public bool Forced { get; init; }
    }

    /// <summary>
    /// <see cref="TimeRequest"/>, replaced whole, read and written atomically.
    /// </summary>
    ClockRequest? _timeRequest;

    /// <summary>
    /// The clock the seat's player asked for last (null: it never asked): the server's host reads it to set the game's clock (docs/replication.md
    /// "Replica session"). Not hashed and not saved.
    /// </summary>
    public ClockRequest? TimeRequest
    {
        get => Volatile.Read(ref _timeRequest);
        set => Volatile.Write(ref _timeRequest, value);
    }

    /// <summary>
    /// Whether the seat's player is an admin of the server, who sees whose each clock vote is where the server hides it
    /// (<see cref="PlayerRoster.ClockVotersHidden"/>). Kept by the connection that plays the seat
    /// (<see cref="Replication.Hub.HubClient.IsAdmin"/>). Not hashed and not saved.
    /// </summary>
    public bool SeesClockVoters { get; internal set; }

    /// <summary>
    /// How far a remote client's characters are drawn: the near radii of the far cadence round its <see cref="ViewPosition"/>.
    /// </summary>
    public sealed record ViewReach(float Near, float Gigantic);

    /// <summary>
    /// <see cref="Reach"/>, replaced whole, read and written atomically.
    /// </summary>
    ViewReach? _reach;

    /// <summary>
    /// <see cref="ShownInteriors"/>, replaced whole, read and written atomically.
    /// </summary>
    IReadOnlySet<string>? _shownInteriors;

    /// <summary>
    /// <see cref="FormationDrag"/>, <see cref="SquadFormations"/> and <see cref="VoiceMuted"/> as bits, read and written atomically.
    /// </summary>
    int _formationBits;

    /// <summary>
    /// The near radii of the far cadence round <see cref="ViewPosition"/> a remote client's renderer gives (null: the world's own,
    /// <see cref="World.NearRadius"/>). Sent by the client with its view; display only: not hashed and not saved.
    /// </summary>
    public ViewReach? Reach
    {
        get => Volatile.Read(ref _reach);
        set => Volatile.Write(ref _reach, value);
    }

    /// <summary>
    /// The buildings (by key) whose interior a remote client's player sees (null: no view, no gate), a new set on each change. What
    /// <see cref="World.ShownInteriors"/> is for the host's own player. Sent by the client; display only: not hashed and not saved.
    /// </summary>
    public IReadOnlySet<string>? ShownInteriors
    {
        get => Volatile.Read(ref _shownInteriors);
        set => Volatile.Write(ref _shownInteriors, value);
    }

    /// <summary>
    /// Formation drag as the seat's player set it (<see cref="World.FormationDrag"/> is the host's own player's). Sent by a remote client.
    /// </summary>
    public bool FormationDrag
    {
        get => (Volatile.Read(ref _formationBits) & 1) != 0;
        set => SetFormationBit(1, value);
    }

    /// <summary>
    /// Advanced squad formations as the seat's player set it (<see cref="World.SquadFormations"/> is the host's own player's). Sent by a remote client.
    /// </summary>
    public bool SquadFormations
    {
        get => (Volatile.Read(ref _formationBits) & 2) != 0;
        set => SetFormationBit(2, value);
    }

    /// <summary>
    /// Whether this seat's player has muted their microphone or disabled proximity voice chat. Sent by a remote client; display only: not hashed
    /// and not saved.
    /// </summary>
    public bool VoiceMuted
    {
        get => (Volatile.Read(ref _formationBits) & 4) != 0;
        set => SetFormationBit(4, value);
    }

    /// <summary>
    /// Sets or clears <paramref name="bit"/> of <see cref="_formationBits"/> atomically.
    /// </summary>
    void SetFormationBit(int bit, bool on)
    {
        int seen;
        do
        {
            seen = Volatile.Read(ref _formationBits);
        }
        while (Interlocked.CompareExchange(ref _formationBits, on ? seen | bit : seen & ~bit, seen) != seen);
    }

    /// <summary>
    /// Drops characters that are gone, and from the selection those of a squad the player does not lead (<see cref="Squad.Independent"/>) or may not
    /// control (serial phases, after the commit).
    /// </summary>
    internal void Prune(CharacterTable table, SquadRegistry squads)
    {
        bool hadSelection = Selection.Count > 0;
        Selection.RemoveAll(c => !table.TryResolveKept(c, out int slot) || table.Cold(slot) is { } cold
            && (squads.IsIndependent(cold.SquadId) || cold.IsPlayer && !MayControl(cold.SquadId)));
        // Somebody stays selected (the original keeps one of the player's characters selected): when every selected one is gone or dead, the first
        // living one the player may control is.
        if (hadSelection && Faction.Exists && !Selection.Any(c => table.TryResolveKept(c, out int slot) && table.Cold(slot) is { DiedTick: < 0 }))
            foreach (int i in table.Slots(ColdColumn.Player))
                if (table.Next[i].Alive && table.Cold(i) is { IsPlayer: true, DiedTick: < 0 } c && Faction.Includes(c)
                    && !squads.IsIndependent(c.SquadId) && MayControl(c.SquadId))
                {
                    Selection.Clear();
                    Selection.Add(new CharacterId(i, table.Next[i].Generation));
                    break;
                }
        if (!Inspected.IsNone && !table.TryResolveKept(Inspected, out _)) Inspected = CharacterId.None;
        InventoryShown.RemoveAll(c => !table.TryResolveKept(c, out _));
    }

    #endregion

    #region Open windows and the held item

    /// <summary>
    /// The container (<see cref="Locks.Fixture.Id"/>) or machine (its site id) whose window is open and the character who opened it
    /// (<see cref="Items.OpenContainerOrder"/>),
    /// and the one a character is still walking to. Display only: not hashed and not saved.
    /// </summary>
    public string? OpenContainer { get; set; }

    /// <summary>
    /// The character whose window of <see cref="OpenContainer"/> is open.
    /// </summary>
    public CharacterId ContainerOpener { get; set; } = CharacterId.None;

    /// <summary>
    /// The container a character is still walking to open (<see cref="ContainerWalker"/>).
    /// </summary>
    public string? OpeningContainer { get; set; }

    /// <summary>
    /// The character walking to <see cref="OpeningContainer"/>.
    /// </summary>
    public CharacterId ContainerWalker { get; set; } = CharacterId.None;

    /// <summary>
    /// How many container or machine windows have opened (<see cref="OpenContainer"/>), so the host tells one opened again from one it has just
    /// closed. Display only, as <see cref="OpenContainer"/>.
    /// </summary>
    public int ContainerOpenings { get; set; }

    /// <summary>
    /// The downed (or the player's own) character whose inventory window is open and who opened it (<see cref="Carrying.OpenLootOrder"/>), and the
    /// one a looter is still walking to. Display only, as the container.
    /// </summary>
    public CharacterId OpenLoot { get; set; } = CharacterId.None;

    /// <summary>
    /// The looter whose window of <see cref="OpenLoot"/> is open.
    /// </summary>
    public CharacterId LootOpener { get; set; } = CharacterId.None;

    /// <summary>
    /// The body a looter is still walking to (<see cref="LootWalker"/>).
    /// </summary>
    public CharacterId OpeningLoot { get; set; } = CharacterId.None;

    /// <summary>
    /// The looter walking to <see cref="OpeningLoot"/>.
    /// </summary>
    public CharacterId LootWalker { get; set; } = CharacterId.None;


    /// <summary>
    /// The item on the mouse (<see cref="Items.HeldItem"/>, <see cref="HeldItems"/>), or null. Hashed; not saved: a save puts it back where it came
    /// from first (<see cref="World.ReturnHeldItem"/>).
    /// </summary>
    public Items.HeldItem? Held { get; set; }

    /// <summary>
    /// The <see cref="Items.HeldCommand.Serial"/> of the last held-item command applied (display only: not hashed, not saved).
    /// </summary>
    public long HeldSerial { get; set; }

    /// <summary>
    /// How often the world closed every inventory window (a town alarm raised against the player's, <see cref="Crime.CrimeSystem.TownAlarm"/>);
    /// the interface closes its windows when it changes (display only: not hashed, not saved).
    /// </summary>
    public long InventoriesClosed { get; set; }

    #endregion

    #region State hash

    /// <summary>
    /// Adds the active squad.
    /// </summary>
    internal void HashSquad(ref StateHasher h) => h.Add(Squad);

    /// <summary>
    /// Adds the held item and the selection.
    /// </summary>
    internal void HashHands(ref StateHasher h)
    {
        if (Held is { } held)
        {
            h.Add(0x48656c64);
            h.Add(Rng.StableHash(held.Item.Record));
            h.Add(held.Item.Quantity);
        }
        h.Add(Selection.Count);
        foreach (var c in Selection)
        {
            h.Add(c);
        }
    }

    #endregion
}
