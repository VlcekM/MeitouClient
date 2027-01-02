using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text;
using Meitou.Data.Ui;
using Meitou.Game.Title;
using Meitou.Game.Ui.Kit;
using Meitou.Localisation;
using Meitou.Simulation;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Population;
using Meitou.Simulation.Production;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Right-edge collapsible native Meitou Outpost / Owned-Town card (sits above <see cref="CommandDock"/>), sliding open and shut.
/// Shows inline editable town name (<see cref="RenameTown"/>, a pencil behind it), town tier tag with its conditions on hover, collapse toggle,
/// <c>Open to public</c> tickbox (<see cref="SetTownPublic"/>), Research / Power / Battery charge progress meters, <c>AddTownPanelLines</c> mod
/// lines, and active or upcoming faction events with countdown timers.
/// </summary>
internal sealed class OutpostDock
{
    #region Constants & Fields

    /// <summary>
    /// Expanded logical width of the outpost card.
    /// </summary>
    const float ExpandedWidth = 266f;

    /// <summary>
    /// Collapsed logical width of the outpost card.
    /// </summary>
    const float CollapsedWidth = 214f;

    /// <summary>
    /// Seconds between <see cref="FactionWindow.FactionInfo"/> refreshes for the outpost bar's events list.
    /// </summary>
    const double EventsRefreshSeconds = 0.5;

    /// <summary>
    /// Maximum event rows visible without scrolling inside the outpost card.
    /// </summary>
    const int MaxVisibleEvents = 4;

    /// <summary>
    /// Logical height of one event row.
    /// </summary>
    const float EventRowHeight = 20f;

    /// <summary>
    /// Logical vertical gap between event rows.
    /// </summary>
    const float EventRowGap = 2f;

    /// <summary>
    /// Logical top gap before the Upcoming events section header.
    /// </summary>
    const float EventsTopGap = 2f;

    /// <summary>
    /// Logical height of the Upcoming events section header.
    /// </summary>
    const float EventsHeaderHeight = 16f;

    /// <summary>
    /// Logical gap between the Upcoming events header and the events well.
    /// </summary>
    const float EventsHeaderGap = 4f;

    /// <summary>
    /// Logical vertical padding inside the events well.
    /// </summary>
    const float EventsPadY = 4f;

    /// <summary>
    /// The inline name box's widget id; the pencil starts its edit.
    /// </summary>
    static readonly ulong NameId = KitMotion.Id(0x402u);

    /// <summary>
    /// The upcoming events scroll well's widget id.
    /// </summary>
    static readonly ulong EventsScrollId = KitMotion.Id(0x430u);

    /// <summary>
    /// Live screen-space bounding rectangle of the outpost card.
    /// </summary>
    public UiRect LastBounds { get; private set; }

    /// <summary>
    /// The town the meters show (<see cref="KitMotion.ShownSubject{T}"/>): its number and place, as owned-property towns share number 0, and the
    /// world, as a load can give the same number again.
    /// </summary>
    KitMotion.ShownSubject<(int Number, Vector3 Position, long World)> _shownTown;

    /// <summary>
    /// Cached active and queued faction events shown at the bottom of the expanded outpost card.
    /// </summary>
    readonly List<OutpostEvent> _events = [];

    /// <summary>
    /// Stopwatch timestamp of the last <see cref="_events"/> refresh.
    /// </summary>
    long _eventsReadAt;

    /// <summary>
    /// World epoch <see cref="_events"/> was read from (-1: none yet).
    /// </summary>
    long _eventsEpoch = -1;

    /// <summary>
    /// One active raid or queued campaign parsed from <see cref="FactionWindow.FactionInfo"/>. Target: the name of the town it heads for, "" when
    /// unknown or when its name has it already.
    /// </summary>
    readonly record struct OutpostEvent(string Name, string Faction, string Target, double Hours, bool Active);

    #endregion

    #region Entry Point

    /// <summary>
    /// Draws the outpost card when the camera is within a player outpost or owned-property town.
    /// </summary>
    public void Draw(KitCanvas canvas, PlayerInterface player, HudDockPlacement placement, float viewportW, float viewportH, float baseScale)
    {
        if (!placement.Visible)
        {
            _shownTown.Hide();
            ClearEvents();
            player.TownPanel.PanelHovered = false;
            return;
        }

        var town = player.TownPanel.ActiveTown();
        if (town is null)
        {
            _shownTown.Hide();
            ClearEvents();
            LastBounds = default;
            player.TownPanel.PanelHovered = false;
            return;
        }

        float prevScale = canvas.Scale;
        float s = baseScale * placement.Scale;
        canvas.Scale = s;

        var snapshot = player.Session.CurrentSnapshot;
        bool own = town.Number > 0 && town.Owner == player.Viewer.Faction;
        bool showTradeVis = town.Number > 0 && player.Chat.OnServer
            && snapshot.Viewer.Mode == Simulation.Player.PlayerMode.FreeClans && !snapshot.Viewer.NoPlayerShops;
        bool showAllyBuild = ShowAllyBuild(player, snapshot, town);
        var modLines = player.HasModTownLines ? player.ModTownLines(town, own, snapshot) : [];
        if (!placement.Collapsed) RefreshEvents(player);

        // The card slides between its collapsed and expanded sizes; the body fades with it.
        float open = canvas.Motion.Approach(KitMotion.Id(0x406u), placement.Collapsed ? 0f : 1f, KitMotion.DrawerTau);
        float eventsH = EventsSectionHeight(_events.Count);
        float bodyH = 140f + (showTradeVis ? 30f : 0f) + (showAllyBuild ? 30f : 0f) + modLines.Count * 18f + eventsH;
        float logicalW = Lerp(CollapsedWidth, ExpandedWidth, open);
        float logicalH = Lerp(36f, 44f + bodyH, open);

        var bounds = placement.ResolveRect(viewportW, viewportH, logicalW, logicalH, baseScale);
        LastBounds = bounds;
        player.TownPanel.PanelHovered = canvas.Input.Hovers(bounds);
        canvas.Input.RegisterHitArea(bounds);

        canvas.Plate(bounds);

        float padX = 13f * s;
        float x = bounds.X + padX;
        float w = bounds.Width - padX * 2f;
        float y = bounds.Y + Lerp(7f, 10f, open) * s;

        float headerH = DrawHeader(canvas, player, placement, town, own, x, y, w, s);
        if (open < 0.02f)
        {
            _shownTown.Hide();
            canvas.Scale = prevScale;
            return;
        }

        y += headerH + 8f * s;
        DrawSlidingBody(canvas, player, town, own, showTradeVis, showAllyBuild, modLines, bounds, open, x, y, w, s);
        canvas.Scale = prevScale;
    }

    /// <summary>
    /// Whether the outpost's ally building permission row is shown: a player outpost on a multiplayer server in Free Clans mode.
    /// </summary>
    internal static bool ShowAllyBuild(PlayerInterface player, Simulation.WorldSnapshot snapshot, OutpostSnapshot town) =>
        town.Number > 0 && player.Chat.OnServer && snapshot.Viewer.Mode == Simulation.Player.PlayerMode.FreeClans;

    /// <summary>
    /// Tooltip for the outpost's ally building permission setting.
    /// </summary>
    internal static string AllyBuildTip =>
        Loc.Tr("Controls whether allies may build inside this outpost (placed structures belong to the outpost owner): Off, Ally, or Coalition.");

    /// <summary>
    /// Localized label for a single <see cref="OutpostBuildAccess"/> value.
    /// </summary>
    internal static string AllyBuildLabel(OutpostBuildAccess access) => access switch
    {
        OutpostBuildAccess.Ally => Loc.Tr("Ally"),
        OutpostBuildAccess.Coalition => Loc.Tr("Coalition"),
        _ => Loc.Tr("Off"),
    };

    /// <summary>
    /// The value <paramref name="t"/> of the way from <paramref name="from"/> to <paramref name="to"/>.
    /// </summary>
    static float Lerp(float from, float to, float t) => from + (to - from) * t;

    #endregion

    #region Header

    /// <summary>
    /// Draws the header row: the inline editable name with its pencil, the tier tag with its (i) and tooltip, and the collapse toggle. Returns the
    /// row's height.
    /// </summary>
    float DrawHeader(KitCanvas canvas, PlayerInterface player, HudDockPlacement placement, OutpostSnapshot town, bool own, float x, float y,
        float w, float s)
    {
        float toggleSz = 22f * s;
        var toggleR = new UiRect(x + w - toggleSz, y, toggleSz, toggleSz);
        if (canvas.ForgedButton(KitMotion.Id(0x401u), toggleR, placement.Collapsed ? "+" : "-", fontSize: 12f, uppercase: false))
            placement.Collapsed = !placement.Collapsed;

        float tierX = DrawTierTag(canvas, town, own, toggleR.X - 8f * s, y, toggleSz, s);
        DrawName(canvas, player, town, own, new UiRect(x, y, MathF.Max(40f * s, tierX - 6f * s - x), toggleSz), s);
        return toggleSz;
    }

    /// <summary>
    /// Draws the town's name in <paramref name="nameR"/>: an inline edit box for an owned town, with a pencil right behind the name that starts the
    /// edit (the save menu's rename pencil).
    /// </summary>
    static void DrawName(KitCanvas canvas, PlayerInterface player, OutpostSnapshot town, bool own, UiRect nameR, float s)
    {
        const float fontSize = 13.5f;
        float penSz = 18f * s;
        bool editing = canvas.Input.EditingId == NameId;
        bool pencil = own && !editing;

        float textW = canvas.Renderer.MeasureText(town.Name, fontSize * s) + 4f * s;
        var labelR = pencil ? nameR with { Width = MathF.Min(textW, nameR.Width - penSz - 2f * s) } : nameR;
        if (canvas.EditableLabel(NameId, labelR, town.Name, own, fontSize: fontSize) is { Length: > 0 } renamed)
            player.Say(new RenameTown(town.Number, renamed) { Tick = player.Session.CommandTick });
        if (!pencil) return;

        var penR = new UiRect(labelR.X + labelR.Width + 2f * s, nameR.Y + (nameR.Height - penSz) * 0.5f, penSz, penSz);
        if (MeitouDialogWidgets.DrawPencilButton(canvas, KitMotion.Id(0x407u), penR, s, Loc.Tr("Rename")))
            canvas.Input.BeginEdit(NameId, town.Name, nameR);
    }

    /// <summary>
    /// Draws the tier tag (an owned town's "Owned") ending at <paramref name="right"/>; an outpost's has an (i) behind it and, hovered, the tooltip of
    /// what each tier needs (<see cref="TierTooltip"/>). Returns the tag's left edge.
    /// </summary>
    static float DrawTierTag(KitCanvas canvas, OutpostSnapshot town, bool own, float right, float y, float rowH, float s)
    {
        float px = 11f * s;
        string tier = own ? Loc.Tr("Tier {1}", town.Level) : Loc.Tr("Owned");
        float tierW = canvas.Renderer.MeasureText(tier, px, 0.5f * s, uppercase: true);
        float infoSz = own ? 13f * s : 0f;
        float gap = own ? 4f * s : 0f;
        var tagR = new UiRect(right - tierW - gap - infoSz, y, tierW + gap + infoSz, rowH);
        bool hovered = own && canvas.Input.Hovers(tagR);

        canvas.Renderer.DrawText(tier, tagR.X, y + (rowH - canvas.Renderer.LineHeight(px)) * 0.5f, px, canvas.Tokens.BrassLight, 0.5f * s,
            uppercase: true);
        if (!own) return tagR.X;

        var infoR = new UiRect(right - infoSz, y + (rowH - infoSz) * 0.5f, infoSz, infoSz);
        MeitouDialogWidgets.DrawInfoGlyph(canvas, infoR, s, hovered ? canvas.Tokens.PaperLight : canvas.Tokens.BrassLight with { W = 0.75f });
        if (hovered) canvas.Input.SetTooltip(tagR, TierTooltip(town));

        return tagR.X;
    }

    #endregion

    #region Tier tooltip

    /// <summary>
    /// The tier tag's tooltip: the tier, then per tier what it needs (<see cref="TownLevelCounts"/>), each figure against its threshold and lit when
    /// met, and the tier marked reached; a twin of a placed town notes that its tier follows at the close of build mode.
    /// </summary>
    static string TierTooltip(OutpostSnapshot town)
    {
        var c = town.LevelCounts;
        var tip = new StringBuilder();
        tip.Append(TooltipRuntime.TitleTag).Append(Loc.Tr("Tier {1}", town.Level));

        AppendTier(tip, 1, Loc.Tr("Tier {1}: any one of", 1), town.Level);
        AppendCondition(tip, Loc.Tr("Gates"), c.Gates, 1);
        AppendCondition(tip, Loc.Tr("Buildings with rooms"), c.Houses, TownLevelCounts.Level1Houses);
        AppendCondition(tip, Loc.Tr("Turrets"), c.Turrets, TownLevelCounts.Level1Turrets);
        AppendCondition(tip, Loc.Tr("Research bench level"), c.Research, TownLevelCounts.Level1Research);

        AppendTier(tip, 2, Loc.Tr("Tier {1}: a gate and any one of", 2), town.Level);
        AppendUpperConditions(tip, c, TownLevelCounts.Level2Turrets);

        AppendTier(tip, 3, Loc.Tr("Tier {1}: a gate and all of", 3), town.Level);
        AppendUpperConditions(tip, c, TownLevelCounts.Level3Turrets);

        tip.Append('\n').Append(TooltipRuntime.GreyTag).Append(Loc.Tr("Some raids only come for outposts of a high enough tier."));
        if (town.Site >= 0)
            tip.Append('\n').Append(TooltipRuntime.GreyTag).Append(Loc.Tr("This town's tier is worked out again when you leave build mode."));

        return tip.ToString();
    }

    /// <summary>
    /// Appends a tier's heading row, marked reached when the town's level is at least <paramref name="tier"/>.
    /// </summary>
    static void AppendTier(StringBuilder tip, int tier, string heading, int level)
    {
        tip.Append('\n').Append(TooltipRuntime.MainTag).Append(heading);
        if (level >= tier) tip.Append('\t').Append(ProductionWindows.GoodTag).Append(Loc.Tr("Reached"));
    }

    /// <summary>
    /// Appends tier 2's or 3's conditions: a gate, then buildings with rooms, turrets (<paramref name="turrets"/>) and research.
    /// </summary>
    static void AppendUpperConditions(StringBuilder tip, TownLevelCounts c, int turrets)
    {
        AppendCondition(tip, Loc.Tr("Gates"), c.Gates, 1);
        AppendCondition(tip, Loc.Tr("Buildings with rooms"), c.Houses, TownLevelCounts.UpperHouses);
        AppendCondition(tip, Loc.Tr("Turrets"), c.Turrets, turrets);
        AppendCondition(tip, Loc.Tr("Research bench level"), c.Research, TownLevelCounts.UpperResearch);
    }

    /// <summary>
    /// Appends an indented condition row: its label and <c>have/need</c>, lit when met.
    /// </summary>
    static void AppendCondition(StringBuilder tip, string label, int have, int need)
    {
        string tone = have >= need ? ProductionWindows.GoodTag : TooltipRuntime.MainTag;
        tip.Append('\n').Append(TooltipRuntime.MainTag).Append('-').Append(label).Append('\t').Append(tone)
            .Append(string.Format(CultureInfo.InvariantCulture, "{0}/{1}", have, need));
    }

    #endregion

    #region Body

    /// <summary>
    /// Draws the body clipped to the card and faded by <paramref name="open"/>; while the card is still sliding its controls take no input.
    /// </summary>
    void DrawSlidingBody(KitCanvas canvas, PlayerInterface player, OutpostSnapshot town, bool own, bool showTradeVis, bool showAllyBuild,
        IReadOnlyList<UiTownLine> modLines, UiRect bounds, float open, float x, float y, float w, float s)
    {
        bool prevBlocked = canvas.Input.BlockedByWindow;
        if (open < 0.98f) canvas.Input.BlockedByWindow = true;
        canvas.Renderer.PushClip(bounds);
        canvas.Renderer.PushOpacity(open);

        DrawBody(canvas, player, town, own, showTradeVis, showAllyBuild, x, ref y, w, s);
        DrawModLines(canvas, modLines, x, ref y, w, s);
        if (_events.Count > 0) DrawUpcomingEvents(canvas, town.Name, x, y, w, s);

        canvas.Renderer.PopOpacity();
        canvas.Renderer.PopClip();
        canvas.Input.BlockedByWindow = prevBlocked;
    }

    /// <summary>
    /// Draws the Open to public tick, multiplayer outpost permission rows, and the Research, Power and Battery charge meters.
    /// </summary>
    void DrawBody(KitCanvas canvas, PlayerInterface player, OutpostSnapshot town, bool own, bool showTradeVis, bool showAllyBuild, float x,
        ref float y, float w, float s)
    {
        // Open to public tickbox row
        float checkRowH = 22f * s;
        float tickW = 22f * s, tickH = 21f * s;
        canvas.Renderer.DrawText(Loc.Tr("Open to public"), x, y + (checkRowH - canvas.Renderer.LineHeight(12f * s)) * 0.5f,
            12f * s, own ? canvas.Tokens.Main : canvas.Tokens.GreyedBright);
        var tickR = new UiRect(x + w - tickW, y, tickW, tickH);
        if (own && canvas.TickBox(KitMotion.Id(0x403u), tickR, town.Public))
            player.Say(new SetTownPublic(town.Number, !town.Public) { Tick = player.Session.CommandTick });
        else if (!own)
            canvas.TickBox(KitMotion.Id(0x404u), tickR, town.Public);
        y += checkRowH + 7f * s;

        if (showTradeVis) DrawTradeVisibilityRow(canvas, player, town, own, x, ref y, w, s);
        if (showAllyBuild) DrawAllyBuildRow(canvas, player, town, own, x, ref y, w, s);

        long world = player.Session.Epoch;
        using (canvas.Motion.SnapBars(_shownTown.Show((town.Number, town.Position, world))))
        {
            // Research meter: a research takes game hours, so the bar alone barely moves; the percentage shows it advancing.
            var research = player.Session.CurrentSnapshot.Research.Queue;
            float resFrac = research.Count > 0 ? Math.Clamp(research[0].Progress, 0f, 1f) : 0f;
            string resVal = research.Count > 0
                ? string.Format(CultureInfo.InvariantCulture, "{0}  {1:0.0}%", research[0].Name, resFrac * 100f)
                : Loc.Tr("None");
            DrawMeter(canvas, KitMotion.Id(0x410u, 0), x, ref y, w, Loc.Tr("Research"), resVal, resFrac, s);

            // Power meter
            var p = town.Power;
            float powFrac = p.Demand > 0 ? Math.Clamp(p.Generated / p.Demand, 0f, 1f) : (p.Generated > 0 ? 1f : 0f);
            string powVal = string.Format(CultureInfo.InvariantCulture, "{0}/{1}", (int)p.Generated, (int)p.Demand);
            DrawMeter(canvas, KitMotion.Id(0x410u, 1), x, ref y, w, Loc.Tr("Power"), powVal, powFrac, s);

            // Battery charge meter
            float batFrac = p.Capacity > 0 ? Math.Clamp(p.Charge / p.Capacity, 0f, 1f) : 0f;
            string batCore = string.Format(CultureInfo.InvariantCulture, "{0}/{1}", (int)p.Charge, (int)p.Capacity);
            string batVal = p.Charging > 0 ? batCore + " >>" : p.Draining > 0 ? "<< " + batCore : batCore;
            DrawMeter(canvas, KitMotion.Id(0x410u, 2), x, ref y, w, Loc.Tr("Battery charge"), batVal, batFrac, s);
        }
    }

    /// <summary>
    /// Draws the mod-added town panel lines (<c>AddTownPanelLines</c>) from <paramref name="y"/> down.
    /// </summary>
    static void DrawModLines(KitCanvas canvas, IReadOnlyList<UiTownLine> modLines, float x, ref float y, float w, float s)
    {
        for (int i = 0; i < modLines.Count; i++)
        {
            var ml = modLines[i];
            var lineR = new UiRect(x, y, w, 16f * s);
            if (ml.Press is not null)
            {
                if (canvas.ForgedButton(KitMotion.Id(0x420u, i), lineR, string.IsNullOrEmpty(ml.Value) ? ml.Label : $"{ml.Label}: {ml.Value}",
                    fontSize: 10.5f, uppercase: false, tooltip: ml.Tooltip))
                {
                    ml.Press();
                }
            }
            else
            {
                canvas.KeyValueRow(lineR, ml.Label, ml.Value ?? "", fontSize: 11.5f, tooltip: ml.Tooltip);
            }

            y += 18f * s;
        }
    }

    /// <summary>
    /// Draws the multiplayer market visibility dropdown (<c>Private</c> / <c>Ally</c> / <c>Coalition</c> / <c>Public</c>) for a player outpost.
    /// </summary>
    static void DrawTradeVisibilityRow(KitCanvas canvas, PlayerInterface player, OutpostSnapshot town, bool own, float x, ref float y, float w,
        float s)
    {
        float rowH = 23f * s;
        float btnW = 96f * s;
        string tip = Loc.Tr("Controls who can see this outpost's location and shop orders in the Market tab: Private, Ally, Coalition, or Public.");
        canvas.Renderer.DrawText(Loc.Tr("Market visibility"), x, y + (rowH - canvas.Renderer.LineHeight(12f * s)) * 0.5f,
            12f * s, own ? canvas.Tokens.Main : canvas.Tokens.GreyedBright);

        int selected = town.TradeVisibility switch
        {
            OutpostTradeVisibility.Private => 0,
            OutpostTradeVisibility.AlliesOnly => 1,
            OutpostTradeVisibility.Coalition => 2,
            _ => 3,
        };
        var btnR = new UiRect(x + w - btnW, y, btnW, rowH);
        canvas.Dropdown(KitMotion.Id(0x405u), btnR, Building.BuildingSelection.AccessTierOptions(), selected, picked =>
        {
            var next = picked switch
            {
                0 => OutpostTradeVisibility.Private,
                1 => OutpostTradeVisibility.AlliesOnly,
                2 => OutpostTradeVisibility.Coalition,
                _ => OutpostTradeVisibility.Everyone,
            };
            player.Say(new SetTownTradeVisibility(town.Number, next) { Tick = player.Session.CommandTick });
        }, fontSize: 10.5f, disabled: !own, tooltip: tip);

        y += rowH + 7f * s;
    }

    /// <summary>
    /// Draws the multiplayer ally building dropdown (<c>Off</c> / <c>Ally</c> / <c>Coalition</c>) for a player outpost.
    /// </summary>
    static void DrawAllyBuildRow(KitCanvas canvas, PlayerInterface player, OutpostSnapshot town, bool own, float x, ref float y, float w, float s)
    {
        float rowH = 23f * s;
        float btnW = 96f * s;
        canvas.Renderer.DrawText(Loc.Tr("Ally building"), x, y + (rowH - canvas.Renderer.LineHeight(12f * s)) * 0.5f,
            12f * s, own ? canvas.Tokens.Main : canvas.Tokens.GreyedBright);

        int selected = town.AllyBuildAccess switch
        {
            OutpostBuildAccess.Ally => 1,
            OutpostBuildAccess.Coalition => 2,
            _ => 0,
        };
        string[] options = [Loc.Tr("Off"), Loc.Tr("Ally"), Loc.Tr("Coalition")];
        var btnR = new UiRect(x + w - btnW, y, btnW, rowH);
        canvas.Dropdown(KitMotion.Id(0x408u), btnR, options, selected, picked =>
        {
            var next = picked switch
            {
                1 => OutpostBuildAccess.Ally,
                2 => OutpostBuildAccess.Coalition,
                _ => OutpostBuildAccess.Off,
            };
            player.Say(new SetTownAllyBuildAccess(town.Number, next) { Tick = player.Session.CommandTick });
        }, fontSize: 10.5f, disabled: !own, tooltip: AllyBuildTip);

        y += rowH + 7f * s;
    }

    /// <summary>
    /// Draws one labelled outpost meter (top key/value row + 9px Kenshi progress bar).
    /// </summary>
    static void DrawMeter(KitCanvas canvas, ulong id, float x, ref float y, float w, string label, string value, float frac, float s)
    {
        canvas.KeyValueRow(new UiRect(x, y, w, 15f * s), label, value, fontSize: 11.5f);
        y += 17f * s;
        canvas.ProgressBar(id, new UiRect(x, y, w, 9f * s), frac);
        y += 15f * s;
    }

    #endregion

    #region Upcoming events

    /// <summary>
    /// Drops cached events when the outpost card is hidden or has no active town.
    /// </summary>
    void ClearEvents()
    {
        _events.Clear();
        _eventsEpoch = -1;
    }

    /// <summary>
    /// Refreshes <see cref="_events"/> from <see cref="FactionWindow.FactionInfo"/> at most every <see cref="EventsRefreshSeconds"/>, or at once
    /// when the world epoch changes.
    /// </summary>
    void RefreshEvents(PlayerInterface player)
    {
        long epoch = player.Session.Epoch;
        if (epoch == _eventsEpoch && Stopwatch.GetElapsedTime(_eventsReadAt).TotalSeconds < EventsRefreshSeconds) return;

        _eventsEpoch = epoch;
        _eventsReadAt = Stopwatch.GetTimestamp();
        _events.Clear();

        var (_, raw) = player.FactionWindow.FactionInfo?.Invoke() ?? ([], []);
        if (raw.Count == 0) return;

        ParseEvents(raw, _events);
        _events.Sort(CompareEvents);
    }

    /// <summary>
    /// Logical height reserved for the Upcoming events section (0 when there are no active or queued events).
    /// </summary>
    static float EventsSectionHeight(int count)
    {
        if (count == 0) return 0f;

        int shown = Math.Min(count, MaxVisibleEvents);
        float listH = shown * EventRowHeight + (shown - 1) * EventRowGap + EventsPadY * 2f;
        return EventsTopGap + EventsHeaderHeight + EventsHeaderGap + listH - 6f;
    }

    /// <summary>
    /// Parses the Faction tab's <see cref="FactionInfoLine"/> sequence into structured <see cref="OutpostEvent"/> entries (active running raids
    /// and queued upcoming campaigns).
    /// </summary>
    static void ParseEvents(IReadOnlyList<FactionInfoLine> lines, List<OutpostEvent> target)
    {
        string faction = "";
        for (int i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            switch (line.Kind)
            {
                case FactionInfoKind.Heading:
                    faction = line.Label.Trim('-');
                    break;
                case FactionInfoKind.Name:
                    string detail = "";
                    if (i + 1 < lines.Count && lines[i + 1].Kind == FactionInfoKind.Detail)
                    {
                        // "{faction}- {town}", the original's line
                        detail = lines[i + 1].Value;
                        if (detail.IndexOf("- ", StringComparison.Ordinal) is >= 0 and var dash) detail = detail[(dash + 2)..];
                        i++;
                    }

                    target.Add(new(line.Label, faction, detail, double.NaN, Active: true));
                    break;
                case FactionInfoKind.Queued:
                    target.Add(new(line.Label, faction, line.Value, line.Hours, Active: false));
                    break;
            }
        }
    }

    /// <summary>
    /// Orders active raids first, then queued events from soonest to latest.
    /// </summary>
    static int CompareEvents(OutpostEvent a, OutpostEvent b)
    {
        if (a.Active != b.Active) return a.Active ? -1 : 1;
        if (a.Active) return string.Compare(EventName(a), EventName(b), StringComparison.OrdinalIgnoreCase);

        bool aNan = double.IsNaN(a.Hours);
        bool bNan = double.IsNaN(b.Hours);
        if (aNan != bNan) return aNan ? 1 : -1;
        if (aNan) return 0;

        return a.Hours.CompareTo(b.Hours);
    }

    /// <summary>
    /// The row title of <paramref name="ev"/> on the card of the town named <paramref name="here"/>: its name, with the town it heads for when
    /// that is another one (the list is the whole faction's).
    /// </summary>
    static string EventTitle(OutpostEvent ev, string here) =>
        ev.Target.Length == 0 || ev.Target == here ? EventName(ev) : Loc.Tr("{1} ({2})", ev.Target, EventName(ev));

    /// <summary>
    /// Returns the display name of <paramref name="ev"/>, falling back to its faction name when the campaign has no display name.
    /// </summary>
    static string EventName(OutpostEvent ev)
    {
        if (!string.IsNullOrWhiteSpace(ev.Name)) return Loc.Tr(ev.Name);
        if (!string.IsNullOrWhiteSpace(ev.Faction)) return ev.Faction;
        return Loc.Tr("Upcoming events");
    }

    /// <summary>
    /// Builds the hover tooltip for one upcoming or active event row.
    /// </summary>
    static string EventTooltip(OutpostEvent ev)
    {
        var tip = new StringBuilder();
        tip.Append(TooltipRuntime.TitleTag).Append(EventName(ev));
        if (!string.IsNullOrWhiteSpace(ev.Faction))
            tip.Append('\n').Append(TooltipRuntime.MainTag).Append(Loc.Tr("Faction:")).Append('\t').Append(ev.Faction);

        if (!string.IsNullOrWhiteSpace(ev.Target))
            tip.Append('\n').Append(TooltipRuntime.MainTag).Append(Loc.Tr("Target")).Append('\t').Append(ev.Target);

        if (ev.Active)
        {
            tip.Append('\n').Append(TooltipRuntime.GreyTag).Append(Loc.Tr("Active"));
        }
        else if (!double.IsNaN(ev.Hours))
        {
            tip.Append('\n').Append(TooltipRuntime.MainTag).Append(Loc.Tr("ETA:")).Append('\t').Append(FactionWindow.TotalTime(ev.Hours));
        }

        return tip.ToString();
    }

    /// <summary>
    /// Draws the Upcoming events section header and compact scrollable list of active raids and queued events with their countdown timers.
    /// </summary>
    void DrawUpcomingEvents(KitCanvas canvas, string here, float x, float y, float w, float s)
    {
        y += EventsTopGap * s;
        MeitouPanelHelpers.DrawSectionHeader(canvas, Loc.Tr("Upcoming events"), new UiRect(x, y, w, EventsHeaderHeight * s), s);
        y += (EventsHeaderHeight + EventsHeaderGap) * s;

        int shown = Math.Min(_events.Count, MaxVisibleEvents);
        float padY = EventsPadY * s;
        float rowH = EventRowHeight * s;
        float step = (EventRowHeight + EventRowGap) * s;
        float viewH = shown * rowH + (shown - 1) * EventRowGap * s;
        float wellH = viewH + padY * 2f;
        var wellR = new UiRect(x, y, w, wellH);

        MeitouPanelHelpers.DrawWarmWell(canvas, wellR, 4f);

        float contentH = _events.Count * rowH + (_events.Count - 1) * EventRowGap * s;
        bool scrollable = contentH > viewH + 1f;
        float scroll = scrollable
            ? canvas.Input.Scroll(EventsScrollId, wellR, contentH, stepPx: step, viewHeight: viewH, barPadY: padY)
            : 0f;

        float innerX = wellR.X + 5f * s;
        float innerW = MathF.Max(10f, wellR.Width - (scrollable ? 15f : 10f) * s);
        var innerClip = new UiRect(wellR.X + 2f * s, wellR.Y + padY, MathF.Max(1f, wellR.Width - 4f * s), viewH);

        canvas.Renderer.PushClip(innerClip);
        float rowY = wellR.Y + padY - scroll;
        for (int i = 0; i < _events.Count; i++)
        {
            var rowR = new UiRect(innerX, rowY, innerW, rowH);
            if (rowY + rowH >= innerClip.Y && rowY <= innerClip.Y + innerClip.Height)
                DrawEventRow(canvas, _events[i], here, rowR, s);

            rowY += step;
        }

        canvas.Renderer.PopClip();
        if (scrollable) canvas.Scrollbar(EventsScrollId, wellR, contentH, viewH, insetRight: 3f, padY: EventsPadY);
    }

    /// <summary>
    /// Draws a single active raid or queued event row with its label on the left and status/timer on the right.
    /// </summary>
    static void DrawEventRow(KitCanvas canvas, OutpostEvent ev, string here, UiRect rowR, float s)
    {
        bool hovered = canvas.Input.Hovers(rowR);
        Vector4 fill;
        Vector4 border;
        if (ev.Active)
        {
            fill = canvas.Tokens.BadBright with { W = hovered ? 0.22f : 0.14f };
            border = canvas.Tokens.BadBright with { W = hovered ? 0.45f : 0.26f };
        }
        else
        {
            fill = hovered ? UiTokens.Rgba(44, 38, 32, 0.72f) : UiTokens.Rgba(28, 24, 20, 0.35f);
            border = hovered ? canvas.Tokens.PlateRimSoft with { W = 0.28f } : canvas.Tokens.PlateRimSoft;
        }

        canvas.Renderer.Rect(rowR, fill, 2.5f * s, border, 1f);

        float px = 11f * s;
        float padX = 5f * s;
        float ty = rowR.Y + (rowR.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        string timer = ev.Active
            ? Loc.Tr("Active")
            : double.IsNaN(ev.Hours)
                ? ""
                : FactionWindow.TotalTime(ev.Hours);
        bool urgent = ev.Active || (!double.IsNaN(ev.Hours) && ev.Hours <= 1.0);
        var timerCol = urgent ? canvas.Tokens.BadBright : canvas.Tokens.BrassLight;
        var labelCol = ev.Active || hovered ? canvas.Tokens.PaperLight : canvas.Tokens.Main;

        float timerW = timer.Length > 0 ? canvas.Renderer.MeasureText(timer, px) : 0f;
        float maxLabelW = timerW > 0f ? MathF.Max(10f, rowR.Width - padX * 2f - timerW - 6f * s) : rowR.Width - padX * 2f;
        string label = canvas.Renderer.FitText(EventTitle(ev, here), maxLabelW, px);

        canvas.Renderer.DrawText(label, rowR.X + padX, ty, px, labelCol);
        if (timer.Length > 0)
            canvas.Renderer.DrawText(timer, rowR.X + rowR.Width - padX - timerW, ty, px, timerCol);

        if (hovered) canvas.Input.SetTooltip(rowR, EventTooltip(ev));
    }

    #endregion
}
