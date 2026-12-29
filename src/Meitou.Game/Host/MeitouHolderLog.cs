using System.Globalization;
using Meitou.Simulation;
using Meitou.Simulation.Items;
using Meitou.Simulation.Player;

namespace Meitou.Game.Host;

/// <summary>
/// Logs dedicated-server Meitou weapon possession (<c>meitou</c> lines in <c>log.txt</c>): writes <c>gained</c> and <c>lost</c> lines when holdings
/// change (checked once a minute) and an hourly <c>held</c> snapshot so a rolling log window always names every player who held a Meitou during it.
/// </summary>
sealed class MeitouHolderLog
{
    #region Sampling

    /// <summary>
    /// Real milliseconds between inventory scans.
    /// </summary>
    const long SampleIntervalMs = 60_000;

    /// <summary>
    /// Real milliseconds between full <c>held</c> snapshot logs of all current holders.
    /// </summary>
    const long SnapshotIntervalMs = 3_600_000;

    /// <summary>
    /// A single observed Meitou weapon holding for one player identity.
    /// </summary>
    readonly record struct Holding(string PlayerId, string Source, string WeaponRecord, string Holder);

    /// <summary>
    /// Display labels paired with a <see cref="Holding"/> for log output.
    /// </summary>
    readonly record struct HoldingDetail(string PlayerName, string FactionName, string WeaponName);

    /// <summary>
    /// Last world observed; a load or import resets the diff baseline and forces a fresh snapshot.
    /// </summary>
    World? _world;

    /// <summary>
    /// Next scan deadline on the monotonic clock (0 triggers an immediate scan on the first frame).
    /// </summary>
    long _nextSample;

    /// <summary>
    /// Next full-snapshot deadline on the monotonic clock.
    /// </summary>
    long _nextSnapshot;

    /// <summary>
    /// Holdings observed on the previous scan.
    /// </summary>
    Dictionary<Holding, HoldingDetail> _previous = [];

    /// <summary>
    /// Reusable buffer for the current scan's holdings.
    /// </summary>
    Dictionary<Holding, HoldingDetail> _current = [];

    /// <summary>
    /// Reusable map of player identity to display name for the current scan.
    /// </summary>
    readonly Dictionary<string, string> _seatNames = new(StringComparer.Ordinal);

    /// <summary>
    /// Checks Meitou weapon holders when the scan interval has elapsed, logging changes and hourly snapshots.
    /// </summary>
    internal void Sample(World world)
    {
        long now = Environment.TickCount64;
        bool worldChanged = !ReferenceEquals(_world, world);
        if (!worldChanged && now < _nextSample) return;

        if (worldChanged)
        {
            _world = world;
            _previous.Clear();
            _nextSample = now + SampleIntervalMs;
            _nextSnapshot = now + SnapshotIntervalMs;
        }
        else
        {
            _nextSample += ((now - _nextSample) / SampleIntervalMs + 1) * SampleIntervalMs;
        }

        bool snapshot = worldChanged || now >= _nextSnapshot;
        if (!worldChanged && snapshot) _nextSnapshot += ((now - _nextSnapshot) / SnapshotIntervalMs + 1) * SnapshotIntervalMs;

        Collect(world);
        Emit(DateTimeOffset.UtcNow, snapshot);
        (_previous, _current) = (_current, _previous);
    }

    #endregion

    #region Collection

    /// <summary>
    /// Populates <see cref="_current"/> with all Meitou weapons currently carried by living player characters, held on cursors, or stored in
    /// player-owned containers.
    /// </summary>
    void Collect(World world)
    {
        _current.Clear();
        BuildSeatNames(world);
        CollectCharacters(world);
        CollectHeld(world);
        CollectStorage(world);
    }

    /// <summary>
    /// Indexes the last known display name of every non-retired remote seat by member identity.
    /// </summary>
    void BuildSeatNames(World world)
    {
        _seatNames.Clear();
        foreach (var seat in world.Players.Seats)
        {
            if (seat.Id == 0 || seat.Retired) continue;

            _seatNames[seat.MemberKey] = seat.Name;
        }
    }

    /// <summary>
    /// Scans living player characters (including departed offline ones) for Meitou weapons in their inventories and bags.
    /// </summary>
    void CollectCharacters(World world)
    {
        var table = world.Characters;
        var next = table.Next;
        foreach (int slot in table.Slots(ColdColumn.Player))
        {
            if (slot >= next.Length) break;
            if (table.Cold(slot) is not { IsPlayer: true, DiedTick: < 0 } cold || cold.Medical?.Dead == true) continue;
            if (!next[slot].Alive && !cold.Departed) continue;
            if (cold.Inventory is not { } inventory || world.Squads.IsIndependent(cold.SquadId)) continue;
            if (world.Players.Of(cold.Faction) is not { Exists: true, Dissolved: false } faction) continue;

            var members = world.Players.MembersOf(faction, hostPlays: false);
            if (members.Count == 0) continue;

            string factionName = FactionLabel(faction);
            foreach (var item in inventory.All())
            {
                if (!WeaponGrades.IsMeitou(item)) continue;

                RecordForSquad(faction, cold.SquadId, members, factionName, "carried", item, cold.Name);
            }
        }
    }

    /// <summary>
    /// Scans items currently held on remote players' mouse cursors for Meitou weapons (including inside held bags).
    /// </summary>
    void CollectHeld(World world)
    {
        foreach (var seat in world.Players.Seats)
        {
            if (seat.Id == 0 || seat.Retired || seat.Held is not { } held) continue;
            if (!seat.Faction.Exists || seat.Faction.Dissolved) continue;

            string factionName = FactionLabel(seat.Faction);
            RecordHeldItem(seat.MemberKey, seat.Name, factionName, held.Item);
        }
    }

    /// <summary>
    /// Records a cursor-held item or any Meitou weapons inside it when the held item is a bag.
    /// </summary>
    void RecordHeldItem(string playerId, string playerName, string factionName, ItemInstance item)
    {
        if (WeaponGrades.IsMeitou(item)) Add(playerId, playerName, factionName, "held", item, "cursor");
        if (item.Contents is not { } bag) return;

        foreach (var inner in bag.All())
        {
            if (WeaponGrades.IsMeitou(inner)) Add(playerId, playerName, factionName, "held", inner, "cursor");
        }
    }

    /// <summary>
    /// Scans player-owned machine and container inventories for stored Meitou weapons.
    /// </summary>
    void CollectStorage(World world)
    {
        foreach (var machine in world.Machines.Inventories)
        {
            if (machine.Storage is not { } storage) continue;

            int owner = world.Buildings.Find(machine.Site)?.Owner ?? world.Fixtures.OwnerOf(machine.Site);
            if (world.Players.Of(owner) is not { Exists: true, Dissolved: false } faction) continue;

            var members = world.Players.MembersOf(faction, hostPlays: false);
            if (members.Count == 0) continue;

            string factionName = FactionLabel(faction);
            string holder = string.IsNullOrEmpty(machine.Data.Name) ? machine.Site : machine.Data.Name;
            foreach (var item in storage.All())
            {
                if (!WeaponGrades.IsMeitou(item)) continue;

                foreach (string member in members) Add(member, PlayerNameOf(member), factionName, "storage", item, holder);
            }
        }
    }

    /// <summary>
    /// Credits a character's Meitou weapon to the faction members who control its squad, falling back to all faction members when none do.
    /// </summary>
    void RecordForSquad(PlayerFaction faction, int squadId, List<string> members, string factionName, string source, ItemInstance item,
        string holder)
    {
        bool anyController = false;
        foreach (string member in members)
        {
            if (!faction.Roles.MayControl(squadId, member)) continue;

            Add(member, PlayerNameOf(member), factionName, source, item, holder);
            anyController = true;
        }

        if (anyController) return;

        foreach (string member in members) Add(member, PlayerNameOf(member), factionName, source, item, holder);
    }

    /// <summary>
    /// Adds one holding entry to <see cref="_current"/>.
    /// </summary>
    void Add(string playerId, string playerName, string factionName, string source, ItemInstance item, string holder) =>
        _current[new Holding(playerId, source, item.Record, holder)] = new HoldingDetail(playerName, factionName, item.Name);

    /// <summary>
    /// The last known seat name for <paramref name="playerId"/>, or <c>unknown</c> when offline since startup.
    /// </summary>
    string PlayerNameOf(string playerId) => _seatNames.GetValueOrDefault(playerId, "unknown");

    /// <summary>
    /// Display name for <paramref name="faction"/>.
    /// </summary>
    static string FactionLabel(PlayerFaction faction) =>
        string.IsNullOrWhiteSpace(faction.FactionName) ? $"faction#{faction.Index}" : faction.FactionName;

    #endregion

    #region Output

    /// <summary>
    /// Writes <c>gained</c>, <c>lost</c> and (when <paramref name="snapshot"/> is set) <c>held</c> lines to the server log.
    /// </summary>
    void Emit(DateTimeOffset utcNow, bool snapshot)
    {
        string stamp = utcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        if (snapshot)
        {
            foreach (var (holding, detail) in _current) WriteLine(stamp, "held", holding, detail);
            foreach (var (holding, detail) in _previous)
            {
                if (!_current.ContainsKey(holding)) WriteLine(stamp, "lost", holding, detail);
            }

            return;
        }

        foreach (var (holding, detail) in _current)
        {
            if (!_previous.ContainsKey(holding)) WriteLine(stamp, "gained", holding, detail);
        }

        foreach (var (holding, detail) in _previous)
        {
            if (!_current.ContainsKey(holding)) WriteLine(stamp, "lost", holding, detail);
        }
    }

    /// <summary>
    /// Formats and writes one <c>meitou</c> log line.
    /// </summary>
    static void WriteLine(string stamp, string action, Holding holding, HoldingDetail detail) =>
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{stamp} meitou    {action} player=\"{Clean(detail.PlayerName)}\" ({holding.PlayerId}) "
            + $"faction=\"{Clean(detail.FactionName)}\" source={holding.Source} "
            + $"weapon=\"{Clean(detail.WeaponName)}\" ({holding.WeaponRecord}) holder=\"{Clean(holding.Holder)}\""));

    /// <summary>
    /// Strips line breaks and quotes so log lines stay single-line and easy to parse.
    /// </summary>
    static string Clean(string text) => text.Replace('\r', ' ').Replace('\n', ' ').Replace('"', '\'');

    #endregion
}
