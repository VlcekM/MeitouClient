using Meitou.Data.Fcs;
using Meitou.Data.Save;

namespace Meitou.Tests.Save;

/// <summary>
/// <see cref="SaveBuilder.NextNumber"/> and the number memo of <see cref="SaveGame.NumberOf"/> behind it: the number a file hands out next must be
/// the one the LINQ scan it replaced gave, including ids whose text changes after a first read.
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
    /// A numeric record id can exceed every number parsed from a string id.
    /// </summary>
    [Fact]
    public void The_next_number_is_the_one_the_scan_gave()
    {
        var file = FileOf(0, (30, "5-a.mod"), (0, "12-b.mod"));

        Assert.Equal(31, ReferenceNextNumber(file));
        Assert.Equal(31, SaveBuilder.NextNumber(file));
    }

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
