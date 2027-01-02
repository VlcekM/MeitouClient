using System.Globalization;
using Meitou.Data.Ui;
using Meitou.Game.Title;
using Meitou.Game.Ui;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// The Server rules page of the Multiplayer window (docs/replication.md "Host and join"): the list of <see cref="ServerRules"/> applicable to the
/// chosen mode with each rule's value, and under it the selected rule's hint and its switch or box. Both UIs show this state: the Faithful one binds
/// the widgets of <see cref="MultiplayerLayouts.Dialog"/>, the Meitou one draws it (<see cref="MeitouMultiplayerWindow"/>).
/// </summary>
sealed class ServerRulesPage(MultiplayerDialog dialog, PlayerInterface player)
{
    #region State

    /// <summary>
    /// The page's widgets: the list, the selected rule's hint, its switch, and its box with the box's label.
    /// </summary>
    internal const string ListName = "RulesList", HintLabel = "lbRuleHint", SwitchButton = "RuleSwitchButton", ValueLabel = "lbRuleValue",
        ValueBox = "RuleValueEdit";

    /// <summary>
    /// The widgets only this page shows.
    /// </summary>
    internal static readonly string[] Widgets = [ListName, HintLabel, SwitchButton, ValueLabel, ValueBox];

    /// <summary>
    /// The selected rule's key.
    /// </summary>
    string _selected = ServerRules.All[0].Key;

    /// <summary>
    /// The settings the rules are kept in (the window's).
    /// </summary>
    internal MultiplayerSettings Settings => dialog.Settings;

    /// <summary>
    /// The selected rule.
    /// </summary>
    internal ServerRule Selected => ServerRules.All.First(rule => rule.Key == _selected);

    /// <summary>
    /// Whether <paramref name="rule"/> applies to the mode the Host page has chosen.
    /// </summary>
    internal bool Live(ServerRule rule) => ServerRules.Applies(rule, dialog.HostedMode);

    /// <summary>
    /// Whether the switch <paramref name="rule"/> is on.
    /// </summary>
    internal bool IsOn(ServerRule rule) => ServerRules.Value(dialog.Settings, rule) == ServerRules.On;

    /// <summary>
    /// The selected option index for a choice <paramref name="rule"/>.
    /// </summary>
    internal int ChoiceIndex(ServerRule rule)
    {
        if (rule.Choices is not { Count: > 0 } choices) return 0;

        string current = ServerRules.Value(dialog.Settings, rule);
        if (current.Length == 0) current = rule.DefaultFor(dialog.HostedMode);

        for (int i = 0; i < choices.Count; i++)
            if (choices[i].Value == current) return i;

        return 0;
    }

    /// <summary>
    /// What the list shows as <paramref name="rule"/>'s value: On or Off, the chosen option, or the number or text kept (the server's own default,
    /// or a dash, without one).
    /// </summary>
    internal string Shown(ServerRule rule)
    {
        if (!Live(rule)) return Loc.Tr(ServerRules.ClansOnlyText);
        if (!ServerRules.IsEnabled(dialog.Settings, rule, dialog.HostedMode)) return Loc.Tr("Off");
        if (rule.Kind == ServerRuleKind.Switch) return IsOn(rule) ? Loc.Tr("On") : Loc.Tr("Off");
        if (rule.Kind == ServerRuleKind.Choice && rule.Choices is { Count: > 0 } choices) return Loc.Tr(choices[ChoiceIndex(rule)].Label);

        string value = ServerRules.Value(dialog.Settings, rule);
        if (rule.Option == "--hub-costs")
        {
            int custom = ServerRules.CountCustomHubTiers(value);
            return custom > 0 ? Loc.Tr("{1} custom", custom) : Loc.Tr("Default");
        }

        if (value.Length > 0) return value;

        string fallback = rule.DefaultFor(dialog.HostedMode);
        return fallback.Length > 0 ? fallback : "-";
    }

    /// <summary>
    /// Whether <paramref name="rule"/> has a custom value differing from the active mode's default (the list marks it).
    /// </summary>
    internal bool IsSet(ServerRule rule) => ServerRules.IsCustom(dialog.Settings, rule, dialog.HostedMode);

    /// <summary>
    /// The selected rule's hint, with its base-game Kenshi status when applicable.
    /// </summary>
    internal string Hint(ServerRule rule)
    {
        string text = Live(rule) ? Loc.Tr(rule.Hint) : Loc.Tr("{1}: {2}", Loc.Tr(ServerRules.ClansOnlyText), Loc.Tr(rule.Hint));
        if (Live(rule) && ServerRules.BaseGameStatus(dialog.Settings, rule, dialog.HostedMode) is { } status)
            text = Loc.Tr("{1} ({2})", text, status.Label);

        return text;
    }

    #endregion

    #region Actions

    /// <summary>
    /// Shows the page as the window opens: the first rule selected, its value in the box.
    /// </summary>
    internal void Open() => Select(ServerRules.All[0].Key);

    /// <summary>
    /// Selects the rule of <paramref name="key"/> and puts its value in the box; an unknown key keeps the selection.
    /// </summary>
    internal void Select(string key)
    {
        if (ServerRules.All.FirstOrDefault(rule => rule.Key == key) is not { } rule) return;

        _selected = key;
        dialog.SetText(ValueBox, rule.Kind is ServerRuleKind.Switch or ServerRuleKind.Choice ? "" : ServerRules.Value(dialog.Settings, rule));
    }

    /// <summary>
    /// Turns <paramref name="rule"/> on or off when it is a live switch.
    /// </summary>
    internal void SetOn(ServerRule rule, bool on)
    {
        if (rule.Kind == ServerRuleKind.Switch && Live(rule)) ServerRules.Set(dialog.Settings, rule, on ? ServerRules.On : "", dialog.HostedMode);
    }

    /// <summary>
    /// Turns the selected switch on or off.
    /// </summary>
    internal void SetOn(bool on) => SetOn(Selected, on);

    /// <summary>
    /// Selects option <paramref name="index"/> for choice <paramref name="rule"/>.
    /// </summary>
    internal void SetChoice(ServerRule rule, int index)
    {
        if (rule.Kind != ServerRuleKind.Choice || !Live(rule) || rule.Choices is not { Count: > 0 } choices) return;

        string value = choices[Math.Clamp(index, 0, choices.Count - 1)].Value;
        ServerRules.Set(dialog.Settings, rule, value, dialog.HostedMode);
    }

    /// <summary>
    /// Selects option <paramref name="index"/> for the selected choice rule.
    /// </summary>
    internal void SetChoice(int index) => SetChoice(Selected, index);

    /// <summary>
    /// Sets the typed value for number or text <paramref name="rule"/>.
    /// </summary>
    internal void SetTyped(ServerRule rule, string text)
    {
        if (rule.Kind is ServerRuleKind.Switch or ServerRuleKind.Choice || !Live(rule)) return;

        if (rule == Selected) dialog.SetText(ValueBox, text);
        ServerRules.Set(dialog.Settings, rule, text, dialog.HostedMode);
    }

    /// <summary>
    /// The box was typed in: its text is the selected rule's value (checked when the game is hosted, <see cref="ServerRules.Invalid"/>).
    /// </summary>
    internal void Typed(string text) => SetTyped(Selected, text);

    /// <summary>
    /// An event of the page's widgets in the Faithful UI: a rule picked, the switch pressed, or the box typed in. False for another widget's.
    /// </summary>
    public bool Action(MyGuiEvent e)
    {
        switch (e.Widget)
        {
            case ListName when e.Action == "select": Select(e.Text); break;
            case SwitchButton when Selected.Kind == ServerRuleKind.Choice && Selected.Choices is { Count: > 0 } choices:
                SetChoice((ChoiceIndex(Selected) + 1) % choices.Count);
                break;
            case SwitchButton: SetOn(!IsOn(Selected)); break;
            case ValueBox when e.Action == "text": Typed(dialog.Text(ValueBox)); break;
            default: return false;
        }

        return true;
    }

    #endregion

    #region Bindings

    /// <summary>
    /// The page in the Faithful UI: the rules with their values, the selected rule's hint, and its switch or its box.
    /// </summary>
    public void Bind(UiBindings b)
    {
        BindList(b);
        var rule = Selected;
        b.Text[HintLabel] = Hint(rule);
        if (rule.Kind is ServerRuleKind.Switch or ServerRuleKind.Choice) BindSwitch(b, rule);
        else BindBox(b, rule);
    }

    /// <summary>
    /// The list: only the rules applicable to the chosen mode, in the rules' own order.
    /// </summary>
    void BindList(UiBindings b)
    {
        float scale = player.UiScale;
        b.Columns[ListName] = [new(Loc.Tr("Rule"), 170 * scale, MyGuiResizingPolicy.Fill), new(Loc.Tr("Value"), 150 * scale)];
        b.Sorts[ListName] = (0, true);
        var visible = ServerRules.All.Where(Live).ToList();
        if (visible.Count > 0 && visible.All(rule => rule.Key != _selected)) Select(visible[0].Key);

        var rows = visible.Select(Row).ToList();
        b.Lists[ListName] = rows;
        b.SelectedItems[ListName] = rows.FindIndex(row => row.Id == _selected);
    }

    /// <summary>
    /// The list's row of <paramref name="rule"/>, sorted by its place <paramref name="index"/> in the rules.
    /// </summary>
    UiListItem Row(ServerRule rule, int index)
    {
        string caption = Loc.Tr(rule.Caption), order = index.ToString("D3", CultureInfo.InvariantCulture);
        return new(rule.Key, caption, [caption, Shown(rule)], [order, order]);
    }

    /// <summary>
    /// The selected switch or choice: its button down while on or set, dead for a rule the chosen mode has no use for; the box hidden.
    /// </summary>
    void BindSwitch(UiBindings b, ServerRule rule)
    {
        b.Hidden.Add(ValueLabel);
        b.Hidden.Add(ValueBox);
        bool isChoice = rule.Kind == ServerRuleKind.Choice && rule.Choices is { Count: > 0 };
        string caption = isChoice ? rule.Choices![ChoiceIndex(rule)].Label : IsOn(rule) ? "On" : "Off";
        b.Text[SwitchButton] = FrontendScreens.UpperCaption(caption);
        bool selected = isChoice ? IsSet(rule) : IsOn(rule);
        b.Properties[SwitchButton] = new Dictionary<string, string> { ["StateSelected"] = selected && Live(rule) ? "true" : "false" };
        if (!Live(rule)) return;

        b.Disabled.Remove(SwitchButton);
        b.Actions[SwitchButton] = SwitchButton;
    }

    /// <summary>
    /// The selected number or text: its box under "Value" (the server's own number in brackets), hidden for a rule the chosen mode has no use
    /// for; the switch hidden.
    /// </summary>
    void BindBox(UiBindings b, ServerRule rule)
    {
        b.Hidden.Add(SwitchButton);
        if (!Live(rule))
        {
            b.Hidden.Add(ValueLabel);
            b.Hidden.Add(ValueBox);
            return;
        }

        string fallback = rule.DefaultFor(dialog.HostedMode);
        b.Text[ValueLabel] = fallback.Length > 0 ? Loc.Tr("Value (default {1})", fallback) : Loc.Tr("Value");
    }

    #endregion
}
