using Meitou.Data.Fcs;
using Meitou.Data.Save;

namespace Meitou.Tests.Save;

/// <summary>
/// <see cref="SaveBuilder.NextNumber"/> and the number memo of <see cref="SaveGame.NumberOf"/> behind it: the number a file hands out next must be
/// the one the LINQ scan it replaced gave, including ids that are no number, ids whose text changes after a first read and files with no records.
/// </summary>
public class NextNumberTests
{
    /// <summary>
    /// What <see cref="SaveBuilder.NextNumber"/> was: one more than the highest numeric id, counting the file's own next id.
    /// </summary>
    static int ReferenceNextNumber(SaveFile file) =>
        file.Records.Count == 0
            ? Math.Max(file.Data.NextId, 0) + 1
            : Math.Max(file.Data.NextId, file.Records.Max(r => Math.Max(r.Id, SaveGame.NumberOf(r)))) + 1;

    /// <summary>
    /// A file with records of the given (id, string id) pairs and the given next id.
    /// </summary>
    static SaveFile FileOf(int nextId, params (int Id, string StringId)[] records)
    {
        var file = new SaveFile();
        file.Data.NextId = nextId;
        foreach (var (id, stringId) in records) file.Records.Add(new FcsRecord { Id = id, StringId = stringId });

        return file;
    }

    /// <summary>
    /// The number is the reference's for files with no records, a next id above, below and under zero, ids from the text and from the id field,
    /// text that is no number (none, a bare number, a number without a dash, a dash first, too many digits) and a mix.
    /// </summary>
    [Theory]
    [MemberData(nameof(Files))]
    public void The_next_number_is_the_one_the_scan_gave(SaveFile file, int expected)
    {
        Assert.Equal(expected, ReferenceNextNumber(file));
        Assert.Equal(expected, SaveBuilder.NextNumber(file));
    }

    /// <summary>
    /// The files of <see cref="The_next_number_is_the_one_the_scan_gave"/> with the number each must give (written out, so the reference is checked
    /// as well).
    /// </summary>
    public static TheoryData<SaveFile, int> Files() => new()
    {
        { FileOf(0), 1 },
        { FileOf(-7), 1 },
        { FileOf(41), 42 },
        { FileOf(0, (0, "5-a.mod")), 6 },
        { FileOf(100, (0, "5-a.mod")), 101 },
        { FileOf(0, (0, "5-a.mod"), (0, "12-quick.save-INGAME"), (0, "7-b.mod")), 13 },
        { FileOf(0, (30, "5-a.mod"), (0, "12-b.mod")), 31 },
        { FileOf(-5, (0, "abc"), (0, ""), (0, "42"), (0, "-9-x"), (0, "x-8")), 1 },
        { FileOf(3, (0, "99999999999-x"), (0, "007-y")), 8 },
        { FileOf(0, (-1, "-3-neg"), (0, "2-z")), 3 },
    };

    /// <summary>
    /// A record whose string id is replaced after its number was read gives the new number (the memo is tied to the text it was worked out from, so
    /// a record renamed by a capture is not read with a stale number), also when the new text is another string of the same length.
    /// </summary>
    [Fact]
    public void A_renamed_record_is_read_again()
    {
        var file = FileOf(0, (0, "5-a.mod"), (0, "6-b.mod"));
        Assert.Equal(7, SaveBuilder.NextNumber(file));

        file.Records[0].StringId = "40-a.mod";
        Assert.Equal(41, SaveBuilder.NextNumber(file));

        file.Records[0].StringId = "9-a.mod";
        Assert.Equal(10, SaveBuilder.NextNumber(file));
        Assert.Equal(ReferenceNextNumber(file), SaveBuilder.NextNumber(file));
    }

    /// <summary>
    /// A second call after nothing changed gives the same number, and the number is parsed from the text of a string built at run time (not an
    /// interned literal).
    /// </summary>
    [Fact]
    public void Asking_again_gives_the_same_number_for_a_string_built_at_run_time()
    {
        string stringId = string.Concat("1", new string('2', 2), "-built");
        var file = FileOf(0, (0, stringId));

        Assert.Equal(123, SaveBuilder.NextNumber(file));
        Assert.Equal(123, SaveBuilder.NextNumber(file));
        Assert.Equal(122, SaveGame.NumberOf(file.Records[0]));
    }
}
