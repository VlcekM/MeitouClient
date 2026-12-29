using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Meitou.Simulation;

namespace Meitou.Game.Host;

/// <summary>
/// Anonymous combat data of a dedicated server (<c>--combat-data</c>; docs/dedicated-server.md "Combat data"): the numbers its characters and clans
/// go by, the clock and the file, shared by the worlds one run loads. Each world records through a <see cref="CombatRecorder"/>.
/// </summary>
sealed class CombatData : IDisposable
{
    /// <summary>
    /// A side of an event: a player's character and its clan by number, an NPC (<see cref="Npc"/>), or nobody known (<see cref="Nobody"/>).
    /// </summary>
    internal readonly record struct Party(int Person, int Clan)
    {
        /// <summary>
        /// Nobody known: both columns stay empty.
        /// </summary>
        internal static readonly Party Nobody = new(-1, -1);

        /// <summary>
        /// Any NPC or animal: 0 in both columns.
        /// </summary>
        internal static readonly Party Npc = new(0, 0);

        /// <summary>
        /// Whether this is a player's character.
        /// </summary>
        internal bool IsPlayer => Person > 0;
    }

    /// <summary>
    /// One row: the players of each side nearby (-1 not counted), and the item record and units of goods taken.
    /// </summary>
    internal readonly record struct Row(double Seconds, string Event, Party Attacker, Party Victim, Vector3 Position,
        int AttackerGroup = -1, int VictimGroup = -1, string Item = "", int Units = -1);

    /// <summary>
    /// Real time since the server started recording.
    /// </summary>
    readonly long _started = Stopwatch.GetTimestamp();

    /// <summary>
    /// Clans by their place in the faction list.
    /// </summary>
    readonly Dictionary<int, int> _clans = [];

    /// <summary>
    /// The highest character number given.
    /// </summary>
    int _lastPerson;

    /// <summary>
    /// Where the rows go.
    /// </summary>
    readonly CombatDataFile _file;

    /// <summary>
    /// Records to <paramref name="file"/>, which this closes.
    /// </summary>
    internal CombatData(CombatDataFile file)
    {
        _file = file;
        Console.WriteLine($"combat    recording anonymous combat data to {file.Path}");
    }

    /// <summary>
    /// Real seconds since the start of the recording.
    /// </summary>
    internal double Seconds => Stopwatch.GetElapsedTime(_started).TotalSeconds;

    /// <summary>
    /// The recorder of every world built from now on, after the standard systems.
    /// </summary>
    internal SystemFactory System => new("meitou", "combat data", SystemAnchor.End, _ => new CombatRecorder(this));

    /// <summary>
    /// The number of a character its world has not seen before.
    /// </summary>
    internal int NewPerson() => ++_lastPerson;

    /// <summary>
    /// The number of the clan at <paramref name="faction"/> in the faction list, given in order of appearance.
    /// </summary>
    internal int Clan(int faction)
    {
        if (_clans.TryGetValue(faction, out int known)) return known;

        return _clans[faction] = _clans.Count + 1;
    }

    /// <summary>
    /// Queues a row. Positions are whole world units and times tenths of a second.
    /// </summary>
    internal void Write(in Row row)
    {
        string text = string.Create(CultureInfo.InvariantCulture,
            $"{row.Seconds:0.0},{row.Event},{Cell(row.Attacker.Person)},{Cell(row.Attacker.Clan)},{Cell(row.Victim.Person)},{Cell(row.Victim.Clan)}");
        text += string.Create(CultureInfo.InvariantCulture,
            $",{row.Position.X:0},{row.Position.Z:0},{Cell(row.AttackerGroup)},{Cell(row.VictimGroup)},{Quoted(row.Item)},{Cell(row.Units)}");
        _file.Add(text);
    }

    /// <summary>
    /// Writes what is queued.
    /// </summary>
    public void Dispose() => _file.Dispose();

    /// <summary>
    /// A number, or nothing for -1.
    /// </summary>
    static string Cell(int value) => value < 0 ? "" : value.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// A record id as one CSV cell: a mod's file name in it may hold a comma, a quote or letters beyond ASCII (written as "?").
    /// </summary>
    static string Quoted(string text)
    {
        if (text.AsSpan().ContainsAnyExceptInRange(' ', '~')) text = string.Concat(text.Select(c => c is >= ' ' and <= '~' ? c : '?'));
        return text.AsSpan().ContainsAny(',', '"') ? "\"" + text.Replace("\"", "\"\"") + "\"" : text;
    }
}
