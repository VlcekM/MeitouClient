using System.Numerics;

namespace Meitou.Simulation.Weather;

/// <summary>
/// What a code mod puts between a point and the open sky (<see cref="IShelterSource"/>), each step holding the ones before it.
/// </summary>
public enum Shelter : byte
{
    /// <summary>
    /// Nothing: the point is as the game has it.
    /// </summary>
    None,

    /// <summary>
    /// A roof with open sides (an awning, a tarpaulin): the region's weather does not reach a character and no rain falls on a machine.
    /// </summary>
    Roof,

    /// <summary>
    /// Closed in (a cave, a tent): besides the roof, no acid ground, burning or gas reaches a character, no wind turns a generator, a light building
    /// works by day, a hydroponic farm (interior furniture) grows as in a building whatever the biome, and a fighter has its weapon's indoors modifier.
    /// </summary>
    Enclosed,
}

/// <summary>
/// A point about to be asked about (<see cref="IShelterSource"/>): the world's tick and the point (a character's feet, a building's position).
/// </summary>
public readonly record struct ShelterAsk(long Tick, Vector3 Position);

/// <summary>
/// A system that shelters places no building of the game covers (docs/modding.md "Shelter"). It is asked about every character the weather acts on
/// or that fights, every corpse under such weather, and every light, farm, rain collector and wind generator, in no building of the game, each time
/// they are updated; the most sheltered answer of all mods counts. The asks come from the parallel phases, so it runs on any thread, concurrently:
/// it must be quick, thread-safe and a pure read of the ask and of world state the tick has settled. A throw or an unknown answer is
/// <see cref="Shelter.None"/>; the source is still asked for the rest of that tick, not from the next, and the fault enters the state hash. Engine
/// API, not in the original.
/// </summary>
public interface IShelterSource : ITickSystem
{
    /// <summary>
    /// The shelter at <paramref name="ask"/>'s point.
    /// </summary>
    Shelter ShelterAt(World world, in ShelterAsk ask);
}

/// <summary>
/// The world's shelter sources (<see cref="IShelterSource"/>); asked from the parallel phases.
/// </summary>
sealed class ShelterSources : IHookHolder
{
    /// <summary>
    /// The registered sources.
    /// </summary>
    readonly ParallelHooks<IShelterSource> _hooks = new(0x53484C54, "shelter source");

    /// <summary>
    /// Registers <paramref name="system"/> when it is a source.
    /// </summary>
    public void Register(ITickSystem system, int systemIndex) => _hooks.Register(system, systemIndex);

    /// <summary>
    /// Adds the faulted sources to the world's state hash.
    /// </summary>
    public void HashFaults(ref StateHasher hash) => _hooks.HashFaults(ref hash);

    /// <summary>
    /// The most sheltered answer for <paramref name="at"/> of the sources not faulted before this tick; <see cref="Shelter.None"/> without one. Any
    /// thread.
    /// </summary>
    internal Shelter At(World world, Vector3 at)
    {
        if (!_hooks.Active) return Shelter.None;

        var ask = new ShelterAsk(world.Tick, at);
        var most = Shelter.None;

        for (int i = 0; i < _hooks.Count && most != Shelter.Enclosed; i++)
        {
            if (!_hooks.Asked(i, ask.Tick)) continue;

            var answer = Ask(world, i, ask);
            if (answer > most) most = answer;
        }

        return most;
    }

    /// <summary>
    /// Whether <paramref name="at"/> is <see cref="Shelter.Enclosed"/>. Any thread.
    /// </summary>
    internal bool Encloses(World world, Vector3 at) => At(world, at) == Shelter.Enclosed;

    /// <summary>
    /// One source's answer; <see cref="Shelter.None"/> when it throws or answers no known shelter.
    /// </summary>
    Shelter Ask(World world, int i, in ShelterAsk ask)
    {
        try
        {
            var answer = _hooks[i].ShelterAt(world, ask);
            if (answer <= Shelter.Enclosed) return answer;

            _hooks.Fault(i, ask.Tick, $"answer {(byte)answer} is no shelter");
        }
        catch (Exception e)
        {
            _hooks.Threw(i, ask.Tick, e);
        }

        return Shelter.None;
    }
}
