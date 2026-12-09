using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.World;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Perception;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Ai;

/// <summary>
/// The AI's stranger states: whether someone not of the house is in a home (state 141).
/// </summary>
public sealed partial class AiSystem
{
    /// <summary>
    /// State 141 <c>strangers in house P</c> (evaluator <c>FUN_14060e640</c>, docs/game/ai-tasks.md "Stranger states"): false when the home is public
    /// (the original tests the target's building, which for goal 153 is the home bed's house; the planner gives a finder row's list B no target, so a
    /// spare bed in another building is not tested); else true when <see cref="StrangerInHome"/> finds someone. Goal 153 Going to bed needs it false.
    /// </summary>
    bool StrangersInHouseP(World world, Squad squad, int slot)
    {
        if (Crime.CrimeSystem.HomeOf(squad) is not { } home) return false;   // no home: the finder returns 0 (and with nothing to test the building counts as public)
        if (world.Fixtures.IsPublic(home.Key)) return false;
        return StrangerInHome(world, home, slot);
    }

    /// <summary>
    /// State 108 <c>strangers in house</c> (evaluator <c>FUN_14060e5e0</c>, <b>Verified</b>): true when the stranger finder returns above 0, with no
    /// public test; false with no home. Goals 155, 197, 158, 283 and 239 read it.
    /// </summary>
    bool StrangersInHouse(World world, Squad squad, int slot) =>
        Crime.CrimeSystem.HomeOf(squad) is { } home && StrangerInHome(world, home, slot);

    /// <summary>
    /// The state of one stranger scan of a home: who scans, what it compares against, and whether it found someone.
    /// </summary>
    struct StrangerScan
    {
        /// <summary>
        /// The world scanned.
        /// </summary>
        public World World;
        /// <summary>
        /// The faction relations it judges by.
        /// </summary>
        public FactionRelations Relations;
        /// <summary>
        /// The character table scanned.
        /// </summary>
        public CharacterTable Table;
        /// <summary>
        /// The character whose home is scanned.
        /// </summary>
        public CharacterCold Me;
        /// <summary>
        /// The home's building instance id.
        /// </summary>
        public string Home;
        /// <summary>
        /// The scanning character's slot, its faction, and the faction a human plays that it is of (-1: none).
        /// </summary>
        public int Self, Faction, Side;
        /// <summary>
        /// Whether a game has started, so player characters can be strangers.
        /// </summary>
        public bool Started;
        /// <summary>
        /// The outdoor reach of the scan.
        /// </summary>
        public float Outdoor;
        /// <summary>
        /// Whether a stranger was found.
        /// </summary>
        public bool Found;
    }

    /// <summary>
    /// Whether <paramref name="c"/> is a player character that is a stranger to the resident: any to a resident no human plays, only another human
    /// faction's to one that is (<see cref="StrangerScan.Side"/>), none before a game starts.
    /// </summary>
    static bool PlayerStranger(ref StrangerScan st, CharacterCold c)
    {
        if (!st.Started || !c.IsPlayer) return false;
        if (st.Side < 0) return true;

        return c.Faction != st.Side && st.World.Players.Of(c.Faction) is not null;
    }

    /// <summary>
    /// The stranger finder (<c>FUN_1408ced70</c>, docs/game/ai-tasks.md "Stranger states"): a character inside the resident's home that is up, not
    /// caged and not a chained slave of the resident's faction, and either tagged neutral to it (neither an ally nor an enemy) or, for a resident
    /// that is not the player's, one of the player's. A sneaker counts only while the resident senses it (<see cref="SightMap.Sees"/>). Last tick's
    /// state, so any worker may ask.
    /// </summary>
    bool StrangerInHome(World world, TownBuilding home, int slot)
    {
        var table = world.Characters;
        if (table.Cold(slot) is not { } me) return false;

        // Prefilter by the grid on the farthest spot of the interior (as LockSystem.Extent); the exact test is the building the sight map puts a
        // character in.
        float reach = 30;
        foreach (var s in home.Spots) reach = MathF.Max(reach, Vector2.Distance(Flat(s.Position), Flat(home.Position)) + 10);
        var scan = new StrangerScan
        {
            World = world,
            Relations = Relations,
            Table = table,
            Me = me,
            Home = home.Key,
            Self = slot,
            Faction = me.Faction,
            Side = world.Players.Of(me.Faction)?.Index ?? -1,
            Started = world.Player.Exists,
            Outdoor = AggroSystem.RangeOf(me, AggroSystem.OutdoorSight),
        };
        world.Grid.Query(home.Position.X, home.Position.Z, reach * 1.5f, ref scan, static (int other, ref StrangerScan st) =>
        {
            if (st.Found || other == st.Self) return;
            var prev = st.Table.Previous;
            if ((uint)other >= (uint)prev.Length
                || !prev[other].Alive
                || st.Table.Cold(other) is not { } c
                || st.World.Sight.BuildingOf(other) != st.Home)
                return;

            if (c.Medical is { Incapacitated: true } || !c.CarriedBy.IsNone || c.IsImprisoned
                || FirstAid.FirstAidSystem.OwnedChained(st.Me, c))
                return;

            // The sense tag NEUTRAL; the tag mask also leaves out the law enforcement and military classes (bit 7) and the dead (bit 4).
            bool neutral = c.NpcClass is not (FundamentalType.LawEnforcement or FundamentalType.Military) && st.Relations.Contains(c.Faction)
                && !st.Relations.IsAlly(st.Faction, c.Faction) && !AggroSystem.IsEnemy(st.Relations, st.Faction, c.Faction);
            if (!neutral && !PlayerStranger(ref st, c)) return;

            // A sneaker (not in a fight) counts only when sensed: the resident's sight test stands in for its sense entry.
            if ((c.Orders & CharacterOrders.Sneak) != 0 && !c.InCombat
                && SightRay.Sees(st.World, st.Self, other, prev[st.Self].Position, prev[other].Position, st.Outdoor, Orders.Stealth(c)) <= 0) return;
            st.Found = true;
        });
        return scan.Found;
    }
}