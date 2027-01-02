using System.Globalization;
using System.Numerics;
using Meitou.Simulation.Saving;

namespace Meitou.Simulation.Replication.Protocol;

/// <summary>
/// What a client sends the hub: the first byte of each message (docs/replication.md "Transport and fan-out").
/// </summary>
public enum ClientMessage : byte
{
    /// <summary>
    /// The first message: protocol version, the commands' schema hash, the player's name, the client's mod manifest hash and its public key
    /// (<see cref="PlayerKey"/>). Sent once; the hub answers with a <see cref="ServerMessage.Challenge"/>.
    /// </summary>
    Hello = 1,

    /// <summary>
    /// A command: <see cref="CommandWire"/>'s bytes, then optional <see cref="MoveRoutes"/> for an order.
    /// </summary>
    Command = 2,

    /// <summary>
    /// Where the player looks: three floats (the seat's <see cref="Player.PlayerSeat.ViewPosition"/>).
    /// </summary>
    Interest = 3,

    /// <summary>
    /// Nothing but proof of life: a connection that sends no message for the hub's idle time is dropped.
    /// </summary>
    KeepAlive = 4,

    /// <summary>
    /// The client lost its baseline (a frame it could not apply): the hub sends every stream's keyframe next.
    /// </summary>
    Resync = 5,

    /// <summary>
    /// The client leaves; the connection closes.
    /// </summary>
    Bye = 6,

    /// <summary>
    /// What the seat's player looks at and wants, besides its view (<see cref="SeatInterestMessage"/>): the hub applies it to the seat.
    /// </summary>
    SeatInterest = 7,

    /// <summary>
    /// A question (<see cref="QueryKind"/>): a request id, the kind and the question's fields; the answer is a <see cref="ServerMessage.Reply"/>.
    /// </summary>
    Query = 8,

    /// <summary>
    /// A latency probe: a token the server returns at once with its tick (<see cref="ServerMessage.Pong"/>), which gives the client its round trip
    /// and tells it which snapshots can show a command it sent before (docs/replication.md "Responsiveness"); then the round trip the client has
    /// measured, in milliseconds plus one (0: none yet), which the host's list shows as the player's ping.
    /// </summary>
    Ping = 9,

    /// <summary>
    /// The answer to the <see cref="ServerMessage.Challenge"/>: the challenge signed with the client's key (<see cref="JoinProof"/>; a length, then
    /// its bytes). The hub verifies it before the player is anyone: its identity, kicks and the server password come after.
    /// </summary>
    Proof = 10,

    /// <summary>
    /// A chat message (docs/replication.md "Chat"): a <see cref="ChatChannel"/>, then the text (at most <see cref="HubProtocol.MaxChatChars"/>
    /// characters). The hub finds the sender, the speaker and the audience itself and answers a refusal with a <see cref="ServerMessage.ChatRefused"/>.
    /// </summary>
    Chat = 11,

    /// <summary>
    /// A proximity voice frame (docs/replication.md "Proximity voice chat"): a 16-bit sequence number and an Opus payload (at most
    /// <see cref="HubProtocol.MaxVoiceFrameBytes"/> bytes; 0 bytes marks end of speech). Sent unreliably where the transport allows.
    /// </summary>
    Voice = 12,

    /// <summary>
    /// The warned player confirmed a warning (<see cref="ServerMessage.Warning"/>, docs/replication.md "Moderation"): its number. The hub marks it
    /// seen in the moderation file when it is the connection's identity's.
    /// </summary>
    WarningSeen = 13,

    /// <summary>
    /// The joining player accepted the server's join rules (<see cref="ServerMessage.ServerRules"/>, docs/replication.md "Server join rules"): the
    /// accepted rules hash. The hub records it in the moderation file for the connection's identity.
    /// </summary>
    RulesAccepted = 14,

    /// <summary>
    /// A custom chat channel action (<see cref="ChatChannelActionKind"/>, docs/replication.md "Chat"): join, create, leave, delete, invite, kick, or
    /// change channel settings.
    /// </summary>
    ChatChannelAction = 15,

    /// <summary>
    /// The first message, in the hello's place, of somebody who only wants to know the server's mods (no fields): the hub answers with its
    /// <see cref="ServerMessage.ModManifest"/> and closes. It carries no version, so a launcher of any build reads the mods of a server of any build:
    /// this key, that one's and the manifest message's layout stay as they are (#3627).
    /// </summary>
    ModList = 16,

    /// <summary>
    /// The player's chat translation choices (docs/replication.md "Chat translation"): the client's language (a locale code such as <c>de_DE</c>,
    /// at most <see cref="HubProtocol.MaxLanguageChars"/>) and a <see cref="ChatTranslationChoice"/> byte. Sent on joining and when they change.
    /// </summary>
    ChatTranslation = 17,

    /// <summary>
    /// Read, submit or answer a private support ticket.
    /// </summary>
    Ticket = 18,

    /// <summary>
    /// The host's proof, sent after the <see cref="Proof"/>: the challenge hashed with the session's host token (<see cref="JoinProof.HostAnswer"/>; a
    /// length, then its bytes), never the token. The hub marks the connection as the host's when it is right and answers with a
    /// <see cref="ServerMessage.HostGrant"/>.
    /// </summary>
    HostAuth = 33,

    /// <summary>
    /// A request of the host's connection, some kinds also an admin's or a player's (<see cref="HostRequestKind"/>): its kind and a text. The hub
    /// answers with a <see cref="ServerMessage.HostResult"/>; a connection that may not make it is refused.
    /// </summary>
    HostRequest = 34,

    /// <summary>
    /// The admin login: the challenge hashed with the password a player typed (<see cref="JoinProof.AdminAnswer"/>; a length, then its bytes), never
    /// the password. The hub makes the connection an admin's when it is right and answers with a <see cref="ServerMessage.AdminGrant"/>; an admin's
    /// connection may send the debug commands (cheats).
    /// </summary>
    AdminAuth = 35,

    /// <summary>
    /// The admin logout (no fields): the hub takes the admin's flag from the connection (the host's keeps it) and answers with a
    /// <see cref="ServerMessage.AdminGrant"/> of <see cref="AdminAnswer.LoggedOut"/>.
    /// </summary>
    AdminLogout = 36,

    /// <summary>
    /// The server join password proof, sent before <see cref="Proof"/>: the challenge hashed with the join password
    /// (<see cref="JoinProof.PasswordAnswer"/>; a length, then its bytes), never the password itself.
    /// </summary>
    PasswordAuth = 37,

    /// <summary>
    /// Toggle the authenticated sender's blue name on new chat lines.
    /// </summary>
    ToggleAdminColour = 38,
}

/// <summary>
/// How a <see cref="ClientMessage.AdminAuth"/> or <see cref="ClientMessage.AdminLogout"/> ended (<see cref="ServerMessage.AdminGrant"/>). Keys are
/// append-only.
/// </summary>
public enum AdminAnswer : byte
{
    /// <summary>
    /// The password was right: the connection is an admin's.
    /// </summary>
    Granted = 0,

    /// <summary>
    /// The password was wrong.
    /// </summary>
    Wrong = 1,

    /// <summary>
    /// The server has no admin password: nobody logs in.
    /// </summary>
    NoPassword = 2,

    /// <summary>
    /// Too many wrong passwords came from the connection's address: its logins are refused for a while.
    /// </summary>
    LockedOut = 3,

    /// <summary>
    /// The connection logged out: it is no admin's any more.
    /// </summary>
    LoggedOut = 4,
}

/// <summary>
/// What the host's connection may ask of the server (<see cref="ClientMessage.HostRequest"/>); the moderation kinds (<see cref="Kick"/>,
/// <see cref="Ban"/>, <see cref="Unban"/>, <see cref="Mute"/>, <see cref="Unmute"/>, <see cref="Warn"/>, <see cref="GrantTitle"/>,
/// <see cref="RevokeTitle"/>, <see cref="GrantAdmin"/>, <see cref="RevokeAdmin"/>) an admin's connection may ask too
/// (docs/replication.md "Moderation"), as <see cref="WorldSettings"/>, and <see cref="FeedbackSave"/> any seated player's. Keys are append-only.
/// </summary>
public enum HostRequestKind : byte
{
    /// <summary>
    /// Saves the world: the text is the save's name, or empty for the quicksave.
    /// </summary>
    Save = 1,

    /// <summary>
    /// Loads a save: the text is the save's name, or empty for the quicksave. The clients stay and are seated again.
    /// </summary>
    Load = 2,

    /// <summary>
    /// Sets the players' mode: the text is <c>coop</c> or <c>clans</c>.
    /// </summary>
    SetMode = 3,

    /// <summary>
    /// Disconnects the player whose identity is the text (<see cref="HostPlayer.PlayerId"/>), and refuses that identity for 10 minutes.
    /// </summary>
    Kick = 4,

    /// <summary>
    /// Gives a human faction no present seat plays to a player (a lost key's faction, docs/replication.md "Identity"): the text is the player's identity, a
    /// line break and the faction's id (<see cref="SeatFactionCommand"/>).
    /// </summary>
    GiveFaction = 6,

    /// <summary>
    /// Bans an identity (and by default its IP address): the text is the identity, a line break, the minutes the ban lasts (0: for good), a line break,
    /// the reason, and an optional line break with <c>noip</c> (identity only) or <c>ip:&lt;address&gt;</c> (explicit IP). The ban is written to the
    /// server's moderation file before the banned connections are closed.
    /// </summary>
    Ban = 7,

    /// <summary>
    /// Lifts the ban of the identity that is the text.
    /// </summary>
    Unban = 8,

    /// <summary>
    /// Mutes the identity in text and proximity voice chat: the text is the identity (for good), or the identity, a line break and the minutes the
    /// mute lasts (0: for good).
    /// </summary>
    Mute = 9,

    /// <summary>
    /// Lifts the mute of the identity that is the text.
    /// </summary>
    Unmute = 10,

    /// <summary>
    /// Turns mutual war on or off (<see cref="MutualWarCommand"/>): the text is <c>on</c> or <c>off</c>.
    /// </summary>
    SetMutualWar = 11,

    /// <summary>
    /// Saves the world for the asking player's feedback report and uploads the save to it (docs/feedback.md): the text is the report's upload token.
    /// Any seated player may ask; the answer (<see cref="ServerMessage.HostResult"/>) comes once the save is uploaded or has failed, not when it is
    /// queued.
    /// </summary>
    FeedbackSave = 12,

    /// <summary>
    /// Imports a save into a new world: the text is the save's name (empty for the quicksave), optionally followed by a line break and the decimal
    /// <see cref="ImportOptions"/> flags (omitted: <see cref="ImportOptions.Default"/>; <see cref="HubProtocol.ImportRequestText"/>). The clients
    /// stay and are seated again.
    /// </summary>
    Import = 13,

    /// <summary>
    /// Warns an identity: the text is the identity, a line break and the reason (not empty). The warning is written to the server's moderation file
    /// and shown to the player at once when connected, else when they next join, until they confirm it (<see cref="ClientMessage.WarningSeen"/>).
    /// </summary>
    Warn = 14,

    /// <summary>
    /// Makes a connected member the owner of their current faction. The text is the login, a line break and the faction id.
    /// </summary>
    RecoverOwnership = 15,

    /// <summary>
    /// Changes the server's world settings while it runs (the host or an admin): the text is a JSON object of the changed settings only, keyed as in
    /// meitou.user.json, the mods' server-wide settings under <c>serverModSettings</c>. The server applies them to its world and sends every client
    /// the new settings (<see cref="ServerMessage.WorldSettings"/>).
    /// </summary>
    WorldSettings = 16,

    /// <summary>
    /// Add a permanent cosmetic award. The text is the title key and a player name or identity.
    /// </summary>
    GrantTitle = 17,

    /// <summary>
    /// Remove one award with the same arguments as GrantTitle.
    /// </summary>
    RevokeTitle = 18,

    /// <summary>
    /// Grants admin access to a player without entering the admin password: the text is the player's identity.
    /// </summary>
    GrantAdmin = 19,

    /// <summary>
    /// Removes admin access from a player: the text is the player's identity. Never removes the host's or the asker's own access.
    /// </summary>
    RevokeAdmin = 20,
}

/// <summary>
/// How a <see cref="ClientMessage.HostRequest"/> ended (<see cref="ServerMessage.HostResult"/>). Keys are append-only.
/// </summary>
public enum HostResult : byte
{
    /// <summary>
    /// Done (the host's save is written; a load is queued for the next loop frame).
    /// </summary>
    Ok = 0,

    /// <summary>
    /// The connection is not the host's.
    /// </summary>
    NotHost = 1,

    /// <summary>
    /// The save name or the text is not usable (empty where one is needed, a path, an unknown mode).
    /// </summary>
    BadText = 2,

    /// <summary>
    /// No save of that name.
    /// </summary>
    NoSuchSave = 3,

    /// <summary>
    /// The server is saving or loading already, or has no game to save.
    /// </summary>
    Busy = 4,

    /// <summary>
    /// No such player is connected (a kick), plays a seat (a faction given), or is banned or muted (an unban or unmute).
    /// </summary>
    NoSuchPlayer = 5,

    /// <summary>
    /// A moderation request from a connection that is neither an admin's nor the host's.
    /// </summary>
    NotAdmin = 7,

    /// <summary>
    /// The target is the host or the one asking: neither is kicked, banned or muted.
    /// </summary>
    Protected = 8,

    /// <summary>
    /// The server's moderation file could not be read or written: nothing was changed.
    /// </summary>
    NoModerationFile = 9,

    /// <summary>
    /// A feedback save could not be written or uploaded, or the host's save not written (the server's log says why).
    /// </summary>
    Failed = 10,

    /// <summary>
    /// The server does not send its save with feedback reports (<c>--no-feedback-saves</c>).
    /// </summary>
    Off = 11,

    /// <summary>
    /// The feedback save is over the reports service's size limit once zipped.
    /// </summary>
    TooLarge = 12,

    /// <summary>
    /// The world cannot change to the asked mode: clans never go back to co-op (<see cref="Player.PlayerModes.MayBecome"/>).
    /// </summary>
    ModeKept = 13,

    /// <summary>
    /// The request will be carried out shortly and answered again when it has (a player's quicksave, once its write has ended).
    /// </summary>
    Soon = 14,
}

/// <summary>
/// What a client may ask the server that no snapshot member carries (docs/replication.md "Replica session"). Keys are append-only.
/// </summary>
public enum QueryKind : byte
{
    /// <summary>
    /// The Faction tab's contracts and upcoming events for the seat's faction (no fields; the answer is two lists of <see cref="FactionInfoLine"/>).
    /// </summary>
    FactionInfo = 1,

    /// <summary>
    /// The server's list of the players (no fields; see <see cref="HostAnswers.WritePlayers"/>); answered to the host's and the admins' connections.
    /// </summary>
    HostPlayers = 32,

    /// <summary>
    /// The host's list of the saves the server can load (no fields; see <see cref="HostAnswers.WriteSaves"/>); answered to the host's connection only.
    /// </summary>
    HostSaves = 33,

    /// <summary>
    /// The server's bans in force (no fields; see <see cref="HostAnswers.WriteBans"/>); answered to the host's and the admins' connections.
    /// </summary>
    HostBans = 34,

    /// <summary>
    /// Where the other clans' characters stand, for the host's and the admins' world map (no fields; see <see cref="HostAnswers.WriteMap"/>);
    /// answered to the host's and the admins' connections. A server that does not know it leaves it unanswered.
    /// </summary>
    HostMap = 35,

    /// <summary>
    /// The server's warnings, the newest first (no fields; see <see cref="HostAnswers.WriteWarnings"/>); answered to the host's and the admins'
    /// connections.
    /// </summary>
    HostWarnings = 36,
}

/// <summary>
/// What the hub sends a client: the first byte of each message.
/// </summary>
public enum ServerMessage : byte
{
    /// <summary>
    /// The hello was accepted and the client has its seat (<see cref="Welcome"/>).
    /// </summary>
    Welcome = 1,

    /// <summary>
    /// A frame (<see cref="ReplicationFrame"/>'s bytes follow).
    /// </summary>
    Frame = 2,

    /// <summary>
    /// The hello was refused (a string, the reason); the connection closes after it.
    /// </summary>
    Reject = 3,

    /// <summary>
    /// The answer to a <see cref="ClientMessage.Query"/>: its request id, its kind and the answer's fields.
    /// </summary>
    Reply = 4,

    /// <summary>
    /// The answer to a <see cref="ClientMessage.Ping"/>: its token and the server's tick when it was read, after the commands sent before it.
    /// </summary>
    Pong = 5,

    /// <summary>
    /// The answer to a hello the hub takes: a random challenge (<see cref="JoinProof.NonceBytes"/> bytes) the client signs in its
    /// <see cref="ClientMessage.Proof"/> and hashes with a host token or an admin password; good for this connection only.
    /// </summary>
    Challenge = 6,

    /// <summary>
    /// A chat line the hub delivers to this connection (<see cref="ChatLine"/>, <see cref="HubProtocol.WriteChatLine"/>).
    /// </summary>
    Chat = 7,

    /// <summary>
    /// A chat message of this connection the hub refused: a <see cref="ChatRefusal"/>.
    /// </summary>
    ChatRefused = 8,

    /// <summary>
    /// The server's greeting (<c>--motd</c>), sent after the welcome on every join: a string of at most <see cref="HubProtocol.MaxMotdChars"/>, its
    /// lines kept. The client shows it in a message box.
    /// </summary>
    Motd = 9,

    /// <summary>
    /// A proximity voice frame relayed from a nearby player (<see cref="VoicePacket"/>, <see cref="HubProtocol.WriteServerVoice"/>).
    /// </summary>
    Voice = 10,

    /// <summary>
    /// A warning of a moderator to this player (<see cref="HubProtocol.WriteWarning"/>): sent when given to a connected player, and on every join for
    /// each one not confirmed yet. The client shows it until the player confirms it (<see cref="ClientMessage.WarningSeen"/>).
    /// </summary>
    Warning = 11,

    /// <summary>
    /// The server's join rules (<see cref="HubProtocol.WriteServerRules"/>, docs/replication.md "Server join rules"): sent after the welcome when
    /// <c>multiplayer/rules.txt</c> has rules, along with whether this player's identity has already accepted the current rules hash.
    /// </summary>
    ServerRules = 12,

    /// <summary>
    /// The visible custom chat channels and chat settings for this client (<see cref="ChatChannelRoster"/>, docs/replication.md "Chat").
    /// </summary>
    ChatChannels = 13,

    /// <summary>
    /// The outcome of a custom chat channel action or an invitation/kick notice (<see cref="ChatChannelNotice"/>, docs/replication.md "Chat").
    /// </summary>
    ChatChannelNotice = 14,

    /// <summary>
    /// The settings the server's world plays by: a JSON object keyed as in meitou.user.json (docs/replication.md "World settings"). Sent after the
    /// welcome and again whenever the host changes one.
    /// </summary>
    WorldSettings = 15,

    /// <summary>
    /// The hello was refused because the client's mods are not the server's: the server's <c>ModParityManifest</c> (a length, then its bytes); a
    /// <see cref="Reject"/> with the reason follows and the connection closes. Clients that do not know this kind read the reject alone.
    /// </summary>
    ModManifest = 16,

    /// <summary>
    /// The client's place in the server's login queue (<see cref="QueueStatus"/>): 1-based position, total queued and <see cref="QueueReason"/>.
    /// Sent while the connection waits to be seated so the client shows progress and does not time out.
    /// </summary>
    QueueStatus = 17,

    /// <summary>
    /// A machine translation of a chat line this connection was sent (docs/replication.md "Chat translation"): the line's
    /// <see cref="ChatLine.Id"/>, the translated text and the <see cref="Meitou.Translation.TranslatorKind"/> that made it.
    /// </summary>
    ChatTranslated = 18,

    /// <summary>
    /// One private support ticket and the recipient's navigation state.
    /// </summary>
    Ticket = 19,

    /// <summary>
    /// The answer to a <see cref="ClientMessage.HostAuth"/>: a byte, 1 when the connection is the host's.
    /// </summary>
    HostGrant = 33,

    /// <summary>
    /// The answer to a <see cref="ClientMessage.HostRequest"/>: the request's kind and a <see cref="HostResult"/>.
    /// </summary>
    HostResult = 34,

    /// <summary>
    /// The answer to a <see cref="ClientMessage.AdminAuth"/> or <see cref="ClientMessage.AdminLogout"/>: an <see cref="AdminAnswer"/>.
    /// </summary>
    AdminGrant = 35,

    /// <summary>
    /// Current admin name colour, one byte, nonzero for blue.
    /// </summary>
    AdminColour = 36,
}

/// <summary>
/// Who a chat message reaches (docs/replication.md "Chat"). Keys are append-only.
/// </summary>
public enum ChatChannel : byte
{
    /// <summary>
    /// Every seated player.
    /// </summary>
    Global = 0,

    /// <summary>
    /// The players with a character of their faction near the sender's speaker (the sender's selected character).
    /// </summary>
    Local = 1,

    /// <summary>
    /// The seated players of the sender's faction.
    /// </summary>
    Faction = 2,

    /// <summary>
    /// The seated players of every faction in the sender's temporary coalition.
    /// </summary>
    Coalition = 3,

    /// <summary>
    /// A persistent administrator-created or player-created custom channel (<see cref="ChatLine.CustomChannelId"/>).
    /// </summary>
    Custom = 4,

    /// <summary>
    /// A private message delivered only to the sender and the named recipient (<see cref="ChatLine.Recipient"/>).
    /// </summary>
    Whisper = 6,
}

/// <summary>
/// Why the hub refused a chat message (<see cref="ServerMessage.ChatRefused"/>). Keys are append-only.
/// </summary>
public enum ChatRefusal : byte
{
    /// <summary>
    /// The sender is muted on the server (docs/replication.md "Moderation").
    /// </summary>
    Muted = 1,

    /// <summary>
    /// A Local message whose sender has no selected living character of their faction to speak.
    /// </summary>
    NoSpeaker = 2,

    /// <summary>
    /// The sender sent more messages than the hub's rate allows.
    /// </summary>
    TooFast = 3,

    /// <summary>
    /// The text is empty, too long, or the channel unknown.
    /// </summary>
    BadText = 4,

    /// <summary>
    /// The sender is not in a coalition and cannot speak in Coalition chat.
    /// </summary>
    NoCoalition = 5,

    /// <summary>
    /// The sender has opted out of or is not a member of the channel.
    /// </summary>
    NotInChannel = 6,

    /// <summary>
    /// The whisper recipient is not seated on the server (or the name is ambiguous).
    /// </summary>
    PlayerNotFound = 7,

    /// <summary>
    /// The sender tried to whisper themselves.
    /// </summary>
    CannotWhisperSelf = 8,
}

/// <summary>
/// An action requested on a chat channel (<see cref="ClientMessage.ChatChannelAction"/>). Keys are append-only.
/// </summary>
public enum ChatChannelActionKind : byte
{
    Join = 0,
    Create = 1,
    Leave = 2,
    Delete = 3,
    Invite = 4,
    Kick = 5,
    SetPassword = 6,
    SetInviteOnly = 7,
    SetDefaultJoined = 8,
    SetAllowOptOut = 9,
}

/// <summary>
/// Flags describing a custom chat channel (<see cref="ChatChannelView.Flags"/>) or creation options.
/// </summary>
[Flags]
public enum ChatChannelFlags : byte
{
    None = 0,
    AdminChannel = 1,
    DefaultJoined = 2,
    AllowOptOut = 4,
    InviteOnly = 8,
    HasPassword = 16,
    Joined = 32,
    Invited = 64,
    CanManage = 128,
}

/// <summary>
/// Flags describing server-wide chat channel settings for this client (<see cref="ChatChannelRoster.ServerFlags"/>).
/// </summary>
[Flags]
public enum ChatServerFlags : byte
{
    None = 0,
    AllowPlayerChannels = 1,
    AllowGlobalOptOut = 2,
    GlobalJoined = 4,

    /// <summary>
    /// The server machine-translates chat (docs/replication.md "Chat translation").
    /// </summary>
    Translation = 8,

    /// <summary>
    /// The server's chat translations are Google's (its terms ask that they say so).
    /// </summary>
    TranslationByGoogle = 16,
}

/// <summary>
/// A player's chat translation choices (<see cref="ClientMessage.ChatTranslation"/>).
/// </summary>
[Flags]
public enum ChatTranslationChoice : byte
{
    /// <summary>
    /// Neither: their lines are never sent to the service, and they are sent no translations.
    /// </summary>
    None = 0,

    /// <summary>
    /// Their own lines may be translated for others.
    /// </summary>
    TranslateMine = 1,

    /// <summary>
    /// They are sent translations of others' lines into their language.
    /// </summary>
    ShowTranslations = 2,

    /// <summary>
    /// Both, what a player has until they choose.
    /// </summary>
    Both = TranslateMine | ShowTranslations,
}

/// <summary>
/// One custom chat channel visible to a client (<see cref="ServerMessage.ChatChannels"/>).
/// </summary>
public sealed record ChatChannelView(ushort Id, string Name, ChatChannelFlags Flags, string OwnerName, int MemberCount);

/// <summary>
/// A client's view of custom chat channels and Global opt-out state (<see cref="ServerMessage.ChatChannels"/>).
/// </summary>
public sealed record ChatChannelRoster(ChatServerFlags ServerFlags, IReadOnlyList<ChatChannelView> Channels);

/// <summary>
/// Outcomes and events sent via <see cref="ServerMessage.ChatChannelNotice"/>. Keys are append-only.
/// </summary>
public enum ChatChannelNoticeKind : byte
{
    Joined = 0,
    Created = 1,
    Left = 2,
    Deleted = 3,
    Invited = 4,
    InviteSent = 5,
    Kicked = 6,
    KickSent = 7,
    Updated = 8,
    NotFound = 9,
    Exists = 10,
    BadName = 11,
    WrongPassword = 12,
    InviteRequired = 13,
    BannedFromChannel = 14,
    OptOutForbidden = 15,
    NotAllowed = 16,
    PlayerChannelsOff = 17,
    TooManyChannels = 18,
    PlayerNotFound = 19,
    Protected = 20,
    NotMember = 21,
    GlobalOptOutOff = 22,
    Muted = 23,
    TooFast = 24,
    StorageError = 25,
    AlreadyMember = 26,
    PasswordTooLong = 27,
}

/// <summary>
/// A notice about a chat channel action, invitation, or kick (<see cref="ServerMessage.ChatChannelNotice"/>).
/// </summary>
public sealed record ChatChannelNotice(ChatChannelNoticeKind Kind, string Channel, string Detail = "");

/// <summary>
/// A chat line as the hub delivers it.
/// </summary>
/// <param name="Channel">Where it was said.</param>
/// <param name="Sender">The sender's name (shown only; not who they are).</param>
/// <param name="SenderTag">A tag the hub gives the sender's identity for this run of the server (never the identity), for personal ignores.</param>
/// <param name="Text">The message, one line of plain text.</param>
public sealed record ChatLine(ChatChannel Channel, string Sender, string SenderTag, string Text)
{
    /// <summary>
    /// The character the line is spoken by (<c>HubChat.Speaker</c>: the sender's first living selected character), over whom the recipients show it in a
    /// speech bubble; on Local also the one the hub measures the range from. None when the sender has none selected (a Local line is then refused) and on
    /// the server's own lines.
    /// </summary>
    public CharacterId Speaker { get; init; } = CharacterId.None;

    /// <summary>
    /// Whether the sender's connection is an admin's (the host's is) when the hub delivered the line; the chat shows the name in blue.
    /// </summary>
    public bool IsAdmin { get; init; }

    /// <summary>
    /// Suppress only the blue name, preserving admin mentions and permissions.
    /// </summary>
    public bool PlainAdminName { get; init; }

    /// <summary>
    /// Server-selected badge in the low three bits and palette index above.
    /// </summary>
    public byte BadgeStyle { get; init; }

    /// <summary>
    /// Admin-granted custom title name when <see cref="BadgeStyle"/> identifies <see cref="Progression.ChatBadge.Custom"/>.
    /// </summary>
    public string CustomTitle { get; init; } = "";

    /// <summary>
    /// Optional <c>#RRGGBB</c> hex color for <see cref="CustomTitle"/>, or empty for the unmodified name color.
    /// </summary>
    public string CustomColor { get; init; } = "";

    /// <summary>
    /// Whether the sender had a Meitou-grade weapon in any of their characters' inventories when the hub delivered the line (when the server's
    /// Meitou chat highlight is on); the chat shows the name in yellow with a tooltip explaining why.
    /// </summary>
    public bool HasMeitou { get; init; }

    /// <summary>
    /// Whether this operator announcement also goes to the client's on-screen message panel.
    /// </summary>
    public bool IsAnnouncement { get; init; }

    /// <summary>
    /// The server-assigned id of a <see cref="ChatChannel.Custom"/> line's channel (0 for built-in channels).
    /// </summary>
    public ushort CustomChannelId { get; init; }

    /// <summary>
    /// The display name of a <see cref="ChatChannel.Custom"/> line's channel (empty for built-in channels).
    /// </summary>
    public string CustomChannelName { get; init; } = "";

    /// <summary>
    /// The recipient's seat name on a <see cref="ChatChannel.Whisper"/> line (empty for other channels).
    /// </summary>
    public string Recipient { get; init; } = "";

    /// <summary>
    /// Item links embedded in <see cref="Text"/>, sorted by <see cref="ChatItemLink.Start"/> and non-overlapping.
    /// </summary>
    public IReadOnlyList<ChatItemLink> Items { get; init; } = [];

    /// <summary>
    /// The server's number of the line, which a later <see cref="ServerMessage.ChatTranslated"/> names; 0 for a line no translation can follow.
    /// </summary>
    public uint Id { get; init; }

    /// <summary>
    /// Whether the sender allows their line to be machine translated (their Translate my chat messages): a reader's own translation service
    /// (docs/replication.md "Chat translation") translates only such lines. False for the server's own lines.
    /// </summary>
    public bool MayTranslate { get; init; }
}

/// <summary>
/// A proximity voice frame relayed by the hub to nearby recipients.
/// </summary>
/// <param name="Seat">The speaking player's seat number.</param>
/// <param name="SenderTag">The per-run HMAC tag of the sender's identity (matches <see cref="ChatLine.SenderTag"/> for personal ignores).</param>
/// <param name="Speaker">The speaking character's id, for 3D position tracking and overhead speaking indicator.</param>
/// <param name="Position">The speaker's world position as of the server's last publish.</param>
/// <param name="Sequence">Monotonic per-sender frame sequence number for jitter-buffer ordering and loss detection.</param>
/// <param name="Payload">Encoded Opus frame bytes (empty marks end of speech).</param>
public sealed record VoicePacket(int Seat, string SenderTag, CharacterId Speaker, Vector3 Position, ushort Sequence, byte[] Payload);

/// <summary>
/// What the hub tells a joined client.
/// </summary>
/// <param name="Seat">The seat the connection plays (1 or more).</param>
/// <param name="Epoch">The epoch of the world the hub last sent from (0 before its first send).</param>
/// <param name="Tick">The world's tick.</param>
/// <param name="SendRate">How many frames it sends a real second, at every game speed (<see cref="ServerScaling.SendRate"/>).</param>
public readonly record struct Welcome(int Seat, int Epoch, long Tick, int SendRate);

/// <summary>
/// Why a joining connection is waiting in the server's login queue (<see cref="ServerMessage.QueueStatus"/>). Keys are append-only.
/// </summary>
public enum QueueReason : byte
{
    /// <summary>
    /// Waiting for the server's join admission rate to admit the next player.
    /// </summary>
    Pacing = 0,

    /// <summary>
    /// Waiting because the server is currently under heavy tick load and admitting more slowly.
    /// </summary>
    Busy = 1,

    /// <summary>
    /// Waiting for a player slot to open up (<see cref="Hub.HubSettings.MaxPlayers"/> reached).
    /// </summary>
    Full = 2,
}

/// <summary>
/// A client's place in the server's login queue (<see cref="ServerMessage.QueueStatus"/>).
/// </summary>
/// <param name="Position">The client's 1-based place in the queue.</param>
/// <param name="Total">Total clients currently waiting in the queue.</param>
/// <param name="Reason">Why the client is waiting.</param>
public sealed record QueueStatus(int Position, int Total, QueueReason Reason);

/// <summary>
/// The server's join rules delivered on connect (<see cref="ServerMessage.ServerRules"/>).
/// </summary>
/// <param name="Hash">Lower-case SHA-256 hex digest of the rule lines.</param>
/// <param name="Rules">The rule lines, in order.</param>
/// <param name="Accepted">Whether this player's identity already accepted <paramref name="Hash"/>.</param>
public sealed record ServerRulesPayload(string Hash, IReadOnlyList<string> Rules, bool Accepted);

/// <summary>
/// The messages of the hub's protocol other than frames: how each is written and read. Messages are <see cref="WireWriter"/> bytes: a kind byte,
/// then the fields. Reading throws <see cref="WireException"/> for anything malformed; callers catch it.
/// </summary>
public static class HubProtocol
{
    /// <summary>
    /// The protocol's version; a hello of another is refused. Version 11: <see cref="ReplicationFrame"/> version 3's frames; the ping (with the
    /// client's round trip), pong and mod manifest messages; the host's messages (host proof, host requests and queries, kinds 33 and up); the admin
    /// login (kind 35); a character's detail carries its trained levels (<see cref="CharacterSnapshot.StoredSkills"/>); the tutorial facts are a
    /// faction's (<see cref="WorldSnapshot.TutorialFacts"/>); the faction's seats' selections (<see cref="WorldSnapshot.SeatSelections"/>);
    /// optional routes after a move command (<see cref="MoveRoutes"/>). Version 12: the player's identity (docs/replication.md "Identity"): the
    /// hello's name and public key, the challenge and its proof, host and admin proofs that never send the secret, the seats' names apart from their
    /// identities. Version 13: the chat (<see cref="ClientMessage.Chat"/>, <see cref="ServerMessage.Chat"/>, <see cref="ServerMessage.ChatRefused"/>) and the
    /// seats' property offers. Version 14: war and peace between human factions (<see cref="Factions.DiplomacyCommand"/>, the seats' peace offers).
    /// Version 15 adds the forced camera leash to the replicated world rules. Version 16 adds the first-join character to the seat view.
    /// Version 17 includes the speaker in Local chat deliveries and whether the sender is an admin in every one. Version 18 adds mutual war (the world
    /// rule, war offers, its host and seat commands).
    /// Version 19: the Learn in place rule
    /// (<see cref="Meitou.Simulation.Session.WorldRules.LearnInPlace"/>) and its read command (<see cref="Meitou.Simulation.Trading.ReadBlueprint"/>).
    /// Version 20: faction ownership and leadership (<see cref="Factions.LeadershipCommand"/>, the seats' roles and the squads' control lists).
    /// Version 21: the town houses human factions own (<see cref="WorldSnapshot.PlayedTownBuildings"/>).
    /// Version 22: the greeting is a message of its own (<see cref="ServerMessage.Motd"/>), no longer chat lines.
    /// Version 24: the seat's highlight reach (<see cref="SeatInterestMessage.HighlightReach"/>).
    /// Version 25: the PvP zone's names in the world rules (<see cref="Meitou.Simulation.Session.WorldRules.PvpZone"/>).
    /// Version 26: dissolved clans' abandoned property, claimable (<see cref="WorldSnapshot.ClaimableProperty"/>,
    /// <see cref="Construction.PropertyClaimCommand"/>).
    /// Version 27: whether nobody is left in the viewer's faction (<see cref="Player.SeatView.NobodyLeft"/>).
    /// Version 28: multiplayer faction barter and player shop counters (<see cref="Trading.ExchangeCommand"/>, <see cref="Player.SeatView.Exchange"/>).
    /// Version 29: structured trade view rows and terms (<see cref="Trading.ExchangeRowKind"/>, <see cref="Trading.ExchangeTerm"/>).
    /// Version 30: the trader window's time to the shop's daily restock (<see cref="Trading.TradeView.RestockHours"/>).
    /// Version 31: the hour a container's building is filled again (<see cref="Locks.ContainerSpot.RefillDue"/>).
    /// Version 32: admin pick-up flag on <see cref="Carrying.PickUpOrder.Admin"/>.
    /// Version 33: torture rack lock toggle flags on <see cref="Locks.LockDetail"/>.
    /// Version 34: admin town-built sites (<see cref="Construction.PlannedBuilding.Destroyed"/>, <see cref="Construction.PlannedBuilding.TownOwned"/>,
    /// <see cref="Construction.BuildingSnapshot.TownBuilt"/>) and the global town-house market (<see cref="WorldSnapshot.HouseListings"/>,
    /// <see cref="Construction.ListHouseForSaleCommand"/>, <see cref="Construction.BuyListedHouseCommand"/>).
    /// Version 35: eminent domain over houses in towns and buildings sold out of outposts (<see cref="WorldSnapshot.InspectedReclaim"/>,
    /// <see cref="WorldSnapshot.InspectedGateOpens"/>, <see cref="WorldSnapshot.InspectedSale"/>, <see cref="Construction.HouseReclaimCommand"/>,
    /// <see cref="Construction.HouseReclaimCancelCommand"/>, <see cref="Construction.PropertyRef.IsPlot"/>).
    /// Version 36: houses rented out (<see cref="WorldSnapshot.InspectedLease"/>, <see cref="Construction.HouseMarketListing.Rent"/>,
    /// <see cref="Construction.ListHouseForRentCommand"/>, <see cref="Construction.RentListedHouseCommand"/>,
    /// <see cref="Construction.EndLeaseCommand"/>, <see cref="Construction.HouseReclaimView.Occupant"/>,
    /// <see cref="Meitou.Simulation.Session.WorldRules.Landlords"/>).
    /// Version 37: custom names on owned town buildings (<see cref="Locks.BuildingDetail.CustomName"/>).
    /// Version 38: the speaker in every chat delivery, Global and Faction ones too (<see cref="ChatLine.Speaker"/>).
    /// Version 39: per-bed, per-chest and bed+chest combo inn rentals (<see cref="WorldSnapshot.InspectedInnRental"/>,
    /// <see cref="Construction.SetInnRentCommand"/>, <see cref="Construction.LinkInnChestCommand"/>, <see cref="Construction.RentInnUnitCommand"/>,
    /// <see cref="Construction.EndInnLeaseCommand"/>).
    /// Version 40: the player shops of the towns and their signs (<see cref="WorldSnapshot.PlayerShops"/>, <see cref="WorldSnapshot.ShopSigns"/>,
    /// <see cref="Trading.SetShopSign"/>).
    /// Version 41: the faction that owns a player shop's town (<see cref="Trading.PlayerShopListing.TownOwner"/>).
    /// Version 42: the floor of a shop sign's spot (<see cref="Trading.ShopSignSpot.Floor"/>).
    /// Version 43: the building move limit in the world rules (<see cref="Meitou.Simulation.Session.WorldRules.LimitBuildingMoves"/>).
    /// Version 44: a cooperative joiner's own creation squad (<see cref="Player.SeatView.CreationMembers"/>).
    /// Version 45: per-character hidden equipment slots (<see cref="CharacterSnapshot.HiddenSlots"/>, <see cref="Items.SetSlotHidden"/>).
    /// Version 46: a player's feedback save (<see cref="HostRequestKind.FeedbackSave"/>, <see cref="HostResult.Failed"/>,
    /// <see cref="HostResult.Off"/>, <see cref="HostResult.TooLarge"/>, <see cref="Meitou.Simulation.Session.WorldRules.NoFeedbackSaves"/>).
    /// Version 47: the welcome carries the sends a second (<see cref="Welcome.SendRate"/>) where it carried the ticks between sends.
    /// Version 48: a mod bolt's own tracer length (<see cref="ProjectileSnapshot.TracerLength"/>).
    /// Version 49: the debug "1s build", "1s craft" and "Discover all towns" (<see cref="DebugFastBuild"/>, <see cref="DebugFastCraft"/>,
    /// <see cref="DebugDiscoverTowns"/>, <see cref="Player.SeatView.FastBuild"/>, <see cref="Player.SeatView.FastCraft"/>).
    /// Version 50: the maps a faction has read under Learn in place (<see cref="Player.SeatView.MapsRead"/>).
    /// Version 51: a trade row's and term's item (<see cref="Trading.ExchangeRow.Item"/>, <see cref="Trading.ExchangeTerm.Item"/>).
    /// Version 52: optional <see cref="MoveRoutes"/> trailers on any <see cref="Player.OrderCommand"/>.
    /// Version 53: the world rules without the switch "Workers carry what no storage takes" (#2764).
    /// Version 53: <see cref="CharacterSnapshot.FightsPlayer"/> is a faction member (the faction overlay's flags), true only for the faction whose
    /// character the NPC fights.
    /// Version 53: a faction's Haul to storage (<see cref="WorldSnapshot.HaulReach"/>, <see cref="Player.HaulReachCommand"/>).
    /// Version 54: whether a chat line's sender carries a Meitou-grade weapon (<see cref="ChatLine.HasMeitou"/>, bit 1 of the chat flags byte).
    /// Version 55: server character and squad limits in the world rules (<see cref="Meitou.Simulation.Session.WorldRules.CharactersPerPlayer"/>,
    /// <see cref="Meitou.Simulation.Session.WorldRules.CoopMaxFactionSize"/>, <see cref="Meitou.Simulation.Session.WorldRules.CoopMaxSquadSize"/>,
    /// <see cref="Meitou.Simulation.Session.WorldRules.CoopMaxSquads"/>).
    /// Version 56: an animation clip's record id (<see cref="AnimationLayer.RecordId"/>), so a replica picks the same record's clip and masks.
    /// Version 57: the debug "Free building" (<see cref="DebugFreeBuild"/>, <see cref="Player.SeatView.FreeBuild"/>).
    /// Version 58: the BUILDING record id on a house market listing (<see cref="Construction.HouseMarketListing.BuildingRecord"/>), so clients draw
    /// the house's icon.
    /// Version 59: local-only hidden equipment slots (<see cref="Meitou.Simulation.Session.WorldRules.LocalHiddenSlots"/>,
    /// <see cref="CharacterSnapshot.OwnAppearance"/>).
    /// Version 60: a storage's shop stock toggle (<see cref="Production.MachineSnapshot.ShopStock"/>, <see cref="Production.SetStorageShopStock"/>).
    /// Version 61: pick-up offers between human factions (<see cref="Player.SeatView.CarryOffers"/>, <see cref="CharacterSnapshot.CarriedByConsent"/>,
    /// <see cref="Carrying.OfferPickUpCommand"/>, <see cref="Carrying.AcceptPickUpOfferCommand"/>, <see cref="Carrying.DeclinePickUpOfferCommand"/>).
    /// Version 62: proximity voice chat (<see cref="ClientMessage.Voice"/>, <see cref="ServerMessage.Voice"/>,
    /// <see cref="Meitou.Simulation.Session.WorldRules.VoiceChat"/>, <see cref="Meitou.Simulation.Session.WorldRules.VoiceRadius"/>).
    /// Version 63: per-job Haul to storage reach (<see cref="Production.PermaJob.HaulReach"/>, <see cref="Production.SetJobHaulReach"/>).
    /// Version 64: coalitions, N-to-N wars, four-tier access, coalition chat, live ally/coalition map pins, and tactical pings.
    /// Version 65: display-only mod clip drawn pose (<see cref="CharacterSnapshot.DrawnPose"/>).
    /// Version 66: the switch "Workers carry what no storage takes" back in the world rules
    /// (<see cref="Meitou.Simulation.Session.WorldRules.CarryUnstoredOutput"/>, #2910).
    /// Version 67: a coalition's sent invitations and their withdrawal (<see cref="Player.SeatView.CoalitionInvitesSent"/>,
    /// <see cref="Factions.CoalitionWithdrawInviteCommand"/>).
    /// Version 68: the seat's flag of a boss the server keeps from assassination (<see cref="CharacterSnapshot.BossImmune"/>).
    /// Version 69: clan recruiting upgrades (<see cref="Factions.TransferOwnershipCommand"/>, <see cref="Factions.ClanKickCommand"/>,
    /// <see cref="Factions.ClanWithdrawInviteCommand"/>, and <see cref="Factions.HumanFactionView"/> member/head/squad counts).
    /// Version 70 adds sparring offers and replies.
    /// Version 71 adds PvP gear visibility to the world rules.
    /// Version 72 adds host save import (<see cref="HostRequestKind.Import"/>).
    /// Version 73: the last prospecting result is the ordering seat's (<see cref="WorldSnapshot.Prospected"/>, <see cref="Production.ProspectReport.Seat"/>);
    /// the orders gain every job off (<see cref="Player.CharacterOrders.AllJobsOff"/>).
    /// Version 74 adds the host's tick time to the clock (<see cref="Meitou.Simulation.Session.ClockMode.TickMs"/>).
    /// Version 76 adds per-item dye choices to inventory views and character appearances and the SetItemDye command.
    /// Version 77: moderators' warnings (<see cref="HostRequestKind.Warn"/>, <see cref="QueryKind.HostWarnings"/>, <see cref="ServerMessage.Warning"/>,
    /// <see cref="ClientMessage.WarningSeen"/>).
    /// Version 78 adds the Thieves Guild membership to the <see cref="QueryKind.FactionInfo"/> answer.
    /// Version 79 adds the host's item rotation setting (<see cref="Meitou.Simulation.Session.WorldRules.RotateItems"/>).
    /// Version 80 adds the server's equipment dye mode (<see cref="Meitou.Simulation.Session.WorldRules.DyeAllGear"/>).
    /// Version 81 adds world map place population and occupation figures (<see cref="WorldSnapshot.MapPlacePopulations"/>).
    /// Version 82 adds the host's group speed setting for combat (<see cref="Meitou.Simulation.Session.WorldRules.KeepGroupSpeedInCombat"/>).
    /// Version 83 adds the host's faction ownership recovery (<see cref="HostRequestKind.RecoverOwnership"/>).
    /// Version 84 adds the admin weather override (<see cref="DebugSetWeather"/>, <see cref="WorldSnapshot.ForcedWeatherId"/>,
    /// <see cref="WorldSnapshot.ForcedWeatherRevision"/>).
    /// Version 85 uses version 4 replication frames with Zstandard compression.
    /// Version 86 adds the admin pause shortcut setting (<see cref="Meitou.Simulation.Session.WorldRules.AdminPauseKey"/>).
    /// Version 87 identifies the seat that brought each squad member when accepting an invitation (<see cref="SquadView.JoinedWithSeats"/>).
    /// Version 88 adds base bulge count and hideable bulge mask to character appearances
    /// (<see cref="Meitou.Data.Characters.CharacterAppearance.BaseBulgeCount"/>,
    /// <see cref="Meitou.Data.Characters.CharacterAppearance.HideableBulges"/>).
    /// Version 89 adds the server's no-road-building rule (<see cref="Meitou.Simulation.Session.WorldRules.NoRoadBuilding"/>).
    /// Version 90 adds the count of unseated offline squad controllers (<see cref="SquadView.OfflineControllers"/>) and clearing them via
    /// <see cref="Factions.SquadControlCommand.OfflineMembers"/>.
    /// Version 91 sends block sounds and sparks to clients that derive other effects from snapshots.
    /// Version 92 adds the traders without a Trade line (<see cref="CharacterSnapshot.TradesWithoutTalk"/>).
    /// Version 93 adds server join rules (<see cref="ServerMessage.ServerRules"/>, <see cref="ClientMessage.RulesAccepted"/>).
    /// Version 94 adds per-outpost ally build access (<see cref="Production.OutpostSnapshot.AllyBuildAccess"/>,
    /// <see cref="Construction.BuildingSnapshot.Town"/>, <see cref="Construction.SetTownAllyBuildAccess"/>).
    /// Version 95 adds Christmas rules and commands.
    /// Version 96 adds <c>SeatView.CharactersStayOnLeave</c> for the disconnect warning when characters cannot leave the world yet.
    /// Version 97 adds <see cref="Meitou.Data.World.MapKind.Clear"/> patches, virtual zone origin / atomic camera shift fields on
    /// <see cref="WorldSnapshot"/>, and <see cref="Construction.BuildingSnapshot.Hibernated"/>.
    /// Version 98 adds sleigh controls and Santa calls to the Christmas state and debug command.
    /// Version 99 adds individual holiday costumes.
    /// Version 100 publishes the Local chat radius with the world rules.
    /// Version 101 adds sleigh passengers and the parked deck pose.
    /// Version 102 identifies the carried passenger in sleigh transfers.
    /// Version 103 adds custom chat channels, Global chat opt-out, channel actions, rosters and notices
    /// (<see cref="ChatChannel.Custom"/>, <see cref="ChatRefusal.NotInChannel"/>, <see cref="ClientMessage.ChatChannelAction"/>,
    /// <see cref="ServerMessage.ChatChannels"/>, <see cref="ServerMessage.ChatChannelNotice"/>).
    /// Version 104 adds <see cref="Meitou.Data.Characters.CharacterAppearance.HiddenHair"/> and
    /// <see cref="Meitou.Data.Characters.CharacterAppearance.HiddenHairPart"/> for dynamic hair fitting.
    /// Version 105 adds <see cref="ClientMessage.ModList"/>.
    /// Version 106 adds hidden body regions: <see cref="Meitou.Data.Characters.CharacterAppearance.HiddenRegions"/> on appearances and
    /// <see cref="CharacterSnapshot.HiddenRegions"/> and <see cref="CharacterSnapshot.ShownRegions"/>, the code mods' live layers.
    /// Version 107 adds the level editor's Reset Population (<see cref="DebugResetPopulation"/>).
    /// Version 108 adds starting towns to the seat view and the chosen index to FinishCreation.
    /// Version 109 adds the multi-member squad leader flag (<see cref="CharacterSnapshot.IsSquadLeader"/>).
    /// Version 110 adds <see cref="SeatInterestMessage.VoiceMuted"/> and <see cref="Factions.SeatListing.VoiceMuted"/> so muted players show an
    /// overhead muted speaker icon next to their name.
    /// Version 111 adds the per-character head-slot hair toggle (<see cref="Meitou.Data.Characters.HeadgearHairMode"/>,
    /// <see cref="CharacterSnapshot.HeadgearHair"/>, <see cref="Meitou.Data.Characters.CharacterAppearance.HeadgearHair"/>,
    /// <see cref="Items.SetHeadgearHair"/>).
    /// Version 112 adds player shop townsfolk toggle and per-quality sale price removal (<see cref="Trading.ExchangeRowKind.ShopTownsfolkToggle"/>,
    /// <see cref="Trading.ExchangeRowKind.ShopRemovePrice"/>, <see cref="Trading.ExchangeView.SellToTownsfolk"/>).
    /// Version 113 adds <see cref="WorldSnapshot.FactionProperties"/> for remote plot and rental management.
    /// Version 114 adds the level editor's Town Placement (<see cref="DebugPutTown"/>, <see cref="DebugRemoveTown"/>) and numbers
    /// <see cref="DebugResetPopulation"/> apart from <see cref="Items.SetHeadgearHair"/>.
    /// Version 115 streams player buildings separately from the global snapshot and sends each seat its building coverage.
    /// Version 116 adds <see cref="DebugSetRoads"/> for the level editor's Navmesh Tools.
    /// Version 117 adds sparse byte changes for zone and faction machine lists.
    /// Version 118 sends compact clock, character, panel and variable-length record changes and shares duplicate appearance data.
    /// Version 119 sends the player campfire deadline on each building snapshot.
    /// Version 120 generalizes the deadline to temporary buildings and unstarted sites, changing the building snapshot's field order.
    /// Version 121 moves <see cref="WorldSnapshot.CameraCut"/> to the faction overlay with a cut id, and admits <see cref="Construction.BuildModeClosed"/> from remote seats.
    /// Version 122 adds the faction's daily finances to each property.
    /// Version 123 adds the faction property ledger and per-town sales tax switch.
    /// Version 124 removes town tax controls from property snapshots and commands.
    /// Version 125 adds quoted town house buybacks and voluntary plot returns.
    /// Version 126 publishes the NPC town upkeep and buyback percentages in the world rules.
    /// Version 127 sends the server's world settings (<see cref="ServerMessage.WorldSettings"/>) and lets the host change them while it runs
    /// (<see cref="HostRequestKind.WorldSettings"/>).
    /// Version 128 drops <c>SeatView.CharactersStayOnLeave</c>: the client works the disconnect warning out itself, with the server's logout timer in
    /// the world rules (<see cref="WorldRules.LogoutSeconds"/>).
    /// Version 129 sends the Clans raid size rule (<see cref="WorldRules.RaidScaling"/>) for Plots.
    /// Version 130 adds the reference value subject to upkeep to each faction property in Plots.
    /// Version 131 adds settable 3-letter faction tags (<see cref="Player.SetFactionTagCommand"/>, <see cref="Factions.HumanFactionView.Tag"/>,
    /// <see cref="Player.SeatView.FactionTag"/>).
    /// Version 132 adds the admin bulk dismantle stash (<see cref="Construction.DismantleStashCommand"/>, <see cref="Player.SeatView.DismantleStash"/>).
    /// Version 133 sends the effective daily outpost prices for tiers 0 through 3 in the world rules.
    /// Version 134 adds <see cref="Construction.BuildingSnapshot.ExpiryGameHours"/> for in-game hour decay of standalone camp items, one-off
    /// furniture and empty build plans.
    /// Version 135 adds <see cref="ServerMessage.QueueStatus"/> (<see cref="QueueStatus"/>) for the server's login queue.
    /// Version 136 adds <see cref="DebugClearItems"/> for admin removal of dropped ground items.
    /// Version 137 adds <see cref="ChatItemLink"/> payloads on chat messages (<see cref="ChatLine.Items"/>) and <see cref="Items.HeldItemView.Tooltip"/>.
    /// Version 138 adds chat translation: <see cref="ChatLine.Id"/>, <see cref="ClientMessage.ChatTranslation"/>,
    /// <see cref="ServerMessage.ChatTranslated"/> and <see cref="ChatServerFlags.Translation"/>.
    /// Version 139 replaces the allowlist with an optional server join password (<see cref="ClientMessage.PasswordAuth"/>).
    /// Version 140 adds crafting bills: <see cref="Production.AdjustCraftBill"/>, <see cref="Production.EditCraftBill"/>, a bill's id and settings
    /// on <see cref="Production.QueueCraft"/>, grouped <see cref="Production.MoveCraft"/> and <see cref="Production.CancelCraft"/>, and the bills and
    /// settlement stock in each bench's craft view.
    /// Version 141 added the global trading chat channel (removed in 146).
    /// Version 142 adds private whispers (<see cref="ChatChannel.Whisper"/>, <see cref="ChatLine.Recipient"/>,
    /// <see cref="ChatRefusal.PlayerNotFound"/>, <see cref="ChatRefusal.CannotWhisperSelf"/>).
    /// Version 143 adds the buildings of replaced towns: <see cref="Locks.RuinedBuilding.Swapped"/>, <see cref="Locks.RuinedBuilding.Gone"/> and
    /// <see cref="Meitou.Data.World.BuildingPlacement.FurnitureOwner"/>.
    /// Version 144 adds private support tickets.
    /// Version 145 adds the zone-dormant flag (<see cref="CharacterSnapshot.Dormant"/>).
    /// Version 146 removes the global Trade chat channel.
    /// Version 147 adds <see cref="Construction.DebugMoveBuilding"/>, <see cref="Ground.DebugSetMapFeatureZones"/>,
    /// <see cref="Ground.DebugSetFogVolumes"/>, <see cref="WorldSnapshot.MapFeatureEdits"/> and <see cref="WorldSnapshot.FogVolumeEdits"/> for
    /// multiplayer level editor building moves, terrain features and terrain fog.
    /// Version 148: which strings in lists and tuples may be null is as their members say, not as the first codec built had it.
    /// Version 149 adds the admin chat colour switch and chat flag.
    /// Version 150 sends <see cref="CharacterSnapshot.JobsStuck"/>, <see cref="CharacterSnapshot.HeldFloor"/> and
    /// <see cref="WorldSnapshot.TownBuildingConditions"/>, which had no bucket and so never reached a client.
    /// Version 151 adds <see cref="CharacterSnapshot.BedPosition"/>.
    /// Version 152 adds the Clans progression seat view, command 309 and one server-selected chat style byte.
    /// Version 153 adds permanent title awards, two moderation requests and a third badge ID bit.
    /// Version 154 sends the active town radius multiplier in each published site.
    /// Version 155 adds the admin Hub tier command and its server permission in the progression view.
    /// Version 156 adds technology trading to multiplayer barter (<see cref="Trading.ExchangeRowKind.OfferTech"/>,
    /// <see cref="Trading.ExchangeRowKind.RemoveTech"/>) and shop QoL / craft-to grade fields (<see cref="Trading.ExchangeRow.DefaultPrice"/>,
    /// <see cref="Trading.ExchangeCommand.Permanent"/>, <see cref="Trading.ShopOrderCommand.Permanent"/>,
    /// <see cref="Trading.MarketOrderEntry.ShopName"/>, <see cref="Trading.MarketOrderEntry.Permanent"/>,
    /// <see cref="Production.CraftBillSettings.StockGrade"/>, <see cref="Production.CraftBillSettings.ExactGrade"/>,
    /// <see cref="Production.CraftView.GradedStock"/>).
    /// Version 157 adds the squads a faction's owner chose not to control (<see cref="SquadView.OwnerSteppedBack"/>).
    /// Version 158 adds <see cref="Session.ClockMode.Hold"/>.
    /// Version 159 adds the squads that stay while the faction's owner plays (<see cref="SquadView.OwnersOwn"/>).
    /// Version 160 adds whom a locked door's owner lets in (<see cref="Locks.DoorView.Entry"/>).
    /// Version 161 adds per-resource Hub contributor leaderboards (<see cref="Progression.ProgressionView.Leaderboard"/>).
    /// Version 162 adds the admin ticket browser list (<see cref="TicketPage.Items"/>).
    /// Version 163 adds in-game and console admin promotion/demotion (<see cref="HostRequestKind.GrantAdmin"/>, <see cref="HostRequestKind.RevokeAdmin"/>)
    /// and the admin flag on <see cref="HostPlayer"/>.
    /// Version 164 adds title bounty and faction-leader delivery proofs (<see cref="Progression.ProgressionView.Proofs"/>,
    /// <see cref="Progression.ProjectAction.Deliver"/>).
    /// Version 165 adds optional Discord and Ko-fi links to <see cref="ServerMessage.Motd"/> (<see cref="MotdPayload"/>).
    /// Version 166 adds the clock votes a player is told by voter where the server hides who votes (<see cref="Player.SeatView.ClockVotes"/>).
    /// Version 167 adds the payment status of inspected NPC bounties (<see cref="Crime.BountyLine.Claim"/>).
    /// Version 169 adds sparring terms and both fighters' combat levels.
    /// Version 171 removes the lethal option from sparring commands and offers.
    /// Version 172 adds ticket context, conversations and workflow actions.
    /// Version 173 adds Hub arena orders, live scores and tournament administration.
    /// Version 174 sends the prospector's unrounded science to the ordering seat for local map sampling.
    /// Version 175 adds private tournament registration, queue, fight and action feedback to the seat's progression snapshot.
    /// Version 176 publishes individual Hub pit assignments, queues and scores.
    /// Version 177 adds admin-granted custom chat titles (<see cref="Progression.ChatBadge.Custom"/>,
    /// <see cref="Progression.ProgressionView.CustomTitles"/>, <see cref="ChatLine.CustomTitle"/>).
    /// Version 178 adds a crafting bill's count per round of a repeating queue (<see cref="Production.CraftBill.Amount"/>).
    /// Version 179 adds the host's rule for rocks buildings stand in (<see cref="Meitou.Simulation.Session.WorldRules.BuiltRocksFix"/>).
    /// </summary>
    public const int Version = 179;

    /// <summary>
    /// A different player already uses this exact name on the dedicated server.
    /// </summary>
    internal const string NameTakenRefusal = "That player name is taken. Choose a different name.";

    /// <summary>
    /// The server could not read or update its player records.
    /// </summary>
    internal const string NameUnavailableRefusal = "The server could not reserve your player name. Try again later.";

    /// <summary>
    /// Refusal reason when the server has reached <see cref="Hub.HubSettings.MaxPlayers"/>.
    /// </summary>
    public const string ServerFullRefusal = "the server is full";

    /// <summary>
    /// Refusal reason when too many players are logging in at once, on a server with or without a player limit.
    /// </summary>
    public const string LoginQueueFullRefusal = "the login queue is full";

    /// <summary>
    /// Refusal reason when a server requires a join password and the client sent none.
    /// </summary>
    public const string PasswordRequiredRefusal = "this server requires a password";

    /// <summary>
    /// Refusal reason when the client sent a wrong join password.
    /// </summary>
    public const string WrongPasswordRefusal = "wrong server password";

    /// <summary>
    /// Refusal reason when too many wrong join passwords came from the client's address.
    /// </summary>
    public const string PasswordLockedOutRefusal = "too many wrong server passwords; try again later";

    /// <summary>
    /// The first <see cref="Version"/> whose servers answer a <see cref="ClientMessage.ModList"/>.
    /// </summary>
    public const int ModListVersion = 105;

    /// <summary>
    /// The longest round trip a ping reports (a minute), in milliseconds.
    /// </summary>
    const int MaxRoundTripMs = 60_000;

    /// <summary>
    /// The longest player name a hello may carry (UTF-8 bytes); an identity (<see cref="JoinProof"/>) is shorter.
    /// </summary>
    public const int MaxPlayerIdBytes = 64;

    /// <summary>
    /// The first four bytes of a hello after its kind ("MRHB"): a connection that is not a client says something else.
    /// </summary>
    const uint HelloMagic = 0x4248524D;

    /// <summary>
    /// The longest manifest a client reads from a refusal (bytes).
    /// </summary>
    public const int MaxManifestBytes = 4 * 1024 * 1024;

    /// <summary>
    /// The longest chat message (UTF-16 characters) the hub takes and a client sends.
    /// </summary>
    public const int MaxChatChars = 300;

    /// <summary>
    /// The most item links carried in one chat message.
    /// </summary>
    public const int MaxChatItemLinks = 4;

    /// <summary>
    /// The longest string field (record id, name, crafter, etc.) inside a <see cref="ChatItemLink"/>.
    /// </summary>
    public const int MaxChatItemFieldChars = 128;

    /// <summary>
    /// The longest <see cref="ChatItemLink.Tags"/> string carried in a chat item link.
    /// </summary>
    public const int MaxChatItemTagsChars = 256;

    /// <summary>
    /// The longest translation of a chat line kept (a translation may run longer than its line).
    /// </summary>
    public const int MaxTranslatedChatChars = 2 * MaxChatChars;

    /// <summary>
    /// The longest language code a client sends (<see cref="ClientMessage.ChatTranslation"/>).
    /// </summary>
    public const int MaxLanguageChars = 16;

    /// <summary>
    /// The longest custom chat channel name (UTF-16 characters).
    /// </summary>
    public const int MaxChannelNameChars = 24;

    /// <summary>
    /// The longest custom chat channel password (UTF-16 characters).
    /// </summary>
    public const int MaxChannelPasswordChars = 64;

    /// <summary>
    /// The most persistent custom chat channels allowed on a server.
    /// </summary>
    public const int MaxCustomChannels = 128;

    /// <summary>
    /// The most custom chat channels one non-admin player may own at once.
    /// </summary>
    public const int MaxChannelsPerPlayer = 8;

    /// <summary>
    /// The longest greeting (UTF-16 characters) the hub sends; a longer one is cut.
    /// </summary>
    public const int MaxMotdChars = 4000;

    /// <summary>
    /// The most server join rules sent on connect.
    /// </summary>
    public const int MaxRules = 50;

    /// <summary>
    /// The longest single server join rule (UTF-16 characters).
    /// </summary>
    public const int MaxRuleChars = 400;

    /// <summary>
    /// The longest encoded Opus voice frame accepted on the wire, in bytes (0 bytes marks end of speech).
    /// </summary>
    public const int MaxVoiceFrameBytes = 512;

    /// <summary>
    /// Writes a hello for the player named <paramref name="playerId"/> that says nothing of the client's mods (a server that checks them refuses it)
    /// and carries no key (a server refuses it).
    /// </summary>
    public static void WriteHello(WireWriter writer, string playerId) => WriteHello(writer, playerId, null, []);

    /// <summary>
    /// Writes a hello for the player named <paramref name="playerId"/> with the client's mod manifest hash and no key (a server refuses it).
    /// </summary>
    public static void WriteHello(WireWriter writer, string playerId, string? modsHash) => WriteHello(writer, playerId, modsHash, []);

    /// <summary>
    /// Writes a hello for the player named <paramref name="playerName"/>; <paramref name="modsHash"/> is the client's mod manifest hash
    /// (<c>ModParityManifest.Hash</c>; null: none), which a server that checks mod parity (<see cref="Hub.HubSettings.ModParity"/>) requires to equal
    /// its own; <paramref name="publicKey"/> is the client's (<see cref="PlayerKey.PublicKey"/>). The version comes before anything a later version
    /// may change, so a server of another version reads it and refuses the hello with its reason.
    /// </summary>
    public static void WriteHello(WireWriter writer, string playerName, string? modsHash, ReadOnlySpan<byte> publicKey)
    {
        writer.WriteByte((byte)ClientMessage.Hello);
        writer.WriteFixed32(HelloMagic);
        writer.WriteVarUInt(Version);
        writer.WriteString(CommandWire.SchemaHash);
        writer.WriteString(playerName);
        writer.WriteString(modsHash);
        WriteBlob(writer, publicKey);
    }

    /// <summary>
    /// Reads a hello (the kind byte already taken) up to the player's name: the version, the commands' schema hash and the name. A hello of another
    /// version is read no further.
    /// </summary>
    public static (int Version, string? Schema, string? PlayerId) ReadHello(WireReader reader)
    {
        if (reader.ReadFixed32() != HelloMagic) throw new WireException("Not a hello.");

        int version = (int)reader.ReadVarUInt();
        return (version, reader.ReadString(), reader.ReadString());
    }

    /// <summary>
    /// Reads what follows a hello's name (<see cref="ReadHello"/> read up to it): the client's mod manifest hash; null when the hello has none.
    /// </summary>
    public static string? ReadHelloModsHash(WireReader reader) => reader.IsAtEnd ? null : reader.ReadString();

    /// <summary>
    /// Reads what follows a hello's mod manifest hash (<see cref="ReadHelloModsHash"/> read up to it): the client's public key; empty when the
    /// hello has none.
    /// </summary>
    public static byte[] ReadHelloKey(WireReader reader) => reader.IsAtEnd ? [] : ReadBlob(reader, JoinProof.MaxPublicKeyBytes);

    /// <summary>
    /// Writes the challenge <paramref name="nonce"/>.
    /// </summary>
    public static void WriteChallenge(WireWriter writer, ReadOnlySpan<byte> nonce)
    {
        writer.WriteByte((byte)ServerMessage.Challenge);
        WriteBlob(writer, nonce);
    }

    /// <summary>
    /// Reads a challenge (the kind byte already taken).
    /// </summary>
    public static byte[] ReadChallenge(WireReader reader) => ReadBlob(reader, JoinProof.NonceBytes);

    /// <summary>
    /// Writes a message of <paramref name="kind"/> (<see cref="ClientMessage.Proof"/>, <see cref="ClientMessage.HostAuth"/>,
    /// <see cref="ClientMessage.AdminAuth"/>) carrying <paramref name="answer"/>.
    /// </summary>
    public static void WriteAnswer(WireWriter writer, ClientMessage kind, ReadOnlySpan<byte> answer)
    {
        writer.WriteByte((byte)kind);
        WriteBlob(writer, answer);
    }

    /// <summary>
    /// Reads the answer a proof, host proof or admin login carries (the kind byte already taken).
    /// </summary>
    public static byte[] ReadAnswer(WireReader reader) => ReadBlob(reader, JoinProof.MaxAnswerBytes);

    /// <summary>
    /// Writes <paramref name="bytes"/>: their count, then them.
    /// </summary>
    static void WriteBlob(WireWriter writer, ReadOnlySpan<byte> bytes)
    {
        writer.WriteVarUInt((uint)bytes.Length);
        writer.WriteBytes(bytes);
    }

    /// <summary>
    /// Reads what <see cref="WriteBlob"/> wrote, at most <paramref name="max"/> bytes.
    /// </summary>
    static byte[] ReadBlob(WireReader reader, int max)
    {
        ulong length = reader.ReadVarUInt();
        if (length > (ulong)max) throw new WireException("The field is too long.");

        return reader.ReadBytes((int)length).ToArray();
    }

    /// <summary>
    /// Writes a command message for <paramref name="command"/>.
    /// </summary>
    public static void WriteCommand(WireWriter writer, CommandWire wire, SimCommand command)
    {
        writer.WriteByte((byte)ClientMessage.Command);
        wire.Encode(writer, command);

        if (command is Player.OrderCommand { Routes: { Count: > 0 } routes }) MoveRoutes.Write(writer, routes);
    }

    /// <summary>
    /// Writes an interest message: the player looks at <paramref name="view"/>.
    /// </summary>
    public static void WriteInterest(WireWriter writer, Vector3 view)
    {
        writer.WriteByte((byte)ClientMessage.Interest);
        writer.WriteVector3(view);
    }

    /// <summary>
    /// Writes a seat interest message.
    /// </summary>
    public static void WriteSeatInterest(WireWriter writer, SeatInterestMessage message)
    {
        writer.WriteByte((byte)ClientMessage.SeatInterest);
        message.Write(writer);
    }

    /// <summary>
    /// Writes a query with the request id <paramref name="id"/> (a question with no fields).
    /// </summary>
    public static void WriteQuery(WireWriter writer, uint id, QueryKind kind)
    {
        writer.WriteByte((byte)ClientMessage.Query);
        writer.WriteVarUInt(id);
        writer.WriteByte((byte)kind);
    }

    /// <summary>
    /// Writes a ping carrying <paramref name="token"/> and the client's <paramref name="roundTripMs"/> (-1: not measured yet).
    /// </summary>
    public static void WritePing(WireWriter writer, uint token, int roundTripMs)
    {
        writer.WriteByte((byte)ClientMessage.Ping);
        writer.WriteVarUInt(token);
        writer.WriteVarUInt((ulong)(Math.Clamp(roundTripMs, -1, MaxRoundTripMs) + 1));
    }

    /// <summary>
    /// Reads a ping's round trip after its token: milliseconds, or -1 when the client has not measured one.
    /// </summary>
    public static int ReadRoundTrip(WireReader reader) => (int)Math.Min(reader.ReadVarUInt(), MaxRoundTripMs + 1) - 1;

    /// <summary>
    /// Writes the answer to the ping <paramref name="token"/>: read when the world was at <paramref name="tick"/>.
    /// </summary>
    public static void WritePong(WireWriter writer, uint token, long tick)
    {
        writer.WriteByte((byte)ServerMessage.Pong);
        writer.WriteVarUInt(token);
        writer.WriteVarUInt((ulong)tick);
    }

    /// <summary>
    /// Writes the start of a reply to request <paramref name="id"/>; the answer's fields follow.
    /// </summary>
    public static void WriteReplyHeader(WireWriter writer, uint id, QueryKind kind)
    {
        writer.WriteByte((byte)ServerMessage.Reply);
        writer.WriteVarUInt(id);
        writer.WriteByte((byte)kind);
    }

    /// <summary>
    /// Formats the payload of a <see cref="HostRequestKind.Import"/> request: the save name, a line break and the decimal
    /// <see cref="ImportOptions"/> flags.
    /// </summary>
    public static string ImportRequestText(string name, ImportOptions options) =>
        string.Create(CultureInfo.InvariantCulture, $"{name.Trim()}\n{(int)options}");

    /// <summary>
    /// Parses the payload of a <see cref="HostRequestKind.Import"/> request (<see cref="ImportRequestText"/>, or a save name alone for
    /// <see cref="ImportOptions.Default"/>). False when the flags field is not a valid <see cref="ImportOptions"/> bitmask.
    /// </summary>
    public static bool TryParseImportRequest(string text, out string name, out ImportOptions options)
    {
        const ImportOptions allowed = ImportOptions.ResetPositions | ImportOptions.Default;
        options = ImportOptions.Default;
        int nl = text.IndexOf('\n');
        if (nl < 0)
        {
            name = text.Trim();
            return true;
        }

        name = text[..nl].Trim();
        string rawFlags = text[(nl + 1)..].Trim();
        if (!int.TryParse(rawFlags, NumberStyles.None, CultureInfo.InvariantCulture, out int bits) || (bits & ~(int)allowed) != 0)
            return false;

        options = (ImportOptions)bits;
        return true;
    }

    /// <summary>
    /// Writes a host request of <paramref name="kind"/> with <paramref name="text"/>.
    /// </summary>
    public static void WriteHostRequest(WireWriter writer, HostRequestKind kind, string text)
    {
        writer.WriteByte((byte)ClientMessage.HostRequest);
        writer.WriteByte((byte)kind);
        writer.WriteString(text);
    }

    /// <summary>
    /// Writes the answer to a host proof.
    /// </summary>
    public static void WriteHostGrant(WireWriter writer, bool granted)
    {
        writer.WriteByte((byte)ServerMessage.HostGrant);
        writer.WriteByte(granted ? (byte)1 : (byte)0);
    }

    /// <summary>
    /// Writes the server's world settings, <paramref name="json"/>.
    /// </summary>
    public static void WriteWorldSettings(WireWriter writer, string json)
    {
        writer.WriteByte((byte)ServerMessage.WorldSettings);
        writer.WriteString(json);
    }

    /// <summary>
    /// Writes the answer to an admin login or logout.
    /// </summary>
    public static void WriteAdminGrant(WireWriter writer, AdminAnswer answer)
    {
        writer.WriteByte((byte)ServerMessage.AdminGrant);
        writer.WriteByte((byte)answer);
    }

    /// <summary>
    /// Writes the answer to a host request.
    /// </summary>
    public static void WriteHostResult(WireWriter writer, HostRequestKind kind, HostResult result)
    {
        writer.WriteByte((byte)ServerMessage.HostResult);
        writer.WriteByte((byte)kind);
        writer.WriteByte((byte)result);
    }

    /// <summary>
    /// Writes a chat message of the player on <paramref name="channel"/>.
    /// </summary>
    public static void WriteChat(WireWriter writer, ChatChannel channel, string text) => WriteChat(writer, channel, text, 0, null);

    /// <summary>
    /// Writes a chat message of the player on <paramref name="channel"/>, carrying <paramref name="customChannelId"/> for
    /// <see cref="ChatChannel.Custom"/>.
    /// </summary>
    public static void WriteChat(WireWriter writer, ChatChannel channel, string text, ushort customChannelId) =>
        WriteChat(writer, channel, text, customChannelId, null);

    /// <summary>
    /// Writes a chat message of the player on <paramref name="channel"/>, carrying <paramref name="customChannelId"/> for
    /// <see cref="ChatChannel.Custom"/> and optional <paramref name="items"/>.
    /// </summary>
    public static void WriteChat(WireWriter writer, ChatChannel channel, string text, ushort customChannelId, IReadOnlyList<ChatItemLink>? items) =>
        WriteChat(writer, channel, text, customChannelId, items, "");

    /// <summary>
    /// Writes a chat message of the player on <paramref name="channel"/>, carrying <paramref name="customChannelId"/> for
    /// <see cref="ChatChannel.Custom"/>, <paramref name="recipient"/> for <see cref="ChatChannel.Whisper"/>, and optional <paramref name="items"/>.
    /// </summary>
    public static void WriteChat(WireWriter writer, ChatChannel channel, string text, ushort customChannelId, IReadOnlyList<ChatItemLink>? items,
        string recipient)
    {
        writer.WriteByte((byte)ClientMessage.Chat);
        writer.WriteByte((byte)channel);
        writer.WriteString(text);
        if (channel == ChatChannel.Custom) writer.WriteVarUInt(customChannelId);
        else if (channel == ChatChannel.Whisper) writer.WriteString(Truncate(recipient, MaxChatItemFieldChars));
        WriteChatItemLinks(writer, items);
    }

    /// <summary>
    /// Reads a chat message (the kind byte already taken): its channel and text (empty for none).
    /// </summary>
    public static (ChatChannel Channel, string Text) ReadChat(WireReader reader)
    {
        var (channel, text, _, _, _) = ReadChatPacket(reader);
        return (channel, text);
    }

    /// <summary>
    /// Reads a chat message (the kind byte already taken), including the custom channel id when <see cref="ChatChannel.Custom"/>.
    /// </summary>
    public static (ChatChannel Channel, string Text, ushort CustomChannelId) ReadChatMessage(WireReader reader)
    {
        var (channel, text, customId, _, _) = ReadChatPacket(reader);
        return (channel, text, customId);
    }

    /// <summary>
    /// Reads a chat message (the kind byte already taken), including the custom channel id and any embedded item links.
    /// </summary>
    public static (ChatChannel Channel, string Text, ushort CustomChannelId, IReadOnlyList<ChatItemLink> Items) ReadChatFull(WireReader reader)
    {
        var (channel, text, customId, items, _) = ReadChatPacket(reader);
        return (channel, text, customId, items);
    }

    /// <summary>
    /// Reads a chat message (the kind byte already taken), including custom channel id, whisper recipient, and any embedded item links.
    /// </summary>
    public static (ChatChannel Channel, string Text, ushort CustomChannelId, IReadOnlyList<ChatItemLink> Items, string Recipient) ReadChatPacket(
        WireReader reader)
    {
        var channel = (ChatChannel)reader.ReadByte();
        string text = reader.ReadString() ?? "";
        ushort customId = 0;
        string recipient = "";
        if (channel == ChatChannel.Custom)
        {
            ulong raw = reader.ReadVarUInt();
            if (raw == 0 || raw > ushort.MaxValue) throw new WireException("Invalid custom chat channel id.");

            customId = (ushort)raw;
        }
        else if (channel == ChatChannel.Whisper)
        {
            recipient = Truncate(reader.ReadString() ?? "", MaxChatItemFieldChars);
        }

        var items = ReadChatItemLinks(reader);
        return (channel, text, customId, items, recipient);
    }

    /// <summary>
    /// Writes a chat line the hub delivers.
    /// </summary>
    public static void WriteChatLine(WireWriter writer, ChatLine line)
    {
        writer.WriteByte((byte)ServerMessage.Chat);
        writer.WriteByte((byte)line.Channel);
        writer.WriteString(line.Sender);
        writer.WriteString(line.SenderTag);
        writer.WriteString(line.Text);
        int flags = (line.IsAdmin ? 1 : 0) | (line.HasMeitou ? 2 : 0) | (line.IsAnnouncement ? 4 : 0) | (line.MayTranslate ? 8 : 0);
        writer.WriteByte((byte)(flags | (line.PlainAdminName ? 16 : 0)));
        writer.WriteByte(line.BadgeStyle);
        if (Progression.ChatBadge.Id(line.BadgeStyle) == Progression.ChatBadge.Custom)
        {
            writer.WriteString(Truncate(line.CustomTitle, Progression.ChatBadge.MaxCustomTitleChars));
            writer.WriteString(Truncate(line.CustomColor, 7));
        }

        writer.WriteCharacterId(line.Speaker);
        if (line.Channel == ChatChannel.Custom)
        {
            writer.WriteVarUInt(line.CustomChannelId);
            writer.WriteString(Truncate(line.CustomChannelName, MaxChannelNameChars));
        }
        else if (line.Channel == ChatChannel.Whisper)
        {
            writer.WriteString(Truncate(line.Recipient, MaxChatItemFieldChars));
        }

        WriteChatItemLinks(writer, line.Items);
        writer.WriteVarUInt(line.Id);
    }

    /// <summary>
    /// Reads a chat line (the kind byte already taken).
    /// </summary>
    public static ChatLine ReadChatLine(WireReader reader)
    {
        var channel = (ChatChannel)reader.ReadByte();
        var line = new ChatLine(channel, reader.ReadString() ?? "", reader.ReadString() ?? "", reader.ReadString() ?? "");
        byte flags = reader.ReadByte();
        byte badgeStyle = reader.ReadByte();
        string customTitle = "", customColor = "";
        if (Progression.ChatBadge.Id(badgeStyle) == Progression.ChatBadge.Custom)
        {
            customTitle = Truncate(reader.ReadString() ?? "", Progression.ChatBadge.MaxCustomTitleChars);
            customColor = Truncate(reader.ReadString() ?? "", 7);
        }

        line = line with
        {
            IsAdmin = (flags & 1) != 0,
            PlainAdminName = (flags & 16) != 0,
            BadgeStyle = badgeStyle,
            CustomTitle = customTitle,
            CustomColor = customColor,
            HasMeitou = (flags & 2) != 0,
            IsAnnouncement = (flags & 4) != 0,
            MayTranslate = (flags & 8) != 0,
        };
        var speaker = reader.ReadCharacterId();
        ushort customId = 0;
        string customName = "", recipient = "";
        if (channel == ChatChannel.Custom)
        {
            ulong raw = reader.ReadVarUInt();
            if (raw == 0 || raw > ushort.MaxValue) throw new WireException("Invalid custom chat channel id.");

            customId = (ushort)raw;
            customName = Truncate(reader.ReadString() ?? "", MaxChannelNameChars);
        }
        else if (channel == ChatChannel.Whisper)
        {
            recipient = Truncate(reader.ReadString() ?? "", MaxChatItemFieldChars);
        }

        var items = ReadChatItemLinks(reader);
        ulong id = reader.ReadVarUInt();
        if (id > uint.MaxValue) throw new WireException("Invalid chat line id.");

        return line with
        {
            Speaker = speaker,
            CustomChannelId = customId,
            CustomChannelName = customName,
            Recipient = recipient,
            Items = items,
            Id = (uint)id,
        };
    }

    /// <summary>
    /// Writes up to <see cref="MaxChatItemLinks"/> item links attached to a chat message.
    /// </summary>
    static void WriteChatItemLinks(WireWriter writer, IReadOnlyList<ChatItemLink>? items)
    {
        int count = items is null ? 0 : Math.Min(items.Count, MaxChatItemLinks);
        writer.WriteByte((byte)count);
        for (int i = 0; i < count; i++)
        {
            var item = items![i];
            writer.WriteVarUInt((ulong)Math.Max(0, item.Start));
            writer.WriteVarUInt((ulong)Math.Max(0, item.Length));
            writer.WriteString(Truncate(item.Record, MaxChatItemFieldChars));
            writer.WriteString(Truncate(item.Name, MaxChatItemFieldChars));
            writer.WriteString(Truncate(item.Material, MaxChatItemFieldChars));
            writer.WriteString(Truncate(item.Company, MaxChatItemFieldChars));
            writer.WriteVarInt(item.Quantity);
            writer.WriteFloat(item.Weight);
            writer.WriteFloat(item.Quality);
            writer.WriteVarInt(item.Level);
            writer.WriteFloat(item.Charges);
            writer.WriteFloat(item.MaxCharges);
            writer.WriteString(Truncate(item.Crafter, MaxChatItemFieldChars));
            writer.WriteString(Truncate(item.CrafterClan, MaxChatItemFieldChars));
            writer.WriteString(Truncate(item.CrafterPlayers, MaxChatItemFieldChars));
            writer.WriteByte(item.Unique ? (byte)1 : (byte)0);
            writer.WriteVarInt(item.BagItems);
            writer.WriteString(Truncate(item.Uniform, MaxChatItemFieldChars));
            writer.WriteString(Truncate(item.Tags, MaxChatItemTagsChars));
            writer.WriteVarInt(item.Width);
            writer.WriteVarInt(item.Height);
        }
    }

    /// <summary>
    /// Reads item links attached to a chat message.
    /// </summary>
    static IReadOnlyList<ChatItemLink> ReadChatItemLinks(WireReader reader)
    {
        int count = reader.ReadByte();
        if (count == 0) return [];
        if (count > MaxChatItemLinks) throw new WireException($"Too many chat item links ({count}).");

        var list = new ChatItemLink[count];
        for (int i = 0; i < count; i++)
        {
            int start = (int)Math.Min(reader.ReadVarUInt(), (ulong)MaxChatChars);
            int length = (int)Math.Min(reader.ReadVarUInt(), (ulong)MaxChatChars);
            string record = Truncate(reader.ReadString() ?? "", MaxChatItemFieldChars);
            string name = Truncate(reader.ReadString() ?? "", MaxChatItemFieldChars);
            string material = Truncate(reader.ReadString() ?? "", MaxChatItemFieldChars);
            string company = Truncate(reader.ReadString() ?? "", MaxChatItemFieldChars);
            int quantity = (int)reader.ReadVarInt();
            float weight = reader.ReadFloat();
            float quality = reader.ReadFloat();
            int level = (int)reader.ReadVarInt();
            float charges = reader.ReadFloat();
            float maxCharges = reader.ReadFloat();
            string crafter = Truncate(reader.ReadString() ?? "", MaxChatItemFieldChars);
            string crafterClan = Truncate(reader.ReadString() ?? "", MaxChatItemFieldChars);
            string crafterPlayers = Truncate(reader.ReadString() ?? "", MaxChatItemFieldChars);
            bool unique = reader.ReadByte() != 0;
            int bagItems = (int)reader.ReadVarInt();
            string uniform = Truncate(reader.ReadString() ?? "", MaxChatItemFieldChars);
            string tags = Truncate(reader.ReadString() ?? "", MaxChatItemTagsChars);
            int width = (int)reader.ReadVarInt();
            int height = (int)reader.ReadVarInt();

            list[i] = new ChatItemLink(start, length, record, name, material, company, quantity, weight, quality, level, charges, maxCharges)
            {
                Crafter = crafter,
                CrafterClan = crafterClan,
                CrafterPlayers = crafterPlayers,
                Unique = unique,
                BagItems = bagItems,
                Uniform = uniform,
                Tags = tags,
                Width = width,
                Height = height,
            };
        }

        return list;
    }

    /// <summary>
    /// Writes the player's chat translation choices (<see cref="ClientMessage.ChatTranslation"/>).
    /// </summary>
    public static void WriteChatTranslation(WireWriter writer, string language, ChatTranslationChoice choice)
    {
        writer.WriteByte((byte)ClientMessage.ChatTranslation);
        writer.WriteString(Truncate(language, MaxLanguageChars));
        writer.WriteByte((byte)choice);
    }

    /// <summary>
    /// Reads a player's chat translation choices (the kind byte already taken): a language of letters, digits, <c>_</c> and <c>-</c> ("" for
    /// anything else) and the known choices.
    /// </summary>
    public static (string Language, ChatTranslationChoice Choice) ReadChatTranslation(WireReader reader)
    {
        string language = Truncate(reader.ReadString() ?? "", MaxLanguageChars);
        if (!language.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-')) language = "";

        return (language, (ChatTranslationChoice)reader.ReadByte() & ChatTranslationChoice.Both);
    }

    /// <summary>
    /// Writes a translation of chat line <paramref name="id"/> (<see cref="ServerMessage.ChatTranslated"/>).
    /// </summary>
    public static void WriteChatTranslated(WireWriter writer, uint id, string text, Meitou.Translation.TranslatorKind by)
    {
        writer.WriteByte((byte)ServerMessage.ChatTranslated);
        writer.WriteVarUInt(id);
        writer.WriteString(Truncate(text, MaxTranslatedChatChars));
        writer.WriteByte((byte)by);
    }

    /// <summary>
    /// Reads a chat line's translation (the kind byte already taken).
    /// </summary>
    public static (uint Id, string Text, Meitou.Translation.TranslatorKind By) ReadChatTranslated(WireReader reader)
    {
        ulong id = reader.ReadVarUInt();
        if (id == 0 || id > uint.MaxValue) throw new WireException("Invalid chat line id.");

        string text = Truncate(reader.ReadString() ?? "", MaxTranslatedChatChars);
        return ((uint)id, text, (Meitou.Translation.TranslatorKind)reader.ReadByte());
    }

    /// <summary>
    /// Writes a custom chat channel action (<see cref="ClientMessage.ChatChannelAction"/>), allowing one character past the max so the server
    /// reports <see cref="ChatChannelNoticeKind.BadName"/> or <see cref="ChatChannelNoticeKind.PasswordTooLong"/> instead of silently truncating.
    /// </summary>
    public static void WriteChatChannelAction(WireWriter writer, ChatChannelActionKind kind, string channel, string arg = "", byte flags = 0)
    {
        int maxArg = Math.Max(MaxChannelPasswordChars + 1, MaxPlayerIdBytes);
        writer.WriteByte((byte)ClientMessage.ChatChannelAction);
        writer.WriteByte((byte)kind);
        writer.WriteString(Truncate(channel, MaxChannelNameChars + 1));
        writer.WriteString(Truncate(arg, maxArg));
        writer.WriteByte(flags);
    }

    /// <summary>
    /// Reads a custom chat channel action (the kind byte already taken).
    /// </summary>
    public static (ChatChannelActionKind Kind, string Channel, string Arg, byte Flags) ReadChatChannelAction(WireReader reader)
    {
        int maxArg = Math.Max(MaxChannelPasswordChars + 1, MaxPlayerIdBytes);
        var kind = (ChatChannelActionKind)reader.ReadByte();
        string channel = Truncate(reader.ReadString() ?? "", MaxChannelNameChars + 1);
        string arg = Truncate(reader.ReadString() ?? "", maxArg);
        byte flags = reader.ReadByte();
        return (kind, channel, arg, flags);
    }

    /// <summary>
    /// Writes the visible custom chat channels and chat flags (<see cref="ServerMessage.ChatChannels"/>).
    /// </summary>
    public static void WriteChatChannels(WireWriter writer, ChatChannelRoster roster)
    {
        writer.WriteByte((byte)ServerMessage.ChatChannels);
        writer.WriteByte((byte)roster.ServerFlags);
        int count = Math.Min(MaxCustomChannels, roster.Channels.Count);
        writer.WriteVarUInt((uint)count);
        for (int i = 0; i < count; i++)
        {
            var ch = roster.Channels[i];
            writer.WriteVarUInt(ch.Id);
            writer.WriteString(Truncate(ch.Name, MaxChannelNameChars));
            writer.WriteByte((byte)ch.Flags);
            writer.WriteString(Truncate(ch.OwnerName, MaxPlayerIdBytes));
            writer.WriteVarUInt((uint)Math.Max(0, ch.MemberCount));
        }
    }

    /// <summary>
    /// Reads the visible custom chat channels and chat flags (the kind byte already taken).
    /// </summary>
    public static ChatChannelRoster ReadChatChannels(WireReader reader)
    {
        var serverFlags = (ChatServerFlags)reader.ReadByte();
        ulong rawCount = reader.ReadVarUInt();
        if (rawCount > MaxCustomChannels) throw new WireException("Too many custom chat channels.");

        int count = (int)rawCount;
        var channels = new ChatChannelView[count];
        for (int i = 0; i < count; i++)
        {
            ulong rawId = reader.ReadVarUInt();
            if (rawId == 0 || rawId > ushort.MaxValue) throw new WireException("Invalid custom chat channel id.");

            string name = Truncate(reader.ReadString() ?? "", MaxChannelNameChars);
            var flags = (ChatChannelFlags)reader.ReadByte();
            string owner = Truncate(reader.ReadString() ?? "", MaxPlayerIdBytes);
            ulong rawMembers = reader.ReadVarUInt();
            if (rawMembers > int.MaxValue) throw new WireException("Invalid custom chat channel member count.");

            channels[i] = new ChatChannelView((ushort)rawId, name, flags, owner, (int)rawMembers);
        }

        return new ChatChannelRoster(serverFlags, channels);
    }

    /// <summary>
    /// Writes a custom chat channel notice (<see cref="ServerMessage.ChatChannelNotice"/>).
    /// </summary>
    public static void WriteChatChannelNotice(WireWriter writer, ChatChannelNotice notice)
    {
        writer.WriteByte((byte)ServerMessage.ChatChannelNotice);
        writer.WriteByte((byte)notice.Kind);
        writer.WriteString(Truncate(notice.Channel, MaxChannelNameChars));
        writer.WriteString(Truncate(notice.Detail, MaxPlayerIdBytes));
    }

    /// <summary>
    /// Reads a custom chat channel notice (the kind byte already taken).
    /// </summary>
    public static ChatChannelNotice ReadChatChannelNotice(WireReader reader)
    {
        var kind = (ChatChannelNoticeKind)reader.ReadByte();
        string channel = Truncate(reader.ReadString() ?? "", MaxChannelNameChars);
        string detail = Truncate(reader.ReadString() ?? "", MaxPlayerIdBytes);
        return new ChatChannelNotice(kind, channel, detail);
    }

    /// <summary>
    /// Writes the refusal of a chat message.
    /// </summary>
    public static void WriteChatRefused(WireWriter writer, ChatRefusal refusal)
    {
        writer.WriteByte((byte)ServerMessage.ChatRefused);
        writer.WriteByte((byte)refusal);
    }

    /// <summary>
    /// Writes a client proximity voice frame (<see cref="ClientMessage.Voice"/>): <paramref name="sequence"/> and <paramref name="payload"/>
    /// (empty marks end of speech).
    /// </summary>
    public static void WriteClientVoice(WireWriter writer, ushort sequence, ReadOnlySpan<byte> payload)
    {
        writer.WriteByte((byte)ClientMessage.Voice);
        writer.WriteVarUInt(sequence);
        WriteBlob(writer, payload);
    }

    /// <summary>
    /// Reads a client proximity voice frame (the kind byte already taken).
    /// </summary>
    public static (ushort Sequence, byte[] Payload) ReadClientVoice(WireReader reader) =>
        ((ushort)reader.ReadVarUInt(), ReadBlob(reader, MaxVoiceFrameBytes));

    /// <summary>
    /// Writes a server-relayed proximity voice frame (<see cref="ServerMessage.Voice"/>).
    /// </summary>
    public static void WriteServerVoice(WireWriter writer, int seat, string senderTag, CharacterId speaker, Vector3 position, ushort sequence,
        ReadOnlySpan<byte> payload)
    {
        writer.WriteByte((byte)ServerMessage.Voice);
        writer.WriteVarUInt((uint)seat);
        writer.WriteString(senderTag);
        writer.WriteCharacterId(speaker);
        writer.WriteVector3(position);
        writer.WriteVarUInt(sequence);
        WriteBlob(writer, payload);
    }

    /// <summary>
    /// Reads a server-relayed proximity voice frame (the kind byte already taken).
    /// </summary>
    public static VoicePacket ReadServerVoice(WireReader reader)
    {
        int seat = (int)reader.ReadVarUInt();
        string tag = reader.ReadString() ?? "";
        var speaker = reader.ReadCharacterId();
        var position = reader.ReadVector3();
        ushort sequence = (ushort)reader.ReadVarUInt();
        byte[] payload = ReadBlob(reader, MaxVoiceFrameBytes);
        return new VoicePacket(seat, tag, speaker, position, sequence, payload);
    }

    /// <summary>
    /// Writes the server's greeting, cut to <see cref="MaxMotdChars"/> (never between the halves of a surrogate pair).
    /// </summary>
    public static void WriteMotd(WireWriter writer, string text) => WriteMotd(writer, text, null, null);

    /// <summary>
    /// Writes the server's greeting (cut to <see cref="MaxMotdChars"/>) along with optional verified Discord and Ko-fi links.
    /// </summary>
    public static void WriteMotd(WireWriter writer, string text, string? discordUrl, string? kofiUrl)
    {
        int count = Math.Min(MaxMotdChars, text.Length);
        if (count < text.Length && char.IsHighSurrogate(text[count - 1])) count--;

        writer.WriteByte((byte)ServerMessage.Motd);
        writer.WriteString(text[..count]);
        writer.WriteString(MotdLinks.TryNormalizeDiscord(discordUrl) ?? "");
        writer.WriteString(MotdLinks.TryNormalizeKofi(kofiUrl) ?? "");
    }

    /// <summary>
    /// Reads <see cref="ServerMessage.Motd"/>, dropping any unverified Discord or Ko-fi link.
    /// </summary>
    public static MotdPayload ReadMotd(WireReader reader)
    {
        string text = reader.ReadString() ?? "";
        string discordUrl = MotdLinks.TryNormalizeDiscord(reader.ReadString()) ?? "";
        string kofiUrl = MotdLinks.TryNormalizeKofi(reader.ReadString()) ?? "";
        return new MotdPayload(text, discordUrl, kofiUrl);
    }

    /// <summary>
    /// Writes a warning to the warned player: its number, reason, who gave it and when (UTC ticks).
    /// </summary>
    public static void WriteWarning(WireWriter writer, HostWarning warning)
    {
        writer.WriteByte((byte)ServerMessage.Warning);
        writer.WriteVarUInt((ulong)warning.Id);
        writer.WriteString(warning.Reason);
        writer.WriteString(warning.ByName);
        writer.WriteVarUInt((ulong)warning.AtUtcTicks);
    }

    /// <summary>
    /// Reads a warning to this player (<see cref="WriteWarning"/>); its identity and name are left empty.
    /// </summary>
    public static HostWarning ReadWarning(WireReader reader)
    {
        long id = (long)reader.ReadVarUInt();
        string reason = reader.ReadString() ?? "";
        string by = reader.ReadString() ?? "";
        return new HostWarning(id, "", "", reason, by, (long)reader.ReadVarUInt(), 0);
    }

    /// <summary>
    /// Writes the confirmation of the warning <paramref name="id"/> (<see cref="ClientMessage.WarningSeen"/>).
    /// </summary>
    public static void WriteWarningSeen(WireWriter writer, long id)
    {
        writer.WriteByte((byte)ClientMessage.WarningSeen);
        writer.WriteVarUInt((ulong)id);
    }

    /// <summary>
    /// Writes the server's join rules (<see cref="ServerMessage.ServerRules"/>): the rules hash, whether this player already accepted it, and each
    /// rule line (capped to <see cref="MaxRules"/> rules of <see cref="MaxRuleChars"/> characters).
    /// </summary>
    public static void WriteServerRules(WireWriter writer, ServerRulesPayload payload)
    {
        writer.WriteByte((byte)ServerMessage.ServerRules);
        writer.WriteString(payload.Hash);
        writer.WriteByte((byte)(payload.Accepted ? 1 : 0));
        int count = Math.Min(MaxRules, payload.Rules.Count);
        writer.WriteVarUInt((uint)count);
        for (int i = 0; i < count; i++) writer.WriteString(Truncate(payload.Rules[i], MaxRuleChars));
    }

    /// <summary>
    /// Reads the server's join rules (<see cref="WriteServerRules"/>, the kind byte already taken).
    /// </summary>
    public static ServerRulesPayload ReadServerRules(WireReader reader)
    {
        string hash = reader.ReadString() ?? "";
        bool accepted = reader.ReadByte() != 0;
        int count = (int)reader.ReadVarUInt();
        if (count < 0 || count > MaxRules) throw new WireException("Too many server rules.");

        var rules = new string[count];
        for (int i = 0; i < count; i++) rules[i] = Truncate(reader.ReadString() ?? "", MaxRuleChars);

        return new ServerRulesPayload(hash, rules, accepted);
    }

    /// <summary>
    /// Writes the player's acceptance of the server rules identified by <paramref name="hash"/> (<see cref="ClientMessage.RulesAccepted"/>).
    /// </summary>
    public static void WriteRulesAccepted(WireWriter writer, string hash)
    {
        writer.WriteByte((byte)ClientMessage.RulesAccepted);
        writer.WriteString(hash);
    }

    /// <summary>
    /// Truncates <paramref name="text"/> to at most <paramref name="maxChars"/> UTF-16 units without splitting a surrogate pair.
    /// </summary>
    static string Truncate(string text, int maxChars)
    {
        int count = Math.Min(maxChars, text.Length);
        if (count > 0 && count < text.Length && char.IsHighSurrogate(text[count - 1])) count--;

        return text[..count];
    }

    /// <summary>
    /// Writes a message of a kind with no fields (<see cref="ClientMessage.KeepAlive"/>, <see cref="ClientMessage.Resync"/>,
    /// <see cref="ClientMessage.Bye"/>).
    /// </summary>
    public static void WriteBare(WireWriter writer, ClientMessage kind) => writer.WriteByte((byte)kind);

    /// <summary>
    /// Writes a welcome.
    /// </summary>
    public static void WriteWelcome(WireWriter writer, Welcome welcome)
    {
        writer.WriteByte((byte)ServerMessage.Welcome);
        writer.WriteVarUInt((uint)welcome.Seat);
        writer.WriteVarUInt((uint)welcome.Epoch);
        writer.WriteVarUInt((ulong)welcome.Tick);
        writer.WriteVarUInt((uint)welcome.SendRate);
    }

    /// <summary>
    /// Reads a welcome (the kind byte already taken).
    /// </summary>
    public static Welcome ReadWelcome(WireReader reader) =>
        new((int)reader.ReadVarUInt(), (int)reader.ReadVarUInt(), (long)reader.ReadVarUInt(), (int)reader.ReadVarUInt());

    /// <summary>
    /// Writes a refusal with its <paramref name="reason"/>.
    /// </summary>
    public static void WriteReject(WireWriter writer, string reason)
    {
        writer.WriteByte((byte)ServerMessage.Reject);
        writer.WriteString(reason);
    }

    /// <summary>
    /// Writes a mod manifest message (<paramref name="manifest"/>, <c>ModParityManifest.Encode</c>'s bytes) for a client it refused.
    /// </summary>
    public static void WriteModManifest(WireWriter writer, ReadOnlySpan<byte> manifest)
    {
        writer.WriteByte((byte)ServerMessage.ModManifest);
        writer.WriteVarUInt((uint)manifest.Length);
        writer.WriteBytes(manifest);
    }

    /// <summary>
    /// Writes the client's login queue status (<see cref="ServerMessage.QueueStatus"/>).
    /// </summary>
    public static void WriteQueueStatus(WireWriter writer, QueueStatus status)
    {
        writer.WriteByte((byte)ServerMessage.QueueStatus);
        writer.WriteVarUInt((uint)Math.Max(0, status.Position));
        writer.WriteVarUInt((uint)Math.Max(0, status.Total));
        writer.WriteByte((byte)status.Reason);
    }

    /// <summary>
    /// Reads a login queue status message (the kind byte already taken).
    /// </summary>
    public static QueueStatus ReadQueueStatus(WireReader reader)
    {
        int position = (int)reader.ReadVarUInt();
        int total = (int)reader.ReadVarUInt();
        var reason = (QueueReason)reader.ReadByte();
        return new(position, total, reason);
    }

    /// <summary>
    /// Reads a mod manifest message (the kind byte already taken): its bytes, for <c>ModParityManifest.TryDecode</c>.
    /// </summary>
    public static byte[] ReadModManifest(WireReader reader)
    {
        uint length = (uint)reader.ReadVarUInt();
        if (length > MaxManifestBytes) throw new WireException("The mod manifest is too large.");

        return reader.ReadBytes((int)length).ToArray();
    }

    /// <summary>
    /// <paramref name="text"/> with each control character (a line break, a tab) made a space: one line of plain text (a chat message, a ban's reason).
    /// </summary>
    public static string Flatten(string text) => string.Concat(text.Select(c => char.IsControl(c) ? ' ' : c));

    /// <summary>
    /// Splits <paramref name="text"/> into whitespace-separated arguments, keeping double-quoted phrases together and handling <c>\"</c>/<c>\\</c>
    /// escapes inside quotes.
    /// </summary>
    public static List<string> SplitArgs(string text)
    {
        var result = new List<string>();
        int i = 0;
        while (i < text.Length)
        {
            while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
            if (i >= text.Length) break;

            var sb = new System.Text.StringBuilder();
            bool inQuotes = false;
            while (i < text.Length && (inQuotes || !char.IsWhiteSpace(text[i])))
            {
                char c = text[i++];
                if (inQuotes && c == '\\' && i < text.Length && text[i] is '"' or '\\')
                {
                    sb.Append(text[i++]);
                    continue;
                }

                if (c == '"')
                {
                    inQuotes = !inQuotes;
                    continue;
                }

                sb.Append(c);
            }

            result.Add(sb.ToString());
        }

        return result;
    }

    /// <summary>
    /// Whether <paramref name="id"/> is an id a hello may carry: not empty, at most <see cref="MaxPlayerIdBytes"/> bytes, no control characters.
    /// </summary>
    public static bool IsPlayerId(string? id) =>
        !string.IsNullOrWhiteSpace(id) && System.Text.Encoding.UTF8.GetByteCount(id) <= MaxPlayerIdBytes && !id.Any(char.IsControl);
}
