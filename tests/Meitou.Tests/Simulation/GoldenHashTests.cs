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
        ["player"] = [0x4CC6812036DD523AUL, 0x318789FEE8BF2CEEUL, 0x388A9E2160F94711UL, 0xF65E4C06AD67C198UL, 0xAE7A48A1E0C5D092UL,
                0x17616D564B18B6B8UL],
        ["roaming"] = [0xCAE9B257C8AC04ADUL, 0xE6D9108073F58A2BUL, 0xBE7ED0EA08EFD829UL, 0x451891D9A382A998UL, 0x5749F5AEE55492E7UL,
                0xEB0984AFEB6813DCUL],
        ["bodies"] = [0x9621C0A4ADE358C1UL, 0x6D3C78641F23981FUL, 0x9127587F64ED745EUL, 0x823C3B422360B319UL,
                0x2115FE56D9991CC6UL, 0x79D138A6B488FEF2UL, 0x362CAA1883AD6F88UL],
        ["fight"] = [0x1155230CC6A553A8UL, 0x253D77B073F9D66AUL, 0xD31E69989F7D28D2UL, 0x28CF48F3A3101D42UL, 0x0DA683CFF808FBE3UL],
        ["duels"] = [0x833CF59690ADB280UL, 0x21260D16838A3D8EUL, 0x06E58518EE277308UL, 0x9F7CE56276E675D8UL, 0x5B214C23191B6887UL,
            0xD709DED657AE2319UL],
        ["wander-parts"] = [0x4711335D73CB7425UL, 0xAC411489D87E312FUL, 0xB613D3D6F263BA8FUL, 0xE6BFC4C3CC7F7861UL],
        ["town-parts"] = [0x819388EB6633E752UL, 0xCC74B2D71CC4ED8DUL, 0x9C3426772A1D1D2EUL, 0xA321670E9A8D677CUL],
        ["first-aid"] = [0xFEFFCE5BC23C0D9EUL, 0xBB30B852BBC60D00UL, 0xAC004A519D6FC9A6UL, 0xB61A9D60298BCDBDUL, 0x7384D447E31DFD53UL,
                0x23291E6BFE93D1ADUL],
        ["aggro"] = [0x4BB35437E8550CB8UL, 0x0B14C02B0752533EUL, 0x4504FFD97B2256A4UL, 0x26686BD85181C1DBUL, 0x9A5EFB6E8E9739A1UL],
        ["goal-fights"] = [0x263A8C34ADB22619UL, 0x52948B347E125DE4UL, 0xF0C2CF0BFCDBCA97UL, 0x98A01EC3193C3362UL],
        ["ranged"] = [0xF4E1093670565322UL, 0x8705C3E233312042UL, 0x0F376DAF60693286UL, 0x928150BF94CEDDCDUL, 0xB3FC944A94729E2FUL],
        ["carry"] = [0x4A251B8601D7727AUL, 0x4D07AF6B5E79A77CUL, 0x9FE8550C71018692UL, 0x934FB56ED93B75C1UL,
                0x8ABA4235E051F888UL, 0x73A3C04AADCD67EBUL, 0xB47FA34D8E0532EFUL],
        ["crime"] = [0x070968703D8F8A28UL, 0xA1629EE1BEAD0AB8UL, 0x73A4224BAD7A5F11UL, 0x10341B44F6CE6DD1UL, 0x4F2244AF96224872UL,
            0x05DE7EEE371A62F4UL],
        ["build"] = [0x0BF1D83B68110C29UL, 0x7A9C9611B54FBDE2UL, 0xCBA8EF39414FF235UL, 0x330DD59228924D84UL, 0xD2CB404FF02C8697UL,
                0xEB287950FFDC6D0DUL, 0x6E003F2952F25B4CUL, 0xEFDE8BF1513B5122UL],
        ["dialogue"] = [0xF910880F379A9485UL, 0xB4DE3DCCB865A35DUL, 0xCA7E6758C4102BC0UL, 0x5BC3CD489B5A1CD4UL, 0xACD057D4F57953AFUL,
                0x60171D36E33C4A2FUL],
        ["ai"] = [0x8BFA59D61C75226FUL, 0x123F56F81752037EUL],
        ["arrest"] = [0x3C681266739C0777UL, 0x8D62EA24A0ED6D76UL, 0xC50F56D273CBCB86UL, 0x64E82E28105D394BUL, 0x755E331DB1F2430FUL],
        ["kidnap"] = [0x79246F376D36B744UL, 0x4C67010529D8D995UL, 0x4564C148EDA0DA6DUL, 0xEBA9070CEF565573UL, 0x3B4043F9402ACE19UL],
        ["production"] = [0xD1FD8F3B0C4BD6D7UL, 0xBB0D8758569BD456UL, 0x14692D63A6DE5AA2UL, 0x8FA4893D80934F76UL, 0x7179C6A69D3C615FUL,
                0x402765E53FE7138CUL],
        ["wild"] = [0xD00661ABDEC16BD3UL, 0xCE2CC508008E7ABBUL, 0xBD0E0E4F5096BAC2UL, 0xF8EAF22F0EA16BB2UL],
        ["luckyren"] = [0x58EBD44915FA9641UL],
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
