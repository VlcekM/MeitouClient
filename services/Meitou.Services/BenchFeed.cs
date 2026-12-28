using System.Text.Json;

namespace Meitou.Services;

/// <summary>
/// <c>GET /bench/data</c>: a page of sessions cut to what the benchmarks page draws, written one row at a time. A run keeps its summary metrics and
/// the build, hardware and resolution the page shows; the per-stage timings, which are most of a stored run, stay in the database.
/// </summary>
static class BenchFeed
{
    /// <summary>
    /// The fields of a result.json run the page reads beside its groups (<c>bench.js</c> <c>resultGroups</c>).
    /// </summary>
    static readonly string[] RunFields = ["scenario", "startedAt", "resolution", "game", "hardware"];

    /// <summary>
    /// The most sessions in a page.
    /// </summary>
    public const int PageSize = 1000;

    /// <summary>
    /// Finish the page after the row that reaches this many bytes, even if it has fewer than <see cref="PageSize"/> rows.
    /// </summary>
    const int PageBytes = 4 * 1024 * 1024;

    /// <summary>
    /// Writes a page with the last included id as a continuation only when more sessions follow.
    /// </summary>
    public static async Task Write(IAsyncEnumerable<BenchSessionText> sessions, Stream output)
    {
        await using var w = new Utf8JsonWriter(output);
        w.WriteStartObject();
        w.WriteStartArray("sessions");

        int count = 0;
        long last = 0;
        bool more = false;
        await foreach (var session in sessions)
        {
            if (count >= PageSize || w.BytesCommitted + w.BytesPending >= PageBytes)
            {
                more = true;
                break;
            }

            WriteSession(w, session);
            last = session.Id;
            count++;
        }

        w.WriteEndArray();
        if (more) w.WriteString("next", last.ToString(System.Globalization.CultureInfo.InvariantCulture));
        w.WriteEndObject();
    }

    /// <summary>
    /// One session: its columns, and its data cut by <see cref="WriteRuns"/> or, for the old kit, <see cref="WriteLegacyRows"/>.
    /// </summary>
    static void WriteSession(Utf8JsonWriter w, BenchSessionText s)
    {
        w.WriteStartObject();
        w.WriteNumber("id", s.Id);
        w.WriteString("at", s.At);
        w.WriteString("handle", s.Handle);
        w.WritePropertyName("machine");
        w.WriteRawValue(s.Machine, skipInputValidation: true);
        w.WriteString("platform", s.Platform);
        w.WriteString("scenario", s.Scenario);
        w.WriteString("target", s.Target);
        w.WriteString("tier", s.Tier);
        w.WriteNumber("version", s.Version);
        w.WriteBoolean("legacy", s.Legacy);

        using var data = JsonDocument.Parse(s.Data);
        w.WritePropertyName("data");
        if (s.Legacy) WriteLegacyRows(w, data.RootElement);
        else WriteRuns(w, data.RootElement);

        w.WriteEndObject();
    }

    /// <summary>
    /// <c>{runs: [...]}</c>, each run with its <see cref="RunFields"/> and each group's own values (<c>avgFps</c>, <c>p99Ms</c>, ...) without its
    /// <c>stages</c>.
    /// </summary>
    static void WriteRuns(Utf8JsonWriter w, JsonElement data)
    {
        w.WriteStartObject();
        w.WriteStartArray("runs");
        foreach (var run in Array(data, "runs")) WriteRun(w, run);
        w.WriteEndArray();
        w.WriteEndObject();
    }

    /// <summary>
    /// One run cut as <see cref="WriteRuns"/> says; anything but an object is written as it is.
    /// </summary>
    static void WriteRun(Utf8JsonWriter w, JsonElement run)
    {
        if (run.ValueKind != JsonValueKind.Object)
        {
            run.WriteTo(w);
            return;
        }

        w.WriteStartObject();
        foreach (string field in RunFields)
        {
            if (run.TryGetProperty(field, out var value)) WriteProperty(w, field, value);
        }

        if (run.TryGetProperty("groups", out var groups)) WriteGroups(w, groups);
        w.WriteEndObject();
    }

    /// <summary>
    /// The run's groups, each with its values that are not objects or arrays.
    /// </summary>
    static void WriteGroups(Utf8JsonWriter w, JsonElement groups)
    {
        if (groups.ValueKind != JsonValueKind.Object)
        {
            WriteProperty(w, "groups", groups);
            return;
        }

        w.WriteStartObject("groups");
        foreach (var group in groups.EnumerateObject())
        {
            if (group.Value.ValueKind == JsonValueKind.Object) WriteScalars(w, group.Name, group.Value, _ => true);
            else group.WriteTo(w);
        }

        w.WriteEndObject();
    }

    /// <summary>
    /// <c>{rows: [...]}</c>: the old kit's results.csv rows without their per-stage columns (<c>cpu_gi_p50_ms</c>, <c>gpu_ui_p99_ms</c>, ...).
    /// </summary>
    static void WriteLegacyRows(Utf8JsonWriter w, JsonElement data)
    {
        w.WriteStartObject();
        w.WriteStartArray("rows");
        foreach (var row in Array(data, "rows"))
        {
            if (row.ValueKind == JsonValueKind.Object) WriteScalars(w, null, row, name => !IsStageColumn(name));
            else row.WriteTo(w);
        }

        w.WriteEndArray();
        w.WriteEndObject();
    }

    /// <summary>
    /// Whether a results.csv column is one stage's timing: <c>cpu_</c> or <c>gpu_</c>, the stage, then <c>_ms</c>.
    /// </summary>
    static bool IsStageColumn(string name)
    {
        return (name.StartsWith("cpu_", StringComparison.Ordinal) || name.StartsWith("gpu_", StringComparison.Ordinal))
            && name.EndsWith("_ms", StringComparison.Ordinal);
    }

    /// <summary>
    /// <paramref name="source"/>'s values that are not objects or arrays and whose names <paramref name="keep"/> accepts, as an object (a property
    /// <paramref name="name"/>, or an array item when null).
    /// </summary>
    static void WriteScalars(Utf8JsonWriter w, string? name, JsonElement source, Func<string, bool> keep)
    {
        if (name is null) w.WriteStartObject();
        else w.WriteStartObject(name);

        foreach (var p in source.EnumerateObject())
        {
            if (p.Value.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array) && keep(p.Name)) p.WriteTo(w);
        }

        w.WriteEndObject();
    }

    /// <summary>
    /// The items of the array property <paramref name="name"/> of <paramref name="e"/>; none when it is missing or not an array.
    /// </summary>
    static IEnumerable<JsonElement> Array(JsonElement e, string name)
    {
        bool isArray = e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array;
        return isArray ? e.GetProperty(name).EnumerateArray() : [];
    }

    /// <summary>
    /// Writes <paramref name="value"/> as the property <paramref name="name"/>.
    /// </summary>
    static void WriteProperty(Utf8JsonWriter w, string name, JsonElement value)
    {
        w.WritePropertyName(name);
        value.WriteTo(w);
    }
}
