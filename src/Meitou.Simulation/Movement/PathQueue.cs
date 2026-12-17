namespace Meitou.Simulation.Movement;

/// <summary>
/// The path requests waiting for a path thread (docs/simulation.md, "Server scaling"). The rule: short requests (<see cref="NearLane"/>) are taken
/// before long ones, and within a lane the owners take turns, one request each, so one owner's batch of long routes does not hold up another's.
/// With <c>perOwner</c> false everyone is one owner and each lane is plain first-in-first-out (a single player's world). A limit holds back the
/// requests an owner has had taken up in the current tick beyond it, in order and per lane, until <see cref="Release"/> lets the next tick's through.
/// Not thread-safe: <see cref="PathService"/> guards it with its own lock.
/// </summary>
sealed class PathQueue(bool perOwner, int limitPerTick)
{
    /// <summary>
    /// The lane of short requests, taken before the long ones.
    /// </summary>
    public const int NearLane = 0;

    /// <summary>
    /// The lane of long requests.
    /// </summary>
    public const int FarLane = 1;

    /// <summary>
    /// One owner's requests: taken up (ready for a thread) and held back by the limit, per lane.
    /// </summary>
    sealed class Bucket
    {
        /// <summary>
        /// The requests ready for a path thread, by lane.
        /// </summary>
        public readonly Queue<PathRequest>[] Ready = [new(), new()];

        /// <summary>
        /// The requests held back by the per-tick limit, by lane, in the order asked.
        /// </summary>
        public readonly Queue<PathRequest>[] Held = [new(), new()];

        /// <summary>
        /// The requests taken up since the last <see cref="Release"/>.
        /// </summary>
        public int TakenUp;
    }

    /// <summary>
    /// The owners' buckets by owner, and in the order they first asked (the order the turns go in).
    /// </summary>
    readonly Dictionary<int, Bucket> _byOwner = [];

    /// <summary>
    /// The buckets in the order they were made.
    /// </summary>
    readonly List<Bucket> _buckets = [];

    /// <summary>
    /// The bucket each lane's next turn starts at.
    /// </summary>
    readonly int[] _cursor = new int[2];

    /// <summary>
    /// Adds a request of <paramref name="owner"/> on <paramref name="lane"/>: taken up now, or held back when the owner has used its limit this
    /// tick or has older requests of the lane held.
    /// </summary>
    public void Add(PathRequest request, int owner, int lane)
    {
        var bucket = BucketOf(owner);
        if (bucket.TakenUp >= limitPerTick || bucket.Held[lane].Count > 0)
        {
            bucket.Held[lane].Enqueue(request);
            return;
        }

        bucket.Ready[lane].Enqueue(request);
        bucket.TakenUp++;
    }

    /// <summary>
    /// Whether any bucket currently has a ready request in either lane.
    /// </summary>
    public bool HasReady
    {
        get
        {
            foreach (var bucket in _buckets)
                if (bucket.Ready[NearLane].Count > 0 || bucket.Ready[FarLane].Count > 0) return true;
            return false;
        }
    }

    /// <summary>
    /// Starts a tick: each owner takes up held requests, short ones first, up to the limit. A held request <paramref name="isStale"/> (its
    /// character has asked again) is dropped without using the limit; returns how many were dropped.
    /// </summary>
    public int Release(Predicate<PathRequest> isStale)
    {
        int dropped = 0;
        foreach (var bucket in _buckets)
        {
            bucket.TakenUp = 0;
            for (int lane = NearLane; lane <= FarLane; lane++)
                dropped += ReleaseLane(bucket, lane, isStale);
        }

        return dropped;
    }

    /// <summary>
    /// The next request for a path thread: the next owner's short one, else (unless <paramref name="nearOnly"/>) the next owner's long one.
    /// </summary>
    public bool TryTake(bool nearOnly, out PathRequest request)
    {
        if (TryTakeFrom(NearLane, out request)) return true;
        if (nearOnly)
        {
            request = default;
            return false;
        }

        return TryTakeFrom(FarLane, out request);
    }

    /// <summary>
    /// Moves a bucket's held requests of one lane to its ready queue while it is under the limit; returns the stale ones dropped.
    /// </summary>
    int ReleaseLane(Bucket bucket, int lane, Predicate<PathRequest> isStale)
    {
        int dropped = 0;
        var held = bucket.Held[lane];

        while (held.Count > 0 && bucket.TakenUp < limitPerTick)
        {
            var request = held.Dequeue();
            if (isStale(request))
            {
                dropped++;
                continue;
            }

            bucket.Ready[lane].Enqueue(request);
            bucket.TakenUp++;
        }

        return dropped;
    }

    /// <summary>
    /// The first ready request of a lane from the owner whose turn it is, and the turn moves on past that owner.
    /// </summary>
    bool TryTakeFrom(int lane, out PathRequest request)
    {
        int count = _buckets.Count;
        for (int step = 0; step < count; step++)
        {
            int at = (_cursor[lane] + step) % count;
            if (!_buckets[at].Ready[lane].TryDequeue(out request)) continue;

            _cursor[lane] = at + 1;
            return true;
        }

        request = default;
        return false;
    }

    /// <summary>
    /// The bucket of <paramref name="owner"/>, made when it first asks (all owners share one when not <c>perOwner</c>).
    /// </summary>
    Bucket BucketOf(int owner)
    {
        int key = perOwner ? owner : 0;
        if (_byOwner.TryGetValue(key, out var bucket)) return bucket;

        bucket = new Bucket();
        _byOwner[key] = bucket;
        _buckets.Add(bucket);
        return bucket;
    }
}
