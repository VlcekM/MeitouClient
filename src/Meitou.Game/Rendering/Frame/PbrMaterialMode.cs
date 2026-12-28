using System.Text.Json;
using Meitou.Content;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Ogre;

namespace Meitou.Game.Rendering.Frame;

/// <summary>
/// PBR channel packing interpreted by Meitou's unified material shaders (<see cref="PbrMaterialMode"/>). Values match the 2-bit GPU shader codes.
/// </summary>
public enum PbrLayout : byte
{
    /// <summary>
    /// Standard vanilla Kenshi material channels (diffuse alpha gloss, optional single-channel metalness, R/G dye mask).
    /// </summary>
    None = 0,

    /// <summary>
    /// Standard glTF / Substance / Unreal ORM packing: R = baked AO, G = roughness (gloss = 1 - G), B = metallic, A ignored; optional separate
    /// RGB emissive map (<c>*_emissive</c>). Vanilla <c>color map</c> stays untouched for faction dyeing.
    /// </summary>
    Orm = 1,

    /// <summary>
    /// Compact 4-channel Kenshi FCS mask packing: R = metallic, G = emissive (monochrome × base albedo), B = wildcard (armour two-tone dye split
    /// at 0.5, character skin-tone mask, vest dye or building height), A = baked AO; gloss stays in diffuse alpha.
    /// </summary>
    Mewa = 2,

    /// <summary>
    /// Alternate RMA packing: R = roughness, G = metallic, B = baked AO, A ignored (unpacked via 1-instruction swizzle into ORM).
    /// </summary>
    Rma = 3,
}

/// <summary>
/// Tangent-space normal map green-channel polarity.
/// </summary>
public enum NormalSpace : byte
{
    /// <summary>
    /// DirectX green-down convention (vanilla Kenshi default).
    /// </summary>
    DirectX = 0,

    /// <summary>
    /// OpenGL green-up convention (flips tangent-space Y when decoding).
    /// </summary>
    OpenGl = 1,
}

/// <summary>
/// Resolved PBR configuration for one material record.
/// </summary>
public readonly record struct PbrMaterialSpec(
    PbrLayout Layout,
    NormalSpace Normals,
    float EmissiveMult,
    bool ExplicitVanilla = false)
{
    /// <summary>
    /// Vanilla Kenshi default (no manifest or FCS override; eligible for auto-detected <c>*_orm</c> sidecars).
    /// </summary>
    public static readonly PbrMaterialSpec Default = new(PbrLayout.None, NormalSpace.DirectX, PbrMaterialMode.DefaultRgbEmissiveMult);

    /// <summary>
    /// Whether this material uses a PBR mask layout.
    /// </summary>
    public bool IsPbr => Layout != PbrLayout.None;
}

/// <summary>
/// Unified PBR material discovery and configuration: supports zero-config standard <c>*_orm</c> + <c>*_emissive</c> sidecars alongside opt-in
/// packed FCS masks via <c>meitou.materials.json</c>, per-record FCS fields, or <c>--pbr-masks</c>. Vanilla Kenshi leaves all PBR shader paths
/// compiled out (<see cref="AnyObjectPbr"/> and <see cref="AnyCharacterPbr"/> false) so vanilla SPIR-V budgets stay untouched.
/// </summary>
public static class PbrMaterialMode
{
    #region Configuration

    /// <summary>
    /// Optional per-mod material manifest file beside a mod's <c>.mod</c> file:
    /// <c>{ "scope": "mod" | "all", "layout": "orm" | "rma" | "mewa" | "vanilla", "normalSpace": "directx" | "opengl", "emissiveMult": 4.8 }</c>
    /// (also accepts the legacy <c>"pbrMasks": "mod" | "all" | true</c> alias for <c>layout: "mewa"</c>).
    /// </summary>
    public const string ManifestFile = "meitou.materials.json";

    /// <summary>
    /// Default emissive multiplier for <see cref="PbrLayout.Mewa"/> monochrome emissive masks (Kindrad config: 4.8).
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
    /// Parsed manifest entry for one mod.
    /// </summary>
    readonly record struct ModManifest(PbrLayout Layout, NormalSpace? Normals, float? EmissiveMult, bool ExplicitVanilla);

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
    /// Active <see cref="GameDatabase"/> passed to <see cref="Configure"/> so per-mod record ownership checks work without plumbing the database
    /// through every call site.
    /// </summary>
    static GameDatabase? s_database;

    /// <summary>
    /// Global session override (<c>--pbr-masks</c>): treats every loaded material as using the 4-channel <see cref="PbrLayout.Mewa"/> mask layout.
    /// </summary>
    public static bool Global { get; set; }

    /// <summary>
    /// Whether any loaded world object, building, map feature, weapon or studio material uses PBR masks (gates <c>#define OBJ_PBR_MASKS</c>).
    /// </summary>
    internal static bool AnyObjectPbr => Global || (s_globalManifest is { Layout: not PbrLayout.None }) || s_anyObjectPbr;

    /// <summary>
    /// Whether any loaded character, worn armour, vest, weapon or icon material uses PBR masks (gates <c>#define CHAR_PBR_MASKS</c>).
    /// </summary>
    internal static bool AnyCharacterPbr => Global || (s_globalManifest is { Layout: not PbrLayout.None }) || s_anyCharacterPbr;

    /// <summary>
    /// Marks that object shaders must compile <c>OBJ_PBR_MASKS</c> (used by graphics studio modes before world shaders build).
    /// </summary>
    internal static void MarkObjectPbr() => s_anyObjectPbr = true;

    /// <summary>
    /// Marks that character shaders must compile <c>CHAR_PBR_MASKS</c> (used before character shaders build).
    /// </summary>
    internal static void MarkCharacterPbr() => s_anyCharacterPbr = true;

    /// <summary>
    /// Default emissive multiplier for <paramref name="layout"/>.
    /// </summary>
    public static float DefaultEmissiveFor(PbrLayout layout) => layout == PbrLayout.Mewa ? DefaultEmissiveMult : DefaultRgbEmissiveMult;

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
    /// Scans active mod <see cref="ManifestFile"/> descriptors, <paramref name="db"/> records, and <c>*_orm</c> sidecars in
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
            if (HasAnyOrmSidecar(GameResources.For(install)))
            {
                s_anyObjectPbr = true;
                s_anyCharacterPbr = true;
            }
        }

        if (db is null) return;

        if (Global || s_globalManifest is { Layout: not PbrLayout.None })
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
    /// Resolves the PBR configuration for <paramref name="record"/> with precedence: per-record FCS field &gt; last-loaded active mod manifest &gt;
    /// global (<c>scope: "all"</c> / <c>--pbr-masks</c>) &gt; <see cref="PbrMaterialSpec.Default"/> (eligible for auto-detected <c>*_orm</c>
    /// sidecars).
    /// </summary>
    public static PbrMaterialSpec Resolve(GameRecord? record)
    {
        // 1. Per-record FCS fields take highest priority (including explicit opt-out via "pbr layout" = "vanilla").
        if (record is not null)
        {
            if (TryReadFcsLayout(record, out var fcsLayout, out bool fcsVanilla))
            {
                NormalSpace normals = TryReadFcsNormalSpace(record) ?? NormalSpace.DirectX;
                float mult = record.GetFloat("emissive mult", DefaultEmissiveFor(fcsLayout));
                return new PbrMaterialSpec(fcsLayout, normals, mult, fcsVanilla);
            }
        }

        // 2. Active mod manifests in reverse load order (last-loaded mod that touched this record wins).
        if (record is not null && ModManifests.Count > 0 && s_database is not null)
        {
            var mods = s_database.ModsOf(record);
            for (int i = mods.Count - 1; i >= 0; i--)
            {
                if (!ModManifests.TryGetValue(mods[i], out var manifest)) continue;
                float mult = record.GetFloat("emissive mult", manifest.EmissiveMult ?? DefaultEmissiveFor(manifest.Layout));
                return new PbrMaterialSpec(manifest.Layout, manifest.Normals ?? NormalSpace.DirectX, mult, manifest.ExplicitVanilla);
            }
        }

        // 3. Total-conversion manifest ("scope": "all") or CLI --pbr-masks.
        if (s_globalManifest is { } global)
        {
            float mult = record?.GetFloat("emissive mult", global.EmissiveMult ?? DefaultEmissiveFor(global.Layout))
                ?? global.EmissiveMult ?? DefaultEmissiveFor(global.Layout);
            return new PbrMaterialSpec(global.Layout, global.Normals ?? NormalSpace.DirectX, mult, global.ExplicitVanilla);
        }

        if (Global)
        {
            float mult = record?.GetFloat("emissive mult", DefaultEmissiveMult) ?? DefaultEmissiveMult;
            return new PbrMaterialSpec(PbrLayout.Mewa, NormalSpace.DirectX, mult);
        }

        return PbrMaterialSpec.Default;
    }

    /// <summary>
    /// Whether <paramref name="record"/> opts into a PBR mask layout (convenience wrapper around <see cref="Resolve"/>).
    /// </summary>
    public static bool IsPbrMask(GameRecord? record) => Resolve(record).IsPbr;

    /// <summary>
    /// Parses a PBR layout name (<c>"orm"</c>, <c>"rma"</c>, <c>"mewa"</c>, <c>"vanilla"</c>/<c>"none"</c>).
    /// </summary>
    public static bool TryParseLayout(string? text, out PbrLayout layout)
    {
        layout = PbrLayout.None;
        if (string.IsNullOrWhiteSpace(text)) return false;

        switch (text.Trim().ToLowerInvariant())
        {
            case "orm":
                layout = PbrLayout.Orm;
                return true;
            case "mewa":
                layout = PbrLayout.Mewa;
                return true;
            case "rma":
                layout = PbrLayout.Rma;
                return true;
            case "vanilla":
            case "none":
                layout = PbrLayout.None;
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Whether any indexed file in <paramref name="resources"/> is a standard <c>*_orm</c> PBR sidecar texture.
    /// </summary>
    static bool HasAnyOrmSidecar(OgreScriptResources resources) =>
        resources.AnyFile(static name =>
            name.EndsWith("_orm.dds", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith("_orm.png", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith("_orm.tga", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Reads an explicit per-record FCS PBR layout (<c>pbr layout</c> string or <c>pbr mask</c> bool/int).
    /// </summary>
    static bool TryReadFcsLayout(GameRecord record, out PbrLayout layout, out bool explicitVanilla)
    {
        layout = PbrLayout.None;
        explicitVanilla = false;
        string? layoutStr = record.GetString("pbr layout");
        if (!string.IsNullOrWhiteSpace(layoutStr) && TryParseLayout(layoutStr, out layout))
        {
            explicitVanilla = layout == PbrLayout.None;
            return true;
        }

        if (record.GetBool("pbr mask") || record.GetInt("pbr mask") != 0)
        {
            layout = PbrLayout.Mewa;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Reads an optional per-record FCS <c>normal space</c> override (<c>"opengl"</c> or <c>"directx"</c>).
    /// </summary>
    static NormalSpace? TryReadFcsNormalSpace(GameRecord record)
    {
        string? text = record.GetString("normal space");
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

            bool isAll = false;
            bool hasLayout = false;
            var layout = PbrLayout.None;

            // Legacy alias: { "pbrMasks": "mod" | "all" | true } -> layout = mewa.
            if (root.TryGetProperty("pbrMasks", out var legacy))
            {
                if (legacy.ValueKind == JsonValueKind.True)
                {
                    layout = PbrLayout.Mewa;
                    hasLayout = true;
                }
                else if (legacy.ValueKind == JsonValueKind.String)
                {
                    string mode = legacy.GetString() ?? "";
                    if (mode.Equals("all", StringComparison.OrdinalIgnoreCase))
                    {
                        isAll = true;
                        layout = PbrLayout.Mewa;
                        hasLayout = true;
                    }
                    else if (mode.Equals("mod", StringComparison.OrdinalIgnoreCase))
                    {
                        layout = PbrLayout.Mewa;
                        hasLayout = true;
                    }
                }
            }

            if (root.TryGetProperty("scope", out var scope) && scope.ValueKind == JsonValueKind.String)
                isAll = scope.GetString()?.Equals("all", StringComparison.OrdinalIgnoreCase) ?? false;

            if (root.TryGetProperty("layout", out var layoutProp) && layoutProp.ValueKind == JsonValueKind.String
                && TryParseLayout(layoutProp.GetString(), out var parsed))
            {
                layout = parsed;
                hasLayout = true;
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

            if (!hasLayout && normals is null && emissiveMult is null) return;

            var manifest = new ModManifest(layout, normals, emissiveMult, hasLayout && layout == PbrLayout.None);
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
