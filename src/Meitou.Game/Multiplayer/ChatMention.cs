namespace Meitou.Game.Multiplayer;

/// <summary>
/// A mention in a chat line's text (<see cref="ChatPings.FindAll"/>): an <c>@</c> and a held seat's name, marked for every player.
/// </summary>
/// <param name="Start">Where its <c>@</c> is in the text.</param>
/// <param name="Length">Its length with the <c>@</c>.</param>
/// <param name="Own">It names this player in another's line: drawn in <see cref="ChatInk.Mention"/>, bold in the Meitou UI, and it pings.</param>
readonly record struct ChatMention(int Start, int Length, bool Own);
