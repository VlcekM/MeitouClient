using System.Numerics;
using Meitou.Data.Fcs;

namespace Meitou.Tests.Fcs;

/// <summary>
/// <see cref="FcsRecord"/> makes each of its tables when first asked for (<c>Interlocked.CompareExchange</c>, one thread's table wins): a record that
/// touched only some of them must hold and write what a record built with every table made up front does, and threads asking for the same table of a
/// record at once must all get one table.
/// </summary>
public class FcsRecordLazyTablesTests
{
    #region Setup

    /// <summary>
    /// How many tables a record has: bools, floats, ints, vectors, quaternions, strings, filenames, references and instances.
    /// </summary>
    const int TableCount = 9;

    /// <summary>
    /// How many threads ask for a record's tables at once.
    /// </summary>
    const int Threads = 8;

    /// <summary>
    /// How many records the threads race over.
    /// </summary>
    const int Records = 1500;

    /// <summary>
    /// The table with number <paramref name="table"/> of <paramref name="record"/>, as an object (asking for it makes it).
    /// </summary>
    static object TableOf(FcsRecord record, int table) => table switch
    {
        0 => record.Bools,
        1 => record.Floats,
        2 => record.Ints,
        3 => record.Vector3S,
        4 => record.Vector4S,
        5 => record.Strings,
        6 => record.Filenames,
        7 => record.References,
        _ => record.Instances,
    };

    /// <summary>
    /// Fills the tables of <paramref name="record"/> that <paramref name="mask"/> selects (bit k: table k), each with a key.
    /// </summary>
    static void Fill(FcsRecord record, int mask)
    {
        if ((mask & 1) != 0) record.Bools["a"] = true;
        if ((mask & 2) != 0) record.Floats["a"] = 1.5f;
        if ((mask & 4) != 0) record.Ints["a"] = 7;
        if ((mask & 8) != 0) record.Vector3S["a"] = new Vector3(1, 2, 3);
        if ((mask & 16) != 0) record.Vector4S["a"] = new Vector4(1, 2, 3, 4);
        if ((mask & 32) != 0) record.Strings["a"] = "x";
        if ((mask & 64) != 0) record.Filenames["a"] = "m.mesh";
        if ((mask & 128) != 0) record.References["a"] = [new FcsReference("2-t", 1, 2, 3)];
        if ((mask & 256) != 0) record.Instances.Add(new FcsInstance { Id = "i", Target = "3-t", Position = new Vector3(4, 5, 6) });
    }

    /// <summary>
    /// A record with the fields every test gives it, its tables made on demand.
    /// </summary>
    static FcsRecord NewRecord() => new() { Type = 19, Name = "Line", StringId = "1-t", Id = 1 };

    /// <summary>
    /// The bytes of a file holding <paramref name="record"/>.
    /// </summary>
    static byte[] Bytes(FcsRecord record)
    {
        var file = new FcsFile { FileType = FcsFileType.V17 };
        file.Records.Add(record);
        using var stream = new MemoryStream();
        FcsWriter.Write(file, stream);
        return stream.ToArray();
    }

    #endregion

    #region Equal to an eager build

    /// <summary>
    /// The masks tried: nothing filled, each table alone and every table.
    /// </summary>
    public static TheoryData<int> Masks() => [0, 1, 2, 4, 8, 16, 32, 64, 128, 256, 511, 0b101010101, 0b010101010];

    /// <summary>
    /// A record that touched only the tables it filled writes the same bytes as one whose every table was made first, and reads back with the same
    /// values. Catches a table missing from a lazy record's file or a lazily made one that differs from an eager one.
    /// </summary>
    [Theory]
    [MemberData(nameof(Masks))]
    public void A_lazy_record_writes_what_an_eager_one_does(int mask)
    {
        var lazy = NewRecord();
        Fill(lazy, mask);
        var eager = NewRecord();
        for (int table = 0; table < TableCount; table++) TableOf(eager, table);
        Fill(eager, mask);

        byte[] bytes = Bytes(lazy);

        Assert.Equal(Bytes(eager), bytes);
        var back = FcsReader.Read(new MemoryStream(bytes)).Records[0];
        Assert.Equal(Bytes(eager), Bytes(back));
        AssertSameTables(eager, lazy);
    }

    /// <summary>
    /// Fails unless every table of the two records holds the same keys and values.
    /// </summary>
    static void AssertSameTables(FcsRecord expected, FcsRecord actual)
    {
        Assert.Equal(expected.Bools, actual.Bools);
        Assert.Equal(expected.Floats, actual.Floats);
        Assert.Equal(expected.Ints, actual.Ints);
        Assert.Equal(expected.Vector3S, actual.Vector3S);
        Assert.Equal(expected.Vector4S, actual.Vector4S);
        Assert.Equal(expected.Strings, actual.Strings);
        Assert.Equal(expected.Filenames, actual.Filenames);
        Assert.Equal(expected.References.Keys, actual.References.Keys);
        Assert.Equal(expected.Instances.Count, actual.Instances.Count);
    }

    /// <summary>
    /// Asking for a table again gives the table already made, with what was put in it, and a table asked for first by a read is empty.
    /// </summary>
    [Fact]
    public void A_table_is_made_once_and_starts_empty()
    {
        var record = NewRecord();
        for (int table = 0; table < TableCount; table++)
        {
            var first = TableOf(record, table);
            Assert.Same(first, TableOf(record, table));
        }

        Assert.Empty(record.Ints);
        Assert.Empty(record.Strings);
        Assert.Empty(record.Instances);

        record.Ints["k"] = 3;
        Assert.Equal(3, record.Ints["k"]);
        Assert.Single(record.Ints);
    }

    /// <summary>
    /// <see cref="FcsRecord.Reserve"/> on a record makes its tables as an ordinary first ask would: empty, and the same ones afterwards.
    /// </summary>
    [Fact]
    public void Reserving_room_makes_the_same_empty_tables()
    {
        var record = NewRecord();

        record.Reserve(ints: 40, floats: 5, bools: 8, strings: 3);
        var ints = record.Ints;
        record.Ints["k"] = 1;

        Assert.Same(ints, record.Ints);
        Assert.Equal(1, record.Ints["k"]);
        Assert.Empty(record.Floats);
        Assert.Empty(record.Bools);
        Assert.Empty(record.Strings);
    }

    #endregion

    #region Threads

    /// <summary>
    /// Threads that ask for the first table of a fresh record at the same moment (every record is a new race, the threads start each one together)
    /// and each in its own order, all get the one table the record keeps, for every table, and what each then writes to it is kept.
    /// </summary>
    [Fact]
    public async Task Threads_touching_a_table_for_the_first_time_at_once_get_one_table()
    {
        var records = Enumerable.Range(0, Records).Select(_ => NewRecord()).ToArray();
        var seen = new object[Threads, Records, TableCount];
        using var barrier = new Barrier(Threads);

        var workers = Enumerable.Range(0, Threads).Select(t => Task.Factory.StartNew(() => Touch(t, records, seen, barrier),
            TaskCreationOptions.LongRunning));
        await Task.WhenAll(workers);

        AssertOneTablePerRecord(records, seen);
    }

    /// <summary>
    /// One thread's part of the race: for each record, waits for the others, then asks for every table starting at its own.
    /// </summary>
    static void Touch(int thread, FcsRecord[] records, object[,,] seen, Barrier barrier)
    {
        for (int r = 0; r < records.Length; r++)
        {
            barrier.SignalAndWait();
            for (int step = 0; step < TableCount; step++)
            {
                int table = (thread + step) % TableCount;
                seen[thread, r, table] = TableOf(records[r], table);
            }
        }
    }

    /// <summary>
    /// Fails unless every thread saw, for every record and table, the table the record holds now, and a key set on a table afterwards is kept.
    /// </summary>
    static void AssertOneTablePerRecord(FcsRecord[] records, object[,,] seen)
    {
        for (int r = 0; r < records.Length; r++)
        {
            for (int table = 0; table < TableCount; table++)
            {
                object kept = TableOf(records[r], table);
                for (int thread = 0; thread < Threads; thread++) Assert.Same(kept, seen[thread, r, table]);
            }

            records[r].Ints["k"] = r;
            Assert.Equal(r, records[r].Ints["k"]);
        }
    }

    #endregion
}
