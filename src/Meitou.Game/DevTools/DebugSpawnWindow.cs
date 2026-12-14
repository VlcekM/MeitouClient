using System.Globalization;
using System.Numerics;
using System.Text;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Ui;
using Meitou.Game.Ui;
using Meitou.Simulation;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Population;

namespace Meitou.Game.DevTools;

/// <summary>
/// The debug menu's Spawn window (docs/game/ui-input.md "Spawn window"): a window of the game's own window system (<see cref="MyGuiScreenHost"/>), not
/// modal and standing just above the squad bar. A search box over the records and one over the factions; under them the kinds (squads, characters,
/// animals), the picked kind's records whose name holds the search, the picked one's portraits and what it is made of, and the factions to spawn
/// into; then the count
/// and the spawn button. A spawn (<see cref="DebugSpawnSquad"/>) goes to the camera's target, as the debug menu's other world actions do. Layout:
/// <see cref="DebugSpawnLayout"/>.
/// </summary>
sealed class DebugSpawnWindow(PlayerInterface player)
{
    #region State

    /// <summary>
    /// The seconds a search waits after the last key.
    /// </summary>
    const double SearchDelay = 0.3;

    /// <summary>
    /// The least height the window keeps in layout pixels when the squad bar leaves less room.
    /// </summary>
    const float MinHeight = 360;

    /// <summary>
    /// The kinds of record the window spawns, in the order of the kinds list.
    /// </summary>
    enum SpawnKind
    {
        /// <summary>
        /// SQUAD_TEMPLATE and UNIQUE_SQUAD_TEMPLATE records: the count is the number of squads.
        /// </summary>
        Squads,
        /// <summary>
        /// CHARACTER records: the count is the number of characters in one squad.
        /// </summary>
        Characters,
        /// <summary>
        /// ANIMAL_CHARACTER records: as characters.
        /// </summary>
        Animals,
    }

    /// <summary>
    /// The kinds' captions, in the order of <see cref="SpawnKind"/>.
    /// </summary>
    static readonly string[] KindCaptions = ["Squads", "Characters", "Animals"];

    /// <summary>
    /// The faction rows above the factions: the record's own (no <see cref="DebugSpawnSquad.Faction"/>), the first faction hostile to the player's
    /// (which also makes the spawn aggro) and the player's own squads.
    /// </summary>
    static readonly UiListItem[] SpecialFactions =
    [
        new(OwnFaction, "Own faction"),
        new(DebugSpawn.HostileFaction, "Hostile to you (attacks)"),
        new(PlayerFaction, "Your squad"),
    ];

    /// <summary>
    /// The ids of the faction rows that name no faction: the record's own, and the player's.
    /// </summary>
    const string OwnFaction = "", PlayerFaction = "player";

    /// <summary>
    /// The record search's text and the faction search's.
    /// </summary>
    readonly DebouncedText _search = new(SearchDelay), _factionSearch = new(SearchDelay);

    /// <summary>
    /// The window's top left corner and size in pixels, made when it opens.
    /// </summary>
    Vector2 _origin, _size;

    /// <summary>
    /// The picked kind.
    /// </summary>
    SpawnKind _kind;

    /// <summary>
    /// The rows of the records list and of the factions list, made again when the kind, a search or the game data changes.
    /// </summary>
    List<UiListItem> _records = [], _factions = [];

    /// <summary>
    /// The picked record's id; null without a pick.
    /// </summary>
    string? _record;

    /// <summary>
    /// The picked faction row's id (<see cref="OwnFaction"/>, <see cref="DebugSpawn.HostileFaction"/>, <see cref="PlayerFaction"/> or a faction id).
    /// </summary>
    string _faction = OwnFaction;

    /// <summary>
    /// How many squads (or characters) a spawn makes.
    /// </summary>
    int _count = 1;

    /// <summary>
    /// What the last spawn did, or why it did nothing.
    /// </summary>
    string _status = "";

    /// <summary>
    /// The window is open.
    /// </summary>
    internal bool Shown => player.FaithfulScreens.IsRegistered(DebugSpawnLayout.Screen) && player.FaithfulScreens.IsOpen(DebugSpawnLayout.Screen);

    /// <summary>
    /// The game data's population (records and factions); null before a world is loaded.
    /// </summary>
    PopulationData? Data => player.PopulationOf?.Invoke();

    #endregion

    #region Lifetime

    /// <summary>
    /// Opens the window (the debug menu's Spawn entry) above the squad bar with the searches emptied; the kind, pick, faction and count stay as they
    /// were left.
    /// </summary>
    internal void Open()
    {
        var screens = player.FaithfulScreens;
        if (!screens.IsRegistered(DebugSpawnLayout.Screen)) screens.Register(DebugSpawnLayout.Screen, DebugSpawnLayout.Build());

        _search.Clear();
        _factionSearch.Clear();
        _status = "";
        screens.SetText(DebugSpawnLayout.Screen, DebugSpawnLayout.SearchBox, "");
        screens.SetText(DebugSpawnLayout.Screen, DebugSpawnLayout.FactionSearchBox, "");
        ShowCount();
        RebuildRecords();
        RebuildFactions();
        (_origin, _size) = DebugWindowParts.AboveSquadBar(player, DebugSpawnLayout.WindowWidth, DebugSpawnLayout.WindowHeight, MinHeight);
        screens.Open(DebugSpawnLayout.Screen);
        screens.SetOffset(DebugSpawnLayout.Screen, Vector2.Zero);
    }

    /// <summary>
    /// Every frame before the interface is arranged: runs a search once its box has been quiet for <see cref="SearchDelay"/> seconds.
    /// </summary>
    internal void Sync()
    {
        if (!Shown) return;

        if (_search.Settle()) RebuildRecords();
        if (_factionSearch.Settle()) RebuildFactions();
    }

    #endregion

    #region Lists

    /// <summary>
    /// The records list: the picked kind's records whose name holds the search (any case), by name.
    /// </summary>
    void RebuildRecords()
    {
        if (Data is not { } data)
        {
            _records = [];
            return;
        }

        string query = _search.Settled;
        _records =
        [
            .. data.Db.Records.Values
                .Where(r => IsOfKind(r.Type) && r.Name.Length > 0 && r.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
                .OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(r => r.StringId, StringComparer.Ordinal)
                .Select(r => new UiListItem(r.StringId, r.Name)),
        ];
    }

    /// <summary>
    /// Whether a record of <paramref name="type"/> is of the picked kind.
    /// </summary>
    bool IsOfKind(FcsRecordType type) => _kind switch
    {
        SpawnKind.Squads => type is FcsRecordType.SquadTemplate or FcsRecordType.UniqueSquadTemplate,
        SpawnKind.Characters => type == FcsRecordType.Character,
        _ => type == FcsRecordType.AnimalCharacter,
    };

    /// <summary>
    /// The factions list: <see cref="SpecialFactions"/>, then <see cref="FactionRows"/>.
    /// </summary>
    void RebuildFactions()
    {
        if (Data is not { Relations: var relations })
        {
            _factions = [.. SpecialFactions];
            return;
        }

        _factions = [.. SpecialFactions, .. FactionRows(relations, _factionSearch.Settled, player.FactionName)];
    }

    /// <summary>
    /// Every named faction (including <c>not real</c> ones such as Second Empire, Skeleton Legion and Wildlife; only the generation template is
    /// left out) whose name holds <paramref name="query"/>, by name. A faction is named by <paramref name="name"/> (the player's as renamed),
    /// else by its data.
    /// </summary>
    internal static IEnumerable<UiListItem> FactionRows(FactionRelations relations, string query, Func<int, string?>? name) =>
        relations.Factions
            .Select((f, i) => (f.Id, Name: name?.Invoke(i) ?? f.Name))
            .Where(f => f.Id != "GENERATION_TEMPLATE_FACTION"
                && f.Name.Length > 0
                && f.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(f => f.Id, StringComparer.Ordinal)
            .Select(f => new UiListItem(f.Id, f.Name));

    #endregion

    #region Bindings

    /// <summary>
    /// The window's bindings: its place and size, the searches, the four columns, the count and the spawn button, and the status and help lines.
    /// </summary>
    internal void Bind(UiBindings b)
    {
        b.TemplateScale = player.UiScale;
        b.WindowPosition = _origin;
        b.Positions[DebugSpawnLayout.Root] = new(0, 0, _size.X, _size.Y);
        b.Text[DebugSpawnLayout.SearchLabel] = "Search by name";
        b.Text[DebugSpawnLayout.FactionSearchLabel] = "Search factions";
        b.Text[DebugSpawnLayout.StatusText] = _status;
        b.Text[DebugSpawnLayout.HelpText] = "Spawns at the middle of the screen. Squads: the count is the number of squads, each run by its own AI. "
            + "Characters and animals: one squad of that many, standing idle.";

        BindClear(b);
        BindLists(b);
        b.Text[DebugSpawnLayout.DetailText] = _record is { } id && Data is { } data && data.Db.Find(id) is { } record ? Detail(data, record) : "";
        BindCount(b);
    }

    /// <summary>
    /// The clear button: it empties the record search, and is only there to press while the box holds something.
    /// </summary>
    void BindClear(UiBindings b)
    {
        b.Text[DebugSpawnLayout.ClearButton] = "CLEAR";
        if (player.FaithfulScreens.GetText(DebugSpawnLayout.Screen, DebugSpawnLayout.SearchBox).Length == 0)
        {
            b.Disabled.Add(DebugSpawnLayout.ClearButton);
            return;
        }

        b.Disabled.Remove(DebugSpawnLayout.ClearButton);
        b.Actions[DebugSpawnLayout.ClearButton] = DebugSpawnLayout.ClearAction;
    }

    /// <summary>
    /// The headings, the three lists with their picks, and the records list's text while it is empty.
    /// </summary>
    void BindLists(UiBindings b)
    {
        b.Text[DebugSpawnLayout.KindsHead] = "KIND";
        b.Text[DebugSpawnLayout.RecordsHead] = KindCaptions[(int)_kind].ToUpperInvariant();
        b.Text[DebugSpawnLayout.DetailHead] = "DETAILS";
        b.Text[DebugSpawnLayout.FactionsHead] = "FACTION";
        b.Lists[DebugSpawnLayout.KindsList] = [.. KindCaptions.Select(KindRow)];
        b.SelectedItems[DebugSpawnLayout.KindsList] = (int)_kind;
        b.Lists[DebugSpawnLayout.RecordsList] = _records;
        b.SelectedItems[DebugSpawnLayout.RecordsList] = _records.FindIndex(r => r.Id == _record);
        b.Lists[DebugSpawnLayout.FactionsList] = _factions;
        b.SelectedItems[DebugSpawnLayout.FactionsList] = _factions.FindIndex(f => f.Id == _faction);
        if (_records.Count > 0)
        {
            b.Hidden.Add(DebugSpawnLayout.RecordsEmpty);
            return;
        }

        b.Text[DebugSpawnLayout.RecordsEmpty] = "Nothing found";
    }

    /// <summary>
    /// The kinds list's row of kind number <paramref name="i"/>.
    /// </summary>
    static UiListItem KindRow(string caption, int i) => new(i.ToString(CultureInfo.InvariantCulture), caption);

    /// <summary>
    /// The count's label and steps (each only while it can step), and the spawn button (only with a record picked).
    /// </summary>
    void BindCount(UiBindings b)
    {
        b.Text[DebugSpawnLayout.CountLabel] = "Count";
        b.Text[DebugSpawnLayout.LessButton] = "-";
        b.Text[DebugSpawnLayout.MoreButton] = "+";
        b.Text[DebugSpawnLayout.SpawnButton] = "SPAWN";
        Enable(b, DebugSpawnLayout.LessButton, DebugSpawnLayout.LessAction, _count > 1);
        Enable(b, DebugSpawnLayout.MoreButton, DebugSpawnLayout.MoreAction, _count < DebugSpawnSquad.MaxCount);
        Enable(b, DebugSpawnLayout.SpawnButton, DebugSpawnLayout.SpawnAction, _record is not null);
    }

    /// <summary>
    /// Button <paramref name="name"/> raises <paramref name="action"/> when <paramref name="on"/>, else it is disabled.
    /// </summary>
    static void Enable(UiBindings b, string name, string action, bool on)
    {
        if (!on)
        {
            b.Disabled.Add(name);
            return;
        }

        b.Disabled.Remove(name);
        b.Actions[name] = action;
    }

    #endregion

    #region Details

    /// <summary>
    /// The most member list lines the details show (the room under the portraits); the rest are counted on one more line.
    /// </summary>
    const int MaxLinkLines = 7;

    /// <summary>
    /// What <paramref name="record"/> is made of, a line each: its faction, and for a squad template its leader and member lists with their counts.
    /// </summary>
    static string Detail(PopulationData data, GameRecord record)
    {
        var text = new StringBuilder();
        if (!SquadFactory.IsTemplate(record))
        {
            text.AppendLine(FactionLine(data.Db, FirstReference(record, "faction")));
            text.AppendLine("Race: " + (FirstReference(record, "race") is { } race ? Named(data.Db, race) : "rolled from its faction"));
            return text.ToString();
        }

        var template = SquadTemplate.From(record);
        text.AppendLine(FactionLine(data.Db, template.Faction));
        if (template.Leader is { } leader) text.AppendLine("Leader: " + Named(data.Db, leader.Id));
        if (template.ChooseFrom.Count > 0) text.AppendLine(RandomPicks(data.Db, template));
        List<string> lines =
        [
            .. LinkLines(data.Db, "Squad", template.Squad),
            .. LinkLines(data.Db, "Squad 2", template.Squad2),
            .. LinkLines(data.Db, "Animals", template.Animals),
            .. LinkLines(data.Db, "Animals 2", template.Animals2),
        ];
        foreach (string line in lines.Take(MaxLinkLines)) text.AppendLine(line);
        if (lines.Count > MaxLinkLines) text.AppendLine(FormattableString.Invariant($"... and {lines.Count - MaxLinkLines} more"));
        return text.ToString();
    }

    /// <summary>
    /// The faction line: the record's own faction <paramref name="id"/>, or for none what Own faction spawns into.
    /// </summary>
    static string FactionLine(GameDatabase db, string? id) =>
        "Faction: " + (id is null ? "none listed (Own faction: the first one hostile to you)" : Named(db, id));

    /// <summary>
    /// The id of the first record <paramref name="record"/>'s list <paramref name="list"/> references; null for none.
    /// </summary>
    static string? FirstReference(GameRecord record, string list) =>
        record.GetReferences(list)
            .Select(r => r.TargetStringId)
            .FirstOrDefault();

    /// <summary>
    /// The template's random picks: how many, and from which records.
    /// </summary>
    static string RandomPicks(GameDatabase db, SquadTemplate template)
    {
        string count = Range(template.NumRandomChars, template.NumRandomCharsMax);
        var names = template.ChooseFrom
            .Select(c => Named(db, c.Id))
            .Distinct();
        return $"Random {count} of: {string.Join(", ", names)}";
    }

    /// <summary>
    /// A line per member list entry under <paramref name="title"/>: the record's name and how many it makes (v0, or v0 to v1 as the squad factory
    /// reads them, before the squad size multiplier).
    /// </summary>
    static IEnumerable<string> LinkLines(GameDatabase db, string title, IReadOnlyList<RecordLink> links)
    {
        foreach (var link in links)
        {
            string count = link.V1 != 0 && link.V1 != 100 && link.V1 > link.V0 ? Range(link.V0, link.V1) : Range(link.V0, link.V0);
            yield return $"{title}: {Named(db, link.Id)} x{count}";
        }
    }

    /// <summary>
    /// "n", or "n-m" for a range.
    /// </summary>
    static string Range(int from, int to) =>
        to > from ? FormattableString.Invariant($"{from}-{to}") : from.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// The name of the record <paramref name="id"/>, or its id when it has none.
    /// </summary>
    static string Named(GameDatabase db, string id) => db.Find(id)?.Name is { Length: > 0 } name ? name : id;

    #endregion

    #region Portraits

    /// <summary>
    /// The most portraits the details show.
    /// </summary>
    const int MaxPortraits = 8;

    /// <summary>
    /// The room between two portraits in layout pixels.
    /// </summary>
    const float PortraitGap = 4;

    /// <summary>
    /// What the window draws over its widgets: the picked record's portraits in the details column's portrait box, as large as they fit
    /// (<see cref="RecordPortraits"/>: each appears once its look is made).
    /// </summary>
    internal void AddContent(List<UiControl> controls)
    {
        if (_record is not { } id || Data is not { } data) return;
        if (controls.LastOrDefault(c => c.Name == DebugSpawnLayout.PortraitArea) is not { } area) return;

        var records = PortraitRecords(data.Db, id);
        if (records.Count == 0) return;

        var (columns, size) = PortraitGrid(area.Bounds, records.Count);
        float gap = PortraitGap * player.UiScale;
        for (int i = 0; i < records.Count; i++)
        {
            var at = new UiRect(area.Bounds.X + i % columns * size, area.Bounds.Y + i / columns * size, size - gap, size - gap);
            var image = new Dictionary<string, string> { [RecordPortraits.Property] = records[i] };
            controls.Add(new($"spawn-portrait-{i}", "ImageBox", at, "", "", "", true, image, Vector4.Zero, Pickable: false));
        }
    }

    /// <summary>
    /// The characters and animals <paramref name="id"/> makes, once each, at most <see cref="MaxPortraits"/>: itself for a character or animal; a
    /// squad template's leader, its squad and squad 2 lists, its random picks, then its animals.
    /// </summary>
    static List<string> PortraitRecords(GameDatabase db, string id)
    {
        if (db.Find(id) is not { } record) return [];
        if (IsCharacter(record.Type)) return [id];
        if (!SquadFactory.IsTemplate(record)) return [];

        var template = SquadTemplate.From(record);
        IEnumerable<RecordLink> links =
        [
            .. template.Leader is { } leader ? [leader] : Array.Empty<RecordLink>(),
            .. template.Squad,
            .. template.Squad2,
            .. template.ChooseFrom,
            .. template.Animals,
            .. template.Animals2,
        ];
        return
        [
            .. links
                .Select(l => l.Id)
                .Distinct(StringComparer.Ordinal)
                .Where(r => db.Find(r) is { } found && IsCharacter(found.Type))
                .Take(MaxPortraits),
        ];
    }

    /// <summary>
    /// Whether a record of <paramref name="type"/> has a portrait: a CHARACTER or ANIMAL_CHARACTER.
    /// </summary>
    static bool IsCharacter(FcsRecordType type) => type is FcsRecordType.Character or FcsRecordType.AnimalCharacter;

    /// <summary>
    /// The columns and the cell size (pixels) that fit <paramref name="count"/> square portraits into <paramref name="area"/> as large as they go.
    /// </summary>
    static (int Columns, float Size) PortraitGrid(UiRect area, int count)
    {
        var best = (Columns: 1, Size: 0f);
        for (int columns = 1; columns <= count; columns++)
        {
            int rows = (count + columns - 1) / columns;
            float size = Math.Min(area.Width / columns, area.Height / rows);
            if (size > best.Size) best = (columns, size);
        }

        return best;
    }

    #endregion

    #region Events

    /// <summary>
    /// A widget's event: a search typed in (it runs once quiet), a list picked, the count typed or stepped, the spawn button.
    /// </summary>
    internal void Action(MyGuiEvent e)
    {
        switch (e.Widget, e.Action)
        {
            case (DebugSpawnLayout.SearchBox, "text"):
                _search.Type(e.Text);
                break;
            case (DebugSpawnLayout.FactionSearchBox, "text"):
                _factionSearch.Type(e.Text);
                break;
            case (DebugSpawnLayout.ClearButton, DebugSpawnLayout.ClearAction):
                ClearSearch();
                break;
            case (DebugSpawnLayout.KindsList, "select"):
                PickKind(e.Text);
                break;
            case (DebugSpawnLayout.RecordsList, "select"):
                _record = e.Text;
                break;
            case (DebugSpawnLayout.FactionsList, "select"):
                _faction = e.Text;
                break;
            default:
                CountAction(e);
                break;
        }
    }

    /// <summary>
    /// The count's events: typed in its box, stepped by its buttons; and the spawn button.
    /// </summary>
    void CountAction(MyGuiEvent e)
    {
        switch (e.Widget, e.Action)
        {
            case (DebugSpawnLayout.CountBox, "text"):
                if (int.TryParse(e.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int typed))
                    _count = Math.Clamp(typed, 1, DebugSpawnSquad.MaxCount);
                break;
            case (DebugSpawnLayout.LessButton, DebugSpawnLayout.LessAction):
                StepCount(-1);
                break;
            case (DebugSpawnLayout.MoreButton, DebugSpawnLayout.MoreAction):
                StepCount(1);
                break;
            case (DebugSpawnLayout.SpawnButton, DebugSpawnLayout.SpawnAction):
                Spawn();
                break;
        }
    }

    /// <summary>
    /// Empties the record search: the whole kind comes back at once.
    /// </summary>
    void ClearSearch()
    {
        player.FaithfulScreens.SetText(DebugSpawnLayout.Screen, DebugSpawnLayout.SearchBox, "");
        _search.Clear();
        RebuildRecords();
    }

    /// <summary>
    /// Picks the kind <paramref name="id"/> of the kinds list: its records fill the records list, nothing picked.
    /// </summary>
    void PickKind(string id)
    {
        if (!int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out int kind) || kind >= KindCaptions.Length) return;

        (_kind, _record) = ((SpawnKind)kind, null);
        RebuildRecords();
    }

    /// <summary>
    /// Moves the count by <paramref name="step"/>, kept to 1 to <see cref="DebugSpawnSquad.MaxCount"/>, and shows it in its box.
    /// </summary>
    void StepCount(int step)
    {
        _count = Math.Clamp(_count + step, 1, DebugSpawnSquad.MaxCount);
        ShowCount();
    }

    /// <summary>
    /// Writes the count into its box.
    /// </summary>
    void ShowCount() =>
        player.FaithfulScreens.SetText(DebugSpawnLayout.Screen, DebugSpawnLayout.CountBox, _count.ToString(CultureInfo.InvariantCulture));

    #endregion

    #region Spawning

    /// <summary>
    /// Spawns the picked record <see cref="_count"/> times in the picked faction at the camera's target (<see cref="DebugSpawnSquad"/>; aggro for
    /// the hostile row) and says so in the status line; refused without the right to cheat.
    /// </summary>
    void Spawn()
    {
        if (_record is not { } id || Data is not { } data) return;

        var session = player.Session;
        if (!session.MayCheat)
        {
            _status = "Spawning needs the server's admin rights";
            return;
        }

        var here = session.Camera.Current.Target;
        string? faction = _faction == OwnFaction ? null : _faction;
        session.Enqueue(new DebugSpawnSquad(id, new Vector2(here.X, here.Z), faction, _count)
        {
            Tick = session.CommandTick,
            Aggro = _faction == DebugSpawn.HostileFaction,
        });
        DebugWindowParts.ApplyWhilePaused(session);

        string into = _factions.FirstOrDefault(f => f.Id == _faction)?.Caption ?? _faction;
        _status = FormattableString.Invariant($"Spawned {_count} x {Named(data.Db, id)} into {into} at {here.X:0}, {here.Z:0}");
    }

    #endregion
}
