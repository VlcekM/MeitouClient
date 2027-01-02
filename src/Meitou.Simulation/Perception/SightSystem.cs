using Meitou.Data.Gameplay;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Dialogue;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Perception;

/// <summary>
/// The sight pass (<c>FUN_14085a5f0</c> / <c>FUN_140859680</c>, docs/game/dialogue.md "Sight", <b>Verified</b>): on each of a character's update
/// turns it reacts to the next character of its sensed list: the greetings and other sight events, and the crime events of escaped prisoners,
/// escaping slaves and intruders (<see cref="SightCrimes"/>). It speaks through the dialogue system and runs only while that has its event lines on
/// (<see cref="Running"/>); without it the arrest and crime systems take the crime events' engine fallback.
/// </summary>
public sealed class SightSystem(PopulationData data) : ITickSystem, IStateHashed
{
    #region Rotation

    /// <summary>
    /// The NPC / player-character pairs sensed at the world's first look (a new game or a load) and not lost from the NPC's senses since: no sight
    /// line for them (engine choice; the original greets a character arriving, not one already beside it at the start, Observed). Hashed.
    /// </summary>
    readonly SortedDictionary<CharacterId, SortedSet<CharacterId>> _quiet = new(Comparer<CharacterId>.Create(DialogueSystem.CompareIds));

    /// <summary>
    /// Stable player order inside each observer preserves the original pair hash.
    /// </summary>
    static readonly IComparer<CharacterId> PlayerOrder = Comparer<CharacterId>.Create(DialogueSystem.CompareIds);

    /// <summary>
    /// Whether the first look (<see cref="_quiet"/>'s fill) has run.
    /// </summary>
    bool _looked;
    /// <summary>
    /// The tick of the first sight step (-1 before it): the first look waits one aggro look round after it.
    /// </summary>
    long _firstTick = -1;
    /// <summary>
    /// Each character's sight cursor over its sensed list (<c>FUN_14085a5f0</c>'s <c>+0x100</c>), indexed by slot with generation for O(1) lookups
    /// (cursor 0 means at head / absent; hashed in <see cref="DialogueSystem.CompareIds"/> order).
    /// </summary>
    (int Generation, int Cursor)[] _sightCursor = [];

    /// <summary>
    /// Number of non-zero entries currently stored in <see cref="_sightCursor"/>.
    /// </summary>
    int _sightCursorCount;

    /// <summary>
    /// Server look round that runs read-only gate and dialogue-set checks in parallel before granting reactions serially.
    /// </summary>
    readonly LookRound<SightProposal> _round = new(slotsPerJob: 8);

    /// <summary>
    /// Read-only sight evaluation result produced on a worker for one observer turn.
    /// </summary>
    struct SightProposal
    {
        /// <summary>
        /// Observer reached or passed the end of its sensed list (wrap cursor and prune quiet pairs on tick thread).
        /// </summary>
        public bool Wrap;

        /// <summary>
        /// Observer passed read-only gates and must run full <see cref="React"/> on the tick thread.
        /// </summary>
        public bool React;

        /// <summary>
        /// The entry's target resolved to another living character, so the serial look would have asked <see cref="Quiet"/> (which lets go of a
        /// pair no longer sensed).
        /// </summary>
        public bool Resolved;

        /// <summary>
        /// Sensed entry to react to when <see cref="React"/> is set.
        /// </summary>
        public SenseEntry Entry;
    }

    /// <summary>
    /// Adapter for <see cref="LookRound{T}"/> in <see cref="SeeOthers"/>.
    /// </summary>
    readonly struct SightRoundLook(SightSystem owner, DialogueSystem talk, AggroSystem aggro) : IRoundLook<SightProposal>
    {
        /// <summary>
        /// Evaluates cursor wrap and read-only sight gates on a worker, skipping guaranteed no-ops.
        /// </summary>
        public void Propose(World world, int slot, ref SightProposal proposal)
        {
            if (aggro.SensesOf(slot) is not { } senses) return;

            var table = world.Characters;
            var id = table.IdOf(slot);
            int cursor = owner.GetCursor(id);
            var entries = senses.Entries;
            if (cursor >= entries.Count)
            {
                proposal.Wrap = true;
                return;
            }

            var e = entries[cursor];
            var target = new CharacterId(e.Target, e.Generation);
            if (e.Target == slot || !table.TryResolveNext(target, out int t) || table.Cold(t) is not { } tc) return;

            proposal.Resolved = true;
            if (owner.IsQuietReadOnly(id, target, in e)) return;

            var lc = table.Cold(slot)!;
            if (!Gates(world, talk, slot, lc, t, tc) || CharacterFacts.Down(tc)) return;
            if (!SquadRegistry.IsAnimal(tc) && (!e.Now || !talk.HasSightLines(world, slot))) return;

            proposal.React = true;
            proposal.Entry = e;
        }

        /// <summary>
        /// Advances cursor and applies any reaction or quiet cleanup on the tick thread in observer order.
        /// </summary>
        public void Grant(World world, int slot, ref SightProposal proposal)
        {
            var table = world.Characters;
            var id = table.IdOf(slot);
            if (proposal.Wrap)
            {
                owner.SetCursor(id, 0);
                if (aggro.SensesOf(slot) is { } senses && owner._quiet.TryGetValue(id, out var players))
                {
                    players.RemoveWhere(pc => !StillSensed(senses.Entries, pc));
                    if (players.Count == 0) owner._quiet.Remove(id);
                }

                return;
            }

            int cursor = owner.GetCursor(id);
            owner.SetCursor(id, cursor + 1);
            if (proposal.React) owner.React(world, talk, slot, proposal.Entry);
            else if (proposal.Resolved && owner._quiet.Count > 0 && aggro.SensesOf(slot) is { } senses && cursor < senses.Entries.Count)
            {
                var e = senses.Entries[cursor];
                if (!e.Now) owner.Quiet(id, new CharacterId(e.Target, e.Generation), e);
            }
        }
    }

    /// <summary>
    /// Whether the sight pass runs in <paramref name="world"/>: it has the pass and a dialogue system with its event lines on.
    /// </summary>
    public static bool Running(World world) =>
        world.SystemOf<SightSystem>() is not null && world.SystemOf<DialogueSystem>() is { Settings.AmbientEvents: true };

    /// <summary>
    /// The slow-world step: the sight pass, while the dialogue's event lines are on.
    /// </summary>
    public void SlowWorld(World world)
    {
        if (world.SystemOf<DialogueSystem>() is not { Settings.AmbientEvents: true } talk) return;

        SeeOthers(world, talk);
    }

    /// <summary>
    /// Reads the stored sight cursor for <paramref name="id"/> (0 when absent or at head).
    /// </summary>
    int GetCursor(CharacterId id) =>
        (uint)id.Slot < (uint)_sightCursor.Length && _sightCursor[id.Slot].Generation == id.Generation ? _sightCursor[id.Slot].Cursor : 0;

    /// <summary>
    /// Updates the stored sight cursor for <paramref name="id"/> (0 removes it).
    /// </summary>
    void SetCursor(CharacterId id, int cursor)
    {
        if (id.Slot >= _sightCursor.Length)
        {
            if (cursor == 0) return;

            Array.Resize(ref _sightCursor, Math.Max(id.Slot + 1, Math.Max(64, _sightCursor.Length * 2)));
        }

        ref var entry = ref _sightCursor[id.Slot];
        bool had = entry.Cursor != 0;
        if (cursor == 0)
        {
            if (entry.Generation == id.Generation && had)
            {
                entry = default;
                _sightCursorCount--;
            }

            return;
        }

        if (!had) _sightCursorCount++;
        entry = (id.Generation, cursor);
    }

    /// <summary>
    /// Adds the quiet pairs and the sight cursors to the world hash, only while there are any.
    /// </summary>
    public void Hash(ref StateHasher hasher)
    {
        if (_quiet.Count == 0 && _sightCursorCount == 0) return;

        hasher.Add(0x53696768);
        foreach (var (npc, players) in _quiet)
        {
            foreach (var pc in players)
            {
                hasher.Add(npc);
                hasher.Add(pc);
            }
        }

        if (_sightCursorCount == 0) return;

        var sorted = new List<(CharacterId Who, int Cursor)>(_sightCursorCount);
        for (int s = 0; s < _sightCursor.Length; s++)
        {
            if (_sightCursor[s].Cursor != 0) sorted.Add((new CharacterId(s, _sightCursor[s].Generation), _sightCursor[s].Cursor));
        }

        sorted.Sort(static (a, b) => DialogueSystem.CompareIds(a.Who, b.Who));
        for (int i = 0; i < sorted.Count; i++)
        {
            hasher.Add(sorted[i].Who);
            hasher.Add(sorted[i].Cursor);
        }
    }

    /// <summary>
    /// The pass (<c>FUN_14085a5f0</c>): on each of a character's update turns (<see cref="BodySystem.UpdateTurn"/>, the character loop's budgets;
    /// <c>FUN_1405c7d40</c> runs it for a living character with a squad) it reacts to the next entry of its sensed list
    /// (<see cref="AggroSystem.SensesOf"/>, <see cref="React"/>); past the list's end the cursor goes back to the head and that turn reacts to nobody.
    /// Nothing before the world's first look (<see cref="FirstLook"/>).
    /// </summary>
    void SeeOthers(World world, DialogueSystem talk)
    {
        if (world.SystemOf<BodySystem>() is not { } bodies || world.SystemOf<AggroSystem>() is not { } aggro) return;
        if (!FirstLook(world, aggro)) return;

        var table = world.Characters;
        if (_round.Applies(world))
        {
            _round.Begin();
            foreach (int i in bodies.SightTurns)
            {
                if (i < table.HighWater && table.Next[i].Alive && table.Cold(i) is { SquadId: >= 0 } && aggro.SensesOf(i) is not null)
                    _round.Take(i);
            }

            _round.Run(world, new SightRoundLook(this, talk, aggro));
        }
        else
        {
            foreach (int i in bodies.SightTurns)
            {
                if (i < table.HighWater && table.Next[i].Alive && table.Cold(i) is { SquadId: >= 0 } && aggro.SensesOf(i) is { } senses)
                    SeeNext(world, talk, i, senses);
            }
        }

        DropGoneCursors(world);
    }

    /// <summary>
    /// Whether the world's first look has run: one aggro look round (<see cref="AggroSettings.ScanEveryTicks"/>) after the pass's first step (a new
    /// game or a load), when every character has sensed once, the pairs it finds fill <see cref="_quiet"/>.
    /// </summary>
    bool FirstLook(World world, AggroSystem aggro)
    {
        if (_looked) return true;
        if (_firstTick < 0) _firstTick = world.Tick;
        if (world.Tick - _firstTick < world.Every(aggro.Settings.ScanEveryTicks)) return false;

        _looked = true;
        var table = world.Characters;
        for (int i = 0; i < table.HighWater; i++)
        {
            if (!table.Next[i].Alive || table.Cold(i) is not { IsPlayer: false } || aggro.SensesOf(i) is not { } senses) continue;
            var id = table.IdOf(i);
            foreach (var e in senses.Entries)
            {
                if (!e.Now || SensedPlayer(world, e) is not { } pc) continue;
                if (!_quiet.TryGetValue(id, out var players)) _quiet[id] = players = new SortedSet<CharacterId>(PlayerOrder);

                players.Add(pc);
            }
        }

        return true;
    }

    /// <summary>
    /// The player character an entry names, if it names one that still lives.
    /// </summary>
    static CharacterId? SensedPlayer(World world, in SenseEntry e)
    {
        var id = new CharacterId(e.Target, e.Generation);
        return world.Characters.TryResolveNext(id, out int t) && world.Characters.Cold(t) is { IsPlayer: true } ? id : null;
    }

    /// <summary>
    /// One turn of the looker's cursor over its sensed list (<c>FUN_14085a5f0</c>'s <c>+0x100</c>): the entry under it is reacted to and the cursor
    /// moves on; at the end it goes back to 0, and the quiet pairs whose player character the looker no longer senses are dropped.
    /// </summary>
    void SeeNext(World world, DialogueSystem talk, int slot, SenseBlock senses)
    {
        var id = world.Characters.IdOf(slot);
        var entries = senses.Entries;
        int cursor = GetCursor(id);
        if (cursor >= entries.Count)
        {
            SetCursor(id, 0);
            if (_quiet.TryGetValue(id, out var players))
            {
                players.RemoveWhere(pc => !StillSensed(entries, pc));
                if (players.Count == 0) _quiet.Remove(id);
            }

            return;
        }

        SetCursor(id, cursor + 1);
        React(world, talk, slot, entries[cursor]);
    }

    /// <summary>
    /// Whether <paramref name="who"/> is among the entries, seen or heard at the last look.
    /// </summary>
    static bool StillSensed(IReadOnlyList<SenseEntry> entries, CharacterId who)
    {
        foreach (var e in entries)
            if (e.Target == who.Slot && e.Generation == who.Generation && e.Now) return true;

        return false;
    }

    /// <summary>
    /// Drops the cursors of characters that are gone (a cursor is kept only while it is past the head).
    /// </summary>
    void DropGoneCursors(World world)
    {
        if (_sightCursorCount <= world.Characters.Count) return;

        var table = world.Characters;
        for (int s = 0; s < _sightCursor.Length; s++)
        {
            if (_sightCursor[s].Cursor == 0) continue;

            if (!table.TryResolveNext(new CharacterId(s, _sightCursor[s].Generation), out _))
            {
                _sightCursor[s] = default;
                _sightCursorCount--;
            }
        }
    }

    /// <summary>
    /// Read-only check of <see cref="Quiet"/> for worker proposals: returns true only when the pair is held quiet and currently sensed.
    /// </summary>
    bool IsQuietReadOnly(CharacterId npc, CharacterId target, in SenseEntry e) =>
        e.Now && _quiet.Count > 0 && _quiet.TryGetValue(npc, out var players) && players.Contains(target);

    /// <summary>
    /// Whether the pair was held quiet at the first look (<see cref="_quiet"/>) and the player character is still sensed; one no longer sensed is
    /// let go.
    /// </summary>
    bool Quiet(CharacterId npc, CharacterId target, in SenseEntry e)
    {
        if (!_quiet.TryGetValue(npc, out var players)) return false;
        if (e.Now) return players.Contains(target);

        if (players.Remove(target) && players.Count == 0) _quiet.Remove(npc);

        return false;
    }

    #endregion

    #region Reactions

    /// <summary>
    /// EV_I_SEE_UNIFORM_IMPOSTER.
    /// </summary>
    const int UniformImposter = 34;
    /// <summary>
    /// EV_USING_MY_TRAINING_EQUIPMENT.
    /// </summary>
    const int UsingMyTrainingEquipment = 59;
    /// <summary>
    /// EV_I_SEE_ANIMAL_SQUAD (fired at an animal before the friend / other split).
    /// </summary>
    const int SeeAnimalSquad = 27;
    /// <summary>
    /// EV_I_SEE_NEUTRAL_SQUAD, EV_I_SEE_ENEMY_PLAYER, EV_I_SEE_ALLY_PLAYER.
    /// </summary>
    const int SeeNeutralSquad = 3, SeeEnemyPlayer = 66, SeeAllyPlayer = 67;

    /// <summary>
    /// The looker's reaction to one sensed character (<c>FUN_140859680</c>, <b>Verified</b>), in the original's order: the gates
    /// (<see cref="Gates"/>); a down target (slot 6) gets nothing; an animal event 27 I_SEE_ANIMAL_SQUAD whether seen now or not; the rest only with
    /// a sight line (Dialogue <c>+0x28</c>, <see cref="DialogueSystem.HasSightLines"/>) and an entry seen or heard at the last look: a target the
    /// looker regards as friendly (slot 126) <see cref="SeeFriend"/>, any other <see cref="SeeOther"/> for a looker free (slave state 0), not an
    /// escaped prisoner and without a pending crime. A pair held quiet since the first look stays quiet while sensed.
    /// </summary>
    void React(World world, DialogueSystem talk, int slot, SenseEntry e)
    {
        var table = world.Characters;
        var target = new CharacterId(e.Target, e.Generation);
        if (e.Target == slot || !table.TryResolveNext(target, out int t) || table.Cold(t) is not { } tc) return;
        if (Quiet(table.IdOf(slot), target, e)) return;

        var lc = table.Cold(slot)!;
        if (!Gates(world, talk, slot, lc, t, tc) || CharacterFacts.Down(tc)) return;
        if (SquadRegistry.IsAnimal(tc))
        {
            talk.Say(world, slot, t, SeeAnimalSquad);
            return;
        }
        if (!e.Now || !talk.HasSightLines(world, slot)) return;

        // The friend test reads the disguise (slot 126 with 1): a working uniform of the looker's side takes the friend branch, never the impostor line.
        if (talk.RegardsFriendly(world, slot, t, disguise: true)) SeeFriend(world, talk, slot, lc, t, tc);
        else if (lc is { SlaveState: 0, Escaped: false, Pending: null }) SeeOther(world, talk, slot, lc, t, tc);
    }

    /// <summary>
    /// The sight pass's gates (<c>FUN_140859680</c>, <c>FUN_1408529c0</c>, <b>Verified</b>): an animal looker needs a line for event 3; a target in no
    /// squad (no platoon, slot 72) is passed over; a looker in a bed or cage (<c>+0x2f8</c>), down (slot 6) or a slave (state 1) reacts to nobody;
    /// and a looker out of view reacts only to a target in view or with a human faction (<c>+0x1a9</c>, <see cref="MedicalClock.InView"/>;
    /// <c>FUN_140856bc0</c>, <see cref="Player.PlayerRoster.WithHuman"/>).
    /// </summary>
    static bool Gates(World world, DialogueSystem talk, int slot, CharacterCold lc, int t, CharacterCold tc)
    {
        if (SquadRegistry.IsAnimal(lc) && talk.SetOf(world, slot).For(SeeNeutralSquad).Count == 0) return false;
        if (tc.SquadId < 0) return false;
        if (lc.InSomething != Locks.HeldState.None || CharacterFacts.Down(lc) || lc.SlaveState == 1) return false;

        var table = world.Characters;
        return MedicalClock.InView(world, slot, lc, table.Next[slot].Position) || world.Players.WithHuman(world, tc)
            || MedicalClock.InView(world, t, tc, table.Next[t].Position);
    }

    /// <summary>
    /// Event 67 I_SEE_ALLY_PLAYER, the friend branch (<b>Verified</b>): only while the looker's platoon is in no campaign (<c>FUN_1409c4540</c>) and
    /// the target is no slave (state 1), of the player's faction and of a faction allied to the looker's (the same counts, <c>FUN_1406b2630</c>).
    /// </summary>
    void SeeFriend(World world, DialogueSystem talk, int slot, CharacterCold lc, int t, CharacterCold tc)
    {
        if (InCampaign(world, lc) || tc.SlaveState == 1 || !OfPlayerFaction(world, tc) || !Allied(lc.Faction, tc.Faction)) return;

        talk.Say(world, slot, t, SeeAllyPlayer);
    }

    /// <summary>
    /// The branch for a target not regarded as friendly (<b>Verified</b>): first the crime events (<see cref="SightCrimes.React"/>: 45, then for a
    /// target not regarded as an enemy 36 / 40, 17 and 9, several of which end the reaction); then, while neither side is in combat mode and the
    /// target has no pending crime, and the looker's squad does not love it (<c>FUN_140599590</c>), <see cref="SeePeaceful"/>; otherwise
    /// <see cref="TagBandit"/>; then, also in a fight, event 66 again under its test for a target without a pending crime (the original's tail,
    /// which a line just said refuses).
    /// </summary>
    void SeeOther(World world, DialogueSystem talk, int slot, CharacterCold lc, int t, CharacterCold tc)
    {
        if (SightCrimes.React(world, talk, data, slot, lc, t, tc)) return;

        var target = world.Characters.IdOf(t);
        if (!lc.InCombat && !tc.InCombat && tc.Pending is null)
        {
            if (!talk.Loves(world, lc, target)) SeePeaceful(world, talk, slot, lc, t, tc);
        }
        else TagBandit(world, talk, slot, lc, t, tc);

        if (tc.Pending is null && HostilePlayer(world, talk, lc, target, tc) && !InCampaign(world, lc)) talk.Say(world, slot, t, SeeEnemyPlayer);
    }

    /// <summary>
    /// The fight branch's tag (<c>FUN_1406744a0(looker, target, 4)</c>, <b>Verified</b>): with either side in combat mode or a target with a pending
    /// crime, the looker's squad tags a target in no status town (status <c>+0x88</c>, <see cref="CharacterCold.StatusTown"/>) TEMP_ENEMY when
    /// either side's NPC class (status <c>+0xdc</c>) is Bandit (8); the wrapper's own skips apply (<see cref="DialogueSystem.TagEnemy"/>). Engine
    /// guard: also only outside every town's radius, where the status town is always set (the radius covers one not yet written by the arrest
    /// system's pass after a load or spawn), and never in a world without town data.
    /// </summary>
    static void TagBandit(World world, DialogueSystem talk, int slot, CharacterCold lc, int t, CharacterCold tc)
    {
        if (tc.StatusTown != CampaignTown.None) return;
        if (tc.NpcClass != FundamentalType.Bandit && lc.NpcClass != FundamentalType.Bandit) return;
        if (world.SystemOf<AggroSystem>()?.Towns is not { } towns) return;
        if (!Ai.AiSystem.TownAt(towns, world, world.Characters.Next[t].Position).IsNone) return;

        talk.TagEnemy(world, slot, t);
    }

    /// <summary>
    /// The peaceful branch (<b>Verified</b>): event 34 I_SEE_UNIFORM_IMPOSTER at a disguise the looker sees through (<see cref="Imposter"/>) when
    /// it has a line for it and senses no enemy; else 59 USING_MY_TRAINING_EQUIPMENT at a target training on a dummy of the looker's faction while
    /// it senses no enemy; else, with the looker's platoon in no campaign and a target that is no slave (state 1), 66 I_SEE_ENEMY_PLAYER at one of
    /// the player's faction hostile to the looker's (<c>FUN_1406b26d0</c>), 3 I_SEE_NEUTRAL_SQUAD at any other while the looker senses no enemy.
    /// </summary>
    void SeePeaceful(World world, DialogueSystem talk, int slot, CharacterCold lc, int t, CharacterCold tc)
    {
        int enemies = world.SystemOf<AggroSystem>()?.SensesOf(slot)?.Enemies ?? 0;
        if (Imposter(lc, tc) && enemies == 0 && talk.SetOf(world, slot).For(UniformImposter).Count > 0)
        {
            BookImposter(world, slot, lc, t, tc);
            talk.Say(world, slot, t, UniformImposter);
            return;
        }
        if (DialogueSystem.TrainingDummyOwner(world, t) == lc.Faction && enemies == 0)
        {
            talk.Say(world, slot, t, UsingMyTrainingEquipment);
            return;
        }
        if (InCampaign(world, lc) || tc.SlaveState == 1) return;

        var target = world.Characters.IdOf(t);
        if (HostilePlayer(world, talk, lc, target, tc)) talk.Say(world, slot, t, SeeEnemyPlayer);
        else if (enemies == 0 || OtherClanEnemiesOnly(world, slot, tc))
        {
            // Meitou: a faction allied with the player does not treat characters hired by
            // the player as neutral squads to attack (#4942).
            bool spareHire = false;
            foreach (var seat in world.Players.Seats)
            {
                var ps = world.Players.ViewOf(seat);
                if (ps.WithPlayer(world, tc) && Allied(lc.Faction, seat.Faction.Index))
                {
                    spareHire = true;
                    break;
                }
            }
            if (!spareHire && world.FriendlyFactionsSpareHires)
                talk.Say(world, slot, t, SeeNeutralSquad);
        }
    }

    /// <summary>
    /// The uniform test of the peaceful branch (<b>Verified</b>, constants from the data dump): the target's disguise level (status <c>+0x100</c>,
    /// <see cref="CharacterCold.DisguiseLevel"/>) above 0.25 when it wears a uniform piece of the looker's faction in any slot but shirt and boots
    /// (Character vfunc <c>0x408</c>), else above 0.5 when its uniform's faction (<c>+0x108</c>) is allied to the looker's, else never (99).
    /// </summary>
    bool Imposter(CharacterCold lc, CharacterCold tc)
    {
        if (tc.DisguiseLevel <= 0) return false;

        float over = WearsUniformOf(lc.Faction, tc) ? 0.25f : tc.DisguiseFaction >= 0 && Allied(lc.Faction, tc.DisguiseFaction) ? 0.5f : 99;
        return tc.DisguiseLevel > over;
    }

    /// <summary>
    /// The seen-through impostor's booking before the line (<c>FUN_140852e10</c> with timer 20 and code 16, <b>Verified</b>): unless the looker's
    /// faction is <c>not real</c>, the target's disguise is blown (status <c>+0x110</c> 250, <see cref="CharacterCold.RecentlyWanted"/>) and a
    /// pending Uniform theft against the looker's faction is set (<see cref="Crime.CrimeSystem.SetPending"/>, the wrapper's path).
    /// </summary>
    void BookImposter(World world, int slot, CharacterCold lc, int t, CharacterCold tc)
    {
        if (data.Relations.Knows(lc.Faction) && data.Relations.Record(lc.Faction).NotReal) return;

        tc.RecentlyWanted = Crime.CrimeSystem.RecentlyWantedSeconds;
        world.SystemOf<Crime.CrimeSystem>()?.SetPending(world, t, Crime.CrimeCode.UniformTheft, lc.Faction, world.Characters.IdOf(slot),
            Crime.CrimeSystem.WitnessTimer, viaWrapper: true);
    }

    /// <summary>
    /// Whether the character wears an item that is a uniform of <paramref name="faction"/> outside the shirt and boots slots.
    /// </summary>
    bool WearsUniformOf(int faction, CharacterCold c)
    {
        if (c.Inventory is not { } inv || !data.Relations.Knows(faction)) return false;

        string id = data.FactionRecord(faction).Id;
        foreach (var item in inv.Items)
        {
            bool worn = item.Section is not ("shirt" or "boots") && Items.InventoryCommands.IsEquipmentSection(item.Section);
            if (worn && item.Uniform == id) return true;
        }
        return false;
    }

    /// <summary>
    /// The character's platoon is held in a campaign by its faction's war manager (<c>FUN_1409c4540</c>, any phase).
    /// </summary>
    static bool InCampaign(World world, CharacterCold c) =>
        c.SquadId >= 0 && world.Squads.Find(c.SquadId) is { PlatoonId: >= 0 } squad && world.Platoons.Find(squad.PlatoonId)?.Campaign is not null;

    /// <summary>
    /// Of a human faction (the faction's <c>+0x250</c>, its player flag).
    /// </summary>
    internal static bool OfPlayerFaction(World world, CharacterCold c) => world.Players.Of(c.Faction) is not null;

    /// <summary>
    /// The same faction, or allied ones (<c>FUN_1406b2630</c>).
    /// </summary>
    bool Allied(int a, int b) => a == b || data.Relations.Knows(a) && data.Relations.Knows(b) && data.Relations.IsAlly(a, b);

    /// <summary>
    /// A target of the player's faction whose faction the looker's is hostile to (<c>FUN_1406b26d0</c>), or in <see cref="Player.PlayerMode.FreeClans"/>
    /// a human target the looker's squad holds <see cref="MemoryTag.TempEnemy"/> on (so neutral-faction bosses such as Cat-Lon still fire event 66
    /// when provoked without faction hostility).
    /// </summary>
    bool HostilePlayer(World world, DialogueSystem talk, CharacterCold lc, CharacterId target, CharacterCold tc)
    {
        if (!OfPlayerFaction(world, tc)) return false;

        if (data.Relations.Knows(lc.Faction) && data.Relations.Knows(tc.Faction) && data.Relations.IsHostile(lc.Faction, tc.Faction))
            return true;

        return world.Players.Mode == Player.PlayerMode.FreeClans && talk.Memory.HasShort(world, lc.SquadId, target, MemoryTag.TempEnemy);
    }

    /// <summary>
    /// In <see cref="Player.PlayerMode.FreeClans"/>, whether every standing enemy <paramref name="slot"/> senses belongs to another human faction
    /// than <paramref name="tc"/>'s, so lingering hostility towards another clan does not silence neutral-squad greetings (event 3) for a fresh clan.
    /// </summary>
    static bool OtherClanEnemiesOnly(World world, int slot, CharacterCold tc)
    {
        if (world.Players.Mode != Player.PlayerMode.FreeClans || !OfPlayerFaction(world, tc)) return false;
        if (world.SystemOf<AggroSystem>()?.SensesOf(slot) is not { } senses) return false;

        var table = world.Characters;
        foreach (var e in senses.Entries)
        {
            if ((e.Tags & SenseTag.Enemy) == 0 || (e.Tags & SenseTag.Ko) != 0) continue;

            var id = new CharacterId(e.Target, e.Generation);
            if (!table.TryResolveNext(id, out int other) || table.Cold(other) is not { } oc) continue;
            if (CharacterFacts.Down(oc) || oc.Medical is { Dead: true } || !oc.CarriedBy.IsNone) continue;
            if (oc.Faction == tc.Faction || !OfPlayerFaction(world, oc)) return false;
        }
        return true;
    }

    #endregion
}
