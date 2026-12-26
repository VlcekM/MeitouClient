using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Player;


/// <summary>
/// The player in the world (docs/game/ui-input.md section 7, economy.md): seat 0 of <see cref="World.Players"/> and the faction it plays, as one
/// object. Every member reads and writes the <see cref="Seat"/> or its <see cref="PlayerSeat.Faction"/>. There is no player until a new game starts
/// (<see cref="Exists"/>).
/// </summary>
public sealed class PlayerState
{
    #region Seat

    /// <summary>
    /// The seat this view shows.
    /// </summary>
    public PlayerSeat Seat { get; }

    /// <summary>
    /// A player with a seat 0 of its own and a faction of its own.
    /// </summary>
    public PlayerState()
    {
        Seat = new PlayerSeat(0, new PlayerFaction());
    }

    /// <summary>
    /// A view of an existing <paramref name="seat"/> and its faction (<see cref="PlayerRoster.ViewOf"/>): what the publish reads for the seat it
    /// publishes for.
    /// </summary>
    internal PlayerState(PlayerSeat seat)
    {
        Seat = seat;
    }

    #endregion

    #region Select gate

    /// <summary>
    /// The select gate (<c>FUN_1407f7f20</c>, docs/game/ui-input.md "Selection"): the one way to ask whether a character may join the selection,
    /// which refuses the dead. Never test a character's death inline for a selection.
    /// </summary>
    public static bool SelectGateAdmits(CharacterTable table, CharacterId id) =>
        table.TryResolveNext(id, out int slot) && table.Cold(slot) is { Medical: not { Dead: true } };

    #endregion

    #region Faction and options

    /// <summary>
    /// The seat's faction's <see cref="PlayerFaction.Index"/>: a position in the world's faction list (-1 before a game starts).
    /// </summary>
    public int Faction
    {
        get => Seat.Faction.Index;
        set => Seat.Faction.Index = value;
    }

    /// <summary>
    /// The faction's <see cref="PlayerFaction.Exists"/>.
    /// </summary>
    public bool Exists => Seat.Faction.Exists;

    /// <summary>
    /// Whether <paramref name="c"/> is of the seat's faction (<c>Character::isPlayerCharacter</c>, <c>FUN_1407916d0</c>, <b>Verified</b>;
    /// <see cref="PlayerFaction.Includes"/>). False for none. Use this for faction-only rules; for "with the player" (including hired squads on a
    /// player-employer AI contract) use <see cref="WithPlayer"/>.
    /// </summary>
    public bool Owns(CharacterCold? c) => Seat.Faction.Includes(c);

    /// <summary>
    /// Whether <paramref name="c"/> is with the seat's faction (<c>Character::isWithThePlayer</c>, <c>FUN_140856bc0</c>, <b>Verified</b>): of it
    /// (<see cref="Owns"/>), or in a squad running an AI contract whose employer is (<see cref="PlayerRoster.ContractEmployer"/>: hired mercenaries,
    /// base-defence mercenaries, escaping slaves on a short contract). False for none. Safe in parallel phases.
    /// </summary>
    public bool WithPlayer(World world, CharacterCold? c) =>
        Owns(c) || c is not null && PlayerRoster.ContractEmployer(world, c) is { } employer && Owns(employer);

    /// <summary>
    /// Compatibility alias for <see cref="Owns"/>, kept for code mods built against it (docs/modding.md "API compatibility").
    /// </summary>
    public bool Includes(CharacterCold? c) => Owns(c);

    /// <summary>
    /// The faction's <see cref="PlayerFaction.FactionName"/>.
    /// </summary>
    public string? FactionName
    {
        get => Seat.Faction.FactionName;
        set => Seat.Faction.FactionName = value;
    }

    /// <summary>
    /// The faction's <see cref="PlayerFaction.FactionTag"/>.
    /// </summary>
    public string? FactionTag
    {
        get => Seat.Faction.FactionTag;
        set => Seat.Faction.FactionTag = value;
    }

    /// <summary>
    /// The faction's <see cref="PlayerFaction.FactionColour"/>.
    /// </summary>
    public string? FactionColour
    {
        get => Seat.Faction.FactionColour;
        set => Seat.Faction.FactionColour = value;
    }

    /// <summary>
    /// The faction's <see cref="PlayerFaction.Money"/>.
    /// </summary>
    public long Money
    {
        get => Seat.Faction.Money;
        set => Seat.Faction.Money = value;
    }

    /// <summary>
    /// The faction's <see cref="PlayerFaction.Home"/>.
    /// </summary>
    public string? Home
    {
        get => Seat.Faction.Home;
        set => Seat.Faction.Home = value;
    }

    /// <summary>
    /// The faction's <see cref="PlayerFaction.SquadAi"/>.
    /// </summary>
    public SquadAi SquadAi
    {
        get => Seat.Faction.SquadAi;
        set => Seat.Faction.SquadAi = value;
    }

    /// <summary>
    /// The faction's <see cref="PlayerFaction.BanditsLoot"/>.
    /// </summary>
    public bool BanditsLoot
    {
        get => Seat.Faction.BanditsLoot;
        set => Seat.Faction.BanditsLoot = value;
    }

    #endregion

    #region Debug cheats

    /// <summary>
    /// The faction's <see cref="PlayerFaction.StatsTo1000"/>.
    /// </summary>
    public bool StatsTo1000
    {
        get => Seat.Faction.StatsTo1000;
        set => Seat.Faction.StatsTo1000 = value;
    }

    /// <summary>
    /// The faction's <see cref="PlayerFaction.AutoHeal"/>.
    /// </summary>
    public bool AutoHeal
    {
        get => Seat.Faction.AutoHeal;
        set => Seat.Faction.AutoHeal = value;
    }

    /// <summary>
    /// The faction's <see cref="PlayerFaction.InstantMove"/>.
    /// </summary>
    public bool InstantMove
    {
        get => Seat.Faction.InstantMove;
        set => Seat.Faction.InstantMove = value;
    }

    /// <summary>
    /// The faction's <see cref="PlayerFaction.OnePunch"/>.
    /// </summary>
    public bool OnePunch
    {
        get => Seat.Faction.OnePunch;
        set => Seat.Faction.OnePunch = value;
    }

    /// <summary>
    /// The faction's <see cref="PlayerFaction.NoStumble"/>.
    /// </summary>
    public bool NoStumble
    {
        get => Seat.Faction.NoStumble;
        set => Seat.Faction.NoStumble = value;
    }

    /// <summary>
    /// The faction's <see cref="PlayerFaction.FastBuild"/>.
    /// </summary>
    public bool FastBuild
    {
        get => Seat.Faction.FastBuild;
        set => Seat.Faction.FastBuild = value;
    }

    /// <summary>
    /// The faction's <see cref="PlayerFaction.FastCraft"/>.
    /// </summary>
    public bool FastCraft
    {
        get => Seat.Faction.FastCraft;
        set => Seat.Faction.FastCraft = value;
    }

    /// <summary>
    /// The faction's <see cref="PlayerFaction.FreeBuild"/>.
    /// </summary>
    public bool FreeBuild
    {
        get => Seat.Faction.FreeBuild;
        set => Seat.Faction.FreeBuild = value;
    }

    /// <summary>
    /// The faction's <see cref="PlayerFaction.Guard"/>.
    /// </summary>
    public bool Guard
    {
        get => Seat.Faction.Guard;
        set => Seat.Faction.Guard = value;
    }

    /// <summary>
    /// The faction's <see cref="PlayerFaction.GuardRadius"/>.
    /// </summary>
    public float GuardRadius
    {
        get => Seat.Faction.GuardRadius;
        set => Seat.Faction.GuardRadius = value;
    }

    /// <summary>
    /// The faction's <see cref="PlayerFaction.GuardAnimals"/>.
    /// </summary>
    public bool GuardAnimals
    {
        get => Seat.Faction.GuardAnimals;
        set => Seat.Faction.GuardAnimals = value;
    }

    #endregion

    #region Character creation

    /// <summary>
    /// The faction's <see cref="PlayerFaction.InCreation"/>.
    /// </summary>
    public bool InCreation
    {
        get => Seat.Faction.InCreation;
        set => Seat.Faction.InCreation = value;
    }

    /// <summary>
    /// The faction's <see cref="PlayerFaction.CreationRaces"/>.
    /// </summary>
    public IReadOnlyList<string> CreationRaces
    {
        get => Seat.Faction.CreationRaces;
        set => Seat.Faction.CreationRaces = value;
    }

    #endregion

    #region Map and factions met

    /// <summary>
    /// The faction's <see cref="PlayerFaction.Know"/>.
    /// </summary>
    public bool Know(int site, TownKnowledge flags) => Seat.Faction.Know(site, flags);

    /// <summary>
    /// The faction's <see cref="PlayerFaction.KnowCamp"/>.
    /// </summary>
    public bool KnowCamp(CampView camp, TownKnowledge flags) => Seat.Faction.KnowCamp(camp, flags);

    /// <summary>
    /// The faction's <see cref="PlayerFaction.Meet"/>.
    /// </summary>
    public bool Meet(int faction) => Seat.Faction.Meet(faction);

    /// <summary>
    /// The faction's <see cref="PlayerFaction.SeeDiscoveries"/>.
    /// </summary>
    internal void SeeDiscoveries() => Seat.Faction.SeeDiscoveries();

    /// <summary>
    /// The faction's <see cref="PlayerFaction.Towns"/>.
    /// </summary>
    public TownKnowledge[] Towns => Seat.Faction.Towns;

    /// <summary>
    /// The faction's <see cref="PlayerFaction.Camps"/>.
    /// </summary>
    public IReadOnlyList<CampView> Camps => Seat.Faction.Camps;

    /// <summary>
    /// The faction's <see cref="PlayerFaction.KnownFactions"/>.
    /// </summary>
    public IReadOnlySet<int> KnownFactions
    {
        get => Seat.Faction.KnownFactions;
        set => Seat.Faction.KnownFactions = value;
    }

    #endregion

    #region Selection and inspection

    /// <summary>
    /// The seat's <see cref="PlayerSeat.Prune"/>.
    /// </summary>
    internal void Prune(CharacterTable table, SquadRegistry squads) => Seat.Prune(table, squads);

    /// <summary>
    /// The seat's <see cref="PlayerSeat.Selection"/>.
    /// </summary>
    public List<CharacterId> Selection => Seat.Selection;

    /// <summary>
    /// The seat's <see cref="PlayerSeat.NextSpeedGroup"/>.
    /// </summary>
    public int NextSpeedGroup
    {
        get => Seat.NextSpeedGroup;
        set => Seat.NextSpeedGroup = value;
    }

    /// <summary>
    /// The seat's <see cref="PlayerSeat.Squad"/>.
    /// </summary>
    public int Squad
    {
        get => Seat.Squad;
        set => Seat.Squad = value;
    }

    /// <summary>
    /// The seat's <see cref="PlayerSeat.Inspected"/>.
    /// </summary>
    public CharacterId Inspected
    {
        get => Seat.Inspected;
        set => Seat.Inspected = value;
    }

    /// <summary>
    /// The seat's <see cref="PlayerSeat.Pointed"/>.
    /// </summary>
    public CharacterId Pointed
    {
        get => Seat.Pointed;
        set => Seat.Pointed = value;
    }

    /// <summary>
    /// The seat's <see cref="PlayerSeat.HighlightCentre"/>.
    /// </summary>
    public System.Numerics.Vector3? HighlightCentre
    {
        get => Seat.HighlightCentre;
        set => Seat.HighlightCentre = value;
    }

    /// <summary>
    /// The seat's <see cref="PlayerSeat.HighlightReach"/>.
    /// </summary>
    public float HighlightReach
    {
        get => Seat.HighlightReach;
        set => Seat.HighlightReach = value;
    }

    /// <summary>
    /// The seat's <see cref="PlayerSeat.VoiceMuted"/>.
    /// </summary>
    public bool VoiceMuted
    {
        get => Seat.VoiceMuted;
        set => Seat.VoiceMuted = value;
    }

    /// <summary>
    /// The seat's <see cref="PlayerSeat.ShownMachines"/>.
    /// </summary>
    public IReadOnlyList<string> ShownMachines
    {
        get => Seat.ShownMachines;
        set => Seat.ShownMachines = value;
    }

    /// <summary>
    /// The seat's <see cref="PlayerSeat.InspectedBuilding"/>.
    /// </summary>
    public string? InspectedBuilding
    {
        get => Seat.InspectedBuilding;
        set => Seat.InspectedBuilding = value;
    }

    /// <summary>
    /// The seat's <see cref="PlayerSeat.InventoryShown"/>.
    /// </summary>
    public List<CharacterId> InventoryShown => Seat.InventoryShown;

    /// <summary>
    /// The seat's <see cref="PlayerSeat.ShownContainers"/>.
    /// </summary>
    public List<string> ShownContainers => Seat.ShownContainers;

    /// <summary>
    /// The seat's <see cref="PlayerSeat.AllSelectedGrids"/>.
    /// </summary>
    public bool AllSelectedGrids
    {
        get => Seat.AllSelectedGrids;
        set => Seat.AllSelectedGrids = value;
    }

    #endregion

    #region Open windows and the held item

    /// <summary>
    /// The seat's <see cref="PlayerSeat.OpenContainer"/>.
    /// </summary>
    public string? OpenContainer
    {
        get => Seat.OpenContainer;
        set => Seat.OpenContainer = value;
    }

    /// <summary>
    /// The seat's <see cref="PlayerSeat.ContainerOpener"/>.
    /// </summary>
    public CharacterId ContainerOpener
    {
        get => Seat.ContainerOpener;
        set => Seat.ContainerOpener = value;
    }

    /// <summary>
    /// The seat's <see cref="PlayerSeat.OpeningContainer"/>.
    /// </summary>
    public string? OpeningContainer
    {
        get => Seat.OpeningContainer;
        set => Seat.OpeningContainer = value;
    }

    /// <summary>
    /// The seat's <see cref="PlayerSeat.ContainerWalker"/>.
    /// </summary>
    public CharacterId ContainerWalker
    {
        get => Seat.ContainerWalker;
        set => Seat.ContainerWalker = value;
    }

    /// <summary>
    /// The seat's <see cref="PlayerSeat.ContainerOpenings"/>.
    /// </summary>
    public int ContainerOpenings
    {
        get => Seat.ContainerOpenings;
        set => Seat.ContainerOpenings = value;
    }

    /// <summary>
    /// The seat's <see cref="PlayerSeat.OpenLoot"/>.
    /// </summary>
    public CharacterId OpenLoot
    {
        get => Seat.OpenLoot;
        set => Seat.OpenLoot = value;
    }

    /// <summary>
    /// The seat's <see cref="PlayerSeat.LootOpener"/>.
    /// </summary>
    public CharacterId LootOpener
    {
        get => Seat.LootOpener;
        set => Seat.LootOpener = value;
    }

    /// <summary>
    /// The seat's <see cref="PlayerSeat.OpeningLoot"/>.
    /// </summary>
    public CharacterId OpeningLoot
    {
        get => Seat.OpeningLoot;
        set => Seat.OpeningLoot = value;
    }

    /// <summary>
    /// The seat's <see cref="PlayerSeat.LootWalker"/>.
    /// </summary>
    public CharacterId LootWalker
    {
        get => Seat.LootWalker;
        set => Seat.LootWalker = value;
    }

    /// <summary>
    /// The seat's <see cref="PlayerSeat.Held"/>.
    /// </summary>
    public Items.HeldItem? Held
    {
        get => Seat.Held;
        set => Seat.Held = value;
    }

    /// <summary>
    /// The seat's <see cref="PlayerSeat.HeldSerial"/>.
    /// </summary>
    public long HeldSerial
    {
        get => Seat.HeldSerial;
        set => Seat.HeldSerial = value;
    }

    /// <summary>
    /// The seat's <see cref="PlayerSeat.InventoriesClosed"/>.
    /// </summary>
    public long InventoriesClosed
    {
        get => Seat.InventoriesClosed;
        set => Seat.InventoriesClosed = value;
    }

    #endregion

    #region State hash

    /// <summary>
    /// Adds the hashed state: faction, money, squad, a changed squad AI, the rename, the home, the maps read, the held item and the selection.
    /// </summary>
    internal void Hash(ref StateHasher h) => Hash(ref h, Seat);

    /// <summary>
    /// Adds <paramref name="seat"/>'s and its faction's hashed state in the order a single player's game has always hashed it, which interleaves the
    /// two (the faction and money, the seat's squad, the faction's options, the seat's hands).
    /// </summary>
    internal static void Hash(ref StateHasher h, PlayerSeat seat)
    {
        seat.Faction.HashIdentity(ref h);
        seat.HashSquad(ref h);
        seat.Faction.HashOptions(ref h);
        seat.HashHands(ref h);
    }

    #endregion
}
