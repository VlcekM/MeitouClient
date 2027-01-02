using System.Numerics;
using System.Runtime.CompilerServices;
using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Save;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Items;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Saving;

/// <summary>
/// One character of a saved NPC platoon (docs/simulation.md "Saves"): the save's records, the character in the world while its platoon is made, and
/// what it was when the platoon last left the world (null fields: never made, the save's own state holds).
/// </summary>
public sealed class SavedMember
{
    /// <summary>
    /// The save's character.
    /// </summary>
    public required SaveCharacter Source { get; init; }
    /// <summary>
    /// The character's slot in its platoon (its handle's <c>I</c>): finds it in a copy of the save.
    /// </summary>
    public int Slot => Source.Handle.I;
    /// <summary>
    /// The character while its platoon is in the world; <see cref="CharacterId.None"/> otherwise.
    /// </summary>
    public CharacterId Live { get; set; } = CharacterId.None;
    /// <summary>
    /// Its body left the world (removed after death): the next save leaves it out.
    /// </summary>
    public bool Gone { get; set; }
    /// <summary>
    /// Dead when its platoon left the world: kept in the record and made again as a corpse (<c>FUN_1404ff410</c> writes the whole list); not counted
    /// as living.
    /// </summary>
    public bool Dead { get; set; }

    /// <summary>
    /// Where it stood and which way it faced when its platoon left the world (null: the save's place).
    /// </summary>
    public Vector3? Position { get; set; }
    /// <summary>
    /// The way it faced when its platoon left the world (see <see cref="Position"/>).
    /// </summary>
    public float Yaw { get; set; }
    /// <summary>
    /// Its stats when its platoon left the world (null: the save's).
    /// </summary>
    public CharacterStats? Stats { get; set; }
    /// <summary>
    /// Its medical state when its platoon left the world (null: the save's).
    /// </summary>
    public MedicalState? Medical { get; set; }
    /// <summary>
    /// Whether the member is dead, using its saved record until a medical state has been built.
    /// </summary>
    internal bool IsDead => Dead || (Medical?.Dead ?? Source.Medical?.Bools.GetValueOrDefault("dead") == true);
    /// <summary>
    /// Whether the member is knocked out, using its saved record until a medical state has been built.
    /// </summary>
    internal bool Unconscious => Medical?.Unconscious ?? Source.Medical?.Bools.GetValueOrDefault("unconcious") == true;
    /// <summary>
    /// The member's packed limb states (<see cref="SaveLimbs"/>), from its saved record until a medical state has been built.
    /// </summary>
    internal int LimbBits => Medical?.LimbBits ?? Source.Medical?.Ints.GetValueOrDefault(SaveLimbs.Key) ?? 0;
    /// <summary>
    /// Its inventory when its platoon left the world (null: the save's).
    /// </summary>
    public Inventory? Inventory { get; set; }
    /// <summary>
    /// Its appearance when its platoon left the world (null: the save's).
    /// </summary>
    public CharacterAppearance? Look { get; set; }
    /// <summary>
    /// Its race when its platoon left the world (null: use <see cref="Look"/> or the save's).
    /// </summary>
    public RaceData? Race { get; set; }
    /// <summary>
    /// Its bounties when its platoon left the world (null: the save's).
    /// </summary>
    public Crime.BountyLedger? Bounties { get; set; }
    /// <summary>
    /// Its detached cold state when its platoon left the world (null: never left, wiped without unloading, or in the world now).
    /// </summary>
    public CharacterCold? Cold { get; set; }
    /// <summary>
    /// Whether it led its squad when its platoon left the world.
    /// </summary>
    public bool Leader { get; set; }
    /// <summary>
    /// The code mod (its manifest id) withholding it while its platoon is out of the world (<see cref="Population.WithheldResidents"/>); null for
    /// none. Its platoon is made without it, and it stays withheld. Not saved: a save writes it as a member.
    /// </summary>
    public string? WithheldBy { get; set; }

    /// <summary>
    /// The one way a member leaving the world is kept: its place, body, kit, look, race and bounties as they are on its live character, which it no
    /// longer names.
    /// </summary>
    internal void KeepFrom(CharacterCold cold, in CharacterHot hot)
    {
        Position = hot.Position;
        Yaw = hot.Yaw;
        Stats = cold.Stats;
        Medical = cold.Medical;
        Inventory = cold.Inventory;
        Look = cold.Appearance;
        Race = cold.BaseRace;
        Bounties = cold.Bounties;
        if (cold.DiedTick >= 0 || cold.Medical is { Dead: true }) Dead = true;

        Live = CharacterId.None;
    }
}

/// <summary>
/// An NPC platoon of a loaded save that the world keeps as itself (docs/simulation.md "Saves"): a <see cref="Platoon"/> stand-in until a zone near it
/// is active, then its saved characters (not ones made again from the template), and back to a stand-in that remembers them. <see cref="Pinned"/>
/// platoons are their town's own (residents, bar squads, slaves, farm animals): they never travel, and a town holding any makes no squads of its own.
/// </summary>
public sealed class SavedPlatoon
{
    /// <summary>
    /// Set on platoons Meitou writes with the town they belong to now as <c>basetown</c> (replacement-aware, as the original's).
    /// </summary>
    public const string BaseTownKey = "meitou basetown";

    /// <summary>
    /// Stable key of a civic building created at runtime, which has no original level handle.
    /// </summary>
    internal const string ProjectHomeKey = "meitou project home";

    /// <summary>
    /// Set on a platoon a code mod moved to its town as a guest (<see cref="Platoon.Guest"/>); its <c>basetown</c> and <c>hometown</c> name the host
    /// town, so the game reads it as one of that town's.
    /// </summary>
    public const string GuestKey = "meitou guest";
    /// <summary>
    /// Set on a town platoon others were made in place of while it was in the world (<see cref="Platoon.Superseded"/>).
    /// </summary>
    internal const string SupersededKey = "meitou superseded";
    /// <summary>
    /// On an unloaded guest (<see cref="GuestKey"/>), and on a squad a code mod drafted (<see cref="Platoon.ModDrafted"/>) while it is out of the
    /// world: the platoon place, x and z, its members' saved places belong to (a guest's old town, where a drafted one was last seen); read back
    /// as <see cref="Anchor"/>, so they come along with the platoon.
    /// </summary>
    public const string GuestAnchorKey = "meitou guest anchor";
    /// <summary>
    /// Original spawn point of a server's wild sector patrol.
    /// </summary>
    internal const string PatrolOriginKey = "meitou patrol origin";
    /// <summary>
    /// The fixed patrol origin across loads and activations, independent of the platoon's latest position.
    /// </summary>
    internal Vector2? PatrolOrigin { get; set; }
    /// <summary>
    /// Set on a platoon that was split off another (<see cref="PopulationSystem.SplitOff"/>), beside its <c>separated</c> hand, which is null once
    /// the platoon it was split from is gone.
    /// </summary>
    public const string SplitOffKey = "meitou split off";
    /// <summary>
    /// Backing field for <see cref="LegacyBaseTown"/>.
    /// </summary>
    bool _legacyBaseTown;

    /// <summary>
    /// A platoon of an older Meitou save: its <c>basetown</c> is the placement's own id even in a replaced town, so it is taken to fit (the
    /// original's test is not applied). Cleared if a kept town change retags the platoon to an explicit TOWN version.
    /// </summary>
    public bool LegacyBaseTown { get => _legacyBaseTown; init => _legacyBaseTown = value; }

    /// <summary>
    /// Marks <see cref="LegacyBaseTown"/> false after a kept town change writes an explicit <c>basetown</c>.
    /// </summary>
    internal void ClearLegacyBaseTown() => _legacyBaseTown = false;
    /// <summary>
    /// TOWN id written by a kept town change (<see cref="PopulationSystem.ApplyTownVersion(World, int, string, bool)"/>) in this session; kept out
    /// of <see cref="Source"/> so concurrent <see cref="SaveCapture.PrepareBase"/> clones stay race-free.
    /// </summary>
    internal string? RetaggedBaseTown { get; set; }
    /// <summary>
    /// The save's platoon.
    /// </summary>
    public required SavePlatoon Source { get; init; }
    /// <summary>
    /// <see cref="Separated"/> as first read, boxed so that threads reading at once see it whole.
    /// </summary>
    StrongBox<Hand>? _separated;
    /// <summary>
    /// The <c>separated</c> hand of <see cref="Source"/>'s record: the platoon it was split from (read once).
    /// </summary>
    internal Hand Separated => (_separated ??= new StrongBox<Hand>(Hand.Read(Source.Record, "separated"))).Value;
    /// <summary>
    /// Whether <see cref="Source"/>'s record says it was split off another platoon: a non-null <c>separated</c> hand, or our own mark
    /// (<see cref="SplitOffKey"/>).
    /// </summary>
    internal bool SplitOff => !Separated.IsNull || Source.Record.Bools.GetValueOrDefault(SplitOffKey);
    /// <summary>
    /// <see cref="OwnPersistent"/> as first read (null: not yet), boxed so that threads reading at once see it whole.
    /// </summary>
    StrongBox<bool>? _ownPersistent;
    /// <summary>
    /// Whether <see cref="Source"/>'s record says <c>persistent</c> without an occupation having set it (<see cref="PackageSave.OwnPersistent"/>;
    /// read once: a save is written to a copy of the records).
    /// </summary>
    internal bool OwnPersistent => (_ownPersistent ??= new StrongBox<bool>(PackageSave.OwnPersistentIn(Source.Record))).Value;
    /// <summary>
    /// The save's platoon name.
    /// </summary>
    public string Name => Source.Name;
    /// <summary>
    /// Whether the platoon is its town's own (see the class remarks).
    /// </summary>
    public required bool Pinned { get; init; }
    /// <summary>
    /// The world's stand-in (-1 once it is gone: its squad was wiped out).
    /// </summary>
    public int PlatoonId { get; set; } = -1;
    /// <summary>
    /// The squad id its members were stored from (-1: none yet), so slaves obeying it are pointed to the squad it comes back as.
    /// </summary>
    public int SquadId { get; set; } = -1;
    /// <summary>
    /// The platoon's characters in the save's order.
    /// </summary>
    public List<SavedMember> Members { get; } = [];
    /// <summary>
    /// The platoon position the members' stored positions belong to: a stand-in that travelled since takes them along.
    /// </summary>
    public Vector2 Anchor { get; set; }
    /// <summary>
    /// The <see cref="World.ClockTick"/> its characters last left the world (-1: never in it).
    /// </summary>
    public long StoredTick { get; set; } = -1;
    /// <summary>
    /// Despawned off screen, as the original does with a platoon it does not keep (the Faithful <see cref="PopulationSystem.KeepRoamers"/>): a save
    /// leaves it out.
    /// </summary>
    public bool Despawned { get; set; }
    /// <summary>
    /// Set on a platoon created by <see cref="PopulationSystem.SplitUnloadedPlatoon"/> so reload keeps <see cref="Platoon.SlaveCreated"/> false
    /// even when <c>canref</c> is false and <c>separated</c> is null.
    /// </summary>
    public const string ModSplitKey = "meitou mod split";
    /// <summary>
    /// Its characters were in the world at least once: a capture writes them.
    /// </summary>
    public bool Touched { get; set; }
    /// <summary>
    /// Rehomed to another town in this session (<see cref="PopulationSystem.RehomePlatoon"/>), so a save over a pre-cloned base drops its old-town
    /// shop, imprisoned flag and bed/cage links before any live host-town state is written back.
    /// </summary>
    internal bool Rehomed { get; set; }
    /// <summary>
    /// One or more members were split out while unloaded (<see cref="PopulationSystem.SplitUnloadedPlatoon"/>), so a capture prunes gone members
    /// without marking the whole platoon touched.
    /// </summary>
    internal bool Pruned { get; set; }
    /// <summary>
    /// Original and current faction ids/name from an unloaded defection (<see cref="Defection.DefectPlatoon"/>); kept out of the immutable loaded
    /// save records so concurrent <see cref="SaveCapture.PrepareBase"/> clones stay race-free.
    /// </summary>
    internal (string FromId, string ToId, string ToName)? UnloadedDefection { get; set; }
    /// <summary>
    /// A wild platoon (docs/formats/save.md "Wild and nest platoons"): a nest's (<see cref="Nest"/> set) or a homeless one (a sector's); null for a
    /// town's.
    /// </summary>
    public WildKind? Wild { get; init; }
    /// <summary>
    /// The save's nest its <c>hometown</c> names (a nest platoon).
    /// </summary>
    public SavedNest? Nest { get; init; }
    /// <summary>
    /// The population's wild site it counts against (set when the wild layout is made; -1: none, e.g. a world without biome data).
    /// </summary>
    public int WildSite { get; set; } = -1;
    /// <summary>
    /// Its squad's shop when its characters last left the world (<see cref="ShopSave"/>); null: none, or never in the world (the save's is read when
    /// it is made).
    /// </summary>
    public Trading.Shop? Shop { get; set; }
    /// <summary>
    /// Its contract and <c>change AI</c>: the save's until its squad first leaves the world (<see cref="SavedAi"/>), then the squad's. Read in
    /// parallel by the off-screen step.
    /// </summary>
    public AiSave? Ai
    {
        get => Volatile.Read(ref _aiSet) ? _ai : SavedAi();
        set
        {
            _ai = value;
            Volatile.Write(ref _aiSet, true);
        }
    }
    /// <summary>
    /// The AI written over the save's (see <see cref="Ai"/>).
    /// </summary>
    AiSave? _ai;
    /// <summary>
    /// Whether <see cref="_ai"/> was set.
    /// </summary>
    bool _aiSet;
    /// <summary>
    /// The save's AI once read from the record (<see cref="SavedAi"/>); kept apart from <see cref="_ai"/> so a read racing a write never covers it.
    /// </summary>
    AiSave? _savedAi;
    /// <summary>
    /// Whether <see cref="_savedAi"/> was read.
    /// </summary>
    bool _savedAiRead;
    /// <summary>
    /// The clans' characters its contract names as mission target and employer, from the clans' sidecar, set when it is registered
    /// (<see cref="SavedPopulation.Register"/>): the original's files cannot name a clan's character, so the record holds the null handle.
    /// </summary>
    internal (Hand Target, Hand Employer) ClanContract { get; set; } = (Hand.Null, Hand.Null);
    /// <summary>
    /// What its squad remembered when it last left the world (<see cref="MemorySet"/>; else the record's keys are the memory, read when its squad is
    /// made).
    /// </summary>
    public Dialogue.SquadMemoryData? Memory { get; set; }
    /// <summary>
    /// Whether <see cref="Memory"/> holds the squad's memory (else the record's keys do).
    /// </summary>
    public bool MemorySet { get; set; }

    /// <summary>
    /// The save's AI (<see cref="AiSave.Read"/>), read once: the running game writes its AI keys only on the copy a save is captured into, so the
    /// record's never change. Two first readers at once read equal values.
    /// </summary>
    AiSave? SavedAi()
    {
        if (Volatile.Read(ref _savedAiRead)) return _savedAi;

        var read = AiSave.WithClanContract(AiSave.Read(Source.Record), ClanContract);
        _savedAi = read;
        Volatile.Write(ref _savedAiRead, true);
        return read;
    }
}

/// <summary>
/// A nest of the save: an entry of <c>quick.save</c>'s GAMESTATE_TOWN_INSTANCE_LIST (id, TOWN record, position) and its <c>Nest state</c>
/// GAMESTATE_TOWN, whose type-85 <c>hand</c> is what nest platoons name as <c>hometown</c> (docs/formats/save.md "Nests").
/// </summary>
public sealed record SavedNest(string Instance, string TownId, Vector3 Position, Hand Handle, FcsRecord State);

/// <summary>
/// What a world loaded from a save needs to make the save's NPC platoons later (<see cref="World.Saved"/>), and the platoons themselves.
/// </summary>
public sealed class SavedPopulation
{
    /// <summary>
    /// The save was written by Meitou (its CAMERA holds the seed key): its platoons without <see cref="SavedPlatoon.BaseTownKey"/> predate the
    /// replacement-aware <c>basetown</c>.
    /// </summary>
    public bool MeitouWritten { get; init; }

    /// <summary>
    /// The town sites with a resident platoon (one with a <c>homebuilding</c>) the save names that stayed in the save only (its <c>basetown</c>
    /// is no TOWN of the data, as a removed mod's): the original's resident handle that resolves to no platoon, which keeps the town from being
    /// wiped out (docs/game/factions-squads-towns.md "Town wipe").
    /// </summary>
    public HashSet<int> UnplacedResidents { get; } = [];

    /// <summary>
    /// The save's handle table.
    /// </summary>
    public required SaveHandles Handles { get; init; }
    /// <summary>
    /// The building instance id of each save record that is an instance's state.
    /// </summary>
    public required IReadOnlyDictionary<FcsRecord, string> InstanceOf { get; init; }
    /// <summary>
    /// The instance ids of <see cref="InstanceOf"/>, as a set (made on first use).
    /// </summary>
    public IReadOnlySet<string> InstanceIds => _instanceIds ??= new(InstanceOf.Values, StringComparer.Ordinal);
    /// <summary>
    /// The set behind <see cref="InstanceIds"/> (null until first used).
    /// </summary>
    HashSet<string>? _instanceIds;
    /// <summary>
    /// The appearances the save's characters are made with; null: none.
    /// </summary>
    public IAppearanceSource? Appearances { get; init; }
    /// <summary>
    /// The save's clock, which is world tick 0 (bounty timers are read against it).
    /// </summary>
    public SaveClock Clock { get; init; }
    /// <summary>
    /// The player's faction index (-1: none).
    /// </summary>
    public int PlayerFaction { get; init; } = -1;
    /// <summary>
    /// The squads' memories (the dialogue system's; null: none), which the platoons' <c>tags</c> keys are restored into when their squads are made.
    /// </summary>
    public Dialogue.SquadMemory? Memory { get; set; }
    /// <summary>
    /// The characters made from the save by their handle's container and slot, for the memory keys that name them.
    /// </summary>
    public Dictionary<(int C, int I), CharacterId> Spawned { get; } = [];
    /// <summary>
    /// Cross-file carries by full character handle, including serials.
    /// </summary>
    public IReadOnlyDictionary<Hand, (Hand Partner, bool Carrier)>? ClanCarries { get; set; }

    /// <summary>
    /// The member who brought each tagged character when accepting a faction invite.
    /// </summary>
    internal IReadOnlyDictionary<Hand, string>? JoinedWith { get; set; }

    /// <summary>
    /// The clan-owned slaves the clans' sidecar names, by the slave's handle (container and slot): the owning clan's faction number and the owner
    /// character's handle (<see cref="ClanSave"/>; the original's files cannot name a clan).
    /// </summary>
    public Dictionary<(int C, int I), (int Faction, Hand Slaver)> ClanSlaves { get; } = [];
    /// <summary>
    /// What squads remember of the clans, by platoon record id, from the clans' sidecar: the rows are merged into the memory read from the platoon.
    /// </summary>
    public Dictionary<string, List<Dialogue.SquadMemoryData.FactionItem>> ClanMemory { get; } = new(StringComparer.Ordinal);
    /// <summary>
    /// Per-clan dialogue locks held on NPCs, by character handle (container and slot), from the clans' sidecar.
    /// </summary>
    public Dictionary<(int C, int I), List<(int Ordinal, string Dialogue, bool Locked)>> ClanDialogueLocks { get; } = [];
    /// <summary>
    /// The contracts' mission targets and employers that are clans' characters, by platoon record id, from the clans' sidecar (the record's keys
    /// hold the null handle).
    /// </summary>
    public Dictionary<string, (Hand Target, Hand Employer)> ClanContracts { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// The clans' characters a platoon record's contract names as its mission target and employer (<see cref="ClanContracts"/>; null handles when
    /// none).
    /// </summary>
    public (Hand Target, Hand Employer) ClanContractOf(FcsRecord platoon) =>
        ClanContracts.GetValueOrDefault(platoon.StringId, (Hand.Null, Hand.Null));

    /// <summary>
    /// Keeps a save's NPC platoon the world made (<see cref="Platoons"/>, <see cref="ByName"/>), with the clans' characters its contract names.
    /// </summary>
    internal void Register(SavedPlatoon sp)
    {
        sp.ClanContract = ClanContractOf(sp.Source.Record);
        Platoons.Add(sp);
        ByName[sp.Name] = sp;
    }

    /// <summary>
    /// The character a handle of the save names, when it is in the world (null otherwise).
    /// </summary>
    public CharacterId? CharacterOf(Hand h) => !h.IsNull && Spawned.TryGetValue((h.C, h.I), out var id) ? id : null;
    /// <summary>
    /// The save's NPC platoons the world keeps.
    /// </summary>
    public List<SavedPlatoon> Platoons { get; } = [];
    /// <summary>
    /// The member of a save's NPC platoon a character was made from; null for a character of the player's platoons.
    /// </summary>
    public SavedMember? MemberOf(SavedCharacterLink link) =>
        Platoons.FirstOrDefault(sp => sp.Name == link.PlatoonName)?.Members.FirstOrDefault(m => m.Slot == link.Slot);

    /// <summary>
    /// A character made from one of the save's platoons leaves it for another squad (a captive split off, a recruit, a bought slave): it leaves the
    /// platoon's record, as the original's split moves the character into the new platoon (<c>FUN_14079c1c0</c>), and a save writes it with its new
    /// squad. Kept in the old record it came back only with its home squad, so a kidnapped town character was gone after a load (#622); a recruit
    /// was kept by the record's unload and made again with it, a second copy of a unique recruit (#701).
    /// </summary>
    public void Leave(CharacterCold cold)
    {
        if (cold.Save is not { } link || MemberOf(link) is not { } member) return;

        member.Gone = true;
        member.Cold = null;
        member.Live = CharacterId.None;
        Spawned.Remove((member.Source.Handle.C, member.Source.Handle.I));
    }

    /// <summary>
    /// What a platoon record's squad remembers: the record's keys (<see cref="MemorySave"/>)
    /// and, from the sidecar, its memory of the clans. <see cref="ResolveMemories"/> follows once the squad has it.
    /// </summary>
    public Dialogue.SquadMemoryData? ReadMemory(FcsRecord platoon)
    {
        var data = MemorySave.Read(platoon, CharacterOf, h => Remembered(h).Count > 0);
        if (!ClanMemory.TryGetValue(platoon.StringId, out var others)) return data;

        data ??= new();
        data.Others.AddRange(others);
        return data;
    }

    /// <summary>
    /// The squads' memories name the people of the save who are in the world now (docs/formats/save.md "Squad memory").
    /// </summary>
    internal void ResolveMemories() => Memory?.Meet(h => [.. Remembered(h).Select(c => CharacterOf(c.Handle)).OfType<CharacterId>()]);

    /// <summary>
    /// The characters of the save a squad memory's handle names: the one of a character's handle, every member for the original's key of a squad
    /// (a character handle of the platoon's container and serial with slot 0, which no character has).
    /// </summary>
    IReadOnlyList<SaveCharacter> Remembered(Hand h)
    {
        if (h.Type != (int)FcsRecordType.Character) return [];

        if (h.I != 0) return Handles.Character(h) is { } one && one.Handle.Cs == h.Cs ? [one] : [];

        return Handles.Platoon(h with { Type = (int)FcsRecordType.Platoon }) is { } squad && squad.Handle.Cs == h.Cs ? squad.Characters : [];
    }

    /// <summary>
    /// Makes a slave whose owner is a clan one again: the owner faction and, once it is in the world, the owner character (the original's file
    /// names neither). Nothing for a character the sidecar does not list.
    /// </summary>
    public void ApplyClanSlave(SaveCharacter sc, CharacterCold cold)
    {
        if (cold.SlaveState == 0 || !ClanSlaves.TryGetValue((sc.Handle.C, sc.Handle.I), out var owned)) return;

        cold.SlaveOwner = owned.Faction;
        if (cold.Save is not { } link) return;

        // As SlaveSave.Read does for an owner it knows: the owner character when the row names one, else it is looked for among the squads.
        link.SlaverLost = owned.Slaver.IsNull && cold.SlaveState == 1;
        if (!owned.Slaver.IsNull) link.Slaver = owned.Slaver;
    }

    /// <summary>
    /// Applies the per-clan dialogue locks saved in the clans' sidecar for <paramref name="sc"/> onto <paramref name="cold"/>.
    /// </summary>
    public void ApplyClanDialogueLocks(SaveCharacter sc, CharacterCold cold)
    {
        if (!ClanDialogueLocks.TryGetValue((sc.Handle.C, sc.Handle.I), out var locks)) return;

        var map = cold.ClanDialogueLocks ??= new(Dialogue.DialogueSystem.ClanKeyComparer);
        foreach (var (ordinal, dialogue, locked) in locks) map[(ordinal, dialogue)] = locked;
    }

    /// <summary>
    /// The save's nests in list order: the wild layout takes them before rolling more (empty: none, e.g. a Meitou save from before nests were
    /// written).
    /// </summary>
    public List<SavedNest> Nests { get; } = [];
    /// <summary>
    /// The save's wiped-out nests (<c>ded</c>) in list order, which do not stand in the world (docs/formats/save.md "Nests"): the wild layout rolls
    /// others in their stead and keeps off their places.
    /// </summary>
    public List<SavedNest> WipedNests { get; } = [];
    /// <summary>
    /// <see cref="Nests"/> and <see cref="WipedNests"/> together, in list order.
    /// </summary>
    internal List<SavedNest> NestEntries { get; } = [];
    /// <summary>
    /// The save's town states (not nests) by their placement's instance id: the towns' pools come from them (<c>pop</c>, <c>popd</c>, <c>started</c>,
    /// ...).
    /// </summary>
    public Dictionary<string, FcsRecord> TownStates { get; } = new(StringComparer.Ordinal);
    /// <summary>
    /// Platoon names to their entry.
    /// </summary>
    public Dictionary<string, SavedPlatoon> ByName { get; } = new(StringComparer.Ordinal);
    /// <summary>
    /// The save's WAR_SAVESTATEs by FACTION id: the war managers read them at the first look (<see cref="WarSave"/>).
    /// </summary>
    public Dictionary<string, FcsRecord> Wars { get; } = new(StringComparer.Ordinal);
    /// <summary>
    /// The save's <c>prosperity</c> of each faction by FACTION id: the population starts the faction's there (<see cref="PopulationSystem"/>), else
    /// at its cap.
    /// </summary>
    public Dictionary<string, float> Prosperity { get; } = new(StringComparer.Ordinal);
    /// <summary>
    /// Town handles (container and serial) to the placed town they name, for the war states' targets and homes.
    /// </summary>
    public Dictionary<(int C, int CS), int> TownSites { get; } = [];
    /// <summary>
    /// Platoon handles (container and serial) to the world's platoon made for them, town and wild alike (<c>SaveLoader.AddPlatoon</c>); read
    /// through <see cref="PlatoonOf(World, ValueTuple{int, int}, bool)"/>.
    /// </summary>
    public Dictionary<(int C, int CS), int> PlatoonIds { get; } = [];

    /// <summary>
    /// The world's platoon a save's platoon handle (container and serial) names; null when the load made none for it, or when it is a wild stand-in
    /// and <paramref name="wild"/> is false (for what the live rules never let be wild: a campaign's member, a split's parent, a slave squad's
    /// master). The one way to read a saved platoon handle; never index <see cref="PlatoonIds"/> directly.
    /// </summary>
    public Platoon? PlatoonOf(World world, (int C, int CS) key, bool wild = true) =>
        PlatoonIds.TryGetValue(key, out int id) && world.Platoons.Find(id) is { } p && (wild || !p.Wild) ? p : null;

    /// <summary>
    /// <see cref="PlatoonOf(World, ValueTuple{int, int}, bool)"/> for a handle; null for a null handle.
    /// </summary>
    public Platoon? PlatoonOf(World world, Data.Save.Hand hand, bool wild = true) => hand.IsNull ? null : PlatoonOf(world, (hand.C, hand.Cs), wild);
    /// <summary>
    /// The player platoons' handles (container and serial) to the squad each was loaded as.
    /// </summary>
    public Dictionary<(int C, int CS), int> PlayerSquads { get; } = [];
    /// <summary>
    /// Each slave a platoon's saved slave list names (<see cref="SlaveListSave"/>), by its handle's container and slot, to that platoon's handle
    /// (container and serial): the slave's master until <see cref="Kidnap.CaptiveSystem"/> finds the platoon's squad in the world.
    /// </summary>
    public Dictionary<(int C, int I), (int C, int CS)> ListedSlaves { get; } = [];
    /// <summary>
    /// Items made from the save whose <c>ownedby</c> names a character of another faction than their holder's (docs/game/economy.md "Fencing,
    /// stealing and smuggling"): stolen from that faction at once, and from the character itself once it is in the world
    /// (<see cref="ResolveOwners"/>).
    /// </summary>
    readonly List<(ItemInstance Item, Hand Owner, StolenMark Interim)> _owners = [];
    /// <summary>
    /// Loose items, by id, with no stolen mark whose <c>ownedby</c> names a character (<see cref="NoteOwner"/>).
    /// </summary>
    readonly List<(int Id, Hand Owner)> _groundOwners = [];

    /// <summary>
    /// Marks the items of a character just made that were stolen from another faction than <paramref name="holderFaction"/>: the faction of the
    /// character of the save their <c>ownedby</c> names, else Meitou's <see cref="SaveItem.StolenFromKey"/> (a mark naming no saved character).
    /// </summary>
    internal void NoteOwners(Inventory inventory, int holderFaction, PopulationData data)
    {
        foreach (var item in inventory.All())
        {
            if (item.Saved is not { } r) continue;

            var h = Hand.Read(r, "ownedby");
            var owner = h.Type == (int)FcsRecordType.Character ? Handles.Character(h) : null;
            int faction = owner is not null ? data.FactionIndex(owner.Platoon.FactionId) : SavedKit.StolenFrom(r, data);
            if (faction < 0 || faction == holderFaction) continue;

            item.Mark = StolenMark.OfFaction(faction);
            if (owner is null) continue;

            item.PendingOwner = faction;
            lock (_owners) _owners.Add((item, h, item.Mark));
        }
    }

    /// <summary>
    /// Notes the character of the save that the <c>ownedby</c> of the loose <paramref name="item"/> (<see cref="GroundItem.Id"/>
    /// <paramref name="id"/>) names, for <see cref="ResolveOwners"/>: a stolen item's mark gets it, another item its
    /// <see cref="GroundItem.Owner"/>.
    /// </summary>
    internal void NoteOwner(ItemInstance item, int id)
    {
        if (item.Saved is not { } r) return;

        var h = Hand.Read(r, "ownedby");
        if (h.Type != (int)FcsRecordType.Character || Handles.Character(h) is null) return;

        lock (_owners)
        {
            if (item.Mark == StolenMark.None)
            {
                _groundOwners.Add((id, h));
                return;
            }

            item.PendingOwner = item.StolenFrom;
            _owners.Add((item, h, item.Mark));
        }
    }

    /// <summary>
    /// Gives each noted item whose owner is now in the world the whole mark (the owner and its squad); one whose mark changed since is dropped from
    /// the list.
    /// </summary>
    internal void ResolveOwners(World world)
    {
        lock (_owners)
        {
            _owners.RemoveAll(o =>
            {
                if (o.Item.Mark != o.Interim) return true;

                if (InWorld(world, o.Owner) is not var (id, cold)) return false;

                (o.Item.Mark, o.Item.OwnerFromSave, o.Item.PendingOwner) = (StolenMark.Of(cold, id), true, -1);
                return true;
            });
            _groundOwners.RemoveAll(o =>
            {
                if (InWorld(world, o.Owner) is not var (_, cold)) return false;

                world.GroundItems.SetOwner(o.Id, cold);
                return true;
            });
        }
    }

    /// <summary>
    /// The character of the save <paramref name="h"/> names, once it is in the world.
    /// </summary>
    (CharacterId Id, CharacterCold Cold)? InWorld(World world, Hand h) =>
        CharacterOf(h) is { } id && world.Characters.TryResolveNext(id, out int slot) && world.Characters.Cold(slot) is { } cold ? (id, cold) : null;

    /// <summary>
    /// Lines for the host's log (each platoon made, characters left out); taken by <see cref="TakeLog"/>.
    /// </summary>
    readonly List<string> _log = [];
    /// <summary>
    /// Adds a line to the host's log (any thread).
    /// </summary>
    internal void Log(string line) { lock (_log) _log.Add(line); }

    /// <summary>
    /// Takes the log's lines and empties it.
    /// </summary>
    public List<string> TakeLog()
    {
        lock (_log)
        {
            var list = new List<string>(_log);
            _log.Clear();
            return list;
        }
    }
}

/// <summary>
/// What a saved character's records give, read without touching the world (the population's build thread does it for NPC platoons).
/// </summary>
internal sealed record SavedParts(SaveCharacter Source, GameRecord Record, RaceData? Race, CharacterStats? Stats, MedicalState? Medical,
    IReadOnlyList<SaveItem> Items,
    Inventory? Inventory, CharacterAppearance? Look);

/// <summary>
/// Making characters from a save: the player's platoons at load (<see cref="SaveLoader"/>) and NPC platoons when their zone loads
/// (<see cref="PopulationSystem"/>).
/// </summary>
internal static class SavedCharacters
{
    #region Characters

    /// <summary>
    /// The CHARACTER (Exile) a saved character whose record the game data lacks is made from (the original's platoon file load).
    /// </summary>
    const string DeletedCharacterStandIn = "136-gamedata.quack";

    /// <summary>
    /// The items a saved character's INVENTORY_STATE holds (empty without one).
    /// </summary>
    public static List<SaveItem> SavedItemsOf(SaveCharacter sc) =>
        sc.Inventory is { } invState && sc.Platoon.File is { } platoonFile ? SaveInventory.Read(platoonFile, invState) : [];

    /// <summary>
    /// Reads a character's race, stats, medical state, items and look. Null (with a note) when the game data lacks its record.
    /// </summary>
    public static SavedParts? Read(SaveCharacter sc, string platoonName, PopulationData data, IAppearanceSource? appearances,
        Dictionary<string, RaceData?> races, Dictionary<string, BodyPartTemplate?> parts, Action<string>? note)
    {
        if (RecordOf(sc, platoonName, data.Db, note) is not { } record) return null;

        RaceData? race = RaceOf(sc, record, data.Db, races);
        CharacterStats? stats = sc.Stats is null ? null : CharacterStats.ReadSave(sc.Stats.Floats);
        MedicalState? medical = null;

        if (race is not null && sc.Medical is not null)
        {
            medical = MedicalState.ReadSave(race, sc.Medical.Floats, sc.Medical.Bools, sc.Medical.Strings, id => PartOf(id, data.Db, parts),
                sc.Medical.Ints);
            SavedLimbs.Apply(medical, sc.Platoon.File, sc.Medical, data.Items);
        }

        // The kit: a character with an INVENTORY_STATE gets its items, none when it is empty (the original loads an emptied inventory empty and saves
        // it so again: a dog saved with nothing does not get its death items back), and its look is its saved appearance wearing them. So a Meitou
        // save written before items were (2026-10-08 to 10-14, empty states) loads its characters with nothing. One without the state keeps the old
        // rule for its clothes: rolled from the handle's serial, with the inventory a new character of the look would have.
        var savedItems = SavedItemsOf(sc);
        var handle = sc.Handle;
        string ownerId = sc.OwnerFactionId;
        CharacterAppearance? look = null;
        int serial = handle.S & 0x7FFFFFFF;

        // The shave the character will have (SlaveSave.Read): the saved one, else the record's when it has no state record.
        bool? shaved = sc.GameState is { } state ? state.Bools.GetValueOrDefault(SlaveSave.ShavedKey) : null;

        if (sc.Inventory is not null && appearances is { } source
            && SavedKit.LoadoutOf(sc.Appearance, savedItems, data.Db, serial, null, null) is { } kit)
        {
            SavedKit.SetLimbs(kit, medical, data.Db, null);
            look = source.Create(sc.RecordId, kit, shaved);
        }

        look ??= record.Type == FcsRecordType.AnimalCharacter && race is not null
            ? appearances?.Create(sc.RecordId, ownerId.Length > 0 ? ownerId : null, serial, null, race.StringId)
            : appearances?.Create(sc.RecordId, ownerId.Length > 0 ? ownerId : null, serial);

        // With no saved items the look's clothes (rolled, or none for an empty INVENTORY_STATE) go on the saved body and face (the
        // CHARACTER_APPEARANCE holds the whole look).
        if (savedItems.Count == 0 && appearances is { } again && look?.Loadout is { } rolled)
        {
            var worn = SavedKit.Wear(rolled, sc.Appearance, data.Db);
            if (worn is null && medical is { LimbBits: not 0 } or { Decapitated: true }) worn = SavedKit.Copy(rolled);

            if (worn is not null)
            {
                SavedKit.SetLimbs(worn, medical, data.Db, null);
                look = again.Create(sc.RecordId, worn, shaved) ?? look;
            }
        }

        return new SavedParts(sc, record, race, stats, medical, savedItems, null, look);
    }

    /// <summary>
    /// A member made again after its platoon left the world: what it was then, the race and record from the data.
    /// </summary>
    public static SavedParts? Again(SavedMember m, PopulationData data, Dictionary<string, RaceData?> races)
    {
        var sc = m.Source;
        if (data.Db.Find(sc.RecordId) is not { } record) return null;

        return new SavedParts(sc, record, RaceOf(m, record, data.Db, races), m.Stats, m.Medical, [], m.Inventory, m.Look);
    }

    /// <summary>
    /// Makes the character in the world, in <paramref name="squad"/>, at <paramref name="position"/> facing <paramref name="yaw"/>: its name, faction
    /// (the save's owner, else <paramref name="fallbackFaction"/>), body (the saved stats and medical state; the inventory and fighter from its
    /// items), bounties, crime marks, the player's orders for a player character, and its bed or cage. The caller adds it to the squad.
    /// </summary>
    public static CharacterId Make(World world, SavedParts p, string platoonName, Squad squad, int fallbackFaction, int playerFaction,
        bool playerPlatoon, Vector3 position, float yaw,
        CharacterTask task, byte mode, PopulationData data, CharacterAssembly assembly, SavedPopulation context, Crime.BountyLedger? bounties,
        List<string>? notes) =>
        Make(world, p, platoonName, squad, fallbackFaction, playerFaction, playerPlatoon, position, yaw, task, mode, data, assembly, context,
            bounties, notes, sp: null);

    /// <summary>
    /// Internal overload of <see cref="Make(World, SavedParts, string, Squad, int, int, bool, Vector3, float, CharacterTask, byte, PopulationData,
    /// CharacterAssembly, SavedPopulation, Crime.BountyLedger?, List{string}?)"/> that honors <paramref name="sp"/>'s rehomed held-state skip and
    /// unloaded defection before item ownership and spawning.
    /// </summary>
    internal static CharacterId Make(World world, SavedParts p, string platoonName, Squad squad, int fallbackFaction, int playerFaction,
        bool playerPlatoon, Vector3 position, float yaw,
        CharacterTask task, byte mode, PopulationData data, CharacterAssembly assembly, SavedPopulation context, Crime.BountyLedger? bounties,
        List<string>? notes, SavedPlatoon? sp)
    {
        var sc = p.Source;
        var race = p.Race;
        var stats = p.Stats;
        var medical = p.Medical;

        // The original seats a character on the mesh when its movement is made (docs/game/pathfinding.md "Made on the mesh").
        float? seat = world.Walkability.SeatHeight(position.X, position.Z, position.Y);
        if (seat is { } floor) position.Y = floor;

        float athletics = stats?.Athletics ?? 20;
        float speed = race is null
            ? 45
            : medical is not null && stats is not null ? Speed.Run(race, stats, medical, 1) : Speed.RunUnhurt(race, athletics);
        var hot = new CharacterHot
        {
            Position = position,
            Yaw = yaw,
            Health = 100,
            Task = (byte)task,
            Mode = mode,
            MaxSpeed = speed,
            WalkSpeed = race?.WalkSpeed ?? 15,
        };
        string ownerId = sc.OwnerFactionId;
        int faction = ownerId.Length > 0 && data.FactionIndex(ownerId) is var fi and >= 0 ? fi : fallbackFaction;
        bool player = faction == playerFaction && (playerPlatoon || playerFaction >= 0);
        var cold = AssembleSavedCold(world, p, platoonName, squad, faction, player, ref hot, data, assembly, context, bounties, notes, sp,
            clearRagdoll: seat is not null);
        return world.Characters.Spawn(hot, cold, world.Tick);
    }

    /// <summary>
    /// Assembles a saved character's cold state (reading state, corpse, body, shave, unloaded defection and stolen-item owners) for both
    /// <see cref="Make"/> and <see cref="MaterializeStored"/>.
    /// </summary>
    static CharacterCold AssembleSavedCold(World world, SavedParts p, string platoonName, Squad squad, int faction, bool player,
        ref CharacterHot hot, PopulationData data, CharacterAssembly assembly, SavedPopulation context, Crime.BountyLedger? bounties,
        List<string>? notes, SavedPlatoon? sp, bool clearRagdoll)
    {
        var sc = p.Source;
        var cold = NewCold(p, platoonName, squad, faction, player);
        if (clearRagdoll) cold.Save!.Ragdoll = null;   // the ragdoll saved where it lay is not on that floor

        cold.LastingId = world.LastingIds.ForSaved(sc);

        ReadState(world, sc, cold, ref hot, data, context, bounties, ignoreHeld: sp?.Rehomed == true);
        CorpseSave.Read(sc.GameState, cold, p.Medical, context.Clock, world.Settings.TickSeconds);

        // The body: the saved stats and medical state go to the body systems, the rest of the assembly (inventory, fighter) is made as for a new
        // character.
        if (p.Race is not null && p.Stats is not null && p.Medical is not null)
        {
            assembly.AttachSaved(cold, p.Race, p.Stats, p.Medical, p.Record,
                p.Inventory ?? (sc.Inventory is not null ? SavedKit.ToInventory(p.Items, data.Items, notes, p.Record, p.Race.StringId, cold) : null),
                sc.GameState is { } aged && aged.Floats.TryGetValue("age", out float age) ? age : 1,
                CharacterAssembly.NaturalWeaponRoll(world.Seed, (ulong)(uint)sc.Handle.S << 32 | (uint)sc.Handle.I));
        }
        else if (p.Race is not null)
            notes?.Add($"{platoonName}: {cold.Name} has no stats or medical state that could be read; it has no body in the world.");

        // A look kept from before (a platoon back in the world) or rolled without a saved appearance shows the shave the character has.
        assembly.MatchShave(cold);
        if (cold.HiddenSlots is { Count: > 0 } || cold.HeadgearHair != HeadgearHairMode.Default) assembly.RefreshLook(cold);

        // Apply any unloaded defection before noting stolen-item ownership, skipping corpses (matching DefectPlatoon / DefectSquad).
        if (sp is not null && p.Medical is not { Dead: true }) ApplyUnloadedDefection(cold, sp, data);

        // What it holds that was stolen (the save's `ownedby`).
        if (cold.Inventory is { } carried) context.NoteOwners(carried, cold.Faction, data);
        return cold;
    }

    /// <summary>
    /// Applies an unloaded defection recorded on <paramref name="sp"/> to a freshly materialized or spawned living character whose loaded save
    /// records were not mutated in place.
    /// </summary>
    internal static void ApplyUnloadedDefection(CharacterCold cold, SavedPlatoon sp, PopulationData data)
    {
        if (sp.UnloadedDefection is not { } def) return;

        int fromIdx = def.FromId.Length > 0 ? data.FactionIndex(def.FromId) : -1;
        int toIdx = data.FactionIndex(def.ToId);
        if (toIdx < 0) return;

        Defection.TurnDetached(cold, fromIdx, toIdx, def.FromId, def.ToId, data.RoadPreferenceOf(toIdx));
    }

    /// <summary>
    /// Checks whether an unloaded <see cref="SavedMember"/> can be materialized without mutating <paramref name="m"/> or <paramref name="context"/>.
    /// </summary>
    internal static bool CanMaterializeStored(SavedMember m, GameDatabase db) =>
        m.Cold is not null || db.Find(m.Source.RecordId) is not null
        || (m.Source.RecordId.Length > 2 && StateCount(m.Source) > 4 && db.Find(DeletedCharacterStandIn) is not null);

    /// <summary>
    /// Materializes an unloaded <see cref="SavedMember"/> into a detached <see cref="StoredMember"/> (without spawning into the world table) so it
    /// can be split into a fresh unloaded platoon. Returns null when the member's character record cannot be resolved. Does not mutate
    /// <paramref name="m"/> or clear <see cref="CharacterCold.Save"/> on an existing cold state; callers clear <c>Save</c> on commit.
    /// </summary>
    internal static StoredMember? MaterializeStored(World world, SavedPlatoon sp, SavedMember m, int fallbackFaction, PopulationData data,
        CharacterAssembly assembly, SavedPopulation context)
    {
        if (m.Cold is { } existing)
            return new StoredMember(existing, m.Position ?? m.Source.Position, m.Yaw, m.Leader);

        var races = new Dictionary<string, RaceData?>(StringComparer.Ordinal);
        var parts = new Dictionary<string, BodyPartTemplate?>(StringComparer.Ordinal);
        var p = m.Position is null ? Read(m.Source, sp.Name, data, context.Appearances, races, parts, context.Log) : Again(m, data, races);
        if (p is null) return null;

        var sc = p.Source;
        var at = m.Position ?? sc.Position;
        float yaw = m.Position is null ? SaveRotation.YawOf(sc.Rotation) : m.Yaw;
        string ownerId = sc.OwnerFactionId;
        int faction = ownerId.Length > 0 && data.FactionIndex(ownerId) is var fi and >= 0 ? fi : fallbackFaction;
        var dummySquad = new Squad { Id = -1, TemplateId = "", Name = sp.Name, Faction = faction };
        var hot = new CharacterHot { Position = at, Yaw = yaw, Health = 100 };
        var cold = AssembleSavedCold(world, p, sp.Name, dummySquad, faction, player: false, ref hot, data, assembly, context, m.Bounties, notes: null,
            sp, clearRagdoll: false);
        cold.SquadId = -1;
        return new StoredMember(cold, at, yaw, sc.IsLeader);
    }

    /// <summary>
    /// The character's cold state as saved: its name (else its record's), faction, look and role, the player's orders, and its save link.
    /// </summary>
    static CharacterCold NewCold(SavedParts p, string platoonName, Squad squad, int faction, bool player)
    {
        var sc = p.Source;
        var race = p.Race;
        var stats = p.Stats;
        var medical = p.Medical;
        return new CharacterCold
        {
            Name = sc.Name.Length > 0 ? sc.Name : p.Record.Name,
            Faction = faction,
            Appearance = p.Look,
            RecordId = sc.RecordId,
            SquadId = squad.Id,
            Role = sc.SquadMemberType,
            IsPlayer = player,
            Orders = player ? Orders.PlayerDefaults : CharacterOrders.None,
            Replan = player,   // a load: every player character is decided again
            FootprintRadius = race?.PathfindFootprintRadius ?? 0,
            Save = new SavedCharacterLink
            {
                Source = sc,
                PlatoonName = platoonName,
                Slot = sc.Handle.I,
                Rotation = sc.Rotation,
                Yaw = SaveRotation.YawOf(sc.Rotation),
                Stats = stats,
                Medical = medical,
                Ragdoll = RagdollSave.Read(sc.GameState),
            },
        };
    }

    /// <summary>
    /// What the save's state record holds of the character: bounties, crimes, slavery, dialogue, orders and jobs, its bed or cage, its
    /// portrait and a carry under way.
    /// </summary>
    static void ReadState(World world, SaveCharacter sc, CharacterCold cold, ref CharacterHot hot, PopulationData data, SavedPopulation context,
        Crime.BountyLedger? bounties, bool ignoreHeld = false)
    {
        // Bounties: the ledger keys of the character's state record (docs/simulation.md "Crimes and bounties"), or the one it had when its platoon
        // left the world.
        cold.Bounties = bounties ?? BountySave.Read(sc.GameState, data.Relations, context.Clock, 0, world.Settings.TickSeconds);
        CrimeSave.Read(sc.GameState, cold);
        FormerVendorSave.Read(sc.GameState, cold);
        BackLoadSave.Read(sc.GameState, cold);
        FormerUniqueSave.Read(sc.GameState, cold);
        StrippedGearSave.Read(sc.GameState, cold);
        NpcRecoverySave.Read(sc.GameState, cold);
        BarRecruitSave.Read(sc.GameState, cold);
        SlaveSave.Read(sc.GameState, cold, data);
        cold.SetHiddenSlots(SavedKit.ReadHiddenSlots(sc.GameState));
        cold.HeadgearHair = SavedKit.ReadHeadgearHair(sc.GameState);
        context.ApplyClanSlave(sc, cold);

        if (cold.IsPlayer && context.JoinedWith?.GetValueOrDefault(sc.Handle) is { } member
            && Factions.ClanMembership.FactionOfSavedMember(world, member)?.Index == cold.Faction)
        {
            cold.JoinedWith = member;
        }

        // Without a state record the shave is the CHARACTER's own, as a new character's (CharacterAssembly.Attach).
        if (sc.GameState is null && data.Db.Find(sc.RecordId) is { Type: FcsRecordType.Character } made)
            cold.Shaved = made.GetBool("shaved");

        DialogueSave.Read(sc.GameState, cold);
        context.ApplyClanDialogueLocks(sc, cold);
        if (cold.IsPlayer && sc.GameState is { } orders) Orders.Read(orders, cold);

        // The loader turns the saved toggles back on through setStandingOrder, and Hold's sets the hold point to where the character stands.
        if ((cold.Orders & CharacterOrders.Hold) != 0) cold.HoldPoint = hot.Position;

        // In a bed or a cage, and the sentence (docs/simulation.md "Cages, beds and locks"); the fixture binds when its town registers.
        if (!ignoreHeld)
        {
            HeldSave.Read(sc.GameState, cold, context.Handles, context.InstanceOf);
            if (cold.InSomething == Locks.HeldState.Bed)
                hot.Task = (byte)CharacterTask.Sleep;   // it lies there until an order (Locks.BedSystem)
        }

        // Every character's job list, an NPC's too (the loader FUN_140508e10 has no faction test: an NPC robot's 57, an NPC slave's 187).
        if (sc.Ai is { } ai)
        {
            PermaJobSave.Read(ai, sc.GameState, cold, world.Buildings, context.Handles, context.InstanceOf, context.InstanceIds,
                world.SystemOf<Player.PlayerSystem>()?.Extensions?.JobTypes);
        }

        if (cold.IsPlayer && sc.Ai is { } queueAi) OrderSave.Read(queueAi, cold, context.Handles, context.InstanceOf);

        // The portrait camera's number: the saved one, else the handle's serial (CharacterAnimal::vfunc_18).
        cold.PortraitSerial = sc.GameState is { } portrait && portrait.Ints.TryGetValue("portrait_serial", out int serial)
            ? (uint)serial
            : (uint)sc.Handle.S;
        cold.Save!.InSomething = cold.InSomething;
        cold.Save.InWhat = cold.InWhat;

        // A carry under way (FUN_140627b30): linked once both are in the world (CarrySystem.RestoreLinks).
        if (sc.GameState is { } carry)
        {
            cold.Save.CarryPartner = Hand.Read(carry, "carrying");
            cold.Save.CarryIsCarrier = carry.Bools.GetValueOrDefault("carrying");

            if (cold.Save.CarryPartner.IsNull && context.ClanCarries?.TryGetValue(sc.Handle, out var savedCarry) == true)
            {
                cold.Save.CarryPartner = savedCarry.Partner;
                cold.Save.CarryIsCarrier = savedCarry.Carrier;
            }
        }
    }

    /// <summary>
    /// The record a saved character is made from; null (with a note) when the game data lacks it. A saved character (more than four of its six
    /// state records) whose record is gone, its mod removed, is made from the Exile <see cref="DeletedCharacterStandIn"/> instead, which becomes
    /// its record (and so what the next save writes), as the original's (docs/formats/save.md "Missing character records").
    /// </summary>
    static GameRecord? RecordOf(SaveCharacter sc, string platoonName, GameDatabase db, Action<string>? note)
    {
        if (db.Find(sc.RecordId) is { } record) return record;

        bool saved = sc.RecordId.Length > 2 && StateCount(sc) > 4;

        if (saved && db.Find(DeletedCharacterStandIn) is { } standIn)
        {
            note?.Invoke($"{platoonName}: character {sc.Name} is made from {sc.RecordId}, which the game data does not have; made as {standIn.Name}.");
            sc.RecordId = DeletedCharacterStandIn;
            return standIn;
        }

        note?.Invoke($"{platoonName}: character {sc.Name} is made from {sc.RecordId}, which the game data does not have; left out.");
        return null;
    }

    /// <summary>
    /// How many of its six state records the saved character has.
    /// </summary>
    static int StateCount(SaveCharacter sc)
    {
        FcsRecord?[] states = [sc.GameState, sc.Ai, sc.Inventory, sc.Medical, sc.Stats, sc.Appearance];
        return states.Count(s => s is not null);
    }

    /// <summary>
    /// The race of a stored <see cref="SavedMember"/>: its live base race when stored (<see cref="SavedMember.Race"/>), else the save's
    /// (<see cref="RaceOf(SaveCharacter, GameRecord, GameDatabase, Dictionary{string, RaceData?})"/>). The one place unloaded-member remaking and
    /// off-screen healing read a stored member's race.
    /// </summary>
    internal static RaceData? RaceOf(SavedMember m, GameRecord record, GameDatabase db, Dictionary<string, RaceData?> cache) =>
        m.Race ?? RaceOf(m.Source, record, db, cache);

    /// <summary>
    /// The race of a saved character: its appearance's race, else its record's (cached by id); null when it has none. The one place a saved
    /// character's race is chosen: never read the record's race list for one directly.
    /// </summary>
    internal static RaceData? RaceOf(SaveCharacter sc, GameRecord record, GameDatabase db, Dictionary<string, RaceData?> cache)
    {
        string? id = sc.Appearance is { } a && a.References.TryGetValue("race", out var list) && list.Count > 0 ? list[0].TargetStringId : null;
        id ??= CharacterAssembly.RaceId(record);
        return id is null ? null : CharacterAssembly.RaceDataOf(db, id, cache);
    }

    /// <summary>
    /// The body part template of record <paramref name="id"/> (cached); null when there is no such record.
    /// </summary>
    static BodyPartTemplate? PartOf(string id, GameDatabase db, Dictionary<string, BodyPartTemplate?> cache)
    {
        if (cache.TryGetValue(id, out var part)) return part;

        part = db.Find(id) is { } rec ? BodyPartTemplate.From(rec) : null;
        cache[id] = part;
        return part;
    }

    #endregion

    #region NPC platoons

    /// <summary>
    /// The building of <paramref name="site"/> a saved platoon lives in: its <c>homebuilding</c> handle resolved to the zone's building state
    /// (<c>&lt;instance&gt;-S23</c>), matched by zone and instance id, or (a zone the save has no file of) to the building whose level-data state has
    /// that handle (docs/formats/save.md "NPC platoons"). Null when the platoon names none or it is not one of the town's buildings.
    /// </summary>
    public static Meitou.Data.World.TownBuilding? SavedHome(World world, SavedPlatoon sp, TownSite site)
    {
        if (world.Saved is not { } context || site.Buildings.Count == 0) return null;

        if (sp.Source.Record.Strings.TryGetValue(SavedPlatoon.ProjectHomeKey, out var key))
            return site.Buildings.FirstOrDefault(b => b.Key == key && Progression.HubDistrict.IsPublic(b));

        var h = Hand.Read(sp.Source.Record, "homebuilding");
        if (h.IsNull || h.Type != (int)FcsRecordType.Building) return null;

        int c = h.C - 1;
        var zone = new Meitou.Data.World.ZoneCoordinate(c % Data.World.WorldLayout.ZoneCount, c / Data.World.WorldLayout.ZoneCount);

        if (context.Handles.Building(h) is { } state)
        {
            if (!state.StringId.EndsWith("-S23", StringComparison.Ordinal)) return null;

            string instance = state.StringId[..^4];
            foreach (var b in site.Buildings)
                if (b.Zone == zone && b.InstanceId == instance) return b;

            return null;
        }

        foreach (var b in site.Buildings)
            if (b.Zone == zone && b.HandleSlot == h.I && b.HandleSerial == h.S) return b;

        return null;
    }

    /// <summary>
    /// What making a saved platoon needs from the records, read on any thread: each member to make with its parts (members gone or dead are left
    /// out).
    /// </summary>
    public static List<(SavedMember Member, SavedParts Parts)> Prepare(SavedPlatoon sp, PopulationData data, IAppearanceSource? appearances,
        SavedPopulation context)
    {
        var races = new Dictionary<string, RaceData?>(StringComparer.Ordinal);
        var parts = new Dictionary<string, BodyPartTemplate?>(StringComparer.Ordinal);
        var list = new List<(SavedMember, SavedParts)>();

        foreach (var m in sp.Members)
        {
            // a body that left the world after its platoon came back is not in the record any more; a dead one kept at the unload is made
            // again as a corpse
            if (m.Gone) continue;
            if (m.WithheldBy is not null) continue;   // a code mod's withheld resident (WithheldResidents.Restore)

            var p = m.Position is null ? Read(m.Source, sp.Name, data, appearances, races, parts, context.Log) : Again(m, data, races);
            if (p is null) continue;

            list.Add((m, p));
        }

        return list;
    }

    /// <summary>
    /// The saved platoon's characters into the world as the squad of stand-in <paramref name="platoon"/> (serial phase): each where it stood (moved
    /// along with a stand-in that travelled), its saved self; the leader wanders (a town squad, until its AI takes it) or waits for the roaming
    /// orders, the rest follow it. A member dead in the save is marked and left out. Returns the squad (null when no one could be made).
    /// </summary>
    public static Squad? Spawn(World world, Platoon platoon, SavedPlatoon sp, List<(SavedMember Member, SavedParts Parts)> built, PopulationData data,
        CharacterAssembly assembly,
        Vector2 homeCentre, float homeRadius)
    {
        var context = world.Saved!;
        var walk = world.Walkability;
        var delta = platoon.Position - sp.Anchor;
        bool moved = delta.LengthSquared() > 1;
        string name = data.Db.Find(platoon.TemplateId)?.Name ?? sp.Name;
        var squad = NewSquad(world, platoon, sp, data, name, homeCentre, homeRadius);
        var notes = new List<string>();
        var made = new List<(SavedMember Member, int Role)>();
        bool hasLeader = built.Any(b => (b.Member.Cold is not null ? b.Member.Leader : b.Parts.Source.IsLeader)
            && b.Parts.Medical is not { Dead: true });

        // Without one the first living member that is not an animal leads (SquadRegistry.Successor).
        var alive = built.Where(b => b.Parts.Medical is not { Dead: true }).ToList();
        var successor = hasLeader ? null : alive.FirstOrDefault(b => b.Parts.Look?.Animal is null).Member ?? alive.FirstOrDefault().Member;

        foreach (var (m, p) in built)
        {
            // A member dead in the save lies where it fell, as the original makes the whole list of a platoon (FUN_1404ff410 writes the dead with
            // it); its 12 hours go on from its saved death (CorpseSave), or start on its first update when the save holds none.
            bool corpse = p.Medical is { Dead: true };
            var at = m.Position ?? p.Source.Position;

            if (moved) at = WalkableSpots.Moved(walk, at, delta, platoon.Position);

            float yaw = m.Position is null ? SaveRotation.YawOf(p.Source.Rotation) : m.Yaw;
            bool wasLeader = m.Cold is not null ? m.Leader : p.Source.IsLeader;
            bool leads = !corpse && (wasLeader || ReferenceEquals(m, successor));
            var task = corpse
                ? CharacterTask.Idle
                : leads ? (sp.Pinned || sp.Wild is not null ? CharacterTask.Wander : CharacterTask.Idle) : CharacterTask.Follow;
            CharacterId id;
            if (m.Cold is { } kept)
            {
                id = Respawn(world, kept, squad, at, yaw, task);
                m.Cold = null;
            }
            else
            {
                id = Make(world, p, sp.Name, squad, platoon.Faction, context.PlayerFaction, false, at, yaw, task, SpeedMode.Walk, data, assembly,
                    context, m.Bounties, notes, sp);

                // Made again after its platoon left the world: the save's ragdoll and carry link are from before that.
                if (m.Position is not null && world.Characters.Cold(id.Slot)?.Save is { } link)
                {
                    link.Ragdoll = null;
                    link.CarryPartner = Hand.Null;
                    link.CarryIsCarrier = false;
                }
            }

            ref var hot = ref world.Characters.Next[id.Slot];
            hot.TaskTime = 0.5f + Rng.Float(Rng.Hash(world.Seed, (ulong)squad.Id << 8 | (uint)(m.Slot & 0xFF), RngPurpose.Think)) * 3;
            m.Live = id;
            context.Spawned[(m.Source.Handle.C, m.Source.Handle.I)] = id;
            bool formerUnique = world.Characters.Cold(id.Slot) is { FormerUnique: true };
            if (!formerUnique && UniqueCharacters.IsUnique(data.Db.Find(p.Source.RecordId))) world.Uniques.Bind(p.Source.RecordId, id);

            squad.Members.Add(id);
            if (leads && squad.Leader.IsNone) squad.Leader = id;
            if (corpse) continue;

            made.Add((m, p.Source.SquadMemberType));
        }

        foreach (var n in notes) context.Log(n);

        if (made.Count == 0)
        {
            // Only corpses: they lie there without a squad.
            foreach (var id in squad.Members) if (world.Characters.Cold(id.Slot) is { } lying) lying.SquadId = -1;

            return null;
        }

        if (squad.Leader.IsNone) squad.Leader = SquadRegistry.Successor(squad.Members, world.Characters);

        Restore(world, sp, squad, data, context, name);
        return squad;
    }

    /// <summary>
    /// The squad of a saved platoon's stand-in: at the stand-in's place on the ground, homed as the caller says, restored from the save.
    /// </summary>
    static Squad NewSquad(World world, Platoon platoon, SavedPlatoon sp, PopulationData data, string name, Vector2 homeCentre, float homeRadius)
    {
        var walk = world.Walkability;
        return new Squad
        {
            Id = world.Squads.NextId(),
            TemplateId = platoon.TemplateId,
            Name = name,
            Faction = platoon.Faction,
            Town = platoon.Origin,
            PlatoonId = platoon.Id,
            Pinned = sp.Pinned,
            MovedOut = platoon.MovedOut,
            Wild = sp.Wild is not null,
            Restored = true,
            // Its home was filled when the squad was made, before that save (the squad factory, FUN_140583a10), and is not filled again.
            HomeFilled = true,
            LeftPackage = platoon.Package,
            Position = new Vector3(platoon.Position.X, walk.GroundHeight(platoon.Position.X, platoon.Position.Y), platoon.Position.Y),
            HomeCentre = homeCentre,
            HomeRadius = homeRadius,
            HomeBuilding = sp.Pinned && platoon.Origin >= 0 ? SavedHome(world, sp, data.Sites[platoon.Origin]) : null,
        };
    }

    /// <summary>
    /// The made squad takes its shop, AI, memory and fixtures back, and is logged.
    /// </summary>
    static void Restore(World world, SavedPlatoon sp, Squad squad, PopulationData data, SavedPopulation context, string name)
    {
        // Its shop as it was when it left the world, else the save's (a fresh fill when the save has none).
        squad.Shop = sp.Shop ?? ShopSave.Read(world, squad, sp.Source.Record, data);
        squad.SavedAi = sp.Ai;
        squad.SavedPackage = PackageSave.Read(sp.Source.Record);

        // Its house flag as the save had it, the first time it is made (its town and arrival hour wait on its platoon, Platoon.SavedTown).
        if (!sp.Touched) HomeLockSave.Read(sp.Source.Record, world, squad);
        world.Squads.Add(squad);

        // What the squad remembered: the save's, else what it kept when it last left the world.
        if (context.Memory is { } memory)
        {
            memory.Restore(squad.Id, sp.MemorySet ? sp.Memory : context.ReadMemory(sp.Source.Record));
            (sp.Memory, sp.MemorySet) = (null, false);
        }

        sp.Touched = true;
        context.ResolveOwners(world);
        context.ResolveMemories();

        // A caged or sleeping member takes its fixture again: its town registered (and bound) before the platoon came in.
        world.Fixtures.Bind(world);
        context.Log($"{sp.Name} ({name}, {(sp.Pinned ? "town" : sp.Wild is { } wild ? (wild == WildKind.Nest ? "nest" : "homeless") : "roaming")}): "
            + $"{squad.Members.Count} saved character(s) at {world.Characters.Next[squad.Leader.Slot].Position.X:0}, "
            + $"{world.Characters.Next[squad.Leader.Slot].Position.Z:0}");
    }

    /// <summary>
    /// Puts a saved platoon member's kept <paramref name="cold"/> state back in the world at <paramref name="position"/> facing
    /// <paramref name="yaw"/>, without re-reading stale records from the loaded save.
    /// </summary>
    static CharacterId Respawn(World world, CharacterCold cold, Squad squad, Vector3 position, float yaw, CharacterTask task)
    {
        float? seat = world.Walkability.SeatHeight(position.X, position.Z, position.Y);
        if (seat is { } floor) position.Y = floor;

        cold.SquadId = squad.Id;
        var hot = new CharacterHot
        {
            Position = position,
            Yaw = yaw,
            Health = 100,
            Task = (byte)(cold.InSomething == Locks.HeldState.Bed ? CharacterTask.Sleep : task),
            Mode = SpeedMode.Walk,
            MaxSpeed = cold.Race is { } race && cold.Stats is { } stats && cold.Medical is { } medical
                ? Speed.Run(race, stats, medical, 1)
                : CharacterAssembly.StandInMaxSpeed,
            WalkSpeed = cold.Race?.WalkSpeed ?? 15,
        };
        return world.Characters.Spawn(hot, cold, world.Tick);
    }

    /// <summary>
    /// The platoon leaves the world (serial phase): each member's place, body, kit and bounties are kept for the next time; one whose body is gone is
    /// marked. When <paramref name="leavingWorld"/> is true (an unload that removes the members right after), active carries are dropped and kept as
    /// unload links (<see cref="Carrying.CarrySystem.DropForUnload"/>) and the detached cold state is retained so re-spawning and saving never fall
    /// back to stale records of the loaded save.
    /// </summary>
    public static void Store(World world, SavedPlatoon sp, Vector2 anchor, bool leavingWorld = true)
    {
        var table = world.Characters;
        var carry = leavingWorld ? world.SystemOf<Carrying.CarrySystem>() : null;
        Squad? squad = sp.PlatoonId >= 0 && world.Platoons.Find(sp.PlatoonId) is { } platoon ? world.Squads.Find(platoon.SquadId) : null;
        if (squad is not null)
        {
            sp.SquadId = squad.Id;
            sp.Shop = squad.Shop;
            sp.Ai = AiSave.OfSquad(squad);
            if (world.Saved?.Memory is { } memory) (sp.Memory, sp.MemorySet) = (memory.Take(squad.Id), true);
        }

        foreach (var m in sp.Members)
        {
            if (m.Live.IsNone) continue;

            if (!table.TryResolveNext(m.Live, out int slot) || table.Cold(slot) is not { } cold)
            {
                m.Gone = true;
                m.Cold = null;
                m.Live = CharacterId.None;
                continue;
            }

            var hot = table.Previous[slot];
            if (leavingWorld)
            {
                // Its carry is let go and the link kept (FUN_1404ff410 writes it, then FUN_1404feed0's destroy unlinks).
                if (hot.Alive) carry?.DropForUnload(world, slot);
                if (cold.Save is { } link)
                {
                    link.CarryPartner = Hand.Null;
                    link.CarryIsCarrier = false;
                    link.Ragdoll = null;
                }

                m.Leader = squad is not null && squad.Leader == m.Live;
                PopulationSystem.Detach(world, slot, cold, clearJobs: false);
                world.Saved?.Spawned.Remove((m.Source.Handle.C, m.Source.Handle.I));
                m.Cold = cold;
            }
            else
            {
                m.Cold = null;
            }

            m.KeepFrom(cold, hot);
        }

        sp.Anchor = anchor;
        sp.StoredTick = world.ClockTick;
    }

    #endregion
}