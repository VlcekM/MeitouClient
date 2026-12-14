using Meitou.Data.Textures;
using Meitou.Game.Ui;
using Meitou.Simulation.Replication.Hub;
using Microsoft.AspNetCore.Http;

namespace Meitou.Game.Administration;

/// <summary>
/// The installed world map and one marker for each locatable player on the dedicated server.
/// </summary>
sealed class AdminMap(string? path)
{
    /// <summary>
    /// Encode the installed texture once, off the frame thread on the first browser request.
    /// </summary>
    readonly Lazy<byte[]?> _png = new(() => Encode(path));

    /// <summary>
    /// Normalized map coordinates, using the same projection as the in-game map.
    /// </summary>
    sealed record Marker(string Name, float X, float Y, bool Camera);

    /// <summary>
    /// Last immutable set published by the frame thread.
    /// </summary>
    volatile Marker[] _markers = [];

    /// <summary>
    /// Earliest time to sample the hub again.
    /// </summary>
    long _next;

    /// <summary>
    /// Sample at most four times a second (the page asks twice a second) after the first map request.
    /// </summary>
    internal void Update(ReplicationHub hub)
    {
        if (!_png.IsValueCreated || Environment.TickCount64 < _next) return;

        _next = Environment.TickCount64 + 250;
        var markers = new List<Marker>();
        foreach (var (name, position, camera) in hub.PlayerLocations())
        {
            var point = WorldMap.MapPoint(position);
            if (!float.IsFinite(point.X) || !float.IsFinite(point.Y)) continue;

            markers.Add(new Marker(name, point.X, point.Y, camera));
        }

        _markers = [.. markers];
    }

    /// <summary>
    /// Serve the latest points without touching the live world.
    /// </summary>
    internal IResult Locations() => Results.Json(_markers);

    /// <summary>
    /// Serve the local game texture only to authenticated operators.
    /// </summary>
    internal IResult Image() => _png.Value is { } bytes ? Results.Bytes(bytes, "image/png") : Results.NotFound();

    /// <summary>
    /// Use a mip near 2048 pixels when available so the browser can zoom into the map.
    /// </summary>
    static byte[]? Encode(string? file)
    {
        if (file is null) return null;

        var texture = DdsReader.ReadFile(file);
        int level = 0;
        while (level + 1 < texture.MipCount && texture.Surface(0, level).Width > 2048) level++;

        var image = DdsDecoder.Decode(texture, level: level);
        using var buffer = new MemoryStream();
        PngWriter.Write(buffer, image.Width, image.Height, image.Pixels);

        return buffer.ToArray();
    }
}
