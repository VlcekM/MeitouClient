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
    /// Consecutive short requests any-request threads may take while long requests wait before serving a long one (prevents long-route starvation).
    /// </summary>
    const int NearBurst = 2;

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
    /// Consecutive short requests taken by any-request threads while long requests waited.
    /// </summary>
    int _nearStreak;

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
    /// Drops everything; how much there was.
    /// </summary>
    public int Clear()
    {
        int dropped = 0;
        foreach (var bucket in _buckets)
            foreach (var queue in (ReadOnlySpan<Queue<PathRequest>>)[.. bucket.Ready, .. bucket.Held])
            {
                dropped += queue.Count;
                queue.Clear();
            }

        return dropped;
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
    /// Starts a tick: each owner takes up held requests up to the limit, interleaving <see cref="NearBurst"/> short requests per long request while
    /// both lanes hold work so sustained short-range traffic cannot starve long routes. A held request <paramref name="isStale"/> (its character has
    /// asked again) is dropped without using the limit; returns how many were dropped.
    /// </summary>
    public int Release(Predicate<PathRequest> isStale)
    {
        int dropped = 0;
        foreach (var bucket in _buckets)
        {
            bucket.TakenUp = 0;
            dropped += ReleaseBucket(bucket, isStale);
        }

        return dropped;
    }

    /// <summary>
    /// The next request for a path thread: short requests are preferred, but any-request threads take a long request after <see cref="NearBurst"/>
    /// consecutive short ones while long requests wait, so sustained short traffic cannot starve long routes.
    /// </summary>
    public bool TryTake(bool nearOnly, out PathRequest request) => TryTake(nearOnly, null, out request, out _);

    /// <summary>
    /// As <see cref="TryTake(bool, out PathRequest)"/>, dropping queued requests for which <paramref name="isStale"/> holds in place without
    /// spending the owner's turn and returning how many were dropped in <paramref name="dropped"/>.
    /// </summary>
    public bool TryTake(bool nearOnly, Predicate<PathRequest>? isStale, out PathRequest request, out int dropped)
    {
        dropped = 0;
        if (nearOnly) return TryTakeFrom(NearLane, isStale, out request, ref dropped);

        if (_nearStreak >= NearBurst && TryTakeFrom(FarLane, isStale, out request, ref dropped))
        {
            _nearStreak = 0;
            return true;
        }

        if (TryTakeFrom(NearLane, isStale, out request, ref dropped))
        {
            _nearStreak = HasReadyIn(FarLane) ? _nearStreak + 1 : 0;
            return true;
        }

        _nearStreak = 0;
        return TryTakeFrom(FarLane, isStale, out request, ref dropped);
    }

    /// <summary>
    /// Whether any bucket currently has a ready request in <paramref name="lane"/>.
    /// </summary>
    bool HasReadyIn(int lane)
    {
        foreach (var bucket in _buckets)
            if (bucket.Ready[lane].Count > 0) return true;

        return false;
    }

    /// <summary>
    /// Moves a bucket's held requests to its ready queues up to <c>limitPerTick</c>, interleaving <see cref="NearBurst"/> short requests per long
    /// request whenever both lanes hold entries so short-range repaths cannot starve long walks; returns the stale ones dropped.
    /// </summary>
    int ReleaseBucket(Bucket bucket, Predicate<PathRequest> isStale)
    {
        int dropped = 0;
        var near = bucket.Held[NearLane];
        var far = bucket.Held[FarLane];

        while (bucket.TakenUp < limitPerTick && (near.Count > 0 || far.Count > 0))
        {
            int nearTaken = 0;
            while (nearTaken < NearBurst && near.Count > 0 && bucket.TakenUp < limitPerTick)
            {
                if (ReleaseOne(bucket, NearLane, isStale)) nearTaken++;
                else dropped++;
            }

            while (far.Count > 0 && bucket.TakenUp < limitPerTick)
            {
                if (ReleaseOne(bucket, FarLane, isStale)) break;
                dropped++;
            }
        }

        return dropped;
    }

    /// <summary>
    /// Moves one held request of <paramref name="lane"/> to ready; returns false when the dequeued request was stale and dropped.
    /// </summary>
    static bool ReleaseOne(Bucket bucket, int lane, Predicate<PathRequest> isStale)
    {
        var request = bucket.Held[lane].Dequeue();
        if (isStale(request)) return false;

        bucket.Ready[lane].Enqueue(request);
        bucket.TakenUp++;
        return true;
    }

    /// <summary>
    /// The first non-stale ready request of a lane from the owner whose turn it is, and the turn moves on past that owner.
    /// </summary>
    bool TryTakeFrom(int lane, Predicate<PathRequest>? isStale, out PathRequest request, ref int dropped)
    {
        int count = _buckets.Count;
        for (int step = 0; step < count; step++)
        {
            int at = (_cursor[lane] + step) % count;
            var ready = _buckets[at].Ready[lane];
            while (ready.TryDequeue(out request))
            {
                if (isStale is not null && isStale(request))
                {
                    dropped++;
                    continue;
                }

                _cursor[lane] = at + 1;
                return true;
            }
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
