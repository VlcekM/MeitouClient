using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Ai;

/// <summary>
/// 215 Mission formation under a war package (<c>Task_TravelToMissionTarget_ArmyFormation</c>, update <c>FUN_140349e70</c>, <b>Verified</b>;
/// docs/game/factions-squads-towns.md "Campaigns"): where a campaign platoon's member walks and at what pace. Pure reads of the platoons, the
/// campaign and the last tick's characters, which only serial steps write, so the parallel think may ask it.
/// </summary>
static class MissionFormation
{
    #region Destination

    /// <summary>
    /// Whether 215 aims by the war classes' rules: the running package is a war package (19, 20, 32) of a campaign's platoon.
    /// </summary>
    internal static bool Runs(Blackboard board, Platoon? platoon) =>
        platoon?.Campaign is not null && board.CurrentClass is PackageClass.WarBase or PackageClass.WarAssault or PackageClass.WarAssaultCannibal;

    /// <summary>
    /// 215's destination (the package target <c>FUN_140796120</c> as a position, <c>FUN_14079d390</c>): the campaign target's point
    /// (<see cref="Blackboard.WarPoint"/>) while the package aims at it; the copied lead platoon's place (Platoon <c>+0x48</c>,
    /// <see cref="Platoon.Position"/>, written by the serial step one update before) while that platoon is in the world; else the campaign's
    /// stored point (<see cref="Fallback"/>). Null: nowhere to go.
    /// </summary>
    internal static Vector2? Destination(World world, Platoon platoon, Blackboard board)
    {
        if (board.WarLead < 0) return board.WarPoint;
        if (world.Platoons.Find(board.WarLead) is { } lead) return lead.Position;

        return Fallback(world, platoon, board);
    }

    /// <summary>
    /// The point beside an unresolved lead (campaign slot 21 <c>FUN_1409d5990</c>, <b>Verified</b>), which resolves the campaign's current lead,
    /// not the package's copy: none, the asking platoon's own place (it stands); the asker itself, the campaign target's point
    /// (<c>FUN_1409b65d0</c>); another, its point on the lead's trail (<see cref="PopulationSystem.TrailAim"/>), the asker's own place without a trail.
    /// </summary>
    static Vector2? Fallback(World world, Platoon platoon, Blackboard board)
    {
        if (platoon.Campaign is not { } campaign || world.Platoons.Find(campaign.Leader) is null) return platoon.Position;
        if (campaign.Leader == platoon.Id) return board.WarPoint;

        return PopulationSystem.TrailAim(campaign, platoon.Id) ?? platoon.Position;
    }

    #endregion

    #region Pace

    /// <summary>
    /// The campaign leader keeps its loaded speed while every intact platoon is within this of its platoon (slot 15 <c>FUN_1409c3910</c>,
    /// <b>Verified</b>), else it stops within <see cref="WaitNearTarget"/> of its destination, else walks.
    /// </summary>
    const float ColumnRange = 6000, WaitNearTarget = 8294.4f;

    /// <summary>
    /// Another member jogs while this far or more from its destination; nearer it goes straight at the campaign leader's speed (<b>Verified</b>).
    /// </summary>
    const float JogBeyond = 100;

    /// <summary>
    /// 215's pace for the member at <paramref name="slot"/>, <paramref name="distance"/> from its destination: its movement mode, a cap on its speed
    /// (null: none), and whether it stands instead (the campaign leader waiting for the column near its target).
    /// </summary>
    internal static (byte Mode, float? Cap, bool Stands) Pace(World world, int slot, Platoon platoon, Blackboard board, float distance)
    {
        var campaign = platoon.Campaign!;
        if (LeaderOf(world, campaign) is not { } head) return (SpeedMode.Run, null, false);
        if (head == slot) return LeaderPace(world, platoon, board, distance);
        if (distance >= JogBeyond) return (SpeedMode.Run, null, false);

        var v = world.Characters.Previous[head].Velocity;
        float near = distance < PopulationSystem.CampaignPaceDistance ? PopulationSystem.CampaignPaceFactor : 1;
        float cap = new Vector2(v.X, v.Z).Length() * near;
        return (world.Characters.Previous[head].Mode, cap, false);
    }

    /// <summary>
    /// The campaign leader's pace: its campaign's <c>travel speed loaded</c> while the column holds together, else a stand within
    /// <see cref="WaitNearTarget"/> of its destination, else a walk.
    /// </summary>
    static (byte Mode, float? Cap, bool Stands) LeaderPace(World world, Platoon platoon, Blackboard board, float distance)
    {
        if (ColumnTogether(world, platoon)) return (LoadedMode(board.WarSpeed), null, false);

        return distance <= WaitNearTarget ? (SpeedMode.Walk, null, true) : (SpeedMode.Walk, null, false);
    }

    /// <summary>
    /// Whether every other intact platoon of the campaign is within <see cref="ColumnRange"/> of the leader platoon (<c>FUN_1409c3910</c>,
    /// <b>Verified</b>): the intact flag as the serial campaign step last stored it (<see cref="Platoon.IntactFlag"/>; a dead platoon is not intact),
    /// and a loaded platoon whose members are all down does not count (<see cref="AllDown"/>). The original also skips an off-screen platoon not on
    /// job 5 / 6, but an off-screen campaign platoon's job is the campaign's (slot 12), always 5 or 6, so none is skipped for it.
    /// </summary>
    static bool ColumnTogether(World world, Platoon lead)
    {
        foreach (int id in lead.Campaign!.Platoons)
        {
            if (id == lead.Id || world.Platoons.Find(id) is not { } other || other.Dead || !other.IntactFlag || AllDown(world, other)) continue;
            if (Vector2.Distance(other.Position, lead.Position) > ColumnRange) return false;
        }

        return true;
    }

    /// <summary>
    /// Platoon vfunc 0x30 (<c>FUN_140998b00</c>, <b>Verified</b>): loaded with members, every one of them down (<see cref="CharacterFacts.Down"/>,
    /// Character vfunc 0x30); false off screen or with none.
    /// </summary>
    static bool AllDown(World world, Platoon platoon)
    {
        if (platoon.State != PlatoonState.Loaded || world.Squads.Find(platoon.SquadId) is not { } squad) return false;

        var table = world.Characters;
        bool any = false;
        foreach (var m in squad.Members)
        {
            if (!table.TryResolveNext(m, out int s) || table.Cold(s) is not { } cold) continue;
            if (!CharacterFacts.Down(cold)) return false;

            any = true;
        }

        return any;
    }

    /// <summary>
    /// The slot of the campaign's leader character (slot 5 <c>FUN_140285820</c>, <b>Verified</b>): the effective leader of the lead platoon's
    /// squad (<c>FUN_140792b90</c>, <see cref="PopulationSystem.ActingLeaderOf"/>), so the member standing in while its leader is down; null
    /// without one in the world.
    /// </summary>
    internal static int? LeaderOf(World world, CampaignInstance campaign)
    {
        if (world.Platoons.Find(campaign.Leader) is not { SquadId: >= 0 } lead || world.Squads.Find(lead.SquadId) is not { } squad) return null;

        return world.Characters.TryResolveNext(PopulationSystem.ActingLeaderOf(world, squad), out int s) ? s : null;
    }

    /// <summary>
    /// The one way to ask whether a character leads a war campaign (<c>Character::isLeadingAWarCampaign</c>, <c>FUN_1409c4b10</c>, <b>Verified</b>
    /// in the decompile): the campaign of its platoon (the war manager's record of the platoon) has the character as its leader (slot 5
    /// <c>FUN_140285820</c>, <see cref="LeaderOf"/>), so the one standing in for a leader who is down counts and the leader does not. The original
    /// also asks that the character be its own squad's effective leader (<c>Character::getSquadLeader</c>, <c>FUN_140793210</c>, the same search
    /// as <c>FUN_140792b90</c>), which holds whenever the campaign's test does. 215's finished test (<c>FUN_140349de0</c>, #1702) asks the same
    /// campaign-leader question inline and shares it, so the stand-in ends its 215 while its 129 still waits for the stored leader to be up (state
    /// 101). Also read by the bounty panel's status line and the off-screen exemption (<see cref="MedicalClock.Immune"/>).
    /// </summary>
    internal static bool LeadsCampaign(World world, int slot) => CampaignLedBy(world, slot) is not null;

    /// <summary>
    /// The campaign the character in <paramref name="slot"/> leads (<see cref="LeadsCampaign"/>; null: none). Only a member of the lead platoon can
    /// be its leader, so the others stop before the leader's search.
    /// </summary>
    internal static CampaignInstance? CampaignLedBy(World world, int slot)
    {
        if (world.Characters.Cold(slot) is not { } cold) return null;
        if ((cold.Ai?.Squad ?? world.Squads.Find(cold.SquadId)) is not { PlatoonId: >= 0 } squad) return null;
        if (world.Platoons.Find(squad.PlatoonId) is not { Campaign: { } campaign } || campaign.Leader != squad.PlatoonId) return null;

        return LeaderOf(world, campaign) == slot ? campaign : null;
    }

    /// <summary>
    /// The campaign leader's <c>travel speed loaded</c> as a movement mode (<b>Verified</b>: WALK the default walk, JOG 55, RUN and GROUPED
    /// uncapped). NO_SPEED_CHANGE leaves the speed the same update just gave every member, the leader too: the jog of one
    /// <see cref="JogBeyond"/> or more from its destination (<b>Verified</b> by disassembly of <c>FUN_140349e70</c> and the mode setter
    /// <c>FUN_140665150</c>, which writes nothing for 4). Nearer the original gives it its own current speed;
    /// not modelled: its 215 ends at a gated town within 250 of the point, at another within 0.4 of the radius.
    /// </summary>
    internal static byte LoadedMode(MoveSpeed speed) => speed switch
    {
        MoveSpeed.Walk => SpeedMode.Walk,
        MoveSpeed.Run or MoveSpeed.Grouped => SpeedMode.Free,
        _ => SpeedMode.Run,
    };

    #endregion
}
