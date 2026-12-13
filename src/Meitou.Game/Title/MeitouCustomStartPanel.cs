using System.Globalization;
using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Gameplay;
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
/// slots and backpack picked from a searchable list. <see cref="Build"/> makes the start-off (<see cref="CustomStart"/>).
/// </summary>
internal sealed class MeitouCustomStartPanel
{
    #region Choices

    /// <summary>
    /// One squad member's custom choices: quality grade, starting stat step and per-slot record picks.
    /// </summary>
    sealed class MemberSetup
    {
        /// <summary>
        /// The gear's armour grade, 0 to <see cref="StartKit.MaxGrade"/>.
        /// </summary>
        public int Grade = 2;

        /// <summary>
        /// The index into <see cref="StatSteps"/> (0 keeps the rolled stats).
        /// </summary>
        public int StatStep;

        /// <summary>
        /// The record picked for each character slot; an absent slot keeps its default.
        /// </summary>
        public readonly Dictionary<CustomStartSlot, string> Picked = [];

        /// <summary>
        /// Makes an independent copy of this member's choices.
        /// </summary>
        public MemberSetup Clone()
        {
            var copy = new MemberSetup { Grade = Grade, StatStep = StatStep };
            foreach (var pair in Picked) copy.Picked[pair.Key] = pair.Value;
            return copy;
        }

        /// <summary>
        /// Builds the <see cref="StartKit"/> for this member.
        /// </summary>
        public StartKit ToKit() => new()
        {
            Grade = Grade,
            Race = Picked.GetValueOrDefault(CustomStartSlot.Race),
            StatLevel = StatSteps[StatStep],
            Weapon = Picked.GetValueOrDefault(CustomStartSlot.Weapon),
            Sidearm = Picked.GetValueOrDefault(CustomStartSlot.Sidearm),
            Crossbow = Picked.GetValueOrDefault(CustomStartSlot.Crossbow),
            Backpack = Picked.GetValueOrDefault(CustomStartSlot.Backpack),
            Clothing = [.. Picked.Where(p => CustomStartChoices.ArmourSlot(p.Key) is not null).Select(p => p.Value)],
        };
    }

    /// <summary>
    /// The cash amounts the Cash stepper steps through.
    /// </summary>
    static readonly int[] CashSteps = [0, 100, 250, 500, 1000, 2000, 3000, 5000, 10000, 20000, 50000, 100000];

    /// <summary>
    /// The starting stat levels the Stats stepper steps through; null keeps the rolled stats.
    /// </summary>
    static readonly int?[] StatSteps = [null, 5, 10, 15, 20, 30, 40, 50, 65, 80, 100];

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
    /// The index of the starting cash in <see cref="CashSteps"/> (c.1,000, the Wanderer's).
    /// </summary>
    int _cashStep = 4;

    /// <summary>
    /// The starting tech level: 0 keeps the base start's research, 1 to <see cref="CustomStart.MaxTechLevel"/> unlocks research up to that level.
    /// </summary>
    int _techLevel;

    /// <summary>
    /// The picked start town record id; null draws a random friendly town.
    /// </summary>
    string? _town;

    /// <summary>
    /// The start-off of the current choices on top of the default start (the Wanderer, else the first); null without game data or starts.
    /// </summary>
    public NewGameStart? Build(PlayerInterface player)
    {
        var starts = player.Frontend.Starts;
        if (player.Frontend.GameData is not { } db || starts.Count == 0) return null;

        int max = MaxCharacters(player);
        var baseStart = NewGameStart.Find(starts, NewGameStart.DefaultName) ?? starts[0];
        var kits = _members.Take(max).Select(m => m.ToKit()).ToList();
        var setup = new CustomStart
        {
            Characters = kits.Count,
            Money = CashSteps[_cashStep],
            Town = _town,
            TechLevel = _techLevel,
            MemberKits = kits,
        };
        return setup.Build(db, baseStart, Loc.Tr("Custom start"), Loc.Tr("Your own squad, cash, town and gear"));
    }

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
    static readonly ulong IdMemberStepper = KitMotion.Id(0x8409u);
    static readonly ulong IdMemberAdd = KitMotion.Id(0x840Au);
    static readonly ulong IdMemberCopy = KitMotion.Id(0x840Bu);
    static readonly ulong IdMemberRemove = KitMotion.Id(0x840Cu);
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
    /// Whether the panel's search box is being edited (the dialog then leaves Escape and Enter to it).
    /// </summary>
    public bool OwnsEdit(KitInput input) => input.EditingId == IdSearch;

    /// <summary>
    /// Draws the generator in <paramref name="r"/>: start-wide cash, tech level and town on top, the squad member bar and per-member steppers in
    /// the middle, and the per-character slots beside the active slot's searchable list below.
    /// </summary>
    public void Draw(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        TrimMembers(MaxCharacters(player));

        float worldH = 48f * s;
        DrawWorldRow(canvas, player, new UiRect(r.X, r.Y, r.Width, worldH), s);

        float ruleY = r.Y + worldH + 6f * s;
        canvas.Rule(r.X, ruleY, r.Width, soft: true);

        float squadY = ruleY + 7f * s;
        float squadH = 28f * s;
        DrawSquadBar(canvas, player, new UiRect(r.X, squadY, r.Width, squadH), s);

        float memberSteppersY = squadY + squadH + 8f * s;
        float memberSteppersH = 62f * s;
        DrawMemberSteppers(canvas, player, new UiRect(r.X, memberSteppersY, r.Width, memberSteppersH), s);

        float lowerY = memberSteppersY + memberSteppersH + 6f * s;
        float lowerH = MathF.Max(80f * s, r.Y + r.Height - lowerY);
        float slotsW = MathF.Round(r.Width * 0.4f);
        float gap = 10f * s;
        DrawSlots(canvas, player, new UiRect(r.X, lowerY, slotsW, lowerH), s);
        DrawOptions(canvas, player, new UiRect(r.X + slotsW + gap, lowerY, r.Width - slotsW - gap, lowerH), s);
    }

    /// <summary>
    /// The start-wide Cash, Tech Level and Start town controls.
    /// </summary>
    void DrawWorldRow(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        float gap = 10f * s;
        float colW = (r.Width - gap * 2f) / 3f;

        string cash = "c." + CashSteps[_cashStep].ToString("N0", CultureInfo.InvariantCulture);
        _cashStep += Stepper(canvas, IdCash, new UiRect(r.X, r.Y, colW, r.Height), Loc.Tr("Cash"), cash,
            _cashStep > 0, _cashStep < CashSteps.Length - 1, s);

        string tech = _techLevel == 0 ? Loc.Tr("Default") : _techLevel.ToString(CultureInfo.InvariantCulture);
        _techLevel += Stepper(canvas, IdTechLevel, new UiRect(r.X + colW + gap, r.Y, colW, r.Height), Loc.Tr("Tech Level"), tech,
            _techLevel > 0, _techLevel < CustomStart.MaxTechLevel, s);

        DrawTownSelector(canvas, player, new UiRect(r.X + (colW + gap) * 2f, r.Y, colW, r.Height), s);
    }

    /// <summary>
    /// The Start town caption and button; clicking it opens the town list on the right.
    /// </summary>
    void DrawTownSelector(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        float captionPx = 10.5f * s;
        bool active = _activeSlot == CustomStartSlot.Town;
        canvas.Renderer.DrawText(Loc.Tr("Start town"), r.X + 2f * s, r.Y, captionPx,
            active ? canvas.Tokens.BrassLight : canvas.Tokens.GreyedBright, 0.4f * s, uppercase: true);

        var btnR = new UiRect(r.X, r.Y + canvas.Renderer.LineHeight(captionPx) + 3f * s, r.Width, 28f * s);
        string townName = canvas.Renderer.FitText(PickName(player, CustomStartSlot.Town), btnR.Width - 16f * s, 12f * s);
        if (canvas.ForgedButton(IdTownButton, btnR, townName, selected: active, fontSize: 12f) && !active)
            Activate(canvas, CustomStartSlot.Town);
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
        float stepperW = MathF.Max(120f * s, r.Width - buttonsW - gap);

        string label = Loc.Tr("Character {1} of {2}", _activeMember + 1, _members.Count);
        int delta = canvas.StepperPill(IdMemberStepper, new UiRect(r.X, r.Y, stepperW, r.Height), label,
            _activeMember > 0, _activeMember < _members.Count - 1, tooltip: null, uppercase: false);
        if (delta != 0) _activeMember = Math.Clamp(_activeMember + delta, 0, _members.Count - 1);

        float x = r.X + stepperW + gap;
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
    /// The active character's Quality (with weapon model) and starting Stats steppers.
    /// </summary>
    void DrawMemberSteppers(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        var member = ActiveMember;
        float gap = 10f * s;
        float colW = (r.Width - gap) * 0.5f;

        var gradeR = new UiRect(r.X, r.Y, colW, r.Height);
        string grade = Loc.Tr(ArmourTooltip.GradeNames[member.Grade]);
        member.Grade += Stepper(canvas, IdGrade, gradeR, Loc.Tr("Quality"), grade, member.Grade > 0, member.Grade < StartKit.MaxGrade, s);
        DrawWeaponGrade(canvas, player, member.Grade, gradeR, s);

        var statsR = new UiRect(r.X + colW + gap, r.Y, colW, r.Height);
        string stats = StatSteps[member.StatStep] is { } lv ? lv.ToString(CultureInfo.InvariantCulture) : Loc.Tr("As rolled");
        member.StatStep += Stepper(canvas, IdStats, statsR, Loc.Tr("Stats"), stats, member.StatStep > 0, member.StatStep < StatSteps.Length - 1, s);
    }

    /// <summary>
    /// One stepper under its caption; returns its step (-1, 0 or +1).
    /// </summary>
    static int Stepper(KitCanvas canvas, ulong id, UiRect r, string caption, string value, bool canPrev, bool canNext, float s)
    {
        float captionPx = 10.5f * s;
        canvas.Renderer.DrawText(caption, r.X + 2f * s, r.Y, captionPx, canvas.Tokens.GreyedBright, 0.4f * s, uppercase: true);

        var pillR = new UiRect(r.X, r.Y + canvas.Renderer.LineHeight(captionPx) + 3f * s, r.Width, 28f * s);
        return canvas.StepperPill(id, pillR, value, canPrev, canNext, tooltip: null, uppercase: false);
    }

    /// <summary>
    /// The weapon model the chosen quality makes (<see cref="DebugGiveItem.Grade"/>), under the Quality stepper.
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
    /// The per-character slot rows: each slot's name over the active member's current pick; a click shows its list.
    /// </summary>
    void DrawSlots(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        canvas.Well(r, 6f);
        var (clicked, _) = MeitouDialogWidgets.DrawRowList(canvas, IdSlotScroll, SlotRowScope, r, CharacterSlots.Length, 36f * s,
            i => CharacterSlots[i] == _activeSlot, (i, rowR, selected) => DrawSlotRow(canvas, player, CharacterSlots[i], rowR, selected, s), s);

        if (clicked >= 0 && CharacterSlots[clicked] != _activeSlot) Activate(canvas, CharacterSlots[clicked]);
    }

    /// <summary>
    /// One slot row's caption and pick.
    /// </summary>
    void DrawSlotRow(KitCanvas canvas, PlayerInterface player, CustomStartSlot slot, UiRect rowR, bool selected, float s)
    {
        var t = canvas.Tokens;
        float textX = rowR.X + 9f * s;
        float textW = rowR.Width - 16f * s;
        float captionPx = 10f * s;
        float valuePx = 11.5f * s;

        canvas.Renderer.DrawText(SlotName(slot), textX, rowR.Y + 3f * s, captionPx, selected ? t.BrassLight : t.GreyedBright, 0.4f * s,
            uppercase: true);
        string pick = canvas.Renderer.FitText(PickName(player, slot), textW, valuePx);
        bool hasPick = ActiveMember.Picked.ContainsKey(slot);
        canvas.Renderer.DrawText(pick, textX, rowR.Y + 17f * s, valuePx, hasPick ? t.PaperLight : t.Main);
    }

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
    static void DrawOptionRow(KitCanvas canvas, CustomStartChoice choice, UiRect rowR, bool selected, float s)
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
            if (choice.Id is not null && !CustomStartChoices.IsWearableBy(_activeSlot, choice.Id, raceId, db)) continue;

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
        _activeSlot = slot;
        _search = "";
        canvas.Input.SetScroll(IdOptionScroll, 0f);
    }

    /// <summary>
    /// Picks record <paramref name="id"/> for the active slot; null goes back to its default. When a race is picked, drops any wearable picks that
    /// the race cannot wear.
    /// </summary>
    void Pick(GameDatabase? db, string? id)
    {
        if (_activeSlot == CustomStartSlot.Town)
        {
            _town = id;
            return;
        }

        var member = ActiveMember;
        if (id is null) member.Picked.Remove(_activeSlot);
        else member.Picked[_activeSlot] = id;

        if (_activeSlot == CustomStartSlot.Race && id is not null && db is not null)
            PruneUnwearable(member, id, db);
    }

    /// <summary>
    /// Removes picked wearable slots from <paramref name="member"/> that <paramref name="raceId"/> cannot wear.
    /// </summary>
    static void PruneUnwearable(MemberSetup member, string raceId, GameDatabase db)
    {
        List<CustomStartSlot>? remove = null;
        foreach (var (slot, itemId) in member.Picked)
        {
            if (slot != CustomStartSlot.Race && !CustomStartChoices.IsWearableBy(slot, itemId, raceId, db))
                (remove ??= []).Add(slot);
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
    /// The shown name of the slot's pick, or of its default.
    /// </summary>
    string PickName(PlayerInterface player, CustomStartSlot slot)
    {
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
        _ => Loc.Tr("Backpack"),
    };

    /// <summary>
    /// A slot's default entry: a random friendly town for the town, none for optional extra slots, and as rolled for the rest.
    /// </summary>
    static string DefaultName(CustomStartSlot slot) => slot switch
    {
        CustomStartSlot.Town => Loc.Tr("Random friendly town"),
        CustomStartSlot.Sidearm or CustomStartSlot.Crossbow => Loc.Tr("None"),
        _ => Loc.Tr("As rolled"),
    };

    #endregion
}
