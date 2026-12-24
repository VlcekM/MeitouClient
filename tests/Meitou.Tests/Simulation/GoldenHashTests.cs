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
        ["player"] = [0xD89340838DBCDE6FUL, 0xAC4677EE8EF14DFFUL, 0x076A2C8614EC79DBUL, 0xE69DA9418675B74FUL, 0x999DF508DB6349AAUL,
                0xA18B675A318DDC16UL],
        ["roaming"] = [0x204EFB84D19D8887UL, 0x69C99236A90E3A18UL, 0xEC70A3278DEAC38AUL, 0x3DCF80A6C541A9F2UL, 0xF041C7CE4E7D4506UL,
                0x1574B73C82AC56B0UL],
        ["bodies"] = [0x9621C0A4ADE358C1UL, 0x8186709820FF2A8EUL, 0x227A50934F6BCAF7UL, 0x3246BDA781BA14CCUL,
                0x3FE583CE82853A99UL, 0x4180A1D7D6029DEEUL, 0xAB497316F2874882UL],
        ["fight"] = [0xD1980EB6454B9FF1UL, 0x942B65224D990E16UL, 0xCA80BB5AE67E0804UL, 0x8D3C08363235142AUL, 0x63E8884D9C4E4C8DUL],
        ["duels"] = [0x90F1F55245F0BCF1UL, 0xFD128C96691A75F1UL, 0x3B01EDB8E6DEF37FUL, 0xF05ADF86EE57F83DUL, 0x1559F930DDDF46CEUL,
                0x20C06CACC77B76A1UL],
        ["wander-parts"] = [0x4711335D73CB7425UL, 0xAC411489D87E312FUL, 0xB613D3D6F263BA8FUL, 0xE6BFC4C3CC7F7861UL],
        ["town-parts"] = [0x819388EB6633E752UL, 0x5C1C4ED0FE53473BUL, 0x0E9FC4CCB467C960UL, 0xF27EC4C3B2DE5309UL],
        ["first-aid"] = [0xFEFFCE5BC23C0D9EUL, 0xA67F7D91F839CF0FUL, 0xAFAA0A8E9E70C6A2UL, 0xF00D654D37891363UL, 0x23A5BCB7D028C4F4UL,
                0x6B2686152ED96CEBUL],
        ["aggro"] = [0xB94E86E5D6FE4E9AUL, 0x3A29329B8A352460UL, 0xA529375D6C187295UL, 0x3D36C718DDBB2CE1UL, 0xF00C6FE47185AD3CUL],
        ["goal-fights"] = [0x2F63A5C578110710UL, 0xE7A40AFEFA61E135UL, 0x0A7185A57F5E8D34UL, 0x2B3EEFE8D1DB1AB0UL],
        ["ranged"] = [0xA1D60B2CA020AD3AUL, 0x487C681E5B8471E6UL, 0x3AD8B795D516DAAFUL, 0xD239484F2683E2DCUL, 0x17189C9C06F4B2BAUL],
        ["carry"] = [0x4A251B8601D7727AUL, 0xB4D87E1ED7F7F2F2UL, 0x0B62E443C13B0872UL, 0xE42DB148D0943E2AUL,
                0xAAC61ADFB61BAEE2UL, 0x36418DC55CEB112AUL, 0xCB2FD563A2366579UL],
        ["crime"] = [0x070968703D8F8A28UL, 0xA1629EE1BEAD0AB8UL, 0xB9F2FE395C166AEDUL, 0x26D6E8E0A475322BUL, 0xCA964963AE143248UL,
                0xB3200404CADC7636UL],
        ["build"] = [0x0BF1D83B68110C29UL, 0x7A9C9611B54FBDE2UL, 0x8799576544B7E322UL, 0x2D1E1BA158D74D60UL, 0x2EE342AD7DA419D2UL,
                0x26421F5894C320BCUL, 0x089B72CBE5DD4446UL, 0xC18CBFF127746B06UL],
        ["dialogue"] = [0xF910880F379A9485UL, 0x30CA1EA163E6A207UL, 0x735E500FCED21F7EUL, 0x6B2A7E8E035D9395UL, 0x0C15EE760055C3FBUL,
                0xC5D1BDA13E8502C4UL],
        ["ai"] = [0x4E772B9E87D0664FUL, 0xCFCD7741677FC581UL],
        ["arrest"] = [0x3C681266739C0777UL, 0x2DA08E7E2231B540UL, 0x0D8E03ECD2FD39F1UL, 0xD5EF13315F1F2BD8UL,
                0xEDB19D3F2BAD1A5CUL],
        ["kidnap"] = [0x79246F376D36B744UL, 0xB772018422DB7A5BUL, 0xAD3FE969FBBC606EUL, 0xCD06ABD94FFA3B66UL, 0x0B1C34890ADD4EFCUL],
        ["production"] = [0xD1FD8F3B0C4BD6D7UL, 0xBB0D8758569BD456UL, 0x14692D63A6DE5AA2UL, 0x8FA4893D80934F76UL, 0xE2EFC8D76A47BAC1UL,
                0x4A8733943EE8DF6BUL],
        ["wild"] = [0xF0A400BF6D59A981UL, 0x6A0E29009E331A56UL, 0x94F112CCBFA565AEUL, 0x36189DFB3F24EA77UL],
        ["luckyren"] = [0xAC6CD6007D33692DUL],
        ["turret"] = [0x9FAAB6F4E9AB9D59UL, 0x1B17BFB0DC2EEA21UL, 0x7086E16549D41CF3UL, 0xDC4DAD6AEB3F45A3UL],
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
        ("turret", TurretTests.Hashes),
    ];

    /// <summary>
    /// A roaming town with bodies and feeding, cut into many partitions (the other worlds here are mostly one partition at the default size).
    /// </summary>
    static Meitou.Simulation.World TownParts(int threads)
    {
        var db = SyntheticTown.Database(roaming: true, anatomy: true, items: true);
        return SyntheticTown.World(21, threads, settings: new Meitou.Simulation.Population.PopulationSettings { RoamingShare = 0.7f }, db: db,
                bodies: true, bodyTimeScale: 2000, feed: new Meitou.Simulation.Items.FeedSettings(),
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
