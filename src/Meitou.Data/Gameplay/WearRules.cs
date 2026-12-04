namespace Meitou.Data.Gameplay;

/// <summary>
/// A code mod's answer to "may a wearer of this race wear this item?" (<see cref="WearRules"/>): <paramref name="item"/> is the item's record string
/// id, <paramref name="race"/> the wearer's RACE string id, <paramref name="animal"/> whether the wearer is an animal. False refuses the item.
/// </summary>
public delegate bool WearRule(string item, string race, bool animal);

/// <summary>
/// A code mod's answer to a <see cref="WearAsk"/> (<see cref="WearRules"/>): allow, refuse, or leave it to the game and the other rules.
/// </summary>
public delegate WearAnswer WearCheck(WearAsk ask);

/// <summary>
/// A wear check's answer. A refusal from any rule wins; otherwise an allow from any rule lets the item on even where the item's race lists or the
/// race's <c>no hats</c> / <c>no shirts</c> / <c>no shoes</c> would keep it off; otherwise the game decides as without mods.
/// </summary>
public enum WearAnswer : byte
{
    /// <summary>
    /// No opinion: the game's own limits and the other rules decide.
    /// </summary>
    NoOpinion,

    /// <summary>
    /// The item may be worn, even past the item's race lists and the race's closed slots, unless another rule refuses.
    /// </summary>
    Allow,

    /// <summary>
    /// The item may not be worn.
    /// </summary>
    Refuse,
}

/// <summary>
/// What a <see cref="WearCheck"/> is asked: the item, the wearer and the section. Fields the asking place does not know are empty: a generated
/// character not yet in the world has no <see cref="Character"/> or <see cref="Faction"/> index, an item checked without a slot has no
/// <see cref="Section"/>.
/// </summary>
public readonly record struct WearAsk
{
    /// <summary>
    /// The item's record string id.
    /// </summary>
    public string Item { get; init; }

    /// <summary>
    /// The wearer's RACE string id.
    /// </summary>
    public string Race { get; init; }

    /// <summary>
    /// Whether the wearer is an animal.
    /// </summary>
    public bool Animal { get; init; }

    /// <summary>
    /// The inventory section the item would be worn in (<c>head</c>, <c>shirt</c>, <c>boots</c>, <c>armour</c>, <c>legs</c>, <c>belt</c>,
    /// <c>back</c>, <c>hip</c>, <c>backpack_attach</c>, a limb section or a mod's slot); "" when the check is not for one section.
    /// </summary>
    public string Section { get; init; }

    /// <summary>
    /// The CHARACTER record string id the wearer was made from; "" when not known.
    /// </summary>
    public string CharacterRecord { get; init; }

    /// <summary>
    /// The wearer's lasting id value (docs/modding.md "Character ids"); 0 when it has none or is not in the world yet.
    /// </summary>
    public ulong Character { get; init; }

    /// <summary>
    /// The wearer's faction as a position in the world's faction list; -1 when not known (a character being generated, a saved item read before
    /// its wearer joins the world).
    /// </summary>
    public int Faction { get; init; }

    /// <summary>
    /// Whether the wearer is one of the player's characters.
    /// </summary>
    public bool Player { get; init; }

    /// <summary>
    /// An ask about <paramref name="item"/> for a wearer of <paramref name="race"/> and nothing else known.
    /// </summary>
    public static WearAsk Of(string item, string race, bool animal = false, string section = "") =>
        new() { Item = item, Race = race, Animal = animal, Section = section, CharacterRecord = "", Faction = -1 };
}

/// <summary>
/// The wear rules code mods added (docs/modding.md "Wear rules"): the race-only <see cref="WearRule"/>s, which can only refuse, and the
/// <see cref="WearCheck"/>s, which are told the wearer and section and can also allow. Asked wherever <see cref="RaceLimiter"/> is asked with the item
/// and where a race's closed section is checked. Filled at startup before the first world is built; empty without mods, so the race lists alone
/// decide. Any thread may ask, so a rule must be quick, read no world state and answer the same for the same ask.
/// </summary>
public static class WearRules
{
    /// <summary>
    /// A rule with the mod that added it: one of <see cref="Rule"/> and <see cref="Check"/>.
    /// </summary>
    sealed class Entry(string owner, WearRule? rule, WearCheck? check)
    {
        /// <summary>
        /// The mod's id, for the log line.
        /// </summary>
        public string Owner { get; } = owner;

        /// <summary>
        /// The race-only rule, or null.
        /// </summary>
        public WearRule? Rule { get; } = rule;

        /// <summary>
        /// The full check, or null.
        /// </summary>
        public WearCheck? Check { get; } = check;

        /// <summary>
        /// 1 once a throw of this rule was logged, so a rule that keeps throwing logs once.
        /// </summary>
        public int Logged;
    }

    /// <summary>
    /// The rules in registration order; replaced whole on a change, so a reader on any thread sees a complete list.
    /// </summary>
    static volatile Entry[] s_rules = [];

    /// <summary>
    /// Whether any <see cref="WearCheck"/> was added: only those can allow, so without one every place keeps the exact path it had before them.
    /// </summary>
    static volatile bool s_canAllow;

    /// <summary>
    /// Serializes the changes.
    /// </summary>
    static readonly Lock Gate = new();

    /// <summary>
    /// Whether any rule can allow an item past the game's own limits (a <see cref="WearCheck"/> was added).
    /// </summary>
    public static bool CanAllow => s_canAllow;

    /// <summary>
    /// Adds the race-only <paramref name="rule"/> for mod <paramref name="owner"/>.
    /// </summary>
    public static void Add(string owner, WearRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        lock (Gate)
        {
            s_rules = [.. s_rules, new Entry(owner, rule, null)];
        }
    }

    /// <summary>
    /// Adds <paramref name="check"/> for mod <paramref name="owner"/>.
    /// </summary>
    public static void Add(string owner, WearCheck check)
    {
        ArgumentNullException.ThrowIfNull(check);
        lock (Gate)
        {
            s_rules = [.. s_rules, new Entry(owner, null, check)];
            s_canAllow = true;
        }
    }

    /// <summary>
    /// Whether no rule refuses a wearer of <paramref name="race"/> <paramref name="item"/> (the race-only form, asked once the item's race lists
    /// passed).
    /// </summary>
    public static bool Allows(string item, string race, bool animal) => Decide(WearAsk.Of(item, race, animal)) != WearAnswer.Refuse;

    /// <summary>
    /// Every rule's answer to <paramref name="ask"/> combined: <see cref="WearAnswer.Refuse"/> if any refuses, else <see cref="WearAnswer.Allow"/>
    /// if any allows, else <see cref="WearAnswer.NoOpinion"/>. Rules are asked in registration order, stopping at the first refusal.
    /// </summary>
    public static WearAnswer Decide(WearAsk ask)
    {
        var rules = s_rules;
        if (rules.Length == 0) return WearAnswer.NoOpinion;

        bool allowed = false;
        foreach (var entry in rules)
        {
            switch (Ask(entry, ask))
            {
                case WearAnswer.Refuse:
                    return WearAnswer.Refuse;
                case WearAnswer.Allow:
                    allowed = true;
                    break;
            }
        }
        return allowed ? WearAnswer.Allow : WearAnswer.NoOpinion;
    }

    /// <summary>
    /// One rule's answer: a race-only rule's false is a refusal and its true no opinion. A throw counts as no opinion and is logged the first time;
    /// the rule stays, so the same ask always gets the same answer whichever thread asks first.
    /// </summary>
    static WearAnswer Ask(Entry entry, WearAsk ask)
    {
        try
        {
            if (entry.Rule is { } rule) return rule(ask.Item, ask.Race, ask.Animal) ? WearAnswer.NoOpinion : WearAnswer.Refuse;
            return entry.Check!(ask) is var answer && answer is WearAnswer.Allow or WearAnswer.Refuse ? answer : WearAnswer.NoOpinion;
        }
        catch (Exception e)
        {
            if (Interlocked.Exchange(ref entry.Logged, 1) == 0)
                Console.Error.WriteLine($"mod       {entry.Owner}: wear rule threw (counted as no opinion): {e.GetType().Name}: {e.Message}");

            Content.CodeModFaults.Tell(entry.Owner, e);
            return WearAnswer.NoOpinion;
        }
    }
}
