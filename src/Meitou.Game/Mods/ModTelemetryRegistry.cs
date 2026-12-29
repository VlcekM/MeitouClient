using System.Text;
using System.Text.Json;

namespace Meitou.Modding;

/// <summary>
/// A read-only telemetry provider registered by a mod via <see cref="ModContext.AddTelemetryProvider"/> for dedicated-server status / web feeds.
/// </summary>
internal readonly record struct ModTelemetryEntry(string ModId, string Key, Func<object?> Snapshot);

/// <summary>
/// Aggregates mod-registered read-only JSON telemetry with strict per-mod and total byte bounds and exception isolation.
/// </summary>
internal sealed class ModTelemetryRegistry
{
    /// <summary>
    /// Default UTF-8 byte cap for one provider's serialized JSON snapshot.
    /// </summary>
    public const int DefaultMaxBytesPerProvider = 64 * 1024;

    /// <summary>
    /// Default UTF-8 byte cap for the combined JSON object across all providers.
    /// </summary>
    public const int DefaultMaxTotalBytes = 512 * 1024;

    /// <summary>
    /// Maximum length of a trimmed telemetry key.
    /// </summary>
    public const int MaxKeyLength = 64;

    /// <summary>
    /// Registered providers in load and registration order.
    /// </summary>
    readonly List<ModTelemetryEntry> _entries = [];

    /// <summary>
    /// Number of registered telemetry providers.
    /// </summary>
    public int Count => _entries.Count;

    /// <summary>
    /// Appends one mod's validated telemetry providers to the registry.
    /// </summary>
    public void Add(string modId, IReadOnlyList<(string Key, Func<object?> Snapshot)> items)
    {
        foreach (var (key, snap) in items) _entries.Add(new ModTelemetryEntry(modId, key, snap));
    }

    /// <summary>
    /// Evaluates every registered provider and returns one UTF-8 JSON object keyed by <c>&lt;modId&gt;:&lt;key&gt;</c>, skipping faulty or
    /// oversized entries and stopping before exceeding <paramref name="maxTotalBytes"/>.
    /// </summary>
    public string CollectJson(int maxBytesPerProvider = DefaultMaxBytesPerProvider, int maxTotalBytes = DefaultMaxTotalBytes)
    {
        using var ms = new MemoryStream();
        using var w = new Utf8JsonWriter(ms);
        w.WriteStartObject();
        int totalBytes = 2;

        foreach (var entry in _entries)
        {
            if (!TrySerialize(entry, maxBytesPerProvider, out byte[]? payload)) continue;

            string propName = $"{entry.ModId}:{entry.Key}";
            int overhead = Encoding.UTF8.GetByteCount(propName) + 4;
            if (totalBytes + payload!.Length + overhead > maxTotalBytes) break;

            w.WritePropertyName(propName);
            using var doc = JsonDocument.Parse(payload);
            doc.RootElement.WriteTo(w);
            totalBytes += payload.Length + overhead;
        }

        w.WriteEndObject();
        w.Flush();
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    /// <summary>
    /// Invokes and serializes one provider, returning false on null, fault or size overflow.
    /// </summary>
    static bool TrySerialize(in ModTelemetryEntry entry, int maxBytesPerProvider, out byte[]? payload)
    {
        payload = null;
        object? value;
        try
        {
            value = entry.Snapshot();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return false;
        }

        if (value is null) return false;

        try
        {
            payload = JsonSerializer.SerializeToUtf8Bytes(value);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return false;
        }

        return payload.Length <= maxBytesPerProvider;
    }
}
