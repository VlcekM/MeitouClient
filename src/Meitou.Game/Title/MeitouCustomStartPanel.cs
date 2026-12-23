using System.Globalization;
using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Ui;
using Meitou.Game.Ui;
using Meitou.Game.Ui.Kit;
using Meitou.Simulation;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Population;

namespace Meitou.Game.Title;

/// <summary>
/// The custom start generator of the Meitou new-game dialog (<see cref="MeitouNewGameDialog"/>): start-wide cash, tech level and town on top,
/// then a per-character squad builder where each character has its own quality, starting stats, race, primary weapon, sidearm, crossbow, armour
/// slots, backpack and limbs (own, missing or a prosthetic) picked from a searchable list, and supplies (<see cref="CustomStartSupplies"/>); an
/// animal picked as the race wears only a backpack, its other slots shut, and has an Age beside its Quality. A Relations tab beside them sets
/// the start-wide faction relations (<see cref="CustomStartRelations"/>). <see cref="Build"/> makes the start-off (<see cref="CustomStart"/>).
/// </summary>
internal sealed class MeitouCustomStartPanel
{
    #region Choices

    /// <summary>
    /// One squad member's custom choices: quality grade, skill levels and per-slot record picks.
    /// </summary>
    sealed class MemberSetup
    {
        /// <summary>
        /// The gear's armour grade, 0 to <see cref="StartKit.MaxGrade"/>.
        /// </summary>
        public int Grade = 2;

        /// <summary>
        /// An animal member's age as an index of <see cref="AnimalData.NamedAges"/>, from the youngest to Adult (the default).
        /// </summary>
        public int AgeIndex = AnimalData.AdultAgeIndex;

        /// <summary>
        /// Levels set explicitly for this character. Missing entries retain their rolls.
        /// </summary>
        public readonly Dictionary<StatsEnumerated, int> Levels = [];

        /// <summary>
        /// The record picked for each character slot; an absent slot keeps its default.
        /// </summary>
        public readonly Dictionary<CustomStartSlot, string> Picked = [];

        /// <summary>
        /// The supplies the character carries (<see cref="StartKit.Supplies"/>), in the order picked.
        /// </summary>
        public readonly List<StartSupply> Supplies = [];

        /// <summary>
        /// The seed of this member's sample roll in the preview (<see cref="CustomStartPreview"/>).
        /// </summary>
        public readonly int Seed = Random.Shared.Next();

        /// <summary>
        /// Makes an independent copy of this member's choices.
        /// </summary>
        public MemberSetup Clone()
        {
            var copy = new MemberSetup { Grade = Grade, AgeIndex = AgeIndex };

            foreach (var pair in Levels) copy.Levels[pair.Key] = pair.Value;
            foreach (var pair in Picked) copy.Picked[pair.Key] = pair.Value;
            copy.Supplies.AddRange(Supplies);
            return copy;
        }

        /// <summary>
        /// Builds the <see cref="StartKit"/> for this member: an animal picked as its race (<see cref="StartKit.Animal"/>) takes only its bag and its
        /// age.
        /// </summary>
        public StartKit ToKit(GameDatabase db)
        {
            var kit = new StartKit
            {
                Grade = Grade,
                StatLevels = Levels.Count == 0 ? null : new Dictionary<StatsEnumerated, int>(Levels),
                Backpack = Picked.GetValueOrDefault(CustomStartSlot.Backpack),
                Supplies = [.. Supplies],
            };
            if (IsAnimal(db)) return kit with { Animal = Picked[CustomStartSlot.Race], AnimalAge = AnimalData.NamedAges[AgeIndex] };

            return kit with
            {
                Race = Picked.GetValueOrDefault(CustomStartSlot.Race),
                Weapon = Picked.GetValueOrDefault(CustomStartSlot.Weapon),
                Sidearm = Picked.GetValueOrDefault(CustomStartSlot.Sidearm),
                Crossbow = Picked.GetValueOrDefault(CustomStartSlot.Crossbow),
                Clothing = [.. Picked.Where(p => CustomStartChoices.ArmourSlot(p.Key) is not null).Select(p => p.Value)],
                Limbs = CustomStartLimbs.KitLimbs(Picked),
            };
        }

        /// <summary>
        /// Whether the member is made an animal (an ANIMAL_CHARACTER picked as its race), which wears no weapons, crossbow or clothing.
        /// </summary>
        public bool IsAnimal(GameDatabase? db) => db is not null && CustomStart.IsAnimal(db, Picked.GetValueOrDefault(CustomStartSlot.Race));
    }

    /// <summary>
    /// Skills in the same order as the character sheet.
    /// </summary>
    static readonly StatsEnumerated[] Skills = [.. StatsWindow.StatPanels.SelectMany(panel => panel)];

    /// <summary>
    /// The squad cap when no population is loaded (CONSTANTS <c>max squad size</c> of the base game).
    /// </summary>
    const int FallbackMaxSquadSize = 20;

    /// <summary>
    /// The lists the slots pick from.
    /// </summary>
    readonly CustomStartChoices _choices = new();

    /// <summary>
    /// The squad's members, one per starting character (always at least one).
    /// </summary>
    readonly List<MemberSetup> _members = [new()];

    /// <summary>
    /// The index of the member currently being edited in <see cref="_members"/>.
    /// </summary>
    int _activeMember;

    /// <summary>
    /// Starting cash in cats.
    /// </summary>
    int _cash = 1000;

    /// <summary>
    /// The starting tech level: 0 keeps the base start's research, 1 to <see cref="CustomStart.MaxTechLevel"/> unlocks research up to that level.
    /// </summary>
    int _techLevel;

    /// <summary>
    /// The picked start town record id; null draws a random friendly town.
    /// </summary>
    string? _town;

    /// <summary>
    /// The start-wide faction relations of the Relations tab.
    /// </summary>
    readonly CustomStartRelations _relations = new();

    /// <summary>
    /// The start place picked on the map, which takes the start town's place.
    /// </summary>
    readonly CustomStartMapPicker _mapPicker = new();

    /// <summary>
    /// The start-off of the current choices on top of the default start (the Wanderer, else the first); null without game data or starts.
    /// </summary>
    public NewGameStart? Build(PlayerInterface player)
    {
        if (player.Frontend.GameData is not { } db || BaseStart(player.Frontend.Starts) is not { } baseStart) return null;

        int max = MaxCharacters(player);
        var kits = _members.Take(max).Select(m => m.ToKit(db)).ToList();
        var setup = new CustomStart
        {
            Characters = kits.Count,
            Money = _cash,
            Town = _town,
            Position = _mapPicker.Place,
            TechLevel = _techLevel,
            MemberKits = kits,
            Relations = _relations.Overrides,
        };
        return setup.Build(db, baseStart, Loc.Tr("Custom start"), Loc.Tr("Your own squad, cash, town and gear"));
    }

    /// <summary>
    /// The start a custom start is built on: the Wanderer, else the first; null without starts.
    /// </summary>
    internal static NewGameStart? BaseStart(IReadOnlyList<NewGameStart> starts) =>
        starts.Count == 0 ? null : NewGameStart.Find(starts, NewGameStart.DefaultName) ?? starts[0];

    /// <summary>
    /// The member currently selected for editing.
    /// </summary>
    MemberSetup ActiveMember => _members[Math.Clamp(_activeMember, 0, _members.Count - 1)];

    /// <summary>
    /// The squad cap of the loaded game (<see cref="Simulation.Bodies.BodyFactory.MaxSquadSize"/>).
    /// </summary>
    static int MaxCharacters(PlayerInterface player) => player.PopulationOf?.Invoke()?.Bodies.MaxSquadSize ?? FallbackMaxSquadSize;

    #endregion

    #region Drawing

    /// <summary>
    /// Stable widget IDs for <see cref="KitInput"/>.
    /// </summary>
    static readonly ulong IdCash = KitMotion.Id(0x8401u);
    static readonly ulong IdGrade = KitMotion.Id(0x8402u);
    static readonly ulong IdSearch = KitMotion.Id(0x8403u);
    static readonly ulong IdSearchClear = KitMotion.Id(0x8404u);
    static readonly ulong IdSlotScroll = KitMotion.Id(0x8405u);
    static readonly ulong IdOptionScroll = KitMotion.Id(0x8406u);
    static readonly ulong IdTechLevel = KitMotion.Id(0x8407u);
    static readonly ulong IdTownButton = KitMotion.Id(0x8408u);

    /// <summary>
    /// Opens the start place map (<see cref="CustomStartMapPicker"/>).
    /// </summary>
    static readonly ulong IdMapButton = KitMotion.Id(0x84E3u);

    /// <summary>
    /// An animal member's Age slider.
    /// </summary>
    static readonly ulong IdAnimalAge = KitMotion.Id(0x84E4u);

    /// <summary>
    /// Selects the squad member to edit.
    /// </summary>
    static readonly ulong IdMemberSlider = KitMotion.Id(0x8409u);
    static readonly ulong IdMemberAdd = KitMotion.Id(0x840Au);
    static readonly ulong IdMemberCopy = KitMotion.Id(0x840Bu);
    static readonly ulong IdMemberRemove = KitMotion.Id(0x840Cu);

    /// <summary>
    /// Whether the skill grid replaces the inventory pickers.
    /// </summary>
    bool _skills;

    /// <summary>
    /// The Supplies tab, which replaces the inventory pickers when open.
    /// </summary>
    readonly CustomStartSupplies _supplies = new();

    /// <summary>
    /// Matching skills in character sheet order.
    /// </summary>
    readonly List<StatsEnumerated> _matches = [];

    /// <summary>
    /// Scroll position of the skill grid.
    /// </summary>
    static readonly ulong IdSkillsScroll = KitMotion.Id(0x8414u);

    /// <summary>
    /// Slider that sets all skills together.
    /// </summary>
    static readonly ulong IdStats = KitMotion.Id(0x840Du);
    const uint SlotRowScope = 0x8410u, OptionRowScope = 0x8411u;

    /// <summary>
    /// The per-character slots in the order listed on the left.
    /// </summary>
    static readonly CustomStartSlot[] CharacterSlots =
    [
        CustomStartSlot.Race,
        CustomStartSlot.Weapon,
        CustomStartSlot.Sidearm,
        CustomStartSlot.Crossbow,
        CustomStartSlot.Head,
        CustomStartSlot.Shirt,
        CustomStartSlot.Body,
        CustomStartSlot.Legs,
        CustomStartSlot.Boots,
        CustomStartSlot.Backpack,
        CustomStartSlot.LeftArm,
        CustomStartSlot.RightArm,
        CustomStartSlot.LeftLeg,
        CustomStartSlot.RightLeg,
    ];

    /// <summary>
    /// The entries of the active slot's list matching <see cref="_search"/>, after its default entry.
    /// </summary>
    readonly List<CustomStartChoice> _shown = [];

    /// <summary>
    /// The slot whose list is shown on the right.
    /// </summary>
    CustomStartSlot _activeSlot = CustomStartSlot.Weapon;

    /// <summary>
    /// The live search of the active slot's list.
    /// </summary>
    string _search = "";

    /// <summary>
    /// The live preview of the active member beside the inventory pickers.
    /// </summary>
    readonly CustomStartPreview _preview = new();

    /// <summary>
    /// Whether the panel's search box is being edited (the dialog then leaves Escape and Enter to it).
    /// </summary>
    public bool OwnsEdit(KitInput input) => input.EditingId == IdSearch || _relations.OwnsEdit(input) || _supplies.OwnsEdit(input);

    /// <summary>
    /// Whether the Inventory tab's slot list is shown (none of Skills, Supplies and Relations).
    /// </summary>
    bool InventoryShown => !_skills && !_supplies.Open && !_relations.Shown;

    /// <summary>
    /// Draws the generator in <paramref name="r"/>: start-wide cash, tech level and town on top, the squad member bar and member tabs in
    /// the middle, and the per-character slots beside the active slot's searchable list and the member's live preview below.
    /// </summary>
    public void Draw(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        TrimMembers(MaxCharacters(player));
        if (_mapPicker.IsOpen)
        {
            _mapPicker.Draw(canvas, player, r, s);
            return;
        }

        if (InventoryShown && SlotShut(player, _activeSlot)) Activate(canvas, CustomStartSlot.Race);

        float worldH = 48f * s;
        DrawWorldRow(canvas, player, new UiRect(r.X, r.Y, r.Width, worldH), s);

        float ruleY = r.Y + worldH + 6f * s;
        canvas.Rule(r.X, ruleY, r.Width, soft: true);

        float squadY = ruleY + 7f * s;
        float squadH = 28f * s;
        DrawSquadBar(canvas, player, new UiRect(r.X, squadY, r.Width, squadH), s);

        float tabsY = squadY + squadH + 8f * s;
        DrawMemberTabs(canvas, player, new UiRect(r.X, tabsY, r.Width, 62f * s), s);

        float lowerY = tabsY + 68f * s;
        float lowerH = MathF.Max(80f * s, r.Y + r.Height - lowerY);
        if (_relations.Shown)
        {
            _relations.Draw(canvas, player.Frontend.GameData, BaseStart(player.Frontend.Starts), new UiRect(r.X, lowerY, r.Width, lowerH), s);
            return;
        }

        if (_supplies.Open)
        {
            _supplies.Draw(canvas, player, ActiveMember.Supplies, new UiRect(r.X, lowerY, r.Width, lowerH), s);
            return;
        }

        if (_skills)
        {
            DrawSkills(canvas, new UiRect(r.X, lowerY, r.Width, lowerH), s);
            return;
        }

        float gap = 10f * s;
        float previewW = MathF.Round(r.Width * 0.24f);
        float pickersW = r.Width - previewW - gap;
        float slotsW = MathF.Round(pickersW * 0.4f);
        DrawSlots(canvas, player, new UiRect(r.X, lowerY, slotsW, lowerH), s);
        DrawOptions(canvas, player, new UiRect(r.X + slotsW + gap, lowerY, pickersW - slotsW - gap, lowerH), s);
        DrawPreview(canvas, player, new UiRect(r.X + pickersW + gap, lowerY, previewW, lowerH), s);
    }

    /// <summary>
    /// The active member's live preview in its picked race and gear.
    /// </summary>
    void DrawPreview(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        if (player.Frontend.GameData is not { } db) return;

        _preview.Draw(canvas, player, r, s, ActiveMember.ToKit(db), ActiveMember.Seed);
    }

    /// <summary>
    /// The start-wide Cash, Tech Level and Start town controls.
    /// </summary>
    void DrawWorldRow(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        float gap = 10f * s;
        float colW = (r.Width - gap * 2f) / 3f;

        var cashR = Captioned(canvas, new UiRect(r.X, r.Y, colW, r.Height), Loc.Tr("Cash"), s);
        _cash = (int)canvas.SteppedSlider(IdCash, cashR, _cash, 0, 100000, 50, FormatCash, valueWidth: 80);

        var techR = Captioned(canvas, new UiRect(r.X + colW + gap, r.Y, colW, r.Height), Loc.Tr("Tech Level"), s);
        _techLevel = (int)canvas.SteppedSlider(IdTechLevel, techR, _techLevel, 0, CustomStart.MaxTechLevel, 1, FormatTech, valueWidth: 90);

        DrawTownSelector(canvas, player, new UiRect(r.X + (colW + gap) * 2f, r.Y, colW, r.Height), s);
    }

    /// <summary>
    /// The Start town caption and button, which opens the town list on the right (or names the place picked on the map), beside the Map button.
    /// </summary>
    void DrawTownSelector(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        float captionPx = 10.5f * s;
        bool active = InventoryShown && _activeSlot == CustomStartSlot.Town;
        canvas.Renderer.DrawText(Loc.Tr("Start town"), r.X + 2f * s, r.Y, captionPx,
            active ? canvas.Tokens.BrassLight : canvas.Tokens.GreyedBright, 0.4f * s, uppercase: true);

        float mapW = 64f * s;
        float gap = 6f * s;
        var btnR = new UiRect(r.X, r.Y + canvas.Renderer.LineHeight(captionPx) + 3f * s, r.Width - mapW - gap, 28f * s);
        string label = _mapPicker.PlaceName() ?? PickName(player, CustomStartSlot.Town);
        string townName = canvas.Renderer.FitText(label, btnR.Width - 16f * s, 12f * s);
        if (canvas.ForgedButton(IdTownButton, btnR, townName, selected: active, fontSize: 12f) && !active)
            Activate(canvas, CustomStartSlot.Town);

        var mapR = new UiRect(btnR.X + btnR.Width + gap, btnR.Y, mapW, btnR.Height);
        string mapTip = Loc.Tr("Pick the start place on the map.");
        bool picked = _mapPicker.Place is not null;
        if (!canvas.ForgedButton(IdMapButton, mapR, Loc.Tr("Map"), selected: picked, fontSize: 11.5f, tooltip: mapTip)) return;

        if (OwnsEdit(canvas.Input)) canvas.Input.CancelEdit();
        _mapPicker.Open();
    }

    /// <summary>
    /// The squad member switcher alongside Add, Copy and Remove buttons.
    /// </summary>
    void DrawSquadBar(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        int max = MaxCharacters(player);
        float gap = 6f * s;
        float btnW = 74f * s;
        float buttonsW = btnW * 3f + gap * 2f;
        float selectorW = MathF.Max(120f * s, r.Width - buttonsW - gap);

        var selector = new UiRect(r.X, r.Y, selectorW, r.Height);
        if (_members.Count == 1) canvas.DrawCenteredText(MemberLabel(0), selector, 12f * s, canvas.Tokens.BrassLight);
        else _activeMember = (int)canvas.SteppedSlider(IdMemberSlider, selector, _activeMember, 0, _members.Count - 1, 1, MemberLabel, valueWidth: 164);

        float x = r.X + selectorW + gap;
        if (canvas.ForgedButton(IdMemberAdd, new UiRect(x, r.Y, btnW, r.Height), Loc.Tr("Add"), disabled: _members.Count >= max, fontSize: 11.5f))
        {
            _members.Add(new MemberSetup());
            _activeMember = _members.Count - 1;
        }

        x += btnW + gap;
        if (canvas.ForgedButton(IdMemberCopy, new UiRect(x, r.Y, btnW, r.Height), Loc.Tr("Copy"), disabled: _members.Count >= max, fontSize: 11.5f))
        {
            _members.Insert(_activeMember + 1, ActiveMember.Clone());
            _activeMember++;
        }

        x += btnW + gap;
        if (canvas.ForgedButton(IdMemberRemove, new UiRect(x, r.Y, btnW, r.Height), Loc.Tr("Remove"), danger: true,
                disabled: _members.Count <= 1, fontSize: 11.5f))
        {
            _members.RemoveAt(_activeMember);
            _activeMember = Math.Clamp(_activeMember, 0, _members.Count - 1);
        }
    }

    /// <summary>
    /// The position of this character in the squad.
    /// </summary>
    string MemberLabel(float index) => Loc.Tr("Character {1} of {2}", (int)index + 1, _members.Count);

    /// <summary>
    /// Cash in the same format as other starts.
    /// </summary>
    static string FormatCash(float value) => "c." + value.ToString("N0", CultureInfo.InvariantCulture);

    /// <summary>
    /// The first position keeps the start's research.
    /// </summary>
    static string FormatTech(float value) => value == 0 ? Loc.Tr("Default") : value.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// The name of the selected equipment grade.
    /// </summary>
    static string FormatGrade(float value) => Loc.Tr(ArmourTooltip.GradeNames[(int)value]);

    /// <summary>
    /// Switches the editor and shows the corresponding character-wide slider.
    /// </summary>
    void DrawMemberTabs(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        float width = (r.Width - 10f * s) / 2;
        float tabW = (width - 18f * s) / 4;
        var inventory = new UiRect(r.X, r.Y + 16 * s, tabW, 28 * s);
        var skills = new UiRect(r.X + tabW + 6 * s, inventory.Y, tabW, inventory.Height);
        var supplies = new UiRect(skills.X + tabW + 6 * s, inventory.Y, tabW, inventory.Height);
        var relations = new UiRect(supplies.X + tabW + 6 * s, inventory.Y, tabW, inventory.Height);

        if (canvas.ForgedButton(KitMotion.Id(0x8412u), inventory, Loc.Tr("Inventory"), selected: InventoryShown) && !InventoryShown)
            Activate(canvas, _activeSlot);

        if (canvas.ForgedButton(KitMotion.Id(0x8486u), supplies, Loc.Tr("Supplies"), selected: _supplies.Open) && !_supplies.Open)
        {
            Activate(canvas, _activeSlot);
            _supplies.Open = true;
        }

        if (canvas.ForgedButton(KitMotion.Id(0x8413u), skills, Loc.Tr("Skills"), selected: _skills) && !_skills)
        {
            Activate(canvas, _activeSlot);
            _skills = true;
        }

        if (canvas.ForgedButton(KitMotion.Id(0x8485u), relations, Loc.Tr("Relations"), selected: _relations.Shown) && !_relations.Shown)
        {
            Activate(canvas, _activeSlot);
            _relations.Open(canvas);
        }

        // The relations are start-wide: no character-wide slider beside their tab.
        if (_relations.Shown) return;

        var controls = new UiRect(r.X + width + 10 * s, r.Y, width, r.Height);
        if (_skills)
        {
            DrawAllSkills(canvas, controls, s);
            return;
        }

        if (ActiveMember.IsAnimal(player.Frontend.GameData))
        {
            DrawAnimalControls(canvas, controls, s);
            return;
        }

        DrawQuality(canvas, controls, s);
        DrawWeaponGrade(canvas, player, ActiveMember.Grade, controls, s);
    }

    /// <summary>
    /// The active member's Quality slider.
    /// </summary>
    void DrawQuality(KitCanvas canvas, UiRect r, float s)
    {
        var grade = Captioned(canvas, r, Loc.Tr("Quality"), s);
        ActiveMember.Grade = (int)canvas.SteppedSlider(IdGrade, grade, ActiveMember.Grade, 0, StartKit.MaxGrade, 1, FormatGrade, valueWidth: 120);
    }

    /// <summary>
    /// An animal member's Quality (its bag's; it wields no weapon) beside its Age, from the youngest age word to Adult
    /// (<see cref="AnimalData.NamedAges"/>).
    /// </summary>
    void DrawAnimalControls(KitCanvas canvas, UiRect r, float s)
    {
        float gap = 10f * s;
        float qualityW = MathF.Round(r.Width * 0.6f);
        DrawQuality(canvas, new UiRect(r.X, r.Y, qualityW, r.Height), s);

        var ageR = Captioned(canvas, new UiRect(r.X + qualityW + gap, r.Y, r.Width - qualityW - gap, r.Height), Loc.Tr("Age"), s);
        int age = ActiveMember.AgeIndex;
        ActiveMember.AgeIndex = (int)canvas.SteppedSlider(IdAnimalAge, ageR, age, 0, AnimalData.AdultAgeIndex, 1, FormatAge, valueWidth: 64);
    }

    /// <summary>
    /// The age word (<see cref="AnimalData.AgeWord"/>) of an index of <see cref="AnimalData.NamedAges"/>.
    /// </summary>
    static string FormatAge(float index) => Loc.Tr(AnimalData.AgeWord(AnimalData.NamedAges[(int)index]));

    /// <summary>
    /// Labels a slider and returns its track and value area.
    /// </summary>
    internal static UiRect Captioned(KitCanvas canvas, UiRect r, string caption, float s)
    {
        float px = 10.5f * s;
        canvas.Renderer.DrawText(caption, r.X + 2f * s, r.Y, px, canvas.Tokens.GreyedBright, 0.4f * s, uppercase: true);

        return new UiRect(r.X, r.Y + canvas.Renderer.LineHeight(px) + 3f * s, r.Width, 28f * s);
    }

    /// <summary>
    /// Zero leaves the level to the character generator.
    /// </summary>
    static string FormatLevel(float value) => value == 0 ? Loc.Tr("As rolled") : value.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Sets every skill on this member, including skills hidden by the search.
    /// </summary>
    void DrawAllSkills(KitCanvas canvas, UiRect r, float s)
    {
        var levels = ActiveMember.Levels;
        int first = levels.GetValueOrDefault(Skills[0]);
        bool mixed = levels.Values.Any(level => level != first) || first != 0 && levels.Count != Skills.Length;
        int current = mixed ? 0 : first;
        var slider = Captioned(canvas, r, Loc.Tr("All"), s);
        static string FormatMixed(float value) => value == 0 ? "\u2014" : FormatLevel(value);

        int next = (int)canvas.SteppedSlider(IdStats, slider, current, 0, 100, 1, mixed ? FormatMixed : FormatLevel, valueWidth: 100);
        if (next == current) return;

        levels.Clear();
        if (next == 0) return;

        foreach (var stat in Skills) levels[stat] = next;
    }

    /// <summary>
    /// Searches translated names and resets only this character's levels.
    /// </summary>
    void DrawSkills(KitCanvas canvas, UiRect r, float s)
    {
        var search = new UiRect(r.X, r.Y, r.Width - 126 * s, 28 * s);
        var reset = new UiRect(r.X + r.Width - 120 * s, r.Y, 120 * s, search.Height);
        string query = MeitouDialogWidgets.DrawSearchBox(canvas, IdSearch, IdSearchClear, search, _search, Loc.Tr("Search..."), s);
        if (query != _search) canvas.Input.SetScroll(IdSkillsScroll, 0);
        _search = query;

        var levels = ActiveMember.Levels;
        if (canvas.ForgedButton(KitMotion.Id(0x8415u), reset, Loc.Tr("Reset all"), disabled: levels.Count == 0))
            levels.Clear();

        _matches.Clear();
        string term = query.Trim();
        foreach (var stat in Skills)
        {
            if (StatsWindow.StatLabel(stat).Contains(term, StringComparison.CurrentCultureIgnoreCase)) _matches.Add(stat);
        }

        DrawGrid(canvas, new UiRect(r.X, r.Y + 34 * s, r.Width, r.Height - 34 * s), s);
    }

    /// <summary>
    /// Scrolls in whole rows so slider hit areas always stay inside the well.
    /// </summary>
    void DrawGrid(KitCanvas canvas, UiRect r, float s)
    {
        canvas.Well(r, 6);
        int visible = Math.Max(1, (int)((r.Height - 8 * s) / (48 * s)));
        float step = r.Height / visible;
        float content = ((_matches.Count + 1) / 2) * step;
        float scroll = canvas.Input.Scroll(IdSkillsScroll, r, content, step, barPadY: 4 * s, barHitW: 14 * s);
        int first = (int)MathF.Round(scroll / step) * 2;
        float width = (r.Width - 46 * s) / 2;

        for (int i = first; i < Math.Min(first + visible * 2, _matches.Count); i++)
        {
            float x = r.X + 10 * s + (i % 2) * (width + 18 * s);
            float y = r.Y + (i - first) / 2 * step + (step - 44 * s) / 2;
            DrawSkill(canvas, _matches[i], new UiRect(x, y, width, 44 * s), s);
        }

        MeitouDialogWidgets.DrawScrollbar(canvas, IdSkillsScroll, r, content);
    }

    /// <summary>
    /// Sets or removes a single override without disturbing the other skills.
    /// </summary>
    void DrawSkill(KitCanvas canvas, StatsEnumerated stat, UiRect r, float s)
    {
        var levels = ActiveMember.Levels;
        int current = levels.GetValueOrDefault(stat);
        var slider = Captioned(canvas, r, StatsWindow.StatLabel(stat), s);
        ulong id = KitMotion.Id(0x8416u, (int)stat);
        int next = (int)canvas.SteppedSlider(id, slider, current, 0, 100, 1, FormatLevel, valueWidth: 100);
        if (current == next) return;

        if (next == 0) levels.Remove(stat);
        else levels[stat] = next;
    }

    /// <summary>
    /// The weapon model the chosen quality makes (<see cref="DebugGiveItem.Grade"/>), under the Quality slider.
    /// </summary>
    static void DrawWeaponGrade(KitCanvas canvas, PlayerInterface player, int grade, UiRect gradeR, float s)
    {
        if (player.Frontend.GameData is not { } db) return;
        if (DebugGiveItem.Grade(db, CharacterGenerator.QualityOfGrade(grade)) is not { } model) return;

        var lineR = new UiRect(gradeR.X + 2f * s, gradeR.Y + gradeR.Height - 16f * s, gradeR.Width - 4f * s, 16f * s);
        string name = ShownText.Record(model.Model, model.Name);
        canvas.KeyValueRow(lineR, Loc.Tr("Weapon"), canvas.Renderer.FitText(name, lineR.Width * 0.6f, 11f * s), canvas.Tokens.BrassLight, 11f);
    }

    /// <summary>
    /// The per-character slot rows: each slot's name over the active member's current pick; a click shows its list (not a shut slot's,
    /// <see cref="SlotShut"/>).
    /// </summary>
    void DrawSlots(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        canvas.Well(r, 6f);
        var (clicked, _) = MeitouDialogWidgets.DrawRowList(canvas, IdSlotScroll, SlotRowScope, r, CharacterSlots.Length, 36f * s,
            i => CharacterSlots[i] == _activeSlot, (i, rowR, selected) => DrawSlotRow(canvas, player, CharacterSlots[i], rowR, selected, s), s);
        if (clicked < 0) return;

        var slot = CharacterSlots[clicked];
        if (slot != _activeSlot && !SlotShut(player, slot)) Activate(canvas, slot);
    }

    /// <summary>
    /// One slot row's caption and pick, in disabled ink when the slot is shut.
    /// </summary>
    void DrawSlotRow(KitCanvas canvas, PlayerInterface player, CustomStartSlot slot, UiRect rowR, bool selected, float s)
    {
        var t = canvas.Tokens;
        float textX = rowR.X + 9f * s;
        float textW = rowR.Width - 16f * s;
        float captionPx = 10f * s;
        float valuePx = 11.5f * s;
        bool shut = SlotShut(player, slot);

        var captionInk = shut
            ? t.Greyed
            : selected
                ? t.BrassLight
                : t.GreyedBright;
        canvas.Renderer.DrawText(SlotName(slot), textX, rowR.Y + 3f * s, captionPx, captionInk, 0.4f * s, uppercase: true);

        string pick = canvas.Renderer.FitText(PickName(player, slot), textW, valuePx);
        bool hasPick = ActiveMember.Picked.ContainsKey(slot);
        var pickInk = shut
            ? t.Greyed
            : hasPick
                ? t.PaperLight
                : t.Main;
        canvas.Renderer.DrawText(pick, textX, rowR.Y + 17f * s, valuePx, pickInk);
    }

    /// <summary>
    /// Whether <paramref name="slot"/> is shut for the active member: an animal's weapon, sidearm, crossbow, clothing and limb slots (it wears only
    /// a bag).
    /// </summary>
    bool SlotShut(PlayerInterface player, CustomStartSlot slot) =>
        slot is not (CustomStartSlot.Town or CustomStartSlot.Race or CustomStartSlot.Backpack) && ActiveMember.IsAnimal(player.Frontend.GameData);

    /// <summary>
    /// The active slot's search box and list: its default entry first, then the records matching the search.
    /// </summary>
    void DrawOptions(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        float searchH = 28f * s;
        _search = MeitouDialogWidgets.DrawSearchBox(canvas, IdSearch, IdSearchClear, new UiRect(r.X, r.Y, r.Width, searchH), _search,
            Loc.Tr("Search..."), s);

        var listR = new UiRect(r.X, r.Y + searchH + 6f * s, r.Width, MathF.Max(40f * s, r.Height - searchH - 6f * s));
        canvas.Well(listR, 6f);
        FilterOptions(player);

        string? picked = _activeSlot == CustomStartSlot.Town ? _town : ActiveMember.Picked.GetValueOrDefault(_activeSlot);
        var (clicked, _) = MeitouDialogWidgets.DrawRowList(canvas, IdOptionScroll, OptionRowScope, listR, _shown.Count, 30f * s,
            i => _shown[i].Id == picked, (i, rowR, selected) => DrawOptionRow(canvas, _shown[i], rowR, selected, s), s);

        if (clicked >= 0) Pick(player.Frontend.GameData, _shown[clicked].Id);
    }

    /// <summary>
    /// One list entry: its name on the left, its detail on the right.
    /// </summary>
    internal static void DrawOptionRow(KitCanvas canvas, CustomStartChoice choice, UiRect rowR, bool selected, float s)
    {
        var t = canvas.Tokens;
        float namePx = 12f * s;
        float detailPx = 10.5f * s;
        var innerR = new UiRect(rowR.X + 9f * s, rowR.Y, rowR.Width - 18f * s, rowR.Height);
        float detailW = MathF.Min(canvas.Renderer.MeasureText(choice.Detail, detailPx), innerR.Width * 0.4f);

        string name = canvas.Renderer.FitText(choice.Name, innerR.Width - detailW - 10f * s, namePx);
        canvas.Renderer.DrawText(name, innerR.X, rowR.Y + (rowR.Height - canvas.Renderer.LineHeight(namePx)) * 0.5f, namePx,
            selected ? t.PaperLight : t.Main);
        if (choice.Detail.Length == 0) return;

        string detail = canvas.Renderer.FitText(choice.Detail, detailW, detailPx);
        canvas.DrawRightText(detail, innerR, detailPx, selected ? t.BrassLight : t.GreyedBright);
    }

    /// <summary>
    /// Fills <see cref="_shown"/> with the active slot's default entry and its records matching <see cref="_search"/> (filtered by the active
    /// member's chosen race for wearable slots).
    /// </summary>
    void FilterOptions(PlayerInterface player)
    {
        _shown.Clear();
        _shown.Add(new CustomStartChoice(null, DefaultName(_activeSlot), ""));
        if (player.Frontend.GameData is not { } db) return;

        string? raceId = _activeSlot == CustomStartSlot.Town ? null : ActiveMember.Picked.GetValueOrDefault(CustomStartSlot.Race);
        string query = _search.Trim();
        foreach (var choice in _choices.Of(_activeSlot, db, player.PopulationOf?.Invoke()))
        {
            if (choice.Id is not null && !_choices.IsWearableBy(_activeSlot, choice.Id, raceId, db)) continue;

            bool matches = query.Length == 0
                || choice.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                || choice.Detail.Contains(query, StringComparison.CurrentCultureIgnoreCase);
            if (matches) _shown.Add(choice);
        }
    }

    /// <summary>
    /// Shows <paramref name="slot"/>'s list, its search cleared and scrolled to the top.
    /// </summary>
    void Activate(KitCanvas canvas, CustomStartSlot slot)
    {
        if (OwnsEdit(canvas.Input)) canvas.Input.CancelEdit();
        _skills = false;
        _relations.Shown = false;
        _supplies.Open = false;
        _activeSlot = slot;
        _search = "";
        canvas.Input.SetScroll(IdSkillsScroll, 0f);
        canvas.Input.SetScroll(IdOptionScroll, 0f);
    }

    /// <summary>
    /// Picks record <paramref name="id"/> for the active slot; null goes back to its default. When a race (or animal, or the rolled race) is picked,
    /// drops any wearable picks that it cannot wear.
    /// </summary>
    void Pick(GameDatabase? db, string? id)
    {
        if (_activeSlot == CustomStartSlot.Town)
        {
            _town = id;
            _mapPicker.Clear();
            return;
        }

        var member = ActiveMember;
        if (id is null) member.Picked.Remove(_activeSlot);
        else member.Picked[_activeSlot] = id;

        if (_activeSlot == CustomStartSlot.Race && db is not null) PruneUnwearable(member, id, db);
    }

    /// <summary>
    /// Removes picked wearable slots from <paramref name="member"/> that <paramref name="raceId"/> (null: the rolled race) cannot wear.
    /// </summary>
    void PruneUnwearable(MemberSetup member, string? raceId, GameDatabase db)
    {
        List<CustomStartSlot>? remove = null;
        foreach (var (slot, itemId) in member.Picked)
        {
            if (!_choices.IsWearableBy(slot, itemId, raceId, db)) (remove ??= []).Add(slot);
        }

        if (remove is null) return;
        foreach (var slot in remove) member.Picked.Remove(slot);
    }

    /// <summary>
    /// Keeps <see cref="_members"/> within <paramref name="max"/> and <see cref="_activeMember"/> in range.
    /// </summary>
    void TrimMembers(int max)
    {
        int cap = Math.Max(1, max);
        if (_members.Count > cap) _members.RemoveRange(cap, _members.Count - cap);
        _activeMember = Math.Clamp(_activeMember, 0, _members.Count - 1);
    }

    /// <summary>
    /// The shown name of the slot's pick, or of its default; None for a shut slot (<see cref="SlotShut"/>).
    /// </summary>
    string PickName(PlayerInterface player, CustomStartSlot slot)
    {
        if (SlotShut(player, slot)) return Loc.Tr("None");

        string? id = slot == CustomStartSlot.Town ? _town : ActiveMember.Picked.GetValueOrDefault(slot);
        if (id is null || player.Frontend.GameData is not { } db) return DefaultName(slot);

        return _choices.NameOf(slot, id, db, player.PopulationOf?.Invoke()) ?? DefaultName(slot);
    }

    /// <summary>
    /// A slot's name.
    /// </summary>
    static string SlotName(CustomStartSlot slot) => slot switch
    {
        CustomStartSlot.Town => Loc.Tr("Start town"),
        CustomStartSlot.Race => Loc.Tr("Race"),
        CustomStartSlot.Weapon => Loc.Tr("Weapon"),
        CustomStartSlot.Sidearm => Loc.Tr("Sidearm"),
        CustomStartSlot.Crossbow => Loc.Tr("Crossbow"),
        CustomStartSlot.Head => Loc.Tr("Head"),
        CustomStartSlot.Shirt => Loc.Tr("Shirt"),
        CustomStartSlot.Body => Loc.Tr("Body"),
        CustomStartSlot.Legs => Loc.Tr("Legs"),
        CustomStartSlot.Boots => Loc.Tr("Boots"),
        _ when CustomStartLimbs.LimbOf(slot) is { } limb => CustomStartLimbs.Name(limb),
        _ => Loc.Tr("Backpack"),
    };

    /// <summary>
    /// A slot's default entry: a random friendly town for the town, none for optional extra slots, the own limb for a limb, and as rolled for the
    /// rest.
    /// </summary>
    static string DefaultName(CustomStartSlot slot) => slot switch
    {
        CustomStartSlot.Town => Loc.Tr("Random friendly town"),
        CustomStartSlot.Sidearm or CustomStartSlot.Crossbow => Loc.Tr("None"),
        _ when CustomStartLimbs.LimbOf(slot) is not null => CustomStartLimbs.DefaultName,
        _ => Loc.Tr("As rolled"),
    };

    #endregion
}
