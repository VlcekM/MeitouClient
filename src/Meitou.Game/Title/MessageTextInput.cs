using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Ui;

namespace Meitou.Game.Title;

/// <summary>
/// A text-entry prompt shown inside the message box (<see cref="FrontendScreens.Confirmation.TextInput"/>): a hint line over an edit box, shared by
/// both the Faithful UI (decorated <c>EditBox</c>) and the Meitou UI (<see cref="Ui.Hud.MeitouMessageBox"/>).
/// </summary>
internal sealed class MessageTextInput(string hint, string placeholder, string initial, int maxLength, MessagePalette? palette,
    bool masked = false)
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
    /// Whether typed characters are masked (password entry).
    /// </summary>
    public bool Masked { get; } = masked;

    /// <summary>
    /// The text typed so far (read and written by both the Faithful edit box and the Meitou message box).
    /// </summary>
    public string Text { get; set; } = initial;

    /// <summary>
    /// Consumes edits and swatch clicks, leaving the confirmation buttons to the message box.
    /// </summary>
    public bool Action(MyGuiEvent e)
    {
        if (e.Widget != Box) return palette?.Select(e.Action) == true;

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
        float row = area.Height / (palette is null ? 2 : 3);
        float height = Math.Min(30 * player.UiScale, row);
        AddLabel(controls, "message-input-hint", Hint, area with { Height = row });
        AddBox(player, controls, new(area.X, area.Y + row + (row - height) / 2, area.Width, height));

        if (palette is null) return;

        var label = palette.AddSwatches(controls, new(area.X, area.Y + 2 * row, area.Width, row), player.UiScale);
        AddLabel(controls, "message-colour-label", Loc.Tr("Colour"), label);
    }

    /// <summary>
    /// A prompt label centred in the Main colour.
    /// </summary>
    static void AddLabel(List<UiControl> controls, string name, string caption, UiRect at)
    {
        var properties = new Dictionary<string, string>
        {
            ["FontName"] = "Kenshi_StandardFont_Medium",
            ["TextColour"] = PlayerInterface.MainColour,
            ["TextAlign"] = "Center",
            ["WordWrap"] = "true",
        };
        controls.Add(new(name, "TextBox", at, caption, "", "", true, properties, Vector4.Zero, Pickable: false));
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
        if (Masked) properties["Password"] = "true";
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
