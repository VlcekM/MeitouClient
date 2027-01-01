namespace Meitou.Simulation.Player;

/// <summary>
/// Property transactions grouped by direction and purpose between deliveries to a faction.
/// </summary>
internal enum PropertyPayment
{
    /// <summary>
    /// Daily property upkeep deducted.
    /// </summary>
    Upkeep,


    /// <summary>
    /// Recurring rent deducted from a tenant.
    /// </summary>
    Rent,

    /// <summary>
    /// Recurring rent credited to a landlord.
    /// </summary>
    RentIncome,
}

/// <summary>
/// The messages posted to one human faction since its host last took them (docs/simulation.md "Players"): what <see cref="World.Post(string)"/>
/// and its faction-addressed forms put in it. The host that shows a faction's messages takes them between ticks.
/// </summary>
internal sealed class FactionMessages
{
    /// <summary>
    /// The most messages kept for a host that has not taken them (a faction no host shows keeps only the newest).
    /// </summary>
    const int KeptUntaken = 1000;

    /// <summary>
    /// The messages not taken yet, oldest first.
    /// </summary>
    readonly List<string> _messages = [];

    /// <summary>
    /// One pending receipt per payment kind, under the same lock as the ordinary notices.
    /// </summary>
    readonly Dictionary<PropertyPayment, long> _payments = [];

    /// <summary>
    /// Notify both sides of an automatic rental renewal on a server.
    /// </summary>
    internal static void RentPaid(World world, PlayerFaction tenant, PlayerFaction landlord, long amount)
    {
        if (world.Settings.Server is null) return;

        tenant.Messages.Payment(PropertyPayment.Rent, amount);
        RentReceived(world, landlord, amount);
    }

    /// <summary>
    /// Notify the landlord alone of a rent payment on a server.
    /// </summary>
    internal static void RentReceived(World world, PlayerFaction landlord, long amount)
    {
        if (world.Settings.Server is not null) landlord.Messages.Payment(PropertyPayment.RentIncome, amount);
    }

    /// <summary>
    /// Combine simultaneous payments so buying a stack of items does not queue a notice for every item.
    /// </summary>
    internal void Payment(PropertyPayment kind, long amount)
    {
        if (amount <= 0) return;

        lock (_messages)
        {
            long previous = _payments.GetValueOrDefault(kind);
            _payments[kind] = previous > long.MaxValue - amount ? long.MaxValue : previous + amount;
        }
    }

    /// <summary>
    /// Format the actual amount transferred for the payer or recipient.
    /// </summary>
    static string Receipt(PropertyPayment kind, long amount) => kind switch
    {
        PropertyPayment.Upkeep => Loc.Tr("Paid c.{1,num} in upkeep.", amount),
        PropertyPayment.Rent => Loc.Tr("Paid c.{1,num} in rent.", amount),
        PropertyPayment.RentIncome => Loc.Tr("Received c.{1,num} in rent.", amount),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    /// <summary>
    /// Adds a message; serial phases only (a lock keeps a take from the host's thread whole).
    /// </summary>
    public void Post(string message)
    {
        lock (_messages)
        {
            _messages.Add(message);
            if (_messages.Count > KeptUntaken) _messages.RemoveRange(0, _messages.Count - KeptUntaken);
        }
    }

    /// <summary>
    /// Takes the messages posted since the last call.
    /// </summary>
    public IReadOnlyList<string> Take()
    {
        lock (_messages)
        {
            foreach (var (kind, amount) in _payments) _messages.Add(Receipt(kind, amount));
            _payments.Clear();

            if (_messages.Count == 0) return [];

            string[] all = [.. _messages];
            _messages.Clear();
            return all;
        }
    }
}
