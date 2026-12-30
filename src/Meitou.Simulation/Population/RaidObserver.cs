namespace Meitou.Simulation.Population;

/// <summary>
/// What ended a hostile campaign aimed at a player town. These are the engine's campaign outcomes.
/// </summary>
public enum RaidOutcome
{
    /// <summary>
    /// The campaign lost its leader or enough of its forces.
    /// </summary>
    Defeated,
    /// <summary>
    /// A retreat was ordered by dialogue or by the raiders' captive-taking rule.
    /// </summary>
    Retreated,
    /// <summary>
    /// The assault won after fighting, with open entrances and without the walls locked up.
    /// </summary>
    WonWithOpenDefences,
    /// <summary>
    /// The assault reached its time limit, which the engine treats as a victory.
    /// </summary>
    AssaultTimedOut,
    /// <summary>
    /// The leader returned home in the assault phase, which the engine treats as a victory.
    /// </summary>
    ReturnedHome,
    /// <summary>
    /// The campaign went straight to its end because it had no assault package, or its target was gone and it found no other.
    /// </summary>
    NoAssault,
    /// <summary>
    /// The campaign's own victory rule was met: a town held for 12 hours, or a trader's visit over.
    /// </summary>
    Won,
}

/// <summary>
/// The end of a hostile campaign against a player town. The instance id is unique within the raiding faction.
/// <see cref="Reached"/> and <see cref="FoughtPlayer"/> are the campaign's existing flags, including for defeats before arrival.
/// </summary>
public readonly record struct RaidEnd(long Tick, CampaignTown Town, int Faction, int Instance, string CampaignId,
    RaidOutcome Outcome, bool Reached, bool FoughtPlayer);

/// <summary>
/// Observes a hostile campaign against a player town entering its final phase. Called once, serially, after the phase changes,
/// in registration order. Observers may read the world and update their own state. World changes go through commands.
/// </summary>
public interface IRaidObserver : ITickSystem
{
    /// <summary>
    /// The campaign entered its final phase.
    /// </summary>
    void RaidEnded(World world, in RaidEnd raid);
}

/// <summary>
/// The world's registered raid observers.
/// </summary>
sealed class RaidObservers : IHookHolder
{
    /// <summary>
    /// The registered observers, each disabled for the world once it throws.
    /// </summary>
    readonly SerialHooks<IRaidObserver> _hooks = new(0x52414944, "raid observer");

    /// <summary>
    /// Registers <paramref name="system"/> when it is a raid observer.
    /// </summary>
    public void Register(ITickSystem system, int index) => _hooks.Register(system, index);

    /// <summary>
    /// Hashes the observers that threw.
    /// </summary>
    public void HashFaults(ref StateHasher hash) => _hooks.HashFaults(ref hash);

    /// <summary>
    /// Tells every enabled observer that <paramref name="campaign"/> ended with <paramref name="outcome"/>, when it targets a player town.
    /// </summary>
    internal void Ended(World world, CampaignInstance campaign, RaidOutcome outcome)
    {
        if (campaign.Target.PlayerTown <= 0) return;
        if (!_hooks.Active && !world.Projects.TitlesEnabled(world)) return;

        var raid = new RaidEnd(world.Tick, campaign.Target, campaign.Faction, campaign.Id, campaign.CampaignId,
            outcome, campaign.Reached, campaign.FoughtPlayer);
        world.Projects.RaidEnded(world, raid);
        _hooks.Notify(world, raid, static (hook, w, in value) => hook.RaidEnded(w, value));
    }
}
