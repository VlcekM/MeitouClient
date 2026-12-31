using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Formations;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Ui.Kit;
using Meitou.Localisation;
using Meitou.Simulation;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement.Formations;
using Meitou.Simulation.Player;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Overview Tab 4 (SQUADS): wider squad manager with live name search, collapsible reorderable squad cards, inline-editable parchment name
/// strips, one-click squad selection, optional formation controls, live draggable portraits with base-game downed/carried fade, status tooltips,
/// and double-click camera focus, plus a bottom-right <c>DRAG HERE TO DISMISS</c> drop zone.
/// </summary>
internal sealed class OverviewSquadsTab
{
    #region Fields

    /// <summary>
    /// Portrait drag state (character id and starting pointer position).
    /// </summary>
    (CharacterId Character, Vector2 Start)? _portraitDrag;

    /// <summary>
    /// Squad card drag-to-reorder state (squad id and starting pointer position).
    /// </summary>
    (int SquadId, Vector2 Start)? _squadDrag;

    /// <summary>
    /// Squad id whose formation shape picker is currently open (null when closed).
    /// </summary>
    int? _openShapeSquad;

    /// <summary>
    /// Live search filter matching character names or squad names.
    /// </summary>
    string _searchQuery = "";

    /// <summary>
    /// Set of squad IDs currently collapsed by the user.
    /// </summary>
    readonly HashSet<int> _collapsedSquads = [];

    /// <summary>
    /// The height of a row of a card's control strip (the owner's ticks of who may control the squad), its caption's width and the width of each
    /// player's tick and name, unscaled.
    /// </summary>
    const float ControlStripH = 26f, ControlCaptionW = 70f, ControlSlotW = 140f;

    #endregion

    #region Entry Point

    /// <summary>
    /// Draws the Squads tab inside <paramref name="r"/>.
    /// </summary>
    public void Draw(KitCanvas canvas, PlayerInterface player, UiRect r, float s,
        SampledTexture? portraitAtlas, int portraitAtlasW, int portraitAtlasH)
    {
        var snapshot = player.Session.CurrentSnapshot;
        var squads = snapshot.PlayerSquads;
        int maxSquadSize = player.SquadWindows.SquadSizeCap(snapshot);
        int maxFactionSize = player.SquadWindows.FactionHeadCap(snapshot);

        // Portrait atlas index and player character lookup
        var cellIndex = player.PortraitBar.MemberCellsById();

        var byId = new Dictionary<CharacterId, CharacterSnapshot>();
        for (int i = 0; i < snapshot.Characters.Count; i++)
        {
            var c = snapshot.Characters[i];
            if (c.IsPlayer) byId[c.Id] = c;
        }

        float topH = 34f * s;
        float footH = 36f * s;
        float gap = 8f * s;
        var topR = new UiRect(r.X, r.Y, r.Width, topH);
        var listR = new UiRect(r.X, topR.Y + topH + gap, r.Width, MathF.Max(80f, r.Height - topH - footH - gap * 2f));
        var footR = new UiRect(r.X, listR.Y + listR.Height + gap, r.Width, footH);

        string trimmedQuery = _searchQuery.Trim();
        int matchCount = CountSearchMatches(player, squads, byId, trimmedQuery);

        DrawTopToolbar(canvas, player, squads, snapshot.CappedHeads, maxFactionSize, trimmedQuery, matchCount, topR, s);

        bool draggingPortrait = HeldPortrait(canvas.Input.Pointer) is not null;
        bool draggingSquad = _squadDrag is { } sd && Vector2.Distance(sd.Start, canvas.Input.Pointer) >= PlayerInterface.DragThreshold;

        var dismissR = new UiRect(footR.X + footR.Width - 260f * s, footR.Y, 260f * s, footR.Height);
        bool overDismiss = draggingPortrait && dismissR.Contains(canvas.Input.Pointer.X, canvas.Input.Pointer.Y);

        DrawSquadsList(canvas, player, squads, maxSquadSize, byId, cellIndex, trimmedQuery, portraitAtlas, portraitAtlasW, portraitAtlasH,
            listR, s, draggingPortrait, draggingSquad, out int dropSquad, out int dropMemberIndex);

        DrawFooter(canvas, footR, dismissR, overDismiss, draggingPortrait, s);

        HandleDrops(canvas, player, squads, dropSquad, dropMemberIndex, overDismiss, draggingPortrait, draggingSquad);

        // Floating dragged portrait preview above everything; a drop in this frame's HandleDrops has already ended the drag
        if (HeldPortrait(canvas.Input.Pointer) is { } heldId && byId.TryGetValue(heldId, out var held))
        {
            float tileW = 62f * s, tileH = 74f * s;
            var dragR = new UiRect(canvas.Input.Pointer.X - tileW * 0.5f, canvas.Input.Pointer.Y - tileH * 0.5f, tileW, tileH);
            DrawPortraitCell(canvas, player, held, "", cellIndex.GetValueOrDefault(held.Id, -1), portraitAtlas, portraitAtlasW, portraitAtlasH,
                dragR, s, isDraggingGhost: true);
        }
    }

    /// <summary>
    /// The character whose portrait is held past the drag threshold at <paramref name="pointer"/>, or null when none is: no press, a press not
    /// yet moved far enough, or a drag already ended (dropped, dismissed or cancelled) earlier in the frame.
    /// </summary>
    internal CharacterId? HeldPortrait(Vector2 pointer)
    {
        if (_portraitDrag is not { } pd) return null;

        return Vector2.Distance(pd.Start, pointer) >= PlayerInterface.DragThreshold ? pd.Character : null;
    }

    /// <summary>
    /// Presses <paramref name="id"/>'s portrait at <paramref name="start"/>; it becomes a drag once the pointer moves past the threshold.
    /// </summary>
    internal void StartPortraitDrag(CharacterId id, Vector2 start) => _portraitDrag = (id, start);

    /// <summary>
    /// Ends the portrait press or drag without committing it.
    /// </summary>
    internal void CancelPortraitDrag() => _portraitDrag = null;

    #endregion

    #region Toolbar & Search

    /// <summary>
    /// Draws the top toolbar: live search box + match counter on the left; Collapse/Expand all, <c>ADD SQUAD</c>, and parchment faction size badge
    /// on the right.
    /// </summary>
    void DrawTopToolbar(KitCanvas canvas, PlayerInterface player, IReadOnlyList<SquadView> squads, int heads, int maxFaction,
        string trimmedQuery, int matchCount, UiRect r, float s)
    {
        float badgeW = 96f * s;
        float addW = 118f * s;
        float collapseW = squads.Count > 1 ? 114f * s : 0f;
        float gap = 7f * s;

        var badgeR = new UiRect(r.X + r.Width - badgeW, r.Y, badgeW, r.Height);
        canvas.PaperCard(badgeR, 4f, dropShadow: false);
        string sizeText = string.Format(CultureInfo.InvariantCulture, "{0} / {1}", heads, maxFaction);
        canvas.DrawCenteredText(sizeText, badgeR, 14f * s, heads >= maxFaction ? canvas.Tokens.Bad : canvas.Tokens.Secondary);

        var addR = new UiRect(badgeR.X - gap - addW, r.Y, addW, r.Height);
        if (canvas.ForgedButton(KitMotion.Id(0x7500u), addR, Loc.Tr("ADD SQUAD"), fontSize: 12f))
            player.Say(new NewSquadCommand(player.Session.Camera.Current.Target) { Tick = player.Session.CommandTick });

        float rightLimit = addR.X - gap;
        if (squads.Count > 1)
        {
            bool anyExpanded = squads.Any(sq => !_collapsedSquads.Contains(sq.Id));
            var colR = new UiRect(rightLimit - collapseW, r.Y, collapseW, r.Height);
            string colLabel = anyExpanded ? Loc.Tr("Collapse all") : Loc.Tr("Expand all");
            if (canvas.ForgedButton(KitMotion.Id(0x7502u), colR, colLabel, fontSize: 11f, uppercase: false))
            {
                if (anyExpanded)
                {
                    foreach (var sq in squads) _collapsedSquads.Add(sq.Id);
                }
                else
                {
                    _collapsedSquads.Clear();
                }
            }

            rightLimit = colR.X - gap;
        }

        float searchW = MathF.Min(330f * s, MathF.Max(150f * s, rightLimit - r.X - 96f * s));
        var searchR = new UiRect(r.X, r.Y, searchW, r.Height);
        _searchQuery = MeitouPanelHelpers.DrawSearchBox(canvas, KitMotion.Id(0x7504u), KitMotion.Id(0x7505u),
            searchR, _searchQuery, Loc.Tr("Search character or squad..."), s);

        if (trimmedQuery.Length > 0)
        {
            float countX = searchR.X + searchR.Width + 10f * s;
            float countW = MathF.Max(0f, rightLimit - countX);
            if (countW > 30f * s)
                MeitouPanelHelpers.DrawMatchCount(canvas, new UiRect(countX, r.Y, countW, r.Height), matchCount, s);
        }
    }

    /// <summary>
    /// Counts how many living player characters match <paramref name="query"/> (either by character name or by squad name).
    /// </summary>
    static int CountSearchMatches(PlayerInterface player, IReadOnlyList<SquadView> squads, Dictionary<CharacterId, CharacterSnapshot> byId,
        string query)
    {
        if (query.Length == 0) return byId.Count;

        int matches = 0;
        for (int i = 0; i < squads.Count; i++)
        {
            var sq = squads[i];
            bool squadMatch = sq.Name.Contains(query, StringComparison.OrdinalIgnoreCase);
            for (int m = 0; m < sq.Members.Count; m++)
            {
                if (!byId.TryGetValue(sq.Members[m], out var ch)) continue;
                if (squadMatch || player.ShownName(ch, ShownPlace.Squad).Contains(query, StringComparison.OrdinalIgnoreCase))
                    matches++;
            }
        }

        return matches;
    }

    #endregion

    #region Squad Cards & Portraits

    /// <summary>
    /// Draws the scrollable list of filtered squad cards inside <paramref name="listR"/> and reports the hovered drop target.
    /// </summary>
    void DrawSquadsList(KitCanvas canvas, PlayerInterface player, IReadOnlyList<SquadView> squads, int maxSquadSize,
        Dictionary<CharacterId, CharacterSnapshot> byId, Dictionary<CharacterId, int> cellIndex, string query,
        SampledTexture? portraitAtlas, int portraitAtlasW, int portraitAtlasH,
        UiRect listR, float s, bool draggingPortrait, bool draggingSquad, out int dropSquad, out int dropMemberIndex)
    {
        dropSquad = -1;
        dropMemberIndex = -1;

        MeitouPanelHelpers.DrawWarmWell(canvas, listR, 4f);
        float pad = 8f * s;
        var innerR = new UiRect(listR.X + pad, listR.Y + pad, listR.Width - pad * 2f - 10f * s, listR.Height - pad * 2f);

        float cardGap = 8f * s;
        float tileW = 66f * s, tileH = 82f * s, tileGap = 6f * s;
        int cols = Math.Max(1, (int)((innerR.Width - 20f * s + tileGap) / (tileW + tileGap)));

        // Build filtered squad entries and measure dynamic card heights.
        var visible = new List<(SquadView Squad, int Index, List<CharacterId> Members, bool Collapsed, float Height)>(squads.Count);
        float totalH = 0f;
        var snapshot = player.Session.CurrentSnapshot;
        bool searching = query.Length > 0;
        for (int i = 0; i < squads.Count; i++)
        {
            var sq = squads[i];
            bool squadNameMatch = !searching || sq.Name.Contains(query, StringComparison.OrdinalIgnoreCase);
            var shownMembers = new List<CharacterId>(sq.Members.Count);
            for (int m = 0; m < sq.Members.Count; m++)
            {
                var id = sq.Members[m];
                if (!byId.TryGetValue(id, out var ch)) continue;
                if (squadNameMatch || player.ShownName(ch, ShownPlace.Squad).Contains(query, StringComparison.OrdinalIgnoreCase))
                    shownMembers.Add(id);
            }

            if (searching && !squadNameMatch && shownMembers.Count == 0) continue;

            bool collapsed = !searching && _collapsedSquads.Contains(sq.Id);
            float strip = ControlStripHeight(ControlSlots(snapshot, sq, ClanSection.ControlMembers(snapshot, sq)), innerR.Width - 8f * s, s);
            float h;
            if (collapsed)
            {
                h = 38f * s;
            }
            else
            {
                int rows = Math.Max(1, (shownMembers.Count + cols - 1) / cols);
                h = 34f * s + 14f * s + strip + rows * (tileH + tileGap);
            }

            visible.Add((sq, i, shownMembers, collapsed, h));
            totalH += h + cardGap;
        }

        ulong scrollId = KitMotion.Id(0x7510u);
        float scroll = canvas.Input.Scroll(scrollId, listR, totalH, viewHeight: innerR.Height, barPadY: 5f * s, barHitW: 14f * s);

        canvas.Renderer.PushClip(innerR);
        if (visible.Count == 0)
        {
            canvas.DrawCenteredText(Loc.Tr("No matching characters"), innerR, 13f * s, canvas.Tokens.GreyedBright);
        }
        else
        {
            float y = innerR.Y - scroll;

            for (int i = 0; i < visible.Count; i++)
            {
                var (squad, squadIndex, shownMembers, collapsed, h) = visible[i];
                var cardR = new UiRect(innerR.X, y, innerR.Width, h);
                y += h + cardGap;

                if (cardR.Y + cardR.Height < innerR.Y || cardR.Y > innerR.Y + innerR.Height) continue;

                bool hoveredCard = canvas.Input.PointerIn(cardR);
                if (hoveredCard) dropSquad = squad.Id;

                DrawSquadCard(canvas, player, squad, squadIndex, shownMembers, collapsed, maxSquadSize, byId, cellIndex,
                    portraitAtlas, portraitAtlasW, portraitAtlasH, cardR, innerR, cols, tileW, tileH, tileGap, s,
                    draggingPortrait, draggingSquad, hoveredCard, ref dropMemberIndex);
            }
        }

        canvas.Renderer.PopClip();
        canvas.Scrollbar(scrollId, listR, totalH, innerR.Height, insetRight: 4f, padY: 5f);
    }

    /// <summary>
    /// Draws one squad card: worn parchment header strip (collapse toggle, editable name, optional formations, Select button, member count, Delete
    /// button), for the faction's owner and leaders the strip of who may control the squad, then the portrait grid well (both omitted when
    /// collapsed).
    /// </summary>
    void DrawSquadCard(KitCanvas canvas, PlayerInterface player, SquadView squad, int squadIndex, List<CharacterId> members, bool collapsed,
        int maxSquadSize, Dictionary<CharacterId, CharacterSnapshot> byId, Dictionary<CharacterId, int> cellIndex,
        SampledTexture? portraitAtlas, int portraitAtlasW, int portraitAtlasH,
        UiRect cardR, UiRect clipR, int cols, float tileW, float tileH, float tileGap, float s,
        bool draggingPortrait, bool draggingSquad, bool hoveredCard, ref int dropMemberIndex)
    {
        bool dropHighlight = (draggingPortrait || (draggingSquad && _squadDrag?.SquadId != squad.Id)) && hoveredCard;
        var cardBg = UiTokens.Rgba(26, 22, 19, 0.88f);
        var cardBorder = dropHighlight ? canvas.Tokens.BrassLight with { W = 0.72f } : canvas.Tokens.PlateRim;
        canvas.Renderer.Rect(cardR, cardBg, 4f * s, cardBorder, dropHighlight ? 1.5f : 1f);

        float headerH = 30f * s;
        var headerR = new UiRect(cardR.X + 4f * s, cardR.Y + 4f * s, cardR.Width - 8f * s, headerH);
        DrawCardHeader(canvas, player, squad, squadIndex, collapsed, maxSquadSize, byId, headerR, clipR, s);
        if (collapsed) return;

        float gridY = headerR.Y + headerR.Height + 7f * s;
        var snapshot = player.Session.CurrentSnapshot;
        var controlMembers = ClanSection.ControlMembers(snapshot, squad);
        int controlSlots = ControlSlots(snapshot, squad, controlMembers);
        if (controlSlots > 0)
        {
            float stripH = ControlStripHeight(controlSlots, headerR.Width, s);
            DrawControlStrip(canvas, player, squad, controlMembers, new UiRect(headerR.X, gridY - 3f * s, headerR.Width, stripH), s);
            gridY += stripH;
        }

        var grid = new UiRect(cardR.X + 10f * s, gridY, cardR.Width - 20f * s, cardR.Y + cardR.Height - gridY);
        DrawMemberGrid(canvas, player, squad, squadIndex, members, byId, cellIndex, portraitAtlas, portraitAtlasW, portraitAtlasH, grid, clipR,
            cols, tileW, tileH, tileGap, s, draggingPortrait, ref dropMemberIndex);
    }

    /// <summary>
    /// Draws a card's header strip in <paramref name="headerR"/>: the collapse chevron, Delete, the member count, Select (off for a squad the viewer
    /// may not control), the formation controls when on, the editable name and the blank grip that drags the card to reorder.
    /// </summary>
    void DrawCardHeader(KitCanvas canvas, PlayerInterface player, SquadView squad, int squadIndex, bool collapsed, int maxSquadSize,
        Dictionary<CharacterId, CharacterSnapshot> byId, UiRect headerR, UiRect clipR, float s)
    {
        canvas.PaperCard(headerR, 3f, dropShadow: false);

        // Left collapse/expand chevron button
        float chevSz = 22f * s;
        float by = headerR.Y + (headerR.Height - chevSz) * 0.5f;
        var chevR = new UiRect(headerR.X + 4f * s, by, chevSz, chevSz);
        if (canvas.ForgedButton(KitMotion.Id(0x7518u, squad.Id), chevR, collapsed ? "+" : "-", fontSize: 11f, uppercase: false))
        {
            if (!_collapsedSquads.Add(squad.Id)) _collapsedSquads.Remove(squad.Id);
        }

        // Right-side header controls: DELETE button, member count, SELECT button, optional formation picker
        float delW = 64f * s;
        var delR = new UiRect(headerR.X + headerR.Width - delW - 5f * s, by, delW, chevSz);
        if (canvas.ForgedButton(KitMotion.Id(0x7520u, squad.Id), delR, Loc.Tr("Delete"), danger: true, fontSize: 10.5f))
            player.Say(new RemoveSquadCommand(squad.Id) { Tick = player.Session.CommandTick });

        float countW = 48f * s;
        var countR = new UiRect(delR.X - countW - 5f * s, headerR.Y, countW, headerR.Height);
        string countText = string.Format(CultureInfo.InvariantCulture, "{0}/{1}", squad.Members.Count, maxSquadSize);
        canvas.DrawCenteredText(countText, countR, 12f * s, squad.Members.Count >= maxSquadSize ? canvas.Tokens.Bad : canvas.Tokens.Secondary);

        float selW = 64f * s;
        var selR = new UiRect(countR.X - selW - 5f * s, by, selW, chevSz);
        var presentIds = squad.Members.Where(byId.ContainsKey).ToArray();
        var snapshot = player.Session.CurrentSnapshot;
        bool controlled = ClanSection.ViewerControls(snapshot, squad);
        string? selectTip = controlled ? null : NoControlTip(snapshot);
        if (canvas.ForgedButton(KitMotion.Id(0x7528u, squad.Id), selR, Loc.Tr("Select"), disabled: presentIds.Length == 0 || !controlled,
            fontSize: 10.5f, tooltip: selectTip))
            player.Select(presentIds, canvas.Input.ShiftHeld);

        float rightLimit = selR.X - 6f * s;
        float nameX = chevR.X + chevR.Width + 6f * s;
        UiRect[]? chips = null;
        if (player.SquadFormations)
        {
            var shapeR = DrawFormationControls(canvas, player, squad, headerR, rightLimit, by, chevSz, s);
            rightLimit = shapeR.X - 8f * s;
            if (_openShapeSquad == squad.Id)
            {
                chips = ShapeChipRects(nameX, shapeR, FormationShapes.All.Count, s);
                rightLimit = chips[0].X - 8f * s;
            }
        }

        var nameR = DrawName(canvas, player, squad, headerR, nameX, rightLimit, keepNameWidth: chips is null, s);
        float gripX = nameR.X + nameR.Width + 6f * s;
        DrawGrip(canvas, squad, new UiRect(gripX, headerR.Y, rightLimit - gripX, headerR.Height), clipR, s);

        // The picker last: the last widget drawn under a press takes it, and neither the name nor the drag handle may (they end left of it)
        if (chips is not null) DrawShapeChips(canvas, player, squad, squadIndex, chips);
    }

    /// <summary>
    /// Draws the squad's editable name from <paramref name="nameX"/>, ending by <paramref name="rightLimit"/>, and returns its rectangle. The name
    /// keeps at least 80 (scaled) when <paramref name="keepNameWidth"/>; otherwise it shrinks, and is left out below 24.
    /// </summary>
    static UiRect DrawName(KitCanvas canvas, PlayerInterface player, SquadView squad, UiRect headerR, float nameX, float rightLimit,
        bool keepNameWidth, float s)
    {
        float room = rightLimit - nameX - 6f * s;
        float nameW = MathF.Min(230f * s, keepNameWidth ? MathF.Max(80f * s, room) : MathF.Max(0f, room));
        var nameR = new UiRect(nameX, headerR.Y + 3f * s, nameW, headerR.Height - 6f * s);
        if (nameW < 24f * s) return nameR;

        if (canvas.EditableLabel(KitMotion.Id(0x7560u, squad.Id), nameR, squad.Name, canEdit: true, fontSize: 13.5f,
            colour: canvas.Tokens.Secondary) is { } renamed)
        {
            string trimmed = renamed.Length > SquadManagement.NameLength ? renamed[..SquadManagement.NameLength] : renamed;
            player.Say(new RenameSquadCommand(squad.Id, trimmed) { Tick = player.Session.CommandTick });
        }

        return nameR;
    }

    /// <summary>
    /// Why the viewer may not control a squad: they stepped back from it as the faction's owner, or the faction's leaders have not let them.
    /// </summary>
    static string NoControlTip(WorldSnapshot snapshot) =>
        ClanSection.OwnsFaction(snapshot)
            ? Loc.Tr("You chose not to control this squad.")
            : Loc.Tr("Your faction's leaders have not let you control this squad.");

    /// <summary>
    /// How many ticks the control strip of <paramref name="squad"/> holds for a leading viewer: one per player of <paramref name="members"/>, and
    /// the offline one; 0 for non-leaders or when nothing can be toggled.
    /// </summary>
    static int ControlSlots(WorldSnapshot snapshot, SquadView squad, List<SeatListing> members) =>
        ClanSection.LeadsFaction(snapshot) && (members.Count > 0 || squad.OfflineControllers > 0)
            ? members.Count + (squad.OfflineControllers > 0 ? 1 : 0)
            : 0;

    /// <summary>
    /// How many players a row of a control strip <paramref name="width"/> wide holds.
    /// </summary>
    static int ControlSlotsPerRow(float width, float s) => Math.Max(1, (int)((width - ControlCaptionW * s) / (ControlSlotW * s)));

    /// <summary>
    /// The height of a control strip <paramref name="width"/> wide for <paramref name="players"/> players: as many rows as they fill; 0 for none.
    /// </summary>
    static float ControlStripHeight(int players, float width, float s)
    {
        if (players == 0) return 0f;

        int perRow = ControlSlotsPerRow(width, s);
        return (players + perRow - 1) / perRow * ControlStripH * s;
    }

    /// <summary>
    /// Draws the control strip in <paramref name="r"/> for the faction's owner or leaders: its caption, then a tick and name for each controllable
    /// player in <paramref name="members"/> (the viewer first) in rows, lit while they may control the squad; a click lets them or stops them
    /// (<see cref="SquadControlCommand"/>).
    /// </summary>
    static void DrawControlStrip(KitCanvas canvas, PlayerInterface player, SquadView squad, List<SeatListing> members, UiRect r, float s)
    {
        float px = 11.5f * s;
        float rowH = ControlStripH * s;
        float textDy = (rowH - canvas.Renderer.LineHeight(px)) * 0.5f;
        canvas.Renderer.DrawText(Loc.Tr("Control:"), r.X + 6f * s, r.Y + textDy, px, canvas.Tokens.GreyedBright);

        int viewerSeat = player.Session.CurrentSnapshot.Viewer.SeatId;
        int perRow = ControlSlotsPerRow(r.Width, s);
        float tickSz = 16f * s;
        for (int k = 0; k < members.Count; k++)
        {
            var member = members[k];
            float x = r.X + ControlCaptionW * s + k % perRow * ControlSlotW * s;
            float y = r.Y + k / perRow * rowH;
            bool allowed = ClanSection.MemberControls(squad, member);
            var tickR = new UiRect(x, y + (rowH - tickSz) * 0.5f, tickSz, tickSz);
            string tip = member.Seat == viewerSeat
                ? Loc.Tr("Let yourself control this squad.")
                : Loc.Tr("Let {1} control this squad.", member.Name);
            if (canvas.TickBox(KitMotion.Id(0x7590u, squad.Id, member.Seat), tickR, allowed, tip))
                player.Say(new SquadControlCommand(squad.Id, member.Seat, !allowed) { Tick = player.Session.CommandTick });

            string name = canvas.Renderer.FitText(member.Name, ControlSlotW * s - tickSz - 14f * s, px);
            canvas.Renderer.DrawText(name, tickR.X + tickSz + 4f * s, y + textDy, px, allowed ? canvas.Tokens.Main : canvas.Tokens.GreyedBright);
        }

        if (squad.OfflineControllers <= 0) return;

        int slot = members.Count;
        float ox = r.X + ControlCaptionW * s + slot % perRow * ControlSlotW * s;
        float oy = r.Y + slot / perRow * rowH;
        var offlineR = new UiRect(ox, oy + (rowH - tickSz) * 0.5f, tickSz, tickSz);
        string offlineTip = Loc.Tr("Remove offline players from this squad's control list.");
        if (canvas.TickBox(KitMotion.Id(0x7591u, squad.Id), offlineR, true, offlineTip))
            player.Say(new SquadControlCommand(squad.Id, SquadControlCommand.OfflineMembers, false) { Tick = player.Session.CommandTick });

        string offlineName = canvas.Renderer.FitText(Loc.Tr("Offline ({1})", squad.OfflineControllers), ControlSlotW * s - tickSz - 14f * s, px);
        canvas.Renderer.DrawText(offlineName, offlineR.X + tickSz + 4f * s, oy + textDy, px, canvas.Tokens.Main);
    }

    /// <summary>
    /// Draws the squad's leader-ahead tick box and its <c>FORMATION</c> button left of <paramref name="rightLimit"/>, and returns the button's
    /// rectangle. A click on the button opens or closes the squad's shape picker.
    /// </summary>
    UiRect DrawFormationControls(KitCanvas canvas, PlayerInterface player, SquadView squad, UiRect headerR, float rightLimit, float by,
        float chevSz, float s)
    {
        float tickSz = 18f * s;
        var leadR = new UiRect(rightLimit - tickSz, headerR.Y + (headerR.Height - tickSz) * 0.5f, tickSz, tickSz);
        if (canvas.TickBox(KitMotion.Id(0x7530u, squad.Id), leadR, squad.LeaderAhead,
            Loc.Tr("Leader in front: when the squad follows its leader, the leader walks alone ahead and the formation follows behind.")))
            player.Say(new SquadShapeCommand(squad.Id, LeaderAhead: !squad.LeaderAhead) { Tick = player.Session.CommandTick });

        float shapeW = 128f * s;
        var shapeR = new UiRect(leadR.X - shapeW - 6f * s, by, shapeW, chevSz);
        if (canvas.ForgedButton(KitMotion.Id(0x7540u, squad.Id), shapeR, SquadShapeControls.Caption(squad.Shape), fontSize: 10f))
            _openShapeSquad = _openShapeSquad == squad.Id ? null : squad.Id;

        return shapeR;
    }

    /// <summary>
    /// The open shape picker's chips: <paramref name="count"/> in a row on the <c>FORMATION</c> button's line, ending 6 (scaled) left of the
    /// button at <paramref name="shapeR"/> and starting no further left than <paramref name="left"/>; each 58 wide (scaled), narrower when the
    /// room is short.
    /// </summary>
    internal static UiRect[] ShapeChipRects(float left, UiRect shapeR, int count, float s)
    {
        float gap = 3f * s;
        float right = shapeR.X - 6f * s;
        float room = MathF.Max(0f, right - left - gap * (count - 1));
        float chipW = MathF.Min(58f * s, room / count);
        float x = right - count * chipW - (count - 1) * gap;

        var chips = new UiRect[count];
        for (int k = 0; k < count; k++)
            chips[k] = new UiRect(x + k * (chipW + gap), shapeR.Y, chipW, shapeR.Height);
        return chips;
    }

    /// <summary>
    /// Draws the open shape picker of <paramref name="squad"/>, a chip per shape at <paramref name="chips"/> (its own selected). A pick sets the
    /// shape and closes the picker.
    /// </summary>
    void DrawShapeChips(KitCanvas canvas, PlayerInterface player, SquadView squad, int squadIndex, UiRect[] chips)
    {
        var shapes = FormationShapes.All;
        for (int k = 0; k < shapes.Count; k++)
        {
            if (!canvas.ForgedButton(KitMotion.Id(0x7550u, squadIndex * 16 + k), chips[k], SquadShapeControls.Name(shapes[k]),
                selected: shapes[k] == squad.Shape, fontSize: 9.5f))
                continue;

            player.Say(new SquadShapeCommand(squad.Id, Shape: shapes[k]) { Tick = player.Session.CommandTick });
            _openShapeSquad = null;
        }
    }

    /// <summary>
    /// The blank parchment header zone <paramref name="gripR"/>: a press there starts dragging the card to reorder the squads.
    /// </summary>
    void DrawGrip(KitCanvas canvas, SquadView squad, UiRect gripR, UiRect clipR, float s)
    {
        if (gripR.Width <= 12f * s) return;

        var hitR = gripR.Intersect(clipR);
        if (hitR.Width <= 0f || hitR.Height <= 0f) return;

        var (_, pressed, _, _, _) = canvas.Input.Interact(KitMotion.Id(0x7570u, squad.Id), hitR, silent: true);
        if (pressed && _squadDrag is null && _portraitDrag is null) _squadDrag = (squad.Id, canvas.Input.Pointer);
    }

    /// <summary>
    /// Draws the card's member portraits in <paramref name="grid"/> (or the drop hint when it has none), each draggable and double-clicked to
    /// select and focus; reports the member under the pointer.
    /// </summary>
    void DrawMemberGrid(KitCanvas canvas, PlayerInterface player, SquadView squad, int squadIndex, List<CharacterId> members,
        Dictionary<CharacterId, CharacterSnapshot> byId, Dictionary<CharacterId, int> cellIndex,
        SampledTexture? portraitAtlas, int portraitAtlasW, int portraitAtlasH, UiRect grid, UiRect clipR,
        int cols, float tileW, float tileH, float tileGap, float s, bool draggingPortrait, ref int dropMemberIndex)
    {
        float gridX = grid.X;
        float gridY = grid.Y;
        var ptr = canvas.Input.Pointer;

        if (members.Count == 0)
        {
            var emptyR = new UiRect(gridX, gridY, grid.Width, tileH);
            canvas.DrawCenteredText(Loc.Tr("Drop characters here"), emptyR, 11.5f * s, canvas.Tokens.GreyedBright with { W = 0.65f });
            return;
        }
        for (int k = 0; k < members.Count; k++)
        {
            var id = members[k];
            if (draggingPortrait && _portraitDrag?.Character == id) continue;

            int col = k % cols, row = k / cols;
            var tileR = new UiRect(gridX + col * (tileW + tileGap), gridY + row * (tileH + tileGap), tileW, tileH);
            var hitR = tileR.Intersect(clipR);
            var member = byId[id];
            if (hitR.Width > 0f && hitR.Height > 0f)
            {
                if (canvas.Input.PointerIn(hitR)) dropMemberIndex = k;

                string tip = BuildPortraitTooltip(player, member, squad.Name);
                var (_, pressed, _, dbl, _) = canvas.Input.Interact(KitMotion.Id(0x7580u, squadIndex * 64 + k), hitR, tooltip: tip, silent: true);
                if (dbl)
                {
                    CancelPortraitDrag();
                    player.Select([id], false);
                    player.FocusMember(id, false);
                }
                else if (pressed && _portraitDrag is null && _squadDrag is null)
                {
                    StartPortraitDrag(id, ptr);
                }
            }

            DrawPortraitCell(canvas, player, member, squad.Name, cellIndex.GetValueOrDefault(id, -1), portraitAtlas, portraitAtlasW,
                portraitAtlasH, tileR, s, isDraggingGhost: false);
        }
    }

    /// <summary>
    /// Draws a single squad member portrait tile using the shared live portrait atlas, fading the portrait to 25% alpha when downed, carried, or
    /// in bed (matching the base game's <c>PortraitState.Faded</c>).
    /// </summary>
    static void DrawPortraitCell(KitCanvas canvas, PlayerInterface player, CharacterSnapshot member, string squadName, int atlasCell,
        SampledTexture? portraitAtlas, int portraitAtlasW, int portraitAtlasH, UiRect tileR, float s, bool isDraggingGhost)
    {
        float frameH = tileR.Width;
        var frameR = new UiRect(tileR.X, tileR.Y, tileR.Width, frameH);
        bool faded = member.Body is { Dead: true } or { Unconscious: true } || !member.CarriedBy.IsNone || member.InBed;

        var rim = member.Selected
            ? UiTokens.Hex(0xe8d5a8, 0.96f)
            : isDraggingGhost ? canvas.Tokens.BrassLight
            : canvas.Tokens.PlateRim;
        canvas.Renderer.Rect(frameR, UiTokens.Rgba(44, 37, 31, 0.94f), 3f * s, rim, member.Selected ? 2f : 1f);

        if (portraitAtlas is { } tex && atlasCell >= 0 && portraitAtlasW > 0 && portraitAtlasH > 0)
        {
            var uv = player.PortraitBar.PortraitUv(atlasCell);
            var inner = new UiRect(frameR.X + 2f, frameR.Y + 2f, frameR.Width - 4f, frameR.Height - 4f);
            var tint = faded ? new Vector4(1f, 1f, 1f, 0.25f) : Vector4.One;
            canvas.Renderer.Texture(tex, inner, uv, tint, 2f * s, flipV: true, bottomFade: 0.10f, sideFade: 0.09f, topFade: 0.05f);
        }

        float namePx = 10.5f * s;
        var nameR = new UiRect(tileR.X, frameR.Y + frameR.Height + 2f * s, tileR.Width, tileR.Height - frameH - 2f * s);
        string shown = canvas.Renderer.FitText(player.ShownName(member, ShownPlace.Squad), tileR.Width, namePx);
        var nameCol = member.Selected ? canvas.Tokens.PaperLight : faded ? canvas.Tokens.GreyedBright : canvas.Tokens.Main;
        canvas.DrawCenteredText(shown, nameR, namePx, nameCol);

        _ = squadName;
    }

    /// <summary>
    /// Formats a concise status tooltip for a hovered squad portrait.
    /// </summary>
    static string BuildPortraitTooltip(PlayerInterface player, CharacterSnapshot member, string squadName)
    {
        string name = player.ShownName(member, ShownPlace.Squad);
        int hpPct = (int)MathF.Round(Math.Clamp(member.Body?.WorstPart ?? 1f, 0f, 1f) * 100f);
        string state = member.Body is { Dead: true } ? Loc.Tr("Dead")
            : member.Body is { Unconscious: true } ? Loc.Tr("Unconscious")
            : member.Body is { NeedsAid: true } ? Loc.Tr("Injured")
            : Loc.Tr("Healthy");
        return string.Format(CultureInfo.InvariantCulture, "{0} ({1})\n{2} | {3}%", name, squadName, state, hpPct);
    }

    /// <summary>
    /// Draws the bottom footer with drag/focus hints on the left and the crimson-rimmed <c>DRAG HERE TO DISMISS</c> drop zone on the right.
    /// </summary>
    static void DrawFooter(KitCanvas canvas, UiRect footR, UiRect dismissR, bool overDismiss, bool draggingPortrait, float s)
    {
        float hintPx = 11.5f * s;
        float ty = footR.Y + (footR.Height - canvas.Renderer.LineHeight(hintPx)) * 0.5f;
        string hint = Loc.Tr("Drag portraits between squads | Shift-drop to swap | Double-click to focus");
        string fitted = canvas.Renderer.FitText(hint, MathF.Max(20f, dismissR.X - footR.X - 12f * s), hintPx);
        canvas.Renderer.DrawText(fitted, footR.X + 2f * s, ty, hintPx, canvas.Tokens.GreyedBright);

        var fill = overDismiss
            ? UiTokens.Rgba(128, 38, 28, 0.72f)
            : draggingPortrait ? UiTokens.Rgba(72, 26, 20, 0.56f) : UiTokens.Rgba(26, 17, 15, 0.72f);
        var border = overDismiss ? canvas.Tokens.BadBright : canvas.Tokens.BadBright with { W = draggingPortrait ? 0.85f : 0.40f };
        canvas.Renderer.Rect(dismissR, fill, 4f * s, border, overDismiss ? 1.5f : 1f);
        canvas.DrawCenteredText(Loc.Tr("Drag here to dismiss"), dismissR, 11.5f * s,
            overDismiss ? canvas.Tokens.PaperLight : canvas.Tokens.BadBright, 0.6f * s, uppercase: true);
    }

    /// <summary>
    /// Commits portrait clicks, moves, swaps, dismissals, and squad reorders on left mouse release.
    /// </summary>
    void HandleDrops(KitCanvas canvas, PlayerInterface player, IReadOnlyList<SquadView> squads,
        int dropSquad, int dropMemberIndex, bool overDismiss, bool draggingPortrait, bool draggingSquad)
    {
        if (canvas.Input.LeftDown) return;

        if (_portraitDrag is { } pd)
        {
            _portraitDrag = null;
            if (!draggingPortrait)
            {
                player.Select([pd.Character], canvas.Input.ShiftHeld, toggle: true);
            }
            else if (overDismiss)
            {
                player.SquadWindows.AskDismiss(pd.Character);
            }
            else if (dropSquad >= 0)
            {
                player.Say(new MoveToSquadCommand(pd.Character, dropSquad, dropMemberIndex, canvas.Input.ShiftHeld)
                {
                    Tick = player.Session.CommandTick,
                });
            }
        }

        if (_squadDrag is { } sd)
        {
            _squadDrag = null;
            if (draggingSquad && dropSquad >= 0 && dropSquad != sd.SquadId)
            {
                int targetIdx = -1;
                for (int i = 0; i < squads.Count; i++)
                    if (squads[i].Id == dropSquad) { targetIdx = i; break; }
                if (targetIdx >= 0)
                    player.Say(new ReorderSquadCommand(sd.SquadId, targetIdx) { Tick = player.Session.CommandTick });
            }
        }
    }

    #endregion
}
