using Meitou.Modding;
using Meitou.Simulation.Player;

namespace Meitou.Tests.Modding;

/// <summary>
/// The code mods' Highlight range filters (docs/modding.md "Highlight range"): each in load order gets the one before's answer, a faulted one is
/// skipped from then on, and the last answer is kept within 0 to <see cref="PlayerSeat.MaxModdedHighlightReach"/>.
/// </summary>
public class ModHighlightReachTests
{
    [Fact]
    public void Without_filters_the_setting_is_the_range()
    {
        Assert.Equal(1500f, ModHost.FilterHighlightReach([], 1500));
    }

    [Fact]
    public void Each_filter_gets_the_one_before_its_answer()
    {
        var seen = new List<float>();
        ModHighlightReach[] filters =
        [
            new("a.mod", r => { seen.Add(r); return r * 3; }),
            new("b.mod", r => { seen.Add(r); return r + 500; }),
        ];

        Assert.Equal(3500f, ModHost.FilterHighlightReach(filters, 1000));
        Assert.Equal(new[] { 1000f, 3000f }, seen);
    }

    [Fact]
    public void The_answer_is_kept_within_the_modded_range()
    {
        Assert.Equal(PlayerSeat.MaxModdedHighlightReach, ModHost.FilterHighlightReach([new("a.mod", r => r * 100)], 4000));
        Assert.Equal(0f, ModHost.FilterHighlightReach([new("a.mod", _ => -10)], 1000));
    }

    [Fact]
    public void A_filter_that_throws_or_answers_no_number_is_not_called_again()
    {
        int calls = 0;
        var throws = new ModHighlightReach("a.mod", _ => { calls++; throw new InvalidOperationException("broken"); });
        var nan = new ModHighlightReach("b.mod", _ => float.NaN);
        var doubles = new ModHighlightReach("c.mod", r => r * 2);
        ModHighlightReach[] filters = [throws, nan, doubles];

        Assert.Equal(2000f, ModHost.FilterHighlightReach(filters, 1000));
        Assert.Equal(2000f, ModHost.FilterHighlightReach(filters, 1000));
        Assert.Equal(1, calls);
        Assert.True(throws.Faulted);
        Assert.True(nan.Faulted);
        Assert.False(doubles.Faulted);
    }

    [Fact]
    public void The_seat_takes_a_modded_range_the_setting_could_not()
    {
        Assert.Equal(0f, PlayerSeat.ClampModdedHighlightReach(0));
        Assert.Equal(12000f, PlayerSeat.ClampModdedHighlightReach(12000));
        Assert.Equal(PlayerSeat.MaxModdedHighlightReach, PlayerSeat.ClampModdedHighlightReach(1e9f));
        Assert.Equal(PlayerSeat.DefaultHighlightReach, PlayerSeat.ClampModdedHighlightReach(float.PositiveInfinity));
        Assert.Equal(PlayerSeat.MaxHighlightReach, PlayerSeat.ClampHighlightReach(12000));
    }
}
