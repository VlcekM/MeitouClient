using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.Gameplay.Dialogue;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Dialogue;

/// <summary>
/// The dialogue system's recruiting: joining the player's squad, leaving one, slaves given, and in multiplayer whether what a reply pays for can
/// still be had when it is chosen.
/// </summary>
public sealed partial class DialogueSystem
{
    /// <summary>
    /// DA_JOIN_SQUAD_WITH_EDIT (3) / DA_JOIN_SQUAD_FAST (18) with the player character as the target (docs/game/dialogue.md "Recruiting"): the
    /// speaker leaves its squad and joins the player's active squad (<see cref="ActiveSquad"/>) as a player character; when that squad already holds
    /// CONSTANTS <c>max squad size</c> members, a new squad of the "blank squad" template takes it. At the faction's head cap (<c>max faction
    /// size</c>) the conversation ends with "It looks like your squad is a little full." and the line's remaining effects are skipped (false). DA 3
    /// then opens the character editor on the recruit (engine: the conversation ends for it). In multiplayer the recruit joins through the talker's
    /// player (<see cref="RecruiterSeat"/>) and into a squad they control (<see cref="RecruitSquad"/>).
    /// </summary>
    bool Recruit(World world, Conversation c, CharacterId me, bool withEditor)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(me, out int slot) || table.Cold(slot) is not { IsPlayer: false }
            || Cold(world, c.Player) is not { IsPlayer: true } tc)
        {
            return true;
        }
        var faction = world.Players.OfOrFirst(tc);
        if (FactionIsFull(world, faction))
        {
            world.Post(faction, "It looks like your squad is a little full.");
            c.Ended = true;
            return false;
        }
        var seat = RecruiterSeat(world, IsOpen(c) ? c.Seat : -1, faction, tc);
        if (!JoinPlayer(world, _data, slot, seat, tc)) return true;
        if (withEditor)
        {
            c.Ended = true;
            if (table.Cold(slot) is { } joined && seat.MayControl(joined.SquadId))
                _requests[seat.Id] = new DialogueRequest(++_requestId, DialogueRequestKind.RecruitEditor, me, me);
        }
        return true;
    }

    /// <summary>
    /// The seat whose player recruits through <paramref name="talker"/>: the one whose window the conversation is in (<paramref name="windowSeat"/>,
    /// -1 for none), else the first played seat of <paramref name="faction"/> that may control the talker's squad, else the faction's first seat.
    /// </summary>
    static PlayerSeat RecruiterSeat(World world, int windowSeat, PlayerFaction faction, CharacterCold talker)
    {
        if (world.Players.Seat(windowSeat) is { } open && open.Faction == faction) return open;

        foreach (var seat in world.Players.Seats)
        {
            if (seat.Faction == faction && ClanMembership.IsPlayed(world, seat) && seat.MayControl(talker.SquadId)) return seat;
        }

        return world.Players.SeatOrFirst(faction);
    }

    /// <summary>
    /// The first seat's active squad (<see cref="ActiveSquad(World, PlayerSeat)"/>).
    /// </summary>
    internal static Squad? ActiveSquad(World world) => ActiveSquad(world, world.Player.Seat);

    /// <summary>
    /// The seat's active squad (<c>FUN_1407f5520</c>): the cached one (<see cref="PlayerSeat.Squad"/>), else the squad of the first selected
    /// character, else the first squad of the seat's faction (the squad of the dead is skipped: the original takes the second squad when the first
    /// is it, <c>FUN_1407f4960</c>); null with none. The talker's squad is never a fallback.
    /// </summary>
    internal static Squad? ActiveSquad(World world, PlayerSeat seat)
    {
        if (world.Squads.Find(seat.Squad) is { } cached && seat.MayControl(cached.Id)) return cached;
        if (seat.Selection.Select(id => Cold(world, id)).FirstOrDefault(s => s is { IsPlayer: true } && seat.MayControl(s.SquadId)) is { } selected
            && world.Squads.Find(selected.SquadId) is { } selectedSquad)
        {
            return selectedSquad;
        }
        Squad? first = null;
        foreach (var squad in SquadManagement.LedSquads(world, seat.Faction))
        {
            if (seat.MayControl(squad.Id)) return squad;
            first ??= squad;
        }
        return first;
    }

    /// <summary>
    /// <c>FUN_1407ff8b0</c>: with the faction under its head cap, a recruit that overfills the active squad and the squad count at its cap make one
    /// extra, empty squad of the active squad's template at its position before the recruit is added (the recruit does not join it, so it stays
    /// empty, docs/game/dialogue.md "Recruiting").
    /// </summary>
    static void ExtraSquadAtTheCap(World world, PopulationData data, PlayerFaction faction, Squad active)
    {
        var limits = data.Bodies;
        int maxSquadSize = SquadManagement.SquadSizeCap(world, limits.MaxSquadSize);
        int maxSquads = SquadManagement.MaxSquadsCap(world, limits.MaxSquads);
        if (SquadManagement.CappedHeads(world, faction) >= SquadManagement.HeadCap(world, faction, limits.MaxFactionSize)
            || active.Members.Count + 1 <= maxSquadSize
            || SquadManagement.LedSquads(world, faction).Count < maxSquads)
        {
            return;
        }
        SquadManagement.NewSquad(world, faction, data.Db, active.Position, SquadManagement.FactionName(faction, data), active.TemplateId);
    }

    /// <summary>
    /// Why the debug menu's Recruit row cannot recruit the character (null when it can): it is already a player character, is dead, or the host's
    /// active squad is missing or full.
    /// </summary>
    public static string? RecruitRefusal(World world, PopulationData data, CharacterId id) => RecruitRefusal(world, data, id, world.Player.Seat);

    /// <summary>
    /// <see cref="RecruitRefusal(World, PopulationData, CharacterId)"/> for the active squad of <paramref name="seat"/>.
    /// </summary>
    internal static string? RecruitRefusal(World world, PopulationData data, CharacterId id, PlayerSeat seat)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(id, out int slot) || table.Cold(slot) is not { } cold) return "that character cannot be recruited";
        if (cold.IsPlayer) return $"{cold.Name} is already in your squad";
        if (!table.IsAlive(id)) return $"{cold.Name} is dead";
        if (ActiveSquad(world, seat) is not { } squad) return "you have no squad";
        if (squad.Members.Count >= SquadManagement.SquadSizeCap(world, data.Bodies.MaxSquadSize)) return "your squad is full";
        return null;
    }

    /// <summary>
    /// <see cref="JoinPlayer(World, PopulationData, int, PlayerSeat, CharacterCold?)"/> for the first seat, for callers outside the system (the debug
    /// menu's Recruit row).
    /// </summary>
    internal static bool JoinPlayer(World world, PopulationData data, int slot) => JoinPlayer(world, data, slot, world.Player.Seat);

    /// <summary>
    /// The character at <paramref name="slot"/> joins <see cref="RecruitSquad"/> of <paramref name="seat"/> as a player character of the seat's
    /// faction, or a new blank squad of the faction when that squad is full or one the seat's player may not control (Meitou: a recruit never lands
    /// where its recruiter cannot order it).
    /// </summary>
    internal static bool JoinPlayer(World world, PopulationData data, int slot, PlayerSeat seat, CharacterCold? talker = null)
    {
        var table = world.Characters;
        var faction = seat.Faction;
        if (RecruitSquad(world, data, seat, talker) is not { } squad) return false;

        ExtraSquadAtTheCap(world, data, faction, squad);
        if (squad.Members.Count >= SquadManagement.SquadSizeCap(world, data.Bodies.MaxSquadSize) || !seat.MayControl(squad.Id))
        {
            squad = SquadManagement.NewSquad(world, faction, data.Db, table.Next[slot].Position, SquadManagement.FactionName(faction, data));
        }

        Join(world, data, slot, squad, faction.Index);
        return true;
    }

    /// <summary>
    /// The squad a recruit of <paramref name="seat"/> joins: in multiplayer the squad of <paramref name="talker"/>, the player character who
    /// recruited, while it is one of the seat's faction with room that the seat's player may control (Meitou: each player gets the recruit in the
    /// squad they talked from); else the seat's active squad (<see cref="ActiveSquad(World, PlayerSeat)"/>, the original's rule).
    /// </summary>
    static Squad? RecruitSquad(World world, PopulationData data, PlayerSeat seat, CharacterCold? talker)
    {
        if (!world.IsMultiplayer || talker is not { IsPlayer: true }) return ActiveSquad(world, seat);

        if (world.Squads.Find(talker.SquadId) is { Independent: false } own && SquadManagement.Mine(seat.Faction, own)
            && own.Members.Count < SquadManagement.SquadSizeCap(world, data.Bodies.MaxSquadSize) && seat.MayControl(own.Id))
        {
            return own;
        }

        return ActiveSquad(world, seat);
    }

    /// <summary>
    /// The character at <paramref name="slot"/> leaves its squad and joins the player's squad <paramref name="squad"/> as a player character, as a
    /// recruit does: the player's faction, orders and class, no AI, jobs or uniform marks, written as a new member at the next save; it leads the
    /// squad when the squad has no leader. The caller has checked the squad and the caps.
    /// </summary>
    internal static void Join(World world, PopulationData data, int slot, Squad squad) => Join(world, data, slot, squad, world.Player.Faction);

    /// <summary>
    /// <see cref="Join(World, PopulationData, int, Squad)"/> into the human faction at <paramref name="faction"/>.
    /// </summary>
    internal static void Join(World world, PopulationData data, int slot, Squad squad, int faction)
    {
        var table = world.Characters;
        var me = table.IdOf(slot);
        var mc = table.Cold(slot)!;
        world.Events.Line(world, "recruit", $"{EventLog.Who(world, slot)} joins the player's squad");

        // The faction change empties its own goal lists (Character slot 20 FUN_1405cbac0 -> FUN_14050a9d0), so the engine duties those goals stand
        // for let it go; its order queue stays (nothing there empties it), the front planned again from its start.
        world.ReleaseDuties(slot);
        Player.PlayerOrders.Interrupt(mc);
        Leave(world, me, mc);
        mc.Faction = faction;
        world.GroundItems.OwnerMoved(mc);
        mc.RoadPreference = data.RoadPreferenceOf(mc.Faction);
        mc.SquadId = squad.Id;
        mc.Role = (int)SquadRole.Squad1;
        mc.IsPlayer = true;
        mc.NpcClass = FundamentalType.Adventurer;   // every player-faction character's class
        mc.Orders = Orders.PlayerDefaults;
        mc.Ai = null;
        mc.Fleeing = false;
        Crime.CrimeSystem.DropPending(world, slot, mc);
        mc.Jobs.Clear();   // an NPC's list, if any, does not carry over
        // a recruit's clothes are no longer a faction's uniform (dialogue.md "Recruiting")
        if (mc.Inventory is { } kit)
        {
            foreach (var piece in kit.All()) piece.Uniform = "";
        }
        mc.Save = null;   // written as a new member of the player's platoon; the save's old slot of it is removed
        mc.RunSpeed = SpeedMode.Free;   // the recruitment writes the mover's mode 2 (FUN_1407ff8b0, Verified)
        table.Next[slot].Mode = SpeedMode.Free;
        TaskStart.Stand(table, slot);
        squad.Members.Add(me);
        if (squad.Leader.IsNone) squad.Leader = me;
    }

    /// <summary>
    /// Takes <paramref name="me"/> out of its squad, passing the lead to a successor when it led it, and out of the save's platoon it was made from.
    /// </summary>
    internal static void Leave(World world, CharacterId me, CharacterCold mc)
    {
        world.Saved?.Leave(mc);
        if (world.Squads.Find(mc.SquadId) is not { } old) return;
        old.Members.Remove(me);
        if (old.Leader == me) old.Leader = SquadRegistry.Successor(old.Members, world.Characters);
    }

    /// <summary>
    /// <c>DA_GIVE_TARGET_MY_SLAVES</c> (24): the speaker squad's slaves get the target as their owner (<see cref="Kidnap.CaptiveSystem.GiveSlaves"/>).
    /// </summary>
    static void GiveSlaves(World world, CharacterCold mc, CharacterCold tc)
    {
        if (world.Squads.Find(mc.SquadId) is { } squad) Kidnap.CaptiveSystem.GiveSlaves(world, squad, tc);
    }

    /// <summary>
    /// Whether <paramref name="reply"/> of <paramref name="c"/> may still be chosen; otherwise the conversation ends, the talker's players are told
    /// why and nothing is paid (#3654). The original checks a reply only when it offers it (<see cref="Offer"/>): the game stands still while its one
    /// player reads. In multiplayer the game runs on, so the NPC can have been recruited or hired by another player or struck down, or the faction
    /// can have spent its money or filled up since. <b>Engine choice</b>: in multiplayer a reply that takes money or leads to a recruit or
    /// a hire has these checked again. In a single player's game nothing is checked here.
    /// </summary>
    bool StillOffered(World world, Conversation c, DialogueNode reply)
    {
        if (!world.IsMultiplayer) return true;

        bool hire = LeadsToHire(reply);
        if (!hire && !reply.TakesMoney) return true;
        if (!world.Characters.TryResolveNext(c.Npc, out int n) || world.Characters.Cold(n) is not { } npc) return true;

        var side = PlayerSide(world, c);
        string? refusal = null;
        if (!Talkable(world.Characters, n)) refusal = NothingToSay(world, npc);
        else if (hire && (Taken(world, npc, side, reply) || !StillHires(world, c, reply, npc)
            || c.Root is { } root && !StillHires(world, c, root, npc)))
        {
            refusal = !npc.IsPlayer && FactionIsFull(world, side)
                ? "It looks like your squad is a little full."
                : NothingToSay(world, npc);
        }
        else if (!StillHolds(world, c, reply, npc, DialogueConditions.PlayerMoney)) refusal = Loc.Tr("You can't afford that.");

        if (refusal is null) return true;

        world.PostAbout(Cold(world, c.Player), refusal);
        world.DialogueLines.Line(world, "reply", $"{EventLog.Who(world, c.Player)} to {EventLog.Who(world, c.Npc)}: no longer to be had "
            + $"(line {DialogueLog.Node(reply)})");
        c.Ended = true;
        return false;
    }

    /// <summary>
    /// Whether <paramref name="npc"/> is a player character by now, or works under a contract for a human faction: one other than
    /// <paramref name="side"/>, or this one when <paramref name="reply"/> pays for the very contract already running, which starting it again would
    /// not lengthen (<see cref="Blackboard.StartContract(AiPackage, double, double, IPackageRules?, CharacterId?, bool, bool)"/>).
    /// </summary>
    static bool Taken(World world, CharacterCold npc, PlayerFaction side, DialogueNode reply)
    {
        if (npc.IsPlayer) return true;
        if (PlayerRoster.ContractEmployer(world, npc) is not { IsPlayer: true } hirer) return false;
        if (hirer.Faction != side.Index) return true;

        string? running = world.Squads.Find(npc.SquadId)?.Ai?.Contract?.Id;
        return reply.TakesMoney && LeadsTo(reply, n => n.AiContract is { } contract && contract.Package == running, []);
    }

    /// <summary>
    /// Whether the conditions of <paramref name="node"/> on hiring the NPC still hold (<see cref="StillHolds"/>).
    /// </summary>
    bool StillHires(World world, Conversation c, DialogueNode node, CharacterCold npc) =>
        StillHolds(world, c, node, npc, DialogueConditions.IsRecruitable, DialogueConditions.HasAiContract);

    /// <summary>
    /// Whether the conditions of <paramref name="node"/> with one of <paramref name="codes"/> hold, the NPC of <paramref name="c"/> as the speaker.
    /// </summary>
    bool StillHolds(World world, Conversation c, DialogueNode node, CharacterCold npc, params ReadOnlySpan<int> codes)
    {
        foreach (var condition in node.Conditions)
        {
            if (codes.Contains(condition.Condition) && !Condition(world, c, condition, c.Npc, npc, c.Player)) return false;
        }

        return true;
    }

    /// <summary>
    /// Whether <paramref name="reply"/> or a line under it makes the NPC join the player or starts an AI contract (<see cref="LeadsTo"/>).
    /// </summary>
    static bool LeadsToHire(DialogueNode reply) => LeadsTo(reply, static n => n.AiContract is not null
        || n.Effects.Any(e => e.Action is DialogueActions.JoinSquadWithEdit or DialogueActions.JoinSquadFast), []);

    /// <summary>
    /// Whether <paramref name="faction"/> holds as many characters as it may (<see cref="SquadManagement.HeadCap"/>).
    /// </summary>
    bool FactionIsFull(World world, PlayerFaction faction) =>
        SquadManagement.CappedHeads(world, faction) >= SquadManagement.HeadCap(world, faction, _data.Bodies.MaxFactionSize);

    /// <summary>
    /// The notice of a talk that opens no conversation with <paramref name="npc"/>.
    /// </summary>
    static string NothingToSay(World world, CharacterCold npc) => 
        Loc.Tr("{1} has nothing to say.", world.ShownName(npc, ShownPlace.Notice));

    /// <summary>
    /// The end of the talk of <paramref name="talker"/>, who waited while <paramref name="npc"/> was in another player's window and finds it a player
    /// character by now (<see cref="PlayerTalks"/>).
    /// </summary>
    internal static void TellJoined(World world, CharacterCold talker, CharacterCold npc) => world.PostAbout(talker, NothingToSay(world, npc));
}
