namespace Meitou.Game.Host.Steamworks;

/// <summary>
/// Takes a callback's payload; valid only during the call (the client frees the buffer after the handlers ran).
/// </summary>
delegate void SteamCallbackHandler(ReadOnlySpan<byte> payload);

/// <summary>
/// The one place the client's callbacks of this process's pipe are taken from (<c>Steam_BGetCallback</c> and <c>Steam_FreeLastCallback</c>, the calls
/// under <c>SteamAPI_RunCallbacks</c>) and handed to whoever subscribed to a callback id. Any thread may call <see cref="Pump"/>; one runs at a time.
/// </summary>
sealed unsafe class SteamCallbackPump
{
    /// <summary>
    /// The most callbacks one <see cref="Pump"/> takes, so a flood cannot hold the thread.
    /// </summary>
    const int MaxPerPump = 512;

    /// <summary>
    /// The pipe the callbacks come on.
    /// </summary>
    readonly int _pipe;

    /// <summary>
    /// The library's <c>Steam_BGetCallback(pipe, CallbackMsg_t *)</c>: the next callback, false when none waits. The message is the user (4 bytes), the
    /// callback id (4), the payload's address (8) and its size (4).
    /// </summary>
    readonly delegate* unmanaged[Cdecl]<int, byte*, byte> _next;

    /// <summary>
    /// The library's <c>Steam_FreeLastCallback(pipe)</c>.
    /// </summary>
    readonly delegate* unmanaged[Cdecl]<int, void> _free;

    /// <summary>
    /// Held while callbacks are taken and handled.
    /// </summary>
    readonly Lock _gate = new();

    /// <summary>
    /// The handlers of each callback id; replaced whole when one is added.
    /// </summary>
    volatile Dictionary<int, SteamCallbackHandler[]> _handlers = [];

    /// <summary>
    /// A pump of the callbacks of <paramref name="pipe"/>, from the exports <paramref name="next"/> and <paramref name="free"/> of the client library.
    /// </summary>
    public SteamCallbackPump(int pipe, nint next, nint free)
    {
        _pipe = pipe;
        _next = (delegate* unmanaged[Cdecl]<int, byte*, byte>)next;
        _free = (delegate* unmanaged[Cdecl]<int, void>)free;
    }

    /// <summary>
    /// Calls <paramref name="handler"/> with the payload of every callback of <paramref name="callbackId"/>, on the thread that pumps.
    /// </summary>
    public void Subscribe(int callbackId, SteamCallbackHandler handler)
    {
        lock (_gate)
        {
            var next = new Dictionary<int, SteamCallbackHandler[]>(_handlers);
            next[callbackId] = [.. next.GetValueOrDefault(callbackId) ?? [], handler];
            _handlers = next;
        }
    }

    /// <summary>
    /// Takes the callbacks that wait and runs their handlers; returns at once when another thread is pumping. A handler that throws is logged and
    /// does not stop the others.
    /// </summary>
    public int Pump()
    {
        if (!_gate.TryEnter()) return 0;

        try
        {
            int taken = 0;
            byte* message = stackalloc byte[24];
            while (taken < MaxPerPump && _next(_pipe, message) != 0)
            {
                Dispatch(*(int*)(message + 4), *(byte**)(message + 8), *(int*)(message + 16));
                _free(_pipe);
                taken++;
            }

            return taken;
        }
        finally
        {
            _gate.Exit();
        }
    }

    /// <summary>
    /// Runs the handlers of <paramref name="callbackId"/> with its <paramref name="size"/> bytes at <paramref name="payload"/>.
    /// </summary>
    void Dispatch(int callbackId, byte* payload, int size)
    {
        if (!_handlers.TryGetValue(callbackId, out var handlers) || payload is null) return;

        foreach (var handler in handlers)
        {
            try
            {
                handler(new ReadOnlySpan<byte>(payload, Math.Max(size, 0)));
            }
            catch (Exception e)
            {
                Console.WriteLine($"Steamworks: the handler of callback {callbackId} failed ({e.Message}).");
            }
        }
    }
}
