namespace Meitou.Simulation.Population;

/// <summary>
/// A background spawn job. On failure publish an empty result with the original load id so the tick thread can finish or discard it normally.
/// </summary>
internal sealed record PopulationBuild(Action Build, Action Recover)
{
    /// <summary>
    /// Keeps exceptions from escaping the population thread and reports the failed build.
    /// </summary>
    public void Run()
    {
        try
        {
            Build();
        }
        catch (Exception e)
        {
            Recover();
            try
            {
                Console.Error.WriteLine($"Population build failed: {e}");
            }
            catch (Exception)
            {
                // A broken log stream or a mod exception's formatter must not bring down the worker either.
            }
        }
    }
}
