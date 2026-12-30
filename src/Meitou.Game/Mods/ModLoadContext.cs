using System.Reflection;
using System.Runtime.Loader;

namespace Meitou.Modding;

/// <summary>
/// One mod's assemblies (docs/modding.md "Loading"): non-collectible, loaded once. An assembly the game ships (<c>Meitou.*</c>, the framework, Bepu,
/// <c>0Harmony</c>: everything on the trusted platform list) always comes from the game, whatever version the mod was compiled against and even
/// when the mod folder has a copy, so a mod never holds a private copy of engine types or a second Harmony; next, an assembly a dependency exports
/// (docs/modding-dependencies.md "Assembly resolution") comes from that dependency's context, so a framework's types and statics exist once;
/// anything else comes from the mod folder, so two mods may ship different versions of a library.
/// </summary>
sealed class ModLoadContext(string folder, string name, IReadOnlyDictionary<string, Assembly>? imports = null)
    : AssemblyLoadContext($"mod {name}", isCollectible: false)
{
    /// <summary>
    /// The simple names of the assemblies the game ships (the trusted platform list), read once.
    /// </summary>
    static readonly Lazy<HashSet<string>> Shipped = new(ReadShipped);

    /// <summary>
    /// The mod's folder, where its own assemblies and native libraries are resolved.
    /// </summary>
    public string Folder { get; } = folder;

    /// <summary>
    /// The assemblies the mod's dependencies export, by simple name (case ignored); resolved before the mod folder.
    /// </summary>
    public IReadOnlyDictionary<string, Assembly> Imports { get; } = imports ?? new Dictionary<string, Assembly>();

    /// <summary>
    /// Whether the game ships an assembly of this simple name, so the default context resolves it.
    /// </summary>
    public static bool IsShipped(string simpleName) => Shipped.Value.Contains(simpleName);

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        if (assemblyName.Name is not { } simple) return null;
        if (IsShipped(simple)) return FromGame(simple);
        if (Imports.TryGetValue(simple, out var imported)) return imported;
        var path = Path.Combine(Folder, simple + ".dll");
        return File.Exists(path) ? LoadFromAssemblyPath(path) : null;
    }

    /// <summary>
    /// The mod's own library of this simple name; null when the game or a dependency supplies it, or the mod folder has none.
    /// </summary>
    public Assembly? FromFolder(string simple) =>
        IsShipped(simple) || Imports.ContainsKey(simple) || !File.Exists(Path.Combine(Folder, simple + ".dll"))
            ? null
            : LoadFromAssemblyName(new AssemblyName(simple));

    /// <summary>
    /// The game's own copy of a shipped assembly, bound by simple name alone: the default context refuses a request for a higher version than the
    /// game's (a mod built against an unstamped 1.0.0.0 build on a 0.x release), with a missing-file error. Null when the game cannot load it, so
    /// the default context's own binding reports why.
    /// </summary>
    static Assembly? FromGame(string simple)
    {
        try
        {
            return Default.LoadFromAssemblyName(new AssemblyName(simple));
        }
        catch (Exception e) when (e is FileNotFoundException or FileLoadException or BadImageFormatException)
        {
            return null;
        }
    }

    protected override nint LoadUnmanagedDll(string unmanagedDllName)
    {
        foreach (var candidate in NativeNames(unmanagedDllName))
        {
            var path = Path.Combine(Folder, candidate);
            if (File.Exists(path)) return LoadUnmanagedDllFromPath(path);
        }
        return 0;
    }

    /// <summary>
    /// The file names a native library may have on this platform: the name as given, then with the platform's extension (and the lib prefix
    /// off Windows).
    /// </summary>
    static IEnumerable<string> NativeNames(string name)
    {
        yield return name;
        if (OperatingSystem.IsWindows()) yield return name + ".dll";
        else if (OperatingSystem.IsMacOS())
        {
            yield return name + ".dylib";
            yield return "lib" + name + ".dylib";
        }
        else
        {
            yield return name + ".so";
            yield return "lib" + name + ".so";
        }
    }

    /// <summary>
    /// The simple names on the trusted platform assembly list: the game's own assemblies and the runtime's, self-contained or not.
    /// </summary>
    static HashSet<string> ReadShipped()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string list)
            foreach (var path in list.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
                names.Add(Path.GetFileNameWithoutExtension(path));
        foreach (var loaded in Default.Assemblies)
            if (loaded.GetName().Name is { } simple) names.Add(simple);
        return names;
    }
}