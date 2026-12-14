using System.Numerics;
using Meitou.Game.Host;
using Meitou.Game.Host.Replica;
using Meitou.Game.Rendering.Overlays;
using Meitou.Simulation.Replication.Protocol;
using EngineKey = Meitou.Game.Host.Input.Key;
using static Meitou.Game.DevTools.DebugMenu;

namespace Meitou.Game.DevTools;

/// <summary>
/// What the F10 menu shows on a server's client that is not an admin (docs/replication.md "Host and join"): a field for the server's admin password,
/// shown as stars, which Enter sends. Once the server takes it the menu shows its cheats; a wrong password, a server without one or a lockout is said
/// on the status line, as is a logout (the menu's "Log out of admin"). The typed password is dropped once sent; the login logs nothing of it.
/// </summary>
sealed class DebugAdminLogin(GameHost host)
{
    /// <summary>
    /// The longest password the field takes.
    /// </summary>
    const int MaxLength = 128;

    /// <summary>
    /// The password typed so far.
    /// </summary>
    string _typed = "";

    /// <summary>
    /// The status line: what became of the last login.
    /// </summary>
    string _status = "";

    /// <summary>
    /// The number of the last answer shown on the status line; numbers start over with each connection (<see cref="_answering"/>).
    /// </summary>
    int _shownAnswer;

    /// <summary>
    /// The connection whose answers the status line shows; another (a server joined after leaving this one) starts the login afresh.
    /// </summary>
    ReplicaConnection? _answering;

    /// <summary>
    /// The panel as last drawn (x0, y0, x1, y1), for <see cref="Contains"/>.
    /// </summary>
    Vector4? _panelRect;

    /// <summary>
    /// Whether the menu shows the login: this game plays on a server that has not made it an admin.
    /// </summary>
    public bool Shown => host.Replica is { IsAdmin: false };

    /// <summary>
    /// The status line, with the server's last answer taken in.
    /// </summary>
    public string Status
    {
        get
        {
            ShowAnswer();
            return _status;
        }
    }

    /// <summary>
    /// A key: Enter sends the password, Backspace takes a character back, Esc closes the menu (<paramref name="close"/>).
    /// </summary>
    public void Key(EngineKey key, Action close)
    {
        switch (key)
        {
            case EngineKey.Escape:
                _typed = "";
                close();
                break;
            case EngineKey.Backspace when _typed.Length > 0:
                _typed = _typed[..^1];
                break;
            case EngineKey.Enter:
                Send();
                break;
        }
    }

    /// <summary>
    /// Types <paramref name="c"/> into the field (not a control character).
    /// </summary>
    public void Type(char c)
    {
        if (!char.IsControl(c) && _typed.Length < MaxLength) _typed += c;
    }

    /// <summary>
    /// Sends the typed password to the server and empties the field.
    /// </summary>
    void Send()
    {
        if (host.Replica is not { } server) return;

        if (_typed.Length == 0)
        {
            _status = Tr("Type the server's admin password.");
            return;
        }

        bool sent = server.SendAdminLogin(_typed);
        _typed = "";
        _status = sent ? Tr("Logging in...") : Tr("The connection to the server is down.");
    }

    /// <summary>
    /// Puts the server's last answer on the status line once.
    /// </summary>
    void ShowAnswer()
    {
        FollowConnection();
        if (host.Replica?.LastAdminAnswer is not { } last || last.Serial == _shownAnswer) return;

        _shownAnswer = last.Serial;
        _status = last.Answer switch
        {
            AdminAnswer.Wrong => Tr("Wrong password."),
            AdminAnswer.NoPassword => Tr("This server has no admin password: nobody can log in."),
            AdminAnswer.LockedOut => Tr("Too many wrong passwords: try again in a few minutes."),
            AdminAnswer.LoggedOut => Tr("Logged out of admin."),
            _ => "",
        };
    }

    /// <summary>
    /// A connection other than the one answered before: the field, the status line and the answer number start over.
    /// </summary>
    void FollowConnection()
    {
        if (ReferenceEquals(host.Replica, _answering)) return;

        (_answering, _shownAnswer, _typed, _status) = (host.Replica, 0, "", "");
    }

    /// <summary>
    /// Draws the login panel where the menu would be.
    /// </summary>
    public void Draw(DebugOverlay o, int width, int height, float top, string close, bool atRight, float scale, DebugOverlay.OverlayPass? pass)
    {
        string status = Status;
        string title = Tr("Debug: admin login");
        string field = Tr("Admin password") + "   " + new string('*', _typed.Length) + "_";
        string hint = Tr("Type the password   Enter log in   Esc/{1} close", close);
        string[] lines = [title, field, hint, status];

        float pad = 10 * scale, lineHeight = o.LineHeight * scale;
        float w = Math.Max(40, lines.Max(l => l.Length)) * o.CharWidth * scale + 2 * pad;
        float h = 4.5f * lineHeight + 2 * pad;
        float x0 = atRight ? Math.Max(8 * scale, width - w - 16 * scale) : 16 * scale, y0 = top + 16 * scale;
        o.Rect(x0, y0, x0 + w, y0 + h, DebugOverlay.PanelColour);
        _panelRect = new Vector4(x0, y0, x0 + w, y0 + h);

        float y = y0 + pad;
        o.TextScaled(title, x0 + pad, y, DebugOverlay.TextColour, scale);
        y += 1.5f * lineHeight;
        o.TextScaled(field, x0 + pad, y, DebugOverlay.TextColour, scale);
        y += lineHeight;
        o.TextScaled(hint, x0 + pad, y, new Vector4(0.7f, 0.75f, 0.8f, 1), scale);
        y += lineHeight;
        o.TextScaled(status, x0 + pad, y, new Vector4(1f, 0.9f, 0.4f, 1), scale);
        o.Flush(width, height, null, pass);
    }

    /// <summary>
    /// Whether <paramref name="at"/> lies on the panel as last drawn.
    /// </summary>
    public bool Contains(Vector2 at) => _panelRect is { } rect && DebugMenu.Inside(rect, at);
}
