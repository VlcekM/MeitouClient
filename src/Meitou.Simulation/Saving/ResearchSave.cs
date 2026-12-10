using System.Globalization;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Simulation.Construction;

namespace Meitou.Simulation.Saving;

/// <summary>
/// The player's research in <c>quick.save</c> (docs/formats/save.md "Research"; writer <c>FUN_1408310b0</c>, reader <c>FUN_1408360f0</c>): the
/// RESEARCH record holds the floats <c>num finished</c> and <c>num currents</c>, the strings <c>finished&lt;k&gt;</c> (finished ids in order),
/// <c>current&lt;k&gt;</c> with the floats <c>current prog&lt;k&gt;</c> (the queue and its seconds) and <c>paid&lt;k&gt;</c> (the ids already paid
/// for). <b>Verified</b>: the five sample saves hold <c>num finished</c> 1, <c>finished0</c> <c>5359-gamedata.base</c> and <c>num currents</c> 0; the
/// rest <b>Observed</b> by code. The progress of research taken off the queue is not saved (as the original).
/// </summary>
public static class ResearchSave
{
    /// <summary>
    /// The key of entry <paramref name="k"/> under <paramref name="prefix"/>.
    /// </summary>
    static string K(string prefix, int k) => prefix + k.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// The ids under <paramref name="prefix"/> from entry 0 on, until one is missing (none for no record).
    /// </summary>
    static List<string> List(FcsRecord? record, string prefix)
    {
        var ids = new List<string>();
        if (record is null) return ids;

        for (int k = 0; record.Strings.TryGetValue(K(prefix, k), out var id); k++) ids.Add(id);
        return ids;
    }

    /// <summary>
    /// The finished research ids a RESEARCH record lists (none for a null record).
    /// </summary>
    public static List<string> Read(FcsRecord? record) => List(record, "finished");

    /// <summary>
    /// The save id of repetition <paramref name="repetition"/> (0: the base id, j &gt;= 1: <c>&lt;id&gt;.&lt;j+1&gt;</c>, as <c>FUN_140834b70</c>).
    /// </summary>
    static string CopyId(string id, int repetition) =>
        repetition < 1 ? id : id + "." + (repetition + 1).ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Whether <paramref name="id"/> is a repeatable research (<c>repeats &gt; 1</c>) in <paramref name="db"/>.
    /// </summary>
    static bool IsRepeatable(GameDatabase db, string id) =>
        db.Find(id) is { Type: FcsRecordType.Research } r && r.GetInt("repeats") > 1;

    /// <summary>
    /// Parses an original-game repetition copy id (<c>&lt;base&gt;.&lt;n&gt;</c>, n &gt;= 2) back to its base RESEARCH id and 0-based repetition
    /// index; leaves existing RESEARCH records (including <c>.TECH.1</c> blueprints) and unknown ids as-is.
    /// </summary>
    static bool TryParseCopy(GameDatabase db, string id, out string baseId, out int repetition)
    {
        baseId = id;
        repetition = 0;
        if (db.Find(id) is { Type: FcsRecordType.Research }) return false;

        int dot = id.LastIndexOf('.');
        if (dot <= 0 || dot == id.Length - 1) return false;
        if (!int.TryParse(id.AsSpan(dot + 1), NumberStyles.None, CultureInfo.InvariantCulture, out int number) || number < 2) return false;

        string prefix = id[..dot];
        if (db.Find(prefix) is not { Type: FcsRecordType.Research } record || record.GetInt("repeats") < number) return false;

        baseId = prefix;
        repetition = number - 1;
        return true;
    }

    /// <summary>
    /// Normalises a saved research id (mapping <c>&lt;base&gt;.&lt;n&gt;</c> copies to <c>&lt;base&gt;</c>) and returns the base id.
    /// </summary>
    static string BaseId(GameDatabase db, string id)
    {
        TryParseCopy(db, id, out string baseId, out _);
        return baseId;
    }

    /// <summary>
    /// Loads the record's research into the world, mapping original-game repetition copy ids (<c>&lt;id&gt;.&lt;j+1&gt;</c>) back to their base
    /// RESEARCH id (while still accepting Meitou's older repeated base ids).
    /// </summary>
    public static void Load(FcsRecord? record, ResearchState research, GameDatabase db)
    {
        var queued = new List<(string Id, float Seconds)>();
        int n = record is not null && record.Floats.TryGetValue("num currents", out float c) ? (int)c : 0;
        for (int k = 0; record is not null && k < n && record.Strings.TryGetValue(K("current", k), out var raw); k++)
            queued.Add((raw, record.Floats.GetValueOrDefault(K("current prog", k))));

        Load(new ResearchLists(Read(record), queued, List(record, "paid")), research, db);
    }

    /// <summary>
    /// A research state as the lists a save holds: the finished ids, the queue with its seconds and the paid ids, each in the original's ids (a
    /// repeated research's repetition j under <c>&lt;id&gt;.&lt;j+1&gt;</c>).
    /// </summary>
    public readonly record struct ResearchLists(List<string> Finished, List<(string Id, float Seconds)> Queue, List<string> Paid)
    {
        /// <summary>
        /// Whether the research holds nothing to save.
        /// </summary>
        public bool IsEmpty => Finished.Count == 0 && Queue.Count == 0 && Paid.Count == 0;
    }

    /// <summary>
    /// The lists <paramref name="research"/> saves as (<see cref="Write(FcsRecord?, ResearchState, GameDatabase?)"/> writes them into a record).
    /// </summary>
    public static ResearchLists ListsOf(ResearchState research, GameDatabase? db)
    {
        var queue = research.Queue.Select(item => (CopyId(item.Id, research.Times(item.Id)), item.Seconds)).ToList();
        return new ResearchLists(FinishedIds(research), queue, PaidIds(research, db));
    }

    /// <summary>
    /// Puts <paramref name="saved"/> into the research, mapping original-game repetition copy ids (<c>&lt;id&gt;.&lt;j+1&gt;</c>) back to their
    /// base RESEARCH id (while still accepting Meitou's older repeated base ids).
    /// </summary>
    public static void Load(ResearchLists saved, ResearchState research, GameDatabase db)
    {
        var finished = new List<string>();
        var finishedCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var raw in saved.Finished)
        {
            string id = BaseId(db, raw);
            int cap = db.Find(id) is { Type: FcsRecordType.Research } r ? Math.Max(1, r.GetInt("repeats")) : 1;
            int count = finishedCounts.GetValueOrDefault(id);
            if (count >= cap) continue;

            finishedCounts[id] = count + 1;
            finished.Add(id);
        }

        var queued = saved.Queue.Select(q => (Id: BaseId(db, q.Id), q.Seconds)).ToList();
        var paid = new List<string>();
        foreach (var raw in saved.Paid)
        {
            TryParseCopy(db, raw, out string id, out int repetition);
            if (IsRepeatable(db, id))
            {
                if (repetition == finishedCounts.GetValueOrDefault(id)) paid.Add(id);
            }
            else paid.Add(raw);
        }

        foreach (var (id, _) in queued)
            if (!paid.Contains(id, StringComparer.Ordinal)) paid.Add(id);

        research.Set(db, finished, queued, paid, []);
    }

    /// <summary>
    /// Writes <paramref name="ids"/> under <paramref name="prefix"/>, the old entries removed first.
    /// </summary>
    static void Replace(FcsRecord record, string prefix, IReadOnlyList<string> ids)
    {
        for (int k = 0; record.Strings.ContainsKey(K(prefix, k)); k++)
            record.Strings.Remove(K(prefix, k));

        for (int k = 0; k < ids.Count; k++)
            record.Strings[K(prefix, k)] = ids[k];
    }

    /// <summary>
    /// Writes the research into the record, replacing what it listed; a record that already says the same is left as it is.
    /// </summary>
    public static void Write(FcsRecord? record, ResearchState research) => Write(record, research, db: null);

    /// <summary>
    /// Writes the research into the record using the original's repetition copy ids (<c>&lt;id&gt;.&lt;j+1&gt;</c> for repetition j &gt;= 1),
    /// replacing what it listed; a record that already says the same is left as it is.
    /// </summary>
    public static void Write(FcsRecord? record, ResearchState research, GameDatabase? db)
    {
        if (record is null) return;

        var finished = FinishedIds(research);
        var paid = PaidIds(research, db);
        bool same = Read(record).SequenceEqual(finished, StringComparer.Ordinal)
            && record.Floats.TryGetValue("num finished", out float n) && n == finished.Count
            && research.Queue.Count == 0
            && (int)record.Floats.GetValueOrDefault("num currents") == 0
            && List(record, "paid").SequenceEqual(paid, StringComparer.Ordinal);
        if (same) return;

        Replace(record, "finished", finished);
        record.Floats["num finished"] = finished.Count;
        for (int k = 0; record.Strings.ContainsKey(K("current", k)); k++)
        {
            record.Strings.Remove(K("current", k));
            record.Floats.Remove(K("current prog", k));
        }

        for (int k = 0; k < research.Queue.Count; k++)
        {
            var item = research.Queue[k];
            record.Strings[K("current", k)] = CopyId(item.Id, research.Times(item.Id));
            record.Floats[K("current prog", k)] = item.Seconds;
        }

        record.Floats["num currents"] = research.Queue.Count;
        Replace(record, "paid", paid);
    }

    /// <summary>
    /// The <c>finished&lt;k&gt;</c> ids to write: repeated completions of an id become <c>&lt;id&gt;</c>, <c>&lt;id&gt;.2</c>, ... in order.
    /// </summary>
    static List<string> FinishedIds(ResearchState research)
    {
        var ids = new List<string>(research.Completed.Count);
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var id in research.Completed)
        {
            int repetition = seen.GetValueOrDefault(id);
            seen[id] = repetition + 1;
            ids.Add(CopyId(id, repetition));
        }

        return ids;
    }

    /// <summary>
    /// The <c>paid&lt;k&gt;</c> ids to write: a repeatable research's next repetition uses its copy id <c>&lt;id&gt;.&lt;times+1&gt;</c>.
    /// </summary>
    static List<string> PaidIds(ResearchState research, GameDatabase? db)
    {
        var ids = new List<string>(research.Paid.Count);
        foreach (var id in research.Paid)
            ids.Add(db is not null && IsRepeatable(db, id) ? CopyId(id, research.Times(id)) : id);

        return ids;
    }
}
