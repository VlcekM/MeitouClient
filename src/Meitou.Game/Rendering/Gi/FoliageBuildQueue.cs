using Meitou.Game.Rendering.Foliage;

namespace Meitou.Game.Rendering.Gi;

/// <summary>
/// Resolves each mesh in a foliage selection once. When the bottom-level build budget runs out, keep the selection and retry just the missing
/// meshes in encounter order. The render thread packs the same candidates again only when a mesh becomes available.
/// </summary>
sealed class FoliageBuildQueue<T>(Func<FoliageRayMesh, T?> resolve) where T : class
{
    /// <summary>
    /// The structure and last packing pass that used it, keyed by the resident mesh.
    /// </summary>
    readonly Dictionary<FoliageRayMesh, (T? Entry, long Pass)> _entries = [];

    /// <summary>
    /// Missing meshes reached before the instance and record limits in the last pass.
    /// </summary>
    readonly List<FoliageRayMesh> _pending = [];

    /// <summary>
    /// Frame of the most recent packing pass or retry.
    /// </summary>
    long _frame;

    /// <summary>
    /// Resident meshes used by the packed block, once each for texture updates and lifetime checks.
    /// </summary>
    public readonly List<FoliageRayMesh> Meshes = [];

    /// <summary>
    /// Structures pinned against eviction even when the frame omits the cached block.
    /// </summary>
    public readonly HashSet<T> Held = [];

    /// <summary>
    /// Whether the selection still needs bottom levels.
    /// </summary>
    public bool Pending => _pending.Count != 0;

    /// <summary>
    /// Check only displayed meshes when using the old block during a gather, and deferred meshes too before retrying their builds.
    /// </summary>
    public bool HasDisposedMesh(bool includePending = true)
    {
        foreach (var mesh in Meshes)
            if (!mesh.IsAlive) return true;

        if (!includePending) return false;

        foreach (var mesh in _pending)
            if (!mesh.IsAlive) return true;

        return false;
    }

    /// <summary>
    /// Whether a cached structure has been dropped or replaced since packing.
    /// </summary>
    public bool HasMissingStructure(Dictionary<object, T> resident)
    {
        foreach (var mesh in Meshes)
            if (!resident.TryGetValue(mesh.Key, out var entry) || !Held.Contains(entry)) return true;

        return false;
    }

    /// <summary>
    /// Start a new selection. The old candidates may now belong to a worker.
    /// </summary>
    public void Begin(long frame)
    {
        _entries.Clear();
        _frame = frame;
        BeginPack();
    }

    /// <summary>
    /// The mesh's structure, with <paramref name="first"/> true once per mesh per packing pass. A worker snapshot can outlive its buffers.
    /// </summary>
    public T? Get(FoliageRayMesh mesh, out bool first)
    {
        bool known = _entries.TryGetValue(mesh, out var cached);
        first = !known || cached.Pass != _frame;
        if (!first) return cached.Entry;

        var entry = known ? cached.Entry : null;
        if (!known && mesh.IsAlive) entry = resolve(mesh);

        _entries[mesh] = (entry, _frame);
        if (entry is null) _pending.Add(mesh);
        else
        {
            Meshes.Add(mesh);
            Held.Add(entry);
        }

        return entry;
    }

    /// <summary>
    /// Retry after two updates under the backend's usual build budget. On progress, the caller repacks in the original order, so a newly
    /// available tree can displace a lower priority caster. That pass records only the missing meshes that still fit.
    /// </summary>
    public bool Retry(long frame)
    {
        if (!Pending || frame - _frame < 2) return false;

        bool changed = false;
        foreach (var mesh in _pending)
        {
            if (!mesh.IsAlive || resolve(mesh) is not { } entry) continue;

            _entries[mesh] = (entry, _frame);
            changed = true;
        }

        _frame = frame;
        if (changed) BeginPack();

        return changed;
    }

    /// <summary>
    /// Recompute membership when ready meshes displace candidates at the instance limit.
    /// </summary>
    void BeginPack()
    {
        _pending.Clear();
        Meshes.Clear();
        Held.Clear();
    }
}
