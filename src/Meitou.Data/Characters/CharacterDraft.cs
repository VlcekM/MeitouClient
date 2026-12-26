using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;

namespace Meitou.Data.Characters;

/// <summary>
/// The tabs of the character editor (<c>Kenshi_CharacterEditor</c>: BODY, FACE, HAIR).
/// </summary>
public enum EditorTab
{
    /// <summary>
    /// The BODY tab.
    /// </summary>
    Body,
    /// <summary>
    /// The FACE tab.
    /// </summary>
    Face,
    /// <summary>
    /// The HAIR tab.
    /// </summary>
    Hair
}

/// <summary>
/// What an editor control edits (docs/characters.md "Character editor").
/// </summary>
public enum EditorControlKind
{
    /// <summary>
    /// A body-file slider of the same name (<see cref="AppearanceRange"/> without a target).
    /// </summary>
    Slider,
    /// <summary>
    /// A face slider driving pose weights: value × 0.01 into the target, a negative value × −0.01 into the opposite target.
    /// </summary>
    Pose,
    /// <summary>
    /// A colour slider (<see cref="AppearanceColourRange"/>), stored as the blended RGB.
    /// </summary>
    Colour,
    /// <summary>
    /// <c>Hair Colour</c>: the hair hue (HSB × 100).
    /// </summary>
    HairHue,
    /// <summary>
    /// <c>Hair Saturation</c> (HSB × 100).
    /// </summary>
    HairSaturation,
    /// <summary>
    /// <c>Hair Brightness</c> (HSB × 100).
    /// </summary>
    HairBrightness,
    /// <summary>
    /// A picker of the HEAD (<c>head</c>).
    /// </summary>
    Head,
    /// <summary>
    /// A picker of the hair ATTACHMENT (<c>hair style</c>).
    /// </summary>
    HairStyle,
    /// <summary>
    /// A picker of the beard ATTACHMENT (<c>beard</c>).
    /// </summary>
    Beard,
    /// <summary>
    /// <c>idle stance</c>: a slider over <see cref="CharacterDraft.IdleStances"/>, 1-based.
    /// </summary>
    IdleStance,
    /// <summary>
    /// A code mod's slider (<see cref="LookRow"/>), a whole number under its key.
    /// </summary>
    ModSlider,
    /// <summary>
    /// A code mod's list of choices, the choice's index under its key.
    /// </summary>
    ModChoice,
    /// <summary>
    /// A code mod's colour: its hue (× 100), the first of its three sliders.
    /// </summary>
    ModHue,
    /// <summary>
    /// A code mod's colour: its saturation (× 100).
    /// </summary>
    ModSaturation,
    /// <summary>
    /// A code mod's colour: its brightness (× 100).
    /// </summary>
    ModBrightness,
    /// <summary>
    /// A code mod's list of choices kept by id (<see cref="LookRowKind.Pick"/>): the choice's id under its key; the value is its place in the list.
    /// </summary>
    ModPick,
    /// <summary>
    /// A code mod's switch: 1 (on) or 0 (off) under its key.
    /// </summary>
    ModToggle,
    /// <summary>
    /// A code mod's heading; no value.
    /// </summary>
    ModHeader,
    /// <summary>
    /// A code mod's line of text; no value.
    /// </summary>
    ModText,
    /// <summary>
    /// <c>Metal shine</c> (Meitou, a robot race's BODY tab): how much of the body is bare metal (<see cref="LookMetalShine"/>).
    /// </summary>
    MetalShine,
}

/// <summary>
/// One row of an editor tab: a slider from <see cref="Min"/> to <see cref="Max"/> or a picker (<see cref="IsPicker"/>).
/// </summary>
public sealed record EditorControl(string Label, EditorControlKind Kind, int Min, int Max, int Mid)
{
    /// <summary>
    /// For a slider or pose control: the body-file range it edits.
    /// </summary>
    public AppearanceRange? Range { get; init; }

    /// <summary>
    /// For a colour control: the colour range it edits.
    /// </summary>
    public AppearanceColourRange? Colour { get; init; }

    /// <summary>
    /// For a code mod's control: the row it edits.
    /// </summary>
    public LookRow? Row { get; init; }

    /// <summary>
    /// For a code mod's control: the mod's id, its key's prefix.
    /// </summary>
    public string? Mod { get; init; }

    /// <summary>
    /// Whether the control can be changed; false for the head list with a single head, shown greyed with its arrows inactive.
    /// </summary>
    public bool Enabled { get; init; } = true;

    /// <summary>
    /// Whether the control is a picker (head, hair style, beard or a mod's choices) rather than a slider.
    /// </summary>
    public bool IsPicker => Kind is EditorControlKind.Head or EditorControlKind.HairStyle or EditorControlKind.Beard or EditorControlKind.ModChoice
        or EditorControlKind.ModPick;

    /// <summary>
    /// Whether the control is a mod's switch (<see cref="EditorControlKind.ModToggle"/>).
    /// </summary>
    public bool IsToggle => Kind == EditorControlKind.ModToggle;

    /// <summary>
    /// Whether the control only shows its caption: a mod's heading or line of text, with no value to change.
    /// </summary>
    public bool ShowsOnly => Kind is EditorControlKind.ModHeader or EditorControlKind.ModText;

    /// <summary>
    /// Whether the control is the first of three colour sliders shown as one <c>Kenshi_MultiSlider</c> (the hair colour or a mod's colour).
    /// </summary>
    public bool StartsMultiSlider => Kind is EditorControlKind.HairHue or EditorControlKind.ModHue;
}

/// <summary>
/// The look being edited in the character editor: a copy of a CHARACTER_APPEARANCE that the controls read and write (docs/characters.md "Character
/// editor"). The copy keeps every key of the record it was made from, so writing it back keeps the original's key set. Pure data: the simulation
/// validates the result (<see cref="Sanitize"/>) when the editor confirms.
/// </summary>
public sealed class CharacterDraft
{
    #region Look

    /// <summary>
    /// The database the race, heads and hairs are found in.
    /// </summary>
    readonly GameDatabase _db;

    /// <summary>
    /// The install root body files resolve against.
    /// </summary>
    readonly string _installRoot;

    /// <summary>
    /// The appearance limits by race string id and gender, null when the race has none.
    /// </summary>
    readonly Dictionary<(string, bool), AppearanceLimits?> _limitsCache;

    /// <summary>
    /// The record as edited so far.
    /// </summary>
    public FcsRecord Record { get; private set; }

    /// <summary>
    /// The character's name, edited alongside the look.
    /// </summary>
    public string Name { get; set; }

    /// <summary>
    /// The RACE the look is for: the record's <c>race</c>, else the first RACE.
    /// </summary>
    public GameRecord Race { get; private set; }

    /// <summary>
    /// Whether the look is female (<c>sex female</c>).
    /// </summary>
    public bool Female => Record.Bools.TryGetValue("sex female", out var f) && f;

    /// <summary>
    /// The editor limits of <see cref="Race"/> and the gender; null when none.
    /// </summary>
    public AppearanceLimits? Limits { get; private set; }

    /// <summary>
    /// Counts the changes, so a preview is rebuilt only when the look changed.
    /// </summary>
    public int Version { get; private set; }

    /// <summary>
    /// True when the draft is edited in a new game's character creation, false for an edit in play; the code mods' rows are told
    /// (<see cref="LookRowContext.Creation"/>).
    /// </summary>
    public bool Creation { get; init; }

    /// <summary>
    /// A draft of a copy of <paramref name="appearance"/> named <paramref name="name"/>. When the appearance names no race the data has (a race mod
    /// no longer loaded), the draft takes <paramref name="shown"/>, the race the character is drawn with, else the data's first race.
    /// </summary>
    public CharacterDraft(GameDatabase db, string installRoot, FcsRecord appearance, string name, GameRecord? shown = null)
    {
        this._db = db;
        this._installRoot = installRoot;
        Record = Copy(appearance);
        Name = name;
        _limitsCache = [];
        var named = RaceOf(db, Record);
        Race = named ?? shown ?? db.OfType(FcsRecordType.Race).First();
        if (named is null) Record.References["race"] = [new FcsReference(Race.StringId, 0, 0, 0)];
        Limits = LimitsFor(Race, Female);
    }

    /// <summary>
    /// The signature before <c>shown</c>, kept for code mods built against it (docs/modding.md "API compatibility").
    /// </summary>
    public CharacterDraft(GameDatabase db, string installRoot, FcsRecord appearance, string name)
        : this(db, installRoot, appearance, name, null)
    {
    }

    /// <summary>
    /// A deep copy of an appearance record (keys and their order kept).
    /// </summary>
    public static FcsRecord Copy(FcsRecord source)
    {
        var copy = new FcsRecord { Type = source.Type, Id = source.Id, Name = source.Name, StringId = source.StringId, Flags = source.Flags,
                ByteSize = source.ByteSize };
        foreach (var (k, v) in source.Bools) copy.Bools[k] = v;
        foreach (var (k, v) in source.Floats) copy.Floats[k] = v;
        foreach (var (k, v) in source.Ints) copy.Ints[k] = v;
        foreach (var (k, v) in source.Vector3S) copy.Vector3S[k] = v;
        foreach (var (k, v) in source.Vector4S) copy.Vector4S[k] = v;
        foreach (var (k, v) in source.Strings) copy.Strings[k] = v;
        foreach (var (k, v) in source.Filenames) copy.Filenames[k] = v;
        foreach (var (k, v) in source.References) copy.References[k] = [.. v];
        return copy;
    }

    /// <summary>
    /// The RACE an appearance record names, or null.
    /// </summary>
    public static GameRecord? RaceOf(GameDatabase db, FcsRecord record) =>
        record.References.TryGetValue("race", out var refs) && refs.Count > 0
                && db.Find(refs[0].TargetStringId) is { Type: FcsRecordType.Race } race ? race : null;

    /// <summary>
    /// IMPORT: takes a body file's whole look, race and sex included, made valid for its race (<see cref="Sanitize"/>); the draft keeps its own
    /// record id and the code mods' values that are the character's own (<see cref="LookRowScope.Character"/>). False (nothing changes) when the
    /// file names no known race.
    /// </summary>
    public bool Import(FcsRecord appearance)
    {
        if (RaceOf(_db, appearance) is not { } race) return false;
        var taken = Sanitize(_db, _installRoot, appearance, race);
        (taken.Type, taken.Id, taken.Name, taken.StringId, taken.Flags) = (Record.Type, Record.Id, Record.Name, Record.StringId, Record.Flags);
        KeepCharacterValues(taken);
        Record = taken;
        Race = race;
        Limits = LimitsFor(race, Female);
        Version++;
        return true;
    }

    /// <summary>
    /// EXPORT: the look as a body file, laid out as the game's own exports are (type 15, one record, id 1, <c>1--INGAME</c>; docs/characters.md).
    /// </summary>
    public FcsFile Export()
    {
        var record = Copy(Record);
        (record.Id, record.StringId, record.Flags) = (1, "1--INGAME", 0);
        var file = new FcsFile { FileType = FcsFileType.V15, NextId = 1 };
        file.Records.Add(record);
        return file;
    }

    /// <summary>
    /// The race's <c>editor limits</c> config of one gender, or null (no file, unreadable, no config).
    /// </summary>
    public static AppearanceLimits? ReadLimits(GameDatabase db, string installRoot, GameRecord race, bool female)
    {
        if (race.GetPath("editor limits") is not { Length: > 0 } path) return null;
        try
        {
            return AppearanceLimits.Read(CharacterGenerator.ResolveLimits(installRoot, path), female,
                    GameConstants.FromDatabase(db).AppearanceRandomDeviation);
        }
        catch (Exception e) when (e is IOException or System.Xml.XmlException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// <see cref="ReadLimits"/> of a race and gender, read once per draft.
    /// </summary>
    AppearanceLimits? LimitsFor(GameRecord race, bool female)
    {
        if (_limitsCache.TryGetValue((race.StringId, female), out var cached)) return cached;
        return _limitsCache[(race.StringId, female)] = ReadLimits(_db, _installRoot, race, female);
    }

    #endregion

    #region Controls

    /// <summary>
    /// <see cref="IdleStances"/>, made on first use.
    /// </summary>
    IReadOnlyList<string>? _idleStances;

    /// <summary>
    /// The code mods' rows of the look as it is now, by tab, and the <see cref="Version"/> they were asked at (<see cref="ModControls"/>).
    /// </summary>
    (int Version, ILookup<EditorTab, EditorControl> Controls)? _modControls;

    /// <summary>
    /// The choices of the Idle stance slider (the original's list, <c>FUN_14007d480</c> and <c>FUN_1405bbd40</c>, <b>Observed</b>): the record names
    /// of the ANIMATIONs, in the original's list order (<see cref="GameDatabase.OfTypeInGameOrder"/>), that are <c>idle</c>, not <c>disabled</c>, of
    /// no <c>weather type</c>, not on the <c>overlay</c> layer, with no weapon in either hand and not <c>crouched</c>.
    /// </summary>
    public IReadOnlyList<string> IdleStances => _idleStances ??= [.. _db.OfTypeInGameOrder(FcsRecordType.Animation)
        .Where(a => a.GetBool("idle") && !a.GetBool("disabled") && a.GetInt("weather type") < 1 && a.GetString("layer", "") != "overlay"
            && a.GetInt("has weapon L") == 0 && a.GetInt("has weapon R") == 0 && !a.GetBool("crouched"))
        .Select(a => a.BaseName)];

    /// <summary>
    /// The controls of a tab in the original's order (<c>FUN_1405ebd50</c>): BODY the Idle stance slider, <c>Skin Tone</c> (with more than one
    /// colour), the body sliders and the other body colours; FACE the head picker, the face sliders and colours; HAIR the hair and beard pickers (no
    /// beard for women or races without beards) and the hair colour sliders, nothing for a race with neither.
    /// </summary>
    public IReadOnlyList<EditorControl> Controls(EditorTab tab)
    {
        var list = GameControls(tab);
        if (ModLooks.HasRows) list.AddRange(ModControls(tab));

        return list;
    }

    /// <summary>
    /// Whether the editor's button of a tab can be pressed (<c>FUN_1405ee0c0</c>): not HAIR's for a race without hair (a Skeleton, a hive's people),
    /// unless a code mod has rows there.
    /// </summary>
    public bool HasTab(EditorTab tab) => tab != EditorTab.Hair || Controls(tab).Count > 0;

    /// <summary>
    /// The tab the editor shows when <paramref name="tab"/> was chosen: BODY when this look has no such tab (<see cref="HasTab"/>), as the original
    /// goes back to it on a change of race.
    /// </summary>
    public EditorTab ShownTab(EditorTab tab) => HasTab(tab) ? tab : EditorTab.Body;

    /// <summary>
    /// The game's own controls of a tab (see <see cref="Controls"/>).
    /// </summary>
    List<EditorControl> GameControls(EditorTab tab)
    {
        var list = new List<EditorControl>();
        // The Face list shows with any head and is enabled only with more than one (FUN_1405ebd50: setEnabled(count > 1)).
        int heads = tab == EditorTab.Face ? Options(EditorControlKind.Head).Count : 0;
        if (heads > 0)
            list.Add(new("Head", EditorControlKind.Head, 0, 0, 0) { Enabled = heads > 1 });
        if (tab == EditorTab.Body && IdleStances.Count > 0)
            list.Add(new("Idle stance", EditorControlKind.IdleStance, 1, IdleStances.Count, 1));
        if (tab == EditorTab.Hair)
        {
            // "Hair style", "Hair saturation" and "Hair brightness" are Meitou's texts (the game's catalog has none of them): the Meitou editor
            // shows them through Loc.Tr, so every built-in .po carries them.
            // Both rows as the Face list's: made with any choice, enabled only with more than one; with neither row no colours (FUN_1405ebd50).
            int hairs = Options(EditorControlKind.HairStyle).Count, beards = Female ? 0 : Options(EditorControlKind.Beard).Count;
            if (hairs > 0) list.Add(new("Hair style", EditorControlKind.HairStyle, 0, 0, 0) { Enabled = hairs > 1 });
            if (beards > 0) list.Add(new("Beard", EditorControlKind.Beard, 0, 0, 0) { Enabled = beards > 1 });
            if (list.Count == 0) return list;

            list.Add(new("Hair colour", EditorControlKind.HairHue, 0, 100, 0));
            list.Add(new("Hair saturation", EditorControlKind.HairSaturation, 0, 100, 0));
            list.Add(new("Hair brightness", EditorControlKind.HairBrightness, 0, 100, 100));
            return list;
        }

        if (Limits is not null) AddLimitControls(list, tab, Limits);

        // Meitou's own row, last of the game's: "Metal shine" is Meitou's text, so every built-in .po carries it.
        if (tab == EditorTab.Body && LookMetalShine.Shown(Race))
        {
            list.Add(new(LookMetalShine.Caption, EditorControlKind.MetalShine, LookMetalShine.Min, LookMetalShine.Max,
                LookMetalShine.Default));
        }

        return list;
    }

    /// <summary>
    /// The BODY or FACE rows of the race's editor limits: on BODY the skin tone first, then the tab's sliders and its other colours.
    /// </summary>
    static void AddLimitControls(List<EditorControl> list, EditorTab tab, AppearanceLimits limits)
    {
        var category = tab == EditorTab.Body ? AppearanceCategory.Body : AppearanceCategory.Face;
        static bool IsSkin(AppearanceColourRange c) => c.Name == "Skin Tone";
        if (tab == EditorTab.Body)
            foreach (var c in limits.Colours.Where(c => c.Category == category && IsSkin(c) && c.Colours.Count > 1))
                list.Add(new(c.Name, EditorControlKind.Colour, c.Min, c.Max, c.Mid) { Colour = c });
        foreach (var r in limits.Ranges.Where(r => r.Category == category))
            list.Add(new(r.Name, r.Target is null ? EditorControlKind.Slider : EditorControlKind.Pose, r.Min, r.Max, r.Mid) { Range = r });
        foreach (var c in limits.Colours.Where(c => c.Category == category && !IsSkin(c)))
            list.Add(new(c.Name, EditorControlKind.Colour, c.Min, c.Max, c.Mid) { Colour = c });
    }

    /// <summary>
    /// The code mods' controls of a tab (docs/modding.md "Character editor rows"), after the game's own: a slider, a list of choices, or a colour's
    /// three sliders. The sources are asked again only when the look changed.
    /// </summary>
    IEnumerable<EditorControl> ModControls(EditorTab tab)
    {
        if (_modControls is not { } cached || cached.Version != Version)
        {
            var context = new LookRowContext(Race, Female, Record, Creation);
            var rows = ModLooks.Rows(context);
            NoteCharacterKeys(rows);
            var controls = rows
                .SelectMany(r => ControlsOf(r.Mod, r.Row))
                .ToLookup(c => c.Row!.Tab);
            cached = (Version, controls);
            _modControls = cached;
        }

        return cached.Controls[tab];
    }

    /// <summary>
    /// A mod row's controls: one for a slider, a list, a pick, a switch, a heading or a line of text, three (hue, saturation, brightness, each
    /// 0..100) for a colour. A colour's saturation and brightness are captioned as such; its hue takes the row's caption.
    /// </summary>
    static IEnumerable<EditorControl> ControlsOf(string mod, LookRow row) => row.Kind switch
    {
        LookRowKind.Slider => [new(row.Caption, EditorControlKind.ModSlider, row.Min, row.Max, row.Default) { Row = row, Mod = mod }],
        LookRowKind.Choice => [new(row.Caption, EditorControlKind.ModChoice, 0, row.Choices.Count - 1, row.Default) { Row = row, Mod = mod }],
        LookRowKind.Pick =>
            [new(row.Caption, EditorControlKind.ModPick, 0, row.Picks.Count - 1, PickIndex(row, row.DefaultId)) { Row = row, Mod = mod }],
        LookRowKind.Toggle => [new(row.Caption, EditorControlKind.ModToggle, 0, 1, row.Default) { Row = row, Mod = mod }],
        LookRowKind.Header => [new(row.Caption, EditorControlKind.ModHeader, 0, 0, 0) { Row = row, Mod = mod }],
        LookRowKind.Text => [new(row.Caption, EditorControlKind.ModText, 0, 0, 0) { Row = row, Mod = mod }],
        _ =>
        [
            new(row.Caption, EditorControlKind.ModHue, 0, 100, Percent(row.DefaultColour.X)) { Row = row, Mod = mod },
            new("Saturation", EditorControlKind.ModSaturation, 0, 100, Percent(row.DefaultColour.Y)) { Row = row, Mod = mod },
            new("Brightness", EditorControlKind.ModBrightness, 0, 100, Percent(row.DefaultColour.Z)) { Row = row, Mod = mod },
        ],
    };

    /// <summary>
    /// The place of choice <paramref name="id"/> in a pick row's list, or -1.
    /// </summary>
    static int PickIndex(LookRow row, string? id)
    {
        if (id is null) return -1;

        for (int i = 0; i < row.Picks.Count; i++)
            if (row.Picks[i].Id == id) return i;

        return -1;
    }

    /// <summary>
    /// A 0..1 colour part as a slider's 0..100.
    /// </summary>
    static int Percent(float part) => CharacterGenerator.Round(Math.Clamp(part, 0, 1) * 100);

    /// <summary>
    /// A slider's value as the editor shows it.
    /// </summary>
    public int Value(EditorControl c)
    {
        float F(string key, float fallback) => Record.Floats.TryGetValue(key, out var v) ? v : fallback;
        switch (c.Kind)
        {
            case EditorControlKind.Slider: return CharacterGenerator.Round(F(c.Label, c.Mid));
            case EditorControlKind.Pose:
                var r = c.Range!;
                float plus = F(r.Target!, c.Mid * 0.01f), minus = r.TargetOpposite is { } o ? F(o, 0) : 0;
                return CharacterGenerator.Round((minus > 0 && plus <= 0 ? -minus : plus) * 100);
            case EditorControlKind.Colour:
                return Record.Vector3S.TryGetValue(c.Label, out var colour) ? Nearest(c.Colour!, colour) : c.Mid;
            case EditorControlKind.HairHue: return CharacterGenerator.Round(F("Hair Colour", 0));
            case EditorControlKind.HairSaturation: return CharacterGenerator.Round(F("Hair Saturation", 0));
            case EditorControlKind.HairBrightness: return CharacterGenerator.Round(F("Hair Brightness", 100));
            case EditorControlKind.MetalShine: return CharacterGenerator.Round(LookMetalShine.Value(Record));

            // A stance not in the list shows as the first, as in the original.
            case EditorControlKind.IdleStance:
                return Math.Max(IdleStances.ToList().IndexOf(Record.Strings.GetValueOrDefault("idle stance") ?? ""), 0) + 1;
            case EditorControlKind.ModSlider or EditorControlKind.ModChoice or EditorControlKind.ModToggle:
                return Math.Clamp(ModLooks.Int(Record, c.Mod!, c.Row!.Key, c.Mid), c.Min, c.Max);
            case EditorControlKind.ModPick:
                return PickIndex(c.Row!, ModLooks.Id(Record, c.Mod!, c.Row!.Key)) is var i and >= 0 ? i : c.Mid;
            case EditorControlKind.ModHeader or EditorControlKind.ModText: return 0;
            case EditorControlKind.ModHue or EditorControlKind.ModSaturation or EditorControlKind.ModBrightness:
                return Percent(PartOf(ModHsb(Record, c), c.Kind));
            default: return OptionIndex(c.Kind);
        }
    }

    /// <summary>
    /// The colour slider position whose colour is nearest to <paramref name="colour"/>.
    /// </summary>
    static int Nearest(AppearanceColourRange range, Vector3 colour)
    {
        int best = range.Min;
        float bestDistance = float.MaxValue;
        for (int v = range.Min; v <= range.Max; v++)
        {
            float d = Vector3.DistanceSquared(range.ColourAt(v), colour);
            if (d < bestDistance) (best, bestDistance) = (v, d);
        }
        return best;
    }

    /// <summary>
    /// Sets a slider (clamped to its range) and writes its keys.
    /// </summary>
    public void Set(EditorControl c, int value)
    {
        if (c.ShowsOnly) return;
        if (c.Kind == EditorControlKind.ModChoice)
        {
            SetChoice(c, value);
            return;
        }

        if (c.Kind == EditorControlKind.ModPick)
        {
            SetPick(c, value);
            return;
        }

        if (c.IsPicker)
        {
            SetOption(c.Kind, value);
            return;
        }
        value = Math.Clamp(value, c.Min, c.Max);
        if (!c.IsPicker && Value(c) == value) return;
        if (c.Kind == EditorControlKind.IdleStance) Record.Strings["idle stance"] = IdleStances[value - 1];
        else Write(Record, c, value);
        Version++;
    }

    /// <summary>
    /// Writes a slider's value into its keys of <paramref name="record"/>: a pose splits the value between its target and opposite target.
    /// </summary>
    static void Write(FcsRecord record, EditorControl c, int value)
    {
        switch (c.Kind)
        {
            case EditorControlKind.Slider: record.Floats[c.Label] = value; break;
            case EditorControlKind.Pose:
                var r = c.Range!;
                if (r.TargetOpposite is { } opposite)
                {
                    record.Floats[r.Target!] = value > 0 ? value * 0.01f : 0;
                    record.Floats[opposite] = value < 0 ? value * -0.01f : 0;
                }
                else record.Floats[r.Target!] = value * 0.01f;
                break;
            case EditorControlKind.Colour: record.Vector3S[c.Label] = c.Colour!.ColourAt(value); break;
            case EditorControlKind.HairHue: record.Floats["Hair Colour"] = value; break;
            case EditorControlKind.HairSaturation: record.Floats["Hair Saturation"] = value; break;
            case EditorControlKind.HairBrightness: record.Floats["Hair Brightness"] = value; break;
            case EditorControlKind.MetalShine: record.Floats[LookMetalShine.Key] = value; break;
            case EditorControlKind.ModSlider or EditorControlKind.ModToggle: record.Ints[ModKey(c)] = value; break;
            case EditorControlKind.ModHue or EditorControlKind.ModSaturation or EditorControlKind.ModBrightness:
                WriteModColour(record, c, value);
                break;
        }
    }

    /// <summary>
    /// A mod colour's hue, saturation and brightness (each 0..1): the look's, else the row's default.
    /// </summary>
    static Vector3 ModHsb(FcsRecord record, EditorControl c) => ModLooks.Hsb(record, c.Mod!, c.Row!.Key) ?? c.Row.DefaultColour;

    /// <summary>
    /// The part of a mod colour's hue, saturation and brightness that a control of <paramref name="kind"/> edits.
    /// </summary>
    static float PartOf(Vector3 hsb, EditorControlKind kind) => kind switch
    {
        EditorControlKind.ModHue => hsb.X,
        EditorControlKind.ModSaturation => hsb.Y,
        _ => hsb.Z,
    };

    /// <summary>
    /// The look record's key of a code mod's control (<see cref="ModLooks.KeyOf"/>).
    /// </summary>
    static string ModKey(EditorControl c) => ModLooks.KeyOf(c.Mod!, c.Row!.Key);

    /// <summary>
    /// Writes one part of a mod colour (0..100) and keeps the other two, so the hue stays where it was set when the saturation goes to 0.
    /// </summary>
    static void WriteModColour(FcsRecord record, EditorControl c, int value)
    {
        var hsb = ModHsb(record, c);
        float part = value * 0.01f;
        hsb = c.Kind switch
        {
            EditorControlKind.ModHue => hsb with { X = part },
            EditorControlKind.ModSaturation => hsb with { Y = part },
            _ => hsb with { Z = part },
        };

        record.Vector3S[ModKey(c)] = hsb;
    }

    #endregion

    #region Pickers

    /// <summary>
    /// A picker's choices: the race's <c>playable</c> heads of the gender with a texture map, or its <c>playable</c> hairs of the slot
    /// (<c>FUN_140079bb0</c>; the game's own "Bald" and "No beard" are among them). What the look wears that is not one of them, no hair or beard at
    /// all (null) included, is listed while it is worn (engine choice: <see cref="Sanitize"/> keeps it, so the row names it and can leave it).
    /// </summary>
    public IReadOnlyList<GameRecord?> Options(EditorControlKind kind)
    {
        var all = OptionsFor(_db, Race, Female, kind);
        var listed = all.Where(o => o?.GetBool("playable") == true).ToList();

        // The worn one last, so the others keep their places when it is left. A race with nothing of the kind to wear has no choice at all.
        string worn = Record.Strings.GetValueOrDefault(KeyOf(kind)) ?? "";
        if (all.Any(o => o is not null)) listed.AddRange(all.Where(o => o?.GetBool("playable") != true && (o?.StringId ?? "") == worn));

        return listed;
    }

    /// <summary>
    /// What a look of <paramref name="race"/> and the gender may have for a picker of <paramref name="kind"/>: its choices, the heads and hairs that
    /// are not <c>playable</c>, and no hair or beard (null), all of which a character may already wear (<see cref="Sanitize"/> keeps them).
    /// </summary>
    static IReadOnlyList<GameRecord?> OptionsFor(GameDatabase db, GameRecord race, bool female, EditorControlKind kind)
    {
        if (kind == EditorControlKind.Head)
            return [.. race.GetReferences(female ? "heads female" : "heads male").Select(r => db.Find(r.TargetStringId))
                .Where(h => h is not null && h.GetPath("texture map").Length > 0)];
        var slot = kind == EditorControlKind.Beard ? AttachSlot.Beard : AttachSlot.Hair;
        var list = new List<GameRecord?> { null };
        list.AddRange(race.GetReferences("hairs").Select(r => db.Find(r.TargetStringId))
            .Where(h => h is { Type: FcsRecordType.Attachment } && (AttachSlot)h.GetInt("attach slot", (int)AttachSlot.Hair) == slot));
        return list;
    }

    /// <summary>
    /// The record key a picker writes: <c>head</c>, <c>beard</c> or <c>hair style</c>.
    /// </summary>
    static string KeyOf(EditorControlKind kind) => kind switch { EditorControlKind.Head => "head", EditorControlKind.Beard => "beard",
            _ => "hair style" };

    /// <summary>
    /// The index of a picker's current choice among <see cref="Options"/>; 0 when the choice is not among them.
    /// </summary>
    public int OptionIndex(EditorControlKind kind)
    {
        string id = Record.Strings.GetValueOrDefault(KeyOf(kind)) ?? "";
        var options = Options(kind);
        for (int i = 0; i < options.Count; i++)
            if ((options[i]?.StringId ?? "") == id) return i;
        return 0;
    }

    /// <summary>
    /// The name of a picker's current choice as the mods' text sources show it ("None" for no hair or beard). Display only.
    /// </summary>
    public string ShownOptionName(EditorControlKind kind) => Options(kind).ElementAtOrDefault(OptionIndex(kind))?.ShownName() ?? "None";

    /// <summary>
    /// Picks choice <paramref name="index"/> (wrapped around the choices); nothing when there are none.
    /// </summary>
    public void SetOption(EditorControlKind kind, int index)
    {
        var options = Options(kind);
        if (options.Count == 0) return;
        index = ((index % options.Count) + options.Count) % options.Count;
        string id = options[index]?.StringId ?? "";
        if ((Record.Strings.GetValueOrDefault(KeyOf(kind)) ?? "") == id) return;
        Record.Strings[KeyOf(kind)] = id;
        Version++;
    }

    /// <summary>
    /// The look with a picker's choice <paramref name="index"/>, the draft unchanged (the editor prepares every choice's mesh ahead).
    /// </summary>
    public FcsRecord WithOption(EditorControlKind kind, int index) => WithChoice(kind, Options(kind).ElementAtOrDefault(index));

    /// <summary>
    /// Yields the mesh-bearing picker choices one look at a time, resolving each picker's option list only once.
    /// </summary>
    public IEnumerable<FcsRecord> OptionLooks()
    {
        foreach (var kind in new[] { EditorControlKind.Head, EditorControlKind.HairStyle, EditorControlKind.Beard })
        {
            foreach (var choice in Options(kind))
                if (choice is not null) yield return WithChoice(kind, choice);
        }
    }

    /// <summary>
    /// Copies the draft with one resolved picker choice, or none.
    /// </summary>
    FcsRecord WithChoice(EditorControlKind kind, GameRecord? choice)
    {
        var next = Copy(Record);
        next.Strings[KeyOf(kind)] = choice?.StringId ?? "";

        return next;
    }

    /// <summary>
    /// Steps a picker to the previous or next choice.
    /// </summary>
    public void Step(EditorControlKind kind, int direction) => SetOption(kind, OptionIndex(kind) + direction);

    /// <summary>
    /// Steps a picker, a mod's list included, to the previous or next choice.
    /// </summary>
    public void Step(EditorControl c, int direction)
    {
        if (c.Kind == EditorControlKind.ModChoice) SetChoice(c, Value(c) + direction);
        else if (c.Kind == EditorControlKind.ModPick) StepPick(c, direction);
        else if (c.IsPicker) Step(c.Kind, direction);
    }

    /// <summary>
    /// Picks a pick row's choice <paramref name="index"/>; refused (nothing changes) outside the list or for a choice that is unavailable.
    /// </summary>
    void SetPick(EditorControl c, int index)
    {
        if (c.Row!.Picks.ElementAtOrDefault(index) is not { Unavailable: null } choice) return;
        if (ModLooks.Id(Record, c.Mod!, c.Row.Key) == choice.Id) return;

        Record.Strings[ModKey(c)] = choice.Id;
        Version++;
    }

    /// <summary>
    /// Steps a pick row to the previous or next choice that can be picked, wrapping round; nothing changes when no other can.
    /// </summary>
    void StepPick(EditorControl c, int direction)
    {
        var picks = c.Row!.Picks;
        int count = picks.Count, from = Value(c), step = Math.Sign(direction);
        if (step == 0) return;

        for (int k = 1; k < count; k++)
        {
            int index = (((from + step * k) % count) + count) % count;
            if (picks[index].Unavailable is not null) continue;

            SetPick(c, index);
            return;
        }
    }

    /// <summary>
    /// The choice a pick row shows: the look's, else the row's default; null when the look's id is not in the list (a data pack removed).
    /// </summary>
    public LookChoice? ShownPick(EditorControl c)
    {
        if (c.Kind != EditorControlKind.ModPick) return null;

        var id = ModLooks.Id(Record, c.Mod!, c.Row!.Key) ?? c.Row.DefaultId;
        int index = PickIndex(c.Row, id);
        return index >= 0 ? c.Row.Picks[index] : null;
    }

    /// <summary>
    /// Picks a mod list's choice <paramref name="index"/>, wrapped around its choices.
    /// </summary>
    void SetChoice(EditorControl c, int index)
    {
        int count = c.Max + 1;
        index = ((index % count) + count) % count;
        if (Value(c) == index && Record.Ints.ContainsKey(ModKey(c))) return;

        Record.Ints[ModKey(c)] = index;
        Version++;
    }

    /// <summary>
    /// <paramref name="c"/> as the draft's controls have it now. A mod's row is made again whenever the look changes, so a control kept across a
    /// change (an open picker) is found again by its mod, key and kind; null when the row is gone. The game's own controls are as they were.
    /// </summary>
    public EditorControl? Current(EditorControl c)
    {
        if (c.Row is not { } row) return c;

        foreach (var now in ModControls(row.Tab))
            if (now.Mod == c.Mod && now.Kind == c.Kind && now.Row!.Key == row.Key) return now;

        return null;
    }

    /// <summary>
    /// The caption of a mod list's current choice.
    /// </summary>
    public string ChoiceName(EditorControl c) => c.Kind != EditorControlKind.ModPick
        ? c.Row!.Choices[Value(c)]
        : ShownPick(c)?.Caption ?? ModLooks.Id(Record, c.Mod!, c.Row!.Key) ?? "";

    #endregion

    #region Randomise and reset

    /// <summary>
    /// RANDOMISE (<paramref name="tab"/>) or RANDOMISE ALL (null) with a sequence seeded by <paramref name="seed"/> (<see cref="RandomisedLook"/>).
    /// </summary>
    public void Randomise(EditorTab? tab, int seed)
    {
        Record = RandomisedLook(seed, tab);
        Version++;
    }

    /// <summary>
    /// The look RANDOMISE ALL (<paramref name="tab"/> null) or a tab's RANDOMISE would give with <paramref name="seed"/>, the draft unchanged (the
    /// editor prepares it ahead). The original's randomisers in its draw order (<b>Verified</b> by decompilation, docs/characters.md "Character
    /// editor"): RANDOMISE ALL (<c>FUN_1405ef930</c>) the hair without the faction's limits, the face (head, face sliders), the body without the skin
    /// re-roll, then the face poses; FACE the face and its poses; BODY the body; HAIR the hair (<c>FUN_1405efa50</c>). Everything else stays.
    /// </summary>
    public FcsRecord RandomisedLook(int seed, EditorTab? tab = null)
    {
        var next = Copy(Record);
        var rng = MsvcRandom.FromSeed(seed);
        if (tab is null or EditorTab.Hair) CharacterGenerator.RollHair(_db, Race, null, next, rng);
        if (tab is null or EditorTab.Face) CharacterGenerator.RollFace(_db, Race, Limits, next, rng);
        if (tab is null or EditorTab.Body) CharacterGenerator.RollBody(Limits, next, rng, skinReroll: false);
        if (tab is null or EditorTab.Face) CharacterGenerator.RollFacePoses(Limits, next, rng);
        if (ModLooks.HasRolls)
            ModLooks.Roll(next, Race, Female, seed, new LookRollSubject(null, null, false, tab, InEditor: true));
        return next;
    }

    /// <summary>
    /// RESET: the appearance template's defaults (<c>FUN_14007a490</c>, <b>Verified</b>: first head, colours, <c>Posture</c>, <c>idle stance</c>
    /// "idle_stand_normal"). The template's slider values are not traced: Meitou puts each body/face slider at its editor-limits mid, each face pose
    /// at 0, <c>Posture</c> at 20, the skin tone at its mid colour. The hair, the beard and the hair's colour stay, whatever the tab
    /// (<b>Observed</b>, 1.0.68), as do the race and gender and the code mods' values that are the character's own
    /// (<see cref="LookRowScope.Character"/>).
    /// </summary>
    public void Reset()
    {
        Defaults(Record, Limits);
        if (CharacterGenerator.HeadOptions(_db, Race, Record).FirstOrDefault().Item is { } firstHead)
            Record.Strings["head"] = firstHead.StringId;
        if (ModLooks.HasRows) ModDefaults(Record);
        Version++;
    }

    /// <summary>
    /// The code mods' rows of every tab back at their defaults, but the character's own (<see cref="LookRowScope.Character"/>), which RESET keeps.
    /// </summary>
    void ModDefaults(FcsRecord record)
    {
        foreach (var c in Enum.GetValues<EditorTab>().SelectMany(ModControls))
        {
            if (c.Row!.Scope == LookRowScope.Character) continue;

            if (c.Kind is EditorControlKind.ModSlider or EditorControlKind.ModChoice or EditorControlKind.ModToggle)
                record.Ints[ModKey(c)] = c.Mid;
            else if (c.Kind == EditorControlKind.ModHue) record.Vector3S[ModKey(c)] = c.Row.DefaultColour;
            else if (c.Kind == EditorControlKind.ModPick && DefaultPick(c.Row) is { } id) record.Strings[ModKey(c)] = id;
        }
    }

    /// <summary>
    /// The choice RESET gives a pick row: its default, else its first choice that can be picked when the default cannot; null when none can.
    /// </summary>
    static string? DefaultPick(LookRow row)
    {
        string? first = null;
        foreach (var pick in row.Picks)
        {
            if (pick.Unavailable is not null) continue;
            if (pick.Id == row.DefaultId) return pick.Id;
            first ??= pick.Id;
        }

        return first;
    }

    /// <summary>
    /// <see cref="Reset"/>'s values written into <paramref name="record"/>.
    /// </summary>
    static void Defaults(FcsRecord record, AppearanceLimits? limits)
    {
        if (limits is not null)
        {
            foreach (var r in limits.Ranges)
                Write(record, new EditorControl(r.Name, r.Target is null ? EditorControlKind.Slider : EditorControlKind.Pose, r.Min, r.Max,
                        r.Mid) { Range = r }, r.Target is null ? r.Mid : 0);
            foreach (var c in limits.Colours) record.Vector3S[c.Name] = c.ColourAt(c.Mid);
        }
        record.Floats["Posture"] = 20;
        record.Strings["idle stance"] = "idle_stand_normal";

        // Meitou's metal shine back at its default: a look without the key.
        record.Floats.Remove(LookMetalShine.Key);
    }

    #endregion

    #region The character's own values

    /// <summary>
    /// The look record's keys of the rows a mod marked the character's own (<see cref="LookRowScope.Character"/>), with the kind of value each keeps:
    /// every one shown for this draft, so a row the source leaves out for another race or gender is still carried.
    /// </summary>
    readonly Dictionary<string, LookRowKind> _characterKeys = new(StringComparer.Ordinal);

    /// <summary>
    /// Notes the keys of the character's own rows among <paramref name="rows"/>.
    /// </summary>
    void NoteCharacterKeys(IReadOnlyList<(string Mod, LookRow Row)> rows)
    {
        foreach (var (mod, row) in rows)
            if (row.Scope == LookRowScope.Character && row.KeepsValue) _characterKeys[ModLooks.KeyOf(mod, row.Key)] = row.Kind;
    }

    /// <summary>
    /// The character's own values of the draft's look set on <paramref name="next"/> as they are: a key the look has is copied, one it lacks is
    /// removed. What a change of race, subrace or gender and IMPORT keep (RESET leaves them alone, <see cref="ModDefaults"/>).
    /// </summary>
    void KeepCharacterValues(FcsRecord next)
    {
        if (!ModLooks.HasRows) return;

        // The rows of the look as it is now, so a row first shown on it is known.
        _ = ModControls(EditorTab.Body);
        foreach (var (key, kind) in _characterKeys)
        {
            switch (kind)
            {
                case LookRowKind.Colour:
                    Carry(Record.Vector3S, next.Vector3S, key);
                    break;
                case LookRowKind.Pick:
                    Carry(Record.Strings, next.Strings, key);
                    break;
                default: Carry(Record.Ints, next.Ints, key); break;
            }
        }
    }

    /// <summary>
    /// <paramref name="key"/> of <paramref name="from"/> set on <paramref name="into"/>, or removed from it when <paramref name="from"/> has none.
    /// </summary>
    static void Carry<T>(IDictionary<string, T> from, IDictionary<string, T> into, string key)
    {
        if (from.TryGetValue(key, out var value)) into[key] = value;
        else into.Remove(key);
    }

    #endregion

    #region Race and gender

    /// <summary>
    /// The look the character had as each race and gender it was shown as, by race id and gender (the original's per-character map,
    /// <c>FUN_1405eadc0</c>).
    /// </summary>
    readonly Dictionary<(string Race, bool Female), FcsRecord> _looks = [];

    /// <summary>
    /// Changes race (a single-gender race makes the character male): the look comes back as it was for that race and gender, else a new one
    /// is rolled.
    /// </summary>
    public void SetRace(GameRecord race, int seed)
    {
        if (race.StringId == Race.StringId) return;
        SwitchLook(race, Female && !race.GetBool("single gender"), seed);
    }

    /// <summary>
    /// Changes gender (not for a single-gender race), keeping the look of each gender as <see cref="SetRace"/> does.
    /// </summary>
    public void SetFemale(bool female, int seed)
    {
        if (Race.GetBool("single gender")) female = false;
        if (female == Female) return;
        SwitchLook(Race, female, seed);
    }

    /// <summary>
    /// The original's switch (<c>FUN_1405ef390</c>, <c>FUN_1405eadc0</c>, <b>Observed</b>): the current look is kept for the old race and gender, the
    /// new pair's kept look replaces it (the idle stance stays the character's); a pair never shown gets a rolled look (the original rolls them when
    /// the editor opens).
    /// </summary>
    void SwitchLook(GameRecord race, bool female, int seed)
    {
        var next = SwitchedLook(race, female, seed);
        _looks[(Race.StringId, Female)] = Copy(Record);
        Race = race;
        Limits = LimitsFor(Race, female);
        Record = next;
        Version++;
    }

    /// <summary>
    /// The look <see cref="SetRace"/> or <see cref="SetFemale"/> would give with <paramref name="seed"/>, the draft unchanged (the editor prepares
    /// it ahead). The code mods' values that are the character's own (<see cref="LookRowScope.Character"/>) stay as they are.
    /// </summary>
    public FcsRecord SwitchedLook(GameRecord race, bool female, int seed)
    {
        FcsRecord next;
        if (_looks.TryGetValue((race.StringId, female), out var kept))
        {
            next = Copy(kept);
            if (Record.Strings.TryGetValue("idle stance", out var stance)) next.Strings["idle stance"] = stance;
        }
        else
        {
            // The original makes every pair's look when the editor opens (FUN_1405f03c0): the appearance template's defaults (FUN_14007a490: the
            // first head, no hair or beard; Meitou: sliders at their mid, poses 0, skin at its mid colour), then only the hair rolled (FUN_14007adc0,
            // no faction).
            next = Copy(Record);
            next.Bools["sex female"] = female;
            next.References["race"] = [new FcsReference(race.StringId, 0, 0, 0)];
            next.Floats.Clear();
            ClearGameColours(next);
            Defaults(next, LimitsFor(race, female));
            next.Floats["Hair Colour"] = 0;
            if (ModLooks.HasRows) ModDefaults(next);
            if (Record.Strings.TryGetValue("idle stance", out var own)) next.Strings["idle stance"] = own;
            next.Strings["head"] = CharacterGenerator.HeadOptions(_db, race, next).FirstOrDefault().Item?.StringId ?? "";
            CharacterGenerator.RollHair(_db, race, null, next, MsvcRandom.FromSeed(seed));
        }

        KeepCharacterValues(next);
        return next;
    }

    /// <summary>
    /// The look's colours but the code mods' (<see cref="ModLooks.OwnsKey"/>) taken off, for a race and gender shown for the first time: the game's
    /// are set again from its limits, a mod's look rows go back to their defaults (<see cref="ModDefaults"/>) and the character's own stay, also
    /// those of a row not shown since the editor opened.
    /// </summary>
    static void ClearGameColours(FcsRecord look)
    {
        foreach (string key in look.Vector3S.Keys.ToList())
            if (!ModLooks.OwnsKey(key)) look.Vector3S.Remove(key);
    }

    #endregion

    #region Validation

    /// <summary>
    /// A proposed look made valid (what the simulation applies, docs/characters.md "Character editor"): race and gender as given (a single-gender
    /// race is male), head, hair and beard among the race's choices (else the first head, no hair, no beard; women have no beard), every editor
    /// slider, pose pair and colour clamped to its limits, hair colour to 0..100. Other keys are kept as they are. Returns a new record.
    /// </summary>
    public static FcsRecord Sanitize(GameDatabase db, string installRoot, FcsRecord proposed, GameRecord race)
    {
        var r = Copy(proposed);
        bool female = r.Bools.TryGetValue("sex female", out var f) && f && !race.GetBool("single gender");
        r.Bools["sex female"] = female;
        r.References["race"] = [new FcsReference(race.StringId, 0, 0, 0)];

        SanitizePickers(db, r, race, female);
        ClampHairColour(r);
        LookMetalShine.Clamp(r);
        if (ReadLimits(db, installRoot, race, female) is { } limits) ClampSliders(r, limits);
        ClampColours(r);
        return r;
    }

    /// <summary>
    /// Head, hair and beard among the race's choices for the gender: else the first head, no hair, no beard (women never have one).
    /// </summary>
    static void SanitizePickers(GameDatabase db, FcsRecord r, GameRecord race, bool female)
    {
        foreach (var kind in new[] { EditorControlKind.Head, EditorControlKind.HairStyle, EditorControlKind.Beard })
        {
            string key = KeyOf(kind), id = r.Strings.GetValueOrDefault(key) ?? "";
            var options = OptionsFor(db, race, female, kind);
            if (kind == EditorControlKind.Beard && female) id = "";
            else if (!options.Any(o => (o?.StringId ?? "") == id)) id = kind == EditorControlKind.Head ? options.FirstOrDefault()?.StringId
                    ?? id : "";
            if (r.Strings.ContainsKey(key) || id.Length > 0) r.Strings[key] = id;
        }
    }

    /// <summary>
    /// The hair colour sliders clamped to 0..100 (a value that is not finite: 0).
    /// </summary>
    static void ClampHairColour(FcsRecord r)
    {
        foreach (var key in new[] { "Hair Colour", "Hair Saturation", "Hair Brightness" })
            if (r.Floats.TryGetValue(key, out var v)) r.Floats[key] = float.IsFinite(v) ? Math.Clamp(v, 0, 100) : 0;
    }

    /// <summary>
    /// Every editor slider and pose pair the record has clamped to its limits (a value that is not finite: the mid).
    /// </summary>
    static void ClampSliders(FcsRecord r, AppearanceLimits limits)
    {
        foreach (var range in limits.Ranges)
        {
            if (range.Target is null)
            {
                if (r.Floats.TryGetValue(range.Name, out var v))
                    r.Floats[range.Name] = float.IsFinite(v) ? Math.Clamp(v, range.Min, range.Max) : range.Mid;
                continue;
            }
            if (!r.Floats.ContainsKey(range.Target) && (range.TargetOpposite is not { } other || !r.Floats.ContainsKey(other)))
                continue;
            float plus = r.Floats.GetValueOrDefault(range.Target), minus = range.TargetOpposite is { } o ? r.Floats.GetValueOrDefault(o) : 0;
            float value = (minus > 0 && plus <= 0 ? -minus : plus) * 100;
            if (!float.IsFinite(value)) value = range.Mid;
            Write(r, new EditorControl(range.Name, EditorControlKind.Pose, range.Min, range.Max, range.Mid) { Range = range },
                CharacterGenerator.Round(Math.Clamp(value, range.Min, range.Max)));
        }
    }

    /// <summary>
    /// Every colour clamped to 0..1 (one with a component that is not finite: grey).
    /// </summary>
    static void ClampColours(FcsRecord r)
    {
        foreach (var key in r.Vector3S.Keys.ToArray())
        {
            var v = r.Vector3S[key];
            r.Vector3S[key] = Vector3.Clamp(float.IsFinite(v.X + v.Y + v.Z) ? v : new Vector3(0.5f), Vector3.Zero, Vector3.One);
        }
    }

    #endregion
}
