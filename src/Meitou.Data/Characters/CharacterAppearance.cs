using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;

namespace Meitou.Data.Characters;

/// <summary>
/// Kenshi's AttachSlot enum (fcs_enums.def): ARMOUR <c>slot</c> and ATTACHMENT <c>attach slot</c>.
/// </summary>
public enum AttachSlot
{
    /// <summary>
    /// <c>ATTACH_WEAPON</c>. Also the slot Meitou gives carried weapons and crossbows.
    /// </summary>
    Weapon,
    /// <summary>
    /// <c>ATTACH_BACK</c>.
    /// </summary>
    Back,
    /// <summary>
    /// <c>ATTACH_HAIR</c>. The default of an ATTACHMENT without an <c>attach slot</c>; the race's <c>hairs</c> in it are hair styles.
    /// </summary>
    Hair,
    /// <summary>
    /// <c>ATTACH_HAT</c>. A worn hat hides the hair unless its <c>hide hair</c> is false.
    /// </summary>
    Hat,
    /// <summary>
    /// <c>ATTACH_EYES</c>.
    /// </summary>
    Eyes,
    /// <summary>
    /// <c>ATTACH_BODY</c>. The default of an ARMOUR without a <c>slot</c>.
    /// </summary>
    Body,
    /// <summary>
    /// <c>ATTACH_LEGS</c>.
    /// </summary>
    Legs,
    /// <summary>
    /// <c>ATTACH_NONE</c>.
    /// </summary>
    None,
    /// <summary>
    /// <c>ATTACH_SHIRT</c>.
    /// </summary>
    Shirt,
    /// <summary>
    /// <c>ATTACH_BOOTS</c>.
    /// </summary>
    Boots,
    /// <summary>
    /// <c>ATTACH_GLOVES</c>.
    /// </summary>
    Gloves,
    /// <summary>
    /// <c>ATTACH_NECK</c>.
    /// </summary>
    Neck,
    /// <summary>
    /// <c>ATTACH_BACKPACK</c>.
    /// </summary>
    Backpack,
    /// <summary>
    /// <c>ATTACH_BEARD</c>. The race's <c>hairs</c> in it are beards.
    /// </summary>
    Beard,
    /// <summary>
    /// <c>ATTACH_BELT</c>.
    /// </summary>
    Belt,
}

/// <summary>
/// How a part joins the body (docs/formats/ogre-skeleton.md, "Binding worn meshes").
/// </summary>
public enum AttachMode
{
    /// <summary>
    /// Skinned with the body's skeleton instance, by bone index (ARMOUR, CONTAINER, ATTACHMENT, LIMB_REPLACEMENT).
    /// </summary>
    SharedSkeleton,
    /// <summary>
    /// Rigidly attached to a bone, at an attachment point's offset (weapons and other items).
    /// </summary>
    Bone,
}

/// <summary>
/// One mesh of an assembled character.
/// </summary>
public sealed record CharacterPart
{
    /// <summary>
    /// The record the mesh belongs to (the ARMOUR, ATTACHMENT, WEAPON, LIMB_REPLACEMENT, ...).
    /// </summary>
    public required GameRecord Record { get; init; }

    /// <summary>
    /// FCS file name of the mesh (as stored, e.g. <c>.\data\items\...\x.mesh</c>); the game reduces it to the bare name.
    /// </summary>
    public required string Mesh { get; init; }

    /// <summary>
    /// The record field the mesh came from (<c>mesh</c>, <c>mesh female</c>, <c>bare sword</c>, ...).
    /// </summary>
    public required string Field { get; init; }

    /// <summary>
    /// How the mesh joins the body: skinned with its skeleton, or attached to a bone.
    /// </summary>
    public required AttachMode Mode { get; init; }

    /// <summary>
    /// The item's slot (ARMOUR <c>slot</c>; <see cref="AttachSlot.Weapon"/> for weapons); null when it has none.
    /// </summary>
    public AttachSlot? Slot { get; init; }

    /// <summary>
    /// For <see cref="AttachMode.Bone"/>: the attachment point name (<c>hands</c>, <c>hip</c>, <c>back</c>, <c>back2</c>).
    /// </summary>
    public string? Point { get; init; }

    /// <summary>
    /// Added to the attachment point's position, in the bone's frame: a carried crossbow's <c>equip offset</c> along z.
    /// </summary>
    public Vector3 PointOffset { get; init; }

    /// <summary>
    /// The part's own placement in the item it belongs to, before the attachment point's (a loaded bolt in its crossbow, a weapon's scale); null: none.
    /// </summary>
    public Matrix4x4? Local { get; init; }

    /// <summary>
    /// When the part shows by the bolts loaded in its crossbow: 0 always; n &gt; 0 while at least n are (the loaded string with 1, bolt n - 1); -1
    /// while none is (the unloaded string).
    /// </summary>
    public int ShownShots { get; init; }

    /// <summary>
    /// The material the item was made with, if chosen (MATERIAL_SPECS_CLOTHING of clothing, MATERIAL_SPECS_WEAPON model of a weapon); a lantern
    /// mesh's, its physics attachment's (<see cref="CarriedLights.Meshes"/>).
    /// </summary>
    public GameRecord? Material { get; init; }

    /// <summary>
    /// The COLOR_DATA a worn item is dyed with (<see cref="Gameplay.ItemColours.Shown"/>); null: undyed.
    /// </summary>
    public GameRecord? Colour { get; init; }

    /// <summary>
    /// Explicit faction dye choice for this item. Null follows the equipment dye setting.
    /// </summary>
    public bool? DyeEnabled { get; init; }

    /// <summary>
    /// When the part shows: always, or only while the weapon in hand is sheathed or drawn (the first weapon's meshes).
    /// </summary>
    public WeaponShown Shown { get; init; }

    /// <summary>
    /// Boots over one prosthetic leg (<c>AppearanceBase_SetupItemMaterial</c>, <c>COLLAPSE_SIDE</c>): 1 collapses the mesh's x &gt;= 0 half (the left
    /// leg's), 2 its x &lt; 0 half; 0 none.
    /// </summary>
    public int HideSide { get; init; }

    /// <summary>
    /// For <see cref="AttachMode.Bone"/> without a <see cref="Point"/>: the bone the part is held by, and its placement in the character's binding
    /// pose (model space), kept relative to that bone (a carried lantern's meshes, <see cref="CarriedLights.Meshes"/>); null: none.
    /// </summary>
    public (string Bone, Matrix4x4 Pose)? BindPose { get; init; }
}

/// <summary>
/// When a weapon part shows: always; while the hip melee weapon is sheathed (also while the crossbow or the back weapon is out) or drawn; while the
/// crossbow is in the hands (shooting) or not (on the back); the same for the back melee weapon (which of the two is drawn goes by the arms,
/// docs/game/combat.md "Arms").
/// </summary>
public enum WeaponShown : byte
{
    /// <summary>
    /// Always shown.
    /// </summary>
    Always,
    /// <summary>
    /// While the hip melee weapon is sheathed, also while the crossbow or the back weapon is out.
    /// </summary>
    Sheathed,
    /// <summary>
    /// While the hip melee weapon is drawn.
    /// </summary>
    Drawn,
    /// <summary>
    /// While the crossbow is not in the hands (on the back).
    /// </summary>
    RangedSheathed,
    /// <summary>
    /// While the crossbow is in the hands (shooting).
    /// </summary>
    RangedDrawn,
    /// <summary>
    /// While the back melee weapon is sheathed.
    /// </summary>
    BackSheathed,
    /// <summary>
    /// While the back melee weapon is drawn.
    /// </summary>
    BackDrawn
}

/// <summary>
/// A clothing texture layered onto the body (ARMOUR <c>vest texture</c>; character.hlsl "vest"), dyed with <paramref name="Colour"/> as the item's
/// meshes are.
/// </summary>
public sealed record BodyLayer(GameRecord Record, string Diffuse, string? Normal, string? ColourMap, GameRecord? Colour = null)
{
    /// <summary>
    /// Whether this layer bypasses the record dye restriction for every viewer.
    /// </summary>
    public bool ForceDye { get; init; }
}

/// <summary>
/// Where a bone-attached part sits: a bone and an offset from it in the bone's binding frame.
/// </summary>
public sealed record AttachmentPoint(string Name, string Bone, Vector3 Position, Quaternion Rotation);

/// <summary>
/// Options for <see cref="CharacterAppearance.Build"/>.
/// </summary>
public sealed record CharacterOptions
{
    /// <summary>
    /// Force the gender; null = from the body file, else CHARACTER <c>female chance</c> ≥ 50.
    /// </summary>
    public bool? Female { get; init; }

    /// <summary>
    /// Extra items (record name or string id): ARMOUR / ATTACHMENT / CONTAINER worn, WEAPON / CROSSBOW attached.
    /// </summary>
    public IReadOnlyList<string> Equip { get; init; } = [];

    /// <summary>
    /// Skip the CHARACTER's own clothing and weapons.
    /// </summary>
    public bool Naked { get; init; }

    /// <summary>
    /// Draw the first weapon: <c>bare sword</c> in the hand and <c>sheath</c> at the hip, instead of the sheathed <c>mesh</c>.
    /// </summary>
    public bool WeaponDrawn { get; init; }

    /// <summary>
    /// Null: always the likeliest choice; otherwise <see cref="CharacterGenerator"/> rolls a <see cref="Loadout"/> with this seed.
    /// </summary>
    public int? Seed { get; init; }

    /// <summary>
    /// A rolled character (race, gender, appearance, clothing, weapons); overrides <see cref="Seed"/>.
    /// </summary>
    public Loadout? Loadout { get; init; }

    /// <summary>
    /// With <see cref="Seed"/>: the FACTION (name or string id) the character spawns in; default its own <c>faction</c>.
    /// </summary>
    public string? Faction { get; init; }

    /// <summary>
    /// With <see cref="Seed"/>: the squad template's <c>race override</c> (RACE references, val0 the weight), which wins over the CHARACTER's
    /// <c>race</c> list when it has any.
    /// </summary>
    public IReadOnlyList<GameReference>? RaceOverride { get; init; }

    /// <summary>
    /// With <see cref="Seed"/>: optional set of allowed RACE string ids that narrows the candidate pool (race override, CHARACTER races, or faction
    /// races) while preserving relative weights; falls back to the normal race roll when no candidate matches.
    /// </summary>
    public IReadOnlySet<string>? AllowedRaces { get; init; }

    /// <summary>
    /// With <see cref="Seed"/>: the squad template's <c>crossbow levels</c>, around which a rolled crossbow's grade spreads (1 with no template,
    /// <see cref="SquadTemplate.CrossbowLevelsOf"/>).
    /// </summary>
    public int CrossbowLevels { get; init; } = SquadTemplate.CrossbowLevelsOf(null);

    /// <summary>
    /// The head shaven or not, as the character is now (a processed slave's, or an ex-slave's grown back); null: the CHARACTER's <c>shaved</c>.
    /// </summary>
    public bool? Shaved { get; init; }

    /// <summary>
    /// Leave the worn hat (the ARMOUR in the hat slot) out, with what it hides: the hair and beard show (Meitou's Hide hats setting,
    /// <see cref="CharacterAppearance.WithoutHat"/>).
    /// </summary>
    public bool HideHat { get; init; }

    /// <summary>
    /// Per-character override for hair visibility while wearing headgear in the hat slot (<see cref="HeadgearHairMode.Default"/> matches the
    /// headgear's <c>hide hair</c> rule and dynamic hair fitting).
    /// </summary>
    public HeadgearHairMode HeadgearHair { get; init; }
}

/// <summary>
/// Per-character override for whether hair renders while wearing headgear in the hat slot.
/// </summary>
public enum HeadgearHairMode : byte
{
    /// <summary>
    /// Follow the headgear's <c>hide hair</c> rule and the dynamic hair fitting setting (matches original Kenshi when fitting is off).
    /// </summary>
    Default = 0,

    /// <summary>
    /// Show hair while wearing headgear even when the headgear hides hair or is classified as a full enclosure.
    /// </summary>
    Show = 1,

    /// <summary>
    /// Hide hair while wearing headgear even when the headgear allows hair or dynamic hair fitting would restore it.
    /// </summary>
    Hide = 2,
}

/// <summary>
/// The parts and looks of a character, assembled from FCS records the way docs/characters.md describes (body, head,
/// hair, clothing, weapons, colours, face poses). Resolution only; meshes and textures are left to the renderer.
/// </summary>
public sealed class CharacterAppearance
{
    #region Look

    /// <summary>
    /// The CHARACTER it was built from; null when built from a RACE record or an animal.
    /// </summary>
    public GameRecord? Character { get; private init; }

    /// <summary>
    /// The ANIMAL_CHARACTER this animal was built from (<see cref="BuildAnimal(GameDatabase, string, GameRecord, GameRecord?)"/>); null for people.
    /// </summary>
    public GameRecord? Animal { get; private init; }

    /// <summary>
    /// The bag an animal wears (<see cref="BuildAnimal(GameDatabase, string, GameRecord, GameRecord?)"/>), drawn on its skeleton; null for people and
    /// an animal without one.
    /// </summary>
    public GameRecord? AnimalBackpack { get; private init; }

    /// <summary>
    /// The RACE whose meshes, textures and attachment points it uses.
    /// </summary>
    public required GameRecord Race { get; init; }

    /// <summary>
    /// Whether it uses the race's female meshes and textures.
    /// </summary>
    public bool Female { get; private init; }

    /// <summary>
    /// Cached result of <see cref="CharacterShape.MovementScaleOf"/>; <see cref="float.NaN"/> before first read. Not on the wire (a receiver computes
    /// it).
    /// </summary>
    [NonSerialized]
    float _movementScale = float.NaN;

    /// <summary>
    /// Cached movement scale from <see cref="Body"/> (<see cref="CharacterShape.MovementScaleOf"/>).
    /// </summary>
    internal float MovementScale
    {
        get
        {
            if (!float.IsNaN(_movementScale)) return _movementScale;
            if (Body is not { } body) return _movementScale = 1;

            float h = body.Floats.TryGetValue("Height", out var height) ? height : 100;
            float l = body.Floats.TryGetValue("Leg length", out var leg) ? leg : 100;
            return _movementScale = h * 0.01f + l * 0.01f - 1;
        }
    }

    /// <summary>
    /// Its appearance: the loadout's, else the body file (.bod2) read for it; null when none.
    /// </summary>
    public AppearanceFile? Body { get; private init; }

    /// <summary>
    /// The CHARACTER's <c>body</c> path; null when it has none or the loadout was generated.
    /// </summary>
    public string? BodyFile { get; private init; }

    /// <summary>
    /// The rolled character this was built from (with <see cref="CharacterOptions.Seed"/> or <see cref="CharacterOptions.Loadout"/>).
    /// </summary>
    public Loadout? Loadout { get; private init; }

    /// <summary>
    /// The FACTION it was made in (the generator's, else the CHARACTER's own <c>faction</c>): its <c>color</c> is the uniform scheme.
    /// </summary>
    public GameRecord? Faction { get; private init; }

    /// <summary>
    /// Race <c>male mesh</c> / <c>female mesh</c>, or a code mod's body (<see cref="LookExtras.Body"/>); CHARACTER <c>mesh</c> is not read.
    /// </summary>
    public string BodyMesh { get; private set; } = "";

    /// <summary>
    /// Race <c>body texture male</c> / <c>body texture female</c>.
    /// </summary>
    public string? BodyTexture { get; private set; }

    /// <summary>
    /// Race <c>nm male</c> / <c>nm female</c>: the body normal map.
    /// </summary>
    public string? BodyNormal { get; private set; }

    /// <summary>
    /// Race <c>nm male strong</c> / <c>nm male skinny</c> (female: <c>nm female ...</c>): the body normal maps a well-defined or a starving body
    /// blends towards.
    /// </summary>
    public string? BodyNormalStrong { get; private set; }

    /// <summary>
    /// Race <c>nm male skinny</c> / <c>nm female skinny</c> (see <see cref="BodyNormalStrong"/>).
    /// </summary>
    public string? BodyNormalSkinny { get; private set; }

    /// <summary>
    /// Race <c>body mask male</c> / <c>body mask female</c>.
    /// </summary>
    public string? BodyMask { get; private set; }

    /// <summary>
    /// Whether a code mod's body stands in for the race's (<see cref="LookExtras.Body"/>): a file it leaves out is none, not the race's default.
    /// </summary>
    public bool ModBody { get; private set; }

    /// <summary>
    /// Race <c>part map male</c> / <c>part map female</c>: the image whose colours mark the body regions worn items' <c>hide parts</c> hide
    /// (<see cref="HiddenParts"/>).
    /// </summary>
    public string? PartMap { get; private set; }

    /// <summary>
    /// The head: the body file's when the race lists it, else the race's first (or rolled) <c>heads male</c> / <c>heads female</c>.
    /// </summary>
    public GameRecord? Head { get; private init; }

    /// <summary>
    /// The hair ATTACHMENT: the body file's, else rolled from the race; null when shaved, hidden by a hat or the head is cut off.
    /// </summary>
    public GameRecord? Hair { get; private set; }

    /// <summary>
    /// The hair ATTACHMENT that a worn hat's <c>hide hair</c> hid (null when no hat hid it, shaved or decapitated): kept so the renderer's dynamic
    /// hair fitting can restore and fit it under open headgear without changing the vanilla <see cref="Hair"/> contract.
    /// </summary>
    public GameRecord? HiddenHair { get; private set; }

    /// <summary>
    /// The resolved worn part of <see cref="HiddenHair"/> (null when <see cref="HiddenHair"/> is null or has no mesh for this gender).
    /// </summary>
    public CharacterPart? HiddenHairPart { get; private set; }

    /// <summary>
    /// Per-character override for hair visibility while wearing headgear in the hat slot (<see cref="HeadgearHairMode.Default"/> when unset).
    /// </summary>
    public HeadgearHairMode HeadgearHair { get; private set; }

    /// <summary>
    /// The body's hair ATTACHMENT while a hidden head (<see cref="HidesHead"/>) leaves it out, whether a hat hid it too or not (null when shaved,
    /// decapitated or the head shows): kept so a costume swap that uncovers the head puts it back (<see cref="UncoverHead"/>).
    /// </summary>
    GameRecord? HeadHair { get; set; }

    /// <summary>
    /// The body's beard ATTACHMENT while a hidden head leaves it out, whether an item hid it too or not; see <see cref="HeadHair"/>.
    /// </summary>
    GameRecord? HeadBeard { get; set; }

    /// <summary>
    /// A fixed body shape for a staged character (the Meitou title's wanderer), used instead of <see cref="CharacterShape.InputFor"/>; null in play.
    /// </summary>
    public CharacterShapeInput? Shape { get; set; }

    /// <summary>
    /// The beard ATTACHMENT from the body file; null when hidden or the head is cut off.
    /// </summary>
    public GameRecord? Beard { get; private set; }

    /// <summary>
    /// Optional facial hair tint independent of the scalp.
    /// </summary>
    public Vector3? BeardColour { get; private set; }

    /// <summary>
    /// Replace rendered armour slots on a derived look without editing the loadout. Keep unrelated equipment and its covered body regions.
    /// </summary>
    public CharacterAppearance WithCostume(IReadOnlyList<(GameRecord Item, GameRecord Material)> pieces, string? partMap)
    {
        if (pieces.Count == 0) return this;

        var copy = CopyFull();
        foreach (var (item, material) in pieces)
        {
            var slot = (AttachSlot)item.GetInt("slot");
            if (Headless && slot == AttachSlot.Hat) continue;

            copy.Parts.RemoveAll(p => p.Slot == slot);
            copy.HairUnder(item, slot);
            copy.AddWorn(item, Female, [], material);
        }

        if (partMap is not null) copy.PartMap = partMap;
        copy.CoverAgain(Parts);
        return copy;
    }

    /// <summary>
    /// The hair under costume piece <paramref name="item"/> in <paramref name="slot"/>: a piece that hides hair keeps it as hat-hidden hair
    /// (<see cref="HiddenHair"/>, for dynamic hair fitting), a hat that hides none brings hat-hidden hair back. A hidden head is no hat's matter:
    /// <see cref="CoverAgain"/> takes the hair off with it, and puts it back once the head shows (<see cref="UncoverHead"/>).
    /// </summary>
    void HairUnder(GameRecord item, AttachSlot slot)
    {
        bool hidesHair = slot == AttachSlot.Hat && HeadgearHair != HeadgearHairMode.Default
            ? HeadgearHair == HeadgearHairMode.Hide
            : item.GetBool("hide hair");
        if (hidesHair)
        {
            if (!Headless && Hair is not null)
            {
                HiddenHair = Hair;
                HiddenHairPart = Parts.FirstOrDefault(p => p.Slot == AttachSlot.Hair) ?? ResolveWornPart(Hair, Female, [], recordNotes: false);
            }

            Parts.RemoveAll(p => p.Slot == AttachSlot.Hair);
            Hair = null;
        }
        else if (slot == AttachSlot.Hat && !Headless && Hair is null && HiddenHair is not null)
        {
            Hair = HiddenHair;
            if (HiddenHairPart is not null) Parts.Add(HiddenHairPart);
            HiddenHair = null;
            HiddenHairPart = null;
        }
    }

    /// <summary>
    /// The hidden parts and regions again after a costume swap: what the parts of <paramref name="before"/> it took off hid is shown, then every
    /// worn armour's parts and every worn armour's and worn weapon's regions are hidden again, with the look extras' (<see cref="ExtraRegions"/>),
    /// so a region another source hides too stays hidden.
    /// </summary>
    void CoverAgain(List<CharacterPart> before)
    {
        foreach (var part in before)
        {
            if (Parts.Contains(part)) continue;

            HiddenParts &= ~part.Record.GetInt("hide parts");
            HiddenRegions &= ~HideBodyOf(part.Record);
        }

        var regions = ExtraRegions;
        foreach (var part in Parts)
        {
            if (part.Record.Type == FcsRecordType.Armour) HiddenParts |= part.Record.GetInt("hide parts");
            if (part.Record.Type == FcsRecordType.Armour || IsWornWeapon(part.Record)) regions |= HideBodyOf(part.Record);
        }

        HideRegions(regions);
        if (!HidesHead) UncoverHead();
    }

    /// <summary>
    /// The hair and beard a hidden head left out (<see cref="HeadHair"/>, <see cref="HeadBeard"/>) back once no worn item hides the head, by the
    /// rules a look is built with: under a hat that hides hair the hair is kept aside for dynamic hair fitting (<see cref="HiddenHair"/>), and an
    /// item that hides the beard keeps it off.
    /// </summary>
    void UncoverHead()
    {
        if (HeadHair is null && HeadBeard is null) return;

        var (hair, beard) = (HeadHair, HeadBeard);
        (HeadHair, HeadBeard) = (null, null);
        List<GameRecord> worn = [.. Parts.Where(p => p.Record.Type == FcsRecordType.Armour).Select(p => p.Record)];

        if (hair is not null && ShouldHideHair(worn, HeadgearHair))
        {
            HiddenHair = hair;
            HiddenHairPart = ResolveWornPart(hair, Female, worn, recordNotes: false);
        }
        else if (hair is not null)
        {
            Hair = hair;
            AddWorn(hair, Female, worn);
        }

        if (beard is null || worn.Any(w => w.GetBool("hide beard"))) return;

        Beard = beard;
        AddWorn(beard, Female, worn);
    }

    /// <summary>
    /// Replace the beard on a derived look using the shared skeleton and the standard mesh even on bodies without a beard picker.
    /// </summary>
    public CharacterAppearance WithBeard(GameRecord beard, Vector3 colour)
    {
        if (Headless || HidesHead || beard.Type != FcsRecordType.Attachment || beard.GetInt("attach slot") != (int)AttachSlot.Beard) return this;
        if (beard.GetPath("mesh").Length == 0) return this;

        var copy = CopyFull();
        copy.Parts.RemoveAll(part => part.Slot == AttachSlot.Beard);
        copy.Beard = beard;
        copy.BeardColour = colour;
        copy.AddWorn(beard, false, []);

        return copy;
    }

    /// <summary>
    /// Linear RGB multiplier the body shader gets as <c>skintone</c>: 1 − <c>Skin Tone</c> (white = no change).
    /// </summary>
    public Vector3 SkinToneParameter { get; private init; } = Vector3.Zero;

    /// <summary>
    /// Hair colour (RGB 0–1) from the body file's HSB sliders, or the race's likeliest hair colour.
    /// </summary>
    public Vector3 HairColour { get; private init; } = new(0.3f, 0.22f, 0.15f);

    /// <summary>
    /// Visible meshes besides the body, in attach order.
    /// </summary>
    public List<CharacterPart> Parts { get; } = [];

    /// <summary>
    /// The clothing textures layered onto the body, in attach order.
    /// </summary>
    public List<BodyLayer> BodyLayers { get; } = [];

    /// <summary>
    /// The lanterns it carries (<see cref="CarriedLights"/>): worn clothing, backpacks and belt items, or an animal's backpack.
    /// </summary>
    public List<CarriedLight> Lights { get; } = [];

    /// <summary>
    /// Attachment points by name: <c>hands</c> (Bip01 Prop2) plus the race's <c>attachment points</c> file.
    /// </summary>
    public Dictionary<string, AttachmentPoint> AttachmentPoints { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Pose weights from the body file, keyed by pose name (only non-zero values), with the code mods' (<see cref="ModLooks.Extras"/>) set over
    /// them.
    /// </summary>
    public Dictionary<string, float> PoseWeights { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// The colour tints code mods lay over the skin (<see cref="ModLooks.Extras"/>, docs/modding.md "Look extras"); none without them.
    /// </summary>
    public IReadOnlyList<LookTint> Tints { get; private set; } = [];

    /// <summary>
    /// The images code mods lay over the skin (<see cref="LookExtras.Decals"/>, docs/modding.md "Look extras"), in order; none without them.
    /// </summary>
    public IReadOnlyList<LookDecal> Decals { get; private set; } = [];

    /// <summary>
    /// The combined radial edits code mods apply to this look (<see cref="LookExtras.Bulges"/> and <see cref="WithBulges"/>); empty when none.
    /// </summary>
    public IReadOnlyList<LookBulge> Bulges { get; private set; } = [];

    /// <summary>
    /// How many leading entries of <see cref="Bulges"/> came from <see cref="LookExtras.Bulges"/> (the rest came from live simulation layers).
    /// </summary>
    public int BaseBulgeCount { get; private set; }

    /// <summary>
    /// Marks which entries of <see cref="Bulges"/> came from a simulation layer with <c>HideableInEditor</c> set; null when none did (zero
    /// allocation when unused).
    /// </summary>
    public IReadOnlyList<bool>? HideableBulges { get; private set; }

    /// <summary>
    /// Whether this look has at least one drawn simulation bulge layer marked hideable in the character editor preview.
    /// </summary>
    public bool HasHideableBulges => HideableBulges is { Count: > 0 };

    /// <summary>
    /// What the build could not resolve or chose to leave out, as readable lines.
    /// </summary>
    public List<string> Notes { get; } = [];

    /// <summary>
    /// The limbs whose natural body vertices are hidden, bit k for limb slot k (docs/characters.md "Hidden body parts": the original's
    /// <c>hiddenMask</c> bits 12 to 15, set for every limb that is not in its natural state and for every worn LIMB_REPLACEMENT,
    /// <c>uses_hide_parts</c>).
    /// </summary>
    public int HiddenLimbs { get; private set; }

    /// <summary>
    /// The head was cut off (<see cref="Loadout.Decapitated"/>): the body's head vertices are hidden and its hat, hair and beard left out.
    /// </summary>
    public bool Headless { get; private set; }

    /// <summary>
    /// A cut-off head (<see cref="SeveredHead"/>): only the body's head vertices are drawn, with the hair, beard and hat.
    /// </summary>
    public bool HeadOnly { get; private set; }

    /// <summary>
    /// The part-map regions the worn ARMOUR hides: the OR of their <c>hide parts</c> (bit per part-map colour, docs/characters.md "Hidden
    /// body parts").
    /// </summary>
    public int HiddenParts { get; private set; }

    /// <summary>
    /// The hands whose body vertices are hidden, bit 0 the left and bit 1 the right: both when a worn unarmed weapon's <c>hide hands</c> is
    /// true (engine extension, docs/characters.md "Worn unarmed weapons").
    /// </summary>
    public int HiddenHands { get; private set; }

    /// <summary>
    /// The body regions not drawn (engine extension, docs/characters.md "Hidden body regions"): the OR of every worn item's <c>hide body</c> (a
    /// worn unarmed weapon's <c>hide hands</c> counts as both hands) and of the code mods' <see cref="LookExtras.HiddenRegions"/>. Hiding the head
    /// leaves out the hair and beard too; only the body's vertices are hidden, never a worn part's.
    /// </summary>
    public BodyRegions HiddenRegions { get; private set; }

    /// <summary>
    /// The regions the code mods' look extras hide (<see cref="LookExtras.HiddenRegions"/>), part of <see cref="HiddenRegions"/>: kept apart so
    /// that a costume swap taking off a worn item that hides them too leaves them hidden.
    /// </summary>
    BodyRegions ExtraRegions { get; set; }

    /// <summary>
    /// The head is shaven: no hair, and a mesh with <c>bone_horns_top_short</c> has its horns cut (<see cref="CharacterOptions.Shaved"/>, else the
    /// CHARACTER's <c>shaved</c>).
    /// </summary>
    public bool Shaved { get; private set; }

    #endregion

    #region Building a person

    /// <summary>
    /// Finds a record by string id, else by exact name (case-insensitive; the shown name or the data files' English one) among
    /// <paramref name="types"/>.
    /// </summary>
    public static GameRecord? Find(GameDatabase db, string nameOrId, params FcsRecordType[] types)
    {
        if (db.Find(nameOrId) is { } byId && (types.Length == 0 || types.Contains(byId.Type))) return byId;
        return db.Records.Values.Where(r => (types.Length == 0 || types.Contains(r.Type))
                && (string.Equals(r.Name.Trim(), nameOrId.Trim(), StringComparison.OrdinalIgnoreCase)
                    || string.Equals(r.BaseName.Trim(), nameOrId.Trim(), StringComparison.OrdinalIgnoreCase)))
            .OrderBy(r => Array.IndexOf(types, r.Type)).FirstOrDefault();
    }

    /// <summary>
    /// Builds a character from a CHARACTER or RACE record (name or string id). <paramref name="installRoot"/> resolves the
    /// <c>.\data\...</c> paths of body and physics files.
    /// </summary>
    public static CharacterAppearance Build(GameDatabase db, string installRoot, string nameOrId, CharacterOptions? options = null)
    {
        options ??= new CharacterOptions();
        var record = Find(db, nameOrId, FcsRecordType.Character, FcsRecordType.Race, FcsRecordType.AnimalCharacter)
            ?? throw new KeyNotFoundException($"No CHARACTER, RACE or ANIMAL_CHARACTER record '{nameOrId}'.");
        if (record.Type == FcsRecordType.AnimalCharacter)
        {
            if (options.Seed is not { } animalSeed) return BuildAnimal(db, installRoot, record);

            var animalFaction = options.Faction is { } fName ? Find(db, fName, FcsRecordType.Faction) : null;
            var animalRace = CharacterGenerator.ChooseAnimalRace(db, record, animalSeed, animalFaction, options.RaceOverride, options.AllowedRaces);
            return BuildAnimal(db, installRoot, record, DefaultAnimalBackpack(db, record), animalRace);
        }

        // With a seed the generator rolls everything (docs/characters.md, "Generating a character").
        var faction = options.Faction is { } factionName ? Find(db, factionName, FcsRecordType.Faction) : null;
        var loadout = RollLoadout(db, installRoot, record, options, faction);
        Random? random = null;
        var notes = new List<string>();
        GameRecord? character = record.Type == FcsRecordType.Character ? record : null;
        faction ??= loadout?.Faction
            ?? character?.GetReferences("faction").Select(r => db.Find(r.TargetStringId))
                .FirstOrDefault(f => f is { Type: FcsRecordType.Faction });

        var (body, bodyFile) = ReadBody(installRoot, character, loadout, notes);
        var race = ResolveRace(db, record, character, loadout, body, random, notes);
        bool female = ResolveFemale(options, loadout, body, character, race, notes);
        var result = CreateResult(db, race, female, body, bodyFile, loadout, character, faction, random, notes);
        result.Notes.AddRange(notes);
        AddPoseWeights(result, body);

        var (items, materials, colours) = CollectItems(db, options, character, loadout, random);
        AddEquipped(db, result, options, items);
        var worn = WornArmour(items);
        if (options.HideHat) worn.RemoveAll(IsHat);
        bool headless = ApplyDecapitation(result, loadout, worn);
        if (ModLooks.HasExtras && body is not null) AddExtras(result, body, race, female, worn);
        result.Shaved = options.Shaved ?? character?.GetBool("shaved") == true;
        result.HeadgearHair = options.HeadgearHair;
        AddHairAndBeard(db, result, body, character, race, random, female, worn, headless);
        AddWornItems(db, result, race, female, items, worn, materials, colours, character, faction, loadout);

        var weapons = ChooseWeapons(db, options, character, loadout, items);
        result.LoadAttachmentPoints(installRoot, race);
        AddWeapons(result, female, weapons, options);
        AddCarriedLights(db, installRoot, result, worn, items, loadout, female, options);
        return result;
    }

    /// <summary>
    /// The loadout a seeded build rolls (the generator takes the options' faction, race override and crossbow levels); none without a seed, and the
    /// options' own wins.
    /// </summary>
    static Loadout? RollLoadout(GameDatabase db, string installRoot, GameRecord record, CharacterOptions options, GameRecord? faction)
    {
        return options.Loadout ?? (options.Seed is { } seed
            ? CharacterGenerator.Generate(db, installRoot, record, seed, options.Female, faction, options.RaceOverride, options.CrossbowLevels,
                options.AllowedRaces)
            : null);
    }

    /// <summary>
    /// The body file (.bod2): the loadout's appearance (a generated one has no file), else the CHARACTER's <c>body</c> read from the install; a file
    /// that does not read is a note.
    /// </summary>
    static (AppearanceFile? Body, string? BodyFile) ReadBody(string installRoot, GameRecord? character, Loadout? loadout, List<string> notes)
    {
        // CHARACTER "body": empty = random body.
        AppearanceFile? body = loadout?.Appearance;
        string? bodyFile = character?.GetPath("body") is { Length: > 0 } b ? b : null;
        if (loadout is not null)
        {
            if (loadout.Generated) bodyFile = null;
            notes.AddRange(loadout.Notes);
        }
        else if (bodyFile is not null)
        {
            var path = CharacterGenerator.Resolve(installRoot, bodyFile);
            try
            {
                body = AppearanceFile.Read(path);
            }
            catch (Exception e) when (e is IOException or FcsFormatException or UnauthorizedAccessException)
            {
                notes.Add($"body file {bodyFile}: {e.Message}");
            }
        }

        return (body, bodyFile);
    }

    /// <summary>
    /// The race: the loadout's, else the CHARACTER's <c>race</c> (a RACE record is its own), else the body file's; the default race when none is named.
    /// </summary>
    static GameRecord ResolveRace(
        GameDatabase db, GameRecord record, GameRecord? character, Loadout? loadout, AppearanceFile? body, Random? random, List<string> notes)
    {
        // Race: CHARACTER "race" overrides the body file's (fcs.def); RACE records are their own race.
        GameRecord? race = loadout?.Race ?? (record.Type == FcsRecordType.Race ? record : null);
        race ??= Pick(db, CharacterGenerator.RaceCandidates(character!), random, r => r.Values.Value0);
        if (race is null && body?.RaceId is { } bodyRace) race = db.Find(bodyRace);
        if (race is null)
        {
            race = Find(db, CharacterGenerator.DefaultRaceId, FcsRecordType.Race)
                ?? throw new KeyNotFoundException($"'{record.Name}' ({record.StringId}) has no race.");
            notes.Add($"no race: default {CharacterGenerator.DefaultRaceId}");
        }

        return race;
    }

    /// <summary>
    /// Whether the character is female: the options', else the loadout's, the body file's, else the CHARACTER's female chance; a single-gender race
    /// is male.
    /// </summary>
    static bool ResolveFemale(
        CharacterOptions options, Loadout? loadout, AppearanceFile? body, GameRecord? character, GameRecord race, List<string> notes)
    {
        bool female = options.Female ?? loadout?.Female ?? body?.Female ?? (character is not null && character.GetInt("female chance") >= 50);
        if (female && race.GetBool("single gender"))
        {
            female = false;
            notes.Add("race is single gender: male mesh used");
        }

        return female;
    }

    /// <summary>
    /// The head: the body file's when the race lists it among its <c>heads male</c> / <c>heads female</c> (<paramref name="g"/>), else the
    /// race's first (or rolled) one; a race that lists no head keeps the body file's.
    /// </summary>
    static GameRecord? HeadOf(GameDatabase db, GameRecord race, string g, AppearanceFile? body, Random? random)
    {
        var heads = race.GetReferences($"heads {g}");
        var own = body?.HeadId is { } id ? db.Find(id) : null;

        // The original's AppearanceHuman::updateCharaterTexture (FUN_140533b50) keeps a head only when the race's list for the gender has it
        // (FUN_14007c9e0) and picks from that list otherwise: a body file made for another race (Eyegore's, a Hive Soldier Drone's, on a
        // South Hive soldier) takes the race's head (docs/characters.md "Body files").
        if (own is not null && heads.Any(h => h.TargetStringId == own.StringId)) return own;

        return Pick(db, heads, random, r => Math.Max(r.Values.Value0, 1)) ?? own;
    }

    /// <summary>
    /// The appearance with its body meshes and textures, head and hair colour; its notes and pose weights are added by the caller.
    /// </summary>
    static CharacterAppearance CreateResult(
        GameDatabase db, GameRecord race, bool female, AppearanceFile? body, string? bodyFile, Loadout? loadout, GameRecord? character,
        GameRecord? faction, Random? random, List<string> notes)
    {
        string g = female ? "female" : "male";

        // Only the race names the body: the original's chooseBodyMesh never reads CHARACTER "mesh" (docs/characters.md "Characters that
        // cannot be drawn").
        string bodyMesh = race.GetPath($"{g} mesh");

        // A race with no body mesh: a mod's record left as a stub when the mod that defines it is not loaded.
        if (bodyMesh.Length == 0)
        {
            // The original's Appearance::chooseBodyMesh (FUN_14052cd20): a race that names no mesh for the gender draws "human_male.mesh", whatever
            // the gender (docs/characters.md "Characters that cannot be drawn").
            bodyMesh = "human_male.mesh";
            notes.Add($"race '{race.Name}' has no {g} mesh: 'human_male.mesh' is drawn, as the original does");
        }
        var head = HeadOf(db, race, g, body, random);

        return new CharacterAppearance
        {
            Character = character,
            Race = race,
            Female = female,
            Body = body,
            BodyFile = bodyFile,
            Loadout = loadout,
            Faction = faction,
            BodyMesh = bodyMesh,
            BodyTexture = FilePath(race, $"body texture {g}"),
            BodyNormal = FilePath(race, $"nm {g}"),
            BodyNormalStrong = FilePath(race, $"nm {g} strong"),
            BodyNormalSkinny = FilePath(race, $"nm {g} skinny"),
            BodyMask = FilePath(race, $"body mask {g}"),
            PartMap = FilePath(race, $"part map {g}"),
            Head = head,
            SkinToneParameter = body?.SkinTone is { } tone ? Vector3.One - tone : Vector3.Zero,
            HairColour = HairColourOf(db, race, body, random),
        };
    }

    /// <summary>
    /// The code mods' extras for a person's look (docs/modding.md "Look extras"): their pose weights set over the body's (0 takes one off), their
    /// tints and images over the skin, their body in place of the race's, their radial bulges and the body regions they hide; asked with the
    /// ARMOUR worn.
    /// </summary>
    static void AddExtras(CharacterAppearance result, AppearanceFile body, GameRecord race, bool female, List<GameRecord> worn)
    {
        var context = new LookExtrasContext(body.Record, race, female, result.Head) { Worn = worn.AsReadOnly() };
        if (ModLooks.Merged(context) is not { } extras) return;

        result.ExtraRegions = extras.HiddenRegions;
        result.HiddenRegions |= extras.HiddenRegions;

        foreach (var (name, weight) in extras.PoseWeights)
        {
            if (weight != 0) result.PoseWeights[name] = weight;
            else result.PoseWeights.Remove(name);
        }

        result.Tints = extras.Tints;
        result.Decals = extras.Decals;
        if (extras.Bulges.Count > 0)
        {
            result.Bulges = extras.Bulges.AsReadOnly();
            result.BaseBulgeCount = result.Bulges.Count;
        }

        if (extras.Body is { } swapped) result.UseBody(swapped);
    }

    /// <summary>
    /// Draws <paramref name="body"/> in place of the race's body: its mesh and files, without the race's strong and skinny normal maps, which are
    /// made for the race's mesh.
    /// </summary>
    internal void UseBody(LookBody body)
    {
        BodyMesh = body.Mesh;
        BodyTexture = body.Texture;
        BodyNormal = body.Normal;
        BodyNormalStrong = null;
        BodyNormalSkinny = null;
        BodyMask = body.Mask;
        ModBody = true;
        PartMap = body.PartMap;
    }

    /// <summary>
    /// The body's non-zero pose weights, by name.
    /// </summary>
    static void AddPoseWeights(CharacterAppearance result, AppearanceFile? body)
    {
        if (body is not null)
            foreach (var (key, value) in body.Floats)
                if (value != 0) result.PoseWeights[key] = value;
    }

    /// <summary>
    /// The clothing and backpack of the character with each item's material and colour: a loadout's items keep their instance's colour (null: none,
    /// the scheme applies), any other item is new and coloured by its record. Nothing when naked.
    /// </summary>
    static (List<GameRecord> Items, Dictionary<GameRecord, GameRecord> Materials, Dictionary<GameRecord, LoadoutItem> Colours) CollectItems(
        GameDatabase db, CharacterOptions options, GameRecord? character, Loadout? loadout, Random? random)
    {
        // Equipment: CHARACTER lists (unless naked) plus --equip, then hair/beard unless a worn item hides them.
        var items = new List<GameRecord>();
        var materials = new Dictionary<GameRecord, GameRecord>();
        var colours = new Dictionary<GameRecord, LoadoutItem>();
        if (loadout is not null && !options.Naked)
        {
            foreach (var c in loadout.Clothing)
            {
                items.Add(c.Record);
                if (c.Material is { } m) materials[c.Record] = m;
                colours[c.Record] = c;
            }

            if (loadout.Backpack is { } pack)
            {
                items.Add(pack.Record);
                colours[pack.Record] = pack;
            }
        }
        else if (character is not null && !options.Naked)
        {
            items.AddRange(ChooseClothing(db, character, random));

            // backpack: (1, chance), val1 an absolute chance (fcs.def), 0 counting as 100 (CharacterGenerator.RollBackpack). Without a seed: worn
            // if the chance is 50 or more.
            foreach (var r in character.GetReferences("backpack"))
            {
                int chance = r.Values.Value1 == 0 ? 100 : r.Values.Value1;
                if (db.Find(r.TargetStringId) is not { } pack || (random is null ? chance < 50 : random.Next(100) >= chance)) continue;

                items.Add(pack);
                break;
            }
        }

        return (items, materials, colours);
    }

    /// <summary>
    /// Adds the --equip items (one that does not exist is a note) to <paramref name="items"/>. The race's <c>natural armour</c> list adds none:
    /// the original never reads it (docs/characters.md).
    /// </summary>
    static void AddEquipped(GameDatabase db, CharacterAppearance result, CharacterOptions options, List<GameRecord> items)
    {
        foreach (var name in options.Equip)
        {
            var item = Find(db, name, FcsRecordType.Armour, FcsRecordType.Weapon, FcsRecordType.Crossbow, FcsRecordType.Attachment,
                FcsRecordType.Container, FcsRecordType.LimbReplacement, FcsRecordType.Item);
            if (item is null) result.Notes.Add($"--equip '{name}': no such item");
            else items.Add(item);
        }
    }

    /// <summary>
    /// The armour worn: an ARMOUR in a slot replaces an earlier one in the same slot (--equip comes last, so it wins).
    /// </summary>
    static List<GameRecord> WornArmour(List<GameRecord> items)
    {
        var worn = new List<GameRecord>();
        foreach (var item in items.Where(i => i.Type == FcsRecordType.Armour))
        {
            worn.RemoveAll(w => w.GetInt("slot", 5) == item.GetInt("slot", 5));
            worn.Add(item);
        }

        return worn;
    }

    /// <summary>
    /// A cut-off head (Meitou decapitation) takes its hat along; the hat stays in the inventory. Returns whether the head is cut off.
    /// </summary>
    static bool ApplyDecapitation(CharacterAppearance result, Loadout? loadout, List<GameRecord> worn)
    {
        bool headless = loadout?.Decapitated == true;
        result.Headless = headless;
        if (headless) worn.RemoveAll(IsHat);
        return headless;
    }

    /// <summary>
    /// Whether the body's head is hidden (<see cref="HiddenRegions"/>), which leaves out the hair and beard.
    /// </summary>
    public bool HidesHead => (HiddenRegions & BodyRegions.Head) != 0;

    /// <summary>
    /// The regions a worn item hides (docs/characters.md "Hidden body regions"): its <c>hide body</c> list, both hands for a <c>hide hands</c>; a
    /// name that is no region is a note (once, however often the item is read) and hides nothing.
    /// </summary>
    BodyRegions HideBodyOf(GameRecord worn)
    {
        var regions = BodyRegionNames.Parse(worn.GetString("hide body"), out var unknown);
        string? note = unknown is null ? null : $"'{worn.Name}': hide body names no region '{string.Join("', '", unknown)}'";
        if (note is not null && !Notes.Contains(note)) Notes.Add(note);
        if (worn.GetBool("hide hands")) regions |= BodyRegions.Hands;
        return regions;
    }

    /// <summary>
    /// Hides <paramref name="regions"/> on top of <see cref="HiddenRegions"/>; the head takes the hair and beard already added off too, keeping
    /// them for a costume swap that uncovers it (<see cref="HeadHair"/>), and leaves no hat-hidden hair for dynamic hair fitting to bring back
    /// (<see cref="HiddenHair"/>).
    /// </summary>
    void HideRegions(BodyRegions regions)
    {
        HiddenRegions |= regions;
        if (!HidesHead) return;

        if (!Headless)
        {
            HeadHair ??= Hair ?? HiddenHair;
            HeadBeard ??= Beard;
        }

        Parts.RemoveAll(p => p.Slot is AttachSlot.Hair or AttachSlot.Beard);
        Hair = null;
        Beard = null;
        HiddenHair = null;
        HiddenHairPart = null;
    }

    /// <summary>
    /// Whether a worn ARMOUR is in the hat slot.
    /// </summary>
    static bool IsHat(GameRecord worn) => (AttachSlot)worn.GetInt("slot", 5) == AttachSlot.Hat;

    /// <summary>
    /// Whether a worn ARMOUR hides the hair: fcs.def's <c>hide hair</c> (default true) is for hats only.
    /// </summary>
    static bool HidesHair(GameRecord worn) => IsHat(worn) && worn.GetBool("hide hair", true);

    /// <summary>
    /// Whether hair should be hidden by worn headgear, applying any per-character <see cref="HeadgearHairMode"/> override.
    /// </summary>
    static bool ShouldHideHair(List<GameRecord> worn, HeadgearHairMode mode) =>
        worn.Any(IsHat) && mode switch
        {
            HeadgearHairMode.Show => false,
            HeadgearHairMode.Hide => true,
            _ => worn.Any(HidesHair),
        };

    /// <summary>
    /// The hair and beard: the body's, else (for a character without a body file) a rolled hair; a hat hides the hair, a cut-off head takes both off.
    /// </summary>
    static void AddHairAndBeard(
        GameDatabase db, CharacterAppearance result, AppearanceFile? body, GameRecord? character, GameRecord race, Random? random, bool female,
        List<GameRecord> worn, bool headless)
    {
        bool hideHair = ShouldHideHair(worn, result.HeadgearHair);
        bool hideBeard = worn.Any(w => w.GetBool("hide beard"));
        foreach (var w in worn)
        {
            result.HiddenParts |= w.GetInt("hide parts");
            result.HiddenRegions |= result.HideBodyOf(w);
        }

        var hair = body?.HairId is { } hairId ? db.Find(hairId)
            : character is null || body is null ? PickHair(db, race, AttachSlot.Hair, random)
            : null;
        var beard = body?.BeardId is { } beardId ? db.Find(beardId) : null;
        if (result.Shaved)
        {
            hair = null;
            result.Notes.Add("shaved: no hair");
        }

        // A hidden head (hide body) has no hair to fit under a hat either: dynamic hair fitting must not bring it back.
        bool noHead = headless || result.HidesHead;
        if (noHead && !headless) (result.HeadHair, result.HeadBeard) = (hair, beard);
        result.Hair = hideHair || noHead ? null : hair;
        result.HiddenHair = hideHair && !noHead ? hair : null;
        result.Beard = hideBeard || noHead ? null : beard;
        if (hideHair && hair is not null)
        {
            result.Notes.Add($"hair '{hair.Name}' hidden by a hat");
            if (!noHead) result.HiddenHairPart = result.ResolveWornPart(hair, female, worn, recordNotes: false);
        }

        foreach (var attachment in new[] { result.Hair, result.Beard })
            if (attachment is not null) result.AddWorn(attachment, female, worn);
    }

    /// <summary>
    /// The worn armour, the attachments and the limbs, each dyed by its own colour or the wearer's scheme.
    /// </summary>
    static void AddWornItems(
        GameDatabase db, CharacterAppearance result, GameRecord race, bool female, List<GameRecord> items, List<GameRecord> worn,
        Dictionary<GameRecord, GameRecord> materials, Dictionary<GameRecord, LoadoutItem> colours, GameRecord? character, GameRecord? faction,
        Loadout? loadout)
    {
        foreach (var item in worn.Concat(items.Where(i => i.Type is FcsRecordType.Attachment or FcsRecordType.Container)))
        {
            var instance = colours.GetValueOrDefault(item);
            var recordColour = Gameplay.ItemColours.Of(db, item);
            var own = instance?.Colour ?? recordColour;
            var dye = instance?.DyeEnabled == false
                ? Gameplay.ItemColours.HasDontColorise(item) ? null : recordColour
                : Gameplay.ItemColours.Assigned(db, own, character, faction);

            result.AddWorn(item, female, worn, materials.GetValueOrDefault(item), dye, instance?.DyeEnabled);
        }

        // A limb's item is dyed like clothing: its own colour (a new one's: its record's), else the wearer's scheme.
        result.AddLimbParts(
            db, race, female, items.Where(i => i.Type == FcsRecordType.LimbReplacement), loadout,
            (limb, own) => LimbDye(db, character, faction, limb, own));
    }

    /// <summary>
    /// The dye colour carried by a fitted limb: its own colour, else the wearer's scheme.
    /// </summary>
    static GameRecord? LimbDye(GameDatabase db, GameRecord? character, GameRecord? faction, GameRecord limb, GameRecord? own) =>
        Gameplay.ItemColours.Assigned(db, own ?? Gameplay.ItemColours.Of(db, limb), character, faction);

    /// <summary>
    /// The weapons: the loadout's, else the likeliest of the hip pool and the back pool, then the extra weapons and carried items.
    /// </summary>
    static List<(GameRecord Weapon, string Point, GameRecord? Model)> ChooseWeapons(
        GameDatabase db, CharacterOptions options, GameRecord? character, Loadout? loadout, List<GameRecord> items)
    {
        // Weapons: the loadout's, else the likeliest: the first entry with quantity > 0 of the hip pool (val1 = 0) and of
        // the back pool (val1 ≠ 0), whose absolute chances make the first one win (docs/characters.md). Then --equip weapons.
        var weapons = new List<(GameRecord Weapon, string Point, GameRecord? Model)>();
        if (loadout is not null && !options.Naked)
        {
            weapons.AddRange(loadout.Weapons.Select(w => (w.Weapon, w.Point, w.Model)));
            if (loadout.Crossbow is { } bow) weapons.Add((bow.Weapon, bow.Point, bow.Model));
            weapons.AddRange(loadout.SpareCrossbows.Select(b => (b.Weapon, b.Point, b.Model)));
        }
        else if (character is not null && !options.Naked)
        {
            var listed = character.GetReferences("weapons").Where(r => r.Values.Value0 > 0)
                .Select(r => (Ref: r, Item: db.Find(r.TargetStringId))).Where(w => w.Item is not null).ToList();
            foreach (var back in new[] { false, true })
                if (listed.FirstOrDefault(w => (w.Ref.Values.Value1 != 0) == back).Item is { } weapon)
                    weapons.Add((weapon, back ? "back" : "hip", null));
        }

        foreach (var extra in items.Where(i => i.Type is FcsRecordType.Weapon or FcsRecordType.Crossbow or FcsRecordType.Item))
        {
            string point = weapons.All(w => w.Point != "hip") ? "hip" : weapons.All(w => w.Point != "back") ? "back" : "back2";
            weapons.Add((extra, point, null));
        }

        return weapons;
    }

    /// <summary>
    /// Places the weapons and crossbows. A fight draws the first WEAPON of the hip or of the back, by the arms (CharacterAssembly.MakeFighter,
    /// Fighter.Weapon): each gets its sheathed and drawn meshes, the renderer shows one set. The back one may hang at <c>back2</c> (row 1 of the
    /// section) with no weapon above it (#967: drawn invisible).
    /// </summary>
    static void AddWeapons(
        CharacterAppearance result, bool female, List<(GameRecord Weapon, string Point, GameRecord? Model)> weapons, CharacterOptions options)
    {
        int hipInHand = weapons.FindIndex(w => w.Weapon.Type == FcsRecordType.Weapon && w.Point == "hip");
        int backInHand = weapons.FindIndex(w => w.Weapon.Type == FcsRecordType.Weapon && w.Point is "back" or "back2");
        int bowInHand = weapons.FindIndex(w => w.Weapon.Type == FcsRecordType.Crossbow);
        for (int i = 0; i < weapons.Count; i++)
            if (weapons[i].Weapon.Type == FcsRecordType.Crossbow)
                result.AddCrossbow(weapons[i].Weapon, weapons[i].Point, drawable: i == bowInHand, weapons[i].Model);
            else result.AddWeapon(weapons[i].Weapon, female, weapons[i].Point, drawn: options.WeaponDrawn && i == 0, backCount: 0, weapons[i].Model,
                both: !options.WeaponDrawn && (i == hipInHand || i == backInHand), back: i == backInHand);
    }

    /// <summary>
    /// The lanterns the worn items and carried items bring: their lights, rolled with the build's seed, and their meshes.
    /// </summary>
    static void AddCarriedLights(
        GameDatabase db, string installRoot, CharacterAppearance result, List<GameRecord> worn, List<GameRecord> items, Loadout? loadout,
        bool female, CharacterOptions options)
    {
        var lightRoll = new Random(loadout?.Seed ?? options.Seed ?? 0);
        foreach (var item in worn.Concat(items.Where(i => i.Type is FcsRecordType.Attachment or FcsRecordType.Container))
            .Concat(loadout?.Carried.Select(c => c.Record) ?? []))
            result.AddLantern(db, installRoot, item, female, lightRoll);
    }

    /// <summary>
    /// The lantern <paramref name="item"/> carries, if any: its light and its meshes (<see cref="CarriedLights"/>).
    /// </summary>
    void AddLantern(GameDatabase db, string installRoot, GameRecord item, bool female, Random lightRoll)
    {
        if (CarriedLights.From(db, installRoot, item, female, lightRoll) is { } carried) Lights.Add(carried);
        Parts.AddRange(CarriedLights.Meshes(db, installRoot, item, female));
    }

    /// <summary>
    /// The record's path field, or null when it is empty.
    /// </summary>
    static string? FilePath(GameRecord record, string field) => record.GetPath(field) is { Length: > 0 } p ? p : null;

    #endregion

    #region Building an animal

    /// <summary>
    /// The id of the race an ANIMAL_CHARACTER names: its first <c>race</c> reference with a positive chance, else (a list whose chances are all 0:
    /// mods' single-race animals such as "Great Beak Thing") its first reference; null without any. docs/game/animals.md "Appearance".
    /// </summary>
    public static string? AnimalRaceId(GameRecord animal)
    {
        var refs = animal.GetReferences("race");
        foreach (var r in refs)
        {
            if (r.Values.Value0 > 0) return r.TargetStringId;
        }

        return refs.Count > 0 ? refs[0].TargetStringId : null;
    }

    /// <summary>
    /// An animal's look as it is made: wearing the first CONTAINER of its ANIMAL_CHARACTER's <c>backpack</c> list, as a new animal's inventory does
    /// (<c>ItemFactory.AddAnimalBackpacks</c>).
    /// </summary>
    public static CharacterAppearance BuildAnimal(GameDatabase db, string installRoot, GameRecord animal) =>
        BuildAnimal(db, installRoot, animal, DefaultAnimalBackpack(db, animal), race: null);

    /// <summary>
    /// An animal's look using its default race (<see cref="AnimalRaceId"/>) and wearing <paramref name="backpack"/> (null: none).
    /// </summary>
    public static CharacterAppearance BuildAnimal(GameDatabase db, string installRoot, GameRecord animal, GameRecord? backpack) =>
        BuildAnimal(db, installRoot, animal, backpack, race: null);

    /// <summary>
    /// An animal's look (docs/game/animals.md "Appearance", <b>Verified</b> against the records): the ANIMAL_CHARACTER names no mesh or texture; its
    /// race does, as a person's: <c>male mesh</c> (every animal race names the same file for both genders, so the male one is used), <c>body texture
    /// male</c>, <c>nm male</c>, and the fur as its <c>hairs</c> ATTACHMENT (a mesh on the body's skeleton, coloured by the race's <c>hair
    /// colors</c>). No head, no body file, no clothing, no visible weapon (the natural weapon has no mesh). The worn <paramref name="backpack"/>
    /// (null: none) is drawn on the body's skeleton like a person's and carries its lantern. <paramref name="race"/> (null: the record's default
    /// race via <see cref="AnimalRaceId"/>, else Greenlander) picks the variant race; callers can share one instance per animal record, race and bag.
    /// </summary>
    public static CharacterAppearance BuildAnimal(GameDatabase db, string installRoot, GameRecord animal, GameRecord? backpack, GameRecord? race)
    {
        // No race: the original logs "Missing race" and uses the Greenlander RACE by id (docs/characters.md "Generating a character").
        race ??= AnimalRaceId(animal) is { } raceId && db.Find(raceId) is { Type: FcsRecordType.Race } found
            ? found
            : db.Find(CharacterGenerator.DefaultRaceId) is { Type: FcsRecordType.Race } fallback
                ? fallback
                : throw new KeyNotFoundException($"'{animal.Name}' has no race.");
        var result = new CharacterAppearance
        {
            Animal = animal,
            AnimalBackpack = backpack,
            Race = race,
            Female = false,
            BodyMesh = race.GetPath("male mesh"),
            BodyTexture = FilePath(race, "body texture male"),
            BodyNormal = FilePath(race, "nm male"),
            HairColour = HairColourOf(db, race, null, null),
        };
        result.Hair = PickHair(db, race, AttachSlot.Hair, null);
        if (result.Hair is not null) result.AddWorn(result.Hair, false, []);
        result.LoadAttachmentPoints(installRoot, race);
        if (backpack is null) return result;

        // The bag's mesh (Garru Backpack: pack_beast_luggage.mesh) is skinned to the animal's bones; its physics attachment holds the lantern.
        result.AddWorn(backpack, false, []);
        result.AddLantern(db, installRoot, backpack, false, new Random(0));
        return result;
    }

    /// <summary>
    /// The first CONTAINER of the animal's <c>backpack</c> list, whatever its values; null when it lists none.
    /// </summary>
    public static GameRecord? DefaultAnimalBackpack(GameDatabase db, GameRecord animal) =>
        animal.GetReferences("backpack").Select(r => db.Find(r.TargetStringId)).FirstOrDefault(r => r is { Type: FcsRecordType.Container });

    #endregion

    #region Parts

    /// <summary>
    /// The attachment points: <c>hands</c> and the race's <c>attachment points</c> file; a file that does not read is a note.
    /// </summary>
    void LoadAttachmentPoints(string installRoot, GameRecord race)
    {
        AttachmentPoints["hands"] = new AttachmentPoint("hands", "Bip01 Prop2", Vector3.Zero, Quaternion.Identity);
        if (race.GetPath("attachment points") is not { Length: > 0 } file) return;
        var path = CharacterGenerator.Resolve(installRoot, file);
        try
        {
            var phs = PhysicsAttachmentFile.ReadFile(path);
            foreach (var actor in phs.Actors)
                if (actor.Bone is not null)
                    foreach (var point in actor.Points)
                    {
                        var (position, rotation) = actor.Offset(point);
                        AttachmentPoints[actor.Name] = new AttachmentPoint(actor.Name, actor.Bone, position, rotation);
                    }
        }
        catch (Exception e) when (e is IOException or FormatException or NotSupportedException or UnauthorizedAccessException)
        {
            Notes.Add($"attachment points {file}: {e.Message}");
        }
    }

    /// <summary>
    /// The limbs: the <c>--equip</c> LIMB_REPLACEMENTs in <paramref name="equipped"/>, then <paramref name="loadout"/>'s stumps and prosthetics,
    /// each dyed by <paramref name="dye"/> (record, the item's own colour). Boots (not <c>is locked</c>) over exactly one prosthetic leg lose that
    /// leg's half.
    /// </summary>
    void AddLimbParts(GameDatabase db, GameRecord race, bool female, IEnumerable<GameRecord> equipped, Loadout? loadout, Func<GameRecord, GameRecord?,
            GameRecord?> dye)
    {
        foreach (var item in equipped)
            AddLimb(item, female, dye(item, null));
        if (loadout is null) return;

        AddLimbs(db, race, female, loadout.Limbs, dye);
        bool left = loadout.Limbs[2]?.State == 2, right = loadout.Limbs[3]?.State == 2;
        if (left == right) return;

        for (int i = 0; i < Parts.Count; i++)
            if (Parts[i] is { Slot: AttachSlot.Boots } boots && boots.Record.Type == FcsRecordType.Armour && !boots.Record.GetBool("is locked"))
                Parts[i] = boots with { HideSide = left ? 1 : 2 };
    }

    /// <summary>
    /// The non-natural limbs of <paramref name="limbs"/> (<c>FUN_1400d0190</c>, <c>uses_limb_replacement</c>): a stump shows the race's <c>limb
    /// replacement</c> entry whose <c>slot</c> is 50 + k, a replaced limb its prosthetic (a stump's without one); a crushed limb gets no mesh (the
    /// original attaches none for state 3) but stays hidden.
    /// </summary>
    void AddLimbs(GameDatabase db, GameRecord race, bool female, IReadOnlyList<LoadoutLimb?> limbs, Func<GameRecord, GameRecord?, GameRecord?> dye)
    {
        for (int k = 0; k < limbs.Count; k++)
        {
            if (limbs[k] is not { State: > 0 } limb) continue;
            HiddenLimbs |= 1 << k;
            if (limb.State == 3) continue;
            var record = limb.State == 2 ? limb.Prosthetic : null;
            record ??= race.GetReferences("limb replacement").Select(r => db.Find(r.TargetStringId))
                .FirstOrDefault(r => r is { Type: FcsRecordType.LimbReplacement } && r.GetInt("slot") == 50 + k);
            if (record is not null) AddLimb(record, female, dye(record, limb.State == 2 ? limb.Colour : null));
        }
    }

    /// <summary>
    /// A LIMB_REPLACEMENT mesh on the body's skeleton (<c>mesh</c> / <c>mesh female</c>), dyed with <paramref name="colour"/> when its material has a
    /// <c>color map</c> (docs/characters.md "Clothing colours"); hides its slot's natural limb.
    /// </summary>
    void AddLimb(GameRecord limb, bool female, GameRecord? colour)
    {
        if (limb.GetInt("slot") - 50 is >= 0 and < 4 and var k) HiddenLimbs |= 1 << k;
        string field = female && limb.GetPath("mesh female").Length > 0 ? "mesh female" : "mesh";
        if (limb.GetPath(field) is { Length: > 0 } mesh)
            Parts.Add(new CharacterPart { Record = limb, Mesh = mesh, Field = field, Mode = AttachMode.SharedSkeleton, Colour = colour });
    }

    /// <summary>
    /// A worn item (ATTACHMENT, ARMOUR) on the body's skeleton by gender, its overlap mesh when an <c>overlap items</c> item is worn too, and
    /// an ARMOUR's vest texture as a body layer.
    /// </summary>
    void AddWorn(GameRecord item, bool female, List<GameRecord> worn, GameRecord? material = null, GameRecord? colour = null,
        bool? dyeEnabled = null)
    {
        if (ResolveWornPart(item, female, worn, material, colour, dyeEnabled, recordNotes: true) is { } part) Parts.Add(part);
    }

    /// <summary>
    /// Resolves a worn item (ATTACHMENT, ARMOUR) to its shared-skeleton <see cref="CharacterPart"/> and, when <paramref name="recordNotes"/> is
    /// true, records an ARMOUR's shirt vest layer and missing-mesh note. Null when the item has no mesh for this gender.
    /// </summary>
    CharacterPart? ResolveWornPart(GameRecord item, bool female, List<GameRecord> worn, GameRecord? material = null, GameRecord? colour = null,
        bool? dyeEnabled = null, bool recordNotes = true)
    {
        AttachSlot? slot = item.Type == FcsRecordType.Attachment ? (AttachSlot)item.GetInt("attach slot", (int)AttachSlot.Hair)
            : item.Ints.ContainsKey("slot") ? (AttachSlot)item.GetInt("slot") : null;

        // Mesh: by gender, no fallback for shared-skeleton items; "overlap mesh" when an "overlap items" item is worn too.
        string field = female ? "mesh female" : "mesh";
        string mesh = item.GetPath(field);
        if (item.Type == FcsRecordType.Armour)
        {
            var overlaps = item.GetReferences("overlap items").Select(r => r.TargetStringId).ToHashSet(StringComparer.Ordinal);
            string overlapField = female ? "overlap mesh female" : "overlap mesh";
            if (worn.Any(w => overlaps.Contains(w.StringId)) && item.GetPath(overlapField) is { Length: > 0 } overlap)
            {
                mesh = overlap;
                field = overlapField;
            }

            // Only the shirt slot's vest texture reaches the body (FUN_140533b50); mods put one on body armour and collars too (#533).
            // Fall back to the base (male) vest paths when female-specific fields are empty so modded shirts still render on female characters (#3707).
            string vest = female ? " female" : "";
            string diffuse = item.GetPath("vest texture" + vest);
            if (diffuse.Length == 0 && female) diffuse = item.GetPath("vest texture");
            if (recordNotes && slot == AttachSlot.Shirt && diffuse.Length > 0)
            {
                string? normal = FilePath(item, "vest normalmap" + vest) ?? (female ? FilePath(item, "vest normalmap") : null);
                string? colourMap = FilePath(item, "vest colormap" + vest) ?? (female ? FilePath(item, "vest colormap") : null);
                var layer = new BodyLayer(item, diffuse, normal, colourMap, colour);
                BodyLayers.Add(layer with { ForceDye = dyeEnabled == true });
            }
        }

        if (mesh.Length == 0)
        {
            if (recordNotes && female && item.GetPath("mesh").Length > 0) Notes.Add($"[Appearance] No female mesh for '{item.Name}'");
            return null;
        }

        return new CharacterPart
        {
            Record = item,
            Mesh = mesh,
            Field = field,
            Mode = AttachMode.SharedSkeleton,
            Slot = slot,
            Material = material,
            Colour = colour,
            DyeEnabled = dyeEnabled,
        };
    }

    /// <summary>
    /// A weapon's meshes in the attachment point <paramref name="slot"/> (the second back slot when one is taken): the bare blade and the
    /// sheath drawn, else the sheathed mesh.
    /// </summary>
    /// <param name="both">Both sets: the sheathed mesh tagged <see cref="WeaponShown.Sheathed"/>, the drawn ones <see cref="WeaponShown.Drawn"/> (a
    /// renderer that follows the fight); with <paramref name="back"/> <see cref="WeaponShown.BackSheathed"/> and
    /// <see cref="WeaponShown.BackDrawn"/>.</param>
    void AddWeapon(GameRecord weapon, bool female, string slot, bool drawn, int backCount, GameRecord? model = null, bool both = false,
            bool back = false)
    {
        if (IsWornWeapon(weapon))
        {
            AddWornWeapon(weapon, female, model);
            return;
        }

        if (slot == "back" && backCount > 0) slot = "back2";
        string Field(string f) => f == "mesh" && female && weapon.GetPath("mesh female").Length > 0 ? "mesh female" : f;
        bool bare = weapon.GetPath("bare sword").Length > 0;
        var local = WeaponLocal(weapon, model);
        if ((drawn || both) && bare)
        {
            var shown = !both ? WeaponShown.Always : back ? WeaponShown.BackDrawn : WeaponShown.Drawn;
            Parts.Add(new CharacterPart { Record = weapon, Mesh = weapon.GetPath("bare sword"), Field = "bare sword", Mode = AttachMode.Bone,
                    Slot = AttachSlot.Weapon, Point = "hands", Material = model, Shown = shown, Local = local });
            if (weapon.GetPath("sheath") is { Length: > 0 } sheath)
                Parts.Add(new CharacterPart { Record = weapon, Mesh = sheath, Field = "sheath", Mode = AttachMode.Bone, Slot = AttachSlot.Weapon,
                        Point = slot, Material = model, Shown = shown, Local = local });
            if (!both) return;
        }
        // Mode-0 items fall back from "mesh female" to "mesh" (ogre-skeleton.md).
        string field = Field("mesh");
        if (weapon.GetPath(field) is not { Length: > 0 } mesh)
        {
            Notes.Add($"'{weapon.Name}' has no mesh");
            return;
        }
        Parts.Add(new CharacterPart
        {
            Record = weapon,
            Mesh = mesh,
            Field = field,
            Mode = AttachMode.Bone,
            Slot = AttachSlot.Weapon,
            Point = slot,
            Material = model,
            Shown = !(both && bare) ? WeaponShown.Always : back ? WeaponShown.BackSheathed : WeaponShown.Sheathed,
            Local = local
        });
    }

    /// <summary>
    /// Whether a WEAPON is worn on the body instead of hung and drawn (engine extension, docs/characters.md "Worn unarmed weapons"): one of the
    /// unarmed <c>skill category</c>, which a fight uses as fists and so never draws.
    /// </summary>
    public static bool IsWornWeapon(GameRecord weapon) =>
        weapon.Type == FcsRecordType.Weapon && Gameplay.Combat.WeaponData.IsUnarmedRecord(weapon);

    /// <summary>
    /// A worn unarmed weapon (<see cref="IsWornWeapon"/>): its <c>mesh</c> (by gender) skinned to the body's skeleton like armour, shown whether
    /// the character fights or not, in its grade's model; the regions its <c>hide body</c> names are hidden, and with <c>hide hands</c> the body's
    /// hands (<see cref="HiddenRegions"/>).
    /// </summary>
    void AddWornWeapon(GameRecord weapon, bool female, GameRecord? model)
    {
        string field = female && weapon.GetPath("mesh female").Length > 0 ? "mesh female" : "mesh";
        if (weapon.GetPath(field) is not { Length: > 0 } mesh)
        {
            Notes.Add($"'{weapon.Name}' has no mesh");
            return;
        }

        Parts.Add(new CharacterPart
        {
            Record = weapon,
            Mesh = mesh,
            Field = field,
            Mode = AttachMode.SharedSkeleton,
            Slot = AttachSlot.Weapon,
            Material = model,
        });
        if (weapon.GetBool("hide hands")) HiddenHands = 3;
        HideRegions(HideBodyOf(weapon));
    }

    /// <summary>
    /// A weapon's meshes are scaled by the item's and its model's scale fields (<see cref="ItemIconStyle.WeaponScale"/>; <c>setupItemMaterial</c>
    /// sets it on every WEAPON attachment's node): the wakizashi is the katana's meshes at 0.95 overall and 0.9 in length. Null when unscaled.
    /// </summary>
    static Matrix4x4? WeaponLocal(GameRecord weapon, GameRecord? model) =>
        ItemIconStyle.WeaponScale(weapon, model) is var scale && scale != Vector3.One ? Matrix4x4.CreateScale(scale) : null;

    /// <summary>
    /// A crossbow (docs/characters.md "Crossbows", <b>Observed</b>): its <c>mesh</c>, <c>extra mesh loaded</c> / <c>extra mesh unloaded</c> and a
    /// <c>live ammo</c> bolt per shot (by <see cref="CharacterPart.ShownShots"/>) at <paramref name="slot"/>, pushed out by its <c>equip offset</c>
    /// (default 1.2) along the point's z, and, for the one a fight draws (<paramref name="drawable"/>), the same in the <c>hands</c> point without
    /// the offset while shooting (<see cref="WeaponShown.RangedDrawn"/>): the original moves the whole crossbow there. Any other hangs unloaded: a
    /// crossbow starts with no bolt in it, and only the one a fight draws is loaded.
    /// </summary>
    void AddCrossbow(GameRecord bow, string slot, bool drawable, GameRecord? model = null)
    {
        if (bow.GetPath("mesh") is not { Length: > 0 } mesh) { Notes.Add($"'{bow.Name}' has no mesh"); return; }
        var offset = new Vector3(0, 0, bow.GetFloat("equip offset", 1.2f));
        string loaded = bow.GetPath("extra mesh loaded"), unloaded = bow.GetPath("extra mesh unloaded");
        string bolt = bow.GetPath("live ammo");

        // A loaded bolt sits at the barrel (barrel pos Y, barrel pos Z, 0 in the crossbow's frame), turned -90 degrees about x, then about z.
        var boltAt = SimRotation.AroundZ(-MathF.PI / 2) * SimRotation.AroundX(-MathF.PI / 2)
            * Matrix4x4.CreateTranslation(bow.GetFloat("barrel pos Y", 0), bow.GetFloat("barrel pos Z", 0), 0);
        int shots = Math.Max(bow.GetInt("num shots", 1), 1);
        foreach (bool hands in drawable ? new[] { false, true } : [false])
        {
            var shown = !drawable ? WeaponShown.Always : hands ? WeaponShown.RangedDrawn : WeaponShown.RangedSheathed;
            var point = hands ? "hands" : slot;
            var at = hands ? Vector3.Zero : offset;
            CharacterPart Part(string file, string field, int whenShots, Matrix4x4? local = null) =>
                new() { Record = bow, Mesh = file, Field = field, Mode = AttachMode.Bone, Slot = AttachSlot.Weapon, Point = point, PointOffset = at,
                        Shown = shown, ShownShots = whenShots, Local = local, Material = model };
            Parts.Add(Part(mesh, "mesh", 0));
            if (unloaded.Length > 0) Parts.Add(Part(unloaded, "extra mesh unloaded", drawable ? -1 : 0));
            if (!drawable) continue;

            if (loaded.Length > 0) Parts.Add(Part(loaded, "extra mesh loaded", 1));
            if (bolt.Length > 0)
                for (int i = 0; i < shots; i++) Parts.Add(Part(bolt, "live ammo", i + 1, boltAt));
        }
    }

    #endregion

    #region Derived looks

    /// <summary>
    /// The head of this look as it falls when cut off (Meitou decapitation): the body and every worn part, drawn head only (<see cref="HeadOnly"/>:
    /// the head bones' vertices of skinned parts, the parts attached to a head bone), so hair, beard, hat and whatever else sits on the head (goggles
    /// in the belt slot) go with it.
    /// </summary>
    public CharacterAppearance SeveredHead()
    {
        var copy = CopyLook();
        copy.HeadOnly = true;
        return copy;
    }

    /// <summary>
    /// This look with <paramref name="item"/>'s <c>mesh</c> in the <c>hands</c> point, as the original attaches an operator's <c>special tool</c>
    /// (docs/game/buildings-production.md "Production"); this look itself when the item has no mesh.
    /// </summary>
    public CharacterAppearance WithHeld(GameRecord item)
    {
        if (item.GetPath("mesh") is not { Length: > 0 } mesh) return this;

        var copy = CopyFull();
        copy.Parts.Add(new CharacterPart { Record = item, Mesh = mesh, Field = "mesh", Mode = AttachMode.Bone, Slot = AttachSlot.Weapon,
                Point = "hands" });
        return copy;
    }

    /// <summary>
    /// This look with <paramref name="bulges"/> moving the body and every part worn on the shared skeleton together (docs/modding.md
    /// "Look bulges"); this look itself when it has those bulges already.
    /// </summary>
    public CharacterAppearance WithBulges(IReadOnlyList<LookBulge> bulges)
    {
        if (ReferenceEquals(bulges, Bulges) || bulges.SequenceEqual(Bulges)) return this;

        var copy = CopyFull();
        copy.Bulges = bulges;
        copy.BaseBulgeCount = bulges.Count;
        copy.HideableBulges = null;
        return copy;
    }

    /// <summary>
    /// Engine helper for stacking simulation layers onto a built look: combines <paramref name="bulges"/> where the first
    /// <paramref name="baseBulgeCount"/> entries are base <see cref="LookExtras.Bulges"/> and <paramref name="hideableBulges"/> (null when none)
    /// marks simulation entries hideable in the editor. Mods should register bulges via <c>AddLookExtras</c> or <c>AddLookBulges</c> instead.
    /// </summary>
    public CharacterAppearance WithSimulationBulges(IReadOnlyList<LookBulge> bulges, int baseBulgeCount,
        IReadOnlyList<bool>? hideableBulges = null)
    {
        if (ReferenceEquals(bulges, Bulges) && baseBulgeCount == BaseBulgeCount && ReferenceEquals(hideableBulges, HideableBulges)) return this;

        var copy = CopyFull();
        copy.Bulges = bulges;
        copy.BaseBulgeCount = baseBulgeCount;
        copy.HideableBulges = hideableBulges;
        return copy;
    }

    /// <summary>
    /// Engine helper for character editor previews: appends the live simulation bulge layers from <paramref name="own"/> after this look's base
    /// <see cref="LookExtras.Bulges"/> in exact load order, optionally omitting entries marked hideable when <paramref name="hideHideable"/> is true.
    /// Mods should register bulges via <c>AddLookExtras</c> or <c>AddLookBulges</c> instead.
    /// </summary>
    public CharacterAppearance WithSimulationBulgesFrom(CharacterAppearance own, bool hideHideable = false)
    {
        int simStart = own.BaseBulgeCount;
        if (own.Bulges.Count <= simStart) return this;

        List<LookBulge>? list = null;
        List<bool>? mask = null;
        bool anyHideable = false;
        var ownMask = own.HideableBulges;
        for (int i = simStart; i < own.Bulges.Count; i++)
        {
            bool isHideable = ownMask is not null && i < ownMask.Count && ownMask[i];
            if (hideHideable && isHideable) continue;

            if (list is null)
            {
                list = new List<LookBulge>(Bulges.Count + own.Bulges.Count - simStart);
                for (int b = 0; b < Bulges.Count; b++) list.Add(Bulges[b]);
            }

            if (isHideable && mask is null)
            {
                mask = new List<bool>(list.Capacity);
                for (int m = 0; m < list.Count; m++) mask.Add(false);
            }

            list.Add(own.Bulges[i]);
            mask?.Add(isHideable);
            anyHideable |= isHideable;
        }

        if (list is null) return this;
        return WithSimulationBulges(list.AsReadOnly(), Bulges.Count, anyHideable ? Array.AsReadOnly(mask!.ToArray()) : null);
    }

    /// <summary>
    /// Engine helper for character editor previews: returns this look with hideable simulation bulges removed, or this look itself when it has none.
    /// Mods control visibility with <c>ModLookBulges.HideableInEditor</c> rather than calling this directly.
    /// </summary>
    public CharacterAppearance WithoutHideableBulges()
    {
        if (HideableBulges is not { Count: > 0 } mask) return this;

        var kept = new List<LookBulge>(Bulges.Count);
        for (int i = 0; i < Bulges.Count; i++)
            if (i >= mask.Count || !mask[i]) kept.Add(Bulges[i]);
        return WithSimulationBulges(kept.AsReadOnly(), BaseBulgeCount, hideableBulges: null);
    }

    /// <summary>
    /// This look without its hat (Meitou's Hide hats setting): built again from its loadout with <see cref="CharacterOptions.HideHat"/>, so the
    /// hair and beard the hat hid show and the body parts it hid are drawn. This look itself when it wears no hat ARMOUR or was not built from a
    /// CHARACTER's loadout.
    /// </summary>
    public CharacterAppearance WithoutHat(GameDatabase db, string installRoot)
    {
        if (Character is null || Loadout is null || !Parts.Any(p => p.Slot == AttachSlot.Hat && p.Record.Type == FcsRecordType.Armour)) return this;

        var options = new CharacterOptions
        {
            Loadout = Loadout,
            Shaved = Shaved,
            Faction = Faction?.StringId,
            HideHat = true,
            HeadgearHair = HeadgearHair,
        };
        var bare = Build(db, installRoot, Character.StringId, options);
        bare.Shape = Shape;
        if (Bulges.Count > 0)
        {
            bare.Bulges = Bulges;
            bare.BaseBulgeCount = BaseBulgeCount;
            bare.HideableBulges = HideableBulges;
        }
        return bare;
    }

    /// <summary>
    /// <see cref="CopyLook"/> plus the hidden masks, lights and attachment points kept by whole-character derived looks.
    /// </summary>
    CharacterAppearance CopyFull()
    {
        var copy = CopyLook();
        copy.HiddenLimbs = HiddenLimbs;
        copy.HiddenParts = HiddenParts;
        copy.HiddenHands = HiddenHands;
        copy.HiddenRegions = HiddenRegions;
        copy.ExtraRegions = ExtraRegions;
        (copy.HeadHair, copy.HeadBeard) = (HeadHair, HeadBeard);
        copy.Headless = Headless;
        copy.Lights.AddRange(Lights);
        foreach (var (name, point) in AttachmentPoints) copy.AttachmentPoints[name] = point;
        return copy;
    }

    /// <summary>
    /// A new look with this one's character, race, body, head, hair and colours, its parts, body layers and pose weights: what every look derived
    /// from it (<see cref="SeveredHead"/>, <see cref="WithHeld"/>) keeps, so a field added to the look is copied in one place.
    /// </summary>
    CharacterAppearance CopyLook()
    {
        var copy = new CharacterAppearance
        {
            Character = Character,
            Animal = Animal,
            Shaved = Shaved,
            Race = Race,
            Female = Female,
            Body = Body,
            BodyFile = BodyFile,
            Loadout = Loadout,
            Faction = Faction,
            BodyMesh = BodyMesh,
            BodyTexture = BodyTexture,
            BodyNormal = BodyNormal,
            BodyNormalStrong = BodyNormalStrong,
            BodyNormalSkinny = BodyNormalSkinny,
            BodyMask = BodyMask,
            ModBody = ModBody,
            PartMap = PartMap,
            Head = Head,
            Hair = Hair,
            HiddenHair = HiddenHair,
            HiddenHairPart = HiddenHairPart,
            HeadgearHair = HeadgearHair,
            Shape = Shape,
            Beard = Beard,
            BeardColour = BeardColour,
            SkinToneParameter = SkinToneParameter,
            Tints = Tints,
            Decals = Decals,
            Bulges = Bulges,
            BaseBulgeCount = BaseBulgeCount,
            HideableBulges = HideableBulges,
            HairColour = HairColour,
        };
        copy.Parts.AddRange(Parts);
        copy.BodyLayers.AddRange(BodyLayers);
        foreach (var (name, weight) in PoseWeights) copy.PoseWeights[name] = weight;
        return copy;
    }

    #endregion

    #region Random choices

    /// <summary>
    /// Clothing per ARMOUR slot: entries are (quantity, chance); a negative quantity is a "no item" option. Without a
    /// seed the likeliest entry of each slot wins (ties: the first listed).
    /// </summary>
    static IEnumerable<GameRecord> ChooseClothing(GameDatabase db, GameRecord character, Random? random)
    {
        var bySlot = new OrderedDictionary<int, List<(GameRecord? Item, int Chance)>>();
        foreach (var r in character.GetReferences("clothing"))
        {
            var item = db.Find(r.TargetStringId);
            if (item is null || r.Values.Value0 == 0 || r.Values.Value1 <= 0)
                continue; // quantity 0 or no chance: never chosen
            int slot = item.GetInt("slot", 5);
            if (!bySlot.TryGetValue(slot, out var list)) bySlot[slot] = list = [];
            list.Add((r.Values.Value0 < 0 ? null : item, Math.Max(r.Values.Value1, 0)));
        }
        foreach (var (_, list) in bySlot)
        {
            var chosen = random is null ? list.MaxBy(e => e.Chance).Item : Weighted(list, e => e.Chance, random).Item;
            if (chosen is not null) yield return chosen;
        }
    }

    /// <summary>
    /// The race's <c>hairs</c> ATTACHMENT of <paramref name="slot"/> with a mesh: the likeliest without a random, else a weighted roll.
    /// </summary>
    static GameRecord? PickHair(GameDatabase db, GameRecord race, AttachSlot slot, Random? random)
    {
        var options = race.GetReferences("hairs").Select(r => (Item: db.Find(r.TargetStringId), Weight: r.Values.Value0))
            .Where(o => o.Item is not null && (AttachSlot)o.Item.GetInt("attach slot", (int)AttachSlot.Hair) == slot
                    && o.Item.GetPath("mesh").Length > 0)
            .ToList();
        if (options.Count == 0) return null;
        return random is null ? options.MaxBy(o => o.Weight).Item : Weighted(options, o => o.Weight, random).Item;
    }

    /// <summary>
    /// A record of <paramref name="refs"/>: the first without a random, else a roll weighted by <paramref name="weight"/>.
    /// </summary>
    static GameRecord? Pick(GameDatabase db, IReadOnlyList<GameReference> refs, Random? random, Func<GameReference, int> weight)
    {
        var options = refs.Select(r => (Ref: r, Item: db.Find(r.TargetStringId))).Where(o => o.Item is not null).ToList();
        if (options.Count == 0) return null;
        return random is null ? options[0].Item : Weighted(options, o => weight(o.Ref), random).Item;
    }

    /// <summary>
    /// A roll among <paramref name="options"/> by <paramref name="weight"/> (negative weights count 0; all 0: a uniform roll).
    /// </summary>
    static T Weighted<T>(List<T> options, Func<T, int> weight, Random random)
    {
        int total = options.Sum(o => Math.Max(weight(o), 0));
        if (total <= 0) return options[random.Next(options.Count)];
        int roll = random.Next(total);
        foreach (var o in options)
        {
            roll -= Math.Max(weight(o), 0);
            if (roll < 0) return o;
        }
        return options[^1];
    }

    #endregion

    #region Colours

    /// <summary>
    /// An FCS colour int (0xRRGGBB, alpha ignored) as RGB 0–1.
    /// </summary>
    public static Vector3 Rgb(int colour) => new(((colour >> 16) & 0xFF) / 255f, ((colour >> 8) & 0xFF) / 255f, (colour & 0xFF) / 255f);

    /// <summary>
    /// HSB to RGB like Ogre's ColourValue::setHSB: hue wraps into 0–1, saturation and brightness are clamped to 0–1.
    /// </summary>
    public static Vector3 FromHsb(float hue, float saturation, float brightness)
    {
        hue -= MathF.Floor(hue);
        saturation = Math.Clamp(saturation, 0, 1);
        brightness = Math.Clamp(brightness, 0, 1);
        if (brightness == 0) return Vector3.Zero;
        if (saturation == 0) return new Vector3(brightness);
        float h = hue * 6;
        int sector = (int)MathF.Floor(h) % 6;
        float f = h - MathF.Floor(h);
        float p = brightness * (1 - saturation), q = brightness * (1 - saturation * f), t = brightness * (1 - saturation * (1 - f));
        return sector switch
        {
            0 => new Vector3(brightness, t, p),
            1 => new Vector3(q, brightness, p),
            2 => new Vector3(p, brightness, t),
            3 => new Vector3(p, q, brightness),
            4 => new Vector3(t, p, brightness),
            _ => new Vector3(brightness, p, q),
        };
    }

    /// <summary>
    /// Hair colour: body file sliders <c>Hair Colour</c>, <c>Hair Saturation</c>, <c>Hair Brightness</c> (each × 0.01) as
    /// hue, saturation, brightness (Ogre's ColourValue::setHSB), a slider the file lacks at the default appearance's 50 (a legacy body has no
    /// <c>Hair Colour</c>). Without a body file: the race's likeliest <c>hair colors</c> COLOR_DATA <c>color 1</c> (viewer choice; the game's
    /// randomiser was not traced).
    /// </summary>
    static Vector3 HairColourOf(GameDatabase db, GameRecord race, AppearanceFile? body, Random? random)
    {
        // The game lays a body file over a default appearance (FUN_140072c50) whose three hair sliders are 50.
        const float defaultSlider = 50;
        if (body is not null)
        {
            float hue = body.Get("Hair Colour", defaultSlider) * 0.01f;
            return FromHsb(hue, body.Get("Hair Saturation", defaultSlider) * 0.01f, body.Get("Hair Brightness", defaultSlider) * 0.01f);
        }

        var colours = race.GetReferences("hair colors").Select(r => (Item: db.Find(r.TargetStringId),
                Weight: r.Values.Value0)).Where(c => c.Item is not null).ToList();
        if (colours.Count == 0) return new Vector3(0.3f, 0.22f, 0.15f);
        var chosen = random is null ? colours.MaxBy(c => c.Weight).Item! : Weighted(colours, c => c.Weight, random).Item!;
        return Rgb(chosen.GetInt("color 1"));
    }

    #endregion
}