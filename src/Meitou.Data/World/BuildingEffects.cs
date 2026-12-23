using System.Numerics;

namespace Meitou.Data.World;

/// <summary>
/// The EFFECT instances of the world's placed buildings and of their exterior and interior layout objects (docs/formats/lights.md, "Effects on
/// buildings"), placed by
/// <see cref="WorldObjectLayout.Building(GameDatabase, GameRecord, string, Vector3, Quaternion, BuildingState?, List{PlacedLight}?, List{PlacedEffect}?)"/>.
/// A layout object's effects carry its place in the floor view (<see cref="PlacedEffect.Layout"/>).
/// </summary>
public static class BuildingEffects
{
    /// <summary>
    /// The effects of every placed building of the world that is not destroyed.
    /// </summary>
    public static List<PlacedEffect> ForWorld(GameDatabase db, WorldLevelData levels, Func<double, double, float> terrainHeight,
        BuildingLayouts? layouts = null)
    {
        var result = new List<PlacedEffect>();
        foreach (var b in levels.Buildings())
            if (BuildingPlacements.Resolve(b, db, levels, terrainHeight) is { } resolved)
                result.AddRange(ForBuilding(db, levels, resolved, layouts));
        return result;
    }

    /// <summary>
    /// The effects of one resolved placement: none when it is destroyed; else its own, its exterior layout's and, unless the placement is
    /// <see cref="BuildingPlacement.WithoutInterior"/>, its interior layout's. Its state's <c>power on</c> does not switch them off: the original
    /// burns a campfire whose state says false (docs/formats/lights.md "Effects on buildings", #1688).
    /// </summary>
    public static List<PlacedEffect> ForBuilding(GameDatabase db, WorldLevelData levels, ResolvedBuilding building, BuildingLayouts? layouts = null)
    {
        var result = new List<PlacedEffect>();
        if (building.Destroyed) return result;

        var b = building.Placement;
        var state = b.StateIn(levels);
        WorldObjectLayout.Building(db, building.Record, b.InstanceId, building.Position, b.Rotation,
            new BuildingState { Identity = b.Key }, null, result);
        Stand(result, StandingView.Of(b, state, building.Position));
        if (layouts is null) return result;

        var floors = new Lazy<(int Bottom, int Top)>(() => FloorRange(db, building));
        AddLayout(db, layouts, building, b.LayoutName(state, exterior: true), exterior: true, floors, result);
        if (!b.WithoutInterior) AddLayout(db, layouts, building, b.LayoutName(state, exterior: false), exterior: false, floors, result);
        return result;
    }

    /// <summary>
    /// Gives a building's own effects in <paramref name="effects"/> where it stands (<see cref="PlacedEffect.Standing"/>), so the floor view hides them
    /// with its meshes.
    /// </summary>
    public static void Stand(List<PlacedEffect> effects, StandingView standing)
    {
        for (int i = 0; i < effects.Count; i++) effects[i] = effects[i] with { Standing = standing };
    }

    /// <summary>
    /// Adds the effects of <paramref name="building"/>'s layout named <paramref name="name"/>, each object's with its place in the floor view as
    /// <c>WorldObjects.LayLayouts</c> gives its meshes; nothing when there is no such layout.
    /// </summary>
    static void AddLayout(GameDatabase db, BuildingLayouts layouts, ResolvedBuilding building, string name, bool exterior,
        Lazy<(int Bottom, int Top)> floors, List<PlacedEffect> result)
    {
        if (name.Length == 0 || layouts.Find(building.Record, name, exterior) is not { } layout) return;

        var b = building.Placement;
        foreach (var item in layouts.Items(layout, b))
        {
            var (at, rotation) = BuildingLayouts.Place(building.Position, b.Rotation, item);
            var placed = new List<PlacedEffect>();
            WorldObjectLayout.Building(db, item.Building, $"{b.InstanceId}/{item.InstanceId}", at, rotation,
                new BuildingState { Identity = $"{b.Key}/{item.InstanceId}" }, null, placed);
            if (placed.Count == 0) continue;

            var view = ViewOf(b, item, exterior, floors.Value);
            foreach (var e in placed) result.Add(e with { Layout = view });
        }
    }

    /// <summary>
    /// The place in the floor view of <paramref name="b"/>'s layout object <paramref name="item"/>, its floor clamped to the building's
    /// <paramref name="floors"/>.
    /// </summary>
    internal static LayoutObjectView ViewOf(BuildingPlacement b, LayoutItem item, bool exterior, (int Bottom, int Top) floors)
    {
        int floor = Math.Clamp(item.Floor, floors.Bottom, floors.Top);
        return new LayoutObjectView(b.Key, floor, floor == floors.Bottom, !exterior && !item.Outside);
    }

    /// <summary>
    /// The building's floor range as its laid-out meshes give it (<see cref="WorldObjectLayout.FloorRange"/>, with its interior list), which clamps
    /// its layout objects' floors.
    /// </summary>
    internal static (int Bottom, int Top) FloorRange(GameDatabase db, ResolvedBuilding building)
    {
        var b = building.Placement;
        var state = new BuildingState { WithInterior = true, Identity = b.Key };
        var parts = WorldObjectLayout.Building(db, building.Record, b.InstanceId, building.Position, b.Rotation, state);
        return WorldObjectLayout.FloorRange(building.Record, parts);
    }
}
