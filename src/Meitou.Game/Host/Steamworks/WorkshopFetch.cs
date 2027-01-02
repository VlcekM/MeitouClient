using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Meitou.Steam;

namespace Meitou.Game.Host.Steamworks;

/// <summary>
/// A temporary Workshop download without a subscription. Steam's callbacks run in a separate process as in WorkshopSubscribeProcess.
/// </summary>
static class WorkshopFetch
{
    /// <summary>
    /// Child invocation, taking the library and one Workshop id.
    /// </summary>
    public const string Argument = "--workshop-fetch";

    /// <summary>
    /// Only output marked by our child is part of the protocol.
    /// </summary>
    const string Prefix = WorkshopSubscribeProcess.Prefix;

    /// <summary>
    /// Returns the installed folder from Steam, or null if unavailable. The child never receives a server-supplied path.
    /// </summary>
    public static async Task<string?> Fetch(string library, ulong id, Action<long, long> progress, CancellationToken cancel)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromMinutes(30));
        try
        {
            using var child = Process.Start(WorkshopSubscribeProcess.Child(Argument, library, [id]));
            if (child is null) return null;

            using var stop = timeout.Token.Register(() => WorkshopSubscribeProcess.Kill(child));
            string? folder = null;
            while (await child.StandardOutput.ReadLineAsync(timeout.Token) is { } line)
            {
                if (!line.StartsWith(Prefix, StringComparison.Ordinal)) continue;

                var parts = line[Prefix.Length..].Split(' ');
                if (parts is ["path", var encoded]) folder = Encoding.UTF8.GetString(Convert.FromBase64String(encoded));
                if (parts is [var a, var b] && long.TryParse(a, out long done) && long.TryParse(b, out long total)) progress(done, total);
            }

            await child.WaitForExitAsync(timeout.Token);
            return child.ExitCode == 0 ? folder : null;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or OperationCanceledException or FormatException or IOException)
        {
            cancel.ThrowIfCancellationRequested();
            return null;
        }
    }

    /// <summary>
    /// Requests the item from the signed-in Steam client. An already current item needs no new download.
    /// </summary>
    public static int Run(string library, string item)
    {
        if (!ulong.TryParse(item, out ulong id) || id == 0) return 2;

        using var ugc = SteamUgc.TryOpen(library, out _);
        if (ugc is null) return 1;
        if (!WorkshopSync.IsCurrent(ugc.State(id)) && !Download(ugc, id)) return 1;
        if (ugc.InstalledFolder(id) is not { } folder) return 1;

        Console.WriteLine(Prefix + "path " + Convert.ToBase64String(Encoding.UTF8.GetBytes(folder)));
        return 0;
    }

    /// <summary>
    /// Waits for DownloadItemResult_t for this item and app before accessing the files. A stalled request yields to the fallback.
    /// </summary>
    static bool Download(SteamUgc ugc, ulong id)
    {
        if (SteamClientFile.Find(out _) is not { } path || !NativeLibrary.TryLoad(path, out nint library)) return false;

        var pump = new SteamCallbackPump(SteamUgc.Pipe, NativeLibrary.GetExport(library, "Steam_BGetCallback"),
            NativeLibrary.GetExport(library, "Steam_FreeLastCallback"));
        int? result = null;
        void Completed(ReadOnlySpan<byte> payload)
        {
            int offset = SteamPacking.Pick(4, 8);
            if (payload.Length < offset + 12 || BitConverter.ToUInt32(payload) != 233860 || BitConverter.ToUInt64(payload[offset..]) != id) return;

            result = BitConverter.ToInt32(payload[(offset + 8)..]);
        }

        pump.Subscribe(3406, Completed);
        if (!ugc.Download(id)) return false;

        var stalled = Stopwatch.StartNew();
        ulong last = 0;
        while (result is null && stalled.Elapsed < TimeSpan.FromSeconds(90))
        {
            pump.Pump();
            var (done, total) = ugc.Progress(id);
            if (done > last)
            {
                Console.WriteLine($"{Prefix}{done} {total}");
                last = done;
                stalled.Restart();
            }

            Thread.Sleep(150);
        }

        return result == 1;
    }
}
