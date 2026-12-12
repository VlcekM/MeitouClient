namespace Meitou.Game.Host.Steamworks;

/// <summary>
/// Steam lobbies (<c>ISteamMatchMaking</c>, interface version 009): a host makes one that carries what a joiner needs to find the host, and a joiner
/// enters it, reads that data and leaves again. Calls that Steam answers later return a task.
/// </summary>
sealed class SteamLobbies(SteamInterface matchmaking, SteamCalls calls) : IDisposable
{
    /// <summary>
    /// The id of <c>LobbyCreated_t</c>: an <c>EResult</c>, then the lobby's Steam id (at offset 4 packed to 4 bytes, 8 packed to 8).
    /// </summary>
    const int CreatedId = 513;

    /// <summary>
    /// The id of <c>LobbyEnter_t</c>: the lobby's Steam id, the chat permissions, a locked flag and an <c>EChatRoomEnterResponse</c> at offset 16.
    /// </summary>
    const int EnterId = 504;

    /// <summary>
    /// <c>k_ELobbyTypeFriendsOnly</c>: the lobby is joinable by the host's friends and by invite.
    /// </summary>
    const int FriendsOnly = 1;

    /// <summary>
    /// <c>k_EChatRoomEnterResponseSuccess</c>.
    /// </summary>
    const uint EnterSuccess = 1;

    /// <summary>
    /// The lobbies this process is in (each is left when the runtime ends).
    /// </summary>
    readonly HashSet<ulong> _joined = [];

    /// <summary>
    /// Whether the client has the interface and the call results it answers through.
    /// </summary>
    public bool IsAvailable => !matchmaking.IsNull && calls.IsAvailable;

    /// <summary>
    /// Makes a friends-only lobby for up to <paramref name="maxMembers"/> members (<c>CreateLobby</c>); its Steam id, or 0 when Steam refused.
    /// </summary>
    public async Task<ulong> CreateAsync(int maxMembers)
    {
        if (!IsAvailable) return 0;

        byte[]? result = await calls.ResultOf(StartCreate(maxMembers), CreatedId, SteamPacking.Pick(12, 16)).ConfigureAwait(false);
        if (result is null || BitConverter.ToInt32(result) != SteamSockets.ResultOk) return 0;

        ulong lobby = BitConverter.ToUInt64(result, SteamPacking.Pick(4, 8));
        lock (_joined) _joined.Add(lobby);
        return lobby;
    }

    /// <summary>
    /// Enters a lobby (<c>JoinLobby</c>); whether Steam let the player in.
    /// </summary>
    public async Task<bool> JoinAsync(ulong lobby)
    {
        if (!IsAvailable) return false;

        byte[]? result = await calls.ResultOf(StartJoin(lobby), EnterId, SteamPacking.Pick(20, 24)).ConfigureAwait(false);
        if (result is null || BitConverter.ToUInt32(result, 16) != EnterSuccess) return false;

        lock (_joined) _joined.Add(lobby);
        return true;
    }

    /// <summary>
    /// <c>CreateLobby</c> (slot 13): the handle of the call whose result is the lobby.
    /// </summary>
    unsafe ulong StartCreate(int maxMembers) =>
        ((delegate* unmanaged[Cdecl]<nint, int, int, ulong>)matchmaking.Method(13))(matchmaking.Pointer, FriendsOnly, maxMembers);

    /// <summary>
    /// <c>JoinLobby</c> (slot 14): the handle of the call whose result is the entry.
    /// </summary>
    unsafe ulong StartJoin(ulong lobby) => ((delegate* unmanaged[Cdecl]<nint, ulong, ulong>)matchmaking.Method(14))(matchmaking.Pointer, lobby);

    /// <summary>
    /// Leaves a lobby (<c>LeaveLobby</c>, slot 15); the lobby ends when its last member leaves.
    /// </summary>
    public unsafe void Leave(ulong lobby)
    {
        lock (_joined) if (!_joined.Remove(lobby)) return;

        ((delegate* unmanaged[Cdecl]<nint, ulong, void>)matchmaking.Method(15))(matchmaking.Pointer, lobby);
    }

    /// <summary>
    /// Sets a data key of a lobby the player owns (<c>SetLobbyData</c>, slot 20).
    /// </summary>
    public unsafe bool SetData(ulong lobby, string key, string value)
    {
        fixed (byte* keyBytes = SteamInterface.Utf8(key))
        fixed (byte* valueBytes = SteamInterface.Utf8(value))
        {
            var setData = (delegate* unmanaged[Cdecl]<nint, ulong, byte*, byte*, byte>)matchmaking.Method(20);
            return setData(matchmaking.Pointer, lobby, keyBytes, valueBytes) != 0;
        }
    }

    /// <summary>
    /// A data key of a lobby (<c>GetLobbyData</c>, slot 19); empty when it is not set.
    /// </summary>
    public unsafe string GetData(ulong lobby, string key)
    {
        fixed (byte* keyBytes = SteamInterface.Utf8(key))
        {
            var getData = (delegate* unmanaged[Cdecl]<nint, ulong, byte*, byte*>)matchmaking.Method(19);
            return SteamInterface.ReadText(getData(matchmaking.Pointer, lobby, keyBytes));
        }
    }

    /// <summary>
    /// Leaves every lobby this process is in.
    /// </summary>
    public void Dispose()
    {
        ulong[] lobbies;
        lock (_joined) lobbies = [.. _joined];

        foreach (ulong lobby in lobbies) Leave(lobby);
    }
}
