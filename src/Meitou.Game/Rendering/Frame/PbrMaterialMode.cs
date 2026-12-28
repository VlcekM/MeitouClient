using System.Globalization;
using System.Text.Json;
using Meitou.Content;
using Meitou.Data;
using Meitou.Data.Fcs;

namespace Meitou.Game.Rendering.Frame;

/// <summary>
/// Opt-in 4-channel PBR mask interpretation for modded materials: <c>R</c> metalness, <c>G</c> emissive, <c>B</c> wildcard (building height,
/// armour two-tone dye split at 0.5, character skin-tone mask or vest dye), <c>A</c> baked ambient occlusion (default 1 when unbound). Vanilla
/// records leave this off so original texture channels and SPIR-V shader budgets stay untouched.
/// </summary>
public static class PbrMaterialMode
{
    #region Configuration

    /// <summary>
    /// Optional per-mod material manifest file beside a mod's <c>.mod</c> file:
    /// <c>{ "pbrMasks": "mod" | "all", "emissiveMult": 4.8 }</c>.
    /// </summary>
    public const string ManifestFile = "meitou.materials.json";

    /// <summary>
    /// Default emissive multiplier applied to a PBR mask's green channel (matches Kindrad's shader config; vanilla <c>EMISSIVE</c> uses 3.2).
    /// </summary>
    public const float DefaultEmissiveMult = 4.8f;

    /// <summary>
    /// JSON options allowing comments and trailing commas in <see cref="ManifestFile"/>.
    /// </summary>
    static readonly JsonDocumentOptions JsonOptions = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    /// <summary>
    /// Active mod names whose <see cref="ManifestFile"/> opted their own records (<c>"pbrMasks": "mod"</c> or <c>true</c>) into PBR masks.
    /// </summary>
    static readonly HashSet<string> PbrMods = new(StringComparer.Ordinal);

    /// <summary>
    /// Backing flag for <see cref="AnyObjectPbr"/> (set during database scan or studio setup before world shaders compile).
    /// </summary>
    static bool s_anyObjectPbr;

    /// <summary>
    /// Backing flag for <see cref="AnyCharacterPbr"/> (set during database scan before character shaders compile).
    /// </summary>
    static bool s_anyCharacterPbr;

    /// <summary>
    /// Active <see cref="GameDatabase"/> passed to <see cref="Configure"/> so per-mod record ownership checks work without plumbing the database
    /// through every call site.
    /// </summary>
    static GameDatabase? s_database;

    /// <summary>
    /// Whether any active mod's <see cref="ManifestFile"/> requested total-conversion PBR mode (<c>"pbrMasks": "all"</c>).
    /// </summary>
    static bool s_manifestGlobal;

    /// <summary>
    /// Global session override (<c>--pbr-masks</c>): treats every loaded material as using the 4-channel PBR mask convention.
    /// </summary>
    public static bool Global { get; set; }

    /// <summary>
    /// Effective emissive multiplier compiled into PBR mask shaders (<c>PBR_EMISSIVE_MULT</c>; defaults to <see cref="DefaultEmissiveMult"/>).
    /// </summary>
    public static float EmissiveMult { get; private set; } = DefaultEmissiveMult;

    /// <summary>
    /// Whether any loaded world object, building, map feature, weapon or studio material uses PBR masks (gates <c>#define OBJ_PBR_MASKS</c>).
    /// </summary>
    internal static bool AnyObjectPbr => Global || s_manifestGlobal || s_anyObjectPbr;

    /// <summary>
    /// Whether any loaded character, worn armour, vest, weapon or icon material uses PBR masks (gates <c>#define CHAR_PBR_MASKS</c>).
    /// </summary>
    internal static bool AnyCharacterPbr => Global || s_manifestGlobal || s_anyCharacterPbr;

    /// <summary>
    /// GLSL define line for <c>PBR_EMISSIVE_MULT</c>.
    /// </summary>
    internal static string EmissiveMultDefine =>
        $"#define PBR_EMISSIVE_MULT {EmissiveMult.ToString("0.0####", CultureInfo.InvariantCulture)}\n";

    /// <summary>
    /// Marks that object shaders must compile <c>OBJ_PBR_MASKS</c> (used by graphics studio modes before world shaders build).
    /// </summary>
    internal static void MarkObjectPbr() => s_anyObjectPbr = true;

    /// <summary>
    /// Marks that character shaders must compile <c>CHAR_PBR_MASKS</c>.
    /// </summary>
    internal static void MarkCharacterPbr() => s_anyCharacterPbr = true;

    #endregion

    #region Discovery and queries

    /// <summary>
    /// Scans active mod <see cref="ManifestFile"/> descriptors and <paramref name="db"/> once at load time (before world or character shader
    /// compilation) so <see cref="AnyObjectPbr"/> and <see cref="AnyCharacterPbr"/> are known ahead of <see cref="WorldShaderPrecompile"/>.
    /// </summary>
    public static void Configure(GameInstall? install, GameDatabase? db)
    {
        PbrMods.Clear();
        s_database = db;
        s_manifestGlobal = false;
        s_anyObjectPbr = false;
        s_anyCharacterPbr = false;
        EmissiveMult = DefaultEmissiveMult;

        if (install is not null) LoadModManifests(install);
        if (db is null) return;

        if (Global || s_manifestGlobal)
        {
            s_anyObjectPbr = true;
            s_anyCharacterPbr = true;
            return;
        }

        foreach (var record in db.Records.Values)
        {
            if (!IsPbrMask(record)) continue;

            switch (record.Type)
            {
                case FcsRecordType.MaterialSpec:
                case FcsRecordType.MapFeatures:
                case FcsRecordType.FoliageMesh:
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
    /// Whether <paramref name="record"/> opts into the 4-channel PBR mask layout (via <see cref="Global"/>, an active mod's
    /// <see cref="ManifestFile"/>, or an FCS <c>pbr mask</c> field on the record).
    /// </summary>
    public static bool IsPbrMask(GameRecord? record)
    {
        if (Global || s_manifestGlobal) return true;
        if (record is null) return false;
        if (record.GetBool("pbr mask") || record.GetInt("pbr mask") != 0) return true;
        if (PbrMods.Count == 0 || s_database is null) return false;

        var mods = s_database.ModsOf(record);
        for (int i = 0; i < mods.Count; i++)
            if (PbrMods.Contains(mods[i])) return true;

        return false;
    }

    /// <summary>
    /// The emissive multiplier for a PBR-masked <paramref name="record"/> (<c>emissive mult</c> field, or <see cref="EmissiveMult"/>).
    /// </summary>
    public static float EmissiveMultOf(GameRecord? record) =>
        record?.GetFloat("emissive mult", EmissiveMult) ?? EmissiveMult;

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

            if (root.TryGetProperty("pbrMasks", out var pbr))
            {
                if (pbr.ValueKind == JsonValueKind.True)
                    PbrMods.Add(modName);
                else if (pbr.ValueKind == JsonValueKind.String)
                {
                    string mode = pbr.GetString() ?? "";
                    if (mode.Equals("all", StringComparison.OrdinalIgnoreCase)) s_manifestGlobal = true;
                    else if (mode.Equals("mod", StringComparison.OrdinalIgnoreCase)) PbrMods.Add(modName);
                }
            }

            if (root.TryGetProperty("emissiveMult", out var mult) && mult.ValueKind == JsonValueKind.Number
                && mult.TryGetSingle(out float v) && float.IsFinite(v) && v >= 0f)
            {
                EmissiveMult = v;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            Console.Error.WriteLine($"pbr-masks: ignoring {path}: {e.Message}");
        }
    }

    #endregion
}
