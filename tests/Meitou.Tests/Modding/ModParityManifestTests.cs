using Meitou.Content;
using Meitou.Data.Parity;

namespace Meitou.Tests.Modding;

/// <summary>
/// The mod parity manifest (docs/replication.md "Mod parity") over synthetic mod folders: no game install is needed.
/// </summary>
public sealed class ModParityManifestTests : IDisposable
{
    const string Script = "scripts/init/main.lua";

    readonly string _root = Directory.CreateTempSubdirectory("meitou-parity-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    /// <summary>
    /// A Steam-library install: a base file, a local mod with a level file and a Lua script, a local code mod (a DLL and its manifest, no Workshop item),
    /// and a Workshop mod (item 555).
    /// </summary>
    GameInstall MakeInstall(string name)
    {
        string kenshi = Path.Combine(_root, name, "steamapps", "common", "Kenshi");
        Write(kenshi, "data/gamedata.base", "base");
        Write(kenshi, "mods/Local/Local.mod", "local data");
        Write(kenshi, "mods/Local/leveldata/zone.0.0.zone", "zone");
        Write(kenshi, "mods/Local/" + Script, "print('hi')");
        Write(kenshi, "mods/Plugin/Plugin.mod", "plugin data");
        Write(kenshi, "mods/Plugin/meitou.json", "{}");
        Write(kenshi, "mods/Plugin/Plugin.dll", "MZ code");
        Write(Path.Combine(_root, name, "steamapps", "workshop", "content", "233860", "555"), "Shared.mod", "shared data");
        return GameInstall.Open(kenshi);
    }

    static void Write(string folder, string relative, string text)
    {
        string path = Path.Combine(folder, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    static ModParityManifest Build(GameInstall install, params string[] mods) =>
        ModParityBuilder.Build(install, ["gamedata.base", .. mods.Select(m => m + ".mod")], ["data phase Plugin 00"], "build 1",
            new SortedDictionary<string, string> { [ModParityBuilder.FixGroundKey] = "on" });

    static ModParityManifest Server(GameInstall install) => Build(install, "Shared", "Local", "Plugin");

    static ModParityDifference Only(ModParityManifest server, ModParityManifest client) => Assert.Single(ModParityDiff.Compare(server, client));

    [Fact]
    public void A_changed_mod_byte_load_order_script_or_code_mod_dll_names_what_differs_and_a_server_never_makes_the_client_fetch_a_dll()
    {
        var install = MakeInstall("server");
        var server = Server(install);

        // The same install, and the same content under another path, give the same manifest, which survives the wire.
        Assert.Equal(server.Hash, Server(install).Hash);
        Assert.Equal(server.Hash, Server(MakeInstall("copy")).Hash);
        Assert.True(ModParityManifest.TryDecode(server.Encode(), out var decoded, out _));
        Assert.Equal(server.Hash, decoded!.Hash);
        Assert.Equal(555UL, decoded.Mods.Single(m => m.Name == "Shared").WorkshopId);
        Assert.Empty(ModParityDiff.Compare(server, decoded));

        // One byte of a mod's data file.
        var edited = MakeInstall("data");
        File.WriteAllText(Path.Combine(edited.ModsDirectory, "Local", "Local.mod"), "local datb");
        var changed = Only(server, Server(edited));
        Assert.Equal((ModDifferenceKind.Changed, "Local", "mod file"), (changed.Kind, changed.Subject, Assert.Single(changed.Parts)));

        // An enabled mod whose data file did not load still runs its scripts and code, so it is in the manifest.
        File.WriteAllText(Path.Combine(install.DataDirectory, "mods.cfg"), "Plugin.mod\r\n");
        var unloaded = ModParityBuilder.Build(install, ["gamedata.base", "Local.mod"], [], "build 1", new SortedDictionary<string, string>());
        Assert.Equal(["gamedata.base", "Local", "Plugin"], unloaded.Mods.Select(m => m.Name));
        File.Delete(Path.Combine(install.DataDirectory, "mods.cfg"));

        // The load order.
        Assert.Equal(ModDifferenceKind.Order, Only(server, Build(install, "Local", "Shared", "Plugin")).Kind);

        // A Lua script.
        var scripted = MakeInstall("script");
        File.WriteAllText(Path.Combine(scripted.ModsDirectory, "Local", Script), "print('other')");
        Assert.Equal("script " + Script, Assert.Single(Only(server, Server(scripted)).Parts));

        // A code mod's DLL: flagged as code.
        var recompiled = MakeInstall("dll");
        File.WriteAllText(Path.Combine(recompiled.ModsDirectory, "Plugin", "Plugin.dll"), "MZ other code");
        var code = Only(server, Server(recompiled));
        Assert.Equal(("Plugin", "code Plugin.dll", true), (code.Subject, Assert.Single(code.Parts), code.IsCode));

        // A client without the Workshop mod and the code mod: the plan fetches the Workshop item by id and lists the code mod, which has no Workshop item,
        // as one to install by hand. It holds ids and names only.
        var bare = Build(install, "Local");
        var plan = ModSyncPlan.For(ModParityDiff.Compare(server, bare));
        Assert.Equal([new ModSyncDownload(555, "Shared", false)], plan.Downloads);
        Assert.Equal(["Plugin"], plan.Unobtainable);
        Assert.False(plan.CanJoinByPlan);

        // Mods that are on the disk with the server's files, only not enabled, need no download.
        var onDisk = ModSyncPlan.For(ModParityDiff.Compare(server, bare), ModSyncVerifier.InstalledAsServer(install, server));
        Assert.Empty(onDisk.Downloads);
        Assert.Empty(onDisk.Unobtainable);
        Assert.True(onDisk.CanJoinByPlan);

        // A downloaded item is checked against the server's digests.
        Assert.Empty(ModSyncVerifier.Verify(install, server, plan));
        File.WriteAllText(Path.Combine(_root, "server", "steamapps", "workshop", "content", "233860", "555", "Shared.mod"), "updated");
        Assert.Equal("Shared", Assert.Single(ModSyncVerifier.Verify(install, server, plan)).Name);

        // A manifest from a server is not trusted: a mod name that is a path is refused.
        var hostile = new ModParityManifest("build 1", new SortedDictionary<string, string>(),
            [server.Mods[1] with { Name = "../evil" }], []);
        Assert.False(ModParityManifest.TryDecode(hostile.Encode(), out _, out _));
    }
}
