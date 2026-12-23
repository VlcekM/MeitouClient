using System.Diagnostics;
using System.Globalization;
using Meitou.Data.Ui;
using Meitou.Game.Host.Replica;
using Meitou.Game.Title;
using Meitou.Game.Ui;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// A server's join rules (<c>multiplayer/rules.txt</c>, docs/replication.md "Server join rules"): shown the first time a player joins a server (or
/// whenever the rules change) before the MOTD. Rules are revealed one by one with a 5-second reading pause between each rule (and 5 seconds after
/// the final rule), each rule must be individually checked, and the player must type "I understand" (in their language or English) to accept and
/// continue, or choose to leave the server. Typing <c>/rules</c> in chat reopens the rules list read-only. Drawn by
/// <see cref="MeitouServerRulesWindow"/> in the Meitou UI and from <see cref="MultiplayerLayouts.ServerRules"/> in the Faithful UI.
/// </summary>
sealed class ServerRulesPrompt(PlayerInterface player)
{
    #region State

    /// <summary>
    /// Seconds each rule stays on screen before the next rule (or final confirmation) is released.
    /// </summary>
    public const double SecondsPerRule = 5.0;

    /// <summary>
    /// Smooth fade-in duration (seconds) when a newly released rule appears.
    /// </summary>
    public const float RuleFadeDuration = 0.45f;

    /// <summary>
    /// The edit box holding the confirmation phrase (shared between the Faithful and Meitou UIs).
    /// </summary>
    internal const string TypedBox = "RulesUnderstoodEdit";

    /// <summary>
    /// The payload currently shown; null while closed.
    /// </summary>
    ServerRulesPayload? _shown;

    /// <summary>
    /// Rules hashes accepted during this connection so a server-side load or re-seat does not re-prompt.
    /// </summary>
    readonly HashSet<string> _accepted = new(StringComparer.Ordinal);

    /// <summary>
    /// Per-rule check state in mandatory mode.
    /// </summary>
    bool[] _checked = [];

    /// <summary>
    /// Timestamp (<see cref="Stopwatch.GetTimestamp"/>) when mandatory mode opened.
    /// </summary>
    long _openedAt;

    /// <summary>
    /// Selected row index in the Faithful UI list.
    /// </summary>
    int _selectedRow;

    /// <summary>
    /// True once the player clicked Leave server until the disconnect completes, preventing Poll from reopening the window.
    /// </summary>
    bool _leaving;

    /// <summary>
    /// Whether the rules window is currently open.
    /// </summary>
    public bool IsOpen => player.FaithfulScreens.IsOpen(MultiplayerLayouts.RulesScreen);

    /// <summary>
    /// Whether the window is opened read-only (via <c>/rules</c> in chat).
    /// </summary>
    internal bool ReadOnly { get; private set; }

    /// <summary>
    /// The payload currently shown; null while none is.
    /// </summary>
    internal ServerRulesPayload? Shown => _shown;

    /// <summary>
    /// The current rules list (empty when closed).
    /// </summary>
    internal IReadOnlyList<string> Rules => _shown?.Rules ?? [];

    /// <summary>
    /// Seconds elapsed since mandatory mode opened (0 while closed or read-only).
    /// </summary>
    internal double ElapsedSeconds => _shown is null || ReadOnly ? 0.0 : Stopwatch.GetElapsedTime(_openedAt).TotalSeconds;

    /// <summary>
    /// How many rules are currently visible (all in read-only mode; one released every <see cref="SecondsPerRule"/> seconds in mandatory mode).
    /// </summary>
    internal int ReleasedCount
    {
        get
        {
            int total = Rules.Count;
            if (total == 0 || ReadOnly) return total;

            return Math.Clamp(1 + (int)(ElapsedSeconds / SecondsPerRule), 1, total);
        }
    }

    /// <summary>
    /// Total reading seconds required before confirmation unlocks (<see cref="Rules"/> count times <see cref="SecondsPerRule"/>).
    /// </summary>
    internal double TotalWaitSeconds => Rules.Count * SecondsPerRule;

    /// <summary>
    /// Whether every rule has had its full 5-second reading window.
    /// </summary>
    internal bool TimerComplete => ReadOnly || ElapsedSeconds >= TotalWaitSeconds;

    /// <summary>
    /// Whole seconds remaining until the next rule releases (or until confirmation unlocks for the final rule); 0 once <see cref="TimerComplete"/>.
    /// </summary>
    internal int SecondsUntilNextStep
    {
        get
        {
            if (TimerComplete) return 0;

            int released = ReleasedCount;
            double target = released < Rules.Count ? released * SecondsPerRule : TotalWaitSeconds;
            return Math.Max(1, (int)Math.Ceiling(target - ElapsedSeconds));
        }
    }

    /// <summary>
    /// Progress (0..1) through the current 5-second reading step; 1 once <see cref="TimerComplete"/>.
    /// </summary>
    internal float StepProgress
    {
        get
        {
            if (TimerComplete) return 1f;

            double within = ElapsedSeconds % SecondsPerRule;
            return Math.Clamp((float)(within / SecondsPerRule), 0f, 1f);
        }
    }

    /// <summary>
    /// How many rules are currently checked.
    /// </summary>
    internal int CheckedCount
    {
        get
        {
            int count = 0;
            for (int i = 0; i < _checked.Length; i++)
                if (_checked[i]) count++;

            return count;
        }
    }

    /// <summary>
    /// Whether every rule has been individually checked.
    /// </summary>
    internal bool AllChecked => _checked.Length == Rules.Count && CheckedCount == Rules.Count;

    /// <summary>
    /// The confirmation phrase typed so far.
    /// </summary>
    internal string Typed
    {
        get => player.FaithfulScreens.GetText(MultiplayerLayouts.RulesScreen, TypedBox);
        set => player.FaithfulScreens.SetText(MultiplayerLayouts.RulesScreen, TypedBox, value);
    }

    /// <summary>
    /// Whether the typed text matches "I understand" (in the player's language or English).
    /// </summary>
    internal bool Understood => WarningPrompt.MatchesPhrase(Typed);

    /// <summary>
    /// Whether the player may accept and close the mandatory rules prompt.
    /// </summary>
    internal bool CanAccept => !ReadOnly && _shown is not null && TimerComplete && AllChecked && Understood;

    /// <summary>
    /// Smooth fade-in opacity (0..1) for rule <paramref name="index"/>.
    /// </summary>
    internal float RuleOpacity(int index)
    {
        if (ReadOnly) return 1f;
        if (index < 0 || index >= ReleasedCount) return 0f;

        float age = (float)(ElapsedSeconds - index * SecondsPerRule);
        float t = Math.Clamp(age / RuleFadeDuration, 0f, 1f);
        return 1f - MathF.Pow(1f - t, 3f);
    }

    /// <summary>
    /// Whether rule <paramref name="index"/> is checked.
    /// </summary>
    internal bool IsChecked(int index) => index >= 0 && index < _checked.Length && _checked[index];

    /// <summary>
    /// Toggles the check state of rule <paramref name="index"/> when it has been released in mandatory mode.
    /// </summary>
    internal void ToggleRule(int index)
    {
        if (ReadOnly || index < 0 || index >= _checked.Length || index >= ReleasedCount) return;

        _checked[index] = !_checked[index];
    }

    /// <summary>
    /// Whether the local player is a returning player whose characters are held frozen until the rules are accepted.
    /// </summary>
    internal bool ReturningPlayer =>
        !ReadOnly
        && player.Viewer.Starter.IsNone
        && !player.Viewer.InCreation
        && !player.Viewer.NobodyLeft;

    /// <summary>
    /// Notice shown to returning players explaining that their characters stay frozen and safe until they accept.
    /// </summary>
    internal static string FrozenNotice => Loc.Tr("Your characters are frozen and safe until you accept.");

    /// <summary>
    /// The countdown or instruction text shown above the confirmation box.
    /// </summary>
    internal string StatusPrompt
    {
        get
        {
            if (ReadOnly) return Loc.Tr("Type /rules in chat to view these rules again.");
            if (ReleasedCount < Rules.Count) return Loc.Tr("Next rule in {1}s...", SecondsUntilNextStep);
            if (!TimerComplete) return Loc.Tr("Read all rules to continue ({1}s)...", SecondsUntilNextStep);

            return Loc.Tr("Check every rule and type \"{1}\" to accept.", WarningPrompt.Phrase);
        }
    }

    #endregion

    #region Entry points

    /// <summary>
    /// Once a frame: opens the server's join rules automatically when the player has not yet accepted them, and reopens if closed before accepting.
    /// </summary>
    public void Poll()
    {
        if (player.HostMenu.Connection is not { } connection)
        {
            Forget();
            return;
        }

        if (_leaving || IsOpen || !CanShow(connection)) return;

        if (_shown is not null && !ReadOnly)
        {
            player.FaithfulScreens.Open(MultiplayerLayouts.RulesScreen);
            return;
        }

        if (connection.ServerRules is not { Rules.Count: > 0 } payload) return;
        if (payload.Accepted || _accepted.Contains(payload.Hash)) return;

        OpenMandatory(payload);
    }

    /// <summary>
    /// Reopens the server's join rules read-only from <c>/rules</c> in chat. Returns false when not on a server or the server has no rules.
    /// </summary>
    public bool OpenFromChat()
    {
        if (player.HostMenu.Connection is not { State: LinkState.Seated, ServerRules: { Rules.Count: > 0 } payload }) return false;
        if (IsOpen && !ReadOnly) return true;

        _shown = payload;
        ReadOnly = true;
        _checked = [];
        _selectedRow = 0;
        player.FaithfulScreens.Open(MultiplayerLayouts.RulesScreen);
        return true;
    }

    /// <summary>
    /// Drops all state and closes the window when leaving the server.
    /// </summary>
    public void Forget()
    {
        _shown = null;
        ReadOnly = false;
        _checked = [];
        _accepted.Clear();
        _selectedRow = 0;
        _leaving = false;
        if (IsOpen) player.FaithfulScreens.Close(MultiplayerLayouts.RulesScreen);
    }

    /// <summary>
    /// Accepts the rules once every rule has been shown for 5 seconds, checked, and "I understand" has been typed; notifies the server.
    /// </summary>
    internal void Confirm()
    {
        if (!CanAccept || _shown is not { } payload) return;

        player.HostMenu.Connection?.ConfirmServerRules(payload.Hash);
        _accepted.Add(payload.Hash);
        _shown = null;
        _checked = [];
        player.FaithfulScreens.Close(MultiplayerLayouts.RulesScreen);
    }

    /// <summary>
    /// Closes the window when opened read-only via <c>/rules</c>.
    /// </summary>
    internal void CloseReadOnly()
    {
        if (!ReadOnly) return;

        _shown = null;
        ReadOnly = false;
        if (IsOpen) player.FaithfulScreens.Close(MultiplayerLayouts.RulesScreen);
    }

    /// <summary>
    /// Declines the rules and returns to the title screen, disconnecting from the server.
    /// </summary>
    internal void LeaveServer()
    {
        if (ReadOnly)
        {
            CloseReadOnly();
            return;
        }

        _leaving = true;
        _shown = null;
        _checked = [];
        if (IsOpen) player.FaithfulScreens.Close(MultiplayerLayouts.RulesScreen);
        player.RaiseScreenAction(new("menu", "MainMenuButton", "main-menu"));
    }

    /// <summary>
    /// Opens mandatory rules acceptance mode for <paramref name="payload"/>, starting the 5-second sequential reveal timer.
    /// </summary>
    void OpenMandatory(ServerRulesPayload payload)
    {
        _shown = payload;
        ReadOnly = false;
        _checked = new bool[payload.Rules.Count];
        _openedAt = Stopwatch.GetTimestamp();
        _selectedRow = 0;
        player.FaithfulScreens.Open(MultiplayerLayouts.RulesScreen);
        Typed = "";
    }

    /// <summary>
    /// Whether the prompt can open now: seated in a world that shows, out of the title, with no other modal or confirmation open.
    /// </summary>
    bool CanShow(ReplicaConnection connection) =>
        connection is { State: LinkState.Seated, Latest: not null }
        && player.UiVisible
        && !player.TitleOpen
        && !player.ModalOpen
        && player.Frontend.PendingConfirmation is null;

    #endregion

    #region Faithful screen

    /// <summary>
    /// Binds the Faithful rules layout (<see cref="MultiplayerLayouts.ServerRules"/>).
    /// </summary>
    internal void Bind(UiBindings b)
    {
        if (_shown is not { } payload) return;

        b.Text["lbTitle"] = FrontendScreens.UpperCaption("Server rules");
        b.Text["lbRulesSubtitle"] = ReadOnly
            ? Loc.Tr("Type /rules in chat to view these rules again.")
            : ReturningPlayer
                ? FrozenNotice
                : ReleasedCount < payload.Rules.Count
                    ? Loc.Tr("{1} / {2} rules shown", ReleasedCount, payload.Rules.Count)
                    : Loc.Tr("{1} / {2} rules checked", CheckedCount, payload.Rules.Count);

        BindList(b, payload);
        BindDetailAndFooter(b, payload);
    }

    /// <summary>
    /// Populates the Faithful rules list with the rules released so far.
    /// </summary>
    void BindList(UiBindings b, ServerRulesPayload payload)
    {
        float scale = player.UiScale;
        int shown = ReleasedCount;
        var rows = new List<UiListItem>(shown);
        if (ReadOnly)
        {
            b.Columns["ServerRulesList"] = [new(Loc.Tr("Rule"), 480 * scale, MyGuiResizingPolicy.Fill)];
            for (int i = 0; i < shown; i++)
            {
                string order = i.ToString("D3", CultureInfo.InvariantCulture);
                string text = $"{i + 1}. {payload.Rules[i]}";
                rows.Add(new(i.ToString(CultureInfo.InvariantCulture), text, [text], [order]));
            }
        }
        else
        {
            b.Columns["ServerRulesList"] = [new(Loc.Tr("Status"), 96 * scale), new(Loc.Tr("Rule"), 400 * scale, MyGuiResizingPolicy.Fill)];
            for (int i = 0; i < shown; i++)
            {
                string order = i.ToString("D3", CultureInfo.InvariantCulture);
                string mark = IsChecked(i) ? "[X]" : "[ ]";
                string text = $"{i + 1}. {payload.Rules[i]}";
                rows.Add(new(i.ToString(CultureInfo.InvariantCulture), text, [mark, text], [order, order]));
            }
        }

        b.Sorts["ServerRulesList"] = (0, true);
        b.Lists["ServerRulesList"] = rows;
        if (shown > 0)
        {
            _selectedRow = Math.Clamp(_selectedRow, 0, shown - 1);
            b.SelectedItems["ServerRulesList"] = _selectedRow;
        }
    }

    /// <summary>
    /// Binds the selected rule preview, check toggle, countdown/instruction, confirmation box, and footer buttons in the Faithful UI.
    /// </summary>
    void BindDetailAndFooter(UiBindings b, ServerRulesPayload payload)
    {
        int shown = ReleasedCount;
        b.Text["RuleDetailText"] = shown > 0 ? $"{_selectedRow + 1}. {payload.Rules[Math.Clamp(_selectedRow, 0, shown - 1)]}" : "";
        b.Text["lbRulesStatus"] = StatusPrompt;

        if (ReadOnly)
        {
            b.Hidden.Add("CheckRuleButton");
            b.Hidden.Add(TypedBox);
            b.Hidden.Add("LeaveServerButton");
            BindButton(b, "AcceptRulesButton", FrontendScreens.UpperCaption("Close"), enabled: true);
            return;
        }

        string toggleCaption = IsChecked(_selectedRow) ? Loc.Tr("Uncheck") : Loc.Tr("Check");
        BindButton(b, "CheckRuleButton", toggleCaption.ToUpperInvariant(), enabled: shown > 0);

        if (!TimerComplete) b.Hidden.Add(TypedBox);
        BindButton(b, "LeaveServerButton", Loc.Tr("Leave server").ToUpperInvariant(), enabled: true);
        BindButton(b, "AcceptRulesButton", FrontendScreens.UpperCaption("Accept"), enabled: CanAccept);
    }

    /// <summary>
    /// Handles clicks and selections on the Faithful rules screen.
    /// </summary>
    internal void Action(MyGuiEvent e)
    {
        switch (e.Widget)
        {
            case "ServerRulesList" when e.Action == "select" && int.TryParse(e.Text, CultureInfo.InvariantCulture, out int index):
                _selectedRow = index;
                if (!ReadOnly) ToggleRule(index);
                break;
            case "CheckRuleButton":
                ToggleRule(_selectedRow);
                break;
            case "LeaveServerButton":
                LeaveServer();
                break;
            case "AcceptRulesButton":
                if (ReadOnly) CloseReadOnly();
                else Confirm();
                break;
        }
    }

    /// <summary>
    /// Enables or disables a Faithful button and writes its caption.
    /// </summary>
    static void BindButton(UiBindings b, string widget, string caption, bool enabled)
    {
        b.Text[widget] = caption;
        if (enabled)
        {
            b.Disabled.Remove(widget);
            b.Actions[widget] = widget;
        }
        else
        {
            b.Disabled.Add(widget);
        }
    }

    #endregion
}
