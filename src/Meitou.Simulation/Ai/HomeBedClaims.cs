using Meitou.Data.Gameplay.Ai;
using Meitou.Data.World;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Locks;

namespace Meitou.Simulation.Ai;

/// <summary>
/// The beds a squad's sleepers take in the NPC bed search (<c>FUN_1408cfe00</c>, docs/game/locks.md "Bed search, other
/// characters", <b>Verified</b>). Its candidates are the home building's BF_BED furniture (function 6, not skeleton beds) in the building's order, and
/// a sleeper takes the first that is free and that no squad mate has as its target. A home with such beds gives no other candidates, so with all of
/// them taken the search finds no bed and going to bed is not wanted. A bed a bed filter refuses a sleeper (<see cref="IBedFilter"/>, engine API) is
/// not its candidate: with all of them refused it searches as a sleeper whose home has none. The same squad exclusion applies to the fallback
/// search outside the home (<see cref="AiSystem.SpareBed"/>). The thinks run in parallel, so the targets are
/// claimed on the package cadence (serial, member order, <see cref="Claim"/>) for every member that may go to bed at this hour, and the thinks only
/// read them (engine choice for which members get the beds). An NPC member whose sleeping desire is 0 (row 98, <see cref="AiSystem.SleepingDesire"/>:
/// danger near it, or carrying someone) runs no bed search in the original, so it holds no bed unless it lies in one: a mate away from home
/// then gets the bed of one kept awake by an alarm there. Derived, not hashed.
/// </summary>
sealed class HomeBedClaims
{
    /// <summary>
    /// The beds the members claimed before this pass, by slot; scratch.
    /// </summary>
    readonly Dictionary<int, string> _kept = [];

    /// <summary>
    /// The beds claimed in this pass; scratch.
    /// </summary>
    readonly HashSet<string> _taken = [];

    /// <summary>
    /// The AI whose sleeping desire the pass reads; set by <see cref="Claim"/>.
    /// </summary>
    AiSystem? _ai;

    /// <summary>
    /// Claims the squad's home beds in member order: the bed a member lies in, then the bed a member that may sleep keeps (the search keeps a target
    /// already set, while the bed is still free), then for each other member that may sleep the first free bed no one claimed. A member that may
    /// sleep is going to bed, or its role list has going to bed open at this hour, and wants to sleep now (<see cref="MaySleep"/>); any other holds
    /// none.
    /// </summary>
    public void Claim(World world, Blackboard board, Squad squad, AiSystem ai)
    {
        _ai = ai;
        _kept.Clear();
        foreach (var (slot, bed) in board.BedClaims) _kept[slot] = bed;
        board.BedClaims.Clear();
        board.BedAwake.Clear();
        _taken.Clear();
        if (board.Home is null && squad.Members.Count < 2) return;

        ClaimLying(world, board, squad);
        if (board.Home is not null) ClaimKept(world, board, squad);
        ClaimNew(world, board, squad);
    }

    /// <summary>
    /// The home building <paramref name="slot"/> may take beds from: <see cref="Blackboard.Home"/> when it is within the 3x3 zones around the
    /// character (matching the original's loaded-zone <c>getBuilding(homebuilding)</c>, <c>FUN_14003d654</c>, since Meitou keeps visited towns
    /// registered in <see cref="FixtureRegistry"/>) and not an engine-choice <c>AssignHome</c> fallback while the squad runs a contract with no real
    /// <see cref="Squad.HomeBuilding"/> (#3251).
    /// </summary>
    static TownBuilding? HomeFor(World world, Blackboard board, Squad squad, int slot)
    {
        if (board.Home is not { } home) return null;
        if (board.Contract is not null && squad.HomeBuilding is null) return null;

        var at = world.Characters.Next[slot].Position;
        return WorldLayout.WithinOneZone(at.X, at.Z, home.Position.X, home.Position.Z) ? home : null;
    }

    /// <summary>
    /// Whether the home's beds are the candidates of the sleeper in <paramref name="slot"/>: it has a home within reach with at least one BF_BED bed
    /// the bed filters let it take.
    /// </summary>
    internal static bool HasBeds(World world, Blackboard board, AiMind mind, int slot)
    {
        if (HomeFor(world, board, mind.Squad, slot) is not { } home || mind.HomeUnreachable) return false;

        foreach (var f in world.Fixtures.OfBuilding(home.Key))
            if (IsHomeBed(f) && Allows(world, slot, f)) return true;

        return false;
    }

    /// <summary>
    /// The home bed the sleeper in <paramref name="slot"/> goes to: the one it claimed while that is still free (or its own), else the free bed of the
    /// home no squad mate claimed that the next pass would give it (the members before it that may sleep at this hour and hold none take the ones
    /// before); null when it has none (no home within reach, no beds, or all taken). Only beds the bed filters let it take count; with a filter
    /// that refuses some members some beds, the guess for one that claimed none can differ from what the next pass gives it, which then settles it.
    /// </summary>
    internal static Fixture? Of(World world, Blackboard board, AiMind mind, int slot)
    {
        if (HomeFor(world, board, mind.Squad, slot) is not { } home || mind.HomeUnreachable) return null;

        var table = world.Characters;
        if (board.BedClaims.TryGetValue(slot, out var id) && world.Fixtures.Find(id) is { } claimed
            && claimed.Building == home.Key && FreeFor(table, claimed, slot) && Allows(world, slot, claimed))
            return claimed;

        int before = UnclaimedBefore(world, board, mind.Squad, slot);
        foreach (var f in world.Fixtures.OfBuilding(home.Key))
        {
            if (!IsHomeBed(f) || !FixtureRegistry.IsFree(table, f) || ClaimedByMate(board, slot, f.Id) || !Allows(world, slot, f)) continue;
            if (before-- == 0) return f;
        }

        return null;
    }

    /// <summary>
    /// How many members before the one in <paramref name="slot"/> (member order) hold no bed, lie in none, were not left out awake by the last pass
    /// (<see cref="Blackboard.BedAwake"/>) and have going to bed open at this hour in their list. Only what no parallel think writes is read: the
    /// claims, the beds lain in and the role lists.
    /// </summary>
    static int UnclaimedBefore(World world, Blackboard board, Squad squad, int slot)
    {
        var table = world.Characters;
        int count = 0;
        foreach (var id in squad.Members)
        {
            if (!table.TryResolveNext(id, out int s)) continue;
            if (s == slot) return count;
            if (board.BedClaims.ContainsKey(s) || board.BedAwake.Contains(s)) continue;
            if (HomeFor(world, board, squad, s) is null) continue;
            if (table.Cold(s) is not { Ai: not null, InSomething: not HeldState.Bed } cold) continue;
            if (BedOpen(world, board, squad, id, cold)) count++;
        }

        return count;
    }

    /// <summary>
    /// The members lying in a bed hold it.
    /// </summary>
    void ClaimLying(World world, Blackboard board, Squad squad)
    {
        var table = world.Characters;
        foreach (var id in squad.Members)
        {
            if (!table.TryResolveNext(id, out int s) || table.Cold(s) is not { InSomething: HeldState.Bed, InWhat: { } bed }) continue;

            board.BedClaims[s] = bed;
            _taken.Add(bed);
        }
    }

    /// <summary>
    /// A member going to bed keeps the bed it claimed while that is free, no one before it took it and the bed filters still let it take it.
    /// </summary>
    void ClaimKept(World world, Blackboard board, Squad squad)
    {
        var table = world.Characters;
        foreach (var id in squad.Members)
        {
            if (!table.TryResolveNext(id, out int s) || board.BedClaims.ContainsKey(s)) continue;
            if (!_kept.TryGetValue(s, out var bed) || _taken.Contains(bed)) continue;

            // Recheck a spare bed through the finder. Its town and reach depend on where the member stands now.
            if (HomeFor(world, board, squad, s) is not { } home) continue;
            if (world.Fixtures.Find(bed) is not { } kept || kept.Building != home.Key) continue;
            if (!MaySleep(world, board, squad, id, s)) continue;
            if (!FixtureRegistry.IsFree(table, kept) || !Allows(world, s, kept)) continue;

            board.BedClaims[s] = bed;
            _taken.Add(bed);
        }
    }

    /// <summary>
    /// Each remaining sleeper claims a free home bed. NPCs without home beds also claim the result of the fallback search so the next
    /// squad member skips it even while the first is still walking there.
    /// </summary>
    void ClaimNew(World world, Blackboard board, Squad squad)
    {
        var table = world.Characters;
        foreach (var id in squad.Members)
        {
            if (!table.TryResolveNext(id, out int s) || board.BedClaims.ContainsKey(s)) continue;
            if (!MaySleep(world, board, squad, id, s)) continue;

            var bed = HomeFor(world, board, squad, s) is { } home ? FirstFree(world, home, s) : null;
            if (bed is null && squad.Members.Count > 1 && table.Cold(s)?.Ai is { Player: false } mind)
                bed = _ai!.SpareBed(world, board, mind, s, _taken);
            if (bed is null) continue;

            board.BedClaims[s] = bed.Id;
            _taken.Add(bed.Id);
        }
    }

    /// <summary>
    /// The first bed of the home that is free, not claimed in this pass and that the bed filters let the member in <paramref name="slot"/> take.
    /// </summary>
    Fixture? FirstFree(World world, TownBuilding home, int slot)
    {
        foreach (var f in world.Fixtures.OfBuilding(home.Key))
            if (IsHomeBed(f) && !_taken.Contains(f.Id) && FixtureRegistry.IsFree(world.Characters, f) && Allows(world, slot, f)) return f;

        return null;
    }

    /// <summary>
    /// A member going to bed (153, 239) or with that goal open in its role or master's Slave AI Goals may claim a bed until it gives up the walk.
    /// An NPC also needs a positive sleeping desire, without which the original's plan ends before its bed search (<c>FUN_1405a0880</c>,
    /// docs/game/ai-tasks.md "Row 98 Sleeping's desire"). A player-faction member (<see cref="DecisionSystem.Decides"/>, Meitou's own squads that
    /// run themselves) skips that test. Its row 98 is the player branch, which no bed search of the original's NPC path reads.
    /// </summary>
    bool MaySleep(World world, Blackboard board, Squad squad, CharacterId id, int slot)
    {
        if (world.Characters.Cold(slot) is not { Ai: not null } cold) return false;
        if (!IsBedGoal(cold.Ai.Goal?.Task.Type) && !BedOpen(world, board, squad, id, cold)) return false;
        if (!cold.Ai.HomeUnreachable && (DecisionSystem.Decides(cold) || _ai!.SleepingDesire(world, board, slot) > 0))
            return true;

        board.BedAwake.Add(slot);
        return false;
    }

    /// <summary>
    /// Whether the list the member plans with has going to bed open at this hour.
    /// </summary>
    static bool BedOpen(World world, Blackboard board, Squad squad, CharacterId id, CharacterCold cold)
    {
        var roles = AiSystem.ObeyedRoles(world, squad, cold) ?? AiSystem.PackageRoles(world, squad, board, id, cold);
        int hour = world.Hour;
        foreach (var goal in roles)
            if (IsBedGoal(goal.Task.Type) && goal.InWindow(hour)) return true;

        return false;
    }

    /// <summary>
    /// Whether a goal row is going to bed (153, 239).
    /// </summary>
    static bool IsBedGoal(TaskType? type) => type is TaskType.GoHomeAndGoToBed or TaskType.GoHomeAndGoToBedSecure;

    /// <summary>
    /// Whether a fixture is a bed the home's list takes: function 6 BF_BED (the lister <c>FUN_14054d4f0</c> matches the function exactly). A bed is
    /// of function 6 or 25, so it is any bed but a skeleton bed.
    /// </summary>
    static bool IsHomeBed(Fixture f) => f.Kind == FixtureKind.Bed && f.Bed.Function != TownBuildings.SkeletonBedFunction;

    /// <summary>
    /// Whether the bed filters (<see cref="IBedFilter"/>) and shared furniture rules (<see cref="FixtureRegistry.CanUseBed"/>) let the sleeper in
    /// <paramref name="slot"/> take the home bed <paramref name="bed"/>, which the game takes; true without a filter or furniture rule.
    /// </summary>
    static bool Allows(World world, int slot, Fixture bed) =>
        world.BedFilters.Pass(world, slot, bed, true) && FixtureRegistry.CanUseBed(world, slot, bed);

    /// <summary>
    /// Whether the bed is free, or the character in <paramref name="slot"/> lies in it.
    /// </summary>
    static bool FreeFor(CharacterTable table, Fixture bed, int slot) =>
        FixtureRegistry.IsFree(table, bed) || table.Cold(slot) is { InSomething: HeldState.Bed } c && c.InWhat == bed.Id;

    /// <summary>
    /// Whether a squad mate of the character in <paramref name="slot"/> claimed the bed.
    /// </summary>
    internal static bool ClaimedByMate(Blackboard board, int slot, string bed)
    {
        foreach (var (other, claimed) in board.BedClaims)
            if (other != slot && claimed == bed) return true;

        return false;
    }
}
