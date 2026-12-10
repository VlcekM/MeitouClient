namespace Meitou.Simulation.Network;

/// <summary>
/// How a mod's snapshot extra (what its <see cref="ISnapshotSource"/> publishes into <see cref="WorldSnapshot.Extras"/>) is written to bytes and read
/// back, for a world that crosses from a server to a replica (docs/modding.md "Networked snapshot extras").
/// </summary>
/// <typeparam name="T">The extra's type.</typeparam>
public interface ISnapshotExtraCodec<T> where T : class
{
    /// <summary>
    /// Writes <paramref name="extra"/>.
    /// </summary>
    void Write(BinaryWriter writer, T extra);

    /// <summary>
    /// Reads an extra <see cref="Write"/> wrote.
    /// </summary>
    T Read(BinaryReader reader);
}

/// <summary>
/// One mod's snapshot extra type: its key (<c>mod id:name</c>), its type and the codec behind it, without the type parameter.
/// </summary>
public sealed record ModExtraType(string Owner, string Name, Type Type, Action<BinaryWriter, object> Write, Func<BinaryReader, object> Read)
{
    /// <summary>
    /// The key the extra is known by on every machine: the mod's id and the name it gave the type.
    /// </summary>
    public string Key => Owner + ":" + Name;

    /// <summary>
    /// The entry for <typeparamref name="T"/> through <paramref name="codec"/>.
    /// </summary>
    public static ModExtraType Of<T>(string owner, string name, ISnapshotExtraCodec<T> codec) where T : class
    {
        ArgumentNullException.ThrowIfNull(codec);
        return new ModExtraType(owner, name, typeof(T), (writer, extra) => codec.Write(writer, (T)extra), codec.Read);
    }
}

/// <summary>
/// A snapshot extra as it crosses the wire (<see cref="WorldSnapshot.ModExtras"/>): its type's key and its codec's bytes.
/// </summary>
/// <param name="Key">The key of its registered type (<see cref="ModExtraType.Key"/>).</param>
/// <param name="Payload">What its codec wrote.</param>
public sealed record ModExtraBlob(string Key, byte[] Payload);

/// <summary>
/// The mods' snapshot extra types (<see cref="SimulationExtensions.SnapshotExtras"/>, docs/modding.md "Networked snapshot extras"): filled at
/// startup, then read from any thread. A server turns the extras its mods' sources published into <see cref="ModExtraBlob"/>s
/// (<see cref="Encode"/>), a replica turns them back (<see cref="Decode"/>).
/// </summary>
public sealed class ModSnapshotExtras
{
    /// <summary>
    /// The registered types by key.
    /// </summary>
    readonly Dictionary<string, ModExtraType> _byKey = new(StringComparer.Ordinal);

    /// <summary>
    /// The registered types by extra type.
    /// </summary>
    readonly Dictionary<Type, ModExtraType> _byType = [];

    /// <summary>
    /// The number of registered types.
    /// </summary>
    public int Count => _byKey.Count;

    /// <summary>
    /// Why <paramref name="entry"/> cannot be registered (its key or type is taken); null when it can.
    /// </summary>
    public string? Refusal(ModExtraType entry)
    {
        if (_byKey.TryGetValue(entry.Key, out var key)) return $"The snapshot extra '{entry.Key}' is registered already ({key.Type.FullName}).";
        if (_byType.TryGetValue(entry.Type, out var type)) return $"The snapshot extra type {entry.Type.FullName} is mod '{type.Owner}''s already.";

        return null;
    }

    /// <summary>
    /// Adds <paramref name="entry"/>; throws when <see cref="Refusal"/> has a reason. Startup only.
    /// </summary>
    public void Add(ModExtraType entry)
    {
        if (Refusal(entry) is { } refusal) throw new InvalidOperationException(refusal);

        _byKey.Add(entry.Key, entry);
        _byType.Add(entry.Type, entry);
    }

    /// <summary>
    /// The extras of <paramref name="extras"/> whose type a mod registered, as bytes, in order; the others (a view only the host reads) are left out.
    /// A codec that throws leaves its extra out, logged under its mod.
    /// </summary>
    public IReadOnlyList<ModExtraBlob> Encode(IReadOnlyList<object> extras)
    {
        if (_byKey.Count == 0 || extras.Count == 0) return [];

        var blobs = new List<ModExtraBlob>(extras.Count);

        foreach (var extra in extras)
        {
            if (_byType.GetValueOrDefault(extra.GetType()) is not { } entry || TryWrite(entry, extra) is not { } payload) continue;

            blobs.Add(new ModExtraBlob(entry.Key, payload));
        }

        return blobs;
    }

    /// <summary>
    /// The extras <paramref name="blobs"/> hold, in order; one of a type this machine has not registered, or whose bytes its codec cannot read, is
    /// left out (logged under its mod).
    /// </summary>
    public IReadOnlyList<object> Decode(IReadOnlyList<ModExtraBlob> blobs)
    {
        if (blobs.Count == 0) return [];

        var extras = new List<object>(blobs.Count);

        foreach (var blob in blobs)
        {
            if (_byKey.GetValueOrDefault(blob.Key) is { } entry && TryRead(entry, blob.Payload) is { } extra) extras.Add(extra);
        }

        return extras;
    }

    /// <summary>
    /// <paramref name="extra"/> as bytes through <paramref name="entry"/>'s codec; null when the codec throws.
    /// </summary>
    static byte[]? TryWrite(ModExtraType entry, object extra)
    {
        try
        {
            using var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true)) entry.Write(writer, extra);

            return stream.ToArray();
        }
        catch (Exception e)
        {
            Fault(entry, "written", e);
            return null;
        }
    }

    /// <summary>
    /// The extra <paramref name="payload"/> holds through <paramref name="entry"/>'s codec; null when the codec throws or reads another type.
    /// </summary>
    static object? TryRead(ModExtraType entry, byte[] payload)
    {
        try
        {
            using var reader = new BinaryReader(new MemoryStream(payload, writable: false), System.Text.Encoding.UTF8);
            var extra = entry.Read(reader);

            return extra.GetType() == entry.Type ? extra : null;
        }
        catch (Exception e)
        {
            Fault(entry, "read", e);
            return null;
        }
    }

    /// <summary>
    /// Logs a codec's failure under its mod.
    /// </summary>
    static void Fault(ModExtraType entry, string what, Exception e)
    {
        Console.Error.WriteLine($"mod       {entry.Owner}: snapshot extra '{entry.Name}' could not be {what}: {e.Message}");
        Content.CodeModFaults.Tell(entry.Owner, e);
    }
}
