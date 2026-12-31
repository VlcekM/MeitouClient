using System.Globalization;
using System.Numerics;
using System.Text;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.Gameplay.Dialogue;
using Meitou.Localisation;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Dialogue;

/// <summary>
/// The dialogue system's line effects, mod codes and text tokens.
/// </summary>
public sealed partial class DialogueSystem
{
    #region Effects

    /// <summary>
    /// DA 43 opens the prisoner's bail window.
    /// </summary>
    const int ChoosePrisonerBail = 43;

    /// <summary>
    /// The arrest system the bounty desk's effects pay and hand over through (<c>DA_PAY_BOUNTY</c>, <c>DA_ARREST_TARGETS_CARRIED_PERSON</c>); null:
    /// they do nothing.
    /// </summary>
    public Crime.ArrestSystem? Arrests { get; set; }

    /// <summary>
    /// The attack-on-sight system a massive alarm alarms each member's hearing of the target through (<see cref="AggroSystem.Alarm"/>); null: no
    /// alarm.
    /// </summary>
    public AggroSystem? Aggro { get; set; }

    /// <summary>
    /// A line's effects (<c>FUN_140680560</c>, docs/game/dialogue.md "Effects"), run as it is said or clicked, with <paramref name="me"/> the
    /// NPC-side speaker and the player character the target, in the original's order: BFrizz's Extra Extensions item actions and variable changes
    /// (its hook runs first), locks, interrupt, relation changes, then the DA effects in data order, then AI changes and contracts. Not built yet: arrests other than the bounty desk's hand-over, DA 5, 15, 17,
    /// 39 and 58 (docs/game/dialogue.md "Effects").
    /// </summary>
    void RunEffects(World world, Conversation c, DialogueNode line, CharacterId me)
    {
        _extraActions.Run(world, line, me, c.Player);
        if (line.SetVariables.Count + line.AddToVariables.Count > 0)
            world.Variables.Apply(_data.Db, line.SetVariables, line.AddToVariables);

        var mc = Cold(world, me);
        if (mc is not null) RunLocks(world, c, line, mc);
        if (line.Interrupt is { } interrupt)
        {
            _interrupts[me] = interrupt;
            _talkVersion++;
            world.DialogueLines.Line(world, "interrupt", $"{EventLog.Who(world, me)}: next talk opens {interrupt}");
        }
        RunRelationChanges(world, line, me, PlayerSide(world, c));
        CrowdTrigger(world, c, line, me);
        var target = c.Player;
        var tc = Cold(world, target);
        if (tc is not null) GiveItems(world, line, target, tc);
        if (line.TriggerCampaigns.Count > 0) _population?.TriggerFromDialogue(world, me, c.Player, line.TriggerCampaigns);
        if (!RunActions(world, c, line, me, mc, target, tc)) return;
        RunAiChanges(world, c, line, mc, target);
    }

    /// <summary>
    /// The line's <c>unlocks</c> (and, with any, the conversation's root locked), <c>unlock but keep me</c> and <c>locks</c> on the speaker.
    /// </summary>
    void RunLocks(World world, Conversation c, DialogueNode line, CharacterCold mc)
    {
        int scope = ClanScope(world, mc, Cold(world, c.Player));
        foreach (string d in line.Unlocks) Lock(mc, scope, d, false);
        if (line.Unlocks.Count > 0 && c.Root is { } root) Lock(mc, scope, root.StringId, true);
        foreach (string d in line.UnlockButKeepMe) Lock(mc, scope, d, false);
        foreach (string d in line.Locks) Lock(mc, scope, d, true);
    }

    /// <summary>
    /// The line's <c>change relations</c>: each listed faction's relation with the player's faction (the conversation's, <paramref name="player"/>)
    /// changed by the amount, and the change posted; <paramref name="speaker"/> is the line's NPC-side speaker.
    /// </summary>
    void RunRelationChanges(World world, DialogueNode line, CharacterId speaker, PlayerFaction player)
    {
        foreach (var (factionId, amount) in line.ChangeRelations)
        {
            int f = _data.Relations.IndexOf(factionId);
            if (f < 0 || amount == 0 || !player.Exists) continue;
            ChangeRelation(world, f, player.Index, amount, new(RelationCauseType.Dialogue, speaker));
            string name = World.ShownName(_data.FactionRecord(f));
            world.Post(player, amount > 0
                ? Loc.Tr("Relations with {1} improved by {2}", name, amount)
                : Loc.Tr("Relations with {1} decreased by {2}", name, -amount));
        }
    }

    /// <summary>
    /// The line's DA effects in data order, then the carried person's hand-over they asked for. False: an effect ended the line here (a window
    /// opening, a failed recruit), and nothing after it runs.
    /// </summary>
    bool RunActions(World world, Conversation c, DialogueNode line, CharacterId me, CharacterCold? mc, CharacterId target, CharacterCold? tc)
    {
        // One the server's vendor respawn replaced serves nobody more (Meitou); check the whole line first so it neither takes money nor grants rank.
        if (mc is { FormerVendor: true } && line.Effects.Any(e => DialogueSet.IsService(e.Action)))
        {
            c.Ended = true;
            return false;
        }

        bool takeOver = false;
        bool paid = false;
        foreach (var effect in line.Effects)
        {
            switch (effect.Action)
            {
                case DialogueActions.Trade or DialogueActions.CharacterEditor or DialogueActions.ChooseSlavesSelling
                    or DialogueActions.ChooseSlavesBuying or DialogueActions.ChooseAnimalsBuying or ChoosePrisonerBail
                    or DialogueActions.LockThisDialog:
                    if (ConversationEffect(world, c, effect, me, mc, target)) return false;
                    break;
                case DialogueActions.AffectRelations or DialogueActions.AffectReputation or DialogueActions.IncreaseFactionRank
                    or DialogueActions.AssaultPhase or DialogueActions.RetreatPhase or DialogueActions.DeclareWar or DialogueActions.EndWar:
                    FactionEffect(world, c, effect, me, mc, tc);
                    break;
                case DialogueActions.AttackChaseForever or DialogueActions.AttackStayNearHome or DialogueActions.AttackIfNoCoexist
                    or DialogueActions.RememberCharacter or DialogueActions.FlagTempAlly or DialogueActions.FlagTempEnemy
                    or DialogueActions.MassiveAlarm:
                    HostileEffect(world, effect, me, mc, target, tc);
                    break;
                case DialogueActions.TakeMoney or DialogueActions.GiveMoney:
                    paid |= MoneyEffect(world, effect, tc);
                    break;
                case DialogueActions.AssignBounty or DialogueActions.CrimeAlarm or DialogueActions.PayBounty
                    or DialogueActions.ArrestTargetsCarriedPerson or DialogueActions.EnslaveTargetsCarriedPerson or DialogueActions.ClearBounty:
                    LawEffect(world, effect, me, mc, target, tc, ref takeOver, paid);
                    break;
                case DialogueActions.ArrestTarget:
                    if (tc is not null) ArrestEffect(world, me, mc, target, tc);
                    break;
                case DialogueActions.GiveTargetMySlaves or DialogueActions.SurrenderNonHumans or DialogueActions.TagEscapedSlave
                    or DialogueActions.RemoveSlaveStatus:
                    SlaveEffect(world, effect, me, mc, target, tc);
                    break;
                case DialogueActions.TalkToLeader or DialogueActions.FollowWhileTalking or DialogueActions.ThugHunter or DialogueActions.RunAway
                    or DialogueActions.GoHome or DialogueActions.MakeTargetRunFaster or DialogueActions.SeparateToMyOwnSquad
                    or DialogueActions.SummonMySquad or DialogueActions.OpenNearestGate:
                    SquadEffect(world, c, effect, me, mc, target, tc);
                    break;
                case DialogueActions.JoinSquadWithEdit or DialogueActions.JoinSquadFast:
                    if (!Recruit(world, c, me, effect.Action == DialogueActions.JoinSquadWithEdit)) return false;
                    break;
                default:
                    ModEffect(world, me, target, effect);
                    break;
            }
        }

        if (takeOver) Arrests?.TakeOver(world, me, target);
        return true;
    }

    /// <summary>
    /// Last, for a speaker squad outside the player's faction (<c>FUN_140273330</c>): change AI replaces its packages, then AI contract starts the
    /// contract aimed at the target, but not the one whose end the line answers (<see cref="DialogueEvent.EndedContract"/>).
    /// </summary>
    static void RunAiChanges(World world, Conversation c, DialogueNode line, CharacterCold? mc, CharacterId target)
    {
        string? ended = c.EndedContract;
        c.EndedContract = null;
        if (mc is not { SquadId: >= 0 } || world.Players.IsHumanSide(mc)) return;
        if (line.ChangeAi is { } package) world.Defer(new ChangeAi(mc.SquadId, package) { Tick = world.Tick + 1 });
        if (line.AiContract is { } contract && contract.Package != ended)
            world.Defer(new StartContract(mc.SquadId, contract.Package, contract.Hours, target.IsNone ? null : target) { Tick = world.Tick + 1 });
    }

    /// <summary>
    /// The effects on the conversation itself: the windows that open as it ends (trade, character editor, character trading) and
    /// <c>DA_LOCK_THIS_DIALOG</c>. True: the line ends here.
    /// </summary>
    bool ConversationEffect(World world, Conversation c, DialogueEffect effect, CharacterId me, CharacterCold? mc, CharacterId target)
    {
        switch (effect.Action)
        {
            case DialogueActions.Trade:
                // The window opens whatever the speaker's squad stocks (FUN_1409524f0 tests no stock); a squad with none trades from an empty one
                // (TradeSystem.StockFor). It opens where the conversation stands, with no order (FUN_140791830 only queues the window).
                c.Ended = true;
                if (mc is { SquadId: >= 0 })
                    world.Defer(new Trading.OpenTradeNow(target, me) { Tick = world.Tick + 1, Seat = SeatOf(world, c, target) });

                return true;
            case DialogueActions.CharacterEditor:
                c.Ended = true;
                _requests[SeatOf(world, c, target)] = new DialogueRequest(++_requestId, DialogueRequestKind.CharacterEditor, target, me);
                return true;
            case DialogueActions.ChooseSlavesSelling or DialogueActions.ChooseSlavesBuying or DialogueActions.ChooseAnimalsBuying
                when target != me:
                // The character trading window opens as the conversation closes (OpenCharacterTrade), a speech bubble's at once; val0 is the
                // price override.
                int seat = SeatOf(world, c, target);
                _characterTrading.OpenAfter(seat, effect.Action switch
                {
                    DialogueActions.ChooseSlavesSelling => CharacterTradeKind.SlaveSelling,
                    DialogueActions.ChooseSlavesBuying => CharacterTradeKind.SlaveBuying,
                    _ => CharacterTradeKind.AnimalBuying,
                }, me, target, effect.Value);
                if (!IsOpen(c))
                {
                    _characterTrading.OpenCharacterTrade(world, seat);
                    return false;
                }

                c.Ended = true;
                return true;
            case ChoosePrisonerBail when Arrests is not null && IsOpen(c):
                _characterTrading.OpenAfter(c.Seat, CharacterTradeKind.PrisonerBail, me, target, 0);
                c.Ended = true;
                return true;
            case DialogueActions.LockThisDialog when mc is not null && c.Root is { } current:
                Lock(mc, ClanScope(world, mc, Cold(world, target)), current.StringId, true);
                return false;
            default:
                return false;
        }
    }

    /// <summary>
    /// The faction effects: relations, reputation and rank changes, a campaign's assault or retreat, war declared or ended.
    /// </summary>
    void FactionEffect(World world, Conversation c, DialogueEffect effect, CharacterId me, CharacterCold? mc, CharacterCold? tc)
    {
        switch (effect.Action)
        {
            case DialogueActions.AffectRelations when mc is not null && tc is not null:
                ChangeRelation(world, mc.Faction, tc.Faction, effect.Value, new(RelationCauseType.Dialogue, me));
                break;
            case DialogueActions.AffectReputation when mc is not null:
                _data.Relations.AddGlobalTrust(mc.Faction, effect.Value);   // the speaker's faction's global trust (slot 9), whoever the target is
                break;
            case DialogueActions.IncreaseFactionRank when mc is not null:
                _data.Relations.RaiseRankOf(PlayerSide(world, c).Index, mc.Faction, effect.Value);   // the conversation's human faction's rank
                break;
            case DialogueActions.AssaultPhase or DialogueActions.RetreatPhase:
                _population?.SetCampaignPhase(world, me, effect.Action == DialogueActions.AssaultPhase);
                break;
            case DialogueActions.DeclareWar when mc is not null && tc is not null && _data.Relations.Knows(mc.Faction)
                && _data.Relations.Knows(tc.Faction):
                PlayerRelations.DeclareWar(world, _data.Relations, mc.Faction, tc.Faction, me);
                break;
            case DialogueActions.EndWar when mc is not null && tc is not null && _data.Relations.Knows(mc.Faction)
                && _data.Relations.Knows(tc.Faction):
                PlayerRelations.EndWar(world, _data.Relations, mc.Faction, tc.Faction, me);
                break;
        }
    }

    /// <summary>
    /// The hostile and memory effects: the attacks, the speaker's squad remembering or flagging the target, the massive alarm.
    /// </summary>
    void HostileEffect(World world, DialogueEffect effect, CharacterId me, CharacterCold? mc, CharacterId target, CharacterCold? tc)
    {
        switch (effect.Action)
        {
            case DialogueActions.AttackChaseForever or DialogueActions.AttackStayNearHome:
                if (mc is not null && tc is not null) FlagFrom(world, mc, me, target, tc, MemoryTag.TempEnemy);
                Aggro?.Notice(world, me, target);
                Attack(world, me, mc, target, effect.Action == DialogueActions.AttackStayNearHome);
                break;
            case DialogueActions.AttackIfNoCoexist when mc is not null && tc is not null && !_data.Relations.Coexists(mc.Faction, tc.Faction):
                FlagFrom(world, mc, me, target, tc, MemoryTag.TempEnemy);
                Aggro?.Notice(world, me, target);
                Attack(world, me, mc, target, nearHome: false);
                break;
            case DialogueActions.RememberCharacter when mc is not null && tc is not null:
                Memory.Remember(world, mc.SquadId, target, MemoryTag.None);
                break;
            case DialogueActions.FlagTempAlly or DialogueActions.FlagTempEnemy when mc is not null && tc is not null:
                Memory.Flag(world, mc.SquadId, target, effect.Action == DialogueActions.FlagTempAlly ? MemoryTag.TempAlly : MemoryTag.TempEnemy);
                break;
            case DialogueActions.MassiveAlarm when mc is not null && tc is not null:
                MassiveAlarm(world, me, mc, target, tc);
                break;
        }
    }

    /// <summary>
    /// <c>DA_TAKE_MONEY</c> (paid, and posted) and <c>DA_GIVE_MONEY</c> on the target's faction.
    /// </summary>
    static bool MoneyEffect(World world, DialogueEffect effect, CharacterCold? tc)
    {
        switch (effect.Action)
        {
            case DialogueActions.TakeMoney when tc is not null:
                long before = Balance();
                Pay(world, tc, -effect.Value);
                world.PostAbout(tc, effect.Value > 100000
                    ? Loc.Tr("Paid c.{1}k", effect.Value / 1000) : Loc.Tr("Paid c.{1}", effect.Value.ToString("N0", CultureInfo.InvariantCulture)));
                return effect.Value > 0 && before - Balance() == effect.Value;
            case DialogueActions.GiveMoney when tc is not null:
                Pay(world, tc, effect.Value);
                break;
        }
        return false;

        long Balance() => tc is null
            ? 0
            : world.Players.IsHumanSide(tc)
                ? world.Players.OfOrFirst(tc).Money
                : world.Squads.Find(tc.SquadId)?.Money ?? 0;
    }

    /// <summary>
    /// The law effects: bounties assigned, paid and cleared, the crime alarm, arrests, and the carried person handed over (set in
    /// <paramref name="takeOver"/>, done after the line's other effects).
    /// </summary>
    void LawEffect(World world, DialogueEffect effect, CharacterId me, CharacterCold? mc, CharacterId target, CharacterCold? tc, ref bool takeOver,
        bool paid)
    {
        switch (effect.Action)
        {
            // The amount is for a target with no pending crime; one with a crime is charged that crime, as without an amount
            // (FUN_140680560 case 0x20, Verified: the code at the target's +0x148 is 0 and the amount above 0).
            case DialogueActions.AssignBounty when tc is { Pending: null } && mc is not null && effect.Value > 0 && _data.Relations.Knows(mc.Faction):
                AssignBounty(world, effect.Value, me, mc, target, tc);
                break;
            // Otherwise only a speaker whose CHARACTER has `assigns bounties` books the target's pending crime
            // (Character::canAssignBounties, Verified).
            case DialogueActions.AssignBounty when tc is { Pending: not null } && mc is not null && Arrests is { } booker
                && _data.Db.Find(mc.RecordId)?.GetBool("assigns bounties") == true && world.Characters.TryResolveNext(target, out int culprit):
                // for the speaker's faction, which Book keys through its booking faction (getLawEnforcementFaction; none: the null key)
                booker.Crimes.Book(world, culprit, mc.Faction, me);
                break;
            case DialogueActions.CrimeAlarm when tc is not null && mc is not null && Arrests is { } law
                && world.Characters.TryResolveNext(me, out int alarmer) && world.Characters.TryResolveNext(target, out int alarmed):
                law.Crimes.Alarm(world, alarmer, alarmed);
                AlarmRun(world, me, mc, alarmer, alarmed, target);
                break;
            case DialogueActions.PayBounty:
                Arrests?.PayBounty(world, me, target);

                // the original hands the body over whether or not a bounty was paid, in any town
                if (tc is { Carrying.IsNone: false }) takeOver = true;
                break;
            // Only in the speaker's own town (the squad's town is the one it stands in); DA_ENSLAVE_TARGETS_CARRIED_PERSON has no such test.
            case DialogueActions.ArrestTargetsCarriedPerson when tc is { Carrying.IsNone: false } && Arrests is { } law
                && world.Characters.TryResolveNext(me, out int guardSlot) && law.InOwnTown(world, guardSlot):
                // after the line's other effects: the original only gives the speaker the lift task, so DA_PAY_BOUNTY still finds the body
                takeOver = true;
                break;
            case DialogueActions.EnslaveTargetsCarriedPerson when tc is { Carrying.IsNone: false }:
                // the same 213 and 112 as DA 30, any town: the caged body is a captive for the town's slavers (183), not enslaved here
                takeOver = true;
                break;
            case DialogueActions.ClearBounty when tc?.Bounties is { } ledger && mc is not null
                && world.Characters.TryResolveNext(target, out int wanted):
                ClearBounties(world, me, mc, target, wanted, tc, ledger, paid ? Crime.CrimeEndReason.PaidFine : Crime.CrimeEndReason.Dialogue);
                break;
        }
    }

    /// <summary>
    /// <c>DA_ASSIGN_BOUNTY</c> with an amount at a target with no pending crime (<c>FUN_140853e20</c>, <b>Verified</b>): adds the amount to the
    /// speaker's faction's booking entry and stamps the time of its last raise (<see cref="Crime.CrimeSystem.Raise"/>), reported as a booking
    /// with the speaker as the witness (<see cref="Crime.CrimeEventKind.Booked"/>). A faction with no booking faction raises the null key's entry
    /// (<see cref="Crime.BountyLedger.NoFaction"/>), reported as no booking.
    /// </summary>
    void AssignBounty(World world, int amount, CharacterId me, CharacterCold mc, CharacterId target, CharacterCold tc)
    {
        int key = Crime.CrimeFactions.BookingKey(_data.Relations, mc.Faction);
        if (key < 0)
        {
            Crime.CrimeSystem.Raise(world, tc, Crime.BountyLedger.NoFaction, "", amount);
            return;
        }

        var entry = Crime.CrimeSystem.Raise(world, tc, key, _data.FactionRecord(key).Name, amount);
        if (!world.Characters.TryResolveNext(target, out int culprit)) return;

        world.SystemOf<Crime.CrimeSystem>()?.Note(world, Crime.CrimeEventKind.Booked, culprit, Crime.CrimeCode.None, key, entry.Amount, me);
    }

    /// <summary>
    /// <c>DA_CLEAR_BOUNTY</c> (<c>FUN_1408539f0</c>, <b>Verified</b>): the target's entries under the speaker's booking faction and under its local key
    /// (<see cref="Crime.CrimeSystem.LocalKey(World, int)"/>: the cage's owner while it sits in one, else its status town's) go (each reported as
    /// cleared, <see cref="Crime.CrimeEventKind.Cleared"/>), and its recognition. Engine choice, no counterpart known in the original: each cleared booking
    /// faction (and any faction sharing its legal system) and the speaker then forgive the target (<see cref="ForgiveBookingFaction"/>,
    /// <see cref="Forgive"/>), and the target's squad drops TEMP_ENEMY on them, so tags left by an arrest attempt do not start a fight after the fine
    /// is paid.
    /// </summary>
    void ClearBounties(World world, CharacterId me, CharacterCold mc, CharacterId target, int wanted, CharacterCold tc, Crime.BountyLedger ledger,
        Crime.CrimeEndReason reason)
    {
        int clearedSpeaker = -1;
        if (ledger.BookedFor(_data.Relations, mc.Faction) is { } entry)
        {
            clearedSpeaker = entry.Faction;
            Crime.CrimeSystem.ClearBounty(world, wanted, tc, ledger, entry, reason);
            ForgiveBookingFaction(world, entry.Faction, target);
        }

        if (ledger.Of(Crime.CrimeSystem.LocalKey(world, wanted)) is { } local)
        {
            Crime.CrimeSystem.ClearBounty(world, wanted, tc, ledger, local, reason, Crime.CrimeSystem.StandingTown(world, wanted));
            if (local.Faction != clearedSpeaker) ForgiveBookingFaction(world, local.Faction, target);
        }

        tc.Recognition = 0;

        if (world.Characters.TryResolveNext(me, out int speaker)) Forgive(world, speaker, target);
        if (tc.SquadId >= 0 && mc.Faction != clearedSpeaker)
            Memory.ClearShortOfFaction(world, tc.SquadId, mc.Faction, MemoryTag.TempEnemy);
    }

    /// <summary>
    /// <c>DA_ARREST_TARGET</c> (29): the speaker is ordered to capture the target in his own town, else to attack it, and the squads remember it.
    /// </summary>
    void ArrestEffect(World world, CharacterId me, CharacterCold? mc, CharacterId target, CharacterCold tc)
    {
        if (mc is not null && Arrests?.KeepsDelivery(mc) == true) return;

        bool capture = Arrests?.CapturesInTown(world, me, tc) == true;   // one answer for the memory and the orders
        ArrestMemory(world, me, mc, target, tc, capture);
        Arrests?.ArrestFromDialogue(world, me, target, capture);
    }

    /// <summary>
    /// The slave effects: the speaker's slaves given to the target, non-humans surrendered, a slave tagged escaped or freed.
    /// </summary>
    void SlaveEffect(World world, DialogueEffect effect, CharacterId me, CharacterCold? mc, CharacterId target, CharacterCold? tc)
    {
        switch (effect.Action)
        {
            case DialogueActions.GiveTargetMySlaves when tc is not null && mc is not null:
                GiveSlaves(world, mc, tc);
                break;
            case DialogueActions.SurrenderNonHumans when tc is not null && mc is not null:
                SurrenderNonHumans(world, me, mc, tc);
                break;
            case DialogueActions.TagEscapedSlave when tc is not null:
                Locks.FixtureRegistry.TagEscaped(world, tc);
                break;
            case DialogueActions.RemoveSlaveStatus when tc is not null && world.Characters.TryResolveNext(target, out int freed):
                Locks.FixtureRegistry.FreeSlave(world, freed, tc);
                break;
        }
    }

    /// <summary>
    /// The squad and movement effects: the leader sent to talk, following, stalking, running away, going home, running faster, a squad split, the
    /// squad summoned, the nearest gate opened.
    /// </summary>
    void SquadEffect(World world, Conversation c, DialogueEffect effect, CharacterId me, CharacterCold? mc, CharacterId target, CharacterCold? tc)
    {
        switch (effect.Action)
        {
            case DialogueActions.TalkToLeader when tc is not null && mc is not null:
                TalkToLeader(world, c, mc, target, tc);
                break;
            case DialogueActions.FollowWhileTalking when !target.IsNone && mc is not null:
                Order(world, me, TaskType.FollowWhileTalking, target);
                break;
            case DialogueActions.ThugHunter when !target.IsNone && mc is not null:
                Order(world, me, TaskType.TownStalker, target);
                break;
            case DialogueActions.RunAway when mc is not null && tc is not null:
                RunAway(world, me, mc, target, tc);
                break;
            case DialogueActions.GoHome when mc is not null && tc is not null:
                GoHome(world, me, mc, target, tc);
                break;
            case DialogueActions.MakeTargetRunFaster when tc is not null && world.Characters.TryResolveNext(target, out int runner):
                tc.RunSpeed = SpeedMode.Free;   // action 23 writes the mover's mode 2 (FUN_140680560, Verified)
                world.Characters.Next[runner].Mode = SpeedMode.Free;
                break;
            case DialogueActions.SeparateToMyOwnSquad when mc is not null:
                Separate(world, world.Players.IsHumanSide(mc) ? target : me);
                break;
            case DialogueActions.SummonMySquad:
                Summon(world, me);
                break;
            case DialogueActions.OpenNearestGate:
                OpenNearestGate(world, me);
                break;
        }
    }

    /// <summary>
    /// <c>give item</c> (<c>FUN_140680560</c>): each listed item made and put into the target's inventory, val0 2..49 its stack count, and "Received
    /// &lt;name&gt;" posted. What does not fit is dropped at the target's feet (engine choice; the original's add has no such case in this code).
    /// </summary>
    void GiveItems(World world, DialogueNode line, CharacterId target, CharacterCold tc)
    {
        foreach (var (id, count) in line.GiveItems)
        {
            if (_data.Items.Create(id, count is >= 2 and <= 49 ? count : 1) is not { } item) continue;

            string name = item.ShownName();
            if (tc.Inventory?.Add(item) != true && Position(world, target) is { } at) world.GroundItems.Drop(item, at, 0);
            world.PostAbout(tc, $"{Loc.Tr("Received")} {name}");
        }
    }

    /// <summary>
    /// <c>DA_SURRENDER_NON_HUMANS</c> (47, <c>FUN_140680560</c>): the target faction's characters within 100 of the speaker, not animals, whose race
    /// is not the speaker's (<c>FUN_14042ecd0</c>: the speaker's race is the member's own or one of the member's RACE_GROUP) become slaves owned by
    /// the speaker's faction (<c>FUN_14032e590</c>), and each one's squad remembers the speaker. Their squads are left as they are (what follows is
    /// not read).
    /// </summary>
    void SurrenderNonHumans(World world, CharacterId me, CharacterCold mc, CharacterCold tc)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(me, out int s) || mc.Race is not { } race) return;
        var at = table.Next[s].Position;
        for (int i = 0; i < table.HighWater; i++)
        {
            if (!table.Next[i].Alive || table.Cold(i) is not { Medical.Dead: false } c || c.Faction != tc.Faction || c.SlaveState != 0) continue;
            if (c.Fighter?.IsAnimal == true || c.Appearance?.Animal is not null || c.Race is null
                || _dialogue.RaceMatches(c.Race.StringId, race.StringId))
            {
                continue;
            }
            if (Vector3.DistanceSquared(table.Next[i].Position, at) > 100 * 100) continue;
            Locks.FixtureRegistry.Enslave(world, c, mc.Faction, mc.SquadId);

            // its squad remembers the speaker (the tag is not visible in the decompile; engine: none)
            Memory.Remember(world, c.SquadId, me, MemoryTag.None);
        }
    }

    /// <summary>
    /// <c>DA_TALK_TO_LEADER</c> (2, <c>FUN_140680560</c>): for a player-faction target, the speaker squad's leader gets order 102 on it (clear),
    /// so it walks up and opens a conversation (<see cref="ApproachQueue"/>). Nothing when the leader is already in the open player conversation
    /// (its line would send it again); a bubble speaker that leads still walks up.
    /// </summary>
    void TalkToLeader(World world, Conversation c, CharacterCold mc, CharacterId target, CharacterCold tc)
    {
        if (!world.Players.IsHumanSide(tc) || mc.SquadId < 0) return;
        if (world.Squads.Find(mc.SquadId) is not { Leader: { IsNone: false } leader }) return;

        string who = $"{EventLog.Who(world, leader)} to {EventLog.Who(world, target)}";
        if (OpenWithNpc(leader) is { Ended: false })
        {
            world.DialogueLines.Line(world, "walkup", $"{who}: DA 2 ignored, already talking");
            return;
        }

        world.DialogueLines.Line(world, "walkup", $"{who}: ordered to walk up (DA 2)");
        Order(world, leader, TaskType.SeekAndTalkAndSendSignal, target);
    }

    /// <summary>
    /// DA_ARREST_TARGET's memory (<c>FUN_140680560</c>): when the speaker captures (<see cref="Crime.ArrestSystem.CapturesInTown"/>: in his own town,
    /// the target no animal) the target's squad tags the speaker MY_CAPTOR; otherwise the speaker's squad tags the target TEMP_ENEMY.
    /// </summary>
    void ArrestMemory(World world, CharacterId me, CharacterCold? mc, CharacterId target, CharacterCold tc, bool capture)
    {
        if (mc is null) return;
        if (capture) Memory.Remember(world, tc.SquadId, me, MemoryTag.Captor);
        else Memory.Flag(world, mc.SquadId, target, MemoryTag.TempEnemy);
    }

    /// <summary>
    /// Sets the character's lock on the dialogue (true: locked, false: unlocked) for <paramref name="scope"/> (0: the character's main lock table;
    /// &gt; 0: that clan's lock table in <see cref="PlayerMode.FreeClans"/>).
    /// </summary>
    void Lock(CharacterCold cold, int scope, string dialogue, bool locked)
    {
        if (scope > 0) (cold.ClanDialogueLocks ??= new(ClanKeyComparer))[(scope, dialogue)] = locked;
        else (cold.DialogueLocks ??= new(StringComparer.Ordinal))[dialogue] = locked;

        _talkVersion++;
    }

    /// <summary>
    /// Changes the relation of factions <paramref name="a"/> and <paramref name="b"/> by the amount, posting the notice when one is the player's
    /// (<see cref="PlayerRelations.Add"/>).
    /// </summary>
    internal void ChangeRelation(World world, int a, int b, int amount, RelationCause cause) =>
        PlayerRelations.Add(world, _data.Relations, a, b, amount, cause);

    /// <summary>
    /// Money to (or from, when negative) the character's faction: the player's purse, else its squad's.
    /// </summary>
    static void Pay(World world, CharacterCold who, long amount)
    {
        if (world.Players.IsHumanSide(who))
        {
            var purse = world.Players.OfOrFirst(who);
            long before = purse.Money;
            purse.Money = Math.Max(0, before + amount);
            long delta = purse.Money - before;
            if (delta != 0)
            {
                world.Economy?.Record(world, Trading.EconomyEvent.Cash(world.Tick,
                    delta > 0 ? Trading.EconomyFlowKind.Inflow : Trading.EconomyFlowKind.Outflow,
                    delta > 0 ? Trading.EconomySource.DialogueReward : Trading.EconomySource.DialogueFee,
                    Math.Abs(delta),
                    delta > 0 ? -1 : purse.Index,
                    delta > 0 ? purse.Index : -1));
            }
        }
        else if (who.SquadId >= 0 && world.Squads.Find(who.SquadId) is { } squad) squad.Money = Math.Max(0, squad.Money + amount);
    }

    /// <summary>
    /// DA 6 / 55 / 57's order (<c>FUN_140680560</c>, <b>Verified</b>): the speaker is stopped (<c>FUN_1405c8330</c>, <see cref="StopSpeaker"/>), then
    /// gets alone order 101 Assault (55: 248 Attacking squad) on the target (clear), but a speaker of the player's faction holding any order gets
    /// none (its squad's tag, written by the caller, stands either way). Its mates follow through that tag. The stop keeps the queue, whose front is
    /// planned again, so a refused speaker's order goes on from its start.
    /// </summary>
    static void Attack(World world, CharacterId me, CharacterCold? mc, CharacterId target, bool nearHome)
    {
        var table = world.Characters;
        if (mc is null || !table.TryResolveNext(target, out _) || !table.TryResolveNext(me, out int s)) return;

        StopSpeaker(world, me);
        if (world.Players.IsHumanSide(mc) && PlayerOrders.Holds(world, s)) return;

        Order(world, me, nearHome ? TaskType.DefeatSquadLimitChaseRange : TaskType.DefeatSquad, target);
    }

    #endregion

    #region Mod codes

    /// <summary>
    /// The dialogue codes code mods handle (docs/modding.md); null without mods.
    /// </summary>
    public SimulationExtensions? Extensions { get; set; }

    /// <summary>
    /// A mod's effect code (<see cref="SimulationExtensions.FirstModCode"/> and up); an unregistered code does nothing, as an unknown vanilla one.
    /// </summary>
    void ModEffect(World world, CharacterId me, CharacterId target, DialogueEffect effect)
    {
        if (effect.Action >= SimulationExtensions.FirstModCode && Extensions?.DialogueEffects.GetValueOrDefault(effect.Action) is { } handler)
            handler(new DialogueAct(world, me, target, effect));
    }

    /// <summary>
    /// A mod's condition code: the handler's answer; a code no mod handles passes, as the game passes every code it does not know (BFrizz's Extra
    /// Extensions' 1000-1006 included: <see cref="ExtraExtensionChecks"/> tested them already).
    /// </summary>
    bool ModCondition(World world, CharacterId me, CharacterId subject, DialogueCondition dc)
    {
        if (Extensions?.DialogueConditions.GetValueOrDefault(dc.Condition) is not { } handler) return true;
        return handler(new DialogueCheck(world, me, subject, dc));
    }

    #endregion

    #region Text tokens

    /// <summary>
    /// A built line as shown: through the censorship when the player turned it on.
    /// </summary>
    string Said(string text) => Settings.Censored?.Invoke() == true ? Censorship.Apply(text) : text;

    /// <summary>
    /// A new character's name with its text tokens expanded (docs/characters.md "Names"): a name holding a <c>/</c> goes through the same expansion
    /// and censorship as a said line, spoken by the character itself to no one (<c>FUN_14062b210</c> end into <c>FUN_14067e8b0</c>), so a mod's
    /// "Trader /GENNAME/" takes a line of its GENNAME word swap.
    /// </summary>
    public string ExpandName(World world, CharacterId me, string name) =>
        name.IndexOf('/') < 0
            ? name : Said(Expand(world, new Conversation { Npc = me, Player = CharacterId.None, Event = 0 }, null, name, me, CharacterId.None));

    /// <summary>
    /// One of <paramref name="line"/>'s texts (picked by <paramref name="who"/>'s roll), its tokens expanded for <paramref name="me"/> speaking to
    /// <paramref name="other"/>, through the censorship: <c>Said</c> as the game says it, which every decision reads (whether a choice is offered,
    /// how long a bubble stays), and <c>Shown</c> as the mods' text sources show it (docs/modding.md "Shown text"), which only the screen gets.
    /// The two are the same when no mod adds a text source or token resolver; the shown text's tokens take the values the said text's got, so
    /// showing never rolls, picks or marks anything. The mods are told who says it to whom (<see cref="ShownDialogue"/>) when one asked.
    /// </summary>
    (string Said, string Shown) Line(World world, Conversation c, DialogueNode line, CharacterId who, CharacterId me, CharacterId other)
    {
        string template = PickText(world, who, line);
        if (!ShownText.Any && !DialogueTokens.Any)
        {
            string text = Said(Expand(world, c, line, template, me, other));
            return (text, text);
        }

        var talk = ShownText.WantsDialogue || DialogueTokens.Any ? Talk(world, c, me, other) : null;
        var tokens = new List<(string Token, string Value, string Shown)>();
        string expanded = Expand(world, c, line, template, me, other, 0, tokens, talk);
        string said = Said(expanded);
        string shown = ShownLine(line, template, expanded, tokens, talk);
        return (said, ReferenceEquals(shown, expanded) || string.IsNullOrWhiteSpace(shown) ? said : Said(shown));
    }

    /// <summary>
    /// Who says a line to whom in conversation <paramref name="c"/>, for the mods' text sources and token resolvers: <paramref name="me"/> to
    /// <paramref name="other"/>.
    /// </summary>
    ShownDialogue Talk(World world, Conversation c, CharacterId me, CharacterId other) =>
        new(Party(world, me), Party(world, other), c.Event, c.Root?.StringId ?? "");

    /// <summary>
    /// The character <paramref name="id"/> as a side of a dialogue line: its lasting id, record, race, faction and player mark;
    /// <see cref="DialogueParty.None"/> for no one.
    /// </summary>
    DialogueParty Party(World world, CharacterId id)
    {
        if (Cold(world, id) is not { } cold) return DialogueParty.None;

        string faction = (uint)cold.Faction < (uint)_data.Factions.Count ? _data.FactionRecord(cold.Faction).Id : "";
        return new(cold.LastingId.Value, cold.RecordId, cold.Race?.StringId ?? "", faction, cold.IsPlayer);
    }

    /// <summary>
    /// <paramref name="line"/>'s <paramref name="template"/> as the mods' text sources show it (a <see cref="ShownTextKind.DialogueLine"/>, said as
    /// <paramref name="talk"/> tells), its tokens filled with the shown values of <paramref name="tokens"/> (the ones <paramref name="expanded"/>
    /// got, in order); <paramref name="expanded"/> itself when neither the template nor any token's value changed.
    /// </summary>
    string ShownLine(DialogueNode line, string template, string expanded, List<(string Token, string Value, string Shown)> tokens,
        ShownDialogue? talk)
    {
        string given = ShownText.Line(line.StringId, template, talk);
        if (given == template && tokens.TrueForAll(t => t.Value == t.Shown)) return expanded;

        string filled = Fill(given, tokens, line.StringId, talk);
        if (filled.Length <= ShownText.MaxText) return filled;
        return filled[..(char.IsHighSurrogate(filled[ShownText.MaxText - 1]) ? ShownText.MaxText - 1 : ShownText.MaxText)];
    }

    /// <summary>
    /// Whether the game gives <paramref name="token"/> a value of its own: one of its built-in names or a WORD_SWAPS record's. A mod's resolver is
    /// asked only for the others.
    /// </summary>
    bool GameToken(string token) =>
        token is "COST" or "MYNAME" or "YOURNAME" or "TARGETFACTION" or "PLAYERFACTION" || _dialogue.WordSwap(token) is not null;

    /// <summary>
    /// <paramref name="text"/> with its <c>/NAME/</c> tokens replaced as <see cref="Expand"/> does, by value instead of by rolling: each token takes
    /// the shown value of the first unused entry of that name in <paramref name="tokens"/> (all used: the last one; none: for a token the game
    /// gives no value a mod's resolver's text for it in line <paramref name="line"/>, else empty), capitalised at the start or after ". ", "! ",
    /// "? ".
    /// </summary>
    string Fill(string text, List<(string Token, string Value, string Shown)> tokens, string line, ShownDialogue? talk)
    {
        if (text.IndexOf('/') < 0) return text;
        var used = new bool[tokens.Count];
        return Tokens(text, token =>
        {
            int at = -1;
            for (int t = 0; t < tokens.Count; t++)
            {
                if (tokens[t].Token != token) continue;
                at = t;
                if (!used[t]) break;
            }
            if (at < 0) return talk is null || GameToken(token) ? "" : DialogueTokens.Resolve(token, line, talk) ?? "";
            used[at] = true;
            return tokens[at].Shown;
        });
    }

    /// <summary>
    /// <paramref name="text"/> with each <c>/NAME/</c> pair replaced by <paramref name="value"/> of its trimmed name, left to right (an unclosed
    /// <c>/</c> and what follows it kept), a value at the start or after ". ", "! ", "? " capitalised.
    /// </summary>
    static string Tokens(string text, Func<string, string> value)
    {
        var sb = new StringBuilder(text.Length + 16);
        int i = 0;
        while (i < text.Length)
        {
            int open = text.IndexOf('/', i);
            int close = open < 0 ? -1 : text.IndexOf('/', open + 1);
            if (close < 0)
            {
                sb.Append(text, i, text.Length - i);
                break;
            }
            sb.Append(text, i, open - i);
            string put = value(text[(open + 1)..close].Trim());
            if (put.Length > 0 && (sb.Length == 0 || EndsWithStop(sb))) put = char.ToUpperInvariant(put[0]) + put[1..];
            sb.Append(put);
            i = close + 1;
        }
        return sb.ToString();
    }

    /// <summary>
    /// Whether <paramref name="sb"/> ends with ". ", "! " or "? ".
    /// </summary>
    static bool EndsWithStop(StringBuilder sb) => sb.Length >= 2 && sb[^1] == ' ' && sb[^2] is '.' or '!' or '?';

    /// <summary>
    /// The text tokens (docs/game/dialogue.md "Tokens"): <c>/NAME/</c> pairs until none is left; COST, MYNAME, YOURNAME, TARGETFACTION and
    /// PLAYERFACTION are built in, any other name is the WORD_SWAPS record of that name (its lines chosen like a line's children, one of their texts;
    /// none: empty). A token at the start or after ". ", "! ", "? " is capitalised. With <paramref name="tokens"/>, each token's name, value and
    /// shown value (a word swap's line or a built-in name as the mods' text sources show it) are added to it in order, for <see cref="Fill"/>.
    /// </summary>
    string Expand(World world, Conversation c, DialogueNode? line, string text, CharacterId me, CharacterId other, int depth = 0,
        List<(string Token, string Value, string Shown)>? tokens = null, ShownDialogue? talk = null)
    {
        if (depth > 4 || text.IndexOf('/') < 0) return text;
        return Tokens(text, token =>
        {
            string value = Token(world, c, line, token, me, other, depth, tokens is not null, talk, out string? swapped);
            tokens?.Add((token, value, swapped ?? value));
            return value;
        });
    }

    /// <summary>
    /// One token's text: a built-in name's value (<see cref="BuiltIn"/>), else a line of the WORD_SWAPS record of that name, itself expanded. With
    /// <paramref name="showing"/>, a word swap's line or a built-in name as the mods' text sources show it goes in <paramref name="swapped"/>, and
    /// for a token the game does not know a mod's resolver's text (said as <paramref name="talk"/> tells; else, and for COST, null).
    /// </summary>
    string Token(World world, Conversation c, DialogueNode? line, string token, CharacterId me, CharacterId other, int depth, bool showing,
        ShownDialogue? talk, out string? swapped)
    {
        swapped = null;
        switch (token)
        {
            case "COST": return line?.Cost is { } cost ? cost.ToString("N0", CultureInfo.InvariantCulture) : "";
            case "MYNAME":
            case "YOURNAME":
            case "TARGETFACTION":
            case "PLAYERFACTION":
                return BuiltIn(world, token, me, other, showing, out swapped);
        }

        if (_dialogue.WordSwap(token) is not { } swap)
        {
            if (showing && talk is not null) swapped = DialogueTokens.Resolve(token, line?.StringId ?? "", talk);
            return "";
        }

        // The full line walk runs on the speaker's own dialogue state (FUN_140680130 :166, FUN_140684720 :71 -> FUN_14067fd80 :84 ->
        // FUN_14067a530 :168-220 into FUN_14067a0c0): T_ME and interjections resolve against `me`, and the walk target is the conversation's, or
        // `other` when that is `me`; retried once when the first walk finds nothing. The no-retarget flag keeps a RACENAME hit on another member
        // from handing the conversation to that member (#567).
        var walkTarget = c.Player.IsNone || c.Player == me ? other : c.Player;
        var swapTalk = SwapConversation(c, me, walkTarget);
        var picked = Pick(world, swapTalk, swap.Children, 0, walkTarget, retarget: false)
            ?? Pick(world, swapTalk, swap.Children, 0, walkTarget, retarget: false);
        if (picked is not { } p) return "";

        StampSwapUse(world, me, walkTarget, swap, p);
        string template = PickText(world, p.Speaker, p.Line);
        if (!showing) return Expand(world, swapTalk, p.Line, template, me, other, depth + 1);

        var inner = new List<(string Token, string Value, string Shown)>();
        string value = Expand(world, swapTalk, p.Line, template, me, other, depth + 1, inner, talk);
        swapped = ShownLine(p.Line, template, value, inner, talk);
        return value;
    }

    /// <summary>
    /// The dialogue state a word-swap walk runs on (<c>FUN_14067a530</c>): <paramref name="c"/> itself when <paramref name="me"/> is its owner with
    /// the same target, else a state owned by <paramref name="me"/> aimed at <paramref name="walkTarget"/> (as player choices and chained bubble
    /// lines expand on their speaker's own <c>Dialogue</c>, #2101).
    /// </summary>
    static Conversation SwapConversation(Conversation c, CharacterId me, CharacterId walkTarget) =>
        me == c.Npc && c.Player == walkTarget
            ? c
            : new Conversation { Npc = me, Player = walkTarget, Event = 0, DryRun = c.DryRun };

    /// <summary>
    /// Stamps a chosen word-swap line and its parents (the swap, the interjection nodes and any root the walk went through) used at this game hour
    /// (<c>FUN_140675630</c>).
    /// </summary>
    void StampSwapUse(World world, CharacterId me, CharacterId walkTarget, DialogueNode swap, Picked p)
    {
        int scope = ClanScope(world, Cold(world, me), Cold(world, walkTarget));
        double now = world.GameHours;
        StampUse(scope, p.Line.StringId, now);
        StampUse(scope, swap.StringId, now);
        foreach (var node in p.Through) StampUse(scope, node.StringId, now);
        if (p.Root is { } through) StampUse(scope, through.StringId, now);
    }

    /// <summary>
    /// A built-in name token's text: MYNAME the speaker's name, YOURNAME the other's ("you" without one), TARGETFACTION the other's faction ("you"
    /// without one), PLAYERFACTION the player faction's data name. With <paramref name="showing"/>, the name as the mods' text sources show it goes
    /// in <paramref name="swapped"/>; the returned text stays the game's, which decisions read.
    /// </summary>
    string BuiltIn(World world, string token, CharacterId me, CharacterId other, bool showing, out string? swapped)
    {
        swapped = null;
        switch (token)
        {
            case "MYNAME":
                if (showing) swapped = world.ShownName(me, ShownPlace.Dialogue);
                return NameOf(world, me);
            case "YOURNAME":
                if (Cold(world, other) is not { } you) return "you";
                if (showing) swapped = world.ShownName(you, ShownPlace.Dialogue);
                return you.Name;
            case "TARGETFACTION":
                if (Cold(world, other) is not { } o || !_data.Relations.Knows(o.Faction)) return "you";
                if (showing) swapped = World.ShownName(_data.FactionRecord(o.Faction));
                return _data.FactionRecord(o.Faction).Name;
            default:
                int player = world.Players.OfOrFirst(Cold(world, other)).Index;
                if (!_data.Relations.Knows(player)) return "";
                if (showing) swapped = World.ShownName(_data.FactionRecord(player));
                return _data.FactionRecord(player).Name;
        }
    }

    #endregion
}
