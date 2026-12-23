using System.Numerics;
using Meitou.Simulation;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Player;
using Meitou.Simulation.Replication;
using Meitou.Tests.Simulation;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Replication;

/// <summary>
/// The synthetic town run as a server with two clans on different factions (seats 1 and 2), and what the replication tests do to it: send after each
/// tick, teleport characters across zones, put one to sneak and have a rival's character spot it. The aggro system runs too: the rival clan's
/// characters spot the sneaker through their own meters as well (<see cref="SecondDetects"/>).
/// </summary>
sealed class ReplicaScene : IDisposable
{
    /// <summary>
    /// The id of the second clan.
    /// </summary>
    const string SecondClan = "second-clan";

    /// <summary>
    /// The server's world.
    /// </summary>
    public SimWorld World { get; }

    /// <summary>
    /// The first clan's seat.
    /// </summary>
    public PlayerSeat First { get; }

    /// <summary>
    /// The second clan's seat.
    /// </summary>
    public PlayerSeat Second { get; }

    /// <summary>
    /// The send of the last tick (null before the first).
    /// </summary>
    public ReplicationSend? Send { get; private set; }

    /// <summary>
    /// A server world with two seated clans, ticked a few times.
    /// </summary>
    public ReplicaScene()
    {
        var (world, _, _, _) = ServerTown.Started(ServerScaling.Default, threads: 2);
        World = world;
        First = ServerTown.JoinClan(world);
        ServerTown.Give(world, new SeatJoinCommand(SecondClan, "Second", "Test start") { Tick = world.Tick });
        Second = world.Players.Seats[^1];
        World.RunTicks(3);
    }

    /// <summary>
    /// How far a character is moved to leave its zone: more than a zone's width.
    /// </summary>
    const float ZoneHop = 5000;

    /// <summary>
    /// The first clan's character that sneaks from tick 10.
    /// </summary>
    public CharacterId Sneaker => Members(First)[0];

    /// <summary>
    /// The first clan's character that goes a zone away at tick 5 and back at tick 40.
    /// </summary>
    public CharacterId Walker => Members(First)[1];

    /// <summary>
    /// The second clan's character that the script has spot the sneaker from tick 60 to 74.
    /// </summary>
    public CharacterId Looker => Members(Second)[0];

    /// <summary>
    /// Whether the script has the second clan's looker spot the sneaker at <paramref name="tick"/> (<see cref="Perform"/>).
    /// </summary>
    public static bool IsSpotted(int tick) => tick is >= 60 and < 75;

    /// <summary>
    /// What the script does before the tick <paramref name="tick"/> runs: the first seat selects its squad, the walker goes a zone away and back, the
    /// sneaker sneaks and is spotted by the rival's looker, again before each tick of the window (the looker's own look may replace the entry).
    /// </summary>
    public void Perform(int tick)
    {
        if (tick == 2) World.Commands.Enqueue(new SelectCommand([.. Members(First)]) { Tick = World.Tick, Seat = First.Id });
        if (tick == 5) Teleport(Walker, new Vector3(ZoneHop, 0, 0));
        if (tick == 40) Teleport(Walker, new Vector3(-ZoneHop, 0, 0));
        if (tick == 10) Sneak(Sneaker);
        if (IsSpotted(tick)) Spot(Sneaker, Looker, true);
        if (tick == 75) Spot(Sneaker, Looker, false);
    }

    /// <summary>
    /// Ends the world.
    /// </summary>
    public void Dispose() => World.Dispose();

    /// <summary>
    /// Runs a tick and encodes its send.
    /// </summary>
    public ReplicationSend Tick()
    {
        World.RunTicks(1);
        return Send = ReplicationSend.Encode(World, Send);
    }

    /// <summary>
    /// The members of a seat's squad.
    /// </summary>
    public IReadOnlyList<CharacterId> Members(PlayerSeat seat) => World.Squads.Find(seat.Squad)!.Members;

    /// <summary>
    /// Moves a character by <paramref name="by"/> at the next tick.
    /// </summary>
    public void Teleport(CharacterId id, Vector3 by)
    {
        var at = World.Characters.Previous[id.Slot].Position;
        World.Commands.Enqueue(new DebugTeleport([id], at + by) { Tick = World.Tick });
    }

    /// <summary>
    /// Puts a character to sneak.
    /// </summary>
    public void Sneak(CharacterId id) => World.Characters.Cold(id.Slot)!.Orders |= CharacterOrders.Sneak;

    /// <summary>
    /// Has <paramref name="looker"/> watch <paramref name="sneaker"/> at the level <see cref="StealthExposure.Detected"/> as of now (what the
    /// aggro system does when a spot meter fills), or drops every watcher of the sneaker.
    /// </summary>
    public void Spot(CharacterId sneaker, CharacterId looker, bool spotted)
    {
        var cold = World.Characters.Cold(sneaker.Slot)!;
        cold.Watchers = spotted ? [new StealthWatcher(looker, StealthExposure.Detected, World.Tick + 1)] : null;
    }

    /// <summary>
    /// Whether the second clan has the sneaker detected now, which is when its seat is shown it: the sneaker's watcher list holds a character of
    /// the second clan, not carried, at <see cref="StealthExposure.Detected"/> within the list's last <see cref="AggroSystem.WatcherSeconds"/>. The
    /// script's spot is one such entry; the aggro system writes others when a character of the second clan sees the sneaker with a full meter.
    /// </summary>
    public bool SecondDetects()
    {
        if (World.Characters.Cold(Sneaker.Slot)!.Watchers is not { } watchers) return false;

        int clan = World.Squads.Find(Second.Squad)!.Faction;
        long lapse = World.Tick - (long)MathF.Ceiling(AggroSystem.WatcherSeconds / World.TickSeconds);

        return watchers.Any(w => w.Level >= StealthExposure.Detected && w.Tick >= lapse && OfClan(w.Looker, clan));
    }

    /// <summary>
    /// Whether <paramref name="id"/> resolves to a character of <paramref name="clan"/> that is not carried.
    /// </summary>
    bool OfClan(CharacterId id, int clan) =>
        World.Characters.TryResolveNext(id, out int slot)
            && World.Characters.Cold(slot) is { CarriedBy.IsNone: true } cold
            && cold.Faction == clan;
}
