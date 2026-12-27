using System.Collections.Concurrent;

namespace Meitou.Simulation.Replication;

/// <summary>
/// The two append-only tables a world's replication names things by (one pair for an epoch): the strings that repeat across characters (record ids)
/// and the animation clips (name, length, definition, looping, record id; a layer then costs an id, a time and a weight). The encoders add entries from any
/// thread; the global segment carries the entries to the clients, in id order, and a keyframe carries all of them. A replica reads them back by id.
/// </summary>
public sealed class WireTables
{
    #region Entries

    /// <summary>
    /// What an animation clip is apart from the time and weight a layer plays it at.
    /// </summary>
    internal readonly record struct ClipKey(string Name, float Length, int Definition, bool Loops, string? RecordId);

    /// <summary>
    /// The id of <c>null</c> in the string table; the empty string is always 1.
    /// </summary>
    internal const int NullString = 0;

    /// <summary>
    /// The strings by id (entry 0 is null).
    /// </summary>
    readonly List<string?> _strings = [null, ""];

    /// <summary>
    /// The ids of the strings that are in the table.
    /// </summary>
    readonly ConcurrentDictionary<string, int> _stringIds = new(StringComparer.Ordinal) { [""] = 1 };

    /// <summary>
    /// The clips by id.
    /// </summary>
    readonly List<ClipKey> _clips = [];

    /// <summary>
    /// The ids of the clips that are in the table.
    /// </summary>
    readonly ConcurrentDictionary<ClipKey, int> _clipIds = new();

    /// <summary>
    /// Held while an entry is added, so the lists and the ids agree.
    /// </summary>
    readonly Lock _gate = new();

    /// <summary>
    /// How many strings are defined (including null and the empty string).
    /// </summary>
    internal int StringCount
    {
        get { lock (_gate) return _strings.Count; }
    }

    /// <summary>
    /// How many clips are defined.
    /// </summary>
    internal int ClipCount
    {
        get { lock (_gate) return _clips.Count; }
    }

    #endregion

    #region Encoding side

    /// <summary>
    /// The id of <paramref name="value"/>, adding it when it is new (any thread).
    /// </summary>
    internal int StringId(string? value)
    {
        if (value is null) return NullString;
        if (_stringIds.TryGetValue(value, out int known)) return known;

        lock (_gate)
        {
            if (_stringIds.TryGetValue(value, out known)) return known;

            _strings.Add(value);
            return _stringIds[value] = _strings.Count - 1;
        }
    }

    /// <summary>
    /// The id of the clip a layer plays, adding it when it is new (any thread).
    /// </summary>
    internal int ClipId(in AnimationLayer layer)
    {
        var key = new ClipKey(layer.Name, layer.Length, layer.Definition, layer.Loops, layer.RecordId);
        if (_clipIds.TryGetValue(key, out int known)) return known;

        lock (_gate)
        {
            if (_clipIds.TryGetValue(key, out known)) return known;

            _clips.Add(key);
            return _clipIds[key] = _clips.Count - 1;
        }
    }

    /// <summary>
    /// Creates an isolated encoding copy containing all entries received so far (with reverse lookup maps populated so existing server string/clip IDs
    /// are reused verbatim without ever mutating this live table).
    /// </summary>
    internal WireTables CloneForEncoding()
    {
        lock (_gate)
        {
            var copy = new WireTables();
            for (int i = SeedStrings; i < _strings.Count; i++)
            {
                string? s = _strings[i];
                copy._strings.Add(s);
                if (s is not null) copy._stringIds.TryAdd(s, i);
            }

            for (int i = 0; i < _clips.Count; i++)
            {
                var clip = _clips[i];
                copy._clips.Add(clip);
                copy._clipIds.TryAdd(clip, i);
            }

            return copy;
        }
    }

    /// <summary>
    /// The counts a table starts with: null and the empty string, and no clips.
    /// </summary>
    internal const int SeedStrings = 2;

    /// <summary>
    /// Writes the entries from the given counts on: what the global segment starts with. A keyframe starts from the seed counts and tells the reader to
    /// begin its tables again.
    /// </summary>
    internal void WriteDefinitions(WireWriter w, bool keyframe, int stringsFrom, int clipsFrom, int stringsTo, int clipsTo)
    {
        lock (_gate)
        {
            w.WriteBit(keyframe);
            w.WriteVarUInt((ulong)stringsFrom);
            w.WriteVarUInt((ulong)(stringsTo - stringsFrom));
            for (int i = stringsFrom; i < stringsTo; i++) w.WriteString(_strings[i]);

            w.WriteVarUInt((ulong)clipsFrom);
            w.WriteVarUInt((ulong)(clipsTo - clipsFrom));
            for (int i = clipsFrom; i < clipsTo; i++) WriteClip(w, _clips[i]);
        }
    }

    /// <summary>
    /// Writes one clip.
    /// </summary>
    static void WriteClip(WireWriter w, ClipKey clip)
    {
        w.WriteString(clip.Name);
        w.WriteFloat(clip.Length);
        w.WriteVarInt(clip.Definition);
        w.WriteBit(clip.Loops);
        w.WriteString(clip.RecordId);
    }

    #endregion

    #region Reading side

    /// <summary>
    /// The string with id <paramref name="id"/> (null for 0); throws for an id the table does not have.
    /// </summary>
    internal string? StringAt(int id) =>
        (uint)id < (uint)_strings.Count ? _strings[id] : throw new WireException("The string table has no entry " + id + ".");

    /// <summary>
    /// The layer template of clip <paramref name="id"/> (time and weight 0).
    /// </summary>
    internal AnimationLayer ClipAt(int id)
    {
        if ((uint)id >= (uint)_clips.Count) throw new WireException("The clip table has no entry " + id + ".");

        var clip = _clips[id];
        return new AnimationLayer(clip.Name, 0, 0)
        {
            Length = clip.Length,
            Definition = clip.Definition,
            Loops = clip.Loops,
            RecordId = clip.RecordId,
        };
    }

    /// <summary>
    /// Reads entries <see cref="WriteDefinitions"/> wrote and adds them: a keyframe begins the tables again, a delta must start where they end.
    /// </summary>
    internal void ReadDefinitions(WireReader r)
    {
        if (r.ReadBit())
        {
            _strings.RemoveRange(SeedStrings, _strings.Count - SeedStrings);
            _clips.Clear();
        }

        CheckStart(r, _strings.Count);
        int strings = r.ReadCount(8);
        for (int i = 0; i < strings; i++) _strings.Add(r.ReadString() ?? throw new WireException("A string of the table is null."));

        CheckStart(r, _clips.Count);
        int clips = r.ReadCount(8);
        for (int i = 0; i < clips; i++) _clips.Add(ReadClip(r));
    }

    /// <summary>
    /// Reads one clip.
    /// </summary>
    static ClipKey ReadClip(WireReader r)
    {
        string name = r.ReadString() ?? "";
        float length = r.ReadFloat();
        int definition = (int)r.ReadVarInt();
        bool loops = r.ReadBit();
        return new ClipKey(name, length, definition, loops, r.ReadString());
    }

    /// <summary>
    /// Reads where a list of entries starts and checks it is where the list ends.
    /// </summary>
    static void CheckStart(WireReader r, int count)
    {
        int from = (int)r.ReadVarUInt();
        if (from != count) throw new WireException("The tables start at " + from + " but hold " + count + ".");
    }

    #endregion
}
