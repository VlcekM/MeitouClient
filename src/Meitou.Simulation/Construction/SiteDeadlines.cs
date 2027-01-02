namespace Meitou.Simulation.Construction;

/// <summary>
/// Wake sites on edits or an expiry in the original time domain. Never change removal order when several deadlines fall in one pass.
/// </summary>
sealed class SiteDeadlines
{
    /// <summary>
    /// Each site has at most one outstanding entry. Registry order disambiguates simultaneous deadlines.
    /// </summary>
    sealed class ScheduleBy<T> where T : struct, IComparable<T>
    {
        /// <summary>
        /// Pending deadlines in time order.
        /// </summary>
        readonly SortedSet<(T Time, long Order, string Id)> _times = [];

        /// <summary>
        /// The entry to cancel on removal, transfer or a deadline change.
        /// </summary>
        readonly Dictionary<string, (T Time, long Order)> _pending = new(StringComparer.Ordinal);

        /// <summary>
        /// Forget a replaced world or a missed journal range.
        /// </summary>
        internal void Clear()
        {
            _times.Clear();
            _pending.Clear();
        }

        /// <summary>
        /// Insert a newly evaluated deadline after the old one was consumed or cancelled.
        /// </summary>
        internal void Add(string id, long order, T time)
        {
            _pending.Add(id, (time, order));
            _times.Add((time, order, id));
        }

        /// <summary>
        /// Drop an outstanding entry before reevaluating a changed site.
        /// </summary>
        internal void Cancel(string id)
        {
            if (_pending.Remove(id, out var old)) _times.Remove((old.Time, old.Order, id));
        }

        /// <summary>
        /// Merge due entries with the live checks at this maintenance boundary.
        /// </summary>
        internal void Wake(T now, HashSet<string> ready)
        {
            while (_times.Count > 0)
            {
                var next = _times.Min;
                if (next.Time.CompareTo(now) > 0) return;

                ready.Add(next.Id);
                Cancel(next.Id);
            }
        }
    }

    /// <summary>
    /// Owner mapping, game mode and dissolved clans can change without a site edit.
    /// </summary>
    (int Version, Player.PlayerMode Mode, long Dissolved) _owners;

    /// <summary>
    /// Independent structural cursor. Bulk edits require a fresh set of timers.
    /// </summary>
    readonly SiteChanges _changes = new();

    /// <summary>
    /// Unfinished plans expose mutable material arrays, and expired sites may still have occupants, children or rentals.
    /// </summary>
    readonly HashSet<string> _retry = new(StringComparer.Ordinal);

    /// <summary>
    /// Clan ruin grace periods continue while the server is down.
    /// </summary>
    readonly ScheduleBy<long> _real = new();

    /// <summary>
    /// Camp and furniture deadlines follow game hours across speed changes.
    /// </summary>
    readonly ScheduleBy<double> _game = new();

    /// <summary>
    /// Read changes after commands, including removal and reuse of the same id.
    /// </summary>
    internal IReadOnlyList<BuildSite> Take(World world, long now)
    {
        var players = world.Players;
        var owners = (players.Version, players.Mode, players.DissolvedRevision);
        _real.Wake(now, _retry);
        _game.Wake(world.GameHours, _retry);

        bool incremental = _changes.Read(world.Buildings, _retry);
        _retry.Clear();
        if (!incremental || _owners != owners)
        {
            _owners = owners;
            _real.Clear();
            _game.Clear();
            return world.Buildings.All;
        }

        foreach (var id in _changes.Ids)
        {
            _real.Cancel(id);
            _game.Cancel(id);
        }

        return _changes.Sites;
    }

    /// <summary>
    /// Return true for a removal attempt. A carried or hibernated site retains its saved deadline and wakes when released.
    /// </summary>
    internal bool Schedule(World world, BuildSite site, SiteLifetime.Deadlines deadline, long now)
    {
        if (site.Carried is not null || site.Hibernated) return false;

        bool due = deadline.UnixSeconds > 0 && deadline.UnixSeconds <= now || deadline.GameHours > 0 && deadline.GameHours <= world.GameHours;
        if (due || !site.Complete && site.LevelPlacement is null && !site.TownBuilt && site.WallParent is null)
        {
            _retry.Add(site.Id);
            return due;
        }

        if (deadline.UnixSeconds > 0) _real.Add(site.Id, world.Buildings.OrderOf(site), deadline.UnixSeconds);
        if (deadline.GameHours > 0) _game.Add(site.Id, world.Buildings.OrderOf(site), deadline.GameHours);

        return false;
    }
}
