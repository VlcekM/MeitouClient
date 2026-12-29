using Meitou.Content;
using Meitou.Data;
using Meitou.Modding;
using Meitou.Tests.Simulation;
using Xunit;

namespace Meitou.Tests.Modding;

public sealed class ModKenshiDataDirTests
{
    [Fact]
    public void ModContext_ExposesKenshiDataDir_WhenSupplied_AndNullOtherwise()
    {
        var reg = new ModRegistry();
        var pop = SyntheticTown.Data(SyntheticTown.Database());
        var mod = new LoadedMod(
            new ModInfo("pza.narkos", Path.GetTempPath(), default(ModSource)),
            new CodeModManifest("pza.narkos", ModApi.Version, [], "Test.Mod", null, null));
        string expected = Path.Combine(Path.GetTempPath(), "kenshi-data");

        var withDir = new ModContext(mod, reg, new GameDatabase(), pop, () => null, kenshiDataDir: expected);
        Assert.Equal(expected, withDir.KenshiDataDir);

        var withoutDir = new ModContext(mod, reg, new GameDatabase(), pop, () => null);
        Assert.Null(withoutDir.KenshiDataDir);
    }
}
