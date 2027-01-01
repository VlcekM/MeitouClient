using System.Numerics;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Factions;

/// <summary>
/// Where a roaming squad is in its life (docs/game/game-loop.md "Factions and squads": a platoon is active or unloaded).
/// </summary>
public enum PlatoonState : byte
{
    /// <summary>
    /// Only a stand-in moving towards its target: no characters exist (the original's <c>UnloadedPlatoon</c>).
    /// </summary>
    Unloaded,
    /// <summary>
    /// Its characters are being made (on the build thread); it keeps its place meanwhile.
    /// </summary>
    Activating,
    /// <summary>
    /// Its characters exist in the world (the original's <c>ActivePlatoon</c>).
    /// </summary>
    Loaded,
}

/// <summary>
/// A roaming squad that outlives the loading of its zone: it belongs to a town's roaming pool (<see cref="Origin"/>), travels from
/// town to town, and is only drawn and simulated in detail while a zone near it is active. <see cref="Key"/> and
/// <see cref="TemplateId"/> reproduce the squad's members whenever it is loaded again (the plan is a pure function of them and
/// the world seed). Changed only in serial phases.
/// </summary>
public sealed class Platoon
{
    /// <summary>
    /// The platoon's id (never reused).
    /// </summary>
    public required int Id { get; init; }
    /// <summary>
    /// The town (a position in the population's site list) whose pool it counts against; -1 for a save's wild platoon. Changed only when a code mod
    /// moves the platoon to another town (<see cref="Guest"/>).
    /// </summary>
    public required int Origin { get; set; }
    /// <summary>
    /// The SQUAD_TEMPLATE its members are made from.
    /// </summary>
    public required string TemplateId { get; init; }
    /// <summary>
    /// The faction, a position in the data's factions (-1: none). Changed only by a code mod's defection (<see cref="Defection.DefectSquad"/>).
    /// </summary>
    public int Faction { get => _faction; init => _faction = value; }

    /// <summary>
    /// <see cref="Faction"/>'s value.
    /// </summary>
    int _faction = -1;

    /// <summary>
    /// Moves the platoon to another faction with its loaded squad (<see cref="Defection.DefectSquad"/>).
    /// </summary>
    internal void SetFaction(int faction) => _faction = faction;
    /// <summary>
    /// The key the members are rolled from (see the class remarks).
    /// </summary>
    public required ulong Key { get; init; }
    /// <summary>
    /// Members when made: what the pool counts (a save's never-made platoon: its <c>char count</c> until it is made, <see cref="Unmade"/>).
    /// </summary>
    public int Size { get; set; }
    /// <summary>
    /// Where it is (X/Z).
    /// </summary>
    public Vector2 Position { get; set; }
    /// <summary>
    /// The town it is travelling to (-1: none chosen, it waits).
    /// </summary>
    public int Target { get; set; } = -1;
    /// <summary>
    /// It is on its way back to <see cref="Origin"/> (else out to another town).
    /// </summary>
    public bool GoingHome { get; set; }
    /// <summary>
    /// Seconds still to wait at the town it reached.
    /// </summary>
    public float WaitLeft { get; set; }
    /// <summary>
    /// The purse while the squad is not loaded (<see cref="Squad.Money"/> while it is; save key <c>money</c>).
    /// </summary>
    public long Money { get => Purse.Money; set => Purse = Purse with { Money = value }; }

    /// <summary>
    /// The unloaded balance and its shopping day, transferred together to the active squad.
    /// </summary>
    internal SquadPurse Purse { get; set; }
    /// <summary>
    /// Where it is in its life: a stand-in, being made, or loaded (<see cref="PlatoonState"/>).
    /// </summary>
    public PlatoonState State
    {
        get => _state;
        set
        {
            if (value != _state && (value == PlatoonState.Loaded || _state == PlatoonState.Loaded)) Registry?.NoteLoadChange();
            _state = value;
        }
    }
    /// <summary>
    /// <see cref="State"/>'s value.
    /// </summary>
    PlatoonState _state;
    /// <summary>
    /// The registry it was added to, told when the platoon loads or unloads; null before.
    /// </summary>
    internal PlatoonRegistry? Registry { get; set; }
    /// <summary>
    /// The squad object while loaded (-1 otherwise).
    /// </summary>
    public int SquadId { get; set; } = -1;
    /// <summary>
    /// The tick at which a loaded platoon far from every active zone is turned into a stand-in (-1: not counting down).
    /// </summary>
    public long UnloadAtTick { get; set; } = -1;
    /// <summary>
    /// The AI package it runs (an AI_PACKAGE id, saved as <c>currentPackage</c>; null: none) and the off-screen job that package gives
    /// (<see cref="Ai.PlatoonJobs"/>).
    /// </summary>
    public string? Package { get; set; }
    /// <summary>
    /// The off-screen job of <see cref="Package"/>.
    /// </summary>
    public Ai.PlatoonJob Job { get; set; }
    /// <summary>
    /// A short-range patrol's next point (null: none; it goes to <see cref="Target"/> instead).
    /// </summary>
    public Vector2? Point { get; set; }
    /// <summary>
    /// The save's platoon this stand-in is (null: one the population made): its characters are made from the save, not from <see cref="Key"/> (a
    /// never-made one's from its template, <see cref="Unmade"/>).
    /// </summary>
    public Saving.SavedPlatoon? Saved { get; init; }
    /// <summary>
    /// The town and arrival hour its save record held for its blackboard (<see cref="Saving.CurrentTownSave"/>), until the AI attaches a blackboard
    /// to the first squad in it since the load and applies them (then null). The original's faction load (<c>FUN_1407f88c0</c> →
    /// <c>FUN_1407f85f0</c>) builds every saved platoon, never activated or not, with its record, whose blackboard the constructor
    /// <c>FUN_1407ee2d0</c> reads (<c>FUN_140272c20</c>); its squad being built from the template later (<c>FUN_1404ffad0</c>) keeps it.
    /// </summary>
    public Saving.CurrentTownSave? SavedTown { get; set; }
    /// <summary>
    /// The stay in a town a platoon that is not a town's own left the world with, until the AI gives its next squad a blackboard and applies it, or
    /// its stand-in walks out of that town (then null); hashed while held.
    /// </summary>
    internal Ai.TownStay? Stay { get; set; }
    /// <summary>
    /// A squad the population made, kept as its characters while it is not in the world (null: none): a town's squad since its town unloaded, or (the
    /// Meitou <see cref="PopulationSystem.KeepRoamers"/> switch) a roaming one since it first left. Made of them again, never rolled anew. Set with
    /// <see cref="Saved"/> on a save's never-made platoon once made (<see cref="Unmade"/>): this holds its squad, the save's record is written with
    /// it.
    /// </summary>
    public StoredSquad? Stored { get; set; }
    /// <summary>
    /// A platoon of its town's own (residents, bar squads, slaves; saved or stored): it never travels, its squad is run by the AI like the town's,
    /// and it is not in the roaming pool. Not one that moved out of its house (<see cref="MovedOut"/>).
    /// </summary>
    public bool Pinned => !MovedOut && (Saved?.Pinned == true || Stored?.Pinned == true);
    /// <summary>
    /// The player bought its house and it has no other (<see cref="Squad.MovedOut"/>). The purchase makes it not persistent (<c>FUN_1407ad6c0</c>,
    /// <b>Verified</b>), so it no longer comes and goes with its town: it leaves the world for good once it is outside the loaded zones. Saved as
    /// <c>persistent</c> false with a null <c>homebuilding</c>.
    /// </summary>
    public bool MovedOut { get; set; }
    /// <summary>
    /// A save's wild platoon (a nest's or a homeless one, <see cref="Origin"/> -1): it travels only for a code mod and counts against its
    /// wild site, not a town's pool; one a code mod drafted (<see cref="ModDrafted"/>) counts against neither.
    /// </summary>
    public bool Wild => Saved?.Wild is not null;
    /// <summary>
    /// Game seconds it has been a stand-in with no reason to be kept (the Faithful <see cref="PopulationSystem.KeepRoamers"/>: the original's orphan
    /// timer).
    /// </summary>
    public float OrphanSeconds { get; set; }
    /// <summary>
    /// A town's own squad that lost so many that its town makes it afresh when it next comes into the world (<see cref="PopulationSystem"/>
    /// regeneration).
    /// </summary>
    public bool Regenerate { get; set; }
    /// <summary>
    /// A <see cref="Regenerate"/> platoon that came into the world with only its dead: it stays as it is (its dead lying) while its place is wanted,
    /// and is made afresh only when it next comes into the world after leaving it (the original keeps it active until it unloads). Not saved.
    /// </summary>
    public bool AwaitsLeave { get; set; }
    /// <summary>
    /// A regenerating platoon whose survivors are kept (<see cref="World.RegenerateMembersOnlyFix"/>): after its squad enters the world, only its
    /// missing members are spawned into it. Not saved.
    /// </summary>
    internal bool TopUp { get; set; }
    /// <summary>
    /// A save's town squad the game never made (<see cref="Saving.SaveLoader"/> "unmade": no file, <c>never been activated</c>, a <c>char count</c>
    /// and a home building): a stand-in made from its template when it activates (<c>FUN_1404ffad0</c>), into this same platoon: it then keeps the
    /// save's record (<see cref="Saved"/>, no members) and holds its squad as a population's own (<see cref="Stored"/>), and this is cleared. Not
    /// saved.
    /// </summary>
    public bool Unmade { get; set; }
    /// <summary>
    /// The faction campaign it marches in (null: none; <c>PopulationCampaigns.cs</c>): kept (never despawned) until the campaign is removed, moved by
    /// the campaign off screen toward <see cref="CampaignGoal"/>, out of the roaming pools; loaded, its members act out its phase package's goals.
    /// </summary>
    public CampaignInstance? Campaign { get; set; }
    /// <summary>
    /// The human faction whose world states its squad was planned with, when it was made for a campaign against that faction; -1 for any other
    /// platoon, one a campaign drafted too, whose squad is made by the shared states. Saved with the campaign's platoons
    /// (<see cref="Saving.WarSave"/>).
    /// </summary>
    public int PlannedAgainst { get; set; } = -1;
    /// <summary>
    /// Created to fill a server raid's ranks, eligible for retirement after release.
    /// </summary>
    internal bool RaidReinforcement { get; set; }
    /// <summary>
    /// Game hour the squad left its campaign. Negative until first release.
    /// </summary>
    internal double RaidReleaseHour { get; set; } = -1;
    /// <summary>
    /// The platoon's intact flag (+0x100, <c>FUN_1407ac7b0</c>): the squad-intact rule, refreshed while loaded and kept as it was at unload; saved as
    /// <c>intact</c> (<b>Verified</b>, <c>FUN_1407ed0f0</c>). Hashed while false.
    /// </summary>
    public bool IntactFlag { get; set; } = true;
    /// <summary>
    /// The platoon was declared dead (+0x1f0, <c>Platoon::declareDead</c> <c>FUN_140797090</c>, <b>Verified</b>; saved as <c>dead</c>): every member
    /// is a dead character. It is out of its town's pools and never intact, and no longer kept: a loaded one is destroyed when it unloads (a
    /// campaign's stays with its campaign). Hashed while set.
    /// </summary>
    public bool Dead { get; set; }
    /// <summary>
    /// The platoon's <c>imprisoned</c> (+0x1f1, <b>Verified</b>, <c>FUN_1407ef4b0</c>): set at each unload to whether a member is held in a cage or
    /// restraint, else the save's value; while set its stand-in neither travels nor takes a job (<c>FUN_1407ee790</c>).
    /// </summary>
    public bool Imprisoned { get; set; }
    /// <summary>
    /// Every member of the saved platoon sat in a cage when the save was read (Meitou's reading, never saved): the original sets
    /// <see cref="Imprisoned"/> only at an unload, so a platoon loaded when the game was saved has it clear with its prisoner caged. Cleared when
    /// the platoon unloads, which sets <see cref="Imprisoned"/> afresh.
    /// </summary>
    public bool CagedAtLoad { get; set; }
    /// <summary>
    /// The stand-in stays put: <see cref="Imprisoned"/> or <see cref="CagedAtLoad"/>.
    /// </summary>
    public bool Captive => Imprisoned || CagedAtLoad;
    /// <summary>
    /// The platoon is persistent without a save's record to say so (the flag a prisoner's own platoon takes from its old platoon or its unique
    /// member, <c>FUN_14079c1c0</c>): the original never removes one.
    /// </summary>
    public bool Persistent { get; set; }
    /// <summary>
    /// The platoon this one's member was split from at unload (the original's separated-squad hand, platoon <c>+0xb8</c>, saved as
    /// <c>separated</c>; <c>FUN_14079c1c0</c>, <b>Verified</b>): its free members go back to it once it is near; -1 for none or for one read from
    /// a save's record.
    /// </summary>
    public int SeparatedFrom { get; set; } = -1;
    /// <summary>
    /// The parent squad id until its town unloads and gives it a platoon, else -1. Saved as the parent platoon's handle.
    /// </summary>
    public int SeparatedFromSquad { get; set; } = -1;
    /// <summary>
    /// Spawn mode 3 (+0x118, <c>FUN_1404ffad0</c>, <b>Verified</b>): the platoon's home town was replaced by an override town it does not belong to;
    /// its activation is refused and the keep test refuses it (<c>FUN_1407ec570</c>). Not saved (set again at the next activation).
    /// </summary>
    public bool ReplacedHome { get; set; }
    /// <summary>
    /// The original's activation took the persistent flag off (<c>FUN_1407ebdd0</c>(platoon, 0)); overrides a save's <c>persistent</c>. Not saved:
    /// the platoon is gone within a minute.
    /// </summary>
    public bool PersistentCleared { get; set; }
    /// <summary>
    /// Whether the town or nest regeneration pass may remake this platoon from its template (+0xd8, saved as <c>canref</c>; <c>FUN_140583a10</c>
    /// clears it on slave and prisoner platoons).
    /// </summary>
    public bool CanRegenerate { get; set; } = true;
    /// <summary>
    /// Created as a child <c>slaves</c> squad of another platoon (<c>FUN_140583a10</c>): joined to pool 1 (<c>sqt</c> 1 unless <c>roaming military</c>)
    /// and excluded from town roaming pool counts.
    /// </summary>
    public bool SlaveCreated { get; set; }
    /// <summary>
    /// Created by a code mod's split (<c>PopulationSystem.SplitUnloadedPlatoon</c>, saved as <c>meitou mod split</c>): non-regenerating without being
    /// mistaken for a child <see cref="SlaveCreated"/> platoon on load.
    /// </summary>
    internal bool ModSplit { get; set; }
    /// <summary>
    /// The non-pinned master platoon whose stand-in this slave platoon follows off screen (-1: none). Cleared when the master is gone or no living
    /// member obeys it.
    /// </summary>
    public int MasterPlatoon { get; set; } = -1;
    /// <summary>
    /// The TOWN its town was when the platoon was stored from it (its own record's id, or the override in its place); null when unknown, as for one
    /// read from a save, whose record keeps its <c>basetown</c>. A town that changes version drops the platoons of an older one, and its activation
    /// refuses one (<c>PopulationSystem</c> town overrides); a save writes it as the platoon's <c>basetown</c>.
    /// </summary>
    public string? BaseTown { get; set; }
    /// <summary>
    /// A code mod claimed its town with residents made afresh while the platoon was in the world, away from home (<c>PopulationSystem.ClaimTown</c>):
    /// the town makes others in its place, so it goes instead of coming back once it left the world, as one of an older version of its town does
    /// (<see cref="BaseTown"/>, which the claim leaves as it is). Saved (<c>meitou superseded</c>).
    /// </summary>
    internal bool Superseded { get; set; }
    /// <summary>
    /// A code mod moved it to its town (<c>PopulationSystem.RehomePlatoon</c>, engine API): it stays there as a guest, not one of the town's own
    /// residents, so the town still makes its residents, and a later change of the town's version leaves it where it is. Saved (<c>meitou guest</c>).
    /// </summary>
    public bool Guest { get; set; }
    /// <summary>
    /// The unloaded platoon's activation dwell (+0x78, <c>FUN_1407ebf30</c>, <b>Verified</b>): 5 s when it becomes unloaded, 2 s again whenever it
    /// stands outside its zone's activation box; inside, it counts down and the platoon activates once it is below 0. Not saved (a loaded platoon
    /// starts at 5).
    /// </summary>
    public float DwellLeft { get; set; } = 5;
    /// <summary>
    /// Where its campaign sends it off screen (the target for the leader platoon, the leader's trail for the others; set each population look).
    /// </summary>
    public Vector2? CampaignGoal { get; set; }
    /// <summary>
    /// The roads it takes off screen to <see cref="RouteGoal"/> (null: straight there; <see cref="PopulationSystem"/> roads), and the next point of
    /// it. Not saved: worked out again.
    /// </summary>
    public List<Vector2>? Route { get; set; }
    /// <summary>
    /// The next point of <see cref="Route"/>.
    /// </summary>
    public int RouteStep { get; set; }
    /// <summary>
    /// The goal <see cref="Route"/> was worked out for.
    /// </summary>
    public Vector2? RouteGoal { get; set; }

    /// <summary>
    /// Forgets the off-screen route, so the next step off screen works one out from where the platoon stands then.
    /// </summary>
    internal void DropRoute()
    {
        RouteGoal = null;
        Route = null;
        RouteStep = 0;
    }

    /// <summary>
    /// A code mod moves it off screen (<c>PopulationSystem.HoldPlatoon</c>, engine API): the population gives it no trips and moves no stand-in of
    /// it (the mod's <see cref="ModGoal"/> does); loaded, its members run their package's full minds as any platoon's. It still loads, unloads and
    /// despawns as any platoon (a mod's spawn is kept, <see cref="ModSpawned"/>). A hold a mod took in its own name (<see cref="HoldOwner"/>) is
    /// saved with its goal; an unnamed one is not: the mod finds the platoon again by its tag and holds it again after a load.
    /// </summary>
    public bool Held { get; set; }
    /// <summary>
    /// The code mod (its manifest id) whose hold this is (<c>PopulationSystem.HoldPlatoon</c> with a mod id); null for no hold or an unnamed one.
    /// Only that mod sends or releases it. Saved with <see cref="ModGoal"/>, <see cref="ModFollowLasting"/> and <see cref="ModArrived"/>
    /// (<see cref="Saving.ModPlatoonSave"/>); a load without that mod running releases it.
    /// </summary>
    public string? HoldOwner { get; set; }
    /// <summary>
    /// Where a held platoon's stand-in travels off screen (<c>PopulationSystem.SendPlatoon</c>, engine API): a point, or the last position of
    /// <see cref="ModFollow"/> while that character is alive. Null with no one to follow: it stands still. Cleared when the hold ends; saved only
    /// with a named hold (<see cref="HoldOwner"/>).
    /// </summary>
    public Vector2? ModGoal { get; set; }
    /// <summary>
    /// The character a held platoon's stand-in travels toward (<see cref="ModGoal"/>); none: the point. Not saved: a named hold saves the
    /// character's lasting id instead (<see cref="ModFollowLasting"/>).
    /// </summary>
    public CharacterId ModFollow { get; set; } = CharacterId.None;
    /// <summary>
    /// The lasting id of the character a named hold follows (<see cref="ModFollow"/>), when that character has one: saved, and after a load the
    /// platoon follows it again once the character is in the world (the population looks each roaming step). None otherwise.
    /// </summary>
    public LastingId ModFollowLasting { get; set; }
    /// <summary>
    /// The code mods' platoon observers were told that this held platoon reached its goal (<see cref="PlatoonEvent.Arrived"/>); cleared by a new
    /// goal, so each sending is told once. Saved with a named hold.
    /// </summary>
    public bool ModArrived { get; set; }
    /// <summary>
    /// The code mods' tags on the platoon, by mod manifest id: a mod sets its own entry to find the platoon again after a load
    /// (<see cref="PlatoonRegistry.FindByTag(string, string)"/>), when platoon ids are given anew; one mod's tag never replaces another's. Saved
    /// (<see cref="Saving.ModTagSave"/>), hashed while any.
    /// </summary>
    public SortedDictionary<string, string> ModTags { get; } = new(StringComparer.Ordinal);
    /// <summary>
    /// Whether the platoon observers were last told it is loaded (<see cref="PlatoonObservers"/>); not saved.
    /// </summary>
    internal bool ToldLoaded { get; set; }
    /// <summary>
    /// Made by a code mod (<c>PopulationSystem.SpawnPlatoon</c>): kept off screen whatever the keep switches say, saved also before it first loads,
    /// and a roaming platoon again after a load (saved as <see cref="Saving.ModPlatoonSave.SpawnKey"/>). Set too on a homeless squad a code mod
    /// drafted (<see cref="ModDrafted"/>), which a load brings back as a homeless one.
    /// </summary>
    public bool ModSpawned { get; set; }
    /// <summary>
    /// A homeless squad a code mod drafted (<c>PopulationSystem.DraftSquad</c>), told from a mod's spawn, which always has a home town, by having
    /// none. Off screen it goes only where a mod sends it or, hired and let go, after its employer, and its characters go along through a save.
    /// </summary>
    internal bool ModDrafted => ModSpawned && Origin < 0;
    /// <summary>
    /// The most members a code mod's spawn may have (<c>PopulationSystem.SpawnPlatoon</c>'s <c>maxMembers</c>; 0: the template's full plan): its
    /// plan is cut to it whenever its squad is made (<see cref="Factions.SquadPlan.Capped"/>). Saved as <see cref="Saving.ModPlatoonSave.CapKey"/>
    /// and hashed only when set.
    /// </summary>
    public int MemberCap { get; set; }

    /// <summary>
    /// The normalized look overrides behind <see cref="SpawnOverrides"/>.
    /// </summary>
    Population.SpawnOptions? _spawnOverrides;

    /// <summary>
    /// Optional normalized look overrides (<see cref="Population.SpawnOptions.Female"/>, <see cref="Population.SpawnOptions.AllowedRaces"/>,
    /// <see cref="Population.SpawnOptions.RaceOverrides"/>) given to <c>PopulationSystem.SpawnPlatoon</c>, applied whenever its squad is realized
    /// or regenerated. Saved via <see cref="Saving.ModPlatoonSave"/> and hashed only when set on a <see cref="ModSpawned"/> platoon. Null for
    /// vanilla platoons and default mod spawns.
    /// </summary>
    public Population.SpawnOptions? SpawnOverrides
    {
        get => _spawnOverrides;
        internal set => _spawnOverrides = value?.NormalizeLookOverrides();
    }
    /// <summary>
    /// A free string a code mod sets to find its platoon again after a load, when platoon ids are given anew (saved as
    /// <see cref="Saving.ModPlatoonSave.TagKey"/> only when set). Shared by every mod, so one mod's tag replaces another's; <see cref="ModTags"/>
    /// keeps one per mod.
    /// </summary>
    public string ModTag { get; set; } = "";
}

/// <summary>
/// A squad the population made, kept while it is not in the world (docs/simulation.md "Population"): each member's own <see cref="CharacterCold"/>
/// (name, look, body, kit, bounties) with where it stood, and the squad's home, shop and AI package. Its platoon is made of them again; a save writes
/// them as the platoon.
/// </summary>
public sealed class StoredSquad
{
    /// <summary>
    /// The squad's name.
    /// </summary>
    public required string Name { get; init; }
    /// <summary>
    /// The squad the members were stored from (-1: none yet). The squad they come back as has a new id; the slaves that obey the old one
    /// (<see cref="CharacterCold.SlaveMaster"/>) are pointed to it then, as the original's owner handle names the same character across the unload.
    /// </summary>
    public int SquadId { get; set; } = -1;
    /// <summary>
    /// A town's own squad (else a roaming one, which travels).
    /// </summary>
    public bool Pinned { get; init; } = true;
    /// <summary>
    /// The squad's home building (null: none).
    /// </summary>
    public Meitou.Data.World.TownBuilding? HomeBuilding { get; set; }
    /// <summary>
    /// The squad's shop (null: none).
    /// </summary>
    public Trading.Shop? Shop { get; set; }
    /// <summary>
    /// The squad's <see cref="Squad.HomeFilled"/>, so a squad that left the world before its home fill still gets it when it comes back.
    /// </summary>
    public bool HomeFilled { get; set; }
    /// <summary>
    /// The AI package it ran (saved as <c>currentPackage</c>; null: none).
    /// </summary>
    public string? Package { get; set; }
    /// <summary>
    /// Its contract and <c>change AI</c> (<see cref="Saving.AiSave"/>; null: none).
    /// </summary>
    public Saving.AiSave? Ai { get; set; }
    /// <summary>
    /// What the squad remembered of characters when it left the world (the original keeps it on the platoon;
    /// <see cref="Dialogue.SquadMemory.Take"/>); null: nothing.
    /// </summary>
    public Dialogue.SquadMemoryData? Memory { get; set; }
    /// <summary>
    /// The platoon position the members' places belong to (a stand-in that travelled since takes them along), and the tick they were stored at.
    /// </summary>
    public Vector2 Anchor { get; set; }
    /// <summary>
    /// The <see cref="World.ClockTick"/> the members were stored at (see <see cref="Anchor"/>).
    /// </summary>
    public long StoredTick { get; set; }
    /// <summary>
    /// The game hours (<see cref="World.GameHours"/>) they were stored at (0 for a save's: not saved), for the residents' schedule.
    /// </summary>
    public double StoredHours { get; set; }
    /// <summary>
    /// The characters while the platoon is not in the world (empty while it is).
    /// </summary>
    public List<StoredMember> Members { get; } = [];
    /// <summary>
    /// The squad's dead, kept in the record as the original serialises the whole member list (<c>FUN_1404ff410</c>) while their bodies leave the
    /// world at the unload (<c>FUN_1404feed0</c>); they come back as corpses where they lay when the squad is made again. Not counted as members
    /// (<see cref="Members"/> is the living).
    /// </summary>
    public List<StoredMember> Dead { get; } = [];
}

/// <summary>
/// A character of a <see cref="StoredSquad"/>: its cold state, cleared of what only meant something in the world, and its place.
/// </summary>
public sealed record StoredMember(CharacterCold Cold, Vector3 Position, float Yaw, bool Leader)
{
    /// <summary>
    /// The code mod (its manifest id) that withheld this member from its squad (<see cref="Population.WithheldResidents"/>); null for none. Its squad
    /// is made without it when it comes back into the world, and it stays withheld. Not saved: a save writes it as a member.
    /// </summary>
    public string? WithheldBy { get; init; }
}

/// <summary>
/// The roaming squads of a world, by id. Ids are never reused. Part of the state hash.
/// </summary>
public sealed class PlatoonRegistry
{
    /// <summary>
    /// The platoons by id.
    /// </summary>
    readonly SortedDictionary<int, Platoon> _platoons = [];
    /// <summary>
    /// Cached snapshot of <see cref="_platoons"/> in id order (null when dirty after <see cref="Add"/> or <see cref="Remove(int, PlatoonGone, int)"/>).
    /// </summary>
    Platoon[]? _all;
    /// <summary>
    /// The next id <see cref="NextId"/> gives.
    /// </summary>
    int _nextId;
    /// <summary>
    /// The ids of a save's never-made town squads (Platoon.Unmade), counted down from the top so that they leave every other platoon's id (and what
    /// is rolled from it) as it would be without them, and come last in id order.
    /// </summary>
    int _nextReserved = int.MaxValue;
    /// <summary>
    /// The registry's changes the platoon observers have not heard yet, in the order they happened (<see cref="PlatoonObservers"/>).
    /// </summary>
    readonly List<PlatoonChange> _notices = [];

    /// <summary>
    /// The number of platoons.
    /// </summary>
    public int Count => _platoons.Count;
    /// <summary>
    /// The platoons in id order.
    /// </summary>
    public IEnumerable<Platoon> All => _all ??= [.. _platoons.Values];
    /// <summary>
    /// The platoon with id <paramref name="id"/>; null when there is none.
    /// </summary>
    public Platoon? Find(int id) => _platoons.GetValueOrDefault(id);
    /// <summary>
    /// Takes the next id.
    /// </summary>
    public int NextId() => _nextId++;
    /// <summary>
    /// The id <see cref="NextId"/> gives next, not taken.
    /// </summary>
    public int PeekId => _nextId;
    /// <summary>
    /// Takes the next id of a save's never-made town squad (see <see cref="_nextReserved"/>).
    /// </summary>
    public int NextReservedId() => _nextReserved--;
    /// <summary>
    /// Whether changes are noted for the platoon observers: only while one is registered, so a world without one notes nothing.
    /// </summary>
    internal bool Noting { get; private set; }

    /// <summary>
    /// Adds a platoon, replacing one of the same id.
    /// </summary>
    public void Add(Platoon p)
    {
        _platoons[p.Id] = p;
        _all = null;
        p.Registry = this;
        NoteLoadChange();
        if (Noting) Note(p, PlatoonEvent.Added);
    }

    /// <summary>
    /// Removes a platoon, for a reason the engine does not name (<see cref="PlatoonGone.Other"/>); false when it is not there.
    /// </summary>
    public bool Remove(int id) => Remove(id, PlatoonGone.Other);

    /// <summary>
    /// Removes a platoon for <paramref name="why"/>, beaten by platoon <paramref name="by"/> for <see cref="PlatoonGone.LostFight"/> (else -1);
    /// false when it is not there.
    /// </summary>
    public bool Remove(int id, PlatoonGone why, int by = -1)
    {
        if (!_platoons.Remove(id, out var p)) return false;

        _all = null;

        if (Noting) Note(p, PlatoonEvent.Removed, why, by);
        return true;
    }

    /// <summary>
    /// The first platoon in id order on which mod <paramref name="mod"/> set the tag <paramref name="tag"/> (<see cref="Platoon.ModTags"/>); null
    /// when none has. It looks through every platoon, so call it at a load or an event, not for each platoon every tick.
    /// </summary>
    public Platoon? FindByTag(string mod, string tag)
    {
        foreach (var p in _platoons.Values)
        {
            if (p.ModTags.TryGetValue(mod, out string? t) && string.Equals(t, tag, StringComparison.Ordinal)) return p;
        }

        return null;
    }

    /// <summary>
    /// The first platoon in id order whose shared tag is <paramref name="tag"/> (<see cref="Platoon.ModTag"/>); null when none has, or for an empty
    /// tag. It looks through every platoon, as <see cref="FindByTag(string, string)"/> does.
    /// </summary>
    public Platoon? FindByTag(string tag)
    {
        if (tag.Length == 0) return null;

        foreach (var p in _platoons.Values)
        {
            if (string.Equals(p.ModTag, tag, StringComparison.Ordinal)) return p;
        }

        return null;
    }

    /// <summary>
    /// Whether any platoon loaded, unloaded or was added since <see cref="TakeLoadChanges"/> last asked.
    /// </summary>
    volatile bool _loadChanges = true;

    /// <summary>
    /// Notes that a platoon loaded, unloaded or was added, so <see cref="PlatoonObservers"/> looks which.
    /// </summary>
    internal void NoteLoadChange() => _loadChanges = true;

    /// <summary>
    /// Whether a platoon may have loaded or unloaded since the last call.
    /// </summary>
    internal bool TakeLoadChanges()
    {
        bool changed = _loadChanges;
        _loadChanges = false;
        return changed;
    }

    /// <summary>
    /// Starts or stops noting changes for the platoon observers (<see cref="Noting"/>); starting marks every platoon as told whether it is loaded
    /// now, so nothing from before is told.
    /// </summary>
    internal void SetNoting(bool on)
    {
        if (on && !Noting) ForgetNotices();
        Noting = on;
        if (!on) _notices.Clear();
    }

    /// <summary>
    /// Notes a change for the platoon observers (only while <see cref="Noting"/>).
    /// </summary>
    internal void Note(Platoon p, PlatoonEvent kind, PlatoonGone gone = PlatoonGone.None, int by = -1)
    {
        if (Noting) _notices.Add(new PlatoonChange(kind, p, gone, by));
    }

    /// <summary>
    /// Drops the changes not told yet and marks every platoon as told whether it is loaded now: a loaded save's platoons are the world's start,
    /// not changes.
    /// </summary>
    internal void ForgetNotices()
    {
        _notices.Clear();
        foreach (var p in _platoons.Values) p.ToldLoaded = p.State == PlatoonState.Loaded;
    }

    /// <summary>
    /// Moves the changes not told yet into <paramref name="into"/> (cleared first), leaving none.
    /// </summary>
    internal void TakeNotices(List<PlatoonChange> into)
    {
        into.Clear();
        into.AddRange(_notices);
        _notices.Clear();
    }

    /// <summary>
    /// Adds the id counters and the platoons to the world's state hash.
    /// </summary>
    internal void Hash(ref StateHasher h)
    {
        h.Add(_platoons.Count);
        h.Add(_nextId);
        if (_nextReserved != int.MaxValue) h.Add(_nextReserved);   // only once used: a world without unmade squads hashes as before
        foreach (var p in _platoons.Values)
        {
            h.Add(p.Id);
            h.Add(p.Origin);
            h.Add(p.Faction);
            h.Add(p.Key);
            h.Add(p.Size);
            p.Purse.Hash(ref h);
            h.Add(p.Position);
            h.Add(p.Target);
            h.Add(p.GoingHome);
            h.Add(p.WaitLeft);
            h.Add((int)p.State);
            h.Add(p.SquadId);
            h.Add(p.UnloadAtTick);
            if (p.Held) h.Add(0x48656C64);   // only when held, so worlds without code mods hash as before
            if (p.Superseded) h.Add(0x53757065);   // only after a code mod's claim, so worlds without one hash as before
            if (p.Guest) h.Add(0x47756573);   // only for a guest, so worlds without town overrides hash as before

            if (p.RaidReinforcement)
            {
                h.Add(0x52616964);
                h.Add(p.RaidReleaseHour);
            }

            HashMod(ref h, p);
            if (p.Job != Ai.PlatoonJob.None || p.Point is not null)
            {
                // Only for platoons whose package gives an off-screen job, so worlds without AI packages hash as before.
                h.Add((int)p.Job);
                h.Add(p.Point.HasValue);
                h.Add(p.Point ?? default);
            }
            if (p.Stored is { } stored)
            {
                // Only for stored squads, so worlds without them hash as before.
                h.Add(stored.Members.Count);
                foreach (var m in stored.Members)
                {
                    h.Add(m.Position);
                    if (m.WithheldBy is { } mod) h.Add(0x57746864 ^ Rng.StableHash(mod));   // "Wthd": only while a code mod withholds one
                }

                if (stored.Dead.Count > 0)
                {
                    h.Add(0x44656164);
                    h.Add(stored.Dead.Count);
                }
                h.Add(stored.Anchor);
                h.Add(stored.Pinned);
            }
            if (p.Saved?.PatrolOrigin is { } origin) h.Add(origin);
            if (!p.IntactFlag) h.Add(0x496E7463);   // likewise while not intact
            if (p.MovedOut) h.Add(0x4D764F74);   // only once its house was bought, so worlds without a sale hash as before
            if (p.Persistent) h.Add(0x50657273);   // only a split-off prisoner's, likewise
            if (!p.CanRegenerate) h.Add(0x4E6F5267);   // only when cleared, so worlds without slave or prisoner platoons hash as before
            if (p.ModSplit) h.Add(0x4D53706C);   // only when split by a code mod, likewise
            if (p.SlaveCreated) h.Add(0x536C7650);
            if (p.MasterPlatoon >= 0) h.Add(p.MasterPlatoon);
            if (p.Dead) h.Add(0x44656164);   // only once declared dead, so worlds without one hash as before
            if (p.OrphanSeconds > 0) h.Add(p.OrphanSeconds);   // only while counting, so worlds without it hash as before
            if (p.Campaign is { } campaign)
            {
                // Only for campaign platoons, so worlds without them hash as before.
                h.Add(campaign.Faction);
                h.Add(campaign.Id);
                h.Add(p.CampaignGoal ?? default);
            }
            if (p.PlannedAgainst >= 0) h.Add(p.PlannedAgainst);   // only a squad made against a human faction, likewise
            if (p.Saved is { } saved)
            {
                // Only for a save's platoons, so worlds without them hash as before.
                h.Add(saved.Pinned);
                h.Add(saved.Touched);
            }
            p.SavedTown?.Hash(ref h);   // likewise, until the AI applies it
            p.Stay?.Hash(ref h);
        }
    }

    /// <summary>
    /// A code mod's marks on a platoon (<see cref="Platoon.ModSpawned"/>, <see cref="Platoon.ModTag"/>, its hold, <see cref="Platoon.ModTags"/>,
    /// <see cref="Platoon.ModGoal"/>), each only when set, so worlds without code mods hash as before.
    /// </summary>
    static void HashMod(ref StateHasher h, Platoon p)
    {
        if (p.ModSpawned) h.Add(0x4D6F6453);
        if (p.MemberCap > 0)
        {
            h.Add(0x43617020);
            h.Add(p.MemberCap);
        }
        if (p.ModSpawned && p.SpawnOverrides is { HasLookOverrides: true } overrides)
            overrides.HashLookOverrides(ref h);
        if (p.ModTag.Length > 0) Items.Inventory.HashTag(ref h, p.ModTag);
        HashModHold(ref h, p);
        if (p.ModTags.Count > 0) HashModTags(ref h, p.ModTags);

        if (p.ModGoal is null && p.ModFollow.IsNone) return;

        h.Add(0x476F616C);
        h.Add(p.ModGoal ?? default);
        h.Add(p.ModFollow);
    }

    /// <summary>
    /// The per-mod tags a save keeps (both mod id and tag not empty, as <see cref="Saving.ModTagSave.Write"/> writes them), so a save and load hash
    /// alike.
    /// </summary>
    static void HashModTags(ref StateHasher h, SortedDictionary<string, string> tags)
    {
        foreach (var (mod, tag) in tags)
        {
            if (mod.Length == 0 || tag.Length == 0) continue;

            h.Add(Rng.StableHash(mod));
            h.Add(Rng.StableHash(tag));
        }
    }

    /// <summary>
    /// A named hold's owner, the lasting id it follows and its told arrival, each only when set, so worlds without them hash as before.
    /// </summary>
    static void HashModHold(ref StateHasher h, Platoon p)
    {
        if (p.HoldOwner is { } owner) h.Add(Rng.StableHash(owner));
        if (!p.ModFollowLasting.IsNone) h.Add(p.ModFollowLasting.Value);
        if (p.ModArrived) h.Add(0x41727276);
    }
}