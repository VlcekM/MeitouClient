namespace Meitou.Simulation.Player;

/// <summary>
/// The messages posted to one human faction since its host last took them (docs/simulation.md "Players"): what <see cref="World.Post(string)"/>
/// and its faction-addressed forms put in it. The host that shows a faction's messages takes them between ticks.
/// </summary>
internal sealed class FactionMessages
{
    /// <summary>
    /// The most messages kept for a host that has not taken them (a faction no host shows keeps only the newest).
    /// </summary>
    const int KeptUntaken = 1000;

    /// <summary>
    /// The messages not taken yet, oldest first.
    /// </summary>
    readonly List<string> _messages = [];

    /// <summary>
    /// Adds a message; serial phases only (a lock keeps a take from the host's thread whole).
    /// </summary>
    public void Post(string message)
    {
        lock (_messages)
        {
            _messages.Add(message);
            if (_messages.Count > KeptUntaken) _messages.RemoveRange(0, _messages.Count - KeptUntaken);
        }
    }

    /// <summary>
    /// Takes the messages posted since the last call.
    /// </summary>
    public IReadOnlyList<string> Take()
    {
        lock (_messages)
        {
            if (_messages.Count == 0) return [];

            string[] all = [.. _messages];
            _messages.Clear();
            return all;
        }
    }
}
