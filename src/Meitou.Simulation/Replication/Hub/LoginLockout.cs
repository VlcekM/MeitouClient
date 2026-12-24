using System.Diagnostics;

namespace Meitou.Simulation.Replication.Hub;

/// <summary>
/// The one place that counts wrong passwords by address and locks an address out: <see cref="MaxFailures"/> of them refuse it for
/// <see cref="LockFor"/>. The admin login (<see cref="HubAdmins"/>) and the operator listeners each keep their own; never count wrong passwords
/// anywhere else. Not safe to share between threads: the owner calls it on one thread or under its own lock.
/// </summary>
sealed class LoginLockout
{
    /// <summary>
    /// How many wrong passwords from one address lock it out.
    /// </summary>
    const int MaxFailures = 5;

    /// <summary>
    /// How long a locked-out address is refused.
    /// </summary>
    static readonly TimeSpan LockFor = TimeSpan.FromMinutes(5);

    /// <summary>
    /// How many addresses with wrong passwords are kept before some are forgotten (<see cref="Prune"/>), and how many are left then.
    /// </summary>
    const int PruneAbove = 1024, PruneTo = 768;

    /// <summary>
    /// The wrong passwords so far by address, the clock until which the address is locked out (0: not locked) and the clock of the last one.
    /// </summary>
    readonly Dictionary<string, (int Failures, long LockedUntil, long Last)> _failures = [];

    /// <summary>
    /// Whether <paramref name="address"/> is locked out now; a lock that ran out is forgotten with its count.
    /// </summary>
    public bool IsLockedOut(string address)
    {
        if (!_failures.TryGetValue(address, out var entry) || entry.LockedUntil == 0) return false;
        if (Stopwatch.GetTimestamp() < entry.LockedUntil) return true;

        _failures.Remove(address);
        return false;
    }

    /// <summary>
    /// Counts a wrong password from <paramref name="address"/>, locking it out at the <see cref="MaxFailures"/>th.
    /// </summary>
    public void CountFailure(string address)
    {
        if (_failures.Count > PruneAbove) Prune();

        int failures = (_failures.TryGetValue(address, out var entry) ? entry.Failures : 0) + 1;
        long now = Stopwatch.GetTimestamp();
        long lockedUntil = failures >= MaxFailures ? now + (long)(LockFor.TotalSeconds * Stopwatch.Frequency) : 0;
        _failures[address] = (failures, lockedUntil, now);
    }

    /// <summary>
    /// Forgets the wrong passwords of <paramref name="address"/>, which gave the right one.
    /// </summary>
    public void Forget(string address) => _failures.Remove(address);

    /// <summary>
    /// Forgets addresses until <see cref="PruneTo"/> are left: first those whose lock ran out, then those with the fewest wrong passwords, of these
    /// the ones whose last lies furthest back. So an address that keeps guessing keeps its count, however many others are tried from. An address
    /// locked out now is never forgotten, whatever that leaves.
    /// </summary>
    void Prune()
    {
        long now = Stopwatch.GetTimestamp();
        var first = _failures.Where(e => e.Value.LockedUntil <= now)
            .OrderBy(e => e.Value.LockedUntil != 0 ? 0 : e.Value.Failures)
            .ThenBy(e => e.Value.Last);
        foreach (string address in first.Take(_failures.Count - PruneTo).Select(e => e.Key).ToList()) _failures.Remove(address);
    }
}
