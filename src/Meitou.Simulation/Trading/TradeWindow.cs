using Meitou.Simulation.Items;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Trading;

/// <summary>
/// One seat's trade session (docs/simulation.md "Players"): the customer and trader, whether the window is open, the buy-back receipts and the view
/// the seat shows. Serial state of the <see cref="TradeSystem"/>, which keeps one per seat; a window never outlives its trade's parties.
/// </summary>
sealed class TradeWindow(PlayerSeat seat)
{
    /// <summary>
    /// The seat the session belongs to: its selection follows the customer, its faction's purse pays and earns.
    /// </summary>
    public PlayerSeat Seat { get; } = seat;

    /// <summary>
    /// The open trade's customer (none: no trade).
    /// </summary>
    public CharacterId Customer { get; set; } = CharacterId.None;

    /// <summary>
    /// The open trade's trader (none: no trade).
    /// </summary>
    public CharacterId Trader { get; set; } = CharacterId.None;

    /// <summary>
    /// Whether the trade window is open (the customer reached the trader).
    /// </summary>
    public bool Open { get; set; }

    /// <summary>
    /// Multiplayer time shared with conversations at this shop.
    /// </summary>
    internal TraderTime.Account? TraderAccount { get; set; }

    /// <summary>
    /// The trade stays with its customer until the player selects one of their characters after it opened (<see cref="TradeSystem"/> follows the
    /// selection): the original opens the talker's own window beside the trader's, whoever is selected (<c>FUN_1407918a0</c>, #1760).
    /// </summary>
    public bool HoldsCustomer { get; set; }

    /// <summary>
    /// The open trade's session (its buy-back receipts); closed and replaced when the trade closes.
    /// </summary>
    public TradeSession Session { get; private set; } = new();

    /// <summary>
    /// The view of the open trade published with the snapshot (seat 0's window only).
    /// </summary>
    public TradeView? View { get; set; }

    /// <summary>
    /// Ends the session: its receipts stop counting and the parties, the hold and the view go.
    /// </summary>
    public void Close(World world)
    {
        if (TraderAccount is { } account) world.TraderTime?.Close(account);
        TraderAccount = null;

        Session.Active = false;
        Session = new();

        Customer = Trader = CharacterId.None;
        Open = false;
        HoldsCustomer = false;
        View = null;
    }
}
