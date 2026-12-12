using System.Collections.Concurrent;

namespace Meitou.Game.Host.Steamworks;

/// <summary>
/// The results of Steam's asynchronous calls (<c>ISteamUtils</c>): a call returns a handle, the client posts <c>SteamAPICallCompleted_t</c> (callback
/// 703) when it is done, and <c>GetAPICallResult</c> hands the result struct over once.
/// </summary>
sealed unsafe class SteamCalls
{
    /// <summary>
    /// The id of <c>SteamAPICallCompleted_t</c>, whose first 8 bytes are the call's handle.
    /// </summary>
    const int CompletedCallbackId = 703;

    /// <summary>
    /// The calls whose result nobody has taken yet.
    /// </summary>
    readonly ConcurrentDictionary<ulong, PendingCall> _pending = new();

    /// <summary>
    /// <c>ISteamUtils</c>.
    /// </summary>
    readonly SteamInterface _utils;

    /// <summary>
    /// Takes the results of the calls <see cref="ResultOf"/> was asked for, as <paramref name="callbacks"/> report them done.
    /// </summary>
    public SteamCalls(SteamInterface utils, SteamCallbackPump callbacks)
    {
        _utils = utils;
        callbacks.Subscribe(CompletedCallbackId, OnCompleted);
    }

    /// <summary>
    /// Whether the client has the interface.
    /// </summary>
    public bool IsAvailable => !_utils.IsNull;

    /// <summary>
    /// What a call that <paramref name="call"/> started answers: its result struct of <paramref name="size"/> bytes and callback id
    /// <paramref name="callbackId"/>; null when the call failed or answered otherwise. The struct's size is platform dependent
    /// (<see cref="SteamPacking"/>).
    /// </summary>
    public Task<byte[]?> ResultOf(ulong call, int callbackId, int size)
    {
        var source = new TaskCompletionSource<byte[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (call == 0 || !IsAvailable)
        {
            source.SetResult(null);
            return source.Task;
        }

        _pending[call] = new PendingCall(callbackId, size, source);
        if (IsCompleted(call)) Complete(call);
        return source.Task;
    }

    /// <summary>
    /// The 703 callback: the call in its first 8 bytes is done.
    /// </summary>
    void OnCompleted(ReadOnlySpan<byte> payload)
    {
        if (payload.Length >= 8) Complete(BitConverter.ToUInt64(payload));
    }

    /// <summary>
    /// <c>IsAPICallCompleted</c> (slot 10): whether the result of <paramref name="call"/> is ready.
    /// </summary>
    bool IsCompleted(ulong call)
    {
        byte failed = 0;
        return ((delegate* unmanaged[Cdecl]<nint, ulong, byte*, byte>)_utils.Method(10))(_utils.Pointer, call, &failed) != 0;
    }

    /// <summary>
    /// Takes the result of <paramref name="call"/> (<c>GetAPICallResult</c>, slot 12) and finishes its task; once, whichever caller comes first.
    /// </summary>
    void Complete(ulong call)
    {
        if (!_pending.TryRemove(call, out var pending)) return;

        byte[] result = new byte[pending.Size];
        byte failed = 0;
        bool taken;
        fixed (byte* buffer = result)
        {
            taken = ((delegate* unmanaged[Cdecl]<nint, ulong, byte*, int, int, byte*, byte>)_utils.Method(12))(
                _utils.Pointer, call, buffer, pending.Size, pending.CallbackId, &failed) != 0;
        }

        pending.Source.TrySetResult(taken && failed == 0 ? result : null);
    }

    /// <summary>
    /// A call waiting for its result.
    /// </summary>
    sealed record PendingCall(int CallbackId, int Size, TaskCompletionSource<byte[]?> Source);
}

/// <summary>
/// The struct packing of Steam's callback structs: the SDK packs them to 4 bytes on Linux and macOS and to 8 on Windows, so a struct with a 64-bit field
/// after a 32-bit one is smaller there (<c>VALVE_CALLBACK_PACK_SMALL</c> and <c>_LARGE</c> in <c>steamclientpublic.h</c>).
/// </summary>
static class SteamPacking
{
    /// <summary>
    /// <paramref name="small"/> where the SDK packs to 4 bytes, <paramref name="large"/> on Windows.
    /// </summary>
    public static int Pick(int small, int large) => OperatingSystem.IsWindows() ? large : small;
}
