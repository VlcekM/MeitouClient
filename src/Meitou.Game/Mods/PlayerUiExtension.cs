using Meitou.Game.Ui;

namespace Meitou.Modding;

/// <summary>
/// Shared actions for the original in-game layouts and UI extensions.
/// </summary>
sealed class PlayerUiExtension(Action<string, string> command) : IUiExtension
{
    /// <summary>
    /// The extension id of Meitou's own shared actions.
    /// </summary>
    public string Id => "meitou";

    /// <summary>
    /// Registers the shared actions (the speed buttons, the panels and orders) that run the host's commands.
    /// </summary>
    public void Register(UiRegistration r)
    {
        for (int i = 0; i < 4; i++)
        {
            int index = i;
            r.RegisterAction($"speed.{i}", _ => command($"speed:{index}", ""));
        }

        // Every "meitou:" action a control of the Faithful interface names: a press on one missing here does nothing.
        string[] names = new[]
        {
            "inventory", "stats", "squad", "stop", "medic", "rescue", "member", "context", "extendedstats", "floor-up", "floor-down", "build",
            "job-remove", "job-reach", "prospect", "building-buy", "building-clear-camp", "building-dismantle", "building-pause", "building-doors",
            "building-locks", "building-public", "building-public-use", "building-trade-access", "building-upgrade", "building-downgrade",
            "building-put-priority", "building-take-priority", "building-rename", "building-shop", "building-shop-stock", "building-sign",
            "machine-power", "machine-battery", "machine-incinerate", "tutorial", "help",
            Game.Multiplayer.HubWindow.OpenAction, Game.Building.PropertyGifts.GiveAction, Game.Building.PropertyGifts.WithdrawAction, Game.Building.PropertyGifts.ClaimAction,
            Game.Building.PropertyGifts.SellAction, Game.Building.PropertyGifts.UnlistAction, Game.Building.PropertyGifts.BuyListedAction,
            Game.Building.PropertyGifts.RentOutAction,
            Game.Building.HouseLeaseLines.EndAction,
            Game.Building.HouseReclaimLines.ReclaimAction, Game.Building.HouseReclaimLines.CancelAction, Game.Building.HouseReclaimLines.GateAction,
            Game.Building.InnRentalLines.SetRentAction, Game.Building.InnRentalLines.LinkAction, Game.Building.InnRentalLines.UnlinkAction,
            Game.Building.InnRentalLines.RentAction, Game.Building.InnRentalLines.EndAction,
            Game.Building.BuildingModButtons.Action, Game.Building.BuildingModButtons.BarAction, CharacterModLines.Action, JobModButtons.Action,
        };
        foreach (string name in names)
            r.RegisterAction(name, c => command(name, c.Argument));

        IEnumerable<string> orders = Enum.GetNames<Simulation.Player.CharacterOrders>().Where(n => n != "None").Select(n => "order." + n);
        foreach (string name in orders.Concat(["runspeed.-1", "runspeed.1"]))
            r.RegisterAction(name, c => command(name, c.Argument));
    }
}