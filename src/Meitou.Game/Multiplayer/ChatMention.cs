using System.Numerics;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// A marked span in a chat line's text: a mention (<see cref="ChatPings.FindAll"/>), an <c>@</c> and a held seat's name, marked for every player; a
/// shared place (<see cref="ChatLocation.FindAll"/>), a position as <c>@location</c> fills it in, shown on the map and a link to it; or a linked
/// item (<see cref="ChatLine.Items"/>), shown in blue with its full tooltip on hover.
/// </summary>
/// <param name="Start">Where its <c>@</c> (a place: its <c>X</c>; an item: its <c>[</c>) is in the text.</param>
/// <param name="Length">Its length in <c>Text</c>.</param>
/// <param name="Own">It names this player in another's line: drawn in <see cref="ChatInk.Mention"/>, bold in the Meitou UI, and it pings.</param>
/// <param name="Place">The world position (x, z) a shared place stands for; null for a mention or item link.</param>
/// <param name="Item">The linked item payload; null for a mention or shared place.</param>
readonly record struct ChatMention(int Start, int Length, bool Own, Vector2? Place = null, ChatItemLink? Item = null);
