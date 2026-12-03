using Meitou.Data.Save;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Ground;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.World;

/// <summary>
/// The terrain patches (docs/game/terrain-patches.md): their order and masks, the heightmap readers that follow them, the world's state hash and
/// the save's file (docs/formats/save.md "Terrain patches").
/// </summary>
public class TerrainPatchTests
{
    /// <summary>
    /// The raw height of the synthetic ground.
    /// </summary>
    const ushort Ground = 1000;

    /// <summary>
    /// A patch <paramref name="id"/> of one <paramref name="value"/> over <paramref name="side"/> × <paramref name="side"/> samples from
    /// (<paramref name="column0"/>, <paramref name="row0"/>).
    /// </summary>
    static TerrainPatch Flat(string id, int column0, int row0, int side, ushort value) =>
        new(id, column0, row0, side, side, Enumerable.Repeat(value, side * side).ToArray());

    /// <summary>
    /// The patched sample at (<paramref name="column"/>, <paramref name="row"/>), or null where no patch owns it.
    /// </summary>
    static ushort? At(TerrainPatches patches, int column, int row) => patches.TryGet(column, row, out var value) ? value : null;

    #region Order and masks

    /// <summary>
    /// Where two patches overlap the later one's samples apply; replacing a patch keeps its place, and removing one shows what lies under it.
    /// </summary>
    [Fact]
    public void LaterPatchWinsAndRemovalShowsWhatLiesUnder()
    {
        var both = TerrainPatches.Empty.With(Flat("a", 10, 10, 4, 100)).With(Flat("b", 12, 12, 4, 200));
        Assert.Equal((ushort)200, At(both, 12, 12));
        Assert.Equal((ushort)100, At(both, 10, 10));
        Assert.Null(At(both, 9, 9));

        var replaced = both.With(Flat("a", 10, 10, 4, 300));
        Assert.Equal((ushort)200, At(replaced, 12, 12));
        Assert.Equal((ushort)300, At(replaced, 10, 10));

        Assert.Equal((ushort)100, At(both.Without("b"), 12, 12));
        Assert.Equal((ushort)200, At(both.Without("a"), 12, 12));
        Assert.Null(At(both.Without("a"), 10, 10));
        Assert.Same(TerrainPatches.Empty, both.Without("a").Without("b"));
    }

    /// <summary>
    /// A sample a patch does not own shows the patch under it.
    /// </summary>
    [Fact]
    public void UnownedSamplesShowWhatLiesUnder()
    {
        var masked = new TerrainPatch("b", 10, 10, 2, 1, [200, 200], [false, true]);
        var patches = TerrainPatches.Empty.With(Flat("a", 10, 10, 4, 100)).With(masked);

        Assert.Equal((ushort)100, At(patches, 10, 10));
        Assert.Equal((ushort)200, At(patches, 11, 10));
        Assert.Null(At(TerrainPatches.Empty.With(masked), 10, 10));
    }

    /// <summary>
    /// A change reports the rectangles of the patches it adds, removes or replaces, and a rectangle's stamp moves only with the patches over it.
    /// </summary>
    [Fact]
    public void ChangesAndStampsCoverOnlyThePatchesTouched()
    {
        var first = TerrainPatches.Empty.With(Flat("a", 10, 10, 4, 100));
        Assert.Equal([(10, 10, 14, 14)], first.ChangedSince(TerrainPatches.Empty));
        Assert.Empty(first.ChangedSince(first));

        var second = first.With(Flat("b", 100, 100, 4, 100));
        Assert.Equal([(100, 100, 104, 104)], second.ChangedSince(first));
        Assert.Equal([(100, 100, 104, 104)], first.ChangedSince(second));

        Assert.Equal(0ul, second.Stamp(0, 0, 10, 10));
        Assert.Equal(first.Stamp(0, 0, 50, 50), second.Stamp(0, 0, 50, 50));
        Assert.NotEqual(first.Stamp(0, 0, 50, 50), first.With(Flat("a", 10, 10, 4, 101)).Stamp(0, 0, 50, 50));
    }

    /// <summary>
    /// Publishing patches equal to those in force keeps the set in force, so its followers see no change.
    /// </summary>
    [Fact]
    public void LayerKeepsTheSetWhenTheSamePatchesArePublished()
    {
        var layer = new TerrainEditLayer();
        var set = TerrainPatches.Empty.With(Flat("a", 10, 10, 4, 100));
        layer.Publish(set);
        layer.Publish(TerrainPatches.Of([Flat("a", 10, 10, 4, 100)]));

        Assert.Same(set, layer.Current);
    }

    #endregion

    #region Readers

    /// <summary>
    /// A heightmap following a layer reads the patches published after it was opened, in samples, windows and heights; one without a layer does not.
    /// </summary>
    [Fact]
    public void HeightmapReadsFollowItsLayer()
    {
        var layer = new TerrainEditLayer();
        var tiff = TerrainTests.Tiff(8, 8, (_, _) => Ground);
        using var patched = TerrainHeightmap.Open(new MemoryStream(tiff), layer);
        using var plain = TerrainHeightmap.Open(new MemoryStream(tiff));
        layer.Publish(TerrainPatches.Empty.With(Flat("a", 2, 2, 2, 5000)));

        Assert.Equal((ushort)5000, patched.Sample(3, 3));
        Assert.Equal(Ground, patched.Sample(1, 1));
        Assert.Equal(Ground, plain.Sample(3, 3));
        Assert.Equal((ushort)5000, patched.ReadWindow(2, 2, 3, 3).Raw[0]);
        Assert.Equal(Ground, patched.ReadWindow(2, 2, 3, 3).Raw[8]);
        Assert.Equal((ushort)5000, patched.Downsample(1, out int size)[3 * size + 3]);

        layer.Publish(TerrainPatches.Empty);
        Assert.Equal(Ground, patched.Sample(3, 3));
    }

    /// <summary>
    /// The simulation's ground, built before a patch, stands on it: the patched samples inside, interpolated against the ground at its edge.
    /// </summary>
    [Fact]
    public void GroundHeightsStandOnAPatchSetAfterBuilding()
    {
        var layer = new TerrainEditLayer();
        var window = new HeightWindow(0, 0, 1, 8, 8, Enumerable.Repeat(Ground, 64).ToArray());
        var ground = new GroundHeights(window, null, 0, 8, layer);
        float HeightAtSample(double column, double row)
        {
            var (x, z) = WorldLayout.FromSample(column, row);
            return ground.HeightAt((float)x, (float)z);
        }

        Assert.Equal(WorldLayout.RawToHeight(Ground), HeightAtSample(3, 3), 3);
        layer.Publish(TerrainPatches.Empty.With(Flat("a", 2, 2, 3, 5000)));

        Assert.Equal(WorldLayout.RawToHeight(5000), HeightAtSample(3, 3), 3);
        Assert.Equal(WorldLayout.RawToHeight(5000), HeightAtSample(2.5, 3), 3);
        Assert.Equal((WorldLayout.RawToHeight(Ground) + WorldLayout.RawToHeight(5000)) / 2, HeightAtSample(1.5, 3), 3);
        Assert.Equal(WorldLayout.RawToHeight(Ground), HeightAtSample(6, 6), 3);
    }

    #endregion

    #region World and save

    /// <summary>
    /// The state hash takes the patches in only while any is in force: a world whose patch was removed again hashes as one that never had any.
    /// </summary>
    [Fact]
    public void StateHashAddsPatchesOnlyWhileAnyIsInForce()
    {
        using var plain = NewWorld();
        using var patched = NewWorld();
        patched.Commands.Enqueue(new SetTerrainPatch(Flat("mod/a", 10, 10, 4, 100)) { Tick = 0 });
        patched.Commands.Enqueue(new RemoveTerrainPatch("mod/a") { Tick = 1 });

        plain.RunTick();
        patched.RunTick();
        Assert.True(patched.Terrain.Any);
        Assert.NotEqual(plain.StateHash(), patched.StateHash());

        plain.RunTick();
        patched.RunTick();
        Assert.False(patched.Terrain.Any);
        Assert.Equal(plain.StateHash(), patched.StateHash());
    }

    /// <summary>
    /// The save's file brings the patches back in order with their masks; no patches write no file, and a missing file reads as none.
    /// </summary>
    [Fact]
    public void SaveKeepsPatchesInOrderWithTheirMasks()
    {
        var masked = new TerrainPatch("mod/b", 10, 10, 3, 1, [7, 8, 9], [true, false, true]);
        var patches = TerrainPatches.Empty.With(Flat("mod/a", 10, 10, 4, 100)).With(masked);

        var read = SaveTerrainPatches.Read(SaveTerrainPatches.Write(patches));

        Assert.NotNull(read);
        Assert.Equal(["mod/a", "mod/b"], read.All.Select(p => p.Id));
        Assert.Equal(patches.Hash, read.Hash);
        Assert.False(read.Find("mod/b")!.Owns(1, 0));
        Assert.Equal((ushort)100, At(read, 11, 10));
        Assert.Null(SaveTerrainPatches.Write(TerrainPatches.Empty));
        Assert.True(SaveTerrainPatches.Read(null)!.IsEmpty);
        Assert.Null(SaveTerrainPatches.Read("not a terrain file"u8.ToArray()));
    }

    /// <summary>
    /// A patch moves a character standing on the ground under it by as much as the ground moved and leaves one standing on a floor above it; a world
    /// without the host's ground reader moves neither.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CharactersStandingOnPatchedGroundMoveWithIt(bool withGround)
    {
        using var world = NewWorld();
        if (withGround) world.Terrain.Ground = FlatGroundUnder;
        var standing = SpawnAt(world, 100.5, 100.5, BaseGround);
        var onFloor = SpawnAt(world, 102.5, 102.5, BaseGround + 50);

        world.Commands.Enqueue(new SetTerrainPatch(Flat("mod/a", 95, 95, 10, WorldLayout.HeightToRaw(BaseGround + 250))) { Tick = 0 });
        world.RunTick();

        Assert.Equal(withGround ? BaseGround + 250 : BaseGround, world.Characters.Previous[standing.Slot].Position.Y, 1);
        Assert.Equal(BaseGround + 50, world.Characters.Previous[onFloor.Slot].Position.Y, 1);
    }

    /// <summary>
    /// The height of the ground in <see cref="NewWorld"/>.
    /// </summary>
    const float BaseGround = 150;

    /// <summary>
    /// <see cref="BaseGround"/> under <paramref name="patches"/>: bilinear between the four heightmap samples round (<paramref name="x"/>,
    /// <paramref name="z"/>), each a patch's where one owns it.
    /// </summary>
    static float FlatGroundUnder(float x, float z, TerrainPatches patches)
    {
        var (column, row) = WorldLayout.ToSample(x, z);
        int c = (int)Math.Floor(column), r = (int)Math.Floor(row);
        double fu = column - c, fv = row - r;
        double Corner(int i, int j) => patches.TryGet(i, j, out var raw) ? WorldLayout.RawToHeight(raw) : BaseGround;

        return (float)(Corner(c, r) * (1 - fu) * (1 - fv) + Corner(c + 1, r) * fu * (1 - fv) + Corner(c, r + 1) * (1 - fu) * fv +
                       Corner(c + 1, r + 1) * fu * fv);
    }

    /// <summary>
    /// A character at heightmap point (<paramref name="column"/>, <paramref name="row"/>), at height <paramref name="y"/>.
    /// </summary>
    static CharacterId SpawnAt(SimWorld world, double column, double row, float y)
    {
        var (x, z) = WorldLayout.FromSample(column, row);
        var at = new System.Numerics.Vector3((float)x, y, (float)z);
        return world.Characters.Spawn(new CharacterHot { Position = at, Health = 100 }, new CharacterCold { Name = "walker" }, 0);
    }

    /// <summary>
    /// A world with nothing in it, one thread.
    /// </summary>
    static SimWorld NewWorld() =>
        new(new WorldSettings { Seed = 3, Threads = 1, PublishSnapshots = false }, new OpenGroundWalkability((_, _) => 150));

    #endregion
}
