using Meitou.Join;

namespace Meitou.Game.Host.Steamworks;

/// <summary>
/// Steam Rich Presence and the join requests of the friends list (<c>ISteamFriends</c>): the <c>connect</c> key a friend's Join Game starts the game with,
/// and the two callbacks that bring a request to a running game, <c>GameLobbyJoinRequested_t</c> (a lobby invite accepted) and
/// <c>GameRichPresenceJoinRequested_t</c> (Join Game on a friend who is playing).
/// </summary>
sealed unsafe class SteamPresence : IDisposable
{
    /// <summary>
    /// The Rich Presence key Steam's Join Game reads.
    /// </summary>
    const string ConnectKey = "connect";

    /// <summary>
    /// The id of <c>GameLobbyJoinRequested_t</c>: the lobby's Steam id, then the friend's.
    /// </summary>
    const int LobbyJoinRequestedId = 333;

    /// <summary>
    /// The id of <c>GameRichPresenceJoinRequested_t</c>: the friend's Steam id, then a 256-byte connect string.
    /// </summary>
    const int PresenceJoinRequestedId = 337;

    /// <summary>
    /// The bytes of the connect string in <c>GameRichPresenceJoinRequested_t</c>.
    /// </summary>
    const int ConnectStringBytes = 256;

    /// <summary>
    /// <c>ISteamFriends</c>.
    /// </summary>
    readonly SteamInterface _friends;

    /// <summary>
    /// Whether this process set the key, so it clears it again.
    /// </summary>
    bool _published;

    /// <summary>
    /// Listens for the two join requests.
    /// </summary>
    public SteamPresence(SteamInterface friends, SteamCallbackPump callbacks)
    {
        _friends = friends;
        callbacks.Subscribe(LobbyJoinRequestedId, OnLobbyJoinRequested);
        callbacks.Subscribe(PresenceJoinRequestedId, OnPresenceJoinRequested);
    }

    /// <summary>
    /// A friend asked the player to join something: raised on the Steam thread, with a target already checked.
    /// </summary>
    public event Action<JoinTarget>? JoinRequested;

    /// <summary>
    /// Whether the client has the interface.
    /// </summary>
    public bool IsAvailable => !_friends.IsNull;

    /// <summary>
    /// Sets the <c>connect</c> key to <paramref name="target"/>'s <see cref="JoinTarget.PresenceValue"/> (<c>SetRichPresence</c>, slot 41), so the
    /// friends list shows Join Game; false when the client refused it.
    /// </summary>
    public bool Publish(JoinTarget target)
    {
        if (!IsAvailable) return false;

        fixed (byte* key = SteamInterface.Utf8(ConnectKey))
        fixed (byte* value = SteamInterface.Utf8(target.PresenceValue))
            _published = ((delegate* unmanaged[Cdecl]<nint, byte*, byte*, byte>)_friends.Method(41))(_friends.Pointer, key, value) != 0;

        return _published;
    }

    /// <summary>
    /// Removes the key Rich Presence set (<c>ClearRichPresence</c>, slot 42); nothing when it set none.
    /// </summary>
    public void Clear()
    {
        if (!_published) return;

        _published = false;
        ((delegate* unmanaged[Cdecl]<nint, void>)_friends.Method(42))(_friends.Pointer);
    }

    /// <summary>
    /// Clears what was published.
    /// </summary>
    public void Dispose() => Clear();

    /// <summary>
    /// An accepted lobby invite: the lobby's id is the first 8 bytes.
    /// </summary>
    void OnLobbyJoinRequested(ReadOnlySpan<byte> payload)
    {
        if (payload.Length >= 8 && JoinTarget.ForLobby(BitConverter.ToUInt64(payload)) is { } target) JoinRequested?.Invoke(target);
    }

    /// <summary>
    /// Join Game on a friend: the connect string follows the friend's id.
    /// </summary>
    void OnPresenceJoinRequested(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 8 + ConnectStringBytes) return;

        var text = payload.Slice(8, ConnectStringBytes);
        int end = text.IndexOf((byte)0);
        string connect = System.Text.Encoding.UTF8.GetString(end < 0 ? text : text[..end]);
        if (JoinParser.TryParsePresence(connect, out var target)) JoinRequested?.Invoke(target);
    }
}
