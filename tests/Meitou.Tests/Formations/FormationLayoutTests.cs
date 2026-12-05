using System.Numerics;
using Meitou.Game.Formations;
using Meitou.Simulation.Movement.Formations;

namespace Meitou.Tests.Formations;

/// <summary>
/// The formation's places (docs/game/formations.md "Layout"): one rank along the drag, spacing growing with its length within the limits, extra ranks
/// behind on the squad's side when the line is short, and characters taking places without crossing.
/// </summary>
public sealed class FormationLayoutTests
{
    [Fact]
    public void A_long_enough_drag_puts_everyone_in_one_rank_spread_evenly_along_it()
    {
        var layout = FormationLayout.Of(new(0, 0), new(60, 0), 4, rear: new(30, -50));

        Assert.Equal([4], layout.Ranks);
        Assert.Equal(20, layout.Spacing, 3);
        Assert.Equal([new(0, 0), new(20, 0), new(40, 0), new(60, 0)], layout.Places);
    }

    [Fact]
    public void A_longer_drag_spaces_the_characters_further_apart()
    {
        var shorter = FormationLayout.Of(new(0, 0), new(30, 0), 4, new(15, -50));
        var longer = FormationLayout.Of(new(0, 0), new(90, 0), 4, new(45, -50));

        Assert.True(longer.Spacing > shorter.Spacing);
    }

    [Fact]
    public void The_spacing_stops_at_its_widest_and_the_line_stays_centred_on_the_drag()
    {
        var layout = FormationLayout.Of(new(0, 0), new(1000, 0), 3, new(500, -50));

        Assert.Equal(FormationLayout.MaxSpacing, layout.Spacing, 3);
        Assert.Equal(new Vector2(500, 0), layout.Places[1]);
    }

    [Fact]
    public void A_short_drag_adds_ranks_behind_the_front_on_the_side_the_squad_comes_from()
    {
        var layout = FormationLayout.Of(new(0, 0), new(FormationLayout.MinSpacing * 2, 0), 5, rear: new(0, -100));

        Assert.Equal([3, 2], layout.Ranks);
        Assert.Equal(new Vector2(0, -1), layout.Back);
        Assert.All(layout.Places.Skip(3), p => Assert.True(p.Y < 0));
    }

    [Fact]
    public void No_two_places_are_closer_than_the_least_spacing()
    {
        var layout = FormationLayout.Of(new(0, 0), new(3, 4), 9, new(-20, 0));

        foreach (var a in layout.Places)
            foreach (var b in layout.Places)
                if (a != b) Assert.True(Vector2.Distance(a, b) >= FormationLayout.MinSpacing - 1e-3f);
    }

    [Fact]
    public void Characters_keep_their_order_along_the_front_so_their_paths_do_not_cross()
    {
        var layout = FormationLayout.Of(new(0, 0), new(60, 0), 3, new(30, -50));
        Vector2[] standing = [new(55, -40), new(5, -40), new(30, -40)];

        Assert.Equal([2, 0, 1], layout.Assign(standing));
    }

    [Fact]
    public void The_characters_nearest_the_front_fill_the_front_rank()
    {
        var layout = FormationLayout.Of(new(0, 0), new(FormationLayout.MinSpacing, 0), 4, new(0, -100));
        Vector2[] standing = [new(0, -90), new(0, -10), new(8, -95), new(8, -12)];

        var slots = layout.Assign(standing);

        Assert.True(slots[1] < 2 && slots[3] < 2);
        Assert.True(slots[0] >= 2 && slots[2] >= 2);
    }

    [Fact]
    public void A_beast_takes_the_room_of_its_body_in_the_line()
    {
        var layout = FormationLayout.Of(new(0, 0), new(32, 0), [4f, 12f, 4f], new(16, -50));

        Assert.Equal([3], layout.Ranks);
        Assert.Equal([new(0, 0), new(16, 0), new(32, 0)], layout.Places);
        Assert.Equal([4f, 12f, 4f], layout.Radii);
    }

    [Fact]
    public void The_drags_spare_length_goes_into_even_gaps_between_bodies()
    {
        var layout = FormationLayout.Of(new(0, 0), new(52, 0), [4f, 12f, 4f], new(26, -50));

        Assert.Equal([new(0, 0), new(26, 0), new(52, 0)], layout.Places);
        Assert.Equal(FormationLayout.MinSpacing + 10, layout.Spacing, 3);
    }

    [Fact]
    public void A_rank_of_beasts_stands_back_by_the_largest_bodies_of_both_ranks()
    {
        var layout = FormationLayout.Of(new(0, 0), new(24, 0), [4f, 4f, 12f, 12f], new(12, -50));

        Assert.Equal([2, 2], layout.Ranks);
        Assert.Equal(new Vector2(-8, -24), layout.Places[2]);
        Assert.Equal(new Vector2(32, -24), layout.Places[3]);
    }

    [Fact]
    public void Fewer_beasts_than_people_fit_in_the_front_rank_of_a_drag()
    {
        var people = FormationLayout.Of(new(0, 0), new(40, 0), [4f, 4f, 4f, 4f, 4f, 4f], new(20, -50));
        var bulls = FormationLayout.Of(new(0, 0), new(40, 0), [12f, 12f, 12f, 12f, 12f, 12f], new(20, -50));

        Assert.Equal(6, people.Ranks[0]);
        Assert.Equal(2, bulls.Ranks[0]);
    }

    [Theory]
    [InlineData(10f)]
    [InlineData(30f)]
    [InlineData(200f)]
    public void No_two_bodies_overlap_whatever_their_sizes(float length)
    {
        float[] radii = [4, 12, 4, 7, 16, 4, 4, 9, 4];
        var layout = FormationLayout.Of(new(0, 0), new(length, 0), radii, new(0, -50));

        for (int a = 0; a < radii.Length; a++)
            for (int b = a + 1; b < radii.Length; b++)
                Assert.True(Vector2.Distance(layout.Places[a], layout.Places[b]) >= layout.Radii[a] + layout.Radii[b] - 1e-3f, $"{a} and {b}");
    }

    [Fact]
    public void Arranging_people_gives_each_the_place_assign_would()
    {
        Vector2[] standing = [new(50, -30), new(0, -30), new(25, -10), new(10, -60)];
        var layout = FormationLayout.Of(new(0, 0), new(FormationLayout.MinSpacing * 2, 0), 4, new(0, -100));
        var slots = layout.Assign(standing);

        var arranged = FormationLayout.Arrange(new(0, 0), new(FormationLayout.MinSpacing * 2, 0), standing, [4f, 4f, 4f, 4f], new(0, -100));

        for (int i = 0; i < standing.Length; i++) Assert.Equal(layout.Places[slots[i]], arranged.Places[i]);
    }

    [Fact]
    public void Arranging_keeps_each_characters_own_radius_with_its_place()
    {
        Vector2[] standing = [new(30, -20), new(0, -20)];
        var layout = FormationLayout.Arrange(new(0, 0), new(16, 0), standing, [12f, 4f], new(8, -50));

        Assert.Equal([12f, 4f], layout.Radii);
        Assert.True(layout.Places[1].X < layout.Places[0].X);
        Assert.Equal(16, Vector2.Distance(layout.Places[0], layout.Places[1]), 3);
    }
}
