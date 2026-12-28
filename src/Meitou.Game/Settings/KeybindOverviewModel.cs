using Meitou.Game.Host.Input;

namespace Meitou.Game.Settings;

/// <summary>
/// A registered assignment, separate from its physical key so the same key can show several actions and chords.
/// </summary>
sealed record KeybindAssignment(InputAction Action, Binding? Binding, ModKeyAction? Mod, bool Conflict);

/// <summary>
/// How a key in the overview's chosen modifier layer is used by the registered controls.
/// </summary>
enum KeybindUsage
{
    /// <summary>
    /// No registered assignments and not reserved by the binding editor or host.
    /// </summary>
    Available,
    /// <summary>
    /// Only built-in actions match the selected layer.
    /// </summary>
    Game,
    /// <summary>
    /// Only code mod actions match the selected layer.
    /// </summary>
    Mod,
    /// <summary>
    /// Both types match, or the physical key is assigned in another modifier layer.
    /// </summary>
    InUse,
    /// <summary>
    /// Reserved by the game or the binding editor.
    /// </summary>
    Locked,
    /// <summary>
    /// Multiple registered actions in the same key map claim the same combination.
    /// </summary>
    Conflict,
}

/// <summary>
/// A read-only reverse index of the live binding map. Uses the same key maps and same-map conflicts as the Controls editor.
/// </summary>
sealed class KeybindOverviewModel(InputBindings bindings)
{
    /// <summary>
    /// Assignments grouped by physical key or mouse button, including every modifier combination.
    /// </summary>
    readonly Dictionary<Binding, List<KeybindAssignment>> _byKey = [];

    /// <summary>
    /// All assignment rows, including unbound editable actions, for the overview search.
    /// </summary>
    readonly List<KeybindAssignment> _all = [];

    /// <summary>
    /// The complete searchable registry, in action order.
    /// </summary>
    internal IReadOnlyList<KeybindAssignment> AllAssignments => _all;

    /// <summary>
    /// Revision of the binding map from which the index was built; -1 before first use.
    /// </summary>
    int _revision = -1;

    /// <summary>
    /// Collects the active bindings of built-in actions and registered code mod actions, only when the map has changed.
    /// </summary>
    internal void Refresh()
    {
        if (_revision == bindings.Revision) return;

        _byKey.Clear();
        _all.Clear();
        foreach (var action in bindings.Actions)
        {
            var mod = bindings.ModAction(action);
            var keys = bindings.Get(action);
            if (keys.Count == 0 && SettingsMenu.CanEditBinding(action)) _all.Add(new(action, null, mod, false));

            foreach (var binding in keys.Distinct())
            {
                if (!_byKey.TryGetValue(binding.Plain, out var list)) _byKey[binding.Plain] = list = [];

                var assignment = new KeybindAssignment(action, binding, mod, bindings.Holders(action, binding).Length > 0);
                list.Add(assignment);
                _all.Add(assignment);
            }
        }

        _revision = bindings.Revision;
    }

    /// <summary>
    /// All registered actions using the physical key or button, regardless of modifiers.
    /// </summary>
    internal IReadOnlyList<KeybindAssignment> Assignments(Binding key) =>
        _byKey.TryGetValue(key.Plain, out var list) ? list : [];

    /// <summary>
    /// The combination represented by a physical key in the selected layer; mouse buttons and standalone modifiers have no chords.
    /// </summary>
    internal static Binding InLayer(Binding key, KeyModifiers modifiers) =>
        key.IsMouse || SettingsMenu.IsModifier(key.Key) ? key.Plain : key.Plain.With(modifiers);

    /// <summary>
    /// Whether this assignment is in the inspected modifier layer. A plain binding also matches modifiers unless a chord takes the key,
    /// following the existing input resolver; the details always show its actual, stored binding.
    /// </summary>
    internal bool IsInLayer(KeybindAssignment assignment, Binding selected)
    {
        if (selected.IsChord && InputBindings.HostChord(selected)) return false;
        if (assignment.Binding is not { } binding) return false;
        if (binding == selected) return true;
        if (binding.IsChord || !selected.IsChord || binding.Plain != selected.Plain) return false;
        if (bindings.Get(assignment.Action).Contains(selected)) return false;

        return bindings.Matches(assignment.Action, selected.Plain, selected.Modifiers);
    }

    /// <summary>
    /// Whether the Controls editor or the host keeps the combination from every action: not a modifier on its own that one
    /// action takes (<see cref="SettingsMenu.LoneModifierAction"/>). Registered actions on it are still shown in the details.
    /// </summary>
    internal static bool IsLocked(Binding binding) =>
        InputBindings.HostKey(binding)
            || (InputBindings.Reserved(binding) && (binding.IsChord || SettingsMenu.LoneModifierAction(binding.Key) is null));

    /// <summary>
    /// Classifies the key from the active registry, not from defaults or guesses about a mod's private input callbacks.
    /// </summary>
    internal KeybindUsage Usage(Binding selected)
    {
        if (IsLocked(selected)) return KeybindUsage.Locked;

        bool game = false, mod = false;
        var assignments = Assignments(selected);
        foreach (var assignment in assignments)
        {
            if (!IsInLayer(assignment, selected)) continue;
            if (assignment.Conflict) return KeybindUsage.Conflict;
            if (assignment.Mod is null) game = true;
            else mod = true;
        }

        if (game && mod) return KeybindUsage.InUse;
        if (game) return KeybindUsage.Game;
        if (mod) return KeybindUsage.Mod;

        return assignments.Count > 0 ? KeybindUsage.InUse : KeybindUsage.Available;
    }
}
