using System.Numerics;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Production;

namespace Meitou.Simulation.Scripting;

/// <summary>
/// A loaded piece of furniture and the operators actually using it, for KenshiLua building handles.
/// </summary>
public sealed record ScriptFurniture(string Id, string Record, int Owner, Vector3 Position, IReadOnlyList<CharacterId> Operators)
{
    /// <summary>
    /// The fixture holding this character or the site where it is operating or seated, excluding pending reservations.
    /// </summary>
    public static string? Of(CharacterCold cold, in CharacterHot hot)
    {
        if (cold.InWhat is { } held) return held;
        if (cold.Operating) return cold.OperateSite;
        if (!FurnitureRegistry.IsRestingCandidate(cold) || cold.Ai is not { } mind) return null;

        if (mind.SeatHold is { } seat && AiSystem.IsSeatedAt(in hot, mind, seat.Position)) return seat.Key;
        if (mind.SitHold is { } sit && AiSystem.IsSeatedAt(in hot, mind, sit.Position)) return sit.Key;

        return null;
    }

    /// <summary>
    /// Resolves an instance id during a serial phase, omitting stale occupants and users still walking to their work.
    /// </summary>
    public static ScriptFurniture? Find(World world, string id)
    {
        if (world.Characters.Phase == TablePhase.Parallel || string.IsNullOrEmpty(id)) return null;

        List<CharacterId> operators = [];
        if (world.Fixtures.Find(id) is { Kind: FixtureKind.Cage or FixtureKind.Bed } fixture)
        {
            foreach (var occupant in fixture.Occupants)
                if (FixtureRegistry.Holds(world.Characters, fixture, occupant)) operators.Add(occupant);

            return new(id, fixture.RecordId, fixture.Owner, fixture.Position, operators);
        }

        if (world.SystemOf<ProductionSystem>() is not { } production || production.Site(world, id) is not { } site) return null;

        List<FurnitureUser> users = [];
        production.FurnitureUsers(world, id, users);
        foreach (var user in users)
            if (user.Arrived) operators.Add(user.Character);

        return new(id, site.Record, site.Owner, site.Position, operators);
    }
}
