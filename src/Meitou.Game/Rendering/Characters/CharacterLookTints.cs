using System.Numerics;
using System.Runtime.CompilerServices;
using Meitou.Data.Characters;

namespace Meitou.Game.Rendering.Characters;

/// <summary>
/// The code mods' colour tints on a person's skin (<see cref="CharacterAppearance.Tints"/>, docs/modding.md "Look extras"). A body material with
/// tints has the <see cref="Flag"/> and a companion record in the material table (<see cref="CharacterMaterialTable"/>), whose slot rides in the
/// body record's <c>alphaChannel.x</c> (a body never reads that field). The companion keeps the record's layout: <c>vestCount</c> the number of
/// tints, tint i's centre, radius and softness in <see cref="Shape"/>'s field, its colour and strength in <see cref="Colour"/>'s, its area and side
/// in <c>tex[2i]</c> and its lightness limit's bits in <c>tex[2i + 1]</c>. The code mods' images over the skin (<see cref="CharacterAppearance.Decals"/>)
/// ride in the same companion and set the same flag: image i's bindless index in <c>tex[8 + i]</c>, its area and blend in <c>tex[12 + i]</c>, its
/// strength's bits in <c>tex[16 + i]</c>, and a bit per image whose texture is resident in <c>vestCount</c> bits 8 to 11 (one still streaming in is
/// left out). Without an extras source (<see cref="ModLooks.HasExtras"/>) the shaders get none of this code, so they are as they were.
/// </summary>
internal static class CharacterLookTints
{
    /// <summary>
    /// The material flag of a body with tints (<see cref="CharacterMaterialRecord.Flags"/>; the other bits: <see cref="CharacterShaders"/>).
    /// </summary>
    public const uint Flag = 1u << 31;

    /// <summary>
    /// The companion's shading mode: never drawn.
    /// </summary>
    const uint ShadeTints = 3;

    /// <summary>
    /// The companion's first <c>tex</c> word of the images' indices, kinds and strengths (four words each).
    /// </summary>
    const int DecalIndexWord = 8, DecalKindWord = 12, DecalStrengthWord = 16;

    /// <summary>
    /// The shift of the resident images' bits in the companion's <c>vestCount</c>.
    /// </summary>
    const int DecalMaskShift = 8;

    /// <summary>
    /// The shader's functions, before <c>main</c>: <c>lookTints</c> lays a companion's tints over a body texel. A tint takes the texel's
    /// brightness (its largest channel) with the tint's hue and saturation, by its strength, fading out over the disk's outer softness and above
    /// its lightness limit. The head's texels sit at v -1..0 and are measured on the head texture (v + 1). Then each resident image over the texture
    /// it follows: multiplied into the colour or laid over it, by its alpha and strength. <c>lookDecalFeedback</c> asks for the images' mips as the
    /// body's own textures are asked for.
    /// </summary>
    public static string Functions => !ModLooks.HasExtras ? "" : """
        vec4 tintShape(CharMaterial t, uint i) { return i == 0u ? t.shirtColour : i == 1u ? t.hairColour : i == 2u ? t.hairMult : t.diffuseChannel; }
        vec4 tintColour(CharMaterial t, uint i) { return i == 0u ? t.skinTone : i == 1u ? t.hairAlpha : i == 2u ? t.beardAlpha : t.alphaChannel; }

        // The code mods' tints (CharacterLookTints): bind is the vertex in the mesh's own space, whose x tells the character's left from its right.
        void lookTints(CharMaterial t, vec2 uv, vec3 bind, inout vec3 c)
        {
            bool head = uv.y < 0.0;
            vec2 at = head ? uv + vec2(0.0, 1.0) : uv;
            for (uint i = 0u; i < min(t.vestCount & 7u, 4u); i++)
            {
                uint kind = t.tex[2u * i];
                if (((kind & 15u) == 1u) != head) continue;
                uint side = kind >> 4u;
                if ((side == 1u && bind.x < 0.0) || (side == 2u && bind.x > 0.0)) continue;
                vec4 shape = tintShape(t, i), colour = tintColour(t, i);
                float w = colour.a * (1.0 - smoothstep(1.0 - max(shape.w, 1e-3), 1.0, distance(at, shape.xy) / shape.z));
                float v = max(c.r, max(c.g, c.b));
                float limit = uintBitsToFloat(t.tex[2u * i + 1u]);
                if (limit < 1.0) w *= 1.0 - smoothstep(limit - 0.05, limit, v);
                c = mix(c, colour.rgb / max(max(colour.r, max(colour.g, colour.b)), 1e-4) * v, w);
            }

            // The code mods' images (CharacterLookTints): each covers the whole texture it follows, its alpha the coverage.
            for (uint i = 0u; i < 4u; i++)
            {
                if (((t.vestCount >> (8u + i)) & 1u) == 0u) continue;
                uint kind = t.tex[12u + i];
                if (((kind & 15u) == 1u) != head) continue;
                HALF vec4 d = TEXG(t.tex[8u + i], at, vUvGx, vUvGy);
                HALF float w = d.a * uintBitsToFloat(t.tex[16u + i]);
                c = mix(c, (kind >> 4u) == 0u ? c * d.rgb : d.rgb, w);
            }
        }
        """;

    /// <summary>
    /// The feedback's call for the images' textures, in the body's branch of <c>recordCharFeedback</c> (<c>m</c> the body's material, <c>fbReq</c>
    /// the level wanted).
    /// </summary>
    public static string FeedbackCall => !ModLooks.HasExtras
        ? ""
        : "if ((f & " + Flag + "u) != 0u) lookDecalFeedback(materials.items[uint(m.alphaChannel.x)], fbReq);";

    /// <summary>
    /// The feedback's function for the images' textures, after <c>recordCharTexSlot</c>.
    /// </summary>
    public static string FeedbackFunction => !ModLooks.HasExtras ? "" : """
        void lookDecalFeedback(CharMaterial t, uint req)
        {
            for (uint i = 0u; i < 4u; i++)
                if (((t.vestCount >> (8u + i)) & 1u) != 0u) recordCharTexSlot(t.tex[8u + i], req);
        }
        """;

    /// <summary>
    /// The shader's call, after the skin tone in the body's branch of <c>main</c>.
    /// </summary>
    public static string Call => !ModLooks.HasExtras
        ? ""
        : "if (flag(f, " + Flag + "u)) lookTints(materials.items[uint(m.alphaChannel.x)], uv, vBind, body.rgb);";

    /// <summary>
    /// Whether a body material needs the companion record: it has tints or images.
    /// </summary>
    public static bool Needed(PartMaterial m) => m.Tints.Count > 0 || m.Decals.Count > 0;

    /// <summary>
    /// The companion record of <paramref name="tints"/> (at most <see cref="ModLooks.MaxTints"/>) and <paramref name="decals"/> (at most
    /// <see cref="ModLooks.MaxDecals"/>) with their textures as <paramref name="bound"/>.
    /// </summary>
    public static CharacterMaterialRecord Record(IReadOnlyList<LookTint> tints, IReadOnlyList<LookDecal> decals, in CharacterLookDecals bound)
    {
        var r = Record(tints);
        int count = Math.Min(decals.Count, ModLooks.MaxDecals);
        for (int i = 0; i < count; i++)
        {
            if ((bound.Mask & (1u << i)) == 0) continue;

            r.Tex[DecalIndexWord + i] = bound.Index[i];
            r.Tex[DecalKindWord + i] = (uint)decals[i].Area | ((uint)decals[i].Blend << 4);
            r.Tex[DecalStrengthWord + i] = BitConverter.SingleToUInt32Bits(decals[i].Strength);
            r.VestCount |= 1u << (DecalMaskShift + i);
        }

        return r;
    }

    /// <summary>
    /// The companion record of <paramref name="tints"/> (at most <see cref="ModLooks.MaxTints"/>).
    /// </summary>
    public static CharacterMaterialRecord Record(IReadOnlyList<LookTint> tints)
    {
        var r = new CharacterMaterialRecord { Shading = ShadeTints, VestCount = (uint)Math.Min(tints.Count, ModLooks.MaxTints) };
        for (int i = 0; i < (int)r.VestCount; i++)
        {
            var t = tints[i];
            var shape = new Vector4(t.Centre, t.Radius, t.Softness);
            var colour = new Vector4(t.Colour, t.Strength);
            switch (i)
            {
                case 0: (r.ShirtColour, r.SkinTone) = (shape, colour); break;
                case 1: (r.HairColour, r.HairAlpha) = (shape, colour); break;
                case 2: (r.HairMult, r.BeardAlpha) = (shape, colour); break;
                default: (r.DiffuseChannel, r.AlphaChannel) = (shape, colour); break;
            }
            r.Tex[2 * i] = (uint)t.Area | ((uint)t.Side << 4);
            r.Tex[2 * i + 1] = BitConverter.SingleToUInt32Bits(t.MaxLightness);
        }

        return r;
    }
}

/// <summary>
/// A body's code mod images as its record was last written (<see cref="PartMaterial.Bound"/>): each image's bindless index and a bit per resident
/// one.
/// </summary>
internal struct CharacterLookDecals
{
    /// <summary>
    /// The images' bindless indices (the stand-in where not resident).
    /// </summary>
    public DecalIndices Index;

    /// <summary>
    /// A bit per image whose texture is resident.
    /// </summary>
    public uint Mask;

    /// <summary>
    /// Whether <paramref name="other"/> binds the same textures.
    /// </summary>
    public readonly bool Same(in CharacterLookDecals other)
    {
        if (Mask != other.Mask) return false;
        for (int i = 0; i < ModLooks.MaxDecals; i++)
            if (Index[i] != other.Index[i]) return false;

        return true;
    }
}

/// <summary>
/// One bindless index per image (<see cref="ModLooks.MaxDecals"/>).
/// </summary>
[InlineArray(ModLooks.MaxDecals)]
internal struct DecalIndices
{
    /// <summary>
    /// The first index.
    /// </summary>
    uint _first;
}
