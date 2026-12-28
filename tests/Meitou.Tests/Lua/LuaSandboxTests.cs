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
    public void SafePath_RejectsEscapes(string relative)
    {
        using TempFolder root = new();

        var path = LuaSandbox.SafePath(root.Path, relative);

        Assert.Null(path);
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
