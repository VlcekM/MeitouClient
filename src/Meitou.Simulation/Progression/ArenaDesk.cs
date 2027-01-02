namespace Meitou.Simulation.Progression;

/// <summary>
/// Shared tournament setup for the server console, web dashboard and in-game administrators.
/// </summary>
static class ArenaDesk
{
    /// <summary>
    /// Only an inactive tournament can be replaced. A locked bracket never accepts new entries or rule changes.
    /// </summary>
    internal static void Configure(ArenaBook book, string[] words, long now)
    {
        var series = book.Event;
        if (words is ["create", var size, var cats, .. var title] && series.Phase == "closed" && title.Length > 0
            && int.TryParse(size, out int limit) && limit is >= 2 and <= 64
            && int.TryParse(cats, out int prize) && prize is >= 0 and <= 10000000)
        {
            string name = string.Join(' ', title);
            if (name.Length <= 48 && !name.Any(char.IsControl)) book.Event = new() { Name = name, Capacity = limit, Prize = prize, Phase = "open" };
            return;
        }

        if (series.Phase != "open") return;
        switch (words)
        {
            case ["start"]:
                series.Begin(book);
                break;
            case ["schedule", var first, var last] when long.TryParse(first, out long start) && long.TryParse(last, out long deadline)
                && start >= 0 && start <= 253402300799 && deadline >= 0 && deadline <= start:
                series.Start = start;
                series.Deadline = deadline;
                break;
            case ["draw", "manual" or "random" or "seeded"]:
                series.Draw = words[1];
                break;
            case ["rules", ..]:
                Rules(series, words);
                break;
            case ["npc", var difficulty, var count] when series.Accepting(now) && int.TryParse(difficulty, out int level)
                && level is >= 1 and <= 3 && int.TryParse(count, out int amount) && amount > 0 && amount <= series.Capacity - series.Roster.Count:
                for (int i = 0; i < amount; i++) series.Roster.Add(House(book, level));
                break;
            case ["remove", var number] when RosterIndex(series, number, out int remove):
                series.Roster.RemoveAt(remove);
                break;
            case ["swap", var a, var b] when RosterIndex(series, a, out int left) && RosterIndex(series, b, out int right):
                var roster = series.Roster;
                (roster[left], roster[right]) = (roster[right], roster[left]);
                series.Draw = "manual";
                break;
        }
    }

    /// <summary>
    /// Reject invalid fields as a unit, including a new clan cap that disqualifies an existing entrant.
    /// </summary>
    static void Rules(ArenaSeries series, string[] words)
    {
        if (words is not ["rules", var time, var cap, "melee" or "unarmed", "1" or "3"]) return;
        if (!int.TryParse(time, out int seconds) || seconds is < 15 or > 1800) return;
        if (!int.TryParse(cap, out int limit) || limit is < 0 or > 64) return;
        if (limit > 0 && series.Roster.Where(e => e.House == 0).GroupBy(e => e.Clan).Any(g => g.Count() > limit)) return;

        series.Seconds = seconds;
        series.ClanLimit = limit;
        series.Unarmed = words[3] == "unarmed";
        series.BestOfThree = words[4] == "3";
    }

    /// <summary>
    /// Convert a displayed entrant number to an array index.
    /// </summary>
    static bool RosterIndex(ArenaSeries series, string word, out int index)
    {
        index = int.TryParse(word, out int number) ? number - 1 : -1;
        return index >= 0 && index < series.Roster.Count;
    }

    /// <summary>
    /// House numbers are unique even when an admin removes and replaces entries.
    /// </summary>
    internal static ArenaEntry House(ArenaBook book, int level)
    {
        int serial = ++book.Serial;
        return new("", "", "NPC " + level + " · " + serial, serial, level);
    }
}
