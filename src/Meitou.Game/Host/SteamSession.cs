using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Meitou.Content;
using Meitou.Game.Host.Steamworks;
using Meitou.Join;
using Meitou.Localisation;

namespace Meitou.Game.Host;

/// <summary>
/// Optional Steamworks lifetime for the Steam copy of Kenshi, in two independent parts: Kenshi's own Steam API library (<see cref="SteamApiLibrary"/> finds it)
/// for the overlay and the language, and Meitou's connection to the running Steam client (<see cref="SteamRuntime"/>) for the multiplayer transport,
/// lobbies, Rich Presence and the join requests of the friends list (docs/replication.md "## Steam"). Either may be missing; the session exists while one runs.
/// </summary>
sealed unsafe class SteamSession : IDisposable
{
    #region Session

    /// <summary>
    /// The running session; null without one.
    /// </summary>
    public static SteamSession? Current { get; private set; }

    /// <summary>
    /// Only <see cref="TryStart"/> makes one.
    /// </summary>
    SteamSession() { }

    /// <summary>
    /// Starts Steamworks: with <paramref name="library"/> Kenshi's own library (<see cref="SteamApiLibrary"/>, Windows and Linux), with
    /// <paramref name="online"/> the connection to the Steam client that multiplayer uses. Null, with the reasons logged, when none starts.
    /// </summary>
    public static SteamSession? TryStart(GameInstall install, bool library, bool online)
    {
        var session = new SteamSession();
        if (library) session.StartLibrary(install);
        if (online) session.StartOnline();
        if (session._library == 0 && session.Online is null) return null;

        Current = session;
        return session;
    }

    /// <summary>
    /// Shuts Steamworks down and frees the library; once only.
    /// </summary>
    public void Dispose()
    {
        if (Current == this) Current = null;

        Unshare();
        Online?.Dispose();
        Online = null;
        if (_library == 0) return;

        _shutdown();
        NativeLibrary.Free(_library);
        _library = 0;
    }

    #endregion

    #region Kenshi's Steam API library

    /// <summary>
    /// Kenshi's Steam App ID.
    /// </summary>
    const uint KenshiAppId = 233860;
    /// <summary>
    /// The Steam API library, loaded; 0 once shut down.
    /// </summary>
    nint _library;
    /// <summary>
    /// The library's <c>SteamAPI_Shutdown</c>.
    /// </summary>
    delegate* unmanaged[Cdecl]<void> _shutdown;

    /// <summary>
    /// Starts Steamworks from the Steam API library: nothing, with the reason logged, when the library is missing, another App ID is configured or its
    /// init fails.
    /// </summary>
    void StartLibrary(GameInstall install)
    {
        if (SteamApiLibrary.Find(install, out string? skipped) is not { } path)
        {
            Console.WriteLine($"Steamworks: skipped ({skipped}).");
            return;
        }

        if (!AppIdIsKenshis()) return;

        nint library = 0;
        try
        {
            library = NativeLibrary.Load(path);
            var stop = (delegate* unmanaged[Cdecl]<void>)NativeLibrary.GetExport(library, "SteamAPI_Shutdown");
            if (!Initialize(library)) return;

            _library = library;
            _shutdown = stop;
            GameLanguage.SteamClientLanguage = ReadGameLanguage(library);
            Console.WriteLine($"Steamworks: initialized for Kenshi (233860), language {GameLanguage.SteamClientLanguage ?? "unknown"}.");
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or FileLoadException)
        {
            if (library != 0) NativeLibrary.Free(library);
            Console.WriteLine($"Steamworks: could not load the Steam API ({e.Message}).");
        }
    }

    /// <summary>
    /// Whether no other App ID than Kenshi's is configured (<c>steam_appid.txt</c> in the working directory, <c>SteamAppId</c>); logs it when one is.
    /// </summary>
    static bool AppIdIsKenshis()
    {
        try
        {
            string? fileAppId = File.Exists("steam_appid.txt") ? File.ReadAllText("steam_appid.txt").Trim() : null;
            string? processAppId = Environment.GetEnvironmentVariable("SteamAppId");
            if (fileAppId is not null && fileAppId != KenshiAppId.ToString() || processAppId is not null && processAppId != KenshiAppId.ToString())
            {
                Console.WriteLine("Steamworks: skipped (a different Steam App ID is configured).");
                return false;
            }

            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"Steamworks: could not read steam_appid.txt ({e.Message}).");
            return false;
        }
    }

    /// <summary>
    /// Initializes the loaded <paramref name="library"/>: <c>SteamAPI_InitFlat</c> where it has one (it says why it failed), else <c>SteamAPI_Init</c>. On a
    /// failure the library is freed, the reason logged and false returned.
    /// </summary>
    static bool Initialize(nint library)
    {
        if (NativeLibrary.TryGetExport(library, "SteamAPI_InitFlat", out nint initFlatAddress))
        {
            byte* error = stackalloc byte[1024];
            int result = ((delegate* unmanaged[Cdecl]<byte*, int>)initFlatAddress)(error);
            if (result == 0) return true;

            string? message = Marshal.PtrToStringUTF8((nint)error);
            Console.WriteLine($"Steamworks: {(string.IsNullOrEmpty(message) ? $"SteamAPI_InitFlat returned {result}" : message)}");
            NativeLibrary.Free(library);
            return false;
        }

        // A C++ bool: one byte in AL, so not marshalled as a 4-byte BOOL.
        var init = (delegate* unmanaged[Cdecl]<byte>)NativeLibrary.GetExport(library, "SteamAPI_Init");
        if (init() != 0) return true;

        NativeLibrary.Free(library);
        Console.WriteLine("Steamworks: SteamAPI_Init failed (this Kenshi Steam API has no detailed init error).");
        return false;
    }

    /// <summary>
    /// The language the Steam client runs Kenshi in (<c>ISteamApps::GetCurrentGameLanguage</c>, which the original asks at start to override its
    /// setting, docs/formats/localisation.md); null when the library lacks the exports.
    /// </summary>
    static string? ReadGameLanguage(nint library)
    {
        if (!NativeLibrary.TryGetExport(library, "SteamAPI_ISteamApps_GetCurrentGameLanguage", out nint current)) return null;
        nint apps = SteamApps(library);
        if (apps == 0) return null;

        byte* language = ((delegate* unmanaged[Cdecl]<nint, byte*>)current)(apps);
        return language is null ? null : Marshal.PtrToStringUTF8((nint)language);
    }

    /// <summary>
    /// The <c>ISteamApps</c> interface of version 008 (the original's): the newer libraries' accessor, else through <c>SteamClient</c> as Kenshi's own
    /// library offers it; 0 when neither is there.
    /// </summary>
    static nint SteamApps(nint library)
    {
        if (NativeLibrary.TryGetExport(library, "SteamAPI_SteamApps_v008", out nint accessor)) return ((delegate* unmanaged[Cdecl]<nint>)accessor)();
        if (!(NativeLibrary.TryGetExport(library, "SteamClient", out nint client)
            && NativeLibrary.TryGetExport(library, "SteamAPI_GetHSteamUser", out nint user)
            && NativeLibrary.TryGetExport(library, "SteamAPI_GetHSteamPipe", out nint pipe)
            && NativeLibrary.TryGetExport(library, "SteamAPI_ISteamClient_GetISteamApps", out nint getApps)))
        {
            return 0;
        }

        nint steamClient = ((delegate* unmanaged[Cdecl]<nint>)client)();
        int steamUser = ((delegate* unmanaged[Cdecl]<int>)user)(), steamPipe = ((delegate* unmanaged[Cdecl]<int>)pipe)();
        if (steamClient == 0 || steamPipe == 0) return 0;

        // A UTF-8 literal is stored with a terminating zero after its bytes.
        fixed (byte* version = "STEAMAPPS_INTERFACE_VERSION008"u8)
            return ((delegate* unmanaged[Cdecl]<nint, int, int, byte*, nint>)getApps)(steamClient, steamUser, steamPipe, version);
    }

    #endregion

    #region The Steam client

    /// <summary>
    /// How soon a second request for the same join counts as the same request (Steam raises both a lobby and a Rich Presence request for one click).
    /// </summary>
    static readonly TimeSpan SameJoinWindow = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The join requests the Steam thread took, for the game's thread (<see cref="Frame"/>).
    /// </summary>
    readonly ConcurrentQueue<JoinTarget> _joinRequests = new();

    /// <summary>
    /// The join last started, and when.
    /// </summary>
    (JoinTarget Target, long At)? _lastJoin;

    /// <summary>
    /// Meitou's connection to the Steam client; null when it could not be made (<see cref="OnlineProblem"/>) or was not asked for.
    /// </summary>
    public SteamRuntime? Online { get; private set; }

    /// <summary>
    /// Why <see cref="Online"/> is null (null when it is not or was not asked for).
    /// </summary>
    public string? OnlineProblem { get; private set; }

    /// <summary>
    /// Whether the connection to the Steam client was tried (<see cref="StartOnline"/>).
    /// </summary>
    bool _onlineTried;

    /// <summary>
    /// The connection to the Steam client for a run that started without one and now plays on a server (joined from the title): tried once in the
    /// running session or, without a session, in one of its own (<see cref="Current"/>, which the end of the run disposes). <c>--no-steam-online</c>
    /// keeps it off.
    /// </summary>
    public static void StartOnlineLate(GameInstall install, GameOptions game)
    {
        if (game.NoSteamOnline) return;

        if (Current is null) TryStart(install, library: false, online: true);
        else if (!Current._onlineTried) Current.StartOnline();
    }

    /// <summary>
    /// Connects to the Steam client and listens for the friends list's join requests; logs why when it cannot, and the game uses its other transports.
    /// </summary>
    void StartOnline()
    {
        _onlineTried = true;
        try
        {
            Online = SteamRuntime.TryStart(out string? skipped);
            OnlineProblem = skipped;
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException)
        {
            OnlineProblem = e.Message;
        }

        if (Online is null)
        {
            Console.WriteLine($"Steam online: not used ({OnlineProblem}).");
            return;
        }

        Online.Presence.JoinRequested += _joinRequests.Enqueue;
        Console.WriteLine($"Steam online: connected to the Steam client ({SteamSockets.Version}).");
    }

    /// <summary>
    /// The join this game shows its friends (Rich Presence and the invite file); null when none.
    /// </summary>
    public JoinTarget? Shared { get; private set; }

    /// <summary>
    /// Shows <paramref name="target"/> to the friends: the <c>connect</c> Rich Presence key (their Join Game) and the invite file (the launcher's Copy Invite
    /// Link). It stays until <see cref="Unshare"/> or the end of the session.
    /// </summary>
    public void Share(JoinTarget target)
    {
        if (Online is { } online && !online.Presence.Publish(target)) Console.WriteLine("steam     Rich Presence was refused");

        InviteFile.Write(target);
        Shared = target;
    }

    /// <summary>
    /// Takes back what <see cref="Share"/> showed.
    /// </summary>
    public void Unshare()
    {
        if (Shared is null) return;

        Online?.Presence.Clear();
        InviteFile.Clear(Shared.Value);
        Shared = null;
    }

    /// <summary>
    /// What the game does with a friend's join (set by the game: it joins in its own process, <c>Multiplayer.ServerSessions</c>); null: another Meitou
    /// starts for it (<see cref="JoinRelaunch"/>).
    /// </summary>
    public static Action<JoinTarget>? JoinHandler { get; set; }

    /// <summary>
    /// The game's frame: hands the join a friend asked for to <see cref="JoinHandler"/>, else starts another Meitou for it; a request repeated within
    /// <see cref="SameJoinWindow"/> is the same click.
    /// </summary>
    public void Frame()
    {
        while (_joinRequests.TryDequeue(out var target))
        {
            if (_lastJoin is { } last && last.Target == target && System.Diagnostics.Stopwatch.GetElapsedTime(last.At) < SameJoinWindow) continue;

            _lastJoin = (target, System.Diagnostics.Stopwatch.GetTimestamp());
            if (JoinHandler is { } handler)
            {
                Console.WriteLine($"steam     join requested: {target.ConnectValue}");
                handler(target);
                continue;
            }

            Console.WriteLine($"steam     join requested: {target.ConnectValue}; {(JoinRelaunch.Start(target) ? "started another Meitou" : "could not start it")}");
        }
    }

    #endregion
}
