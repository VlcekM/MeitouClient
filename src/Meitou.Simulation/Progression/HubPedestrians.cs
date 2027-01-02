using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.World;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Progression;

/// <summary>
/// Individual passers-by. A street lamp is a stable neighbourhood marker across town unloads, saves and changes of tier.
/// </summary>
static class HubPedestrians
{
    /// <summary>
    /// The mixed civilian roster and the town walking package. Its leader strolls independently, so each pedestrian has a solo squad.
    /// </summary>
    const string Civilian = "42067-rebirth.mod";

    /// <summary>
    /// Wander town as a squad.
    /// </summary>
    internal const string Walk = "3382-gamedata.base";

    /// <summary>
    /// Civilian walkers maintained at each lit street corner.
    /// </summary>
    internal const int WalkersPerCorner = 3;

    /// <summary>
    /// Street markers share the municipal home key used to restore civic staff.
    /// </summary>
    internal const string StreetKey = "street-";

    /// <summary>
    /// Full instance prefix for a street marker.
    /// </summary>
    const string Prefix = HubDistrict.Prefix + StreetKey;

    /// <summary>
    /// Keep pedestrian behaviour local to these streets, including when a mod places the same civilian template elsewhere.
    /// </summary>
    internal static (Vector3 Position, float? Scatter)? StreetOf(Squad squad)
    {
        if (squad.TemplateId != Civilian || squad.HomeBuilding is not { } home) return null;
        if (Address(home) is not { } street) return null;

        return (home.Position, HubStreets.Scatter(street.Tier, street.Index));
    }

    /// <summary>
    /// A marker's first number is the tier that opens its street.
    /// </summary>
    internal static int? StreetTier(TownBuilding home) => Address(home)?.Tier;

    /// <summary>
    /// Numeric tier and index of a municipal street lamp.
    /// </summary>
    static (int Tier, int Index)? Address(TownBuilding home)
    {
        if (!home.InstanceId.StartsWith(Prefix, StringComparison.Ordinal)) return null;

        var suffix = home.InstanceId.AsSpan(Prefix.Length);
        int split = suffix.IndexOf('-');
        if (split <= 0 || !int.TryParse(suffix[..split], out int tier)) return null;
        if (!int.TryParse(suffix[(split + 1)..], out int index)) return null;

        return (tier, index);
    }

    /// <summary>
    /// Fill only vacancies at installed street markers. The normal resident count includes saved platoons still waiting for their zone.
    /// </summary>
    internal static void Populate(World world, PopulationSystem population, TownSite site)
    {
        if (population.Data.Db.Find(Civilian) is not { } record || population.Data.Ai.Package(Walk) is null) return;

        var roster = SquadTemplate.From(record);
        if (roster.IsUnique || roster.ChooseFrom.Count == 0) return;

        var solo = roster with
        {
            Leader = null, Squad = [], Squad2 = [], Animals = [], Animals2 = [], Slaves = [], Prisoners = [],
            NumRandomChars = 1, NumRandomCharsMax = 1, DontMultiply = true,
        };
        foreach (var street in site.Buildings)
        {
            if (!StreetTier(street).HasValue) continue;

            int residents = population.LivingResidents(world, site, Civilian, street.Key);
            for (int i = residents; i < WalkersPerCorner; i++)
                if (population.SpawnTownSquad(world, site, solo, street) is null) break;
        }
    }
}
