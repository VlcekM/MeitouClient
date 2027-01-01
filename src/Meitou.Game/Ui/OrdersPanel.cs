using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Simulation;
using Meitou.Simulation.Player;

namespace Meitou.Game.Ui;

/// <summary>
/// The HUD's orders panel (docs/game/ui-screens.md section 4): the order toggles, the run speed arrows and the jobs list.
/// </summary>
sealed class OrdersPanel(PlayerInterface player)
{
    #region State

    /// <summary>
    /// The orders panel's toggles by the words in their widget names (the layout names only <c>OrdersChaseButton</c>, <c>OrdersMedicButton</c> and
    /// <c>OrdersRescueButton</c> for certain, docs/game/ui-screens.md section 4; the rest are matched by the button's word, so a differently spelt
    /// name still binds). Prospect is its own action (ProspectingPanel).
    /// </summary>
    static readonly (string Word, CharacterOrders Order)[] OrderWords =
    [
        ("Block", CharacterOrders.Block), ("Hold", CharacterOrders.Hold), ("Chase", CharacterOrders.Jobs), ("Passive", CharacterOrders.Passive),
        ("Ranged", CharacterOrders.Ranged), ("Taunt", CharacterOrders.Taunt), ("Sneak", CharacterOrders.Sneak), ("Stealth", CharacterOrders.Sneak),
        ("Jobs", CharacterOrders.Jobs),
    ];

    /// <summary>
    /// The start of an order toggle's action (<see cref="BindOrders"/>): the order's name follows.
    /// </summary>
    const string OrderAction = "meitou:order.";

    /// <summary>
    /// The interface action of every job off (<see cref="PlayerInterface.ExecuteUiAction"/>: its sound and its order), the JOBS toggle's right
    /// click in both HUDs.
    /// </summary>
    internal const string AllJobsOffAction = "order." + nameof(CharacterOrders.AllJobsOff);

    /// <summary>
    /// The tint of the JOBS toggle while every job is off (<see cref="CharacterOrders.AllJobsOff"/>): a red over the button's skin, so it reads
    /// apart from both on (lit) and off (unlit). Meitou's look: the original has no third state.
    /// </summary>
    const string AllJobsOffTint = "1 0.45 0.38";

    /// <summary>
    /// The speed icon per mode: the <c>Kenshi_CharacterSpeedSet</c> image names, in mode order.
    /// </summary>
    static readonly string[] RunSpeedIcons = ["Walk", "Jog", "Run", "Group"];

    /// <summary>
    /// The jobs list's row layout (<c>Kenshi_OrdersPanelOrder.layout</c>: a <c>Kenshi_ConnectBarSkin</c> bar, <c>OrderText</c> and
    /// <c>RemoveButton</c>).
    /// </summary>
    internal MyGuiLayout? OrdersRowLayout;

    /// <summary>
    /// The first Obedient Slave job of the jobs list (the tutorial highlight PanelOrdersJobObedience), -1: none.
    /// </summary>
    internal int ObedienceJob = -1;

    /// <summary>
    /// The jobs rows drawn at half alpha: the jobs switch does not let the job run (<see cref="BindJobs"/>).
    /// </summary>
    readonly HashSet<string> _dimmedJobs = [];

    /// <summary>
    /// Effective per-job Haul to storage reach per jobs row id for rows that show the reach cycle button (<see cref="BindJobs"/>).
    /// </summary>
    readonly Dictionary<string, HaulReach> _jobReaches = new(StringComparer.Ordinal);

    /// <summary>
    /// The job row (its list index) pressed and being dragged to a new place in the list; null: none.
    /// </summary>
    internal int? JobDrag;

    /// <summary>
    /// Where the dragged job row was pressed.
    /// </summary>
    Vector2 _jobDragPress;

    /// <summary>
    /// The press point less the dragged row's corner (the drawn copy keeps it under the pointer).
    /// </summary>
    Vector2 _jobDragOffset;

    /// <summary>
    /// The dragged row and its parts as last found in the list, kept while the list scrolls it out of view.
    /// </summary>
    readonly List<UiControl> _jobDragParts = [];

    /// <summary>
    /// The character whose jobs list took the last job-row click (for double-click workplace focus).
    /// </summary>
    CharacterId _lastJobClickOwner = CharacterId.None;

    /// <summary>
    /// The job-list index of the last job-row click (-1: none).
    /// </summary>
    int _lastJobClick = -1;

    /// <summary>
    /// <see cref="Stopwatch.GetTimestamp"/> of the last job-row click.
    /// </summary>
    long _lastJobClickAt;

    /// <summary>
    /// The translations of each custom job type's owning mod (set by <see cref="Modding.GameMods.ConnectModUi"/>; null without mod jobs).
    /// </summary>
    internal IReadOnlyDictionary<Data.Gameplay.Ai.TaskType, Localisation.ModTranslations>? JobTypeTexts;

    /// <summary>
    /// Optional row label callbacks for custom job types (set by <see cref="Modding.GameMods.ConnectModUi"/>; null without custom labels).
    /// </summary>
    internal IReadOnlyDictionary<Data.Gameplay.Ai.TaskType, Func<Simulation.Production.PermaJob, string?>>? JobTypeLabels;

    /// <summary>
    /// The code mods' buttons beside the jobs list (docs/modding.md "Character panel lines and job panel buttons").
    /// </summary>
    internal JobModButtons ModButtons { get; } = new(player);

    #endregion

    #region Order toggles

    /// <summary>
    /// Binds the order toggles (checked while the lead selected character has the order; JOBS tinted while every job is off) and the speed arrows
    /// of the HUD.
    /// </summary>
    internal void BindOrders(UiBindings b, Simulation.CharacterSnapshot? lead)
    {
        foreach (var w in player.FaithfulHud.Widgets)
        {
            if (w.Type != "Button" || !w.Name.StartsWith("Orders", StringComparison.Ordinal)) continue;

            foreach (var (word, order) in OrderWords)
            {
                if (!w.Name.Contains(word, StringComparison.Ordinal)) continue;

                b.Actions[w.Name] = OrderAction + order;
                if (lead is null) b.Disabled.Add(w.Name);
                if (lead is not null && (lead.Orders & order) != 0)
                    b.Properties[w.Name] = new Dictionary<string, string> { ["Checked"] = "true" };
                else if (order == CharacterOrders.Jobs && lead is not null && (lead.Orders & CharacterOrders.AllJobsOff) != 0)
                    b.Properties[w.Name] = new Dictionary<string, string> { ["Colour"] = AllJobsOffTint };
                break;
            }
        }

        b.Actions["SpeedArrowLeft"] = "meitou:runspeed.-1";
        b.Actions["SpeedArrowRight"] = "meitou:runspeed.1";

        // The icon shows the lead's mode (docs/game/ui-screens.md); with nobody selected it keeps the layout's.
        if (lead is null) return;

        int icon = Math.Min((int)lead.RunSpeed, RunSpeedIcons.Length - 1);
        b.Properties["SpeedPanel"] = new Dictionary<string, string> { ["ImageName"] = RunSpeedIcons[icon] };
    }

    /// <summary>
    /// A right click on the JOBS toggle (<paramref name="action"/> its <see cref="OrderAction"/> Jobs): the selection's every job off, also those
    /// that run with JOBS off, or, where the first selected has every job off, back to JOBS off (<see cref="CharacterOrders.AllJobsOff"/>;
    /// Meitou's, the original's right click does nothing). False for any other control or with nobody selected.
    /// </summary>
    internal bool RightClick(string action)
    {
        if (action != OrderAction + nameof(CharacterOrders.Jobs) || player.Selected().Count == 0) return false;

        player.ExecuteUiAction(AllJobsOffAction, "");
        return true;
    }

    #endregion

    #region Jobs list

    /// <summary>
    /// The jobs rows' parts by what they are made from (<see cref="JobRowParts"/> depends on nothing else), kept from one arrangement to the next:
    /// the parts only change when the jobs, the window or the language do.
    /// </summary>
    Dictionary<JobRowKey, List<UiControl>> _jobRowParts = [];

    /// <summary>
    /// The parts the arrangement under way uses; they become <see cref="_jobRowParts"/> once it is done, so rows gone are dropped.
    /// </summary>
    Dictionary<JobRowKey, List<UiControl>> _jobRowPartsNext = [];

    /// <summary>
    /// What a jobs row's parts are made from: the row's name, place, clip, caption and argument, whether it is dimmed, its optional Haul to storage
    /// reach, the row layout and the layers it is arranged with, and the language its captions are translated into.
    /// </summary>
    readonly record struct JobRowKey(string Name, UiRect Bounds, UiRect? Clip, string Caption, string Argument, bool Dimmed, HaulReach? Reach,
        MyGuiLayout Layout, IReadOnlyList<string> Layers, GameLanguage Language);

    /// <summary>
    /// The jobs list (<c>JobsPanel</c>, docs/game/ui-screens.md section 4): the lead's jobs, one <c>Kenshi_OrdersPanelOrder</c> row each, int(24 x
    /// height / 1080) tall (<see cref="AddJobRowParts"/>), numbered from 1, with an X that removes it from that character; with none, the layout's
    /// hint. Rows are dragged to reorder.
    /// </summary>
    internal void BindJobs(UiBindings b, Simulation.CharacterSnapshot? lead)
    {
        ObedienceJob = -1;
        _dimmedJobs.Clear();
        _jobReaches.Clear();
        var jobs = new List<UiListItem>();
        var snapshot = player.Session.CurrentSnapshot;
        bool showReach = SquadAiTab.ShowsHaulReach(snapshot);
        for (int i = 0; i < (lead?.Jobs.Count ?? 0); i++)
        {
            var job = lead!.Jobs[i];
            if (job.Type == Data.Gameplay.Ai.TaskType.SlaveObedience && ObedienceJob < 0) ObedienceJob = i;

            string id = "job:" + i.ToString(CultureInfo.InvariantCulture);
            if (!Simulation.Production.PermaJobs.SwitchLets(lead.Orders, job.Type, snapshot.Rules.AnimalStayCloseFix)) _dimmedJobs.Add(id);
            if (showReach && Simulation.Production.PermaJobs.HasHaulReach(job.Type)) _jobReaches[id] = job.HaulReach ?? snapshot.HaulReach;

            jobs.Add(new(id, (i + 1).ToString(CultureInfo.InvariantCulture) + ": " + JobRowText(job)));
        }

        b.Lists["JobsPanel"] = jobs;
        b.Properties["JobsPanel"] = new Dictionary<string, string>
        {
            ["LineSkin"] = "Kenshi_ConnectBarSkin",
            ["LineHeight"] = ((int)(24 * player.UiScale)).ToString(CultureInfo.InvariantCulture),
        };
        b.ScrollOffsets["JobsPanel"] = player.ScrollBars.InventoryScroll.GetValueOrDefault("JobsPanel");
        ModButtons.Bind(b, lead);

        // The brackets are the panel's, not the catalog's (its keys have none: "No jobs assigned", "To add jobs, hold shift key when giving an
        // order").
        if (jobs.Count > 0)
        {
            b.Hidden.Add("JobsPanelInfo");
            return;
        }

        b.Text["JobsPanelInfo"] = "[" + Loc.Tr("No jobs assigned") + "]\n["
            + Loc.Tr("To add jobs, hold shift key when giving an order") + "]";
    }

    /// <summary>
    /// The wheel over the jobs list scrolls it a line a step; false elsewhere.
    /// </summary>
    internal bool JobsWheel(Vector2 p, float steps)
    {
        if (!player.ScrollBars.InventoryViews.TryGetValue("JobsPanel", out var view) || !view.View.Contains(p.X, p.Y)) return false;

        float line = 24 * player.HudUiScale;
        float scroll = player.ScrollBars.InventoryScroll.GetValueOrDefault("JobsPanel");
        player.ScrollBars.InventoryScroll["JobsPanel"] = Math.Clamp(scroll - steps * line, 0, view.Maximum);
        return true;
    }

    /// <summary>
    /// Adds the jobs list's scroll bar when its lines do not fit.
    /// </summary>
    internal void AddJobScrollBar(List<UiControl> controls)
    {
        int panelIndex = controls.FindIndex(c => c.Name == "JobsPanel");
        if (panelIndex < 0) return;

        var panel = controls[panelIndex];
        float line = MyGuiPresentation.Num(panel.Properties, "ListLine", 24 * player.UiScale);
        float maximum = MyGuiPresentation.Num(panel.Properties, "ScrollMax");
        if (maximum <= 0)
        {
            player.ScrollBars.InventoryViews.Remove("JobsPanel");
            player.ScrollBars.InventoryTracks.Remove("JobsPanel");
            return;
        }

        float scroll = Math.Clamp(player.ScrollBars.InventoryScroll.GetValueOrDefault("JobsPanel"), 0, maximum);
        player.ScrollBars.InventoryScroll["JobsPanel"] = scroll;
        float barWidth = 17 * player.UiScale;
        float gap = 3 * player.UiScale;
        var view = panel.Bounds with { Width = Math.Max(0, panel.Bounds.Width - barWidth - gap) };
        player.ScrollBars.InventoryViews["JobsPanel"] = (view, maximum);
        player.ScrollBars.ViewSteps["JobsPanel"] = 24 * player.UiScale;
        NarrowJobRows(controls, view, barWidth, gap);

        var track = new UiRect(panel.Bounds.X + panel.Bounds.Width - barWidth, panel.Bounds.Y, barWidth, panel.Bounds.Height);
        player.ScrollBars.AddScrollBar("JobsPanel", controls, track, view.Height, view.Height + maximum, scroll, maximum, panel.Clip, "hud-jobs");
    }

    /// <summary>
    /// Narrows the jobs rows and their parts by the scroll bar's width (<paramref name="barWidth"/> and <paramref name="gap"/>) and clips them to the
    /// list's view.
    /// </summary>
    static void NarrowJobRows(List<UiControl> controls, UiRect view, float barWidth, float gap)
    {
        for (int i = 0; i < controls.Count; i++)
        {
            bool ownedByList = controls[i].Properties.GetValueOrDefault("ListOwner") == "JobsPanel";
            if (!ownedByList && !controls[i].Name.StartsWith("JobsPanel@row", StringComparison.Ordinal)) continue;

            float width = Math.Max(0, controls[i].Bounds.Width - barWidth - gap);
            controls[i] = controls[i] with { Bounds = controls[i].Bounds with { Width = width }, Clip = controls[i].Clip?.Intersect(view) ?? view };
        }
    }

    /// <summary>
    /// The name a mod registered for its own job type (docs/modding.md "Mod jobs"), in its owning mod's translation when present; null for any
    /// other type.
    /// </summary>
    string? ModJobName(Data.Gameplay.Ai.TaskType type)
    {
        string? name = player.ModExtensions?.Invoke()?.JobTypes.GetValueOrDefault(type);
        if (name is null || JobTypeTexts?.GetValueOrDefault(type) is not { } texts) return name;

        return texts.Text(name);
    }

    /// <summary>
    /// The target label a mod's callback gives for <paramref name="job"/>, in its owning mod's translation when present and kept on one line; null for
    /// none or blanks.
    /// </summary>
    string? ModJobLabel(Simulation.Production.PermaJob job)
    {
        if (JobTypeLabels?.GetValueOrDefault(job.Type) is not { } label || label(job) is not { } custom) return null;
        if (string.IsNullOrWhiteSpace(custom)) return null;

        string translated = JobTypeTexts?.GetValueOrDefault(job.Type) is { } texts ? texts.Text(custom) : custom;
        return UiHost.OneLine(translated);
    }

    /// <summary>
    /// A jobs row: the type's text (a mod's job: the name it registered) and the building, town machine, rock, training dummy or character it
    /// targets. The engineer works every site, not the one it was ordered on, so its row is plain "Engineer" (<b>Observed</b> in the original by players, #348/#353).
    /// </summary>
    internal string JobRowText(Simulation.Production.PermaJob job)
    {
        string name = Simulation.Production.PermaJobs.Text(job.Type) ?? ModJobName(job.Type) ?? job.Type.ToString();
        string text = Loc.Tr(name);
        if (job.Type == Data.Gameplay.Ai.TaskType.JobBuilder) return text;

        if (ModJobLabel(job) is { } custom) return text + ": " + custom;

        if (job.Site is { } id && player.Session.CurrentSnapshot.Buildings.FirstOrDefault(s => s.Id == id) is { } site)
            return text + ": " + player.Build.ShownSiteName(site);

        // A rock is no registry building: its id names its BUILDING (an Iron Ore deposit, a Stone outcrop).
        if (job.Site is { } rockId && Simulation.Production.ProductionSystem.NaturalRecord(rockId) is { } rock)
            return text + ": " + (player.Build.Services?.ShownName(rock) ?? rock);

        // A town building's machine (a well, a farm: townwork:<key>) is no registry building either: its machine names its BUILDING (#1039).
        if (player.Production.Machine(job.Site) is { IsContainer: false } machine)
            return text + ": " + (player.Build.Services?.ShownName(machine.Record) ?? machine.Record);

        if (job.Site is { } dummyId && player.Session.CurrentSnapshot.Dummies.FirstOrDefault(d => d.Id == dummyId) is { } dummy)
            return text + ": " + (player.Build.Services?.ShownName(dummy.Record) ?? dummy.Record);

        // A job per target (TaskData +8: Bodyguard, Staying close) names its character (docs/game/ui-screens.md, jobs list); Obedient Slave does not.
        if (!job.Character.IsNone && Simulation.Production.PermaJobs.PerTarget(job.Type)
            && player.Session.CurrentSnapshot.Characters.FirstOrDefault(c => c.Id == job.Character) is { Name.Length: > 0 } target)
        {
            return text + ": " + player.ShownName(target, ShownPlace.Panel);
        }

        return text;
    }

    /// <summary>
    /// Each jobs row's text and X over its bar (the original's cell layout <c>Kenshi_OrdersPanelOrder</c>; the X's tutorial: "remove a job at any
    /// time by pressing the X button"). The row keeps the list's picking (selection, drag); only the X takes a click of its own.
    /// </summary>
    internal void AddJobRowParts(List<UiControl> controls)
    {
        if (OrdersRowLayout is null) return;

        for (int i = controls.Count - 1; i >= 0; i--)
        {
            var row = controls[i];
            if (row.Properties.GetValueOrDefault("ListOwner") != "JobsPanel") continue;

            bool dimmed = _dimmedJobs.Contains(row.Argument);
            HaulReach? reach = _jobReaches.TryGetValue(row.Argument, out var r) ? r : null;
            controls[i] = row with { Caption = "", Properties = Dimmed(row.Properties, dimmed) };
            controls.InsertRange(i + 1, KeptJobRowParts(row, dimmed, reach));
        }

        (_jobRowParts, _jobRowPartsNext) = (_jobRowPartsNext, _jobRowParts);
        _jobRowPartsNext.Clear();
    }

    /// <summary>
    /// <see cref="JobRowParts"/> of <paramref name="row"/>, reused while the row is made from the same things.
    /// </summary>
    List<UiControl> KeptJobRowParts(UiControl row, bool dimmed, HaulReach? reach)
    {
        var key = new JobRowKey(row.Name, row.Bounds, row.Clip, row.Caption, row.Argument, dimmed, reach, OrdersRowLayout!, player.UiResources.Layers,
            Loc.Language);
        if (!_jobRowParts.TryGetValue(key, out var parts)) parts = JobRowParts(row, dimmed, reach);

        _jobRowPartsNext[key] = parts;
        return parts;
    }

    /// <summary>
    /// The row layout's text, optional Haul to storage reach button, and X at <paramref name="row"/>: the layout is 300 x 20 px and sized to the
    /// row, so the text keeps its 10 px left and 35 px right margins (plus the reach button when shown) and the X (Right VStretch) stays 30 px wide
    /// at the right end, a pixel short of the row's height; at an interface scale under 100% all of them shrink with the row. The text is the Main colour (the original's <c>#afa68b</c> prefix).
    /// </summary>
    List<UiControl> JobRowParts(UiControl row, bool dimmed, HaulReach? reach)
    {
        var box = row.Bounds;
        var b = new UiBindings();
        float reachWidth = reach is not null ? MathF.Round(54f * player.UiScale) : 0f;
        float reachReserve = reachWidth > 0 ? reachWidth + 4f : 0f;
        float left = MathF.Round(10 * player.HudScale), margins = MathF.Round(45 * player.HudScale), remove = MathF.Round(30 * player.HudScale);
        var root = OrdersRowLayout!.Roots.FirstOrDefault();
        if (root is not null) b.Positions[root.Name] = new(0, 0, box.Width, box.Height);
        b.Positions["OrderText"] = new(left, 0, Math.Max(0, box.Width - margins - reachReserve), box.Height);
        b.Positions["RemoveButton"] = new(box.Width - remove, 0, remove, Math.Max(0, box.Height - 1));
        b.Text["OrderText"] = row.Caption;
        b.Properties["OrderText"] = new Dictionary<string, string> { ["TextColour"] = PlayerInterface.MainColour };

        var parts = new List<UiControl>();
        foreach (var c in MyGuiPresentation.Arrange(OrdersRowLayout, (int)box.Width, (int)box.Height, b, player.UiResources.Layers))
        {
            if (c.Name == root?.Name) continue;   // the row draws the bar

            var clip = c.Clip is { } inner
                ? (inner with { X = inner.X + box.X, Y = inner.Y + box.Y }).Intersect(row.Clip ?? box)
                : row.Clip;
            bool removes = c.Name == "RemoveButton";
            parts.Add(c with
            {
                Name = $"{row.Name}-{c.Name}",
                Bounds = c.Bounds with { X = c.Bounds.X + box.X, Y = c.Bounds.Y + box.Y },
                Clip = clip,
                Action = removes ? "meitou:job-remove" : c.Action,
                Argument = row.Argument,
                Pickable = removes,
                Properties = Dimmed(c.Properties, dimmed),
            });
        }

        if (reach is { } current)
        {
            var bounds = new UiRect(box.X + box.Width - remove - reachReserve, box.Y, reachWidth, Math.Max(0f, box.Height - 1f));
            var properties = new Dictionary<string, string>(UiTooltips.TextProperties(SquadAiTab.JobHaulReachTip(current)), StringComparer.Ordinal)
            {
                ["TextAlign"] = "Center",
            };
            parts.Add(new($"{row.Name}-ReachButton", "Button", bounds, SquadAiTab.HaulReachCaption(current), "meitou:job-reach",
                "Kenshi_Button1Skin", true, Dimmed(properties, dimmed), Vector4.Zero, Pickable: true, Clip: row.Clip, Argument: row.Argument));
        }

        return parts;
    }

    /// <summary>
    /// A jobs row's properties at half alpha when <paramref name="dimmed"/> (the original's cell alpha 0.5).
    /// </summary>
    static IReadOnlyDictionary<string, string> Dimmed(IReadOnlyDictionary<string, string> properties, bool dimmed) =>
        dimmed ? new Dictionary<string, string>(properties, StringComparer.Ordinal) { ["Alpha"] = "0.5" } : properties;

    #endregion

    #region Drag and remove

    /// <summary>
    /// The job-list index of the jobs row under a point (not its X), or null.
    /// </summary>
    static int? JobRowAt(IReadOnlyList<UiControl> controls, Vector2 p) =>
        JobRowControlAt(controls, p) is { } row
        && int.TryParse(row.Argument.AsSpan(4), NumberStyles.None, CultureInfo.InvariantCulture, out int i) ? i : null;

    /// <summary>
    /// The jobs row under a point (not its X), or null.
    /// </summary>
    static UiControl? JobRowControlAt(IReadOnlyList<UiControl> controls, Vector2 p)
    {
        if (controls.Any(c => c.Action is "meitou:job-remove" or "meitou:job-reach" && c.Bounds.Contains(p.X, p.Y))) return null;

        var row = controls.FirstOrDefault(c => c.Properties.GetValueOrDefault("ListOwner") == "JobsPanel" && c.Bounds.Contains(p.X, p.Y));
        return row is not null && row.Argument.StartsWith("job:", StringComparison.Ordinal) ? row : null;
    }

    /// <summary>
    /// A press on a job row starts dragging it (true: taken).
    /// </summary>
    internal bool JobDragStart(IReadOnlyList<UiControl> controls, Vector2 p)
    {
        JobDrag = JobRowAt(controls, p);
        if (JobDrag is null || JobRowControlAt(controls, p) is not { } row) return false;

        _jobDragParts.Clear();
        _jobDragPress = p;
        _jobDragOffset = p - new Vector2(row.Bounds.X, row.Bounds.Y);
        return true;
    }

    /// <summary>
    /// The dragged jobs row drawn again under the pointer, over everything, from the first move after the press; the row stays in the list. The
    /// original's jobs list is a MyGUI ItemBox, whose drag draws the item's cell again on its drag layer at the pointer, keeping where it was taken
    /// (MyGUI <c>ItemBox::updateDropItems</c>), and its cell draws the same dragged or not (<c>FUN_140723ee0</c> sets only the text and the
    /// alpha; docs/game/ui-screens.md "Orders panel").
    /// </summary>
    internal void AddJobDrag(List<UiControl> controls)
    {
        if (JobDrag is not { } index || player.Mouse == _jobDragPress) return;

        FindJobDragParts(controls, index);
        if (_jobDragParts.Count == 0) return;

        var row = _jobDragParts[0];
        var corner = player.Mouse - _jobDragOffset;
        var shift = corner - new Vector2(row.Bounds.X, row.Bounds.Y);
        var moved = row.Bounds with { X = corner.X, Y = corner.Y };
        controls.Add(DraggedJobPart(row, "JobDrag", shift, moved));
        foreach (var part in _jobDragParts.Skip(1))
            controls.Add(DraggedJobPart(part, "JobDrag-" + part.Name[(row.Name.Length + 1)..], shift, moved));
    }

    /// <summary>
    /// Takes the dragged row (list index <paramref name="index"/>) and the parts that follow it from <paramref name="controls"/> into
    /// <see cref="_jobDragParts"/>; while the row is not in the list's view the last ones found stay.
    /// </summary>
    void FindJobDragParts(List<UiControl> controls, int index)
    {
        string argument = "job:" + index.ToString(CultureInfo.InvariantCulture);
        int at = controls.FindIndex(c => c.Properties.GetValueOrDefault("ListOwner") == "JobsPanel" && c.Argument == argument);
        if (at < 0) return;

        _jobDragParts.Clear();
        _jobDragParts.Add(controls[at]);
        string parts = controls[at].Name + "-";
        for (int i = at + 1; i < controls.Count && controls[i].Name.StartsWith(parts, StringComparison.Ordinal); i++)
            _jobDragParts.Add(controls[i]);
    }

    /// <summary>
    /// A part of the dragged row's copy: moved by <paramref name="shift"/>, clipped to the copy's box <paramref name="row"/>, neither picked nor
    /// acting, and no longer one of the list's rows.
    /// </summary>
    static UiControl DraggedJobPart(UiControl part, string name, Vector2 shift, UiRect row)
    {
        var bounds = part.Bounds with { X = part.Bounds.X + shift.X, Y = part.Bounds.Y + shift.Y };
        var properties = new Dictionary<string, string>(part.Properties, StringComparer.Ordinal);
        properties.Remove("ListOwner");
        return part with { Name = name, Bounds = bounds, Clip = bounds.Intersect(row), Action = "", Pickable = false, Properties = properties };
    }

    /// <summary>
    /// The world position of the static workplace a job targets (player building, natural resource node, town machine, training dummy or seat);
    /// null for untargeted jobs, character jobs and Engineer (which works every site).
    /// </summary>
    internal Vector3? JobWorkplacePosition(Simulation.Production.PermaJob job)
    {
        if (job.Type == Data.Gameplay.Ai.TaskType.JobBuilder || job.Site is not { Length: > 0 } siteId) return null;

        var snapshot = player.Session.CurrentSnapshot;
        if (snapshot.WorkSites.FirstOrDefault(s => s.Id == siteId) is { } workSite) return workSite.Position;
        if (snapshot.Buildings.FirstOrDefault(b => b.Id == siteId) is { } building) return building.Position;
        if (snapshot.Dummies.FirstOrDefault(d => d.Id == siteId) is { } dummy) return dummy.Position;
        if (snapshot.Seats.FirstOrDefault(s => s.Id == siteId) is { } seat) return seat.Position;
        if (Simulation.Production.ProductionSystem.TryParseNaturalPosition(siteId, out var rockPosition)) return rockPosition;

        if (!Simulation.Production.ProductionSystem.IsTownWork(siteId)) return null;

        string key = siteId[Simulation.Production.ProductionSystem.TownWorkPrefix.Length..];
        if (snapshot.NestBuildings.FirstOrDefault(b => b.Id == key) is { } camp) return camp.Position;
        if (snapshot.Containers.FirstOrDefault(c => c.Id == key) is { } container) return container.Position;

        return null;
    }

    /// <summary>
    /// Flies the camera to the static workplace targeted by <paramref name="job"/> when it resolves and lies within camera range.
    /// </summary>
    internal bool FocusJobWorkplace(Simulation.Production.PermaJob job)
    {
        if (JobWorkplacePosition(job) is not { } position || !player.Session.Camera.InRange(position)) return false;

        player.FocusPosition(position);
        return true;
    }

    /// <summary>
    /// The button let go: a dragged job dropped on another row of the list moves there; a double click on the same row focuses its static workplace.
    /// </summary>
    internal void JobDragEnd(Vector2 p)
    {
        if (JobDrag is not { } from) return;

        JobDrag = null;
        if ((player.Selected().FirstOrDefault() ?? player.Lead()) is not { IsPlayer: true } lead) return;
        if (JobRowAt(player.ArrangeUi(), p) is not { } to)
        {
            _lastJobClick = -1;
            return;
        }

        if (to == from)
        {
            TryDoubleClickJob(lead, from, p);
            return;
        }

        _lastJobClick = -1;
        player.Say(new Simulation.Production.MoveJob(lead.Id, from, to) { Tick = player.Session.CommandTick });
    }

    /// <summary>
    /// Tracks a non-drag click on job row <paramref name="index"/> of <paramref name="lead"/> and focuses its static workplace on a double click.
    /// </summary>
    void TryDoubleClickJob(CharacterSnapshot lead, int index, Vector2 p)
    {
        if ((uint)index >= (uint)lead.Jobs.Count || Vector2.DistanceSquared(p, _jobDragPress) > 16f)
        {
            _lastJobClick = -1;
            return;
        }

        long now = Stopwatch.GetTimestamp();
        bool doubleClick = lead.Id == _lastJobClickOwner
            && index == _lastJobClick
            && Stopwatch.GetElapsedTime(_lastJobClickAt, now).TotalSeconds <= PlayerInterface.DoubleTapSeconds;
        (_lastJobClickOwner, _lastJobClick, _lastJobClickAt) = doubleClick
            ? (CharacterId.None, -1, 0)
            : (lead.Id, index, now);

        if (doubleClick && FocusJobWorkplace(lead.Jobs[index]))
            player.InterfaceSounds.Sound("General_Click");
    }

    /// <summary>
    /// Takes a job (the jobs list's row id) off the lead whose list shows it.
    /// </summary>
    internal void RemoveJob(string job)
    {
        if ((player.Selected().FirstOrDefault() ?? player.Lead()) is not { IsPlayer: true } lead) return;
        if (!job.StartsWith("job:", StringComparison.Ordinal)) return;
        if (!int.TryParse(job.AsSpan(4), NumberStyles.None, CultureInfo.InvariantCulture, out int index)) return;

        player.Say(new Simulation.Production.RemoveJob(lead.Id, index) { Tick = player.Session.CommandTick });
    }

    /// <summary>
    /// Cycles the per-job Haul to storage reach of a jobs row (<c>Private</c> -> <c>Ally</c> -> <c>Public</c> -> <c>Private</c>).
    /// </summary>
    internal void CycleJobReach(string job)
    {
        if ((player.Selected().FirstOrDefault() ?? player.Lead()) is not { IsPlayer: true } lead) return;
        if (!job.StartsWith("job:", StringComparison.Ordinal)) return;
        if (!int.TryParse(job.AsSpan(4), NumberStyles.None, CultureInfo.InvariantCulture, out int index)) return;
        if ((uint)index >= (uint)lead.Jobs.Count) return;

        var entry = lead.Jobs[index];
        if (!Simulation.Production.PermaJobs.HasHaulReach(entry.Type)) return;

        var current = entry.HaulReach ?? player.Session.CurrentSnapshot.HaulReach;
        player.Say(new Simulation.Production.SetJobHaulReach(lead.Id, index, SquadAiTab.NextHaulReach(current))
        {
            Tick = player.Session.CommandTick,
        });
    }

    #endregion
}