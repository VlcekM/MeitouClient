using Meitou.Data.Gameplay.Construction;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Population;
using Meitou.Simulation.Production;
using Meitou.Simulation.Replication.Transport;

namespace Meitou.Game.Ui;

/// <summary>
/// Samples the display map for one remote report. The game thread takes the result only while the same window and ground are current.
/// </summary>
sealed class ProspectMapJob : IDisposable
{
    /// <summary>
    /// Stop sampling when the window closes or the report changes.
    /// </summary>
    readonly CancellationTokenSource _stop = new();

    /// <summary>
    /// Terrain patch set at launch.
    /// </summary>
    readonly TerrainPatches _terrain = TerrainEditLayer.Shared.Current;

    /// <summary>
    /// Resource maps and origin at launch.
    /// </summary>
    readonly GroundMaps _maps = TerrainEditLayer.Shared.Maps;

    /// <summary>
    /// Only a completed result is consumed on the UI thread.
    /// </summary>
    internal Task<ProspectMap?> Sampling { get; }

    /// <summary>
    /// A patch published during sampling can affect only some rows. Discard those samples and restart against the new layer.
    /// </summary>
    internal bool GroundChanged =>
        !ReferenceEquals(_terrain, TerrainEditLayer.Shared.Current) || !ReferenceEquals(_maps, TerrainEditLayer.Shared.Maps);

    /// <summary>
    /// Captures the same terrain and rock providers used by the local game. No reads of the session or UI on the worker.
    /// </summary>
    ProspectMapJob(PopulationData data, IWalkability walk, ProspectReport report, float skill)
    {
        var token = _stop.Token;
        var nodes = data.ResourceNodes;
        var resources = new ResourceField(data.Db, data.Biomes, nodes);
        Sampling = Task.Run(() => Sample(walk, report, skill, resources, nodes, token), token);
    }

    /// <summary>
    /// Use the transport's maximum message size as the budget for the four float planes previously sent over the wire.
    /// Check the unrounded dimension before any narrowing conversion or multiplication of dimensions.
    /// </summary>
    internal static ProspectMapJob? Start(PopulationData? data, IWalkability walk, ProspectReport report)
    {
        if (data is null || report.Map is not null || report.MapScience is not { } skill) return null;
        if (!(MathF.Abs(report.Position.X) <= WorldLayout.HalfWorldSize && MathF.Abs(report.Position.Z) <= WorldLayout.HalfWorldSize))
            return null;

        float side = ProspectSampler.Side(skill);
        if (!float.IsFinite(side) || ProspectSampler.HalfExtent(skill) <= 0) return null;
        if (side * side > IConnection.MaxMessageBytes / (4 * sizeof(float))) return null;

        return new ProspectMapJob(data, walk, report, skill);
    }

    /// <summary>
    /// A problem reading local terrain must leave the server's readings usable.
    /// </summary>
    static ProspectMap? Sample(IWalkability walk, ProspectReport report, float skill, ResourceField field, IResourceNodes? nodes, CancellationToken token)
    {
        try
        {
            return ProspectSampler.Sample(walk, field, nodes, report.Position, skill, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"prospecting map failed ({ex.Message})");
            return null;
        }
    }

    /// <summary>
    /// A retired worker cannot publish into another report.
    /// </summary>
    public void Dispose()
    {
        _stop.Cancel();
        _stop.Dispose();
    }
}
