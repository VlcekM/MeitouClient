using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.World;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Population;
using Meitou.Simulation.Production;

namespace Meitou.Simulation.Ai;

/// <summary>
/// The town places the AI's squads' members claim on the package cadence (serial): the turrets they man, the seats they relax or stay home on, the
/// pieces they sit around on and the town, gate and home guard posts they hold. Every pass starts with <see cref="Reserve"/>; then each squad claims
/// in squad order. Derived, not hashed.
/// </summary>
sealed class TownPlaceClaims(PopulationData data)
{
    #region Cadence pass

    /// <summary>
    /// Flat squared distance within which a guard with no claimed post is already standing on a free post (for example after a save load) and
    /// reclaims it rather than drawing another post at random.
    /// </summary>
    const float StandingPostRadiusSq = 36;

    /// <summary>
    /// The squads claim one at a time over the cadence's period (<see cref="ServerScaling.PackageSpread"/>), not all in one pass: what they hold
    /// stays reserved while another claims (<see cref="ReserveTurrets"/>), and a squad gives up its own before it claims again.
    /// </summary>
    bool _spread;

    /// <summary>
    /// The cadence pass's claims start again: the seats and posts the members hold are reserved for every squad first (and the turrets, when the
    /// squads claim <paramref name="spread"/> over the period).
    /// </summary>
    public void Reserve(World world, bool spread = false)
    {
        _spread = spread;
        _turretTaken.Clear();
        _seatTaken.Clear();
        _postTaken.Clear();
        _townPostTaken.Clear();
        _gatePostTaken.Clear();
        ReserveSeats(world);
        ReservePosts(world);
        ReserveGatePosts(world);
        if (spread) ReserveTurrets(world);
    }

    /// <summary>
    /// A point on the ground plane (X, Z).
    /// </summary>
    static Vector2 Flat(Vector3 p) => new(p.X, p.Z);

    /// <summary>
    /// The list a member plans with, as its think's: its master squad's Slave AI Goals when it obeys one (<see cref="AiSystem.ObeyedRoles"/>), else
    /// its role's. So an enslaved member claims no place its plan never uses.
    /// </summary>
    static IReadOnlyList<AiGoal> RolesOf(World world, Blackboard board, Squad squad, CharacterId id, CharacterCold cold) =>
        AiSystem.ObeyedRoles(world, squad, cold) ?? AiSystem.PackageRoles(world, squad, board, id, cold);

    #endregion

    #region Turrets

    /// <summary>
    /// The turret indices of each town claimed in the current cadence pass (derived, not hashed).
    /// </summary>
    readonly Dictionary<int, HashSet<int>> _turretTaken = [];

    /// <summary>
    /// Gives the members' slots the town's turrets to man (docs/simulation.md "AI", turrets): in member order each takes the nearest turret no
    /// earlier member claimed (the original's unused turrets), by the distance to the character itself (<c>FUN_1408ccc70</c>); a member whose goal is
    /// the home building's turrets first takes one mounted on its home. Rebuilt on the package cadence; a town without turrets gives none.
    /// </summary>
    public void ClaimTurrets(World world, Blackboard board, Squad squad)
    {
        board.Turrets = data.Turrets(board.Town);
        if (_spread) ReleaseTurrets(board);

        board.TurretClaims.Clear();
        board.TurretFactors.Clear();
        if (board.Turrets.Count == 0) return;
        if (!_turretTaken.TryGetValue(board.Town, out var taken)) _turretTaken[board.Town] = taken = [];
        int hour = world.Hour, claimed = 0;
        for (int pass = 0; pass < 2 && claimed < board.Turrets.Count; pass++)
        {
            for (int k = 0; k < squad.Members.Count && claimed < board.Turrets.Count; k++)
            {
                var id = squad.Members[k];
                if (!world.Characters.TryResolveNext(id, out int s) || world.Characters.Cold(s) is not { } cold || cold.Ai is not { } mind) continue;
                if (board.TurretClaims.ContainsKey(s) || !TurretGoal(RolesOf(world, board, squad, id, cold), hour, out bool homeOnly)) continue;
                if (pass == 0 ? !homeOnly : homeOnly) continue;
                int best = -1;
                float bestD = float.MaxValue;
                for (int t = 0; t < board.Turrets.Count; t++)
                {
                    if (taken.Contains(t) || board.Turrets[t].Turret is not { } turret) continue;
                    if (homeOnly && turret.MountedOn != board.Home?.Key) continue;
                    float d = Vector2.DistanceSquared(Flat(world.Characters.Previous[s].Position), Flat(turret.Position));
                    if (d < bestD) (best, bestD) = (t, d);
                }

                if (best >= 0)
                {
                    taken.Add(best);
                    board.TurretClaims[s] = best;
                    board.TurretFactors[s] = AiSystem.TurretFactor(bestD, cold.InCombat);
                    claimed++;
                }
            }
        }
    }

    /// <summary>
    /// Marks taken the turrets every squad's members hold (<see cref="_spread"/>: the squads claim at their own ticks, so the others' stay held).
    /// </summary>
    void ReserveTurrets(World world)
    {
        foreach (var squad in world.Squads.All)
        {
            if (squad.Ai is not { TurretClaims.Count: > 0 } board) continue;
            if (!_turretTaken.TryGetValue(board.Town, out var taken)) _turretTaken[board.Town] = taken = [];

            foreach (int turret in board.TurretClaims.Values) taken.Add(turret);
        }
    }

    /// <summary>
    /// Frees the turrets the squad's members held, before it claims again (<see cref="_spread"/>).
    /// </summary>
    void ReleaseTurrets(Blackboard board)
    {
        if (!_turretTaken.TryGetValue(board.Town, out var taken)) return;

        foreach (int turret in board.TurretClaims.Values) taken.Remove(turret);
    }

    /// <summary>
    /// Whether the member's list (<see cref="RolesOf"/>) has a turret goal open at <paramref name="hour"/>, and whether it is only the home
    /// building's (222): that one may only man a turret mounted on its home. That list only (not its race's goals): a race goal without the town's
    /// turret data names no turret.
    /// </summary>
    static bool TurretGoal(IReadOnlyList<AiGoal> roles, int hour, out bool homeOnly)
    {
        bool home = false, town = false;
        for (int k = 0; k < roles.Count; k++)
        {
            if (!roles[k].InWindow(hour)) continue;
            var type = roles[k].Task.Type;
            if (type == TaskType.ManATurretOnBuilding) home = true;
            else if (type is TaskType.ManATurret or TaskType.ManATurretPlayerJob or TaskType.UseTurret) town = true;
        }

        homeOnly = home && !town;
        return home || town;
    }

    #endregion

    #region Seats and posts

    /// <summary>
    /// The seats of each bar claimed in the current cadence pass, by building (derived, not hashed).
    /// </summary>
    readonly Dictionary<TownBuilding, HashSet<int>> _seatTaken = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// The guard posts of each building held in the current cadence pass, by spot index (derived, not hashed).
    /// </summary>
    readonly Dictionary<TownBuilding, HashSet<int>> _postTaken = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// The town guard posts off each building's doors held in the current cadence pass, by their index (<see cref="SeatClaim.Post"/>; derived, not
    /// hashed).
    /// </summary>
    readonly Dictionary<TownBuilding, HashSet<int>> _townPostTaken = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// The squads <see cref="RevalidateSeats(World, int, int)"/> checks this time. A scratch list.
    /// </summary>
    readonly List<Squad> _turnSquads = [];

    /// <summary>
    /// The positions of the town training dummies a character trains on by an order or job (<see cref="CharacterTask.Operate"/>) in the current
    /// cadence pass: no member claims them (#996); derived, not hashed.
    /// </summary>
    readonly HashSet<Vector3> _usedDummies = [];

    /// <summary>
    /// Spatial cell map (4-unit cells) of active operator positions and shared-seat origins collected once per <see cref="ReserveSeats"/> pass.
    /// </summary>
    readonly Dictionary<(int, int), List<Vector3>> _operatorCells = [];

    /// <summary>
    /// Buildings already checked for operated seats and used dummies in the current <see cref="ReserveSeats"/> pass.
    /// </summary>
    readonly HashSet<TownBuilding> _checkedBuildings = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// The seats the members held before this pass (<see cref="ClaimSeats"/>), by slot; scratch.
    /// </summary>
    Dictionary<int, HomeSpot> _kept = [];

    /// <summary>
    /// The sitting-around pieces the members held before this pass (<see cref="ClaimSitting"/>), by slot; scratch.
    /// </summary>
    readonly Dictionary<int, SeatClaim> _keptSits = [];

    /// <summary>
    /// The grid query of <see cref="Operated"/>: the world, the characters, the spot and whether an operator stands on it.
    /// </summary>
    struct OperatorScan
    {
        /// <summary>
        /// The world (for registered shared seats whose sitters sit off the seat's origin).
        /// </summary>
        public World World;
        /// <summary>
        /// The characters (last tick's positions).
        /// </summary>
        public CharacterTable Table;
        /// <summary>
        /// The spot.
        /// </summary>
        public Vector3 At;
        /// <summary>
        /// Whether any shared seat is registered (<see cref="Production.FurnitureRegistry.SharedSeatReach"/> &gt; 0).
        /// </summary>
        public bool SharedSeats;
        /// <summary>
        /// An operator stands on the spot.
        /// </summary>
        public bool Found;
    }

    /// <summary>
    /// Gives the members whose role list has relaxing (under a bar package) or staying home open at this hour a seat: relaxing in the package's bar
    /// (<see cref="Blackboard.Home"/>), staying home in the squad's own home (<see cref="Blackboard.OwnHome"/>: the finder of 43 lists the home
    /// building's furniture, not the package's target; <b>Observed</b>, the Hub squatters, whose package is a bar package, stay in their ruins in the
    /// original). In member order each takes the first seat no one in that building claimed in this cadence pass; members left without one do not
    /// relax or stay. Relaxing takes a chair, else a bar node, else a general node (the original operates furniture of the bar, docs/game/ai-tasks.md
    /// "Town goals", Observed; the node fallbacks are an engine choice); staying home a chair, dummy or workstation of the home, its nest's pieces
    /// round it included (<see cref="SeatsOf"/>). Sitting around (275) claims in <see cref="ClaimSitting"/>. A member keeps the seat it had while it
    /// still relaxes (engine choice: reassigning every pass in member order moved every later sitter to another chair whenever one came or went), and
    /// its piece while staying home is its current goal until that stay's task commitment ends (<see cref="ClaimSeat"/>,
    /// <see cref="AiMind.RedrawStaySeat"/>); the seats kept, and those a character sits on by an order (the player's Use), are reserved for every
    /// squad first (<see cref="ReserveSeats"/>).
    /// </summary>
    public void ClaimSeats(World world, Blackboard board, Squad squad)
    {
        _kept.Clear();
        (_kept, board.SeatClaims) = (board.SeatClaims, _kept);
        board.StaySeatClaims.Clear();
        board.SeatClaimBuildings.Clear();
        board.UnpoweredSeats.Clear();
        if (board.Home is null && board.OwnHome is null)
        {
            if (world.Furniture.HasSharedSeats)
                foreach (int slot in _kept.Keys) ReleaseAiHold(world, slot, sitting: false, expectedSquad: squad);
            return;
        }

        int hour = world.Hour;
        for (int k = 0; k < squad.Members.Count; k++)
        {
            var id = squad.Members[k];
            if (!world.Characters.TryResolveNext(id, out int s) || world.Characters.Cold(s) is not { } cold || cold.Ai is null) continue;
            var roles = RolesOf(world, board, squad, id, cold);
            bool relaxes = false, sits = false;
            for (int g = 0; g < roles.Count; g++)
            {
                if (!roles[g].InWindow(hour)) continue;
                relaxes |= board.BarTable >= 0 && roles[g].Task.Type == TaskType.RelaxInTownPackage;
                sits |= roles[g].Task.Type == TaskType.StayInHome;
            }

            relaxes &= TaskStart.Eligible(world, cold, TaskType.RelaxInTownPackage);
            sits &= Seated(world, cold);
            ClaimSeat(world, board, s, id, relaxes, sits && !relaxes, cold.Ai);
        }

        if (world.Furniture.HasSharedSeats)
        {
            foreach (int slot in _kept.Keys)
                if (!board.SeatClaims.ContainsKey(slot)) ReleaseAiHold(world, slot, sitting: false, expectedSquad: squad);
        }
    }

    /// <summary>
    /// Whether the member's repertoire can use a seat of staying home or sitting around: both lead to 221 (effect 136), which only the human
    /// repertoire registers, so an animal or a crawling character plans nothing there and takes no seat (docs/game/ai-tasks.md "Town goals").
    /// </summary>
    static bool Seated(World world, CharacterCold cold) => TaskStart.Eligible(world, cold, TaskType.PretendToOperateMachinery);

    /// <summary>
    /// One member's seat of <see cref="ClaimSeats"/>: the one it kept, else a free one of the building its goal names; one that relaxes and stays
    /// no longer, or gave its seat up, leaves it to the next member. Staying home keeps its piece while 43 is the member's current goal and its
    /// task commitment has not ended (<see cref="AiMind.RedrawStaySeat"/>): the finder keeps a target already set, but a candidate that is not the
    /// current goal has its target cleared and draws again (<c>FUN_14050df10</c>), so a member not on it (or starting a new stay) draws anew.
    /// </summary>
    void ClaimSeat(World world, Blackboard board, int slot, CharacterId id, bool relaxes, bool sits, AiMind mind)
    {
        bool redraw = mind.RedrawStaySeat;
        mind.RedrawStaySeat = false;

        var building = relaxes ? board.Home : board.OwnHome;
        bool kept = _kept.TryGetValue(slot, out var old);
        if (!relaxes && !sits || mind.SeatUnreachable || building is null)
        {
            if (kept) Release(world, board, old);
            ReleaseAiHold(world, slot, sitting: false);
            return;
        }

        var seats = SeatsOf(world, building);
        var taken = TakenOf(building);
        int had = kept ? KeptSeat(world, slot, id, building, seats, taken, old) : -1;
        bool staying = StaysAt(old.Kind) && mind.Goal?.Task.Type == TaskType.StayInHome && !redraw;
        if (had >= 0 && (relaxes || staying))
        {
            if (KeepSeat(world, board, slot, building, seats, taken, had, old, relaxes)) return;

            had = -1;
        }

        // A redraw may draw its own piece again: the reservation of the seats held last pass keeps it from the others only.
        if (had >= 0) LetSeatGo(world, slot, building, seats, taken, had);

        if (!redraw && ReclaimStoodSeat(world, board, slot, id, building, seats, relaxes)) return;

        DrawSeat(world, board, slot, id, building, seats, taken, relaxes);
    }

    /// <summary>
    /// <see cref="ClaimSeat"/>'s kept piece, as an index of <paramref name="seats"/>: -1 when it is no longer a seat of the building, when the
    /// idle-seat filters refuse it (it is then let go), or when someone operates it or uses it as a training dummy.
    /// </summary>
    int KeptSeat(World world, int slot, CharacterId id, TownBuilding building, HomeSeats seats, HashSet<int> taken, HomeSpot old)
    {
        int had = seats.IndexOf(old);
        if (had < 0) return -1;

        var seat = seats.At(had);
        if (!world.IdleSeats.Allows(world, id, building, seat))
        {
            LetSeatGo(world, slot, building, seats, taken, had);
            return -1;
        }

        bool shared = IsSharedTownSeat(world, building, seat);
        if ((!shared && Operated(world, seat.Position)) || DummyUsed(seat)) return -1;

        return had;
    }

    /// <summary>
    /// <see cref="ClaimSeat"/> keeping the piece <paramref name="had"/>: a one-sitter piece is taken for this pass, a shared one needs a node
    /// of it. False: the shared piece had no node, and the member's hold is released.
    /// </summary>
    bool KeepSeat(
        World world,
        Blackboard board,
        int slot,
        TownBuilding building,
        HomeSeats seats,
        HashSet<int> taken,
        int had,
        HomeSpot old,
        bool relaxes)
    {
        if (!IsSharedTownSeat(world, building, seats.At(had)))
        {
            taken.Add(had);
            Claim(world, board, slot, building, old, !relaxes);
            return true;
        }

        if (ClaimSharedSeat(world, slot, building, seats.At(had), sitting: false))
        {
            Claim(world, board, slot, building, old, !relaxes);
            return true;
        }

        ReleaseAiHold(world, slot, sitting: false);
        return false;
    }

    /// <summary>
    /// Lets the piece <paramref name="had"/> of <see cref="ClaimSeat"/> go: a shared one by releasing the member's hold, a one-sitter one by
    /// freeing it for this pass.
    /// </summary>
    void LetSeatGo(World world, int slot, TownBuilding building, HomeSeats seats, HashSet<int> taken, int had)
    {
        if (IsSharedTownSeat(world, building, seats.At(had))) ReleaseAiHold(world, slot, sitting: false);
        else taken.Remove(had);
    }

    /// <summary>
    /// Post-load preservation in <see cref="ClaimSeat"/>: a character already resting physically on a node of a shared chair reclaims that chair
    /// instead of shuffling.
    /// </summary>
    bool ReclaimStoodSeat(World world, Blackboard board, int slot, CharacterId id, TownBuilding building, HomeSeats seats, bool relaxes)
    {
        if (!world.Furniture.HasSharedSeats || world.Characters.Next[slot].Task != (byte)CharacterTask.Rest) return false;

        int standing = StandingSharedSeat(world, slot, id, building, seats, barOnly: relaxes);
        if (standing < 0 || !ClaimSharedSeat(world, slot, building, seats.At(standing), sitting: false)) return false;

        Claim(world, board, slot, building, seats.At(standing), !relaxes);
        return true;
    }

    /// <summary>
    /// <see cref="ClaimSeat"/>'s draw of a new piece: a bar seat for one that relaxes (at an outdoor table, which has none, its spot there), else a
    /// free piece of the home; none, or a shared one with no node left, releases the member's hold.
    /// </summary>
    void DrawSeat(
        World world,
        Blackboard board,
        int slot,
        CharacterId id,
        TownBuilding building,
        HomeSeats seats,
        HashSet<int> taken,
        bool relaxes)
    {
        int seat = relaxes ? BarSeat(world, slot, id, building, board.BarTable, taken) : FreeFurniture(world, slot, building, seats, taken, id);
        if (seat < 0 && relaxes && building.IsOutdoorTable) board.SeatClaims[slot] = OutdoorTableSpot(building);
        if (seat < 0)
        {
            ReleaseAiHold(world, slot, sitting: false);
            return;
        }

        var chosen = seats.At(seat);
        if (IsSharedTownSeat(world, building, chosen))
        {
            if (!ClaimSharedSeat(world, slot, building, chosen, sitting: false))
            {
                ReleaseAiHold(world, slot, sitting: false);
                return;
            }
        }
        else
        {
            ReleaseAiHold(world, slot, sitting: false);
            taken.Add(seat);
        }

        Claim(world, board, slot, building, chosen, !relaxes);
    }

    /// <summary>
    /// A relaxer's spot at an outdoor table, which has no seats: 214 operates the piece (row 87, <c>Task_OperateMachine</c>, docs/simulation.md
    /// "AI"), so one whose functionality names a clip (a Campfire's <c>medic</c>) is a workstation pretend-operated at that clip and hunger rate,
    /// and one with none (a <c>table</c>) is stood at, at its origin.
    /// </summary>
    HomeSpot OutdoorTableSpot(TownBuilding table)
    {
        var functionality = WorkFunctionality.FunctionalityRecordOf(data.Db, table.BuildingId);
        if (WorkFunctionality.AnimationOf(data.Db, functionality) is null) return new HomeSpot(HomeSpotKind.General, table.Position, table.Yaw);

        return new HomeSpot(HomeSpotKind.Workstation, table.Position, table.Yaw)
        {
            Record = table.BuildingId,
            HungerRate = functionality!.GetFloat("hunger rate", 1),
        };
    }

    /// <summary>
    /// A member's seat claim, marked in <see cref="Blackboard.UnpoweredSeats"/> when it is a workstation of the house's layout without power:
    /// staying home leads to 221, whose list B needs 93 BUILDING_HAS_POWER (<c>FUN_140596ab0</c>) and no row provides it, so the original plans
    /// nothing there and another goal wins (docs/game/ai-tasks.md "Town goals").
    /// </summary>
    static void Claim(World world, Blackboard board, int slot, TownBuilding building, HomeSpot spot, bool stays)
    {
        board.SeatClaims[slot] = spot;
        board.SeatClaimBuildings[slot] = building;
        if (stays) board.StaySeatClaims.Add(slot);
        if (spot is not { Kind: HomeSpotKind.Workstation, Piece: { } piece }) return;

        if (world.SystemOf<Production.ProductionSystem>()?.PiecePowered(world, piece) == false) board.UnpoweredSeats.Add(slot);
    }

    /// <summary>
    /// A free seat of the bar for a relaxing member, nearest the squad's table (engine choice; an outdoor table has no seats): a chair, else a bar
    /// node, else a general node; -1: none.
    /// </summary>
    static int BarSeat(World world, int slot, CharacterId who, TownBuilding bar, int table, HashSet<int> taken)
    {
        Vector3 near = table < bar.Tables.Count ? bar.Tables[table] : bar.Position;
        int seat = FreeSeat(world, slot, who, bar, taken, HomeSpotKind.Chair, near);
        if (seat < 0) seat = FreeSeat(world, slot, who, bar, taken, HomeSpotKind.Bar, near);
        if (seat < 0) seat = FreeSeat(world, slot, who, bar, taken, HomeSpotKind.General, near);
        return seat;
    }

    /// <summary>
    /// Frees a seat a member held in the package's bar or its own home.
    /// </summary>
    void Release(World world, Blackboard board, HomeSpot spot)
    {
        foreach (var building in Buildings(board))
            if (SeatsOf(world, building).IndexOf(spot) is >= 0 and var i) TakenOf(building).Remove(i);
    }

    /// <summary>
    /// The buildings a squad's seats are in: the package's bar or home (<see cref="Blackboard.Home"/>) and its own home when that is another.
    /// </summary>
    static IEnumerable<TownBuilding> Buildings(Blackboard board)
    {
        if (board.Home is { } home) yield return home;
        if (board.OwnHome is { } own && !ReferenceEquals(own, board.Home)) yield return own;
    }

    /// <summary>
    /// The seats of a building as claims number them: its own (<see cref="TownBuilding.SeatAt"/>), then the furniture its residents' nest stood
    /// round it (<see cref="NestBuildings.FurnitureOf"/>).
    /// </summary>
    static HomeSeats SeatsOf(World world, TownBuilding building) => new(building, world.NestBuildings.FurnitureOf(building.Key));

    /// <summary>
    /// A building's seats (<see cref="SeatsOf"/>): <paramref name="building"/>'s own, then <paramref name="stood"/>.
    /// </summary>
    readonly struct HomeSeats(TownBuilding building, IReadOnlyList<HomeSpot> stood)
    {
        /// <summary>
        /// How many seats there are.
        /// </summary>
        public int Count => building.SeatCount + stood.Count;

        /// <summary>
        /// The seat of <paramref name="index"/>.
        /// </summary>
        public HomeSpot At(int index) => index < building.SeatCount ? building.SeatAt(index) : stood[index - building.SeatCount];

        /// <summary>
        /// The index of <paramref name="spot"/>; -1 when it is none of these.
        /// </summary>
        public int IndexOf(HomeSpot spot)
        {
            for (int i = 0; i < Count; i++)
                if (At(i) == spot) return i;
            return -1;
        }
    }

    /// <summary>
    /// Marks taken the chairs and thrones of <paramref name="home"/> (its nest's included) a character sits on by an order (the player's Use,
    /// <see cref="CharacterTask.Operate"/>), so no member claims them. Uses <see cref="_operatorCells"/> collected once per
    /// <see cref="ReserveSeats"/> pass.
    /// </summary>
    void TakeOperatedSeats(World world, TownBuilding home, HashSet<int> taken)
    {
        if (_operatorCells.Count == 0) return;

        var seats = SeatsOf(world, home);
        for (int i = 0; i < seats.Count; i++)
        {
            var spot = seats.At(i);
            if (spot.Kind is HomeSpotKind.Chair or HomeSpotKind.ThroneSeat && !taken.Contains(i)
                && !IsSharedTownSeat(world, home, spot) && HasOperatorAt(spot.Position))
                taken.Add(i);
        }
    }

    /// <summary>
    /// Collects the positions (and shared-seat origins) of every character currently executing <see cref="CharacterTask.Operate"/> into
    /// <see cref="_operatorCells"/> once per <see cref="ReserveSeats"/> pass, avoiding per-chair grid queries.
    /// </summary>
    void CollectOperators(World world)
    {
        _operatorCells.Clear();
        var table = world.Characters;
        var prev = table.Previous;
        bool sharedSeats = world.Furniture.SharedSeatReach > 0;
        for (int i = 0; i < prev.Length; i++)
        {
            if (!prev[i].Alive || prev[i].Task != (byte)CharacterTask.Operate) continue;

            AddOperatorCell(prev[i].Position);
            if (sharedSeats && table.Cold(i) is { Operating: true, OperateClipStart: not null, OperateSite: { } siteId })
            {
                if (world.Fixtures.FindSeat(siteId) is { } seat) AddOperatorCell(seat.Position);
                else if (world.Buildings.Find(siteId) is { } built) AddOperatorCell(built.Position);
            }
        }
    }

    /// <summary>
    /// Inserts an operator position into <see cref="_operatorCells"/>.
    /// </summary>
    void AddOperatorCell(Vector3 pos)
    {
        var cell = ((int)MathF.Floor(pos.X * 0.25f), (int)MathF.Floor(pos.Z * 0.25f));
        if (!_operatorCells.TryGetValue(cell, out var list)) _operatorCells[cell] = list = [];
        list.Add(pos);
    }

    /// <summary>
    /// Whether any operator position in <see cref="_operatorCells"/> lies within 1 unit horizontally and <see cref="AiSystem.FloorSlack"/>
    /// vertically of <paramref name="at"/>.
    /// </summary>
    bool HasOperatorAt(Vector3 at)
    {
        int x0 = (int)MathF.Floor((at.X - 1f) * 0.25f);
        int x1 = (int)MathF.Floor((at.X + 1f) * 0.25f);
        int z0 = (int)MathF.Floor((at.Z - 1f) * 0.25f);
        int z1 = (int)MathF.Floor((at.Z + 1f) * 0.25f);
        var flatAt = Flat(at);
        for (int cx = x0; cx <= x1; cx++)
        {
            for (int cz = z0; cz <= z1; cz++)
            {
                if (!_operatorCells.TryGetValue((cx, cz), out var list)) continue;

                for (int k = 0; k < list.Count; k++)
                {
                    var p = list[k];
                    if (Vector2.DistanceSquared(Flat(p), flatAt) < 1 && MathF.Abs(p.Y - at.Y) <= AiSystem.FloorSlack)
                        return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Whether a character working a machine (<see cref="CharacterTask.Operate"/>) is on the spot, as of the last tick. When a mod registered a
    /// shared seat, also catches sitters seated on one of that seat's use nodes away from its origin (safe in parallel phases:
    /// <see cref="Production.FurnitureRegistry.SharedSeatReach"/> is precomputed once before the tick loop).
    /// </summary>
    internal static bool Operated(World world, Vector3 at)
    {
        float sharedReach = world.Furniture.SharedSeatReach;
        float radius = sharedReach > 1 ? sharedReach : 1;
        var scan = new OperatorScan { World = world, Table = world.Characters, At = at, SharedSeats = sharedReach > 0 };
        world.Grid.Query(at.X, at.Z, radius, ref scan, static (int other, ref OperatorScan st) =>
        {
            var prev = st.Table.Previous;
            if (st.Found || (uint)other >= (uint)prev.Length || !prev[other].Alive || prev[other].Task != (byte)CharacterTask.Operate) return;

            bool onOrigin = Vector2.DistanceSquared(Flat(prev[other].Position), Flat(st.At)) < 1
                && MathF.Abs(prev[other].Position.Y - st.At.Y) <= AiSystem.FloorSlack;
            st.Found = onOrigin || (st.SharedSeats && AtSharedSeat(st.World, other, st.At));
        });
        return scan.Found;
    }

    /// <summary>
    /// Whether character <paramref name="slot"/> is seated on a registered shared seat (town or player-built) whose origin is <paramref name="at"/>,
    /// even while seated on an offset use node.
    /// </summary>
    static bool AtSharedSeat(World world, int slot, Vector3 at)
    {
        if (world.Characters.Cold(slot) is not { Operating: true, OperateClipStart: not null, OperateSite: { } siteId }) return false;
        Vector3 origin;
        if (world.Fixtures.FindSeat(siteId) is { } seat) origin = seat.Position;
        else if (world.Buildings.Find(siteId) is { } built) origin = built.Position;
        else return false;

        return Vector2.DistanceSquared(Flat(origin), Flat(at)) < 1 && MathF.Abs(origin.Y - at.Y) <= AiSystem.FloorSlack;
    }

    /// <summary>
    /// Gathers <see cref="_usedDummies"/>: the training dummies characters operate as of the last tick, walking there included.
    /// </summary>
    void CollectUsedDummies(World world)
    {
        _usedDummies.Clear();
        var table = world.Characters;
        foreach (int i in table.Slots(ColdColumn.Operator))
        {
            if (!table.Next[i].Alive || table.Next[i].Task != (byte)CharacterTask.Operate || table.Cold(i)?.OperateSite is not { } site) continue;
            if (world.Fixtures.Find(site) is { Kind: Locks.FixtureKind.Training } dummy) _usedDummies.Add(dummy.Position);
        }
    }

    /// <summary>
    /// Marks taken the training dummies of <paramref name="home"/> (its nest's included) a character operates, so no member stays home at them.
    /// </summary>
    void TakeUsedDummies(World world, TownBuilding home, HashSet<int> taken)
    {
        if (_usedDummies.Count == 0) return;

        var seats = SeatsOf(world, home);
        for (int i = 0; i < seats.Count; i++)
            if (DummyUsed(seats.At(i))) taken.Add(i);
    }

    /// <summary>
    /// Whether <paramref name="spot"/> is a training dummy a character operates (<see cref="_usedDummies"/>).
    /// </summary>
    bool DummyUsed(HomeSpot spot) => spot.Kind == HomeSpotKind.Training && _usedDummies.Contains(spot.Position);

    /// <summary>
    /// The seats of <paramref name="building"/> taken in this cadence pass (indices of <see cref="TownBuilding.SeatAt"/>).
    /// </summary>
    HashSet<int> TakenOf(TownBuilding building) => _seatTaken.TryGetValue(building, out var taken) ? taken : _seatTaken[building] = [];

    /// <summary>
    /// The sitting-around (275) counterpart of <see cref="ClaimSeats"/> (the finder <c>FUN_1408caf00</c>, docs/game/ai-tasks.md "Town goals"): a
    /// member whose role list has 275 open at this hour (or 255 Reigning, only the squad's leader: 255's desire, AI slot 67, is 0 for the others)
    /// takes a piece of furniture of the mask 0x1020080 that no one claimed in this cadence pass, in the town it stands in (<see cref="TownPlaces.Seats"/>; the home need not be a part of it): a chair or throne, and a training dummy unless the
    /// character is with the player (the mask 0x1020000 of <c>FUN_140856bc0</c>, <see cref="Player.PlayerRoster.WithHuman"/>). The
    /// town must be the squad's home town or owned by the squad's faction, a player-faction character's a town of the player's faction
    /// (<see cref="MaySitIn"/>), and the piece's building owned by the character's faction or the squad's (<see cref="TownPlaces.SeatOwners"/>);
    /// outside every town it finds nothing; in the outpost the squad has as its town (<see cref="SitTown"/>) the pieces are the player's
    /// (<see cref="OutpostSeats"/>), and one a character sits on by an order or job is not taken. The nearest free piece is an engine choice (the
    /// original takes the first of its zone map). A member keeps its piece while it still sits around and may sit there, as in
    /// <see cref="ClaimSeats"/>.
    /// </summary>
    public void ClaimSitting(World world, Blackboard board, Squad squad, TownPlaceIndex places)
    {
        _keptSits.Clear();
        foreach (var (slot, claim) in board.SitClaims) _keptSits[slot] = claim;
        board.SitClaims.Clear();
        int hour = world.Hour;
        for (int k = 0; k < squad.Members.Count; k++) ClaimSittingFor(world, board, squad, places, squad.Members[k], hour);

        if (!world.Furniture.HasSharedSeats) return;

        foreach (int slot in _keptSits.Keys)
        {
            if (!board.SitClaims.ContainsKey(slot)) ReleaseAiHold(world, slot, sitting: true, expectedSquad: squad);
        }
    }

    /// <summary>
    /// One member of <see cref="ClaimSitting"/> and the pieces it may take: its town's (<see cref="Seats"/>), chairs and dummies when it sits
    /// around (<see cref="Around"/>), the throne alone when it only reigns.
    /// </summary>
    readonly record struct Sitter(
        int Slot,
        CharacterId Id,
        CharacterCold Cold,
        Squad Squad,
        TownPlaces Seats,
        bool Around,
        bool WithPlayer,
        Vector3 At)
    {
        /// <summary>
        /// Whether the piece's building is owned by the character's faction or the squad's.
        /// </summary>
        public bool Mine(TownBuilding building) =>
            Seats.SeatOwners.TryGetValue(building, out int owner) && owner >= 0 && (owner == Cold.Faction || owner == Squad.Faction);

        /// <summary>
        /// Whether the member takes a piece of this kind. Only reigning open: the throne furniture alone (BF_THRONE, mask 0x1000000 of
        /// FUN_1408cbd50); sitting around also takes chairs and dummies.
        /// </summary>
        public bool Takes(HomeSpotKind kind) => Around ? Sittable(kind, !WithPlayer) : kind == HomeSpotKind.ThroneSeat;

        /// <summary>
        /// The faction owning the piece's building as the town's index has it, -1 when it has none.
        /// </summary>
        public int OwnerOf(TownBuilding building) => Seats.SeatOwners.GetValueOrDefault(building, -1);
    }

    /// <summary>
    /// One member's piece of <see cref="ClaimSitting"/>: the one it kept, else a shared one it already rests on, else the nearest free one.
    /// </summary>
    void ClaimSittingFor(World world, Blackboard board, Squad squad, TownPlaceIndex places, CharacterId id, int hour)
    {
        if (!world.Characters.TryResolveNext(id, out int s) || world.Characters.Cold(s) is not { } cold || cold.Ai is null) return;

        // 255's desire is 0 for any member but the leader, so its finder is not asked (FUN_140597c20).
        bool sits = SitsNow(RolesOf(world, board, squad, id, cold), hour, reigns: id == squad.Leader, out bool around);
        bool had = _keptSits.TryGetValue(s, out var old);
        bool hadShared = had && IsSharedTownSeat(world, old.Building, old.Spot);
        if (!sits || cold.Ai.SeatUnreachable || !Seated(world, cold))   // one that gave its seat up leaves it to the next member
        {
            if (had && !hadShared) TakenOf(old.Building).Remove(old.Index);
            ReleaseAiHold(world, s, sitting: true);
            return;
        }

        var sitter = SitterOf(world, board, squad, places, s, id, cold, around);
        if (had && KeepsSit(world, sitter, old, hadShared))
        {
            if (KeepSit(world, board, sitter, old, hadShared)) return;

            had = false;
        }

        if (had && hadShared) ReleaseAiHold(world, s, sitting: true);
        if (had && !hadShared) TakenOf(old.Building).Remove(old.Index);

        if (ReclaimRestedSit(world, board, sitter)) return;

        int best = NearestFreeSit(world, sitter);
        if (best < 0)
        {
            ReleaseAiHold(world, s, sitting: true);
            return;
        }

        TakeSit(world, board, sitter, sitter.Seats.Seats[best]);
    }

    /// <summary>
    /// Whether a role open at <paramref name="hour"/> has the member sit: 275 Sit around (<paramref name="around"/>), or 255 Reigning for the
    /// squad's leader (<paramref name="reigns"/>).
    /// </summary>
    static bool SitsNow(IReadOnlyList<AiGoal> roles, int hour, bool reigns, out bool around)
    {
        bool sits = false;
        around = false;
        for (int g = 0; g < roles.Count; g++)
        {
            if (!roles[g].InWindow(hour)) continue;

            sits |= roles[g].Task.Type == TaskType.SitAround || roles[g].Task.Type == TaskType.SitOnThrone && reigns;
            around |= roles[g].Task.Type == TaskType.SitAround;
        }

        return sits;
    }

    /// <summary>
    /// The member of <see cref="ClaimSittingFor"/> with the pieces of the town it stands in, none where it may not sit
    /// (<see cref="SitTown"/>, <see cref="MaySitIn"/>).
    /// </summary>
    Sitter SitterOf(
        World world,
        Blackboard board,
        Squad squad,
        TownPlaceIndex places,
        int slot,
        CharacterId id,
        CharacterCold cold,
        bool around)
    {
        bool playerOwn = world.Players.OfCharacter(cold) is not null;
        bool withPlayer = world.Players.WithHuman(world, cold);
        var at = world.Characters.Next[slot].Position;
        var town = SitTown(world, board, at);
        var seats = !town.IsNone && MaySitIn(world, board, squad, town, playerOwn) ? places.Of(town) : TownPlaceIndex.None;

        return new Sitter(slot, id, cold, squad, seats, around, withPlayer, at);
    }

    /// <summary>
    /// Whether the member may keep the piece it had: still its side's, of a kind it takes, not used as a dummy, not taken by an order or job
    /// (a one-sitter piece), and let by the idle-seat filters.
    /// </summary>
    bool KeepsSit(World world, Sitter sitter, SeatClaim old, bool shared) =>
        sitter.Mine(old.Building)
        && sitter.Takes(old.Spot.Kind)
        && !DummyUsed(old.Spot)
        && (shared || !TakenByOrder(world, old))
        && world.IdleSeats.Allows(world, sitter.Id, old.Building, old.Spot);

    /// <summary>
    /// <see cref="ClaimSittingFor"/> keeping the piece it had: a one-sitter piece is taken for this pass, a shared one needs a node of it.
    /// False: the shared piece had no node, and the member's hold is released.
    /// </summary>
    bool KeepSit(World world, Blackboard board, Sitter sitter, SeatClaim old, bool shared)
    {
        if (!shared)
        {
            TakenOf(old.Building).Add(old.Index);
            board.SitClaims[sitter.Slot] = old;
            return true;
        }

        if (ClaimSharedSeat(world, sitter.Slot, old.Building, old.Spot, sitting: true, sitter.OwnerOf(old.Building)))
        {
            board.SitClaims[sitter.Slot] = old;
            return true;
        }

        ReleaseAiHold(world, sitter.Slot, sitting: true);
        return false;
    }

    /// <summary>
    /// Post-load preservation in <see cref="ClaimSittingFor"/>: a character already resting physically on a node of an eligible shared seat
    /// reclaims it before scanning.
    /// </summary>
    static bool ReclaimRestedSit(World world, Blackboard board, Sitter sitter)
    {
        if (!world.Furniture.HasSharedSeats || world.Characters.Next[sitter.Slot].Task != (byte)CharacterTask.Rest) return false;

        var seats = sitter.Seats.Seats;
        for (int i = 0; i < seats.Count; i++)
        {
            var seat = seats[i];
            if (!sitter.Takes(seat.Spot.Kind) || !sitter.Mine(seat.Building) || !IsSharedTownSeat(world, seat.Building, seat.Spot)
                || !world.IdleSeats.Allows(world, sitter.Id, seat.Building, seat.Spot))
            {
                continue;
            }

            int knownOwner = sitter.OwnerOf(seat.Building);
            if (!OnSharedSeatNode(world, sitter.Slot, seat.Building, seat.Spot, knownOwner)
                || !ClaimSharedSeat(world, sitter.Slot, seat.Building, seat.Spot, sitting: true, knownOwner))
            {
                continue;
            }

            board.SitClaims[sitter.Slot] = seat;
            return true;
        }

        return false;
    }

    /// <summary>
    /// The nearest piece the member may take, as an index of its town's seats, -1 for none: a one-sitter piece no one claimed in this pass
    /// or sits on by an order or job, or a shared one with a node for it (the nearest is an engine choice, see <see cref="ClaimSitting"/>).
    /// </summary>
    int NearestFreeSit(World world, Sitter sitter)
    {
        var seats = sitter.Seats.Seats;
        int best = -1;
        float bestD = float.MaxValue;
        for (int i = 0; i < seats.Count; i++)
        {
            var seat = seats[i];
            bool shared = IsSharedTownSeat(world, seat.Building, seat.Spot);
            if (!sitter.Takes(seat.Spot.Kind) || !sitter.Mine(seat.Building) || DummyUsed(seat.Spot)
                || (!shared && (_seatTaken.TryGetValue(seat.Building, out var taken) && taken.Contains(seat.Index) || TakenByOrder(world, seat)))
                || !world.IdleSeats.Allows(world, sitter.Id, seat.Building, seat.Spot))
            {
                continue;
            }

            if (shared && !HasSharedSeatNode(world, sitter.Slot, seat.Building, seat.Spot, sitter.OwnerOf(seat.Building))) continue;

            float d = Vector3.DistanceSquared(seat.Spot.Position, sitter.At);
            if (d < bestD) (best, bestD) = (i, d);
        }

        return best;
    }

    /// <summary>
    /// <see cref="ClaimSittingFor"/> taking the piece it found: a node of a shared one (none left: the member's hold is released), a one-sitter
    /// one for this pass.
    /// </summary>
    void TakeSit(World world, Blackboard board, Sitter sitter, SeatClaim found)
    {
        if (IsSharedTownSeat(world, found.Building, found.Spot))
        {
            if (ClaimSharedSeat(world, sitter.Slot, found.Building, found.Spot, sitting: true, sitter.OwnerOf(found.Building)))
                board.SitClaims[sitter.Slot] = found;
            else
                ReleaseAiHold(world, sitter.Slot, sitting: true);

            return;
        }

        ReleaseAiHold(world, sitter.Slot, sitting: true);
        TakenOf(found.Building).Add(found.Index);
        board.SitClaims[sitter.Slot] = found;
    }

    /// <summary>
    /// The guard posts of 157 Static town guard (<c>AI::findGuardNodeForTown</c>, docs/game/ai-tasks.md "Town goals"): a member whose goal
    /// is 157 keeps the post it holds (and holds onto it through a brief <see cref="TaskType.Idle"/> gap between commitments while 157 stays open),
    /// a town post or one of its home gate's (the original keeps a current target that is still a node, so a member switching from 38 keeps its gate
    /// post: <see cref="KeepsGatePost"/>), else reclaims a free post it already stands on or draws uniformly among its town's guard posts no one
    /// holds (as the original's draw over the town's nodes held by no one else). A member on another goal, outside 157's hours, or whose home spots
    /// kept failing, lets its post go. None free: it holds none and its goal finds nothing (<see cref="AiSystem.NodeGoalFindsNothing"/>).
    /// </summary>
    public void ClaimTownPosts(World world, Blackboard board, Squad squad, TownPlaceIndex places)
    {
        int hour = world.Hour;
        var posts = places.Of(board.HomeTown).Posts;
        for (int k = 0; k < squad.Members.Count; k++)
        {
            var id = squad.Members[k];
            if (!world.Characters.TryResolveNext(id, out int s) || world.Characters.Cold(s) is not { Ai: { } mind } cold) continue;

            bool keeps = TownGuardOpen(world, board, squad, s, id, cold, mind, hour);
            if (mind.TownPost is { } held && (!keeps || world.Fixtures.IsDestroyed(held.Building)))
            {
                TownPostsTakenOf(held.Building).Remove(held.Index);
                mind.TownPost = null;
            }

            bool onTownGuard = mind.Goal?.Task.Type == TaskType.StandAtGuardNodeHometownOutside && !mind.HomeUnreachable;
            if (!onTownGuard || mind.TownPost is not null) continue;
            if (KeepsGatePost(world, board, mind)) continue;

            mind.TownPost = DrawPost(world, s, id, posts);
            if (mind.TownPost is { } got) TownPostsTakenOf(got.Building).Add(got.Index);
        }
    }

    /// <summary>
    /// Whether a member may keep its held 157 Static town guard post: its home is reachable, it is up and free, its goal is 157, idle or unset,
    /// and its role list has an open, eligible 157 goal at <paramref name="hour"/>.
    /// </summary>
    static bool TownGuardOpen(World world, Blackboard board, Squad squad, int slot, CharacterId id, CharacterCold cold, AiMind mind, int hour)
    {
        if (mind.HomeUnreachable) return false;
        if (!world.Characters.Next[slot].Alive || cold.IsImprisoned || !cold.CarriedBy.IsNone || cold.Medical is { Incapacitated: true })
            return false;

        if (mind.Goal is { } goal && goal.Task.Type is not (TaskType.StandAtGuardNodeHometownOutside or TaskType.Idle)) return false;

        var roles = RolesOf(world, board, squad, id, cold);
        for (int g = 0; g < roles.Count; g++)
        {
            if (roles[g].InWindow(hour) && roles[g].Task.Type == TaskType.StandAtGuardNodeHometownOutside
                && TaskStart.Eligible(world, cold, TaskType.StandAtGuardNodeHometownOutside))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether a 157 member holding no town post keeps the post of its home gate it holds (<see cref="AiSystem.GateSpot"/>): not at a ruined gate,
    /// whose posts count as gone as a ruined building's town posts do (<see cref="ClaimTownPosts"/>).
    /// </summary>
    static bool KeepsGatePost(World world, Blackboard board, AiMind mind)
    {
        if (AiSystem.GateSpot(board, mind, TaskType.StandAtGuardNodeHometownOutside) is null) return false;

        return !world.Fixtures.IsDestroyed(board.Gate!.Value.Building);
    }

    /// <summary>
    /// One of <paramref name="posts"/> no one holds: the nearest free one the character already stands on (<see cref="StandingPostRadiusSq"/>),
    /// else drawn uniformly by the character's roll of this tick; null when all are held.
    /// </summary>
    SeatClaim? DrawPost(World world, int slot, CharacterId self, IReadOnlyList<SeatClaim> posts)
    {
        if (StandingTownPost(world.Characters.Next[slot].Position, posts) is { } standing) return standing;

        int free = 0;
        foreach (var p in posts) if (!PostHeld(p)) free++;
        if (free == 0) return null;
        ulong salt = SeedSalts.AiTarget ^ (ulong)world.Tick << 8 ^ (ulong)TaskType.StandAtGuardNodeHometownOutside;
        ulong roll = Rng.Hash(world.Seed, Rng.Key(self), RngPurpose.Think, salt);
        int pick = Rng.Int(roll, free);
        foreach (var p in posts)
            if (!PostHeld(p) && pick-- == 0) return p;
        return null;
    }

    /// <summary>
    /// The nearest unheld post of <paramref name="posts"/> within <see cref="StandingPostRadiusSq"/> flat and <see cref="AiSystem.FloorSlack"/>
    /// vertically of <paramref name="at"/>; null when none is that close.
    /// </summary>
    SeatClaim? StandingTownPost(Vector3 at, IReadOnlyList<SeatClaim> posts)
    {
        SeatClaim? best = null;
        float bestD = StandingPostRadiusSq;
        for (int i = 0; i < posts.Count; i++)
        {
            var p = posts[i];
            if (PostHeld(p) || MathF.Abs(p.Spot.Position.Y - at.Y) > AiSystem.FloorSlack) continue;
            float d = Vector2.DistanceSquared(Flat(p.Spot.Position), Flat(at));
            if (d <= bestD) (best, bestD) = (p, d);
        }

        return best;
    }

    /// <summary>
    /// The town and home guard posts the members hold, reserved for every squad before any draws (as <see cref="ReserveSeats"/>).
    /// Only town posts matching an eligible 157 guard and home guard posts an eligible 38 / 268 guard stands on (<see cref="AiMind.HomeGuardHeld"/>,
    /// <see cref="HoldsHomePost"/>) are reserved, so a member who stopped guarding frees its post at once.
    /// </summary>
    void ReservePosts(World world)
    {
        int hour = world.Hour;
        foreach (var squad in world.Squads.All)
        {
            if (squad.Ai is not { } board) continue;

            foreach (var id in squad.Members)
            {
                if (!world.Characters.TryResolveNext(id, out int s) || world.Characters.Cold(s) is not { Ai: { } mind } cold)
                    continue;

                if (mind.TownPost is { } post && !world.Fixtures.IsDestroyed(post.Building)
                    && TownGuardOpen(world, board, squad, s, id, cold, mind, hour))
                {
                    TownPostsTakenOf(post.Building).Add(post.Index);
                }

                if (mind is { HomeGuardHeld: true, HomeGuardPost: { } homePost } && HoldsHomePost(mind)
                    && HomeGuardOpen(world, board, squad, s, id, cold, mind, hour, out _) == homePost.Building)
                {
                    HoldersOf(homePost).Add(homePost.Index);
                }
            }
        }
    }

    /// <summary>
    /// The home guard posts of a squad's members guarding on 38 / 268 in a non-gate home building, on the package cadence (serial, members in
    /// order). A post is held only by the guard standing on it (<c>Task_StandAtNode</c>'s update <c>FUN_140354b90</c> writes the holder and its end
    /// <c>FUN_140354d30</c> clears it, <b>Verified</b>), and the finders skip posts held by another (<c>FUN_14038ab50</c>, <c>FUN_14038c2f0</c>,
    /// <b>Verified</b>), so several guards may walk to one post: the first to reach it holds it, and the others' goal fails there
    /// (<see cref="AiMind.HomeGuardPostLost"/>) and they choose again. A member whose goal ends or moves on to another frees its post. The posts
    /// off the home's doors come from <paramref name="places"/> (<see cref="DrawHomeGuardPost"/>).
    /// </summary>
    public void ClaimHomeGuardPosts(World world, Blackboard board, Squad squad, TownPlaceIndex places, float reach)
    {
        int hour = world.Hour;
        var townPosts = places.Of(board.HomeTown).Posts;
        for (int k = 0; k < squad.Members.Count; k++)
        {
            var id = squad.Members[k];
            if (!world.Characters.TryResolveNext(id, out int s) || world.Characters.Cold(s) is not { Ai: { } mind } cold)
                continue;

            var guardHome = HomeGuardOpen(world, board, squad, s, id, cold, mind, hour, out bool outdoors);
            if (mind.HomeGuardPost is { } held && held.Building != guardHome) ReleaseHomeGuardPost(mind, held);
            else if (mind is { HomeGuardHeld: true, HomeGuardPost: { } stood } && !HoldsHomePost(mind)) ReleaseHold(mind, stood);

            if (guardHome is null || mind.HomeGuardPost is not null) continue;

            var at = world.Characters.Next[s].Position;
            ReclaimStandingHomePost(at, mind, guardHome, HomeSpotKind.Guard);
            if (outdoors && mind.HomeGuardPost is null) ReclaimStandingDoorPost(at, mind, guardHome, townPosts);
        }

        for (int k = 0; k < squad.Members.Count; k++)
        {
            var id = squad.Members[k];
            if (!world.Characters.TryResolveNext(id, out int s) || world.Characters.Cold(s) is not { Ai: { } mind } cold)
                continue;

            var guardHome = HomeGuardOpen(world, board, squad, s, id, cold, mind, hour, out bool outdoors);
            if (guardHome is null) continue;

            var doorPosts = outdoors ? townPosts : [];
            if (mind.HomeGuardPost is null && FreeGuardPosts(guardHome, doorPosts) == 0)
                ReclaimStandingHomePost(world.Characters.Next[s].Position, mind, guardHome, HomeSpotKind.General);

            ClaimHomeGuardPost(world, id, mind, guardHome, doorPosts);
            ArriveAtHomePost(world.Characters.Next[s].Position, mind, reach);
        }
    }

    /// <summary>
    /// Whether a member still holds its home guard post: before its first goal (a save load) or while the 38 / 268 goal that claimed it is still
    /// running (<see cref="AiMind.HomeGuardPostTick"/> &gt;= <see cref="AiMind.GoalTick"/>); a goal that ended and was taken up anew freed the post
    /// (<c>FUN_140354d30</c>).
    /// </summary>
    static bool HoldsHomePost(AiMind mind) =>
        mind.Goal is null
        || mind.Goal.Task.Type is TaskType.StandAtGuardNodeHomebuilding or TaskType.StandAtGuardNodeHomebuildingIndoorsOnly
        && mind.HomeGuardPostTick >= mind.GoalTick;

    /// <summary>
    /// A guard on 38 / 268 within <paramref name="reach"/> of its post (the act-out's arrival, flat, on the post's floor) holds it when nobody else
    /// does; otherwise it loses the post and its goal fails (<c>FUN_140354b90</c>: a holder other than itself sets the task's failed flag).
    /// </summary>
    void ArriveAtHomePost(Vector3 at, AiMind mind, float reach)
    {
        if (mind.HomeGuardHeld || !HoldsHomePost(mind) || mind.Goal is null || mind.HomeGuardPost is not { } post) return;

        var spot = post.Spot.Position;
        if (Vector2.DistanceSquared(Flat(spot), Flat(at)) > reach * reach || MathF.Abs(spot.Y - at.Y) > AiSystem.FloorSlack) return;

        if (HoldersOf(post).Add(post.Index))
        {
            mind.HomeGuardHeld = true;
            return;
        }

        mind.HomeGuardPost = null;
        mind.HomeGuardPostLost = true;
    }

    /// <summary>
    /// Reclaims a free spot of <paramref name="kind"/> in <paramref name="home"/> that a guard at <paramref name="at"/> is already standing on
    /// (<see cref="StandingPostRadiusSq"/>), so a save load does not shuffle standing guards between posts. General nodes are reclaimed only when no
    /// guard post is free, so freshly spawned residents (placed on general nodes by <see cref="Population.PopulationSystem.MemberSpot"/>) walk to
    /// guard posts instead of holding their spawn spots.
    /// </summary>
    void ReclaimStandingHomePost(Vector3 at, AiMind mind, TownBuilding home, HomeSpotKind kind)
    {
        var taken = PostsTakenOf(home);
        int got = StandingHomeSpot(at, home, kind, taken);
        if (got < 0) return;

        mind.HomeGuardPost = new SeatClaim(home, got);
        mind.HomeGuardHeld = true;
        taken.Add(got);
    }

    /// <summary>
    /// <see cref="ReclaimStandingHomePost"/> for a post off one of <paramref name="home"/>'s doors, out of <paramref name="townPosts"/>.
    /// </summary>
    void ReclaimStandingDoorPost(Vector3 at, AiMind mind, TownBuilding home, IReadOnlyList<SeatClaim> townPosts)
    {
        if (StandingTownPost(at, townPosts) is not { } post || post.Building != home) return;

        mind.HomeGuardPost = post;
        mind.HomeGuardHeld = true;
        HoldersOf(post).Add(post.Index);
    }

    /// <summary>
    /// Index of the nearest unheld spot of <paramref name="kind"/> in <paramref name="home"/> within <see cref="StandingPostRadiusSq"/> flat and
    /// <see cref="AiSystem.FloorSlack"/> vertically of <paramref name="at"/>; -1 when none is that close.
    /// </summary>
    static int StandingHomeSpot(Vector3 at, TownBuilding home, HomeSpotKind kind, HashSet<int> taken)
    {
        int best = -1;
        float bestD = StandingPostRadiusSq;
        for (int i = 0; i < home.Spots.Count; i++)
        {
            var spot = home.Spots[i];
            if (spot.Kind != kind || taken.Contains(i) || MathF.Abs(spot.Position.Y - at.Y) > AiSystem.FloorSlack) continue;
            float d = Vector2.DistanceSquared(Flat(spot.Position), Flat(at));
            if (d <= bestD) (best, bestD) = (i, d);
        }

        return best;
    }

    /// <summary>
    /// Whether <paramref name="building"/> has at least one spot of <paramref name="kind"/> unheld in the current cadence pass. Read-only in
    /// parallel think: <see cref="_postTaken"/> is written only in the serial cadence step.
    /// </summary>
    public bool HasFreeSpot(TownBuilding building, HomeSpotKind kind)
    {
        var taken = _postTaken.GetValueOrDefault(building);
        for (int i = 0; i < building.Spots.Count; i++)
        {
            if (building.Spots[i].Kind == kind && (taken is null || !taken.Contains(i))) return true;
        }

        return false;
    }

    /// <summary>
    /// Whether no one holds at least one of a town's <paramref name="posts"/>. Read-only in parallel think, as <see cref="HasFreeSpot"/>.
    /// </summary>
    public bool HasFreePost(IReadOnlyList<SeatClaim> posts)
    {
        for (int i = 0; i < posts.Count; i++)
            if (!PostHeld(posts[i])) return true;

        return false;
    }

    /// <summary>
    /// The non-gate home building a member can guard on 38 / 268 now: null when the home is missing, destroyed or unreachable, the member is down,
    /// carried, imprisoned or running a non-guard goal (or claimed a turret before its first goal), or its role list has no open, eligible home guard
    /// goal at <paramref name="hour"/>. <paramref name="outdoors"/>: the goal it guards on, else the first open one, is 38, which may also stand off
    /// the home's doors; 268 is indoors only.
    /// </summary>
    static TownBuilding? HomeGuardOpen(World world, Blackboard board, Squad squad, int slot, CharacterId id, CharacterCold cold, AiMind mind,
        int hour, out bool outdoors)
    {
        outdoors = false;
        var home = board.Home;
        if (home is null || world.Fixtures.IsDestroyed(home) || mind.HomeUnreachable) return null;
        if (!world.Characters.Next[slot].Alive || cold.IsImprisoned || !cold.CarriedBy.IsNone || cold.Medical is { Incapacitated: true })
            return null;

        if (mind.Goal is { } goal
            && goal.Task.Type is not (TaskType.StandAtGuardNodeHomebuilding or TaskType.StandAtGuardNodeHomebuildingIndoorsOnly or TaskType.Idle))
        {
            return null;
        }

        if (mind.Goal is null && board.TurretClaims.ContainsKey(slot)) return null;

        var roles = RolesOf(world, board, squad, id, cold);
        for (int g = 0; g < roles.Count; g++)
        {
            var type = roles[g].Task.Type;
            if (!roles[g].InWindow(hour) || type is not (TaskType.StandAtGuardNodeHomebuilding or TaskType.StandAtGuardNodeHomebuildingIndoorsOnly))
                continue;

            if (AiSystem.GuardsGatePost(board, type) || !TaskStart.Eligible(world, cold, type)) continue;

            var guarding = mind.Goal is { Task.Type: not TaskType.Idle } on ? on.Task.Type : type;
            outdoors = guarding == TaskType.StandAtGuardNodeHomebuilding;
            return home;
        }

        return null;
    }

    /// <summary>
    /// Clears a member's home guard post (<paramref name="held"/>), freeing it when the member held it.
    /// </summary>
    void ReleaseHomeGuardPost(AiMind mind, SeatClaim held)
    {
        if (mind.HomeGuardHeld) ReleaseHold(mind, held);
        mind.HomeGuardPost = null;
    }

    /// <summary>
    /// Frees the home guard post a member stands on (<paramref name="held"/>), keeping it as the post it would go back to.
    /// </summary>
    void ReleaseHold(AiMind mind, SeatClaim held)
    {
        HoldersOf(held).Remove(held.Index);
        mind.HomeGuardHeld = false;
    }

    /// <summary>
    /// Gives a member guarding <paramref name="home"/> the post it goes to. A post chosen for the running 38 / 268 goal stays until the goal ends,
    /// as the pick keeps a current goal's target (<c>FUN_140510650</c>). Otherwise, watching a visitor (<see cref="AiMind.GuardVisitorHeld"/>), the
    /// guard post nearest it that nobody stands on (<c>FUN_14038ab50</c>); else its post kept while nobody else stands on it, or a drawn one
    /// (<c>FUN_14099e920</c>; <paramref name="doorPosts"/> as <see cref="DrawHomeGuardPost"/>). Posts others walk to are not held.
    /// </summary>
    void ClaimHomeGuardPost(World world, CharacterId id, AiMind mind, TownBuilding home, IReadOnlyList<SeatClaim> doorPosts)
    {
        if (mind.HomeGuardHeld) return;

        var taken = PostsTakenOf(home);
        bool onGuard = mind.Goal?.Task.Type is TaskType.StandAtGuardNodeHomebuilding or TaskType.StandAtGuardNodeHomebuildingIndoorsOnly;
        if (onGuard && mind.HomeGuardPost is not null && mind.HomeGuardPostTick >= mind.GoalTick) return;

        bool keep = mind.HomeGuardPost is { } kept && !HoldersOf(kept).Contains(kept.Index)
            && (kept.Spot.Kind == HomeSpotKind.Guard || FreeGuardPosts(home, doorPosts) == 0);
        if (!(onGuard && mind.GuardVisitorHeld is { } visitor && TakeNearVisitorPost(mind, home, visitor, taken)) && !keep)
        {
            DrawHomeGuardPost(world, id, mind, home, doorPosts);
        }

        if (onGuard && mind.HomeGuardPost is not null) mind.HomeGuardPostTick = world.Tick;
    }

    /// <summary>
    /// Sends the member to the guard post of <paramref name="home"/> nearest <paramref name="visitor"/> that nobody stands on; false, with its post
    /// kept, when none is free.
    /// </summary>
    static bool TakeNearVisitorPost(AiMind mind, TownBuilding home, Vector3 visitor, HashSet<int> taken)
    {
        int near = NearestFreeSpot(home, HomeSpotKind.Guard, visitor, taken);
        if (near < 0) return false;

        mind.HomeGuardPost = new SeatClaim(home, near);
        return true;
    }

    /// <summary>
    /// Draws a guard post nobody stands on: uniformly among those in <paramref name="home"/>, and, when fewer than two are free there, with them
    /// those of <paramref name="doorPosts"/> off its doors (<c>FUN_14038c2f0</c>, <b>Verified</b>; none for 268, indoors only). Else such a general
    /// node of the home; the member goes to none when every one is held.
    /// </summary>
    void DrawHomeGuardPost(World world, CharacterId id, AiMind mind, TownBuilding home, IReadOnlyList<SeatClaim> doorPosts)
    {
        var taken = PostsTakenOf(home);
        int inside = FreeSpots(home, HomeSpotKind.Guard, taken), free = FreeGuardPosts(home, doorPosts);
        if (free == 0)
        {
            int general = DrawFreeSpot(world, id, home, HomeSpotKind.General, taken);
            mind.HomeGuardPost = general < 0 ? null : new SeatClaim(home, general);
            return;
        }

        int pick = DrawOf(world, id, HomeSpotKind.Guard, free);
        mind.HomeGuardPost = pick < inside
            ? new SeatClaim(home, FreeSpotAt(home, HomeSpotKind.Guard, taken, pick))
            : FreeDoorPostAt(home, doorPosts, pick - inside);
    }

    /// <summary>
    /// How many guard posts of <paramref name="home"/> nobody stands on a draw takes from (<see cref="DrawHomeGuardPost"/>).
    /// </summary>
    int FreeGuardPosts(TownBuilding home, IReadOnlyList<SeatClaim> doorPosts)
    {
        int free = FreeSpots(home, HomeSpotKind.Guard, PostsTakenOf(home));
        if (free >= 2) return free;

        for (int i = 0; i < doorPosts.Count; i++)
            if (doorPosts[i].Building == home && !PostHeld(doorPosts[i])) free++;

        return free;
    }

    /// <summary>
    /// The <paramref name="pick"/>-th of <paramref name="doorPosts"/> off <paramref name="home"/>'s doors nobody holds; null past the last.
    /// </summary>
    SeatClaim? FreeDoorPostAt(TownBuilding home, IReadOnlyList<SeatClaim> doorPosts, int pick)
    {
        for (int i = 0; i < doorPosts.Count; i++)
            if (doorPosts[i].Building == home && !PostHeld(doorPosts[i]) && pick-- == 0) return doorPosts[i];

        return null;
    }

    /// <summary>
    /// Index of the unheld spot of <paramref name="kind"/> in <paramref name="home"/> nearest to <paramref name="to"/> (3D, <c>FUN_14038ab50</c>);
    /// -1 when none is free.
    /// </summary>
    static int NearestFreeSpot(TownBuilding home, HomeSpotKind kind, Vector3 to, HashSet<int> taken)
    {
        int best = -1;
        float bestD = float.MaxValue;
        for (int i = 0; i < home.Spots.Count; i++)
        {
            if (home.Spots[i].Kind != kind || taken.Contains(i)) continue;
            float d = Vector3.DistanceSquared(home.Spots[i].Position, to);
            if (d < bestD) (best, bestD) = (i, d);
        }

        return best;
    }

    /// <summary>
    /// Index of one unheld spot of <paramref name="kind"/> in <paramref name="home"/> drawn uniformly by the character's roll; -1 when none is free.
    /// </summary>
    static int DrawFreeSpot(World world, CharacterId self, TownBuilding home, HomeSpotKind kind, HashSet<int> taken)
    {
        int free = FreeSpots(home, kind, taken);
        return free == 0 ? -1 : FreeSpotAt(home, kind, taken, DrawOf(world, self, kind, free));
    }

    /// <summary>
    /// The character's roll of this tick for a home post of <paramref name="kind"/>, below <paramref name="free"/>.
    /// </summary>
    static int DrawOf(World world, CharacterId self, HomeSpotKind kind, int free)
    {
        ulong salt = SeedSalts.AiTarget ^ (ulong)world.Tick << 8 ^ (ulong)TaskType.StandAtGuardNodeHomebuilding ^ (ulong)kind;
        return Rng.Int(Rng.Hash(world.Seed, Rng.Key(self), RngPurpose.Think, salt), free);
    }

    /// <summary>
    /// How many spots of <paramref name="kind"/> in <paramref name="home"/> are not in <paramref name="taken"/>.
    /// </summary>
    static int FreeSpots(TownBuilding home, HomeSpotKind kind, HashSet<int> taken)
    {
        int free = 0;
        for (int i = 0; i < home.Spots.Count; i++)
            if (home.Spots[i].Kind == kind && !taken.Contains(i)) free++;

        return free;
    }

    /// <summary>
    /// Index of the <paramref name="pick"/>-th spot <see cref="FreeSpots"/> counts; -1 past the last.
    /// </summary>
    static int FreeSpotAt(TownBuilding home, HomeSpotKind kind, HashSet<int> taken, int pick)
    {
        for (int i = 0; i < home.Spots.Count; i++)
            if (home.Spots[i].Kind == kind && !taken.Contains(i) && pick-- == 0) return i;

        return -1;
    }

    /// <summary>
    /// Whether someone holds the town post <paramref name="post"/> in this cadence pass.
    /// </summary>
    bool PostHeld(SeatClaim post) => _townPostTaken.TryGetValue(post.Building, out var taken) && taken.Contains(post.Index);

    /// <summary>
    /// The guard posts of <paramref name="building"/> held in this cadence pass.
    /// </summary>
    HashSet<int> PostsTakenOf(TownBuilding building) => _postTaken.TryGetValue(building, out var taken) ? taken : _postTaken[building] = [];

    /// <summary>
    /// The posts of <paramref name="post"/>'s building held in this cadence pass, off its doors or in it as <paramref name="post"/> is.
    /// </summary>
    HashSet<int> HoldersOf(SeatClaim post) => post.Post is null ? PostsTakenOf(post.Building) : TownPostsTakenOf(post.Building);

    /// <summary>
    /// The town guard posts off <paramref name="building"/>'s doors held in this cadence pass.
    /// </summary>
    HashSet<int> TownPostsTakenOf(TownBuilding building) =>
        _townPostTaken.TryGetValue(building, out var taken) ? taken : _townPostTaken[building] = [];

    /// <summary>
    /// The town a member standing at <paramref name="at"/> sits around in: the placed town it stands in (<see cref="PopulationData.TownAt"/>),
    /// else the outpost the squad has as its town when it stands within that outpost's radius (Meitou only: the original plans no goals for the
    /// player's squads, and only those have an outpost as their town); none outside both.
    /// </summary>
    CampaignTown SitTown(World world, Blackboard board, Vector3 at)
    {
        if (data.TownAt(at) is >= 0 and var site) return CampaignTown.OfSite(site);

        var home = board.HomeTown;
        if (home.PlayerTown <= 0 || world.Buildings.FindTown(home.PlayerTown) is not { } outpost)
            return CampaignTown.None;
        return Vector2.DistanceSquared(Flat(at), Flat(outpost.Position)) <= outpost.Radius * outpost.Radius ? home : CampaignTown.None;
    }

    /// <summary>
    /// Whether a member standing in <paramref name="town"/> may sit around there (the town gate of <c>FUN_1408caf00</c>): a non-player character
    /// needs the squad's home town or a town owned by the squad's faction, a player-side one a town owned by the player's faction (no home test).
    /// </summary>
    bool MaySitIn(World world, Blackboard board, Squad squad, CampaignTown town, bool playerSide)
    {
        int owner = town.Owner(world, data);
        if (playerSide) return owner >= 0 && data.IsPlayerFaction(world, owner);
        return town == board.HomeTown || owner >= 0 && owner == squad.Faction;
    }

    /// <summary>
    /// Whether a character sits on a player-built seat piece (an outpost's, <see cref="OutpostSeats"/>) by the player's order or job: such a
    /// sitter operates it (<see cref="Operated"/>), so no member claims it. A placed town's pieces are reserved as before
    /// (<see cref="ReserveSeats"/>).
    /// </summary>
    internal static bool TakenByOrder(World world, SeatClaim seat) =>
        seat.Building.RuntimeKey is not null && !IsSharedTownSeat(world, seat.Building, seat.Spot) && Operated(world, seat.Spot.Position);

    /// <summary>
    /// Whether sitting around takes a piece of furniture of this kind (bits CHAIR and THRONE of the mask; TRAINING too unless
    /// <paramref name="dummies"/> is false).
    /// </summary>
    internal static bool Sittable(HomeSpotKind kind, bool dummies) =>
        kind is HomeSpotKind.Chair or HomeSpotKind.ThroneSeat || dummies && kind == HomeSpotKind.Training;

    /// <summary>
    /// Marks every seat a squad's member holds from the last pass as taken, before any squad claims (the cadence pass; see <see cref="ClaimSeats"/>).
    /// </summary>
    void ReserveSeats(World world)
    {
        CollectUsedDummies(world);
        CollectOperators(world);
        _checkedBuildings.Clear();
        foreach (var squad in world.Squads.All)
        {
            if (squad.Ai is not { } board) continue;
            foreach (var building in Buildings(board))
            {
                if (!_checkedBuildings.Add(building)) continue;

                var taken = TakenOf(building);
                TakeOperatedSeats(world, building, taken);
                TakeUsedDummies(world, building, taken);
            }

            foreach (var spot in board.SeatClaims.Values) Reserve(world, board, spot);

            foreach (var claim in board.SitClaims.Values)
            {
                if (!IsSharedTownSeat(world, claim.Building, claim.Spot)) TakenOf(claim.Building).Add(claim.Index);
            }
        }
    }

    /// <summary>
    /// Marks a seat a member holds taken in the building it is in (the package's bar first, then the squad's own home).
    /// </summary>
    void Reserve(World world, Blackboard board, HomeSpot spot)
    {
        foreach (var building in Buildings(board))
        {
            if (SeatsOf(world, building).IndexOf(spot) is not (>= 0 and var i)) continue;
            if (!IsSharedTownSeat(world, building, spot)) TakenOf(building).Add(i);
            return;
        }
    }

    /// <summary>
    /// The kinds of furniture staying home (43) takes: the functions of the mask 0x2049a of <c>FUN_1408cbc00</c> (MINE, RESEARCH, REFINERY, TRAINING,
    /// CRAFTING, CHAIR; <b>Verified</b>).
    /// </summary>
    static bool StaysAt(HomeSpotKind kind) => kind is HomeSpotKind.Chair or HomeSpotKind.Training or HomeSpotKind.Workstation;

    /// <summary>
    /// A piece staying home takes, drawn at random from those no one claimed (the finder draws from its list, <c>FUN_1409fb020</c> with
    /// <c>FUN_1409b3b40</c>), a new draw at each pass (the roll keyed by the tick); -1: none free.
    /// </summary>
    static int FreeFurniture(World world, int slot, TownBuilding building, HomeSeats seats, HashSet<int> taken, CharacterId who)
    {
        bool Free(int i)
        {
            var spot = seats.At(i);
            bool shared = IsSharedTownSeat(world, building, spot);
            if ((!shared && taken.Contains(i)) || !StaysAt(spot.Kind) || !world.IdleSeats.Allows(world, who, building, spot)) return false;

            return !shared || HasSharedSeatNode(world, slot, building, spot);
        }

        int free = 0;
        for (int i = 0; i < seats.Count; i++)
            if (Free(i)) free++;
        if (free == 0) return -1;

        ulong salt = SeedSalts.AiTarget ^ 0x43 ^ (ulong)world.Tick << 8;
        int pick = Rng.Int(Rng.Hash(world.Seed, Rng.Key(who), RngPurpose.Think, salt), free);
        for (int i = 0; i < seats.Count; i++)
            if (Free(i) && pick-- == 0) return i;
        return -1;
    }

    /// <summary>
    /// The first free spot of <paramref name="kind"/> in <paramref name="bar"/>, or with <paramref name="near"/> the nearest free one to it; -1:
    /// none.
    /// </summary>
    static int FreeSeat(World world, int slot, CharacterId who, TownBuilding bar, HashSet<int> taken, HomeSpotKind kind, Vector3? near = null)
    {
        int best = -1;
        float bestD = float.MaxValue;
        for (int i = 0; i < bar.Spots.Count; i++)
        {
            var spot = bar.Spots[i];
            if (spot.Kind != kind) continue;

            bool shared = IsSharedTownSeat(world, bar, spot);
            if ((!shared && taken.Contains(i)) || !world.IdleSeats.Allows(world, who, bar, spot)) continue;
            if (shared && !HasSharedSeatNode(world, slot, bar, spot)) continue;

            if (near is not { } p) return i;
            float d = Vector3.DistanceSquared(spot.Position, p);
            if (d < bestD) (best, bestD) = (i, d);
        }

        return best;
    }

    /// <summary>
    /// Whether <paramref name="spot"/> in <paramref name="building"/> is a registered shared seat with a canonical seat key.
    /// </summary>
    static bool IsSharedTownSeat(World world, TownBuilding building, HomeSpot spot) =>
        world.Furniture.HasSharedSeats && world.Furniture.IsSharedSeat(spot.Record) && FixtureRegistry.SeatKeyOf(building, spot) is not null;

    /// <summary>
    /// Resolves the canonical key, owner faction, registered rule, and use nodes for a registered shared town or outpost seat.
    /// </summary>
    static bool TrySharedSeat(World world, TownBuilding building, HomeSpot spot, out string key, out int owner, out FurnitureUse use,
        out UseNode[] nodes, int knownOwner = -1)
    {
        key = "";
        owner = -1;
        use = null!;
        nodes = [];
        if (!world.Furniture.HasSharedSeats || spot.Record is not { } record || !world.Furniture.IsSharedSeat(record)) return false;
        if (FixtureRegistry.SeatKeyOf(building, spot) is not { } seatKey) return false;
        if (world.Furniture.UseOf(record) is not { } foundUse) return false;
        var foundNodes = world.Furniture.NodesOf(record);
        if (foundNodes.Length == 0) return false;

        key = seatKey;
        use = foundUse;
        nodes = foundNodes;
        owner = SeatOwnerOf(world, building, seatKey, knownOwner);
        return true;
    }

    /// <summary>
    /// The owning faction of a town or outpost seat (-1 when unowned), for <see cref="FurnitureNode.Private"/> and <see cref="IFurniturePolicy"/>.
    /// </summary>
    static int SeatOwnerOf(World world, TownBuilding building, string seatKey, int knownOwner)
    {
        if (building.RuntimeKey is not null && world.Buildings.Find(seatKey) is { } built) return built.Owner;
        if (world.Fixtures.FindSeat(seatKey) is { } seatSpot) return seatSpot.Owner;
        if (knownOwner >= 0) return knownOwner;
        return world.Fixtures.OwnerOf(building.Key);
    }

    /// <summary>
    /// Rotation of a town or player-built seat for matching <see cref="FurnitureRegistry.IsOnNode"/> and <see cref="FurnitureRegistry.SeatNodePose"/>
    /// (preserves full 3D rotation on tilted player-built benches).
    /// </summary>
    static Quaternion SeatRotationOf(World world, TownBuilding building, string seatKey, HomeSpot spot) =>
        building.RuntimeKey is not null && world.Buildings.Find(seatKey) is { } built
            ? built.Rotation
            : SimRotation.AroundAxis(Vector3.UnitY, spot.PlacementYaw);

    /// <summary>
    /// Whether character <paramref name="slot"/> has an existing or free allowed node on registered shared seat <paramref name="spot"/>. Serial only.
    /// </summary>
    static bool HasSharedSeatNode(World world, int slot, TownBuilding building, HomeSpot spot, int knownOwner = -1)
    {
        if (!FurnitureRegistry.IsRestingCandidate(world.Characters.Cold(slot))) return false;
        if (!TrySharedSeat(world, building, spot, out var key, out int owner, out var use, out var nodes, knownOwner)) return false;
        var rot = SeatRotationOf(world, building, key, spot);
        return world.Furniture.HoldNode(world, slot, key, spot.Record!, FurnitureKind.Seat, owner, spot.Position, rot, nodes, use,
            world.Furniture.SeatMaxUsers(spot.Record!), flatOnNode: false, claim: false, machine: world.Machines.Find(key)) >= 0;
    }

    /// <summary>
    /// Whether character <paramref name="slot"/> is physically resting on a free allowed node of registered shared seat <paramref name="spot"/>
    /// (for post-load preservation so seated townspeople keep their exact bench and node).
    /// </summary>
    static bool OnSharedSeatNode(World world, int slot, TownBuilding building, HomeSpot spot, int knownOwner = -1)
    {
        if (!FurnitureRegistry.IsRestingCandidate(world.Characters.Cold(slot))) return false;
        if (!TrySharedSeat(world, building, spot, out var key, out int owner, out var use, out var nodes, knownOwner)) return false;
        var rot = SeatRotationOf(world, building, key, spot);
        var pos = world.Characters.Next[slot].Position;
        var me = world.Characters.IdOf(slot);
        int faction = world.Characters.Cold(slot)?.Faction ?? -1;
        for (int i = 0; i < nodes.Length; i++)
        {
            if (!FurnitureRegistry.IsOnNode(spot.Position, rot, nodes[i].At, pos, flat: false)) continue;
            var held = world.Furniture.HeldNodeOf(key, me);
            if (held == i) return world.Furniture.AllowsNode(world, me, faction, key, spot.Record!, FurnitureKind.Seat, owner, use, i);
            if (world.Furniture.AllowsNode(world, me, faction, key, spot.Record!, FurnitureKind.Seat, owner, use, i))
                return world.Furniture.HoldNode(world, slot, key, spot.Record!, FurnitureKind.Seat, owner, spot.Position, rot, nodes, use,
                    world.Furniture.SeatMaxUsers(spot.Record!), flatOnNode: false, claim: false, machine: world.Machines.Find(key)) == i;
        }

        return false;
    }

    /// <summary>
    /// Index of a registered shared chair in <paramref name="building"/> whose node character <paramref name="slot"/> is already physically resting on;
    /// -1 when none matches.
    /// </summary>
    static int StandingSharedSeat(World world, int slot, CharacterId who, TownBuilding building, HomeSeats seats, bool barOnly)
    {
        int count = barOnly ? building.Spots.Count : seats.Count;
        for (int i = 0; i < count; i++)
        {
            var spot = barOnly ? building.Spots[i] : seats.At(i);
            if (spot.Kind != HomeSpotKind.Chair || !IsSharedTownSeat(world, building, spot)
                || !world.IdleSeats.Allows(world, who, building, spot))
                continue;
            if (OnSharedSeatNode(world, slot, building, spot)) return i;
        }

        return -1;
    }

    /// <summary>
    /// Claims (or keeps) a node in <see cref="World.Furniture"/> for autonomous AI sitter <paramref name="slot"/> on registered shared seat
    /// <paramref name="spot"/>, storing the resolved <see cref="SharedSeatHold"/> (including its serial clip override) on its <see cref="AiMind"/>.
    /// </summary>
    static bool ClaimSharedSeat(World world, int slot, TownBuilding building, HomeSpot spot, bool sitting, int knownOwner = -1)
    {
        var cold = world.Characters.Cold(slot);
        if (!FurnitureRegistry.IsRestingCandidate(cold))
        {
            ReleaseAiHold(world, slot, sitting);
            return false;
        }

        var mind = cold!.Ai!;
        if (!TrySharedSeat(world, building, spot, out var key, out int owner, out var use, out var nodes, knownOwner)) return false;

        // If switching away from a different shared seat on this claim slot, release the old one first.
        var previous = mind.SharedSeatOf(sitting);
        if (previous is { } prev && prev.Key != key) ReleaseAiHold(world, slot, sitting);

        var rot = SeatRotationOf(world, building, key, spot);
        int node = world.Furniture.HoldNode(world, slot, key, spot.Record!, FurnitureKind.Seat, owner, spot.Position, rot, nodes, use,
            world.Furniture.SeatMaxUsers(spot.Record!), flatOnNode: false, claim: true, machine: world.Machines.Find(key));
        if (node < 0) return false;

        var rule = use.Node(node);
        var (worldPos, yaw) = FurnitureRegistry.SeatNodePose(spot.Position, rot, spot.PlacementYaw, spot.Yaw, in nodes[node], rule);
        var (_, faithfulYaw) = FurnitureRegistry.SeatNodePose(spot.Position, rot, spot.PlacementYaw, spot.FaithfulYaw, in nodes[node], rule);
        var clip = world.Furniture.ClipOf(world, world.Characters.IdOf(slot), key, spot.Record!, FurnitureKind.Seat, owner, use, node, spot.SitClip);
        var hold = new SharedSeatHold(key, spot.Record!, owner, node, worldPos, yaw, faithfulYaw, clip);
        if (sitting) mind.SitHold = hold;
        else mind.SeatHold = hold;
        return true;
    }

    /// <summary>
    /// Releases character <paramref name="slot"/>'s autonomous shared-seat node reservation for <paramref name="sitting"/> (sitting-around vs
    /// bar/stay-home), freeing the node in <see cref="World.Furniture"/> unless in a parallel phase (where serial pruning collects it) or the
    /// character's other claim slot / explicit operate task still holds the same seat. When <paramref name="expectedSquad"/> is supplied, skips
    /// releasing if <paramref name="slot"/> now belongs to a different squad (protects reused slots and squad transfers).
    /// </summary>
    internal static void ReleaseAiHold(World world, int slot, bool sitting, Squad? expectedSquad = null)
    {
        if ((uint)slot >= (uint)world.Characters.HighWater || world.Characters.Cold(slot) is not { Ai: { } mind } cold) return;
        if (expectedSquad is not null && mind.Squad != expectedSquad) return;

        var current = mind.SharedSeatOf(sitting);
        if (current is not { } hold) return;

        if (sitting) mind.SitHold = null;
        else mind.SeatHold = null;

        var other = mind.SharedSeatOf(!sitting);
        if (world.Characters.Phase != TablePhase.Parallel)
        {
            bool explicitSame = world.Characters.Next[slot].Alive && world.Characters.Next[slot].Task == (byte)CharacterTask.Operate
                && cold.OperateSite == hold.Key;
            if (other?.Key != hold.Key && !explicitSame)
                world.Furniture.Release(hold.Key, world.Characters.IdOf(slot));
        }

        if (other is null) FurnitureRegistry.ClearSeatClipStart(in world.Characters.Next[slot], cold);
    }

    /// <summary>
    /// Puts yielding autonomous sitter <paramref name="slot"/> off registered shared seat <paramref name="key"/> for an explicit sitter taking its
    /// node (<see cref="FurnitureRegistry.HoldNode"/>; serial phases only): drops its hold and claim there and stands it up. One on the node only
    /// through the on-node grace after a load (no hold or claim there yet) is stood up too, else it stays seated on the node the explicit sitter
    /// takes until its squad's next claim pass. The caller hands the node over.
    /// </summary>
    internal static void EvictFromSeat(World world, int slot, string key)
    {
        if ((uint)slot >= (uint)world.Characters.HighWater || world.Characters.Cold(slot) is not { Ai: { } mind } cold) return;

        var board = mind.Squad?.Ai;
        bool sits = mind.SitHold?.Key == key || SitClaimKey(board, slot) == key;
        bool seats = mind.SeatHold?.Key == key || SeatClaimKey(board, slot) == key;
        bool grace = !sits && !seats;

        // The holds are dropped without releasing their nodes: the caller hands the node over itself.
        if (mind.SitHold?.Key == key) mind.SitHold = null;
        if (mind.SeatHold?.Key == key) mind.SeatHold = null;
        if (sits) board?.SitClaims.Remove(slot);
        if (seats) board?.DropSeatClaim(slot);

        FurnitureRegistry.ClearSeatClipStart(in world.Characters.Next[slot], cold);
        if (sits || (grace && mind.SitHold is null)) AiSystem.AbandonSeat(world, slot, sitting: true);
        if (seats || (grace && mind.SeatHold is null)) AiSystem.AbandonSeat(world, slot, sitting: false);
    }

    /// <summary>
    /// The seat key of member <paramref name="slot"/>'s sitting-around claim on <paramref name="board"/>; null without one.
    /// </summary>
    static string? SitClaimKey(Blackboard? board, int slot) =>
        board is not null && board.SitClaims.TryGetValue(slot, out var claim)
            ? FixtureRegistry.SeatKeyOf(claim.Building, claim.Spot)
            : null;

    /// <summary>
    /// The seat key of member <paramref name="slot"/>'s bar or staying-home claim on <paramref name="board"/>; null without one.
    /// </summary>
    static string? SeatClaimKey(Blackboard? board, int slot) =>
        board is not null && board.SeatClaims.TryGetValue(slot, out var spot) && board.SeatClaimBuildings.TryGetValue(slot, out var building)
            ? FixtureRegistry.SeatKeyOf(building, spot)
            : null;

    /// <summary>
    /// Whether character <paramref name="slot"/> still validly holds its autonomous <paramref name="hold"/> in <see cref="World.Furniture"/>,
    /// remains eligible to rest (<see cref="FurnitureRegistry.IsRestingCandidate"/>), and every registered <see cref="IFurniturePolicy"/> still
    /// permits that node.
    /// </summary>
    internal static bool StillHoldsSharedSeat(World world, int slot, CharacterId id, in SharedSeatHold hold)
    {
        var cold = world.Characters.Cold(slot);
        if (!FurnitureRegistry.IsRestingCandidate(cold)) return false;
        if (world.Furniture.HeldNodeOf(hold.Key, id) != hold.Node) return false;
        if (world.Furniture.UseOf(hold.Record) is not { } use) return false;
        return world.Furniture.AllowsNode(world, id, cold!.Faction, hold.Key, hold.Record, FurnitureKind.Seat, hold.Owner, use, hold.Node);
    }

    /// <summary>
    /// Refreshes the resolved clip on a validated <see cref="SharedSeatHold"/> serially in <see cref="RevalidateSeats"/> so dynamic
    /// <see cref="IFurniturePolicy.ClipOf"/> updates take effect without calling policies from parallel <see cref="AiSystem.Think"/>.
    /// </summary>
    static void RefreshHoldClip(World world, int slot, CharacterId id, AiMind mind, in SharedSeatHold hold, string? defaultClip, bool sitting)
    {
        if (world.Furniture.UseOf(hold.Record) is not { } use) return;
        var clip = world.Furniture.ClipOf(world, id, hold.Key, hold.Record, FurnitureKind.Seat, hold.Owner, use, hold.Node, defaultClip);
        if (clip == hold.Clip) return;

        var updated = hold with { Clip = clip };
        if (sitting) mind.SitHold = updated;
        else mind.SeatHold = updated;
        if (world.Characters.Next[slot].Task == (byte)CharacterTask.Rest && mind.SitClip is not null)
        {
            var type = mind.Goal?.Task.Type;
            bool activeGoal = sitting ? type is TaskType.SitAround or TaskType.SitOnThrone
                : type is TaskType.RelaxInTownPackage or TaskType.StayInHome;
            if (activeGoal) mind.SitClip = clip;
        }
    }

    #endregion

    #region Live seat validation

    /// <summary>
    /// The live check's verdict on a seat claim (<see cref="CheckClaim"/>).
    /// </summary>
    enum ClaimCheck
    {
        /// <summary>
        /// The claim stands (also a dead member's, whose shared node was let go).
        /// </summary>
        Keep,

        /// <summary>
        /// The slot now holds a character of another squad: the claim is dropped without touching that character.
        /// </summary>
        Stale,

        /// <summary>
        /// The seat is closed to the member, which held no shared node: the claim, its reservation and its seated task go.
        /// </summary>
        Lost,

        /// <summary>
        /// The seat is closed to the member or its shared node is no longer validly held: the claim, that node and its seated task go.
        /// </summary>
        LostHold,
    }

    /// <summary>
    /// Drops invalid claims before characters think or move, including a chair closed while its sitter is en route, and refreshes shared-seat clips
    /// serially. Runs on every schedule, independently of the package cadence; reservations and the character's own seated task are released together.
    /// Only the squads whose turn of <paramref name="turns"/>, by id, is <paramref name="turn"/> are checked (a server takes them in turns).
    /// Each claim is checked on every pass: code mods' seat filters and furniture policies are asked each time, the operators are stamped again
    /// before it, and the member's life, squad and hold have no change counter.
    /// </summary>
    internal void RevalidateSeats(World world, int turns, int turn)
    {
        world.Squads.OnTurn(turns, turn, _turnSquads);
        foreach (var squad in _turnSquads)
        {
            if (squad.Ai is not { } board) continue;

            if (board.SitClaims.Count > 0) RevalidateSits(world, squad, board);
            if (board.SeatClaims.Count > 0) RevalidateBarSeats(world, squad, board);
        }
    }

    /// <summary>
    /// Checks every squad's held seats (<see cref="RevalidateSeats(World, int, int)"/>).
    /// </summary>
    internal void RevalidateSeats(World world) => RevalidateSeats(world, 1, 0);

    /// <summary>
    /// The live check of <paramref name="board"/>'s sitting-around claims (<see cref="Blackboard.SitClaims"/>), in their order: a claim that no
    /// longer stands goes with its reservation or shared node and the member's seated task.
    /// </summary>
    void RevalidateSits(World world, Squad squad, Blackboard board)
    {
        // Removing a Dictionary entry does not invalidate its enumerator. The keys are walked and each claim copied once from its entry into a
        // local: the dictionary's own enumerator copies every entry, a large struct, into itself through a write barrier.
        foreach (int slot in board.SitClaims.Keys)
        {
            var claim = CollectionsMarshal.GetValueRefOrNullRef(board.SitClaims, slot);
            var check = CheckClaim(world, squad, slot, claim.Building, claim.Spot, sitting: true);
            if (check == ClaimCheck.Keep) continue;

            bool reserved = check == ClaimCheck.Lost || !IsSharedTownSeat(world, claim.Building, claim.Spot);
            if (check == ClaimCheck.LostHold) ReleaseAiHold(world, slot, sitting: true, expectedSquad: squad);
            else if (reserved) TakenOf(claim.Building).Remove(claim.Index);

            board.SitClaims.Remove(slot);
            if (check != ClaimCheck.Stale) AiSystem.AbandonSeat(world, slot, sitting: true);
        }
    }

    /// <summary>
    /// The live check of <paramref name="board"/>'s bar and staying-home claims (<see cref="Blackboard.SeatClaims"/>), in their order: a claim
    /// that no longer stands goes with its reservation or shared node and the member's seated task.
    /// </summary>
    void RevalidateBarSeats(World world, Squad squad, Blackboard board)
    {
        // As in RevalidateSits: the keys are walked and each spot copied once from its entry.
        foreach (int slot in board.SeatClaims.Keys)
        {
            if (!board.SeatClaimBuildings.TryGetValue(slot, out var building)) continue;

            var spot = CollectionsMarshal.GetValueRefOrNullRef(board.SeatClaims, slot);
            var check = CheckClaim(world, squad, slot, building, in spot, sitting: false);
            if (check == ClaimCheck.Keep) continue;

            bool reserved = check == ClaimCheck.Lost || !IsSharedTownSeat(world, building, spot);
            if (check == ClaimCheck.LostHold) ReleaseAiHold(world, slot, sitting: false, expectedSquad: squad);
            else if (reserved) Release(world, board, spot);

            board.DropSeatClaim(slot);
            if (check != ClaimCheck.Stale) AiSystem.AbandonSeat(world, slot, sitting: false);
        }
    }

    /// <summary>
    /// What the live check makes of member <paramref name="slot"/>'s seat claim on <paramref name="spot"/> of <paramref name="building"/>
    /// (<paramref name="sitting"/>: a sitting-around claim, else a bar or staying-home one). A dead member's claim is kept and its shared node
    /// let go; a slot that now holds a character of another squad (reused or transferred) is stale; a seat closed to it, or a shared node it no
    /// longer validly holds, is lost. A kept shared node has its clip refreshed.
    /// </summary>
    static ClaimCheck CheckClaim(World world, Squad squad, int slot, TownBuilding building, in HomeSpot spot, bool sitting)
    {
        if (!Alive(world, slot))
        {
            if (world.Furniture.HasSharedSeats) ReleaseAiHold(world, slot, sitting, expectedSquad: squad);
            return ClaimCheck.Keep;
        }

        var mind = world.Characters.Cold(slot)?.Ai;
        if (mind?.Squad != squad) return ClaimCheck.Stale;

        var id = world.Characters.IdOf(slot);
        var hold = mind.SharedSeatOf(sitting);
        bool ok = world.IdleSeats.Allows(world, id, building, spot)
            && (hold is not { } h || StillHoldsSharedSeat(world, slot, id, in h));
        if (!ok) return hold is null ? ClaimCheck.Lost : ClaimCheck.LostHold;

        if (hold is { } validHold) RefreshHoldClip(world, slot, id, mind, in validHold, spot.SitClip, sitting);
        return ClaimCheck.Keep;
    }

    /// <summary>
    /// Whether a claim's character slot still holds a living character.
    /// </summary>
    static bool Alive(World world, int slot) => (uint)slot < (uint)world.Characters.HighWater && world.Characters.Next[slot].Alive;

    #endregion

    #region Gate posts

    /// <summary>
    /// The posts of each gate held in the current cadence pass (derived, not hashed).
    /// </summary>
    readonly Dictionary<TownBuilding, HashSet<int>> _gatePostTaken = [];

    /// <summary>
    /// Gives the members with an open, eligible guard goal at their squad's gate a post of it (<see cref="AiMind.GatePost"/>,
    /// <see cref="AiSystem.GuardsGatePost"/>): keeps the held post through a brief <see cref="TaskType.Idle"/> gap between commitments and pre-claims
    /// before the first think so guards do not drop their post or walk back toward the gate centre; reclaims a free post a guard already stands on
    /// (first pass, so save loads do not shuffle standing guards), else draws uniformly among the posts no one holds; none when all are held (the
    /// home search <c>FUN_14099e920</c> takes a node held by no one or by the character, <b>Verified</b>). Then notes how many stay free.
    /// </summary>
    public void ClaimGatePosts(World world, Blackboard board, Squad squad)
    {
        int hour = world.Hour;
        var gate = board.Gate;
        var taken = gate is { } g ? GatePostsTakenOf(g.Building) : null;
        for (int k = 0; k < squad.Members.Count; k++)
        {
            var id = squad.Members[k];
            if (!world.Characters.TryResolveNext(id, out int s) || world.Characters.Cold(s) is not { Ai: { } mind } cold) continue;

            var gateHome = taken is not null ? GateGuardOpen(world, board, squad, s, id, cold, mind, hour) : null;
            if (mind.GatePost is { } held && held.Gate != gateHome)
            {
                GatePostsTakenOf(held.Gate).Remove(held.Index);
                mind.GatePost = null;
            }

            if (gateHome is not null && mind.GatePost is null
                && StandingGatePost(world.Characters.Next[s].Position, gate!.Value.Posts, taken!) is int atPost)
            {
                mind.GatePost = (gateHome, atPost);
                taken!.Add(atPost);
            }
        }

        if (taken is not null)
        {
            for (int k = 0; k < squad.Members.Count; k++)
            {
                var id = squad.Members[k];
                if (!world.Characters.TryResolveNext(id, out int s) || world.Characters.Cold(s) is not { Ai: { } mind } cold) continue;
                if (mind.GatePost is not null) continue;

                var gateHome = GateGuardOpen(world, board, squad, s, id, cold, mind, hour);
                if (gateHome is null) continue;
                if (DrawGatePost(world, id, gate!.Value.Posts.Count, taken) is int got)
                {
                    mind.GatePost = (gateHome, got);
                    taken.Add(got);
                }
            }
        }

        board.GatePostsFree = gate is { } open ? open.Posts.Count - taken!.Count : 0;
    }

    /// <summary>
    /// The gate building a member can guard on 38 / 268 / 157 now: null when the gate is missing, destroyed or unreachable, the member is down,
    /// carried, imprisoned or running a non-guard goal (or holds a town post on 157, or claimed a turret / has an open <see cref="TaskType.ManTheGate"/>
    /// goal while idle or before its first goal), or its role list has no open, eligible gate-guard goal at <paramref name="hour"/>.
    /// </summary>
    static TownBuilding? GateGuardOpen(World world, Blackboard board, Squad squad, int slot, CharacterId id, CharacterCold cold, AiMind mind,
        int hour)
    {
        if (board.Gate is not { Posts.Count: > 0 } gate || !AiSystem.GuardsGatePost(board, TaskType.StandAtGuardNodeHomebuilding)) return null;
        if (world.Fixtures.IsDestroyed(gate.Building) || mind.HomeUnreachable) return null;
        if (!world.Characters.Next[slot].Alive || cold.IsImprisoned || !cold.CarriedBy.IsNone || cold.Medical is { Incapacitated: true })
            return null;

        if (mind.Goal is { } goal)
        {
            var type = goal.Task.Type;
            if (type is not (TaskType.StandAtGuardNodeHomebuilding or TaskType.StandAtGuardNodeHomebuildingIndoorsOnly
                or TaskType.StandAtGuardNodeHometownOutside or TaskType.Idle))
            {
                return null;
            }

            if (type == TaskType.StandAtGuardNodeHometownOutside && mind.TownPost is not null) return null;
        }
        else if (board.TurretClaims.ContainsKey(slot))
        {
            return null;
        }

        bool idleOrNew = mind.Goal is null or { Task.Type: TaskType.Idle };
        bool hasGuard = false;
        var roles = RolesOf(world, board, squad, id, cold);
        for (int g = 0; g < roles.Count; g++)
        {
            if (!roles[g].InWindow(hour)) continue;
            var type = roles[g].Task.Type;
            if (idleOrNew && type == TaskType.ManTheGate && TaskStart.Eligible(world, cold, type)) return null;
            if (AiSystem.GuardsGatePost(board, type) && TaskStart.Eligible(world, cold, type)) hasGuard = true;
        }

        return hasGuard ? gate.Building : null;
    }

    /// <summary>
    /// Index of the nearest unheld post of <paramref name="posts"/> within <see cref="StandingPostRadiusSq"/> flat and
    /// <see cref="AiSystem.FloorSlack"/> vertically of <paramref name="at"/>; null when none is that close.
    /// </summary>
    static int? StandingGatePost(Vector3 at, IReadOnlyList<HomeSpot> posts, HashSet<int> taken)
    {
        int best = -1;
        float bestD = StandingPostRadiusSq;
        for (int i = 0; i < posts.Count; i++)
        {
            if (taken.Contains(i) || MathF.Abs(posts[i].Position.Y - at.Y) > AiSystem.FloorSlack) continue;
            float d = Vector2.DistanceSquared(Flat(posts[i].Position), Flat(at));
            if (d <= bestD) (best, bestD) = (i, d);
        }

        return best >= 0 ? best : null;
    }

    /// <summary>
    /// One of <paramref name="count"/> posts not in <paramref name="taken"/>, drawn uniformly by the character's roll of this tick; null when all
    /// are held.
    /// </summary>
    static int? DrawGatePost(World world, CharacterId self, int count, HashSet<int> taken)
    {
        int free = count - taken.Count;
        if (free <= 0) return null;

        ulong salt = SeedSalts.AiTarget ^ (ulong)world.Tick << 8 ^ (ulong)TaskType.StandAtGuardNodeHomebuilding;
        int pick = Rng.Int(Rng.Hash(world.Seed, Rng.Key(self), RngPurpose.Think, salt), free);
        for (int i = 0; i < count; i++)
            if (!taken.Contains(i) && pick-- == 0) return i;
        return null;
    }

    /// <summary>
    /// The gate posts the members hold, reserved for every squad before any draws (as <see cref="ReservePosts"/>). Only posts matching an eligible
    /// gate guard are reserved, so a member who stopped guarding frees its post at once.
    /// </summary>
    void ReserveGatePosts(World world)
    {
        int hour = world.Hour;
        foreach (var squad in world.Squads.All)
        {
            if (squad.Ai is not { } board) continue;

            foreach (var id in squad.Members)
            {
                if (!world.Characters.TryResolveNext(id, out int s) || world.Characters.Cold(s) is not { Ai: { } mind } cold) continue;
                if (mind.GatePost is { } post && GateGuardOpen(world, board, squad, s, id, cold, mind, hour) == post.Gate)
                    GatePostsTakenOf(post.Gate).Add(post.Index);
            }
        }
    }

    /// <summary>
    /// The posts of <paramref name="gate"/> held in this cadence pass.
    /// </summary>
    HashSet<int> GatePostsTakenOf(TownBuilding gate) => _gatePostTaken.TryGetValue(gate, out var taken) ? taken : _gatePostTaken[gate] = [];

    #endregion
}
