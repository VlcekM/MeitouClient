namespace Meitou.Simulation;

/// <summary>
/// The world's watch on characters entering and leaving its table (<see cref="CharacterTable.Watch"/>), installed when an observer or experience filter needs it.
/// Character-loaded observers record the live id here for delivery after setup. A character leaving has its health changes told first (<see
/// cref="Bodies.HealthObservers"/>). A character removed with its death not yet reported is reported first (<see cref="Bodies.DeathObservers"/>), so
/// a death in the commit or the slow world followed by the character's removal in the same tick (a squad unloaded or despawned) is never lost. A
/// character's stats are bound to the world and its id as it enters and cleared as it leaves (<see cref="Bodies.ExperienceFilters"/>), so its gains
/// are filtered from its first step, and stats that left the world keep no reference to it.
/// </summary>
sealed class CharacterWatch(World world)
{
    /// <summary>
    /// Set only while status effects need to report changes made through stats alone.
    /// </summary>
    internal World? EffectWorld { get; private set; }

    /// <summary>
    /// Bind existing effects once at first registration, including a system added after spawn. Drop references on table handoff and disposal.
    /// </summary>
    internal void WatchEffects(bool enabled)
    {
        if (enabled == (EffectWorld is not null)) return;

        EffectWorld = enabled ? world : null;
        var table = world.Characters;
        for (int slot = 0; slot < table.HighWater; slot++)
        {
            if (table.Cold(slot) is { Stats.EffectsOrNull: { } effects } cold) effects.Owner = enabled ? cold : null;
        }
    }

    /// <summary>
    /// Whether this is <paramref name="of"/>'s watch (a table handed to another world gets that world's).
    /// </summary>
    internal bool Of(World of) => ReferenceEquals(world, of);

    /// <summary>
    /// The character <paramref name="id"/> has entered the table with <paramref name="cold"/>; serial phases or between ticks.
    /// </summary>
    internal void Added(CharacterId id, CharacterCold cold)
    {
        if (world.ExperienceFilters.Active) cold.Stats?.BindExperience(world, id);
        if (EffectWorld is not null && cold.Stats?.EffectsOrNull is { } effects) effects.Owner = cold;
        world.StateObservers.Loaded?.Added(id, world.ReadyForLifecycleNotices);
    }

    /// <summary>
    /// The character in <paramref name="slot"/> is about to leave the table; serial phases or between ticks.
    /// </summary>
    internal void Removing(int slot, CharacterCold cold)
    {
        Bodies.DeathObservers.Report(world, slot, CharacterId.None, Bodies.DeathSite.Other);
        Bodies.HealthObservers.Leaving(world, slot, cold);
        CharacterStateObservers.Leaving(world, slot, cold);
        if (cold.Stats?.EffectsOrNull is { } effects && effects.Owner == cold) effects.Owner = null;
        cold.Stats?.UnbindExperience();
    }
}
