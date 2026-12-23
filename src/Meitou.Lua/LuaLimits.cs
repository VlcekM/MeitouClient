using MoonSharp.Interpreter;

namespace Meitou.Lua;

/// <summary>
/// Execution budgets for a sandboxed Lua mod.
/// </summary>
public sealed class LuaLimits
{
    /// <summary>
    /// Maximum MoonSharp VM instructions allowed in one host call.
    /// </summary>
    public long InstructionsPerCall { get; init; } = 600_000;

    /// <summary>
    /// Maximum cumulative instructions allowed across one frame/tick.
    /// </summary>
    public long InstructionsPerTick { get; init; } = 2_000_000;
}

/// <summary>
/// One KenshiLua mod's instruction-budgeted MoonSharp Lua 5.2 environment on a <see cref="LuaRuntime"/>, alone or shared with other mods.
/// Its plain globals and its API are its own; only names set on <c>_G</c> are seen by the runtime's other mods.
/// Leaves out the unsafe host libraries (io, os, debug, loadfile, dofile) and replaces <c>math.random</c> with a deterministic per-mod PRNG.
/// <c>package</c> stays as MoonSharp's bare table holding only <c>loaded</c>: no loaders, path, cpath or loadlib.
/// </summary>
public sealed class LuaSandbox
{
    #region Sandbox

    /// <summary>
    /// The instruction budgets.
    /// </summary>
    readonly LuaLimits _limits;

    /// <summary>
    /// Receives the host's fault log lines.
    /// </summary>
    readonly Action<string> _log;

    /// <summary>
    /// The script this sandbox's code is compiled and run on.
    /// </summary>
    readonly LuaRuntime _runtime;

    /// <summary>
    /// What <c>_G</c> answers this mod for a name nobody set on it: the libraries, and the host API once <see cref="CaptureApi"/> ran.
    /// </summary>
    readonly Dictionary<string, DynValue> _api = [];

    /// <summary>
    /// Human-readable mod identifier.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Underlying MoonSharp script instance (host-internal), shared by the runtime's sandboxes.
    /// </summary>
    internal Script Script => _runtime.Script;

    /// <summary>
    /// This mod's own global table: its plain globals and its API. A name it lacks is looked up in the runtime's shared <c>_G</c>.
    /// </summary>
    internal Table Globals { get; }

    /// <summary>
    /// Receives the mod's <c>print</c> output.
    /// </summary>
    internal Action<string> Print { get; }

    /// <summary>
    /// Whether this sandbox has faulted (budget exceeded or the interpreter itself failed).
    /// </summary>
    public bool Faulted { get; private set; }

    /// <summary>
    /// Short fault reason when <see cref="Faulted"/> is true.
    /// </summary>
    public string? FaultReason { get; private set; }

    /// <summary>
    /// Last error message from <see cref="Load"/>, <see cref="Eval"/> or <see cref="Call"/>.
    /// </summary>
    public string? LastError { get; private set; }

    /// <summary>
    /// Instructions consumed by the most recent call.
    /// </summary>
    public long LastCallInstructions => _runtime.CallInstructions;

    /// <summary>
    /// Creates a sandboxed Lua environment with a runtime of its own.
    /// </summary>
    public LuaSandbox(string name, LuaLimits limits, ulong seed, Action<string> print, Action<string> log)
        : this(new LuaRuntime(), name, limits, seed, print, log) { }

    /// <summary>
    /// Creates a sandboxed Lua environment on <paramref name="runtime"/>, sharing <c>_G</c> with the runtime's other sandboxes.
    /// </summary>
    internal LuaSandbox(LuaRuntime runtime, string name, LuaLimits limits, ulong seed, Action<string> print, Action<string> log)
    {
        Name = name;
        Print = print;
        _runtime = runtime;
        _limits = limits;
        _log = log;

        Globals = runtime.NewEnvironment(this);
        ReplaceMathRandom(new LuaRandom(seed));
        CaptureApi();
    }

    /// <summary>
    /// Makes the globals set so far readable through <c>_G</c> by this mod's code. The host calls it once its API is installed and before the
    /// mod runs, so the mod's own plain globals never show up in <c>_G</c>.
    /// </summary>
    internal void CaptureApi()
    {
        foreach (TablePair pair in Globals.Pairs)
        {
            if (pair.Key.Type == DataType.String) _api[pair.Key.String] = pair.Value;
        }
    }

    /// <summary>
    /// The library or host API entry this mod sees under <paramref name="name"/>; nil when there is none.
    /// </summary>
    internal DynValue ApiEntry(string name) => _api.GetValueOrDefault(name, DynValue.Nil);

    /// <summary>
    /// Exposes a host callback either as a global or inside a named global table.
    /// </summary>
    public void Expose(string tableName, string funcName, Func<CallbackArguments, DynValue> fn)
    {
        if (string.IsNullOrEmpty(tableName))
        {
            Globals[funcName] = fn;
            return;
        }

        GlobalTable(tableName)[funcName] = fn;
    }

    /// <summary>
    /// Loads and executes a chunk of Lua source under the instruction budget.
    /// </summary>
    public DynValue Load(string chunkName, string code) => Faulted ? DynValue.Nil : Budgeted(() => Run(chunkName, code));

    /// <summary>
    /// Runs a chunk of Lua source on the script outside the budget (for a caller already inside a budgeted call, or the host's own prelude),
    /// with its bare locals given explicit initializers (<see cref="LuaLocalInitializer"/>). Every load of Lua source goes through here.
    /// </summary>
    internal DynValue Run(string? chunkName, string code) => Script.DoString(LuaLocalInitializer.Rewrite(code), Globals, chunkName);

    /// <summary>
    /// Evaluates a Lua snippet under the instruction budget.
    /// </summary>
    public DynValue Eval(string code) => Load("eval", code);

    /// <summary>
    /// Invokes an already-loaded Lua function under the instruction budget without compiling new bytecode.
    /// </summary>
    public DynValue Call(DynValue fn, params object[] args)
    {
        if (Faulted || fn.IsNil()) return DynValue.Nil;

        return Budgeted(() => Script.Call(fn, args));
    }

    /// <summary>
    /// Invokes a global Lua function by name under the instruction budget without compiling new bytecode.
    /// </summary>
    public DynValue CallGlobal(string funcName, params object[] args) =>
        Faulted ? DynValue.Nil : Call(Globals.Get(funcName), args);

    /// <summary>
    /// Runs <paramref name="run"/> under a fresh instruction budget, spent by this mod whoever's functions it calls: running out or crashing the
    /// interpreter (a stack overflow) faults the sandbox, a Lua error sets <see cref="LastError"/>; all return nil.
    /// </summary>
    DynValue Budgeted(Func<DynValue> run)
    {
        LastError = null;
        try
        {
            return _runtime.RunFor(this, _limits.InstructionsPerCall, run);
        }
        catch (LuaBudgetExceededException e)
        {
            Fault("budget", e);
            return DynValue.Nil;
        }
        catch (InterpreterException e)
        {
            LastError = e.DecoratedMessage ?? e.Message;
            return DynValue.Nil;
        }
        catch (Exception e)
        {
            // MoonSharp's stacks are plain arrays: endless recursion runs past their end.
            Fault(e is IndexOutOfRangeException ? "stack overflow" : "crash", e);
            return DynValue.Nil;
        }
    }

    /// <summary>
    /// Replaces math.random / math.randomseed with the deterministic xorshift64* of <paramref name="random"/>.
    /// </summary>
    void ReplaceMathRandom(LuaRandom random)
    {
        Table mathTbl = Globals.Get("math").Table;
        mathTbl["randomseed"] = (Func<CallbackArguments, DynValue>)random.Seed;
        mathTbl["random"] = (Func<CallbackArguments, DynValue>)random.Next;
    }

    /// <summary>
    /// The global table named <paramref name="tableName"/>, created when the script has no table of that name.
    /// </summary>
    Table GlobalTable(string tableName)
    {
        DynValue existing = Globals.Get(tableName);
        if (existing.Type == DataType.Table) return existing.Table;

        var tbl = new Table(Script);
        Globals[tableName] = tbl;

        return tbl;
    }

    /// <summary>
    /// Marks the sandbox as faulted for <paramref name="reason"/> and logs it.
    /// </summary>
    void Fault(string reason, Exception e)
    {
        Faulted = true;
        FaultReason = reason;
        LastError = e.Message;
        _log($"[Meitou.Lua:{Name}] faulted ({FaultReason}): {e.Message}");
    }

    #endregion

    #region Safe paths

    /// <summary>
    /// Resolves <paramref name="relativePath"/> strictly inside <paramref name="rootFolder"/>,
    /// rejecting path traversal (<c>..</c>), rooted paths, and symlinks/reparse points anywhere below the root.
    /// </summary>
    public static string? SafePath(string rootFolder, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(rootFolder) || string.IsNullOrWhiteSpace(relativePath)) return null;

        string clean = relativePath.Trim().Replace('\\', '/');
        if (!IsRelativeAndContained(clean)) return null;

        try
        {
            return ResolveInside(rootFolder, clean);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Whether the slash-separated path is relative, has no drive or colon and no <c>..</c> segment.
    /// </summary>
    static bool IsRelativeAndContained(string clean)
    {
        if (Path.IsPathRooted(clean) || clean.StartsWith('/') || clean.Contains(':', StringComparison.Ordinal)) return false;

        foreach (string seg in clean.Split('/'))
        {
            if (seg == "..") return false;
        }

        return true;
    }

    /// <summary>
    /// The full path of <paramref name="clean"/> under <paramref name="rootFolder"/>;
    /// null when it lands outside or goes through a reparse point below the root.
    /// </summary>
    static string? ResolveInside(string rootFolder, string clean)
    {
        string fullRoot = Path.GetFullPath(rootFolder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string candidate = Path.GetFullPath(Path.Combine(fullRoot, clean));
        if (!candidate.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return null;
        if (HasLinkBelow(fullRoot, candidate)) return null;

        return candidate;
    }

    /// <summary>
    /// Whether an existing entry from the first segment below <paramref name="fullRoot"/> down to <paramref name="candidate"/>
    /// is any reparse point (symlink, junction, ...). The root itself, and anything above it, may be a link.
    /// </summary>
    static bool HasLinkBelow(string fullRoot, string candidate)
    {
        string current = fullRoot;
        string below = candidate[(fullRoot.Length + 1)..];

        foreach (string seg in below.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
        {
            current = Path.Combine(current, seg);
            if (!Path.Exists(current)) return false;
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return true;
        }

        return false;
    }

    #endregion
}
