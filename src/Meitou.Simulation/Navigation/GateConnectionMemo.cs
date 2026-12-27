using System.Numerics;
using Meitou.Data.World;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// The gate-code pass's connection tests (<see cref="GateCodeFlood.Connected"/>) remembered from one labelling to the next
/// (docs/game/pathfinding.md "Gate codes"; engine choice). A test is a path search between two gate side points, and its answer depends only
/// on the zones the search read: an answer is given again while each of them has the stamp it had then (<see cref="NavWorld.StampOf"/>), which
/// is when the search would read the same meshes and links and so end the same way. Everything else of a pass (the numbering, the floods) is
/// worked out anew each time. It holds zone coordinates and stamps, no mesh. Not thread-safe: one labelling at a time
/// (<see cref="NavSystem.LabelGates"/>).
/// </summary>
internal sealed class GateConnectionMemo
{
    /// <summary>
    /// One remembered test: its answer, the zones its search read with the stamp each had (0: not loaded), and the last pass that asked for it.
    /// </summary>
    sealed class Known(bool connected, (ZoneCoordinate Zone, long Stamp)[] read, int pass)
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
        /// The last pass that asked for the test (<see cref="_pass"/>).
        /// </summary>
        public int Pass = pass;
    }

    /// <summary>
    /// The remembered tests by their two points, in the order asked.
    /// </summary>
    readonly Dictionary<(Vector3 From, Vector3 To), Known> _known = [];

    /// <summary>
    /// The tests no pass asked for since the last <see cref="End"/> (a scratch list).
    /// </summary>
    readonly List<(Vector3 From, Vector3 To)> _unasked = [];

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
    /// The remembered answer of the test between <paramref name="from"/> and <paramref name="to"/>, when every zone its search read has in
    /// <paramref name="world"/> the stamp it had then; false when the test is new or one of those zones changed, loaded or was dropped.
    /// </summary>
    public bool TryGet(NavWorld world, Vector3 from, Vector3 to, out bool connected)
    {
        Asked++;
        connected = false;
        if (!_known.TryGetValue((from, to), out var known) || !Holds(world, known)) return false;

        known.Pass = _pass;
        connected = known.Connected;
        return true;
    }

    /// <summary>
    /// Remembers the answer just searched for on <paramref name="world"/>, with the zones of <see cref="Reading"/> and their stamps there.
    /// </summary>
    public void Put(NavWorld world, Vector3 from, Vector3 to, bool connected, bool searched)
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
            read[i++] = (zone, world.StampOf(zone));

        _known[(from, to)] = new Known(connected, read, _pass);
    }

    /// <summary>
    /// Ends a pass: the tests it did not ask for (their gates are gone) are forgotten.
    /// </summary>
    public void End()
    {
        _unasked.Clear();
        foreach (var (points, known) in _known)
            if (known.Pass != _pass) _unasked.Add(points);

        foreach (var points in _unasked)
            _known.Remove(points);
    }

    /// <summary>
    /// Whether every zone <paramref name="known"/>'s search read has the same stamp in <paramref name="world"/>.
    /// </summary>
    static bool Holds(NavWorld world, Known known)
    {
        foreach (var (zone, stamp) in known.Read)
            if (world.StampOf(zone) != stamp) return false;

        return true;
    }
}
