using System.Text.Json;
using Meitou.Content;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Ogre;

namespace Meitou.Game.Rendering.Frame;

/// <summary>
/// Source channel selector inside a packed PBR mask (matches the GPU <c>pbrPick</c> encoding): 0 = default fallback, 1..4 = mask R/G/B/A,
/// 5..8 = inverted mask (1 - R/G/B/A), 9 = inverted diffuse alpha (1 - diffuse.a, gloss only).
/// </summary>
public enum PbrChannel : byte
{
    /// <summary>
    /// Default fallback: 1.0 for AO, 0.0 for metallic/emissive/wildcard, <c>diffuse.a</c> for gloss.
    /// </summary>
    Default = 0,
    /// <summary>Mask red channel (<c>mask.r</c>).</summary>
    R = 1,
    /// <summary>Mask green channel (<c>mask.g</c>).</summary>
    G = 2,
    /// <summary>Mask blue channel (<c>mask.b</c>).</summary>
    B = 3,
    /// <summary>Mask alpha channel (<c>mask.a</c>).</summary>
    A = 4,
    /// <summary>Inverted mask red (<c>1 - mask.r</c>).</summary>
    InvR = 5,
    /// <summary>Inverted mask green (<c>1 - mask.g</c>).</summary>
    InvG = 6,
    /// <summary>Inverted mask blue (<c>1 - mask.b</c>).</summary>
    InvB = 7,
    /// <summary>Inverted mask alpha (<c>1 - mask.a</c>).</summary>
    InvA = 8,
    /// <summary>Inverted diffuse alpha (<c>1 - diffuse.a</c>, gloss only).</summary>
    InvDiffuseA = 9,
}

/// <summary>
/// Generic 16-bit PBR channel descriptor passed directly to object and character shaders: encodes arbitrary channel packings (ORM, ARM, RMA, MRA,
/// MEWA, Unity MetallicSmoothness, or any custom <c>meitou.materials.json</c> <c>"channels"</c> mapping) with zero shader lookup arrays or Metal
/// register spills.
/// </summary>
/// <remarks>
/// Bit layout: bits 0..2 = AO (0..4), bits 3..5 = Metallic (0..4), bits 6..9 = Gloss (0..9), bits 10..12 = Emissive scalar (0..4),
/// bits 13..15 = Wildcard dye/skin-tone channel (0..4).
/// </remarks>
public readonly record struct PbrChannels(ushort Packed)
{
    /// <summary>Vanilla Kenshi (no PBR mask unpacking).</summary>
    public static readonly PbrChannels None = new(0);

    /// <summary>Standard glTF / Blender / Substance ORM (also ARM): R = AO, G = Roughness, B = Metallic.</summary>
    public static readonly PbrChannels Orm = Pack(PbrChannel.R, PbrChannel.B, PbrChannel.InvG);

    /// <summary>Unreal RMA / RMAO: R = Roughness, G = Metallic, B = AO.</summary>
    public static readonly PbrChannels Rma = Pack(PbrChannel.B, PbrChannel.G, PbrChannel.InvR);

    /// <summary>Substance / Marmoset MRA / MRAO: R = Metallic, G = Roughness, B = AO.</summary>
    public static readonly PbrChannels Mra = Pack(PbrChannel.B, PbrChannel.R, PbrChannel.InvG);

    /// <summary>Compact 4-channel Kenshi FCS mask (MEWA): R = Metallic, G = Emissive, B = Wildcard, A = AO, diffuse.a = Gloss.</summary>
    public static readonly PbrChannels Mewa = Pack(PbrChannel.A, PbrChannel.R, PbrChannel.Default, PbrChannel.G, PbrChannel.B);

    /// <summary>Unity MetallicSmoothness: R = Metallic, A = Smoothness/Gloss, AO = 1.</summary>
    public static readonly PbrChannels MetallicSmoothness = Pack(PbrChannel.Default, PbrChannel.R, PbrChannel.A);

    /// <summary>AO channel code (0..4).</summary>
    public PbrChannel Ao => (PbrChannel)(Packed & 7u);
    /// <summary>Metallic channel code (0..4).</summary>
    public PbrChannel Metallic => (PbrChannel)((Packed >> 3) & 7u);
    /// <summary>Gloss channel code (0..9; 0 = diffuse.a, 9 = 1 - diffuse.a).</summary>
    public PbrChannel Gloss => (PbrChannel)((Packed >> 6) & 15u);
    /// <summary>Monochrome emissive channel code in mask (0..4).</summary>
    public PbrChannel Emissive => (PbrChannel)((Packed >> 10) & 7u);
    /// <summary>Kenshi wildcard channel code (2-tone armour dye split at 0.5 / character skin-tone mask / vest dye; 0..4).</summary>
    public PbrChannel Wildcard => (PbrChannel)((Packed >> 13) & 7u);

    /// <summary>Whether any PBR channel mapping is active.</summary>
    public bool IsPbr => Packed != 0;

    /// <summary>Whether this packing uses a Kenshi wildcard channel in the colour/body/head mask slot (like MEWA).</summary>
    public bool HasWildcard => Wildcard != PbrChannel.Default;

    /// <summary>Whether this packing reads a scalar emissive channel from the mask texture.</summary>
    public bool HasMaskEmissive => Emissive != PbrChannel.Default;

    /// <summary>Packs five channel selectors into one 16-bit GPU descriptor.</summary>
    public static PbrChannels Pack(
        PbrChannel ao = PbrChannel.Default,
        PbrChannel metallic = PbrChannel.Default,
        PbrChannel gloss = PbrChannel.Default,
        PbrChannel emissive = PbrChannel.Default,
        PbrChannel wildcard = PbrChannel.Default)
    {
        uint v = ((uint)ao & 7u)
            | (((uint)metallic & 7u) << 3)
            | (((uint)gloss & 15u) << 6)
            | (((uint)emissive & 7u) << 10)
            | (((uint)wildcard & 7u) << 13);
        return new PbrChannels((ushort)v);
    }

    /// <summary>Parses a preset name (<c>orm</c>, <c>arm</c>, <c>rma</c>, <c>rmao</c>, <c>mra</c>, <c>mrao</c>, <c>mewa</c>, <c>unity</c>, <c>vanilla</c>).</summary>
    public static bool TryParsePreset(string? text, out PbrChannels channels)
    {
        channels = None;
        if (string.IsNullOrWhiteSpace(text)) return false;

        switch (text.Trim().ToLowerInvariant())
        {
            case "orm":
            case "arm":
                channels = Orm;
                return true;
            case "rma":
            case "rmao":
                channels = Rma;
                return true;
            case "mra":
            case "mrao":
                channels = Mra;
                return true;
            case "mewa":
                channels = Mewa;
                return true;
            case "unity":
            case "metallicsmoothness":
                channels = MetallicSmoothness;
                return true;
            case "vanilla":
            case "none":
                channels = None;
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Parses a generic <c>"channels"</c> JSON object (<c>ao</c>, <c>metallic</c>, <c>roughness</c> or <c>gloss</c>, <c>emissive</c>,
    /// <c>wildcard</c>). Accepts <c>r</c>/<c>g</c>/<c>b</c>/<c>a</c>, <c>1-r</c>..<c>1-a</c>, <c>diffuse.a</c>, <c>1-diffuse.a</c>, <c>0</c>,
    /// <c>1</c>, <c>none</c>.
    /// </summary>
    public static bool TryParseJson(JsonElement obj, out PbrChannels channels)
    {
        channels = None;
        if (obj.ValueKind != JsonValueKind.Object) return false;

        PbrChannel ao = PbrChannel.Default, metal = PbrChannel.Default, gloss = PbrChannel.Default,
            emissive = PbrChannel.Default, wildcard = PbrChannel.Default;
        bool any = false;

        if (ReadScalar(obj, "ao", out var c) || ReadScalar(obj, "occlusion", out c)) { ao = c; any = true; }
        if (ReadScalar(obj, "metallic", out c) || ReadScalar(obj, "metal", out c)) { metal = c; any = true; }
        if (ReadScalar(obj, "emissive", out c)) { emissive = c; any = true; }
        if (ReadScalar(obj, "wildcard", out c) || ReadScalar(obj, "dye", out c)) { wildcard = c; any = true; }

        if (ReadGloss(obj, "gloss", invert: false, out c) || ReadGloss(obj, "smoothness", invert: false, out c)) { gloss = c; any = true; }
        else if (ReadGloss(obj, "roughness", invert: true, out c)) { gloss = c; any = true; }

        if (!any) return false;
        channels = Pack(ao, metal, gloss, emissive, wildcard);
        return true;
    }

    /// <summary>Parses a mask-only scalar channel selector (<c>r</c>/<c>g</c>/<c>b</c>/<c>a</c>/<c>none</c>/<c>0</c>/<c>1</c>).</summary>
    static bool ReadScalar(JsonElement obj, string prop, out PbrChannel channel)
    {
        channel = PbrChannel.Default;
        if (!obj.TryGetProperty(prop, out var el) || el.ValueKind != JsonValueKind.String) return false;
        return TryParseMaskChannel(el.GetString(), out channel);
    }

    /// <summary>Parses a gloss or roughness selector (inverting automatically when read from <c>"roughness"</c>).</summary>
    static bool ReadGloss(JsonElement obj, string prop, bool invert, out PbrChannel channel)
    {
        channel = PbrChannel.Default;
        if (!obj.TryGetProperty(prop, out var el) || el.ValueKind != JsonValueKind.String) return false;
        string s = (el.GetString() ?? "").Trim().ToLowerInvariant().Replace(" ", "");
        if (s is "" or "none") return false;

        bool neg = false;
        if (s.StartsWith("1-", StringComparison.Ordinal))
        {
            neg = true;
            s = s[2..];
        }
        bool inv = neg ^ invert;

        channel = s switch
        {
            "r" or "red" => inv ? PbrChannel.InvR : PbrChannel.R,
            "g" or "green" => inv ? PbrChannel.InvG : PbrChannel.G,
            "b" or "blue" => inv ? PbrChannel.InvB : PbrChannel.B,
            "a" or "alpha" => inv ? PbrChannel.InvA : PbrChannel.A,
            "diffuse.a" or "base.a" or "albedo.a" => inv ? PbrChannel.InvDiffuseA : PbrChannel.Default,
            _ => PbrChannel.Default,
        };
        return s is "r" or "red" or "g" or "green" or "b" or "blue" or "a" or "alpha" or "diffuse.a" or "base.a" or "albedo.a";
    }

    /// <summary>Parses a single non-inverted RGBA mask channel name.</summary>
    static bool TryParseMaskChannel(string? text, out PbrChannel channel)
    {
        channel = PbrChannel.Default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        switch (text.Trim().ToLowerInvariant())
        {
            case "r":
            case "red":
                channel = PbrChannel.R;
                return true;
            case "g":
            case "green":
                channel = PbrChannel.G;
                return true;
            case "b":
            case "blue":
                channel = PbrChannel.B;
                return true;
            case "a":
            case "alpha":
                channel = PbrChannel.A;
                return true;
            case "none":
            case "0":
            case "1":
                channel = PbrChannel.Default;
                return true;
            default:
                return false;
        }
    }
}

/// <summary>
/// Tangent-space normal map green-channel polarity.
/// </summary>
public enum NormalSpace : byte
{
    /// <summary>DirectX green-down convention (vanilla Kenshi default).</summary>
    DirectX = 0,
    /// <summary>OpenGL green-up convention (flips tangent-space Y when decoding).</summary>
    OpenGl = 1,
}

/// <summary>
/// Resolved PBR configuration for one material record.
/// </summary>
public readonly record struct PbrMaterialSpec(
    PbrChannels Channels,
    NormalSpace Normals,
    float EmissiveMult,
    bool ExplicitFcs = false,
    bool ExplicitVanilla = false)
{
    /// <summary>Vanilla Kenshi default (no manifest or FCS override; eligible for auto-detected PBR sidecars).</summary>
    public static readonly PbrMaterialSpec Default = new(PbrChannels.None, NormalSpace.DirectX, PbrMaterialMode.DefaultRgbEmissiveMult);

    /// <summary>Whether this material uses PBR channel unpacking.</summary>
    public bool IsPbr => Channels.IsPbr;
}

/// <summary>
/// Unified generic PBR material discovery and configuration: auto-detects zero-config standard PBR sidecars (<c>*_orm</c>, <c>*_arm</c>,
/// <c>*_rma</c>, <c>*_mra</c>, <c>*_mewa</c>, and separate unpacked <c>*_ao</c>/<c>*_roughness</c>/<c>*_gloss</c>/<c>*_metallic</c> +
/// <c>*_emissive</c> maps packed on load) alongside generic custom <c>"channels"</c> manifests in <c>meitou.materials.json</c>, per-record FCS
/// overrides, or <c>--pbr-masks</c>. Vanilla Kenshi compiles out all PBR shader paths when no PBR assets are present.
/// </summary>
public static class PbrMaterialMode
{
    #region Configuration

    /// <summary>
    /// Optional per-mod material manifest file beside a mod's <c>.mod</c> file:
    /// <c>{ "scope": "mod" | "all", "layout": "orm"|"rma"|"mra"|"mewa"|"unity"|"vanilla", "channels": { ... }, "normalSpace": "directx"|"opengl", "emissiveMult": 4.8 }</c>
    /// (also accepts legacy <c>"pbrMasks": "mod" | "all" | true</c> as an alias for <c>layout: "mewa"</c>).
    /// </summary>
    public const string ManifestFile = "meitou.materials.json";

    /// <summary>Default emissive multiplier for scalar mask emissive channels (e.g. MEWA, matching Kindrad config: 4.8).</summary>
    public const float DefaultEmissiveMult = 4.8f;

    /// <summary>Default emissive multiplier for separate RGB <c>*_emissive</c> textures (matches vanilla Kenshi's HDR <c>EMISSIVE</c> scale: 3.2).</summary>
    public const float DefaultRgbEmissiveMult = 3.2f;

    /// <summary>JSON options allowing comments and trailing commas in <see cref="ManifestFile"/>.</summary>
    static readonly JsonDocumentOptions JsonOptions = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    /// <summary>
    /// Unambiguous PBR sidecar file-name stems that trigger compile-time PBR shader support at startup (excludes <c>_metalness</c> because
    /// vanilla Kenshi ships standalone <c>*_metalness</c> files).
    /// </summary>
    static readonly string[] SidecarTriggers =
    [
        "_orm.", "_arm.", "_rma.", "_rmao.", "_mra.", "_mrao.", "_mewa.",
        "_roughness.", "_metallic.", "_ao.", "_occlusion.", "_gloss.",
    ];

    /// <summary>Parsed manifest entry for one mod.</summary>
    readonly record struct ModManifest(PbrChannels Channels, NormalSpace? Normals, float? EmissiveMult, bool ExplicitVanilla);

    /// <summary>Active mod name -> per-mod material manifest (<c>"scope": "mod"</c>).</summary>
    static readonly Dictionary<string, ModManifest> ModManifests = new(StringComparer.Ordinal);

    /// <summary>Last-loaded total-conversion manifest (<c>"scope": "all"</c>), if any.</summary>
    static ModManifest? s_globalManifest;

    /// <summary>Backing flag for <see cref="AnyObjectPbr"/> (set during startup scan or studio setup before world shaders compile).</summary>
    static bool s_anyObjectPbr;

    /// <summary>Backing flag for <see cref="AnyCharacterPbr"/> (set during startup scan before character shaders compile).</summary>
    static bool s_anyCharacterPbr;

    /// <summary>Active <see cref="GameDatabase"/> passed to <see cref="Configure"/> for per-mod record ownership checks.</summary>
    static GameDatabase? s_database;

    /// <summary>Global session override (<c>--pbr-masks</c>): treats every loaded material as using <see cref="PbrChannels.Mewa"/>.</summary>
    public static bool Global { get; set; }

    /// <summary>Whether any loaded world object, building, map feature, weapon or studio material uses PBR (gates <c>#define OBJ_PBR_MASKS</c>).</summary>
    internal static bool AnyObjectPbr => Global || (s_globalManifest is { Channels.IsPbr: true }) || s_anyObjectPbr;

    /// <summary>Whether any loaded character, worn armour, vest, weapon or icon material uses PBR (gates <c>#define CHAR_PBR_MASKS</c>).</summary>
    internal static bool AnyCharacterPbr => Global || (s_globalManifest is { Channels.IsPbr: true }) || s_anyCharacterPbr;

    /// <summary>Marks that object shaders must compile <c>OBJ_PBR_MASKS</c> (used by graphics studio modes before world shaders build).</summary>
    internal static void MarkObjectPbr() => s_anyObjectPbr = true;

    /// <summary>Marks that character shaders must compile <c>CHAR_PBR_MASKS</c> (used before character shaders build).</summary>
    internal static void MarkCharacterPbr() => s_anyCharacterPbr = true;

    /// <summary>Default emissive multiplier for <paramref name="channels"/>.</summary>
    public static float DefaultEmissiveFor(PbrChannels channels) => channels.HasMaskEmissive ? DefaultEmissiveMult : DefaultRgbEmissiveMult;

    /// <summary>Quantizes an emissive multiplier into 8 bits (<c>1/16</c> steps, range <c>0..15.9375</c>) for <c>ObjectPush.Spare</c> bits 24..31.</summary>
    public static uint PackEmissiveMult8(float mult) => (uint)Math.Clamp((int)MathF.Round(mult * 16f), 0, 255);

    /// <summary>Quantizes an emissive multiplier into 7 bits (<c>1/8</c> steps, range <c>0..15.875</c>) for <c>CharMaterial.vestCount</c> bits 25..31.</summary>
    public static uint PackEmissiveMult7(float mult) => (uint)Math.Clamp((int)MathF.Round(mult * 8f), 0, 127);

    #endregion

    #region Discovery and queries

    /// <summary>
    /// Scans active mod <see cref="ManifestFile"/> descriptors, <paramref name="db"/> records, and PBR sidecars in
    /// <see cref="GameResources.For"/> once at load time (before world or character shader compilation) so <see cref="AnyObjectPbr"/> and
    /// <see cref="AnyCharacterPbr"/> are final ahead of <see cref="WorldShaderPrecompile"/>.
    /// </summary>
    public static void Configure(GameInstall? install, GameDatabase? db)
    {
        ModManifests.Clear();
        s_globalManifest = null;
        s_database = db;
        s_anyObjectPbr = false;
        s_anyCharacterPbr = false;

        if (install is not null)
        {
            LoadModManifests(install);
            if (HasAnyPbrSidecar(GameResources.For(install)))
            {
                s_anyObjectPbr = true;
                s_anyCharacterPbr = true;
            }
        }

        if (db is null) return;

        if (Global || s_globalManifest is { Channels.IsPbr: true })
        {
            s_anyObjectPbr = true;
            s_anyCharacterPbr = true;
            return;
        }

        if (s_anyObjectPbr && s_anyCharacterPbr) return;

        foreach (var record in db.Records.Values)
        {
            if (!Resolve(record).IsPbr) continue;

            switch (record.Type)
            {
                case FcsRecordType.MaterialSpec:
                case FcsRecordType.MapFeatures:
                    s_anyObjectPbr = true;
                    break;
                case FcsRecordType.Race:
                case FcsRecordType.Armour:
                    s_anyCharacterPbr = true;
                    break;
                case FcsRecordType.MaterialSpecsClothing:
                case FcsRecordType.MaterialSpecsWeapon:
                    s_anyObjectPbr = true;
                    s_anyCharacterPbr = true;
                    break;
            }

            if (s_anyObjectPbr && s_anyCharacterPbr) break;
        }
    }

    /// <summary>
    /// Resolves the PBR configuration for <paramref name="record"/> with precedence: per-record FCS field &gt; last-loaded active mod manifest
    /// (when <paramref name="includeModManifest"/> is true) &gt; global (<c>scope: "all"</c> / <c>--pbr-masks</c>) &gt;
    /// <see cref="PbrMaterialSpec.Default"/>. Pass <paramref name="includeModManifest"/> false for stat-only item records (<c>ARMOUR</c>) whose
    /// textures belong to a separate material spec record so stat edits never flip untouched vanilla textures.
    /// </summary>
    public static PbrMaterialSpec Resolve(GameRecord? record, bool includeModManifest = true)
    {
        // 1. Per-record FCS fields take highest priority (including explicit opt-out via "pbr layout" = "vanilla").
        if (record is not null && TryReadFcsChannels(record, out var fcsChannels, out bool fcsVanilla))
        {
            NormalSpace normals = TryReadFcsNormalSpace(record) ?? NormalSpace.DirectX;
            float mult = record.GetFloat("emissive mult", DefaultEmissiveFor(fcsChannels));
            return new PbrMaterialSpec(fcsChannels, normals, mult, ExplicitFcs: true, ExplicitVanilla: fcsVanilla);
        }

        // 2. Active mod manifests in reverse load order (last-loaded mod that touched this material record wins).
        if (includeModManifest && record is not null && ModManifests.Count > 0 && s_database is not null)
        {
            var mods = s_database.ModsOf(record);
            for (int i = mods.Count - 1; i >= 0; i--)
            {
                if (!ModManifests.TryGetValue(mods[i], out var manifest)) continue;
                float mult = record.GetFloat("emissive mult", manifest.EmissiveMult ?? DefaultEmissiveFor(manifest.Channels));
                return new PbrMaterialSpec(manifest.Channels, manifest.Normals ?? NormalSpace.DirectX, mult,
                    ExplicitFcs: false, ExplicitVanilla: manifest.ExplicitVanilla);
            }
        }

        // 3. Total-conversion manifest ("scope": "all") or CLI --pbr-masks.
        if (includeModManifest && s_globalManifest is { } global)
        {
            float mult = record?.GetFloat("emissive mult", global.EmissiveMult ?? DefaultEmissiveFor(global.Channels))
                ?? global.EmissiveMult ?? DefaultEmissiveFor(global.Channels);
            return new PbrMaterialSpec(global.Channels, global.Normals ?? NormalSpace.DirectX, mult,
                ExplicitFcs: false, ExplicitVanilla: global.ExplicitVanilla);
        }

        if (includeModManifest && Global)
        {
            float mult = record?.GetFloat("emissive mult", DefaultEmissiveMult) ?? DefaultEmissiveMult;
            return new PbrMaterialSpec(PbrChannels.Mewa, NormalSpace.DirectX, mult);
        }

        return PbrMaterialSpec.Default;
    }

    /// <summary>Whether any indexed file in <paramref name="resources"/> is an unambiguous PBR sidecar texture.</summary>
    static bool HasAnyPbrSidecar(OgreScriptResources resources) =>
        resources.AnyFile(static name =>
        {
            if (!(name.EndsWith(".dds", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".tga", StringComparison.OrdinalIgnoreCase)))
                return false;

            foreach (var marker in SidecarTriggers)
                if (name.Contains(marker, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        });

    /// <summary>Reads an explicit per-record FCS PBR layout (<c>pbr layout</c> preset string or <c>pbr mask</c> bool/int).</summary>
    static bool TryReadFcsChannels(GameRecord record, out PbrChannels channels, out bool explicitVanilla)
    {
        channels = PbrChannels.None;
        explicitVanilla = false;
        string? layoutStr = record.GetString("pbr layout");
        if (!string.IsNullOrWhiteSpace(layoutStr) && PbrChannels.TryParsePreset(layoutStr, out channels))
        {
            explicitVanilla = !channels.IsPbr;
            return true;
        }

        if (record.GetBool("pbr mask") || record.GetInt("pbr mask") != 0)
        {
            channels = PbrChannels.Mewa;
            return true;
        }

        return false;
    }

    /// <summary>Reads an optional per-record FCS <c>normal space</c> override (<c>"opengl"</c> or <c>"directx"</c>).</summary>
    static NormalSpace? TryReadFcsNormalSpace(GameRecord record)
    {
        string? text = record.GetString("normal space");
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (text.Equals("opengl", StringComparison.OrdinalIgnoreCase)) return NormalSpace.OpenGl;
        if (text.Equals("directx", StringComparison.OrdinalIgnoreCase)) return NormalSpace.DirectX;
        return null;
    }

    /// <summary>Reads <see cref="ManifestFile"/> from each active mod folder in <paramref name="install"/>'s load order.</summary>
    static void LoadModManifests(GameInstall install)
    {
        var order = LoadOrder.FromInstall(install);
        foreach (var entry in order.Entries)
        {
            if (LoadOrder.BaseFiles.Contains(entry.Name)) continue;

            string? dir = Path.GetDirectoryName(entry.Path);
            if (string.IsNullOrEmpty(dir)) continue;

            string path = Path.Combine(dir, ManifestFile);
            if (!File.Exists(path)) continue;

            string modName = entry.Name.EndsWith(".mod", StringComparison.OrdinalIgnoreCase) ? entry.Name[..^4] : entry.Name;
            ReadManifest(modName, path);
        }
    }

    /// <summary>Parses one mod's <see cref="ManifestFile"/> without throwing on malformed input (logs a warning instead).</summary>
    static void ReadManifest(string modName, string path)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(path), JsonOptions);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;

            bool isAll = false;
            bool hasChannels = false;
            var channels = PbrChannels.None;

            // Legacy alias: { "pbrMasks": "mod" | "all" | true } -> MEWA.
            if (root.TryGetProperty("pbrMasks", out var legacy))
            {
                if (legacy.ValueKind == JsonValueKind.True)
                {
                    channels = PbrChannels.Mewa;
                    hasChannels = true;
                }
                else if (legacy.ValueKind == JsonValueKind.String)
                {
                    string mode = legacy.GetString() ?? "";
                    if (mode.Equals("all", StringComparison.OrdinalIgnoreCase))
                    {
                        isAll = true;
                        channels = PbrChannels.Mewa;
                        hasChannels = true;
                    }
                    else if (mode.Equals("mod", StringComparison.OrdinalIgnoreCase))
                    {
                        channels = PbrChannels.Mewa;
                        hasChannels = true;
                    }
                }
            }

            if (root.TryGetProperty("scope", out var scope) && scope.ValueKind == JsonValueKind.String)
                isAll = scope.GetString()?.Equals("all", StringComparison.OrdinalIgnoreCase) ?? false;

            if (root.TryGetProperty("layout", out var layoutProp) && layoutProp.ValueKind == JsonValueKind.String
                && PbrChannels.TryParsePreset(layoutProp.GetString(), out var preset))
            {
                channels = preset;
                hasChannels = true;
            }

            if (root.TryGetProperty("channels", out var channelsProp) && PbrChannels.TryParseJson(channelsProp, out var custom))
            {
                channels = custom;
                hasChannels = true;
            }

            NormalSpace? normals = null;
            if (root.TryGetProperty("normalSpace", out var normProp) && normProp.ValueKind == JsonValueKind.String)
            {
                string ns = normProp.GetString() ?? "";
                if (ns.Equals("opengl", StringComparison.OrdinalIgnoreCase)) normals = NormalSpace.OpenGl;
                else if (ns.Equals("directx", StringComparison.OrdinalIgnoreCase)) normals = NormalSpace.DirectX;
            }

            float? emissiveMult = null;
            if (root.TryGetProperty("emissiveMult", out var mult) && mult.ValueKind == JsonValueKind.Number
                && mult.TryGetSingle(out float v) && float.IsFinite(v) && v >= 0f)
            {
                emissiveMult = v;
            }

            if (!hasChannels && normals is null && emissiveMult is null) return;

            var manifest = new ModManifest(channels, normals, emissiveMult, hasChannels && !channels.IsPbr);
            if (isAll) s_globalManifest = manifest;
            else ModManifests[modName] = manifest;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            Console.Error.WriteLine($"pbr-masks: ignoring {path}: {e.Message}");
        }
    }

    #endregion
}
