using System.Diagnostics;
using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Game.Rendering.Characters;
using Meitou.Simulation;
using Meitou.Simulation.Editing;

namespace Meitou.Game.Editor;

/// <summary>
/// The looks the character editor shows on the characters in the world (<see cref="CharacterEditorPanel"/>): each draft's look, built when the
/// draft changes and shown once the renderer has prepared it, the glide from the look it replaced, and the looks the next click can make prepared
/// ahead.
/// </summary>
sealed class EditorPreviews(CharacterEditorPanel panel)
{
    /// <summary>
    /// What the editor shows of a character: the draft version, clothes and shapes toggles, live bulge list it was made for, the look on screen, the
    /// one being prepared, and the look the shown one replaced since when (the glide).
    /// </summary>
    internal sealed record Preview(int Version, bool Clothes, bool ShowModShapes, IReadOnlyList<LookBulge> OwnBulges, CharacterAppearance? Shown,
        CharacterAppearance? Pending, CharacterAppearance? From = null, double Started = 0);

    /// <summary>
    /// Each character's preview while the editor has a draft of it.
    /// </summary>
    readonly Dictionary<CharacterId, Preview> _previews = [];

    /// <summary>
    /// What the catalogue of looks prepared ahead was made for: (character, race, gender, clothes).
    /// </summary>
    (CharacterId Id, string Race, bool Female, bool Clothes)? _catalogued;

    /// <summary>
    /// How long the character glides from one look to the next: about the time between two looks while a slider is dragged, so the movement is
    /// continuous.
    /// </summary>
    const double BlendSeconds = 0.12;

    /// <summary>
    /// Builds a preview look from a record id, a loadout and the character's shave (the world's appearance source; the host sets it).
    /// </summary>
    public Func<string, Loadout, bool, CharacterAppearance?>? PreviewSource { get; set; }

    /// <summary>
    /// Has the renderer prepare the look being prepared at once, ahead of its ordinary queue (the host sets it).
    /// </summary>
    public Action<CharacterAppearance>? PreviewFetch { get; set; }

    /// <summary>
    /// Has the renderer prepare a look's meshes ahead without building it, urgently or on its ordinary queue (the host sets it): the looks the next
    /// click can make.
    /// </summary>
    public Action<CharacterAppearance, bool>? PreviewWarm { get; set; }

    /// <summary>
    /// The selected character and settings whose next clicks have been prepared.
    /// </summary>
    (CharacterId Id, int Seed, string Race, bool Female, bool Clothes)? _anticipated;

    /// <summary>
    /// Picker looks still to prepare for the selected character.
    /// </summary>
    IEnumerator<FcsRecord>? _catalogue;

    /// <summary>
    /// Whether the renderer has prepared a look (the host sets it); a preview is shown only once it is.
    /// </summary>
    public Func<CharacterAppearance, bool>? PreviewReady { get; set; }

    /// <summary>
    /// The clock the previews are rebuilt and glide by.
    /// </summary>
    readonly Stopwatch _previewClock = Stopwatch.StartNew();

    /// <summary>
    /// When the last preview look was built.
    /// </summary>
    double _lastPreviewBuild = double.NegativeInfinity;

    /// <summary>
    /// The look to draw for a character while the editor has a draft of it (null: its own). A changed draft gets a new look (at most every 0.12 s
    /// while a slider is dragged); the last ready one stays on screen until the renderer has prepared the new one (<see cref="PreviewReady"/>), so
    /// the character never blinks out.
    /// </summary>
    public CharacterAppearance? EditorPreview(CharacterId id, CharacterAppearance? own)
    {
        if (!panel.EditorOpen || panel.Editor is not { } session || own is null)
            return null;

        bool showShapes = session.ShowModShapes;
        if (!session.Drafts.TryGetValue(id, out var draft)) return AnimalPreview(session, id, own);
        if (own.Loadout is not { } loadout || PreviewSource is null) return null;

        bool clothes = session.Clothes;
        if (draft.Version == 0 && clothes && (showShapes || !own.HasHideableBulges))
        {
            _previews.Remove(id);
            return null;
        }

        var entry = _previews.TryGetValue(id, out var found) ? found : new Preview(-1, true, true, own.Bulges, own, null);
        double now = _previewClock.Elapsed.TotalSeconds;

        if (entry.Pending is { } pending && (PreviewReady?.Invoke(pending) ?? true))
            entry = entry with { Shown = pending, Pending = null, From = entry.Shown ?? own, Started = now };

        if ((entry.Version != draft.Version || entry.Clothes != clothes || entry.ShowModShapes != showShapes
            || !ReferenceEquals(entry.OwnBulges, own.Bulges)) && now - _lastPreviewBuild >= 0.12)
        {
            _lastPreviewBuild = now;

            if (BuildLook(loadout, draft.Record, own, clothes) is { } look)
                entry = entry with { Pending = look.WithSimulationBulgesFrom(own, hideHideable: !showShapes) };

            entry = entry with { Version = draft.Version, Clothes = clothes, ShowModShapes = showShapes, OwnBulges = own.Bulges };
        }

        _previews[id] = entry;
        if (entry.Pending is { } waiting && !ReferenceEquals(waiting, found?.Pending)) PreviewFetch?.Invoke(waiting);

        // Seated characters also get previews each frame. Only the selected draft can receive the next click.
        if (session.Current == id) Anticipate(session, draft, loadout, own);

        return entry.Shown ?? own;
    }

    /// <summary>
    /// Animals have no draft, but their hideable shapes follow the editor toggle.
    /// </summary>
    CharacterAppearance? AnimalPreview(CharacterEditorPanel.EditorSession session, CharacterId id, CharacterAppearance own)
    {
        if (session.ShowModShapes || !own.HasHideableBulges || !session.Animals.Contains(id))
        {
            _previews.Remove(id);
            return null;
        }

        var entry = _previews.TryGetValue(id, out var found) ? found : new Preview(-1, true, true, own.Bulges, own, null);
        if (entry.ShowModShapes || !ReferenceEquals(entry.OwnBulges, own.Bulges))
        {
            entry = entry with
            {
                ShowModShapes = false,
                OwnBulges = own.Bulges,
                Shown = own.WithoutHideableBulges(),
                Pending = null,
                From = entry.Shown ?? own,
                Started = _previewClock.Elapsed.TotalSeconds,
            };
            _previews[id] = entry;
        }

        return entry.Shown ?? own;
    }

    /// <summary>
    /// Builds a preview or a look to prepare ahead with the same clothing visibility.
    /// </summary>
    CharacterAppearance? BuildLook(Loadout loadout, FcsRecord record, CharacterAppearance own, bool clothes)
    {
        if (PreviewSource is null || panel.EditorData is not { } data) return null;
        if (Simulation.Saving.SavedKit.Wear(loadout, record, data.Db) is not { } worn) return null;

        if (!clothes)
        {
            worn.Clothing.Clear();
            worn.Backpack = null;
        }

        return PreviewSource(own.Character?.StringId ?? "", worn, own.Shaved);
    }

    /// <summary>
    /// Prioritises the next seeded choices. Prepares one ordinary picker look per frame even for races with hundreds of hairstyles.
    /// </summary>
    void Anticipate(CharacterEditorPanel.EditorSession session, CharacterDraft draft, Loadout loadout, CharacterAppearance own)
    {
        if (PreviewWarm is null || PreviewSource is null || panel.EditorData is not { } data) return;

        var key = (session.Current, session.Seed, draft.Race.StringId, draft.Female, session.Clothes);
        if (_anticipated != key)
        {
            _anticipated = key;

            foreach (var record in NextLooks(session, draft, data.Db))
            {
                if (BuildLook(loadout, record, own, session.Clothes) is { } look) PreviewWarm(look, true);
            }
        }

        var catalogueKey = (session.Current, draft.Race.StringId, draft.Female, session.Clothes);
        if (_catalogued != catalogueKey)
        {
            _catalogued = catalogueKey;
            _catalogue?.Dispose();
            _catalogue = draft.OptionLooks().GetEnumerator();
        }

        if (_catalogue is null) return;
        if (!_catalogue.MoveNext())
        {
            _catalogue.Dispose();
            _catalogue = null;
            return;
        }

        if (BuildLook(loadout, _catalogue.Current, own, session.Clothes) is { } option) PreviewWarm(option, false);
    }

    /// <summary>
    /// The next RANDOMISE ALL roll and, when race and sex may change, the other gender and neighbouring races and subraces.
    /// </summary>
    IEnumerable<FcsRecord> NextLooks(CharacterEditorPanel.EditorSession session, CharacterDraft draft, GameDatabase db)
    {
        yield return draft.RandomisedLook(session.Seed);
        if (!session.CanChangeRaceAndSex) yield break;

        if (!draft.Race.GetBool("single gender")) yield return draft.SwitchedLook(draft.Race, !draft.Female, session.Seed);

        var groups = panel.EditorRaces(db);
        var (g, r) = CharacterEditorPanel.RaceSlotOf(session, groups, draft.Race);
        if (g < 0) yield break;

        var races = groups[g].Races;
        var neighbours = new[] { races[(r + 1) % races.Count], races[(r + races.Count - 1) % races.Count],
            groups[(g + 1) % groups.Count].Races[0], groups[(g + groups.Count - 1) % groups.Count].Races[0] };

        foreach (var race in neighbours.DistinctBy(x => x.StringId))
        {
            if (race.StringId == draft.Race.StringId) continue;

            yield return draft.SwitchedLook(race, draft.Female && !race.GetBool("single gender"), session.Seed);
        }
    }

    /// <summary>
    /// The preview look being prepared for a character (the host lists it hidden, so the renderer builds it), or null.
    /// </summary>
    public CharacterAppearance? EditorPending(CharacterId id) => panel.EditorOpen && _previews.TryGetValue(id, out var entry) ? entry.Pending : null;

    /// <summary>
    /// The look the character's shown one has just replaced and how far the glide to the shown one is (0..1), or null once it has arrived (the
    /// renderer mixes the two).
    /// </summary>
    public (CharacterAppearance From, float Blend)? EditorBlend(CharacterId id)
    {
        if (!panel.EditorOpen || !_previews.TryGetValue(id, out var entry) || entry.From is not { } from) return null;
        double t = (_previewClock.Elapsed.TotalSeconds - entry.Started) / BlendSeconds;
        return t >= 1 ? null : (from, (float)Math.Max(t, 0));
    }

    /// <summary>
    /// Forgets every preview (the editor opens or closes, or the game leaves the world).
    /// </summary>
    internal void Clear()
    {
        _previews.Clear();
        _anticipated = null;
        _catalogued = null;
        _catalogue?.Dispose();
        _catalogue = null;
        _lastPreviewBuild = double.NegativeInfinity;

        ClearGridPreviews();
    }

    #region Grid picker portraits

    /// <summary>
    /// Draw key bit marking Character Editor Grid Picker preview instances (distinct from live characters and <c>RecordPortraitLooks</c>).
    /// </summary>
    const long GridKeyBit = 1L << 51;

    /// <summary>
    /// Maximum portrait atlas cells reserved for Grid Picker previews (atlas cells <c>32..62</c>, keeping the last cell for crafting previews).
    /// </summary>
    const int GridCellStart = CharacterRenderer.LivePortraitCells;

    /// <summary>
    /// Number of atlas cells available for Grid Picker previews.
    /// </summary>
    const int GridCellCount = CharacterRenderer.CraftPreviewCell - GridCellStart;

    /// <summary>
    /// Vertical camera target offset (model units) for beard picker portraits so the jaw and full beard sit comfortably in frame.
    /// </summary>
    const float BeardPortraitVerticalOffset = -0.65f;

    /// <summary>
    /// One visible Grid Picker portrait preview scheduled for <see cref="CharacterRenderer"/> this frame.
    /// </summary>
    internal readonly record struct GridPreviewSlot(long Key, int Cell, CharacterAppearance Look, uint Serial, float VerticalOffset = 0f);

    /// <summary>
    /// Cached look and atlas cell assignment for one Grid Picker option.
    /// </summary>
    sealed record GridCacheEntry(long Key, int Cell, uint Serial, CharacterAppearance Look, long LastUsedFrame);

    /// <summary>
    /// Visible Grid Picker portrait previews requested during the latest UI draw frame.
    /// </summary>
    internal List<GridPreviewSlot> GridPreviewSlots { get; } = [];

    /// <summary>
    /// Cached Grid Picker looks keyed by <c>(RaceId, Female, KindTag, OptionIndex, HairColourHash)</c> where <c>KindTag &lt; 0</c> marks race/subrace
    /// previews.
    /// </summary>
    readonly Dictionary<(string Race, bool Female, int KindTag, int Index, int ColourHash), GridCacheEntry> _gridCache = [];

    /// <summary>
    /// Monotonic frame counter used for LRU eviction across the 32 atlas cells.
    /// </summary>
    long _gridFrame;

    /// <summary>
    /// Next sequential draw key id for new Grid Picker preview instances.
    /// </summary>
    uint _gridKeySeq = 1;

    /// <summary>
    /// Begins a new UI frame of Grid Picker preview requests.
    /// </summary>
    internal void BeginGridPreviewFrame()
    {
        GridPreviewSlots.Clear();
        _gridFrame++;
    }

    /// <summary>
    /// Clears all cached Grid Picker portrait previews.
    /// </summary>
    internal void ClearGridPreviews()
    {
        GridPreviewSlots.Clear();
        _gridCache.Clear();
    }

    /// <summary>
    /// Requests a live 3D portrait atlas cell for option <paramref name="optionIndex"/> of <paramref name="kind"/> on <paramref name="draft"/>;
    /// returns the assigned atlas cell (<c>&gt;= 32</c>) once its meshes are ready, or <c>-1</c> while warming.
    /// </summary>
    internal int RequestGridPreview(CharacterId id, CharacterDraft draft, EditorControlKind kind, int optionIndex, CharacterAppearance? own)
    {
        if (own?.Loadout is not { } loadout || PreviewSource is null || panel.EditorData is null) return -1;

        int colourHash = HashCode.Combine(
            (int)MathF.Round(draft.Record.Floats.GetValueOrDefault("Hair Colour")),
            (int)MathF.Round(draft.Record.Floats.GetValueOrDefault("Hair Saturation")),
            (int)MathF.Round(draft.Record.Floats.GetValueOrDefault("Hair Brightness")));
        var cacheKey = (draft.Race.StringId, draft.Female, (int)kind, optionIndex, colourHash);

        if (!_gridCache.TryGetValue(cacheKey, out var entry))
        {
            var optRecord = draft.WithOption(kind, optionIndex);
            if (BuildLook(loadout, optRecord, own, clothes: false) is not { } look) return -1;

            int cell = AllocateGridCell();
            long drawKey = GridKeyBit | _gridKeySeq++;
            entry = new GridCacheEntry(drawKey, cell, Serial: 0u, look, _gridFrame);
            _gridCache[cacheKey] = entry;
            PreviewWarm?.Invoke(look, true);
        }
        else
        {
            entry = entry with { LastUsedFrame = _gridFrame };
            _gridCache[cacheKey] = entry;
        }

        float verticalOffset = kind == EditorControlKind.Beard ? BeardPortraitVerticalOffset : 0f;
        GridPreviewSlots.Add(new GridPreviewSlot(entry.Key, entry.Cell, entry.Look, entry.Serial, verticalOffset));
        return (PreviewReady?.Invoke(entry.Look) ?? true) ? entry.Cell : -1;
    }

    /// <summary>
    /// Requests a live 3D portrait atlas cell for <paramref name="race"/> in the Race or Subrace Grid Picker; returns the assigned atlas cell
    /// (<c>&gt;= 32</c>) once its meshes are ready, or <c>-1</c> while warming.
    /// </summary>
    internal int RequestRaceGridPreview(CharacterDraft draft, Data.GameRecord race, CharacterAppearance? own)
    {
        if (own?.Loadout is not { } loadout || PreviewSource is null || panel.EditorData is null) return -1;

        bool female = draft.Female && !race.GetBool("single gender");
        var cacheKey = (race.StringId, female, -1, 0, 0);

        if (!_gridCache.TryGetValue(cacheKey, out var entry))
        {
            var switched = draft.SwitchedLook(race, female, seed: 0);
            if (BuildLook(loadout, switched, own, clothes: false) is not { } look) return -1;

            int cell = AllocateGridCell();
            long drawKey = GridKeyBit | _gridKeySeq++;
            entry = new GridCacheEntry(drawKey, cell, Serial: 0u, look, _gridFrame);
            _gridCache[cacheKey] = entry;
            PreviewWarm?.Invoke(look, true);
        }
        else
        {
            entry = entry with { LastUsedFrame = _gridFrame };
            _gridCache[cacheKey] = entry;
        }

        GridPreviewSlots.Add(new GridPreviewSlot(entry.Key, entry.Cell, entry.Look, entry.Serial));
        return (PreviewReady?.Invoke(entry.Look) ?? true) ? entry.Cell : -1;
    }

    /// <summary>
    /// Allocates a free portrait atlas cell in <c>[GridCellStart .. GridCellStart + GridCellCount)</c>, evicting the least-recently-used entry
    /// when all 32 cells are occupied.
    /// </summary>
    int AllocateGridCell()
    {
        var used = new HashSet<int>();
        foreach (var e in _gridCache.Values) used.Add(e.Cell);
        for (int c = GridCellStart; c < GridCellStart + GridCellCount; c++)
            if (!used.Contains(c)) return c;

        // Evict least-recently-used entry.
        (string, bool, int, int, int)? oldestKey = null;
        long oldestFrame = long.MaxValue;
        int reclaimedCell = GridCellStart;
        foreach (var (k, v) in _gridCache)
        {
            if (v.LastUsedFrame < oldestFrame)
            {
                oldestFrame = v.LastUsedFrame;
                oldestKey = k;
                reclaimedCell = v.Cell;
            }
        }

        if (oldestKey is { } doomed) _gridCache.Remove(doomed);
        return reclaimedCell;
    }

    #endregion
}
