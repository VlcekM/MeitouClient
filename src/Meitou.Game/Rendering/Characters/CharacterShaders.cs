using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Meitou.Game.Rendering.Frame;

namespace Meitou.Game.Rendering.Characters;

/// <summary>
/// The character programs, native GLSL 450 on the native model's sets (docs/renderer-native.md 3.3; docs/character-renderer.md): set 0's
/// two extra storage buffers hold the frame's bone palettes (binding 6) and the materials of the parts in view (binding 7), and the
/// instances carry the model matrix, the palette's first bone and the material's index as per-instance vertex inputs, so one instanced draw
/// covers every character that shows the same mesh part whatever its textures, skin or hair colour.
/// </summary>
static class CharacterShaders
{
    /// <summary>
    /// The first per-instance input location (the mesh's own inputs, <c>Vertex</c>, are at 0 to 6): four matrix rows, then
    /// <see cref="DataLocation"/>.
    /// </summary>
    public const int InstanceLocation = 7, DataLocation = 11, PreviousLocation = 12;

    /// <summary>
    /// The instance's 16-byte columns from <see cref="InstanceLocation"/> on (the matrix, the data word, last frame's matrix): every character
    /// pass binds all of them, as every pass's body program reads the last one (its w holds the hidden regions).
    /// </summary>
    public const int InstanceRows = 9;
    /// <summary>
    /// The storage buffers of set 0 after the frame's own (the order of the extra list given to <c>NativeFrame.Prepare</c>): the bone palettes, the
    /// materials, the face morph offsets, last frame's palettes (motion pass) and the GPU-baked per-vertex bulge deltas.
    /// </summary>
    public const uint BonesBinding = 6, MaterialsBinding = 7, MorphsBinding = 8, PreviousBonesBinding = 9, BulgeDeltasBinding = 10;

    /// <summary>
    /// High bit of <see cref="CharInstance.MorphBase"/> selecting dense per-vertex deltas in <see cref="BulgeDeltasBinding"/> instead of sparse
    /// face-morph slots in <see cref="MorphsBinding"/>.
    /// </summary>
    public const uint BulgeDeltaBit = 0x80000000u;
    /// <summary>
    /// The texture slots of a material (<c>uint tex[]</c> in the shader, <see cref="TextureSlots"/>): <see cref="Slots"/> used, 16-byte aligned for
    /// std430 (<c>24 × 4 = 96</c> bytes so <c>vec4 shirtColour</c> starts at offset 112 with zero implicit padding).
    /// </summary>
    public const int TextureSlotCount = 24;

    /// <summary>
    /// Material flags (<see cref="CharacterMaterialRecord.Flags"/>): which textures are resident, the normal map's swizzle, the cut-out on the
    /// normal's alpha, the dye and the vest layers' colour maps, worn clothing, textures still streaming in, the Meitou skin, an icon's vertex
    /// colours, blood and the neck cap's wound.
    /// </summary>
    public const uint HasDiffuse = 1 << 0, HasNormal = 1 << 1, NormalSwizzled = 1 << 2, HasHead = 1 << 3, HasHeadNormal = 1 << 4, HasHeadMask = 1 << 5,
        HasBodyMask = 1 << 6, HasHair = 1 << 7, HasBeard = 1 << 8, ClipNormalAlpha = 1 << 9, Dyed = 1 << 10, Vest0Coloured = 1 << 11,
        // 1 << 12 and 1 << 13 are the second and third vest layers' Vest0Coloured.
        Worn = 1 << 14,
        // Textures a part has but that are not resident yet (they stream in): the one giving its cut-out (the part is not drawn until it is), the
        // head's diffuse and normal map (the head's region shows the skin stand-in and a flat normal, not the body texture's transparent border).
        AlphaPending = 1 << 15, HeadPending = 1 << 16, HeadNormalPending = 1 << 17,
        // Skin that scatters light (the Meitou skin switch, docs/character-renderer.md "Skin"): a person's body, not a robot's.
        Skin = 1 << 18,
        // An icon whose mesh has vertex colours (the game's RTTIcons_Coloured): they multiply the albedo.
        VertexColoured = 1 << 19,
        // Fitted hair interior shadowing AO (HairFit): shares bit 19 on ShadeHair (VertexColoured is ShadeItem icons only).
        HairAo = VertexColoured,
        // Blood on the surface (character.hlsl "Bloodyness"): per-part blood amount from the instance, docs/game/blood-decals.md "On the body".
        Bloody = 1 << 20,
        // An EMISSIVE item material (MATERIAL_SPEC material type 4): albedo * (1 - normal map alpha) * 3.2 added after lighting (docs/formats/lights.md).
        Emissive = 1 << 21,
        // A headless body's neck cap (NeckCap, Meitou decapitation): the wound; with Mechanical, a robot race's metal socket.
        Wound = 1 << 22, Mechanical = 1 << 23,
        // A person's hair or beard (not an animal's fur): strand highlights (the chars2 switch, CharacterSurface).
        Strands = 1 << 24,
        // An animal's body (creature.hlsl, not character.hlsl): shares bit 24 on ShadeBody (Strands is ShadeHair only).
        Animal = Strands,
        // A weapon's scabbard (CharacterContent.IsScabbard): its colour says nothing about metal.
        Scabbard = 1 << 25,
        // A held item whose material names a metalness map (objects.hlsl, red channel), in the colour map's slot: a held item is never dyed.
        HasMetalMap = 1 << 26,
        // A worn chain or plate item (ARMOUR material type, CharacterContent.ArmourMetal): what has no colour of its own is bare metal, as on a held
        // item.
        ArmourMetal = 1 << 27,
        // A prosthetic (LIMB_REPLACEMENT with its own material): judged as a held item, by colour and its painted gloss, so a wooden or organic limb
        // stays as it is.
        LimbMetal = 1 << 28,
        // Blood on a worn item (drawn from the race's blood and the body part under each vertex) or on a held weapon's blade (from the instance;
        // Meitou, optional: docs/game/blood-decals.md "On weapons and gear").
        GearBloody = 1 << 29,
        // A see-through item (Meitou; OpacityDither): its opacity map, in SlotOpacity and resident, is dithered in the colour and shadow passes.
        SeeThrough = 1 << 30;
    /// <summary>
    /// Instance flag (CharInstance.Flags; bit 0 interior, 1-11 the water's mark (CharacterRenderer.SoakBits), 12-15 hidden limbs, 16-17 the boots'
    /// side, 18-27 hidden parts): a headless body (Meitou decapitation): its head vertices (CharacterContent.HeadBit) are hidden.
    /// </summary>
    public const uint Headless = 1u << 28;

    /// <summary>
    /// A cut-off head (CharacterAppearance.HeadOnly): only the head vertices are drawn.
    /// </summary>
    public const uint HeadOnly = 1u << 29;

    /// <summary>
    /// A weapon that carries blood (GearBlood): the low 16 bits of the w of the instance matrix's first three rows hold its colour (rows 0 and
    /// 2) and amounts (row 1) instead of the body's blood amounts.
    /// </summary>
    public const uint WeaponBlood = 1u << 30;

    /// <summary>
    /// A part a code mod makes glow (CharacterGlow, docs/modding.md "Glow"): bits 16-23 of the w of the instance matrix's four rows hold its
    /// colour (r, g, b) and its level in eighths, bit 7 of that byte the blade mask.
    /// </summary>
    public const uint Glow = 1u << 31;

    /// <summary>
    /// Bit shift in <see cref="CharacterMaterialRecord.VestCount"/> (bits 3..5) marking which vest layers use a wildcard PBR mask.
    /// </summary>
    public const int PbrVestWildcardShift = 3;

    /// <summary>
    /// Bit 6 of <see cref="CharacterMaterialRecord.VestCount"/> enabling generic PBR channel unpacking (<see cref="PbrChannels"/> stored in
    /// <c>alphaChannel.w</c> via raw uint bits); bit 7 marks a wildcard mask channel (e.g. MEWA dye/skin-tone in the colour/body/head mask slot).
    /// </summary>
    public const uint IsPbrBit = 1u << 6, PbrHasWildcardBit = 1u << 7;

    /// <summary>
    /// Bit 17 of <see cref="CharacterMaterialRecord.VestCount"/> flipping tangent-space normal Y for explicit OpenGL-green-up PBR normal maps.
    /// </summary>
    public const uint PbrOpenGlNormalsBit = 1u << 17;

    /// <summary>
    /// Bit shift in <see cref="CharacterMaterialRecord.VestCount"/> (bits 18..20) recording whether vest layer 0..2 has a resident PBR mask map
    /// (applied even when the vest is undyed so its metalness, emissive and AO blend over the body).
    /// </summary>
    public const int PbrVestMaskShift = 18;

    /// <summary>
    /// Bit 21..24 of <see cref="CharacterMaterialRecord.VestCount"/> recording residency of <see cref="SlotOrm"/>, <see cref="SlotEmissive"/>,
    /// <see cref="SlotHeadOrm"/> and <see cref="SlotHeadEmissive"/>.
    /// </summary>
    public const uint HasOrmBit = 1u << 21, HasEmissiveMapBit = 1u << 22, HasHeadOrmBit = 1u << 23, HasHeadEmissiveBit = 1u << 24;

    /// <summary>
    /// Bit shift in <see cref="CharacterMaterialRecord.VestCount"/> (bits 25..31) holding the 7-bit quantized emissive multiplier (<c>1/8</c> steps).
    /// </summary>
    public const int EmissiveMultShift = 25;

    /// <summary>
    /// The shading modes (<see cref="CharacterMaterialRecord.Shading"/>): an item, a body, a hair card.
    /// </summary>
    public const uint ShadeItem = 0, ShadeBody = 1, ShadeHair = 2;

    /// <summary>
    /// The texture slots (<see cref="CharacterMaterialRecord.Tex"/>): the part's own maps, the body's head maps, body mask and hair and beard
    /// overlays, three vest layers of three maps each from <c>SlotVest</c>, the muscle blend's normal map, the blood splatter, and the four PBR
    /// sidecar slots (item/body ORM, item/body emissive, head ORM, head emissive); <c>Slots</c> of them.
    /// </summary>
    public const int SlotDiffuse = 0, SlotNormal = 1, SlotColourMap = 2, SlotHeadDiffuse = 3, SlotHeadNormal = 4, SlotHeadMask = 5, SlotBodyMask = 6,
        SlotHairOverlay = 7, SlotBeardOverlay = 8, SlotVest = 9, SlotBlendNormal = 18, SlotBlood = 19,
        SlotOrm = 20, SlotEmissive = 21, SlotHeadOrm = 22, SlotHeadEmissive = 23, Slots = 24;

    /// <summary>
    /// A see-through item's opacity map (<see cref="SeeThrough"/>): the muscle blend's slot, which only a body uses.
    /// </summary>
    public const int SlotOpacity = SlotBlendNormal;

    /// <summary>
    /// The push block's members (<see cref="CharacterPush"/>): the flat colour, the motion pass's depth index, the fill light and the skin table's
    /// index.
    /// </summary>
    internal const string PushMembers = """
            vec3 flatColour;
            uint depthIndex;
            vec4 fill;          // rgb; a: the chars2 switch's parts (CharacterSurface: 1 hair, 2 cloth, 4 skin, 8 eyes, 16 metal, 32 water beads; 0 off)
            uint skinLut;       // the skin scattering table's bindless index (SkinScattering), 0: the switch is off
            uint seeThrough;    // the see-through items (OpacityDither): 0 dithered here, 1 left to the blended pass, 2 that pass (nothing else drawn)
        """;

    /// <summary>
    /// The material record (<c>CharMaterial</c>, <see cref="CharacterMaterialRecord"/>) and its storage buffer at binding
    /// <see cref="MaterialsBinding"/>.
    /// </summary>
    internal static readonly string Structs = $$"""
        struct CharMaterial
        {
            uint shading;        // 0 item, 1 body, 2 hair
            uint flags;
            uint vestCount;
            float alphaThreshold;
            uint tex[{{TextureSlotCount}}];
            vec4 shirtColour;    // w: hair's attachment specular, or an item's gloss multiplier
            vec4 skinTone;
            vec4 hairColour;     // rgb: tint; w: attachment mipmap bias
            vec4 hairAlpha;
            vec4 hairMult;
            vec4 beardAlpha;
            vec4 diffuseChannel;
            vec4 alphaChannel;
            vec4 colour1;
            vec4 colour2;
        };
        layout(std430, set = 0, binding = {{MaterialsBinding}}) readonly buffer Materials { CharMaterial items[]; } materials;
        """;

    /// <summary>
    /// Debug (<c>studio metalsource estimate</c>): held items ignore their metalness map and take the estimate, to compare the two.
    /// </summary>
    internal static bool IgnoreMetalMaps;
    static uint MetalMapFlag => IgnoreMetalMaps ? 0 : HasMetalMap;
    static uint ScabbardFlag => IgnoreMetalMaps ? 0 : Scabbard;
    /// <summary>
    /// Debug (<c>studio metalsource noarmour</c>): worn chain and plate stay as the game has them.
    /// </summary>
    internal static bool NoArmourMetal;
    static uint ArmourMetalFlag => NoArmourMetal ? 0 : ArmourMetal;
    /// <summary>
    /// Debug (<c>studio metalsource show</c>): the metalness as the albedo.
    /// </summary>
    internal static bool ShowMetal;
    static string ShowMetalCode => ShowMetal ? "if (surfaceOn) { albedo = vec3(metal); metal = 0.0; metalShare = 0.0; }" : "";

    /// <summary>
    /// The colour and depth passes' vertex program (no motion).
    /// </summary>
    public static string Vertex() => VertexSource(false);
    /// <summary>
    /// The vertex program for the motion vectors: also skins with last frame's palette (binding 9) and model matrix (locations 12 to 15).
    /// </summary>
    public static string MotionVertex() => VertexSource(true);

    /// <summary>
    /// The visibility buffer's id pass (<see cref="CharacterVisibility"/>): the colour pass's vertex program that also hands on the instance row.
    /// </summary>
    public static string IdVertex() => VertexSource(false, true);

    /// <summary>
    /// The vertex program: morph, skin and place the vertex relative to the eye, hide limbs, parts and the head by the instance flags;
    /// <paramref name="motion"/>: also last frame's position for the motion vectors; <paramref name="row"/>: also the instance row (flat
    /// <c>vRow</c>). Its position is invariant: the main view's depth prepass and colour pass, two pipelines of this text with other fragment programs,
    /// compare their depths, and Metal's pipeline build re-optimised the stage by the outputs its fragment reads (a position a rounding step apart: a
    /// near-clipped plate's pixels dithered away, **Observed**, docs/character-renderer.md "Depth prepass").
    /// </summary>
    static string VertexSource(bool motion, bool row = false) =>
        "#version 450\n" + NativeShaders.Prelude(PushMembers) + "invariant gl_Position;\n" + VertexBody(motion, row);

    /// <summary>
    /// <see cref="VertexSource"/> after its prelude: the inputs, the storage buffers, the outputs and <c>main</c>. The visibility buffer's resolve
    /// runs the same text for each corner of a pixel's triangle (<see cref="CharacterVisibilityShaders"/>), passing its fetched vertex index in
    /// <paramref name="vertexIndex"/>.
    /// </summary>
    internal static string VertexBody(bool motion, bool row, string vertexIndex = "uint(gl_VertexIndex)") => ($$"""
        layout(location = 0) in vec3 aPosition;
        layout(location = 1) in vec3 aNormal;
        layout(location = 2) in vec2 aUv;
        layout(location = 3) in vec4 aTangent;
        layout(location = 4) in vec4 aColour;           // x: the vertex's morph slot as raw bits (0: none), y: the body vertex's hide bits (CharacterContent.MarkBody), z: curvature (1 / radius)
        layout(location = 5) in uvec4 aBones;
        layout(location = 6) in vec4 aWeights;
        layout(location = 7) in vec4 aInstance0;
        layout(location = 8) in vec4 aInstance1;
        layout(location = 9) in vec4 aInstance2;
        layout(location = 10) in vec4 aInstance3;
        layout(location = 11) in uvec4 aInstanceData;   // x first bone of the palette, y material, z flags
        layout(location = 15) in vec4 aPrev3;           // last frame's matrix's fourth row; on the body, w holds its hidden regions' bits
        //MOTION_IN
        layout(std430, set = 0, binding = {{BonesBinding}}) readonly buffer Skin { mat4 bones[]; } skin;
        layout(std430, set = 0, binding = {{MorphsBinding}}) readonly buffer Morphs { vec4 deltas[]; } morphs;
        layout(std430, set = 0, binding = {{BulgeDeltasBinding}}) readonly buffer BulgeDeltas { uvec4 deltas[]; } bulgeDeltas;
        //MOTION_BUF

        {{CharacterBulgeArena.OctDecodeGlsl}}

        out vec3 vWorld;
        out float vCurvature;   // the skin's curvature, baked per vertex (CharacterContent.MarkCurvature)
        out float vThickness;   // how far the mesh goes on behind this skin (the same bake)
        out vec3 vNormal;
        out vec4 vTangent;
        out vec2 vUv;
        flat out uint vMaterial;
        flat out uint vInterior;
        out float vHidden;
        //MOTION_OUT
        //SURFACE_OUT
        out vec4 vColour;
        out vec4 vMeshColour;   // the mesh's own vertex colour, as the file holds it (the code mods' character surface hooks read it)
        out vec4 vBlood;        // the blood mapping of character.hlsl (cylinder projection of the part in its own space), before the race scale
        out float vSoak;        // how wet the water's mark leaves the vertex (0..1)
        out vec3 vBind;         // the vertex in the mesh's own space, as modelled (the water beads sit there: CharacterSurface.wetBeads)
        out vec3 vAxisX;        // the mesh's X axis in the world at the vertex (its Y is vColour's)
        out float vBloodAmount; // the blood amount of the vertex's body part (the instance carries the parts': two 8-bit amounts in the w of each matrix row)
        out vec3 vLocal;        // the vertex in the mesh's own space (a weapon's blade position)
        flat out vec4 vGear;    // a weapon's blood (WeaponBlood): rgb its colour, a its amount
        flat out float vGearFresh;  // how wet it still is (1 just struck, 0 dry)
        flat out vec4 vGlow;        // a mod's glow (Glow): rgb its colour, a its level (a tint's: 100 + its share), negative for the blade mask
        //ROW_OUT

        void main()
        {
            mat4 model = mat4(vec4(aInstance0.xyz, 0.0), vec4(aInstance1.xyz, 0.0), vec4(aInstance2.xyz, 0.0), vec4(aInstance3.xyz, 1.0));
            mat4 sk = mat4(1.0);
            if (dot(aWeights, vec4(1.0)) > 0.0)
            {
                uint b = aInstanceData.x;
                sk = skin.bones[b + aBones.x] * aWeights.x + skin.bones[b + aBones.y] * aWeights.y
                   + skin.bones[b + aBones.z] * aWeights.z + skin.bones[b + aBones.w] * aWeights.w;
            }
            mat4 world = model * sk;
            vec3 local = aPosition;
            vec3 localNormal = aNormal;
            vec3 localTangent = aTangent.xyz;
            if (aInstanceData.w != 0u)
            {
                if ((aInstanceData.w & {{BulgeDeltaBit}}u) != 0u)
                {
                    uvec4 bd = bulgeDeltas.deltas[(aInstanceData.w & 0x7FFFFFFFu) + {{vertexIndex}}];
                    local += uintBitsToFloat(bd.xyz);
                    if (bd.w != {{CharacterBulgeArena.NormalUnchanged}}u)
                    {
                        vec3 n0 = dot(aNormal, aNormal) > 1e-12 ? normalize(aNormal) : vec3(0.0, 1.0, 0.0);
                        vec3 n1 = octDecode(unpackSnorm2x16(bd.w));
                        localNormal = n1;
                        float c = dot(n0, n1);
                        vec3 t1 = c > -0.999 ? aTangent.xyz - (dot(aTangent.xyz, n1) / (1.0 + c)) * (n0 + n1) : -aTangent.xyz;
                        localTangent = dot(t1, t1) > 1e-12 ? normalize(t1) : aTangent.xyz;
                    }
                }
                else
                {
                    uint slot = floatBitsToUint(aColour.x);
                    if (slot != 0u && slot < 0x1000000u) local += morphs.deltas[aInstanceData.w + slot].xyz;
                }
            }
            vec4 p = world * vec4(local, 1.0);
            vCurvature = aColour.z;
            vThickness = aColour.w;
            vWorld = p.xyz + view.eye;   // the instances are relative to the eye (CharacterRenderer.DrawView)
            mat3 n = mat3(world);
            vNormal = n * localNormal;
            vBind = local;
            vAxisX = n[0];
            vTangent = vec4(n * localTangent, aTangent.w);
            vUv = aUv;
            // An icon mesh's own vertex colours (a body's carry the morph slot and limb bits); elsewhere xyz is the mesh's up axis in the world
            // (the hair's strand, CharacterSurface) and w carries aColour.w (fitted hair interior AO when HairAo is set).
            vColour = view.fogDistance < 0.0 && view.fogDistance > -1.5 ? aColour : vec4(n[1], aColour.w);
            vMeshColour = aColour;
            // character.hlsl: x = height along the mesh's Y, y = angle round it (atan2(normal.x, normal.z) / 2pi), z = the angle shifted by half a turn (the wrap), w = normal.z.
            float turn = atan(localNormal.x, localNormal.z) / 3.14159265359 * 0.5;
            vBlood = vec4(local.y, turn, turn > 0.0 ? turn - 0.5 : turn + 0.5, localNormal.z);
            vMaterial = aInstanceData.y;
            vInterior = aInstanceData.z & 1u;
            // Hidden limbs, parts and regions (docs/characters.md "Hidden body parts", "Hidden body regions"): the body's vertices of a limb whose bit 12 + k the
            // instance carries, of a part-map part p + 1 (bits 4-7) whose bit 18 + p it carries, or of a region r + 1 (bits 8-12) whose bit r the body's row carries in
            // the w of last frame's matrix as a whole number (CharacterContent.MarkBody); the fragments discard where it is above 0.
            uint marks = uint(aColour.y + 0.5);
            bool bodyVertex = (marks & {{CharacterContent.BodyMark}}u) != 0u;
            uint partBit = 1u << ((marks >> {{CharacterContent.PartShift}}) & 15u) >> 1u;
            uint regionBit = bodyVertex ? 1u << ((marks >> {{CharacterContent.RegionShift}}) & 31u) >> 1u : 0u;
            uint hiddenMarks = (marks & (aInstanceData.z >> 12) & 15u) | ((marks >> 14) & (aInstanceData.z >> 28) & 1u) | (partBit & (aInstanceData.z >> 18) & 1023u);
            vHidden = (hiddenMarks | (regionBit & uint(aPrev3.w + 0.5))) != 0u ? 1.0 : 0.0;
            if ((aInstanceData.z & {{HeadOnly}}u) != 0u) vHidden = (marks & {{CharacterContent.HeadBit}}u) == 0u ? 1.0 : 0.0;   // a cut-off head: its vertices only
            // The part of the vertex (bits 16-19: its index + 1, CharacterContent.MarkBody) and its blood amount (the instance: part k in byte k & 1 of the w of row k / 2).
            uint bloodPart = (marks >> 16) & 15u;
            vBloodAmount = 0.0;
            if (bloodPart != 0u)
            {
                uint k = bloodPart - 1u;
                float pair = k < 2u ? aInstance0.w : k < 4u ? aInstance1.w : k < 6u ? aInstance2.w : aInstance3.w;
                vBloodAmount = float((uint(pair + 0.5) >> (8u * (k & 1u))) & 255u) / 255.0;
            }
            // A weapon's blood: colour 8 bits a channel in the low 16 bits of the w of row 0 (g, b) and row 2 (r), amount and wetness a byte each in row 1's
            // (CharacterRenderer.GearBlood).
            vLocal = aPosition;
            vGear = vec4(0.0);
            vGearFresh = 0.0;
            if ((aInstanceData.z & {{WeaponBlood}}u) != 0u)
            {
                uint rgb = (uint(aInstance0.w + 0.5) & 65535u) | ((uint(aInstance2.w + 0.5) & 255u) << 16), amounts = uint(aInstance1.w + 0.5);
                vGear = vec4(float((rgb >> 16) & 255u), float((rgb >> 8) & 255u), float(rgb & 255u), float(amounts & 255u)) / 255.0;
                vGearFresh = float((amounts >> 8) & 255u) / 255.0;
            }
            // A mod's glow: bits 16-23 of the rows' w, the colour over its brightest channel and the level in eighths, its bit 7 the blade mask (CharacterGlow.Pack).
            vGlow = vec4(0.0);
            if ((aInstanceData.z & {{Glow}}u) != 0u)
            {
                uvec4 high = (uvec4(uint(aInstance0.w + 0.5), uint(aInstance1.w + 0.5), uint(aInstance2.w + 0.5), uint(aInstance3.w + 0.5)) >> 16u) & 255u;
                float glowSide = (high.w & 128u) != 0u ? -1.0 : 1.0;
                // A tint (CharacterGlow.PackTint) has no byte at 255: its colour over 254, its share over 127, carried as 100 + share.
                bool tinted = high.x < 255u && high.y < 255u && high.z < 255u;
                if (tinted) vGlow = vec4(vec3(high.xyz) / 254.0, (100.0 + float(high.w & 127u) / 127.0) * glowSide);
                else vGlow = vec4(vec3(high.xyz) / 255.0, float(high.w & 127u) / 8.0 * glowSide);
            }
            // The water's mark (skin.hlsl waterLine): wet below its height on the mesh as it is modelled (not as it is posed), by its strength.
            uint soak = (aInstanceData.z >> 1) & 2047u;
            vSoak = clamp(float(soak & 63u) * 0.5 - local.y, 0.0, 1.0) * float(soak >> 6) / 31.0;
            gl_Position = view.viewProjection * p;
            // Boots over one prosthetic leg (COLLAPSE_SIDE): flags bits 16-17, 1 collapses the x >= 0 half, 2 the x < 0 half.
            uint hideSide = (aInstanceData.z >> 16) & 3u;
            if (!bodyVertex && ((hideSide == 1u && aPosition.x >= 0.0) || (hideSide == 2u && aPosition.x < 0.0))) gl_Position *= 0.0;
            //MOTION_BODY
            //SURFACE_BODY
            //ROW_BODY
        }
        """).Replace("//MOTION_IN", motion || CharacterSurfaceHooks.Installed.Count > 0 ? MotionIn : "").Replace("//MOTION_BUF", motion ? MotionBuf : "")
          .Replace("//SURFACE_OUT", CharacterSurfaceHooks.VertexOut()).Replace("//SURFACE_BODY", CharacterSurfaceHooks.VertexStep())
          .Replace("//MOTION_OUT", motion ? "out vec4 vNow;\nout vec4 vPrevious;" : "").Replace("//MOTION_BODY", motion ? MotionBody : "")
          .Replace("//ROW_OUT", row ? "flat out uint vRow;" : "").Replace("//ROW_BODY", row ? "vRow = uint(gl_InstanceIndex);" : "");

    /// <summary>
    /// The motion vertex program's inputs: last frame's model matrix rows (locations 12 to 14; 15, which also carries the body's hidden regions, is
    /// always declared).
    /// </summary>
    const string MotionIn = """
        layout(location = 12) in vec4 aPrev0;
        layout(location = 13) in vec4 aPrev1;
        layout(location = 14) in vec4 aPrev2;
        """;
    /// <summary>
    /// The motion vertex program's last-frame bone palettes (binding <see cref="PreviousBonesBinding"/>).
    /// </summary>
    static readonly string MotionBuf = $$"""
        layout(std430, set = 0, binding = {{PreviousBonesBinding}}) readonly buffer PreviousSkin { mat4 bones[]; } previousSkin;
        """;
    /// <summary>
    /// The motion vertex program's step: the vertex skinned with last frame's palette and placed with last frame's model matrix.
    /// </summary>
    const string MotionBody = """
            mat4 previousSk = mat4(1.0);
            if (dot(aWeights, vec4(1.0)) > 0.0)
            {
                uint b = aInstanceData.x;
                previousSk = previousSkin.bones[b + aBones.x] * aWeights.x + previousSkin.bones[b + aBones.y] * aWeights.y
                   + previousSkin.bones[b + aBones.z] * aWeights.z + previousSkin.bones[b + aBones.w] * aWeights.w;
            }
            mat4 previousModel = mat4(vec4(aPrev0.xyz, 0.0), vec4(aPrev1.xyz, 0.0), vec4(aPrev2.xyz, 0.0), vec4(aPrev3.xyz, 1.0));
            vNow = gl_Position;
            vPrevious = view.previousViewProjection * (previousModel * previousSk * vec4(local, 1.0));
        """;

    /// <summary>
    /// The texture lookups (<c>tex</c>, and <c>hairTex</c> with the attachment's mipmap bias). The texture lookups are non-uniform across a draw (the
    /// instances differ in material) but constant over a primitive, so the derivatives of the quad are fine. The cut-outs discard after every lookup
    /// (no derivatives after an OpKill).
    /// </summary>
    internal static readonly string Lookup = """
        vec4 tex(uint i, vec2 uv) { return texture(textures2D[nonuniformEXT(i)], uv); }
        vec4 hairTex(CharMaterial m, vec2 uv) { return texture(textures2D[nonuniformEXT(m.tex[0])], uv, m.hairColour.w); }
        """ + OpacityDither.Function + $$"""
        // A see-through item (flag SeeThrough): whether the dither drops the fragment, by its opacity map's red.
        bool seeThroughCut(CharMaterial m, vec2 uv)
        {
            return m.shading == 0u && (m.flags & {{SeeThrough}}u) != 0u && opacityDither() >= tex(m.tex[{{SlotOpacity}}], uv).r;
        }

        """;

    /// <summary>
    /// How many times more curved the skin is taken to be than it is (a look, not physics): at true size the profile's millimetres barely touch a
    /// face's 5 to 8 cm radius (the terminator's red at N.L 0 goes from 0.016 to 0.019); 30 puts a face near r = 2 mm, red about 0.16 there, a tail
    /// past N.L -0.2.
    /// </summary>
    public const float SkinScatterScale = 30;

    /// <summary>
    /// The skin's curvature (1 / radius in world units) to the table's axis (<see cref="SkinScattering.MaxInverseRadiusMm"/> at 1): 1 unit = 100 mm
    /// (docs/formats/terrain.md, Observed: decimetres fit the bodies' sizes), times <see cref="SkinScatterScale"/>.
    /// </summary>
    const float SkinCurvatureScale = SkinScatterScale / (100f * SkinScattering.MaxInverseRadiusMm);

    /// <summary>
    /// Bare skin's roughness under the Meitou skin: measured skin's (physicallybased.info "Skin" 0.5; Epic's skin guide starts at 0.4).
    /// </summary>
    const float SkinRoughness = 0.5f;

    /// <summary>
    /// A float as a GLSL literal (invariant culture, always a decimal point).
    /// </summary>
    static string F(float v) => v.ToString("0.0########", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// The colour pass's fragment program: the material's textures, the body's vest, hair and beard layers, blood and the neck cap's wound, the
    /// cut-outs, the Meitou skin, then lit as the world's meshes are, or as the editor's stage, an icon or a portrait; <paramref name="lateDepth"/>:
    /// writes the rasterized depth itself (the backend's discard workaround, <c>DiscardNeedsLateDepth</c>).
    /// </summary>
    public static string Fragment(bool lateDepth = false) => Fragment(lateDepth, worldOnly: false);

    /// <summary>
    /// <see cref="Fragment(bool)"/>; <paramref name="worldOnly"/> defines <c>CHAR_WORLD_ONLY</c> so the world colour pass compiles out the studio,
    /// portrait and inventory-icon lighting models (<c>studioShadow</c>, <c>studioSky</c>, <c>rttLight</c>, <c>rtticons</c>).
    /// </summary>
    internal static string Fragment(bool lateDepth, bool worldOnly) => "#version 450\n"
        + (worldOnly ? "#define CHAR_WORLD_ONLY\n" : "")
        + (PbrMaterialMode.AnyCharacterPbr ? "#define CHAR_PBR_MASKS\n" : "")
        + NativeShaders.Prelude(PushMembers) + "#define LAMP_SKIN\n"
        + CharacterSurface.Prototypes + CharacterSurface.Lighting() + Structs + Lookup + ForwardMacros + FragmentBody(lateDepth);

    /// <summary>
    /// The main view's depth prepass (docs/character-renderer.md "Depth prepass"; <see cref="Vertex"/>'s outputs): the depth of what <see cref="Fragment"/>
    /// keeps, its discards mirrored (hidden parts, a cut-out still streaming in, the hair's alpha, a worn item's clip, glass by the see-through mode),
    /// nothing shaded. The rasterizer's depth, not one written here: the colour pass after it tests the rasterizer's, and a written
    /// <c>gl_FragCoord.z</c> differed from it by a rounding step on a near-clipped triangle (**Observed**, Metal). <paramref name="maskAlpha"/>: write
    /// alpha 1 instead of 0 (for normal hover-outline masks, which only read coverage and depth).
    /// </summary>
    public static string PrepassFragment(bool maskAlpha = false) => "#version 450\n" + NativeShaders.Prelude(PushMembers) + Structs + Lookup + $$"""
        in vec2 vUv;
        flat in uint vMaterial;
        in float vHidden;
        layout(location = 0) out vec4 fragColour;
        void main()
        {
            if (vHidden > 0.0) discard;
            CharMaterial m = materials.items[vMaterial];
            uint f = m.flags;
            if ((f & 32768u) != 0u) discard;
            if ((m.vestCount & 65536u) != 0u) discard;   // a code mod's overlay (CharacterSurfaceHooks) writes no depth
            bool cut = false;
            if (m.shading == 2u) cut = (f & 1u) != 0u && dot(hairTex(m, vUv), m.alphaChannel) < m.alphaThreshold;
            else if (m.shading != 1u)
            {
                cut = (f & 512u) != 0u && tex(m.tex[1], vUv).a < 0.6;
                bool glass = m.shading == 0u && (f & {{SeeThrough}}u) != 0u;
                if (glass && (pc.seeThrough == 1u || (pc.seeThrough == 0u && opacityDither() >= tex(m.tex[{{SlotOpacity}}], vUv).r))) cut = true;
            }
            if (cut) discard;
            fragColour = vec4(0.0, 0.0, 0.0, {{(maskAlpha ? "1.0" : "0.0")}});
        }
        """;

    /// <summary>
    /// What <see cref="FragmentBody"/>'s macros are in the colour pass: the lookups and derivatives the rasteriser's quads give, the cut-outs'
    /// discards. The text they expand to is the program's as it was before the visibility buffer (<see cref="CharacterVisibilityShaders"/> gives
    /// the resolve's: the same lookups with the derivatives taken from the triangle).
    /// </summary>
    const string ForwardMacros = "\n" + """
        #define TEXG(i, uv, dx, dy) tex(i, uv)
        #define HAIRTEXG(m, uv, dx, dy) hairTex(m, uv)
        #define DFDX(e, d) dFdx(e)
        #define DFDY(e, d) dFdy(e)
        #define FWIDTH(e, d) fwidth(e)
        #define DISCARD discard
        #define FRONT_FACING gl_FrontFacing
        #define PROBE_BARE
        #define PROBE_FILM(lies)
        #define PROBE_END

        """;

    /// <summary>
    /// The blood splatter's coordinates (character.hlsl "Bloodyness") from <c>vBlood</c>: its height along the mesh's Y times <c>sx</c>, the angle
    /// round it (the shifted one where the normal faces back) times <c>sy</c>. A macro, so the colour pass's text is what it was.
    /// </summary>
    const string BloodMacro = "\n#define BLOOD_UV(b, sx, sy) vec2((b).x * (sx), ((b).w < 0.0 ? (b).z : (b).y) * (sy))\n";

    /// <summary>
    /// <see cref="Fragment"/> after its head and the macros: the inputs, the output, the layers' functions and <c>main</c>. Its lookups, derivatives
    /// and discards are macros (<see cref="ForwardMacros"/>), whose last arguments say what the visibility buffer's resolve takes in their place.
    /// </summary>
    internal static string FragmentBody(bool lateDepth) => BloodMacro + $$"""
        in vec3 vWorld;
        in float vCurvature;
        in float vThickness;
        in vec3 vNormal;
        in vec4 vTangent;
        in vec2 vUv;
        flat in uint vMaterial;
        flat in uint vInterior;
        in float vHidden;
        in vec4 vColour;
        in vec4 vMeshColour;
        in vec4 vBlood;
        in float vSoak;
        in vec3 vBind;
        in vec3 vAxisX;
        in float vBloodAmount;
        in vec3 vLocal;
        flat in vec4 vGear;
        flat in float vGearFresh;
        flat in vec4 vGlow;
        layout(location = 0) out vec4 fragColour;

        bool flag(uint f, uint bit) { return (f & bit) != 0u; }

        // A clothing "vest" layer drawn on the body (docs/characters.md): the coverage is the vest normal map's alpha (skin: what it leaves bare).
        #ifdef CHAR_PBR_MASKS
        float pbrPick(vec4 m, uint code, float fallback)
        {
            if (code == 0u) return fallback;
            if (code == 9u) return 1.0 - fallback;
            bool inv = code >= 5u;
            uint ch = inv ? code - 5u : code - 1u;
            float v = ch == 0u ? m.r : (ch == 1u ? m.g : (ch == 2u ? m.b : m.a));
            return inv ? (1.0 - v) : v;
        }
        void vest(uint d, uint nm, uint c, bool coloured, bool vestWildcard, uint vestCh, bool bodyUnswizzled, bool hasVestMask, float pbrEmMult, vec3 shirt, float layerSheen, vec2 uv,
            inout vec3 albedo, inout vec4 normalMap, inout float gloss, inout float skin, inout float sheen, inout float vestCover,
            inout float metal, inout float eyeGlow, inout float surfaceAo)
        {
            vec4 v = TEXG(d, uv, vUvGx, vUvGy);
            vec4 vn = TEXG(nm, uv, vUvGx, vUvGy);
            float vGloss = v.a;
            if (vestWildcard)
            {
                vec4 vm = hasVestMask ? TEXG(c, uv, vUvGx, vUvGy) : vec4(0.0, 0.0, 0.0, 1.0);
                float vDye = hasVestMask ? pbrPick(vm, (vestCh >> 13u) & 7u, 0.0) : 0.0;
                if (coloured) v.rgb = mix(v.rgb, shirt * dot(v.rgb, vec3(1.0 / 3.0)), vDye);
                albedo = mix(albedo, v.rgb, vn.a);
                if (bodyUnswizzled) normalMap.rgb = mix(normalMap.rgb, vn.rgb, vn.a);
                else normalMap.wy = mix(normalMap.wy, vn.xy, vn.a);
                if (hasVestMask)
                {
                    metal = mix(metal, pbrPick(vm, (vestCh >> 3u) & 7u, 0.0), vn.a);
                    eyeGlow = mix(eyeGlow, pbrPick(vm, (vestCh >> 10u) & 7u, 0.0) * pbrEmMult, vn.a);
                    surfaceAo = mix(surfaceAo, pbrPick(vm, vestCh & 7u, 1.0), vn.a);
                    vGloss = pbrPick(vm, (vestCh >> 6u) & 15u, v.a);
                }
            }
            else
            {
                if (coloured) v.rgb = mix(v.rgb, shirt * dot(v.rgb, vec3(1.0 / 3.0)), TEXG(c, uv, vUvGx, vUvGy).r);
                albedo = mix(albedo, v.rgb, vn.a);
                if (bodyUnswizzled) normalMap.rgb = mix(normalMap.rgb, vn.rgb, vn.a);
                else normalMap.wy = mix(normalMap.wy, vn.xy, vn.a);
            }
            gloss = mix(gloss, vGloss, vn.a);
            skin *= 1.0 - vn.a;
            sheen = mix(sheen, layerSheen, vn.a);
            vestCover = mix(vestCover, 1.0, vn.a);
        }
        #else
        void vest(uint d, uint nm, uint c, bool coloured, vec3 shirt, float layerSheen, vec2 uv, inout vec3 albedo, inout vec4 normalMap, inout float gloss, inout float skin, inout float sheen, inout float vestCover)
        {
            vec4 v = TEXG(d, uv, vUvGx, vUvGy);
            vec4 vn = TEXG(nm, uv, vUvGx, vUvGy);
            if (coloured) v.rgb = mix(v.rgb, shirt * dot(v.rgb, vec3(1.0 / 3.0)), TEXG(c, uv, vUvGx, vUvGy).r);
            albedo = mix(albedo, v.rgb, vn.a);
            normalMap.wy = mix(normalMap.wy, vn.xy, vn.a);
            gloss = mix(gloss, v.a, vn.a);
            skin *= 1.0 - vn.a;
            sheen = mix(sheen, layerSheen, vn.a);
            vestCover = mix(vestCover, 1.0, vn.a);
        }
        #endif

        {{CharacterLookTints.Functions}}
        #ifdef TEXTURE_FEEDBACK
        layout(std430, set = 2, binding = 0) buffer TexFeedback { uint need[4096]; } texFeedback;
        void recordCharTexSlot(uint idx, uint req)
        {
            if (idx < 4096u && texFeedback.need[idx] < req) atomicMax(texFeedback.need[idx], req);
        }
        void recordCharFeedback(CharMaterial m, float fbUvLod)
        {
            if (frame.texFeedbackSeed <= 0.5) return;
            int fbSeed = int(frame.texFeedbackSeed) - 1;
            if ((((int(gl_FragCoord.x) + (fbSeed & 15)) | (int(gl_FragCoord.y) + (fbSeed >> 4))) & 15) != 0) return;
            if (m.shading == 2u) fbUvLod += m.hairColour.w;
            uint fbReq = uint(clamp(ceil((1.0 - fbUvLod) * 15.0), 1.0, 255.0));
            uint f = m.flags;
            if ((f & 1u) != 0u) recordCharTexSlot(m.tex[0], fbReq);
            if ((f & 2u) != 0u) recordCharTexSlot(m.tex[1], fbReq);
            if ((f & {{Dyed | HasMetalMap}}u) != 0u) recordCharTexSlot(m.tex[2], fbReq);
            #ifdef CHAR_PBR_MASKS
            if ((m.vestCount & {{HasOrmBit}}u) != 0u) recordCharTexSlot(m.tex[{{SlotOrm}}], fbReq);
            if ((m.vestCount & {{HasEmissiveMapBit}}u) != 0u) recordCharTexSlot(m.tex[{{SlotEmissive}}], fbReq);
            if ((m.vestCount & {{HasHeadOrmBit}}u) != 0u) recordCharTexSlot(m.tex[{{SlotHeadOrm}}], fbReq);
            if ((m.vestCount & {{HasHeadEmissiveBit}}u) != 0u) recordCharTexSlot(m.tex[{{SlotHeadEmissive}}], fbReq);
            #endif
            if (m.shading == 1u)
            {
                recordCharTexSlot(m.tex[3], fbReq);
                recordCharTexSlot(m.tex[4], fbReq);
                recordCharTexSlot(m.tex[5], fbReq);
                recordCharTexSlot(m.tex[6], fbReq);
                recordCharTexSlot(m.tex[7], fbReq);
                recordCharTexSlot(m.tex[8], fbReq);
                recordCharTexSlot(m.tex[18], fbReq);
                recordCharTexSlot(m.tex[19], fbReq);
                for (uint vi = 0u; vi < 3u; vi++)
                {
                    if (((m.vestCount >> vi) & 1u) == 0u) continue;
                    uint b = 9u + vi * 3u;
                    recordCharTexSlot(m.tex[b], fbReq);
                    recordCharTexSlot(m.tex[b + 1u], fbReq);
                    recordCharTexSlot(m.tex[b + 2u], fbReq);
                }
            }
            else if (m.shading == 0u)
            {
                recordCharTexSlot(m.tex[18], fbReq);
                recordCharTexSlot(m.tex[19], fbReq);
            }
        }
        #endif

        // The Meitou skin's sun term in place of the clamped N.L (docs/character-renderer.md "Skin"; SkinScattering): the pre-integrated table at the surface's
        // curvature, read per channel with its own normal, red nearest the smooth geometric one (light that travels farther under the skin sees less of the bumps).
        // curvature: 1 / radius in world units; share: how much of the fragment is bare skin. The light the table adds over the plain term takes the skin's own hue,
        // saturated (albedo over its brightest channel, squared): red-orange on human skin as the table has it, amber or green on hive chitin, any modded race its own.
        vec3 skinDiffuse(vec3 n, vec3 geometric, vec3 l, float curvature, float share, vec3 albedo)
        {
            float lambert = clamp(dot(n, l), 0.0, 1.0);
            if (share <= 0.0) return vec3(lambert);
            vec3 nl = vec3(dot(normalize(mix(n, geometric, 0.6)), l), dot(normalize(mix(n, geometric, 0.3)), l), dot(n, l));
            vec3 u = (nl * 0.5 + 0.5) * {{F((SkinScattering.Width - 1f) / SkinScattering.Width)}} + {{F(0.5f / SkinScattering.Width)}};
            float v = sqrt(clamp(min(curvature, 2.0) * {{F(SkinCurvatureScale)}}, 0.0, 1.0)) * {{F((SkinScattering.Height - 1f) / SkinScattering.Height)}} + {{F(0.5f / SkinScattering.Height)}};
            uint t = pc.skinLut;
            vec3 s = vec3(textureLod(textures2D[t], vec2(u.r, v), 0.0).r, textureLod(textures2D[t], vec2(u.g, v), 0.0).g, textureLod(textures2D[t], vec2(u.b, v), 0.0).b);
            // Only what it adds over the plain term: the table also takes red from the lit side (energy it moves into the shadow), which turned sunlit skin cyan-grey;
            // only the warm band past the terminator is wanted.
            float extra = max(max(s.r, max(s.g, s.b)) - lambert, 0.0);
            vec3 hue = albedo / max(max(albedo.r, max(albedo.g, albedo.b)), 1e-3);
            return vec3(lambert) + extra * hue * hue * share;
        }

        // The lamps' diffuse term (LampShaders, LAMP_SKIN): the same skin as the sun's, from what main sets before lighting (no skin: plain N.L).
        vec3 skinGeometric = vec3(0.0, 1.0, 0.0), skinAlbedo = vec3(1.0);
        float skinCurvature = 0.0, skinShare = 0.0, skinThickness = 2.0;
        {{CharacterSurface.Functions}}
        {{StudioShaders.Functions}}
        vec3 lampSkinDiffuse(vec3 n, vec3 l)
        {
            // One normal for the three channels under a lamp (the sun's term softens red and green towards the smooth normal): the lamps' shadow pass takes a
            // blocked lamp's term back from the shading normal alone (LampShadowShaders.SkinTerm), and a term it cannot rebuild left red and green patches along
            // the normal map's bumps inside a lamp's shadow, a face that looked painted.
            vec3 d = skinDiffuse(n, n, l, skinCurvature, skinShare, skinAlbedo);
            return surfaceOn ? d + skinThrough(l) : d;
        }

        {{CharacterSurfaceHooks.FragmentIn()}}
        {{CharacterSurfaceHooks.Block()}}
        void main()
        {
            // The backend's discard workaround: preserve the rasterized depth, with writes deferred until after alpha rejection.
            {{(lateDepth ? "gl_FragDepth = gl_FragCoord.z;" : "")}}
            vec3 geometric = normalize(vNormal);
            float curvature = vCurvature;
            #ifdef TEXTURE_FEEDBACK
            float fbUvLod = 0.0;
            {
                vec2 fbDx = DFDX(vUv, vUvDx);
                vec2 fbDy = DFDY(vUv, vUvDy);
                float fbA = length(fbDx), fbB = length(fbDy);
                float fbHi = max(fbA, fbB), fbLo = max(min(fbA, fbB), 1e-8);
                fbUvLod = log2(max(fbHi / min(ceil(fbHi / fbLo), 8.0), 1e-8));
            }
            #endif
            if (vHidden > 0.0) DISCARD;
            if (pc.depthIndex != 0u) { fragColour = vec4(pc.flatColour, 1.0); return; }
            // The chars2 switch's parts: never on the game's own stage or an icon.
            surfaceParts = view.fogDistance >= 0.0 || view.fogDistance < -2.5 ? uint(pc.fill.a + 0.5) : 0u;
            surfaceOn = surfaceParts != 0u;
            if (surfaceOn)
            {
                vec3 gx = DFDX(geometric, vbGeometricDx), gy = DFDY(geometric, vbGeometricDy);
                eyeWiden = min(0.12 * (dot(gx, gx) + dot(gy, gy)), 0.015);
            }
            CharMaterial m = materials.items[vMaterial];
            uint f = m.flags;
            if (flag(f, 32768u)) DISCARD;   // its cut-out is still streaming in: a solid card would show
            bool glass = m.shading == 0u && flag(f, {{SeeThrough}}u);
            // A code mod's overlay (CharacterSurfaceHooks): drawn by the main view's blended see-through pass alone (a portrait or an icon has none).
            bool overlay = (m.vestCount & {{CharacterSurfaceHooks.Overlay}}u) != 0u;
            if (pc.seeThrough == 2u && !glass && !overlay) DISCARD;
            if (pc.seeThrough != 2u && overlay) DISCARD;
            float surfaceAlpha = 1.0;
            float opacity = 1.0;
            vec3 n = geometric;
            if (m.shading != 2u && !FRONT_FACING) n = -n;
            #ifdef CHAR_WORLD_ONLY
            const bool icon = false;
            #else
            bool icon = view.fogDistance < 0.0 && view.fogDistance > -1.5;   // an inventory icon (CharacterRenderer.DrawIcon)
            #endif
            vec2 uv = vUv;
            vec3 albedo = vec3(0.72);
            float gloss = 0.2;
            float metal = 0.0;                        // a worn item's metalness: its colour map's blue (skin.hlsl)
            float heldGlossMap = -1.0;                // a held item's diffuse alpha: its gloss map
            float wornGlossMap = -1.0;                // a worn item's diffuse alpha: the gloss the artists painted, which the game's glossMult 0 leaves unused
            vec4 nm = vec4(0.5, 0.5, 1.0, 0.5);
            bool swizzled = flag(f, 4u);
            bool cut = false;
            float skin = 0.0;                         // how much of the fragment is bare skin (the Meitou skin switch)
            float bodyBare = 0.0;                     // bare skin share for wetness absorbance (character.hlsl: 1 - saturate(vest + 1 - skinToneMask))
            float bodyAbsorbs = 1.0;                  // the body's share of the wetness absorbance (character.hlsl: 0.2 + 0.8 * clothing), a robot's too; an animal's whole (creature.hlsl)
            float wetCloth = 0.0;                     // porous fabric share for Meitou wetness gloss cap (1 cloth / underwear, 0.35 leather, 0 hard)
            float hairCover = 0.0, beardCover = 0.0;  // painted hair and beard overlays on the head (character.hlsl dims their wet gloss)
            float headTone = 1.0, headGloss = 0.0;    // the body's skin-tone mask and gloss map, under the clothing (the eyeball's island)
            float eyeGlow = 0.0;                      // the head mask's green: a race's glowing eyes (character.hlsl "Glowy eyes")
            float sheen = 0.0;                        // how much of it is cloth (chars2): for shading other than hair, diffuseChannel holds PartMaterial.Sheen
            #ifdef CHAR_PBR_MASKS
            bool isPbr = (m.vestCount & {{IsPbrBit}}u) != 0u;
            bool hasWildcard = (m.vestCount & {{PbrHasWildcardBit}}u) != 0u;
            uint pbrCh = isPbr ? floatBitsToUint(m.alphaChannel.w) : 0u;
            uint vestPbrCh = m.shading == 1u ? floatBitsToUint(m.alphaChannel.z) : 0u;
            float pbrEmMult = float(m.vestCount >> {{EmissiveMultShift}}u) * (1.0 / 8.0);
            float surfaceAo = 1.0;
            vec3 emissiveRgb = vec3(0.0);
            #endif

            if (m.shading == 2u)
            {
                vec4 t = flag(f, 1u) ? HAIRTEXG(m, uv, vUvGx, vUvGy) : vec4(1.0);
                cut = flag(f, 1u) && dot(t, m.alphaChannel) < m.alphaThreshold;
                float brightness = dot(t, m.diffuseChannel);
                float hairAo = flag(f, {{HairAo}}u) ? clamp(vColour.w, 0.0, 1.0) : 1.0;
                albedo = brightness * m.hairColour.rgb * hairAo;
                gloss = brightness * m.shirtColour.w * hairAo;
                strandGrain = brightness;
            }
            else if (m.shading == 1u)
            {
                vec4 body = flag(f, 1u) ? TEXG(m.tex[0], uv, vUvGx, vUvGy) : vec4(0.7, 0.6, 0.5, 0.2);
                skin = flag(f, 262144u) && pc.skinLut != 0u ? 1.0 : 0.0;
                if (flag(f, 2u)) nm = TEXG(m.tex[1], uv, vUvGx, vUvGy);
                // The original's muscleBlend: towards the strong or the skinny body normal map (skinTone.w, 0 while that map is not resident).
                if (flag(f, 2u) && m.skinTone.w > 0.0) nm = mix(nm, TEXG(m.tex[18], uv, vUvGx, vUvGy), m.skinTone.w);
                #ifdef CHAR_PBR_MASKS
                vec2 huv = uv + vec2(0.0, 1.0);          // head UVs sit in v -1..0
                if (flag(f, 8u)) body += TEXG(m.tex[3], huv, vUvGx, vUvGy);
                else if (flag(f, 65536u) && uv.y < 0.0) body = vec4(0.7, 0.6, 0.5, 0.2);   // the head still streaming in: skin, not the border's black
                if (flag(f, 16u) && flag(f, 2u)) nm += TEXG(m.tex[4], huv, vUvGx, vUvGy);
                else if (flag(f, 131072u) && uv.y < 0.0) nm = vec4(0.5, 0.5, 1.0, 0.5);
                float tone;
                float bodyPbrGloss = body.a;
                if (isPbr && hasWildcard)
                {
                    bool hasBodyOrHead = uv.y >= 0.0 ? flag(f, 64u) : flag(f, 32u);
                    vec4 chMask = uv.y >= 0.0
                        ? (flag(f, 64u) ? TEXG(m.tex[6], uv, vUvGx, vUvGy) : vec4(0.0, 0.0, 0.0, 1.0))
                        : (flag(f, 32u) ? TEXG(m.tex[5], huv, vUvGx, vUvGy) : vec4(0.0, 0.0, 0.0, 1.0));
                    tone = hasBodyOrHead ? pbrPick(chMask, (pbrCh >> 13u) & 7u, 0.0) : 0.0;
                    if (hasBodyOrHead)
                    {
                        metal = clamp(pbrPick(chMask, (pbrCh >> 3u) & 7u, 0.0), 0.0, 1.0);
                        eyeGlow = pbrPick(chMask, (pbrCh >> 10u) & 7u, 0.0) * pbrEmMult;
                        surfaceAo = clamp(pbrPick(chMask, pbrCh & 7u, 1.0), 0.0, 1.0);
                        bodyPbrGloss = clamp(pbrPick(chMask, (pbrCh >> 6u) & 15u, body.a), 0.0, 1.0);
                    }
                }
                else
                {
                    tone = flag(f, 64u) ? TEXG(m.tex[6], uv, vUvGx, vUvGy).r : 0.0;
                    vec2 headMask = flag(f, 32u) ? TEXG(m.tex[5], huv, vUvGx, vUvGy).rg : vec2(0.0);
                    tone += headMask.r;
                    eyeGlow = headMask.g * 255.0 >= 1.0 ? 3.2 * headMask.g : 0.0;
                }
                #else
                float tone = flag(f, 64u) ? TEXG(m.tex[6], uv, vUvGx, vUvGy).r : 0.0;
                vec2 huv = uv + vec2(0.0, 1.0);          // head UVs sit in v -1..0
                if (flag(f, 8u)) body += TEXG(m.tex[3], huv, vUvGx, vUvGy);
                else if (flag(f, 65536u) && uv.y < 0.0) body = vec4(0.7, 0.6, 0.5, 0.2);   // the head still streaming in: skin, not the border's black
                if (flag(f, 16u) && flag(f, 2u)) nm += TEXG(m.tex[4], huv, vUvGx, vUvGy);
                else if (flag(f, 131072u) && uv.y < 0.0) nm = vec4(0.5, 0.5, 1.0, 0.5);
                vec2 headMask = flag(f, 32u) ? TEXG(m.tex[5], huv, vUvGx, vUvGy).rg : vec2(0.0);
                tone += headMask.r;
                // The game writes it as its emissive (G-buffer 1's alpha, 0.5 + green / 2, 0 where green is under 1/255), which its lighting
                // (deferred.hlsl, rtt.hlsl) adds as albedo times (alpha - 0.5) * 6.4: albedo times 3.2 times green.
                eyeGlow = headMask.g * 255.0 >= 1.0 ? 3.2 * headMask.g : 0.0;
                #endif
                body.rgb *= 1.0 - m.skinTone.rgb * tone;
                {{CharacterLookTints.Call}}
                if (flag(f, 128u))
                {
                    vec4 h = TEXG(m.tex[7], huv, vUvGx, vUvGy);
                    hairCover = clamp(dot(h, m.hairAlpha), 0.0, 1.0);
                    body.rgb = mix(body.rgb, m.hairColour.rgb * clamp(dot(h, m.hairMult), 0.0, 1.0), hairCover);
                    skin *= 1.0 - hairCover;
                }
                if (flag(f, 256u))
                {
                    beardCover = clamp(dot(TEXG(m.tex[8], huv, vUvGx, vUvGy), m.beardAlpha), 0.0, 1.0);
                    body.rgb = mix(body.rgb, m.hairColour.rgb * beardCover, beardCover);
                    skin *= 1.0 - beardCover;
                }
                albedo = body.rgb;
                gloss = body.a;
                headTone = tone;
                headGloss = body.a;
                #ifdef CHAR_PBR_MASKS
                if (isPbr && hasWildcard) gloss = bodyPbrGloss;
                else if (isPbr)
                {
                    if (uv.y >= 0.0)
                    {
                        if ((m.vestCount & {{HasOrmBit}}u) != 0u)
                        {
                            vec4 rawOrm = TEXG(m.tex[{{SlotOrm}}], uv, vUvGx, vUvGy);
                            surfaceAo = clamp(pbrPick(rawOrm, pbrCh & 7u, 1.0), 0.0, 1.0);
                            gloss = clamp(pbrPick(rawOrm, (pbrCh >> 6u) & 15u, gloss), 0.0, 1.0);
                            metal = clamp(pbrPick(rawOrm, (pbrCh >> 3u) & 7u, 0.0), 0.0, 1.0);
                            float emS = pbrPick(rawOrm, (pbrCh >> 10u) & 7u, 0.0);
                            if (emS > 0.0) eyeGlow = max(eyeGlow, emS * pbrEmMult);
                        }
                        if ((m.vestCount & {{HasEmissiveMapBit}}u) != 0u)
                            emissiveRgb = TEXG(m.tex[{{SlotEmissive}}], uv, vUvGx, vUvGy).rgb * pbrEmMult;
                    }
                    else
                    {
                        if ((m.vestCount & {{HasHeadOrmBit}}u) != 0u)
                        {
                            vec4 rawOrm = TEXG(m.tex[{{SlotHeadOrm}}], huv, vUvGx, vUvGy);
                            surfaceAo = clamp(pbrPick(rawOrm, pbrCh & 7u, 1.0), 0.0, 1.0);
                            gloss = clamp(pbrPick(rawOrm, (pbrCh >> 6u) & 15u, gloss), 0.0, 1.0);
                            metal = clamp(pbrPick(rawOrm, (pbrCh >> 3u) & 7u, 0.0), 0.0, 1.0);
                            float emS = pbrPick(rawOrm, (pbrCh >> 10u) & 7u, 0.0);
                            if (emS > 0.0) eyeGlow = max(eyeGlow, emS * pbrEmMult);
                        }
                        if ((m.vestCount & {{HasHeadEmissiveBit}}u) != 0u)
                            emissiveRgb = TEXG(m.tex[{{SlotHeadEmissive}}], huv, vUvGx, vUvGy).rgb * pbrEmMult;
                    }
                }
                #endif
                // Painted underwear on the body (body_mask red == 0; feet and palms sit at 0.75) is clothing, not bare skin (character.hlsl).
                float underwear = uv.y >= 0.0 && flag(f, 64u) ? 1.0 - smoothstep(0.05, 0.35, tone) : 0.0;
                skin *= 1.0 - underwear;
                float vestCover = 0.0;
                // vestCount: a bit per worn layer whose textures are resident (one still streaming in is left out, not drawn black).
                #ifdef CHAR_PBR_MASKS
                bool bodyUnswizzled = isPbr && !swizzled;
                if ((m.vestCount & 1u) != 0u) vest(m.tex[9], m.tex[10], m.tex[11], flag(f, 2048u), (m.vestCount & {{1u << PbrVestWildcardShift}}u) != 0u, vestPbrCh, bodyUnswizzled, (m.vestCount & {{1u << PbrVestMaskShift}}u) != 0u, pbrEmMult, m.shirtColour.rgb, m.diffuseChannel.x, uv, albedo, nm, gloss, skin, sheen, vestCover, metal, eyeGlow, surfaceAo);
                if ((m.vestCount & 2u) != 0u) vest(m.tex[12], m.tex[13], m.tex[14], flag(f, 4096u), (m.vestCount & {{1u << (PbrVestWildcardShift + 1)}}u) != 0u, vestPbrCh, bodyUnswizzled, (m.vestCount & {{1u << (PbrVestMaskShift + 1)}}u) != 0u, pbrEmMult, m.shirtColour.rgb, m.diffuseChannel.y, uv, albedo, nm, gloss, skin, sheen, vestCover, metal, eyeGlow, surfaceAo);
                if ((m.vestCount & 4u) != 0u) vest(m.tex[15], m.tex[16], m.tex[17], flag(f, 8192u), (m.vestCount & {{1u << (PbrVestWildcardShift + 2)}}u) != 0u, vestPbrCh, bodyUnswizzled, (m.vestCount & {{1u << (PbrVestMaskShift + 2)}}u) != 0u, pbrEmMult, m.shirtColour.rgb, m.diffuseChannel.z, uv, albedo, nm, gloss, skin, sheen, vestCover, metal, eyeGlow, surfaceAo);
                #else
                if ((m.vestCount & 1u) != 0u) vest(m.tex[9], m.tex[10], m.tex[11], flag(f, 2048u), m.shirtColour.rgb, m.diffuseChannel.x, uv, albedo, nm, gloss, skin, sheen, vestCover);
                if ((m.vestCount & 2u) != 0u) vest(m.tex[12], m.tex[13], m.tex[14], flag(f, 4096u), m.shirtColour.rgb, m.diffuseChannel.y, uv, albedo, nm, gloss, skin, sheen, vestCover);
                if ((m.vestCount & 4u) != 0u) vest(m.tex[15], m.tex[16], m.tex[17], flag(f, 8192u), m.shirtColour.rgb, m.diffuseChannel.z, uv, albedo, nm, gloss, skin, sheen, vestCover);
                #endif
                bool hasMask = uv.y < 0.0 ? flag(f, 32u) : flag(f, 64u);
                float bodyClothing = clamp(vestCover + (hasMask ? 1.0 - clamp(tone, 0.0, 1.0) : 0.0), 0.0, 1.0);
                bodyAbsorbs = flag(f, {{Animal}}u) ? 1.0 : 0.2 + 0.8 * bodyClothing;
                bodyBare = flag(f, {{Mechanical}}u) ? 0.0 : 1.0 - bodyClothing;
                wetCloth = flag(f, {{Mechanical}}u) ? 0.0 : max(sheen, underwear * (1.0 - vestCover));
                #ifndef CHAR_PBR_MASKS
                swizzled = true;                          // character normals: X in alpha, Y in green
                #else
                if (!isPbr) swizzled = true;              // vanilla bodies force swizzled XY; PBR bodies respect texture's own BC5/DXT5nm swizzle flag
                #endif
            }
            else
            {
                // An icon's missing texture map is white (the game binds a white texture); the world's items show grey.
                vec4 d = flag(f, 1u) ? TEXG(m.tex[0], uv, vUvGx, vUvGy) : icon ? vec4(1.0) : vec4(0.72, 0.72, 0.72, 0.2);
                if (flag(f, 524288u)) d.rgb *= vColour.rgb;
                bool clip = flag(f, 512u);
                if (flag(f, 2u) || clip) nm = TEXG(m.tex[1], uv, vUvGx, vUvGy);
                #ifdef CHAR_PBR_MASKS
                bool hasMask = flag(f, 1024u) || flag(f, {{MetalMapFlag}}u);
                vec4 cm = hasMask ? TEXG(m.tex[2], uv, vUvGx, vUvGy) : vec4(0.0, 0.0, 0.0, 1.0);
                #else
                vec3 cm = flag(f, 1024u) ? TEXG(m.tex[2], uv, vUvGx, vUvGy).rgb : vec3(0.0);
                #endif
                // Inventory RTT materials reject at 0.5; worn clothing retains its separate 0.6 threshold.
                cut = clip && nm.a < (view.fogDistance < 0.0 ? 0.5 : 0.6);
                if (glass)
                {
                    opacity = tex(m.tex[{{SlotOpacity}}], uv).r;
                    if (pc.seeThrough == 1u || (pc.seeThrough == 0u && opacityDither() >= opacity)) cut = true;
                }
                if (flag(f, 1024u))
                {
                    float intensity = dot(d.rgb, vec3(1.0 / 3.0));
                    #ifdef CHAR_PBR_MASKS
                    float wDye = (isPbr && hasWildcard) ? pbrPick(cm, (pbrCh >> 13u) & 7u, 0.0) : 0.0;
                    vec2 dyeMask = (isPbr && hasWildcard) ? (wDye >= 0.5 ? vec2(0.0, (wDye - 0.5) * 2.0) : vec2(wDye * 2.0, 0.0)) : cm.rg;
                    #else
                    vec2 dyeMask = cm.rg;
                    #endif
                    d.rgb = mix(d.rgb, m.colour1.rgb * mix(intensity, 1.0, m.colour1.a), dyeMask.r);
                    d.rgb = mix(d.rgb, m.colour2.rgb * mix(intensity, 1.0, m.colour2.a), dyeMask.g);
                }
                albedo = d.rgb;
                // A worn item's material (the Skinned template, skin.hlsl) has glossMult 0: nothing sets it, so worn clothing is matte; an attached item with
                // its own mesh (the StaticObject template) keeps 1.
                #ifdef CHAR_PBR_MASKS
                gloss = flag(f, 16384u) && !isPbr ? 0.0 : d.a * m.shirtColour.w;
                if (flag(f, 16384u) && !flag(f, {{LimbMetal}}u)) wornGlossMap = d.a; else heldGlossMap = flag(f, {{LimbMetal}}u) && d.a > 0.97 ? 0.0 : d.a;
                if (isPbr)
                {
                    bool hasSlotOrm = (m.vestCount & {{HasOrmBit}}u) != 0u;
                    bool hasPbrTex = hasSlotOrm || (hasWildcard ? hasMask : flag(f, {{MetalMapFlag}}u));
                    if (hasPbrTex)
                    {
                        vec4 rawPbr = hasSlotOrm ? TEXG(m.tex[{{SlotOrm}}], uv, vUvGx, vUvGy) : cm;
                        surfaceAo = clamp(pbrPick(rawPbr, pbrCh & 7u, 1.0), 0.0, 1.0);
                        metal = clamp(pbrPick(rawPbr, (pbrCh >> 3u) & 7u, 0.0), 0.0, 1.0);
                        gloss = clamp(pbrPick(rawPbr, (pbrCh >> 6u) & 15u, d.a), 0.0, 1.0) * m.shirtColour.w;
                        eyeGlow = pbrPick(rawPbr, (pbrCh >> 10u) & 7u, 0.0) * pbrEmMult;
                    }
                    else if (((pbrCh >> 6u) & 15u) == 9u)
                    {
                        gloss = clamp(1.0 - d.a, 0.0, 1.0) * m.shirtColour.w;
                    }
                    if ((m.vestCount & {{HasEmissiveMapBit}}u) != 0u)
                        emissiveRgb = TEXG(m.tex[{{SlotEmissive}}], uv, vUvGx, vUvGy).rgb * pbrEmMult;
                    else if (eyeGlow == 0.0 && flag(f, {{Emissive}}u) && flag(f, 2u))
                        eyeGlow = (1.0 - nm.a) * 3.2;
                }
                else
                {
                    if (flag(f, 16384u) && flag(f, 1024u)) metal = cm.b;
                    if (flag(f, {{MetalMapFlag}}u)) metal = cm.r;
                    if (flag(f, {{Emissive}}u) && flag(f, 2u)) eyeGlow = (1.0 - nm.a) * 3.2;
                }
                #else
                gloss = flag(f, 16384u) ? 0.0 : d.a * m.shirtColour.w;
                if (flag(f, 16384u) && !flag(f, {{LimbMetal}}u)) wornGlossMap = d.a; else heldGlossMap = flag(f, {{LimbMetal}}u) && d.a > 0.97 ? 0.0 : d.a;   // a limb's opaque alpha: no gloss painted (a carved bone arm), nothing says it is metal
                if (flag(f, 16384u) && flag(f, 1024u)) metal = cm.b;
                if (flag(f, {{MetalMapFlag}}u)) metal = TEXG(m.tex[2], uv, vUvGx, vUvGy).r;
                if (flag(f, {{Emissive}}u) && flag(f, 2u)) eyeGlow = (1.0 - nm.a) * 3.2;
                #endif
                sheen = m.diffuseChannel.x * (1.0 - metal);
                wetCloth = sheen;
            }
            if (flag(f, 1048576u))
            {
                // character.hlsl "Bloodyness": the splatter map (bloody.png, wrapped) tinted with the race's blood colour, laid over the
                // albedo by its alpha. colour1.rgb: the blood colour; colour2.xy: the race's `blood horizontal` and `blood vertical`.
                vec2 bc = BLOOD_UV(vBlood, m.colour2.y, m.colour2.x);
                vec4 blood = TEXG(m.tex[19], bc, BLOOD_DX(m.colour2.y, m.colour2.x), BLOOD_DY(m.colour2.y, m.colour2.x)) * vec4(m.colour1.rgb, 1.0);
                float amount = vBloodAmount;
                albedo = mix(albedo, blood.rgb, clamp(blood.a - 1.0 + clamp(amount, 0.0, 1.0), 0.0, 1.0));
            }
            // Blood on gear (Meitou, optional; docs/game/blood-decals.md "On weapons and gear"). A worn item: the body's splatter over the item, by the blood of the body part the
            // vertex is skinned to, in the same mapping as the body (hairColour.rgb the race's blood colour, hairAlpha.xy its scales: an item has no hair). A weapon: the blade
            // (hairAlpha.xyz the axis towards the tip, hairMult.x the axis value at the hilt end, .y one over the length, .z the splatter's scale), the colour, amount and wetness
            // from the instance, thicker towards the tip.
            float gearCover = 0.0, gearGloss = 0.0, gearRise = 0.0;
            bool gearWorn = false;
            vec3 gearTint = vec3(0.0);   // a worn item: the wearer's blood colour
            vec3 gearFilm = vec3(0.0);   // a weapon: the colour of the blood lying on it
            float gearLies = 0.0;        // and how thick it lies
            if (flag(f, {{GearBloody}}u))
            {
                vec3 gearBlood = vec3(0.0);
                if (flag(f, 16384u))
                {
                    if (vBloodAmount > 0.0)
                    {
                        vec2 bc = BLOOD_UV(vBlood, m.hairAlpha.y, m.hairAlpha.x);
                        vec4 splat = TEXG(m.tex[19], bc, vbBloodQuad ? BLOOD_DX(m.hairAlpha.y, m.hairAlpha.x) : vec2(0.0),
                            vbBloodQuad ? BLOOD_DY(m.hairAlpha.y, m.hairAlpha.x) : vec2(0.0));
                        // A wounded part bleeds, so its blood is wet. What it does to the surface depends on the item, so it is laid below, once the item's gloss and
                        // metal are known.
                        gearLies = clamp(splat.a - 1.0 + vBloodAmount, 0.0, 1.0);
                        gearCover = smoothstep(0.0, 0.15, gearLies);
                        gearTint = m.hairColour.rgb;
                        gearRise = 0.006 * smoothstep(0.0, 0.6, gearLies);
                        gearWorn = true;
                    }
                }
                else if (vGear.a > 0.0)
                {
                    float along = (dot(vLocal, m.hairAlpha.xyz) - m.hairMult.x) * m.hairMult.y;
                    float blade = smoothstep(0.3, 0.5, along);
                    vec4 splat = TEXG(m.tex[19], (vLocal.xy + 0.5 * vLocal.zx) * m.hairMult.z, (vLocalGx.xy + 0.5 * vLocalGx.zx) * m.hairMult.z,
                        (vLocalGy.xy + 0.5 * vLocalGy.zx) * m.hairMult.z);
                    // As the body's: the splatter's own alpha is what shows at the full amount (spatters and runs, never a painted blade), a second, finer copy breaks its tiling.
                    float fine = TEXG(m.tex[19], (vLocal.yz + 0.5 * vLocal.xy) * m.hairMult.z * 2.7 + 0.37, (vLocalGx.yz + 0.5 * vLocalGx.xy) * m.hairMult.z * 2.7,
                        (vLocalGy.yz + 0.5 * vLocalGy.xy) * m.hairMult.z * 2.7).a;
                    float amount = min(vGear.a, 1.0) * mix(0.55, 1.0, smoothstep(0.4, 1.0, along));
                    float lies = clamp(mix(splat.a, splat.a * fine, 0.5) * 1.35 - 1.0 + amount, 0.0, 1.0) * blade;   // how thick the blood lies
                    // Wet blood is a film with an edge: opaque a little way in, a deep dark red, darker where it lies thick, and it stands on the steel with a rounded
                    // rim (gearRise, its height in world units) that catches the light. Dry it is thinner, flat, dull and brown (its colour comes dried). Tinted by the
                    // splatter map and blended thinly over steel it read as rust; as bright as the race's colour it turned orange in the sun.
                    gearCover = smoothstep(0.0, mix(0.35, 0.1, vGearFresh), lies) * mix(0.8, 1.0, vGearFresh);
                    gearBlood = vGear.rgb * mix(mix(0.6, 0.45, vGearFresh), mix(0.4, 0.16, vGearFresh), smoothstep(0.1, 0.7, lies));
                    gearGloss = mix(0.25, 0.94, vGearFresh);
                    gearRise = 0.006 * smoothstep(0.0, 0.6, lies) * vGearFresh;
                }
                gearFilm = gearBlood;   // laid below, over the metal
            }
            // A headless body's neck cap (NeckCap): uv is (0, 0) at its centre and 1 at the rim; colour1 the race's blood colour, the diffuse slot the splatter map.
            // Flesh: the fluid darkening into the cut, a bone at the centre. Mechanical (a robot race): a dark metal socket, its core darker, the fluid over it.
            float woundRelief = 0.0, woundMetal = 0.0, woundGloss = 0.0;
            if (flag(f, {{Wound}}u))
            {
                float r = length(uv);
                float splat = flag(f, 1u) ? TEXG(m.tex[0], uv * 0.5 + 0.5, vUvGx * 0.5, vUvGy * 0.5).a : 0.5;
                vec3 fluid = m.colour1.rgb;
                if (flag(f, {{Mechanical}}u))
                {
                    albedo = mix(vec3(0.17, 0.16, 0.15), vec3(0.05), 1.0 - smoothstep(0.25, 0.45, r));
                    albedo = mix(albedo, fluid, splat * 0.6 * smoothstep(0.3, 0.9, r));
                    gloss = 0.6;
                    metal = 0.85;
                }
                else
                {
                    // Flesh: wet, lumpy (the splatter map as its height, at two sizes), darker in its hollows and towards the middle; the bone dry and matte, its marrow dark.
                    float fine = flag(f, 1u) ? TEXG(m.tex[0], uv * 1.7 + 0.31, vUvGx * 1.7, vUvGy * 1.7).a : 0.5;
                    float lump = mix(splat, fine, 0.4);
                    albedo = mix(fluid * 0.3, fluid * 0.9, lump * smoothstep(0.0, 1.0, r));
                    // A paler layer under the skin at the rim; the bone's outline uneven, its marrow soft and dark.
                    albedo = mix(albedo, mix(fluid, vec3(0.85, 0.62, 0.50), 0.55), 0.7 * smoothstep(0.82, 0.97, r));
                    float rough = r + (lump - 0.5) * 0.12;
                    float bone = 1.0 - smoothstep(0.20, 0.26, rough), marrow = 1.0 - smoothstep(0.05, 0.14, rough);
                    albedo = mix(albedo, mix(vec3(0.78, 0.72, 0.60), fluid * 0.45, marrow * 0.8), bone);
                    gloss = mix(0.75, mix(0.3, 0.6, marrow), bone);
                    woundRelief = 1.0 - bone;
                }
                skin = 0.0;
                nm = vec4(0.5, 0.5, 1.0, 0.5);
                if (woundRelief > 0.0 && flag(f, 1u))
                {
                    const float e = 0.03;
                    float h0 = mix(splat, TEXG(m.tex[0], uv * 1.7 + 0.31, vUvGx * 1.7, vUvGy * 1.7).a, 0.4);
                    float hx = mix(TEXG(m.tex[0], (uv + vec2(e, 0.0)) * 0.5 + 0.5, vUvGx * 0.5, vUvGy * 0.5).a,
                        TEXG(m.tex[0], (uv + vec2(e, 0.0)) * 1.7 + 0.31, vUvGx * 1.7, vUvGy * 1.7).a, 0.4);
                    float hy = mix(TEXG(m.tex[0], (uv + vec2(0.0, e)) * 0.5 + 0.5, vUvGx * 0.5, vUvGy * 0.5).a,
                        TEXG(m.tex[0], (uv + vec2(0.0, e)) * 1.7 + 0.31, vUvGx * 1.7, vUvGy * 1.7).a, 0.4);
                    nm.xy = 0.5 + clamp(vec2(h0 - hx, h0 - hy) * 2.5 * woundRelief, -0.35, 0.35);
                }
                woundMetal = metal; woundGloss = gloss;
            }
            {{CharacterSurfaceHooks.Call()}}
            if (!overlay) surfaceAlpha = 1.0;   // only an overlay is blended
            else if (surfaceAlpha <= 0.002) DISCARD;
            if (cut) DISCARD;
            #ifdef TEXTURE_FEEDBACK
            recordCharFeedback(m, fbUvLod);
            #endif
            if (view.fogDistance == -5.0) { fragColour = vec4(0.0); return; }   // a studio depth draw (CharacterRenderer.Studio): the cut-outs only
            // The game writes character albedo darkened: 0.7 for bodies, heads and hair (character.hlsl DARKEN), 0.8 for worn items (skin.hlsl); not its icons (rtticons.hlsl,
            // a fog distance of -1).
            // An item attached with its own mesh (StaticObject, not Worn) is not darkened.
            #ifdef CHAR_PBR_MASKS
            if (!isPbr && (view.fogDistance > -0.5 || view.fogDistance < -1.5)) albedo *= m.shading != 0u ? 0.7 : flag(f, 16384u) ? 0.8 : 1.0;
            #else
            if (view.fogDistance > -0.5 || view.fogDistance < -1.5) albedo *= m.shading != 0u ? 0.7 : flag(f, 16384u) ? 0.8 : 1.0;
            #endif

            vec3 smoothNormal = n;
            if (flag(f, 2u) && m.shading != 2u && dot(vTangent.xyz, vTangent.xyz) > 1e-8)
            {
                vec3 t = normalize(vTangent.xyz - n * dot(n, vTangent.xyz));
                // cross(n, t) * w is the game's binormal (the mesh's BINORMAL times its w, Model.Build gameBinormals); worn items flip their maps' green (skin.hlsl), so
                // their binormal is the opposite; an icon's is cross(t, n) times the tangent's own w (rtticons, Model.Build tangentSign).
                vec3 b = (flag(f, 16384u) || icon ? cross(t, n) : cross(n, t)) * vTangent.w;
                vec3 tn;
                if (swizzled) { vec2 xy = vec2(nm.a, nm.g) * 2.0 - 1.0; tn = vec3(xy, sqrt(max(0.0, 1.0 - dot(xy, xy)))); }
                else tn = nm.xyz * 2.0 - 1.0;
                #ifdef CHAR_PBR_MASKS
                if ((m.vestCount & {{PbrOpenGlNormalsBit}}u) != 0u || (hasWildcard && m.shading == 1u && !swizzled)) tn.y = -tn.y;
                #endif
                n = normalize(t * tn.x + b * tn.y + n * tn.z);
            }

            // Lit as the world's other meshes are (Shaders.MeshFragment): the game's deferred lighting with the game's sky, else the simple model.
            vec3 v = normalize(view.eye - vWorld);
            gloss = clamp(gloss, 0.0, 1.0);
            // A worn plate's own metalness or a robot body's metal share (PartMaterial.Sheen), -1 for none.
            bool robotBody = m.shading == 1u && flag(f, {{Mechanical}}u);
            float wornMetal = flag(f, {{ArmourMetalFlag}}u) || robotBody ? m.diffuseChannel.w : -1.0;
            #ifdef CHAR_PBR_MASKS
            if ((surfaceParts & 16u) != 0u && !isPbr) metal = surfaceMetal(metal, albedo, gloss, m.shading, flag(f, {{Mechanical}}u), (flag(f, 16384u) && !flag(f, {{ArmourMetalFlag}}u) && !flag(f, {{LimbMetal}}u)) || flag(f, {{ScabbardFlag}}u) || flag(f, {{MetalMapFlag}}u), flag(f, {{MetalMapFlag}}u), wornGlossMap, heldGlossMap, wornMetal);
            else if (isPbr) { metalShare = metal; metalTint = pow(clamp(albedo, 0.0, 1.0), vec3(0.75)); metalGloss = gloss; }
            #else
            if ((surfaceParts & 16u) != 0u) metal = surfaceMetal(metal, albedo, gloss, m.shading, flag(f, {{Mechanical}}u), (flag(f, 16384u) && !flag(f, {{ArmourMetalFlag}}u) && !flag(f, {{LimbMetal}}u)) || flag(f, {{ScabbardFlag}}u) || flag(f, {{MetalMapFlag}}u), flag(f, {{MetalMapFlag}}u), wornGlossMap, heldGlossMap, wornMetal);
            #endif
            PROBE_BARE
            if (gearCover > 0.0)   // blood on a blade or plate is no metal: wet, then dry
            {
                float lies = gearCover;   // how much of the fragment the film takes
                if (gearWorn)
                {
                    // On plate, lacquer and hard leather the blood lies as on a blade: an opaque deep film with an edge, shining. Cloth takes it in: a stain with a soft
                    // edge that dyes the weave (the cloth's own pattern stays), darker where more went in, hardly shinier. Laid as a film on cloth it read as paint.
                    float hard = max(metal, smoothstep(0.3, 0.6, gloss)), thick = smoothstep(0.1, 0.7, gearLies);
                    float soak = smoothstep(0.0, 0.45, gearLies);
                    vec3 dye = gearTint / max(max(gearTint.r, max(gearTint.g, gearTint.b)), 0.05);
                    albedo = mix(albedo, albedo * dye * mix(0.6, 0.3, thick), soak * (1.0 - hard));
                    gearFilm = gearTint * 0.8 * mix(0.45, 0.16, thick);   // 0.8: the worn items' darkening
                    lies = gearCover * hard;
                    gearCover = mix(soak, gearCover, hard);
                    gearGloss = mix(max(gloss, 0.4), 0.92, hard);
                    gearRise *= hard;
                }
                PROBE_FILM(lies)
                // The film lies on top of the metal, after the metal's estimate (which saw the clean surface). The lighting has one albedo, the reflection's colour
                // where the fragment is metal and the diffuse colour where it is not: mixing steel and blood in it made a pale red metal, pink in the light. So the
                // albedo is set to what gives the right diffuse light (the film's, over what the bare part had) at the metalness left bare; under any film the bare
                // metal's reflection takes the blood's colour, as seen through it. The step this leaves at the film's edge is spread over a pixel and a half.
                if (lies > 0.0)
                {
                    float bare = metal * (1.0 - lies);
                    vec3 over = (albedo * (1.0 - metal) * (1.0 - lies) + gearFilm * lies) / max(1.0 - bare, 1e-3);
                    albedo = mix(albedo, over, clamp(lies / max(FWIDTH(lies, abs(vbPartner(vbFilmQuad, vbLiesX, lies, vbSx)) + abs(vbPartner(vbFilmQuad, vbLiesY, lies, vbSy))) * 1.5, 0.02), 0.0, 1.0));
                    metal = bare;
                    metalShare *= 1.0 - lies;
                }
                gloss = mix(gloss, gearGloss, gearCover);
                if (gearRise > 0.0)   // the wet film's surface: the normal leans down its slope
                {
                    vec3 px = DFDX(vWorld, vbRiseQuad ? vWorldDx : vec3(0.0)), py = DFDY(vWorld, vbRiseQuad ? vWorldDy : vec3(0.0)), r1 = cross(py, n), r2 = cross(n, px);
                    float det = dot(px, r1);
                    vec3 slope = sign(det) * (DFDX(gearRise, vbPartner(vbRiseQuad, vbRiseX, gearRise, vbSx)) * r1 + DFDY(gearRise, vbPartner(vbRiseQuad, vbRiseY, gearRise, vbSy)) * r2)
                        / max(abs(det), 1e-9);
                    n = normalize(n - slope * min(1.0, 0.45 / max(length(slope), 1e-4)));   // no steeper than a drop's edge: a hard step in the map drew an outline
                }
            }
            PROBE_END
            {{ShowMetalCode}}
            // A mod's tint (docs/modding.md "Glow"): the albedo blended towards its colour before it is lit, with the blade mask only over the blade.
            if (abs(vGlow.a) >= 100.0)
            {
                float tintMask = vGlow.a < 0.0 ? smoothstep(0.25, 0.4, (dot(vLocal, m.hairAlpha.xyz) - m.hairMult.x) * m.hairMult.y) : 1.0;
                albedo = mix(albedo, vGlow.rgb, (abs(vGlow.a) - 100.0) * tintMask);
            }
            if (flag(f, {{Wound}}u)) { metal = woundMetal; gloss = woundGloss; }   // not what the metal estimate made of it: a pale bone is no bare metal
            float eyeMask = m.shading == 1u && !flag(f, {{Mechanical}}u) && !flag(f, {{Animal}}u)
                ? eyeOf(uv.y, headTone, headGloss, curvature, 1.0) : 0.0;
            skin *= 1.0 - eyeMask;
            if ((surfaceParts & 8u) != 0u) eyeShare = eyeMask;
            bodyBare *= 1.0 - eyeMask;
            float dryGloss = gloss;
            // Below 0 on a body whose gloss map passes 0.5 (a skin texture without an alpha channel, a robot's bare metal): makeWet then takes the gloss towards 0.5,
            // dry too (character.hlsl, creature.hlsl). An item's (skin.hlsl on glossMult 0, objects.hlsl) is never below 0.
            float absorbance = m.shading == 1u ? (1.0 - 2.0 * gloss) * bodyAbsorbs : max(1.0 - 2.0 * gloss, 0.0);
            #ifdef CHAR_PBR_MASKS
            float wetMetal = (isPbr || surfaceOn) ? metal : 0.0;
            #else
            float wetMetal = surfaceOn ? metal : 0.0;
            #endif
            if (m.shading != 2u) wetSurface(albedo, gloss, wetMetal, bodyBare, wetCloth, vSoak, absorbance);
            if (m.shading == 1u) gloss *= mix(1.0, 0.4, max(hairCover, beardCover));   // character.hlsl: stop painted hair/beard being shiny
            if ((surfaceParts & 4u) != 0u && m.shading != 2u) skinMicro(n, gloss, dryGloss, skin, vSoak);
            if ((surfaceParts & 32u) != 0u && m.shading != 2u) wetBeads(n, albedo, gloss, dryGloss, wetMetal, bodyBare, vSoak);
            if ((surfaceParts & 1u) != 0u && m.shading == 2u) hairSurface(n, v, albedo, gloss, flag(f, {{Strands}}u));
            surfaceNormal = n; surfaceView = v;
            hairShare = m.shading == 2u ? 1.0 : max(hairCover, beardCover);
            surfaceAlbedo = clamp(albedo, 0.0, 1.0);
            float wetAmt = view.fogDistance > 0.0 && uWeatherWet.w <= vWorld.y ? max(vInterior == 0u ? uWeatherWet.x : 0.0, vSoak) : 0.0;
            // Bare skin's own lobe stays at measured skin roughness (~0.50) while wet skin adds a thin water-film clearcoat in skinLight,
            // keeping envSpecular's gloss low so wet limbs do not look like glossy plastic.
            skinRoughness = clamp(min({{F(SkinRoughness)}}, 1.0 - clamp(gloss, 0.0, 1.0) * 0.99) + skinRoughnessBias, 0.12, 0.72);
            clothSheen = (surfaceParts & 2u) != 0u ? sheen * 0.25 * (1.0 - 0.7 * wetAmt) : 0.0;
            clothTint = sqrt(clamp(albedo, 0.0, 1.0));
            vec3 colour;
            giInterior = vInterior != 0u;
            skinGeometric = smoothNormal; skinCurvature = curvature; skinShare = skin; skinAlbedo = albedo;
            // Held to the bake's range: a multisampled target (the water's reflection) shades a pixel at its centre, outside a thin triangle that covers
            // only a sample of it, where the thickness extrapolates below 0 and the light through it (exp(-t / 0.05)) grows without bound: an ear or a
            // finger of a few pixels flashed white and orange in the water at night (#1704).
            skinThickness = clamp(vThickness, 0.0, {{F(CharacterContent.MaxThickness)}});
            atmoMetalness = metal;
            #ifdef CHAR_PBR_MASKS
            atmoAo = surfaceAo;
            #endif
            atmoReceiver = 3;
            if (view.fogDistance > 0.0 && uAtmoParams.x > 0.5)
            {
                vec3 sunDiffuse = skinDiffuse(n, smoothNormal, uAtmoLight.xyz, curvature, skin, albedo);
                skinSunBand = sunDiffuse - clamp(dot(n, uAtmoLight.xyz), 0.0, 1.0);
                colour = kenshiLight(albedo, n, v, gloss, vWorld, sunDiffuse);
                // Hair is no character receiver (kenshiLight's bit 19): its cards shadow each other into black, and its own shading has no single surface.
                // It says it is hair instead (bit 21), which the lamps' rays alone read: they leave past its own cards (LampShadowShaders lampLift), so a
                // hat, the head and the room still take a lamp from it. Unshadowed, a beard glowed in a face a hat kept dark.
                // Skin tells the lamp pass its share and its row of the scattering table (bits 28-31 and 20-27), for the band to be taken back with a blocked lamp's light.
                // Non-skin pixels (bits 28-31 == 0) pack worn in bit 20 (CharacterOcclusionPass, TracedSunShaders, LampShadowShaders), gloss in 5 bits
                // (z[28..31] + w[27], 1..31 -> 0..1), and metal specular colour in 6 bits per channel (z[16..21], z[22..27], w[21..26], sqrt-encoded; 0 dielectric)
                // so LampShadowShaders rebuilds metallic highlights in their own hue instead of subtracting achromatic luminance and leaving red in shadows.
                uint skinBits = uint(clamp(skin, 0.0, 1.0) * 15.0 + 0.5);
                if (m.shading == 2u) giAlbedoOut.w = (giAlbedoOut.w & ~524288u) | 2097152u;
                else if ((giAlbedoOut.w & 524288u) != 0u && skinBits == 0u)
                {
                    uint g = uint(clamp(mix(gloss, 0.95, eyeShare), 0.0, 1.0) * 30.0 + 0.5) + 1u;
                    giAlbedoOut.z |= (g & 15u) << 28;
                    giAlbedoOut.w |= (flag(f, 16384u) ? 1048576u : 0u) | ((g >> 4) << 27);
                    if (metal > 0.0)
                    {
                        uvec3 s = max(uvec3(sqrt(clamp(mix(vec3(0.04), albedo, metal), 0.0, 1.0)) * 63.0 + 0.5), uvec3(1u));
                        giAlbedoOut.z |= (s.r << 16) | (s.g << 22);
                        giAlbedoOut.w |= s.b << 21;
                    }
                }
                else if ((giAlbedoOut.w & 524288u) != 0u)
                    giAlbedoOut.w |= (uint(sqrt(clamp(min(curvature, 2.0) * {{F(SkinCurvatureScale)}}, 0.0, 1.0)) * 255.0 + 0.5) << 20) | (skinBits << 28);
            }
            #ifndef CHAR_WORLD_ONLY
            // The studio (Meitou, the previewsun switch; the editor's stage and the portraits, a fog distance of -4): a fixed warm sun and a sky over a sunlit
            // ground, so the still shows form without depending on the hour it was drawn (docs/character-renderer.md "Meitou stage and portraits").
            else if (view.fogDistance == -4.0)
            {
                vec3 l = normalize(view.lightDir);
                const vec3 studioSun = vec3(1.0, 0.92, 0.80) * 1.9;
                float shade = studioShadow(vWorld, n, l);
                if (surfaceOn) albedo *= 1.0 - metalShare;   // a metal's colour is in its reflections (surfaceAmbient, metalLight)
                vec3 diffSkin = skinDiffuse(n, smoothNormal, l, curvature, skin, albedo);
                // The sky above (cool) and the sunlit sand below (warm bounce), by the normal's height.
                vec3 h = normalize(l + v);
                float diff = max(dot(n, l), 0.0);
                float spec = pow(max(dot(n, h), 0.0), 8.0 + 56.0 * gloss) * gloss * 0.6 * (1.0 - eyeShare);
                // The sky's light where the character leaves it open (the large shapes: a hood over the face), the screen's occlusion for the folds.
                float skyOpen = studioSky(vWorld, n) * mix(1.0, studioOcclusion(), 0.6);
                #ifdef CHAR_PBR_MASKS
                skyOpen *= surfaceAo;
                #endif
                colour = albedo * (studioAmbient(n, skyOpen) + diffSkin * studioSun * shade) + spec * diff * studioSun * shade;
                if (surfaceOn) colour += surfaceSpecular(l) * studioSun * shade + surfaceAmbient(studioAmbient(n, skyOpen));
                {{(Environment.GetEnvironmentVariable("MEITOU_STUDIO_DEBUG") == "1" ? "colour = vec3(shade, studioSky(vWorld, n), studioOcclusion());" : "")}}
            }
            // The game's rtt.hlsl: the portrait key (-6) and the character editor's override (-2, or -3 for the enhanced stage).
            else if (view.fogDistance < -1.5)
            {
                vec3 l = normalize(view.lightDir);
                bool hdr = view.fogDistance < -2.5;
                float key = view.fogDistance == {{F(CharacterRenderer.PortraitKeyView)}} ? 0.7 : 0.6;
                colour = rttLight(albedo, n, v, l, gloss, hdr, skinDiffuse(n, smoothNormal, l, curvature, hdr ? skin : 0.0, albedo), key, 1.0 - eyeShare);
                if (surfaceOn) colour += surfaceSpecular(l) * key * 0.5;
            }
            else if (view.fogDistance < 0.0)
            {
                // An inventory icon (CharacterRenderer.DrawIcon, a negative fog distance): the game's rtticons.hlsl, one white punctual light along the view axis and no ambient
                // (CalcPunctualLight: diffuse = pi * N.L * (1 - mean specular colour), GGX specular for roughness 1 - 0.99 * gloss, specular colour 0.4). The game stores that linear
                // result as it is in an 8-bit target, so the icon target is UNORM, not sRGB (the lit values match the saved pictures: backpack mean 133 102 77 computed, 142 114 91 saved).
                // The game's REFLECTION term lerps the albedo towards its cube (the reflectionMap alias) by gloss^2; which cube the game binds is unknown, and a constant mid
                // grey fits its saved pictures (docs/game/ui-screens.md "Item icons"). rtticons.hlsl negates the
                // normal, the light and -normalize(world position) together, so with the normal unnegated here the view vector is +normalize of the world position:
                // from the item's origin, not to the camera.
                const float PI = 3.14159265;
                albedo = mix(albedo, vec3(0.5), gloss * gloss);
                vec3 l = normalize(view.lightDir);
                vec3 hv = normalize(normalize(vWorld) + l);
                float nl = clamp(dot(n, l), 0.0, 1.0), lh = clamp(dot(l, hv), 0.0, 1.0), nh = clamp(dot(n, hv), 0.0, 1.0);
                float rough = 1.0 - gloss * 0.99, alpha = rough * rough, alphaSqr = alpha * alpha;
                float denom = max(1e-6, nh * nh * (alphaSqr - 1.0) + 1.0);
                float D = alphaSqr / (PI * denom * denom);
                float fresnel = exp2((-5.55473 * lh - 6.98316) * lh);
                float k = alpha * 0.5, k2 = k * k, vis = 1.0 / (lh * lh * (1.0 - k2) + k2);
                float fv = (0.4 + (1.0 - 0.4) * fresnel) * vis;
                float specular = nl * D * fv / PI;
                colour = clamp(albedo * PI * nl * 0.6 + specular, 0.0, 1.0);
            }
            #endif
            else
            {
                vec3 l = normalize(view.lightDir);
                float diff = max(dot(n, l), 0.0);
                vec3 diffSkin = skinDiffuse(n, smoothNormal, l, curvature, skin, albedo);
                vec3 ambient = mix(vec3(0.22, 0.20, 0.18), vec3(0.42, 0.45, 0.50), 0.5 + 0.5 * n.y);
                vec3 h = normalize(l + v);
                float spec = pow(max(dot(n, h), 0.0), 8.0 + 56.0 * gloss) * gloss * 0.5 * (1.0 - eyeShare);
                vec3 sunLight = vec3(1.0, 0.97, 0.92);
                colour = albedo * (ambient + diffSkin * sunLight) + spec * diff * sunLight;
                if (surfaceOn) colour += surfaceSpecular(l) * sunLight;
            }
            // A mod's glow (docs/modding.md "Glow"): light of its own, brighter at the silhouette so the edge burns; with the blade mask only over the blood's blade
            // (the far 70% of a held weapon mesh's long axis).
            if (vGlow.a != 0.0 && abs(vGlow.a) < 100.0)
            {
                float glowMask = vGlow.a < 0.0 ? smoothstep(0.25, 0.4, (dot(vLocal, m.hairAlpha.xyz) - m.hairMult.x) * m.hairMult.y) : 1.0;
                float glowRim = 1.0 - max(dot(n, v), 0.0);
                colour += vGlow.rgb * abs(vGlow.a) * glowMask * (0.7 + 0.6 * glowRim * glowRim);
            }
            #ifdef CHAR_PBR_MASKS
            if (!icon) colour += albedo * eyeGlow + emissiveRgb;   // glowing eyes, EMISSIVE items and RGB emissive maps; icons (rtticons.hlsl) have none
            #else
            if (!icon) colour += albedo * eyeGlow;   // glowing eyes and EMISSIVE items, after the light; icons (rtticons.hlsl) have none
            #endif
            {{CharacterSurfaceHooks.EmissiveCall()}}
            // A presentation fill (CharacterRenderer.Fill, 0 in play): ambient light, stronger towards the silhouette as a back light rims it.
            if (view.fogDistance > 0.0 && dot(pc.fill.rgb, pc.fill.rgb) > 0.0)
            {
                float fillRim = 1.0 - max(dot(n, v), 0.0);
                colour += albedo * pc.fill.rgb * (1.0 + 2.0 * fillRim * fillRim * fillRim);
            }
            if (view.fogDistance > 0.0) colour = atmoApply(colour, view.eye, vWorld);
            fragColour = vec4(colour, (pc.seeThrough == 2u ? opacity : 1.0) * surfaceAlpha);
        }
        """;

    /// <summary>
    /// The sun's shadow caster: the cut-outs of <see cref="Fragment"/> (hair cards, worn cloth) and the game's caster bias.
    /// </summary>
    public static string DepthFragment()
    {
        string stock = NativeShaders.DepthFragment;
        const string stockMain = "void main() { shadowWriteDepth(); }";
        if (!stock.Contains(stockMain))
            throw new InvalidOperationException("CharacterShaders: the stock depth fragment changed");
        return stock.Replace(stockMain, "") + Structs + Lookup + """
        in vec2 vUv;
        flat in uint vMaterial;
        in float vHidden;
        void main()
        {
            if (vHidden > 0.0) discard;
            CharMaterial m = materials.items[vMaterial];
            uint f = m.flags;
            if ((f & 32768u) != 0u) discard;
            if ((m.vestCount & 65536u) != 0u) discard;   // a code mod's overlay (CharacterSurfaceHooks) writes no depth
            bool cut = false;
            if (m.shading == 2u && (f & 1u) != 0u)
                cut = dot(hairTex(m, vUv), m.alphaChannel) < m.alphaThreshold;
            else if (m.shading == 0u && (f & 512u) != 0u)
                cut = tex(m.tex[1], vUv).a < 0.6;
            if (seeThroughCut(m, vUv)) cut = true;
            if (cut) discard;
            shadowWriteDepth();
        }
        """;
    }

    /// <summary>
    /// The depth passes' vertex program: the colour pass's.
    /// </summary>
    public static string DepthVertex() => Vertex();

    /// <summary>
    /// The motion pass (<c>IWorldPostChain.ObjectMotion</c>): the character's own motion, as the grass writes its sway (UV units, this frame minus
    /// last, jitter removed), where the character is what the scene depth shows (<c>pc.depthIndex</c> carries the depth texture's bindless index in
    /// this pass).
    /// </summary>
    public static string MotionFragment() => "#version 450\n" + NativeShaders.Prelude(PushMembers) + Structs + Lookup + """
        in vec2 vUv;
        in vec4 vNow;
        in vec4 vPrevious;
        flat in uint vMaterial;
        in float vHidden;
        layout(location = 0) out vec4 fragColour;
        """ + DepthConvention.Glsl + MotionCamera.Glsl + MotionCamera.ShownGlsl + """
        void main()
        {
            if (vHidden > 0.0) discard;
            CharMaterial m = materials.items[vMaterial];
            uint f = m.flags;
            if ((f & 32768u) != 0u) discard;
            if ((m.vestCount & 65536u) != 0u) discard;   // a code mod's overlay (CharacterSurfaceHooks) writes no depth
            if (m.shading == 2u && (f & 1u) != 0u) { if (dot(hairTex(m, vUv), m.alphaChannel) < m.alphaThreshold) discard; }
            else if (m.shading == 0u && (f & 512u) != 0u) { if (tex(m.tex[1], vUv).a < 0.6) discard; }
            // A see-through item writes no depth where it is blended, so the stored depth is what lies behind it, which the test below rejects.
            float stored = texelFetch(textures2D[nonuniformEXT(pc.depthIndex)], ivec2(gl_FragCoord.xy), 0).r;
            if (!motionShown(stored, depthViewZ(gl_FragCoord.z, view.nearPlanes), view.nearPlanes)) discard;
            vec2 now = vNow.xy / vNow.w - view.jitterNdc;
            fragColour = vec4(motionUv(now, vPrevious, vec2(0.0)), 0.0, 0.0);
        }
        """;
}

/// <summary>
/// The C# side of <c>CharMaterial</c> (std430, 272 bytes): the part's textures by bindless index and its colours.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
struct CharacterMaterialRecord
{
    /// <summary>
    /// <see cref="VestCount"/> is a mask: bit i, vest layer i's textures are resident.
    /// </summary>
    public uint Shading, Flags, VestCount;
    /// <summary>
    /// A hair card's cut-out threshold (<see cref="PartMaterial.AlphaThreshold"/>).
    /// </summary>
    public float AlphaThreshold;
    /// <summary>
    /// The textures' bindless indices by slot (<see cref="CharacterShaders.TextureSlotCount"/>; the unused ones hold the stand-in).
    /// </summary>
    public TextureSlots Tex;
    /// <summary>
    /// The colours and channel selectors (<see cref="PartMaterial"/>); <c>ShirtColour.w</c> the gloss multiplier, <c>SkinTone.w</c> the muscle blend
    /// weight, <c>HairColour.w</c> the mipmap bias.
    /// </summary>
    public Vector4 ShirtColour, SkinTone, HairColour, HairAlpha, HairMult, BeardAlpha, DiffuseChannel, AlphaChannel, Colour1, Colour2;

    /// <summary>
    /// The record's size in bytes (std430: 16 header + 24×4 tex + 10×16 vec4 = 272 bytes, 16-byte aligned).
    /// </summary>
    public const int Size = 272;
}

/// <summary>
/// The record's texture indices, <see cref="CharacterShaders.TextureSlotCount"/> uints inline (<c>uint tex[]</c> in the shader).
/// </summary>
[InlineArray(CharacterShaders.TextureSlotCount)]
struct TextureSlots
{
    /// <summary>
    /// The first element of the inline array.
    /// </summary>
    uint _first;
}

/// <summary>
/// The C# side of the push block (<c>flatColour</c>, <c>depthIndex</c>, <c>fill</c>, <c>skinLut</c>): 36 bytes. <c>DepthIndex</c> is the scene depth
/// texture's bindless index in the motion pass and 0 otherwise.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
struct CharacterPush
{
    /// <summary>
    /// The flat colour (<c>flatColour</c>), which the colour program writes unshaded when <c>depthIndex</c> is not 0.
    /// </summary>
    public Vector3 FlatColour;
    /// <summary>
    /// The scene depth texture's bindless index in the motion pass, 0 otherwise.
    /// </summary>
    public uint DepthIndex;
    /// <summary>
    /// The colour pass's fill light (<see cref="CharacterRenderer.Fill"/>; w the <c>chars2</c> switch's parts,
    /// <see cref="CharacterRenderer.SurfaceParts"/>, 0 while it is off).
    /// </summary>
    public Vector4 Fill;
    /// <summary>
    /// The skin scattering table's bindless index (<see cref="SkinScattering"/>), 0 while the <c>skin</c> switch is Faithful.
    /// </summary>
    public uint SkinLut;
    /// <summary>
    /// How the colour program treats see-through items (<see cref="OpacityDither"/>): 0 dithered, 1 left out for the blended pass, 2 the blended
    /// pass, which draws nothing else.
    /// </summary>
    public uint SeeThrough;
}

/// <summary>
/// One instance (144 bytes): the model matrix whose rows the vertex program reads, the palette's first bone, the material's index, the morph base and
/// last frame's matrix.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
struct CharInstance
{
    /// <summary>
    /// The model matrix relative to the eye, whose rows the vertex program reads; the w column may carry the body's blood amounts.
    /// </summary>
    public Matrix4x4 Model;
    /// <summary>
    /// The palette's first bone, the material record's slot, the instance flags (<see cref="CharacterShaders.Headless"/> and the hide bits) and the
    /// morph base.
    /// </summary>
    public uint BoneBase, Material, Flags, MorphBase;
    /// <summary>
    /// Last frame's model matrix (the motion vectors' pass).
    /// </summary>
    public Matrix4x4 PreviousModel;

    /// <summary>
    /// The instance's size in bytes.
    /// </summary>
    public const int Size = 144;
}