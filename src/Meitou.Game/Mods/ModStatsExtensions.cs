using Meitou.Data.Ui;
using Meitou.Simulation;

namespace Meitou.Modding;

/// <summary>
/// Committed character stats-panel content contributors (<see cref="ModContext.AddStatsContent"/>), invoked in mod load order on the host thread
/// at the end of <see cref="Game.Ui.StatsWindow.AddStatsContent"/>. Strictly UI/display-side: zero simulation or <c>World.StateHash</c> impact.
/// </summary>
internal sealed class ModStatsExtensions
{
    /// <summary>
    /// The contributors, in load order.
    /// </summary>
    readonly List<ModHookEntry<Action<CharacterId, List<UiControl>>>> _entries = [];

    /// <summary>
    /// Whether any mod added a contributor.
    /// </summary>
    public bool Any => _entries.Count > 0;

    /// <summary>
    /// Commits one mod's contributors, after the mods before it.
    /// </summary>
    public void Add(string owner, IReadOnlyList<Action<CharacterId, List<UiControl>>> contributors)
    {
        foreach (var c in contributors) _entries.Add(new(owner, c));
    }

    /// <summary>
    /// Invokes every non-faulted contributor for <paramref name="character"/> in registration order.
    /// </summary>
    public void Contribute(CharacterId character, List<UiControl> controls)
    {
        foreach (var e in _entries)
        {
            if (e.Faulted) continue;

            try
            {
                e.Hook(character, controls);
            }
            catch (Exception ex)
            {
                e.Fault(nameof(ModContext.AddStatsContent), ex);
            }
        }
    }
}
