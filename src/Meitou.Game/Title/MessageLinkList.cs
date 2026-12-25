using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Ui;

namespace Meitou.Game.Title;

/// <summary>
/// One clickable link row inside a message box (<see cref="MessageLinkList"/>): a short summary and the URL opened on click.
/// </summary>
internal sealed record MessageLink(string Summary, string Url);

/// <summary>
/// A scrollable list of clickable links shown inside the message box (<see cref="FrontendScreens.Confirmation.Links"/>), shared by both the
/// Faithful UI (scrollable buttons inside <c>MessageText</c>) and the Meitou UI (<see cref="Ui.Hud.MeitouMessageBox"/>).
/// </summary>
internal sealed class MessageLinkList(string intro, IReadOnlyList<MessageLink> links)
{
    /// <summary>
    /// Action prefix for a link row button in the Faithful message screen.
    /// </summary>
    const string ActionPrefix = "message-link-";

    /// <summary>
    /// Intro text shown above the links.
    /// </summary>
    public string Intro { get; } = intro;

    /// <summary>
    /// Clickable link entries shown in order.
    /// </summary>
    public IReadOnlyList<MessageLink> Links { get; } = links;

    /// <summary>
    /// Opens the clicked link in the system browser without closing the dialog; returns true when the event belonged to a link row.
    /// </summary>
    public bool Action(PlayerInterface player, MyGuiEvent e)
    {
        if (!e.Action.StartsWith(ActionPrefix, StringComparison.Ordinal)) return false;
        if (!int.TryParse(e.Action.AsSpan(ActionPrefix.Length), out int index)) return true;
        if (index < 0 || index >= Links.Count) return true;

        player.InterfaceSounds.Sound("General_Click");
        BrowserLink.Open(Links[index].Url);
        return true;
    }

    /// <summary>
    /// Adds the intro and scrollable clickable link buttons into the Faithful message box's <c>MessageText</c> area.
    /// </summary>
    public void AddRows(PlayerInterface player, List<UiControl> controls)
    {
        if (controls.FirstOrDefault(c => c.Name == "MessageText") is not { } text) return;

        var view = text.Bounds;
        float s = player.UiScale;
        float pad = 6f * s;
        float introH = string.IsNullOrEmpty(Intro) ? 0f : 32f * s;
        float labelH = 22f * s;
        float buttonH = 28f * s;
        float rowGap = 8f * s;
        float rowH = labelH + buttonH + rowGap;
        float contentH = introH + Links.Count * rowH + pad;
        float bar = 17f * s;
        float maximum = MathF.Max(0f, contentH - view.Height);
        float scroll = Math.Clamp(player.ScrollBars.InventoryScroll.GetValueOrDefault("message"), 0f, maximum);
        float innerW = MathF.Max(40f, view.Width - (maximum > 0f ? bar + pad : pad));

        if (maximum > 0f)
        {
            player.ScrollBars.ViewSteps["message"] = MathF.Max(24f * s, rowH);
            player.ScrollBars.InventoryScroll["message"] = scroll;
            player.ScrollBars.InventoryViews["message"] = (view, maximum);
        }
        else
        {
            player.ScrollBars.ForgetView("message");
        }

        float y = view.Y - scroll;
        if (introH > 0f)
        {
            AddLabel(controls, "message-links-intro", Intro, new(view.X, y, innerW, introH), view, PlayerInterface.MainColour);
            y += introH;
        }

        for (int i = 0; i < Links.Count; i++)
        {
            var link = Links[i];
            float rowTop = y + i * rowH;
            if (rowTop + rowH < view.Y || rowTop > view.Y + view.Height) continue;

            AddLabel(controls, $"message-link-label-{i}", link.Summary, new(view.X, rowTop, innerW, labelH), view, PlayerInterface.MainColour);
            AddButton(controls, $"message-link-btn-{i}", link.Url, $"{ActionPrefix}{i}",
                new(view.X, rowTop + labelH, innerW, buttonH), view);
        }

        if (maximum > 0f)
        {
            var track = new UiRect(view.X + view.Width - bar, view.Y, bar, view.Height);
            player.ScrollBars.AddScrollBar("message", controls, track, view.Height, contentH, scroll, maximum, text.Clip);
        }
    }

    /// <summary>
    /// Adds a clipped left-aligned text label inside the Faithful message box.
    /// </summary>
    static void AddLabel(List<UiControl> controls, string name, string caption, UiRect at, UiRect clip, string colour)
    {
        var properties = new Dictionary<string, string>
        {
            ["FontName"] = "Kenshi_StandardFont_Medium",
            ["TextColour"] = colour,
            ["TextAlign"] = "Left VCenter",
            ["WordWrap"] = "true",
        };
        controls.Add(new(name, "TextBox", at, caption, "", "", true, properties, Vector4.Zero, Pickable: false, Clip: clip));
    }

    /// <summary>
    /// Adds a clipped clickable link button inside the Faithful message box.
    /// </summary>
    static void AddButton(List<UiControl> controls, string name, string caption, string action, UiRect at, UiRect clip)
    {
        var properties = new Dictionary<string, string>
        {
            ["FontName"] = "Kenshi_StandardFont_Medium",
            ["TextColour"] = PlayerInterface.MainColour,
            ["TextAlign"] = "Left VCenter",
        };
        controls.Add(new(name, "Button", at, caption, action, "Kenshi_Button1", true, properties, Vector4.Zero, Clip: clip));
    }
}
