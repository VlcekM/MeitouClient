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
        ["wander"] = [0x6AD6961C00FE8A1AUL, 0xC2340E8F70A18BFEUL, 0x289B7669A3D154C9UL, 0x1537C653489DD087UL, 0xDC4DEADFE4F4F75BUL,
                0x3EC13465127FB82AUL],
        ["player"] = [0xA00EB3136EEF0C30UL, 0xE101DCCBD2BDE6E3UL, 0x9649F6F586013E68UL, 0xC110B55BD04BC56DUL, 0x0434BB4509C7514EUL,
                0x81CB56579D24CE52UL],
        ["roaming"] = [0xBE006392205D15A7UL, 0x61244A90A2BB8986UL, 0x90EC1401362E1A67UL, 0x426A931A7E033EAFUL, 0xCFC3FFE443E45B86UL,
                0xD760759B2EE0BA7EUL],
        ["bodies"] = [0x484AEA867DB5F323UL, 0x50685EE8928B3835UL, 0xDC20E941DAB7029BUL, 0x19BA88C8758C9E03UL, 0x211D4B7395692874UL,
                0xB7CED5B51E8E533AUL, 0x8433585CAA263712UL],
        ["fight"] = [0x781B4979FCF561C6UL, 0xE116E4C6BD49B7EAUL, 0x617BE63F12C72F0EUL, 0x523A45EE0BE3F0EFUL, 0xBFC79DB4C7E67A77UL],
        ["duels"] = [0x24C90E8A8C0F5977UL, 0x29D3404ABCA353BBUL, 0x942125CC896006DEUL, 0xDDABE40000B6080AUL, 0x8475C99B8F078442UL,
                0xC867FADD1FD9FBA4UL],
        ["wander-parts"] = [0x207C09DDD8D8C79DUL, 0x8D6469D95162CA89UL, 0xA3E81B54AD69C987UL, 0xB68C351BE6B4CBE1UL],
        ["town-parts"] = [0xC8B31EFDCBB8BD69UL, 0xC67EFC27524C90F6UL, 0x944581B4C795BBDEUL, 0xF3337E5EA8047016UL],
        ["first-aid"] = [0xD7B3BEED483A520CUL, 0x8CDE36A4A85CAFC1UL, 0x7558D57013F8BEEFUL, 0x83DEEF7F0BFD1855UL, 0x9A930138E1D05052UL,
                0xE81F1E06678259FFUL],
        ["aggro"] = [0x5537D718DEFA7391UL, 0xCDE3BD748926D22AUL, 0xF06817AE86C7E038UL, 0x9C8FAD72F0567E06UL, 0xFB6EF23A49AF6C57UL],
        ["goal-fights"] = [0x56C1635D09495ED3UL, 0x21375D3805B10DE3UL, 0xA2E260B960A7FBBDUL, 0xDD4DEF21621B6DD5UL],
        ["ranged"] = [0x15213C7B8471D8EFUL, 0xBBD1D5A50A611C69UL, 0xA4AD07F57D4709F3UL, 0x7427D758BD03ACDBUL, 0xB2442BDDD7C51708UL],
        ["carry"] = [0xCC521F17E90CA339UL, 0x87244168094E75F7UL, 0xCAF97013CDD78E0DUL, 0x3089CB088C879D28UL, 0x02F54740E8E94E15UL,
                0x43E4B1323964454AUL, 0x68774CBFCB3407DCUL],
        ["crime"] = [0x3A87E886EA8FD2F4UL, 0x39C88748052F6EBDUL, 0xFC7C886E4E146CE1UL, 0x71725AB3F794420BUL, 0x5E72D1D6A96E7995UL,
                0xEE7C2D04AF989400UL],
        ["build"] = [0x0BF1D83B68110C29UL, 0x7A9C9611B54FBDE2UL, 0x8799576544B7E322UL, 0x3977BF117F598AB6UL, 0x081C4574B55194F9UL,
                0x293820EC4CB2972BUL, 0x3A232AA7BC48ED37UL, 0xCBD1387E9726A015UL],
        ["dialogue"] = [0x3490F7D063916E12UL, 0xA250EC938DC3C6D5UL, 0x7CC026619FF75E28UL, 0x0B137C5FB9CEBB18UL, 0x8A23932A21BF1EE2UL,
                0xF404582071D07672UL],
        ["ai"] = [0x23AA197A96567380UL, 0x32B40F59375A17D9UL],
        ["arrest"] = [0x12D9758289442879UL, 0x9DB6DC2FEFA311D9UL, 0x8FE87B262901B705UL, 0x3B0ADBEB4827FA3FUL, 0xC8B3C873C6B371F2UL],
        ["kidnap"] = [0x54F274A4B581F635UL, 0x264C993A797915C5UL, 0x88AA0FBF54EF7EB7UL, 0xBCAAD6159E8C2DC0UL, 0xA2A9C98A344ABFC5UL],
        ["production"] = [0xF46D7DE37FEF7B21UL, 0x80C58E38D58BFDE8UL, 0xE5F9765265F8B205UL, 0x03EA1FA7E86D9C97UL, 0xC065F1F4954FB8B8UL,
                0x5E72B550F7B8D2BAUL],
        ["wild"] = [0x4ABF1FFA0657AAB8UL, 0xB8F9B5328680A45AUL, 0x4AE83ADD9C7248D9UL, 0x52A344DE033963B5UL],
        ["luckyren"] = [0x262751CC33877C3BUL],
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
        // The pins were made on Linux with glibc 2.41 or newer, as tests.yml runs them; the wandering scenarios use MathF.Sin/Cos/Atan2, which come
        // from the platform's C library and can differ in the last bit elsewhere (an older glibc's atan2f, Windows, macOS).
        Assert.SkipWhen(!OperatingSystem.IsLinux(), "hashes are pinned on Linux");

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
