using System.Diagnostics;
using Meitou.Data.Gameplay;
using Meitou.Game.Ui;
using Meitou.Simulation;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement.Formations;
using Meitou.Simulation.Player;
using Meitou.Simulation.Production;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Game.Host.Replica;

/// <summary>
/// Local echo of squad management, faction rename, building/outpost settings, and map pin edits on a replica (docs/replication.md "Responsiveness").
/// Each domain stores absolute overrides computed against the currently shown snapshot so rapid edits never double-apply or flicker, settling once
/// the interpolated shown frame catches up past the command's ping tick.
/// </summary>
sealed class ManagementEcho
{
    #region Pending

    /// <summary>
    /// Predicted player squad list, active squad, and head counts.
    /// </summary>
    sealed record SquadsOverride(IReadOnlyList<SquadView> Squads, int? ActiveSquad, int FactionHeads, int CappedHeads, uint Ping, long SentAt);

    /// <summary>
    /// Predicted character squad reassignment or dismissal.
    /// </summary>
    sealed record CharacterSquadOverride(int SquadId, bool Dismissed, uint Ping, long SentAt);

    /// <summary>
    /// Predicted faction display name override.
    /// </summary>
    sealed record FactionNameOverride(string Name, uint Ping, long SentAt);

    /// <summary>
    /// Predicted faction 3-letter tag override.
    /// </summary>
    sealed record FactionTagOverride(string? Tag, uint Ping, long SentAt);

    /// <summary>
    /// Pending local edits to one building site.
    /// </summary>
    sealed class BuildingPatch
    {
        /// <summary>
        /// Pending paused flag, if changed.
        /// </summary>
        public bool? Paused { get; set; }

        /// <summary>
        /// Pending custom name (wrapped so null clears custom name).
        /// </summary>
        public (bool Set, string? Value) CustomName { get; set; }

        /// <summary>
        /// Pending public flag, if changed.
        /// </summary>
        public bool? Public { get; set; }

        /// <summary>
        /// Pending public-use flag, if changed.
        /// </summary>
        public bool? PublicUse { get; set; }

        /// <summary>
        /// Pending entry access tier, if changed.
        /// </summary>
        public AccessTier? EntryAccess { get; set; }

        /// <summary>
        /// Pending use access tier, if changed.
        /// </summary>
        public AccessTier? UseAccess { get; set; }

        /// <summary>
        /// Pending trade access tier, if changed.
        /// </summary>
        public AccessTier? TradeAccess { get; set; }

        /// <summary>
        /// Ping token of the latest edit to this site.
        /// </summary>
        public uint Ping { get; set; }

        /// <summary>
        /// Send timestamp of the latest edit to this site.
        /// </summary>
        public long SentAt { get; set; }
    }

    /// <summary>
    /// Pending local edits to one player outpost.
    /// </summary>
    sealed class OutpostPatch
    {
        /// <summary>
        /// Pending outpost name, if changed.
        /// </summary>
        public string? Name { get; set; }

        /// <summary>
        /// Pending public flag, if changed.
        /// </summary>
        public bool? Public { get; set; }

        /// <summary>
        /// Pending trade visibility, if changed.
        /// </summary>
        public OutpostTradeVisibility? TradeVisibility { get; set; }

        /// <summary>
        /// Pending ally build access, if changed.
        /// </summary>
        public OutpostBuildAccess? AllyBuildAccess { get; set; }

        /// <summary>
        /// Ping token of the latest edit to this outpost.
        /// </summary>
        public uint Ping { get; set; }

        /// <summary>
        /// Send timestamp of the latest edit to this outpost.
        /// </summary>
        public long SentAt { get; set; }
    }

    /// <summary>
    /// Predicted map pin list override.
    /// </summary>
    sealed record MapPinsOverride(IReadOnlyList<MapPin> Pins, uint Ping, long SentAt);

    /// <summary>
    /// First negative synthetic id used for locally predicted squads and map pins before the server assigns a real id.
    /// </summary>
    const int FirstSyntheticId = -1000;

    /// <summary>
    /// Maximum custom pins a single player may keep at once (matching <c>MapPinStore.MaxPinsPerOwner</c>).
    /// </summary>
    const int MaxPinsPerOwner = 50;

    /// <summary>
    /// Maximum character length of a pin label (matching <c>MapPinStore.MaxNameLength</c>).
    /// </summary>
    const int MaxPinNameLength = 48;

    /// <summary>
    /// Number of map pin palette colours (matching <c>MapPinStore.ColourCount</c>).
    /// </summary>
    const int PinColourCount = 5;

    /// <summary>
    /// World map half-extent (matching <c>MapPinStore.MapExtent</c>).
    /// </summary>
    const float MapExtent = 147456f;

    /// <summary>
    /// Next synthetic negative squad id for <see cref="NewSquadCommand"/> previews.
    /// </summary>
    int _nextTempSquadId = FirstSyntheticId;

    /// <summary>
    /// Next synthetic negative pin id for <see cref="AddMapPinCommand"/> previews.
    /// </summary>
    int _nextTempPinId = FirstSyntheticId;

    /// <summary>
    /// Pending squad list override, if any.
    /// </summary>
    SquadsOverride? _squads;

    /// <summary>
    /// Pending character squad or dismissal overrides by character id.
    /// </summary>
    readonly Dictionary<CharacterId, CharacterSquadOverride> _characters = [];

    /// <summary>
    /// Pending faction rename override, if any.
    /// </summary>
    FactionNameOverride? _factionName;

    /// <summary>
    /// Pending faction tag override, if any.
    /// </summary>
    FactionTagOverride? _factionTag;

    /// <summary>
    /// Pending building edits by site id.
    /// </summary>
    readonly Dictionary<string, BuildingPatch> _buildings = new(StringComparer.Ordinal);

    /// <summary>
    /// Pending outpost edits by town number.
    /// </summary>
    readonly Dictionary<int, OutpostPatch> _outposts = [];

    /// <summary>
    /// Pending map pins override, if any.
    /// </summary>
    MapPinsOverride? _mapPins;

    /// <summary>
    /// Whether any management override is active.
    /// </summary>
    public bool Active => _squads is not null || _characters.Count > 0 || _factionName is not null || _factionTag is not null
        || _buildings.Count > 0 || _outposts.Count > 0 || _mapPins is not null;

    /// <summary>
    /// Whether <paramref name="command"/> is a squad, faction, building, outpost, or map pin command this echo predicts locally.
    /// </summary>
    public static bool Echoes(SimCommand command) => command is NewSquadCommand
        or RenameSquadCommand
        or SquadShapeCommand
        or RemoveSquadCommand
        or MoveToSquadCommand
        or ReorderSquadCommand
        or DismissCommand
        or RenameFactionCommand
        or SetFactionTagCommand
        or PauseSite
        or RenameSite
        or SetBuildingPublic
        or SetSitePublicUse
        or SetSiteAccessTier
        or RenameTown
        or SetTownPublic
        or SetTownTradeVisibility
        or SetTownAllyBuildAccess
        or AddMapPinCommand
        or RemoveMapPinCommand
        or UpdateMapPinCommand;

    /// <summary>
    /// Whether <paramref name="command"/> references a synthetic negative squad or map pin id that only exists in local prediction and must not be
    /// sent to the server.
    /// </summary>
    public static bool ReferencesSyntheticId(SimCommand command) => command switch
    {
        RenameSquadCommand c => c.Squad < 0,
        SquadShapeCommand c => c.Squad < 0,
        RemoveSquadCommand c => c.Squad < 0,
        MoveToSquadCommand c => c.Squad < 0,
        ReorderSquadCommand c => c.Squad < 0,
        RemoveMapPinCommand c => c.PinId < 0,
        UpdateMapPinCommand c => c.PinId < 0,
        _ => false,
    };

    /// <summary>
    /// Applies <paramref name="command"/> against <paramref name="shown"/> and records the resulting override.
    /// </summary>
    public bool Add(SimCommand command, uint ping, WorldSnapshot shown)
    {
        long now = Stopwatch.GetTimestamp();
        return command switch
        {
            NewSquadCommand => ApplyNewSquad(ping, now, shown),
            RenameSquadCommand rename => ApplyRenameSquad(rename, ping, now, shown),
            SquadShapeCommand shape => ApplySquadShape(shape, ping, now, shown),
            RemoveSquadCommand remove => ApplyRemoveSquad(remove, ping, now, shown),
            MoveToSquadCommand move => ApplyMoveToSquad(move, ping, now, shown),
            ReorderSquadCommand reorder => ApplyReorderSquad(reorder, ping, now, shown),
            DismissCommand dismiss => ApplyDismiss(dismiss, ping, now, shown),
            RenameFactionCommand rename => ApplyRenameFaction(rename, ping, now, shown),
            SetFactionTagCommand tag => ApplySetFactionTag(tag, ping, now, shown),
            PauseSite pause => ApplyPauseSite(pause, ping, now, shown),
            RenameSite rename => ApplyRenameSite(rename, ping, now, shown),
            SetBuildingPublic open => ApplyBuildingPublic(open, ping, now, shown),
            SetSitePublicUse use => ApplySitePublicUse(use, ping, now, shown),
            SetSiteAccessTier access => ApplySiteAccessTier(access, ping, now, shown),
            RenameTown rename => ApplyRenameTown(rename, ping, now, shown),
            SetTownPublic open => ApplyTownPublic(open, ping, now, shown),
            SetTownTradeVisibility vis => ApplyTownTradeVisibility(vis, ping, now, shown),
            SetTownAllyBuildAccess build => ApplyTownAllyBuildAccess(build, ping, now, shown),
            AddMapPinCommand add => ApplyAddMapPin(add, ping, now, shown),
            RemoveMapPinCommand remove => ApplyRemoveMapPin(remove, ping, now, shown),
            UpdateMapPinCommand update => ApplyUpdateMapPin(update, ping, now, shown),
            _ => false,
        };
    }

    /// <summary>
    /// Drops settled overrides: fast-tracked UI state (squads, faction name, outposts, map pins) against <paramref name="fastTick"/>, and 3D
    /// building overrides against <paramref name="shownTick"/>.
    /// </summary>
    public bool Settle(long fastTick, long shownTick, ReplicaPings pings, double timeoutSeconds)
    {
        bool changed = false;
        if (_squads is { } sq && SeatEcho.Applied(sq.Ping, sq.SentAt, fastTick, pings, timeoutSeconds))
        {
            _squads = null;
            changed = true;
        }

        changed |= EchoMap.Settle(_characters, o => SeatEcho.Applied(o.Ping, o.SentAt, fastTick, pings, timeoutSeconds));

        if (_factionName is { } fn && SeatEcho.Applied(fn.Ping, fn.SentAt, fastTick, pings, timeoutSeconds))
        {
            _factionName = null;
            changed = true;
        }

        if (_factionTag is { } ft && SeatEcho.Applied(ft.Ping, ft.SentAt, fastTick, pings, timeoutSeconds))
        {
            _factionTag = null;
            changed = true;
        }

        changed |= EchoMap.Settle(_buildings, o => SeatEcho.Applied(o.Ping, o.SentAt, shownTick, pings, timeoutSeconds));
        changed |= EchoMap.Settle(_outposts, o => SeatEcho.Applied(o.Ping, o.SentAt, fastTick, pings, timeoutSeconds));

        if (_mapPins is { } pins && SeatEcho.Applied(pins.Ping, pins.SentAt, fastTick, pings, timeoutSeconds))
        {
            _mapPins = null;
            changed = true;
        }

        return changed;
    }

    /// <summary>
    /// Clears all pending management overrides (new world or resync).
    /// </summary>
    public void Clear()
    {
        _squads = null;
        _characters.Clear();
        _factionName = null;
        _factionTag = null;
        _buildings.Clear();
        _outposts.Clear();
        _mapPins = null;
        _nextTempSquadId = FirstSyntheticId;
        _nextTempPinId = FirstSyntheticId;
    }

    #endregion

    #region Showing

    /// <summary>
    /// Patches <paramref name="snapshot"/> with any pending squad, faction, building, outpost, or map pin overrides.
    /// </summary>
    public WorldSnapshot Apply(WorldSnapshot snapshot)
    {
        if (!Active) return snapshot;

        var squads = _squads is { } sq ? sq.Squads : snapshot.PlayerSquads;
        int activeSquad = _squads?.ActiveSquad ?? snapshot.ActiveSquad;
        int factionHeads = _squads?.FactionHeads ?? snapshot.FactionHeads;
        int cappedHeads = _squads?.CappedHeads ?? snapshot.CappedHeads;
        var characters = PatchCharacters(snapshot);
        var (viewer, humanFactions) = PatchFactionName(snapshot);
        var (buildings, inspected, craftStations) = PatchBuildings(snapshot);
        var outposts = PatchOutposts(snapshot);
        var mapPins = _mapPins is { } mp ? mp.Pins : snapshot.MapPins;

        bool changed = !ReferenceEquals(squads, snapshot.PlayerSquads)
            || activeSquad != snapshot.ActiveSquad
            || factionHeads != snapshot.FactionHeads
            || cappedHeads != snapshot.CappedHeads
            || characters is not null
            || !ReferenceEquals(viewer, snapshot.Viewer)
            || humanFactions is not null
            || buildings is not null
            || !ReferenceEquals(inspected, snapshot.InspectedBuilding)
            || craftStations is not null
            || outposts is not null
            || !ReferenceEquals(mapPins, snapshot.MapPins);
        if (!changed) return snapshot;

        return snapshot with
        {
            PlayerSquads = squads,
            ActiveSquad = activeSquad,
            FactionHeads = factionHeads,
            CappedHeads = cappedHeads,
            Characters = characters ?? snapshot.Characters,
            Viewer = viewer,
            HumanFactions = humanFactions ?? snapshot.HumanFactions,
            Buildings = buildings ?? snapshot.Buildings,
            InspectedBuilding = inspected,
            CraftStations = craftStations ?? snapshot.CraftStations,
            Outposts = outposts ?? snapshot.Outposts,
            MapPins = mapPins,
        };
    }

    /// <summary>
    /// Applies pending character squad id and dismissal overrides.
    /// </summary>
    CharacterSnapshot[]? PatchCharacters(WorldSnapshot snapshot)
    {
        if (_characters.Count == 0) return null;

        CharacterSnapshot[]? chars = null;
        for (int i = 0; i < snapshot.Characters.Count; i++)
        {
            var c = snapshot.Characters[i];
            if (!_characters.TryGetValue(c.Id, out var over)) continue;

            if (over.Dismissed)
            {
                if (!c.IsPlayer && !c.Selected && !c.FirstSelected) continue;

                chars ??= [.. snapshot.Characters];
                var copy = c.Copy();
                copy.IsPlayer = false;
                copy.Selected = false;
                copy.FirstSelected = false;
                copy.SquadId = -1;
                chars[i] = copy;
            }
            else if (c.SquadId != over.SquadId)
            {
                chars ??= [.. snapshot.Characters];
                var copy = c.Copy();
                copy.SquadId = over.SquadId;
                chars[i] = copy;
            }
        }

        return chars;
    }

    /// <summary>
    /// Applies pending faction name and tag overrides onto <see cref="WorldSnapshot.Viewer"/> and <see cref="WorldSnapshot.HumanFactions"/>.
    /// </summary>
    (SeatView Viewer, HumanFactionView[]? HumanFactions) PatchFactionName(WorldSnapshot snapshot)
    {
        if (_factionName is null && _factionTag is null) return (snapshot.Viewer, null);

        var viewer = snapshot.Viewer;
        if (_factionName is { } fn && viewer.FactionName != fn.Name) viewer = viewer with { FactionName = fn.Name };
        if (_factionTag is { } ft && viewer.FactionTag != ft.Tag) viewer = viewer with { FactionTag = ft.Tag };

        HumanFactionView[]? factions = null;
        for (int i = 0; i < snapshot.HumanFactions.Count; i++)
        {
            var f = snapshot.HumanFactions[i];
            if (f.Index != snapshot.Viewer.Faction) continue;

            var updated = f;
            if (_factionName is { } n && updated.Name != n.Name) updated = updated with { Name = n.Name };
            if (_factionTag is { } t && updated.Tag != t.Tag) updated = updated with { Tag = t.Tag };
            if (updated == f) continue;

            factions ??= [.. snapshot.HumanFactions];
            factions[i] = updated;
        }

        return (viewer, factions);
    }

    /// <summary>
    /// Applies pending building edits onto <see cref="WorldSnapshot.Buildings"/>, <see cref="WorldSnapshot.InspectedBuilding"/>, and
    /// <see cref="WorldSnapshot.CraftStations"/>.
    /// </summary>
    (BuildingSnapshot[]? Buildings, Simulation.Locks.BuildingDetail? Inspected, CraftStationView[]? CraftStations) PatchBuildings(
        WorldSnapshot snapshot)
    {
        if (_buildings.Count == 0) return (null, snapshot.InspectedBuilding, null);

        BuildingSnapshot[]? buildings = null;
        for (int i = 0; i < snapshot.Buildings.Count; i++)
        {
            var b = snapshot.Buildings[i];
            if (!_buildings.TryGetValue(b.Id, out var patch)) continue;

            var updated = ApplyBuildingPatch(b, patch);
            if (ReferenceEquals(updated, b)) continue;

            buildings ??= [.. snapshot.Buildings];
            buildings[i] = updated;
        }

        var inspected = snapshot.InspectedBuilding;
        if (inspected is { } detail && _buildings.TryGetValue(detail.Instance, out var detailPatch))
        {
            var nextName = detailPatch.CustomName.Set ? detailPatch.CustomName.Value : detail.CustomName;
            var nextPub = detailPatch.Public ?? detail.Public;
            var nextEntry = detailPatch.EntryAccess ?? detail.EntryAccess;
            if (nextName != detail.CustomName || nextPub != detail.Public || nextEntry != detail.EntryAccess)
                inspected = detail with { CustomName = nextName, Public = nextPub, EntryAccess = nextEntry };
        }

        CraftStationView[]? stations = null;
        for (int i = 0; i < snapshot.CraftStations.Count; i++)
        {
            var s = snapshot.CraftStations[i];
            if (!_buildings.TryGetValue(s.Site, out var patch) || !patch.CustomName.Set || patch.CustomName.Value is not { Length: > 0 } name)
                continue;
            if (s.Name == name) continue;

            stations ??= [.. snapshot.CraftStations];
            stations[i] = s with { Name = name };
        }

        return (buildings, inspected, stations);
    }

    /// <summary>
    /// Applies <paramref name="patch"/> to <paramref name="b"/>, returning <paramref name="b"/> unchanged if nothing differs.
    /// </summary>
    static BuildingSnapshot ApplyBuildingPatch(BuildingSnapshot b, BuildingPatch patch)
    {
        bool paused = patch.Paused ?? b.Paused;
        string? customName = patch.CustomName.Set ? patch.CustomName.Value : b.CustomName;
        bool pub = patch.Public ?? b.Public;
        bool pubUse = patch.PublicUse ?? b.PublicUse;
        var entry = patch.EntryAccess ?? b.EntryAccess;
        var use = patch.UseAccess ?? b.UseAccess;
        var trade = patch.TradeAccess ?? b.TradeAccess;

        if (paused == b.Paused && customName == b.CustomName && pub == b.Public && pubUse == b.PublicUse
            && entry == b.EntryAccess && use == b.UseAccess && trade == b.TradeAccess)
        {
            return b;
        }

        return b with
        {
            Paused = paused,
            CustomName = customName,
            Public = pub,
            PublicUse = pubUse,
            EntryAccess = entry,
            UseAccess = use,
            TradeAccess = trade,
        };
    }

    /// <summary>
    /// Applies pending outpost edits onto <see cref="WorldSnapshot.Outposts"/>.
    /// </summary>
    OutpostSnapshot[]? PatchOutposts(WorldSnapshot snapshot)
    {
        if (_outposts.Count == 0) return null;

        OutpostSnapshot[]? outposts = null;
        for (int i = 0; i < snapshot.Outposts.Count; i++)
        {
            var o = snapshot.Outposts[i];
            if (!_outposts.TryGetValue(o.Number, out var patch)) continue;

            string name = patch.Name ?? o.Name;
            bool pub = patch.Public ?? o.Public;
            var vis = patch.TradeVisibility ?? o.TradeVisibility;
            var allyBuild = patch.AllyBuildAccess ?? o.AllyBuildAccess;
            if (name == o.Name && pub == o.Public && vis == o.TradeVisibility && allyBuild == o.AllyBuildAccess) continue;

            outposts ??= [.. snapshot.Outposts];
            outposts[i] = o with { Name = name, Public = pub, TradeVisibility = vis, AllyBuildAccess = allyBuild };
        }

        return outposts;
    }

    #endregion

    #region Squads & Faction

    /// <summary>
    /// Echoes <see cref="NewSquadCommand"/> by appending a preview empty squad with a synthetic negative id when below the squad cap.
    /// </summary>
    bool ApplyNewSquad(uint ping, long now, WorldSnapshot shown)
    {
        int maxSquads = shown.Viewer.Mode == PlayerMode.SharedCoop && shown.Rules.CoopMaxSquads > 0
            ? shown.Rules.CoopMaxSquads
            : shown.Rules.Body?.MaxSquads ?? 10;
        if (shown.PlayerSquads.Count >= maxSquads) return false;

        string factionName = shown.Viewer.FactionName is { Length: > 0 } fn ? fn : "Nameless";
        int n = shown.PlayerSquads.Count;
        while (shown.PlayerSquads.Any(s => s.Name == $"{factionName}_{n}")) n++;

        var list = new List<SquadView>(shown.PlayerSquads.Count + 1);
        list.AddRange(shown.PlayerSquads);
        list.Add(new SquadView(_nextTempSquadId--, $"{factionName}_{n}", []));
        _squads = new SquadsOverride(list, _squads?.ActiveSquad, shown.FactionHeads, shown.CappedHeads, ping, now);
        return true;
    }

    /// <summary>
    /// Echoes <see cref="RenameSquadCommand"/> for a controllable squad.
    /// </summary>
    bool ApplyRenameSquad(RenameSquadCommand rename, uint ping, long now, WorldSnapshot shown)
    {
        int idx = FindControllableSquad(shown, rename.Squad);
        if (idx < 0) return false;

        string next = rename.Name.Length > SquadManagement.NameLength ? rename.Name[..SquadManagement.NameLength] : rename.Name;
        var list = new List<SquadView>(shown.PlayerSquads);
        list[idx] = list[idx] with { Name = next };
        _squads = new SquadsOverride(list, _squads?.ActiveSquad, shown.FactionHeads, shown.CappedHeads, ping, now);
        return true;
    }

    /// <summary>
    /// Echoes <see cref="SquadShapeCommand"/> for a controllable squad.
    /// </summary>
    bool ApplySquadShape(SquadShapeCommand shape, uint ping, long now, WorldSnapshot shown)
    {
        int idx = FindControllableSquad(shown, shape.Squad);
        if (idx < 0) return false;

        var cur = shown.PlayerSquads[idx];
        var nextShape = shape.Shape is { } chosen && Enum.IsDefined(chosen) ? chosen : cur.Shape;
        bool nextAhead = shape.LeaderAhead ?? cur.LeaderAhead;
        if (nextShape == cur.Shape && nextAhead == cur.LeaderAhead) return false;

        var list = new List<SquadView>(shown.PlayerSquads);
        list[idx] = cur with { Shape = nextShape, LeaderAhead = nextAhead };
        _squads = new SquadsOverride(list, _squads?.ActiveSquad, shown.FactionHeads, shown.CappedHeads, ping, now);
        return true;
    }

    /// <summary>
    /// Echoes <see cref="RemoveSquadCommand"/> for an empty controllable squad when more than one squad exists.
    /// </summary>
    bool ApplyRemoveSquad(RemoveSquadCommand remove, uint ping, long now, WorldSnapshot shown)
    {
        int idx = FindControllableSquad(shown, remove.Squad);
        if (idx < 0 || shown.PlayerSquads.Count <= 1 || shown.PlayerSquads[idx].Members.Count > 0) return false;

        var list = new List<SquadView>(shown.PlayerSquads);
        list.RemoveAt(idx);
        int? active = _squads?.ActiveSquad;
        if ((active ?? shown.ActiveSquad) == remove.Squad)
            active = PickNextActive(list, shown);

        _squads = new SquadsOverride(list, active, shown.FactionHeads, shown.CappedHeads, ping, now);
        return true;
    }

    /// <summary>
    /// Echoes <see cref="MoveToSquadCommand"/> mirroring <see cref="SquadManagement"/> (same-squad reorder, cross-squad move, or Shift swap).
    /// </summary>
    bool ApplyMoveToSquad(MoveToSquadCommand move, uint ping, long now, WorldSnapshot shown)
    {
        int targetIdx = FindControllableSquad(shown, move.Squad);
        if (targetIdx < 0) return false;

        int sourceIdx = -1, from = -1;
        for (int i = 0; i < shown.PlayerSquads.Count; i++)
        {
            int pos = IndexOfMember(shown.PlayerSquads[i].Members, move.Character);
            if (pos >= 0)
            {
                sourceIdx = i;
                from = pos;
                break;
            }
        }

        if (sourceIdx < 0 || !Controls(shown, shown.PlayerSquads[sourceIdx])) return false;

        var source = shown.PlayerSquads[sourceIdx];
        var target = shown.PlayerSquads[targetIdx];
        int maxSize = shown.Viewer.Mode == PlayerMode.SharedCoop && shown.Rules.CoopMaxSquadSize > 0
            ? shown.Rules.CoopMaxSquadSize
            : shown.Rules.Body?.MaxSquadSize ?? 20;

        bool atMember = move.Index >= 0 && move.Index < target.Members.Count;
        if (!move.Swap && sourceIdx != targetIdx && target.Members.Count >= maxSize) return false;

        var list = new List<SquadView>(shown.PlayerSquads);
        if (move.Swap && atMember)
        {
            var other = target.Members[move.Index];
            if (sourceIdx == targetIdx)
            {
                var members = new List<CharacterId>(source.Members);
                (members[from], members[move.Index]) = (other, move.Character);
                list[sourceIdx] = WithMembers(source, members);
            }
            else
            {
                var srcMembers = new List<CharacterId>(source.Members);
                var dstMembers = new List<CharacterId>(target.Members);
                srcMembers[from] = other;
                dstMembers[move.Index] = move.Character;
                list[sourceIdx] = WithMembers(source, srcMembers);
                list[targetIdx] = WithMembers(target, dstMembers);
                _characters[other] = new CharacterSquadOverride(source.Id, Dismissed: false, ping, now);
                _characters[move.Character] = new CharacterSquadOverride(target.Id, Dismissed: false, ping, now);
            }
        }
        else if (sourceIdx == targetIdx)
        {
            var members = new List<CharacterId>(source.Members);
            members.RemoveAt(from);
            int at = move.Index < 0 || move.Index > members.Count ? members.Count : move.Index;
            members.Insert(at, move.Character);
            list[sourceIdx] = WithMembers(source, members);
        }
        else
        {
            var srcMembers = new List<CharacterId>(source.Members);
            var dstMembers = new List<CharacterId>(target.Members);
            srcMembers.RemoveAt(from);
            int at = move.Index < 0 || move.Index > dstMembers.Count ? dstMembers.Count : move.Index;
            dstMembers.Insert(at, move.Character);
            list[sourceIdx] = WithMembers(source, srcMembers);
            list[targetIdx] = WithMembers(target, dstMembers);
            _characters[move.Character] = new CharacterSquadOverride(target.Id, Dismissed: false, ping, now);
        }

        _squads = new SquadsOverride(list, _squads?.ActiveSquad, shown.FactionHeads, shown.CappedHeads, ping, now);
        return true;
    }

    /// <summary>
    /// Echoes <see cref="ReorderSquadCommand"/> by moving the squad to its new position in <see cref="WorldSnapshot.PlayerSquads"/>.
    /// </summary>
    bool ApplyReorderSquad(ReorderSquadCommand reorder, uint ping, long now, WorldSnapshot shown)
    {
        int idx = FindControllableSquad(shown, reorder.Squad);
        if (idx < 0) return false;

        var list = new List<SquadView>(shown.PlayerSquads);
        var moved = list[idx];
        list.RemoveAt(idx);
        int at = reorder.Index < 0 || reorder.Index > list.Count ? list.Count : reorder.Index;
        list.Insert(at, moved);
        _squads = new SquadsOverride(list, _squads?.ActiveSquad, shown.FactionHeads, shown.CappedHeads, ping, now);
        return true;
    }

    /// <summary>
    /// Echoes <see cref="DismissCommand"/> when more than one faction member remains and the character's squad is controllable.
    /// </summary>
    bool ApplyDismiss(DismissCommand dismiss, uint ping, long now, WorldSnapshot shown)
    {
        if (shown.FactionHeads <= 1) return false;

        int squadIdx = -1, memberIdx = -1;
        for (int i = 0; i < shown.PlayerSquads.Count; i++)
        {
            int pos = IndexOfMember(shown.PlayerSquads[i].Members, dismiss.Character);
            if (pos >= 0)
            {
                squadIdx = i;
                memberIdx = pos;
                break;
            }
        }

        if (squadIdx < 0 || !Controls(shown, shown.PlayerSquads[squadIdx])) return false;

        var list = new List<SquadView>(shown.PlayerSquads);
        var members = new List<CharacterId>(list[squadIdx].Members);
        members.RemoveAt(memberIdx);
        list[squadIdx] = WithMembers(list[squadIdx], members);

        int? active = _squads?.ActiveSquad;
        if (members.Count == 0 && (active ?? shown.ActiveSquad) == list[squadIdx].Id)
            active = PickNextActive(list, shown);

        _characters[dismiss.Character] = new CharacterSquadOverride(-1, Dismissed: true, ping, now);
        _squads = new SquadsOverride(list, active, shown.FactionHeads - 1, Math.Max(0, shown.CappedHeads - 1), ping, now);
        return true;
    }

    /// <summary>
    /// Echoes <see cref="RenameFactionCommand"/> onto the viewer and human faction list.
    /// </summary>
    bool ApplyRenameFaction(RenameFactionCommand rename, uint ping, long now, WorldSnapshot shown)
    {
        if (!shown.Viewer.Exists || string.IsNullOrWhiteSpace(rename.Name)) return false;

        string name = rename.Name.Length > PlayerSystem.FactionNameLength ? rename.Name[..PlayerSystem.FactionNameLength] : rename.Name;
        if (name == shown.Viewer.FactionName) return false;

        _factionName = new FactionNameOverride(name, ping, now);
        return true;
    }

    /// <summary>
    /// Echoes <see cref="SetFactionTagCommand"/> onto the viewer and human faction list.
    /// </summary>
    bool ApplySetFactionTag(SetFactionTagCommand command, uint ping, long now, WorldSnapshot shown)
    {
        if (!shown.Viewer.Exists) return false;

        string? tag = PlayerSystem.NormalizeFactionTag(command.Tag);
        if (tag == shown.Viewer.FactionTag) return false;

        _factionTag = new FactionTagOverride(tag, ping, now);
        return true;
    }

    /// <summary>
    /// Index of controllable squad <paramref name="squadId"/> in <paramref name="shown"/>, or -1.
    /// </summary>
    static int FindControllableSquad(WorldSnapshot shown, int squadId)
    {
        if (squadId < 0) return -1;

        for (int i = 0; i < shown.PlayerSquads.Count; i++)
        {
            if (shown.PlayerSquads[i].Id == squadId)
                return Controls(shown, shown.PlayerSquads[i]) ? i : -1;
        }

        return -1;
    }

    /// <summary>
    /// Whether the viewer seat controls <paramref name="squad"/>.
    /// </summary>
    static bool Controls(WorldSnapshot shown, SquadView squad) =>
        squad.ControlledBy(shown.Viewer.SeatId, ClanSection.OwnsFaction(shown));

    /// <summary>
    /// Index of <paramref name="character"/> in <paramref name="members"/>, or -1.
    /// </summary>
    static int IndexOfMember(IReadOnlyList<CharacterId> members, CharacterId character)
    {
        for (int i = 0; i < members.Count; i++)
            if (members[i] == character) return i;

        return -1;
    }

    /// <summary>
    /// Updates <paramref name="squad"/>'s members and leader (first member, or none).
    /// </summary>
    static SquadView WithMembers(SquadView squad, List<CharacterId> members) =>
        squad with { Members = members, Leader = members.Count > 0 ? members[0] : CharacterId.None };

    /// <summary>
    /// First controllable squad with members in <paramref name="squads"/>, else the first controllable squad, else -1.
    /// </summary>
    static int PickNextActive(List<SquadView> squads, WorldSnapshot shown)
    {
        int fallback = -1;
        for (int i = 0; i < squads.Count; i++)
        {
            if (!Controls(shown, squads[i])) continue;
            if (squads[i].Members.Count > 0) return squads[i].Id;
            if (fallback < 0) fallback = squads[i].Id;
        }

        return fallback;
    }

    #endregion

    #region Buildings, Outposts & Map Pins

    /// <summary>
    /// Echoes <see cref="PauseSite"/> on a player-owned building (following <see cref="BuildingSnapshot.WallParent"/>).
    /// </summary>
    bool ApplyPauseSite(PauseSite pause, uint ping, long now, WorldSnapshot shown)
    {
        var site = FindBuilding(shown, pause.Site);
        if (site is null) return false;
        if (site.WallParent is { } parent && FindBuilding(shown, parent) is { } root) site = root;
        if (site.Owner != shown.Viewer.Faction) return false;

        var patch = PatchBuilding(site.Id, ping, now);
        patch.Paused = pause.Paused;
        return true;
    }

    /// <summary>
    /// Echoes <see cref="RenameSite"/> on a player-owned building or owned town house.
    /// </summary>
    bool ApplyRenameSite(RenameSite rename, uint ping, long now, WorldSnapshot shown)
    {
        bool owns = FindBuilding(shown, rename.Site) is { } b && b.Owner == shown.Viewer.Faction
            || shown.InspectedBuilding is { Owned: true } detail && detail.Instance == rename.Site;
        if (!owns) return false;

        var patch = PatchBuilding(rename.Site, ping, now);
        patch.CustomName = (true, RenameSite.Clean(rename.Name));
        return true;
    }

    /// <summary>
    /// Echoes <see cref="SetBuildingPublic"/> on a player-owned building or owned town house.
    /// </summary>
    bool ApplyBuildingPublic(SetBuildingPublic open, uint ping, long now, WorldSnapshot shown)
    {
        bool owns = FindBuilding(shown, open.Building) is { } b && b.Owner == shown.Viewer.Faction
            || shown.InspectedBuilding is { Owned: true } detail && detail.Instance == open.Building;
        if (!owns) return false;

        var patch = PatchBuilding(open.Building, ping, now);
        patch.Public = open.Public;
        return true;
    }

    /// <summary>
    /// Echoes <see cref="SetSitePublicUse"/> on a player-owned building with a machine.
    /// </summary>
    bool ApplySitePublicUse(SetSitePublicUse use, uint ping, long now, WorldSnapshot shown)
    {
        if (FindBuilding(shown, use.Site) is not { } b || b.Owner != shown.Viewer.Faction) return false;

        var patch = PatchBuilding(use.Site, ping, now);
        patch.PublicUse = use.PublicUse;
        return true;
    }

    /// <summary>
    /// Echoes <see cref="SetSiteAccessTier"/> on a player-owned building or owned town house.
    /// </summary>
    bool ApplySiteAccessTier(SetSiteAccessTier access, uint ping, long now, WorldSnapshot shown)
    {
        if (!Enum.IsDefined(access.Tier)) return false;

        bool owns = FindBuilding(shown, access.Site) is { } b && b.Owner == shown.Viewer.Faction
            || shown.InspectedBuilding is { Owned: true } detail && detail.Instance == access.Site;
        if (!owns) return false;

        var patch = PatchBuilding(access.Site, ping, now);
        switch (access.Target)
        {
            case AccessTarget.Entry: patch.EntryAccess = access.Tier; break;
            case AccessTarget.Use: patch.UseAccess = access.Tier; break;
            case AccessTarget.Trade: patch.TradeAccess = access.Tier; break;
            default: return false;
        }

        return true;
    }

    /// <summary>
    /// Echoes <see cref="RenameTown"/> on a player-owned outpost.
    /// </summary>
    bool ApplyRenameTown(RenameTown rename, uint ping, long now, WorldSnapshot shown)
    {
        if (!OwnsOutpost(shown, rename.Town)) return false;

        string clean = RenameTown.Clean(rename.Name);
        if (clean.Length == 0) return false;

        var patch = PatchOutpost(rename.Town, ping, now);
        patch.Name = clean;
        return true;
    }

    /// <summary>
    /// Echoes <see cref="SetTownPublic"/> on a player-owned outpost.
    /// </summary>
    bool ApplyTownPublic(SetTownPublic open, uint ping, long now, WorldSnapshot shown)
    {
        if (!OwnsOutpost(shown, open.Town)) return false;

        var patch = PatchOutpost(open.Town, ping, now);
        patch.Public = open.Public;
        return true;
    }

    /// <summary>
    /// Echoes <see cref="SetTownTradeVisibility"/> on a player-owned outpost.
    /// </summary>
    bool ApplyTownTradeVisibility(SetTownTradeVisibility vis, uint ping, long now, WorldSnapshot shown)
    {
        if (!OwnsOutpost(shown, vis.Town)) return false;

        var patch = PatchOutpost(vis.Town, ping, now);
        patch.TradeVisibility = vis.Visibility;
        return true;
    }

    /// <summary>
    /// Echoes <see cref="SetTownAllyBuildAccess"/> on a player-owned outpost.
    /// </summary>
    bool ApplyTownAllyBuildAccess(SetTownAllyBuildAccess build, uint ping, long now, WorldSnapshot shown)
    {
        if (!Enum.IsDefined(build.Access) || !OwnsOutpost(shown, build.Town)) return false;

        var patch = PatchOutpost(build.Town, ping, now);
        patch.AllyBuildAccess = build.Access;
        return true;
    }

    /// <summary>
    /// Echoes <see cref="AddMapPinCommand"/> with a synthetic negative id until the server assigns the real id.
    /// </summary>
    bool ApplyAddMapPin(AddMapPinCommand add, uint ping, long now, WorldSnapshot shown)
    {
        if (!shown.Viewer.Exists || shown.MapPins.Count >= MaxPinsPerOwner) return false;

        string name = CleanPinName(add.Name);
        var scope = Enum.IsDefined(add.Scope) ? add.Scope : MapPinScope.Private;
        int colour = Math.Clamp(add.ColourIndex, 0, PinColourCount - 1);
        float x = float.IsFinite(add.X) ? Math.Clamp(add.X, -MapExtent, MapExtent) : 0;
        float z = float.IsFinite(add.Z) ? Math.Clamp(add.Z, -MapExtent, MapExtent) : 0;
        string ownerName = shown.Players.FirstOrDefault(p => p.Seat == shown.Viewer.SeatId).Name ?? "";

        var pins = new List<MapPin>(shown.MapPins.Count + 1);
        pins.AddRange(shown.MapPins);
        pins.Add(new MapPin(_nextTempPinId--, name, x, z, scope, shown.Viewer.Faction, "", ownerName, colour));
        _mapPins = new MapPinsOverride(pins, ping, now);
        return true;
    }

    /// <summary>
    /// Echoes <see cref="RemoveMapPinCommand"/> by removing the matching pin from <see cref="WorldSnapshot.MapPins"/>.
    /// </summary>
    bool ApplyRemoveMapPin(RemoveMapPinCommand remove, uint ping, long now, WorldSnapshot shown)
    {
        int idx = -1;
        for (int i = 0; i < shown.MapPins.Count; i++)
            if (shown.MapPins[i].Id == remove.PinId) { idx = i; break; }
        if (idx < 0) return false;

        var pins = new List<MapPin>(shown.MapPins);
        pins.RemoveAt(idx);
        _mapPins = new MapPinsOverride(pins, ping, now);
        return true;
    }

    /// <summary>
    /// Echoes <see cref="UpdateMapPinCommand"/> by updating the matching pin's name, scope, and colour.
    /// </summary>
    bool ApplyUpdateMapPin(UpdateMapPinCommand update, uint ping, long now, WorldSnapshot shown)
    {
        int idx = -1;
        for (int i = 0; i < shown.MapPins.Count; i++)
            if (shown.MapPins[i].Id == update.PinId) { idx = i; break; }
        if (idx < 0) return false;

        var pin = shown.MapPins[idx];
        var scope = Enum.IsDefined(update.Scope) ? update.Scope : pin.Scope;
        int colour = Math.Clamp(update.ColourIndex, 0, PinColourCount - 1);
        var pins = new List<MapPin>(shown.MapPins);
        pins[idx] = pin with { Name = CleanPinName(update.Name), Scope = scope, ColourIndex = colour };
        _mapPins = new MapPinsOverride(pins, ping, now);
        return true;
    }

    /// <summary>
    /// Cleans a map pin label matching <c>MapPinStore.CleanName</c>.
    /// </summary>
    static string CleanPinName(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return "Pin";

        string trimmed = new string([.. raw.Where(c => !char.IsControl(c))]).Trim();
        if (trimmed.Length == 0) return "Pin";
        return trimmed.Length > MaxPinNameLength ? trimmed[..MaxPinNameLength] : trimmed;
    }

    /// <summary>
    /// Finds building <paramref name="site"/> in <paramref name="shown"/>, or null.
    /// </summary>
    static BuildingSnapshot? FindBuilding(WorldSnapshot shown, string site)
    {
        for (int i = 0; i < shown.Buildings.Count; i++)
            if (shown.Buildings[i].Id == site) return shown.Buildings[i];

        return null;
    }

    /// <summary>
    /// Whether outpost <paramref name="town"/> is owned by the viewer's faction.
    /// </summary>
    static bool OwnsOutpost(WorldSnapshot shown, int town)
    {
        for (int i = 0; i < shown.Outposts.Count; i++)
            if (shown.Outposts[i].Number == town) return shown.Outposts[i].Owner == shown.Viewer.Faction;

        return false;
    }

    /// <summary>
    /// Gets or creates a <see cref="BuildingPatch"/> for <paramref name="site"/> and updates its ping/timestamp.
    /// </summary>
    BuildingPatch PatchBuilding(string site, uint ping, long now)
    {
        if (!_buildings.TryGetValue(site, out var patch))
            _buildings[site] = patch = new BuildingPatch();

        patch.Ping = ping;
        patch.SentAt = now;
        return patch;
    }

    /// <summary>
    /// Gets or creates an <see cref="OutpostPatch"/> for <paramref name="town"/> and updates its ping/timestamp.
    /// </summary>
    OutpostPatch PatchOutpost(int town, uint ping, long now)
    {
        if (!_outposts.TryGetValue(town, out var patch))
            _outposts[town] = patch = new OutpostPatch();

        patch.Ping = ping;
        patch.SentAt = now;
        return patch;
    }

    #endregion
}
