using System.Security.Cryptography;
using System.Text;
using Meitou.Simulation.Replication.Hub;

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
    /// Guards <see cref="_lockout"/> across concurrent client tasks.
    /// </summary>
    readonly Lock _authLock = new();

    /// <summary>
    /// The wrong passwords so far, by client IP address.
    /// </summary>
    readonly LoginLockout _lockout = new();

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
            if (_lockout.IsLockedOut(address)) return AuthResult.LockedOut;

            if (CryptographicOperations.FixedTimeEquals(_passwordHash, hash))
            {
                _lockout.Forget(address);
                return AuthResult.Granted;
            }

            _lockout.CountFailure(address);
            return AuthResult.Wrong;
        }
    }

}
