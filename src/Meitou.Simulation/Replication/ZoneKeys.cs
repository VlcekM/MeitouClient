using Meitou.Data.World;

namespace Meitou.Simulation.Replication;

/// <summary>
/// The key a zone has on the wire: its X in the high 16 bits and its Y in the low 16 (both as signed 16-bit numbers, so a position beyond the world's
/// edge keeps its own zone). One packing for the server's zone streams, the hub's views and the replica.
/// </summary>
public static class ZoneKeys
{
    /// <summary>
    /// The key of <paramref name="zone"/>.
    /// </summary>
    public static int KeyOf(ZoneCoordinate zone) => unchecked((int)(((uint)(ushort)zone.X << 16) | (ushort)zone.Y));

    /// <summary>
    /// The zone <paramref name="key"/> names.
    /// </summary>
    public static ZoneCoordinate ZoneOf(int key) => new((short)(key >> 16), (short)(key & 0xFFFF));

    /// <summary>
    /// The key of the zone a position stands in (<see cref="WorldLayout.ZoneOf"/>).
    /// </summary>
    public static int KeyAt(float x, float z) => KeyOf(WorldLayout.ZoneOf(x, z));

    /// <summary>
    /// The keys of the 3 by 3 zones round <paramref name="centre"/>: what a client holds for its view.
    /// </summary>
    public static IEnumerable<int> Around(int centre)
    {
        var zone = ZoneOf(centre);

        for (int dx = -1; dx <= 1; dx++)
        {
            for (int dy = -1; dy <= 1; dy++) yield return KeyOf(new ZoneCoordinate(zone.X + dx, zone.Y + dy));
        }
    }
}
