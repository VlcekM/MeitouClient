using Meitou.Game.DevTools;

namespace Meitou.Tests.Engine;

public class SweepFileTests
{
    [Fact]
    public void A_sweep_file_is_read_with_its_defaults_and_a_malformed_one_says_what_is_wrong()
    {
        var file = SweepFile.Parse("""
            {
              // tiers in order, Low again at the end
              "tiers": ["Low", "high", "Low"],
              "views": [{ "name": "sea", "pos": [93500, -109400], "pitch": 12, "zoom": 120, "yaw": 90 }],
              "hour": 10.8,
              "weather": "Default",
              "attribution": [{ "tiers": ["High"], "switches": ["Underwater view"] }],
              "capture": [{ "tier": "High", "view": "sea" }],
            }
            """, "ok.json");

        Assert.Equal([1, 3, 1], file.Tiers);
        Assert.Equal(new SweepView("sea", 93500, -109400, 12, 120, 90), file.Views[0]);
        Assert.Equal((300, 120), (file.Frames, file.StageFrames));
        Assert.Equal(new SweepSettle(), file.Settle);
        Assert.Equal(["sea"], file.Attributions[0].Views);
        Assert.Equal((3, "sea"), file.Captures[0]);

        var typo = Assert.Throws<ArgumentException>(() => SweepFile.Parse("""{ "tiers": ["High"], "veiws": [] }""", "typo.json"));
        Assert.Contains("typo.json", typo.Message);
        Assert.Contains("veiws", typo.Message);

        var view = Assert.Throws<ArgumentException>(() => SweepFile.Parse(
            """{ "tiers": ["High"], "views": [{ "name": "sea", "pos": [1, 2], "zoom": 100 }], "capture": [{ "tier": "High", "view": "lake" }] }""",
            "view.json"));
        Assert.Contains("capture view \"lake\" is not in views", view.Message);
    }
}
