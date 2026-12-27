using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// Identifies either a built-in chat channel or a specific server custom channel (<see cref="ChatChannel.Custom"/> with <see cref="CustomId"/>).
/// </summary>
internal readonly record struct ChatTopic(ChatChannel Channel, ushort CustomId = 0)
{
    public static readonly ChatTopic Global = new(ChatChannel.Global);
    public static readonly ChatTopic Trade = new(ChatChannel.Trade);
    public static readonly ChatTopic Local = new(ChatChannel.Local);
    public static readonly ChatTopic Faction = new(ChatChannel.Faction);
    public static readonly ChatTopic Coalition = new(ChatChannel.Coalition);
    public static readonly ChatTopic Whisper = new(ChatChannel.Whisper);

    public bool IsCustom => Channel == ChatChannel.Custom;

    public static ChatTopic Custom(ushort id) => new(ChatChannel.Custom, id);

    public static ChatTopic Of(ChatLine line) =>
        line.Channel == ChatChannel.Custom ? new(ChatChannel.Custom, line.CustomChannelId) : new(line.Channel);
}
