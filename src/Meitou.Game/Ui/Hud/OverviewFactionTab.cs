using System.Globalization;
using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.Ui;
using Meitou.Game.Host;
using Meitou.Game.Ui.Kit;
using Meitou.Localisation;
using Meitou.Simulation;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Overview Tab 1 (FACTION): two-column Faction view with scrollable diverging relation bars on the left (plus multiplayer search, player-faction
/// filter, and expandable member lists), and the editable Faction Nameplate, Meitou-only Faction Colour picker with live 3D NPC and inventory item
/// previews, and Information ledger on the right.
/// </summary>
internal sealed class OverviewFactionTab
{
    #region Relations Filter State

    /// <summary>
    /// Live search query filtering faction names (and player names in multiplayer).
    /// </summary>
    string _search = "";

    /// <summary>
    /// Which multiplayer factions to show. Null includes both kinds.
    /// </summary>
    bool? _playerFilter;

    /// <summary>
    /// Selected relation row, expanded to show members for a player faction. -1 for none.
    /// </summary>
    int _selectedFaction = -1;

    #endregion

    #region Faction Colour State

    /// <summary>
    /// Default primary dye colour shown before the player picks one (burnt crimson).
    /// </summary>
    const int DefaultPrimary = 0x9E2B25;

    /// <summary>
    /// Default secondary dye colour shown before the player picks one (dark warm leather).
    /// </summary>
    const int DefaultSecondary = 0x3B3028;

    /// <summary>
    /// Working primary dye RGB (<c>0xRRGGBB</c>) currently previewed in the colour picker.
    /// </summary>
    int _color1 = DefaultPrimary;

    /// <summary>
    /// Working secondary dye RGB (<c>0xRRGGBB</c>) currently previewed in the colour picker.
    /// </summary>
    int _color2 = DefaultSecondary;

    /// <summary>
    /// Seconds between preview recolours while the picker is dragged (30 per second); otherwise the preview follows the working colours at once.
    /// </summary>
    const float PreviewDragInterval = 1f / 30f;

    /// <summary>
    /// Primary and secondary dye RGB the NPC and item previews show: <see cref="_color1"/> and <see cref="_color2"/>, at most
    /// <see cref="PreviewDragInterval"/> behind while dragging.
    /// </summary>
    int _previewColor1 = DefaultPrimary, _previewColor2 = DefaultSecondary;

    /// <summary>
    /// UI clock time (<see cref="KitMotion.Time"/>) the previews were last recoloured during a drag.
    /// </summary>
    float _previewRecolouredAt = float.NegativeInfinity;

    /// <summary>
    /// Which dye channel the colour picker is currently editing (false: primary, true: secondary).
    /// </summary>
    bool _editingSecondary;

    /// <summary>
    /// Last synced faction colour id from the simulation snapshot (detects save loads or external changes).
    /// </summary>
    string? _syncedFactionColour;

    /// <summary>
    /// Whether the picker has been initialized from the simulation's current faction colour.
    /// </summary>
    bool _colourInitialized;

    /// <summary>
    /// The live 3D NPC preview's stage picture, turned by dragging.
    /// </summary>
    readonly StageView _npcView = new(KitMotion.Id(0x7340u));

    #endregion

    #region Drawing

    /// <summary>
    /// The height of a war and peace line under the member list.
    /// </summary>
    const float DiplomacyRowH = 28f;

    /// <summary>
    /// Right-pane sub-views available in multiplayer.
    /// </summary>
    enum RightMode
    {
        /// <summary>
        /// Faction name, uniform dye colour picker, and Information ledger.
        /// </summary>
        Faction,

        /// <summary>
        /// Clan members, roles, invites, property offers, and Leave faction picker.
        /// </summary>
        Clan,

        /// <summary>
        /// Temporary Coalition management and roster.
        /// </summary>
        Coalition,

        /// <summary>
        /// Active N-to-N Wars and war proposals.
        /// </summary>
        Wars,
    }

    /// <summary>
    /// Active right-pane sub-view in multiplayer.
    /// </summary>
    RightMode _rightMode;

    /// <summary>
    /// Clan members, invites, and Leave faction picker drawn under the Clan sub-tab.
    /// </summary>
    readonly OverviewClanTab _clanPanel = new();

    /// <summary>
    /// Coalition, N-to-N War Room, and Declare War confirmation panel.
    /// </summary>
    readonly OverviewCoalitionPanel _coalitionPanel = new();

    /// <summary>
    /// Selects the Clan right-pane sub-view (used when redirecting from <see cref="ClanTab.Index"/>, such as accepting a clan invite).
    /// </summary>
    internal void OpenClan() => _rightMode = RightMode.Clan;

    /// <summary>
    /// Draws the Faction tab inside <paramref name="r"/>.
    /// </summary>
    public void Draw(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        var snapshot = player.Session.CurrentSnapshot;
        bool clanAvailable = ClanTab.Available(snapshot);
        bool freeClans = snapshot.Viewer.Mode == PlayerMode.FreeClans && FactionWindow.Multiplayer(snapshot);
        player.FactionWindow.Diplomacy.OnOpenDeclareWar = freeClans ? _coalitionPanel.OpenDeclareWar : null;
        if (!freeClans) _coalitionPanel.CloseDeclareWar();

        if ((_rightMode == RightMode.Clan && !clanAvailable)
            || ((_rightMode == RightMode.Coalition || _rightMode == RightMode.Wars) && !freeClans))
        {
            _rightMode = RightMode.Faction;
        }

        float gap = 14f * s;
        float leftW = MathF.Round((r.Width - gap) * 0.44f);
        var leftR = new UiRect(r.X, r.Y, leftW, r.Height);
        var rightR = new UiRect(r.X + leftW + gap, r.Y, r.Width - leftW - gap, r.Height);

        DrawRelationsPane(canvas, player, leftR, s);
        if (clanAvailable || freeClans) DrawMultiplayerRightPane(canvas, player, snapshot, rightR, clanAvailable, freeClans, s);
        else DrawInfoPane(canvas, player, rightR, s);

        if (_coalitionPanel.DeclareWarOpen) _coalitionPanel.DrawDeclareWarModal(canvas, player, snapshot, r, s);
    }

    /// <summary>
    /// Draws the right pane in multiplayer with a compact Faction / Clan / Coalition / Wars selector bar at the top.
    /// </summary>
    void DrawMultiplayerRightPane(KitCanvas canvas, PlayerInterface player, WorldSnapshot snapshot, UiRect r, bool clanAvailable, bool freeClans,
        float s)
    {
        var tabs = new List<(RightMode Mode, string Label)>(4) { (RightMode.Faction, Loc.Tr("Faction")) };
        if (clanAvailable) tabs.Add((RightMode.Clan, Loc.Tr("Members")));

        if (freeClans)
        {
            int inviteCount = snapshot.Viewer.CoalitionInvites.Count(i => i.Expires > snapshot.Tick);
            string coalLabel = inviteCount > 0 ? Loc.Tr("Coalition ({1})", inviteCount) : Loc.Tr("Coalition");
            int warCount = snapshot.ActiveWars.Count + snapshot.Viewer.WarProposals.Count(p => p.Expires > snapshot.Tick);
            string warLabel = warCount > 0 ? Loc.Tr("Wars ({1})", warCount) : Loc.Tr("Wars");
            tabs.Add((RightMode.Coalition, coalLabel));
            tabs.Add((RightMode.Wars, warLabel));
        }

        float tabH = 24f * s;
        float gap = 6f * s;
        float btnW = (r.Width - gap * (tabs.Count - 1)) / tabs.Count;

        for (int i = 0; i < tabs.Count; i++)
        {
            var (mode, label) = tabs[i];
            float x = r.X + i * (btnW + gap);
            float w = i == tabs.Count - 1 ? r.Width - i * (btnW + gap) : btnW;
            if (canvas.ForgedButton(KitMotion.Id(0x73B0u + (uint)mode), new UiRect(x, r.Y, w, tabH), label, selected: _rightMode == mode,
                fontSize: 11f, uppercase: false))
                _rightMode = mode;
        }

        var contentR = new UiRect(r.X, r.Y + tabH + 8f * s, r.Width, MathF.Max(40f, r.Height - tabH - 8f * s));
        switch (_rightMode)
        {
            case RightMode.Clan:
                _clanPanel.Draw(canvas, player, contentR, s);
                break;
            case RightMode.Coalition:
                _coalitionPanel.DrawCoalitionPane(canvas, player, snapshot, contentR, s);
                break;
            case RightMode.Wars:
                _coalitionPanel.DrawWarsPane(canvas, player, snapshot, contentR, s);
                break;
            default:
                DrawInfoPane(canvas, player, contentR, s);
                break;
        }
    }

    /// <summary>
    /// Clears filters for an inspector link. The viewer's faction is listed only in the player filter in multiplayer.
    /// </summary>
    int TakeInspectorTarget(FactionWindow window, WorldSnapshot snapshot, bool multiplayer)
    {
        if (!multiplayer) _playerFilter = null;

        int target = window.InspectorTarget;
        if (target < 0) return -1;

        window.InspectorTarget = -1;
        _search = "";
        _playerFilter = multiplayer && target == snapshot.Viewer.Faction ? true : null;
        _selectedFaction = target;
        _rightMode = RightMode.Faction;

        return target;
    }

    /// <summary>
    /// Draws the left scrollable Relations well with Kenshi's diverging red/green relation bars, numeric standings, and in multiplayer a search bar,
    /// player-faction filter, and clickable player faction rows that expand to list their players.
    /// </summary>
    void DrawRelationsPane(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        float headH = 18f * s;
        MeitouPanelHelpers.DrawSectionHeader(canvas, Loc.Tr("Relations"), new UiRect(r.X, r.Y, r.Width, headH), s);

        var wellR = new UiRect(r.X, r.Y + headH + 5f * s, r.Width, r.Height - headH - 5f * s);
        MeitouPanelHelpers.DrawWarmWell(canvas, wellR, 4f);

        var snapshot = player.Session.CurrentSnapshot;
        bool multiplayer = FactionWindow.Multiplayer(snapshot);
        var humanIds = multiplayer ? BuildHumanFactionSet(snapshot) : null;
        int target = TakeInspectorTarget(player.FactionWindow, snapshot, multiplayer);

        float pad = 8f * s;
        float listTop = wellR.Y + pad;
        if (multiplayer) listTop = DrawMultiplayerFilterBar(canvas, wellR, pad, s);

        var factions = BuildFactionRows(player, snapshot, multiplayer, humanIds);
        if (_selectedFaction >= 0 && !factions.Any(row => row.Faction == _selectedFaction)) _selectedFaction = -1;

        bool showMembers = _selectedFaction >= 0 && humanIds?.Contains(_selectedFaction) == true;

        var listAreaR = new UiRect(wellR.X, listTop, wellR.Width, MathF.Max(20f, wellR.Y + wellR.Height - listTop));
        var innerR = new UiRect(wellR.X + pad, listTop, wellR.Width - pad * 2f - 10f * s, MathF.Max(10f, wellR.Y + wellR.Height - pad - listTop));
        float rowH = 28f * s, rowGap = 4f * s;

        List<SeatListing>? expandedMembers = showMembers ? MembersOf(snapshot, _selectedFaction) : null;
        var diplomacy = showMembers ? player.FactionWindow.Diplomacy.Lines(snapshot, _selectedFaction) : [];
        int unseated = showMembers ? SquadPanel.UnseatedMembersOf(snapshot, _selectedFaction) : 0;
        int memberRows = (expandedMembers?.Count ?? 0) + (unseated > 0 ? 1 : 0);
        float expandedH = expandedMembers is not null ? CardHeight(memberRows, diplomacy.Count, s) + rowGap : 0f;
        float contentH = factions.Count * (rowH + rowGap) + expandedH;

        ulong scrollId = KitMotion.Id(0x7300u);
        if (target >= 0)
        {
            int index = factions.FindIndex(row => row.Faction == target);
            if (index >= 0) canvas.Input.SetScroll(scrollId, index * (rowH + rowGap));
        }

        float scroll = canvas.Input.Scroll(scrollId, listAreaR, contentH, viewHeight: innerR.Height, barPadY: 5f * s, barHitW: 14f * s);

        canvas.Renderer.PushClip(innerR);
        if (factions.Count == 0)
        {
            string empty = multiplayer && (_playerFilter.HasValue || _search.Trim().Length > 0)
                ? Loc.Tr("No matching factions")
                : Loc.Tr("No factions met yet");
            canvas.DrawCenteredText(empty, innerR, 12.5f * s, canvas.Tokens.GreyedBright);
        }
        else
        {
            float y = innerR.Y - scroll;
            for (int i = 0; i < factions.Count; i++)
            {
                var row = factions[i];
                bool isHuman = humanIds is not null && humanIds.Contains(row.Faction);
                bool expanded = row.Faction >= 0 && _selectedFaction == row.Faction;
                var rowR = new UiRect(innerR.X, y, innerR.Width, rowH);

                if (rowR.Y + rowR.Height >= innerR.Y && rowR.Y <= innerR.Y + innerR.Height)
                {
                    int memberCount = isHuman ? SquadPanel.PlayersOf(snapshot, row.Faction) : 0;
                    bool own = row.Faction == snapshot.Viewer.Faction;
                    var look = new RowLook(isHuman, expanded, own, memberCount, DiplomacySection.Tag(snapshot, row.Faction),
                        DiplomacySection.Shown(snapshot, row.Faction));
                    if (DrawRelationRow(canvas, row, rowR, (i & 1) == 1, look, s)) _selectedFaction = expanded ? -1 : row.Faction;
                }

                y += rowH + rowGap;

                if (expanded && expandedMembers is not null)
                {
                    float cardH = CardHeight(memberRows, diplomacy.Count, s);
                    var cardR = new UiRect(innerR.X + 10f * s, y, MathF.Max(40f, innerR.Width - 10f * s), cardH);
                    if (cardR.Y + cardR.Height >= innerR.Y && cardR.Y <= innerR.Y + innerR.Height)
                    {
                        DrawMembersCard(canvas, expandedMembers, unseated, cardR, s);
                        DrawDiplomacy(canvas, player, diplomacy, cardR with { Y = cardR.Y + MemberCardHeight(memberRows, s) }, s);
                    }

                    y += cardH + rowGap;
                }
            }
        }

        canvas.Renderer.PopClip();
        canvas.Scrollbar(scrollId, listAreaR, contentH, innerR.Height, insetRight: 4f, padY: 5f);
    }

    /// <summary>
    /// Draws the multiplayer search bar and All / Players / NPCs filter buttons at the top of the Relations well; returns the Y below them.
    /// </summary>
    float DrawMultiplayerFilterBar(KitCanvas canvas, UiRect wellR, float pad, float s)
    {
        float x = wellR.X + pad;
        float w = wellR.Width - pad * 2f;
        float y = wellR.Y + pad;

        float searchH = 26f * s;
        _search = MeitouPanelHelpers.DrawSearchBox(canvas, KitMotion.Id(0x7301u), KitMotion.Id(0x7302u),
            new UiRect(x, y, w, searchH), _search, Loc.Tr("Search faction or player..."), s);
        y += searchH + 6f * s;

        float btnH = 24f * s;
        float gap = 6f * s;
        float width = (w - 2f * gap) / 3f;
        Filter(0, Loc.Tr("All"), null);
        Filter(1, Loc.Tr("Players"), true);
        Filter(2, Loc.Tr("NPCs"), false);

        void Filter(int index, string label, bool? players)
        {
            var rect = new UiRect(x + index * (width + gap), y, width, btnH);
            if (canvas.ForgedButton(KitMotion.Id(0x7303u + (uint)index), rect, label, selected: _playerFilter == players, fontSize: 11f, uppercase: false))
                _playerFilter = players;
        }

        y += btnH + 7f * s;
        canvas.Rule(x, y, w, soft: true);
        return y + 6f * s;
    }

    /// <summary>
    /// Builds the set of human player faction indices from <paramref name="snapshot"/>.
    /// </summary>
    static HashSet<int> BuildHumanFactionSet(WorldSnapshot snapshot)
    {
        var set = new HashSet<int>();
        for (int i = 0; i < snapshot.HumanFactions.Count; i++) set.Add(snapshot.HumanFactions[i].Index);
        return set;
    }

    /// <summary>
    /// Builds the sorted, arranged, and filtered faction relation rows, ensuring all active player factions appear in multiplayer.
    /// </summary>
    List<FactionListRow> BuildFactionRows(PlayerInterface player, WorldSnapshot snapshot, bool multiplayer, HashSet<int>? humanIds)
    {
        IReadOnlyList<FactionListRow> baseRows = player.FactionWindow.FactionRelations?.Invoke() ?? [];
        if (multiplayer) baseRows = player.FactionWindow.WithPlayerFactions(baseRows, snapshot, includeOwn: _playerFilter == true);

        // A visible character can be inspected before its faction enters the known list, including our own in solo play.
        if ((!multiplayer || _selectedFaction != snapshot.Viewer.Faction)
            && _selectedFaction >= 0 && !baseRows.Any(row => row.Faction == _selectedFaction)
            && player.ShownFactionName(_selectedFaction) is { } name)
        {
            float relation = _selectedFaction == snapshot.Viewer.Faction ? 100f : player.StandingTo(_selectedFaction).Value;
            baseRows = [.. baseRows, new FactionListRow(_selectedFaction, name, relation)];
        }

        IReadOnlyList<FactionListRow> sorted = [.. baseRows.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)];
        var arranged = player.FactionWindow.ArrangeList?.Invoke(sorted) ?? sorted;
        if (!multiplayer) return [.. arranged];

        string needle = _search.Trim();
        var filtered = new List<FactionListRow>(arranged.Count);
        for (int i = 0; i < arranged.Count; i++)
        {
            var row = arranged[i];
            if (row.Faction < 0)
            {
                if (_playerFilter is null && needle.Length == 0) filtered.Add(row);
                continue;
            }

            bool isHuman = humanIds is not null && humanIds.Contains(row.Faction);
            if (_playerFilter is { } players && players != isHuman) continue;
            if (needle.Length > 0 && !MatchesSearch(snapshot, row, isHuman, needle)) continue;

            filtered.Add(row);
        }

        return filtered;
    }

    /// <summary>
    /// Returns true if <paramref name="row"/> matches <paramref name="needle"/> by faction name or by any member's player name.
    /// </summary>
    static bool MatchesSearch(WorldSnapshot snapshot, FactionListRow row, bool isHuman, string needle)
    {
        if ((row.Name ?? "").Contains(needle, StringComparison.OrdinalIgnoreCase)) return true;
        if (!isHuman) return false;

        for (int i = 0; i < snapshot.Players.Count; i++)
        {
            var seat = snapshot.Players[i];
            if (seat.Faction == row.Faction && seat.Name.Contains(needle, StringComparison.OrdinalIgnoreCase)) return true;
        }

        return false;
    }

    /// <summary>
    /// Returns all seated players belonging to <paramref name="faction"/>, online first, then by role and name.
    /// </summary>
    static List<SeatListing> MembersOf(WorldSnapshot snapshot, int faction) => [.. snapshot.Players
        .Where(p => p.Faction == faction)
        .OrderBy(p => p.Away ? 1 : 0)
        .ThenBy(p => RoleSortOrder(p.Role))
        .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)];

    /// <summary>
    /// Sort rank for faction roles: owner first, then leader, then member.
    /// </summary>
    static int RoleSortOrder(FactionRole role) => role switch
    {
        FactionRole.Owner => 0,
        FactionRole.Leader => 1,
        _ => 2,
    };

    /// <summary>
    /// Computes the height of the inline expanded member card of <paramref name="memberRows"/> rows.
    /// </summary>
    static float MemberCardHeight(int memberRows, float s) => Math.Max(1, memberRows) * 22f * s + 12f * s;

    /// <summary>
    /// The height of the card under an expanded player faction: its <paramref name="memberRows"/> member rows, then its
    /// <paramref name="diplomacyCount"/> war and peace lines.
    /// </summary>
    static float CardHeight(int memberRows, int diplomacyCount, float s) =>
        MemberCardHeight(memberRows, s) + (diplomacyCount > 0 ? diplomacyCount * DiplomacyRowH * s + 6f * s : 0f);

    /// <summary>
    /// Draws an expanded player faction's war and peace lines (<see cref="DiplomacySection.Lines"/>) from the top of <paramref name="r"/>, a press
    /// of their buttons handed to <see cref="DiplomacySection.Press"/>.
    /// </summary>
    static void DrawDiplomacy(KitCanvas canvas, PlayerInterface player, List<PlayerInterface.HudLine> lines, UiRect r, float s)
    {
        float padX = 10f * s;
        float rowH = DiplomacyRowH * s;
        for (int i = 0; i < lines.Count; i++)
        {
            var rowR = new UiRect(r.X + padX, r.Y + i * rowH, r.Width - padX * 2f, rowH);
            if (OverviewClanTab.DrawLine(canvas, lines[i], KitMotion.Id(0x73A0u, i), rowR, s) && lines[i].Action is { } action)
                player.FactionWindow.Diplomacy.Press(action);
        }
    }

    /// <summary>
    /// Draws the inline member list card beneath an expanded player faction row: its seated <paramref name="members"/>, then the number of its
    /// players not online since the server started (<paramref name="unseated"/>).
    /// </summary>
    static void DrawMembersCard(KitCanvas canvas, List<SeatListing> members, int unseated, UiRect r, float s)
    {
        canvas.Renderer.Rect(r, UiTokens.Rgba(17, 14, 12, 0.90f), 3f * s, canvas.Tokens.BrassLight with { W = 0.45f }, 1f);

        float padX = 10f * s;
        float padY = 6f * s;
        float rowH = 22f * s;
        float px = 11.5f * s;

        if (members.Count == 0 && unseated == 0)
        {
            float ty = r.Y + (MemberCardHeight(0, s) - canvas.Renderer.LineHeight(px)) * 0.5f;
            canvas.Renderer.DrawText(Loc.Tr("No players currently seated."), r.X + padX, ty, px, canvas.Tokens.GreyedBright);
            return;
        }

        for (int i = 0; i < members.Count; i++)
        {
            var m = members[i];
            float ry = r.Y + padY + i * rowH;
            float dot = 7f * s;
            var dotCol = m.Away ? canvas.Tokens.GreyedBright : canvas.Tokens.Good;
            canvas.Renderer.Rect(new UiRect(r.X + padX, ry + (rowH - dot) * 0.5f, dot, dot), dotCol, dot * 0.5f);

            string roleText = m.Role switch
            {
                FactionRole.Owner => Loc.Tr("Owner"),
                FactionRole.Leader => Loc.Tr("Leader"),
                _ => Loc.Tr("Member"),
            };
            string status = m.Away ? roleText + " · " + Loc.Tr("Away") : roleText;
            var nameCol = m.Away ? canvas.Tokens.GreyedBright : canvas.Tokens.Main;
            var statusCol = m.Away ? canvas.Tokens.GreyedBright : m.Role == FactionRole.Owner ? canvas.Tokens.BrassLight : canvas.Tokens.GreyedBright;

            float textX = r.X + padX + dot + 8f * s;
            float textW = MathF.Max(20f, r.Width - (textX - r.X) - padX);
            float ty = ry + (rowH - canvas.Renderer.LineHeight(px)) * 0.5f;
            MeitouPanelHelpers.DrawLabelValue(canvas, m.Name, status, nameCol, statusCol, textX, textW, ty, px, s);
        }

        if (unseated > 0)
        {
            float ty = r.Y + padY + members.Count * rowH + (rowH - canvas.Renderer.LineHeight(px)) * 0.5f;
            MeitouPanelHelpers.DrawLabelValue(canvas, ClanSection.UnseatedLabel, unseated.ToString(CultureInfo.InvariantCulture),
                canvas.Tokens.GreyedBright, canvas.Tokens.GreyedBright, r.X + padX, r.Width - padX * 2f, ty, px, s);
        }
    }

    /// <summary>
    /// How a relation row is drawn: whether it is a player faction's (<paramref name="IsPlayerFaction"/>), expanded, the viewer's own, its players'
    /// count, its war and peace tag (<see cref="DiplomacySection.Tag"/>) and whether opening it shows war and peace (<paramref name="Diplomacy"/>).
    /// </summary>
    readonly record struct RowLook(bool IsPlayerFaction, bool Expanded, bool Own, int MemberCount, DiplomacySection.RowTag? Tag, bool Diplomacy);

    /// <summary>
    /// Draws a single faction relation row (or a mod heading row when <see cref="FactionListRow.Faction"/> &lt; 0). For multiplayer player factions,
    /// renders clickable hover/selected styling with a disclosure indicator, its war and peace tag and player count, returning true when clicked.
    /// </summary>
    static bool DrawRelationRow(KitCanvas canvas, FactionListRow row, UiRect r, bool alt, RowLook look, float s)
    {
        bool isPlayerFaction = look.IsPlayerFaction;
        bool expanded = look.Expanded;

        if (row.Faction < 0)
        {
            MeitouPanelHelpers.DrawSectionHeader(canvas, row.Name ?? "", r, s);
            return false;
        }

        bool hovered = false;
        bool clicked = false;
        if (isPlayerFaction)
        {
            string tip = look.Diplomacy
                ? Loc.Tr("Click to view players in this faction and war and peace with it")
                : Loc.Tr("Click to view players in this faction");
            (hovered, _, clicked, _, _) = canvas.Input.Interact(KitMotion.Id(0x7350u, row.Faction), r, tip);
        }

        float rel = float.IsFinite(row.Relation) ? Math.Clamp(row.Relation, -100f, 100f) : 0f;
        var rowFill = expanded
            ? UiTokens.Rgba(52, 42, 32, 0.92f)
            : hovered
                ? UiTokens.Rgba(44, 37, 30, 0.88f)
                : alt
                    ? UiTokens.Rgba(34, 29, 24, 0.80f)
                    : UiTokens.Rgba(26, 22, 19, 0.78f);
        var rowRim = expanded
            ? canvas.Tokens.BrassLight with { W = 0.75f }
            : hovered
                ? canvas.Tokens.BrassLight with { W = 0.50f }
                : isPlayerFaction
                    ? canvas.Tokens.BrassLight with { W = 0.28f }
                    : canvas.Tokens.PlateRimSoft;
        canvas.Renderer.Rect(r, rowFill, 3f * s, rowRim, 1f);

        float padX = 9f * s;
        float numW = 36f * s;
        float barW = Math.Clamp(r.Width * 0.34f, 90f * s, 175f * s);
        float barH = 11f * s;
        float numX = r.X + r.Width - padX - numW;
        float barX = numX - 10f * s - barW;

        float px = 12.5f * s;
        float ty = r.Y + (r.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        float nameX = r.X + padX;

        if (isPlayerFaction)
        {
            string chevron = expanded ? "v" : ">";
            float chevW = canvas.Renderer.DrawText(chevron, nameX, ty, 11f * s, canvas.Tokens.BrassLight);
            nameX += chevW + 6f * s;
        }

        float nameRight = barX - 8f * s;
        if (isPlayerFaction)
        {
            string countTag = "(" + look.MemberCount.ToString(CultureInfo.InvariantCulture) + ")";
            nameRight = DrawRowTag(canvas, countTag, canvas.Tokens.BrassLight, r, nameRight, s);
            if (look.Tag is { } tag) nameRight = DrawRowTag(canvas, tag.Text, TagColour(canvas, tag), r, nameRight, s);
        }

        float nameMaxW = MathF.Max(20f, nameRight - nameX);
        string rawName = look.Own ? (row.Name ?? "") + " (" + Loc.Tr("You") + ")" : (row.Name ?? "");
        string name = canvas.Renderer.FitText(rawName, nameMaxW, px);
        var nameCol = expanded || hovered ? canvas.Tokens.PaperLight : canvas.Tokens.Main;
        canvas.Renderer.DrawText(name, nameX, ty, px, nameCol);

        // Diverging relation bar: negative grows left from center in red, positive grows right in olive-green.
        var barR = new UiRect(barX, r.Y + (r.Height - barH) * 0.5f, barW, barH);
        canvas.Renderer.Rect(barR, UiTokens.Rgba(12, 10, 9, 0.92f), 2f * s, canvas.Tokens.MetalEdge, 1f);
        float midX = barR.X + barR.Width * 0.5f;
        float halfW = (barR.Width - 2f) * 0.5f;
        var atlas = canvas.Renderer.Atlas;

        if (rel < -0.5f)
        {
            float w = halfW * (-rel / 100f);
            var fillR = new UiRect(midX - w, barR.Y + 1f, w, barR.Height - 2f);
            if (atlas.HasAtlas && atlas.BarHurt.Valid) canvas.Renderer.Sprite(atlas.BarHurt, fillR, Vector4.One);
            else canvas.Renderer.Rect(fillR, canvas.Tokens.BadBright);
        }
        else if (rel > 0.5f)
        {
            float w = halfW * (rel / 100f);
            var fillR = new UiRect(midX, barR.Y + 1f, w, barR.Height - 2f);
            if (atlas.HasAtlas && atlas.BarLife.Valid) canvas.Renderer.Sprite(atlas.BarLife, fillR, Vector4.One);
            else canvas.Renderer.Rect(fillR, canvas.Tokens.Good);
        }

        // Center zero tick mark.
        canvas.Renderer.Rect(new UiRect(midX - 0.5f, barR.Y, 1f, barR.Height), canvas.Tokens.PaperLight with { W = 0.40f });

        var valCol = rel < -30f ? canvas.Tokens.BadBright : rel > 60f ? canvas.Tokens.Good : canvas.Tokens.Main;
        string valText = ((int)rel).ToString(CultureInfo.InvariantCulture);
        canvas.DrawRightText(valText, new UiRect(numX, r.Y, numW, r.Height), px, valCol);
        return clicked;
    }

    /// <summary>
    /// Draws a small tag <paramref name="text"/> right-aligned to <paramref name="right"/> in row <paramref name="r"/>; returns the space left of it.
    /// </summary>
    static float DrawRowTag(KitCanvas canvas, string text, Vector4 colour, UiRect r, float right, float s)
    {
        float tagPx = 11f * s;
        float tagW = canvas.Renderer.MeasureText(text, tagPx);
        float tagTy = r.Y + (r.Height - canvas.Renderer.LineHeight(tagPx)) * 0.5f;
        canvas.Renderer.DrawText(text, right - tagW, tagTy, tagPx, colour);
        return right - tagW - 6f * s;
    }

    /// <summary>
    /// The colour of a row's war and peace tag: an offer light, war bad, an alliance good.
    /// </summary>
    static Vector4 TagColour(KitCanvas canvas, DiplomacySection.RowTag tag) =>
        tag.Offer ? canvas.Tokens.PaperLight
        : tag.Treaty == FactionTreaty.War ? canvas.Tokens.BadBright
        : canvas.Tokens.Good;

    /// <summary>
    /// Draws the right pane: editable Faction Name card, Faction Colour picker with live previews, and the Information ledger.
    /// </summary>
    void DrawInfoPane(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        float nameBottom = DrawNameCard(canvas, player, r, s);
        float dyeBottom = DrawFactionColourCard(canvas, player, r, nameBottom, s);
        DrawInformation(canvas, player, r, dyeBottom, s);
    }

    /// <summary>
    /// Draws the Faction Name and 3-letter Faction Tag headers with their editable cards at the top of <paramref name="r"/>; returns the row's bottom.
    /// </summary>
    static float DrawNameCard(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        float headH = 18f * s;
        float gap = 8f * s;
        float tagW = MathF.Round(86f * s);
        float nameW = MathF.Max(80f * s, r.Width - tagW - gap);
        float nameH = 34f * s;
        float cardY = r.Y + headH + 4f * s;

        MeitouPanelHelpers.DrawSectionHeader(canvas, Loc.Tr("Faction name"), new UiRect(r.X, r.Y, nameW, headH), s);
        var nameCardR = new UiRect(r.X, cardY, nameW, nameH);
        canvas.PaperCard(nameCardR, 4f, dropShadow: false);

        string factionName = player.FactionName?.Invoke(player.Viewer.Faction) ?? "Nameless";
        var editR = new UiRect(nameCardR.X + 8f * s, nameCardR.Y + 4f * s, nameCardR.Width - 16f * s, nameCardR.Height - 8f * s);
        ulong nameId = KitMotion.Id(0x7310u);
        if (canvas.EditableLabel(nameId, editR, factionName, canEdit: true, fontSize: 15f, colour: canvas.Tokens.Secondary) is { } renamed)
            player.FactionWindow.SubmitFactionName(renamed);

        float tagX = r.X + nameW + gap;
        MeitouPanelHelpers.DrawSectionHeader(canvas, Loc.Tr("Faction tag"), new UiRect(tagX, r.Y, tagW, headH), s);
        var tagCardR = new UiRect(tagX, cardY, tagW, nameH);
        canvas.PaperCard(tagCardR, 4f, dropShadow: false);

        string factionTag = player.ShownFactionTag(player.Viewer.Faction);
        var tagEditR = new UiRect(tagCardR.X + 8f * s, tagCardR.Y + 4f * s, tagCardR.Width - 16f * s, tagCardR.Height - 8f * s);
        ulong tagId = KitMotion.Id(0x7311u);
        if (canvas.EditableLabel(tagId, tagEditR, factionTag, canEdit: true, fontSize: 15f, colour: canvas.Tokens.Secondary) is { } retagged)
            player.FactionWindow.SubmitFactionTag(retagged);

        return nameCardR.Y + nameCardR.Height;
    }

    /// <summary>
    /// Draws the Meitou-only Faction Colour section: primary/secondary colour picker on the left, live 3D NPC and inventory item previews on the
    /// right. Returns the card's bottom edge.
    /// </summary>
    float DrawFactionColourCard(KitCanvas canvas, PlayerInterface player, UiRect r, float top, float s)
    {
        SyncFactionColour(player);

        float headH = 18f * s;
        float headY = top + 10f * s;
        MeitouPanelHelpers.DrawSectionHeader(canvas, Loc.Tr("Faction colour"), new UiRect(r.X, headY, r.Width, headH), s);

        float cardY = headY + headH + 4f * s;
        float maxCardH = MathF.Max(220f * s, r.Y + r.Height - cardY - 125f * s);
        float cardH = MathF.Min(308f * s, maxCardH);
        var cardR = new UiRect(r.X, cardY, r.Width, cardH);
        MeitouPanelHelpers.DrawWarmWell(canvas, cardR, 4f);

        float pad = 8f * s;
        float colGap = 10f * s;
        var innerR = new UiRect(cardR.X + pad, cardR.Y + pad, cardR.Width - pad * 2f, cardR.Height - pad * 2f);
        float pickerW = MathF.Round((innerR.Width - colGap) * 0.48f);
        var pickerAreaR = new UiRect(innerR.X, innerR.Y, pickerW, innerR.Height);
        var previewAreaR = new UiRect(innerR.X + pickerW + colGap, innerR.Y, innerR.Width - pickerW - colGap, innerR.Height);

        DrawColourPickerColumn(canvas, player, pickerAreaR, s);
        DrawPreviewsColumn(canvas, player, previewAreaR, s);
        return cardR.Y + cardR.Height;
    }

    /// <summary>
    /// Draws the colour channel selector (Primary / Secondary), the <see cref="KitColorPicker"/>, and Apply / Reset actions.
    /// </summary>
    void DrawColourPickerColumn(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        float gap = 6f * s;
        float topH = 24f * s;
        float bottomH = 24f * s;
        float btnGap = 5f * s;
        float halfW = (r.Width - btnGap) * 0.5f;

        // Primary / Secondary channel toggle buttons with live colour pips.
        var priR = new UiRect(r.X, r.Y, halfW, topH);
        var secR = new UiRect(r.X + halfW + btnGap, r.Y, halfW, topH);
        if (DrawChannelButton(canvas, KitMotion.Id(0x7330u), priR, Loc.Tr("Primary"), _color1, !_editingSecondary, s))
            _editingSecondary = false;
        if (DrawChannelButton(canvas, KitMotion.Id(0x7331u), secR, Loc.Tr("Secondary"), _color2, _editingSecondary, s))
            _editingSecondary = true;

        var pickerR = new UiRect(r.X, r.Y + topH + gap, r.Width, MathF.Max(100f * s, r.Height - topH - bottomH - gap * 2f));
        int activeRgb = _editingSecondary ? _color2 : _color1;
        var pick = canvas.ColorPicker(KitMotion.Id(0x7332u), pickerR, activeRgb, showPresets: true);
        if (pick.Changed)
        {
            if (_editingSecondary) _color2 = pick.Rgb;
            else _color1 = pick.Rgb;
        }

        UpdatePreviewColours(canvas.Motion.Time, pick.Active);

        // Bottom action row: Reset & Apply.
        float actionY = r.Y + r.Height - bottomH;
        string? saved = player.FactionWindow.FactionColour?.Invoke();
        string pendingId = ItemColours.CustomId(_color1, _color2);
        bool hasCustom = !string.IsNullOrEmpty(saved);
        bool dirty = !string.Equals(saved, pendingId, StringComparison.Ordinal);

        var resetR = new UiRect(r.X, actionY, halfW, bottomH);
        var applyR = new UiRect(r.X + halfW + btnGap, actionY, halfW, bottomH);

        if (canvas.ForgedButton(KitMotion.Id(0x7333u), resetR, Loc.Tr("Reset"), disabled: !hasCustom, fontSize: 11f,
            tooltip: Loc.Tr("Clear custom faction dye")))
        {
            player.FactionWindow.SubmitFactionColour(null);
        }

        if (canvas.PaperButton(KitMotion.Id(0x7334u), applyR, Loc.Tr("Apply"), disabled: !dirty, fontSize: 11f,
            tooltip: Loc.Tr("Apply colour to faction uniforms")))
        {
            player.FactionWindow.SubmitFactionColour(pendingId);
        }
    }

    /// <summary>
    /// Draws a Primary / Secondary dye channel button with its live colour swatch chip.
    /// </summary>
    static bool DrawChannelButton(KitCanvas canvas, ulong id, UiRect r, string label, int rgb, bool selected, float s)
    {
        var (clicked, _, _, drawR, textCol) = canvas.ForgedButtonFrame(id, r, selected: selected);
        float chip = MathF.Min(12f * s, drawR.Height - 8f * s);
        var chipR = new UiRect(drawR.X + 7f * s, drawR.Y + (drawR.Height - chip) * 0.5f, chip, chip);
        canvas.Renderer.Rect(chipR, KitColorPicker.RgbToVector4(rgb), 2f * s, canvas.Tokens.PaperLight with { W = 0.55f }, 1f);

        var textR = new UiRect(chipR.X + chip + 5f * s, drawR.Y, MathF.Max(10f, drawR.Width - (chip + 16f * s)), drawR.Height);
        canvas.DrawCenteredText(label, textR, 11f * s, textCol, 0.4f * s, uppercase: true);
        return clicked;
    }

    /// <summary>
    /// Draws the right preview column: live 3D random NPC wearing dyed gear on the left and live dyed inventory item slot on the right.
    /// </summary>
    void DrawPreviewsColumn(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        float gap = 8f * s;
        float itemColW = MathF.Round(Math.Clamp(r.Width * 0.36f, 82f * s, 118f * s));
        float npcW = MathF.Max(80f * s, r.Width - itemColW - gap);
        var npcColR = new UiRect(r.X, r.Y, npcW, r.Height);
        var itemColR = new UiRect(r.X + npcW + gap, r.Y, itemColW, r.Height);

        DrawNpcPreview(canvas, player, npcColR, s);
        DrawItemPreview(canvas, player, itemColR, s);
    }

    /// <summary>
    /// Draws the live 3D random NPC preview with click-drag rotation and a randomize button.
    /// </summary>
    void DrawNpcPreview(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        float btnH = 24f * s;
        float gap = 6f * s;
        var viewR = new UiRect(r.X, r.Y, r.Width, MathF.Max(64f * s, r.Height - btnH - gap));

        _npcView.DrawBackdrop(canvas, viewR, s);
        var (reqW, reqH) = StageView.PixelSize(viewR);
        player.FactionWindow.RequestDyePreview?.Invoke(_previewColor1, _previewColor2, _npcView.Yaw, reqW, reqH);
        StageView.DrawPicture(canvas, player, viewR, s, FactionDyePreviewHost.NpcTextureName);

        var rollR = new UiRect(r.X, viewR.Y + viewR.Height + gap, r.Width, btnH);
        if (canvas.ForgedButton(KitMotion.Id(0x7341u), rollR, Loc.Tr("Random NPC"), fontSize: 10.5f,
            tooltip: Loc.Tr("Roll a random NPC and outfit")))
        {
            player.FactionWindow.RandomizeDyePreviewNpc?.Invoke();
        }
    }

    /// <summary>
    /// Draws the live inventory item preview inside a Meitou inventory-style slot well with item name and cycle button.
    /// </summary>
    static void DrawItemPreview(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        float labelH = 16f * s;
        float btnH = 24f * s;
        float nameH = 28f * s;
        float gap = 5f * s;

        canvas.DrawCenteredText(Loc.Tr("Inventory"), new UiRect(r.X, r.Y, r.Width, labelH), 10.5f * s, canvas.Tokens.GreyedBright,
            0.5f * s, uppercase: true);

        float slotTop = r.Y + labelH + 3f * s;
        float availH = MathF.Max(48f * s, r.Height - labelH - 3f * s - nameH - btnH - gap * 2f);
        var (itemName, cellsW, cellsH) = player.FactionWindow.DyePreviewItem?.Invoke() ?? ("", 2, 3);

        // Fit an inventory-proportioned slot frame inside the available area.
        float aspect = (float)Math.Max(1, cellsW) / Math.Max(1, cellsH);
        float boxW = r.Width;
        float boxH = boxW / aspect;
        if (boxH > availH)
        {
            boxH = availH;
            boxW = MathF.Min(r.Width, boxH * aspect);
        }

        var slotR = new UiRect(r.X + (r.Width - boxW) * 0.5f, slotTop + (availH - boxH) * 0.5f, boxW, boxH);
        var (hovered, _, clicked, _, _) = canvas.Input.Interact(KitMotion.Id(0x7342u), slotR, Loc.Tr("Click to cycle preview item"));
        if (clicked) player.FactionWindow.NextDyePreviewItem?.Invoke();

        // Inventory slot backing and subtle cell grid lines.
        var slotFill = hovered ? UiTokens.Rgba(26, 22, 19, 0.92f) : UiTokens.Rgba(14, 12, 11, 0.90f);
        var slotRim = hovered ? canvas.Tokens.PaperLight with { W = 0.45f } : canvas.Tokens.MetalEdge;
        canvas.Renderer.Rect(slotR, slotFill, 3f * s, slotRim, 1f);
        DrawSlotGrid(canvas, slotR, cellsW, cellsH);

        if (player.UiTextures?.TryGetTextureSampled(FactionDyePreviewHost.ItemTextureName) is { } tex)
        {
            float pad = 4f * s;
            var iconR = new UiRect(slotR.X + pad, slotR.Y + pad, MathF.Max(8f, slotR.Width - pad * 2f), MathF.Max(8f, slotR.Height - pad * 2f));
            canvas.Renderer.Texture(tex.Sampled, iconR, new Vector4(0f, 0f, 1f, 1f), Vector4.One, 0f, flipV: true);
        }
        else
        {
            canvas.DrawCenteredText("...", slotR, 12f * s, canvas.Tokens.GreyedBright);
        }

        float nameY = r.Y + r.Height - btnH - gap - nameH;
        string fitted = canvas.Renderer.FitText(itemName, r.Width, 10.5f * s);
        canvas.DrawCenteredText(fitted, new UiRect(r.X, nameY, r.Width, nameH), 10.5f * s, canvas.Tokens.Main);

        var nextR = new UiRect(r.X, r.Y + r.Height - btnH, r.Width, btnH);
        if (canvas.ForgedButton(KitMotion.Id(0x7343u), nextR, Loc.Tr("Next item"), fontSize: 10.5f,
            tooltip: Loc.Tr("Preview another colourisable item")))
        {
            player.FactionWindow.NextDyePreviewItem?.Invoke();
        }
    }

    /// <summary>
    /// Draws subtle inventory grid lines inside <paramref name="slotR"/> matching the item's cell footprint.
    /// </summary>
    static void DrawSlotGrid(KitCanvas canvas, UiRect slotR, int cellsW, int cellsH)
    {
        var lineCol = canvas.Tokens.PlateRimSoft with { W = 0.22f };
        for (int x = 1; x < cellsW; x++)
        {
            float lx = slotR.X + slotR.Width * (x / (float)cellsW);
            canvas.Renderer.Rect(new UiRect(lx, slotR.Y + 1f, 1f, slotR.Height - 2f), lineCol);
        }

        for (int y = 1; y < cellsH; y++)
        {
            float ly = slotR.Y + slotR.Height * (y / (float)cellsH);
            canvas.Renderer.Rect(new UiRect(slotR.X + 1f, ly, slotR.Width - 2f, 1f), lineCol);
        }
    }

    /// <summary>
    /// Hands the working colours to the previews: at once when the picker is not being dragged, else when they moved and
    /// <see cref="PreviewDragInterval"/> has passed since the last recolour at UI clock <paramref name="time"/>.
    /// </summary>
    void UpdatePreviewColours(float time, bool dragging)
    {
        bool moved = _previewColor1 != _color1 || _previewColor2 != _color2;
        if (!moved) return;
        if (dragging && time - _previewRecolouredAt < PreviewDragInterval) return;

        _previewColor1 = _color1;
        _previewColor2 = _color2;
        _previewRecolouredAt = time;
    }

    /// <summary>
    /// Synchronizes the picker's working colours from the player faction's saved colour on first open or external change.
    /// </summary>
    void SyncFactionColour(PlayerInterface player)
    {
        string? saved = player.FactionWindow.FactionColour?.Invoke();
        if (_colourInitialized && string.Equals(saved, _syncedFactionColour, StringComparison.Ordinal)) return;

        _colourInitialized = true;
        _syncedFactionColour = saved;
        if (ItemColours.TryParseCustom(saved, out int c1, out int c2))
        {
            _color1 = c1;
            _color2 = c2;
        }
    }

    /// <summary>
    /// Draws the Information ledger (Active Contracts &amp; Upcoming Events) from <paramref name="top"/> to the bottom of <paramref name="r"/>.
    /// </summary>
    static void DrawInformation(KitCanvas canvas, PlayerInterface player, UiRect r, float top, float s)
    {
        float headH = 18f * s;
        float infoHeadY = top + 10f * s;
        MeitouPanelHelpers.DrawSectionHeader(canvas, Loc.Tr("Information"), new UiRect(r.X, infoHeadY, r.Width, headH), s);

        var infoCardR = new UiRect(r.X, infoHeadY + headH + 4f * s, r.Width, MathF.Max(40f * s, r.Y + r.Height - (infoHeadY + headH + 4f * s)));
        MeitouPanelHelpers.DrawWarmWell(canvas, infoCardR, 4f);

        var (contracts, events) = player.FactionWindow.FactionInfo?.Invoke() ?? ([], []);
        var lines = new List<PlayerInterface.HudLine>(contracts.Count + events.Count + 3) { ThievesGuildLine(player) };
        if (contracts.Count > 0)
        {
            lines.Add(new(Loc.Tr("---Active Contracts---"), "", PlayerInterface.TitleColour));
            for (int i = 0; i < contracts.Count; i++) lines.Add(FactionWindow.InfoLine(contracts[i]));
        }

        lines.Add(new(Loc.Tr("---Upcoming Events---"), "", PlayerInterface.TitleColour));
        if (events.Count == 0)
            lines.Add(new(Loc.Tr("None"), "", PlayerInterface.GreyColour));
        else
            for (int i = 0; i < events.Count; i++) lines.Add(FactionWindow.InfoLine(events[i]));

        MeitouPanelHelpers.DrawPaperHudLines(canvas, KitMotion.Id(0x7320u), infoCardR, lines, fontSize: 12.5f, rowHeight: 22f, s, onPaper: false);
    }

    /// <summary>
    /// The ledger's first line: whether the player has joined the Thieves Guild (a replica's comes with the contracts' answer).
    /// </summary>
    static PlayerInterface.HudLine ThievesGuildLine(PlayerInterface player)
    {
        if (player.Session.ThievesGuildMember) return new(Loc.Tr("Thieves Guild"), Loc.Tr("Member"));

        return new(Loc.Tr("Thieves Guild"), Loc.Tr("Not a member"), ValueColour: PlayerInterface.GreyColour);
    }

    #endregion
}
