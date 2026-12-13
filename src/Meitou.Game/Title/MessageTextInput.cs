using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Ui;

namespace Meitou.Game.Title;

/// <summary>
/// A text-entry prompt shown inside the message box (<see cref="FrontendScreens.Confirmation.TextInput"/>): a hint line over an edit box, shared by
/// both the Faithful UI (decorated <c>EditBox</c>) and the Meitou UI (<see cref="Ui.Hud.MeitouMessageBox"/>).
/// </summary>
internal sealed class MessageTextInput(string hint, string placeholder, string initial, int maxLength)
{
    /// <summary>
    /// The text box's widget name in the Faithful message screen.
    /// </summary>
    internal const string Box = "message-input-box";

    /// <summary>
    /// The message screen the prompt shows in.
    /// </summary>
    const string Screen = "message";

    /// <summary>
    /// Whether the Faithful edit box still has to take typing focus (the first frame after opening).
    /// </summary>
    bool _focusPending = true;

    /// <summary>
    /// The hint shown over the text box.
    /// </summary>
    public string Hint { get; } = hint;

    /// <summary>
    /// The placeholder shown in the Meitou UI text box while empty.
    /// </summary>
    public string Placeholder { get; } = placeholder;

    /// <summary>
    /// The maximum number of characters accepted by the Faithful edit box.
    /// </summary>
    public int MaxLength { get; } = maxLength;

    /// <summary>
    /// The text typed so far (read and written by both the Faithful edit box and the Meitou message box).
    /// </summary>
    public string Text { get; set; } = initial;

    /// <summary>
    /// An event of the text box (its typed text is kept); false for any other event (a button).
    /// </summary>
    public bool Action(MyGuiEvent e)
    {
        if (e.Widget != Box) return false;

        if (e.Action == "text") Text = e.Text;
        return true;
    }

    /// <summary>
    /// Adds the hint and edit box into the Faithful message box's <c>MessageText</c> area.
    /// </summary>
    public void AddRow(PlayerInterface player, List<UiControl> controls)
    {
        if (controls.FirstOrDefault(c => c.Name == "MessageText") is not { } text) return;

        var area = text.Bounds;
        float half = area.Height / 2;
        AddHint(controls, new(area.X, area.Y, area.Width, half));
        AddBox(player, controls, new(area.X, area.Y + half + (half - 30 * player.UiScale) / 2, area.Width, 30 * player.UiScale));
    }

    /// <summary>
    /// The hint over the box, centred in the Main colour.
    /// </summary>
    void AddHint(List<UiControl> controls, UiRect at)
    {
        var properties = new Dictionary<string, string>
        {
            ["FontName"] = "Kenshi_StandardFont_Medium",
            ["TextColour"] = PlayerInterface.MainColour,
            ["TextAlign"] = "Center",
            ["WordWrap"] = "true",
        };
        controls.Add(new("message-input-hint", "TextBox", at, Hint, "", "", true, properties, Vector4.Zero, Pickable: false));
    }

    /// <summary>
    /// The text box with the typed text, focused on the first frame, with the caret while it has the focus.
    /// </summary>
    void AddBox(PlayerInterface player, List<UiControl> controls, UiRect at)
    {
        var properties = new Dictionary<string, string>
        {
            ["FontName"] = "Kenshi_StandardFont_Medium",
            ["TextColour"] = PlayerInterface.MainColour,
            ["TextAlign"] = "Left VCenter",
            ["MaxTextLength"] = MaxLength.ToString(CultureInfo.InvariantCulture),
        };
        var box = new UiControl(Box, "EditBox", at, Text, "", "Kenshi_EditBox", true, properties, Vector4.Zero);
        if (_focusPending)
        {
            _focusPending = false;
            player.FaithfulScreens.FocusDecoratedEdit(Screen, box);
        }

        controls.Add(WithCaret(player, box));
    }

    /// <summary>
    /// <paramref name="box"/> drawn focused with the caret and selection while it has the typing focus.
    /// </summary>
    static UiControl WithCaret(PlayerInterface player, UiControl box)
    {
        if (player.FaithfulScreens.Focus is not { Screen: Screen, Widget: Box } focus) return box;

        var properties = new Dictionary<string, string>(box.Properties, StringComparer.Ordinal)
        {
            ["Focused"] = "true",
            ["CaretIndex"] = focus.Caret.ToString(CultureInfo.InvariantCulture),
            ["SelectionStart"] = focus.SelectionStart.ToString(CultureInfo.InvariantCulture),
            ["SelectionLength"] = focus.SelectionLength.ToString(CultureInfo.InvariantCulture),
        };
        return box with { Properties = properties };
    }
}
