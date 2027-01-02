using System.Diagnostics;
using System.Security.Cryptography;
using Meitou.Data.Parity;
using Meitou.Game.Host.Steamworks;
using Meitou.Game.Multiplayer;
using Meitou.Simulation.Replication;
using Meitou.Simulation.Replication.Hub;
using Meitou.Simulation.Replication.Protocol;
using Meitou.Simulation.Replication.Transport;

namespace Meitou.Game.Host.Replica;

/// <summary>
/// A short-lived authenticated connection on the original join transport. Only the package approved in the warning can be requested.
/// </summary>
static class ServerModDownload
{
    /// <summary>
    /// Receives bounded blocks into the staging file and keeps the link alive during long downloads.
    /// </summary>
    public static async Task Fetch(ModParityRefusal refusal, ModPackage package, Stream output, Action<long, long> progress, CancellationToken cancel)
    {
        using var link = await Connect(refusal, cancel);
        using var writer = new WireWriter();
        HubProtocol.WriteHello(writer, refusal.PlayerId, ModPublisher.Prefix + package.Digest, PlayerKeyFile.Key.PublicKey);
        Send(link, writer);

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        bool proven = false;
        var idle = Stopwatch.StartNew();
        var keepAlive = Stopwatch.StartNew();
        while (output.Position < package.Size)
        {
            cancel.ThrowIfCancellationRequested();
            if (keepAlive.Elapsed.TotalSeconds > 5)
            {
                writer.WriteByte((byte)ClientMessage.KeepAlive);
                Send(link, writer);
                keepAlive.Restart();
            }

            if (!link.TryReceive(out var message))
            {
                if (!link.IsOpen || idle.Elapsed.TotalSeconds > 45) throw new IOException("Transfer interrupted.");

                await Task.Delay(5, cancel);
                continue;
            }

            using (message)
            {
                if (!proven)
                {
                    Prove(link, writer, message.Memory, refusal.Password);
                    proven = true;
                }
                else
                {
                    if (message.Length is <= 1 or > ModPublisher.BlockSize + 1 || message.Span[0] != ModPublisher.Block
                        || message.Length - 1 > package.Size - output.Position) throw new InvalidDataException("Invalid package block.");

                    hash.AppendData(message.Span[1..]);
                    output.Write(message.Span[1..]);
                    progress(output.Position, package.Size);
                }
            }

            idle.Restart();
        }

        if (Convert.ToHexStringLower(hash.GetHashAndReset()) != package.Digest)
            throw new InvalidDataException("Package checksum mismatch.");
    }

    /// <summary>
    /// Reconnects to the address the player chose. No download URL or redirect is accepted.
    /// </summary>
    static async Task<IConnection> Connect(ModParityRefusal refusal, CancellationToken cancel)
    {
        if (refusal.Socket is not { } transport)
            return SteamTransports.Connect(refusal.Address, out string? problem) ?? throw new IOException(problem);
        if (!TransportAddress.TryParse(refusal.Address, transport, out var address)) throw new IOException("Invalid address.");

        return await Transports.ConnectAsync(address, cancel);
    }

    /// <summary>
    /// Answer only a challenge, using the same identity and password as the join.
    /// </summary>
    static void Prove(IConnection link, WireWriter writer, ReadOnlyMemory<byte> bytes, string? password)
    {
        var reader = new WireReader();
        reader.Reset(bytes);
        if (reader.ReadByte() != (byte)ServerMessage.Challenge) throw new IOException("Download refused.");

        byte[] nonce = HubProtocol.ReadChallenge(reader);
        if (nonce.Length != JoinProof.NonceBytes) throw new WireException("Bad challenge.");
        if (!string.IsNullOrEmpty(password))
        {
            HubProtocol.WriteAnswer(writer, ClientMessage.PasswordAuth, JoinProof.PasswordAnswer(password, nonce));
            Send(link, writer);
        }

        HubProtocol.WriteAnswer(writer, ClientMessage.Proof, PlayerKeyFile.Key.Sign(nonce));
        Send(link, writer);
    }

    /// <summary>
    /// Every control message is required.
    /// </summary>
    static void Send(IConnection link, WireWriter writer)
    {
        if (!link.TrySend(writer.Written)) throw new IOException("Connection closed.");

        writer.Reset();
    }
}
