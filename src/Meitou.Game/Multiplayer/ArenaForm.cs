using System.Globalization;
using Meitou.Simulation.Progression;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// A single moderator operation, shared by the two arena layouts. Retain the original draw while a decision is being edited.
/// </summary>
sealed class ArenaForm(string action, string title, ArenaView original, params ArenaField[] fields)
{
    #region Presentation

    /// <summary>
    /// Maximum number of fields on a page.
    /// </summary>
    internal const int Rows = 5;

    /// <summary>
    /// Schedule entries always use UTC, just like the public board.
    /// </summary>
    const string Format = "yyyy-MM-dd HH:mm";

    /// <summary>
    /// Button caption that opened the form.
    /// </summary>
    internal string Title => title;

    /// <summary>
    /// Current edits in display order.
    /// </summary>
    internal ArenaField[] Fields => fields;

    /// <summary>
    /// Destructive decisions need a second click naming the affected entrant.
    /// </summary>
    internal bool Confirm => action is "remove" or "win" or "dq";

    /// <summary>
    /// The exact court and pair shown when opening a decision.
    /// </summary>
    internal ArenaPitView? Pair { get; private init; }

    /// <summary>
    /// Show times without requiring a Unix timestamp.
    /// </summary>
    static string Time(long seconds) => seconds == 0 ? "" : DateTimeOffset.FromUnixTimeSeconds(seconds).ToString(Format, CultureInfo.InvariantCulture);

    /// <summary>
    /// Offer only the current pair for a referee decision, or the full roster before seeding.
    /// </summary>
    internal static ArenaForm? Open(string key, string label, ArenaView v, ArenaPitView pit)
    {
        ArenaField Fighter(int index = 0)
        {
            int[] slots = key is "win" or "dq" ? [pit.First, pit.Second] : [.. Enumerable.Range(1, v.Roster.Length)];
            string[] names = [.. slots.Select(n => "#" + n + "   " + ArenaBoard.Display(v.Roster[n - 1]))];
            return new(Loc.Tr("Players"), index.ToString(), names);
        }

        return key switch
        {
            "create" => new(key, label, v, new(Loc.Tr("Name"), Loc.Tr("Tournament")),
                new(Loc.Tr("Max players") + "   2–64", "64"), new(Loc.Tr("Prize") + "   0–10 000 000", "0")),
            "rules" => Rules(label, v),
            "schedule" => new(key, label, v, new(Loc.Tr("Start") + "   UTC", Time(v.Start)),
                new(Loc.Tr("Registration closes") + "   UTC", Time(v.Deadline))),
            "npc" => new(key, label, v, new(Loc.Tr("Difficulty"), "0", ["NPC 1", "NPC 2", "NPC 3"]),
                new(Loc.Tr("Quantity") + "   1–" + (v.Capacity - v.Roster.Length), "1")),
            "swap" => new(key, label, v, Fighter(), Fighter(1)),
            "remove" => new(key, label, v, Fighter()),
            "win" or "dq" => new(key, label + "   /   " + ArenaBoard.Label(pit.Number), v, Fighter(), new(Loc.Tr("Reason"), "")) { Pair = pit },
            _ => null,
        };
    }

    /// <summary>
    /// Start with the actual tournament settings so changing one field preserves the others.
    /// </summary>
    static ArenaForm Rules(string label, ArenaView v)
    {
        int draw = v.Draw switch { "manual" => 2, "seeded" => 1, _ => 0 };
        return new("rules", label, v,
            new(Loc.Tr("Duration") + "   15–1800 s", v.Seconds.ToString()),
            new(Loc.Tr("Clan limit") + "   0–64", v.ClanLimit.ToString()),
            new(Loc.Tr("Combat"), v.Unarmed ? "1" : "0", [Loc.Tr("Melee"), Loc.Tr("Unarmed")]),
            new(Loc.Tr("Final"), v.BestOfThree ? "1" : "0", ["BO1", "BO3"]),
            new(Loc.Tr("Draw"), draw.ToString(), [Loc.Tr("Random"), Loc.Tr("Seeded"), Loc.Tr("Manual")]));
    }

    /// <summary>
    /// Explain non-obvious conventions next to the relevant fields.
    /// </summary>
    string Hint => action switch
    {
        "schedule" => Loc.Tr("YYYY-MM-DD HH:MM UTC / Leave blank to disable"),
        "rules" => Loc.Tr("Clan limit") + "   0 = " + Loc.Tr("Off"),
        "swap" => Loc.Tr("Draw") + "   /   " + Loc.Tr("Manual"),
        _ => "",
    };

    #endregion

    #region Submission

    /// <summary>
    /// Drop stale forms on phase changes, roster edits or a new pairing.
    /// </summary>
    internal bool Current(ArenaView v)
    {
        if (v.Phase != original.Phase || v.Name != original.Name) return false;
        bool roster = action is "swap" or "remove" or "win" or "dq" or "npc";
        if (roster && !v.Roster.SequenceEqual(original.Roster)) return false;

        return Pair == null || SamePair(original, v, Pair);
    }

    /// <summary>
    /// Another pit can complete a fight while this decision is open.
    /// </summary>
    internal static bool SamePair(ArenaView before, ArenaView now, ArenaPitView pair) =>
        before.Round == now.Round && before.LeftWins == now.LeftWins && before.RightWins == now.RightWins
        && now.Pits.Any(p => p.Number == pair.Number && p.First == pair.First && p.Second == pair.Second
            && (pair.First > 0 || p.Left == pair.Left && p.Right == pair.Right));

    /// <summary>
    /// Return the selected roster number from the original court.
    /// </summary>
    int Contestant()
    {
        if (Pair == null) return 0;

        return fields[0].Index == 0 ? Pair.First : Pair.Second;
    }

    /// <summary>
    /// Keep a useful hint visible even while the submit action is disabled.
    /// </summary>
    internal string Guidance(bool invalid)
    {
        if (!invalid) return Hint;

        return Hint.Length == 0 ? Loc.Tr("Check the fields") : Loc.Tr("Check the fields") + "   /   " + Hint;
    }

    /// <summary>
    /// Empty disables the timer. A missing deadline must not prevent a scheduled start.
    /// </summary>
    static long Timestamp(string text)
    {
        if (text.Length == 0) return 0;

        return DateTimeOffset.TryParseExact(text, Format, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date)
            && date > DateTimeOffset.UtcNow ? date.ToUnixTimeSeconds() : -1;
    }

    /// <summary>
    /// Validate all fields before dispatch. The server independently checks them against the live event.
    /// </summary>
    internal string? Command()
    {
        string a = fields[0].Value.Trim();
        string b = fields.Length > 1 ? fields[1].Value.Trim() : "";
        if (a.Any(char.IsControl) || b.Any(char.IsControl)) return null;

        int slot = fields[0].Index + 1;
        switch (action)
        {
            case "create" when a.Length is > 0 and <= 48 && fields[1].Within(2, 64) && fields[2].Within(0, 10000000):
                return "create " + fields[1].Number + " " + fields[2].Number + " " + a;
            case "rules" when fields[0].Within(15, 1800) && fields[1].Within(0, 64):
                string draw = fields[4].Index switch { 2 => "manual", 1 => "seeded", _ => "random" };
                return "rules " + fields[0].Number + " " + fields[1].Number + (fields[2].Index == 1 ? " unarmed " : " melee ")
                    + (fields[3].Index == 1 ? "3 " : "1 ") + draw;
            case "schedule":
                long start = Timestamp(a), deadline = Timestamp(b);
                return deadline >= 0 && deadline <= start ? "schedule " + start + " " + deadline : null;
            case "npc" when fields[1].Within(1, original.Capacity - original.Roster.Length):
                return "npc " + slot + " " + fields[1].Number;
            case "swap" when fields[0].Index != fields[1].Index:
                return "swap " + slot + " " + (fields[1].Index + 1);
            case "remove":
                return "remove " + slot;
            case "win" or "dq" when b.Length is > 0 and <= 100:
                return action + " " + Contestant() + " " + b;
            default:
                return null;
        }
    }

    #endregion
}

/// <summary>
/// A text input or a circular selector. Only labels appear in the UI, never the underlying command arguments.
/// </summary>
sealed class ArenaField(string label, string value, string[]? options = null)
{
    /// <summary>
    /// Localized field caption.
    /// </summary>
    internal string Label => label;

    /// <summary>
    /// Preset values, or null for a free edit.
    /// </summary>
    internal string[]? Options => options;

    /// <summary>
    /// Current input or selected index.
    /// </summary>
    internal string Value { get; set; } = value;

    /// <summary>
    /// Parsed non-negative integer, or an invalid sentinel.
    /// </summary>
    internal int Number => int.TryParse(Value, out int n) ? n : -1;

    /// <summary>
    /// Index for a selector, zero for plain edits.
    /// </summary>
    internal int Index => options == null ? 0 : Number;

    /// <summary>
    /// Null identifies a free text input.
    /// </summary>
    internal string? Choice => options?[Index];

    /// <summary>
    /// Both ends of the permitted range are inclusive.
    /// </summary>
    internal bool Within(int min, int max) => Number >= min && Number <= max;

    /// <summary>
    /// Cycle through the available choices in either direction.
    /// </summary>
    internal void Step(int delta)
    {
        if (options != null) Value = ((Index + delta + options.Length) % options.Length).ToString();
    }
}
