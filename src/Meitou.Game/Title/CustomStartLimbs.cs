using Meitou.Data;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Bodies;

namespace Meitou.Game.Title;

/// <summary>
/// The four limb slots of a custom start's character (<see cref="MeitouCustomStartPanel"/>): each keeps its own limb, is missing (a stump) or carries
/// a prosthetic picked from the LIMB_REPLACEMENT records made for that limb (<see cref="StartKit.Limbs"/>).
/// </summary>
internal static class CustomStartLimbs
{
    /// <summary>
    /// The id a limb slot's pick has when the limb is missing; no record has an empty id.
    /// </summary>
    public const string MissingId = "";

    /// <summary>
    /// The limb slot, 0 left arm, 1 right arm, 2 left leg, 3 right leg, of a custom start slot; null for a slot that is no limb.
    /// </summary>
    public static int? LimbOf(CustomStartSlot slot) => slot switch
    {
        CustomStartSlot.LeftArm => 0,
        CustomStartSlot.RightArm => 1,
        CustomStartSlot.LeftLeg => 2,
        CustomStartSlot.RightLeg => 3,
        _ => null,
    };

    /// <summary>
    /// The shown name of limb slot <paramref name="limb"/>.
    /// </summary>
    public static string Name(int limb) => limb switch
    {
        0 => Loc.Tr("Left arm"),
        1 => Loc.Tr("Right arm"),
        2 => Loc.Tr("Left leg"),
        _ => Loc.Tr("Right leg"),
    };

    /// <summary>
    /// A limb slot's default entry: the character keeps its own limb.
    /// </summary>
    public static string DefaultName => Loc.Tr("Own limb");

    /// <summary>
    /// The entry that leaves the limb missing, listed first.
    /// </summary>
    public static CustomStartChoice Missing() => new(MissingId, Loc.Tr("Missing"), "");

    /// <summary>
    /// Whether LIMB_REPLACEMENT record <paramref name="r"/> is a prosthetic for limb slot <paramref name="limb"/>.
    /// </summary>
    public static bool IsProstheticFor(GameRecord r, int limb) => LimbReplacement.LimbSlotOf(r) == limb && LimbReplacement.IsProsthetic(r);

    /// <summary>
    /// Whether a person of RACE <paramref name="race"/> may take limb pick <paramref name="id"/>: a missing limb always, a prosthetic its race
    /// may wear (<see cref="RaceLimiter"/>).
    /// </summary>
    public static bool IsWearableBy(string id, GameRecord race, GameDatabase db) =>
        id == MissingId || db.Find(id) is { } limb && RaceLimiter.Allows(limb, race);

    /// <summary>
    /// The limbs of <paramref name="picked"/> for a <see cref="StartKit"/>: a missing limb as null, a prosthetic as its record id; null when no
    /// limb is picked.
    /// </summary>
    public static Dictionary<int, string?>? KitLimbs(IReadOnlyDictionary<CustomStartSlot, string> picked)
    {
        Dictionary<int, string?>? limbs = null;
        foreach (var (slot, id) in picked)
        {
            if (LimbOf(slot) is not { } limb) continue;

            (limbs ??= [])[limb] = id == MissingId ? null : id;
        }

        return limbs;
    }
}
