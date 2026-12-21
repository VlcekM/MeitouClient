namespace Meitou.Simulation.Bodies;

/// <summary>
/// The world's systems told of deaths (<see cref="ICharacterDeathObserver"/>). A loaded character's death is marked on its medical state
/// (<see cref="MedicalState.DeathUnreported"/>) wherever it happens; a site that knows what killed it reports it at once (<see cref="Report"/>),
/// the world sweeps up the rest (<see cref="Sweep"/>) in serial steps, and a character leaving the world with its death unreported is reported
/// first (<see cref="CharacterWatch"/>), so every death is told once and in the same order whatever the threads did.
/// </summary>
sealed class DeathObservers : IHookHolder
{
    /// <summary>
    /// The registered hooks, each disabled for this world once it fails.
    /// </summary>
    readonly SerialHooks<ICharacterDeathObserver> _hooks = new(0x44454154, "death observer");

    /// <summary>
    /// Whether any observer is told; a death site can skip building the payload without one.
    /// </summary>
    internal bool Active => _hooks.Active;

    /// <summary>
    /// Registers <paramref name="system"/> when it is an observer.
    /// </summary>
    public void Register(ITickSystem system, int systemIndex) => _hooks.Register(system, systemIndex);

    /// <summary>
    /// Adds the disabled observers to the world's state hash: a failed observer is no longer told. Working observers add nothing.
    /// </summary>
    public void HashFaults(ref StateHasher hash) => _hooks.HashFaults(ref hash);

    /// <summary>
    /// Reports the death of the character in <paramref name="slot"/> when it has not been reported yet, with the character whose act killed it
    /// (<paramref name="killer"/>, none when the engine names nobody) and the step that killed it; nothing, not even the payload, without an
    /// observer. Serial phases, or the paused interface between ticks.
    /// </summary>
    internal static void Report(World world, int slot, CharacterId killer, DeathSite site)
    {
        var observers = world.DeathObservers;
        var table = world.Characters;
        if (!observers.Active || table.Cold(slot) is not { Medical: { DeathUnreported: true } medical } cold) return;

        medical.DeathUnreported = false;
        var victim = new CharacterId(slot, table.Next[slot].Generation);
        int platoon = world.Squads.Find(cold.SquadId)?.PlatoonId ?? -1;
        int killerFaction = FactionOf(world, killer);
        observers.Observe(world,
            new CharacterDeath(world.Tick, victim, cold.RecordId, cold.Faction, platoon, medical.Cause, site, killer, killerFaction));
    }

    /// <summary>
    /// Reports every death no site has reported (bleeding out, hunger, a wound worsening, the debug kill, another system's kill), in slot order,
    /// with no killer. Serial; the world runs it after the parallel phases and after the slow world.
    /// </summary>
    internal void Sweep(World world)
    {
        if (!_hooks.Active) return;

        var table = world.Characters;
        foreach (int slot in table.AnyBitSlots(ColdColumn.Posture, (byte)PostureBits.DeathUnreported))
        {
            if (table.Cold(slot) is { Medical.DeathUnreported: true })
                Report(world, slot, CharacterId.None, DeathSite.Other);
        }
    }

    /// <summary>
    /// Reports a member of platoon <paramref name="platoon"/> killed in an off-screen fight that <paramref name="winnerFaction"/>'s platoon won:
    /// <paramref name="victim"/> when the member is a character in the world, else none, and its <paramref name="record"/> ("" for a member never
    /// made). Serial phases only.
    /// </summary>
    internal static void ReportOffScreen(World world, CharacterId victim, string record, int faction, int platoon, int winnerFaction)
    {
        var observers = world.DeathObservers;
        if (!observers.Active) return;

        observers.Observe(world,
            new CharacterDeath(world.Tick, victim, record, faction, platoon, DeathCause.None, DeathSite.OffScreenFight, CharacterId.None,
                winnerFaction));
    }

    /// <summary>
    /// The faction of <paramref name="id"/> while it names a character in the world; -1 otherwise.
    /// </summary>
    static int FactionOf(World world, CharacterId id) =>
        world.Characters.TryResolveNext(id, out int slot) && world.Characters.Cold(slot) is { } cold ? cold.Faction : -1;

    /// <summary>
    /// Passes a death to every enabled observer, disabling one that throws or removes the dead character from the world (against its contract;
    /// the removal it made stands, and the world's own removal under way is not repeated, <see cref="CharacterTable.Remove"/>). Serial phases only.
    /// </summary>
    void Observe(World world, in CharacterDeath death)
    {
        for (int i = 0; i < _hooks.Count; i++)
        {
            if (!_hooks.Enabled(i)) continue;

            try
            {
                _hooks[i].Died(world, death);
                if (!death.Victim.IsNone && !world.Characters.TryResolveNext(death.Victim, out _))
                    _hooks.Disable(i, "it removed the character it was told about");
            }
            catch (Exception e)
            {
                _hooks.Threw(i, e);
            }
        }
    }
}
