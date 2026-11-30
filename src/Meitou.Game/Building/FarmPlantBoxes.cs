using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.World;

namespace Meitou.Game.Building;

/// <summary>
/// The box a farm without collision has round its plants, what a ghost's footprint boxes are too close to (docs/game/buildings-production.md
/// "Placement", "Too close to another building"; <b>Verified</b> that it blocks, <c>FarmBuilding</c> slot 64 <c>FUN_1400e8ef0</c>,
/// <c>FUN_1400f66e0</c>; its extents <b>Observed</b>, <c>FUN_1400dfb80</c>): the farm's plants (<see cref="FarmLayout.Plant"/>, seeded by the
/// building's id as its crops are drawn) bounded in the farm's own frame, grown by <see cref="Margin"/> on both sides and above. A farm one of whose
/// parts has an <c>xml collision</c> has none.
/// </summary>
public sealed class FarmPlantBoxes(GameDatabase db, Func<float, float, float> ground)
{
    /// <summary>
    /// How far the box reaches past the outermost plants sideways and past the highest one upwards (<c>DAT_14167fad4</c>, 10); not below the lowest.
    /// </summary>
    const float Margin = 10;

    /// <summary>
    /// Each record's FARM data when it is a farm without collision, else null (read once).
    /// </summary>
    readonly Dictionary<string, FarmData?> _farms = new(StringComparer.Ordinal);
    /// <summary>
    /// The last box made for each building id, with the record, position and rotation it was made for.
    /// </summary>
    readonly Dictionary<string, (string Record, Vector3 Position, Quaternion Rotation, FootprintBox? Box)> _boxes = new(StringComparer.Ordinal);

    /// <summary>
    /// Whether a BUILDING record's buildings have a plant box: a farm none of whose parts has an <c>xml collision</c>.
    /// </summary>
    public bool Has(string record) => FarmOf(record) is not null;

    /// <summary>
    /// The plant box of the building <paramref name="id"/> of <paramref name="record"/> at <paramref name="position"/> turned by
    /// <paramref name="rotation"/>; null when its record has none or it has no plants.
    /// </summary>
    public FootprintBox? Of(string id, string record, Vector3 position, Quaternion rotation)
    {
        if (_boxes.TryGetValue(id, out var known) && known.Record == record && known.Position == position && known.Rotation == rotation)
            return known.Box;

        var box = FarmOf(record) is { } farm ? Make(farm, id, position, rotation) : null;
        _boxes[id] = (record, position, rotation, box);
        return box;
    }

    /// <summary>
    /// The record's FARM data when it is a farm without collision, else null.
    /// </summary>
    FarmData? FarmOf(string record)
    {
        if (_farms.TryGetValue(record, out var known)) return known;

        if (db.Find(record) is not { Type: FcsRecordType.Building } building) return _farms[record] = null;

        var farm = MachineData.From(db, building)?.Farm;
        if (farm is not null && HasCollision(building)) farm = null;

        return _farms[record] = farm;
    }

    /// <summary>
    /// Whether one of the building's parts (its doors' included) has an <c>xml collision</c>.
    /// </summary>
    bool HasCollision(GameRecord building) =>
        WorldObjectLayout.Building(db, building, "plants", Vector3.Zero, Quaternion.Identity, new BuildingState())
            .Any(mesh => mesh.Source.GetPath("xml collision").Length > 0);

    /// <summary>
    /// The box round the farm's plants in its own frame, placed in the world; null without plants.
    /// </summary>
    FootprintBox? Make(FarmData farm, string id, Vector3 position, Quaternion rotation)
    {
        var plants = FarmLayout.Plant(farm, position, rotation, ground, WorldObjectLayout.Seed(id)).Positions;
        if (plants.Length == 0) return null;

        rotation = rotation.LengthSquared() < 1e-12f ? Quaternion.Identity : Quaternion.Normalize(rotation);
        var back = Quaternion.Conjugate(rotation);
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        foreach (var plant in plants)
        {
            var local = Vector3.Transform(plant - position, back);
            min = Vector3.Min(min, local);
            max = Vector3.Max(max, local);
        }

        min -= new Vector3(Margin, 0, Margin);
        max += new Vector3(Margin);
        var place = Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(position);
        return FootprintBox.Of(min, max, place);
    }
}
