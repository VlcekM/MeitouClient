using System.Numerics;
using System.Runtime.InteropServices;

namespace Meitou.Game.Rendering.Gi;

/// <summary>
/// What stands still in the traced scene, for the sun map's cache (<see cref="TracedSunCache"/>): per still solid a key (its structure, its placement
/// and what its records give the sun's rays) with the sphere it fits in, compared with the last update's. Objects are compared every frame
/// (<see cref="Note"/> / <see cref="Finish"/>), while the large static foliage block is compared only on frames its stamp changes
/// (<see cref="UpdateFoliage"/> / <see cref="ClearFoliage"/>). Render thread.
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
    /// This update's still object keys and the last's, in the order the scene took them. Consecutive keys compare in bulk.
    /// </summary>
    List<ulong> _currentKeys = [], _lastKeys = [];

    /// <summary>
    /// One sphere for each still object key. Only the spheres of changed objects are read.
    /// </summary>
    List<Vector4> _currentSpheres = [], _lastSpheres = [];

    /// <summary>
    /// Last committed foliage block's keys and spheres, retained across frames so unchanged foliage performs zero work.
    /// </summary>
    ulong[] _lastFoliageKeys = [];

    /// <summary>
    /// See <see cref="_lastFoliageKeys"/>.
    /// </summary>
    Vector4[] _lastFoliageSpheres = [];

    /// <summary>
    /// Active count in <see cref="_lastFoliageKeys"/> and <see cref="_lastFoliageSpheres"/>.
    /// </summary>
    int _lastFoliageCount;

    /// <summary>
    /// Reusable flat open-addressed power-of-two hash table for set diffs with O(1) stamp clearing.
    /// </summary>
    ulong[] _setKeys = [];

    /// <summary>
    /// Generation stamp per slot of <see cref="_setKeys"/> matching <see cref="_setGen"/> when occupied.
    /// </summary>
    int[] _setStamps = [];

    /// <summary>
    /// Current generation stamp in <see cref="_setStamps"/>.
    /// </summary>
    int _setGen;

    #endregion

    #region Update

    /// <summary>
    /// A still object of this update: its <paramref name="key"/> (<see cref="Key"/>) and the sphere it fits in, world units.
    /// </summary>
    public void Note(ulong key, Vector3 centre, float radius)
    {
        _currentKeys.Add(key);
        _currentSpheres.Add(new Vector4(centre, radius));
    }

    /// <summary>
    /// Diffs a freshly rebuilt or shifted foliage block against the previously committed foliage block and stores the new snapshot.
    /// Call only when the foliage block's version, origin or texture stamp changed.
    /// </summary>
    public void UpdateFoliage(ReadOnlySpan<ulong> keys, ReadOnlySpan<Vector4> spheres)
    {
        int n = keys.Length;
        var lastKeys = _lastFoliageKeys.AsSpan(0, _lastFoliageCount);
        var lastSpheres = _lastFoliageSpheres.AsSpan(0, _lastFoliageCount);

        Compare(keys, spheres, lastKeys, lastSpheres);

        if (_lastFoliageKeys.Length < n)
        {
            int cap = Math.Max(n, 4096);
            _lastFoliageKeys = new ulong[cap];
            _lastFoliageSpheres = new Vector4[cap];
        }
        keys.CopyTo(_lastFoliageKeys);
        spheres.CopyTo(_lastFoliageSpheres);
        _lastFoliageCount = n;
    }

    /// <summary>
    /// Clears the committed foliage block when foliage leaves the traced scene, noting every previously held foliage sphere as gone.
    /// </summary>
    public void ClearFoliage()
    {
        if (_lastFoliageCount == 0) return;

        if (!Overflow)
        {
            for (int i = 0; i < _lastFoliageCount && !Overflow; i++) Add(_lastFoliageSpheres[i]);
        }
        _lastFoliageCount = 0;
    }

    /// <summary>
    /// Ends the update: the spheres of the objects that differ from the last update's into <see cref="Pending"/>.
    /// </summary>
    public void Finish()
    {
        Compare(CollectionsMarshal.AsSpan(_currentKeys), CollectionsMarshal.AsSpan(_currentSpheres),
            CollectionsMarshal.AsSpan(_lastKeys), CollectionsMarshal.AsSpan(_lastSpheres));

        (_currentKeys, _lastKeys) = (_lastKeys, _currentKeys);
        (_currentSpheres, _lastSpheres) = (_lastSpheres, _currentSpheres);
        _currentKeys.Clear();
        _currentSpheres.Clear();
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
    /// Ensures the flat open-addressed table has power-of-two capacity at least <c>2 * count</c> and advances <see cref="_setGen"/> in O(1).
    /// </summary>
    (int Mask, int Shift, int Gen) BeginSet(int count)
    {
        int need = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(count * 2 + 1, 64));
        if (_setKeys.Length < need)
        {
            _setKeys = new ulong[need];
            _setStamps = new int[need];
            _setGen = 1;
        }
        else if (++_setGen == 0)
        {
            Array.Clear(_setStamps);
            _setGen = 1;
        }
        int mask = _setKeys.Length - 1;
        int shift = 64 - BitOperations.Log2((uint)_setKeys.Length);
        return (mask, shift, _setGen);
    }

    /// <summary>
    /// Inserts <paramref name="key"/> into the open-addressed table.
    /// </summary>
    void SetInsert(ulong key, int mask, int shift, int gen)
    {
        int slot = (int)((key * 0x9E3779B97F4A7C15UL) >> shift);
        var keys = _setKeys;
        var stamps = _setStamps;
        while (stamps[slot] == gen)
        {
            if (keys[slot] == key) return;
            slot = (slot + 1) & mask;
        }
        stamps[slot] = gen;
        keys[slot] = key;
    }

    /// <summary>
    /// Returns whether <paramref name="key"/> is present in the open-addressed table.
    /// </summary>
    bool SetContains(ulong key, int mask, int shift, int gen)
    {
        int slot = (int)((key * 0x9E3779B97F4A7C15UL) >> shift);
        var keys = _setKeys;
        var stamps = _setStamps;
        while (stamps[slot] == gen)
        {
            if (keys[slot] == key) return true;
            slot = (slot + 1) & mask;
        }
        return false;
    }

    /// <summary>
    /// Compares object or foliage keys in place when few entries differ. A shift calls for a set comparison of the whole lists.
    /// </summary>
    void Compare(ReadOnlySpan<ulong> curKeys, ReadOnlySpan<Vector4> curSpheres, ReadOnlySpan<ulong> lastKeys,
        ReadOnlySpan<Vector4> lastSpheres)
    {
        if (Overflow) return;

        int first = curKeys.CommonPrefixLength(lastKeys);
        int common = Math.Min(curKeys.Length, lastKeys.Length);
        int max = Math.Max(curKeys.Length, lastKeys.Length);
        if (first == max) return;

        int differing = max - common;
        for (int i = first; i < common && differing <= PlaceLimit; i++)
            if (curKeys[i] != lastKeys[i]) differing++;

        if (differing > PlaceLimit)
        {
            AddMissing(curKeys, curSpheres, lastKeys);
            if (!Overflow) AddMissing(lastKeys, lastSpheres, curKeys);
            return;
        }

        for (int i = first; i < max && !Overflow; i++)
        {
            bool inCur = i < curKeys.Length, inLast = i < lastKeys.Length;
            if (inCur && inLast && curKeys[i] == lastKeys[i]) continue;

            if (inCur) Add(curSpheres[i]);
            if (inLast) Add(lastSpheres[i]);
        }
    }

    /// <summary>
    /// Notes spheres from <paramref name="fromKeys"/>/<paramref name="fromSpheres"/> absent from <paramref name="otherKeys"/>.
    /// </summary>
    void AddMissing(ReadOnlySpan<ulong> fromKeys, ReadOnlySpan<Vector4> fromSpheres, ReadOnlySpan<ulong> otherKeys)
    {
        if (fromKeys.IsEmpty) return;

        var (mask, shift, gen) = BeginSet(otherKeys.Length);
        for (int i = 0; i < otherKeys.Length; i++) SetInsert(otherKeys[i], mask, shift, gen);
        for (int i = 0; i < fromKeys.Length && !Overflow; i++)
            if (!SetContains(fromKeys[i], mask, shift, gen)) Add(fromSpheres[i]);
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
