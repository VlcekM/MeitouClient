using System.Numerics;
using Meitou.Data.Characters;
using Meitou.Game.Rendering.Objects;

namespace Meitou.Game.Rendering.Characters;

/// <summary>
/// When a part shows: only while the weapon or crossbow is stowed or in hand (<paramref name="Weapon"/>, <see cref="CharacterPart.Shown"/>), by the
/// bolts loaded in its crossbow (<paramref name="Shots"/>, <see cref="CharacterPart.ShownShots"/>); a weapon or crossbow part
/// (<paramref name="IsWeapon"/>, <see cref="AttachSlot.Weapon"/>) not while photo mode hides them (<see cref="CharacterInstance.WeaponsHidden"/>).
/// </summary>
readonly record struct PartShowing(WeaponShown Weapon, int Shots, bool IsWeapon)
{
    /// <summary>
    /// Whether the part shows with a weapon drawn (<paramref name="weaponDrawn"/>), that weapon being the crossbow (<paramref name="ranged"/>) or the
    /// back melee weapon (<paramref name="back"/>, else the hip one), with <paramref name="shots"/> bolts loaded in the crossbow; never a weapon part
    /// with <paramref name="weaponsHidden"/>.
    /// </summary>
    public bool With(bool weaponDrawn, bool ranged, int shots = 1, bool back = false, bool weaponsHidden = false) => !(weaponsHidden && IsWeapon)
        && (Shots == 0 || (Shots < 0 ? shots <= 0 : shots >= Shots)) && Weapon switch
    {
        WeaponShown.Drawn => weaponDrawn && !ranged && !back,
        WeaponShown.Sheathed => !(weaponDrawn && !ranged && !back),
        WeaponShown.BackDrawn => weaponDrawn && !ranged && back,
        WeaponShown.BackSheathed => !(weaponDrawn && !ranged && back),
        WeaponShown.RangedDrawn => weaponDrawn && ranged,
        WeaponShown.RangedSheathed => !(weaponDrawn && ranged),
        _ => true,
    };
}

/// <summary>
/// What a part is to the views that draw it (<see cref="PartRow.Traits"/>).
/// </summary>
[Flags]
enum PartTraits : uint
{
    /// <summary>
    /// A bone-attached part that takes neither blood nor morph.
    /// </summary>
    None = 0,
    /// <summary>
    /// The face morph moves its vertices (<see cref="AssetPart.Morphed"/>).
    /// </summary>
    Morphed = 1,
    /// <summary>
    /// Drawn without back-face culling (<see cref="PartMaterial.DoubleSided"/>).
    /// </summary>
    TwoSided = 2,
    /// <summary>
    /// Drawn again in the blended pass: a see-through item, or a code mod's overlay.
    /// </summary>
    Blended = 4,
    /// <summary>
    /// Hair whose shadow is a silhouette, so it takes the LOD rule's own distances there (its levels start <c>CharacterContent.HairLodScale</c>
    /// times farther for the picture). Not on animals.
    /// </summary>
    ShadowHair = 8,
    /// <summary>
    /// Shows the body's blood: the body and a bloody part (a stump, docs/game/blood-decals.md "On the body").
    /// </summary>
    BodyBlood = 16,
    /// <summary>
    /// A worn item or a weapon that takes blood (<see cref="PartMaterial.GearBlood"/>).
    /// </summary>
    GearBlood = 32,
    /// <summary>
    /// A code mod's surface hook runs on it (<see cref="PartMaterial.SurfaceHook"/>).
    /// </summary>
    Hooked = 64,
    /// <summary>
    /// Decapitation: a part on a head bone leaves the body with the head, and the cut-off head keeps only those (skinned parts: their head
    /// vertices, by the shader).
    /// </summary>
    Severed = 128,
    /// <summary>
    /// The body mesh (<see cref="AssetPart.IsBody"/>): its draw row carries the hidden body regions (<see cref="PartRow.HiddenRegions"/>).
    /// </summary>
    Body = 256,
    /// <summary>
    /// The character's own hair or beard (a part in the hair or beard slot; other attachments share their shading), which a hidden head hides too
    /// (docs/characters.md "Hidden body regions").
    /// </summary>
    HeadHair = 512,
}

/// <summary>
/// What the placing and gathering of a crowd read of an <see cref="AssetPart"/> and its material, copied once the look is built
/// (<see cref="CharacterAsset.Seal"/>); none of it changes after. A look's rows lie side by side, where its parts and materials are objects of
/// several hundred bytes each: two or three cache misses a part, for every character and view.
/// </summary>
struct PartRow
{
    /// <summary>
    /// The part itself, for what few parts need.
    /// </summary>
    public AssetPart Part;
    /// <summary>
    /// The part's material, for its record's slot (<see cref="PartMaterial.Slot"/>).
    /// </summary>
    public PartMaterial Material;
    /// <summary>
    /// The mesh drawn and its levels' distances.
    /// </summary>
    public GpuObjectMesh Mesh;
    /// <summary>
    /// The distances of the shadow-only levels and of the file's own (<see cref="AssetPart.ShadowDistances"/>,
    /// <see cref="AssetPart.FileDistances"/>); null: it has none.
    /// </summary>
    public float[]? ShadowDistances, FileDistances;
    /// <summary>
    /// The mesh level the first of the shadow-only levels and the first of the file's reduced ones is.
    /// </summary>
    public int ShadowFirst, FileFirst;
    /// <summary>
    /// The bounds' centre in the part's own space.
    /// </summary>
    public Vector3 Centre;
    /// <summary>
    /// The bounds' radius and the file's unclamped one (<see cref="AssetPart.FileRadius"/>).
    /// </summary>
    public float Radius, FileRadius;
    /// <summary>
    /// The part's matrix among the character's attached ones; -1: skinned by the body's palette (<see cref="AssetPart.Shared"/>).
    /// </summary>
    public int Attach;
    /// <summary>
    /// The instance flags of what the look hides on the part.
    /// </summary>
    public uint Hidden;
    /// <summary>
    /// The body regions the look hides (<see cref="CharacterAppearance.HiddenRegions"/>), on the body's row only; 0 elsewhere.
    /// </summary>
    public uint HiddenRegions;
    /// <summary>
    /// What the part is.
    /// </summary>
    public PartTraits Traits;
    /// <summary>
    /// When the part shows.
    /// </summary>
    public PartShowing Showing;

    /// <summary>
    /// The row of <paramref name="part"/> on <paramref name="asset"/>.
    /// </summary>
    public PartRow(AssetPart part, CharacterAsset asset)
    {
        (Part, Material, Mesh) = (part, part.Material, part.Mesh);
        (ShadowDistances, ShadowFirst) = (part.ShadowDistances, part.ShadowFirst);
        (FileDistances, FileFirst, FileRadius) = (part.FileDistances, part.FileFirst, part.FileRadius);
        (Centre, Radius) = (part.BoundsCentre, part.BoundsRadius);
        Attach = part.Shared ? -1 : part.AttachIndex;
        Hidden = HiddenFlags(part, asset.Appearance);
        HiddenRegions = part.IsBody && asset.Appearance is { } look ? (uint)look.HiddenRegions : 0;
        Traits = TraitsOf(part, asset);
        Showing = part.Showing;
    }

    /// <summary>
    /// Skinned by the body's palette, so placed by the character's own matrix.
    /// </summary>
    public readonly bool Shared => Attach < 0;

    /// <summary>
    /// Whether the part has <paramref name="trait"/>.
    /// </summary>
    public readonly bool Is(PartTraits trait) => (Traits & trait) != 0;

    /// <summary>
    /// What <paramref name="part"/> on <paramref name="asset"/> is.
    /// </summary>
    static PartTraits TraitsOf(AssetPart part, CharacterAsset asset)
    {
        var material = part.Material;
        var traits = PartTraits.None;
        if (part.Morphed) traits |= PartTraits.Morphed;
        if (material.DoubleSided) traits |= PartTraits.TwoSided;
        if (material.SeeThrough || material.Overlay) traits |= PartTraits.Blended;
        if (material.Shading == CharacterShaders.ShadeHair && !asset.Animal) traits |= PartTraits.ShadowHair;
        if (part.IsBody || material.Bloody) traits |= PartTraits.BodyBlood;
        if (material.GearBlood) traits |= PartTraits.GearBlood;
        if (material.SurfaceHook != 0) traits |= PartTraits.Hooked;
        if (part.IsBody) traits |= PartTraits.Body;
        if (part.Slot is AttachSlot.Hair or AttachSlot.Beard && !part.IsBody) traits |= PartTraits.HeadHair;
        if (IsSevered(part, asset.Appearance)) traits |= PartTraits.Severed;
        return traits;
    }

    /// <summary>
    /// Whether <paramref name="part"/> left with the head, or stayed with the body it was cut from (<see cref="PartTraits.Severed"/>).
    /// </summary>
    static bool IsSevered(AssetPart part, CharacterAppearance? look) => look is not null && !part.Shared && !part.IsBody
        && (look.Headless && part.OnHead || look.HeadOnly && !part.OnHead);

    /// <summary>
    /// The instance flags of what the look hides on a part: the body's hidden limbs and parts, the part's hidden side, headless or head only. The
    /// body's hidden regions travel apart (<see cref="HiddenRegions"/>).
    /// </summary>
    static uint HiddenFlags(AssetPart part, CharacterAppearance? look)
    {
        uint flags = (uint)part.HideSide << 16;
        if (look is null) return flags;

        // Headless and head only reach the worn items skinned to the body too: their head-bone vertices carry bit 14 (CharacterContent.MarkWorn).
        if (part.IsBody || part.Shared)
        {
            if (look.Headless) flags |= CharacterShaders.Headless;
            if (look.HeadOnly) flags |= CharacterShaders.HeadOnly;
        }

        if (!part.IsBody) return flags;

        return flags | (uint)look.HiddenLimbs << 12 | (uint)(look.HiddenParts & 0x3FF) << 18;
    }
}
