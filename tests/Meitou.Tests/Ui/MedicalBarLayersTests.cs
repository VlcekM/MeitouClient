using Meitou.Game;
using Meitou.Game.Ui.Hud;
using Meitou.Game.Ui.Kit;

namespace Meitou.Tests.Ui;

/// <summary>
/// The Meitou inspector's medical bar layers (<see cref="MedicalBarLayers.Plan"/>): as the original's row (docs/game/ui-screens.md, the
/// <c>Crushed</c> layer over the green at full width), a stump or a crushed limb shows the crushed skin's X pattern across the whole bar, on top.
/// </summary>
public class MedicalBarLayersTests
{
    /// <summary>
    /// A severed arm: no life left, the hurt fill at full width, the Crushed layer set (limb state 1).
    /// </summary>
    static readonly PlayerInterface.MedicalRow Stump = new("Left Arm", -1f, -1f, 1f, "-80", "", false) { White = 0, Crushed = true };

    /// <summary>
    /// A cut arm at half its health.
    /// </summary>
    static readonly PlayerInterface.MedicalRow Cut = new("Left Arm", 0.5f, 0.6f, 1f, "40", "", false) { White = 0.5f };

    /// <summary>
    /// The plan of <paramref name="row"/>'s bar with the life at its green.
    /// </summary>
    static MedicalBarFill[] Plan(PlayerInterface.MedicalRow row)
    {
        var spec = InspectorDock.ToSpec(row);
        var layers = new MedicalBarFill[MedicalBarLayers.Max];
        int count = MedicalBarLayers.Plan(spec, spec.LifeFrac, layers);
        return layers[..count];
    }

    /// <summary>
    /// A stump's bar ends with the Crushed layer over the whole bar, and keeps the hurt fill under it rather than in its place.
    /// </summary>
    [Fact]
    public void StumpDrawsTheCrossesOverTheWholeBarOnTop()
    {
        var layers = Plan(Stump);

        Assert.Equal(new MedicalBarFill(MedicalBarLayer.Crushed, 1f), layers[^1]);
        Assert.Contains(new MedicalBarFill(MedicalBarLayer.Hurt, 1f), layers);
    }

    /// <summary>
    /// A crushed limb with health left still shows its crosses above the life fill.
    /// </summary>
    [Fact]
    public void CrushedLimbDrawsTheCrossesAboveTheLife()
    {
        var layers = Plan(Cut with { Crushed = true });

        int life = Array.FindIndex(layers, l => l.Layer == MedicalBarLayer.Life);
        int crushed = Array.FindIndex(layers, l => l.Layer == MedicalBarLayer.Crushed);
        Assert.InRange(life, 0, crushed - 1);
    }

    /// <summary>
    /// A limb that is only cut has no crosses.
    /// </summary>
    [Fact]
    public void CutLimbHasNoCrosses()
    {
        Assert.DoesNotContain(Plan(Cut), l => l.Layer == MedicalBarLayer.Crushed);
    }
}
