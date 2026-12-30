using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Carrying;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Items;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Perception;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Kidnap;

/// <summary>
/// The slavers' dealings with the downed and with their slaves at work (docs/game/ai-tasks.md "Prisoner fate and slave rows" and "Slave work, shout
/// and capture"; docs/simulation.md "Captives"):
/// <list type="bullet">
/// <item><b>Capture</b> (167 "Capturing slave", finder <c>FUN_1408cdd00</c>, <b>Observed</b>): the nearest downed (<see cref="Down"/>: a crawler out
/// of combat mode too), uncarried, uncaged character on its sensed list (seen, so in its building or in the open; <see cref="NearestDown"/>) that is
/// no animal, not of the capturer's faction or an ally (<b>engine reading</b> of the sensed-class masks), no slave already (slave state 1), of NPC
/// class other than law enforcement, trader and diplomat, and not maimed; shackles are not tested, so an escaped slave (state 2) still in them is
/// cuffed again (#3576). The capturer walks to it, strips its weapons (the <c>hip</c> and <c>back</c> sections go to the capturer, after 0.8 s of
/// <c>medic</c>, <c>Task_StripWeapons</c>), cuffs it
/// (<c>Task_CuffTarget</c>: a "Restraining" bar, <c>medic</c>, event 37 to the captive when it is full).
/// <see cref="CharacterAssembly.Chain"/> fits the shackles and the cuff makes it a slave of the capturer's faction (<c>setChainedMode</c>, see <see cref="Hand"/>).</item>
/// <item><b>Carry</b> (168 "Carrying slaves", finder <c>FUN_1408cdf50</c>): a downed slave owned by the carrier's faction is treated when it needs
/// it and lifted (row 170, <see cref="StartLift"/>); the lift ends the goal, and the carrier's own goals take the slave on (112 cages it). A slave up
/// again before the lift is given up (<see cref="GotUp"/>).</item>
/// <item><b>Shout</b> (188 "Working the slaves", finder <c>FUN_1408cd940</c>): the worker says event 38 SHOUT_AT_SLAVE_WORKER to a random slave of
/// its squad that is alive, uncarried and uncaged (the row's TaskData event, <b>Verified</b>: the registration of 188 stores 0x26 at <c>+0x130</c>)
/// and keeps with it, saying the event again at each of its think turns, until it says a line: the row's B list is
/// <c>isDialogDelivered</c>, and the original's worker stays on 188 with one slave as target for long spells (<b>Observed</b>). The chooser then
/// picks a slave again, with no pause between.</item>
/// </list>
/// A job that gives up leaves no wait on its target: the original's give-up list (AI task system <c>+0x218</c>, 20 s) has lost walks as its only
/// writer (<c>FUN_140796ed0</c>), <see cref="Lost"/> here, and the capture, carry, shout and watch finders (<c>FUN_1408cdd00</c>,
/// <c>FUN_1408cdf50</c>, <c>FUN_1408cd940</c>, <c>FUN_1408cd630</c>) read neither it nor its reader <c>FUN_1405b0290</c>, only the squad's claims
/// (<c>FUN_1402690e0</c>, <b>Verified</b>).
/// </summary>
public sealed partial class CaptiveSystem
{
    #region Capture data and tests

    /// <summary>
    /// The world's kidnapping system (null: a world that carries no captives, so 168 finds no slave to lift and captives are cuffed and left).
    /// </summary>
    public KidnapSystem? Kidnap { get; set; }

    /// <summary>
    /// The stock shackles (ARMOUR <c>SHACKLES</c>, "Prisoner Shackles"; docs/game/locks.md "Data") a capturer puts on a captive (engine choice).
    /// </summary>
    public const string ShacklesRecord = "SHACKLES";

    /// <summary>
    /// EventTriggerEnum SHOUT_AT_SLAVE_WORKER.
    /// </summary>
    public const int ShoutAtSlaveWorker = 38;

    /// <summary>
    /// Weapon sections <c>Task_StripWeapons</c> empties (<c>FUN_140747ff0</c> reads the target's <c>hip</c> and <c>back</c> sections,
    /// <b>Observed</b>).
    /// </summary>
    static bool IsWeaponSection(string section) => section is "hip" or "back";

    /// <summary>
    /// Down for the capture and carry finders (<c>FUN_1408cdd00</c> / <c>FUN_1408cdf50</c>, <b>Verified</b>): alive, and unconscious or, out of
    /// combat mode, crawling or staying low (the KO and CRAWLING sense tags); the dead are excluded by the finders' tag mask.
    /// </summary>
    static bool Down(CharacterCold c) => c.Medical is { Dead: false } m && (m.Unconscious || (m.Crawling || m.StayingLow) && !c.InCombat);

    /// <summary>
    /// Maimed (<c>FUN_140644170</c>, <b>Verified</b>): a leg is a stump, or both arms are. The capture finder leaves such a character.
    /// </summary>
    static bool Maimed(MedicalState m)
    {
        int arms = 0;
        foreach (var p in m.Parts)
        {
            if (p.Limb != LimbState.Stump) continue;
            if (p.Template.LimbSlot is 2 or 3) return true;
            if (p.Template.LimbSlot is 0 or 1) arms++;
        }

        return arms >= 2;
    }

    #endregion

    #region Finders

    /// <summary>
    /// The state of one scan for a downed character to capture or carry (<see cref="NearestDown"/>): who looks, its senses, and the nearest eligible
    /// one so far.
    /// </summary>
    struct DownScan
    {
        /// <summary>
        /// The captive system scanning.
        /// </summary>
        public CaptiveSystem System;
        /// <summary>
        /// The world scanned.
        /// </summary>
        public World World;
        /// <summary>
        /// The looker's sense entries (null: none; the grid query covers whoever within its sight they lack).
        /// </summary>
        public SenseBlock? Senses;
        /// <summary>
        /// The looker's slot.
        /// </summary>
        public int Self;
        /// <summary>
        /// The looker.
        /// </summary>
        public CharacterCold Me;
        /// <summary>
        /// Whether the scan is for a capture (else for a carry).
        /// </summary>
        public bool Capture;
        /// <summary>
        /// The nearest eligible character so far (-1: none).
        /// </summary>
        public int Best;
        /// <summary>
        /// The squared distance of <see cref="Best"/>.
        /// </summary>
        public float BestD2;
    }

    /// <summary>
    /// The nearest character the capturer takes (see the class remarks) among those on its sensed list (the finders walk it with no range limit,
    /// <b>Verified</b>; so only one it saw, which needs the same building or the open unless either stands on top, docs/game/perception.md "Sight"):
    /// <see cref="Down"/>, uncarried and uncaged, no animal, not already a job's; for a capture not of its own side, no slave of state 1,
    /// not law enforcement, trader or diplomat, not <see cref="Maimed"/> (an escaped slave still in its shackles is taken, #3576); for a carry a
    /// slave of its faction that is not just staying low (the carry finder refuses posture 1). The entries its mask keeps
    /// (<see cref="ConsiderSensed"/>) come first, then whoever within its sight the capped block lacks (<see cref="CharacterFacts.Perceives"/>);
    /// nearest by 3D distance to where it stands now.
    /// </summary>
    internal int NearestDown(World world, int slot, CharacterCold me, bool capture)
    {
        var scan = new DownScan { System = this, World = world, Senses = CharacterFacts.Senses(world, slot), Self = slot, Me = me, Capture = capture,
                Best = -1, BestD2 = float.MaxValue };
        ConsiderSensed(ref scan);

        var p = world.Characters.Next[slot].Position;
        world.Grid.Query(p.X, p.Z, AggroSystem.RangeOf(me, AggroSystem.OutdoorSight), ref scan, ConsiderNearby);

        return scan.Best;
    }

    /// <summary>
    /// A grid neighbour must also be seen and missing from the sensed list. Only a nearer, eligible target needs a sight ray.
    /// </summary>
    static void ConsiderNearby(int slot, ref DownScan scan) => Consider(ref scan, slot, nearby: true);

    /// <summary>
    /// The worker's sense entries whose character is still that slot's, less those its finder's exclude mask leaves out: for a capture ally or dead
    /// (0x11), for a carry dead or imprisoned (0x210; its include mask 0x20 is slave state 1, which <see cref="Eligible"/> tests on the current
    /// state).
    /// </summary>
    static void ConsiderSensed(ref DownScan scan)
    {
        if (scan.Senses is not { } senses) return;

        var table = scan.World.Characters;
        var excluded = scan.Capture ? SenseTag.Ally : SenseTag.Imprisoned;
        foreach (var e in senses.Entries)
        {
            if ((e.Tags & excluded) != 0 || (uint)e.Target >= (uint)table.HighWater || table.Next[e.Target].Generation != e.Generation)
                continue;

            Consider(ref scan, e.Target);
        }
    }

    /// <summary>
    /// Keeps character <paramref name="v"/> as the scan's best when it is eligible and nearer than the best so far.
    /// </summary>
    static void Consider(ref DownScan st, int v, bool nearby = false)
    {
        var table = st.World.Characters;
        float d2 = Vector3.DistanceSquared(table.Next[st.Self].Position, table.Next[v].Position);
        if (!(d2 < st.BestD2) || !st.System.Eligible(st.World, st.Self, st.Me, v, st.Capture)) return;

        if (nearby && (st.Senses?.Knows(table.IdOf(v)) == true || !CharacterFacts.Perceives(st.World, st.Self, v))) return;

        (st.Best, st.BestD2) = (v, d2);
    }

    /// <summary>
    /// Whether character <paramref name="v"/> may be taken by the looker (see <see cref="NearestDown"/>): down, not carried, held or imprisoned, a
    /// person, and the further tests of a capture or a carry.
    /// </summary>
    bool Eligible(World world, int self, CharacterCold me, int v, bool capture)
    {
        var table = world.Characters;
        if (v == self || !table.Next[v].Alive || table.Cold(v) is not { } c || !Down(c)) return false;
        if (!c.CarriedBy.IsNone || c.InSomething != HeldState.None || c.IsImprisoned || c.Fighter is { IsAnimal: true }
                || c.Appearance?.Animal is not null || c.Race is null)
            return false;

        var id = table.IdOf(v);
        if (Busy(id)) return false;

        if (!capture)
            return c.SlaveState == 1 && c.SlaveOwner == me.Faction && Carriable(c);

        if (c.SlaveState == 1 || c.NpcClass is FundamentalType.LawEnforcement or FundamentalType.Trader or FundamentalType.Diplomat
                || Maimed(c.Medical!))
            return false;

        return c.Faction != me.Faction && !Allied(me.Faction, c.Faction);
    }

    #endregion

    #region One job

    /// <summary>
    /// The salt of the shout rolls.
    /// </summary>
    internal const ulong ShoutSalt = 0x53686F7574536C76;

    /// <summary>
    /// The dialogue a Shout job asks whether its worker said a line (null until first asked, or without one).
    /// </summary>
    Dialogue.DialogueSystem? _talk;

    /// <summary>
    /// One tick of a Shout job (188, <c>Task_TalktoPlayer</c>): event 38 as it starts, as the task's start fires it (<c>FUN_14034c5a0</c>), and again
    /// at every think turn while the worker is quiet: the task's update ends it once the dialogue is free (<c>FUN_14034c7c0</c>, <b>Verified</b>), so an
    /// event no line answered is fired again by the next plan, an AI update later (the think, <see cref="Ai.DecisionSystem.ThinkSeconds"/>). The job ends
    /// once the worker speaks after an event went out (engine choice, see <c>docs/simulation.md</c>: the original's B list <c>isDialogDelivered</c>
    /// is true without a Dialogue object, else the event delivered in its town), so a line still showing from the last job neither ends this one nor
    /// is talked over. A worker with no line shouts on while its goal holds it, as the original's 188 restarts 159 at every plan (no timer).
    /// </summary>
    bool StepShout(World world, CaptiveJob j, int w, int c, Vector2 to)
    {
        bool speaking = (_talk ??= world.SystemOf<Dialogue.DialogueSystem>())?.Engages(j.Worker) == true;
        if (j.Blows > 0 && speaking) return End(world, j, CaptiveEventKind.Shouted);

        if (!speaking && (j.Blows == 0 || j.Time >= world.Decisions.ThinkSeconds(world)))
        {
            j.Blows++;
            j.Time = 0;
            world.Defer(new Dialogue.DialogueEvent(j.Worker, j.Captive, ShoutAtSlaveWorker) { Tick = world.Tick + 1 });
        }

        return FollowSlave(world, j, w, c, to);
    }

    /// <summary>
    /// The worker walks to its slave and stands within <see cref="CaptiveSettings.ShoutReach"/> of it, walking on when the slave moves off; it runs
    /// while the slave moves faster than <see cref="SpeedMode.ChaseRunAbove"/> (<see cref="SpeedMode.Chasing"/>). A walk the movement gave up ends the
    /// job as a lost walk on the slave (<see cref="OwnWalkLost"/>); false then.
    /// </summary>
    bool FollowSlave(World world, CaptiveJob j, int w, int slave, Vector2 to)
    {
        var table = world.Characters;
        var here = new Vector2(table.Next[w].Position.X, table.Next[w].Position.Z);
        bool walking = table.Next[w].Task == (byte)CharacterTask.GoTo;

        if (Vector2.Distance(here, to) <= Settings.ShoutReach)
        {
            if (walking) TaskStart.Stand(table, w);
            return true;
        }

        if (OwnWalkLost(table, w, j, IgnoreKey.Of(j.Captive))) return End(world, j, CaptiveEventKind.GaveUp);

        byte mode = SpeedMode.Chasing(table, slave, SpeedMode.Walk);
        if (!walking || Vector2.Distance(table.Next[w].Goal, to) > 5)
        {
            WalkFor(world, j, w, to, mode);
        }
        else
        {
            table.Next[w].Mode = mode;
        }

        return true;
    }

    /// <summary>
    /// One tick of a slave worker job: walking to the slave, then working on it; false when it is over.
    /// </summary>
    bool StepSlaveWork(World world, CaptiveJob j, int w, CharacterCold wc)
    {
        var table = world.Characters;
        float dt = world.TickSeconds;
        if (!table.TryResolveNext(j.Captive, out int c) || table.Cold(c) is not { } cc || cc.Medical is not { Dead: false })
            return End(world, j, CaptiveEventKind.GaveUp);
        if (j.Phase == CaptivePhase.Lift) return Lifting(world, j, w, wc);

        if (!cc.CarriedBy.IsNone || cc.IsImprisoned) return End(world, j, CaptiveEventKind.GaveUp);   // someone else took it

        var to = new Vector2(table.Next[c].Position.X, table.Next[c].Position.Z);
        if (j.Kind == CaptiveJobKind.Shout) return StepShout(world, j, w, c, to);

        if (GotUp(world, j, w, wc, cc)) return End(world, j, CaptiveEventKind.GaveUp);

        if (j.Phase == CaptivePhase.Walk)
        {
            var target = table.Next[c].Position;
            var here = new Vector2(table.Next[w].Position.X, table.Next[w].Position.Z);
            float d = Vector2.Distance(here, to);
            bool level = SameFloor(table.Next[w].Position, target);
            bool walking = table.Next[w].Task == (byte)CharacterTask.GoTo;
            if (!level || d > Settings.Reach && !(!walking && j.Walks > 0 && d <= Settings.Slack))
            {
                var spot = MovementSystem.FloorApproach(world, target);
                if (walking && WalkingTo(in table.Next[w], wc, spot, 5)) return true;
                if (!walking && Lost(j, IgnoreKey.Of(j.Captive))) return End(world, j, CaptiveEventKind.GaveUp);
                if (!walking && ++j.Walks > Settings.Walks) return End(world, j, CaptiveEventKind.GaveUp);

                TaskStart.Walk(world, w, spot, MoveStart.OwnOr(wc, SpeedMode.Walk), RowOf(j.Kind), TaskSource.Goal);
                return true;
            }

            TaskStart.Stand(table, w);
            if (j.Kind == CaptiveJobKind.Carry) return Lift(world, j, w, cc);
            j.Phase = CaptivePhase.Work;
            j.Time = 0;
            wc.ActionClip = ProcessClip;
        }

        return j.Kind == CaptiveJobKind.Carry ? Lift(world, j, w, cc) : CaptureAt(world, j, w, c, wc, cc);
    }

    /// <summary>
    /// Whether the capture's or carry's target got up so that the job is given up. A capture's: a caged one is beaten down first (196 Beat prisoner,
    /// <c>Task_KillPrisoner</c>: B list 78 imprisoned, 5 weapon drawn; effect 7 target down) by an armed worker, any other is given up. A carry's:
    /// one the carry finder no longer takes (<see cref="Carriable"/>: knocked out or crawling out of combat,
    /// <see cref="CarrySystem.CanBeLifted(CharacterCold)"/>), so a carrier does not trail a slave that walks off (#1382); a treatment under way runs
    /// on (the lift then gives up).
    /// </summary>
    bool GotUp(World world, CaptiveJob j, int w, CharacterCold wc, CharacterCold cc)
    {
        if (j.Kind == CaptiveJobKind.Carry)
            return !Carriable(cc) && world.Characters.Next[w].Task != (byte)CharacterTask.Treat;

        return j.Kind == CaptiveJobKind.Capture && !Down(cc) && (!cc.IsImprisoned || combat is null || wc.Fighter is not { Unarmed: false });
    }

    /// <summary>
    /// <see cref="Down"/> as the carry finder takes it: not just staying low (it refuses posture 1).
    /// </summary>
    static bool Carriable(CharacterCold c) => Down(c) && c.Medical is not { Unconscious: false, Crawling: false, StayingLow: true };

    /// <summary>
    /// 168 at its slave (plan <c>[1, 25, 170, 168]</c>): row 170 wants !22, so a slave that needs first aid is treated first (row 25,
    /// <see cref="FirstAid.FirstAidSystem.TreatBeforeLift"/>: a kit and an arm, else the plan fails and the job is given up) and the lift waits for
    /// the treatment's end; then 170 lifts it (<see cref="StartLift"/>).
    /// </summary>
    bool Lift(World world, CaptiveJob j, int w, CharacterCold cc)
    {
        var table = world.Characters;
        if (table.Next[w].Task == (byte)CharacterTask.Treat) return true;
        if (!FirstAid.FirstAidSystem.NeedsFirstAid(world, cc)) return StartLift(world, j, w);
        if (j.Blows > 0 || !table.TryResolveNext(j.Captive, out int c) || !FirstAid.FirstAidSystem.TreatBeforeLift(world, w, c))
            return End(world, j, CaptiveEventKind.GaveUp);

        (j.Phase, j.Blows) = (CaptivePhase.Work, 1);
        return true;
    }

    /// <summary>
    /// 170 Lifting and healing (<c>Task_LiftObjectButHealFirst</c>) of the slave, a goal's lift back to standing: the job waits for it
    /// (<see cref="Lifting"/>); one that cannot start gives up.
    /// </summary>
    bool StartLift(World world, CaptiveJob j, int w)
    {
        var lifts = world.SystemOf<CarrySystem>()?.BeginPickUp(world, w, j.Captive, CharacterTask.Idle, kidnap: true, source: TaskSource.Goal,
            row: TaskType.LiftObjectButHealFirst);
        if (lifts != true) return End(world, j, CaptiveEventKind.GaveUp);

        j.Phase = CaptivePhase.Lift;
        return true;
    }

    /// <summary>
    /// The lift of 168 running: once it ends the job is over and the goal with it (168's desire is 0 while carrying, <c>FUN_140599480</c>). With the
    /// slave on its shoulder the carrier's own goals take it on (112 cages it, 141 follows the leader); a lift that ended without it gives up, one
    /// whose walk no path gets there is a lost walk (<see cref="CarrySystem.LiftWalkFails"/>, <see cref="LostOwnWalk"/>).
    /// </summary>
    bool Lifting(World world, CaptiveJob j, int w, CharacterCold wc)
    {
        if (world.Characters.Next[w].Task == (byte)CharacterTask.PickUp)
            return world.SystemOf<CarrySystem>()?.LiftWalkFails(world, w) != true || LostOwnWalk(world, j, IgnoreKey.Of(j.Captive));
        if (wc.Carrying == j.Captive)
        {
            Note(world, CaptiveEventKind.Captured, j);
            return End(world, j, null);
        }

        return End(world, j, CaptiveEventKind.GaveUp);
    }

    /// <summary>
    /// The work at the captive: facing it, a caged one beaten down, its weapons stripped, then cuffed and handed over.
    /// </summary>
    bool CaptureAt(World world, CaptiveJob j, int w, int c, CharacterCold wc, CharacterCold cc)
    {
        var table = world.Characters;

        // Capture at the captive: facing it, strip, then cuff.
        var face = table.Next[c].Position - table.Next[w].Position;
        if (face.X * face.X + face.Z * face.Z > 1e-4f) table.Next[w].Yaw = StrictMathF.Atan2(face.X, face.Z);
        if (!Down(cc))
        {
            // Beating it down: one blow per chop clip at 0.55 of it, as the kill; the KO ends it, a death ends the job.
            if (wc.ActionClip != ChopClip) (wc.ActionClip, j.Time, j.Beats) = (ChopClip, 0, 0);
            if (j.Time < (j.Beats + Settings.BlowAt) * MathF.Max(Settings.ChopSeconds, 0.1f)) return true;
            j.Beats++;
            if (combat!.Execute(world, w, c, j.Beats)) return Over(world, j, true);
            if (Down(cc)) (wc.ActionClip, j.Time) = (ProcessClip, 0);
            return true;
        }

        if (j.Blows == 0)
        {
            if (j.Time < Settings.StripSeconds) return true;
            StripWeapons(world, c, wc, cc);
            j.Blows = 1;
            j.Time = 0;
            return true;
        }

        EnslavingCrime(world, w, c, cc);
        if (j.Time < Settings.CuffSeconds) return true;
        _assembly.Chain(cc);

        // FUN_140684990(dialogue, target, 0x25) when the bar is full
        world.Defer(new Dialogue.DialogueEvent(j.Worker, j.Captive, RecapturedSlave) { Tick = world.Tick + 1 });
        return Hand(world, j, w);
    }

    /// <summary>
    /// Ends the job. A capture's captive is now chained: the cuff's message (type 5, read by the world's update <c>FUN_1407b65b0</c>) runs
    /// <c>setChainedMode</c> (<c>FUN_14032e590</c>, <b>Verified</b>), which makes it a slave (state 1) of the cuffer's faction, obeying it (job 187);
    /// 168 then lifts it like any downed slave.
    /// </summary>
    bool Hand(World world, CaptiveJob j, int w)
    {
        Note(world, CaptiveEventKind.Captured, j);
        End(world, j, null);
        Chain(world, w, j.Captive);
        return false;
    }

    /// <summary>
    /// <c>setChainedMode</c>'s slave state and owner: a slave of the cuffer's faction obeying the cuffer's squad (the original's owner is the cuffer
    /// character).
    /// </summary>
    void Chain(World world, int w, CharacterId captive)
    {
        var table = world.Characters;
        if (table.Cold(w) is not { } wc || !table.TryResolveNext(captive, out int c) || table.Cold(c) is not { Medical.Dead: false } cc)
            return;

        FixtureRegistry.Enslave(world, cc, wc.Faction, wc.SquadId);
        if (Settings.RecordLog)
            _log.Add(new CaptiveEvent(world.Tick, CaptiveEventKind.Enslaved, CaptiveJobKind.Capture, table.IdOf(w), captive));
    }

    /// <summary>
    /// Chains a recaught slave (<see cref="CharacterAssembly.Chain"/>, the original's <c>setChainedMode</c> at the end of its cuffing): an arrest's
    /// slave catching cages it without the cuffing step, and one caged unshackled never looks like a slave, so the slavers process it forever (#508).
    /// </summary>
    public void Chain(CharacterCold cc) => _assembly.Chain(cc);

    /// <summary>
    /// Draws a character's head as its shave now is (<see cref="CharacterAssembly.MatchShave"/>): an ex-slave's hair grown back.
    /// </summary>
    public void MatchShave(CharacterCold cc) => _assembly.MatchShave(cc);

    /// <summary>
    /// <c>Task_StripWeapons</c> once its 0.8 s are up (<c>FUN_14034e7b0</c>, <b>Verified</b>): each item of the target's <c>hip</c> and <c>back</c>
    /// sections that has no owner yet becomes stolen from the target (<c>Item::notifyTheftFrom</c>, slot 106), so a stripper whose package lists 184
    /// Ditching loot takes it to a storage (#3578), and goes to the stripper (<see cref="HandOver"/>; what it cannot take falls beside the target it
    /// kneels at). Each item moved also sets the stripper's squad's short-term tag 6 on the target (<c>FUN_1406744a0</c>):
    /// <see cref="Dialogue.MemoryTag.Looted"/>, which the NPC looting finder skips.
    /// </summary>
    public void StripWeapons(World world, int c, CharacterCold wc, CharacterCold cc)
    {
        if (cc.Inventory is not { } inv) return;
        var at = world.Characters.Next[c].Position;
        var from = StolenMark.Of(cc, world.Characters.IdOf(c));
        bool moved = false;
        foreach (var item in inv.Items.ToList())
        {
            if (item.LockedOn || !IsWeaponSection(item.Section)) continue;
            inv.Items.Remove(item);
            item.Section = "main";
            if (item.Mark == StolenMark.None) item.Mark = from;
            HandOver(world, at, item, wc);
            moved = true;
        }

        if (moved && wc.SquadId >= 0)
            world.SystemOf<Dialogue.DialogueSystem>()?.Memory.Flag(world, wc.SquadId, world.Characters.IdOf(c), Dialogue.MemoryTag.Looted);

        cc.DrawnWeapon = WeaponKinds.None;
        _assembly.RefreshEquipment(cc);
        if (moved) _assembly.RefreshEquipment(wc);
    }

    /// <summary>
    /// Each update of <c>Task_CuffTarget</c> (<c>FUN_14034af20</c>, <b>Verified</b>): a captive in slave state 0 with no perceived local bounty,
    /// whose squad's faction is the player's or anti-slavery, makes the cuffer the culprit of a pending Enslaving crime against the captive's
    /// faction.
    /// </summary>
    void EnslavingCrime(World world, int w, int c, CharacterCold cc)
    {
        if (cc.SlaveState != 0 || cc.SquadId < 0 || world.Squads.Find(cc.SquadId) is not { } squad) return;
        if (PerceivedLocalBounty(world, c, cc)) return;

        bool enslaves = world.Players.IsPlayed(squad.Faction) || (uint)squad.Faction < (uint)data.Factions.Count
                && data.FactionRecord(squad.Faction).AntiSlavery;
        if (enslaves)
        {
            world.SystemOf<Crime.CrimeSystem>()?.SetPending(world, w, Crime.CrimeCode.Enslaving, cc.Faction, world.Characters.IdOf(c),
                    Crime.CrimeSystem.MinTimer);
        }
    }

    /// <summary>
    /// The captive's bounty as the cuff task asks it, with no looker (<c>FUN_140853fd0</c> with none, <b>Verified</b>): its entry under the local key
    /// (<see cref="Crime.CrimeSystem.LocalKey(World, int)"/>) is above 0 while it is recently wanted or down; none under the null key.
    /// </summary>
    static bool PerceivedLocalBounty(World world, int c, CharacterCold cc)
    {
        if (cc.Bounties is not { } ledger) return false;
        if (cc.RecentlyWanted <= 0 && cc.Medical is not { Incapacitated: true }) return false;

        int key = Crime.CrimeSystem.LocalKey(world, c);
        return key != Crime.BountyLedger.NoFaction && ledger.AmountFor(key) > 0;
    }

    #endregion
}