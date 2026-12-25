using Meitou.Data.Gameplay;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Factions;

/// <summary>
/// Manages first-class N-to-N wars (<see cref="ActiveWar"/>), war proposals, bloc and separate peace offers, and mid-war reinforcements. Projects
/// every active war's cross-side pairs into <see cref="FactionRelations.Treaties"/> as <see cref="FactionTreaty.War"/> so hot-path combat,
/// <see cref="ClanShield"/>, and aggro checks stay O(1).
/// </summary>
public sealed class WarRegistry
{
    #region Constants & Fields

    /// <summary>
    /// How long war proposals, peace offers, and reinforcement requests stay open, in simulation seconds.
    /// </summary>
    public const float OfferLifeSeconds = 300f;

    /// <summary>
    /// Active N-to-N wars in creation order.
    /// </summary>
    readonly List<ActiveWar> _wars = [];

    /// <summary>
    /// Pending war proposals under <c>MutualWar</c> (runtime-only).
    /// </summary>
    readonly List<WarProposal> _proposals = [];

    /// <summary>
    /// Pending bloc and separate peace offers (runtime-only).
    /// </summary>
    readonly List<WarPeaceOffer> _peaceOffers = [];

    /// <summary>
    /// Pending mid-war reinforcement requests (runtime-only).
    /// </summary>
    readonly List<WarJoinRequest> _joinRequests = [];

    /// <summary>
    /// Next war identifier to assign.
    /// </summary>
    int _nextWarId = 1;

    /// <summary>
    /// Next proposal identifier to assign.
    /// </summary>
    int _nextProposalId = 1;

    /// <summary>
    /// Active wars in creation order.
    /// </summary>
    public IReadOnlyList<ActiveWar> All => _wars;

    /// <summary>
    /// Pending war proposals.
    /// </summary>
    public IReadOnlyList<WarProposal> Proposals => _proposals;

    /// <summary>
    /// Pending peace offers.
    /// </summary>
    public IReadOnlyList<WarPeaceOffer> PeaceOffers => _peaceOffers;

    /// <summary>
    /// Pending mid-war join requests.
    /// </summary>
    public IReadOnlyList<WarJoinRequest> JoinRequests => _joinRequests;

    /// <summary>
    /// Monotonic version bumped whenever wars change (used for snapshot caching).
    /// </summary>
    public int Version { get; private set; }

    #endregion

    #region Queries & Default Belligerents

    /// <summary>
    /// Finds the active war with <paramref name="id"/>, or null when none exists.
    /// </summary>
    public ActiveWar? Find(int id)
    {
        for (int i = 0; i < _wars.Count; i++)
        {
            if (_wars[i].Id == id) return _wars[i];
        }

        return null;
    }

    /// <summary>
    /// Finds an active war where <paramref name="a"/> and <paramref name="b"/> are on opposite sides, or null when none exists.
    /// </summary>
    public ActiveWar? FindBetween(int a, int b)
    {
        for (int i = 0; i < _wars.Count; i++)
        {
            if (_wars[i].Opposes(a, b)) return _wars[i];
        }

        return null;
    }

    /// <summary>
    /// Computes the default attacker and defender belligerent rosters when <paramref name="attacker"/> declares war on <paramref name="defender"/>:
    /// brings in all permanent allies and coalition mates of each side by default, leaving factions allied to both sides out so neither side pulls
    /// in a mutual ally against its will.
    /// </summary>
    public static (List<int> SideA, List<int> SideB) ComputeDefaultBelligerents(int attacker, int defender, IEnumerable<int> activeFactions,
        Func<int, int, bool> isTacticalAlly)
    {
        var sideA = new List<int> { attacker };
        var sideB = new List<int> { defender };

        foreach (int f in activeFactions)
        {
            if (f == attacker || f == defender) continue;

            bool allyA = isTacticalAlly(attacker, f);
            bool allyB = isTacticalAlly(defender, f);
            if (allyA && !allyB) sideA.Add(f);
            else if (allyB && !allyA) sideB.Add(f);
        }

        return (sideA, sideB);
    }

    /// <summary>
    /// Builds public snapshots of all active wars.
    /// </summary>
    public ActiveWarView[] PublicViews()
    {
        if (_wars.Count == 0) return [];

        var views = new ActiveWarView[_wars.Count];
        for (int i = 0; i < _wars.Count; i++)
        {
            var w = _wars[i];
            WarCasualty[] casualties = w.Casualties.Count == 0
                ? []
                : [.. w.Casualties.Select(kv => new WarCasualty(kv.Key, kv.Value))];
            views[i] = new(w.Id, w.Name, [.. w.SideA], [.. w.SideB], w.LeaderA, w.LeaderB, w.StartedHours, casualties);
        }

        return views;
    }

    /// <summary>
    /// Pending war proposals involving <paramref name="faction"/> that have not expired at <paramref name="tick"/>, returning a shared empty array
    /// when none exist.
    /// </summary>
    internal IReadOnlyList<WarProposalView> ProposalsForReadOnly(int faction, long tick) =>
        _proposals.Count == 0 ? [] : ProposalsFor(faction, tick);

    /// <summary>
    /// Pending war peace offers relevant to <paramref name="faction"/> that have not expired at <paramref name="tick"/>, returning a shared empty
    /// array when none exist.
    /// </summary>
    internal IReadOnlyList<WarPeaceOfferView> PeaceOffersForReadOnly(int faction, long tick) =>
        _peaceOffers.Count == 0 ? [] : PeaceOffersFor(faction, tick);

    /// <summary>
    /// Pending mid-war reinforcement requests relevant to <paramref name="faction"/> that have not expired at <paramref name="tick"/>, returning a
    /// shared empty array when none exist.
    /// </summary>
    internal IReadOnlyList<WarJoinRequestView> JoinRequestsForReadOnly(int faction, long tick) =>
        _joinRequests.Count == 0 ? [] : JoinRequestsFor(faction, tick);

    /// <summary>
    /// Pending war proposals involving <paramref name="faction"/> that have not expired at <paramref name="tick"/>.
    /// </summary>
    public List<WarProposalView> ProposalsFor(int faction, long tick)
    {
        var list = new List<WarProposalView>();
        for (int i = 0; i < _proposals.Count; i++)
        {
            var p = _proposals[i];
            if (p.Expires > tick && (p.SideA.Contains(faction) || p.SideB.Contains(faction)))
                list.Add(new(p.Id, p.ProposerFaction, p.TargetFaction, [.. p.SideA], [.. p.SideB], p.Expires));
        }

        return list;
    }

    /// <summary>
    /// Pending war peace offers relevant to <paramref name="faction"/> that have not expired at <paramref name="tick"/>.
    /// </summary>
    public List<WarPeaceOfferView> PeaceOffersFor(int faction, long tick)
    {
        var list = new List<WarPeaceOfferView>();
        for (int i = 0; i < _peaceOffers.Count; i++)
        {
            var o = _peaceOffers[i];
            if (o.Expires <= tick) continue;
            if (Find(o.WarId) is not { } war || !war.Involves(faction)) continue;

            list.Add(new(o.WarId, o.FromFaction, o.Separate, o.Expires));
        }

        return list;
    }

    /// <summary>
    /// Pending mid-war reinforcement requests relevant to <paramref name="faction"/> that have not expired at <paramref name="tick"/>.
    /// </summary>
    public List<WarJoinRequestView> JoinRequestsFor(int faction, long tick)
    {
        var list = new List<WarJoinRequestView>();
        for (int i = 0; i < _joinRequests.Count; i++)
        {
            var r = _joinRequests[i];
            if (r.Expires <= tick) continue;
            if (Find(r.WarId) is not { } war) continue;

            if (r.Faction == faction || war.LeaderA == faction || war.LeaderB == faction)
                list.Add(new(r.WarId, r.Faction, r.JoinSideB, r.ApprovedA, r.ApprovedB, r.Expires));
        }

        return list;
    }

    #endregion

    #region Tick, Casualties & Commands

    /// <summary>
    /// Expires lapsed proposals, peace offers, and join requests; prunes dissolved factions from active wars and resyncs treaties if needed.
    /// </summary>
    internal void Step(World world, PopulationData data)
    {
        long tick = world.Tick;
        bool mutual = world.Players.MutualWar;
        for (int i = _proposals.Count - 1; i >= 0; i--)
        {
            var p = _proposals[i];
            if (p.Expires <= tick || !mutual || !IsActiveFaction(world, p.ProposerFaction) || !IsActiveFaction(world, p.TargetFaction))
                _proposals.RemoveAt(i);
        }

        for (int i = _peaceOffers.Count - 1; i >= 0; i--)
        {
            var o = _peaceOffers[i];
            if (o.Expires <= tick || Find(o.WarId) is not { } w || !w.Involves(o.FromFaction)) _peaceOffers.RemoveAt(i);
        }

        for (int i = _joinRequests.Count - 1; i >= 0; i--)
        {
            var r = _joinRequests[i];
            if (r.Expires <= tick || Find(r.WarId) is null || !IsActiveFaction(world, r.Faction)) _joinRequests.RemoveAt(i);
        }

        bool changed = false;
        for (int i = _wars.Count - 1; i >= 0; i--)
        {
            var w = _wars[i];
            bool removedA = RemoveInactive(world, w.SideA);
            bool removedB = RemoveInactive(world, w.SideB);
            if (removedA || removedB) changed = true;

            if (w.SideA.Count == 0 || w.SideB.Count == 0)
            {
                _wars.RemoveAt(i);
                changed = true;
                continue;
            }

            if (removedA || removedB)
            {
                foreach (int key in w.Casualties.Keys.ToList())
                {
                    if (!IsActiveFaction(world, key)) w.Casualties.Remove(key);
                }
            }

            if (!w.SideA.Contains(w.LeaderA)) w.LeaderA = w.SideA[0];
            if (!w.SideB.Contains(w.LeaderB)) w.LeaderB = w.SideB[0];
        }

        if (changed) CommitAndSync(world, data);
    }

    /// <summary>
    /// Removes dissolved or inactive factions from <paramref name="side"/> without allocating a predicate closure.
    /// </summary>
    static bool RemoveInactive(World world, List<int> side)
    {
        bool removed = false;
        for (int i = side.Count - 1; i >= 0; i--)
        {
            if (IsActiveFaction(world, side[i])) continue;

            side.RemoveAt(i);
            removed = true;
        }

        return removed;
    }

    /// <summary>
    /// Records one casualty (knock-out or death) suffered by <paramref name="victimFaction"/> when struck by <paramref name="attackerFaction"/> in
    /// any active war opposing them.
    /// </summary>
    internal void RecordCasualty(World world, int attackerFaction, int victimFaction)
    {
        if (_wars.Count == 0 || attackerFaction == victimFaction) return;

        bool bumped = false;
        for (int i = 0; i < _wars.Count; i++)
        {
            var war = _wars[i];
            if (!war.Opposes(attackerFaction, victimFaction)) continue;

            war.Casualties[victimFaction] = war.Casualties.GetValueOrDefault(victimFaction) + 1;
            bumped = true;
        }

        if (bumped) Version++;
    }

    /// <summary>
    /// Applies a <see cref="WarBlocCommand"/> from its seat.
    /// </summary>
    internal void Apply(World world, PopulationData data, WarBlocCommand command)
    {
        if (world.Players.Mode != PlayerMode.FreeClans)
        {
            world.Post(command, Loc.Tr("N-to-N wars require the free clans mode."));
            return;
        }

        if (world.Players.SeatOf(command) is not { Faction: { Exists: true, Dissolved: false } own } seat) return;

        bool needsLeader = command is WarDeclareBlocCommand or WarRespondProposalCommand or WarWithdrawProposalCommand
            or WarRequestJoinCommand or WarRespondJoinCommand;
        if (needsLeader && !Leadership.Leads(seat))
        {
            world.Post(command, Leadership.WarRefusal());
            return;
        }

        switch (command)
        {
            case WarDeclareBlocCommand declare:
                DeclareBloc(world, data, own, declare.TargetFaction, declare.IncludeAllies);
                break;
            case WarRespondProposalCommand respond:
                RespondProposal(world, data, own, respond.ProposalId, respond.Accept);
                break;
            case WarWithdrawProposalCommand withdraw:
                WithdrawProposal(world, data, own, withdraw.ProposalId);
                break;
            case WarRequestJoinCommand join:
                RequestJoin(world, data, own, join.WarId, join.JoinSideB);
                break;
            case WarRespondJoinCommand respondJoin:
                RespondJoin(world, data, own, respondJoin.WarId, respondJoin.Faction, respondJoin.Approve);
                break;
            case WarOfferPeaceCommand peace:
                OfferPeace(world, data, own, peace.WarId, peace.Separate);
                break;
            case WarRespondPeaceCommand respondPeace:
                RespondPeace(world, data, own, respondPeace.WarId, respondPeace.FromFaction, respondPeace.Accept);
                break;
        }
    }

    #endregion

    #region Declaration & Proposals

    /// <summary>
    /// Starts or proposes a war between <paramref name="own"/> and <paramref name="targetFaction"/>, pulling in allies and coalition mates when
    /// <paramref name="includeAllies"/> is true.
    /// </summary>
    internal void DeclareBloc(World world, PopulationData data, PlayerFaction own, int targetFaction, bool includeAllies, bool automatic = false)
    {
        if (world.Players.Of(targetFaction) is not { Exists: true, Dissolved: false } target || target == own)
        {
            if (!automatic) world.Post(own, Loc.Tr("There is no such player faction."));
            return;
        }

        if (data.Relations.IsCoalitionMate(own.Index, target.Index))
        {
            if (!automatic) world.Post(own, Loc.Tr("Leave your coalition before declaring war on a coalition mate."));
            return;
        }

        if (data.Relations.Treaty(own.Index, target.Index) == FactionTreaty.War)
        {
            if (!automatic) world.Post(own, Loc.Tr("You are already at war with {1}.", Label(data, target)));
            return;
        }

        if (world.Offline.WarBlocked(target.Index))
        {
            if (!automatic) world.Post(own, Loc.Tr("{1} is offline.", Label(data, target)));
            return;
        }

        List<int> sideA;
        List<int> sideB;
        if (includeAllies)
        {
            var active = ActiveFactions(world);
            (sideA, sideB) = ComputeDefaultBelligerents(own.Index, target.Index, active, data.Relations.IsTacticalAlly);
            sideB.RemoveAll(f => f != target.Index && world.Offline.WarBlocked(f));
        }
        else
        {
            sideA = [own.Index];
            sideB = [target.Index];
        }

        if (world.Players.MutualWar)
        {
            ProposeWar(world, data, own, target, sideA, sideB);
            return;
        }

        StartWar(world, data, sideA, sideB, own.Index, target.Index);
    }

    /// <summary>
    /// Creates a <see cref="WarProposal"/> under <c>MutualWar</c>, or starts the war immediately if an opposing proposal already exists.
    /// </summary>
    void ProposeWar(World world, PopulationData data, PlayerFaction own, PlayerFaction target, List<int> sideA, List<int> sideB)
    {
        var reverse = _proposals.Find(p => p.ProposerFaction == target.Index && p.TargetFaction == own.Index && p.Expires > world.Tick);
        if (reverse is not null)
        {
            _proposals.Remove(reverse);
            StartWar(world, data, reverse.SideA, reverse.SideB, reverse.ProposerFaction, reverse.TargetFaction);
            return;
        }

        _proposals.RemoveAll(p => p.ProposerFaction == own.Index && p.TargetFaction == target.Index);
        var proposal = new WarProposal
        {
            Id = _nextProposalId++,
            ProposerFaction = own.Index,
            TargetFaction = target.Index,
            Expires = Expiry(world),
        };
        proposal.SideA.AddRange(sideA);
        proposal.SideB.AddRange(sideB);
        _proposals.Add(proposal);

        string msgA = Loc.Tr("Proposed war against {1} ({2} vs {3} factions). Starts when they accept.",
            Label(data, target), sideA.Count, sideB.Count);
        string msgB = Loc.Tr("{1} proposed war ({2} vs {3} factions). Accept or decline on the Faction tab.",
            Label(data, own), sideA.Count, sideB.Count);
        PostList(world, sideA, msgA);
        PostList(world, sideB, msgB);
    }

    /// <summary>
    /// Handles acceptance or decline of a pending <see cref="WarProposal"/>.
    /// </summary>
    void RespondProposal(World world, PopulationData data, PlayerFaction own, int proposalId, bool accept)
    {
        var proposal = _proposals.Find(p => p.Id == proposalId && p.Expires > world.Tick);
        if (proposal is null)
        {
            world.Post(own, Loc.Tr("That war proposal has expired."));
            return;
        }

        bool onA = proposal.SideA.Contains(own.Index);
        bool onB = proposal.SideB.Contains(own.Index);
        if (!onA && !onB) return;

        if (!accept)
        {
            if (own.Index == proposal.TargetFaction || own.Index == proposal.ProposerFaction)
            {
                _proposals.Remove(proposal);
                string declined = Loc.Tr("{1} declined the war proposal.", Label(data, own));
                PostList(world, proposal.SideA, declined);
                PostList(world, proposal.SideB, declined);
                return;
            }

            // A non-leader ally opts out cleanly from this war proposal.
            proposal.SideA.Remove(own.Index);
            proposal.SideB.Remove(own.Index);
            world.Post(own, Loc.Tr("Opted out of the proposed war."));
            return;
        }

        if (own.Index != proposal.TargetFaction)
        {
            world.Post(own, Loc.Tr("Waiting for the defending war leader to accept."));
            return;
        }

        _proposals.Remove(proposal);
        StartWar(world, data, proposal.SideA, proposal.SideB, proposal.ProposerFaction, proposal.TargetFaction);
    }

    /// <summary>
    /// Withdraws a pending <see cref="WarProposal"/> (proposer only).
    /// </summary>
    void WithdrawProposal(World world, PopulationData data, PlayerFaction own, int proposalId)
    {
        var proposal = _proposals.Find(p => p.Id == proposalId && p.ProposerFaction == own.Index);
        if (proposal is null) return;

        _proposals.Remove(proposal);
        string msg = Loc.Tr("{1} withdrew its war proposal.", Label(data, own));
        PostList(world, proposal.SideA, msg);
        PostList(world, proposal.SideB, msg);
    }

    /// <summary>
    /// Creates an <see cref="ActiveWar"/> atomically, syncs all cross-side war edges into <see cref="FactionRelations"/>, and announces globally.
    /// </summary>
    internal ActiveWar StartWar(World world, PopulationData data, List<int> sideA, List<int> sideB, int leaderA, int leaderB)
    {
        string nameA = BlocLabel(world, data, leaderA, sideA.Count);
        string nameB = BlocLabel(world, data, leaderB, sideB.Count);
        var war = new ActiveWar
        {
            Id = _nextWarId++,
            Name = Loc.Tr("{1} vs {2}", nameA, nameB),
            LeaderA = leaderA,
            LeaderB = leaderB,
            StartedHours = world.GameHours,
        };
        war.SideA.AddRange(sideA);
        war.SideB.AddRange(sideB);
        _wars.Add(war);

        // Clear obsolete 1v1 peace/war offers between newly warring pairs.
        for (int a = 0; a < sideA.Count; a++)
        {
            for (int b = 0; b < sideB.Count; b++) world.Players.Peace.RemoveBetween(sideA[a], sideB[b]);
        }

        CommitAndSync(world, data);
        string announcement = sideA.Count == 1 && sideB.Count == 1
            ? Loc.Tr("{1} and {2} are now at war.", nameA, nameB)
            : Loc.Tr("War has broken out: {1} ({2} factions) vs {3} ({4} factions)!", nameA, sideA.Count, nameB, sideB.Count);
        world.Announce(announcement);
        return war;
    }

    #endregion

    #region Reinforcements & Peace

    /// <summary>
    /// Requests to join <paramref name="warId"/> on Side A or Side B.
    /// </summary>
    void RequestJoin(World world, PopulationData data, PlayerFaction own, int warId, bool joinSideB)
    {
        var war = Find(warId);
        if (war is null || war.Involves(own.Index)) return;

        var allies = joinSideB ? war.SideB : war.SideA;
        var enemies = joinSideB ? war.SideA : war.SideB;

        // Cannot join a side containing a war enemy, or fight a coalition mate.
        for (int i = 0; i < allies.Count; i++)
        {
            if (data.Relations.Treaty(own.Index, allies[i]) == FactionTreaty.War)
            {
                world.Post(own, Loc.Tr("Cannot join a side containing a faction you are at war with."));
                return;
            }
        }

        for (int i = 0; i < enemies.Count; i++)
        {
            if (data.Relations.IsCoalitionMate(own.Index, enemies[i]))
            {
                world.Post(own, Loc.Tr("Leave your coalition before joining a war against a coalition mate."));
                return;
            }
        }

        bool gated = world.Players.MutualWar && !(world.Settings.Server?.WarOpenReinforcements ?? false);
        if (!gated)
        {
            AddReinforcement(world, data, war, own, joinSideB);
            return;
        }

        _joinRequests.RemoveAll(r => r.WarId == warId && r.Faction == own.Index);
        _joinRequests.Add(new WarJoinRequest
        {
            WarId = warId,
            Faction = own.Index,
            JoinSideB = joinSideB,
            Expires = Expiry(world),
        });

        world.Post(own, Loc.Tr("Requested to join {1}. Both war leaders must approve.", war.Name));
        if (world.Players.Of(war.LeaderA) is { } la)
            world.Post(la, Loc.Tr("{1} requested to join {2}.", Label(data, own), war.Name));
        if (world.Players.Of(war.LeaderB) is { } lb)
            world.Post(lb, Loc.Tr("{1} requested to join {2}.", Label(data, own), war.Name));
    }

    /// <summary>
    /// Approves or declines a pending mid-war reinforcement request.
    /// </summary>
    void RespondJoin(World world, PopulationData data, PlayerFaction own, int warId, int joiningFaction, bool approve)
    {
        var war = Find(warId);
        var req = _joinRequests.Find(r => r.WarId == warId && r.Faction == joiningFaction && r.Expires > world.Tick);
        if (war is null || req is null) return;

        bool isA = own.Index == war.LeaderA;
        bool isB = own.Index == war.LeaderB;
        if (!isA && !isB) return;

        if (!approve)
        {
            _joinRequests.Remove(req);
            if (world.Players.Of(joiningFaction) is { } jf)
                world.Post(jf, Loc.Tr("{1} declined your request to join {2}.", Label(data, own), war.Name));
            return;
        }

        if (isA) req.ApprovedA = true;
        if (isB) req.ApprovedB = true;

        if (req.ApprovedA && req.ApprovedB)
        {
            _joinRequests.Remove(req);
            if (world.Players.Of(joiningFaction) is { Exists: true, Dissolved: false } jf)
                AddReinforcement(world, data, war, jf, req.JoinSideB);
        }
        else
        {
            world.Post(own, Loc.Tr("Approved reinforcement; waiting for the opposing war leader."));
        }
    }

    /// <summary>
    /// Adds <paramref name="joining"/> to <paramref name="war"/> and resyncs war treaties.
    /// </summary>
    void AddReinforcement(World world, PopulationData data, ActiveWar war, PlayerFaction joining, bool joinSideB)
    {
        var side = joinSideB ? war.SideB : war.SideA;
        if (!side.Contains(joining.Index)) side.Add(joining.Index);

        CommitAndSync(world, data);
        string msg = Loc.Tr("{1} joined {2}!", Label(data, joining), war.Name);
        world.Announce(msg);
    }

    /// <summary>
    /// Offers bloc peace (war leader) or separate peace (any belligerent) in <paramref name="warId"/>.
    /// </summary>
    void OfferPeace(World world, PopulationData data, PlayerFaction own, int warId, bool separate)
    {
        var war = Find(warId);
        if (war is null || !war.Involves(own.Index)) return;

        bool onA = war.OnSideA(own.Index);
        if (!separate && own.Index != (onA ? war.LeaderA : war.LeaderB))
        {
            world.Post(own, Loc.Tr("Only a war leader can offer bloc peace. Offer separate peace instead."));
            return;
        }

        // If the opposing leader already offered bloc peace and we offer bloc peace back, sign immediately.
        int opposingLeader = onA ? war.LeaderB : war.LeaderA;
        if (!separate && _peaceOffers.Any(o => o.WarId == warId && !o.Separate && o.FromFaction == opposingLeader && o.Expires > world.Tick))
        {
            EndWar(world, data, war);
            return;
        }

        _peaceOffers.RemoveAll(o => o.WarId == warId && o.FromFaction == own.Index);
        _peaceOffers.Add(new(warId, own.Index, separate, Expiry(world)));

        string kind = separate ? Loc.Tr("separate peace") : Loc.Tr("bloc peace");
        world.Post(own, Loc.Tr("Offered {1} in {2}.", kind, war.Name));
        if (world.Players.Of(opposingLeader) is { } opp)
            world.Post(opp, Loc.Tr("{1} offered {2} in {3}. Accept or decline on the Faction tab.", Label(data, own), kind, war.Name));
    }

    /// <summary>
    /// Accepts or declines a pending bloc or separate peace offer.
    /// </summary>
    void RespondPeace(World world, PopulationData data, PlayerFaction own, int warId, int fromFaction, bool accept)
    {
        var war = Find(warId);
        int idx = _peaceOffers.FindIndex(o => o.WarId == warId && o.FromFaction == fromFaction && o.Expires > world.Tick);
        if (war is null || idx < 0) return;

        var offer = _peaceOffers[idx];
        bool fromA = war.OnSideA(fromFaction);
        int expectedLeader = fromA ? war.LeaderB : war.LeaderA;
        if (own.Index != expectedLeader) return;

        _peaceOffers.RemoveAt(idx);
        if (!accept)
        {
            if (world.Players.Of(fromFaction) is { } ff)
                world.Post(ff, Loc.Tr("{1} declined your peace offer in {2}.", Label(data, own), war.Name));
            return;
        }

        if (!offer.Separate)
        {
            EndWar(world, data, war);
            return;
        }

        SeparatePeace(world, data, war, fromFaction);
    }

    /// <summary>
    /// Ends <paramref name="war"/> completely (bloc peace), clears war treaties no other war holds, and disengages active fights.
    /// </summary>
    internal void EndWar(World world, PopulationData data, ActiveWar war)
    {
        var sideA = war.SideA.ToArray();
        var sideB = war.SideB.ToArray();
        string name = war.Name;

        _wars.Remove(war);
        _peaceOffers.RemoveAll(o => o.WarId == war.Id);
        _joinRequests.RemoveAll(r => r.WarId == war.Id);

        CommitAndSync(world, data);
        EndClearedFights(world, data.Relations, sideA, sideB);
        world.Announce(Loc.Tr("Peace signed: {1} has ended.", name));
    }

    /// <summary>
    /// Removes <paramref name="leavingFaction"/> from <paramref name="war"/> (separate peace), resyncs treaties, and ends its fights.
    /// </summary>
    internal void SeparatePeace(World world, PopulationData data, ActiveWar war, int leavingFaction)
    {
        bool wasA = war.OnSideA(leavingFaction);
        var enemies = (wasA ? war.SideB : war.SideA).ToArray();

        war.SideA.Remove(leavingFaction);
        war.SideB.Remove(leavingFaction);
        _peaceOffers.RemoveAll(o => o.WarId == war.Id && o.FromFaction == leavingFaction);

        bool ended = war.SideA.Count == 0 || war.SideB.Count == 0;
        if (ended)
        {
            _wars.Remove(war);
            _peaceOffers.RemoveAll(o => o.WarId == war.Id);
            _joinRequests.RemoveAll(r => r.WarId == war.Id);
        }
        else
        {
            if (war.LeaderA == leavingFaction) war.LeaderA = war.SideA[0];
            if (war.LeaderB == leavingFaction) war.LeaderB = war.SideB[0];
        }

        CommitAndSync(world, data);
        EndClearedFights(world, data.Relations, [leavingFaction], enemies);

        if (world.Players.Of(leavingFaction) is { } f)
            world.Announce(Loc.Tr("{1} signed separate peace and exited {2}.", Label(data, f), war.Name));
    }

    /// <summary>
    /// Starts a 1v1 war between <paramref name="a"/> and <paramref name="b"/> immediately, bypassing <c>MutualWar</c> proposals and coalition
    /// checks (used by admin/debug relation edits). Does nothing if they are already on opposite sides of an active war.
    /// </summary>
    internal void ForcePairwiseWar(World world, PopulationData data, int a, int b)
    {
        if (a == b || !IsActiveFaction(world, a) || !IsActiveFaction(world, b)) return;
        if (FindBetween(a, b) is not null) return;

        StartWar(world, data, [a], [b], a, b);
    }

    /// <summary>
    /// Makes peace between two specific factions (called from legacy pairwise <see cref="Diplomacy"/> peace actions).
    /// </summary>
    internal void MakePairwisePeace(World world, PopulationData data, int a, int b)
    {
        bool touched = false;
        for (int i = _wars.Count - 1; i >= 0; i--)
        {
            var w = _wars[i];
            if (!w.Opposes(a, b)) continue;

            touched = true;
            if (w.SideA.Count == 1 && w.SideB.Count == 1)
            {
                EndWar(world, data, w);
            }
            else if (w.OnSideA(a) && w.LeaderA != a)
            {
                SeparatePeace(world, data, w, a);
            }
            else if (w.OnSideB(a) && w.LeaderB != a)
            {
                SeparatePeace(world, data, w, a);
            }
            else
            {
                EndWar(world, data, w);
            }
        }

        if (!touched)
        {
            data.Relations.SetTreaty(a, b, FactionTreaty.Neutral);
            world.SystemOf<Combat.CombatSystem>()?.EndFightsBetween(world, a, b);
        }
    }

    #endregion

    #region Treaty Synchronization, Persistence & Hashing

    /// <summary>
    /// Recomputes every <see cref="FactionTreaty.War"/> entry in <paramref name="relations"/> from the active wars (preserving permanent
    /// <see cref="FactionTreaty.Allied"/> pairs that are not at war).
    /// </summary>
    public void SyncTreaties(FactionRelations relations)
    {
        var warPairs = new HashSet<(int, int)>();
        for (int i = 0; i < _wars.Count; i++)
        {
            var w = _wars[i];
            for (int a = 0; a < w.SideA.Count; a++)
            {
                for (int b = 0; b < w.SideB.Count; b++)
                {
                    int fa = w.SideA[a];
                    int fb = w.SideB[b];
                    if (fa != fb) warPairs.Add(fa < fb ? (fa, fb) : (fb, fa));
                }
            }
        }

        // Clear war treaties no longer covered by any active war.
        var toClear = new List<(int, int)>();
        foreach (var (pair, treaty) in relations.Treaties)
        {
            if (treaty == FactionTreaty.War && !warPairs.Contains(pair)) toClear.Add(pair);
        }

        for (int i = 0; i < toClear.Count; i++) relations.SetTreaty(toClear[i].Item1, toClear[i].Item2, FactionTreaty.Neutral);
        foreach (var (fa, fb) in warPairs) relations.SetTreaty(fa, fb, FactionTreaty.War);
    }

    /// <summary>
    /// Restores saved wars and wraps any legacy raw <see cref="FactionTreaty.War"/> pairs not covered by a saved war into 1v1 wars.
    /// </summary>
    internal void Restore(World world, PopulationData data, IEnumerable<ActiveWar> saved)
    {
        _wars.Clear();
        _proposals.Clear();
        _peaceOffers.Clear();
        _joinRequests.Clear();
        _nextWarId = 1;
        _nextProposalId = 1;

        foreach (var w in saved)
        {
            if (w.SideA.Count == 0 || w.SideB.Count == 0) continue;

            int id = w.Id > 0 ? w.Id : _nextWarId;
            if (id >= _nextWarId) _nextWarId = id + 1;

            var restored = new ActiveWar
            {
                Id = id,
                Name = w.Name,
                LeaderA = w.SideA.Contains(w.LeaderA) ? w.LeaderA : w.SideA[0],
                LeaderB = w.SideB.Contains(w.LeaderB) ? w.LeaderB : w.SideB[0],
                StartedHours = w.StartedHours,
            };
            restored.SideA.AddRange(w.SideA);
            restored.SideB.AddRange(w.SideB);
            foreach (var (k, v) in w.Casualties) restored.Casualties[k] = v;
            _wars.Add(restored);
        }

        // Backward-compatible migration: wrap any raw saved Treaty.War edges not covered by an ActiveWar.
        foreach (var ((fa, fb), treaty) in data.Relations.Treaties)
        {
            if (treaty != FactionTreaty.War || FindBetween(fa, fb) is not null) continue;

            var legacy = new ActiveWar
            {
                Id = _nextWarId++,
                Name = Loc.Tr("{1} vs {2}", BlocLabel(world, data, fa, 1), BlocLabel(world, data, fb, 1)),
                LeaderA = fa,
                LeaderB = fb,
                StartedHours = world.GameHours,
            };
            legacy.SideA.Add(fa);
            legacy.SideB.Add(fb);
            _wars.Add(legacy);
        }

        SyncTreaties(data.Relations);
        Version++;
    }

    /// <summary>
    /// Adds persistent war state to the world's state hash (contributes nothing when no wars exist so single-player hashes stay identical).
    /// </summary>
    internal void Hash(ref StateHasher h)
    {
        if (_wars.Count == 0) return;

        h.Add(0x57617273);
        h.Add(_wars.Count);
        for (int i = 0; i < _wars.Count; i++) _wars[i].Hash(ref h);
    }

    #endregion

    #region Helpers

    /// <summary>
    /// Syncs treaties into <paramref name="data"/>, bumps <see cref="Version"/>, and fires mod war hooks.
    /// </summary>
    void CommitAndSync(World world, PopulationData data)
    {
        SyncTreaties(data.Relations);
        Version++;
        world.NotifyWarChanged();
    }

    /// <summary>
    /// Ends active fights for all pairs in <paramref name="sideA"/> × <paramref name="sideB"/> that are no longer at war.
    /// </summary>
    static void EndClearedFights(World world, FactionRelations relations, int[] sideA, int[] sideB)
    {
        var combat = world.SystemOf<Combat.CombatSystem>();
        if (combat is null) return;

        for (int a = 0; a < sideA.Length; a++)
        {
            for (int b = 0; b < sideB.Length; b++)
            {
                if (relations.Treaty(sideA[a], sideB[b]) != FactionTreaty.War)
                    combat.EndFightsBetween(world, sideA[a], sideB[b]);
            }
        }
    }

    /// <summary>
    /// Lists all started, non-dissolved human faction indices in <paramref name="world"/>.
    /// </summary>
    static List<int> ActiveFactions(World world)
    {
        var list = new List<int>(world.Players.Factions.Count);
        for (int i = 0; i < world.Players.Factions.Count; i++)
        {
            var f = world.Players.Factions[i];
            if (f.Exists && !f.Dissolved) list.Add(f.Index);
        }

        return list;
    }

    /// <summary>
    /// Whether <paramref name="faction"/> is an active human faction.
    /// </summary>
    static bool IsActiveFaction(World world, int faction) =>
        world.Players.Of(faction) is { Exists: true, Dissolved: false };

    /// <summary>
    /// Label for one side of a war: coalition name if the leader leads a multi-faction coalition, else the leader faction's name.
    /// </summary>
    static string BlocLabel(World world, PopulationData data, int leaderFaction, int sideCount)
    {
        if (sideCount > 1 && world.Players.Coalitions.OfFaction(leaderFaction) is { } coalition)
            return coalition.Name;

        return world.Players.Of(leaderFaction) is { } f ? Label(data, f) : "";
    }

    /// <summary>
    /// Posts <paramref name="message"/> to every faction in <paramref name="factions"/>.
    /// </summary>
    static void PostList(World world, List<int> factions, string message)
    {
        for (int i = 0; i < factions.Count; i++)
        {
            if (world.Players.Of(factions[i]) is { } f) world.Post(f, message);
        }
    }

    /// <summary>
    /// Expiry tick for newly created offers.
    /// </summary>
    static long Expiry(World world) => world.Tick + (long)(OfferLifeSeconds / world.TickSeconds);

    /// <summary>
    /// Display name of <paramref name="faction"/>.
    /// </summary>
    static string Label(PopulationData data, PlayerFaction faction) => ClanMembership.FactionLabel(data, faction);

    #endregion
}
