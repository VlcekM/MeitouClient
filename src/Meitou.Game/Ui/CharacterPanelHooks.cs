namespace Meitou.Game.Ui;

/// <summary>
/// A line an extension adds to the HUD's character panel under its stats lines (<see cref="UiRegistration.AddCharacterPanelLines"/>):
/// <paramref name="Label"/> in the stats labels' column; <paramref name="Value"/> (null or blank: none) in their value column, as text, over a bar
/// filled by <paramref name="Bar"/> (0 to 1; null: no bar), or as the caption of a button there when the line has a <paramref name="Press"/>; a line
/// with a press and no value is one button across the line, captioned with the label. A line with a press draws no bar. <paramref name="Tooltip"/>
/// (null: none) shows over the line. A press runs on the host's thread and changes the world only by queueing commands.
/// </summary>
public sealed record UiCharacterLine(string Label, string? Value = null, float? Bar = null, string? Tooltip = null, Action? Press = null)
{
    /// <summary>
    /// The smallest <see cref="TextScale"/>: half the stats lines' size.
    /// </summary>
    public const float MinTextScale = 0.5f;

    /// <summary>
    /// The largest <see cref="TextScale"/>: three times the stats lines' size.
    /// </summary>
    public const float MaxTextScale = 3;

    /// <summary>
    /// The line's colours and icon (<see cref="UiLineStyle"/>); null: the panel's own look.
    /// </summary>
    public UiLineStyle? Style { get; init; }

    /// <summary>
    /// The line is a divider: a rule across its row in the stats labels' colour (or <see cref="UiLineStyle.Label"/>), between the game's stats and
    /// the lines after it; its label may be empty and its value, bar, tooltip and press are not used.
    /// </summary>
    public bool Divider { get; init; }

    /// <summary>
    /// The size of the line's texts (label, value, a button's caption) against the stats lines' (1, the default), from
    /// <see cref="MinTextScale"/> to <see cref="MaxTextScale"/> (clamped; not finite: 1). Smaller text may go below the HUD's minimum text size
    /// (to 8 pixels); larger text makes the line's row as much taller.
    /// </summary>
    public float TextScale { get; init; } = 1;
}

/// <summary>
/// A status an extension gives a character (<see cref="UiRegistration.AddCharacterStatus"/>). With a <paramref name="Label"/>, a status of its own for
/// a character the game gives none: shown in the HUD's bounty panel as the game shows "Slave" or "Kidnapped", the label in the Title colour and
/// <paramref name="Value"/> (null or blank: none) in the Main colour beside it, with <paramref name="Tooltip"/> (null: none) over the panel. With an
/// empty label (<see cref="Beside(string?)"/>), only a value beside a game status that has none of its own ("Slave", "Leader"), next to the other
/// extensions' values, with <paramref name="Tooltip"/> under the game status's own.
/// </summary>
public sealed record UiCharacterStatus(string Label, string? Value = null, string? Tooltip = null)
{
    /// <summary>
    /// A value shown beside a game status that has none of its own (an empty <see cref="Label"/>).
    /// </summary>
    public static UiCharacterStatus Beside(string? value) => new("", value);

    /// <summary>
    /// A value shown beside a game status that has none of its own, explained by <paramref name="tooltip"/> under the status's tooltip: a row per
    /// line, a tab between a row's label and its value.
    /// </summary>
    public static UiCharacterStatus Beside(string? value, string? tooltip) => new("", value, tooltip);

    /// <summary>
    /// Whether it is only a value beside the game's status (its label is empty).
    /// </summary>
    public bool IsBeside => Label.Length == 0;
}

/// <summary>
/// A button an extension adds beside the character's jobs list (<see cref="UiRegistration.AddJobPanelButtons"/>): its caption, its tooltip (null:
/// none) and what pressing it does (on the host's thread; it changes the world only by queueing commands).
/// </summary>
public sealed record UiJobButton(string Caption, string? Tooltip, Action Press)
{
    /// <summary>
    /// The button shows lit (the skin's selected state), as for the tab a character is on.
    /// </summary>
    public bool Lit { get; init; }

    /// <summary>
    /// The MyGUI skin the button is drawn with instead of the game's neutral <c>Kenshi_Button1Skin</c> (a skin the interface's resources hold); null
    /// or an unknown skin: the neutral one.
    /// </summary>
    public string? Skin { get; init; }

    /// <summary>
    /// A press plays no click (the mod plays one itself when it wants, <c>ModContext.PostInterfaceSound</c>).
    /// </summary>
    public bool Silent { get; init; }

    /// <summary>
    /// The caption's colour and an icon (a marker) before it (<see cref="UiLineStyle"/>: <c>Label</c> and <c>Icon</c>; <c>Value</c> unused); null:
    /// the panel's look.
    /// </summary>
    public UiLineStyle? Style { get; init; }
}

/// <summary>
/// How the job panel buttons are placed (<see cref="UiRegistration.AddJobPanelButtons(Func{UiCharacterContext, IEnumerable{UiJobButton}}, UiJobButtonLayout)"/>).
/// </summary>
public enum UiJobButtonArrangement
{
    /// <summary>
    /// In rows above the jobs list, which starts that many job rows lower.
    /// </summary>
    Rows,

    /// <summary>
    /// In columns left of the jobs list, which starts that many columns further right.
    /// </summary>
    Columns,
}

/// <summary>
/// The job panel buttons' layout: <paramref name="Arrangement"/>, at most <paramref name="PerLine"/> buttons in a row (or a column; 1 to
/// <see cref="CharacterPanelHooks.MaxButtons"/>), and for columns each column's width in job rows (<paramref name="ColumnWidth"/>, 0.5 to 6).
/// </summary>
public sealed record UiJobButtonLayout(UiJobButtonArrangement Arrangement = UiJobButtonArrangement.Rows, int PerLine = 4, float ColumnWidth = 1.5f)
{
    /// <summary>
    /// One row above the list, four buttons wide (the layout without a mod's choice).
    /// </summary>
    public static UiJobButtonLayout Default { get; } = new();

    /// <summary>
    /// The layout as used: <see cref="PerLine"/> and <see cref="ColumnWidth"/> clamped (a width not finite is the default's), an unknown
    /// arrangement rows.
    /// </summary>
    internal UiJobButtonLayout Clamped() => new(
        Enum.IsDefined(Arrangement) ? Arrangement : UiJobButtonArrangement.Rows,
        Math.Clamp(PerLine, 1, CharacterPanelHooks.MaxButtons),
        float.IsFinite(ColumnWidth) ? Math.Clamp(ColumnWidth, 0.5f, 6) : Default.ColumnWidth);
}

/// <summary>
/// What an extension's character panel lines and job panel buttons get: the character the panel shows, the snapshot it is laid out from, the tick
/// read when asked, and the command queue, through which a press changes the world.
/// </summary>
public sealed class UiCharacterContext(Simulation.CharacterSnapshot character, Simulation.WorldSnapshot snapshot, Func<long> tick,
    Action<Simulation.SimCommand> enqueue)
{
    /// <summary>
    /// The character the panel shows: its skills (<see cref="Simulation.CharacterSnapshot.AllSkills"/>), XP multipliers, jobs, orders and faction.
    /// </summary>
    public Simulation.CharacterSnapshot Character { get; } = character;

    /// <summary>
    /// The character's id, which commands name it by.
    /// </summary>
    public Simulation.CharacterId Id => Character.Id;

    /// <summary>
    /// The character's name.
    /// </summary>
    public string Name => Character.Name;

    /// <summary>
    /// The snapshot the panel is laid out from (the one on screen).
    /// </summary>
    public Simulation.WorldSnapshot Snapshot { get; } = snapshot;

    /// <summary>
    /// The world's tick now, for a command's <see cref="Simulation.SimCommand.Tick"/>.
    /// </summary>
    public long Tick => tick();

    /// <summary>
    /// Queues a command for the world.
    /// </summary>
    public void Enqueue(Simulation.SimCommand command) => enqueue(command);
}

/// <summary>
/// The extensions' character panel line and job panel button sources (docs/modding.md "Character panel lines and job panel buttons"), with the
/// town panel lines' limits, cuts and fault rules.
/// </summary>
sealed class CharacterPanelHooks
{
    /// <summary>
    /// The most lines the extensions together add to the character panel.
    /// </summary>
    public const int MaxLines = 4;

    /// <summary>
    /// The most buttons the extensions together add beside the jobs list.
    /// </summary>
    public const int MaxButtons = 9;

    /// <summary>
    /// The most values the extensions together put beside a game status.
    /// </summary>
    public const int MaxStatusValues = 8;

    /// <summary>
    /// The characters the values beside a game status share on the status's row (a first value longer than this keeps the row to itself).
    /// </summary>
    public const int SharedStatusText = 24;

    /// <summary>
    /// What stands between two values on the status's row.
    /// </summary>
    const string ValueGap = "  ";

    /// <summary>
    /// Wraps an extension's press (its owner, what it is, the press) so a throw is reported and a removed extension's press does nothing.
    /// </summary>
    internal delegate Action PressGuard(string owner, string what, Action press);

    /// <summary>
    /// Diagnostic texts for extensions' own character statuses.
    /// </summary>
    static readonly UiHookDiagnostic OwnStatusDiagnostic = new("statuses")
    {
        Cut = static () =>
            new InvalidOperationException("The panel holds 1 statuses of all extensions together; the rest are left out."),
    };

    /// <summary>
    /// Diagnostic texts for values beside the game's character status.
    /// </summary>
    static readonly UiHookDiagnostic StatusValueDiagnostic = new("status values")
    {
        Cut = static () =>
            new InvalidOperationException($"The panel holds {MaxStatusValues} status values of all extensions together; the rest are left out."),
    };

    /// <summary>
    /// The line sources, with their owners, in registration order.
    /// </summary>
    readonly List<(string Owner, Func<UiCharacterContext, IEnumerable<UiCharacterLine>> Source)> _lines = [];

    /// <summary>
    /// The button sources, with their owners, in registration order.
    /// </summary>
    readonly List<(string Owner, Func<UiCharacterContext, IEnumerable<UiJobButton>> Source)> _buttons = [];

    /// <summary>
    /// The status sources, with their owners, in registration order (each gives at most one status: a labelled one of the extension's own, or a
    /// value beside the game's, <see cref="UiCharacterStatus.IsBeside"/>); <c>ValueOnly</c> marks a source that gives values only
    /// (<see cref="UiRegistration.AddCharacterStatusValue"/>), never asked for a status of its own.
    /// </summary>
    readonly List<(string Owner, Func<UiCharacterContext, UiCharacterStatus?> Source, bool ValueOnly)> _statuses = [];

    /// <summary>
    /// The layouts the button sources asked for, with their owners, in registration order; the first is used.
    /// </summary>
    readonly List<(string Owner, UiJobButtonLayout Layout)> _layouts = [];

    /// <summary>
    /// The extensions (and what of theirs) left out past a limit, each reported once.
    /// </summary>
    readonly HashSet<(string Owner, string What)> _cut = [];

    /// <summary>
    /// Whether any extension adds character panel lines.
    /// </summary>
    public bool AnyLines => _lines.Count > 0;

    /// <summary>
    /// Whether any extension adds job panel buttons.
    /// </summary>
    public bool AnyButtons => _buttons.Count > 0;

    /// <summary>
    /// Whether any extension gives statuses or status values (any source may give a value).
    /// </summary>
    public bool AnyStatuses => _statuses.Count > 0;

    /// <summary>
    /// Whether any extension may give a status of its own (a source that is not values only).
    /// </summary>
    public bool AnyOwnStatuses => _statuses.Exists(s => !s.ValueOnly);

    /// <summary>
    /// Adds <paramref name="owner"/>'s line source.
    /// </summary>
    public void AddLines(string owner, Func<UiCharacterContext, IEnumerable<UiCharacterLine>> source) => _lines.Add((owner, source));

    /// <summary>
    /// Adds <paramref name="owner"/>'s status source (<paramref name="valueOnly"/>: it gives values beside the game's status only); null is none.
    /// </summary>
    public void AddStatus(string owner, Func<UiCharacterContext, UiCharacterStatus?> source, bool valueOnly = false) =>
        _statuses.Add((owner, source, valueOnly));

    /// <summary>
    /// Adds <paramref name="owner"/>'s button source.
    /// </summary>
    public void AddButtons(string owner, Func<UiCharacterContext, IEnumerable<UiJobButton>> source, UiJobButtonLayout? layout = null)
    {
        _buttons.Add((owner, source));
        if (layout is not null) _layouts.Add((owner, layout.Clamped()));
    }

    /// <summary>
    /// The buttons' layout: the first registered source's that gave one, else <see cref="UiJobButtonLayout.Default"/>.
    /// </summary>
    public UiJobButtonLayout ButtonLayout => _layouts.Count > 0 ? _layouts[0].Layout : UiJobButtonLayout.Default;

    /// <summary>
    /// Removes <paramref name="owner"/>'s sources.
    /// </summary>
    public void Remove(string owner)
    {
        _lines.RemoveAll(s => s.Owner == owner);
        _buttons.RemoveAll(s => s.Owner == owner);
        _statuses.RemoveAll(s => s.Owner == owner);
        _layouts.RemoveAll(l => l.Owner == owner);
    }

    /// <summary>
    /// The lines for <paramref name="context"/> (<see cref="Collect"/>): a label needed, a bar finite; label and value on one line and cut, a blank
    /// value none, the bar clamped to 0..1, the tooltip cut, the press guarded.
    /// </summary>
    public IReadOnlyList<UiCharacterLine> Lines(UiCharacterContext context, PressGuard guard, Action<UiDiagnostic>? report) =>
        Collect(_lines, context, MaxLines, "character panel lines", ValidLine, (owner, l) => ShownLine(owner, l, guard), report);

    /// <summary>
    /// The buttons for <paramref name="context"/> (<see cref="Collect"/>): a caption and a press needed; the caption on one line and cut, the tooltip
    /// cut, the press guarded.
    /// </summary>
    public IReadOnlyList<UiJobButton> Buttons(UiCharacterContext context, PressGuard guard, Action<UiDiagnostic>? report) =>
        Collect(_buttons, context, MaxButtons, "job panel buttons", ValidButton, (owner, b) => ShownButton(owner, b, guard), report);

    /// <summary>
    /// The values beside the game's status for <paramref name="context"/> (<see cref="OfKind"/>): every source's value-only status with a value, on
    /// one line and cut, the tooltip cut; at most <see cref="MaxStatusValues"/>.
    /// </summary>
    public IReadOnlyList<UiCharacterStatus> StatusValues(UiCharacterContext context, Action<UiDiagnostic>? report) =>
        Statuses(context, own: false, MaxStatusValues, report);

    /// <summary>
    /// The status of an extension's own for <paramref name="context"/> (<see cref="Statuses"/>): the first source's labelled status, label and value
    /// on one line and cut, a blank value none, the tooltip cut; null for none.
    /// </summary>
    public UiCharacterStatus? OwnStatus(UiCharacterContext context, Action<UiDiagnostic>? report) =>
        Statuses(context, own: true, 1, report) is [var first, ..] ? first : null;

    /// <summary>
    /// The text beside the game's status for the extensions' <paramref name="values"/> (<see cref="OnRow"/>); null for none.
    /// </summary>
    public static string? ValueText(IReadOnlyList<UiCharacterStatus> values)
    {
        int onRow = OnRow(values);
        if (onRow == 0) return null;
        if (onRow == 1) return values[0].Value;

        return string.Join(
            ValueGap,
            values
                .Take(onRow)
                .Select(static v => v.Value));
    }

    /// <summary>
    /// The rows the extensions' <paramref name="values"/> add under the game status's tooltip: each one with a tooltip, or without room on the
    /// status's row, as the value in the Title colour, then its tooltip's lines in Main (a tab parts a line's label and value).
    /// </summary>
    public static List<(string Key, string Value)> ValueRows(IReadOnlyList<UiCharacterStatus> values)
    {
        if (values.Count == 0) return [];

        var rows = new List<(string Key, string Value)>();
        int onRow = OnRow(values);

        for (int i = 0; i < values.Count; i++)
        {
            bool explained = !string.IsNullOrWhiteSpace(values[i].Tooltip);
            if (!explained && i < onRow) continue;

            rows.Add((TooltipRuntime.TitleTag + values[i].Value, ""));

            if (!explained) continue;

            string[] lines = values[i].Tooltip!.ReplaceLineEndings("\n").Split('\n');
            rows.AddRange(lines.Select(TooltipRow));
        }

        return rows;
    }

    /// <summary>
    /// The first <paramref name="max"/> statuses of the kind asked for (<paramref name="own"/>: labelled, else values beside the game's) the sources
    /// give for <paramref name="context"/>, in registration order, as the panel shows them; a later source's is left out and reported once.
    /// A value-only source is not asked for a labelled status; an answer of the other kind is passed over. A source that throws, or gives a label of
    /// blanks, is reported once under its own kind and dropped (a copy of the sources is walked, so a source may register or dispose).
    /// </summary>
    List<UiCharacterStatus> Statuses(UiCharacterContext context, bool own, int max, Action<UiDiagnostic>? report)
    {
        var cutDiagnostic = own ? OwnStatusDiagnostic : StatusValueDiagnostic;
        var shown = new List<UiCharacterStatus>();
        UiHookSources.Walk(_statuses, static e => e.Owner,
            static e => e.ValueOnly ? StatusValueDiagnostic.Operation : OwnStatusDiagnostic.Operation,
            report, entry =>
            {
                if (own && entry.ValueOnly) return;

                var status = entry.Source(context);
                if (status is { IsBeside: false } && string.IsNullOrWhiteSpace(status.Label))
                    throw new InvalidOperationException("Invalid status: a label needs its text (an empty label gives a value only).");

                if (!OfKind(status, own)) return;
                if (shown.Count < max) shown.Add(ShownStatus(status!));
                else UiHookSources.ReportCut(_cut, entry.Owner, cutDiagnostic, report);
            });

        return shown;
    }

    /// <summary>
    /// How many of <paramref name="values"/> the status's row shows: the first, then each next one while they share
    /// <see cref="SharedStatusText"/> characters. The rest are named in the tooltip (<see cref="ValueRows"/>).
    /// </summary>
    static int OnRow(IReadOnlyList<UiCharacterStatus> values)
    {
        int count = 0;
        int length = 0;

        foreach (var status in values)
        {
            length += status.Value!.Length + (count > 0 ? ValueGap.Length : 0);
            if (count > 0 && length > SharedStatusText) break;

            count++;
        }

        return count;
    }

    /// <summary>
    /// A tooltip line's label and value (after its first tab; none without one), each in Main unless it starts with a colour tag of its own.
    /// </summary>
    static (string Key, string Value) TooltipRow(string line)
    {
        int tab = line.IndexOf('\t');
        return tab < 0 ? (Toned(line), "") : (Toned(line[..tab]), Toned(line[(tab + 1)..]));
    }

    /// <summary>
    /// <paramref name="text"/> in Main unless it is empty or starts with a colour tag.
    /// </summary>
    static string Toned(string text) =>
        text.Length == 0 || UiTooltips.SplitTag(text).Text.Length < text.Length ? text : TooltipRuntime.MainTag + text;

    /// <summary>
    /// Whether <paramref name="status"/> is one the query for <paramref name="own"/> statuses takes: labelled, or value-only with a value.
    /// </summary>
    static bool OfKind(UiCharacterStatus? status, bool own) =>
        status is not null && (own ? !status.IsBeside : status.IsBeside && !string.IsNullOrWhiteSpace(status.Value));

    /// <summary>
    /// <paramref name="status"/> as the panel shows it.
    /// </summary>
    static UiCharacterStatus ShownStatus(UiCharacterStatus status)
    {
        string? value = string.IsNullOrWhiteSpace(status.Value) ? null : UiHost.OneLine(status.Value);
        string label = status.IsBeside ? "" : UiHost.OneLine(status.Label);
        return new UiCharacterStatus(label, value, Tooltip(status.Tooltip));
    }

    /// <summary>
    /// Whether a line has a label (or is a divider) and, when it has a bar, a finite one.
    /// </summary>
    static bool ValidLine(UiCharacterLine? l) =>
        l is not null && (l.Divider || !string.IsNullOrWhiteSpace(l.Label)) && (l.Bar is not { } bar || float.IsFinite(bar));

    /// <summary>
    /// Whether a button has a caption and a press.
    /// </summary>
    static bool ValidButton(UiJobButton? b) => b is not null && !string.IsNullOrWhiteSpace(b.Caption) && b.Press is not null;

    /// <summary>
    /// <paramref name="line"/> as the panel shows it.
    /// </summary>
    static UiCharacterLine ShownLine(string owner, UiCharacterLine line, PressGuard guard)
    {
        if (line.Divider) return new UiCharacterLine("") { Divider = true, Style = UiLineStyle.Shown(line.Style) };

        string label = UiHost.OneLine(line.Label);
        string? value = string.IsNullOrWhiteSpace(line.Value) ? null : UiHost.OneLine(line.Value);
        float? bar = line.Bar is { } b ? Math.Clamp(b, 0, 1) : null;
        var press = line.Press is null ? null : guard(owner, "character panel line " + label, line.Press);
        float scale = float.IsFinite(line.TextScale) ? Math.Clamp(line.TextScale, UiCharacterLine.MinTextScale, UiCharacterLine.MaxTextScale) : 1;
        return new UiCharacterLine(label, value, bar, Tooltip(line.Tooltip), press) { Style = UiLineStyle.Shown(line.Style), TextScale = scale };
    }

    /// <summary>
    /// <paramref name="button"/> as the panel shows it.
    /// </summary>
    static UiJobButton ShownButton(string owner, UiJobButton button, PressGuard guard)
    {
        string caption = UiHost.OneLine(button.Caption);
        return new UiJobButton(caption, Tooltip(button.Tooltip), guard(owner, "job panel button " + caption, button.Press))
        {
            Lit = button.Lit,
            Skin = string.IsNullOrWhiteSpace(button.Skin) ? null : button.Skin,
            Silent = button.Silent,
            Style = UiLineStyle.Shown(button.Style),
        };
    }

    /// <summary>
    /// A tooltip cut to <see cref="UiHost.MaxTownLineTooltip"/> characters; null for none.
    /// </summary>
    static string? Tooltip(string? tooltip) => tooltip is null ? null : UiHost.Cut(tooltip, UiHost.MaxTownLineTooltip);

    /// <summary>
    /// The items of <paramref name="sources"/> for <paramref name="context"/>, in registration order, at most <paramref name="max"/> of all sources
    /// together (a copy of the sources is walked, so a source may register or dispose). A source that throws, or gives an item
    /// <paramref name="valid"/> refuses, is reported once and dropped; one whose items pass the limit keeps those that fit, the rest left out and
    /// reported once.
    /// </summary>
    List<T> Collect<T>(List<(string Owner, Func<UiCharacterContext, IEnumerable<T>> Source)> sources, UiCharacterContext context, int max,
        string what, Func<T?, bool> valid, Func<string, T, T> shown, Action<UiDiagnostic>? report)
    {
        var diagnostic = new UiHookDiagnostic(what)
        {
            Invalid = () => new InvalidOperationException($"Invalid {what}: each needs its text (and a finite bar, a press)."),
            Cut = () => new InvalidOperationException($"The panel holds {max} {what} of all extensions together; the rest are left out."),
        };
        return UiHookSources.Collect(sources, context, max, diagnostic, valid, shown, _cut, report);
    }
}
