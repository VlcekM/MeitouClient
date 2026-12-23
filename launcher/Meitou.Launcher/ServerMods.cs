using Meitou.Data.Parity;
using Meitou.Online;
using Meitou.Simulation.Replication;
using Meitou.Simulation.Replication.Protocol;
using Meitou.Simulation.Replication.Transport;

namespace Meitou.Launcher;

/// <summary>
/// Reads a server's mod order through its parity handshake without requesting a player seat.
/// </summary>
sealed class ServerMods(ScannedServer server)
{
    /// <summary>
    /// Share a pending or successful lookup between the popup and Join for the life of this row.
    /// </summary>
    Task<string[]?>? _lookup;

    /// <summary>
    /// Retry after an unavailable response.
    /// </summary>
    public Task<string[]?> ReadAsync()
    {
        if (_lookup is null || _lookup is { IsCompletedSuccessfully: true, Result: null }) _lookup = FetchAsync();

        return _lookup;
    }

    /// <summary>
    /// An empty list for vanilla, null if the server failed to supply the advertised list.
    /// </summary>
    async Task<string[]?> FetchAsync()
    {
        if (server.Info.ModCount == 0) return [];

        var address = new TransportAddress(TransportKind.Udp, server.Entry.Host, server.Entry.Port);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));

        try
        {
            using var connection = await Transports.ConnectAsync(address, timeout.Token).ConfigureAwait(false);
            using var hello = typeof(ServerMods).Assembly.GetManifestResourceStream("server-hello.bin")!;
            var request = new byte[hello.Length];
            hello.ReadExactly(request);

            // A hello without a mods hash gets the manifest before the hub checks the player key.
            if (!connection.TrySend(request)) return null;

            while (true)
            {
                if (connection.TryReceive(out var message))
                {
                    using (message)
                    {
                        return Decode(message.Memory, server.Info);
                    }
                }

                if (!connection.IsOpen) return null;

                await Task.Delay(20, timeout.Token).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (Transports.IsConnectFailure(ex) || ex is OperationCanceledException or WireException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// Accept only the manifest from the scan, with names validated by the game's decoder.
    /// </summary>
    static string[]? Decode(ReadOnlyMemory<byte> packet, ServerInfo info)
    {
        var reader = new WireReader();
        reader.Reset(packet);

        if (reader.ReadByte() != (byte)ServerMessage.ModManifest) return null;

        var bytes = HubProtocol.ReadModManifest(reader);
        if (!ModParityManifest.TryDecode(bytes, out var manifest, out _) || manifest is null) return null;
        if (manifest.Hash != info.ModsHash) return null;

        var names = manifest.ModFiles.Select(m => m.Name).ToArray();

        return names.Length == info.ModCount ? names : null;
    }
}
