using System.Numerics;
using Meitou.Data.World;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// The gate-code pass's connection tests (<see cref="GateCodeFlood.Connected"/>) remembered from one labelling to the next
/// (docs/game/pathfinding.md "Gate codes"). After resolving both endpoints against the current world, a pass can reuse an answer while
/// the meshes and border links that could affect the search or probe stay the same. The memo retains no meshes. One labelling at a time
/// (<see cref="NavSystem.LabelGates"/>).
/// </summary>
internal sealed class GateConnectionMemo
{
    /// <summary>
    /// The ordered search inputs. Each stamp identifies the resolved face's zone and revision across slot renumbering. Points alone
    /// cannot detect a new overlapping surface in another zone winning the ray, and the search uses both points even on the same faces.
    /// </summary>
    internal readonly record struct Connection(Vector3 From, Vector3 To, long FromStamp, long ToStamp, int FromPolygon, int ToPolygon);

    /// <summary>
    /// One remembered test, the zones its search read with their stamps and the last pass that asked for it.
    /// </summary>
    sealed class Known(bool connected, (ZoneCoordinate Zone, long Stamp)[] read, bool searched, int pass)
    {
        /// <summary>
        /// Whether the two points connected.
        /// </summary>
        public readonly bool Connected = connected;

        /// <summary>
        /// The zones the search read, each with its stamp then.
        /// </summary>
        public readonly (ZoneCoordinate Zone, long Stamp)[] Read = read;

        /// <summary>
        /// A* records individual meshes across reached borders. Pocket results keep whole zones with all their border links.
        /// </summary>
        public readonly bool MeshOnly = searched;

        /// <summary>
        /// The last pass that asked for the test (<see cref="_pass"/>).
        /// </summary>
        public int Pass = pass;
    }

    /// <summary>
    /// The remembered tests by ordered endpoints and their resolved faces.
    /// </summary>
    readonly Dictionary<Connection, Known> _known = [];

    /// <summary>
    /// The tests no pass asked for since the last <see cref="End"/> (a scratch list).
    /// </summary>
    readonly List<Connection> _unasked = [];

    /// <summary>
    /// The footprint radius the remembered tests were searched with.
    /// </summary>
    float _footprint;

    /// <summary>
    /// The number of the pass running, or of the last one.
    /// </summary>
    int _pass;

    /// <summary>
    /// The zones the search under way reads (a scratch set the search fills between a miss of <see cref="TryGet"/> and <see cref="Put"/>).
    /// </summary>
    public HashSet<ZoneCoordinate> Reading { get; } = [];

    /// <summary>
    /// How many tests the running or last pass asked for.
    /// </summary>
    public int Asked { get; private set; }

    /// <summary>
    /// How many of the <see cref="Asked"/> tests ran A*.
    /// </summary>
    public int Searched { get; private set; }

    /// <summary>
    /// How many A* searches hit their iteration limit.
    /// </summary>
    public int Capped { get; private set; }

    /// <summary>
    /// How many misses were answered by a bounded probe or an earlier exhaustive search in this pass.
    /// </summary>
    public int PocketAnswers { get; private set; }

    /// <summary>
    /// Starts a pass whose searches keep <paramref name="footprint"/> clear: tests searched with another radius are forgotten.
    /// </summary>
    public void Begin(float footprint)
    {
        if (footprint != _footprint) _known.Clear();

        _footprint = footprint;
        _pass++;
        Asked = 0;
        Searched = 0;
        Capped = 0;
        PocketAnswers = 0;
    }

    /// <summary>
    /// The remembered answer for <paramref name="key"/> when all its dependencies still have the same stamps in <paramref name="world"/>.
    /// </summary>
    public bool TryGet(NavWorld world, in Connection key, out bool connected)
    {
        Asked++;
        connected = false;
        if (!_known.TryGetValue(key, out var known) || !Holds(world, known)) return false;

        known.Pass = _pass;
        connected = known.Connected;
        return true;
    }

    /// <summary>
    /// Remembers the answer just searched for on <paramref name="world"/>, with the zones of <see cref="Reading"/> and their stamps there.
    /// </summary>
    public void Put(NavWorld world, in Connection key, bool connected, bool searched)
    {
        if (searched)
        {
            Searched++;

            // Gate searches have no deadline. The only other failure is exhausting the open list.
            if (!connected && !NavQuery.LastSearchExhaustive) Capped++;
        }
        else PocketAnswers++;

        var read = new (ZoneCoordinate, long)[Reading.Count];
        int i = 0;
        foreach (var zone in Reading)
            read[i++] = (zone, world.StampOf(zone, meshOnly: searched));

        _known[key] = new Known(connected, read, searched, _pass);
    }

    /// <summary>
    /// Ends a pass: the tests it did not ask for (their gates are gone) are forgotten.
    /// </summary>
    public void End()
    {
        _unasked.Clear();
        foreach (var (key, known) in _known)
            if (known.Pass != _pass) _unasked.Add(key);

        foreach (var key in _unasked) _known.Remove(key);
    }

    /// <summary>
    /// Whether every zone <paramref name="known"/>'s search read has the same stamp in <paramref name="world"/>.
    /// </summary>
    static bool Holds(NavWorld world, Known known)
    {
        foreach (var (zone, stamp) in known.Read)
            if (world.StampOf(zone, known.MeshOnly) != stamp) return false;

        return true;
    }
}
