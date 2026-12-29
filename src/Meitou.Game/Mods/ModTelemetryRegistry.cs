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
    public const int DefaultMaxBytesPerProvider = 64 * 1024;
    public const int DefaultMaxTotalBytes = 512 * 1024;
    public const int MaxKeyLength = 64;

    readonly List<ModTelemetryEntry> _entries = [];

    public int Count => _entries.Count;

    public void Add(string modId, IReadOnlyList<(string Key, Func<object?> Snapshot)> items)
    {
        foreach (var (key, snap) in items)
            _entries.Add(new ModTelemetryEntry(modId, key, snap));
    }

    public string CollectJson(int maxBytesPerProvider = DefaultMaxBytesPerProvider, int maxTotalBytes = DefaultMaxTotalBytes)
    {
        using var ms = new MemoryStream();
        using var w = new Utf8JsonWriter(ms);
        w.WriteStartObject();
        int totalBytes = 2;
        foreach (var entry in _entries)
        {
            object? value;
            try { value = entry.Snapshot(); }
            catch (Exception e) when (e is not OutOfMemoryException) { continue; }
            if (value is null) continue;

            byte[] payload;
            try { payload = JsonSerializer.SerializeToUtf8Bytes(value); }
            catch (Exception e) when (e is not OutOfMemoryException) { continue; }

            if (payload.Length > maxBytesPerProvider) continue;
            string propName = $"{entry.ModId}:{entry.Key}";
            int overhead = Encoding.UTF8.GetByteCount(propName) + 4;
            if (totalBytes + payload.Length + overhead > maxTotalBytes) break;

            w.WritePropertyName(propName);
            using var doc = JsonDocument.Parse(payload);
            doc.RootElement.WriteTo(w);
            totalBytes += payload.Length + overhead;
        }
        w.WriteEndObject();
        w.Flush();
        return Encoding.UTF8.GetString(ms.ToArray());
    }
}
