using System.Numerics;

namespace Meitou.Game.Rendering.Gi;

/// <summary>
/// What stands still in the traced scene, for the sun map's cache (<see cref="TracedSunCache"/>): per still solid a key (its structure, its placement
/// and what its records give the sun's rays) with the sphere it fits in, compared with the last update's. The spheres of those that came, went or
/// changed wait in <see cref="Pending"/> until the cache marks the texels whose rays cross them. Render thread.
/// </summary>
sealed class TracedSunChanges
{
    #region State

    /// <summary>
    /// The spheres waiting past which the cache is begun again instead (<see cref="Overflow"/>).
    /// </summary>
    public const int MaxPending = 4096;

    /// <summary>
    /// The places at which this update's keys may differ from the last's before they are compared as sets: past it an insertion has shifted the
    /// list and every place after it differs.
    /// </summary>
    const int PlaceLimit = 256;

    /// <summary>
    /// The spheres (world centre, radius) of the still solids that came, went or changed since the cache last took them.
    /// </summary>
    public List<Vector4> Pending { get; } = [];

    /// <summary>
    /// Whether more changed than <see cref="MaxPending"/> since the cache last took them (it then begins again).
    /// </summary>
    public bool Overflow { get; private set; }

    /// <summary>
    /// This update's still solids and the last's: key and sphere, in the order the scene took them.
    /// </summary>
    List<(ulong Key, Vector4 Sphere)> _current = [], _last = [];

    /// <summary>
    /// The keys of one list, to compare the two as sets.
    /// </summary>
    readonly HashSet<ulong> _keys = [];

    #endregion

    #region Update

    /// <summary>
    /// A still solid of this update: its <paramref name="key"/> (<see cref="Key"/>) and the sphere it fits in, world units.
    /// </summary>
    public void Note(ulong key, Vector3 centre, float radius) => _current.Add((key, new Vector4(centre, radius)));

    /// <summary>
    /// Ends the update: the spheres of the solids that differ from the last update's into <see cref="Pending"/>.
    /// </summary>
    public void Finish()
    {
        if (!ComparePlaces()) CompareSets();
        (_current, _last) = (_last, _current);
        _current.Clear();
    }

    /// <summary>
    /// Empties <see cref="Pending"/> once the cache took it.
    /// </summary>
    public void Taken()
    {
        Pending.Clear();
        Overflow = false;
    }

    /// <summary>
    /// The lists compared place by place when few places differ (the usual case: the scene takes its solids in the same order): a key at a place
    /// that holds the same key in both lists was there before and still is, so the other places name every solid that came or went (and maybe
    /// some that only moved in the list). False when too many differ.
    /// </summary>
    bool ComparePlaces()
    {
        int common = Math.Min(_current.Count, _last.Count), differing = Math.Max(_current.Count, _last.Count) - common;
        for (int i = 0; i < common && differing <= PlaceLimit; i++)
            if (_current[i].Key != _last[i].Key) differing++;
        if (differing > PlaceLimit) return false;

        for (int i = 0; i < Math.Max(_current.Count, _last.Count); i++)
        {
            bool inCurrent = i < _current.Count, inLast = i < _last.Count;
            if (inCurrent && inLast && _current[i].Key == _last[i].Key) continue;

            if (inCurrent) Add(_current[i].Sphere);
            if (inLast) Add(_last[i].Sphere);
        }

        return true;
    }

    /// <summary>
    /// The lists compared as sets: the solids of each that the other lacks.
    /// </summary>
    void CompareSets()
    {
        AddMissing(_current, _last);
        AddMissing(_last, _current);
    }

    /// <summary>
    /// The spheres of <paramref name="from"/>'s solids that <paramref name="other"/> lacks.
    /// </summary>
    void AddMissing(List<(ulong Key, Vector4 Sphere)> from, List<(ulong Key, Vector4 Sphere)> other)
    {
        _keys.Clear();
        foreach (var (key, _) in other) _keys.Add(key);
        foreach (var (key, sphere) in from)
            if (!_keys.Contains(key)) Add(sphere);
    }

    /// <summary>
    /// A changed sphere into <see cref="Pending"/>, or <see cref="Overflow"/> once there are too many.
    /// </summary>
    void Add(Vector4 sphere)
    {
        if (Overflow) return;

        if (Pending.Count < MaxPending)
        {
            Pending.Add(sphere);
            return;
        }

        Overflow = true;
        Pending.Clear();
    }

    #endregion

    #region Key

    /// <summary>
    /// A still solid's key: <paramref name="placement"/> (its structure, transform, mask and flags, hashed by the scene) with what each of its
    /// <paramref name="records"/> gives the sun map's rays (the geometry, its kind and its cut-out maps and thresholds).
    /// </summary>
    public static ulong Key(ulong placement, ReadOnlySpan<GeometryRecord> records)
    {
        ulong hash = placement;
        foreach (ref readonly var r in records)
        {
            hash = (hash ^ r.Vertices) * 1099511628211;
            hash = (hash ^ r.Indices) * 1099511628211;
            hash = (hash ^ (r.Stride | (ulong)r.Kind << 32)) * 1099511628211;
            hash = (hash ^ (r.AlphaTexture | (ulong)BitConverter.SingleToUInt32Bits(r.AlphaThreshold) << 32)) * 1099511628211;
            hash = (hash ^ (r.SunMap | (ulong)BitConverter.SingleToUInt32Bits(r.SunCut) << 32)) * 1099511628211;
        }

        return hash;
    }

    #endregion
}
