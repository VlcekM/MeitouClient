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
    /// Whether the view shows, as of the last update.
    /// </summary>
    public bool Shown { get; private set; }

    /// <summary>
    /// Takes the key's state this frame: in toggle mode each press flips the view, otherwise it shows while the key is held. Leaving toggle mode
    /// turns it off.
    /// </summary>
    public bool Update(bool held, bool toggles)
    {
        bool pressed = held && !_held;
        _held = held;

        if (!toggles) _on = false;
        else if (pressed) _on = !_on;

        Shown = toggles ? _on : held;
        return Shown;
    }
}
