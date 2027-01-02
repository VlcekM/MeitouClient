using System.Collections.Concurrent;
using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Security.Cryptography;
using System.Text;
using Meitou.Content;
using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Ogre;
using Meitou.Data.Textures;
using Meitou.Data.World;
using Meitou.Game.Rendering.Foliage;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Objects;

namespace Meitou.Game.Rendering.Characters;

/// <summary>
/// A mesh part of one character: which GPU mesh, how it is posed and with which material.
/// </summary>
internal sealed class AssetPart
{
    /// <summary>
    /// A readable name for messages and statistics: the part's kind and file, e.g. <c>body human_male.mesh</c> or the item's type, name and field.
    /// </summary>
    public required string Label;
    /// <summary>
    /// The GPU mesh drawn for the part, shared by every asset that uses the same file (<see cref="CharacterContent"/> keeps one per file).
    /// </summary>
    public required GpuObjectMesh Mesh;
    /// <summary>
    /// Skinned by the body's bone palette (clothing, hair, beards); else placed by <see cref="Bone"/> and <see cref="Offset"/>.
    /// </summary>
    public required bool Shared;
    /// <summary>
    /// The bone handle a non-shared part hangs from (-1 for shared parts); set by the attachment step from the attachment point's bone.
    /// </summary>
    public int Bone = -1;
    /// <summary>
    /// Placed on a head bone (not shared): hidden on a decapitated body, kept on its cut-off head (<see cref="CharacterContent.MarkWorn"/> for the
    /// skinned parts).
    /// </summary>
    public bool OnHead;
    /// <summary>
    /// The part's transform relative to <see cref="Bone"/>: the attachment point's rotation and position, times the part's own local transform.
    /// </summary>
    public Matrix4x4 Offset = Matrix4x4.Identity;
    /// <summary>
    /// Index among the character's bone-attached parts (the matrices <see cref="CharacterRenderer"/> keeps per frame); -1 for shared parts.
    /// </summary>
    public int AttachIndex = -1;
    /// <summary>
    /// The hanging gear point it swings with (<see cref="CharacterAsset.Sways"/>, <see cref="GearSway"/>); -1: it does not swing, or it is skinned
    /// gear, which swings through its bones' copies in the palette (<see cref="CharacterAsset.SwayPalette"/>).
    /// </summary>
    public int SwayGroup = -1;
    /// <summary>
    /// For a part that swings: its own local transform (<see cref="CharacterPart.Local"/>) and its attachment point's offset from the bone, whose
    /// product is <see cref="Offset"/>; the swing turns between them.
    /// </summary>
    public Matrix4x4 SwayLocal = Matrix4x4.Identity, SwayPoint = Matrix4x4.Identity;
    /// <summary>
    /// When the part shows.
    /// </summary>
    public PartShowing Showing;
    /// <summary>
    /// The part's attach slot, if it has one (a code mod's glow on a slot, <see cref="CharacterGlow"/>).
    /// </summary>
    public AttachSlot? Slot;
    /// <summary>
    /// The first loaded bolt of the crossbow in the hands: its origin is the muzzle (<see cref="CharacterRenderer.Muzzle"/>).
    /// </summary>
    public bool Muzzle;
    /// <summary>
    /// Placed at the <c>hands</c> attachment point, where the drawn weapon is held (<see cref="CharacterRenderer.HeldBladeFrame"/>'s first blade).
    /// </summary>
    public bool InHands;
    /// <summary>
    /// The part's look as the shader takes it, made once for the appearance part.
    /// </summary>
    public required PartMaterial Material;
    /// <summary>
    /// The mesh file's bounds (the LOD value's centre and radius), in the part's own space.
    /// </summary>
    public required Vector3 BoundsCentre;
    /// <summary>
    /// The radius of the mesh file's bounds (see <see cref="BoundsCentre"/>), in the part's own space.
    /// </summary>
    public required float BoundsRadius;
    /// <summary>
    /// Boxes round the mesh for picking (<see cref="PickBox"/>): one per bone of a skinned part, one for an unskinned one.
    /// </summary>
    public PickBox[] PickBoxes = [];

    /// <summary>
    /// The frame (<c>CharacterRenderer.Update</c>) it was last listed in, so the material update takes each part once; -1 before the first.
    /// </summary>
    public long MaterialFrame = -1;
    /// <summary>
    /// The body mesh, whose vertices take the asset's morph.
    /// </summary>
    public bool Morphed;
    /// <summary>
    /// Per-submesh GPU bulge delta bases (<see cref="CharacterShaders.BulgeDeltaBit"/> set for touched submeshes, or the face morph base when
    /// untouched); null when this part has no active bulges.
    /// </summary>
    public uint[]? BulgeBases;
    /// <summary>
    /// The body mesh, whose limb vertices the appearance's hidden limbs hide (<see cref="CharacterAppearance.HiddenLimbs"/>).
    /// </summary>
    public bool IsBody;
    /// <summary>
    /// Boots' collapsed half (<see cref="CharacterPart.HideSide"/>).
    /// </summary>
    public int HideSide;
    /// <summary>
    /// The mesh's shadow-only levels (null: the shadow passes pick among the picture's levels): their distances, level 0 first (the original), and
    /// the mesh level the first of them is.
    /// </summary>
    public float[]? ShadowDistances;
    /// <summary>
    /// The mesh level the first shadow-only level is (see <see cref="ShadowDistances"/>).
    /// </summary>
    public int ShadowFirst;
    /// <summary>
    /// The mesh file's own levels (the original's, docs/characters.md "LOD of character meshes"), for the Faithful character LOD: their distances,
    /// level 0 first, the mesh level the first reduced one is, and the file's stored bounding radius (the original's LOD value uses it unclamped).
    /// Null distances: the file has no levels.
    /// </summary>
    public float[]? FileDistances;
    /// <summary>
    /// The mesh level the file's first reduced level is (see <see cref="FileDistances"/>).
    /// </summary>
    public int FileFirst;
    /// <summary>
    /// The mesh file's stored bounding radius, unclamped, which the Faithful character LOD's value uses (see <see cref="FileDistances"/>).
    /// </summary>
    public float FileRadius;
    /// <summary>
    /// Cache of <see cref="UvScale"/>: 0 until first read.
    /// </summary>
    float _uvScale;
    /// <summary>
    /// World length of a texture-coordinate unit on the part (the largest of the mesh's parts; infinity: unknown, every mip kept).
    /// </summary>
    public float UvScale
    {
        get
        {
            if (_uvScale == 0)
            {
                _uvScale = float.PositiveInfinity;
                foreach (var p in Mesh.Parts) if (float.IsFinite(p.UvScale)) _uvScale = float.IsFinite(_uvScale) ? Math.Max(_uvScale,
                        p.UvScale) : p.UvScale;
            }
            return _uvScale;
        }
    }
}

/// <summary>
/// One part's look as the shader takes it (<see cref="CharacterMaterialRecord"/>): the shading mode, the textures (resolved to bindless
/// indices each frame, as they come and go with the cache) and the colours. Made once per appearance part.
/// </summary>
internal sealed class PartMaterial
{
    /// <summary>
    /// The shading mode (<see cref="CharacterShaders.ShadeBody"/>, <see cref="CharacterShaders.ShadeItem"/> or
    /// <see cref="CharacterShaders.ShadeHair"/>).
    /// </summary>
    public uint Shading;
    /// <summary>
    /// Where the look came from (race, material record, dye or resolver candidate), for messages and statistics.
    /// </summary>
    public string Description = "";
    /// <summary>
    /// The textures by shader slot (<see cref="CharacterShaders.Slots"/> of them; null: none), resolved to bindless indices each frame.
    /// </summary>
    public readonly WorldTexture?[] Tex = new WorldTexture?[CharacterShaders.Slots];
    /// <summary>
    /// The normal map is swizzled (set for a body): the record gets <see cref="CharacterShaders.NormalSwizzled"/> whatever the texture says.
    /// </summary>
    public bool Swizzled;
    /// <summary>
    /// <c>ClipOnNormalAlpha</c>: worn clothing with a normal map clips on its alpha (<see cref="CharacterShaders.ClipNormalAlpha"/>); <c>Dyed</c>:
    /// the colour map is applied with <see cref="Colour1"/> and <see cref="Colour2"/>; <c>DyeExempt</c>: the item has <c>dont colorise</c> set, so
    /// it dyes only for player faction characters when <see cref="ItemColours.ColouriseAll"/> is on; <c>IsPlayer</c>: the wearer belongs to a player
    /// faction; <c>DoubleSided</c>: drawn without back-face culling.
    /// </summary>
    public bool ClipOnNormalAlpha, Dyed, DyeExempt, IsPlayer, DoubleSided;
    /// <summary>
    /// A see-through item (Meitou; <see cref="OpacityDither"/>): its opacity map is in <see cref="CharacterShaders.SlotOpacity"/>.
    /// </summary>
    public bool SeeThrough;
    /// <summary>
    /// An EMISSIVE item material (<c>MATERIAL_SPEC</c> <c>material type</c> 4): the normal map's alpha masks the glow (<c>1 - alpha</c>) instead
    /// of clipping worn clothing.
    /// </summary>
    public bool Emissive;
    /// <summary>
    /// A code mod's character surface hook that runs on the part (<see cref="CharacterSurfaceHooks"/>): its number + 1, 0 for none.
    /// </summary>
    public int SurfaceHook;
    /// <summary>
    /// A code mod's overlay (<see cref="CharacterSurfaceHooks"/>): drawn by the main view's blended see-through pass alone, left out of every other pass.
    /// </summary>
    public bool Overlay;
    /// <summary>
    /// Worn on the body's skeleton (the original's Skinned template): matte (its glossMult is 0).
    /// </summary>
    public bool Worn;
    /// <summary>
    /// A person's hair or beard: the strand highlights of the <c>chars2</c> switch.
    /// </summary>
    public bool Strands;
    /// <summary>
    /// An animal's body: the original draws it with its creature shader.
    /// </summary>
    public bool Animal;

    /// <summary>
    /// A procedurally fitted hair mesh (<see cref="HairFit"/>): vertex colour W carries per-vertex interior shadowing AO beneath hats and hoods.
    /// </summary>
    public bool HairAo;

    /// <summary>
    /// The cloth sheen of the <c>chars2</c> switch (<see cref="ClothSheen"/>): x a worn item's; a body's vest layers in x, y, z. w a worn plate's
    /// own metalness (<see cref="ArmourMetal"/>), -1 for none; a robot body's metal share (<see cref="LookMetalShine"/>). Sent in the record's
    /// <c>DiffuseChannel</c>, which only hair reads.
    /// </summary>
    public Vector4 Sheen;

    /// <summary>
    /// A person's body (not an animal's): its bare skin may scatter light under the <c>skin</c> switch (<see cref="CharacterShaders.Skin"/>), by its
    /// race's choice (<see cref="CharacterRenderer.SkinRaces"/>, else <see cref="SkinDefault"/>).
    /// </summary>
    public bool Skin, SkinDefault;
    /// <summary>
    /// The RACE record's string id of a body (<see cref="Skin"/>).
    /// </summary>
    public string? Race;
    /// <summary>
    /// How many of the body's vest layers (up to 3) have textures assigned.
    /// </summary>
    public int VestCount;
    /// <summary>
    /// Per vest layer: it has a colour map and a colour, so the shader dyes it once the map is resident.
    /// </summary>
    public bool[] VestColoured = new bool[3];
    /// <summary>
    /// Per vest layer: the item's record has <c>dont colorise</c> set, so it dyes only for player faction characters when
    /// <see cref="ItemColours.ColouriseAll"/> is on.
    /// </summary>
    public bool[] VestExempt = new bool[3];
    /// <summary>
    /// Each vest layer keeps its own channels and emissive intensity, independent of the wearer's race.
    /// </summary>
    public Frame.PbrMaterialSpec[] VestPbr = new Frame.PbrMaterialSpec[3];
    /// <summary>
    /// The body's colours: the shirt colour for vest colour masks (white without one), the shirt colour when <see cref="ItemColours.ColouriseAll"/>
    /// applies to this character, the skin tone and the hair colour.
    /// </summary>
    public Vector3 ShirtColour, AllShirtColour, SkinTone, HairColour;
    /// <summary>
    /// Whether a dyed vest set <see cref="ShirtColour"/>.
    /// </summary>
    public bool HasShirtColour;
    /// <summary>
    /// Texture channel selectors, each a unit vector picking r, g, b or a: the hair's and beard's alpha and the hair's multiplier on a body's head
    /// overlays; a hair card's diffuse and alpha channels (default red). <c>Colour1</c> and <c>Colour2</c>: the dye's two colours with their paint
    /// factors, or the blood or wound values (<see cref="Bloody"/>, <see cref="Wound"/>).
    /// </summary>
    public Vector4 HairAlpha, HairMult, BeardAlpha, DiffuseChannel = new(1, 0, 0, 0), AlphaChannel = new(1, 0, 0, 0), Colour1, Colour2;
    /// <summary>
    /// A hair card's cut-out threshold, 0 to 1 (the attachment's <c>alpha rejection</c> / 255); 0 for the others.
    /// </summary>
    public float AlphaThreshold;
    /// <summary>
    /// Resolved PBR specification for this part's primary UV region.
    /// </summary>
    public PbrMaterialSpec Pbr = PbrMaterialSpec.Default;
    /// <summary>
    /// Head UVs can use a different PBR specification from the body, including a vanilla head on a PBR race texture.
    /// </summary>
    public PbrMaterialSpec? HeadPbr;
    /// <summary>
    /// PBR channel descriptor (<see cref="Frame.PbrChannels"/>) for this part.
    /// </summary>
    public Frame.PbrChannels PbrChannels => Pbr.Channels;
    /// <summary>
    /// Emissive intensity multiplier when PBR emissive is active (default <see cref="Frame.PbrMaterialMode.DefaultRgbEmissiveMult"/>).
    /// </summary>
    public float EmissiveMult => Pbr.EmissiveMult;
    /// <summary>
    /// Hair's attachment <c>specular</c>, or an item's gloss multiplier (an icon's material <c>specular mult</c>); 1 for the others.
    /// </summary>
    public float GlossMult = 1;
    /// <summary>
    /// Hair attachment mipmap bias, added to the sampler's upscaler bias in each hair cut-out pass.
    /// </summary>
    public float MipmapBias;
    /// <summary>
    /// An icon whose mesh has vertex colours: they multiply the albedo (the game's <c>RTTIcons_Coloured</c>).
    /// </summary>
    public bool VertexColoured;
    /// <summary>
    /// Takes blood (<see cref="CharacterShaders.Bloody"/>):
    /// <see cref="Colour1"/> holds the blood colour, <see cref="Colour2"/> x and y the race's <c>blood horizontal</c> and <c>blood vertical</c>.
    /// </summary>
    public bool Bloody;
    /// <summary>
    /// Takes the gear blood (<see cref="CharacterShaders.GearBloody"/>, docs/game/blood-decals.md "On weapons and gear"): a worn item shows the
    /// wearer's body blood, in <see cref="GearColour"/> and <see cref="GearScale"/>; a weapon's blade is described by <see cref="BladeAxis"/>,
    /// <see cref="BladeLow"/>, <see cref="BladeScale"/> and <see cref="SplatScale"/>. Sent in the record's hair fields, which an item does not use.
    /// </summary>
    public bool GearBlood;
    /// <summary>
    /// The gear blood's colour: the race's blood colour.
    /// </summary>
    public Vector3 GearColour;
    /// <summary>
    /// A weapon blade's axis, towards the tip.
    /// </summary>
    public Vector3 BladeAxis;
    /// <summary>
    /// The gear blood's scale: the race's <c>blood horizontal</c> and <c>blood vertical</c>.
    /// </summary>
    public Vector2 GearScale;
    /// <summary>
    /// The value along <see cref="BladeAxis"/> at the blade's hilt end.
    /// </summary>
    public float BladeLow;
    /// <summary>
    /// One over the blade's length.
    /// </summary>
    public float BladeScale;
    /// <summary>
    /// The blood splatter's scale along the blade (five over its length).
    /// </summary>
    public float SplatScale;
    /// <summary>
    /// A headless body's neck cap (<see cref="CharacterShaders.Wound"/>): <see cref="Colour1"/> the race's blood colour, the diffuse slot the
    /// splatter map; <see cref="Mechanical"/> a robot race's.
    /// </summary>
    public bool Wound, Mechanical;
    /// <summary>
    /// A weapon's scabbard (<see cref="IsScabbard"/>).
    /// </summary>
    public bool Scabbard;
    /// <summary>
    /// <see cref="CharacterShaders.SlotColourMap"/> holds the material's metalness map.
    /// </summary>
    public bool MetalMap;
    /// <summary>
    /// A worn item of chain or plate, or an armour with a metalness of its own (<see cref="CharacterShaders.ArmourMetal"/>).
    /// </summary>
    public bool ArmourMetal;
    /// <summary>
    /// A prosthetic with its own material (<see cref="CharacterShaders.LimbMetal"/>).
    /// </summary>
    public bool LimbMetal;
    /// <summary>
    /// The body's normal blend weight towards <see cref="CharacterShaders.SlotBlendNormal"/> (the original's <c>muscleBlend</c>).
    /// </summary>
    public float MuscleBlend;
    /// <summary>
    /// The record last written for it and the renderer's material epoch it holds for (<see cref="CharacterRenderer"/>); 0 after a field above
    /// changed: written again.
    /// </summary>
    public CharacterMaterialRecord Record;
    /// <summary>
    /// The material epoch <see cref="Record"/> was written in; 0 forces a rewrite.
    /// </summary>
    public int RecordEpoch;
    /// <summary>
    /// The character texture cache's version when the record's texture bindings were last checked.
    /// </summary>
    int _textureVersion;
    /// <summary>
    /// The texture buckets this material reads, rebuilt on a stale record in <see cref="TextureMask"/>.
    /// </summary>
    Vector256<ulong> _textureMask;
    /// <summary>
    /// Its slot in <see cref="CharacterMaterialTable"/> (-1: none) and the update it was last drawn in.
    /// </summary>
    public int Slot = -1;
    /// <summary>
    /// A body's code mod tints (<see cref="CharacterAppearance.Tints"/>), drawn from a companion record (<see cref="CharacterLookTints"/>).
    /// </summary>
    public IReadOnlyList<LookTint> Tints = [];
    /// <summary>
    /// The companion record's slot in <see cref="CharacterMaterialTable"/> (-1: none), placed with <see cref="Slot"/>.
    /// </summary>
    public int TintSlot = -1;
    /// <summary>
    /// A body's code mod images over the skin (<see cref="CharacterAppearance.Decals"/>), drawn from the tint companion record
    /// (<see cref="CharacterLookTints"/>).
    /// </summary>
    public IReadOnlyList<LookDecal> Decals = [];
    /// <summary>
    /// The images' textures, one per entry of <see cref="Decals"/> (null past them).
    /// </summary>
    public readonly WorldTexture?[] DecalTex = new WorldTexture?[ModLooks.MaxDecals];
    /// <summary>
    /// The images' bindless indices and the bit of each resident one, as the record was last written (<see cref="CharacterRenderer"/>); the
    /// companion record carries them.
    /// </summary>
    public CharacterLookDecals Bound;
    /// <summary>
    /// The renderer's update stamp in which the material was last drawn; <see cref="CharacterMaterialTable"/> retires slots unused since a given
    /// stamp.
    /// </summary>
    public long SlotUsed;

    /// <summary>
    /// One bit per texture number modulo 256. Collisions only revisit extra parts.
    /// </summary>
    public static Vector256<ulong> TextureBit(WorldTexture texture)
    {
        int bit = (int)(texture.Number & 255);
        return Vector256<ulong>.Zero.WithElement(bit >> 6, 1ul << (bit & 63));
    }

    /// <summary>
    /// A binding may have changed, or reading its key must retry a load the memory guard may have refused.
    /// </summary>
    public static bool NeedsBinding(WorldTexture t, int previous) =>
        t.ImageVersion > previous || t.State == WorldTexture.Residency.Unloaded;

    /// <summary>
    /// All its textures, resident or not. A pending alpha clip also reads the normal's missing-file state, which may change without a new image.
    /// </summary>
    public Vector256<ulong> TextureMask()
    {
        if (RecordEpoch == 0)
        {
            _textureMask = default;
            foreach (var t in Tex)
                if (t is not null) _textureMask |= TextureBit(t);
            foreach (var t in DecalTex)
                if (t is not null) _textureMask |= TextureBit(t);
        }

        return PendingClipNormal ? Vector256<ulong>.AllBitsSet : _textureMask;
    }

    /// <summary>
    /// The alpha test distinguishes a missing normal map from a loading one even though both have no image.
    /// </summary>
    bool PendingClipNormal => ClipOnNormalAlpha && Tex[CharacterShaders.SlotNormal] is { Native: null };

    /// <summary>
    /// Whether the epoch or a material binding changed since the previous check, even for a part hidden through several image changes.
    /// </summary>
    public bool NeedsRecord(int epoch, int version)
    {
        int previous = _textureVersion;
        _textureVersion = version;
        if (RecordEpoch != epoch) return true;
        if (previous == version) return false;
        if (previous > version || PendingClipNormal) return true;

        foreach (var t in Tex)
            if (t is not null && NeedsBinding(t, previous)) return true;
        foreach (var t in DecalTex)
            if (t is not null && NeedsBinding(t, previous)) return true;

        return false;
    }
}

/// <summary>
/// Everything the renderer keeps for one appearance: the skeleton and its shape, the parts, the posture layers that always apply.
/// </summary>
internal sealed class CharacterAsset
{
    /// <summary>
    /// The appearance the asset was built for (null for an icon, <see cref="IsIcon"/>).
    /// </summary>
    public required CharacterAppearance Appearance;
    /// <summary>
    /// The body's skeleton with its animation files (null for an icon).
    /// </summary>
    public required SkeletonRig Rig;
    /// <summary>
    /// The body shape from the race and sliders (null: none); a blend between looks overwrites it while <see cref="Blending"/>.
    /// </summary>
    public BodyShapeData? Shape;
    /// <summary>
    /// The stat-driven body last applied to the shape and the body's normal maps (<see cref="CharacterRenderer"/>), null before the first.
    /// </summary>
    public BodyBuild? AppliedBuild;
    /// <summary>
    /// The body normal maps and weight of <see cref="AppliedBuild"/> while a map is still loading; the parts keep the last ones until both are
    /// resident.
    /// </summary>
    public (WorldTexture? Normal, WorldTexture? Blend, float Weight)? PendingNormals;
    /// <summary>
    /// The mesh parts: the body first, then the neck cap and the worn and attached items in the appearance's order.
    /// </summary>
    public readonly List<AssetPart> Parts = [];
    /// <summary>
    /// What placing and gathering read of each of the <see cref="Parts"/>, in their order (<see cref="Seal"/>).
    /// </summary>
    public PartRow[] Rows = [];
    /// <summary>
    /// The carried lights (<see cref="CharacterAppearance.Lights"/>): a bone, the offset from it and an attach slot, posed like a bone-attached part.
    /// </summary>
    public readonly List<(int Bone, Matrix4x4 Offset, int AttachIndex, Data.World.WorldLight Light)> Lamps = [];
    /// <summary>
    /// The posture libraries (<c>postures</c>, <c>neck set</c>, <c>shoulder set</c>) held at the body file's sliders, weight 1.
    /// </summary>
    public readonly List<(LayerDef Def, float Time)> Fixed = [];
    /// <summary>
    /// The <c>mouth</c> attachment point (an animal's held limb, <see cref="CharacterInstance.Mouth"/>): its bone, offset and attach slot; null when
    /// the race has none.
    /// </summary>
    public (int Bone, Matrix4x4 Offset, int AttachIndex)? Mouth;
    /// <summary>
    /// The points that hang gear (a weapon, its sheath or a crossbow at the hip or on the back, a backpack; <see cref="GearSway"/>): the bone and
    /// the point's offset from it, the lever from the point to its largest part's centre (in the point's frame) and that part's radius. The
    /// bone-attached parts name theirs by <see cref="AssetPart.SwayGroup"/>.
    /// </summary>
    public readonly List<SwayPoint> Sways = [];
    /// <summary>
    /// The asset wears skinned gear that swings (a backpack, <see cref="GearSway.BakeMesh"/>): its palette holds every bone twice, the rig's and
    /// then its copy turned by the gear's swing, which the gear's hanging vertices are skinned to.
    /// </summary>
    public bool SwayPalette;
    /// <summary>
    /// The wearer's limbs that hanging gear is kept out of (<see cref="GearSway.PushAngle"/>): the pelvis, the thighs and the calves.
    /// </summary>
    public SwayCollider[] SwayColliders = [];
    /// <summary>
    /// How many matrices its bone palette holds (<see cref="SwayPalette"/>).
    /// </summary>
    public int PaletteCount => Rig.BoneCount * (SwayPalette ? 2 : 1);
    /// <summary>
    /// Drawn with the hair the hat leaves in the original while <see cref="HairFit"/> fits the look's own on a worker
    /// (<see cref="CharacterContent.HairFitDone"/>); the renderer then builds the look again with it.
    /// </summary>
    public bool HairPending;
    /// <summary>
    /// The worker's job fitting the hair of a <see cref="HairPending"/> look (null: not started); its result is false when it failed.
    /// </summary>
    public Task<bool>? HairTask;
    /// <summary>
    /// How many attach slots (bone-attached parts, carried lights, the mouth) the asset uses: the length of each instance's attach matrices.
    /// </summary>
    public int AttachCount;
    /// <summary>
    /// Where the face's morph offsets start in <see cref="MorphArena"/> (0: none).
    /// </summary>
    public uint MorphBase;
    /// <summary>
    /// The default idle: the body file's <c>idle stance</c>.
    /// </summary>
    public string Idle = "idle_stand_relax";
    /// <summary>
    /// A sphere round the standing character in its own space (centre height, radius) for culling.
    /// </summary>
    public float Height = 20, Radius = 16;
    /// <summary>
    /// An animal (<see cref="CharacterAppearance.Animal"/>): its layers are its own skeleton's clips (<see cref="SkeletonRig.Layer"/>), its sphere
    /// from the body mesh's bounds.
    /// </summary>
    public bool Animal;
    /// <summary>
    /// How far the character is drawn below its position (negative: above it), <see cref="CharacterPoseSetup.GroundOffset"/>.
    /// </summary>
    public float GroundOffset;
    /// <summary>
    /// The worn boots' or leg replacements' lift (<see cref="CharacterShape.FeetLiftOf"/>): all a sleeper in a bed is raised by, as the original
    /// lays the skeleton's root at the bed's node whatever the body shape (docs/game/locks.md "Heights").
    /// </summary>
    public float FeetLift;
    /// <summary>
    /// The skeleton's <c>Bip01 Head</c> (-1: none), which the portrait camera looks at.
    /// </summary>
    public int HeadBone = -1;
    /// <summary>
    /// An item's inventory icon (<see cref="CharacterContent.BuildIcon"/>): one unskinned part, no body (<see cref="Appearance"/> and
    /// <see cref="Rig"/> are null) and nothing to pose.
    /// </summary>
    public bool IsIcon;
    /// <summary>
    /// The body mesh's poses and the weights this appearance sets them to, for <see cref="CharacterRenderer"/>'s blend between two looks (null: the
    /// body has no poses).
    /// </summary>
    public MorphSource? Morph;
    /// <summary>
    /// Largest Euclidean vertex offset in this asset's active morph deltas (0 when unmorphed), used to pad <see cref="CharacterBulgeArena"/>'s
    /// bind-space bulge intersection test without guessing a fixed margin.
    /// </summary>
    public float MorphMaxDelta;
    /// <summary>
    /// What a blend between looks changes, as it was built (null until the asset is first blended); <see cref="Blending"/> while the fields hold a
    /// mix.
    /// </summary>
    public AssetRest? Rest;
    /// <summary>
    /// Whether the blendable fields hold a mix of two looks (<see cref="Rest"/> holds the asset's own values).
    /// </summary>
    public bool Blending;
    /// <summary>
    /// Bind-space bulges placed on <see cref="Rig"/> as this asset was built (null when none).
    /// </summary>
    public BulgeSequence? PlacedBulges;
    /// <summary>
    /// Bind-space bulges drawn this frame: <see cref="PlacedBulges"/> at rest, or the interpolated blend while <see cref="Blending"/>.
    /// </summary>
    public BulgeSequence? ActiveBulges;
    /// <summary>
    /// Steady-state cache binding for <see cref="CharacterBulgeArena"/> so unchanged bulged characters touch their resident entries in O(parts)
    /// without re-testing bulge bounds or hashing <see cref="BulgeSequence"/> every frame.
    /// </summary>
    internal BulgeBinding? BulgeBound;
    /// <summary>
    /// Changes to this look's materials since it was built. Each character sharing the look checks its own last seen version.
    /// </summary>
    public int MaterialVersion { get; private set; }

    /// <summary>
    /// A field of a part's material changed. Rewrite the record when next shown and refresh the texture masks of all users of this look. Render thread.
    /// </summary>
    public void MarkStale(PartMaterial material)
    {
        material.RecordEpoch = 0;
        MaterialVersion++;
    }

    /// <summary>
    /// Copies the finished <see cref="Parts"/> into the <see cref="Rows"/>: once all of them are added and their bounds are final.
    /// </summary>
    public void Seal() => Rows = [.. Parts.Select(part => new PartRow(part, this))];
}

/// <summary>
/// An appearance's face and body morph: the body mesh's poses, the weights set on them and whether the horns are cut.
/// </summary>
internal sealed record MorphSource(MeshMorphs Poses, IReadOnlyDictionary<string, float> Weights, bool CutHorns);

/// <summary>
/// An asset's blendable values as built: the body shape, the lift of the feet, the posture times, the colours of every part and the morph base.
/// </summary>
internal sealed class AssetRest
{
    /// <summary>
    /// The body shape as built.
    /// </summary>
    public BodyShapeData? Shape;
    /// <summary>
    /// The feet's lift as built (<see cref="CharacterAsset.GroundOffset"/>).
    /// </summary>
    public float GroundOffset;
    /// <summary>
    /// The posture layers and times as built.
    /// </summary>
    public (LayerDef Def, float Time)[] Fixed = [];
    /// <summary>
    /// Each part's skin tone and hair colour as built, by part index.
    /// </summary>
    public (Vector3 Skin, Vector3 Hair)[] Colours = [];
    /// <summary>
    /// The morph offsets' start in the arena as built (<see cref="CharacterAsset.MorphBase"/>).
    /// </summary>
    public uint MorphBase;
    /// <summary>
    /// Largest Euclidean vertex offset in the morph deltas as built (<see cref="CharacterAsset.MorphMaxDelta"/>).
    /// </summary>
    public float MorphMaxDelta;
}

/// <summary>
/// Turns appearances into GPU content (the port of the removed viewer's <c>CharacterScene.Load</c>, docs/character-viewer.md): meshes by file
/// (shared between appearances; hair, armour and weapons share naturally), skeleton rigs by file, textures through one cache.
/// Render thread only; uploads need an open frame (<see cref="IGpuContext.EnsureFrame"/>).
/// </summary>
internal sealed class CharacterContent : IDisposable
{
    #region Content and lifetime

    /// <summary>
    /// Cached body part labels keyed by mesh path so <see cref="AddBody"/> avoids per-character filename concatenation.
    /// </summary>
    static readonly ConcurrentDictionary<string, string> BodyLabelCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Cached race body descriptions keyed by race string id so <see cref="BodyMaterial"/> avoids per-character formatting.
    /// </summary>
    static readonly ConcurrentDictionary<string, string> BodyDescCache = new(StringComparer.Ordinal);

    /// <summary>
    /// Orders morph weight entries ordinally by pose name without allocating closures.
    /// </summary>
    static readonly Comparer<KeyValuePair<string, float>> MorphWeightComparer = Comparer<KeyValuePair<string, float>>.Create(
        static (a, b) => string.CompareOrdinal(a.Key, b.Key));

    /// <summary>
    /// Thread-local sorting list and key builder reused by <see cref="AddMorph"/>.
    /// </summary>
    [ThreadStatic]
    static (List<KeyValuePair<string, float>> Weights, StringBuilder Key)? s_morphScratch;

    /// <summary>
    /// The device the meshes are uploaded to.
    /// </summary>
    readonly IGpuContext _gpu;
    /// <summary>
    /// Finds mesh, texture and part-map files through the resource and mod folders.
    /// </summary>
    readonly AssetLocator _assets;
    /// <summary>
    /// The game data the race, item and material records come from.
    /// </summary>
    readonly GameDatabase _db;
    /// <summary>
    /// Resolves a mesh's script material to textures for items without a material record.
    /// </summary>
    readonly MaterialResolver _resolver;
    /// <summary>
    /// The arm bones (clavicle to hand, both sides) of the skeleton each body mesh file links, as a bit per handle below 64, by file.
    /// </summary>
    readonly ConcurrentDictionary<string, ulong> _armBones = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>
    /// The cache every character texture is loaded through (streamed, shared with the other renderers per <see cref="TextureShare"/>).
    /// </summary>
    public WorldTextureCache Textures { get; }
    /// <summary>
    /// Problems met while loading (missing meshes and skeletons, unreadable files), read by the renderer's <c>Messages</c>.
    /// </summary>
    public List<string> Messages { get; } = [];
    /// <summary>
    /// The races already named in <see cref="Messages"/> for having no body texture, by string id.
    /// </summary>
    readonly HashSet<string> _untexturedRaces = new(StringComparer.Ordinal);
    /// <summary>
    /// The items already named in <see cref="Messages"/> for a mesh file that is not found, by string id and mesh field.
    /// </summary>
    readonly HashSet<(string Record, string Field)> _missingParts = [];
    /// <summary>
    /// The game data the content was made from.
    /// </summary>
    public GameDatabase Database => _db;
    /// <summary>
    /// The face and body morph offsets of the built assets (<see cref="CharacterAsset.MorphBase"/>).
    /// </summary>
    public MorphArena Morphs { get; }
    /// <summary>
    /// GPU-baked per-vertex bulge deltas for shaped looks (lazy-allocated; zero memory when unused).
    /// </summary>
    public CharacterBulgeArena Bulges { get; }
    /// <summary>
    /// Whether any <see cref="CharacterAsset"/> built in this session carried placed look bulges (latched true on the first bulged build and cleared
    /// on <see cref="Dispose"/>, letting <see cref="CharacterRenderer"/> skip bulge baking in one boolean check when no shaped look has been built).
    /// </summary>
    public bool AnyBulgedAssetBuilt { get; private set; }
    /// <summary>
    /// The parts' material records (binding 7), kept between frames.
    /// </summary>
    public CharacterMaterialTable Materials { get; }
    /// <summary>
    /// Skeleton rigs and pose setups, shared with the simulation's ragdolls (<see cref="CharacterRenderer.Rigs"/>).
    /// </summary>
    public CharacterRigs Rigs { get; }

    /// <summary>
    /// Makes the texture cache, the morph arena and the material table; <paramref name="rigs"/> is the host's shared set (null: made here).
    /// </summary>
    public CharacterContent(IGpuContext gpu, GameInstall install, GameDatabase db, AssetLocator assets, CharacterRigs? rigs = null,
        TextureFeedback? feedback = null)
    {
        this._gpu = gpu;
        this._assets = assets;
        this._db = db;
        _resolver = new MaterialResolver(db, assets.Materials, assets);
        Textures = new WorldTextureCache(gpu, assets, "character textures")
        {
            Share = TextureShare.For(gpu),
            Category = TextureCategory.Character,
            Feedback = feedback,
        };
        Morphs = new MorphArena(gpu);
        Bulges = new CharacterBulgeArena(gpu);
        Materials = new CharacterMaterialTable(gpu);
        Rigs = rigs ?? CreateRigs(db, assets);
    }

    /// <summary>
    /// Frees every mesh's buffers, the textures, the morph arena and the material table. The meshes' parts must not be drawn afterwards.
    /// </summary>
    public void Dispose()
    {
        foreach (var mesh in _meshes.Values)
            if (mesh is not null) ReleaseMesh(mesh);

        foreach (var mesh in _fittedMeshes.Values)
            if (mesh is not null) ReleaseMesh(mesh);

        foreach (var mesh in _fittedHairMeshes.Values)
            if (mesh is not null) ReleaseMesh(mesh);

        _meshes.Clear();
        _fittedMeshes.Clear();
        _fittedHairMeshes.Clear();
        _loadedByGpu.Clear();
        _prepared.Clear();
        _fittedPrepared.Clear();
        _fittedHairPrepared.Clear();
        _headFrames.Clear();
        _fetching.Clear();
        _closeUp.Clear();
        HairFit.ClearCaches();
        MeshBytes = 0;
        AnyBulgedAssetBuilt = false;
        Textures.Dispose();
        Morphs.Dispose();
        Bulges.Dispose();
        Materials.Dispose();
    }

    /// <summary>
    /// Rigs that find files as the characters' content does; the host makes one to share between the simulation and the renderer.
    /// </summary>
    public static CharacterRigs CreateRigs(GameDatabase db, AssetLocator assets) => CharacterRigs.For(db, assets);

    /// <summary>
    /// Meshes are loaded by bare name (Kenshi reduces the path first), so resources.cfg's last location wins.
    /// </summary>
    string? FindMesh(string fcsPath) => _assets.FindMesh(fcsPath);

    /// <summary>
    /// The rig of the skeleton file <paramref name="name"/>, or null when it is not in the install.
    /// </summary>
    SkeletonRig? Rig(string name) => Rigs.Rig(name);

    /// <summary>
    /// The skeleton a body mesh file links (null: none), read from the file once per path; throws what the reader throws.
    /// </summary>
    string? BodySkeletonName(string path) => Rigs.BodySkeletonName(path);

    /// <summary>
    /// The arm bones of the skeleton body mesh <paramref name="bodyPath"/> links (bit n: handle n), 0 when it links none that loads.
    /// </summary>
    ulong ArmBones(string bodyPath) => _armBones.GetOrAdd(bodyPath, ReadArmBones);

    /// <summary>
    /// Looks up <see cref="ArmBones"/> for one body mesh file.
    /// </summary>
    ulong ReadArmBones(string bodyPath)
    {
        SkeletonRig? rig;
        try
        {
            rig = BodySkeletonName(bodyPath) is { } name ? Rig(name) : null;
        }
        catch (Exception e) when (e is OgreFormatException or IOException or EndOfStreamException or InvalidDataException)
        {
            return 0;
        }

        if (rig is null) return 0;

        ulong mask = 0;
        foreach (string side in (ReadOnlySpan<string>)["L", "R"])
            foreach (string bone in (ReadOnlySpan<string>)["Clavicle", "UpperArm", "Forearm", "Hand"])
                if (rig.Handle($"Bip01 {side} {bone}") is int h && h < 64) mask |= 1UL << h;

        return mask;
    }

    #endregion

    #region Meshes

    /// <summary>
    /// The GPU allocation name the mesh buffers are reported under.
    /// </summary>
    const string AllocationName = "character meshes";
    /// <summary>
    /// The bone count an icon's mesh is kept under (<see cref="_prepared"/>, <see cref="_meshes"/>): its tangents are built the icon shader's way
    /// (<see cref="Model.Build"/>).
    /// </summary>
    const int IconBones = -2;
    /// <summary>
    /// Case-insensitive comparer for base mesh cache tuples.
    /// </summary>
    sealed class MeshKeyComparer : IEqualityComparer<(string Path, int Bones, bool Close, string? PartMap, GearSway.Bake? Sway)>
    {
        /// <summary>
        /// Shared singleton comparer instance.
        /// </summary>
        public static readonly MeshKeyComparer Instance = new();

        public bool Equals((string Path, int Bones, bool Close, string? PartMap, GearSway.Bake? Sway) x,
            (string Path, int Bones, bool Close, string? PartMap, GearSway.Bake? Sway) y) =>
            x.Bones == y.Bones && x.Close == y.Close && Equals(x.Sway, y.Sway)
            && string.Equals(x.Path, y.Path, StringComparison.OrdinalIgnoreCase)
            && string.Equals(x.PartMap, y.PartMap, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string Path, int Bones, bool Close, string? PartMap, GearSway.Bake? Sway) obj) =>
            HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Path),
                obj.Bones,
                obj.Close,
                obj.PartMap is null ? 0 : StringComparer.OrdinalIgnoreCase.GetHashCode(obj.PartMap),
                obj.Sway);
    }

    /// <summary>
    /// Case-insensitive comparer for fitted armour mesh cache tuples.
    /// </summary>
    sealed class FittedMeshKeyComparer : IEqualityComparer<(string Path, int Bones, bool Close, string? PartMap, GearSway.Bake? Sway, MeshEdits Fit)>
    {
        /// <summary>
        /// Shared singleton comparer instance.
        /// </summary>
        public static readonly FittedMeshKeyComparer Instance = new();

        public bool Equals((string Path, int Bones, bool Close, string? PartMap, GearSway.Bake? Sway, MeshEdits Fit) x,
            (string Path, int Bones, bool Close, string? PartMap, GearSway.Bake? Sway, MeshEdits Fit) y) =>
            x.Bones == y.Bones && x.Close == y.Close && Equals(x.Sway, y.Sway) && Equals(x.Fit, y.Fit)
            && string.Equals(x.Path, y.Path, StringComparison.OrdinalIgnoreCase)
            && string.Equals(x.PartMap, y.PartMap, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string Path, int Bones, bool Close, string? PartMap, GearSway.Bake? Sway, MeshEdits Fit) obj) =>
            HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Path),
                obj.Bones,
                obj.Close,
                obj.PartMap is null ? 0 : StringComparer.OrdinalIgnoreCase.GetHashCode(obj.PartMap),
                obj.Sway,
                obj.Fit);
    }

    /// <summary>
    /// Case-insensitive comparer for fitted hair mesh cache tuples.
    /// </summary>
    sealed class FittedHairKeyComparer : IEqualityComparer<(string Path, int Bones, bool Close, HairFit.Spec Fit)>
    {
        /// <summary>
        /// Shared singleton comparer instance.
        /// </summary>
        public static readonly FittedHairKeyComparer Instance = new();

        public bool Equals((string Path, int Bones, bool Close, HairFit.Spec Fit) x,
            (string Path, int Bones, bool Close, HairFit.Spec Fit) y) =>
            x.Bones == y.Bones && x.Close == y.Close && Equals(x.Fit, y.Fit)
            && string.Equals(x.Path, y.Path, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string Path, int Bones, bool Close, HairFit.Spec Fit) obj) =>
            HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Path), obj.Bones, obj.Close, obj.Fit);
    }

    /// <summary>
    /// The uploaded meshes by (case-insensitive path, bone count or <see cref="IconBones"/> or -1 unskinned, close-up, part map, the rule its
    /// hanging mass was baked by); null: the file could not be read.
    /// </summary>
    readonly Dictionary<(string Path, int Bones, bool Close, string? PartMap, GearSway.Bake? Sway), LoadedMesh?> _meshes =
        new(MeshKeyComparer.Instance);
    /// <summary>
    /// Uploaded meshes modified at load time (<see cref="MeshEdits"/>: an armour fit, a look bulge), by their base mesh key plus the edits.
    /// </summary>
    readonly Dictionary<(string Path, int Bones, bool Close, string? PartMap, GearSway.Bake? Sway, MeshEdits Fit), LoadedMesh?>
        _fittedMeshes = new(FittedMeshKeyComparer.Instance);
    /// <summary>
    /// Uploaded hair meshes deformed against headgear SDFs (<see cref="HairFit"/>), keyed by hair mesh, skeleton bone count, close-up flag and
    /// <see cref="HairFit.Spec"/> (headgear, body, quantized head origin and head morph hash).
    /// </summary>
    readonly Dictionary<(string Path, int Bones, bool Close, HairFit.Spec Fit), LoadedMesh?> _fittedHairMeshes =
        new(FittedHairKeyComparer.Instance);
    /// <summary>
    /// Cached <c>Head</c>-bone bind origin and head-subtree bone bitmask per body mesh file, for non-blocking render-thread readiness checks.
    /// </summary>
    readonly ConcurrentDictionary<string, (Vector3 Origin, ulong HeadBones)?> _headFrames = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>
    /// The mesh cache entries used by built assets.
    /// </summary>
    readonly Dictionary<GpuObjectMesh, LoadedMesh> _loadedByGpu = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// When the mesh cache was last checked for unreferenced entries.
    /// </summary>
    long _lastMeshTrim;

    /// <summary>
    /// The GPU bytes of the uploaded meshes' vertices and indices, for the statistics.
    /// </summary>
    public long MeshBytes { get; private set; }
    /// <summary>
    /// How many mesh files are loaded (including the ones that failed), for the statistics.
    /// </summary>
    public int MeshCount => _meshes.Count + _fittedMeshes.Count + _fittedHairMeshes.Count;
    /// <summary>
    /// The render's pixels per radian (<see cref="CharacterRenderer.SetView"/>) when a mesh loads: its generated levels are placed by it and keep
    /// their distances after a resize. Until the first view: 1080 rows at the game's lens.
    /// </summary>
    public float LodPixelsPerRadian { get; set; } = Data.World.TerrainLod.ProjectionScale(1080, MeshLod.GameLens);
    /// <summary>
    /// The marker left in <see cref="_prepared"/> for an uploaded mesh: no mesh and no messages, so no worker prepares it again.
    /// </summary>
    static readonly Prepared Uploaded = new(null, []);
    /// <summary>
    /// The meshes prepared or being prepared, by the key of <see cref="_meshes"/>; an uploaded one is left as <see cref="Uploaded"/> so no worker
    /// prepares it again.
    /// </summary>
    readonly ConcurrentDictionary<(string Path, int Bones, bool Close, string? PartMap, GearSway.Bake? Sway), Lazy<Prepared>> _prepared =
        new(MeshKeyComparer.Instance);
    /// <summary>
    /// Fitted armour meshes prepared or being prepared on workers, by the key of <see cref="_fittedMeshes"/>.
    /// </summary>
    readonly ConcurrentDictionary<(string Path, int Bones, bool Close, string? PartMap, GearSway.Bake? Sway, MeshEdits Fit),
        Lazy<Prepared>> _fittedPrepared = new(FittedMeshKeyComparer.Instance);
    /// <summary>
    /// Fitted hair meshes prepared or being prepared on workers, by the key of <see cref="_fittedHairMeshes"/>.
    /// </summary>
    readonly ConcurrentDictionary<(string Path, int Bones, bool Close, HairFit.Spec Fit), Lazy<Prepared>> _fittedHairPrepared =
        new(FittedHairKeyComparer.Instance);

    /// <summary>
    /// A character mesh ready to draw: its GPU mesh, first material, bounding sphere, morphs, shadow and file levels, pick boxes, and neck
    /// and head caps.
    /// </summary>
    /// <param name="FirstMaterialName">The first submesh's material (script) name, which is all the material resolver takes of a submesh; null: no
    /// submesh.</param>
    /// <param name="Sway">Its hanging mass, when it was baked to swing (<see cref="GearSway.BakeMesh"/>).</param>
    sealed record LoadedMesh(GpuObjectMesh Gpu, string? FirstMaterialName, Vector3 Centre, float Radius, MeshMorphs? Morphs = null,
        float[]? ShadowDistances = null, int ShadowFirst = 0, PickBox[]? PickBoxes = null,
        float[]? FileDistances = null, int FileFirst = 0, float FileRadius = 0, PreparedMesh? NeckCap = null, PreparedMesh? HeadCap = null,
        GearSway.Mass? Sway = null)
    {
        /// <summary>
        /// The last time this mesh was looked up or seen in a live asset.
        /// </summary>
        public long LastUsed = Environment.TickCount64;

        /// <summary>
        /// Asset parts that may name the mesh in a future draw.
        /// </summary>
        public readonly List<WeakReference<AssetPart>> Owners = [];
    }

    /// <summary>
    /// What a worker makes of a mesh file (<see cref="PrepareMesh"/>): everything but the GPU buffers.
    /// </summary>
    sealed record PreparedMesh(PreparedPart[] Parts, float[] Distances, string? FirstMaterialName, Vector3 Centre, float Radius, MeshMorphs? Morphs,
        float[]? ShadowDistances, int ShadowFirst, PickBox[] PickBoxes,
        float[]? FileDistances, int FileFirst, float FileRadius, PreparedMesh? NeckCap = null, PreparedMesh? HeadCap = null,
        GearSway.Mass? Sway = null);

    /// <summary>
    /// A prepared mesh (null: it could not be read) and the messages its reading left.
    /// </summary>
    sealed record Prepared(PreparedMesh? Mesh, List<string> Messages);

    /// <summary>
    /// A mesh by file, uploaded the first time: prepared here unless a worker has done it (<see cref="Fetched"/>), or after waiting for the worker
    /// preparing it.
    /// </summary>
    LoadedMesh? Mesh(string path, int? boneCount, float lodScale = 1, bool shadowLevels = false, LimbHide? limbs = null, bool close = false,
        bool icon = false, string? partMap = null, bool worn = false, GearSway.Bake? sway = null)
    {
        var key = (path, icon ? IconBones : boneCount ?? -1, close, partMap, sway);
        if (_meshes.TryGetValue(key, out var cached))
        {
            if (cached is not null) cached.LastUsed = Environment.TickCount64;

            return cached;
        }
        var (ready, messages) = Prepare(path, boneCount, lodScale, shadowLevels, LodPixelsPerRadian, limbs, close, icon, partMap, worn, sway).Value;
        _prepared[key] = new Lazy<Prepared>(Uploaded);
        Messages.AddRange(messages);
        return _meshes[key] = ready is null ? null : Upload(ready);
    }

    /// <summary>
    /// The preparation of a mesh, made once (any thread; the first caller's level settings stand).
    /// </summary>
    Lazy<Prepared> Prepare(string path, int? boneCount, float lodScale, bool shadowLevels, float pixelsPerRadian, LimbHide? limbs = null,
        bool close = false, bool icon = false, string? partMap = null, bool worn = false, GearSway.Bake? sway = null) =>
        _prepared.GetOrAdd((path, icon ? IconBones : boneCount ?? -1, close, partMap, sway),
                _ => new Lazy<Prepared>(
                    () => PrepareMesh(path, boneCount, lodScale, shadowLevels, pixelsPerRadian, limbs, close, icon, partMap, worn, sway)));

    /// <summary>
    /// Like <see cref="Mesh"/>, for an armour mesh modified at load time by <paramref name="fit"/> (<see cref="ArmourClipFix"/>), kept in its own
    /// cache so unmodified wearers keep the original mesh.
    /// </summary>
    LoadedMesh? FittedMesh(string path, int? boneCount, float lodScale, LimbHide? limbs, bool close, bool worn, GearSway.Bake? sway,
        MeshEdits fit, bool shadowLevels = false, string? partMap = null)
    {
        var key = (path, boneCount ?? -1, close, partMap, sway, fit);
        if (_fittedMeshes.TryGetValue(key, out var cached))
        {
            if (cached is not null) cached.LastUsed = Environment.TickCount64;

            return cached;
        }
        var (ready, messages) = PrepareFitted(path, boneCount, lodScale, LodPixelsPerRadian, limbs, close, worn, sway, fit, shadowLevels, partMap)
            .Value;
        _fittedPrepared[key] = new Lazy<Prepared>(Uploaded);
        Messages.AddRange(messages);
        return _fittedMeshes[key] = ready is null ? null : Upload(ready);
    }

    /// <summary>
    /// The preparation of an armour mesh modified by <paramref name="fit"/>, made once (any thread).
    /// </summary>
    Lazy<Prepared> PrepareFitted(string path, int? boneCount, float lodScale, float pixelsPerRadian, LimbHide? limbs, bool close, bool worn,
        GearSway.Bake? sway, MeshEdits fit, bool shadowLevels = false, string? partMap = null) =>
        _fittedPrepared.GetOrAdd((path, boneCount ?? -1, close, partMap, sway, fit),
                _ => new Lazy<Prepared>(
                    () => PrepareMesh(path, boneCount, lodScale, shadowLevels, pixelsPerRadian, limbs, close, false, partMap, worn, sway, fit)));

    /// <summary>
    /// Like <see cref="Mesh"/>, for a hair mesh deformed against headgear (<see cref="HairFit"/>), cached by hair path, skeleton size, close-up
    /// mode and <paramref name="hairFit"/> so hatless wearers keep the unmodified hair mesh.
    /// </summary>
    LoadedMesh? FittedHairMesh(string path, int? boneCount, float lodScale, LimbHide? limbs, bool close, bool worn, HairFit.Spec hairFit)
    {
        var key = (path, boneCount ?? -1, close, hairFit.WithoutMorphs());
        if (_fittedHairMeshes.TryGetValue(key, out var cached))
        {
            if (cached is not null) cached.LastUsed = Environment.TickCount64;

            return cached;
        }
        var (ready, messages) = PrepareFittedHair(path, boneCount, lodScale, LodPixelsPerRadian, limbs, close, worn, hairFit).Value;
        _fittedHairPrepared[key] = new Lazy<Prepared>(Uploaded);
        Messages.AddRange(messages);
        return _fittedHairMeshes[key] = ready is null ? null : Upload(ready);
    }

    /// <summary>
    /// The preparation of a hair mesh deformed by <paramref name="hairFit"/>, made once (any thread).
    /// </summary>
    Lazy<Prepared> PrepareFittedHair(string path, int? boneCount, float lodScale, float pixelsPerRadian, LimbHide? limbs, bool close, bool worn,
        HairFit.Spec hairFit) =>
        _fittedHairPrepared.GetOrAdd((path, boneCount ?? -1, close, hairFit.WithoutMorphs()),
                _ => new Lazy<Prepared>(
                    () => PrepareMesh(path, boneCount, lodScale, false, pixelsPerRadian, limbs, close, false, null, worn: worn, hairFit: hairFit)));

    /// <summary>
    /// Reads a mesh file and makes its levels and index buffers (no GPU work, any thread): with its skinning weights for a skeleton of
    /// <paramref name="boneCount"/> bones (null: unskinned); its generated levels start <paramref name="lodScale"/> times farther than the rule
    /// gives. A <paramref name="close"/> mesh (the character editor's close-up) keeps only its full level: generating the others is nearly all of the
    /// time a mesh takes (a hair 1 to 2 s), and the editor shows one character up close. With <paramref name="sway"/> its hanging mass is baked to
    /// swing (<see cref="GearSway.BakeMesh"/>).
    /// </summary>
    static Prepared PrepareMesh(string path, int? boneCount, float lodScale, bool shadowLevels, float pixelsPerRadian, LimbHide? limbs, bool close,
        bool icon = false, string? partMap = null, bool worn = false, GearSway.Bake? sway = null, MeshEdits? fit = null,
        HairFit.Spec? hairFit = null)
    {
        var messages = new List<string>();
        try
        {
            using var mesh = OgreMeshReader.ReadFile(path, pool: true);
            if (fit?.Fit is { } armourFit) ArmourClipFix.Apply(mesh, armourFit, limbs?.Regions);
            if (MeshWeld.Enabled) OgreMeshWeld.Apply(mesh);
            HairDeformResult? hairResult = hairFit is not null ? HairFit.Apply(mesh, hairFit) : null;
            var model = Model.Build(mesh, boneCount, gameBinormals: !icon, tangentSign: icon);
            var morphs = MeshMorphs.From(mesh, model, messages, Path.GetFileName(path));
            if (worn)
            {
                if (limbs is not null) MarkWorn(model, limbs);
            }
            else if (limbs is not null || partMap is not null)
            {
                MarkBody(model, limbs, partMap is null ? null : PartMapImage(partMap, messages));
            }

            // Fitted hair writes interior shadowing AO into colour W and skips skin curvature/thickness raycasts (hair never reads them).
            if (hairResult is { } hr)
                MarkHairAo(mesh, model, hr);
            else if (!icon)
                MarkCurvatureCached(path, model);
            foreach (var w in model.Warnings) messages.Add($"{Path.GetFileName(path)}: {w}");
            var centre = mesh.Bounds is { } b ? (b.Min + b.Max) / 2 : model.Center;
            float radius = mesh.Bounds is { } bb ? bb.Radius : model.Radius, fileRadius = radius;

            // The LOD value is distance minus this radius. A few character meshes carry a stored radius many times their size (human_female:
            // 116 for a 20 unit tall body), which would keep them at full detail for another hundred units: the model's own extent bounds it.
            radius = Math.Min(radius, Math.Max(model.Radius, 1));

            // Hair and beards (HairLodScale) are alpha-tested cards: a collapse merges cards and strands go while the surface hardly moves, so the
            // deviation underrates it. Fitted hair builds reduced levels in memory without writing per-morph files to LodRoot.
            var levels = close ? [FullLevel(mesh)]
                : GeneratedLevels(path, mesh, model, radius, pixelsPerRadian * lodScale, LodSettings, cacheOnDisk: hairFit is null);

            // Shadow-only levels (the body, which has no cut-outs): built without the texture guard, whose refusals stop the body at about 1300
            // triangles, so a crowd's shadows can be coarser than its picture; never picked by the picture (distance infinity), the depth pass
            // chooses among them by ShadowDistances.
            float[]? shadowDistances = null;
            int shadowFirst = levels.Count;
            if (shadowLevels && !close && GeneratedLevels(path, mesh, model, radius, pixelsPerRadian, ShadowSettings) is { Count: > 1 } shadow)
            {
                shadowDistances = [.. shadow.Select(l => l.Distance)];
                levels.AddRange(shadow.Skip(1).Select(l => l with { Distance = float.PositiveInfinity }));
            }

            // The file's own reduced levels (Faithful character LOD, CharacterRenderer.GeneratedLod off): appended like the shadow-only ones, never
            // picked by the generated distances; manual levels (another mesh file) are left out (no character mesh has one, docs/characters.md).
            float[]? fileDistances = null;
            int fileFirst = levels.Count;
            if (!close && MeshLod.Levels(mesh) is { Count: > 1 } own && own.Skip(1).All(l => l.ManualMesh is null))
            {
                fileDistances = [.. own.Select(l => l.Distance)];
                levels.AddRange(own.Skip(1).Select(l => l with { Distance = float.PositiveInfinity }));
            }
            var decoded = new DecodedObjectMesh { Model = model, Levels = levels, Manual = [], Centre = centre, Radius = radius };
            var pickBoxes = PickBox.From(model);
            var neckCap = limbs is not null && !close && !icon ? CapMesh(model, head: false) : null;
            var headCap = limbs is not null && !close && !icon ? CapMesh(model, head: true) : null;

            // Last before the parts are made: the levels, the pick boxes and the caps read the file's own bones.
            GearSway.Mass? mass = sway is { } bake ? GearSway.BakeMesh(model.Parts, bake) : null;
            var parts = model.Parts.Select(part => ObjectMeshCache.PreparePart(decoded, part, keepLevels: false)).ToArray();
            foreach (var made in parts) OrderTriangles(made);
            return new(new PreparedMesh(parts, [.. levels.Select(l => l.Distance)], mesh.SubMeshes.FirstOrDefault()?.MaterialName, centre, radius,
                morphs, shadowDistances, shadowFirst, pickBoxes, fileDistances, fileFirst, fileRadius, neckCap, headCap, mass), messages);
        }
        catch (Exception e) when (e is OgreFormatException or IOException or EndOfStreamException or InvalidDataException)
        {
            messages.Add($"{Path.GetFileName(path)}: {e.Message}");
            return new(null, messages);
        }
    }

    /// <summary>
    /// Every level's triangles in <see cref="TriangleOrder"/>'s order: a crowd's cost on the GPU is the vertices it runs.
    /// </summary>
    static void OrderTriangles(PreparedPart part)
    {
        for (int l = 0; l < part.Count.Length; l++) TriangleOrder.Apply(part.All.AsSpan(part.Offset[l], part.Count[l]));
    }

    /// <summary>
    /// Uploads a prepared mesh's vertices (with a vertex of slack) and indices into new device buffers and adds its bytes to <see cref="MeshBytes"/>.
    /// Opens a frame if needed; render thread.
    /// </summary>
    LoadedMesh Upload(PreparedMesh ready)
    {
        var gpuMesh = new GpuObjectMesh { Distances = ready.Distances, Manual = new GpuObjectMesh?[ready.Distances.Length], Centre = ready.Centre,
            Radius = ready.Radius };
        _gpu.EnsureFrame();
        using var uploads = _gpu.Uploads.Begin();
        foreach (var made in ready.Parts)
        {
            var part = made.Part;
            int vertexBytes = part.Vertices.Length * GpuVertex.CharacterSize, indexBytes = made.All.Length * 4;

            // Read by address where the device traces rays: the traced scene skins them (Gi.TracedCharacters).
            var rays = _gpu.HasRayQuery ? BufferUse.RayInput : 0;

            // One vertex of slack: each attribute is bound at its own offset, and AMD reads the last vertex of an exactly sized buffer as zeros, a
            // spike from its bind pose (VlcekM/MeitouClient#168). Storage usage lets the GPU bulge kernel read source vertices on Vulkan and Metal.
            var vertices = DeviceBuffer.Create(_gpu, (ulong)(vertexBytes + Vertex.Size), BufferUse.Vertex | BufferUse.Storage | rays, AllocationName);
            var indices = DeviceBuffer.Create(_gpu, (ulong)indexBytes, BufferUse.Index | rays, AllocationName);
            byte[] packed = Data.BoundedBytePool.Streaming.Rent(vertexBytes);
            try
            {
                GpuVertex.PackCharacter(part.Vertices, packed.AsSpan(0, vertexBytes));
                uploads.Write(vertices, 0, packed.AsSpan(0, vertexBytes));
            }
            finally
            {
                Data.BoundedBytePool.Streaming.Return(packed);
            }
            uploads.Write(indices, 0, MemoryMarshal.AsBytes(made.All.AsSpan()));
            Vector3 bindMin = new(float.MaxValue), bindMax = new(float.MinValue);
            foreach (ref readonly var v in part.Vertices.AsSpan())
            {
                bindMin = Vector3.Min(bindMin, v.Position);
                bindMax = Vector3.Max(bindMax, v.Position);
            }
            var gp = new GpuObjectPart
            {
                SubMeshIndex = part.SubMeshIndex,
                MaterialName = part.MaterialName,
                HasTangents = part.HasTangents,
                HasColours = part.HasColours,
                Vertices = vertices,
                Indices = indices,
                Offset = made.Offset,
                Count = made.Count,
                UvScale = made.UvScale,
                Attributes = GpuVertex.CharacterAttributes(vertices),
                Stride = GpuVertex.CharacterSize,
                VertexCount = part.Vertices.Length,
                BindMin = bindMin,
                BindMax = bindMax,
            };
            gpuMesh.Parts.Add(gp);
            gpuMesh.Bytes += vertexBytes + indexBytes;
        }
        MeshBytes += gpuMesh.Bytes;
        var loaded = new LoadedMesh(gpuMesh, ready.FirstMaterialName, ready.Centre, ready.Radius, ready.Morphs, ready.ShadowDistances, ready.ShadowFirst,
            ready.PickBoxes,
            ready.FileDistances, ready.FileFirst, ready.FileRadius, ready.NeckCap, ready.HeadCap, ready.Sway);

        _loadedByGpu.Add(gpuMesh, loaded);
        return loaded;
    }

    /// <summary>
    /// Registers the parts of a finished look or icon as users of its meshes.
    /// </summary>
    void TrackMeshOwners(CharacterAsset asset)
    {
        foreach (var part in asset.Parts)
            if (_loadedByGpu.TryGetValue(part.Mesh, out var loaded)) loaded.Owners.Add(new WeakReference<AssetPart>(part));
    }

    /// <summary>
    /// Retires the oldest idle meshes once the assets that use them have been collected.
    /// </summary>
    internal void TrimMeshes()
    {
        long now = Environment.TickCount64;
        if (now - _lastMeshTrim < 1000) return;

        _lastMeshTrim = now;
        long idle = Textures.Guard?.Pressure == true ? 5000 : 60000;
        TrimMeshCache(_meshes, _prepared, now, idle, key =>
        {
            if (key.Bones != IconBones) return;
            _iconFetches.Remove(key.Path);
            _iconReads.Clear();
        });
        TrimMeshCache(_fittedMeshes, _fittedPrepared, now, idle);
        TrimMeshCache(_fittedHairMeshes, _fittedHairPrepared, now, idle);
    }

    /// <summary>
    /// Retires meshes in <paramref name="meshes"/> whose owning parts have all been collected and that have been idle for at least
    /// <paramref name="idle"/> milliseconds.
    /// </summary>
    void TrimMeshCache<TKey>(Dictionary<TKey, LoadedMesh?> meshes, ConcurrentDictionary<TKey, Lazy<Prepared>> prepared, long now, long idle,
        Action<TKey>? onEvict = null) where TKey : notnull
    {
        foreach (var (key, mesh) in meshes.OrderBy(pair => pair.Value?.LastUsed).ToArray())
        {
            if (mesh is null) continue;

            mesh.Owners.RemoveAll(owner => !owner.TryGetTarget(out _));
            if (mesh.Owners.Count > 0) mesh.LastUsed = now;
            if (now - mesh.LastUsed < idle) continue;

            meshes.Remove(key);
            _loadedByGpu.Remove(mesh.Gpu);
            if (prepared.TryRemove(key, out _)) _meshGeneration++;
            onEvict?.Invoke(key);
            ReleaseMesh(mesh);
        }
    }

    /// <summary>
    /// Defers releasing a mesh's device buffers until its previous draws finish.
    /// </summary>
    void ReleaseMesh(LoadedMesh mesh)
    {
        MeshBytes -= mesh.Gpu.Bytes;
        foreach (var part in mesh.Gpu.Parts)
        {
            part.Vertices.Dispose();
            part.Indices.Dispose();
        }
    }

    /// <summary>
    /// The neck cap of a body mesh (<see cref="NeckCap"/>; <paramref name="head"/>: the cut-off head's), prepared on the worker with the body
    /// (<see cref="PrepareMesh"/>) and uploaded the first time a look needs it; null when the body has no head vertices.
    /// </summary>
    LoadedMesh? NeckCapMesh(string bodyPath, LoadedMesh body, int bones, bool head)
    {
        var key = (bodyPath + (head ? "#head cap" : "#neck cap"), bones, false, (string?)null, (GearSway.Bake?)null);
        if (_meshes.TryGetValue(key, out var cached))
        {
            if (cached is not null) cached.LastUsed = Environment.TickCount64;

            return cached;
        }
        return _meshes[key] = (head ? body.HeadCap : body.NeckCap) is { } ready ? Upload(ready) : null;
    }

    /// <summary>
    /// A body's cap (<see cref="NeckCap"/>) ready for upload, from the body's model as <see cref="PrepareMesh"/> marked it (its face-morph slots and
    /// head bits); null: none.
    /// </summary>
    static PreparedMesh? CapMesh(Model body, bool head)
    {
        if (NeckCap.Build(body, head) is not { } part) return null;
        var min = part.Vertices.Aggregate(new Vector3(float.MaxValue), (a, v) => Vector3.Min(a, v.Position));
        var max = part.Vertices.Aggregate(new Vector3(float.MinValue), (a, v) => Vector3.Max(a, v.Position));
        var model = new Model();
        model.Parts.Add(part);
        var decoded = new DecodedObjectMesh { Model = model, Levels = [new MeshLodLevel(0, [part.Indices])], Manual = [], Centre = (min + max) / 2,
            Radius = Math.Max((max - min).Length() / 2, 0.5f) };
        return new PreparedMesh([ObjectMeshCache.PreparePart(decoded, part, keepLevels: false)], [0], "neck cap", decoded.Centre, decoded.Radius,
            null, null, 0, [], null, 0, decoded.Radius);
    }

    #endregion

    #region Fetching on workers

    /// <summary>
    /// What a pending upload depends on besides its appearance. A close-up needs its own meshes, and a request that waits for fitted hair
    /// can also satisfy an ordinary request for the same meshes.
    /// </summary>
    sealed record Fetch(Task Work, int Generation, int HairVersion, bool FitArmour, bool Close, bool WithHair);

    /// <summary>
    /// Preparations awaiting <see cref="Build"/>, including looks whose parts were already ready. A look abandoned before upload can be collected.
    /// </summary>
    readonly ConditionalWeakTable<CharacterAppearance, Fetch> _fetching = new();

    /// <summary>
    /// A mesh eviction invalidates earlier readiness checks, including preparations still running when a mesh was retired.
    /// </summary>
    int _meshGeneration;

    /// <summary>
    /// How many preparations are running on workers (incremented on the render thread, decremented by the worker).
    /// </summary>
    int _fetchesRunning;
    /// <summary>
    /// How many appearances are prepared on workers at once (the workers are shared with the objects and the foliage).
    /// </summary>
    const int FetchLimit = 6;
    /// <summary>
    /// How many looks are having their hair fitted on workers (incremented on the render thread, decremented by the worker).
    /// </summary>
    int _hairFitsRunning;
    /// <summary>
    /// How many looks have their hair fitted at once: a third of the workers, so a crowd in hats leaves the rest to what is not drawn at all yet.
    /// </summary>
    static readonly int HairFitLimit = Math.Max(1, BackgroundWork.Threads / 3);
    /// <summary>
    /// Looks to build as close-ups (<see cref="PrepareMesh"/>: their meshes without generated levels), from <see cref="Prefetch"/> until
    /// <see cref="Build"/>.
    /// </summary>
    readonly HashSet<CharacterAppearance> _closeUp = [];
    /// <summary>
    /// Icon meshes whose reading has been started on a worker (<see cref="IconMeshReady"/>).
    /// </summary>
    readonly HashSet<string> _iconFetches = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>
    /// The reading <see cref="IconMeshReady"/> waits on, by item (null: nothing to wait for).
    /// </summary>
    readonly Dictionary<GameRecord, Lazy<Prepared>?> _iconReads = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// Whether <see cref="Build"/> will find the appearance's skeleton read and its meshes prepared, so that it only uploads. The first call starts
    /// that on a worker (at most <see cref="FetchLimit"/> ordinary requests at once) and the answer is false until it is done. Essential scene actors
    /// can bypass that cap and use the urgent queue. Hair still to be fitted under a hat (<see cref="CharacterAsset.HairPending"/>) is waited for
    /// only <paramref name="withHair"/> or for a close-up. Render thread.
    /// </summary>
    public bool Fetched(CharacterAppearance c, bool urgent = false, bool withHair = false)
    {
        bool close = _closeUp.Contains(c);
        withHair |= close;
        int hairVersion = HairFit.Version;
        bool fitArmour = ArmourClipFix.Enabled;

        if (_fetching.TryGetValue(c, out var fetch) && fetch.Close == close)
        {
            withHair |= fetch.WithHair;
            if (fetch.WithHair == withHair && fetch.Generation == _meshGeneration && fetch.HairVersion == hairVersion && fetch.FitArmour == fitArmour)
                return fetch.Work.IsCompleted;
        }

        if (!urgent && Volatile.Read(ref _fetchesRunning) >= FetchLimit) return false;

        // A look that only lost a limb or changed equipment can build immediately. Remember that answer while it waits for upload budget:
        // rechecking each part scans the fitted mesh caches. A missing body mesh is reported by Build.
        var work = AllPrepared(c, close, withHair) ? null : Start(c, urgent, close, withHair);
        _fetching.AddOrUpdate(c, new Fetch(work ?? Task.CompletedTask, _meshGeneration, hairVersion, fitArmour, close, withHair));
        return work is null;
    }

    /// <summary>
    /// Prepares <paramref name="c"/>'s skeleton and meshes on a worker without keeping the request (a look that may never be built: the character
    /// editor's next ones); nothing when they are all prepared already. Render thread.
    /// </summary>
    public void Warm(CharacterAppearance c, bool urgent, bool close)
    {
        if (!AllPrepared(c, close, withHair: close)) Start(c, urgent, close, withHair: close);
    }

    /// <summary>
    /// Starts preparing <paramref name="c"/> urgently, as a close-up when <paramref name="close"/> (the character editor's look). Render thread.
    /// </summary>
    public void Prefetch(CharacterAppearance c, bool close)
    {
        if (close) _closeUp.Add(c);
        Fetched(c, urgent: true);
    }

    /// <summary>
    /// The character editor has closed: the close-up preparations never uploaded (looks warmed ahead and never shown, every head, hair and beard of
    /// the races visited) are dropped with their CPU copies, and so are the close-up requests. Uploaded close-ups keep their marker. Render thread.
    /// </summary>
    public void ReleaseCloseUps()
    {
        foreach (var look in _closeUp) _fetching.Remove(look);
        _closeUp.Clear();
        ReleaseCloseUpCache(_prepared, static key => key.Close && key.Bones != IconBones);
        ReleaseCloseUpCache(_fittedPrepared, static key => key.Close);
        ReleaseCloseUpCache(_fittedHairPrepared, static key => key.Close);
        HairFit.ClearMorphedHeads();
    }

    /// <summary>
    /// Drops non-uploaded prepared close-up entries matching <paramref name="shouldDrop"/> from <paramref name="prepared"/>.
    /// </summary>
    static void ReleaseCloseUpCache<TKey>(ConcurrentDictionary<TKey, Lazy<Prepared>> prepared, Func<TKey, bool> shouldDrop) where TKey : notnull
    {
        foreach (var (key, lazy) in prepared)
        {
            if (shouldDrop(key) && !(lazy.IsValueCreated && ReferenceEquals(lazy.Value, Uploaded)))
                prepared.TryRemove(key, out _);
        }
    }

    /// <summary>
    /// Whether the mesh <see cref="BuildIcon"/> draws <paramref name="item"/> with is read (so building it only uploads): the first call starts
    /// reading it on a worker, and the answer is false until that is done. True too when there is no mesh (<see cref="BuildIcon"/> reports it).
    /// Render thread.
    /// </summary>
    public bool IconMeshReady(GameRecord item)
    {
        // Asked again every frame while it waits: the first answer's reading is kept by item.
        if (_iconReads.TryGetValue(item, out var started)) return started is null || started.IsValueCreated;
        string field = ItemIconStyle.MeshOf(item);
        if (field.Length == 0 || FindMesh(field) is not { } path || _meshes.ContainsKey((path, IconBones, true, null, null)))
        {
            _iconReads[item] = null;
            return true;
        }

        var lazy = Prepare(path, null, 1, false, LodPixelsPerRadian, close: true, icon: true);
        _iconReads[item] = lazy;
        if (lazy.IsValueCreated) return true;
        if (_iconFetches.Add(path))
        {
            BackgroundWork.RunUrgent(() =>
            {
                try
                {
                    _ = lazy.Value;
                }
                catch (Exception)
                {
                    // a file that cannot be read: BuildIcon meets it again on the render thread and reports it
                }

                return true;
            });
        }

        return false;
    }

    /// <summary>
    /// Whether <paramref name="c"/>'s body and part meshes are all prepared or uploaded already, with the fitted hair mesh too when
    /// <paramref name="withHair"/> (else the hair drawn until it is fitted). Bulges are evaluated on the GPU over the shared base meshes, so changing
    /// bulges never waits on mesh preparation.
    /// </summary>
    bool AllPrepared(CharacterAppearance c, bool close, bool withHair)
    {
        if (FindMesh(c.BodyMesh) is not { } body || !IsPrepared(body, close)) return false;
        if (!HairReady(c, body, close, out var hairDecision) && withHair) return false;

        foreach (var p in c.Parts)
        {
            if (hairDecision.Fit is not null && p.Record == c.Hair) continue;
            if (!IsPartPrepared(c, p, close)) return false;
        }

        return true;
    }

    /// <summary>
    /// Whether nothing is left to work out for <paramref name="c"/>'s hair under its hat: its <paramref name="decision"/> is known and the hair mesh
    /// it fits, if any, prepared. False gives the original's hair (shown as it is, or hidden by the hat), to draw meanwhile. Never waits; any thread.
    /// </summary>
    bool HairReady(CharacterAppearance c, string bodyPath, bool close, out HairFit.Decision decision)
    {
        var original = new HairFit.Decision(null, c.Hair, null);
        decision = original;
        if (!HairFit.AppliesTo(c)) return true;
        if (!_headFrames.TryGetValue(bodyPath, out var frame)) return false;
        if (frame is not { } f) return true;

        if (HairFit.TryPeekDecision(c, f.Origin, f.HeadBones, bodyPath, FindMesh, out decision))
        {
            if (decision.Fit is not { } fit || FittedPart(c, decision) is not { } part) return true;
            if (FindMesh(part.Mesh) is not { } path || IsFittedHairPrepared(path, close, fit)) return true;
        }

        decision = original;
        return false;
    }

    /// <summary>
    /// The hair part <paramref name="decision"/> fits: the one the hat hid, else the look's own (null: it has none).
    /// </summary>
    static CharacterPart? FittedPart(CharacterAppearance c, HairFit.Decision decision) =>
        decision.RestoredPart ?? c.Parts.FirstOrDefault(p => p.Record == c.Hair);

    /// <summary>
    /// Whether part <paramref name="p"/>'s mesh is prepared (or uploaded) already, fitted when <see cref="ArmourClipFix"/> fits it; true without
    /// a mesh.
    /// </summary>
    bool IsPartPrepared(CharacterAppearance c, CharacterPart p, bool close) =>
        FindMesh(p.Mesh) is not { } path
        || (ArmourClipFix.ForPart(c, p, FindMesh, PartMapPath(c), ArmBones) is { } fit
            ? IsFittedPrepared(path, close, new MeshEdits(fit))
            : IsPrepared(path, close));

    /// <summary>
    /// Whether a mesh file has been prepared (for any skeleton), as a close-up or with its levels.
    /// </summary>
    bool IsPrepared(string path, bool close)
    {
        foreach (var (k, lazy) in _prepared)
            if (k.Close == close && string.Equals(k.Path, path, StringComparison.OrdinalIgnoreCase) && lazy.IsValueCreated) return true;
        return false;
    }

    /// <summary>
    /// Whether a fitted armour mesh has been prepared (for any skeleton), as a close-up or with its levels.
    /// </summary>
    bool IsFittedPrepared(string path, bool close, MeshEdits fit)
    {
        foreach (var (k, lazy) in _fittedPrepared)
            if (k.Close == close && string.Equals(k.Path, path, StringComparison.OrdinalIgnoreCase) && k.Fit == fit && lazy.IsValueCreated) return true;
        return false;
    }

    /// <summary>
    /// Whether a fitted hair mesh has been prepared (for any skeleton), as a close-up or with its levels.
    /// </summary>
    bool IsFittedHairPrepared(string path, bool close, HairFit.Spec fit)
    {
        foreach (var (k, lazy) in _fittedHairPrepared)
            if (k.Close == close && string.Equals(k.Path, path, StringComparison.OrdinalIgnoreCase) && k.Fit == fit && lazy.IsValueCreated) return true;
        return false;
    }

    /// <summary>
    /// Records <paramref name="rig"/>'s head frame under <paramref name="bodyPath"/> for render-thread readiness queries.
    /// </summary>
    void RecordHeadFrame(string bodyPath, SkeletonRig rig) =>
        _headFrames.TryAdd(bodyPath, HairFit.TryHeadFrame(rig, out var origin, out ulong bones) ? (origin, bones) : null);

    /// <summary>
    /// Starts preparing <paramref name="c"/>'s skeleton and meshes on a worker; null when it has no body mesh. Hair still to be fitted under a hat is
    /// done here only <paramref name="withHair"/>; any other look is drawn first and has it fitted after (<see cref="HairFitDone"/>).
    /// </summary>
    Task? Start(CharacterAppearance c, bool urgent, bool close, bool withHair)
    {
        var bodyPath = FindMesh(c.BodyMesh);
        if (bodyPath is null) return null;
        var partMap = PartMapPath(c);
        var parts = c.Parts.Select(p => (Part: p, Path: FindMesh(p.Mesh), Shared: p.Mode == AttachMode.SharedSkeleton, Scale: PartLodScale(c,
            p), Pack: PackSways(c, p), Fit: ArmourClipFix.ForPart(c, p, FindMesh, partMap, ArmBones))).Where(p => p.Path is not null).ToList();
        float pixels = LodPixelsPerRadian;
        Interlocked.Increment(ref _fetchesRunning);
        bool Fetch()
        {
            try
            {
                if (BodySkeletonName(bodyPath) is not { } name || Rig(name) is not { } rig) return true;
                RecordHeadFrame(bodyPath, rig);
                var limbs = LimbHideOf(c, rig);
                HairFit.Decision hairDecision;
                if (withHair) hairDecision = HairFit.Resolve(c, rig, bodyPath, FindMesh);
                else HairReady(c, bodyPath, close, out hairDecision);

                _ = Prepare(bodyPath, rig.BoneCount, 1, true, pixels, limbs, close, partMap: partMap).Value;
                foreach (var (part, path, shared, scale, pack, armourFit) in parts)
                {
                    if (hairDecision.Fit is not null && part.Record == c.Hair) continue;

                    var sway = pack ? PackBake(rig) : null;
                    var fit = armourFit is not null ? new MeshEdits(armourFit) : null;
                    _ = (fit is not null
                        ? PrepareFitted(path!, shared ? rig.BoneCount : null, scale, pixels, shared ? limbs : null, close, shared, sway, fit)
                        : Prepare(path!, shared ? rig.BoneCount : null, scale, false, pixels, shared ? limbs : null, close, worn: shared,
                            sway: sway)).Value;
                }

                if (withHair) PrepareHair(c, rig, hairDecision, limbs, pixels, close);
            }
            catch (Exception)
            {
                // a file that cannot be read: Build meets it again on the render thread and reports it
            }
            finally
            {
                Interlocked.Decrement(ref _fetchesRunning);
            }

            return true;
        }
        return urgent ? BackgroundWork.RunUrgent(Fetch) : BackgroundWork.Run(Fetch);
    }

    /// <summary>
    /// Prepares the hair mesh <paramref name="decision"/> fits under the look's hat, if any (any thread).
    /// </summary>
    void PrepareHair(CharacterAppearance c, SkeletonRig rig, HairFit.Decision decision, LimbHide? limbs, float pixels, bool close)
    {
        if (decision.Fit is not { } fit || FittedPart(c, decision) is not { } part || FindMesh(part.Mesh) is not { } path) return;

        bool shared = part.Mode == AttachMode.SharedSkeleton;
        _ = PrepareFittedHair(path, shared ? rig.BoneCount : null, PartLodScale(c, part), pixels, shared ? limbs : null, close, shared, fit).Value;
    }

    /// <summary>
    /// Whether the hair of a <see cref="CharacterAsset.HairPending"/> look has been fitted, so that it can be built again with it. The first call
    /// starts that on a worker (at most <see cref="HairFitLimit"/> looks at once) and the answer is false until it is done. Render thread.
    /// </summary>
    public bool HairFitDone(CharacterAsset asset)
    {
        if (asset.HairTask is { } task) return task.IsCompleted;
        if (Volatile.Read(ref _hairFitsRunning) >= HairFitLimit) return false;

        var c = asset.Appearance;
        var rig = asset.Rig;
        float pixels = LodPixelsPerRadian;
        Interlocked.Increment(ref _hairFitsRunning);
        asset.HairTask = BackgroundWork.Run(() =>
        {
            try
            {
                if (FindMesh(c.BodyMesh) is not { } bodyPath) return false;

                PrepareHair(c, rig, HairFit.Resolve(c, rig, bodyPath, FindMesh), LimbHideOf(c, rig), pixels, close: false);
                return true;
            }
            catch (Exception e)
            {
                Console.WriteLine($"characters hair not fitted under a hat: {e.Message}");
                return false;
            }
            finally
            {
                Interlocked.Decrement(ref _hairFitsRunning);
            }
        });
        return false;
    }

    #endregion

    #region Body marking

    /// <summary>
    /// The head's entry in <see cref="LimbHide.LimbOfBone"/> (the limb slots are 0 to 3) and its body-vertex hide bit (above the region index at
    /// <see cref="RegionShift"/> and below the part index from 16).
    /// </summary>
    internal const int HeadLimb = 4, HeadBit = 1 << 14;

    /// <summary>
    /// A body vertex's part-map part (Meitou's packing): bits 4 to 7 hold its index + 1 (0: none), the index of its colour's bit in the table
    /// (<see cref="PartBitAt"/>), which the instance's hidden parts (flags bits 18-27) test.
    /// </summary>
    internal const int PartShift = 4;

    /// <summary>
    /// A body vertex's region (Meitou's, docs/characters.md "Hidden body regions"): bits 8 to 12 hold its <see cref="BodyRegion"/> + 1 (0: none),
    /// which the body's hidden regions (<see cref="CharacterRenderer"/> puts them in the w of last frame's matrix's fourth row) test.
    /// </summary>
    internal const int RegionShift = 8;

    /// <summary>
    /// A body vertex's mark (Meitou's): on every body vertex, so the shader reads the instance's bits 16-17 as the boots' collapsed side on worn
    /// parts only.
    /// </summary>
    internal const int BodyMark = 1 << 22;

    /// <summary>
    /// The thickness a <see cref="MarkThickness"/> ray looks for: anything thicker lets no light through.
    /// </summary>
    internal const float MaxThickness = 2;

    /// <summary>
    /// The side of a <see cref="MarkThickness"/> grid cell, in world units.
    /// </summary>
    const float ThicknessCell = 1f;

    /// <summary>
    /// Which bone handle belongs to which limb slot (-1: none; <see cref="HeadLimb"/> the head) and the bind-pose heights below which a limb's
    /// vertices are its hideable part.
    /// </summary>
    internal sealed record LimbHide(int[] LimbOfBone, float ArmBelow, float LegBelow, int[] PartOfBone, BodyRegionMap Regions);

    /// <summary>
    /// Cached limb-hide maps keyed by race id, sex and skeleton rig.
    /// </summary>
    readonly ConcurrentDictionary<(string RaceId, bool Female, SkeletonRig Rig), LimbHide?> _limbHideCache = [];

    /// <summary>
    /// The limb map of a person's body (<c>read_part_map</c> <c>FUN_140075600</c>, docs/characters.md "Hidden body parts"): each LOCATIONAL_DAMAGE of
    /// the race's <c>combat anatomy</c> claims its <c>bone name</c>, <c>bone name 2</c>, <c>bone name 3</c>; a bone no part names takes its nearest
    /// named ancestor's; an arm part is limb 0 or 1 and a leg 2 or 3 by whether its <c>collapse part</c> has a bit of 0x12 (the right side). Arms
    /// hide below 13.83 (male) or 14.1 (female), legs below 8.6. Null for an animal.
    /// </summary>
    LimbHide? LimbHideOf(CharacterAppearance c, SkeletonRig rig) => LimbHideOf(_db, c, rig);

    /// <inheritdoc cref="LimbHideOf(CharacterAppearance, SkeletonRig)"/>
    internal static LimbHide? LimbHideOf(GameDatabase db, CharacterAppearance c, SkeletonRig rig)
    {
        if (c.Animal is not null) return null;
        return BuildLimbHide(db, c, rig);
    }

    /// <summary>
    /// Builds the limb-hide and hand bone lookup tables for <paramref name="c"/> on <paramref name="rig"/>.
    /// </summary>
    static LimbHide BuildLimbHide(GameDatabase db, CharacterAppearance c, SkeletonRig rig)
    {
        var claimed = new Dictionary<string, int>(StringComparer.Ordinal);

        // The same bones to the part's index in the health parts' order (MedicalState: BodyPartTemplate.PartOrder, stable).
        var claimedPart = new Dictionary<string, int>(StringComparer.Ordinal);
        var anatomy = c.Race.GetReferences("combat anatomy")
            .Select(r => db.Find(r.TargetStringId))
            .Where(p => p is { Type: FcsRecordType.LocationalDamage })
            .Select(p => p!)
            .ToList();
        var rank = anatomy
            .Select((p, i) => (p, i))
            .OrderBy(x => Data.Gameplay.Bodies.BodyPartTemplate.From(x.p), Data.Gameplay.Bodies.BodyPartTemplate.PartOrder)
            .Select((x, k) => (x.i, k))
            .ToDictionary(x => x.i, x => x.k);
        for (int partIndex = 0; partIndex < anatomy.Count; partIndex++)
        {
            var part = anatomy[partIndex];
            bool right = (part.GetInt("collapse part") & 0x12) != 0;
            int limb = part.GetInt("body part type") switch { 2 => right ? 1 : 0, 1 => right ? 3 : 2, 3 => HeadLimb, _ => -1 };
            ClaimBone(part.GetString("bone name"), limb, rank[partIndex]);
            ClaimBone(part.GetString("bone name 2"), limb, rank[partIndex]);
            ClaimBone(part.GetString("bone name 3"), limb, rank[partIndex]);
        }

        void ClaimBone(string? bone, int limb, int partRank)
        {
            if (bone is { Length: > 0 })
            {
                claimed.TryAdd(bone, limb);
                claimedPart.TryAdd(bone, partRank);
            }
        }

        var bones = rig.Skeleton.Bones;
        var byHandle = bones.ToDictionary(b => (int)b.Handle);
        var map = new int[bones.Count == 0 ? 0 : bones.Max(b => b.Handle) + 1];
        Array.Fill(map, -1);
        var partMap = new int[map.Length];
        Array.Fill(partMap, -1);
        foreach (var b in bones)
        {
            for (var x = b; x is not null; x = x.Parent is { } p && byHandle.TryGetValue(p, out var parent) ? parent : null)
            {
                if (claimed.TryGetValue(x.Name, out int limb))
                {
                    (map[b.Handle], partMap[b.Handle]) = (limb, claimedPart[x.Name]);
                    break;
                }
            }
        }

        return new LimbHide(map, c.Female ? 14.1f : 13.83f, 8.6f, partMap, BodyRegionMap.Of(rig, map, HeadLimb));
    }

    /// <summary>
    /// The file of the race's part map (<see cref="CharacterAppearance.PartMap"/>), found as Ogre finds it (by name through the resource and mod
    /// folders); null without one.
    /// </summary>
    string? PartMapPath(CharacterAppearance c) => c.PartMap is { } name ? _assets.Find(name) : null;

    /// <summary>
    /// The part map's pixels (<c>FUN_140075600</c>, docs/characters.md "Hidden body parts"): null when it cannot be read, and for a DXT1 to DXT5
    /// file, which the original refuses ("is a dxt format. Convert this to png instead.").
    /// </summary>
    internal static RgbaImage? PartMapImage(string path, List<string> messages)
    {
        try
        {
            var texture = TextureLoader.LoadFile(path, allMips: false);
            if (texture.Source?.Format is DdsFormat.Bc1 or DdsFormat.Bc2 or DdsFormat.Bc3)
            {
                messages.Add($"{Path.GetFileName(path)}: a part map in DXT format is not read (the original's rule)");
                return null;
            }

            return texture.Levels[0];
        }
        catch (Exception e)
            when (e is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException)
        {
            messages.Add($"{Path.GetFileName(path)}: {e.Message}");
            return null;
        }
    }

    /// <summary>
    /// Writes each body vertex's hide bits into its colour's Y (<c>FUN_140071f90</c>): bits 0 to 3 the limb of its heaviest bone, when the vertex
    /// lies below that limb's height (bit 14 for a head bone's vertex, Meitou's: <see cref="HeadBit"/>); at <see cref="PartShift"/> the part-map part
    /// of the texel under its UV (texel floor(size × uv), clamped; an exact colour of the table, alpha above 0; any other colour marks nothing); at
    /// <see cref="RegionShift"/> its body region (Meitou's) and <see cref="BodyMark"/>.
    /// </summary>
    internal static void MarkBody(Model model, LimbHide? hide, RgbaImage? partMap)
    {
        foreach (var part in model.Parts)
        {
            for (int i = 0; i < part.Vertices.Length; i++)
            {
                ref var v = ref part.Vertices[i];
                int bits = 0;
                if (hide is not null)
                {
                    int bone = -1;
                    float best = 0;
                    for (int k = 0; k < 4; k++)
                    {
                        float w = v.Weights[k];
                        if (w > best)
                        {
                            best = w;
                            bone = (int)((v.Bones >> (8 * k)) & 0xFF);
                        }
                    }
                    int limb = (uint)bone < (uint)hide.LimbOfBone.Length ? hide.LimbOfBone[bone] : -1;

                    // The head (Meitou decapitation): every vertex of its bones, bit 14; the neck is the chest's.
                    if (limb == HeadLimb) bits = HeadBit;
                    else if (limb >= 0 && v.Position.Y < (limb < 2 ? hide.ArmBelow : hide.LegBelow)) bits = 1 << limb;

                    // The part of the heaviest bone (the blood amounts are the first 8 parts', FUN_140530b30): bits 16 to 19, its index + 1.
                    int owner = (uint)bone < (uint)hide.PartOfBone.Length ? hide.PartOfBone[bone] : -1;
                    if ((uint)owner < 8) bits |= (owner + 1) << 16;

                    // Its body region, which worn items and mods may hide (Meitou's).
                    if (hide.Regions.At(bone, v.Position) is { } region) bits |= ((int)region + 1) << RegionShift;
                }
                if (partMap is not null) bits |= PartIndex(PartBitAt(partMap, v.Uv)) << PartShift;
                v.Colour.Y = bits | BodyMark;
            }
        }
    }

    /// <summary>
    /// A worn item skinned to the body's skeleton (clothing, armour, goggles in any slot): bit 14 (<see cref="HeadBit"/>) on the vertices of the
    /// head's bones, nothing else, so a decapitation hides them with the head and the cut-off head carries them (the hat slot alone was dropped
    /// before, and a belt-slot item over the eyes stayed on the neck); and bits 16 to 19, the part (as MarkBody) whose blood the item shows; the
    /// mesh's own vertex colour no longer stands in the hide bits (a white vertex read as the left arm's).
    /// </summary>
    static void MarkWorn(Model model, LimbHide hide)
    {
        foreach (var part in model.Parts)
        {
            for (int i = 0; i < part.Vertices.Length; i++)
            {
                ref var v = ref part.Vertices[i];
                int bone = -1;
                float best = 0;
                for (int k = 0; k < 4; k++)
                {
                    float w = v.Weights[k];
                    if (w > best)
                    {
                        best = w;
                        bone = (int)((v.Bones >> (8 * k)) & 0xFF);
                    }
                }

                int bits = (uint)bone < (uint)hide.LimbOfBone.Length && hide.LimbOfBone[bone] == HeadLimb ? HeadBit : 0;

                // The part of the heaviest bone, as the body's vertices have it (MarkBody): the blood of the gear (bits 16 to 19, its index + 1).
                int owner = (uint)bone < (uint)hide.PartOfBone.Length ? hide.PartOfBone[bone] : -1;
                if ((uint)owner < 8) bits |= (owner + 1) << 16;
                v.Colour.Y = bits;
            }
        }
    }

    /// <summary>
    /// The part-map bit of the texel under <paramref name="uv"/> (<c>FUN_140071f90</c>: texel floor(size × uv), clamped; 0 where its alpha is 0).
    /// </summary>
    internal static int PartBitAt(RgbaImage partMap, Vector2 uv)
    {
        int x = Math.Clamp((int)(partMap.Width * uv.X), 0, partMap.Width - 1);
        int y = Math.Clamp((int)(partMap.Height * uv.Y), 0, partMap.Height - 1);
        var (r, g, b, a) = partMap[x, y];
        return a > 0 ? PartBit(r << 16 | g << 8 | b) : 0;
    }

    /// <summary>
    /// A part-map bit's index + 1, as a body vertex carries it (<see cref="PartShift"/>); 0 for none.
    /// </summary>
    internal static int PartIndex(int bit) => bit == 0 ? 0 : System.Numerics.BitOperations.TrailingZeroCount(bit) + 1;

    /// <summary>
    /// The part-map bit of a colour (docs/characters.md "Hidden body parts"); 0 for black and for a colour not in the table (the original logs it as
    /// invalid).
    /// </summary>
    static int PartBit(int rgb) => rgb switch
    {
        0xFFFFFF => 0x1,
        0xFF0000 => 0x2,
        0x00FF00 => 0x4,
        0x0000FF => 0x8,
        0xFFFF00 => 0x10,
        0xFF00FF => 0x20,
        0x00FFFF => 0x40,
        0xFF8000 => 0x80,
        0x8000FF => 0x100,
        0x008080 => 0x200,
        _ => 0,
    };

    /// <summary>
    /// Writes per-vertex interior shadowing AO from <paramref name="result"/> into vertex colour W on <paramref name="model"/>'s parts (1.0 when
    /// untouched).
    /// </summary>
    static void MarkHairAo(OgreMesh mesh, Model model, HairDeformResult result)
    {
        foreach (var part in model.Parts)
        {
            var sub = part.SubMeshIndex < mesh.SubMeshes.Count ? mesh.SubMeshes[part.SubMeshIndex] : null;
            var vd = sub is null ? null : sub.UseSharedVertices ? mesh.SharedVertexData : sub.VertexData;
            float[]? ao = vd is not null && result.AoByBlock is not null && result.AoByBlock.TryGetValue(vd, out var arr)
                && arr.Length == part.Vertices.Length
                ? arr
                : null;
            var v = part.Vertices;
            for (int i = 0; i < v.Length; i++) v[i].Colour.W = ao is not null ? ao[i] : 1f;
        }
    }

    /// <summary>
    /// Writes each vertex's curvature (1 / radius, world units) into its colour's Z, for the Meitou skin (docs/character-renderer.md "Skin"): over
    /// the edges at the vertex, the mean of how far the normal turns per unit of length, then averaged over the vertices that share its position (a
    /// UV seam must not show). Baked per vertex and interpolated, it is smooth across triangles; a screen-space estimate is constant per triangle and
    /// drew the low-poly faceting in red.
    /// </summary>
    internal static void MarkCurvature(Model model)
    {
        foreach (var part in model.Parts)
        {
            var v = part.Vertices;
            var sum = new float[v.Length];
            var count = new int[v.Length];
            var idx = part.Indices;
            for (int t = 0; t + 2 < idx.Length; t += 3)
            {
                for (int e = 0; e < 3; e++)
                {
                    uint a = idx[t + e], b = idx[t + (e + 1) % 3];
                    float length = Vector3.Distance(v[a].Position, v[b].Position);
                    if (length < 1e-5f) continue;
                    float k = Vector3.Distance(Vector3.Normalize(v[a].Normal), Vector3.Normalize(v[b].Normal)) / length;
                    sum[a] += k;
                    count[a]++;
                    sum[b] += k;
                    count[b]++;
                }
            }

            static Vector3 Key(Vector3 p) => new(MathF.Round(p.X, 3), MathF.Round(p.Y, 3), MathF.Round(p.Z, 3));
            var byPosition = new Dictionary<Vector3, (float Sum, int Count)>();
            for (int i = 0; i < v.Length; i++)
            {
                byPosition[Key(v[i].Position)] = byPosition.TryGetValue(Key(v[i].Position), out var s)
                    ? (s.Sum + sum[i], s.Count + count[i])
                    : (sum[i], count[i]);
            }
            for (int i = 0; i < v.Length; i++)
            {
                var s = byPosition[Key(v[i].Position)];
                v[i].Colour.Z = s.Count > 0 ? s.Sum / s.Count : 0;
            }

            MarkThickness(part);
        }
    }

    /// <summary>
    /// Bumped when what <see cref="MarkCurvature"/> writes changes (its formula, <see cref="MaxThickness"/>, <see cref="ThicknessCell"/>): the key of
    /// <see cref="MarkCurvatureCached"/>'s files.
    /// </summary>
    const int CurvatureVersion = 1;

    /// <summary>
    /// The first four bytes of a curvature cache file, "MCRV".
    /// </summary>
    const uint CurvatureMagic = 0x5652434D;

    /// <summary>
    /// <see cref="MarkCurvature"/> through a disk cache beside the levels' (<see cref="LodRoot"/>'s <c>curvature</c>), keyed by everything it reads:
    /// each part's vertices and indices, and <see cref="CurvatureVersion"/>. The thickness rays cost 11 CPU-seconds of a large save's load (a mod's
    /// dense hair alone 0.6 s on every core), every load.
    /// </summary>
    static void MarkCurvatureCached(string path, Model model)
    {
        if (Data.World.LoadCaches.Disabled)
        {
            MarkCurvature(model);
            return;
        }
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var part in model.Parts)
        {
            hash.AppendData(BitConverter.GetBytes(part.Vertices.Length));
            hash.AppendData(MemoryMarshal.AsBytes(part.Vertices.AsSpan()));
            hash.AppendData(BitConverter.GetBytes(part.Indices.Length));
            hash.AppendData(MemoryMarshal.AsBytes(part.Indices.AsSpan()));
        }
        var key = Convert.ToHexString(hash.GetHashAndReset())[..32].ToLowerInvariant();
        var safe = new string(Path.GetFileNameWithoutExtension(path).Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray());
        if (safe.Length > 40) safe = safe[..40];
        var file = Path.Combine(LodRoot, "curvature", $"{safe}_{key}_v{CurvatureVersion}.mcrv");
        if (TryLoadCurvature(file, model)) return;
        MarkCurvature(model);
        SaveCurvature(file, model);
    }

    /// <summary>
    /// Sets every vertex's curvature and thickness (colour Z and W) from <paramref name="file"/>; false (nothing set) when it is missing, unreadable
    /// or for other parts.
    /// </summary>
    static bool TryLoadCurvature(string file, Model model)
    {
        try
        {
            if (!File.Exists(file)) return false;
            using var handle = File.OpenHandle(file, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.SequentialScan);
            int length = checked((int)RandomAccess.GetLength(handle));
            byte[] bytes = Data.BoundedBytePool.Streaming.Rent(length);
            try
            {
                int read = 0;
                while (read < length)
                {
                    int n = RandomAccess.Read(handle, bytes.AsSpan(read, length - read), read);
                    if (n == 0) break;
                    read += n;
                }
                var span = bytes.AsSpan(0, read);
                if (span.Length < 12 || System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(span) != CurvatureMagic
                    || System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(span[4..]) != CurvatureVersion
                    || System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(span[8..]) != model.Parts.Count)
                    return false;
                int at = 12;
                foreach (var part in model.Parts)
                {
                    if (span.Length < at + 4) return false;
                    if (System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(span[at..]) != part.Vertices.Length) return false;
                    at += 4;
                    if (span.Length < at + part.Vertices.Length * 8) return false;
                    at += part.Vertices.Length * 8;
                }
                if (at != span.Length) return false;

                // Verified whole before anything is written.
                at = 12;
                foreach (var part in model.Parts)
                {
                    at += 4;
                    var v = part.Vertices;
                    for (int i = 0; i < v.Length; i++, at += 8)
                    {
                        v[i].Colour.Z = System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(span[at..]);
                        v[i].Colour.W = System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(span[(at + 4)..]);
                    }
                }
                return true;
            }
            finally
            {
                Data.BoundedBytePool.Streaming.Return(bytes);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Writes every vertex's curvature and thickness to a temporary file and moves it into place; failures are ignored (it is only a cache).
    /// </summary>
    static void SaveCurvature(string file, Model model)
    {
        try
        {
            int length = 12 + model.Parts.Sum(p => 4 + p.Vertices.Length * 8);
            var bytes = new byte[length];
            var span = bytes.AsSpan();
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(span, CurvatureMagic);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(span[4..], CurvatureVersion);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(span[8..], model.Parts.Count);
            int at = 12;
            foreach (var part in model.Parts)
            {
                System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(span[at..], part.Vertices.Length);
                at += 4;
                foreach (var v in part.Vertices)
                {
                    System.Buffers.Binary.BinaryPrimitives.WriteSingleLittleEndian(span[at..], v.Colour.Z);
                    System.Buffers.Binary.BinaryPrimitives.WriteSingleLittleEndian(span[(at + 4)..], v.Colour.W);
                    at += 8;
                }
            }
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var temporary = file + "." + Environment.ProcessId.ToString(CultureInfo.InvariantCulture) + "."
                + Environment.CurrentManagedThreadId.ToString(CultureInfo.InvariantCulture) + ".tmp";
            File.WriteAllBytes(temporary, bytes);
            File.Move(temporary, file, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// Writes each tightly curved vertex's thickness (world units) into its colour's W: how far a ray straight in from it goes before leaving the
    /// mesh by the back of a surface. An ear or a finger is thin; a nose or an eyelid over the head behind it is not, whatever its curvature.
    /// <see cref="MaxThickness"/> for the rest.
    /// </summary>
    static void MarkThickness(ModelPart part)
    {
        var v = part.Vertices;
        var idx = part.Indices;
        var grid = ThicknessGrid(v, idx);
        // Each vertex's ray is its own (it reads positions and normals, writes only its own thickness): the vertices are dealt over the cores. On
        // one thread a mod's 60k-triangle hair, its cards dense and curved, took 9 s, and the loading screen waited for it.
        var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) };
        Parallel.For(0, v.Length, options, () => new ThicknessScratch(idx.Length / 3), (i, _, scratch) =>
        {
            v[i].Colour.W = MaxThickness;
            if (v[i].Colour.Z >= 2 && v[i].Normal.LengthSquared() >= 1e-8f) v[i].Colour.W = ThicknessAt(v, idx, grid, scratch, i);
            return scratch;
        }, _ => { });
    }

    /// <summary>
    /// A <see cref="MarkThickness"/> worker's record of the triangles one ray has tested: a triangle is tested when its stamp is the ray's. A new
    /// ray takes the next stamp, where emptying a set cleared its whole grown table each time (a mod's dense hair: 11 of its 26 CPU-s).
    /// </summary>
    sealed class ThicknessScratch(int triangles)
    {
        /// <summary>
        /// Each triangle's last stamp.
        /// </summary>
        public readonly int[] Stamps = new int[triangles];
        /// <summary>
        /// The current ray's stamp.
        /// </summary>
        public int Stamp;
    }

    /// <summary>
    /// The cell of the <see cref="ThicknessGrid"/> a point lies in.
    /// </summary>
    static (int, int, int) ThicknessCellOf(Vector3 p) =>
        ((int)MathF.Floor(p.X / ThicknessCell), (int)MathF.Floor(p.Y / ThicknessCell), (int)MathF.Floor(p.Z / ThicknessCell));

    /// <summary>
    /// The triangles (by their first index's place) in each grid cell their bounding box touches.
    /// </summary>
    static Dictionary<(int, int, int), List<int>> ThicknessGrid(Vertex[] v, uint[] idx)
    {
        var grid = new Dictionary<(int, int, int), List<int>>();
        for (int t = 0; t + 2 < idx.Length; t += 3)
        {
            var (a, b, c) = (v[idx[t]].Position, v[idx[t + 1]].Position, v[idx[t + 2]].Position);
            var lo = ThicknessCellOf(Vector3.Min(a, Vector3.Min(b, c)));
            var hi = ThicknessCellOf(Vector3.Max(a, Vector3.Max(b, c)));
            for (int x = lo.Item1; x <= hi.Item1; x++)
                for (int y = lo.Item2; y <= hi.Item2; y++)
                    for (int z = lo.Item3; z <= hi.Item3; z++)
                    {
                        if (!grid.TryGetValue((x, y, z), out var list)) grid[(x, y, z)] = list = [];
                        list.Add(t);
                    }
        }

        return grid;
    }

    /// <summary>
    /// Vertex <paramref name="i"/>'s thickness: the nearest back face a ray straight in from it meets, walking the grid cells along it,
    /// <see cref="MaxThickness"/> when none is nearer.
    /// </summary>
    static float ThicknessAt(Vertex[] v, uint[] idx, Dictionary<(int, int, int), List<int>> grid, ThicknessScratch tested, int i)
    {
        var dir = -Vector3.Normalize(v[i].Normal);
        var from = v[i].Position + dir * 0.01f;
        float best = MaxThickness;
        int stamp = ++tested.Stamp;
        for (float along = 0; along < best + ThicknessCell; along += ThicknessCell * 0.5f)
        {
            if (!grid.TryGetValue(ThicknessCellOf(from + dir * MathF.Min(along, best)), out var list)) continue;
            foreach (int t in list)
            {
                if (tested.Stamps[t / 3] == stamp) continue;
                tested.Stamps[t / 3] = stamp;
                float hit = ThicknessRayHit(v, idx, t, from, dir);
                if (hit > 0 && hit < best) best = hit;
            }
        }

        return best;
    }

    /// <summary>
    /// Where along <paramref name="dir"/> from <paramref name="from"/> the ray leaves by the back of triangle <paramref name="t"/>; NaN when it
    /// misses it or meets its front.
    /// </summary>
    static float ThicknessRayHit(Vertex[] v, uint[] idx, int t, Vector3 from, Vector3 dir)
    {
        var (p0, p1, p2) = (v[idx[t]], v[idx[t + 1]], v[idx[t + 2]]);

        // The front of something inside (an eyeball, a mouth): the ray has not left.
        if (Vector3.Dot(p0.Normal + p1.Normal + p2.Normal, dir) <= 0) return float.NaN;

        var (e1, e2) = (p1.Position - p0.Position, p2.Position - p0.Position);
        var h = Vector3.Cross(dir, e2);
        float det = Vector3.Dot(e1, h);
        if (MathF.Abs(det) < 1e-9f) return float.NaN;

        var s = from - p0.Position;
        float u = Vector3.Dot(s, h) / det;
        if (u < 0 || u > 1) return float.NaN;

        var q = Vector3.Cross(s, e1);
        float w = Vector3.Dot(dir, q) / det;
        if (w < 0 || u + w > 1) return float.NaN;

        return Vector3.Dot(e2, q) / det;
    }

    #endregion

    #region Generated levels

    /// <summary>
    /// The steps (share of a part's triangles), floor per part, limits and guards the character levels are built with: the objects' limits, and
    /// collapses keep the texture coordinates (without that a face's eyes and mouth smeared across their UV islands from the second level on).
    /// </summary>
    static readonly FoliageLodBuilder.Settings LodSettings = new([0.5f, 0.25f, 0.12f, 0.05f], 40, 0.25f, 3.2f, 0.85f, true);
    /// <summary>
    /// The shadow-only levels' settings: as <see cref="LodSettings"/> without the texture guard (a shadow map shows no texture), down to 5 %.
    /// </summary>
    static readonly FoliageLodBuilder.Settings ShadowSettings = LodSettings with { UvAware = false };
    /// <summary>
    /// How much farther the levels of hair and beards start: reduced at the rule's distance their dark strands thinned visibly at 200 units; never
    /// reduced they were about 650k of a 500-character crowd's 2.0M triangles.
    /// </summary>
    internal const float HairLodScale = 4;
    /// <summary>
    /// The disk cache of the generated levels, <see cref="LoadCaches.Root"/>'s <c>charlods</c> (<c>MEITOU_CHARACTER_LOD_CACHE</c>; neither read nor written
    /// with <c>--no-load-cache</c>), as the objects' (<see cref="ObjectLodGen.Root"/>): building the levels is nearly all of a mesh's preparation,
    /// and a town's crowd took about 40 s of worker time at every load.
    /// </summary>
    public static string LodRoot
    {
        get => s_lodRoot ?? Environment.GetEnvironmentVariable("MEITOU_CHARACTER_LOD_CACHE") ?? LoadCaches.Folder("charlods");
        set => s_lodRoot = value;
    }

    /// <summary>
    /// The folder <see cref="LodRoot"/> was set to; null for the default.
    /// </summary>
    static string? s_lodRoot;
    /// <summary>
    /// Bumped when what the character levels are built from changes (with <see cref="FoliageLodBuilder.Version"/>, the cache's key).
    /// </summary>
    const int LodVersion = 1;

    /// <summary>
    /// How much farther the levels of an item worn on the body's skeleton start: cloth hugs the body within a pixel at range, so levels
    /// reduced alike let the body's foot or arm show through tabi or rags; the cloth stays finer than the body under it (#1524).
    /// </summary>
    internal const float WornLodScale = 2;

    /// <summary>
    /// How much farther a part's generated levels start (<see cref="HairLodScale"/> for a person's hair and beard, <see cref="WornLodScale"/> for
    /// worn items on the body's skeleton).
    /// </summary>
    static float PartLodScale(CharacterAppearance c, CharacterPart part)
    {
        if (part.Record.Type == FcsRecordType.Attachment && c.Animal is null) return HairLodScale;

        return part.Mode == AttachMode.SharedSkeleton && c.Animal is null ? WornLodScale : 1;
    }

    /// <summary>
    /// A mesh's own triangles, its full level.
    /// </summary>
    static MeshLodLevel FullLevel(OgreMesh mesh) => new(0, mesh.SubMeshes.Select(s => (uint[]?)s.Indices.Indices).ToList());

    /// <summary>
    /// Mesh levels generated by edge collapse from level 0 for every mesh, because the files' own are few and far (human_female has none, the male
    /// body's only level starts at 200 units). Each level starts where its deviation from the original is under the objects' tolerance in rendered
    /// pixels (<see cref="ObjectLodGen.Distances"/>, measured in the bind pose at <paramref name="pixelsPerRadian"/>), so a face or a weapon keeps
    /// its detail as long as it would show.
    /// </summary>
    static List<MeshLodLevel> GeneratedLevels(string path, OgreMesh mesh, Model model, float radius, float pixelsPerRadian,
        FoliageLodBuilder.Settings settings, bool cacheOnDisk = true)
    {
        var levels = new List<MeshLodLevel> { FullLevel(mesh) };
        var parts = model.Parts.Where(p => p.Indices.Length > 0).ToList();
        if (parts.Count == 0 || BuildLevels(path, model, parts, radius, settings, cacheOnDisk) is not { } set) return levels;
        var distances = ObjectLodGen.Distances(set, ObjectLodGen.TriangleExtent(parts), radius, pixelsPerRadian);
        for (int k = 1; k < set.Levels; k++)
        {
            var subs = new uint[]?[mesh.SubMeshes.Count];
            for (int p = 0; p < parts.Count; p++) subs[parts[p].SubMeshIndex] = set.Indices[p][k - 1];
            levels.Add(new MeshLodLevel(distances[k], subs));
        }
        return levels;
    }

    /// <summary>
    /// <see cref="FoliageLodBuilder.Build(Model, float, FoliageLodBuilder.Settings)"/> through <see cref="LodRoot"/>, keyed by all the build reads:
    /// the parts' vertices and indices, the radius and the settings (a mesh read for another bone count or limb marking has an entry of its own).
    /// </summary>
    static FoliageLodSet? BuildLevels(string path, Model model, List<ModelPart> parts, float radius, FoliageLodBuilder.Settings settings,
        bool cacheOnDisk = true)
    {
        if (!cacheOnDisk || Data.World.LoadCaches.Disabled) return FoliageLodBuilder.Build(model, radius, settings);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var part in parts)
        {
            hash.AppendData(MemoryMarshal.AsBytes(part.Vertices.AsSpan()));
            hash.AppendData(MemoryMarshal.AsBytes(part.Indices.AsSpan()));
        }

        static string Number(float f) => f.ToString("R", CultureInfo.InvariantCulture);
        hash.AppendData(Encoding.UTF8.GetBytes($"{Number(radius)} {string.Join(',', settings.Fractions.Select(Number))} " +
            $"{settings.Floor} {Number(settings.MaxRelativeError)} {Number(settings.MaxNormalAngle)} {Number(settings.MinGain)} " +
            $"{settings.UvAware} {settings.TwoSided}"));
        int version = FoliageLodBuilder.Version * 100 + LodVersion;

        // The file is named by the mesh and a hash of that key (PathFor hashes the bytes it is given).
        string file = FoliageLodCache.PathFor(path, hash.GetHashAndReset(), LodRoot, version);
        var (hit, cached) = FoliageLodCache.TryLoad(file, parts.Count, version);
        if (hit) return cached;
        var built = FoliageLodBuilder.Build(model, radius, settings);
        FoliageLodCache.Save(file, built, parts.Count, version);
        return built;
    }

    #endregion

    #region Assets

    /// <summary>
    /// Assembles the asset for <paramref name="c"/>; null when its body mesh or skeleton cannot be found. Hair not fitted under its hat yet is fitted
    /// here when <paramref name="waitForHair"/> or for a close-up, else left for later (<see cref="CharacterAsset.HairPending"/>).
    /// </summary>
    public CharacterAsset? Build(CharacterAppearance c, bool waitForHair)
    {
        _fetching.Remove(c);
        bool close = _closeUp.Remove(c);
        var bodyPath = FindMesh(c.BodyMesh);
        if (bodyPath is null)
        {
            Messages.Add($"body mesh not found: {c.BodyMesh}");
            return null;
        }

        if (BodyRig(c, bodyPath) is not { } rig) return null;
        RecordHeadFrame(bodyPath, rig);
        bool hairPending = !HairReady(c, bodyPath, close, out var hairDecision) && !waitForHair && !close;
        if (!hairPending) hairDecision = HairFit.Resolve(c, rig, bodyPath, FindMesh);

        var body = Mesh(bodyPath, rig.BoneCount, shadowLevels: true, limbs: LimbHideOf(c, rig), close: close, partMap: PartMapPath(c));
        if (body is null) return null;

        var placedBulges = c.Bulges.Count > 0 && MeshEdits.Place(c.Bulges, rig) is { } placed ? new BulgeSequence(placed) : null;
        if (placedBulges is not null) AnyBulgedAssetBuilt = true;
        var asset = new CharacterAsset
        {
            Appearance = c,
            Rig = rig,
            Animal = c.Animal is not null,
            PlacedBulges = placedBulges,
            ActiveBulges = placedBulges,
            HairPending = hairPending,
        };
        if (asset.Animal)
        {
            // An animal's sphere from its body's bounds (a leviathan is 190 units tall): centred above the feet, grown by the bounds' offset across
            // the ground so any heading fits.
            asset.Height = Math.Max(2 * body.Centre.Y, 1);
            asset.Radius = body.Radius + new Vector2(body.Centre.X, body.Centre.Z).Length();
        }

        var setup = Rigs.For(c);
        asset.Shape = setup?.Shape;
        asset.GroundOffset = setup?.GroundOffset ?? 0;
        asset.FeetLift = CharacterShape.FeetLiftOf(c.Parts);
        asset.HeadBone = rig.Handle("Bip01 Head") ?? -1;
        AddMorph(asset, c, body, bodyPath);
        AddBody(asset, c, body, bodyPath, hairDecision.EffectiveHair);
        AddNeckCap(asset, c, body, bodyPath, rig);
        AddItemParts(asset, c, rig, close, hairDecision);
        if (placedBulges is not null) ExpandBulgedBounds(asset, placedBulges);
        HangSways(asset, rig);
        AddSwayColliders(asset, rig);
        AddLights(asset, c, rig);
        AddMouth(asset, c, rig);

        if (setup is not null)
        {
            asset.Idle = setup.Idle;
            asset.Fixed.AddRange(setup.Fixed);
        }

        asset.Seal();
        TrackMeshOwners(asset);
        return asset;
    }

    /// <summary>
    /// The body's own skeleton link (Kenshi shares that instance with worn items); the rig's bone count decides the weights kept. Null (with a
    /// message) when the body mesh cannot be read or names no skeleton that loads.
    /// </summary>
    SkeletonRig? BodyRig(CharacterAppearance c, string bodyPath)
    {
        string? skeletonName;
        try
        {
            skeletonName = BodySkeletonName(bodyPath);
        }
        catch (Exception e) when (e is OgreFormatException or IOException or EndOfStreamException or InvalidDataException)
        {
            Messages.Add($"{c.BodyMesh}: {e.Message}");
            return null;
        }

        var rig = skeletonName is null ? null : Rigs.Rig(skeletonName, c);   // with the animation files it links (docs/animation.md)
        if (rig is null) Messages.Add($"{c.BodyMesh} has no skeleton ({skeletonName})");
        return rig;
    }

    /// <summary>
    /// The body's pose morphs at the look's weights (horns cut for a shaved character whose mesh has them), registered under the weights,
    /// the mesh and the shave.
    /// </summary>
    void AddMorph(CharacterAsset asset, CharacterAppearance c, LoadedMesh body, string bodyPath)
    {
        if (body.Morphs is not { } bodyMorphs) return;
        asset.Morph = new MorphSource(bodyMorphs, c.PoseWeights, c.Shaved && bodyMorphs.HasCuttableHorns);
        if (bodyMorphs.Deltas(c.PoseWeights, asset.Morph.CutHorns) is not { } deltas) return;

        var scratch = s_morphScratch ??= ([], new StringBuilder(256));
        var weights = scratch.Weights;
        var sb = scratch.Key;
        weights.Clear();
        sb.Clear();
        try
        {
            foreach (var entry in c.PoseWeights) weights.Add(entry);
            if (weights.Count > 1) weights.Sort(MorphWeightComparer);

            for (int i = 0; i < weights.Count; i++)
            {
                if (i > 0) sb.Append(';');
                sb.Append(weights[i].Key).Append('=').Append(weights[i].Value.ToString(CultureInfo.InvariantCulture));
            }
            sb.Append('@').Append(bodyPath).Append(c.Shaved ? "True" : "False");
            string key = sb.ToString();
            asset.MorphBase = Morphs.Add(key, deltas);
            asset.MorphMaxDelta = MaxDeltaLength(deltas);
        }
        finally
        {
            weights.Clear();
            sb.Clear();
        }
    }

    /// <summary>
    /// Largest Euclidean vertex offset in <paramref name="deltas"/> (0 when all zero).
    /// </summary>
    internal static float MaxDeltaLength(ReadOnlySpan<Vector4> deltas)
    {
        float maxSq = 0f;
        for (int i = 0; i < deltas.Length; i++)
        {
            var d = deltas[i];
            float sq = d.X * d.X + d.Y * d.Y + d.Z * d.Z;
            if (sq > maxSq) maxSq = sq;
        }

        return maxSq > 0f ? MathF.Sqrt(maxSq) : 0f;
    }

    /// <summary>
    /// The body's part: on the shared skeleton, in the body material, with its pick boxes and its shadow and file levels.
    /// </summary>
    void AddBody(CharacterAsset asset, CharacterAppearance c, LoadedMesh body, string bodyPath, GameRecord? effectiveHair)
    {
        string label = BodyLabelCache.TryGetValue(bodyPath, out var cachedLabel)
            ? cachedLabel
            : BodyLabelCache.GetOrAdd(bodyPath, static p => "body " + Path.GetFileName(p));
        asset.Parts.Add(new AssetPart
        {
            Label = label,
            Mesh = body.Gpu,
            Shared = true,
            Material = BodyMaterial(c, effectiveHair),
            BoundsCentre = body.Centre,
            BoundsRadius = body.Radius,
            PickBoxes = body.PickBoxes ?? [],
            Morphed = asset.MorphBase != 0,
            ShadowDistances = body.ShadowDistances,
            ShadowFirst = body.ShadowFirst,
            IsBody = true,
            FileDistances = body.FileDistances,
            FileFirst = body.FileFirst,
            FileRadius = body.FileRadius,
        });
    }

    /// <summary>
    /// A headless body's neck, and a cut-off head's, is closed by a cap made from the body (NeckCap), in the race's wound look.
    /// </summary>
    void AddNeckCap(CharacterAsset asset, CharacterAppearance c, LoadedMesh body, string bodyPath, SkeletonRig rig)
    {
        if (!(c.Headless || c.HeadOnly) || NeckCapMesh(bodyPath, body, rig.BoneCount, c.HeadOnly) is not { } cap) return;
        asset.Parts.Add(new AssetPart
        {
            Label = $"neck cap {Path.GetFileName(bodyPath)}",
            Mesh = cap.Gpu,
            Shared = true,
            Material = WoundMaterial(c),
            BoundsCentre = cap.Centre,
            BoundsRadius = cap.Radius,
            Morphed = asset.MorphBase != 0,
        });
    }

    /// <summary>
    /// The worn and attached items' parts in the look's order (plus any hat-hidden hair restored by <see cref="HairFit"/>); a part whose mesh is
    /// missing or has no parts is left out.
    /// </summary>
    void AddItemParts(CharacterAsset asset, CharacterAppearance c, SkeletonRig rig, bool close, HairFit.Decision hairDecision)
    {
        var partLimbs = LimbHideOf(c, rig);
        foreach (var part in c.Parts)
            AddItemPart(asset, c, rig, partLimbs, part, close, hairDecision.Fit is { } hf && part.Record == c.Hair ? hf : null);

        if (hairDecision.RestoredPart is { } restored && hairDecision.Fit is { } restoredFit)
            AddItemPart(asset, c, rig, partLimbs, restored, close, restoredFit);
    }

    /// <summary>
    /// Adds one worn or attached item part to <paramref name="asset"/>, using a fitted hair or armour mesh when applicable.
    /// </summary>
    void AddItemPart(CharacterAsset asset, CharacterAppearance c, SkeletonRig rig, LimbHide? partLimbs, CharacterPart part, bool close,
        HairFit.Spec? hairFit)
    {
        var path = FindMesh(part.Mesh);
        if (path is null)
        {
            WarnMissingPart(part);
            return;
        }

        bool shared = part.Mode == AttachMode.SharedSkeleton;
        var limbs = shared ? partLimbs : null;

        // An animal's fur is a shell over the whole body (5.5k triangles on the bonedog, more than its body), not a few hair cards: it takes the
        // rule's own distances.
        LoadedMesh? loaded;
        if (hairFit is not null)
        {
            loaded = FittedHairMesh(path, shared ? rig.BoneCount : null, PartLodScale(c, part), limbs, close, shared, hairFit);
        }
        else
        {
            var sway = PackSways(c, part) ? PackBake(rig) : null;
            var armourFit = ArmourClipFix.ForPart(c, part, FindMesh, PartMapPath(c), ArmBones);
            var fit = armourFit is not null ? new MeshEdits(armourFit) : null;
            loaded = fit is not null
                ? FittedMesh(path, shared ? rig.BoneCount : null, PartLodScale(c, part), limbs, close, shared, sway, fit)
                : Mesh(path, shared ? rig.BoneCount : null, PartLodScale(c, part), limbs: limbs, close: close, worn: shared, sway: sway);
        }

        if (loaded is null || loaded.Gpu.Parts.Count == 0) return;
        var material = Surfaced(MarkGear(MarkScabbard(ItemMaterial(c, part, path, loaded), part), c, part, loaded), c, part, path);
        if (hairFit is not null && material.Shading == CharacterShaders.ShadeHair) material.HairAo = true;
        var ap = new AssetPart
        {
            Label = $"{part.Record.Type} '{part.Record.Name}' .{part.Field}",
            Mesh = loaded.Gpu,
            Shared = shared,
            Material = material,
            BoundsCentre = loaded.Centre,
            BoundsRadius = loaded.Radius,
            Showing = new PartShowing(part.Shown, part.ShownShots, IsWeapon: part.Slot == AttachSlot.Weapon),
            Slot = part.Slot,
            Muzzle = part is { Field: "live ammo", ShownShots: 1, Shown: WeaponShown.RangedDrawn },
            HideSide = part.HideSide,
            PickBoxes = loaded.PickBoxes ?? [],
            FileDistances = loaded.FileDistances,
            FileFirst = loaded.FileFirst,
            FileRadius = loaded.FileRadius,
        };
        if (!shared) AttachToBone(asset, ap, c, part, rig, partLimbs);
        else if (loaded.Sway is { } mass) AddPackSway(asset, ap, mass);
        asset.Parts.Add(ap);
    }

    /// <summary>
    /// Approximates expanded bind-space pick boxes and bounding radii of <paramref name="asset"/>'s shared-skeleton parts under
    /// <paramref name="bulges"/>, keeping mouse picking, IK foot height, gear sway colliders and water capsules tracking the GPU-deformed mesh.
    /// </summary>
    static void ExpandBulgedBounds(CharacterAsset asset, BulgeSequence bulges)
    {
        float maxGrowth = 0f;
        foreach (var part in asset.Parts)
        {
            if (!part.Shared) continue;

            float partGrowth = 0f;
            if (part.PickBoxes.Length > 0)
            {
                var expanded = CharacterBulgeArena.ExpandPickBoxes(part.PickBoxes, bulges);
                for (int i = 0; i < expanded.Length; i++)
                {
                    var growLo = Vector3.Max(Vector3.Zero, part.PickBoxes[i].Min - expanded[i].Min);
                    var growHi = Vector3.Max(Vector3.Zero, expanded[i].Max - part.PickBoxes[i].Max);
                    partGrowth = MathF.Max(partGrowth, MathF.Max(growLo.Length(), growHi.Length()));
                }

                part.PickBoxes = expanded;
            }

            if (partGrowth > 0f)
            {
                part.BoundsRadius += partGrowth;
                maxGrowth = MathF.Max(maxGrowth, partGrowth);
            }
        }

        if (maxGrowth > 0f) asset.Radius += maxGrowth;
    }

    /// <summary>
    /// A person's backpack (a worn mesh in the backpack slot) is baked to swing; an animal's bags are not.
    /// </summary>
    static bool PackSways(CharacterAppearance c, CharacterPart part) =>
        part.Mode == AttachMode.SharedSkeleton && part.Slot == AttachSlot.Backpack && c.Animal is null;

    /// <summary>
    /// Where a backpack's straps end and its hanging mass begins on <paramref name="rig"/> (<see cref="GearSway.Bake"/>), from its binding pose:
    /// the straps lie in front of the shoulders' line (the clavicles' Z; 0.2 units before it nothing moves), the mass behind the wearer's back
    /// (0.9 units behind that line: the human bodies' backs are 0.75 to 1.2 behind it at the shoulder blades, Verified on human_male.mesh and
    /// human_female.mesh), and nothing lies on the wearer 1.2 units above the neck's base. Null for a rig without those bones, or too large for the
    /// palette to hold twice.
    /// </summary>
    static GearSway.Bake? PackBake(SkeletonRig rig)
    {
        if (rig.BoneCount > 128 || rig.Handle("Bip01 L Clavicle") is not int left || rig.Handle("Bip01 R Clavicle") is not int right
            || rig.Handle("Bip01 Neck") is not int neck)
        {
            return null;
        }
        float shoulders = (rig.BindPosition[left].Z + rig.BindPosition[right].Z) / 2;
        return new GearSway.Bake(rig.BoneCount, shoulders + 0.2f, shoulders - 0.9f, rig.BindPosition[neck].Y + 1.2f);
    }

    /// <summary>
    /// Gives the asset the sway point of a baked backpack and the doubled palette its hanging vertices are skinned to
    /// (<see cref="CharacterAsset.SwayPalette"/>). One swing serves every baked part: a second one's vertices follow the first's point.
    /// </summary>
    static void AddPackSway(CharacterAsset asset, AssetPart ap, GearSway.Mass mass)
    {
        asset.SwayPalette = true;
        if (asset.Sways.Any(w => w.Skinned)) return;
        asset.Sways.Add(new SwayPoint("backpack", mass.Bone, Matrix4x4.Identity)
            { Skinned = true, Pivot = mass.Pivot, Lever = GearSway.Pendulum(mass.Lever, ap.BoundsRadius), Radius = ap.BoundsRadius });
    }

    /// <summary>
    /// Mode 0: attachObjectToBone at the attachment point, or held by a bone at a binding-pose placement (<see cref="CharacterPart.BindPose"/>); a
    /// bone the skeleton lacks falls back to the root. <paramref name="limbs"/>: the body's limbs by bone, which tell a part on the head
    /// (<see cref="AssetPart.OnHead"/>).
    /// </summary>
    static void AttachToBone(CharacterAsset asset, AssetPart ap, CharacterAppearance c, CharacterPart part, SkeletonRig rig, LimbHide? limbs)
    {
        if (part.BindPose is { } held)
        {
            HoldAtBindPose(asset, ap, rig, held.Bone, held.Pose);
            return;
        }

        var point = part.Point is { } pn && c.AttachmentPoints.TryGetValue(pn, out var a) ? a : null;
        int bone = point is null ? -1 : rig.Handle(point.Bone) ?? -1;
        if (bone < 0) bone = RootBone(rig);
        ap.Bone = bone;
        ap.InHands = part.Point == "hands";
        ap.OnHead = limbs is not null && (uint)bone < (uint)limbs.LimbOfBone.Length && limbs.LimbOfBone[bone] == HeadLimb;
        if (point is not null)
            ap.Offset = Matrix4x4.CreateFromQuaternion(point.Rotation) * Matrix4x4.CreateTranslation(point.Position + part.PointOffset);
        if (part.Local is { } local) ap.Offset = local * ap.Offset;
        ap.AttachIndex = asset.AttachCount++;
        if (point is not null && part.Slot == AttachSlot.Weapon && part.Point != "hands") AddSway(asset, ap, part, bone);
    }

    /// <summary>
    /// A part held by <paramref name="boneName"/> (the root when the skeleton lacks it) where <paramref name="pose"/> puts it in the binding pose: its
    /// offset is that placement in the bone's binding frame, its position undoing the bone's Y scale that <see cref="SkeletonRig.TagTransform"/>
    /// applies (a carried light, posed per axis by the bone transform, undoes the scale per axis instead: <see cref="AddLights"/>).
    /// </summary>
    static void HoldAtBindPose(CharacterAsset asset, AssetPart ap, SkeletonRig rig, string boneName, Matrix4x4 pose)
    {
        int bone = rig.Handle(boneName) ?? RootBone(rig);
        var toBone = Matrix4x4.CreateTranslation(-rig.BindPosition[bone]) * Matrix4x4.CreateFromQuaternion(rig.BindRotationInverse[bone]);
        var offset = pose * toBone;
        offset.Translation /= rig.BindScale[bone].Y;

        ap.Bone = bone;
        ap.Offset = offset;
        ap.AttachIndex = asset.AttachCount++;
    }

    /// <summary>
    /// The skeleton's root bone, where a part on a missing bone goes.
    /// </summary>
    static int RootBone(SkeletonRig rig) => rig.Skeleton.Bones.FirstOrDefault(b => b.Parent is null)?.Handle ?? 0;

    /// <summary>
    /// Puts a part hanging at a weapon point into its point's sway group (<see cref="CharacterAsset.Sways"/>), the group's lever going to its largest
    /// part's centre.
    /// </summary>
    static void AddSway(CharacterAsset asset, AssetPart ap, CharacterPart part, int bone)
    {
        ap.SwayLocal = part.Local ?? Matrix4x4.Identity;
        ap.SwayPoint = ap.Offset;
        if (part.Local is { } local && Matrix4x4.Invert(local, out var undo)) ap.SwayPoint = undo * ap.Offset;
        int g = asset.Sways.FindIndex(w => w.Name == part.Point);
        if (g < 0)
        {
            g = asset.Sways.Count;
            asset.Sways.Add(new SwayPoint(part.Point!, bone, ap.SwayPoint));
        }
        ap.SwayGroup = g;
        var sway = asset.Sways[g];
        if (ap.BoundsRadius <= sway.Radius) return;

        // The group's gear is its largest part: its centre and radius; where it hangs from comes once the look is whole (HangSways).
        var centre = Vector3.Transform(ap.BoundsCentre, ap.SwayLocal);
        (sway.Centre, sway.Radius) = (centre, ap.BoundsRadius);
        float length = centre.Length();
        sway.Pivot = Vector3.Zero;
        sway.Lever = GearSway.Pendulum(centre, sway.Radius);

        // The gear's span along its long axis (through the point and its centre), and its half thickness: the least side of its own box (a blade
        // lies flat on the wearer).
        if (length > 1e-4f) (sway.SpanFrom, sway.SpanTo) = (centre * ((length - sway.Radius) / length), centre * ((length + sway.Radius) / length));
        (sway.Thickness, sway.Side) = (0.1f, Vector3.Zero);
        foreach (var box in ap.PickBoxes)
        {
            // The box's least side is the gear's thickness, its middle one its width: the edges stand half of it from the span, along that side's
            // axis as the part is placed.
            var size = box.Max - box.Min;
            float thin = MathF.Min(size.X, MathF.Min(size.Y, size.Z)), longest = MathF.Max(size.X, MathF.Max(size.Y, size.Z));
            var across = size.X != thin && size.X != longest ? Vector3.UnitX : size.Y != thin && size.Y != longest ? Vector3.UnitY : Vector3.UnitZ;
            float width = Vector3.Dot(size, across);
            sway.Thickness = Math.Clamp(thin / 2, 0.05f, 0.5f);
            sway.Side = Vector3.TransformNormal(across, ap.SwayLocal) * (width / 2);
        }
    }

    /// <summary>
    /// The gear of a sway point passing within this of a shoulder joint hangs from that shoulder (world units).
    /// </summary>
    const float ShoulderReach = 2.5f;

    /// <summary>
    /// Where each bone-attached sway point's gear hangs from, its pivot: where it lies against the wearer, not the point it is placed by (a
    /// weapon's grip, which a hip point holds out in front of the hip: turned about it, the sheath left the belt). It is the place on the gear's
    /// long axis, over the gear's length, nearest the bone the point is on (the belt, for a hip point) or, for gear that passes a shoulder joint
    /// within <see cref="ShoulderReach"/> (a weapon across the back), nearest that shoulder: hung from the middle of the back, a blade the hips
    /// pushed out turned its upper end into the shoulder. In the binding pose with the look's shape.
    /// </summary>
    static void HangSways(CharacterAsset asset, SkeletonRig rig)
    {
        if (asset.Sways.All(s => s.Skinned)) return;
        var scratch = rig.Rent();
        scratch.PoseDerived(asset.Shape, []);
        int[] shoulders = [.. new[] { "Bip01 L UpperArm", "Bip01 R UpperArm" }.Select(rig.Handle).OfType<int>()];
        foreach (var point in asset.Sways)
        {
            float length = point.Centre.Length();
            if (point.Skinned || length <= 1e-4f || !Matrix4x4.Invert(scratch.TagTransform(point.Bone, point.Offset), out var toPoint)) continue;
            var axis = point.Centre / length;
            float low = Math.Min(0, length - point.Radius), high = length + point.Radius;
            var target = Vector3.Transform(scratch.DerivedPosition[point.Bone], toPoint);
            float nearest = ShoulderReach;
            foreach (int shoulder in shoulders)
            {
                var at = Vector3.Transform(scratch.DerivedPosition[shoulder], toPoint);
                float away = (at - axis * Math.Clamp(Vector3.Dot(at, axis), low, high)).Length();
                if (away < nearest) (nearest, target) = (away, at);
            }
            point.Pivot = axis * Math.Clamp(Vector3.Dot(target, axis), low, high);
            point.Lever = GearSway.Pendulum(point.Centre - point.Pivot, point.Radius);
        }
        rig.Return(scratch);
    }

    /// <summary>
    /// The limbs hanging gear is kept out of (<see cref="CharacterAsset.SwayColliders"/>), from the body's own boxes (<see cref="PickBox"/>: its
    /// vertices by their main bone, in the binding pose): a thigh and a calf are capsules from their joint to the next, as thick as their box
    /// across; the pelvis is one across the hips, as thick as its box is deep. Then each bone-attached sway point's clearance in the binding pose
    /// (<see cref="SwayPoint.RestClearance"/>): gear placed touching a limb stays so.
    /// </summary>
    static void AddSwayColliders(CharacterAsset asset, SkeletonRig rig)
    {
        if (asset.Animal || asset.Sways.All(s => s.Skinned) || asset.Parts.Find(p => p.IsBody) is not { } body) return;
        var limbs = new List<SwayCollider>();
        Vector3? Size(int bone, out Vector3 centre)
        {
            centre = default;
            foreach (var box in body.PickBoxes)
            {
                if (box.Bone != bone) continue;
                centre = (box.Min + box.Max) / 2;
                return box.Max - box.Min;
            }
            return null;
        }
        void Limb(string bone, string next)
        {
            if (rig.Handle(bone) is not int h || rig.Handle(next) is not int n || Size(h, out _) is not { } size) return;
            // Across the limb: the mean of its box's two smaller sides; a limb's box also holds the skin stretched to its joints.
            float across = (size.X + size.Y + size.Z - MathF.Max(size.X, MathF.Max(size.Y, size.Z))) / 2;
            limbs.Add(new SwayCollider(h, rig.BindPosition[h], rig.BindPosition[n], across / 2 * 0.85f + 0.1f));
        }
        if (rig.Handle("Bip01 Pelvis") is int pelvis && Size(pelvis, out var middle) is { } hips)
        {
            float radius = MathF.Min(hips.Y, hips.Z) / 2 * 0.9f, half = MathF.Max(hips.X / 2 - radius, 0);
            limbs.Add(new SwayCollider(pelvis, middle - Vector3.UnitX * half, middle + Vector3.UnitX * half, radius));
        }
        Limb("Bip01 L Thigh", "Bip01 L Calf");
        Limb("Bip01 R Thigh", "Bip01 R Calf");
        Limb("Bip01 L Calf", "Bip01 L Foot");
        Limb("Bip01 R Calf", "Bip01 R Foot");
        if (limbs.Count == 0) return;
        asset.SwayColliders = [.. limbs];

        var scratch = rig.Rent();
        var skin = new Matrix4x4[rig.BoneCount];
        scratch.Pose(asset.Shape, [], skin);
        foreach (var point in asset.Sways)
        {
            if (point.Skinned || point.SpanFrom == point.SpanTo) continue;
            var tag = scratch.TagTransform(point.Bone, point.Offset);
            point.RestClearance = MathF.Min(0, GearSway.Clearance(asset.SwayColliders, skin, point.Bone, Vector3.Transform(point.SpanFrom, tag),
                Vector3.Transform(point.SpanTo, tag), Vector3.TransformNormal(point.Side, tag), point.Thickness));
        }
        rig.Return(scratch);
    }

    /// <summary>
    /// A carried light hangs at its binding-pose position, held relative to its bone (a bone the skeleton lacks: the root).
    /// </summary>
    static void AddLights(CharacterAsset asset, CharacterAppearance c, SkeletonRig rig)
    {
        foreach (var carried in c.Lights)
        {
            int bone = rig.Handle(carried.Bone) ?? RootBone(rig);
            var local = Vector3.Transform(carried.Light.Position - rig.BindPosition[bone], rig.BindRotationInverse[bone]) / rig.BindScale[bone];
            asset.Lamps.Add((bone, Matrix4x4.CreateTranslation(local), asset.AttachCount++, carried.Light));
        }
    }

    /// <summary>
    /// The attach slot of the race's <c>mouth</c> point, where an animal holds a limb (docs/game/character-stats.md "Mouth"): the point's bone,
    /// rotation and position, as a weapon's (the original attaches the limb's entity to that bone with the point's offset). None when the race's
    /// attachment points have no <c>mouth</c> or the skeleton lacks its bone.
    /// </summary>
    static void AddMouth(CharacterAsset asset, CharacterAppearance c, SkeletonRig rig)
    {
        if (!c.AttachmentPoints.TryGetValue("mouth", out var point) || rig.Handle(point.Bone) is not int bone) return;
        var offset = Matrix4x4.CreateFromQuaternion(point.Rotation) * Matrix4x4.CreateTranslation(point.Position);
        asset.Mouth = (bone, offset, asset.AttachCount++);
    }

    #endregion

    #region Materials (CharacterScene.BodyMaterial / PartMaterial)

    /// <summary>
    /// The channel selector of a record's channel number: 1 green, 2 blue, 3 alpha, anything else red.
    /// </summary>
    static Vector4 Channel(int channel) => channel switch { 1 => new(0, 1, 0, 0), 2 => new(0, 0, 1, 0), 3 => new(0, 0, 0, 1), _ => new(1, 0, 0, 0) };

    /// <summary>
    /// A record's file field (<paramref name="field"/>), null when unset or empty.
    /// </summary>
    static string? Tex(GameRecord? r, string field) => r?.GetPath(field) is { Length: > 0 } p ? p : null;

    /// <summary>
    /// A texture by file name from the cache, loaded deferred (streamed in); <paramref name="border"/>: sampled with a transparent border instead of
    /// repeating. Null for no name.
    /// </summary>
    WorldTexture? Texture(string? name, bool border) => name is null ? null : Textures.Get(name, border, deferred: true);

    /// <summary>
    /// A body texture by file (bordered, as the body's own), streamed in like the rest.
    /// </summary>
    public WorldTexture? BodyTexture(string? name) => Texture(name, true);

    /// <summary>
    /// The body blood layer (docs/game/blood-decals.md "On the body and on severed limbs"): the race's blood colour and scales and the splatter map;
    /// none for an animal or a bloodless race.
    /// </summary>
    void BodyBlood(PartMaterial m, CharacterAppearance c)
    {
        if (c.Animal is not null || c.Race.GetFloat("bleed rate", 1) <= 0) return;
        m.Bloody = true;
        m.Colour1 = new Vector4(CharacterAppearance.Rgb(c.Race.GetInt("blood colour", 0x800000) & 0xFFFFFF), 1);
        m.Colour2 = new Vector4(c.Race.GetFloat("blood horizontal", 1), c.Race.GetFloat("blood vertical", 0.15f), 0, 0);
        m.Tex[CharacterShaders.SlotBlood] = Texture("bloody.png", false);
    }

    /// <summary>
    /// The neck cap's look (Meitou decapitation): a wound in the race's <c>blood colour</c> splattered by <c>bloody.png</c> over its planar
    /// coordinates, flesh with a bone at the centre, or for a race with <c>is robot</c> (skeletons; a mod's mechanical race the same way) a metal
    /// socket with the fluid over it (<see cref="CharacterShaders.Wound"/>).
    /// </summary>
    PartMaterial WoundMaterial(CharacterAppearance c)
    {
        var m = new PartMaterial
        {
            Shading = CharacterShaders.ShadeItem,
            Description = $"RACE '{c.Race.Name}' neck wound",
            Wound = true,
            Mechanical = c.Race.GetBool("is robot"),
            Colour1 = new Vector4(CharacterAppearance.Rgb(c.Race.GetInt("blood colour", 0x800000) & 0xFFFFFF), 1),
        };
        m.Tex[CharacterShaders.SlotDiffuse] = Texture("bloody.png", false);
        return m;
    }

    /// <summary>
    /// A person's or animal's body look: the body, head and vest textures, the hair and beard overlays with their channels, the skin tone and hair
    /// colour, the shirt colour from the first dyed vest, the skin switch and the blood layer.
    /// </summary>
    PartMaterial BodyMaterial(CharacterAppearance c, GameRecord? effectiveHair)
    {
        var (colour, allColour) = ShirtColours(c);
        string desc = BodyDescCache.TryGetValue(c.Race.StringId, out var cachedDesc)
            ? cachedDesc
            : BodyDescCache.GetOrAdd(c.Race.StringId, _ => $"RACE '{c.Race.Name}' body");

        string headAlphaField = c.Female ? "head alpha channel female" : "head alpha channel";
        string headChannelField = c.Female ? "head channel female" : "head channel";
        string headTextureField = c.Female ? "head texture female" : "head texture";

        var m = new PartMaterial
        {
            Shading = CharacterShaders.ShadeBody,
            Description = desc,
            SkinTone = c.SkinToneParameter,
            HairColour = c.HairColour,
            HairAlpha = Channel(effectiveHair?.GetInt(headAlphaField, 1) ?? 1),
            HairMult = Channel(effectiveHair?.GetInt(headChannelField) ?? 0),
            BeardAlpha = Channel(c.Beard?.GetInt(headAlphaField, 1) ?? 1),
            ShirtColour = colour is null ? Vector3.One : CharacterAppearance.Rgb(colour.GetInt("color 1")),
            AllShirtColour = allColour is null ? Vector3.One : CharacterAppearance.Rgb(allColour.GetInt("color 1")),
            HasShirtColour = colour is not null,
            // Animals: fur and hide; a robot race (RACE `is robot`, skeletons) is off by default (docs/character-renderer.md "Skin").
            Skin = c.Animal is null,
            Animal = c.Animal is not null,
            Mechanical = c.Race.GetBool("is robot"),
            SkinDefault = CharacterRenderer.SkinByDefault(c.Race),
            Race = c.Race.StringId,
            Tints = c.Tints,
            Decals = c.Decals,
        };

        if (c.BodyTexture is null) WarnUntextured(c);

        BindBodyMaps(m, c, effectiveHair, headTextureField);
        BindDecals(m);
        BindVests(m, c);

        // A robot body's metal share (the character's Metal shine, LookMetalShine) in the sheen's free w: a body has no plate of its own.
        if (m.Mechanical) m.Sheen.W = LookMetalShine.Share(c.Body?.Record);

        BodyBlood(m, c);
        return m;
    }

    /// <summary>
    /// The first dyed vest supplies the shirt colour, with a second choice for the colourise-all option.
    /// </summary>
    static (GameRecord? Colour, GameRecord? All) ShirtColours(CharacterAppearance c)
    {
        // Shirt colour for vest colour masks: the first dyed vest's colour, as its meshes would be (the shader has one; the original's vest
        // colour source is Unknown).
        GameRecord? colour = null;
        GameRecord? allColour = null;
        for (int i = 0; i < c.BodyLayers.Count && i < 3; i++)
        {
            var layer = c.BodyLayers[i];
            if (layer.Colour is null) continue;
            allColour ??= layer.Colour;
            if (colour is null && (layer.ForceDye || !ItemColours.HasDontColorise(layer.Record))) colour = layer.Colour;
        }

        return (colour, allColour);
    }

    /// <summary>
    /// Bind the two UV regions independently. Each keeps its original mask for vanilla skin colour and for in-place wildcard layouts.
    /// </summary>
    void BindBodyMaps(PartMaterial m, CharacterAppearance c, GameRecord? effectiveHair, string headTextureField)
    {
        // Animal meshes put the mirrored half of the body at u 1..2 (goat, bull, beak thing: Observed, the meshes' texture coordinates), so their
        // textures repeat; a person's body texture has the transparent border (the head sits beside it at v -1..0). That Kenshi repeats them is an
        // engine reading (the animal material was not read).
        bool bodyBorder = c.Animal is null;
        string? headDiffuse = Tex(c.Head, "texture map");
        string? headMask = Tex(c.Head, "mask map");
        m.Tex[CharacterShaders.SlotDiffuse] = Texture(c.BodyTexture, bodyBorder);
        m.Tex[CharacterShaders.SlotNormal] = Texture(c.BodyNormal, bodyBorder);
        m.Tex[CharacterShaders.SlotHeadDiffuse] = Texture(headDiffuse, true);
        m.Tex[CharacterShaders.SlotHeadNormal] = Texture(Tex(c.Head, "normal map"), true);
        m.Tex[CharacterShaders.SlotHairOverlay] = Texture(Tex(effectiveHair, headTextureField), true);
        m.Tex[CharacterShaders.SlotBeardOverlay] = Texture(Tex(c.Beard, headTextureField), true);

        var race = PbrMaterialMode.Resolve(c.Race);

        // A race without a body mask takes its skin tone all over, and a head without one is also lit all over by its green (Verified:
        // character.material's maskMap and headMask are white.dds until one is set; #4929). One whose masks are a wildcard layout gets none, as white
        // there would be metal, nor does a code mod's body, whose missing mask means no tone.
        string? noMask = bodyBorder && !race.Channels.HasWildcard ? "white.dds" : null;
        m.Tex[CharacterShaders.SlotBodyMask] = Texture(c.BodyMask ?? (c.ModBody ? null : noMask), true);
        m.Tex[CharacterShaders.SlotHeadMask] = Texture(headMask ?? (c.Head is null ? null : noMask), true);

        bool explicitMask = race.ExplicitFcs && race.Channels.HasWildcard;
        var body = CharacterMaps(race, c.BodyTexture, explicitMask ? c.BodyMask : null);
        var head = CharacterMaps(race, headDiffuse, explicitMask ? headMask : null);

        BindPbr(m, body, bodyBorder);
        m.Swizzled = !body.Spec.IsPbr;
        m.HeadPbr = head.Spec;
        m.Tex[CharacterShaders.SlotHeadOrm] = Texture(head.Mask, true);
        m.Tex[CharacterShaders.SlotHeadEmissive] = Texture(head.Emissive, true);
    }

    /// <summary>
    /// The code mods' images over the skin (<see cref="PartMaterial.Decals"/>): their files, bordered as the body's own textures, streamed in like the
    /// rest.
    /// </summary>
    void BindDecals(PartMaterial m)
    {
        for (int i = 0; i < m.Decals.Count && i < m.DecalTex.Length; i++) m.DecalTex[i] = Texture(m.Decals[i].Texture, true);
    }

    /// <summary>
    /// A vest shares its colour slot with a wildcard mask, independently of the race and the other layers.
    /// </summary>
    void BindVests(PartMaterial m, CharacterAppearance c)
    {
        for (int i = 0; i < c.BodyLayers.Count && i < 3; i++)
        {
            var layer = c.BodyLayers[i];
            var pbr = PbrMaterialMode.Resolve(layer.Record);
            var binding = CharacterMaps(pbr, layer.Diffuse, layer.ColourMap);
            string? mask = binding.Spec.Channels.HasWildcard ? binding.Mask : layer.ColourMap;

            m.Tex[CharacterShaders.SlotVest + 3 * i] = Texture(layer.Diffuse, true);
            m.Tex[CharacterShaders.SlotVest + 3 * i + 1] = Texture(layer.Normal, true);
            m.Tex[CharacterShaders.SlotVest + 3 * i + 2] = Texture(mask, true);
            m.VestCount = i + 1;
            m.VestColoured[i] = layer.Colour is not null && (mask is not null || binding.Spec.Channels.HasWildcard);
            m.VestExempt[i] = !layer.ForceDye && ItemColours.HasDontColorise(layer.Record);
            m.VestPbr[i] = binding.Spec;
            m.Sheen[i] = ClothSheen(layer.Record);
        }
    }

    /// <summary>
    /// Says once per item and mesh field that the file it names is not in the install, so the item is not drawn though it still hides what lies
    /// under it, and which mods define or change it: a mod that repeats another's item keeps the old file name after that mod renames the file.
    /// </summary>
    void WarnMissingPart(CharacterPart part)
    {
        if (!_missingParts.Add((part.Record.StringId, part.Field))) return;

        WarningLines.Add(Messages,
            $"'{part.Record.Name}' {part.Record.StringId} is not drawn: its {part.Field} file {part.Mesh} is not found{FromMods(part.Record)}");
    }

    /// <summary>
    /// The mods that define or change <paramref name="record"/>, in brackets for the end of a log line; empty when none is known.
    /// </summary>
    string FromMods(GameRecord record)
    {
        string mods = string.Join(", ", _db.ModsOf(record));
        return mods.Length > 0 ? $" (from, in load order: {mods})" : "";
    }

    /// <summary>
    /// Says once per race that it names no body texture, so its bodies are drawn plain white, and which mods define or change it: a mod that
    /// repeats another's race with the field empty takes the texture away.
    /// </summary>
    void WarnUntextured(CharacterAppearance c)
    {
        if (!_untexturedRaces.Add(c.Race.StringId)) return;

        WarningLines.Add(Messages, $"race '{c.Race.Name}' {c.Race.StringId} has no body texture{FromMods(c.Race)}: drawn white");
    }

    /// <summary>
    /// How much of a sheen a worn item takes: there is no cloth mask, so the item's own class decides, ARMOUR <c>material type</c>
    /// (docs/game/economy.md): CLOTH all, LEATHER a third (a broad gloss more than a sheen), CHAIN and METAL_PLATE none, as anything that is not
    /// ARMOUR. The shader leaves out what the colour map marks as metal.
    /// </summary>
    static float ClothSheen(GameRecord item) =>
        item.Type != FcsRecordType.Armour ? 0 : item.GetInt("material type") switch { 0 => 1, 1 => 0.35f, _ => 0 };

    /// <summary>
    /// An ARMOUR's own <c>metalness</c> float (a Meitou field, no vanilla record has it): how much of its bare-metal parts is metal, 0 to 1; -1
    /// for none, which leaves it to the estimate (docs/character-renderer.md "Metal").
    /// </summary>
    static float OwnMetalness(GameRecord item) =>
        item.Type == FcsRecordType.Armour && item.GetFloat("metalness", -1) is >= 0 and var v ? Math.Min(v, 1) : -1;

    /// <summary>
    /// A weapon's <c>sheath</c> mesh, or its sheathed <c>mesh</c> when the record has a <c>sheath</c> (that mesh is the weapon in its scabbard).
    /// </summary>
    static bool IsScabbard(CharacterPart part) =>
        part.Slot == AttachSlot.Weapon
        && part.Mode != AttachMode.SharedSkeleton
        && (part.Field == "sheath" || part.Field.StartsWith("mesh", StringComparison.Ordinal) && part.Record.GetPath("sheath").Length > 0);

    /// <summary>
    /// <paramref name="m"/> with the code mods' character surface hook its part takes (<see cref="CharacterSurfaceHooks.Apply"/>).
    /// </summary>
    static PartMaterial Surfaced(PartMaterial m, CharacterAppearance c, CharacterPart part, string path)
    {
        CharacterSurfaceHooks.Apply(m, c, part, path);
        return m;
    }

    /// <summary>
    /// Marks a weapon's scabbard (<see cref="PartMaterial.Scabbard"/>).
    /// </summary>
    static PartMaterial MarkScabbard(PartMaterial m, CharacterPart part)
    {
        m.Scabbard = IsScabbard(part);
        return m;
    }

    /// <summary>
    /// Opts the part into the gear blood (<see cref="CharacterShaders.GearBloody"/>): a worn item of a bleeding person's, a melee weapon's drawn
    /// blade or bare item. The weapon's blade is the mesh's long axis, towards the end farther from the mesh origin (the hand's grip), whose extent
    /// the picking box gives (<see cref="PartMaterial.BladeAxis"/>).
    /// </summary>
    PartMaterial MarkGear(PartMaterial m, CharacterAppearance c, CharacterPart part, LoadedMesh loaded)
    {
        if (m.Shading != CharacterShaders.ShadeItem || m.Bloody || m.Wound) return m;

        var item = part.Record;
        if (part.Mode == AttachMode.SharedSkeleton)
        {
            if (c.Animal is not null || item.Type is FcsRecordType.LimbReplacement || c.Race.GetFloat("bleed rate", 1) <= 0)
                return m;

            m.GearColour = CharacterAppearance.Rgb(c.Race.GetInt("blood colour", 0x800000) & 0xFFFFFF);
            m.GearScale = new Vector2(c.Race.GetFloat("blood horizontal", 1), c.Race.GetFloat("blood vertical", 0.15f));
        }
        else if (!MarkBlade(m, part, loaded))
        {
            return m;
        }

        m.GearBlood = true;
        m.Tex[CharacterShaders.SlotBlood] = Texture("bloody.png", false);
        return m;
    }

    /// <summary>
    /// A held melee weapon's blade for the gear blood (<see cref="MarkGear"/>): false for anything else (a scabbard, a ranged weapon, no picking
    /// box, a mesh too short).
    /// </summary>
    static bool MarkBlade(PartMaterial m, CharacterPart part, LoadedMesh loaded)
    {
        var item = part.Record;
        if (part.Slot != AttachSlot.Weapon || item.Type != FcsRecordType.Weapon || m.Scabbard || loaded.PickBoxes is not { Length: > 0 } boxes)
            return false;
        if (part.Field is not ("bare sword" or "mesh" or "mesh female")) return false;

        var min = boxes.Aggregate(new Vector3(float.MaxValue), (a, b) => Vector3.Min(a, b.Min));
        var max = boxes.Aggregate(new Vector3(float.MinValue), (a, b) => Vector3.Max(a, b.Max));
        var size = max - min;
        int axis = size.X >= size.Y && size.X >= size.Z ? 0
            : size.Y >= size.Z ? 1
            : 2;
        float lo = min[axis];
        float hi = max[axis];
        float sign = hi >= -lo ? 1 : -1;
        if (sign < 0) (lo, hi) = (-hi, -lo);
        if (hi - lo < 1e-4f) return false;

        m.BladeAxis = axis == 0 ? new Vector3(sign, 0, 0)
            : axis == 1 ? new Vector3(0, sign, 0)
            : new Vector3(0, 0, sign);
        (m.BladeLow, m.BladeScale, m.SplatScale) = (lo, 1 / (hi - lo), 5 / (hi - lo));
        return true;
    }

    /// <summary>
    /// A worn or attached item's look: hair for an attachment, else its material record (<see cref="ClothingSpec"/>), a stump's body material, a
    /// generated loadout's weapon model, or the resolver's candidate for the mesh's material.
    /// </summary>
    PartMaterial ItemMaterial(CharacterAppearance c, CharacterPart part, string path, LoadedMesh loaded)
    {
        var item = part.Record;
        string f = c.Female ? " female" : "";
        var m = new PartMaterial();
        if (item.Type == FcsRecordType.Attachment && part.BindPose is null) return HairMaterial(m, c, item, f);

        m.Shading = CharacterShaders.ShadeItem;
        bool worn = part.Mode == AttachMode.SharedSkeleton;
        m.Worn = worn;
        if (worn) m.Sheen.X = ClothSheen(item);

        // Chain and plate are estimated as metal, and so is any armour with a metalness of its own.
        float ownMetal = OwnMetalness(item);
        m.ArmourMetal = worn && item.Type == FcsRecordType.Armour && (item.GetInt("material type") >= 2 || ownMetal >= 0);
        m.Sheen.W = m.ArmourMetal ? ownMetal : -1;
        m.LimbMetal = item.Type == FcsRecordType.LimbReplacement;

        // A lantern's meshes (a Garru Backpack's pole and lamp) wear their attachment's material, not their bag's clothing material.
        var spec = part.BindPose is null ? ClothingSpec(c, part, item) : part.Material;
        if (spec is not null) return SpecMaterial(m, part, item, spec, worn);

        // A limb replacement without a material (the races' stumps, mesh material "default") wears the body's own material: its textures and skin
        // tone (AppearanceBase::setupItemMaterial, FUN_140536210: no material record and type 111 sets the appearance's body material). Prosthetics
        // have one.
        if (item.Type == FcsRecordType.LimbReplacement) return StumpMaterial(c, item);

        // A weapon of a generated loadout: its manufacturer's model.
        if (part.Material is { Type: FcsRecordType.MaterialSpecsWeapon } model && Tex(model, "texture map") is { } modelTexture)
        {
            var pbr = ItemPbr(PbrMaterialMode.Resolve(model), item);
            m.Description = $"MATERIAL_SPECS_WEAPON '{model.Name}' (loadout model)";
            BindItemMaps(m, pbr, modelTexture, Tex(model, "normal map"), Tex(model, "metalness map"), model.GetFloat("specular mult", 1f));
            return m;
        }

        // Weapons and anything else: the resolver (weapon models of the manufacturers, own textures, script material).
        BindCandidate(m, item, path, loaded, icon: false);
        return m;
    }

    /// <summary>
    /// Hair and beards: brightness and alpha are channels of the diffuse texture.
    /// </summary>
    PartMaterial HairMaterial(PartMaterial m, CharacterAppearance c, GameRecord item, string f)
    {
        m.Shading = CharacterShaders.ShadeHair;
        m.Strands = c.Animal is null;
        m.GlossMult = item.GetFloat("specular");
        m.MipmapBias = item.GetFloat("mipmap bias");
        string? diffuse = Tex(item, "texture map" + f) ?? Tex(item, "texture map");
        m.Description = $"hair texture {Path.GetFileName(diffuse ?? "-")}";
        m.Tex[CharacterShaders.SlotDiffuse] = Texture(diffuse, false);
        m.DiffuseChannel = Channel(item.GetInt("hair diffuse channel"));
        m.AlphaChannel = Channel(item.GetInt("hair alpha channel"));
        m.AlphaThreshold = item.GetInt("alpha rejection", 128) / 255f;
        m.HairColour = item == c.Beard ? c.BeardColour ?? c.HairColour : c.HairColour;
        m.DoubleSided = true;
        return m;
    }

    /// <summary>
    /// Clothing: MATERIAL_SPECS_CLOTHING from "material" (female: "material female" if set), likeliest first; a generated loadout's choice
    /// wins. Null: the item has none.
    /// </summary>
    GameRecord? ClothingSpec(CharacterAppearance c, CharacterPart part, GameRecord item)
    {
        var femaleRefs = c.Female ? item.GetReferences("material female") : null;
        bool hasFemale = femaleRefs is { Count: > 0 };
        var refs = hasFemale ? femaleRefs! : item.GetReferences("material");
        GameRecord? spec = null;
        int bestWeight = int.MinValue;
        for (int i = 0; i < refs.Count; i++)
        {
            var r = refs[i];
            if (spec is not null && r.Values.Value0 <= bestWeight) continue;

            if (_db.Find(r.TargetStringId) is { Type: FcsRecordType.MaterialSpecsClothing or FcsRecordType.MaterialSpec or FcsRecordType.MaterialSpecsWeapon } candidate)
            {
                spec = candidate;
                bestWeight = r.Values.Value0;
            }
        }

        // A generated loadout chose the clothing material (from "material"; "material female" still wins for women).
        if (part.Material is { Type: FcsRecordType.MaterialSpecsClothing } chosen && !hasFemale)
            spec = chosen;

        return spec;
    }

    /// <summary>
    /// A material record's textures, dyed in the part's colour (<see cref="CharacterPart.Colour"/>: the instance's, else the wearer's scheme,
    /// none for "dont colorise") when the material has a colour map.
    /// </summary>
    PartMaterial SpecMaterial(PartMaterial m, CharacterPart part, GameRecord item, GameRecord spec, bool worn)
    {
        m.Description = $"{spec.Type} '{spec.Name}'";
        BindClothing(m, item, spec, part.Colour, icon: false);
        m.DyeExempt = m.Dyed && part.DyeEnabled != true && ItemColours.HasDontColorise(item);

        bool emissive = spec.Type == FcsRecordType.MaterialSpec && spec.GetInt("material type") == 4;
        m.Emissive = emissive;
        m.ClipOnNormalAlpha = worn && !emissive && Tex(spec, "normal map") is not null;
        m.DoubleSided = spec.GetInt("material type") == 2;
        SetOpacityMap(m, spec);
        return m;
    }

    /// <summary>
    /// The texture owner's explicit layout takes precedence. The item can specify an override but a stat edit never supplies a mod-wide layout.
    /// </summary>
    static PbrMaterialSpec ItemPbr(PbrMaterialSpec? material, GameRecord item)
    {
        if (material is not { } spec) return PbrMaterialMode.Resolve(item);

        var fields = PbrMaterialMode.Resolve(item, includeModManifest: false);
        if (!spec.ExplicitFcs && fields.ExplicitFcs)
            spec = spec.WithChannels(fields.Channels) with { ExplicitFcs = true, ExplicitVanilla = fields.ExplicitVanilla };

        if (fields.HasEmissiveOverride && (!spec.ExplicitFcs || !spec.HasEmissiveOverride))
            spec = spec with { EmissiveMult = fields.EmissiveMult, HasEmissiveOverride = true };
        if (fields.HasNormalOverride && (!spec.ExplicitFcs || !spec.HasNormalOverride))
            spec = spec with { Normals = fields.Normals, HasNormalOverride = true };

        return spec;
    }

    /// <summary>
    /// The resolver's fallback for a held item or its icon. The chosen source carries both its layout and its override flags.
    /// </summary>
    void BindCandidate(PartMaterial m, GameRecord item, string path, LoadedMesh loaded, bool icon)
    {
        var candidate = loaded.FirstMaterialName is null ? null : _resolver.Candidates(path,
            new OgreSubMesh { MaterialName = loaded.FirstMaterialName }).FirstOrDefault();
        var pbr = ItemPbr(candidate?.Pbr, item);
        m.Description = candidate?.Description ?? "untextured";
        BindItemMaps(m, pbr, candidate?.Diffuse, candidate?.Normal, candidate?.Metal, candidate?.SpecularMult ?? 1f);

        m.Emissive = candidate?.Emissive == true;
        m.ClipOnNormalAlpha = icon && !m.Emissive && candidate?.Normal is not null;
        m.DoubleSided = candidate?.DoubleSided ?? false;
    }

    /// <summary>
    /// Worn clothing and icons share the same mask selection. A MEWA sidecar can supply the dye channel without an FCS colour map.
    /// </summary>
    void BindClothing(PartMaterial m, GameRecord item, GameRecord spec, GameRecord? dye, bool icon)
    {
        var pbr = ItemPbr(PbrMaterialMode.Resolve(spec), item);
        string? colour = Tex(spec, "color map");
        string? metal = Tex(spec, "metalness map");
        string? mask = pbr.Channels.HasWildcard ? colour ?? metal : metal;
        float specular = spec.GetFloat("specular mult", 1f);
        if (icon) m.GlossMult = specular;

        BindItemMaps(m, pbr, Tex(spec, "texture map"), Tex(spec, "normal map"), mask, specular, clothing: true);
        if (dye is null || (!m.PbrChannels.HasWildcard && colour is null)) return;

        if (!m.PbrChannels.HasWildcard) m.Tex[CharacterShaders.SlotColourMap] = Texture(colour, false);
        m.Description += $", dye '{dye.Name}'";
        m.Dyed = true;

        // Worn paint factors belong to the item record (docs/characters.md "Clothing colours"). Icons use the colour's zero alpha.
        m.Colour1 = new Vector4(CharacterAppearance.Rgb(dye.GetInt("color 1")), icon ? 0 : item.GetFloat("paint factor 1"));
        m.Colour2 = new Vector4(CharacterAppearance.Rgb(dye.GetInt("color 2")), icon ? 0 : item.GetFloat("paint factor 2"));
    }

    /// <summary>
    /// Keep a PBR mask separate from the vanilla colour map so the latter can still dye a non-wildcard item.
    /// </summary>
    void BindItemMaps(PartMaterial m, PbrMaterialSpec spec, string? diffuse, string? normal, string? mask, float specular, bool clothing = false)
    {
        m.Tex[CharacterShaders.SlotDiffuse] = Texture(diffuse, false);
        m.Tex[CharacterShaders.SlotNormal] = Texture(normal, false);

        var binding = CharacterMaps(spec, diffuse, mask);
        if (binding.Spec.IsPbr)
        {
            BindPbr(m, binding, false);
            m.GlossMult = specular;
        }
        else if (!clothing) SetMetalMap(m, mask);
    }

    /// <summary>
    /// Skip sidecar searches when the character shaders have no PBR path.
    /// </summary>
    PbrBinding CharacterMaps(PbrMaterialSpec spec, string? diffuse, string? mask = null) =>
        PbrMaterialMode.AnyCharacterPbr ? PbrBinding.Resolve(_assets, spec, diffuse, mask) : new PbrBinding(spec, mask, null);

    /// <summary>
    /// The primary UV region of a body, a held or worn item, or an inventory icon.
    /// </summary>
    void BindPbr(PartMaterial m, PbrBinding binding, bool border)
    {
        m.Pbr = binding.Spec;
        m.Tex[CharacterShaders.SlotOrm] = Texture(binding.Mask, border);
        m.Tex[CharacterShaders.SlotEmissive] = Texture(binding.Emissive, border);
    }

    /// <summary>
    /// A clothing material's opacity map (Meitou's <c>opacity map</c> field) into <see cref="CharacterShaders.SlotOpacity"/>: the item is
    /// see-through (<see cref="PartMaterial.SeeThrough"/>; nothing without one).
    /// </summary>
    void SetOpacityMap(PartMaterial m, GameRecord spec)
    {
        if (spec.Type != FcsRecordType.MaterialSpecsClothing || Tex(spec, OpacityDither.MapField) is not { } map) return;

        m.Tex[CharacterShaders.SlotOpacity] = Texture(map, false);
        m.SeeThrough = true;
    }

    /// <summary>
    /// A stump's material: the body's, described as the stump.
    /// </summary>
    PartMaterial StumpMaterial(CharacterAppearance c, GameRecord item)
    {
        var body = BodyMaterial(c, c.Hair);
        body.Description = $"RACE '{c.Race.Name}' body (stump '{item.Name}')";
        return body;
    }

    /// <summary>
    /// A material's metalness map into <see cref="CharacterShaders.SlotColourMap"/> (<see cref="PartMaterial.MetalMap"/>; nothing without one).
    /// </summary>
    void SetMetalMap(PartMaterial m, string? map)
    {
        if (map is null) return;

        m.Tex[CharacterShaders.SlotColourMap] = Texture(map, false);
        m.MetalMap = true;
    }

    #endregion

    #region Item icons

    /// <summary>
    /// The material record an icon is drawn with (<see cref="ItemIcons.MaterialOf"/>).
    /// </summary>
    public GameRecord? IconMaterialOf(GameRecord item, string materialId) => ItemIcons.MaterialOf(_db, item, materialId);

    /// <summary>
    /// The asset of <paramref name="item"/>'s inventory icon (docs/game/ui-screens.md "Item icons"): its mesh (a weapon's bare blade) unskinned, with
    /// the textures of <paramref name="spec"/>, dyed with <paramref name="dye"/> (a COLOR_DATA; when the spec has a <c>color map</c>) as worn
    /// clothing is. Null when the mesh is missing or unreadable.
    /// </summary>
    public CharacterAsset? BuildIcon(GameRecord item, GameRecord? spec, GameRecord? dye = null)
    {
        string field = ItemIconStyle.MeshOf(item);
        if (field.Length == 0 || FindMesh(field) is not { } path)
        {
            Messages.Add($"icon mesh not found: {field}");
            return null;
        }

        // Only the full level: an icon is drawn once, up close (generating the others is nearly all of a mesh's preparation).
        var loaded = Mesh(path, null, close: true, icon: true);
        if (loaded is null || loaded.Gpu.Parts.Count == 0) return null;
        var m = new PartMaterial { Shading = CharacterShaders.ShadeItem, VertexColoured = loaded.Gpu.Parts[0].HasColours };
        if (spec is not null)
        {
            m.Description = $"icon {spec.Type} '{spec.Name}'";
            BindClothing(m, item, spec, dye is { Type: FcsRecordType.ColorData } ? dye : null, icon: true);
            m.ClipOnNormalAlpha = Tex(spec, "normal map") is not null;
            m.DoubleSided = spec.GetInt("material type") == 2;
            SetOpacityMap(m, spec);
        }
        else BindCandidate(m, item, path, loaded, icon: true);

        var asset = new CharacterAsset { Appearance = null!, Rig = null!, IsIcon = true, AttachCount = 1 };
        asset.Parts.Add(new AssetPart
        {
            Label = $"icon {item.Type} '{item.Name}'",
            Mesh = loaded.Gpu,
            Shared = false,
            Material = m,
            AttachIndex = 0,
            BoundsCentre = loaded.Centre,
            BoundsRadius = loaded.Radius,
        });
        asset.Seal();
        TrackMeshOwners(asset);
        return asset;
    }

    #endregion
}

/// <summary>
/// A point of a character asset that hangs gear (<see cref="CharacterAsset.Sways"/>): its name, bone and offset from the bone; the pivot its gear
/// turns about, in the point's frame (where the gear lies against the wearer); the lever it is stepped with, from the pivot towards the centre of
/// its largest part (<see cref="GearSway.Pendulum"/>), and that part's radius. A <see cref="Skinned"/> one (a backpack) has its pivot and lever
/// in the mesh's space, carried by the bone's skin matrix.
/// </summary>
internal sealed class SwayPoint(string name, int bone, Matrix4x4 offset)
{
    public string Name { get; } = name;
    public int Bone { get; } = bone;
    public Matrix4x4 Offset { get; } = offset;
    public Vector3 Lever;
    public float Radius;
    public bool Skinned;
    public Vector3 Pivot;
    /// <summary>
    /// A bone-attached point's gear: the centre of its largest part, in the point's frame.
    /// </summary>
    public Vector3 Centre;
    /// <summary>
    /// A bone-attached point's gear as the wearer's limbs meet it: its span along its long axis (the point's frame), its half thickness, and its
    /// clearance from the limbs in the binding pose (at most 0).
    /// </summary>
    public Vector3 SpanFrom, SpanTo;
    public float Thickness, RestClearance;
    /// <summary>
    /// From the span to one edge of the gear: half its width, across its flat, in the point's frame.
    /// </summary>
    public Vector3 Side;
}

/// <summary>
/// A limb of the wearer as hanging gear meets it: a capsule from <paramref name="From"/> to <paramref name="To"/> in the binding pose, carried by
/// <paramref name="Bone"/>'s skin matrix.
/// </summary>
internal readonly record struct SwayCollider(int Bone, Vector3 From, Vector3 To, float Radius);
