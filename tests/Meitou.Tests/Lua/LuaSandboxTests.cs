using Meitou.Lua;
using MoonSharp.Interpreter;

namespace Meitou.Tests.Lua;

/// <summary>
/// Tests for the <see cref="LuaSandbox"/>: reachable globals, faults, SafePath, errors, budget, Expose and seeded random.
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
    /// Eight <c>math.random()</c> draws from a sandbox seeded with <paramref name="seed"/>, joined with commas.
    /// </summary>
    /// <param name="seed">Seed of the sandbox's random generator.</param>
    /// <returns>The draws as one string.</returns>
    static string Draws(ulong seed) =>
        NewSandbox(seed).Eval("local t = {} for i = 1, 8 do t[i] = math.random() end return table.concat(t, ',')").String;

    /// <summary>
    /// File, process and debug globals are not reachable from a mod's script.
    /// </summary>
    /// <param name="name">The global that must be nil.</param>
    [Theory]
    [InlineData("io")]
    [InlineData("os")]
    [InlineData("debug")]
    [InlineData("dofile")]
    [InlineData("loadfile")]
    public void Sandbox_HidesFileAndProcessGlobals(string name)
    {
        var box = NewSandbox();

        var type = box.Eval("return type(" + name + ")");

        Assert.Equal("nil", type.String);
    }

    /// <summary>
    /// The <c>package</c> members that load from disk are unreachable: absent, or <c>package</c> itself absent.
    /// </summary>
    /// <param name="member">The <c>package</c> member that must not exist.</param>
    [Theory]
    [InlineData("loadlib")]
    [InlineData("path")]
    [InlineData("cpath")]
    [InlineData("searchers")]
    public void Sandbox_HidesPackageLoaders(string member)
    {
        var box = NewSandbox();

        var unreachable = box.Eval("return type(package) ~= 'table' or type(package." + member + ") == 'nil'");

        Assert.True(unreachable.Boolean);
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

    /// <summary>
    /// A path that climbs out of the mod folder, is rooted, names a drive, or is empty resolves to nothing.
    /// </summary>
    /// <param name="relative">The path a mod asked for.</param>
    [Theory]
    [InlineData("scripts/../../secret.txt")]
    [InlineData("scripts/../ok.txt")]
    [InlineData("scripts\\..\\..\\secret.txt")]
    [InlineData("/etc/passwd")]
    [InlineData("C:/Windows/win.ini")]
    [InlineData("D:secret.txt")]
    [InlineData("")]
    [InlineData("   ")]
    public void SafePath_RejectsEscapes(string relative)
    {
        using TempFolder root = new();

        var path = LuaSandbox.SafePath(root.Path, relative);

        Assert.Null(path);
    }

    /// <summary>
    /// A nested path with either slash, or padded with spaces, resolves to its full path under the mod folder.
    /// </summary>
    [Fact]
    public void SafePath_ResolvesNestedPathInsideRoot()
    {
        using TempFolder root = new();
        var fullRoot = Path.GetFullPath(root.Path);

        var nested = LuaSandbox.SafePath(root.Path, @"scripts\init/main.lua");
        var padded = LuaSandbox.SafePath(root.Path, "  config.txt ");

        Assert.Equal(Path.Combine(fullRoot, "scripts", "init", "main.lua"), nested);
        Assert.Equal(Path.Combine(fullRoot, "config.txt"), padded);
    }

    /// <summary>
    /// A file in the mod folder that is a symlink to a file outside it resolves to nothing.
    /// </summary>
    [Fact]
    public void SafePath_RejectsSymlinkedFileOutsideRoot()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Creating symlinks needs elevation on Windows.");

        using TempFolder root = new();
        using TempFolder outside = new();
        var secret = Path.Combine(outside.Path, "secret.txt");
        File.WriteAllText(secret, "secret");
        File.CreateSymbolicLink(Path.Combine(root.Path, "link.txt"), secret);

        var path = LuaSandbox.SafePath(root.Path, "link.txt");

        Assert.Null(path);
    }

    /// <summary>
    /// A file reached through a symlinked folder that points outside the mod folder resolves to nothing.
    /// </summary>
    [Fact]
    public void SafePath_RejectsFileThroughSymlinkedFolder()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Creating symlinks needs elevation on Windows.");

        using TempFolder root = new();
        using TempFolder outside = new();
        File.WriteAllText(Path.Combine(outside.Path, "secret.txt"), "secret");
        Directory.CreateSymbolicLink(Path.Combine(root.Path, "linkdir"), outside.Path);

        var path = LuaSandbox.SafePath(root.Path, "linkdir/secret.txt");

        Assert.Null(path);
    }

    /// <summary>
    /// A Lua error sets <see cref="LuaSandbox.LastError"/> and returns nil without faulting; the next successful call clears it.
    /// </summary>
    [Fact]
    public void LuaError_SetsLastError_WithoutFaulting()
    {
        var box = NewSandbox();

        var failed = box.Eval("error('boom')");

        Assert.True(failed.IsNil());
        Assert.Contains("boom", box.LastError);
        Assert.False(box.Faulted);

        var sum = box.Eval("return 1 + 1");

        Assert.Equal(2, sum.Number);
        Assert.Null(box.LastError);
    }

    /// <summary>
    /// Every call starts a fresh instruction budget, so many calls that each fit the budget never fault the sandbox.
    /// </summary>
    [Fact]
    public void Budget_ResetsEveryCall()
    {
        var box = NewSandbox(budget: 5000);
        box.Load("step", "function step() for i = 1, 200 do end end");

        for (var i = 0; i < 100; i++) box.CallGlobal("step");

        Assert.False(box.Faulted);
    }

    /// <summary>
    /// A callback exposed as a global or into a table is callable from Lua; an existing table keeps its members and a missing one is created.
    /// </summary>
    [Fact]
    public void Expose_AddsGlobalAndTableFunctions_KeepingTableMembers()
    {
        var box = NewSandbox();
        box.Load("t", "Mod = { keep = 7 }");

        box.Expose("", "twice", a => DynValue.NewNumber(a[0].Number * 2));
        box.Expose("Mod", "add", a => DynValue.NewNumber(a[0].Number + a[1].Number));
        box.Expose("Fresh", "one", _ => DynValue.NewNumber(1));

        var total = box.Eval("return twice(4) + Mod.add(1, 2) + Mod.keep + Fresh.one()");

        Assert.Equal(19, total.Number);
    }

    /// <summary>
    /// The same seed gives the same sequence, including seed 0 (which selects a fixed state), and different seeds give different ones.
    /// </summary>
    [Fact]
    public void MathRandom_SameSeedRepeats_DifferentSeedsDiffer()
    {
        Assert.Equal(Draws(7), Draws(7));
        Assert.NotEqual(Draws(7), Draws(8));
        Assert.Equal(Draws(0), Draws(0));
    }

    /// <summary>
    /// Over 1000 draws every form of <c>math.random</c> stays in its range, and <c>random(-3, 3)</c> reaches both ends. The sequence is
    /// deterministic for the default seed 42, so the run that sees -3 and 3 once always does.
    /// </summary>
    [Fact]
    public void MathRandom_StaysInRange()
    {
        var box = NewSandbox();

        var result = box.Eval("""
            local sawLow, sawHigh = false, false
            for i = 1, 1000 do
              local u = math.random()
              if u < 0 or u >= 1 then return false end

              local d = math.random(6)
              if d ~= math.floor(d) or d < 1 or d > 6 then return false end

              local r = math.random(-3, 3)
              if r ~= math.floor(r) or r < -3 or r > 3 then return false end
              if r == -3 then sawLow = true end
              if r == 3 then sawHigh = true end
            end
            return sawLow and sawHigh
            """);

        Assert.True(result.Boolean);
    }

    /// <summary>
    /// An empty interval is a Lua error the sandbox reports, returning nil, and does not fault the sandbox.
    /// </summary>
    [Fact]
    public void MathRandom_EmptyRange_IsLuaErrorNotFault()
    {
        var box = NewSandbox();

        var reversed = box.Eval("return math.random(5, 1)");
        var reversedError = box.LastError;
        var zero = box.Eval("return math.random(0)");

        Assert.True(reversed.IsNil());
        Assert.Contains("interval is empty", reversedError);
        Assert.True(zero.IsNil());
        Assert.Contains("interval is empty", box.LastError);
        Assert.False(box.Faulted);
    }

    /// <summary>
    /// <c>math.randomseed</c> restarts the sequence from the given seed whatever the sandbox was constructed with.
    /// </summary>
    [Fact]
    public void MathRandomSeed_RestartsSequence()
    {
        var first = NewSandbox(1).Eval("math.randomseed(99) return math.random()");
        var second = NewSandbox(2).Eval("math.randomseed(99) return math.random()");

        Assert.Equal(first.Number, second.Number);
    }

    /// <summary>
    /// A fresh folder under the temp directory that is deleted, with its contents, when disposed.
    /// </summary>
    sealed class TempFolder : IDisposable
    {
        /// <summary>
        /// The full path of the folder.
        /// </summary>
        public string Path { get; } =
            System.IO.Path.Combine(System.IO.Path.GetTempPath(), "meitou_lua_sandbox_" + Guid.NewGuid().ToString("N")[..8]);

        /// <summary>
        /// Creates the folder.
        /// </summary>
        public TempFolder() => Directory.CreateDirectory(Path);

        /// <summary>
        /// Deletes the folder and everything in it.
        /// </summary>
        public void Dispose() => Directory.Delete(Path, true);
    }
}
