namespace Meitou.Game.Ui;

/// <summary>
/// Whether the Highlight key's view (lit signs, character outlines, ground item labels) shows this frame (docs/game/ui-input.md "Highlight
/// key"): while the key is held, or with the Highlight toggles setting from one press of it to the next. What the held key does to orders
/// (steal, loot, pick a lock) follows the key itself, never this.
/// </summary>
public sealed class HighlightLatch
{
    /// <summary>
    /// Whether the key was held at the last update.
    /// </summary>
    bool _held;

    /// <summary>
    /// Whether toggle mode has the view on.
    /// </summary>
    bool _on;

    /// <summary>
    /// Whether the current hold already flipped <see cref="_on"/> (reverted if focus is lost or an Alt chord takes the press).
    /// </summary>
    bool _flippedThisHold;

    /// <summary>
    /// Whether the view shows, as of the last update.
    /// </summary>
    public bool Shown { get; private set; }

    /// <summary>
    /// Takes the key's state this frame: in toggle mode each press flips the view, otherwise it shows while the key is held. Leaving toggle mode
    /// turns it off.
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
        }
        else if (pressed && allowed)
        {
            _on = !_on;
            _flippedThisHold = true;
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
            _on = !_on;
            _flippedThisHold = false;
        }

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
        Shown = false;
    }
}
