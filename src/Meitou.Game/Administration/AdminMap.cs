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
    /// Use a mip near 2048 pixels when available so the browser can zoom into the map, dimmed here once (<see cref="Dim"/>) rather than by a CSS
    /// filter the browser would apply again on every zoom step.
    /// </summary>
    static byte[]? Encode(string? file)
    {
        if (file is null) return null;

        var texture = DdsReader.ReadFile(file);
        int level = 0;
        while (level + 1 < texture.MipCount && texture.Surface(0, level).Width > 2048) level++;

        var image = DdsDecoder.Decode(texture, level: level);
        Dim(image.Pixels);
        using var buffer = new MemoryStream();
        PngWriter.Write(buffer, image.Width, image.Height, image.Pixels);

        return buffer.ToArray();
    }

    /// <summary>
    /// The page's look of the map, as CSS <c>brightness(0.76) saturate(0.8)</c> computes it in sRGB: each channel drawn a fifth of the way to the
    /// pixel's luminance (<c>saturate</c>'s Rec. 709 weights), then scaled by 0.76.
    /// </summary>
    static void Dim(byte[] rgba)
    {
        const float brightness = 0.76f;
        const float saturation = 0.8f;
        for (int i = 0; i + 3 < rgba.Length; i += 4)
        {
            float r = rgba[i];
            float g = rgba[i + 1];
            float b = rgba[i + 2];
            float grey = 0.213f * r + 0.715f * g + 0.072f * b;
            rgba[i] = Channel(grey + saturation * (r - grey), brightness);
            rgba[i + 1] = Channel(grey + saturation * (g - grey), brightness);
            rgba[i + 2] = Channel(grey + saturation * (b - grey), brightness);
        }
    }

    /// <summary>
    /// One channel scaled by <paramref name="brightness"/>, rounded and clamped to a byte.
    /// </summary>
    static byte Channel(float value, float brightness) => (byte)Math.Clamp(MathF.Round(value * brightness), 0, 255);
}
