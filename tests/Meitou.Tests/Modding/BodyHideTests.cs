using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Game.Rendering.Characters;
using Meitou.Simulation;
using Meitou.Simulation.Replication;

namespace Meitou.Tests.Modding;

/// <summary>
/// Hidden body regions (docs/characters.md "Hidden body regions", docs/modding.md "Hidden body regions"): the names a worn item's <c>hide body</c>
/// takes, the regions a look hides from its worn items and the code mods' look extras, the code mods' live layers, and what reaches a replica.
/// </summary>
[Collection(ModLooksRegistryCollection.Name)]
public sealed class BodyHideTests
{
    #region Names

    /// <summary>
    /// A list takes commas or semicolons, any case and spacing; groups are the regions they name; a name that is no region is reported and hides
    /// nothing.
    /// </summary>
    [Fact]
    public void NamesParseWithGroupsAndReportUnknownOnes()
    {
        var regions = BodyRegionNames.Parse(" Chest  Back; left ARM,hands , wings", out var unknown);

        Assert.Equal(BodyRegions.ChestBack | BodyRegions.LeftArm | BodyRegions.Hands, regions);
        Assert.Equal(["wings"], unknown);
        Assert.Equal(BodyRegions.None, BodyRegionNames.Parse(null, out var none));
        Assert.Null(none);
        Assert.Equal(BodyRegions.All, BodyRegionNames.Parse("all", out _));
    }

    /// <summary>
    /// The groups are made of the regions their names say, and every region is in exactly one of front, back or the limbs, head, neck and pelvis.
    /// </summary>
    [Fact]
    public void GroupsCoverTheirRegions()
    {
        Assert.Equal(BodyRegions.LeftUpperArm | BodyRegions.LeftForearm | BodyRegions.LeftHand, BodyRegions.LeftArm);
        Assert.Equal(BodyRegions.LeftArm | BodyRegions.RightArm, BodyRegions.Arms);
        Assert.Equal(BodyRegions.LeftFoot | BodyRegions.RightFoot, BodyRegions.Feet);
        Assert.Equal(BodyRegions.ChestFront | BodyRegions.ChestBack | BodyRegions.BellyFront | BodyRegions.LowerBack, BodyRegions.Trunk);
        Assert.Equal(BodyRegions.ChestFront | BodyRegions.BellyFront, BodyRegions.Front);
        Assert.Equal(BodyRegions.ChestBack | BodyRegions.LowerBack, BodyRegions.Back);

        var rest = BodyRegions.Arms | BodyRegions.Legs | BodyRegions.Head | BodyRegions.Neck | BodyRegions.Pelvis;
        Assert.Equal(BodyRegions.All, BodyRegions.Front | BodyRegions.Back | rest);
        Assert.Equal(BodyRegions.None, BodyRegions.Front & BodyRegions.Back);
        Assert.Equal(BodyRegions.None, (BodyRegions.Front | BodyRegions.Back) & rest);
        foreach (var region in Enum.GetValues<BodyRegion>()) Assert.Equal((BodyRegions)(1u << (int)region), BodyRegionNames.Parse(BodyRegionNames.Of(region), out _));
    }

    #endregion

    #region Looks

    /// <summary>
    /// The worn items' <c>hide body</c> lists add up, <c>hide hands</c> is both hands, and an unknown name is a note.
    /// </summary>
    [Fact]
    public void WornItemsHideTheirRegionsTogether()
    {
        var db = Database(
            Armour("10-helm", "Closed helm", slot: 3, hideBody: "head"),
            Armour("11-plate", "Open-back plate", slot: 5, hideBody: "chest back, lower back, wings"),
            Armour("12-gloves", "Gauntlets", slot: 6, hands: true));
        var look = CharacterAppearance.Build(db, "", "TestRace", new CharacterOptions { Equip = ["Closed helm", "Open-back plate", "Gauntlets"] });

        Assert.Equal(BodyRegions.Head | BodyRegions.Back | BodyRegions.Hands, look.HiddenRegions);
        Assert.True(look.HidesHead);
        Assert.Contains(look.Notes, n => n.Contains("'wings'", StringComparison.Ordinal));
    }

    /// <summary>
    /// A look without <c>hide body</c> hides no region.
    /// </summary>
    [Fact]
    public void PlainLookHidesNoRegion()
    {
        var db = Database(Armour("10-shirt", "Shirt", slot: 5));
        var look = CharacterAppearance.Build(db, "", "TestRace", new CharacterOptions { Equip = ["Shirt"] });

        Assert.Equal(BodyRegions.None, look.HiddenRegions);
        Assert.False(look.HidesHead);
    }

    /// <summary>
    /// The code mods' look extras are handed the worn items and their hidden regions add up in registration order; a source that throws adds
    /// nothing, is logged, and leaves the others'.
    /// </summary>
    [Fact]
    public void LookExtrasHiddenRegionsAddUpAcrossMods()
    {
        var race = GameRecord.Synthetic("1-body-hide-race", FcsRecordType.Race, "Test race");
        var boots = GameRecord.Synthetic("2-boots", FcsRecordType.Armour, "Boots");
        try
        {
            ModLooks.AddExtras("mod-a", ctx => ctx.Race.StringId == race.StringId && ctx.Worn.Contains(boots)
                ? new LookExtras { HiddenRegions = BodyRegions.Feet }
                : null);
            ModLooks.AddExtras("mod-bad", ctx => ctx.Race.StringId == race.StringId ? throw new InvalidOperationException("broken") : null);
            ModLooks.AddExtras("mod-b", ctx => ctx.Race.StringId == race.StringId
                ? new LookExtras { HiddenRegions = BodyRegions.LeftArm }
                : null);

            var context = new LookExtrasContext(new FcsRecord(), race, false, null) { Worn = [boots] };
            var error = Console.Error;
            using var log = new StringWriter();
            Console.SetError(log);
            MergedLookExtras? merged;
            try
            {
                merged = ModLooks.Merged(context);
            }
            finally
            {
                Console.SetError(error);
            }

            Assert.Equal(BodyRegions.Feet | BodyRegions.LeftArm, merged!.HiddenRegions);
            Assert.Contains("mod-bad", log.ToString(), StringComparison.Ordinal);
            Assert.Equal(BodyRegions.LeftArm, ModLooks.Merged(context with { Worn = [] })!.HiddenRegions);
        }
        finally
        {
            ModLooks.Clear();
        }
    }

    #endregion

    #region Live layers

    /// <summary>
    /// Each mod's layer is its own and the drawn mask is every layer's together; clearing one keeps the other's; a layer not taken sets nothing.
    /// A change never rebuilds the look.
    /// </summary>
    [Fact]
    public void LiveLayersAddUpAndLeaveTheLook()
    {
        var look = new CharacterAppearance { Race = GameRecord.Synthetic("1-test", FcsRecordType.Race, "Test race") };
        var cold = new CharacterCold { Appearance = look };
        var prosthetic = Layer("prosthetic");
        var costume = Layer("costume");

        Assert.Equal(BodyRegions.None, cold.DrawnHiddenRegions());
        prosthetic.Set(cold, BodyRegions.LeftArm);
        costume.Set(cold, BodyRegions.Back | BodyRegions.LeftHand);
        Assert.Equal(BodyRegions.LeftArm | BodyRegions.Back, cold.DrawnHiddenRegions());
        Assert.Equal(BodyRegions.LeftArm, prosthetic.Of(cold));
        Assert.Same(look, cold.DrawnAppearance());

        prosthetic.Clear(cold);
        Assert.Equal(BodyRegions.Back | BodyRegions.LeftHand, cold.DrawnHiddenRegions());
        costume.Set(cold, BodyRegions.None);
        Assert.Equal(BodyRegions.None, cold.DrawnHiddenRegions());

        var untaken = new ModBodyHide("untaken");
        untaken.Set(cold, BodyRegions.Head);
        Assert.Equal(BodyRegions.None, untaken.Of(cold));
        Assert.Equal(BodyRegions.None, cold.DrawnHiddenRegions());
    }

    /// <summary>
    /// A layer's show beats a worn item's region and another layer's hide, in either load order; shows from several layers add up; clearing the
    /// showing layer brings the hides back.
    /// </summary>
    [Fact]
    public void ShowBeatsEveryHide()
    {
        var db = Database(Armour("10-helm", "Closed helm", slot: 3, hideBody: "head, neck"), Armour("11-gloves", "Gauntlets", slot: 6, hands: true));
        var look = CharacterAppearance.Build(db, "", "TestRace", new CharacterOptions { Equip = ["Closed helm", "Gauntlets"] });
        var cold = new CharacterCold { Appearance = look };
        var visor = Layer("show-visor");
        var costume = Layer("show-costume");
        var sleeves = Layer("show-sleeves");

        costume.Set(cold, BodyRegions.Arms);
        visor.Show(cold, BodyRegions.Head);
        sleeves.Show(cold, BodyRegions.LeftForearm | BodyRegions.LeftHand);
        visor.Set(cold, BodyRegions.Feet);

        Assert.Equal(BodyRegions.Head | BodyRegions.LeftForearm | BodyRegions.LeftHand, cold.DrawnShownRegions());
        Assert.Equal(BodyRegions.Head, visor.ShownOf(cold));
        Assert.Equal(BodyRegions.Neck | BodyRegions.RightHand, Drawn(look, cold) & (BodyRegions.Head | BodyRegions.Neck | BodyRegions.Hands));
        Assert.Equal(BodyRegions.LeftUpperArm, Drawn(look, cold) & BodyRegions.LeftArm);
        Assert.True((Drawn(look, cold) & BodyRegions.Feet) == BodyRegions.Feet);
        Assert.Same(look, cold.DrawnAppearance());

        visor.Clear(cold);
        sleeves.Show(cold, BodyRegions.None);
        Assert.Equal(BodyRegions.None, cold.DrawnShownRegions());
        Assert.Equal(BodyRegions.Head | BodyRegions.Neck | BodyRegions.Arms, Drawn(look, cold));
    }

    /// <summary>
    /// A faulted mod's show is dropped as its hide is: what it showed is hidden again.
    /// </summary>
    [Fact]
    public void FaultedModsShowIsLeftOut()
    {
        var cold = new CharacterCold();
        Layer("show-faulty").Show(cold, BodyRegions.Head);
        Layer("show-fine").Show(cold, BodyRegions.Feet);

        var system = new IdleSystem();
        SimulationExtensions.Made(system, new SystemFactory("show-faulty", "idle", default, _ => null));
        var faults = new ModSystemFaults();
        faults.Add(system);
        faults.Fault(0, "test", new InvalidOperationException("test"));

        Assert.Equal(BodyRegions.Feet, cold.DrawnShownRegions(faults));
        Assert.Equal(BodyRegions.Feet | BodyRegions.Head, cold.DrawnShownRegions());
    }

    /// <summary>
    /// A faulted mod's layer is not drawn; the others' are.
    /// </summary>
    [Fact]
    public void FaultedModsLayerIsLeftOut()
    {
        var cold = new CharacterCold();
        Layer("hide-faulty").Set(cold, BodyRegions.Head);
        Layer("hide-fine").Set(cold, BodyRegions.Feet);

        var system = new IdleSystem();
        SimulationExtensions.Made(system, new SystemFactory("hide-faulty", "idle", default, _ => null));
        var faults = new ModSystemFaults();
        faults.Add(system);
        faults.Fault(0, "test", new InvalidOperationException("test"));

        Assert.Equal(BodyRegions.Feet, cold.DrawnHiddenRegions(faults));
        Assert.Equal(BodyRegions.Feet | BodyRegions.Head, cold.DrawnHiddenRegions());
    }

    /// <summary>
    /// The live mask and the look's regions reach a replica: the snapshot's member through the public units, the look's through its codec; an
    /// unused mask costs nothing in a delta.
    /// </summary>
    [Fact]
    public void HiddenRegionsReachReplicas()
    {
        var look = new CharacterAppearance { Race = GameRecord.Synthetic("1-test", FcsRecordType.Race, "Test race") };
        var db = Database(Armour("10-helm", "Helm", 3, "head"));
        using var writer = new WireWriter(1024);
        WireCodecs.For<CharacterAppearance>().Write(writer, CharacterAppearance.Build(db, "", "TestRace", new CharacterOptions { Equip = ["Helm"] }));
        var reader = new WireReader { Records = new DatabaseRecords(db) };
        reader.Reset(writer.Written.ToArray());
        Assert.Equal(BodyRegions.Head, WireCodecs.For<CharacterAppearance>().Read(reader).HiddenRegions);

        var tables = new WireTables();
        var plain = new CharacterSnapshot { Id = new CharacterId(1, 1), Appearance = look };
        var hidden = plain.Copy();
        hidden.HiddenRegions = BodyRegions.LeftArm;
        var before = CharSetEncoder.Encode(PublicUnits.Table, tables, [plain]);
        var after = CharSetEncoder.Encode(PublicUnits.Table, tables, [hidden]);
        Assert.Empty(CharSetCodec.WriteDelta(before, CharSetEncoder.Encode(PublicUnits.Table, tables, [plain.Copy()])).ToArray());

        var held = new Dictionary<CharacterId, CharacterSnapshot>();
        reader.Reset(CharSetCodec.WriteKeyframe(before));
        CharSetCodec.Apply(reader, PublicUnits.Table, tables, held);
        reader.Reset(CharSetCodec.WriteDelta(before, after));
        CharSetCodec.Apply(reader, PublicUnits.Table, tables, held);
        Assert.Equal(BodyRegions.LeftArm, held[plain.Id].HiddenRegions);

        var shown = hidden.Copy();
        shown.ShownRegions = BodyRegions.Head;
        reader.Reset(CharSetCodec.WriteDelta(after, CharSetEncoder.Encode(PublicUnits.Table, tables, [shown])));
        CharSetCodec.Apply(reader, PublicUnits.Table, tables, held);
        Assert.Equal(BodyRegions.Head, held[plain.Id].ShownRegions);
        Assert.Equal(BodyRegions.LeftArm, held[plain.Id].HiddenRegions);
    }

    #endregion

    #region Marks

    /// <summary>
    /// A body vertex's part index and region index sit apart from its limb bits, head bit, blood part and body mark, and a region's index + 1 fits
    /// its field; the part index is the part-map bit's.
    /// </summary>
    [Fact]
    public void VertexMarkFieldsDoNotOverlap()
    {
        int limbs = 15, part = 15 << CharacterContent.PartShift, region = 31 << CharacterContent.RegionShift, blood = 15 << 16;
        int[] fields = [limbs, part, region, CharacterContent.HeadBit, blood, CharacterContent.BodyMark];
        for (int i = 0; i < fields.Length; i++)
            for (int j = i + 1; j < fields.Length; j++) Assert.Equal(0, fields[i] & fields[j]);

        Assert.True(Enum.GetValues<BodyRegion>().Length < 31);
        Assert.Equal(0, CharacterContent.PartIndex(0));
        Assert.Equal(1, CharacterContent.PartIndex(1));
        Assert.Equal(10, CharacterContent.PartIndex(1 << 9));
    }

    #endregion

    #region Helpers

    /// <summary>
    /// The regions drawn hidden on <paramref name="cold"/> wearing <paramref name="look"/>: the look's and the layers' hides, less the layers' shows.
    /// </summary>
    static BodyRegions Drawn(CharacterAppearance look, CharacterCold cold) =>
        (look.HiddenRegions | cold.DrawnHiddenRegions()) & ~cold.DrawnShownRegions();

    /// <summary>
    /// A database of a race "TestRace" and <paramref name="records"/>.
    /// </summary>
    static GameDatabase Database(params FcsRecord[] records)
    {
        var file = new FcsFile();
        file.Records.Add(new FcsRecord { StringId = "1-race", Flags = New, Name = "TestRace", RecordType = FcsRecordType.Race });
        file.Records.AddRange(records);
        var db = new GameDatabase();
        db.Apply(file, "test.mod");
        return db;
    }

    /// <summary>
    /// An ARMOUR in <paramref name="slot"/> with a <c>hide body</c> list and <c>hide hands</c>.
    /// </summary>
    static FcsRecord Armour(string id, string name, int slot, string? hideBody = null, bool hands = false)
    {
        var record = new FcsRecord { StringId = id, Flags = New, Name = name, RecordType = FcsRecordType.Armour };
        record.Ints["slot"] = slot;
        if (hideBody is not null) record.Strings["hide body"] = hideBody;
        if (hands) record.Bools["hide hands"] = true;
        return record;
    }

    /// <summary>
    /// The flags of a new record.
    /// </summary>
    const uint New = 0x10;

    /// <summary>
    /// A layer the registry has taken, as a mod's <c>AddBodyHide</c> gives once loaded.
    /// </summary>
    static ModBodyHide Layer(string mod)
    {
        var layer = new ModBodyHide(mod);
        layer.Take();
        return layer;
    }

    /// <summary>
    /// A tick system that does nothing.
    /// </summary>
    sealed class IdleSystem : ITickSystem;

    #endregion
}
