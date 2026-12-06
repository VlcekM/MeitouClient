using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation.Carriers;

namespace Meitou.Game.Rendering.Objects;

/// <summary>
/// Meshes the host moves every frame (docs/render-objects.md "Moving meshes"; the code mods' moving meshes): one loose instance per mesh, drawn as
/// real objects by <see cref="WorldObjectRenderer"/> with their script materials, shadows and the traced scene included, at the transforms the host
/// sets before the frame. A set that is gone is removed (a hidden loose instance would still be in the rays).
/// </summary>
sealed class MovingMeshes(ObjectStreamer streamer)
{
    /// <summary>
    /// One owner's meshes: the list they were made from and one loose instance each.
    /// </summary>
    public sealed class Slot
    {
        /// <summary>
        /// The meshes the instances were made from (a new list makes them again).
        /// </summary>
        public object? Meshes;

        /// <summary>
        /// One loose instance per mesh.
        /// </summary>
        public readonly List<ObjectStreamer.Instance> Instances = [];

        /// <summary>
        /// The carrier the meshes stand on (null: none): cut away with it (<see cref="CutAway"/>).
        /// </summary>
        public CarrierId? Carrier;
    }

    /// <summary>
    /// The sets, by owner key.
    /// </summary>
    readonly Dictionary<string, Slot> _slots = new(StringComparer.Ordinal);

    /// <summary>
    /// A scratch list of the keys <see cref="Keep"/> removes.
    /// </summary>
    readonly List<string> _gone = [];

    /// <summary>
    /// The carriers last cut away (<see cref="CutAway"/>).
    /// </summary>
    IReadOnlySet<CarrierId>? _hidden;

    /// <summary>
    /// The number of sets.
    /// </summary>
    public int Count => _slots.Count;

    /// <summary>
    /// Every set, for the draw.
    /// </summary>
    public Dictionary<string, Slot>.ValueCollection Slots => _slots.Values;

    /// <summary>
    /// The set <paramref name="key"/>: <paramref name="meshes"/> (the same list keeps its instances) drawn at <paramref name="transforms"/>
    /// this frame, standing on <paramref name="carrier"/> (null: none).
    /// </summary>
    public void Set(string key, IReadOnlyList<PlacedMesh> meshes, IReadOnlyList<Matrix4x4> transforms, CarrierId? carrier = null)
    {
        if (!_slots.TryGetValue(key, out var slot)) _slots[key] = slot = new();
        if (!ReferenceEquals(slot.Meshes, meshes))
        {
            Drop(slot);
            slot.Meshes = meshes;
            foreach (var p in meshes) slot.Instances.Add(streamer.MakeLoose(p));
        }

        slot.Carrier = carrier;
        for (int i = 0; i < slot.Instances.Count; i++) Move(slot.Instances[i], transforms[i]);
        Cut(slot);
    }

    /// <summary>
    /// Once a frame, after the cutaway is worked out: the instances of the sets standing on a carrier in <paramref name="hidden"/> are cut away
    /// (<see cref="ObjectStreamer.Instance.CutAway"/>), the others not; a set made later goes by the same set (the Metal loop works the cutaway out
    /// before the mods' frames). Per set a carrier test; no allocation.
    /// </summary>
    public void CutAway(IReadOnlySet<CarrierId> hidden)
    {
        _hidden = hidden;
        foreach (var slot in _slots.Values) Cut(slot);
    }

    /// <summary>
    /// Cuts <paramref name="slot"/>'s instances away when it stands on a carrier last cut away.
    /// </summary>
    void Cut(Slot slot)
    {
        bool cut = slot.Carrier is { } carrier && _hidden is { Count: > 0 } hidden && hidden.Contains(carrier);
        foreach (var inst in slot.Instances) inst.CutAway = cut;
    }

    /// <summary>
    /// Tints set <paramref name="key"/>'s instances (<see cref="FarmPlants.PackTint"/>; 0: none), after <see cref="Set"/>.
    /// </summary>
    public void Tint(string key, float tint)
    {
        if (!_slots.TryGetValue(key, out var slot)) return;

        foreach (var inst in slot.Instances) inst.Tint = tint;
    }

    /// <summary>
    /// Removes every set whose key <paramref name="kept"/> does not hold.
    /// </summary>
    public void Keep(IReadOnlySet<string> kept)
    {
        _gone.Clear();
        foreach (var key in _slots.Keys)
            if (!kept.Contains(key)) _gone.Add(key);

        foreach (var key in _gone)
        {
            Drop(_slots[key]);
            _slots.Remove(key);
        }
    }

    /// <summary>
    /// One instance at its new transform: until resolved its centre is the transform's origin (where the loose scan measures it from).
    /// </summary>
    static void Move(ObjectStreamer.Instance inst, Matrix4x4 t)
    {
        inst.Placed = inst.Placed with { Transform = t };
        inst.Transform = t;
        if (inst.Gpu is not { } gpu)
        {
            inst.Centre = t.Translation;
            return;
        }

        inst.Centre = Vector3.Transform(gpu.Centre, t);
        inst.Radius = gpu.Radius * new Vector3(t.M11, t.M12, t.M13).Length();
    }

    /// <summary>
    /// Gives a set's instances back to the streamer.
    /// </summary>
    void Drop(Slot slot)
    {
        foreach (var inst in slot.Instances)
        {
            inst.CutAway = false;
            streamer.DropLoose(inst);
        }

        slot.Instances.Clear();
        slot.Meshes = null;
    }
}
