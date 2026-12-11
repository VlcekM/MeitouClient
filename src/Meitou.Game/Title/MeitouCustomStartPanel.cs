using System.Globalization;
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
/// The custom start generator of the Meitou new-game dialog (<see cref="MeitouNewGameDialog"/>): the squad size, cash and gear quality on steppers,
/// then the start town and each gear slot picked from a searchable list. <see cref="Build"/> makes the start-off (<see cref="CustomStart"/>).
/// </summary>
internal sealed class MeitouCustomStartPanel
{
    #region Choices

    /// <summary>
    /// The cash amounts the Cash stepper steps through.
    /// </summary>
    static readonly int[] CashSteps = [0, 100, 250, 500, 1000, 2000, 3000, 5000, 10000, 20000, 50000, 100000];

    /// <summary>
    /// The squad cap when no population is loaded (CONSTANTS <c>max squad size</c> of the base game).
    /// </summary>
    const int FallbackMaxSquadSize = 20;

    /// <summary>
    /// The lists the slots pick from.
    /// </summary>
    readonly CustomStartChoices _choices = new();

    /// <summary>
    /// The record picked for each slot; a slot not in it keeps its default (a random friendly town, the rolled gear).
    /// </summary>
    readonly Dictionary<CustomStartSlot, string> _picked = [];

    /// <summary>
    /// How many characters the squad starts with.
    /// </summary>
    int _characters = 1;

    /// <summary>
    /// The index of the starting cash in <see cref="CashSteps"/> (c.1,000, the Wanderer's).
    /// </summary>
    int _cashStep = 4;

    /// <summary>
    /// The gear's armour grade, 0 to <see cref="StartKit.MaxGrade"/>.
    /// </summary>
    int _grade = 2;

    /// <summary>
    /// The start-off of the current choices on top of the default start (the Wanderer, else the first); null without game data or starts.
    /// </summary>
    public NewGameStart? Build(PlayerInterface player)
    {
        var starts = player.Frontend.Starts;
        if (player.Frontend.GameData is not { } db || starts.Count == 0) return null;

        var baseStart = NewGameStart.Find(starts, NewGameStart.DefaultName) ?? starts[0];
        var setup = new CustomStart
        {
            Characters = Math.Clamp(_characters, 1, MaxCharacters(player)),
            Money = CashSteps[_cashStep],
            Town = _picked.GetValueOrDefault(CustomStartSlot.Town),
            Kit = Kit(),
        };
        return setup.Build(db, baseStart, Loc.Tr("Custom start"), Loc.Tr("Your own squad, cash, town and gear"));
    }

    /// <summary>
    /// The gear of the current choices.
    /// </summary>
    StartKit Kit() => new()
    {
        Grade = _grade,
        Weapon = _picked.GetValueOrDefault(CustomStartSlot.Weapon),
        Backpack = _picked.GetValueOrDefault(CustomStartSlot.Backpack),
        Clothing = [.. _picked.Where(p => CustomStartChoices.ArmourSlot(p.Key) is not null).Select(p => p.Value)],
    };

    /// <summary>
    /// The squad cap of the loaded game (<see cref="Simulation.Bodies.BodyFactory.MaxSquadSize"/>).
    /// </summary>
    static int MaxCharacters(PlayerInterface player) => player.PopulationOf?.Invoke()?.Bodies.MaxSquadSize ?? FallbackMaxSquadSize;

    #endregion

    #region Drawing

    /// <summary>
    /// Stable widget IDs for <see cref="KitInput"/>.
    /// </summary>
    static readonly ulong IdCharacters = KitMotion.Id(0x8400u);
    static readonly ulong IdCash = KitMotion.Id(0x8401u);
    static readonly ulong IdGrade = KitMotion.Id(0x8402u);
    static readonly ulong IdSearch = KitMotion.Id(0x8403u);
    static readonly ulong IdSearchClear = KitMotion.Id(0x8404u);
    static readonly ulong IdSlotScroll = KitMotion.Id(0x8405u);
    static readonly ulong IdOptionScroll = KitMotion.Id(0x8406u);
    const uint SlotRowScope = 0x8410u, OptionRowScope = 0x8411u;

    /// <summary>
    /// The slots in the order listed.
    /// </summary>
    static readonly CustomStartSlot[] Slots = Enum.GetValues<CustomStartSlot>();

    /// <summary>
    /// The entries of the active slot's list matching <see cref="_search"/>, after its default entry.
    /// </summary>
    readonly List<CustomStartChoice> _shown = [];

    /// <summary>
    /// The slot whose list is shown.
    /// </summary>
    CustomStartSlot _activeSlot = CustomStartSlot.Town;

    /// <summary>
    /// The live search of the active slot's list.
    /// </summary>
    string _search = "";

    /// <summary>
    /// Whether the panel's search box is being edited (the dialog then leaves Escape and Enter to it).
    /// </summary>
    public bool OwnsEdit(KitInput input) => input.EditingId == IdSearch;

    /// <summary>
    /// Draws the generator in <paramref name="r"/>: the steppers and a hint on top, the slots on the left and the active slot's list on the right.
    /// </summary>
    public void Draw(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        float topH = 64f * s;
        DrawSteppers(canvas, player, new UiRect(r.X, r.Y, r.Width, topH), s);

        float hintPx = 11f * s;
        float hintY = r.Y + topH + 6f * s;
        string hint = Loc.Tr("Every character wears the chosen gear in place of what they rolled for that slot.");
        canvas.Renderer.DrawText(canvas.Renderer.FitText(hint, r.Width, hintPx), r.X, hintY, hintPx, canvas.Tokens.GreyedBright);

        float lowerY = hintY + canvas.Renderer.LineHeight(hintPx) + 8f * s;
        float lowerH = MathF.Max(80f * s, r.Y + r.Height - lowerY);
        float slotsW = MathF.Round(r.Width * 0.4f);
        float gap = 10f * s;
        DrawSlots(canvas, player, new UiRect(r.X, lowerY, slotsW, lowerH), s);
        DrawOptions(canvas, player, new UiRect(r.X + slotsW + gap, lowerY, r.Width - slotsW - gap, lowerH), s);
    }

    /// <summary>
    /// The Characters, Cash and Quality steppers, each under its caption; the weapon model of the quality under the last.
    /// </summary>
    void DrawSteppers(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        float gap = 10f * s;
        float colW = (r.Width - gap * 2f) / 3f;
        int max = MaxCharacters(player);
        _characters = Math.Clamp(_characters, 1, max);

        string count = _characters.ToString(CultureInfo.InvariantCulture);
        _characters += Stepper(canvas, IdCharacters, new UiRect(r.X, r.Y, colW, r.Height), Loc.Tr("Characters"), count,
            _characters > 1, _characters < max, s);

        string cash = "c." + CashSteps[_cashStep].ToString("N0", CultureInfo.InvariantCulture);
        _cashStep += Stepper(canvas, IdCash, new UiRect(r.X + colW + gap, r.Y, colW, r.Height), Loc.Tr("Cash"), cash,
            _cashStep > 0, _cashStep < CashSteps.Length - 1, s);

        var gradeR = new UiRect(r.X + (colW + gap) * 2f, r.Y, colW, r.Height);
        string grade = Loc.Tr(ArmourTooltip.GradeNames[_grade]);
        _grade += Stepper(canvas, IdGrade, gradeR, Loc.Tr("Quality"), grade, _grade > 0, _grade < StartKit.MaxGrade, s);
        DrawWeaponGrade(canvas, player, gradeR, s);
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
    void DrawWeaponGrade(KitCanvas canvas, PlayerInterface player, UiRect gradeR, float s)
    {
        if (player.Frontend.GameData is not { } db) return;
        if (DebugGiveItem.Grade(db, CharacterGenerator.QualityOfGrade(_grade)) is not { } model) return;

        var lineR = new UiRect(gradeR.X + 2f * s, gradeR.Y + gradeR.Height - 16f * s, gradeR.Width - 4f * s, 16f * s);
        string name = ShownText.Record(model.Model, model.Name);
        canvas.KeyValueRow(lineR, Loc.Tr("Weapon"), canvas.Renderer.FitText(name, lineR.Width * 0.6f, 11f * s), canvas.Tokens.BrassLight, 11f);
    }

    /// <summary>
    /// The slot rows: each slot's name over its current pick; a click shows its list.
    /// </summary>
    void DrawSlots(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        canvas.Well(r, 6f);
        var (clicked, _) = MeitouDialogWidgets.DrawRowList(canvas, IdSlotScroll, SlotRowScope, r, Slots.Length, 40f * s,
            i => Slots[i] == _activeSlot, (i, rowR, selected) => DrawSlotRow(canvas, player, Slots[i], rowR, selected, s), s);

        if (clicked >= 0 && Slots[clicked] != _activeSlot) Activate(canvas, Slots[clicked]);
    }

    /// <summary>
    /// One slot row's caption and pick.
    /// </summary>
    void DrawSlotRow(KitCanvas canvas, PlayerInterface player, CustomStartSlot slot, UiRect rowR, bool selected, float s)
    {
        var t = canvas.Tokens;
        float textX = rowR.X + 9f * s;
        float textW = rowR.Width - 16f * s;
        float captionPx = 10.5f * s;
        float valuePx = 12f * s;

        canvas.Renderer.DrawText(SlotName(slot), textX, rowR.Y + 4f * s, captionPx, selected ? t.BrassLight : t.GreyedBright, 0.4f * s,
            uppercase: true);
        string pick = canvas.Renderer.FitText(PickName(player, slot), textW, valuePx);
        canvas.Renderer.DrawText(pick, textX, rowR.Y + 19f * s, valuePx, _picked.ContainsKey(slot) ? t.PaperLight : t.Main);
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

        string? picked = _picked.GetValueOrDefault(_activeSlot);
        var (clicked, _) = MeitouDialogWidgets.DrawRowList(canvas, IdOptionScroll, OptionRowScope, listR, _shown.Count, 30f * s,
            i => _shown[i].Id == picked, (i, rowR, selected) => DrawOptionRow(canvas, _shown[i], rowR, selected, s), s);

        if (clicked >= 0) Pick(_shown[clicked].Id);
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
    /// Fills <see cref="_shown"/> with the active slot's default entry and its records matching <see cref="_search"/>.
    /// </summary>
    void FilterOptions(PlayerInterface player)
    {
        _shown.Clear();
        _shown.Add(new CustomStartChoice(null, DefaultName(_activeSlot), ""));
        if (player.Frontend.GameData is not { } db) return;

        string query = _search.Trim();
        foreach (var choice in _choices.Of(_activeSlot, db, player.PopulationOf?.Invoke()))
        {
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
    /// Picks record <paramref name="id"/> for the active slot; null goes back to its default.
    /// </summary>
    void Pick(string? id)
    {
        if (id is null) _picked.Remove(_activeSlot);
        else _picked[_activeSlot] = id;
    }

    /// <summary>
    /// The shown name of the slot's pick, or of its default.
    /// </summary>
    string PickName(PlayerInterface player, CustomStartSlot slot)
    {
        if (!_picked.TryGetValue(slot, out string? id) || player.Frontend.GameData is not { } db) return DefaultName(slot);

        return _choices.NameOf(slot, id, db, player.PopulationOf?.Invoke()) ?? DefaultName(slot);
    }

    /// <summary>
    /// A slot's name.
    /// </summary>
    static string SlotName(CustomStartSlot slot) => slot switch
    {
        CustomStartSlot.Town => Loc.Tr("Start town"),
        CustomStartSlot.Weapon => Loc.Tr("Weapon"),
        CustomStartSlot.Head => Loc.Tr("Head"),
        CustomStartSlot.Shirt => Loc.Tr("Shirt"),
        CustomStartSlot.Body => Loc.Tr("Body"),
        CustomStartSlot.Legs => Loc.Tr("Legs"),
        CustomStartSlot.Boots => Loc.Tr("Boots"),
        _ => Loc.Tr("Backpack"),
    };

    /// <summary>
    /// A slot's default entry: a random friendly town for the town, the rolled item for the gear.
    /// </summary>
    static string DefaultName(CustomStartSlot slot) =>
        slot == CustomStartSlot.Town ? Loc.Tr("Random friendly town") : Loc.Tr("As rolled");

    #endregion
}
