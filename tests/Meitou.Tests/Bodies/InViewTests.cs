using System.Numerics;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Data.Ogre;
using Meitou.Simulation.Bodies;

namespace Meitou.Tests.Bodies;

/// <summary>
/// Which characters count as on screen (<see cref="MedicalClock.OnScreen(CameraViewCommand, Vector3, bool, float)"/>, docs/game/game-loop.md
/// "Update time off screen"): the edges of the picture for a small, a large and a gigantic body, and the body sizes the test is given.
/// </summary>
public sealed class InViewTests
{
    /// <summary>
    /// The radii of a person, a Beak Thing and a Leviathan: 1.5 x the largest half extent of the body mesh.
    /// </summary>
    const float Person = 14.59f, BeakThing = 56.29f, Leviathan = 163.68f;

    /// <summary>
    /// How far inside or outside a limit the tested places are.
    /// </summary>
    const float Step = 0.5f;

    /// <summary>
    /// Frustum clip distances, NPC view range, and the raised height tested alongside feet.
    /// </summary>
    const float NearClip = 5, FarClip = 5000, NpcRange = 3000, RaisedPoint = 18;

    /// <summary>
    /// Half the vertical and half the horizontal angle of the picture (45 degrees high, 16:9).
    /// </summary>
    static readonly float HalfHeight = MathF.PI / 8, HalfWidth = MathF.Atan(MathF.Tan(MathF.PI / 8) * 16 / 9);

    /// <summary>
    /// Camera eye position used by <see cref="View"/>.
    /// </summary>
    static readonly Vector3 Eye = new(100, 200, 300);

    /// <summary>
    /// A level camera looking along +Z.
    /// </summary>
    static readonly CameraViewCommand View = new(Eye, Vector3.UnitZ, MathF.PI / 4, 16f / 9, NpcRange) { Tick = 0, FarClip = FarClip };

    /// <summary>
    /// Verifies each frustum plane (left, right, top, bottom, near, far) cuts cleanly at the body sphere's radius.
    /// </summary>
    [Theory]
    [InlineData(Person)]
    [InlineData(BeakThing)]
    [InlineData(Leviathan)]
    public void A_character_is_on_screen_until_its_sphere_is_wholly_outside_an_edge(float radius)
    {
        var raised = new Vector3(0, RaisedPoint, 0);
        var (sinW, cosW) = MathF.SinCos(HalfWidth);
        var (sinH, cosH) = MathF.SinCos(HalfHeight);

        AssertEdge("left", new Vector3(-sinW, 0, cosW) * 1000, new Vector3(-cosW, 0, -sinW), radius);
        AssertEdge("right", new Vector3(sinW, 0, cosW) * 1000, new Vector3(cosW, 0, -sinW), radius);

        // Above the picture the feet leave it last, below it the raised point.
        AssertEdge("top", new Vector3(0, sinH, cosH) * 1000, new Vector3(0, cosH, -sinH), radius);
        AssertEdge("bottom", new Vector3(0, -sinH, cosH) * 1000 - raised, new Vector3(0, -cosH, -sinH), radius);

        AssertEdge("near", new Vector3(0, 0, NearClip), -Vector3.UnitZ, radius);
        AssertEdge("far", new Vector3(0, 0, FarClip), Vector3.UnitZ, radius);
    }

    /// <summary>
    /// Verifies NPC view range is measured from the feet and bypassed for gigantic races.
    /// </summary>
    [Fact]
    public void The_view_range_is_measured_from_the_feet_and_skipped_for_a_gigantic_race()
    {
        var inside = Eye + new Vector3(0, 0, NpcRange - Step);
        var outside = Eye + new Vector3(0, 0, NpcRange + Step);

        Assert.True(MedicalClock.OnScreen(View, inside, gigantic: false, Person));
        Assert.False(MedicalClock.OnScreen(View, outside, gigantic: false, Person));
        Assert.True(MedicalClock.OnScreen(View, outside, gigantic: true, Leviathan));
    }

    /// <summary>
    /// The half extents read from the running original (1.0.65) for the same meshes.
    /// </summary>
    [Theory, Slow]
    [InlineData("Greenlander", 9.7272f)]
    [InlineData("Beak Thing", 37.5258f)]
    [InlineData("Leviathan", 109.1221f)]
    public void A_body_is_as_large_as_in_the_original(string race, float halfExtent)
    {
        Assert.SkipWhen(InstallData.Install is null, "no Kenshi install");

        var db = InstallData.BaseGame!;
        var rigs = CharacterRigs.For(db, new AssetLocator(InstallData.Install!));
        var record = db.OfType(FcsRecordType.Race).Single(r => r.Name == race);

        Assert.Equal(halfExtent, rigs.BodyExtent(record.GetPath("male mesh"))!.Value, 0.001f);
    }

    /// <summary>
    /// Checks both sides of one limit: a character <paramref name="radius"/> beyond <paramref name="edge"/> (a place on the plane, from the eye)
    /// along <paramref name="outward"/>, its normal.
    /// </summary>
    static void AssertEdge(string name, Vector3 edge, Vector3 outward, float radius)
    {
        var limit = Eye + edge + outward * radius;

        Assert.True(MedicalClock.OnScreen(View, limit - outward * Step, gigantic: true, radius), $"{name}: just inside, radius {radius}");
        Assert.False(MedicalClock.OnScreen(View, limit + outward * Step, gigantic: true, radius), $"{name}: just outside, radius {radius}");
    }
}
