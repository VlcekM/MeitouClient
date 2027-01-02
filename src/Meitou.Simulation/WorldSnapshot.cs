using System.Numerics;
using Meitou.Data.Characters;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Perception;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Replication;
using Meitou.Simulation.Weather;

namespace Meitou.Simulation;

/// <summary>
/// One animation playing on a character: the skeleton animation's name, its time in seconds and its blend weight.
/// </summary>
public readonly record struct AnimationLayer(string Name, float Time, float Weight)
{
    /// <summary>
    /// The clip's length in seconds (0: unknown) and the animation library index of the record playing it (-1: none): the sound events riding on the
    /// record fire at fractions of the length (docs/audio.md "Footsteps and animation events"). Set by the animation system; not part of what is
    /// drawn.
    /// </summary>
    public float Length { get; init; }
    /// <summary>
    /// The animation library index of the record playing it (-1: none; see <see cref="Length"/>).
    /// </summary>
    public int Definition { get; init; } = -1;
    /// <summary>
    /// Whether the clip loops across <see cref="Length"/> (false for one-shot actions and combat techniques, which never wrap around their end).
    /// </summary>
    public bool Loops { get; init; } = true;
    /// <summary>
    /// The ANIMATION or COMBAT_TECHNIQUE record's string id (null: look up by <see cref="Name"/> alone, as for animals or direct clip names), so
    /// the renderer picks the exact record's clip and track masks when two records share a name.
    /// </summary>
    public string? RecordId { get; init; }
}

/// <summary>
/// The sound events a working machine puts on its operator's clip: the BUILDING_FUNCTIONALITY's <c>animation events</c> (string id) and the ANIMATION
/// record (name) they ride on (docs/audio.md "Character tasks"), and for standing work (<see cref="CharacterCold.ActionWork"/>) the functionality's
/// <c>special tool</c> ITEM (string id) held in the <c>hands</c> point meanwhile (null: none).
/// </summary>
public readonly record struct WorkEvents(string Functionality, string Clip, string? Tool = null);

/// <summary>
/// What a character is doing about its body: nothing, bandaging someone (<see cref="CharacterTask.Treat"/>) or resting
/// (<see cref="CharacterTask.Rest"/>).
/// </summary>
public enum CareKind
{
    /// <summary>
    /// Neither.
    /// </summary>
    None,
    /// <summary>
    /// Bandaging someone.
    /// </summary>
    Treating,
    /// <summary>
    /// Resting.
    /// </summary>
    Resting
}

/// <summary>
/// The health the interface shows: blood (0..1 of capacity), the worst body part (fraction of its maximum HP), hunger (3 fed .. 0 starving) and
/// whether it is out cold or dead; for every character also whether first aid has anything to bandage (<see cref="NeedsAid"/>) or a limb to splint
/// (<see cref="NeedsSplint"/>, the menu's test with skill 50), what the character is doing (<see cref="Care"/>), its medic job switch and what is
/// left of a knockout (<see cref="KoTimer"/>, the header's "Unconscious (N)").
/// </summary>
public readonly record struct BodyStatus(float Blood, float WorstPart, float Hunger, bool Unconscious, bool Dead, bool NeedsAid = false,
    CareKind Care = CareKind.None, bool MedicJob = false, bool RescueJob = false,
    bool NeedsSplint = false, float KoTimer = 0, bool PlayingDead = false, bool StayingLow = false, bool NeedsRobotAid = false)
{
    /// <summary>
    /// The context menu's two independent tests (<c>FUN_1407c05a0</c> with the kit kind 0 and 1, docs/game/ui-input.md "Context menu verbs"): the
    /// organic need above the floor (First Aid, 25) and the robot one (Repairs, 60); <see cref="NeedsAid"/> is either, <see cref="NeedsRobotAid"/>
    /// the robot one only when the organic is not.
    /// </summary>
    public bool NeedsOrganicAid { get; init; }
    /// <summary>
    /// The robot need above the floor (Repairs, 60; see <see cref="NeedsOrganicAid"/>).
    /// </summary>
    public bool NeedsRepairs { get; init; }
    /// <summary>
    /// The health word's other states (docs/game/ui-screens.md "Health word choice"): being eaten (<see cref="Bodies.MedicalState.EatenCountdown"/>),
    /// the recovery coma, the forced crawl (posture 2) and a right arm that does not work.
    /// </summary>
    public bool BeingEaten { get; init; }
    /// <summary>
    /// In the recovery coma (see <see cref="BeingEaten"/>).
    /// </summary>
    public bool Coma { get; init; }
    /// <summary>
    /// In the forced crawl (see <see cref="BeingEaten"/>).
    /// </summary>
    public bool Crawling { get; init; }
    /// <summary>
    /// The right arm does not work (see <see cref="BeingEaten"/>).
    /// </summary>
    public bool RightArmDisabled { get; init; }
    /// <summary>
    /// How fast the character bleeds (<see cref="Bodies.MedicalState.Bleeding"/>), 0 in the water and once dead: what a replica makes the
    /// blood on the ground of (<c>BodySystem.BloodTrail</c> reads the same value, docs/replication.md "Derived effects").
    /// </summary>
    public float Bleeding { get; init; }
}

/// <summary>
/// One body part's row of the health panel: its id, name, flesh, stun, bandage and rig, its maximum HP and whether it is robotic.
/// </summary>
public sealed record HealthPartView(string Id, string Name, float Flesh, float Stun, float Bandage, float Rig, float Maximum, bool Robotic)
{
    /// <summary>
    /// The part's limb state (stump, replaced, crushed; <see cref="Bodies.LimbState.Original"/> for a part that is no limb): the medical row's
    /// Crushed and Robot layers.
    /// </summary>
    public LimbState Limb { get; init; }
    /// <summary>
    /// The part's LOCATIONAL_DAMAGE <c>death</c> flag (head and torso) and its type (leg, arm...): the medical row's tooltip text
    /// (docs/game/ui-screens.md "Tooltips").
    /// </summary>
    public bool Vital { get; init; }
    /// <summary>
    /// The part's type (see <see cref="Vital"/>).
    /// </summary>
    public Meitou.Data.Gameplay.Bodies.BodyPartType Type { get; init; }
    /// <summary>
    /// The part's wear damage (a skeleton's, taken off <see cref="Maximum"/>): the tooltip's wear line.
    /// </summary>
    public float Wear { get; init; }
    /// <summary>
    /// A blow can cut this non-vital part off once its health is below -<see cref="Maximum"/> (<c>MedicalState.BlowSevers</c>): the Meitou UI's
    /// cut-off line.
    /// </summary>
    public bool Severable { get; init; }

    /// <summary>
    /// Combined worn armour protecting this body part; null for a stump, an animal, or when no worn piece covers it.
    /// </summary>
    public PartArmourView? Armour { get; init; }
}

/// <summary>
/// One worn armour piece's contribution to a body part: its shown name and coverage percentage on that part.
/// </summary>
public readonly record struct PartArmourLayer(string Name, int Coverage);

/// <summary>
/// Combined worn armour protection of one body part (<see cref="Combat.ArmourStack.ForPart"/>): overall chance at least one piece covers a blow,
/// expected (average per hit) and full-stack (maximum) cut/blunt/harpoon resistances, expected cut resistance efficiency, and the covering pieces
/// in worn order.
/// </summary>
public sealed record PartArmourView(
    float Coverage,
    float Cut,
    float Blunt,
    float Pierce,
    float CutEfficiency,
    float MaxCut,
    float MaxBlunt,
    float MaxPierce,
    IReadOnlyList<PartArmourLayer> Pieces);

/// <summary>
/// A line of the HUD's stats panel: the label, the value the character fights with and the value it would have unhurt (docs/game/ui-screens.md
/// section 4).
/// </summary>
public readonly record struct HudStatLine(string Label, float Value, float Base)
{
    /// <summary>
    /// The line's tooltip rows (key, value; either may start with a <c>#rrggbb</c> colour tag), empty for none (<see cref="HudTips"/>).
    /// </summary>
    public IReadOnlyList<(string Key, string Value)> Tip { get; init; } = [];
    /// <summary>
    /// A word the line shows in place of the number (an animal's age), null for a number.
    /// </summary>
    public string? Text { get; init; }

    /// <summary>
    /// The stat the line's number stands for, null for a word line: the Meitou inspector shows its trained level and effective change from it,
    /// as the stats window does.
    /// </summary>
    public Meitou.Data.Gameplay.Bodies.StatsEnumerated? Stat { get; init; }
}

/// <summary>
/// The tooltip rows of the information panel's extended lines (<c>FUN_140895350</c>, <see cref="HudTips"/>), and what the run speed's rows need,
/// which the host builds in its speed unit: the stored athletics, the leg factor, the fitted legs' athletics factor, while sneaking the sneak speed
/// cap in units per second, and the gear's run factor (CharStats <c>+0x18</c>).
/// </summary>
public sealed record ExtendedTips(IReadOnlyList<(string Key, string Value)> Athletics, IReadOnlyList<(string Key, string Value)> Strength,
    IReadOnlyList<(string Key, string Value)> Toughness, IReadOnlyList<(string Key, string Value)> Hunger, float StoredAthletics, float LegFactor,
    float RoboticLegs, float? SneakCap,
    float Gear = 1);
/// <summary>
/// What the HUD shows of a selected character besides <see cref="BodyStatus"/> (docs/game/ui-screens.md section 4): the blood in units and its
/// capacity, the bleeding rate, the encumbrance factor (1 unburdened) and the stats panel's lines.
/// </summary>
public sealed record HudView(float Blood, float BloodCapacity, float Bleeding, float Encumbrance, IReadOnlyList<HudStatLine> Stats,
    ExtendedStats? Extended = null)
{
    /// <summary>
    /// The race's <c>bleed rate</c> multiplier (the Blood row's tooltip).
    /// </summary>
    public float BleedRate { get; init; } = 1;
    /// <summary>
    /// The stomach store (<see cref="Bodies.MedicalState.Fed"/>); above 0 the Hunger row shows <c>&gt;</c>.
    /// </summary>
    public float Fed { get; init; }
    /// <summary>
    /// The race's <c>is robot</c>: the medical panel shows Oil and skips the Hunger row unless <see cref="RaceHungerRate"/> is above 0.
    /// </summary>
    public bool Robot { get; init; }
    /// <summary>
    /// The race's <c>hunger rate</c> after modifiers (<see cref="Meitou.Data.Gameplay.Bodies.RaceData.HungerRate"/>): a robot race above 0 still
    /// gets hungry and shows the Hunger row.
    /// </summary>
    public float RaceHungerRate { get; init; }
    /// <summary>
    /// The extended lines' tooltips; null when <see cref="Extended"/> is.
    /// </summary>
    public ExtendedTips? ExtendedTips { get; init; }
    /// <summary>
    /// The state panel's "Current Skill" line (null: the line is empty).
    /// </summary>
    public CurrentSkillView? Skill { get; init; }
    /// <summary>
    /// The KO point of every shown character (<c>MedicalState.KoPoint</c>): <see cref="Extended"/> has it only for the player and the inspected one.
    /// Null without game constants.
    /// </summary>
    public float? KoPoint { get; init; }
    /// <summary>
    /// The blood under which the character is out now (<c>MedicalState.BloodDownBelow</c>: 0, or -25 with the blood-loss trauma flag while conscious
    /// or a fresh stump while out): the Meitou UI's Blood line.
    /// </summary>
    public float BloodDownBelow { get; init; }
    /// <summary>
    /// The hunger under which starvation knocks the character out (<c>MedicalState.StarvationKoThreshold</c> with its toughness and stomach); null
    /// without game constants. At or below 0 it never does.
    /// </summary>
    public float? StarvationKoPoint { get; init; }
    /// <summary>
    /// The stats window's "Stats Affected" numbers by stat (<see cref="HudTips.StatsWindow"/>); stats without numbers are absent.
    /// </summary>
    public IReadOnlyDictionary<Meitou.Data.Gameplay.Bodies.StatsEnumerated, IReadOnlyList<StatReadout>>? StatReadouts { get; init; }
    /// <summary>
    /// The character's race display name (<see cref="Meitou.Data.Gameplay.Bodies.RaceData.Name"/>).
    /// </summary>
    public string? RaceName { get; init; }
    /// <summary>
    /// Effective skill values by stat number after gear, injury, hunger, encumbrance, weather and stance modifiers
    /// (<see cref="HudTips.EffectiveSkills"/>); empty when unavailable.
    /// </summary>
    public IReadOnlyList<float> EffectiveSkills { get; init; } = [];
}

/// <summary>
/// A stats window row's English label (as the exe writes it, without the leading "-"), its value and whether the row is in Main (the label and value
/// of "Knockout point:").
/// </summary>
public readonly record struct StatReadout(string Label, string Value, bool Main = false);
/// <summary>
/// The state panel's "Current Skill" line (docs/game/ui-screens.md section 4): the skill the job uses, labelled by its stat name (<see cref="Label"/>
/// null), or a fallback with its own label (the drawn weapon's class, Athletics, Stealth, Swimming). <see cref="Value"/> is the level, or for
/// Swimming the swim speed in units per second (<see cref="Speed"/>); <see cref="Penalised"/> shows it Bad. The tooltip: <see cref="Terms"/> for the
/// job skill, else the fallback's own breakdown.
/// </summary>
public readonly record struct CurrentSkillView(Meitou.Data.Gameplay.Bodies.StatsEnumerated Stat, string? Label, float Value, bool Penalised = false,
    bool Speed = false,
    SkillTerms? Terms = null)
{
    /// <summary>
    /// The trained level the value is compared with (Stealth: "{v} ({d})" Bad when lower, Good when higher); null shows the value alone.
    /// </summary>
    public float? Base { get; init; }
    /// <summary>
    /// A melee weapon class line's "Damage:" (its blow's terms summed).
    /// </summary>
    public float? Damage { get; init; }
    /// <summary>
    /// The "Accuracy Error:" line's tooltip terms (null: none).
    /// </summary>
    public AccuracyTerms? Accuracy { get; init; }
    /// <summary>
    /// The Stealth line's terms (null: none).
    /// </summary>
    public StealthTerms? Stealth { get; init; }
    /// <summary>
    /// The Athletics line's terms (null: none).
    /// </summary>
    public AthleticsTerms? Athletics { get; init; }
    /// <summary>
    /// The Swim line's terms (null: none).
    /// </summary>
    public SwimTerms? Swim { get; init; }
}

/// <summary>
/// The "Accuracy Error:" line's tooltip: the crossbow's deviation at 0 skill, the effective skill and the resulting deviation, in degrees.
/// </summary>
public readonly record struct AccuracyTerms(float Weapon, float Skill, float Deviation);
/// <summary>
/// The Stealth line's tooltip (<c>FUN_14088f9a0</c>): the trained level, the sneaking top speed (units a second), the XP rate, carrying, crawling
/// (+100%, which ends the list), then the encumbrance penalty, the body term, the gear and the fitted legs as signed percentages, and the total (the
/// stealth term x 100).
/// </summary>
public readonly record struct StealthTerms(float Skill, float MaxSpeed, float XpRate, bool Carrying, bool Crawling, int Encumbrance, int Injuries,
    int Gear, int Robotics, float Total);
/// <summary>
/// The Athletics line's tooltip (<c>FUN_14088e780</c>): the trained level, the run value (units a second), the leg injury and encumbrance penalties,
/// the fitted legs as a signed percentage, the gear's run factor (CharStats <c>+0x18</c>, shown when not 1) and the top speed.
/// </summary>
public readonly record struct AthleticsTerms(float Skill, float MaxSpeed, int LegInjury, int Encumbrance, float Gear, int Robotics, float TotalSpeed);
/// <summary>
/// The Swimming line's tooltip (the HUD update): the trained level, the base swim speed, the injuries (legs and arms), hunger, encumbrance and limb
/// items' penalties, both arms broken, and the current swim speed.
/// </summary>
public readonly record struct SwimTerms(float Skill, float MaxSpeed, int Injuries, int Hunger, int Encumbrance, int Robotics, bool BrokenArms,
    float Speed);
/// <summary>
/// The breakdown of a skill's tooltip (<c>FUN_140890b00</c>, docs/game/ui-screens.md section 4): the trained level, then each penalty of the stat
/// multiplier taken alone as (int)((1 - factor) x 100) percent (Robotics below 0 is a bonus), the missing arm penalty (strength only, 0 or 33: (int)
/// of (1 - 0.66) x 100), the effective level and, for perception, the armour's <c>perception bonus</c> (CharStats <c>+0x30</c>).
/// </summary>
public readonly record struct SkillTerms(float Base, int Injuries, int Hunger, int Weather, int Darkness, int Robotics, bool HasRobotics, int Gear,
    int MissingArm, float Total,
    int ArmourBonus = 0)
{
    /// <summary>
    /// The line is Bad when the six terms sum above 2 (the missing arm penalty is not counted).
    /// </summary>
    public bool Penalised => Injuries + Hunger + Weather + Darkness + Robotics + Gear > 2;
}

/// <summary>
/// The information panel's extended lines (docs/game/ui-screens.md section 4): the XP rates as the fraction the panel shows as a percentage
/// (Toughness as a plain multiplier), the KO point (negative HP), the run speed in units per second with the unhurt run value it is measured against,
/// and the hunger rate as a multiple of the race's. <see cref="Resting"/>: in a bed or knocked out, which the hunger rate takes the bed rate for.
/// <see cref="Fighting"/>: in combat mode, where Strength XP is the weapon weight factor of the drawn weapon, or with nothing drawn
/// (<see cref="Fists"/>) 1 - encumbrance, instead of the carrying rate.
/// </summary>
public readonly record struct ExtendedStats(float AthleticsXp, float StrengthXp, float ToughnessXp, float KoPoint, float RunSpeed, float RunValue,
    float HungerRate, bool Resting = false,
    bool Fighting = false, bool Fists = false, float? WorkHungerRate = null, bool Idle = false);
/// <summary>
/// One item of an inventory view: its index, record, name, section, cell and size, quantity, weight and quality.
/// </summary>
public sealed record InventoryItemView(int Index, string Record, string Name, string Section, int X, int Y, int Width, int Height, int Quantity,
    float Weight, float Quality)
{
    /// <summary>
    /// The item's material record (<c>material sid</c>; "" none), which picks its icon.
    /// </summary>
    public string Material { get; init; } = "";
    /// <summary>
    /// The item lies turned a quarter (<see cref="Items.ItemInstance.Rotated"/>): <see cref="Width"/> and <see cref="Height"/> are the turned
    /// footprint's, and the icon is drawn turned.
    /// </summary>
    public bool Rotated { get; init; }
    /// <summary>
    /// The COLOR_DATA it is dyed with (<see cref="Items.ItemInstance.ColourId"/>; "" none), which also picks its icon.
    /// </summary>
    public string Colour { get; init; } = "";

    /// <summary>
    /// Explicit faction dye choice for this item. Null follows the equipment dye setting.
    /// </summary>
    public bool? DyeEnabled { get; init; }
    /// <summary>
    /// How full the item is (0 to 1, <see cref="Items.ItemInstance.ChargeFraction"/>); null: no charge bar.
    /// </summary>
    public float? Charge { get; init; }
    /// <summary>
    /// The item's manufacturer record (<c>company sid</c>; "" none), its model level and its charges (what the tooltip shows).
    /// </summary>
    public string Company { get; init; } = "";
    /// <summary>
    /// The smith who crafted the item (<see cref="Items.ItemInstance.Crafter"/>; "" none).
    /// </summary>
    public string Crafter { get; init; } = "";
    /// <summary>
    /// The clan of the smith who crafted the item, as named when it was made (<see cref="Items.ItemInstance.CrafterClan"/>; "" not stamped).
    /// </summary>
    public string CrafterClan { get; init; } = "";
    /// <summary>
    /// The players of that clan when the item was made (<see cref="Items.ItemInstance.CrafterPlayers"/>; "" not stamped).
    /// </summary>
    public string CrafterPlayers { get; init; } = "";
    /// <summary>
    /// The item's shared code-mod mark (<see cref="Items.ItemInstance.ModTag"/>; "" none).
    /// </summary>
    public string ModTag { get; init; } = "";
    /// <summary>
    /// The item's code-mod marks as stored (<see cref="Items.ItemInstance.Tags"/>; "" none), carried into the window's click tokens.
    /// </summary>
    public string Tags { get; init; } = "";
    /// <summary>
    /// The item's model level (see <see cref="Company"/>).
    /// </summary>
    public int Level { get; init; }
    /// <summary>
    /// The item's charges (see <see cref="Company"/>).
    /// </summary>
    public float Charges { get; init; }
    /// <summary>
    /// The item's most charges (see <see cref="Company"/>).
    /// </summary>
    public float MaxCharges { get; init; }
    /// <summary>
    /// The faction the item counts as stolen from for its holder (<see cref="Items.ItemInstance.IsStolenFor"/>), -1 when it is not stolen.
    /// </summary>
    public int StolenFrom { get; init; } = -1;
    /// <summary>
    /// The name of the character a stolen item was taken from (<see cref="Items.ItemInstance.Owner"/>; <see cref="CharacterTable.OwnerNameOf"/>), ""
    /// when that character is not in the world, null when the item is not stolen or its mark names no character: the tooltip's <c>Stolen from:</c>.
    /// </summary>
    public string? StolenOwner { get; init; }
    /// <summary>
    /// The item's <c>unique</c> flag (<see cref="Items.ItemInstance.Unique"/>): the tooltip's [Unique] row.
    /// </summary>
    public bool Unique { get; init; }
    /// <summary>
    /// The faction whose uniform the piece is (<see cref="Items.ItemInstance.Uniform"/>, the faction record id; "" none): the tooltip's
    /// <c>Faction Uniform:</c> row.
    /// </summary>
    public string Uniform { get; init; } = "";
    /// <summary>
    /// How many items a bag holds (-1: not a bag); an empty one's tooltip name ends in " (empty)".
    /// </summary>
    public int BagItems { get; init; } = -1;
    /// <summary>
    /// The chance a take of it goes unseen, for an item of the open loot or container that its opener would steal
    /// (<see cref="Crime.CrimeSystem.StealChanceOf(World, int, int, Items.ItemInstance)"/>): the tooltip's stealing chance. Null otherwise.
    /// </summary>
    public float? StealChance { get; init; }

    /// <summary>
    /// The item's own lock (shackles; <see cref="Items.ItemLockView.Of"/>), for its tooltip's State and Strength rows; null for an item without one.
    /// </summary>
    public Items.ItemLockView? Lock { get; init; }

    /// <summary>
    /// The view of <paramref name="item"/> as item <paramref name="index"/> of a window: everything the item itself says, none of what depends on
    /// its holder (stolen marks, stealing chance). A field read here is also recorded by <c>MachineViewCache.RecordItem</c>; keep them in step.
    /// </summary>
    public static InventoryItemView Of(int index, Items.ItemInstance item) => Of(index, item, null);

    /// <summary>
    /// Compare the fields read by <see cref="Of(int, Items.ItemInstance)"/> before allocating a replacement. Stacks can change in place without
    /// changing the grid. The caller checks the holder's stolen mark separately.
    /// </summary>
    internal bool Matches(int index, Items.ItemInstance item, float? chance) =>
        Index == index && Record == item.Record && Name == item.Name && Section == item.Section
        && X == item.X && Y == item.Y && Width == item.Width && Height == item.Height && Quantity == item.Quantity
        && Weight.Equals(item.Weight) && Quality.Equals(item.Quality) && Nullable.Equals(StealChance, chance)
        && Material == item.MaterialId && Rotated == item.Rotated && Colour == item.ColourId && DyeEnabled == item.DyeEnabled
        && Nullable.Equals(Charge, item.ChargeFraction) && Company == item.CompanyId && Crafter == item.Crafter
        && CrafterClan == item.CrafterClan && CrafterPlayers == item.CrafterPlayers && ModTag == item.ModTag && Tags == item.Tags
        && Level == item.Level && Charges.Equals(item.Charges) && MaxCharges.Equals(item.MaxCharges) && Unique == item.Unique
        && Uniform == item.Uniform && BagItems == (item.Contents?.Items.Count ?? -1) && Lock == Items.ItemLockView.Of(item);

    /// <summary>
    /// Includes the viewer's steal chance in the initial view so an inventory publish needs no second copy for it.
    /// </summary>
    internal static InventoryItemView Of(int index, Items.ItemInstance item, float? stealChance) =>
        new(index, item.Record, item.Name, item.Section, item.X, item.Y, item.Width, item.Height, item.Quantity, item.Weight, item.Quality)
        {
            StealChance = stealChance,
            Material = item.MaterialId,
            Rotated = item.Rotated,
            Colour = item.ColourId,
            DyeEnabled = item.DyeEnabled,
            Charge = item.ChargeFraction,
            Company = item.CompanyId,
            Crafter = item.Crafter,
            CrafterClan = item.CrafterClan,
            CrafterPlayers = item.CrafterPlayers,
            ModTag = item.ModTag,
            Tags = item.Tags,
            Level = item.Level,
            Charges = item.Charges,
            MaxCharges = item.MaxCharges,
            Unique = item.Unique,
            Uniform = item.Uniform,
            BagItems = item.Contents?.Items.Count ?? -1,
            Lock = Items.ItemLockView.Of(item),
        };
}

/// <summary>
/// An inventory as a window shows it: the grid's size, the backpack's (0: none) and the items.
/// </summary>
public sealed record InventoryView(int Width, int Height, int BagWidth, int BagHeight, IReadOnlyList<InventoryItemView> Items)
{
    /// <summary>
    /// The holder's carry capacity (null: none shown).
    /// </summary>
    public float? CarryCapacity { get; init; }
    /// <summary>
    /// The weight of the items.
    /// </summary>
    public float TotalWeight { get; init; }
    /// <summary>
    /// The holder's encumbrance factor (<see cref="Bodies.Encumbrance.Factor"/>, 1 unburdened): the window's burden word, for a looted body too
    /// (which has no HUD view).
    /// </summary>
    public float Burden { get; init; } = 1;
}

/// <summary>
/// A character as the renderer needs it after one tick; <c>Appearance</c> is null for one that is simulated but has nothing to draw (a failed build,
/// a world without looks): the host shows a marker (docs/simulation.md, "Threading", step 8).
/// </summary>
public sealed class CharacterSnapshot
{
    /// <summary>
    /// A snapshot with every member at its default: the values the viewer's members are reset to (<see cref="CloneNeutral"/>).
    /// </summary>
    static readonly CharacterSnapshot NeutralValues = new();

    /// <summary>
    /// The public trader flag excludes human traders whose shop belongs to a particular faction.
    /// </summary>
    internal bool NeutralTrader => IsTrader && !IsPlayer;

    /// <summary>
    /// A snapshot to be filled by the publish (<see cref="World"/> reuses each one, docs/simulation.md "Snapshots").
    /// </summary>
    internal CharacterSnapshot() { }

    /// <summary>
    /// A snapshot made by hand (tests, tools).
    /// </summary>
    public CharacterSnapshot(CharacterId id, CharacterAppearance? appearance, Vector3 position, float yaw, IReadOnlyList<AnimationLayer> animations) =>
        (Id, Appearance, Position, Yaw, Animations) = (id, appearance, position, yaw, animations);

    /// <summary>
    /// A copy of this snapshot with every member as it is (a replica's copy-on-write step: a published snapshot is never changed).
    /// </summary>
    internal CharacterSnapshot Copy() => (CharacterSnapshot)MemberwiseClone();

    /// <summary>
    /// A copy of this snapshot with the members of the viewer's buckets (<see cref="SnapshotBucket.Faction"/>, <see cref="SnapshotBucket.Seat"/>,
    /// <see cref="SnapshotBucket.Derived"/>) at their neutral values, the values of a viewer with no faction and an empty seat: the public members as
    /// they are, the others as every viewer who does not single the character out gets them. The one place that says which members those are; the
    /// copy is then filled for a viewer (<c>World.ForViewer</c>). Shares the lists and views of this snapshot, so it holds as long as this one does
    /// (docs/simulation.md "Snapshots").
    /// </summary>
    internal CharacterSnapshot CloneNeutral(SeatSnapshotBuffer? buffer = null)
    {
        var c = buffer?.Copy(this) ?? Copy();
        c.ResetSeatMembers();
        c.ResetFactionMembers();

        // A human character's activity line is the same for every viewer, a faction shop's trader flag is its faction's, so neutral keeps the first
        // and drops the second.
        c.Activity = IsPlayer ? Activity : null;
        c.IsTrader = NeutralTrader;
        return c;
    }

    /// <summary>
    /// Sets the <see cref="SnapshotBucket.Seat"/> members (but the activity line, <see cref="CloneNeutral"/>) to their defaults.
    /// </summary>
    void ResetSeatMembers()
    {
        var n = NeutralValues;
        (Selected, FirstSelected, Inspected) = (n.Selected, n.FirstSelected, n.Inspected);
        (Skills, AllSkills, StoredSkills, SkillXpMultipliers, HealthParts) = (n.Skills, n.AllSkills, n.StoredSkills, n.SkillXpMultipliers, n.HealthParts);
        (ClosedSlots, HiddenSlots, HeadgearHair, Hud, Meters, ModSkills, Effects, ItemGrid) =
            (n.ClosedSlots, n.HiddenSlots, n.HeadgearHair, n.Hud, n.Meters, n.ModSkills, n.Effects, n.ItemGrid);
        (Path, PathExact, Bounties, Disguise, Status, KidnapVictim) = (n.Path, n.PathExact, n.Bounties, n.Disguise, n.Status, n.KidnapVictim);
        (ShacklesLocked, ShackleLevel, ShacklesOpen, CanBeShackled) = (n.ShacklesLocked, n.ShackleLevel, n.ShacklesOpen, n.CanBeShackled);
        (CarriesShackles, HasMedkit, HasSplintKit) = (n.CarriesShackles, n.HasMedkit, n.HasSplintKit);
        (StealthKoChance, KidnapChance, RangedLine, BedRecoveryRate) = (n.StealthKoChance, n.KidnapChance, n.RangedLine, n.BedRecoveryRate);
        (CanTalk, CanTalkAsCustomer, RegardsLeadFriendly, BossImmune) = (n.CanTalk, n.CanTalkAsCustomer, n.RegardsLeadFriendly, n.BossImmune);
        CanStealthKo = n.CanStealthKo;
    }

    /// <summary>
    /// Sets the <see cref="SnapshotBucket.Faction"/> members (but the trader flag, <see cref="CloneNeutral"/>) and the faction's derived one to their
    /// defaults.
    /// </summary>
    void ResetFactionMembers()
    {
        InPlayerBuilding = NeutralValues.InPlayerBuilding;
        FightsPlayer = NeutralValues.FightsPlayer;
        HostileToPlayer = NeutralValues.HostileToPlayer;
        OwnAppearance = NeutralValues.OwnAppearance;
    }

    /// <summary>
    /// The character.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public CharacterId Id { get; internal set; }
    /// <summary>
    /// Its look (null: nothing to draw).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public CharacterAppearance? Appearance { get; internal set; }

    /// <summary>
    /// Its look with hidden equipment slots omitted, when the viewer has a cosmetic override. Null uses the public look.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Faction)]
    public CharacterAppearance? OwnAppearance { get; internal set; }

    /// <summary>
    /// The body regions the code mods' live layers hide this tick (<see cref="CharacterCold.DrawnHiddenRegions()"/>, docs/modding.md "Hidden body
    /// regions"), drawn on top of the look's own <see cref="CharacterAppearance.HiddenRegions"/>; none without a layer.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public BodyRegions HiddenRegions { get; internal set; }

    /// <summary>
    /// The body regions the code mods' live layers show this tick whatever hides them (<see cref="CharacterCold.DrawnShownRegions()"/>,
    /// docs/modding.md "Hidden body regions"): taken off the look's <see cref="CharacterAppearance.HiddenRegions"/> and <see cref="HiddenRegions"/>
    /// when drawn; none without a layer.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public BodyRegions ShownRegions { get; internal set; }

    /// <summary>
    /// The look to draw for the viewer: <see cref="OwnAppearance"/> when present, else <see cref="Appearance"/>.
    /// </summary>
    public CharacterAppearance? DrawnLook() => OwnAppearance ?? Appearance;
    /// <summary>
    /// Where it stands.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public Vector3 Position { get; internal set; }
    /// <summary>
    /// The way it faces.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public float Yaw { get; internal set; }
    /// <summary>
    /// The animations playing on it.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public IReadOnlyList<AnimationLayer> Animations { get; internal set; } = [];
    /// <summary>
    /// Compact animation intent published by a server running with <see cref="ServerScaling.AnimationProxy"/> (null otherwise), from which a replica
    /// runs <see cref="Movement.AnimationSystem"/> locally.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public Movement.AnimationIntent? AnimationIntent { get; internal set; }
    /// <summary>
    /// The list <see cref="Animations"/> is published into when the animation system runs the character: owned by this snapshot, refilled on each
    /// publish.
    /// </summary>
    [Replication.WireIgnore]
    internal readonly List<AnimationLayer> Layers = [];
    /// <summary>
    /// The facing the body is drawn at (<see cref="CharacterAnimation.DrawYaw"/>: it follows <see cref="Yaw"/> at a limited rate); NaN when the
    /// character has none yet (draw <see cref="Yaw"/>).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public float DrawYaw { get; internal set; } = float.NaN;
    /// <summary>
    /// The owner faction (a position in the world's faction list; -1 none), for debug markers.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public int Faction { get; internal set; } = -1;
    /// <summary>
    /// A weapon is in hand (<c>CharacterCold.DrawnWeapon</c>): the renderer shows the drawn weapon meshes instead of the sheathed one.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public bool WeaponDrawn { get; internal set; }
    /// <summary>
    /// The weapon in hand is the crossbow (ranged combat): the renderer shows the crossbow in the hands and the melee weapon sheathed.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public bool RangedDrawn { get; internal set; }
    /// <summary>
    /// The melee weapon in hand is the back one (<see cref="Combat.Fighter.WeaponIsBack"/>): its drawn meshes show, the hip one's sheathed.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public bool BackDrawn { get; internal set; }
    /// <summary>
    /// A corpse with flies (<see cref="CharacterCold.HasFlies"/>): the host shows the Fly-Particle effect and plays the Corpse Flies ambient at it.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public bool HasFlies { get; internal set; }
    /// <summary>
    /// The bolts loaded in its crossbow (<see cref="CharacterCold.CrossbowShots"/>).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public int CrossbowShots { get; internal set; }
    /// <summary>
    /// The bolts stuck in the character (<see cref="CharacterCold.StuckBolts"/>).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public IReadOnlyList<StuckBolt> StuckBolts { get; internal set; } = [];
    /// <summary>
    /// The character's name.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public string Name { get; internal set; } = "";
    /// <summary>
    /// The CHARACTER or ANIMAL_CHARACTER record it was made from (<see cref="CharacterCold.RecordId"/>).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public string RecordId { get; internal set; } = "";
    /// <summary>
    /// The character's squad (-1: none).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public int SquadId { get; internal set; } = -1;
    /// <summary>
    /// Whether the character leads a squad of more than one member (its squad's acting leader, or designated leader while nobody else stands).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public bool IsSquadLeader { get; internal set; }
    /// <summary>
    /// Whether the character stands in an unloaded zone and is skipped by the simulation until that zone's navmesh and collision are ready
    /// (<see cref="CharacterHot.Dormant"/>).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public bool Dormant { get; internal set; }
    /// <summary>
    /// One of the player's characters, and whether it is selected.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public bool IsPlayer { get; internal set; }
    /// <summary>
    /// A member of a squad with a shop (right click trades), or of an independent player squad with a shop a code mod gave it while it is awake
    /// and not fighting (<see cref="Trading.TradeSystem.KeepsFactionShop"/>).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Faction)]
    public bool IsTrader { get; internal set; }
    /// <summary>
    /// An NPC trader (<see cref="IsTrader"/>) with no Trade line in its dialogue: the quick right click and the menu's Trade open its trade with no
    /// talk. Any other NPC trades only while it answers a talk (<see cref="CanTalk"/>).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public bool TradesWithoutTalk { get; internal set; }
    /// <summary>
    /// The character's NPC class is Diplomat: <c>isDiplomaticStatus</c> with no biome test (<c>FUN_140796240</c> flag 0), as the standing Pick Up
    /// verb (<c>FUN_1407a6bc0</c>), the Kidnap branch (<c>FUN_140796f80</c>) and the quick right click's talk to a hostile
    /// (<c>FUN_1407fb410</c>) read it.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public bool IsDiplomat { get; internal set; }
    /// <summary>
    /// Whether the player has it selected.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public bool Selected { get; internal set; }
    /// <summary>
    /// Whether it was selected before the rest of the selection (<see cref="PlayerState.Selection"/>'s first): the lead the kidnap chances
    /// are against, and whose carrying a carried body's menu tests.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public bool FirstSelected { get; internal set; }
    /// <summary>
    /// Another faction's character the HUD shows (<see cref="InspectCommand"/>): it carries the same HUD details as a selected one but is not
    /// selected.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public bool Inspected { get; internal set; }
    /// <summary>
    /// The orders panel's toggles and the move speed mode (<see cref="CharacterCold.Orders"/>, <see cref="CharacterCold.RunSpeed"/>).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public CharacterOrders Orders { get; internal set; }
    /// <summary>
    /// The move speed mode (see <see cref="Orders"/>).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public byte RunSpeed { get; internal set; } = SpeedMode.Free;
    /// <summary>
    /// The job list (<see cref="CharacterCold.Jobs"/>), first = highest priority.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public IReadOnlyList<Production.PermaJob> Jobs { get; internal set; } = [];
    /// <summary>
    /// Each job's stuck cause, aligned with <see cref="Jobs"/> (<see cref="CharacterCold.StuckJobs"/>); empty when none is shown.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public IReadOnlyList<Production.JobStuck> JobsStuck { get; internal set; } = [];
    /// <summary>
    /// The path being followed from the next waypoint, for selected and inspected characters only (the host's F11 path view draws it).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public IReadOnlyList<Vector3> Path { get; internal set; } = [];
    /// <summary>
    /// The index into <see cref="Path"/> where its provisional long-range part begins (<see cref="CharacterCold.PathExact"/>; past the end: none).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public int PathExact { get; internal set; } = int.MaxValue;
    /// <summary>
    /// Null for a character without a body (an animal).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public BodyStatus? Body { get; internal set; }
    /// <summary>
    /// The stat-driven body of a person (not a robot, not an animal), from its current stats and hunger; null for the others.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public BodyBuild? Build { get; internal set; }
    /// <summary>
    /// A selected character's bounties, one line per faction that wants it (empty for the others and for one nobody wants).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public IReadOnlyList<Crime.BountyLine> Bounties { get; internal set; } = [];
    /// <summary>
    /// Slave (state 1), escaped slave (state 2) or ex-slave (state 3) with its owner's name and lie-low facts, for the status lines of the bounty
    /// panel's tooltip (docs/game/ui-screens.md section 4) and the data panel; null otherwise.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public SlaveView? Slave { get; internal set; }
    /// <summary>
    /// The disguise of one of the player's characters while it has a level or a blown cooldown (<see cref="Crime.ArrestSystem"/>); null otherwise.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public DisguiseView? Disguise { get; internal set; }
    /// <summary>
    /// The status line ahead of the bounty (docs/game/ui-screens.md section 4, <c>FUN_1405d4260</c>): campaign leader, kidnapped, committing a crime,
    /// escaped prisoner; null for none.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public StatusView? Status { get; internal set; }
    /// <summary>
    /// The kidnap victim flag (<see cref="CharacterCold.KidnapVictim"/>), which shows the bounty panel by itself (<c>MainBarGUI</c>
    /// <c>FUN_1407211b0</c>); false for a character published without detail.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public bool KidnapVictim { get; internal set; }
    /// <summary>
    /// A selected character's trained stats (the host formats them); null for the others and for a character without stats.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Derived)]
    public SkillSummary? Skills { get; internal set; }
    /// <summary>
    /// A selected or inspected character's skills, by stat (empty for the others).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public IReadOnlyList<float> AllSkills { get; internal set; } = [];
    /// <summary>
    /// A selected or inspected character's trained levels, by stat number, without modifiers (<see cref="Bodies.CharacterStats.Stored"/>; the debug
    /// Edit characters window's values); empty for the others.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public IReadOnlyList<float> StoredSkills { get; internal set; } = [];
    /// <summary>
    /// A selected or inspected character's race XP multipliers, by stat (empty for the others).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public IReadOnlyList<float> SkillXpMultipliers { get; internal set; } = [];
    /// <summary>
    /// A selected or inspected character's health panel rows (empty for the others).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public IReadOnlyList<HealthPartView> HealthParts { get; internal set; } = [];
    /// <summary>
    /// The limbs' states (<c>MedicalState.LimbBits</c>: limb slot k's <c>LimbState</c> in bits 2k..2k+1; 0 when every limb is the original).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public int LimbBits { get; internal set; }
    /// <summary>
    /// The blood each of the first 8 body parts shows (<c>FUN_140530b30</c>: 1 - clamp((flesh - stun + bandage) / max, 0, 1), byte k = part k as 0 to
    /// 255; 0: unhurt).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public ulong BloodAmounts { get; internal set; }
    /// <summary>
    /// The speed (world units/s) the blow that last put it down gave its ragdoll (<c>CharacterCold.Knockdown</c>; Meitou); a cut-off head is thrown
    /// with it.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public Vector3 Knockdown { get; internal set; }
    /// <summary>
    /// The parts the character wants ragdolled and its last knockdown (<see cref="CharacterCold.RagdollView"/>), for a replica's own ragdolls; null:
    /// none wanted and never knocked down.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public Ragdolls.RagdollView? RagdollInfo { get; internal set; }
    /// <summary>
    /// The equipment sections disabled for the character (<see cref="Items.InventoryCommands.SectionClosed"/>; empty for most).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public IReadOnlyList<string> ClosedSlots { get; internal set; } = [];
    /// <summary>
    /// The equipment sections hidden visually on this character (<see cref="CharacterCold.HiddenSlots"/>; empty for most).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public IReadOnlyList<string> HiddenSlots { get; internal set; } = [];
    /// <summary>
    /// Per-character override for hair visibility while wearing headgear (<see cref="CharacterCold.HeadgearHair"/>).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public HeadgearHairMode HeadgearHair { get; internal set; }
    /// <summary>
    /// The HUD's numbers for a selected character (null for the others).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public HudView? Hud { get; internal set; }
    /// <summary>
    /// The code mods' medical-panel readings of a selected or inspected character (<see cref="CharacterCold.Meters"/>, copied); empty otherwise.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public IReadOnlyList<Bodies.MeterReading?> Meters { get; internal set; } = [];
    /// <summary>
    /// A selected or inspected character's levels in the code mods' skills, by <see cref="Bodies.ModSkills.All"/> order; empty otherwise.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public IReadOnlyList<float> ModSkills { get; internal set; } = [];
    /// <summary>
    /// A selected or inspected character's status effects from the code mods (docs/modding.md "Status effects"), in registration order; empty
    /// otherwise.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public IReadOnlyList<Bodies.StatusEffectView> Effects { get; internal set; } = [];
    /// <summary>
    /// The inventory of a character a window can show (null for the others): of the selection, the first by slot, the lead and the selected
    /// opener of the open loot or container window (every selected one with <see cref="Player.PlayerState.AllSelectedGrids"/>); the open loot's
    /// body; the open trade's held customer; a player character whose pinned inventory is shown.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public InventoryView? ItemGrid { get; internal set; }
    /// <summary>
    /// The character carrying this one (none when not carried). A carried body has its carrier's position and facing; it is drawn at
    /// <see cref="Carry"/> from them, with the <c>carry me</c> pose.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public CharacterId CarriedBy { get; internal set; } = CharacterId.None;
    /// <summary>
    /// Whether this character is currently carried following an accepted pick-up offer (<see cref="Carrying.CarryOffers"/>), so its player may
    /// release itself at any time (<see cref="Factions.ReleaseCarriedCommand"/>).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public bool CarriedByConsent { get; internal set; }
    /// <summary>
    /// The carrier whose mod holds the character in place (none: not held; <see cref="Carriers.CharacterHold"/>).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public Carriers.CarrierId HeldBy { get; internal set; }
    /// <summary>
    /// Where a carried body hangs, in its carrier's frame (on the carrier's <c>Bip01 L UpperArm</c>); null when not carried.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public Carrying.CarryAttach? Carry { get; internal set; }
    /// <summary>
    /// The lean of the bed it lies in, applied after its yaw (<see cref="Locks.FixtureRegistry.LeanOf"/>: a bed on a slope), or of the carrier it
    /// is held by (<see cref="Carriers.CharacterHold.Lean"/>); null: none.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public Quaternion? Lean { get; internal set; }
    /// <summary>
    /// The bone of another character this one is drawn on (<see cref="CharacterCold.DrawAnchor"/>); null: none.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public DrawAnchor? Anchor { get; internal set; }
    /// <summary>
    /// Display-only world root pose set by an active <see cref="Carriers.ModClip.Drawn"/>; null: drawn at <see cref="Position"/>. Does not change
    /// simulation position or <see cref="Position"/>.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public Carriers.ModClipPose? DrawnPose { get; internal set; }
    /// <summary>
    /// The rigid meshes code mods hang on its bones (<see cref="CharacterCold.BoneMeshes"/>); empty: none.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public IReadOnlyList<BoneMesh> BoneMeshes { get; internal set; } = [];
    /// <summary>
    /// The ITEM (string id) held in the <c>hands</c> point while operating: the functionality's <c>special tool</c>
    /// (docs/game/buildings-production.md "Production"); null for none.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public string? HeldTool { get; internal set; }
    /// <summary>
    /// The limb (ITEM string id) an animal holds in its <c>mouth</c> point (<see cref="CharacterCold.Mouth"/>); null for none.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public string? Mouth { get; internal set; }
    /// <summary>
    /// The skin tone of the character that limb was cut from (<see cref="CharacterCold.MouthTone"/>).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public Vector3 MouthTone { get; internal set; }
    /// <summary>
    /// While it works a machine (playing its clip): the functionality whose <c>animation events</c> sound on that clip; null otherwise. Display only.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public WorkEvents? WorkEvents { get; internal set; }
    /// <summary>
    /// The size the body is drawn at: an animal's lerp(age, <c>scale min</c>, <c>scale max</c>) (its <c>MedicalState.ScaleK</c>), 1 for people.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public float Scale { get; internal set; } = 1;
    /// <summary>
    /// A standing person's name tag height (<c>hull size Y</c> 17 plus 5, see <see cref="TagHeight"/>).
    /// </summary>
    public const float PersonTagHeight = 22;
    /// <summary>
    /// How far above the feet its name tag, task bar and speech bubble stand (<see cref="Combat.CombatSystem.NameTagHeight"/>).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public float TagHeight { get; internal set; } = PersonTagHeight;
    /// <summary>
    /// How many times farther than the draw distance D the body is drawn: 7 for a gigantic race (<c>FUN_140539020</c>, Verified), else 1.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public float DrawDistanceScale { get; internal set; } = 1;
    /// <summary>
    /// The movement task (<see cref="CharacterTask"/>); the host's sounds follow building, treating and looting from it.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public CharacterTask Task { get; internal set; }
    /// <summary>
    /// The point its task has it look at this tick (<see cref="LookTargets"/>; the original's <c>Character::lookatPosition</c>); null when none. The
    /// host turns the drawn head toward it (docs/animation.md "Head turning").
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public Vector3? LookAt { get; internal set; }
    /// <summary>
    /// Working on a cage's lock (the picker's order is given and it is in reach or walking there).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public bool PickingLock { get; internal set; }
    /// <summary>
    /// Picking or cutting shackles (a <see cref="Locks.ShackleJob"/> of that work, in reach or walking there): the <c>Character_Unlock</c> loop.
    /// Breaking and putting on have none.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public bool WorkingShackles { get; internal set; }
    /// <summary>
    /// Building, repairing or dismantling at its site this tick (its job used Engineering): not on the walk there or a fetch, as the original's row 2
    /// needs <c>isAtLocation</c>. The <c>Character_Build_Loop</c> plays only then.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public bool Engineering { get; internal set; }
    /// <summary>
    /// Lying in a bed (<see cref="Locks.HeldState.Bed"/>).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public bool InBed { get; internal set; }
    /// <summary>
    /// Where the bed it lies in stands, which the camera looks at (<c>FUN_1405ce680</c>); null out of a bed or while that bed is not in the world.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public Vector3? BedPosition { get; internal set; }
    /// <summary>
    /// Held in a cage or restraint (<see cref="CharacterCold.InSomething"/>).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public bool Imprisoned { get; internal set; }
    /// <summary>
    /// The floor of the bed or cage it is in, when that stores one (<see cref="Locks.Fixture.Floor"/>): the original gives a character held in one
    /// that building's floor (docs/formats/collision.md "Floor number"); null otherwise.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public Locks.FixtureFloor? HeldFloor { get; internal set; }
    /// <summary>
    /// Imprisoned in a cage whose lock is open (unlocked, broken or level 0): the escape tutorial's success.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public bool CageOpen { get; internal set; }
    /// <summary>
    /// Crawling by choice (<see cref="Bodies.MedicalState.StayingLow"/>, not crippled): the context menu's Stand Up.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public bool StayingLow { get; internal set; }
    /// <summary>
    /// In a fight (<see cref="CharacterCold.InCombat"/>).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public bool InCombat { get; internal set; }
    /// <summary>
    /// Someone sensed at its last look fights it (<see cref="Perception.SenseBlock.ThreatToMe"/> above 0, the original's SensoryData +0x88): the squad
    /// portraits' and squad tabs' danger flash.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public bool Threatened { get; internal set; }
    /// <summary>
    /// A melee swing of its own is in progress (the combat system's attack technique playing, as the animation shows it), for a mod's weapon
    /// effects (docs/modding.md "Trails"). Display only.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public bool Attacking { get; internal set; }
    /// <summary>
    /// In combat mode (<c>Character::isInCombatMode(1, 1)</c>, <see cref="Combat.CombatSystem.IsInCombatMode"/>): the portrait's <c>Combat</c>
    /// overlay.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public bool CombatMode { get; internal set; }
    /// <summary>
    /// An NPC whose fight's target is one of the viewer's faction's characters, whatever its faction thinks of the player's (a robbery a dialogue
    /// line started, a retaliation). Another human faction's fight, an ally's too, does not count: each viewer gets its own faction's value.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Faction)]
    public bool FightsPlayer { get; internal set; }
    /// <summary>
    /// Looting its body is no theft in the pointer's eyes (<c>search</c> instead of <c>scavenge</c>): it is a bandit or a slave (NPC class 8 / 6), or
    /// its faction is not real (<c>FUN_1407fb410</c>, docs/game/ui-input.md "Quick right click").
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public bool NoLootGuilt { get; internal set; }
    /// <summary>
    /// Wears shackles (<see cref="Items.ItemInstance.IsLocked"/>) in the boots or armour section, locked or not: the portrait's <c>Slave</c> overlay.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public bool Shackled { get; internal set; }
    /// <summary>
    /// Its worn shackles are locked (<see cref="Locks.LockSystem.WornShackles"/>): the context menu offers Unlock Shackles, Use Tools and Use
    /// Strength. Set for a selected, inspected or pointed character only (<see cref="PlayerState.Pointed"/>).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public bool ShacklesLocked { get; internal set; }
    /// <summary>
    /// The level of its worn shackles' lock while <see cref="ShacklesLocked"/> (0 otherwise): the Unlock Shackles row shows its pick chance.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public int ShackleLevel { get; internal set; }
    /// <summary>
    /// A player character wearing open shackles (<see cref="Locks.LockSystem.OpenShackles"/>): the context menu offers Take off Shackles. Pointed
    /// only, as <see cref="ShacklesLocked"/>.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public bool ShacklesOpen { get; internal set; }
    /// <summary>
    /// Alive, down or caged and wearing no shackles (<see cref="Locks.LockSystem.CanBeShackled"/>): the context menu offers Put on Shackles to a
    /// selection that carries some. Pointed only, as <see cref="ShacklesLocked"/>.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public bool CanBeShackled { get; internal set; }
    /// <summary>
    /// A selected character carrying unworn shackles (<see cref="Locks.LockSystem.CarriedShackles"/>).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public bool CarriesShackles { get; internal set; }
    /// <summary>
    /// A selected character for whom First Aid or Repairs would find a kit now (<see cref="FirstAid.FirstAidSystem.MedkitAtHand"/>).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public bool HasMedkit { get; internal set; }
    /// <summary>
    /// A selected character holding its own splint kit (<see cref="FirstAid.FirstAidSystem.SplintKitAtHand"/>).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public bool HasSplintKit { get; internal set; }
    /// <summary>
    /// The number that turns its portrait camera (<see cref="CharacterCold.PortraitSerial"/>).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public uint PortraitSerial { get; internal set; }
    /// <summary>
    /// Its lasting id (<see cref="CharacterCold.LastingId"/>; none until a code mod asked for one), for a mod's interface source, which must not
    /// touch the world.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public LastingId LastingId { get; internal set; }
    /// <summary>
    /// The character this one carries (none when not carrying).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public CharacterId Carrying { get; internal set; } = CharacterId.None;
    /// <summary>
    /// The goal the AI is acting out, in the game's words (<c>Patrolling town</c>, <c>Shopkeeper</c>); null when the AI does not run the character
    /// now, and for anyone not the player's, selected, inspected or pointed.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public string? Activity { get; internal set; }
    /// <summary>
    /// A player character's last decision (<see cref="DecisionSystem.Tracing"/>: which source won and why each one before it could not run); null
    /// while tracing is off. Debug only.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Host)]
    public DecisionTrace? Decision { get; internal set; }
    /// <summary>
    /// The weather effect that hurt this player character last tick and the protection it shows (the status notice, docs/formats/weather.md); None
    /// otherwise. Display only.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public WeatherNotice WeatherNotice { get; internal set; }
    /// <summary>
    /// The protection <see cref="WeatherNotice"/> shows.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public float WeatherNoticeProtection { get; internal set; }
    /// <summary>
    /// A sneaking player character's state for its stealth tag (docs/game/perception.md "Spotting a sneaker"): <see cref="StealthExposure.Detected"/>
    /// seen, <see cref="StealthExposure.Noticed"/> almost seen, anything lower hidden; null when not a sneaking player character.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public StealthExposure? Stealth { get; internal set; }
    /// <summary>
    /// A sneaking player character's light level (<see cref="SightMap.Light"/>) for its tag's light icon; 1 otherwise.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public float Light { get; internal set; } = 1;
    /// <summary>
    /// The floating progress bar over a player character picking a lock (docs/game/locks.md "Lockpicking"), cutting one or training, or the bar a
    /// code mod set (<see cref="CharacterCold.ModTaskBar"/>); null when none.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public TaskBar? Bar { get; internal set; }
    /// <summary>
    /// The chance in per cent that the selection's first sneaking member knocks this character out from behind
    /// (<see cref="Carrying.CarrySystem.StealthKoChance"/>); null when no selected character is sneaking or this one cannot be knocked out (a player
    /// character, or already down), and for anyone not selected, inspected or pointed (<see cref="PlayerState.Pointed"/>): <see cref="CanStealthKo"/>
    /// tells the rest.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public float? StealthKoChance { get; internal set; }
    /// <summary>
    /// A selected character is sneaking and could knock this one out from behind (<see cref="StealthKoChance"/> without the chance): the quick order
    /// and the highlight read it for everyone.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Derived)]
    public bool CanStealthKo { get; internal set; }
    /// <summary>
    /// The chance in per cent that the selection's lead kidnaps this NPC (<see cref="Carrying.CarrySystem.KidnapChance"/>); null for a player
    /// character, with nothing selected, or when not pointed (as <see cref="StealthKoChance"/>).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public float? KidnapChance { get; internal set; }
    /// <summary>
    /// The server keeps this boss from being knocked out from behind or kidnapped in its sleep (<see cref="Carrying.CarrySystem.BossImmune"/>:
    /// both chances are 0, and the pointer's chance label says why); filled for a shown character, as <see cref="StealthKoChance"/>.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public bool BossImmune { get; internal set; }
    /// <summary>
    /// Whether this NPC answers a Talk from the viewer's lead (<see cref="World.CanTalk"/>; the lead is the selected character nearest to it, with
    /// nothing selected the viewer's nearest). Filled fresh for the pointed and inspected NPCs and pre-published (cached per seat) for talkable NPCs
    /// near the seat's view and highlight centre so hovering needs no round-trip.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public bool CanTalk { get; internal set; }
    /// <summary>
    /// Whether this NPC answers a Talk from the viewer's customer: the selected character nearest to it that stands and is no animal (the context
    /// menu's Talk To). Filled fresh for pointed and inspected NPCs and alongside <see cref="CanTalk"/> when the lead is that customer.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public bool CanTalkAsCustomer { get; internal set; }
    /// <summary>
    /// Whether this NPC regards the viewer's lead as friendly (<see cref="World.RegardsFriendly"/>: the green pointer). Filled for pointed and
    /// inspected NPCs.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public bool RegardsLeadFriendly { get; internal set; }
    /// <summary>
    /// The character holds a line it wants to say to the player (<see cref="Dialogue.IDialogueSource.HasInterrupt"/>): its quick right click
    /// pointer is <c>s_talk</c>.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public bool WantsToTalk { get; internal set; }
    /// <summary>
    /// A player character's effective lockpicking (<see cref="Locks.Lockpicking.Skill"/>): the Pick Lock rows' chance column is
    /// <see cref="Locks.Lockpicking.Chance"/> of the lock's level and the lead's skill.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public float LockpickSkill { get; internal set; }
    /// <summary>
    /// Asleep (<see cref="Carrying.CarrySystem.Asleep"/>): not standing, so the menu offers the down verbs (Kidnap among them).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public bool Asleep { get; internal set; }
    /// <summary>
    /// Down as the original counts it (<see cref="CharacterFacts.Down"/>, <c>FUN_1405c9e10</c>): out cold, dead, playing dead or carried. The menu's
    /// down verbs read it.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public bool Down { get; internal set; }
    /// <summary>
    /// Conscious as Set Free's precondition 125 reads it (<see cref="CharacterFacts.Conscious"/>): not dead, out cold or carried.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public bool Conscious { get; internal set; }
    /// <summary>
    /// Awake: not dead or out cold (<see cref="CharacterFacts.Standing"/>), carried or not; the menu's attack and trade targets.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public bool Standing { get; internal set; }
    /// <summary>
    /// An animal, which plans with the animal repertoire (<see cref="CharacterFacts.Animal"/>): the menu offers it only the verbs animals have.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public bool Animal { get; internal set; }
    /// <summary>
    /// Hostile to the player (the interface's Hostile, <c>FUN_14079cbe0</c>, <see cref="CharacterFacts.HostileToPlayer(World, Dialogue.SquadMemory?,
    /// Data.Gameplay.FactionRelations?, SenseBlock?, int, CharacterCold, bool)"/>): never one of the player's faction; its faction is hostile to the
    /// player's, or it fights one of the player's characters, or it regards one of the player's characters it senses as an enemy (slot 125); the
    /// attack pointer and the menu's attack verbs.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Derived)]
    public bool HostileToPlayer { get; internal set; }
    /// <summary>
    /// An <see cref="Carrying.OpenLootOrder"/> may open its inventory (<see cref="Carrying.CarrySystem.Openable"/>: down, playing dead or carried,
    /// the player's own, a sleeper or a prisoner as a pickpocket): the menu's Loot and Trade.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public bool CanOpenInventory { get; internal set; }

    /// <summary>
    /// The inventory opens only because an inventory access filter opens it (<see cref="Carrying.IInventoryAccessFilter"/>): the menu then offers
    /// Inventory on a standing character too, where the game's own rows have none.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public bool ModOpensInventory { get; internal set; }
    /// <summary>
    /// In a cage: whether it is locked and the sentence (null: not imprisoned).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public PrisonView? Prison { get; internal set; }
    /// <summary>
    /// The town turret this character stands at the gun of (the AI's turret goals, arrived and idle); null when it mans none. Read-only, for the
    /// host's turret sounds.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public MannedTurret? Turret { get; internal set; }
    /// <summary>
    /// A selected or inspected character's ranged controller State line (<see cref="Combat.CombatSystem.RangedLineOf"/>); null otherwise.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public Combat.RangedLineView? RangedLine { get; internal set; }
    /// <summary>
    /// A selected or inspected character's bed recovery rate above 1 (<see cref="BodySystem.BedRecoveryRate"/>); null otherwise.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public float? BedRecoveryRate { get; internal set; }
    /// <summary>
    /// Another faction's character, down or asleep, in one of the player's buildings (<see cref="Production.ProductionSystem.InPlayerBuilding"/>):
    /// the menu's Throw out of home.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Faction)]
    public bool InPlayerBuilding { get; internal set; }
    /// <summary>
    /// The hostile NPCs that noticed or detected this sneaking player character in the last 4 s.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public IReadOnlyList<WatcherView> Watchers { get; internal set; } = [];
    /// <summary>
    /// The bones the character's ragdoll sets (<see cref="Ragdolls.RagdollSystem"/>), in the model space of its drawn placement (position, minus the
    /// shape's ground offset, a carried body's <see cref="Carry"/>, facing, size: <see cref="CharacterRigs.Placement"/>), to pose over the animation;
    /// null without a ragdoll. Immutable.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public BonePose? Ragdoll { get; internal set; }
}

/// <summary>
/// A floating progress bar's caption and fill (0..1).
/// </summary>
public readonly record struct TaskBar(string Text, float Progress);

/// <summary>
/// A prisoner's cage and sentence (docs/game/economy.md 11.5): <see cref="Locked"/> the cage is effectively locked; <see cref="Sentence"/> its length
/// in game hours (0: none, so it waits to be released), <see cref="HoursLeft"/> what remains of it.
/// </summary>
public readonly record struct PrisonView(bool Locked, float Sentence, double HoursLeft)
{
    /// <summary>
    /// The faction owning the cage it is in (-1 none) and the cage's fixture id.
    /// </summary>
    public int CageOwner { get; init; }
    /// <summary>
    /// The cage's fixture id (see <see cref="CageOwner"/>).
    /// </summary>
    public string? CageId { get; init; }
    /// <summary>
    /// The cage lock's level, -1 when the character is in no cage with a lock (the State line's "Locked (lvl: N)").
    /// </summary>
    public int LockLevel { get; init; } = -1;
}

/// <summary>
/// The slave state of a character (1 slave, 2 escaped slave, 3 ex-slave; <c>SlaveStateEnum</c>), the name of the faction that owns it ("someone" is
/// the caller's word for none), its "looks like a slave" level in 0..1 (<see cref="Kidnap.CaptiveSystem.LooksLikeSlaveLevel"/>), the whole game
/// hours an escaped slave or ex-slave has left to lie low (<see cref="Locks.FixtureRegistry.SlaveHoursLeft"/>) and whether it has been seen (the
/// recently-wanted marker runs, <see cref="CharacterCold.RecentlyWanted"/>).
/// </summary>
public readonly record struct SlaveView(int State, string Owner, float Looks = 0, int HoursLeft = 0, bool Seen = false)
{
    /// <summary>
    /// The signature before <c>HoursLeft</c> and <c>Seen</c>, kept for code mods built against it (docs/modding.md "API compatibility").
    /// </summary>
    public SlaveView(int state, string owner, float looks)
        : this(state, owner, looks, 0, false)
    {
    }

    /// <summary>
    /// The signature before <c>HoursLeft</c> and <c>Seen</c>, kept for code mods built against it (docs/modding.md "API compatibility").
    /// </summary>
    public void Deconstruct(out int state, out string owner, out float looks)
    {
        state = State;
        owner = Owner;
        looks = Looks;
    }
}

/// <summary>
/// A disguise for the data panel and the health word (docs/game/ui-screens.md "Which lines"): the clothing level, the uniform faction's name, the
/// blown cooldown (seconds), whether it works, and the tooltip's factors (secure location, the looker marks).
/// </summary>
public readonly record struct DisguiseView(float Level, string Faction, float Blown, bool Works, bool Secure, bool SameFaction, bool SlaveOwner,
    bool KnowsMe);

/// <summary>
/// A turret building being manned (<see cref="CharacterSnapshot.Turret"/>): its key (a <see cref="Meitou.Data.World.TownBuilding"/> key, or a player
/// site's id) and BUILDING record, where it stands and faces (0 along +Z, turning towards +X) and its GUN_DATA record. <see cref="Simulated"/>: the
/// combat system runs it, and <see cref="Aim"/> is the point its gun aims at (null: none yet).
/// </summary>
public sealed record MannedTurret(string Key, string BuildingId, Vector3 Position, float Yaw, string GunId)
{
    /// <summary>
    /// Whether the combat system runs it (see the record's remarks).
    /// </summary>
    public bool Simulated { get; init; }
    /// <summary>
    /// The point its gun aims at (null: none yet).
    /// </summary>
    public Vector3? Aim { get; init; }
    /// <summary>
    /// The turning of its parts so far, radians, in <c>TurretGun.Parts</c> order (a simulated turret only); the renderer turns the meshes by it.
    /// </summary>
    public float[]? Angles { get; init; }
}

/// <summary>
/// The trained stats the HUD shows for the selection.
/// </summary>
public readonly record struct SkillSummary(float Attack, float Defence, float Dodge, float Toughness, float Strength, float Athletics);

/// <summary>
/// What a tick publishes for drawing. Unchanged until two more are published (its characters are reused then, docs/simulation.md "Snapshots"): the
/// host keeps the last two and interpolates between them by the frame's alpha, as it does for the camera; a character only in the newer one appears
/// without interpolation.
/// </summary>
public sealed record WorldSnapshot(
    [property: SnapshotBucket(SnapshotBucket.Public)] long Tick,
    [property: SnapshotBucket(SnapshotBucket.Public)] IReadOnlyList<CharacterSnapshot> Characters)
{
    /// <summary>
    /// What the tutorial triggers ask of the viewer's faction's characters (<see cref="Simulation.TutorialFacts"/>).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Faction)]
    public TutorialFacts TutorialFacts { get; init; }
    /// <summary>
    /// Crossbow bolts in flight and stuck in the ground (the renderer may draw them; empty when there are none).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public IReadOnlyList<ProjectileSnapshot> Projectiles { get; init; } = [];
    /// <summary>
    /// What the mods' systems published with this tick (<see cref="ISnapshotSource"/>, in the systems' order; empty without one).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Host)]
    [Replication.WireIgnore]
    public IReadOnlyList<object> Extras { get; init; } = [];
    /// <summary>
    /// The first of <see cref="Extras"/> of type <typeparamref name="T"/>, or null.
    /// </summary>
    public T? Extra<T>() where T : class
    {
        var extras = Extras;
        for (int i = 0; i < extras.Count; i++)
            if (extras[i] is T found) return found;

        return null;
    }
    /// <summary>
    /// The open trade (null: none).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public Trading.TradeView? Trade { get; init; }
    /// <summary>
    /// The open player conversation (null: none).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public Dialogue.ConversationView? Conversation { get; init; }
    /// <summary>
    /// The open character trading window (slave trading, prisoner bail or animal buying; null: none).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public Dialogue.CharacterTradeView? CharacterTrade { get; init; }
    /// <summary>
    /// The lines on show over characters' heads: speech bubbles (empty when nobody speaks).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public IReadOnlyList<Dialogue.SpeechBubble> Speech { get; init; } = [];
    /// <summary>
    /// The last thing a conversation asked the host to do (the host acts on each request object once: ids start again in each world).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public Dialogue.DialogueRequest? DialogueRequest { get; init; }

    /// <summary>
    /// The founding cost and resulting upkeep awaiting confirmation by this seat.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public Construction.OutpostQuote? OutpostQuote { get; init; }

    /// <summary>
    /// The last camera cut to a character starting an announcement for the viewer's faction (the host acts on each cut once; null: none).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Faction)]
    public Dialogue.CameraCut? CameraCut { get; init; }
    /// <summary>
    /// What the player knows of each placed town (<see cref="PlayerState.Towns"/>).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Faction)]
    public IReadOnlyList<TownKnowledge> Towns { get; init; } = [];
    /// <summary>
    /// The camps and nests the player knows (<see cref="PlayerState.Camps"/>).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Faction)]
    public IReadOnlyList<CampView> Camps { get; init; } = [];
    /// <summary>
    /// The factions the player has met (<see cref="PlayerState.KnownFactions"/>) but the dissolved clans (<see cref="Factions.ClanDissolution"/>).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Faction)]
    public IReadOnlySet<int> KnownFactions { get; init; } = NoFactions;
    /// <summary>
    /// The squad AI options (<see cref="PlayerState.SquadAi"/>).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Faction)]
    public SquadAi SquadAi { get; init; } = SquadAi.Defaults;

    /// <summary>
    /// The player faction's custom uniform dye COLOR_DATA id (<see cref="Player.PlayerFaction.FactionColour"/>), or null for default.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Faction)]
    public string? FactionColour { get; init; }
    /// <summary>
    /// The player's squads the player leads, in order (<see cref="SquadManagement.LedSquads"/>), each with its members in squad order (the first
    /// leads).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Faction)]
    public IReadOnlyList<SquadView> PlayerSquads { get; init; } = [];
    /// <summary>
    /// The player's squads the player does not lead (<see cref="Squad.Independent"/>), with their members: clicking one inspects it as another
    /// faction's character is.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Faction)]
    public IReadOnlyList<SquadView> IndependentSquads { get; init; } = [];
    /// <summary>
    /// The player's characters alive, as the faction size cap counts them (<see cref="SquadManagement.FactionHeads"/>): the squads screen's
    /// count and its dismiss rule read it.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Faction)]
    public int FactionHeads { get; init; }
    /// <summary>
    /// The player's characters alive that the faction size cap counts (<see cref="SquadManagement.CappedHeads"/>): the squads screen's faction size.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Faction)]
    public int CappedHeads { get; init; }
    /// <summary>
    /// The active squad's id (<see cref="PlayerState.Squad"/>; -1 none): the squad bar shows it.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public int ActiveSquad { get; init; } = -1;
    /// <summary>
    /// The downed (or the player's own) character whose inventory window is open (<see cref="PlayerState.OpenLoot"/>; its snapshot has the
    /// <see cref="CharacterSnapshot.ItemGrid"/>), and who opened it.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public CharacterId OpenLoot { get; init; } = CharacterId.None;
    /// <summary>
    /// Who opened the loot window (see <see cref="OpenLoot"/>).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public CharacterId LootOpener { get; init; } = CharacterId.None;
    /// <summary>
    /// Who opened the open container's window (<see cref="PlayerState.ContainerOpener"/>); none while no container is open.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public CharacterId ContainerOpener { get; init; } = CharacterId.None;
    /// <summary>
    /// The open container's id or machine's site (<see cref="PlayerState.OpenContainer"/>), null while none is open: the host shows a machine's
    /// window when the world opens it.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public string? OpenContainer { get; init; }
    /// <summary>
    /// How many container or machine windows the world has opened (<see cref="PlayerState.ContainerOpenings"/>).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public int ContainerOpenings { get; init; }
    /// <summary>
    /// The item on the mouse (<see cref="PlayerState.Held"/>), null for none, and the serial of the last held-item command applied
    /// (<see cref="PlayerState.HeldSerial"/>).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public Items.HeldItemView? Held { get; init; }
    /// <summary>
    /// The serial of the last held-item command applied (see <see cref="Held"/>).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public long HeldSerial { get; init; }
    /// <summary>
    /// How often the world closed every inventory window (<see cref="Player.PlayerState.InventoriesClosed"/>).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public long InventoriesClosed { get; init; }
    /// <summary>
    /// Player buildings and sites, in creation order on the server and by visible zone on a replica (docs/simulation.md "Buildings").
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public IReadOnlyList<Construction.BuildingSnapshot> Buildings { get; init; } = [];
    /// <summary>
    /// The floors of the mods' carriers as last published (<see cref="Carriers.CarrierSpaces"/>; Meitou's): build mode places on the open ones.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public IReadOnlyList<Carriers.CarrierFloor> CarrierFloors { get; init; } = [];
    /// <summary>
    /// Building streams in range on a replica, including empty zones. Null for a full world.
    /// </summary>
    internal IReadOnlySet<int>? BuildingView { get; set; }

    /// <summary>
    /// The revision for host caches. A replica can gain or lose sites without the world's structural revision changing.
    /// </summary>
    internal long VisibleBuildingsRevision => BuildingView is null ? BuildingsRevision : ReplicaBuildingsRevision;

    /// <summary>
    /// The replica's local structural revision, assigned before publishing the snapshot.
    /// </summary>
    internal long ReplicaBuildingsRevision { get; set; }

    /// <summary>
    /// Bumped when a building is added, completed, destroyed or removed (not on progress), world-wide.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public long BuildingsRevision { get; init; }
    /// <summary>
    /// The loaded nests' buildings (<see cref="NestBuildings"/>), complete and of the nest's faction, and their revision (bumped when a nest's come
    /// or go).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public IReadOnlyList<Construction.BuildingSnapshot> NestBuildings { get; init; } = [];
    /// <summary>
    /// The standing camps' <c>debris</c> meshes (drawn only); they change with <see cref="NestBuildingsRevision"/>.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public IReadOnlyList<NestMesh> NestMeshes { get; init; } = [];
    /// <summary>
    /// The revision of <see cref="NestBuildings"/>.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public long NestBuildingsRevision { get; init; }
    /// <summary>
    /// The town buildings a town override ruined or stood up again against the level data (<see cref="Locks.FixtureRegistry.Ruins"/>), and their
    /// revision.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public IReadOnlyList<Locks.RuinedBuilding> Ruins { get; init; } = [];
    /// <summary>
    /// The revision of <see cref="Ruins"/>.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public long RuinsRevision { get; init; }
    /// <summary>
    /// The town buildings' conditions below whole that code mods' damage left (<see cref="Locks.FixtureRegistry.Condition"/>), by building key.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public IReadOnlyDictionary<string, float> TownBuildingConditions { get; init; } =
        System.Collections.ObjectModel.ReadOnlyDictionary<string, float>.Empty;
    /// <summary>
    /// The bought town houses drawn without their interior layout (<see cref="Locks.FixtureRegistry.PublishedEmptied"/>), and their revision.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public IReadOnlyList<Meitou.Data.World.TownBuilding> EmptiedHouses { get; init; } = [];
    /// <summary>
    /// The revision of <see cref="EmptiedHouses"/>.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public long EmptiedHousesRevision { get; init; }
    /// <summary>
    /// The player outposts with their power totals (the town panel, docs/game/ui-screens.md "Town panel").
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public IReadOnlyList<Production.OutpostSnapshot> Outposts { get; init; } = [];
    /// <summary>
    /// The level-data towns where the player owns a building, with their power totals (the town panel, negative <see cref="Production.OutpostSnapshot.Number"/>),
    /// then the other factions' outposts where it holds a house, owned or rented (<see cref="Construction.TownLookup.HeldOutposts"/>).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Faction)]
    public IReadOnlyList<Production.OutpostSnapshot> OwnedTowns { get; init; } = [];
    /// <summary>
    /// The sites the player's characters' jobs name (player buildings, resource nodes, town machines, dummies, seats), once each; the same list
    /// while unchanged (docs/modding.md "Work sites").
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public IReadOnlyList<Production.WorkSiteSnapshot> WorkSites { get; init; } = [];
    /// <summary>
    /// The other factions' squads the world map shows (<see cref="Population.MapSquads"/>): campaign platoons and squads hired by the player.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public IReadOnlyList<Population.MapSquadSnapshot> MapSquads { get; init; } = [];

    /// <summary>
    /// Population, resident-faction and hostile-occupier figures for world map place tooltips (<see cref="Population.MapPlacePopulations"/>).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public IReadOnlyList<Population.MapPlacePopulation> MapPlacePopulations { get; init; } = [];
    /// <summary>
    /// Loose items lying in the world (<see cref="Items.GroundItems"/>), oldest first.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public IReadOnlyList<Items.GroundItemSnapshot> GroundItems { get; init; } = [];
    /// <summary>
    /// The containers with an inventory (a building interior's chests and boxes), where they stand.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public IReadOnlyList<Locks.ContainerSpot> Containers { get; init; } = [];
    /// <summary>
    /// The containers of <see cref="Containers"/> a take by the player's faction would steal from, by id (<see cref="Crime.CrimeSystem.TakeIsTheft"/>:
    /// another faction's, not of a <c>not real</c> faction nor a camp, in a building someone of a faction not the player's lives in). Display
    /// only.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public IReadOnlySet<string> TheftContainers { get; init; } = EmptySet;
    /// <summary>
    /// Every bed fixture, for picking (<see cref="Locks.FixtureRegistry.BedSpots"/>).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public IReadOnlyList<Locks.BedSpot> Beds { get; init; } = [];
    /// <summary>
    /// Every town training dummy, for picking (<see cref="Locks.FixtureRegistry.TrainingSpots"/>).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public IReadOnlyList<Locks.TrainingSpot> Dummies { get; init; } = [];
    /// <summary>
    /// Every town chair and throne, for picking.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public IReadOnlyList<Locks.SeatSpot> Seats { get; init; } = [];
    /// <summary>
    /// Every cage fixture, for picking (<see cref="Locks.FixtureRegistry.CageSpots"/>); its occupant is as of this tick.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public IReadOnlyList<Locks.CageSpot> Cages { get; init; } = [];
    /// <summary>
    /// Every door, where its leaf is, for the right click (<see cref="Locks.DoorOrder"/>); its state is in <see cref="Doors"/>.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public IReadOnlyList<Locks.DoorPick> DoorPicks { get; init; } = [];
    /// <summary>
    /// Bumped when an item is dropped or goes: the host diffs <see cref="GroundItems"/> by id when it changes.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public long GroundItemsRevision { get; init; }
    /// <summary>
    /// BUILDING ids the player's research has unlocked (the build menu's list).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Faction)]
    public IReadOnlySet<string> UnlockedBuildings { get; init; } = EmptySet;
    /// <summary>
    /// The doors of the player's buildings and the others that are open, moving, locked or set to lock, by (building instance, index in its
    /// <c>doors</c> list); any other door is closed and unlocked (docs/simulation.md "Cages, beds and locks").
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public IReadOnlyDictionary<(string Building, int Door), Locks.DoorView> Doors { get; init; } = NoDoors;

    /// <summary>
    /// The town houses the player owns (bought ones too, with or without doors); indoor placement checks them.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Faction)]
    public IReadOnlySet<string> OwnedTownBuildings { get; init; } = EmptySet;
    /// <summary>
    /// All outposts, town houses, outpost plots, house leases, and inn rentals involving the viewer's faction for remote plot management
    /// (<see cref="Construction.FactionProperties"/>).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Faction)]
    public IReadOnlyList<Construction.FactionPropertyEntry> FactionProperties { get; init; } = [];

    /// <summary>
    /// Recent property payments and income for this faction, including properties since sold.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Faction)]
    public IReadOnlyList<Data.Save.PropertyTransaction> PropertyLedger { get; init; } = [];
    /// <summary>
    /// The town houses any player's faction owns (<see cref="Locks.FixtureRegistry.PlayedProperties"/>): indoor placement refuses those of another
    /// player's faction.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public IReadOnlySet<string> PlayedTownBuildings { get; init; } = EmptySet;
    /// <summary>
    /// Open player-listed town houses for sale on the global multiplayer market (<see cref="Construction.HouseMarket"/>).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public IReadOnlyList<Construction.HouseMarketListing> HouseListings { get; init; } = [];
    /// <summary>
    /// Every player shop of the world (<see cref="Trading.PlayerShopListing"/>): the HUD's town notice lists those of the town the viewer's
    /// characters enter.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public IReadOnlyList<Trading.PlayerShopListing> PlayerShops { get; init; } = [];
    /// <summary>
    /// Every shop building's sign spot and the sign its owner chose (<see cref="Trading.ShopSignPlacement"/>): the renderer hangs the chosen ones, the
    /// sign picker shows its choice there.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public IReadOnlyList<Trading.ShopSignPlacement> ShopSigns { get; init; } = [];
    /// <summary>
    /// Monotonically incremented whenever <see cref="HouseListings"/> changes.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public long HouseListingsRevision { get; init; }
    /// <summary>
    /// The doors of the building the HUD shows (<see cref="InspectBuildingCommand"/>); null when none is shown or it has no fixtures.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public Locks.BuildingDetail? InspectedBuilding { get; init; }
    /// <summary>
    /// The resource richness of the building the HUD shows (a mine or rock); null for others.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public Production.RichnessView? InspectedRichness { get; init; }
    /// <summary>
    /// The property the building the HUD shows belongs to, as the viewer's faction may give it to another human faction, with what a gift of it
    /// includes (docs/simulation.md "Property transfer"); null for none.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public Construction.PropertyListing? InspectedProperty { get; init; }
    /// <summary>
    /// The abandoned property (a dissolved clan's) the building the HUD shows belongs to, as the viewer's faction may claim it, with what it includes
    /// (docs/simulation.md "Dissolved clans"); null for none.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public Construction.PropertyListing? ClaimableProperty { get; init; }
    /// <summary>
    /// Eminent domain over the house the HUD shows (docs/simulation.md "Eminent domain"): its compensation and any reclaim under notice, as the
    /// viewer's faction sees it; null when nobody could reclaim it or the viewer is not involved.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public Construction.HouseReclaimView? InspectedReclaim { get; init; }
    /// <summary>
    /// The house of an outpost the building the HUD shows is or stands in, as the viewer's faction may sell it on the house market while it owns the
    /// whole outpost (<see cref="InspectedProperty"/> is the outpost then; <see cref="Construction.PropertyTransfers.SaleListingOf"/>); null otherwise.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public Construction.PropertyListing? InspectedSale { get; init; }
    /// <summary>
    /// Whether the building the HUD shows is a gate of another faction's outpost the viewer's faction holds a building in, which it may open and
    /// close (<see cref="Construction.TownLookup.HeldGateTown"/>).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public bool InspectedGateOpens { get; init; }
    /// <summary>
    /// The lease of the house the HUD shows (docs/simulation.md "Renting"), to its landlord and its tenant; null otherwise.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public Construction.HouseLeaseView? InspectedLease { get; init; }
    /// <summary>
    /// The inn rental view of the inspected player-built bed or storage chest (docs/simulation.md "Inn rentals"); null otherwise.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public Construction.InnRentalView? InspectedInnRental { get; init; }
    /// <summary>
    /// The power of the building the HUD shows when it is a level building of a town that draws power; null for others.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public Production.LevelPowerView? InspectedLevelPower { get; init; }
    /// <summary>
    /// The machine whose lines the HUD shows when the building is a town's turret, generator, research bench or crafting bench (its <c>townwork:</c>
    /// machine, or a view of one where none is made yet, <see cref="Production.ProductionSystem.TownMachineOf"/>); null for others.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public Production.MachineSnapshot? InspectedTownMachine { get; init; }
    /// <summary>
    /// The <c>townwork:</c> machine site of the building the HUD shows when it is a standing town building or layout object of the player's faction
    /// (<see cref="Production.ProductionSystem.OwnTownMachineOf"/>): its window opens on selection; null for others.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public string? InspectedOwnMachine { get; init; }
    /// <summary>
    /// The gun numbers of the building the HUD shows when it is a turret (its Stats 1 gun lines); null for others.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public Combat.TurretPanelView? InspectedTurret { get; init; }
    /// <summary>
    /// The machines of the player's complete buildings (docs/simulation.md "Production"), in the order they were made.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public IReadOnlyList<Production.MachineSnapshot> Machines { get; init; } = [];
    /// <summary>
    /// Bumped on every machine change (items, progress, status).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public long MachinesVersion { get; init; }
    /// <summary>
    /// The sections of the mod containers the open mod windows show (<see cref="Items.ShowContainers"/>); empty while none is shown.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public IReadOnlyList<Items.ContainerView> ContainerSections { get; init; } = [];
    /// <summary>
    /// The player's research: levels, queue, rate and what may be queued.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Faction)]
    public Production.ResearchSnapshot Research { get; init; } = Production.ResearchSnapshot.Empty;
    /// <summary>
    /// The crafting stations the Craft tab lists: the player's faction's and its allies' (<see cref="Production.ProductionSystem.CraftStationsView"/>).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Faction)]
    public IReadOnlyList<Production.CraftStationView> CraftStations { get; init; } = [];
    /// <summary>
    /// What each of the player's crafting benches can craft (by site), for the Craft tab.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Faction)]
    public IReadOnlyDictionary<string, IReadOnlyList<Production.CraftOptionView>> Crafts { get; init; } =
        System.Collections.ObjectModel.ReadOnlyDictionary<string, IReadOnlyList<Production.CraftOptionView>>.Empty;
    /// <summary>
    /// Each crafting bench's current smith (by site), for the Craft tab's queue description; a bench nobody has worked has none.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public IReadOnlyDictionary<string, Production.CraftSmithView> Smiths { get; init; } =
        System.Collections.ObjectModel.ReadOnlyDictionary<string, Production.CraftSmithView>.Empty;

    /// <summary>
    /// Identifies the world the snapshot is of (<see cref="World.Epoch"/>): another value after a new game or a load, never 0 for a published one.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public long Epoch { get; init; }
    /// <summary>
    /// The clocks: the game hours, the tick length and the host's speed, pause and speed buttons (<see cref="Session.ClockView"/>).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public Session.ClockView Clock { get; init; } = Session.ClockView.Default;
    /// <summary>
    /// The rules the world plays by: the seed, the settings' switches, the body options' limits and multipliers (<see cref="Session.WorldRules"/>).
    /// The same object while unchanged.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public Session.WorldRules Rules { get; init; } = Session.WorldRules.Default;
    /// <summary>
    /// How often <see cref="Rules"/> changed.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public long RulesRevision { get; init; }
    /// <summary>
    /// The factions humans play, the first player's and every clan, with the names their players gave them; the same list while unchanged
    /// (<see cref="FactionsRevision"/>).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public IReadOnlyList<Factions.HumanFactionView> HumanFactions { get; init; } = [];
    /// <summary>
    /// The session's seats and the faction each plays (the host's, a clan's players): what the overview's Clan tab lists; the same list
    /// while unchanged.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public IReadOnlyList<Factions.SeatListing> Players { get; init; } = [];
    /// <summary>
    /// Every faction of the world's faction list by its place (<see cref="CharacterSnapshot.Faction"/>, <see cref="HumanFactionView.Index"/>): its id,
    /// name and whether it is a pseudo faction. What a replica, which has no population data, names factions by; the same list while unchanged.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public IReadOnlyList<Factions.FactionEntry> FactionDirectory { get; init; } = [];
    /// <summary>
    /// The treaties between factions (<see cref="Meitou.Data.Gameplay.FactionRelations.Treaties"/>).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public IReadOnlyList<Factions.TreatyView> Treaties { get; init; } = [];
    /// <summary>
    /// How often <see cref="HumanFactions"/> or <see cref="Treaties"/> changed.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public long FactionsRevision { get; init; }
    /// <summary>
    /// The weather regions' schedules (docs/formats/weather.md), as of the game minute: what a replica's scheduler restores to; the same list while
    /// unchanged.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public IReadOnlyList<Meitou.Data.World.WeatherRegionSnapshot> WeatherRegions { get; init; } = [];
    /// <summary>
    /// How often <see cref="WeatherRegions"/> changed.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public long WeatherRegionsRevision { get; init; }
    /// <summary>
    /// The WEATHER record id forced by an admin (<see cref="DebugSetWeather"/>), or null when each region follows its own schedule.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public string? ForcedWeatherId { get; init; }
    /// <summary>
    /// How often <see cref="ForcedWeatherId"/> was changed.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public long ForcedWeatherRevision { get; init; }
    /// <summary>
    /// The live effect zones that act on characters (burning, gas, dust: <see cref="IWeatherSource.Zones"/>).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public IReadOnlyList<Meitou.Data.World.WeatherAffectZone> HazardZones { get; init; } = [];
    /// <summary>
    /// How often <see cref="HazardZones"/> changed.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public long HazardZonesRevision { get; init; }
    /// <summary>
    /// The terrain patches in force (<see cref="Ground.WorldTerrain.Patches"/>), oldest first: what a replica publishes to
    /// <see cref="Meitou.Data.World.TerrainEditLayer.Shared"/>; the same list while unchanged.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public IReadOnlyList<Meitou.Data.World.TerrainPatch> TerrainPatches { get; init; } = [];
    /// <summary>
    /// How often <see cref="TerrainPatches"/> changed.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public long TerrainPatchesRevision { get; init; }
    /// <summary>
    /// The map patches in force (<see cref="Ground.WorldMaps.Patches"/>): paint, then biome, then area, then clear patches, each kind oldest first.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public IReadOnlyList<Meitou.Data.World.MapPatch> MapPatches { get; init; } = [];
    /// <summary>
    /// How often <see cref="MapPatches"/> changed.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public long MapPatchesRevision { get; init; }
    /// <summary>
    /// Virtual zone origin offset in whole zones (<see cref="Ground.WorldMaps.Patches"/>).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public (int X, int Z) MapOrigin { get; init; }
    /// <summary>
    /// Monotonic counter incremented when <see cref="Ground.SetMapOrigin"/> includes a nonzero camera shift.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public long MapOriginShiftSeq { get; init; }
    /// <summary>
    /// Cumulative camera shift offset in world units from <see cref="Ground.SetMapOrigin"/>.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public (double X, double Z) MapOriginCameraOffset { get; init; }
    /// <summary>
    /// The map feature zone overrides in force (<see cref="Ground.WorldMapFeatures.Edits"/>), replicated from the level editor's Terrain Features
    /// tool; the same list while unchanged.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public IReadOnlyList<Meitou.Data.World.MapFeatureZoneEdit> MapFeatureEdits { get; init; } = [];
    /// <summary>
    /// How often <see cref="MapFeatureEdits"/> changed.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public long MapFeatureEditsRevision { get; init; }
    /// <summary>
    /// The fog volume overrides in force (<see cref="Ground.WorldFogVolumes.Edits"/>), replicated from the level editor's Terrain Fog tool; empty
    /// while unedited (<see cref="FogVolumeEditsActive"/> distinguishes an empty override from unedited).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public IReadOnlyList<Meitou.Data.World.FogFeature> FogVolumeEdits { get; init; } = [];
    /// <summary>
    /// Whether <see cref="FogVolumeEdits"/> overrides the install's <c>fogfeatures.dat</c>.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public bool FogVolumeEditsActive { get; init; }
    /// <summary>
    /// How often <see cref="FogVolumeEdits"/> changed.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public long FogVolumeEditsRevision { get; init; }
    /// <summary>
    /// The state of every town building of the level data: its town, owner, destroyed flag and the name a save or town override gave it
    /// (<see cref="Publishing.LevelBuildingState"/>); the same list while unchanged.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public IReadOnlyList<Publishing.LevelBuildingState> LevelBuildings { get; init; } = [];
    /// <summary>
    /// The placed towns by their place in the population's sites (<see cref="Publishing.LevelBuildingState.Site"/>): name, place and whether secret;
    /// the same list as long as <see cref="LevelBuildings"/> is.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public IReadOnlyList<Publishing.SiteView> Sites { get; init; } = [];
    /// <summary>
    /// How often <see cref="LevelBuildings"/> changed.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public long LevelBuildingsRevision { get; init; }
    /// <summary>
    /// The shapes the code mods put in the navmesh (<see cref="Publishing.INavShapeSource"/>).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public IReadOnlyList<Navigation.NavRuntimeShape> NavShapes { get; init; } = [];
    /// <summary>
    /// How often <see cref="NavShapes"/> changed.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public long NavShapesRevision { get; init; }
    /// <summary>
    /// <see cref="Extras"/> as bytes through the codecs the mods registered (<see cref="Network.ModSnapshotExtras"/>): what crosses the wire, made
    /// by a server's world only (empty in a single player's); a replica turns it back into <see cref="Extras"/>.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public IReadOnlyList<Network.ModExtraBlob> ModExtras { get; init; } = [];
    /// <summary>
    /// The viewer's seat and faction: ids, name, money, whether a game started, creation races and the debug switches
    /// (<see cref="Player.SeatView"/>).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public Player.SeatView Viewer { get; init; } = Player.SeatView.None;
    /// <summary>
    /// The result of the arrival banter's last try (<see cref="Dialogue.DialogueSystem.ArrivalResult"/>); null without a dialogue system.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public Dialogue.ArrivalResultView? ArrivalResult { get; init; }
    /// <summary>
    /// The pick-up and throw-out verbs' facts of the NPC the viewer points at, against its selection's last member; null when it points at none or
    /// selects no one.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public Publishing.PointedVerbFacts? PointedVerbs { get; init; }
    /// <summary>
    /// How the viewer's faction stands to each faction of the table, by faction index: the relation, ally and hostile
    /// (<see cref="Factions.FactionStanding"/>); empty for a viewer with no faction. The same list while unchanged.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Faction)]
    public IReadOnlyList<Factions.FactionStanding> Standings { get; init; } = [];
    /// <summary>
    /// How often <see cref="Standings"/> changed (for the faction it is of).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Faction)]
    public long StandingsRevision { get; init; }
    /// <summary>
    /// The faction's squad formation as the AI tab shows it (<see cref="SquadAiKeys.FormationOf"/>; the number of a
    /// <see cref="Movement.SquadFormation"/>).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Faction)]
    public int FactionFormation { get; init; }
    /// <summary>
    /// The faction's Haul to storage as the AI tab shows it (<see cref="Player.PlayerFaction.HaulReach"/>).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Faction)]
    public HaulReach HaulReach { get; init; }
    /// <summary>
    /// The last prospecting result ordered by the viewer's seat (<see cref="World.ProspectedOf"/>); null for none.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public Production.ProspectReport? Prospected { get; init; }
    /// <summary>
    /// The present seats playing the faction that have characters selected, and whom (<see cref="Factions.SeatSelection"/>): the name tags name the
    /// players who select a character. Empty in a game of one seat; the same empty list while none does.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Faction)]
    public IReadOnlyList<Factions.SeatSelection> SeatSelections { get; init; } = [];
    /// <summary>
    /// Visible open player shop listings across all settlements (<see cref="Trading.MarketOutpostListing"/>), filtered by each outpost's trade
    /// visibility and the viewer's alliances.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Faction)]
    public IReadOnlyList<Trading.MarketOutpostListing> MarketListings { get; init; } = [];
    /// <summary>
    /// Active temporary coalitions in the world (<see cref="Factions.CoalitionView"/>).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public IReadOnlyList<Factions.CoalitionView> Coalitions { get; init; } = [];
    /// <summary>
    /// Active N-to-N wars in the world (<see cref="Factions.ActiveWarView"/>).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Public)]
    public IReadOnlyList<Factions.ActiveWarView> ActiveWars { get; init; } = [];
    /// <summary>
    /// Live world map character pins of coalition mates and permanent allied factions (<see cref="Factions.AllyMapPip"/>).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Faction)]
    public IReadOnlyList<Factions.AllyMapPip> CoalitionMapPips { get; init; } = [];
    /// <summary>
    /// Live tactical pings visible to the viewer's faction, coalition mates, and permanent allies (<see cref="Factions.TacticalPingView"/>).
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Faction)]
    public IReadOnlyList<Factions.TacticalPingView> ActivePings { get; init; } = [];
    /// <summary>
    /// Custom user map pins visible to this seat (<see cref="Player.MapPin"/>), filtered by private/faction/allies/coalition scope.
    /// </summary>
    [SnapshotBucket(SnapshotBucket.Seat)]
    public IReadOnlyList<Player.MapPin> MapPins { get; init; } = [];

    /// <summary>
    /// The verb facts of <paramref name="target"/> when it is the character the viewer points at (<see cref="PointedVerbs"/>); null otherwise.
    /// </summary>
    public VerbFacts? VerbFactsOf(CharacterId target) => PointedVerbs is { } pointed && pointed.Target == target ? pointed.Facts : null;

    /// <summary>
    /// What <see cref="World.ArrivalForget"/> answers for arrival try <paramref name="serial"/>: null while it has not run yet, else whether the
    /// group is forgotten; true without a dialogue system.
    /// </summary>
    public bool? ArrivalForget(int serial) => ArrivalResult is not { } result ? true : result.Serial == serial ? result.Forget : null;

    /// <summary>
    /// This snapshot with the members of the faction's views (<paramref name="faction"/>, <see cref="SnapshotBucket.Faction"/>) and the seat's views
    /// (<paramref name="seat"/>, <see cref="SnapshotBucket.Seat"/>, including <see cref="Machines"/>) taken directly from the captured parts.
    /// </summary>
    internal WorldSnapshot WithViewer(in World.CachedFactionViews faction, in SeatFields seat) =>
        this with
        {
            CameraCut = faction.CameraCut,
            Towns = faction.Towns,
            Camps = faction.Camps,
            KnownFactions = faction.KnownFactions,
            SquadAi = faction.SquadAi,
            FactionColour = faction.FactionColour,
            PlayerSquads = faction.Scan.PlayerSquads,
            IndependentSquads = faction.Scan.IndependentSquads,
            FactionHeads = faction.FactionHeads,
            CappedHeads = faction.CappedHeads,
            UnlockedBuildings = faction.UnlockedBuildings,
            OwnedTownBuildings = faction.OwnedTownBuildings,
            FactionProperties = faction.FactionProperties,
            PropertyLedger = faction.PropertyLedger,
            Research = faction.Research,
            OwnedTowns = faction.OwnedTowns,
            CraftStations = faction.CraftStations,
            Crafts = faction.Crafts,
            Standings = faction.Standings,
            StandingsRevision = faction.StandingsRevision,
            FactionFormation = faction.FactionFormation,
            HaulReach = faction.HaulReach,
            TutorialFacts = faction.Scan.TutorialFacts,
            SeatSelections = faction.Scan.SeatSelections,
            MarketListings = faction.MarketListings,
            CoalitionMapPips = faction.Scan.CoalitionMapPips,
            ActivePings = faction.Scan.ActivePings,
            Viewer = seat.Viewer,
            Prospected = seat.Prospected,
            ArrivalResult = seat.ArrivalResult,
            PointedVerbs = seat.PointedVerbs,
            Trade = seat.Trade,
            Conversation = seat.Conversation,
            CharacterTrade = seat.CharacterTrade,
            DialogueRequest = seat.DialogueRequest,
            OutpostQuote = seat.OutpostQuote,
            ActiveSquad = seat.ActiveSquad,
            OpenLoot = seat.OpenLoot,
            LootOpener = seat.LootOpener,
            ContainerOpener = seat.ContainerOpener,
            OpenContainer = seat.OpenContainer,
            ContainerOpenings = seat.ContainerOpenings,
            Held = seat.Held,
            HeldSerial = seat.HeldSerial,
            InventoriesClosed = seat.InventoriesClosed,
            InspectedBuilding = seat.InspectedBuilding,
            InspectedRichness = seat.InspectedRichness,
            InspectedProperty = seat.InspectedProperty,
            ClaimableProperty = seat.ClaimableProperty,
            InspectedReclaim = seat.InspectedReclaim,
            InspectedSale = seat.InspectedSale,
            InspectedGateOpens = seat.InspectedGateOpens,
            InspectedLease = seat.InspectedLease,
            InspectedInnRental = seat.InspectedInnRental,
            InspectedLevelPower = seat.InspectedLevelPower,
            InspectedTownMachine = seat.InspectedTownMachine,
            InspectedOwnMachine = seat.InspectedOwnMachine,
            InspectedTurret = seat.InspectedTurret,
            Machines = seat.Machines,
            ContainerSections = seat.ContainerSections,
            MapPins = seat.MapPins,
        };

    /// <summary>
    /// The default of <see cref="Doors"/>: none.
    /// </summary>
    static readonly IReadOnlyDictionary<(string Building, int Door), Locks.DoorView> NoDoors =
        new Dictionary<(string Building, int Door), Locks.DoorView>();

    /// <summary>
    /// The default of an empty set of ids.
    /// </summary>
    static readonly IReadOnlySet<string> EmptySet = new HashSet<string>(StringComparer.Ordinal);
    /// <summary>
    /// The default of <see cref="KnownFactions"/>: none.
    /// </summary>
    static readonly IReadOnlySet<int> NoFactions = new HashSet<int>();

    /// <summary>
    /// The snapshot before the first tick: tick -1, no characters. After the statics above: static initializers run in textual order, and the
    /// property defaults read them.
    /// </summary>
    public static readonly WorldSnapshot Empty = new(-1, []);
}

/// <summary>
/// A bolt as the renderer needs it: the nose position, the unit direction of flight, the stretch of its mesh along its length (max(1, speed x 0.005)
/// in flight, 1 once stuck; <c>FUN_1404380e0</c>), whether it is stuck in the ground, and the <c>live ammo</c> mesh of the crossbow that shot it.
/// </summary>
public readonly record struct ProjectileSnapshot(int Id, Vector3 Position, Vector3 Direction, float Stretch, bool Stuck, string Mesh)
{
    /// <summary>
    /// Who fired it (the renderer starts the drawn bolt at that character's crossbow).
    /// </summary>
    public CharacterId Shooter { get; init; }
    /// <summary>
    /// Its speed in units a second (0 once stuck; the renderer's tracers are as long as a moment of it).
    /// </summary>
    public float Speed { get; init; }

    /// <summary>
    /// A mod's own length of its tracer in units (<c>ModBolt.TracerLength</c>); null: the renderer's rule.
    /// </summary>
    public float? TracerLength { get; init; }
}

/// <summary>
/// A bolt stuck in a character (the original sticks every bolt that hits one, <c>FUN_1406508d0</c>, <b>Observed</b>): its <c>live ammo</c> mesh, the
/// bone of the struck part (<c>bone name</c>, or <c>bone name 2</c> by a coin toss when there is one), and its flight direction in the character's
/// frame (its yaw taken off) at the hit.
/// </summary>
public readonly record struct StuckBolt(int Id, string Mesh, string Bone, Vector3 Direction);

/// <summary>
/// A system that has projectiles to publish (the combat system).
/// </summary>
public interface IProjectileSource
{
    /// <summary>
    /// The projectiles after the tick (a new list; empty when none).
    /// </summary>
    IReadOnlyList<ProjectileSnapshot> PublishProjectiles();
}

/// <summary>
/// One of the player's squads as the squad tabs and the squads screen show it.
/// </summary>
public sealed record SquadView(int Id, string Name, IReadOnlyList<CharacterId> Members)
{
    /// <summary>
    /// The squad's leader (<see cref="Factions.Squad.Leader"/>; <see cref="CharacterId.None"/> for none), who the squad bar follows.
    /// </summary>
    public CharacterId Leader { get; init; } = CharacterId.None;
    /// <summary>
    /// The SQUAD_TEMPLATE the squad was made from ("" none), for showing its name through the mods' text sources.
    /// </summary>
    public string TemplateId { get; init; } = "";
    /// <summary>
    /// The squad's formation shape (<see cref="Factions.Squad.Shape"/>).
    /// </summary>
    public Movement.Formations.FormationShape Shape { get; init; }
    /// <summary>
    /// Whether the squad's leader walks ahead of its shape (<see cref="Factions.Squad.LeaderAhead"/>).
    /// </summary>
    public bool LeaderAhead { get; init; }

    /// <summary>
    /// The seats whose players may control the squad besides the faction's owner (<see cref="Player.FactionRoles.ControllersOf"/>; docs/simulation.md
    /// "Ownership and leadership"); null: every player of the faction.
    /// </summary>
    public IReadOnlyList<int>? Controllers { get; init; }

    /// <summary>
    /// How many current faction members besides the owner are on the squad's control list while holding no seat in <see cref="WorldSnapshot.Players"/>.
    /// </summary>
    public int OfflineControllers { get; init; }

    /// <summary>
    /// Whether the faction's owner chose not to control the squad (<see cref="Player.FactionRoles.OwnerSteppedBack"/>).
    /// </summary>
    public bool OwnerSteppedBack { get; init; }

    /// <summary>
    /// Whether a squad with a control list is the faction owner's own, so it stays in the world while the owner plays, whoever else may control it
    /// (<see cref="Factions.ClanMembership.IsOwnersOwn"/>); false for one open to all.
    /// </summary>
    public bool OwnersOwn { get; init; }

    /// <summary>
    /// Whose each member is (brought on joining, or the faction's from before anyone joined it), in member order. Zero for unclaimed, -1 for the
    /// host's or those of a player without a seat, null when none are claimed.
    /// </summary>
    public IReadOnlyList<int>? JoinedWithSeats { get; init; }

    /// <summary>
    /// Whether the player of <paramref name="seat"/>, of the squad's faction, may control it: its owner (<paramref name="owner"/>) unless they
    /// stepped back from it (<see cref="OwnerSteppedBack"/>), else one the squad is open to (<see cref="Controllers"/>).
    /// </summary>
    public bool ControlledBy(int seat, bool owner) => owner ? !OwnerSteppedBack : Controllers is null || Controllers.Contains(seat);
}

/// <summary>
/// Which status line a character's bounty panel shows (<c>FUN_1405d4260</c>, <b>Observed</b>).
/// </summary>
public enum StatusKind : byte
{
    /// <summary>
    /// Leader: the leader of a campaign's leading platoon.
    /// </summary>
    Leader,
    /// <summary>
    /// War Leader: the leader of a hostile campaign.
    /// </summary>
    WarLeader,
    /// <summary>
    /// Kidnapped.
    /// </summary>
    Kidnapped,
    /// <summary>
    /// A pending crime.
    /// </summary>
    Crime,
    /// <summary>
    /// An escaped prisoner.
    /// </summary>
    EscapedPrisoner,
    /// <summary>
    /// Diplomatic Status (NPC class Diplomat).
    /// </summary>
    Diplomatic
}

/// <summary>
/// A status line: for <see cref="StatusKind.Crime"/> the crime's name, its pending timer and the local faction's bounty.
/// </summary>
public readonly record struct StatusView(StatusKind Kind, string Crime = "", int Timer = 0, int Bounty = 0);
