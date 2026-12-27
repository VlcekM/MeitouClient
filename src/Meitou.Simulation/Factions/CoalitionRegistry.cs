using Meitou.Data.Gameplay;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Factions;

/// <summary>
/// Owns all active temporary coalitions, pending coalition invitations, and live tactical pings for a <see cref="World"/>. Synchronizes active
/// coalition memberships into <see cref="FactionRelations.SetCoalitions"/> so hot-path combat, stealth, turret, and AI checks stay O(1).
/// </summary>
public sealed class CoalitionRegistry
{
    #region Constants & Fields

    /// <summary>
    /// How long a coalition invitation remains valid before expiring, in simulation seconds.
    /// </summary>
    public const float InviteLifeSeconds = 300f;

    /// <summary>
    /// How long a tactical ping pulses in the world and on the map, in simulation seconds.
    /// </summary>
    public const float PingLifeSeconds = 15f;

    /// <summary>
    /// Minimum spacing between pings from the same seat, in simulation seconds.
    /// </summary>
    const float PingCooldownSeconds = 1.5f;

    /// <summary>
    /// Maximum length of a coalition display name.
    /// </summary>
    public const int MaxNameLength = 40;

    /// <summary>
    /// Maximum active pings retained simultaneously across the world.
    /// </summary>
    const int MaxActivePings = 64;

    /// <summary>
    /// Active coalitions in creation order.
    /// </summary>
    readonly List<Coalition> _coalitions = [];

    /// <summary>
    /// Pending coalition invitations (runtime-only, not saved or hashed).
    /// </summary>
    readonly List<CoalitionInvite> _invites = [];

    /// <summary>
    /// Active tactical pings (runtime-only, not saved or hashed).
    /// </summary>
    readonly List<TacticalPing> _pings = [];

    /// <summary>
    /// Last ping tick per seat for rate-limiting.
    /// </summary>
    readonly Dictionary<int, long> _lastPingTick = [];

    /// <summary>
    /// Next coalition identifier to assign.
    /// </summary>
    int _nextId = 1;

    /// <summary>
    /// Next tactical ping identifier to assign.
    /// </summary>
    int _nextPingId = 1;

    /// <summary>
    /// Active coalitions in creation order.
    /// </summary>
    public IReadOnlyList<Coalition> All => _coalitions;

    /// <summary>
    /// Pending invitations.
    /// </summary>
    public IReadOnlyList<CoalitionInvite> Invites => _invites;

    /// <summary>
    /// Active tactical pings.
    /// </summary>
    public IReadOnlyList<TacticalPing> Pings => _pings;

    /// <summary>
    /// Monotonic version bumped whenever coalitions change (used for snapshot caching).
    /// </summary>
    public int Version { get; private set; }

    #endregion

    #region Queries

    /// <summary>
    /// Returns the coalition containing <paramref name="faction"/>, or null when it is not in one.
    /// </summary>
    public Coalition? OfFaction(int faction)
    {
        for (int i = 0; i < _coalitions.Count; i++)
        {
            if (_coalitions[i].Contains(faction)) return _coalitions[i];
        }

        return null;
    }

    /// <summary>
    /// Returns the coalition with <paramref name="id"/>, or null when none exists.
    /// </summary>
    public Coalition? Find(int id)
    {
        for (int i = 0; i < _coalitions.Count; i++)
        {
            if (_coalitions[i].Id == id) return _coalitions[i];
        }

        return null;
    }

    /// <summary>
    /// Pending invitations addressed to <paramref name="faction"/> that have not expired at <paramref name="tick"/>, returning a shared empty array
    /// when no invitations exist.
    /// </summary>
    internal IReadOnlyList<CoalitionInviteView> InvitesForReadOnly(int faction, long tick) =>
        _invites.Count == 0 ? [] : InvitesFor(faction, tick);

    /// <summary>
    /// Pending invitations sent by <paramref name="faction"/>'s coalition that have not expired at <paramref name="tick"/>, returning a shared empty
    /// array when no invitations exist.
    /// </summary>
    internal IReadOnlyList<CoalitionInviteView> InvitesSentByReadOnly(int faction, long tick) =>
        _invites.Count == 0 ? [] : InvitesSentBy(faction, tick);

    /// <summary>
    /// Pending invitations addressed to <paramref name="faction"/> that have not expired at <paramref name="tick"/>.
    /// </summary>
    public List<CoalitionInviteView> InvitesFor(int faction, long tick) => InviteViews(i => i.ToFaction == faction, tick);

    /// <summary>
    /// Pending invitations sent by <paramref name="faction"/>'s coalition (whichever member sent them) that have not expired at
    /// <paramref name="tick"/>; none when it is in no coalition.
    /// </summary>
    public List<CoalitionInviteView> InvitesSentBy(int faction, long tick)
    {
        if (OfFaction(faction) is not { } coalition) return [];

        return InviteViews(i => i.CoalitionId == coalition.Id, tick);
    }

    /// <summary>
    /// Views of the pending invitations <paramref name="match"/> takes that have not expired at <paramref name="tick"/>.
    /// </summary>
    List<CoalitionInviteView> InviteViews(Func<CoalitionInvite, bool> match, long tick)
    {
        var list = new List<CoalitionInviteView>();
        for (int i = 0; i < _invites.Count; i++)
        {
            var inv = _invites[i];
            if (match(inv) && inv.Expires > tick)
                list.Add(new(inv.CoalitionId, inv.CoalitionName, inv.FromFaction, inv.ToFaction, inv.Expires));
        }

        return list;
    }

    /// <summary>
    /// Active tactical pings visible to <paramref name="viewerFaction"/> at <paramref name="tick"/>, returning a shared empty array when none are
    /// visible so replication skips unchanged empty overlays by reference.
    /// </summary>
    internal IReadOnlyList<TacticalPingView> PingsVisibleToReadOnly(int viewerFaction, FactionRelations? relations, long tick)
    {
        if (_pings.Count == 0) return [];

        int viewerCoalition = OfFaction(viewerFaction)?.Id ?? 0;
        List<TacticalPingView>? list = null;
        for (int i = 0; i < _pings.Count; i++)
        {
            var p = _pings[i];
            if (p.ExpiresTick <= tick) continue;

            bool visible = p.SenderFaction == viewerFaction
                || (viewerCoalition > 0 && p.CoalitionId == viewerCoalition)
                || (relations is not null && relations.IsTacticalAlly(viewerFaction, p.SenderFaction));
            if (!visible) continue;

            (list ??= []).Add(new TacticalPingView(p.Id, p.Kind, p.X, p.Y, p.Z, p.SenderName, p.SenderFaction, p.CreatedTick, p.ExpiresTick));
        }

        return list is null ? [] : list;
    }

    /// <summary>
    /// Active tactical pings visible to <paramref name="viewerFaction"/> at <paramref name="tick"/>: pings from the viewer's own faction, its
    /// coalition mates, or its permanent allies. Runs on a worker in a send's capture (<see cref="World.ScanFaction"/>): reads only, no cache.
    /// </summary>
    public List<TacticalPingView> PingsVisibleTo(int viewerFaction, FactionRelations? relations, long tick)
    {
        var list = new List<TacticalPingView>();
        if (_pings.Count == 0) return list;

        int viewerCoalition = OfFaction(viewerFaction)?.Id ?? 0;
        for (int i = 0; i < _pings.Count; i++)
        {
            var p = _pings[i];
            if (p.ExpiresTick <= tick) continue;

            bool visible = p.SenderFaction == viewerFaction
                || (viewerCoalition > 0 && p.CoalitionId == viewerCoalition)
                || (relations is not null && relations.IsTacticalAlly(viewerFaction, p.SenderFaction));
            if (visible)
                list.Add(new(p.Id, p.Kind, p.X, p.Y, p.Z, p.SenderName, p.SenderFaction, p.CreatedTick, p.ExpiresTick));
        }

        return list;
    }

    /// <summary>
    /// Builds public snapshots of all active coalitions.
    /// </summary>
    public CoalitionView[] PublicViews()
    {
        if (_coalitions.Count == 0) return [];

        var views = new CoalitionView[_coalitions.Count];
        for (int i = 0; i < _coalitions.Count; i++)
        {
            var c = _coalitions[i];
            views[i] = new(c.Id, c.Name, c.LeadFaction, [.. c.Members]);
        }

        return views;
    }

    #endregion

    #region Tick & Commands

    /// <summary>
    /// Expires lapsed invitations and pings, and removes any dissolved factions from active coalitions.
    /// </summary>
    internal void Step(World world, PopulationData data)
    {
        long tick = world.Tick;
        for (int i = _invites.Count - 1; i >= 0; i--)
        {
            var inv = _invites[i];
            if (inv.Expires <= tick || Find(inv.CoalitionId) is null || !IsActiveFaction(world, inv.ToFaction))
                _invites.RemoveAt(i);
        }

        for (int i = _pings.Count - 1; i >= 0; i--)
        {
            if (_pings[i].ExpiresTick <= tick) _pings.RemoveAt(i);
        }

        bool changed = false;
        for (int i = _coalitions.Count - 1; i >= 0; i--)
        {
            var c = _coalitions[i];
            for (int m = c.Members.Count - 1; m >= 0; m--)
            {
                if (!IsActiveFaction(world, c.Members[m]))
                {
                    c.Members.RemoveAt(m);
                    changed = true;
                }
            }

            if (c.Members.Count == 0)
            {
                _coalitions.RemoveAt(i);
                changed = true;
            }
            else if (!c.Members.Contains(c.LeadFaction))
            {
                c.LeadFaction = c.Members[0];
                changed = true;
            }
        }

        if (changed) Commit(world, data);
    }

    /// <summary>
    /// Applies a <see cref="CoalitionCommand"/> from its seat.
    /// </summary>
    internal void Apply(World world, PopulationData data, CoalitionCommand command)
    {
        if (world.Players.Mode != PlayerMode.FreeClans)
        {
            world.Post(command, Loc.Tr("Coalitions require the free clans mode."));
            return;
        }

        if (world.Players.SeatOf(command) is not { Faction: { Exists: true, Dissolved: false } own } seat) return;

        if (!Leadership.Leads(seat))
        {
            world.Post(command, Loc.Tr("Only a faction owner or leader can manage coalitions."));
            return;
        }

        switch (command)
        {
            case CoalitionCreateCommand create:
                Create(world, data, own, create.Name);
                break;
            case CoalitionInviteCommand invite:
                Invite(world, data, own, invite.Faction);
                break;
            case CoalitionWithdrawInviteCommand withdraw:
                WithdrawInvite(world, data, own, withdraw.Faction);
                break;
            case CoalitionRespondCommand respond:
                Respond(world, data, own, respond.CoalitionId, respond.Accept);
                break;
            case CoalitionLeaveCommand:
                Leave(world, data, own);
                break;
            case CoalitionKickCommand kick:
                Kick(world, data, own, kick.Faction);
                break;
            case CoalitionTransferLeadCommand transfer:
                TransferLead(world, data, own, transfer.Faction);
                break;
            case CoalitionDisbandCommand:
                Disband(world, data, own);
                break;
        }
    }

    /// <summary>
    /// Applies the server operator's <paramref name="command"/> to the coalition of the faction it names, whoever leads it. Kicking the leader passes
    /// the lead on first; a coalition left empty ends.
    /// </summary>
    internal void Operate(World world, PopulationData data, OperatorCoalitionCommand command)
    {
        if (OfFaction(command.Faction) is not { } coalition) return;

        switch (command.Action)
        {
            case OperatorCoalitionAction.Disband:
            case OperatorCoalitionAction.Kick when coalition.Members.Count == 1:
                Dissolve(world, data, coalition);
                break;
            case OperatorCoalitionAction.Lead:
                Hand(world, data, coalition, command.Faction);
                break;
            case OperatorCoalitionAction.Kick:
                if (coalition.LeadFaction == command.Faction)
                    Hand(world, data, coalition, coalition.Members.First(member => member != command.Faction));
                Remove(world, data, coalition, command.Faction);
                break;
        }
    }

    /// <summary>
    /// Applies a <see cref="TacticalPingCommand"/> from any seat (works for solo factions, permanent allies, and coalitions).
    /// </summary>
    internal void ApplyPing(World world, PopulationData data, TacticalPingCommand command)
    {
        if (world.Players.SeatOf(command) is not { Faction: { Exists: true } own } seat) return;
        if (!float.IsFinite(command.X) || !float.IsFinite(command.Y) || !float.IsFinite(command.Z)) return;

        long cooldownTicks = Math.Max(1L, (long)(PingCooldownSeconds / world.TickSeconds));
        if (_lastPingTick.TryGetValue(seat.Id, out long last) && world.Tick - last < cooldownTicks) return;

        _lastPingTick[seat.Id] = world.Tick;
        var kind = Enum.IsDefined(command.Kind) ? command.Kind : PingKind.Rally;
        int coalitionId = OfFaction(own.Index)?.Id ?? 0;
        string sender = !string.IsNullOrWhiteSpace(seat.PlayerName) ? seat.PlayerName! : ClanMembership.FactionLabel(data, own);
        long expires = world.Tick + Math.Max(1L, (long)(PingLifeSeconds / world.TickSeconds));

        if (_pings.Count >= MaxActivePings) _pings.RemoveAt(0);
        _pings.Add(new(_nextPingId++, kind, command.X, command.Y, command.Z, seat.Id, sender, own.Index, coalitionId, world.Tick, expires));
    }

    #endregion

    #region Mutations

    /// <summary>
    /// Forms a new coalition led by <paramref name="own"/>.
    /// </summary>
    void Create(World world, PopulationData data, PlayerFaction own, string rawName)
    {
        if (OfFaction(own.Index) is not null)
        {
            world.Post(own, Loc.Tr("Your faction is already in a coalition."));
            return;
        }

        string name = SanitizeName(rawName, ClanMembership.FactionLabel(data, own));
        var coalition = new Coalition
        {
            Id = _nextId++,
            Name = name,
            LeadFaction = own.Index,
            CreatedTick = world.Tick,
        };
        coalition.Members.Add(own.Index);
        _coalitions.Add(coalition);
        Commit(world, data);
        world.Post(own, Loc.Tr("Formed coalition {1}.", name));
    }

    /// <summary>
    /// Sends an invitation from <paramref name="own"/>'s coalition to <paramref name="targetFaction"/>.
    /// </summary>
    void Invite(World world, PopulationData data, PlayerFaction own, int targetFaction)
    {
        if (LedCoalition(world, own) is not { } coalition) return;

        if (world.Players.Of(targetFaction) is not { Exists: true, Dissolved: false } target || target == own)
        {
            world.Post(own, Loc.Tr("There is no such player faction."));
            return;
        }

        if (coalition.Contains(target.Index))
        {
            world.Post(own, Loc.Tr("{1} is already in your coalition.", Label(data, target)));
            return;
        }

        if (OfFaction(target.Index) is not null)
        {
            world.Post(own, Loc.Tr("{1} is already in another coalition.", Label(data, target)));
            return;
        }

        if (AtCap(world, coalition))
        {
            world.Post(own, Loc.Tr("Your coalition has reached the server faction limit."));
            return;
        }

        if (HasWarConflict(data.Relations, coalition, target.Index))
        {
            world.Post(own, Loc.Tr("Cannot invite {1} while they are at war with a coalition member.", Label(data, target)));
            return;
        }

        _invites.RemoveAll(i => i.CoalitionId == coalition.Id && i.ToFaction == target.Index);
        long expires = world.Tick + (long)(InviteLifeSeconds / world.TickSeconds);
        _invites.Add(new(coalition.Id, coalition.Name, own.Index, target.Index, expires));

        world.Post(own, Loc.Tr("Invited {1} to coalition {2}.", Label(data, target), coalition.Name));
        world.Post(target, Loc.Tr("{1} invited you to join coalition {2}.", Label(data, own), coalition.Name));
    }

    /// <summary>
    /// Withdraws <paramref name="own"/>'s coalition's pending invitation to <paramref name="targetFaction"/>.
    /// </summary>
    void WithdrawInvite(World world, PopulationData data, PlayerFaction own, int targetFaction)
    {
        if (LedCoalition(world, own) is not { } coalition) return;

        int removed = _invites.RemoveAll(i => i.CoalitionId == coalition.Id && i.ToFaction == targetFaction && i.Expires > world.Tick);
        if (removed == 0)
        {
            world.Post(own, Loc.Tr("That coalition invitation has expired."));
            return;
        }

        if (world.Players.Of(targetFaction) is not { } target) return;

        world.Post(own, Loc.Tr("Withdrew the invitation of {1} to coalition {2}.", Label(data, target), coalition.Name));
        world.Post(target, Loc.Tr("{1} withdrew the invitation to coalition {2}.", Label(data, own), coalition.Name));
    }

    /// <summary>
    /// The coalition <paramref name="own"/> leads; null, after telling it why, when it is in none or another faction leads it.
    /// </summary>
    Coalition? LedCoalition(World world, PlayerFaction own)
    {
        var coalition = OfFaction(own.Index);
        if (coalition is null)
        {
            world.Post(own, Loc.Tr("Your faction is not in a coalition."));
            return null;
        }

        if (coalition.LeadFaction != own.Index)
        {
            world.Post(own, Loc.Tr("Only the coalition leader can invite factions."));
            return null;
        }

        return coalition;
    }

    /// <summary>
    /// Accepts or declines a pending invitation to <paramref name="coalitionId"/>.
    /// </summary>
    void Respond(World world, PopulationData data, PlayerFaction own, int coalitionId, bool accept)
    {
        int idx = _invites.FindIndex(i => i.CoalitionId == coalitionId && i.ToFaction == own.Index && i.Expires > world.Tick);
        if (idx < 0)
        {
            world.Post(own, Loc.Tr("That coalition invitation has expired."));
            return;
        }

        var invite = _invites[idx];
        _invites.RemoveAt(idx);
        var coalition = Find(coalitionId);
        if (coalition is null) return;

        if (!accept)
        {
            if (world.Players.Of(coalition.LeadFaction) is { } lead)
                world.Post(lead, Loc.Tr("{1} declined the invitation to coalition {2}.", Label(data, own), coalition.Name));
            world.Post(own, Loc.Tr("Declined coalition invitation to {1}.", coalition.Name));
            return;
        }

        if (OfFaction(own.Index) is not null)
        {
            world.Post(own, Loc.Tr("Leave your current coalition before joining another."));
            return;
        }

        if (AtCap(world, coalition))
        {
            world.Post(own, Loc.Tr("Coalition {1} has reached the server faction limit.", coalition.Name));
            return;
        }

        if (HasWarConflict(data.Relations, coalition, own.Index))
        {
            world.Post(own, Loc.Tr("Cannot join coalition {1} while at war with one of its members.", coalition.Name));
            return;
        }

        coalition.Members.Add(own.Index);
        _invites.RemoveAll(i => i.ToFaction == own.Index);
        Commit(world, data);
        NotifyMembers(world, coalition, Loc.Tr("{1} joined coalition {2}.", Label(data, own), coalition.Name));
    }

    /// <summary>
    /// Removes <paramref name="own"/> from its coalition (no cooldown; transfers lead or disbands if empty).
    /// </summary>
    void Leave(World world, PopulationData data, PlayerFaction own)
    {
        var coalition = OfFaction(own.Index);
        if (coalition is null)
        {
            world.Post(own, Loc.Tr("Your faction is not in a coalition."));
            return;
        }

        coalition.Members.Remove(own.Index);
        string name = coalition.Name;

        if (coalition.Members.Count == 0)
        {
            _coalitions.Remove(coalition);
            _invites.RemoveAll(i => i.CoalitionId == coalition.Id);
            Commit(world, data);
            world.Post(own, Loc.Tr("Coalition {1} disbanded.", name));
            return;
        }

        if (coalition.LeadFaction == own.Index)
        {
            coalition.LeadFaction = coalition.Members[0];
            if (world.Players.Of(coalition.LeadFaction) is { } nextLead)
                NotifyMembers(world, coalition, Loc.Tr("{1} is now the leader of coalition {2}.", Label(data, nextLead), name));
        }

        Commit(world, data);
        world.Post(own, Loc.Tr("Left coalition {1}.", name));
        NotifyMembers(world, coalition, Loc.Tr("{1} left coalition {2}.", Label(data, own), name));
    }

    /// <summary>
    /// Kicks <paramref name="targetFaction"/> from <paramref name="own"/>'s coalition (no cooldown).
    /// </summary>
    void Kick(World world, PopulationData data, PlayerFaction own, int targetFaction)
    {
        var coalition = OfFaction(own.Index);
        if (coalition is null || coalition.LeadFaction != own.Index)
        {
            world.Post(own, Loc.Tr("Only the coalition leader can remove factions."));
            return;
        }

        if (targetFaction != own.Index) Remove(world, data, coalition, targetFaction);
    }

    /// <summary>
    /// Takes <paramref name="targetFaction"/> out of <paramref name="coalition"/> and tells both.
    /// </summary>
    void Remove(World world, PopulationData data, Coalition coalition, int targetFaction)
    {
        if (!coalition.Members.Remove(targetFaction)) return;

        Commit(world, data);
        if (world.Players.Of(targetFaction) is { } removed)
        {
            world.Post(removed, Loc.Tr("Your faction was removed from coalition {1}.", coalition.Name));
            NotifyMembers(world, coalition, Loc.Tr("{1} was removed from coalition {2}.", Label(data, removed), coalition.Name));
        }
    }

    /// <summary>
    /// Transfers coalition leadership from <paramref name="own"/> to <paramref name="targetFaction"/>.
    /// </summary>
    void TransferLead(World world, PopulationData data, PlayerFaction own, int targetFaction)
    {
        var coalition = OfFaction(own.Index);
        if (coalition is null || coalition.LeadFaction != own.Index)
        {
            world.Post(own, Loc.Tr("Only the coalition leader can transfer leadership."));
            return;
        }

        if (targetFaction != own.Index && coalition.Contains(targetFaction)) Hand(world, data, coalition, targetFaction);
    }

    /// <summary>
    /// Makes <paramref name="targetFaction"/> the leader of <paramref name="coalition"/> and tells its members.
    /// </summary>
    void Hand(World world, PopulationData data, Coalition coalition, int targetFaction)
    {
        coalition.LeadFaction = targetFaction;
        Commit(world, data);
        if (world.Players.Of(targetFaction) is { } nextLead)
            NotifyMembers(world, coalition, Loc.Tr("{1} is now the leader of coalition {2}.", Label(data, nextLead), coalition.Name));
    }

    /// <summary>
    /// Disbands <paramref name="own"/>'s coalition.
    /// </summary>
    void Disband(World world, PopulationData data, PlayerFaction own)
    {
        var coalition = OfFaction(own.Index);
        if (coalition is null || coalition.LeadFaction != own.Index)
        {
            world.Post(own, Loc.Tr("Only the coalition leader can disband the coalition."));
            return;
        }

        Dissolve(world, data, coalition);
    }

    /// <summary>
    /// Ends <paramref name="coalition"/> and tells the factions that were in it.
    /// </summary>
    void Dissolve(World world, PopulationData data, Coalition coalition)
    {
        var former = coalition.Members.ToArray();
        string name = coalition.Name;
        _coalitions.Remove(coalition);
        _invites.RemoveAll(i => i.CoalitionId == coalition.Id);
        Commit(world, data);

        for (int i = 0; i < former.Length; i++)
        {
            if (world.Players.Of(former[i]) is { } f)
                world.Post(f, Loc.Tr("Coalition {1} disbanded.", name));
        }
    }

    #endregion

    #region Sync, Persistence & Hashing

    /// <summary>
    /// Pushes all active coalition memberships into <see cref="FactionRelations.SetCoalitions"/>, bumps <see cref="Version"/>, and fires mod hooks.
    /// </summary>
    internal void Commit(World world, PopulationData data)
    {
        SyncRelations(data.Relations);
        Version++;
        world.NotifyCoalitionChanged();
    }

    /// <summary>
    /// Synchronizes <paramref name="relations"/> with the current coalition memberships without modifying permanent treaties.
    /// </summary>
    public void SyncRelations(FactionRelations relations)
    {
        if (_coalitions.Count == 0)
        {
            relations.ClearCoalitions();
            return;
        }

        var map = new Dictionary<int, int>();
        for (int i = 0; i < _coalitions.Count; i++)
        {
            var c = _coalitions[i];
            for (int m = 0; m < c.Members.Count; m++) map[c.Members[m]] = c.Id;
        }

        relations.SetCoalitions(map);
    }

    /// <summary>
    /// Restores coalitions from saved data during save load.
    /// </summary>
    internal void Restore(IEnumerable<Coalition> saved, FactionRelations relations)
    {
        _coalitions.Clear();
        _invites.Clear();
        _pings.Clear();
        _lastPingTick.Clear();
        _nextId = 1;

        var usedFactions = new HashSet<int>();
        foreach (var c in saved)
        {
            var validMembers = new List<int>();
            for (int i = 0; i < c.Members.Count; i++)
            {
                if (usedFactions.Add(c.Members[i])) validMembers.Add(c.Members[i]);
            }

            if (validMembers.Count == 0) continue;

            int lead = validMembers.Contains(c.LeadFaction) ? c.LeadFaction : validMembers[0];
            int id = c.Id > 0 ? c.Id : _nextId;
            if (id >= _nextId) _nextId = id + 1;

            var restored = new Coalition
            {
                Id = id,
                Name = c.Name,
                LeadFaction = lead,
                CreatedTick = c.CreatedTick,
            };
            restored.Members.AddRange(validMembers);
            _coalitions.Add(restored);
        }

        SyncRelations(relations);
        Version++;
    }

    /// <summary>
    /// Adds persistent coalition state to the world's state hash (contributes nothing when no coalitions exist so single-player hashes stay identical).
    /// </summary>
    internal void Hash(ref StateHasher h)
    {
        if (_coalitions.Count == 0) return;

        h.Add(0x436F616C);
        h.Add(_coalitions.Count);
        for (int i = 0; i < _coalitions.Count; i++) _coalitions[i].Hash(ref h);
    }

    #endregion

    #region Helpers

    /// <summary>
    /// Whether <paramref name="coalition"/> has reached the configured server cap (0 = unlimited).
    /// </summary>
    static bool AtCap(World world, Coalition coalition)
    {
        int max = world.Settings.Server?.MaxCoalitionFactions ?? 0;
        return max > 0 && coalition.Members.Count >= Math.Max(2, max);
    }

    /// <summary>
    /// Whether <paramref name="faction"/> is at war with any member of <paramref name="coalition"/>.
    /// </summary>
    static bool HasWarConflict(FactionRelations relations, Coalition coalition, int faction)
    {
        for (int i = 0; i < coalition.Members.Count; i++)
        {
            if (relations.Treaty(coalition.Members[i], faction) == FactionTreaty.War) return true;
        }

        return false;
    }

    /// <summary>
    /// Whether <paramref name="faction"/> is a started, non-dissolved human faction.
    /// </summary>
    static bool IsActiveFaction(World world, int faction) =>
        world.Players.Of(faction) is { Exists: true, Dissolved: false };

    /// <summary>
    /// Trims and bounds a coalition name, falling back to the founder's name if empty.
    /// </summary>
    static string SanitizeName(string raw, string fallback)
    {
        string trimmed = (raw ?? "").Trim();
        if (trimmed.Length == 0) trimmed = Loc.Tr("{1} Coalition", fallback);
        return trimmed.Length > MaxNameLength ? trimmed[..MaxNameLength] : trimmed;
    }

    /// <summary>
    /// Posts <paramref name="message"/> to every member faction of <paramref name="coalition"/>.
    /// </summary>
    static void NotifyMembers(World world, Coalition coalition, string message)
    {
        for (int i = 0; i < coalition.Members.Count; i++)
        {
            if (world.Players.Of(coalition.Members[i]) is { } f) world.Post(f, message);
        }
    }

    /// <summary>
    /// Display name of <paramref name="faction"/>.
    /// </summary>
    static string Label(PopulationData data, PlayerFaction faction) => ClanMembership.FactionLabel(data, faction);

    #endregion
}
