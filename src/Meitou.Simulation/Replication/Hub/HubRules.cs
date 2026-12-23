using System.Security.Cryptography;
using System.Text;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Simulation.Replication.Hub;

/// <summary>
/// A server's join rules read from <c>multiplayer/rules.txt</c> (docs/replication.md "Server join rules"): one rule per non-empty line, lines
/// starting with <c>#</c> ignored as comments, re-read whenever the file changes so an operator can edit rules while the server runs. Each seated
/// player receives the current rules and whether their identity has already accepted the current rules hash (<see cref="ModerationFile"/>).
/// </summary>
sealed class HubRules(string? file, HubReplies replies, HubModeration moderation)
{
    /// <summary>
    /// A snapshot of the parsed rules and their content hash.
    /// </summary>
    /// <param name="Hash">Lower-case SHA-256 hex digest of <see cref="Rules"/> joined with line feeds.</param>
    /// <param name="Rules">The normalized rule lines, in file order.</param>
    readonly record struct RulesSnapshot(string Hash, string[] Rules);

    /// <summary>
    /// The parsed rules as last read; null when the file does not exist or has no rules.
    /// </summary>
    RulesSnapshot? _current;

    /// <summary>
    /// When the file was written as last read; null when it has not been read or did not exist.
    /// </summary>
    DateTime? _readAt;

    /// <summary>
    /// Whether the last read failed (avoids repeating the same error every join until the file changes).
    /// </summary>
    bool _unreadable;

    /// <summary>
    /// Whether <paramref name="client"/> must accept the server's current join rules before entering the world.
    /// </summary>
    public bool MustAccept(HubClient client) =>
        Current() is { } snapshot
        && (client.PlayerId is not { } playerId || !moderation.HasAcceptedRules(playerId, snapshot.Hash));

    /// <summary>
    /// Sends the server's current rules (if any) to <paramref name="client"/> after seating, marking whether their identity already accepted this
    /// revision.
    /// </summary>
    public void Remind(HubClient client)
    {
        if (Current() is not { } snapshot) return;

        bool accepted = client.PlayerId is { } playerId && moderation.HasAcceptedRules(playerId, snapshot.Hash);
        replies.ServerRules(client, new ServerRulesPayload(snapshot.Hash, snapshot.Rules, accepted));
    }

    /// <summary>
    /// Records that <paramref name="client"/> accepted the rules identified by <paramref name="hash"/> when it matches the server's current rules.
    /// Returns true when the hash matches the current rules (or when no rules are configured).
    /// </summary>
    public bool Accept(HubClient client, string hash)
    {
        if (Current() is not { } snapshot) return true;
        if (!string.Equals(snapshot.Hash, hash, StringComparison.Ordinal)) return false;

        moderation.AcceptRules(client, hash);
        return true;
    }

    /// <summary>
    /// The current rules snapshot, refreshed from disk when <paramref name="file"/> changed; null when no rules are configured.
    /// </summary>
    RulesSnapshot? Current()
    {
        if (file is null) return null;
        if (!File.Exists(file))
        {
            (_current, _readAt, _unreadable) = (null, null, false);
            return null;
        }

        try
        {
            var writtenAt = File.GetLastWriteTimeUtc(file);
            if (_readAt == writtenAt && !_unreadable) return _current;

            var parsed = Parse(File.ReadAllLines(file));
            (_current, _readAt, _unreadable) = (parsed, writtenAt, false);
            if (parsed is { } loaded)
                Console.WriteLine($"hub       loaded {loaded.Rules.Length} server rule(s) from {file}");
            return _current;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (!_unreadable) Console.Error.WriteLine($"hub       the rules file {file} cannot be read: {e.Message}");
            _unreadable = true;
            return _current;
        }
    }

    /// <summary>
    /// Parses raw lines into normalized rules and their SHA-256 hash; null when no rule lines remain.
    /// </summary>
    static RulesSnapshot? Parse(IEnumerable<string> lines)
    {
        var rules = new List<string>();
        foreach (string raw in lines)
        {
            string trimmed = raw.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#')) continue;

            string rule = HubModeration.OneLine(trimmed, HubProtocol.MaxRuleChars);
            if (rule.Length == 0) continue;

            rules.Add(rule);
            if (rules.Count >= HubProtocol.MaxRules) break;
        }

        if (rules.Count == 0) return null;

        string[] array = [.. rules];
        string hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', array))));
        return new RulesSnapshot(hash, array);
    }
}
