using System.Collections.Concurrent;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Data.Ogre;
using Meitou.Data.Textures;

namespace Meitou.Game.Rendering.Characters;

/// <summary>
/// Optional load-time armour clipping fixes (Fixes page, on by default): fits female-worn male armour meshes (<c>mesh female == mesh</c>) clear of
/// the female body (leaving out the skin the worn items hide), tucks bulky leg armour under long coats when no <c>overlap mesh</c> is supplied,
/// and pulls a leg prosthetic's parts that the worn trousers cover behind them.
/// </summary>
public static class ArmourClipFix
{
    #region State

    /// <summary>
    /// Cached parsed reference meshes (bodies and outer coats) so each reference file is read from disk once.
    /// </summary>
    static readonly ConcurrentDictionary<string, OgreMesh?> Refs = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Cached race part maps (<see cref="CharacterContent.PartMapImage"/>; null: unreadable or refused), read once per file.
    /// </summary>
    static readonly ConcurrentDictionary<string, RgbaImage?> PartMaps = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Whether load-time armour clipping fixes are active (read from <see cref="Host.UserConfig.FixArmourClipping"/>; on by default).
    /// </summary>
    public static bool Enabled { get; set; }

    #endregion

    #region Spec and matching

    /// <summary>
    /// One procedural fit to run on an armour mesh: <see cref="PushOut"/> pushes a female-worn male mesh clear of <see cref="BodyPath"/>, but
    /// not of its skin in the <see cref="HiddenParts"/> of the race's <see cref="PartMap"/> or in the look's <see cref="HiddenRegions"/>
    /// (the worn items' and the look extras'; a code mod's live layer moves no mesh); <see cref="CoatPath"/> tucks leg armour under the outer
    /// coat while keeping clearance from <see cref="BodyPath"/>, reading the coat without its vertices on the <see cref="ArmBones"/> (bit n:
    /// handle n of the body's skeleton); <see cref="TrousersPath"/> moves a leg prosthetic's parts the worn trousers cover inside the flesh leg it
    /// replaces.
    /// </summary>
    internal sealed record Spec(string BodyPath, bool PushOut, string? CoatPath, string? PartMap = null, int HiddenParts = 0, ulong ArmBones = 0,
        string? TrousersPath = null, BodyRegions HiddenRegions = BodyRegions.None);

    /// <summary>
    /// Returns the procedural fit to apply to <paramref name="part"/> on <paramref name="c"/>, or null when <see cref="Enabled"/> is off, the
    /// character is an animal, or the part needs no fix (e.g. a mod already supplied a distinct female mesh or overlap mesh).
    /// <paramref name="partMap"/> is the file of the race's part map (null without one); <paramref name="armBonesOf"/> gives a body mesh file's
    /// arm bones (<see cref="Spec.ArmBones"/>).
    /// </summary>
    internal static Spec? ForPart(CharacterAppearance c, CharacterPart part, Func<string, string?> findMesh, string? partMap,
        Func<string, ulong> armBonesOf)
    {
        if (!Enabled || c.Animal is not null || part.Mode != AttachMode.SharedSkeleton) return null;

        var bodyPath = findMesh(c.BodyMesh);
        if (bodyPath is null) return null;

        if (part.Record.Type == FcsRecordType.LimbReplacement) return ForLegLimb(c, part, findMesh, bodyPath);
        if (part.Record.Type != FcsRecordType.Armour) return null;

        // 1. Female slot pointing straight at the male mesh file: push penetrating vertices clear of the female body.
        bool pushOut = false;
        if (c.Female && part.Field == "mesh female")
        {
            string male = part.Record.GetPath("mesh");
            string female = part.Record.GetPath("mesh female");
            pushOut = male.Length > 0 && string.Equals(BareName(male), BareName(female), StringComparison.OrdinalIgnoreCase);
        }

        // 2. Leg armour with no overlap mesh worn under a body-slot coat: collapse poking outer plates and tuck remaining cloth.
        string? coatPath = null;
        if (part.Slot == AttachSlot.Legs && part.Field is "mesh" or "mesh female")
        {
            foreach (var other in c.Parts)
            {
                if (other.Mode != AttachMode.SharedSkeleton || other.Slot != AttachSlot.Body || other.Record.Type != FcsRecordType.Armour)
                    continue;
                var found = findMesh(other.Mesh);
                if (found is not null)
                {
                    coatPath = found.ToLowerInvariant();
                    break;
                }
            }
        }

        if (!pushOut && coatPath is null) return null;

        // The skin the worn items hide is not drawn: nothing need clear it (a heel's tiptoe foot sat inside the hidden flat foot, #1777).
        bool hides = pushOut && c.HiddenParts != 0 && partMap is not null;
        var regions = pushOut ? c.HiddenRegions : BodyRegions.None;

        // A body-slot item counts as a coat by its torso alone: Assassin's Rags reaches the hips only with the arm guards hanging at the hands
        // (lowest vertex y 8.3, 10.0 without them), and tucking trousers under that profile collapsed their belts.
        ulong arms = coatPath is null ? 0 : armBonesOf(bodyPath);
        return new Spec(bodyPath.ToLowerInvariant(), pushOut, coatPath, hides ? partMap!.ToLowerInvariant() : null, hides ? c.HiddenParts : 0, arms,
            HiddenRegions: regions);
    }

    /// <summary>
    /// The fit of a leg prosthetic (<c>slot</c> 52 left, 53 right) worn under trousers: their mesh as <see cref="Spec.TrousersPath"/>; null
    /// for an arm or with no trousers on.
    /// </summary>
    static Spec? ForLegLimb(CharacterAppearance c, CharacterPart part, Func<string, string?> findMesh, string bodyPath)
    {
        if (part.Record.GetInt("slot") is not (52 or 53)) return null;

        foreach (var other in c.Parts)
        {
            if (other.Mode != AttachMode.SharedSkeleton || other.Slot != AttachSlot.Legs || other.Record.Type != FcsRecordType.Armour) continue;
            if (findMesh(other.Mesh) is not { } trousers) continue;
            return new Spec(bodyPath.ToLowerInvariant(), false, null, TrousersPath: trousers.ToLowerInvariant());
        }

        return null;
    }

    /// <summary>
    /// Applies <paramref name="spec"/> to <paramref name="mesh"/> in place before welding and GPU upload; <paramref name="regions"/> tells the
    /// body's vertices' regions (the wearer's, <see cref="CharacterContent.LimbHide.Regions"/>; null: none is hidden by region).
    /// </summary>
    internal static void Apply(OgreMesh mesh, Spec spec, BodyRegionMap? regions = null)
    {
        var body = ReferenceMesh(spec.BodyPath);
        if (body is null) return;

        if (spec.PushOut) PushOut(mesh, body, spec, regions);

        if (spec.CoatPath is not null && ReferenceMesh(spec.CoatPath) is { } coat)
            OgreMeshArmourFit.TuckUnderCoat(mesh, coat, body, bone => bone < 64 && (spec.ArmBones & (1UL << bone)) != 0);

        if (spec.TrousersPath is not null && ReferenceMesh(spec.TrousersPath) is { } trousers)
            OgreMeshArmourFit.TuckUnderTrousers(mesh, trousers, body);
    }

    #endregion

    #region Helpers

    /// <summary>
    /// Pushes <paramref name="mesh"/> clear of <paramref name="body"/>, but not where the nearest body vertex's part-map bit
    /// (<see cref="CharacterContent.PartBitAt"/>) is among <paramref name="spec"/>'s hidden parts or its region (<paramref name="regions"/>) among
    /// its hidden regions.
    /// </summary>
    static void PushOut(OgreMesh mesh, OgreMesh body, Spec spec, BodyRegionMap? regions)
    {
        var map = spec.PartMap is null ? null : PartMapOf(spec.PartMap);
        if (regions is null || spec.HiddenRegions == BodyRegions.None) regions = null;
        if (map is null && regions is null)
        {
            OgreMeshArmourFit.PushOutFromBody(mesh, body);
            return;
        }

        OgreMeshArmourFit.PushOutFromBody(mesh, body, v => HiddenPart(map, v, spec) || HiddenRegion(regions, v, spec));
    }

    /// <summary>
    /// Whether body vertex <paramref name="v"/>'s part-map part (<paramref name="map"/>'s bit under its texture coordinate) is hidden.
    /// </summary>
    static bool HiddenPart(RgbaImage? map, OgreMeshArmourFit.BodyVertex v, Spec spec) =>
        map is not null && v.Uv is { } uv && (CharacterContent.PartBitAt(map, uv) & spec.HiddenParts) != 0;

    /// <summary>
    /// Whether body vertex <paramref name="v"/>'s region (<see cref="BodyRegionMap.At"/>, as the body's vertices are marked) is hidden.
    /// </summary>
    static bool HiddenRegion(BodyRegionMap? regions, OgreMeshArmourFit.BodyVertex v, Spec spec) =>
        regions?.At(v.Bone, v.Position) is { } region && (spec.HiddenRegions & (BodyRegions)(1u << (int)region)) != 0;

    /// <summary>
    /// Reads and caches a race part map; null if unreadable or refused (a DXT file, as the original refuses it).
    /// </summary>
    static RgbaImage? PartMapOf(string path) => PartMaps.GetOrAdd(path, static p => CharacterContent.PartMapImage(p, []));

    /// <summary>
    /// Bare file name of a stored FCS mesh path (Kenshi resolves meshes by file name).
    /// </summary>
    static string BareName(string fcsPath) => Path.GetFileName(fcsPath.Replace('\\', '/'));

    /// <summary>
    /// Reads and caches a reference body, coat or headgear mesh; null if unreadable.
    /// </summary>
    internal static OgreMesh? ReferenceMesh(string path) => Refs.GetOrAdd(path, static p =>
    {
        try
        {
            return OgreMeshReader.ReadFile(p);
        }
        catch (Exception e) when (e is OgreFormatException or IOException or EndOfStreamException or InvalidDataException)
        {
            return null;
        }
    });

    #endregion
}
