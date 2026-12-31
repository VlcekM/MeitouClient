using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Meitou.Data.Gameplay;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Items;

namespace Meitou.Simulation.Player;

/// <summary>
/// The world's human players (docs/simulation.md "Players"): their seats and the factions they play, each in the order they joined. Seat 0 and its
/// faction are <see cref="World.Player"/>; a single-player game has only them.
/// </summary>
public sealed class PlayerRoster
{
    /// <summary>
    /// The seats, by <see cref="PlayerSeat.Id"/>.
    /// </summary>
    readonly List<PlayerSeat> _seats;

    /// <summary>
    /// The human factions, in the order they were added.
    /// </summary>
    readonly List<PlayerFaction> _factions;

    /// <summary>
    /// The human factions by their <see cref="PlayerFaction.Index"/>, the first added where two share one: what <see cref="Of"/> reads once a roster
    /// is past <see cref="ScanLimit"/> factions (a scan of hundreds of clans on every town and character test costs a server milliseconds a tick).
    /// Rebuilt by <see cref="Reindex"/> when a faction is added or moves, both in serial phases, so the parallel phases only read it.
    /// </summary>
    Dictionary<int, PlayerFaction>? _byIndex;

    /// <summary>
    /// The most factions <see cref="Of"/> still finds by a scan (cheaper than a lookup for a single player's game or a few clans).
    /// </summary>
    const int ScanLimit = 8;

    /// <summary>
    /// Verified alternate logins for saved faction members.
    /// </summary>
    internal MemberLogins Logins { get; } = new();

    /// <summary>
    /// The player ids bound to a faction (<see cref="Bind"/>), in the order bound.
    /// </summary>
    readonly List<(string PlayerId, PlayerFaction Faction)> _bindings = [];

    /// <summary>
    /// Member ids currently joining with unaccepted server rules (<see cref="PlayerSeat.AwaitingRules"/>); runtime only, never saved.
    /// </summary>
    readonly HashSet<string> _awaitingRules = new(StringComparer.Ordinal);

    /// <summary>
    /// The <see cref="PlayerState"/> of each seat, by <see cref="PlayerSeat.Id"/> (<see cref="ViewOf"/>); the first is <see cref="World.Player"/>.
    /// </summary>
    readonly List<PlayerState> _views;

    /// <summary>
    /// Non-null held items across seats stamped serially before <see cref="World"/>'s parallel phases so <see cref="WeightOf"/> avoids scanning
    /// every seat for every stepped character.
    /// </summary>
    readonly List<HeldItem> _actHeld = [];

    /// <summary>
    /// Inspected character ids across seats stamped serially before <see cref="World"/>'s parallel phases so <see cref="Inspects"/> is O(1).
    /// </summary>
    readonly HashSet<CharacterId> _actInspected = [];

    /// <summary>
    /// True while <see cref="_actHeld"/> and <see cref="_actInspected"/> hold a live parallel-phase snapshot.
    /// </summary>
    bool _actViewActive;

    /// <summary>
    /// Moves whenever any human faction's <see cref="PlayerFaction.Dissolved"/> flag changes.
    /// </summary>
    internal long DissolvedRevision { get; private set; }

    /// <summary>
    /// Marks that a human faction's dissolved state changed.
    /// </summary>
    internal void NoteDissolved() => DissolvedRevision++;

    /// <summary>
    /// The roster of <paramref name="first"/>'s seat and faction.
    /// </summary>
    internal PlayerRoster(PlayerState first)
    {
        _views = [first];
        _seats = [first.Seat];
        _factions = [first.Seat.Faction];
        first.Seat.Faction.Roster = this;
    }

    /// <summary>
    /// How the seats share the world: one faction, or a clan each (<see cref="SeatJoinCommand"/>, <see cref="Factions.FoundClanCommand"/>).
    /// </summary>
    public PlayerMode Mode { get; set; }

    /// <summary>
    /// Whether human factions harm each other only at a war both declared (<see cref="MutualWarCommand"/>; docs/simulation.md "Mutual war"): war
    /// takes an offer from each side, and the rest are kept from attacking, robbing or caging each other (<see cref="Factions.ClanShield"/>).
    /// </summary>
    public bool MutualWar { get; set; }

    /// <summary>
    /// The record id of the start the game was begun with (<see cref="Population.PopulationSystem.StartPlayer"/>), which a clan restart takes
    /// (<see cref="RestartClanCommand"/>); null for a game begun before it was kept (the Wanderer start then).
    /// </summary>
    public string? StartId { get; set; }

    /// <summary>
    /// The seats, by <see cref="PlayerSeat.Id"/>.
    /// </summary>
    public IReadOnlyList<PlayerSeat> Seats => _seats;

    /// <summary>
    /// The clock requests of the present seats that made one (<see cref="PlayerSeat.TimeRequest"/>), in seat order: what a server's clock follows
    /// and its snapshots show; a seat that is away, or still making its character (<see cref="OfflineProtection.Held"/>, say after a clan restart),
    /// asks for nothing.
    /// </summary>
    public IEnumerable<(PlayerSeat Seat, PlayerSeat.ClockRequest Request)> ClockRequests()
    {
        foreach (var seat in _seats)
        {
            if (!seat.Away && !OfflineProtection.Held(seat) && seat.TimeRequest is { } request) yield return (seat, request);
        }
    }

    /// <summary>
    /// Whether the server lets only its admins see who asks for which speed in <see cref="PlayerMode.FreeClans"/>
    /// (<c>--hide-speed-voters</c>). Not hashed and not saved.
    /// </summary>
    public bool HideClockVoters { get; internal set; }

    /// <summary>
    /// Whether <see cref="HideClockVoters"/> holds now: only between clans, as co-op's players share one faction.
    /// </summary>
    public bool ClockVotersHidden => HideClockVoters && Mode == PlayerMode.FreeClans;

    /// <summary>
    /// The human factions, in the order they were added.
    /// </summary>
    public IReadOnlyList<PlayerFaction> Factions => _factions;

    /// <summary>
    /// Observe real connections only. The server owns seat zero even when nobody plays.
    /// </summary>
    internal void RecordPresence(long now)
    {
        foreach (var seat in _seats)
            if (seat.Id > 0 && !seat.Away) seat.Faction.LastOnlineUtc = now;
    }

    /// <summary>
    /// Whether any connected remote seat plays <paramref name="faction"/>.
    /// </summary>
    internal bool HasOnlineMember(PlayerFaction faction)
    {
        foreach (var seat in SeatsPlaying(faction))
        {
            if (seat.Id > 0 && !seat.Away) return true;
        }

        return false;
    }

    /// <summary>
    /// Whether <paramref name="faction"/> has been inactive for at least <paramref name="days"/> real days with no connected member. Unknown
    /// <see cref="PlayerFaction.LastOnlineUtc"/> values are never treated as abandoned.
    /// </summary>
    internal bool IsInactive(PlayerFaction faction, long now, float days)
    {
        if (days <= 0 || faction.LastOnlineUtc <= 0) return false;

        return now - faction.LastOnlineUtc >= (long)(days * TimeSpan.SecondsPerDay) && !HasOnlineMember(faction);
    }

    /// <summary>
    /// Whether <paramref name="faction"/> has exactly one human member (including offline bindings) and no active permanent treaty ally or coalition
    /// mate.
    /// </summary>
    internal bool IsSoloWithoutAllies(PlayerFaction faction)
    {
        if (!faction.Exists || faction.Dissolved || HumanMembersOf(faction) != 1) return false;

        foreach (var other in SideOf(faction.Index))
        {
            if (other != faction && other.Exists && !other.Dissolved) return false;
        }

        return true;
    }

    /// <summary>
    /// The <see cref="PlayerState"/> over <paramref name="seat"/> and its faction, the one object per seat (seat 0's is <see cref="World.Player"/>):
    /// what a publish for that seat reads instead of the world's player.
    /// </summary>
    public PlayerState ViewOf(PlayerSeat seat) => _views[seat.Id];

    /// <summary>
    /// How many seats play <paramref name="faction"/> (0 for a loaded clan no one has taken up again).
    /// </summary>
    public int SeatsOf(PlayerFaction faction)
    {
        int seats = 0;
        foreach (var seat in SeatsPlaying(faction))
        {
            if (!seat.Retired) seats++;
        }

        return seats;
    }

    /// <summary>
    /// How many remote player seats (1 and up; seat 0 belongs to the server and never counts) play <paramref name="faction"/>.
    /// </summary>
    public int HumanSeatsOf(PlayerFaction faction)
    {
        int seats = 0;
        foreach (var seat in SeatsPlaying(faction))
        {
            if (seat.Id > 0 && !seat.Retired) seats++;
        }

        return seats;
    }

    /// <summary>
    /// How many distinct human players belong to <paramref name="faction"/>: remote seats (1 and up) plus offline bound player ids
    /// (<see cref="Bindings"/>), so a server restart never shrinks a faction's character cap while members have not reconnected yet.
    /// </summary>
    public int HumanMembersOf(PlayerFaction faction)
    {
        int count = HumanSeatsOf(faction);

        foreach (var (playerId, bound) in _bindings)
        {
            if (bound == faction && !IsSeatedOn(playerId, faction)) count++;
        }

        return count;
    }

    /// <summary>
    /// Fills <paramref name="counts"/> with <see cref="HumanMembersOf"/> of every faction that has a member, in one pass over the seats and the
    /// bindings: a binding to a faction no remote seat plays is a member without looking through the seats.
    /// </summary>
    internal void CountHumanMembers(Dictionary<PlayerFaction, int> counts)
    {
        counts.Clear();
        foreach (var seat in _seats)
        {
            if (seat.Id > 0 && !seat.Retired) CollectionsMarshal.GetValueRefOrAddDefault(counts, seat.Faction, out _)++;
        }

        foreach (var (playerId, bound) in _bindings)
        {
            ref int count = ref CollectionsMarshal.GetValueRefOrAddDefault(counts, bound, out bool counted);
            if (!counted || !IsSeatedOn(playerId, bound)) count++;
        }
    }

    /// <summary>
    /// Whether <paramref name="playerId"/> holds a remote seat (1 and up) on <paramref name="faction"/>.
    /// </summary>
    bool IsSeatedOn(string playerId, PlayerFaction faction)
    {
        foreach (var seat in SeatsPlaying(faction))
        {
            if (seat.Id > 0 && seat.PlayerId == playerId) return true;
        }

        return false;
    }

    /// <summary>
    /// Whether any remote seat (1 and up) is not <see cref="PlayerSeat.Away"/>: a player is connected to the server.
    /// </summary>
    public bool AnyPresent() => _seats.Any(seat => seat.Id > 0 && !seat.Away);

    /// <summary>
    /// How many seats play <paramref name="faction"/> and are not <see cref="PlayerSeat.Away"/>: what keeps a server's faction awake
    /// (<see cref="Population.OfflineSleepers"/>).
    /// </summary>
    public int PresentSeatsOf(PlayerFaction faction)
    {
        int seats = 0;
        foreach (var seat in SeatsPlaying(faction))
        {
            if (!seat.Retired && !seat.Away) seats++;
        }

        return seats;
    }

    /// <summary>
    /// The seat numbered <paramref name="id"/>, or null when there is none.
    /// </summary>
    public PlayerSeat? Seat(int id) => id >= 0 && id < _seats.Count ? _seats[id] : null;

    /// <summary>
    /// The seat that gave <paramref name="command"/>, or null for a seat not at the world.
    /// </summary>
    public PlayerSeat? SeatOf(SimCommand command) => Seat(command.Seat);

    /// <summary>
    /// The characters <paramref name="command"/> orders: the ones it names (<paramref name="named"/>), else its seat's selection (a copy, so the
    /// order may change the selection), a carried one's carrier in its place for the interface's orders (<see cref="OrderGiver.ToCarriers"/>). Seat 0
    /// (the host's and the world's own commands) orders anybody but another human faction's characters and squads the host stepped back from; another
    /// seat only its faction's characters (<see cref="PlayerSeat.MayOrder"/>). None for a seat not at the world.
    /// </summary>
    internal IReadOnlyList<CharacterId> Ordered(CharacterTable table, SimCommand command, IReadOnlyList<CharacterId> named)
    {
        if (SeatOf(command) is not { } seat) return [];

        var who = named.Count > 0 ? named : seat.Selection.ToArray();
        if (OrderGiver.Ordered(command) is not null) who = OrderGiver.ToCarriers(table, who, id => Orders(table, seat, id));
        return [.. who.Where(id => Orders(table, seat, id))];
    }

    /// <summary>
    /// Whether <paramref name="seat"/> may order the character in <paramref name="id"/>'s slot: seat 0 anybody but another human faction's
    /// characters and those of a squad the host stepped back from (<see cref="PlayerSeat.MayControl"/>), another seat its own
    /// (<see cref="PlayerSeat.MayOrder"/>).
    /// </summary>
    bool Orders(CharacterTable table, PlayerSeat seat, CharacterId id) =>
        seat.Id != 0 ? seat.MayOrder(table, id) : !OfOtherHuman(table, seat, id) && !SteppedBack(table, seat, id);

    /// <summary>
    /// Whether the character in <paramref name="id"/>'s slot is of a squad <paramref name="seat"/>'s player stepped back from as the faction's owner.
    /// </summary>
    static bool SteppedBack(CharacterTable table, PlayerSeat seat, CharacterId id) =>
        id.Slot >= 0 && id.Slot < table.HighWater && table.Cold(id.Slot) is { IsPlayer: true } c && !seat.MayControl(c.SquadId);

    /// <summary>
    /// Whether the character in <paramref name="id"/>'s slot is of a human faction other than <paramref name="seat"/>'s: seat 0, the host and the
    /// world, orders anybody else (NPCs, animals; debug and mod orders), never another player's characters.
    /// </summary>
    bool OfOtherHuman(CharacterTable table, PlayerSeat seat, CharacterId id) =>
        id.Slot >= 0 && id.Slot < table.HighWater && OfCharacter(table.Cold(id.Slot)) is { } side && side != seat.Faction;

    /// <summary>
    /// The human faction at <paramref name="faction"/> in the world's faction list, or null when that faction is not played (none for a negative one).
    /// </summary>
    public PlayerFaction? Of(int faction)
    {
        if (faction < 0) return null;
        if (_byIndex is not null) return _byIndex.GetValueOrDefault(faction);

        foreach (var played in _factions)
        {
            if (played.Index == faction) return played;
        }
        return null;
    }

    /// <summary>
    /// How many times a faction was added or moved (<see cref="Reindex"/>): a cache of who the human factions are checks it.
    /// </summary>
    internal int Version { get; private set; }

    /// <summary>
    /// Remakes the lookup of <see cref="Of"/> after a faction was added or its <see cref="PlayerFaction.Index"/> changed; none while the roster is
    /// small.
    /// </summary>
    internal void Reindex()
    {
        Version++;
        if (_factions.Count <= ScanLimit)
        {
            _byIndex = null;
            return;
        }

        var byIndex = new Dictionary<int, PlayerFaction>(_factions.Count);
        foreach (var played in _factions) byIndex.TryAdd(played.Index, played);

        _byIndex = byIndex;
    }

    /// <summary>
    /// Whether <paramref name="faction"/> is a human faction other than the first (the player faction): a clan. What the original's files hold is the
    /// first's; a clan's is never written into them (docs/formats/save.md "Clans").
    /// </summary>
    internal bool IsOtherHuman(int faction) => Of(faction) is { } played && played != _factions[0];

    /// <summary>
    /// The human faction at <paramref name="faction"/>, or the first when that is its index: a single player's game compared faction indexes with the
    /// player's, so a character of no faction (-1) was "the player's" while no game had started. Use it where that comparison stood; null for none.
    /// </summary>
    internal PlayerFaction? Played(int faction) => Of(faction) ?? (faction == _factions[0].Index ? _factions[0] : null);

    /// <summary>
    /// Whether <paramref name="faction"/> is a played one (<see cref="Played"/>).
    /// </summary>
    internal bool IsPlayed(int faction) => Played(faction) is not null;

    /// <summary>
    /// The human faction <paramref name="c"/> is of: the one at its faction index, else (a player character of no played faction, which tests make)
    /// the first, as <see cref="PlayerFaction.Includes"/> counts it; null for none and for a character that is of no human faction.
    /// </summary>
    internal PlayerFaction? OfCharacter(CharacterCold? c)
    {
        if (c is null) return null;

        return Of(c.Faction) ?? (c.IsPlayer ? _factions[0] : null);
    }

    /// <summary>
    /// The human faction a player character of <paramref name="faction"/> is of (<see cref="OfCharacter"/> without the character: a projectile
    /// keeps its shooter's faction and flag); null for none.
    /// </summary>
    internal PlayerFaction? OfCharacter(int faction, bool isPlayer) => Of(faction) ?? (isPlayer ? _factions[0] : null);

    /// <summary>
    /// <see cref="OfCharacter"/>, or the first human faction for a character of none (an NPC the single player's game answered for as its own).
    /// </summary>
    internal PlayerFaction OfOrFirst(CharacterCold? c) => OfCharacter(c) ?? _factions[0];

    /// <summary>
    /// The human faction at <paramref name="faction"/>, or the first for any other (an owner the single player's game answered for as its own).
    /// </summary>
    internal PlayerFaction OfOrFirst(int faction) => Of(faction) ?? _factions[0];

    /// <summary>
    /// The research of the human faction at <paramref name="faction"/>, or the first's for any other (an owner the single player's game answered
    /// for with its one research).
    /// </summary>
    internal ResearchState ResearchOf(int faction) => OfOrFirst(faction).Research;

    /// <summary>
    /// The research improvements of <paramref name="building"/> owned by <paramref name="owner"/>: only a human faction's buildings have any, by
    /// that faction's own research (<b>Verified</b>, <c>FUN_14082ec70</c>); the default for any other owner.
    /// </summary>
    internal BuildingUpgrade UpgradeOf(string building, int owner) =>
        Of(owner) is { } faction ? faction.Research.Upgrade(building) : BuildingUpgrade.None;

    /// <summary>
    /// The research of the human faction <paramref name="c"/> is of, or the first's for a character of none.
    /// </summary>
    internal ResearchState ResearchOf(CharacterCold? c) => OfOrFirst(c).Research;

    /// <summary>
    /// Whether a human faction plays <paramref name="faction"/> (none for -1).
    /// </summary>
    internal bool IsHuman(int faction) => Of(faction) is not null;

    /// <summary>
    /// Whether <paramref name="c"/> is on a human side: a player character, or of a played faction (<see cref="IsPlayed"/>).
    /// </summary>
    internal bool IsHumanSide(CharacterCold c) => c.IsPlayer || IsPlayed(c.Faction);

    /// <summary>
    /// Whether <paramref name="c"/>'s side owns something owned by <paramref name="owner"/>: of a human faction, that one; else (an NPC working for
    /// the player, as a single player's game counted it) any played owner.
    /// </summary>
    internal bool SideOwns(CharacterCold c, int owner) => OfCharacter(c) is { } side ? side.Index == owner : IsPlayed(owner);

    /// <summary>
    /// Bound faction relations table (set by <see cref="Population.PopulationSystem"/>), used for four-tier access checks
    /// (<see cref="Data.Gameplay.AccessTier"/>).
    /// </summary>
    internal Data.Gameplay.FactionRelations? Relations { get; set; }

    /// <summary>
    /// The lists of <see cref="SideOf"/> by faction, and what they were made from.
    /// </summary>
    sealed record Sides(FactionRelations? Relations, int Revision, int Version, ConcurrentDictionary<int, PlayerFaction[]> Lists);

    /// <summary>
    /// The sides worked out since a treaty, a coalition or the factions last changed.
    /// </summary>
    volatile Sides? _sides;

    /// <summary>
    /// The human factions on the side of <paramref name="faction"/> in roster order: itself, permanent allies and coalition mates
    /// (<see cref="FactionRelations.IsTacticalAlly"/>). Kept until one of those changes; workers may ask.
    /// </summary>
    internal PlayerFaction[] SideOf(int faction)
    {
        var relations = Relations;
        int revision = relations?.SidesRevision ?? 0;
        var sides = _sides;
        if (sides is null || sides.Relations != relations || sides.Revision != revision || sides.Version != Version)
            _sides = sides = new Sides(relations, revision, Version, []);

        if (sides.Lists.TryGetValue(faction, out var known)) return known;

        return sides.Lists[faction] = [.. _factions.Where(f => f.Index == faction || relations?.IsTacticalAlly(f.Index, faction) == true)];
    }

    /// <summary>
    /// Whether <paramref name="c"/> may use the production building or storage <paramref name="site"/> (work it, haul to and from it, move items in
    /// and out): checks inn rental exclusivity, ownership, or <see cref="BuildSite.UseAccess"/> against the actor's faction.
    /// </summary>
    internal bool MayUse(CharacterCold c, Construction.BuildSite site)
    {
        int actor = OfCharacter(c)?.Index ?? c.Faction;
        var reach = new StoreReach(HaulReach.Public, actor, Relations);
        return MayPick(c, site, reach);
    }

    /// <summary>
    /// Whether faction <paramref name="actorFaction"/> may use <paramref name="site"/> under <see cref="BuildSite.UseAccess"/> (and inn rentals).
    /// </summary>
    internal bool MayUseSite(int actorFaction, Construction.BuildSite site) =>
        MayUseSite(actorFaction, site.Owner, site.UseAccess, InnRentals.TenantOfSite(site.Id));

    /// <summary>
    /// <see cref="MayUseSite(int, Construction.BuildSite)"/> for any site of faction <paramref name="owner"/> whose use is open to
    /// <paramref name="tier"/> and that is leased to faction <paramref name="tenant"/> (-1: to none).
    /// </summary>
    internal bool MayUseSite(int actorFaction, int owner, Data.Gameplay.AccessTier tier, int tenant)
    {
        if (tenant >= 0) return actorFaction == tenant;
        if (actorFaction == owner) return true;
        if (tier == Data.Gameplay.AccessTier.Private) return false;
        if (tier == Data.Gameplay.AccessTier.Public) return true;

        return Relations is { } rel && rel.AllowsAccess(tier, actorFaction, owner);
    }

    /// <summary>
    /// Whether faction <paramref name="actorFaction"/> may trade at shop counter <paramref name="site"/> under <see cref="BuildSite.TradeAccess"/>.
    /// </summary>
    internal bool MayTradeSite(int actorFaction, Construction.BuildSite site)
    {
        if (actorFaction == site.Owner) return true;
        if (site.TradeAccess == Data.Gameplay.AccessTier.Private) return false;
        if (site.TradeAccess == Data.Gameplay.AccessTier.Public) return true;

        return Relations is { } rel && rel.AllowsAccess(site.TradeAccess, actorFaction, site.Owner);
    }

    /// <summary>
    /// Whether the locked <paramref name="door"/> of another faction lets <paramref name="faction"/> through, shutting and locking again behind it:
    /// an inn tenant (<see cref="Construction.InnRentals.MayPassDoor"/>), or one the owner lets into the building (<see cref="LetIn"/>).
    /// </summary>
    internal bool MayPassDoor(World world, Locks.Fixture door, int faction) =>
        InnRentals.MayPassDoor(world, door, faction) || LetIn(world, door.Building, faction);

    /// <summary>
    /// Whether <paramref name="faction"/> may walk into and out of the locked <paramref name="building"/> of another faction: a tenant in it, or one
    /// its owner lets in (<see cref="LetIn"/>).
    /// </summary>
    internal bool EntersLocked(World world, string building, int faction) =>
        InnRentals.HasTenantInBuilding(world, building, faction) || LetIn(world, building, faction);

    /// <summary>
    /// Whether the entry tier the owner chose for <paramref name="building"/> (<see cref="EntryTierOf"/>) names <paramref name="faction"/>: Ally or
    /// Coalition. A public building's lock holds for everyone, and a frozen owner's (<see cref="OfflineProtection.Frozen"/>) lets no ally in.
    /// </summary>
    bool LetIn(World world, string building, int faction)
    {
        int owner = world.Fixtures.DoorOwner(building);
        if (faction < 0 || owner == faction || !IsPlayed(owner) || Relations is not { } rel || world.Offline.Frozen(owner)) return false;

        var tier = EntryTierOf(world, building);
        return tier is Data.Gameplay.AccessTier.Ally or Data.Gameplay.AccessTier.Coalition && rel.AllowsAccess(tier.Value, faction, owner);
    }

    /// <summary>
    /// The one way to read whom the owner of <paramref name="building"/> lets in, never <see cref="Construction.BuildSite.EntryAccess"/> alone: a
    /// built one's own tier, else a town building's (<see cref="Locks.FixtureRegistry.AccessOf"/>; null: none set).
    /// </summary>
    internal Data.Gameplay.AccessTier? EntryTierOf(World world, string building) =>
        world.Buildings.Find(building)?.EntryAccess ?? world.Fixtures.AccessOf(building);

    /// <summary>
    /// Whether faction <paramref name="actorFaction"/> may repair a building, door or gate owned by <paramref name="ownerFaction"/>: its own, or
    /// another played human faction's that is a permanent treaty ally or coalition mate (<see cref="Data.Gameplay.FactionRelations.IsTacticalAlly"/>).
    /// </summary>
    internal bool MayRepair(int actorFaction, int ownerFaction) =>
        ownerFaction == actorFaction
        || IsPlayed(ownerFaction) && Relations is { } rel && rel.IsTacticalAlly(actorFaction, ownerFaction);

    /// <summary>
    /// Ally access advertised to clients and used for placement. Freezing the owner suspends permission without changing the saved setting.
    /// </summary>
    internal Construction.OutpostBuildAccess BuildAccess(World world, Construction.PlayerTown town) =>
        town.AllyBuildAccess != Construction.OutpostBuildAccess.Off && IsPlayed(town.Owner) && !world.Offline.Frozen(town.Owner)
            ? town.AllyBuildAccess
            : Construction.OutpostBuildAccess.Off;

    /// <summary>
    /// Whether faction <paramref name="actorFaction"/> may build inside outpost <paramref name="town"/>: its own, or another played human faction's
    /// unfrozen outpost whose <see cref="Construction.PlayerTown.AllyBuildAccess"/> permits permanent treaty allies or coalition mates.
    /// </summary>
    internal bool MayBuildInTown(World world, Construction.PlayerTown town, int actorFaction)
    {
        if (town.Owner == actorFaction) return true;
        if (Relations is not { } rel) return false;

        return BuildAccess(world, town) switch
        {
            Construction.OutpostBuildAccess.Ally => rel.Treaty(actorFaction, town.Owner) == Data.Gameplay.FactionTreaty.Allied,
            Construction.OutpostBuildAccess.Coalition => rel.IsTacticalAlly(actorFaction, town.Owner),
            _ => false,
        };
    }

    /// <summary>
    /// Whether <paramref name="c"/> may take the production building or storage <paramref name="site"/> under <paramref name="reach"/>: when leased
    /// as an inn rental, only the tenant faction; else one its side owns (<see cref="SideOwns"/>), or one whose <see cref="BuildSite.UseAccess"/>
    /// and the reach both permit (<see cref="StoreReach.TakesPublic"/>). An automatic storage pick passes <see cref="StoreReachOf"/>.
    /// </summary>
    internal bool MayPick(CharacterCold c, Construction.BuildSite site, StoreReach reach) =>
        InnRentals.TenantOfSite(site.Id) is >= 0 and var tenant
            ? OfCharacter(c)?.Index == tenant
            : reach.TakesPublic(site) || SideOwns(c, site.Owner);

    /// <summary>
    /// The reach of <paramref name="c"/>'s automatic storage picks: <paramref name="overrideReach"/> when set (a per-job override), else its human
    /// faction's <see cref="PlayerFaction.HaulReach"/>, or <see cref="StoreReach.Any"/> for a character of none or in a world of one human faction
    /// (nobody else's storage to tell apart). Asked once per search.
    /// </summary>
    internal StoreReach StoreReachOf(World world, CharacterCold c, HaulReach? overrideReach = null)
    {
        if (_factions.Count < 2 || OfCharacter(c) is not { } own) return StoreReach.Any;

        var effective = overrideReach ?? own.HaulReach;
        var relations = Relations ?? world.SystemOf<Population.PopulationSystem>()?.Data.Relations;
        return new StoreReach(effective, own.Index, relations);
    }

    /// <summary>
    /// The faction index of the seat that gave <paramref name="command"/>, or <see cref="int.MinValue"/> (matching no owner) for a seat not at the
    /// world.
    /// </summary>
    internal int FactionIndexOf(SimCommand command) => SeatOf(command)?.Faction.Index ?? int.MinValue;

    /// <summary>
    /// Whether any seat has the character <paramref name="id"/> selected.
    /// </summary>
    internal bool Selects(CharacterId id)
    {
        foreach (var seat in _seats)
        {
            if (seat.Selection.Contains(id)) return true;
        }
        return false;
    }

    /// <summary>
    /// The first seat playing <paramref name="faction"/>, or seat 0 when it has none.
    /// </summary>
    internal PlayerSeat SeatOrFirst(PlayerFaction faction) => SeatsPlaying(faction) is { Count: > 0 } seats ? seats[0] : _seats[0];

    /// <summary>
    /// Whether <paramref name="c"/> is of a human faction's side (<see cref="OfCharacter"/>).
    /// </summary>
    internal bool Includes(CharacterCold? c) => OfCharacter(c) is not null;

    /// <summary>
    /// The human faction <paramref name="c"/> is with (<c>Character::isWithThePlayer</c>, <c>FUN_140856bc0</c>, <b>Verified</b>, for each human
    /// faction): its own (<see cref="OfCharacter(CharacterCold?)"/>), else that of the employer of an AI contract its squad runs
    /// (<see cref="ContractEmployer"/>); null for none. Safe in parallel phases.
    /// </summary>
    internal PlayerFaction? WithWhom(World world, CharacterCold? c)
    {
        if (OfCharacter(c) is { } own) return own;
        if (c is null) return null;

        return ContractEmployer(world, c) is { } employer ? OfCharacter(employer) : null;
    }

    /// <summary>
    /// Whether <paramref name="c"/> is with a human faction (<see cref="WithWhom"/>).
    /// </summary>
    internal bool WithHuman(World world, CharacterCold? c) => WithWhom(world, c) is not null;

    /// <summary>
    /// The employer of the AI contract <paramref name="c"/>'s squad runs (hired mercenaries, base-defence mercenaries, escaping slaves on a short
    /// contract: the squad AI's <see cref="Ai.Blackboard.MissionEmployer"/> while it has a <see cref="Ai.Blackboard.Contract"/>), or null.
    /// </summary>
    internal static CharacterCold? ContractEmployer(World world, CharacterCold c)
    {
        var board = c.Ai?.Squad.Ai ?? (c.SquadId >= 0 ? world.Squads.Find(c.SquadId)?.Ai : null);
        if (board is not { Contract: not null, MissionEmployer.IsNone: false }) return null;

        return world.Characters.TryResolveNext(board.MissionEmployer, out int slot) ? world.Characters.Cold(slot) : null;
    }

    /// <summary>
    /// The first seat playing the faction <paramref name="c"/> is of, or null when it is of none or its faction has no seat.
    /// </summary>
    internal PlayerSeat? SeatFor(CharacterCold? c)
    {
        var faction = OfCharacter(c);
        if (faction is null) return null;

        return SeatsPlaying(faction) is { Count: > 0 } seats ? seats[0] : null;
    }

    /// <summary>
    /// <see cref="SeatFor"/>, or seat 0 for a character no seat plays (an NPC at a window, as a single player's game gave it the one seat).
    /// </summary>
    internal PlayerSeat SeatOrFirst(CharacterCold? c) => SeatFor(c) ?? _seats[0];

    /// <summary>
    /// The squad AI options the faction of <paramref name="c"/> follows: its human faction's, or the first one's for a character of none (the
    /// original reads the player's options for everyone, <see cref="SquadAiRules.For"/>).
    /// </summary>
    internal SquadAi SquadAiOf(CharacterCold? c) => OfOrFirst(c).SquadAi;

    /// <summary>
    /// Whether any human faction's options hold <paramref name="option"/>.
    /// </summary>
    internal bool AnySquadAi(SquadAi option)
    {
        for (int i = 0; i < _factions.Count; i++)
        {
            if ((_factions[i].SquadAi & option) != 0) return true;
        }
        return false;
    }

    /// <summary>
    /// Stamps active held items and inspected character ids across all seats once before parallel think/move/act phases.
    /// </summary>
    internal void StampActView()
    {
        _actHeld.Clear();
        _actInspected.Clear();
        for (int i = 0; i < _seats.Count; i++)
        {
            var seat = _seats[i];
            if (seat.Held is { } held) _actHeld.Add(held);
            if (!seat.Inspected.IsNone) _actInspected.Add(seat.Inspected);
        }

        _actViewActive = true;
    }

    /// <summary>
    /// Releases the parallel-phase snapshot stamped by <see cref="StampActView"/>.
    /// </summary>
    internal void ClearActView()
    {
        _actViewActive = false;
        _actHeld.Clear();
        _actInspected.Clear();
    }

    /// <summary>
    /// The weight of <paramref name="inventory"/>'s content (<see cref="Inventory.ContentWeight(bool)"/>) with the item on any seat's mouse that was
    /// lifted from it (<see cref="Inventory.ContentWeight(HeldItem?, bool)"/>: the original keeps counting a held item in the section it came from).
    /// </summary>
    internal float WeightOf(Inventory inventory, bool skipDeath)
    {
        float weight = inventory.ContentWeight(skipDeath);
        if (_actViewActive)
        {
            for (int i = 0; i < _actHeld.Count; i++) weight += inventory.HeldWeight(_actHeld[i], skipDeath);
            return weight;
        }

        for (int i = 0; i < _seats.Count; i++)
        {
            if (_seats[i].Held is { } held) weight += inventory.HeldWeight(held, skipDeath);
        }
        return weight;
    }

    /// <summary>
    /// Whether any seat inspects the character <paramref name="id"/> (<see cref="PlayerSeat.Inspected"/>).
    /// </summary>
    internal bool Inspects(CharacterId id)
    {
        if (_actViewActive) return _actInspected.Count > 0 && _actInspected.Contains(id);

        for (int i = 0; i < _seats.Count; i++)
        {
            if (_seats[i].Inspected == id) return true;
        }
        return false;
    }

    /// <summary>
    /// Adds a human faction playing <paramref name="faction"/> of the world's faction list.
    /// </summary>
    internal PlayerFaction AddFaction(int faction)
    {
        var added = new PlayerFaction
        {
            Index = faction,
            Roster = this,
            Ordinal = _factions.Count,
            BanditsLoot = _factions[0].BanditsLoot,
        };

        _factions.Add(added);
        Reindex();
        return added;
    }

    /// <summary>
    /// Adds a seat playing <paramref name="faction"/>, numbered after the last.
    /// </summary>
    internal PlayerSeat AddSeat(PlayerFaction faction) => AddSeat(faction, null);

    /// <summary>
    /// Marks <paramref name="playerId"/> as awaiting server join rules acceptance before its seat enters the world.
    /// </summary>
    internal void MarkAwaitingRules(string playerId) => _awaitingRules.Add(playerId);

    /// <summary>
    /// Clears the awaiting-rules mark for <paramref name="playerId"/>.
    /// </summary>
    internal void ClearAwaitingRules(string? playerId)
    {
        if (playerId is not null) _awaitingRules.Remove(playerId);
    }

    /// <summary>
    /// Whether <paramref name="playerId"/> is marked as awaiting server join rules acceptance.
    /// </summary>
    internal bool IsAwaitingRules(string? playerId) => playerId is not null && _awaitingRules.Contains(playerId);

    /// <summary>
    /// Adds a seat playing <paramref name="faction"/> for the player <paramref name="playerId"/> (null: none), named <paramref name="playerName"/>,
    /// numbered after the last. A player id not bound yet is bound to the faction (<see cref="Bind"/>).
    /// </summary>
    internal PlayerSeat AddSeat(PlayerFaction faction, string? playerId, string? playerName = null)
    {
        bool awaitingRules = IsAwaitingRules(playerId);
        var added = new PlayerSeat(_seats.Count, faction) { PlayerId = playerId, PlayerName = playerName, AwaitingRules = awaitingRules, Away = awaitingRules };
        _seats.Add(added);
        _views.Add(new PlayerState(added));
        if (playerId is not null) Bind(playerId, faction);
        Membership++;

        return added;
    }

    /// <summary>
    /// The player ids bound to a faction and the faction each is bound to, in the order bound. A player id keeps its faction across saves
    /// (docs/formats/save.md "Clans"), so the player is seated on it again when they join again.
    /// </summary>
    public IReadOnlyList<(string PlayerId, PlayerFaction Faction)> Bindings => _bindings;

    /// <summary>
    /// The faction <paramref name="playerId"/> is bound to, or null for an id not bound (or none).
    /// </summary>
    public PlayerFaction? FactionOfPlayer(string? playerId)
    {
        if (playerId is null) return null;

        foreach (var (id, faction) in _bindings)
        {
            if (id == playerId) return faction;
        }
        return null;
    }

    /// <summary>
    /// Binds <paramref name="playerId"/> to <paramref name="faction"/> unless it is bound already; true when it was bound now.
    /// </summary>
    internal bool Bind(string playerId, PlayerFaction faction)
    {
        if (FactionOfPlayer(playerId) is not null) return false;

        _bindings.Add((playerId, faction));
        Membership++;
        return true;
    }

    /// <summary>
    /// The invitations seats gave each other to play a faction (docs/simulation.md "Players"): runtime only, not saved.
    /// </summary>
    public ClanInvites Invites { get; } = new();

    /// <summary>
    /// The property offers between human factions (docs/simulation.md "Property transfer"): runtime only, not saved.
    /// </summary>
    public Construction.PropertyOffers Offers { get; } = new();

    /// <summary>
    /// Eminent domain over houses in towns: the market prices paid and the reclaims under notice (docs/simulation.md "Eminent domain"); saved
    /// with the house market.
    /// </summary>
    public Construction.HouseReclaims Reclaims { get; } = new();

    /// <summary>
    /// The houses rented out between human factions (docs/simulation.md "Renting"); saved with the house market.
    /// </summary>
    public Construction.HouseLeases Leases { get; } = new();

    /// <summary>
    /// Per-bed, per-chest and bed+chest combo rentals between human factions (docs/simulation.md "Inn rentals"); saved with the house market.
    /// </summary>
    public Construction.InnRentals InnRentals { get; } = new();

    /// <summary>
    /// Dedicated-server daily NPC-town property upkeep billing state (docs/simulation.md "Property upkeep"); saved with
    /// the house market.
    /// </summary>
    public Construction.PropertyUpkeep Upkeep { get; } = new();

    /// <summary>
    /// Whether <paramref name="building"/>, a house or a building of an outpost, may not change hands now: a reclaim's notice holds it
    /// (<see cref="Construction.HouseReclaims"/>) or it is rented out (<see cref="Construction.HouseLeases"/>). It may then be neither given,
    /// traded, sold nor rented out.
    /// </summary>
    public bool Locked(string building) => Reclaims.IsPending(building) || Leases.IsLeased(building);

    /// <summary>
    /// Whether <paramref name="property"/> may not change hands now (<see cref="Locked"/>); an outpost never is.
    /// </summary>
    public bool Locks(Construction.PropertyRef property) => !property.IsOutpost && Locked(property.Building);

    /// <summary>
    /// Session trades and counter orders.
    /// </summary>
    internal Trading.Exchange Exchange { get; } = new();

    /// <summary>
    /// Custom player-placed map pins, filtered per seat by visibility scope.
    /// </summary>
    internal MapPinStore Pins { get; } = new();

    /// <summary>
    /// The peace offers between human factions at war and, with <see cref="MutualWar"/>, the war offers between the others (docs/simulation.md
    /// "War and peace"): runtime only, not saved.
    /// </summary>
    public Factions.PeaceOffers Peace { get; } = new();

    /// <summary>
    /// The pending offers by characters of one human faction to pick up characters of another (docs/simulation.md "Carrying, rescue and looting"):
    /// runtime only, not saved.
    /// </summary>
    public Carrying.CarryOffers CarryOffers { get; } = new();

    /// <summary>
    /// Cross-clan sparring for this session.
    /// </summary>
    internal Combat.Sparring Sparring { get; } = new();

    /// <summary>
    /// Temporary multi-faction coalitions, pending invitations, and live tactical pings.
    /// </summary>
    public Factions.CoalitionRegistry Coalitions { get; } = new();

    /// <summary>
    /// First-class N-to-N wars, pending war proposals, peace offers, and mid-war reinforcement requests.
    /// </summary>
    public Factions.WarRegistry Wars { get; } = new();

    /// <summary>
    /// Anti-ninja boss loot claim tracker (>50% damage received threshold on unique bosses).
    /// </summary>
    public Population.BossLootClaims BossClaims { get; } = new();

    /// <summary>
    /// Seats <paramref name="seat"/> on <paramref name="faction"/>, which it did not play (a clan it founded, or the one it accepted): its
    /// <see cref="PlayerSeat.Rehome"/>, its player's binding follows, and the invitations it gave lapse (they named its old faction). The faction it
    /// left keeps its characters and sleeps when no present seat plays it (<see cref="PresentSeatsOf"/>).
    /// </summary>
    internal void MoveSeat(PlayerSeat seat, PlayerFaction faction)
    {
        seat.Faction.Roles.Forget(seat.MemberKey);
        faction.Roles.Owner ??= seat.MemberKey;
        seat.Rehome(faction);
        Invites.RemoveGivenBy(seat.Id);
        if (seat.PlayerId is { } playerId) Rebind(playerId, faction);
        Membership++;
    }

    /// <summary>
    /// Binds <paramref name="playerId"/> to <paramref name="faction"/> in place of the faction it was bound to (a new binding when it had none).
    /// </summary>
    internal void Rebind(string playerId, PlayerFaction faction)
    {
        int at = _bindings.FindIndex(b => b.PlayerId == playerId);
        if (at < 0) _bindings.Add((playerId, faction));
        else _bindings[at] = (playerId, faction);

        Membership++;
    }

    /// <summary>
    /// Replaces <paramref name="oldPlayerId"/>'s binding with <paramref name="newPlayerId"/> on <paramref name="faction"/> without touching
    /// <see cref="PlayerFaction.Roles"/> (used when transferring an account's membership and roles together).
    /// </summary>
    internal void ReplaceBinding(string oldPlayerId, string newPlayerId, PlayerFaction faction)
    {
        _bindings.RemoveAll(b => b.PlayerId == newPlayerId);
        int at = _bindings.FindIndex(b => b.PlayerId == oldPlayerId);
        if (at < 0) _bindings.Add((newPlayerId, faction));
        else _bindings[at] = (newPlayerId, faction);

        Membership++;
    }

    /// <summary>
    /// Forgets the binding of <paramref name="playerId"/> and their role in that faction: they next join as a new player.
    /// </summary>
    internal void Unbind(string playerId)
    {
        FactionOfPlayer(playerId)?.Roles.Forget(playerId);
        _bindings.RemoveAll(b => b.PlayerId == playerId);
        Membership++;
    }

    /// <summary>
    /// How many times a seat was added or moved or a player id bound: <see cref="Factions.Leadership"/> checks the owners again when it changes.
    /// </summary>
    internal int Membership { get; private set; } = 1;

    /// <summary>
    /// The <see cref="Membership"/> the owners were last checked at (<see cref="Factions.Leadership.Step"/>).
    /// </summary>
    internal int RolesChecked { get; set; }

    /// <summary>
    /// The seats by the faction they play and by member, as of one <see cref="Membership"/>; the seats of a faction are in seat order.
    /// </summary>
    sealed record SeatIndex(int Membership, Dictionary<PlayerFaction, List<PlayerSeat>> ByFaction,
        Dictionary<(PlayerFaction, string), PlayerSeat> ByMember);

    /// <summary>
    /// The last index made (<see cref="SeatsByFaction"/>).
    /// </summary>
    volatile SeatIndex? _seatIndex;

    /// <summary>
    /// The index of the seats as they are now. Any thread while no seat changes: two that find it out of date each make the same one.
    /// </summary>
    SeatIndex SeatsByFaction()
    {
        if (_seatIndex is { } known && known.Membership == Membership) return known;

        var index = new SeatIndex(Membership, [], []);
        foreach (var seat in _seats)
        {
            if (seat.Retired) continue;
            if (!index.ByFaction.TryGetValue(seat.Faction, out var playing)) index.ByFaction[seat.Faction] = playing = [];

            playing.Add(seat);
            if (seat.Id > 0) index.ByMember.TryAdd((seat.Faction, seat.MemberKey), seat);
        }

        return _seatIndex = index;
    }

    /// <summary>
    /// The seats that play <paramref name="faction"/>, seat 0 and retired ones included, in seat order. Any thread while no seat changes.
    /// </summary>
    internal IReadOnlyList<PlayerSeat> SeatsPlaying(PlayerFaction faction) => SeatsByFaction().ByFaction.TryGetValue(faction, out var seats) ? seats : [];

    /// <summary>
    /// The first remote seat (1 and up) on <paramref name="faction"/> of the member <paramref name="key"/>; null for none. Any thread while no seat
    /// changes.
    /// </summary>
    internal PlayerSeat? RemoteSeatOf(PlayerFaction faction, string key) => SeatsByFaction().ByMember.GetValueOrDefault((faction, key));

    /// <summary>
    /// The member keys of <paramref name="faction"/>'s players (<see cref="PlayerSeat.MemberKey"/>): its seats' that a player plays or may come back
    /// to (the host's seat 0 only when <paramref name="hostPlays"/>: not a dedicated server's), then the player ids bound to it, each once.
    /// </summary>
    internal List<string> MembersOf(PlayerFaction faction, bool hostPlays)
    {
        var keys = new List<string>();
        foreach (var seat in SeatsPlaying(faction))
        {
            if ((seat.Id > 0 || hostPlays) && !keys.Contains(seat.MemberKey)) keys.Add(seat.MemberKey);
        }

        foreach (var (playerId, bound) in _bindings)
        {
            if (bound == faction && !keys.Contains(playerId)) keys.Add(playerId);
        }

        return keys;
    }

    /// <summary>
    /// Whether <paramref name="key"/> holds a seat on <paramref name="faction"/> (seat 0 only when <paramref name="hostPlays"/>).
    /// </summary>
    internal bool HasSeatOn(PlayerFaction faction, string key, bool hostPlays)
    {
        foreach (var seat in SeatsPlaying(faction))
        {
            if ((seat.Id > 0 || hostPlays) && seat.MemberKey == key) return true;
        }

        return false;
    }

    /// <summary>
    /// Whether <paramref name="key"/> belongs to <paramref name="faction"/>: holds a seat on it (seat 0 only when <paramref name="hostPlays"/>)
    /// or is bound to it (<see cref="Bindings"/>).
    /// </summary>
    internal bool IsMember(PlayerFaction faction, string key, bool hostPlays)
    {
        if (HasSeatOn(faction, key, hostPlays)) return true;

        foreach (var (playerId, bound) in _bindings)
        {
            if (bound == faction && playerId == key) return true;
        }

        return false;
    }

    /// <summary>
    /// Whether a seat is held by the player <paramref name="playerId"/>.
    /// </summary>
    internal bool IsSeated(string playerId)
    {
        foreach (var seat in _seats)
        {
            if (seat.PlayerId == playerId) return true;
        }
        return false;
    }

    /// <summary>
    /// Prunes every seat (<see cref="PlayerSeat.Prune"/>; serial phases, after the commit).
    /// </summary>
    internal void Prune(CharacterTable table, SquadRegistry squads)
    {
        foreach (var seat in _seats)
        {
            seat.Prune(table, squads);
        }

        foreach (var faction in _factions)
        {
            faction.Roles.PruneSquads(squads);
        }
    }

    /// <summary>
    /// Adds the research of the factions that changed it in play: the first's as a single player's game hashes it, then each other faction's
    /// after its ordinal.
    /// </summary>
    internal void HashResearch(ref StateHasher h)
    {
        if (_factions[0].Research.Changed) _factions[0].Research.Hash(ref h);

        for (int i = 1; i < _factions.Count; i++)
        {
            if (!_factions[i].Research.Changed) continue;

            h.Add(i);
            _factions[i].Research.Hash(ref h);
        }
    }

    /// <summary>
    /// Adds the hashed state: seat 0 and its faction as a single player's game hashes them (<see cref="PlayerState.Hash(ref StateHasher, PlayerSeat)"/>),
    /// then every other faction and seat, so a single-player game hashes as it always has.
    /// </summary>
    internal void Hash(ref StateHasher h)
    {
        var first = _seats[0];
        PlayerState.Hash(ref h, first);
        if (Mode != PlayerMode.SharedCoop) h.Add((byte)Mode);   // a single player's game hashes as before the modes
        if (MutualWar) h.Add((byte)0x4D);   // a game without it hashes as before the option

        foreach (var faction in _factions)
        {
            if (faction == first.Faction) continue;
            faction.HashIdentity(ref h);
            faction.HashOptions(ref h);
        }
        for (int i = 1; i < _seats.Count; i++)
        {
            var seat = _seats[i];
            h.Add(_factions.IndexOf(seat.Faction));
            seat.HashSquad(ref h);
            seat.HashHands(ref h);
        }

        foreach (var (playerId, faction) in _bindings)
        {
            h.Add(Rng.StableHash(playerId));
            h.Add(_factions.IndexOf(faction));
        }

        HashRoles(ref h);
        Coalitions.Hash(ref h);
        Wars.Hash(ref h);
    }

    /// <summary>
    /// Adds each faction's roles that say more than a single player's game (<see cref="FactionRoles.Hash"/>): the first faction owned by the host's
    /// seat, any other by nobody yet.
    /// </summary>
    void HashRoles(ref StateHasher h)
    {
        for (int i = 0; i < _factions.Count; i++)
        {
            if (!_factions[i].Roles.Changed(i == 0 ? _seats[0].MemberKey : null)) continue;

            h.Add(i);
            _factions[i].Roles.Hash(ref h, i == 0 ? _seats[0].MemberKey : null);
        }
    }
}
