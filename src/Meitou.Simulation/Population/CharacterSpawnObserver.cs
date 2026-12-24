namespace Meitou.Simulation.Population;

/// <summary>
/// Why a fresh character was spawned (<see cref="CharacterSpawned.Kind"/>). Does not fire for characters restored from a save or returning from an
/// unloaded stored squad (use <see cref="Bodies.ICharacterLoadedObserver"/> for those).
/// </summary>
public enum CharacterSpawnKind : byte
{
    /// <summary>
    /// A town's initial resident or bar squad.
    /// </summary>
    Town = 0,

    /// <summary>
    /// A roaming, campaign, or mod-spawned platoon.
    /// </summary>
    Platoon = 1,

    /// <summary>
    /// A wild, nest, or homeless squad.
    /// </summary>
    Wild = 2,

    /// <summary>
    /// A player start character or a character spawned directly into a player squad.
    /// </summary>
    Player = 3,

    /// <summary>
    /// A prisoner or slave spawned as part of a squad.
    /// </summary>
    Captive = 4,

    /// <summary>
    /// A unique character brought back by the server's boss respawn (<c>--boss-respawn</c>), whether into its home squad, a fresh town squad, a
    /// regenerated platoon, or a subsequent roaming or campaign squad.
    /// </summary>
    BossRespawn = 5,

    /// <summary>
    /// A shop vendor replaced by the server's vendor respawn (<c>--vendor-respawn</c>) or restored shop squad.
    /// </summary>
    VendorRespawn = 6,

    /// <summary>
    /// A bar recruit or bar squad replenished by the server's bar recruit respawn (<c>--bar-recruit-respawn</c>).
    /// </summary>
    BarRecruitRespawn = 7,

    /// <summary>
    /// A guard added or replaced by the server's boss guards (<c>--boss-guards</c>, <c>--boss-guard-respawn</c>).
    /// </summary>
    BossGuard = 8,

    /// <summary>
    /// A member of a wiped or depleted platoon regenerated afresh from its template.
    /// </summary>
    PlatoonRegenerate = 9,

    /// <summary>
    /// A debug, sandbox, duel, or battle spawn.
    /// </summary>
    Debug = 10,
}

/// <summary>
/// Context for one freshly spawned character delivered to <see cref="ICharacterSpawnObserver.CharacterSpawned"/>.
/// </summary>
/// <param name="Character">The newly spawned live character id.</param>
/// <param name="RecordId">The CHARACTER or ANIMAL_CHARACTER record string id.</param>
/// <param name="TemplateId">The SQUAD_TEMPLATE record string id (empty when none).</param>
/// <param name="SquadId">The squad id the character belongs to.</param>
/// <param name="Faction">The character's faction index (-1: none).</param>
/// <param name="Site">The town site index (-1: wild, roaming without origin, player, or debug).</param>
/// <param name="Kind">Which engine path created this character.</param>
/// <param name="IsUnique">Whether the character's record has the <c>unique</c> flag.</param>
/// <param name="IsRespawn">Whether this spawn is a respawn (boss respawn, vendor respawn, bar recruit respawn, guard refill after initial boost,
/// or platoon regeneration) rather than an initial spawn.</param>
/// <param name="RespawnCount">For a unique character, how many times its record has been returned for respawn by <see cref="BossRespawn"/> (0 on
/// first spawn, 1 on first respawn, 2 on second, persisted in saves); 0 for non-unique characters.</param>
public readonly record struct CharacterSpawned(
    CharacterId Character,
    string RecordId,
    string TemplateId,
    int SquadId,
    int Faction,
    int Site,
    CharacterSpawnKind Kind,
    bool IsUnique,
    bool IsRespawn,
    int RespawnCount);

/// <summary>
/// A system notified serially whenever a fresh character finishes spawn assembly in the simulation (towns, platoons, wild squads, boss/vendor/bar
/// recruit/guard respawns, platoon regenerations, player spawns, and debug spawns; not save loads or stored-squad streaming). Runs in system
/// registration order on the simulation thread before the character is published to clients, so implementations may inspect or adjust the new
/// character's equipment, stats, or inventory (calling <see cref="Bodies.CharacterRefresh.Refresh"/> with
/// <see cref="Bodies.CharacterRefreshKind.Equipment"/> after changing worn gear or weapons). A throwing hook is logged, disabled for that world,
/// and enters the state hash. Engine API, not in the original.
/// </summary>
public interface ICharacterSpawnObserver : ITickSystem
{
    /// <summary>
    /// Called serially after <paramref name="spawn"/>'s character has been inserted into <see cref="World.Characters"/> with its inventory, fighter,
    /// appearance, squad membership, and unique binding ready.
    /// </summary>
    void CharacterSpawned(World world, in CharacterSpawned spawn);
}

/// <summary>
/// The world's registered <see cref="ICharacterSpawnObserver"/> hooks, notified serially in system order.
/// </summary>
sealed class CharacterSpawnObservers : IHookHolder
{
    /// <summary>
    /// The registered spawn observers, each disabled for this world once it throws.
    /// </summary>
    readonly SerialHooks<ICharacterSpawnObserver> _hooks = new(0x5350574F, "character spawn observer");

    /// <summary>
    /// Whether any spawn observer is active; spawns skip building payloads when false.
    /// </summary>
    internal bool Active => _hooks.Active;

    /// <summary>
    /// Registers <paramref name="system"/> when it implements <see cref="ICharacterSpawnObserver"/>.
    /// </summary>
    public void Register(ITickSystem system, int systemIndex) => _hooks.Register(system, systemIndex);

    /// <summary>
    /// Adds disabled observers to the world's state hash; working observers add nothing.
    /// </summary>
    public void HashFaults(ref StateHasher hash) => _hooks.HashFaults(ref hash);

    /// <summary>
    /// Notifies every active observer in registration order about <paramref name="spawn"/>.
    /// </summary>
    internal void Notify(World world, in CharacterSpawned spawn)
    {
        if (!_hooks.Active) return;

        _hooks.Notify(world, in spawn, static (observer, w, in value) =>
        {
            if (w.Characters.IsAlive(value.Character)) observer.CharacterSpawned(w, in value);
        });
    }
}
