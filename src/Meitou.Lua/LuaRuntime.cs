using System.Reflection;
using System.Runtime.CompilerServices;
using MoonSharp.Interpreter;
using MoonSharp.Interpreter.Debugging;

namespace Meitou.Lua;

/// <summary>
/// The MoonSharp script the Lua mods share, as KenshiLua's mods share one Lua state: each mod's code runs in an environment of its own
/// (<see cref="LuaSandbox"/>) and <c>_G</c> is the one real global table, so a table or function set on it works in every mod.
/// </summary>
internal sealed class LuaRuntime
{
    #region Environments

    /// <summary>
    /// The libraries every environment gets its own copy of: no io, os or debug. The Basic module still registers a bare <c>package</c> table
    /// with only <c>loaded</c>.
    /// </summary>
    const CoreModules OwnLibraries =
        CoreModules.Basic
        | CoreModules.GlobalConsts
        | CoreModules.TableIterators
        | CoreModules.Metatables
        | CoreModules.Table
        | CoreModules.ErrorHandling
        | CoreModules.Math
        | CoreModules.Coroutine
        | CoreModules.Bit32;

    /// <summary>
    /// The <c>string</c> table of every environment: method calls on a string (<c>s:trim()</c>) go to one table for the whole script.
    /// </summary>
    readonly DynValue _strings;

    /// <summary>
    /// The sandbox each environment belongs to.
    /// </summary>
    readonly ConditionalWeakTable<Table, LuaSandbox> _owners = [];

    /// <summary>
    /// The MoonSharp script. Its global table is the shared <c>_G</c> and holds only what mods set on it.
    /// </summary>
    internal Script Script { get; }

    /// <summary>
    /// Creates a script with an empty shared <c>_G</c>.
    /// </summary>
    internal LuaRuntime()
    {
        Script = new Script(CoreModules.None);
        Script.Options.DebugPrint = line => Running?.Print(line);
        _strings = new Table(Script).RegisterCoreModules(CoreModules.String).Get("string");

        Script.Globals["_G"] = Script.Globals;
        Script.Globals.MetaTable = new Table(Script) { ["__index"] = DynValue.NewCallback(ReadApi) };

        AttachBudget();
    }

    /// <summary>
    /// A new environment for <paramref name="owner"/> with the libraries in it, <c>_G</c> naming the shared table. A name it lacks is looked up
    /// there.
    /// </summary>
    internal Table NewEnvironment(LuaSandbox owner)
    {
        Table env = new Table(Script).RegisterCoreModules(OwnLibraries);
        env["string"] = _strings;
        env["_G"] = Script.Globals;
        env.MetaTable = new Table(Script) { ["__index"] = Script.Globals };
        _owners.Add(env, owner);

        return env;
    }

    /// <summary>
    /// <c>_G[name]</c> for a name nobody set: the library or API entry of the mod whose code asks (the running mod when that code has no
    /// environment of its own), so <c>_G.settings</c> is each mod's own.
    /// </summary>
    DynValue ReadApi(ScriptExecutionContext context, CallbackArguments a)
    {
        if (a.Count < 2 || a[1].Type != DataType.String) return DynValue.Nil;

        LuaSandbox? asking = Running;
        if (context.CurrentGlobalEnv is { } env && _owners.TryGetValue(env, out LuaSandbox? owner)) asking = owner;

        return asking?.ApiEntry(a[1].String) ?? DynValue.Nil;
    }

    #endregion

    #region Calls

    /// <summary>
    /// Counts instructions and aborts a call that goes over its budget.
    /// </summary>
    readonly BudgetDebugger _budget = new();

    /// <summary>
    /// The sandbox the host is calling; null between calls. Another mod's function it calls still runs for it.
    /// </summary>
    internal LuaSandbox? Running { get; private set; }

    /// <summary>
    /// Instructions run by the most recent call.
    /// </summary>
    internal long CallInstructions => _budget.CallInstructions;

    /// <summary>
    /// Attaches the instruction counter to the processor only: a script that knows its debugger writes out the byte code of every loaded chunk
    /// as text at each load.
    /// </summary>
    void AttachBudget()
    {
        Script.AttachDebugger(_budget);
        ScriptDebugger.SetValue(Script, null);
    }

    /// <summary>
    /// Runs <paramref name="run"/> for <paramref name="caller"/> with <paramref name="instructions"/> to spend. Whatever it throws goes on to the
    /// caller, with the stacks emptied for the next mod's call.
    /// </summary>
    internal DynValue RunFor(LuaSandbox caller, long instructions, Func<DynValue> run)
    {
        Running = caller;
        _budget.Begin(instructions);
        try
        {
            return run();
        }
        catch
        {
            ClearStacks();
            throw;
        }
        finally
        {
            Running = null;
        }
    }

    #endregion

    #region MoonSharp internals

    /// <summary>
    /// MoonSharp's private main processor of a script.
    /// </summary>
    static readonly FieldInfo MainProcessor = PrivateField(typeof(Script), "m_MainProcessor");

    /// <summary>
    /// The debugger a script reports its loaded chunks to.
    /// </summary>
    static readonly FieldInfo ScriptDebugger = PrivateField(typeof(Script), "m_Debugger");

    /// <summary>
    /// The processor's value and call stacks.
    /// </summary>
    static readonly FieldInfo[] Stacks =
        [PrivateField(MainProcessor.FieldType, "m_ValueStack"), PrivateField(MainProcessor.FieldType, "m_ExecutionStack")];

    /// <summary>
    /// Empties the script's stacks. MoonSharp unwinds them only for Lua errors: after a budget overrun or a stack overflow they keep the dead
    /// call's frames, and an overflowed stack would fail every later call of every mod. Only for use between calls.
    /// </summary>
    void ClearStacks()
    {
        object processor = MainProcessor.GetValue(Script)!;
        foreach (FieldInfo stack in Stacks)
        {
            stack.FieldType.GetMethod("Clear")!.Invoke(stack.GetValue(processor), null);
        }
    }

    /// <summary>
    /// A private field of a MoonSharp type; throws when the package no longer has it.
    /// </summary>
    static FieldInfo PrivateField(Type type, string name) =>
        type.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic) ?? throw new MissingFieldException(type.FullName, name);

    #endregion

    #region Instruction budget

    /// <summary>
    /// A MoonSharp debugger that only counts instructions and throws once the call's budget is spent.
    /// </summary>
    sealed class BudgetDebugger : IDebugger
    {
        /// <summary>
        /// The instructions the current call may run.
        /// </summary>
        long _budget;

        /// <summary>
        /// Instructions run by the current call.
        /// </summary>
        public long CallInstructions { get; private set; }

        /// <summary>
        /// Starts a call with <paramref name="budget"/> instructions.
        /// </summary>
        public void Begin(long budget)
        {
            _budget = budget;
            CallInstructions = 0;
        }

        /// <summary>
        /// The debugger only needs the source-code capability.
        /// </summary>
        public DebuggerCaps GetDebuggerCaps() => DebuggerCaps.CanDebugSourceCode;

        /// <summary>
        /// Not used: the debugger keeps no service.
        /// </summary>
        public void SetDebugService(DebugService debugService) { }

        /// <summary>
        /// Not used: the debugger shows no source.
        /// </summary>
        public void SetSourceCode(SourceCode sourceCode) { }

        /// <summary>
        /// Not used: the debugger shows no byte code.
        /// </summary>
        public void SetByteCode(string[] byteCode) { }

        /// <summary>
        /// Called once per VM instruction: counts it and throws past the budget; never pauses.
        /// </summary>
        public bool IsPauseRequested()
        {
            CallInstructions++;
            if (CallInstructions > _budget)
                throw new LuaBudgetExceededException($"exceeded {_budget} instructions in one call");

            return false;
        }

        /// <summary>
        /// Not used: runtime exceptions are left to the interpreter.
        /// </summary>
        public bool SignalRuntimeException(ScriptRuntimeException ex) => false;

        /// <summary>
        /// Always keeps running.
        /// </summary>
        public DebuggerAction GetAction(int ip, SourceRef sourceref) => new() { Action = DebuggerAction.ActionType.Run };

        /// <summary>
        /// Not used: nothing waits for the end of execution.
        /// </summary>
        public void SignalExecutionEnded() { }

        /// <summary>
        /// Not used: no watches.
        /// </summary>
        public void Update(WatchType watchType, IEnumerable<WatchItem> items, int stackFrameIndex) { }

        /// <summary>
        /// Not used: no watches.
        /// </summary>
        public List<DynamicExpression> GetWatchItems() => [];

        /// <summary>
        /// Not used: no breakpoints.
        /// </summary>
        public void RefreshBreakpoints(IEnumerable<SourceRef> refs) { }
    }

    #endregion
}

/// <summary>
/// Thrown when a call goes over its instruction budget. Not an <see cref="InterpreterException"/>, so a script's <c>pcall</c> can't catch it.
/// </summary>
internal sealed class LuaBudgetExceededException(string message) : Exception(message);
