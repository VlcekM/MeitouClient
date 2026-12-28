using System.Reflection;
using System.Reflection.Emit;
using Meitou.Content;
using Meitou.Modding;

namespace Meitou.Tests.Modding;

/// <summary>
/// Code-mod dependencies (docs/modding-dependencies.md): shared assemblies, the loader's refusals, Arrange, gameVersion and launcher/loader
/// agreement.
/// </summary>
public class ModDependencyTests
{
    /// <summary>
    /// A temporary Kenshi-style mods folder: one folder per mod with its <c>meitou.json</c>; no DLL in it is ever loaded, so it deletes.
    /// </summary>
    sealed class ModsFolder : IDisposable
    {
        public string Root { get; } = Directory.CreateTempSubdirectory("meitou-deps-").FullName;

        public ModInfo Add(string name, string manifestJson)
        {
            var folder = Directory.CreateDirectory(Path.Combine(Root, name)).FullName;
            File.WriteAllText(Path.Combine(folder, ModList.CodeManifestFile), manifestJson);
            return new ModInfo(name, Path.Combine(folder, name + ".mod"), ModSource.Local);
        }

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }

    static string Manifest(string id, int api = 2, string extra = "") =>
        $$"""{ "id": "{{id}}", "apiVersion": {{api}}, "version": "1.0.0", "assemblies": ["{{id}}.dll"], "entry": "X.Y"{{extra}} }""";

    static string Needs(string id) => $$""", "dependencies": ["{{id}}"]""";

    static ModHost Load(IReadOnlyList<ModInfo> enabled, IReadOnlyList<ModInfo>? disabled = null)
    {
        var options = new ModHostOptions(enabled, null!, null!, () => null, Disabled: disabled);
        return ModHost.Load(options);
    }

    /// <summary>
    /// A tiny assembly that is not on the game's list, as a framework DLL would be.
    /// </summary>
    static byte[] EmitLibrary(string name)
    {
        var builder = new PersistedAssemblyBuilder(new AssemblyName(name), typeof(object).Assembly);
        var module = builder.DefineDynamicModule(name);
        module.DefineType(name + ".Ledger", TypeAttributes.Public | TypeAttributes.Class).CreateType();
        using var stream = new MemoryStream();
        builder.Save(stream);
        return stream.ToArray();
    }

    /// <summary>
    /// The core guarantee: a dependent resolves the dependency's loaded assembly, even with a stray copy in its own folder. The framework loads from
    /// a stream and the copy is never opened, so the folder deletes on Windows too.
    /// </summary>
    [Fact]
    public void A_dependent_shares_the_dependency_s_loaded_assembly()
    {
        using var mods = new ModsFolder();
        string dependentFolder = Directory.CreateDirectory(Path.Combine(mods.Root, "Nemesis")).FullName;
        var bytes = EmitLibrary("MeitouTestFramework");
        File.WriteAllBytes(Path.Combine(dependentFolder, "MeitouTestFramework.dll"), bytes);
        var framework = new ModLoadContext(mods.Root, "core").LoadFromStream(new MemoryStream(bytes));
        var imports = new Dictionary<string, Assembly> { ["MeitouTestFramework"] = framework };

        var shared = new ModLoadContext(dependentFolder, "nemesis", imports).LoadFromAssemblyName(new AssemblyName("MeitouTestFramework"));

        Assert.Same(framework, shared);
        Assert.Same(framework.GetType("MeitouTestFramework.Ledger"), shared.GetType("MeitouTestFramework.Ledger"));
    }

    /// <summary>
    /// Each refusal before code is opened names its fix; a refused dependency cascades with its reason; a disabled one says so.
    /// </summary>
    [Fact]
    public void The_loader_refuses_missing_disabled_later_and_refused_dependencies()
    {
        using var mods = new ModsFolder();
        var core = mods.Add("Core", Manifest("core", api: 99));
        var nemesis = mods.Add("Nemesis", Manifest("nemesis", extra: Needs("core")));
        var lonely = mods.Add("Lonely", Manifest("lonely", extra: Needs("absent")));
        var early = mods.Add("Early", Manifest("early", extra: Needs("late")));
        var late = mods.Add("Late", Manifest("late"));
        var waiting = mods.Add("Waiting", Manifest("waiting", extra: Needs("idle")));
        var idle = mods.Add("Idle", Manifest("idle"));

        var host = Load([core, nemesis, lonely, early, late, waiting], disabled: [idle]);

        Assert.Contains("needs Core ('core'), which is refused: built for code-mod API 99", host.Refused["Nemesis"]);
        Assert.Contains("needs code mod 'absent', which is not installed", host.Refused["Lonely"]);
        Assert.Contains("move Late above it", host.Refused["Early"]);
        Assert.Contains("needs Idle ('idle'), which is not enabled", host.Refused["Waiting"]);
    }
}
