using System.Text.Json;
using Meitou.Content;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Ogre;

namespace Meitou.Game.Rendering.Frame;

/// <summary>
/// Tangent-space normal map green-channel polarity.
/// </summary>
public enum NormalSpace : byte
{
    /// <summary>
    /// DirectX green-down normal maps (Y- / magenta top on raised bumps; native to vanilla Kenshi's <c>character.hlsl</c> bodies).
    /// </summary>
    DirectX = 0,
    /// <summary>
    /// OpenGL green-up normal maps (Y+ / green top on raised bumps; native to Kenshi's <c>objects.hlsl</c>, worn armour <c>skin.hlsl</c>,
    /// and Kindrad's <c>character.hlsl</c>).
    /// </summary>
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
    /// <summary>
    /// Vanilla Kenshi default (no manifest or FCS override; eligible for auto-detected PBR sidecars).
    /// </summary>
    public static readonly PbrMaterialSpec Default = new(PbrChannels.None, NormalSpace.DirectX, PbrMaterialMode.DefaultRgbEmissiveMult);

    /// <summary>
    /// Whether this material uses PBR channel unpacking.
    /// </summary>
    public bool IsPbr => Channels.IsPbr;

    /// <summary>
    /// An authored multiplier, including zero, survives a change of layout.
    /// </summary>
    internal bool HasEmissiveOverride { get; init; }

    /// <summary>
    /// An authored normal space overrides the legacy MEWA convention for unswizzled body normals.
    /// </summary>
    internal bool HasNormalOverride { get; init; }

    /// <summary>
    /// Whether this material needs the PBR shader path (channel unpacking or an explicit normal-space flip).
    /// </summary>
    internal bool HasShaderOverride => IsPbr || HasNormalOverride;

    /// <summary>
    /// Only MEWA bodies default to reversing the normal's green channel when the map stores RGB (matching Kindrad's <c>character.hlsl</c>).
    /// </summary>
    internal bool LegacyMewaNormals => !HasNormalOverride && Channels == PbrChannels.Mewa;

    /// <summary>
    /// Whether a shader must negate tangent-space normal Y (<c>tn.y = -tn.y</c>) relative to Meitou's native per-shader TBN baseline.
    /// World objects (<c>Shaders.cs</c> / <c>objects.hlsl</c>) and worn skinned armour (<c>CharacterShaders</c> worn flag / <c>skin.hlsl</c>)
    /// decode OpenGL green-up natively (so explicit <see cref="NormalSpace.DirectX"/> flips Y). Character bodies and heads
    /// (<paramref name="bodyOrHead"/>, vanilla <c>character.hlsl</c>) decode DirectX green-down natively (so explicit
    /// <see cref="NormalSpace.OpenGl"/> flips Y, and omitted MEWA flips unswizzled RGB maps to match Kindrad's <c>character.hlsl</c>).
    /// </summary>
    internal bool ShouldFlipNormalGreen(bool bodyOrHead = false, bool swizzled = false)
    {
        if (HasNormalOverride) return bodyOrHead ? Normals == NormalSpace.OpenGl : Normals == NormalSpace.DirectX;
        return bodyOrHead && LegacyMewaNormals && !swizzled;
    }

    /// <summary>
    /// Replace the decoder without losing independently configured material properties.
    /// </summary>
    internal PbrMaterialSpec WithChannels(PbrChannels channels) => this with
    {
        Channels = channels,
        EmissiveMult = HasEmissiveOverride ? EmissiveMult : PbrMaterialMode.DefaultEmissiveFor(channels),
    };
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
    /// Optional material manifest beside a mod's .mod file (docs/formats/runtime-materials.md).
    /// </summary>
    public const string ManifestFile = "meitou.materials.json";

    /// <summary>
    /// Default emissive multiplier for scalar mask emissive channels (e.g. MEWA, matching Kindrad config: 4.8).
    /// </summary>
    public const float DefaultEmissiveMult = 4.8f;

    /// <summary>
    /// Default emissive multiplier for separate RGB <c>*_emissive</c> textures (matches vanilla Kenshi's HDR <c>EMISSIVE</c> scale: 3.2).
    /// </summary>
    public const float DefaultRgbEmissiveMult = 3.2f;

    /// <summary>
    /// JSON options allowing comments and trailing commas in <see cref="ManifestFile"/>.
    /// </summary>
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

    /// <summary>
    /// Parsed manifest entry for one mod.
    /// </summary>
    readonly record struct ModManifest(PbrChannels Channels, NormalSpace? Normals, float? EmissiveMult, bool ExplicitVanilla);

    /// <summary>
    /// Active mod name -> per-mod material manifest (<c>"scope": "mod"</c>).
    /// </summary>
    static readonly Dictionary<string, ModManifest> ModManifests = new(StringComparer.Ordinal);

    /// <summary>
    /// Last-loaded total-conversion manifest (<c>"scope": "all"</c>), if any.
    /// </summary>
    static ModManifest? s_globalManifest;

    /// <summary>
    /// Backing flag for <see cref="AnyObjectPbr"/> (set during startup scan or studio setup before world shaders compile).
    /// </summary>
    static bool s_anyObjectPbr;

    /// <summary>
    /// Backing flag for <see cref="AnyCharacterPbr"/> (set during startup scan before character shaders compile).
    /// </summary>
    static bool s_anyCharacterPbr;

    /// <summary>
    /// Active <see cref="GameDatabase"/> passed to <see cref="Configure"/> for per-mod record ownership checks.
    /// </summary>
    static GameDatabase? s_database;

    /// <summary>
    /// Global session override (<c>--pbr-masks</c>): treats every loaded material as using <see cref="PbrChannels.Mewa"/>.
    /// </summary>
    public static bool Global { get; set; }

    /// <summary>
    /// Whether any loaded world object, building, map feature, weapon or studio material uses PBR (gates <c>#define OBJ_PBR_MASKS</c>).
    /// </summary>
    internal static bool AnyObjectPbr => Global || s_globalManifest is { Channels.IsPbr: true } or { Normals: not null } || s_anyObjectPbr;

    /// <summary>
    /// Whether any loaded character, worn armour, vest, weapon or icon material uses PBR (gates <c>#define CHAR_PBR_MASKS</c>).
    /// </summary>
    internal static bool AnyCharacterPbr => Global || s_globalManifest is { Channels.IsPbr: true } or { Normals: not null } || s_anyCharacterPbr;

    /// <summary>
    /// Marks that object shaders must compile <c>OBJ_PBR_MASKS</c> (used by graphics studio modes before world shaders build).
    /// </summary>
    internal static void MarkObjectPbr() => s_anyObjectPbr = true;

    /// <summary>
    /// Marks that character shaders must compile <c>CHAR_PBR_MASKS</c> (used before character shaders build).
    /// </summary>
    internal static void MarkCharacterPbr() => s_anyCharacterPbr = true;

    /// <summary>
    /// Default emissive multiplier for <paramref name="channels"/>.
    /// </summary>
    public static float DefaultEmissiveFor(PbrChannels channels) => channels.HasMaskEmissive ? DefaultEmissiveMult : DefaultRgbEmissiveMult;

    /// <summary>
    /// Quantizes an emissive multiplier into 8 bits (<c>1/16</c> steps, range <c>0..15.9375</c>) for <c>ObjectPush.Spare</c> bits 24..31.
    /// </summary>
    public static uint PackEmissiveMult8(float mult) => (uint)Math.Clamp((int)MathF.Round(mult * 16f), 0, 255);

    /// <summary>
    /// Quantizes an emissive multiplier into 7 bits (<c>1/8</c> steps, range <c>0..15.875</c>) for <c>CharMaterial.vestCount</c> bits 25..31.
    /// </summary>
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

        if (Global || s_globalManifest is { Channels.IsPbr: true } or { Normals: not null })
        {
            s_anyObjectPbr = true;
            s_anyCharacterPbr = true;
            return;
        }

        if (s_anyObjectPbr && s_anyCharacterPbr) return;

        foreach (var record in db.Records.Values)
        {
            bool shared = record.Type is FcsRecordType.MaterialSpec or FcsRecordType.MaterialSpecsClothing or FcsRecordType.MaterialSpecsWeapon;
            bool objects = shared || record.Type == FcsRecordType.MapFeatures;
            bool characters = shared || record.Type is FcsRecordType.Race or FcsRecordType.Armour or FcsRecordType.Weapon or FcsRecordType.LimbReplacement;
            if ((!objects || s_anyObjectPbr) && (!characters || s_anyCharacterPbr)) continue;
            if (!Resolve(record).HasShaderOverride) continue;

            s_anyObjectPbr |= objects;
            s_anyCharacterPbr |= characters;
            if (s_anyObjectPbr && s_anyCharacterPbr) break;
        }
    }

    /// <summary>
    /// Resolves the material record with its active mod and session defaults.
    /// </summary>
    public static PbrMaterialSpec Resolve(GameRecord? record) => Resolve(record, includeModManifest: true);

    /// <summary>
    /// Resolves layout, normal convention and intensity independently. A stat-only item record contributes only its explicit FCS fields.
    /// </summary>
    public static PbrMaterialSpec Resolve(GameRecord? record, bool includeModManifest)
    {
        var manifest = includeModManifest ? ManifestFor(record) : default;
        var channels = manifest.Channels;
        bool vanilla = manifest.ExplicitVanilla;
        bool explicitFcs = false;
        var normals = manifest.Normals;
        var multiplier = manifest.EmissiveMult;

        if (record is not null)
        {
            if (TryReadFcsChannels(record, out var layout, out bool optOut))
            {
                channels = layout;
                vanilla = optOut;
                explicitFcs = true;
            }

            string? normalField = record.GetString("normal space");
            if (normalField is not null && (normalField.Equals("auto", StringComparison.OrdinalIgnoreCase)
                || normalField.Equals("default", StringComparison.OrdinalIgnoreCase)))
                normals = null;
            else
                normals = ParseNormalSpace(normalField) ?? normals;
            if (record.Floats.TryGetValue("emissive mult", out float value) && float.IsFinite(value)) multiplier = value;
        }

        return new PbrMaterialSpec(channels, normals ?? NormalSpace.DirectX, multiplier ?? DefaultEmissiveFor(channels), explicitFcs, vanilla)
        {
            HasNormalOverride = normals.HasValue,
            HasEmissiveOverride = multiplier.HasValue,
        };
    }

    /// <summary>
    /// The last active mod with a manifest that touched this record wins over the session defaults.
    /// </summary>
    static ModManifest ManifestFor(GameRecord? record)
    {
        if (record is not null && ModManifests.Count > 0 && s_database is not null)
        {
            var mods = s_database.ModsOf(record);
            for (int i = mods.Count - 1; i >= 0; i--)
            {
                if (ModManifests.TryGetValue(mods[i], out var manifest)) return manifest;
            }
        }

        if (s_globalManifest is { } global) return global;

        return Global ? new ModManifest(PbrChannels.Mewa, null, null, false) : default;
    }

    /// <summary>
    /// Whether any indexed file in <paramref name="resources"/> is an unambiguous PBR sidecar texture.
    /// </summary>
    static bool HasAnyPbrSidecar(OgreScriptResources resources) =>
        resources.AnyFile(static name =>
        {
            if (!(name.EndsWith(".dds", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".tga", StringComparison.OrdinalIgnoreCase)))
                return false;

            var stem = name.AsSpan(0, name.Length - 3);
            foreach (var marker in SidecarTriggers)
            {
                if (stem.EndsWith(marker, StringComparison.OrdinalIgnoreCase)) return true;
            }

            return false;
        });

    /// <summary>
    /// Reads an explicit per-record FCS PBR layout (<c>pbr layout</c> preset string or <c>pbr mask</c> bool/int).
    /// </summary>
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

    /// <summary>
    /// Reads an optional FCS or manifest normal-space override (<c>"opengl"</c> or <c>"directx"</c>).
    /// </summary>
    static NormalSpace? ParseNormalSpace(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (text.Equals("opengl", StringComparison.OrdinalIgnoreCase)) return NormalSpace.OpenGl;
        if (text.Equals("directx", StringComparison.OrdinalIgnoreCase)) return NormalSpace.DirectX;
        return null;
    }

    /// <summary>
    /// Reads <see cref="ManifestFile"/> from each active mod folder in <paramref name="install"/>'s load order.
    /// </summary>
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

    /// <summary>
    /// Parses one mod's <see cref="ManifestFile"/> without throwing on malformed input (logs a warning instead).
    /// </summary>
    static void ReadManifest(string modName, string path)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(path), JsonOptions);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;

            var layout = ReadChannels(root, out bool isAll);
            NormalSpace? normals = ParseNormalSpace(StringField(root, "normalSpace"));
            float? emissiveMult = null;
            if (root.TryGetProperty("emissiveMult", out var mult) && mult.ValueKind == JsonValueKind.Number
                && mult.TryGetSingle(out float v) && float.IsFinite(v) && v >= 0f)
            {
                emissiveMult = v;
            }

            if (layout is null && normals is null && emissiveMult is null) return;

            var manifest = new ModManifest(layout ?? PbrChannels.None, normals, emissiveMult, layout is { IsPbr: false });
            if (isAll) s_globalManifest = manifest;
            else ModManifests[modName] = manifest;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            Console.Error.WriteLine($"pbr-masks: ignoring {path}: {e.Message}");
        }
    }

    /// <summary>
    /// Custom channels take precedence over a preset. Legacy pbrMasks still supplies the scope unless explicitly overridden.
    /// </summary>
    static PbrChannels? ReadChannels(JsonElement root, out bool isAll)
    {
        string? legacy = StringField(root, "pbrMasks");
        string? scope = StringField(root, "scope") ?? legacy;
        isAll = string.Equals(scope, "all", StringComparison.OrdinalIgnoreCase);

        if (root.TryGetProperty("channels", out var obj)) return PbrChannels.ParseJson(obj);
        if (PbrChannels.TryParsePreset(StringField(root, "layout"), out var preset)) return preset;

        bool enabled = string.Equals(legacy, "all", StringComparison.OrdinalIgnoreCase)
            || string.Equals(legacy, "mod", StringComparison.OrdinalIgnoreCase)
            || (root.TryGetProperty("pbrMasks", out var flag) && flag.ValueKind == JsonValueKind.True);
        return enabled ? PbrChannels.Mewa : null;
    }

    /// <summary>
    /// String-valued manifest property, ignoring absent and non-string values.
    /// </summary>
    static string? StringField(JsonElement root, string name) =>
        root.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.String ? field.GetString() : null;

    #endregion
}
