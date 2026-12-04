using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.World;

namespace Meitou.Simulation.Bodies;

/// <summary>
/// The modifiers on one target combined (<see cref="ModifierTerms"/>): the winning override, the summed scales, the product of the multiplies,
/// the summed adds, the highest floor and the lowest cap.
/// </summary>
readonly record struct TargetTerms(bool HasSet, float SetValue, float Scale, float Product, float Add, float Floor, float Cap)
{
    /// <summary>
    /// No modifier.
    /// </summary>
    public static TargetTerms None { get; } = new(false, 0, 0, 1, 0, float.NegativeInfinity, float.PositiveInfinity);

    /// <summary>
    /// <paramref name="value"/> modified (docs/modding.md "Modifiers"): the override in its place if one is set, then
    /// <c>v x (1 + scales + <paramref name="extraScale"/>) x multiplies + adds + <paramref name="extraAdd"/></c>, held between the highest floor
    /// and the lowest cap (the cap winning over a floor above it). The extras are the older per-character lists folded in
    /// (<see cref="StatModifiers"/>, <see cref="CarryModifiers"/>).
    /// </summary>
    public float Apply(float value, float extraScale = 0, float extraAdd = 0)
    {
        float v = HasSet ? SetValue : value;
        v = v * (1 + Scale + extraScale) * Product + Add + extraAdd;
        if (v < Floor) v = Floor;
        return v > Cap ? Cap : v;
    }
}

/// <summary>
/// The modifiers that reach one character, race and character scope together (<see cref="ModifierTable"/>), combined per target; built by the
/// table when they change and kept on the character's stats, so a reader looks one up rather than walking the lists.
/// </summary>
sealed class ModifierTerms
{
    /// <summary>
    /// The most a sum of scales may be either way (as <see cref="CarryModifiers"/> holds its scale).
    /// </summary>
    const float MaxScale = 1_000;

    /// <summary>
    /// The most a product of multiplies may be either way.
    /// </summary>
    const float MaxFactor = 1_000_000;

    /// <summary>
    /// The most a sum of adds may be either way (as <see cref="CarryModifiers"/> holds its kilograms).
    /// </summary>
    const float MaxAdd = 1_000_000;

    /// <summary>
    /// The combined stats' terms by stat number (mod skills included); only stats with a modifier are present.
    /// </summary>
    readonly Dictionary<StatsEnumerated, TargetTerms> _stats = [];

    /// <summary>
    /// The combined body numbers' terms, by <see cref="BodyNumber"/>.
    /// </summary>
    readonly TargetTerms[] _body = Enumerable.Repeat(TargetTerms.None, Enum.GetValues<BodyNumber>().Length).ToArray();

    /// <summary>
    /// Which body numbers have a modifier.
    /// </summary>
    readonly bool[] _bodySet = new bool[Enum.GetValues<BodyNumber>().Length];

    /// <summary>
    /// The race switches the modifiers set, by <see cref="RaceSwitch"/> (null: the race's own).
    /// </summary>
    readonly bool?[] _switches = new bool?[Enum.GetValues<RaceSwitch>().Length];

    /// <summary>
    /// The weather immunities the modifiers set (true: immune, false: not), in weather kind order.
    /// </summary>
    readonly SortedDictionary<WeatherAffecting, bool> _immunities = [];

    /// <summary>
    /// The special foods the modifiers set (true: eats it, false: does not), by ITEM string id (ordinal).
    /// </summary>
    readonly SortedDictionary<string, bool> _foods = new(StringComparer.Ordinal);

    /// <summary>
    /// Whether any stat has a modifier.
    /// </summary>
    public bool AnyStat => _stats.Count > 0;

    /// <summary>
    /// Whether body number <paramref name="number"/> has a modifier.
    /// </summary>
    public bool Has(BodyNumber number) => _bodySet[(int)number];

    /// <summary>
    /// Whether any body number has a modifier.
    /// </summary>
    public bool AnyBody => Array.IndexOf(_bodySet, true) >= 0;

    /// <summary>
    /// Whether any race trait has a modifier.
    /// </summary>
    public bool AnyTrait => _immunities.Count > 0 || _foods.Count > 0 || Array.Exists(_switches, s => s.HasValue);

    /// <summary>
    /// Whether the character's race is read through a modified copy: a body number or a trait has a modifier.
    /// </summary>
    public bool ChangesRace => AnyBody || AnyTrait;

    /// <summary>
    /// Race switch <paramref name="raceSwitch"/> as the modifiers set it, or null when none does.
    /// </summary>
    public bool? Switch(RaceSwitch raceSwitch) => _switches[(int)raceSwitch];

    /// <summary>
    /// The weather immunities the modifiers set (true: immune, false: not).
    /// </summary>
    public IReadOnlyDictionary<WeatherAffecting, bool> Immunities => _immunities;

    /// <summary>
    /// The special foods the modifiers set (true: eats it, false: does not).
    /// </summary>
    public IReadOnlyDictionary<string, bool> Foods => _foods;

    /// <summary>
    /// Stat <paramref name="stat"/>'s terms, or <see cref="TargetTerms.None"/>.
    /// </summary>
    public TargetTerms Stat(StatsEnumerated stat) => _stats.GetValueOrDefault(stat, TargetTerms.None);

    /// <summary>
    /// Body number <paramref name="number"/>'s terms, or <see cref="TargetTerms.None"/>.
    /// </summary>
    public TargetTerms Body(BodyNumber number) => _body[(int)number];

    /// <summary>
    /// The terms of every modifier in <paramref name="scopes"/> (each scope's list in key order, the scopes in the order given), or null when there
    /// is none.
    /// </summary>
    public static ModifierTerms? Of(params ReadOnlySpan<ModifierSet?> scopes)
    {
        var all = new List<Modifier>();
        foreach (var set in scopes)
            if (set is not null) all.AddRange(set.All);
        if (all.Count == 0) return null;

        var terms = new ModifierTerms();
        foreach (var group in all.GroupBy(m => m.Target))
            terms.Add(group.Key, Combine(group));

        return terms;
    }

    /// <summary>
    /// Keeps <paramref name="target"/>'s combined terms; a trait keeps whether its winning override is on (an amount other than 0).
    /// </summary>
    void Add(ModifierTarget target, TargetTerms combined)
    {
        bool on = combined.HasSet && combined.SetValue != 0;
        if (target.IsBody)
        {
            _body[(int)target.Number] = combined;
            _bodySet[(int)target.Number] = true;
        }
        else if (target.IsSwitch)
        {
            _switches[(int)target.Switch] = on;
        }
        else if (target.Immunity != WeatherAffecting.None)
        {
            _immunities[target.Immunity] = on;
        }
        else if (target.Food is { } food)
        {
            _foods[food] = on;
        }
        else
        {
            _stats[target.Stat] = combined;
        }
    }

    /// <summary>
    /// One target's modifiers combined: sums and products in the given order (key order within each scope), the override of the highest priority
    /// (ties: the greater key, ordinal; one key in several scopes: the later scope's, the more specific).
    /// </summary>
    static TargetTerms Combine(IEnumerable<Modifier> modifiers)
    {
        float scale = 0, product = 1, add = 0, floor = float.NegativeInfinity, cap = float.PositiveInfinity, set = 0;
        Modifier? winner = null;
        foreach (var m in modifiers)
        {
            switch (m.Op)
            {
                case ModifierOp.Add: add += m.Amount; break;
                case ModifierOp.Scale: scale += m.Amount; break;
                case ModifierOp.Multiply: product = Clamp(product * m.Amount, MaxFactor); break;
                case ModifierOp.Cap: cap = MathF.Min(cap, m.Amount); break;
                case ModifierOp.Floor: floor = MathF.Max(floor, m.Amount); break;
                case ModifierOp.Set:
                    if (winner is not { } w || m.Priority > w.Priority || m.Priority == w.Priority && string.CompareOrdinal(m.Key, w.Key) >= 0) winner = m;
                    break;
            }
        }
        if (winner is { } won) set = won.Amount;

        return new(winner is not null, set, Clamp(scale, MaxScale), Clamp(product, MaxFactor), Clamp(add, MaxAdd), floor, cap);
    }

    /// <summary>
    /// <paramref name="v"/> held between -<paramref name="max"/> and <paramref name="max"/>.
    /// </summary>
    static float Clamp(float v, float max) => Math.Clamp(v, -max, max);
}
