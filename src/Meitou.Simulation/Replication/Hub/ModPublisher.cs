using Meitou.Content;
using Meitou.Data.Parity;
using Meitou.Simulation.Replication.Transport;

namespace Meitou.Simulation.Replication.Hub;

/// <summary>
/// Immutable snapshots of the server operator's named data mods. Transfer links can request a digest, never a path.
/// </summary>
public sealed class ModPublisher : IDisposable
{
    /// <summary>
    /// A transfer hello cannot match a normal parity hash. The existing challenge and moderation gates apply to both.
    /// </summary>
    public const string Prefix = "download:";

    /// <summary>
    /// A data block on a dedicated transfer connection, distinct from challenge and refusal messages.
    /// </summary>
    public const byte Block = 254;

    /// <summary>
    /// The payload of a single reliable message.
    /// </summary>
    public const int BlockSize = 64 * 1024;

    /// <summary>
    /// The snapshot handles stay open for the server lifetime. The OS removes the temporary files on close.
    /// </summary>
    readonly Dictionary<string, FileStream> _files = [];

    /// <summary>
    /// Limits concurrent disk readers and outbound traffic.
    /// </summary>
    readonly SemaphoreSlim _slots = new(4);

    /// <summary>
    /// The ordinary parity manifest plus package sizes and hashes for authenticated game clients.
    /// </summary>
    public ModParityManifest Manifest { get; }

    /// <summary>
    /// Publishes only explicitly named, loaded, data-only mods. Unsupported content stays on the manual or Workshop path.
    /// </summary>
    public ModPublisher(GameInstall install, ModParityManifest parity, string names)
    {
        var selected = names.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.Ordinal);
        var mods = ModList.Discover(install).ToDictionary(m => m.Name, StringComparer.Ordinal);
        var packages = new Dictionary<string, ModPackage>();
        foreach (var entry in parity.ModFiles)
        {
            if (!selected.Contains(entry.Name)) continue;
            if (ModPackage.Eligible(entry) && mods.TryGetValue(entry.Name, out var mod) && Snapshot(mod) is { } package)
                packages.Add(entry.Name, package);
            else Console.Error.WriteLine($"mods      cannot share {entry.Name}");
        }

        Manifest = new(parity.Engine, parity.Config, parity.Mods, parity.CodeEdits) { Packages = packages };
        Console.WriteLine($"mods      sharing {packages.Count} data mods");
    }

    /// <summary>
    /// Keeps the exact bytes hashed at startup, even if a Workshop update replaces the source folder later.
    /// </summary>
    ModPackage? Snapshot(ModInfo mod)
    {
        FileStream? file = null;
        try
        {
            file = new FileStream(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()), FileMode.CreateNew,
                FileAccess.ReadWrite, FileShare.Read, BlockSize, FileOptions.DeleteOnClose | FileOptions.RandomAccess);
            var package = ModPackage.Pack(mod, file);
            file.Flush();
            if (_files.TryAdd(package.Digest, file)) file = null;

            return package;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Console.Error.WriteLine($"mods      {mod.Name}: {e.Message}");
            return null;
        }
        finally
        {
            file?.Dispose();
        }
    }

    /// <summary>
    /// Starts a bounded transfer off the simulation thread. The receiver closes after the advertised number of bytes.
    /// </summary>
    internal void Serve(IConnection link, string digest)
    {
        if (!_files.TryGetValue(digest, out var file) || !_slots.Wait(0))
        {
            link.Close("mod unavailable or server busy");
            return;
        }

        _ = Task.Run(() => Send(link, file));
    }

    /// <summary>
    /// Independent offsets for simultaneous downloads. At most 4 MiB/s per transfer, with transport backpressure.
    /// </summary>
    async Task Send(IConnection link, FileStream file)
    {
        try
        {
            byte[] buffer = new byte[BlockSize + 1];
            buffer[0] = Block;
            long offset = 0;
            while (link.IsOpen && offset < file.Length)
            {
                int read = RandomAccess.Read(file.SafeFileHandle, buffer.AsSpan(1), offset);
                if (read == 0) throw new EndOfStreamException();

                while (link.IsOpen && (link.QueuedBytes > 8 * BlockSize || !link.TrySend(buffer.AsSpan(0, read + 1))))
                {
                    if (link.StalledFor > TimeSpan.FromSeconds(30)) throw new IOException("stalled");

                    await Task.Delay(10);
                }

                offset += read;
                await Task.Delay(16);
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException)
        {
            link.Close("mod download stopped");
        }
        finally
        {
            _slots.Release();
        }
    }

    /// <summary>
    /// Releases the snapshots when the listener shuts down.
    /// </summary>
    public void Dispose()
    {
        foreach (var file in _files.Values) file.Dispose();
    }
}
