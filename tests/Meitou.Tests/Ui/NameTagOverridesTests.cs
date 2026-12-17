using System.Diagnostics;
using System.Numerics;
using Meitou.Game.Ui;
using Meitou.Simulation;

namespace Meitou.Tests.Ui;

/// <summary>
/// Overhead character name-tag overrides (<see cref="UiRegistration.AddNameTagOverrides"/>): multi-mod stacking, visibility control for player and
/// non-player characters, validation and fault isolation, disposal, and zero-allocation hot-path performance.
/// </summary>
public sealed class NameTagOverridesTests(ITestOutputHelper output)
{
    sealed class Ext(string id, Action<UiRegistration> register) : IUiExtension
    {
        public string Id => id;

        public void Register(UiRegistration registration) => register(registration);
    }

    static CharacterSnapshot Sample(string name, bool isPlayer) =>
        new(new CharacterId(0, 0), null, Vector3.Zero, 0, []) { Name = name, Faction = isPlayer ? 0 : 1, IsPlayer = isPlayer };

    [Fact]
    public void Sources_stack_in_registration_order_and_control_visibility_and_style()
    {
        var host = new UiHost();
        using var a = host.Register(new Ext("mod-a", r => r.AddNameTagOverrides(ctx =>
            !ctx.Character.IsPlayer ? new UiNameTagOverride { Visible = true, Subtitle = "[Slave]" } : null)));
        using var b = host.Register(new Ext("mod-b", r => r.AddNameTagOverrides(ctx =>
            ctx.Visible && !ctx.Character.IsPlayer ? new UiNameTagOverride { TextColour = new Vector4(0.9f, 0.7f, 0.2f, 1) } : null)));

        Assert.True(host.HasNameTagOverrides);

        var npc = Sample("Worker", isPlayer: false);
        var ctx = new UiNameTagContext(npc, DefaultVisible: false, Own: false, ShowNames: true, Visible: false, null, null, null, null);
        var over = host.NameTagOverride(in ctx);

        Assert.NotNull(over);
        Assert.True(over.Value.Visible);
        Assert.Equal("[Slave]", over.Value.Subtitle);
        Assert.Equal(new Vector4(0.9f, 0.7f, 0.2f, 1), over.Value.TextColour);

        // Hiding a player character's tag.
        using var hide = host.Register(new Ext("mod-hide", r => r.AddNameTagOverrides(c =>
            c.Character.IsPlayer ? new UiNameTagOverride { Visible = false } : null)));
        var player = Sample("Settler", isPlayer: true);
        var pCtx = new UiNameTagContext(player, DefaultVisible: true, Own: true, ShowNames: true, Visible: true, null, null, null, null);
        var pOver = host.NameTagOverride(in pCtx);
        Assert.NotNull(pOver);
        Assert.False(pOver.Value.Visible);

        // Disposing removes only that extension.
        hide.Dispose();
        Assert.Null(host.NameTagOverride(in pCtx));
        Assert.True(host.HasNameTagOverrides);
    }

    [Fact]
    public void Throwing_or_invalid_source_is_reported_once_and_dropped()
    {
        var host = new UiHost();
        var diagnostics = new List<UiDiagnostic>();
        host.Diagnostic += diagnostics.Add;

        using var badThrow = host.Register(new Ext("bad-throw", r => r.AddNameTagOverrides(_ => throw new InvalidOperationException("boom"))));
        using var badBlank = host.Register(new Ext("bad-blank", r => r.AddNameTagOverrides(_ => new UiNameTagOverride { Caption = "   " })));
        var nanColour = new UiNameTagOverride { TextColour = new Vector4(float.NaN, 0, 0, 1) };
        using var badColour = host.Register(new Ext("bad-colour", r => r.AddNameTagOverrides(_ => nanColour)));
        using var good = host.Register(new Ext("good", r => r.AddNameTagOverrides(_ => new UiNameTagOverride { Visible = true })));

        var ctx = new UiNameTagContext(Sample("Scout", isPlayer: false), false, false, true, false, null, null, null, null);
        var first = host.NameTagOverride(in ctx);
        var second = host.NameTagOverride(in ctx);

        Assert.Equal(true, first?.Visible);
        Assert.Equal(true, second?.Visible);
        Assert.Equal(3, diagnostics.Count);
        Assert.All(diagnostics, d => Assert.Equal("name tag overrides (dropped)", d.Operation));
    }

    [Fact]
    public void Unused_and_active_hot_path_allocate_zero_bytes_per_character()
    {
        var host = new UiHost();
        var npc = Sample("Townsperson", isPlayer: false);
        var ctx = new UiNameTagContext(npc, false, false, true, false, null, null, null, null);

        // Warm up JIT before measuring.
        _ = host.HasNameTagOverrides;
        _ = host.NameTagOverride(in ctx);

        long beforeUnused = GC.GetAllocatedBytesForCurrentThread();
        long t0 = Stopwatch.GetTimestamp();
        for (int i = 0; i < 1600; i++)
        {
            if (host.HasNameTagOverrides) _ = host.NameTagOverride(in ctx);
        }
        double usUnused = Stopwatch.GetElapsedTime(t0).TotalMicroseconds;
        long allocUnused = GC.GetAllocatedBytesForCurrentThread() - beforeUnused;
        Assert.Equal(0, allocUnused);

        using var ext = host.Register(new Ext("perf", r => r.AddNameTagOverrides(c =>
            c.Character.IsPlayer ? null : new UiNameTagOverride { Visible = true })));
        _ = host.NameTagOverride(in ctx);   // warm up delegate

        long beforeActive = GC.GetAllocatedBytesForCurrentThread();
        long t1 = Stopwatch.GetTimestamp();
        for (int i = 0; i < 1600; i++)
        {
            _ = host.NameTagOverride(in ctx);
        }
        double usActive = Stopwatch.GetElapsedTime(t1).TotalMicroseconds;
        long allocActive = GC.GetAllocatedBytesForCurrentThread() - beforeActive;
        Assert.Equal(0, allocActive);

        output.WriteLine($"1600 characters: unused={usUnused:F1} us ({allocUnused} B), active={usActive:F1} us ({allocActive} B)");
    }
}
