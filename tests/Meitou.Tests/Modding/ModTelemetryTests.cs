using System.Text.Json;
using Meitou.Content;
using Meitou.Data;
using Meitou.Modding;
using Meitou.Tests.Simulation;
using Xunit;

namespace Meitou.Tests.Modding;

public sealed class ModTelemetryTests
{
    static LoadedMod FakeMod(string id) => new(
        new ModInfo(id, Path.GetTempPath(), default(ModSource)),
        new CodeModManifest(id, ModApi.Version, [], "Test.Mod", null, null));

    [Fact]
    public void TelemetryRegistry_SerializesSafeProviders_IsolatesExceptions_AndEnforcesByteCaps()
    {
        var reg = new ModRegistry();
        var pop = SyntheticTown.Data(SyntheticTown.Database());
        var modA = FakeMod("pza.narkos");
        var modB = FakeMod("pza.broken");

        var ctxA = new ModContext(modA, reg, new GameDatabase(), pop, () => null);
        ctxA.AddTelemetryProvider("status", () => new { online = 12, bbsPosts = 4 });
        ctxA.AddTelemetryProvider("oversized", () => new { blob = new string('x', 2000) });
        ctxA.Open = false;
        reg.Commit(modA.Manifest.Id, ctxA.Pending);

        var ctxB = new ModContext(modB, reg, new GameDatabase(), pop, () => null);
        ctxB.AddTelemetryProvider("boom", () => throw new InvalidOperationException("simulated fault"));
        ctxB.Open = false;
        reg.Commit(modB.Manifest.Id, ctxB.Pending);

        string json = reg.Telemetry.CollectJson(maxBytesPerProvider: 512, maxTotalBytes: 4096);
        using var doc = JsonDocument.Parse(json);
        Assert.True(doc.RootElement.TryGetProperty("pza.narkos:status", out var st));
        Assert.Equal(12, st.GetProperty("online").GetInt32());
        Assert.Equal(4, st.GetProperty("bbsPosts").GetInt32());
        Assert.False(doc.RootElement.TryGetProperty("pza.narkos:oversized", out _));
        Assert.False(doc.RootElement.TryGetProperty("pza.broken:boom", out _));
    }
}
