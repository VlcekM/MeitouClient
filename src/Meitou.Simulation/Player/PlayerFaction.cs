using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Player;


/// <summary>
/// A human player's faction (docs/simulation.md "Players"): what its players share, its money, its options, its map and the factions it met. One
/// per human faction in <see cref="World.Players"/>; the first is <see cref="World.Player"/>'s.
/// </summary>
public sealed class PlayerFaction
{
    #region Faction and options

    /// <summary>
    /// Last published tutorial facts cached on servers between 1 Hz refreshes.
    /// </summary>
    internal TutorialFacts CachedTutorialFacts;

    /// <summary>
    /// Tick when <see cref="CachedTutorialFacts"/> was last evaluated.
    /// </summary>
    internal long TutorialFactsTick = long.MinValue / 2;

    /// <summary>
    /// The faction's position in the world's faction list (<see cref="Index"/>).
    /// </summary>
    int _index = -1;

    /// <summary>
    /// The faction, a position in the world's faction list (-1 before a game starts).
    /// </summary>
    public int Index
    {
        get => _index;
        set
        {
            _index = value;
            Roster?.Reindex();
        }
    }

    /// <summary>
    /// Whether a game has started (the player has a faction).
    /// </summary>
    public bool Exists => Index >= 0;

    /// <summary>
    /// Backing field for <see cref="Dissolved"/>.
    /// </summary>
    bool _dissolved;

    /// <summary>
    /// Whether the clan was dissolved (<see cref="ClanDissolution"/>): nobody was left in it. It keeps its place in the faction list, so its corpses
    /// and buildings still name it, but no seat plays it again and what it owns is abandoned. Saved in the clans' sidecar; hashed only while set.
    /// </summary>
    public bool Dissolved
    {
        get => _dissolved;
        internal set
        {
            if (_dissolved == value) return;

            _dissolved = value;
            Roster?.NoteDissolved();
        }
    }

    /// <summary>
    /// Last observation of a connected member, in Unix seconds. Zero until first seen.
    /// </summary>
    public long LastOnlineUtc { get; internal set; }

    /// <summary>
    /// Start of the abandoned property claim period in Unix seconds, zero until observed dissolved by a server.
    /// </summary>
    internal long DissolvedUtc { get; set; }

    /// <summary>
    /// Whether no living player character of the faction is in the table, as of the last look (<see cref="ClanDissolution.Step"/>): its player is
    /// offered a new clan (<see cref="SeatView.NobodyLeft"/>). False until a look finds it so, as for a clan just started. Derived: not saved, not
    /// hashed.
    /// </summary>
    public bool NobodyLeft { get; internal set; }

    /// <summary>
    /// Whether <paramref name="c"/> is of this faction's side: one of its characters (the original's <c>isWithThePlayer</c>, <c>FUN_140856bc0</c>; its
    /// owner path, a slave's or a pet's, is not modelled). A player character (<see cref="CharacterCold.IsPlayer"/>) is of its human faction (in a
    /// game always: **Observed** on four saves, at load and 300 ticks on); one whose faction no human faction plays counts for the first, as it always
    /// has in a single player's game, and another human faction's characters are never this one's. False for none.
    /// </summary>
    public bool Includes(CharacterCold? c)
    {
        if (c is null) return false;
        if (Index >= 0 && c.Faction == Index) return true;

        return c.IsPlayer && Roster is { } roster && roster.Factions[0] == this && roster.Of(c.Faction) is null;
    }

    /// <summary>
    /// The roster the faction plays in (<see cref="PlayerRoster"/> sets it); null before.
    /// </summary>
    internal PlayerRoster? Roster { get; set; }

    /// <summary>
    /// The player faction's name once renamed (the faction tab's name box, <see cref="RenameFactionCommand"/>; docs/game/ui-screens.md "Faction
    /// tab"); null: the faction's own name from the data ("Nameless"). Saved as the CAMERA string <c>pfaction name</c>, the GAMESTATE_FACTION name
    /// and the player platoons' faction name. Hashed only while set.
    /// </summary>
    public string? FactionName { get; set; }

    /// <summary>
    /// The custom 3-letter tag shown before player names in multiplayer (<see cref="SetFactionTagCommand"/>); null uses the first three letters of
    /// the faction's name (<see cref="PlayerSystem.DefaultFactionTag"/>). Saved as CAMERA string <c>meitou faction tag</c> and in the clans sidecar.
    /// Hashed only while set.
    /// </summary>
    public string? FactionTag { get; set; }

    /// <summary>
    /// The custom COLOR_DATA id chosen for the player faction's uniform dye (Meitou UI faction colour picker, <see cref="SetFactionColourCommand"/>);
    /// null: the faction's own <c>color</c> reference from game data. Saved as CAMERA string <c>meitou faction color</c> and in the clans sidecar.
    /// </summary>
    public string? FactionColour { get; set; }

    /// <summary>
    /// Money in cats (NEW_GAME_STARTOFF <c>money</c>; how it is spent is the economy stage).
    /// </summary>
    public long Money { get; set; }

    /// <summary>
    /// The key of the player faction's home building (the faction Ownerships' home hand, <c>+0x38</c>, which a player character's
    /// <c>getOwnerships</c> <c>FUN_1407956a0</c> reads; docs/game/factions-squads-towns.md "The player's home"), or null while it has none. Set by
    /// <see cref="PlayerHome"/>; it keeps naming a building that is gone. Hashed only while set; not saved: every load finds it again.
    /// </summary>
    public string? Home { get; set; }

    /// <summary>
    /// The squad AI options of the overview's AI tab that Meitou runs (<see cref="Meitou.Simulation.Player.SquadAi"/>); saved as CAMERA bools
    /// (<see cref="SquadAiKeys"/>).
    /// </summary>
    public SquadAi SquadAi { get; set; } = SquadAi.Defaults;

    /// <summary>
    /// The AI tab's Haul to storage: which storages marked for public use the faction's characters pick on their own (<see cref="HaulReachCommand"/>,
    /// <see cref="PlayerRoster.StoreReachOf"/>). Saved in the clans' sidecar while not <see cref="HaulReach.Private"/>; hashed only then.
    /// </summary>
    public HaulReach HaulReach { get; set; }

    /// <summary>
    /// The new-game option "Bandits loot the player" (global <c>142133598</c>, CAMERA bool <c>bl</c>, default on; docs/game/carry-loot.md "NPC
    /// looting"): off, NPCs loot none of the player's downed living characters. Not hashed: it changes only with a load.
    /// </summary>
    public bool BanditsLoot { get; set; } = true;

    /// <summary>
    /// Who owns and leads the faction and who may control each of its squads (docs/simulation.md "Ownership and leadership"). Saved in the clans'
    /// sidecar; hashed only when it says more than a single player's game.
    /// </summary>
    public FactionRoles Roles { get; } = new();

    #endregion

    #region Research and messages

    /// <summary>
    /// The faction's research: finished, queued and paid (docs/simulation.md "Players"). Each human faction has its own; a research bench works
    /// for its owner's, and <see cref="World.Research"/> is the first faction's.
    /// </summary>
    public ResearchState Research { get; } = new();

    /// <summary>
    /// The faction's messages (<see cref="World.Post(PlayerFaction, string)"/>), taken by the host that shows them.
    /// </summary>
    internal FactionMessages Messages { get; } = new();

    /// <summary>
    /// Ingredients refunded from admin bulk dismantles and pending removed-buildings notice (<see cref="Construction.DismantleStash"/>).
    /// </summary>
    public DismantleStash DismantleStash { get; } = new();

    /// <summary>
    /// The formation of a clan's squads (<c>SquadFormation</c>); null: not set (random). The game data's factions' formations are
    /// <see cref="World.FactionFormations"/>', which has no entry for a clan; saved in the clans' sidecar.
    /// </summary>
    public int? Formation { get; set; }

    /// <summary>
    /// The faction's position in <see cref="PlayerRoster.Factions"/> (0 for the first): what the per-faction tables of the simulation are keyed by,
    /// stable for a session, where <see cref="Index"/> is the world's faction list place. Never a key in a save: a save leaves dissolved clans
    /// out, so a later clan's ordinal changes with the next load.
    /// </summary>
    public int Ordinal { get; internal set; }

    #endregion

    #region Debug cheats

    /// <summary>
    /// The debug "Set stats to 1000" is on: every living player character has all stats at 1000. Not saved and not hashed: a loaded game starts with
    /// it off and the saved (original) stats.
    /// </summary>
    public bool StatsTo1000 { get; set; }

    /// <summary>
    /// The debug "Auto heal" is on: every living player character is healed five times a second. Not saved and not hashed: a loaded game starts with
    /// it off.
    /// </summary>
    public bool AutoHeal { get; set; }

    /// <summary>
    /// The debug "Move instantly" is on: a player-issued move (a right click on the ground or the map) teleports the selected characters instead of
    /// walking them. Not saved and not hashed: a loaded game starts with it off.
    /// </summary>
    public bool InstantMove { get; set; }

    /// <summary>
    /// The debug "One-punch man mode" is on: every hit landed by a player character kills. Not saved and not hashed: a loaded game starts with it
    /// off.
    /// </summary>
    public bool OnePunch { get; set; }

    /// <summary>
    /// The debug "No stumbling" is on: a hit no longer staggers a player character (its swing, reaction and task go on). Not saved and not hashed: a
    /// loaded game starts with it off.
    /// </summary>
    public bool NoStumble { get; set; }

    /// <summary>
    /// The debug "1s build" is on: a player character's build work finishes a site in a second, materials still needed
    /// (<see cref="DebugCheats.FastWorkSeconds"/>). Not saved and not hashed: a loaded game starts with it off.
    /// </summary>
    public bool FastBuild { get; set; }

    /// <summary>
    /// The debug "1s craft" is on: a player character's work at a crafting bench makes an item in a second, inputs still needed
    /// (<see cref="DebugCheats.FastWorkSeconds"/>). Not saved and not hashed: a loaded game starts with it off.
    /// </summary>
    public bool FastCraft { get; set; }

    /// <summary>
    /// The debug "Free building" is on: the faction's sites need no materials, its builders raise them without fetching any
    /// (<see cref="Construction.ConstructionSystem"/>'s stall check). Not saved and not hashed: a loaded game starts with it off.
    /// </summary>
    public bool FreeBuild { get; set; }

    /// <summary>
    /// The debug guard is on (<see cref="DebugGuard"/>): kills hostiles within <see cref="GuardRadius"/> of the lead and heals the player's
    /// characters. Not saved: a loaded game starts with it off.
    /// </summary>
    public bool Guard { get; set; }

    /// <summary>
    /// The guard's radius in metres.
    /// </summary>
    public float GuardRadius { get; set; } = 30;

    /// <summary>
    /// The guard also kills animals that do not attack a player character.
    /// </summary>
    public bool GuardAnimals { get; set; }

    #endregion

    #region Character creation

    /// <summary>
    /// The new game's character editor is open: the start's characters may still be remade, race and gender too
    /// (<see cref="Editing.EditCharacter"/>). Not saved.
    /// </summary>
    public bool InCreation { get; set; }

    /// <summary>
    /// The character ids spawned for the initial new-game start while <see cref="InCreation"/> is true, isolating the initial creator from any
    /// later cooperative joiner squads in the same faction. Cleared when initial creation ends; not saved.
    /// </summary>
    internal CharacterId[]? InitialCreationMembers { get; set; }

    /// <summary>
    /// The start's <c>force race</c> RACE ids the creation is limited to (empty: every playable race).
    /// </summary>
    public IReadOnlyList<string> CreationRaces { get; set; } = [];

    #endregion

    #region Map and factions met

    /// <summary>
    /// What the player knows of each placed town (<see cref="PopulationData.Sites"/> order): discovered, explored, recently discovered
    /// (docs/game/ui-screens.md "Map"). Replaced, never changed in place, so a snapshot may hold it. Not hashed: it follows from positions and
    /// nothing in the simulation reads it.
    /// </summary>
    public TownKnowledge[] Towns { get; private set; } = [];

    /// <summary>
    /// A newly split clan keeps completed research, known factions and town discoveries. Both factions replace their map and contact lists on change.
    /// </summary>
    internal void InheritKnowledge(PopulationData data, PlayerFaction from)
    {
        Research.Set(data.Db, from.Research.Completed);
        KnownFactions = from.KnownFactions;
        Towns = from.Towns;
    }

    /// <summary>
    /// Adds <paramref name="flags"/> to a town's knowledge; true when that changed it.
    /// </summary>
    public bool Know(int site, TownKnowledge flags)
    {
        if (site < 0) return false;
        if (site < Towns.Length && (Towns[site] & flags) == flags) return false;
        var next = new TownKnowledge[Math.Max(Towns.Length, site + 1)];
        Towns.CopyTo(next, 0);
        next[site] |= flags;
        Towns = next;
        return true;
    }

    /// <summary>
    /// The camps and nests known (<see cref="CampView"/>), by wild site. Replaced, never changed in place.
    /// </summary>
    public IReadOnlyList<CampView> Camps { get; private set; } = [];

    /// <summary>
    /// A relocated nest must be discovered again at its new position.
    /// </summary>
    internal void ForgetCamp(int site)
    {
        if (Camps.Any(c => c.Site == site)) Camps = [.. Camps.Where(c => c.Site != site)];
    }

    /// <summary>
    /// Numbers the camps read from a save anew: <paramref name="siteOf"/> gives the wild site of a camp's nest, null for one that is gone (wiped out,
    /// docs/formats/save.md "Wiped-out nests"), which is forgotten, and <paramref name="placeOf"/> where that nest is known to stand, null when only
    /// its first load tells. A camp without a place takes it, so the next save names it by place and not by a number of this load.
    /// </summary>
    internal void RefindCamps(Func<CampView, int?> siteOf, Func<CampView, System.Numerics.Vector3?> placeOf)
    {
        if (Camps.Count == 0) return;

        var found = new List<CampView>();
        foreach (var camp in Camps)
        {
            if (siteOf(camp) is not { } site || found.Any(c => c.Site == site)) continue;

            var next = camp with { Site = site };
            found.Add(next with { Position = next.Position ?? placeOf(next) });
        }

        Camps = found;
    }

    /// <summary>
    /// Adds <paramref name="flags"/> to a camp's knowledge (adding the camp when new) and fills in its position when it has none; true when that
    /// changed it.
    /// </summary>
    public bool KnowCamp(CampView camp, TownKnowledge flags)
    {
        int i = -1;
        for (int k = 0; k < Camps.Count; k++) if (Camps[k].Site == camp.Site) { i = k; break; }
        var old = i >= 0 ? Camps[i] : null;
        var next = (old ?? camp) with { Known = (old?.Known ?? 0) | flags, Position = old?.Position ?? camp.Position };
        if (next == old) return false;
        var list = Camps.ToList();
        if (i >= 0) list[i] = next;
        else list.Add(next);
        Camps = list;
        return true;
    }

    /// <summary>
    /// The factions the player has met (positions in the world's faction list; docs/game/factions-squads-towns.md "Factions met"): only these are
    /// listed in the faction tab. Replaced, never changed in place. Not hashed: nothing in the simulation reads it. Saved as the player
    /// GAMESTATE_FACTION's <c>known</c> list.
    /// </summary>
    public IReadOnlySet<int> KnownFactions { get; set; } = new HashSet<int>();

    /// <summary>
    /// Adds a faction to <see cref="KnownFactions"/> (none for a negative one); true when it was not known.
    /// </summary>
    public bool Meet(int faction)
    {
        if (faction < 0 || KnownFactions.Contains(faction)) return false;
        KnownFactions = new HashSet<int>(KnownFactions) { faction };
        return true;
    }

    /// <summary>
    /// The MAP_ITEM records the faction has read under Learn in place (<see cref="World.LearnInPlace"/>), in ordinal order: a map read there stays
    /// where it lies, so each faction reads one once, as the original uses a map up with its read (docs/game/loot-recovery.md "Learn in place").
    /// Replaced, never changed in place (<see cref="SetMapsRead"/> keeps the order the hash needs). Saved, hashed while not empty, and in the seat
    /// view for the map's tooltip.
    /// </summary>
    internal IReadOnlyList<string> MapsRead { get; private set; } = [];

    /// <summary>
    /// Adds the map <paramref name="record"/> to <see cref="MapsRead"/>.
    /// </summary>
    internal void ReadMap(string record) => SetMapsRead(MapsRead.Append(record));

    /// <summary>
    /// Sets <see cref="MapsRead"/> to <paramref name="maps"/>, each once, in ordinal order: the one way it changes.
    /// </summary>
    internal void SetMapsRead(IEnumerable<string> maps) => MapsRead = [.. maps.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    /// <summary>
    /// The map was opened: no town or camp is recently discovered any more.
    /// </summary>
    internal void SeeDiscoveries()
    {
        if (Towns.Any(t => (t & TownKnowledge.Recent) != 0)) Towns = [.. Towns.Select(t => t & ~TownKnowledge.Recent)];
        if (Camps.Any(c => (c.Known & TownKnowledge.Recent) != 0))
            Camps = [.. Camps.Select(c => c with { Known = c.Known & ~TownKnowledge.Recent })];
    }

    #endregion

    #region State hash

    /// <summary>
    /// Adds the faction and the money: the first of the faction's hashed fields (<see cref="PlayerState.Hash"/> puts the seat's squad after them).
    /// </summary>
    internal void HashIdentity(ref StateHasher h)
    {
        h.Add(Index);
        h.Add(Money);
    }

    /// <summary>
    /// Adds the rest of the faction's hashed fields: a changed squad AI and haul reach, the rename, the home, the dissolution and the maps read in
    /// place.
    /// </summary>
    internal void HashOptions(ref StateHasher h)
    {
        if (SquadAi != SquadAi.Defaults) h.Add(0x53714169 + (int)SquadAi);
        if (HaulReach != HaulReach.Private) h.Add(0x48526368 + (int)HaulReach);
        if (FactionName is { } renamed)
        {
            h.Add(0x464E616D);
            h.Add(Rng.StableHash(renamed));
        }
        if (FactionTag is { } tag)
        {
            h.Add(0x46546167);
            h.Add(Rng.StableHash(tag));
        }
        if (Home is { } home)
        {
            h.Add(0x486f6d65);
            h.Add(Rng.StableHash(home));
        }
        if (Dissolved) h.Add(0x44697373);
        if (MapsRead.Count > 0)
        {
            h.Add(0x4D617073 + MapsRead.Count);
            foreach (string map in MapsRead) h.Add(Rng.StableHash(map));
        }

        DismantleStash.Hash(ref h);
    }

    #endregion
}


/// <summary>
/// What the player knows of a town (the GAMESTATE_TOWN bools <c>discovered</c>, <c>explored</c>, <c>recently discovered</c>; docs/game/ui-screens.md
/// "Map").
/// </summary>
[Flags]
public enum TownKnowledge : byte
{
    /// <summary>
    /// The player knows nothing of the town.
    /// </summary>
    None = 0,
    /// <summary>
    /// On the map.
    /// </summary>
    Discovered = 1,
    /// <summary>
    /// Visited: the map names it and shows its faction's colour.
    /// </summary>
    Explored = 2,
    /// <summary>
    /// Found but the map not yet opened since: the map marks it as new.
    /// </summary>
    Recent = 4,
}

/// <summary>
/// A camp or nest the player knows (a wild nest, docs/game/ui-screens.md "Map"): its wild site, TOWN record, name, owner faction, whether that
/// faction is <c>not real</c> (the map calls it a nest, else a camp), where it is (null until it has loaded once) and what is known.
/// </summary>
public sealed record CampView(
    int Site,
    string TownId,
    string Name,
    string FactionId,
    bool Wildlife,
    System.Numerics.Vector3? Position,
    TownKnowledge Known)
{
    /// <summary>
    /// <see cref="Name"/> as the mods' text sources show it (<see cref="ShownText.Record"/>, the TOWN record's name), for the map. Display only:
    /// the saved camp keeps <see cref="Name"/>.
    /// </summary>
    public string ShownName() => ShownText.Record(TownId, Name);
}