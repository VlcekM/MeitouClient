using System.Numerics;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Combat;

namespace Meitou.Simulation;

/// <summary>
/// What a floater shows and how it is coloured.
/// </summary>
public enum FloaterKind : byte
{
    /// <summary>
    /// A blow's damage (<see cref="Floater.Damage"/>, <see cref="Floater.Absorbed"/>).
    /// </summary>
    Damage,
    /// <summary>
    /// A line of text (<see cref="Floater.Part"/>), white: "Ate {1}" over a character that ate (<c>FUN_1405d0780</c>).
    /// </summary>
    Text,
    /// <summary>
    /// A machine's label (<see cref="Floater.Part"/>) at a fixed point, grey: its functionality's <c>string</c> when a body is fed into it
    /// (<c>FUN_1403567a0</c>).
    /// </summary>
    Label,
    /// <summary>
    /// A stealth knock-out's "*Thunk*" (<see cref="Floater.Part"/>) over the attacker, green (<c>Task_StealthKO</c> <c>FUN_14034cd80</c>).
    /// </summary>
    StealthHit,
    /// <summary>
    /// A stealth knock-out's "Failed!" (<see cref="Floater.Part"/>) over the attacker, red-grey (<c>FUN_14034cd80</c>).
    /// </summary>
    StealthMiss,
    /// <summary>
    /// A building's damage number (<see cref="Floater.Part"/>, the int of the clamped damage) at the door's origin, which is its building's
    /// (<c>FUN_14029d2b0</c>, <b>Verified</b>: the door is made at its building's position), grey: a door's bashing blow; a wall's is not built.
    /// </summary>
    Building,
    /// <summary>
    /// A lock pick roll's "Pick success!" (<see cref="Floater.Part"/>) over the picker, in the stealth hit's green (Task_PickLock update
    /// <c>FUN_140359160</c>).
    /// </summary>
    PickSuccess,
    /// <summary>
    /// A lock pick roll's "Pick failed" (<see cref="Floater.Part"/>) over the picker, in the stealth miss's red-grey (<c>FUN_140359160</c>).
    /// </summary>
    PickFailed,
    /// <summary>
    /// What a shopper paid for a unit (<see cref="Floater.Part"/>, the price in the invariant culture) over the shopper, pale yellow in the large
    /// floater font (<c>FUN_1409a14b0</c>).
    /// </summary>
    Price,
    /// <summary>
    /// A farm harvest roll's "Failed" (<see cref="Floater.Part"/>) over the operator when a plant gave nothing, grey in the small floater font
    /// (<c>FUN_1400e59e0</c>).
    /// </summary>
    HarvestFailed,
}

/// <summary>
/// A number to float over a character (docs/game/ui-screens.md "Damage floaters"): the damage a blow did, with the armour's share.
/// Display only: the world queues these for the host (<see cref="World.Floaters"/>) and nothing in the simulation reads them.
/// </summary>
/// <param name="Part">The name of the part hit, or the text of a <see cref="FloaterKind.Text"/>.</param>
/// <param name="Damage">What the medical system took, after armour, toughness and the difficulty multiplier.</param>
/// <param name="Absorbed">What the armour alone stopped.</param>
public readonly record struct Floater(FloaterKind Kind, CharacterId Target, Vector3 Position, bool TargetIsPlayer, bool SourceIsPlayer, string Part,
        HitDamage Damage, ArmourAbsorbed Absorbed)
{
    /// <summary>
    /// The active squad's memory holds TEMP ENEMY / TEMP ALLY on the target (the original's tint tests, <c>FUN_140678830</c>); display only.
    /// </summary>
    public bool TargetTempEnemy { get; init; }
    /// <summary>
    /// The active squad's memory holds TEMP ALLY on the target (see <see cref="TargetTempEnemy"/>).
    /// </summary>
    public bool TargetTempAlly { get; init; }

    /// <summary>
    /// The target's faction index when known (null when constructed without faction data, so <see cref="TargetIsPlayer"/> stands as is).
    /// </summary>
    public int? TargetFaction { get; init; }

    /// <summary>
    /// The attacker's faction index when known (null when constructed without faction data, so <see cref="SourceIsPlayer"/> stands as is).
    /// </summary>
    public int? SourceFaction { get; init; }

    /// <summary>
    /// Remote seats (1 and up) whose active squad held <c>TEMP ENEMY</c> on <see cref="Target"/> when the blow landed; null when none.
    /// </summary>
    [Replication.WireIgnore]
    internal int[]? TempEnemySeats { get; init; }

    /// <summary>
    /// Remote seats (1 and up) whose active squad held <c>TEMP ALLY</c> on <see cref="Target"/> when the blow landed; null when none.
    /// </summary>
    [Replication.WireIgnore]
    internal int[]? TempAllySeats { get; init; }

    /// <summary>
    /// This floater with its damage tint flags resolved for a viewer in faction <paramref name="faction"/> on <paramref name="seat"/>; returns
    /// <c>this</c> unchanged when the flags already match or this is not a damage floater.
    /// </summary>
    internal Floater ForViewer(int faction, int seat, out bool changed)
    {
        changed = false;
        if (Kind != FloaterKind.Damage) return this;

        bool targetIsPlayer = TargetFaction is { } tf && faction >= 0 ? tf == faction : TargetIsPlayer;
        bool sourceIsPlayer = SourceFaction is { } sf && faction >= 0 ? sf == faction : SourceIsPlayer;
        bool tempEnemy = seat > 0 ? ContainsSeat(TempEnemySeats, seat) : TargetTempEnemy;
        bool tempAlly = seat > 0 ? ContainsSeat(TempAllySeats, seat) : TargetTempAlly;
        if (targetIsPlayer == TargetIsPlayer && sourceIsPlayer == SourceIsPlayer
            && tempEnemy == TargetTempEnemy && tempAlly == TargetTempAlly)
            return this;

        changed = true;
        return this with
        {
            TargetIsPlayer = targetIsPlayer,
            SourceIsPlayer = sourceIsPlayer,
            TargetTempEnemy = tempEnemy,
            TargetTempAlly = tempAlly,
        };
    }

    /// <summary>
    /// Whether <paramref name="seats"/> lists <paramref name="seat"/>.
    /// </summary>
    static bool ContainsSeat(int[]? seats, int seat)
    {
        if (seats is null) return false;

        for (int i = 0; i < seats.Length; i++)
        {
            if (seats[i] == seat) return true;
        }

        return false;
    }

    /// <summary>
    /// The argument of a phrase floater's text (<see cref="FloaterKind.Text"/>: the item eaten), so a replica formats <see cref="Part"/> itself
    /// in its own language (<see cref="Phrase"/>) instead of taking the server's; null for the kinds that have none.
    /// </summary>
    public string? TextArg { get; init; }

    /// <summary>
    /// A failed stealth knock-out gave no experience (<see cref="FloaterKind.StealthMiss"/> adds " (No XP)").
    /// </summary>
    public bool NoXp { get; init; }

    /// <summary>
    /// The text of the floater kinds that say a fixed phrase (the one place that translates them, so the simulation and a replica agree): the
    /// eating line, the stealth knock-out's result, a pick roll's result and a failed harvest. Null for the kinds whose <see cref="Part"/> is data
    /// (a part name, a machine's label, a number).
    /// </summary>
    public static string? Phrase(FloaterKind kind, string? arg = null, bool noXp = false) => kind switch
    {
        FloaterKind.Text => Loc.Tr("Ate {1}", arg ?? ""),
        FloaterKind.StealthHit => Loc.Tr("*Thunk*"),
        FloaterKind.StealthMiss => Loc.Tr("Failed!") + (noXp ? Loc.Tr(" (No XP)") : ""),
        FloaterKind.PickSuccess => Loc.Tr("Pick success!"),
        FloaterKind.PickFailed => Loc.Tr("Pick failed"),
        FloaterKind.HarvestFailed => Loc.Tr("Failed"),
        _ => null,
    };

    /// <summary>
    /// Whether <paramref name="kind"/> says a fixed phrase (<see cref="Phrase"/>).
    /// </summary>
    public static bool IsPhrase(FloaterKind kind) =>
        kind is FloaterKind.Text or FloaterKind.StealthHit or FloaterKind.StealthMiss or FloaterKind.PickSuccess or FloaterKind.PickFailed
            or FloaterKind.HarvestFailed;

    /// <summary>
    /// The text floater "Ate {1}" over a character that ate <paramref name="itemName"/> (<see cref="FloaterKind.Text"/>).
    /// </summary>
    public static Floater Ate(CharacterId eater, Vector3 position, string itemName) =>
        new(FloaterKind.Text, eater, position, false, false, Phrase(FloaterKind.Text, itemName)!, default, default) { TextArg = itemName };

    /// <summary>
    /// A stealth knock-out's result over the attacker with its phrase (<see cref="FloaterKind.StealthHit"/>, <see cref="FloaterKind.StealthMiss"/>).
    /// </summary>
    public static Floater Strike(CharacterId attacker, Vector3 position, bool hit, bool noXp)
    {
        var kind = hit ? FloaterKind.StealthHit : FloaterKind.StealthMiss;
        return new(kind, attacker, position, false, false, Phrase(kind, null, noXp)!, default, default) { NoXp = noXp };
    }

    /// <summary>
    /// A lock pick roll's result over the picker with its phrase (<see cref="FloaterKind.PickSuccess"/>, <see cref="FloaterKind.PickFailed"/>).
    /// </summary>
    public static Floater Pick(CharacterId picker, Vector3 position, bool success)
    {
        var kind = success ? FloaterKind.PickSuccess : FloaterKind.PickFailed;
        return new(kind, picker, position, false, false, Phrase(kind)!, default, default);
    }

    /// <summary>
    /// A harvest that gave nothing, over the operator, with its phrase (<see cref="FloaterKind.HarvestFailed"/>).
    /// </summary>
    public static Floater HarvestFailed(CharacterId farmer, Vector3 position) =>
        new(FloaterKind.HarvestFailed, farmer, position, false, false, Phrase(FloaterKind.HarvestFailed)!, default, default);

    /// <summary>
    /// A blow's damage floater over the target.
    /// </summary>
    public static Floater Hit(CharacterId target, Vector3 position, bool targetIsPlayer, bool sourceIsPlayer, string part, in HitDamage damage,
            in ArmourAbsorbed absorbed) =>
        new(FloaterKind.Damage, target, position, targetIsPlayer, sourceIsPlayer, part, damage, absorbed);

    /// <summary>
    /// A line of text over a character (<see cref="FloaterKind.Text"/>).
    /// </summary>
    public static Floater Text(CharacterId target, Vector3 position, string text) =>
        new(FloaterKind.Text, target, position, false, false, text, default, default);

    /// <summary>
    /// A stealth knock-out's result over the attacker (<see cref="FloaterKind.StealthHit"/>, <see cref="FloaterKind.StealthMiss"/>).
    /// </summary>
    public static Floater Strike(CharacterId attacker, Vector3 position, string text, bool hit) =>
        new(hit ? FloaterKind.StealthHit : FloaterKind.StealthMiss, attacker, position, false, false, text, default, default);

    /// <summary>
    /// A lock pick roll's result over the picker (<see cref="FloaterKind.PickSuccess"/>, <see cref="FloaterKind.PickFailed"/>).
    /// </summary>
    public static Floater Pick(CharacterId picker, Vector3 position, string text, bool success) =>
        new(success ? FloaterKind.PickSuccess : FloaterKind.PickFailed, picker, position, false, false, text, default, default);

    /// <summary>
    /// A harvest that gave nothing, over the operator (<see cref="FloaterKind.HarvestFailed"/>).
    /// </summary>
    public static Floater HarvestFailed(CharacterId farmer, Vector3 position, string text) =>
        new(FloaterKind.HarvestFailed, farmer, position, false, false, text, default, default);

    /// <summary>
    /// A building's damage number at the point hit (<see cref="FloaterKind.Building"/>).
    /// </summary>
    public static Floater BuildingHit(Vector3 position, int amount) =>
        new(FloaterKind.Building, CharacterId.None, position, false, false, amount.ToString(System.Globalization.CultureInfo.InvariantCulture),
                default, default);

    /// <summary>
    /// A shopper's price over the shopper (<see cref="FloaterKind.Price"/>).
    /// </summary>
    public static Floater Price(CharacterId shopper, Vector3 position, long price) =>
        new(FloaterKind.Price, shopper, position, false, false, price.ToString(System.Globalization.CultureInfo.InvariantCulture), default, default);

    /// <summary>
    /// A machine's label at a point (<see cref="FloaterKind.Label"/>).
    /// </summary>
    public static Floater Label(Vector3 position, string text)
            => new(FloaterKind.Label, CharacterId.None, position, false, false, text, default, default);
}

/// <summary>
/// The world's damage floaters for the host.
/// </summary>
public sealed partial class World
{
    /// <summary>
    /// The floaters' queue (see <see cref="Floaters"/>).
    /// </summary>
    volatile System.Collections.Concurrent.ConcurrentQueue<Floater>? _floaters;

    /// <summary>
    /// Where hits and texts queue their floaters for the host to draw; null (the default) records none. The host sets it while it shows floaters and
    /// empties it every frame.
    /// </summary>
    public System.Collections.Concurrent.ConcurrentQueue<Floater>? Floaters { get => _floaters; set => _floaters = value; }
}