using System.Globalization;
using System.Text;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Simulation;
using Meitou.Simulation.Editing;
using Meitou.Simulation.Population;
using Meitou.Simulation.Scripting;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// RCON's commands on who a character is (docs/dedicated-server.md "RCON"): the name, an animal's age and the look. A look is changed as the debug
/// menu's Edit characters window changes it (<see cref="EditCharacter.AnyCharacter"/>): limited to the race's ranges and to playable races. Always
/// called on the frame thread.
/// </summary>
/// <param name="scope">The loaded world and its data; null while none is.</param>
sealed class RconLooks(Func<(World World, PopulationData Data)?> scope)
{
    #region Dispatch

    /// <summary>
    /// Help lines for these commands, in display order.
    /// </summary>
    public static readonly (string Name, string Usage, string Summary)[] HelpEntries =
    [
        ("rename", "rename <who> <new name...>", "rename one character or animal (at most 30 characters)"),
        ("age", "age <who> [0-1.5]", "show or set animals' age (1 is adult)"),
        ("looks", "looks <who> [filter]", "list a character's appearance values, or those whose key holds the filter"),
        ("appearance", "appearance <who> set <key> <value> [...] | copy <c:slot.gen> | race <name> | sex male|female",
            "change characters' looks: single values, all of another character's, the race or the sex"),
    ];

    /// <summary>
    /// Runs <paramref name="cmd"/> when it is one of these: false for any other command.
    /// </summary>
    public bool TryRun(string cmd, List<string> args, out string reply)
    {
        reply = "";
        if (!Array.Exists(HelpEntries, e => e.Name == cmd)) return false;

        reply = scope() is var (world, data) ? Run(world, data, cmd, args) : "error: no world is loaded";
        return true;
    }

    /// <summary>
    /// The command <paramref name="cmd"/> on the characters its arguments name.
    /// </summary>
    static string Run(World world, PopulationData data, string cmd, List<string> args)
    {
        if (!RconTargets.Characters(world, args, living: null, out _, out var ids, out string error)) return $"error: {error}";

        return cmd switch
        {
            "rename" => Rename(world, ids, string.Join(' ', args).Trim()),
            "age" => Age(world, ids, args),
            "looks" => Looks(world, data, ids, string.Join(' ', args)),
            _ => Appearance(world, data, ids, args),
        };
    }

    #endregion

    #region Name and age

    /// <summary>
    /// The <c>rename</c> command.
    /// </summary>
    static string Rename(World world, List<CharacterId> ids, string name)
    {
        if (name.Length == 0) return Usage("rename");
        if (ids.Count != 1) return "error: rename one character at a time";
        if (PlayerNames.ScriptError(world, name) is { } refused) return $"error: {refused}";

        var cold = world.Characters.Cold(ids[0].Slot)!;
        string old = cold.Name;
        world.ApplyOperatorCommands([new ScriptRename(ids[0], name) { Tick = world.Tick }]);
        return $"renamed {old} to {cold.Name}";
    }

    /// <summary>
    /// The <c>age</c> command.
    /// </summary>
    static string Age(World world, List<CharacterId> ids, List<string> args)
    {
        float age = 0;
        bool set = args.Count == 1;
        if (args.Count > 1 || (set && (!RconTargets.Number(args[0], out age) || age is < 0 or > 1.5f))) return Usage("age");

        var table = world.Characters;
        var animals = ids.Where(id => table.Cold(id.Slot) is { Animal: not null, Stats: not null, Medical: not null }).ToList();
        if (animals.Count == 0) return "error: no animal among them";

        if (set) world.ApplyOperatorCommands([new DebugAnimalAge(animals, age) { Tick = world.Tick }]);
        return string.Join('\n', animals.Select(id => string.Create(CultureInfo.InvariantCulture,
            $"{table.Cold(id.Slot)!.Name}: age {table.Cold(id.Slot)!.Age:0.##}")));
    }

    #endregion

    #region Appearance

    /// <summary>
    /// The <c>looks</c> command.
    /// </summary>
    static string Looks(World world, PopulationData data, List<CharacterId> ids, string filter)
    {
        if (ids.Count != 1) return "error: name one character";
        if (Current(world, ids[0]) is not { } record) return "error: that character has no editable look (animals have none)";

        var sb = new StringBuilder();
        var race = CharacterDraft.RaceOf(data.Db, record);
        if (race is not null) sb.AppendLine($"race = {race.Name}");

        foreach (string key in Keys(record).Where(k => k.Contains(filter, StringComparison.OrdinalIgnoreCase)))
            sb.AppendLine($"{key} = {Value(data, record, key)}");

        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// The <c>appearance</c> command: every look is built first, so a refused one changes nobody.
    /// </summary>
    static string Appearance(World world, PopulationData data, List<CharacterId> ids, List<string> args)
    {
        if (args.Count < 2) return Usage("appearance");

        var edits = new List<(CharacterId Id, FcsRecord Look)>(ids.Count);
        foreach (var id in ids)
        {
            string name = RconTargets.Name(world, id);
            if (Current(world, id) is not { } current) return $"error: {name} has no editable look (animals have none)";
            if (!TryEdited(world, data, current, args, out var look, out string error)) return error;

            edits.Add((id, look));
        }

        var commands = edits.Select(e => (SimCommand)new EditCharacter(e.Id, e.Look, RconTargets.Name(world, e.Id), EditKind.Recruit)
        {
            AnyCharacter = true,
            Tick = world.Tick,
        });
        world.ApplyOperatorCommands([.. commands]);
        return string.Join('\n', edits.Select(e => Outcome(world, data, e.Id, args)));
    }

    /// <summary>
    /// The look <paramref name="current"/> becomes under the <c>appearance</c> arguments; false with the reply when they are refused.
    /// </summary>
    static bool TryEdited(World world, PopulationData data, FcsRecord current, List<string> args, out FcsRecord look, out string error)
    {
        look = CharacterDraft.Copy(current);
        error = "";
        string value = string.Join(' ', args.Skip(1));
        switch (args[0].ToLowerInvariant())
        {
            case "set" when args.Count % 2 == 1:
                return TrySet(data, look, args, out error);
            case "copy" when args.Count == 2:
                if (!TrySource(world, value, out var source)) error = $"error: no character with an editable look '{value}'";
                else look = CharacterDraft.Copy(source);
                break;
            case "race":
                return TryRace(data, look, value, out error);
            case "sex" when value.ToLowerInvariant() is "male" or "female":
                look.Bools["sex female"] = value.Equals("female", StringComparison.OrdinalIgnoreCase);
                break;
            default:
                error = Usage("appearance");
                break;
        }

        return error.Length == 0;
    }

    /// <summary>
    /// <c>appearance set</c>: pairs of an existing key and a value of its kind.
    /// </summary>
    static bool TrySet(PopulationData data, FcsRecord look, List<string> args, out string error)
    {
        error = "";
        for (int i = 1; i + 1 < args.Count; i += 2)
        {
            string typed = args[i], value = args[i + 1];
            if (Keys(look).FirstOrDefault(k => k.Equals(typed, StringComparison.OrdinalIgnoreCase)) is not { } key)
            {
                error = $"error: no appearance key '{typed}' (see 'looks')";
                return false;
            }

            if (!TryStore(data, look, key, value))
            {
                error = $"error: '{value}' is no value for {key}";
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Stores <paramref name="value"/> under <paramref name="key"/> in the key's own kind.
    /// </summary>
    static bool TryStore(PopulationData data, FcsRecord look, string key, string value)
    {
        if (look.Floats.ContainsKey(key))
        {
            if (!RconTargets.Number(value, out float number)) return false;

            look.Floats[key] = number;
        }
        else if (look.Ints.ContainsKey(key))
        {
            if (!int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int number)) return false;

            look.Ints[key] = number;
        }
        else if (look.Bools.ContainsKey(key))
        {
            if (!bool.TryParse(value, out bool flag)) return false;

            look.Bools[key] = flag;
        }
        else
        {
            if (Picked(data, look, key, value) is not { } picked) return false;

            look.Strings[key] = picked;
        }

        return true;
    }

    /// <summary>
    /// The record id a string key takes for <paramref name="value"/>: a head, hair or beard of the race by name or id, "none" for no hair or beard.
    /// Null for none the race offers; another string key takes the value as typed.
    /// </summary>
    static string? Picked(PopulationData data, FcsRecord look, string key, string value)
    {
        string? list = key switch
        {
            "head" => look.Bools.TryGetValue("sex female", out bool female) && female ? "heads female" : "heads male",
            "hair style" or "beard" => "hairs",
            _ => null,
        };
        if (list is null) return value;
        if (key != "head" && value.Equals("none", StringComparison.OrdinalIgnoreCase)) return "";

        return CharacterDraft.RaceOf(data.Db, look)?.GetReferences(list)
            .Select(r => data.Db.Find(r.TargetStringId))
            .FirstOrDefault(r => r is not null && (r.StringId == value || r.Name.Equals(value, StringComparison.OrdinalIgnoreCase)))?.StringId;
    }

    /// <summary>
    /// <c>appearance race</c>: a playable race by name or record id.
    /// </summary>
    static bool TryRace(PopulationData data, FcsRecord look, string value, out string error)
    {
        var races = PlayableRaces.Of(data.Db).SelectMany(g => g.Races).ToList();
        var race = races.FirstOrDefault(r => r.StringId == value || r.Name.Equals(value, StringComparison.OrdinalIgnoreCase));
        if (race is null)
        {
            error = $"error: no playable race '{value}' (playable: {string.Join(", ", races.Select(r => r.Name))})";
            return false;
        }

        look.References["race"] = [new FcsReference(race.StringId, 0, 0, 0)];
        error = "";
        return true;
    }

    /// <summary>
    /// The look of the character <paramref name="text"/> names by id.
    /// </summary>
    static bool TrySource(World world, string text, out FcsRecord look)
    {
        look = null!;
        if (!DevTools.Agents.AgentOrders.TryParseCharacter(text, out var id) || !world.Characters.IsAlive(id)) return false;
        if (Current(world, id) is not { } record) return false;

        look = record;
        return true;
    }

    /// <summary>
    /// The CHARACTER_APPEARANCE <paramref name="id"/> looks by now; null for an animal or a character built without one.
    /// </summary>
    static FcsRecord? Current(World world, CharacterId id) =>
        world.Characters.Cold(id.Slot) is { Animal: null, Appearance: { Animal: null } look }
            ? look.Loadout?.Appearance.Record ?? look.Body?.Record
            : null;

    /// <summary>
    /// What one character's look holds after the edit: for <c>set</c> the values as the race's limits left them.
    /// </summary>
    static string Outcome(World world, PopulationData data, CharacterId id, List<string> args)
    {
        string name = RconTargets.Name(world, id);
        if (Current(world, id) is not { } record) return $"{name}: look unavailable";
        if (!args[0].Equals("set", StringComparison.OrdinalIgnoreCase)) return $"{name}: {args[0].ToLowerInvariant()} applied";

        var set = args.Skip(1).Where((_, i) => i % 2 == 0);
        var values = set.Select(typed => Keys(record).FirstOrDefault(k => k.Equals(typed, StringComparison.OrdinalIgnoreCase)) ?? typed)
            .Select(key => $"{key} = {Value(data, record, key)}");
        return $"{name}: {string.Join(", ", values)}";
    }

    /// <summary>
    /// The keys <c>appearance set</c> takes, in the record's order.
    /// </summary>
    static IEnumerable<string> Keys(FcsRecord record) => [.. record.Bools.Keys, .. record.Floats.Keys, .. record.Ints.Keys, .. record.Strings.Keys];

    /// <summary>
    /// A value as <c>looks</c> prints it: a record id with its name.
    /// </summary>
    static string Value(PopulationData data, FcsRecord record, string key)
    {
        if (record.Floats.TryGetValue(key, out float number)) return number.ToString("0.###", CultureInfo.InvariantCulture);
        if (record.Ints.TryGetValue(key, out int whole)) return whole.ToString(CultureInfo.InvariantCulture);
        if (record.Bools.TryGetValue(key, out bool flag)) return flag ? "true" : "false";

        string text = record.Strings.GetValueOrDefault(key) ?? "";
        if (text.Length == 0) return "none";

        return data.Db.Find(text) is { } named ? named.Name : text;
    }

    #endregion

    #region Helpers

    /// <summary>
    /// The usage line of the command <paramref name="name"/>.
    /// </summary>
    static string Usage(string name) => $"usage: {Array.Find(HelpEntries, e => e.Name == name).Usage}";

    #endregion
}
