using Meitou.Simulation.Navigation;

namespace Meitou.Tests.Navigation;

/// <summary>
/// The dedicated loop can shed speculative work without stopping automatic builds, even under sustained pressure.
/// </summary>
public class NavBackgroundBudgetTests
{
    /// <summary>
    /// The budget follows cadence changes, tolerates small fluctuations at the pressure mark and releases on pause.
    /// </summary>
    [Fact]
    public void Pressure_follows_actual_step_budget_and_clears_on_pause()
    {
        var budget = new NavBackgroundBudget();
        const double step = 1000d / 15;

        budget.Observe(54, step);
        Assert.False(budget.Limited);

        budget.Observe(56, step);
        Assert.True(budget.Limited);
        budget.Observe(54, step);
        Assert.True(budget.Limited);
        budget.Observe(49, step);
        Assert.False(budget.Limited);

        budget.Observe(29, step / 2);
        Assert.True(budget.Limited);
        budget.Observe(null, step / 2);
        Assert.False(budget.Limited);
    }

    /// <summary>
    /// First gate labelling stays immediate and background submissions retain finite deadlines even when the server keeps missing its budget.
    /// </summary>
    [Fact]
    public void Optional_jobs_keep_progressing_under_continuous_pressure()
    {
        var budget = new NavBackgroundBudget();
        budget.Observe(80, 1000d / 15);

        Assert.Equal(0, budget.PrebakeLimit(3, 0.9));
        Assert.Equal(1, budget.PrebakeLimit(3, 1));
        Assert.False(budget.RefreshDue(3));
        Assert.True(budget.RefreshDue(4));
        Assert.Equal(10d, budget.RelabelInterval(10, haveLabels: false));
        Assert.Equal(15d, budget.RelabelInterval(10, haveLabels: true));

        budget.Observe(30, 1000d / 15);
        Assert.Equal(3, budget.PrebakeLimit(3, 0.1));
        Assert.True(budget.RefreshDue(1));
        Assert.Equal(10d, budget.RelabelInterval(10, haveLabels: true));
    }
}
