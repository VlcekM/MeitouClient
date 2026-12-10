using System.Numerics;
using Meitou.Data.World;

namespace Meitou.Simulation.Population;

/// <summary>
/// What a server's population keeps loaded round (docs/simulation.md "Server scaling", <b>Engine</b>): the human factions' characters, by faction, so a
/// seat's camera can be tested against its own faction's, and the areas their zone boxes cover, each worked out once however many characters stand in it.
/// </summary>
sealed class ZoneAnchors
{
    /// <summary>
    /// Where each human faction's characters stand (by <see cref="Player.PlayerFaction.Index"/>), filled by <see cref="Add"/>; the lists are kept
    /// between looks and emptied by <see cref="Clear"/>.
    /// </summary>
    readonly Dictionary<int, List<Vector3>> _characters = [];

    /// <summary>
    /// The areas (<see cref="ZoneActivation.AreaAround"/>) <see cref="AskAround"/> has worked out since <see cref="BeginAsk"/>.
    /// </summary>
    readonly HashSet<(int LoX, int LoY, int HiX, int HiY)> _areas = [];

    /// <summary>
    /// The distinct areas of the last ask (<see cref="BeginAsk"/> to the next).
    /// </summary>
    public int AreaCount { get; private set; }

    /// <summary>
    /// Forgets where the characters stand, for a new look.
    /// </summary>
    public void Clear()
    {
        foreach (var list in _characters.Values) list.Clear();
    }

    /// <summary>
    /// Notes a character of the human faction <paramref name="faction"/> at <paramref name="at"/>.
    /// </summary>
    public void Add(int faction, Vector3 at)
    {
        if (!_characters.TryGetValue(faction, out var list)) _characters[faction] = list = [];

        list.Add(at);
    }

    /// <summary>
    /// Whether a character of <paramref name="faction"/> stands within <paramref name="leash"/> (XZ) of <paramref name="camera"/>.
    /// </summary>
    public bool NearOwn(int faction, Vector3 camera, float leash)
    {
        if (!_characters.TryGetValue(faction, out var list)) return false;

        float reach = leash * leash;
        var at = new Vector2(camera.X, camera.Z);
        foreach (var p in list)
        {
            if (Vector2.DistanceSquared(at, new Vector2(p.X, p.Z)) <= reach) return true;
        }

        return false;
    }

    /// <summary>
    /// Starts a round of <see cref="AskAround"/> calls: the areas worked out so far are forgotten.
    /// </summary>
    public void BeginAsk()
    {
        _areas.Clear();
        AreaCount = 0;
    }

    /// <summary>
    /// Adds the zones of the box round <paramref name="p"/> (<see cref="ZoneActivation.AddZonesAround"/>) to <paramref name="zones"/>, unless a
    /// point of this round already covered the same area.
    /// </summary>
    public void AskAround(Vector3 p, int ring, HashSet<ZoneCoordinate> zones)
    {
        var (lo, hi) = ZoneActivation.AreaAround(p);
        if (!_areas.Add((lo.X, lo.Y, hi.X, hi.Y))) return;

        AreaCount++;
        ZoneActivation.AddZones(lo, hi, ring, zones);
    }
}
