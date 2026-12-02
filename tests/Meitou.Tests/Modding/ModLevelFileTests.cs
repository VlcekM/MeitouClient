using System.Numerics;
using Meitou.Content;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.World;
using Meitou.Modding;

namespace Meitou.Tests.Modding;

/// <summary>
/// Level files a code mod makes in its data phase (docs/modding.md "Data phase", docs/formats/zones.md "Mods"): queued by
/// <see cref="ModDataContext.AddLevelFile"/>, merged into <see cref="GameDatabase.CodeLevels"/> with the pass, and read as that mod's own level layer.
/// </summary>
public class ModLevelFileTests
{
    /// <summary>
    /// A mod that places one town: a town list entry in its <c>leveldata.level</c>, or a file under <see cref="FileName"/> when set.
    /// </summary>
    sealed class TownMod : IMod, IModDataPhase
    {
        /// <summary>
        /// The file name to queue the town list under (a wrong one makes the pass throw).
        /// </summary>
        public string FileName { get; init; } = WorldLevelData.LevelFileName;

        /// <summary>
        /// Nothing to do: the test drives the data phase only.
        /// </summary>
        public void Initialize(ModContext context)
        {
        }

        /// <summary>
        /// Queues a level file placing the town <c>5-halls.mod</c> at (1000, 50, 2000).
        /// </summary>
        public void EditData(ModDataContext context) => context.AddLevelFile(FileName, TownList("1-halls-INGAME", "5-halls.mod", new(1000, 50, 2000)));
    }

    /// <summary>
    /// A level file whose town list places <paramref name="town"/> as <paramref name="instance"/> at <paramref name="at"/>.
    /// </summary>
    static FcsFile TownList(string instance, string town, Vector3 at)
    {
        var list = new FcsRecord { RecordType = FcsRecordType.GamestateTownInstanceList, Name = "0", StringId = "0-townlist" };
        list.Instances.Add(new FcsInstance { Id = instance, Target = town, Position = at, Rotation = new Quaternion(0, 0, 0, 0) });
        var file = new FcsFile { FileType = FcsFileType.V15, Version = 1, NextId = 1 };
        file.Records.Add(list);
        return file;
    }

    /// <summary>
    /// A loaded code mod named <paramref name="name"/> whose entry is <paramref name="entry"/>.
    /// </summary>
    static LoadedMod Mod(string name, IMod entry)
    {
        var info = new ModInfo(name, Path.Combine(Path.GetTempPath(), name, name + ".mod"), ModSource.Local);
        return new LoadedMod(info, new CodeModManifest(name.ToLowerInvariant(), 3, [name + ".dll"], "X.Y")) { Instance = entry };
    }

    /// <summary>
    /// A level file a mod queues is merged with its pass and read as that mod's own layer, after the layers of the load order before it.
    /// </summary>
    [Fact]
    public void A_queued_level_file_is_read_as_its_mods_layer()
    {
        var db = new GameDatabase();
        var host = ModHost.WithPrepared([Mod("Halls", new TownMod())]);

        host.EditData(db, new HashSet<string> { "Halls" });
        var empty = Directory.CreateTempSubdirectory().FullName;
        var world = WorldLevelData.Load(empty, [new LoadOrderEntry("Halls.mod", "")], false, db.CodeLevels);

        var file = Assert.Single(db.CodeLevels);
        Assert.Equal(("Halls", WorldLevelData.LevelFileName), (file.Layer, file.FileName));
        var town = Assert.Single(world.Towns());
        Assert.Equal(("1-halls-INGAME", "5-halls.mod"), (town.InstanceId, town.TownId));
        Assert.Equal("Halls", world.Layers[^1].Name);
        Assert.Empty(host.Notices);
    }

    /// <summary>
    /// A name the level loader does not read is refused at the call: the pass throws, the mod is refused and no level file is merged.
    /// </summary>
    [Fact]
    public void A_file_name_the_level_loader_does_not_read_refuses_the_mod()
    {
        var db = new GameDatabase();
        var host = ModHost.WithPrepared([Mod("Halls", new TownMod { FileName = "halls.txt" })]);

        host.EditData(db, new HashSet<string> { "Halls" });

        Assert.Empty(db.CodeLevels);
        Assert.Contains(host.Notices, n => n.Contains("Halls") && n.Contains("halls.txt"));
    }

    /// <summary>
    /// Files of a mod the load order does not name come after every listed layer, and a later layer's entry merges over an earlier one's.
    /// </summary>
    [Fact]
    public void A_mod_outside_the_load_order_gets_the_last_layer()
    {
        var first = WriteBytes(TownList("1-halls-INGAME", "5-halls.mod", new(1000, 50, 2000)));
        var moved = WriteBytes(TownList("1-halls-INGAME", "5-halls.mod", new(3000, 50, 4000)));
        CodeLevelFile[] code =
        [
            new("Unlisted", WorldLevelData.LevelFileName, moved),
            new("Halls", WorldLevelData.LevelFileName, first),
        ];
        var empty = Directory.CreateTempSubdirectory().FullName;

        var world = WorldLevelData.Load(empty, [new LoadOrderEntry("Halls.mod", "")], false, code);

        Assert.Equal(["", "Halls", "Unlisted"], world.Layers.Select(l => l.Name));
        Assert.Equal(new Vector3(3000, 50, 4000), Assert.Single(world.Towns()).Position);
    }

    /// <summary>
    /// <paramref name="file"/> as a level file's bytes.
    /// </summary>
    static byte[] WriteBytes(FcsFile file)
    {
        using var stream = new MemoryStream();
        FcsWriter.Write(file, stream);
        return stream.ToArray();
    }
}
