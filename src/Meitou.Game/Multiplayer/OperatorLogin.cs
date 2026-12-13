using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// Password verification and per-address throttling for one operator listener.
/// </summary>
sealed class OperatorLogin(string password)
{
    /// <summary>
    /// Fixed length digest for constant-time comparison.
    /// </summary>
    readonly byte[] _passwordHash = SHA256.HashData(Encoding.UTF8.GetBytes(password));


    /// <summary>
    /// Wrong passwords from one IP before it is locked out (matches <c>HubAdmins</c>).
    /// </summary>
    const int MaxFailures = 5;

    /// <summary>
    /// Lockout duration after <see cref="MaxFailures"/> wrong passwords (matches <c>HubAdmins</c>).
    /// </summary>
    static readonly TimeSpan LockFor = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Cap on tracked IP entries before expired entries are pruned.
    /// </summary>
    const int PruneAbove = 1024;

    /// <summary>
    /// Guards <see cref="_failures"/> across concurrent client tasks.
    /// </summary>
    readonly Lock _authLock = new();

    /// <summary>
    /// Failed authentication counts and lockout timestamps by client IP address.
    /// </summary>
    readonly Dictionary<string, (int Failures, long LockedUntil)> _failures = [];

    /// <summary>
    /// Outcome of a password check.
    /// </summary>
    internal enum AuthResult
    {
        /// <summary>
        /// Password matched.
        /// </summary>
        Granted,

        /// <summary>
        /// Password did not match.
        /// </summary>
        Wrong,

        /// <summary>
        /// Client IP is temporarily locked out after too many wrong attempts.
        /// </summary>
        LockedOut,
    }

    /// <summary>
    /// Checks <paramref name="password"/> for <paramref name="address"/>, updating the per-IP lockout state.
    /// </summary>
    internal AuthResult CheckPassword(string address, string password)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(password));
        lock (_authLock)
        {
            if (IsLockedOut(address)) return AuthResult.LockedOut;

            if (CryptographicOperations.FixedTimeEquals(_passwordHash, hash))
            {
                _failures.Remove(address);
                return AuthResult.Granted;
            }

            CountFailure(address);
            return AuthResult.Wrong;
        }
    }

    /// <summary>
    /// Whether <paramref name="address"/> is currently locked out; clears an expired lock.
    /// </summary>
    bool IsLockedOut(string address)
    {
        if (!_failures.TryGetValue(address, out var entry) || entry.LockedUntil == 0) return false;
        if (Stopwatch.GetTimestamp() < entry.LockedUntil) return true;

        _failures.Remove(address);
        return false;
    }

    /// <summary>
    /// Records one failed attempt for <paramref name="address"/> and locks it out on the <see cref="MaxFailures"/>th.
    /// </summary>
    void CountFailure(string address)
    {
        if (_failures.Count > PruneAbove) Prune();

        int failures = (_failures.TryGetValue(address, out var entry) ? entry.Failures : 0) + 1;
        long lockedUntil = failures >= MaxFailures ? Stopwatch.GetTimestamp() + (long)(LockFor.TotalSeconds * Stopwatch.Frequency) : 0;
        _failures[address] = (failures, lockedUntil);
    }

    /// <summary>
    /// Drops entries that are no longer locked out.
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
