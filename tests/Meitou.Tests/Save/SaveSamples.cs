using Meitou.Data.Gameplay;
using Meitou.Data.Save;
using Meitou.Simulation;
using Meitou.Simulation.Population;
using Meitou.Simulation.Saving;
using Meitou.Tests.Simulation;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Save;

/// <summary>
/// What the save tests share: scratch folders (they never read the user's own saves), the synthetic town's world, and a save written and read back.
/// </summary>
public static class SaveSamples
{
    public static string Temp(string name)
    {
        string path = Path.Combine(Path.GetTempPath(), "meitou-save-tests", name + "-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return path;
    }

    /// <summary>
    /// A synthetic town's world with population, player, movement and bodies; the population looks every tick unless <paramref name="settings"/> says
    /// otherwise.
    /// </summary>
    public static SimWorld NewWorld(PopulationData data, PopulationSettings? settings = null)
    {
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        var parts = StandardParts.Population | StandardParts.Player | StandardParts.Movement | StandardParts.Body;
        var systems = SyntheticTown.Standard(data, walk, parts, settings ?? new PopulationSettings { CheckEveryTicks = 1 });
        return new SimWorld(new WorldSettings { Seed = 11, Threads = 1, PublishSnapshots = false }, walk, systems.Systems);
    }

    /// <summary>
    /// Disposes each world and then its disposable systems.
    /// </summary>
    public static void Dispose(params SimWorld[] worlds)
    {
        foreach (var world in worlds)
        {
            world.Dispose();
            foreach (var s in world.Systems) (s as IDisposable)?.Dispose();
        }
    }

    /// <summary>
    /// Writes the save into a fresh folder under <paramref name="root"/> and reads it back.
    /// </summary>
    public static SaveGame RoundTrip(SaveGame save, string root)
    {
        string folder = Path.Combine(root, Guid.NewGuid().ToString("N")[..8], QuickSave.Name);
        save.Write(folder);
        return SaveGame.Load(folder);
    }
}
