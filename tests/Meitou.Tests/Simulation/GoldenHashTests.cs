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
        ["player"] = [0x2C38B530A5F46D9AUL, 0xF7B85E4774EE43C3UL, 0x9162B65C67D423A1UL, 0x41F8C17B673A08EBUL, 0x8DD66087B33E97C6UL,
                0xCB541BF6F931CA60UL],
        ["roaming"] = [0x45EA18A0AB04E876UL, 0x4CE51FA953C64942UL, 0x6605E7D39A338732UL, 0x56F078ECD611FCF6UL, 0x4D12A64F8448888DUL,
                0x1D563970C5D0BA13UL],
        ["bodies"] = [0x9106A209E28916F6UL, 0x9607D624AE22C5AAUL, 0xF074AAD0A6CA9E4CUL, 0xBBDA5D9771CC40ADUL,
                0xF308F9A590784A71UL, 0x53A148E49E220C46UL, 0x7B62880826FE4FC8UL],
        ["fight"] = [0x1155230CC6A553A8UL, 0xC564CC841198C3CDUL, 0xBCECC270C8A178FCUL, 0xA0719D6EDB5D9FF9UL, 0x8CB4F24309ECFEB3UL],
        ["duels"] = [0x833CF59690ADB280UL, 0x7C4C73E31A8EDA74UL, 0x71C16BE1A81DE96DUL, 0x30060C1BF712C34EUL, 0x283B146F0430C6CBUL,
            0xB3108186DE1B7889UL],
        ["wander-parts"] = [0x4711335D73CB7425UL, 0xAC411489D87E312FUL, 0xB613D3D6F263BA8FUL, 0xE6BFC4C3CC7F7861UL],
        ["town-parts"] = [0x8E9DC370AC695794UL, 0x4EBCFF874FDC843AUL, 0x79E7737C8B54DC39UL, 0x148F096E94704F41UL],
        ["first-aid"] = [0xFEFFCE5BC23C0D9EUL, 0xA67F7D91F839CF0FUL, 0xAFAA0A8E9E70C6A2UL, 0xF00D654D37891363UL, 0x604EC643844DE033UL,
                0xC1ADF0648801E72EUL],
        ["aggro"] = [0x4BB35437E8550CB8UL, 0x0B14C02B0752533EUL, 0xBBF8377DB2A5C62AUL, 0xB67F54654D0E3AE7UL, 0x01A769C6833E6A23UL],
        ["goal-fights"] = [0x5743CE09C70C527CUL, 0xE58D1F5D76F03DB4UL, 0xBDB097816D459FA7UL, 0x440012CC4F2D6AC8UL],
        ["ranged"] = [0x592C8E582A6CE6EBUL, 0x4DF89FD7D3C76CD8UL, 0x86F130D2D9B6E92BUL, 0x8832C88C235D0FF2UL, 0xD0520BF41C442F7AUL],
        ["carry"] = [0x4A251B8601D7727AUL, 0xB4D87E1ED7F7F2F2UL, 0x0B62E443C13B0872UL, 0xE42DB148D0943E2AUL,
                0xAAC61ADFB61BAEE2UL, 0x36418DC55CEB112AUL, 0xCB2FD563A2366579UL],
        ["crime"] = [0x070968703D8F8A28UL, 0xA1629EE1BEAD0AB8UL, 0x73A4224BAD7A5F11UL, 0xB8EA87F5228BCCEEUL, 0x653183999AD5D082UL,
            0x9FD3346B82088719UL],
        ["build"] = [0x0BF1D83B68110C29UL, 0x7A9C9611B54FBDE2UL, 0x8799576544B7E322UL, 0x2D1E1BA158D74D60UL, 0x2EE342AD7DA419D2UL,
                0x26421F5894C320BCUL, 0x089B72CBE5DD4446UL, 0xC18CBFF127746B06UL],
        ["dialogue"] = [0xF910880F379A9485UL, 0x30CA1EA163E6A207UL, 0x735E500FCED21F7EUL, 0x6B2A7E8E035D9395UL, 0x0C15EE760055C3FBUL,
                0xC5D1BDA13E8502C4UL],
        ["ai"] = [0x39BD3A5E831B8EE2UL, 0x76DC124CB552F95CUL],
        ["arrest"] = [0x3C681266739C0777UL, 0xBFEC329BB9C5323AUL, 0xEBCFA46D127C8981UL, 0xCFCDF844CA6D11ABUL, 0x7D436950798A5FCEUL],
        ["kidnap"] = [0x79246F376D36B744UL, 0xB772018422DB7A5BUL, 0xAD3FE969FBBC606EUL, 0xCD06ABD94FFA3B66UL, 0x0B1C34890ADD4EFCUL],
        ["production"] = [0xD1FD8F3B0C4BD6D7UL, 0xBB0D8758569BD456UL, 0x14692D63A6DE5AA2UL, 0x8FA4893D80934F76UL, 0xE2EFC8D76A47BAC1UL,
                0x4A8733943EE8DF6BUL],
        ["wild"] = [0x6B5141045F3BB374UL, 0xA54F6FBD585E1A09UL, 0xE2B131FE563E81DEUL, 0x3C3B819945CDF73CUL],
        ["luckyren"] = [0x7F4D13D8BF31DD2CUL],
        ["turret"] = [0x9FAAB6F4E9AB9D59UL, 0x754C77AA2AB99E3FUL, 0xACDA648C53532AB5UL, 0x7BD536637055380EUL],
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
