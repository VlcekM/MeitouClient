using System.Globalization;
using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.Ui;
using Meitou.Game.Ui.Kit;
using Meitou.Simulation;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Production;
using Meitou.Simulation.Trading;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Edits a selected bill above the crafting overview and shows its product and settlement ingredients.
/// </summary>
internal sealed class CraftBillDetails
{
    /// <summary>
    /// The bill name input's identity.
    /// </summary>
    static readonly ulong NameId = KitMotion.Id(0x74E0u);

    /// <summary>
    /// The fixed-amount input's identity.
    /// </summary>
    static readonly ulong FixedAmountId = KitMotion.Id(0x74E2u);

    /// <summary>
    /// The stock-target input's identity.
    /// </summary>
    static readonly ulong StockAmountId = KitMotion.Id(0x74E4u);

    /// <summary>
    /// The unpause-threshold input's identity.
    /// </summary>
    static readonly ulong ResumeId = KitMotion.Id(0x74E6u);

    /// <summary>
    /// The item pane scroll identity.
    /// </summary>
    static readonly ulong ItemScrollId = KitMotion.Id(0x74F0u);

    /// <summary>
    /// The per-item ingredients list scroll identity.
    /// </summary>
    static readonly ulong IngredientScrollId = KitMotion.Id(0x74F1u);

    /// <summary>
    /// The bill-totals list scroll identity.
    /// </summary>
    static readonly ulong TotalsScrollId = KitMotion.Id(0x74F2u);

    /// <summary>
    /// The bill settings scroll identity.
    /// </summary>
    static readonly ulong SettingsScrollId = KitMotion.Id(0x74F3u);

    /// <summary>
    /// The inner stats list layout identity.
    /// </summary>
    static readonly ulong StatsLayoutId = KitMotion.Id(0x74F4u);

    /// <summary>
    /// Divider tint between ingredient rows and before the total craft time.
    /// </summary>
    static readonly Vector4 MaterialSeparator = UiTokens.Rgba(93, 58, 38, 0.63f);

    /// <summary>
    /// Bill settings when Details opened, used to detect whether the player edited the fixed amount.
    /// </summary>
    CraftBillSettings _initial = new("", 1);

    /// <summary>
    /// Draft bill name.
    /// </summary>
    string _name = "";

    /// <summary>
    /// Draft fixed remaining quantity.
    /// </summary>
    int _fixed;

    /// <summary>
    /// Draft stock target quantity.
    /// </summary>
    int _target;

    /// <summary>
    /// Draft unpause threshold.
    /// </summary>
    int _resume;

    /// <summary>
    /// Whether the draft uses stock-target mode instead of fixed-amount mode.
    /// </summary>
    bool _stockMode;

    /// <summary>
    /// Whether the stock-mode draft uses an unpause threshold.
    /// </summary>
    bool _useResume;

    /// <summary>
    /// Draft broad grade filter for stock-target bills (<see cref="CraftBillSettings.DefaultStockGrade"/>,
    /// <see cref="CraftBillSettings.AnyStockGrade"/>, or <c>0..5</c>).
    /// </summary>
    sbyte _stockGrade = CraftBillSettings.DefaultStockGrade;

    /// <summary>
    /// Whether the draft grade filter requires an exact broad grade match rather than that grade or higher.
    /// </summary>
    bool _exactGrade;

    /// <summary>
    /// Stable identity of the bill being edited.
    /// </summary>
    public Guid? BillId { get; private set; }

    /// <summary>
    /// Opens an editor with the currently saved settings.
    /// </summary>
    public void Open(KitCanvas canvas, CraftBill bill)
    {
        BillId = bill.Id;
        _initial = bill.Settings;
        _name = _initial.Name;
        _fixed = _initial.Remaining;
        _target = _initial.StockTarget ?? Math.Max(1, _fixed);
        _resume = _initial.ResumeAt ?? 0;
        _stockMode = _initial.StockTarget.HasValue;
        _useResume = _initial.ResumeAt.HasValue;
        _stockGrade = _initial.StockGrade;
        _exactGrade = _initial.ExactGrade;
        canvas.Input.SetScroll(ItemScrollId, 0);
        canvas.Input.SetScroll(IngredientScrollId, 0);
        canvas.Input.SetScroll(TotalsScrollId, 0);
        canvas.Input.SetScroll(SettingsScrollId, 0);
    }

    /// <summary>
    /// Ends the editor and releases its text input.
    /// </summary>
    public void Close(KitCanvas canvas)
    {
        BillId = null;
        var editing = canvas.Input.EditingId;
        if (editing == NameId || editing == FixedAmountId || editing == StockAmountId || editing == ResumeId) canvas.Input.CancelEdit();
    }

    /// <summary>
    /// Resolves the bill by GUID each frame, even if its queue position changed.
    /// </summary>
    public void Draw(KitCanvas canvas, PlayerInterface player, string? site, CraftView? craft,
        IReadOnlyList<CraftOptionView> options, UiRect area, float s)
    {
        if (BillId is not Guid id) return;
        int index = craft?.BillIndex(id) ?? -1;
        if (site is null || craft is null || craft.BillAt(index) is not { } bill)
        {
            Close(canvas);
            return;
        }

        var option = options.FirstOrDefault(o => o.Key == craft.Queue[index].Key);
        float pad = 10f * s;
        canvas.Renderer.Rect(area, UiTokens.Rgba(9, 7, 6, 0.96f));
        var panel = new UiRect(area.X + pad, area.Y + pad, area.Width - 2 * pad, area.Height - 2 * pad);
        canvas.Renderer.Rect(panel, UiTokens.Rgba(28, 23, 19, 1f), 5f * s, canvas.Tokens.PlateRimSoft, 1f);
        var inside = new UiRect(panel.X + pad, panel.Y + pad, panel.Width - 2 * pad, panel.Height - 2 * pad);
        float leftWidth = inside.Width * 0.58f;
        var left = new UiRect(inside.X, inside.Y, leftWidth - pad, inside.Height);
        var right = new UiRect(inside.X + leftWidth, inside.Y, inside.Width - leftWidth, inside.Height);

        DrawItem(canvas, player, site, index, craft.Queue[index].Name, option, left, s);
        if (!DrawSettings(canvas, player, craft, bill, option, right, s)) return;

        // Preserve work completed while this dialog was open unless the player edited that amount.
        bool preserve = _fixed == _initial.Remaining;
        int remaining = preserve ? bill.Settings.Remaining : _fixed;
        var settings = new CraftBillSettings(_name, remaining, _stockMode ? _target : null,
            _stockMode && _target > 0 && _useResume ? _resume : null)
        {
            StockGrade = _stockGrade,
            ExactGrade = _exactGrade,
        };
        if (settings != bill.Settings)
            player.Say(new EditCraftBill(site, id, settings) { PreserveRemaining = preserve, Tick = player.Session.CommandTick });
        Close(canvas);
    }

    /// <summary>
    /// Draws the predicted item tooltip, recipe unlocks and record provenance on parchment.
    /// </summary>
    static void DrawItem(KitCanvas canvas, PlayerInterface player, string site, int index, string name, CraftOptionView? option, UiRect r, float s)
    {
        MeitouPanelHelpers.DrawSectionHeader(canvas, name, new UiRect(r.X, r.Y, r.Width, 23f * s), s);
        var paper = new UiRect(r.X, r.Y + 27f * s, r.Width, r.Height - 27f * s);
        canvas.PaperCard(paper, 5f, dropShadow: false);
        if (option is null)
        {
            player.ItemCells.CraftPreview?.Invoke(null);
            return;
        }

        var lines = new List<PlayerInterface.HudLine>
        {
            new(Loc.Tr("Added by"), option.AddedBy is { Length: > 0 } source ? source : Loc.Tr("Base game")),
        };
        int itemLevel = option.ItemResearch.Count == 0 ? 0 : option.ItemResearch.Min(r => r.Level);
        int modelLevel = option.ModelResearch.Count == 0 ? 0 : option.ModelResearch.Min(r => r.Level);
        lines.Add(new(Loc.Tr("Required tech level"), Loc.Format("{1,num}", Math.Max(1, Math.Max(itemLevel, modelLevel)))));
        if (option.Level > 0) lines.Add(new(Loc.Tr("Level:"), Loc.Format("{1,num}", option.Level)));
        if (option.ItemResearch.Count > 0) lines.Add(new(Loc.Tr("Item research"), string.Join(" / ", option.ItemResearch.Select(r => r.Name).Distinct(StringComparer.CurrentCulture))));
        if (option.ModelResearch.Count > 0) lines.Add(new(Loc.Tr("Model research"), string.Join(" / ", option.ModelResearch.Select(r => r.Name).Distinct(StringComparer.CurrentCulture))));
        lines.AddRange(player.Production.BuildBillItemLines(site, index, option));
        const float rowHeight = 19.5f;
        float previewHeight = MathF.Min(240f * s, paper.Height * 0.55f);
        if (option.Product is not { } output || previewHeight < 40f * s)
        {
            player.ItemCells.CraftPreview?.Invoke(null);
            MeitouPanelHelpers.DrawPaperHudLines(canvas, ItemScrollId, paper, lines, fontSize: 12f, rowHeight, s);
            return;
        }

        // The previews come first, so the item shows without scrolling; the lines follow and scroll under them.
        float pad = 9f * s;
        float statsHeight = lines.Count * rowHeight * s + 18f * s;
        float contentHeight = pad + previewHeight + statsHeight;
        float scroll = canvas.Input.Scroll(ItemScrollId, paper, contentHeight, barPadY: 6f * s, barHitW: 14f * s);
        float barSpace = contentHeight > paper.Height + 1f ? 11f * s : 0f;
        float top = paper.Y - scroll;
        canvas.Renderer.PushClip(paper);

        var smith = player.Session.CurrentSnapshot.Smiths.GetValueOrDefault(site);
        if (smith is not null && index < smith.Entries.Count && smith.Entries[index].ModelId is { } model)
            output = output with { Material = model };

        var previews = new UiRect(paper.X + pad, top + pad, paper.Width - barSpace - 2 * pad, previewHeight);
        DrawOutputPreviews(canvas, player, output, previews, s);

        var stats = paper with { Y = top + pad + previewHeight, Width = paper.Width - barSpace, Height = statsHeight };
        MeitouPanelHelpers.DrawPaperHudLines(canvas, StatsLayoutId, stats, lines, fontSize: 12f, rowHeight, s);
        canvas.Renderer.PopClip();
        canvas.Scrollbar(ItemScrollId, paper, contentHeight, paper.Height, insetRight: 4f, padY: 6f);
    }

    /// <summary>
    /// Reserves two thirds for the 3D output and one third for the inventory icon.
    /// </summary>
    static void DrawOutputPreviews(KitCanvas canvas, PlayerInterface player, InventoryItemView output, UiRect r, float s)
    {
        float gap = 5f * s;
        float worldWidth = (r.Width - gap) * (2f / 3f);
        var world = r with { Width = worldWidth };
        var icon = new UiRect(world.X + world.Width + gap, r.Y, r.Width - worldWidth - gap, r.Height);
        MeitouPanelHelpers.DrawWarmWell(canvas, world, 4f);
        MeitouPanelHelpers.DrawWarmWell(canvas, icon, 4f);

        if (player.ItemCells.CraftPreview?.Invoke(output) is { } image)
        {
            var box = MeitouPanelHelpers.FitAspect(Inset(world, 4f * s), image.Width, image.Height);
            canvas.Renderer.Texture(image.Texture, box, image.Uv, Vector4.One, flipV: true);
        }

        MeitouPanelHelpers.TryDrawItemIcon(canvas, player, output.Record, output.Material, output.Colour, Inset(icon, 13f * s));
    }

    /// <summary>
    /// Reduces a panel equally on all sides.
    /// </summary>
    static UiRect Inset(UiRect r, float pad) => new(r.X + pad, r.Y + pad, r.Width - 2 * pad, r.Height - 2 * pad);

    /// <summary>
    /// Draws the name, exclusive production modes, optional resume level, ingredient counts, and dialog actions.
    /// </summary>
    bool DrawSettings(KitCanvas canvas, PlayerInterface player, CraftView craft, CraftBill bill, CraftOptionView? option, UiRect r, float s)
    {
        float footer = r.Y + r.Height - 28f * s;
        bool hasGrade = option is not null && CraftBillSettings.SupportsGradeFilter(option.Kind);
        float settingsContent = (_stockMode ? (option?.Product is null ? 148f : 170f) + (hasGrade ? 52f : 0f) : 119f) * s;
        float settingsHeight = MathF.Min(settingsContent, MathF.Max(0f, (footer - r.Y) * 0.56f));
        var settings = r with { Height = settingsHeight };
        DrawBillControls(canvas, craft, option, settings, settingsContent, s);

        float y = settings.Y + settings.Height + 5f * s;
        float materialHeight = MathF.Max(0f, footer - y - 5f * s);
        float ingredientHeight = (materialHeight - 5f * s) * 0.46f;
        if (ingredientHeight > 22f * s)
        {
            var ingredients = new UiRect(r.X, y, r.Width, ingredientHeight);
            var totals = new UiRect(r.X, y + ingredientHeight + 5f * s, r.Width, materialHeight - ingredientHeight - 5f * s);
            DrawIngredients(canvas, player, craft, option, ingredients, s);
            DrawTotals(canvas, player, craft, bill, option, totals, s);
        }

        var cancel = new UiRect(r.X, footer, r.Width * 0.5f - 3f * s, 28f * s);
        var save = cancel with { X = r.X + r.Width * 0.5f + 3f * s };
        if (canvas.ForgedButton(KitMotion.Id(0x74EEu), cancel, Loc.Tr("Cancel"), uppercase: false))
            Close(canvas);
        return BillId == bill.Id && canvas.ForgedButton(KitMotion.Id(0x74EFu), save, Loc.Tr("Save"), uppercase: false);
    }

    /// <summary>
    /// Keeps bill controls reachable when the Details panel is short.
    /// </summary>
    void DrawBillControls(KitCanvas canvas, CraftView craft, CraftOptionView? option, UiRect viewport, float contentHeight, float s)
    {
        float scroll = canvas.Input.Scroll(SettingsScrollId, viewport, contentHeight, barPadY: 4f * s, barHitW: 14f * s);
        bool blocked = canvas.Input.BlockedByWindow;
        canvas.Input.BlockedByWindow |= !viewport.Contains(canvas.Input.Pointer.X, canvas.Input.Pointer.Y);
        canvas.Renderer.PushClip(viewport);
        var r = viewport with { Width = viewport.Width - (contentHeight > viewport.Height + 1f ? 15f * s : 0f) };
        float y = r.Y - scroll;
        MeitouPanelHelpers.DrawSectionHeader(canvas, Loc.Tr("Bill name"), new UiRect(r.X, y, r.Width, 20f * s), s);
        y += 23f * s;
        string name = MeitouPanelHelpers.DrawSearchBox(canvas, NameId, KitMotion.Id(0x74E1u),
            new(r.X, y, r.Width, 27f * s), _name, option?.Name ?? "", s, showSearchIcon: false);
        if (canvas.Input.EditingId != NameId) _name = name;

        y += 34f * s;
        float numberWidth = MathF.Min(118f * s, r.Width * 0.43f);
        var amount = new UiRect(r.X + r.Width - numberWidth - 24f * s, y, numberWidth, 25f * s);
        var row = new UiRect(r.X, y, r.Width, 25f * s);
        if (Radio(canvas, KitMotion.Id(0x74ECu), row, amount, Loc.Tr("Craft a fixed amount"), !_stockMode, s))
            _stockMode = false;
        _fixed = Number(canvas, FixedAmountId, amount, _fixed, int.MaxValue, s);

        y += 30f * s;
        row = row with { Y = y };
        amount = amount with { Y = y };
        if (Radio(canvas, KitMotion.Id(0x74EDu), row, amount, Loc.Tr("Craft until in stock"), _stockMode, s))
            _stockMode = true;
        _target = Number(canvas, StockAmountId, amount, _target, int.MaxValue, s);

        y += 32f * s;
        if (_stockMode)
        {
            var tick = new UiRect(r.X + 4f * s, y + 3f * s, 17f * s, 17f * s);
            if (_target > 0 && canvas.TickBox(KitMotion.Id(0x74EAu), tick, _useResume)) _useResume = !_useResume;
            canvas.Renderer.DrawText(Loc.Tr("Unpause at"), tick.X + 23f * s, y + 4f * s, 12f * s, canvas.Tokens.Main);
            if (_useResume && _target > 0) _resume = Number(canvas, ResumeId, amount with { Y = y }, _resume, _target - 1, s);

            y += 29f * s;
            if (option is not null && CraftBillSettings.SupportsGradeFilter(option.Kind))
                y += DrawGradeFilter(canvas, option, new UiRect(r.X + 4f * s, y, r.Width - 8f * s, 46f * s), s) + 6f * s;

            if (option?.Product is { } product)
            {
                var preview = new CraftBillSettings(_name, _fixed, _target, _useResume ? _resume : null)
                {
                    StockGrade = _stockGrade,
                    ExactGrade = _exactGrade,
                };
                int count = CraftBillSettings.CountStock(craft.BaseStock, craft.GradedStock, option.Kind, product.Record, option.Level, preview);
                string stock = Loc.Tr("In stock: {1,num}", count);
                canvas.Renderer.DrawText(stock, r.X + 4f * s, y, 12f * s, canvas.Tokens.Main);
            }
        }

        canvas.Renderer.PopClip();
        canvas.Input.BlockedByWindow = blocked;
        canvas.Scrollbar(SettingsScrollId, viewport, contentHeight, viewport.Height, insetRight: 4f, padY: 4f);
    }

    /// <summary>
    /// Draws the broad-grade filter row for graded gear stock-target bills (weapons, armour, crossbows, limbs) and returns the height consumed.
    /// </summary>
    float DrawGradeFilter(KitCanvas canvas, CraftOptionView option, UiRect r, float s)
    {
        var (effGrade, effExact) = CraftBillSettings.EffectiveGradeFilter(option.Kind, option.Level, _stockGrade, _exactGrade);
        var itemType = option.Kind switch
        {
            CraftKind.Weapon => FcsRecordType.Weapon,
            CraftKind.Armour => FcsRecordType.Armour,
            CraftKind.Crossbow => FcsRecordType.Crossbow,
            _ => FcsRecordType.LimbReplacement,
        };

        float headH = 20f * s;
        float btnH = 22f * s;
        float px = 11f * s;
        float ty = r.Y + (headH - canvas.Renderer.LineHeight(px)) * 0.5f;
        string label = Loc.Tr("Count grade") + ":";
        float labelW = canvas.Renderer.DrawText(label, r.X, ty, px, canvas.Tokens.GreyedBright);

        string summary = effGrade < 0 ? Loc.Tr("Any") : ShopQuality.FilterLabel(itemType, effGrade, effExact);
        var summaryCol = effGrade >= 0 ? MeitouInventoryWindows.ItemQualityColour(effGrade) : canvas.Tokens.Main;
        float sumX = r.X + labelW + 6f * s;

        bool canToggleExact = effGrade >= 0 && effGrade < ShopQuality.MaxGrade;
        float toggleW = canToggleExact ? 78f * s : 0f;
        float sumMaxW = MathF.Max(20f, r.X + r.Width - toggleW - (canToggleExact ? 6f * s : 0f) - sumX);
        canvas.Renderer.DrawText(canvas.Renderer.FitText(summary, sumMaxW, px), sumX, ty, px, summaryCol);

        if (canToggleExact)
        {
            var toggleR = new UiRect(r.X + r.Width - toggleW, r.Y, toggleW, headH);
            string modeLabel = effExact ? Loc.Tr("Exact only") : Loc.Tr("or higher");
            if (canvas.ForgedButton(KitMotion.Id(0x74F8u), toggleR, modeLabel, selected: effExact, fontSize: 10f, uppercase: false))
            {
                _stockGrade = effGrade;
                _exactGrade = !effExact;
            }
        }

        float rowY = r.Y + headH + 3f * s;
        const int tierCount = 7;
        float gap = 3f * s;
        float btnW = (r.Width - gap * (tierCount - 1)) / tierCount;
        float btnPx = 9.5f * s;
        var tokens = canvas.Tokens;

        for (int i = 0; i < tierCount; i++)
        {
            sbyte grade = (sbyte)(i - 1);
            var btnR = new UiRect(r.X + i * (btnW + gap), rowY, btnW, btnH);
            string text = grade < 0
                ? Loc.Tr("Any")
                : itemType == FcsRecordType.Weapon ? ShopQuality.WeaponGradeName(grade) : Loc.Tr(ArmourTooltip.GradeNames[grade]);
            var (hovered, _, clicked, _, _) = canvas.Input.Interact(KitMotion.Id(0x74FAu, i), btnR, text);
            if (clicked)
            {
                if (grade < 0)
                {
                    _stockGrade = CraftBillSettings.AnyStockGrade;
                    _exactGrade = false;
                }
                else
                {
                    _stockGrade = grade;
                    _exactGrade = option.Kind == CraftKind.Weapon || effExact;
                }
            }

            bool active = effGrade == grade;
            var accent = grade >= 0 ? MeitouInventoryWindows.ItemQualityColour(grade) : tokens.PaperLight;
            var fill = active
                ? Vector4.Lerp(tokens.Plate, accent, 0.24f) with { W = 0.94f }
                : hovered
                    ? Vector4.Lerp(tokens.Plate, tokens.Paper, 0.22f) with { W = 0.85f }
                    : tokens.WellFill with { W = 0.72f };
            var rim = active
                ? accent with { W = 0.90f }
                : hovered
                    ? tokens.BrassLight with { W = 0.65f }
                    : tokens.PlateRim with { W = 0.50f };
            var ink = active
                ? accent
                : hovered
                    ? tokens.PaperLight
                    : grade >= 0 ? Vector4.Lerp(tokens.GreyedBright, accent, 0.55f) : tokens.GreyedBright;

            canvas.Renderer.Rect(btnR, fill, 3f * s, rim);
            canvas.DrawCenteredText(canvas.Renderer.FitText(text, MathF.Max(8f, btnR.Width - 4f * s), btnPx), btnR, btnPx, ink);
        }

        return headH + 3f * s + btnH;
    }

    /// <summary>
    /// Draws the available and required amounts for the item records actually used by the recipe.
    /// </summary>
    static void DrawIngredients(KitCanvas canvas, PlayerInterface player, CraftView craft, CraftOptionView? option, UiRect r, float s)
    {
        MeitouPanelHelpers.DrawSectionHeader(canvas, Loc.Tr("Ingredients"), new UiRect(r.X, r.Y, r.Width, 21f * s), s);
        var paper = new UiRect(r.X, r.Y + 22f * s, r.Width, r.Height - 22f * s);
        canvas.PaperCard(paper, 5f, dropShadow: false);
        if (option is null) return;

        DrawMaterialRows(canvas, player, craft, option, paper, IngredientScrollId, null, s);
    }

    /// <summary>
    /// Shows total materials and estimated crafting time for the bill's remaining work.
    /// </summary>
    void DrawTotals(KitCanvas canvas, PlayerInterface player, CraftView craft, CraftBill bill, CraftOptionView? option, UiRect r, float s)
    {
        var preview = new CraftBillSettings(_name, _fixed, _stockMode ? _target : null, _useResume ? _resume : null)
        {
            StockGrade = _stockGrade,
            ExactGrade = _exactGrade,
        };
        int currentStock = option?.Product is { } product
            ? CraftBillSettings.CountStock(craft.BaseStock, craft.GradedStock, option.Kind, product.Record, option.Level, preview)
            : 0;
        int units = RemainingUnits(_stockMode, _fixed, _initial.Remaining, bill.Settings.Remaining, _target, currentStock);
        string title = Loc.Tr("Bill total ({1,num})", units);
        MeitouPanelHelpers.DrawSectionHeader(canvas, title, new UiRect(r.X, r.Y, r.Width, 21f * s), s);
        var paper = new UiRect(r.X, r.Y + 22f * s, r.Width, r.Height - 22f * s);
        canvas.PaperCard(paper, 5f, dropShadow: false);
        if (option is null) return;

        float timeHeight = MathF.Min(24f * s, paper.Height * 0.5f);
        DrawMaterialRows(canvas, player, craft, option, paper with { Height = paper.Height - timeHeight }, TotalsScrollId, units, s);
        float timeY = paper.Y + paper.Height - timeHeight;
        float pad = 8f * s;
        var ink = MeitouPanelHelpers.PaperInkFor(canvas.Tokens, null);
        canvas.Renderer.Rect(new UiRect(paper.X + pad, timeY, paper.Width - 2 * pad, MathF.Max(1f, s)), MaterialSeparator);
        string time = Loc.Format("{1,num} hrs", Math.Round((double)option.Hours * units, 2));
        float px = 12f * s;
        float textY = timeY + (timeHeight - canvas.Renderer.LineHeight(px)) * 0.5f;
        MeitouPanelHelpers.DrawLabelValue(canvas, Loc.Tr("Time"), time, ink, ink, paper.X + pad, paper.Width - 2 * pad, textY, px, s);
    }

    /// <summary>
    /// Uses the live countdown until the draft edits it. Stock bills show the current deficit to their target.
    /// </summary>
    internal static int RemainingUnits(bool stockMode, int fixedAmount, int initialAmount, int liveAmount, int stockTarget, int currentStock) =>
        stockMode ? Math.Max(0, stockTarget - currentStock) : fixedAmount == initialAmount ? liveAmount : fixedAmount;

    /// <summary>
    /// Shares the ingredient artwork, striping and scrolling between per-item and total quantities.
    /// </summary>
    static void DrawMaterialRows(KitCanvas canvas, PlayerInterface player, CraftView craft, CraftOptionView option,
        UiRect paper, ulong scrollId, int? units, float s)
    {
        var rows = Inset(paper, 6f * s);
        if (rows.Height <= 0f) return;

        float rowHeight = 37f * s;
        int inputCount = Math.Min(option.Inputs.Count, option.IngredientRecords.Count);
        var materials = Enumerable.Range(0, inputCount)
            .GroupBy(i => option.IngredientRecords[i], StringComparer.Ordinal)
            .Select(indices => (
                Record: indices.Key,
                Name: option.Inputs[indices.First()].Name,
                Quantity: indices.Sum(i => (double)(decimal)option.Inputs[i].PerItem)))
            .ToArray();
        float contentHeight = materials.Length * rowHeight;
        float scroll = canvas.Input.Scroll(scrollId, paper, contentHeight, viewHeight: rows.Height, barPadY: 6f * s, barHitW: 14f * s);
        var ink = MeitouPanelHelpers.PaperInkFor(canvas.Tokens, null);
        var insufficient = MeitouPanelHelpers.PaperInkFor(canvas.Tokens, PlayerInterface.BadColour);
        var stripe = UiTokens.Rgba(88, 91, 96, 0.15f);

        canvas.Renderer.PushClip(rows);
        for (int i = 0; i < materials.Length; i++)
        {
            var row = rows with { Y = rows.Y + i * rowHeight - scroll, Height = rowHeight };
            if (row.Y + row.Height <= rows.Y || row.Y >= rows.Y + rows.Height) continue;

            if (i % 2 == 1) canvas.Renderer.Rect(row, stripe);
            if (i > 0) canvas.Renderer.Rect(row with { Height = MathF.Max(1f, s) }, MaterialSeparator);

            var (record, name, quantity) = materials[i];
            int stock = craft.BaseStock.GetValueOrDefault(record);
            var icon = new UiRect(row.X + 5f * s, row.Y + 5f * s, 27f * s, 27f * s);
            MeitouPanelHelpers.TryDrawItemIcon(canvas, player, record, "", "", icon);

            float textX = icon.X + icon.Width + 7f * s;
            float textWidth = MathF.Max(0f, row.X + row.Width - textX - 13f * s);
            float px = 12f * s;
            float textY = row.Y + (row.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
            double required = quantity * (units ?? 1);
            string amount = units.HasValue ? Loc.Format("{1,num}", required) : Loc.Format("({1,num} / {2,num})", stock, required);
            MeitouPanelHelpers.DrawLabelValue(canvas, name, amount, ink, stock < required ? insufficient : ink, textX, textWidth, textY, px, s);
        }
        canvas.Renderer.PopClip();
        canvas.Scrollbar(scrollId, paper, contentHeight, rows.Height, insetRight: 4f, padY: 6f);
    }

    /// <summary>
    /// One radio row, with the marker at the right edge.
    /// </summary>
    static bool Radio(KitCanvas canvas, ulong id, UiRect r, UiRect amount, string label, bool selected, float s)
    {
        float width = Math.Max(0, amount.X - r.X - 7f * s);
        var caption = new UiRect(r.X, r.Y, width, r.Height);
        var (hovered, _, labelClicked, _, _) = canvas.Input.Interact(id, caption, label, focusable: true);
        string fitted = canvas.Renderer.FitText(label, width, 12f * s);
        canvas.Renderer.DrawText(fitted, r.X + 4f * s, r.Y + 4f * s, 12f * s, hovered ? canvas.Tokens.PaperLight : canvas.Tokens.Main);
        float size = 14f * s;
        var circle = new UiRect(r.X + r.Width - size - 4f * s, r.Y + (r.Height - size) * 0.5f, size, size);
        bool clicked = canvas.Input.Interact(id + 1, circle, label, focusable: false).Clicked;
        canvas.Renderer.RadioIndicator(circle, canvas.Tokens.BrassLight, selected);

        return clicked || labelClicked;
    }

    /// <summary>
    /// Draws a numeric text box and two step buttons, clamping all inputs to the eligible range.
    /// </summary>
    static int Number(KitCanvas canvas, ulong id, UiRect r, int value, int max, float s)
    {
        float step = 22f * s;
        var field = r with { Width = r.Width - 2 * step - 6f * s };
        var down = new UiRect(field.X + field.Width + 3f * s, r.Y, step, r.Height);
        var up = down with { X = down.X + step + 3f * s };
        var text = MeitouPanelHelpers.DrawSearchBox(canvas, id, id + 1, field,
            value.ToString(CultureInfo.InvariantCulture), "0", s, showSearchIcon: false);
        if (canvas.Input.EditingId != id && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int entered))
            value = entered;

        if (canvas.ForgedChevronButton(id + 2, down, up: false) && value > 0) value--;
        if (canvas.ForgedChevronButton(id + 3, up, up: true) && value < max) value++;
        return Math.Clamp(value, 0, max);
    }
}
