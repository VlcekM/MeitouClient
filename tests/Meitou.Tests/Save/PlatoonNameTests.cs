using System.Numerics;
using System.Reflection;
using Meitou.Data.Fcs;
using Meitou.Data.Save;
using Meitou.Simulation.Saving;

namespace Meitou.Tests.Save;

/// <summary>
/// The platoon names of a capture: <see cref="SaveBuilder.IsPlatoonNameTaken"/> (an index kept by <see cref="SaveBuilder.AddPlatoon"/> and
/// <see cref="SaveBuilder.RemovePlatoon"/>) must answer as a plain scan of the platoons does, case ignored, and <c>SaveCapture.FreshName</c> must
/// pick the names the scan-based version picked and count a faction's platoon counter on the same way.
/// </summary>
public class PlatoonNameTests
{
    #region Setup

    /// <summary>
    /// The faction name the tests' platoons are named after.
    /// </summary>
    const string Faction = "Nomads";

    /// <summary>
    /// <c>SaveCapture.FreshName</c>, private to the capture: the one place the names are chosen.
    /// </summary>
    delegate string FreshNameFunction(SaveBuilder builder, SaveFaction? faction, string factionName);

    /// <summary>
    /// The capture's name picker.
    /// </summary>
    static readonly FreshNameFunction FreshName = typeof(SaveCapture)
        .GetMethod("FreshName", BindingFlags.NonPublic | BindingFlags.Static, [typeof(SaveBuilder), typeof(SaveFaction), typeof(string)])!
        .CreateDelegate<FreshNameFunction>();

    /// <summary>
    /// Adds a platoon named <paramref name="name"/> through the builder.
    /// </summary>
    static SavePlatoon Add(SaveBuilder builder, string name) => builder.AddPlatoon(name, Faction, "1-t", "squad", Vector3.Zero);

    /// <summary>
    /// A faction state with the platoon counter <paramref name="counter"/>.
    /// </summary>
    static SaveFaction FactionAt(int counter) => new(new FcsRecord { Ints = { ["platoonIDs"] = counter } }, null);

    /// <summary>
    /// What <c>FreshName</c> was before the index: every candidate is tested against a scan of all the platoons of the save, case ignored.
    /// </summary>
    static string ReferenceFreshName(SaveGame game, SaveFaction? faction, string factionName)
    {
        int n = faction?.PlatoonCounter ?? 0;
        while (game.Platoons.Any(p => string.Equals(p.Name, $"{factionName}_{n}", StringComparison.OrdinalIgnoreCase))) n++;

        if (faction is not null) faction.PlatoonCounter = n + 1;
        return $"{factionName}_{n}";
    }

    #endregion

    #region IsPlatoonNameTaken

    /// <summary>
    /// After platoons are added and removed through the builder, the index answers as a scan does for names present, absent, removed, prefixes and
    /// near misses, whether it was made before the changes or after.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_index_agrees_with_a_scan_after_adds_and_removals(bool askBeforeChanging)
    {
        var builder = new SaveBuilder();
        var platoons = new List<SavePlatoon> { Add(builder, "Nomads_0"), Add(builder, "Nomads_1"), Add(builder, "Other_0") };
        if (askBeforeChanging) builder.IsPlatoonNameTaken("Nomads_0");

        platoons.Add(Add(builder, "Nomads_2"));
        builder.RemovePlatoon(platoons[1]);
        platoons.Add(Add(builder, "Nomads_1"));
        builder.RemovePlatoon(platoons[0]);
        platoons.Add(Add(builder, "Nomads_10"));

        AssertAgrees(builder);
    }

    /// <summary>
    /// Two platoons of one name: removing one leaves the name taken, removing both frees it. Catches an index that holds a name once.
    /// </summary>
    [Fact]
    public void A_name_two_platoons_carry_stays_taken_until_both_are_removed()
    {
        var builder = new SaveBuilder();
        var first = Add(builder, "Nomads_0");
        var second = Add(builder, "Nomads_0");
        Assert.True(builder.IsPlatoonNameTaken("Nomads_0"));

        builder.RemovePlatoon(first);
        Assert.True(builder.IsPlatoonNameTaken("Nomads_0"));

        builder.RemovePlatoon(second);
        Assert.False(builder.IsPlatoonNameTaken("Nomads_0"));
        AssertAgrees(builder);
    }

    /// <summary>
    /// A platoon changed in the save without the builder (the list's length changes) is noticed, as the index is made again.
    /// </summary>
    [Fact]
    public void A_platoon_added_or_removed_outside_the_builder_is_noticed()
    {
        var builder = new SaveBuilder();
        var kept = Add(builder, "Nomads_0");
        var dropped = Add(builder, "Nomads_1");
        builder.IsPlatoonNameTaken("Nomads_0");

        builder.Game.Platoons.Remove(dropped);
        Assert.False(builder.IsPlatoonNameTaken("Nomads_1"));

        builder.Game.Platoons.Add(dropped);
        builder.Game.Platoons.Add(kept);
        Assert.True(builder.IsPlatoonNameTaken("Nomads_1"));
        AssertAgrees(builder);
    }

    /// <summary>
    /// Removing a platoon the save does not hold leaves the index alone.
    /// </summary>
    [Fact]
    public void Removing_a_platoon_that_is_not_in_the_save_changes_nothing()
    {
        var builder = new SaveBuilder();
        Add(builder, "Nomads_0");
        var stranger = new SavePlatoon(new FcsRecord { Name = "Nomads_0", StringId = "Nomads_0" }, null);
        builder.IsPlatoonNameTaken("Nomads_0");

        builder.RemovePlatoon(stranger);

        Assert.True(builder.IsPlatoonNameTaken("Nomads_0"));
        AssertAgrees(builder);
    }

    /// <summary>
    /// Fails unless the builder answers, for each name of a probe set, as a scan of its save's platoons does with case ignored.
    /// </summary>
    static void AssertAgrees(SaveBuilder builder)
    {
        string[] probes = ["Nomads_0", "Nomads_1", "Nomads_2", "Nomads_10", "Nomads_3", "Other_0", "Other_1", "nomads_0", "Nomads_", "Nomads_00", ""];
        foreach (string name in probes)
        {
            bool taken = builder.Game.Platoons.Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            Assert.Equal(taken, builder.IsPlatoonNameTaken(name));
        }
    }

    #endregion

    #region FreshName

    /// <summary>
    /// A faction with no platoons gets <c>name_counter</c> and its counter moves one on; one without a state gets <c>name_0</c>.
    /// </summary>
    [Fact]
    public void A_free_name_is_taken_at_the_counter()
    {
        var builder = new SaveBuilder();
        var faction = FactionAt(4);

        Assert.Equal("Nomads_4", FreshName(builder, faction, Faction));
        Assert.Equal(5, faction.PlatoonCounter);
        Assert.Equal("Nomads_0", FreshName(builder, null, Faction));
    }

    /// <summary>
    /// A counter behind the platoons the save holds counts past every taken name (collisions with gaps, duplicates and the name's look-alikes), and
    /// the counter ends one past the name chosen.
    /// </summary>
    [Fact]
    public void A_counter_behind_the_platoons_skips_the_taken_names()
    {
        var builder = new SaveBuilder();
        foreach (string name in new[] { "Nomads_0", "Nomads_1", "Nomads_1", "Nomads_3", "Nomads_2x", "Nomads_02", "Raiders_2", "Nomads2" })
            Add(builder, name);
        var faction = FactionAt(0);

        string first = FreshName(builder, faction, Faction);
        Add(builder, first);
        string second = FreshName(builder, faction, Faction);

        Assert.Equal(("Nomads_2", "Nomads_4"), (first, second));
        Assert.Equal(5, faction.PlatoonCounter);
    }

    /// <summary>
    /// A name a platoon has in other letter case is taken (#3872): clans <c>Sand</c> and <c>sand</c> would otherwise both get <c>Sand_0.platoon</c>,
    /// one file on Windows and macOS.
    /// </summary>
    [Fact]
    public void A_name_taken_in_other_letter_case_is_skipped()
    {
        var builder = new SaveBuilder();
        Add(builder, "Sand_0");

        Assert.Equal("sand_1", FreshName(builder, FactionAt(0), "sand"));
        Assert.Equal("SAND_1", FreshName(builder, null, "SAND"));
    }

    /// <summary>
    /// A platoon removed through the builder frees its name for the next pick.
    /// </summary>
    [Fact]
    public void A_removed_platoons_name_is_free_again()
    {
        var builder = new SaveBuilder();
        Add(builder, "Nomads_0");
        var gone = Add(builder, "Nomads_1");
        FreshName(builder, FactionAt(0), Faction);
        builder.RemovePlatoon(gone);

        Assert.Equal("Nomads_1", FreshName(builder, FactionAt(0), Faction));
    }

    /// <summary>
    /// A run of picks interleaved with adds, removals and platoons added to the save without the builder gives the names, and leaves the counters,
    /// the scan-based version did. Every pick is made by both versions from the same counter.
    /// </summary>
    [Fact]
    public void A_run_of_picks_gives_the_names_the_scan_gave()
    {
        var builder = new SaveBuilder();
        var existing = new List<SavePlatoon>();
        foreach (string name in new[] { "Nomads_0", "Nomads_1", "Nomads_5", "Nomads_6", "Nomads_8" }) existing.Add(Add(builder, name));
        var fast = FactionAt(1);
        var slow = FactionAt(1);

        for (int step = 0; step < 40; step++)
        {
            string expected = ReferenceFreshName(builder.Game, slow, Faction);
            Assert.Equal(expected, FreshName(builder, fast, Faction));
            Assert.Equal(slow.PlatoonCounter, fast.PlatoonCounter);

            existing.Add(Add(builder, expected));
            AlterSave(builder, existing, step);
        }
    }

    /// <summary>
    /// Changes the save between picks: every third step removes a platoon through the builder, every fifth puts an early name back, every seventh
    /// drops the newest platoon from the save's list directly.
    /// </summary>
    static void AlterSave(SaveBuilder builder, List<SavePlatoon> existing, int step)
    {
        if (step % 3 == 2) builder.RemovePlatoon(existing[step / 3]);
        if (step % 5 == 4) existing.Add(Add(builder, "Nomads_" + (step % 4)));
        if (step % 7 == 6) builder.Game.Platoons.Remove(existing[^1]);
    }

    #endregion
}
