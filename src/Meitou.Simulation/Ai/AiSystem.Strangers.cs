using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.World;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Kidnap;
using Meitou.Simulation.Perception;

namespace Meitou.Simulation.Ai;

/// <summary>
/// The AI's stranger states and finder: whether someone not of the house is in a home (states 108 and 141), and who (goals 158 and 283).
/// </summary>
public sealed partial class AiSystem
{
    /// <summary>
    /// State 141 <c>strangers in house P</c> (evaluator <c>FUN_14060e640</c>, docs/game/ai-tasks.md "Stranger states"): false when the home is public
    /// (the original tests the target's building, which for goal 153 is the home bed's house; the planner gives a finder row's list B no target, so a
    /// spare bed in another building is not tested); else true when <see cref="Stranger"/> finds someone. Goal 153 Going to bed needs it false.
    /// </summary>
    bool StrangersInHouseP(World world, Squad squad, int slot)
    {
        if (Crime.CrimeSystem.HomeOf(squad) is not { } home) return false;   // no home: the finder returns 0 (and with nothing to test the building counts as public)
        if (world.Fixtures.IsPublic(home.Key)) return false;
        return !Stranger(world, _aggro, home, slot).IsNone;
    }

    /// <summary>
    /// State 108 <c>strangers in house</c> (evaluator <c>FUN_14060e5e0</c>, <b>Verified</b>): true when the stranger finder returns above 0, with no
    /// public test; false with no home. Goals 155, 197, 158, 283 and 239 read it.
    /// </summary>
    bool StrangersInHouse(World world, Squad squad, int slot) =>
        Crime.CrimeSystem.HomeOf(squad) is { } home && !Stranger(world, _aggro, home, slot).IsNone;

    /// <summary>
    /// The one stranger finder (<c>AI::findStrangersInMyBuilding</c>, <c>FUN_1408ced70</c>, docs/game/ai-tasks.md "Stranger states"): states 108 and
    /// 141 ask whether it finds anyone and goals 158 / 283 shoo whom it finds (<see cref="TownWatchFinders.Stranger"/>), so both ask one question.
    /// First the resident's sense entries in their order, tagged neutral and not KO or imprisoned, not law enforcement or military and alive, standing
    /// in <paramref name="home"/>, up (<see cref="CharacterFacts.Down"/>) and not a chained slave of the resident's faction; then, for a resident not of
    /// the player's faction, the player's characters in the home (the lowest slot first) that are up, not such a slave, not imprisoned, and either not
    /// sneaking (<see cref="CharacterFacts.StealthMode"/>) or known to the resident (any sense entry, <see cref="SenseBlock.Knows"/>), whatever their
    /// faction. With several human factions, a resident of one finds only another one's characters (<see cref="PlayerStranger"/>); before a game
    /// starts, no player character is a stranger. Characters a shoo errand already holds (<paramref name="shooed"/>) are passed over (engine: each
    /// shooer takes its own stranger). None: none.
    /// </summary>
    internal static CharacterId Stranger(World world, AggroSystem? aggro, TownBuilding home, int slot, IReadOnlyList<TownDuty>? shooed = null)
    {
        var table = world.Characters;
        if (table.Cold(slot) is not { } me) return CharacterId.None;

        var prev = table.Previous;
        var senses = aggro?.SensesOf(slot);
        if (senses is not null)
        {
            foreach (var e in senses.EntryList)
            {
                // The sense iterator's NEUTRAL and none of 0x298: KO, dead, the law enforcement and military classes, imprisoned.
                if ((e.Tags & SenseTag.Neutral) == 0 || (e.Tags & (SenseTag.Ko | SenseTag.Imprisoned)) != 0
                    || (uint)e.Target >= (uint)prev.Length || !prev[e.Target].Alive || prev[e.Target].Generation != e.Generation
                    || table.Cold(e.Target) is not { } c || c.NpcClass is FundamentalType.LawEnforcement or FundamentalType.Military)
                    continue;

                var id = new CharacterId(e.Target, e.Generation);
                if (world.Sight.BuildingOf(e.Target) == home.Key && !CharacterFacts.Down(c) && !FirstAid.FirstAidSystem.OwnedChained(me, c)
                    && !Shooed(shooed, id))
                    return id;
            }
        }

        if (!world.Player.Exists) return CharacterId.None;

        int side = world.Players.Of(me.Faction)?.Index ?? -1;

        // The player's characters in the home: the grid out to the interior's farthest spot (plus 10, at least 30) prefilters, the building the
        // sight map puts a character in decides.
        // By index: every resident's look asks, and enumerating the spot list through its interface makes an enumerator object a call.
        float reach = 30;
        var spots = home.Spots;
        for (int k = 0; k < spots.Count; k++) reach = MathF.Max(reach, Vector2.Distance(Flat(spots[k].Position), Flat(home.Position)) + 10);
        var scan = new PlayerScan { World = world, Senses = senses, Me = me, Home = home.Key, Side = side, Shooed = shooed, Found = -1 };
        world.Grid.Query(home.Position.X, home.Position.Z, reach * 1.5f, ref scan, static (int other, ref PlayerScan st) =>
        {
            var table = st.World.Characters;
            var prev = table.Previous;
            if (st.Found >= 0 && other >= st.Found || (uint)other >= (uint)prev.Length || !prev[other].Alive
                || table.Cold(other) is not { IsPlayer: true } c || !PlayerStranger(st.World, st.Side, c)
                || st.World.Sight.BuildingOf(other) != st.Home
                || CharacterFacts.Down(c) || FirstAid.FirstAidSystem.OwnedChained(st.Me, c) || c.IsImprisoned)
                return;

            var id = table.IdOf(other);
            if ((!CharacterFacts.StealthMode(st.World, other, c) || st.Senses?.Knows(id) == true) && !Shooed(st.Shooed, id)) st.Found = other;
        });
        return scan.Found >= 0 ? table.IdOf(scan.Found) : CharacterId.None;
    }

    /// <summary>
    /// The state of the stranger finder's scan of the player's characters: what it compares against and the lowest slot found (-1: none).
    /// </summary>
    struct PlayerScan
    {
        /// <summary>
        /// The world scanned.
        /// </summary>
        public World World;
        /// <summary>
        /// The resident's senses (null: none yet).
        /// </summary>
        public SenseBlock? Senses;
        /// <summary>
        /// The resident.
        /// </summary>
        public CharacterCold Me;
        /// <summary>
        /// The home's building instance id.
        /// </summary>
        public string Home;
        /// <summary>
        /// The faction a human plays that the resident is of (-1: none).
        /// </summary>
        public int Side;
        /// <summary>
        /// The characters another shoo holds (null: none).
        /// </summary>
        public IReadOnlyList<TownDuty>? Shooed;
        /// <summary>
        /// The lowest slot found so far (-1: none).
        /// </summary>
        public int Found;
    }

    /// <summary>
    /// Whether the player character <paramref name="c"/> is a stranger to a resident of the human faction <paramref name="side"/> (-1: none plays
    /// it): any to a resident no human plays, only another human faction's to one that is.
    /// </summary>
    static bool PlayerStranger(World world, int side, CharacterCold c) => side < 0 || c.Faction != side && world.Players.Of(c.Faction) is not null;

    /// <summary>
    /// Whether a shoo errand already holds <paramref name="id"/>.
    /// </summary>
    static bool Shooed(IReadOnlyList<TownDuty>? duties, CharacterId id)
    {
        if (duties is null) return false;
        foreach (var o in duties)
        {
            if (o.Kind == TownDutyKind.Shoo && o.Body == id) return true;
        }

        return false;
    }
}
