using Meitou.Tests.Combat;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Pins the state hashes of the scripted scenarios the other tests use, so a refactor that is meant to change nothing is checked to change nothing
/// (<see cref="A_scenario_hashes_the_same_at_1_4_and_16_threads"/> only checks that the threads agree with each other). A change of behaviour that is
/// meant must update these numbers in the same commit and say so.
/// </summary>
public class GoldenHashTests(ITestOutputHelper output)
{
    static readonly Dictionary<string, ulong[]> Golden = new()
    {
        ["wander"] = [0x6A4E88D5BCF56258UL, 0xA2EEE52E528570A1UL, 0xD8C8432B5EFB9613UL, 0x382802C184725973UL, 0x0021863A27A2E6F5UL,
                0xACDD5D5BD000D34FUL],
        ["player"] = [0x81AA500F1D914C79UL, 0x131604FC26D361E0UL, 0xDA334FC6F9A2EDA6UL, 0x69F06A09F9ED7C86UL, 0x570F79705D6A6FA6UL,
                0x533F39D56B0DC85DUL],
        ["roaming"] = [0x83371B45CAFFF0D1UL, 0x8A1BE60A9FF2CD24UL, 0x00D3C64EBEE349FCUL, 0x50868D77B580B491UL, 0x2B14CB0AA7C7DB82UL,
                0xB3539D8706E846DDUL],
        ["bodies"] = [0x9621C0A4ADE358C1UL, 0xDD7354CA0141CDB2UL, 0xF875ECA02C90675FUL, 0x4144FD90255DEEFCUL, 0x3251AC8A7C2E5073UL,
                0x467CA050431AA989UL, 0xBF2454811D955EC1UL],
        ["fight"] = [0x94A446392684597CUL, 0x752396DF368B78AAUL, 0x83A98B926D05F194UL, 0xF135A2EAF2EEB422UL, 0x0F52DC61AB6D4B12UL],
        ["duels"] = [0x7B8EF1E567F937C5UL, 0x9471507468B0E447UL, 0x34C5F7119AACFE5CUL, 0x2723AAE7C567970AUL, 0x9665C0460CD938B3UL,
                0xBDE19479F3EE4AB4UL],
        ["wander-parts"] = [0x4711335D73CB7425UL, 0xAC411489D87E312FUL, 0xB613D3D6F263BA8FUL, 0xE6BFC4C3CC7F7861UL],
        ["town-parts"] = [0x819388EB6633E752UL, 0xA9B216A53D92B918UL, 0xB274B58CB0D977DCUL, 0x89BE92CA5DE355D4UL],
        ["first-aid"] = [0x1F8EE1996E230F5AUL, 0xF088AEB2116E7DB5UL, 0xBDCCD2CD455AA96DUL, 0xF20783B7B7525A26UL, 0x2A9F511EA5F7D7DCUL,
                0x01DF19D16ED49CA8UL],
        ["aggro"] = [0xF2FBC0CE4BA6EF82UL, 0x9EEAAA2DDBB6BBCDUL, 0x46130D0567148C48UL, 0xF44DA9D1B280F839UL, 0xFB2D8DE09A31B9FEUL],
        ["goal-fights"] = [0x66545D1C0EB1A36BUL, 0xA0FDE39401FB019FUL, 0x362EE850DF5C4028UL, 0x86044558C414E028UL],
        ["ranged"] = [0xA1D60B2CA020AD3AUL, 0x14F00AC834F94C69UL, 0xA3C17496C7577374UL, 0xA6BF89AFC25D8461UL, 0xC962B3B78D4087F9UL],
        ["carry"] = [0x4A251B8601D7727AUL, 0xD84D06ACA2FCC4B9UL, 0x8CCACEE4744A5AB7UL, 0xE35B61326EFEC493UL, 0x17638C443A464153UL,
                0xC7CD47009786CD3BUL, 0x72C9064010121805UL],
        ["crime"] = [0x070968703D8F8A28UL, 0xA1629EE1BEAD0AB8UL, 0x4835B20F09849F1DUL, 0xFDBF0D1D44FA100AUL, 0xE6FCFE444F2EC284UL,
                0x4191E5E8DB0DD133UL],
        ["build"] = [0x0BF1D83B68110C29UL, 0x7A9C9611B54FBDE2UL, 0x8799576544B7E322UL, 0x3977BF117F598AB6UL, 0x081C4574B55194F9UL,
                0x293820EC4CB2972BUL, 0x3A232AA7BC48ED37UL, 0xCBD1387E9726A015UL],
        ["dialogue"] = [0xF910880F379A9485UL, 0x30CA1EA163E6A207UL, 0x735E500FCED21F7EUL, 0x6B2A7E8E035D9395UL, 0x0C15EE760055C3FBUL,
                0xC5D1BDA13E8502C4UL],
        ["ai"] = [0x5C297539F578D1ADUL, 0x4C3E2DFA71FFB8C5UL],
        ["arrest"] = [0x3C681266739C0777UL, 0x19BBBDDA31BC3B74UL, 0x32E6D220A8313214UL, 0xF44E14BF75E37884UL, 0x21744723F785EEE5UL],
        ["kidnap"] = [0x79246F376D36B744UL, 0xB772018422DB7A5BUL, 0xAD3FE969FBBC606EUL, 0xCD06ABD94FFA3B66UL, 0x0B1C34890ADD4EFCUL],
        ["production"] = [0xF46D7DE37FEF7B21UL, 0x80C58E38D58BFDE8UL, 0xE5F9765265F8B205UL, 0x03EA1FA7E86D9C97UL, 0x77A20FAD6EB520B2UL,
                0xC21809E4E05740EFUL],
        ["wild"] = [0x7615E0C53C60889CUL, 0x646BC6934EEB60DCUL, 0xB5CD1357BBA906F3UL, 0x34484B868BBD6795UL],
        ["luckyren"] = [0xAEDAEF375DFF4F74UL],
    };

    public static TheoryData<string> ScenarioNames => [.. Scenarios.Select(s => s.Name)];

    static readonly (string Name, Func<int, List<ulong>> Run)[] Scenarios =
    [
        ("wander", t => DeterminismTests.Hashes(7, t)),
        ("player", PlayerTests.Scripted),
        ("roaming", RoamingTests.Scripted),
        ("bodies", t => BodyWiringTests.Hashes(9, t, 2000)),
        ("fight", FightWiringTests.Hashes),
        ("duels", t => DuelTests.Hashes(5, t, out _)),
        ("wander-parts", t => Parts(WanderSystem.Create(11, t, 200, minPartition: 4), 1, 30, 90, 300)),
        ("town-parts", t => Parts(TownParts(t), 1, 40, 200, 700)),
        ("first-aid", FirstAidTests.Scripted),
        ("aggro", t => AggroTests.Hashes(t)),
        ("goal-fights", AggroTests.GoalFightHashes),
        ("ranged", t => RangedTests.Hashes(t)),
        ("carry", CarryTests.Scripted),
        ("crime", CrimeTests.Scripted),
        ("build", ConstructionTests.Scripted),
        ("dialogue", DialogueTests.Scripted),
        ("ai", AiTests.Scripted),
        ("arrest", ArrestTests.Scripted),
        ("kidnap", KidnapTests.Scripted),
        ("production", ProductionTests.Scripted),
        ("wild", WildTests.Scripted),
        ("luckyren", LuckyrenTests.Scripted),
    ];

    /// <summary>
    /// A roaming town with bodies and feeding, cut into many partitions (the other worlds here are mostly one partition at the default size).
    /// </summary>
    static Meitou.Simulation.World TownParts(int threads)
    {
        var db = SyntheticTown.Database(roaming: true, anatomy: true, items: true);
        return SyntheticTown.World(21, threads, db: db, bodies: true, bodyTimeScale: 2000, feed: new Meitou.Simulation.Items.FeedSettings(),
                minPartition: 4);
    }

    static List<ulong> Parts(Meitou.Simulation.World w, params int[] checkpoints)
    {
        using var world = w;
        var hashes = new List<ulong>();
        int ran = 0;
        foreach (int target in checkpoints)
        {
            world.RunTicks(target - ran);
            ran = target;
            hashes.Add(world.StateHash());
        }
        return hashes;
    }

    [Fact]
    public void Scripted_scenarios_hash_as_pinned()
    {
        var failures = new List<string>();
        foreach (var (name, run) in Scenarios)
        {
            var got = run(4);
            output.WriteLine($"[\"{name}\"] = [{string.Join(", ", got.Select(h => $"0x{h:X16}UL"))}],");
            if (!Golden.TryGetValue(name, out var want)) failures.Add($"{name}: not pinned");
            else if (!want.SequenceEqual(got)) failures.Add($"{name}: hashes changed");
        }

        Assert.True(failures.Count == 0, string.Join("; ", failures));
    }

    [Theory, MemberData(nameof(ScenarioNames))]
    public void A_scenario_hashes_the_same_at_1_4_and_16_threads(string name)
    {
        var run = Scenarios.Single(s => s.Name == name).Run;
        var one = run(1);
        output.WriteLine($"[\"{name}\"] = [{string.Join(", ", one.Select(h => $"0x{h:X16}UL"))}],");

        Assert.Equal(one, run(4));
        Assert.Equal(one, run(16));
    }
}
