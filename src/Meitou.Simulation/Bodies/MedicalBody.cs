using Meitou.Simulation.Population;

namespace Meitou.Simulation.Bodies;

/// <summary>
/// A character's body as a change from outside the medical tick needs it (the debug commands, <see cref="LimbSurgery"/>).
/// </summary>
internal static class MedicalBody
{
    /// <summary>
    /// A character's medical state and the context its damage is worked out in; null without a medical state and race.
    /// </summary>
    public static (MedicalState, MedicalContext)? Of(World world, PopulationData data, CharacterId id)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(id, out int slot) || table.Cold(slot) is not { Medical: { } medical, Race: { } race } cold)
            return null;

        return (medical, new MedicalContext(data.Bodies.Constants, data.Bodies.Options, race)
        {
            Toughness = cold.Stats?.ScaledToughness ?? 0,
            Strength = cold.Stats?.Strength ?? 50,
            HasStats = cold.Stats is not null,
            Seed = world.Seed,
            CharacterKey = Rng.Key(table.IdOf(slot)),
            MaxKoSeconds = world.MaxKoSeconds,
        });
    }
}
