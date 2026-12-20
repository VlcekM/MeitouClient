namespace Meitou.Simulation.Trading;

/// <summary>
/// Multiplayer access to a shop. A seat spends one rolling allowance across the squad's conversation and trade windows.
/// All changes run on the serial simulation thread. Real time keeps the allowance independent of game speed.
/// </summary>
internal sealed class TraderTime(ServerScaling server)
{
    /// <summary>
    /// Maximum occupied milliseconds in a rolling window.
    /// </summary>
    readonly long _allowance = server.TraderTimeSeconds * 1000L;

    /// <summary>
    /// Length of the rolling window in milliseconds.
    /// </summary>
    readonly long _window = server.TraderWindowSeconds * 1000L;

    /// <summary>
    /// Only active and recently visited shops have accounts.
    /// </summary>
    readonly Dictionary<(int Seat, int Squad), Account> _accounts = [];

    /// <summary>
    /// Accounts in visit completion order for reclaiming history without scanning the dictionary.
    /// </summary>
    readonly Queue<Account> _completed = new();

    /// <summary>
    /// Accounts currently holding a trader, scanned only when a deadline falls due.
    /// </summary>
    readonly List<Account> _active = [];

    /// <summary>
    /// Earliest possible expiry. Closing early can leave a harmless early wakeup.
    /// </summary>
    long _next = long.MaxValue;

    /// <summary>
    /// Whether a paused world needs an input pass even without commands.
    /// </summary>
    internal bool Due => _active.Count != 0 && Environment.TickCount64 >= _next;

    /// <summary>
    /// A player and shop's visits, counting overlapping windows once.
    /// </summary>
    internal sealed class Account(int seat, int squad)
    {
        /// <summary>
        /// Player seat and shop squad.
        /// </summary>
        internal (int Seat, int Squad) Key { get; } = (seat, squad);

        /// <summary>
        /// Occupied intervals still within reach of the rolling window.
        /// </summary>
        internal Queue<(long Start, long End)> Visits { get; } = new();

        /// <summary>
        /// Sum of the stored intervals, including any part of the oldest visit just outside the rolling window.
        /// </summary>
        internal long Occupied;

        /// <summary>
        /// Position in the active list while any window is open.
        /// </summary>
        internal int Index;

        /// <summary>
        /// Number of windows sharing the current visit.
        /// </summary>
        internal int Windows;

        /// <summary>
        /// First window's opening time.
        /// </summary>
        internal long Start;

        /// <summary>
        /// When the current visit would exhaust the allowance.
        /// </summary>
        internal long Deadline;

        /// <summary>
        /// Find the first instant the window fills. If an earlier visit starts falling out before then, its time
        /// expires at the same rate as the new visit accrues, pushing the deadline forward by that visit's length.
        /// </summary>
        internal long DeadlineFrom(long now, long allowance, long window)
        {
            long deadline = now + allowance - Occupied;

            foreach (var visit in Visits)
            {
                if (deadline < visit.Start + window) break;

                deadline += visit.End - visit.Start;
            }

            return deadline;
        }
    }

    /// <summary>
    /// Reserve time only after the trader accepts the customer.
    /// </summary>
    internal bool TryOpen(int seat, int squad, out Account? account)
    {
        long now = Environment.TickCount64;
        Reclaim(now);
        if (!_accounts.TryGetValue((seat, squad), out account))
        {
            account = new Account(seat, squad);
            _accounts.Add(account.Key, account);
        }

        if (account.Windows == 0)
        {
            account.Deadline = account.DeadlineFrom(now, _allowance, _window);
            if (account.Deadline <= now) return false;

            account.Start = now;
            account.Index = _active.Count;
            _active.Add(account);
            _next = Math.Min(_next, account.Deadline);
        }
        else if (account.Deadline <= now) return false;

        account.Windows++;
        return true;
    }

    /// <summary>
    /// Record the occupied interval when the last window closes, excluding any server delay after the deadline.
    /// </summary>
    internal void Close(Account account)
    {
        if (--account.Windows != 0) return;

        // Swap in the last entry so simultaneous expiries cost one pass even on a busy server.
        var last = _active[^1];
        _active[account.Index] = last;
        last.Index = account.Index;
        _active.RemoveAt(_active.Count - 1);

        long end = Math.Min(Environment.TickCount64, account.Deadline);
        if (end == account.Start)
        {
            if (account.Visits.Count == 0) _accounts.Remove(account.Key);
            return;
        }

        account.Occupied += end - account.Start;
        account.Visits.Enqueue((account.Start, end));
        _completed.Enqueue(account);
    }

    /// <summary>
    /// Drop expired visits on the next opening, including shops nobody returns to.
    /// </summary>
    void Reclaim(long now)
    {
        while (_completed.TryPeek(out var account) && account.Visits.Peek().End <= now - _window)
        {
            _completed.Dequeue();
            var visit = account.Visits.Dequeue();
            account.Occupied -= visit.End - visit.Start;
            if (account.Visits.Count == 0 && account.Windows == 0) _accounts.Remove(account.Key);
        }
    }

    /// <summary>
    /// Release expired windows before processing any player commands. Closing the last window removes its account from the active list.
    /// </summary>
    internal void Expire(World world)
    {
        if (!Due) return;

        long now = Environment.TickCount64;
        _next = long.MaxValue;
        for (int i = _active.Count - 1; i >= 0; i--)
        {
            var account = _active[i];
            if (account.Deadline > now)
            {
                _next = Math.Min(_next, account.Deadline);
                continue;
            }

            world.SystemOf<Dialogue.DialogueSystem>()?.ExpireTrader(world, account);
            world.SystemOf<TradeSystem>()?.ExpireTrader(world, account);
        }
    }
}
