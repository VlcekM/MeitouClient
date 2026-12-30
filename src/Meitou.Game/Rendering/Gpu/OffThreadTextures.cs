using Meitou.Game.Rendering.Frame;

namespace Meitou.Game.Rendering.Gpu;

/// <summary>
/// The textures of a resize made on a worker (<see cref="IGpuContext.CreateTextureOffThread"/>: their memory, a dedicated allocation for a large
/// array, costs no frame) for the owner to swap in once they are made (docs/render-terrain.md "Resizes off the render thread"). One set is made at
/// a time; a set dropped before it is made is freed once it is. Render thread only, but for the work it queues.
/// </summary>
sealed class OffThreadTextures : IDisposable
{
    /// <summary>
    /// The context the textures are made on.
    /// </summary>
    readonly IGpuContext _gpu;

    /// <summary>
    /// The set being made (an entry null: not made there), or null.
    /// </summary>
    Task<Allocation>? _making;

    /// <summary>
    /// A failed worker allocation keeps its reservation for the render-thread fallback until the owner takes or drops the set.
    /// </summary>
    readonly record struct Allocation(GpuTexture?[] Textures, VramGuard? Pending, long Bytes)
    {
        /// <summary>
        /// Called once by the owner after the worker finishes.
        /// </summary>
        public GpuTexture?[] Claim()
        {
            Pending?.FinishUpload(Bytes);
            return Textures;
        }
    }

    /// <summary>
    /// What <see cref="_making"/> makes.
    /// </summary>
    TextureDesc[] _descs = [];

    /// <summary>
    /// Sets dropped while being made, freed by <see cref="Collect"/> once made.
    /// </summary>
    readonly List<Task<Allocation>> _dropped = [];

    /// <summary>
    /// Textures made on <paramref name="gpu"/>.
    /// </summary>
    public OffThreadTextures(IGpuContext gpu) => _gpu = gpu;

    /// <summary>
    /// The owner's size the set is made for (0: none).
    /// </summary>
    public int Size { get; private set; }

    /// <summary>
    /// A set is being made or waits to be taken.
    /// </summary>
    public bool Making => _making is not null;

    /// <summary>
    /// The set is made: <see cref="Take"/> costs no allocation.
    /// </summary>
    public bool Made => _making is { IsCompleted: true };

    /// <summary>
    /// Starts making <paramref name="descs"/> for <paramref name="size"/>, dropping a set started before.
    /// </summary>
    public void Start(int size, TextureDesc[] descs, VramGuard? guard, long bytes)
    {
        Drop();
        var gpu = _gpu;
        (_descs, Size) = (descs, size);

        // Urgent: a few allocations, which must not wait behind a burst of decodes while the owner is short.
        guard?.TrackUpload(bytes);
        _making = BackgroundWork.RunUrgent(() => MakeAll(gpu, descs, guard, bytes));
    }

    /// <summary>
    /// The set in the order of its descriptions, their layout recorded into <paramref name="cmd"/>; what the worker could not make is made here.
    /// Only once <see cref="Made"/>.
    /// </summary>
    public GpuTexture[] Take(IGpuCommandList cmd)
    {
        var made = _making!.Result.Claim();
        var descs = _descs;
        (_making, _descs, Size) = (null, [], 0);
        var textures = new GpuTexture[descs.Length];
        try
        {
            for (int i = 0; i < descs.Length; i++) textures[i] = Init(cmd, made[i], descs[i]);
        }
        catch
        {
            Free(made);
            foreach (var t in textures) t?.Dispose();
            throw;
        }

        return textures;
    }

    /// <summary>
    /// Forgets the set being made; its textures are freed once made.
    /// </summary>
    public void Drop()
    {
        if (_making is { } making) _dropped.Add(making);

        (_making, _descs, Size) = (null, [], 0);
        Collect();
    }

    /// <summary>
    /// Frees the dropped sets that are made.
    /// </summary>
    public void Collect()
    {
        for (int i = _dropped.Count - 1; i >= 0; i--)
        {
            if (!_dropped[i].IsCompleted) continue;

            Free(_dropped[i].Result.Claim());
            _dropped.RemoveAt(i);
        }
    }

    /// <summary>
    /// Waits for the sets being made and frees them.
    /// </summary>
    public void Dispose()
    {
        Drop();
        foreach (var t in _dropped) Free(t.Result.Claim());

        _dropped.Clear();
    }

    /// <summary>
    /// Makes <paramref name="descs"/> on <paramref name="gpu"/> off the render thread; an entry is null where that failed (the backend has no such
    /// path, or no memory now): <see cref="Take"/> then makes it on the render thread, which fails as a resize always did when it fails there too.
    /// </summary>
    static Allocation MakeAll(IGpuContext gpu, TextureDesc[] descs, VramGuard? guard, long bytes)
    {
        var made = new GpuTexture?[descs.Length];
        for (int i = 0; i < descs.Length; i++)
        {
            try
            {
                made[i] = gpu.CreateTextureOffThread(descs[i]);
            }
            catch (Exception)
            {
                // made (or refused) on the render thread by Take
            }
        }

        if (Array.IndexOf(made, null) >= 0) return new Allocation(made, guard, bytes);

        guard?.FinishUpload(bytes);
        return new Allocation(made, null, 0);
    }

    /// <summary>
    /// <paramref name="made"/> with its layout recorded into <paramref name="cmd"/>, or a new texture of <paramref name="desc"/>.
    /// </summary>
    static GpuTexture Init(IGpuCommandList cmd, GpuTexture? made, TextureDesc desc)
    {
        if (made is null) return cmd.CreateTexture(desc);

        cmd.InitTexture(made);
        return made;
    }

    /// <summary>
    /// Disposes the textures of a set.
    /// </summary>
    static void Free(GpuTexture?[] made)
    {
        foreach (var t in made) t?.Dispose();
    }
}
