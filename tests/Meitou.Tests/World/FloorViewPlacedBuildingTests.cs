using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.World;
using Meitou.Game.Rendering.Objects;

namespace Meitou.Tests.World;

/// <summary>
/// The floor view's answer for a player building placed in or on another (<see cref="WorldObjectRenderer.AboveParentFloor"/>): one answer for the
/// whole building, from its stored floor and the viewed floor of the building it was placed in, wherever each mesh hangs.
/// </summary>
public class FloorViewPlacedBuildingTests
{
    /// <summary>
    /// The placed building's record.
    /// </summary>
    static readonly GameRecord Generator = GameRecord.Synthetic("wind-generator", FcsRecordType.Building, "Wind Generator");

    /// <summary>
    /// A mesh of the placed building <c>gen</c>: its base at the roof (height 0), or its blades well above it.
    /// </summary>
    static PlacedMesh Part(float height, int? ownFloor = 2, string? container = "house") =>
        new("blades.mesh", Matrix4x4.CreateTranslation(0, height, 0), Generator, Generator, "gen", PlacedKind.BuildingPart)
        {
            OwnFloor = ownFloor,
            ContainerId = container,
        };

    [Fact]
    public void Every_mesh_of_a_rooftop_building_hides_with_its_stored_floor()
    {
        var viewingFloor1 = new Dictionary<string, int> { ["house"] = 1 };

        // The base on the roof and the blades 12 units over it take the same answer: hidden while floor 1 is viewed.
        Assert.True(WorldObjectRenderer.AboveParentFloor(Part(0), viewingFloor1));
        Assert.True(WorldObjectRenderer.AboveParentFloor(Part(12), viewingFloor1));

        // Shown again once its floor is viewed.
        var viewingFloor2 = new Dictionary<string, int> { ["house"] = 2 };
        Assert.False(WorldObjectRenderer.AboveParentFloor(Part(12), viewingFloor2));
    }

    [Fact]
    public void A_level_buildings_key_matches_its_instance_id()
    {
        // A town building's view key ends in ':' and its instance id; the site names the instance id as its parent.
        var view = new Dictionary<string, int> { ["town-7:house"] = 0 };
        Assert.True(WorldObjectRenderer.AboveParentFloor(Part(12), view));
    }

    [Fact]
    public void Shown_while_its_parent_is_not_in_the_view()
    {
        var other = new Dictionary<string, int> { ["neighbour"] = 0 };
        Assert.False(WorldObjectRenderer.AboveParentFloor(Part(12), other));
    }

    [Fact]
    public void Other_meshes_are_left_to_where_they_stand()
    {
        var view = new Dictionary<string, int> { ["house"] = 0 };
        Assert.Null(WorldObjectRenderer.AboveParentFloor(Part(12, ownFloor: null), view));
        Assert.Null(WorldObjectRenderer.AboveParentFloor(Part(12, container: null), view));
    }
}
