using System.Numerics;
using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Data.Ogre;
using Meitou.Game.Rendering.Characters;
using Meitou.Game.Rendering.Gpu.Shaders;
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

    /// <summary>
    /// A costume swap shows what the pieces it took off hid, but keeps hidden what another source hides too: the look extras' feet under boots
    /// taken off, a worn unarmed weapon's hands under gloves taken off.
    /// </summary>
    [Fact]
    public void CostumeKeepsWhatOtherSourcesHide()
    {
        var boots = Armour("10-boots", "Plated boots", (int)AttachSlot.Boots, hideBody: "feet, left shin", mesh: "boots.mesh");
        var gloves = Armour("11-gloves", "Gauntlets", (int)AttachSlot.Gloves, hands: true, mesh: "gloves.mesh");
        var claws = Weapon("12-claws", "Claws", hands: true, mesh: "claws.mesh");
        var db = Database(boots, gloves, claws);
        try
        {
            ModLooks.AddExtras("mod-feet", ctx => ctx.Race.StringId == "1-race" ? new LookExtras { HiddenRegions = BodyRegions.Feet } : null);
            var look = Dressed(db, [boots, gloves], [claws]);
            Assert.Equal(BodyRegions.Feet | BodyRegions.LeftShin | BodyRegions.Hands, look.HiddenRegions);

            var swapped = look.WithCostume([Plain(AttachSlot.Boots), Plain(AttachSlot.Gloves)], null);

            Assert.Equal(BodyRegions.Feet | BodyRegions.Hands, swapped.HiddenRegions);
            Assert.Equal(BodyRegions.Feet | BodyRegions.Hands, swapped.WithCostume([Plain(AttachSlot.Boots)], null).HiddenRegions);
        }
        finally
        {
            ModLooks.Clear();
        }
    }

    /// <summary>
    /// A costume piece's name that is no region is noted once, though the swap reads the piece for its hair and for its regions.
    /// </summary>
    [Fact]
    public void UnknownNamesAreNotedOnce()
    {
        var db = Database();
        var look = CharacterAppearance.Build(db, "", "TestRace");
        var cloak = new FcsRecord { StringId = "10-cloak", Name = "Winged cloak", RecordType = FcsRecordType.Armour };
        cloak.Ints["slot"] = (int)AttachSlot.Hat;
        cloak.Strings["hide body"] = "chest back, wings";
        cloak.Filenames["mesh"] = "cloak.mesh";

        var dressed = look.WithCostume([Piece(GameRecord.Local(cloak, ""))], null);

        Assert.Single(dressed.Notes, n => n.Contains("'wings'", StringComparison.Ordinal));
        Assert.Equal(BodyRegions.ChestBack, dressed.HiddenRegions);
    }

    /// <summary>
    /// A hidden head keeps no hat-hidden hair, so dynamic hair fitting has none to bring back: a worn hat that hides the head and the hair, and
    /// a costume piece that hides the head with or without the hair. A hat that hides only the hair still keeps it.
    /// </summary>
    [Fact]
    public void HiddenHeadLeavesNoHairToFit()
    {
        var closed = Armour("10-closed", "Closed helm", (int)AttachSlot.Hat, hideBody: "head", hideHair: true, mesh: "closed.mesh");
        var straw = Armour("11-straw", "Straw hat", (int)AttachSlot.Hat, hideHair: true, mesh: "straw.mesh");
        var hood = Armour("12-hood", "Faceless hood", (int)AttachSlot.Hat, hideBody: "head", hideHair: false, mesh: "hood.mesh");
        var cowl = Armour("13-cowl", "Faceless cowl", (int)AttachSlot.Hat, hideBody: "head", hideHair: true, mesh: "cowl.mesh");
        var db = HairDatabase(closed, straw, hood, cowl);

        var helmed = Wearer(db, "Closed helm");
        Assert.True(helmed.HidesHead);
        Assert.Null(helmed.Hair);
        Assert.Null(helmed.HiddenHair);
        Assert.Null(helmed.HiddenHairPart);
        Assert.False(HairFit.IsCandidate(helmed));

        var hatted = Wearer(db, "Straw hat");
        Assert.NotNull(hatted.HiddenHair);
        Assert.True(HairFit.IsCandidate(hatted));

        var bare = Wearer(db);
        Assert.NotNull(bare.Hair);
        foreach (var piece in new[] { hood, cowl })
        {
            var hooded = bare.WithCostume([Piece(db.Find(piece.StringId)!)], null);
            Assert.True(hooded.HidesHead);
            Assert.Null(hooded.Hair);
            Assert.Null(hooded.HiddenHair);
            Assert.DoesNotContain(hooded.Parts, p => p.Slot is AttachSlot.Hair or AttachSlot.Beard);
            Assert.False(HairFit.IsCandidate(hooded));
        }

        var strawed = bare.WithCostume([Piece(db.Find(straw.StringId)!)], null);
        Assert.Same(bare.Hair, strawed.HiddenHair);
        Assert.True(HairFit.IsCandidate(strawed));
    }

    /// <summary>
    /// A costume swap that uncovers a hidden head puts the body's hair and beard back by the rules a look is built with: a hat that hides hair keeps
    /// the hair aside for fitting, one that hides none shows it, and the beard shows unless an item hides it. Covered again, they go again.
    /// </summary>
    [Fact]
    public void CostumeThatUncoversTheHeadBringsItsHairAndBeardBack()
    {
        var closed = Armour("10-closed", "Closed helm", (int)AttachSlot.Hat, hideBody: "head", hideHair: true, mesh: "closed.mesh");
        var santa = Armour("11-santa", "Santa hat", (int)AttachSlot.Hat, hideHair: true, mesh: "santa.mesh");
        var band = Armour("12-band", "Headband", (int)AttachSlot.Hat, hideHair: false, mesh: "band.mesh");
        var mask = Armour("13-mask", "Face mask", (int)AttachSlot.Hat, hideHair: false, mesh: "mask.mesh");
        mask.Bools["hide beard"] = true;
        var db = HairDatabase(closed, santa, band, mask);

        var helmed = Bearded(db, closed);
        Assert.True(helmed.HidesHead);
        Assert.Null(helmed.Beard);
        Assert.DoesNotContain(helmed.Parts, p => p.Slot is AttachSlot.Hair or AttachSlot.Beard);

        var hatted = helmed.WithCostume([Piece(db.Find(santa.StringId)!)], null);
        Assert.False(hatted.HidesHead);
        Assert.Null(hatted.Hair);
        Assert.Equal("2-hair", hatted.HiddenHair?.StringId);
        Assert.True(HairFit.IsCandidate(hatted));
        Assert.Equal("4-beard", hatted.Beard?.StringId);
        Assert.Contains(hatted.Parts, p => p.Slot == AttachSlot.Beard);

        var banded = helmed.WithCostume([Piece(db.Find(band.StringId)!)], null);
        Assert.Equal("2-hair", banded.Hair?.StringId);
        Assert.Null(banded.HiddenHair);
        Assert.Contains(banded.Parts, p => p.Slot == AttachSlot.Hair);

        var masked = helmed.WithCostume([Piece(db.Find(mask.StringId)!)], null);
        Assert.Equal("2-hair", masked.Hair?.StringId);
        Assert.Null(masked.Beard);
        Assert.DoesNotContain(masked.Parts, p => p.Slot == AttachSlot.Beard);

        var helmedAgain = hatted.WithCostume([Piece(db.Find(closed.StringId)!)], null);
        Assert.True(helmedAgain.HidesHead);
        Assert.DoesNotContain(helmedAgain.Parts, p => p.Slot is AttachSlot.Hair or AttachSlot.Beard);
        Assert.Equal("4-beard", helmedAgain.WithCostume([Piece(db.Find(santa.StringId)!)], null).Beard?.StringId);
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
    /// A layer's owner is read without a lock while other layers are being taken: every read is the owner or nothing yet, never another mod's,
    /// and every owner is found once taken. With no mod faulted every layer is drawn.
    /// </summary>
    [Fact]
    public async Task LayerOwnersAreReadWhileLayersAreTaken()
    {
        var layers = Enumerable.Range(0, 200).Select(i => new ModBodyHide($"owner-{i}")).ToArray();
        var taker = Task.Run(() =>
        {
            foreach (var layer in layers) layer.Take();
        }, TestContext.Current.CancellationToken);

        var wrong = new List<string>();
        while (!taker.IsCompleted)
        {
            foreach (var layer in layers)
            {
                if (layer.Order < 0) continue;

                string owner = ModBodyHide.ModAt(layer.Order);
                if (owner != layer.Mod) wrong.Add($"{layer.Order}: {owner}");
            }
        }

        await taker;
        Assert.Empty(wrong);
        Assert.All(layers, l => Assert.Equal(l.Mod, ModBodyHide.ModAt(l.Order)));
        Assert.Equal("", ModBodyHide.ModAt(-1));

        var cold = new CharacterCold();
        layers[0].Set(cold, BodyRegions.Head);
        layers[^1].Show(cold, BodyRegions.Feet);
        Assert.Equal(BodyRegions.Head, cold.DrawnHiddenRegions(new ModSystemFaults()));
        Assert.Equal(BodyRegions.Feet, cold.DrawnShownRegions(new ModSystemFaults()));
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
        Assert.True((uint)BodyRegions.All < 1u << 24, "the mask travels as a whole-number float, exact below 2^24");
        foreach (var mask in new[] { BodyRegions.All, BodyRegions.Head, BodyRegions.RightFoot, BodyRegions.Back | BodyRegions.LeftHand })
            Assert.Equal((uint)mask, (uint)((float)(uint)mask + 0.5f));
        Assert.Equal(0, CharacterContent.PartIndex(0));
        Assert.Equal(1, CharacterContent.PartIndex(1));
        Assert.Equal(10, CharacterContent.PartIndex(1 << 9));
    }

    #endregion

    #region Drawing

    /// <summary>
    /// Every character pass's vertex program reads its instance inputs only from the rows each draw binds
    /// (<see cref="CharacterShaders.InstanceRows"/> from <see cref="CharacterShaders.InstanceLocation"/>), and the colour, depth, motion and id
    /// programs all read the last one, whose w is the body's hidden regions.
    /// </summary>
    [Fact]
    public void EveryCharacterPassReadsOnlyTheRowsItBinds()
    {
        var compiler = new GlslProgramCompiler(new ShaderCompileOptions { UseDiskCache = false, UseMemoryCache = false });
        string[] programs = [CharacterShaders.Vertex(), CharacterShaders.DepthVertex(), CharacterShaders.MotionVertex(), CharacterShaders.IdVertex()];
        int first = CharacterShaders.InstanceLocation, last = CharacterShaders.InstanceLocation + CharacterShaders.InstanceRows - 1;
        foreach (var glsl in programs)
        {
            var inputs = SpirvReflection.Parse(compiler.CompileNative(glsl, fragment: false)).Inputs;
            var locations = inputs.SelectMany(i => Enumerable.Range(i.Location, i.Slots)).ToArray();

            Assert.All(locations.Where(l => l >= first), l => Assert.InRange(l, first, last));
            Assert.Contains(CharacterShaders.PreviousLocation + 3, locations);
        }
    }

    /// <summary>
    /// Only a part in the hair or beard slot goes with a hidden head: a hat or another attachment shaded as hair stays, and so does the body.
    /// </summary>
    [Fact]
    public void OnlyHairAndBeardSlotsGoWithTheHead()
    {
        var asset = Asset(new CharacterAppearance { Race = GameRecord.Synthetic("1-test", FcsRecordType.Race, "Test race") });

        Assert.True(Row(asset, AttachSlot.Hair).Is(PartTraits.HeadHair));
        Assert.True(Row(asset, AttachSlot.Beard).Is(PartTraits.HeadHair));
        Assert.False(Row(asset, AttachSlot.Hat).Is(PartTraits.HeadHair));
        Assert.False(Row(asset, AttachSlot.Neck).Is(PartTraits.HeadHair));
        Assert.False(Row(asset, null).Is(PartTraits.HeadHair));
        Assert.False(Row(asset, AttachSlot.Hair, body: true).Is(PartTraits.HeadHair));
    }

    /// <summary>
    /// A portrait cell is drawn again when a live layer hides or shows other regions of its character, and kept while nothing it shows changed.
    /// </summary>
    [Fact]
    public void PortraitIsDrawnAgainWhenLiveRegionsChange()
    {
        var asset = Asset(new CharacterAppearance { Race = GameRecord.Synthetic("1-test", FcsRecordType.Race, "Test race") });
        var request = new PortraitRequest(7, 0, 3);
        var shown = new CharacterRenderer.ShownPortrait(7, 3, 0, asset, 20, BodyRegions.LeftArm, BodyRegions.None, []);

        Assert.True(shown.Shows(request, asset, 20, BodyRegions.LeftArm, BodyRegions.None));
        Assert.False(shown.Shows(request, asset, 20, BodyRegions.LeftArm | BodyRegions.Head, BodyRegions.None));
        Assert.False(shown.Shows(request, asset, 20, BodyRegions.None, BodyRegions.None));
        Assert.False(shown.Shows(request, asset, 20, BodyRegions.LeftArm, BodyRegions.Head));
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
    /// A database of a race "TestRace" with one hair, a CHARACTER "Wanderer" of it, and <paramref name="records"/>.
    /// </summary>
    static GameDatabase HairDatabase(params FcsRecord[] records)
    {
        var hair = new FcsRecord { StringId = "2-hair", Flags = New, Name = "Test hair", RecordType = FcsRecordType.Attachment };
        hair.Ints["attach slot"] = (int)AttachSlot.Hair;
        hair.Filenames["mesh"] = "hair.mesh";
        var beard = new FcsRecord { StringId = "4-beard", Flags = New, Name = "Test beard", RecordType = FcsRecordType.Attachment };
        beard.Ints["attach slot"] = (int)AttachSlot.Beard;
        beard.Filenames["mesh"] = "beard.mesh";
        var race = new FcsRecord { StringId = "1-race", Flags = New, Name = "TestRace", RecordType = FcsRecordType.Race };
        race.References["hairs"] = [new FcsReference(hair.StringId, 100, 0, 0)];
        var character = new FcsRecord { StringId = "3-wanderer", Flags = New, Name = "Wanderer", RecordType = FcsRecordType.Character };
        character.References["race"] = [new FcsReference(race.StringId, 100, 0, 0)];

        var file = new FcsFile();
        file.Records.AddRange([hair, beard, race, character]);
        file.Records.AddRange(records);
        var db = new GameDatabase();
        db.Apply(file, "test.mod");
        return db;
    }

    /// <summary>
    /// The Wanderer of <see cref="HairDatabase"/> wearing the items named <paramref name="worn"/>.
    /// </summary>
    static CharacterAppearance Wearer(GameDatabase db, params string[] worn) =>
        CharacterAppearance.Build(db, "", "3-wanderer", new CharacterOptions { Naked = true, Equip = [.. worn] });

    /// <summary>
    /// A TestRace man whose body file gives him the test hair and beard, wearing <paramref name="clothing"/>.
    /// </summary>
    static CharacterAppearance Bearded(GameDatabase db, params FcsRecord[] clothing)
    {
        var body = new FcsRecord();
        body.Strings["hair style"] = "2-hair";
        body.Strings["beard"] = "4-beard";
        var loadout = new Loadout { Seed = 1, Race = db.Find("1-race")!, Female = false, Appearance = new AppearanceFile { Record = body } };
        loadout.Clothing.AddRange(clothing.Select(c => new LoadoutItem(db.Find(c.StringId)!)));
        return CharacterAppearance.Build(db, "", "TestRace", new CharacterOptions { Loadout = loadout });
    }

    /// <summary>
    /// A TestRace character with a body (so the look extras run) wearing <paramref name="clothing"/> and carrying <paramref name="weapons"/>.
    /// </summary>
    static CharacterAppearance Dressed(GameDatabase db, FcsRecord[] clothing, FcsRecord[] weapons)
    {
        var loadout = new Loadout
        {
            Seed = 1,
            Race = db.Find("1-race")!,
            Female = false,
            Appearance = new AppearanceFile { Record = new FcsRecord() },
        };
        loadout.Clothing.AddRange(clothing.Select(c => new LoadoutItem(db.Find(c.StringId)!)));
        loadout.Weapons.AddRange(weapons.Select(w => new LoadoutWeapon(db.Find(w.StringId)!) { Section = "hip" }));
        return CharacterAppearance.Build(db, "", "TestRace", new CharacterOptions { Loadout = loadout });
    }

    /// <summary>
    /// A plain costume piece for <paramref name="slot"/> that hides nothing (the hat-slot one not the hair either), with its material.
    /// </summary>
    static (GameRecord Item, GameRecord Material) Plain(AttachSlot slot)
    {
        var item = new FcsRecord { StringId = $"9-plain-{slot}", Name = $"Plain {slot}", RecordType = FcsRecordType.Armour };
        item.Ints["slot"] = (int)slot;
        item.Bools["hide hair"] = false;
        item.Filenames["mesh"] = $"plain_{slot}.mesh";
        return Piece(GameRecord.Local(item, ""));
    }

    /// <summary>
    /// <paramref name="item"/> as a costume piece, with a material.
    /// </summary>
    static (GameRecord Item, GameRecord Material) Piece(GameRecord item)
    {
        var material = new FcsRecord { StringId = item.StringId + "-material", Name = item.Name, RecordType = FcsRecordType.MaterialSpecsClothing };
        return (item, GameRecord.Local(material, ""));
    }

    /// <summary>
    /// An ARMOUR in <paramref name="slot"/> with a <c>hide body</c> list, <c>hide hands</c>, <c>hide hair</c> and a mesh.
    /// </summary>
    static FcsRecord Armour(string id, string name, int slot, string? hideBody = null, bool hands = false, bool? hideHair = null,
        string? mesh = null)
    {
        var record = new FcsRecord { StringId = id, Flags = New, Name = name, RecordType = FcsRecordType.Armour };
        record.Ints["slot"] = slot;
        if (hideBody is not null) record.Strings["hide body"] = hideBody;
        if (hands) record.Bools["hide hands"] = true;
        if (hideHair is { } hair) record.Bools["hide hair"] = hair;
        if (mesh is not null) record.Filenames["mesh"] = mesh;
        return record;
    }

    /// <summary>
    /// A worn unarmed WEAPON (no skill category: unarmed) with <c>hide hands</c> and a mesh.
    /// </summary>
    static FcsRecord Weapon(string id, string name, bool hands, string mesh)
    {
        var record = new FcsRecord { StringId = id, Flags = New, Name = name, RecordType = FcsRecordType.Weapon };
        if (hands) record.Bools["hide hands"] = true;
        record.Filenames["mesh"] = mesh;
        return record;
    }

    /// <summary>
    /// A drawing asset of <paramref name="look"/> with no parts of its own.
    /// </summary>
    static CharacterAsset Asset(CharacterAppearance look) => new() { Appearance = look, Rig = new SkeletonRig(new OgreSkeleton()) };

    /// <summary>
    /// The drawing row of a part in <paramref name="slot"/> shaded as hair (a body part with <paramref name="body"/>).
    /// </summary>
    static PartRow Row(CharacterAsset asset, AttachSlot? slot, bool body = false)
    {
        var part = new AssetPart
        {
            Label = "test",
            Mesh = null!,
            Material = new PartMaterial { Shading = CharacterShaders.ShadeHair },
            BoundsCentre = Vector3.Zero,
            BoundsRadius = 1,
            Shared = true,
            Slot = slot,
            IsBody = body,
        };
        return new PartRow(part, asset);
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
