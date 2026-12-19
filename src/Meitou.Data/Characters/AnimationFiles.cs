using Meitou.Data.Fcs;

namespace Meitou.Data.Characters;

/// <summary>
/// The skeleton files a character's skeleton takes extra animations from (docs/animation.md, "Animation files"): the ANIMATION_FILE records of its
/// race's <c>animation files</c>, then of its own record's, latest-created first, each giving its <c>male animation</c> or <c>female animation</c>. A
/// clip is looked for in these in order, then in the body's own skeleton; a file named twice is linked once.
/// </summary>
public static class AnimationFiles
{
    /// <summary>
    /// One linked skeleton file from an ANIMATION_FILE record and whether startup track preprocessing runs on it (<c>preprocess</c>, default true in
    /// <c>fcs.def</c>; <c>kenshi_x64.exe @ 0x1408725d3</c>).
    /// </summary>
    internal readonly record struct LinkedFile(string Path, bool Preprocess);

    /// <summary>
    /// The files of a character of <paramref name="race"/> made from <paramref name="character"/> (its CHARACTER or ANIMAL_CHARACTER record, if any),
    /// in link order.
    /// </summary>
    public static IReadOnlyList<string> Of(GameDatabase db, GameRecord race, GameRecord? character, bool female) =>
        [.. EntriesOf(db, race, character, female).Select(e => e.Path)];

    /// <summary>
    /// The files of a character of <paramref name="race"/> made from <paramref name="character"/>, in link order, with each ANIMATION_FILE's
    /// <c>preprocess</c> flag.
    /// </summary>
    internal static IReadOnlyList<LinkedFile> EntriesOf(GameDatabase db, GameRecord race, GameRecord? character, bool female) =>
        LinkedEntries(db, Records(db, race).Concat(character is null ? [] : Records(db, character)), female ? "female animation" : "male animation");

    /// <summary>
    /// Every ANIMATION_FILE's male and female file, in the order <see cref="Of"/> would link them: every file some body may link, each once.
    /// </summary>
    public static IReadOnlyList<string> All(GameDatabase db)
    {
        var records = db.OfType(FcsRecordType.AnimationFile).OrderBy(r => r.StringId, StringComparer.Ordinal).ToList();
        return LinkedEntries(db, records, "male animation").Concat(LinkedEntries(db, records, "female animation"))
            .Select(e => e.Path)
            .DistinctBy(BareName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// The ANIMATION_FILE records <paramref name="owner"/>'s <c>animation files</c> list names, in list order (missing ones left out).
    /// </summary>
    static IEnumerable<GameRecord> Records(GameDatabase db, GameRecord owner) => owner.GetReferences("animation files")
        .Select(r => db.Find(r.TargetStringId)).OfType<GameRecord>().Where(r => r.Type == FcsRecordType.AnimationFile);

    /// <summary>
    /// The <paramref name="field"/> paths and <c>preprocess</c> flags of <paramref name="records"/>, sorted by the load-order index of the file that
    /// created each record, highest first (the game's qsort on <c>GameData::createdIndex</c>); records of one file keep their list order (the game's
    /// qsort leaves ties in no defined order). The game links the bare file name, so one name links once.
    /// </summary>
    static IReadOnlyList<LinkedFile> LinkedEntries(GameDatabase db, IEnumerable<GameRecord> records, string field) => records
        .OrderByDescending(r => db.Files.IndexOf(r.DefinedBy))
        .Select(r => new LinkedFile(r.GetPath(field), r.GetBool("preprocess", true)))
        .Where(e => e.Path.Length > 0)
        .DistinctBy(e => BareName(e.Path), StringComparer.OrdinalIgnoreCase)
        .ToList();

    /// <summary>
    /// The file name of an FCS path, whichever separator it uses.
    /// </summary>
    public static string BareName(string fcsPath) => Path.GetFileName(fcsPath.Replace('\\', '/'));
}