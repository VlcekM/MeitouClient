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
    /// How many addresses with wrong passwords are kept before the ones no longer locked out are forgotten.
    /// </summary>
    const int PruneAbove = 1024;

    /// <summary>
    /// The wrong passwords so far by address, and the clock until which the address is locked out (0: not locked).
    /// </summary>
    readonly Dictionary<string, (int Failures, long LockedUntil)> _failures = [];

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
        long lockedUntil = failures >= MaxFailures ? Stopwatch.GetTimestamp() + (long)(LockFor.TotalSeconds * Stopwatch.Frequency) : 0;
        _failures[address] = (failures, lockedUntil);
    }

    /// <summary>
    /// Forgets the wrong passwords of <paramref name="address"/>, which gave the right one.
    /// </summary>
    public void Forget(string address) => _failures.Remove(address);

    /// <summary>
    /// Forgets the addresses that are not locked out now.
    /// </summary>
    void Prune()
    {
        long now = Stopwatch.GetTimestamp();
        foreach (var (address, entry) in _failures.ToList())
        {
            if (entry.LockedUntil <= now) _failures.Remove(address);
        }
    }
}
