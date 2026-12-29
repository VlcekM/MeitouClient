namespace Meitou.Game.Ui;

/// <summary>
/// Whether the Highlight key's view (lit signs, character outlines, ground item labels) shows this frame (docs/game/ui-input.md "Highlight
/// key"): while the key is held, or with the Highlight toggles setting from one press of it to the next. What the held key does to orders
/// (steal, loot, pick a lock) follows the key itself, never this; so that a labelled item can be stolen, a press with the view on turns it off
/// at its release, and only a short one (<see cref="TapSeconds"/>) does.
/// </summary>
public sealed class HighlightLatch
{
    /// <summary>
    /// The longest hold that turns the shown view off: a longer one held the key for an order (engine choice).
    /// </summary>
    const double TapSeconds = 0.35;

    /// <summary>
    /// Whether the key was held at the last update.
    /// </summary>
    bool _held;

    /// <summary>
    /// When the current hold began with the view on (<see cref="System.Diagnostics.Stopwatch"/> time); null for any other hold.
    /// </summary>
    long? _heldShownSince;

    /// <summary>
    /// Whether toggle mode has the view on.
    /// </summary>
    bool _on;

    /// <summary>
    /// Whether the current hold turned <see cref="_on"/> on (reverted if focus is lost or an Alt chord takes the press).
    /// </summary>
    bool _flippedThisHold;

    /// <summary>
    /// Whether the view shows, as of the last update.
    /// </summary>
    public bool Shown { get; private set; }

    /// <summary>
    /// Takes the key's state this frame: in toggle mode a press turns the view on and a short one off again, otherwise it shows while the key is
    /// held. Leaving toggle mode turns it off.
    /// </summary>
    public bool Update(bool held, bool toggles) => Update(held, toggles, allowed: true);

    /// <summary>
    /// Takes the key's state this frame and whether the highlight view may show (focused, in world, HUD visible, no modal). Presses while
    /// <paramref name="allowed"/> is false do not toggle the view, and <see cref="Shown"/> is false until it is allowed again.
    /// </summary>
    public bool Update(bool held, bool toggles, bool allowed)
    {
        bool pressed = held && !_held;
        _held = held;
        if (!held) _flippedThisHold = false;

        if (!toggles)
        {
            _on = false;
            _flippedThisHold = false;
            _heldShownSince = null;
        }
        else if (pressed && allowed)
        {
            if (_on)
            {
                _heldShownSince = System.Diagnostics.Stopwatch.GetTimestamp();
            }
            else
            {
                _on = true;
                _flippedThisHold = true;
            }
        }
        else if (!held && _heldShownSince is { } since)
        {
            if (System.Diagnostics.Stopwatch.GetElapsedTime(since).TotalSeconds <= TapSeconds) _on = false;
            _heldShownSince = null;
        }

        Shown = allowed && (toggles ? _on : held);
        return Shown;
    }

    /// <summary>
    /// Reverts a toggle triggered by the current hold (for Alt+Tab focus loss or Alt+Enter fullscreen) and hides the view for this frame. Pass
    /// <paramref name="stillHeld"/> when the key stays down (such as Alt+Enter) so the next frame does not treat it as a fresh press.
    /// </summary>
    public void CancelHold(bool stillHeld = false)
    {
        if (_flippedThisHold)
        {
            _on = false;
            _flippedThisHold = false;
        }

        _heldShownSince = null;
        if (stillHeld) _held = true;
        Shown = false;
    }

    /// <summary>
    /// Turns toggle mode off (when returning to the title screen so a toggled view does not carry into another game).
    /// </summary>
    public void Reset()
    {
        _on = false;
        _flippedThisHold = false;
        _heldShownSince = null;
        Shown = false;
    }
}
