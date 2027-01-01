using Meitou.Data.Ui;
using Meitou.Game.Ui.Kit;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Quantity arrows shared by the crafting queue and the bill editor.
/// </summary>
internal static class CraftBillQuantity
{
    /// <summary>
    /// Draws both arrows and returns the signed change for this click, or zero when neither was clicked.
    /// </summary>
    internal static int DrawButtons(KitCanvas canvas, ulong upId, UiRect up, ulong downId, UiRect down)
    {
        bool increase = canvas.ForgedChevronButton(upId, up, up: true, tooltip: Loc.Tr("Click +1  |  Shift +10  |  Ctrl+Shift +100"));
        bool decrease = canvas.ForgedChevronButton(downId, down, up: false, tooltip: Loc.Tr("Click -1  |  Shift -10  |  Ctrl+Shift -100"));
        if (!increase && !decrease) return 0;

        return Delta(increase, canvas.Input.ShiftHeld, canvas.Input.CtrlHeld);
    }

    /// <summary>
    /// Ctrl only changes the step when Shift is held.
    /// </summary>
    internal static int Delta(bool increase, bool shift, bool ctrl)
    {
        int step = (shift, ctrl) switch
        {
            (true, true) => 100,
            (true, false) => 10,
            _ => 1,
        };

        return increase ? step : -step;
    }
}
