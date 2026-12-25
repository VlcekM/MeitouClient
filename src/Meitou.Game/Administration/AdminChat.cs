using Meitou.Game.Multiplayer;
using Meitou.Simulation.Replication.Hub;
using Meitou.Simulation.Replication.Protocol;
using Microsoft.AspNetCore.Http;

namespace Meitou.Game.Administration;

/// <summary>
/// The last 100 accepted lines, coloured at arrival with the same rules as the in-game chat.
/// </summary>
sealed class AdminChat(ReplicationHub hub)
{
    /// <summary>
    /// A coloured span in UTF-16 offsets, shared by .NET and browser strings.
    /// </summary>
    sealed record Mark(int Start, int Length, string Ink);

    /// <summary>
    /// Keep the original API fields alongside the displayed name and body. Never send the private sender tag.
    /// </summary>
    sealed record Message(Guid Id, DateTime Time, string Channel, string ChannelKind, string Sender, string Text, bool IsAdmin,
        string Name, string Body, bool IsShout, string? Tooltip, string TagInk, string TimeInk, string NameInk, string TextInk, Mark[] Marks);

    /// <summary>
    /// Oldest first, under its own lock.
    /// </summary>
    readonly Queue<Message> _lines = new();

    /// <summary>
    /// The most recent line, for polls that already have the whole transcript.
    /// </summary>
    Guid _latest;

    /// <summary>
    /// Capture the sender's roles and the names that could be mentioned on the hub thread.
    /// </summary>
    internal void Record(ChatLine line)
    {
        var time = DateTime.UtcNow;
        string[] names = line.Text.Contains('@')
            ? [.. hub.Players.Where(p => p.Connected).Select(p => p.Name)]
            : [];
        var entry = ChatLog.Delivered(line, names);
        string kind = line.Channel.ToString();
        string channel = entry.Topic is { IsCustom: true } && line.CustomChannelName.Length > 0
            ? line.CustomChannelName
            : kind;
        var message = new Message(Guid.NewGuid(), time, channel, kind, line.Sender, line.Text, line.IsAdmin,
            entry.Sender, entry.Text, entry.IsShout, ChatInk.NameTooltip(entry),
            PlayerInterface.Tag(ChatInk.Tag(entry.Topic)), PlayerInterface.Tag(ChatInk.Time),
            PlayerInterface.Tag(ChatInk.NameOf(entry)), PlayerInterface.Tag(ChatInk.Text),
            [.. entry.Mentions.Select(m => new Mark(m.Start, m.Length, PlayerInterface.Tag(ChatInk.Of(m))))]);

        lock (_lines)
        {
            if (_lines.Count == 100) _lines.Dequeue();

            _lines.Enqueue(message);
            _latest = message.Id;
        }
    }

    /// <summary>
    /// Return the snapshot newest first, skipping it when the browser already has the latest line.
    /// </summary>
    internal IResult Lines(Guid? latest)
    {
        lock (_lines)
        {
            if (latest == _latest) return Results.NoContent();

            return Results.Json(_lines.Reverse().ToArray());
        }
    }
}
