using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Rendering.Characters;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;
using Meitou.Simulation;
using Meitou.Simulation.Movement;

namespace Meitou.Game.Ui;

/// <summary>
/// The squad bar's portraits (both UI modes; docs/game/ui-screens.md): a cell per member as the original's <c>Kenshi_PortraitCharacter</c> lays it
/// out (the background, the portrait the renderer draws into its atlas, the name along the bottom, the frame that is the button), left to right on
/// the squad tab's page.
/// </summary>
sealed class PortraitBar(PlayerInterface player)
{
    #region State

    /// <summary>
    /// The ImageBox texture name of the renderer's portrait atlas (<see cref="CharacterRenderer.PortraitAtlas"/>).
    /// </summary>
    public const string PortraitTexture = "meitou:portraits";

    /// <summary>
    /// The portrait atlas's cells for the world's characters (the ones after them are <see cref="RecordPortraits"/>').
    /// </summary>
    internal const int PortraitCells = CharacterRenderer.LivePortraitCells;

    /// <summary>
    /// The cell layout's size (Kenshi_PortraitCharacter: 136 x 136); the parts below are placed in its pixels.
    /// </summary>
    const float PortraitLayoutSize = 136;

    /// <summary>
    /// The first atlas cell after the squad's: the conversation window's speaker.
    /// </summary>
    public const int DialogueNpcCell = PortraitCells - 2;

    /// <summary>
    /// The second atlas cell after the squad's: the conversation window's player character.
    /// </summary>
    public const int DialoguePlayerCell = PortraitCells - 1;

    /// <summary>
    /// How much of its atlas cell a portrait fills (<see cref="CharacterRenderer.PortraitSizeFor"/>); the host sets it with the renderer's look.
    /// </summary>
    public int PortraitSize { get; set; } = CharacterRenderer.FaithfulPortraitSize;

    /// <summary>
    /// Highlights a squad member's portrait while the character is idle (<see cref="Host.UserConfig.HighlightIdlePortraits"/>).
    /// </summary>
    public bool HighlightIdlePortraits { get; set; }

    /// <summary>
    /// Subtle warm amber wash drawn behind an idle member's portrait in the classic squad bar.
    /// </summary>
    static readonly Vector4 IdleWashColour = new(0.95f, 0.72f, 0.22f, 0.22f);

    /// <summary>
    /// Warm amber inner border drawn around an idle member's portrait in the classic squad bar.
    /// </summary>
    static readonly Vector4 IdleBorderColour = new(0.96f, 0.76f, 0.28f, 0.90f);

    /// <summary>
    /// How many of the player's characters are posed every frame however far from the eye (<see cref="FullRateCharacters"/>).
    /// </summary>
    const int FullRateCount = 10;

    /// <summary>
    /// The squad bar's page, its row height and how far its rows are scrolled (the ItemBox scrolls a row per wheel notch).
    /// </summary>
    UiRect _squadBarPage;

    /// <summary>
    /// The squad bar's row height (<see cref="_squadBarPage"/>).
    /// </summary>
    internal float SquadBarRow;

    /// <summary>
    /// How far the squad bar's rows are scrolled (<see cref="_squadBarPage"/>).
    /// </summary>
    internal float SquadBarScroll;

    /// <summary>
    /// The members the squad bar's cells last showed, in cell order (<see cref="MemberOfCell"/>).
    /// </summary>
    IReadOnlyList<CharacterSnapshot> _cellMembers = [];

    /// <summary>
    /// The member whose portrait picture <paramref name="c"/> is (<c>portrait-N</c>, the code mods' <see cref="UiScreens.Portraits"/> anchor); null
    /// for any other control.
    /// </summary>
    internal CharacterSnapshot? MemberOfCell(UiControl c)
    {
        const string prefix = "portrait-";
        if (!c.Name.StartsWith(prefix, StringComparison.Ordinal)) return null;
        if (!int.TryParse(c.Name.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int i)) return null;

        return (uint)i < (uint)_cellMembers.Count ? _cellMembers[i] : null;
    }

    /// <summary>
    /// When each member's flash started (<see cref="Stopwatch"/> ticks); a member leaves when its flash stops.
    /// </summary>
    internal readonly Dictionary<CharacterId, long> PortraitFlashes = [];

    #endregion

    #region Portrait members

    /// <summary>
    /// The cells of the characters' portraits before the conversation's (<see cref="MemberCells()"/>): each keeps its cell while it can.
    /// </summary>
    readonly PortraitCellTable _cells = new(DialogueNpcCell);

    /// <summary>
    /// Reusable per-character lookup filled while resolving portrait members.
    /// </summary>
    readonly Dictionary<CharacterId, CharacterSnapshot> _byIdScratch = [];

    /// <summary>
    /// Reusable wanted-member staging list.
    /// </summary>
    readonly List<CharacterSnapshot> _wantedScratch = [];

    /// <summary>
    /// Reusable wanted-id staging list passed to <see cref="PortraitCellTable.Assign"/>.
    /// </summary>
    readonly List<CharacterId> _wantedIdsScratch = [];

    /// <summary>
    /// Reusable deduplication set when extra squad windows are open.
    /// </summary>
    readonly HashSet<CharacterId> _shownScratch = [];

    /// <summary>
    /// Snapshot for which <see cref="_cachedSquadBar"/> and <see cref="_cachedMemberCells"/> were built.
    /// </summary>
    WorldSnapshot? _cachedCellsSnap;

    /// <summary>
    /// Active squad ids matching <see cref="_cachedCellsSnap"/>.
    /// </summary>
    readonly List<CharacterId> _cachedActiveIds = [];

    /// <summary>
    /// Cached squad bar members for <see cref="SquadBarMembers"/>.
    /// </summary>
    CharacterSnapshot[] _cachedSquadBar = [];

    /// <summary>
    /// Cached <see cref="PlayerInterface.SquadWindows"/> visibility flag matching <see cref="_cachedMemberCells"/>.
    /// </summary>
    bool _cachedSquadsShown;

    /// <summary>
    /// Cached <see cref="PlayerInterface.CharactersWindow"/> visibility flag matching <see cref="_cachedMemberCells"/>.
    /// </summary>
    bool _cachedCharsShown;

    /// <summary>
    /// Cached portrait cell assignments returned by <see cref="MemberCells()"/>.
    /// </summary>
    (CharacterSnapshot Member, int Cell)[] _cachedMemberCells = [];

    /// <summary>
    /// Cached portrait cell index lookup returned by <see cref="MemberCellsById"/>.
    /// </summary>
    readonly Dictionary<CharacterId, int> _cachedCellsById = [];

    /// <summary>
    /// Whether <see cref="_cachedMemberCells"/> is populated and valid for the current squad and window state.
    /// </summary>
    bool _cellsValid;

    /// <summary>
    /// Whether <see cref="_cachedCellsById"/> needs refilling from <see cref="_cachedMemberCells"/>.
    /// </summary>
    bool _cellsByIdDirty = true;

    /// <summary>
    /// An ImageBox's <c>ImageRect</c> for atlas cell <paramref name="cell"/>: the part of the cell its portrait fills.
    /// </summary>
    internal string PortraitRect(int cell)
    {
        int x = cell % CharacterRenderer.PortraitColumns * CharacterRenderer.PortraitCell;
        int y = cell / CharacterRenderer.PortraitColumns * CharacterRenderer.PortraitCell;
        return FormattableString.Invariant($"{x} {y} {PortraitSize} {PortraitSize}");
    }

    /// <summary>
    /// <see cref="PortraitRect"/> as texture coordinates of the whole atlas (0 to 1), for the Meitou windows. The one way to read a character's cell
    /// there: a faithful portrait fills only a quarter of its cell, so never take the whole cell.
    /// </summary>
    internal Vector4 PortraitUv(int cell)
    {
        int column = cell % CharacterRenderer.PortraitColumns, row = cell / CharacterRenderer.PortraitColumns;
        float filled = PortraitSize / (float)CharacterRenderer.PortraitCell;
        return new Vector4(column / (float)CharacterRenderer.PortraitColumns, row / (float)CharacterRenderer.PortraitRows,
            (column + filled) / CharacterRenderer.PortraitColumns, (row + filled) / CharacterRenderer.PortraitRows);
    }

    /// <summary>
    /// The player's characters posed every frame however far (<see cref="CharacterInstance.FullRateAnimation"/>) into <paramref name="into"/>: the
    /// first <see cref="FullRateCount"/> of the squad bar and then the other squads in order, and the first selected one.
    /// </summary>
    public void FullRateCharacters(HashSet<CharacterId> into)
    {
        into.Clear();
        foreach (var c in SquadBarMembers())
        {
            if (into.Count < FullRateCount) into.Add(c.Id);
        }

        foreach (var squad in player.Session.CurrentSnapshot.PlayerSquads)
        {
            foreach (var id in squad.Members)
            {
                if (into.Count < FullRateCount) into.Add(id);
            }
        }

        if (player.Selected().FirstOrDefault() is { } first) into.Add(first.Id);
    }

    /// <summary>
    /// The characters the squad bar shows, the active squad's in order; they come first for atlas cells (<see cref="MemberCells()"/>).
    /// </summary>
    public IReadOnlyList<CharacterSnapshot> SquadBarMembers()
    {
        EnsureMemberCache(wantCells: false);
        return _cachedSquadBar;
    }

    /// <summary>
    /// The characters whose portraits the host draws, each with its atlas cell (<see cref="PortraitCellTable"/>): the squad bar's first, then, while
    /// the squads screen or the debug menu's Edit characters window is open, the other squads' members in order. As many as there are cells before
    /// the conversation's; members past that still show their name and frame, without a portrait picture. A character keeps its cell after it
    /// stops being shown, so its portrait is still there when it shows again (another squad made active, the squads screen reopened).
    /// </summary>
    public IReadOnlyList<(CharacterSnapshot Member, int Cell)> MemberCells()
    {
        EnsureMemberCache(wantCells: true);
        return _cachedMemberCells;
    }

    /// <summary>
    /// Each portrait character's cell, by id (<see cref="MemberCells()"/>).
    /// </summary>
    public Dictionary<CharacterId, int> MemberCellsById()
    {
        EnsureMemberCache(wantCells: true);
        if (_cellsByIdDirty)
        {
            _cachedCellsById.Clear();
            foreach (var (member, cell) in _cachedMemberCells) _cachedCellsById[member.Id] = cell;
            _cellsByIdDirty = false;
        }
        return _cachedCellsById;
    }

    /// <summary>
    /// Rebuilds <see cref="_cachedSquadBar"/> and, when <paramref name="wantCells"/> is true or window visibility changed,
    /// <see cref="_cachedMemberCells"/> only when snapshot, active squad, or squad/character window visibility changed.
    /// </summary>
    void EnsureMemberCache(bool wantCells)
    {
        var snap = player.Session.CurrentSnapshot;
        var active = player.ActiveSquadMembers();
        bool squadsShown = player.SquadWindows.SquadsShown;
        bool charsShown = player.CharactersWindow.Shown;
        bool squadMatches = ReferenceEquals(snap, _cachedCellsSnap) && SequenceMatches(_cachedActiveIds, active);
        if (squadMatches && (!wantCells || (_cellsValid && squadsShown == _cachedSquadsShown && charsShown == _cachedCharsShown))) return;

        _byIdScratch.Clear();
        var chars = snap.Characters;
        for (int i = 0; i < chars.Count; i++)
        {
            var c = chars[i];
            if (player.IsViewers(c)) _byIdScratch[c.Id] = c;
        }

        if (!squadMatches)
        {
            _wantedScratch.Clear();
            for (int i = 0; i < active.Count; i++)
            {
                if (_byIdScratch.TryGetValue(active[i], out var member)) _wantedScratch.Add(member);
            }
            _cachedSquadBar = _wantedScratch.Count == 0 ? [] : [.. _wantedScratch];
            _cachedActiveIds.Clear();
            for (int i = 0; i < active.Count; i++) _cachedActiveIds.Add(active[i]);
            _cachedCellsSnap = snap;
            _cellsValid = false;
        }

        if (!wantCells)
        {
            _byIdScratch.Clear();
            _wantedScratch.Clear();
            return;
        }

        _wantedScratch.Clear();
        _wantedScratch.AddRange(_cachedSquadBar);
        if (squadsShown || charsShown)
        {
            _shownScratch.Clear();
            for (int i = 0; i < _cachedSquadBar.Length; i++) _shownScratch.Add(_cachedSquadBar[i].Id);
            var playerSquads = snap.PlayerSquads;
            for (int s = 0; s < playerSquads.Count; s++)
            {
                var members = playerSquads[s].Members;
                for (int m = 0; m < members.Count; m++)
                {
                    var id = members[m];
                    if (_shownScratch.Add(id) && _byIdScratch.TryGetValue(id, out var member)) _wantedScratch.Add(member);
                }
            }
            _shownScratch.Clear();
        }

        _wantedIdsScratch.Clear();
        for (int i = 0; i < _wantedScratch.Count; i++) _wantedIdsScratch.Add(_wantedScratch[i].Id);
        var cells = _cells.Assign(_wantedIdsScratch);
        var built = cells.Count == 0 ? [] : new (CharacterSnapshot Member, int Cell)[cells.Count];
        for (int i = 0; i < cells.Count; i++)
        {
            var (id, cell) = cells[i];
            built[i] = (_byIdScratch[id], cell);
        }

        _cachedMemberCells = built;
        _cachedSquadsShown = squadsShown;
        _cachedCharsShown = charsShown;
        _cellsValid = true;
        _cellsByIdDirty = true;
        _byIdScratch.Clear();
        _wantedScratch.Clear();
        _wantedIdsScratch.Clear();
    }

    /// <summary>
    /// Whether <paramref name="cached"/> contains the exact same sequence of ids as <paramref name="active"/>.
    /// </summary>
    static bool SequenceMatches(List<CharacterId> cached, IReadOnlyList<CharacterId> active)
    {
        if (cached.Count != active.Count) return false;
        for (int i = 0; i < cached.Count; i++)
            if (cached[i] != active[i]) return false;
        return true;
    }

    /// <summary>
    /// The live cells no portrait character holds, for the other users of the atlas (a character trade row, a code mod's live portrait): the
    /// spare squad cells (<see cref="PortraitCellTable.Spare"/>), then the conversation's two while no conversation shows them.
    /// </summary>
    public IEnumerable<int> SpareCells()
    {
        MemberCells();
        var spare = _cells.Spare();
        return player.Session.CurrentSnapshot.Conversation is null ? spare.Concat([DialogueNpcCell, DialoguePlayerCell]) : spare;
    }

    /// <summary>
    /// The speaker and the player character of the open conversation, whose portraits the host draws into <see cref="DialogueNpcCell"/> and
    /// <see cref="DialoguePlayerCell"/>.
    /// </summary>
    public (CharacterId Npc, CharacterId Player)? DialoguePortraitCharacters() =>
        player.Session.CurrentSnapshot.Conversation is { } talk ? (talk.Speaker.IsNone ? talk.Npc : talk.Speaker, talk.Player) : null;

    /// <summary>
    /// The number that turns a character's portrait camera (<see cref="CharacterSnapshot.PortraitSerial"/>; 0 for one not in the snapshot).
    /// </summary>
    public uint PortraitSerial(CharacterId id) => player.Session.CurrentSnapshot.Characters.FirstOrDefault(c => c.Id == id)?.PortraitSerial ?? 0;

    /// <summary>
    /// The conversation window's two portraits over the layout's <c>NpcPortrait</c> and <c>PlayerPortrait</c> frames.
    /// </summary>
    internal void AddDialoguePortraits(List<UiControl> controls)
    {
        foreach (var (name, cell) in new[] { ("NpcPortrait", DialogueNpcCell), ("PlayerPortrait", DialoguePlayerCell) })
        {
            if (controls.FirstOrDefault(c => c.Name == name) is not { } frame) continue;

            controls.Add(new($"{name}-image", "ImageBox", frame.Bounds, "", "", "", true,
                new Dictionary<string, string> { ["ImageTexture"] = PortraitTexture, ["ImageFlipV"] = "true", ["ImageRect"] = PortraitRect(cell) },
                Vector4.Zero, Pickable: false, Clip: frame.Clip));
        }
    }

    #endregion

    #region Squad bar

    /// <summary>
    /// The wheel over the squad bar scrolls its rows; clamped when the bar is laid out.
    /// </summary>
    internal bool SquadBarWheel(Vector2 p, float steps)
    {
        if (SquadBarRow <= 0 || !_squadBarPage.Contains(p.X, p.Y)) return false;

        SquadBarScroll -= MathF.Sign(steps) * SquadBarRow;
        if (player.ScrollBars.InventoryViews.TryGetValue("SquadPanel", out var view))
            SquadBarScroll = player.ScrollBars.InventoryScroll["SquadPanel"] = Math.Clamp(SquadBarScroll, 0, view.Maximum);

        return true;
    }

    /// <summary>
    /// The member whose portrait is at <paramref name="p"/> in either layout: the classic squad bar's, else the Meitou HUD's squad dock
    /// (<see cref="Hud.SquadDock.MemberAt"/>) where nothing above the HUD covers it. The one place a drop or a right press on a portrait finds its
    /// member.
    /// </summary>
    internal CharacterId? PortraitMemberAt(Vector2 p) => SquadBarMemberAt(p) ?? DockMemberAt(p);

    /// <summary>
    /// The Meitou HUD dock's member whose portrait is at <paramref name="p"/>, unless a faithful window or a popup mod overlay lies over it.
    /// </summary>
    CharacterId? DockMemberAt(Vector2 p)
    {
        if (!player.UiVisible || !player.NativeMeitouHud) return null;
        if (!player.HudComposerTakesPointer(p, player.OverPopupOverlay(p))) return null;

        return player.HudComposer!.SquadMemberAt(p);
    }

    /// <summary>
    /// The squad bar member whose portrait is at <paramref name="p"/>, if any.
    /// </summary>
    internal CharacterId? SquadBarMemberAt(Vector2 p)
    {
        if (!player.UiVisible || MyGuiPresentation.HitTest(player.ArrangeUi(), p.X, p.Y) is not { Action: "meitou:member" } frame
            || !int.TryParse(frame.Argument, NumberStyles.None, CultureInfo.InvariantCulture, out int i)) return null;

        var members = SquadBarMembers();
        return i < members.Count ? members[i].Id : null;
    }

    /// <summary>
    /// Adds the squad bar to <paramref name="panel"/>'s tab page: the portrait cells in their grid, with a scroll bar when they do not fit.
    /// </summary>
    internal void AddSquadPortraits(List<UiControl> controls, UiRect panel)
    {
        _cellMembers = [];
        var members = SquadBarMembers();
        if (members.Count == 0) return;

        // The tab's page (the layout's TabItem rectangle inside SquadPanel).
        var page = new UiRect(panel.X + panel.Width * 0.0183727f, panel.Y + panel.Height * 0.206897f, panel.Width * 0.965879f,
            panel.Height * 0.737069f);
        float scale = player.UiScale;
        var grid = SquadGrid(page, members.Count, scale);
        if (grid.Maximum > 0)
        {
            float barWidth = 17 * scale;
            page = page with { Width = Math.Max(0, page.Width - barWidth) };
            grid = SquadGrid(page, members.Count, scale);
            SquadBarScroll = Math.Clamp(player.ScrollBars.InventoryScroll.GetValueOrDefault("SquadPanel"), 0, grid.Maximum);
            player.ScrollBars.InventoryScroll["SquadPanel"] = SquadBarScroll;
            player.ScrollBars.InventoryViews["SquadPanel"] = (page, grid.Maximum);
            player.ScrollBars.ViewSteps["SquadPanel"] = 24 * scale;
            var track = new UiRect(page.X + page.Width, page.Y, barWidth, page.Height);
            float content = page.Height + grid.Maximum;
            player.ScrollBars.AddScrollBar("SquadPanel", controls, track, page.Height, content, SquadBarScroll, grid.Maximum, panel, "hud-squad");
        }
        else
        {
            player.ScrollBars.InventoryViews.Remove("SquadPanel");
            player.ScrollBars.InventoryTracks.Remove("SquadPanel");
            SquadBarScroll = 0;
        }

        _squadBarPage = page;
        SquadBarRow = grid.Size;
        SquadBarScroll = Math.Clamp(SquadBarScroll, 0, Math.Max(0, grid.Rows * grid.Size - page.Height));
        PrunePortraitFlashes(members);
        AddSquadCells(controls, members, page, grid.Size, grid.Columns);
    }

    /// <summary>
    /// The page's ItemBox (docs/game/ui-screens.md "Squad bar"): square cells 0.9 of its height, or of its width over the members (counted up to 10),
    /// 60 to 128 px at 1080p and even, filled left to right in rows; rows past the page are cut off. Returns the cell size, the columns, the rows and
    /// the scroll maximum.
    /// </summary>
    static (float Size, int Columns, int Rows, float Maximum) SquadGrid(UiRect page, int count, float scale)
    {
        float fit = Math.Min(page.Height * 0.9f, page.Width * 0.9f / Math.Min(count, 10)) / scale;
        float size = MathF.Floor(Math.Clamp(fit, 60, 128) / 2) * 2 * scale;
        int columns = Math.Max(1, (int)(page.Width / size));
        int rows = (count + columns - 1) / columns;
        float maximum = Math.Max(0, rows * size - page.Height);
        return (size, columns, rows, maximum);
    }

    /// <summary>
    /// The squad bar's cells on <paramref name="page"/>, <paramref name="columns"/> to a row of <paramref name="size"/>; rows scrolled off the page
    /// are left out.
    /// </summary>
    void AddSquadCells(List<UiControl> controls, IReadOnlyList<CharacterSnapshot> members, UiRect page, float size, int columns)
    {
        _cellMembers = members;
        float k = size / PortraitLayoutSize;
        var camera = player.Session.Camera.Current;
        var cells = MemberCellsById();
        for (int i = 0; i < members.Count; i++)
        {
            var m = members[i];
            float left = page.X + i % columns * size;
            float top = page.Y + i / columns * size - SquadBarScroll;
            if (top + size <= page.Y || top >= page.Y + page.Height) continue;

            UiRect At(float x, float y, float w, float h) => new(left + x * k, top + y * k, w * k, h * k);

            // The layout's depths, back to front: background, back overlay, portrait, front overlay, frame.
            var state = PortraitStateOf(m, camera.Eye, camera.Target);
            bool idle = HighlightIdlePortraits && (state & PortraitState.Hurt) == 0 && IsIdle(m);
            string background = (state & PortraitState.Hurt) != 0 ? "Hurt" : "Normal";
            float flash = PortraitFlash(m.Id, state);
            controls.Add(PortraitImage($"portrait-back-{i}", At(0, 0, 135, 135), "Background", background, flash) with { Clip = page });
            if (idle)
            {
                controls.Add(new($"portrait-idle-wash-{i}", "Widget", At(6, 6, 124, 123), "", "", "", true,
                    new Dictionary<string, string>(), IdleWashColour, Pickable: false, Clip: page));
            }
            if (BackOverlayName(state) is { Length: > 0 } back)
                controls.Add(PortraitImage($"portrait-back-overlay-{i}", At(6, 5, 124, 124), "BackOverlay", back) with { Clip = page });

            if (cells.TryGetValue(m.Id, out int cell))
            {
                var portrait = new Dictionary<string, string>
                {
                    ["ImageTexture"] = PortraitTexture,
                    ["ImageFlipV"] = "true",
                    ["ImageRect"] = PortraitRect(cell),
                };
                if ((state & PortraitState.Faded) != 0) portrait["Alpha"] = "0.25";
                controls.Add(new($"portrait-{i}", "ImageBox", At(6, 6, 124, 123), "", "", "", true, portrait, Vector4.Zero, Clip: page));
            }
            if (FrontOverlayName(state) is { Length: > 0 } front)
                controls.Add(PortraitImage($"portrait-front-overlay-{i}", At(6, 6, 124, 123), "FrontOverlay", front) with { Clip = page });
            if (idle) AddIdleBorder(controls, i, At(6, 6, 124, 123), MathF.Max(1.5f, 3f * k), page);

            var frameProperties = new Dictionary<string, string> { ["Checked"] = m.Selected ? "true" : "false" };
            controls.Add(new($"member-{i}", "Button", At(0, 0, 136, 136), "", "meitou:member", "Kenshi_PortraitFrameSkin", true,
                frameProperties, Vector4.Zero, Argument: i.ToString(CultureInfo.InvariantCulture), Clip: page));
            AddPortraitName(controls, i, m, At(10, 4, 116, 116), page, idle);
        }
    }

    /// <summary>
    /// The note just above <paramref name="panel"/> naming the faction's other players who also select the viewer's selected characters
    /// (<see cref="OtherSelectors.SquadBarNote"/>); nothing when none does.
    /// </summary>
    internal void AddOtherSelectorsNote(List<UiControl> controls, UiRect panel)
    {
        if (OtherSelectors.SquadBarNote(player) is not { } note) return;

        float height = 22 * player.UiScale;
        var properties = new Dictionary<string, string>
        {
            ["FontName"] = "Kenshi_StandardFont_Medium",
            ["TextAlign"] = "Center",
            ["TextShadow"] = "true",
            ["TextColour"] = OtherSelectors.Colour,
        };
        var bounds = new UiRect(panel.X, panel.Y - height, panel.Width, height);
        controls.Add(new("squad-other-selectors", "TextBox", bounds, note, "", "", true, properties, Vector4.Zero, Pickable: false));
    }

    /// <summary>
    /// Draws a warm amber inner border along all four edges of an idle member's portrait cell.
    /// </summary>
    static void AddIdleBorder(List<UiControl> controls, int index, UiRect rect, float thickness, UiRect page)
    {
        float t = MathF.Min(thickness, MathF.Min(rect.Width, rect.Height) * 0.5f);
        var empty = new Dictionary<string, string>();
        controls.Add(new($"portrait-idle-top-{index}", "Widget", new(rect.X, rect.Y, rect.Width, t), "", "", "", true, empty, IdleBorderColour,
            Pickable: false, Clip: page));
        controls.Add(new($"portrait-idle-bottom-{index}", "Widget", new(rect.X, rect.Y + rect.Height - t, rect.Width, t), "", "", "", true, empty,
            IdleBorderColour, Pickable: false, Clip: page));
        controls.Add(new($"portrait-idle-left-{index}", "Widget", new(rect.X, rect.Y + t, t, MathF.Max(0, rect.Height - 2 * t)), "", "", "", true,
            empty, IdleBorderColour, Pickable: false, Clip: page));
        controls.Add(new($"portrait-idle-right-{index}", "Widget", new(rect.X + rect.Width - t, rect.Y + t, t, MathF.Max(0, rect.Height - 2 * t)),
            "", "", "", true, empty, IdleBorderColour, Pickable: false, Clip: page));
    }

    /// <summary>
    /// Draws the name inside the frame and above its artwork, keeping the full cell as the selection target.
    /// </summary>
    void AddPortraitName(List<UiControl> controls, int index, CharacterSnapshot member, UiRect bounds, UiRect page, bool idle)
    {
        var properties = new Dictionary<string, string>
        {
            ["TextAlign"] = "HCenter Bottom",
            ["TextColour"] = idle ? "1 0.88 0.55" : "1 1 1",
            ["TextShadow"] = "true",
            ["Ellipsize"] = "true",
        };
        string name = player.ShownName(member, ShownPlace.Squad);
        controls.Add(new($"portrait-name-{index}", "TextBox", bounds, name, "", "Kenshi_TextboxStandardText", true,
            properties, Vector4.Zero, Pickable: false, Clip: page));
    }

    #endregion

    #region Portrait states

    /// <summary>
    /// The squad portraits' states (docs/game/ui-screens.md "Portrait cells"): the original's per-cell flags and how its
    /// <c>Kenshi_PortraitCharacter</c> cell shows them, the <c>Background</c> (Normal, or a flashing Hurt), the <c>BackOverlay</c> (Combat, Hunger),
    /// the <c>FrontOverlay</c> (Slave, Prison) and the faded portrait.
    /// </summary>
    [Flags]
    enum PortraitState
    {
        /// <summary>
        /// No flag.
        /// </summary>
        None = 0,

        /// <summary>
        /// The character is selected.
        /// </summary>
        Selected = 1,

        /// <summary>
        /// Away from the camera and in danger: the red background, flashing.
        /// </summary>
        Hurt = 2,

        /// <summary>
        /// Down, carried or in bed: the portrait at a quarter alpha, and no flash.
        /// </summary>
        Faded = 4,

        /// <summary>
        /// In combat mode: the <c>Combat</c> back overlay.
        /// </summary>
        Combat = 8,

        /// <summary>
        /// Shackled: the <c>Slave</c> front overlay.
        /// </summary>
        Slave = 0x10,

        /// <summary>
        /// In a prison: the <c>Prison</c> front overlay.
        /// </summary>
        Prison = 0x20,

        /// <summary>
        /// Being eaten: the <c>Eaten</c> front overlay, over Prison and Slave.
        /// </summary>
        Eaten = 0x40,

        /// <summary>
        /// Hungry (hunger below 1.25): the <c>Hunger</c> back overlay, under Combat.
        /// </summary>
        Hunger = 0x80,
    }

    /// <summary>
    /// The original's flags (<c>FUN_140414dc0</c>); being eaten (<c>+0x279 &amp; 7</c>, <see cref="BodyStatus.BeingEaten"/>) also sets <c>Eaten</c>.
    /// </summary>
    PortraitState PortraitStateOf(CharacterSnapshot m, Vector3 eye, Vector3 focus)
    {
        var s = PortraitState.None;
        if (m.Selected) s |= PortraitState.Selected;
        if (InDangerAway(m, eye, focus)) s |= PortraitState.Hurt;

        bool dead = m.Body is { Dead: true } or { Unconscious: true };
        bool carried = !m.CarriedBy.IsNone;
        if (dead || carried || m.InBed) s |= PortraitState.Faded;

        if (m.Body is { BeingEaten: true }) s |= PortraitState.Eaten;
        if (m.CombatMode) s |= PortraitState.Combat;
        if (m.Body is { Hunger: < 1.25f }) s |= PortraitState.Hunger;
        if (m.Shackled) s |= PortraitState.Slave;
        if (m.Prison is not null) s |= PortraitState.Prison;
        return s;
    }

    /// <summary>
    /// Whether <paramref name="m"/> is standing idle (alive, conscious, free, not in combat, not manning a turret, with no active task or AI/mod
    /// activity): used by both the classic squad bar and the Meitou HUD squad dock when <see cref="HighlightIdlePortraits"/> is on.
    /// </summary>
    internal static bool IsIdle(CharacterSnapshot m)
    {
        if (m.Body is { Dead: true } or { Unconscious: true }) return false;
        if (!m.CarriedBy.IsNone || m.InBed || m.Prison is not null) return false;
        if (m.CombatMode || m.InCombat || m.Attacking || m.Turret is not null) return false;

        return m.Task == CharacterTask.Idle && string.IsNullOrEmpty(m.Activity);
    }

    /// <summary>
    /// The squad bar's and squad tabs' danger test (<c>FUN_1404123a0</c>, docs/game/ui-screens.md "Portrait cells" flag 2): at least 1000 from the
    /// camera and ~316 from its focus, and either up, not imprisoned and fought by someone it senses (<see cref="CharacterSnapshot.Threatened"/>), or
    /// being eaten.
    /// </summary>
    internal static bool InDangerAway(CharacterSnapshot m, Vector3 eye, Vector3 focus)
    {
        bool farAway = Vector3.DistanceSquared(m.Position, eye) >= 1e6f && Vector3.DistanceSquared(m.Position, focus) >= 1e5f;
        if (!farAway) return false;

        bool down = m.Body is { Dead: true } or { Unconscious: true } || !m.CarriedBy.IsNone;
        return !down && m.Threatened && m.Prison is null || m.Body is { BeingEaten: true };
    }

    /// <summary>
    /// The background's alpha (<c>FUN_140415150</c>): a flash starts at 1 and moves by 2 per second, down to 0 and back, while the member is
    /// <see cref="PortraitState.Hurt"/> and not <see cref="PortraitState.Faded"/>; otherwise 1.
    /// </summary>
    float PortraitFlash(CharacterId id, PortraitState s)
    {
        if ((s & PortraitState.Hurt) == 0 || (s & PortraitState.Faded) != 0)
        {
            PortraitFlashes.Remove(id);
            return 1;
        }

        long now = Stopwatch.GetTimestamp();
        if (!PortraitFlashes.TryGetValue(id, out long start)) PortraitFlashes[id] = start = now;

        double t = Stopwatch.GetElapsedTime(start, now).TotalSeconds;
        return (float)Math.Abs(1 - 2 * (t - Math.Floor(t)));
    }

    /// <summary>
    /// Drops the flashes of characters no longer on the squad bar.
    /// </summary>
    void PrunePortraitFlashes(IReadOnlyList<CharacterSnapshot> members)
    {
        if (PortraitFlashes.Count == 0) return;

        foreach (var id in PortraitFlashes.Keys.ToList())
        {
            if (!members.Any(m => m.Id == id)) PortraitFlashes.Remove(id);
        }
    }

    /// <summary>
    /// The back overlay a state shows: Combat, else Hunger; empty for none.
    /// </summary>
    static string BackOverlayName(PortraitState s) =>
        (s & PortraitState.Combat) != 0 ? "Combat" : (s & PortraitState.Hunger) != 0 ? "Hunger" : "";

    /// <summary>
    /// The front overlay a state shows: Eaten, else Prison, else Slave; empty for none.
    /// </summary>
    static string FrontOverlayName(PortraitState s) =>
        (s & PortraitState.Eaten) != 0 ? "Eaten" : (s & PortraitState.Prison) != 0 ? "Prison" : (s & PortraitState.Slave) != 0 ? "Slave" : "";

    /// <summary>
    /// An image of the cell's <c>Kenshi_PortraitImage</c> set at <paramref name="alpha"/>.
    /// </summary>
    static UiControl PortraitImage(string name, UiRect bounds, string group, string image, float alpha = 1)
    {
        var properties = new Dictionary<string, string> { ["ImageResource"] = "Kenshi_PortraitImage", ["ImageGroup"] = group, ["ImageName"] = image };
        if (alpha < 1) properties["Alpha"] = alpha.ToString(CultureInfo.InvariantCulture);
        return new(name, "ImageBox", bounds, "", "", "", true, properties, Vector4.Zero, Pickable: false);
    }

    #endregion
}
