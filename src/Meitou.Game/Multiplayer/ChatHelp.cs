namespace Meitou.Game.Multiplayer;

/// <summary>
/// The chat's guide (docs/replication.md "Chat"): the tip told when this game's seat first joins a server, and the list <c>/help</c> tells.
/// </summary>
static class ChatHelp
{
    /// <summary>
    /// The tip told on joining: the mentions, <c>@location</c> and <c>/help</c>.
    /// </summary>
    public static string Tip => Loc.Tr("Chat: @name pings a player, @location shares where your camera is, /help lists every command.");

    /// <summary>
    /// What <c>/help</c> tells, a line each: every <c>@</c> word and command, an admin's own (<paramref name="admin"/>) last.
    /// </summary>
    public static IEnumerable<string> Lines(bool admin)
    {
        yield return Loc.Tr("Chat commands:");
        yield return Loc.Tr("@name pings that player (Tab completes the name).");
        yield return Loc.Tr("@location puts your camera's map position in the message.");
        yield return Loc.Tr("#text shouts your message.");
        yield return Loc.Tr("/g (/a), /t, /l, /f, /c switch to Global, Trade, Local, Faction, or Coalition chat (add text to send directly).");
        yield return Loc.Tr("/w player message whispers a player privately; /r message replies to the last whisper.");
        yield return Loc.Tr("/players opens the list of players.");
        yield return Loc.Tr("/motd shows the server's message of the day and Clans guide.");
        yield return Loc.Tr("/rules shows the server's rules.");
        yield return Loc.Tr("/unstuck frees your selected characters when they are stuck.");
        yield return Loc.Tr("/ignore name hides a player's messages, /unignore name shows them again, /ignored lists whom you ignore.");
        yield return Loc.Tr("/channels opens the channels list; /channels list prints channels in chat.");
        yield return Loc.Tr("/join name [password] joins (or creates) a channel; /leave name leaves or hides one.");
        yield return Loc.Tr("/create name [password] creates a custom channel; /delete name deletes one you manage.");
        yield return Loc.Tr("/invite name player and /kick name player manage channel members.");
        yield return Loc.Tr("/password name [password] sets or clears a channel password.");
        yield return Loc.Tr("/channel invite name on|off switches invite-only mode.");
        yield return Loc.Tr("/quicksave saves the players' quicksave, /quickload loads it, when the server allows it.");
        yield return Loc.Tr("/help shows this list.");
        if (admin)
        {
            yield return Loc.Tr("/channel default name on|off and /channel optout name on|off configure admin channels.");
            yield return Loc.Tr("/announce text or /say text announces to every player as the server.");
        }
    }
}
