namespace Meitou.Simulation.Navigation;

/// <summary>
/// Scratch lists for the exterior triangles of one navigation worker. The finished mesh owns its own data.
/// </summary>
internal sealed class ZoneTriangleBuffer
{
    /// <summary>
    /// Discard buffers over 8 MiB when starting the next zone so an unusually dense zone does not set the working size forever.
    /// </summary>
    const int MaxBytes = 8 << 20;

    /// <summary>
    /// Vertex coordinates in XYZ order.
    /// </summary>
    public List<float> Vertices { get; } = [];

    /// <summary>
    /// Three vertex indices per triangle.
    /// </summary>
    public List<int> Indices { get; } = [];

    /// <summary>
    /// One area per triangle.
    /// </summary>
    public List<byte> Areas { get; } = [];

    /// <summary>
    /// Starts a new zone once every reader of the previous geometry has finished.
    /// </summary>
    public void Reset()
    {
        Vertices.Clear();
        Indices.Clear();
        Areas.Clear();

        long bytes = (long)Vertices.Capacity * sizeof(float) + (long)Indices.Capacity * sizeof(int) + Areas.Capacity;
        if (bytes <= MaxBytes) return;

        Vertices.Capacity = 0;
        Indices.Capacity = 0;
        Areas.Capacity = 0;
    }
}
