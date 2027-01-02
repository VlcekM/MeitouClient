using System.Numerics;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Factions;

/// <summary>
/// The editor's SquadMemberType, the role a member plays in its squad (docs/game/factions-squads-towns.md section 5.1).
/// </summary>
public enum SquadRole
{
    /// <summary>
    /// Member type 0, a squad member.
    /// </summary>
    Squad1 = 0,
    /// <summary>
    /// Member type 1.
    /// </summary>
    Squad2 = 1,
    /// <summary>
    /// Member type 2, the leader.
    /// </summary>
    Leader = 2,
    /// <summary>
    /// Member type 4, a slave.
    /// </summary>
    Slave = 4
}

/// <summary>
/// A squad in the world: the platoon of docs/game/game-loop.md "Factions and squads", reduced to what loaded squads need now (the active half; the
/// unloaded half is still the roaming platoon's stand-in). Plain object, changed only in the serial phases.
/// </summary>
public sealed class Squad
{
    /// <summary>
    /// The squad's id (never reused).
    /// </summary>
    public required int Id { get; init; }
    /// <summary>
    /// The SQUAD_TEMPLATE it was made from.
    /// </summary>
    public required string TemplateId { get; init; }
    /// <summary>
    /// The name the squad tabs and the squads screen show (a player's squad can be renamed, <see cref="RenameSquadCommand"/>; saved as its PLATOON
    /// record's name).
    /// </summary>
    public string Name { get; set; } = "";
    /// <summary>
    /// A player's squad's place in the squad order (the PLATOON's <c>squad index</c>, the original's platoon +0x1f2): the tabs and the squads screen
    /// go by it, then by id.
    /// </summary>
    public int Index { get; set; }
    /// <summary>
    /// The <c>platoon stringID</c> of the saved player platoon the squad was loaded from (its file); null for a squad made since, which a save writes
    /// as a new platoon.
    /// </summary>
    public string? SaveName { get; init; }
    /// <summary>
    /// The owner faction, a position in the world's faction list (-1: none). Changed only by a code mod's defection
    /// (<see cref="Defection.DefectSquad"/>).
    /// </summary>
    public int Faction { get => _faction; init => _faction = value; }

    /// <summary>
    /// <see cref="Faction"/>'s value.
    /// </summary>
    int _faction = -1;

    /// <summary>
    /// The tick until which a sighting asks no squad mate to think again (<see cref="Aggro.AggroSystem"/>): they were asked within the look's turn.
    /// Hashed once set; not saved.
    /// </summary>
    internal long SightingQuietUntil { get; set; }

    /// <summary>
    /// Moves the squad to another faction (<see cref="SquadRegistry.SetFaction"/>, the one caller).
    /// </summary>
    internal void SetFaction(int faction) => _faction = faction;
    /// <summary>
    /// The town it belongs to (a position in the population's site list; -1: none).
    /// </summary>
    public int Town { get; init; } = -1;
    /// <summary>
    /// Where the squad was created (members stand at offsets from it).
    /// </summary>
    public Vector3 Position { get; init; }
    /// <summary>
    /// The place and radius the squad wanders in when it has no orders (the town's centre and radius for residents).
    /// </summary>
    public Vector2 HomeCentre { get; set; }
    /// <summary>
    /// The radius of <see cref="HomeCentre"/>'s area.
    /// </summary>
    public float HomeRadius { get; set; }
    /// <summary>
    /// The point the squad's patrol walks to now (<c>Task_Patrol</c>'s move, drawn by the population's patrol step, docs/game/factions-squads-towns.md
    /// "Patrol task"), apart from its home; null while it does not patrol. Hashed, not saved: a load draws afresh, as the original's task start does.
    /// </summary>
    public Vector2? PatrolPoint { get; set; }
    /// <summary>
    /// The BIOME_GROUP (a position in the biome map's groups) whose sectors its patrol keeps to, set once (the platoon's <c>PatrolInfo</c> group,
    /// saved as <c>map area sid</c>, docs/game/factions-squads-towns.md "Patrol task"); -1 until its first patrol.
    /// </summary>
    public int PatrolGroup { get; set; } = -1;
    /// <summary>
    /// Spawn point of a server's wild sector squad, independent of the sector it walks into and any town it occupies.
    /// A squad loaded from a save keeps this on its saved platoon instead.
    /// </summary>
    internal Vector2? PatrolOrigin { get; set; }
    /// <summary>
    /// The building the town gave it as its home (docs/game/factions-squads-towns.md "Town residents"), or the one a save names; the AI takes it as
    /// the squad's own home. Null: none (the AI picks one).
    /// </summary>
    public Meitou.Data.World.TownBuilding? HomeBuilding { get; set; }
    /// <summary>
    /// The roaming platoon this loaded squad is the active half of (-1: a resident or other squad).
    /// </summary>
    public int PlatoonId { get; set; } = -1;
    /// <summary>
    /// The active half of a pinned saved platoon (<see cref="Platoon.Pinned"/>): a town's own squad from a save, treated as the town's squads are
    /// (AI, guards).
    /// </summary>
    public bool Pinned { get; set; }
    /// <summary>
    /// One of its town's own squads: the town made it, or a save holds it as the town's.
    /// </summary>
    public bool TownOwn => Town >= 0 && (PlatoonId < 0 || Pinned);
    /// <summary>
    /// The player faction's hidden <c>__DEAD_SQUAD__</c> its characters move to when they die (<see cref="SquadManagement.BuryDead"/>): no tab, never
    /// one of the player's squads.
    /// </summary>
    public bool Dead { get; init; }
    /// <summary>
    /// Back from its town's time unloaded: its members' minds take up their schedule where it puts them
    /// (<see cref="PopulationSettings.ResidentSchedule"/>); cleared once they have minds.
    /// </summary>
    public bool Resume { get; set; }
    /// <summary>
    /// Its members came back from a save or from their time out of the world (kept characters), not made now: their <c>wages</c> do not set its purse
    /// when it appears, as <c>Character::giveBirth</c> pays them only to a character made without saved state (<c>FUN_14062b210</c>,
    /// docs/game/economy.md "Wages"). Not saved or hashed.
    /// </summary>
    public bool Restored { get; init; }
    /// <summary>
    /// How many it was made with (its town's regeneration measures losses against it; not part of the state).
    /// </summary>
    public int SpawnSize { get; set; }
    /// <summary>
    /// A debug spawn that must aggro (the F10 menu's "Spawn NPC (hostile)"): its members get the "Attack enemies" goal (16) even though their
    /// synthetic template lists no packages. Not saved or hashed.
    /// </summary>
    public bool DebugAggro { get; set; }
    /// <summary>
    /// A debug spawn window's group of characters or animals, which roams as a wild patrol does: its AI runs the "Patrol map (short range)" package
    /// (<see cref="Ai.AiSystem.DebugPatrolPackage"/>), the leader patrolling, the rest following it, all attacking enemies, in place of the none its
    /// synthetic template lists. Not saved or hashed.
    /// </summary>
    public bool DebugPatrol { get; set; }
    /// <summary>
    /// Created as a child <c>slaves</c> squad (<c>FUN_140583a10</c>), whose platoon clears <c>canref</c>. Not saved or hashed.
    /// </summary>
    public bool SlaveCreated { get; set; }
    /// <summary>
    /// Cached malnourished hunger floor computed once per squad (<see cref="Bodies.BodySystem.HungerFloor"/>); NaN until first computed.
    /// </summary>
    internal float MalnourishedFloor = float.NaN;

    /// <summary>
    /// Cached answer for <see cref="Ai.AiSystem"/>'s player-squad check, valid while <see cref="IsPlayersStamp"/> matches.
    /// </summary>
    internal bool IsPlayersCache;

    /// <summary>
    /// Stamp <c>(TableSquadVersion, PlayersVersion, SquadFaction, MemberCount)</c> for <see cref="IsPlayersCache"/>.
    /// </summary>
    internal (long SquadVersion, int PlayersVersion, int Faction, int Members) IsPlayersStamp = (-1, -1, -1, -1);

    /// <summary>
    /// Cached roster key for <see cref="Ai.AiSystem.Schedule"/> so mind attachment skips unchanged squads.
    /// </summary>
    internal (long SquadVersion, int MemberCount, bool HasBoard, bool IsPlayers) MindAttachStamp = (-1, -1, false, false);

    /// <summary>
    /// The members.
    /// </summary>
    public List<CharacterId> Members { get; } = [];
    /// <summary>
    /// Members a code mod took out of the world while the squad is in it (<see cref="WithheldResidents"/>, engine API): kept as their characters, not
    /// counted as members, written with the squad by a save and stored with it when it leaves the world. Hashed while any.
    /// </summary>
    public List<WithheldMember> Withheld { get; } = [];
    /// <summary>
    /// The member the others follow (the role-2 leader, else the first member); <see cref="CharacterId.None"/> when none is alive.
    /// </summary>
    public CharacterId Leader
    {
        get;
        set
        {
            field = value;
            if (value.IsNone) LeaderCleared?.Invoke(Id);
        }
    } = CharacterId.None;

    /// <summary>
    /// Ask the registry to reconsider this squad at the next refresh, even if nobody entered or left it.
    /// </summary>
    internal event Action<int>? LeaderCleared;

    /// <summary>
    /// The cached backup leader (the original's <c>backupLeader</c> <c>+0xa8</c>, found by <see cref="PopulationSystem"/>'s effective-leader rule
    /// when the leader is down or held); the platoon's place follows the effective leader. Not saved; hashed while set.
    /// </summary>
    public CharacterId Backup { get; set; } = CharacterId.None;
    /// <summary>
    /// The squad's purse in cats (save key <c>money</c> of the platoon; a roaming squad carries it over its unloading). The economy stage spends it.
    /// </summary>
    public long Money { get => Purse.Money; set => Purse = Purse with { Money = value }; }

    /// <summary>
    /// The balance and daily checks, transferred together to the unloaded platoon.
    /// </summary>
    internal SquadPurse Purse { get; set; }
    /// <summary>
    /// The squad's shop, when it is a trader (<see cref="Trading.TradeSystem"/>), or a squad of the player's faction a code mod gave one
    /// (<see cref="Trading.SetSquadShop"/>); null otherwise.
    /// </summary>
    public Trading.Shop? Shop { get; set; }
    /// <summary>
    /// Whether a squad that is no trader but has <c>vendors</c> has filled its home's containers (<see cref="Trading.TradeSystem"/>): once, when the
    /// squad is made or remade, never on a timer. Not hashed and not saved: a squad a save gives back has it set (<c>SavedPopulation</c>).
    /// </summary>
    public bool HomeFilled { get; set; }
    /// <summary>
    /// The squad moved out of a house the player bought and was given no other (<see cref="Ai.AiSystem.Evict"/>): a save writes its platoon not
    /// persistent, as the original's purchase leaves one (docs/formats/save.md "NPC platoons"), and it never takes another building of the town
    /// (<see cref="Platoon.MovedOut"/> keeps it while the squad is away). Not hashed here: the platoon's is.
    /// </summary>
    public bool MovedOut { get; set; }
    /// <summary>
    /// Whether a player character is in or on the squad's home building, or left it within <see cref="World.InteriorKeepOpenSeconds"/>: the original
    /// holds the building's interior parts (<c>BuildingInterior +0x10</c>) for that time (<c>FUN_1407f7230</c>, <c>FUN_14054a790</c>,
    /// <c>FUN_14054b690</c>), and no building shop restocks meanwhile (<see cref="Trading.TradeSystem"/>, docs/game/economy.md "Building shops"). Not
    /// saved, as the original's parts are not; hashed while set.
    /// </summary>
    public bool HomeInteriorShown { get; set; }
    /// <summary>
    /// The last world tick <see cref="HomeInteriorShown"/> stays set after the last player character leaves the home building
    /// (<see cref="World.InteriorKeepOpenSeconds"/> after it was last occupied). Not saved; cleared with <see cref="HomeInteriorShown"/>.
    /// </summary>
    internal long HomeInteriorUntilTick { get; set; }
    /// <summary>
    /// Whether a stock pass has looked at the squad since it entered the world (<see cref="Trading.TradeSystem"/>); until then
    /// <see cref="HomeInteriorShown"/> stays unset, so a restock due when a save loads happens with a player character inside, as the original's
    /// load restocks such a shop's every container (docs/game/economy.md "Restock", #1719). Not saved or hashed: every squad has it after one pass.
    /// </summary>
    public bool StockChecked { get; set; }
    /// <summary>
    /// The squad's AI packages and the one running (<see cref="Ai.AiSystem"/>); null for a squad the AI does not run.
    /// </summary>
    public Ai.Blackboard? Ai { get; set; }
    /// <summary>
    /// A player's squad's board of its faction's <c>AI fallback</c> packages, whose running package's role lists its members weigh while it is not
    /// autonomous (<see cref="Ai.AiSystem.PlayerSideBoard"/>); null when the faction lists none. Made from the data on the AI's schedule step, so
    /// not saved or hashed.
    /// </summary>
    internal Ai.Blackboard? FallbackAi { get; set; }
    /// <summary>
    /// The faction <see cref="FallbackAi"/> was made for; -1 before it was made.
    /// </summary>
    internal int FallbackFaction { get; set; } = -1;
    /// <summary>
    /// The requests filed on the squad's platoon blackboard for its members to weigh (<see cref="Ai.BoardRequests"/>); null until the first one.
    /// </summary>
    internal Ai.BoardRequests? Requests { get; set; }
    /// <summary>
    /// The dialogue-given AI a save or its stored state held, until the AI attaches a blackboard and applies it (then null).
    /// </summary>
    public Saving.AiSave? SavedAi { get; set; }
    /// <summary>
    /// The running package's own keys a save held (<see cref="Saving.PackageSave"/>), until the AI attaches a blackboard and applies them (then null).
    /// </summary>
    public Saving.PackageSave? SavedPackage { get; set; }
    /// <summary>
    /// The town a squad without a board is in (a player's: the original's player platoon runs its blackboard's town step too, <c>FUN_1402688d0</c>)
    /// and the game hour it came in, as <see cref="Ai.Blackboard.InTown"/> and <see cref="Ai.Blackboard.InTownSince"/> hold them for a squad with
    /// one; handed to its board when the AI attaches one and back when it drops it. Saved as <c>currenttown</c> / <c>towntime</c>, hashed while
    /// set. An NPC squad holds them only from its return to the world (<see cref="Ai.TownStay"/>) to its board.
    /// </summary>
    public CampaignTown StayTown { get; set; } = CampaignTown.None;
    /// <summary>
    /// The game hour the squad came into <see cref="StayTown"/>; kept on leaving it, as the original's +0x140 is.
    /// </summary>
    public double StaySince { get; set; }
    /// <summary>
    /// The town (site index) a wild squad's bar package was taking it to when it left the world (<see cref="Ai.TownStay.Mission"/>), from its return
    /// to its board; hashed while set.
    /// </summary>
    internal int? StayMission { get; set; }
    /// <summary>
    /// The town and arrival hour a player platoon's save record held (<see cref="Saving.CurrentTownSave"/>), until the AI first looks at the squad
    /// and applies them (then null); hashed while held.
    /// </summary>
    public Saving.CurrentTownSave? SavedTown { get; set; }
    /// <summary>
    /// A player's squad the AI may run (<see cref="Ai.SetSquadAutonomy"/>, docs/simulation.md "Autonomous player squads"): it takes AI packages
    /// as an NPC squad does, and its members act them out while no order or job holds them. Meitou only; saved, hashed while set.
    /// </summary>
    public bool Autonomous { get; set; }
    /// <summary>
    /// The home an autonomous squad was given (<see cref="Ai.SetSquadHome"/>): a town building's <see cref="Meitou.Data.World.TownBuilding.Key"/>
    /// or a player-built building's id; null: none. The AI resolves it (<see cref="Ai.SquadAutonomy"/>). Saved, hashed while set.
    /// </summary>
    public string? AssignedHome { get; set; }
    /// <summary>
    /// The work building an autonomous squad was given (<see cref="Ai.SetSquadWork"/>): a workplace's
    /// <see cref="Meitou.Data.World.TownBuilding.Key"/> (a town building's or an outpost machine's site id); its workers (189 / 190) work there,
    /// wherever its home is. Null: none. Saved, hashed while set.
    /// </summary>
    public string? AssignedWork { get; set; }
    /// <summary>
    /// How a player's squad goes about the AI's work (<see cref="Ai.SetSquadConduct"/>): its gate guard's side, closing doors behind it. Saved,
    /// hashed while set.
    /// </summary>
    public Ai.SquadConduct Conduct { get; set; }
    /// <summary>
    /// An autonomous squad the player does not lead (<see cref="Ai.SetSquadAutonomy"/>): its members stay the player's faction but cannot be
    /// selected, so take no orders, a click on one inspects it, and it has no squad tab, takes no squad commands and does not count against
    /// <c>max squads</c> (<see cref="SquadManagement.LedSquads"/>). Only while <see cref="Autonomous"/>, never the last led squad. Meitou only;
    /// saved, hashed while set.
    /// </summary>
    public bool Independent { get; set; }
    /// <summary>
    /// The code mod that made the squad autonomous (its manifest id, <see cref="Ai.SetSquadAutonomy"/>); null: none named, or not autonomous. A load
    /// without that mod running gives the squad back to the player (<see cref="Ai.SquadAutonomy.DropUnowned"/>). Saved, hashed while set.
    /// </summary>
    public string? AutonomyOwner { get; set; }
    /// <summary>
    /// A player squad a code mod keeps out of the faction size count (<see cref="SetSquadUncounted"/>, <see cref="SquadManagement.CappedHeads"/>):
    /// its members never fill <c>max faction size</c>, for townspeople, staff or followers a mod adds beside the player's own characters. They
    /// still count as the faction's for everything else, the dismiss rule included. Meitou only; saved, hashed while set.
    /// </summary>
    public bool Uncounted { get; set; }
    /// <summary>
    /// The code mod that set <see cref="Uncounted"/> (its manifest id); null: none named. A load without that mod running counts the squad again
    /// (<see cref="SquadManagement.DropUnownedUncounted"/>). Saved, hashed while set.
    /// </summary>
    public string? UncountedOwner { get; set; }
    /// <summary>
    /// The squad AI options its members follow in place of the player's faction-wide ones (<see cref="SetSquadOptions"/>, read through
    /// <see cref="Player.SquadAiRules.For"/>); null, the default: the player's, as in the original. Only a squad of the player's faction has
    /// them. Meitou only; saved, hashed while set.
    /// </summary>
    public Player.SquadAi? OwnOptions { get; set; }
    /// <summary>
    /// The code mod that set <see cref="OwnOptions"/> (its manifest id); null: none named. A load without that mod running gives the squad the
    /// player's options again (<see cref="SquadManagement.DropUnownedOptions"/>). Saved, hashed while set.
    /// </summary>
    public string? OptionsOwner { get; set; }
    /// <summary>
    /// The code mods' tags on the squad, by mod manifest id: a mod sets its own entry to find the squad again after a load, when squad ids are
    /// given anew; one mod's tag never replaces another's. Saved for the player's squads (<see cref="Saving.ModTagSave"/>), hashed while any.
    /// </summary>
    public SortedDictionary<string, string> ModTags { get; } = new(StringComparer.Ordinal);
    /// <summary>
    /// Whether a code mod set this player squad up (any of the settings only code mods give one, or a tag), so the game never removes it unasked.
    /// </summary>
    internal bool ModHeld => ModTags.Count > 0 || Autonomous || Uncounted || OwnPurse || Dormant || OwnOptions is not null || Shop is not null
        || AssignedHome is not null || AssignedWork is not null;
    /// <summary>
    /// Whether this player squad has members (offline players' included) or is a code mod's (<see cref="ModHeld"/>): one that never makes way for a
    /// squad joining its faction (<see cref="SquadManagement.SquadsInUse"/>).
    /// </summary>
    internal bool InUse => Members.Count > 0 || ModHeld;
    /// <summary>
    /// A player squad a code mod gave its own purse (<see cref="SetSquadPurse"/>): its members pay an NPC-style purchase from <see cref="Money"/>
    /// instead of the player's money, and what a shop it owns earns stays in it (a shopkeeper keeping its takings). Meitou only; saved with its
    /// money, hashed while set.
    /// </summary>
    public bool OwnPurse { get; set; }
    /// <summary>
    /// The code mod that set <see cref="OwnPurse"/> (its manifest id); null: none named. A load without that mod running pours the purse into the
    /// player's money and ends it (<see cref="SquadManagement.DropUnownedPurses"/>). Saved, hashed while set.
    /// </summary>
    public string? PurseOwner { get; set; }
    /// <summary>
    /// A player squad a code mod put to sleep (<see cref="SetSquadDormant"/>): its members ask for no zones round them, so their place unloads when
    /// no led character or the camera is near, and while the far-tick cadence runs they are stepped only near the camera or a led player
    /// character, standing still otherwise (a town that sleeps while the player is away). Meitou only; saved, hashed while set.
    /// </summary>
    public bool Dormant { get; set; }
    /// <summary>
    /// The code mod that set <see cref="Dormant"/> (its manifest id); null: none named. A load without that mod running wakes the squad
    /// (<see cref="SquadManagement.DropUnownedDormant"/>). Saved, hashed while set.
    /// </summary>
    public string? DormantOwner { get; set; }
    /// <summary>
    /// The code mod that gave this player squad its shop (<see cref="Trading.SetSquadShop"/>, its manifest id); null: none named, or no shop. A load
    /// without that mod running ends the shop (<see cref="Trading.TradeSystem.DropUnownedShops"/>), and so does removing the squad. Meitou only;
    /// saved, hashed while set.
    /// </summary>
    public string? ShopOwner { get; set; }
    /// <summary>
    /// The SQUAD_TEMPLATE a code mod named for this player squad's shop (<see cref="Trading.SetSquadShop"/>): its trade terms, and its fills and
    /// restocks when it is a trader's with vendor lists; null: none (terms of no template, stock the mod's own). Meitou only; saved, hashed while
    /// set.
    /// </summary>
    public string? ShopTemplate { get; set; }
    /// <summary>
    /// The package it ran when it left the world (a kept or saved squad's), until the AI attaches a blackboard: an occupation goes on
    /// (<see cref="Ai.AiSystem"/>).
    /// </summary>
    public string? LeftPackage { get; set; }
    /// <summary>
    /// The active half of a save's wild platoon (<see cref="Platoon.Wild"/>): the AI runs it, as the wild sites' own squads.
    /// </summary>
    public bool Wild { get; init; }
    /// <summary>
    /// Whom a campaign squad in its assault also treats as enemies (<see cref="WarTargets"/>; written by the population's serial look, read by the
    /// aggro).
    /// </summary>
    public WarTargets War { get; set; } = WarTargets.None;
    /// <summary>
    /// Each member's formation slot (<see cref="Formation.Layout"/>), rebuilt by the movement's serial step when <see cref="FormationKey"/>
    /// (formation, head, members and roles) changes. Derived state: not saved or hashed.
    /// </summary>
    public Dictionary<CharacterId, Vector2> FormationSlots { get; set; } = [];
    /// <summary>
    /// Its template's <c>force speed</c> when 0 (walk), 1 (jog) or 2 (run), else 4 (none): the movement raises its NPC members' speed mode to it.
    /// Derived from <see cref="World.ForcedSpeeds"/> by the movement's serial step: not saved or hashed.
    /// </summary>
    public byte ForceSpeed { get; set; } = NoForceSpeed;
    /// <summary>
    /// The <see cref="ForceSpeed"/> of no forced speed.
    /// </summary>
    public const byte NoForceSpeed = 4;
    /// <summary>
    /// The key of what <see cref="FormationSlots"/> was built from (see <see cref="FormationSlots"/>).
    /// </summary>
    public ulong FormationKey { get; set; }
    /// <summary>
    /// A mod's slots for some of its followers (<see cref="SquadFormationSlots"/>), laid over the faction formation's when
    /// <see cref="FormationSlots"/> is rebuilt; null: none. Runtime only: not saved or hashed. <b>Engine</b>.
    /// </summary>
    public IReadOnlyDictionary<CharacterId, Vector2>? ModFormationSlots { get; set; }
    /// <summary>
    /// Changes with each <see cref="ModFormationSlots"/> given, so the formation is rebuilt.
    /// </summary>
    public ulong ModFormationVersion { get; set; }
    /// <summary>
    /// The shape the squad's formation drag lays it in and it follows its leader in (docs/game/formations.md; Advanced squad formations): a line
    /// unless chosen on the Squads tab. Saved on the platoon (<see cref="Saving.FormationSave"/>). <b>Engine</b>.
    /// </summary>
    public Movement.Formations.FormationShape Shape { get; set; }
    /// <summary>
    /// Whether the squad's leader walks alone ahead of its shape when the squad follows (Advanced squad formations). Saved. <b>Engine</b>.
    /// </summary>
    public bool LeaderAhead { get; set; }
    /// <summary>
    /// The gap between bodies of the squad's last formation drag, which its followers keep (Formation drag); below 0: none. Saved. <b>Engine</b>.
    /// </summary>
    public float FormationGap { get; set; } = -1;
    /// <summary>
    /// The followers <see cref="FormationSlots"/> gives a shape's slot (<see cref="Shape"/>, <see cref="LeaderAhead"/>, <see cref="FormationGap"/>);
    /// null: none. Runtime only. <b>Engine</b>.
    /// </summary>
    public IReadOnlySet<CharacterId>? ShapeSlots { get; set; }

    /// <summary>
    /// The one the squad's formation is laid from (<see cref="FormationSlots"/>' origin): its leader, or the mate the leader follows; none
    /// before the formation is first built. Runtime only. <b>Engine</b>.
    /// </summary>
    public CharacterId FormationHead { get; set; } = CharacterId.None;
    /// <summary>
    /// The character of another squad most of the squad's members follow, when they keep their own shape behind it (Formation drag; docs/game/
    /// formations.md "Following another squad"): <see cref="OutsideSlots"/> are laid from it. None otherwise. Runtime only. <b>Engine</b>.
    /// </summary>
    public CharacterId OutsideHead { get; set; } = CharacterId.None;
    /// <summary>
    /// The members whose <see cref="FormationSlots"/> are laid behind <see cref="OutsideHead"/>; null: none. Runtime only. <b>Engine</b>.
    /// </summary>
    public IReadOnlySet<CharacterId>? OutsideSlots { get; set; }

    /// <summary>
    /// Whether <paramref name="member"/> keeps station at a slot of a shape, an outside follow or a mod (<see cref="ShapeSlots"/>,
    /// <see cref="OutsideSlots"/>, <see cref="ModFormationSlots"/>) rather than the faction formation's.
    /// </summary>
    public bool HasOwnSlot(CharacterId member) =>
        ShapeSlots?.Contains(member) == true || OutsideSlots?.Contains(member) == true || ModFormationSlots?.ContainsKey(member) == true;
}

/// <summary>
/// A campaign squad's extra enemies while it assaults (docs/game/factions-squads-towns.md "Campaigns", the packages): <paramref name="Faction"/>'s
/// characters (the base package in a hostile campaign's phase 1), or with <paramref name="Everyone"/> every character the Package_WarAssault sensing
/// hook takes (<c>FUN_14028a3f0</c>, see <c>AggroSystem.WarEnemy</c>): not of its own faction, and in no town or in <paramref name="Town"/>, the
/// campaign's target (the package's mission town).
/// </summary>
public readonly record struct WarTargets(int Faction, bool Everyone, CampaignTown Town)
{
    /// <summary>
    /// No extra enemies.
    /// </summary>
    public static readonly WarTargets None = new(-1, false, CampaignTown.None);
    /// <summary>
    /// Whether the squad has extra enemies.
    /// </summary>
    public bool IsSet => Everyone || Faction >= 0;
}

/// <summary>
/// The squads of a world, by id. Ids are never reused.
/// </summary>
public sealed class SquadRegistry
{
    /// <summary>
    /// In id order for the walks (hash, refresh), and a hash index for the lookups: a find in the tree walked it, and the publish asks several
    /// per character.
    /// </summary>
    readonly SortedDictionary<int, Squad> _squads = [];
    /// <summary>
    /// The squads by id, for the lookups.
    /// </summary>
    readonly Dictionary<int, Squad> _byId = [];
    /// <summary>
    /// The next id <see cref="NextId"/> gives.
    /// </summary>
    int _nextId;

    /// <summary>
    /// Dense array snapshot of <see cref="_squads"/> in id order, rebuilt lazily after <see cref="Add"/> or <see cref="Remove"/> to avoid
    /// red-black tree traversal on per-tick sweeps.
    /// </summary>
    Squad[]? _dense;

    /// <summary>
    /// Number of squad removals since the registry started.
    /// </summary>
    int _removals;

    /// <summary>
    /// Recently removed ids for readers with independent cursors. A reader that missed a burst falls back to checking its own keys.
    /// </summary>
    readonly int[] _recentRemovals = new int[256];

    /// <summary>
    /// Whether any squad has had its own squad AI options this session (<see cref="Squad.OwnOptions"/>; set by <see cref="SquadManagement"/> and
    /// the save reader, never cleared): until then <see cref="AnyOwnOptions"/> answers without a pass. Derived, not saved or hashed.
    /// </summary>
    public bool OwnOptionsSeen { get; set; }

    /// <summary>
    /// The number of squads.
    /// </summary>
    public int Count => _squads.Count;

    /// <summary>
    /// Monotonic counter bumped whenever a squad is removed.
    /// </summary>
    internal int Removals => _removals;

    /// <summary>
    /// Adds the ids removed since <paramref name="cursor"/> to the caller's candidates. False if the ring no longer covers the interval.
    /// </summary>
    internal bool TryRemovedSince(int cursor, HashSet<int> candidates)
    {
        if ((uint)(_removals - cursor) > _recentRemovals.Length) return false;

        for (; cursor != _removals; cursor++) candidates.Add(_recentRemovals[(uint)cursor % _recentRemovals.Length]);

        return true;
    }

    /// <summary>
    /// Dense array of all squads in id order, published with release semantics for safe parallel reads.
    /// </summary>
    Squad[] Dense()
    {
        if (Volatile.Read(ref _dense) is { } ready) return ready;

        var built = new Squad[_squads.Count];
        int i = 0;
        foreach (var s in _squads.Values) built[i++] = s;
        Volatile.Write(ref _dense, built);
        return built;
    }

    /// <summary>
    /// Whether a squad's own squad AI options hold <paramref name="option"/>; a pass over the squads once any had their own.
    /// </summary>
    public bool AnyOwnOptions(Player.SquadAi option)
    {
        if (!OwnOptionsSeen) return false;
        var all = Dense();
        for (int i = 0; i < all.Length; i++)
        {
            if (all[i].OwnOptions is { } own && (own & option) != 0) return true;
        }

        return false;
    }
    /// <summary>
    /// The squads in id order.
    /// </summary>
    public IEnumerable<Squad> All => Dense();

    /// <summary>
    /// The squads in id order without boxing the enumerator.
    /// </summary>
    internal Squad[] Values => Dense();

    /// <summary>
    /// The ids of <see cref="_idsOf"/>'s squads in its order, side by side: a pass that only wants some squads need not touch the others.
    /// </summary>
    int[] _ids = [];

    /// <summary>
    /// The list <see cref="_ids"/> was made of.
    /// </summary>
    Squad[]? _idsOf;

    /// <summary>
    /// Fills <paramref name="into"/> with the squads whose turn of <paramref name="turns"/> is <paramref name="turn"/>, in id order (serial).
    /// </summary>
    internal void OnTurn(int turns, int turn, List<Squad> into)
    {
        into.Clear();
        var all = Dense();
        if (turns <= 1)
        {
            into.AddRange(all);
            return;
        }

        if (!ReferenceEquals(_idsOf, all)) (_ids, _idsOf) = (Array.ConvertAll(all, static s => s.Id), all);

        for (int i = 0; i < _ids.Length; i++)
            if ((_ids[i] & int.MaxValue) % turns == turn) into.Add(all[i]);
    }

    /// <summary>
    /// The squads of each faction in id order, made on first use after a change; null: to be made.
    /// </summary>
    Dictionary<int, Squad[]>? _byFaction;

    /// <summary>
    /// The index behind <see cref="_byFaction"/>. Only the first reader after a serial change updates it, under its lock. No reader keeps
    /// the dictionary across phases. The arrays a reader may keep are immutable.
    /// </summary>
    readonly Dictionary<int, Squad[]> _grouped = [];

    /// <summary>
    /// Serializes the first readers that see a change.
    /// </summary>
    readonly Lock _groupGate = new();

    /// <summary>
    /// The factions whose squads changed since <see cref="_grouped"/> was made.
    /// </summary>
    readonly HashSet<int> _changedFactions = [];

    /// <summary>
    /// The squads that were added, or came to another faction, since <see cref="_grouped"/> was made.
    /// </summary>
    readonly List<Squad> _joined = [];

    /// <summary>
    /// The squads of faction <paramref name="faction"/> in id order; safe for parallel reads.
    /// </summary>
    internal Squad[] OfFaction(int faction) =>
        (Volatile.Read(ref _byFaction) ?? GroupByFaction()).TryGetValue(faction, out var own) ? own : [];

    /// <summary>
    /// Refreshes the factions that changed and publishes the index for the other readers.
    /// </summary>
    Dictionary<int, Squad[]> GroupByFaction()
    {
        lock (_groupGate)
        {
            if (_byFaction is not null) return _byFaction;

            foreach (int faction in _changedFactions)
            {
                var own = new SortedDictionary<int, Squad>();
                foreach (var squad in _grouped.GetValueOrDefault(faction, [])) AddOwn(own, squad, faction);
                foreach (var squad in _joined) AddOwn(own, squad, faction);

                _grouped[faction] = [.. own.Values];
            }

            _changedFactions.Clear();
            _joined.Clear();
            Volatile.Write(ref _byFaction, _grouped);
            return _grouped;
        }
    }

    /// <summary>
    /// Adds <paramref name="squad"/> to <paramref name="own"/> while it is still registered and of <paramref name="faction"/>.
    /// </summary>
    void AddOwn(SortedDictionary<int, Squad> own, Squad squad, int faction)
    {
        if (squad.Faction == faction && ReferenceEquals(Find(squad.Id), squad)) own[squad.Id] = squad;
    }

    /// <summary>
    /// Notes that the squads of <paramref name="faction"/> changed, <paramref name="joined"/> being one that came to it (null: one left). Serial.
    /// </summary>
    void FactionChanged(int faction, Squad? joined)
    {
        _changedFactions.Add(faction);
        if (joined is not null) _joined.Add(joined);
        Volatile.Write(ref _byFaction, null);
    }

    /// <summary>
    /// Moves <paramref name="squad"/> to another faction (<see cref="Defection.DefectSquad"/>, which updates what follows from it).
    /// </summary>
    internal void SetFaction(Squad squad, int faction)
    {
        FactionChanged(squad.Faction, null);
        squad.SetFaction(faction);
        FactionChanged(faction, squad);
    }

    /// <summary>
    /// The squad with id <paramref name="id"/>; null when there is none.
    /// </summary>
    public Squad? Find(int id) => _byId.GetValueOrDefault(id);

    /// <summary>
    /// Whether squad <paramref name="id"/> is one the player does not lead (<see cref="Squad.Independent"/>).
    /// </summary>
    public bool IsIndependent(int id) => Find(id) is { Independent: true };

    /// <summary>
    /// Whether squad <paramref name="id"/> is one a code mod put to sleep (<see cref="Squad.Dormant"/>).
    /// </summary>
    public bool IsDormant(int id) => Find(id) is { Dormant: true };

    /// <summary>
    /// Takes the next id.
    /// </summary>
    public int NextId() => _nextId++;

    /// <summary>
    /// Monotonic version bumped whenever a squad is added or removed, invalidating <see cref="Refresh"/>'s quiet-tick skip.
    /// </summary>
    long _structureVersion;

    /// <summary>
    /// Last table/registry state stamped by <see cref="Refresh"/>: when none of these moved and no leader was cleared, the roster cannot have
    /// changed.
    /// </summary>
    (long Removals, long Deaths, long SquadVersion, long Structure, int PlayerFaction) _refreshStamp = (-1, -1, -1, -1, int.MinValue);

    /// <summary>
    /// Squads to check between changes to the roster, in the same order as a full refresh.
    /// </summary>
    readonly ClearedLeaders _clearedLeaders = new();

    /// <summary>
    /// Adds a squad, replacing one of the same id.
    /// </summary>
    public void Add(Squad squad)
    {
        if (Find(squad.Id) is { } replaced)
        {
            replaced.LeaderCleared -= _clearedLeaders.Mark;
            FactionChanged(replaced.Faction, null);
        }

        _squads[squad.Id] = _byId[squad.Id] = squad;
        squad.LeaderCleared += _clearedLeaders.Mark;
        FactionChanged(squad.Faction, squad);
        SquadsChanged();
    }

    /// <summary>
    /// Drops the lists made from the squads, after one was added or removed.
    /// </summary>
    void SquadsChanged()
    {
        _structureVersion++;
        Volatile.Write(ref _dense, null);
    }

    /// <summary>
    /// Removes a squad; false when it is not there.
    /// </summary>
    public bool Remove(int id)
    {
        if (!_byId.Remove(id, out var squad)) return false;

        squad.LeaderCleared -= _clearedLeaders.Mark;
        _squads.Remove(id);
        _recentRemovals[(uint)_removals % _recentRemovals.Length] = id;
        _removals++;
        FactionChanged(squad.Faction, null);
        SquadsChanged();
        return true;
    }

    /// <summary>
    /// After deaths and removals: drops removed members, and picks a new leader (<see cref="Successor"/>) when the old one is gone, or, in a squad not
    /// of <paramref name="playerFaction"/>, dead while a member lives (its corpse stays in the table, so its squad would follow it and patrol no more).
    /// A member suspended for the tick (a frozen or held clan's, <see cref="OfflineProtection"/>) stays, and so does such a leader. Serial phases only.
    /// </summary>
    public void Refresh(CharacterTable table, int playerFaction)
    {
        var stamp = (table.Removals, table.Deaths, table.SquadVersion, Structure: _structureVersion, PlayerFaction: playerFaction);
        if (stamp == _refreshStamp)
        {
            foreach (int id in _clearedLeaders.Take())
                if (Find(id) is { Leader.IsNone: true } squad) Elect(squad, table);

            return;
        }

        bool prune = stamp.Removals != _refreshStamp.Removals || stamp.Structure != _refreshStamp.Structure;
        _refreshStamp = stamp;
        _clearedLeaders.Clear();

        foreach (var squad in Dense())
        {
            if (prune)
            {
                PruneRemoved(squad.Members, table);
                if (squad.Dead && squad.Members.Count == 0)
                {
                    Remove(squad.Id);
                    continue;
                }
            }

            if (squad.Leader.IsNone || !table.TryResolveKept(squad.Leader, out int slot)
                || squad.Faction != playerFaction && IsDead(table, slot) && HasLivingMember(squad.Members, table))
                Elect(squad, table);
        }
    }

    /// <summary>
    /// A squad without members cannot have a successor. Check just its member count until it fills or the roster changes.
    /// </summary>
    void Elect(Squad squad, CharacterTable table)
    {
        if (squad.Members.Count == 0)
        {
            if (squad.Leader != CharacterId.None) squad.Leader = CharacterId.None;
            _clearedLeaders.WaitForMember(squad);
            return;
        }

        squad.Leader = Successor(squad.Members, table);
    }

    /// <summary>
    /// Compacts <paramref name="members"/> in place, dropping any character no longer kept in <paramref name="table"/> without allocating a closure.
    /// </summary>
    static void PruneRemoved(List<CharacterId> members, CharacterTable table)
    {
        int kept = 0;
        for (int i = 0; i < members.Count; i++)
        {
            var id = members[i];
            if (!table.TryResolveKept(id, out _)) continue;

            if (kept != i) members[kept] = id;
            kept++;
        }

        if (kept < members.Count) members.RemoveRange(kept, members.Count - kept);
    }

    /// <summary>
    /// Whether any member in <paramref name="members"/> is not marked dead in <paramref name="table"/>.
    /// </summary>
    static bool HasLivingMember(List<CharacterId> members, CharacterTable table)
    {
        for (int i = 0; i < members.Count; i++)
            if (!IsDead(table, members[i].Slot)) return true;

        return false;
    }

    /// <summary>
    /// Who leads an NPC squad that has no leader: its first living member that is not an animal, else its first living one, else its first that is
    /// not an animal, else its first (docs/game/factions-squads-towns.md "Squad leader"; engine choice, so a goat never leads a caravan or says its
    /// leader's lines). None when it has no members.
    /// </summary>
    public static CharacterId Successor(List<CharacterId> members, CharacterTable table) =>
        FirstOf(members, table, living: true, person: true) ?? FirstOf(members, table, living: true, person: false)
        ?? FirstOf(members, table, living: false, person: true) ?? (members.Count > 0 ? members[0] : CharacterId.None);

    /// <summary>
    /// The first member that resolves and is alive (<paramref name="living"/>) and not an animal (<paramref name="person"/>) as asked; null: none.
    /// </summary>
    static CharacterId? FirstOf(List<CharacterId> members, CharacterTable table, bool living, bool person)
    {
        foreach (var id in members)
        {
            if (!table.TryResolveKept(id, out int slot) || table.Cold(slot) is not { } c) continue;
            if (living && IsDead(table, slot) || person && IsAnimal(c)) continue;
            return id;
        }

        return null;
    }

    /// <summary>
    /// Whether the character in <paramref name="slot"/> is dead (a corpse still in the table).
    /// </summary>
    static bool IsDead(CharacterTable table, int slot) => (table.ColumnOf(ColdColumn.Posture)[slot] & (byte)PostureBits.Dead) != 0;

    /// <summary>
    /// Whether a character is an animal: its fighter or its look says so.
    /// </summary>
    public static bool IsAnimal(CharacterCold c) => c.Fighter?.IsAnimal == true || c.Appearance?.Animal is not null;

    /// <summary>
    /// Adds the id counter and the squads to the world's state hash.
    /// </summary>
    internal void Hash(ref StateHasher hasher)
    {
        hasher.Add(_squads.Count);
        hasher.Add(_nextId);
        foreach (var s in _squads.Values)
        {
            hasher.Add(s.Id);
            hasher.Add(s.Faction);
            hasher.Add(s.Town);
            hasher.Add(s.PlatoonId);
            s.Purse.Hash(ref hasher);
            hasher.Add(s.HomeCentre);
            hasher.Add(s.HomeRadius);
            if (s.PatrolOrigin is { } origin) hasher.Add(origin);
            if (s.PatrolPoint is { } patrol)
            {
                hasher.Add(0x50747250);   // "PtrP": nothing for a squad not patrolling, so the pinned hashes stay
                hasher.Add(patrol);
            }

            hasher.Add(s.Position);
            hasher.Add(s.Leader);
            if (!s.Backup.IsNone) hasher.Add(s.Backup);   // nothing for a squad that never needed one, so the pinned hashes stay
            if (s.Index != 0) hasher.Add(0x51647800 + s.Index);   // nothing for a squad in the first place, so the pinned hashes stay
            if (s.Resume) hasher.Add(0x52657375);
            if (s.Dead) hasher.Add(0x44656164);
            if (s.Autonomous) hasher.Add(0x4175746F);
            foreach (var w in s.Withheld) hasher.Add(0x57746864 ^ Rng.StableHash(w.Mod));   // "Wthd": nothing for a squad withholding no one
            if (s.SavedPackage is { } saved) HashSavedPackage(ref hasher, saved);
            HashStay(ref hasher, s);
            if (s.LeftPackage is { } left) hasher.Add(0x4C667450 ^ Rng.StableHash(left));   // "LftP": only until the AI attaches a blackboard
            if (s.Independent) hasher.Add(0x496E6470);
            if (s.HomeInteriorShown) hasher.Add(0x496E7472);
            if (s.AssignedHome is { } assigned) hasher.Add(Rng.StableHash(assigned));
            if (s.AssignedWork is { } work) hasher.Add(0x576F726B ^ Rng.StableHash(work));
            if (s.Conduct != Ai.SquadConduct.None) hasher.Add(0x436E6475 + (int)s.Conduct);
            if (s.AutonomyOwner is { } owner)
            {
                hasher.Add(0x4F776E72);
                hasher.Add(Rng.StableHash(owner));
            }
            if (s.Uncounted) hasher.Add(0x556E636E);
            if (s.UncountedOwner is { } uncountedOwner) hasher.Add(Rng.StableHash(uncountedOwner));
            if (s.OwnOptions is { } ownOptions) hasher.Add(0x4F707400 ^ (int)ownOptions);   // "Opt": nothing while unset, so the pinned hashes stay
            if (s.OptionsOwner is { } optionsOwner) hasher.Add(Rng.StableHash(optionsOwner));
            foreach (var (mod, tag) in s.ModTags)
            {
                hasher.Add(Rng.StableHash(mod));
                hasher.Add(Rng.StableHash(tag));
            }
            if (s.OwnPurse) hasher.Add(0x50757273);
            if (s.SightingQuietUntil != 0) hasher.Add(s.SightingQuietUntil);   // nothing for a squad that sighted no enemy
            if (s.PurseOwner is { } purseOwner) hasher.Add(Rng.StableHash(purseOwner));
            if (s.Dormant) hasher.Add(0x446F726D);
            if (s.DormantOwner is { } dormantOwner) hasher.Add(Rng.StableHash(dormantOwner));
            if (s.ShopOwner is { } shopOwner) hasher.Add(0x53686F70 ^ Rng.StableHash(shopOwner));
            if (s.ShopTemplate is { } shopTemplate) hasher.Add(Rng.StableHash(shopTemplate));
            hasher.Add(s.Members.Count);
            foreach (var m in s.Members)
            {
                hasher.Add(m);
            }
            s.Shop?.Hash(ref hasher);   // nothing for squads that do not trade, so the pinned hashes of worlds without shops stay
            s.Ai?.Hash(ref hasher);     // nor for squads without AI packages
            s.Requests?.Hash(ref hasher);   // nor for squads with no request filed
            if (s.War.IsSet)
            {
                hasher.Add(s.War.Faction);
                hasher.Add(s.War.Everyone);
                hasher.Add(s.War.Town.Site);
                hasher.Add(s.War.Town.PlayerTown);
            }   // nor for squads not assaulting
        }
    }

    /// <summary>
    /// Hashes a board-less squad's town and arrival hour while set, and the ones a save held while the AI has not applied them, so worlds without
    /// them hash as before.
    /// </summary>
    static void HashStay(ref StateHasher hasher, Squad s)
    {
        if (!s.StayTown.IsNone || s.StaySince != 0)
        {
            hasher.Add(0x53746179);   // "Stay"
            hasher.Add(s.StayTown.Site);
            hasher.Add(s.StayTown.PlayerTown);
            hasher.Add(s.StayTown.Nest);
            hasher.Add(s.StaySince);
        }

        if (s.StayMission is { } mission) hasher.Add(mission + 0x4D69);
        s.SavedTown?.Hash(ref hasher);
    }

    /// <summary>
    /// Hashes the running package's keys a save held, while the AI has not applied them yet.
    /// </summary>
    static void HashSavedPackage(ref StateHasher hasher, Saving.PackageSave saved)
    {
        hasher.Add(0x506B5376);   // "PkSv"
        hasher.Add(saved.Persist);
        hasher.Add(saved.Done);
        hasher.Add(saved.Started);
        if (saved.Enemy is { } enemy) hasher.Add(Rng.StableHash(enemy));
    }
}
