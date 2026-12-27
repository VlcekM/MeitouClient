using Meitou.Content;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Movement;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Modding;

/// <summary>
/// Rejected outer sidecars survive real host captures without blocking other worlds or mods.
/// </summary>
public class ModSaveRetentionTests
{
    /// <summary>
    /// A saveable system whose writes are observable independently of its saved value.
    /// </summary>
    sealed class SaveSystem : ITickSystem, IModSaveData
    {
        /// <summary>
        /// The value to save.
        /// </summary>
        public byte Value = 7;

        /// <summary>
        /// How often the host called the writer.
        /// </summary>
        public int Writes;

        /// <summary>
        /// Writes one byte and records that the writer ran.
        /// </summary>
        public void Write(Stream stream)
        {
            Writes++;
            stream.WriteByte(Value);
        }

        /// <summary>
        /// Restores the system's one-byte value.
        /// </summary>
        public void Read(Stream stream) => Value = checked((byte)stream.ReadByte());
    }

    /// <summary>
    /// Registers an independent saveable system in each world.
    /// </summary>
    sealed class SaveMod : IMod
    {
        /// <summary>
        /// Uses the public registration path, including the host's system ownership tags.
        /// </summary>
        public void Initialize(ModContext context) => context.AddSystem("state", _ => new SaveSystem(), SystemAnchor.End);
    }

    /// <summary>
    /// Starts prepared in-memory mods through the real host initialization and registration path; no mod files are needed.
    /// </summary>
    static ModHost Host(params string[] ids)
    {
        var mods = ids.Select(id => new LoadedMod(
            new ModInfo(id, Path.Combine(Path.GetTempPath(), id, id + ".mod"), ModSource.Local),
            new CodeModManifest(id, ModApi.Version, [id + ".dll"], "SaveMod")) { Instance = new SaveMod() }).ToArray();
        var host = ModHost.WithPrepared(mods);
        host.Start(new ModHostOptions([], null!, null!, () => null));
        Assert.Equal(ids.Length, host.Mods.Count);
        return host;
    }

    /// <summary>
    /// Builds fresh systems through the host's tagged factories, as a new world does.
    /// </summary>
    static SimWorld World(ModHost host)
    {
        var systems = host.Simulation!.Systems.Select(factory => factory.Create(new SystemBuildContext(null!, []))!).ToArray();
        return new SimWorld(new WorldSettings { Threads = 1, PublishSnapshots = false },
            new OpenGroundWalkability((_, _) => 0), systems);
    }

    /// <summary>
    /// Captures into a new output dictionary, rather than relying on the loaded dictionary still containing the rejected file.
    /// </summary>
    static Dictionary<string, byte[]> Capture(ModHost host, SimWorld world)
    {
        var files = new Dictionary<string, byte[]>();
        host.CaptureSaveData(world, files);
        return files;
    }

    /// <summary>
    /// Reads the single system entry from a healthy sidecar.
    /// </summary>
    static byte SavedValue(Dictionary<string, byte[]> files, string mod) => Assert.Single(ModSaveFile.Read(files[mod])["state"]);

    /// <summary>
    /// Repeated saves own the rejected bytes independently of both the caller's input and each prior capture's output.
    /// </summary>
    [Fact]
    public void Rejected_bytes_survive_repeated_fresh_captures_and_caller_mutation()
    {
        var host = Host("damaged");
        using var world = World(host);
        byte[] input = [0, 1, 2];
        byte[] original = [0, 1, 2];
        host.RestoreSaveData(world, new Dictionary<string, byte[]> { ["damaged"] = input });
        input[0] = 99;

        var first = Capture(host, world);
        Assert.Equal(original, first["damaged"]);
        first["damaged"][1] = 88;

        var second = Capture(host, world);
        Assert.Equal(original, second["damaged"]);
        Assert.NotSame(first["damaged"], second["damaged"]);
        Assert.Equal(0, Assert.IsType<SaveSystem>(Assert.Single(world.Systems)).Writes);
    }

    /// <summary>
    /// A rejected file belongs to its world, not to the mod id for the entire host session.
    /// </summary>
    [Fact]
    public void Another_world_in_the_same_host_saves_the_same_mod_independently()
    {
        var host = Host("damaged");
        using var damaged = World(host);
        host.RestoreSaveData(damaged, new Dictionary<string, byte[]> { ["damaged"] = [0, 1, 2] });
        using var healthy = World(host);
        var system = Assert.IsType<SaveSystem>(Assert.Single(healthy.Systems));
        system.Value = 42;

        Assert.Equal(42, SavedValue(Capture(host, healthy), "damaged"));
        Assert.Equal(new byte[] { 0, 1, 2 }, Capture(host, damaged)["damaged"]);
        system.Value = 43;
        Assert.Equal(43, SavedValue(Capture(host, healthy), "damaged"));
        Assert.Equal(2, system.Writes);
        Assert.Equal(0, Assert.IsType<SaveSystem>(Assert.Single(damaged.Systems)).Writes);
    }

    /// <summary>
    /// A genuinely separate healthy mod continues writing changing state beside a damaged mod in the same world.
    /// </summary>
    [Fact]
    public void Another_mod_keeps_updating_beside_the_rejected_mod()
    {
        var host = Host("damaged", "healthy");
        using var world = World(host);
        var healthy = world.Systems.OfType<SaveSystem>().Single(system => host.OwnerOf(system)!.Value.ModId == "healthy");
        host.RestoreSaveData(world, new Dictionary<string, byte[]> { ["damaged"] = [0, 1, 2] });
        healthy.Value = 21;

        var first = Capture(host, world);
        Assert.Equal(new byte[] { 0, 1, 2 }, first["damaged"]);
        Assert.Equal(21, SavedValue(first, "healthy"));
        healthy.Value = 22;

        var second = Capture(host, world);
        Assert.Equal(new byte[] { 0, 1, 2 }, second["damaged"]);
        Assert.Equal(22, SavedValue(second, "healthy"));
        Assert.Equal(2, healthy.Writes);
        Assert.Equal(0, world.Systems.OfType<SaveSystem>().Single(system => system != healthy).Writes);
    }
}
