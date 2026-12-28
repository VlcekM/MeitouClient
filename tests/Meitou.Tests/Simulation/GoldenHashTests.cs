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
        ["fight"] = [0x2097B7DAC3C05CB6UL, 0x536CEDDD3A60D49BUL, 0x6E40F68488A866CDUL, 0x081884F1F87DEC83UL, 0x7191AB714733CAAFUL],
        ["duels"] = [0x969B6C511B4490BFUL, 0x88D5C46AB000EB5BUL, 0x1591B6C4E2C5E0F5UL, 0xBE8519B15F5389A1UL, 0xA31808361CE7D3B8UL,
            0x0A1BE655EEE08300UL],
        ["wander-parts"] = [0x4711335D73CB7425UL, 0xAC411489D87E312FUL, 0xB613D3D6F263BA8FUL, 0xE6BFC4C3CC7F7861UL],
        ["town-parts"] = [0x819388EB6633E752UL, 0xCC74B2D71CC4ED8DUL, 0x9C3426772A1D1D2EUL, 0xA321670E9A8D677CUL],
        ["first-aid"] = [0xFEFFCE5BC23C0D9EUL, 0xBB30B852BBC60D00UL, 0xAC004A519D6FC9A6UL, 0xB61A9D60298BCDBDUL, 0x7384D447E31DFD53UL,
                0x23291E6BFE93D1ADUL],
        ["aggro"] = [0x4BB35437E8550CB8UL, 0xA4B4795619117969UL, 0x99FD9D6D1A3FF8D6UL, 0x57D62F560889D0D2UL, 0x0086C1DCAFDED334UL],
        ["goal-fights"] = [0xF52CDA78AB17BAD3UL, 0x6B793AEEE888820BUL, 0xFEBA9C2DED048C0AUL, 0x2367D2B3AB2ADE77UL],
        ["ranged"] = [0x1D502E3FBD4CED75UL, 0xDCA2A008E0357E93UL, 0x516C8D0366A531CCUL, 0x26C81494E6A4606FUL, 0x3E9D494A516244DBUL],
        ["carry"] = [0x4A251B8601D7727AUL, 0x4D07AF6B5E79A77CUL, 0x9FE8550C71018692UL, 0x934FB56ED93B75C1UL,
                0x8ABA4235E051F888UL, 0x73A3C04AADCD67EBUL, 0xB47FA34D8E0532EFUL],
        ["crime"] = [0x070968703D8F8A28UL, 0xA1629EE1BEAD0AB8UL, 0x16C98E26DAF97BE7UL, 0x48EB3E38BCDF906DUL, 0x7C45FBE553CDC6BBUL,
            0x751980DEB0C14E84UL],
        ["build"] = [0x0BF1D83B68110C29UL, 0x7A9C9611B54FBDE2UL, 0xCBA8EF39414FF235UL, 0x330DD59228924D84UL, 0xD2CB404FF02C8697UL,
                0xEB287950FFDC6D0DUL, 0x6E003F2952F25B4CUL, 0xEFDE8BF1513B5122UL],
        ["dialogue"] = [0xF910880F379A9485UL, 0xB4DE3DCCB865A35DUL, 0xCA7E6758C4102BC0UL, 0x5BC3CD489B5A1CD4UL, 0xACD057D4F57953AFUL,
                0x60171D36E33C4A2FUL],
        ["ai"] = [0x8BFA59D61C75226FUL, 0x123F56F81752037EUL],
        ["arrest"] = [0x3C681266739C0777UL, 0xC97B384E7B75D5D0UL, 0x9341B12952926430UL, 0xF3FC9B5DD66D0E48UL, 0xC8827948ACBE9897UL],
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
