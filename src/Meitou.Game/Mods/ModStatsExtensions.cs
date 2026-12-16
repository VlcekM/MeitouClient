using Meitou.Data.Ui;
using Meitou.Simulation;

namespace Meitou.Modding;

/// <summary>
/// Committed character stats-panel content contributors (<see cref="ModContext.AddStatsContent"/>), invoked in mod load order on the host thread
/// at the end of <see cref="Game.Ui.StatsWindow.AddStatsContent"/>. Strictly UI/display-side: zero simulation or <c>World.StateHash</c> impact.
/// </summary>
internal sealed class ModStatsExtensions
{
    sealed class Entry(string owner, Action<CharacterId, List<UiControl>> contribute)
    {
        public string Owner { get; } = owner;
        public Action<CharacterId, List<UiControl>> Contribute { get; } = contribute;
        public bool Faulted;
    }

    readonly List<Entry> _entries = [];

    public bool Any => _entries.Count > 0;

    public void Add(string owner, IReadOnlyList<Action<CharacterId, List<UiControl>>> contributors)
    {
        foreach (var c in contributors) _entries.Add(new Entry(owner, c));
    }

    /// <summary>
    /// Invokes every non-faulted contributor for <paramref name="character"/> in registration order.
    /// </summary>
    public void Contribute(CharacterId character, List<UiControl> controls)
    {
        for (int i = 0; i < _entries.Count; i++)
        {
            var e = _entries[i];
            if (e.Faulted) continue;
            try
            {
                e.Contribute(character, controls);
            }
            catch (Exception ex)
            {
                e.Faulted = true;
                Console.Error.WriteLine($"mods      {e.Owner}: stats content contributor faulted and was disabled: {ex.Message}");
            }
        }
    }
}
