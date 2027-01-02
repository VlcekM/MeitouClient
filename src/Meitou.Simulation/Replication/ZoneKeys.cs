using Meitou.Data.World;

namespace Meitou.Simulation.Replication;

/// <summary>
/// The key a zone has on the wire: its X in the high 16 bits and its Y in the low 16 (both as signed 16-bit numbers, so a position beyond the world's
/// edge keeps its own zone). One packing for the server's zone streams, the hub's views and the replica.
/// </summary>
public static class ZoneKeys
{
    /// <summary>
    /// Distance in zones from the centre of a character view to its edge.
    /// </summary>
    const int Radius = 1;

    /// <summary>
    /// Number of keys in the character view, including the centre.
    /// </summary>
    internal const int NeighbourCount = (Radius * 2 + 1) * (Radius * 2 + 1);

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
        foreach (int key in Neighbours(centre)) yield return key;
    }

    /// <summary>
    /// The character view in wire order without allocating an iterator for every client.
    /// </summary>
    internal static Neighbourhood Neighbours(int centre) => new(ZoneOf(centre), Radius);

    /// <summary>
    /// Building streams use a separate key so their outer ring never brings characters or other spatial members with it.
    /// Flip bit 14 of X, outside the playable map even for negative coordinates near its edge.
    /// </summary>
    internal static int BuildingStream(int key) => key ^ 0x40000000;

    /// <summary>
    /// Whether <paramref name="key"/> is a separate building stream key (<see cref="BuildingStream"/>).
    /// </summary>
    internal static bool IsBuilding(int key) => (key & 0x40000000) != 0;

    /// <summary>
    /// The building stream containing a site.
    /// </summary>
    internal static int BuildingStreamAt(System.Numerics.Vector3 position) => BuildingStream(KeyAt(position.X, position.Z));

    /// <summary>
    /// The 5 by 5 building streams around the camera and the regular coverage of distant squads.
    /// </summary>
    internal static void CollectBuildings(HashSet<int> streams, int? camera, IReadOnlyList<int> own)
    {
        streams.Clear();
        if (camera is { } centre)
        {
            foreach (int key in new Neighbourhood(ZoneOf(centre), 2)) streams.Add(BuildingStream(key));
        }

        for (int i = 0; i < own.Count; i++) streams.Add(BuildingStream(own[i]));
    }

    /// <summary>
    /// The inclusive square of zones extending the given number of zones each way from the centre.
    /// </summary>
    internal struct Neighbourhood
    {
        /// <summary>
        /// Last column in the view.
        /// </summary>
        readonly int _right;

        /// <summary>
        /// First row of every column.
        /// </summary>
        readonly int _top;

        /// <summary>
        /// Last row of every column.
        /// </summary>
        readonly int _bottom;

        /// <summary>
        /// Current column, starting at the left edge.
        /// </summary>
        int _x;

        /// <summary>
        /// Current row, starting one before the first.
        /// </summary>
        int _y;

        /// <summary>
        /// Starts just before the first key.
        /// </summary>
        internal Neighbourhood(ZoneCoordinate zone, int radius)
        {
            _x = zone.X - radius;
            _right = zone.X + radius;
            _top = zone.Y - radius;
            _bottom = zone.Y + radius;
            _y = _top - 1;
        }

        /// <summary>
        /// The current key in X-major order.
        /// </summary>
        public readonly int Current => KeyOf(new ZoneCoordinate(_x, _y));

        /// <summary>
        /// A copy for one traversal.
        /// </summary>
        public readonly Neighbourhood GetEnumerator() => this;

        /// <summary>
        /// Advances down the column, then across to the next one.
        /// </summary>
        public bool MoveNext()
        {
            if (++_y <= _bottom) return true;

            _y = _top;
            return ++_x <= _right;
        }
    }
}
