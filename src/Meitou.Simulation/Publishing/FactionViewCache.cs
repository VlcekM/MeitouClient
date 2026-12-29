using System.Collections.Concurrent;
using Meitou.Data.Gameplay;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Publishing;

/// <summary>
/// The faction views of a world as its publish shows them: the human factions and treaties (<see cref="WorldSnapshot.HumanFactions"/>,
/// <see cref="WorldSnapshot.Treaties"/>, one revision for both) and each human faction's standing to every faction
/// (<see cref="WorldSnapshot.Standings"/>, a revision for each). Each is checked against what it was last time without building a list, and made
/// again only when it differs.
/// </summary>
internal sealed class FactionViewCache(World world)
{
    #region Human factions and treaties

    /// <summary>
    /// The human factions as last published.
    /// </summary>
    IReadOnlyList<HumanFactionView> _humans = [];

    /// <summary>
    /// The treaties as last published.
    /// </summary>
    IReadOnlyList<TreatyView> _treaties = [];

    /// <summary>
    /// The coalitions as last published.
    /// </summary>
    IReadOnlyList<CoalitionView> _coalitions = [];

    /// <summary>
    /// The active wars as last published.
    /// </summary>
    IReadOnlyList<ActiveWarView> _wars = [];

    /// <summary>
    /// Cached coalition registry version for <see cref="_coalitions"/>.
    /// </summary>
    int _coalitionVersion = -1;

    /// <summary>
    /// Cached war registry version for <see cref="_wars"/>.
    /// </summary>
    int _warVersion = -1;

    /// <summary>
    /// Per-faction capped head and led-squads-in-use counts reused across publishes.
    /// </summary>
    readonly Dictionary<int, (int Heads, int Squads)> _counts = [];

    /// <summary>
    /// Per-faction human member counts reused across publishes (<see cref="PlayerRoster.CountHumanMembers"/>).
    /// </summary>
    readonly Dictionary<PlayerFaction, int> _members = [];

    /// <summary>
    /// The ticks a server keeps <see cref="_counts"/> and <see cref="_members"/> for: the head counts of a list, taken from every clan's squads.
    /// </summary>
    const int ServerCountTicks = 6;

    /// <summary>
    /// The tick <see cref="_counts"/> and <see cref="_members"/> were last taken at; -1 before.
    /// </summary>
    long _countedAt = -1;

    /// <summary>
    /// How often the human factions, treaties, coalitions, or wars changed (<see cref="WorldSnapshot.FactionsRevision"/>).
    /// </summary>
    public long FactionsRevision { get; private set; }

    /// <summary>
    /// The human factions now but the dissolved clans (<see cref="Factions.ClanDissolution"/>), the list last published while they are the same.
    /// </summary>
    public IReadOnlyList<HumanFactionView> Humans(PopulationData? population)
    {
        var relations = population?.Relations;
        var roster = world.Players;
        if (!KeepsCounts())
        {
            _countedAt = world.Tick;
            CountHeadsAndSquads(roster);
            roster.CountHumanMembers(_members);
        }

        bool coalSame = _coalitionVersion == roster.Coalitions.Version;
        bool warSame = _warVersion == roster.Wars.Version;
        if (HumansMatch(roster, relations) && TreatiesMatch(relations) && coalSame && warSame) return _humans;

        _humans = [.. roster.Factions.Where(static f => !f.Dissolved).Select(f => HumanOf(roster, f, relations))];
        _treaties = relations is null ? [] : [.. relations.Treaties.Select(static t => new TreatyView(t.Key.Item1, t.Key.Item2, t.Value))];
        if (!coalSame)
        {
            _coalitions = roster.Coalitions.PublicViews();
            _coalitionVersion = roster.Coalitions.Version;
        }

        if (!warSame)
        {
            _wars = roster.Wars.PublicViews();
            _warVersion = roster.Wars.Version;
        }

        FactionsRevision++;
        return _humans;
    }

    /// <summary>
    /// Whether the counts of an earlier publish still serve this one: on a server for <see cref="ServerCountTicks"/>, but not when a tick is
    /// published again (<see cref="World.RepeatedPublish"/>).
    /// </summary>
    bool KeepsCounts() =>
        world.Settings.Server is not null && !world.RepeatedPublish && _countedAt >= 0 && world.Tick - _countedAt < ServerCountTicks;

    /// <summary>
    /// Fills <see cref="_counts"/> with each human faction's capped living heads and count of led squads in use in one pass over player squads.
    /// </summary>
    void CountHeadsAndSquads(PlayerRoster roster)
    {
        _counts.Clear();
        var table = world.Characters;
        foreach (var squad in world.Squads.All)
        {
            if (squad.Dead || squad.PlatoonId >= 0 || roster.Of(squad.Faction) is not { Exists: true, Dissolved: false }) continue;

            _counts.TryGetValue(squad.Faction, out var entry);
            if (!squad.Independent && squad.InUse) entry.Squads++;
            if (!squad.Uncounted)
            {
                foreach (var id in squad.Members)
                {
                    if (table.TryResolveNext(id, out int slot) && SquadManagement.IsHead(table.Next[slot].Alive, table.Cold(slot)))
                        entry.Heads++;
                }
            }

            _counts[squad.Faction] = entry;
        }
    }

    /// <summary>
    /// Active coalitions as last published (updated with <see cref="Humans"/>).
    /// </summary>
    public IReadOnlyList<CoalitionView> Coalitions => _coalitions;

    /// <summary>
    /// Active N-to-N wars as last published (updated with <see cref="Humans"/>).
    /// </summary>
    public IReadOnlyList<ActiveWarView> ActiveWars => _wars;

    /// <summary>
    /// The seats as last published.
    /// </summary>
    IReadOnlyList<SeatListing> _seats = [];

    /// <summary>
    /// The seats now and the faction each plays, the list last published while they are the same.
    /// </summary>
    public IReadOnlyList<SeatListing> Players()
    {
        var seats = world.Players.Seats;
        if (SeatsMatch(seats)) return _seats;

        return _seats = [.. seats.Where(static s => !s.Retired).Select(SeatOf)];
    }

    /// <summary>
    /// The listing of <paramref name="seat"/>.
    /// </summary>
    static SeatListing SeatOf(PlayerSeat seat) =>
        new(seat.Id, seat.Faction.Index, seat.Away)
        {
            PlayerName = seat.PlayerName,
            Role = seat.Faction.Roles.RoleOf(seat.MemberKey),
            HideName = seat.HideName,
            VoiceMuted = seat.VoiceMuted,
        };

    /// <summary>
    /// Whether <see cref="_seats"/> still says who the seats are, compared inline without allocating <see cref="SeatListing"/> instances.
    /// </summary>
    bool SeatsMatch(IReadOnlyList<PlayerSeat> seats)
    {
        int shown = 0;
        for (int i = 0; i < seats.Count; i++)
        {
            var seat = seats[i];
            if (seat.Retired) continue;
            if (shown >= _seats.Count) return false;

            var cur = _seats[shown++];
            if (cur.Seat != seat.Id || cur.Faction != seat.Faction.Index || cur.Away != seat.Away
                || cur.HideName != seat.HideName || cur.VoiceMuted != seat.VoiceMuted || cur.PlayerName != seat.PlayerName
                || cur.Role != seat.Faction.Roles.RoleOf(seat.MemberKey))
            {
                return false;
            }
        }

        return shown == _seats.Count;
    }

    /// <summary>
    /// The factions of the world's list as last published.
    /// </summary>
    IReadOnlyList<FactionEntry> _directory = [];

    /// <summary>
    /// The relations <see cref="_directory"/> was made from.
    /// </summary>
    FactionRelations? _directoryOf;

    /// <summary>
    /// Every faction of the world's list, clans founded since the start included: the same list while the relations are the same table with as many
    /// factions (a faction's record does not change after it is made).
    /// </summary>
    public IReadOnlyList<FactionEntry> Directory(PopulationData? population)
    {
        var relations = population?.Relations;
        if (relations is null || ReferenceEquals(relations, _directoryOf) && relations.Total == _directory.Count) return _directory;

        _directoryOf = relations;
        return _directory = [.. Enumerable.Range(0, relations.Total).Select(i => relations.FactionOf(i)).Select(static f => f is null
            ? new FactionEntry("", "", true) : new FactionEntry(f.Id, f.Name, f.NotReal))];
    }

    /// <summary>
    /// The treaties now (made with <see cref="Humans"/>, so call it after).
    /// </summary>
    public IReadOnlyList<TreatyView> Treaties => _treaties;

    /// <summary>
    /// The view of the human faction <paramref name="faction"/>.
    /// </summary>
    HumanFactionView HumanOf(PlayerRoster roster, PlayerFaction faction, FactionRelations? relations)
    {
        _counts.TryGetValue(faction.Index, out var entry);
        return new(faction.Index, relations?.FactionOf(faction.Index)?.Id ?? "", faction.FactionName, roster.IsOtherHuman(faction.Index))
        {
            HumanMembers = _members.GetValueOrDefault(faction),
            CappedHeads = entry.Heads,
            SquadCount = entry.Squads,
            Tag = faction.FactionTag,
        };
    }

    /// <summary>
    /// Whether <see cref="_humans"/> still says who the roster's factions are, compared inline without allocating <see cref="HumanFactionView"/>s.
    /// </summary>
    bool HumansMatch(PlayerRoster roster, FactionRelations? relations)
    {
        int listed = 0;
        foreach (var faction in roster.Factions)
        {
            if (faction.Dissolved) continue;
            if (listed >= _humans.Count) return false;

            var cur = _humans[listed++];
            _counts.TryGetValue(faction.Index, out var entry);
            string id = relations?.FactionOf(faction.Index)?.Id ?? "";
            if (cur.Index != faction.Index || cur.Id != id || cur.Name != faction.FactionName
                || cur.Clan != roster.IsOtherHuman(faction.Index)
                || cur.HumanMembers != _members.GetValueOrDefault(faction)
                || cur.CappedHeads != entry.Heads || cur.SquadCount != entry.Squads
                || cur.Tag != faction.FactionTag)
            {
                return false;
            }
        }

        return listed == _humans.Count;
    }

    /// <summary>
    /// Whether <see cref="_treaties"/> still says what the relations' treaties are, compared inline without allocating <see cref="TreatyView"/>s.
    /// </summary>
    bool TreatiesMatch(FactionRelations? relations)
    {
        if (relations is null) return _treaties.Count == 0;
        if (relations.Treaties.Count != _treaties.Count) return false;

        int i = 0;
        foreach (var (pair, treaty) in relations.Treaties)
        {
            var cur = _treaties[i++];
            if (cur.First != pair.Item1 || cur.Second != pair.Item2 || cur.Treaty != treaty) return false;
        }

        return true;
    }

    #endregion

    #region Standings

    /// <summary>
    /// One faction's row of standings and what it was made from.
    /// </summary>
    sealed class Row
    {
        /// <summary>
        /// The relation table the row was made from.
        /// </summary>
        FactionRelations? _relations;

        /// <summary>
        /// The source row's version. It can change even when the published values stay the same.
        /// </summary>
        long _version;

        /// <summary>
        /// The standings, by faction index.
        /// </summary>
        public FactionStanding[] Standings { get; private set; } = [];

        /// <summary>
        /// How often the standings changed.
        /// </summary>
        public long Revision { get; private set; }

        /// <summary>
        /// Whether the faction's relation to each faction of the table is hostile (<see cref="FactionRelations.IsHostile"/>).
        /// </summary>
        public bool[] Hostile { get; private set; } = [];

        /// <summary>
        /// Refreshes both views in the same pass. Each array stays shared with earlier snapshots until its own first difference.
        /// </summary>
        public void Refresh(int from, FactionRelations relations)
        {
            long version = relations.StandingVersion(from);
            int count = relations.Total;
            if (ReferenceEquals(_relations, relations) && _version == version && Standings.Length == count) return;

            var standings = Standings.Length == count ? Standings : new FactionStanding[count];
            var hostile = Hostile.Length == count ? Hostile : new bool[count];
            for (int to = 0; to < count; to++)
            {
                var standing = new FactionStanding(relations.Get(from, to), relations.IsAlly(from, to), relations.IsHostile(from, to));
                Update(ref standings, Standings, to, standing);
                Update(ref hostile, Hostile, to, standing.Hostile);
            }

            if (!ReferenceEquals(Standings, standings)) Revision++;

            Standings = standings;
            Hostile = hostile;
            _relations = relations;
            _version = version;
        }

        /// <summary>
        /// Copies the previously published array only if this is the first change in it.
        /// </summary>
        static void Update<T>(ref T[] values, T[] previous, int index, T value) where T : struct, IEquatable<T>
        {
            if (values[index].Equals(value)) return;

            if (ReferenceEquals(values, previous)) values = (T[])previous.Clone();

            values[index] = value;
        }
    }

    /// <summary>
    /// The rows made so far, by human faction index (thread-safe across distinct factions during parallel send capture).
    /// </summary>
    readonly ConcurrentDictionary<int, Row> _rows = [];

    /// <summary>
    /// The standings of <paramref name="faction"/> to every faction of the table now and how often they changed; the row last published while the
    /// relations did not change since, or changed without changing it.
    /// </summary>
    public (IReadOnlyList<FactionStanding> Standings, long Revision) StandingsOf(PlayerFaction faction, FactionRelations? relations)
    {
        if (relations is null || !relations.Knows(faction.Index)) return ([], 0);

        var row = RowOf(faction.Index, relations);

        return (row.Standings, row.Revision);
    }

    /// <summary>
    /// Whether <paramref name="faction"/>'s relation to each faction of the table is hostile, the row last made while the relations did not change
    /// since (a replication part asks every send; the row is as long as the table).
    /// </summary>
    public IReadOnlyList<bool> HostileRowOf(PlayerFaction faction, FactionRelations relations) => RowOf(faction.Index, relations).Hostile;

    /// <summary>
    /// The two views of <paramref name="from"/>'s standing towards each faction, shared by the world snapshot and replication.
    /// </summary>
    Row RowOf(int from, FactionRelations relations)
    {
        var row = _rows.GetOrAdd(from, static _ => new Row());

        row.Refresh(from, relations);

        return row;
    }

    #endregion

    #region Known factions

    /// <summary>
    /// Each human faction's published known factions, keyed by its index and checked against the met set and the roster's dissolution revision.
    /// </summary>
    readonly ConcurrentDictionary<int, (IReadOnlySet<int> Met, long Revision, IReadOnlySet<int> Known)> _known = [];

    /// <summary>
    /// The factions <paramref name="faction"/> has met (<see cref="PlayerFaction.KnownFactions"/>) but the dissolved clans
    /// (<see cref="Factions.ClanDissolution"/>), which leave the faction tab's list as a restart's new clan takes its old one's name.
    /// Until the first dissolution the met set needs no filtering.
    /// </summary>
    public IReadOnlySet<int> KnownOf(PlayerFaction faction)
    {
        var met = faction.KnownFactions;
        var players = world.Players;
        long revision = players.DissolvedRevision;
        if (_known.TryGetValue(faction.Index, out var made) && ReferenceEquals(made.Met, met) && made.Revision == revision)
            return made.Known;

        IReadOnlySet<int> known = revision == 0 ? met : new HashSet<int>(met.Where(f => players.Of(f) is not { Dissolved: true }));
        _known[faction.Index] = (met, revision, known);
        return known;
    }

    #endregion

    #region Squads and seat selections

    /// <summary>
    /// Last published led squad views per faction index so unchanged squads keep the same array reference across sends.
    /// </summary>
    readonly ConcurrentDictionary<int, SquadView[]> _ledSquads = [];

    /// <summary>
    /// Last published seat selection views per faction index so unchanged selections keep the same list reference across sends.
    /// </summary>
    readonly ConcurrentDictionary<int, IReadOnlyList<SeatSelection>> _seatSelections = [];

    /// <summary>
    /// Reuses <paramref name="faction"/>'s previous led squad array when <paramref name="fresh"/> holds identical squad entries, avoiding
    /// redundant faction overlay re-encoding on every send.
    /// </summary>
    public SquadView[] KeepLedSquads(int faction, SquadView[] fresh)
    {
        if (fresh.Length == 0)
        {
            _ledSquads[faction] = [];
            return [];
        }

        if (_ledSquads.TryGetValue(faction, out var kept) && SameSquads(kept, fresh)) return kept;

        _ledSquads[faction] = fresh;
        return fresh;
    }

    /// <summary>
    /// Reuses <paramref name="faction"/>'s previous seat selection list when <paramref name="fresh"/> holds identical entries.
    /// </summary>
    public IReadOnlyList<SeatSelection> KeepSeatSelections(int faction, IReadOnlyList<SeatSelection> fresh)
    {
        if (fresh.Count == 0)
        {
            _seatSelections[faction] = [];
            return [];
        }

        if (_seatSelections.TryGetValue(faction, out var kept) && SameSelections(kept, fresh)) return kept;

        _seatSelections[faction] = fresh;
        return fresh;
    }

    /// <summary>
    /// Whether two squad view arrays carry identical squad fields and member/controller arrays.
    /// </summary>
    static bool SameSquads(SquadView[] a, SquadView[] b)
    {
        if (a.Length != b.Length) return false;

        for (int i = 0; i < a.Length; i++)
        {
            var x = a[i];
            var y = b[i];
            if (x.Id != y.Id || x.Shape != y.Shape || x.LeaderAhead != y.LeaderAhead || x.Leader != y.Leader
                || x.OfflineControllers != y.OfflineControllers || x.OwnerSteppedBack != y.OwnerSteppedBack
                || x.OwnersOwn != y.OwnersOwn
                || !string.Equals(x.Name, y.Name, StringComparison.Ordinal)
                || !string.Equals(x.TemplateId, y.TemplateId, StringComparison.Ordinal)
                || !SameIds(x.Members, y.Members)
                || !SameInts(x.Controllers, y.Controllers)
                || !SameInts(x.JoinedWithSeats, y.JoinedWithSeats))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Whether two seat selection lists hold identical seats, names and selected ids.
    /// </summary>
    static bool SameSelections(IReadOnlyList<SeatSelection> a, IReadOnlyList<SeatSelection> b)
    {
        if (a.Count != b.Count) return false;

        for (int i = 0; i < a.Count; i++)
        {
            var x = a[i];
            var y = b[i];
            if (x.Seat != y.Seat || !string.Equals(x.PlayerName, y.PlayerName, StringComparison.Ordinal) || !SameIds(x.Selected, y.Selected))
                return false;
        }

        return true;
    }

    /// <summary>
    /// Whether two character id lists match element for element.
    /// </summary>
    static bool SameIds(IReadOnlyList<CharacterId> a, IReadOnlyList<CharacterId> b)
    {
        if (a.Count != b.Count) return false;

        for (int i = 0; i < a.Count; i++)
        {
            if (a[i] != b[i]) return false;
        }

        return true;
    }

    /// <summary>
    /// Whether two nullable integer lists match element for element.
    /// </summary>
    static bool SameInts(IReadOnlyList<int>? a, IReadOnlyList<int>? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null || a.Count != b.Count) return false;

        for (int i = 0; i < a.Count; i++)
        {
            if (a[i] != b[i]) return false;
        }

        return true;
    }

    #endregion
}
