using System.Text.Json;

namespace Meitou.Game.Rendering.Frame;

/// <summary>
/// Source of one PBR value. The numbers are shared with <see cref="PbrChannels.PickShader"/>.
/// </summary>
public enum PbrChannel : byte
{
    /// <summary>
    /// Use the material fallback (one for AO, diffuse alpha for gloss, zero otherwise).
    /// </summary>
    Default = 0,
    /// <summary>
    /// Mask red.
    /// </summary>
    R = 1,
    /// <summary>
    /// Mask green.
    /// </summary>
    G = 2,
    /// <summary>
    /// Mask blue.
    /// </summary>
    B = 3,
    /// <summary>
    /// Mask alpha.
    /// </summary>
    A = 4,
    /// <summary>
    /// One minus mask red.
    /// </summary>
    InvR = 5,
    /// <summary>
    /// One minus mask green.
    /// </summary>
    InvG = 6,
    /// <summary>
    /// One minus mask blue.
    /// </summary>
    InvB = 7,
    /// <summary>
    /// One minus mask alpha.
    /// </summary>
    InvA = 8,
    /// <summary>
    /// One minus diffuse alpha.
    /// </summary>
    InvDiffuseA = 9,
    /// <summary>
    /// Diffuse alpha, distinct from an unspecified channel even for gloss.
    /// </summary>
    DiffuseA = 10,
    /// <summary>
    /// Constant zero.
    /// </summary>
    Zero = 11,
    /// <summary>
    /// Constant one.
    /// </summary>
    One = 12,
}

/// <summary>
/// Five four-bit selectors shared by object and character shaders. A zero descriptor selects vanilla shading.
/// </summary>
public readonly record struct PbrChannels(uint Packed)
{
    #region Channel encoding

    /// <summary>
    /// Bit offsets of the selectors in the low 20 bits of the descriptor.
    /// </summary>
    const int AoShift = 0, MetallicShift = 4, GlossShift = 8, EmissiveShift = 12, WildcardShift = 16;

    /// <summary>
    /// Decodes a <see cref="PbrChannel"/> without dynamic vector indexing. Diffuse alpha and constants work even when no mask is resident.
    /// </summary>
    internal const string PickShader = """
        float pbrPick(vec4 mask, uint code, float diffuseAlpha, float fallback)
        {
            if (code == 9u) return 1.0 - diffuseAlpha;
            if (code == 10u) return diffuseAlpha;
            if (code == 11u) return 0.0;
            if (code == 12u) return 1.0;
            if (code == 0u || code > 8u) return fallback;

            uint channel = (code - 1u) & 3u;
            float value = channel < 2u
                ? (channel == 0u ? mask.r : mask.g)
                : (channel == 2u ? mask.b : mask.a);
            return code >= 5u ? 1.0 - value : value;
        }

        float pbrPick(vec4 mask, uint code, float diffuseAlpha, float fallback, bool hasMask)
        {
            if (!hasMask && code <= 8u) return fallback;
            return pbrPick(mask, code, diffuseAlpha, fallback);
        }

        // AO, metallic, gloss and scalar emission. The wildcard is sampled separately only where the material needs it.
        HALF vec4 pbrValues(vec4 mask, bool hasMask, uint channels, float diffuseAlpha, float defaultGloss)
        {
            return vec4(
                pbrPick(mask, channels & 15u, diffuseAlpha, 1.0, hasMask),
                pbrPick(mask, (channels >> 4u) & 15u, diffuseAlpha, 0.0, hasMask),
                pbrPick(mask, (channels >> 8u) & 15u, diffuseAlpha, defaultGloss, hasMask),
                pbrPick(mask, (channels >> 12u) & 15u, diffuseAlpha, 0.0, hasMask));
        }

        // True when the packed channel descriptor matches Kindrad's MEWA layout (with default or explicit diffuse.a gloss).
        bool pbrIsMewa(uint channels)
        {
            uint g = (channels >> 8u) & 15u;
            return (channels & 0xFF0FFu) == 204820u && (g == 0u || g == 10u);
        }

        """;

    /// <summary>
    /// Baked ambient occlusion.
    /// </summary>
    public PbrChannel Ao => At(AoShift);

    /// <summary>
    /// Metallic fraction.
    /// </summary>
    public PbrChannel Metallic => At(MetallicShift);

    /// <summary>
    /// Gloss, with any roughness inversion already encoded.
    /// </summary>
    public PbrChannel Gloss => At(GlossShift);

    /// <summary>
    /// Scalar emission applied to the albedo.
    /// </summary>
    public PbrChannel Emissive => At(EmissiveShift);

    /// <summary>
    /// Kenshi dye or skin tone mask.
    /// </summary>
    public PbrChannel Wildcard => At(WildcardShift);

    /// <summary>
    /// Whether the material uses PBR shading.
    /// </summary>
    public bool IsPbr => Packed != 0;

    /// <summary>
    /// Whether the material specifies a dye or skin tone source.
    /// </summary>
    public bool HasWildcard => Wildcard != PbrChannel.Default;

    /// <summary>
    /// Whether the material specifies a scalar emissive source.
    /// </summary>
    public bool HasMaskEmissive => Emissive != PbrChannel.Default;

    /// <summary>
    /// Packs the selectors for one material into the GPU descriptor.
    /// </summary>
    public static PbrChannels Pack(
        PbrChannel ao = PbrChannel.Default,
        PbrChannel metallic = PbrChannel.Default,
        PbrChannel gloss = PbrChannel.Default,
        PbrChannel emissive = PbrChannel.Default,
        PbrChannel wildcard = PbrChannel.Default) =>
        new(Encode(ao, AoShift) | Encode(metallic, MetallicShift) | Encode(gloss, GlossShift)
            | Encode(emissive, EmissiveShift) | Encode(wildcard, WildcardShift));

    /// <summary>
    /// Places a selector at its bit offset.
    /// </summary>
    static uint Encode(PbrChannel channel, int shift) => ((uint)channel & 15u) << shift;

    /// <summary>
    /// Reads the selector at a bit offset.
    /// </summary>
    PbrChannel At(int shift) => (PbrChannel)((Packed >> shift) & 15u);

    #endregion

    #region Presets

    /// <summary>
    /// Vanilla Kenshi.
    /// </summary>
    public static readonly PbrChannels None = new(0);

    /// <summary>
    /// ORM or ARM (glTF, Blender, Substance). Red stores AO, green roughness and blue metallic.
    /// </summary>
    public static readonly PbrChannels Orm = Pack(PbrChannel.R, PbrChannel.B, PbrChannel.InvG);

    /// <summary>
    /// Unreal RMA or RMAO. Red stores roughness, green metallic and blue AO.
    /// </summary>
    public static readonly PbrChannels Rma = Pack(PbrChannel.B, PbrChannel.G, PbrChannel.InvR);

    /// <summary>
    /// MRA or MRAO (Substance, Marmoset). Red stores metallic, green roughness and blue AO.
    /// </summary>
    public static readonly PbrChannels Mra = Pack(PbrChannel.B, PbrChannel.R, PbrChannel.InvG);

    /// <summary>
    /// MEWA. Red stores metallic, green emission, blue the wildcard mask and alpha AO. Diffuse alpha supplies gloss.
    /// </summary>
    public static readonly PbrChannels Mewa = Pack(PbrChannel.A, PbrChannel.R, PbrChannel.Default, PbrChannel.G, PbrChannel.B);

    /// <summary>
    /// Unity MetallicSmoothness. Red stores metallic and alpha gloss, with full AO.
    /// </summary>
    public static readonly PbrChannels MetallicSmoothness = Pack(PbrChannel.Default, PbrChannel.R, PbrChannel.A);

    /// <summary>
    /// Resolves an FCS or manifest layout name, including explicit vanilla opt-outs.
    /// </summary>
    public static bool TryParsePreset(string? text, out PbrChannels channels)
    {
        PbrChannels? preset = text?.Trim().ToLowerInvariant() switch
        {
            "orm" or "arm" => Orm,
            "rma" or "rmao" => Rma,
            "mra" or "mrao" => Mra,
            "mewa" => Mewa,
            "unity" or "metallicsmoothness" => MetallicSmoothness,
            "vanilla" or "none" => None,
            _ => null,
        };

        channels = preset ?? None;
        return preset.HasValue;
    }

    #endregion

    #region Manifest selectors

    /// <summary>
    /// Reads a manifest's optional <c>channels</c> object. A malformed entry rejects the whole mapping so no partial layout reaches a shader.
    /// </summary>
    public static bool TryParseJson(JsonElement obj, out PbrChannels channels)
    {
        try
        {
            channels = ParseJson(obj);
            return true;
        }
        catch (JsonException)
        {
            channels = None;
            return false;
        }
    }

    /// <summary>
    /// Read all selectors or give the manifest loader the reason the mapping is invalid.
    /// </summary>
    internal static PbrChannels ParseJson(JsonElement obj)
    {
        if (obj.ValueKind != JsonValueKind.Object) throw new JsonException("Expected an object for channels.");

        uint seen = 0;
        uint packed = 0;
        foreach (var property in obj.EnumerateObject())
        {
            string name = property.Name.Trim().ToLowerInvariant();
            int shift = Offset(name);
            if ((seen & (1u << shift)) != 0) throw new JsonException($"Duplicate PBR channel '{name}'.");

            seen |= 1u << shift;
            packed |= Encode(Selector(property, name == "roughness"), shift);
        }

        if (seen == 0) throw new JsonException("Expected at least one PBR channel.");

        return new PbrChannels(packed);
    }

    /// <summary>
    /// Maps aliases to the same output, including roughness and gloss which share one selector.
    /// </summary>
    static int Offset(string name) => name switch
    {
        "ao" or "occlusion" => AoShift,
        "metallic" or "metal" => MetallicShift,
        "gloss" or "smoothness" or "roughness" => GlossShift,
        "emissive" => EmissiveShift,
        "wildcard" or "dye" => WildcardShift,
        _ => throw new JsonException($"Unknown PBR channel '{name}'."),
    };

    /// <summary>
    /// Converts the source to a selector, cancelling an explicit inversion when converting roughness to gloss.
    /// </summary>
    static PbrChannel Selector(JsonProperty property, bool invert)
    {
        string source = Source(property);
        if (source == "none") return PbrChannel.Default;

        if (source.StartsWith("1-", StringComparison.Ordinal))
        {
            invert = !invert;
            source = source[2..];
        }

        return source switch
        {
            "r" or "red" => invert ? PbrChannel.InvR : PbrChannel.R,
            "g" or "green" => invert ? PbrChannel.InvG : PbrChannel.G,
            "b" or "blue" => invert ? PbrChannel.InvB : PbrChannel.B,
            "a" or "alpha" => invert ? PbrChannel.InvA : PbrChannel.A,
            "diffuse.a" or "base.a" or "albedo.a" => invert ? PbrChannel.InvDiffuseA : PbrChannel.DiffuseA,
            "0" => invert ? PbrChannel.One : PbrChannel.Zero,
            "1" => invert ? PbrChannel.Zero : PbrChannel.One,
            _ => throw new JsonException($"Invalid source for PBR channel '{property.Name}'."),
        };
    }

    /// <summary>
    /// Accepts named sources and both JSON numbers and strings for the two constants.
    /// </summary>
    static string Source(JsonProperty property)
    {
        var value = property.Value;
        if (value.ValueKind == JsonValueKind.String) return value.GetString()!.Trim().ToLowerInvariant().Replace(" ", "");

        if (value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out decimal number))
        {
            if (number == 0) return "0";
            if (number == 1) return "1";
        }

        throw new JsonException($"Expected a selector, 0 or 1 for PBR channel '{property.Name}'.");
    }

    #endregion
}
