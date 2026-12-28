using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// The navmesh worker serves missing meshes player characters stand in or wait at the edge of first, then the other missing ones of a town they stand
/// in, then rebuilds of live meshes under them, then zones along their paths, then the rest by proximity. In request order a zone a fast walker was
/// about to enter waited behind zones asked for earlier (the camera's block, other walkers' routes), and the walker stood frozen at the border
/// meanwhile (#824, docs/game/pathfinding.md "Long routes").
/// </summary>
internal sealed class NavBuildQueue
{
    /// <summary>
    /// How far (units) along a player character's path the zones it enters are ranked by that distance; farther ones count as off its path.
    /// </summary>
    const float RouteReach = 20000;

    /// <summary>
    /// The speed (units a second) up to which <see cref="NavmeshWalkability.Lookahead"/> is time enough to build a zone; the zones ahead of a
    /// faster player character are asked for as much farther ahead as it is faster (engine choice: 40 seconds of its way, up to
    /// <see cref="RouteReach"/>).
    /// </summary>
    const float LookaheadPace = 100;

    /// <summary>
    /// How near (units) a zone on its path a walker past its navmesh part waits for it: that part's last stop keeps
    /// <see cref="NavmeshWalkability.HandoverMargin"/> from the zone, and the stops are <see cref="NavmeshWalkability.HandoverStep"/> apart.
    /// </summary>
    const float WaitReach = NavmeshWalkability.HandoverMargin + NavmeshWalkability.HandoverStep;

    /// <summary>
    /// The spacing (units) of the points along a path whose zone is looked up.
    /// </summary>
    const float RouteStep = 150;

    /// <summary>
    /// Added to the distance of a zone no path enters, so it is served after every zone one does.
    /// </summary>
    const float OffRoute = 1e7f;

    /// <summary>
    /// How often (s) the ranking is made again while no zone waits, so the first zone of the next batch is taken by a recent one (with a zone
    /// waiting, at every <see cref="Favour"/>, on a dedicated server <see cref="ServerRankSeconds"/>).
    /// </summary>
    const double IdleRankSeconds = 1;

    /// <summary>
    /// How often (s) a dedicated server ranks again while zones wait: it follows the paths of every player's characters, which walk no zone in that
    /// time.
    /// </summary>
    const double ServerRankSeconds = 0.1;

    /// <summary>
    /// Queued zones in request order. Also guards the active builds and the workers' wait condition.
    /// </summary>
    readonly List<ZoneCoordinate> _zones = [];

    /// <summary>
    /// Zones claimed by either worker until completion, including a cancelled build still writing its cache file.
    /// </summary>
    readonly Dictionary<ZoneCoordinate, NavBuildStep> _active = [];

    /// <summary>
    /// What the zones are ranked by, replaced whole by <see cref="Favour"/>.
    /// </summary>
    volatile Ranking _ranking = new([], [], [], [], [], [], Server: false);

    /// <summary>
    /// When the ranking was last made (a <see cref="System.Diagnostics.Stopwatch"/> timestamp; the caller's thread only).
    /// </summary>
    long _rankedAt;

    /// <summary>
    /// Set by <see cref="Close"/>: <see cref="Take"/> returns null.
    /// </summary>
    bool _closed;

    /// <summary>
    /// The zones the player's characters' paths enter with the distance along the path to the first point in each (<see cref="Reach"/>), where
    /// those characters stand (X, Z and zone), the zones they wait at the edge of (<see cref="WaitReach"/>), the zones of the towns they stand in
    /// that are not made yet (<see cref="PopulationSystem.WaitingTowns"/>), and the zones they reach soon (<see cref="Soon"/>).
    /// </summary>
    sealed record Ranking(
        Dictionary<ZoneCoordinate, float> Reach,
        List<Vector2> Places,
        HashSet<ZoneCoordinate> Occupied,
        HashSet<ZoneCoordinate> Awaited,
        HashSet<ZoneCoordinate> Towns,
        HashSet<ZoneCoordinate> Soon,
        bool Server)
    {
        /// <summary>
        /// A player stands in this zone or waits at its edge for a mesh.
        /// </summary>
        public bool OccupiedOrAwaited(ZoneCoordinate zone) => Occupied.Contains(zone) || Awaited.Contains(zone);
    }

    /// <summary>
    /// The zones the player's characters reach soon along the paths they follow: within <see cref="NavmeshWalkability.Lookahead"/> times the game
    /// speed, farther for one faster than <see cref="LookaheadPace"/>. The path search asks for the zones past a route's navmesh part only when a
    /// part is searched for, and a short part's search looks no farther than the part, so a fast walker reached zones not asked for or just begun.
    /// As of the last <see cref="Favour"/>.
    /// </summary>
    public IReadOnlyCollection<ZoneCoordinate> Soon => _ranking.Soon;

    /// <summary>
    /// A player on the server needs this mesh to move. A live mesh being rebuilt still serves its players.
    /// </summary>
    public bool MissingPlayerMesh(ZoneCoordinate zone, NavWorld live) =>
        _ranking is { Server: true } ranking && ranking.OccupiedOrAwaited(zone) && !live.Contains(zone);

    /// <summary>
    /// Zones the next player steps or a player's town need, including rebuilds under those players. Background throttling leaves these alone.
    /// </summary>
    internal bool PlayerDemand(ZoneCoordinate zone)
    {
        var ranking = _ranking;
        return ranking.OccupiedOrAwaited(zone) || ranking.Towns.Contains(zone) || ranking.Soon.Contains(zone);
    }

    /// <summary>
    /// Whether a missing player mesh is queued or already being loaded. Only requested zones can hold up background work.
    /// </summary>
    public bool PlayersWaiting(NavWorld live)
    {
        lock (_zones)
        {
            foreach (var zone in _active.Keys)
                if (MissingPlayerMesh(zone, live)) return true;

            foreach (var zone in _zones)
                if (MissingPlayerMesh(zone, live)) return true;

            return false;
        }
    }

    /// <summary>
    /// Whether both workers are busy or there is work for another worker.
    /// </summary>
    public bool HasOtherRequests
    {
        get
        {
            lock (_zones) return _active.Count > 1 || _zones.Count > 0;
        }
    }

    /// <summary>
    /// Queues a zone.
    /// </summary>
    public void Add(ZoneCoordinate zone)
    {
        lock (_zones)
        {
            // Unloading and requesting again can leave a stale entry. One turn will pick up the newest pending task.
            if (_zones.Contains(zone)) return;

            _zones.Add(zone);
            Monitor.PulseAll(_zones);
        }
    }

    /// <summary>
    /// Ranks the queued zones by the player's characters of <paramref name="world"/> as they stand now and the paths they follow; read between ticks,
    /// before the zones of the frame are asked for. While no zone waits, at most every <see cref="IdleRankSeconds"/>; on a dedicated server at most
    /// every <see cref="ServerRankSeconds"/>.
    /// </summary>
    /// <param name="world">The world whose player characters are looked at.</param>
    /// <param name="gameSpeed">The game speed (<see cref="NavmeshWalkability.GameSpeed"/>), for <see cref="Soon"/>.</param>
    public void Favour(World world, float gameSpeed)
    {
        bool server = world.Settings.Server is not null;
        double every = RankInterval(server);
        if (every > 0 && System.Diagnostics.Stopwatch.GetElapsedTime(_rankedAt).TotalSeconds < every) return;

        _rankedAt = System.Diagnostics.Stopwatch.GetTimestamp();

        var ranking = new Ranking([], [], [], [], [], [], server);
        var table = world.Characters;
        foreach (int i in table.Slots(ColdColumn.Player))
        {
            ref readonly var n = ref table.Previous[i];
            if (!n.Alive || table.Cold(i) is not { IsPlayer: true } cold) continue;

            ranking.Places.Add(new Vector2(n.Position.X, n.Position.Z));
            ranking.Occupied.Add(WorldLayout.ZoneOf(n.Position.X, n.Position.Z));

            if (((MoveFlags)n.Flags & MoveFlags.HasPath) == 0) continue;

            float soon = NavmeshWalkability.Lookahead * Math.Max(gameSpeed, 1) * Math.Max(n.MaxSpeed / LookaheadPace, 1);
            AddRoute(ranking, n.Position, cold.Path, n.PathCursor, soon, waits: n.PathCursor >= cold.PathExact);
        }

        AddTowns(ranking, world);

        lock (_zones)
        {
            _ranking = ranking;

            // A character may have entered a queued zone since the server's second worker last looked.
            if (_zones.Count > 0) Monitor.PulseAll(_zones);
        }
    }

    /// <summary>
    /// Minimum seconds between rankings. Idle queues only need a recent ranking for their next batch.
    /// </summary>
    double RankInterval(bool server)
    {
        lock (_zones)
        {
            if (_zones.Count == 0) return IdleRankSeconds;
        }

        return server ? ServerRankSeconds : 0;
    }

    /// <summary>
    /// Records in <paramref name="ranking"/> the zones of the towns not made yet that a player's character stands in: its people and containers
    /// come only when all its zones are ready, and behind the rebuilds they stayed away as long as players went on building.
    /// </summary>
    static void AddTowns(Ranking ranking, World world)
    {
        if (world.SystemOf<PopulationSystem>() is not { } population) return;

        foreach (var town in population.WaitingTowns)
        {
            if (!ranking.Occupied.Contains(town.Zone) && !town.Coverage.Any(ranking.Occupied.Contains)) continue;

            ranking.Towns.Add(town.Zone);
            ranking.Towns.UnionWith(town.Coverage);
        }
    }

    /// <summary>
    /// Claims the next zone until <see cref="Finish"/>, or returns null on shutdown. The server's second worker only takes missing
    /// meshes players stand in or wait for, and those of the towns they stand in, while the regular worker is busy.
    /// </summary>
    public ZoneCoordinate? Take(NavmeshWalkability walkability, bool occupiedOnly)
    {
        lock (_zones)
        {
            while (!_closed)
            {
                if (TryClaim(walkability.World, occupiedOnly) is { } zone) return zone;

                Monitor.Wait(_zones);
            }

            return null;
        }
    }

    /// <summary>
    /// Claims the highest ranked eligible zone under the queue lock. The regular worker taking a zone lets the other take one too.
    /// </summary>
    ZoneCoordinate? TryClaim(NavWorld live, bool occupiedOnly)
    {
        if (_zones.Count == 0 || (occupiedOnly && _active.Count == 0)) return null;

        int index = First(_ranking, live, occupiedOnly);
        if (index < 0) return null;

        var zone = _zones[index];
        _zones.RemoveAt(index);
        _active.Add(zone, NavBuildStep.Reading);
        if (!occupiedOnly && _zones.Count > 0) Monitor.PulseAll(_zones);

        return zone;
    }

    /// <summary>
    /// Claims a finished background rebuild just for installation. During its expensive gather and build, requests can still load the old file.
    /// Waits for any current reader or writer of this zone and stops on shutdown.
    /// </summary>
    public bool ClaimSave(ZoneCoordinate zone)
    {
        lock (_zones)
        {
            while (!_closed && _active.ContainsKey(zone)) Monitor.Wait(_zones);
            if (_closed) return false;

            _active.Add(zone, NavBuildStep.Saving);
            return true;
        }
    }

    /// <summary>
    /// Picks an occupied zone for a background replacement first, then any loaded zone, then one only on disk.
    /// </summary>
    public ZoneCoordinate NextRefresh(List<ZoneCoordinate> remaining, NavWorld live)
    {
        int index = remaining.FindIndex(_ranking.Occupied.Contains);
        if (index < 0) index = remaining.FindIndex(live.Contains);
        if (index < 0) index = 0;

        var zone = remaining[index];
        remaining.RemoveAt(index);

        return zone;
    }

    /// <summary>
    /// Records the current step for the stalled-zone log.
    /// </summary>
    public void Enter(ZoneCoordinate zone, NavBuildStep step)
    {
        lock (_zones) _active[zone] = step;
    }

    /// <summary>
    /// The step of either worker on this zone, or none when neither has it.
    /// </summary>
    public NavBuildStep StepOf(ZoneCoordinate zone)
    {
        lock (_zones) return _active.GetValueOrDefault(zone);
    }

    /// <summary>
    /// Releases the claim, waking any worker waiting to build the same zone again. Drops idle tile scratch when all work ends.
    /// </summary>
    public void Finish(ZoneCoordinate zone)
    {
        bool idle;
        lock (_zones)
        {
            _active.Remove(zone);
            idle = _zones.Count == 0 && _active.Count == 0;
            Monitor.PulseAll(_zones);
        }

        if (idle) NavTilePool.Clear();
    }

    /// <summary>
    /// Stops both workers at their next take.
    /// </summary>
    public void Close()
    {
        lock (_zones)
        {
            _closed = true;
            _zones.Clear();
            Monitor.PulseAll(_zones);
        }
    }

    /// <summary>
    /// Records in <paramref name="ranking"/> each zone the way from <paramref name="from"/> along <paramref name="path"/> (from
    /// <paramref name="cursor"/>) enters within <see cref="RouteReach"/>, with the distance to its first point there, the least of every path, and
    /// as reached soon the ones within <paramref name="soon"/>. When the walker <paramref name="waits"/> (it is past its navmesh part), the ones
    /// within <see cref="WaitReach"/> of it are awaited.
    /// </summary>
    static void AddRoute(Ranking ranking, Vector3 from, Vector3[] path, int cursor, float soon, bool waits)
    {
        var start = new Vector2(from.X, from.Z);
        var a = start;
        float along = 0;
        for (int i = Math.Max(cursor, 0); i < path.Length && along <= RouteReach; i++)
        {
            var b = new Vector2(path[i].X, path[i].Z);
            float length = Vector2.Distance(a, b);
            for (float d = 0; d < length && along + d <= RouteReach; d += RouteStep)
                Reached(ranking, Vector2.Lerp(a, b, d / length), along + d, soon, waits ? start : null);

            Reached(ranking, b, along + length, soon, waits ? start : null);
            along += length;
            a = b;
        }
    }

    /// <summary>
    /// Keeps <paramref name="along"/> as the zone of <paramref name="at"/>'s distance when it is the least yet, and the zone as reached soon when it
    /// is within <paramref name="soon"/>; as awaited when it is within <see cref="WaitReach"/> of <paramref name="waiter"/> (null: nobody waits).
    /// </summary>
    static void Reached(Ranking ranking, Vector2 at, float along, float soon, Vector2? waiter)
    {
        var zone = WorldLayout.ZoneOf(at.X, at.Y);
        if (!ranking.Reach.TryGetValue(zone, out float known) || along < known) ranking.Reach[zone] = along;
        if (along <= soon) ranking.Soon.Add(zone);
        if (waiter is { } p && DistanceTo(zone, p) <= WaitReach) ranking.Awaited.Add(zone);
    }

    /// <summary>
    /// The oldest missing mesh a player character stands in or waits at the edge of, then the oldest other one of a town they stand in, then the
    /// oldest rebuild of a live mesh under a player character, then the shortest distance along a path, then the nearest zone. Ties keep request
    /// order.
    /// </summary>
    int First(Ranking ranking, NavWorld live, bool occupiedOnly)
    {
        // A fighter drops its path to steer and cannot take another turn until its zone loads, and a walker at the edge of a missing zone stands
        // there until it loads: behind the rebuilds it waited as long as players went on building. A rebuild still has a usable mesh.
        int occupiedRebuild = -1, town = -1;
        for (int i = 0; i < _zones.Count; i++)
        {
            var zone = _zones[i];
            if (_active.ContainsKey(zone)) continue;

            if (live.Contains(zone))
            {
                if (occupiedRebuild < 0 && ranking.Occupied.Contains(zone)) occupiedRebuild = i;
                continue;
            }

            if (ranking.OccupiedOrAwaited(zone)) return i;
            if (town < 0 && ranking.Towns.Contains(zone)) town = i;
        }

        if (town >= 0 || occupiedOnly) return town;

        // Occupied rebuilds go next so newly built buildings do not wait behind distant route lookaheads (#3919).
        if (occupiedRebuild >= 0) return occupiedRebuild;

        return Nearest(ranking);
    }

    /// <summary>
    /// First along a path, then nearest to any player. Without players take the oldest available request.
    /// </summary>
    int Nearest(Ranking ranking)
    {
        int best = -1;
        float bestScore = float.MaxValue;
        for (int i = 0; i < _zones.Count; i++)
        {
            var zone = _zones[i];
            if (_active.ContainsKey(zone)) continue;
            if (ranking.Places.Count == 0) return i;

            float score = ranking.Reach.TryGetValue(zone, out float along) ? along : OffRoute + DistanceTo(zone, ranking.Places);
            if (best >= 0 && score >= bestScore) continue;

            best = i;
            bestScore = score;
        }

        return best;
    }

    /// <summary>
    /// The distance from the nearest of <paramref name="places"/> to the zone's square (0 inside it).
    /// </summary>
    static float DistanceTo(ZoneCoordinate zone, List<Vector2> places)
    {
        float best = float.MaxValue;
        foreach (var p in places) best = MathF.Min(best, DistanceTo(zone, p));

        return best;
    }

    /// <summary>
    /// The distance from <paramref name="place"/> to the zone's square (0 inside it).
    /// </summary>
    static float DistanceTo(ZoneCoordinate zone, Vector2 place)
    {
        var (x, z) = WorldLayout.ZoneOrigin(zone);
        var min = new Vector2((float)x, (float)z);
        return Vector2.Distance(place, Vector2.Clamp(place, min, min + new Vector2(WorldLayout.ZoneSize)));
    }
}
