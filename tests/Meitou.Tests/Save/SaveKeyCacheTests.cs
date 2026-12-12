using Meitou.Content;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Save;
using Meitou.Simulation.Bodies;

namespace Meitou.Tests.Save;

/// <summary>
/// The key-name caches of a save capture: <see cref="Hand"/> makes the five key names of a prefix once, <see cref="MedicalState.WriteSave"/> those
/// of each body part, and <see cref="SaveItem.WriteTags"/> walks a record's keys for the mod marks it replaces. Each must write and read the keys
/// that building the names fresh gives, and a record written again after a change must show the change, not what the first write left.
/// </summary>
public class SaveKeyCacheTests
{
    #region Hand

    /// <summary>
    /// The suffixes of a handle's five keys, in the order the game writes them.
    /// </summary>
    static readonly string[] HandSuffixes = ["TYPE", "C", "CS", "I", "S"];

    /// <summary>
    /// Writes a handle with the key names built fresh from <paramref name="prefix"/>: the reference the cached names are compared with.
    /// </summary>
    static void WriteFresh(FcsRecord record, string prefix, Hand hand)
    {
        int[] values = [hand.Type, hand.C, hand.Cs, hand.I, hand.S];
        for (int i = 0; i < HandSuffixes.Length; i++) record.Ints[prefix + HandSuffixes[i]] = values[i];
    }

    /// <summary>
    /// Writing a handle gives the same keys, in the same order and with the same values, as building the names by hand, and reading either record
    /// gives the handle back, for the prefixes the game uses, an empty one and one the cache has not met.
    /// </summary>
    [Theory]
    [InlineData("handle")]
    [InlineData("carrying")]
    [InlineData("slaver")]
    [InlineData("ownedby")]
    [InlineData("")]
    [InlineData("tjobT3")]
    public void A_written_handle_has_the_keys_built_fresh(string prefix)
    {
        var hand = new Hand(5, 11, -22, 33, 44);
        var cached = new FcsRecord();
        var fresh = new FcsRecord();

        hand.Write(cached, prefix);
        WriteFresh(fresh, prefix, hand);

        Assert.Equal(fresh.Ints.Select(p => (p.Key, p.Value)), cached.Ints.Select(p => (p.Key, p.Value)));
        Assert.Equal(hand, Hand.Read(cached, prefix));
        Assert.Equal(hand, Hand.Read(fresh, prefix));
        Assert.Equal(hand.I, Hand.SlotOf(fresh, prefix));
        Assert.True(Hand.IsComplete(fresh, prefix));
    }

    /// <summary>
    /// A handle written again under the same prefix (the cache is warm) replaces the first, for every part, and a record that only has some of the
    /// five keys reads and tests as it does without the cache: no slot is the null handle, and a part missing reads 0.
    /// </summary>
    [Fact]
    public void A_handle_written_again_or_partly_present_reads_as_it_stands()
    {
        var record = new FcsRecord();
        new Hand(5, 1, 2, 3, 4).Write(record, "handle");
        var second = new Hand(6, 10, 20, 30, 40);

        second.Write(record, "handle");

        Assert.Equal(second, Hand.Read(record, "handle"));
        Assert.Equal(30, Hand.SlotOf(record, "handle"));

        var partial = new FcsRecord { Ints = { ["handleI"] = 8, ["handleC"] = 9 } };
        Assert.Equal(new Hand(0, 9, 0, 8, 0), Hand.Read(partial, "handle"));
        Assert.False(Hand.IsComplete(partial, "handle"));
        Assert.Equal(Hand.Null, Hand.Read(new FcsRecord { Ints = { ["handleC"] = 9 } }, "handle"));
        Assert.Equal(0, Hand.SlotOf(new FcsRecord(), "handle"));
    }

    /// <summary>
    /// More prefixes than the cache holds (a prefix made from data, such as an order's number) each still give their own five keys, the early ones
    /// and the late ones alike.
    /// </summary>
    [Fact]
    public void Prefixes_beyond_what_the_cache_holds_still_give_their_own_keys()
    {
        var record = new FcsRecord();
        string[] prefixes = [.. Enumerable.Range(0, 1200).Select(i => "tjobT" + i)];

        for (int i = 0; i < prefixes.Length; i++) new Hand(i, i + 1, i + 2, i + 3, i + 4).Write(record, prefixes[i]);

        for (int i = 0; i < prefixes.Length; i++)
        {
            Assert.Equal(new Hand(i, i + 1, i + 2, i + 3, i + 4), Hand.Read(record, prefixes[i]));
            Assert.Equal(i + 3, record.Ints[prefixes[i] + "I"]);
        }

        Assert.Equal(prefixes.Length * 5, record.Ints.Count);
    }

    /// <summary>
    /// Many threads writing and reading handles at once (a capture's several writers) each get their own handle back.
    /// </summary>
    [Fact]
    public void Handles_written_on_many_threads_read_back()
    {
        string[] prefixes = ["handle", "carrying", "slaver", "ownedby", "x0", "x1", "x2", "x3"];

        Parallel.For(0, 16, worker =>
        {
            var record = new FcsRecord();
            for (int round = 0; round < 200; round++)
            {
                string prefix = prefixes[(worker + round) % prefixes.Length];
                var hand = new Hand(worker, round, round + 1, round + 2, round + 3);
                hand.Write(record, prefix);
                Assert.Equal(hand, Hand.Read(record, prefix));
            }
        });
    }

    #endregion

    #region Limb keys

    /// <summary>
    /// How many parts the body of <see cref="BodyOf"/> has: more than the cache holds, so the last ones are made as they are written.
    /// </summary>
    const int PartCount = 60;

    /// <summary>
    /// A body of <see cref="PartCount"/> parts, each with values of its own.
    /// </summary>
    static MedicalState BodyOf()
    {
        var parts = Enumerable.Range(0, PartCount).Select(PartOf);
        return new MedicalState(parts);
    }

    /// <summary>
    /// Part <paramref name="k"/>: a template of its own and distinct values for every saved field.
    /// </summary>
    static HealthPart PartOf(int k)
    {
        var template = new BodyPartTemplate { StringId = $"{k}-part", Name = "Part " + k, Type = BodyPartType.Torso };
        return new HealthPart(template, 10 + k, 100)
        {
            Flesh = 50 + k,
            Stun = k + 0.25f,
            Bandage = k + 0.5f,
            Rig = k + 0.75f,
            Wear = k * 0.125f,
            HitMult = 1 + k * 0.01f,
        };
    }

    /// <summary>
    /// What <see cref="MedicalState.WriteSave"/> writes for the parts, worked out with the key names built by hand.
    /// </summary>
    static (Dictionary<string, float> Floats, Dictionary<string, string> Strings) ExpectedParts(MedicalState body)
    {
        var floats = new Dictionary<string, float>();
        var strings = new Dictionary<string, string>();
        for (int k = 0; k < body.Parts.Count; k++)
        {
            var p = body.Parts[k];
            floats["flesh" + k] = p.Flesh;
            floats["hit" + k] = p.HitWeight;
            floats["bandage" + k] = p.Bandage;
            floats["rig" + k] = p.Rig;
            floats["stun" + k] = p.Stun;
            floats["wear" + k] = p.Wear;
            floats["hitmult" + k] = p.HitMult;
            strings["sid" + k] = p.Template.StringId;
        }

        return (floats, strings);
    }

    /// <summary>
    /// Fails unless the part keys <paramref name="body"/> writes are exactly those worked out by hand.
    /// </summary>
    static void AssertPartKeys(MedicalState body)
    {
        var floats = new Dictionary<string, float>();
        var strings = new Dictionary<string, string>();
        body.WriteSave(floats, new Dictionary<string, bool>(), strings);

        var (expectedFloats, expectedStrings) = ExpectedParts(body);
        foreach (var (key, value) in expectedFloats) Assert.Equal(value, floats[key]);
        foreach (var (key, value) in expectedStrings) Assert.Equal(value, strings[key]);
        Assert.Equal(PartCount * 7, floats.Keys.Count(k => char.IsDigit(k[^1])));
        Assert.Equal(PartCount, strings.Count);
    }

    /// <summary>
    /// A body with more parts than the key cache holds writes every part under the key names built by hand, the cached parts and the rest.
    /// </summary>
    [Fact]
    public void Every_part_of_a_long_body_is_written_under_its_own_keys()
    {
        AssertPartKeys(BodyOf());
    }

    /// <summary>
    /// A body written, changed (as a part is hurt, bandaged and the template swapped) and written again into the same tables shows the change in
    /// every part: the cached key names do not hold the values.
    /// </summary>
    [Fact]
    public void A_body_written_again_after_a_change_shows_the_change()
    {
        var body = BodyOf();
        var floats = new Dictionary<string, float>();
        var bools = new Dictionary<string, bool>();
        var strings = new Dictionary<string, string>();
        body.WriteSave(floats, bools, strings);

        foreach (int k in new[] { 0, 7, 47, 48, 59 })
        {
            body.Parts[k].Flesh = -k - 1;
            body.Parts[k].Bandage = 99;
        }

        body.WriteSave(floats, bools, strings);

        Assert.Equal(-1, floats["flesh0"]);
        Assert.Equal(-48, floats["flesh47"]);
        Assert.Equal(-49, floats["flesh48"]);
        Assert.Equal(-60, floats["flesh59"]);
        Assert.Equal(99, floats["bandage48"]);
        Assert.Equal(51, floats["flesh1"]);
        AssertPartKeys(body);
    }

    #endregion

    #region Item tags

    /// <summary>
    /// The mod marks a record holds, by mod, read straight off its string keys.
    /// </summary>
    static Dictionary<string, string> MarksOf(FcsRecord record) =>
        record.Strings.Where(p => p.Key.StartsWith(SaveItem.ModTagKey + " ", StringComparison.Ordinal))
            .ToDictionary(p => p.Key[(SaveItem.ModTagKey.Length + 1)..], p => p.Value);

    /// <summary>
    /// Writing marks again on a record that holds others replaces them: the shared mark and each mod's follow the new text, a mod left out loses its
    /// key and the record's other string keys stay, in the order they were. Catches a key list walked and edited at once, or a mod key left behind.
    /// </summary>
    [Fact]
    public void Tags_written_again_replace_the_old_marks_and_keep_other_keys()
    {
        var record = new FcsRecord();
        record.Strings["name"] = "Sword";
        string first = ItemTags.With(ItemTags.With(ItemTags.WithShared("", "shared one"), "mod-a", "a1"), "mod-b", "b1");
        SaveItem.WriteTags(record, first);
        record.Strings["last"] = "end";
        Assert.Equal(first, SaveItem.TagsOf(record));

        string second = ItemTags.With(ItemTags.With("", "mod-b", "b2"), "mod-c", "c1");
        SaveItem.WriteTags(record, second);

        Assert.Equal(second, SaveItem.TagsOf(record));
        Assert.Equal(new Dictionary<string, string> { ["mod-b"] = "b2", ["mod-c"] = "c1" }, MarksOf(record));
        Assert.False(record.Strings.ContainsKey(SaveItem.ModTagKey));
        Assert.Equal("Sword", record.Strings["name"]);
        Assert.Equal("end", record.Strings["last"]);

        SaveItem.WriteTags(record, "");
        Assert.Empty(MarksOf(record));
        Assert.Equal("", SaveItem.TagsOf(record));
        Assert.Equal(["name", "last"], record.Strings.Keys);
    }

    #endregion
}
