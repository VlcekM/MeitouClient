using System.Numerics;
using Meitou.Game.Rendering.Objects;
using Meitou.Modding;

namespace Meitou.Tests.Modding;

/// <summary>
/// The code mods' object outlines (docs/modding.md "Object outlines"): what <see cref="ModFrame.Outline"/> hands the building outline, and the masks
/// the renderer makes of the outlines.
/// </summary>
public class ModOutlinesTests
{
    /// <summary>
    /// Requests last one frame, reach the building outline uncut in the order asked, a repeat replaces the colour in place, bad requests and
    /// requests past the cap are rejected and each problem logged once per mod, and a faulted mod's outlines go.
    /// </summary>
    [Fact]
    public void Outlines_last_a_frame_replace_by_object_and_reject_bad_requests()
    {
        var log = new List<string>();
        var outlines = new ModOutlines { Log = log.Add };
        var red = new Vector4(1, 0.3f, 0.2f, 1);
        var blue = new Vector4(0.4f, 0.7f, 1, 1);

        Assert.True(outlines.Add("colours", "1.2:chest/3", red));
        Assert.True(outlines.Add("other", "site-7", blue));
        Assert.True(outlines.Add("colours", "1.2:chest/3", blue));
        Assert.Equal([("1.2:chest/3", ModOutlines.NoFloor, blue), ("site-7", ModOutlines.NoFloor, blue)], Shown(outlines));

        Assert.False(outlines.Add("colours", "", red));
        Assert.False(outlines.Add("colours", " ", red));
        Assert.False(outlines.Add("colours", "x", new Vector4(2, 0, 0, 1)));
        Assert.False(outlines.Add("colours", "x", new Vector4(float.NaN, 0, 0, 1)));
        Assert.False(outlines.Add("colours", "x", new Vector4(1, 0, 0, -0.1f)));
        Assert.False(outlines.Add(null, "x", red));
        Assert.Equal(3, log.Count);   // no object, colour, outside a callback: once per mod and problem

        outlines.Drop("other");
        Assert.Equal([("1.2:chest/3", ModOutlines.NoFloor, blue)], Shown(outlines));

        outlines.BeginFrame();
        Assert.Empty(Shown(outlines));

        for (int i = 0; i < ModOutlines.MaxOutlined; i++) Assert.True(outlines.Add("colours", "o" + i, red));
        Assert.False(outlines.Add("colours", "one more", red));
        Assert.True(outlines.Add("colours", "o0", blue));   // a repeat still takes its new colour
        Assert.Equal(ModOutlines.MaxOutlined, outlines.Count);
    }

    /// <summary>
    /// One mask for each floor and colour, in the order each pair first comes: the selected and hovered buildings keep a mask apiece at their own
    /// floors, the mods' uncut objects share one a colour.
    /// </summary>
    [Fact]
    public void Masks_join_the_outlines_of_one_floor_and_colour()
    {
        var white = new Vector4(0.95f, 0.93f, 0.85f, 0.85f);
        var red = new Vector4(1, 0.3f, 0.2f, 1);
        var green = new Vector4(0.4f, 1, 0.5f, 1);
        float none = ModOutlines.NoFloor;

        var groups = WorldObjectRenderer.OutlineGroups(
            [("house", 12, white), ("well", 3, white), ("a", none, red), ("b", none, green), ("c", none, red), ("house/2", none, red)]);

        Assert.Equal(4, groups.Count);
        Assert.Equal((12f, white, "house"), (groups[0].Floor, groups[0].Colour, Joined(groups[0].Keys)));
        Assert.Equal((3f, white, "well"), (groups[1].Floor, groups[1].Colour, Joined(groups[1].Keys)));
        Assert.Equal((none, red, "a,c,house/2"), (groups[2].Floor, groups[2].Colour, Joined(groups[2].Keys)));
        Assert.Equal((none, green, "b"), (groups[3].Floor, groups[3].Colour, Joined(groups[3].Keys)));
    }

    /// <summary>
    /// A town layout object's mesh is outlined by the id the town's contents give its container or piece (TownBuildingContents), as well as by
    /// its own placement id and its house's; its own ids win over the house's.
    /// </summary>
    [Fact]
    public void Town_layout_objects_are_outlined_by_their_piece_id()
    {
        var record = Data.GameRecord.Synthetic("chest", Data.Fcs.FcsRecordType.Building, "Chest");
        var chest = new Data.World.PlacedMesh("chest.mesh", Matrix4x4.Identity, record, record, "house/77-gamedata", Data.World.PlacedKind.BuildingPart)
        {
            ParentPlacementId = "house",
            PieceId = "house/3",
        };

        Assert.Equal("house/3", WorldObjectRenderer.SelectingKey(chest, new HashSet<string> { "house/3" }));
        Assert.Equal("house/3", WorldObjectRenderer.SelectingKey(chest, new HashSet<string> { "house", "house/3" }));
        Assert.Equal("house/77-gamedata", WorldObjectRenderer.SelectingKey(chest, new HashSet<string> { "house/77-gamedata", "house/3" }));
        Assert.Equal("house", WorldObjectRenderer.SelectingKey(chest, new HashSet<string> { "house" }));
        Assert.Null(WorldObjectRenderer.SelectingKey(chest, new HashSet<string> { "house/2" }));
    }

    /// <summary>
    /// The outline masks project as the scene's object pass does: a vertex less the eye through the mask's matrix lands where the world vertex
    /// lands through the camera's view and projection.
    /// </summary>
    [Fact]
    public void Outline_masks_project_vertices_relative_to_the_eye()
    {
        var eye = new Vector3(-51320, 900, 20581);
        var view = Matrix4x4.CreateLookAt(eye, new Vector3(-51320, 138, 21081), Vector3.UnitY);
        var viewProjection = view * Matrix4x4.CreatePerspectiveFieldOfView(1, 16 / 9f, 1, 5000);
        var world = new Vector3(-51300, 140, 21000);

        var expected = Vector4.Transform(new Vector4(world, 1), viewProjection);
        var drawn = Vector4.Transform(new Vector4(world - eye, 1), WorldObjectRenderer.EyeRelative(viewProjection, eye));

        Assert.Equal(expected.X / expected.W, drawn.X / drawn.W, 3);
        Assert.Equal(expected.Y / expected.W, drawn.Y / drawn.W, 3);
        Assert.Equal(expected.Z / expected.W, drawn.Z / drawn.W, 3);
    }

    /// <summary>
    /// A mask's keys in order, joined with commas.
    /// </summary>
    static string Joined(HashSet<string> keys) => string.Join(",", keys.Order());

    /// <summary>
    /// The outlines as the host hands them to the building outline.
    /// </summary>
    static List<(string Key, float Floor, Vector4 Colour)> Shown(ModOutlines outlines)
    {
        var list = new List<(string Key, float Floor, Vector4 Colour)>();
        outlines.AppendTo(list);
        return list;
    }
}
