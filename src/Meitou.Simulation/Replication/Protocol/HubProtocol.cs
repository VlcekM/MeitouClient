using System.Numerics;

namespace Meitou.Simulation.Replication.Protocol;

/// <summary>
/// What a client sends the hub: the first byte of each message (docs/replication.md "Transport and fan-out").
/// </summary>
public enum ClientMessage : byte
{
    /// <summary>
    /// The first message: protocol version, the commands' schema hash and the player id. Sent once.
    /// </summary>
    Hello = 1,

    /// <summary>
    /// A command: <see cref="CommandWire"/>'s bytes, then optional <see cref="MoveRoutes"/> for a move.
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
    /// The host's proof: the session's host token (a string), sent right after the hello. The hub marks the connection as the host's when it equals the
    /// server's token and answers with a <see cref="ServerMessage.HostGrant"/>.
    /// </summary>
    HostAuth = 33,

    /// <summary>
    /// A request only the host's connection may make (<see cref="HostRequestKind"/>): its kind and a text. The hub answers with a
    /// <see cref="ServerMessage.HostResult"/>; a connection that is not the host's is refused.
    /// </summary>
    HostRequest = 34,

    /// <summary>
    /// The admin login: the password a player typed (a string). The hub makes the connection an admin's when it equals the server's admin password and
    /// answers with a <see cref="ServerMessage.AdminGrant"/>; an admin's connection may send the debug commands (cheats).
    /// </summary>
    AdminAuth = 35,
}

/// <summary>
/// How a <see cref="ClientMessage.AdminAuth"/> ended (<see cref="ServerMessage.AdminGrant"/>). Keys are append-only.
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
}

/// <summary>
/// What the host's connection may ask of the server (<see cref="ClientMessage.HostRequest"/>). Keys are append-only.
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
    /// Disconnects the player whose id is the text, and refuses that id for a while.
    /// </summary>
    Kick = 4,
}

/// <summary>
/// How a <see cref="ClientMessage.HostRequest"/> ended (<see cref="ServerMessage.HostResult"/>). Keys are append-only.
/// </summary>
public enum HostResult : byte
{
    /// <summary>
    /// Done (a save or load is queued for the next loop frame).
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
    /// No such player is connected.
    /// </summary>
    NoSuchPlayer = 5,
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
    /// The host's list of the players (no fields; see <see cref="HostAnswers.WritePlayers"/>); answered to the host's connection only.
    /// </summary>
    HostPlayers = 32,

    /// <summary>
    /// The host's list of the saves the server can load (no fields; see <see cref="HostAnswers.WriteSaves"/>); answered to the host's connection only.
    /// </summary>
    HostSaves = 33,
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
    /// The hello was refused because the client's mods are not the server's: the server's <c>ModParityManifest</c> (a length, then its bytes); a
    /// <see cref="Reject"/> with the reason follows and the connection closes. Clients that do not know this kind read the reject alone.
    /// </summary>
    ModManifest = 16,

    /// <summary>
    /// The answer to a <see cref="ClientMessage.HostAuth"/>: a byte, 1 when the connection is the host's.
    /// </summary>
    HostGrant = 33,

    /// <summary>
    /// The answer to a <see cref="ClientMessage.HostRequest"/>: the request's kind and a <see cref="HostResult"/>.
    /// </summary>
    HostResult = 34,

    /// <summary>
    /// The answer to a <see cref="ClientMessage.AdminAuth"/>: an <see cref="AdminAnswer"/>.
    /// </summary>
    AdminGrant = 35,
}

/// <summary>
/// What the hub tells a joined client.
/// </summary>
/// <param name="Seat">The seat the connection plays (1 or more).</param>
/// <param name="Epoch">The epoch of the world the hub last sent from (0 before its first send).</param>
/// <param name="Tick">The world's tick.</param>
/// <param name="SendTicks">How many ticks lie between the frames it sends.</param>
public readonly record struct Welcome(int Seat, int Epoch, long Tick, int SendTicks);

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
    /// optional routes after a move command (<see cref="MoveRoutes"/>).
    /// </summary>
    public const int Version = 11;

    /// <summary>
    /// The longest round trip a ping reports (a minute), in milliseconds.
    /// </summary>
    const int MaxRoundTripMs = 60_000;

    /// <summary>
    /// The longest player id a hello may carry (UTF-8 bytes).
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
    /// Writes a hello for <paramref name="playerId"/> that says nothing of the client's mods (a server that checks them refuses it).
    /// </summary>
    public static void WriteHello(WireWriter writer, string playerId) => WriteHello(writer, playerId, null);

    /// <summary>
    /// Writes a hello for <paramref name="playerId"/>; <paramref name="modsHash"/> is the client's mod manifest hash (<c>ModParityManifest.Hash</c>),
    /// the hello's last field, left out when null. A server that checks mod parity (<see cref="Hub.HubSettings.ModParity"/>) lets a hello in only
    /// when it equals its own.
    /// </summary>
    public static void WriteHello(WireWriter writer, string playerId, string? modsHash)
    {
        writer.WriteByte((byte)ClientMessage.Hello);
        writer.WriteFixed32(HelloMagic);
        writer.WriteVarUInt(Version);
        writer.WriteString(CommandWire.SchemaHash);
        writer.WriteString(playerId);
        if (modsHash is not null) writer.WriteString(modsHash);
    }

    /// <summary>
    /// Reads a hello (the kind byte already taken): the version, the commands' schema hash and the player id.
    /// </summary>
    public static (int Version, string? Schema, string? PlayerId) ReadHello(WireReader reader)
    {
        if (reader.ReadFixed32() != HelloMagic) throw new WireException("Not a hello.");

        int version = (int)reader.ReadVarUInt();
        return (version, reader.ReadString(), reader.ReadString());
    }

    /// <summary>
    /// Reads what follows a hello's player id (<see cref="ReadHello"/> read up to it): the client's mod manifest hash; null when the hello has none.
    /// </summary>
    public static string? ReadHelloModsHash(WireReader reader) => reader.IsAtEnd ? null : reader.ReadString();

    /// <summary>
    /// Writes a command message for <paramref name="command"/>.
    /// </summary>
    public static void WriteCommand(WireWriter writer, CommandWire wire, SimCommand command)
    {
        writer.WriteByte((byte)ClientMessage.Command);
        wire.Encode(writer, command);

        if (command is MoveOrder { Routes: { Count: > 0 } routes }) MoveRoutes.Write(writer, routes);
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
    /// Writes a host token proof.
    /// </summary>
    public static void WriteHostAuth(WireWriter writer, string token)
    {
        writer.WriteByte((byte)ClientMessage.HostAuth);
        writer.WriteString(token);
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
    /// Writes an admin login.
    /// </summary>
    public static void WriteAdminAuth(WireWriter writer, string password)
    {
        writer.WriteByte((byte)ClientMessage.AdminAuth);
        writer.WriteString(password);
    }

    /// <summary>
    /// Writes the answer to an admin login.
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
        writer.WriteVarUInt((uint)welcome.SendTicks);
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
    /// Writes the server's mod manifest (<paramref name="manifest"/>, <c>ModParityManifest.Encode</c>'s bytes) for a client it refused.
    /// </summary>
    public static void WriteModManifest(WireWriter writer, ReadOnlySpan<byte> manifest)
    {
        writer.WriteByte((byte)ServerMessage.ModManifest);
        writer.WriteVarUInt((uint)manifest.Length);
        writer.WriteBytes(manifest);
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
    /// Whether <paramref name="id"/> is an id a hello may carry: not empty, at most <see cref="MaxPlayerIdBytes"/> bytes, no control characters.
    /// </summary>
    public static bool IsPlayerId(string? id) =>
        !string.IsNullOrWhiteSpace(id) && System.Text.Encoding.UTF8.GetByteCount(id) <= MaxPlayerIdBytes && !id.Any(char.IsControl);
}
