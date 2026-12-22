using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Game.DevTools;
using Meitou.Simulation.Factions;

namespace Meitou.Tests.Gameplay;

/// <summary>
/// The wiki export's squad composition: the count ranges it states are the squad factory's, and what a template cannot make is left out.
/// </summary>
public class WikiSquadCompositionTests
{
    /// <summary>
    /// Builds a minimal FCS record with the given id, type and name.
    /// </summary>
    static FcsRecord Rec(string id, FcsRecordType type, string name) => new() { StringId = id, Flags = 0x10, Name = name, RecordType = type };

    /// <summary>
    /// Builds a reference entry with the given target id and v0/v1 counts.
    /// </summary>
    static FcsReference Ref(string id, int v0 = 0, int v1 = 0) => new(id, v0, v1, 0);

    /// <summary>
    /// A template with every list the composition reads: fixed, sentinel, ranged, reversed and empty entries, weighted picks, animals and squads.
    /// </summary>
    static (GameDatabase Db, SquadTemplate Template) Database()
    {
        var chars = new[] { "Boss", "Guard", "Archer", "Recruit", "Veteran", "Nobody" }
            .Select((n, i) => Rec($"{i + 1}-t", FcsRecordType.Character, n))
            .ToList();
        var dog = Rec("10-t", FcsRecordType.AnimalCharacter, "Dog");
        var slaves = Rec("20-t", FcsRecordType.SquadTemplate, "Chain gang");
        var mates = Rec("21-t", FcsRecordType.SquadTemplate, "Lodgers");
        var squad = Rec("30-t", FcsRecordType.SquadTemplate, "Patrol");
        squad.References["leader"] = [Ref("1-t", 1, 100)];
        squad.References["squad"] = [Ref("2-t", 3, 0), Ref("3-t", 2, 100), Ref("6-t", 0, 0)];
        squad.References["squad2"] = [Ref("4-t", 2, 5), Ref("5-t", 4, 1)];
        squad.References["choosefrom list"] = [Ref("4-t", 0), Ref("5-t", 25), Ref("6-t", -1)];
        squad.Ints["num random chars"] = 1;
        squad.Ints["num random chars max"] = 3;
        squad.References["animals"] = [Ref("10-t", 1, 2)];
        squad.References["slaves"] = [Ref("20-t")];
        squad.References["housemates"] = [Ref("21-t", 1, 2)];

        var file = new FcsFile();
        file.Records.AddRange([.. chars, dog, slaves, mates, squad]);
        var db = new GameDatabase();
        db.Apply(file, "test.mod");

        return (db, SquadTemplate.From(db.Find("30-t")!));
    }

    /// <summary>
    /// Entry name, min and max of one counted list.
    /// </summary>
    static List<(string Name, int Min, int Max)> Counted(SortedDictionary<string, object?> composition, string key) =>
        [.. ((List<object>)composition[key]!)
            .Cast<SortedDictionary<string, object?>>()
            .Select(e => ((string)e["name"]!, (int)e["min"]!, (int)e["max"]!))];

    /// <summary>
    /// Fixed, sentinel, ranged, reversed and zero-count entries follow the squad factory range rule, and absent lists are omitted.
    /// </summary>
    [Fact]
    public void Member_counts_follow_the_range_rule()
    {
        var (db, template) = Database();
        var composition = WikiSquadComposition.Of(db, template);

        Assert.Equal([("Guard", 3, 3), ("Archer", 2, 2)], Counted(composition, "squad"));
        Assert.Equal([("Recruit", 2, 5), ("Veteran", 4, 4)], Counted(composition, "squad2"));
        Assert.Equal([("Dog", 1, 2)], Counted(composition, "animals"));
        Assert.Equal([("Lodgers", 1, 2)], Counted(composition, "housemates"));
        Assert.Equal([("Boss", 1, 1)], [Counted(new() { ["l"] = new List<object> { composition["leader"]! } }, "l")[0]]);
        Assert.False(composition.ContainsKey("animals2"));
        Assert.False(composition.ContainsKey("prisoners"));
    }

    /// <summary>
    /// Random pick weights turn 0 into 100 and drop entries with non-positive weight.
    /// </summary>
    [Fact]
    public void Random_picks_keep_their_weights_and_drop_unweighted_entries()
    {
        var (db, template) = Database();
        var random = (SortedDictionary<string, object?>)WikiSquadComposition.Of(db, template)["random"]!;

        Assert.Equal(1, random["min"]);
        Assert.Equal(3, random["max"]);

        var from = ((List<object>)random["from"]!)
            .Cast<SortedDictionary<string, object?>>()
            .Select(e => ((string)e["name"]!, (int)e["weight"]!));
        Assert.Equal([("Recruit", 100), ("Veteran", 25)], from);
    }

    /// <summary>
    /// Every rolled member count from <see cref="SquadFactory.Count"/> stays within <see cref="SquadFactory.MemberRange"/>.
    /// </summary>
    [Fact]
    public void Every_factory_roll_lies_inside_the_stated_range()
    {
        var (_, template) = Database();
        foreach (var entry in template.Squad.Concat(template.Squad2).Concat(template.Animals))
        {
            var (least, most) = SquadFactory.MemberRange(entry);
            for (ulong roll = 0; roll < 2000; roll += 7)
            {
                int n = SquadFactory.Count(entry.V0, entry.V1, 1, false, roll * 0x9E3779B97F4A7C15UL);
                Assert.InRange(n, least, most);
            }
        }
    }
}
