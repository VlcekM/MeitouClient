using Meitou.Lua;
using MoonSharp.Interpreter;

namespace Meitou.Tests.Lua;

/// <summary>
/// Tests for the <see cref="LuaSandbox"/> walls: which globals a mod can reach and what a faulted sandbox still runs.
/// </summary>
public sealed class LuaSandboxTests
{
    /// <summary>
    /// A sandbox with a fixed seed and an instruction budget per call, printing nowhere.
    /// </summary>
    /// <param name="seed">Seed of the sandbox's random generator.</param>
    /// <param name="budget">Instructions one call may run before the sandbox faults.</param>
    /// <returns>The sandbox.</returns>
    static LuaSandbox NewSandbox(ulong seed = 42, long budget = 600_000) =>
        new("test", new LuaLimits { InstructionsPerCall = budget }, seed, _ => { }, _ => { });

    /// <summary>
    /// File, process and debug globals, and the <c>package</c> members that load from disk, are not reachable from a mod's script.
    /// </summary>
    /// <param name="name">The global or package member that must be nil.</param>
    [Theory]
    [InlineData("io")]
    [InlineData("os")]
    [InlineData("debug")]
    [InlineData("package.loadlib")]
    [InlineData("package.path")]
    [InlineData("package.cpath")]
    [InlineData("package.searchers")]
    [InlineData("dofile")]
    [InlineData("loadfile")]
    public void Sandbox_HidesFileAndProcessGlobals(string name)
    {
        var box = NewSandbox();

        var type = box.Eval("return type(" + name + ")");

        Assert.Equal("nil", type.String);
    }

    /// <summary>
    /// Once a script has run out of budget, the sandbox runs no further load, eval or global call.
    /// </summary>
    [Fact]
    public void FaultedSandbox_RunsNoMoreCode()
    {
        var hits = 0;
        var box = NewSandbox(budget: 2000);
        box.Expose("", "hit", args =>
        {
            hits++;
            return DynValue.Nil;
        });

        box.Load("loop", "while true do end");
        Assert.True(box.Faulted);

        Assert.True(box.Load("again", "hit()").IsNil());
        Assert.True(box.Eval("hit()").IsNil());
        Assert.True(box.CallGlobal("hit").IsNil());
        Assert.Equal(0, hits);
    }
}
