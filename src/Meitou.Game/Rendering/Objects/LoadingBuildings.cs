using Meitou.Data.World;

namespace Meitou.Game.Rendering.Objects;

/// <summary>
/// What is held out of the picture while it streams in (docs/render-objects.md, "Arriving buildings"): an instance until its textures are in (the
/// game loads a part's material with it), and a building until every part of it in range is drawable, with what stands in it.
/// </summary>
sealed class LoadingBuildings
{
    /// <summary>
    /// The placement ids of the buildings with a part still waiting for its mesh or its textures, as the last <see cref="Update"/> found them.
    /// </summary>
    readonly HashSet<string> _loading = new(StringComparer.Ordinal);

    /// <summary>
    /// The resolved instances whose textures are not all in yet (<see cref="ObjectStreamer.Instance.TexturesPending"/>), walked each frame.
    /// </summary>
    readonly List<ObjectStreamer.Instance> _untextured = [];

    /// <summary>
    /// Some building is still loading (the draw's tests are skipped otherwise).
    /// </summary>
    public bool Any => _loading.Count > 0;

    /// <summary>
    /// Whether building <paramref name="placementId"/> has a part still loading.
    /// </summary>
    public bool Contains(string placementId) => _loading.Contains(placementId);

    /// <summary>
    /// A newly resolved instance: held while its textures are not all in.
    /// </summary>
    public void Resolved(ObjectStreamer.Instance inst)
    {
        if (inst.TexturesPending || Settled(inst)) return;
        inst.TexturesPending = true;
        _untextured.Add(inst);
    }

    /// <summary>
    /// Each frame, after the streamer's scan: the buildings with a part waiting for its mesh in range (a zone's unresolved instances are those the scan
    /// keeps, the parked ones are out of range) or for its textures.
    /// </summary>
    public void Update(IEnumerable<ObjectStreamer.Zone> zones)
    {
        _loading.Clear();
        foreach (var zone in zones)
            foreach (var inst in zone.Unresolved)
                Note(inst);
        Sweep();
    }

    /// <summary>
    /// Lets go of the instances whose textures came in (or which were unresolved meanwhile); the rest keep their buildings loading.
    /// </summary>
    void Sweep()
    {
        for (int i = _untextured.Count - 1; i >= 0; i--)
        {
            var inst = _untextured[i];
            if (inst.Gpu is not null && !Settled(inst))
            {
                Note(inst);
                continue;
            }

            inst.TexturesPending = false;
            _untextured[i] = _untextured[^1];
            _untextured.RemoveAt(_untextured.Count - 1);
        }
    }

    /// <summary>
    /// Marks the instance's building loading when it is one of the building's own parts (not its layout's furniture, which waits for it instead).
    /// </summary>
    void Note(ObjectStreamer.Instance inst)
    {
        var p = inst.Placed;
        if (p.Kind == PlacedKind.BuildingPart && p.ParentPlacementId is null && !p.RenderHidden) _loading.Add(p.PlacementId);
    }

    /// <summary>
    /// Whether every texture of the instance is resident or known missing. Reading the keys counts as using the textures, so one held out of the
    /// draw still loads them.
    /// </summary>
    static bool Settled(ObjectStreamer.Instance inst)
    {
        if (inst.Materials is not { } set) return true;
        set.Touch();
        foreach (var part in set.Parts)
            if (!part.TexturesSettled) return false;
        return true;
    }
}
