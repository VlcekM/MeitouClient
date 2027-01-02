using Meitou.Data.Fcs;
using Meitou.Data.Save;
using Meitou.Simulation.Dialogue;

namespace Meitou.Simulation.Saving;

/// <summary>
/// A squad's memory of characters on its PLATOON record (docs/formats/save.md "Squad memory", docs/game/dialogue.md "Squad memory"). The original's
/// keys (<c>FUN_1406789e0</c> writes, <c>FUN_140678cb0</c> reads, <b>Observed</b>), one set per remembered character <c>i</c> from 0: the
/// character's handle under <c>tags&lt;i&gt;</c> (the five handle ints), int <c>taglong&lt;i&gt;</c> and <c>tagshort&lt;i&gt;</c> (the tag bit
/// sets), float <c>tagtime&lt;i&gt;</c> (the last note). Meitou's time is game hours. The original keeps one entry for the whole player faction
/// under a key not seen; Meitou writes it as <c>meitou tags player long</c> / <c>short</c> / <c>time</c> and the squad's TEMP_ALLY flag for the
/// player as <c>meitou temp ally</c> (bool). The original knows an NPC only by the key of its squad and never finds an entry under a person's
/// handle, so its keys get one entry per squad; the persons Meitou tells apart are kept beside them under <see cref="OwnPrefix"/>. A character
/// without a handle in the save (not written) is left out; someone of the save not made yet keeps the handle it was read with.
/// </summary>
public static class MemorySave
{
    /// <summary>
    /// The original's PLATOON key prefixes of a remembered character: its handle, the long and short tag bit sets and the last note's time.
    /// </summary>
    public const string HandleKey = "tags", LongKey = "taglong", ShortKey = "tagshort", TimeKey = "tagtime";

    /// <summary>
    /// Meitou's PLATOON keys of the player faction's entry (long and short tags, time) and of the squad's TEMP_ALLY flag for the player.
    /// </summary>
    public const string PlayerLongKey = "meitou tags player long", PlayerShortKey = "meitou tags player short",
        PlayerTimeKey = "meitou tags player time",
        TempAllyKey = "meitou temp ally";

    /// <summary>
    /// What Meitou puts before the original's keys for the entries of single NPCs (<c>meitou tags0C</c>, <c>meitou taglong0</c>, ...).
    /// </summary>
    const string OwnPrefix = "meitou ";

    /// <summary>
    /// Writes <paramref name="data"/> over the platoon's keys (removing what was there; null or empty leaves none), every entry under its
    /// character's own handle.
    /// </summary>
    public static void Write(FcsRecord platoon, SquadMemoryData? data, Func<CharacterId, Hand?> handleOf) => Write(platoon, data, handleOf, _ => true);

    /// <summary>
    /// Writes <paramref name="data"/> over the platoon's keys (removing what was there; null or empty leaves none): an entry for each character of a
    /// played faction (<paramref name="played"/>) and each NPC squad as the original has them, and the NPCs one by one under Meitou's keys.
    /// </summary>
    public static void Write(FcsRecord platoon, SquadMemoryData? data, Func<CharacterId, Hand?> handleOf, Func<Hand, bool> played) =>
        Write(platoon, data, handleOf, played, filterAbsent: null);

    /// <summary>
    /// <see cref="Write(FcsRecord, SquadMemoryData?, Func{CharacterId, Hand?}, Func{Hand, bool})"/> with an optional filter for
    /// <see cref="SquadMemoryData.Absent"/> handles (e.g. clan-side visibility).
    /// </summary>
    internal static void Write(FcsRecord platoon, SquadMemoryData? data, Func<CharacterId, Hand?> handleOf, Func<Hand, bool> played,
        Func<Hand, Hand?>? filterAbsent)
    {
        Clear(platoon);
        if (data is null) return;

        var items = new List<SquadMemoryData.AbsentItem>();
        foreach (var item in data.Entries)
            if (handleOf(item.Who) is { } hand) items.Add(new(hand, item.Time, item.Long, item.Short));

        foreach (var item in data.Absent)
        {
            var hand = filterAbsent is null ? item.Who : filterAbsent(item.Who);
            if (hand is { IsNull: false } visible) items.Add(item with { Who = visible });
        }

        int n = 0;
        foreach (var known in items.GroupBy(i => played(i.Who) ? i.Who : SquadKey(i.Who))) WriteEntry(platoon, "", n++, Together(known.Key, known));

        n = 0;
        foreach (var item in items)
            if (!played(item.Who) && item.Who != SquadKey(item.Who)) WriteEntry(platoon, OwnPrefix, n++, item);

        if (data.Player is { } p)
        {
            platoon.Ints[PlayerLongKey] = unchecked((int)p.Long);
            platoon.Ints[PlayerShortKey] = unchecked((int)p.Short);
            platoon.Floats[PlayerTimeKey] = (float)p.Time;
        }

        if (data.TempAlly) platoon.Bools[TempAllyKey] = true;
    }

    /// <summary>
    /// The original's key for everybody of a character's squad (<c>FUN_140671840</c>): the handle without its slot and slot serial.
    /// </summary>
    static Hand SquadKey(Hand who) => who with { I = 0, S = 0 };

    /// <summary>
    /// One entry for what is remembered of several: every tag, the latest time (as the save's float).
    /// </summary>
    static SquadMemoryData.AbsentItem Together(Hand who, IEnumerable<SquadMemoryData.AbsentItem> items)
    {
        var all = new SquadMemoryData.AbsentItem(who, double.NegativeInfinity, 0, 0);
        foreach (var item in items)
            all = new(who, Math.Max(all.Time, (float)item.Time), all.Long | item.Long, all.Short | item.Short);

        return all;
    }

    /// <summary>
    /// Writes the <paramref name="n"/>-th entry of the platoon's list whose keys start with <paramref name="prefix"/>.
    /// </summary>
    static void WriteEntry(FcsRecord platoon, string prefix, int n, in SquadMemoryData.AbsentItem item)
    {
        item.Who.Write(platoon, prefix + HandleKey + n);
        platoon.Ints[prefix + LongKey + n] = unchecked((int)item.Long);
        platoon.Ints[prefix + ShortKey + n] = unchecked((int)item.Short);
        platoon.Floats[prefix + TimeKey + n] = (float)item.Time;
    }

    /// <summary>
    /// Reads the platoon's memory, resolving each remembered handle through <paramref name="idOf"/> (null: not in the world, left out); null when it
    /// holds none.
    /// </summary>
    public static SquadMemoryData? Read(FcsRecord platoon, Func<Hand, CharacterId?> idOf) => Read(platoon, idOf, _ => false);

    /// <summary>
    /// Reads the platoon's memory, resolving each remembered handle through <paramref name="idOf"/> (null: not in the world); one that does not
    /// resolve is kept as <see cref="SquadMemoryData.Absent"/> when <paramref name="inSave"/> says the save holds whom it names, else left out. Null
    /// when the platoon holds none.
    /// </summary>
    public static SquadMemoryData? Read(FcsRecord platoon, Func<Hand, CharacterId?> idOf, Func<Hand, bool> inSave)
    {
        SquadMemoryData? data = null;
        foreach (var item in ReadItems(platoon))
        {
            if (idOf(item.Who) is { } who) (data ??= new()).Entries.Add(new SquadMemoryData.Item(who, item.Time, item.Long, item.Short));
            else if (inSave(item.Who)) (data ??= new()).Absent.Add(item);
        }

        if (platoon.Ints.TryGetValue(PlayerLongKey, out int playerLong))
        {
            (data ??= new()).Player = new SquadMemoryData.Item(CharacterId.None, platoon.Floats.GetValueOrDefault(PlayerTimeKey),
                unchecked((uint)playerLong), unchecked((uint)platoon.Ints.GetValueOrDefault(PlayerShortKey)));
        }

        if (platoon.Bools.GetValueOrDefault(TempAllyKey)) (data ??= new()).TempAlly = true;
        return data;
    }

    /// <summary>
    /// The platoon's entries: those of the original's list, a squad's replaced by Meitou's of its single members while these still add up to it. The
    /// original keeps Meitou's keys on the record as they were, so after it changed the squad's entry they no longer count.
    /// </summary>
    static IEnumerable<SquadMemoryData.AbsentItem> ReadItems(FcsRecord platoon)
    {
        var persons = ReadList(platoon, OwnPrefix).ToLookup(p => SquadKey(p.Who));
        foreach (var item in ReadList(platoon, ""))
        {
            if (Together(item.Who, persons[item.Who]) != item)
            {
                yield return item;
                continue;
            }

            foreach (var person in persons[item.Who]) yield return person;
        }
    }

    /// <summary>
    /// The entries of the list whose keys start with <paramref name="prefix"/>, to the first missing long tag set as the original reads.
    /// </summary>
    static IEnumerable<SquadMemoryData.AbsentItem> ReadList(FcsRecord platoon, string prefix)
    {
        for (int i = 0; platoon.Ints.TryGetValue(prefix + LongKey + i, out int longTags); i++)
        {
            yield return new(Hand.Read(platoon, prefix + HandleKey + i), platoon.Floats.GetValueOrDefault(prefix + TimeKey + i),
                unchecked((uint)longTags), unchecked((uint)platoon.Ints.GetValueOrDefault(prefix + ShortKey + i)));
        }
    }

    /// <summary>
    /// Removes every memory key of a platoon record.
    /// </summary>
    static void Clear(FcsRecord platoon)
    {
        ClearList(platoon, "");
        ClearList(platoon, OwnPrefix);

        platoon.Ints.Remove(PlayerLongKey);
        platoon.Ints.Remove(PlayerShortKey);
        platoon.Floats.Remove(PlayerTimeKey);
        platoon.Bools.Remove(TempAllyKey);
    }

    /// <summary>
    /// Removes the list whose keys start with <paramref name="prefix"/>.
    /// </summary>
    static void ClearList(FcsRecord platoon, string prefix)
    {
        for (int i = 0; platoon.Ints.ContainsKey(prefix + LongKey + i) || platoon.Ints.ContainsKey(prefix + HandleKey + i + "I"); i++)
        {
            foreach (string part in new[] { "TYPE", "C", "CS", "I", "S" })
                platoon.Ints.Remove(prefix + HandleKey + i + part);

            platoon.Ints.Remove(prefix + LongKey + i);
            platoon.Ints.Remove(prefix + ShortKey + i);
            platoon.Floats.Remove(prefix + TimeKey + i);
        }
    }
}
