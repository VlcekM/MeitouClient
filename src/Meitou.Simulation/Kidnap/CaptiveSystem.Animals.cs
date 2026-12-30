using System.Numerics;
using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Kidnap;

/// <summary>
/// Fogman worship (237 / 236) and the dogs' limb play (277-279, from the races' AI Goals): docs/game/ai-tasks.md "Prisoner fate and slave rows",
/// docs/simulation.md "Captives".
/// </summary>
public sealed partial class CaptiveSystem
{
    /// <summary>
    /// How near a worshipper bows (<c>Task_WorshipTarget</c>, <b>Verified</b>), the range of its bark timer in game seconds, and event 53 (worship).
    /// </summary>
    public const float WorshipReach = 60, WorshipMin = 3, WorshipMax = 14;
    /// <summary>
    /// Event 53, the worshipper's bark (see <see cref="WorshipReach"/>).
    /// </summary>
    const int WorshipEvent = 53;
    /// <summary>
    /// The clip a worshipper bows with.
    /// </summary>
    public const string BowClip = "bowing";
    /// <summary>
    /// The limb fetch's reach (<c>AI::findLimbOnGround</c>, squared 40000), and the play run's legs (<c>Task_DogLimbRunningPlay</c>): 1000 + 400 x
    /// rand, a new one under 200 left.
    /// </summary>
    public const float FetchRange = 200, PlayLeg = 1000, PlayLegRandom = 400, PlayTurn = 200;
    /// <summary>
    /// The leashed play run's legs from the squad mate (<see cref="World.DogPlayLeashFix"/>, engine choice): 80 + 100 x rand, a new one under 20 left
    /// (<see cref="PlayTurn"/> is longer than the whole leg and turned the dog every tick).
    /// </summary>
    const float LeashLeg = 80, LeashLegRandom = 100, LeashTurn = 20;
    /// <summary>
    /// The salt of the animals' play rolls.
    /// </summary>
    const ulong AnimalSalt = 0x416E_696D_616C_506C;

    /// <summary>
    /// <c>AI::findFogmanWorshipTarget</c> (<c>FUN_1408ce880</c>): in the town nearest the worshipper, the first cage (list order) whose occupant is
    /// being eaten. Null: none. A standing nest counts as a town (the original's town list holds the nests), its cages those of its buildings
    /// (<see cref="NestBuildings"/>); the nest markers do not.
    /// </summary>
    internal Fixture? WorshipTarget(World world, int slot)
    {
        var at = world.Characters.Next[slot].Position;
        var here = new Vector2(at.X, at.Z);
        int site = -1, nest = -1;
        float best = float.MaxValue;
        for (int s = 0; s < data.Sites.Count; s++)
        {
            if (data.Sites[s].Town is { Type: Data.Gameplay.TownType.NestMarker } or { Removed: true }) continue;   // a nest stands on a marker
            float d = Vector2.DistanceSquared(here, new Vector2(data.Sites[s].Position.X, data.Sites[s].Position.Z));
            if (d < best) (best, site) = (d, s);
        }

        foreach (var (n, centre) in world.NestBuildings.Standing)
        {
            float d = Vector2.DistanceSquared(here, centre);
            if (d < best) (best, nest) = (d, n);
        }

        var cages = nest >= 0 ? NestCages(world, nest) : site >= 0 ? CagesOf(world, site) : [];
        foreach (var cage in cages)
        {
            if (OccupantSlot(world, cage) >= 0
                    && _jobs.Any(j => j.Kind == CaptiveJobKind.Eat && j.Captive == cage.Occupant && j.Phase == CaptivePhase.Work))
                return cage;
        }

        return null;
    }

    /// <summary>
    /// The cages of the buildings a nest stood up.
    /// </summary>
    static IEnumerable<Fixture> NestCages(World world, int nest) =>
        world.NestBuildings.Of(nest).SelectMany(p => world.Fixtures.OfBuilding(p.Id)).Where(f => f.Kind == FixtureKind.Cage);

    /// <summary>
    /// <c>Task_WorshipTarget</c> (236 on 237's target): farther than <see cref="WorshipReach"/> from the cage it walks there; within, it stops, faces
    /// it, bows, and every 3-14 game seconds barks event 53 (with no target: the cage resolves to no character). The original never ends it while the
    /// cage stands; Meitou ends it once nobody is held there. A walk there the movement gave up is a lost walk on the cage (<see cref="OwnWalkLost"/>).
    /// </summary>
    bool StepWorship(World world, CaptiveJob j, int w, CharacterCold wc)
    {
        var table = world.Characters;
        if (world.Fixtures.Find(j.Cage) is not { } cage || OccupantSlot(world, cage) < 0) return End(world, j, null);
        ref var n = ref table.Next[w];
        var to = new Vector2(cage.Position.X, cage.Position.Z);
        if (Vector2.Distance(new Vector2(n.Position.X, n.Position.Z), to) > WorshipReach)
        {
            wc.ActionClip = null;
            if (OwnWalkLost(table, w, j, new IgnoreKey(cage.Id, default))) return End(world, j, CaptiveEventKind.GaveUp);
            if (n.Task != (byte)CharacterTask.GoTo || Vector2.Distance(n.Goal, to) > WorshipReach) WalkFor(world, j, w, to, SpeedMode.Walk);

            return true;
        }

        if (n.Task == (byte)CharacterTask.GoTo) TaskStart.Stand(table, w);
        var face = cage.Position - n.Position;
        if (face.X * face.X + face.Z * face.Z > 1e-4f) n.Yaw = StrictMathF.Atan2(face.X, face.Z);
        wc.ActionClip = BowClip;
        if (j.Time >= j.NextBark)
        {
            j.NextBark = j.Time + WorshipMin
                    + (WorshipMax
                            - WorshipMin) * Rng.Float(Rng.Hash(world.Seed, (ulong)Rng.Key(j.Worker), RngPurpose.Slow, AnimalSalt + (ulong)j.Blows++));
            if (j.Blows > 1) world.Defer(new Dialogue.DialogueEvent(j.Worker, CharacterId.None, WorshipEvent) { Tick = world.Tick + 1 });
        }

        return true;
    }

    /// <summary>
    /// 277's finder (<c>AI::findLimbOnGround</c> <c>FUN_1409993a0</c>): for an animal with nothing in its mouth (an adult only while its
    /// stomach is empty and its hunger at most 2.75), the nearest severed limb on the ground within <see cref="FetchRange"/>; null when none or the
    /// animal does not want one. A read of the world. <paramref name="limbs"/>: a kept view of the loose limbs
    /// (<see cref="Items.FeedSystem.FreeLimb"/>; the serial look's, which this call may fill), asked only once the animal wants one; null: every
    /// ground item is tested. None for a player's animal on Hold while <see cref="World.DogPlayLeashFix"/> is on (<see cref="HeldFromPlay"/>).
    /// </summary>
    internal static Items.GroundItem? LimbFor(World world, int slot, CharacterCold cold, Items.GroundItemView? limbs = null)
    {
        if (cold.Mouth is not null || cold.PickingUpItem is not null || cold.Medical is not { } med) return null;
        if (HeldFromPlay(world, cold)) return null;
        if (cold.Age > 0.9f && (med.Fed > 0 || med.Hunger > 2.75f)) return null;

        var at = world.Characters.Next[slot].Position;
        var items = limbs?.Of(world) ?? world.GroundItems.All;
        Items.GroundItem? best = null;
        float d2Best = FetchRange * FetchRange;
        for (int k = 0; k < items.Count; k++)
        {
            var g = items[k];
            if (!Items.FeedSystem.FreeLimb(g)) continue;

            float d2 = Vector3.DistanceSquared(at, g.Position);
            if (d2 < d2Best) (best, d2Best) = (g, d2);
        }

        return best;
    }

    /// <summary>
    /// 278's desire (<c>AI::scoreDogPlaying</c> <c>FUN_140599720</c>, <b>Verified</b> by decompile): an animal with something in its mouth, 1.1, or
    /// 0.3 for one of the player's squads over age 0.4; 0 for the player's adults (over 0.95). Any desire above 0 plays (it beats IDLE's 0.1).
    /// Meitou: 0 for one kept from it by Hold (<see cref="HeldFromPlay"/>).
    /// </summary>
    internal static float PlayDesire(World world, CharacterCold c) =>
        c.Mouth is null || HeldFromPlay(world, c) || world.Players.Includes(c) && c.Age > 0.95f ? 0
        : world.Players.Includes(c) && c.Age > 0.4f ? 0.3f : 1.1f;

    /// <summary>
    /// Whether a player's animal leaves limbs alone because it is on Hold: only while <see cref="World.DogPlayLeashFix"/> is on (Meitou). The
    /// original's three desires read no Hold (<b>Verified</b>, <c>FUN_1409993a0</c>, <c>FUN_140599720</c>, <c>FUN_140599800</c>).
    /// </summary>
    static bool HeldFromPlay(World world, CharacterCold c) =>
        world.DogPlayLeashFix && (c.Orders & CharacterOrders.Hold) != 0 && world.Players.Includes(c);

    /// <summary>
    /// 279's desire (<c>AI::scoreDogPlayingChase</c>): 1.2 for an NPC animal; of the player's squads 0 for an adult (over 0.95), 0.3 over 0.2, 0.6
    /// younger. Meitou: 0 for one kept from it by Hold (<see cref="HeldFromPlay"/>).
    /// </summary>
    internal static float ChaseDesire(World world, CharacterCold c) =>
        !world.Players.Includes(c) ? 1.2f
        : c.Age > 0.95f || HeldFromPlay(world, c) ? 0
        : c.Age > 0.2f ? 0.3f
        : 0.6f;

    /// <summary>
    /// Whether the animal in this slot may be chased for what it carries in its mouth.
    /// </summary>
    internal static bool HasMouthful(CharacterTable table, int s) =>
        table.Next[s].Alive && table.Cold(s) is { Mouth: not null, Medical.Incapacitated: false, Fighter.IsAnimal: true };

    /// <summary>
    /// <c>AI::findAllyAnimalWithFoodInMouth</c> (<c>FUN_14099ad40</c>): the first allied animal within sight, awake, with something in its mouth
    /// (slot order). -1: none. <paramref name="mouthfuls"/> holds the slots passing <see cref="HasMouthful"/> during a sweep.
    /// </summary>
    internal int MouthfulAlly(World world, int slot, CharacterCold cold, IReadOnlyList<int>? mouthfuls)
    {
        var table = world.Characters;
        var at = table.Next[slot].Position;
        float range = AggroSystem.RangeOf(cold, AggroSystem.OutdoorSight);
        int count = mouthfuls?.Count ?? table.HighWater;
        for (int k = 0; k < count; k++)
        {
            int s = mouthfuls?[k] ?? k;
            if (s == slot || mouthfuls is null && !HasMouthful(table, s)) continue;
            if (!Allied(cold.Faction, table.Cold(s)!.Faction)) continue;

            if (Vector3.DistanceSquared(at, table.Next[s].Position) <= range * range) return s;
        }

        return -1;
    }

    /// <summary>
    /// <c>Task_DogLimbRunningPlay</c> (278): while it holds the limb the dog sprints in random legs of 1000-1400, a new one when under 200 is left or
    /// it stopped. Over when its mouth is empty (A !149). Engine choice: the first leg too is random (the original runs it 80-180 past the centroid
    /// of who it senses, away from them). While <see cref="World.DogPlayLeashFix"/> is on a player's dog runs its legs round its squad instead
    /// (<see cref="PlayAnchor"/>).
    /// </summary>
    bool StepPlay(World world, CaptiveJob j, int w, CharacterCold wc)
    {
        if (wc.Mouth is null) return End(world, j, null);
        var table = world.Characters;
        ref var n = ref table.Next[w];
        bool leashed = world.DogPlayLeashFix && world.Players.Includes(wc);
        float turn = leashed ? LeashTurn : PlayTurn;
        if (n.Task == (byte)CharacterTask.GoTo && Vector2.Distance(new Vector2(n.Position.X, n.Position.Z), n.Goal) >= turn) return true;

        ulong h = Rng.Hash(world.Seed, (ulong)Rng.Key(j.Worker), RngPurpose.Slow, AnimalSalt ^ (ulong)j.Walks++ << 8);
        var dir = new Vector2(Rng.Float(h) * 2 - 1, Rng.Float(h ^ 0x9E3779B97F4A7C15) * 2 - 1);
        dir = dir.LengthSquared() > 1e-6f ? Vector2.Normalize(dir) : Vector2.UnitX;
        float along = Rng.Float(h ^ 0x5851F42D4C957F2D);
        var goal = leashed
            ? PlayAnchor(world, w, wc) + dir * (LeashLeg + LeashLegRandom * along)
            : new Vector2(n.Position.X, n.Position.Z) + dir * (PlayLeg + PlayLegRandom * along);
        TaskStart.Walk(world, w, goal, SpeedMode.Run, RowOf(j.Kind), TaskSource.Goal);
        return true;
    }

    /// <summary>
    /// The middle of a leashed dog's play (<see cref="World.DogPlayLeashFix"/>, Meitou): the nearest awake squad mate that is no animal, else the
    /// dog's own place.
    /// </summary>
    static Vector2 PlayAnchor(World world, int slot, CharacterCold cold)
    {
        var table = world.Characters;
        var self = table.Next[slot].Position;
        if (cold.SquadId < 0 || world.Squads.Find(cold.SquadId) is not { } squad) return new Vector2(self.X, self.Z);

        Vector2? best = null;
        float bestD2 = float.MaxValue;
        foreach (var member in squad.Members)
        {
            if (!table.TryResolveNext(member, out int s) || s == slot || !table.Next[s].Alive) continue;
            if (table.Cold(s) is not { Fighter.IsAnimal: false, Medical.Incapacitated: false }) continue;

            var p = table.Next[s].Position;
            float d2 = Vector3.DistanceSquared(self, p);
            if (d2 < bestD2) (best, bestD2) = (new Vector2(p.X, p.Z), d2);
        }

        return best ?? new Vector2(self.X, self.Z);
    }

    /// <summary>
    /// 279 Limb Jealousy (44 / 253 / 40 Following to its target): the dog runs after the mouthful ally until near it (10); over when the ally's mouth
    /// is empty; a walk after it the movement gave up is a lost walk on the ally (<see cref="OwnWalkLost"/>).
    /// </summary>
    bool StepChase(World world, CaptiveJob j, int w)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(j.Captive, out int t) || table.Cold(t) is not { Mouth: not null })
            return End(world, j, null);

        ref var n = ref table.Next[w];
        var to = new Vector2(table.Next[t].Position.X, table.Next[t].Position.Z);
        if (Vector2.Distance(new Vector2(n.Position.X, n.Position.Z), to) <= 10) return true;
        if (OwnWalkLost(table, w, j, IgnoreKey.Of(j.Captive))) return End(world, j, CaptiveEventKind.GaveUp);

        if (n.Task != (byte)CharacterTask.GoTo || Vector2.Distance(n.Goal, to) > 20) WalkFor(world, j, w, to, SpeedMode.Run);
        return true;
    }
}