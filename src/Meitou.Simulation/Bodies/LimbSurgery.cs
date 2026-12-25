using Meitou.Data.Gameplay.Bodies;
using Meitou.Simulation.Items;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Bodies;

/// <summary>
/// How <see cref="LimbSurgery.Amputate"/> takes a limb off. The defaults are the game's own cut: a rolled blood loss, an open wound, the limb on
/// the ground and the toughness XP of a lost limb.
/// </summary>
public sealed record LimbAmputation
{
    /// <summary>
    /// The game's cut (every default).
    /// </summary>
    public static LimbAmputation Default { get; } = new();

    /// <summary>
    /// Who cuts, named to limb observers (<see cref="LimbChange.By"/>); none by default.
    /// </summary>
    public CharacterId By { get; init; } = CharacterId.None;

    /// <summary>
    /// What limb observers are told (<see cref="LimbChange.Cause"/>).
    /// </summary>
    public LimbCause Cause { get; init; } = LimbCause.Surgery;

    /// <summary>
    /// The blood lost at once, 0 or more; null: the game's roll of 5 to 30.
    /// </summary>
    public float? BloodLoss { get; init; }

    /// <summary>
    /// The strength of the bleeding wound left, as a share of the game's: 1 the same, 0 or less no wound.
    /// </summary>
    public float Bleeding { get; init; } = 1;

    /// <summary>
    /// The stump is left bandaged, as on a character that starts without the limb; false: raw, as freshly severed, to be treated with first aid.
    /// </summary>
    public bool TreatedStump { get; init; }

    /// <summary>
    /// The race's severed limb item falls beside the character.
    /// </summary>
    public bool DropLimb { get; init; } = true;

    /// <summary>
    /// The character gains the toughness XP of a lost limb.
    /// </summary>
    public bool Experience { get; init; } = true;
}

/// <summary>
/// Limbs taken off and prosthetics fitted on purpose, for code mods (docs/modding.md "Limb surgery"): each call does everything the game's own cut
/// or fitting does outside the medical state (the look, boots a missing leg closes, the knock-out of a lost leg, the lost-limb line). A limb is named
/// by its slot (<see cref="BodyPartTemplate.LimbSlot"/>): 0 left arm, 1 right arm, 2 left leg, 3 right leg. Serial phases only (a system's
/// <c>Inputs</c> or serial step); during the parallel phase every call refuses. Engine API, not in the original.
/// </summary>
public static class LimbSurgery
{
    /// <summary>
    /// Cuts off the original or crushed limb <paramref name="limbSlot"/> of <paramref name="patient"/>, alive or dead. False, changing nothing,
    /// for a character without a body or that limb, and for a stump or a prosthetic (<see cref="Detach"/>).
    /// </summary>
    public static bool Amputate(World world, PopulationData data, CharacterId patient, int limbSlot, LimbAmputation? how = null)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(data);

        var table = world.Characters;
        if (table.Phase == TablePhase.Parallel || MedicalBody.Of(world, data, patient) is not ({ } medical, var ctx))
            return false;
        if (!table.TryResolveNext(patient, out int slot) || table.Cold(slot) is not { } cold) return false;

        int part = PartOf(medical, limbSlot);
        if (!medical.HasStatsObject || part < 0 || medical.Parts[part].Limb is not (LimbState.Original or LimbState.Crushed)) return false;

        how ??= LimbAmputation.Default;
        var events = new List<MedicalEvent>();
        medical.Amputate(part, how, ctx, events);

        var xp = how.Experience ? new XpService(data.Bodies.Constants, data.BodyOptions) : null;
        foreach (var e in events)
        {
            if (e.Kind is MedicalEventKind.Died or MedicalEventKind.KnockedOut) BodySystem.PutDown(table, slot, cold);
            else if (e.Kind == MedicalEventKind.PartSevered)
                LimbCut.Apply(world, slot, cold, medical, e, xp, how.DropLimb);
        }

        return true;
    }

    /// <summary>
    /// Takes the prosthetic off limb <paramref name="limbSlot"/> of <paramref name="patient"/>, leaving a stump: no blood is lost.
    /// <paramref name="limb"/>, out of the character's inventory with its damage and wear on it, is the caller's to place (an inventory, or
    /// <c>world.GroundItems.Drop</c>); null for a prosthetic fitted without an item. <paramref name="by"/> is named to limb observers. False,
    /// changing nothing, when no prosthetic is fitted there.
    /// </summary>
    public static bool Detach(World world, CharacterId patient, int limbSlot, out ItemInstance? limb, CharacterId? by = null)
    {
        ArgumentNullException.ThrowIfNull(world);

        limb = null;
        var table = world.Characters;
        if (table.Phase == TablePhase.Parallel || !table.TryResolveNext(patient, out int slot)) return false;
        if (table.Cold(slot) is not { Medical: { } medical } cold) return false;
        if (medical.LimbPart(limbSlot) is not { Limb: LimbState.Replaced } part) return false;

        limb = medical.RemoveReplacement(limbSlot);
        part.LossCause = LimbCause.Surgery;
        part.LossBy = by ?? CharacterId.None;
        if (limb is not null) cold.Inventory?.Items.Remove(limb);
        table.LimbsChanged.Enqueue((slot, limbSlot, false));

        return true;
    }

    /// <summary>
    /// Fits the prosthetic <paramref name="limb"/> on the stump of its limb slot, its damage and wear kept, and puts it in that slot's inventory
    /// section. The item must be a single unit already taken out of the inventory it was in. False, changing nothing, for an item that is no
    /// prosthetic or still in the patient's inventory, a character without an inventory or that stump, and a limb slot already taken.
    /// </summary>
    public static bool Fit(World world, PopulationData data, CharacterId patient, ItemInstance limb) =>
        Fit(world, data, patient, limb, allowCrushed: false);

    /// <summary>
    /// Server recovery can fit a destroyed limb directly without creating a severed item or inflicting a wound.
    /// </summary>
    internal static bool Fit(World world, PopulationData data, CharacterId patient, ItemInstance limb, bool allowCrushed)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(limb);

        var table = world.Characters;
        if (table.Phase == TablePhase.Parallel || limb.Quantity != 1 || !table.TryResolveNext(patient, out int slot))
            return false;
        if (table.Cold(slot) is not { Inventory: { } inventory } cold) return false;
        if (inventory.All().Contains(limb) || InventoryCommands.TryFitLimb(inventory, limb, cold, data.Items, allowCrushed) != true)
            return false;

        table.LimbsChanged.Enqueue((slot, InventoryCommands.LimbSlotOf(limb.Section), false));

        return true;
    }

    /// <summary>
    /// The index in <see cref="MedicalState.Parts"/> of limb <paramref name="limbSlot"/>; -1 for a body without it.
    /// </summary>
    static int PartOf(MedicalState medical, int limbSlot)
    {
        if (limbSlot < 0) return -1;

        for (int i = 0; i < medical.Parts.Count; i++)
            if (medical.Parts[i].Template.LimbSlot == limbSlot) return i;

        return -1;
    }
}
