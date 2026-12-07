using System.Numerics;
using Meitou.Simulation;
using Meitou.Simulation.Carriers;

namespace Meitou.Game.Host.WorldSync;

/// <summary>
/// The carriers cut away from view (<see cref="Modding.ModFrame.HiddenCarriers"/>, docs/modding.md "Interior view and camera"): what stands on
/// their floors is treated as what stands above a building's shown floor (<see cref="InteriorView.FloorAboveViewed"/>). Each mod holds its own set,
/// the hidden carriers are their union; a faulted mod loses its set and another world clears them all (through <see cref="InteriorView"/>'s holds).
/// </summary>
sealed class CarrierCutaway
{
    /// <summary>
    /// How far over a hidden floor's height what stands there counts as on it (units: an agent's height, so a character, a body or an item on a
    /// table; a level above is at least a headroom higher).
    /// </summary>
    const float Above = 18;

    /// <summary>
    /// How far under a hidden floor's height what stands there still counts as on it (units: the navmesh's rounding and a body sunk into the deck).
    /// </summary>
    const float Below = 2;

    /// <summary>
    /// Per-mod sets, in order of last set.
    /// </summary>
    readonly List<(string Mod, CarrierId[] Carriers)> _holds = [];

    /// <summary>
    /// The union of the mods' sets this frame (reused).
    /// </summary>
    readonly HashSet<CarrierId> _hidden = [];

    /// <summary>
    /// The published floors of the hidden carriers this frame (reused).
    /// </summary>
    readonly List<CarrierFloor> _floors = [];

    /// <summary>
    /// The player buildings carried by a hidden carrier or standing on one of its floors this frame, by id (reused): drawing and picking leave them
    /// out.
    /// </summary>
    internal HashSet<string> Sites { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Whether any carrier is cut away this frame.
    /// </summary>
    internal bool Any => _hidden.Count > 0;

    /// <summary>
    /// The carriers cut away this frame (the mods' sets together).
    /// </summary>
    internal IReadOnlySet<CarrierId> Hidden => _hidden;

    /// <summary>
    /// The carriers <paramref name="mod"/> holds cut away (empty when none).
    /// </summary>
    internal IReadOnlyCollection<CarrierId> Of(string mod)
    {
        for (int i = _holds.Count - 1; i >= 0; i--)
            if (_holds[i].Mod == mod) return _holds[i].Carriers;

        return Array.Empty<CarrierId>();
    }

    /// <summary>
    /// Sets <paramref name="mod"/>'s set in place of its last (null or empty releases it).
    /// </summary>
    internal void Set(string mod, IReadOnlyCollection<CarrierId>? carriers)
    {
        if (Same(Of(mod), carriers)) return;   // set again each frame: no copy while it stays the same

        Release(mod);
        if (carriers is { Count: > 0 }) _holds.Add((mod, [.. carriers]));
    }

    /// <summary>
    /// Whether <paramref name="held"/> and <paramref name="carriers"/> name the same carriers in the same order.
    /// </summary>
    static bool Same(IReadOnlyCollection<CarrierId> held, IReadOnlyCollection<CarrierId>? carriers)
    {
        if (carriers is null || held.Count != carriers.Count) return carriers is null && held.Count == 0;

        var array = (CarrierId[])held;
        if (carriers is IReadOnlyList<CarrierId> list)
        {
            // By index: a mod sets its set each frame, and an interface's enumerator would be made each time.
            for (int k = 0; k < list.Count; k++)
                if (array[k] != list[k]) return false;

            return true;
        }

        int i = 0;
        foreach (var c in carriers)
            if (array[i++] != c) return false;

        return true;
    }

    /// <summary>
    /// Releases <paramref name="mod"/>'s set.
    /// </summary>
    internal void Release(string mod)
    {
        for (int i = _holds.Count - 1; i >= 0; i--)
            if (_holds[i].Mod == mod) _holds.RemoveAt(i);
    }

    /// <summary>
    /// Releases every mod's set and forgets this frame's (another world).
    /// </summary>
    internal void Clear()
    {
        _holds.Clear();
        _hidden.Clear();
        _floors.Clear();
        Sites.Clear();
    }

    /// <summary>
    /// Once a frame, before the readers: the hidden carriers, their floors and the player buildings on them, from the snapshot on screen.
    /// </summary>
    internal void Update(WorldSnapshot snapshot)
    {
        _hidden.Clear();
        _floors.Clear();
        Sites.Clear();

        foreach (var (_, carriers) in _holds)
            foreach (var c in carriers) _hidden.Add(c);

        if (_hidden.Count == 0) return;

        // By index: the snapshot's lists are interfaces, whose enumerators would be made each frame.
        var floors = snapshot.CarrierFloors;
        for (int i = 0; i < floors.Count; i++)
            if (_hidden.Contains(floors[i].Carrier)) _floors.Add(floors[i]);

        var buildings = snapshot.Buildings;
        for (int i = 0; i < buildings.Count; i++)
        {
            var b = buildings[i];

            // Carried by a hidden carrier, or standing on a hidden floor without being carried (a deck a mod leaves open, a mod that carries none).
            if ((b.Carrier is { } carrier && _hidden.Contains(carrier)) || Hides(b.Position)) Sites.Add(b.Id);
        }
    }

    /// <summary>
    /// Whether <paramref name="carrier"/> is cut away this frame.
    /// </summary>
    internal bool Hides(CarrierId carrier) => _hidden.Count > 0 && _hidden.Contains(carrier);

    /// <summary>
    /// Whether the world point <paramref name="at"/> stands on a hidden carrier's floor: over one of its rectangles, from <see cref="Below"/> under
    /// its height to <see cref="Above"/> over it.
    /// </summary>
    internal bool Hides(Vector3 at)
    {
        if (_floors.Count == 0) return false;

        const float half = (Above + Below) / 2, middle = (Above - Below) / 2;
        foreach (var floor in _floors)
            if (floor.Holds(at - Vector3.Transform(new Vector3(0, middle, 0), floor.Rotation), half)) return true;

        return false;
    }
}
