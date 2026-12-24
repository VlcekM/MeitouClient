using System.Numerics;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.World;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Movement;

namespace Meitou.Simulation.Production;

/// <summary>
/// The answer of <see cref="ProductionSystem.CanSit"/> and <see cref="ProductionSystem.SitOn"/>.
/// </summary>
public enum SeatAnswer : byte
{
    /// <summary>
    /// It can sit there (<see cref="ProductionSystem.CanSit"/>), or it walks there or sits there now (<see cref="ProductionSystem.SitOn"/>).
    /// </summary>
    Seated,
    /// <summary>
    /// No complete chair or throne that is not destroyed has that id.
    /// </summary>
    NotASeat,
    /// <summary>
    /// Another character sits there or is on its way to it (one sitter per seat).
    /// </summary>
    Taken,
    /// <summary>
    /// The character cannot sit: gone, dead, down, carried, carrying someone, fleeing, in a bed or cage, or not of the human repertoire (an animal,
    /// a crawler, one staying low).
    /// </summary>
    Unable,
    /// <summary>
    /// The doors keep it from the seat: the seat's building is shut to it, or the one it stands in is shut with no way out.
    /// </summary>
    ShutOut,
}

/// <summary>
/// The production's seats: the town and player chairs a character sits on as a machine.
/// </summary>
public sealed partial class ProductionSystem
{
    /// <summary>
    /// The refusals of <see cref="SitOn"/> already logged (row, seat, answer); for the log line only, not hashed.
    /// </summary>
    readonly HashSet<(TaskType Row, string Seat, SeatAnswer Answer)> _seatRefusalsLogged = [];

    /// <summary>
    /// The placed buildings a player-built chair can face by their record (<see cref="IsFacedBySeats"/>), in registry order, with the registry and
    /// the <see cref="BuildingRegistry.Revision"/> they were listed at.
    /// </summary>
    (BuildingRegistry? Registry, long Revision, List<BuildSite> Sites) _facedSites = (null, -1, []);

    /// <summary>
    /// The facing a sitter takes on a seat site. Town-layout seats already carry their effective facing. A player-built chair must resolve its
    /// current house/outpost's furniture at use time.
    /// </summary>
    float SeatFacing(World world, BuildSite site, Machine m)
    {
        if (world.Fixtures.FindSeat(site.Id) is { } seat) return world.BenchFacingFix ? seat.Yaw : seat.FaithfulYaw;

        float yaw = TownBuildings.YawOf(site.Rotation);
        if (m.Data.Function != TownBuildings.ChairFunction || m.Data.FunctionFlags is not (1 or 2) || world.Buildings.Find(site.Id) is null)
            return yaw;

        return TownBuildings.SeatYaw(site.Position, yaw, m.Data.FunctionFlags, Targets(), faithful: !world.BenchFacingFix);

        IEnumerable<Vector3> Targets()
        {
            if (site.Parent is { } parent)
                foreach (var at in world.Fixtures.TablesOfBuilding(parent)) yield return at;

            foreach (var other in FacedSites(world))
            {
                if (other.Complete && !other.Destroyed && other.Parent == site.Parent && (site.Parent is not null || other.Town == site.Town))
                    yield return other.Position;
            }
        }
    }

    /// <summary>
    /// <see cref="_facedSites"/>, listed again once the buildings changed: every sitter asks each tick, of a world of thousands of buildings.
    /// </summary>
    List<BuildSite> FacedSites(World world)
    {
        var reg = world.Buildings;
        if (_facedSites.Registry == reg && _facedSites.Revision == reg.Revision) return _facedSites.Sites;

        _facedSites = (reg, reg.Revision, [.. reg.All.Where(s => IsFacedBySeats(s.Record))]);
        return _facedSites.Sites;
    }

    /// <summary>
    /// Whether a chair faces a building of <paramref name="record"/>: a table, a corpse disposal or a refinery.
    /// </summary>
    bool IsFacedBySeats(string record) =>
        Data(record)?.Function is TownBuildings.TableFunction or TownBuildings.CorpseDisposalFunction or TownBuildings.RefineryFunction;

    /// <summary>
    /// Whether a character sits resting on the seat site's place: one the AI seated, but not one that gives its seat way to the player's characters
    /// (<see cref="Ai.SquadAutonomy.YieldsSeat"/>).
    /// </summary>
    static bool SeatOccupied(World world, BuildSite site)
    {
        var table = world.Characters;
        var next = table.Next;
        foreach (int i in table.Slots(ColdColumn.Sitting))
        {
            if (next[i].Alive && RestsOn(in next[i], table.Cold(i), site)) return true;
        }

        return false;
    }

    /// <summary>
    /// Whether a living character sits resting on the seat site's place (<see cref="SeatOccupied"/>'s rule).
    /// </summary>
    static bool RestsOn(in CharacterHot n, CharacterCold? cold, BuildSite site)
    {
        if (n.Task != (byte)CharacterTask.Rest) return false;
        if (cold?.Ai is not { SitClip: not null } mind || Ai.SquadAutonomy.YieldsSeat(mind)) return false;

        return Vector3.DistanceSquared(n.Position, site.Position) < 1;
    }

    /// <summary>
    /// Whether seat <paramref name="seat"/> (at <paramref name="site"/>) is taken: a character other than the one at <paramref name="except"/>
    /// rests on it (<see cref="RestsOn"/>), or its operators (<see cref="OperatorsOf"/>), less <paramref name="own"/>, reach <paramref name="max"/>.
    /// </summary>
    static bool SeatTaken(World world, BuildSite site, string seat, int except, int own, int max, bool checkResting = true)
    {
        var table = world.Characters;
        var next = table.Next;
        if (checkResting)
        {
            foreach (int i in table.Slots(ColdColumn.Sitting))
                if (i != except && next[i].Alive && RestsOn(in next[i], table.Cold(i), site)) return true;
        }

        var dummy = DummyAt(world, seat);
        int operators = 0;
        foreach (int i in table.Slots(ColdColumn.Operator))
        {
            if (next[i].Alive && table.Cold(i) is { } cold && Operates(in next[i], cold, seat, dummy, m: null)) operators++;
        }

        return operators - own >= max;
    }

    /// <summary>
    /// Whether the character at <paramref name="slot"/> can be put on seat <paramref name="seat"/> by <see cref="SitOn"/> now (docs/modding.md
    /// "Seats"). It changes nothing in the world and logs nothing, so a mod may ask it of many seats; serial phases only (it reads other characters'
    /// state and fills this system's site caches), so never from a parallel phase such as an NPC goal's desire. <paramref name="seat"/> is a town
    /// seat's id (<see cref="FixtureRegistry.SeatSpots"/>) or a complete building's (<see cref="World.Buildings"/>) whose functionality is a chair
    /// or throne.
    /// </summary>
    public SeatAnswer CanSit(World world, int slot, string seat)
    {
        var table = world.Characters;
        if (table.Phase == TablePhase.Parallel) throw new InvalidOperationException("seats are asked and taken in the serial phases only");
        if ((uint)slot >= (uint)table.HighWater || !table.Next[slot].Alive || table.Cold(slot) is not { } cold) return SeatAnswer.Unable;
        if (SeatSite(world, seat) is not { } site) return SeatAnswer.NotASeat;
        if (!CanSitDown(world, cold)) return SeatAnswer.Unable;

        // Another rests there (the AI's sitters too), or sitters reach capacity (1 for unregistered seats since the act-out only has the seat's
        // origin; up to MaxOperators and an allowed free node for a seat registered in World.Furniture).
        var data = Data(site.Record)!;
        bool shared = world.Furniture.IsSharedSeat(site.Record);
        int max = shared ? data.MaxOperators : 1;
        int own = cold.OperateSite == seat ? 1 : 0;
        if (SeatTaken(world, site, seat, slot, own, max, checkResting: !shared)) return SeatAnswer.Taken;
        if (shared && !HasSeatSpot(world, slot, site, data)) return SeatAnswer.Taken;

        return ShutTo(world, slot, site.Position) ? SeatAnswer.ShutOut : SeatAnswer.Seated;
    }

    /// <summary>
    /// Puts the character at <paramref name="slot"/> on seat <paramref name="seat"/> as the player's Use order does (serial phases only; docs/modding.md
    /// "Seats"): when <see cref="CanSit"/> answers <see cref="SeatAnswer.Seated"/>, the operate task starts through <see cref="TaskStart.Start"/> as
    /// row <paramref name="row"/> (a code mod's, from <see cref="SimulationExtensions.FirstModCode"/> up) from <paramref name="source"/>, so the
    /// character walks there and sits on the seat's origin facing its way; one already on that seat on that row is left as it is. Any other answer
    /// is logged once per row, seat and answer and changes nothing, except <see cref="SeatAnswer.Taken"/> when the started task found no node left on
    /// a registered seat: the character's previous task has then already ended.
    /// </summary>
    public SeatAnswer SitOn(World world, int slot, string seat, TaskType row, TaskSource source)
    {
        if ((int)row < SimulationExtensions.FirstModCode) throw new ArgumentOutOfRangeException(nameof(row), row, "a seat takes a code mod's own row");

        var answer = CanSit(world, slot, seat);
        if (answer != SeatAnswer.Seated)
        {
            Refused(world, slot, seat, row, answer);
            return answer;
        }

        var cold = world.Characters.Cold(slot)!;
        bool there = world.Characters.Next[slot].Task == (byte)CharacterTask.Operate && cold.OperateSite == seat;
        if (there && cold.Running is { } running && running.Row == row && running.Runs(CharacterTask.Operate)) return SeatAnswer.Seated;

        if (TaskStart.Start(world, slot, new TaskRequest(CharacterTask.Operate, row, source) { Site = seat }) == StartResult.Started)
        {
            if (world.Characters.Next[slot].Task == (byte)CharacterTask.Operate && cold.OperateSite == seat)
                return SeatAnswer.Seated;

            Refused(world, slot, seat, row, SeatAnswer.Taken);
            return SeatAnswer.Taken;
        }

        Refused(world, slot, seat, row, SeatAnswer.Unable);
        return SeatAnswer.Unable;
    }

    /// <summary>
    /// The site of seat <paramref name="seat"/>: complete, not destroyed, and its functionality a chair or throne; null for any other id.
    /// </summary>
    BuildSite? SeatSite(World world, string? seat)
    {
        if (string.IsNullOrEmpty(seat) || Site(world, seat) is not { Complete: true, Destroyed: false } site) return null;
        return Data(site.Record) is { Function: TownBuildings.ChairFunction or ThroneFunction } ? site : null;
    }

    /// <summary>
    /// Whether the character can sit at all: not down or carried (<see cref="Able"/>), carrying no one, not fleeing (its flight starts its next hop at
    /// once), in no bed or cage, and of a repertoire that registers 87 Operating machine, the original's sitting (<c>Task_OperateMachine</c>; human
    /// only, so no animal, crawler or character staying low).
    /// </summary>
    static bool CanSitDown(World world, CharacterCold cold) =>
        Able(cold) && cold.Carrying.IsNone && !cold.Fleeing && cold.InSomething == HeldState.None
        && TaskStart.Eligible(world, cold, TaskType.OperateMachinery);

    /// <summary>
    /// Whether the doors keep the character from the seat at <paramref name="at"/>, as of now: it stands in a building shut to it with no way out, or
    /// the seat's building is shut to it (<see cref="DestinationAccess.Accessible"/> without the restricted rows, so no lock is picked or cut on the
    /// way; a character whose faction bashes doors may still bash its way in).
    /// </summary>
    static bool ShutTo(World world, int slot, Vector3 at)
    {
        if (world.SystemOf<LockSystem>() is { } locks && !locks.CanLeave(world, slot, new Vector2(at.X, at.Z))) return true;

        var building = DestinationAccess.BuildingAt(world, at);
        return !DestinationAccess.Accessible(world, slot, building, animalDefault: false, restricted: false);
    }

    /// <summary>
    /// The log line of a refused <see cref="SitOn"/>, once per row, seat and answer in this world (a mod retrying a taken seat every tick writes one).
    /// </summary>
    void Refused(World world, int slot, string seat, TaskType row, SeatAnswer answer)
    {
        if (!_seatRefusalsLogged.Add((row, seat, answer))) return;

        string who = (uint)slot < (uint)world.Characters.HighWater && world.Characters.Cold(slot) is { } cold ? cold.Name : "?";
        string line = $"seat      row {(int)row}: '{seat}' refused for {who} (slot {slot}): {answer}; not logged again for this row, seat and answer";
        Console.Error.WriteLine(line);
    }

    /// <summary>
    /// The town seats' sites by fixture id, made again when the seat changes.
    /// </summary>
    readonly Dictionary<string, (SeatSpot Source, BuildSite Site)> _seatSites = new(StringComparer.Ordinal);

    /// <summary>
    /// The site of town seat <paramref name="id"/> (cached); null when no seat has the id.
    /// </summary>
    BuildSite? Seat(World world, string id)
    {
        if (world.Fixtures.FindSeat(id) is not { } seat) return null;
        if (_seatSites.TryGetValue(id, out var cached) && ReferenceEquals(cached.Source, seat)) return cached.Site;

        var site = new BuildSite
        {
            Id = id,
            Record = seat.Record,
            Name = _db.Find(seat.Record)?.Name ?? seat.Record,
            Position = seat.Position,
            Rotation = SimRotation.AroundAxis(Vector3.UnitY, seat.PlacementYaw),
            Owner = seat.Owner,
            Complete = true,
            Materials = [],
        };
        _seatSites[id] = (seat, site);
        SiteSourcesChanged();
        return site;
    }
}