using System.Numerics;
using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Data.Ogre;
using Meitou.Game.Rendering.Characters;
using Meitou.Game.Rendering.Frame;

namespace Meitou.Tests.Rendering;

/// <summary>
/// Hidden body regions (docs/characters.md "Hidden body regions"): which region each vertex of the game's human bodies is marked with, and how the
/// marks pack with the limb, part and head bits.
/// </summary>
public sealed class BodyRegionTests
{
    /// <summary>
    /// On the base game's male and female human bodies every region marks vertices where it should be: the head's carry the head bit, the left
    /// side's are on the other side from the right's, the chest's and belly's front lie ahead of their back, the hands below the forearms below the
    /// upper arms (in the bind pose's T the arms are level, so by distance from the middle), the feet below the shins below the thighs.
    /// </summary>
    [Theory]
    [Slow]
    [InlineData(false)]
    [InlineData(true)]
    public void HumanBodyRegionsSitWhereTheyShould(bool female)
    {
        Assert.SkipWhen(InstallData.BaseGame is null, "No Kenshi install");
        var (centres, counts, heads, headCount) = Regions(female);

        string table = string.Join(", ", Enum.GetValues<BodyRegion>().Select(r => $"{r} {counts[(int)r]} at {centres[(int)r]:0.0}"));
        foreach (var region in Enum.GetValues<BodyRegion>()) Assert.True(counts[(int)region] > 20, $"{region} marks few vertices: {table}");
        Assert.Equal(headCount, heads);

        Vector3 At(BodyRegion r) => centres[(int)r];
        Assert.True(At(BodyRegion.ChestFront).Z > At(BodyRegion.ChestBack).Z, table);
        Assert.True(At(BodyRegion.BellyFront).Z > At(BodyRegion.LowerBack).Z, table);
        Assert.True(At(BodyRegion.Head).Y > At(BodyRegion.Neck).Y && At(BodyRegion.Neck).Y > At(BodyRegion.ChestFront).Y, table);
        Assert.True(At(BodyRegion.ChestBack).Y > At(BodyRegion.LowerBack).Y && At(BodyRegion.LowerBack).Y > At(BodyRegion.Pelvis).Y, table);
        Assert.True(MathF.Sign(At(BodyRegion.LeftHand).X) == -MathF.Sign(At(BodyRegion.RightHand).X), table);
        Assert.True(MathF.Sign(At(BodyRegion.LeftFoot).X) == -MathF.Sign(At(BodyRegion.RightFoot).X), table);
        Assert.True(MathF.Sign(At(BodyRegion.LeftHand).X) == MathF.Sign(At(BodyRegion.LeftFoot).X), table);

        foreach (var (upper, lower, end) in new[]
        {
            (BodyRegion.LeftUpperArm, BodyRegion.LeftForearm, BodyRegion.LeftHand),
            (BodyRegion.RightUpperArm, BodyRegion.RightForearm, BodyRegion.RightHand),
        })
        {
            Assert.True(At(upper).Y > At(lower).Y && At(lower).Y > At(end).Y, table);
        }

        foreach (var (upper, lower, end) in new[]
        {
            (BodyRegion.LeftThigh, BodyRegion.LeftShin, BodyRegion.LeftFoot),
            (BodyRegion.RightThigh, BodyRegion.RightShin, BodyRegion.RightFoot),
        })
        {
            Assert.True(At(upper).Y > At(lower).Y && At(lower).Y > At(end).Y, table);
        }
    }

    /// <summary>
    /// The base game's human body of one sex marked as the game marks it: each region's vertex count and centre in the bind pose, and how many of
    /// the head region's and of all vertices carry the head bit.
    /// </summary>
    static (Vector3[] Centres, int[] Counts, int HeadRegionHeads, int Heads) Regions(bool female)
    {
        var db = InstallData.BaseGame!;
        var root = InstallData.Install!.Root;
        var look = CharacterAppearance.Build(db, root, "Greenlander", new CharacterOptions { Female = female, Naked = true });
        var meshPath = Path.Combine(root, look.BodyMesh!);
        var mesh = OgreMeshReader.ReadFile(meshPath);
        var skeletonFile = Directory.EnumerateFiles(Path.Combine(root, "data"), Path.GetFileName(mesh.SkeletonName!), SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal)
            .First();
        var skeleton = OgreSkeletonReader.ReadFile(skeletonFile);
        var model = Model.Build(mesh, skeleton.Bones.Max(b => b.Handle) + 1);
        CharacterContent.MarkBody(model, CharacterContent.LimbHideOf(db, look, new SkeletonRig(skeleton)), null);

        int regions = Enum.GetValues<BodyRegion>().Length;
        var sums = new Vector3[regions];
        var counts = new int[regions];
        int headRegionHeads = 0, heads = 0;
        foreach (var part in model.Parts)
        {
            foreach (var v in part.Vertices)
            {
                int marks = (int)(v.Colour.Y + 0.5f);
                bool head = (marks & CharacterContent.HeadBit) != 0;
                if (head) heads++;

                int region = ((marks >> CharacterContent.RegionShift) & 31) - 1;
                if (region < 0) continue;

                sums[region] += v.Position;
                counts[region]++;
                if (head && region == (int)BodyRegion.Head) headRegionHeads++;
            }
        }

        var centres = sums.Select((s, i) => counts[i] == 0 ? Vector3.Zero : s / counts[i]).ToArray();
        return (centres, counts, headRegionHeads, heads);
    }
}
