using System.Numerics;
using Meitou.Data.World;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// The full terrain for the finely planned part of a route (<see cref="FineRoute"/>), read from the heightmap a zone at a time. A plan reads several
/// zones one after the other, so the file stays open until none was read for <see cref="OpenFor"/>. Any thread may ask, and several read at once.
/// </summary>
/// <param name="path">The heightmap's file.</param>
/// <param name="patches">The terrain patches the navmesh stands on now.</param>
/// <param name="otherwise">The terrain height where the file cannot be read.</param>
internal sealed class RouteGround(Func<string> path, Func<TerrainPatches> patches, Func<float, float, float> otherwise) : IDisposable
{
    /// <summary>
    /// Milliseconds the file stays open after a read.
    /// </summary>
    const int OpenFor = 500;

    /// <summary>
    /// Milliseconds until a heightmap file that could not be read is tried again.
    /// </summary>
    const int TryAgainAfter = 30000;

    /// <summary>
    /// Guards <see cref="_idle"/>, <see cref="_close"/> and failure state.
    /// </summary>
    readonly Lock _gate = new();

    /// <summary>
    /// Open files nobody reads from now: each reader has one of its own, so that none waits for another.
    /// </summary>
    readonly Stack<(TerrainHeightmap Map, TerrainEditLayer Layer)> _idle = [];

    /// <summary>
    /// One-shot timer that closes idle heightmap files after <see cref="OpenFor"/> ms.
    /// </summary>
    Timer? _close;

    /// <summary>
    /// Tick count (<see cref="Environment.TickCount64"/>) of the last successful read.
    /// </summary>
    long _read;

    /// <summary>
    /// Tick count (<see cref="Environment.TickCount64"/>) of the last read failure.
    /// </summary>
    long _failedAt = long.MinValue / 2;

    /// <summary>
    /// Whether the last heightmap read failed.
    /// </summary>
    bool _failed;

    /// <summary>
    /// Whether this reader has been disposed.
    /// </summary>
    bool _disposed;

    /// <summary>
    /// Files opened, for the tests.
    /// </summary>
    internal int Opened { get; private set; }

    /// <summary>
    /// Called when the file can be read again after it could not: what was planned on the rougher heights meanwhile is out of date.
    /// </summary>
    public Action? Recovered { get; init; }

    /// <summary>
    /// The terrain between two corners (world X/Z).
    /// </summary>
    public Func<float, float, float> Read(Vector2 min, Vector2 max)
    {
        var (column0, row0) = WorldLayout.ToSample(min.X, min.Y);
        var (column1, row1) = WorldLayout.ToSample(max.X, max.Y);
        (TerrainHeightmap Map, TerrainEditLayer Layer) file = default;
        bool kept = false;
        try
        {
            lock (_gate)
            {
                if (_disposed || (_failed && Environment.TickCount64 - _failedAt < TryAgainAfter)) return otherwise;

                _idle.TryPop(out file);
            }

            if (file.Map is null) file = Open();
            file.Layer.Publish(patches());
            int c0 = (int)Math.Round(column0), r0 = (int)Math.Round(row0);
            int cols = (int)Math.Round(column1 - column0) / 2 + 1, rows = (int)Math.Round(row1 - row0) / 2 + 1;
            var window = file.Map.ReadWindow(c0, r0, cols, rows, 2);
            bool again;
            lock (_gate)
            {
                (again, _failed) = (_failed, false);
                Keep(file);
                kept = true;
            }

            if (again) Recovered?.Invoke();
            return (x, z) => window.TryHeightAt(x, z, out float h) ? h : otherwise(x, z);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Whatever is wrong with it, routes are planned on the rougher heights: one that could not be planned at all loses its order.
            lock (_gate)
            {
                if (!_failed) Console.Error.WriteLine($"paths     the land's heights cannot be read, long routes are planned on rougher ones: {e.Message}");
                (_failed, _failedAt) = (true, Environment.TickCount64);
            }

            return otherwise;
        }
        finally
        {
            if (!kept) file.Map?.Dispose();
        }
    }

    /// <summary>
    /// Opens a fresh shared handle to the heightmap file with its own terrain edit layer.
    /// </summary>
    (TerrainHeightmap, TerrainEditLayer) Open()
    {
        var layer = new TerrainEditLayer();
        var map = TerrainHeightmap.OpenShared(path(), layer);
        lock (_gate) Opened++;
        if (map.Size == WorldLayout.HeightmapSize) return (map, layer);

        map.Dispose();
        throw new InvalidDataException($"it holds {map.Size} heights a side, not {WorldLayout.HeightmapSize}");
    }

    /// <summary>
    /// Leaves a file open for the next reader, for a while. The caller holds the lock.
    /// </summary>
    void Keep((TerrainHeightmap Map, TerrainEditLayer Layer) file)
    {
        if (_disposed)
        {
            file.Map.Dispose();
            return;
        }

        _idle.Push(file);
        _read = Environment.TickCount64;
        _close ??= new Timer(_ => CloseIdle());
        _close.Change(OpenFor, Timeout.Infinite);
    }

    /// <summary>
    /// Closes idle handles once no read has happened for <see cref="OpenFor"/> ms.
    /// </summary>
    void CloseIdle()
    {
        lock (_gate)
            if (Environment.TickCount64 - _read >= OpenFor - 50) Close();
    }

    /// <summary>
    /// Disposes every idle heightmap handle. The caller holds the lock.
    /// </summary>
    void Close()
    {
        while (_idle.TryPop(out var file)) file.Map.Dispose();
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            Close();
            _close?.Dispose();
        }
    }
}
