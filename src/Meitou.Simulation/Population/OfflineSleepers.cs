using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Population;

/// <summary>
/// Puts the squads of a human faction no seat plays to sleep on a server, and wakes them when a seat plays it again (docs/simulation.md "Server
/// scaling", <b>Engine</b>). A sleeping squad is <see cref="Squad.Dormant"/>: it asks for no zones round it, so its place unloads when nobody else is
/// near, and the characters of an unloaded zone are not stepped. The squads it sleeps carry <see cref="Owner"/>, so a mod's own sleepers stay as the
/// mod left them, and a load wakes them (<see cref="SquadManagement.DropUnownedDormant"/>: no mod runs under this name), the time starting again.
/// </summary>
sealed class OfflineSleepers
{
    /// <summary>
    /// The <see cref="Squad.DormantOwner"/> of a squad the server put to sleep.
    /// </summary>
    public const string Owner = "meitou:server-sleep";

    /// <summary>
    /// The tick each seatless human faction (by <see cref="PlayerFaction.Index"/>) was first seen so.
    /// </summary>
    readonly Dictionary<int, long> _since = [];

    /// <summary>
    /// The factions whose squads are asleep.
    /// </summary>
    readonly HashSet<int> _asleep = [];

    /// <summary>
    /// Whether the squads asleep already (a save's) have been adopted (<see cref="Adopt"/>).
    /// </summary>
    bool _adopted;

    /// <summary>
    /// How many factions are asleep.
    /// </summary>
    public int AsleepCount => _asleep.Count;

    /// <summary>
    /// Whether <paramref name="faction"/> (a faction list place) has been put to sleep.
    /// </summary>
    public bool IsAsleep(int faction) => _asleep.Contains(faction);

    /// <summary>
    /// One look, in the population's check: each human faction with a seat is woken if it slept; each without one is put to sleep once it has been
    /// without a present seat (none, or every one <see cref="PlayerSeat.Away"/>) for <see cref="ServerScaling.OfflineSleepSeconds"/>.
    /// </summary>
    public void Step(World world, ServerScaling server)
    {
        if (!_adopted) Adopt(world);

        long after = (long)Math.Ceiling(server.OfflineSleepSeconds / world.TickSeconds);
        foreach (var faction in world.Players.Factions)
        {
            if (!faction.Exists) continue;

            if (world.Players.PresentSeatsOf(faction) > 0) Wake(world, faction);
            else if (server.OfflineSleepSeconds > 0 && Offline(world, faction) >= after) Sleep(world, faction);
        }
    }

    /// <summary>
    /// Takes up the squads a loaded game holds asleep under <see cref="Owner"/> (a load that did not wake them): their faction counts as asleep.
    /// </summary>
    void Adopt(World world)
    {
        _adopted = true;
        foreach (var squad in world.Squads.All)
        {
            if (squad.DormantOwner == Owner) _asleep.Add(squad.Faction);
        }
    }

    /// <summary>
    /// Wakes the squads the server put to sleep for <paramref name="faction"/>, and forgets how long it was without a seat.
    /// </summary>
    public void Wake(World world, PlayerFaction faction)
    {
        if (!_adopted) Adopt(world);

        _since.Remove(faction.Index);
        if (!_asleep.Remove(faction.Index)) return;

        foreach (var squad in world.Squads.All)
        {
            if (squad.Faction != faction.Index || squad.DormantOwner != Owner) continue;

            squad.Dormant = false;
            squad.DormantOwner = null;
        }
    }

    /// <summary>
    /// How many ticks <paramref name="faction"/> has been seen without a seat (0 the first time).
    /// </summary>
    long Offline(World world, PlayerFaction faction)
    {
        if (!_since.TryGetValue(faction.Index, out long since)) _since[faction.Index] = since = world.Tick;

        return world.Tick - since;
    }

    /// <summary>
    /// Puts every squad of <paramref name="faction"/> that is awake to sleep; a squad a mod put to sleep stays its.
    /// </summary>
    void Sleep(World world, PlayerFaction faction)
    {
        if (!_asleep.Add(faction.Index)) return;

        foreach (var squad in world.Squads.All)
        {
            if (squad.Faction != faction.Index || squad.Dormant) continue;

            squad.Dormant = true;
            squad.DormantOwner = Owner;
        }
    }
}
